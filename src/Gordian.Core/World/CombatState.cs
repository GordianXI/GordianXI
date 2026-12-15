// src/Gordian.Core/World/CombatState.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Network.Packets;

namespace Gordian.Core.World
{
    /// <summary>
    /// An entity's crafting animation state (S2C 0x030): the synthesis effect, its parameter (the client's CraftParam),
    /// the entity's server status, and the synthesis timer.
    /// </summary>
    public sealed record CraftEffectInfo(uint ServerId, ushort TargetIndex, SynthesisEffect Effect, byte Param, byte ServerStatus, ushort Timer);

    /// <summary>
    /// Thread-safe active session combat state, targeting, casting timers, ability recasts,
    /// and combat log history for HUD and automation consumption.
    /// </summary>
    public sealed class CombatState
    {
        private readonly object _lock = new();
        private const int MaxLogHistory = 100;

        private readonly List<CombatActionRecord> _actionHistory = new(MaxLogHistory);
        private readonly List<CombatMessageRecord> _messageHistory = new(MaxLogHistory);
        private readonly ushort[] _abilityRecasts = new ushort[256];
        private readonly (byte Calc1, short Calc2)[] _abilityRecastCalcs = new (byte, short)[256];
        private long _abilityRecastStamp;

        /// <summary>When an S2C 0x119 last cleared a running ability timer early (<see cref="IsSpellRecastStale"/>), if one has.</summary>
        private long _abilityRecastsClearedStamp;
        private bool _abilityRecastsCleared;

        /// <summary>How much a timer must have had left for its clearing to count as early: more than the packet's rounding to whole seconds.</summary>
        private static readonly TimeSpan EarlyClearMargin = TimeSpan.FromSeconds(2);

        #region Engagement & Target

        public bool IsEngaged { get; private set; }
        public bool IsLockedOn { get; set; }
        public uint TargetServerId { get; private set; }
        public ushort TargetIndex { get; private set; }

        #endregion

        #region Spell Casting

        public bool IsCasting { get; private set; }
        public ushort CastingSpellId { get; private set; }
        public DateTime CastStartTime { get; private set; }

        #endregion

        #region Recasts

        public uint MountRecastSeconds { get; private set; }

        #endregion

        #region Events

        public event Action<CombatActionRecord>? ActionExecuted;
        public event Action<CombatMessageRecord>? BattleMessageReceived;
        public event Action? RecastsUpdated;
        public event Action? EngagementChanged;
        public event Action? CastingStateChanged;
        public event Action<CraftEffectInfo>? CraftEffectChanged;

        /// <summary>The server picked the character's target (S2C 0x058): its server id, 0 for none.</summary>
        public event Action<uint>? AssistTargetReceived;

        /// <summary>An entity digs with its chocobo (S2C 0x02F): its server id and target index.</summary>
        public event Action<uint, ushort>? DigReceived;

        #endregion

        /// <summary>The target the server last picked for the character (S2C 0x058), 0 before any.</summary>
        public uint AssistTargetServerId { get; private set; }

        /// <summary>Raises <see cref="DigReceived"/> for an entity the server says digs (S2C 0x02F).</summary>
        public void RecordDig(uint serverId, ushort targetIndex) => DigReceived?.Invoke(serverId, targetIndex);

        /// <summary>Records the target the server picked (S2C 0x058) and raises <see cref="AssistTargetReceived"/>.</summary>
        public void ApplyAssistTarget(uint serverId)
        {
            lock (_lock) AssistTargetServerId = serverId;
            AssistTargetReceived?.Invoke(serverId);
        }

        public void SetTarget(uint serverId, ushort targetIndex)
        {
            lock (_lock)
            {
                TargetServerId = serverId;
                TargetIndex = targetIndex;
            }
        }

        public void Engage(uint serverId, ushort targetIndex)
        {
            bool changed;
            lock (_lock)
            {
                changed = !IsEngaged || TargetServerId != serverId || TargetIndex != targetIndex;
                IsEngaged = true;
                TargetServerId = serverId;
                TargetIndex = targetIndex;
            }

            if (changed)
            {
                EngagementChanged?.Invoke();
            }
        }

        private readonly Dictionary<uint, CraftEffectInfo> _craftEffects = new();

        /// <summary>Stores an entity's crafting animation state (S2C 0x030), keyed by its server id.</summary>
        public void SetCraftEffect(CraftEffectInfo effect)
        {
            lock (_lock) _craftEffects[effect.ServerId] = effect;
            CraftEffectChanged?.Invoke(effect);
        }

        /// <summary>The last crafting animation state the server sent for an entity, if any.</summary>
        public bool TryGetCraftEffect(uint serverId, out CraftEffectInfo effect)
        {
            lock (_lock) return _craftEffects.TryGetValue(serverId, out effect!);
        }

        public void Disengage()
        {
            bool changed;
            lock (_lock)
            {
                changed = IsEngaged;
                IsEngaged = false;
            }

            if (changed)
            {
                EngagementChanged?.Invoke();
            }
        }

        public void StartCasting(ushort spellId)
        {
            lock (_lock)
            {
                IsCasting = true;
                CastingSpellId = spellId;
                CastStartTime = DateTime.UtcNow;
            }

            CastingStateChanged?.Invoke();
        }

        public void FinishCasting()
        {
            lock (_lock)
            {
                IsCasting = false;
                CastingSpellId = 0;
            }

            CastingStateChanged?.Invoke();
        }

        public void RecordAction(CombatActionRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            lock (_lock)
            {
                if (_actionHistory.Count >= MaxLogHistory)
                {
                    _actionHistory.RemoveAt(0);
                }
                _actionHistory.Add(record);
            }

            ActionExecuted?.Invoke(record);
        }

        public void RecordBattleMessage(CombatMessageRecord record)
        {
            ArgumentNullException.ThrowIfNull(record);

            lock (_lock)
            {
                if (_messageHistory.Count >= MaxLogHistory)
                {
                    _messageHistory.RemoveAt(0);
                }
                _messageHistory.Add(record);
            }

            BattleMessageReceived?.Invoke(record);
        }

        /// <summary>
        /// Stores the ability recasts of S2C 0x119 (seconds left per recast id, counted from now). Timer 0 is the
        /// two-hour ability's (LandSandBoat <c>0x119_abil_recast.cpp</c> writes <c>Recast::Special</c> there); the other
        /// slots carry their recast id, and an unused slot (id 0, 0 s) must not clear the two-hour timer.
        /// </summary>
        public void UpdateRecasts(in S2C_0x119_AbilRecast recastPacket)
        {
            if (!recastPacket.IsValid) return;

            lock (_lock)
            {
                Span<ushort> previous = stackalloc ushort[_abilityRecasts.Length];
                _abilityRecasts.CopyTo(previous);
                var elapsed = Elapsed(_abilityRecastStamp);
                Array.Clear(_abilityRecasts, 0, _abilityRecasts.Length);
                Array.Clear(_abilityRecastCalcs, 0, _abilityRecastCalcs.Length);
                for (int i = 0; i < 31; i++)
                {
                    var timer = recastPacket.GetTimer(i);
                    if (i > 0 && timer.TimerId == 0 && timer.TimerSeconds == 0) continue;
                    if (timer.TimerId < _abilityRecasts.Length)
                    {
                        _abilityRecasts[timer.TimerId] = timer.TimerSeconds;
                        _abilityRecastCalcs[timer.TimerId] = (timer.Calc1, timer.Calc2Signed);
                    }
                }
                for (int id = 0; id < previous.Length; id++)
                {
                    if (previous[id] != 0 && _abilityRecasts[id] == 0 && TimeSpan.FromSeconds(previous[id]) - elapsed > EarlyClearMargin)
                    {
                        _abilityRecastsClearedStamp = Clock();
                        _abilityRecastsCleared = true;
                        break;
                    }
                }
                MountRecastSeconds = recastPacket.MountRecast;
                _abilityRecastStamp = Clock();
            }

            RecastsUpdated?.Invoke();
        }

        /// <summary>
        /// The <c>Calc1</c> / <c>Calc2</c> (signed) S2C 0x119 last sent with a recast id: the server's cut to a charged
        /// recast's full time (Ready, Quick Draw, Stratagems; <c>AbilityCharges</c> in the engine). Zero when it sent none.
        /// </summary>
        public (byte Calc1, short Calc2) GetAbilityRecastCalc(int recastId)
        {
            lock (_lock)
            {
                return recastId >= 0 && recastId < _abilityRecastCalcs.Length ? _abilityRecastCalcs[recastId] : default;
            }
        }

        /// <summary>The seconds S2C 0x119 last reported for a recast id (not counted down).</summary>
        public ushort GetAbilityRecast(byte timerId)
        {
            lock (_lock)
            {
                return timerId < _abilityRecasts.Length ? _abilityRecasts[timerId] : (ushort)0;
            }
        }

        /// <summary>
        /// The time left on an ability's recast (<see cref="Gordian.Core.Resources.Tables.CommandRecord.RecastId"/>):
        /// the last S2C 0x119 value counted down since it arrived; zero when ready.
        /// </summary>
        public TimeSpan GetAbilityRecastRemaining(int recastId)
        {
            lock (_lock)
            {
                if (recastId < 0 || recastId >= _abilityRecasts.Length || _abilityRecasts[recastId] == 0) return TimeSpan.Zero;
                var left = TimeSpan.FromSeconds(_abilityRecasts[recastId]) - Elapsed(_abilityRecastStamp);
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }

        /// <summary>
        /// The time left on the mount recast (S2C 0x119 <c>MountRecast</c>, one timer for every mount: LandSandBoat
        /// <c>Recast::Mount</c>, 60 s) counted down since it arrived; zero when ready (#87).
        /// </summary>
        public TimeSpan GetMountRecastRemaining()
        {
            lock (_lock)
            {
                if (MountRecastSeconds == 0) return TimeSpan.Zero;
                var left = TimeSpan.FromSeconds(MountRecastSeconds) - Elapsed(_abilityRecastStamp);
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }

        private readonly Dictionary<ushort, (long Stamp, uint Seconds)> _spellRecasts = new();

        /// <summary>The clock recasts count down by (<see cref="System.Diagnostics.Stopwatch"/> ticks); replaceable for tests.</summary>
        public Func<long> Clock { get; set; } = System.Diagnostics.Stopwatch.GetTimestamp;

        private TimeSpan Elapsed(long stamp) =>
            TimeSpan.FromSeconds((Clock() - stamp) / (double)System.Diagnostics.Stopwatch.Frequency);

        /// <summary>
        /// A spell's recast starts (the local player's S2C 0x028 category 4, whose header carries the recast in seconds;
        /// LandSandBoat <c>battle_entity.cpp</c> sets it from <c>CMagicState::GetRecast</c>). The server sends no separate
        /// spell recast list, so the client keeps it from these.
        /// </summary>
        public void SetSpellRecast(ushort spellId, uint seconds)
        {
            lock (_lock)
            {
                if (seconds == 0) _spellRecasts.Remove(spellId);
                else _spellRecasts[spellId] = (Clock(), seconds);
            }
            RecastsUpdated?.Invoke();
        }

        /// <summary>
        /// Whether a spell's recast may no longer hold on the server: an S2C 0x119 since it started cleared a running ability
        /// timer early. LandSandBoat clears the magic and ability recasts together (<c>CLuaBaseEntity::resetRecasts</c>:
        /// Revitalizer, the GM <c>!reset</c>) and tells the client only the ability list, so the spell timers the client
        /// kept are stale after it. A job change clears the ability timers alone and lands here too; a reset with no ability
        /// timer running cannot be seen.
        /// </summary>
        public bool IsSpellRecastStale(ushort spellId)
        {
            lock (_lock)
            {
                return _abilityRecastsCleared && _spellRecasts.TryGetValue(spellId, out var recast)
                    && recast.Stamp <= _abilityRecastsClearedStamp;
            }
        }

        /// <summary>The time left on a spell's recast; zero when ready.</summary>
        public TimeSpan GetSpellRecastRemaining(ushort spellId)
        {
            lock (_lock)
            {
                if (!_spellRecasts.TryGetValue(spellId, out var recast)) return TimeSpan.Zero;
                var left = TimeSpan.FromSeconds(recast.Seconds) - Elapsed(recast.Stamp);
                return left > TimeSpan.Zero ? left : TimeSpan.Zero;
            }
        }

        public IReadOnlyList<CombatActionRecord> GetRecentActions()
        {
            lock (_lock)
            {
                return _actionHistory.ToArray();
            }
        }

        public IReadOnlyList<CombatMessageRecord> GetRecentMessages()
        {
            lock (_lock)
            {
                return _messageHistory.ToArray();
            }
        }
    }
}

// src/Gordian.Core/World/LocalPlayerState.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;

namespace Gordian.Core.World
{
    /// <summary>
    /// Thread-safe active player character vitals, attributes, progression, and state cache.
    /// </summary>
    public sealed class LocalPlayerState
    {
        private readonly object _lock = new object();

        #region Server Position Authority
        private System.Numerics.Vector3? _pendingPosition;
        private byte _pendingDirection;
        private bool _hasPendingCorrection;
        private volatile bool _isMovementLocked;
        private volatile bool _isServerFrozen;

        /// <summary>
        /// Queues a server-authoritative placement (a warp, a draw-in, charm movement) or, with a null position, a
        /// facing change. The locomotion loop applies it at the start of its next tick, so a movement tick in flight on
        /// another thread can never overwrite the correction or report a stale position back to the server.
        /// </summary>
        public void RequestPositionCorrection(System.Numerics.Vector3? position, byte direction)
        {
            lock (_lock)
            {
                if (position.HasValue) _pendingPosition = position;
                else if (!_hasPendingCorrection) _pendingPosition = null;
                _pendingDirection = direction;
                _hasPendingCorrection = true;
                PositionCorrectionCount++;
            }
        }

        /// <summary>
        /// How many server placements have been queued; a change tells a waiting zone-line request that the server
        /// answered it with a placement (LandSandBoat's refusal turns the player round with S2C 0x065) instead of a zone change.
        /// </summary>
        public int PositionCorrectionCount { get; private set; }

        private volatile bool _groundSettlePending;

        /// <summary>
        /// Set by a map server login (S2C 0x00A): the zone-in position is where the server put the character, not
        /// necessarily on the floor (a zone line lands at the centre of the next zone's landing box, about two yalms up,
        /// #350), so the locomotion loop settles the player onto the ground once the zone's collision is there.
        /// </summary>
        public bool GroundSettlePending => _groundSettlePending;

        /// <summary>Asks the locomotion loop to settle the player onto the floor under the zone-in position.</summary>
        public void RequestGroundSettle() => _groundSettlePending = true;

        /// <summary>Clears <see cref="GroundSettlePending"/> (the locomotion loop settled the player, or a placement superseded it).</summary>
        public void ClearGroundSettle() => _groundSettlePending = false;

        /// <summary>
        /// Takes the pending server correction, if any; <paramref name="position"/> is null for a facing-only change.
        /// </summary>
        public bool TryTakePositionCorrection(out System.Numerics.Vector3? position, out byte direction)
        {
            lock (_lock)
            {
                position = _pendingPosition;
                direction = _pendingDirection;
                bool had = _hasPendingCorrection;
                _pendingPosition = null;
                _hasPendingCorrection = false;
                return had;
            }
        }

        /// <summary>
        /// Set while the server has locked the player in place (WPOS mode 0x08, e.g. an event fade), until it unlocks
        /// (0x09 / 0x05) or the player changes zone.
        /// </summary>
        public bool IsMovementLocked
        {
            get => _isMovementLocked;
            set => _isMovementLocked = value;
        }

        /// <summary>
        /// The server's FreezeFlag (S2C 0x037 flags1 bit 13, #511): while set the player is held in place and the compass is
        /// not drawn. No option lifts it (unlike the action freezes of <c>ActionFreezeSettings</c>). Layout and meaning
        /// referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x0037.
        /// </summary>
        public bool IsServerFrozen => _isServerFrozen;

        private volatile bool _isSpeedHeld;
        private volatile bool _isMotionStopped;

        /// <summary>
        /// The last S2C 0x037 sent a <c>Speed</c> of 0: LandSandBoat's bind (<c>scripts/effects/bind.lua</c> sets the base speed to
        /// 0) or a negative <c>MOVE_SPEED_OVERRIDE</c> (<c>CBattleEntity::UpdateSpeed</c>). <see cref="Speed"/> keeps the last
        /// non-zero speed, which the player moves at again once this clears (#540).
        /// </summary>
        public bool IsSpeedHeld => _isSpeedHeld;

        /// <summary>
        /// The server's MotStopFlag on the player's own status (S2C 0x037 flags2 bit 19): terror or petrification (#540).
        /// </summary>
        public bool IsMotionStopped => _isMotionStopped;

        /// <summary>
        /// How crowd control holds the player now (#540): <see cref="PlayerMovementHold.Immobile"/> under stun, sleep,
        /// petrification or terror (the buff lists of S2C 0x037 and 0x063, or the 0x037 MotStopFlag),
        /// <see cref="PlayerMovementHold.Rooted"/> under bind (the buff lists, or a 0x037 speed of 0). The server does not
        /// enforce these; the locomotion loop does, and no option lifts them. A dead character (<see cref="IsDead"/>) is
        /// <see cref="PlayerMovementHold.Immobile"/> too: retail sends no freeze or speed for it (#578 round 4). The chocobo dig's freeze is not one of these: it
        /// is a control lock on the rider's dig routine, like a job ability's (the engine's <c>MountTransitions.PlayDig</c>).
        /// </summary>
        public PlayerMovementHold MovementHold
        {
            get
            {
                if (IsDead) return PlayerMovementHold.Immobile;
                var hold = _isMotionStopped ? PlayerMovementHold.Immobile
                    : _isSpeedHeld ? PlayerMovementHold.Rooted
                    : PlayerMovementHold.None;
                if (hold == PlayerMovementHold.Immobile) return hold;
                lock (_lock)
                {
                    for (int i = 0; i < BuffIcons.Length; i++)
                    {
                        int id = StatusEffectIdAt(i);
                        if (id != 0xFF) hold = StatusEffectHolds.Max(hold, StatusEffectHolds.For((ushort)id));
                    }
                    for (int i = 0; i < StatusIconIds.Length; i++)
                    {
                        if (StatusIconIds[i] != S2C_0x063_MiscData.EmptyIcon) hold = StatusEffectHolds.Max(hold, StatusEffectHolds.For(StatusIconIds[i]));
                    }
                }
                return hold;
            }
        }
        #endregion

        #region Position Report (C2S 0x015)
        /// <summary>
        /// The target index of the player's main target, 0 with none. C2S 0x015 sends it as <c>facetarget</c>, which tells the
        /// server what the player targets: LandSandBoat keeps it as <c>m_TargID</c> (<c>getCursorTarget()</c> in its scripts and
        /// GM commands) and sends it to other clients, which turn the player's head toward it (#723). The engine's
        /// <c>PlayerActionService</c> sets it when the target changes. Field referenced from XiPackets
        /// (https://github.com/atom0s/XiPackets/tree/main/world/client/0x0015): "the clients current input target index", the
        /// main target's <c>GuideNo</c>.
        /// </summary>
        public ushort MainTargetIndex { get; internal set; }

        /// <summary>
        /// <c>RunMode</c> from the server's last position update of the player itself (S2C 0x00D), which C2S 0x015 reflects
        /// back (#723). It does not follow walking: the retail client on LandSandBoat sent 0 while walking and running
        /// (capture, Bastok Markets, 2026-11-30). Referenced from XiPackets (https://github.com/atom0s/XiPackets) world/client/0x0015.
        /// </summary>
        public bool ServerRunMode { get; private set; }

        /// <summary>
        /// <c>TargetMode</c> from the server's last position update of the player itself (S2C 0x00D), which C2S 0x015 reflects
        /// back (#723). It does not mean "has a target": the retail client on LandSandBoat sent 0 with and without one
        /// (capture, Bastok Markets, 2026-11-30). Referenced from XiPackets (https://github.com/atom0s/XiPackets) world/client/0x0015.
        /// </summary>
        public bool ServerTargetMode { get; private set; }

        /// <summary>
        /// Takes <see cref="ServerRunMode"/> and <see cref="ServerTargetMode"/> from a position update of the player itself.
        /// </summary>
        internal void ApplyPositionModes(in S2C_0x00D_CharPc packet)
        {
            if (ServerRunMode == packet.RunMode && ServerTargetMode == packet.TargetMode) return;
            ServerRunMode = packet.RunMode;
            ServerTargetMode = packet.TargetMode;
            GordianLog.Debug(LogCategories.Entity, $"Own 0x00D position modes: RunMode={ServerRunMode}, TargetMode={ServerTargetMode}; C2S 0x015 reflects them (#723).");
        }
        #endregion

        #region Vitals
        public int CurrentHp { get; private set; }
        public int MaxHp { get; private set; }
        public int CurrentMp { get; private set; }
        public int MaxMp { get; private set; }
        public short CurrentTp { get; private set; }
        public byte Hpp { get; private set; }
        public byte Mpp { get; private set; }
        #endregion

        #region Identity & Progression
        public uint ServerId { get; set; }
        public ushort ZoneId { get; set; }
        public JobId MainJob { get; private set; } = JobId.None;
        public byte MainJobLevel { get; private set; }
        public JobId SubJob { get; private set; } = JobId.None;
        public byte SubJobLevel { get; private set; }
        public ushort ExpNow { get; private set; }
        public ushort ExpNext { get; private set; }
        public ushort TitleId { get; private set; }
        public ushort Rank { get; private set; }
        public ushort RankPoints { get; private set; }
        public ushort HomePointZone { get; private set; }
        public byte Nation { get; private set; }
        public byte SuperiorLevel { get; private set; }
        public byte ItemLevel { get; private set; }
        public byte HighestItemLevel { get; private set; }
        public byte UnityFaction { get; private set; }
        public uint UnityPoints { get; private set; }

        /// <summary>S2C 0x061 <c>unity_points1</c>: the partial Unity personal evaluation (the Unity Info window, #491).</summary>
        public ushort UnityPoints1 { get; private set; }

        /// <summary>S2C 0x061 <c>unity_points2</c>: the Unity personal evaluation (the Unity Info window, #491).</summary>
        public ushort UnityPoints2 { get; private set; }
        public byte GmLevel { get; set; }

        /// <summary>The local player's name plate flags, from S2C 0x037.</summary>
        public NamePlateFlags NamePlate { get; private set; }

        /// <summary>The equipped linkshell's colour (S2C 0x037 r, g, b; LandSandBoat sends each 4-bit channel as (c &lt;&lt; 4) + 15).</summary>
        public (byte R, byte G, byte B) LinkshellColor { get; private set; }
        public bool IsGm => GmLevel > 0;
        #endregion

        #region Attributes & Combat Stats
        // 0:STR, 1:DEX, 2:VIT, 3:AGI, 4:INT, 5:MND, 6:CHR
        public ushort[] BaseStats { get; } = new ushort[7];
        public short[] StatModifiers { get; } = new short[7];
        public short Attack { get; private set; }
        public short Defense { get; private set; }
        // 0:Fire, 1:Ice, 2:Wind, 3:Earth, 4:Thunder, 5:Water, 6:Light, 7:Dark
        public short[] ElementalResistances { get; } = new short[8];

        /// <summary>Every job's level by job id (1 Warrior ... 22 Rune Fencer; index 0 unused), from S2C 0x01B; the Status window's Job Levels page reads it.</summary>
        public byte[] JobLevels { get; } = new byte[24];

        /// <summary>
        /// The jobs the character may change to, a bit per job id (S2C 0x01B <c>get_job_flag</c>; bit 0 is the support job
        /// itself). LandSandBoat refuses a C2S 0x100 for any other (<c>c2s/0x100_myroom_job.cpp</c>).
        /// </summary>
        public uint UnlockedJobs { get; private set; }

        /// <summary>Whether the character may change to a job (<see cref="UnlockedJobs"/>).</summary>
        public bool IsJobUnlocked(int job) => job is > 0 and < 32 && (UnlockedJobs & (1u << job)) != 0;

        /// <summary>The mastery rank shown with the mentor flag (S2C 0x01B <c>mastery_rank</c>); the Status window's Profile shows it.</summary>
        public byte MasteryRank { get; private set; }

        /// <summary>
        /// Every job's master level by job id (S2C 0x01B <c>job_mastery_levels</c>; index 0 unused); the Status window's Master
        /// Levels page reads it. LandSandBoat leaves the field 0.
        /// </summary>
        public byte[] MasterLevels { get; } = new byte[24];

        /// <summary>The jobs with mastery unlocked (S2C 0x01B <c>job_mastery_flags</c>: bit n for job n); LandSandBoat leaves it 0.</summary>
        public uint JobMasteryFlags { get; private set; }

        /// <summary>The mentor flag (S2C 0x01B <c>mentor_rank</c>: 0 none, 1 bronze, 2 silver, 3 gold); the Status window's Profile shows it.</summary>
        public byte MentorRank { get; private set; }
        #endregion

        #region Skills & Recasts
        public ushort[] SkillBase { get; } = new ushort[64];
        public uint[] CommandRecast { get; } = new uint[31];
        public ushort[] AbilityRecasts { get; } = new ushort[32];
        public uint MountRecastSeconds { get; private set; }
        #endregion

        #region Learned Magic & Commands
        public byte[] LearnedSpells { get; } = new byte[128];
        public byte[] LearnedWeaponSkills { get; } = new byte[64];
        public byte[] LearnedJobAbilities { get; } = new byte[64];
        public byte[] LearnedPetAbilities { get; } = new byte[64];
        public byte[] LearnedTraits { get; } = new byte[32];
        #endregion

        #region Status Effects & Buffs
        /// <summary>
        /// Low bytes of the 32 status-effect slots (S2C 0x037); 0xFF with no high bits is an empty slot. Starts empty.
        /// </summary>
        public byte[] BuffIcons { get; } = CreateEmptyBuffSlots();

        /// <summary>
        /// Two high bits per slot (slot i at bits 2*(i%4) of byte i/4), extending ids past 255.
        /// </summary>
        public byte[] BuffStatusBits { get; } = new byte[8];

        /// <summary>
        /// Status icon ids from S2C 0x063 type 0x09, in slot order; 0xFF is an empty slot. Starts empty.
        /// </summary>
        public ushort[] StatusIconIds { get; } = CreateEmptyIconSlots();

        /// <summary>
        /// End timestamps of <see cref="StatusIconIds"/> (S2C 0x063 type 0x09): Earth seconds since the Vana'diel epoch
        /// on the server's clock, times 60, overflowing a u32 on purpose; 0x7FFFFFFF means no timer. LandSandBoat writes
        /// (seconds left + <c>earth_time::vanadiel_timestamp()</c>) * 60 (<c>0x063_miscdata_status_icons.cpp</c>), and its
        /// <c>vanadiel_timestamp</c> counts Earth seconds since the epoch (<c>common/earth_time.h</c>), the same timebase as
        /// <see cref="VanaClock.GetEarthSecondsSinceEpoch"/>.
        /// </summary>
        public uint[] StatusIconTimestamps { get; } = CreateNoTimerSlots();

        private static ushort[] CreateEmptyIconSlots()
        {
            var slots = new ushort[S2C_0x063_MiscData.StatusIconCount];
            Array.Fill(slots, S2C_0x063_MiscData.EmptyIcon);
            return slots;
        }

        private static uint[] CreateNoTimerSlots()
        {
            var slots = new uint[S2C_0x063_MiscData.StatusIconCount];
            Array.Fill(slots, S2C_0x063_MiscData.NoTimer);
            return slots;
        }

        /// <summary>Applies S2C 0x063 type 0x09: 32 status icon ids with their end timestamps.</summary>
        public void UpdateStatusIcons(in S2C_0x063_MiscData misc)
        {
            lock (_lock)
            {
                for (int i = 0; i < S2C_0x063_MiscData.StatusIconCount; i++)
                {
                    StatusIconIds[i] = misc.GetStatusIcon(i);
                    StatusIconTimestamps[i] = misc.GetStatusTimestamp(i);
                }
            }

            BuffsUpdated?.Invoke();
        }

        /// <summary>
        /// Earth seconds left on a status icon slot, or null when the slot is empty or has no timer. Handles the
        /// timestamp overflowing a u32 (the difference is taken modulo 2^32); an expired timer reads negative.
        /// </summary>
        /// <param name="slot">Slot 0-31.</param>
        /// <param name="nowEarthSecondsSinceEpoch">Now as Earth seconds since the Vana'diel epoch on the server's clock,
        /// see <see cref="VanaClock.GetEarthSecondsSinceEpoch"/>.</param>
        public double? GetStatusIconRemainingSeconds(int slot, double nowEarthSecondsSinceEpoch)
        {
            if ((uint)slot >= S2C_0x063_MiscData.StatusIconCount) return null;
            lock (_lock)
            {
                if (StatusIconIds[slot] == S2C_0x063_MiscData.EmptyIcon) return null;
                return RemainingSeconds(StatusIconTimestamps[slot], nowEarthSecondsSinceEpoch);
            }
        }

        /// <summary>
        /// The status icons of S2C 0x063 type 0x09 in slot order with the Earth seconds each has left (null: no timer), as
        /// of <paramref name="nowEarthSecondsSinceEpoch"/>. Empty slots are left out.
        /// </summary>
        public List<(ushort Id, double? RemainingSeconds)> GetStatusIconTimers(double nowEarthSecondsSinceEpoch)
        {
            var timers = new List<(ushort, double?)>(8);
            lock (_lock)
            {
                for (int i = 0; i < StatusIconIds.Length; i++)
                {
                    if (StatusIconIds[i] == S2C_0x063_MiscData.EmptyIcon) continue;
                    timers.Add((StatusIconIds[i], RemainingSeconds(StatusIconTimestamps[i], nowEarthSecondsSinceEpoch)));
                }
            }
            return timers;
        }

        private static double? RemainingSeconds(uint end, double nowEarthSecondsSinceEpoch)
        {
            if (end == S2C_0x063_MiscData.NoTimer) return null;
            double nowTicks = nowEarthSecondsSinceEpoch * 60;
            uint whole = unchecked((uint)(long)Math.Floor(nowTicks));
            int remainingTicks = unchecked((int)(end - whole));
            return (remainingTicks - (nowTicks - Math.Floor(nowTicks))) / 60.0;
        }

        private static byte[] CreateEmptyBuffSlots()
        {
            var slots = new byte[32];
            Array.Fill(slots, (byte)0xFF);
            return slots;
        }

        /// <summary>
        /// The active status-effect ids in slot order (the order the client lists its status icons).
        /// Slot layout referenced from LandSandBoat (https://github.com/LandSandBoat/server, char_status packet).
        /// </summary>
        public List<ushort> GetStatusEffectIds()
        {
            var ids = new List<ushort>(8);
            lock (_lock)
            {
                for (int i = 0; i < BuffIcons.Length; i++)
                {
                    int id = StatusEffectIdAt(i);
                    if (id != 0xFF) ids.Add((ushort)id);
                }
            }
            return ids;
        }
        public ushort PetActorIndex { get; private set; }
        public byte MountId { get; private set; }

        /// <summary>S2C 0x037 <c>Chocobo_Index</c>: 1 on a rental chocobo, 2 on a personal one, set while mounted (#87).</summary>
        public byte ChocoboIndex { get; private set; }

        /// <summary>
        /// What the character rides (#87), from the 0x037 status, <see cref="MountId"/> and <see cref="ChocoboIndex"/>, with a
        /// personal chocobo's look from the 0x067 char sync (LandSandBoat <c>char_sync.cpp</c> writes
        /// <c>CustomProperties[0]</c> there; 0x037 carries none, so a raised chocobo was drawn yellow, round 2 H10).
        /// </summary>
        public MountAppearance Mount => MountAppearance.FromWire(ServerStatus, MountId, ChocoboIndex, CharSync.CustomProperties);

        /// <summary>Whether the character rides a chocobo or another mount (0x037 status 5 or 85).</summary>
        public bool IsMounted => Mount.IsMounted;

        /// <summary>
        /// The character's server status from S2C 0x037 (LandSandBoat <c>xi.animation</c>: 0 none, 1 engaged in battle,
        /// 2 despawning, 3 dead, 33 resting...).
        /// </summary>
        public byte ServerStatus { get; private set; }
        public byte WardrobeMask { get; private set; }
        public ushort CostumeId { get; private set; }
        /// <summary>Seconds left before a dead character is force-homepointed (S2C 0x037 <c>dead_counter1</c>).</summary>
        public uint HomepointSecondsRemaining { get; private set; }

        /// <summary>
        /// <see cref="ServerStatus"/> of a dead character (LandSandBoat <c>xi.animation.DEATH</c>; Windower's <c>res/statuses.lua</c>
        /// calls it "Engaged dead"). LandSandBoat sends it for every death.
        /// </summary>
        public const byte StatusDead = 3;

        /// <summary>
        /// <see cref="ServerStatus"/> retail sends for a character that died while not engaged: Windower's <c>res/statuses.lua</c>
        /// calls 2 "Dead" and 3 "Engaged dead". Retail's S2C 0x00A for a character logged in dead carried 2 with 0% HP
        /// (#578 round 4, 2026-11-23). **Differs from LandSandBoat**, whose <c>xi.animation</c> 2 is "despawn" and which uses 3
        /// for every death.
        /// </summary>
        public const byte StatusDeadUnengaged = 2;

        /// <summary>Whether <paramref name="status"/> is one of the dead statuses, 2 (retail) or 3 (both).</summary>
        public static bool IsDeathStatus(byte status) => status is StatusDead or StatusDeadUnengaged;

        /// <summary>
        /// Whether the character is dead (S2C 0x037 status 3 with no HP). A living character is sent status 3 too: LandSandBoat's
        /// <c>setPos</c> to another zone at the end of an event (the survival guides, home points) marks the character
        /// disappearing and the event's end then writes the death animation (<c>char_entity.cpp</c>, <c>isDead</c> counts
        /// disappearing), at 100% HP (round 1 of the 2026-11-03 test): see <see cref="IsVanishing"/>.
        /// Retail also sends status 2 for a death out of battle (<see cref="StatusDeadUnengaged"/>).
        /// </summary>
        public bool IsDead => IsDeathStatus(ServerStatus) && Hpp == 0;

        /// <summary>Whether the server has the living character leaving the zone (S2C 0x037 status 3 with HP): it fades out, it does not die.</summary>
        public bool IsVanishing => ServerStatus == StatusDead && Hpp > 0;

        /// <summary>
        /// The HP percent a new local player entity starts with (#579): the last known HP (kept across a zone change), full before
        /// a login's first vitals, and 0 only when the server has said the character is dead. Each zone change clears the world,
        /// and the entity is made again by whichever comes first: the S2C 0x00A login, or the locomotion tick and the action
        /// service, which on retail run for about 0.8 s before the 0x00A arrives. An entity left at 0% meanwhile is drawn dead.
        /// </summary>
        public byte EntitySeedHpp => IsDead ? (byte)0 : Hpp > 0 ? Hpp : (byte)100;

        /// <summary>
        /// What the dead character's menu offers besides the home point: a Raise or Tractor from S2C 0x0F9, kept until
        /// it is answered, the server sends type 0, or the character is no longer dead.
        /// </summary>
        public DeathMenuType DeathMenu { get; private set; }

        /// <summary>Raised with the new <see cref="DeathMenu"/> when it changes.</summary>
        public event Action<DeathMenuType>? DeathMenuChanged;

        /// <summary>Applies S2C 0x0F9 (or clears the offer after it was answered, with <see cref="DeathMenuType.HomePoint"/>).</summary>
        public void ApplyDeathMenu(DeathMenuType type)
        {
            lock (_lock)
            {
                // A repeated Raise / Tractor is passed on (the prompt opens again); a repeated home point is not news.
                if (DeathMenu == type && type == DeathMenuType.HomePoint) return;
                DeathMenu = type;
            }
            DeathMenuChanged?.Invoke(type);
        }
        #endregion

        #region Locomotion & Speed
        /// <summary>
        /// Authoritative player movement speed transmitted by server (S2C 0x037 / 0x00A).
        /// 0 when uninitialized (falling back to profile/entity run speed).
        /// Standard run speed is 50 (5.0 yalms/sec). Mount / Flee speed is 80 (8.0 yalms/sec).
        /// </summary>
        public ushort Speed { get; private set; }

        /// <summary>
        /// Animation playback rate divisor transmitted by server (nominally 50).
        /// </summary>
        public byte SpeedBase { get; private set; } = 50;
        #endregion

        #region Character Sync (S2C 0x067 mode 2)
        private LocalCharSync _charSync;

        /// <summary>The last char sync (S2C 0x067 mode 2) for this character; default until one arrives.</summary>
        public LocalCharSync CharSync
        {
            get { lock (_lock) return _charSync; }
        }

        /// <summary>True while the character is under Level Sync (the level sync icon): <see cref="LocalCharSync.IsLevelSynced"/>.</summary>
        public bool IsLevelSynced => CharSync.IsLevelSynced;

        /// <summary>Raised after a char sync changed <see cref="CharSync"/>, on the network thread.</summary>
        public event Action? CharSyncUpdated;

        /// <summary>Applies a mode 2 <see cref="EntitySyncPacket"/> addressed to the local player.</summary>
        public void ApplyCharSync(in EntitySyncPacket sync)
        {
            var next = new LocalCharSync(
                sync.NameFlags, sync.NameIcon, sync.IsLevelSynced, sync.LevelRestriction, sync.MainJobLevel, sync.MountWord,
                sync.CustomProperties, sync.CustomProperties2, sync.SecondIndex,
                sync.UniqueNoMog, sync.MogHouseFlag != 0, sync.MogExpansionFlag != 0);
            lock (_lock)
            {
                if (_charSync == next) return;
                _charSync = next;
            }
            CharSyncUpdated?.Invoke();
        }
        #endregion

        #region Extended job data (S2C 0x044)
        private ExtendedJobData? _mainJobData;
        private ExtendedJobData? _subJobData;

        /// <summary>
        /// The S2C 0x044 data of the current main job (Blue Mage spells, the automaton) or of Monstrosity; null when none
        /// arrived for that job.
        /// </summary>
        public ExtendedJobData? MainJobData
        {
            get
            {
                lock (_lock) return _mainJobData != null && (_mainJobData.IsMonstrosity || MainJob == JobId.None || _mainJobData.Job == MainJob) ? _mainJobData : null;
            }
        }

        /// <summary>The S2C 0x044 data of the current support job; null when none arrived for that job.</summary>
        public ExtendedJobData? SubJobData
        {
            get
            {
                lock (_lock) return _subJobData != null && (SubJob == JobId.None || _subJobData.Job == SubJob) ? _subJobData : null;
            }
        }

        /// <summary>
        /// The S2C 0x044 data holding the Blue Mage set spells: the main job's when Blue Mage is the main job, the support
        /// job's when it is the support job; null otherwise or before it arrives.
        /// </summary>
        public ExtendedJobData? BlueMageJobData
        {
            get
            {
                var data = MainJob == JobId.BlueMage ? MainJobData : SubJob == JobId.BlueMage ? SubJobData : null;
                return data is { IsBlueMage: true } ? data : null;
            }
        }

        /// <summary>
        /// Whether blue spell <paramref name="spellId"/> is set in <see cref="BlueMageJobData"/>; never off Blue Mage. Blue
        /// magic can be cast only while set (#686; retail on local LandSandBoat, 2026-12-05).
        /// </summary>
        public bool IsBlueSpellSet(ushort spellId) => BlueMageJobData?.HasBlueSpell(spellId) == true;

        /// <summary>Raised after <see cref="MainJobData"/> or <see cref="SubJobData"/> changed, on the network thread.</summary>
        public event Action? ExtendedJobUpdated;

        /// <summary>
        /// Stores an S2C 0x044. Like the retail client, a packet for a job the character is not on (main or support, by
        /// <c>IsSubJob</c>) is ignored; Monstrosity data always goes to the main job. Returns false when ignored.
        /// </summary>
        public bool ApplyExtendedJob(in S2C_0x044_ExtendedJob packet)
        {
            if (!packet.IsValid) return false;
            var data = new ExtendedJobData(packet);
            lock (_lock)
            {
                if (data.IsMonstrosity)
                {
                    _mainJobData = data;
                }
                else
                {
                    JobId current = data.IsSubJob ? SubJob : MainJob;
                    if (current != JobId.None && data.Job != current) return false;
                    if (data.IsSubJob) _subJobData = data;
                    else _mainJobData = data;
                }
            }
            ExtendedJobUpdated?.Invoke();
            return true;
        }
        #endregion

        #region Events
        public event Action? VitalsUpdated;
        public event Action? StatsUpdated;
        public event Action? SkillsUpdated;
        public event Action? BuffsUpdated;
        public event Action? SpeedUpdated;
        public event Action? MagicLearnedUpdated;
        public event Action? CommandsUpdated;
        public event Action? AbilityRecastsUpdated;

        /// <summary>Raised with the previous and new <see cref="ServerStatus"/> when S2C 0x037 changes it.</summary>
        public event Action<byte, byte>? ServerStatusChanged;
        #endregion

        public void UpdateFromJobInfo(in S2C_0x01B_JobInfo jobInfo)
        {
            lock (_lock)
            {
                if (jobInfo.MainJob != JobId.None)
                {
                    MainJob = jobInfo.MainJob;
                    MainJobLevel = jobInfo.MainJobLevel;
                }
                if (jobInfo.SubJob != JobId.None)
                {
                    SubJob = jobInfo.SubJob;
                    SubJobLevel = jobInfo.SubJobLevel;
                }
                if (jobInfo.HpMax > 0)
                {
                    MaxHp = jobInfo.HpMax;
                }
                if (jobInfo.MpMax > 0)
                {
                    MaxMp = jobInfo.MpMax;
                }
                UnlockedJobs = jobInfo.GetJobFlag;
                MasteryRank = jobInfo.MasteryRank;
                MentorRank = jobInfo.MentorRank;
                JobMasteryFlags = jobInfo.JobMasteryFlags;
                for (int job = 1; job < MasterLevels.Length; job++) MasterLevels[job] = jobInfo.GetJobMasteryLevel((JobId)job);
                for (int job = 1; job < JobLevels.Length; job++)
                {
                    byte level = jobInfo.GetJobLevel((JobId)job);
                    if (level > 0) JobLevels[job] = level;
                }
                for (int i = 0; i < 7; i++)
                {
                    ushort b = jobInfo.GetBaseStat(i);
                    if (b > 0)
                    {
                        BaseStats[i] = b;
                    }
                    StatModifiers[i] = jobInfo.GetStatModifier(i);
                }

                if (CurrentHp == 0 && MaxHp > 0 && Hpp > 0)
                {
                    CurrentHp = (MaxHp * Hpp) / 100;
                }
            }

            StatsUpdated?.Invoke();
            VitalsUpdated?.Invoke();
        }

        public void UpdateFromGroupAttr(in S2C_0x0DF_GroupAttr attr)
        {
            lock (_lock)
            {
                CurrentHp = (int)attr.Hp;
                CurrentMp = (int)attr.Mp;
                CurrentTp = (short)attr.Tp;
                Hpp = attr.Hpp;
                Mpp = attr.Mpp;
                // LandSandBoat sends no S2C 0x061 when the maxima change from a status effect (MAX_HP_BOOST, !godmode,
                // charutils' UpdateHealth only flags UPDATE_HP: 0x0DF and 0x037), so the maxima follow from 0x0DF's
                // values and percentages (the maintainer's round 3, 2026-10-12: 9999 stayed after !godmode until zoning).
                MaxHp = ReconcileMax(MaxHp, CurrentHp, Hpp);
                MaxMp = ReconcileMax(MaxMp, CurrentMp, Mpp);

                if (attr.MainJob != JobId.None && (MainJob == JobId.None || attr.MainJobLevel > 0))
                {
                    MainJob = attr.MainJob;
                    MainJobLevel = attr.MainJobLevel;
                }
                if (attr.SubJob != JobId.None && (SubJob == JobId.None || attr.SubJobLevel > 0))
                {
                    SubJob = attr.SubJob;
                    SubJobLevel = attr.SubJobLevel;
                }
            }

            VitalsUpdated?.Invoke();
            StatsUpdated?.Invoke();
        }

        /// <summary>
        /// The maximum that a current value and its percentage imply, keeping <paramref name="max"/> when it agrees.
        /// LandSandBoat's percentage is floor(current / max * 100), at least 1 while current &gt; 0
        /// (<c>CBattleEntity::GetHPP</c> / <c>GetMPP</c>, https://github.com/LandSandBoat/server), so a max agrees when it
        /// floors to the same percentage; otherwise 100% means max = current, and any other percentage gives the largest
        /// max that floors to it (current * 100 / percent; exact at 100%, within one percent's step otherwise). 1% also
        /// stands for less than 1%, so it only raises the max to the current value. Unknown values (0) change nothing.
        /// </summary>
        internal static int ReconcileMax(int max, int current, byte percent)
        {
            if (current <= 0 || percent == 0) return max;
            if (max >= current && max > 0 && Math.Max(1, (int)Math.Floor(current * 100.0 / max)) == percent) return max;
            if (percent >= 100) return current;
            if (percent == 1) return Math.Max(max, current);
            return current * 100 / percent;
        }

        /// <summary>
        /// Applies the status, HP percent and death counter of S2C 0x00A, which starts every zone. A dead character logs in
        /// dead from it: retail sends no S2C 0x037 with status 3 then (#578 round 3, a character logged in dead lay there
        /// with no home point window), LandSandBoat sends one after C2S 0x00C as well.
        /// </summary>
        public void ApplyLoginStatus(in LoginStatus status)
        {
            byte previousStatus;
            byte previousHpp;
            lock (_lock)
            {
                previousStatus = ServerStatus;
                previousHpp = Hpp;
                ServerStatus = status.ServerStatus;
                Hpp = status.Hpp;
                HomepointSecondsRemaining = status.HomepointSecondsRemaining;
            }

            if (IsDeathStatus(status.ServerStatus) || status.Hpp == 0 || IsDeathStatus(previousStatus))
            {
                GordianLog.Info(LogCategories.Entity, $"Own death signal (0x00A): status {previousStatus} -> {status.ServerStatus}, HP {previousHpp}% -> {status.Hpp}%, " +
                    $"home point in {status.HomepointSecondsRemaining} s; dead {IsDead}, leaving the zone {IsVanishing}.");
            }

            if (previousStatus != status.ServerStatus)
            {
                if (IsDeathStatus(previousStatus) && !IsDeathStatus(status.ServerStatus)) ApplyDeathMenu(DeathMenuType.HomePoint);
                ServerStatusChanged?.Invoke(previousStatus, status.ServerStatus);
            }
            VitalsUpdated?.Invoke();
        }

        public void UpdateFromCharStatus(in S2C_0x037_CharStatus status)
        {
            bool speedChanged = false;
            byte previousStatus;
            lock (_lock)
            {
                previousStatus = ServerStatus;
                ServerStatus = status.ServerStatus;
                Hpp = status.Hpp;
                PetActorIndex = status.PetActorIndex;
                MountId = status.MountId;
                ChocoboIndex = status.ChocoboIndex;
                WardrobeMask = status.WardrobeMask;
                CostumeId = status.CostumeId;
                HomepointSecondsRemaining = status.HomepointSecondsRemaining;
                NamePlate = status.NamePlate;
                LinkshellColor = (status.LsColorR, status.LsColorG, status.LsColorB);
                GmLevel = status.GmLevel;
                _isServerFrozen = status.IsFrozen;
                _isMotionStopped = status.IsMotionStopped;
                _isSpeedHeld = status.IsValid && status.Speed == 0;

                if (status.Speed > 0 && Speed != status.Speed)
                {
                    Speed = status.Speed;
                    speedChanged = true;
                }
                if (status.SpeedBase > 0 && SpeedBase != status.SpeedBase)
                {
                    SpeedBase = status.SpeedBase;
                    speedChanged = true;
                }

                if (!status.BuffStatus.IsEmpty)
                {
                    int copyLen = Math.Min(status.BuffStatus.Length, BuffIcons.Length);
                    status.BuffStatus.Slice(0, copyLen).CopyTo(BuffIcons);
                }

                if (!status.BuffStatusBits.IsEmpty)
                {
                    int copyLen = Math.Min(status.BuffStatusBits.Length, BuffStatusBits.Length);
                    status.BuffStatusBits.Slice(0, copyLen).CopyTo(BuffStatusBits);
                }

                if (CurrentHp == 0 && MaxHp > 0 && Hpp > 0)
                {
                    CurrentHp = (MaxHp * Hpp) / 100;
                }
            }

            if (speedChanged)
            {
                SpeedUpdated?.Invoke();
            }

            if (previousStatus != status.ServerStatus)
            {
                // A Raise or Tractor offer ends with the death (raised, home point, or a fresh life).
                if (IsDeathStatus(previousStatus) && !IsDeathStatus(status.ServerStatus)) ApplyDeathMenu(DeathMenuType.HomePoint);
                ServerStatusChanged?.Invoke(previousStatus, status.ServerStatus);
            }

            BuffsUpdated?.Invoke();
            VitalsUpdated?.Invoke();
        }

        public void SetSpeed(ushort speed, byte speedBase = 50)
        {
            bool speedChanged = false;
            lock (_lock)
            {
                ushort effectiveSpeed = speed > 0 ? speed : (ushort)50;
                if (Speed != effectiveSpeed)
                {
                    Speed = effectiveSpeed;
                    speedChanged = true;
                }
                if (speedBase > 0 && SpeedBase != speedBase)
                {
                    SpeedBase = speedBase;
                    speedChanged = true;
                }
            }

            if (speedChanged)
            {
                SpeedUpdated?.Invoke();
            }
        }

        public void UpdateFromCliStatus(in S2C_0x061_CliStatus cliStatus)
        {
            lock (_lock)
            {
                MaxHp = cliStatus.HpMax;
                MaxMp = cliStatus.MpMax;
                MainJob = cliStatus.MainJob;
                MainJobLevel = cliStatus.MainJobLevel;
                SubJob = cliStatus.SubJob;
                SubJobLevel = cliStatus.SubJobLevel;
                ExpNow = cliStatus.ExpNow;
                ExpNext = cliStatus.ExpNext;
                Attack = cliStatus.Attack;
                Defense = cliStatus.Defense;
                TitleId = cliStatus.TitleId;
                Rank = cliStatus.Rank;
                RankPoints = cliStatus.RankPoints;
                HomePointZone = cliStatus.HomePointZone;
                Nation = cliStatus.Nation;
                SuperiorLevel = cliStatus.SuperiorLevel;
                ItemLevel = cliStatus.ItemLevel;
                HighestItemLevel = cliStatus.HighestItemLevel;
                UnityFaction = cliStatus.UnityFaction;
                UnityPoints = cliStatus.UnityPoints;
                UnityPoints1 = cliStatus.UnityPoints1;
                UnityPoints2 = cliStatus.UnityPoints2;

                for (int i = 0; i < 7; i++)
                {
                    BaseStats[i] = cliStatus.GetBaseStat(i);
                    StatModifiers[i] = cliStatus.GetStatModifier(i);
                }

                for (int i = 0; i < 8; i++)
                {
                    ElementalResistances[i] = cliStatus.GetElementalResistance(i);
                }

                if (CurrentHp == 0 && MaxHp > 0 && Hpp > 0)
                {
                    CurrentHp = (MaxHp * Hpp) / 100;
                }
            }

            StatsUpdated?.Invoke();
            VitalsUpdated?.Invoke();
        }

        public void UpdateFromCliStatus2(in S2C_0x062_CliStatus2 cliStatus2)
        {
            lock (_lock)
            {
                for (int i = 0; i < 31; i++)
                {
                    CommandRecast[i] = cliStatus2.GetCommandRecast(i);
                }

                for (int i = 0; i < 64; i++)
                {
                    SkillBase[i] = cliStatus2.GetSkillBase(i);
                }
            }

            SkillsUpdated?.Invoke();
        }

        public void UpdateVitals(int currentHp, int currentMp, short currentTp)
        {
            lock (_lock)
            {
                CurrentHp = currentHp;
                CurrentMp = currentMp;
                CurrentTp = currentTp;
                if (MaxHp > 0)
                {
                    Hpp = (byte)Math.Clamp((CurrentHp * 100) / MaxHp, 0, 100);
                }
            }

            VitalsUpdated?.Invoke();
        }

        /// <summary>
        /// Whether status effect <paramref name="effectId"/> is on the character (S2C 0x037), ids of 256 and up included
        /// (Unbridled Learning 485: <see cref="BuffStatusBits"/> carries the high bits, as in <see cref="GetStatusEffectIds"/>).
        /// </summary>
        public bool HasStatusEffect(ushort effectId)
        {
            lock (_lock)
            {
                for (int i = 0; i < BuffIcons.Length; i++)
                {
                    int id = StatusEffectIdAt(i);
                    if (id != 0xFF && id == effectId) return true;
                }
                return false;
            }
        }

        /// <summary>The status effect id in buff slot <paramref name="slot"/> (0xFF empty); the caller holds the lock.</summary>
        private int StatusEffectIdAt(int slot) => BuffIcons[slot] | (((BuffStatusBits[slot / 4] >> (2 * (slot % 4))) & 0x03) << 8);

        public void UpdateFromMagicData(in S2C_0x0AA_MagicData magicData)
        {
            if (!magicData.IsValid) return;

            lock (_lock)
            {
                magicData.MagicDataTbl.CopyTo(LearnedSpells);
            }

            MagicLearnedUpdated?.Invoke();
        }

        public void UpdateFromCommandData(in S2C_0x0AC_CommandData commandData)
        {
            if (!commandData.IsValid) return;

            lock (_lock)
            {
                commandData.WeaponSkills.CopyTo(LearnedWeaponSkills);
                commandData.JobAbilities.CopyTo(LearnedJobAbilities);
                commandData.PetAbilities.CopyTo(LearnedPetAbilities);
                commandData.Traits.CopyTo(LearnedTraits);
            }

            CommandsUpdated?.Invoke();
        }

        public void UpdateFromAbilRecast(in S2C_0x119_AbilRecast abilRecast)
        {
            if (!abilRecast.IsValid) return;

            lock (_lock)
            {
                Array.Clear(AbilityRecasts, 0, AbilityRecasts.Length);
                for (int i = 0; i < 31; i++)
                {
                    var timer = abilRecast.GetTimer(i);
                    // Slot 0 is the two-hour ability's; an unused slot (id 0, 0 s) must not clear it.
                    if (i > 0 && timer.TimerId == 0 && timer.TimerSeconds == 0) continue;
                    if (timer.TimerId < AbilityRecasts.Length)
                    {
                        AbilityRecasts[timer.TimerId] = timer.TimerSeconds;
                    }
                }
                MountRecastSeconds = abilRecast.MountRecast;
            }

            AbilityRecastsUpdated?.Invoke();
        }

        public bool HasSpell(ushort spellId)
        {
            lock (_lock)
            {
                int byteIdx = spellId >> 3;
                int bitIdx = spellId & 7;
                return byteIdx >= 0 && byteIdx < LearnedSpells.Length && (LearnedSpells[byteIdx] & (1 << bitIdx)) != 0;
            }
        }

        public bool HasWeaponSkill(ushort wsId)
        {
            lock (_lock)
            {
                int byteIdx = wsId >> 3;
                int bitIdx = wsId & 7;
                return byteIdx >= 0 && byteIdx < LearnedWeaponSkills.Length && (LearnedWeaponSkills[byteIdx] & (1 << bitIdx)) != 0;
            }
        }

        public bool HasJobAbility(ushort abilityId)
        {
            lock (_lock)
            {
                int byteIdx = abilityId >> 3;
                int bitIdx = abilityId & 7;
                return byteIdx >= 0 && byteIdx < LearnedJobAbilities.Length && (LearnedJobAbilities[byteIdx] & (1 << bitIdx)) != 0;
            }
        }

        public bool HasPetAbility(ushort petAbilId)
        {
            lock (_lock)
            {
                int byteIdx = petAbilId >> 3;
                int bitIdx = petAbilId & 7;
                return byteIdx >= 0 && byteIdx < LearnedPetAbilities.Length && (LearnedPetAbilities[byteIdx] & (1 << bitIdx)) != 0;
            }
        }

        public bool HasTrait(ushort traitId)
        {
            lock (_lock)
            {
                int byteIdx = traitId >> 3;
                int bitIdx = traitId & 7;
                return byteIdx >= 0 && byteIdx < LearnedTraits.Length && (LearnedTraits[byteIdx] & (1 << bitIdx)) != 0;
            }
        }
    }

    /// <summary>
    /// The local player's char sync data (S2C 0x067 mode 2, see <see cref="EntitySyncPacket"/>).
    /// <see cref="LevelRestriction"/> is the Level Sync cap (0 when not synced) and <see cref="MainJobLevel"/> the main job
    /// level the server reports with it; the displayed level stays in <see cref="LocalPlayerState.MainJobLevel"/>.
    /// </summary>
    public readonly record struct LocalCharSync(
        uint NameFlags,
        uint NameIcon,
        bool IsLevelSynced,
        byte LevelRestriction,
        byte MainJobLevel,
        ushort MountWord,
        uint CustomProperties,
        uint CustomProperties2,
        ushort FellowIndex,
        uint MogHouseOwnerId,
        bool MogHouseOpen,
        bool MogExpansionUnlocked);
}

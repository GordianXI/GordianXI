// src/Gordian.Engine/Animation/SynthesisAnimationController.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// The synthesis animation (S2C 0x030, #315), timed to the retail client on local LSB (#1158, Bastok Markets,
    /// 2026-12-12, Ice and Fire takes measured from the crafter's own 0x030): the crafter sits about 0.35 s after the packet,
    /// raises the right hand with the crystal while the element effect plays from about 2.65 s, and when the effect ends
    /// rolls back and stands up and sends C2S 0x059, about 1-2 s before the server ends the synthesis.
    /// <list type="bullet">
    /// <item>The seat: the crafter's server status 44 (<see cref="RestPosture.StatusSynthesis"/>) takes the Healing posture
    /// (<c>res0</c> sits, <c>res2</c> stands: Tarutaru's <c>rx2</c> is the roll onto the back). The packet's <c>Status</c> is
    /// put on the crafter at once, standing (<see cref="WorldEntity.StandsThroughSynthesis"/>) until <see cref="SitDelaySeconds"/>
    /// has passed.</item>
    /// <item>The crystal and the effect: the element's file 4912 + <c>EffectNum</c>
    /// (<see cref="ActionMotionLibrary.ResolveSynthesis"/>) plays on the crafter as an action presentation
    /// <see cref="EffectDelaySeconds"/> after the packet: <c>frst</c> holds <c>ri0?</c> (the hand up) and starts the crystal
    /// and the element's loop, then the ending for <c>Type</c> (success, break, high quality) and <c>stcr</c>.</item>
    /// <item>The end: <see cref="StandDelaySeconds"/> after the effect's <c>main</c> has run (630 ticks of <c>frst</c> plus
    /// the ending), the crafter stands again (<see cref="WorldEntity.StandsThroughSynthesis"/>) though its status is still 44, and the character's own
    /// synthesis sends C2S 0x059 (<see cref="EffectEnded"/>). Retail sent it 0.16-0.5 s after the effect in five takes;
    /// LandSandBoat ignores it and ends the synthesis on its own timer.</item>
    /// <item>The character's own 0x030 confirms the synthesis lock (<see cref="CraftingState.IsSynthesizing"/>); a zone change
    /// drops it.</item>
    /// </list>
    /// </summary>
    public sealed class SynthesisAnimationController
    {
        /// <summary>
        /// How long after S2C 0x030 the crafter sits (#1158): retail's crafter starts down 0.35 s after the packet and is
        /// seated by about 0.5 s (own crafter, third person, 0.18 s frames); GordianXI sat with the packet. PROVISIONAL: one take.
        /// </summary>
        public const double SitDelaySeconds = 0.35;

        /// <summary>
        /// How long after S2C 0x030 the effect's <c>main</c> starts (#1158): retail's first sound (tick 28, 11060 on Ice) came
        /// 3.09 s after the crafter's 0x030 and its crystal (tick 20) showed at about 3.0 s; the break burst (Ice, tick 692)
        /// at 14.2 s puts the start at 2.67. Before, 2.0 s (from an older video), which showed the crystal a second early.
        /// </summary>
        public const double EffectDelaySeconds = 2.65;

        /// <summary>
        /// How long after the effect's <c>main</c> ends the crafter stands and the own synthesis sends C2S 0x059 (#1158):
        /// retail's 0x059 came 0.16-0.5 s after that point in five Ice takes (mean 0.35). The stand-up's motion, at 60 fps from
        /// the success ending's flash, peaked 1.38-1.43 s after it on retail (three takes) and 1.27 s after it in GordianXI with
        /// no hold (the same crafter seen by both clients, local LSB, 2026-12-12), so 0.15 s. PROVISIONAL: Ice success only.
        /// </summary>
        public const double StandDelaySeconds = 0.15;

        private WorldState? _world;
        private LocalPlayerState? _player;
        private CraftingState? _crafting;

        /// <summary>The synthesis each crafter is on (a later 0x030 makes the timers of an earlier one stand down).</summary>
        private readonly ConcurrentDictionary<WorldEntity, int> _runs = new();

        /// <summary>The library the effect files come from (the shared one by default; tests set their own).</summary>
        public ActionMotionLibrary Library { get; set; } = ActionMotionLibrary.Shared;

        /// <summary>How long to wait before the crafter sits (tests set 0).</summary>
        public TimeSpan SitDelay { get; set; } = TimeSpan.FromSeconds(SitDelaySeconds);

        /// <summary>How long to wait before the effect (tests set 0).</summary>
        public TimeSpan EffectDelay { get; set; } = TimeSpan.FromSeconds(EffectDelaySeconds);

        /// <summary>How long to wait after the effect before the crafter stands (tests set 0).</summary>
        public TimeSpan StandDelay { get; set; } = TimeSpan.FromSeconds(StandDelaySeconds);

        /// <summary>How long one effect tick lasts (60 a second; tests shorten it).</summary>
        public TimeSpan TickLength { get; set; } = TimeSpan.FromSeconds(1.0 / EntityAnimationState.RoutineTicksPerSecond);

        /// <summary>Waits a while (<see cref="Task.Delay(TimeSpan)"/>; tests drive their own clock).</summary>
        internal Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

        /// <summary>
        /// Called when the character's own synthesis effect has ended: the session sends C2S 0x059
        /// (<see cref="PlayerCommandPacketModule.SendEffectEndAsync"/>), as retail does.
        /// </summary>
        public Func<Task>? EffectEnded { get; set; }

        /// <summary>Subscribes to a session's crafting events.</summary>
        public void Attach(CombatState combat, CraftingState crafting, WorldState world, LocalPlayerState player)
        {
            ArgumentNullException.ThrowIfNull(combat);
            _crafting = crafting ?? throw new ArgumentNullException(nameof(crafting));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _player = player ?? throw new ArgumentNullException(nameof(player));
            combat.CraftEffectChanged += OnCraftEffect;
            world.ZoneChanged += _ =>
            {
                crafting.EndSynthesis();
                _runs.Clear();
            };
        }

        private void OnCraftEffect(CraftEffectInfo info)
        {
            if (info.Effect == SynthesisEffect.None || _player == null) return;
            WorldEntity? entity = null;
            if (_world != null && (info.ServerId == 0 || !_world.TryGetByServerId(info.ServerId, out entity) || entity == null))
            {
                _world.TryGetByTargetIndex(info.TargetIndex, out entity);
            }
            bool own = info.ServerId == _player.ServerId || (entity != null && entity.ServerId == _player.ServerId);
            if (own) _crafting?.ConfirmSynthesis();
            if (entity == null) return;
            int run = _runs.AddOrUpdate(entity, 1, (_, last) => last + 1);
            if (info.ServerStatus == RestPosture.StatusSynthesis)
            {
                // The crafter takes status 44 now and sits once the sit delay has passed.
                entity.AnimationState = info.ServerStatus;
                entity.StandsThroughSynthesis = SitDelay > TimeSpan.Zero;
            }
            _ = PlayAsync(entity, run, own, (int)info.Effect, info.Param);
        }

        /// <summary>How many crafters have a synthesis playing (tests).</summary>
        internal int RunningCount => _runs.Count;

        private bool IsCurrent(WorldEntity entity, int run) => _runs.TryGetValue(entity, out int current) && current == run;

        private async Task PlayAsync(WorldEntity entity, int run, bool own, int effectNum, int type)
        {
            try
            {
                var waited = TimeSpan.Zero;
                if (SitDelay > TimeSpan.Zero)
                {
                    await Delay(SitDelay).ConfigureAwait(false);
                    waited = SitDelay;
                    if (!IsCurrent(entity, run)) return;
                    entity.StandsThroughSynthesis = false;
                }

                if (EffectDelay > waited) await Delay(EffectDelay - waited).ConfigureAwait(false);
                if (!IsCurrent(entity, run)) return;
                var asset = Library.ResolveSynthesis(effectNum, type);
                if (asset == null)
                {
                    GordianLog.Debug(LogCategories.Craft, $"Synthesis effect 0x{effectNum:X2} on {entity.ServerId:X8}: no effect file.");
                    return;
                }
                GordianLog.Debug(LogCategories.Craft, $"Synthesis effect 0x{effectNum:X2} ({ActionMotionLibrary.SynthesisEnding(type)}) on {entity.ServerId:X8}: {asset}.");
                entity.Animation.EnqueueAction(new ActionRequest
                {
                    ActorId = entity.ServerId,
                    Category = ActionCategory.None,
                    Motion = ActionMotion.Routine,
                    Asset = asset,
                    ReceivedTimestamp = Stopwatch.GetTimestamp(),
                });

                int ticks = ActionMotionLibrary.SynthesisTicks(asset);
                var untilStand = TickLength * ticks + StandDelay;
                if (untilStand > TimeSpan.Zero) await Delay(untilStand).ConfigureAwait(false);
                if (!IsCurrent(entity, run)) return;
                // The effect is over: the crafter stands up though the server's synthesis status lasts a while longer.
                if (entity.AnimationState == RestPosture.StatusSynthesis) entity.StandsThroughSynthesis = true;
                if (own && EffectEnded is { } ended)
                {
                    GordianLog.Debug(LogCategories.Craft, $"Synthesis effect on {entity.ServerId:X8} ended: C2S 0x059.");
                    await ended().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Craft, $"Synthesis effect on {entity.ServerId:X8} failed: {ex.Message}");
            }
            finally
            {
                // The crafter's entry goes with its last synthesis (a despawned crafter is not kept until the zone changes).
                _runs.TryRemove(KeyValuePair.Create(entity, run));
            }
        }
    }
}

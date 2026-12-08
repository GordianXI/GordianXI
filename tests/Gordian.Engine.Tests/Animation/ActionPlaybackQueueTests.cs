// tests/Gordian.Engine.Tests/Animation/ActionPlaybackQueueTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Engine.Animation;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    public class ActionPlaybackQueueTests
    {
        private const uint ActorId = 0x01000001;
        private const uint TargetId = 0x02000002;

        private readonly CombatState _combat = new();
        private readonly WorldState _world = new();
        private readonly ActionPlaybackQueue _queue;
        private readonly List<(WorldEntity Target, HitReaction Reaction)> _landed = new();

        public ActionPlaybackQueueTests()
        {
            _queue = new ActionPlaybackQueue(_combat, _world);
            _queue.HitLanded += (target, reaction) => _landed.Add((target, reaction));
            // Target at the origin facing East (+X); actor 3 yalms East of it, in front.
            _world.UpsertEntity(new WorldEntity(ActorId, 1, EntityType.Player) { Position = new Vector3(3f, 0f, 0f), Hpp = 100 });
            _world.UpsertEntity(new WorldEntity(TargetId, 2, EntityType.Monster) { Position = Vector3.Zero, Direction = 0, Hpp = 100 });
        }

        private static CombatActionResult Result(ActionResolution resolution = ActionResolution.Hit, byte scale = 0, ushort animation = 0) =>
            new() { Resolution = resolution, Scale = scale, Animation = animation };

        private static CombatActionRecord Record(ActionCategory category, uint actionId, params CombatActionResult[] results)
        {
            var record = new CombatActionRecord { ActorId = ActorId, Category = category, ActionId = actionId };
            var target = new CombatActionTargetRecord { TargetId = TargetId };
            target.Results.AddRange(results);
            record.Targets.Add(target);
            return record;
        }

        private static uint FourCc(string s) => (uint)(s[0] | (s[1] << 8) | (s[2] << 16) | (s[3] << 24));

        [Fact]
        public void FourCcOf_ReadsRoutineNamesAndRejectsIds()
        {
            Assert.Equal("atk0", ActionPlaybackQueue.FourCcOf(812348513)); // XiPackets 0x0028 cmd_arg for a basic attack
            Assert.Equal("cabk", ActionPlaybackQueue.FourCcOf(1801609571));
            Assert.Equal(string.Empty, ActionPlaybackQueue.FourCcOf(144)); // a spell id
        }

        [Theory]
        [InlineData(0b000_00, 0f, 0)]
        [InlineData(0b000_01, 0.25f, 0)]
        [InlineData(0b000_10, 0.5f, 0)]
        [InlineData(0b000_11, 1f, 0)]
        [InlineData(0b001_00, 0f, 1)]
        [InlineData(0b111_10, 0.5f, 7)]
        public void Scale_SplitsIntoDistortionAndKnockback(byte scale, float distortion, byte knockback)
        {
            Assert.Equal(distortion, ActionPlaybackQueue.DistortionOf(scale));
            Assert.Equal(knockback, ActionPlaybackQueue.KnockbackLevelOf(scale));
        }

        [Fact]
        public void BasicAttack_PostsOneSwingPerResult()
        {
            _combat.RecordAction(Record(ActionCategory.BasicAttack, 812348513, Result(animation: 0), Result(animation: 1)));

            Assert.Equal(2, _queue.OutstandingCount);
        }

        [Theory]
        [InlineData(ActionCategory.MagicStart, "cabk", ActionMotion.Routine)]
        [InlineData(ActionCategory.MagicStart, "spbk", ActionMotion.Interrupt)]
        [InlineData(ActionCategory.ItemStart, "cait", ActionMotion.Routine)]
        [InlineData(ActionCategory.SkillStart, "cate", ActionMotion.Routine)]
        [InlineData(ActionCategory.RangedStart, "calg", ActionMotion.Routine)]
        public void StartPackets_PlayTheRoutineTheyName(ActionCategory category, string routine, ActionMotion motion)
        {
            var (m, r) = ActionPlaybackQueue.MotionFor(Record(category, FourCc(routine), Result()));

            Assert.Equal(motion, m);
            Assert.Equal(routine, r);
        }

        [Fact]
        public void FinishPackets_PlayTheReleaseAbilityOrStandInSwing()
        {
            Assert.Equal(ActionMotion.CastRelease, ActionPlaybackQueue.MotionFor(Record(ActionCategory.MagicFinish, 144, Result())).Motion);
            Assert.Equal((ActionMotion.Routine, "shit"), ActionPlaybackQueue.MotionFor(Record(ActionCategory.ItemFinish, 4112, Result())));
            Assert.Equal(ActionMotion.Ability, ActionPlaybackQueue.MotionFor(Record(ActionCategory.AbilityFinish, 35, Result())).Motion);
            Assert.Equal(ActionMotion.Swing, ActionPlaybackQueue.MotionFor(Record(ActionCategory.SkillFinish, 32, Result())).Motion);
        }

        /// <summary>
        /// #777: a target that turns invisible keeps its body until the action aimed at it lands, then fades out from the
        /// hit (retail, the maintainer's check, 2026-12-06: the body stays through Invisible's effect).
        /// </summary>
        [Fact]
        public void TargetTurningInvisible_FadesOutWhenTheHitLands()
        {
            _combat.RecordAction(Record(ActionCategory.MagicFinish, 136, Result()));
            Assert.True(_world.TryGetByServerId(TargetId, out var target));

            target.ApplyInvisible(true, wasInView: true);
            _world.UpsertEntity(target); // the 0x00D update: a hit is still to land, so the body stays
            Assert.True(target.KeepsInvisibleBody);
            Assert.True(_queue.HasHitPendingOn(TargetId));

            double before = WorldEntity.ClockSeconds;
            _queue.Update(Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 1.0)); // the fallback shows the hit
            double after = WorldEntity.ClockSeconds;

            Assert.Single(_landed);
            Assert.False(target.KeepsInvisibleBody);
            Assert.False(_queue.HasHitPendingOn(TargetId));
            // The fade runs from the moment the hit was shown.
            Assert.Equal(1f, target.InvisibleBodyOpacity(before));
            Assert.Equal(0f, target.InvisibleBodyOpacity(after + WorldEntity.InvisibleFadeOutSeconds + 1e-6));
        }

        /// <summary>#777: InvisFlag with no action coming (it came after the hit, or a GM hiding) fades the body out at once.</summary>
        [Fact]
        public void TargetTurningInvisible_WithNoHitComing_FadesOutAtOnce()
        {
            Assert.True(_world.TryGetByServerId(TargetId, out var target));

            double before = WorldEntity.ClockSeconds;
            target.ApplyInvisible(true, wasInView: true);
            _world.UpsertEntity(target);
            double after = WorldEntity.ClockSeconds;

            // Fading from the update, not dropped: whole at it, gone a fade later.
            Assert.False(target.KeepsInvisibleBody);
            Assert.Equal(1f, target.InvisibleBodyOpacity(before));
            Assert.Equal(0f, target.InvisibleBodyOpacity(after + WorldEntity.InvisibleFadeOutSeconds + 1e-6));
        }

        [Fact]
        public void StartPackets_ShowNoHits()
        {
            _combat.RecordAction(Record(ActionCategory.MagicStart, FourCc("cabk"), Result()));

            Assert.Equal(0, _queue.OutstandingCount);
        }

        [Fact]
        public void Update_ShowsHitsOfUnanimatedActorAfterFallbackDelay()
        {
            _combat.RecordAction(Record(ActionCategory.BasicAttack, 812348513, Result(scale: 0b000_11)));

            _queue.Update(Stopwatch.GetTimestamp());
            Assert.Empty(_landed); // not yet due

            _queue.Update(Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 1.0));
            var (target, reaction) = Assert.Single(_landed);
            Assert.Equal(TargetId, target.ServerId);
            Assert.Equal(1f, reaction.Distortion);
            Assert.True(reaction.FromFront);
            Assert.Equal(0, _queue.OutstandingCount);

            _queue.Update(Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 2.0));
            Assert.Single(_landed); // shown once
        }

        /// <summary>
        /// A presentation whose result comes from its per-target block shows the first target's at the hit and each next
        /// target's one step later (#773): the queue delivers the later ones as they fall due.
        /// </summary>
        [Fact]
        public void Update_ShowsTheLaterTargetsHitsOneStepApart()
        {
            const uint second = 0x02000003;
            _world.UpsertEntity(new WorldEntity(second, 3, EntityType.Player) { Position = new Vector3(0f, 0f, 2f), Hpp = 100 });
            var record = Record(ActionCategory.MagicFinish, 7, Result());
            var other = new CombatActionTargetRecord { TargetId = second };
            other.Results.Add(Result());
            record.Targets.Add(other);
            _world.RemoveEntity(ActorId); // no animation state takes the request: it waits in the queue alone
            _queue.Dispatch(record);
            var posted = Assert.Single(_queue.Outstanding());

            long start = Stopwatch.GetTimestamp();
            long tick = Stopwatch.Frequency / 60;
            posted.MarkAccepted(start);
            posted.MarkStarted(start, 0, hitTargetStepTicks: 100);
            posted.DeliverHits(start); // the actor's routine reached its hit
            Assert.Equal(new[] { TargetId }, _landed.ConvertAll(l => l.Target.ServerId));

            _queue.Update(start + 99 * tick);
            Assert.Single(_landed);
            Assert.Equal(1, _queue.OutstandingCount);
            _queue.Update(start + 100 * tick);
            Assert.Equal(new[] { TargetId, second }, _landed.ConvertAll(l => l.Target.ServerId));
            Assert.Equal(0, _queue.OutstandingCount);
        }

        [Fact]
        public void AnimatedActorWithNothingToPlay_LandsTheHitAtOnce()
        {
            _combat.RecordAction(Record(ActionCategory.BasicAttack, 812348513, Result()));
            _world.TryGetByServerId(ActorId, out var actor);

            // A model without swing routines or clips: the actor takes the request, plays nothing, and the hit lands.
            actor!.Animation.Advance(0f, AnimationCategory.Combat, 0, new Gordian.Core.Resources.Models.EntityModel());

            Assert.Single(_landed);
            _queue.Update(Stopwatch.GetTimestamp());
            Assert.Equal(0, _queue.OutstandingCount);
        }

        [Fact]
        public void BuildReaction_AttackerBehindTarget_UsesBackPoseAndPushesAway()
        {
            _world.TryGetByServerId(TargetId, out var target);
            var behind = new WorldEntity(3, 3, EntityType.Player) { Position = new Vector3(-2f, 0f, 0f) };

            var reaction = ActionPlaybackQueue.BuildReaction(behind, target!, new ActionHit(TargetId, Result(scale: 0b010_01)), 0);

            Assert.False(reaction.FromFront);
            Assert.Equal(0.25f, reaction.Distortion);
            Assert.Equal(2, reaction.KnockbackLevel);
            Assert.Equal(1f, reaction.PushDirectionX, 3); // away from the attacker: East
            Assert.Equal(0f, reaction.PushDirectionZ, 3);
        }

        /// <summary>#637: the bearing is clockwise from the actor's heading, so a target on its right is a quarter turn.</summary>
        [Theory]
        [InlineData(0, 3f, 0f, 0f)]      // facing East, target East: in front
        [InlineData(0, 0f, -3f, 90f)]    // facing East, target South: on its right
        [InlineData(0, -3f, 0f, 180f)]   // behind
        [InlineData(0, 0f, 3f, 270f)]    // target North: on its left
        [InlineData(64, 0f, -3f, 0f)]    // facing South, target South: in front
        [InlineData(64, 3f, 0f, 270f)]   // facing South, target East: on its left
        public void BearingOf_IsClockwiseFromTheActorsFacing(byte direction, float targetX, float targetZ, float expectedDegrees)
        {
            var actor = new WorldEntity(3, 3, EntityType.Monster) { Position = Vector3.Zero, Direction = direction };
            var target = new WorldEntity(4, 4, EntityType.Player) { Position = new Vector3(targetX, 0f, targetZ) };

            float bearing = ActionPlaybackQueue.BearingOf(actor, target)!.Value;

            Assert.Equal(expectedDegrees, bearing * (180f / MathF.PI), 2);
        }

        /// <summary>
        /// #637: a basic attack carries its target's bearing to the actor, whose model plays the direction swing for it. The
        /// actor faces East with the target West of it, so the target is behind: <c>atss</c>.
        /// </summary>
        [Fact]
        public void BasicAttack_PlaysTheDirectionSwingForWhereTheTargetStands()
        {
            Assert.True(_world.TryGetByServerId(ActorId, out var actor));
            var model = new EntityModel { Name = "Test" };
            foreach (var clip in new[] { "idl", "btl", "at0", "at6" })
            {
                model.Animations[clip] = new AnimationClip { Name = clip, KeyFrameDuration = 1f, NumFrames = 31 };
            }
            foreach (var (name, clip) in new[] { ("ati0", "at0"), ("atnn", "at0"), ("atss", "at6") })
            {
                byte[] payload = MotionRoutineBuilder.Routine(60,
                    MotionRoutineBuilder.PlayClip(clip + "?", 30, 60, 12, 20, 1),
                    MotionRoutineBuilder.Link(0x03, "dada", 30));
                model.RawMotionRoutines[name] = MotionRoutineDecoder.Decode(payload, name)!;
            }
            model.RebuildMotionRoutines();
            actor!.Animation.Advance(0f, AnimationCategory.Combat, 0, model);

            _combat.RecordAction(Record(ActionCategory.BasicAttack, 812348513, Result()));
            actor.Animation.Advance(1f / 60f, AnimationCategory.Combat, 0, model);

            Assert.Equal("atss", actor.Animation.ActiveRoutine!.Name);
            Assert.Equal(MathF.PI, actor.Animation.ActiveRequest!.TargetBearingRadians!.Value, 3);
        }

        [Fact]
        public void BearingOf_IsUnknownWithoutBothEntitiesOrOnTheSameSpot()
        {
            var actor = new WorldEntity(3, 3, EntityType.Monster) { Position = Vector3.Zero };
            Assert.Null(ActionPlaybackQueue.BearingOf(actor, null));
            Assert.Null(ActionPlaybackQueue.BearingOf(null, actor));
            Assert.Null(ActionPlaybackQueue.BearingOf(actor, actor));
            Assert.Null(ActionPlaybackQueue.BearingOf(actor, new WorldEntity(4, 4, EntityType.Player) { Position = Vector3.Zero }));
        }

        [Fact]
        public void Dispose_StopsListening()
        {
            _queue.Dispose();
            _combat.RecordAction(Record(ActionCategory.BasicAttack, 812348513, Result()));

            Assert.Equal(0, _queue.OutstandingCount);
        }
    }
}

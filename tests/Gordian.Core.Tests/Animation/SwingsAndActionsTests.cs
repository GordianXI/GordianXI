// tests/Gordian.Core.Tests/Animation/SwingsAndActionsTests.cs
using System.Diagnostics;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// Melee rounds next to other actions (#877): a melee swing never holds up a weapon skill, job ability or spell, and
    /// never plays over one; a skill's start packet (<c>cate</c>) moves no body.
    /// </summary>
    public class SwingsAndActionsTests
    {
        private const float Tick = 1f / 60f;

        private sealed class CountingSink : IActionHitSink
        {
            public int Deliveries { get; private set; }
            public void DeliverHits(ActionRequest request, int first, int count) => Deliveries++;
        }

        private static AnimationClip Clip(string name, float seconds) => new()
        {
            Name = name,
            KeyFrameDuration = 1f,
            NumFrames = (int)(seconds * 30f) + 1
        };

        /// <summary>A character with a 98-tick swing <c>ati0</c>, a job ability clip <c>cm0</c> and the generic chant <c>cast</c>.</summary>
        private static EntityModel Model()
        {
            var model = new EntityModel { Name = "Test", IsCharacter = true };
            foreach (var name in new[] { "idl", "btl", "wlk", "run" }) model.Animations[name] = Clip(name, 1f);
            model.Animations["at0"] = Clip("at0", 98 / 60f);
            model.Animations["cm0"] = Clip("cm0", 1f);
            model.Animations["mb0"] = Clip("mb0", 0.55f);
            model.RawMotionRoutines["ati0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(98,
                MotionRoutineBuilder.PlayClip("at0?", 36, 98, 12, 20, 1),
                MotionRoutineBuilder.Link(0x03, "dada", 62)), "ati0")!;
            model.RawMotionRoutines["cast"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(33,
                MotionRoutineBuilder.PlayClip("mb0?", 0, 33, 16, 10, 63)), "cast")!;
            model.RebuildMotionRoutines();
            return model;
        }

        private static ActionRequest Swing(IActionHitSink sink) => new()
        {
            Motion = ActionMotion.Swing,
            Category = ActionCategory.BasicAttack,
            Hits = [new ActionHit(2, default)],
            Sink = sink,
            ReceivedTimestamp = Stopwatch.GetTimestamp()
        };

        private static ActionRequest Ability() => new()
        {
            Motion = ActionMotion.Ability,
            Category = ActionCategory.AbilityFinish,
            Hits = [],
            ReceivedTimestamp = Stopwatch.GetTimestamp()
        };

        private static EntityAnimationState Engaged(EntityModel model)
        {
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);
            return state;
        }

        /// <summary>
        /// An action that comes while a swing plays starts at once, the swing's hit shown then: waiting for the swing made
        /// Upheaval 0.5-0.75 s late (LSB, 2026-12-06 and 2026-12-09).
        /// </summary>
        [Fact]
        public void ActionCutsTheSwingPlaying()
        {
            var model = Model();
            var state = Engaged(model);
            var sink = new CountingSink();
            state.EnqueueAction(Swing(sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal("ati0", state.ActiveRoutine?.Name);

            state.EnqueueAction(Ability());
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("cm0", state.ActiveRoutine?.Name);
            Assert.Equal(1, sink.Deliveries);
        }

        /// <summary>Swings waiting behind the one playing are dropped with their hits shown when an action comes.</summary>
        [Fact]
        public void ActionDropsTheSwingsWaiting()
        {
            var model = Model();
            var state = Engaged(model);
            var sink = new CountingSink();
            state.EnqueueAction(Swing(sink));
            state.EnqueueAction(Swing(sink));
            state.EnqueueAction(Ability());
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("cm0", state.ActiveRoutine?.Name);
            Assert.Equal(0, state.QueuedActionCount);
            Assert.Equal(2, sink.Deliveries);
        }

        /// <summary>
        /// A melee round that comes while an action plays draws no swing: its result shows at once, as retail shows only
        /// the damage number (Weapon Bash, Upheaval, LSB, 2026-12-06 and 2026-12-09).
        /// </summary>
        [Fact]
        public void SwingDuringAnActionIsNotDrawn()
        {
            var model = Model();
            var state = Engaged(model);
            state.EnqueueAction(Ability());
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            int serial = state.ActionSerial;

            var sink = new CountingSink();
            state.EnqueueAction(Swing(sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("cm0", state.ActiveRoutine?.Name);
            Assert.Equal(serial, state.ActionSerial);
            Assert.Equal(0, state.QueuedActionCount);
            Assert.Equal(1, sink.Deliveries);
        }

        /// <summary>A melee round that comes behind an action still waiting to start draws no swing either.</summary>
        [Fact]
        public void SwingBehindAWaitingActionIsNotDrawn()
        {
            var model = Model();
            var state = Engaged(model);
            var sink = new CountingSink();
            state.EnqueueAction(Ability());
            state.EnqueueAction(Swing(sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("cm0", state.ActiveRoutine?.Name);
            Assert.Equal(0, state.QueuedActionCount);
            Assert.Equal(1, sink.Deliveries);
        }

        /// <summary>A chant gives way to a swing as before: one whose release never comes does not hide the swings.</summary>
        [Fact]
        public void SwingEndsAChant()
        {
            var model = Model();
            var state = Engaged(model);
            state.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Routine,
                Routine = "cabk",
                Category = ActionCategory.MagicStart,
                Hits = [],
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal("cast", state.ActiveRoutine?.Name);

            var sink = new CountingSink();
            state.EnqueueAction(Swing(sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("ati0", state.ActiveRoutine?.Name);
            Assert.Equal(0, sink.Deliveries);
        }

        /// <summary>A counter is not an action that takes the body from swings: a swing after it still plays.</summary>
        [Fact]
        public void SwingAfterACounterStillPlays()
        {
            var model = Model();
            var state = Engaged(model);
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.Counter, ReceivedTimestamp = Stopwatch.GetTimestamp() });
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            var sink = new CountingSink();
            state.EnqueueAction(Swing(sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal(1, state.QueuedActionCount);
            Assert.Equal(0, sink.Deliveries);
        }

        /// <summary>
        /// A character's weapon skill start (<c>cate</c>) is not a chant: it plays nothing, where the generic chant <c>cast</c>
        /// stood in and raised the weapon about 0.25 s before retail moved (#877). A monster keeps the chant.
        /// </summary>
        [Fact]
        public void SkillStartPlaysNoChant()
        {
            var model = Model();
            var state = Engaged(model);
            var start = new ActionRequest
            {
                Motion = ActionMotion.Routine,
                Routine = SchedulerKeys.SkillUse,
                Category = ActionCategory.SkillStart,
                Hits = [],
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            };
            Assert.Null(state.ResolveRoutine(model, start, isMoving: false).Routine);
            Assert.Equal("cast", state.ResolveRoutine(model, new ActionRequest { Motion = ActionMotion.Routine, Routine = "cabk" }, false).Routine?.Name);
            model.IsCharacter = false;
            Assert.Equal("cast", state.ResolveRoutine(model, start, isMoving: false).Routine?.Name);
        }
    }
}

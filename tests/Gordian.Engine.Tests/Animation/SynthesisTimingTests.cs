// tests/Gordian.Engine.Tests/Animation/SynthesisTimingTests.cs
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.World;
using Gordian.Engine.Animation;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    /// <summary>
    /// The synthesis timing (#1158): the crafter sits a moment after S2C 0x030, the effect starts 2.65 s in, and when it
    /// ends the crafter stands up though its status is still 44, and the character's own synthesis sends C2S 0x059.
    /// </summary>
    public class SynthesisTimingTests
    {
        private const uint Me = 0x0100, Other = 0x0200;

        /// <summary>
        /// A clock the test advances: each wait the controller starts is held until the test releases it. A release runs the
        /// controller's continuation inline, so whatever follows that wait has happened when <see cref="Release"/> returns.
        /// </summary>
        private sealed class Clock
        {
            private readonly List<(TimeSpan Wait, TaskCompletionSource Done)> _waits = new();

            public Task Delay(TimeSpan wait)
            {
                var done = new TaskCompletionSource();
                lock (_waits) _waits.Add((wait, done));
                return done.Task;
            }

            /// <summary>Waits for the controller's next wait and returns its length, leaving it running.</summary>
            public TimeSpan Next(int index)
            {
                Assert.True(SpinWait.SpinUntil(() => { lock (_waits) return _waits.Count > index; }, TimeSpan.FromSeconds(5)), $"wait {index} never started");
                lock (_waits) return _waits[index].Wait;
            }

            /// <summary>Ends wait <paramref name="index"/>.</summary>
            public void Release(int index)
            {
                Next(index);
                TaskCompletionSource done;
                lock (_waits) done = _waits[index].Done;
                done.SetResult();
            }
        }

        private sealed class Fixture
        {
            public readonly CombatState Combat = new();
            public readonly CraftingState Crafting = new();
            public readonly WorldState World = new();
            public readonly WorldEntity Mine = new(Me, 10, EntityType.Player) { Hpp = 100 };
            public readonly WorldEntity Theirs = new(Other, 20, EntityType.Player) { Hpp = 100 };
            public readonly SynthesisAnimationController Controller = new();
            public readonly Clock Clock = new();
            public int Ended;

            public Fixture(ActionMotionLibrary library)
            {
                World.UpsertEntity(Mine);
                World.UpsertEntity(Theirs);
                Controller.Library = library;
                Controller.Delay = Clock.Delay;
                Controller.EffectEnded = () =>
                {
                    Interlocked.Increment(ref Ended);
                    return Task.CompletedTask;
                };
                Controller.Attach(Combat, Crafting, World, new LocalPlayerState { ServerId = Me });
            }

            public void Start(uint id, ushort index, byte type = 0) =>
                Combat.SetCraftEffect(new CraftEffectInfo(id, index, SynthesisEffect.Ice, type, RestPosture.StatusSynthesis, 0));
        }

        private static AnimationCategory Pose(WorldEntity entity) => AnimationStateClassifier.Classify(entity, isEngaged: false);

        private static ActionMotionLibrary? RetailLibrary()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory!);
            rm.InitializeFileTable();
            return new ActionMotionLibrary(rm.LoadDatBytesByFileId);
        }

        /// <summary>Retail's crafter starts down 0.35 s after the packet; until then it stands, though its status is already 44.</summary>
        [Fact]
        public void TheCrafter_SitsAfterTheSitDelay()
        {
            var f = new Fixture(new ActionMotionLibrary(_ => null));
            f.Start(Other, 20);

            Assert.Equal(RestPosture.StatusSynthesis, f.Theirs.AnimationState);
            Assert.Equal(AnimationCategory.Idle, Pose(f.Theirs));
            Assert.Equal(TimeSpan.FromSeconds(SynthesisAnimationController.SitDelaySeconds), f.Clock.Next(0));
            f.Clock.Release(0);
            Assert.Equal(TimeSpan.FromSeconds(SynthesisAnimationController.EffectDelaySeconds - SynthesisAnimationController.SitDelaySeconds), f.Clock.Next(1));
            Assert.Equal(AnimationCategory.Healing, Pose(f.Theirs));
        }

        /// <summary>
        /// When the effect's main has run (Ice success: 761 ticks), the crafter stands up while its status is still 44, and only
        /// the character's own synthesis sends C2S 0x059 then; the status leaving 44 ends the stand-through.
        /// </summary>
        [Theory]
        [InlineData(Me, 10, 1)]
        [InlineData(Other, 20, 0)]
        public void WhenTheEffectEnds_TheCrafterStands_AndOnlyItsOwnSends0x059(uint id, ushort index, int ended)
        {
            var library = RetailLibrary();
            if (library == null) return;
            var f = new Fixture(library);
            var crafter = id == Me ? f.Mine : f.Theirs;
            f.Start(id, index);
            f.Clock.Release(0);
            f.Clock.Release(1);

            Assert.Equal(TimeSpan.FromTicks(f.Controller.TickLength.Ticks * 761) + TimeSpan.FromSeconds(SynthesisAnimationController.StandDelaySeconds),
                f.Clock.Next(2));
            Assert.Equal(AnimationCategory.Healing, Pose(crafter));
            Assert.Equal(0, f.Ended);
            f.Clock.Release(2);
            Assert.True(SpinWait.SpinUntil(() => crafter.StandsThroughSynthesis && f.Ended == ended, TimeSpan.FromSeconds(5)));
            Assert.Equal(AnimationCategory.Idle, Pose(crafter));
            Assert.Equal(RestPosture.StatusSynthesis, crafter.AnimationState);

            Assert.Equal(0, f.Controller.RunningCount);
            crafter.AnimationState = 0;
            Assert.False(crafter.StandsThroughSynthesis);
            crafter.AnimationState = RestPosture.StatusSynthesis;
            Assert.Equal(AnimationCategory.Healing, Pose(crafter));
        }

        /// <summary>A crafter's next synthesis makes the waits of the one before stand down: its end does not stand the crafter up.</summary>
        [Fact]
        public void ALaterSynthesis_OverridesTheEarlierOnesTimers()
        {
            var library = RetailLibrary();
            if (library == null) return;
            var f = new Fixture(library);
            f.Start(Me, 10);
            f.Clock.Release(0);
            f.Clock.Release(1);
            f.Clock.Next(2);
            f.Start(Me, 10, type: 1);
            f.Clock.Release(3);

            f.Clock.Release(2);
            Assert.Equal(1, f.Controller.RunningCount);
            Assert.False(f.Mine.StandsThroughSynthesis);
            Assert.Equal(0, f.Ended);
            Assert.Equal(AnimationCategory.Healing, Pose(f.Mine));
        }

        /// <summary>Only status 44 stands through: a crafter flagged from a synthesis that then rests (33) sits.</summary>
        [Fact]
        public void StandingThrough_AppliesToTheSynthesisStatusOnly()
        {
            var entity = new WorldEntity(Other, 20, EntityType.Player) { Hpp = 100, AnimationState = RestPosture.StatusSynthesis, StandsThroughSynthesis = true };
            Assert.Equal(AnimationCategory.Idle, Pose(entity));
            entity.AnimationState = RestPosture.StatusHealing;
            entity.StandsThroughSynthesis = true;
            Assert.Equal(AnimationCategory.Healing, Pose(entity));
        }
    }
}

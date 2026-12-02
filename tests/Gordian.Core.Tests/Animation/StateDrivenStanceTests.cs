// tests/Gordian.Core.Tests/Animation/StateDrivenStanceTests.cs
using System.IO;
using Gordian.Core.Animation;
using Gordian.Core.Resources;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// State-driven models rest in their open stance (round 1 E7): the Synergy Furnace, sent with sub-animation 5, idles on
    /// <c>1dl</c> (cap raised) instead of the Hpemde rule's closed <c>2dl</c>. Skipped without the game install.
    /// </summary>
    public class StateDrivenStanceTests
    {
        private const string GameDirectory = @"G:\Program Files (x86)\PlayOnline\SquareEnix\FINAL FANTASY XI";

        [Fact]
        public void SynergyFurnace_RestsOpen()
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var furnace = EntityModelLoader.LoadMonsterModel(2348, rm.LoadDatBytesByFileId)!;
            Assert.True(NpcStanceResolver.IsStateDriven(furnace));
            byte stance = NpcStanceResolver.ResolveEffectiveStance(furnace, 5);
            Assert.Equal(1, stance);
            Assert.Same(furnace.Animations["1dl0"], NpcStanceResolver.ResolveTargetClip(furnace, AnimationCategory.Idle, stance));
            Assert.Equal(2, NpcStanceResolver.ResolveEffectiveStance(furnace, 2));

            // A Hpemde-like family that is not state-driven keeps its rule.
            var homePoint = EntityModelLoader.LoadMonsterModel(51, rm.LoadDatBytesByFileId)!;
            Assert.False(NpcStanceResolver.IsStateDriven(homePoint));
        }

        /// <summary>
        /// #582: a dropped casket (blue 965, brown 966) spawns with sub-animation 4 and rests closed on <c>idl</c>; first seen
        /// on 5 (a casket already open when it comes into range) it rests open without its opening.
        /// </summary>
        [Theory]
        [InlineData(965u)]
        [InlineData(966u)]
        public void Casket_SpawnsClosed_AndOpensThroughItsOpeningClip(uint modelId)
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var casket = EntityModelLoader.LoadMonsterModel(modelId, rm.LoadDatBytesByFileId)!;
            Assert.True(NpcStanceResolver.IsStateDriven(casket));

            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(casket, 4));
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(casket, 0));
            Assert.Same(casket.Animations["idl0"], NpcStanceResolver.ResolveTargetClip(casket, AnimationCategory.Idle, 0));
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(casket, 1));
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(casket, 5));
            Assert.Same(casket.Animations["1dl0"], NpcStanceResolver.ResolveTargetClip(casket, AnimationCategory.Idle, 1));

            var opening = NpcStanceResolver.ResolveStateTransitionRoutine(casket, 0, 1);
            Assert.NotNull(opening);
            Assert.Equal("sp00", opening!.Name);
            Assert.StartsWith("op0", opening.Segments[0].ClipName);

            // First seen open on 5: open at once, without the opening.
            var state = new EntityAnimationState();
            state.Advance(1f / 60f, AnimationCategory.Idle, 5, casket);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);

            // Whatever the classifier makes of it (engaged, moving), an open casket stays open: its stance lists for those
            // categories fall back to idl, the closed lid (#582 round 1: "it closed and never opened again").
            foreach (var category in new[] { AnimationCategory.Combat, AnimationCategory.Walk, AnimationCategory.Run, AnimationCategory.Idle })
            {
                for (int i = 0; i < 30; i++) state.Advance(1f / 60f, category, 5, casket);
                Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
                Assert.Equal(AnimationCategory.Idle, state.Current);
            }
        }

        /// <summary>
        /// Opened in view (1, or 5 as the maintainer's local LandSandBoat sends it, 2026-12-01, #707), a casket plays the
        /// routine <c>sp00</c> (the opening clip <c>op0</c>, with its sound and glow since #710) into the open <c>1dl</c>.
        /// </summary>
        [Theory]
        [InlineData(965u, (byte)1)]
        [InlineData(965u, (byte)5)]
        [InlineData(966u, (byte)1)]
        [InlineData(966u, (byte)5)]
        public void Casket_OpenedInView_PlaysItsOpeningIntoTheOpenStance(uint modelId, byte opened)
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var casket = EntityModelLoader.LoadMonsterModel(modelId, rm.LoadDatBytesByFileId)!;
            var opening = NpcStanceResolver.ResolveStateTransitionRoutine(casket, 0, 1)!;

            var state = new EntityAnimationState();
            state.Advance(1f / 60f, AnimationCategory.Idle, 4, casket);
            Assert.Equal(0, state.CurrentStance);
            state.Advance(1f / 60f, AnimationCategory.Idle, opened, casket);
            Assert.Same(opening, state.ActiveRoutine);
            for (int i = 0; i < opening.TotalTicks + 60; i++) state.Advance(1f / 60f, AnimationCategory.Idle, opened, casket);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>
        /// #582 round 3: retail sends a casket 4 as it appears, 5 as it is opened and 6 once that event ends. The casket's
        /// <c>ids2</c> sets the open stance like <c>ids1</c>, so it stays open on 6 (the first rule shut the lid there). In view,
        /// 5 plays the opening <c>sp00</c> (#707), whose held <c>op1</c> keeps the lid open until it rests on <c>1dl</c>.
        /// </summary>
        [Theory]
        [InlineData(965u)]
        [InlineData(966u)]
        public void Casket_StaysOpenThroughRetailsSequence(uint modelId)
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var casket = EntityModelLoader.LoadMonsterModel(modelId, rm.LoadDatBytesByFileId)!;
            Assert.Equal(0, casket.RawMotionRoutines["ids0"].Stance);
            Assert.Equal(1, casket.RawMotionRoutines["ids1"].Stance);
            Assert.Equal(1, casket.RawMotionRoutines["ids2"].Stance);
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(casket, 6));
            Assert.Equal(1, NpcStanceResolver.ResolveEffectiveStance(casket, 2));

            var state = new EntityAnimationState();
            for (int i = 0; i < 120; i++) state.Advance(1f / 60f, AnimationCategory.Idle, 4, casket);
            for (int i = 0; i < 120; i++) state.Advance(1f / 60f, AnimationCategory.Idle, 5, casket);
            Assert.Equal("sp00", state.ActiveRoutine?.Name);
            Assert.NotSame(casket.Animations["idl0"], state.CurrentClip);

            // 6 arrives while the opening plays: it plays on, and the lid stays open.
            for (int i = 0; i < 120; i++) state.Advance(1f / 60f, AnimationCategory.Idle, 6, casket);
            Assert.Equal("sp00", state.ActiveRoutine?.Name);
            Assert.NotSame(casket.Animations["idl0"], state.CurrentClip);
            for (int i = 0; i < 600; i++) state.Advance(1f / 60f, AnimationCategory.Idle, 6, casket);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>The furnace names its transitions by previous and new state: 0 to 1 is <c>sp01</c>, which plays its appearance clip <c>pop</c>.</summary>
        [Fact]
        public void SynergyFurnace_TransitionIsNamedByBothStates()
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var furnace = EntityModelLoader.LoadMonsterModel(2348, rm.LoadDatBytesByFileId)!;
            var routine = NpcStanceResolver.ResolveStateTransitionRoutine(furnace, 0, 1)!;
            Assert.Equal("sp01", routine.Name);
            Assert.StartsWith("pop", routine.Segments[0].ClipName);
        }
    }
}

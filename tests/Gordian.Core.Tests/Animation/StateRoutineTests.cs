// tests/Gordian.Core.Tests/Animation/StateRoutineTests.cs
using System.Diagnostics;
using System.IO;
using Gordian.Core.Animation;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// State routines (#710): a model plays <c>ini&lt;n&gt;</c> as its sub-animation state becomes n and <c>init</c> as it
    /// returns to 0. A worm (model 424) sinks with <c>ini1</c> and stays under, and comes up with <c>init</c> when it is shown
    /// again, not on the later 0 (retail on LandSandBoat, West Ronfaure, 2026-12-01).
    /// </summary>
    public class StateRoutineTests
    {
        private const float Tick = 1f / 60f;
        private const string GameDirectory = @"G:\Program Files (x86)\PlayOnline\SquareEnix\FINAL FANTASY XI";

        private static AnimationClip Clip(string name, float seconds) => new()
        {
            Name = name,
            KeyFrameDuration = 1f,
            NumFrames = (int)(seconds * 30f) + 1
        };

        /// <summary>The worm's shape: <c>init</c> plays <c>sp0</c> from tick 36 for 150 ticks, <c>ini1</c> plays <c>sp1</c> for 100.</summary>
        private static EntityModel Worm(bool withSubmergedIdle = false)
        {
            var model = new EntityModel { Name = "Worm" };
            foreach (var name in new[] { "idl", "btl" }) model.Animations[name] = Clip(name, 2f);
            model.Animations["sp0"] = Clip("sp0", 2.5f);
            model.Animations["sp1"] = Clip("sp1", 1.67f);
            if (withSubmergedIdle) model.Animations["1dl0"] = Clip("1dl0", 2f);
            model.RawMotionRoutines["init"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(188, MotionRoutineBuilder.PlayClip("sp0?", 36, 150, 0, 40, 1)), "init")!;
            model.RawMotionRoutines["ini1"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(112, MotionRoutineBuilder.PlayClip("sp1?", 0, 100, 40, 40, 1)), "ini1")!;
            model.RebuildMotionRoutines();
            return model;
        }

        private static void Run(EntityAnimationState state, EntityModel model, byte sub, int ticks)
        {
            for (int i = 0; i < ticks; i++) state.Advance(Tick, AnimationCategory.Idle, sub, model);
        }

        /// <summary>A worm that burrowed: <c>ini1</c> played out and the body held on its last pose.</summary>
        private static EntityAnimationState Burrowed(EntityModel worm)
        {
            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);
            Run(state, worm, 1, 200);
            return state;
        }

        [Fact]
        public void ResolveStateEntryRoutine_IsIniForStatesOneToThree_AndInitForZero()
        {
            var worm = Worm();
            Assert.Equal("ini1", NpcStanceResolver.ResolveStateEntryRoutine(worm, 1)?.Name);
            Assert.Equal("init", NpcStanceResolver.ResolveStateEntryRoutine(worm, 0)?.Name);
            Assert.Null(NpcStanceResolver.ResolveStateEntryRoutine(worm, 2));
        }

        [Fact]
        public void Worm_SinksOnOne_AndStaysUnder()
        {
            var worm = Worm();
            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);
            Assert.Same(worm.Animations["idl"], state.CurrentClip);

            Run(state, worm, 1, 1);
            Assert.Equal("ini1", state.ActiveRoutine?.Name);
            Assert.False(state.IsPlayingTransition);

            Run(state, worm, 1, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);
        }

        [Fact]
        public void Worm_ShownAgain_ComesUpAtOnce_AndTheLaterZeroPlaysNothingMore()
        {
            var worm = Worm();
            var state = Burrowed(worm);

            state.NoteShownAgain();
            Run(state, worm, 1, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
            int serial = state.ActionSerial;

            Run(state, worm, 1, 126);   // LandSandBoat sends 0 about 2.1 s after showing it again
            Run(state, worm, 0, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
            Assert.Equal(serial, state.ActionSerial);

            Run(state, worm, 0, 120);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["idl"], state.CurrentClip);
            Assert.True(state.LoopsCurrentClip);

            // The next burrow and surfacing play again (LandSandBoat repeats the cycle every minute or so).
            Run(state, worm, 1, 1);
            Assert.Equal("ini1", state.ActiveRoutine?.Name);
            Run(state, worm, 1, 200);
            state.NoteShownAgain();
            Run(state, worm, 1, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
        }

        /// <summary>
        /// Shown again where it stopped under the ground, the worm's drawn position catches up and the classifier reads a walk
        /// for a few frames (#710 round 1: it then blended straight to idle in 0.3 s). Its <c>init</c> keeps the body.
        /// </summary>
        [Fact]
        public void Worm_ShownAgainWhileItsPositionCatchesUp_KeepsComingUp()
        {
            var worm = Worm();
            var state = Burrowed(worm);

            state.NoteShownAgain();
            for (int i = 0; i < 10; i++) state.Advance(Tick, AnimationCategory.Walk, 1, worm);
            Run(state, worm, 1, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
        }

        [Fact]
        public void Worm_BackToZeroWhileShown_ComesUp()
        {
            var worm = Worm();
            var state = Burrowed(worm);

            Run(state, worm, 0, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
        }

        [Fact]
        public void Worm_ShownAgainTooLongAgo_DoesNotComeUpLate()
        {
            var worm = Worm();
            var state = Burrowed(worm);
            long now = Stopwatch.GetTimestamp();
            state.Clock = () => now;

            state.NoteShownAgain();
            now += (long)((EntityAnimationState.StaleActionSeconds + 1f) * Stopwatch.Frequency);
            Run(state, worm, 1, 1);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
        }

        [Fact]
        public void Worm_ShownAgainWhileUp_PlaysNothing()
        {
            var worm = Worm();
            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);

            state.NoteShownAgain();
            Run(state, worm, 0, 1);
            Assert.Null(state.ActiveRoutine);
        }

        /// <summary>
        /// LandSandBoat sends a worm that comes into range under the ground with 5 (state 1 and the spawn bit): it is drawn
        /// under at once, without sinking, and comes up on 0.
        /// </summary>
        [Fact]
        public void Worm_FirstSeenUnder_RestsUnder_ThenComesUpOnZero()
        {
            var worm = Worm();
            var state = new EntityAnimationState();
            Run(state, worm, 5, 5);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);

            Run(state, worm, 0, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
        }

        /// <summary>
        /// The worm models carry a guard pose <c>gud0</c>, which the Uragnite rule takes for a stance on 5 (#710 round 3: a
        /// worm first seen on 5 stood in its guard pose, where retail draws it under). The state's stance is judged without
        /// the spawn bit.
        /// </summary>
        [Fact]
        public void Worm_WithAGuardPose_FirstSeenOnFive_RestsUnder()
        {
            var worm = Worm();
            worm.Animations["gud0"] = Clip("gud0", 0.03f);
            var state = new EntityAnimationState();
            Run(state, worm, 5, 5);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);

            Run(state, worm, 0, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
        }

        /// <summary>
        /// With the guard pose, the spawn bit alone changes the stance the Uragnite rule reads (5 is stance 1, 1 is 0): first
        /// seen under on 5 and then sent 1, or on 1 and then sent 5, the worm stays under (#710 round 4: it played its sink or
        /// rise clip as a stance transition and stood up).
        /// </summary>
        [Theory]
        [InlineData((byte)5, (byte)1)]
        [InlineData((byte)1, (byte)5)]
        public void Worm_WithAGuardPose_SpawnBitChange_StaysUnder(byte first, byte then)
        {
            var worm = Worm();
            worm.Animations["gud0"] = Clip("gud0", 0.03f);
            var state = new EntityAnimationState();
            Run(state, worm, first, 5);

            Run(state, worm, then, 60);
            Assert.False(state.IsPlayingTransition);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);
        }

        /// <summary>A worm with no <c>init</c> resting under returns to its stance on 0.</summary>
        [Fact]
        public void BurrowedWormWithNoInit_BackToZero_ReturnsToTheStance()
        {
            var worm = WormWithoutInit();
            var state = Burrowed(worm);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);

            Run(state, worm, 0, 30);
            Assert.Same(worm.Animations["idl"], state.CurrentClip);
            Assert.True(state.LoopsCurrentClip);
        }

        /// <summary>
        /// The spawn bit is honoured only on first sight (#707): on a worm already in view, 5 is a change to state 1 and sinks it,
        /// and 4 is a change back to 0 and brings it up. LandSandBoat can carry the bit on later updates too: its casket goes
        /// 4, 5, 6 on the wire (the maintainer's local log, 2026-12-01).
        /// </summary>
        [Fact]
        public void Worm_SpawnBitOnALaterChange_StillPlaysItsRoutines()
        {
            var worm = Worm();
            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);

            Run(state, worm, 5, 1);
            Assert.Equal("ini1", state.ActiveRoutine?.Name);
            Run(state, worm, 5, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);

            Run(state, worm, 4, 1);
            Assert.Equal("init", state.ActiveRoutine?.Name);
        }

        /// <summary>
        /// With the guard pose, a worm seen up and then sent 5 sinks with its <c>ini1</c> as a routine, never through the
        /// guard pose's stance transition (#710 round 4: it played its sink clip as a transition and stood up), and rests under.
        /// </summary>
        [Fact]
        public void Worm_WithAGuardPose_SentFiveWhileUp_SinksAndStaysUnder()
        {
            var worm = Worm();
            worm.Animations["gud0"] = Clip("gud0", 0.03f);
            var state = new EntityAnimationState();
            Run(state, worm, 0, 5);

            Run(state, worm, 5, 1);
            Assert.Equal("ini1", state.ActiveRoutine?.Name);
            for (int i = 0; i < 200; i++)
            {
                Run(state, worm, 5, 1);
                Assert.False(state.IsPlayingTransition);
            }
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);
        }

        /// <summary>First seen while it is shown again (it came into range under, then surfaced before being drawn): it comes up.</summary>
        [Fact]
        public void Worm_FirstSeenJustShownAgain_ComesUp()
        {
            var worm = Worm();
            var entity = new WorldEntity(0x01064012, 18, EntityType.Monster) { IsHidden = true };
            entity.IsHidden = false;

            entity.Animation.Advance(Tick, AnimationCategory.Idle, 1, worm);
            Assert.Equal("init", entity.Animation.ActiveRoutine?.Name);
        }

        /// <summary>The HideFlag clearing is what tells the animation the entity is shown again.</summary>
        [Fact]
        public void WorldEntity_HiddenThenShown_BringsABurrowedWormUp()
        {
            var worm = Worm();
            var entity = new WorldEntity(0x01064012, 18, EntityType.Monster);
            for (int i = 0; i < 10; i++) entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, worm);
            for (int i = 0; i < 200; i++) entity.Animation.Advance(Tick, AnimationCategory.Idle, 1, worm);

            entity.IsHidden = true;
            entity.IsHidden = true;     // repeated updates while hidden
            Assert.Null(entity.Animation.ActiveRoutine);
            entity.IsHidden = false;
            entity.Animation.Advance(Tick, AnimationCategory.Idle, 1, worm);
            Assert.Equal("init", entity.Animation.ActiveRoutine?.Name);
        }

        /// <summary>A state with a stance of its own (<c>1dl</c>) plays its routine instead of the stance transition, then rests on the stance.</summary>
        [Fact]
        public void StateWithAStance_PlaysItsRoutine_ThenRestsOnTheStance()
        {
            var worm = Worm(withSubmergedIdle: true);
            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);

            Run(state, worm, 1, 1);
            Assert.Equal("ini1", state.ActiveRoutine?.Name);
            Assert.False(state.IsPlayingTransition);

            Run(state, worm, 1, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(worm.Animations["1dl0"], state.CurrentClip);
            Assert.True(state.LoopsCurrentClip);
        }

        /// <summary>A model without state routines keeps its stance transition clips (Omega's <c>sp00</c> stand-up).</summary>
        [Fact]
        public void ModelWithoutStateRoutines_KeepsItsTransitionClip()
        {
            var model = new EntityModel { Name = "Omega" };
            foreach (var name in new[] { "idl0", "1dl0", "1lk0", "1un0" }) model.Animations[name] = Clip(name, 2f);
            model.Animations["sp00"] = Clip("sp00", 1f);
            var state = new EntityAnimationState();
            Run(state, model, 0, 10);

            Run(state, model, 1, 1);
            Assert.Null(state.ActiveRoutine);
            Assert.True(state.IsPlayingTransition);
            Assert.Same(model.Animations["sp00"], state.TransitionClip);
        }

        /// <summary>A worm whose state 1 has a routine but whose 0 has none (no <c>init</c>).</summary>
        private static EntityModel WormWithoutInit()
        {
            var model = Worm();
            model.RawMotionRoutines.Remove("init");
            model.RebuildMotionRoutines();
            return model;
        }

        /// <summary>Back on 0 while its sink still plays, with nothing to play for 0: the body returns to the stance, not the sink's end.</summary>
        [Fact]
        public void BackToZeroWhileSinkingWithNoInit_ReturnsToTheStance()
        {
            var worm = WormWithoutInit();
            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);
            Run(state, worm, 1, 20);
            Assert.Equal("ini1", state.ActiveRoutine?.Name);

            Run(state, worm, 0, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["idl"], state.CurrentClip);
            Assert.True(state.LoopsCurrentClip);
        }

        /// <summary>
        /// A state whose routine ends in a looping clip (282's <c>ini3</c> into <c>3tl</c>, 322's <c>ini2</c> into <c>1dl</c>)
        /// rests on that clip looping, not frozen on one frame (#710 round 4); first seen in the state, it loops from the start.
        /// </summary>
        [Fact]
        public void StateRoutineEndingInALoop_RestsLooping()
        {
            var model = Worm();
            model.Animations["lp2"] = Clip("lp2", 1f);
            model.RawMotionRoutines["ini2"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(60, MotionRoutineBuilder.PlayClip("lp2?", 0, 60, 10, 10, 0)), "ini2")!;
            model.RebuildMotionRoutines();
            var state = new EntityAnimationState();
            Run(state, model, 0, 10);

            Run(state, model, 2, 1);
            Assert.Equal("ini2", state.ActiveRoutine?.Name);
            Run(state, model, 2, 120);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(model.Animations["lp2"], state.CurrentClip);
            Assert.True(state.LoopsCurrentClip);

            var fresh = new EntityAnimationState();
            Run(fresh, model, 6, 1);
            Assert.Same(model.Animations["lp2"], fresh.CurrentClip);
            Assert.True(fresh.LoopsCurrentClip);
        }

        /// <summary>
        /// #710 round 5: the opening's glow is a routine of the casket's own DAT (<c>ef00</c>, its generators in Section
        /// 0x05), so the effects of <c>sp00</c> name it, at the tick <c>sp00</c> links it, for the viewport to play on the
        /// casket. Before, the link was followed for its sound and the glow was never drawn.
        /// </summary>
        [Fact]
        public void StateDriven_TransitionRoutine_NamesTheGlowOfItsOwnDat()
        {
            var casket = StateModelBuilder.Casket();
            Assert.Equal(new[] { new RoutineEffectCue(24, "ef00", IsModelRoutine: true) }, casket.GetRoutineEffects("sp00"));
            Assert.True(casket.RawMotionRoutines["ef00"].StartsGenerators);
            Assert.False(casket.RawMotionRoutines["sp00"].StartsGenerators);
        }

        /// <summary>A state-driven model opens through its transition routine, as a routine (#710, #707: its sound comes with it).</summary>
        [Fact]
        public void StateDriven_OpensThroughItsTransitionRoutine_ThenRestsOpen()
        {
            var casket = StateModelBuilder.Casket();
            Assert.True(NpcStanceResolver.IsStateDriven(casket));
            var state = new EntityAnimationState();
            Run(state, casket, 4, 5);
            Assert.Same(casket.Animations["idl0"], state.CurrentClip);

            Run(state, casket, 1, 1);
            Assert.Equal("sp00", state.ActiveRoutine?.Name);
            Assert.False(state.IsPlayingTransition);

            Run(state, casket, 1, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>
        /// #707: a casket in view goes 4, then 5 as it is opened (the maintainer's local LandSandBoat log, 2026-12-01, Treasure
        /// Casket 0x0107428D). The spawn bit on 5 does not hold for an entity already in view: it opens through <c>sp00</c>,
        /// whose sound and glow come with it.
        /// </summary>
        [Fact]
        public void StateDriven_OpenedOnFiveWhileInView_PlaysItsTransitionRoutine()
        {
            var casket = StateModelBuilder.Casket();
            var state = new EntityAnimationState();
            Run(state, casket, 4, 5);
            Assert.Same(casket.Animations["idl0"], state.CurrentClip);

            Run(state, casket, 5, 1);
            Assert.Equal("sp00", state.ActiveRoutine?.Name);
            Run(state, casket, 5, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>
        /// #582 round 3 on the wire (retail, and local LandSandBoat 2026-12-01): 4, then 5 as the casket is opened, then 6 once
        /// the event ends, which arrives while <c>sp00</c> still plays. <c>ids2</c> sets the open stance, so 6 changes nothing:
        /// the opening plays on and the casket rests open.
        /// </summary>
        [Fact]
        public void StateDriven_SixWhileOpening_PlaysOnAndRestsOpen()
        {
            var casket = StateModelBuilder.Casket();
            var state = new EntityAnimationState();
            Run(state, casket, 4, 5);
            Run(state, casket, 5, 40);
            var opening = state.ActiveRoutine;
            Assert.Equal("sp00", opening?.Name);

            Run(state, casket, 6, 10);
            Assert.Same(opening, state.ActiveRoutine);
            Run(state, casket, 6, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>
        /// #710 round 6: a casket opened while off screen (the renderer advances only what it draws) is followed more than
        /// <see cref="EntityAnimationState.StaleActionSeconds"/> after the change arrived, when the player turns to it: it is
        /// open, without playing its opening then.
        /// </summary>
        [Fact]
        public void StateDriven_OpenedWhileOffScreen_RestsOpenWithoutTheRoutine()
        {
            var casket = StateModelBuilder.Casket();
            var state = new EntityAnimationState();
            long now = Stopwatch.GetTimestamp();
            state.Clock = () => now;
            Run(state, casket, 4, 5);

            state.NoteStateChanged();
            now += (long)((EntityAnimationState.StaleActionSeconds + 1f) * Stopwatch.Frequency);
            Run(state, casket, 5, 1);
            Assert.Null(state.ActiveRoutine);
            Run(state, casket, 5, 30);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal(1, state.CurrentStance);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>A change noted just now (the casket in view) still plays its routine.</summary>
        [Fact]
        public void StateDriven_OpenedInViewWithTheChangeNoted_PlaysItsTransitionRoutine()
        {
            var casket = StateModelBuilder.Casket();
            var state = new EntityAnimationState();
            Run(state, casket, 4, 5);

            state.NoteStateChanged();
            Run(state, casket, 5, 1);
            Assert.Equal("sp00", state.ActiveRoutine?.Name);
        }

        /// <summary>
        /// #710 round 6: a worm that burrowed while off screen is under when the player turns to it, without sinking then, and
        /// one that came up meanwhile is up.
        /// </summary>
        [Fact]
        public void Worm_StateChangedWhileOffScreen_IsInTheNewStateWithoutItsRoutine()
        {
            var worm = Worm();
            var state = new EntityAnimationState();
            long now = Stopwatch.GetTimestamp();
            state.Clock = () => now;
            Run(state, worm, 0, 10);

            state.NoteStateChanged();
            now += (long)((EntityAnimationState.StaleActionSeconds + 1f) * Stopwatch.Frequency);
            Run(state, worm, 1, 1);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(worm.Animations["sp1"], state.CurrentClip);
            Assert.False(state.LoopsCurrentClip);

            state.NoteStateChanged();
            now += (long)((EntityAnimationState.StaleActionSeconds + 1f) * Stopwatch.Frequency);
            Run(state, worm, 0, 1);
            Assert.Null(state.ActiveRoutine);
            Run(state, worm, 0, 30);
            Assert.Same(worm.Animations["idl"], state.CurrentClip);
        }

        /// <summary>First seen on 5 (an open casket coming into range), it rests open at once, without its opening.</summary>
        [Fact]
        public void StateDriven_FirstSeenOnFive_RestsOpenWithoutTheRoutine()
        {
            var casket = StateModelBuilder.Casket();
            var state = new EntityAnimationState();

            Run(state, casket, 5, 1);
            Assert.Null(state.ActiveRoutine);
            Run(state, casket, 5, 30);
            Assert.Null(state.ActiveRoutine);
            Assert.Same(casket.Animations["1dl0"], state.CurrentClip);
        }

        /// <summary>
        /// The blue casket's (model 965, file 2265) opening in the retail data (#710 round 5): <c>sp00</c> names its glow
        /// <c>ef00</c> at tick 24 as the model's own routine, and the model's effects carry it. Skipped without the game install.
        /// </summary>
        [Fact]
        public void Casket_RetailOpening_NamesItsGlow()
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var casket = EntityModelLoader.LoadMonsterModel(965, rm.LoadDatBytesByFileId)!;
            Assert.Contains(new RoutineEffectCue(24, "ef00", IsModelRoutine: true), casket.GetRoutineEffects("sp00"));
            Assert.True(rm.GetActorEffects(965)!.Routines["ef00"].Spawns.Count > 0);
        }

        /// <summary>The worm models' routines in the retail data. Skipped without the game install.</summary>
        [Theory]
        [InlineData(424u)]
        [InlineData(425u)]
        public void TunnelWorm_RetailRoutines(uint modelId)
        {
            if (!Directory.Exists(GameDirectory)) return;
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var worm = EntityModelLoader.LoadMonsterModel(modelId, rm.LoadDatBytesByFileId)!;
            Assert.False(NpcStanceResolver.IsStateDriven(worm));
            Assert.Equal(0, NpcStanceResolver.ResolveEffectiveStance(worm, 1));

            var sink = NpcStanceResolver.ResolveStateEntryRoutine(worm, 1)!;
            Assert.StartsWith("sp1", sink.Segments[0].ClipName);
            var rise = NpcStanceResolver.ResolveStateEntryRoutine(worm, 0)!;
            Assert.StartsWith("sp0", rise.Segments[0].ClipName);
            Assert.Equal(36, rise.Segments[0].StartTick);

            var state = new EntityAnimationState();
            Run(state, worm, 0, 10);
            Run(state, worm, 1, 200);
            Assert.Null(state.ActiveRoutine);
            Assert.StartsWith("sp1", state.CurrentClip!.Name);

            // First seen on 5: under, though its guard pose gud0 makes the Uragnite rule read 5 as a stance (round 3).
            var fresh = new EntityAnimationState();
            Run(fresh, worm, 5, 5);
            Assert.StartsWith("sp1", fresh.CurrentClip!.Name);
            Run(fresh, worm, 1, 60);
            Assert.StartsWith("sp1", fresh.CurrentClip!.Name);
        }
    }
}

// tests/Gordian.Core.Tests/Animation/TargetPassTests.cs
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Tests.Resources;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// A presentation's per-target block (ops 0x31 / 0x32) plays once for each target of the action, each pass the block's
    /// length after the one before (#773): its sounds, its effects and its result, on the faster clock of an action on several
    /// targets (<see cref="TargetPasses.SeveralTargetsTimeScale"/>: 0.72 of each tick). Synthetic spell DATs, no game data.
    /// </summary>
    public class TargetPassTests
    {
        /// <summary>
        /// A synthetic Curaga (spell 7, file 2807): <c>main</c> waits on the release (0x3C <c>shwh</c>), opens the block at
        /// tick 4, starts <c>tgt0</c> in it at tick 5 and closes it at 14 (a 10-tick step), then plays sound <c>0404</c>
        /// after it. <c>tgt0</c> spawns the audio generator <c>gs00</c> and plays <c>0303</c> at its tick 0, starts the
        /// shared <c>eis9</c> at 5 and shows the result (<c>mdam</c>) at 20.
        /// </summary>
        private static ActionAsset Curaga()
        {
            byte[] dat = PresentationDatBuilder.Dat(
                PresentationDatBuilder.Section("main", DatSectionType.EffectRoutine, MainPayload()),
                PresentationDatBuilder.Routine("tgt0", 40,
                    MotionRoutineBuilder.Command(0x02, 4, 0, 30, "gs00"),
                    PresentationDatBuilder.TargetSound("0303", 5),
                    MotionRoutineBuilder.Link(0x03, "eis9", 15),
                    MotionRoutineBuilder.Link(0x03, "mdam", 0)),
                PresentationDatBuilder.Section("gs00", DatSectionType.ParticleGenerator, ParticleGeneratorDecoderTests.BuildSyntheticGeneratorPayload(
                    autoRun: false, linkedMeshId: "gsnd", linkedDataType: ParticleLinkedDataType.Audio)),
                PresentationDatBuilder.SoundPointer("gsnd", 3032),
                PresentationDatBuilder.SoundPointer("0303", 3037),
                PresentationDatBuilder.SoundPointer("0404", 3038));
            return new ActionMotionLibrary(id => id == 2807 ? dat : null).Resolve(ActionCategory.MagicFinish, 7, CharacterRace.Unknown)!;
        }

        /// <summary>The synthetic Curaga's <c>main</c> payload (see <see cref="Curaga"/>).</summary>
        private static byte[] MainPayload() =>
            MotionRoutineBuilder.Routine(200, PresentationDatBuilder.TargetBlockMainCommands(PresentationDatBuilder.TargetSound("0404", 0)));

        private static int[] TicksOf(IReadOnlyList<RoutineSoundCue> cues, int sound) =>
            cues.Where(c => c.Choices.Contains(sound)).Select(c => c.Tick).ToArray();

        [Fact]
        public void Decode_GivesTheCommandsInsideTheBlockItsLength()
        {
            var main = MotionRoutineDecoder.Decode(MainPayload(), "main")!;

            Assert.Equal(10, Assert.Single(main.Commands, c => c.Reference == "tgt0").TargetStepTicks);
            Assert.Equal(0, Assert.Single(main.Commands, c => c.Reference == "shwh").TargetStepTicks);
            Assert.Equal(10, Assert.Single(main.SoundCommands, c => c.Name == "tgt0").TargetStepTicks);
            Assert.Equal(0, Assert.Single(main.SoundCommands, c => c.Name == "0404").TargetStepTicks);
        }

        /// <summary>
        /// The block scanner on unusual routines: an unclosed 0x31 opens nothing, a 0x31 followed by another before its 0x32
        /// gives way to the second, a block of no length is no block, and two blocks each give their own length.
        /// </summary>
        [Fact]
        public void Decode_HandlesUnclosedRepeatedEmptyAndSeveralBlocks()
        {
            static int StepOf(byte[] payload, string link) =>
                Assert.Single(MotionRoutineDecoder.Decode(payload, "main")!.Commands, c => c.Reference == link).TargetStepTicks;
            static byte[] Open(int delay) => MotionRoutineBuilder.Command(0x31, 2, delay, 0);
            static byte[] Close(int delay) => MotionRoutineBuilder.Command(0x32, 2, delay, 0);

            Assert.Equal(0, StepOf(MotionRoutineBuilder.Routine(50, Open(1), MotionRoutineBuilder.Link(0x03, "tgt0", 5)), "tgt0"));
            var repeated = MotionRoutineBuilder.Routine(50, Open(1), MotionRoutineBuilder.Link(0x03, "tgt0", 2), Open(1),
                MotionRoutineBuilder.Link(0x03, "tgt1", 6), Close(0));
            Assert.Equal(0, StepOf(repeated, "tgt0"));
            Assert.Equal(7, StepOf(repeated, "tgt1"));
            Assert.Equal(0, StepOf(MotionRoutineBuilder.Routine(50, Open(0), MotionRoutineBuilder.Link(0x03, "tgt0", 0), Close(0)), "tgt0"));
            var two = MotionRoutineBuilder.Routine(80, Open(1), MotionRoutineBuilder.Link(0x03, "tgt0", 4), Close(10),
                Open(2), MotionRoutineBuilder.Link(0x03, "tgt1", 20), Close(0));
            Assert.Equal(5, StepOf(two, "tgt0"));
            Assert.Equal(22, StepOf(two, "tgt1"));
        }

        [Fact]
        public void SceneDecode_GivesTheCommandsInsideTheBlockItsLength()
        {
            var main = Curaga().Effects!.Routines["main"];

            Assert.Equal(10, Assert.Single(main.Commands, c => c.Reference == "tgt0").TargetStepTicks);
            Assert.All(main.Commands.Where(c => c.Reference != "tgt0"), c => Assert.Equal(0, c.TargetStepTicks));
        }

        [Fact]
        public void Build_TheResultStepsFromTheBlock()
        {
            var bank = Curaga().Motion!;
            var caster = PresentationDatBuilder.Caster();

            var main = bank.BuildOnModel(caster, ActionAsset.MainRoutine, severalTargets: true)!;

            Assert.Equal(62, main.HitTicks[0]); // (61 + 5 + 20) x 0.72
            Assert.Equal(7, main.HitTargetStepTicks); // 10 x 0.72
        }

        [Fact]
        public void Sounds_OfTheBlockPlayOncePerTarget_TheOthersOnce()
        {
            var spell = Curaga();
            var caster = PresentationDatBuilder.Caster();

            var three = spell.GetSoundsOnModel(caster, targets: 3);

            Assert.Equal(new[] { 48, 55, 62 }, TicksOf(three, 3037)); // tgt0's sound command: (61 + 5) x 0.72, a 7-tick step
            Assert.Equal(new[] { 48, 55, 62 }, TicksOf(three, 3032)); // tgt0's audio generator
            Assert.Equal(new[] { 54 }, TicksOf(three, 3038)); // after the block: its own clock, once
            // Each pass knows its target (#875: a sound that rides the target plays at that pass's).
            Assert.Equal(new[] { 0, 1, 2 }, three.Where(c => c.Choices.Contains(3037)).Select(c => c.Pass));
            Assert.Equal(0, Assert.Single(three, c => c.Choices.Contains(3038)).Pass);
            Assert.Same(three, spell.GetSoundsOnModel(caster, targets: 3));
        }

        [Fact]
        public void Sounds_ForOneTarget_HaveNoFurtherPasses()
        {
            var spell = Curaga();
            var caster = PresentationDatBuilder.Caster();

            var one = spell.GetSoundsOnModel(caster);

            Assert.Equal(new[] { 66 }, TicksOf(one, 3037)); // after the release's 61-tick wait
            Assert.Equal(new[] { 66 }, TicksOf(one, 3032)); // one pass of the audio generator too
        }

        /// <summary>
        /// The shared routines a presentation starts come once, on the several-target clock: no retail presentation starts one
        /// from its block, whose effects are the effect players' passes.
        /// </summary>
        [Fact]
        public void Effects_ComeOnceOnTheFasterClock()
        {
            var bank = Curaga().Motion!;
            var caster = PresentationDatBuilder.Caster();

            var cues = bank.GetEffectsOnModel(caster, ActionAsset.MainRoutine, severalTargets: true);

            Assert.Equal(51, Assert.Single(cues, c => c.Routine == "eis9").Tick); // (61 + 5 + 5) x 0.72
            Assert.Single(cues, c => c.Routine == "stwh");
        }

        [Fact]
        public void TargetPasses_LeaveListsWithoutSteps()
        {
            IReadOnlyList<RoutineSoundCue> cues = new[] { new RoutineSoundCue(3, new[] { 1 }, 0x0B) };

            Assert.Same(cues, TargetPasses.Of(cues, 4));
            IReadOnlyList<RoutineSoundCue> stepped = new[] { new RoutineSoundCue(3, new[] { 1 }, 0x0B, TargetStepTicks: 5) };
            Assert.Same(stepped, TargetPasses.Of(stepped, 1));
        }

        [Fact]
        public void PlayingThePresentation_GivesTheRequestTheResultStep()
        {
            var spell = Curaga();
            var caster = PresentationDatBuilder.Caster();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, caster);
            var request = new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = spell,
                Hits = [new ActionHit(10, default), new ActionHit(11, default), new ActionHit(12, default)],
                Sink = new RecordingSink(),
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            };

            state.EnqueueAction(request);
            state.Advance(1f / 60f, AnimationCategory.Combat, 0, caster);

            Assert.Equal(62, request.HitTick);
            Assert.Equal(7, request.HitTargetStepTicks);
        }

        private sealed class RecordingSink : IActionHitSink
        {
            public List<(int First, int Count)> Deliveries { get; } = new();
            public void DeliverHits(ActionRequest request, int first, int count) => Deliveries.Add((first, count));
        }

        private static ActionRequest ThreeTargets(RecordingSink sink) => new()
        {
            Category = ActionCategory.MagicFinish,
            Hits = [new ActionHit(10, default), new ActionHit(11, default), new ActionHit(12, default)],
            Sink = sink
        };

        [Fact]
        public void Hits_FollowTheFirstOneStepApart()
        {
            var sink = new RecordingSink();
            var request = ThreeTargets(sink);
            long start = 1_000_000;
            long tick = Stopwatch.Frequency / 60;
            request.MarkStarted(start, 25, hitTargetStepTicks: 10);

            request.DeliverHits(start);
            Assert.True(request.HitsStarted);
            Assert.False(request.HitsDelivered);
            request.DeliverHits(start + 9 * tick);
            request.DeliverHits(start + 10 * tick);
            request.DeliverHits(start + 15 * tick);
            request.DeliverHits(start + 20 * tick);

            Assert.Equal(new[] { (0, 1), (1, 1), (2, 1) }, sink.Deliveries);
            Assert.True(request.HitsDelivered);
            Assert.Equal(11u, request.TargetIdOf(1));
        }

        /// <summary>#777: a body kept under InvisFlag waits for the hit still to land on it, not on another target.</summary>
        [Fact]
        public void HasHitPendingOn_CountsOnlyTheTargetsNotYetShown()
        {
            var request = ThreeTargets(new RecordingSink());
            long start = 1_000_000;
            long tick = Stopwatch.Frequency / 60;
            Assert.True(request.HasHitPendingOn(10) && request.HasHitPendingOn(12));
            Assert.False(request.HasHitPendingOn(13));
            request.MarkStarted(start, 25, hitTargetStepTicks: 10);

            request.DeliverHits(start);
            Assert.False(request.HasHitPendingOn(10));
            Assert.True(request.HasHitPendingOn(11) && request.HasHitPendingOn(12));

            request.DeliverHits(start + 10 * tick);
            Assert.False(request.HasHitPendingOn(11));
            Assert.True(request.HasHitPendingOn(12));
        }

        [Fact]
        public void Hits_LateDeliveryCatchesUp()
        {
            var sink = new RecordingSink();
            var late = ThreeTargets(sink);
            late.MarkStarted(1, 25, hitTargetStepTicks: 10);

            late.DeliverHits(1_000);
            late.DeliverHits(1_000 + Stopwatch.Frequency);

            Assert.Equal(new[] { (0, 1), (1, 2) }, sink.Deliveries);
        }

        [Fact]
        public void Hits_WithoutAStep_ShowAllAtOnce()
        {
            var sink = new RecordingSink();
            var request = ThreeTargets(sink);
            request.MarkStarted(1, 25);

            request.DeliverHits(1_000);
            request.DeliverHits(2_000);

            Assert.Equal(new[] { (0, 3) }, sink.Deliveries);
        }

        /// <summary>
        /// Guard: <see cref="MotionRoutine.Retimed"/> without a segment map copies every property but the two result ones as
        /// they are, so a property added to <see cref="MotionRoutine"/> later is not lost on several-target actions.
        /// </summary>
        [Fact]
        public void Retimed_CopiesEveryOtherProperty()
        {
            var routine = new MotionRoutine
            {
                Name = "main", TotalTicks = 200, Segments = new[] { new MotionSegment("mw1", 1, 60, 10, 20, 1, 1f) },
                HitTicks = new[] { 100 }, HitTargetStepTicks = 10, FlinchTicks = 3, PoseFlashIndex = 1, PoseFlashTicks = 4,
                WeaponChanges = new[] { new WeaponVisibilityChange(2, 0, true) }, ControlLocks = new[] { new ControlLock(0, 60) },
            };

            var copy = routine.Retimed(t => t * 2);

            Assert.Same(routine.Segments, copy.Segments);
            Assert.Equal(new[] { 200 }, copy.HitTicks);
            Assert.Equal(20, copy.HitTargetStepTicks);
            foreach (var property in typeof(MotionRoutine).GetProperties())
            {
                if (property.Name is nameof(MotionRoutine.HitTicks) or nameof(MotionRoutine.HitTargetStepTicks) || !property.CanWrite) continue;
                Assert.Equal(property.GetValue(routine), property.GetValue(copy));
            }
        }
    }
}

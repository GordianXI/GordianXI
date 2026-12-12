// tests/Gordian.Core.Tests/Animation/MotionTraceTests.cs
using System.Collections.Generic;
using System.Diagnostics;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// The motion trace the cutscene capture reads (docs/events/capture-mode.md): starts, ends and finished loops of the
    /// body's motion, with the routine's DAT name and length.
    /// </summary>
    public class MotionTraceTests
    {
        /// <summary>One presented frame at 30 fps: two 60 Hz ticks.</summary>
        private const float Frame = 2f / 60f;

        private static AnimationClip Clip(string name, float seconds) => new()
        {
            Name = name,
            KeyFrameDuration = 1f,
            NumFrames = (int)System.MathF.Round(seconds * 30f) + 1,
        };

        /// <summary>
        /// A model with a 1 s idle; a one-shot 40-tick gesture <c>kesu</c> (clip <c>kn0</c>, as long); <c>oro1</c>, a 96-tick
        /// routine whose one step plays a shorter clip <c>or2</c> (parts <c>or20</c>-<c>or22</c>, 86 ticks: a synthetic step
        /// shorter than its routine); and a talk <c>tlk0</c> whose 30-tick clip loops until replaced (op 0x05 loop
        /// count 0).
        /// </summary>
        private static EntityModel Model()
        {
            var model = new EntityModel { Name = "Test" };
            model.Animations["idl"] = Clip("idl", 1f);
            model.Animations["kn0"] = Clip("kn0", 40 / 60f);
            model.Animations["or2"] = Clip("or2", 86 / 60f);
            model.Animations["tk0"] = Clip("tk0", 30 / 60f);
            model.Animations["ta0"] = Clip("ta0", 53 / 60f);
            model.Animations["ps0"] = Clip("ps0", 210 / 60f);
            model.Animations["or0"] = Clip("or0", 72 / 60f);
            model.Animations["or1"] = Clip("or1", 112 / 60f);
            // As Gondebaud's oro0 (file 32412): or0 for 72 ticks, then or1 (112 ticks) looping until replaced.
            model.RawMotionRoutines["oro0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(184,
                MotionRoutineBuilder.PlayClip("or0?", 72, 72, 10, 0, 1),
                MotionRoutineBuilder.PlayClip("or1?", 0, 112, 10, 0, 0)), "oro0")!;
            model.RawMotionRoutines["kesu"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(40,
                MotionRoutineBuilder.PlayClip("kn0?", 0, 40, 0, 8, 1)), "kesu")!;
            // Two steps, as Gondebaud's tlk0 (file 32400): ta0 for 53 ticks (blend-in 4), then tk0 from tick 53, looping (blend-in 6).
            model.RawMotionRoutines["tlk2"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(83,
                MotionRoutineBuilder.PlayClip("ta0?", 53, 53, 4, 0, 1),
                MotionRoutineBuilder.PlayClip("tk0?", 0, 30, 6, 0, 0)), "tlk2")!;
            // A step shorter than its clip: ps0 runs 210 ticks, the step 206.
            model.RawMotionRoutines["pas0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(206,
                MotionRoutineBuilder.PlayClip("ps0?", 0, 206, 0, 0, 1)), "pas0")!;
            model.RawMotionRoutines["oro1"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(96,
                MotionRoutineBuilder.PlayClip("or2?", 0, 86, 0, 0, 1)), "oro1")!;
            // A step that loops a set number of times: tk0 three times (90 ticks), then kn0.
            model.RawMotionRoutines["cnt3"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(130,
                MotionRoutineBuilder.PlayClip("tk0?", 90, 90, 0, 0, 3),
                MotionRoutineBuilder.PlayClip("kn0?", 0, 40, 0, 0, 1)), "cnt3")!;
            model.RawMotionRoutines["tlk0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(30,
                MotionRoutineBuilder.PlayClip("tk0?", 0, 30, 0, 0, 0)), "tlk0")!;
            model.RebuildMotionRoutines();
            return model;
        }

        private static ActionRequest Gesture(string routine) => new()
        {
            Motion = ActionMotion.EventMotion,
            Routine = routine,
            IsScriptGesture = true,
            ReceivedTimestamp = Stopwatch.GetTimestamp(),
        };

        /// <summary>The traces of <paramref name="frames"/> frames after <paramref name="routine"/> is asked for, each with its frame.</summary>
        private static List<(int Frame, MotionTrace Trace)> Play(string routine, int frames, string? then = null, int thenAt = -1, float step = Frame)
        {
            var model = Model();
            var state = new EntityAnimationState();
            state.Advance(step, AnimationCategory.Idle, 0, model);
            var traces = new List<(int Frame, MotionTrace Trace)>();
            int frame = 0;
            state.AttachTrace(t => traces.Add((frame, t)));
            state.EnqueueAction(Gesture(routine));
            for (frame = 0; frame < frames; frame++)
            {
                if (frame == thenAt && then != null) state.EnqueueAction(Gesture(then));
                state.Advance(step, AnimationCategory.Idle, 0, model);
            }
            return traces;
        }

        private static (int Frame, MotionTrace Trace) Single(List<(int Frame, MotionTrace Trace)> traces, MotionTraceKind kind, MotionTracePart part, string name) =>
            Assert.Single(traces, t => t.Trace.Kind == kind && t.Trace.Part == part && t.Trace.Name == name);

        [Fact]
        public void Attach_ReportsTheIdleAlreadyPlaying_WithItsCompletedLoops()
        {
            var model = Model();
            var state = new EntityAnimationState();
            for (int i = 0; i < 70; i++) state.Advance(Frame, AnimationCategory.Idle, 0, model);

            var idle = Assert.Single(state.AttachTrace(_ => { }));

            Assert.Equal((MotionTracePart.Clip, "idl0", (string?)null, true, 60), (idle.Part, idle.Name, idle.Parent, idle.Loops, idle.LengthTicks)); // the joined stance clip as its DAT part 0
            Assert.Equal(2, idle.Count); // 69 frames of 2 ticks after the first: 138 ticks, two cycles
            Assert.Equal(120, idle.LoopEndTicks);
        }

        [Fact]
        public void OneShotGesture_RoutineAndClipStartTogether_AndEndWhenTheIdleComesBack()
        {
            var traces = Play("kesu", 25);

            Assert.Equal(0, Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "idl0").Frame);
            var routine = Single(traces, MotionTraceKind.Started, MotionTracePart.Routine, "kesu");
            Assert.Equal((0, 40), (routine.Frame, routine.Trace.LengthTicks));
            var clip = Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "kn00");
            Assert.Equal((0, "kesu", false, 40), (clip.Frame, clip.Trace.Parent, clip.Trace.Loops, clip.Trace.LengthTicks));
            // The start frame shows its tick 0 (#966), so its 40 ticks are reached on frame 20, where the idle comes back; the
            // routine ends on the frame after its last clip ends, as retail's does.
            Assert.Equal((20, MotionEndReason.Finished), (Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "kn00").Frame,
                Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "kn00").Trace.Why));
            Assert.Equal(21, Single(traces, MotionTraceKind.Ended, MotionTracePart.Routine, "kesu").Frame);
            Assert.Contains(traces, t => t.Frame == 20 && t.Trace is { Kind: MotionTraceKind.Started, Part: MotionTracePart.Clip, Name: "idl0", Parent: null, Loops: true });
        }

        [Fact]
        public void RoutineLongerThanItsClip_TheClipEndsFirst_TheRoutineWhenTheIdleComesBack()
        {
            // A step shorter than its routine: the clip ends with its step, the routine when its whole length has played.
            var traces = Play("oro1", 60);
            var clipEnd = Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "or20");
            Assert.Equal((43, MotionEndReason.Finished), (clipEnd.Frame, clipEnd.Trace.Why)); // 86 ticks, tick 0 on the start frame
            var routineEnd = Single(traces, MotionTraceKind.Ended, MotionTracePart.Routine, "oro1");
            Assert.Equal((49, MotionEndReason.Finished), (routineEnd.Frame, routineEnd.Trace.Why)); // the frame after its 96 ticks
            Assert.Contains(traces, t => t.Frame == 48 && t.Trace is { Kind: MotionTraceKind.Started, Name: "idl0" });
        }

        [Fact]
        public void StepLoopingASetNumberOfTimes_PlayedToItsDuration_Finishes()
        {
            var traces = Play("cnt3", 50);
            var loopEnd = Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "tk00");
            var next = Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "kn00");
            // The next step takes over on the frame the 90 ticks are reached: the looping step still played its whole length.
            Assert.Equal((next.Frame, MotionEndReason.Finished), (loopEnd.Frame, loopEnd.Trace.Why));
            Assert.Equal(45, loopEnd.Frame); // 90 ticks, tick 0 on the start frame
        }

        [Fact]
        public void LoopingGesture_TheRoutineEndsAfterOnePass_ItsClipLoopsOnUntilReplaced()
        {
            var traces = Play("tlk0", 47, then: "kesu", thenAt: 46);

            var clip = Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "tk00");
            Assert.Equal(("tlk0", true, 30), (clip.Trace.Parent, clip.Trace.Loops, clip.Trace.LengthTicks));
            // Its one 30-tick pass is over on frame 15; the routine ends on the frame after (#966).
            Assert.Equal(16, Single(traces, MotionTraceKind.Ended, MotionTracePart.Routine, "tlk0").Frame);
            var loops = traces.FindAll(t => t.Trace.Kind == MotionTraceKind.Looped && t.Trace.Name == "tk00");
            Assert.Equal(new[] { (15, 1, 30), (30, 2, 60), (45, 3, 90) },
                loops.ConvertAll(l => (l.Frame, l.Trace.Count, l.Trace.LoopEndTicks)).ToArray());
            var replaced = Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "tk00");
            Assert.Equal((46, MotionEndReason.Replaced), (replaced.Frame, replaced.Trace.Why));
            Assert.Equal(46, Single(traces, MotionTraceKind.Started, MotionTracePart.Routine, "kesu").Frame);
        }

        [Fact]
        public void StepThatReachesItsDuration_FinishesEvenAsTheNextStepTakesOverThatFrame()
        {
            var traces = Play("tlk2", 30);

            var first = Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "ta00");
            Assert.Equal((0, (int?)4), (first.Frame, first.Trace.BlendInTicks));
            // Tick 53 is reached on frame 27 (2 ticks a frame, tick 0 on the start frame): ta00 finishes as tk00 starts.
            var ended = Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "ta00");
            Assert.Equal((27, MotionEndReason.Finished), (ended.Frame, ended.Trace.Why));
            var next = Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "tk00");
            Assert.Equal((27, (int?)6), (next.Frame, next.Trace.BlendInTicks));
            Assert.True(traces.IndexOf(ended) < traces.IndexOf(next));
        }

        [Fact]
        public void LaterLoopingStep_PlaysTheWholeFrameItStartsOn()
        {
            // #983, event 3504's oro0: or10 starts on the frame tick 72 is reached and completes its 112-tick loops at routine
            // ticks 182 and 294, as retail's do (frames 91 and 147), not one frame later.
            var traces = Play("oro0", 150);
            Assert.Equal(36, Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "or10").Frame);
            var loops = traces.FindAll(t => t.Trace.Kind == MotionTraceKind.Looped && t.Trace.Name == "or10");
            Assert.Equal(new[] { 91, 147 }, loops.ConvertAll(l => l.Frame).ToArray());
        }

        [Fact]
        public void LaterLoopingStep_LoopsAtTheSameRoutineTick_AtAHigherFrameRate()
        {
            // At 144 fps the step still counts from retail's 2-tick frame grid: or10's first loop ends at oro0 tick 182, first
            // reached on frame 437 (tick 0 on the start frame).
            var traces = Play("oro0", 500, step: 1f / 144f);
            var loop = traces.Find(t => t.Trace.Kind == MotionTraceKind.Looped && t.Trace.Name == "or10");
            Assert.Equal(437, loop.Frame);
        }

        [Fact]
        public void LaterLoopingStep_EnteredPartWayThroughAFrame_TakesTheWholeFrame()
        {
            // tk0 starts at tick 53, reached on frame 27 (tick 54): the whole frame plays on it, so it shows 2 ticks there, not 1,
            // and completes its first 30-tick loop 14 frames later (Gondebaud's tlk0 and tlb0 steps loop where retail's do, #983).
            var traces = Play("tlk2", 50);
            var loop = traces.Find(t => t.Trace.Kind == MotionTraceKind.Looped && t.Trace.Name == "tk00");
            Assert.Equal(41, loop.Frame);
        }

        [Fact]
        public void StepShorterThanItsClip_FinishesAtTheStepsDuration()
        {
            var traces = Play("pas0", 110);
            Assert.Equal(206, Single(traces, MotionTraceKind.Started, MotionTracePart.Clip, "ps00").Trace.LengthTicks); // the step's duration
            // The step's 206 ticks, not the clip's 210: frame 103.
            var ended = Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "ps00");
            Assert.Equal((103, MotionEndReason.Finished), (ended.Frame, ended.Trace.Why));
        }

        [Fact]
        public void IdleAfterAGesture_StartsAsItsBlendBegins_WithTheGesturesBlendOut()
        {
            var traces = Play("kesu", 25);
            var idle = Assert.Single(traces, t => t.Trace is { Kind: MotionTraceKind.Started, Part: MotionTracePart.Clip, Name: "idl0" });
            Assert.Equal((20, (int?)8), (idle.Frame, idle.Trace.BlendInTicks)); // the frame kesu ends, blending over kesu's 8-tick blend-out
        }

        [Fact]
        public void StopRequest_EndsTheRoutineAndItsClip_Stopped()
        {
            var model = Model();
            var state = new EntityAnimationState();
            state.Advance(Frame, AnimationCategory.Idle, 0, model);
            var traces = new List<(int Frame, MotionTrace Trace)>();
            int frame = 0;
            state.AttachTrace(t => traces.Add((frame, t)));
            state.EnqueueAction(Gesture("kesu"));
            for (frame = 0; frame < 10; frame++)
            {
                // The event's 0x50 / 0x5E: stop kesu on frame 5.
                if (frame == 5) state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotionStop, Routine = "kesu", ReceivedTimestamp = Stopwatch.GetTimestamp() });
                state.Advance(Frame, AnimationCategory.Idle, 0, model);
            }
            var routine = Single(traces, MotionTraceKind.Ended, MotionTracePart.Routine, "kesu");
            var clip = Single(traces, MotionTraceKind.Ended, MotionTracePart.Clip, "kn00");
            Assert.Equal((5, MotionEndReason.Stopped), (routine.Frame, routine.Trace.Why));
            Assert.Equal((5, MotionEndReason.Stopped), (clip.Frame, clip.Trace.Why));
        }

        [Fact]
        public void Detached_ReportsNothing()
        {
            var model = Model();
            var state = new EntityAnimationState();
            int calls = 0;
            state.AttachTrace(_ => calls++);
            state.DetachTrace();
            state.EnqueueAction(Gesture("kesu"));
            for (int i = 0; i < 30; i++) state.Advance(Frame, AnimationCategory.Idle, 0, model);
            Assert.Equal(0, calls);
        }

        [Fact]
        public void PendingEventMotion_NamesAGestureNotStartedYet()
        {
            var state = new EntityAnimationState();
            state.EnqueueAction(Gesture("tlk0"));
            Assert.Equal("tlk0", state.PendingEventMotion);
            state.Advance(Frame, AnimationCategory.Idle, 0, Model());
            Assert.Null(state.PendingEventMotion);
        }
    }
}

// tests/Gordian.Engine.Tests/Capture/CaptureGateTests.cs
using System;
using System.Collections.Generic;
using Gordian.Engine.Capture;
using Gordian.Engine.Events;
using Xunit;

namespace Gordian.Engine.Tests.Capture
{
    /// <summary>
    /// The advance gate against the cutscene capture spec's gate cases (all at 30 fps, the prompt shown at frame 0, two
    /// 60 Hz ticks a frame): the frame the gate opens, and the press 15 frames later with the default hold.
    /// </summary>
    public class CaptureGateTests
    {
        private const int TicksPerFrame = 2;

        /// <summary>Something on screen in a gate case: what holds the gate on frame <c>f</c>.</summary>
        private delegate string? Thing(int frame);

        /// <summary>A clip that does not loop, <paramref name="lengthTicks"/> long, started at <paramref name="start"/>: it holds until it ends.</summary>
        private static Thing Motion(int start, int lengthTicks) => f =>
            (f - start) * TicksPerFrame < lengthTicks ? "clip 0x010E7001 tk00" : null;

        /// <summary>A looping clip with a <paramref name="cycleTicks"/> cycle, started at <paramref name="start"/>.</summary>
        private static Thing Loop(int start, int cycleTicks) => f =>
        {
            int elapsed = (f - start) * TicksPerFrame;
            int lastLoopEnd = elapsed / cycleTicks * cycleTicks;
            return CaptureGate.IsLoopSettled(cycleTicks, lastLoopEnd) ? null : "clip 0x010E7001 idl0";
        };

        /// <summary>An effect started at <paramref name="start"/> that never ends.</summary>
        private static Thing Effect(int start) => f =>
            CaptureGate.IsEffectSettled(false, (f - start) * TicksPerFrame) ? null : "effect 0x010E7001 bind";

        /// <summary>A camera move that ends at <paramref name="end"/>.</summary>
        private static Thing Camera(int end) => f => f < end ? "camera" : null;

        /// <summary>
        /// Runs the gate on a prompt from frame 0 with <paramref name="things"/> on screen; returns the frame it opened and
        /// the frame of the press (the frame after the one that planned it), each -1 when none came by frame 1000.
        /// </summary>
        private static (int Open, int Press, bool Forced) Run(CaptureAdvanceMode mode, int modeHold, params Thing[] things)
        {
            var gate = new CaptureGate();
            int open = -1;
            for (int f = 0; f < 1000; f++)
            {
                var holds = new List<string>();
                foreach (var thing in things)
                {
                    if (thing(f) is { } hold) holds.Add(hold);
                }
                var result = gate.Update(CaptureDialogState.Prompt, 6833, holds, mode, CaptureSettings.DefaultHoldFrames, modeHold, false);
                Assert.True(result.Checked);
                if (result.OpenedNow) open = f;
                if (result.State == CaptureGateState.Closed) Assert.NotEmpty(result.HeldBy);
                if (result.PressNext) return (open, f + 1, result.ForcedNext);
            }
            return (open, -1, false);
        }

        private static (int Open, int Press, bool Forced) Gated(params Thing[] things) => Run(CaptureAdvanceMode.Gated, 0, things);

        [Fact]
        public void NothingRunning_OpensAtOnce() => Assert.Equal((0, 15, false), Gated());

        [Fact]
        public void FortyTickClip_OpensWhenItEnds() => Assert.Equal((20, 35, false), Gated(Motion(0, 40)));

        [Fact]
        public void ThirtyTickLoop_OpensAfterTwoSeconds_FourCycles() => Assert.Equal((60, 75, false), Gated(Loop(0, 30)));

        [Fact]
        public void FortyTwoTickLoop_OpensAfterThreeCycles() => Assert.Equal((63, 78, false), Gated(Loop(0, 42)));

        [Fact]
        public void LongLoop_OpensAfterOneCycle() => Assert.Equal((90, 105, false), Gated(Loop(0, 180)));

        [Fact]
        public void IdleStartedLongAgo_IsAlreadySettled() => Assert.Equal((0, 15, false), Gated(Loop(-300, 60)));

        [Fact]
        public void ClipAndCameraMove_OpensWhenTheLaterEnds() => Assert.Equal((35, 50, false), Gated(Motion(0, 40), Camera(35)));

        [Fact]
        public void EffectStillRunning_OpensAtTwoSeconds() => Assert.Equal((60, 75, false), Gated(Effect(0)));

        [Fact]
        public void ClipThatNeverEnds_IsForcedAtTheTimeout() => Assert.Equal((-1, 900, true), Gated(Motion(0, int.MaxValue)));

        [Fact]
        public void HoldMode_PressesNFramesAfterThePrompt_IgnoringTheGate() =>
            Assert.Equal((-1, 10, false), Run(CaptureAdvanceMode.Hold, 10, Motion(0, int.MaxValue)));

        [Fact]
        public void ManualMode_NeverPresses_ButStillOpens() => Assert.Equal((20, -1, false), Run(CaptureAdvanceMode.Manual, 0, Motion(0, 40)));

        [Fact]
        public void ForcedPress_NamesWhatNeverSettled()
        {
            var gate = new CaptureGate();
            CaptureGateFrame result = default;
            for (int f = 0; f < CaptureGate.TimeoutFrames && !result.PressNext; f++)
                result = gate.Update(CaptureDialogState.Prompt, 1, new[] { "clip 0x010E7001 tk00" }, CaptureAdvanceMode.Gated, 15, 0, false);
            Assert.True(result.ForcedNext);
            Assert.Equal(new[] { "clip 0x010E7001 tk00" }, result.HeldBy);
        }

        [Fact]
        public void ChoiceWithNoAnswer_WaitsAndPauses_ThenPressesOnceAnswered()
        {
            var gate = new CaptureGate();
            for (int f = 0; f < 2000; f++)
            {
                var waiting = gate.Update(CaptureDialogState.Choice, 15628, Array.Empty<string>(), CaptureAdvanceMode.Gated, 15, 0, answerQueued: false);
                Assert.Equal((CaptureGateState.Waiting, true, false), (waiting.State, waiting.Pause, waiting.PressNext));
            }
            // The answer arrives long after the hold: the next frame presses, and the wait never counted toward the timeout.
            var answered = gate.Update(CaptureDialogState.Choice, 15628, Array.Empty<string>(), CaptureAdvanceMode.Gated, 15, 0, answerQueued: true);
            Assert.Equal((CaptureGateState.Open, false, true, false), (answered.State, answered.Pause, answered.PressNext, answered.ForcedNext));
        }

        /// <summary>Runs a prompt with <paramref name="heldAt"/> deciding what holds it each frame; returns the press frames (and whether forced).</summary>
        private static List<(int Frame, bool Forced)> Presses(Func<int, bool> heldAt, int frames, int hold = 15, Action<CaptureGate, int>? afterFrame = null)
        {
            var gate = new CaptureGate();
            var presses = new List<(int, bool)>();
            bool pressNext = false, forcedNext = false;
            for (int f = 0; f < frames; f++)
            {
                if (pressNext)
                {
                    presses.Add((f, forcedNext));
                }
                var result = gate.Update(CaptureDialogState.Prompt, 1, heldAt(f) ? new[] { "clip 0x010E7001 tk00" } : Array.Empty<string>(),
                    CaptureAdvanceMode.Gated, hold, 0, false);
                if (pressNext) gate.PressSent();
                (pressNext, forcedNext) = (result.PressNext, result.ForcedNext);
                afterFrame?.Invoke(gate, f);
            }
            return presses;
        }

        [Fact]
        public void SomethingStartingBeforeThePress_ClosesTheGate_AndTheHoldStartsOverWhenItReopens()
        {
            // Open on frame 0, an effect starts on frame 10 and holds it until frame 20: the press comes 15 frames after 20.
            var presses = Presses(f => f >= 10 && f < 20, 40);
            Assert.Equal(new[] { (35, false) }, presses);
        }

        [Fact]
        public void HoldIsAtLeastOneFrame() => Assert.Equal(new[] { (1, false) }, Presses(_ => false, 3, hold: 0)); // open on 0, pressed on 1

        [Fact]
        public void Timeout_CountsFromThePromptAppearing_NotFromTheLastClose()
        {
            // Open for its first 5 frames (hold 15: no press yet), then closed for good: forced 900 frames after the prompt appeared.
            Assert.Equal(new[] { (900, true) }, Presses(f => f >= 5, 950));
        }

        [Fact]
        public void APressThatDoesNotTake_IsRepeatedSixtyFramesLater()
        {
            // Nothing holds it: pressed on frame 15, the same prompt still there, pressed again on 75 and 135.
            Assert.Equal(new[] { (15, false), (75, false), (135, false) }, Presses(_ => false, 150));
        }

        [Fact]
        public void NewPrompt_StartsTheGateOver()
        {
            var gate = new CaptureGate();
            for (int f = 0; f < 10; f++) gate.Update(CaptureDialogState.Prompt, 1, Array.Empty<string>(), CaptureAdvanceMode.Gated, 15, 0, false);
            // A different message without a frame in between: open again from its own frame 0.
            var next = gate.Update(CaptureDialogState.Prompt, 2, Array.Empty<string>(), CaptureAdvanceMode.Gated, 15, 0, false);
            Assert.True(next.OpenedNow);
            var none = gate.Update(CaptureDialogState.None, null, Array.Empty<string>(), CaptureAdvanceMode.Gated, 15, 0, false);
            Assert.False(none.Checked);
        }
    }
}

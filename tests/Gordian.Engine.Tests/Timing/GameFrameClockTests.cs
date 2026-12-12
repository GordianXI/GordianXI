// tests/Gordian.Engine.Tests/Timing/GameFrameClockTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Gordian.Engine.Timing;
using Xunit;

namespace Gordian.Engine.Tests.Timing
{
    /// <summary>
    /// The game clock, stepped as retail was measured to (cutscene capture spec, "Frame rate"): the mean of the four
    /// previous frame durations times 60, truncated, at least 2, nothing carried.
    /// </summary>
    public class GameFrameClockTests
    {
        /// <summary>
        /// Presents frames of the given durations (ms) and returns each frame's step, taken before it as the driver takes it:
        /// step at the frame's start, then the frame ends (its present).
        /// </summary>
        private static List<int> Steps(params double[] durationsMs)
        {
            var clock = new GameFrameClock(0);
            long t = Stopwatch.Frequency; // any start
            clock.NoteFrameEnd(t);
            var steps = new List<int>();
            foreach (double ms in durationsMs)
            {
                steps.Add(clock.Step());
                t += (long)Math.Round(ms / 1000.0 * Stopwatch.Frequency);
                clock.NoteFrameEnd(t);
            }
            return steps;
        }

        private static double[] Repeat(double ms, int count) => Array.ConvertAll(new double[count], _ => ms);

        [Fact]
        public void OnTimeFrames_StepTwo()
        {
            Assert.All(Steps(Repeat(1000.0 / 30, 100)), step => Assert.Equal(2, step));
            // Retail's overshoot (34.0 ms frames, 29.4 fps): still 2, and nothing carried, so the game falls behind real time.
            Assert.All(Steps(Repeat(34.0, 100)), step => Assert.Equal(2, step));
        }

        [Fact]
        public void A200MsHitch_GivesFourStepsOfFour_ThenTwo()
        {
            var durations = new List<double>(Repeat(33.4, 10)) { 200.0 };
            durations.AddRange(Repeat(33.4, 8));
            var steps = Steps(durations.ToArray());
            // The frame that took 200 ms is still stepped 2 (its own duration is not in the mean); the next four average
            // (3 x 33.4 + 200) / 4 = 75.05 ms = 4.5 frames: 4 each; then the hitch leaves the window.
            Assert.Equal(new[] { 2, 4, 4, 4, 4, 2, 2, 2, 2 }, steps.GetRange(10, 9).ToArray());
        }

        [Fact]
        public void TheStepIsTruncated_AndNeverBelowTwo()
        {
            Assert.Equal(new[] { 2, 2, 2, 2, 2 }, Steps(5, 5, 5, 5, 5).ToArray()); // fast frames: at least 2
            // 49.9 ms frames: 2.994 frames, truncated to 2; 50.0 ms: exactly 3.
            Assert.Equal(new[] { 2, 2, 2, 2 }, Steps(49.9, 49.9, 49.9, 49.9, 49.9).GetRange(1, 4).ToArray());
            Assert.Equal(new[] { 3, 3, 3, 3 }, Steps(50.0, 50.0, 50.0, 50.0, 50.0).GetRange(1, 4).ToArray());
        }

        [Fact]
        public void AtTheStart_FewerDurationsAreAveraged_NoneGivesTwo()
        {
            var clock = new GameFrameClock(10.0);
            Assert.Equal(2, clock.Step()); // nothing presented yet
            clock.NoteFrameEnd(Stopwatch.Frequency);
            clock.NoteFrameEnd(Stopwatch.Frequency + Stopwatch.Frequency / 10); // one 100 ms frame
            Assert.Equal(6, clock.Step());
            Assert.Equal(8, clock.TotalFrames);
            Assert.Equal(10.0 + 8 / 60.0, clock.Seconds, 9);
        }

        [Fact]
        public void StepTime_NeverGivesTheEventVmLessThanTheWholeFrames()
        {
            for (int frames = 2; frames <= 600; frames++)
            {
                double vmDelay = GameFrameClock.StepTime(frames).TotalSeconds * 60.0;
                Assert.True(vmDelay >= frames - 1e-9 && vmDelay < frames + 0.0001, $"{frames}: {vmDelay}");
            }
        }

        [Fact]
        public void TwentySecondFrames_StepTheCap()
        {
            // 20 s frames would be 1,200 frames a step: capped at 600 (10 s). The first step has no duration to average: 2.
            var steps = Steps(20_000, 20_000, 20_000, 20_000, 20_000);
            Assert.Equal(new[] { 2, 600, 600, 600, 600 }, steps.ToArray());
        }

        [Fact]
        public void NormalPlay_OnTimeUpdates_StepTwo_AndKeepRealTime()
        {
            // The game loop's updates, 1/30 s apart: every step is 2 and the clock keeps the wall clock's pace.
            var clock = new GameFrameClock(0);
            long t = Stopwatch.Frequency;
            for (int i = 0; i < 300; i++)
            {
                t += Stopwatch.Frequency / 30;
                Assert.Equal(2, clock.Advance(t));
            }
            Assert.Equal(600, clock.TotalFrames);
        }

        [Fact]
        public void SecondsAt_CarriesOnBetweenSteps_UpToTheSmallestStep()
        {
            var clock = new GameFrameClock(5.0);
            long t = Stopwatch.Frequency;
            clock.Advance(t);
            double stepped = clock.Seconds; // 5 + 2/60
            Assert.Equal(stepped, clock.SecondsAt(t), 9);
            Assert.Equal(stepped + 0.010, clock.SecondsAt(t + Stopwatch.Frequency / 100), 6);
            // Held at the smallest step (2 frames) when the next update is late: it never runs past where that update will be.
            Assert.Equal(stepped + 2 / 60.0, clock.SecondsAt(t + Stopwatch.Frequency / 10), 9);
            // A timestamp before the step (a frame begun just before it) reads the step.
            Assert.Equal(stepped, clock.SecondsAt(t - 1000), 9);
        }

        [Fact]
        public void SecondsAt_NeverGoesBack_AcrossOnTimeAndLateUpdates()
        {
            var clock = new GameFrameClock(0);
            long t = Stopwatch.Frequency;
            double last = clock.SecondsAt(t);
            long[] gaps = { 30, 30, 30, 200, 30, 30, 30, 30, 70, 30, 30 }; // ms between updates
            foreach (long ms in gaps)
            {
                long next = t + ms * Stopwatch.Frequency / 1000;
                // Frames drawn every 4 ms (a 250 Hz display) until the update.
                for (long draw = t; draw < next; draw += Stopwatch.Frequency / 250)
                {
                    double now = clock.SecondsAt(draw);
                    Assert.True(now >= last - 1e-12, $"went back at {draw}: {now} < {last}");
                    last = now;
                }
                t = next;
                clock.Advance(t);
                Assert.True(clock.SecondsAt(t) >= last - 1e-12);
                last = clock.SecondsAt(t);
            }
        }

        [Fact]
        public void Advance_ReadingCarriesOnFromTheSlot_NotFromALateArrival()
        {
            // The step for a slot reaches the UI thread 5 ms late: the reading between steps counts from the slot, so 10 ms
            // after the slot the scene is 10 ms on, not 5.
            var clock = new GameFrameClock(0);
            long slot = Stopwatch.Frequency;
            long ms = Stopwatch.Frequency / 1000;
            clock.Advance(slot + 5 * ms, slot);
            double stepped = clock.Seconds;
            Assert.Equal(stepped + 0.010, clock.SecondsAt(slot + 10 * ms), 6);
            // A slot after the arrival (never the case) is not used: the reading never starts in the future.
            clock.Advance(slot + 40 * ms, slot + 50 * ms);
            Assert.Equal(clock.Seconds, clock.SecondsAt(slot + 40 * ms), 9);
        }
    }
}

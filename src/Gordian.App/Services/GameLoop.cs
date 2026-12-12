// src/Gordian.App/Services/GameLoop.cs
using System;
using System.Diagnostics;
using System.Threading;
using Avalonia.Threading;
using Gordian.Core.Diagnostics;
using Gordian.Core.World;
using Gordian.Engine.Timing;

namespace Gordian.App.Services
{
    /// <summary>
    /// The game's update at retail's 30 a second (#964, <c>docs/events/vm.md</c>, "The game clock"). A thread of its own waits
    /// for each 1/30 s slot (<see cref="FrameSlotSchedule"/>) and runs one game step on the UI thread, where the input loop's
    /// 16 ms tick runs too, so the two never overlap. The step advances the process's <see cref="Clock"/> by whole 60 Hz frames
    /// as retail does (<see cref="GameFrameClock"/>: from the last four update intervals, nothing carried) and runs every
    /// session's event VM by it. The scene (event camera, fades, doors, actor effects, the animation's frame claim) reads the
    /// same clock through <see cref="SceneClock"/>, carried on between steps so a faster display still moves smoothly.
    /// Movement, the player's camera and input stay on the 16 ms tick. In capture mode the capturing viewport steps the
    /// clock once per presented frame instead (<c>docs/events/capture-mode.md</c>), and this loop leaves it alone meanwhile.
    /// </summary>
    internal static class GameLoop
    {
        /// <summary>The game clock, one for the process (every character's scene runs on it).</summary>
        public static GameFrameClock Clock { get; } = new(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);

        /// <summary>Seconds between the game loop's Debug lines on how late its thread woke for a slot.</summary>
        private const double LatenessLogSeconds = 60.0;

        private static readonly object Gate = new();
        private static CancellationTokenSource? _stop;
        private static Action<TimeSpan>? _step;

        /// <summary>
        /// True on the UI thread while a step runs: the scene clock then reads the step itself, so what the event VM schedules
        /// in it (shots, fades, sounds, colours) starts on the step's whole frames, not on how late the step reached the thread.
        /// </summary>
        [ThreadStatic]
        private static bool t_inStep;

        /// <summary>
        /// Starts the loop (UI thread, once the main window is up): <paramref name="step"/> runs on the UI thread at every slot
        /// with the step's time (<see cref="GameFrameClock.StepTime"/>). Outside capture mode the scene clock becomes the game
        /// clock, carried on between steps (<see cref="GameFrameClock.SecondsAt"/>); capture mode sets its own reading.
        /// </summary>
        public static void Start(Action<TimeSpan> step)
        {
            ArgumentNullException.ThrowIfNull(step);
            lock (Gate)
            {
                if (_stop != null) return;
                _step = step;
                if (Capture.CaptureDriver.Current == null)
                    SceneClock.Override = () => t_inStep ? Clock.Seconds : Clock.SecondsAt(Stopwatch.GetTimestamp());
                var stop = new CancellationTokenSource();
                _stop = stop;
                new Thread(() => Run(stop.Token)) { IsBackground = true, Name = "GordianXI Game Loop" }.Start();
            }
        }

        /// <summary>Stops the loop (the main window is closing). A step already under way finishes; no other starts.</summary>
        public static void Stop()
        {
            lock (Gate)
            {
                _stop?.Cancel();
                _stop = null;
                _step = null;
            }
        }

        private static void Run(CancellationToken token)
        {
            var schedule = new FrameSlotSchedule();
            int failures = 0;
            // How late the thread wakes for its slot, and how late the step then runs on the UI thread (the wake plus the wait
            // for the dispatcher): the scene holds for the second before each step (the reading between steps stops two frames
            // past the last one), so both are logged, for platforms with a coarse timer or a busy UI thread.
            var woke = new Lateness();
            var ran = new Lateness();
            long logSince = Stopwatch.GetTimestamp();
            while (!token.IsCancellationRequested)
            {
                long slot = schedule.Wait(token, spin: false);
                if (token.IsCancellationRequested) break;
                long now = Stopwatch.GetTimestamp();
                woke.Add(now - slot);
                if (now - logSince >= LatenessLogSeconds * Stopwatch.Frequency)
                {
                    GordianLog.Debug(LogCategories.App, $"Game loop, ms from the slot (early is negative): woke {woke}; step ran {ran}.");
                    woke = new Lateness();
                    ran = new Lateness();
                    logSince = now;
                }
                try
                {
                    // Waited for, so a slow update delays the next slot instead of queueing steps behind it: the late step
                    // then measures the long interval and steps more, as retail's does.
                    long started = 0;
                    Dispatcher.UIThread.InvokeAsync(() => started = RunStep(slot), DispatcherPriority.Send).GetTask().Wait(token);
                    if (started != 0) ran.Add(started - slot);
                    if (failures > 1) GordianLog.Info(LogCategories.App, $"Game loop: the game step runs again after {failures} failed steps.");
                    failures = 0;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (AggregateException ex)
                {
                    // Once per run of failures: a step that keeps throwing would otherwise log 30 times a second.
                    if (failures++ == 0) GordianLog.Error(LogCategories.App, "Game loop: the game step failed; repeats are not logged until a step succeeds.", ex.InnerException ?? ex);
                }
            }
        }

        /// <summary>Lateness against the slot over a minute: mean and worst, in ms when printed.</summary>
        private sealed class Lateness
        {
            private long _sum;
            private long _max = long.MinValue;
            private int _count;

            public void Add(long ticks)
            {
                _sum += ticks;
                _max = Math.Max(_max, ticks);
                _count++;
            }

            public override string ToString() => _count == 0 ? "no steps"
                : $"{_sum * 1000.0 / _count / Stopwatch.Frequency:0.00} on average, at most {_max * 1000.0 / Stopwatch.Frequency:0.00} ({_count} steps)";
        }

        /// <summary>
        /// One game step (UI thread) for the slot due at <paramref name="slot"/>: the clock steps by the update interval it
        /// measures now, its reading carrying on from the slot (<see cref="GameFrameClock.Advance"/>), then the sessions step.
        /// Returns when it began (<see cref="Stopwatch"/> ticks), or 0 when it did not run.
        /// </summary>
        private static long RunStep(long slot)
        {
            var step = _step;
            if (step == null) return 0;
            // The capturing viewport steps the clock and the game itself, once per presented frame.
            if (Capture.CaptureDriver.Current is { DrivesTicks: true }) return 0;
            long started = Stopwatch.GetTimestamp();
            int frames = Clock.Advance(started, slot);
            t_inStep = true;
            try
            {
                step(GameFrameClock.StepTime(frames));
            }
            finally
            {
                t_inStep = false;
            }
            return started;
        }
    }
}

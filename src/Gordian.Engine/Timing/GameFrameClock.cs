// src/Gordian.Engine/Timing/GameFrameClock.cs
using System;
using System.Diagnostics;
using System.Threading;

namespace Gordian.Engine.Timing
{
    /// <summary>
    /// The game clock (<c>docs/events/vm.md</c>, "The game clock"; #964), stepped the way the retail client was measured to
    /// step its own (cutscene capture spec, "Frame rate": 7,649 updates of a 4.5-minute event, reproduced to 99.5%). Each
    /// game update advances the game (event VM, animation, event camera, fades, actor effects, doors) by a whole number of
    /// 60 Hz frames: the mean of the four previous frame durations (update to update, the frame being stepped not included)
    /// times 60, truncated, at least <see cref="MinStepFrames"/>. Nothing is carried, so the game falls behind real time
    /// whenever frames run long, and one long frame raises the step of the next four: a 200 ms hitch gives four steps of 4.
    /// Normal play steps it 30 times a second on the game loop's schedule; capture mode once per presented frame.
    /// </summary>
    public sealed class GameFrameClock
    {
        /// <summary>The 60 Hz frames a game update steps at least (30 fps; a step of 1 was never seen on retail).</summary>
        public const int MinStepFrames = 2;

        /// <summary>The most one frame steps (ten seconds): a longer stall is not caught up.</summary>
        public const int MaxStepFrames = 600;

        /// <summary>Frame durations the step is the mean of.</summary>
        public const int StepWindow = 4;

        /// <summary>What the clock last stepped to, and when (published as one, so a reader never mixes two steps).</summary>
        private sealed record Stepped(long TotalFrames, long Timestamp);

        private readonly double[] _durations = new double[StepWindow];
        private int _count;
        private int _next;
        private long _lastFrameEnd;
        private Stepped _stepped = new(0, 0);
        // The game loop steps the clock on the UI thread and capture mode on its render thread; they hand over, but a step
        // may still be under way on the other at the moment they do.
        private readonly object _gate = new();

        /// <summary>Creates a clock reading <paramref name="startSeconds"/> (seconds on the wall clock's scale).</summary>
        public GameFrameClock(double startSeconds)
        {
            StartSeconds = startSeconds;
        }

        /// <summary>The wall-clock seconds the clock started at.</summary>
        public double StartSeconds { get; }

        /// <summary>The 60 Hz frames stepped so far.</summary>
        public long TotalFrames => Volatile.Read(ref _stepped).TotalFrames;

        /// <summary>The clock now, in seconds on the wall clock's scale: the start plus the frames stepped.</summary>
        public double Seconds => StartSeconds + TotalFrames / 60.0;

        /// <summary>
        /// The clock as a frame drawn at <paramref name="timestamp"/> (<see cref="Stopwatch"/> ticks) shows it between two
        /// updates: the last step plus the time since it, at most <see cref="MinStepFrames"/> frames. The next step is at
        /// least that long, so the reading never runs past it and never goes back: frames drawn faster than 30 a second
        /// move smoothly, and when an update comes late the scene holds where the next step will at least take it.
        /// </summary>
        public double SecondsAt(long timestamp)
        {
            var stepped = Volatile.Read(ref _stepped);
            double since = stepped.Timestamp == 0 ? 0 : Math.Max(0, timestamp - stepped.Timestamp) / (double)Stopwatch.Frequency;
            return StartSeconds + stepped.TotalFrames / 60.0 + Math.Min(since, MinStepFrames / 60.0);
        }

        /// <summary>
        /// A frame ended at <paramref name="timestamp"/> (<see cref="Stopwatch"/> ticks: its present, or in normal play the
        /// next update's start): its duration, from the previous frame's end, joins the window the next steps are the mean of.
        /// </summary>
        public void NoteFrameEnd(long timestamp)
        {
            lock (_gate)
            {
                if (_lastFrameEnd != 0 && timestamp > _lastFrameEnd)
                {
                    _durations[_next] = (timestamp - _lastFrameEnd) / (double)Stopwatch.Frequency;
                    _next = (_next + 1) % StepWindow;
                    _count = Math.Min(_count + 1, StepWindow);
                }
                _lastFrameEnd = timestamp;
            }
        }

        /// <summary>
        /// Steps the clock for the frame starting now and returns the 60 Hz frames it advanced: the mean of the last four
        /// frame durations (fewer at the start, <see cref="MinStepFrames"/> with none) times 60, truncated, at least
        /// <see cref="MinStepFrames"/>, at most <see cref="MaxStepFrames"/>.
        /// </summary>
        public int Step() => Step(Stopwatch.GetTimestamp());

        /// <summary><see cref="Step()"/>, taken at <paramref name="timestamp"/> (<see cref="Stopwatch"/> ticks).</summary>
        public int Step(long timestamp)
        {
            lock (_gate)
            {
                int frames = MinStepFrames;
                if (_count > 0)
                {
                    double sum = 0;
                    for (int i = 0; i < _count; i++) sum += _durations[i];
                    frames = (int)Math.Clamp(Math.Floor(sum / _count * 60.0), MinStepFrames, MaxStepFrames);
                }
                Volatile.Write(ref _stepped, new Stepped(_stepped.TotalFrames + frames, timestamp));
                return frames;
            }
        }

        /// <summary>
        /// One normal-play update running at <paramref name="timestamp"/>: the frame since the last update ends now, then the
        /// clock steps. The reading between steps (<see cref="SecondsAt"/>) carries on from <paramref name="slot"/>, the
        /// update's place on the 30 Hz schedule, when given, so a thread that wakes or reaches the UI thread a little late
        /// does not hold the scene back for the rest of the step. Returns the 60 Hz frames stepped.
        /// </summary>
        public int Advance(long timestamp, long? slot = null)
        {
            lock (_gate)
            {
                NoteFrameEnd(timestamp);
                return Step(Math.Min(slot ?? timestamp, timestamp));
            }
        }

        /// <summary>
        /// A step as the game's update takes it: never shorter than <paramref name="frames"/> / 60 s (whole 100 ns ticks rounded
        /// up), so the event VM's frame delay (elapsed × 60) never falls below the whole frames and a wait never ends a frame late.
        /// </summary>
        public static TimeSpan StepTime(int frames) =>
            TimeSpan.FromTicks((frames * TimeSpan.TicksPerSecond + 59) / 60);
    }
}

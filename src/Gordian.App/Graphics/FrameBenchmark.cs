// src/Gordian.App/Graphics/FrameBenchmark.cs
using System;
using System.Diagnostics;
using System.Globalization;
using Gordian.Core.Diagnostics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// One benchmark window's frame pacing (#687). <see cref="Frames"/> counts every frame; the percentiles and CPU
    /// figures cover the first <see cref="Sampled"/> of them. Times are in milliseconds.
    /// </summary>
    internal readonly record struct FrameBenchmarkSummary(
        double Seconds, int Frames, int Sampled, double Fps, double AverageMs, double P50Ms, double P95Ms, double P99Ms,
        double MaxMs, double CpuAverageMs, double CpuP99Ms);

    /// <summary>
    /// A frame benchmark for comparing presentation paths, such as X11 against the Wayland sub-surface (#687). With
    /// <c>GORDIAN_BENCH_SECONDS=N</c> each viewport window (never a PiP thumbnail) skips its first
    /// <see cref="WarmupSeconds"/> seconds, then logs one <c>Bench[path]</c> line per N seconds of drawn frames: FPS, the
    /// frame interval's average, percentiles and maximum, and the render thread's CPU time per frame. The performance
    /// overlay's "1% low" is 1000 / <c>p99</c>. Off (null) without the variable. Written on the window's render thread
    /// only. See docs/rendering/viewport-and-terrain.md.
    /// </summary>
    internal sealed class FrameBenchmark
    {
        private const double WarmupSeconds = 3;

        /// <summary>The samples a window keeps by default; later frames in the window still count towards its FPS.</summary>
        internal const int DefaultMaxSamples = 1 << 16;

        private readonly double _windowSeconds;
        private readonly string _label;
        private readonly float[] _intervals;
        private readonly float[] _cpu;
        private long _start, _windowStart, _lastFrame;
        private int _sampled, _frames;

        /// <summary>
        /// A benchmark that summarises every <paramref name="windowSeconds"/> seconds, labelled <paramref name="label"/>,
        /// with statistics over at most <paramref name="maxSamples"/> frames a window.
        /// </summary>
        internal FrameBenchmark(double windowSeconds, string label, int maxSamples = DefaultMaxSamples)
        {
            _windowSeconds = windowSeconds;
            _label = label;
            _intervals = new float[maxSamples];
            _cpu = new float[maxSamples];
        }

        /// <summary>A benchmark when <c>GORDIAN_BENCH_SECONDS</c> is set to a positive number, else null.</summary>
        public static FrameBenchmark? FromEnvironment(string label) =>
            double.TryParse(Environment.GetEnvironmentVariable("GORDIAN_BENCH_SECONDS"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double s) && s > 0
                ? new FrameBenchmark(s, label) : null;

        /// <summary>
        /// Records a drawn frame that started at <paramref name="frameStart"/> (<see cref="Stopwatch"/> ticks) and took
        /// <paramref name="cpuMs"/>. Returns the window's summary, also logged, when this frame completes a window.
        /// </summary>
        public FrameBenchmarkSummary? Record(long frameStart, double cpuMs)
        {
            if (_start == 0) _start = frameStart;
            if (Seconds(frameStart - _start) < WarmupSeconds) { _lastFrame = frameStart; return null; }
            // The first window opens at the last warm-up frame, so it spans exactly the intervals it counts.
            if (_windowStart == 0) _windowStart = _lastFrame != 0 ? _lastFrame : frameStart;
            if (_lastFrame != 0)
            {
                _frames++;
                if (_sampled < _intervals.Length)
                {
                    _intervals[_sampled] = (float)(Seconds(frameStart - _lastFrame) * 1000);
                    _cpu[_sampled] = (float)cpuMs;
                    _sampled++;
                }
            }
            _lastFrame = frameStart;
            return Seconds(frameStart - _windowStart) >= _windowSeconds ? Flush(frameStart) : null;
        }

        private FrameBenchmarkSummary? Flush(long now)
        {
            int n = _sampled;
            FrameBenchmarkSummary? summary = null;
            if (n > 1)
            {
                double elapsed = Seconds(now - _windowStart);
                Span<float> intervals = _intervals.AsSpan(0, n);
                Span<float> cpu = _cpu.AsSpan(0, n);
                intervals.Sort();
                cpu.Sort();
                double sum = 0, cpuSum = 0;
                for (int i = 0; i < n; i++)
                {
                    sum += intervals[i];
                    cpuSum += cpu[i];
                }
                var s = new FrameBenchmarkSummary(elapsed, _frames, n, _frames / elapsed, sum / n,
                    ViewportPerformanceStats.Percentile(intervals, 0.50), ViewportPerformanceStats.Percentile(intervals, 0.95),
                    ViewportPerformanceStats.Percentile(intervals, 0.99), intervals[n - 1],
                    cpuSum / n, ViewportPerformanceStats.Percentile(cpu, 0.99));
                string sampled = s.Sampled < s.Frames ? $" (statistics over the first {s.Sampled})" : "";
                GordianLog.Info(LogCategories.Graphics,
                    $"Bench[{_label}] {s.Seconds:0.0}s frames={s.Frames}{sampled} fps={s.Fps:0.0} " +
                    $"interval ms avg={s.AverageMs:0.00} p50={s.P50Ms:0.00} p95={s.P95Ms:0.00} " +
                    $"p99={s.P99Ms:0.00} max={s.MaxMs:0.00} cpu ms avg={s.CpuAverageMs:0.00} p99={s.CpuP99Ms:0.00}.");
                summary = s;
            }
            _sampled = 0;
            _frames = 0;
            _windowStart = now;
            return summary;
        }

        private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
    }
}

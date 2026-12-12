// src/Gordian.App/Capture/CaptureAudioRing.cs
using System;
using System.Diagnostics;
using Gordian.App.Audio;

namespace Gordian.App.Capture
{
    /// <summary>
    /// The capture's audio (<c>docs/events/capture-mode.md</c>): the mixer's own output, kept in a ring long enough for the
    /// pre-roll and the encoder's lag, with when each chunk was mixed. A sample's time is the time its chunk was mixed (the
    /// median offset of the recent chunks), so a sound lands at the frame whose update started it, within one chunk; the
    /// device's queue (about 43 ms, <see cref="AudioEngine.TargetLatencyFrames"/>) is not added.
    /// </summary>
    internal sealed class CaptureAudioRing
    {
        /// <summary>Chunks the time offset is taken over (about 2.7 s at 48 kHz).</summary>
        private const int OffsetWindow = 256;

        private readonly object _sync = new();
        private readonly short[] _ring;
        private readonly int _capacityFrames;
        private readonly double[] _offsets = new double[OffsetWindow];
        private readonly double[] _sorted = new double[OffsetWindow];
        private int _offsetCount;
        private int _offsetNext;
        private long _end;
        private long _start;

        public CaptureAudioRing(int sampleRate, double seconds)
        {
            SampleRate = sampleRate;
            _capacityFrames = Math.Max(AudioEngine.ChunkFrames * 4, (int)(sampleRate * seconds));
            _ring = new short[_capacityFrames * 2];
        }

        /// <summary>Frames per second of the mix.</summary>
        public int SampleRate { get; }

        /// <summary>The index one past the newest frame held.</summary>
        public long End
        {
            get { lock (_sync) return _end; }
        }

        /// <summary>
        /// A chunk of interleaved stereo frames from the mixing thread (<see cref="AudioEngine.CaptureTap"/>), the first being the
        /// <paramref name="firstFrame"/>th the mixer produced, mixed at <paramref name="timestamp"/> (<see cref="Stopwatch"/> ticks).
        /// </summary>
        public void Mixed(ReadOnlySpan<short> interleaved, long firstFrame, long timestamp)
        {
            int frames = interleaved.Length / 2;
            lock (_sync)
            {
                if (firstFrame != _end) _start = firstFrame; // a gap (the tap was set mid-stream): start over
                for (int i = 0; i < frames; i++)
                {
                    int slot = (int)((firstFrame + i) % _capacityFrames) * 2;
                    _ring[slot] = interleaved[2 * i];
                    _ring[slot + 1] = interleaved[2 * i + 1];
                }
                _end = firstFrame + frames;
                _start = Math.Max(_start, _end - _capacityFrames);
                _offsets[_offsetNext] = timestamp - firstFrame * (double)Stopwatch.Frequency / SampleRate;
                _offsetNext = (_offsetNext + 1) % OffsetWindow;
                _offsetCount = Math.Min(_offsetCount + 1, OffsetWindow);
            }
        }

        /// <summary>
        /// The mix frame at <paramref name="timestamp"/> (<see cref="Stopwatch"/> ticks), from the median offset of the recent
        /// chunks; null before any chunk was mixed.
        /// </summary>
        public long? IndexAt(long timestamp)
        {
            lock (_sync)
            {
                if (_offsetCount == 0) return null;
                Array.Copy(_offsets, _sorted, _offsetCount);
                Array.Sort(_sorted, 0, _offsetCount);
                double offset = _sorted[_offsetCount / 2];
                return (long)Math.Round((timestamp - offset) * SampleRate / Stopwatch.Frequency);
            }
        }

        /// <summary>
        /// Copies the frames from <paramref name="fromFrame"/> into <paramref name="into"/> (interleaved). Frames already gone from
        /// the ring are silence; false when the ring does not yet hold the last one asked for.
        /// </summary>
        public bool Read(long fromFrame, Span<short> into)
        {
            int frames = into.Length / 2;
            lock (_sync)
            {
                if (fromFrame + frames > _end) return false;
                for (int i = 0; i < frames; i++)
                {
                    long index = fromFrame + i;
                    if (index < _start)
                    {
                        into[2 * i] = 0;
                        into[2 * i + 1] = 0;
                        continue;
                    }
                    int slot = (int)(index % _capacityFrames) * 2;
                    into[2 * i] = _ring[slot];
                    into[2 * i + 1] = _ring[slot + 1];
                }
                return true;
            }
        }
    }
}

// tests/Gordian.App.Tests/Capture/CaptureAudioRingTests.cs
using System;
using System.Diagnostics;
using Gordian.App.Audio;
using Gordian.App.Capture;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>The capture's audio ring: where a time falls in the mix, and what it hands back.</summary>
    public class CaptureAudioRingTests
    {
        private const int Rate = 48000;
        private const int Chunk = AudioEngine.ChunkFrames;

        /// <summary>Stopwatch ticks for <paramref name="frames"/> mix frames.</summary>
        private static long Ticks(long frames) => frames * Stopwatch.Frequency / Rate;

        /// <summary>A chunk whose left and right samples are its frame index (wrapped to 16 bits) and its negation.</summary>
        private static short[] ChunkAt(long firstFrame)
        {
            var samples = new short[Chunk * 2];
            for (int i = 0; i < Chunk; i++)
            {
                samples[2 * i] = unchecked((short)(firstFrame + i));
                samples[2 * i + 1] = unchecked((short)-(firstFrame + i));
            }
            return samples;
        }

        [Fact]
        public void BeforeAnyChunk_NoIndex()
        {
            var ring = new CaptureAudioRing(Rate, 1.0);
            Assert.Null(ring.IndexAt(12345));
            Assert.Equal(0, ring.End);
        }

        [Fact]
        public void SteadyStream_MapsATimeToTheFrameMixedThen()
        {
            var ring = new CaptureAudioRing(Rate, 1.0);
            long t0 = 1_000_000_000;
            for (long f = 0; f < Chunk * 8; f += Chunk) ring.Mixed(ChunkAt(f), f, t0 + Ticks(f));

            Assert.Equal(Chunk * 8, ring.End);
            Assert.Equal(1000, ring.IndexAt(t0 + Ticks(1000)));
            Assert.Equal(0, ring.IndexAt(t0));
        }

        [Fact]
        public void LateChunk_DoesNotMoveTheMedian()
        {
            var ring = new CaptureAudioRing(Rate, 1.0);
            long t0 = 1_000_000_000;
            for (long f = 0; f < Chunk * 9; f += Chunk)
            {
                long late = f == Chunk * 4 ? Ticks(Rate) : 0; // one chunk mixed a second late
                ring.Mixed(ChunkAt(f), f, t0 + Ticks(f) + late);
            }

            Assert.Equal(2000, ring.IndexAt(t0 + Ticks(2000)));
        }

        [Fact]
        public void Read_GivesTheFramesHeld_AndWaitsForOnesNotYetMixed()
        {
            var ring = new CaptureAudioRing(Rate, 1.0);
            for (long f = 0; f < Chunk * 2; f += Chunk) ring.Mixed(ChunkAt(f), f, Ticks(f));

            var into = new short[20];
            Assert.True(ring.Read(100, into));
            Assert.Equal(100, into[0]);
            Assert.Equal(-100, into[1]);
            Assert.Equal(109, into[18]);

            Assert.False(ring.Read(Chunk * 2 - 5, into)); // the last 5 are not mixed yet
        }

        [Fact]
        public void FramesPastTheRing_AreSilence()
        {
            var ring = new CaptureAudioRing(Rate, 0); // the smallest ring: four chunks
            for (long f = 0; f < Chunk * 6; f += Chunk) ring.Mixed(ChunkAt(f), f, Ticks(f));

            var into = new short[8];
            Assert.True(ring.Read(Chunk * 2 - 2, into));
            Assert.Equal(new short[] { 0, 0, 0, 0 }, into[..4]); // frames 2*Chunk-2 and -1: overwritten
            Assert.Equal(unchecked((short)(Chunk * 2)), into[4]);
        }

        [Fact]
        public void Gap_StartsOver_WithSilenceBeforeIt()
        {
            var ring = new CaptureAudioRing(Rate, 1.0);
            ring.Mixed(ChunkAt(0), 0, Ticks(0));
            long after = Chunk * 10; // the tap missed nine chunks
            ring.Mixed(ChunkAt(after), after, Ticks(after));

            var into = new short[4];
            Assert.True(ring.Read(10, into));
            Assert.Equal(new short[] { 0, 0, 0, 0 }, into); // before the gap's restart
            Assert.True(ring.Read(after, into));
            Assert.Equal(unchecked((short)after), into[0]);
        }
    }
}

// tests/Gordian.App.Tests/Capture/CaptureRunCutTests.cs
using System.Diagnostics;
using Gordian.App.Capture;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>Which frames a run keeps: the pre-roll before its first frame, and where it is cut back at the end.</summary>
    public class CaptureRunCutTests
    {
        private static long Ticks(double seconds) => (long)(seconds * Stopwatch.Frequency);

        [Theory]
        [InlineData(1.9, 2.0, true)]
        [InlineData(2.0, 2.0, true)] // exactly pre seconds before: kept
        [InlineData(2.1, 2.0, false)]
        [InlineData(0.1, 0.0, false)] // pre 0: nothing before the first frame
        public void PreRoll_KeepsFramesPresentedWithinPre(double secondsBefore, double pre, bool kept)
        {
            long start = Ticks(100);
            Assert.Equal(kept, CaptureRecorder.InPreRoll(start, start - Ticks(secondsBefore), pre));
        }

        [Fact]
        public void Cut_KeepsTheRowsPresentedByTheKeepTime_AndCutsHalfwayToTheNext()
        {
            long[] present = { 0, 33_333, 66_667, 100_000, 120_000 };
            var (kept, cutUs) = CaptureRecorder.CutPoint(present, 100_000);
            Assert.Equal(4, kept);
            Assert.Equal(110_000, cutUs); // the next frame came after 20 ms, sooner than 1/30 s
        }

        [Fact]
        public void Cut_KeepingEverything_EndsOneFramePastTheLast()
        {
            long[] present = { 0, 33_333, 66_667 };
            var (kept, cutUs) = CaptureRecorder.CutPoint(present, long.MaxValue);
            Assert.Equal(3, kept);
            Assert.Equal(66_667 + 33_333, cutUs);
        }

        [Fact]
        public void Cut_BeforeTheFirstRow_KeepsEverything()
        {
            long[] present = { 50_000, 83_333 };
            Assert.Equal(2, CaptureRecorder.CutPoint(present, 0).Kept);
        }
    }
}

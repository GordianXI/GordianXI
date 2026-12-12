// tests/Gordian.Engine.Tests/Capture/CaptureRunTrackerTests.cs
using Gordian.Engine.Capture;
using Xunit;

namespace Gordian.Engine.Tests.Capture
{
    /// <summary>When a capture run starts and ends (spec "Recording": arming, chained events, the grace window).</summary>
    public class CaptureRunTrackerTests
    {
        private static CaptureRunTracker Tracker() => new(new CaptureSettings());

        [Fact]
        public void EventTickZero_StartsARun()
        {
            var tracker = Tracker();
            Assert.Equal(CaptureRunAction.None, tracker.Observe(1.0, began: false, ended: false, eventRunning: false).Action);
            Assert.Equal(CaptureRunAction.Start, tracker.Observe(2.0, began: true, ended: false, eventRunning: true).Action);
            Assert.True(tracker.IsRecording);
        }

        [Fact]
        public void NoEventWithinGrace_EndsTheRun_PostSecondsAfterTheEnd()
        {
            var tracker = Tracker();
            tracker.Observe(0.0, true, false, true);
            tracker.Observe(5.0, false, true, false);
            Assert.Equal(CaptureRunAction.None, tracker.Observe(14.9, false, false, false).Action);
            var end = tracker.Observe(15.0, false, false, false);
            Assert.Equal(CaptureRunAction.End, end.Action);
            Assert.Equal(7.0, end.KeepUntilSeconds, 6); // 5 s end + 2 s post
            Assert.False(tracker.IsRecording);
        }

        [Fact]
        public void EventGoneWithoutAnEnd_EndsTheRunAsIfItEndedThere()
        {
            var tracker = Tracker();
            tracker.Observe(0.0, true, false, true);
            tracker.Observe(4.0, false, false, true);
            Assert.Equal(CaptureRunAction.None, tracker.Observe(5.0, false, false, false).Action); // no event, no end seen
            var end = tracker.Observe(15.0, false, false, false);
            Assert.Equal(CaptureRunAction.End, end.Action);
            Assert.Equal(7.0, end.KeepUntilSeconds, 6);
        }

        [Fact]
        public void EventWithinGrace_JoinsTheRun()
        {
            var tracker = Tracker();
            tracker.Observe(0.0, true, false, true);
            tracker.Observe(5.0, false, true, false);
            Assert.Equal(CaptureRunAction.None, tracker.Observe(13.0, true, false, true).Action); // a zone change later, the next event
            tracker.Observe(20.0, false, true, false);
            var end = tracker.Observe(30.0, false, false, false);
            Assert.Equal((CaptureRunAction.End, 22.0), (end.Action, end.KeepUntilSeconds));
        }

        [Fact]
        public void Stop_KeepsWhatWasRecorded_UpToTheEndPlusPost()
        {
            var tracker = Tracker();
            Assert.Null(tracker.Stop(1.0));
            tracker.Observe(0.0, true, false, true);
            Assert.Equal(4.0, tracker.Stop(4.0)!.Value.KeepUntilSeconds);
            tracker.Observe(10.0, true, false, true);
            tracker.Observe(11.0, false, true, false);
            Assert.Equal(13.0, tracker.Stop(20.0)!.Value.KeepUntilSeconds);
        }
    }
}

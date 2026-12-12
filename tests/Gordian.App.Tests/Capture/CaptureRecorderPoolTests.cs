// tests/Gordian.App.Tests/Capture/CaptureRecorderPoolTests.cs
using System;
using System.Diagnostics;
using System.IO;
using Gordian.App.Capture;
using Gordian.Engine.Capture;
using Gordian.Engine.Events;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>
    /// The recorder's frame buffers: the pre-roll gives them back, a buffer of an old pool never joins a new one, a new
    /// <c>pre</c> waits for the run in progress, and a frame with no buffer is listed in <c>run.json</c>. No encoder runs:
    /// the encoder path does not exist, so a run writes only its timeline and <c>run.json</c>.
    /// </summary>
    public class CaptureRecorderPoolTests : IDisposable
    {
        private const int Width = 4, Height = 4;
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "gordian-capture-pool-" + Guid.NewGuid().ToString("N"));
        private readonly CaptureSettings _settings = new() { PreSeconds = 0 };
        private readonly CaptureRecorder _recorder;
        private long _time = Stopwatch.GetTimestamp();

        public CaptureRecorderPoolTests()
        {
            _recorder = new CaptureRecorder(_settings, null, _directory, Path.Combine(_directory, "no-encoder"));
        }

        public void Dispose()
        {
            _recorder.Dispose();
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
        }

        /// <summary>The next frame's present time, 1/30 s after the last.</summary>
        private long Next() => _time += Stopwatch.Frequency / 30;

        private byte[]? Rent() => _recorder.Rent(Width, Height, bgra: true, _time);

        /// <summary>A frame outside any event, with a buffer.</summary>
        private void Idle(long frame)
        {
            Next();
            _recorder.OnFrame(new CaptureRow { Frame = frame }, _time, Rent());
        }

        /// <summary>The first frame of event 1 (its tick 0), which starts a run.</summary>
        private void BeginEvent(long frame)
        {
            Next();
            _recorder.OnFrame(new CaptureRow { Frame = frame, EventBegin = 1, Event = (1, 0x01000001, 0) }, _time, Rent());
        }

        [Fact]
        public void PreRoll_GivesItsOldestBuffersBack()
        {
            // pre 0: a pool of 18 buffers (1 pre-roll frame, 15 for the encoder, 2 in hand). Without the pre-roll giving its
            // oldest frame's buffer back, the 19th frame would find none.
            for (long frame = 0; frame < 60; frame++)
            {
                Next();
                var pixels = Rent();
                Assert.NotNull(pixels);
                _recorder.OnFrame(new CaptureRow { Frame = frame }, _time, pixels);
            }
        }

        [Fact]
        public void BufferOfAPoolSinceReplaced_IsDropped()
        {
            var old = Rent();
            Assert.NotNull(old);
            _settings.PreSeconds = 1; // no run: the next rent makes a new pool, 31 + 17 buffers
            var first = Rent();
            _recorder.Return(old!);
            Assert.NotNull(first);
            for (int i = 1; i < 48; i++)
            {
                var pixels = Rent();
                Assert.NotNull(pixels);
                Assert.NotSame(old, pixels);
            }
        }

        [Fact]
        public void NewPre_DuringARun_LeavesTheRunRecording()
        {
            Idle(0);
            BeginEvent(1);
            Assert.Contains("run in progress", _recorder.Status);
            _settings.PreSeconds = 1;
            Idle(2); // the event still runs as far as the tracker knows: only the pool size changed
            Assert.Contains("run in progress", _recorder.Status);
        }

        [Fact]
        public void FrameWithNoBuffer_IsListedAsBad()
        {
            BeginEvent(0);
            Next();
            _recorder.OnFrame(new CaptureRow { Frame = 1, Event = (1, 0x01000001, 2) }, _time, null);
            _recorder.Dispose(); // ends the run and waits for its files

            string run = Assert.Single(Directory.GetDirectories(_directory));
            string json = File.ReadAllText(Path.Combine(run, "run.json"));
            Assert.Contains("\"known_bad_frames\"", json);
            Assert.Contains("\"frame\": 1", json);
            Assert.Equal(3, File.ReadAllLines(Path.Combine(run, "timeline.jsonl")).Length); // the header and both rows
            Assert.False(File.Exists(Path.Combine(run, "timeline.part.jsonl"))); // the live file goes once the final one is written
        }

        [Fact]
        public void SameEventRecordedTwiceInOneSecond_GetsTwoFolders()
        {
            _settings.GraceSeconds = 0;
            _settings.PostSeconds = 0;
            BeginEvent(0);
            Next();
            _recorder.OnFrame(new CaptureRow { Frame = 1, EventEnd = (1, EventEndReason.Finished) }, _time, Rent()); // ends the run at once
            BeginEvent(2);
            _recorder.Dispose();
            Assert.Equal(2, Directory.GetDirectories(_directory).Length);
        }
    }
}

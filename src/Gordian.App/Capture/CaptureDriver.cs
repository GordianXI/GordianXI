// src/Gordian.App/Capture/CaptureDriver.cs
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Avalonia.Threading;
using Gordian.App.Audio;
using Gordian.App.Graphics;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.World;
using Gordian.Engine.Capture;
using Gordian.Engine.Timing;
using Gordian.Engine.Sessions;
using NeoVeldrid;

namespace Gordian.App.Capture
{
    /// <summary>
    /// Cutscene capture mode (<c>--capture</c>, <c>docs/events/capture-mode.md</c>): the App side. One viewport, the first
    /// main viewport to render, drives the game while it runs: each of its frames waits for its 30 fps slot, steps the game
    /// clock by whole 60 Hz frames (<see cref="GameFrameClock"/>), runs exactly one game update on the UI thread (the game
    /// step and the input loop's tick, which the game loop and the 16 ms timer then leave to this), renders with the same step, and is stamped, read back and
    /// recorded (<see cref="CaptureRecorder"/>). The Engine's <see cref="CaptureTimeline"/> builds the row and presses.
    /// </summary>
    internal sealed class CaptureDriver : IDisposable
    {
        /// <summary>Frames per second while capture mode is on.</summary>
        public const int FramesPerSecond = FrameSlotSchedule.SlotsPerSecond;

        /// <summary>Seconds of audio the ring keeps: the pre window plus room for the encoder to lag.</summary>
        private const double AudioSlackSeconds = 8.0;

        /// <summary>The running capture mode, or null when the client was not started with <c>--capture</c>.</summary>
        public static CaptureDriver? Current { get; private set; }

        /// <summary>Turns capture mode on for this process (call once at startup).</summary>
        public static void Start(CaptureLaunchOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (!options.Enabled || Current != null) return;
            foreach (string error in options.Errors) GordianLog.Warn(LogCategories.Capture, $"Capture option ignored: {error}");
            Current = new CaptureDriver(options);
        }

        /// <summary>Ends capture mode, finishing any run (call at exit).</summary>
        public static void Stop()
        {
            var current = Current;
            Current = null;
            current?.Dispose();
        }

        private readonly CaptureLaunchOptions _options;
        private object? _owner;
        private CaptureRecorder? _recorder;
        private CaptureAudioRing? _audio;
        private CaptureTimeline? _timeline;
        private CaptureReadback _readback = new();
        private CaptureReadback.Slot? _copied;
        private readonly BlockingCollection<WorkItem> _work = new();
        private readonly Thread _worker;
        private readonly FrameSlotSchedule _schedule = new();
        private bool _presented;
        private int _step = GameFrameClock.MinStepFrames;
        private long _frame = -1;
        private bool _armed;
        private CaptureFrameResult? _result;

        /// <summary>
        /// Work for the capture's worker thread: a presented frame to read back and record (its staging texture, row and
        /// present time), or the run to stop (<paramref name="Disarm"/> also gives the pre-roll back; <paramref name="Stop"/>
        /// is the reason logged), with an event set once it is done.
        /// </summary>
        private sealed record WorkItem(GraphicsDevice? Gd, object? GpuLock, CaptureReadback.Slot? Slot, CaptureRow? Row,
            long PresentTimestamp, string? Stop = null, ManualResetEventSlim? Done = null, bool Disarm = false);

        private CaptureDriver(CaptureLaunchOptions options)
        {
            _options = options;
            Settings = new CaptureSettings();
            options.ApplyTo(Settings);
            // The process's game clock, which the game loop steps while no viewport drives the capture.
            Clock = Services.GameLoop.Clock;
            // The scene reads it as stepped, with nothing carried on between steps: each frame renders exactly the game's step.
            SceneClock.Override = () => Clock.Seconds;
            SceneClock.StepsPerFrame = true;
            OutputDirectory = options.ResolveOutputDirectory(GordianStorage.RootDataDirectory);
            try
            {
                Directory.CreateDirectory(OutputDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                GordianLog.Error(LogCategories.Capture, $"Capture: the run folder {OutputDirectory} cannot be created; no run will be recorded.", ex);
            }
            _worker = new Thread(Work) { IsBackground = true, Name = "GordianXI Capture Readback" };
            _worker.Start();
            GordianLog.Info(LogCategories.Capture, $"Capture mode on: {FramesPerSecond} fps, one game update per frame; runs go to {OutputDirectory} (encoder {options.FfmpegPath}); mode {Settings.ModeText}, {(Settings.Armed ? "armed" : "disarmed")}.");
        }

        /// <summary>The capture's settings (launch arguments, then <c>/capture</c>).</summary>
        public CaptureSettings Settings { get; }

        /// <summary>The game clock every frame steps.</summary>
        public GameFrameClock Clock { get; }

        /// <summary>Where run directories go.</summary>
        public string OutputDirectory { get; }

        /// <summary>The game update (set by the main window): every session's game step, then its input tick, with the given step, on the UI thread.</summary>
        public Action<TimeSpan>? GameTick { get; set; }

        /// <summary>Whether a viewport drives the game update (the game loop and the input loop's timer then leave the sessions alone).</summary>
        public bool DrivesTicks => Volatile.Read(ref _owner) != null && GameTick != null;

        /// <summary>Whether <paramref name="viewport"/> is the one driving the capture.</summary>
        public bool IsDriver(object viewport) => ReferenceEquals(Volatile.Read(ref _owner), viewport);

        /// <summary>The stamp to draw on this frame, or null.</summary>
        public string? Stamp => _result?.Stamp;

        /// <summary><c>/capture</c> for a session: the Engine's command handling with the recorder's status.</summary>
        public string HandleCommand(string args) =>
            CaptureCommands.Apply(Settings, args, () => _recorder?.Status ?? $"Capture: {(Settings.Armed ? "armed" : "disarmed")}, no frame recorded yet; mode {Settings.ModeText}.");

        /// <summary>Makes <paramref name="viewport"/> the driver if none is; true when it is the driver.</summary>
        public bool TryClaim(object viewport)
        {
            Interlocked.CompareExchange(ref _owner, viewport, null);
            return IsDriver(viewport);
        }

        /// <summary>
        /// The driver viewport's render loop stopped (call on its render thread, outside the GPU lock): the frames already
        /// copied are read back and recorded, the run in progress ends with them, the staging textures go (under
        /// <paramref name="gpuLock"/>), and the timer drives the game again.
        /// </summary>
        public void Release(object viewport, object gpuLock)
        {
            if (!IsDriver(viewport)) return;
            using (var done = new ManualResetEventSlim())
            {
                _work.Add(new WorkItem(null, null, null, null, Stopwatch.GetTimestamp(), "the viewport closed", done));
                if (!done.Wait(TimeSpan.FromSeconds(30))) GordianLog.Warn(LogCategories.Capture, "Capture: the readback worker did not finish within 30 s.");
            }
            lock (gpuLock)
            {
                // A frame copied but never presented (the present failed as the surface went) goes back so its texture is freed.
                if (_copied != null) _readback.Give(_copied);
                _copied = null;
                _readback.Dispose();
            }
            _readback = new CaptureReadback();
            Volatile.Write(ref _owner, null);
        }

        /// <summary>
        /// Starts a frame (render thread, outside the GPU lock): waits for its 30 fps slot, steps the game clock and runs one
        /// game update on the UI thread with this frame's step, the session's capture timeline around it. Returns the step in
        /// seconds, which the frame renders with; false when the loop is being stopped.
        /// </summary>
        public bool BeginFrame(CharacterSession? session, CancellationToken token, out float deltaSeconds)
        {
            deltaSeconds = GameFrameClock.MinStepFrames / 60f;
            _schedule.Wait(token);
            if (token.IsCancellationRequested) return false;
            long start = Stopwatch.GetTimestamp();
            _frameStart = start;
            // A frame that did not reach the capture's present (the lobby, a black screen) ends where this one starts.
            if (!_presented) Clock.NoteFrameEnd(start);
            _presented = false;
            _step = Clock.Step();
            if (_inEvent && _step > GameFrameClock.MinStepFrames) _costs.AddLate();
            deltaSeconds = _step / 60f;
            _result = null;
            // The staging texture this frame copies into, reserved outside the GPU lock: the worker maps textures under it.
            if (Settings.Armed)
            {
                long reserve = Stopwatch.GetTimestamp();
                if (!_readback.Reserve(token)) return false;
                if (_inEvent) _costs.Add("reserve", Ms(reserve, Stopwatch.GetTimestamp()));
            }
            EnsureAudio();
            SyncTimeline(session);
            var timeline = _timeline;
            if (timeline != null) timeline.StepFrames = _step;

            var tick = GameTick;
            if (tick == null) return true;
            var step = GameFrameClock.StepTime(_step);
            try
            {
                var update = Dispatcher.UIThread.InvokeAsync(() =>
                {
                    timeline?.BeforeTick();
                    try
                    {
                        tick(step);
                    }
                    finally
                    {
                        timeline?.AfterTick();
                    }
                }, DispatcherPriority.Send);
                update.GetTask().Wait(token);
                if (_inEvent) _costs.Add("update", Ms(start, Stopwatch.GetTimestamp()));
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (AggregateException ex)
            {
                GordianLog.Error(LogCategories.Capture, "Capture: the game update failed.", ex.InnerException ?? ex);
            }
            return !token.IsCancellationRequested;
        }

        /// <summary>
        /// After the scene pass (render thread): the frame's row and stamp. The frame number counts from arming and never
        /// resets while armed.
        /// </summary>
        public void AfterScene()
        {
            var timeline = _timeline;
            if (timeline == null) return;
            bool armed = Settings.Armed;
            if (armed != _armed)
            {
                _armed = armed;
                _frame = -1;
                GordianLog.Info(LogCategories.Capture, armed ? "Capture: armed; frame numbers start at 0." : "Capture: disarmed.");
                if (!armed) _work.Add(new WorkItem(null, null, null, null, Stopwatch.GetTimestamp(), "disarmed", Disarm: true));
            }
            if (armed) _frame++;
            _result = timeline.EndFrame(Math.Max(0, _frame), stamped: armed && Settings.Stamp);
        }

        /// <summary>Copies the finished frame (back buffer, after the stamp) for readback; call under the GPU lock before presenting.</summary>
        public void CopyFrame(GraphicsDevice gd, Framebuffer framebuffer)
        {
            // A copy whose frame never reached its present (the present threw) goes back to the ring.
            if (_copied != null) _readback.Give(_copied);
            _copied = null;
            if (_result == null || !_armed) return;
            long begin = Stopwatch.GetTimestamp();
            try
            {
                _copied = _readback.Copy(gd, framebuffer.ColorTargets[0].Target);
                if (_inEvent) _costs.Add("copy", Ms(begin, Stopwatch.GetTimestamp()));
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Capture, $"Capture: frame {_result.Value.Row.Frame} could not be copied: {ex.Message}");
            }
        }

        /// <summary>
        /// The frame was presented (under <paramref name="gpuLock"/>): with its present time, its copy goes to the worker,
        /// which reads it back and records it.
        /// </summary>
        public void FramePresented(GraphicsDevice gd, object gpuLock)
        {
            long now = Stopwatch.GetTimestamp();
            Clock.NoteFrameEnd(now);
            _presented = true;
            if (_copied is { } copied && _result is { } result) _work.Add(new WorkItem(gd, gpuLock, copied, result.Row, now));
            else if (_copied != null) _readback.Give(_copied);
            _copied = null;
            if (_inEvent) _costs.Add("frame", Ms(_frameStart, now));
            NotePresent(now);
        }

        private static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

        private readonly CaptureFrameCosts _costs = new();
        private long _frameStart;
        private bool _inEvent;

        private long _lastPresent;

        /// <summary>
        /// Each event's frame costs (<see cref="CaptureFrameCosts"/>), logged when it ends, armed or not, so the cost of
        /// recording can be compared with capture on and off (the spec's verification asks for both).
        /// </summary>
        private void NotePresent(long now)
        {
            var row = _result?.Row;
            if (_lastPresent != 0 && row?.Event != null) _costs.Add("interval", Ms(_lastPresent, now));
            _lastPresent = now;
            _inEvent = row?.Event != null;
            if (row?.EventEnd is not { } ended || _costs.IsEmpty) return;
            GordianLog.Info(LogCategories.Capture, $"Capture: event {ended.Id} ({(_armed ? "recording" : "disarmed")}), ms: {_costs.Summary()}.");
            _costs.Clear();
        }

        private readonly CaptureFrameCosts _workerCosts = new();

        /// <summary>
        /// The worker thread: reads each presented frame back (waiting for its copy, mapping it under the GPU lock, copying its
        /// rows into a pooled buffer) and hands it to the recorder, off the render thread; and stops runs when asked.
        /// </summary>
        private void Work()
        {
            foreach (var item in _work.GetConsumingEnumerable())
            {
                try
                {
                    if (item.Slot is { } slot && item.Row is { } row) Record(item, slot, row);
                    else if (item.Disarm) _recorder?.Disarm(item.PresentTimestamp);
                    else if (item.Stop != null) _recorder?.StopRun(item.PresentTimestamp, item.Stop);
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Capture, "Capture: a frame could not be recorded.", ex);
                }
                finally
                {
                    item.Done?.Set();
                }
            }
        }

        private void Record(WorkItem item, CaptureReadback.Slot slot, CaptureRow row)
        {
            if (slot.Staging is not { } staging || item.Gd is not { } gd || item.GpuLock is not { } gpuLock)
            {
                _readback.Give(slot);
                return;
            }
            bool measured = row.Event != null || row.EventEnd != null;
            long begin = Stopwatch.GetTimestamp();
            byte[]? pixels = null;
            long rented;
            // The slot always goes back to the ring: Read gives it back itself; anything that fails before it, here.
            bool read = false;
            try
            {
                _recorder ??= new CaptureRecorder(Settings, Volatile.Read(ref _audio), OutputDirectory, _options.FfmpegPath);
                int width = (int)staging.Width, height = (int)staging.Height;
                pixels = _recorder.Rent(width, height, ViewportScreenshot.IsBgra(staging.Format), item.PresentTimestamp);
                rented = Stopwatch.GetTimestamp();
                if (pixels != null)
                {
                    read = true;
                    _readback.Read(gd, gpuLock, slot, (rows, w, h, pitch) =>
                    {
                        int stride = w * 4;
                        for (int y = 0; y < h; y++) rows.Slice(y * pitch, stride).CopyTo(pixels.AsSpan(y * stride, stride));
                    });
                }
            }
            catch
            {
                // Read failed: the buffer never reaches the recorder, so it goes back here.
                if (pixels != null) _recorder?.Return(pixels);
                throw;
            }
            finally
            {
                if (!read) _readback.Give(slot);
            }
            long readAt = Stopwatch.GetTimestamp();
            _recorder.OnFrame(row, item.PresentTimestamp, pixels);
            if (!measured) return;
            _workerCosts.Add("rent", Ms(begin, rented));
            _workerCosts.Add("read", Ms(rented, readAt));
            _workerCosts.Add("record", Ms(readAt, Stopwatch.GetTimestamp()));
            if (row.EventEnd is not { } ended) return;
            GordianLog.Info(LogCategories.Capture, $"Capture: event {ended.Id} readback worker, ms: {_workerCosts.Summary()}.");
            _workerCosts.Clear();
        }

        /// <summary>The mixer's output into the audio ring, once the audio engine runs.</summary>
        private void EnsureAudio()
        {
            if (_audio != null) return;
            var engine = GameAudioService.Instance.Engine;
            if (!engine.IsAvailable) return;
            _audio = new CaptureAudioRing(engine.Mixer.OutputRate, CaptureSettings.MaxPreSeconds + AudioSlackSeconds);
            engine.CaptureTap = _audio;
        }

        /// <summary>Follows the viewport's session: a new timeline, on the game clock, when it changes.</summary>
        private void SyncTimeline(CharacterSession? session)
        {
            if (ReferenceEquals(_timeline?.Session, session)) return;
            _timeline?.Dispose();
            _timeline = null;
            if (session == null) return;
            _timeline = CaptureTimeline.For(session, Settings);
            GordianLog.Info(LogCategories.Capture, $"Capture: following '{session.CharacterName}'.");
        }

        public void Dispose()
        {
            _timeline?.Dispose();
            _timeline = null;
            _work.CompleteAdding();
            if (!_worker.Join(TimeSpan.FromSeconds(60))) GordianLog.Warn(LogCategories.Capture, "Capture: the readback worker did not stop within 60 s.");
            _recorder?.Dispose();
            if (_audio != null) GameAudioService.Instance.Engine.CaptureTap = null;
            SceneClock.Override = null;
            SceneClock.StepsPerFrame = false;
        }
    }
}

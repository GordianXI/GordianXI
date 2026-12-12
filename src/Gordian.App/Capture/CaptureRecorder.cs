// src/Gordian.App/Capture/CaptureRecorder.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Capture;
using Gordian.Engine.Timing;

namespace Gordian.App.Capture
{
    /// <summary>
    /// Records the capture's runs (cutscene capture spec, "Recording"; <c>docs/events/capture-mode.md</c>). Frames come in on
    /// the capture's worker thread (every member but <see cref="Status"/> is called there), each with its timeline row and
    /// present time, in presentation order. While armed they go
    /// through a rolling pre-roll of pooled buffers allocated once when arming (sized from <c>pre</c> and the back buffer);
    /// an event's tick 0 starts a run, which takes the pre-roll's last <c>pre</c> seconds and every frame after, until
    /// <see cref="CaptureRunTracker"/> ends it. A run's frames and the mixer's audio go to an external ffmpeg through a
    /// Matroska pipe (<see cref="MatroskaStreamWriter"/>) on a writer thread; at the end the video is cut back to the last
    /// event's end plus <c>post</c> (a stream copy: every frame is a keyframe) and <c>run.json</c> is written.
    /// </summary>
    internal sealed class CaptureRecorder : IDisposable
    {
        /// <summary>Frames the writer may fall behind by before the render thread waits for a free buffer.</summary>
        public const int WriterDepth = 15;

        /// <summary>How long the render thread waits for a free buffer before it gives a frame up (and reports it).</summary>
        private static readonly TimeSpan BufferWait = TimeSpan.FromSeconds(2);

        /// <summary>The JSON the files are written with: text as it is (names, <c>&gt;</c>, <c>'</c>), not escaped.</summary>
        internal static readonly JsonWriterOptions JsonOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private static readonly JsonSerializerOptions SerializerOptions = new() { Encoder = JsonOptions.Encoder };

        /// <summary>
        /// The near-lossless video (the spec's default): all-intra H.264 at QP 6, 4:4:4, converted from the frame's RGB with the
        /// BT.709 matrix at full range and tagged so, which players and ffmpeg's own conversion back to RGB follow. A 1080p
        /// frame comes back within about 47 dB PSNR of the lossless one. The <c>ultrafast</c> preset encodes 1080p at 30 fps on
        /// about one core (<c>veryfast</c> and FFV1 take about 2.8, competing with the game for the CPU) for 38 MB/s against
        /// 34 (2026-12-08, 10 s of event 3504). Three threads still encode 3.4 times faster than the frames come, so the
        /// pre-roll a run starts with clears in well under a second without the encoder taking every core meanwhile.
        /// </summary>
        private static readonly string[] NearLosslessVideo =
        {
            "-vf", "scale=out_color_matrix=bt709:out_range=full",
            "-c:v", "libx264", "-preset", "ultrafast", "-qp", "6", "-g", "1", "-pix_fmt", "yuv444p", "-threads", "3",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "iec61966-2-1", "-color_range", "pc",
        };

        /// <summary>
        /// The lossless video: FFV1, every frame a keyframe, the alpha dropped. About 50 MB/s at 1080p, and about 2.8 cores at
        /// 30 fps: six threads keep it 1.5 times faster than the frames come.
        /// </summary>
        private static readonly string[] LosslessVideo =
        {
            "-c:v", "ffv1", "-level", "3", "-g", "1", "-slices", "16", "-slicecrc", "1", "-pix_fmt", "bgr0", "-threads", "6",
        };

        /// <summary>The spec version the files follow.</summary>
        public const int SpecVersion = 0;

        /// <summary>A frame on its way to the encoder.</summary>
        private sealed class Frame
        {
            public byte[]? Pixels;
            public CaptureRow Row = null!;
            public long PresentTimestamp;
        }

        private readonly CaptureSettings _settings;
        private readonly CaptureRunTracker _tracker;
        private readonly CaptureAudioRing? _audio;
        private readonly string _outputDirectory;
        private readonly string _ffmpeg;
        private readonly string _impl;

        // The pool and the pre-roll (the worker thread only, but buffers come back from the writer threads). _live holds the
        // current pool's buffers, under _poolSync: one from an earlier pool, coming back late, is dropped instead of joining.
        private readonly object _poolSync = new();
        private readonly HashSet<byte[]> _live = new();
        private readonly ConcurrentBag<byte[]> _free = new();
        private readonly SemaphoreSlim _freeCount = new(0);
        private readonly Queue<Frame> _preRoll = new();
        private int _poolWidth, _poolHeight, _poolFrames;
        private bool _bgra = true;

        private Run? _run;
        private int _runsFinished;
        private string? _lastRunDirectory;

        /// <summary>Runs handed to their writer that may still be encoding, cutting or writing <c>run.json</c>.</summary>
        private readonly List<Run> _writing = new();
        private int? _lastEventId;

        public CaptureRecorder(CaptureSettings settings, CaptureAudioRing? audio, string outputDirectory, string ffmpeg)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _tracker = new CaptureRunTracker(settings);
            _audio = audio;
            _outputDirectory = outputDirectory ?? throw new ArgumentNullException(nameof(outputDirectory));
            _ffmpeg = ffmpeg ?? throw new ArgumentNullException(nameof(ffmpeg));
            string version = typeof(CaptureRecorder).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
            _impl = $"GordianXI {version}";
        }

        /// <summary>The status line for <c>/capture status</c>.</summary>
        public string Status
        {
            get
            {
                var run = _run;
                string state = run != null ? $"run in progress ({run.Directory}, {run.FramesQueued} frames)" : "no run";
                string last = _lastEventId is { } id ? $"last event {id}" : "no event yet";
                string previous = _lastRunDirectory != null ? $"; last run {_lastRunDirectory}" : string.Empty;
                return $"Capture: {(_settings.Armed ? "armed" : "disarmed")}, {state}, {_runsFinished} run(s) finished, {last}; " +
                    $"mode {_settings.ModeText}, hold {_settings.HoldFrames}, choices {(_settings.ChoicesText is { Length: > 0 } c ? c : "none")}, " +
                    $"stamp {(_settings.Stamp ? "on" : "off")}, video {(_settings.Lossless ? "lossless" : "near-lossless")}, pre {_settings.PreSeconds:0.##} s, post {_settings.PostSeconds:0.##} s, " +
                    $"grace {_settings.GraceSeconds:0.##} s{previous}.";
            }
        }

        /// <summary>
        /// A free frame buffer for a frame of <paramref name="width"/> x <paramref name="height"/> (the capture's worker thread),
        /// allocating the pool when arming, after the back buffer changed size (a run in progress ends first) or, between runs,
        /// after <c>pre</c> changed. Waits for the
        /// encoder when every buffer is in use; null after <see cref="BufferWait"/>, and the frame is reported, not recorded.
        /// </summary>
        public byte[]? Rent(int width, int height, bool bgra, long presentTimestamp)
        {
            bool resized = _poolWidth != width || _poolHeight != height || _bgra != bgra;
            // A new pre (a new pool size) waits for the run in progress to end rather than ending it.
            if (resized || (_poolFrames != PoolSize() && _run == null))
            {
                if (_run != null) StopRun(presentTimestamp, "the back buffer changed size");
                AllocatePool(width, height, bgra);
            }
            return TakeBuffer();
        }

        /// <summary>
        /// Takes a frame (the capture's worker thread, in presentation order): its row, its present time (<see cref="Stopwatch"/>
        /// ticks) and its pixels in a buffer from <see cref="Rent"/>, rows packed; null when no buffer was free.
        /// </summary>
        public void OnFrame(CaptureRow row, long presentTimestamp, byte[]? pixels)
        {
            if (row.EventBegin is { } began) _lastEventId = began;
            var frame = new Frame { Row = row, PresentTimestamp = presentTimestamp, Pixels = pixels };
            if (pixels == null)
            {
                GordianLog.Warn(LogCategories.Capture, $"Capture: no free frame buffer for frame {row.Frame}; a black frame stands in for it.");
            }

            double seconds = presentTimestamp / (double)Stopwatch.Frequency;
            bool running = row.Event != null;
            var decision = _tracker.Observe(seconds, row.EventBegin != null, row.EventEnd != null, running);
            if (_run == null)
            {
                if (decision.Action == CaptureRunAction.Start)
                {
                    StartRun(frame);
                    return;
                }
                _preRoll.Enqueue(frame);
                while (_preRoll.Count > PreRollFrames()) Release(_preRoll.Dequeue());
                return;
            }
            _run.Enqueue(frame);
            if (decision.Action == CaptureRunAction.End) FinishRun(decision.KeepUntilSeconds);
        }

        /// <summary>Disarmed: a run in progress ends, keeping what it has, and the frame buffers go.</summary>
        public void Disarm(long presentTimestamp)
        {
            StopRun(presentTimestamp, "disarmed");
            ReleasePool();
        }

        /// <summary>Ends a run in progress now (the capture stopping or disarmed), keeping what was recorded.</summary>
        public void StopRun(long presentTimestamp, string why)
        {
            if (_run == null) return;
            GordianLog.Info(LogCategories.Capture, $"Capture: run stopped early ({why}).");
            var decision = _tracker.Stop(presentTimestamp / (double)Stopwatch.Frequency);
            FinishRun(decision?.KeepUntilSeconds ?? double.MaxValue);
        }

        private int PreRollFrames() => (int)Math.Ceiling(_settings.PreSeconds * CaptureDriver.FramesPerSecond) + 1;

        private int PoolSize() => PreRollFrames() + WriterDepth + 2;

        private void AllocatePool(int width, int height, bool bgra)
        {
            ReleasePool();
            _poolWidth = width;
            _poolHeight = height;
            _bgra = bgra;
            _poolFrames = PoolSize();
            lock (_poolSync)
            {
                for (int i = 0; i < _poolFrames; i++)
                {
                    var buffer = new byte[width * height * 4];
                    _live.Add(buffer);
                    _free.Add(buffer);
                    _freeCount.Release();
                }
            }
            GordianLog.Info(LogCategories.Capture,
                $"Capture: {_poolFrames} frame buffers of {width}x{height} ({(long)_poolFrames * width * height * 4 / (1024 * 1024)} MB) for a {_settings.PreSeconds:0.##} s pre-roll.");
        }

        private void ReleasePool()
        {
            if (_poolFrames == 0) return;
            _preRoll.Clear();
            lock (_poolSync)
            {
                while (_freeCount.Wait(0)) _free.TryTake(out _);
                _live.Clear();
            }
            _poolFrames = 0;
            _poolWidth = _poolHeight = 0;
        }

        private byte[]? TakeBuffer()
        {
            if (!_freeCount.Wait(BufferWait)) return null;
            return _free.TryTake(out var buffer) ? buffer : null;
        }

        private void Release(Frame frame)
        {
            var pixels = frame.Pixels;
            frame.Pixels = null;
            if (pixels != null) Return(pixels);
        }

        /// <summary>Gives a buffer from <see cref="Rent"/> back (any thread); one from a pool since released is dropped.</summary>
        public void Return(byte[] pixels)
        {
            lock (_poolSync)
            {
                if (!_live.Contains(pixels)) return;
                _free.Add(pixels);
                _freeCount.Release();
            }
        }

        /// <summary>
        /// Whether a pre-roll frame presented at <paramref name="frameTimestamp"/> is kept by a run whose first frame was
        /// presented at <paramref name="startTimestamp"/> (<see cref="Stopwatch"/> ticks): presented within <paramref name="preSeconds"/>.
        /// </summary>
        internal static bool InPreRoll(long startTimestamp, long frameTimestamp, double preSeconds) =>
            (startTimestamp - frameTimestamp) / (double)Stopwatch.Frequency <= preSeconds + 1e-6;

        /// <summary>
        /// Where a run is cut: the rows kept (those presented by <paramref name="keepUs"/>, all of them when none is) and the
        /// video's length, halfway to the first frame cut off (the next frame may have come sooner than 1/30 s), else one
        /// frame past the last. <paramref name="presentUs"/> are the rows' present times from the run's first frame, ascending.
        /// </summary>
        internal static (int Kept, long CutUs) CutPoint(IReadOnlyList<long> presentUs, long keepUs)
        {
            int kept = presentUs.Count;
            while (kept > 0 && presentUs[kept - 1] > keepUs) kept--;
            if (kept == 0) kept = presentUs.Count;
            long lastUs = kept > 0 ? presentUs[kept - 1] : 0;
            long cutUs = kept < presentUs.Count ? (lastUs + presentUs[kept]) / 2 : lastUs + 1_000_000 / CaptureDriver.FramesPerSecond;
            return (kept, cutUs);
        }

        private void StartRun(Frame first)
        {
            int eventId = first.Row.EventBegin ?? 0;
            string name = $"{DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}_{eventId}";
            string directory = Path.Combine(_outputDirectory, name);
            // Two runs of one event in the same second (no grace, no post) each get their own folder.
            for (int n = 2; Directory.Exists(directory); n++) directory = Path.Combine(_outputDirectory, $"{name}_{n}");
            try
            {
                _run = new Run(this, directory, _poolWidth, _poolHeight, _bgra);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // The run's folder cannot be made: the event goes unrecorded and its frames stay in the pre-roll.
                GordianLog.Error(LogCategories.Capture, $"Capture: event {eventId} is not recorded: {directory} could not be created.", ex);
                _tracker.Stop(first.PresentTimestamp / (double)Stopwatch.Frequency);
                _preRoll.Enqueue(first);
                while (_preRoll.Count > PreRollFrames()) Release(_preRoll.Dequeue());
                return;
            }
            var frames = new List<Frame>();
            while (_preRoll.Count > 0)
            {
                var old = _preRoll.Dequeue();
                if (InPreRoll(first.PresentTimestamp, old.PresentTimestamp, _settings.PreSeconds)) frames.Add(old);
                else Release(old);
            }
            frames.Add(first);
            GordianLog.Info(LogCategories.Capture, $"Capture: run started for event {eventId} at frame {first.Row.Frame}, {frames.Count - 1} pre-roll frames, in {directory}.");
            foreach (var frame in frames) _run.Enqueue(frame);
        }

        private void FinishRun(double keepUntilSeconds)
        {
            var run = _run;
            if (run == null) return;
            _run = null;
            _runsFinished++;
            _lastRunDirectory = run.Directory;
            run.Finish(keepUntilSeconds);
            _writing.RemoveAll(r => r.IsDone);
            _writing.Add(run);
        }

        /// <summary>
        /// Ends any run (keeping what it has) and waits for every run's files: the encoder, the cut and <c>run.json</c> run on
        /// background writer threads, which the process would otherwise end mid-file.
        /// </summary>
        public void Dispose()
        {
            if (_run != null) FinishRun(double.MaxValue);
            foreach (var run in _writing)
            {
                if (!run.WaitDone(WriterExitWait))
                    GordianLog.Warn(LogCategories.Capture, $"Capture: the run in {run.Directory} was still being written at exit; its files may be incomplete.");
            }
            _writing.Clear();
        }

        /// <summary>How long exit waits for a run's files (the encoder can take a while on a long lossless run).</summary>
        private static readonly TimeSpan WriterExitWait = TimeSpan.FromMinutes(5);

        /// <summary>
        /// Starts <paramref name="info"/> and sets the process up with <paramref name="attach"/>. When that throws, the
        /// process is killed and disposed before the exception goes on, so no encoder is left running with nothing to feed it.
        /// </summary>
        internal static Process StartAttached(ProcessStartInfo info, Action<Process> attach)
        {
            var process = Process.Start(info) ?? throw new InvalidOperationException($"{info.FileName} did not start.");
            try
            {
                attach(process);
                return process;
            }
            catch
            {
                try
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                }
                catch (Exception kill) when (kill is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It exited meanwhile.
                }
                process.Dispose();
                throw;
            }
        }

        /// <summary>
        /// One run: its directory, the queue to the writer thread, the encoder and the timeline. The writer thread owns the
        /// encoder, the files and the audio position; the render thread only enqueues.
        /// </summary>
        private sealed class Run
        {
            private readonly CaptureRecorder _owner;
            private readonly BlockingCollection<Frame> _queue = new();
            private readonly Thread _thread;
            private readonly ManualResetEventSlim _done = new();
            private readonly int _width, _height;
            private readonly bool _bgra;
            private double _keepUntil = double.MaxValue;
            private int _queued;

            public Run(CaptureRecorder owner, string directory, int width, int height, bool bgra)
            {
                _owner = owner;
                Directory = directory;
                _width = width;
                _height = height;
                _bgra = bgra;
                _lossless = owner._settings.Lossless;
                System.IO.Directory.CreateDirectory(directory);
                _thread = new Thread(Write) { IsBackground = true, Name = "GordianXI Capture Writer" };
                _thread.Start();
            }

            public string Directory { get; }

            public int FramesQueued => Volatile.Read(ref _queued);

            public void Enqueue(Frame frame)
            {
                Interlocked.Increment(ref _queued);
                _queue.Add(frame);
            }

            public void Finish(double keepUntilSeconds)
            {
                Volatile.Write(ref _keepUntil, keepUntilSeconds);
                _queue.CompleteAdding();
            }

            /// <summary>Waits for the run's files; false when <paramref name="timeout"/> passed first.</summary>
            public bool WaitDone(TimeSpan timeout) => _done.Wait(timeout);

            /// <summary>Whether the run's files are written.</summary>
            public bool IsDone => _done.IsSet;

            /// <summary>
            /// The writer thread: <see cref="WriteFiles"/>; whatever it fails on, the frames still queued go back to the pool
            /// and the run counts as done.
            /// </summary>
            private void Write()
            {
                try
                {
                    WriteFiles();
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Capture, $"Capture: the run in {Directory} could not be written.", ex);
                }
                finally
                {
                    foreach (var frame in _queue.GetConsumingEnumerable()) _owner.Release(frame);
                    _done.Set();
                }
            }

            /// <summary>Encoder pipe and timeline, frame by frame, then the cut and <c>run.json</c>.</summary>
            private void WriteFiles()
            {
                string partVideo = Path.Combine(Directory, "video.part.mkv");
                string video = Path.Combine(Directory, "video.mkv");
                string partTimeline = Path.Combine(Directory, "timeline.part.jsonl");
                var rows = new List<(long Frame, long PresentUs, string Json)>();
                var events = new List<(int Id, long Begin, long? End, string? Why)>();
                var late = new List<long>();
                var dropped = new List<long>();
                byte[]? blank = null;
                Process? encoder = null;
                MatroskaStreamWriter? mkv = null;
                string? encoderError = null;
                long firstPresent = 0;
                long firstFrame = -1;
                long audioStart = 0, audioNext = 0;
                var audio = _owner._audio;
                bool hasAudio = audio != null;
                short[] audioBuffer = new short[4800 * 2];
                byte[] audioBytes = new byte[audioBuffer.Length * 2];
                var jsonBuffer = new System.Buffers.ArrayBufferWriter<byte>(1024);
                using var timeline = new StreamWriter(partTimeline, false, new UTF8Encoding(false));
                try
                {
                    foreach (var frame in _queue.GetConsumingEnumerable())
                    {
                        try
                        {
                            if (firstFrame < 0)
                            {
                                firstFrame = frame.Row.Frame;
                                firstPresent = frame.PresentTimestamp;
                                if (audio != null && audio.IndexAt(firstPresent) is { } index)
                                {
                                    audioStart = audioNext = index;
                                }
                                else hasAudio = false;
                                (encoder, mkv, encoderError) = StartEncoder(partVideo, hasAudio ? audio!.SampleRate : 0);
                                timeline.WriteLine(HeaderJson());
                                timeline.Flush();
                            }
                            long presentUs = (long)Math.Round((frame.PresentTimestamp - firstPresent) * 1_000_000.0 / Stopwatch.Frequency);
                            if (mkv != null)
                            {
                                if (hasAudio)
                                {
                                    long target = audioStart + presentUs * audio!.SampleRate / 1_000_000;
                                    while (audioNext < target)
                                    {
                                        int count = (int)Math.Min(target - audioNext, audioBuffer.Length / 2);
                                        long available = audio.End - audioNext;
                                        if (available <= 0) break;
                                        count = (int)Math.Min(count, available);
                                        var span = audioBuffer.AsSpan(0, count * 2);
                                        if (!audio.Read(audioNext, span)) break;
                                        Buffer.BlockCopy(audioBuffer, 0, audioBytes, 0, count * 4);
                                        long at = (audioNext - audioStart) * 1_000_000 / audio.SampleRate;
                                        mkv.WriteBlock(MatroskaStreamWriter.AudioTrack, at, audioBytes.AsSpan(0, count * 4));
                                        audioNext += count;
                                    }
                                }
                                // A frame with no buffer gets a black one, so video frame i stays timeline row i.
                                var pixels = frame.Pixels ?? (blank ??= new byte[_width * _height * 4]);
                                mkv.WriteBlock(MatroskaStreamWriter.VideoTrack, presentUs, pixels);
                            }
                            jsonBuffer.Clear();
                            using (var json = new Utf8JsonWriter(jsonBuffer, JsonOptions))
                            {
                                frame.Row.WriteJson(json, presentUs);
                            }
                            string line = Encoding.UTF8.GetString(jsonBuffer.WrittenSpan);
                            timeline.WriteLine(line);
                            // Readers follow the live file (a waiting choice, an event's end): each row is on disk as it is written.
                            timeline.Flush();
                            rows.Add((frame.Row.Frame, presentUs, line));
                            if (frame.Pixels == null) dropped.Add(frame.Row.Frame);
                            if (frame.Row.StepFrames > GameFrameClock.MinStepFrames) late.Add(frame.Row.Frame);
                            if (frame.Row.EventBegin is { } began) events.Add((began, frame.Row.Frame, null, null));
                            if (frame.Row.EventEnd is { } ended)
                            {
                                int at = events.FindLastIndex(e => e.Id == ended.Id && e.End == null);
                                if (at >= 0) events[at] = events[at] with { End = frame.Row.Frame, Why = CaptureRow.EndText(ended.Why) };
                            }
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                        {
                            encoderError ??= $"The encoder pipe closed: {ex.Message}";
                            GordianLog.Warn(LogCategories.Capture, $"Capture: {encoderError}");
                            mkv = null;
                        }
                        catch (Exception ex)
                        {
                            GordianLog.Error(LogCategories.Capture, $"Capture: frame {frame.Row.Frame} could not be written.", ex);
                        }
                        finally
                        {
                            _owner.Release(frame);
                        }
                    }
                }
                catch (Exception ex)
                {
                    encoderError ??= ex.Message;
                    GordianLog.Error(LogCategories.Capture, "Capture: the run's writer failed.", ex);
                }
                timeline.Dispose(); // closed before the part file is deleted: Windows refuses to delete an open file
                encoderError = CloseEncoder(encoder, encoderError);

                // Cut back to the last event's end plus post: the frames presented by then.
                double keepUntil = Volatile.Read(ref _keepUntil);
                long keepUs = keepUntil >= double.MaxValue / 2 ? long.MaxValue
                    : (long)Math.Floor((keepUntil - firstPresent / (double)Stopwatch.Frequency) * 1_000_000.0);
                var (kept, cutUs) = CutPoint(rows.ConvertAll(r => r.PresentUs), keepUs);
                try
                {
                    using (var final = new StreamWriter(Path.Combine(Directory, "timeline.jsonl"), false, new UTF8Encoding(false)))
                    {
                        final.WriteLine(HeaderJson());
                        for (int i = 0; i < kept; i++) final.WriteLine(rows[i].Json);
                    }
                    File.Delete(partTimeline);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    GordianLog.Warn(LogCategories.Capture, $"Capture: the timeline could not be written: {ex.Message}");
                }
                if (encoderError == null && File.Exists(partVideo))
                {
                    encoderError = CutVideo(partVideo, video, kept, cutUs);
                }
                long lastFrame = kept > 0 ? rows[kept - 1].Frame : firstFrame;
                WriteRunJson(kept, firstFrame, lastFrame, events, late, dropped, hasAudio, audio, audioStart, firstPresent, encoderError);
                GordianLog.Info(LogCategories.Capture, $"Capture: run written, {kept} frames ({firstFrame}-{lastFrame}){(encoderError != null ? $", encoder: {encoderError}" : string.Empty)}, in {Directory}.");
            }

            private string HeaderJson() =>
                $"{{\"type\":\"header\",\"spec\":{SpecVersion},\"impl\":{JsonSerializer.Serialize(_owner._impl, SerializerOptions)},\"fps\":{CaptureDriver.FramesPerSecond},\"width\":{_width},\"height\":{_height}}}";

            /// <summary>
            /// Starts ffmpeg reading the Matroska stream on its input: the near-lossless H.264 video, or FFV1 when the run is
            /// lossless (every frame a keyframe either way), and FLAC audio, the timestamps passed through. Null writer and the error when it cannot start.
            /// </summary>
            private (Process?, MatroskaStreamWriter?, string?) StartEncoder(string path, int audioRate)
            {
                var info = new ProcessStartInfo(_owner._ffmpeg)
                {
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                foreach (string arg in new[] { "-hide_banner", "-nostats", "-loglevel", "error", "-filter_threads", "2", "-f", "matroska", "-i", "pipe:0", "-map", "0", "-fps_mode", "passthrough" })
                {
                    info.ArgumentList.Add(arg);
                }
                foreach (string arg in _lossless ? LosslessVideo : NearLosslessVideo) info.ArgumentList.Add(arg);
                if (audioRate > 0)
                {
                    info.ArgumentList.Add("-c:a");
                    info.ArgumentList.Add("flac");
                }
                info.ArgumentList.Add("-y");
                info.ArgumentList.Add(path);
                try
                {
                    MatroskaStreamWriter? writer = null;
                    var process = StartAttached(info, started =>
                    {
                        try
                        {
                            // The encoder gives way to the game: its CPU use must not delay the frames it records.
                            started.PriorityClass = ProcessPriorityClass.BelowNormal;
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
                        {
                            GordianLog.Debug(LogCategories.Capture, $"Capture: the encoder's priority could not be lowered ({ex.Message}).");
                        }
                        started.ErrorDataReceived += (_, e) =>
                        {
                            if (e.Data != null) GordianLog.Warn(LogCategories.Capture, $"Capture ffmpeg: {e.Data}");
                        };
                        started.BeginErrorReadLine();
                        var stream = new BufferedStream(started.StandardInput.BaseStream, 1 << 20);
                        writer = new MatroskaStreamWriter(stream);
                        writer.WriteHeader(_width, _height, _bgra ? "BGRA" : "RGBA", audioRate);
                        _encoderInput = stream;
                    });
                    return (process, writer, null);
                }
                catch (Exception ex)
                {
                    string error = $"ffmpeg ({_owner._ffmpeg}) could not start: {ex.Message}";
                    GordianLog.Error(LogCategories.Capture, $"Capture: {error}", ex);
                    return (null, null, error);
                }
            }

            private Stream? _encoderInput;

            /// <summary>Whether this run's video is lossless (<see cref="CaptureSettings.Lossless"/> when it started).</summary>
            private readonly bool _lossless;

            private string? CloseEncoder(Process? encoder, string? error)
            {
                if (encoder == null) return error;
                try
                {
                    _encoderInput?.Flush();
                    _encoderInput?.Dispose();
                }
                catch (IOException ex)
                {
                    error ??= $"The encoder pipe closed: {ex.Message}";
                }
                if (!encoder.WaitForExit(TimeSpan.FromMinutes(5)))
                {
                    encoder.Kill();
                    error ??= "ffmpeg did not finish within 5 minutes.";
                }
                else if (encoder.ExitCode != 0)
                {
                    error ??= $"ffmpeg exited with {encoder.ExitCode}.";
                }
                encoder.Dispose();
                return error;
            }

            /// <summary>
            /// Cuts the recorded video to its first <paramref name="frames"/> frames and the audio to <paramref name="durationUs"/>
            /// with a stream copy (every frame is a keyframe), then drops the uncut file. <c>-nostdin</c>: the cut must not read
            /// the console it inherits (under <c>dotnet run</c>).
            /// </summary>
            private string? CutVideo(string part, string video, int frames, long durationUs)
            {
                var info = new ProcessStartInfo(_owner._ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                foreach (string arg in new[]
                {
                    "-nostdin", "-hide_banner", "-nostats", "-loglevel", "error", "-i", part, "-map", "0", "-c", "copy",
                    "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                    "-t", (durationUs / 1_000_000.0).ToString("0.000000", CultureInfo.InvariantCulture), "-y", video,
                })
                {
                    info.ArgumentList.Add(arg);
                }
                try
                {
                    using var process = Process.Start(info)!;
                    string errors = process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0) return $"the cut failed ({process.ExitCode}): {errors.Trim()}";
                    File.Delete(part);
                    return null;
                }
                catch (Exception ex)
                {
                    return $"the cut failed: {ex.Message}";
                }
            }

            private void WriteRunJson(int frames, long firstFrame, long lastFrame, List<(int Id, long Begin, long? End, string? Why)> events,
                List<long> late, List<long> dropped, bool hasAudio, CaptureAudioRing? audio, long audioStart, long firstPresent, string? encoderError)
            {
                var settings = _owner._settings;
                try
                {
                    using var file = File.Create(Path.Combine(Directory, "run.json"));
                    using var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true, Encoder = JsonOptions.Encoder });
                    json.WriteStartObject();
                    json.WriteString("impl", _owner._impl);
                    json.WriteNumber("spec", SpecVersion);
                    json.WriteNumber("fps", CaptureDriver.FramesPerSecond);
                    json.WriteNumber("width", _width);
                    json.WriteNumber("height", _height);
                    json.WriteNumber("frames", frames);
                    json.WriteNumber("first_frame", firstFrame);
                    json.WriteNumber("last_frame", lastFrame);
                    json.WriteStartArray("events");
                    foreach (var e in events)
                    {
                        if (e.Begin > lastFrame) continue;
                        json.WriteStartObject();
                        json.WriteNumber("id", e.Id);
                        json.WriteNumber("begin_frame", e.Begin);
                        if (e.End is { } end && end <= lastFrame) json.WriteNumber("end_frame", end);
                        if (e.Why != null && e.End <= lastFrame) json.WriteString("why", e.Why);
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                    json.WriteStartObject("settings");
                    json.WriteString("mode", settings.ModeText);
                    json.WriteNumber("hold", settings.HoldFrames);
                    json.WriteBoolean("stamp", settings.Stamp);
                    json.WriteNumber("pre", settings.PreSeconds);
                    json.WriteNumber("post", settings.PostSeconds);
                    json.WriteNumber("grace", settings.GraceSeconds);
                    json.WriteString("encoder", _owner._ffmpeg);
                    json.WriteString("video", _lossless ? "lossless: FFV1, bgr0" : "near-lossless: H.264 all-intra, QP 6, yuv444p, BT.709 full range");
                    json.WriteEndObject();
                    if (hasAudio && audio != null)
                    {
                        json.WriteString("audio", "mixer");
                        json.WriteNumber("audio_rate", audio.SampleRate);
                        // Where the model put the first frame, against where the mixer's latest chunks put it now: the drift over the run.
                        if (audio.IndexAt(firstPresent) is { } now) json.WriteNumber("audio_drift_samples", now - audioStart);
                        json.WriteString("audio_offset", "mix time: a sound is placed when the mixer mixed it, within one 512-frame chunk; the output device's queue (about 43 ms) is not included");
                    }
                    else
                    {
                        json.WriteString("audio", "none");
                    }
                    json.WriteStartArray("known_bad_frames");
                    foreach (long frame in dropped)
                    {
                        if (frame > lastFrame) continue;
                        json.WriteStartObject();
                        json.WriteNumber("frame", frame);
                        json.WriteString("why", "black: no free frame buffer (the encoder fell behind)");
                        json.WriteEndObject();
                    }
                    json.WriteEndArray();
                    json.WriteStartArray("late_frames");
                    foreach (long frame in late)
                    {
                        if (frame <= lastFrame) json.WriteNumberValue(frame);
                    }
                    json.WriteEndArray();
                    if (encoderError != null) json.WriteString("encoder_error", encoderError);
                    json.WriteEndObject();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    GordianLog.Warn(LogCategories.Capture, $"Capture: run.json could not be written: {ex.Message}");
                }
            }
        }
    }
}

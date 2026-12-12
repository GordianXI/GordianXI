// src/Gordian.Engine/Capture/CaptureRunTracker.cs
using System;

namespace Gordian.Engine.Capture
{
    /// <summary>What the run tracker decided on a frame.</summary>
    public enum CaptureRunAction : byte
    {
        /// <summary>Nothing changes.</summary>
        None,

        /// <summary>
        /// A run starts: this frame is an event's tick 0. The run keeps the frames presented up to <c>pre</c> seconds before it.
        /// </summary>
        Start,

        /// <summary>
        /// The run ends: no event joined within the grace window. It keeps the frames presented up to
        /// <see cref="CaptureRunDecision.KeepUntilSeconds"/> (the last event's end plus the post window).
        /// </summary>
        End,
    }

    /// <summary>A frame's decision, with the present time the run keeps frames up to when it ends.</summary>
    public readonly record struct CaptureRunDecision(CaptureRunAction Action, double KeepUntilSeconds);

    /// <summary>
    /// When the capture records (cutscene capture spec, "Recording"): an event's tick 0 starts a run, which keeps the
    /// <c>pre</c> seconds before it. After an event ends the run goes on; another event starting within <c>grace</c>
    /// seconds joins it, otherwise it ends <c>post</c> seconds after the last event's end. Since that is only known once
    /// the grace window has passed, the run records on until then and the App trims it back to the end plus <c>post</c>.
    /// Times are present times in seconds.
    /// </summary>
    public sealed class CaptureRunTracker
    {
        private readonly CaptureSettings _settings;
        private bool _recording;
        private double? _lastEnd;

        public CaptureRunTracker(CaptureSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>Whether a run is recording.</summary>
        public bool IsRecording => _recording;

        /// <summary>
        /// Takes one frame: its present time, whether an event's tick 0 was on it, whether an event ended on it, and whether
        /// an event is still running after it.
        /// </summary>
        public CaptureRunDecision Observe(double presentSeconds, bool began, bool ended, bool eventRunning)
        {
            if (!_recording)
            {
                if (!began) return default;
                _recording = true;
                _lastEnd = null;
                return new CaptureRunDecision(CaptureRunAction.Start, 0);
            }
            if (began || eventRunning)
            {
                _lastEnd = null;
                if (ended && !eventRunning) _lastEnd = presentSeconds;
                return default;
            }
            if (ended) _lastEnd = presentSeconds;
            // No event runs and none ended: its end was never seen (the viewport's character changed mid-event, a frame was
            // lost). The run ends as if the event had ended here, rather than recording on until some later event ends.
            _lastEnd ??= presentSeconds;
            double end = _lastEnd.Value;
            double wait = Math.Max(_settings.GraceSeconds, _settings.PostSeconds);
            if (presentSeconds < end + wait) return default;
            _recording = false;
            _lastEnd = null;
            return new CaptureRunDecision(CaptureRunAction.End, end + _settings.PostSeconds);
        }

        /// <summary>
        /// Ends a run now (disarmed, or the capture stops): it keeps every frame presented so far, or up to the last event's
        /// end plus <c>post</c> when that is earlier. Null when no run records.
        /// </summary>
        public CaptureRunDecision? Stop(double presentSeconds)
        {
            if (!_recording) return null;
            _recording = false;
            double keep = _lastEnd is { } end ? Math.Min(presentSeconds, end + _settings.PostSeconds) : presentSeconds;
            _lastEnd = null;
            return new CaptureRunDecision(CaptureRunAction.End, keep);
        }
    }
}

// src/Gordian.Engine/Capture/CaptureSettings.cs
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Gordian.Engine.Capture
{
    /// <summary>How the capture advances a waiting line or query (<c>docs/events/capture-mode.md</c>).</summary>
    public enum CaptureAdvanceMode : byte
    {
        /// <summary>Press once the gate has been open for the hold.</summary>
        Gated,

        /// <summary>Press a fixed number of frames after the prompt appears, ignoring the gate.</summary>
        Hold,

        /// <summary>Never press.</summary>
        Manual,
    }

    /// <summary>
    /// The capture mode's settings: how it advances, the choice answers, the stamp and the run window. Set from the launch
    /// arguments and changed by <c>/capture</c>; read every frame. Thread safe: the commands run on the game tick, the frame
    /// reads them on the render thread.
    /// </summary>
    public sealed class CaptureSettings
    {
        /// <summary>Frames the capture waits after the gate opens before it presses (spec default).</summary>
        public const int DefaultHoldFrames = 15;

        /// <summary>Seconds of frames kept before an event's tick 0, and after the last event's end (spec defaults).</summary>
        public const double DefaultPreSeconds = 2.0, DefaultPostSeconds = 2.0;

        /// <summary>
        /// The longest <c>pre</c>: the pre-roll keeps that many seconds of full frames in memory (about 600 MB for 2 s at
        /// 1080p), allocated when arming.
        /// </summary>
        public const double MaxPreSeconds = 10.0;

        /// <summary>Seconds after an event's end within which another event joins the same run (spec default).</summary>
        public const double DefaultGraceSeconds = 10.0;

        private readonly object _sync = new();
        private readonly Queue<int> _choices = new();
        private CaptureAdvanceMode _mode = CaptureAdvanceMode.Gated;
        private int _holdFrames = DefaultHoldFrames;
        private int _modeHoldFrames = DefaultHoldFrames;
        private bool _stamp = true;
        private bool _lossless;
        private bool _armed = true;
        private double _pre = DefaultPreSeconds, _post = DefaultPostSeconds, _grace = DefaultGraceSeconds;

        /// <summary>The advance mode.</summary>
        public CaptureAdvanceMode Mode { get { lock (_sync) return _mode; } }

        /// <summary>The frames <c>hold N</c> mode presses after a prompt appears (at least 1).</summary>
        public int ModeHoldFrames { get { lock (_sync) return _modeHoldFrames; } }

        /// <summary>Frames the gate stays open before the press, in gated mode (at least 1: the press is always on a later frame).</summary>
        public int HoldFrames
        {
            get { lock (_sync) return _holdFrames; }
            set { lock (_sync) _holdFrames = Math.Max(1, value); }
        }

        /// <summary>Whether the stamp is drawn. Turning it off changes nothing else.</summary>
        public bool Stamp
        {
            get { lock (_sync) return _stamp; }
            set { lock (_sync) _stamp = value; }
        }

        /// <summary>
        /// Whether runs are recorded lossless (FFV1) rather than near-lossless (all-intra H.264 at QP 6, 4:4:4), the spec's
        /// default. Read when a run starts.
        /// </summary>
        public bool Lossless
        {
            get { lock (_sync) return _lossless; }
            set { lock (_sync) _lossless = value; }
        }

        /// <summary>Whether frames are captured into the rolling buffer and events start runs.</summary>
        public bool Armed
        {
            get { lock (_sync) return _armed; }
            set { lock (_sync) _armed = value; }
        }

        /// <summary>Seconds kept before an event's tick 0, at most <see cref="MaxPreSeconds"/>.</summary>
        public double PreSeconds
        {
            get { lock (_sync) return _pre; }
            set { lock (_sync) _pre = Math.Clamp(value, 0, MaxPreSeconds); }
        }

        /// <summary>Seconds kept after the last event's end.</summary>
        public double PostSeconds
        {
            get { lock (_sync) return _post; }
            set { lock (_sync) _post = Math.Max(0, value); }
        }

        /// <summary>Seconds within which another event joins the run.</summary>
        public double GraceSeconds
        {
            get { lock (_sync) return _grace; }
            set { lock (_sync) _grace = Math.Max(0, value); }
        }

        /// <summary>Sets the advance mode; <paramref name="holdFrames"/> is the delay of <see cref="CaptureAdvanceMode.Hold"/>.</summary>
        public void SetMode(CaptureAdvanceMode mode, int holdFrames = DefaultHoldFrames)
        {
            lock (_sync)
            {
                _mode = mode;
                if (mode == CaptureAdvanceMode.Hold) _modeHoldFrames = Math.Max(1, holdFrames);
            }
        }

        /// <summary>Replaces the queued choice answers (shown rows, 1-based).</summary>
        public void SetChoices(IEnumerable<int> answers)
        {
            ArgumentNullException.ThrowIfNull(answers);
            lock (_sync)
            {
                _choices.Clear();
                foreach (int answer in answers) _choices.Enqueue(answer);
            }
        }

        /// <summary>Adds an answer at the end of the queue (<c>/capture choose N</c>).</summary>
        public void AddChoice(int answer)
        {
            lock (_sync) _choices.Enqueue(answer);
        }

        /// <summary>Whether an answer is queued.</summary>
        public bool HasChoice { get { lock (_sync) return _choices.Count > 0; } }

        /// <summary>Takes the next answer, or null.</summary>
        public int? TakeChoice()
        {
            lock (_sync) return _choices.Count > 0 ? _choices.Dequeue() : null;
        }

        /// <summary>The answers still queued, as <c>2,1</c>.</summary>
        public string ChoicesText
        {
            get { lock (_sync) return string.Join(",", _choices); }
        }

        /// <summary>The mode as <c>gated</c>, <c>hold N</c> or <c>manual</c>.</summary>
        public string ModeText
        {
            get
            {
                lock (_sync)
                {
                    return _mode switch
                    {
                        CaptureAdvanceMode.Hold => $"hold {_modeHoldFrames}",
                        CaptureAdvanceMode.Manual => "manual",
                        _ => "gated",
                    };
                }
            }
        }

        /// <summary>
        /// Parses a mode: <c>gated</c>, <c>manual</c>, <c>hold N</c> or <c>hold:N</c>. False on anything else.
        /// </summary>
        public static bool TryParseMode(string text, out CaptureAdvanceMode mode, out int holdFrames)
        {
            mode = CaptureAdvanceMode.Gated;
            holdFrames = DefaultHoldFrames;
            string[] words = (text ?? string.Empty).Trim().ToLowerInvariant().Split(new[] { ' ', ':' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 1 && words[0] == "gated") return true;
            if (words.Length == 1 && words[0] == "manual")
            {
                mode = CaptureAdvanceMode.Manual;
                return true;
            }
            if (words.Length == 2 && words[0] == "hold" && int.TryParse(words[1], NumberStyles.None, CultureInfo.InvariantCulture, out holdFrames))
            {
                mode = CaptureAdvanceMode.Hold;
                return true;
            }
            return false;
        }

        /// <summary>Parses a choice list (<c>2,1</c>: shown rows, 1-based). False when any entry is not a positive number.</summary>
        public static bool TryParseChoices(string text, out List<int> answers)
        {
            answers = new List<int>();
            foreach (string part in (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int answer) || answer < 1) return false;
                answers.Add(answer);
            }
            return true;
        }
    }
}

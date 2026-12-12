// src/Gordian.Engine/Capture/CaptureCommands.cs
using System;
using System.Globalization;

namespace Gordian.Engine.Capture
{
    /// <summary>
    /// <c>/capture</c>, the capture mode's runtime controls (<c>docs/events/capture-mode.md</c>). The command exists only
    /// while the client runs with <c>--capture</c>; the App passes its status line in.
    /// </summary>
    public static class CaptureCommands
    {
        /// <summary>The usage line.</summary>
        public const string Usage =
            "Usage: /capture [status | arm | disarm | mode gated|hold N|manual | hold N | choices 2,1 | choose N | stamp on|off | lossless on|off | pre S | post S | grace S]";

        /// <summary>Applies <paramref name="args"/> to <paramref name="settings"/> and returns the reply; <paramref name="status"/> gives the status line.</summary>
        public static string Apply(CaptureSettings settings, string args, Func<string> status)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(status);
            string[] words = (args ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (words.Length == 0 || (words.Length == 1 && words[0].Equals("status", StringComparison.OrdinalIgnoreCase))) return status();
            string verb = words[0].ToLowerInvariant();
            string rest = string.Join(' ', words, 1, words.Length - 1);
            switch (verb)
            {
                case "arm" when words.Length == 1:
                    settings.Armed = true;
                    return "Capture: armed.";
                case "disarm" when words.Length == 1:
                    settings.Armed = false;
                    return "Capture: disarmed.";
                case "mode" when CaptureSettings.TryParseMode(rest, out var mode, out int modeHold):
                    settings.SetMode(mode, modeHold);
                    return $"Capture: mode {settings.ModeText}.";
                case "hold" when words.Length == 2 && TryFrames(words[1], out int hold):
                    settings.HoldFrames = hold;
                    return $"Capture: gate hold {settings.HoldFrames} frames.";
                case "choices" when CaptureSettings.TryParseChoices(rest, out var answers):
                    settings.SetChoices(answers);
                    return $"Capture: choices {(answers.Count > 0 ? settings.ChoicesText : "none")}.";
                case "choose" when words.Length == 2 && TryFrames(words[1], out int answer) && answer >= 1:
                    settings.AddChoice(answer);
                    return $"Capture: choice {answer} queued.";
                case "stamp" when words.Length == 2 && words[1].ToLowerInvariant() is "on" or "off":
                    settings.Stamp = words[1].Equals("on", StringComparison.OrdinalIgnoreCase);
                    return $"Capture: stamp {(settings.Stamp ? "on" : "off")}.";
                case "lossless" when words.Length == 2 && words[1].ToLowerInvariant() is "on" or "off":
                    settings.Lossless = words[1].Equals("on", StringComparison.OrdinalIgnoreCase);
                    return $"Capture: video {(settings.Lossless ? "lossless (FFV1)" : "near-lossless (H.264, QP 6)")} from the next run.";
                case "pre" or "post" or "grace" when words.Length == 2 && TrySeconds(words[1], out double seconds)
                    && (verb != "pre" || seconds <= CaptureSettings.MaxPreSeconds):
                    if (verb == "pre") settings.PreSeconds = seconds;
                    else if (verb == "post") settings.PostSeconds = seconds;
                    else settings.GraceSeconds = seconds;
                    return $"Capture: {verb} {seconds.ToString("0.###", CultureInfo.InvariantCulture)} s.";
                default:
                    return Usage;
            }
        }

        private static bool TryFrames(string text, out int value) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

        private static bool TrySeconds(string text, out double value) =>
            double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value) && value >= 0 && value <= 600;
    }
}

// src/Gordian.App/Capture/CaptureLaunchOptions.cs
using System;
using System.Collections.Generic;
using System.IO;
using Gordian.Engine.Capture;

namespace Gordian.App.Capture
{
    /// <summary>
    /// The cutscene capture mode's launch arguments (<c>docs/events/capture-mode.md</c>). A hidden test mode: no setting or
    /// settings page turns it on, only <c>--capture</c> on the command line.
    /// <list type="bullet">
    /// <item><c>--capture</c>: capture mode on, armed.</item>
    /// <item><c>--capture-out DIR</c>: where run directories go (default <c>captures</c> in the data folder).</item>
    /// <item><c>--capture-ffmpeg PATH</c>: the encoder (default <c>ffmpeg</c> on the PATH).</item>
    /// <item><c>--capture-mode gated|hold:N|manual</c>, <c>--capture-hold N</c>, <c>--capture-choices 2,1</c>,
    /// <c>--capture-stamp on|off</c>, <c>--capture-pre S</c>, <c>--capture-post S</c>, <c>--capture-grace S</c>,
    /// <c>--capture-arm on|off</c>.</item>
    /// <item><c>--capture-lossless</c>: lossless FFV1 video instead of the near-lossless H.264 default.</item>
    /// </list>
    /// Other arguments are left alone; a capture option without <c>--capture</c> does nothing.
    /// </summary>
    public sealed record CaptureLaunchOptions(bool Enabled, string? OutputDirectory, string FfmpegPath, IReadOnlyList<string> Errors)
    {
        /// <summary>Applies the mode, hold, choices, stamp, arming, video and window options to the capture's settings.</summary>
        public Action<CaptureSettings> ApplyTo { get; init; } = _ => { };

        /// <summary>
        /// Reads the options from the process arguments. Each settings option is the <c>/capture</c> command of that name
        /// (<see cref="CaptureCommands"/>), so both take the same values; one the command refuses is reported in
        /// <see cref="Errors"/> and left out.
        /// </summary>
        public static CaptureLaunchOptions Parse(string[] args)
        {
            ArgumentNullException.ThrowIfNull(args);
            bool enabled = false;
            string? output = null;
            string ffmpeg = "ffmpeg";
            var errors = new List<string>();
            var commands = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                string name = args[i].ToLowerInvariant();
                if (name == "--capture")
                {
                    enabled = true;
                    continue;
                }
                if (name == "--capture-lossless")
                {
                    commands.Add("lossless on");
                    continue;
                }
                if (!name.StartsWith("--capture-", StringComparison.Ordinal)) continue;
                if (i + 1 >= args.Length)
                {
                    errors.Add($"{args[i]} needs a value.");
                    continue;
                }
                string value = args[++i];
                string verb = name["--capture-".Length..];
                switch (verb)
                {
                    case "out":
                        output = value;
                        continue;
                    case "ffmpeg":
                        ffmpeg = value;
                        continue;
                }
                string? command = verb switch
                {
                    "mode" or "hold" or "choices" or "stamp" or "pre" or "post" or "grace" => $"{verb} {value}",
                    "arm" => value.ToLowerInvariant() switch { "on" => "arm", "off" => "disarm", _ => null },
                    _ => null,
                };
                // The command's own rules decide: a value it refuses is reported, not applied.
                if (command == null || CaptureCommands.Apply(new CaptureSettings(), command, () => string.Empty) == CaptureCommands.Usage)
                {
                    errors.Add($"{args[i - 1]} {value}: not understood.");
                    continue;
                }
                commands.Add(command);
            }
            return new CaptureLaunchOptions(enabled, output, ffmpeg, errors)
            {
                ApplyTo = settings =>
                {
                    foreach (string command in commands) CaptureCommands.Apply(settings, command, () => string.Empty);
                },
            };
        }

        /// <summary>The run directories' folder: <see cref="OutputDirectory"/>, else <c>captures</c> under <paramref name="dataRoot"/>.</summary>
        public string ResolveOutputDirectory(string dataRoot) =>
            Path.GetFullPath(OutputDirectory ?? Path.Combine(dataRoot, "captures"));
    }
}

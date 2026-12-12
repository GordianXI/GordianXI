// tests/Gordian.App.Tests/Capture/MatroskaStreamWriterTests.cs
using System;
using System.Diagnostics;
using System.IO;
using Gordian.App.Capture;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>
    /// The capture's Matroska pipe: the variable-length sizes, and (where an ffmpeg is on the PATH) a stream ffmpeg reads
    /// back with every frame at its own timestamp.
    /// </summary>
    public class MatroskaStreamWriterTests
    {
        [Theory]
        [InlineData(0L, new byte[] { 0x80 })]
        [InlineData(126L, new byte[] { 0xFE })]
        [InlineData(127L, new byte[] { 0x40, 0x7F })]
        [InlineData(16382L, new byte[] { 0x7F, 0xFE })]
        [InlineData(8294400L, new byte[] { 0x10, 0x7E, 0x90, 0x00 })]
        public void Sizes_AreVariableLengthIntegers(long size, byte[] expected)
        {
            Span<byte> bytes = stackalloc byte[8];
            int length = MatroskaStreamWriter.PutSize(bytes, size);
            Assert.Equal(expected, bytes[..length].ToArray());
        }

        [Fact]
        public void Ffmpeg_ReadsTheFramesAtTheirPresentTimes()
        {
            string? ffprobe = Find("ffprobe");
            Assert.SkipWhen(ffprobe is null, "No ffprobe on the PATH.");
            string path = Path.Combine(Path.GetTempPath(), $"gordian-capture-test-{Guid.NewGuid():N}.mkv");
            try
            {
                using (var file = File.Create(path))
                {
                    var writer = new MatroskaStreamWriter(file);
                    writer.WriteHeader(8, 4, "BGRA", 48000);
                    var pixels = new byte[8 * 4 * 4];
                    long[] times = { 0, 33333, 66667, 133333 }; // the fourth frame late
                    var silence = new byte[1600 * 4];
                    foreach (long t in times)
                    {
                        writer.WriteBlock(MatroskaStreamWriter.AudioTrack, t, silence);
                        Array.Fill(pixels, (byte)(t % 251));
                        writer.WriteBlock(MatroskaStreamWriter.VideoTrack, t, pixels);
                    }
                    writer.Flush();
                }
                var info = new ProcessStartInfo(ffprobe!) { RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string arg in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "frame=pts_time", "-of", "csv=p=0", path })
                    info.ArgumentList.Add(arg);
                using var probe = Process.Start(info)!;
                string output = probe.StandardOutput.ReadToEnd();
                string errors = probe.StandardError.ReadToEnd();
                probe.WaitForExit();
                Assert.True(probe.ExitCode == 0, errors);
                Assert.Equal(new[] { "0.000000", "0.033333", "0.066667", "0.133333" },
                    output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static string? Find(string tool)
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
            {
                foreach (string name in new[] { tool, tool + ".exe" })
                {
                    string candidate = Path.Combine(dir, name);
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }
    }
}

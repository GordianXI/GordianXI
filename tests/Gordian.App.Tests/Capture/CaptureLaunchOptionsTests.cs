// tests/Gordian.App.Tests/Capture/CaptureLaunchOptionsTests.cs
using System.IO;
using Gordian.App.Capture;
using Gordian.Engine.Capture;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>The capture mode's launch arguments (<c>--capture</c> and its options).</summary>
    public class CaptureLaunchOptionsTests
    {
        [Fact]
        public void WithoutCapture_TheModeIsOff()
        {
            var options = CaptureLaunchOptions.Parse(["--profile", "Claude", "--capture-mode", "manual"]);
            Assert.False(options.Enabled);
        }

        [Fact]
        public void ReadsEveryOption()
        {
            var options = CaptureLaunchOptions.Parse([
                "--profile", "Claude", "--capture", "--capture-out", "runs", "--capture-ffmpeg", "/opt/ffmpeg",
                "--capture-mode", "hold:20", "--capture-hold", "10", "--capture-choices", "2,1", "--capture-stamp", "off",
                "--capture-pre", "3", "--capture-post", "1.5", "--capture-grace", "12", "--capture-arm", "off", "--capture-lossless"]);
            Assert.True(options.Enabled);
            Assert.Empty(options.Errors);
            Assert.Equal("/opt/ffmpeg", options.FfmpegPath);
            Assert.Equal(Path.GetFullPath("runs"), options.ResolveOutputDirectory("/data"));

            var settings = new CaptureSettings();
            options.ApplyTo(settings);
            Assert.Equal((CaptureAdvanceMode.Hold, 20, 10), (settings.Mode, settings.ModeHoldFrames, settings.HoldFrames));
            Assert.Equal("2,1", settings.ChoicesText);
            Assert.Equal((false, false, true), (settings.Stamp, settings.Armed, settings.Lossless));
            Assert.Equal((3.0, 1.5, 12.0), (settings.PreSeconds, settings.PostSeconds, settings.GraceSeconds));
        }

        [Fact]
        public void Defaults_ArmedGatedIntoTheDataFolder()
        {
            var options = CaptureLaunchOptions.Parse(["--capture"]);
            var settings = new CaptureSettings();
            options.ApplyTo(settings);
            Assert.Equal("ffmpeg", options.FfmpegPath);
            Assert.Equal(Path.GetFullPath(Path.Combine("/data", "captures")), options.ResolveOutputDirectory("/data"));
            Assert.Equal((CaptureAdvanceMode.Gated, 15, true, true, false), (settings.Mode, settings.HoldFrames, settings.Armed, settings.Stamp, settings.Lossless));
        }

        [Fact]
        public void ValuesTheCommandRefuses_AreReported_AndLeaveTheDefaults()
        {
            var options = CaptureLaunchOptions.Parse(["--capture", "--capture-mode", "fast", "--capture-pre", "11", "--capture-arm", "maybe", "--capture-post"]);
            Assert.Equal(4, options.Errors.Count);
            var settings = new CaptureSettings();
            options.ApplyTo(settings);
            Assert.Equal((CaptureAdvanceMode.Gated, CaptureSettings.DefaultPreSeconds, true), (settings.Mode, settings.PreSeconds, settings.Armed));
        }
    }
}

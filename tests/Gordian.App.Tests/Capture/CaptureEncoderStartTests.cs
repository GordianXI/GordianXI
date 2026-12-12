// tests/Gordian.App.Tests/Capture/CaptureEncoderStartTests.cs
using System;
using System.Diagnostics;
using System.Threading;
using Gordian.App.Capture;
using Xunit;

namespace Gordian.App.Tests.Capture
{
    /// <summary>Starting the encoder: a setup step that throws once the process runs leaves no process behind.</summary>
    public class CaptureEncoderStartTests
    {
        [Fact]
        public void SetupThrowing_KillsTheStartedProcess()
        {
            // A long-running stand-in for ffmpeg; Windows has no sleep on the PATH.
            Assert.SkipWhen(OperatingSystem.IsWindows(), "uses the Unix sleep command as a stand-in process");
            var info = new ProcessStartInfo("sleep") { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("30");
            int pid = 0;

            var thrown = Assert.Throws<InvalidOperationException>(() => CaptureRecorder.StartAttached(info, started =>
            {
                pid = started.Id;
                throw new InvalidOperationException("setup failed");
            }));

            Assert.Equal("setup failed", thrown.Message);
            Assert.NotEqual(0, pid);
            Assert.True(SpinWait.SpinUntil(() => !IsRunning(pid), TimeSpan.FromSeconds(5)), "the stand-in process is still running");
        }

        [Fact]
        public void SetupSucceeding_ReturnsTheRunningProcess()
        {
            Assert.SkipWhen(OperatingSystem.IsWindows(), "uses the Unix sleep command as a stand-in process");
            var info = new ProcessStartInfo("sleep") { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("30");
            using var process = CaptureRecorder.StartAttached(info, _ => { });
            try
            {
                Assert.False(process.HasExited);
            }
            finally
            {
                process.Kill();
            }
        }

        private static bool IsRunning(int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}

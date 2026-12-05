// tests/Gordian.App.Tests/Services/WindowingBackendChoiceTests.cs
using System.Collections.Generic;
using System.IO;
using Gordian.App.Services;
using Xunit;

namespace Gordian.App.Tests.Services
{
    /// <summary>The Linux windowing backend choice (#693): precedence, compositor detection and the relaunch command line.</summary>
    public sealed class WindowingBackendChoiceTests
    {
        [Theory]
        // saved, GORDIAN_WAYLAND, GORDIAN_X11 -> requested, source
        [InlineData(WindowingBackend.Auto, false, false, WindowingBackend.X11, WindowingRequestSource.Default)]
        [InlineData(WindowingBackend.X11, false, false, WindowingBackend.X11, WindowingRequestSource.Settings)]
        [InlineData(WindowingBackend.Wayland, false, false, WindowingBackend.Wayland, WindowingRequestSource.Settings)]
        [InlineData(WindowingBackend.Auto, true, false, WindowingBackend.Wayland, WindowingRequestSource.Environment)]
        [InlineData(WindowingBackend.X11, true, false, WindowingBackend.Wayland, WindowingRequestSource.Environment)]
        [InlineData(WindowingBackend.Wayland, false, true, WindowingBackend.X11, WindowingRequestSource.Environment)]
        [InlineData(WindowingBackend.Wayland, true, true, WindowingBackend.X11, WindowingRequestSource.Environment)] // X11 is the recovery switch
        public void EnvironmentBeatsTheFile_WhichBeatsTheDefault(WindowingBackend saved, bool wayland, bool x11,
            WindowingBackend requested, WindowingRequestSource source)
        {
            WindowingRequest request = WindowingBackendChoice.Resolve(saved, wayland, x11);

            Assert.Equal(saved, request.Saved);
            Assert.Equal(requested, request.Requested);
            Assert.Equal(source, request.Source);
            Assert.Equal(source == WindowingRequestSource.Environment, request.EnvironmentVariable is not null);
        }

        [Fact]
        public void AutoMeansX11ForNow()
        {
            Assert.Equal(WindowingBackend.X11, WindowingBackendChoice.Effective(WindowingBackend.Auto));
            Assert.Equal(WindowingBackend.X11, WindowingBackendChoice.Effective(WindowingBackend.X11));
            Assert.Equal(WindowingBackend.Wayland, WindowingBackendChoice.Effective(WindowingBackend.Wayland));
        }

        [Theory]
        [InlineData("wayland-1", "/run/user/1000", "/run/user/1000/wayland-1", true)]
        [InlineData(null, "/run/user/1000", "/run/user/1000/wayland-0", true)]    // libwayland's default name
        [InlineData("", "/run/user/1000", "/run/user/1000/wayland-0", true)]
        [InlineData("/tmp/my-wayland", null, "/tmp/my-wayland", true)]             // an absolute socket path
        [InlineData(null, "/run/user/1000", "/nothing/here", false)]               // plain X11 session
        [InlineData("wayland-0", null, "wayland-0", false)]                        // no runtime folder
        public void CompositorIsFoundByItsSocket(string? display, string? runtime, string existing, bool expected)
        {
            var variables = new Dictionary<string, string?> { ["WAYLAND_DISPLAY"] = display, ["XDG_RUNTIME_DIR"] = runtime };
            string Normalize(string p) => p.Replace('\\', '/');

            bool available = WindowingBackendChoice.IsWaylandCompositorAvailable(
                name => variables.GetValueOrDefault(name), path => Normalize(path) == existing);

            Assert.Equal(expected, available);
        }

        [Fact]
        public void Relaunch_RunsTheSameExecutableWithTheSameArguments()
        {
            string exe = Path.Combine("opt", "GordianXI", "GordianXI");

            var line = WindowingBackendChoice.RelaunchCommandLine(exe, new[] { exe, "--profile", "Horizon/Gordian" }, "ignored.dll");

            Assert.NotNull(line);
            Assert.Equal(exe, line!.Value.FileName);
            Assert.Equal(new[] { "--profile", "Horizon/Gordian" }, line.Value.Arguments);
        }

        [Fact]
        public void Relaunch_UnderTheDotnetHost_PassesTheEntryAssembly()
        {
            string dotnet = Path.Combine("usr", "bin", "dotnet");
            string dll = Path.Combine("bin", "GordianXI.dll");

            var line = WindowingBackendChoice.RelaunchCommandLine(dotnet, new[] { dll, "--profiles-dir", "p" }, dll);

            Assert.Equal(dotnet, line!.Value.FileName);
            Assert.Equal(new[] { dll, "--profiles-dir", "p" }, line.Value.Arguments);
        }

        [Fact]
        public void Relaunch_WithoutAnExecutable_IsNull()
        {
            Assert.Null(WindowingBackendChoice.RelaunchCommandLine(null, new[] { "x" }, "a.dll"));
            Assert.Null(WindowingBackendChoice.RelaunchCommandLine("dotnet.exe", new[] { "x" }, null));
        }
    }
}

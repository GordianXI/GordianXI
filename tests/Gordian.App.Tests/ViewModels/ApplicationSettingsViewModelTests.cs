// tests/Gordian.App.Tests/ViewModels/ApplicationSettingsViewModelTests.cs
using System;
using System.IO;
using Gordian.App.Services;
using Gordian.App.ViewModels;
using Gordian.Core.Diagnostics;
using Xunit;

namespace Gordian.App.Tests.ViewModels
{
    /// <summary>The Application tab (#693): the running backend, the notices and Relaunch, on every combination that matters.</summary>
    public sealed class ApplicationSettingsViewModelTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "GordianXI.AppTab." + Guid.NewGuid().ToString("N"));
        private int _relaunches;

        public ApplicationSettingsViewModelTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        private string SettingsPath => Path.Combine(_folder, AppSettings.FileName);

        private ApplicationSettingsViewModel Tab(WindowingBackend saved, WindowingBackend? running, bool compositor = true,
            bool waylandVariable = false, bool x11Variable = false, bool isLinux = true) =>
            new(SettingsPath, isLinux, isLinux ? WindowingBackendChoice.Resolve(saved, waylandVariable, x11Variable) : null, running,
                compositor, () => _relaunches++, Path.Combine(_folder, "root"), Path.Combine(_folder, "root", "settings"), portable: true);

        [Fact]
        public void OnWindows_TheWindowingSectionIsHidden()
        {
            var tab = Tab(WindowingBackend.Auto, running: null, isLinux: false);

            Assert.False(tab.IsLinux);
            Assert.False(tab.RestartNeeded);
            Assert.False(tab.ShowNoCompositorLine);
            Assert.Contains("Portable", tab.DataFolderKind, StringComparison.Ordinal);
        }

        [Fact]
        public void ShowsTheBackendRunning()
        {
            Assert.Equal("Running: Wayland", Tab(WindowingBackend.Wayland, WindowingBackend.Wayland).RunningText);
            Assert.Equal("Running: X11", Tab(WindowingBackend.Auto, WindowingBackend.X11).RunningText);
            Assert.False(Tab(WindowingBackend.Auto, WindowingBackend.X11).RestartNeeded);
        }

        [Fact]
        public void ChangingTheChoice_SavesIt_AndOffersRelaunch()
        {
            AppSettings.SaveLogging(SettingsPath, new LoggingSettings { DefaultLevel = LogLevel.Warn });
            var tab = Tab(WindowingBackend.Auto, WindowingBackend.X11);
            var changed = new System.Collections.Generic.List<string?>();
            tab.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            tab.SelectedBackendIndex = (int)WindowingBackend.Wayland;

            AppSettings file = AppSettings.Load(SettingsPath).Settings;
            Assert.Equal(WindowingBackend.Wayland, file.WindowingBackend);
            Assert.Equal(LogLevel.Warn, file.Logging.DefaultLevel); // the Logs tab's section is kept
            Assert.True(tab.RestartNeeded);
            Assert.Contains("logged out", tab.RestartText, StringComparison.Ordinal);
            Assert.Contains(nameof(tab.RestartNeeded), changed);

            tab.RelaunchCommand.Execute(null);
            Assert.Equal(1, _relaunches);

            tab.SelectedBackendIndex = (int)WindowingBackend.Auto; // back to what is running
            Assert.False(tab.RestartNeeded);
        }

        [Fact]
        public void WaylandWithoutACompositor_FallsBackToX11_WithANoticeAndNoRelaunch()
        {
            var tab = Tab(WindowingBackend.Wayland, WindowingBackend.X11, compositor: false);

            Assert.True(tab.WaylandFellBack);
            Assert.Equal("Wayland requested, no compositor found, running X11.", tab.FallbackText);
            Assert.True(tab.ShowNoCompositorLine);
            Assert.False(tab.IsBackendChoiceEnabled); // greyed out on an X11-only desktop
            Assert.False(tab.RestartNeeded);          // a relaunch would start on X11 again
        }

        [Fact]
        public void AnEnvironmentVariable_Overrides_AndHidesRelaunch()
        {
            var tab = Tab(WindowingBackend.X11, WindowingBackend.Wayland, waylandVariable: true);

            Assert.True(tab.HasEnvironmentOverride);
            Assert.Contains("GORDIAN_WAYLAND=1", tab.EnvironmentOverrideText, StringComparison.Ordinal);
            Assert.False(tab.RestartNeeded);

            var recovery = Tab(WindowingBackend.Wayland, WindowingBackend.X11, x11Variable: true);
            Assert.Contains("GORDIAN_X11=1", recovery.EnvironmentOverrideText, StringComparison.Ordinal);
            Assert.False(recovery.WaylandFellBack); // X11 was asked for, so it is not a fallback
        }

        [Fact]
        public void TheRunningBackend_CanArriveAfterTheTabIsBuilt()
        {
            var tab = Tab(WindowingBackend.Wayland, running: null);
            Assert.Equal(string.Empty, tab.RunningText);
            Assert.False(tab.RestartNeeded);

            tab.SetRunning(WindowingBackend.X11);

            Assert.Equal("Running: X11", tab.RunningText);
            Assert.True(tab.WaylandFellBack);
        }

        [Fact]
        public void TheSavedChoiceIsShown()
        {
            Assert.Equal((int)WindowingBackend.Wayland, Tab(WindowingBackend.Wayland, WindowingBackend.Wayland).SelectedBackendIndex);
            Assert.Equal(3, ApplicationSettingsViewModel.BackendOptions.Count);
        }
    }
}

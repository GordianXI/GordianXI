// src/Gordian.App/ViewModels/ApplicationSettingsViewModel.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows.Input;
using Gordian.App.Common;
using Gordian.App.Services;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;

namespace Gordian.App.ViewModels
{
    /// <summary>
    /// The Application tab (#693): where the client keeps its data and settings (#567), and on Linux the windowing
    /// backend (X11 or Wayland) with the backend actually running, the no-compositor notice and Relaunch.
    /// </summary>
    public sealed class ApplicationSettingsViewModel : ViewModelBase
    {
        /// <summary>The backend choices, in <see cref="WindowingBackend"/> order.</summary>
        public static readonly IReadOnlyList<string> BackendOptions = new[]
        {
            "Auto (X11 for now)",
            "X11 (Xwayland on a Wayland desktop)",
            "Wayland (native)",
        };

        private readonly string _settingsPath;
        private readonly WindowingRequest? _request;
        private WindowingBackend? _running;
        private readonly Action _relaunch;
        private int _selectedBackendIndex;
        private WindowingBackend _saved;
        private string _statusText = string.Empty;

        /// <summary>The running client's tab.</summary>
        public ApplicationSettingsViewModel()
            : this(AppSettings.DefaultPath, OperatingSystem.IsLinux(), Program.Windowing, Program.RunningWindowingBackend,
                Program.WaylandCompositorAvailable, Program.RequestRelaunch,
                GordianStorage.RootDataDirectory, GordianStorage.UserSettingsDirectory, GordianStorage.IsPortable(StorageEnvironment.Current))
        {
            // The tab is built with the main window, before its backend is known: take it when Program records it.
            if (_running is null && IsLinux) Program.WindowingBackendKnown += SetRunning;
        }

        /// <summary>Records the backend the main window got (once it is known) and refreshes the notices.</summary>
        public void SetRunning(WindowingBackend running)
        {
            _running = running;
            foreach (string name in new[] { nameof(RunningText), nameof(WaylandFellBack), nameof(FallbackText), nameof(RestartNeeded), nameof(RestartText) })
                OnPropertyChanged(name);
        }

        /// <summary>A tab over the given state; <paramref name="relaunch"/> runs when Relaunch is pressed.</summary>
        public ApplicationSettingsViewModel(string settingsPath, bool isLinux, WindowingRequest? request, WindowingBackend? running,
            bool compositorAvailable, Action relaunch, string dataFolder, string settingsFolder, bool portable)
        {
            _settingsPath = settingsPath ?? throw new ArgumentNullException(nameof(settingsPath));
            _relaunch = relaunch ?? throw new ArgumentNullException(nameof(relaunch));
            IsLinux = isLinux;
            _request = request;
            _running = running;
            CompositorAvailable = compositorAvailable;
            DataFolder = dataFolder;
            SettingsFolder = settingsFolder;
            DataFolderKind = portable
                ? "Portable: everything is kept next to the executable, so this copy shares nothing with another one."
                : "Per-user: the executable is in a protected folder, so its data is kept in your user data folder.";
            _saved = request?.Saved ?? AppSettings.Load(settingsPath).Settings.WindowingBackend;
            _selectedBackendIndex = (int)_saved;
            RelaunchCommand = new RelayCommand(() => _relaunch());
        }

        /// <summary>Whether the windowing section is shown (Linux only).</summary>
        public bool IsLinux { get; }

        /// <summary>Whether a Wayland compositor was found; without one the choice is greyed out.</summary>
        public bool CompositorAvailable { get; }

        /// <summary>The choice can be changed: on a desktop with a Wayland compositor.</summary>
        public bool IsBackendChoiceEnabled => CompositorAvailable;

        /// <summary>The line shown under a greyed-out choice.</summary>
        public bool ShowNoCompositorLine => IsLinux && !CompositorAvailable;

        /// <inheritdoc cref="BackendOptions"/>
        public IReadOnlyList<string> Backends => BackendOptions;

        /// <summary>The saved choice; picking one saves it at once (it applies at the next launch).</summary>
        public int SelectedBackendIndex
        {
            get => _selectedBackendIndex;
            set
            {
                int clamped = Math.Clamp(value, 0, BackendOptions.Count - 1);
                if (!SetProperty(ref _selectedBackendIndex, clamped)) return;
                Save((WindowingBackend)clamped);
            }
        }

        /// <summary>"Running: Wayland", "Running: X11", or empty before the main window has opened.</summary>
        public string RunningText => _running is { } running ? $"Running: {running}" : string.Empty;

        /// <summary>Wayland was asked for and no compositor answered: the client fell back to X11.</summary>
        public bool WaylandFellBack => _request is { Requested: WindowingBackend.Wayland } && _running is WindowingBackend.X11;

        /// <summary>The fallback notice.</summary>
        public string FallbackText => WaylandFellBack ? "Wayland requested, no compositor found, running X11." : string.Empty;

        /// <summary>An environment variable decides the backend, whatever is saved here.</summary>
        public string EnvironmentOverrideText => _request is { Source: WindowingRequestSource.Environment } request
            ? $"{request.EnvironmentVariable}=1 is set: it decides the backend ({request.Requested}) whatever is saved here. Unset it to use this choice."
            : string.Empty;

        /// <summary>Whether <see cref="EnvironmentOverrideText"/> is shown.</summary>
        public bool HasEnvironmentOverride => EnvironmentOverrideText.Length > 0;

        /// <summary>
        /// The saved choice differs from the backend running, and a relaunch would change it: no environment variable
        /// overrides the choice, and Wayland is not asked for without a compositor (that would start on X11 again).
        /// </summary>
        public bool RestartNeeded
        {
            get
            {
                if (!IsLinux || _running is not { } running || HasEnvironmentOverride) return false;
                WindowingBackend wanted = WindowingBackendChoice.Effective(_saved);
                if (wanted == WindowingBackend.Wayland && !CompositorAvailable) return false;
                return wanted != running;
            }
        }

        /// <summary>The restart notice.</summary>
        public string RestartText => RestartNeeded
            ? $"The saved choice ({WindowingBackendChoice.Effective(_saved)}) applies at the next launch. Relaunch closes GordianXI and starts it again: every logged-in character is logged out, since all characters share one process. Windows reopen where they were."
            : string.Empty;

        /// <summary>The data root (<see cref="GordianStorage.RootDataDirectory"/>).</summary>
        public string DataFolder { get; }

        /// <summary>The settings folder (<see cref="GordianStorage.UserSettingsDirectory"/>).</summary>
        public string SettingsFolder { get; }

        /// <summary>Whether the data root is portable or per-user, in words.</summary>
        public string DataFolderKind { get; }

        /// <summary>The result of the last save.</summary>
        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        public ICommand RelaunchCommand { get; }

        private void Save(WindowingBackend backend)
        {
            try
            {
                AppSettings.SaveWindowingBackend(_settingsPath, backend);
                _saved = backend;
                StatusText = $"Saved to {_settingsPath}.";
                GordianLog.Info(LogCategories.App, $"Windowing backend set to {backend} in {_settingsPath}; it applies at the next launch.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                StatusText = $"Could not save: {ex.Message}";
                GordianLog.Error(LogCategories.App, $"Could not save the windowing backend to {_settingsPath}", ex);
            }
            OnPropertyChanged(nameof(RestartNeeded));
            OnPropertyChanged(nameof(RestartText));
        }
    }
}

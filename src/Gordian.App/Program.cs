using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Logging;
using Gordian.App.Services;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;

namespace Gordian.App
{

    internal class Program
    {
        /// <summary>Whether logging started with Debug as its default level (Debug build or <c>GORDIAN_DEBUG=1</c>).</summary>
        internal static bool LogDebugByDefault { get; private set; }

        /// <summary>Whether <c>GORDIAN_LOG_NETWORK_DISK=1</c> forced the network file on.</summary>
        internal static bool LogNetworkFileOverride { get; private set; }

        /// <summary>The Linux windowing backend this process asked Avalonia for (#693); null before <see cref="Main"/> (the designer).</summary>
        internal static WindowingRequest? Windowing { get; private set; }

        /// <summary>The backend the main window actually got on Linux (Wayland or X11); null elsewhere or before it opens.</summary>
        internal static WindowingBackend? RunningWindowingBackend { get; private set; }

        /// <summary>Raised on the UI thread once <see cref="RunningWindowingBackend"/> is known (Linux only).</summary>
        internal static event Action<WindowingBackend>? WindowingBackendKnown;

        /// <summary>Whether a Wayland compositor's socket was found at startup (Linux only).</summary>
        internal static bool WaylandCompositorAvailable { get; private set; }

        /// <summary>
        /// This build's version: the release's (<c>package-release.yml</c> passes it to the publish) or <c>0.0.0-dev</c>, then
        /// <c>+</c> and the commit it was built from.
        /// </summary>
        internal static string Version { get; } =
            typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

        private static bool _relaunchRequested;

        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            // ⚡ Optimize GC for sustained low latency (suppresses blocking Gen 2 collections during rendering & packet streaming)
            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

            // One data root holds everything, settings included (#567). Earlier builds' files are brought in first, since
            // the logging settings are among them; what the migrations did is logged once logging runs.
            IReadOnlyList<StorageMigrationNote> storageNotes = RunStorageMigrations();
            AppSettingsLoad appSettings = LoadAppSettings();
            InitializeLogging(appSettings.Settings.Logging);
            GordianLog.Info(LogCategories.App, $"GordianXI {Version} starting. GC: ServerGC={GCSettings.IsServerGC}, LatencyMode={GCSettings.LatencyMode}. Logs: {GordianLog.LogsDirectory}");
            LogStorage(storageNotes, appSettings.Notes);
            LobbySettingsStore.Initialize(appSettings.Settings.Lobby);

            if (OperatingSystem.IsLinux())
            {
                Windowing = WindowingBackendChoice.Resolve(appSettings.Settings.WindowingBackend,
                    IsSet(WindowingBackendChoice.WaylandVariable), IsSet(WindowingBackendChoice.X11Variable));
                WaylandCompositorAvailable = WindowingBackendChoice.IsWaylandCompositorAvailable();
                GordianLog.Info(LogCategories.App,
                    $"Windowing: requested {Windowing.Requested} ({DescribeSource(Windowing)}); saved choice {Windowing.Saved}; Wayland compositor {(WaylandCompositorAvailable ? "found" : "not found")}.");
            }

            DevLaunchOptions.Current = DevLaunchOptions.Parse(args);
            // Cutscene capture mode (docs/events/capture-mode.md): a hidden test mode, on only with --capture.
            Gordian.App.Capture.CaptureDriver.Start(Gordian.App.Capture.CaptureLaunchOptions.Parse(args));
            if (DevLaunchOptions.Current.ProfilesDirectory is { } profilesDirectory)
            {
                GordianStorage.ProfilesDirectory = profilesDirectory;
            }

            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            finally
            {
                // The last viewport window disposes the graphics device on a background thread: the process must not end
                // while it is being torn down (#697: MoltenVK aborted the process on a half-destroyed device).
                if (!Gordian.App.Graphics.SharedGraphicsDevice.WaitForRelease(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15)))
                    GordianLog.Warn(LogCategories.Graphics, "The graphics device was still open at exit.");
                // A capture run still recording finishes its files.
                Gordian.App.Capture.CaptureDriver.Stop();
                if (_relaunchRequested) StartNewCopy();
                GordianLog.Info(LogCategories.App, "GordianXI exiting.");
                GordianLog.Shutdown();
            }
        }

        /// <summary>Runs <see cref="LegacyStorageMigration"/>; a failure never blocks startup.</summary>
        private static IReadOnlyList<StorageMigrationNote> RunStorageMigrations()
        {
            try
            {
                return LegacyStorageMigration.Run();
            }
            catch (Exception ex)
            {
                return new[] { new StorageMigrationNote(LogLevel.Warn, $"The storage migration failed: {ex}") };
            }
        }

        /// <summary>Loads <c>app_settings.json</c>, migrating <c>logging.json</c> into it (#693); a failure means all defaults.</summary>
        private static AppSettingsLoad LoadAppSettings()
        {
            try
            {
                return AppSettings.LoadWithMigration(AppSettings.DefaultPath);
            }
            catch (Exception ex)
            {
                return new AppSettingsLoad(new AppSettings(),
                    new[] { new StorageMigrationNote(LogLevel.Warn, $"Could not load the app settings: {ex.Message}. Using the defaults.") },
                    new HashSet<string>());
            }
        }

        /// <summary>Logs where the data and settings are, and what the migrations did, under STORAGE.</summary>
        private static void LogStorage(IReadOnlyList<StorageMigrationNote> storageNotes, IReadOnlyList<StorageMigrationNote> settingsNotes)
        {
            StorageEnvironment environment = StorageEnvironment.Current;
            GordianLog.Info(LogCategories.Storage,
                $"Data folder: {GordianStorage.RootDataDirectory} ({(GordianStorage.IsPortable(environment) ? "portable, next to the executable" : "per-user, the executable is in a protected folder")}); settings: {GordianStorage.UserSettingsDirectory}.");
            foreach (StorageMigrationNote note in storageNotes) Write(note);
            foreach (StorageMigrationNote note in settingsNotes) Write(note);

            static void Write(StorageMigrationNote note)
            {
                if (note.Level >= LogLevel.Warn) GordianLog.Warn(LogCategories.Storage, note.Message);
                else GordianLog.Info(LogCategories.Storage, note.Message);
            }
        }

        private static string DescribeSource(WindowingRequest request) => request.Source switch
        {
            WindowingRequestSource.Environment => $"{request.EnvironmentVariable}=1",
            WindowingRequestSource.Settings => "app_settings.json",
            _ => "default",
        };

        /// <summary>
        /// Closes this copy and, once it has shut down cleanly (characters logged out, settings and window placements
        /// saved), starts a new one with the same executable and arguments: the Application tab's Relaunch (#693).
        /// </summary>
        internal static void RequestRelaunch()
        {
            _relaunchRequested = true;
            GordianLog.Info(LogCategories.App, "Relaunch requested: closing this copy, then starting a new one.");
            if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.Shutdown();
        }

        private static void StartNewCopy()
        {
            var commandLine = WindowingBackendChoice.RelaunchCommandLine(Environment.ProcessPath,
                Environment.GetCommandLineArgs(), System.Reflection.Assembly.GetEntryAssembly()?.Location);
            if (commandLine is not { } line)
            {
                GordianLog.Warn(LogCategories.App, "Relaunch: the executable's path is unknown; start GordianXI again by hand.");
                return;
            }
            try
            {
                var start = new ProcessStartInfo(line.FileName) { UseShellExecute = false, WorkingDirectory = Environment.CurrentDirectory };
                foreach (string argument in line.Arguments) start.ArgumentList.Add(argument);
                Process.Start(start);
                GordianLog.Info(LogCategories.App, $"Relaunch: started '{line.FileName}' with {line.Arguments.Count} argument(s).");
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.App, "Relaunch: could not start the new copy.", ex);
            }
        }

        /// <summary>
        /// Starts <see cref="GordianLog"/> in the user data logs folder (system, network and status files; see
        /// docs/app/logging.md) with the <c>logging</c> section of app_settings.json, and makes sure a crash reaches the
        /// log before the process ends.
        /// </summary>
        private static void InitializeLogging(LoggingSettings settings)
        {
            try
            {
#if DEBUG
                const bool debugBuild = true;
#else
                const bool debugBuild = false;
#endif
                LogDebugByDefault = debugBuild || IsSet("GORDIAN_DEBUG");
                LogNetworkFileOverride = IsSet("GORDIAN_LOG_NETWORK_DISK");
                GordianLog.Initialize(new LogOptions
                {
                    LogsDirectory = GordianStorage.LogsDirectory,
                    Settings = settings,
                    DebugByDefault = LogDebugByDefault,
                    NetworkFileOverride = LogNetworkFileOverride,
                    MirrorToConsole = IsSet("GORDIAN_LOG_CONSOLE"),
                });

                AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                {
                    GordianLog.Error(LogCategories.App, "Unhandled exception; the client is closing.", e.ExceptionObject as Exception);
                    GordianLog.Flush(TimeSpan.FromSeconds(2));
                };
                TaskScheduler.UnobservedTaskException += (_, e) =>
                    GordianLog.Error(LogCategories.App, "Unobserved task exception.", e.Exception);
                // Backstop for exits that skip Main's finally (a native library ending the process): flush what is queued.
                AppDomain.CurrentDomain.ProcessExit += (_, _) => GordianLog.Shutdown();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to start logging: {ex}");
            }
        }

        /// <summary>
        /// On Linux, records and logs the backend <paramref name="mainWindow"/> got: Avalonia falls back to X11 without a
        /// word when Wayland was asked for and no compositor answers (#693).
        /// </summary>
        internal static void LogWindowingBackend(Avalonia.Controls.TopLevel mainWindow)
        {
            if (!OperatingSystem.IsLinux()) return;
            WindowingBackend running = Graphics.AvaloniaWaylandHandles.IsWayland(mainWindow) ? WindowingBackend.Wayland : WindowingBackend.X11;
            RunningWindowingBackend = running;
            WindowingBackendKnown?.Invoke(running);
            if (Windowing is { Requested: WindowingBackend.Wayland } && RunningWindowingBackend != WindowingBackend.Wayland)
                GordianLog.Warn(LogCategories.App,
                    $"Windowing: Wayland requested, no compositor answered; running {mainWindow.PlatformImpl?.GetType().Namespace ?? "X11"} instead.");
            else
                GordianLog.Info(LogCategories.App, $"Windowing: running {running}.");
        }

        private static bool IsSet(string variable) =>
            Environment.GetEnvironmentVariable(variable) is { } value
            && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

        /// <summary>Opens Avalonia DevTools in Debug builds (#676): Ctrl+Alt+Shift+D, a chord no game key or shortcut uses.</summary>
        internal static readonly Avalonia.Input.KeyGesture DevToolsGesture =
            new(Avalonia.Input.Key.D, Avalonia.Input.KeyModifiers.Control | Avalonia.Input.KeyModifiers.Alt | Avalonia.Input.KeyModifiers.Shift);

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp()
        {
            Logger.Sink = new AvaloniaLogSink(LogEventLevel.Warning);
            AppBuilder builder = AppBuilder.Configure<App>()
                .UsePlatformDetect();
            // Avalonia's native Wayland backend is new, so it is opt-in (#687, #693): the Application tab's choice, or
            // GORDIAN_WAYLAND=1, uses it when a compositor is reachable and keeps X11 otherwise (GORDIAN_X11=1 forces X11). The 3D viewport then presents to a wl_subsurface
            // (VeldridViewportControl.Wayland.cs). Reconnects are off: after a compositor restart Avalonia would make new
            // surfaces on a new connection, while the viewport's swapchains stay on the old one, so a lost compositor
            // ends the client, as a lost X server does. The UI thread runs a GLib main loop: Avalonia's default managed
            // dispatcher spins through the last millisecond before every dispatcher timer, which cost about 6 % of a
            // core with only the launcher open (0.5 % with GLib, as on X11; measured 2026-11-28).
            WindowingRequest? windowing = Windowing
                ?? (OperatingSystem.IsLinux() ? WindowingBackendChoice.Resolve(WindowingBackend.Auto, IsSet(WindowingBackendChoice.WaylandVariable), IsSet(WindowingBackendChoice.X11Variable)) : null);
            if (OperatingSystem.IsLinux() && windowing is { Requested: WindowingBackend.Wayland })
                builder = builder
                    .With(new WaylandPlatformOptions { EnableReconnects = false, UseGLibMainLoop = true })
                    .UseWaylandWithFallback();
            return builder
    #if DEBUG
                // Debug builds only (#676): plain F12 is a gameplay key (#669), and Ctrl+F12 / Ctrl+Shift+F12 are viewport
                // shortcuts, so DevTools opens on a chord nothing else uses.
                .WithDeveloperTools(options => options.Gesture = DevToolsGesture)
    #endif
                .WithInterFont();
        }
    }
}

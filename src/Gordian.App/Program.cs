using System;
using System.Runtime;
using System.Threading.Tasks;
using Avalonia;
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

        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args)
        {
            // ⚡ Optimize GC for sustained low latency (suppresses blocking Gen 2 collections during rendering & packet streaming)
            GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;

            InitializeLogging();
            GordianLog.Info(LogCategories.App, $"GordianXI starting. GC: ServerGC={GCSettings.IsServerGC}, LatencyMode={GCSettings.LatencyMode}. Logs: {GordianLog.LogsDirectory}");

            DevLaunchOptions.Current = DevLaunchOptions.Parse(args);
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
                GordianLog.Info(LogCategories.App, "GordianXI exiting.");
                GordianLog.Shutdown();
            }
        }

        /// <summary>
        /// Starts <see cref="GordianLog"/> in the user data logs folder (system, network and status files; see
        /// docs/app/logging.md) with the user's logging.json, and makes sure a crash reaches the log before the process ends.
        /// </summary>
        private static void InitializeLogging()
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
                    Settings = LoggingSettings.Load(LoggingSettings.DefaultPath),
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
        /// With <c>GORDIAN_WAYLAND</c> set, logs which backend <paramref name="mainWindow"/> got: Avalonia falls back to
        /// X11 without a word when no Wayland compositor answers.
        /// </summary>
        internal static void LogWindowingBackend(Avalonia.Controls.TopLevel mainWindow)
        {
            if (!OperatingSystem.IsLinux() || !IsSet("GORDIAN_WAYLAND")) return;
            GordianLog.Info(LogCategories.App, Graphics.AvaloniaWaylandHandles.IsWayland(mainWindow)
                ? "GORDIAN_WAYLAND: running on Avalonia's native Wayland backend."
                : $"GORDIAN_WAYLAND: no Wayland compositor answered; running on {mainWindow.PlatformImpl?.GetType().Namespace ?? "another backend"} instead.");
        }

        private static bool IsSet(string variable) =>
            Environment.GetEnvironmentVariable(variable) is { } value
            && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp()
        {
            Logger.Sink = new AvaloniaLogSink(LogEventLevel.Warning);
            AppBuilder builder = AppBuilder.Configure<App>()
                .UsePlatformDetect();
            // Avalonia's native Wayland backend is new, so it is opt-in (#687): GORDIAN_WAYLAND=1 uses it when a
            // compositor is reachable and keeps X11 otherwise. The 3D viewport then presents to a wl_subsurface
            // (VeldridViewportControl.Wayland.cs). Reconnects are off: after a compositor restart Avalonia would make new
            // surfaces on a new connection, while the viewport's swapchains stay on the old one, so a lost compositor
            // ends the client, as a lost X server does. The UI thread runs a GLib main loop: Avalonia's default managed
            // dispatcher spins through the last millisecond before every dispatcher timer, which cost about 6 % of a
            // core with only the launcher open (0.5 % with GLib, as on X11; measured 2026-11-28).
            if (OperatingSystem.IsLinux() && IsSet("GORDIAN_WAYLAND"))
                builder = builder
                    .With(new WaylandPlatformOptions { EnableReconnects = false, UseGLibMainLoop = true })
                    .UseWaylandWithFallback();
            return builder
    #if DEBUG
                .WithDeveloperTools()
    #endif
                .WithInterFont();
        }
    }
}

// src/Gordian.App/Services/WindowingBackendChoice.cs
using System;
using System.Collections.Generic;
using System.IO;

namespace Gordian.App.Services
{
    /// <summary>Where the windowing backend the process asked for came from.</summary>
    public enum WindowingRequestSource
    {
        /// <summary>No saved choice (Auto).</summary>
        Default,
        /// <summary><c>windowingBackend</c> in <c>app_settings.json</c>.</summary>
        Settings,
        /// <summary><c>GORDIAN_X11=1</c> or <c>GORDIAN_WAYLAND=1</c>.</summary>
        Environment,
    }

    /// <summary>
    /// The Linux windowing backend this process asks for (#693): <see cref="Requested"/> is X11 or Wayland, never Auto.
    /// </summary>
    /// <param name="Saved">The choice in <c>app_settings.json</c>.</param>
    /// <param name="Requested">The backend asked for after the environment overrides.</param>
    /// <param name="Source">Where <paramref name="Requested"/> came from.</param>
    /// <param name="EnvironmentVariable">The variable that decided it, when <paramref name="Source"/> is the environment.</param>
    public sealed record WindowingRequest(WindowingBackend Saved, WindowingBackend Requested, WindowingRequestSource Source, string? EnvironmentVariable);

    /// <summary>
    /// How the shell picks its Linux windowing backend (#693): environment variable, then <c>app_settings.json</c>, then
    /// the default. Avalonia fixes the backend once per process, so a change applies at the next launch.
    /// </summary>
    public static class WindowingBackendChoice
    {
        /// <summary>Forces Avalonia's native Wayland backend (when a compositor answers), whatever the file says (#687).</summary>
        public const string WaylandVariable = "GORDIAN_WAYLAND";

        /// <summary>Forces X11 (Xwayland on a Wayland desktop), whatever the file says: the recovery switch when a saved Wayland choice shows a black screen.</summary>
        public const string X11Variable = "GORDIAN_X11";

        /// <summary>What <see cref="WindowingBackend.Auto"/> means today: X11, until Wayland has been tested widely (#687).</summary>
        public static WindowingBackend Effective(WindowingBackend saved) =>
            saved == WindowingBackend.Wayland ? WindowingBackend.Wayland : WindowingBackend.X11;

        /// <summary>
        /// The backend to ask for: <c>GORDIAN_X11=1</c> wins (it is the recovery switch), then <c>GORDIAN_WAYLAND=1</c>,
        /// then <paramref name="saved"/>.
        /// </summary>
        public static WindowingRequest Resolve(WindowingBackend saved, bool waylandVariable, bool x11Variable)
        {
            if (x11Variable) return new(saved, WindowingBackend.X11, WindowingRequestSource.Environment, X11Variable);
            if (waylandVariable) return new(saved, WindowingBackend.Wayland, WindowingRequestSource.Environment, WaylandVariable);
            return new(saved, Effective(saved), saved == WindowingBackend.Auto ? WindowingRequestSource.Default : WindowingRequestSource.Settings, null);
        }

        /// <summary>
        /// Whether a Wayland compositor's socket is there to connect to: <c>$WAYLAND_DISPLAY</c> (default
        /// <c>wayland-0</c>), absolute or under <c>$XDG_RUNTIME_DIR</c>, as libwayland looks for it. On a plain X11
        /// session there is none, and the Application tab greys out the choice.
        /// </summary>
        public static bool IsWaylandCompositorAvailable(Func<string, string?> getVariable, Func<string, bool> socketExists)
        {
            ArgumentNullException.ThrowIfNull(getVariable);
            ArgumentNullException.ThrowIfNull(socketExists);
            string display = getVariable("WAYLAND_DISPLAY") is { Length: > 0 } named ? named : "wayland-0";
            if (display.StartsWith('/')) return socketExists(display);
            string? runtime = getVariable("XDG_RUNTIME_DIR");
            return !string.IsNullOrEmpty(runtime) && socketExists(Path.Combine(runtime, display));
        }

        /// <summary><see cref="IsWaylandCompositorAvailable(Func{string, string}, Func{string, bool})"/> on the running system.</summary>
        public static bool IsWaylandCompositorAvailable() =>
            IsWaylandCompositorAvailable(Environment.GetEnvironmentVariable, File.Exists);

        /// <summary>
        /// The command line that starts this program again with the same arguments: the executable and
        /// <paramref name="commandLineArgs"/> after the first. When the process is the <c>dotnet</c> host
        /// (<c>dotnet Gordian.App.dll</c>), the entry assembly goes first. Null when the executable is unknown.
        /// </summary>
        public static (string FileName, IReadOnlyList<string> Arguments)? RelaunchCommandLine(
            string? processPath, IReadOnlyList<string> commandLineArgs, string? entryAssemblyPath)
        {
            ArgumentNullException.ThrowIfNull(commandLineArgs);
            if (string.IsNullOrWhiteSpace(processPath)) return null;
            var arguments = new List<string>();
            bool dotnetHost = Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
            if (dotnetHost)
            {
                if (string.IsNullOrWhiteSpace(entryAssemblyPath)) return null;
                arguments.Add(entryAssemblyPath);
            }
            for (int i = 1; i < commandLineArgs.Count; i++) arguments.Add(commandLineArgs[i]);
            return (processPath, arguments);
        }
    }
}

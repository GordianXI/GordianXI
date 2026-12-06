// src/Gordian.Core/Config/GordianStorage.cs
using System;
using System.IO;
using System.Text;
using Gordian.Core.Diagnostics;

namespace Gordian.Core.Config
{
    /// <summary>
    /// Provides standardized, cross-platform file system paths for user data: profiles, CharConfig, addons, scripts,
    /// screenshots, logs and the shell's settings, all under one data root (#567). The layout inside the root is the
    /// same everywhere; only the root differs: the executable's folder for a portable copy, or the platform's per-user
    /// data folder when the executable sits in a protected folder (<see cref="IsProtectedSystemDirectory(string)"/>).
    /// See <c>docs/app/desktop-shell.md</c> (Data folder).
    /// </summary>
    public static class GordianStorage
    {
        /// <summary>The folder name under a per-user data folder.</summary>
        public const string AppFolderName = "GordianXI";

        /// <summary>The settings folder inside the data root (<see cref="UserSettingsDirectory"/>).</summary>
        public const string SettingsFolderName = "settings";

        private const string ProfilesFolderName = "profiles";
        private const string AddonsFolderName = "addons";
        private const string ScriptsFolderName = "scripts";
        private const string LogsFolderName = "logs";
        private const string ScreenshotsFolderName = "screenshots";

        private static string? _customRootDirectory;
        private static string? _customProfilesDirectory;

        /// <summary>
        /// Whether <paramref name="directory"/> is inside a folder the user should not write to on the running system.
        /// </summary>
        public static bool IsProtectedSystemDirectory(string directory) =>
            IsProtectedSystemDirectory(directory, StorageEnvironment.Current);

        /// <summary>
        /// Whether an executable in <paramref name="directory"/> must keep its data elsewhere, on
        /// <paramref name="environment"/>'s platform:
        /// <list type="bullet">
        /// <item>Windows: Program Files, Program Files (x86) and the Windows folder (they need elevation to write).</item>
        /// <item>Linux and macOS: <c>/usr</c>, <c>/opt</c>, <c>/var</c> and <c>/etc</c> (root-owned).</item>
        /// <item>macOS also: anything inside an <c>.app</c> bundle, and <c>/Applications</c>, <c>~/Applications</c>,
        /// <c>/Library</c>, <c>/System</c> and <c>/private/var</c> (the per-user temp folder <c>/var/folders</c>, where macOS
        /// also runs a translocated, read-only copy of a downloaded app). An admin can often write to <c>/Applications</c>, but data written into a
        /// bundle breaks its code signature and is lost when the app is replaced (#567).</item>
        /// </list>
        /// A folder matches only as a whole path segment (<c>/optional</c> is not under <c>/opt</c>).
        /// </summary>
        public static bool IsProtectedSystemDirectory(string directory, StorageEnvironment environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            if (string.IsNullOrWhiteSpace(directory)) return false;

            if (environment.Platform == StoragePlatform.Windows)
            {
                return IsUnder(directory, environment.ProgramFiles, StringComparison.OrdinalIgnoreCase)
                    || IsUnder(directory, environment.ProgramFilesX86, StringComparison.OrdinalIgnoreCase)
                    || IsUnder(directory, environment.WindowsDirectory, StringComparison.OrdinalIgnoreCase);
            }

            foreach (string root in UnixSystemRoots)
            {
                if (IsUnder(directory, root, StringComparison.Ordinal)) return true;
            }

            if (environment.Platform == StoragePlatform.MacOS)
            {
                // APFS ignores case by default, so the macOS checks do too.
                foreach (string root in MacSystemRoots)
                {
                    if (IsUnder(directory, root, StringComparison.OrdinalIgnoreCase)) return true;
                }
                if (!string.IsNullOrWhiteSpace(environment.Home)
                    && IsUnder(directory, Path.Combine(environment.Home, "Applications"), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                foreach (string segment in directory.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (segment.Length > 4 && segment.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return true;
                }
            }

            return false;
        }

        private static readonly char[] PathSeparators = { '/', '\\' };
        private static readonly string[] UnixSystemRoots = { "/usr", "/opt", "/var", "/etc" };
        // /private/var and /private/etc are what /var and /etc resolve to: a quarantined app run from Downloads is
        // translocated to a read-only copy under /private/var/folders/.../AppTranslocation, which must not be portable.
        private static readonly string[] MacSystemRoots = { "/Applications", "/Library", "/System", "/private/var", "/private/etc" };

        /// <summary>
        /// Whether <paramref name="path"/> is <paramref name="root"/> or inside it, matching whole segments. Either
        /// separator matches the other, so a root built with <see cref="Path.Combine(string, string)"/> matches a path
        /// written with the other platform's separator (as the tests inject them).
        /// </summary>
        private static bool IsUnder(string path, string? root, StringComparison comparison)
        {
            if (string.IsNullOrWhiteSpace(root)) return false;
            string trimmed = root.TrimEnd(PathSeparators).Replace('\\', '/');
            if (trimmed.Length == 0) return false;
            string normalized = path.Replace('\\', '/');
            if (!normalized.StartsWith(trimmed, comparison)) return false;
            return normalized.Length == trimmed.Length || normalized[trimmed.Length] == '/';
        }

        /// <summary>
        /// Gets the root user data directory for GordianXI (<see cref="ResolveRootDataDirectory"/>), creating it.
        /// A test or tool may set it to another folder.
        /// </summary>
        public static string RootDataDirectory
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_customRootDirectory))
                {
                    if (!Directory.Exists(_customRootDirectory))
                    {
                        Directory.CreateDirectory(_customRootDirectory);
                    }
                    return _customRootDirectory;
                }

                string path = ResolveRootDataDirectory(StorageEnvironment.Current);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                return path;
            }
            set
            {
                _customRootDirectory = value;
            }
        }

        /// <summary>Whether the data root is the executable's own folder (a portable copy) rather than a per-user folder.</summary>
        public static bool IsPortable(StorageEnvironment environment) =>
            !IsProtectedSystemDirectory(environment.AppDirectory, environment);

        /// <summary>
        /// The data root for <paramref name="environment"/> (#567): the executable's folder itself (portable), unless it is
        /// a protected folder (<see cref="IsProtectedSystemDirectory(string, StorageEnvironment)"/>); then the per-user
        /// folder:
        /// <list type="bullet">
        /// <item>Windows: <c>%APPDATA%\GordianXI</c>.</item>
        /// <item>macOS: <c>~/Library/Application Support/GordianXI</c>, logs included.</item>
        /// <item>Linux: <c>$XDG_DATA_HOME/GordianXI</c>, or <c>~/.local/share/GordianXI</c>.</item>
        /// </list>
        /// With no such folder (no home folder at all) the executable's folder is kept. The logs folder, and so the Logs
        /// tab's Open logs folder button, follow it (#566).
        /// </summary>
        public static string ResolveRootDataDirectory(StorageEnvironment environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            if (IsPortable(environment)) return environment.AppDirectory;
            string? baseFolder = environment.Platform switch
            {
                StoragePlatform.Windows => !string.IsNullOrWhiteSpace(environment.ApplicationData) ? environment.ApplicationData : environment.Home,
                StoragePlatform.MacOS => environment.MacApplicationSupport,
                _ => environment.XdgDataFolder,
            };
            return string.IsNullOrWhiteSpace(baseFolder) ? environment.AppDirectory : Path.Combine(baseFolder, AppFolderName);
        }

        private static string? _customUserSettingsDirectory;

        /// <summary>
        /// The folder the desktop shell keeps its own settings in (<c>app_settings.json</c>, input profile, viewport,
        /// sound, window placements, known server certificates): <c>settings</c> under <see cref="RootDataDirectory"/>
        /// (#567), so a portable copy keeps its settings in its own folder and two copies run side by side without
        /// sharing them. Not created here; each file's save creates it. Earlier builds kept these files in
        /// <c>%LOCALAPPDATA%\GordianXI</c> (or the platform's equivalent); <see cref="LegacyStorageMigration"/> copies them
        /// in at startup. A test assembly sets it to a scratch folder so no test reads or writes the player's real
        /// settings (#383).
        /// </summary>
        public static string UserSettingsDirectory
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_customUserSettingsDirectory)) return _customUserSettingsDirectory;
                return Path.Combine(RootDataDirectory, SettingsFolderName);
            }
            set => _customUserSettingsDirectory = value;
        }

        /// <summary>
        /// Gets the dedicated directory storing character and account profile JSON files.
        /// Can be overridden for testing or specific configurations.
        /// </summary>
        public static string ProfilesDirectory
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_customProfilesDirectory))
                {
                    if (!Directory.Exists(_customProfilesDirectory))
                    {
                        Directory.CreateDirectory(_customProfilesDirectory);
                    }
                    return _customProfilesDirectory;
                }

                string path = Path.Combine(RootDataDirectory, ProfilesFolderName);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                return path;
            }
            set
            {
                _customProfilesDirectory = value;
            }
        }

        /// <summary>
        /// Gets the dedicated directory for Lua addon plugins and their per-addon scoped storage.
        /// </summary>
        public static string AddonsDirectory
        {
            get
            {
                string path = Path.Combine(RootDataDirectory, AddonsFolderName);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                return path;
            }
        }

        /// <summary>
        /// Gets the dedicated directory for macro and automation scripts.
        /// </summary>
        public static string ScriptsDirectory
        {
            get
            {
                string path = Path.Combine(RootDataDirectory, ScriptsFolderName);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                return path;
            }
        }

        /// <summary>
        /// Gets the dedicated directory for saved screenshots.
        /// </summary>
        public static string ScreenshotsDirectory
        {
            get
            {
                string path = Path.Combine(RootDataDirectory, ScreenshotsFolderName);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                return path;
            }
        }

        /// <summary>
        /// A server, world or character name made safe as one folder name on every platform, for the chat logs (#565) and
        /// <see cref="CharacterConfigStorage"/> (#639): characters a file system rejects become <c>_</c>, casing is kept
        /// exactly, an empty or dot-only name becomes <c>Unknown</c>, and a Windows device name (<c>Con</c>, <c>Aux</c>,
        /// <c>Nul</c>, <c>Prn</c>, <c>COM1</c>-<c>COM9</c>, <c>LPT1</c>-<c>LPT9</c>, also with an extension) gets a
        /// trailing <c>_</c>. That last rule applies on every platform, so a data folder copied between systems keeps
        /// its names; FFXI allows three-letter names such as Con.
        /// </summary>
        public static string SafeFolderName(string? name)
        {
            string trimmed = (name ?? string.Empty).Trim();
            var builder = new StringBuilder(trimmed.Length);
            foreach (char c in trimmed)
            {
                bool invalid = c < 0x20 || c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';
                builder.Append(invalid ? '_' : c);
            }
            string result = builder.ToString().TrimEnd('.', ' ');
            if (result.Length == 0 || result.Trim('.', '_').Length == 0) return "Unknown";
            return IsWindowsDeviceName(result) ? result + "_" : result;
        }

        /// <summary>
        /// Whether Windows reserves <paramref name="name"/> for a device: the part before the first dot is <c>CON</c>,
        /// <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1</c>-<c>COM9</c> or <c>LPT1</c>-<c>LPT9</c>, in any case.
        /// </summary>
        private static bool IsWindowsDeviceName(string name)
        {
            int dot = name.IndexOf('.');
            string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL") return true;
            return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && stem[3] is >= '1' and <= '9';
        }

        /// <summary>Removes <paramref name="folder"/> if it is empty: an older build's config or chat log folder once its last file has moved out (#639).</summary>
        internal static void DeleteIfEmpty(string folder)
        {
            try
            {
                if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Debug(LogCategories.Storage, $"Could not remove the empty folder '{folder}': {ex.Message}.");
            }
        }

        /// <summary>
        /// Gets the dedicated directory for packet inspection and runtime log files.
        /// </summary>
        public static string LogsDirectory
        {
            get
            {
                string path = Path.Combine(RootDataDirectory, LogsFolderName);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                return path;
            }
        }
    }
}

// src/Gordian.Core/Config/LegacyStorageMigration.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Core.Diagnostics;

namespace Gordian.Core.Config
{
    /// <summary>One line a startup migration has to say, logged under <see cref="LogCategories.Storage"/> once logging runs.</summary>
    public readonly record struct StorageMigrationNote(LogLevel Level, string Message);

    /// <summary>
    /// Brings files from where earlier builds kept them into the single data root (#567). It runs once at startup, before
    /// logging starts (the logging settings are among the files it brings in), so it returns its log lines instead of
    /// writing them. Every step is safe to run at each launch: once the files are in place it does nothing.
    /// <list type="number">
    /// <item><see cref="MoveUnixDataRoot"/>: on Linux and macOS, an earlier build installed in a protected folder kept
    /// its data in <c>~/.config/GordianXI</c> (what .NET returns for <c>SpecialFolder.ApplicationData</c> there). Its
    /// folders move into the new root.</item>
    /// <item><see cref="CopyLegacySettings"/>: the shell settings move from their own per-user folder into the root's
    /// <c>settings</c> folder. They are copied, not moved, so a second portable copy, or a protected install, still
    /// finds them in the old folder.</item>
    /// </list>
    /// </summary>
    public static class LegacyStorageMigration
    {
        /// <summary>
        /// The settings files earlier builds kept in the settings folder, by name. Only these are copied, so nothing
        /// else an old folder holds comes along.
        /// </summary>
        public static readonly IReadOnlyList<string> SettingsFileNames = new[]
        {
            "app_settings.json",
            "input_profile.json",
            "viewport_settings.json",
            "sound_settings.json",
            "window_placements.json",
            "known_servers.json",
            LoggingSettings.FileName,
        };

        /// <summary>Runs both migrations for the running system's data root and settings folder.</summary>
        public static IReadOnlyList<StorageMigrationNote> Run() =>
            Run(StorageEnvironment.Current, GordianStorage.RootDataDirectory, GordianStorage.UserSettingsDirectory);

        /// <summary>Runs both migrations for <paramref name="root"/> and <paramref name="settingsDirectory"/>.</summary>
        public static IReadOnlyList<StorageMigrationNote> Run(StorageEnvironment environment, string root, string settingsDirectory)
        {
            var notes = new List<StorageMigrationNote>();
            notes.AddRange(MoveUnixDataRoot(environment, root));
            notes.AddRange(CopyLegacySettings(environment, settingsDirectory));
            return notes;
        }

        /// <summary>
        /// The folders earlier builds kept the shell settings in, most likely first: what .NET returns for
        /// <c>SpecialFolder.LocalApplicationData</c> plus <c>GordianXI</c> (Windows <c>%LOCALAPPDATA%</c>, Linux
        /// <c>$XDG_DATA_HOME</c> or <c>~/.local/share</c>, macOS <c>~/Library/Application Support</c>), then on Linux and
        /// macOS the old protected data root <c>~/.config/GordianXI</c>.
        /// </summary>
        public static IReadOnlyList<string> LegacySettingsDirectories(StorageEnvironment environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            var folders = new List<string?>();
            switch (environment.Platform)
            {
                case StoragePlatform.Windows:
                    folders.Add(environment.LocalApplicationData);
                    break;
                case StoragePlatform.MacOS:
                    folders.Add(environment.MacApplicationSupport);
                    folders.AddRange(UnixConfigFolders(environment));
                    break;
                default:
                    folders.Add(environment.XdgDataFolder);
                    folders.AddRange(UnixConfigFolders(environment));
                    break;
            }
            return folders
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => Path.Combine(f!, GordianStorage.AppFolderName))
                .Distinct(PathComparer(environment))
                .ToList();
        }

        /// <summary>
        /// The folders an earlier build installed in a protected folder kept all its data in on Linux and macOS:
        /// <c>$XDG_CONFIG_HOME/GordianXI</c> and <c>~/.config/GordianXI</c>. Windows has none (its root has not moved).
        /// </summary>
        public static IReadOnlyList<string> LegacyUnixDataRoots(StorageEnvironment environment)
        {
            ArgumentNullException.ThrowIfNull(environment);
            if (environment.Platform == StoragePlatform.Windows) return Array.Empty<string>();
            return UnixConfigFolders(environment)
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => Path.Combine(f!, GordianStorage.AppFolderName))
                .Distinct(PathComparer(environment))
                .ToList();
        }

        private static IEnumerable<string?> UnixConfigFolders(StorageEnvironment environment)
        {
            yield return environment.XdgConfigFolder;
            if (!string.IsNullOrWhiteSpace(environment.Home)) yield return Path.Combine(environment.Home, ".config");
        }

        /// <summary>
        /// Copies the settings files (<see cref="SettingsFileNames"/>) into <paramref name="settingsDirectory"/> from the
        /// first legacy folder (<see cref="LegacySettingsDirectories"/>) that has any, when <paramref name="settingsDirectory"/>
        /// has none yet. Files are copied, never moved, and an existing file is never overwritten.
        /// </summary>
        public static IReadOnlyList<StorageMigrationNote> CopyLegacySettings(StorageEnvironment environment, string settingsDirectory)
        {
            ArgumentNullException.ThrowIfNull(environment);
            ArgumentException.ThrowIfNullOrWhiteSpace(settingsDirectory);
            var notes = new List<StorageMigrationNote>();
            if (HasSettingsFiles(settingsDirectory)) return notes;

            StringComparer comparer = PathComparer(environment);
            foreach (string legacy in LegacySettingsDirectories(environment))
            {
                if (comparer.Equals(Normalize(legacy), Normalize(settingsDirectory)) || !HasSettingsFiles(legacy)) continue;

                int copied = 0;
                foreach (string name in SettingsFileNames)
                {
                    string source = Path.Combine(legacy, name);
                    string target = Path.Combine(settingsDirectory, name);
                    if (!File.Exists(source) || File.Exists(target)) continue;
                    try
                    {
                        Directory.CreateDirectory(settingsDirectory);
                        File.Copy(source, target, overwrite: false);
                        copied++;
                        notes.Add(new(LogLevel.Info, $"Copied '{source}' to '{target}'."));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        notes.Add(new(LogLevel.Warn, $"Could not copy '{source}' to '{target}': {ex.Message}"));
                    }
                }
                if (copied > 0)
                {
                    notes.Add(new(LogLevel.Info,
                        $"Copied {copied} settings file(s) from '{legacy}' into '{settingsDirectory}'. The old folder is kept for other copies of GordianXI; it is no longer read by this one."));
                }
                break;
            }
            return notes;
        }

        /// <summary>
        /// Linux and macOS, when the data root is not portable: moves every entry of an earlier build's data root
        /// (<see cref="LegacyUnixDataRoots"/>) into <paramref name="root"/>, unless <paramref name="root"/> already has an
        /// entry of that name (then the old one stays and a line says so). Settings files stay for
        /// <see cref="CopyLegacySettings"/>. A move that fails (another file system) copies instead and keeps the old
        /// entry. The old folder is removed once it is empty.
        /// </summary>
        public static IReadOnlyList<StorageMigrationNote> MoveUnixDataRoot(StorageEnvironment environment, string root)
        {
            ArgumentNullException.ThrowIfNull(environment);
            ArgumentException.ThrowIfNullOrWhiteSpace(root);
            var notes = new List<StorageMigrationNote>();
            if (environment.Platform == StoragePlatform.Windows || GordianStorage.IsPortable(environment)) return notes;

            StringComparer comparer = PathComparer(environment);
            foreach (string legacy in LegacyUnixDataRoots(environment))
            {
                if (comparer.Equals(Normalize(legacy), Normalize(root)) || !Directory.Exists(legacy)) continue;

                string[] entries;
                try
                {
                    entries = Directory.GetFileSystemEntries(legacy);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    notes.Add(new(LogLevel.Warn, $"Could not read the earlier data folder '{legacy}': {ex.Message}"));
                    continue;
                }

                foreach (string source in entries.OrderBy(e => e, StringComparer.Ordinal))
                {
                    string name = Path.GetFileName(source);
                    if (SettingsFileNames.Contains(name, StringComparer.Ordinal)) continue;
                    string target = Path.Combine(root, name);
                    if (File.Exists(target) || Directory.Exists(target))
                    {
                        notes.Add(new(LogLevel.Warn, $"'{target}' already exists; '{source}' from an earlier build stays where it is."));
                        continue;
                    }
                    notes.Add(MoveEntry(source, target));
                }

                GordianStorage.DeleteIfEmpty(legacy);
                if (!Directory.Exists(legacy)) notes.Add(new(LogLevel.Info, $"Removed the empty earlier data folder '{legacy}'."));
            }
            return notes;
        }

        private static StorageMigrationNote MoveEntry(string source, string target)
        {
            bool isDirectory = Directory.Exists(source);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (isDirectory) Directory.Move(source, target);
                else File.Move(source, target);
                return new(LogLevel.Info, $"Moved '{source}' to '{target}'.");
            }
            catch (IOException moveError)
            {
                // Directory.Move cannot cross file systems: copy, and keep the old entry.
                try
                {
                    if (isDirectory) CopyDirectory(source, target);
                    else File.Copy(source, target, overwrite: false);
                    return new(LogLevel.Warn, $"Could not move '{source}' ({moveError.Message}); copied it to '{target}' and left the original.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return new(LogLevel.Warn, $"Could not move or copy '{source}' to '{target}': {ex.Message}");
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                return new(LogLevel.Warn, $"Could not move '{source}' to '{target}': {ex.Message}");
            }
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
            foreach (string directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }

        private static bool HasSettingsFiles(string folder) =>
            Directory.Exists(folder) && SettingsFileNames.Any(name => File.Exists(Path.Combine(folder, name)));

        private static string Normalize(string path) => path.TrimEnd('/', '\\');

        /// <summary>Linux folders are case-sensitive; Windows and macOS (APFS by default) are not.</summary>
        private static StringComparer PathComparer(StorageEnvironment environment) =>
            environment.Platform == StoragePlatform.Linux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
    }
}

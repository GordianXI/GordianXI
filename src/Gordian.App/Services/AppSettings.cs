// src/Gordian.App/Services/AppSettings.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Ui.Lobby;

namespace Gordian.App.Services
{
    /// <summary>The Linux windowing backend the shell asks Avalonia for (#693).</summary>
    public enum WindowingBackend
    {
        /// <summary>X11 for now; later Wayland when a compositor answers (see #687).</summary>
        Auto,
        X11,
        Wayland,
    }

    /// <summary>
    /// Settings that belong to the whole client rather than one area (#693), in <c>app_settings.json</c> under
    /// <see cref="GordianStorage.UserSettingsDirectory"/>. <c>Program.Main</c> loads it before Avalonia starts (the
    /// windowing backend is fixed for the process once it does), so this is plain .NET with no Avalonia types.
    /// <para>
    /// Each top-level section loads on its own: a malformed one falls back to its defaults (with a note) and the others
    /// keep their values. A missing or unreadable file gives all defaults and never blocks startup. Saving writes one
    /// section and leaves the rest of the file as it is, so the Logs tab and the Application tab never overwrite each
    /// other's sections, and a section this build does not know survives.
    /// </para>
    /// </summary>
    public sealed class AppSettings
    {
        /// <summary>The settings file's name.</summary>
        public const string FileName = "app_settings.json";

        /// <summary>The section names in the file.</summary>
        public const string WindowingBackendSection = "windowingBackend";

        /// <inheritdoc cref="WindowingBackendSection"/>
        public const string LoggingSection = "logging";

        /// <inheritdoc cref="WindowingBackendSection"/>
        public const string LobbySection = "lobby";

        /// <inheritdoc cref="WindowingBackendSection"/>
        public const string InstallTimeSection = "installTime";

        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        private static readonly JsonDocumentOptions DocumentOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>The Linux windowing backend (ignored on Windows and macOS).</summary>
        public WindowingBackend WindowingBackend { get; set; } = WindowingBackend.Auto;

        /// <summary>The logging overrides (the Logs tab's Logging settings).</summary>
        public LoggingSettings Logging { get; set; } = new();

        /// <summary>The character lobby's Config window settings (#554): title music, its volume and the Log Out destination.</summary>
        public LobbySettings Lobby { get; set; } = new();

        /// <summary>
        /// The install time (Unix seconds) generated for game folders that hold none, or null before one was needed
        /// (<see cref="InstallTimeStore"/>, #1582).
        /// </summary>
        public uint? InstallTime { get; set; }

        /// <summary>The settings file's path.</summary>
        public static string DefaultPath => Path.Combine(GordianStorage.UserSettingsDirectory, FileName);

        /// <summary>Reads <paramref name="path"/>; see the class remarks for how a bad file or section is handled.</summary>
        public static AppSettingsLoad Load(string path)
        {
            ArgumentNullException.ThrowIfNull(path);
            var settings = new AppSettings();
            var notes = new List<StorageMigrationNote>();
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string json;
            try
            {
                if (!File.Exists(path)) return new AppSettingsLoad(settings, notes, present);
                json = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                notes.Add(new(LogLevel.Warn, $"Could not read '{path}': {ex.Message}. Using the default app settings."));
                return new AppSettingsLoad(settings, notes, present);
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json, DocumentOptions);
            }
            catch (JsonException ex)
            {
                notes.Add(new(LogLevel.Warn, $"'{path}' is not valid JSON ({ex.Message}). Using the default app settings."));
                return new AppSettingsLoad(settings, notes, present);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    notes.Add(new(LogLevel.Warn, $"'{path}' does not hold a JSON object. Using the default app settings."));
                    return new AppSettingsLoad(settings, notes, present);
                }

                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (property.Name.Equals(WindowingBackendSection, StringComparison.OrdinalIgnoreCase))
                    {
                        present.Add(WindowingBackendSection);
                        if (TryRead(property.Value, out WindowingBackend backend) && Enum.IsDefined(backend))
                            settings.WindowingBackend = backend;
                        else
                            notes.Add(new(LogLevel.Warn, $"'{path}': the {WindowingBackendSection} section ({property.Value.GetRawText()}) is not Auto, X11 or Wayland; using Auto."));
                    }
                    else if (property.Name.Equals(LoggingSection, StringComparison.OrdinalIgnoreCase))
                    {
                        present.Add(LoggingSection);
                        try
                        {
                            if (property.Value.ValueKind != JsonValueKind.Object) throw new JsonException("not an object");
                            settings.Logging = LoggingSettings.Parse(property.Value.GetRawText());
                        }
                        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
                        {
                            notes.Add(new(LogLevel.Warn, $"'{path}': the {LoggingSection} section could not be read ({ex.Message}); using the default logging settings."));
                        }
                    }
                    else if (property.Name.Equals(LobbySection, StringComparison.OrdinalIgnoreCase))
                    {
                        present.Add(LobbySection);
                        if (property.Value.ValueKind == JsonValueKind.Object && TryRead(property.Value, out LobbySettings lobby))
                            settings.Lobby = lobby.Normalized();
                        else
                            notes.Add(new(LogLevel.Warn, $"'{path}': the {LobbySection} section could not be read; using the default lobby settings."));
                    }
                    else if (property.Name.Equals(InstallTimeSection, StringComparison.OrdinalIgnoreCase))
                    {
                        present.Add(InstallTimeSection);
                        if (TryRead(property.Value, out uint installTime) && installTime != 0)
                            settings.InstallTime = installTime;
                        else
                            notes.Add(new(LogLevel.Warn, $"'{path}': the {InstallTimeSection} section could not be read; a new time is generated when one is needed."));
                    }
                }
            }
            return new AppSettingsLoad(settings, notes, present);
        }

        private static bool TryRead<T>(JsonElement element, out T value)
        {
            try
            {
                value = element.Deserialize<T>(JsonOptions)!;
                return value is not null;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                value = default!;
                return false;
            }
        }

        /// <summary>Writes the <c>windowingBackend</c> section of <paramref name="path"/>.</summary>
        public static void SaveWindowingBackend(string path, WindowingBackend backend) =>
            SaveSection(path, WindowingBackendSection, JsonSerializer.SerializeToNode(backend, JsonOptions));

        /// <summary>Writes the <c>logging</c> section of <paramref name="path"/>.</summary>
        public static void SaveLogging(string path, LoggingSettings logging)
        {
            ArgumentNullException.ThrowIfNull(logging);
            SaveSection(path, LoggingSection, JsonSerializer.SerializeToNode(logging, JsonOptions));
        }

        /// <summary>Writes the <c>lobby</c> section of <paramref name="path"/>.</summary>
        public static void SaveLobby(string path, LobbySettings lobby)
        {
            ArgumentNullException.ThrowIfNull(lobby);
            SaveSection(path, LobbySection, JsonSerializer.SerializeToNode(lobby, JsonOptions));
        }

        /// <summary>Writes the <c>installTime</c> section of <paramref name="path"/>.</summary>
        public static void SaveInstallTime(string path, uint installTime) =>
            SaveSection(path, InstallTimeSection, JsonValue.Create(installTime));

        /// <summary>
        /// Replaces one top-level section of <paramref name="path"/> and keeps the others. A file that is not a JSON
        /// object is first copied to <c>app_settings.json.bad</c>, as the input profile does (#358), since this write
        /// replaces it. One write at a time: the lobby saves from its input thread while the launcher's tabs save from the
        /// UI thread, and each read-modify-write must see the last one's result (#554).
        /// </summary>
        public static void SaveSection(string path, string section, JsonNode? value)
        {
            ArgumentNullException.ThrowIfNull(path);
            ArgumentException.ThrowIfNullOrWhiteSpace(section);
            lock (SaveLock) SaveSectionLocked(path, section, value);
        }

        private static readonly object SaveLock = new();

        private static void SaveSectionLocked(string path, string section, JsonNode? value)
        {
            JsonObject root = new();
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                try
                {
                    if (JsonNode.Parse(json, documentOptions: DocumentOptions) is JsonObject existing) root = existing;
                    else File.Copy(path, path + ".bad", overwrite: true);
                }
                catch (JsonException)
                {
                    File.Copy(path, path + ".bad", overwrite: true);
                }
            }

            // Replace the section under whatever casing the file used, so it is never written twice.
            string? existingKey = null;
            foreach (var pair in root)
            {
                if (pair.Key.Equals(section, StringComparison.OrdinalIgnoreCase)) { existingKey = pair.Key; break; }
            }
            if (existingKey is not null) root.Remove(existingKey);
            root[section] = value;

            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string temp = path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(JsonOptions));
            File.Move(temp, path, overwrite: true);
        }

        /// <summary>
        /// Loads <paramref name="path"/> at startup, first migrating <c>logging.json</c> in the same folder (#693): when the
        /// file has no <c>logging</c> section and <c>logging.json</c> exists and reads, its settings become the section and
        /// the old file is renamed <c>logging.json.migrated</c>. A <c>logging.json</c> that does not read is left alone.
        /// </summary>
        public static AppSettingsLoad LoadWithMigration(string path)
        {
            AppSettingsLoad loaded = Load(path);
            string legacy = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, LoggingSettings.FileName);
            if (loaded.HasSection(LoggingSection) || !File.Exists(legacy)) return loaded;

            try
            {
                LoggingSettings logging = LoggingSettings.Parse(File.ReadAllText(legacy));
                SaveLogging(path, logging);
                File.Move(legacy, legacy + ".migrated", overwrite: true);
                AppSettingsLoad reloaded = Load(path);
                var migrated = new List<StorageMigrationNote>
                {
                    new(LogLevel.Info, $"Moved the logging settings from '{legacy}' into the {LoggingSection} section of '{path}'; the old file is now '{legacy}.migrated'."),
                };
                migrated.AddRange(reloaded.Notes);
                return reloaded with { Notes = migrated };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                var notes = new List<StorageMigrationNote>(loaded.Notes);
                notes.Add(new(LogLevel.Warn, $"Could not move the logging settings from '{legacy}' into '{path}': {ex.Message}. The old file is left as it is."));
                return loaded with { Notes = notes };
            }
        }
    }

    /// <summary>The result of <see cref="AppSettings.Load"/>: the settings, what to log about them, and which sections the file had.</summary>
    public sealed record AppSettingsLoad(AppSettings Settings, IReadOnlyList<StorageMigrationNote> Notes, IReadOnlySet<string> Sections)
    {
        /// <summary>Whether the file had <paramref name="section"/> (even one that did not read).</summary>
        public bool HasSection(string section) => Sections.Contains(section);
    }
}

// tests/Gordian.App.Tests/Services/AppSettingsTests.cs
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Gordian.App.Services;
using Gordian.Core.Diagnostics;
using Xunit;

namespace Gordian.App.Tests.Services
{
    /// <summary>
    /// <c>app_settings.json</c> (#693): each section loads on its own, a bad file or section never blocks startup, saving
    /// one section keeps the others, and <c>logging.json</c> is migrated into the logging section once.
    /// </summary>
    public sealed class AppSettingsTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "GordianXI.AppSettings." + Guid.NewGuid().ToString("N"));

        public AppSettingsTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        private string SettingsPath => Path.Combine(_folder, AppSettings.FileName);

        private string LegacyLoggingPath => Path.Combine(_folder, LoggingSettings.FileName);

        [Fact]
        public void MissingFile_GivesDefaults_WithoutANote()
        {
            AppSettingsLoad loaded = AppSettings.Load(SettingsPath);

            Assert.Equal(WindowingBackend.Auto, loaded.Settings.WindowingBackend);
            Assert.Null(loaded.Settings.Logging.DefaultLevel);
            Assert.Empty(loaded.Notes);
        }

        [Fact]
        public void ReadsTheIssueExample()
        {
            File.WriteAllText(SettingsPath, """
                {
                  // comments and trailing commas are fine
                  "windowingBackend": "Wayland",
                  "logging": { "defaultLevel": "Info", "categories": { "Network": "Debug" }, },
                }
                """);

            AppSettingsLoad loaded = AppSettings.Load(SettingsPath);

            Assert.Equal(WindowingBackend.Wayland, loaded.Settings.WindowingBackend);
            Assert.Equal(LogLevel.Info, loaded.Settings.Logging.DefaultLevel);
            Assert.Equal(LogLevel.Debug, loaded.Settings.Logging.Categories["NETWORK"]); // categories ignore case
            Assert.Empty(loaded.Notes);
            Assert.True(loaded.HasSection(AppSettings.LoggingSection));
        }

        [Fact]
        public void NamesIgnoreCase()
        {
            File.WriteAllText(SettingsPath, """{ "WindowingBackend": "x11", "Logging": { "ChatLog": false } }""");

            AppSettings settings = AppSettings.Load(SettingsPath).Settings;

            Assert.Equal(WindowingBackend.X11, settings.WindowingBackend);
            Assert.False(settings.Logging.ChatLog);
        }

        [Theory]
        [InlineData("not json at all")]
        [InlineData("[1, 2, 3]")]
        [InlineData("{ \"windowingBackend\": ")]
        public void UnreadableFile_GivesDefaults_AndANote(string content)
        {
            File.WriteAllText(SettingsPath, content);

            AppSettingsLoad loaded = AppSettings.Load(SettingsPath);

            Assert.Equal(WindowingBackend.Auto, loaded.Settings.WindowingBackend);
            Assert.Null(loaded.Settings.Logging.DefaultLevel);
            Assert.Single(loaded.Notes, n => n.Level == LogLevel.Warn);
        }

        [Theory]
        [InlineData("\"Mir\"")]
        [InlineData("7")]
        [InlineData("{ \"value\": 1 }")]
        [InlineData("null")]
        public void BadWindowingSection_FallsBackAlone(string value)
        {
            File.WriteAllText(SettingsPath, $$"""{ "windowingBackend": {{value}}, "logging": { "defaultLevel": "Warn" } }""");

            AppSettingsLoad loaded = AppSettings.Load(SettingsPath);

            Assert.Equal(WindowingBackend.Auto, loaded.Settings.WindowingBackend);
            Assert.Equal(LogLevel.Warn, loaded.Settings.Logging.DefaultLevel); // the other section keeps its value
            Assert.Single(loaded.Notes, n => n.Message.Contains("windowingBackend", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("{ \"defaultLevel\": \"Loud\" }")]
        [InlineData("{ \"categories\": { \"Network\": 42.5 } }")]
        [InlineData("\"Debug\"")]
        public void BadLoggingSection_FallsBackAlone(string value)
        {
            File.WriteAllText(SettingsPath, $$"""{ "windowingBackend": "Wayland", "logging": {{value}} }""");

            AppSettingsLoad loaded = AppSettings.Load(SettingsPath);

            Assert.Equal(WindowingBackend.Wayland, loaded.Settings.WindowingBackend);
            Assert.Null(loaded.Settings.Logging.DefaultLevel);
            Assert.Empty(loaded.Settings.Logging.Categories);
            Assert.Single(loaded.Notes, n => n.Message.Contains("logging", StringComparison.Ordinal));
            Assert.True(loaded.HasSection(AppSettings.LoggingSection)); // present, so no logging.json migration over it
        }

        [Fact]
        public void SavingOneSection_KeepsTheOthers_AndUnknownOnes()
        {
            File.WriteAllText(SettingsPath, """{ "Logging": { "defaultLevel": "Error" }, "fromANewerBuild": { "x": 1 } }""");

            AppSettings.SaveWindowingBackend(SettingsPath, WindowingBackend.Wayland);
            AppSettings.SaveLogging(SettingsPath, new LoggingSettings { NetworkFile = true });

            AppSettings settings = AppSettings.Load(SettingsPath).Settings;
            Assert.Equal(WindowingBackend.Wayland, settings.WindowingBackend);
            Assert.True(settings.Logging.NetworkFile);
            Assert.Null(settings.Logging.DefaultLevel); // the section was replaced, not merged
            var root = (JsonObject)JsonNode.Parse(File.ReadAllText(SettingsPath))!;
            Assert.NotNull(root["fromANewerBuild"]);
            Assert.Single(root, p => p.Key.Equals("logging", StringComparison.OrdinalIgnoreCase)); // never written twice
            Assert.Equal("Wayland", root["windowingBackend"]!.GetValue<string>());
        }

        [Fact]
        public void SavingOverAnUnreadableFile_KeepsACopy()
        {
            File.WriteAllText(SettingsPath, "{ broken");

            AppSettings.SaveWindowingBackend(SettingsPath, WindowingBackend.X11);

            Assert.Equal("{ broken", File.ReadAllText(SettingsPath + ".bad"));
            Assert.Equal(WindowingBackend.X11, AppSettings.Load(SettingsPath).Settings.WindowingBackend);
        }

        [Fact]
        public void SavingCreatesTheFolder()
        {
            string path = Path.Combine(_folder, "settings", AppSettings.FileName);

            AppSettings.SaveWindowingBackend(path, WindowingBackend.Wayland);

            Assert.Equal(WindowingBackend.Wayland, AppSettings.Load(path).Settings.WindowingBackend);
        }

        // ---- logging.json migration ----

        [Fact]
        public void LoggingJson_MovesIntoTheLoggingSection_WithItsOverridesIntact()
        {
            new LoggingSettings
            {
                DefaultLevel = LogLevel.Trace,
                NetworkFile = true,
                ChatLog = false,
                RetentionDays = 3,
                MaxFileBytes = 1234,
                Categories = { ["Network"] = LogLevel.Debug, ["LOCOMOTION"] = LogLevel.Info },
            }.Save(LegacyLoggingPath);
            File.WriteAllText(SettingsPath, """{ "windowingBackend": "Wayland" }""");

            AppSettingsLoad loaded = AppSettings.LoadWithMigration(SettingsPath);

            LoggingSettings logging = loaded.Settings.Logging;
            Assert.Equal(LogLevel.Trace, logging.DefaultLevel);
            Assert.True(logging.NetworkFile);
            Assert.False(logging.ChatLog);
            Assert.Equal(3, logging.RetentionDays);
            Assert.Equal(1234, logging.MaxFileBytes);
            Assert.Equal(LogLevel.Debug, logging.Categories["NETWORK"]);
            Assert.Equal(LogLevel.Info, logging.Categories["Locomotion"]);
            Assert.Equal(WindowingBackend.Wayland, loaded.Settings.WindowingBackend);
            Assert.False(File.Exists(LegacyLoggingPath));
            Assert.True(File.Exists(LegacyLoggingPath + ".migrated"));
            Assert.Contains(loaded.Notes, n => n.Level == LogLevel.Info && n.Message.Contains("logging.json.migrated", StringComparison.Ordinal));

            // Once only: the next launch has a logging section and leaves everything alone.
            AppSettingsLoad again = AppSettings.LoadWithMigration(SettingsPath);
            Assert.Empty(again.Notes);
            Assert.Equal(LogLevel.Trace, again.Settings.Logging.DefaultLevel);
        }

        [Fact]
        public void LoggingJson_MigratesWithoutAnAppSettingsFile()
        {
            File.WriteAllText(LegacyLoggingPath, """{ "DefaultLevel": "Warn" }""");

            AppSettingsLoad loaded = AppSettings.LoadWithMigration(SettingsPath);

            Assert.Equal(LogLevel.Warn, loaded.Settings.Logging.DefaultLevel);
            Assert.Equal(WindowingBackend.Auto, loaded.Settings.WindowingBackend);
            Assert.True(File.Exists(SettingsPath));
        }

        [Fact]
        public void LoggingJson_IsLeftAlone_WhenTheSectionExists()
        {
            File.WriteAllText(LegacyLoggingPath, """{ "DefaultLevel": "Trace" }""");
            File.WriteAllText(SettingsPath, """{ "logging": { "defaultLevel": "Error" } }""");

            AppSettingsLoad loaded = AppSettings.LoadWithMigration(SettingsPath);

            Assert.Equal(LogLevel.Error, loaded.Settings.Logging.DefaultLevel);
            Assert.True(File.Exists(LegacyLoggingPath));
            Assert.False(File.Exists(LegacyLoggingPath + ".migrated"));
        }

        [Fact]
        public void UnreadableLoggingJson_IsLeftAlone_WithANote()
        {
            File.WriteAllText(LegacyLoggingPath, "{ nope");

            AppSettingsLoad loaded = AppSettings.LoadWithMigration(SettingsPath);

            Assert.Null(loaded.Settings.Logging.DefaultLevel);
            Assert.True(File.Exists(LegacyLoggingPath));
            Assert.False(File.Exists(SettingsPath));
            Assert.Single(loaded.Notes, n => n.Level == LogLevel.Warn);
        }

        [Fact]
        public void TheSavedLoggingSectionUsesTheIssueNames()
        {
            AppSettings.SaveLogging(SettingsPath, new LoggingSettings { DefaultLevel = LogLevel.Info, Categories = { ["Network"] = LogLevel.Debug } });

            var logging = (JsonObject)JsonNode.Parse(File.ReadAllText(SettingsPath))!["logging"]!;
            Assert.Equal("Info", logging["defaultLevel"]!.GetValue<string>());
            Assert.Equal("Debug", logging["categories"]!["Network"]!.GetValue<string>());
            Assert.DoesNotContain(logging, p => p.Key == "networkFile"); // unset values are not written
        }
    }
}

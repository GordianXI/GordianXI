// tests/Gordian.Core.Tests/Config/LegacyStorageMigrationTests.cs
using System;
using System.IO;
using System.Linq;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Xunit;

namespace Gordian.Core.Tests.Config
{
    /// <summary>
    /// The startup migrations into the single data root (#567): the shell settings are copied (never moved) from their
    /// old per-user folder into <c>settings</c>, and on Linux and macOS an earlier protected install's data moves out of
    /// <c>~/.config/GordianXI</c>. Each test builds a fake home in a scratch folder and injects the platform.
    /// </summary>
    public sealed class LegacyStorageMigrationTests : IDisposable
    {
        private readonly string _scratch = Path.Combine(Path.GetTempPath(), "GordianXI.Migration." + Guid.NewGuid().ToString("N"));

        public LegacyStorageMigrationTests() => Directory.CreateDirectory(_scratch);

        public void Dispose()
        {
            if (Directory.Exists(_scratch)) Directory.Delete(_scratch, recursive: true);
        }

        private string Home => Path.Combine(_scratch, "home");

        private StorageEnvironment Windows(string appDirectory) => new(StoragePlatform.Windows, appDirectory, Home,
            Path.Combine(Home, "AppData", "Roaming"), Path.Combine(Home, "AppData", "Local"),
            ProgramFiles: Path.Combine(_scratch, "Program Files"));

        // The app directory is a Unix path string: the platform rules read it as one, whatever OS runs the test.
        private StorageEnvironment Linux(string appDirectory) => new(StoragePlatform.Linux, appDirectory, Home);

        private StorageEnvironment Mac(string appDirectory) => new(StoragePlatform.MacOS, appDirectory, Home);

        private static string Write(string path, string content = "{}")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        // ---- Settings copy ----

        [Fact]
        public void Windows_CopiesTheSettingsFromLocalAppData_AndKeepsTheOriginals()
        {
            string legacy = Path.Combine(Home, "AppData", "Local", "GordianXI");
            Write(Path.Combine(legacy, "input_profile.json"), "{\"a\":1}");
            Write(Path.Combine(legacy, "logging.json"), "{\"DefaultLevel\":\"Debug\"}");
            Write(Path.Combine(legacy, "known_servers.json"));
            Write(Path.Combine(legacy, "unrelated.txt"), "not a settings file");
            string portable = Path.Combine(_scratch, "Games", "GordianXI");
            string settings = Path.Combine(portable, "settings");

            var notes = LegacyStorageMigration.CopyLegacySettings(Windows(portable), settings);

            Assert.Equal("{\"a\":1}", File.ReadAllText(Path.Combine(settings, "input_profile.json")));
            Assert.True(File.Exists(Path.Combine(settings, "logging.json")));
            Assert.True(File.Exists(Path.Combine(settings, "known_servers.json")));
            Assert.False(File.Exists(Path.Combine(settings, "unrelated.txt")));
            Assert.True(File.Exists(Path.Combine(legacy, "input_profile.json"))); // copied, not moved
            Assert.All(notes, n => Assert.Equal(LogLevel.Info, n.Level));
            Assert.Contains(notes, n => n.Message.Contains("Copied 3 settings file(s)", StringComparison.Ordinal));
        }

        [Fact]
        public void ASecondPortableCopy_AlsoFindsTheOldSettings()
        {
            string legacy = Path.Combine(Home, "AppData", "Local", "GordianXI");
            Write(Path.Combine(legacy, "viewport_settings.json"));
            string first = Path.Combine(_scratch, "Retail", "settings");
            string second = Path.Combine(_scratch, "Horizon", "settings");

            LegacyStorageMigration.CopyLegacySettings(Windows(Path.Combine(_scratch, "Retail")), first);
            LegacyStorageMigration.CopyLegacySettings(Windows(Path.Combine(_scratch, "Horizon")), second);

            Assert.True(File.Exists(Path.Combine(first, "viewport_settings.json")));
            Assert.True(File.Exists(Path.Combine(second, "viewport_settings.json")));
        }

        [Fact]
        public void SettingsAlreadyInTheRoot_AreLeftAlone()
        {
            string legacy = Path.Combine(Home, "AppData", "Local", "GordianXI");
            Write(Path.Combine(legacy, "input_profile.json"), "old");
            Write(Path.Combine(legacy, "sound_settings.json"), "old");
            string settings = Path.Combine(_scratch, "Games", "settings");
            Write(Path.Combine(settings, "input_profile.json"), "new");

            var notes = LegacyStorageMigration.CopyLegacySettings(Windows(Path.Combine(_scratch, "Games")), settings);

            Assert.Empty(notes);
            Assert.Equal("new", File.ReadAllText(Path.Combine(settings, "input_profile.json")));
            Assert.False(File.Exists(Path.Combine(settings, "sound_settings.json"))); // only once, when the root has none
        }

        [Fact]
        public void NoOldSettings_DoesNothing()
        {
            string settings = Path.Combine(_scratch, "Games", "settings");

            Assert.Empty(LegacyStorageMigration.CopyLegacySettings(Windows(Path.Combine(_scratch, "Games")), settings));
            Assert.False(Directory.Exists(settings));
        }

        [Fact]
        public void RunningTwice_CopiesOnce()
        {
            Write(Path.Combine(Home, "AppData", "Local", "GordianXI", "window_placements.json"));
            string root = Path.Combine(_scratch, "Games");
            string settings = Path.Combine(root, "settings");

            Assert.NotEmpty(LegacyStorageMigration.Run(Windows(root), root, settings));
            Assert.Empty(LegacyStorageMigration.Run(Windows(root), root, settings));
        }

        [Fact]
        public void Linux_PortableCopy_TakesTheSettingsFromLocalShare()
        {
            // .NET's LocalApplicationData on Linux is $XDG_DATA_HOME or ~/.local/share: where earlier builds kept the settings.
            string legacy = Path.Combine(Home, ".local", "share", "GordianXI");
            Write(Path.Combine(legacy, "input_profile.json"));
            string settings = Path.Combine(_scratch, "Games", "settings");

            LegacyStorageMigration.CopyLegacySettings(Linux("/home/akaden/Games/GordianXI"), settings);

            Assert.True(File.Exists(Path.Combine(settings, "input_profile.json")));
        }

        [Fact]
        public void Linux_FallsBackToDotConfig_WhenLocalShareHasNone()
        {
            Write(Path.Combine(Home, ".config", "GordianXI", "sound_settings.json"));
            string settings = Path.Combine(_scratch, "Games", "settings");

            LegacyStorageMigration.CopyLegacySettings(Linux("/home/akaden/Games/GordianXI"), settings);

            Assert.True(File.Exists(Path.Combine(settings, "sound_settings.json")));
        }

        [Fact]
        public void Mac_ProtectedInstall_CopiesTheSettingsFromTheTopOfTheRootIntoItsSettingsFolder()
        {
            // .NET 8+ maps LocalApplicationData to ~/Library/Application Support on macOS, which is now the root itself.
            string root = Path.Combine(Home, "Library", "Application Support", "GordianXI");
            Write(Path.Combine(root, "viewport_settings.json"));
            string settings = Path.Combine(root, "settings");

            LegacyStorageMigration.CopyLegacySettings(Mac("/Applications/GordianXI.app/Contents/MacOS"), settings);

            Assert.True(File.Exists(Path.Combine(settings, "viewport_settings.json")));
        }

        [Fact]
        public void LegacySettingsDirectories_PerPlatform()
        {
            Assert.Equal(new[] { Path.Combine(Home, "AppData", "Local", "GordianXI") },
                LegacyStorageMigration.LegacySettingsDirectories(Windows("C:/Games")));
            Assert.Equal(new[] { Path.Combine(Home, ".local", "share", "GordianXI"), Path.Combine(Home, ".config", "GordianXI") },
                LegacyStorageMigration.LegacySettingsDirectories(Linux("/opt/g")));
            Assert.Equal(new[] { Path.Combine(Home, "Library", "Application Support", "GordianXI"), Path.Combine(Home, ".config", "GordianXI") },
                LegacyStorageMigration.LegacySettingsDirectories(Mac("/Applications/g")));

            var xdg = Linux("/opt/g") with { XdgDataHome = "/xdg/data", XdgConfigHome = "/xdg/config" };
            Assert.Equal(new[] { Path.Combine("/xdg/data", "GordianXI"), Path.Combine("/xdg/config", "GordianXI"), Path.Combine(Home, ".config", "GordianXI") },
                LegacyStorageMigration.LegacySettingsDirectories(xdg));
        }

        // ---- ~/.config data move (Linux and macOS) ----

        [Fact]
        public void Linux_ProtectedInstall_MovesTheOldDataOutOfDotConfig()
        {
            string old = Path.Combine(Home, ".config", "GordianXI");
            Write(Path.Combine(old, "profiles", "Akaden.json"), "profile");
            Write(Path.Combine(old, "CharConfig", "Retail", "Asura", "Akaden", "macros.json"), "macros");
            Write(Path.Combine(old, "screenshots", "img.png"), "png");
            string root = Path.Combine(Home, ".local", "share", "GordianXI");

            var notes = LegacyStorageMigration.MoveUnixDataRoot(Linux("/opt/gordianxi"), root);

            Assert.Equal("profile", File.ReadAllText(Path.Combine(root, "profiles", "Akaden.json")));
            Assert.Equal("macros", File.ReadAllText(Path.Combine(root, "CharConfig", "Retail", "Asura", "Akaden", "macros.json")));
            Assert.True(File.Exists(Path.Combine(root, "screenshots", "img.png")));
            Assert.False(Directory.Exists(old)); // emptied, then removed
            Assert.Contains(notes, n => n.Message.StartsWith("Moved '", StringComparison.Ordinal));
            Assert.Contains(notes, n => n.Message.Contains("Removed the empty earlier data folder", StringComparison.Ordinal));
        }

        [Fact]
        public void Mac_ProtectedInstall_MovesTheOldDataOutOfDotConfig()
        {
            string old = Path.Combine(Home, ".config", "GordianXI");
            Write(Path.Combine(old, "logs", "system", "gordian.log"), "log");
            string root = Path.Combine(Home, "Library", "Application Support", "GordianXI");

            LegacyStorageMigration.MoveUnixDataRoot(Mac("/Applications/GordianXI.app/Contents/MacOS"), root);

            Assert.Equal("log", File.ReadAllText(Path.Combine(root, "logs", "system", "gordian.log")));
        }

        [Fact]
        public void DataMove_NeverOverwrites_AndLeavesSettingsForTheCopy()
        {
            string old = Path.Combine(Home, ".config", "GordianXI");
            Write(Path.Combine(old, "logs", "old.log"), "old");
            Write(Path.Combine(old, "addons", "a.lua"), "addon");
            Write(Path.Combine(old, "input_profile.json"), "keys");
            string root = Path.Combine(Home, ".local", "share", "GordianXI");
            Write(Path.Combine(root, "logs", "new.log"), "new");

            var notes = LegacyStorageMigration.Run(Linux("/opt/gordianxi"), root, Path.Combine(root, "settings"));

            Assert.False(File.Exists(Path.Combine(root, "logs", "old.log")));        // the existing folder wins
            Assert.True(File.Exists(Path.Combine(old, "logs", "old.log")));          // and the old one stays
            Assert.Contains(notes, n => n.Level == LogLevel.Warn && n.Message.Contains("already exists", StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(root, "addons", "a.lua")));
            Assert.False(File.Exists(Path.Combine(root, "input_profile.json")));     // not moved to the top of the root
            Assert.Equal("keys", File.ReadAllText(Path.Combine(root, "settings", "input_profile.json"))); // copied into settings
            Assert.True(Directory.Exists(old));
        }

        [Fact]
        public void DataMove_SkipsPortableCopiesAndWindows()
        {
            string old = Path.Combine(Home, ".config", "GordianXI");
            Write(Path.Combine(old, "profiles", "Akaden.json"));
            string portableRoot = Path.Combine(_scratch, "Games", "GordianXI");

            Assert.Empty(LegacyStorageMigration.MoveUnixDataRoot(Linux("/home/akaden/Games/GordianXI"), portableRoot));
            Assert.Empty(LegacyStorageMigration.MoveUnixDataRoot(Windows(Path.Combine(_scratch, "Program Files", "GordianXI")), portableRoot));
            Assert.True(File.Exists(Path.Combine(old, "profiles", "Akaden.json")));
        }

        [Fact]
        public void DataMove_DoesNothingWhenTheRootIsTheOldFolder()
        {
            // An XDG_DATA_HOME pointed at ~/.config would make the old root and the new one the same folder.
            string old = Path.Combine(Home, ".config", "GordianXI");
            Write(Path.Combine(old, "profiles", "Akaden.json"));
            var environment = Linux("/opt/gordianxi") with { XdgDataHome = Path.Combine(Home, ".config") };

            Assert.Empty(LegacyStorageMigration.MoveUnixDataRoot(environment, GordianStorage.ResolveRootDataDirectory(environment)));
            Assert.True(File.Exists(Path.Combine(old, "profiles", "Akaden.json")));
        }

        [Fact]
        public void LegacyUnixDataRoots_PerPlatform()
        {
            Assert.Empty(LegacyStorageMigration.LegacyUnixDataRoots(Windows("C:/Games")));
            Assert.Equal(new[] { Path.Combine(Home, ".config", "GordianXI") }, LegacyStorageMigration.LegacyUnixDataRoots(Linux("/opt/g")));
            Assert.Equal(new[] { Path.Combine("/cfg", "GordianXI"), Path.Combine(Home, ".config", "GordianXI") },
                LegacyStorageMigration.LegacyUnixDataRoots(Mac("/Applications/g") with { XdgConfigHome = "/cfg" }).ToArray());
        }
    }
}

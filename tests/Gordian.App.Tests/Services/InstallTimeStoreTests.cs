// tests/Gordian.App.Tests/Services/InstallTimeStoreTests.cs
using System;
using System.IO;
using Gordian.App.Services;
using Xunit;

namespace Gordian.App.Tests.Services
{
    /// <summary>The game folder's install time, or one generated once in <c>app_settings.json</c> (#1582).</summary>
    public sealed class InstallTimeStoreTests : IDisposable
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_798_000_000);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "GordianXI.InstallTimeStore." + Guid.NewGuid().ToString("N"));
        private readonly string _game;
        private readonly string _settings;

        public InstallTimeStoreTests()
        {
            _game = Path.Combine(_folder, "game");
            _settings = Path.Combine(_folder, "settings", AppSettings.FileName);
            Directory.CreateDirectory(_game);
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        [Fact]
        public void UsesTheGameFoldersTime_AndSavesNothing()
        {
            Directory.CreateDirectory(Path.Combine(_game, "SYS"));
            File.WriteAllBytes(Path.Combine(_game, "SYS", "ffxiusr.sys"), Convert.FromHexString("AA59D464FFFFFFFF"));

            Assert.Equal(0x64D459AAu, InstallTimeStore.Get(_game, _settings, Now));
            Assert.False(File.Exists(_settings));
        }

        [Fact]
        public void WithoutOne_GeneratesATimeOnce_AndLeavesTheGameFolderAlone()
        {
            AppSettings.SaveWindowingBackend(_settings, WindowingBackend.X11);

            Assert.Equal(1_798_000_000u, InstallTimeStore.Get(_game, _settings, Now));
            Assert.Equal(1_798_000_000u, InstallTimeStore.Get(_game, _settings, Now.AddDays(3)));

            Assert.Empty(Directory.GetFileSystemEntries(_game));
            Assert.Equal(WindowingBackend.X11, AppSettings.Load(_settings).Settings.WindowingBackend);
        }

        [Fact]
        public void AnUnreadableSavedTime_IsReplaced()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settings)!);
            File.WriteAllText(_settings, """{ "installTime": "soon" }""");

            Assert.Equal(1_798_000_000u, InstallTimeStore.Get(_game, _settings, Now));
            Assert.Equal(1_798_000_000u, AppSettings.Load(_settings).Settings.InstallTime);
        }
    }
}

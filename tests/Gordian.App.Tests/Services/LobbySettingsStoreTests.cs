// tests/Gordian.App.Tests/Services/LobbySettingsStoreTests.cs
using System;
using System.IO;
using System.Text.Json.Nodes;
using Gordian.App.Audio;
using Gordian.App.Services;
using Gordian.Engine.Ui.Lobby;
using Xunit;

namespace Gordian.App.Tests.Services
{
    /// <summary>Tests that change the audio service's static lobby choices, kept from running beside each other.</summary>
    [CollectionDefinition(Name)]
    public sealed class LobbyAudioStaticsCollection
    {
        public const string Name = "Lobby audio statics";
    }

    /// <summary>
    /// The lobby Config window's settings in <c>app_settings.json</c> (#554, round 3): one client-wide <c>lobby</c> section,
    /// loaded on its own and saved without touching the other sections.
    /// </summary>
    [Collection(LobbyAudioStaticsCollection.Name)]
    public sealed class LobbySettingsStoreTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "GordianXI.LobbySettings." + Guid.NewGuid().ToString("N"));
        private readonly string _savedPath = LobbySettingsStore.SettingsPath;

        public LobbySettingsStoreTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            LobbySettingsStore.SettingsPath = _savedPath;
            LobbySettingsStore.Initialize(new LobbySettings());
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        private string SettingsPath => Path.Combine(_folder, AppSettings.FileName);

        [Fact]
        public void NoLobbySection_GivesTheDefaults()
        {
            var lobby = AppSettings.Load(SettingsPath).Settings.Lobby;
            Assert.Equal(LobbyTitleMusic.Latest, lobby.TitleMusic);
            Assert.Equal(LobbySettings.VolumeMax, lobby.Volume);
            Assert.Equal(LobbyLogoutDestination.TitleScreen, lobby.LogoutDestination);
        }

        [Fact]
        public void TheSection_SurvivesASaveAndLoad_AndKeepsTheOtherSections()
        {
            File.WriteAllText(SettingsPath, """{ "windowingBackend": "X11" }""");
            AppSettings.SaveLobby(SettingsPath, new LobbySettings
            {
                TitleMusic = LobbyTitleMusic.WeAreVanadiel, Volume = 35, LogoutDestination = LobbyLogoutDestination.SelectCharacter,
            });

            var loaded = AppSettings.Load(SettingsPath);
            Assert.Equal(WindowingBackend.X11, loaded.Settings.WindowingBackend);
            Assert.Equal(LobbyTitleMusic.WeAreVanadiel, loaded.Settings.Lobby.TitleMusic);
            Assert.Equal(35, loaded.Settings.Lobby.Volume);
            Assert.Equal(LobbyLogoutDestination.SelectCharacter, loaded.Settings.Lobby.LogoutDestination);
            Assert.Equal("WeAreVanadiel", JsonNode.Parse(File.ReadAllText(SettingsPath))!["lobby"]!["titleMusic"]!.GetValue<string>());
        }

        [Fact]
        public void AHandEditedSection_IsPutBackInRange_AndABadOneFallsBackWithANote()
        {
            File.WriteAllText(SettingsPath, """{ "lobby": { "titleMusic": 42, "volume": 400, "logoutDestination": "SelectCharacter" } }""");
            var lobby = AppSettings.Load(SettingsPath).Settings.Lobby;
            Assert.Equal(LobbyTitleMusic.Latest, lobby.TitleMusic);
            Assert.Equal(LobbySettings.VolumeMax, lobby.Volume);
            Assert.Equal(LobbyLogoutDestination.SelectCharacter, lobby.LogoutDestination);

            File.WriteAllText(SettingsPath, """{ "lobby": "loud", "windowingBackend": "Wayland" }""");
            var loaded = AppSettings.Load(SettingsPath);
            Assert.Equal(LobbySettings.VolumeMax, loaded.Settings.Lobby.Volume);
            Assert.Equal(WindowingBackend.Wayland, loaded.Settings.WindowingBackend);
            Assert.Contains(loaded.Notes, n => n.Message.Contains("lobby", StringComparison.Ordinal));
        }

        [Fact]
        public void Update_AppliesTheTitleMusicAndVolume_AndSavesTheSection()
        {
            LobbySettingsStore.SettingsPath = SettingsPath;
            LobbySettingsStore.Update(new LobbySettings { TitleMusic = LobbyTitleMusic.Unity, Volume = 20 });

            Assert.Equal(LobbyTitleMusic.Unity, GameAudioService.TitleMusicChoice);
            Assert.Equal(20, GameAudioService.LobbyVolume);
            Assert.Equal(20, LobbySettingsStore.Current.Volume);
            Assert.Equal(LobbyTitleMusic.Unity, AppSettings.Load(SettingsPath).Settings.Lobby.TitleMusic);

            // Current is a copy: changing it changes nothing in force.
            LobbySettingsStore.Current.Volume = 90;
            Assert.Equal(20, LobbySettingsStore.Current.Volume);
        }
    }
}

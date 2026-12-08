// tests/Gordian.Core.Tests/Profiles/LobbySettingsTests.cs
using System.Text.Json;
using Gordian.Core.Profiles;
using Xunit;

namespace Gordian.Core.Tests.Profiles
{
    /// <summary>The lobby Config window's settings on the account profile (#554).</summary>
    public class LobbySettingsTests
    {
        [Fact]
        public void AnOlderProfile_LoadsTheDefaults()
        {
            var profile = JsonSerializer.Deserialize<AccountProfile>("{\"ProfileName\":\"Old\",\"ServerHost\":\"127.0.0.1\"}")!;
            Assert.NotNull(profile.Lobby);
            Assert.Equal(LobbyTitleMusic.Latest, profile.Lobby.TitleMusic);
            Assert.Equal(LobbySettings.VolumeMax, profile.Lobby.Volume);
            // Log Out keeps going to the title menu unless the player chooses otherwise (maintainer, 2026-12-07).
            Assert.Equal(LobbyLogoutDestination.TitleScreen, profile.Lobby.LogoutDestination);
        }

        [Fact]
        public void TheSettings_SurviveASaveAndLoad()
        {
            var profile = new AccountProfile
            {
                ProfileName = "Lobby",
                Lobby = new LobbySettings
                {
                    TitleMusic = LobbyTitleMusic.WeAreVanadiel, Volume = 35, LogoutDestination = LobbyLogoutDestination.SelectCharacter,
                },
            };
            var loaded = JsonSerializer.Deserialize<AccountProfile>(JsonSerializer.Serialize(profile))!;
            Assert.Equal(LobbyTitleMusic.WeAreVanadiel, loaded.Lobby.TitleMusic);
            Assert.Equal(35, loaded.Lobby.Volume);
            Assert.Equal(LobbyLogoutDestination.SelectCharacter, loaded.Lobby.LogoutDestination);
        }

        [Fact]
        public void AProfileSavedWithTheOldAspectSlider_StillLoads()
        {
            // Round 1 saved "BackgroundAspect"; the setting is gone (round 2) and the field is ignored.
            var profile = JsonSerializer.Deserialize<AccountProfile>("{\"ProfileName\":\"R1\",\"Lobby\":{\"Volume\":40,\"BackgroundAspect\":60}}")!;
            Assert.Equal(40, profile.Lobby.Volume);
        }

        [Fact]
        public void ANullLobby_InTheFile_LoadsTheDefaults()
        {
            var profile = JsonSerializer.Deserialize<AccountProfile>("{\"ProfileName\":\"Odd\",\"Lobby\":null}")!;
            Assert.Equal(LobbyTitleMusic.Latest, profile.Lobby.TitleMusic);
        }

        [Fact]
        public void Sliders_AreClampedToTheirRange()
        {
            Assert.Equal(LobbySettings.VolumeMax, new LobbySettings { Volume = 140 }.Volume);
            Assert.Equal(0, new LobbySettings { Volume = -5 }.Volume);
        }

        [Fact]
        public void ACopiedProfile_HasItsOwnSettings()
        {
            var profile = new AccountProfile { Lobby = new LobbySettings { Volume = 20 } };
            var copy = profile.Clone("Copy");
            Assert.Equal(20, copy.Lobby.Volume);
            copy.Lobby.Volume = 80;
            Assert.Equal(20, profile.Lobby.Volume);
        }
    }
}

// tests/Gordian.App.Tests/Audio/TitleMusicTests.cs
using System;
using System.Linq;
using Gordian.App.Audio;
using Gordian.Engine.Ui.Lobby;
using Xunit;

namespace Gordian.App.Tests.Audio
{
    /// <summary>The lobby's title music choices (#378).</summary>
    [Collection(Gordian.App.Tests.Services.LobbyAudioStaticsCollection.Name)]
    public class TitleMusicTests
    {
        [Theory]
        [InlineData(LobbyTitleMusic.Latest, 34)] // measured in retail (PR #930, 2026-12-08), as song 6 and song 1
        [InlineData(LobbyTitleMusic.VanadielMarch, 108)]
        [InlineData(LobbyTitleMusic.Unity, 242)]
        [InlineData(LobbyTitleMusic.VanadielMarch4, 179)]
        [InlineData(LobbyTitleMusic.WingsOfTheGoddess, 140)]
        [InlineData(LobbyTitleMusic.ANewDirection, 58)]
        [InlineData(LobbyTitleMusic.WeAreVanadiel, 34)]
        public void EachOption_PlaysItsTrack(LobbyTitleMusic option, int track) =>
            Assert.Equal(track, TitleMusic.Track(option, new Random(1)));

        [Fact]
        public void Random_PicksAmongTheTitleSongs()
        {
            var random = new Random(7);
            var picked = Enumerable.Range(0, 200).Select(_ => TitleMusic.Track(LobbyTitleMusic.Random, random)).Distinct().OrderBy(t => t).ToArray();
            Assert.Equal(TitleMusic.Tracks.OrderBy(t => t).ToArray(), picked);
        }

        [Fact]
        public void TheDefaultIsTheLatestTitle() => Assert.Equal(LobbyTitleMusic.Latest, GameAudioService.TitleMusicChoice);
    }
}

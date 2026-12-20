// tests/Gordian.Engine.Tests/Ui/LobbyIdleReconnectTests.cs
using System;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Lobby;
using Gordian.Engine.Ui.Lobby;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// #1401: a character select screen left alone past the server's 300 s still plays, deletes and reports, driven through
    /// the screen's own keys over a real <see cref="LobbySession"/> on a loopback retail lobby with its own clock.
    /// </summary>
    public class LobbyIdleReconnectTests
    {
        private static void WaitIdle(LobbyController lobby) => LobbyControllerTests.WaitIdle(lobby);

        [Theory]
        [InlineData("title menu")]
        [InlineData("licence page")]
        [InlineData("character list")]
        public async Task LeftIdle_OnAnyScreen_ACharacterStillGoesToTheMap(string leftOn)
        {
            await using var server = new FakeRetailLobby();
            await using var session = await server.ConnectAsync();
            var lobby = new LobbyController(session, null, null, showLicence: leftOn == "licence page");
            MapSessionTicket? ticket = null;
            string? closed = null;
            lobby.CharacterSelected += t => ticket = t;
            lobby.Closed += reason => closed = reason ?? "left";
            if (leftOn == "character list") lobby.HandleInput(LobbyInput.Confirm);

            server.Advance(TimeSpan.FromMinutes(20));

            if (leftOn == "licence page") lobby.HandleInput(LobbyInput.Confirm); // Accept
            if (leftOn != "character list") lobby.HandleInput(LobbyInput.Confirm); // Select Character
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);

            Assert.Equal("Testchar", ticket?.CharacterName);
            Assert.Null(closed);
            Assert.Equal(LobbyScreen.Entering, lobby.Screen);
            Assert.Equal(2, server.Connections.Length);
        }

        [Fact]
        public async Task TheCharacterWentAwayWhileIdle_TheScreenSaysSoAndStays()
        {
            await using var server = new FakeRetailLobby();
            await using var session = await server.ConnectAsync();
            var lobby = new LobbyController(session, null, null, showLicence: false);
            lobby.HandleInput(LobbyInput.Confirm);
            server.Characters[0] = server.Characters[0] with { Id = 0x000C1234, Name = "Other" };
            server.Advance(TimeSpan.FromMinutes(20));

            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);

            Assert.Contains("Testchar is no longer on", string.Join(" ", lobby.Prompt!.Lines));
            Assert.All(lobby.Prompt.Lines, line => Assert.True(line.Length <= LobbyController.MessageLineLength));
            Assert.Equal(0, server.Count(0x07));
            lobby.HandleInput(LobbyInput.Confirm); // OK
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            Assert.Equal("Other", lobby.CharacterInSlot(1)?.Name);
        }

        [Fact]
        public async Task TheLobbyCannotBeReached_TheScreenStaysForAnotherTry()
        {
            await using var server = new FakeRetailLobby();
            await using var session = await server.ConnectAsync();
            var lobby = new LobbyController(session, null, null, showLicence: false);
            bool closed = false;
            lobby.Closed += _ => closed = true;
            lobby.HandleInput(LobbyInput.Confirm);
            server.Unreachable = true;
            server.Advance(TimeSpan.FromMinutes(20));

            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            lobby.HandleInput(LobbyInput.Confirm); // OK
            Assert.False(closed);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);

            server.Unreachable = false;
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Equal(LobbyScreen.Entering, lobby.Screen);
        }
    }
}

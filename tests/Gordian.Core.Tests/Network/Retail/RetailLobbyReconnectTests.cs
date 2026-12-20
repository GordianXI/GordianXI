// tests/Gordian.Core.Tests/Network/Retail/RetailLobbyReconnectTests.cs
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.Lobby;
using Gordian.Core.Network.Retail;
using Xunit;
using Fault = Gordian.Tests.Shared.FakeRetailLobby.Fault;

namespace Gordian.Core.Tests.Network.Retail
{
    /// <summary>
    /// #1401: the retail lobby closes a connection 300 s after its last reply, and the next request reconnects with the same
    /// lobby key and 0x26 (docs/network/retail-login.md, "Idle lobby"), against a lobby whose clock the tests move.
    /// </summary>
    public class RetailLobbyReconnectTests
    {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>More than the idle limit passes; the lobby closes and the close reaches the client.</summary>
        private static void LeaveIdle(FakeRetailLobby lobby, LobbySession session, double minutes = 11)
        {
            lobby.Advance(TimeSpan.FromMinutes(minutes));
            Assert.True(SpinWait.SpinUntil(() => !session.LinkIsUp(), TimeSpan.FromSeconds(10)), "the close did not reach the client");
        }

        [Fact]
        public async Task IdlePastTheLimit_SelectReconnectsAsRetailDoes()
        {
            await using var lobby = new FakeRetailLobby();
            int keyRequests = 0;
            await using var session = await lobby.ConnectAsync(() => keyRequests++);
            var character = session.Characters[0];
            LeaveIdle(lobby, session);
            Assert.True(session.IsConnected); // still usable: the next request reconnects

            var ticket = await session.SelectCharacterAsync(character, Ct);

            Assert.Equal("Testchar", ticket.CharacterName);
            Assert.Equal(new byte[] { 0x26, 0x1F, 0x24 }, lobby.Commands(0));
            Assert.Equal(new byte[] { 0x26, 0x1F, 0x24, 0x07 }, lobby.Commands(1));
            // The same key and the same 0x26, byte for byte; only the modifier starts over, from the new 0x05.
            Assert.Equal(1, keyRequests);
            Assert.Equal(lobby.Connections[0][0], lobby.Connections[1][0]);
            uint seed = FakeRetailLobby.SeedOf(1);
            Assert.Equal(PolHashes.LobbySessionHash(FakeRetailLobby.LobbyKey, seed + 1), lobby.Connections[1][1][0x1C..0x2C]);
            Assert.Equal(RetailMapPackets.MapRawKey(FakeRetailLobby.LobbyKey, seed + 5), ticket.BlowfishKey);
            Assert.False(session.IsConnected); // the character is on its way to the map
            await Assert.ThrowsAsync<LobbyRequestException>(() => session.SelectCharacterAsync(character, Ct));
            Assert.Equal(2, lobby.Connections.Length);
        }

        [Fact]
        public async Task IdleUnderTheLimit_KeepsTheConnection()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            lobby.Advance(TimeSpan.FromSeconds(299));
            await session.GetWorldsAsync(Ct);
            lobby.Advance(TimeSpan.FromSeconds(299)); // the limit counts from the last reply
            await session.SelectCharacterAsync(session.Characters[0], Ct);
            Assert.Single(lobby.Connections);
        }

        [Fact]
        public async Task LeftIdleAgainAndAgain_ReconnectsEachTime()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            for (int i = 0; i < 3; i++)
            {
                LeaveIdle(lobby, session, minutes: 45);
                Assert.Equal(2, (await session.RefreshCharactersAsync(Ct)).Count);
            }
            Assert.Equal(4, lobby.Connections.Length);
        }

        [Theory]
        [InlineData(0x07)]
        [InlineData(0x24)]
        [InlineData(0x1F)]
        [InlineData(0x22)]
        public async Task ClosedBetweenTheCheckAndTheRequest_AsksOnceMore(byte command)
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            lobby.FailNext(command, Fault.CloseBeforeActing);
            switch (command)
            {
                case 0x07: Assert.Equal("Testchar", (await session.SelectCharacterAsync(session.Characters[0], Ct)).CharacterName); break;
                case 0x24: Assert.Single(await session.GetWorldsAsync(Ct)); break;
                case 0x1F: Assert.Equal(2, (await session.RefreshCharactersAsync(Ct)).Count); break;
                case 0x22: await session.CheckNameAsync(session.Characters[1], "Newchar", "Shiva", Ct); break;
            }
            Assert.Equal(2, lobby.Connections.Length);
            Assert.Equal(command, lobby.Commands(1)[^1]);
        }

        [Fact]
        public async Task AServerThatKeepsClosing_IsNotAskedForever()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            lobby.Unreachable = true;
            lobby.FailNext(0x07, Fault.CloseBeforeActing);
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => session.SelectCharacterAsync(session.Characters[0], Ct));
            Assert.False(ex.IsServerError);
            Assert.Null(ex.PlayerMessage); // the usual "connection lost" text
            Assert.Equal(1, lobby.Count(0x07));

            // The screen stays, and works again once the lobby can be reached.
            Assert.True(session.IsConnected);
            lobby.Unreachable = false;
            Assert.Equal("Testchar", (await session.SelectCharacterAsync(session.Characters[0], Ct)).CharacterName);
        }

        [Fact]
        public async Task ASelectionWithNoAnswerInTime_IsNotSentAgain()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync(timeout: TimeSpan.FromSeconds(1));
            lobby.FailNext(0x07, Fault.Silence);
            await Assert.ThrowsAsync<LobbyRequestException>(() => session.SelectCharacterAsync(session.Characters[0], Ct));
            Assert.Equal(1, lobby.Count(0x07));
        }

        public enum Change { Create, Delete, Rename }

        private static Task RunChange(LobbySession session, Change change) => change switch
        {
            Change.Create => session.CreateCharacterAsync(session.Characters[1], new LobbyCharacterCreation("Newchar", 1, 0, 0, 1, 0, 0), Ct),
            Change.Delete => session.DeleteCharacterAsync(session.Characters[0], Ct),
            _ => session.RenameAndSelectAsync(session.Characters[0], "Renamed", Ct),
        };

        private static byte CommandOf(Change change) => change switch { Change.Create => 0x21, Change.Delete => 0x14, _ => 0x28 };

        private static FakeRetailLobby LobbyFor(Change change)
        {
            var lobby = new FakeRetailLobby();
            if (change == Change.Rename) lobby.Characters[0] = lobby.Characters[0] with { Rename = true };
            return lobby;
        }

        [Theory]
        [InlineData(Change.Create)]
        [InlineData(Change.Delete)]
        [InlineData(Change.Rename)]
        public async Task IdlePastTheLimit_AChangeGoesOnceOnTheNewConnection(Change change)
        {
            await using var lobby = LobbyFor(change);
            await using var session = await lobby.ConnectAsync();
            LeaveIdle(lobby, session);
            await RunChange(session, change);
            Assert.Equal(1, lobby.Count(CommandOf(change)));
            Assert.Contains(CommandOf(change), lobby.Commands(1));
        }

        [Theory]
        [InlineData(Change.Create)]
        [InlineData(Change.Delete)]
        [InlineData(Change.Rename)]
        public async Task AChangeWhoseReplyIsLost_IsNeverSentAgain_AndTheNewListConfirmsIt(Change change)
        {
            await using var lobby = LobbyFor(change);
            await using var session = await lobby.ConnectAsync();
            lobby.FailNext(CommandOf(change), Fault.CloseAfterActing);
            await RunChange(session, change);
            Assert.Equal(1, lobby.Count(CommandOf(change)));
            Assert.Equal(change switch { Change.Create => "Newchar", Change.Delete => "", _ => "Renamed" },
                session.Characters[change == Change.Create ? 1 : 0].Name.Trim());
        }

        [Theory]
        [InlineData(Change.Create, false)]
        [InlineData(Change.Delete, false)]
        [InlineData(Change.Rename, false)]
        [InlineData(Change.Delete, true)]
        public async Task AChangeThatNeverHappened_IsNeverSentAgain_AndThePlayerIsTold(Change change, bool silent)
        {
            await using var lobby = LobbyFor(change);
            await using var session = await lobby.ConnectAsync(timeout: TimeSpan.FromSeconds(silent ? 1 : 10));
            lobby.FailNext(CommandOf(change), silent ? Fault.Silence : Fault.CloseBeforeActing);
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => RunChange(session, change));
            Assert.Contains("Check the character list", ex.PlayerMessage);
            Assert.Equal(1, lobby.Count(CommandOf(change)));
            Assert.Equal(0, lobby.Count(0x07)); // a rename that did not happen selects nobody
            Assert.Equal("Testchar", lobby.Characters[0].Name);

            // The player's own second try goes through.
            Assert.True(session.IsConnected);
            await RunChange(session, change);
            Assert.Equal(2, lobby.Count(CommandOf(change)));
        }

        [Fact]
        public async Task TheListMovedWhileIdle_TheRequestStillReachesThePickedCharacter()
        {
            await using var lobby = new FakeRetailLobby();
            lobby.Characters[1] = new FakeRetailLobby.Character(0x016B6985, 0x000A0002, "Second");
            await using var session = await lobby.ConnectAsync();
            var picked = session.Characters[1];
            // The first character is gone from the account and the second has a new name: another slot, the same character.
            lobby.Characters.RemoveAt(0);
            lobby.Characters[0] = lobby.Characters[0] with { Name = "Moved" };
            LeaveIdle(lobby, session);
            var ticket = await session.SelectCharacterAsync(picked, Ct);
            Assert.Equal((0x000A0002u, "Moved"), (ticket.CharacterId, ticket.CharacterName));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ThePickedCharacterIsGone_NobodyElseIsSelectedOrDeleted(bool delete)
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            var picked = session.Characters[0];
            // The content id now holds another character.
            lobby.Characters[0] = lobby.Characters[0] with { Id = 0x000C1234, Name = "Other" };
            LeaveIdle(lobby, session);
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() =>
                delete ? session.DeleteCharacterAsync(picked, Ct) : session.SelectCharacterAsync(picked, Ct));
            Assert.Contains("Testchar is no longer on it", ex.PlayerMessage);
            Assert.Equal(0, lobby.Count(0x07) + lobby.Count(0x14));
            Assert.Equal("Other", session.Characters[0].Name); // the screen shows the new list
            Assert.True(session.IsConnected);
        }

        [Fact]
        public async Task ARenamedCharacter_IsNotDeletedUnderItsOldName()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            var picked = session.Characters[0];
            lobby.Characters[0] = lobby.Characters[0] with { Name = "Newname" };
            LeaveIdle(lobby, session);
            await Assert.ThrowsAsync<LobbyRequestException>(() => session.DeleteCharacterAsync(picked, Ct));
            Assert.Equal(0, lobby.Count(0x14));
        }

        [Fact]
        public async Task TheLobbyRefusesTheReconnect_TheScreenIsDone()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await lobby.ConnectAsync();
            LeaveIdle(lobby, session);
            lobby.RefuseLogin = LobbyErrorCode.CommunicationError;
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => session.SelectCharacterAsync(session.Characters[0], Ct));
            Assert.Equal(LobbyErrorCode.CommunicationError, ex.ErrorCode);
            Assert.False(session.IsConnected); // only a new PlayOnline login helps
        }
    }
}

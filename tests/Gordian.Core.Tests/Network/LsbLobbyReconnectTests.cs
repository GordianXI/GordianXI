// tests/Gordian.Core.Tests/Network/LsbLobbyReconnectTests.cs
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Lobby;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// #1401 on LandSandBoat: the session hash lives while the data or the view channel is open, so one lost channel is
    /// opened again with it, and only losing both needs a new login (src/login <c>handle_error</c>).
    /// </summary>
    public class LsbLobbyReconnectTests
    {
        private static readonly byte[] Hash = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        private static readonly byte[] NewHash = Enumerable.Range(101, 16).Select(i => (byte)i).ToArray();
        private const uint Account = 1000;

        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        private static FakeLsbLobbyServer Server(X509Certificate2? certificate = null, uint account = Account)
        {
            var server = new FakeLsbLobbyServer(account, Hash, certificate) { CounterKeys = true };
            server.Characters.Add(new FakeLsbLobbyServer.Character { Id = 21828, Name = "Knot", Race = 2, Face = 5, Job = 4, Nation = 1 });
            server.Characters.Add(new FakeLsbLobbyServer.Character { Id = 21900, Name = "Blm", Race = 7, Face = 14, Job = 6 });
            return server;
        }

        private static Task<LobbySession> Connect(FakeLsbLobbyServer server, Func<LsbAuthentication>? renew = null, X509Certificate2? certificate = null) =>
            new LsbLoginClient().OpenLobbyAsync("127.0.0.1", server.DataPort, server.ViewPort, Account, Hash, ct: Ct,
                lobbyServerKey: certificate == null ? null : LsbLobbyTls.KeyFingerprint(certificate),
                renewLogin: renew == null ? null : _ => Task.FromResult(renew()));

        private static LsbAuthentication NewLogin(FakeLsbLobbyServer server) =>
            new(Account, server.IssueSession(NewHash), (2, 2, 0), string.Empty, LobbyUsesTls: false);

        /// <summary>The server closes the channels, and the close reaches the client.</summary>
        private static void Close(FakeLsbLobbyServer server, LobbySession lobby, bool view, bool data)
        {
            server.CloseChannels(view, data);
            Assert.True(SpinWait.SpinUntil(() => (!view || !lobby.LinkIsUp()) && (!data || !lobby.Handoff.IsConnected), TimeSpan.FromSeconds(10)),
                "the close did not reach the client");
        }

        private static void AssertKeyMatches(FakeLsbLobbyServer server, MapSessionTicket ticket) =>
            Assert.Equal(server.StoredKey, ticket.KeyCandidates[0].Key);

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public async Task OneChannelLost_IsOpenedAgainWithTheSameHash(bool view, bool data)
        {
            using var server = Server();
            int logins = 0;
            await using var lobby = await Connect(server, () => { logins++; return NewLogin(server); });
            Close(server, lobby, view, data);

            var ticket = await lobby.SelectCharacterAsync(lobby.Characters[1], Ct);

            Assert.Equal("Blm", ticket.CharacterName);
            Assert.Equal(0, logins);
            Assert.Equal(Hash, ticket.SessionHash);
            AssertKeyMatches(server, ticket);
            Assert.Equal(2, server.ViewCommands.Count(c => c == 0x26));
        }

        [Fact]
        public async Task BothChannelsLost_LogsInAgain()
        {
            using var server = Server();
            int logins = 0;
            await using var lobby = await Connect(server, () => { logins++; return NewLogin(server); });
            Close(server, lobby, view: true, data: true);
            Assert.True(lobby.IsConnected);

            var ticket = await lobby.SelectCharacterAsync(lobby.Characters[0], Ct);

            Assert.Equal(1, logins);
            Assert.Equal(NewHash, ticket.SessionHash);
            AssertKeyMatches(server, ticket);
        }

        [Fact]
        public async Task BothChannelsLost_WithNoWayToLogIn_SaysSo()
        {
            using var server = Server();
            await using var lobby = await Connect(server);
            Close(server, lobby, view: true, data: true);
            Assert.False(lobby.IsConnected);
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => lobby.SelectCharacterAsync(lobby.Characters[0], Ct));
            Assert.Contains("log in again", ex.Message);
        }

        [Fact]
        public async Task AForgottenHash_FallsBackToANewLogin()
        {
            using var server = Server();
            int logins = 0;
            await using var lobby = await Connect(server, () => { logins++; return NewLogin(server); });
            lobby.OldLoginWait = TimeSpan.FromMilliseconds(300);
            server.ForgetSession(); // the data channel is open, but the server answers the old hash no more
            Close(server, lobby, view: true, data: false);
            var ticket = await lobby.SelectCharacterAsync(lobby.Characters[0], Ct);
            Assert.Equal(1, logins);
            Assert.Equal(NewHash, ticket.SessionHash);
        }

        [Fact]
        public async Task ANeededCode_ReachesThePlayer_AndTheScreenStays()
        {
            using var server = Server();
            bool codeGiven = false;
            await using var lobby = await Connect(server, () => codeGiven ? NewLogin(server) : throw LobbyRequestException.NewCodeNeeded());
            Close(server, lobby, view: true, data: true);

            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => lobby.SelectCharacterAsync(lobby.Characters[0], Ct));
            Assert.Contains("one-time code", ex.PlayerMessage);
            Assert.True(lobby.IsConnected);
            Assert.Equal(2, lobby.Characters.Count(c => !c.IsEmpty)); // the list stays on the screen

            codeGiven = true;
            Assert.Equal("Knot", (await lobby.SelectCharacterAsync(lobby.Characters[0], Ct)).CharacterName);
        }

        [Fact]
        public async Task ARefusedLogin_TellsThePlayerWhy()
        {
            using var server = Server();
            await using var lobby = await Connect(server, () => throw new InvalidOperationException("The server refused the login (result 2)."));
            Close(server, lobby, view: true, data: true);
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => lobby.GetWorldsAsync(Ct));
            Assert.Contains("refused the login", ex.PlayerMessage);
            Assert.True(lobby.IsConnected);
        }

        [Theory]
        [InlineData(false, 4)]
        [InlineData(true, 0)]
        public async Task TheOldKeyAccounting_GoesWithTheHash(bool bothLost, int increment)
        {
            // Servers before the key counter: a deletion raises the key by 4 for as long as the server holds the session.
            using var server = Server();
            server.CounterKeys = false;
            await using var lobby = await Connect(server, () => NewLogin(server));
            await lobby.DeleteCharacterAsync(lobby.Characters[0], Ct);
            Close(server, lobby, view: true, data: bothLost);
            var ticket = await lobby.SelectCharacterAsync(lobby.Characters[0], Ct);
            Assert.Equal(0x58 + increment, ticket.BlowfishKey[16]);
            Assert.Equal(server.StoredKey, ticket.BlowfishKey);
        }

        [Fact]
        public async Task LoginToLobby_ReconnectsWithANewCode_NeverTheUsedOne()
        {
            using var server = Server(account: 7);
            int issued = 0;
            using var auth = new LsbSessionKeysTests.FakeAuthServer(3, 0)
            {
                IssueSession = () => server.IssueSession(issued++ == 0 ? Hash : NewHash),
            };
            var client = new LsbLoginClient
            {
                CertificateStore = ServerCertificateTrustTests.ScratchStore(),
                ConfirmServerCertificate = (_, _) => Task.FromResult(true),
            };
            string? typed = null;
            await using var lobby = await client.LoginToLobbyAsync("127.0.0.1", "user", "pass", "111111", auth.Port, server.DataPort, server.ViewPort, Ct,
                LsbLobbyTransport.Plain, reconnectCode: _ => typed != null ? Task.FromResult(typed) : throw LobbyRequestException.NewCodeNeeded());
            Close(server, lobby, view: true, data: true);

            await Assert.ThrowsAsync<LobbyRequestException>(() => lobby.SelectCharacterAsync(lobby.Characters[0], Ct));
            Assert.Equal(new[] { "111111" }, auth.Codes.ToArray());
            typed = "222222";
            Assert.Equal("Knot", (await lobby.SelectCharacterAsync(lobby.Characters[0], Ct)).CharacterName);
            Assert.Equal(new[] { "111111", "222222" }, auth.Codes.ToArray());
        }

        [Fact]
        public async Task Tls_AnOpenLobbyIsNotTakenForClosed_AndAClosedOneReconnects()
        {
            Assert.SkipWhen(OperatingSystem.IsMacOS(), "The stand-in server needs TLS 1.3, which .NET cannot serve on macOS.");
            using var rsa = RSA.Create(2048);
            using var ephemeral = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            using var certificate = X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
            using var server = Server(certificate);
            await using var lobby = await Connect(server, certificate: certificate);
            for (int i = 0; i < 3; i++) await lobby.GetWorldsAsync(Ct);
            Assert.Equal(1, server.ViewCommands.Count(c => c == 0x26));

            Close(server, lobby, view: true, data: false);
            Assert.Equal("Knot", (await lobby.SelectCharacterAsync(lobby.Characters[0], Ct)).CharacterName);
            Assert.Equal(2, server.ViewCommands.Count(c => c == 0x26));
        }
    }
}

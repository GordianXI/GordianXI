// tests/Gordian.Core.Tests/Network/Retail/RetailLobbySessionTests.cs
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Network.Lobby;
using Gordian.Core.Network.Retail;
using Xunit;

namespace Gordian.Core.Tests.Network.Retail
{
    /// <summary>The lobby session with the PlayOnline handoff against a loopback lobby that answers as spec v2.1.19 section 4.5 describes.</summary>
    public class RetailLobbySessionTests
    {
        private const uint Seed = FakeRetailLobby.Seed;
        private const uint ContentId = 0x016B6984;
        private const uint CharacterId = 0x000A915E; // the slot's id: low 16 bits 0x915E, byte 11 0x0A
        private static readonly byte[] LobbyKey = FakeRetailLobby.LobbyKey;
        private static readonly byte[] K8 = Convert.FromHexString("B96C1B71F21C375A");
        private static readonly byte[] Routing = Convert.FromHexString("50C30A0200C0");
        private static readonly RetailLobbyLogin Login = FakeRetailLobby.Login;

        [Fact]
        public async Task Login_SendsTheAuthCodeAndReadsTheCharacterAndWorldLists()
        {
            await using var lobby = new FakeRetailLobby();
            int keyRequests = 0;
            await using var session = await Connect(lobby, () => keyRequests++);

            Assert.Equal(1, keyRequests);
            Assert.Equal(2, session.Characters.Count);
            Assert.Equal("Testchar", session.Characters[0].Name);
            Assert.Equal(CharacterId, session.Characters[0].ServerId);
            Assert.True(session.Characters[1].IsEmpty);
            Assert.Single(session.Worlds);
            Assert.Equal(1u, session.ServerExpansions);

            byte[] login = lobby.Received[0];
            Assert.Equal(0x26, login[8]);
            byte[] authField = PolAuthCode.Generate(LobbyKey, Login.GreetingTimestamp, K8, Routing).Concat(new byte[12]).ToArray();
            Assert.Equal(authField, login[0x34..0x74]);
            Assert.Equal("30261102_0", Encoding.ASCII.GetString(login, 0x74, 10));

            // Each hashed request takes the next modifier: 0x1F M0+1, 0x24 M0+3.
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 1), lobby.Received[1][0x1C..0x2C]);
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 3), lobby.Received[2][0x1C..0x2C]);
            Assert.True(session.IsConnected);
        }

        [Fact]
        public async Task Select_ARefusalKeepsTheLobby_AndTheRetryTakesTheNextModifier()
        {
            await using var lobby = new FakeRetailLobby { RefuseFirstSelect = 307 };
            await using var session = await Connect(lobby);
            var character = session.Characters[0];

            var refused = await Assert.ThrowsAsync<LobbyRequestException>(() => session.SelectCharacterAsync(character));
            Assert.Equal(307, refused.ErrorCode);
            Assert.True(session.IsConnected);

            var ticket = await session.SelectCharacterAsync(character);

            byte[] first = lobby.Received[3], second = lobby.Received[4];
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 5), first[0x34..0x44]);
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 7), second[0x34..0x44]);
            Assert.Equal(0x915Eu, BinaryPrimitives.ReadUInt32LittleEndian(second.AsSpan(0x20)));
            Assert.Equal(LobbyClientPackets.SelectionDigest(lobby.Received[0].AsSpan(0x34, 64), second.AsSpan(0x34, 16), Login.ClientChecksum, ContentId),
                second[0x48..0x58]);

            // The ticket: the map server, the raw map key (modifier + 4) and the first datagram's builder.
            Assert.Equal("127.0.0.1", ticket.ZoneIp);
            Assert.Equal(54240, ticket.ZonePort);
            Assert.Equal("127.0.0.2", ticket.SearchIp);
            Assert.Equal(54002, ticket.SearchPort);
            Assert.Equal(CharacterId, ticket.CharacterId);
            Assert.Equal("Shiva", ticket.WorldName);
            Assert.Equal(1u, ticket.ServerExpansions);
            Assert.Equal(RetailMapPackets.MapRawKey(LobbyKey, Seed + 7), ticket.BlowfishKey);
            Assert.Equal(RetailMapPackets.BuildFirstDatagram(CharacterId, RetailMapPackets.MapKey(LobbyKey, Seed + 7)), ticket.LoginDatagramBuilder!(0));
            // A zone change adds 2 to the map key's counter, and the next first datagram's ticket follows it.
            byte[] afterZone = ticket.LoginDatagramBuilder!(1);
            Assert.Equal(RetailMapPackets.Ticket(RetailMapPackets.MapKey(LobbyKey, Seed + 9)),
                afterZone[(RetailMapPackets.TransportHeaderSize + 0x40)..(RetailMapPackets.TransportHeaderSize + 0x50)]);
            // The 0x00A after a zone change says the client was in the map already (+0x06 = 1); the first one does not.
            Assert.Equal(0, ticket.LoginDatagramBuilder!(0)[RetailMapPackets.TransportHeaderSize + 6]);
            Assert.Equal(1, afterZone[RetailMapPackets.TransportHeaderSize + 6]);

            Assert.False(session.IsConnected); // the server closes after 0x0B
        }

        [Fact]
        public async Task Login_ARefusedLoginThrowsItsCode()
        {
            await using var lobby = new FakeRetailLobby { RefuseLogin = 331 };
            var ex = await Assert.ThrowsAsync<LobbyRequestException>(() => Connect(lobby));
            Assert.Equal(331, ex.ErrorCode);
        }

        [Fact]
        public async Task CreateCharacter_ChecksTheNameCreatesAndRefreshes()
        {
            await using var lobby = new FakeRetailLobby();
            await using var session = await Connect(lobby);
            var creation = new LobbyCharacterCreation("Newchar", Race: 1, Face: 0, Hair: 0, MainJob: 1, Size: 0, Nation: 0);

            await session.CreateCharacterAsync(session.Characters[1], creation);

            byte[] check = lobby.Received[3], create = lobby.Received[4], refresh = lobby.Received[5];
            Assert.Equal(0x22, check[8]);
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 5), check[0x30..0x40]);
            Assert.Equal(0, check[0x50]);
            Assert.All(check[0x51..0x5F], b => Assert.Equal(0xFF, b));
            Assert.Equal(0, check[0x5F]);
            Assert.Equal(0x21, create[8]);
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 7), create[0x20..0x30]);
            Assert.Equal(0x1F, refresh[8]);
            Assert.Equal(PolHashes.LobbySessionHash(LobbyKey, Seed + 9), refresh[0x1C..0x2C]);
        }

        // The same LobbySession LandSandBoat uses, with the pol.exe side.
        private static Task<LobbySession> Connect(FakeRetailLobby lobby, Action? keyRequested = null) => lobby.ConnectAsync(keyRequested);
    }
}

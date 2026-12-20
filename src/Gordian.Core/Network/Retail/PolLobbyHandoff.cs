// src/Gordian.Core/Network/Retail/PolLobbyHandoff.cs
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Lobby;

namespace Gordian.Core.Network.Retail
{
    /// <summary>
    /// What the retail login needs from the PlayOnline login for the lobby: the Core session's greeting time, K8 and
    /// routing token (the AuthCode's inputs), the installed client version (patch.cfg) and FFXiMain.dll's checksum.
    /// </summary>
    public sealed record RetailLobbyLogin(uint GreetingTimestamp, byte[] SessionKey8, byte[] RoutingToken, string ClientVersion, uint ClientChecksum);

    /// <summary>
    /// The pol.exe side of a retail lobby (<c>ffxi00.pol.com:54001</c>): the lobby key from the assigned <c>:51220</c>
    /// server (requested once the lobby connection is open, as retail does), the AuthCode token, the install values, the
    /// packet MD5 left in the header's +0x0C, and the map key for the ticket. Retail has no data channel.
    /// <para>
    /// Protocol referenced from the GordianXI retail login spec, docs/network/retail-login-spec.md v2.1.19, sections 4.5,
    /// 4.6, 5.5 and 5.6 (test vectors 5, 8, 11 and 13).
    /// </para>
    /// </summary>
    public sealed class PolLobbyHandoff : ILobbyHandoff
    {
        public const string Host = "ffxi00.pol.com";
        public const int Port = 54001;

        private readonly RetailLobbyLogin _login;
        private readonly Func<CancellationToken, Task<byte[]>> _lobbyKey;
        private readonly Func<bool>? _takeMapLogin;
        private byte[]? _key;

        /// <param name="lobbyKey">Fetches the 16-byte lobby session key (the <c>:51220</c> service 0 request).</param>
        /// <param name="takeMapLogin">
        /// Called once per character selection that goes to the map; returns whether the account was already in the map
        /// during this PlayOnline session (a Log Out back to character select). Its 0x00A then carries 1 at +0x06
        /// (<see cref="RetailMapPackets.BuildFirstDatagram"/>).
        /// </param>
        public PolLobbyHandoff(RetailLobbyLogin login, Func<CancellationToken, Task<byte[]>> lobbyKey, Func<bool>? takeMapLogin = null)
        {
            _login = login ?? throw new ArgumentNullException(nameof(login));
            _lobbyKey = lobbyKey ?? throw new ArgumentNullException(nameof(lobbyKey));
            _takeMapLogin = takeMapLogin;
        }

        public string Name => "PlayOnline";

        /// <summary>There is no connection of its own to lose: the Core session is the account session's.</summary>
        public bool IsConnected => true;

        /// <summary>A reconnect needs no new login (see <see cref="ReopenAsync"/>); once the lobby refuses it, only a new PlayOnline login helps.</summary>
        public bool CanRenewLogin => false;

        public byte[] LobbyKey => _key ?? throw new InvalidOperationException("The lobby key has not been fetched yet.");

        public string ClientVersion => _login.ClientVersion;

        public uint ClientChecksum => _login.ClientChecksum;

        public async Task OpenAsync(CancellationToken ct)
        {
            byte[] key = await _lobbyKey(ct).ConfigureAwait(false);
            if (key.Length != 16) throw new RetailLoginException("lobby", "The lobby session key is not 16 bytes.");
            _key = key;
        }

        /// <summary>
        /// Nothing to do: retail reconnects with the lobby key it has, so the new 0x26 is byte for byte the first one
        /// (maintainer captures, 2026-12-18 and 2026-12-19, docs/network/retail-login.md, "Idle lobby"). A Log Out opens a
        /// new lobby with a new handoff, which fetches a fresh key.
        /// </summary>
        public Task ReopenAsync(CancellationToken ct) => Task.CompletedTask;

        public Task RenewLoginAsync(CancellationToken ct) => throw new NotSupportedException("A retail lobby reconnects with the key it has.");

        /// <summary>The AuthCode token for 0x26 (spec section 4.5.2): from the lobby key, the greeting's server time and K8.</summary>
        public byte[] CreateAuthCode()
        {
            return PolAuthCode.Generate(LobbyKey, _login.GreetingTimestamp, _login.SessionKey8, _login.RoutingToken);
        }

        /// <summary>The client's packet MD5 stays in the header (the packet writers seal every request).</summary>
        public void PrepareRequest(Span<byte> packet) => LobbyClientPackets.Seal(packet);

        public void OnReply(ReadOnlySpan<byte> packet)
        {
            if (!LobbyClientPackets.Verify(packet))
                Diagnostics.GordianLog.Warn(Diagnostics.LogCategories.RetailLogin, $"Lobby packet 0x{packet[8]:X2} failed its MD5 check.");
        }

        public Task BeforeCharacterListAsync(Func<CancellationToken, Task> resend, CancellationToken ct) => Task.CompletedTask;

        public Task AfterSelectRequestAsync(LobbyCharacter character, CancellationToken ct) => Task.CompletedTask;

        public Task OnCharacterChangedAsync(LobbyCharacterChange change, CancellationToken ct) => Task.CompletedTask;

        public void OnRefused(byte command, int code) { }

        /// <summary>
        /// The ticket: the map server from 0x0B (first octet first), the 20-byte raw map key (the map session MD5s it), and a
        /// builder for the first map datagram whose <c>UniqueNo</c> is 0x0B's +0x20 and whose ticket follows the key across
        /// zone changes (+2 each, spec section 5.6). The search server is the one 0x0B names.
        /// </summary>
        public MapSessionTicket CreateTicket(LobbyCharacter character, in LobbyNextLogin next, uint selectModifier)
        {
            byte[] lobbyKey = LobbyKey;
            uint uniqueNo = next.ServerId;
            bool returningToMap = _takeMapLogin?.Invoke() ?? false;
            return new MapSessionTicket
            {
                CharacterId = character.ServerId,
                CharacterName = next.Name.Length > 0 ? next.Name : character.Name,
                WorldName = character.WorldName,
                ZoneIp = new IPAddress(next.ServerAddress).ToString(),
                ZonePort = (int)next.ServerPort,
                BlowfishKey = RetailMapPackets.MapRawKey(lobbyKey, selectModifier),
                LoginDatagramBuilder = zoneChanges => RetailMapPackets.BuildFirstDatagram(uniqueNo,
                    RetailMapPackets.MapKey(lobbyKey, unchecked(selectModifier + 2u * (uint)zoneChanges)),
                    returningToMap: returningToMap || zoneChanges > 0),
                SearchIp = next.CacheAddress != 0 ? new IPAddress(next.CacheAddress).ToString() : null,
                SearchPort = (int)next.CachePort,
                RetailMapProtocol = true,
                RetailClientAddress = RetailMapPackets.ClientAddressFromRoutingToken(_login.RoutingToken),
            };
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

// src/Gordian.Core/Network/Lobby/LobbySession.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Retail;

namespace Gordian.Core.Network.Lobby
{
    /// <summary>
    /// The lobby operations a character select screen drives: the character list, the world list, creation, deletion,
    /// renaming and selection. <see cref="LobbySession"/> implements it for retail and LandSandBoat; tests fake it.
    /// </summary>
    public interface ILobbyBackend : IAsyncDisposable
    {
        /// <summary>Every content id of the account (free slots included), in list order.</summary>
        IReadOnlyList<LobbyCharacter> Characters { get; }

        /// <summary>
        /// Whether the lobby can still be used: connected, or able to reconnect when the next request needs it (#1401). False
        /// once a character went to the map, or when only a new login helps.
        /// </summary>
        bool IsConnected { get; }

        /// <summary>
        /// The account's expansions as the server reported them (S2C 0x05 <c>excode_server</c>: bit 1 Rise of the Zilart
        /// through bit 11 Seekers of Adoulin, LandSandBoat's <c>EXPANSION_DISPLAY</c>), or null when not known. The title
        /// menu dims the banners of the ones the account lacks.
        /// </summary>
        uint? AccountExpansions => null;

        /// <summary>
        /// The account's features as the server reported them (S2C 0x05 <c>excode_server2</c>), or null when not known. Bits
        /// 2-7 are the Mog Wardrobes 3-8 (LandSandBoat's <c>FEATURE_DISPLAY</c>: <c>login.MOG_WARDROBE_3</c> ... <c>_8</c>),
        /// whose icons the title menu draws (#921); bit 0 is LandSandBoat's secure token flag.
        /// </summary>
        uint? AccountFeatures => null;

        Task<IReadOnlyList<LobbyCharacter>> RefreshCharactersAsync(CancellationToken ct = default);
        Task<IReadOnlyList<LobbyWorld>> GetWorldsAsync(CancellationToken ct = default);
        Task CheckNameAsync(LobbyCharacter freeSlot, string name, string worldName, CancellationToken ct = default);
        Task CreateCharacterAsync(LobbyCharacter freeSlot, LobbyCharacterCreation creation, CancellationToken ct = default);
        Task DeleteCharacterAsync(LobbyCharacter character, CancellationToken ct = default);
        Task<MapSessionTicket> RenameAndSelectAsync(LobbyCharacter character, string newName, CancellationToken ct = default);
        Task<MapSessionTicket> SelectCharacterAsync(LobbyCharacter character, CancellationToken ct = default);
    }

    /// <summary>A character change the lobby confirmed (0x03), which some handoffs account for.</summary>
    public enum LobbyCharacterChange
    {
        Created,
        Deleted,
        Renamed,
    }

    /// <summary>
    /// What stands between the legacy client and the lobby: pol.exe on retail (<c>PolLobbyHandoff</c>), xiloader on
    /// LandSandBoat (<c>XiloaderLobbyHandoff</c>). The lobby conversation itself is the same; the handoff supplies the
    /// lobby key, the AuthCode and the install values, fills the header's +0x0C as each request leaves (the packet's
    /// MD5, or xiloader's session hash), runs xiloader's data channel where LandSandBoat needs it, and makes the map
    /// session key for the ticket.
    /// </summary>
    public interface ILobbyHandoff : IAsyncDisposable
    {
        /// <summary>A short name for logs ("PlayOnline", "xiloader").</summary>
        string Name { get; }

        /// <summary>Whether the handoff's own connections are still usable.</summary>
        bool IsConnected { get; }

        /// <summary>The 16-byte lobby session key the request bodies are hashed with (valid after <see cref="OpenAsync"/>).</summary>
        byte[] LobbyKey { get; }

        /// <summary>The client version sent in 0x26.</summary>
        string ClientVersion { get; }

        /// <summary>The FFXiMain.dll checksum in the selection digest.</summary>
        uint ClientChecksum { get; }

        /// <summary>Runs once the lobby connection is open, before 0x26: fetch the lobby key, or open the data channel.</summary>
        Task OpenAsync(CancellationToken ct);

        /// <summary>
        /// Runs in place of <see cref="OpenAsync"/> when a closed lobby reconnects with the login it has: opens the handoff's
        /// own connection again if that closed too.
        /// </summary>
        Task ReopenAsync(CancellationToken ct);

        /// <summary>Whether <see cref="RenewLoginAsync"/> can log in again when the server no longer knows the login.</summary>
        bool CanRenewLogin { get; }

        /// <summary>Closes the handoff's own connection and logs in again, for a server that forgot the login (LandSandBoat).</summary>
        Task RenewLoginAsync(CancellationToken ct);

        /// <summary>The 52-byte AuthCode token for 0x26.</summary>
        byte[] CreateAuthCode();

        /// <summary>Called on every request just before it is sent (and again if it is sent again).</summary>
        void PrepareRequest(Span<byte> packet);

        /// <summary>Called on every reply read.</summary>
        void OnReply(ReadOnlySpan<byte> packet);

        /// <summary>
        /// Runs after the character list request (0x1F) is sent and before the list (0x20) is read. <paramref name="resend"/>
        /// sends the request again.
        /// </summary>
        Task BeforeCharacterListAsync(Func<CancellationToken, Task> resend, CancellationToken ct);

        /// <summary>Runs after the selection (0x07) is sent and before its reply is read.</summary>
        Task AfterSelectRequestAsync(LobbyCharacter character, CancellationToken ct);

        /// <summary>Runs after the lobby confirmed a character change, before the list is read again.</summary>
        Task OnCharacterChangedAsync(LobbyCharacterChange change, CancellationToken ct);

        /// <summary>Called when the lobby refuses a request with 0x04.</summary>
        void OnRefused(byte command, int code);

        /// <summary>The game session's ticket for the selected character, from the 0x0B the lobby sent.</summary>
        MapSessionTicket CreateTicket(LobbyCharacter character, in LobbyNextLogin next, uint selectModifier);
    }

    /// <summary>
    /// A live lobby connection (port 54001), kept open while the player is in the character select screen. It speaks the
    /// lobby as the legacy client (FFXiMain.dll) does, for retail and LandSandBoat alike; the <see cref="ILobbyHandoff"/>
    /// plays the part of pol.exe or xiloader. Requests run one at a time.
    /// <para>
    /// Flow (spec v2.1.19 sections 4.5 and 7.2; LandSandBoat src/login/view_session.cpp): 0x26 -> 0x05 (the key modifier
    /// seed), 0x1F -> 0x20 (characters), 0x24 -> 0x23 (worlds); then on demand 0x22 / 0x21 / 0x14 / 0x28 -> 0x03 (each
    /// change followed by a fresh list), and 0x07 -> 0x0B, after which the server closes the connection. A refusal is 0x04
    /// with an error code and leaves the connection usable, so the screen can retry (3307 on retail: the character is still
    /// logged in). Every request that carries a session hash takes the next modifier (<see cref="LobbyKeyModifier"/>),
    /// refused ones included.
    /// </para>
    /// <para>
    /// Reconnecting (#1401, docs/network/session-and-packets.md "Reconnecting an idle lobby"): retail closes a lobby 300 s
    /// after its last reply, so every request first tests the socket and, when it was closed, connects again, logs in, reads
    /// both lists and then sends itself, as the retail client does when the player next acts. A request that only asks
    /// (lists, name check, selection) is sent once more if the server closes between the test and the request. A creation,
    /// deletion or rename never is: the fresh list shows whether it happened. Characters are looked up in the list as it
    /// is when the request goes, so it cannot reach another character than the one the player picked.
    /// </para>
    /// </summary>
    public sealed class LobbySession : ILobbyBackend, IDisposable
    {
        /// <summary>
        /// How long a reconnect with the old login waits for the answer to 0x26 when the handoff could log in again instead:
        /// LandSandBoat does not answer a session hash it has dropped.
        /// </summary>
        public static readonly TimeSpan DefaultOldLoginWait = TimeSpan.FromSeconds(3);

        /// <summary>See <see cref="DefaultOldLoginWait"/>; tests shorten it.</summary>
        internal TimeSpan OldLoginWait { get; set; } = DefaultOldLoginWait;

        private readonly string _host;
        private readonly int _port;
        private readonly Func<Stream, CancellationToken, Task<Stream>>? _secure;
        private TcpClient? _client;
        private Stream? _stream;
        private readonly ILobbyHandoff _handoff;
        private readonly byte[] _lobbyLoginPacket = new byte[LobbyPackets.LobbyLoginSize];
        private readonly LobbyKeyModifier _modifier = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Action<PacketLogEntry>? _log;
        private List<LobbyCharacter> _characters = new();
        private IReadOnlyList<LobbyWorld> _worlds = Array.Empty<LobbyWorld>();
        private bool _broken;
        /// <summary>A character went to the map, or the lobby refused a reconnect's login: there is nothing to reconnect to.</summary>
        private bool _finished;
        private volatile bool _disposed;

        private LobbySession(string host, int port, ILobbyHandoff handoff, Action<PacketLogEntry>? log, TimeSpan timeout,
            Func<Stream, CancellationToken, Task<Stream>>? secure)
        {
            _host = host;
            _port = port;
            _secure = secure;
            _handoff = handoff;
            _log = log;
            Timeout = timeout;
        }

        /// <summary>How long a reply may take before the request fails.</summary>
        public TimeSpan Timeout { get; }

        /// <summary>The pol.exe or xiloader side of this lobby.</summary>
        public ILobbyHandoff Handoff => _handoff;

        public IReadOnlyList<LobbyCharacter> Characters => _characters;

        /// <summary>The world list the login read.</summary>
        public IReadOnlyList<LobbyWorld> Worlds => _worlds;

        /// <summary>The account's expansions and features from 0x05 (not the installed ones 0x26 reports).</summary>
        public uint ServerExpansions { get; private set; }
        public uint ServerFeatures { get; private set; }

        /// <inheritdoc/>
        public uint? AccountExpansions => _expansionsKnown ? ServerExpansions : null;

        /// <inheritdoc/>
        public uint? AccountFeatures => _expansionsKnown ? ServerFeatures : null;
        private bool _expansionsKnown;

        /// <inheritdoc/>
        public bool IsConnected => !_finished && !_disposed && (LinkIsUp() || _handoff.IsConnected || _handoff.CanRenewLogin);

        /// <summary>
        /// Whether the lobby connection is open, tested on the socket: <see cref="TcpClient.Connected"/> stays true after the
        /// server closes. Between requests the server sends nothing, so an idle socket with something to read was closed
        /// (over TLS a close notice comes first) or is out of step; neither can take a request.
        /// </summary>
        internal bool LinkIsUp()
        {
            if (_broken || _client?.Client is not { } socket) return false;
            try
            {
                return socket.Connected && !socket.Poll(0, SelectMode.SelectRead);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Connects to the lobby, lets the handoff open its side, logs in with 0x26 and reads the character and world
        /// lists. The session owns <paramref name="handoff"/> and disposes it. Throws <see cref="LobbyRequestException"/>
        /// when the lobby refuses the login (a version lock or maintenance answers 0x04). <paramref name="secure"/>, when
        /// given, wraps the connection before anything is sent (LandSandBoat's TLS lobby, <c>LsbLobbyTls</c>) and returns
        /// the stream to use, which owns the one it was given.
        /// </summary>
        public static async Task<LobbySession> ConnectAsync(string host, int port, ILobbyHandoff handoff, Action<PacketLogEntry>? log = null,
            TimeSpan? timeout = null, CancellationToken ct = default, Func<Stream, CancellationToken, Task<Stream>>? secure = null)
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentNullException.ThrowIfNull(handoff);
            var session = new LobbySession(host, port, handoff, log, timeout ?? TimeSpan.FromSeconds(10), secure);
            try
            {
                await session.OpenLinkAsync(ct).ConfigureAwait(false);
                long start = Stopwatch.GetTimestamp();
                await handoff.OpenAsync(ct).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Lobby, $"Lobby handoff ({handoff.Name}) ready in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms.");
                await session.LoginAsync(ct).ConfigureAwait(false);
                return session;
            }
            catch
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>Opens the lobby connection (over TLS where the server needs it).</summary>
        private async Task OpenLinkAsync(CancellationToken ct)
        {
            var client = new TcpClient();
            Stream stream;
            try
            {
                long start = Stopwatch.GetTimestamp();
                await client.ConnectAsync(_host, _port, ct).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Lobby, $"Lobby connected to {client.Client.RemoteEndPoint} in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms.");
                stream = client.GetStream();
                if (_secure != null) stream = await _secure(stream, ct).ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            _client = client;
            _stream = stream;
            _broken = false;
            if (_disposed)
            {
                // Disposed while connecting (the player left the lobby during a reconnect).
                CloseLink();
                throw new ObjectDisposedException(nameof(LobbySession));
            }
        }

        private void CloseLink()
        {
            _broken = true;
            try { _stream?.Dispose(); } catch { }
            _client?.Dispose();
        }

        /// <summary>Reconnects when the server closed the lobby (or the handoff's own connection) since the last request.</summary>
        private async Task EnsureConnectedAsync(CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished) throw ClosedForGood();
            if (LinkIsUp() && _handoff.IsConnected) return;
            GordianLog.Info(LogCategories.Lobby, "The lobby connection was closed since the last request; connecting again.");
            await ReconnectAsync(ct).ConfigureAwait(false);
        }

        private static LobbyRequestException ClosedForGood() =>
            new("reconnect", 0, "The lobby connection was closed; log in again.");

        /// <summary>
        /// A new lobby connection, login and both lists. While the lobby or the handoff's connection is still open the server
        /// holds the login and it is used again, as retail always allows (<see cref="PolLobbyHandoff"/>). When nothing is
        /// open, or the server no longer answers that login, the handoff logs in again if it can. Returns whether it did.
        /// </summary>
        private async Task<bool> ReconnectAsync(CancellationToken ct)
        {
            bool linkUp = LinkIsUp();
            bool loginHeld = linkUp || _handoff.IsConnected;
            if (!loginHeld && !_handoff.CanRenewLogin) throw ClosedForGood();
            try
            {
                if (loginHeld)
                {
                    try
                    {
                        await ReopenAsync(openLink: !linkUp, _handoff.CanRenewLogin ? OldLoginWait : null, ct).ConfigureAwait(false);
                        return false;
                    }
                    catch (Exception ex) when (_handoff.CanRenewLogin && IsConnectionFailure(ex) && !ct.IsCancellationRequested && !_disposed)
                    {
                        GordianLog.Info(LogCategories.Lobby, $"The lobby did not take the old login ({ex.Message}); logging in again.");
                    }
                }
                CloseLink();
                await _handoff.RenewLoginAsync(ct).ConfigureAwait(false);
                await ReopenAsync(openLink: true, null, ct).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                // Whatever is half open is of no use; the next request starts over.
                CloseLink();
                if (ex is LobbyRequestException or ObjectDisposedException || ct.IsCancellationRequested) throw;
                throw new LobbyRequestException("reconnect", 0, $"Could not reconnect to the lobby: {ex.Message}", ex)
                {
                    // A refusal (a wrong one-time code, an untrusted certificate) says why; a network failure is a lost connection.
                    PlayerMessage = IsConnectionFailure(ex) ? null : ex.Message,
                };
            }
        }

        /// <summary>The connections (within <see cref="Timeout"/>), then the login and the lists.</summary>
        private async Task ReopenAsync(bool openLink, TimeSpan? loginWait, CancellationToken ct)
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connect.CancelAfter(Timeout);
                if (openLink)
                {
                    CloseLink();
                    await OpenLinkAsync(connect.Token).ConfigureAwait(false);
                }
                await _handoff.ReopenAsync(connect.Token).ConfigureAwait(false);
            }
            await LoginAsync(ct, loginWait).ConfigureAwait(false);
        }

        private static bool IsConnectionFailure(Exception ex) =>
            ex is IOException or SocketException or TimeoutException or OperationCanceledException or LobbyRequestException { IsServerError: false };

        /// <summary>
        /// Runs a request that changes nothing on the account, reconnecting first when the lobby was closed, and once more
        /// when the server closes instead of answering (it closed between the test and the request).
        /// </summary>
        private async Task<T> AskAsync<T>(Func<Task<T>> request, CancellationToken ct)
        {
            await EnsureConnectedAsync(ct).ConfigureAwait(false);
            try
            {
                return await request().ConfigureAwait(false);
            }
            catch (LobbyRequestException ex) when (ServerClosed(ex) && IsConnected && !ct.IsCancellationRequested)
            {
                GordianLog.Info(LogCategories.Lobby, $"{ex.Message} Connecting again and sending the request once more.");
                await ReconnectAsync(ct).ConfigureAwait(false);
                return await request().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Whether a request failed because the server closed: the request saw it, or it waited on the handoff's channel
        /// while the lobby connection went away. A lobby that only did not answer in time is not asked again.
        /// </summary>
        private bool ServerClosed(LobbyRequestException ex) =>
            ex.ConnectionClosed || (!ex.IsServerError && ex.PlayerMessage == null && !_broken && !LinkIsUp());

        /// <summary>
        /// Sends a creation, deletion or rename, once. When its reply is lost the server may or may not have done it, so it is
        /// never sent again: the list of a new connection says which (<paramref name="applied"/>), and if it did not happen
        /// the player is told and can decide.
        /// </summary>
        private async Task ChangeAsync(string request, LobbyCharacterChange change, Func<Task> send, Func<bool> applied, CancellationToken ct)
        {
            try
            {
                await send().ConfigureAwait(false);
            }
            catch (LobbyRequestException ex) when (!ex.IsServerError && !ct.IsCancellationRequested && !_disposed)
            {
                GordianLog.Warn(LogCategories.Lobby, $"{ex.Message} Reading the character list again to see whether the {request} went through; it is not sent again.");
                bool renewed;
                try
                {
                    // The link may look open after a reply that never came: start over.
                    CloseLink();
                    renewed = await ReconnectAsync(ct).ConfigureAwait(false);
                }
                catch (LobbyRequestException reconnect)
                {
                    throw Unconfirmed(request, reconnect);
                }
                if (!applied()) throw Unconfirmed(request, ex);
                GordianLog.Info(LogCategories.Lobby, $"The {request} went through: the new list shows it.");
                // A renewed login starts the handoff's accounting over.
                if (!renewed) await _handoff.OnCharacterChangedAsync(change, ct).ConfigureAwait(false);
                return;
            }
            await _handoff.OnCharacterChangedAsync(change, ct).ConfigureAwait(false);
        }

        private static LobbyRequestException Unconfirmed(string request, Exception inner) =>
            new(request, 0, $"The lobby connection was lost before the server confirmed the {request} ({inner.Message})", inner)
            {
                PlayerMessage = $"The connection was lost before the server confirmed the {request}. Check the character list before you try again.",
            };

        private static LobbyRequestException ListChanged(string request, string message) =>
            new(request, 0, $"Lobby {request}: {message}") { PlayerMessage = message };

        /// <summary>
        /// The entry of the current list for the character the player picked, which may come from an older list: the same
        /// content id and character id. A content id that now holds another character, or none, is refused.
        /// </summary>
        private LobbyCharacter CurrentCharacter(string request, LobbyCharacter picked)
        {
            foreach (var character in _characters)
            {
                if (!character.IsEmpty && character.ContentId == picked.ContentId && character.ServerId == picked.ServerId) return character;
            }
            throw ListChanged(request, $"The character list has changed: {picked.Name} is no longer on it.");
        }

        /// <summary>The current list's entry for the free content id a new character goes in (LandSandBoat's have no id, so any will do).</summary>
        private LobbyCharacter CurrentFreeSlot(string request, LobbyCharacter picked)
        {
            LobbyCharacter? free = null;
            foreach (var character in _characters)
            {
                if (!character.IsEmpty || character.ContentId != picked.ContentId) continue;
                if (character.Slot == picked.Slot) return character;
                free ??= character;
            }
            return free ?? throw ListChanged(request, "The character list has changed: that content ID is no longer free.");
        }

        private async Task LoginAsync(CancellationToken ct, TimeSpan? replyWait = null)
        {
            LobbyClientPackets.WriteLobbyLogin(_lobbyLoginPacket, _handoff.CreateAuthCode(), _handoff.ClientVersion);
            await SendAsync(_lobbyLoginPacket, "GP_LOBBY_LOGIN", ct).ConfigureAwait(false);
            long sent = Stopwatch.GetTimestamp();
            // The AuthCode (+0x34..+0x73) carries the public address, so only the fields around it are logged.
            GordianLog.Debug(LogCategories.Lobby, $"Lobby login (0x26) sent ({_handoff.Name}): +0x00 {Convert.ToHexString(_lobbyLoginPacket, 0, 0x34)} ... +0x74 {Convert.ToHexString(_lobbyLoginPacket, 0x74, _lobbyLoginPacket.Length - 0x74)}");

            byte[] reply = await ReadAsync("login", ct, replyWait).ConfigureAwait(false);
            byte command = LobbyPackets.ReadCommand(reply);
            GordianLog.Info(LogCategories.Lobby, $"Lobby login answered with 0x{command:X2} ({reply.Length} bytes) after {Stopwatch.GetElapsedTime(sent).TotalMilliseconds:0} ms.");
            if (command == LobbyCommand.ResponseError)
            {
                int code = LobbyPackets.ReadErrorCode(reply);
                GordianLog.Debug(LogCategories.Lobby, $"Lobby error reply: {Convert.ToHexString(reply)}");
                _finished = true;
                throw Broken(new LobbyRequestException("login", code,
                    $"The lobby refused the login: error code {code} ({LobbyErrorCode.Describe(code)}, FFXI-{LobbyErrorCode.DisplayCode(code)})."));
            }
            if (command != LobbyCommand.ResponseKey)
                throw Broken(new LobbyRequestException("login", 0, $"The lobby answered the login with 0x{command:X2} ({reply.Length} bytes) instead of 0x05."));
            (uint seed, uint expansions, uint features) = LobbyPackets.ReadKey(reply);
            _modifier.Seed(seed);
            ServerExpansions = expansions;
            _expansionsKnown = true;
            ServerFeatures = features;
            GordianLog.Info(LogCategories.Lobby, $"Lobby login accepted ({_handoff.Name}; account expansions 0x{expansions:X}, features 0x{features:X}).");

            await ReadCharacterListAsync(ct).ConfigureAwait(false);
            _worlds = await ReadWorldListAsync(ct).ConfigureAwait(false);
        }

        private async Task ReadCharacterListAsync(CancellationToken ct)
        {
            byte[] request = new byte[LobbyPackets.GetCharactersSize];
            LobbyClientPackets.WriteHashOnlyRequest(request, LobbyCommand.RequestGetChr, NextHash());
            await SendAsync(request, "GP_LOBBY_GET_CHR", ct).ConfigureAwait(false);
            await _handoff.BeforeCharacterListAsync(token => SendAsync(request, "GP_LOBBY_GET_CHR", token), ct).ConfigureAwait(false);
            byte[] list = await ExpectAsync("character list", LobbyCommand.RequestGetChr, LobbyCommand.ResponseChrInfo2, ct).ConfigureAwait(false);
            _characters = LobbyPackets.ParseCharacterList(list);
            GordianLog.Info(LogCategories.Lobby, $"Lobby character list: {_characters.Count} content id(s): " +
                string.Join(", ", _characters.Select(c => c.IsEmpty ? $"{c.Slot}=(free)" : $"{c.Slot}={c.Name}")));
        }

        private async Task<IReadOnlyList<LobbyWorld>> ReadWorldListAsync(CancellationToken ct)
        {
            byte[] request = new byte[LobbyPackets.QueryWorldListSize];
            LobbyClientPackets.WriteHashOnlyRequest(request, LobbyCommand.RequestQueryWorldList, NextHash());
            await SendAsync(request, "GP_LOBBY_QUERY_WORLD_LIST", ct).ConfigureAwait(false);
            byte[] reply = await ExpectAsync("world list", LobbyCommand.RequestQueryWorldList, LobbyCommand.ResponseWorldList, ct).ConfigureAwait(false);
            return LobbyPackets.ParseWorldList(reply);
        }

        public async Task<IReadOnlyList<LobbyCharacter>> RefreshCharactersAsync(CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await AskAsync<IReadOnlyList<LobbyCharacter>>(async () =>
                {
                    await ReadCharacterListAsync(ct).ConfigureAwait(false);
                    return _characters;
                }, ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public async Task<IReadOnlyList<LobbyWorld>> GetWorldsAsync(CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await AskAsync(async () => _worlds = await ReadWorldListAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public async Task CheckNameAsync(LobbyCharacter freeSlot, string name, string worldName, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(freeSlot);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await CheckNameUnlockedAsync(freeSlot, name, worldName, ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        private Task<LobbyCharacter> CheckNameUnlockedAsync(LobbyCharacter freeSlot, string name, string worldName, CancellationToken ct) => AskAsync(async () =>
        {
            var slot = CurrentFreeSlot("name check", freeSlot);
            byte[] request = new byte[LobbyPackets.CreateCharacterPreSize];
            LobbyClientPackets.WriteCheckName(request, slot.ContentId, name, worldName, NextHash());
            await SendAsync(request, "GP_LOBBY_CREATE_CHR_PRE", ct).ConfigureAwait(false);
            await ExpectAsync("name check", LobbyCommand.RequestCreateChrPre, LobbyCommand.ResponseOk, ct).ConfigureAwait(false);
            return slot;
        }, ct);

        /// <summary>
        /// The name check (0x22) and the creation (0x21), then the refreshed list (capture #5's order). LandSandBoat drops
        /// the connection when it refuses 0x21 (bad race, size, face or nation), so a refused creation looks like a lost
        /// reply: the list is read again on a new connection and the creation fails when the character is not on it.
        /// </summary>
        public async Task CreateCharacterAsync(LobbyCharacter freeSlot, LobbyCharacterCreation creation, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(freeSlot);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var slot = await CheckNameUnlockedAsync(freeSlot, creation.Name, freeSlot.WorldName, ct).ConfigureAwait(false);
                // Closed right after the check: the creation has not left yet, and a new connection needs the check again.
                if (!LinkIsUp() || !_handoff.IsConnected)
                    slot = await CheckNameUnlockedAsync(freeSlot, creation.Name, freeSlot.WorldName, ct).ConfigureAwait(false);
                await ChangeAsync("character creation", LobbyCharacterChange.Created, async () =>
                {
                    byte[] request = new byte[LobbyPackets.CreateCharacterSize];
                    LobbyClientPackets.WriteCreateCharacter(request, slot.ContentId, creation, NextHash());
                    await SendAsync(request, "GP_LOBBY_CREATE_CHR", ct).ConfigureAwait(false);
                    await ExpectAsync("character creation", LobbyCommand.RequestCreateChr, LobbyCommand.ResponseOk, ct).ConfigureAwait(false);
                }, () => _characters.Exists(c => !c.IsEmpty && string.Equals(c.Name, creation.Name, StringComparison.OrdinalIgnoreCase)), ct).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Lobby, $"Created character '{creation.Name}' (race {creation.Race}, face {creation.CombinedFace}, job {creation.MainJob}, size {creation.Size}, nation {creation.Nation}).");
                await RefreshAfterChangeAsync(ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        /// <summary>Deletes a character (0x14 -> 0x03), then reads the refreshed list.</summary>
        public async Task DeleteCharacterAsync(LobbyCharacter character, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(character);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await EnsureConnectedAsync(ct).ConfigureAwait(false);
                // What cannot be undone also needs the name the player confirmed.
                if (CurrentCharacter("character deletion", character).Name != character.Name)
                    throw ListChanged("character deletion", $"The character list has changed: {character.Name} has another name now.");
                await ChangeAsync("character deletion", LobbyCharacterChange.Deleted, async () =>
                {
                    byte[] request = new byte[LobbyPackets.DeleteCharacterSize];
                    LobbyClientPackets.WriteDeleteCharacter(request, character.ContentId, character.ServerId, NextHash());
                    await SendAsync(request, "GP_LOBBY_DELETE_CHR", ct).ConfigureAwait(false);
                    await ExpectAsync("character deletion", LobbyCommand.RequestDeleteChr, LobbyCommand.ResponseOk, ct).ConfigureAwait(false);
                }, () => !_characters.Exists(c => !c.IsEmpty && c.ContentId == character.ContentId && c.ServerId == character.ServerId), ct).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Lobby, $"Deleted character '{character.Name}' (content id {character.ContentId}).");
                await RefreshAfterChangeAsync(ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        /// <summary>The list after a confirmed change; the list is only asked for, so a close here reconnects.</summary>
        private Task RefreshAfterChangeAsync(CancellationToken ct) => AskAsync(async () =>
        {
            await ReadCharacterListAsync(ct).ConfigureAwait(false);
            return true;
        }, ct);

        /// <summary>Renames a character the server flagged for renaming (0x28 -> 0x03), then selects it under the new name.</summary>
        public async Task<MapSessionTicket> RenameAndSelectAsync(LobbyCharacter character, string newName, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(character);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await EnsureConnectedAsync(ct).ConfigureAwait(false);
                if (!CurrentCharacter("rename", character).RenameRequired)
                    throw ListChanged("rename", $"The character list has changed: {character.Name} no longer needs a new name.");
                await ChangeAsync("rename", LobbyCharacterChange.Renamed, async () =>
                {
                    byte[] request = new byte[LobbyPackets.RenameCharacterSize];
                    LobbyClientPackets.WriteRenameCharacter(request, character.ContentId, character.ServerId, newName, NextHash());
                    await SendAsync(request, "GP_LOBBY_RENAME_CHR", ct).ConfigureAwait(false);
                    await ExpectAsync("rename", LobbyCommand.RequestRenameChr, LobbyCommand.ResponseOk, ct).ConfigureAwait(false);
                }, () => string.Equals(CurrentCharacter("rename", character).Name, newName, StringComparison.OrdinalIgnoreCase), ct).ConfigureAwait(false);
                // The list is not read again before the selection, so it takes the new name here.
                var current = CurrentCharacter("rename", character);
                var renamed = current with { Name = newName, RenameRequired = false };
                _characters = _characters.Select(c => ReferenceEquals(c, current) ? renamed : c).ToList();
                return await SelectUnlockedAsync(renamed, ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public async Task<MapSessionTicket> SelectCharacterAsync(LobbyCharacter character, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(character);
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await SelectUnlockedAsync(character, ct).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        /// <summary>0x07 -> 0x0B; the handoff turns the 0x0B into the game session's ticket.</summary>
        private Task<MapSessionTicket> SelectUnlockedAsync(LobbyCharacter picked, CancellationToken ct) => AskAsync(async () =>
        {
            var character = CurrentCharacter("select", picked);
            if (character.RenameRequired && !picked.RenameRequired)
                throw ListChanged("select", $"The character list has changed: {picked.Name} needs a new name now.");
            // LandSandBoat looks the id and name up together and drops the connection on a mismatch.
            uint selectModifier = _modifier.Take();
            byte[] hash = PolHashes.LobbySessionHash(_handoff.LobbyKey, selectModifier);
            byte[] request = new byte[LobbyPackets.SelectCharacterSize];
            LobbyClientPackets.WriteSelectCharacter(request, character.ContentId, character.ServerId, character.Name, hash,
                LobbyClientPackets.AuthCodeField(_lobbyLoginPacket), _handoff.ClientChecksum);
            GordianLog.Debug(LogCategories.Lobby, $"Selecting '{character.Name}' (content id {character.ContentId}, 0x07)...");
            await SendAsync(request, "GP_LOBBY_CHAR_SELECT", ct).ConfigureAwait(false);
            await _handoff.AfterSelectRequestAsync(character, ct).ConfigureAwait(false);

            byte[] reply = await ExpectAsync("select", LobbyCommand.RequestSelectChr, LobbyCommand.ResponseNextLogin, ct).ConfigureAwait(false);
            if (!LobbyPackets.TryParseNextLogin(reply, out var next))
                throw Broken(new LobbyRequestException("select", 0, $"The lobby's 0x0B was {reply.Length} bytes, too short for a map server handoff."));
            // The server closes the lobby connection after 0x0B.
            _broken = true;
            _finished = true;

            var ticket = _handoff.CreateTicket(character, next, selectModifier);
            ticket.ServerExpansions = ServerExpansions;
            GordianLog.Info(LogCategories.Lobby, $"Character '{ticket.CharacterName}' selected (content id {character.ContentId}): map server {ticket.ZoneIp}:{ticket.ZonePort}.");
            return ticket;
        }, ct);

        private byte[] NextHash() => PolHashes.LobbySessionHash(_handoff.LobbyKey, _modifier.Take());

        /// <summary>Reads a reply: the expected command, or a refusal (0x04) thrown with its code; the connection stays usable after a refusal.</summary>
        private async Task<byte[]> ExpectAsync(string request, byte sent, byte expected, CancellationToken ct)
        {
            byte[] reply = await ReadAsync(request, ct).ConfigureAwait(false);
            byte command = LobbyPackets.ReadCommand(reply);
            if (command == LobbyCommand.ResponseError)
            {
                int code = LobbyPackets.ReadErrorCode(reply);
                _handoff.OnRefused(sent, code);
                throw new LobbyRequestException(request, code,
                    $"Lobby {request} failed: the server returned error code {code} ({LobbyErrorCode.Describe(code)}, FFXI-{LobbyErrorCode.DisplayCode(code)}).");
            }
            if (command != expected)
                throw Broken(new LobbyRequestException(request, 0, $"Lobby {request}: the server sent 0x{command:X2} instead of 0x{expected:X2}."));
            return reply;
        }

        private LobbyRequestException Broken(LobbyRequestException ex)
        {
            _broken = true;
            return ex;
        }

        private async Task SendAsync(byte[] packet, string name, CancellationToken ct)
        {
            _handoff.PrepareRequest(packet);
            try
            {
                await _stream!.WriteAsync(packet, ct).ConfigureAwait(false);
                await _stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                throw Broken(new LobbyRequestException(name, 0, $"Lobby connection lost while sending {name}.", ex) { ConnectionClosed = true });
            }
            Log(PacketDirection.Outbound, packet, name);
        }

        /// <summary>Reads one packet: the u32 size, then the rest. A shorter <paramref name="wait"/> replaces <see cref="Timeout"/>.</summary>
        private async Task<byte[]> ReadAsync(string request, CancellationToken ct, TimeSpan? wait = null)
        {
            TimeSpan limit = wait is { } shorter && shorter < Timeout ? shorter : Timeout;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(limit);
            try
            {
                byte[] header = new byte[4];
                await _stream!.ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);
                uint size = LobbyPackets.ReadSize(header);
                if (size < 12 || size > 0x4000)
                    throw Broken(new LobbyRequestException(request, 0, $"Lobby {request}: invalid packet size {size}."));
                byte[] packet = new byte[size];
                header.CopyTo(packet, 0);
                await _stream.ReadExactlyAsync(packet.AsMemory(4), cts.Token).ConfigureAwait(false);
                Log(PacketDirection.Inbound, packet, PacketName(packet[8]));
                _handoff.OnReply(packet);
                return packet;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw Broken(new LobbyRequestException(request, 0, $"Lobby {request}: no reply (timed out after {limit.TotalSeconds:0} s)."));
            }
            catch (EndOfStreamException ex)
            {
                throw Broken(new LobbyRequestException(request, 0, $"Lobby {request}: the server closed the connection without responding.", ex) { ConnectionClosed = true });
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                throw Broken(new LobbyRequestException(request, 0, $"Lobby {request}: connection lost ({ex.Message}).", ex) { ConnectionClosed = true });
            }
        }

        private static string PacketName(byte command) => command switch
        {
            LobbyCommand.ResponseOk => "GP_LOBBY_OK",
            LobbyCommand.ResponseError => "GP_LOBBY_ERROR",
            LobbyCommand.ResponseKey => "GP_LOBBY_VERSION_REPLY",
            LobbyCommand.ResponseNextLogin => "GP_LOBBY_ZONE_TICKET",
            LobbyCommand.ResponseChrInfo2 => "GP_LOBBY_CHAR_INFO",
            LobbyCommand.ResponseWorldList => "GP_LOBBY_WORLD_LIST",
            _ => $"GP_LOBBY_0x{command:X2}",
        };

        private void Log(PacketDirection direction, byte[] packet, string name)
        {
            if (_log == null) return;
            _log(new PacketLogEntry
            {
                Timestamp = DateTime.UtcNow,
                Direction = direction,
                PacketId = packet.Length > 8 ? packet[8] : (byte)0,
                PacketName = name,
                Size = packet.Length,
                RawBytes = (byte[])packet.Clone(),
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CloseLink();
            _gate.Dispose();
            try { _handoff.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch { }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

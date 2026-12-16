// src/Gordian.Core/Network/SessionNetworkManager.cs
using System;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Config;
using Gordian.Core.Network.Compression;
using Gordian.Core.Network.Retail;
using Gordian.Core.Network.Crypto;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Core.Network
{
    /// <summary>
    /// Manages the low-level asynchronous UDP connection pipeline, inbound parsing loops,
    /// and a high-performance outbound chunk-bundling ring queue for a single character session.
    /// </summary>
    public sealed class SessionNetworkManager : IDisposable
    {
        private const int FfxiHeaderSize = 28;
        private const int MaxDatagramSize = 1360; // FFXI MTU-safe datagram window

        /// <summary>
        /// Retail's send cycle (#991): a datagram every 24/60 s. The retail client counts frames (12 at 30 fps, 24 at 60, 8
        /// at 20), which all come to about 0.4 s; measured 400.6-409.1 ms under Ashita on LSB (2026-12-12, wire capture).
        /// </summary>
        internal static readonly TimeSpan RetailSendInterval = TimeSpan.FromSeconds(24 / 60.0);

        /// <summary>The PacketFlow plugin's send cycle, the opt-in <see cref="SendCycle.PacketFlow"/>.</summary>
        internal static readonly TimeSpan PacketFlowSendInterval = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// Retail's zone-in hold (#991): after the 0x011 that answers S2C 0x00A, the first datagram goes 4 cycles later,
        /// the next 3 cycles after that, then 2, then one every cycle. Measured 1.611 / 1.225 / 0.818 s, then 0.408 s, the
        /// same to the millisecond into Bastok Mines and back into Bastok Markets (retail under Ashita on LSB, 2026-12-12).
        /// </summary>
        internal static readonly int[] ZoneInHoldCycles = { 4, 3, 2 };

        /// <summary>The session's send cycle length (<see cref="SessionProfile.SendCycle"/>).</summary>
        internal TimeSpan SendInterval => Profile.SendCycle == SendCycle.PacketFlow ? PacketFlowSendInterval : RetailSendInterval;

        /// <summary>The cycle's start: the 0x011 of a zone-in restarts it, as retail's frame count does. On <see cref="_time"/>.</summary>
        private long _cycleAnchor;
        private int _cycleRestarts;

        /// <summary>
        /// The zone-in hold (under <see cref="_writeLock"/>): the cycle, counted from the 0x011, before which nothing is sent,
        /// and which of <see cref="ZoneInHoldCycles"/> set it (past the end: no hold).
        /// </summary>
        private long _holdUntilCycle;
        private int _zoneInHoldStage = int.MaxValue;

        private string _serverAddress;
        private int _serverPort;
        private readonly PacketParser _parser;
        private readonly FfxiCodec _codec;

        private Socket? _udpSocket;
        private EndPoint? _serverEndpoint;
        private CancellationTokenSource? _cts;
        private Task? _readTask;
        private Task? _writeFlushTask;
        private bool _isDisposed;

        //  Outbound Network Buffering
        private readonly SemaphoreSlim _writeLock = new SemaphoreSlim(1, 1);
        private readonly byte[] _outboundQueueBuffer = new byte[MaxDatagramSize];
        private int _currentBufferLength = 0;

        private ushort _serverPacketIdSequence = 0;
        private ushort _clientPacketIdSequence = 0;

        /// <summary>
        /// How many more datagrams each way are logged in full at the start of a map session: the 28-byte headers (the
        /// server's carries the ack of our sequence at +2) and our sub-packets before compression. Enough to see whether a
        /// map server accepts our first datagrams.
        /// </summary>
        private const int WireTraceDatagrams = 20;
        private int _outboundWireTrace, _inboundWireTrace;
        private ushort _lastProcessedSequence = 0;
        private bool _hasProcessedAnySequence = false;
        private ulong _sequenceHistoryBitmask = 0;
        /// <summary>
        /// Constant MoveFlame / Run Count sent in 0x015 while stationary (0x0001 per retail protocol captures).
        /// </summary>
        public const ushort StationaryRunCount = 1;

        /// <summary>
        /// Initial MoveFlame / Run Count sent in 0x015 upon beginning locomotion (0x0009 per retail protocol captures).
        /// </summary>
        public const ushort InitialRunCount = 9;

        private ushort _moveFrame = StationaryRunCount;
        private bool _isMoving = false;
        private long _movementStartTimestamp = 0;
        private ushort[]? _cachedPlayerAppearance;

        /// <summary>
        /// Gets the current movement animation frame counter (Run Count) sent in 0x015 packets.
        /// </summary>
        public ushort MoveFrame => _moveFrame;

        /// <summary>
        /// Gets or sets whether duplicate/retransmitted incoming server datagrams should be dropped
        /// while maintaining updated sequence ACK state. Defaults to true.
        /// </summary>
        public bool EnableSequenceDeduplication { get; set; } = true;

        /// <summary>
        /// Gets the latest acknowledged server packet ID sequence.
        /// </summary>
        public ushort ServerPacketIdSequence => Volatile.Read(ref _serverPacketIdSequence);

        private readonly SessionPerformanceTracker _performance = new SessionPerformanceTracker();

        /// <summary>
        /// Gets the real-time datagram throughput, packet rates, and memory telemetry tracker for this session.
        /// </summary>
        public SessionPerformanceTracker Performance => _performance;

        /// <summary>
        /// Gets the isolated, instance-level configuration matrix for this specific character session.
        /// </summary>
        public SessionProfile Profile { get; } = new SessionProfile();

        /// <summary>
        /// Optional test and simulation hook to intercept outbound chunks before UDP staging.
        /// </summary>
        public Func<ReadOnlyMemory<byte>, bool, Task>? OutboundChunkOverride { get; set; }

        /// <summary>
        /// Raised when the session lifecycle state changes.
        /// </summary>
        public event EventHandler<SessionState>? StateChanged;

        private SessionState _currentState = SessionState.Disconnected;

        /// <summary>
        /// Gets the real-time operational lifecycle status of this active network connection.
        /// </summary>
        public SessionState CurrentState
        {
            get => _currentState;
            internal set
            {
                if (_currentState != value)
                {
                    // A session coming up starts its server-silence clock now (TimeSinceLastServerPacket).
                    if (_currentState == SessionState.Disconnected) Volatile.Write(ref _lastServerTrafficTimestamp, _time.GetTimestamp());
                    _currentState = value;
                    // A state change is this session's work whichever thread makes it (Disconnect from the UI, another
                    // session's cleanup): tag it and its handlers with this character, not the caller's.
                    using (GordianLog.BeginScope(LogScope))
                    {
                        GordianLog.Debug(LogCategories.Net, $"Session state changed to: {_currentState}");
                        StateChanged?.Invoke(this, _currentState);
                    }
                }
            }
        }

        /// <summary>
        /// Gets the packet parser handling this session.
        /// </summary>
        public PacketParser Parser => _parser;

        /// <summary>
        /// Gets the thread-safe active game world state.
        /// </summary>
        public WorldState World => _parser.World;

        /// <summary>
        /// Gets the active character statistics and vitals state.
        /// </summary>
        public LocalPlayerState LocalPlayer => _parser.LocalPlayer;

        /// <summary>
        /// Gets the entity packet handling module.
        /// </summary>
        public EntityPacketModule EntityModule => _parser.EntityModule;

        /// <summary>
        /// Gets the communication and chat packet handling module.
        /// </summary>
        public ChatPacketModule ChatModule => _parser.ChatModule;

        /// <summary>
        /// Gets the active party and alliance state model.
        /// </summary>
        public PartyState Party => _parser.Party;

        /// <summary>
        /// Gets the party packet handling module.
        /// </summary>
        public PartyPacketModule PartyModule => _parser.PartyModule;

        /// <summary>
        /// Gets the active story progression, quest, merit, and minigame state model.
        /// </summary>
        public ProgressionState Progression => _parser.Progression;

        /// <summary>
        /// Gets the progression, quest, cutscene, and mog house packet handling module.
        /// </summary>
        public ProgressionPacketModule ProgressionModule => _parser.ProgressionModule;

        /// <summary>
        /// Gets the active multi-container inventory, currency, and trade state model.
        /// </summary>
        public InventoryState Inventory => _parser.Inventory;

        /// <summary>
        /// Gets the inventory, trade, shop, and bazaar packet handling module.
        /// </summary>
        public InventoryPacketModule InventoryModule => _parser.InventoryModule;

        /// <summary>
        /// Gets the treasure pool: the 10 slots and the lots on them.
        /// </summary>
        public TreasurePoolState Treasure => _parser.Treasure;

        /// <summary>
        /// Gets the treasure pool packet handling module (lot and pass).
        /// </summary>
        public TreasurePacketModule TreasureModule => _parser.TreasureModule;

        /// <summary>Gets the crafting state (S2C 0x06F, 0x070, 0x031).</summary>
        public CraftingState Crafting => _parser.Crafting;

        /// <summary>Gets the crafting packet handling module (synthesis and recipe requests).</summary>
        public CraftingPacketModule CraftingModule => _parser.CraftingModule;

        /// <summary>Gets the actor and magic schedulers the server asked to play (S2C 0x038, 0x03A); decode only.</summary>
        public SchedulerState Scheduler => _parser.Scheduler;

        /// <summary>Gets the delivery box state (S2C 0x04B).</summary>
        public DeliveryBoxState Delivery => _parser.Delivery;

        /// <summary>Gets the character's blacklist (S2C 0x041 / 0x042).</summary>
        public BlacklistState Blacklist => _parser.Blacklist;

        /// <summary>Gets the world pass, item search, party group id, party map position and concierge state.</summary>
        public SocialState Social => _parser.Social;

        /// <summary>Gets the social packet module (delivery box, blacklist, item search, linkshell items, party id and map positions).</summary>
        public SocialPacketModule SocialModule => _parser.SocialModule;

        /// <summary>
        /// Gets the search (cache) server service. Its address defaults to the host of the world connection and port 54002;
        /// call <c>Configure</c> for a server that runs it elsewhere.
        /// </summary>
        public Search.SearchService Search => _parser.Search;

        /// <summary>Gets the state behind the everyday commands: the emote list, wide scan and proposals.</summary>
        public PlayerCommandState Commands => _parser.Commands;

        /// <summary>Gets the everyday command packet module (<c>/heal</c>, <c>/sit</c>, <c>/random</c>, wide scan, votes).</summary>
        public PlayerCommandPacketModule CommandModule => _parser.CommandModule;

        /// <summary>Gets the local player's personal pet (S2C 0x068).</summary>
        public LocalPetState Pet => _parser.Pet;

        /// <summary>Gets the login-time data module (mounts, Maze Mongers, Alter Ego points, extended job data).</summary>
        public LoginDataPacketModule LoginDataModule => _parser.LoginDataModule;

        /// <summary>
        /// Gets the active session combat, targeting, recast, and action history state model.
        /// </summary>
        public CombatState Combat => _parser.Combat;

        /// <summary>
        /// Gets the combat, spell casting, ability, and emote packet handling module.
        /// </summary>
        public CombatPacketModule CombatModule => _parser.CombatModule;

        /// <summary>
        /// Gets the character configuration module (server-side config flags and chat filters).
        /// </summary>
        public ConfigPacketModule ConfigModule => _parser.ConfigModule;

        /// <summary>
        /// Unique Character ID assigned by the server database.
        /// </summary>
        public uint CharacterId { get; set; }

        /// <summary>
        /// Display name of the active character. Setting it also names <see cref="LogScope"/>.
        /// </summary>
        public string CharacterName
        {
            get => _characterName;
            set
            {
                _characterName = value ?? string.Empty;
                LogScope.Name = _characterName;
            }
        }

        private string _characterName = string.Empty;

        /// <summary>
        /// Tags this session's log lines with its character name (<c>[Charname]</c>). The network loops set it as their
        /// flow scope, so packet handlers, including the engine's, log under it.
        /// </summary>
        public LogScope LogScope { get; } = new();

        /// <summary>
        /// Account login username.
        /// </summary>
        public string AccountName { get; set; } = string.Empty;

        /// <summary>
        /// Optional authentication session ticket.
        /// </summary>
        public byte[] Ticket { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Builds the first (unencrypted) map datagram in place of the LandSandBoat one, or null for LandSandBoat's. The
        /// retail login sets it: its <c>0x00A</c> carries the lobby's <c>UniqueNo</c> and a ticket made from the map key.
        /// </summary>
        public MapLoginDatagramBuilder? LoginDatagramBuilder { get; set; }

        /// <summary>
        /// Speaks to a retail map server (spec v2.1.25 sections 4.6.3 and 4.6.4): every datagram's header carries the send
        /// time's milliseconds at <c>+0x04</c> and the server's last 16 <c>State</c> bytes (<c>+0x0C..+0x1B</c>) with word 0's
        /// low byte set to 0x01 and word 2 set to <see cref="RetailClientAddress"/>; the first 0x00A is answered with 0x011
        /// before 0x00C; and the keep-alive is an empty datagram. LandSandBoat sessions leave those header bytes zero.
        /// </summary>
        public bool RetailMapProtocol
        {
            get => _parser.LifecycleModule.RetailMapHandshake;
            set => _parser.LifecycleModule.RetailMapHandshake = value;
        }

        /// <summary>
        /// Our public IPv4 address as the PlayOnline login saw it, in network byte order (the routing token's address
        /// bytes reversed), or null. A retail session writes it at header <c>+0x14</c>, State word 2, in every datagram
        /// after the first (spec v2.1.25 section 4.6.3).
        /// </summary>
        public byte[]? RetailClientAddress { get; set; }

        /// <summary>The <c>State</c> bytes of the latest map server datagram (retail only).</summary>
        private readonly byte[] _serverState = new byte[16];

        /// <summary>Zone changes since <see cref="ConnectAsync"/>: each one has added 2 to the map key's counter.</summary>
        private int _zoneChanges;

        private byte[] BuildLoginDatagram() =>
            LoginDatagramBuilder?.Invoke(_zoneChanges) ?? HandshakePackets.BuildLoginDatagram(
                CharacterId,
                CharacterName,
                AccountName,
                Ticket,
                clientVersion: 0,
                clientPacketSeq: _clientPacketIdSequence);

        /// <summary>Records where the local player now is, for the position updates this session sends.</summary>
        public void SetLocalPosition(System.Numerics.Vector3 position, byte direction)
        {
            PositionX = position.X;
            PositionY = position.Y;
            PositionZ = position.Z;
            Direction = direction;
        }

        /// <summary>
        /// Current X position coordinate in world space.
        /// </summary>
        public float PositionX { get; set; }

        /// <summary>
        /// Current Y (altitude/height) position coordinate in world space.
        /// </summary>
        public float PositionY { get; set; }

        /// <summary>
        /// Current Z position coordinate in world space.
        /// </summary>
        public float PositionZ { get; set; }

        /// <summary>
        /// Current character facing direction / rotation (0..255), in wire convention (see <see cref="WorldEntity.Direction"/>).
        /// </summary>
        public byte Direction { get; set; }

        /// <summary>
        /// The local player's own actor index in the zone (S2C 0x00A <c>ActIndex</c>, or a server placement's), sent with the
        /// zone-line, Mog House exit and SendResRdy requests. Not the player's target: C2S 0x015 sends that
        /// (<see cref="LocalPlayerState.MainTargetIndex"/>, #723).
        /// </summary>
        public ushort LocalActorIndex { get; set; }

        /// <summary>
        /// Gets the current target map server IP address or hostname.
        /// </summary>
        public string ServerAddress => _serverAddress;

        /// <summary>
        /// Gets the current target map server UDP port.
        /// </summary>
        public int ServerPort => _serverPort;

        /// <summary>
        /// Gets the active remote server endpoint.
        /// </summary>
        public EndPoint? CurrentEndpoint => _serverEndpoint;

        /// <summary>
        /// Raised when a dynamic zone transition to a new map server is triggered.
        /// Parameters: Target IP, Target Port.
        /// </summary>
        public event Action<IPAddress, int>? ZoneTransitionStarted;

        /// <summary>
        /// Raised when the server ends the session with S2C 0x00B (Logout, PolExit or End), just before the session
        /// disconnects (so a handler acts before the session's Disconnected state). The server sends the same state for
        /// Log Out and Shut Down, so the argument also carries the client's own pending request:
        /// <see cref="SessionLogout.ReturnsToLobby"/> for a Log Out, <see cref="SessionLogout.IsShutdown"/> for a Shut Down.
        /// </summary>
        public event Action<SessionLogout>? LoggedOut;

        private volatile bool _positionUpdatesSuspended;
        private int _sessionEndingFlag;

        /// <summary>
        /// True from an S2C 0x00B that takes the character off this map server (logout, zone change, Mog House) until the
        /// next map server's S2C 0x00A login: the client sends no C2S 0x015 position updates meanwhile. LandSandBoat
        /// (https://github.com/LandSandBoat/server, <c>c2s/0x015_pos.cpp</c>) rejects them once the character is
        /// disappearing (zone change) or shutting down (logout), and <c>charutils::SendToZone</c> /
        /// <c>SendDisconnect</c> set those states as they queue the 0x00B.
        /// </summary>
        public bool PositionUpdatesSuspended => _positionUpdatesSuspended;

        /// <summary>
        /// True once the server has logged the character out (S2C 0x00B state 1, 5 or 10): nothing more is sent for it,
        /// until a new <see cref="ConnectAsync"/>.
        /// </summary>
        public bool SessionEnding => Volatile.Read(ref _sessionEndingFlag) != 0;

        /// <summary>The kind of logout the client has asked for with C2S 0x0E7 and not cancelled (null when none).</summary>
        public ReqLogoutKind? PendingLogoutKind => _parser.LifecycleModule.PendingLogoutKind;

        /// <summary>
        /// Default for <see cref="ConnectionLostAfter"/>: 10 seconds without a server datagram, the maintainer's call from
        /// retail play (2026-10-07, #235): retail's Send/Receive tracker reads R0 and the red circle shows a couple of
        /// seconds later. (LandSandBoat, https://github.com/LandSandBoat/server <c>map_session_container.cpp</c>
        /// <c>cleanupSessions</c>, marks a character link dead for others after 5 seconds without a client packet.)
        /// </summary>
        public static readonly TimeSpan DefaultConnectionLostAfter = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Default for <see cref="ServerSilenceTimeout"/>: 60 seconds without a server datagram. LandSandBoat clears a map
        /// session after <c>map.MAX_TIME_LASTUPDATE</c> (60 s by default) without a client packet, and the maintainer's
        /// 2026-10-03 test saw the server drop the session about a minute after it stopped answering (#235). The retail
        /// client's own timeout is not measured yet.
        /// </summary>
        public static readonly TimeSpan DefaultServerSilenceTimeout = TimeSpan.FromSeconds(60);

        /// <summary>The clock of the send cycle and the server-silence watchdog: the system's, or one a test moves by hand (#1363).</summary>
        private readonly TimeProvider _time;
        private long _lastServerTrafficTimestamp;
        private volatile bool _connectionLost;

        /// <summary>How long without a server datagram before <see cref="IsConnectionLost"/> turns on.</summary>
        public TimeSpan ConnectionLostAfter { get; set; } = DefaultConnectionLostAfter;

        /// <summary>How long without a server datagram before the client ends the session itself (LogoutState Timeout).</summary>
        public TimeSpan ServerSilenceTimeout { get; set; } = DefaultServerSilenceTimeout;

        /// <summary>
        /// Time since the last datagram from the map server that verified and parsed (or since the session connected),
        /// zero while disconnected. The LandSandBoat map server sends only in reply to a client datagram
        /// (<c>MapNetworking::parse</c> then <c>send_parse</c>), and the client sends a datagram every send cycle (0.4 s, or
        /// 250 ms at PacketFlow's rate), so a healthy session hears from it several times a second. A server that has dropped the session's key (a second
        /// login on the account, #235) cannot decrypt the client's datagrams and answers none.
        /// </summary>
        public TimeSpan TimeSinceLastServerPacket => CurrentState == SessionState.Disconnected
            ? TimeSpan.Zero
            : _time.GetElapsedTime(Volatile.Read(ref _lastServerTrafficTimestamp));

        /// <summary>
        /// True while the server has not answered for <see cref="ConnectionLostAfter"/> or longer (outside a zone
        /// transition): the UI draws the connection-lost indicator, the link-dead red circle by the player's own name.
        /// Updated by <see cref="CheckServerSilence"/> and cleared as soon as a server datagram arrives.
        /// </summary>
        public bool IsConnectionLost => _connectionLost;

        /// <summary>Raised when <see cref="IsConnectionLost"/> changes (from a network thread).</summary>
        public event Action<bool>? ConnectionLostChanged;

        private void SetConnectionLost(bool lost)
        {
            if (_connectionLost == lost) return;
            _connectionLost = lost;
            if (lost) GordianLog.Warn(LogCategories.Net, $"No datagram from the map server for {TimeSinceLastServerPacket.TotalSeconds:F1} s: connection lost.");
            else GordianLog.Info(LogCategories.Net, "Map server traffic resumed: connection restored.");
            try { ConnectionLostChanged?.Invoke(lost); }
            catch (Exception ex) { GordianLog.Error(LogCategories.Net, "ConnectionLostChanged handler failed", ex); }
        }

        /// <summary>Notes a datagram from the server that verified and parsed.</summary>
        private void RecordServerTraffic()
        {
            Volatile.Write(ref _lastServerTrafficTimestamp, _time.GetTimestamp());
            if (_connectionLost) SetConnectionLost(false);
        }

        /// <summary>
        /// The session's server-silence watchdog, run on every send cycle: turns
        /// <see cref="IsConnectionLost"/> on after <see cref="ConnectionLostAfter"/> without a server datagram, and after
        /// <see cref="ServerSilenceTimeout"/> ends the session as a logout with state Timeout (8,
        /// <c>GP_GAME_LOGOUT_STATE_TIMEOUT</c>, "the client has timed out", XiPackets https://github.com/atom0s/XiPackets
        /// <c>world/server/0x000B</c>), through the same path as a logout S2C 0x00B; like a Log Out it goes back to the character select screen (<see cref="SessionLogout.ReturnsToLobby"/>). Each session runs its own.
        /// </summary>
        internal void CheckServerSilence()
        {
            var state = CurrentState;
            if (state is SessionState.Disconnected or SessionState.Disconnecting || SessionEnding)
            {
                SetConnectionLost(false);
                return;
            }

            TimeSpan silence = TimeSinceLastServerPacket;
            // Not during a zone change (its own loading screen). Harmless: retail cannot zone while disconnecting (maintainer, 2026-10-07).
            SetConnectionLost(silence >= ConnectionLostAfter && !ZoneTransitionPending);
            if (silence >= ServerSilenceTimeout)
            {
                EndSession(new SessionLogout(LogoutState.Timeout, PendingLogoutKind),
                    $"No datagram from the map server for {silence.TotalSeconds:F0} s (timeout {ServerSilenceTimeout.TotalSeconds:F0} s): ending the session.");
            }
        }

        /// <summary>
        /// Whether an S2C 0x00B state takes the character off this map server. Cancel (4) keeps it in the zone, as
        /// XiPackets (https://github.com/atom0s/XiPackets, <c>world/server/0x000B</c>) describes; None is not a state.
        /// </summary>
        internal static bool LeavesMapServer(LogoutState state) => state is not (LogoutState.None or LogoutState.Cancel);

        /// <summary>Whether an S2C 0x00B state ends the session (the client handles these as a logout).</summary>
        internal static bool EndsSession(LogoutState state) => state is LogoutState.Logout or LogoutState.PolExit or LogoutState.End;

        /// <summary>
        /// Raised whenever a sub-packet is parsed from an inbound stream or queued for outbound dispatch.
        /// </summary>
        public event EventHandler<PacketLogEntry>? PacketInspected
        {
            add => _parser.PacketInspected += value;
            remove => _parser.PacketInspected -= value;
        }

        public SessionNetworkManager(
            string serverAddress,
            int serverPort,
            IPacketCryptoSuite? cryptoSuite = null,
            FfxiCodec? codec = null,
            TimeProvider? timeProvider = null)
        {
            _serverAddress = serverAddress ?? throw new ArgumentNullException(nameof(serverAddress));
            _time = timeProvider ?? TimeProvider.System;
            _lastServerTrafficTimestamp = _time.GetTimestamp();
            _cycleAnchor = _time.GetTimestamp();
            _serverPort = serverPort;
            _codec = codec ?? FfxiCodec.Default;
            _parser = new PacketParser(this.Profile, this.QueueChunkAsync, cryptoSuite, _codec)
            {
                LogOutboundOnRoute = false,
                Performance = _performance
            };
            _parser.HandshakeCompleted += () =>
            {
                if (CharacterId != 0)
                {
                    _parser.LocalPlayer.ServerId = CharacterId;
                }
                EnsureLocalPlayerEntity(PositionX, PositionY, PositionZ, Direction, LocalActorIndex);
                CurrentState = SessionState.ActiveInWorld;
                // In the Mog House the room's NPCs (the moogle, the orchestrion's curator) come only after the client says its
                // resources are loaded: C2S 0x01A SendResRdy (0x14), which LandSandBoat answers with SpawnConditionalNPCs
                // (packets/c2s/0x01a_action.cpp); XiPackets world/client/0x001A "Set SendResRdy Flag". Without it no moogle
                // ever appeared in a room (#354 round 2). Elsewhere LandSandBoat spawns NPCs on its own, so it is sent only here.
                if (_parser.World.MogHouseRoom != 0)
                {
                    _ = _parser.CombatModule.RequestActionAsync(CliActionId.SendResRdy, CharacterId, LocalActorIndex).ContinueWith(
                        t => GordianLog.Warn(LogCategories.Net, $"SendResRdy failed: {t.Exception?.GetBaseException().Message}"), TaskContinuationOptions.OnlyOnFaulted);
                    GordianLog.Debug(LogCategories.Net, "Mog House zone-in: sent C2S 0x01A SendResRdy.");
                }
            };
            _parser.PlayerPositionUpdated += (x, y, z, dir, actIndex) =>
            {
                // Raised by the S2C 0x00A login: the character is on this map server, so position updates resume, and the
                // C2S 0x00A it answers is no longer resent (#541).
                if (LoginAwaitingAnswer)
                {
                    Volatile.Write(ref _loginAnsweredGeneration, Volatile.Read(ref _loginGeneration));
                    GordianLog.Debug(LogCategories.Net, "S2C 0x00A login received: C2S 0x00A is no longer resent.");
                }
                if (_positionUpdatesSuspended)
                {
                    _positionUpdatesSuspended = false;
                    GordianLog.Debug(LogCategories.Net, "S2C 0x00A login received: resuming C2S 0x015 position updates.");
                }
                // A zone-in answers the zone-line request whatever the zone: into or out of the Mog House the zone id stays the
                // city's, so the monitor never saw a zone change, kept the request pending and held every 0x015 until its
                // 15 s timeout; LandSandBoat sent 0x008 only then, and the connection icon went red meanwhile (#354 round 2).
                if (_zoneLines.PendingId != null)
                {
                    GordianLog.Debug(LogCategories.Net, $"S2C 0x00A login answers zone line '{_zoneLines.PendingId}'.");
                    _zoneLines.Reset();
                }
                PositionX = x;
                PositionY = y;
                PositionZ = z;
                Direction = dir;
                LocalActorIndex = actIndex;
                EnsureLocalPlayerEntity(x, y, z, dir, actIndex);
                GordianLog.Debug(LogCategories.Net, $"Initial position captured: X={x:F2}, Y={y:F2}, Z={z:F2}, Dir={dir}, ActIndex={actIndex}");
            };
            _parser.WorldPositionReceived += OnWorldPositionReceived;
            _parser.World.ZoneChanged += _ => _parser.LocalPlayer.IsMovementLocked = false;
            _parser.LoginAppearanceReceived += (sid, grap, name) =>
            {
                if (sid != 0)
                {
                    _parser.LocalPlayer.ServerId = sid;
                    CharacterId = sid;
                }
                if (!string.IsNullOrEmpty(name))
                {
                    CharacterName = name;
                }
                _cachedPlayerAppearance = grap;

                EnsureLocalPlayerEntity(PositionX, PositionY, PositionZ, Direction, LocalActorIndex);

                uint targetSid = sid != 0 ? sid : CharacterId;
                if (targetSid != 0 && _parser.World.TryGetByServerId(targetSid, out var existing) && existing is PlayerEntity pe)
                {
                    pe.Appearance.CopyFrom(grap);
                    if (!string.IsNullOrEmpty(name)) pe.Name = name;
                }
                GordianLog.Info(LogCategories.Net, $"Captured local player login appearance (Face/Race: 0x{grap[0]:X4}, Name: {name})");
            };
            _parser.LocalAppearanceReceived += grap =>
            {
                // EnsureLocalPlayerEntity reapplies the cached table on every position update, so keep it current.
                _cachedPlayerAppearance = grap;
                uint sid = _parser.LocalPlayer.ServerId != 0 ? _parser.LocalPlayer.ServerId : CharacterId;
                if (sid != 0 && _parser.World.TryGetByServerId(sid, out var existing) && existing is PlayerEntity pe)
                {
                    pe.Appearance.CopyFrom(grap);
                }
            };
            _parser.LifecycleModule.PosReplyBuilder = sequenceId =>
                LifecycleOutboundPackets.BuildPos(sequenceId, PositionX, PositionY, PositionZ, Direction, _moveFrame, _parser.LocalPlayer);
            _parser.ZoneTransitionReceived += (state, targetIp, targetPort, errCode) =>
            {
                GordianLog.Info(LogCategories.Net, $"ZoneTransitionReceived: State={state}, Target={targetIp}:{targetPort}, Err={errCode}, PendingLogout={PendingLogoutKind?.ToString() ?? "none"}");
                if (LeavesMapServer(state)) SuspendPositionUpdates(state);
                if ((state == LogoutState.ZoneChange || state == LogoutState.MyRoom) && ZoneTransitionPending)
                {
                    // The server resends 0x00B until the client reappears on the new map server; act on it once.
                    GordianLog.Debug(LogCategories.Net, "Ignoring repeated zone change while a transition is already in progress.");
                    return;
                }
                if (state == LogoutState.ZoneChange || state == LogoutState.MyRoom)
                {
                    World.Clear();
                    _ = HandleZoneTransitionAsync(targetIp, targetPort);
                }
                else if (EndsSession(state))
                {
                    var logout = new SessionLogout(state, PendingLogoutKind);
                    EndSession(logout, $"Logged out by S2C 0x00B: State={state}, Requested={logout.RequestedKind?.ToString() ?? "none"}, " +
                                       $"{(logout.ReturnsToLobby ? "returning to character select" : "ending the session")}.",
                               retailGoodbye: RetailMapProtocol);
                }
            };
        }

        /// <summary>
        /// Ends the session client-side, once: nothing more is sent, the world is cleared, <see cref="LoggedOut"/> is raised
        /// (before the Disconnected state, so a handler can act first) and the session disconnects. Used for a logout
        /// S2C 0x00B and for a server that has stopped answering (<see cref="CheckServerSilence"/>).
        /// </summary>
        /// <param name="retailGoodbye">
        /// Answer a retail logout 0x00B with 0x00D before closing (<see cref="SendRetailLogoutGoodbye"/>). Without it the
        /// server kept the character for minutes: a Log Out and reselect 5 s later, and a Shut Down and new login 20 s later,
        /// got no answer to 0x00A (2026-11-12), and a select 2.5 min after one of them got lobby error 201.
        /// </param>
        private void EndSession(SessionLogout logout, string reason, bool retailGoodbye = false)
        {
            if (Interlocked.Exchange(ref _sessionEndingFlag, 1) != 0) return;
            GordianLog.Info(LogCategories.Net, reason);
            if (retailGoodbye) SendRetailLogoutGoodbye();
            SetConnectionLost(false);
            World.Clear();
            try { LoggedOut?.Invoke(logout); }
            catch (Exception ex) { GordianLog.Error(LogCategories.Net, "LoggedOut handler failed", ex); }
            Disconnect();
        }

        /// <summary>Pause between the retail goodbye datagrams (retail: about 0.4-0.5 s).</summary>
        internal static TimeSpan RetailGoodbyeInterval { get; set; } = TimeSpan.FromMilliseconds(450);

        /// <summary>
        /// Retail's answer to a logout 0x00B (spec v2.1.25 research answer, 2026-11-12, every captured Log Out and Shut
        /// Down): a datagram with C2S 0x00D (state 0) and a 0x015, acking the 0x00B's datagram, then two more 0.4-0.5 s
        /// apart, each with a new sequence and 0x015 but the same 0x00D with its original sync; the socket closes about
        /// 1.1-1.5 s after the 0x00B. The server sends nothing more. Runs on the receive loop before the session closes.
        /// </summary>
        private void SendRetailLogoutGoodbye()
        {
            Socket? socket = _udpSocket;
            EndPoint? endpoint = _serverEndpoint;
            if (socket == null || endpoint == null) return;
            try
            {
                byte[]? netEnd = null;
                for (int i = 0; i < 3; i++)
                {
                    if (i > 0) Thread.Sleep(RetailGoodbyeInterval);
                    if (!_writeLock.Wait(TimeSpan.FromMilliseconds(250))) return;
                    try
                    {
                        netEnd ??= LifecycleOutboundPackets.BuildNetEnd(sequenceId: unchecked((ushort)(_clientPacketIdSequence + 1)));
                        netEnd.CopyTo(_outboundQueueBuffer, 0);
                        WritePos(_outboundQueueBuffer.AsSpan(netEnd.Length, LifecycleOutboundPackets.PosSubPacketSize), sequenceId: 0, StationaryRunCount);
                        _currentBufferLength = netEnd.Length + LifecycleOutboundPackets.PosSubPacketSize;
                        FlushBundledPacketAsync(socket, endpoint, CancellationToken.None, closingDatagram: true).GetAwaiter().GetResult();
                    }
                    finally
                    {
                        _writeLock.Release();
                    }
                }
                GordianLog.Debug(LogCategories.Net, $"Answered the logout with 0x00D (acking the server's Seq={Volatile.Read(ref _serverPacketIdSequence)}).");
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Net, $"Could not send 0x00D after the logout: {ex.Message}");
            }
        }

        private void SuspendPositionUpdates(LogoutState state)
        {
            if (_positionUpdatesSuspended) return;
            _positionUpdatesSuspended = true;
            GordianLog.Info(LogCategories.Net, $"S2C 0x00B {state}: suspending C2S 0x015 position updates until the next map server login.");
        }

        /// <summary>
        /// Whether an outbound sub-packet may still be sent: nothing once the session is ending, and no C2S 0x015 while
        /// <see cref="PositionSendsHeld"/>.
        /// </summary>
        private bool MaySend(ushort packetId) => !SessionEnding && !(packetId == 0x015 && PositionSendsHeld);

        /// <summary>
        /// No C2S 0x015 now: position updates are suspended (<see cref="PositionUpdatesSuspended"/>), or a zone-line request
        /// is waiting for the server (#350). The retail client sends no position after its C2S 0x05E (maintainer's
        /// LandSandBoat map server log, 2026-10-12: GordianXI's updates after the request were rejected as "Character is
        /// disappearing", retail sent none); they resume if the server refuses the line. Or, at retail's send cycle, an
        /// event's script runs (<see cref="EventHoldsPosition"/>, #991).
        /// </summary>
        public bool PositionSendsHeld => _positionUpdatesSuspended || _zoneLines.PendingId != null || EventHoldsPosition;

        /// <summary>
        /// At retail's send cycle, no C2S 0x015 while an event's script runs (<see cref="ProgressionState.IsEventRunning"/>,
        /// #991): retail's datagrams keep going on the cycle but empty (49 bytes on the wire against 74-79 with a 0x015);
        /// its last 0x015 went in the first datagram after the event's last NPC arrived (the event starts on that frame),
        /// and they came back with the 0x05B that ends it. So the hold starts after the first cycle the event runs in
        /// (<see cref="_eventPositionHold"/>).
        /// </summary>
        private bool EventHoldsPosition => Volatile.Read(ref _eventPositionHold) && Profile.SendCycle == SendCycle.Retail && _parser.Progression.IsEventRunning;

        /// <summary>Set by the send loop once a cycle has gone out with the event running; cleared when it no longer runs.</summary>
        private bool _eventPositionHold;

        /// <summary>
        /// The empty sub-packet header of a keep-alive datagram (type 0, size 0): LandSandBoat's parse loop stops at a
        /// zero-size sub-packet, so the datagram carries nothing but its header and acknowledgement.
        /// </summary>
        internal const int KeepAliveSize = 4;

        /// <summary>A retail keep-alive is due: the next flush sends a datagram with no sub-packets.</summary>
        private bool _emptyDatagramQueued;

        /// <summary>
        /// Queues an empty keep-alive sub-packet when nothing else is waiting (call under <see cref="_writeLock"/>). While
        /// a zone-line request waits no C2S 0x015 goes out, but the map server only sends in answer to a datagram
        /// (LandSandBoat <c>map_networking.cpp</c>: <c>parse</c> answers each one, and <c>tapLastUpdate</c> keeps the
        /// session alive), so without one the S2C 0x00B waited 10-16 s and both sides saw the client as gone (round 2 of
        /// in-game testing, 2026-10-12: our "connection lost" after 10 s of silence and the red link-dead mark). LSB's own
        /// note there says the retail client sends datagrams without a valid sub-packet in such moments.
        /// </summary>
        /// <remarks>
        /// A retail session sends the datagram with no sub-packet at all (the compressed body is <c>01 08000000</c>, spec
        /// v2.1.24 test vector 19). Retail's map server logged us out (<c>0x00B</c> state 1) after four zero keep-alives
        /// following a <c>0x05E</c> (2026-11-12, zones 115 and 240).
        /// </remarks>
        private void QueueKeepAliveLocked()
        {
            if (_currentBufferLength != 0) return;
            if (RetailMapProtocol)
            {
                _emptyDatagramQueued = true;
                return;
            }
            _outboundQueueBuffer.AsSpan(0, KeepAliveSize).Clear();
            _currentBufferLength = KeepAliveSize;
        }

        /// <summary>
        /// Drops the queued sub-packets <see cref="MaySend"/> refuses from the outbound staging buffer (they may have been
        /// queued before the S2C 0x00B arrived). Call under <see cref="_writeLock"/>.
        /// </summary>
        private void DropRefusedQueuedSubPackets()
        {
            if (_currentBufferLength == 0 || (!SessionEnding && !PositionSendsHeld)) return;
            if (SessionEnding)
            {
                _currentBufferLength = 0;
                return;
            }

            int read = 0, write = 0;
            while (read + 4 <= _currentBufferLength)
            {
                int subSize = (_outboundQueueBuffer[read + 1] & 0xFE) * 2;
                if (subSize < 4 || read + subSize > _currentBufferLength) break;
                ushort packetId = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(_outboundQueueBuffer.AsSpan(read, 2)) & 0x1FF);
                if (MaySend(packetId))
                {
                    if (write != read) _outboundQueueBuffer.AsSpan(read, subSize).CopyTo(_outboundQueueBuffer.AsSpan(write));
                    write += subSize;
                }
                read += subSize;
            }
            int rest = _currentBufferLength - read;
            if (rest > 0 && write != read) _outboundQueueBuffer.AsSpan(read, rest).CopyTo(_outboundQueueBuffer.AsSpan(write));
            _currentBufferLength = write + rest;
        }

        /// <summary>
        /// Routes a server-set position (WPOS 0x05B / 0x065). The server broadcasts these to everyone in range, so one
        /// naming another entity (a player being drawn in, an NPC repositioned by a script) moves that entity; only one
        /// naming the local player (or no one, before the local id is known) corrects the local player. LandSandBoat
        /// trusts the client's reported position otherwise, so these are the server's only corrections.
        /// Mode behaviour referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x005B and
        /// LandSandBoat (https://github.com/LandSandBoat/server) packets/s2c/0x05b_wpos.cpp. Modes 3 and 6 delete another
        /// entity after placing it; for the local player they only place it, since deleting our own entity would leave the
        /// session without a player (LandSandBoat never sends them). Mode 7's indoor area is not modelled, so it only places.
        /// </summary>
        private void OnWorldPositionReceived(WorldPositionUpdate update)
        {
            uint localId = _parser.LocalPlayer.ServerId != 0 ? _parser.LocalPlayer.ServerId : CharacterId;
            bool isLocal = update.UniqueNo == 0 || localId == 0 || update.UniqueNo == localId;
            var position = update.Position;

            if (!isLocal)
            {
                if (!_parser.World.TryGetByServerId(update.UniqueNo, out var entity) || entity == null) return;
                if (update.MovesEntity) entity.Warp(position, update.Direction, WorldEntity.ClockSeconds);
                else if (update.Mode == PosMode.Rotate) entity.Direction = update.Direction;
                // TODO: play the pop effect (PopEffect = mode) once entities have an effect hook.
                if (update.DeletesEntity) _parser.World.RemoveEntity(update.UniqueNo);
                return;
            }

            switch (update.Mode)
            {
                case PosMode.Lock:
                    _parser.LocalPlayer.IsMovementLocked = true;
                    return;
                case PosMode.Unlock:
                    _parser.LocalPlayer.IsMovementLocked = false;
                    return;
                case PosMode.Rotate:
                    Direction = update.Direction;
                    _parser.LocalPlayer.RequestPositionCorrection(null, update.Direction);
                    return;
            }
            if (!update.MovesEntity) return;
            if (update.Mode == PosMode.Reset) _parser.LocalPlayer.IsMovementLocked = false;

            PositionX = position.X;
            PositionY = position.Y;
            PositionZ = position.Z;
            Direction = update.Direction;
            LocalActorIndex = update.ActorIndex;
            EnsureLocalPlayerEntity(position.X, position.Y, position.Z, update.Direction, update.ActorIndex);
            _parser.LocalPlayer.RequestPositionCorrection(position, update.Direction);
            GordianLog.Info(LogCategories.Net, $"Server placed local player at ({position.X:F2}, {position.Y:F2}, {position.Z:F2}) dir={update.Direction} mode={update.Mode}");
        }

        /// <summary>
        /// The HP percent a new local player entity starts with (#579). Each zone-in creates the entity again from S2C 0x00A,
        /// and the server sends the player's vitals (0x0DF) about a second later: an entity left at 0% HP meanwhile read as dead,
        /// so the player played the death motion and its <c>dead</c> routine's cry on the loading screen. It starts with the
        /// last known HP (kept across the zone change), or full until the first vitals of a login arrive. A character who is
        /// really dead is still drawn dead: the server's status 3 (0x037) and 0% HP (0x0DF) say so.
        /// </summary>
        internal static byte LocalEntitySeedHpp(LocalPlayerState player) => player.EntitySeedHpp;

        private void EnsureLocalPlayerEntity(float x, float y, float z, byte dir, ushort actIndex)
        {
            uint sid = _parser.LocalPlayer.ServerId != 0 ? _parser.LocalPlayer.ServerId : CharacterId;
            if (sid == 0) return;

            _parser.LocalPlayer.ServerId = sid;
            if (_parser.World.TryGetByServerId(sid, out var existing) && existing is PlayerEntity pe)
            {
                pe.Position = new Vector3(x, y, z);
                pe.Direction = dir;
                pe.TargetIndex = actIndex;
                pe.IsSpawned = true;
                // On retail the locomotion tick or the action service makes the entity first, at 0% HP, during the ~0.8 s
                // before this 0x00A: seed it as a new one would be, unless the server has said the character is dead.
                if (pe.Hpp == 0 && !_parser.LocalPlayer.IsDead) pe.Hpp = _parser.LocalPlayer.EntitySeedHpp;
                if (!string.IsNullOrEmpty(CharacterName)) pe.Name = CharacterName;
                if (_cachedPlayerAppearance != null)
                {
                    pe.Appearance.CopyFrom(_cachedPlayerAppearance);
                }
            }
            else
            {
                var newEntity = new PlayerEntity(sid, actIndex)
                {
                    Position = new Vector3(x, y, z),
                    Direction = dir,
                    IsSpawned = true,
                    Name = CharacterName,
                    Hpp = LocalEntitySeedHpp(_parser.LocalPlayer),
                    Speed = (byte)(_parser.LocalPlayer.Speed > 0 ? Math.Min((ushort)255, _parser.LocalPlayer.Speed) : 50),
                    SpeedBase = _parser.LocalPlayer.SpeedBase > 0 ? _parser.LocalPlayer.SpeedBase : (byte)50
                };
                if (_cachedPlayerAppearance != null)
                {
                    newEntity.Appearance.CopyFrom(_cachedPlayerAppearance);
                }
                _parser.World.UpsertEntity(newEntity);
            }
        }

        /// <summary>
        /// Receives real-time locomotion telemetry from PlayerLocomotionController.
        /// When movement starts or stops, queues a high-priority 0x015: it goes at once at PacketFlow's send cycle, and with the
        /// next cycle datagram at retail's (#991).
        /// </summary>
        public void NotifyLocomotionChanged(Vector3 position, byte direction, byte speed)
        {
            PositionX = position.X;
            PositionY = position.Y;
            PositionZ = position.Z;
            Direction = direction;

            bool isMoving = speed > 0;
            bool wasMoving = _isMoving;
            _isMoving = isMoving;

            if (isMoving)
            {
                if (!wasMoving || _movementStartTimestamp == 0)
                {
                    _movementStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    _moveFrame = InitialRunCount;
                }
                else
                {
                    double elapsedSec = System.Diagnostics.Stopwatch.GetElapsedTime(_movementStartTimestamp).TotalSeconds;
                    _moveFrame = (ushort)Math.Min(ushort.MaxValue, InitialRunCount + (uint)(elapsedSec * 60.0));
                }
            }
            else
            {
                _movementStartTimestamp = 0;
                _moveFrame = StationaryRunCount;
            }

            uint sid = _parser.LocalPlayer.ServerId != 0 ? _parser.LocalPlayer.ServerId : CharacterId;
            if (sid != 0 && _parser.World.TryGetByServerId(sid, out var ent) && ent is PlayerEntity localPe)
            {
                localPe.Position = position;
                localPe.Direction = direction;
                localPe.Speed = speed;
            }

            if (isMoving != wasMoving)
            {
                _ = TriggerImmediatePosUpdateAsync();
            }

            CheckZoneLines(position);
        }

        private readonly World.Collision.ZoneLineMonitor _zoneLines = new();

        private int _zoneLineCorrectionMark;

        /// <summary>The zone-line request state of this session (#350).</summary>
        public World.Collision.ZoneLineMonitor ZoneLines => _zoneLines;

        /// <summary>
        /// Sends the zone-line request (C2S 0x05E) once when the player walks into a zone line of the current zone
        /// (see <see cref="World.Collision.ZoneLineMonitor"/>): the line's id and the player's position, or for the Mog House
        /// exit (<c>zmrq</c>) the exit to the area the player entered from. Not while the session is out of the world,
        /// already changing zones, or held by an event (LandSandBoat ignores the request in an event).
        /// </summary>
        private void CheckZoneLines(Vector3 position)
        {
            var world = _parser.World;
            // A placement while the request waits is LandSandBoat's refusal (S2C 0x065 turning the player round): the
            // screen comes back and the player must walk out and back in.
            if (_zoneLines.PendingId != null && !ZoneTransitionPending && _parser.LocalPlayer.PositionCorrectionCount != _zoneLineCorrectionMark)
            {
                GordianLog.Info(LogCategories.Zone, $"Zone line '{_zoneLines.PendingId}' refused by the server.");
                _zoneLines.CancelPending();
            }
            bool canSend = CurrentState == SessionState.ActiveInWorld && !ZoneTransitionPending
                && !_parser.LocalPlayer.IsMovementLocked && world.EventZoneId == 0;
            var line = _zoneLines.Update(world.CurrentZoneId, world.Collision?.ZoneLineVolumes, position, canSend,
                System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
            if (line is not { } crossing) return;
            _zoneLineCorrectionMark = _parser.LocalPlayer.PositionCorrectionCount;

            GordianLog.Info(LogCategories.Zone, $"Entered zone line '{crossing.Id}' in zone {world.CurrentZoneId} at ({position.X:F2}, {position.Y:F2}, {position.Z:F2}); requesting the zone change.");
            Task request = crossing.Id == Gordian.Core.World.Collision.ZoneLines.MogHouseExitId
                ? RequestMogHouseExitAsync(MogHouseExitBit.Default, MogHouseExitMode.AreaEnteredFrom)
                : RequestZoneTransitionByZonelineAsync(crossing.Id);
            _ = request.ContinueWith(t => GordianLog.Warn(LogCategories.Zone, $"Zone line request failed: {t.Exception?.GetBaseException().Message}"),
                TaskContinuationOptions.OnlyOnFaulted);
        }

        /// <summary>
        /// Writes C2S 0x015 for the player's current state into <paramref name="destination"/>: position, heading,
        /// <paramref name="moveFrame"/>, and from <see cref="LocalPlayerState"/> the main target as <c>facetarget</c> and the
        /// server's mode bits reflected back (#723).
        /// </summary>
        private void WritePos(Span<byte> destination, ushort sequenceId, ushort moveFrame) =>
            LifecycleOutboundPackets.BuildPos(destination, sequenceId, PositionX, PositionY, PositionZ, Direction, moveFrame, _parser.LocalPlayer);

        private async Task TriggerImmediatePosUpdateAsync()
        {
            try
            {
                if (CurrentState != SessionState.ActiveInWorld && CurrentState != SessionState.LoadingWorldData) return;
                if (_udpSocket == null || _serverEndpoint == null) return;

                byte[] posPacket = LifecycleOutboundPackets.BuildPos(sequenceId: 0, PositionX, PositionY, PositionZ, Direction, _moveFrame, _parser.LocalPlayer);

                await QueueChunkAsync(posPacket, isHighPriority: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Net, "Immediate position update flush failed", ex);
            }
        }

        /// <summary>
        /// Establishes the non-blocking UDP socket and initializes background processing worker tasks.
        /// </summary>
        public async Task ConnectAsync()
        {
            if (CurrentState != SessionState.Disconnected && CurrentState != SessionState.ConnectingToGameServer)
            {
                throw new InvalidOperationException("This network session is already active or processing an authentication task.");
            }

            _cts = new CancellationTokenSource();
            Volatile.Write(ref _sessionEndingFlag, 0);
            _positionUpdatesSuspended = false;
            Volatile.Write(ref _lastServerTrafficTimestamp, _time.GetTimestamp());
            SetConnectionLost(false);
            _parser.LifecycleModule.ClearPendingLogout();

            try
            {
                CurrentState = SessionState.ConnectingToGameServer;

                // Resolve target server IP
                IPAddress targetIp;
                if (!IPAddress.TryParse(_serverAddress, out targetIp!))
                {
                    IPAddress[] addresses = await Dns.GetHostAddressesAsync(_serverAddress, _cts.Token).ConfigureAwait(false);
                    if (addresses.Length == 0)
                    {
                        throw new SocketException((int)SocketError.HostNotFound);
                    }
                    targetIp = addresses[0];
                }

                _serverEndpoint = new IPEndPoint(targetIp, _serverPort);
                _parser.Search.ConfigureDefault(targetIp.ToString());
                _udpSocket = new Socket(_serverEndpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp);

                // On Windows, disable SIO_UDP_CONNRESET so ICMP Port Unreachable packets do not trigger WSAECONNRESET (10054)
                if (OperatingSystem.IsWindows())
                {
                    const int SIO_UDP_CONNRESET = -1744830452;
                    try
                    {
                        _udpSocket.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
                    }
                    catch
                    {
                        // Non-critical if unsupported by network interface
                    }
                }

                // Bind client socket to any available local port
                EndPoint localBind = new IPEndPoint(_serverEndpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                _udpSocket.Bind(localBind);

                GordianLog.Info(LogCategories.Net, $"UDP socket bound to {_udpSocket.LocalEndPoint}. Target map server: {_serverEndpoint}. Send cycle: {Profile.SendCycle} ({SendInterval.TotalMilliseconds:0} ms).");

                // Launch parallel background workers before transmitting initial datagram
                _readTask = Task.Run(() => InboundNetworkReadLoopAsync(_udpSocket, _cts.Token), _cts.Token);
                _writeFlushTask = Task.Run(() => OutboundNetworkFlushLoopAsync(_udpSocket, _cts.Token), _cts.Token);

                // Send the initial unencrypted 0x00A login handshake datagram with retransmission
                if (CharacterId != 0 || !string.IsNullOrEmpty(CharacterName))
                {
                    _clientPacketIdSequence = 1;
                    _zoneChanges = 0;
                    ArmWireTrace();
                    Array.Clear(_serverState);
                    _parser.LifecycleModule.ResetMapHandshake();
                    byte[] loginDatagram = BuildLoginDatagram();

                    ReadOnlySpan<byte> loginSubPacket = loginDatagram.AsSpan(HandshakePackets.FfxiHeaderSize, HandshakePackets.LoginSubPacketSize);
                    _parser.LogPacket(PacketDirection.Outbound, 0x00A, _clientPacketIdSequence, loginSubPacket);

                    CurrentState = SessionState.ExchangingCryptoKeys;
                    int generation = BeginLoginGeneration();

                    // Periodically retransmit 0x00A until the server's S2C 0x00A answers it or the session moves to ActiveInWorld
                    _ = Task.Run(async () =>
                    {
                        GordianLog.SetFlowScope(LogScope);
                        int attempt = 0;
                        while (!_cts.IsCancellationRequested && CurrentState == SessionState.ExchangingCryptoKeys && ShouldResendLogin(generation) && attempt < 25)
                        {
                            attempt++;
                            GordianLog.Debug(LogCategories.Net, $"Transmitting 0x00A login handshake attempt #{attempt} ({loginDatagram.Length} bytes) to {_serverEndpoint} for '{CharacterName}' (ID: {CharacterId})...");
                            try
                            {
                                await _udpSocket.SendToAsync(loginDatagram, SocketFlags.None, _serverEndpoint, _cts.Token).ConfigureAwait(false);
                                _performance.RecordOutboundDatagram(loginDatagram.Length);
                            }
                            catch (Exception ex)
                            {
                                GordianLog.Warn(LogCategories.Net, $"Failed to send 0x00A attempt #{attempt}: {ex.Message}");
                                break;
                            }

                            // Wait 500ms between attempts for server to process and respond
                            try
                            {
                                await Task.Delay(500, _cts.Token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                break;
                            }
                        }
                    }, _cts.Token);
                }
            }
            catch (Exception)
            {
                Disconnect();
                throw;
            }
        }

        /// <summary>
        /// Bitpacks a logical command chunk into the outbound staging buffer queue thread-safely. Flagged as high priority,
        /// it goes at once at PacketFlow's cycle; at retail's it waits for the next cycle datagram like everything else,
        /// except the 0x011 that answers S2C 0x00A, the one packet retail sends between cycles (#991). That 0x011 restarts
        /// the cycle and starts the zone-in hold (<see cref="ZoneInHoldCycles"/>).
        /// </summary>
        public async Task QueueChunkAsync(ReadOnlyMemory<byte> chunkData, bool isHighPriority = false)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            ushort packetId = chunkData.Length >= 2 ? (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(chunkData.Span) & 0x1FF) : (ushort)0;
            if (chunkData.Length >= 2)
            {
                if (!MaySend(packetId))
                {
                    GordianLog.Debug(LogCategories.Net, $"Dropped outbound 0x{packetId:X3}: {(SessionEnding ? "the session is logging out" : "position updates are suspended")}.");
                    return;
                }
            }

            if (OutboundChunkOverride != null)
            {
                await OutboundChunkOverride(chunkData, isHighPriority).ConfigureAwait(false);
                return;
            }

            if (CurrentState == SessionState.Disconnected || _udpSocket == null || _serverEndpoint == null)
            {
                throw new InvalidOperationException("Cannot queue action payloads; the network socket is disconnected.");
            }

            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_currentBufferLength + chunkData.Length > _outboundQueueBuffer.Length)
                {
                    throw new InvalidOperationException("Outbound staging queue buffer overflow.");
                }

                chunkData.Span.CopyTo(_outboundQueueBuffer.AsSpan(_currentBufferLength));
                _currentBufferLength += chunkData.Length;

                bool retailCycle = Profile.SendCycle == SendCycle.Retail;
                bool zoneIn = retailCycle && packetId == 0x011;
                if (isHighPriority && (!retailCycle || zoneIn))
                {
                    await FlushBundledPacketAsync(_udpSocket, _serverEndpoint, _cts!.Token).ConfigureAwait(false);
                }
                if (zoneIn && isHighPriority) StartZoneInHoldLocked();
            }
            finally
            {
                _writeLock.Release();
            }
        }

        /// <summary>
        /// Consolidates, compresses, encrypts, and transmits all bundled staging chunks down the UDP socket.
        /// </summary>
        private async Task FlushBundledPacketAsync(Socket socket, EndPoint remoteEndpoint, CancellationToken token, bool closingDatagram = false)
        {
            // The goodbye datagrams after a retail logout go out although the session is ending, and keep a repeated
            // 0x00D's original sync (see SendRetailLogoutGoodbye).
            if (!closingDatagram) DropRefusedQueuedSubPackets();
            bool sendEmpty = _emptyDatagramQueued;
            _emptyDatagramQueued = false;
            if (_currentBufferLength == 0 && !sendEmpty) return;

            try
            {
                using var scratchBuffer = new PacketBuffer(MaxDatagramSize);

                // 1. Advance client packet sequence number
                ushort clientSeq = ++_clientPacketIdSequence;

                // 2. Patch sequenceId (offset 2..3) of each bundled sub-packet with clientSeq and log outbound subpacket
                int subOffset = 0;
                int outboundSubPacketCount = 0;
                while (subOffset + 4 <= _currentBufferLength)
                {
                    int subSize = (_outboundQueueBuffer[subOffset + 1] & 0xFE) * 2;
                    if (subSize < 4 || subOffset + subSize > _currentBufferLength) break;

                    if (!closingDatagram || BinaryPrimitives.ReadUInt16LittleEndian(_outboundQueueBuffer.AsSpan(subOffset + 2, 2)) == 0)
                        BinaryPrimitives.WriteUInt16LittleEndian(_outboundQueueBuffer.AsSpan(subOffset + 2, 2), clientSeq);

                    ushort rawTypeAndSize = BinaryPrimitives.ReadUInt16LittleEndian(_outboundQueueBuffer.AsSpan(subOffset, 2));
                    ushort packetId = (ushort)(rawTypeAndSize & 0x1FF);
                    ReadOnlySpan<byte> fullSubPacket = _outboundQueueBuffer.AsSpan(subOffset, subSize);
                    _parser.LogPacket(PacketDirection.Outbound, packetId, clientSeq, fullSubPacket);

                    outboundSubPacketCount++;
                    subOffset += subSize;
                }

                ReadOnlySpan<byte> bundledChunks = _outboundQueueBuffer.AsSpan(0, _currentBufferLength);

                // 3. Compress the bundled sub-packets starting after 28-byte FFXI header
                Span<byte> compressionDestination = scratchBuffer.WritableData.Slice(FfxiHeaderSize);
                int compressedBytes = _codec.Compress(bundledChunks, compressionDestination);

                // 4. Build 28-byte FFXI header
                // Byte 0..1: ClientPacketId (Client outgoing sequence)
                // Byte 2..3: ServerPacketId (ACK of last received server packet)
                Span<byte> headerSpan = scratchBuffer.WritableData.Slice(0, FfxiHeaderSize);
                headerSpan.Clear();

                BinaryPrimitives.WriteUInt16LittleEndian(headerSpan.Slice(0, 2), clientSeq);
                BinaryPrimitives.WriteUInt16LittleEndian(headerSpan.Slice(2, 2), Volatile.Read(ref _serverPacketIdSequence));

                long sentAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (RetailMapProtocol)
                {
                    lock (_serverState) RetailMapPackets.WriteHeader(headerSpan, sentAtMs, _serverState, RetailClientAddress);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(headerSpan.Slice(8, 4), (uint)(sentAtMs / 1000));
                }

                if (_outboundWireTrace > 0)
                {
                    _outboundWireTrace--;
                    GordianLog.Debug(LogCategories.Wire, $"Map datagram out Seq={clientSeq}: header {Convert.ToHexString(headerSpan)}, " +
                        $"{_currentBufferLength} sub-packet bytes compressed to {compressedBytes}: {Convert.ToHexString(bundledChunks)}");
                }

                // 5. Encrypt and sign payload + trailing MD5 hash in-place
                int datagramLength = _parser.CryptoSuite.EncryptAndSign(
                    scratchBuffer.WritableData,
                    FfxiHeaderSize,
                    compressedBytes
                );

                // 6. Send datagram over UDP wire
                ReadOnlyMemory<byte> datagramMemory = scratchBuffer.WritableMemory.Slice(0, datagramLength);
                await socket.SendToAsync(datagramMemory, SocketFlags.None, remoteEndpoint, token).ConfigureAwait(false);
                _performance.RecordOutboundDatagram(datagramLength);
                if (outboundSubPacketCount > 0)
                {
                    _performance.RecordOutboundPackets(outboundSubPacketCount);
                }
                GordianLog.Debug(LogCategories.Net, $"Outbound UDP datagram transmitted: Seq={clientSeq}, Ack={Volatile.Read(ref _serverPacketIdSequence)}, {datagramLength} bytes to {remoteEndpoint}");
            }
            finally
            {
                _currentBufferLength = 0;
            }
        }

        /// <summary>
        /// Restarts the cycle at the zone-in's 0x011 and holds the next datagrams back by <see cref="ZoneInHoldCycles"/>.
        /// Call under <see cref="_writeLock"/>.
        /// </summary>
        private void StartZoneInHoldLocked()
        {
            Volatile.Write(ref _cycleAnchor, _time.GetTimestamp());
            Interlocked.Increment(ref _cycleRestarts);
            _zoneInHoldStage = 0;
            _holdUntilCycle = ZoneInHoldCycles[0];
            GordianLog.Debug(LogCategories.Net, $"Zone-in 0x011 sent: holding datagrams for {ZoneInHoldCycles[0]}, {string.Join(", ", ZoneInHoldCycles[1..])} cycles.");
        }

        /// <summary>
        /// Whether cycle <paramref name="cycle"/> sends (call under <see cref="_writeLock"/>): false while the zone-in hold
        /// lasts. A cycle that sends moves the hold on to its next, shorter gap. Counted in cycles, not wakes, so a wake
        /// a stall delays past a cycle does not lengthen the hold.
        /// </summary>
        private bool TakeCycleLocked(long cycle)
        {
            if (_zoneInHoldStage >= ZoneInHoldCycles.Length) return true;
            if (cycle < _holdUntilCycle) return false;
            _zoneInHoldStage++;
            if (_zoneInHoldStage < ZoneInHoldCycles.Length) _holdUntilCycle = cycle + ZoneInHoldCycles[_zoneInHoldStage];
            return true;
        }

        /// <summary>
        /// Waits for the next cycle (<see cref="SendInterval"/>), counted from <see cref="_cycleAnchor"/> rather than from
        /// the last wake, so the cadence does not drift by the flush's own time. Returns false when the cycle was restarted
        /// meanwhile (the caller waits again).
        /// </summary>
        private async Task<bool> WaitForCycleAsync(CancellationToken token)
        {
            int restarts = Volatile.Read(ref _cycleRestarts);
            if (restarts != _loopRestarts)
            {
                _loopRestarts = restarts;
                _loopCycle = 0;
            }
            long anchor = Volatile.Read(ref _cycleAnchor);
            double interval = SendInterval.TotalSeconds;
            double elapsed = _time.GetElapsedTime(anchor).TotalSeconds;
            // The next cycle after the last one sent and after now: a stall past several cycles sends once, not a burst, and
            // a timer that wakes a little early does not send the same cycle twice.
            long cycle = Math.Max(_loopCycle + 1, (long)Math.Floor(elapsed / interval) + 1);
            double wait = cycle * interval - elapsed;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait * 1000)), _time, token).ConfigureAwait(false);
            if (Volatile.Read(ref _cycleRestarts) != restarts) return false;
            _loopCycle = cycle;
            return true;
        }

        /// <summary>The send loop's own count: the restart it counts from and the last cycle it woke for.</summary>
        private int _loopRestarts;
        private long _loopCycle;

        private async Task OutboundNetworkFlushLoopAsync(Socket socket, CancellationToken token)
        {
            GordianLog.SetFlowScope(LogScope);
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        if (!await WaitForCycleAsync(token).ConfigureAwait(false)) continue;

                        // May end the session (server silent past the timeout); the loop then stops on the cancelled token.
                        CheckServerSilence();
                        if (SessionEnding || token.IsCancellationRequested) continue;

                        if (_serverEndpoint == null) continue;

                        await _writeLock.WaitAsync(token).ConfigureAwait(false);
                        try
                        {
                            // A zone-in 0x011 that restarted the cycle after this wake owns the hold: this old cycle sends nothing.
                            if (Volatile.Read(ref _cycleRestarts) != _loopRestarts || !TakeCycleLocked(_loopCycle)) continue;
                            // The cycle after the event's start still carries a 0x015; the hold applies from the next one.
                            bool eventRunsThisCycle = Profile.SendCycle == SendCycle.Retail && _parser.Progression.IsEventRunning;
                            if (!eventRunsThisCycle) Volatile.Write(ref _eventPositionHold, false);

                            // In ActiveInWorld or LoadingWorldData, ensure the 0x015 GP_CLI_POS keepalive heartbeat
                            // is bundled into outbound transmission with the active MoveFlame.
                            // Not while the character is leaving this map server (S2C 0x00B) or before the next one's login.
                            // Retail sends no 0x015 before the server's 0x008: only 0x011, then the 0x00C batch (spec v2.1.24 section 4.6.4).
                            if ((CurrentState == SessionState.ActiveInWorld || (CurrentState == SessionState.LoadingWorldData && !RetailMapProtocol)) && MaySend(0x015))
                            {
                                // Pull latest position, heading, and locomotion speed from WorldState if available
                                if (_parser.LocalPlayer.ServerId != 0 &&
                                    _parser.World.TryGetByServerId(_parser.LocalPlayer.ServerId, out var localEnt) &&
                                    localEnt != null)
                                {
                                    PositionX = localEnt.Position.X;
                                    PositionY = localEnt.Position.Y;
                                    PositionZ = localEnt.Position.Z;
                                    Direction = localEnt.Direction;

                                    bool isMoving = localEnt.Speed > 0;
                                    bool wasMoving = _isMoving;
                                    _isMoving = isMoving;

                                    if (isMoving)
                                    {
                                        if (!wasMoving || _movementStartTimestamp == 0)
                                        {
                                            _movementStartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                                            _moveFrame = InitialRunCount;
                                        }
                                        else
                                        {
                                            double elapsedSec = System.Diagnostics.Stopwatch.GetElapsedTime(_movementStartTimestamp).TotalSeconds;
                                            _moveFrame = (ushort)(InitialRunCount + (uint)(elapsedSec * 60.0));
                                            if (_moveFrame <= 1) _moveFrame = InitialRunCount;
                                        }
                                    }
                                    else
                                    {
                                        _movementStartTimestamp = 0;
                                        _moveFrame = StationaryRunCount;
                                    }
                                }
                                else
                                {
                                    _movementStartTimestamp = 0;
                                    _isMoving = false;
                                    _moveFrame = StationaryRunCount;
                                }

                                // Check if a 0x015 packet is already queued in the outbound buffer
                                bool hasPosPacket = false;
                                int scanOffset = 0;
                                while (scanOffset + 4 <= _currentBufferLength)
                                {
                                    ushort rawHeader = BinaryPrimitives.ReadUInt16LittleEndian(_outboundQueueBuffer.AsSpan(scanOffset, 2));
                                    ushort packetId = (ushort)(rawHeader & 0x1FF);
                                    if (packetId == 0x015)
                                    {
                                        hasPosPacket = true;
                                        break;
                                    }
                                    int subSize = (_outboundQueueBuffer[scanOffset + 1] & 0xFE) * 2;
                                    if (subSize < 4 || scanOffset + subSize > _currentBufferLength) break;
                                    scanOffset += subSize;
                                }

                                if (hasPosPacket && scanOffset + LifecycleOutboundPackets.PosSubPacketSize <= _currentBufferLength)
                                {
                                    // Overwrite the queued 0x015 in place with the latest state; FlushBundledPacketAsync stamps its sequence.
                                    WritePos(_outboundQueueBuffer.AsSpan(scanOffset, LifecycleOutboundPackets.PosSubPacketSize), sequenceId: 0, _moveFrame);
                                }
                                else if (!hasPosPacket)
                                {
                                    if (_currentBufferLength + LifecycleOutboundPackets.PosSubPacketSize <= MaxDatagramSize)
                                    {
                                        // Written straight into the queue; FlushBundledPacketAsync stamps its sequence.
                                        WritePos(_outboundQueueBuffer.AsSpan(_currentBufferLength, LifecycleOutboundPackets.PosSubPacketSize), sequenceId: 0, _moveFrame);
                                        _currentBufferLength += LifecycleOutboundPackets.PosSubPacketSize;
                                    }
                                }
                            }
                            else if (CurrentState == SessionState.ActiveInWorld && !_positionUpdatesSuspended && _zoneLines.PendingId != null)
                            {
                                QueueKeepAliveLocked();
                            }
                            else if (CurrentState == SessionState.ActiveInWorld && EventHoldsPosition && _currentBufferLength == 0)
                            {
                                // Retail keeps its cycle through an event with datagrams that carry no sub-packet (#991).
                                _emptyDatagramQueued = true;
                            }

                            await FlushBundledPacketAsync(socket, _serverEndpoint, token).ConfigureAwait(false);
                            if (eventRunsThisCycle) Volatile.Write(ref _eventPositionHold, true);
                        }
                        finally
                        {
                            _writeLock.Release();
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        GordianLog.Error(LogCategories.Net, "Transient error in outbound flush loop", ex);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Net, "Outbound UDP flush failure", ex);
            }
        }

        private async Task InboundNetworkReadLoopAsync(Socket socket, CancellationToken token)
        {
            GordianLog.SetFlowScope(LogScope);
            const int readBufferSize = 2048;

            try
            {
                EndPoint anySender = new IPEndPoint(IPAddress.Any, 0);
                GordianLog.Debug(LogCategories.Net, $"InboundNetworkReadLoopAsync started on local endpoint {socket.LocalEndPoint}");
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        using var packetBuffer = new PacketBuffer(readBufferSize);
                        SocketReceiveFromResult result = await socket.ReceiveFromAsync(
                            packetBuffer.WritableMemory,
                            SocketFlags.None,
                            anySender,
                            token
                        ).ConfigureAwait(false);

                        if (result.ReceivedBytes == 0)
                        {
                            GordianLog.Warn(LogCategories.Net, $"Inbound UDP datagram of 0 bytes received from {result.RemoteEndPoint}; ignoring.");
                            continue;
                        }

                        GordianLog.Debug(LogCategories.Net, $"Inbound UDP datagram received: {result.ReceivedBytes} bytes from {result.RemoteEndPoint}");
                        if (RetailMapProtocol && result.ReceivedBytes >= FfxiHeaderSize)
                        {
                            lock (_serverState) packetBuffer.WritableData.Slice(0x0C, 16).CopyTo(_serverState);
                        }
                        if (_inboundWireTrace > 0 && result.ReceivedBytes >= FfxiHeaderSize)
                        {
                            _inboundWireTrace--;
                            ReadOnlySpan<byte> inHeader = packetBuffer.WritableData.Slice(0, FfxiHeaderSize);
                            GordianLog.Debug(LogCategories.Wire, $"Map datagram in Seq={BinaryPrimitives.ReadUInt16LittleEndian(inHeader)}, " +
                                $"acks our Seq={BinaryPrimitives.ReadUInt16LittleEndian(inHeader[2..])}: header {Convert.ToHexString(inHeader)}");
                        }
                        _performance.RecordInboundDatagram(result.ReceivedBytes);

                        Span<byte> activeChunk = packetBuffer.WritableData.Slice(0, result.ReceivedBytes);
                        ProcessInboundDatagram(activeChunk);
                    }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                    {
                        // On Windows UDP, ICMP Port Unreachable throws WSAECONNRESET (10054).
                        // Ignore it and continue waiting for incoming server datagrams.
                        GordianLog.Debug(LogCategories.Net, "Ignored UDP ICMP ConnectionReset (10054); awaiting server datagram...");
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        GordianLog.Error(LogCategories.Net, "Inbound UDP packet processing error inside loop", ex);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                GordianLog.Debug(LogCategories.Net, "InboundNetworkReadLoopAsync cancelled via CancellationToken.");
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Net, "Inbound UDP read loop failure", ex);
            }
            finally
            {
                GordianLog.Debug(LogCategories.Net, $"InboundNetworkReadLoopAsync finally block reached. CurrentState={CurrentState}, TokenCancelled={token.IsCancellationRequested}");
                CurrentState = SessionState.Disconnecting;
                ExecuteSocketCleanup();
                CurrentState = SessionState.Disconnected;
            }
        }

        /// <summary>
        /// Handles incoming server UDP datagrams: tracks server sequence IDs, acknowledges packets,
        /// drops retransmitted duplicates via sliding window bitmask, and dispatches sub-packets.
        /// Returns true if the datagram was processed and parsed, or false if dropped as a duplicate or invalid.
        /// </summary>
        public bool ProcessInboundDatagram(Span<byte> activeChunk)
        {
            if (activeChunk.Length < 2)
            {
                return false;
            }

            ushort newSeq = BinaryPrimitives.ReadUInt16LittleEndian(activeChunk.Slice(0, 2));

            // Mid zone transition, stragglers from the old map server (which restarts nothing and keeps its own
            // sequence numbers) still arrive. Only a datagram that parses with the new zone's key may set the new
            // server's sequence baseline and our ACK; otherwise the new server's packets (starting again at 1) would
            // look ancient and be discarded as duplicates.
            if (ZoneTransitionPending)
            {
                // Until the key has advanced, anything arriving is still old-zone traffic.
                if (!_zoneKeyAdvanced) return false;

                bool accepted = ProcessFirstDatagram(activeChunk, newSeq);
                if (accepted)
                {
                    RecordServerTraffic();
                    ResetSequenceTracking();
                    CheckAndTrackSequence(newSeq);
                    ZoneTransitionPending = false;
                    GordianLog.Info(LogCategories.Net, $"First datagram from the new map server accepted (Seq={newSeq}); zone transition complete.");
                }
                return accepted;
            }

            // The same before the map server's first datagram has verified: a datagram we cannot decrypt (a wrong key, or
            // a key candidate not yet locked in) must not set the sequence baseline, or the server's retransmissions of it
            // would all be dropped as duplicates (seen when LandSandBoat changed its key scheme, 2026-10-12).
            if (CurrentState == SessionState.ExchangingCryptoKeys)
            {
                bool accepted = ProcessFirstDatagram(activeChunk, newSeq);
                if (accepted)
                {
                    RecordServerTraffic();
                    ResetSequenceTracking();
                    CheckAndTrackSequence(newSeq);
                    CurrentState = SessionState.LoadingWorldData;
                }
                return accepted;
            }

            Volatile.Write(ref _serverPacketIdSequence, newSeq);

            if (EnableSequenceDeduplication && CheckAndTrackSequence(newSeq))
            {
                _performance.RecordDuplicateDatagram();
                GordianLog.Debug(LogCategories.Net, $"Dropped retransmitted/duplicate server datagram Seq={newSeq}. ACK updated.");
                return false;
            }

            bool parsed = _parser.ProcessIncomingChunk(activeChunk);
            if (parsed) RecordServerTraffic();

            if (parsed && CurrentState == SessionState.ExchangingCryptoKeys)
            {
                CurrentState = SessionState.LoadingWorldData;
            }

            return parsed;
        }

        /// <summary>
        /// Parses a map server's first datagram with our ack already set to its sequence, so that a packet its handlers send
        /// at once (the retail 0x011 answer to 0x00A) acknowledges it: retail's answer carries Seq 2 / Ack 1 (spec v2.1.24
        /// section 4.6.4), and ours went out with Ack 0 when the ack was written after parsing. The old ack comes back if
        /// the datagram does not decrypt (a straggler or a wrong key candidate).
        /// </summary>
        private bool ProcessFirstDatagram(Span<byte> activeChunk, ushort newSeq)
        {
            ushort previous = Volatile.Read(ref _serverPacketIdSequence);
            Volatile.Write(ref _serverPacketIdSequence, newSeq);
            // A new map server numbers its sub-packets' sync afresh: none of them is a resend of the old server's.
            RetailResendFilter previousFilter = _parser.ResendFilter;
            _parser.ResendFilter = new RetailResendFilter();
            bool accepted = _parser.ProcessIncomingChunk(activeChunk);
            if (!accepted)
            {
                Volatile.Write(ref _serverPacketIdSequence, previous);
                _parser.ResendFilter = previousFilter;
            }
            return accepted;
        }

        private bool CheckAndTrackSequence(ushort seq)
        {
            if (!_hasProcessedAnySequence)
            {
                _lastProcessedSequence = seq;
                _sequenceHistoryBitmask = 1UL;
                _hasProcessedAnySequence = true;
                return false;
            }

            short diff = unchecked((short)(seq - _lastProcessedSequence));

            if (diff > 0)
            {
                if (diff > 1)
                {
                    _performance.RecordSequenceDiscrepancy();
                }

                if (diff < 64)
                {
                    _sequenceHistoryBitmask = (_sequenceHistoryBitmask << diff) | 1UL;
                }
                else
                {
                    _sequenceHistoryBitmask = 1UL;
                }

                _lastProcessedSequence = seq;
                return false;
            }
            else
            {
                int age = -diff;
                if (age < 64)
                {
                    ulong bit = 1UL << age;
                    if ((_sequenceHistoryBitmask & bit) != 0)
                    {
                        return true; // Already processed! Retransmitted duplicate!
                    }

                    _sequenceHistoryBitmask |= bit;
                    return false;
                }

                return true; // Older than sliding window (age >= 64); treat as obsolete duplicate
            }
        }

        private void ResetSequenceTracking()
        {
            _lastProcessedSequence = 0;
            _hasProcessedAnySequence = false;
            _sequenceHistoryBitmask = 0;
        }

        private volatile bool _zoneTransitionPending;
        private volatile bool _zoneKeyAdvanced;

        /// <summary>
        /// True from the start of a zone transition until the first datagram from the new map server is accepted.
        /// </summary>
        public bool ZoneTransitionPending
        {
            get => _zoneTransitionPending;
            private set => _zoneTransitionPending = value;
        }

        private async Task HandleZoneTransitionAsync(IPAddress targetIp, ushort targetPort)
        {
            try
            {
                IPAddress resolvedIp = targetIp;
                if (resolvedIp.Equals(IPAddress.Any) || resolvedIp.ToString() == "0.0.0.0")
                {
                    if (_serverEndpoint is IPEndPoint currentIpep)
                    {
                        resolvedIp = currentIpep.Address;
                    }
                    else if (IPAddress.TryParse(_serverAddress, out var parsed))
                    {
                        resolvedIp = parsed;
                    }
                }

                int resolvedPort = targetPort != 0 ? targetPort : _serverPort;
                await PerformZoneTransitionAsync(resolvedIp, resolvedPort).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Net, "Unhandled exception during zone transition handling", ex);
            }
        }

        /// <summary>
        /// Dynamically transitions the active network session to a target map server:
        /// re-targeting the UDP endpoint, advancing the Blowfish cipher key, resetting packet sequences,
        /// and re-executing the 0x00A login handshake seamlessly without dropping session state.
        /// </summary>
        public async Task PerformZoneTransitionAsync(IPAddress targetIp, int targetPort, CancellationToken ct = default)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            GordianLog.Info(LogCategories.Net, $"Starting dynamic zone transition to {targetIp}:{targetPort} for character '{CharacterName}'...");
            _zoneKeyAdvanced = false;
            ZoneTransitionPending = true;
            CurrentState = SessionState.LoadingWorldData;
            World.Clear();
            ZoneTransitionStarted?.Invoke(targetIp, targetPort);

            await _writeLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                _serverAddress = targetIp.ToString();
                _serverPort = targetPort;
                _serverEndpoint = new IPEndPoint(targetIp, targetPort);
                _currentBufferLength = 0;

                // Advance cryptographic session key (LandSandBoat adds 2 to the fifth 32-bit key word)
                bool advanced = _parser.CryptoSuite.AdvanceZoneKey();
                _zoneChanges++;
                GordianLog.Debug(LogCategories.Net, $"Session crypto key advanced for zone transition: {advanced}");

                // Reset packet sequence numbers for new map server
                _clientPacketIdSequence = 1;
                Volatile.Write(ref _serverPacketIdSequence, (ushort)0);
                ArmWireTrace();
                Array.Clear(_serverState);
                _parser.LifecycleModule.ResetMapHandshake();
                ResetSequenceTracking();
                _zoneKeyAdvanced = true;
            }
            finally
            {
                _writeLock.Release();
            }

            // Transmit unencrypted 0x00A login datagram with retransmission loop to target map server
            if (CharacterId != 0 || !string.IsNullOrEmpty(CharacterName))
            {
                byte[] loginDatagram = BuildLoginDatagram();

                ReadOnlySpan<byte> loginSubPacket = loginDatagram.AsSpan(HandshakePackets.FfxiHeaderSize, HandshakePackets.LoginSubPacketSize);
                _parser.LogPacket(PacketDirection.Outbound, 0x00A, _clientPacketIdSequence, loginSubPacket);

                var token = _cts?.Token ?? ct;
                int generation = BeginLoginGeneration();
                _ = Task.Run(async () =>
                {
                    GordianLog.SetFlowScope(LogScope);
                    int attempt = 0;
                    // Until the S2C 0x00A login answers it (#541), the state moves on, or a later zone change starts its own loop.
                    while (!token.IsCancellationRequested && CurrentState == SessionState.LoadingWorldData && ShouldResendLogin(generation) && attempt < 25)
                    {
                        attempt++;
                        GordianLog.Debug(LogCategories.Net, $"Transmitting zone transition 0x00A attempt #{attempt} ({loginDatagram.Length} bytes) to {_serverEndpoint} for '{CharacterName}' (ID: {CharacterId})...");
                        try
                        {
                            if (_udpSocket != null && _serverEndpoint != null)
                            {
                                await _udpSocket.SendToAsync(loginDatagram, SocketFlags.None, _serverEndpoint, token).ConfigureAwait(false);
                            }
                        }
                        catch (Exception ex)
                        {
                            GordianLog.Warn(LogCategories.Net, $"Failed to send zone transition 0x00A attempt #{attempt}: {ex.Message}");
                            break;
                        }

                        try
                        {
                            await Task.Delay(500, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }, token);
            }
        }

        // #541: each C2S 0x00A login (the first one and each zone change's) gets a generation; its resend loop runs only while
        // it is the latest and the S2C 0x00A answering it has not been handled.
        private int _loginGeneration;
        private int _loginAnsweredGeneration;

        /// <summary>Starts a new C2S 0x00A login generation (a new resend loop) and returns it.</summary>
        private int BeginLoginGeneration() => Interlocked.Increment(ref _loginGeneration);

        /// <summary>
        /// True while the latest C2S 0x00A login is unanswered: its resend loop keeps going. The S2C 0x00A login reply ends it
        /// (#541): retail's S2C 0x008, which moves the state on, can come a second or more after it, and every 0x00A resent
        /// meanwhile was answered with another login, which restarted the zone-in event (Mog House event 1083, 2026-11-12).
        /// </summary>
        internal bool LoginAwaitingAnswer => Volatile.Read(ref _loginAnsweredGeneration) != Volatile.Read(ref _loginGeneration);

        private bool ShouldResendLogin(int generation) =>
            Volatile.Read(ref _loginGeneration) == generation && Volatile.Read(ref _loginAnsweredGeneration) != generation;

        /// <summary>Logs the next <see cref="WireTraceDatagrams"/> datagrams each way: headers, and sub-packets both ways.</summary>
        private void ArmWireTrace()
        {
            _outboundWireTrace = _inboundWireTrace = WireTraceDatagrams;
            _parser.SubPacketTrace = WireTraceDatagrams;
        }

        /// <summary>
        /// Transmits a C2S 0x05E MapRect packet requesting to cross a zoneline by FourCC tag.
        /// </summary>
        public Task RequestZoneTransitionByZonelineAsync(string rectTag)
        {
            ArmWireTrace();
            return _parser.LifecycleModule.RequestZoneChangeAsync(rectTag, PositionX, PositionY, PositionZ, LocalActorIndex);
        }

        /// <summary>
        /// Transmits a C2S 0x05E MapRect packet requesting to cross a zoneline by numeric Rect ID.
        /// </summary>
        public Task RequestZoneTransitionByZonelineAsync(uint rectId)
        {
            ArmWireTrace();
            return _parser.LifecycleModule.RequestZoneChangeAsync(rectId, PositionX, PositionY, PositionZ, LocalActorIndex);
        }

        /// <summary>
        /// Transmits a C2S 0x05E MapRect packet requesting to exit Mog House to a specified city area or mode.
        /// </summary>
        public Task RequestMogHouseExitAsync(MogHouseExitBit exitBit, MogHouseExitMode exitMode)
        {
            ArmWireTrace();
            return _parser.LifecycleModule.RequestMogHouseExitAsync(exitBit, exitMode, PositionX, PositionY, PositionZ, LocalActorIndex);
        }

        /// <summary>
        /// Transmits a C2S 0x0E7 ReqLogout packet requesting logout or shutdown.
        /// </summary>
        public Task RequestLogoutAsync(bool shutdown = false)
        {
            var kind = shutdown ? ReqLogoutKind.Shutdown : ReqLogoutKind.Logout;
            var mode = shutdown ? ReqLogoutMode.ShutdownOn : ReqLogoutMode.LogoutOn;
            return _parser.LifecycleModule.RequestLogoutAsync(mode, kind);
        }

        public void Disconnect()
        {
            GordianLog.Info(LogCategories.Net, $"Disconnect() called directly. CurrentState={CurrentState}");
            if (CurrentState == SessionState.Disconnected) return;

            CurrentState = SessionState.Disconnecting;
            _cts?.Cancel();
            ExecuteSocketCleanup();
            CurrentState = SessionState.Disconnected;
        }

        private void ExecuteSocketCleanup()
        {
            _udpSocket?.Dispose();
            _udpSocket = null;

            _cts?.Dispose();
            _cts = null;

            ResetSequenceTracking();
            Volatile.Write(ref _serverPacketIdSequence, (ushort)0);
        }

        public void Dispose()
        {
            if (_isDisposed) return;

            Disconnect();
            _parser.CryptoSuite.Dispose();
            _writeLock.Dispose();
            _isDisposed = true;
        }
    }
}

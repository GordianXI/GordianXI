// src/Gordian.Core/Network/PacketParser.cs
using System;
using System.Buffers.Binary;
using System.Net;
using System.Diagnostics;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Compression;
using Gordian.Core.Network.Crypto;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Core.Network
{
    /// <summary>
    /// Decrypts, verifies, decompresses, and routes incoming FFXI datagram envelopes and sub-packets.
    /// Delegates sub-packet routing to a direct-indexed O(1) <see cref="PacketDispatcher"/>.
    /// Operates entirely with zero heap allocation per packet frame.
    /// </summary>
    public class PacketParser
    {
        public const int FfxiHeaderSize = 28; // 0x1C bytes

        private readonly IPacketCryptoSuite _cryptoSuite;
        private readonly FfxiCodec _codec;
        private readonly SessionProfile _profile;
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;
        private readonly PacketDispatcher _dispatcher;
        private readonly LifecyclePacketModule _lifecycleModule;
        private readonly WorldState _world;
        private readonly LocalPlayerState _localPlayer;
        private readonly EntityPacketModule _entityModule;
        private readonly ChatPacketModule _chatModule;
        private readonly PartyState _party;
        private readonly PartyPacketModule _partyModule;
        private readonly ProgressionState _progression;
        private readonly ProgressionPacketModule _progressionModule;
        private readonly InventoryState _inventory;
        private readonly InventoryPacketModule _inventoryModule;
        private readonly TreasurePoolState _treasure = new();
        private readonly TreasurePacketModule _treasureModule;
        private readonly CraftingState _crafting = new();
        private readonly CraftingPacketModule _craftingModule;

        private readonly SchedulerState _scheduler = new();
        private readonly SchedulerPacketModule _schedulerModule;
        private readonly DeliveryBoxState _delivery = new();
        private readonly BlacklistState _blacklist = new();
        private readonly SocialState _social = new();
        private readonly SocialPacketModule _socialModule;
        private readonly Search.SearchService _search;
        private readonly PlayerCommandState _commandState = new();
        private readonly PlayerCommandPacketModule _commandModule;
        private readonly LocalPetState _pet = new();
        private readonly LoginDataPacketModule _loginDataModule;
        private readonly CombatState _combat;
        private readonly CombatPacketModule _combatModule;
        private readonly PlayerConfigState _config;
        private readonly ConfigPacketModule _configModule;

        // Reusable scratch buffer for decompression to avoid GC allocations
        private readonly byte[] _decompressionScratch = new byte[8192];

        public PacketParser(
            SessionProfile profile,
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback,
            IPacketCryptoSuite? cryptoSuite = null,
            FfxiCodec? codec = null,
            PacketDispatcher? dispatcher = null,
            WorldState? world = null,
            LocalPlayerState? localPlayer = null,
            PartyState? party = null,
            ProgressionState? progression = null,
            InventoryState? inventory = null,
            CombatState? combat = null)
        {
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));
            _cryptoSuite = cryptoSuite ?? new LegacyBlowfishCryptoSuite();
            _codec = codec ?? FfxiCodec.Default;
            _dispatcher = dispatcher ?? new PacketDispatcher();
            _world = world ?? new WorldState();
            _localPlayer = localPlayer ?? new LocalPlayerState();
            _party = party ?? new PartyState();
            _progression = progression ?? new ProgressionState();
            _inventory = inventory ?? new InventoryState();
            _combat = combat ?? new CombatState();
            _config = new PlayerConfigState();

            _lifecycleModule = new LifecyclePacketModule(_profile, _sendChunkCallback, LogPacket);
            _lifecycleModule.Register(_dispatcher);
            _lifecycleModule.ZoneReceived += zoneId =>
            {
                _world.CurrentZoneId = zoneId;
                _localPlayer.ZoneId = zoneId;
                // Trusts are dismissed by every zone change and the server never tells the client (#373, PartyState.RemoveTrusts).
                int trusts = _party.RemoveTrusts();
                if (trusts > 0) GordianLog.Info(LogCategories.Party, $"Zone-in: dismissed {trusts} Trust(s) from the party.");
                // No event outlives a zone-in: one the client dropped without its 0x05B (a GM !zone mid-event) would otherwise
                // keep commands refused (#1043). A zone-in event starts after this (ZoneInEventReceived).
                if (_progression.ActiveEvent is { } stale)
                {
                    GordianLog.Info(LogCategories.Event, $"Zone-in: event {stale.EventPara} ended without its 0x05B.");
                    _progression.EndEvent();
                }
                // The S2C 0x00A login position (set just before) is settled onto this zone's floor once its collision loads (#350).
                _world.ArrivalPosition = null; // the settle sets it (#1629)
                _localPlayer.RequestGroundSettle();
                // The server resends every container after the zone-in; a visit swaps the Mog Safes for the host's furniture (#509).
                int safeSlots = _inventory.ClearMogSafesForZoneIn();
                if (safeSlots > 0) GordianLog.Debug(LogCategories.Moghouse, $"Zone-in: emptied {safeSlots} Mog Safe slot(s) for the server to resend.");
                // Into or out of the Mog House within the same city changes what is drawn and walked, not the zone (#354).
                _world.RefreshMapZone();
                _world.NotifyZoneEntered(zoneId);
            };
            _lifecycleModule.LoginStatusReceived += status => _localPlayer.ApplyLoginStatus(status);
            _lifecycleModule.ZonesVisitedReceived += table => _progression.UpdateZonesVisited(table);
            _lifecycleModule.WeatherTimingReceived += timing => _world.UpdateWeatherTiming(timing);
            _lifecycleModule.ServerGameTimeReceived += gameTime => _world.Clock.SynchronizeServerTime(gameTime);
            _lifecycleModule.ZoneLoginInfoReceived += info =>
            {
                _world.UpdateZoneLoginInfo(info);
                _world.SubMap.OnZoneLogin(info.SubMapNumber);
                _world.PacketControlCount = S2C_0x005_PacketControl.DefaultPacketCount;
                // MusicNum[5] (day, night, solo battle, party battle, mount) feeds the zone music slots 0-4.
                Span<ushort> musicTable = stackalloc ushort[] { info.MusicDay, info.MusicNight, info.MusicBattleSolo, info.MusicBattleParty, info.MusicMount };
                _world.Music.SetZoneTable(musicTable);
            };
            _lifecycleModule.SubMapNumberRequested += () => _world.SubMap.MarkRequested();
            _lifecycleModule.SubMapNumberReceived += mapNum => _world.SubMap.ReceiveSubMapNumber(mapNum);
            _lifecycleModule.SubMapChangeSent += subMap => _world.SubMap.SetSubMapNumber(subMap);
            _lifecycleModule.PacketControlReceived += count => _world.PacketControlCount = count;
            _lifecycleModule.WeatherReceived += weatherNumber =>
            {
                _world.UpdateWeather(weatherNumber);
            };
            new MusicPacketModule(_world.Music).Register(_dispatcher);
            // A zone-in event runs like a 0x032 event of the player (the zone was set just before, so it reads the new zone's scripts).
            _lifecycleModule.ZoneInEventReceived += evt =>
            {
                _progression.StartEvent(evt.UniqueNo, evt.ActIndex, evt.EventNum, evt.EventPara, evt.Mode, fromZoneIn: true);
            };

            _entityModule = new EntityPacketModule(_world, _localPlayer, _sendChunkCallback, LogPacket, _party);
            _entityModule.Pet = _pet;
            _entityModule.Register(_dispatcher);

            _chatModule = new ChatPacketModule(_sendChunkCallback, LogPacket);
            _chatModule.IsBlacklisted = IsBlacklistedPlayer;
            _chatModule.IsSenderBlacklisted = _blacklist.IsBlacklisted;
            _chatModule.Register(_dispatcher);

            _partyModule = new PartyPacketModule(_party, _sendChunkCallback, LogPacket);
            _partyModule.Register(_dispatcher);

            _progressionModule = new ProgressionPacketModule(_progression, _localPlayer, _sendChunkCallback, LogPacket);
            _progressionModule.Register(_dispatcher);

            _inventoryModule = new InventoryPacketModule(_inventory, _localPlayer, _sendChunkCallback, LogPacket);
            _inventoryModule.Register(_dispatcher);

            _treasureModule = new TreasurePacketModule(_treasure, _localPlayer, _inventory, _sendChunkCallback, LogPacket);
            _treasureModule.Register(_dispatcher);

            _craftingModule = new CraftingPacketModule(_crafting, _sendChunkCallback, LogPacket);
            _craftingModule.Register(_dispatcher);

            _schedulerModule = new SchedulerPacketModule(_scheduler, _world);
            _schedulerModule.Register(_dispatcher);
            _world.ZoneChanged += _ => _scheduler.Clear();

            _socialModule = new SocialPacketModule(_delivery, _blacklist, _social, _inventory, _sendChunkCallback, LogPacket);
            _socialModule.Register(_dispatcher);
            _search = new Gordian.Core.Network.Search.SearchService(_socialModule, _party, _inventory);

            _commandModule = new PlayerCommandPacketModule(_commandState, _world, _sendChunkCallback, LogPacket);
            _commandModule.IsBlacklisted = IsBlacklistedPlayer;
            _commandModule.Register(_dispatcher);

            _loginDataModule = new LoginDataPacketModule(_progression, _localPlayer, _sendChunkCallback, LogPacket);
            _loginDataModule.Register(_dispatcher);

            _combatModule = new CombatPacketModule(_combat, _localPlayer, _sendChunkCallback, LogPacket);
            _combatModule.Register(_dispatcher);

            _configModule = new ConfigPacketModule(_config, _sendChunkCallback, LogPacket);
            _configModule.Register(_dispatcher);

            _dispatcher.UnhandledPacket += (header, payload) =>
            {
                GordianLog.Debug(LogCategories.Net,
                    $"Unhandled Packet ID: 0x{header.PacketId:X3} | Seq: 0x{header.SequenceId:X4} | Size: {header.TotalSize} bytes");
            };
        }

        /// <summary>The session's login profile (keys, character identity) the outgoing packets are built from.</summary>
        internal SessionProfile Profile => _profile;

        /// <summary>Sends one outgoing packet chunk (the bool asks for it to go out at once, which only PacketFlow's send cycle and the
        /// zone-in 0x011 honour, #991).</summary>
        internal Func<ReadOnlyMemory<byte>, bool, Task> SendChunk => _sendChunkCallback;

        /// <summary>
        /// Gets the direct-indexed packet dispatcher used by this parser.
        /// Callers can register domain-specific packet handlers into this dispatcher.
        /// </summary>
        public IPacketDispatcher Dispatcher => _dispatcher;

        /// <summary>
        /// Gets the lifecycle and handshake handler module.
        /// </summary>
        public LifecyclePacketModule LifecycleModule => _lifecycleModule;

        /// <summary>
        /// Gets the thread-safe active game world state.
        /// </summary>
        public WorldState World => _world;

        /// <summary>
        /// Gets the active character statistics and vitals state.
        /// </summary>
        public LocalPlayerState LocalPlayer => _localPlayer;

        /// <summary>
        /// Gets the entity packet handling module.
        /// </summary>
        public EntityPacketModule EntityModule => _entityModule;

        /// <summary>
        /// Gets the communication and chat packet handling module.
        /// </summary>
        public ChatPacketModule ChatModule => _chatModule;

        /// <summary>
        /// Gets the active party and alliance state model.
        /// </summary>
        public PartyState Party => _party;

        /// <summary>
        /// Gets the party packet handling module.
        /// </summary>
        public PartyPacketModule PartyModule => _partyModule;

        /// <summary>
        /// Gets the active story progression, quest, merit, and minigame state model.
        /// </summary>
        public ProgressionState Progression => _progression;

        /// <summary>
        /// Gets the progression, quest, cutscene, and mog house packet handling module.
        /// </summary>
        public ProgressionPacketModule ProgressionModule => _progressionModule;

        /// <summary>
        /// Gets the active multi-container inventory, currency, and trade state model.
        /// </summary>
        public InventoryState Inventory => _inventory;

        /// <summary>
        /// Gets the inventory, trade, shop, and bazaar packet handling module.
        /// </summary>
        public InventoryPacketModule InventoryModule => _inventoryModule;

        /// <summary>
        /// Gets the treasure pool: the 10 slots and the lots on them.
        /// </summary>
        public TreasurePoolState Treasure => _treasure;

        /// <summary>
        /// Gets the treasure pool packet handling module (lot and pass).
        /// </summary>
        public TreasurePacketModule TreasureModule => _treasureModule;

        /// <summary>Gets the crafting state: the last synthesis results and recipes (S2C 0x06F, 0x070, 0x031).</summary>
        public CraftingState Crafting => _crafting;

        /// <summary>Gets the crafting packet handling module (synthesis and recipe requests).</summary>
        public CraftingPacketModule CraftingModule => _craftingModule;

        /// <summary>Gets the actor and magic schedulers the server asked to play (S2C 0x038, 0x03A); decode only.</summary>
        public SchedulerState Scheduler => _scheduler;

        /// <summary>Gets the delivery box: the incoming and outgoing slots as the server described them (S2C 0x04B).</summary>
        public DeliveryBoxState Delivery => _delivery;

        /// <summary>Gets the character's blacklist (S2C 0x041 / 0x042).</summary>
        public BlacklistState Blacklist => _blacklist;

        /// <summary>
        /// Whether the player with this server id is blacklisted: by a 0x041 page's character id, or by its entity's name, as
        /// a name added this session has no character id (#1359).
        /// </summary>
        private bool IsBlacklistedPlayer(uint id) => _blacklist.IsBlacklisted(id)
            || (_blacklist.Count > 0 && _world.TryGetByServerId(id, out var player) && _blacklist.IsBlacklisted(player.Name));

        /// <summary>Gets the world pass, <c>/itemsearch</c>, party group id, party map position and linkshell concierge state.</summary>
        public SocialState Social => _social;

        /// <summary>Gets the search (cache) server service: Auction House lists and histories, <c>/sea</c>, party and linkshell member lists.</summary>
        public Search.SearchService Search => _search;

        /// <summary>Gets the social packet module (delivery box, blacklist, world pass, item search, linkshell items, party id and map positions).</summary>
        public SocialPacketModule SocialModule => _socialModule;

        /// <summary>
        /// Gets the state behind the everyday commands: the emote list, wide scan and proposals.
        /// </summary>
        public PlayerCommandState Commands => _commandState;

        /// <summary>
        /// Gets the everyday command packet module (<c>/heal</c>, <c>/sit</c>, <c>/random</c>, wide scan, votes).
        /// </summary>
        public PlayerCommandPacketModule CommandModule => _commandModule;

        /// <summary>
        /// Gets the local player's personal pet (S2C 0x068).
        /// </summary>
        public LocalPetState Pet => _pet;

        /// <summary>
        /// Gets the login-time data module (mounts, Maze Mongers, Alter Ego points, extended job data and their requests).
        /// </summary>
        public LoginDataPacketModule LoginDataModule => _loginDataModule;

        /// <summary>
        /// Gets the active session combat, targeting, recast, and action history state model.
        /// </summary>
        public CombatState Combat => _combat;

        /// <summary>
        /// Gets the combat, spell casting, ability, and emote packet handling module.
        /// </summary>
        public CombatPacketModule CombatModule => _combatModule;

        /// <summary>
        /// Gets the character configuration module (S2C 0x0B4; C2S 0x0DB / 0x0DC for the config menu's server-side settings).
        /// </summary>
        public ConfigPacketModule ConfigModule => _configModule;

        /// <summary>The server's copy of the character's configuration (flags, chat filters, party languages).</summary>
        public PlayerConfigState ConfigState => _config;

        /// <summary>
        /// Gets or sets the performance and telemetry tracker for recording packet counts and dispatch latency.
        /// </summary>
        public SessionPerformanceTracker? Performance { get; set; }

        /// <summary>
        /// Raised whenever a sub-packet is parsed from an inbound stream or queued for outbound dispatch.
        /// </summary>
        public event EventHandler<PacketLogEntry>? PacketInspected;

        /// <summary>
        /// Raised after every sub-packet of an inbound datagram has been dispatched: lines the client prints only once the
        /// whole datagram is read wait for it (a synthesis result after the same datagram's skill-up message, #1255).
        /// </summary>
        public event Action? DatagramDispatched;

        /// <summary>
        /// Raised when the handshake has fully completed (after GP_SERV_ENTERZONE 0x008 and GP_CLI_NETEND 0x00D).
        /// </summary>
        public event Action? HandshakeCompleted
        {
            add => _lifecycleModule.HandshakeCompleted += value;
            remove => _lifecycleModule.HandshakeCompleted -= value;
        }

        /// <summary>
        /// Raised when player initial position and heading is parsed from GP_SERV_LOGIN (0x00A).
        /// Parameters: x, y, z, dir, actIndex.
        /// </summary>
        public event Action<float, float, float, byte, ushort>? PlayerPositionUpdated
        {
            add => _lifecycleModule.PlayerPositionUpdated += value;
            remove => _lifecycleModule.PlayerPositionUpdated -= value;
        }

        /// <summary>
        /// Raised for every server-set entity position (WPOS 0x05B / 0x065), for any entity in range.
        /// </summary>
        public event Action<WorldPositionUpdate>? WorldPositionReceived
        {
            add => _lifecycleModule.WorldPositionReceived += value;
            remove => _lifecycleModule.WorldPositionReceived -= value;
        }

        /// <summary>
        /// Raised when server confirms current zone ID in GP_SERV_LOGIN (0x00A).
        /// </summary>
        public event Action<ushort>? ZoneReceived
        {
            add => _lifecycleModule.ZoneReceived += value;
            remove => _lifecycleModule.ZoneReceived -= value;
        }

        /// <summary>
        /// Raised when server confirms or updates current weather code in GP_SERV_LOGIN (0x00A) or GP_SERV_WEATHER (0x057).
        /// </summary>
        public event Action<ushort>? WeatherReceived
        {
            add => _lifecycleModule.WeatherReceived += value;
            remove => _lifecycleModule.WeatherReceived -= value;
        }

        /// <summary>
        /// Raised when server transmits initial character visual appearance table and name in GP_SERV_LOGIN (0x00A).
        /// Parameters: uniqueNo (serverId), grapIdTable, characterName.
        /// </summary>
        public event Action<uint, ushort[], string>? LoginAppearanceReceived
        {
            add => _lifecycleModule.LoginAppearanceReceived += value;
            remove => _lifecycleModule.LoginAppearanceReceived -= value;
        }

        /// <summary>
        /// Raised with the local player's model table from GP_SERV_GRAP_LIST (0x051): login, game-ok and every change
        /// to the player's visible equipment or lockstyle.
        /// </summary>
        public event Action<ushort[]>? LocalAppearanceReceived
        {
            add => _lifecycleModule.LocalAppearanceReceived += value;
            remove => _lifecycleModule.LocalAppearanceReceived -= value;
        }

        /// <summary>
        /// Raised when the server responds with a zone transition or logout directive (0x00B).
        /// Parameters: LogoutState, TargetIp, TargetPort, ErrorCode.
        /// </summary>
        public event Action<LogoutState, IPAddress, ushort, uint>? ZoneTransitionReceived
        {
            add => _lifecycleModule.ZoneTransitionReceived += value;
            remove => _lifecycleModule.ZoneTransitionReceived -= value;
        }

        /// <summary>
        /// Controls whether the lifecycle module logs outbound response packets directly.
        /// When false, outbound packets are logged by the network layer on actual transmission.
        /// Defaults to true for standalone parser testing.
        /// </summary>
        public bool LogOutboundOnRoute
        {
            get => _lifecycleModule.LogOutboundOnRoute;
            set
            {
                _lifecycleModule.LogOutboundOnRoute = value;
                _entityModule.LogOutboundOnRoute = value;
                _partyModule.LogOutboundOnRoute = value;
            }
        }

        /// <summary>
        /// Gets the active cryptographic suite configured for this session.
        /// </summary>
        public IPacketCryptoSuite CryptoSuite => _cryptoSuite;

        /// <summary>
        /// Initializes the symmetric session key provided by the server handshake.
        /// </summary>
        public void InitializeSessionCrypto(ReadOnlySpan<byte> key)
        {
            _cryptoSuite.InitializeKey(key);
        }

        /// <summary>
        /// Initializes the session crypto with several possible keys, preferred first; the server's first datagram that
        /// verifies picks one (see <see cref="IPacketCryptoSuite.InitializeKeyCandidates"/>).
        /// </summary>
        public void InitializeSessionCrypto(System.Collections.Generic.IReadOnlyList<SessionKeyCandidate> candidates)
        {
            _cryptoSuite.InitializeKeyCandidates(candidates);
        }

        /// <summary>
        /// Emits an inspected packet event without allocations if no listeners are attached.
        /// </summary>
        public void LogPacket(PacketDirection direction, ushort packetId, ushort sequenceId, ReadOnlySpan<byte> fullSubPacket)
        {
            if (PacketInspected == null) return;

            var entry = new PacketLogEntry
            {
                Timestamp = DateTime.UtcNow,
                Direction = direction,
                PacketId = packetId,
                PacketName = PacketLogEntry.ResolvePacketName(packetId, direction),
                SequenceId = sequenceId,
                Size = fullSubPacket.Length,
                RawBytes = fullSubPacket.ToArray()
            };
            PacketInspected.Invoke(this, entry);
        }

        /// <summary>How many more inbound datagrams log their decompressed sub-packets (the session's wire trace sets it).</summary>
        internal int SubPacketTrace { get; set; }

        /// <summary>How many datagrams after a retail S2C 0x065 move log their sub-packets.</summary>
        internal const int ServerMoveTraceDatagrams = 20;

        /// <summary>
        /// Recognises the sub-packets a retail map server repeats until our ack covers them (#533). LandSandBoat resends
        /// whole datagrams, which the session's sequence window drops, so only a retail session filters
        /// (<see cref="Packets.LifecyclePacketModule.RetailMapHandshake"/>). A new map server gets a new filter.
        /// </summary>
        internal RetailResendFilter ResendFilter { get; set; } = new();

        /// <summary>
        /// Processes an incoming raw UDP datagram buffer.
        /// Performs decryption, MD5 checksum validation, custom zlib decompression,
        /// and iterative sub-packet dispatching via <see cref="PacketDispatcher"/>.
        /// </summary>
        public bool ProcessIncomingChunk(Span<byte> rawPacketBuffer)
        {
            long startTicks = Stopwatch.GetTimestamp();

            // Minimum FFXI datagram envelope: 28-byte header + 16-byte MD5 checksum
            if (rawPacketBuffer.Length < FfxiHeaderSize + 16)
            {
                GordianLog.Debug(LogCategories.Parser, $"Raw datagram buffer too short ({rawPacketBuffer.Length} bytes). Minimum: {FfxiHeaderSize + 16}");
                return false;
            }

            // 1. Decrypt and verify packet integrity via pluggable crypto suite
            int payloadLength;
            if (_cryptoSuite.IsKeyInitialized)
            {
                if (!_cryptoSuite.TryDecryptAndVerify(rawPacketBuffer, FfxiHeaderSize, out payloadLength))
                {
                    GordianLog.Warn(LogCategories.Parser, "Inbound datagram failed Blowfish decryption or MD5 checksum verification.");
                    // Log undecrypted raw packet to inspector for diagnostic inspection
                    var undecryptedEntry = new PacketLogEntry
                    {
                        Timestamp = DateTime.UtcNow,
                        Direction = PacketDirection.Inbound,
                        PacketId = 0,
                        PacketName = "GP_RAW_UDP_UNDECRYPTED",
                        SequenceId = 0,
                        Size = rawPacketBuffer.Length,
                        RawBytes = rawPacketBuffer.ToArray()
                    };
                    PacketInspected?.Invoke(this, undecryptedEntry);
                    return false;
                }

                // A datagram that only verifies with the previous zone's key is a straggler from the map server the
                // session just left (e.g. a retransmitted 0x00B). Its contents describe the old zone: never dispatch it.
                if (_cryptoSuite.LastDecryptUsedPreviousKey)
                {
                    GordianLog.Debug(LogCategories.Parser, "Dropped stale datagram from the previous zone's map server.");
                    return false;
                }
            }
            else
            {
                // Unencrypted handshake packets (e.g. login 0x00A)
                payloadLength = rawPacketBuffer.Length - (FfxiHeaderSize + 16);
            }

            if (payloadLength <= 0)
            {
                GordianLog.Debug(LogCategories.Parser, $"Inbound payload length non-positive ({payloadLength}).");
                return false;
            }

            // 2. Decompress payload starting after 28-byte header
            ReadOnlySpan<byte> compressedPayload = rawPacketBuffer.Slice(FfxiHeaderSize, payloadLength);
            int decompressedBytes;

            try
            {
                decompressedBytes = _codec.Decompress(compressedPayload, _decompressionScratch);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Parser, $"Payload decompression error: {ex.Message}");
                return false;
            }

            if (decompressedBytes == 0)
            {
                // A verified datagram with no sub-packets: LandSandBoat (https://github.com/LandSandBoat/server,
                // MapNetworking::handle_incoming_packet / send_parse) answers every client datagram, and when nothing is
                // queued for the character the answer holds no packets. During an event that is most answers (the
                // 2026-10-10 Bastok Mines intro: the server's sequence kept advancing for two minutes while no datagram
                // carried a packet). It is still the server answering, so it counts as traffic (#340).
                return true;
            }

            if (decompressedBytes < 4)
            {
                GordianLog.Debug(LogCategories.Parser, $"Decompressed length ({decompressedBytes}) < 4.");
                return false;
            }

            // 3. Iterate concatenated sub-packets and dispatch
            ReadOnlySpan<byte> subPackets = _decompressionScratch.AsSpan(0, decompressedBytes);
            bool traced = SubPacketTrace > 0;
            if (traced)
            {
                SubPacketTrace--;
                GordianLog.Debug(LogCategories.Wire, $"Map datagram in: {decompressedBytes} sub-packet bytes: {Convert.ToHexString(subPackets)}");
            }
            bool serverMove = false;
            int offset = 0;
            int inboundSubPacketCount = 0;
            int resentSubPacketCount = 0;
            bool filterResends = LifecycleModule.RetailMapHandshake;
            if (filterResends) ResendFilter.BeginDatagram();

            while (offset + 4 <= subPackets.Length)
            {
                ReadOnlySpan<byte> current = subPackets.Slice(offset);

                if (!PacketHeader.TryParse(current, out PacketHeader header) ||
                    header.TotalSize < 4 ||
                    offset + header.TotalSize > subPackets.Length)
                {
                    break;
                }

                ReadOnlySpan<byte> fullSubPacket = current.Slice(0, header.TotalSize);
                ReadOnlySpan<byte> packetPayload = current.Slice(4, header.TotalSize - 4);
                offset += header.TotalSize;

                if (filterResends)
                {
                    if (ResendFilter.IsRepeat(header.SequenceId, fullSubPacket, out bool late))
                    {
                        resentSubPacketCount++;
                        continue;
                    }
                    if (late)
                    {
                        // Evidence for the round 1 failure: a group first seen after a newer one.
                        GordianLog.Debug(LogCategories.Net, $"Late sub-packet 0x{header.PacketId:X3} with sync {header.SequenceId} (newest {ResendFilter.NewestSync}): dispatched.");
                    }
                }

                LogPacket(PacketDirection.Inbound, header.PacketId, header.SequenceId, fullSubPacket);
                _dispatcher.Dispatch(header, packetPayload);
                inboundSubPacketCount++;
                if (header.PacketId == S2C_0x065_WPos2.PacketId) serverMove = true;
            }

            // A server move (a same-zone Home Point warp, #533) re-sends the entities around the player: dump this datagram
            // and the next ones, as after a login, so a retail round captures the exact 0x00E sequence.
            if (serverMove && filterResends)
            {
                if (!traced) GordianLog.Debug(LogCategories.Net, $"Map datagram in (0x065 move): {decompressedBytes} sub-packet bytes: {Convert.ToHexString(subPackets)}");
                SubPacketTrace = Math.Max(SubPacketTrace, ServerMoveTraceDatagrams);
            }

            if (resentSubPacketCount > 0)
            {
                GordianLog.Debug(LogCategories.Net, $"Skipped {resentSubPacketCount} resent sub-packets (already dispatched; newest sync {ResendFilter.NewestSync}).");
            }

            if (inboundSubPacketCount > 0)
            {
                Performance?.RecordInboundPackets(inboundSubPacketCount);
                DatagramDispatched?.Invoke();
            }

            long elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
            Performance?.RecordDispatchLatencyTicks(elapsedTicks);

            return true;
        }
    }
}

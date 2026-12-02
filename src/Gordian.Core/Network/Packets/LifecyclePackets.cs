// src/Gordian.Core/Network/Packets/LifecyclePackets.cs
using System;
using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.World;

namespace Gordian.Core.Network.Packets
{
    #region Enums

    /// <summary>
    /// Logout and Zone Transition states transmitted by the server in S2C 0x00B.
    /// Matches LandSandBoat GP_GAME_LOGOUT_STATE (https://github.com/LandSandBoat/server).
    /// </summary>
    public enum LogoutState : byte
    {
        None = 0,
        Logout = 1,
        ZoneChange = 2,
        MyRoom = 3,
        Cancel = 4,
        PolExit = 5,
        JobExit = 6,
        PolExitMyRoom = 7,
        Timeout = 8,
        GmLogout = 9,
        End = 10
    }

    /// <summary>
    /// World position update mode flags sent by server in S2C 0x05B / 0x065 (POSMODE).
    /// Mode behaviour referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x005B and 0x0065.
    /// </summary>
    public enum PosMode : byte
    {
        Normal = 0x00,
        Event = 0x01,
        Clear = 0x02,
        /// <summary>Places the entity, then deletes it with pop effect 3 (LandSandBoat's POP).</summary>
        PlaceAndDeletePop = 0x03,
        Reset = 0x05,
        /// <summary>Places the entity, then deletes it with pop effect 6 (LandSandBoat's MATERIALIZE).</summary>
        PlaceAndDeleteMaterialize = 0x06,
        /// <summary>Places the entity; for the local player the retail client also opens the zone's indoor area (XiZone::OpenIndoor).</summary>
        OpenIndoor = 0x07,
        Lock = 0x08,
        Unlock = 0x09,
        Rotate = 0x0A
    }

    /// <summary>
    /// A server-set entity position from S2C 0x05B / 0x065 (WPOS): which entity it moves, and how (<see cref="PosMode"/>).
    /// </summary>
    public readonly record struct WorldPositionUpdate(uint UniqueNo, ushort ActorIndex, System.Numerics.Vector3 Position,
                                                      byte Direction, PosMode Mode)
    {
        /// <summary>
        /// Modes that place the entity at <see cref="Position"/> (the rest rotate, lock or clear flags only).
        /// Mode behaviour referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x005B.
        /// </summary>
        public bool MovesEntity => Mode is PosMode.Normal or PosMode.Event or PosMode.PlaceAndDeletePop or PosMode.Reset
                                        or PosMode.PlaceAndDeleteMaterialize or PosMode.OpenIndoor;

        /// <summary>
        /// Modes that delete the entity after placing it (the retail client calls XiAtelBuff::ObjectDelete with a pop effect).
        /// Mode behaviour referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x005B.
        /// </summary>
        public bool DeletesEntity => Mode is PosMode.PlaceAndDeletePop or PosMode.PlaceAndDeleteMaterialize;
    }

    /// <summary>
    /// An event the character zones in inside (S2C 0x00A): the player is the event's actor.
    /// </summary>
    public readonly record struct ZoneInEvent(uint UniqueNo, ushort ActIndex, ushort EventNum, ushort EventPara,
                                              ushort Mode, ushort EventNo);

    /// <summary>
    /// The save state a character logs in with (<c>LoginState</c> of S2C 0x00A).
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x000A</c>.
    /// </summary>
    public enum SaveLoginState : uint
    {
        None = 0,
        MyRoom = 1,
        Game = 2,
        PolExit = 3,
        JobExit = 4,
        PolExitMyRoom = 5
    }

    /// <summary>
    /// The zone set-up fields of S2C 0x00A that are not the position, appearance or zone-in event: the music, the
    /// interior and instance selectors, the weather schedule, the Mog House state and the job block. The retail client
    /// initialises its zone object from these.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x000A</c>;
    /// server side referenced from LandSandBoat (https://github.com/LandSandBoat/server), <c>s2c/0x00a_login.cpp</c>.
    /// </summary>
    /// <param name="MapNumber">The zone's map number (payload +62); usually the zone id.</param>
    /// <param name="SubMapNumber">The region (boundary) inside the zone (+92); selects the interior DATs, e.g. an airship deck.</param>
    /// <param name="ZoneSubNo">The instance overlay id (+154); 0 outside an instance.</param>
    /// <param name="MusicDay">Zone music by day (+82).</param>
    /// <param name="MusicNight">Zone music by night (+84).</param>
    /// <param name="MusicBattleSolo">Solo battle music (+86).</param>
    /// <param name="MusicBattleParty">Party battle music (+88).</param>
    /// <param name="MusicMount">Mount music (+90).</param>
    /// <param name="WeatherNumber">The current weather (+100).</param>
    /// <param name="WeatherNumber2">The previous weather (+102); the client starts with this one and changes to <paramref name="WeatherNumber"/>.</param>
    /// <param name="WeatherTime">When the current weather started, in minutes (+104); the client multiplies it by 60.</param>
    /// <param name="WeatherTime2">When the previous weather started, in minutes (+108).</param>
    /// <param name="WeatherOffsetTime">The weather offset (+112); the previous weather uses the high word, in hours.</param>
    /// <param name="ShipStart">When the vessel's run started (+116), in Earth seconds since the Vana'diel epoch, the clock of
    /// <c>GameTime</c>; 0 when the server sends no run. Retail: 3-6 s before the zone-in packet.</param>
    /// <param name="ShipEnd">The run's length in seconds (+120). XiPackets' <c>FUNC_ShipInit</c> reads as an end time, but
    /// retail sends 238-808 here (**Beyond XiPackets**, <c>Retail Captures/Ship_Rides_Retail_0x00A_Packets.txt</c>).</param>
    /// <param name="IsMonstrosity">Monstrosity flags (+122); non-zero while the character is a Monstrosity monster.</param>
    /// <param name="LoginState">The save state (+124): in the game or in the Mog House.</param>
    /// <param name="PlayTime">Seconds played (+156).</param>
    /// <param name="DeadCounter">The death countdown in 1/60 seconds (+160); the client homepoints the character at 6 minutes.</param>
    /// <param name="MyroomSubMapNumber">The Mog House floor (+164); 2 on the second floor.</param>
    /// <param name="MyroomMapNumber">The Mog House model id (+166); 0x1FF outside the Mog House.</param>
    /// <param name="SendCount">The number of extra NPCs for the upcoming cutscene (+168).</param>
    /// <param name="MyRoomExitBit">Which city exits the Mog House menu offers (+170), as <see cref="MogHouseExitBit"/>.</param>
    /// <param name="MogZoneFlag">Whether the Mog menu works outside the Mog House in this zone (+171).</param>
    /// <param name="MainJob">The main job (+176).</param>
    /// <param name="SubJob">The sub job (+179).</param>
    /// <param name="SubJobUnlocked">Whether the sub job is unlocked (+236).</param>
    /// <param name="MaxHp">Maximum HP (+228).</param>
    /// <param name="MaxMp">Maximum MP (+232).</param>
    /// <param name="ShipPath">The scenery Route of the vessel's run (bits 3-4 of +38): 0-3 for <c>c000</c>-<c>c003</c>. Part of
    /// the position header's flags, named only by AirSkyBoat (https://github.com/AirSkyBoat/AirSkyBoat, packets/zone_in.cpp).
    /// **Beyond XiPackets** (unknown_2_3, unknown_2_4): all eight retail ship rides in the capture above fit.</param>
    /// <param name="ShipReversed">Whether the run plays its Route backwards (bit 2 of +35, <c>ShipStartMode</c>, which XiPackets
    /// calls unused). **Beyond XiPackets:** set on retail's Central -> South barge ride only.</param>
    public readonly record struct ZoneLoginInfo(
        ushort MapNumber, ushort SubMapNumber, ushort ZoneSubNo,
        ushort MusicDay, ushort MusicNight, ushort MusicBattleSolo, ushort MusicBattleParty, ushort MusicMount,
        ushort WeatherNumber, ushort WeatherNumber2, uint WeatherTime, uint WeatherTime2, uint WeatherOffsetTime,
        uint ShipStart, ushort ShipEnd, ushort IsMonstrosity, SaveLoginState LoginState,
        uint PlayTime, uint DeadCounter, byte MyroomSubMapNumber, ushort MyroomMapNumber, ushort SendCount,
        byte MyRoomExitBit, bool MogZoneFlag, byte MainJob, byte SubJob, bool SubJobUnlocked, int MaxHp, int MaxMp,
        byte ShipPath = 0, bool ShipReversed = false)
    {
        /// <summary>
        /// The vessel's run as the server sent it, or null when it sent none (LandSandBoat): the client only sets its ship
        /// clock when both values are non-zero (XiPackets world/server/0x000A, https://github.com/atom0s/XiPackets).
        /// </summary>
        public VoyageRun? ShipRun => ShipStart != 0 && ShipEnd != 0 ? new VoyageRun(ShipPath, ShipReversed, ShipStart, ShipEnd) : null;

        /// <summary>True while the character logs in inside the Mog House.</summary>
        public bool InMogHouse => LoginState == SaveLoginState.MyRoom;

        /// <summary>The previous weather's offset in hours (the high word of <see cref="WeatherOffsetTime"/>).</summary>
        public ushort PreviousWeatherOffsetHours => (ushort)(WeatherOffsetTime >> 16);
    }

    /// <summary>
    /// The local player's state as S2C 0x00A starts a zone: its server status (3 dead), HP percent and the death counter
    /// (<c>DeadCounter</c>, 1/60 s ticks plus 6 minutes, as S2C 0x037's <c>dead_counter1</c>).
    /// Fields referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x000A</c> (<c>GP_SERV_POS_HEAD</c>
    /// <c>HpMax</c> and <c>server_status</c>, <c>DeadCounter</c>), and LandSandBoat (https://github.com/LandSandBoat/server),
    /// <c>s2c/0x00a_login.cpp</c>.
    /// </summary>
    public readonly record struct LoginStatus(byte ServerStatus, byte Hpp, uint DeadCounterTicks)
    {
        /// <summary>Seconds left before the forced home point, as <see cref="S2C_0x037_CharStatus.HomepointSecondsRemaining"/>.</summary>
        public uint HomepointSecondsRemaining => S2C_0x037_CharStatus.DeadCounterToSeconds(DeadCounterTicks);
    }

    /// <summary>
    /// A weather schedule entry (S2C 0x057, and the weather fields of S2C 0x00A): the weather, when it started and its
    /// offset. The retail client multiplies <see cref="StartTime"/> by 60 to get the start in seconds.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x0057</c>.
    /// </summary>
    public readonly record struct WeatherTiming(ushort WeatherNumber, uint StartTime, uint OffsetTime)
    {
        /// <summary>The start of the weather in seconds, as the retail client computes it.</summary>
        public uint StartSeconds => unchecked(StartTime * 60u);
    }

    /// <summary>
    /// Logout and Shutdown request mode in C2S 0x0E7 (GP_CLI_COMMAND_REQLOGOUT).
    /// </summary>
    public enum ReqLogoutMode : ushort
    {
        Toggle = 0x00,
        LogoutOn = 0x01,
        Off = 0x02,
        ShutdownOn = 0x03
    }

    /// <summary>
    /// Logout and Shutdown request kind in C2S 0x0E7.
    /// </summary>
    public enum ReqLogoutKind : ushort
    {
        Logout = 0x01,
        Shutdown = 0x03
    }

    /// <summary>
    /// How a session ended on S2C 0x00B: the server's <see cref="LogoutState"/> and the kind of the client's own last
    /// C2S 0x0E7 request still standing (null when none, e.g. a GM or server-forced logout).
    /// The server does not tell Log Out and Shut Down apart: LandSandBoat (https://github.com/LandSandBoat/server,
    /// <c>charutils::SendDisconnect</c>, reached from the LEAVEGAME effect of <c>c2s/0x0e7_reqlogout.cpp</c>) answers both
    /// with state 1 (<see cref="LogoutState.Logout"/>), and XiPackets (https://github.com/atom0s/XiPackets,
    /// <c>world/server/0x000B</c>) notes the retail client only checks states 1, 4 and 8. The client therefore decides from
    /// its own request: Shut Down closes, Log Out goes back to the character select screen.
    /// </summary>
    public readonly record struct SessionLogout(LogoutState State, ReqLogoutKind? RequestedKind)
    {
        /// <summary>True when the client asked to shut down (C2S 0x0E7 kind 3), so the session closes.</summary>
        public bool IsShutdown => RequestedKind == ReqLogoutKind.Shutdown;

        /// <summary>
        /// True when the session goes back to the character select screen: a Log Out (state 1) that was not a shutdown
        /// request (a logout the server forced without a request also returns there), and a client-side
        /// <see cref="LogoutState.Timeout"/> (the map server stopped answering, #235): retail then tries to reconnect to
        /// the lobby, and shuts the game down when that fails (maintainer, 2026-10-07).
        /// </summary>
        public bool ReturnsToLobby => (State == LogoutState.Logout && !IsShutdown) || State == LogoutState.Timeout;
    }

    /// <summary>
    /// Mog House city exit target bit in C2S 0x05E (GP_CLI_COMMAND_MAPRECT_MYROOMEXITBIT).
    /// </summary>
    public enum MogHouseExitBit : byte
    {
        Default = 0,
        SandOria = 1,
        Bastok = 2,
        Windurst = 3,
        Jeuno = 4,
        Whitegate = 5,
        RonfaureFront = 6,
        GustabergFront = 7,
        SarutaFront = 8,
        Adoulin = 9
    }

    /// <summary>
    /// Mog House exit mode selection in C2S 0x05E (GP_CLI_COMMAND_MAPRECT_MYROOMEXITMODE).
    /// </summary>
    public enum MogHouseExitMode : byte
    {
        AreaEnteredFrom = 0,
        Option1 = 1,
        Option2 = 2,
        Option3 = 3,
        Option4 = 4,
        Mog2F = 125,
        Mog1F = 126,
        MogGarden = 127
    }

    #endregion

    #region Inbound Decoders (readonly ref struct)

    /// <summary>
    /// S2C 0x00A (GP_SERV_LOGIN): Server Login Acknowledgment.
    /// Confirms character login and provides initial world coordinates, heading,
    /// character appearance table (GrapIDTbl[9]), and character name.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    public readonly ref struct S2C_0x00A_LoginAck
    {
        public const ushort PacketId = 0x00A;

        private readonly ReadOnlySpan<byte> _payload;

        public uint UniqueNo { get; }
        public ushort ActorIndex { get; }
        public byte Direction { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public ushort ZoneId { get; }
        public ushort WeatherNumber { get; }

        /// <summary>
        /// The character's HP percent (position header <c>HpMax</c>, payload +26; XiPackets calls it the health percentage,
        /// LandSandBoat writes <c>GetHPP()</c>); 0 for a dead character.
        /// </summary>
        public byte Hpp { get; }

        /// <summary>
        /// The character's server status (position header <c>server_status</c>, payload +27): 3 when it logs in dead, 4 inside a
        /// zone-in event. Retail sends a dead character no S2C 0x037 with status 3 at login (#578 round 3), so this is where the
        /// client learns it is dead.
        /// </summary>
        public byte ServerStatus { get; }

        /// <summary>
        /// Earth seconds elapsed since the Vana'diel epoch (1009810800) according to the server.
        /// Located at wire offset 56 (4 bytes).
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server)
        /// and XiPackets (https://github.com/atom0s/XiPackets).
        /// </summary>
        public uint GameTime { get; }

        /// <summary>
        /// The zone whose event data (dialog text table) the zone-in event reads: wire offset 60. The server sets it
        /// with <see cref="EventNum"/> when the character zones in inside an event; it is usually the zone itself.
        /// Field referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x000A) and
        /// LandSandBoat (https://github.com/LandSandBoat/server, src/map/packets/s2c/0x00a_login.cpp).
        /// </summary>
        public ushort EventNo { get; }

        /// <summary>The zone whose event script holds the zone-in event (wire offset 94); 0 when there is none.</summary>
        public ushort EventNum { get; }

        /// <summary>The zone-in event id (wire offset 96), e.g. a mission cutscene started by the zone's onZoneIn.</summary>
        public ushort EventPara { get; }

        /// <summary>The zone-in event's flags (wire offset 98), as the Mode of S2C 0x032.</summary>
        public ushort EventMode { get; }

        /// <summary>
        /// Whether the character zones in inside an event the client must run and finish with C2S 0x05B: LandSandBoat
        /// fills the event fields only then (and sets the position header's server status to Event), otherwise they are 0.
        /// </summary>
        public bool HasZoneInEvent => EventNum != 0;

        public bool IsValid { get; }

        /// <summary>
        /// Reads the zone set-up fields after the zone-in event (music, sub map, weather schedule, Mog House, job
        /// block); fields beyond a short payload are 0.
        /// </summary>
        public ZoneLoginInfo GetZoneInfo()
        {
            ReadOnlySpan<byte> p = _payload;
            return new ZoneLoginInfo(
                MapNumber: U16(p, 62), SubMapNumber: U16(p, 92), ZoneSubNo: U16(p, 154),
                MusicDay: U16(p, 82), MusicNight: U16(p, 84), MusicBattleSolo: U16(p, 86), MusicBattleParty: U16(p, 88), MusicMount: U16(p, 90),
                WeatherNumber: U16(p, 100), WeatherNumber2: U16(p, 102), WeatherTime: U32(p, 104), WeatherTime2: U32(p, 108),
                WeatherOffsetTime: U32(p, 112), ShipStart: U32(p, 116), ShipEnd: U16(p, 120), IsMonstrosity: U16(p, 122),
                LoginState: (SaveLoginState)U32(p, 124), PlayTime: U32(p, 156), DeadCounter: U32(p, 160),
                MyroomSubMapNumber: U8(p, 164), MyroomMapNumber: U16(p, 166), SendCount: U16(p, 168),
                MyRoomExitBit: U8(p, 170), MogZoneFlag: U8(p, 171) != 0,
                MainJob: U8(p, 176), SubJob: U8(p, 179), SubJobUnlocked: U8(p, 236) != 0,
                MaxHp: (int)U32(p, 228), MaxMp: (int)U32(p, 232),
                ShipPath: (byte)((U8(p, 38) >> 3) & 3), ShipReversed: (U8(p, 35) & 0x04) != 0);
        }

        private static ushort U16(ReadOnlySpan<byte> p, int o) => p.Length >= o + 2 ? BinaryPrimitives.ReadUInt16LittleEndian(p.Slice(o, 2)) : (ushort)0;
        private static uint U32(ReadOnlySpan<byte> p, int o) => p.Length >= o + 4 ? BinaryPrimitives.ReadUInt32LittleEndian(p.Slice(o, 4)) : 0u;
        private static byte U8(ReadOnlySpan<byte> p, int o) => p.Length > o ? p[o] : (byte)0;

        public S2C_0x00A_LoginAck(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 20)
            {
                UniqueNo = 0;
                ActorIndex = 0;
                Direction = 0;
                X = 0f;
                Y = 0f;
                Z = 0f;
                ZoneId = 0;
                WeatherNumber = 0;
                GameTime = 0;
                EventNo = 0;
                EventNum = 0;
                EventPara = 0;
                EventMode = 0;
                Hpp = 0;
                ServerStatus = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActorIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            Direction = payload[7];
            X = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(8, 4));
            // FFXI native wire convention: X at +8 (East/West), Elevation at +12, North/South at +16.
            // GordianXI 3D canonical coordinates (Y-up):
            // X = East(+)/West(-), Y = Elevation (Up(+)/Down(-)), Z = North(+)/South(-).
            Y = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(12, 4)); // Wire offset 12: Elevation -> 3D Y
            Z = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(16, 4)); // Wire offset 16: North/South -> 3D Z
            Hpp = payload.Length >= 28 ? payload[26] : (byte)0;
            ServerStatus = payload.Length >= 28 ? payload[27] : (byte)0;
            ZoneId = payload.Length >= 46
                ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(44, 2))
                : (ushort)0;
            GameTime = payload.Length >= 60
                ? BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(56, 4))
                : 0;
            if (payload.Length >= 100)
            {
                EventNo = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(60, 2));
                EventNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(94, 2));
                EventPara = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(96, 2));
                EventMode = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(98, 2));
            }
            else
            {
                EventNo = 0;
                EventNum = 0;
                EventPara = 0;
                EventMode = 0;
            }
            WeatherNumber = payload.Length >= 102
                ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(100, 2))
                : (ushort)0;
            IsValid = true;
        }

        /// <summary>
        /// Reads the 9-element equipment/model visual appearance table (GrapIDTbl) if present.
        /// Slot indices: 0:Race/Face, 1:Head, 2:Body, 3:Hands, 4:Legs, 5:Feet, 6:Main, 7:Sub, 8:Ranged.
        /// In 0x00A payload, GrapIDTbl is located at offset 0x40 (64).
        /// </summary>
        public bool TryGetGrapIdTable(Span<ushort> destination)
        {
            if (destination.Length < 9) return false;
            const int grapOffset = 0x40;
            if (_payload.Length < grapOffset + 18) return false;

            for (int i = 0; i < 9; i++)
            {
                destination[i] = BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(grapOffset + (i * 2), 2));
            }
            return true;
        }

        /// <summary>
        /// Reads character name ASCII string from the login packet if present.
        /// In 0x00A payload, name is located at offset 0x80 (128).
        /// </summary>
        public string GetName()
        {
            const int nameOffset = 0x80;
            if (_payload.Length < nameOffset + 1) return string.Empty;

            ReadOnlySpan<byte> nameSpan = _payload.Slice(nameOffset, Math.Min(16, _payload.Length - nameOffset));
            int len = 0;
            while (len < nameSpan.Length && nameSpan[len] != 0)
            {
                len++;
            }
            return len > 0 ? Encoding.ASCII.GetString(nameSpan.Slice(0, len)) : string.Empty;
        }
    }

    /// <summary>
    /// S2C 0x008 (GP_SERV_ENTERZONE): Server Zone Entrance confirmation.
    /// Contains the 48-byte table of zones previously entered by this character.
    /// </summary>
    public readonly ref struct S2C_0x008_EnterZone
    {
        public const ushort PacketId = 0x008;
        public const int EnterZoneTableSize = 48;

        public ReadOnlySpan<byte> EnterZoneTable { get; }
        public bool IsValid { get; }

        public S2C_0x008_EnterZone(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < EnterZoneTableSize)
            {
                EnterZoneTable = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            EnterZoneTable = payload.Slice(0, EnterZoneTableSize);
            IsValid = true;
        }

        public bool HasVisitedZone(ushort zoneId)
        {
            if (!IsValid || zoneId >= EnterZoneTableSize * 8) return false;
            int byteIndex = zoneId / 8;
            int bitIndex = zoneId % 8;
            return (EnterZoneTable[byteIndex] & (1 << bitIndex)) != 0;
        }
    }

    /// <summary>
    /// S2C 0x00B (GP_SERV_COMMAND_LOGOUT): Zone Transition & Logout Response.
    /// Transmits zone change directives, mog house entry, and target map server IP/Port.
    /// </summary>
    public readonly ref struct S2C_0x00B_Logout
    {
        public const ushort PacketId = 0x00B;

        public LogoutState State { get; }
        public uint TargetIpRaw { get; }
        public ushort TargetPort { get; }
        public uint ErrorCode { get; }
        public bool IsValid { get; }

        public S2C_0x00B_Logout(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 12)
            {
                State = LogoutState.None;
                TargetIpRaw = 0;
                TargetPort = 0;
                ErrorCode = 0;
                IsValid = false;
                return;
            }

            State = (LogoutState)payload[0];

            int iwasakiOffset = payload.Length >= 20 ? 4 : 1;
            TargetIpRaw = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(iwasakiOffset, 4));
            uint portRaw = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(iwasakiOffset + 4, 4));
            TargetPort = (ushort)(portRaw & 0xFFFF);

            int errOffset = iwasakiOffset + 16;
            ErrorCode = payload.Length >= errOffset + 4
                ? BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(errOffset, 4))
                : 0;

            IsValid = true;
        }

        public IPAddress GetTargetIpAddress()
        {
            byte b1 = (byte)(TargetIpRaw & 0xFF);
            byte b2 = (byte)((TargetIpRaw >> 8) & 0xFF);
            byte b3 = (byte)((TargetIpRaw >> 16) & 0xFF);
            byte b4 = (byte)((TargetIpRaw >> 24) & 0xFF);
            return new IPAddress(new byte[] { b1, b2, b3, b4 });
        }
    }

    /// <summary>
    /// S2C 0x015 (GP_SERV_POS): Server Keepalive / Position Ping.
    /// </summary>
    public readonly ref struct S2C_0x015_PosPing
    {
        public const ushort PacketId = 0x015;
        public bool IsValid { get; }

        public S2C_0x015_PosPing(ReadOnlySpan<byte> payload)
        {
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x051 (GP_SERV_COMMAND_GRAP_LIST): the local player's own model table (race/face and the visible model of
    /// each equipment slot, or the lockstyle models). Sent at login, again at game-ok, and whenever the player's
    /// visible equipment changes. Other players' tables arrive in S2C 0x00D instead.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x0051, and the
    /// send points from LandSandBoat (https://github.com/LandSandBoat/server) packets/s2c/0x051_grap_list.cpp.
    /// </summary>
    public readonly ref struct S2C_0x051_GrapList
    {
        public const ushort PacketId = 0x051;
        private readonly ReadOnlySpan<byte> _payload;
        public bool IsValid { get; }

        public S2C_0x051_GrapList(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            IsValid = payload.Length >= 18;
        }

        /// <summary>
        /// Reads the 9-entry GrapIDTbl (payload offset 0): 0 race/face, 1 head, 2 body, 3 hands, 4 legs, 5 feet,
        /// 6 main, 7 sub, 8 ranged.
        /// </summary>
        public bool TryGetGrapIdTable(Span<ushort> destination)
        {
            if (!IsValid || destination.Length < 9) return false;
            for (int i = 0; i < 9; i++)
            {
                destination[i] = BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(i * 2, 2));
            }
            return true;
        }
    }

    /// <summary>
    /// S2C 0x0EE: Server Feature Restrictions Packet. Carries a full 64-bit
    /// <see cref="FeatureRestrictions"/> bitmask so the server can restrict any combination
    /// of client capabilities without being constrained to a fixed set of named tiers.
    /// </summary>
    public readonly ref struct S2C_0x0EE_FeatureRestrictions
    {
        public const ushort PacketId = 0x0EE;
        public FeatureRestrictions Value { get; }
        public bool IsValid { get; }

        public S2C_0x0EE_FeatureRestrictions(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                Value = FeatureRestrictions.None;
                IsValid = false;
                return;
            }

            Value = (FeatureRestrictions)BinaryPrimitives.ReadUInt64LittleEndian(payload);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x057 (GP_SERV_COMMAND_WEATHER): Server Weather Update.
    /// Informs the client of current zone weather condition and scheduled change time.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    public readonly ref struct S2C_0x057_Weather
    {
        public const ushort PacketId = 0x057;

        /// <summary>When the weather started, in minutes; the client multiplies it by 60 (see <see cref="WeatherTiming"/>).</summary>
        public uint StartTime { get; }
        public ushort WeatherNumber { get; }
        public ushort WeatherOffsetTime { get; }
        public bool IsValid { get; }

        /// <summary>The weather with its start and offset time.</summary>
        public WeatherTiming Timing => new(WeatherNumber, StartTime, WeatherOffsetTime);

        public S2C_0x057_Weather(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 6)
            {
                StartTime = 0;
                WeatherNumber = 0;
                WeatherOffsetTime = 0;
                IsValid = false;
                return;
            }

            StartTime = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            WeatherNumber = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            WeatherOffsetTime = payload.Length >= 8
                ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2))
                : (ushort)0;
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x05B (GP_SERV_COMMAND_WPOS): Entity World Position / Warp Update.
    /// Sent by the server to update an entity's position or trigger warp transitions.
    /// </summary>
    public readonly ref struct S2C_0x05B_WPos
    {
        public const ushort PacketId = 0x05B;

        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public uint UniqueNo { get; }
        public ushort ActorIndex { get; }
        public PosMode Mode { get; }
        public byte Direction { get; }
        public bool IsValid { get; }

        public S2C_0x05B_WPos(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 20)
            {
                X = 0f;
                Y = 0f;
                Z = 0f;
                UniqueNo = 0;
                ActorIndex = 0;
                Mode = PosMode.Normal;
                Direction = 0;
                IsValid = false;
                return;
            }

            X = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(0, 4));
            Y = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(4, 4)); // Wire offset 4: Elevation -> 3D Y
            Z = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(8, 4)); // Wire offset 8: North/South -> 3D Z
            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12, 4));
            ActorIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(16, 2));
            Mode = (PosMode)payload[18];
            Direction = payload[19];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x065 (GP_SERV_COMMAND_WPOS2): Entity World Position / Reset Update (2).
    /// Sent by the server to reset or update position (e.g. after denied zoneline or zone entrance).
    /// </summary>
    public readonly ref struct S2C_0x065_WPos2
    {
        public const ushort PacketId = 0x065;

        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public uint UniqueNo { get; }
        public ushort ActorIndex { get; }
        public PosMode Mode { get; }
        public byte Direction { get; }
        public bool IsValid { get; }

        public S2C_0x065_WPos2(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 20)
            {
                X = 0f;
                Y = 0f;
                Z = 0f;
                UniqueNo = 0;
                ActorIndex = 0;
                Mode = PosMode.Normal;
                Direction = 0;
                IsValid = false;
                return;
            }

            X = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(0, 4));
            Y = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(4, 4)); // Wire offset 4: Elevation -> 3D Y
            Z = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(8, 4)); // Wire offset 8: North/South -> 3D Z
            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12, 4));
            ActorIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(16, 2));
            Mode = (PosMode)payload[18];
            Direction = payload[19];
            IsValid = true;
        }
    }

    #endregion

    #region Outbound Builders

    /// <summary>
    /// Static builder methods for lifecycle and connection client sub-packets.
    /// </summary>
    public static class LifecycleOutboundPackets
    {
        public const int GameOkSubPacketSize = 12;
        public const int NetEndSubPacketSize = 8;
        public const int PosSubPacketSize = 32;
        public const int MapRectSubPacketSize = 24;
        public const int ZoneTransitionSubPacketSize = 8;
        public const int ReqLogoutSubPacketSize = 8;

        public static void BuildGameOk(Span<byte> destination, ushort sequenceId = 0, uint clientState = 0, uint debugClientFlg = 0)
        {
            if (destination.Length < GameOkSubPacketSize)
                throw new ArgumentException($"Destination must be at least {GameOkSubPacketSize} bytes.", nameof(destination));

            destination.Slice(0, GameOkSubPacketSize).Clear();
            ushort headerWord = (ushort)(0x00C | (3 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), clientState);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(8, 4), debugClientFlg);
        }

        public static byte[] BuildGameOk(ushort sequenceId = 0, uint clientState = 0, uint debugClientFlg = 0)
        {
            byte[] packet = new byte[GameOkSubPacketSize];
            BuildGameOk(packet.AsSpan(), sequenceId, clientState, debugClientFlg);
            return packet;
        }

        public static void BuildNetEnd(Span<byte> destination, ushort sequenceId = 0, ushort state = 0)
        {
            if (destination.Length < NetEndSubPacketSize)
                throw new ArgumentException($"Destination must be at least {NetEndSubPacketSize} bytes.", nameof(destination));

            destination.Slice(0, NetEndSubPacketSize).Clear();
            ushort headerWord = (ushort)(0x00D | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), state);
        }

        public static byte[] BuildNetEnd(ushort sequenceId = 0, ushort state = 0)
        {
            byte[] packet = new byte[NetEndSubPacketSize];
            BuildNetEnd(packet.AsSpan(), sequenceId, state);
            return packet;
        }

        /// <summary>
        /// Builds the 32-byte GP_CLI_POS (0x015) position sub-packet into a destination span: the position and heartbeat,
        /// and the player's main target (<paramref name="faceTarget"/>). Layout referenced from XiPackets
        /// (https://github.com/atom0s/XiPackets/tree/main/world/client/0x0015) and LandSandBoat
        /// (https://github.com/LandSandBoat/server) packets/c2s/0x015_pos.cpp.
        /// </summary>
        /// <param name="y">Elevation (internal Y), written at wire offset 8; <paramref name="z"/> (north / south) goes at 12.</param>
        /// <param name="faceTarget">
        /// <c>facetarget</c>: the target index of the player's main target, 0 with none (#723). LandSandBoat takes it as the
        /// character's <c>m_TargID</c>.
        /// </param>
        /// <param name="moveFrame">Client locomotion animation frame counter (Run Count, accumulating frame counter when moving, 1 when stationary).</param>
        /// <param name="targetMode">
        /// <c>TargetMode</c> (byte 21 bit 0): the server's S2C 0x00D bit, reflected back. It does not mean "has a target" (#723).
        /// </param>
        /// <param name="runMode">
        /// <c>RunMode</c> (byte 21 bit 1): the server's S2C 0x00D bit, reflected back. It does not follow walking (#723).
        /// </param>
        public static void BuildPos(
            Span<byte> destination,
            ushort sequenceId = 0,
            float x = 0f,
            float y = 0f,
            float z = 0f,
            byte dir = 0,
            ushort faceTarget = 0,
            ushort moveFrame = 0,
            bool targetMode = false,
            bool runMode = false)
        {
            if (destination.Length < PosSubPacketSize)
                throw new ArgumentException($"Destination must be at least {PosSubPacketSize} bytes.", nameof(destination));

            destination.Slice(0, PosSubPacketSize).Clear();
            ushort headerWord = (ushort)(0x015 | (8 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(4, 4), x);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(8, 4), y); // Wire offset 8 is Elevation (3D Y)
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(12, 4), z); // Wire offset 12 is North/South (3D Z)
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(16, 2), 0); // MovTime: Always 0 on retail FFXI protocol
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(18, 2), moveFrame); // MoveFlame / Run Count: accumulating frame counter when moving, 1 when stationary
            destination[20] = dir;
            destination[21] = (byte)((targetMode ? 0x01 : 0x00) | (runMode ? 0x02 : 0x00)); // Bit 0 TargetMode, bit 1 RunMode, bit 2 GroundMode (never set)
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(22, 2), faceTarget);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(24, 4), (uint)Environment.TickCount); // TimeNow
        }

        public static byte[] BuildPos(
            ushort sequenceId = 0,
            float x = 0f,
            float y = 0f,
            float z = 0f,
            byte dir = 0,
            ushort faceTarget = 0,
            ushort moveFrame = 0,
            bool targetMode = false,
            bool runMode = false)
        {
            byte[] packet = new byte[PosSubPacketSize];
            BuildPos(packet.AsSpan(), sequenceId, x, y, z, dir, faceTarget, moveFrame, targetMode, runMode);
            return packet;
        }

        /// <summary>
        /// Builds the local player's C2S 0x015 into a destination span: <paramref name="player"/> gives <c>facetarget</c>
        /// (<see cref="LocalPlayerState.MainTargetIndex"/>) and the mode bits reflected back
        /// (<see cref="LocalPlayerState.ServerTargetMode"/>, <see cref="LocalPlayerState.ServerRunMode"/>; #723).
        /// </summary>
        public static void BuildPos(Span<byte> destination, ushort sequenceId, float x, float y, float z, byte dir, ushort moveFrame,
            LocalPlayerState player)
        {
            ArgumentNullException.ThrowIfNull(player);
            BuildPos(destination, sequenceId, x, y, z, dir, player.MainTargetIndex, moveFrame, player.ServerTargetMode, player.ServerRunMode);
        }

        /// <summary>
        /// Builds the local player's C2S 0x015, with <c>facetarget</c> and the mode bits from <paramref name="player"/> (#723).
        /// </summary>
        public static byte[] BuildPos(ushort sequenceId, float x, float y, float z, byte dir, ushort moveFrame, LocalPlayerState player)
        {
            byte[] packet = new byte[PosSubPacketSize];
            BuildPos(packet.AsSpan(), sequenceId, x, y, z, dir, moveFrame, player);
            return packet;
        }

        public static void BuildMapRect(
            Span<byte> destination,
            uint rectId,
            float x,
            float y,
            float z,
            ushort actorIndex = 0,
            byte myRoomExitBit = 0,
            byte myRoomExitMode = 0,
            ushort sequenceId = 0)
        {
            if (destination.Length < MapRectSubPacketSize)
                throw new ArgumentException($"Destination must be at least {MapRectSubPacketSize} bytes.", nameof(destination));

            destination.Slice(0, MapRectSubPacketSize).Clear();
            ushort headerWord = (ushort)(0x05E | (6 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4, 4), rectId);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(8, 4), x);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(12, 4), y);
            BinaryPrimitives.WriteSingleLittleEndian(destination.Slice(16, 4), z);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(20, 2), actorIndex);
            destination[22] = myRoomExitBit;
            destination[23] = myRoomExitMode;
        }

        public static byte[] BuildMapRect(
            uint rectId,
            float x,
            float y,
            float z,
            ushort actorIndex = 0,
            byte myRoomExitBit = 0,
            byte myRoomExitMode = 0,
            ushort sequenceId = 0)
        {
            byte[] packet = new byte[MapRectSubPacketSize];
            BuildMapRect(packet.AsSpan(), rectId, x, y, z, actorIndex, myRoomExitBit, myRoomExitMode, sequenceId);
            return packet;
        }

        public static uint MakeFourCc(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return 0;
            Span<byte> bytes = stackalloc byte[4];
            int written = Encoding.ASCII.GetBytes(tag.AsSpan(0, Math.Min(4, tag.Length)), bytes);
            if (written < 4)
            {
                bytes.Slice(written).Clear();
            }
            return BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        }

        public static void BuildMapRect(
            Span<byte> destination,
            string rectTag,
            float x,
            float y,
            float z,
            ushort actorIndex = 0,
            MogHouseExitBit myRoomExitBit = MogHouseExitBit.Default,
            MogHouseExitMode myRoomExitMode = MogHouseExitMode.AreaEnteredFrom,
            ushort sequenceId = 0)
        {
            BuildMapRect(destination, MakeFourCc(rectTag), x, y, z, actorIndex, (byte)myRoomExitBit, (byte)myRoomExitMode, sequenceId);
        }

        public static byte[] BuildMapRect(
            string rectTag,
            float x,
            float y,
            float z,
            ushort actorIndex = 0,
            MogHouseExitBit myRoomExitBit = MogHouseExitBit.Default,
            MogHouseExitMode myRoomExitMode = MogHouseExitMode.AreaEnteredFrom,
            ushort sequenceId = 0)
        {
            byte[] packet = new byte[MapRectSubPacketSize];
            BuildMapRect(packet.AsSpan(), rectTag, x, y, z, actorIndex, myRoomExitBit, myRoomExitMode, sequenceId);
            return packet;
        }

        public static void BuildZoneTransition(
            Span<byte> destination,
            byte unknown00 = 2,
            byte unknown01 = 0,
            ushort sequenceId = 0)
        {
            if (destination.Length < ZoneTransitionSubPacketSize)
                throw new ArgumentException($"Destination must be at least {ZoneTransitionSubPacketSize} bytes.", nameof(destination));

            destination.Slice(0, ZoneTransitionSubPacketSize).Clear();
            ushort headerWord = (ushort)(0x011 | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);
            destination[4] = unknown00;
            destination[5] = unknown01;
            // destination[6..7] remains 0
        }

        public static byte[] BuildZoneTransition(
            byte unknown00 = 2,
            byte unknown01 = 0,
            ushort sequenceId = 0)
        {
            byte[] packet = new byte[ZoneTransitionSubPacketSize];
            BuildZoneTransition(packet.AsSpan(), unknown00, unknown01, sequenceId);
            return packet;
        }

        public static void BuildReqLogout(
            Span<byte> destination,
            ReqLogoutMode mode = ReqLogoutMode.LogoutOn,
            ReqLogoutKind kind = ReqLogoutKind.Logout,
            ushort sequenceId = 0)
        {
            if (destination.Length < ReqLogoutSubPacketSize)
                throw new ArgumentException($"Destination must be at least {ReqLogoutSubPacketSize} bytes.", nameof(destination));

            destination.Slice(0, ReqLogoutSubPacketSize).Clear();
            ushort headerWord = (ushort)(0x0E7 | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(4, 2), (ushort)mode);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(6, 2), (ushort)kind);
        }

        public static byte[] BuildReqLogout(
            ReqLogoutMode mode = ReqLogoutMode.LogoutOn,
            ReqLogoutKind kind = ReqLogoutKind.Logout,
            ushort sequenceId = 0)
        {
            byte[] packet = new byte[ReqLogoutSubPacketSize];
            BuildReqLogout(packet.AsSpan(), mode, kind, sequenceId);
            return packet;
        }
    }

    #endregion

    #region Lifecycle Domain Module

    /// <summary>
    /// Encapsulates handling of handshake, connection lifecycle, and zone transition packets
    /// (0x00A, 0x008, 0x00B, 0x015, 0x0EE), the sub-map packets (S2C 0x10E; C2S 0x0EB, 0x0F2) and the session control
    /// packets (S2C 0x005, 0x006, 0x10F).
    /// </summary>
    public sealed class LifecyclePacketModule
    {
        private readonly SessionProfile _profile;
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;
        private readonly Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? _logPacketCallback;

        public event Action? HandshakeCompleted;
        public event Action<float, float, float, byte, ushort>? PlayerPositionUpdated;

        /// <summary>
        /// Raised for every WPOS (0x05B / 0x065) packet. The server sends these to everyone in range, so the update may
        /// move any entity, not just the local player: route it by <see cref="WorldPositionUpdate.UniqueNo"/>.
        /// </summary>
        public event Action<WorldPositionUpdate>? WorldPositionReceived;
        public event Action<ushort>? ZoneReceived;
        public event Action<ushort>? WeatherReceived;

        /// <summary>
        /// The weather schedule from S2C 0x057 or S2C 0x00A (the current weather with its start and offset time),
        /// raised just before <see cref="WeatherReceived"/>.
        /// </summary>
        public event Action<WeatherTiming>? WeatherTimingReceived;

        /// <summary>
        /// The server's game time from S2C 0x00A (Earth seconds since the Vana'diel epoch, non-zero only), raised before
        /// <see cref="PlayerPositionUpdated"/>; the session synchronizes its <see cref="WorldState.Clock"/> with it.
        /// </summary>
        public event Action<uint>? ServerGameTimeReceived;

        /// <summary>The zone set-up fields of S2C 0x00A (music, sub map, instance, Mog House, job block), raised before <see cref="ZoneReceived"/>.</summary>
        public event Action<ZoneLoginInfo>? ZoneLoginInfoReceived;

        /// <summary>The character's status, HP percent and death counter from S2C 0x00A's position header (#578 round 3).</summary>
        public event Action<LoginStatus>? LoginStatusReceived;
        public event Action<LogoutState, IPAddress, ushort, uint>? ZoneTransitionReceived;
        public event Action<uint, ushort[], string>? LoginAppearanceReceived;

        /// <summary>Raised with the local player's model table from S2C 0x051 (login, game-ok, equipment changes).</summary>
        public event Action<ushort[]>? LocalAppearanceReceived;

        /// <summary>
        /// The character zoned in inside an event (S2C 0x00A event fields), raised after <see cref="ZoneReceived"/>:
        /// the client runs it like a 0x032 event of the player and finishes it with C2S 0x05B, or the server keeps the
        /// character in the event (NPCs and logout are refused).
        /// </summary>
        public event Action<ZoneInEvent>? ZoneInEventReceived;

        /// <summary>C2S 0x0EB was sent (<see cref="RequestSubMapNumberAsync"/>): an S2C 0x10E answer is pending.</summary>
        public event Action? SubMapNumberRequested;

        /// <summary>S2C 0x10E: the sub-map number the server answered C2S 0x0EB with.</summary>
        public event Action<uint>? SubMapNumberReceived;

        /// <summary>C2S 0x0F2 was sent (<see cref="SendSubMapChangeAsync"/>) with this sub-map number.</summary>
        public event Action<ushort>? SubMapChangeSent;

        /// <summary>S2C 0x005: the server's new packet send rate value (<c>PacketCnt</c>).</summary>
        public event Action<uint>? PacketControlReceived;

        /// <summary>
        /// Builds the C2S 0x015 that answers a server 0x015 PosPing for the player's current state, given the ping's
        /// sequence id. Without it the answer carries a zero position.
        /// </summary>
        public Func<ushort, byte[]>? PosReplyBuilder { get; set; }

        public bool LogOutboundOnRoute { get; set; } = true;

        /// <summary>
        /// The retail map server's first exchange (spec v2.1.24 section 4.6.4): the first S2C 0x00A is answered with C2S
        /// 0x011 alone, and 0x00C (GameOK) follows in a later datagram, after <see cref="RetailGameOkDelay"/>; the server
        /// sends 0x008 only after it. Retail never answers the first datagram with 0x00C. LandSandBoat sessions keep
        /// answering 0x00A with 0x00C and send 0x011 after 0x008.
        /// </summary>
        public bool RetailMapHandshake { get; set; }

        /// <summary>How long after the retail 0x011 the client sends 0x00C (retail waits about 2 s while it loads the zone; 1 s works live). Settable for tests.</summary>
        public static TimeSpan RetailGameOkDelay { get; set; } = TimeSpan.FromSeconds(1);

        private int _retailZoneInAnswered;

        /// <summary>Starts a new map session's handshake (a login or a zone change): the next 0x00A gets the retail answer again.</summary>
        public void ResetMapHandshake() => Volatile.Write(ref _retailZoneInAnswered, 0);

        public LifecyclePacketModule(
            SessionProfile profile,
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback,
            Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? logPacketCallback = null)
        {
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));
            _logPacketCallback = logPacketCallback;
        }

        public void Register(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);
            dispatcher.Register(S2C_0x00A_LoginAck.PacketId, HandleLoginAck);
            dispatcher.Register(S2C_0x008_EnterZone.PacketId, HandleEnterZone);
            dispatcher.Register(S2C_0x00B_Logout.PacketId, HandleLogout);
            dispatcher.Register(S2C_0x015_PosPing.PacketId, HandlePosPing);
            dispatcher.Register(S2C_0x057_Weather.PacketId, HandleWeather);
            dispatcher.Register(S2C_0x051_GrapList.PacketId, HandleGrapList);
            dispatcher.Register(S2C_0x05B_WPos.PacketId, HandleWPos);
            dispatcher.Register(S2C_0x065_WPos2.PacketId, HandleWPos2);
            dispatcher.Register(S2C_0x0EE_FeatureRestrictions.PacketId, HandleFeatureRestrictions);
            dispatcher.Register(S2C_0x10E_ReqSubMapNum.PacketId, HandleReqSubMapNum);
            dispatcher.Register(S2C_0x10F_ReqLogoutInfo.PacketId, HandleReqLogoutInfo);
            dispatcher.Register(S2C_0x005_PacketControl.PacketId, HandlePacketControl);
            dispatcher.Register(S2C_0x006_Naraku.PacketId, HandleNaraku);
        }

        private void HandleReqSubMapNum(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x10E_ReqSubMapNum(payload);
            if (!p.IsValid) return;
            GordianLog.Info(LogCategories.Lifecycle, $"S2C 0x10E sub-map number: {p.MapNum}.");
            SubMapNumberReceived?.Invoke(p.MapNum);
        }

        private void HandleReqLogoutInfo(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x10F_ReqLogoutInfo(payload);
            if (!p.IsValid) return;
            // Deprecated in retail (XiPackets) and never sent by LandSandBoat: noted, nothing reads it.
            GordianLog.Info(LogCategories.Lifecycle, $"S2C 0x10F logout info: Mode={p.Mode} (no client action).");
        }

        private void HandlePacketControl(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x005_PacketControl(payload);
            if (!p.IsValid) return;
            GordianLog.Info(LogCategories.Lifecycle, $"S2C 0x005 packet control: PacketCnt={p.PacketCount}.");
            PacketControlReceived?.Invoke(p.PacketCount);
        }

        private void HandleNaraku(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            // A GM collision report request: the retail client answers with C2S 0x01F GM commands; GordianXI does not.
            GordianLog.Warn(LogCategories.Lifecycle, $"S2C 0x006 (NARAKU) collision report request received ({payload.Length} payload bytes); not answered.");
        }

        /// <summary>
        /// Sends C2S 0x0EB (event opcode 0xA6 sub 0): asks the server for the event's sub-map number, answered with S2C 0x10E.
        /// </summary>
        public async Task RequestSubMapNumberAsync()
        {
            byte[] packet = SubMapOutboundPackets.BuildReqSubMapNum();
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0EB, 0, packet);
            }
            SubMapNumberRequested?.Invoke();
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends C2S 0x0F2: tells the server the player is now in sub-map <paramref name="subMapNumber"/>. LandSandBoat stores
        /// it as the character's boundary (saved with the position, sent back in S2C 0x00A) and drops
        /// <see cref="SubMapChangeState.Event"/> outside an event.
        /// </summary>
        public async Task SendSubMapChangeAsync(SubMapChangeState state, ushort subMapNumber)
        {
            byte[] packet = SubMapOutboundPackets.BuildSubMapChange(state, subMapNumber);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0F2, 0, packet);
            }
            GordianLog.Info(LogCategories.Lifecycle, $"C2S 0x0F2 sub-map change: State={state}, SubMap={subMapNumber}.");
            SubMapChangeSent?.Invoke(subMapNumber);
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        private void HandleLoginAck(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var ack = new S2C_0x00A_LoginAck(payload);
            if (ack.IsValid)
            {
                ZoneLoginInfo info = ack.GetZoneInfo();
                // First: the appearance and the position below make the player entity, which starts dead when the character is (#578 round 3).
                if (payload.Length >= 28) LoginStatusReceived?.Invoke(new LoginStatus(ack.ServerStatus, ack.Hpp, info.DeadCounter));
                Span<ushort> grap = stackalloc ushort[9];
                if (ack.TryGetGrapIdTable(grap))
                {
                    string name = ack.GetName();
                    LoginAppearanceReceived?.Invoke(ack.UniqueNo, grap.ToArray(), name);
                }

                GordianLog.Debug(LogCategories.Lifecycle, $"Extracted player initial position: X={ack.X:F2}, Y={ack.Y:F2}, Z={ack.Z:F2}, Dir={ack.Direction}, ActIndex={ack.ActorIndex}, ZoneId={ack.ZoneId}, Weather={ack.WeatherNumber}, GameTime={ack.GameTime}");
                if (ack.GameTime > 0)
                {
                    ServerGameTimeReceived?.Invoke(ack.GameTime);
                }
                PlayerPositionUpdated?.Invoke(ack.X, ack.Y, ack.Z, ack.Direction, ack.ActorIndex);
                ZoneLoginInfoReceived?.Invoke(info);
                if (ack.ZoneId != 0)
                {
                    ZoneReceived?.Invoke(ack.ZoneId);
                }
                // Weather 0 is Clear/Fine ("fine") in FFXI; invoke unconditionally so initial zone weather is applied
                WeatherTimingReceived?.Invoke(new WeatherTiming(info.WeatherNumber, info.WeatherTime, info.WeatherOffsetTime));
                WeatherReceived?.Invoke(ack.WeatherNumber);
                if (ack.HasZoneInEvent)
                {
                    GordianLog.Info(LogCategories.Event, $"Zone-in event: EventNum={ack.EventNum}, EventPara={ack.EventPara}, Mode=0x{ack.EventMode:X}, EventNo={ack.EventNo}");
                    ZoneInEventReceived?.Invoke(new ZoneInEvent(ack.UniqueNo, ack.ActorIndex, ack.EventNum, ack.EventPara, ack.EventMode, ack.EventNo));
                }
            }

            if (RetailMapHandshake)
            {
                // The server resends its first datagram until it has our answer: answer it once.
                if (Interlocked.Exchange(ref _retailZoneInAnswered, 1) != 0) return;
                byte[] zoneIn = LifecycleOutboundPackets.BuildZoneTransition(sequenceId: 0);
                if (LogOutboundOnRoute)
                {
                    _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x011, 0, zoneIn);
                }
                GordianLog.Info(LogCategories.Lifecycle, $"Retail map login: answering 0x00A with 0x011; 0x00C follows in {RetailGameOkDelay.TotalSeconds:0.#} s.");
                _ = _sendChunkCallback(zoneIn, true);
                _ = SendGameOkLaterAsync();
                return;
            }

            SendGameOk();
        }

        private void SendGameOk()
        {
            byte[] gameOk = LifecycleOutboundPackets.BuildGameOk(sequenceId: 0);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x00C, 0, gameOk);
            }
            _ = _sendChunkCallback(gameOk, true);
        }

        private async Task SendGameOkLaterAsync()
        {
            try
            {
                await Task.Delay(RetailGameOkDelay).ConfigureAwait(false);
                SendGameOk();
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Lifecycle, $"Retail map login: sending 0x00C failed: {ex.Message}");
            }
        }

        /// <summary>S2C 0x008's table of the zones the character has visited (one bit a zone, XiPackets <c>EnterZoneTbl</c>).</summary>
        public event Action<byte[]>? ZonesVisitedReceived;

        private void HandleEnterZone(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var enterZone = new S2C_0x008_EnterZone(payload);
            GordianLog.Debug(LogCategories.Lifecycle, $"Received GP_SERV_ENTERZONE (0x008). Table valid={enterZone.IsValid}");
            if (enterZone.IsValid) ZonesVisitedReceived?.Invoke(enterZone.EnterZoneTable.ToArray());

            // 1. Send 0x00D (NetEnd)
            byte[] netEnd = LifecycleOutboundPackets.BuildNetEnd(sequenceId: 0);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x00D, 0, netEnd);
            }
            _ = _sendChunkCallback(netEnd, true);

            // 2. Send 0x011 (ZoneTransition confirmation, LandSandBoat order). Retail sent it in answer to 0x00A already.
            if (!RetailMapHandshake)
            {
                byte[] zoneTransition = LifecycleOutboundPackets.BuildZoneTransition(sequenceId: 0);
                if (LogOutboundOnRoute)
                {
                    _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x011, 0, zoneTransition);
                }
                _ = _sendChunkCallback(zoneTransition, true);
            }

            // 3. Send 0x061 (CliStatus request to receive GroupAttr, CliStatus, and CliStatus2 from server)
            byte[] cliStatus = EntityOutboundPackets.BuildCliStatus();
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x061, 0, cliStatus);
            }
            _ = _sendChunkCallback(cliStatus, true);

            HandshakeCompleted?.Invoke();
        }

        private void HandleLogout(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var logout = new S2C_0x00B_Logout(payload);
            if (!logout.IsValid)
            {
                GordianLog.Warn(LogCategories.Lifecycle, "Received invalid 0x00B logout packet payload.");
                return;
            }

            IPAddress targetIp = logout.GetTargetIpAddress();
            GordianLog.Info(LogCategories.Lifecycle, $"Received GP_SERV_COMMAND_LOGOUT (0x00B): State={logout.State}, Target={targetIp}:{logout.TargetPort}, Err={logout.ErrorCode}");
            ZoneTransitionReceived?.Invoke(logout.State, targetIp, logout.TargetPort, logout.ErrorCode);
        }

        private void HandleWeather(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var weather = new S2C_0x057_Weather(payload);
            if (weather.IsValid)
            {
                GordianLog.Debug(LogCategories.Lifecycle, $"Received GP_SERV_COMMAND_WEATHER (0x057): Weather={weather.WeatherNumber}, Offset={weather.WeatherOffsetTime}, StartTime={weather.StartTime}");
                WeatherTimingReceived?.Invoke(weather.Timing);
                WeatherReceived?.Invoke(weather.WeatherNumber);
            }
        }

        private void HandleGrapList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var list = new S2C_0x051_GrapList(payload);
            Span<ushort> grap = stackalloc ushort[9];
            if (!list.TryGetGrapIdTable(grap)) return;
            ushort[] table = grap.ToArray();
            GordianLog.Debug(LogCategories.Lifecycle, $"GP_SERV_GRAP_LIST (0x051): face/race=0x{table[0]:X4} gear={string.Join(',', table[1..])}");
            LocalAppearanceReceived?.Invoke(table);
        }

        private void HandleWPos(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var wpos = new S2C_0x05B_WPos(payload);
            if (!wpos.IsValid) return;

            GordianLog.Debug(LogCategories.Lifecycle, $"Received GP_SERV_COMMAND_WPOS (0x05B): X={wpos.X:F2}, Y={wpos.Y:F2}, Z={wpos.Z:F2}, Dir={wpos.Direction}, UniqueNo=0x{wpos.UniqueNo:X8}, ActIndex={wpos.ActorIndex}, Mode={wpos.Mode}");
            WorldPositionReceived?.Invoke(new WorldPositionUpdate(wpos.UniqueNo, wpos.ActorIndex,
                new System.Numerics.Vector3(wpos.X, wpos.Y, wpos.Z), wpos.Direction, wpos.Mode));
        }

        private void HandleWPos2(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var wpos = new S2C_0x065_WPos2(payload);
            if (!wpos.IsValid) return;

            GordianLog.Debug(LogCategories.Lifecycle, $"Received GP_SERV_COMMAND_WPOS2 (0x065): X={wpos.X:F2}, Y={wpos.Y:F2}, Z={wpos.Z:F2}, Dir={wpos.Direction}, UniqueNo=0x{wpos.UniqueNo:X8}, ActIndex={wpos.ActorIndex}, Mode={wpos.Mode}");
            WorldPositionReceived?.Invoke(new WorldPositionUpdate(wpos.UniqueNo, wpos.ActorIndex,
                new System.Numerics.Vector3(wpos.X, wpos.Y, wpos.Z), wpos.Direction, wpos.Mode));
        }

        private void HandlePosPing(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            byte[] posPong = PosReplyBuilder?.Invoke(header.SequenceId) ?? LifecycleOutboundPackets.BuildPos(sequenceId: header.SequenceId, moveFrame: 1);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x015, header.SequenceId, posPong);
            }
            _ = _sendChunkCallback(posPong, true);
        }

        private void HandleFeatureRestrictions(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var restrictions = new S2C_0x0EE_FeatureRestrictions(payload);
            if (restrictions.IsValid)
            {
                _profile.ApplyServerRestrictions(restrictions);
                GordianLog.Info(LogCategories.Lifecycle, $"Server feature restrictions: received {restrictions.Value}, in force {_profile.FeatureRestrictions}");
            }
        }

        public async Task RequestZoneChangeAsync(uint rectId, float x, float y, float z, ushort actorIndex = 0)
        {
            byte[] packet = LifecycleOutboundPackets.BuildMapRect(rectId, x, y, z, actorIndex);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x05E, 0, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public Task RequestZoneChangeAsync(string rectTag, float x, float y, float z, ushort actorIndex = 0)
        {
            return RequestZoneChangeAsync(LifecycleOutboundPackets.MakeFourCc(rectTag), x, y, z, actorIndex);
        }

        public async Task RequestMogHouseExitAsync(MogHouseExitBit exitBit, MogHouseExitMode exitMode, float x = 0f, float y = 0f, float z = 0f, ushort actorIndex = 0)
        {
            byte[] packet = LifecycleOutboundPackets.BuildMapRect("zmrq", x, y, z, actorIndex, exitBit, exitMode);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x05E, 0, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        private int _pendingLogoutKind;

        /// <summary>
        /// The kind of the logout the client has asked for and not cancelled (null when none). LandSandBoat holds the request
        /// as the LEAVEGAME effect and answers it after its countdown with S2C 0x00B state 1 for both kinds, so this is what
        /// tells a Shut Down from a Log Out when that arrives.
        /// </summary>
        public ReqLogoutKind? PendingLogoutKind
        {
            get
            {
                int kind = Volatile.Read(ref _pendingLogoutKind);
                return kind == 0 ? null : (ReqLogoutKind)kind;
            }
        }

        /// <summary>Forgets a pending logout request (a new map server session starts without one).</summary>
        public void ClearPendingLogout() => Volatile.Write(ref _pendingLogoutKind, 0);

        /// <summary>
        /// The pending logout kind after sending C2S 0x0E7 with <paramref name="mode"/> and <paramref name="kind"/>, from
        /// <paramref name="pending"/>. Mirrors how LandSandBoat (https://github.com/LandSandBoat/server,
        /// <c>c2s/0x0e7_reqlogout.cpp</c>) applies the request: Toggle starts the request of that kind or cancels any
        /// pending one, On starts it (or changes the pending kind), Off cancels, and the mismatched On (logout kind with
        /// the shutdown mode or the reverse) does nothing. Mode and kind values from XiPackets
        /// (https://github.com/atom0s/XiPackets, <c>world/client/0x00E7</c>).
        /// </summary>
        public static ReqLogoutKind? ApplyLogoutRequest(ReqLogoutKind? pending, ReqLogoutMode mode, ReqLogoutKind kind)
        {
            return mode switch
            {
                ReqLogoutMode.Toggle => pending.HasValue ? null : kind,
                ReqLogoutMode.LogoutOn => kind == ReqLogoutKind.Logout ? kind : pending,
                ReqLogoutMode.ShutdownOn => kind == ReqLogoutKind.Shutdown ? kind : pending,
                ReqLogoutMode.Off => null,
                _ => pending
            };
        }

        public async Task RequestLogoutAsync(ReqLogoutMode mode = ReqLogoutMode.LogoutOn, ReqLogoutKind kind = ReqLogoutKind.Logout)
        {
            ReqLogoutKind? next = ApplyLogoutRequest(PendingLogoutKind, mode, kind);
            Volatile.Write(ref _pendingLogoutKind, next.HasValue ? (int)next.Value : 0);
            GordianLog.Info(LogCategories.Lifecycle, $"Requesting C2S 0x0E7: Mode={mode}, Kind={kind}; pending logout now {next?.ToString() ?? "none"}.");

            byte[] packet = LifecycleOutboundPackets.BuildReqLogout(mode, kind);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0E7, 0, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }
    }

    #endregion
}

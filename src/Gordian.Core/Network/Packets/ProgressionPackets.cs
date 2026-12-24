// src/Gordian.Core/Network/Packets/ProgressionPackets.cs
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Gordian.Core.Network.Packets
{
    #region Enums

    /// <summary>
    /// Event user control release mode for S2C 0x052.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x052_eventucoff.h).
    /// </summary>
    public enum EventUcOffMode : uint
    {
        Standard = 0,
        EventRecvPending = 1,
        CancelEvent = 2,
        CancelInput = 3,
        Fishing = 4
    }

    /// <summary>
    /// Mog house operation result for S2C 0x0FA.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x0fa_myroom_operation.h).
    /// </summary>
    public enum MyRoomOperationResult : byte
    {
        Ok = 0,
        PlantAdd = 1,
        PlantCheck = 2,
        PlantCrop = 3,
        PlantStop = 4,
        Layout = 5,
        BankIn = 6,
        End = 7
    }

    /// <summary>
    /// Merit interaction kind for C2S 0x0BE.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x0be_merits.h).
    /// </summary>
    public enum MeritCommandKind : byte
    {
        ChangeMode = 2,
        EditMode = 3
    }

    /// <summary>
    /// Fishing action mode for C2S 0x066 / 0x110.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x110_fishing_2.h).
    /// </summary>
    public enum FishingActionMode : byte
    {
        RequestCheckHook = 2,
        RequestEndMiniGame = 3,
        RequestRelease = 4,
        RequestPotentialTimeout = 5
    }

    /// <summary>
    /// Chocobo race request kind for C2S 0x09B.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x09b_chocobo_race_req.h).
    /// </summary>
    public enum ChocoboRaceReqKind : uint
    {
        Toteboard = 1,
        ChocoboList = 2
    }

    /// <summary>
    /// Chocobo race request parameter for C2S 0x09B: which racing window the client opened or closed.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x09b_chocobo_race_req.h).
    /// </summary>
    public enum ChocoboRaceReqParam : uint
    {
        None = 0x00,
        RacingWindowOpen = 0x0F,
        RacingWindowClose = 0x10,
        ChocoboListOpen = 0x11,
        ChocoboListClose = 0x12
    }

    /// <summary>
    /// Mog house interaction kind for C2S 0x0CB.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x0cb_myroom_is.h).
    /// </summary>
    public enum MyRoomIsKind : byte
    {
        Open = 1,
        Close = 2,
        Remodel = 5
    }

    #endregion

    #region Inbound S2C Decoders

    /// <summary>
    /// S2C 0x032 (GP_SERV_COMMAND_EVENT): Standard cutscene or dialogue event initiation.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x032_event.h).
    /// </summary>
    public readonly ref struct S2C_0x032_Event
    {
        public const ushort PacketId = 0x032;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort EventNum { get; }
        public ushort EventPara { get; }
        public ushort Mode { get; }
        public ushort EventNum2 { get; }
        public ushort EventPara2 { get; }
        public bool IsValid { get; }

        public S2C_0x032_Event(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 16)
            {
                UniqueNo = 0;
                ActIndex = 0;
                EventNum = 0;
                EventPara = 0;
                Mode = 0;
                EventNum2 = 0;
                EventPara2 = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            EventNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            EventPara = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            Mode = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            EventNum2 = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(12, 2));
            EventPara2 = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(14, 2));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x033 (GP_SERV_COMMAND_EVENTSTR): Event initiation carrying string parameters.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x033_eventstr.h).
    /// </summary>
    public readonly ref struct S2C_0x033_EventStr
    {
        public const ushort PacketId = 0x033;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort EventNum { get; }
        public ushort EventPara { get; }
        public ushort Mode { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x033_EventStr(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 12)
            {
                UniqueNo = 0;
                ActIndex = 0;
                EventNum = 0;
                EventPara = 0;
                Mode = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            EventNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            EventPara = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            Mode = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            IsValid = true;
        }

        public string GetStringParam(int index)
        {
            if (!IsValid || index < 0 || index >= 4) return string.Empty;
            int offset = 12 + (index * 16);
            if (_payload.Length < offset + 16) return string.Empty;

            var slice = _payload.Slice(offset, 16);
            int nullIdx = slice.IndexOf((byte)0);
            if (nullIdx >= 0) slice = slice.Slice(0, nullIdx);
            return Encoding.ASCII.GetString(slice);
        }

        public uint GetDataParam(int index)
        {
            if (!IsValid || index < 0 || index >= 8) return 0;
            int offset = 12 + 64 + (index * 4); // after 4 strings (64 bytes)
            if (_payload.Length < offset + 4) return 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(offset, 4));
        }
    }

    /// <summary>
    /// S2C 0x034 (GP_SERV_COMMAND_EVENTNUM): Event initiation carrying 8 numeric parameters.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x034_eventnum.h).
    /// </summary>
    public readonly ref struct S2C_0x034_EventNum
    {
        public const ushort PacketId = 0x034;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort EventNum { get; }
        public ushort EventPara { get; }
        public ushort Mode { get; }
        public ushort EventNum2 { get; }
        public ushort EventPara2 { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x034_EventNum(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 48)
            {
                UniqueNo = 0;
                ActIndex = 0;
                EventNum = 0;
                EventPara = 0;
                Mode = 0;
                EventNum2 = 0;
                EventPara2 = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(36, 2));
            EventNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(38, 2));
            EventPara = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(40, 2));
            Mode = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(42, 2));
            EventNum2 = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(44, 2));
            EventPara2 = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(46, 2));
            IsValid = true;
        }

        public int GetNumericParam(int index)
        {
            if (!IsValid || index < 0 || index >= 8) return 0;
            return BinaryPrimitives.ReadInt32LittleEndian(_payload.Slice(4 + (index * 4), 4));
        }
    }

    /// <summary>
    /// S2C 0x036 (GP_SERV_COMMAND_TALKNUM): a zone dialog message (the zone's dialog table, <c>ZoneDialogTable</c>)
    /// printed as the entity's line. Bit 15 of MesNum means "no entity name in front"; <see cref="Type"/> picks the
    /// log colour (0 = the standard message colour).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x036_talknum.h)
    /// and XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0036).
    /// </summary>
    public readonly ref struct S2C_0x036_TalkNum
    {
        public const ushort PacketId = 0x036;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort MessageId { get; }
        /// <summary>Bit 15 of MesNum: print the text without the entity's name in front (and skip validating the entity).</summary>
        public bool HideName { get; }
        public byte Type { get; }
        public bool IsValid { get; }

        public S2C_0x036_TalkNum(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 9)
            {
                UniqueNo = 0;
                ActIndex = 0;
                MessageId = 0;
                HideName = false;
                Type = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            ushort mesNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            MessageId = (ushort)(mesNum & 0x7FFF);
            HideName = (mesNum & 0x8000) != 0;
            Type = payload[8];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x02A (GP_SERV_COMMAND_TALKNUMWORK): a zone dialog message with up to four numbers (and, for events, a
    /// name) substituted into it. Bit 15 of MesNum means "no entity name in front" (LandSandBoat sets it for messages
    /// about the player). <see cref="Type"/> picks the log colour (0 = the standard message colour).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x02a_talknumwork.h)
    /// and XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x002A).
    /// </summary>
    public readonly ref struct S2C_0x02A_TalkNumWork
    {
        public const ushort PacketId = 0x02A;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort MessageId { get; }
        public bool HideName { get; }
        public byte Type { get; }
        public byte Flag { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x02A_TalkNumWork(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 0x1A)
            {
                UniqueNo = 0;
                ActIndex = 0;
                MessageId = 0;
                HideName = false;
                Type = 0;
                Flag = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0x14, 2));
            ushort mesNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0x16, 2));
            MessageId = (ushort)(mesNum & 0x7FFF);
            HideName = (mesNum & 0x8000) != 0;
            Type = payload[0x18];
            Flag = payload[0x19];
            IsValid = true;
        }

        /// <summary>Number parameter 0-3 (the text's 0x0A codes pick them by index).</summary>
        public int GetNumber(int index)
        {
            if (!IsValid || index < 0 || index >= 4) return 0;
            return BinaryPrimitives.ReadInt32LittleEndian(_payload.Slice(4 + index * 4, 4));
        }

        /// <summary>
        /// True when <see cref="GetName"/> is the speaker's name: the event form of the packet (<c>Flag</c> set, a string,
        /// no <c>UniqueNo</c>), where the client heads the message with <c>String</c> instead of an entity's name, whether
        /// or not the no-name bit is set. Otherwise (<c>Flag</c> 0) the string is only a text parameter (XiPackets 0x002A);
        /// LandSandBoat sends the entity's own name there.
        /// </summary>
        public bool NameIsSpeaker => IsValid && Flag != 0 && UniqueNo == 0 && _payload.Length > 0x1A && _payload[0x1A] != 0;

        /// <summary>The name parameter (an entity name the server sends instead of an entity), or empty.</summary>
        public string GetName()
        {
            if (!IsValid || _payload.Length < 0x1A + 32) return string.Empty;
            var slice = _payload.Slice(0x1A, 32);
            int nul = slice.IndexOf((byte)0);
            if (nul >= 0) slice = slice.Slice(0, nul);
            return Encoding.ASCII.GetString(slice);
        }
    }

    /// <summary>Reads a NUL-terminated (or full-width) ASCII string field of a packet payload; empty when out of range.</summary>
    internal static class PacketStrings
    {
        public static string Read(ReadOnlySpan<byte> payload, int offset, int length)
        {
            if (offset < 0 || length <= 0 || payload.Length < offset + length) return string.Empty;
            var slice = payload.Slice(offset, length);
            int nul = slice.IndexOf((byte)0);
            if (nul >= 0) slice = slice.Slice(0, nul);
            return slice.IsEmpty ? string.Empty : Encoding.ASCII.GetString(slice);
        }
    }

    /// <summary>
    /// S2C 0x027 (GP_SERV_COMMAND_TALKNUMWORK2): a zone dialog message with eight more numbers and two strings than
    /// 0x02A. Payload offsets (packet offset - 4): 0 u32 <c>UniqueNo</c>, 4 u16 <c>ActIndex</c>, 6 u16 <c>MesNum</c> (bit
    /// 15: no entity name in front), 8 u16 <c>Type</c> (picks the chat mode; 8 and up are mode 0), 10 <c>Flags</c> (1 and
    /// 2 pick the speaker name: see XiPackets), 12 <c>Num1[4]</c>, 28 <c>String1[32]</c>, 60 <c>String2[16]</c>, 76
    /// <c>Num2[8]</c>; 108 bytes. LandSandBoat sends it for the fishing lines (the message id + 0x8000, the item and the
    /// count in Num1, the player's name in String1) and for its "message with name" helper (String1 the named entity).
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0027)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x027_talknumwork2.cpp).
    /// </summary>
    public readonly ref struct S2C_0x027_TalkNumWork2
    {
        public const ushort PacketId = 0x027;
        public const int MinPayloadLength = 28;
        public const int PayloadLength = 108;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort MessageId { get; }
        public bool HideName { get; }
        public ushort Type { get; }
        public byte Flags { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x027_TalkNumWork2(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < MinPayloadLength)
            {
                UniqueNo = 0;
                ActIndex = 0;
                MessageId = 0;
                HideName = false;
                Type = 0;
                Flags = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            ushort mesNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            MessageId = (ushort)(mesNum & 0x7FFF);
            HideName = (mesNum & 0x8000) != 0;
            Type = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            Flags = payload[10];
            IsValid = true;
        }

        /// <summary>Number parameter 0-11: <c>Num1[0..3]</c>, then <c>Num2[0..7]</c> (0 when the packet is short).</summary>
        public int GetNumber(int index)
        {
            if (!IsValid || index < 0 || index >= 12) return 0;
            int offset = index < 4 ? 12 + (index * 4) : 76 + ((index - 4) * 4);
            return _payload.Length >= offset + 4 ? BinaryPrimitives.ReadInt32LittleEndian(_payload.Slice(offset, 4)) : 0;
        }

        /// <summary><c>String1</c>: a name (the fishing player, or the entity LandSandBoat names).</summary>
        public string GetString1() => IsValid ? PacketStrings.Read(_payload, 28, 32) : string.Empty;

        /// <summary><c>String2</c>: a speaker name override (XiPackets), empty from LandSandBoat.</summary>
        public string GetString2() => IsValid ? PacketStrings.Read(_payload, 60, 16) : string.Empty;
    }

    /// <summary>
    /// S2C 0x03B (GP_SERV_COMMAND_EVENTMES): a zone dialog message with no parameters. Payload: 0 u32 <c>UniqueNo</c>, 4
    /// u16 <c>ActIndex</c>, 6 u16 <c>Number</c> (bit 15: show the entity's name). LandSandBoat declares it but never sends
    /// it (its constructor is a TODO).
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x003B)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x03b_eventmes.h).
    /// </summary>
    public readonly ref struct S2C_0x03B_EventMes
    {
        public const ushort PacketId = 0x03B;
        public const int PayloadLength = 8;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort MessageId { get; }

        /// <summary>Bit 15 of <c>Number</c>. XiPackets: "determines if the message should make use of the given entity's name".</summary>
        public bool UsesName { get; }
        public bool IsValid { get; }

        public S2C_0x03B_EventMes(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < PayloadLength)
            {
                UniqueNo = 0;
                ActIndex = 0;
                MessageId = 0;
                UsesName = false;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            ushort number = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            MessageId = (ushort)(number & 0x7FFF);
            UsesName = (number & 0x8000) != 0;
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x043 (GP_SERV_COMMAND_TALKNUMNAME): a zone dialog message with a name. Payload: 0 u32 <c>UniqueNo</c>, 4 u16
    /// <c>ActIndex</c>, 6 u16 <c>MesNum</c> (bit 15: no entity name in front), 8 <c>Type</c> (chat mode), 12
    /// <c>sName[16]</c>; 28 bytes. LandSandBoat sends it with the player's name and the no-name bit.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0043)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x043_talknumname.cpp).
    /// </summary>
    public readonly ref struct S2C_0x043_TalkNumName
    {
        public const ushort PacketId = 0x043;
        public const int MinPayloadLength = 12;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public ushort MessageId { get; }
        public bool HideName { get; }
        public byte Type { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x043_TalkNumName(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < MinPayloadLength)
            {
                UniqueNo = 0;
                ActIndex = 0;
                MessageId = 0;
                HideName = false;
                Type = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload);
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            ushort mesNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            MessageId = (ushort)(mesNum & 0x7FFF);
            HideName = (mesNum & 0x8000) != 0;
            Type = payload[8];
            IsValid = true;
        }

        /// <summary><c>sName</c>: the name the message carries.</summary>
        public string GetName() => IsValid ? PacketStrings.Read(_payload, 12, 16) : string.Empty;
    }

    /// <summary>
    /// S2C 0x05C (GP_SERV_COMMAND_PENDINGNUM): new numeric parameters for the running event. Payload: <c>num[8]</c>
    /// (32 bytes), which the client copies into the event work zone from index 2 (where 0x034 puts an event's numbers).
    /// LandSandBoat sends it from <c>player:updateEvent(...)</c> with the values the script gives, before the 0x052 mode 1
    /// that lets the script go on (seen in our logs: the home point menus, 2026-10-01).
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x005C)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x05c_pendingnum.cpp).
    /// </summary>
    public readonly ref struct S2C_0x05C_PendingNum
    {
        public const ushort PacketId = 0x05C;
        public const int ParameterCount = 8;
        public const int PayloadLength = ParameterCount * 4;

        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x05C_PendingNum(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            IsValid = payload.Length >= PayloadLength;
        }

        /// <summary>Parameter 0-7 (work zone index 2-9).</summary>
        public int GetParameter(int index)
        {
            if (!IsValid || index < 0 || index >= ParameterCount) return 0;
            return BinaryPrimitives.ReadInt32LittleEndian(_payload.Slice(index * 4, 4));
        }
    }

    /// <summary>
    /// S2C 0x05D (PENDINGSTR in LandSandBoat): new string parameters for the running event. Payload: <c>num[9]</c> (36
    /// bytes, which the client ignores per XiPackets), then four <c>string[16]</c> at 36, 52, 68 and 84; 100 bytes. The
    /// client copies the strings into its event string buffer (what an event's 0x033 strings fill, read by the 0x1C n
    /// dialog code). LandSandBoat sends it from <c>player:updateEventString(...)</c>.
    /// <b>Beyond XiPackets:</b> it lists the packet as unknown; the name and its use are LandSandBoat's.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x005D)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x05d_pendingstr.cpp).
    /// </summary>
    public readonly ref struct S2C_0x05D_PendingStr
    {
        public const ushort PacketId = 0x05D;
        public const int NumberCount = 9;
        public const int StringCount = 4;
        public const int StringOffset = NumberCount * 4;
        public const int StringLength = 16;
        public const int PayloadLength = StringOffset + (StringCount * StringLength);

        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x05D_PendingStr(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            IsValid = payload.Length >= PayloadLength;
        }

        /// <summary>Number 0-8 (unused by the client, per XiPackets).</summary>
        public int GetNumber(int index)
        {
            if (!IsValid || index < 0 || index >= NumberCount) return 0;
            return BinaryPrimitives.ReadInt32LittleEndian(_payload.Slice(index * 4, 4));
        }

        /// <summary>String parameter 0-3.</summary>
        public string GetString(int index)
        {
            if (!IsValid || index < 0 || index >= StringCount) return string.Empty;
            return PacketStrings.Read(_payload, StringOffset + (index * StringLength), StringLength);
        }
    }

    /// <summary>
    /// S2C 0x052 (GP_SERV_COMMAND_EVENTUCOFF): Event user control state release / unlock.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x052_eventucoff.h).
    /// </summary>
    public readonly ref struct S2C_0x052_EventUcOff
    {
        public const ushort PacketId = 0x052;

        /// <summary>The raw 32-bit mode word: the release kind in the low byte, and for <see cref="EventUcOffMode.CancelEvent"/> the event id above it.</summary>
        public EventUcOffMode Mode { get; }
        public bool IsValid { get; }

        /// <summary>The release kind: the low byte of <see cref="Mode"/>.</summary>
        public EventUcOffMode Kind => (EventUcOffMode)((uint)Mode & 0xFF);

        /// <summary>
        /// For <see cref="EventUcOffMode.CancelEvent"/>, the id of the event to cancel (<c>Mode &gt;&gt; 8</c>); the retail client
        /// cancels only when it equals the running event's <c>EventPara</c> (XiPackets 0x0052). 0 for the other kinds.
        /// </summary>
        public uint EventId => Kind == EventUcOffMode.CancelEvent ? (uint)Mode >> 8 : 0;

        public S2C_0x052_EventUcOff(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 4)
            {
                Mode = EventUcOffMode.Standard;
                IsValid = false;
                return;
            }

            Mode = (EventUcOffMode)BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            IsValid = true;
        }
    }

    /// <summary>
    /// The quest and mission areas of the quest log. The value is the area's block of 256 bits in the
    /// <c>QuestOffer</c> / <c>QuestComplete</c> tables (8 words of the S2C 0x056 data per block).
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x0056</c>.
    /// </summary>
    public enum QuestLogArea : byte
    {
        SandOria = 0,
        Bastok = 1,
        Windurst = 2,
        Jeuno = 3,
        OtherAreas = 4,
        Outlands = 5,
        AhtUrhgan = 6,
        CrystalWar = 7,
        Abyssea = 8,
        Adoulin = 9,
        Coalition = 10
    }

    /// <summary>The table an S2C 0x056 <c>Port</c> fills.</summary>
    public enum MissionTable : byte
    {
        /// <summary>The port is one of the two fixed ports (0xFFFE, 0xFFFF) or unknown.</summary>
        None = 0,
        QuestOffer = 1,
        QuestComplete = 2,
        MissionComplete = 3
    }

    /// <summary>
    /// Where an S2C 0x056 <c>Port</c> puts its 8 data words: <see cref="MissionTable"/> and the word offset into it.
    /// Table values referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x0056</c>.
    /// </summary>
    public static class MissionPorts
    {
        /// <summary>Port 0xFFFE: The Voracious Resurgence mission (<c>data[0]</c>).</summary>
        public const ushort Tvr = 0xFFFE;

        /// <summary>Port 0xFFFF: the main mission information (nation, expansions).</summary>
        public const ushort Main = 0xFFFF;

        public const int QuestOfferWords = 88;
        public const int QuestCompleteWords = 88;
        public const int MissionCompleteWords = 32;

        /// <summary>The <c>RecBitFlag</c> value the retail client waits for before it reads the mission data.</summary>
        public const uint AllReceived = 0x83FFFFFF;

        /// <summary>Resolves a data port to its table and word offset; false for 0xFFFE, 0xFFFF and unknown ports.</summary>
        public static bool TryResolve(ushort port, out MissionTable table, out int wordOffset)
        {
            table = MissionTable.None;
            wordOffset = 0;
            switch (port)
            {
                case 0x0030 or 0x0038: table = MissionTable.MissionComplete; wordOffset = port - 0x20; return true;
                case >= 0x0050 and <= 0x0088 when (port & 7) == 0: table = MissionTable.QuestOffer; wordOffset = port - 0x50; return true;
                case >= 0x0090 and <= 0x00C8 when (port & 7) == 0: table = MissionTable.QuestComplete; wordOffset = port - 0x90; return true;
                case 0x00D0 or 0x00D8: table = MissionTable.MissionComplete; wordOffset = port - 0xD0; return true;
                case 0x00E0: table = MissionTable.QuestOffer; wordOffset = port - 0xA0; return true;
                case 0x00E8: table = MissionTable.QuestComplete; wordOffset = port - 0xA8; return true;
                case 0x00F0: table = MissionTable.QuestOffer; wordOffset = port - 0xA8; return true;
                case 0x00F8: table = MissionTable.QuestComplete; wordOffset = port - 0xB0; return true;
                case 0x0100: table = MissionTable.QuestOffer; wordOffset = port - 0xB0; return true;
                case 0x0108: table = MissionTable.QuestComplete; wordOffset = port - 0xB8; return true;
                default: return false;
            }
        }

        /// <summary>
        /// The <c>RecBitFlag</c> bit the retail client sets for a received port (0x80000000 for the two fixed ports, 0
        /// for an unknown port); the log is complete when the bits reach <see cref="AllReceived"/>.
        /// </summary>
        public static uint ReceivedBit(ushort port)
        {
            if (port is Tvr or Main) return 0x80000000u;
            int shift;
            switch (port)
            {
                case 0x0030 or 0x0038: shift = ((port - 0x20) >> 3) + 22; break;
                case >= 0x0050 and <= 0x0088 when (port & 7) == 0: shift = (port - 0x50) >> 3; break;
                case >= 0x0090 and <= 0x00C8 when (port & 7) == 0: shift = ((port - 0x90) >> 3) + 11; break;
                case 0x00D0 or 0x00D8: shift = ((port - 0xD0) >> 3) + 22; break;
                case 0x00E0: shift = (port - 0xA0) >> 3; break;
                case 0x00E8: shift = ((port - 0xA8) >> 3) + 11; break;
                case 0x00F0: shift = (port - 0xA8) >> 3; break;
                case 0x00F8: shift = ((port - 0xB0) >> 3) + 11; break;
                case 0x0100: shift = (port - 0xB0) >> 3; break;
                case 0x0108: shift = ((port - 0xB8) >> 3) + 11; break;
                default: return 0;
            }
            return 1u << shift;
        }
    }

    /// <summary>
    /// S2C 0x056 (GP_SERV_COMMAND_MISSION): Mission log and storyline progression state. The 8 data words mean one thing
    /// per <see cref="Port"/>: the main mission information (0xFFFF), the Voracious Resurgence mission (0xFFFE, word 0)
    /// or eight words of a quest/mission bit table (<see cref="MissionPorts.TryResolve"/>).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x056_mission.h)
    /// and XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x0056</c>.
    /// </summary>
    public readonly ref struct S2C_0x056_Mission
    {
        public const ushort PacketId = 0x056;

        public uint Nation { get; }
        public uint NationMission { get; }
        public uint ExpansionRotZ { get; }
        public uint ExpansionCoP { get; }
        public uint ExpansionCoP2 { get; }
        public ushort ExpansionAddons { get; }
        public ushort TalesBeginning { get; }
        public uint ExpansionSoA { get; }
        public uint ExpansionRoV { get; }
        public ushort Port { get; }
        public bool IsValid { get; }

        public bool IsMainPort => Port == 0xFFFF;

        /// <summary>True for the Voracious Resurgence port (0xFFFE), whose only data is word 0.</summary>
        public bool IsTvrPort => Port == MissionPorts.Tvr;

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x056_Mission(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 34)
            {
                Nation = 0;
                NationMission = 0;
                ExpansionRotZ = 0;
                ExpansionCoP = 0;
                ExpansionCoP2 = 0;
                ExpansionAddons = 0;
                TalesBeginning = 0;
                ExpansionSoA = 0;
                ExpansionRoV = 0;
                Port = 0;
                IsValid = false;
                return;
            }

            Nation = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            NationMission = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            ExpansionRotZ = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4));
            ExpansionCoP = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12, 4));
            ExpansionCoP2 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(16, 4));
            ExpansionAddons = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(20, 2));
            TalesBeginning = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(22, 2));
            ExpansionSoA = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(24, 4));
            ExpansionRoV = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(28, 4));
            Port = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(32, 2));
            IsValid = true;
        }

        /// <summary>Data word 0-7 (the quest and mission bit tables use all eight; 0 when the packet is short).</summary>
        public uint GetOtherData(int index)
        {
            if (!IsValid || index < 0 || index >= 8 || _payload.Length < (index + 1) * 4) return 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(index * 4, 4));
        }
    }

    /// <summary>
    /// S2C 0x055 (GP_SERV_COMMAND_SCENARIOITEM): Key item / scenario item possession bitmasks.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x055_scenarioitem.h).
    /// </summary>
    public readonly ref struct S2C_0x055_ScenarioItem
    {
        public const ushort PacketId = 0x055;

        public ushort TableIndex { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x055_ScenarioItem(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 130)
            {
                TableIndex = 0;
                IsValid = false;
                return;
            }

            // 64 bytes (16 uint32) GetItemFlag + 64 bytes (16 uint32) LookItemFlag + uint16 TableIndex
            TableIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(128, 2));
            IsValid = true;
        }

        public uint GetAcquiredFlag(int dwordIndex)
        {
            if (!IsValid || dwordIndex < 0 || dwordIndex >= 16) return 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(dwordIndex * 4, 4));
        }

        public uint GetSeenFlag(int dwordIndex)
        {
            if (!IsValid || dwordIndex < 0 || dwordIndex >= 16) return 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(64 + (dwordIndex * 4), 4));
        }
    }

    /// <summary>
    /// S2C 0x02E (GP_SERV_COMMAND_OPENMOGMENU): Server notification to open Mog House menu.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x02e_openmogmenu.h).
    /// </summary>
    public readonly ref struct S2C_0x02E_OpenMogMenu
    {
        public const ushort PacketId = 0x02E;
        public bool IsValid { get; }

        public S2C_0x02E_OpenMogMenu(ReadOnlySpan<byte> payload)
        {
            IsValid = true; // Header-only packet
        }
    }

    /// <summary>
    /// S2C 0x096 (GP_SERV_COMMAND_MYROOM_ENTER): Entering another player's Mog House result.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x096_myroom_enter.h).
    /// </summary>
    public readonly ref struct S2C_0x096_MyRoomEnter
    {
        public const ushort PacketId = 0x096;
        public byte Result { get; }
        public bool IsValid { get; }

        public S2C_0x096_MyRoomEnter(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 1)
            {
                Result = 0;
                IsValid = false;
                return;
            }

            Result = payload[0];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x0FA (GP_SERV_COMMAND_MYROOM_OPERATION): Mog house furniture / plant interaction response.
    /// The two references disagree on the layout. XiPackets (retail): u32 item no (0), u32 result (4), item index (8),
    /// category (9). LSB's unpacked struct: u16 item no (0), u8 result (2), item index (6), category (7). In the XiPackets
    /// layout payload 6-7 are the high half of the result and always 0, while LSB puts the item's slot and container
    /// there, so the layout is chosen from them; when both are 0 the two layouts read the same values anyway.
    /// Protocol specification referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x00FA)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x0fa_myroom_operation.h).
    /// </summary>
    public readonly ref struct S2C_0x0FA_MyRoomOperation
    {
        public const ushort PacketId = 0x0FA;

        public ushort MyroomItemNo { get; }
        public MyRoomOperationResult Result { get; }
        public byte MyroomItemIndex { get; }
        public byte MyroomCategory { get; }
        public bool IsValid { get; }

        public S2C_0x0FA_MyRoomOperation(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 10)
            {
                MyroomItemNo = 0;
                Result = MyRoomOperationResult.Ok;
                MyroomItemIndex = 0;
                MyroomCategory = 0;
                IsValid = false;
                return;
            }

            MyroomItemNo = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            bool lsbLayout = payload[6] != 0 || payload[7] != 0;
            if (lsbLayout)
            {
                Result = (MyRoomOperationResult)payload[2];
                MyroomItemIndex = payload[6];
                MyroomCategory = payload[7];
            }
            else
            {
                Result = (MyRoomOperationResult)payload[4];
                MyroomItemIndex = payload[8];
                MyroomCategory = payload[9];
            }
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x08C (GP_SERV_COMMAND_MERIT): Merit allocation entries (up to 61 per packet).
    /// <c>merit_count</c> is the number of entries in this packet, not a point total: a full menu refresh sends
    /// several packets, and a raise or lower sends one entry. An entry whose index has its low bit set means that
    /// merit (index - 1) was lowered back to 0 and should be removed.
    /// Protocol specification referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x008C)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x08c_merit.h).
    /// </summary>
    public readonly ref struct S2C_0x08C_Merit
    {
        public const ushort PacketId = 0x08C;
        public const int MaxEntries = 61;
        private const int EntrySize = 4;

        /// <summary>The <c>merit_count</c> field as sent: the number of entries in this packet.</summary>
        public ushort MeritCount { get; }

        /// <summary><see cref="MeritCount"/>, clamped to 61 and to the entries the payload actually holds.</summary>
        public int EntryCount { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x08C_Merit(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 4)
            {
                MeritCount = 0;
                EntryCount = 0;
                IsValid = false;
                return;
            }

            MeritCount = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            EntryCount = Math.Min(Math.Min((int)MeritCount, MaxEntries), (payload.Length - 4) / EntrySize);
            IsValid = true;
        }

        public (ushort Index, byte Next, byte Count) GetMeritEntry(int index)
        {
            if (!IsValid || index < 0 || index >= EntryCount) return (0, 0, 0);
            int offset = 4 + (index * EntrySize);

            ushort idx = BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(offset, 2));
            byte next = _payload[offset + 2];
            byte count = _payload[offset + 3];
            return (idx, next, count);
        }

        /// <summary>True when an entry's index has its low bit set: merit (index - 1) was lowered to 0.</summary>
        public static bool IsRemoval(ushort index) => (index & 1) != 0;
    }

    /// <summary>
    /// S2C 0x08D (GP_SERV_COMMAND_JOB_POINTS): Job point categories and levels (64 entries).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x08d_job_points.h).
    /// </summary>
    public readonly ref struct S2C_0x08D_JobPoints
    {
        public const ushort PacketId = 0x08D;
        public const int MaxEntries = 64;
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x08D_JobPoints(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            IsValid = payload.Length >= 256; // 64 * 4 bytes
        }

        public (int Index, int JobNo, int Next, int Level) GetJobPoint(int entryIndex)
        {
            if (!IsValid || entryIndex < 0 || entryIndex >= MaxEntries) return (0, 0, 0, 0);
            int offset = entryIndex * 4;

            ushort word1 = BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(offset, 2));
            ushort word2 = BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(offset + 2, 2));

            int index = word1 & 0x1F;
            int jobNo = (word1 >> 5) & 0x7FF;
            int next = word2 & 0x3FF;
            int level = (word2 >> 10) & 0x3F;

            return (index, jobNo, next, level);
        }
    }

    /// <summary>
    /// S2C 0x063 (GP_SERV_COMMAND_MISCDATA): a multi-type packet selected by the u16 <see cref="Type"/> at packet +0x04.
    /// The payload passed in starts at that type field: <c>type</c> (u16), <c>unknown06</c> (u16, the data size), then the
    /// per-type data at payload +4. Only the header and typed accessors live here; state updates are in
    /// <see cref="ProgressionState"/> and <see cref="LocalPlayerState"/>.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets, world/server/0x0063) and
    /// LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x063_miscdata_*.h).
    /// </summary>
    public readonly ref struct S2C_0x063_MiscData
    {
        public const ushort PacketId = 0x063;

        public const ushort TypeMerits = 0x02;
        public const ushort TypeMonstrosity1 = 0x03;
        public const ushort TypeMonstrosity2 = 0x04;
        public const ushort TypeJobPoints = 0x05;
        public const ushort TypeHomepoints = 0x06;
        public const ushort TypeUnity = 0x07;
        public const ushort TypeStatusIcons = 0x09;
        public const ushort TypeUnknown0A = 0x0A;

        /// <summary>Status icon slots in type 0x09.</summary>
        public const int StatusIconCount = 32;

        /// <summary>Job entries in type 0x05 (index = job id; entry 0 is unused).</summary>
        public const int JobPointJobCount = 24;

        /// <summary>Unity concords tracked by the Unity data; the arrays hold 11 entries.</summary>
        public const int UnityCount = 11;

        /// <summary>Words in the type 0x06 teleport unlock masks.</summary>
        public const int TeleportMaskWordCount = 16;

        /// <summary>A status icon timestamp meaning "no timer" (infinite or hidden).</summary>
        public const uint NoTimer = 0x7FFFFFFF;

        /// <summary>The icon id of an empty slot.</summary>
        public const ushort EmptyIcon = 0x00FF;

        private const int DataOffset = 4;
        private const int MeritsSize = 5;
        private const int MonstrositySize = 16;
        private const int JobPointsHeaderSize = 4;
        private const int JobPointEntrySize = 6;
        private const int StatusIconsSize = StatusIconCount * 2 + StatusIconCount * 4;
        private const int UnityHeaderSize = 8;
        private const int UnityWordsOffset = 10;

        private readonly ReadOnlySpan<byte> _payload;

        /// <summary>True when the header is present and the data is long enough for the type's layout.</summary>
        public bool IsValid { get; }
        public ushort Type { get; }

        public S2C_0x063_MiscData(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < DataOffset)
            {
                Type = 0;
                IsValid = false;
                return;
            }

            Type = BinaryPrimitives.ReadUInt16LittleEndian(payload);
            int needed = Type switch
            {
                TypeMerits => MeritsSize,
                TypeJobPoints => JobPointsHeaderSize + JobPointEntrySize * JobPointJobCount,
                TypeHomepoints => TeleportMaskWordCount * 4,
                TypeUnity => UnityHeaderSize,
                TypeStatusIcons => StatusIconsSize,
                TypeMonstrosity1 => MonstrositySize,
                _ => 0,
            };
            IsValid = payload.Length >= DataOffset + needed;
        }

        #region Type 0x02: merits

        /// <summary>Limit points (u16 at data +0).</summary>
        public ushort LimitPoints => IsType(TypeMerits) ? BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(DataOffset)) : (ushort)0;

        private ushort MeritWord => IsType(TypeMerits) ? BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(DataOffset + 2)) : (ushort)0;

        /// <summary>Merit points held (0-127).</summary>
        public int MeritPoints => MeritWord & 0x7F;

        /// <summary>Blue mage spell point bonus (0-63).</summary>
        public int BluBonus => (MeritWord >> 7) & 0x3F;

        /// <summary>Level 75+ with the Limit Breaker key item.</summary>
        public bool CanUseMeritMode => (MeritWord & (1 << 13)) != 0;

        /// <summary>The experience bar is capped, or the player is in merit mode.</summary>
        public bool XpCappedOrMeritMode => (MeritWord & (1 << 14)) != 0;

        /// <summary>Merit mode is on and the current job qualifies.</summary>
        public bool MeritModeEnabled => (MeritWord & (1 << 15)) != 0;

        /// <summary>Maximum merit points (data +4).</summary>
        public byte MaxMeritPoints => IsType(TypeMerits) ? _payload[DataOffset + 4] : (byte)0;

        #endregion

        #region Type 0x03: Monstrosity (1)

        /// <summary>
        /// The Gladiator rank the Status window's Profile shows: <c>(flags &gt;&gt; 2) &amp; 3</c> of the Monstrosity data's
        /// <c>flags</c> (data +4), 0 Gla(diator), 1 CG (Champion Gladiator), 2 HCG (High Champion Gladiator) (XiPackets
        /// world/server/0x0063, type 0x03).
        /// </summary>
        public int GladiatorRank => IsType(TypeMonstrosity1) ? (int)((BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(DataOffset + 4)) >> 2) & 3) : 0;

        /// <summary>The prestige the Profile shows: <c>prestige &amp; 0xFFFF</c> (u32 at data +12; XiPackets world/server/0x0063, type 0x03).</summary>
        public int Prestige => IsType(TypeMonstrosity1) ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(DataOffset + 12)) & 0xFFFF) : 0;

        #endregion

        #region Type 0x05: job points

        /// <summary>Whether job points are unlocked (bit 0 of the flags byte).</summary>
        public bool JobPointsUnlocked => IsType(TypeJobPoints) && (_payload[DataOffset] & 1) != 0;

        /// <summary>Capacity points, unspent job points and total spent for a job (1-23; index 0 is unused).</summary>
        public (ushort CapacityPoints, ushort JobPoints, ushort JobPointsSpent) GetJobPointsEntry(int jobNo)
        {
            if (!IsType(TypeJobPoints) || (uint)jobNo >= JobPointJobCount) return default;
            var e = _payload.Slice(DataOffset + JobPointsHeaderSize + jobNo * JobPointEntrySize, JobPointEntrySize);
            return (BinaryPrimitives.ReadUInt16LittleEndian(e),
                BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(2)),
                BinaryPrimitives.ReadUInt16LittleEndian(e.Slice(4)));
        }

        #endregion

        #region Type 0x06: teleport unlock masks

        /// <summary>
        /// One of the 16 mask words at data +0: home point x4, survival guide x4, waypoint x4, telepoint, atmos,
        /// eschan portal, unknown.
        /// </summary>
        public uint GetTeleportMaskWord(int index)
        {
            if (!IsType(TypeHomepoints) || (uint)index >= TeleportMaskWordCount) return 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(DataOffset + index * 4));
        }

        #endregion

        #region Type 0x07: Unity

        /// <summary>True for the current week, false for the previous week (data +0).</summary>
        public bool UnityCurrentWeek => IsType(TypeUnity) && _payload[DataOffset] != 0;

        /// <summary>The Unity data kind (data +1): 0 base, 1 members, 2 points, 0x14 personal, others raw values.</summary>
        public byte UnityDataType => IsType(TypeUnity) ? _payload[DataOffset + 1] : (byte)0;

        /// <summary>Base kind: Earth seconds since the Vana'diel epoch when the week was finalized (data +8); 0 while it runs.</summary>
        public uint UnityBaseTimestamp => HasUnityData(4) ? BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(DataOffset + 8)) : 0;

        /// <summary>Personal kind: the player's ranking points (u16 at data +8).</summary>
        public ushort UnityPersonalPoints => HasUnityData(2) ? BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(DataOffset + 8)) : (ushort)0;

        /// <summary>Members or points kind: one of the 11 u32 values that follow the u16 readiness flag (data +10).</summary>
        public uint GetUnityValue(int unity)
        {
            if ((uint)unity >= UnityCount || !HasUnityData(UnityWordsOffset - UnityHeaderSize + (unity + 1) * 4)) return 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(DataOffset + UnityWordsOffset + unity * 4));
        }

        private bool HasUnityData(int bytesAfterHeader) =>
            IsType(TypeUnity) && _payload.Length >= DataOffset + UnityHeaderSize + bytesAfterHeader;

        #endregion

        #region Type 0x09: status icons

        /// <summary>The icon id in a slot; <see cref="EmptyIcon"/> when empty.</summary>
        public ushort GetStatusIcon(int slot)
        {
            if (!IsType(TypeStatusIcons) || (uint)slot >= StatusIconCount) return EmptyIcon;
            return BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(DataOffset + slot * 2));
        }

        /// <summary>
        /// The end timestamp of a slot: the server's Vana'diel time in 1/60 s ticks, deliberately overflowing a u32
        /// (the client corrects for it); <see cref="NoTimer"/> for untimed or hidden effects.
        /// </summary>
        public uint GetStatusTimestamp(int slot)
        {
            if (!IsType(TypeStatusIcons) || (uint)slot >= StatusIconCount) return NoTimer;
            return BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(DataOffset + StatusIconCount * 2 + slot * 4));
        }

        #endregion

        private bool IsType(ushort type) => IsValid && Type == type;
    }

    /// <summary>
    /// S2C 0x111 (GP_SERV_COMMAND_ROE_ACTIVELOG): Records of Eminence active objectives (64 entries).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x111_roe_activelog.h).
    /// </summary>
    public readonly ref struct S2C_0x111_RoeActiveLog
    {
        public const ushort PacketId = 0x111;
        public const int MaxEntries = 64;
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x111_RoeActiveLog(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            IsValid = payload.Length >= 256; // 64 * 4 bytes
        }

        public (ushort ObjectiveId, uint Progress) GetActiveObjective(int index)
        {
            if (!IsValid || index < 0 || index >= MaxEntries) return (0, 0);
            uint raw = BinaryPrimitives.ReadUInt32LittleEndian(_payload.Slice(index * 4, 4));
            ushort id = (ushort)(raw & 0x0FFF);
            uint count = (raw >> 12) & 0x000FFFFF;
            return (id, count);
        }
    }

    /// <summary>
    /// S2C 0x112 (GP_SERV_COMMAND_ROE_LOG): Records of Eminence completed records log chunk.
    /// The server sends up to four chunks; <see cref="Offset"/> is the chunk index (0-3), which the client
    /// multiplies by 128 to get the byte offset into the 512-byte completed-records bit table.
    /// Protocol specification referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0112)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x112_roe_log.h).
    /// </summary>
    public readonly ref struct S2C_0x112_RoeLog
    {
        public const ushort PacketId = 0x112;
        public const int ChunkSize = 128;
        public const int ChunkCount = 4;

        /// <summary>The chunk index (0-3) as sent, not a byte offset; see <see cref="ByteOffset"/>.</summary>
        public ushort Offset { get; }

        /// <summary>Where this chunk's data goes in the completed-records bit table: <c>Offset * 128</c>.</summary>
        public int ByteOffset => Offset * ChunkSize;
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x112_RoeLog(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 130)
            {
                Offset = 0;
                IsValid = false;
                return;
            }

            Offset = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(128, 2));
            IsValid = true;
        }

        public ReadOnlySpan<byte> GetData()
        {
            return IsValid ? _payload.Slice(0, ChunkSize) : ReadOnlySpan<byte>.Empty;
        }
    }

    /// <summary>
    /// One conquest region record from S2C 0x05E. Owner is 0 for neutral, otherwise nation + 1
    /// (1 San d'Oria, 2 Bastok, 3 Windurst, 4 beastmen).
    /// </summary>
    public readonly record struct ConquestRegion(byte RankingWithBeastmen, byte RankingNoBeastmen, byte Graphics, byte Owner);

    /// <summary>
    /// The influence in the character's current region from S2C 0x05E: each side's share of all four influences
    /// (<see cref="Sandoria"/>, <see cref="Bastok"/>, <see cref="Windurst"/>, <see cref="Beastmen"/>) and each nation's share
    /// among the three nations alone (the <c>Pct</c> values), in percent.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x05e_conquest.cpp).
    /// </summary>
    public readonly record struct ConquestInfluence(byte Sandoria, byte Bastok, byte Windurst, byte Beastmen,
        byte SandoriaPct, byte BastokPct, byte WindurstPct)
    {
        /// <summary>Whether any side has influence (zero everywhere outside a conquest region).</summary>
        public bool HasInfluence => Sandoria + Bastok + Windurst + Beastmen > 0;
    }

    /// <summary>
    /// One beastmen stronghold from the S2C 0x05E Besieged block. <see cref="Mirrors"/> is the wire value; LandSandBoat
    /// sends the mirror count halved.
    /// </summary>
    public readonly record struct BesiegedStronghold(byte Orders, byte Forces, byte Level, bool MirrorDestroyed, byte Mirrors, byte Prisoners)
    {
        /// <summary>Decodes the packed 32-bit stronghold word (bits 0-2 orders, 3-10 forces, 11-14 level, 15 mirror destroyed, 16-19 mirrors, 20-23 prisoners).</summary>
        public static BesiegedStronghold FromWord(uint word) => new(
            (byte)(word & 0x7),
            (byte)((word >> 3) & 0xFF),
            (byte)((word >> 11) & 0xF),
            ((word >> 15) & 0x1) != 0,
            (byte)((word >> 16) & 0xF),
            (byte)((word >> 20) & 0xF));
    }

    /// <summary>
    /// S2C 0x05E (GP_SERV_COMMAND_CONQUEST): Conquest regional influence and Besieged overview. The payload is 176 bytes:
    /// a 156-byte conquest block (balance, alliance, 27 four-byte region records at 22, current-region percentages at 130,
    /// next tally at 136, conquest points at 140, beastmen percentage at 144) followed by a 20-byte Besieged block
    /// (overview word at 156, Mamook/Halvung/Arrapago stronghold words at 160/164/168, Imperial Standing at 172).
    /// XiPackets (world/server/0x005E) does not document this packet yet.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x05e_conquest.h).
    /// </summary>
    public readonly ref struct S2C_0x05E_Conquest
    {
        public const ushort PacketId = 0x05E;
        public const int PayloadSize = 176;
        public const int RegionCount = 27;

        private const int RegionsOffset = 22;
        private const int BesiegedOffset = 156;

        public byte Balance { get; }
        public byte Alliance { get; }

        /// <summary>San d'Oria/Bastok/Windurst share of the current region, in percent of all four influences (beastmen included).</summary>
        public byte CurrentRegionSandoria { get; }
        public byte CurrentRegionBastok { get; }
        public byte CurrentRegionWindurst { get; }

        /// <summary>San d'Oria/Bastok/Windurst share of the current region, in percent of the three nations only.</summary>
        public byte CurrentRegionSandoriaPct { get; }
        public byte CurrentRegionBastokPct { get; }
        public byte CurrentRegionWindurstPct { get; }

        /// <summary>Beastmen share of the current region, in percent of all four influences.</summary>
        public byte CurrentRegionBeastmen { get; }

        /// <summary>Days until the next conquest tally.</summary>
        public byte NextTally { get; }

        public uint ConquestPoints { get; }

        /// <summary>Astral Candescence holder (overview bits 0-1).</summary>
        public byte AstralCandescence { get; }

        /// <summary>Al Zahbi orders (overview bits 2-3).</summary>
        public byte AlZahbiOrders { get; }

        public BesiegedStronghold Mamook { get; }
        public BesiegedStronghold Halvung { get; }
        public BesiegedStronghold Arrapago { get; }
        public uint ImperialStanding { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x05E_Conquest(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < PayloadSize)
            {
                IsValid = false;
                return;
            }

            Balance = payload[0];
            Alliance = payload[1];
            CurrentRegionSandoria = payload[130];
            CurrentRegionBastok = payload[131];
            CurrentRegionWindurst = payload[132];
            CurrentRegionSandoriaPct = payload[133];
            CurrentRegionBastokPct = payload[134];
            CurrentRegionWindurstPct = payload[135];
            NextTally = payload[136];
            ConquestPoints = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(140, 4));
            CurrentRegionBeastmen = payload[144];

            uint overview = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(BesiegedOffset, 4));
            AstralCandescence = (byte)(overview & 0x3);
            AlZahbiOrders = (byte)((overview >> 2) & 0x3);
            Mamook = BesiegedStronghold.FromWord(BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(BesiegedOffset + 4, 4)));
            Halvung = BesiegedStronghold.FromWord(BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(BesiegedOffset + 8, 4)));
            Arrapago = BesiegedStronghold.FromWord(BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(BesiegedOffset + 12, 4)));
            ImperialStanding = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(172, 4));
            IsValid = true;
        }

        /// <summary>Gets region record <paramref name="regionIndex"/> (0 Ronfaure .. 26 Tavnazia), or default when invalid.</summary>
        public ConquestRegion GetRegion(int regionIndex)
        {
            if (!IsValid || regionIndex < 0 || regionIndex >= RegionCount) return default;
            ReadOnlySpan<byte> r = _payload.Slice(RegionsOffset + (regionIndex * 4), 4);
            return new ConquestRegion(r[0], r[1], r[2], r[3]);
        }
    }

    /// <summary>
    /// S2C 0x115 (GP_SERV_COMMAND_FISH): Fishing mini-game battle parameters and stamina.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x115_fish.h).
    /// </summary>
    public readonly ref struct S2C_0x115_Fish
    {
        public const ushort PacketId = 0x115;

        public ushort Stamina { get; }
        public ushort ArrowDelay { get; }
        public ushort Regen { get; }
        public ushort MoveFrequency { get; }
        public ushort ArrowDamage { get; }
        public ushort ArrowRegen { get; }
        public ushort Time { get; }
        public byte AnglerSense { get; }
        public uint Intuition { get; }
        public bool IsValid { get; }

        public S2C_0x115_Fish(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 20)
            {
                Stamina = 0;
                ArrowDelay = 0;
                Regen = 0;
                MoveFrequency = 0;
                ArrowDamage = 0;
                ArrowRegen = 0;
                Time = 0;
                AnglerSense = 0;
                Intuition = 0;
                IsValid = false;
                return;
            }

            Stamina = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            ArrowDelay = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(2, 2));
            Regen = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            MoveFrequency = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            ArrowDamage = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            ArrowRegen = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            Time = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(12, 2));
            AnglerSense = payload[14];
            Intuition = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(16, 4));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x073 (GP_SERV_COMMAND_CHOCOBO_TOTEBOARD): Chocobo racing betting odds (28 quinella pairs).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x073_chocobo_toteboard.h).
    /// </summary>
    public readonly ref struct S2C_0x073_ChocoboToteboard
    {
        public const ushort PacketId = 0x073;

        public uint SlotIndex { get; }
        public uint Ident { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x073_ChocoboToteboard(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 68) // 12 header + 28 * 2 odds
            {
                SlotIndex = 0;
                Ident = 0;
                IsValid = false;
                return;
            }

            SlotIndex = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Ident = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            IsValid = true;
        }

        public ushort GetOdds(int pairIndex)
        {
            if (!IsValid || pairIndex < 0 || pairIndex >= 28) return 0;
            return BinaryPrimitives.ReadUInt16LittleEndian(_payload.Slice(12 + (pairIndex * 2), 2));
        }
    }

    /// <summary>
    /// S2C 0x110 (GP_SERV_COMMAND_UNITY): Unity Concord points, deeds, and leader standing.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x110_unity.h).
    /// </summary>
    public readonly ref struct S2C_0x110_Unity
    {
        public const ushort PacketId = 0x110;

        public uint Sparks { get; }
        public ushort Deeds { get; }
        public ushort Plaudits { get; }
        public byte RoEUnityShared { get; }
        public byte RoEUnityLeader { get; }
        public bool IsValid { get; }

        public S2C_0x110_Unity(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 10)
            {
                Sparks = 0;
                Deeds = 0;
                Plaudits = 0;
                RoEUnityShared = 0;
                RoEUnityLeader = 0;
                IsValid = false;
                return;
            }

            uint sparksRaw = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Sparks = sparksRaw & 0x00FFFFFF;
            Deeds = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            Plaudits = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            RoEUnityShared = payload[8];
            RoEUnityLeader = payload[9];
            IsValid = true;
        }
    }

    #endregion

    #region Outbound C2S Builders

    /// <summary>
    /// Outbound packet builder for Progression, Cutscenes, Mog House, Merits, and RoE packets.
    /// Protocol specifications referenced from LandSandBoat (https://github.com/LandSandBoat/server/tree/base/src/map/packets/c2s).
    /// </summary>
    public static class ProgressionPacketBuilder
    {
        /// <summary>
        /// Builds C2S 0x05B (GP_CLI_COMMAND_EVENTEND): Conclude event or submit selection.
        /// </summary>
        public static byte[] BuildEventEnd(
            uint uniqueNo,
            uint endPara,
            ushort actIndex,
            ushort mode,
            ushort eventNum,
            ushort eventPara,
            ushort sequenceId = 0)
        {
            // Size: 20 bytes (Header: 4, Payload: 16)
            var packet = new byte[20];
            ushort headerWord = (ushort)(0x05B | (5 << 9)); // 5 * 4 = 20 bytes
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), uniqueNo);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), endPara);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(12, 2), actIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(14, 2), mode);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(16, 2), eventNum);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(18, 2), eventPara);

            return packet;
        }

        /// <summary>The bytes of C2S 0x060's <c>String</c>: the password window takes as many characters.</summary>
        public const int PasswordLength = 16;

        /// <summary>
        /// Builds C2S 0x060 (GP_CLI_COMMAND_PASSWARDS, 28 bytes): the text typed for an event (a door's password). Layout: u32
        /// <c>UniqueNo</c> at 4 and u16 <c>ActIndex</c> at 8, the event's as in 0x05B, u16 padding, <c>String[16]</c> at 12, with no
        /// terminator when all 16 characters are used. The retail client leaves its old buffer after the terminator (capture
        /// on local LandSandBoat, 2026-12-18, #1321); this sends zeros. LandSandBoat passes the text to the NPC's
        /// <c>onEventUpdate</c> and answers with S2C 0x052 modes 1 and 3.
        /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x0060) and
        /// LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x060_passwards.h).
        /// </summary>
        public static byte[] BuildPassword(uint uniqueNo, ushort actIndex, string text, ushort sequenceId = 0)
        {
            var packet = new byte[28];
            PacketHeader.Write(packet, 0x060, 7, sequenceId);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), uniqueNo);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(8, 2), actIndex);
            text ??= string.Empty;
            System.Text.Encoding.ASCII.GetBytes(text.AsSpan(0, Math.Min(text.Length, PasswordLength)), packet.AsSpan(12, PasswordLength));
            return packet;
        }

        /// <summary>
        /// Builds C2S 0x05C (GP_CLI_COMMAND_EVENTENDXZY): Conclude event with coordinate warp.
        /// </summary>
        public static byte[] BuildEventEndXzy(
            Vector3 position,
            uint uniqueNo,
            uint endPara,
            ushort eventNum,
            ushort eventPara,
            ushort actIndex,
            byte mode,
            sbyte dir,
            ushort sequenceId = 0)
        {
            // Size: 32 bytes (Header: 4, Payload: 28)
            var packet = new byte[32];
            ushort headerWord = (ushort)(0x05C | (8 << 9)); // 8 * 4 = 32 bytes
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            // Payload: float x, y, z (12 bytes)
            BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(4, 4), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(8, 4), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(packet.AsSpan(12, 4), position.Z);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16, 4), uniqueNo);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20, 4), endPara);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(24, 2), eventNum);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(26, 2), eventPara);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(28, 2), actIndex);
            packet[30] = mode;
            packet[31] = (byte)dir;

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x064 (GP_CLI_COMMAND_SCENARIOITEM): Mark scenario item / key item as read.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x064_scenarioitem.h).
        /// </summary>
        public static byte[] BuildScenarioItemRead(
            uint uniqueNo,
            ushort actIndex,
            ushort tableIndex,
            ReadOnlySpan<uint> lookItemFlags,
            ushort sequenceId = 0)
        {
            // Size: 76 bytes (Header: 4, Payload: 72)
            var packet = new byte[76];
            ushort headerWord = (ushort)(0x064 | (19 << 9)); // 19 * 4 = 76 bytes
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), uniqueNo);
            for (int i = 0; i < 16; i++)
            {
                uint val = i < lookItemFlags.Length ? lookItemFlags[i] : 0;
                BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8 + (i * 4), 4), val);
            }
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(72, 2), actIndex);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(74, 2), tableIndex);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x100 (GP_CLI_COMMAND_MYROOM_JOB): Change Main/Sub Job in Mog House.
        /// </summary>
        public static byte[] BuildMyRoomJob(byte mainJob, byte subJob, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x100 | (2 << 9)); // 2 * 4 = 8 bytes
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            packet[4] = mainJob;
            packet[5] = subJob;
            packet[6] = 0;
            packet[7] = 0;

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x0CB (GP_CLI_COMMAND_MYROOM_IS): Mog House operations (open, remodel, patio).
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x0cb_myroom_is.h).
        /// </summary>
        public static byte[] BuildMyRoomIs(MyRoomIsKind kind, byte param1, ushort param2, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x0CB | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            packet[4] = (byte)kind;
            packet[5] = param1;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), param2);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x0FA (GP_CLI_COMMAND_MYROOM_LAYOUT): Rearrange furniture in Mog House.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x0fa_myroom_layout.h).
        /// </summary>
        public static byte[] BuildMyRoomLayout(
            ushort itemNo,
            byte itemIndex,
            byte category,
            byte floor,
            byte x,
            byte y,
            byte z,
            byte rotation,
            ushort sequenceId = 0)
        {
            // Size: 16 bytes (Header: 4, Payload: 12)
            var packet = new byte[16];
            ushort headerWord = (ushort)(0x0FA | (4 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), itemNo);
            packet[6] = itemIndex;
            packet[7] = category;
            packet[8] = floor;
            packet[9] = x;
            packet[10] = y;
            packet[11] = z;
            packet[12] = rotation;

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x0FB (GP_CLI_COMMAND_MYROOM_BANKIN): clears a placed furnishing away (back into its Mog Safe, no
        /// longer installed). 8 bytes: u16 item no (+4), item index (+6), container (+7); the server answers with S2C 0x020
        /// for the item and 0x01C for the Storage size.
        /// Protocol specification referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x00FB)
        /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x0fb_myroom_bankin.h).
        /// </summary>
        public static byte[] BuildMyRoomBankIn(ushort itemNo, byte itemIndex, byte category, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x0FB | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), itemNo);
            packet[6] = itemIndex;
            packet[7] = category;

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x0BE (GP_CLI_COMMAND_MERITS): Spend merit points or toggle EXP/Limit mode.
        /// </summary>
        public static byte[] BuildMerits(MeritCommandKind kind, byte param1, ushort param2, uint param3 = 0, ushort sequenceId = 0)
        {
            // Size: 12 bytes (Header: 4, Payload: 8)
            var packet = new byte[12];
            ushort headerWord = (ushort)(0x0BE | (3 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            packet[4] = (byte)kind;
            packet[5] = param1;
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), param2);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), param3);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x0BF (GP_CLI_COMMAND_JOB_POINTS_SPEND): Spend job points.
        /// </summary>
        public static byte[] BuildJobPointsSpend(ushort index, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x0BF | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), index);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), 0);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x0C0 (GP_CLI_COMMAND_JOB_POINTS_REQ): Request job points info.
        /// </summary>
        public static byte[] BuildJobPointsReq(ushort sequenceId = 0)
        {
            // Size: 4 bytes (Header only)
            var packet = new byte[4];
            ushort headerWord = (ushort)(0x0C0 | (1 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);
            return packet;
        }

        /// <summary>
        /// Builds C2S 0x10C (GP_CLI_COMMAND_ROE_START): Start a Records of Eminence objective.
        /// </summary>
        public static byte[] BuildRoeStart(ushort objectiveId, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x10C | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), objectiveId);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), 0);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x10D (GP_CLI_COMMAND_ROE_REMOVE): Remove an active Records of Eminence objective.
        /// </summary>
        public static byte[] BuildRoeRemove(ushort objectiveId, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x10D | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), objectiveId);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), 0);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x10E (GP_CLI_COMMAND_ROE_CLAIM): Claim a completed Records of Eminence objective reward.
        /// </summary>
        public static byte[] BuildRoeClaim(ushort objectiveId, ushort sequenceId = 0)
        {
            // Size: 8 bytes (Header: 4, Payload: 4)
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x10E | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4, 2), objectiveId);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(6, 2), 0);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x05A (GP_CLI_COMMAND_REQCONQUEST): Request Conquest data.
        /// </summary>
        public static byte[] BuildReqConquest(ushort sequenceId = 0)
        {
            var packet = new byte[4];
            ushort headerWord = (ushort)(0x05A | (1 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);
            return packet;
        }

        /// <summary>
        /// Builds C2S 0x066 / 0x110 (GP_CLI_COMMAND_FISHING_2): Fishing mini-game interaction.
        /// </summary>
        public static byte[] BuildFishingAction(
            uint uniqueNo,
            int para,
            ushort actIndex,
            FishingActionMode mode,
            int para2 = 0,
            ushort sequenceId = 0)
        {
            // Size: 20 bytes (Header: 4, Payload: 16)
            var packet = new byte[20];
            ushort headerWord = (ushort)(0x110 | (5 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), uniqueNo);
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(8, 4), para);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(12, 2), actIndex);
            packet[14] = (byte)mode;
            packet[15] = 0;
            BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16, 4), para2);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x09B (GP_CLI_COMMAND_CHOCOBO_RACE_REQ): Chocobo race request.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x09b_chocobo_race_req.h).
        /// </summary>
        public static byte[] BuildChocoboRaceReq(ChocoboRaceReqParam param, ChocoboRaceReqKind kind, ushort sequenceId = 0)
        {
            // Size: 12 bytes (Header: 4, Payload: 8)
            var packet = new byte[12];
            ushort headerWord = (ushort)(0x09B | (3 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);

            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), (uint)param);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8, 4), (uint)kind);

            return packet;
        }

        /// <summary>
        /// Builds C2S 0x116 (GP_CLI_COMMAND_UNITY_MENU): Requests one block of the Unity Concord menu data.
        /// Packet layout referenced from XiPackets (world/client). <c>Kind</c> is a block index, not open/close:
        /// retail sends block 0 and then block 1, and the server answers each with 32 S2C 0x063 packets.
        /// </summary>
        public static byte[] BuildUnityMenu(uint blockIndex, ushort sequenceId = 0)
        {
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x116 | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), blockIndex);
            return packet;
        }

        /// <summary>
        /// Builds C2S 0x117 (GP_CLI_COMMAND_UNITY_QUEST): Request Unity quests.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x117_unity_quest.h).
        /// </summary>
        public static byte[] BuildUnityQuest(ushort sequenceId = 0)
        {
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x117 | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4, 4), 0);
            return packet;
        }

        /// <summary>
        /// Builds C2S 0x118 (GP_CLI_COMMAND_UNITY_TOGGLE): Toggle Unity chat.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x118_unity_toggle.h).
        /// </summary>
        public static byte[] BuildUnityToggle(bool active, ushort sequenceId = 0)
        {
            var packet = new byte[8];
            ushort headerWord = (ushort)(0x118 | (2 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2, 2), sequenceId);
            packet[4] = active ? (byte)1 : (byte)0;
            return packet;
        }
    }

    #endregion
}

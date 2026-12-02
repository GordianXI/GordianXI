// src/Gordian.Core/Network/HandshakePackets.cs
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Gordian.Core.Network
{
    /// <summary>
    /// Factory helpers for constructing binary-accurate client handshake sub-packets
    /// and login datagrams compatible with LandSandBoat (LSB).
    /// Sub-packet schemas (0x0A, 0x0B, 0x11) referenced from LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    public static class HandshakePackets
    {
        public const int LoginSubPacketSize = 92;
        public const int FfxiHeaderSize = 28;
        public const int FfxiChecksumSize = 16;
        public const int LoginDatagramTotalSize = FfxiHeaderSize + LoginSubPacketSize + FfxiChecksumSize; // 136 bytes

        /// <summary>
        /// Convenience overload that constructs and returns a standalone 92-byte GP_CLI_LOGIN (0x00A) sub-packet byte array.
        /// Intended primarily for unit tests, offline serialization, and isolated diagnostics.
        /// For high-performance networking paths, use the zero-allocation <see cref="BuildLoginSubPacket(Span{byte}, uint, string, string, ReadOnlySpan{byte}, uint, ushort)"/> overload.
        /// </summary>
        public static byte[] BuildLoginSubPacket(
            uint characterId,
            string characterName,
            string accountName,
            ReadOnlySpan<byte> ticket = default,
            uint clientVersion = 0,
            ushort sequenceId = 0)
        {
            byte[] packet = new byte[LoginSubPacketSize];
            BuildLoginSubPacket(packet.AsSpan(), characterId, characterName, accountName, ticket, clientVersion, sequenceId);
            return packet;
        }

        /// <summary>
        /// Writes the 92-byte GP_CLI_LOGIN (0x00A) sub-packet directly into a destination Span without allocations.
        /// </summary>
        public static void BuildLoginSubPacket(
            Span<byte> destination,
            uint characterId,
            string characterName,
            string accountName,
            ReadOnlySpan<byte> ticket = default,
            uint clientVersion = 0,
            ushort sequenceId = 0)
        {
            if (destination.Length < LoginSubPacketSize)
            {
                throw new ArgumentException($"Destination span must be at least {LoginSubPacketSize} bytes.", nameof(destination));
            }

            destination.Slice(0, LoginSubPacketSize).Clear();

            // 1. Header: ID 0x00A, Size 23 (23 * 4 = 92 bytes)
            // (id & 0x1FF) | ((size & 0x7F) << 9)
            ushort headerWord = (ushort)(0x00A | (23 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), sequenceId);

            // Offset 4: LoginPacketCheck (1 byte, computed below)
            // Offset 5: padding00 (1 byte, 0)
            // Offset 6: unknown00 (2 bytes, MyPort = 0)
            // Offset 8: unknown01 (4 bytes, MyIP = 0)
            // Offset 12: UniqueNo (4 bytes)
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(12, 4), characterId);

            // Offset 16..34: GrapIDTbl (18 bytes, already 0)

            // Offset 34..49: sName (15 bytes, null-terminated ASCII)
            if (!string.IsNullOrEmpty(characterName))
            {
                byte[] nameBytes = Encoding.ASCII.GetBytes(characterName);
                int nameLen = Math.Min(nameBytes.Length, 14); // Keep room for null terminator
                nameBytes.AsSpan(0, nameLen).CopyTo(destination.Slice(34, nameLen));
            }

            // Offset 49..64: sAccunt (15 bytes, null-terminated ASCII)
            if (!string.IsNullOrEmpty(accountName))
            {
                byte[] accBytes = Encoding.ASCII.GetBytes(accountName);
                int accLen = Math.Min(accBytes.Length, 14);
                accBytes.AsSpan(0, accLen).CopyTo(destination.Slice(49, accLen));
            }

            // Offset 64..80: Ticket (16 bytes)
            if (!ticket.IsEmpty)
            {
                int ticketLen = Math.Min(ticket.Length, 16);
                ticket.Slice(0, ticketLen).CopyTo(destination.Slice(64, ticketLen));
            }

            // Offset 80..84: Ver (4 bytes)
            BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(80, 4), clientVersion);

            // Offset 84..88: sPlatform (4 bytes: "WIN" + null, as retail sends; layout per XiPackets world/client)
            destination[84] = (byte)'W';
            destination[85] = (byte)'I';
            destination[86] = (byte)'N';
            destination[87] = 0x00;

            // Offset 88..90: uCliLang (2 bytes: 0 = Japanese, 1 = English)
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(88, 2), 1);

            // Offset 90..92: dammyArea (2 bytes: 0)
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(90, 2), 0);

            // Calculate LoginPacketCheck:
            // Sum of all bytes from offset 8 (unknown01) to offset 91 inclusive
            byte checksum = 0;
            for (int i = 8; i < LoginSubPacketSize; i++)
            {
                checksum += destination[i];
            }
            destination[4] = checksum;
        }

        /// <summary>
        /// Builds a full unencrypted 136-byte UDP datagram envelope containing the 28-byte FFXI header,
        /// 92-byte GP_CLI_LOGIN sub-packet, and 16-byte MD5 checksum.
        /// </summary>
        public static byte[] BuildLoginDatagram(
            uint characterId,
            string characterName,
            string accountName,
            ReadOnlySpan<byte> ticket = default,
            uint clientVersion = 0,
            ushort clientPacketSeq = 1)
        {
            byte[] datagram = new byte[LoginDatagramTotalSize];

            // 1. 28-byte FFXI Header
            // Byte 0..1: ClientPacketId (Client outgoing sequence)
            // Byte 2..3: ServerPacketId (ACK of last received server packet = 0)
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(0, 2), clientPacketSeq);
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(2, 2), 0);
            uint timestamp = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            BinaryPrimitives.WriteUInt32LittleEndian(datagram.AsSpan(8, 4), timestamp);

            // 2. 92-byte GP_CLI_LOGIN sub-packet at offset 28
            Span<byte> subPacketSpan = datagram.AsSpan(FfxiHeaderSize, LoginSubPacketSize);
            BuildLoginSubPacket(subPacketSpan, characterId, characterName, accountName, ticket, clientVersion, sequenceId: clientPacketSeq);

            // 3. 16-byte MD5 checksum computed over the 92-byte sub-packet at offset 120
            Span<byte> md5Span = datagram.AsSpan(FfxiHeaderSize + LoginSubPacketSize, FfxiChecksumSize);
            MD5.HashData(subPacketSpan, md5Span);

            return datagram;
        }
    }
}

// src/Gordian.Core/Resources/RetailSpellOrderFile.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Gordian.Core.Diagnostics;

namespace Gordian.Core.Resources
{
    /// <summary>
    /// The retail client's spell order, <c>USER/&lt;character id in hex&gt;/mix.dat</c> (#24), read only: GordianXI never
    /// writes in the game install. Layout (2204 bytes), decoded from a retail Manual move and two Auto sorts on local
    /// LandSandBoat (2026-12-13; docs/ui/retail-user-files.md):
    /// <list type="bullet">
    /// <item>0x00 u32 version (2); 0x04 u32 a per-character value (the same in the character's <c>aix.dat</c>; not decoded);
    /// 0x08 the MD5 of bytes 24 to the end, as in <c>es&lt;n&gt;.dat</c>.</item>
    /// <item>0x18 a 1024-bit set by spell id: the spells the order covers.</item>
    /// <item>0x98 u16 x 1024: the spell ids in list order, zero-padded. One list for every magic kind; each Magic category
    /// shows its kind's spells in this order.</item>
    /// <item>0x898 u32: the number of bits set at 0x18.</item>
    /// </list>
    /// The client writes the file at the next zone change after a Manual move or an Auto sort. A file with no order
    /// yet holds the header and zeros; the one untouched order seen holds every spell in id order. **Beyond XiPackets:** <c>lobby/Notes.md</c> says only that the
    /// <c>USER</c> folder holds the sort orders; the layout above is our own reading.
    /// </summary>
    public sealed class RetailSpellOrderFile
    {
        public const string FileName = "mix.dat";
        public const int Version = 2;
        public const int HeaderSize = 24;
        public const int SetOffset = 0x18;
        public const int OrderOffset = 0x98;
        public const int OrderLength = 1024;
        public const int CountOffset = 0x898;
        public const int Size = 0x89C;

        private readonly byte[] _set;

        private RetailSpellOrderFile(uint characterValue, byte[] set, IReadOnlyList<ushort> order, int count)
        {
            CharacterValue = characterValue;
            _set = set;
            Order = order;
            Count = count;
        }

        /// <summary>The u32 at 0x04 (the same in the character's <c>aix.dat</c>; meaning not known).</summary>
        public uint CharacterValue { get; }

        /// <summary>The spell ids in list order, without the zero padding (empty: no order yet).</summary>
        public IReadOnlyList<ushort> Order { get; }

        /// <summary>The u32 at 0x898 (the bits set at 0x18 in every file seen).</summary>
        public int Count { get; }

        /// <summary>Whether spell <paramref name="spellId"/>'s bit is set in the 0x18 set.</summary>
        public bool Covers(int spellId) =>
            spellId is >= 0 and < OrderLength && (_set[spellId >> 3] & (1 << (spellId & 7))) != 0;

        /// <summary>Whether the MD5 at 0x08 matches bytes 24 to the end.</summary>
        public static bool HasValidChecksum(ReadOnlySpan<byte> data)
        {
            if (data.Length < HeaderSize) return false;
            Span<byte> hash = stackalloc byte[16];
            MD5.HashData(data[HeaderSize..], hash);
            return hash.SequenceEqual(data.Slice(8, 16));
        }

        /// <summary>The file's contents, or null when it is short, of another version or fails its MD5.</summary>
        public static RetailSpellOrderFile? Parse(ReadOnlySpan<byte> data)
        {
            if (data.Length < Size) return null;
            if (BinaryPrimitives.ReadUInt32LittleEndian(data) != Version) return null;
            if (!HasValidChecksum(data)) return null;
            var order = new List<ushort>();
            var seen = new HashSet<ushort>();
            for (int i = 0; i < OrderLength; i++)
            {
                ushort id = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(OrderOffset + 2 * i));
                if (id != 0 && seen.Add(id)) order.Add(id);
            }
            return new RetailSpellOrderFile(BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4)),
                data.Slice(SetOffset, OrderLength / 8).ToArray(), order,
                (int)BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(CountOffset)));
        }

        /// <summary>
        /// Reads the <c>mix.dat</c> in a <c>USER</c> folder, read only. A missing, short, unreadable or bad-hash file is
        /// ignored (null) with a Debug line, never an error.
        /// </summary>
        public static RetailSpellOrderFile? TryRead(string userFolder)
        {
            string path = Path.Combine(userFolder, FileName);
            try
            {
                if (!File.Exists(path))
                {
                    GordianLog.Debug(LogCategories.Storage, $"No retail spell order at '{path}'.");
                    return null;
                }
                var file = Parse(File.ReadAllBytes(path));
                if (file == null) GordianLog.Debug(LogCategories.Storage, $"Ignoring '{path}': short, another version or a bad MD5.");
                return file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Debug(LogCategories.Storage, $"Could not read '{path}': {ex.Message}");
                return null;
            }
        }
    }
}

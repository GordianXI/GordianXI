// src/Gordian.Core/Resources/Tables/XiStringTable.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Gordian.Core.Resources.Tables
{
    /// <summary>
    /// A client string table in the <c>XISTRING</c> format (ROM/97 and some ROM/165 files, e.g. the lobby's status and
    /// help text ROM/165/71): the magic <c>XISTRING</c>, the string count as a u32 at 0x24, an index of 12-byte entries
    /// from 0x38 (u32 offset into the data, u16 length, u16 flags where bit 0 marks format codes, 4 unused bytes), then
    /// NUL-terminated CP932 strings. Layout as recorded in docs/ui/stock-ui.md (menu string tables, from the retail
    /// files); xi-tools (https://github.com/vekien/xi-tools) points at the same files. A parameter code inside a string
    /// (<see cref="ParamCodePrefix"/>) is written as <see cref="ParamMarker"/>.
    /// </summary>
    public sealed class XiStringTable
    {
        private static readonly byte[] Magic = "XISTRING"u8.ToArray();
        private const int CountOffset = 0x24, IndexOffset = 0x38, EntrySize = 12;

        /// <summary>
        /// The first four bytes of a parameter code: <c>FA 40 8C 03</c>, then 0x80 + the parameter's number, then 0x80 (six
        /// bytes). Read from ROM/165/73 on 2026-12-10 (#946, #947): #30 "Make a bid of {param1} gil / for the {param0}?" and
        /// #31 "Place {param0} / up on auction for {param1} gil?", whose retail texts (local LSB, 2026-12-08) put the item's
        /// name in parameter 0 and the gil in parameter 1. Decoded as CP932 the code reads as mojibake ("ⅰ・÷").
        /// </summary>
        public static ReadOnlySpan<byte> ParamCodePrefix => new byte[] { 0xFA, 0x40, 0x8C, 0x03 };

        private const int ParamCodeLength = 6;

        /// <summary>The text a parameter code is decoded to: <c>{param0}</c>, <c>{param1}</c>, ...</summary>
        public static string ParamMarker(int index) => "{param" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";

        static XiStringTable()
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
        }

        private readonly List<string> _strings;

        private XiStringTable(List<string> strings) => _strings = strings;

        public int Count => _strings.Count;

        /// <summary>The string at <paramref name="index"/>, or an empty string when out of range.</summary>
        public string this[int index] => (uint)index < (uint)_strings.Count ? _strings[index] : string.Empty;

        public static bool IsXiString(ReadOnlySpan<byte> data) => data.Length >= Magic.Length && data[..Magic.Length].SequenceEqual(Magic);

        /// <summary>Parses a table; null when the buffer is not an <c>XISTRING</c> table.</summary>
        public static XiStringTable? Parse(ReadOnlySpan<byte> data)
        {
            if (!IsXiString(data) || data.Length < IndexOffset) return null;
            int count = BinaryPrimitives.ReadInt32LittleEndian(data[CountOffset..]);
            if (count < 0 || IndexOffset + (long)count * EntrySize > data.Length) return null;

            Encoding text;
            try { text = Encoding.GetEncoding(932); }
            catch { text = Encoding.ASCII; }

            int dataStart = IndexOffset + count * EntrySize;
            var strings = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                int entry = IndexOffset + i * EntrySize;
                int offset = BinaryPrimitives.ReadInt32LittleEndian(data[entry..]);
                int at = dataStart + offset;
                if (offset < 0 || at >= data.Length)
                {
                    strings.Add(string.Empty);
                    continue;
                }
                var rest = data[at..];
                int end = rest.IndexOf((byte)0);
                strings.Add(Decode(text, end < 0 ? rest : rest[..end]));
            }
            return new XiStringTable(strings);
        }

        /// <summary>One string's CP932 text, each well-formed parameter code written as <see cref="ParamMarker"/>.</summary>
        private static string Decode(Encoding text, ReadOnlySpan<byte> bytes)
        {
            int at = bytes.IndexOf(ParamCodePrefix);
            if (at < 0) return text.GetString(bytes);
            var decoded = new StringBuilder();
            while (at >= 0 && at + ParamCodeLength <= bytes.Length && bytes[at + 4] >= 0x80 && bytes[at + 5] == 0x80)
            {
                decoded.Append(text.GetString(bytes[..at])).Append(ParamMarker(bytes[at + 4] - 0x80));
                bytes = bytes[(at + ParamCodeLength)..];
                at = bytes.IndexOf(ParamCodePrefix);
            }
            return decoded.Append(text.GetString(bytes)).ToString();
        }
    }
}

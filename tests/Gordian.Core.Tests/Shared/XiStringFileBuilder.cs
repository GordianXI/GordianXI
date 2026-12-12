// tests/Gordian.Core.Tests/Shared/XiStringFileBuilder.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// A synthetic <c>XISTRING</c> table (the layout <c>XiStringTable.Parse</c> reads): the magic, the row count at 0x24,
    /// 12-byte index entries from 0x38 (offset into the strings, then the length), then the NUL-terminated strings.
    /// Compiled into both test projects.
    /// </summary>
    internal static class XiStringFileBuilder
    {
        /// <summary>A table whose row n is <paramref name="rows"/>[n].</summary>
        public static byte[] Build(params string[] rows) => BuildRaw(Array.ConvertAll(rows, Encoding.ASCII.GetBytes));

        /// <summary>A table whose row n holds the bytes <paramref name="rows"/>[n] (format codes included).</summary>
        public static byte[] BuildRaw(params byte[][] rows)
        {
            var data = new List<byte>();
            var offsets = new int[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                offsets[i] = data.Count;
                data.AddRange(rows[i]);
                data.Add(0);
            }
            int dataStart = 0x38 + rows.Length * 12;
            var file = new byte[dataStart + data.Count];
            "XISTRING"u8.CopyTo(file);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x24), rows.Length);
            for (int i = 0; i < rows.Length; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x38 + i * 12), offsets[i]);
                BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x38 + i * 12 + 4), (ushort)rows[i].Length);
            }
            data.CopyTo(file, dataStart);
            return file;
        }
    }
}

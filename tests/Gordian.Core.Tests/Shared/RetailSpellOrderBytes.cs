// tests/Gordian.Core.Tests/Shared/RetailSpellOrderBytes.cs
using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Gordian.Core.Resources;

namespace Gordian.Tests.Shared
{
    /// <summary>Builds a retail <c>mix.dat</c> (#24) as the client writes it, for tests (never a copied retail file).</summary>
    public static class RetailSpellOrderBytes
    {
        /// <summary>A file holding <paramref name="order"/>, each id's bit set, the count and a valid MD5.</summary>
        public static byte[] Build(ushort[] order, int version = RetailSpellOrderFile.Version)
        {
            var data = new byte[RetailSpellOrderFile.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)version);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0x0510ADA8);
            for (int i = 0; i < order.Length; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(RetailSpellOrderFile.OrderOffset + 2 * i), order[i]);
                data[RetailSpellOrderFile.SetOffset + order[i] / 8] |= (byte)(1 << (order[i] % 8));
            }
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(RetailSpellOrderFile.CountOffset), (uint)order.Length);
            MD5.HashData(data.AsSpan(RetailSpellOrderFile.HeaderSize), data.AsSpan(8, 16));
            return data;
        }
    }
}

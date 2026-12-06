// tests/Gordian.Core.Tests/Shared/AugmentBundleDatBuilder.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// A <c>ROM/118/114</c>-shaped file for tests (#800): a <c>menu</c> header and an <c>mnc2</c> section holding the two
    /// reinforcement point curves, the 1024 bundles and the effect records, laid out as <c>AugmentBundleTable</c> reads them.
    /// Compiled into both test projects.
    /// </summary>
    internal sealed class AugmentBundleDatBuilder
    {
        private const int CurveBOffset = 0x40, BundlesOffset = 0x80, RecordsOffset = 0x3080, RecordSize = 76;

        private readonly List<(ushort Text, ushort Parameter, short[] Ranks)> _records = new() { (0, 0, new short[31]) };
        private readonly Dictionary<int, (ushort[] Records, bool MainHand)> _bundles = new();

        /// <summary>Curve A, rank 0-30 (the retail values by default).</summary>
        public int[] CurveA { get; } =
        {
            30, 50, 80, 120, 170, 220, 280, 340, 410, 480, 560, 650, 750, 860, 980, 1110, 1250, 1410, 1580, 1760, 1960, 2170,
            2400, 2650, 2910, 3180, 3460, 3760, 4070, 4400, 4750,
        };

        /// <summary>Curve B, rank 0-30 (the retail values by default).</summary>
        public int[] CurveB { get; } =
        {
            750, 1600, 2500, 3400, 4400, 5400, 6500, 7600, 8800, 10000, 11300, 12700, 14100, 15600, 17200, 18800, 20500, 22300,
            24200, 26200, 28300, 30500, 32800, 35200, 37700, 40400, 43200, 46100, 49200, 52400, 55800,
        };

        /// <summary>Adds an effect record (its value at rank r is <paramref name="perRank"/> x r unless <paramref name="ranks"/> is given) and returns its index.</summary>
        public ushort Effect(ushort text, ushort parameter = 0, int perRank = 1, short[]? ranks = null)
        {
            if (ranks == null)
            {
                ranks = new short[31];
                for (int r = 0; r < ranks.Length; r++) ranks[r] = (short)(perRank * r);
            }
            _records.Add((text, parameter, ranks));
            return (ushort)(_records.Count - 1);
        }

        /// <summary>Makes bundle <paramref name="index"/> of the given effect records.</summary>
        public AugmentBundleDatBuilder Bundle(int index, bool mainHand, params ushort[] records)
        {
            _bundles[index] = (records, mainHand);
            return this;
        }

        public byte[] Build()
        {
            int dataLength = RecordsOffset + _records.Count * RecordSize;
            int sectionLength = (16 + dataLength + 15) / 16 * 16;
            var file = new byte[32 + sectionLength + 16];
            Header(file.AsSpan(0), "menu", 1, 32);
            Header(file.AsSpan(32), "mnc2", 4, sectionLength);
            var data = file.AsSpan(48, dataLength);
            for (int r = 0; r < 31; r++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(data.Slice(r * 2), (ushort)CurveA[r]);
                BinaryPrimitives.WriteUInt16LittleEndian(data.Slice(CurveBOffset + r * 2), (ushort)CurveB[r]);
            }
            foreach (var (index, (records, mainHand)) in _bundles)
            {
                var slots = data.Slice(BundlesOffset + index * 12, 12);
                for (int s = 0; s < records.Length; s++) BinaryPrimitives.WriteUInt16LittleEndian(slots.Slice(s * 2), records[s]);
                if (mainHand) BinaryPrimitives.WriteUInt16LittleEndian(slots.Slice(8), 1);
            }
            for (int i = 0; i < _records.Count; i++)
            {
                var record = data.Slice(RecordsOffset + i * RecordSize, RecordSize);
                BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(8), _records[i].Text);
                BinaryPrimitives.WriteUInt16LittleEndian(record.Slice(10), _records[i].Parameter);
                for (int r = 0; r < 31; r++) BinaryPrimitives.WriteInt16LittleEndian(record.Slice(12 + r * 2), _records[i].Ranks[r]);
            }
            Header(file.AsSpan(32 + sectionLength), "end", 0, 16);
            return file;
        }

        private static void Header(Span<byte> at, string name, int type, int size)
        {
            for (int i = 0; i < name.Length; i++) at[i] = (byte)name[i];
            BinaryPrimitives.WriteUInt32LittleEndian(at.Slice(4), (uint)(type | (size / 16) << 7));
        }
    }
}

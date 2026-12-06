// src/Gordian.Core/Resources/Tables/AugmentBundleTable.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Containers;

namespace Gordian.Core.Resources.Tables
{
    /// <summary>
    /// One effect of a bundled augment: a string of the augment string table (<c>ROM/220/58</c>) or, from
    /// <see cref="AugmentBundleTable.FirstParametric"/> on, a code that takes <see cref="Parameter"/> (a pet heading and
    /// the string it scopes, a mask of stats, a weapon skill), and the value it prints at each rank, 0-30.
    /// </summary>
    public sealed record AugmentBundleEffect(ushort Text, ushort Parameter, IReadOnlyList<short> Ranks)
    {
        /// <summary>The value at <paramref name="rank"/> (clamped to the table).</summary>
        public int ValueAt(int rank) => Ranks.Count == 0 ? 0 : Ranks[Math.Clamp(rank, 0, Ranks.Count - 1)];
    }

    /// <summary>One bundle: its effects in the order the description numbers them, and whether a "Main hand:" heading leads them.</summary>
    public sealed record AugmentBundle(IReadOnlyList<AugmentBundleEffect> Effects, bool MainHand);

    /// <summary>
    /// The client's bundled augment table (#800): the augments of Odyssey gear, the Dynamis-Divergence necks and the like,
    /// which carry one bundle index and a rank in their extra data (augment kind 3). The table is the <c>mnc2</c> section
    /// of <c>ROM/118/114</c> (a <c>menu</c> container). Its data, from the section's payload:
    /// <list type="bullet">
    /// <item>0x00 and 0x40: two curves of 31 u16, the reinforcement points each rank needs (A: 30 ... 4750, B: 750 ...
    /// 55800); the description's footer shows the curve's value at the rank less the points held as "NextRP".</item>
    /// <item>0x80: 1024 bundles of six u16: up to four record indices (0 ends the list early), a flag (1 puts "Main hand:"
    /// before the effects) and a pad.</item>
    /// <item>0x3080: 76-byte effect records: four u16 the description does not read, the string (u16 at 8), its parameter
    /// (u16 at 10) and 31 s16 values, rank 0-30.</item>
    /// </list>
    /// Layout referenced from LandSandBoat (<c>scripts/data/augments.lua</c>, <c>xi.data.augments.bundles</c> and
    /// <c>rpCurves</c>; <c>scripts/enum/augment.lua</c>, <c>xi.augment.parametric</c>; https://github.com/LandSandBoat/server)
    /// and checked against the retail client on LandSandBoat (2026-12-04: bundle 63 at rank 18 prints "Main hand:",
    /// "Sword enhancement spell damage +360%", "Elemental weapon skill damage +65%", "DMG:+5", next rank in 23850 RP).
    /// **Beyond LandSandBoat:** the flag that adds "Main hand:".
    /// </summary>
    public sealed class AugmentBundleTable
    {
        /// <summary>The file the table is read from.</summary>
        public static readonly string RelativePath = Path.Combine("ROM", "118", "114.DAT");

        /// <summary>The ranks a value list covers (0-30).</summary>
        public const int RankCount = 31;

        /// <summary>The bundles in the table.</summary>
        public const int BundleCount = 1024;

        /// <summary>The first string code that is not a row of the string table but takes the record's parameter.</summary>
        public const ushort FirstParametric = 2049;

        private const int CurveBOffset = 0x40, BundlesOffset = 0x80, RecordsOffset = 0x3080, RecordSize = 76, SlotsPerBundle = 6, EffectSlots = 4;

        private readonly AugmentBundle?[] _bundles;

        private AugmentBundleTable(AugmentBundle?[] bundles, int[] curveA, int[] curveB)
        {
            _bundles = bundles;
            CurveA = curveA;
            CurveB = curveB;
        }

        /// <summary>Reinforcement points per rank, curve A (0) and B (1), from the table.</summary>
        public IReadOnlyList<int> CurveA { get; }

        /// <inheritdoc cref="CurveA"/>
        public IReadOnlyList<int> CurveB { get; }

        /// <summary>The bundle at <paramref name="index"/>, or null for an index the table leaves empty or does not have.</summary>
        public AugmentBundle? Bundle(uint index) => index < (uint)_bundles.Length ? _bundles[index] : null;

        /// <summary>Reads the table through <paramref name="load"/> (a relative DAT path to its bytes); null when it is missing or has no table.</summary>
        public static AugmentBundleTable? Load(Func<string, byte[]?> load)
        {
            ArgumentNullException.ThrowIfNull(load);
            var table = load(RelativePath) is { } bytes ? Parse(bytes) : null;
            if (table == null) GordianLog.Warn(LogCategories.Res, $"Bundled augment table {RelativePath} not found or without its mnc2 section; bundled augments print nothing.");
            return table;
        }

        /// <summary>Reads the table from <c>ROM/118/114</c>'s bytes; null when the <c>mnc2</c> section is missing or too short.</summary>
        public static AugmentBundleTable? Parse(ReadOnlySpan<byte> file)
        {
            foreach (var header in DatSectionWalker.ReadHeaders(file))
            {
                if (header.DatId != "mnc2") continue;
                var data = file.Slice(header.DataOffset, header.DataSizeBytes);
                if (data.Length < RecordsOffset) return null;
                int records = (data.Length - RecordsOffset) / RecordSize;
                var bundles = new AugmentBundle?[BundleCount];
                for (int b = 0; b < BundleCount; b++)
                {
                    var slots = data.Slice(BundlesOffset + b * SlotsPerBundle * 2, SlotsPerBundle * 2);
                    var effects = new List<AugmentBundleEffect>(EffectSlots);
                    for (int s = 0; s < EffectSlots; s++)
                    {
                        int record = BinaryPrimitives.ReadUInt16LittleEndian(slots.Slice(s * 2, 2));
                        if (record == 0) break;
                        if (record < records) effects.Add(ReadEffect(data.Slice(RecordsOffset + record * RecordSize, RecordSize)));
                    }
                    if (effects.Count > 0) bundles[b] = new AugmentBundle(effects, BinaryPrimitives.ReadUInt16LittleEndian(slots.Slice(EffectSlots * 2, 2)) != 0);
                }
                return new AugmentBundleTable(bundles, ReadCurve(data), ReadCurve(data.Slice(CurveBOffset)));
            }
            return null;
        }

        private static AugmentBundleEffect ReadEffect(ReadOnlySpan<byte> record)
        {
            var ranks = new short[RankCount];
            for (int r = 0; r < RankCount; r++) ranks[r] = BinaryPrimitives.ReadInt16LittleEndian(record.Slice(12 + r * 2, 2));
            return new AugmentBundleEffect(BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(8, 2)), BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(10, 2)), ranks);
        }

        private static int[] ReadCurve(ReadOnlySpan<byte> data)
        {
            var curve = new int[RankCount];
            for (int r = 0; r < RankCount; r++) curve[r] = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(r * 2, 2));
            return curve;
        }
    }
}

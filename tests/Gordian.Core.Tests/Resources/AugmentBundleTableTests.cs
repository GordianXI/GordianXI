// tests/Gordian.Core.Tests/Resources/AugmentBundleTableTests.cs
using System.Buffers.Binary;
using System.IO;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Tables;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>The bundled augment table (ROM/118/114's <c>mnc2</c> section; #800): its curves, bundles and records.</summary>
    public class AugmentBundleTableTests
    {
        [Fact]
        public void Load_ReadsRom118_114_TheCurvesBundlesAndRecords()
        {
            var dat = new AugmentBundleDatBuilder();
            ushort hp = dat.Effect(9, perRank: 10);
            ushort pet = dat.Effect(2064, parameter: 41, perRank: -1);
            dat.Bundle(1, mainHand: false, hp).Bundle(63, mainHand: true, hp, pet);
            string? asked = null;
            var table = AugmentBundleTable.Load(path => { asked = path; return dat.Build(); });

            Assert.Equal(Path.Combine("ROM", "118", "114.DAT"), asked);
            Assert.NotNull(table);
            Assert.Equal(24200, table!.CurveB[18]);
            Assert.Equal(560, table.CurveA[10]);
            var bundle = table.Bundle(63)!;
            Assert.True(bundle.MainHand);
            Assert.Equal(2, bundle.Effects.Count);
            Assert.Equal((ushort)9, bundle.Effects[0].Text);
            Assert.Equal(180, bundle.Effects[0].ValueAt(18));
            Assert.Equal((ushort)2064, bundle.Effects[1].Text);
            Assert.Equal((ushort)41, bundle.Effects[1].Parameter);
            Assert.Equal(-15, bundle.Effects[1].ValueAt(15));
            Assert.False(table.Bundle(1)!.MainHand);
            Assert.Null(table.Bundle(2));
            Assert.Null(table.Bundle(5000));
        }

        [Fact]
        public void Load_MissingOrWithoutTheSection_IsNull()
        {
            Assert.Null(AugmentBundleTable.Load(_ => null));
            Assert.Null(AugmentBundleTable.Parse(new byte[64]));
        }

        [Fact]
        public void Parse_ASectionTooShortForTheBundles_IsNull()
        {
            // The mnc2 section's header says 0x1000 bytes: less than the curves and the 1024 bundles (0x3080).
            var file = new AugmentBundleDatBuilder().Build();
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(32 + 4), 4 | (0x1000 / 16) << 7);
            Assert.Null(AugmentBundleTable.Parse(file));
        }

        [Fact]
        public void Parse_ARecordIndexPastTheRecords_IsLeftOut()
        {
            var dat = new AugmentBundleDatBuilder();
            ushort hp = dat.Effect(9, perRank: 10);
            dat.Bundle(1, mainHand: false, 999).Bundle(2, mainHand: false, 999, hp);
            var table = AugmentBundleTable.Parse(dat.Build())!;
            Assert.Null(table.Bundle(1));
            Assert.Equal((ushort)9, Assert.Single(table.Bundle(2)!.Effects).Text);
        }

        /// <summary>
        /// The retail table against the retail client on LandSandBoat (2026-12-04): bundle 63 is "Main hand:" with
        /// Sword enhancement spell damage +360%, Elemental weapon skill damage +65% and DMG:+5 at rank 18; bundle 221's
        /// weapon skill effect names its string ("\"Final Heaven\":", 697) in its parameter.
        /// </summary>
        [Fact]
        public void RetailTable_MatchesTheRetailClient()
        {
            var rm = new ResourceManager(RetailData.SkipIfMissing());
            var table = rm.AugmentBundles;
            Assert.NotNull(table);
            var bundle = table!.Bundle(63)!;
            Assert.True(bundle.MainHand);
            Assert.Equal(new ushort[] { 515, 1293, 30 }, new[] { bundle.Effects[0].Text, bundle.Effects[1].Text, bundle.Effects[2].Text });
            Assert.Equal(new[] { 360, 65, 5 }, new[] { bundle.Effects[0].ValueAt(18), bundle.Effects[1].ValueAt(18), bundle.Effects[2].ValueAt(18) });
            Assert.Equal((ushort)2076, table.Bundle(221)!.Effects[1].Text);
            Assert.Equal((ushort)697, table.Bundle(221)!.Effects[1].Parameter);
            Assert.Equal(50, table.CurveA[1]);
            Assert.Equal(55800, table.CurveB[30]);
        }
    }
}

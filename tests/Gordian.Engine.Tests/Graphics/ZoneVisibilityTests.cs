using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    public class ZoneVisibilityTests
    {
        [Theory]
        [InlineData(252.5f, 1.0f, 252.5f)]
        [InlineData(252.5f, 3.0f, 757.5f)]  // West Ronfaure at the default multiplier
        [InlineData(10.0f, 1.0f, 43.0f)]    // never under the client's 43-yalm floor
        public void GlobalDrawDistance_MultipliesAndFloors(float environment, float multiplier, float expected)
        {
            Assert.Equal(expected, ZoneVisibility.GlobalDrawDistance(environment, multiplier), 3);
        }

        [Theory]
        [InlineData(5.0f, LodSlots.High)]
        [InlineData(10.0f, LodSlots.Mid)]   // the near threshold is exclusive
        [InlineData(100.0f, LodSlots.Mid)]  // the mid threshold is inclusive
        [InlineData(100.5f, LodSlots.Low)]
        public void SelectSlot_UsesTheRecordThresholds(float distance, LodSlots expected)
        {
            Assert.Equal(expected, ZoneVisibility.SelectSlot(distance * distance, 10.0f, 100.0f));
        }

        private static PlacementVisibility Placement(float x, float own = 0.0f, LodSlots slots = LodSlots.All, int record = 0) =>
            new(record, new Vector3(x, 0, 0), own, slots, 10.0f, 100.0f);

        [Fact]
        public void IsVisible_CullsAtTheOwnOrTheGlobalDistance()
        {
            Assert.True(ZoneVisibility.IsVisible(Placement(59, own: 60), Vector3.Zero, null, -1, 500.0f, 1.0f));
            Assert.False(ZoneVisibility.IsVisible(Placement(61, own: 60), Vector3.Zero, null, -1, 500.0f, 1.0f));
            Assert.True(ZoneVisibility.IsVisible(Placement(170, own: 60), Vector3.Zero, null, -1, 500.0f, 3.0f));
            Assert.True(ZoneVisibility.IsVisible(Placement(499), Vector3.Zero, null, -1, 500.0f, 1.0f));
            Assert.False(ZoneVisibility.IsVisible(Placement(501), Vector3.Zero, null, -1, 500.0f, 1.0f));
        }

        [Fact]
        public void IsVisible_DrawsOnlyTheSlotForTheDistance()
        {
            Assert.True(ZoneVisibility.IsVisible(Placement(5, slots: LodSlots.High), Vector3.Zero, null, -1, 500.0f));
            Assert.False(ZoneVisibility.IsVisible(Placement(5, slots: LodSlots.Mid | LodSlots.Low), Vector3.Zero, null, -1, 500.0f));
            Assert.True(ZoneVisibility.IsVisible(Placement(200, slots: LodSlots.Mid | LodSlots.Low), Vector3.Zero, null, -1, 500.0f));
        }

        [Fact]
        public void IsVisible_ScalesTheDetailThresholds()
        {
            // West Ronfaure's trees switch from _h at 30 yalms; the default scale keeps them high detail to 50.
            var high = new PlacementVisibility(0, new Vector3(45, 0, 0), 0.0f, LodSlots.High, 30.0f, 50.0f);
            Assert.False(ZoneVisibility.IsVisible(high, Vector3.Zero, null, -1, 500.0f, 3.0f, lodScale: 1.0f));
            Assert.True(ZoneVisibility.IsVisible(high, Vector3.Zero, null, -1, 500.0f, 3.0f, ZoneVisibility.DefaultLodDistanceScale));
            Assert.False(ZoneVisibility.IsVisible(high with { Origin = new Vector3(51, 0, 0) }, Vector3.Zero, null, -1, 500.0f));
        }

        [Theory]
        [InlineData(false, 1.0f, 1.0f, 0.0f, 500.0f)] // Retail: authored start to 1.25 x the end, past the 300-yalm cut as retail's (#606 round 5)
        [InlineData(false, 3.0f, 3.0f, 0.0f, 1500.0f)] // Extended: x3
        [InlineData(true, 1.0f, 1.0f, 0.0f, 400.0f)]    // Retail dungeon: the authored fog, as vanilla retail (#653)
        [InlineData(true, 3.0f, 3.0f, 0.0f, 1200.0f)]   // Extended dungeon: x3, no outdoor end scale (#653)
        public void ApplyKeyframe_ScalesTheFogByItsOwnMultiplier(bool indoors, float large, float fog, float fogStart, float fogEnd)
        {
            var env = new ZoneEnvironmentSettings { DrawDistanceMultiplier = large, FogDistanceMultiplier = fog };
            env.ApplyKeyframe(new EnvironmentKeyframe { Indoors = indoors, TerrainFogStart = 0.0f, TerrainFogEnd = 400.0f, DrawDistance = 300.0f });
            Assert.Equal(fogStart, env.FogStart, 3);
            Assert.Equal(fogEnd, env.FogEnd, 3);
        }

        [Fact]
        public void ApplyKeyframe_LeavesMistShortOfTheDrawDistance()
        {
            // Vanilla retail fogs the far terrain into silhouettes before the cut (Konschtat image-14, #606 round 4), so
            // Valkurm's mist (148.5) is no longer stretched out to the draw distance as it was from the #70 captures.
            var env = new ZoneEnvironmentSettings();
            ZoneDrawPolicy.Retail.ApplyTo(env);
            env.ApplyKeyframe(new EnvironmentKeyframe { TerrainFogStart = 0.0f, TerrainFogEnd = 148.5f, DrawDistance = 302.0f });
            Assert.Equal(0.0f, env.FogStart, 3);
            Assert.Equal(148.5f * ZoneEnvironmentSettings.OutdoorFogEndScale, env.FogEnd, 3);
            Assert.True(env.FogEnd < ZoneVisibility.GlobalDrawDistance(302.0f, env.DrawDistanceMultiplier));
        }

        [Fact]
        public void Presets_SetTheDistancesAndTheRetailOneIsTheDefault()
        {
            var env = new ZoneEnvironmentSettings();
            Assert.Equal(ZoneDrawPolicy.Retail.LargeMultiplier, env.DrawDistanceMultiplier);
            Assert.Equal(ZoneDrawPolicy.Retail.SmallMultiplier, env.SmallDrawDistanceMultiplier);
            Assert.Equal(ZoneDrawPolicy.Retail.FogMultiplier, env.FogDistanceMultiplier);
            Assert.Equal(ZoneDrawPolicy.Retail.GeneratorMultiplier, env.GeneratorDistanceMultiplier);
            Assert.Equal(1.0f, ZoneDrawPolicy.Retail.LargeMultiplier);
            Assert.Equal(1.0f, ZoneDrawPolicy.Retail.SmallMultiplier);
            Assert.True(float.IsPositiveInfinity(ZoneDrawPolicy.Retail.SwayRange));

            ZoneDrawPolicy.For(ZoneDrawPreset.Minimum).ApplyTo(env);
            Assert.Equal(0.5f, env.SmallDrawDistanceMultiplier);
            Assert.Equal(ZoneDrawPolicy.Retail, ZoneDrawPolicy.For((ZoneDrawPreset)99));
            foreach (var preset in Enum.GetValues<ZoneDrawPreset>())
            {
                var policy = ZoneDrawPolicy.For(preset);
                Assert.True(policy.LargeMultiplier >= policy.SmallMultiplier || preset == ZoneDrawPreset.Extended);
                Assert.True(policy.LargeMultiplier >= ZoneDrawPolicy.Retail.LargeMultiplier);
                Assert.True(policy.SubPixelCull);
            }
            Assert.True(ZoneDrawPolicy.Low.SwayRange > ZoneDrawPolicy.Minimum.SwayRange);
        }

        [Fact]
        public void GeneratorDistances_AreAuthoredAtRetail_AndScaledAtExtended()
        {
            // Vanilla retail fades Eldieme's torch pools at the authored 5-22 yalms; Extended pushes them out with the
            // rest of the draw distance, as Windower's draw distance setting does (#653).
            var env = new ZoneEnvironmentSettings();
            Assert.Equal(1.0f, env.GeneratorDistanceMultiplier);
            ZoneDrawPolicy.Extended.ApplyTo(env);
            Assert.Equal(3.0f, env.GeneratorDistanceMultiplier);
            ZoneDrawPolicy.Retail.ApplyTo(env);
            Assert.Equal(1.0f, env.GeneratorDistanceMultiplier);
        }

        [Fact]
        public void IsVisible_HonoursTheCameraFloorsTable()
        {
            // Table 0 lists record 1 only.
            byte[] payload = new byte[0x40];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x14, 4), 0x20);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x20, 4), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x24, 4), 1);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x28, 4), 1);
            var tables = ZoneCullingTables.Parse(payload);

            Assert.True(ZoneVisibility.IsVisible(Placement(5, record: 1), Vector3.Zero, tables, 0, 500.0f));
            Assert.False(ZoneVisibility.IsVisible(Placement(5, record: 0), Vector3.Zero, tables, 0, 500.0f));
            Assert.True(ZoneVisibility.IsVisible(Placement(5, record: 0), Vector3.Zero, tables, -1, 500.0f)); // no table: all draw
            Assert.True(ZoneVisibility.IsVisible(Placement(5, record: -1), Vector3.Zero, tables, 0, 500.0f)); // generator-bound
            Assert.True(ZoneVisibility.IsVisible(PlacementVisibility.Always, new Vector3(9000, 0, 0), tables, 0, 10.0f));
        }
    }
}

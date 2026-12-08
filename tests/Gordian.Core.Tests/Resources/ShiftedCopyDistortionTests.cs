// tests/Gordian.Core.Tests/Resources/ShiftedCopyDistortionTests.cs
using System.Linq;
using Gordian.Core.Resources;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// Utsusemi's images (#882): the spell presentations' Distortion generators (linked data type 0x22) load as shifted
    /// copies, while a zone's heat haze (#603) stays a haze. Skipped without the game install.
    /// </summary>
    public class ShiftedCopyDistortionTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        /// <summary>
        /// Utsusemi: Ichi, Ni and San (animations 338-340, files 3138-3140) carry two, two and one Distortion generators,
        /// with op 0x32 haze offsets 0.12 / 0.14, 0.23 / 0.23 and 0.35; each loads as a shifted copy.
        /// </summary>
        [Theory]
        [InlineData(3138, "ds00", 0.12f)]
        [InlineData(3138, "ds01", 0.14f)]
        [InlineData(3139, "ds00", 0.23f)]
        [InlineData(3139, "ds01", 0.23f)]
        [InlineData(3140, "ds00", 0.35f)]
        public void UtsusemiDistortions_LoadAsShiftedCopies(int fileId, string generator, float hazeOffset)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var set = rm.GetSceneEffects(fileId);
            Assert.NotNull(set);

            var copy = Assert.Single(set!.Layers, l => l.Name == generator);
            Assert.True(copy.IsDistortion);
            Assert.True(copy.IsShiftedCopy);
            Assert.Equal(hazeOffset, copy.HazeOffset, 3);
            Assert.NotNull(copy.Emitter);
            Assert.Single(copy.MeshGroups);
        }

        /// <summary>Each Utsusemi file's heat-haze mesh <c>md00</c> (setup bit 0x0010) stays a haze (#731), not a copy.</summary>
        [Theory]
        [InlineData(3138)]
        [InlineData(3139)]
        [InlineData(3140)]
        public void UtsusemiHazeMesh_StaysAHaze(int fileId)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var set = rm.GetSceneEffects(fileId);
            Assert.NotNull(set);

            var hazeMesh = Assert.Single(set!.Layers, l => l.Name == "md00");
            Assert.True(hazeMesh.IsDistortion);
            Assert.False(hazeMesh.IsShiftedCopy);
        }

        /// <summary>West Ronfaure's brazier haze <c>dis2</c> (#603) is zone-placed and stays a heat haze.</summary>
        [Fact]
        public void ZoneHeatHaze_IsNotAShiftedCopy()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(rm.TryLoadZone(100, out var zone, out _));

            var haze = zone!.EffectLayers.First(l => l.IsDistortion && l.Name == "dis2");
            Assert.False(haze.IsShiftedCopy);
            Assert.DoesNotContain(zone.EffectLayers, l => l.IsShiftedCopy);
        }
    }
}

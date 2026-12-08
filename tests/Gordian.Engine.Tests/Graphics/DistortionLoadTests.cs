// tests/Gordian.Engine.Tests/Graphics/DistortionLoadTests.cs
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Engine.Tests.Resources;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>
    /// Which DATs' Distortion generators (linked data type 0x22) load, and as what, on synthetic DATs: a zone's placed one
    /// is a heat haze (#603), an action presentation's or scene file's a shifted copy (#882), a model's or worn gear's
    /// nothing.
    /// </summary>
    public class DistortionLoadTests
    {
        /// <summary>One auto-running Distortion generator <c>ds00</c>, attached as <paramref name="attach"/>.</summary>
        private static byte[] BuildDistortionDat(ParticleAttachType attach) => ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
            ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("ds00", "dist", Vector3.Zero, Vector2.Zero, maxLifeSpan: 140, autoRun: true,
                attach: attach, linkedType: ParticleLinkedDataType.Distortion), "ds00");

        [Fact]
        public void ActionOrSceneFile_LoadsItsDistortionAsAShiftedCopy()
        {
            var effects = ActorEffectLoader.Load(BuildDistortionDat(ParticleAttachType.TargetActor), cameraEffects: true);

            var copy = Assert.Single(effects!.Layers);
            Assert.Equal("ds00", copy.Name);
            Assert.True(copy.IsDistortion);
            Assert.True(copy.IsShiftedCopy);
            Assert.NotNull(copy.Emitter);
        }

        /// <summary>An action's heat-haze mesh (a static mesh with setup bit 0x0010, #731) refracts; it is not a shifted copy.</summary>
        [Fact]
        public void ActionHazeMesh_StaysAHaze()
        {
            byte[] dat = ZoneWaterGeneratorTests.Concat(
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh, ParticleMeshBuilder.BuildParticleMeshPayload("effect  md", 0x40), "md"),
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                    ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("md00", "md", Vector3.Zero, Vector2.Zero, maxLifeSpan: 100, autoRun: true,
                        attach: ParticleAttachType.TargetActor, hazeEffect: true), "md00"));

            var haze = Assert.Single(ActorEffectLoader.Load(dat, cameraEffects: true)!.Layers);
            Assert.True(haze.IsDistortion);
            Assert.False(haze.IsShiftedCopy);
        }

        [Fact]
        public void ModelOrWornGear_DropsItsDistortion()
        {
            // With its one generator dropped the DAT has no effect layers, which the loader reports as no effects at all.
            Assert.Null(ActorEffectLoader.Load(BuildDistortionDat(ParticleAttachType.SourceActor)));
        }

        [Fact]
        public void Zone_PlacedDistortionStaysAHeatHaze_AndAnActorAttachedOneIsDropped()
        {
            var placed = ZoneDataLoader.ParseZoneContainer(BuildDistortionDat(ParticleAttachType.None), zoneId: 4);
            var haze = Assert.Single(placed.EffectLayers);
            Assert.True(haze.IsDistortion);
            Assert.False(haze.IsShiftedCopy);

            var attached = ZoneDataLoader.ParseZoneContainer(BuildDistortionDat(ParticleAttachType.SourceActor), zoneId: 4);
            Assert.Empty(attached.EffectLayers);
        }
    }
}

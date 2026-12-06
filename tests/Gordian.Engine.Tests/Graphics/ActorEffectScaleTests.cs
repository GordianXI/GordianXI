// tests/Gordian.Engine.Tests/Graphics/ActorEffectScaleTests.cs
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Graphics;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>
    /// The scale a generator that names an actor gives its particles (#813): the actor's draw scale, grown by how far its
    /// skeleton's first box exceeds a 1.7 x 1.9 body, at most 3; 1 for a generator that names none.
    /// </summary>
    public class ActorEffectScaleTests
    {
        private static Skeleton WithBody(float width, float height) =>
            new(new List<SkeletonJoint> { new(-1, Quaternion.Identity, Vector3.Zero) }, null,
                new[] { new SkeletonBox(new Vector3(-width / 2f, -height, -1f), new Vector3(width / 2f, 0f, 1f)) });

        [Fact]
        public void NoActor_LeavesTheParticlesAtTheirSize()
        {
            Assert.Equal(1f, ActorEffectScale.Of(ParticleActorScale.None, 1f, 0.75f, WithBody(8f, 2f)));
        }

        /// <summary>A body no bigger than 1.7 x 1.9 (a Hume's 1.4 x 1.9) gives the actor's draw scale; so does no box.</summary>
        [Fact]
        public void AnOrdinaryBody_GivesTheDrawScale()
        {
            Assert.Equal(1.1f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 1.1f, WithBody(1.4f, 1.9f)), 4);
            Assert.Equal(0.9f, ActorEffectScale.Of(ParticleActorScale.Target, 1f, 0.9f, null), 4);
        }

        /// <summary>A wider body grows it by (amount + 13/16) / 2 per body width over 1.7, up to 3.</summary>
        [Fact]
        public void AWideBody_GrowsIt_UpToTheLimit()
        {
            // Width 3.4: one body width over, at amount 1 a growth of 1 + 1.8125 / 2.
            Assert.Equal(0.5f * 1.90625f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 0.5f, WithBody(3.4f, 1f)), 4);
            // The geomancy models' 8 x 2 box at 0.75 would be 3.27: held at 3.
            Assert.Equal(ActorEffectScale.Limit, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 0.75f, WithBody(8f, 2f)));
        }

        /// <summary>A small body (a Tarutaru's 0.8 x 1.04) shrinks it.</summary>
        [Fact]
        public void ASmallBody_ShrinksIt()
        {
            float step = 1.04f / 1.9f - 1f;
            Assert.Equal(1f + 1.8125f * 0.5f * step, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 1f, WithBody(0.8f, 1.04f)), 4);
        }

        /// <summary>
        /// The retail geomancy models (#813): every generator of an Indi- aura's model and of a luopan scales its size by the
        /// source actor at amount 1 and its position by none, on a skeleton whose first box is 8 x 2, so at size class 1
        /// (0.75) the bubble is drawn 3 times the DAT size.
        /// </summary>
        [Theory]
        [InlineData(GeomancyModels.FirstSetStart + 6)]  // the Indi-Regen aura
        [InlineData(GeomancyModels.SecondSetStart + 6)] // Geo-Regen's luopan
        public void RetailGeomancyModel_DrawsItsBubbleThreeTimesTheDatSize(uint model)
        {
            var effects = RetailManager().GetActorEffects(model)!;

            var definitions = effects.Layers.Select(l => l.Emitter!.Definition).ToList();
            Assert.All(definitions, d => Assert.Equal(ParticleActorScale.Source, d.ScaleSizeActor));
            Assert.All(definitions, d => Assert.Equal(ParticleActorScale.None, d.ScalePositionActor));
            Assert.Equal(8f, effects.Skeleton!.Boxes[0].Width, 3);
            Assert.Equal(2f, effects.Skeleton.Boxes[0].Height, 3);
            var sen8 = definitions.First(d => d.DatId == "sen8");
            Assert.Equal(ActorEffectScale.Limit, ActorEffectScale.Of(sen8.ScaleSizeActor, sen8.ScaleSizeAmount, effects.SizeScaleFor(1), effects.Skeleton));
            Assert.Equal(1f, ActorEffectScale.Of(sen8.ScalePositionActor, sen8.ScalePositionAmount, effects.SizeScaleFor(1), effects.Skeleton));
        }

        /// <summary>The retail Hume male base skeleton's body box (1.4 x 1.9) leaves a draw scale as it is.</summary>
        [Fact]
        public void RetailHumeMale_BodyBoxLeavesTheDrawScale()
        {
            var rm = RetailManager();
            string path = CharacterEquipmentResolver.GetBaseSkeletonPath(CharacterRace.HumeMale);
            var hume = EntityModelLoader.ReadSkeleton(rm.LoadDatBytes(path)!, path)!;

            Assert.Equal(1.4f, hume.Boxes[0].Width, 3);
            Assert.Equal(1.9f, hume.Boxes[0].Height, 3);
            Assert.Equal(1f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 1f, hume), 3);
        }

        private static ResourceManager RetailManager()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory!);
            rm.InitializeFileTable();
            return rm;
        }
    }
}

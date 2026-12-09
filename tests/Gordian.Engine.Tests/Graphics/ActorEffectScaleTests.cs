// tests/Gordian.Engine.Tests/Graphics/ActorEffectScaleTests.cs
using System.Linq;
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
    /// The scale a generator that names an actor gives its particles (#813, #827): the actor's draw scale, grown by the
    /// generator's amount (0 counting as 1) times how far its skeleton's first box exceeds a 1.7 x 1.9 body; 1 for a generator
    /// that names none.
    /// </summary>
    public class ActorEffectScaleTests
    {
        [Fact]
        public void NoActor_LeavesTheParticlesAtTheirSize()
        {
            Assert.Equal(1f, ActorEffectScale.Of(ParticleActorScale.None, 1f, 0.75f, SkeletonBuilder.WithBody(8f, 2f)));
        }

        /// <summary>A body no bigger than 1.7 x 1.9 (a Hume's 1.4 x 1.9) gives the actor's draw scale; so does no box.</summary>
        [Fact]
        public void AnOrdinaryBody_GivesTheDrawScale()
        {
            Assert.Equal(1.1f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 1.1f, SkeletonBuilder.WithBody(1.4f, 1.9f)), 4);
            Assert.Equal(0.9f, ActorEffectScale.Of(ParticleActorScale.Target, 1f, 0.9f, null), 4);
        }

        /// <summary>
        /// A wider body grows it by one per body width over 1.7, with no cap: Ifrit's 4 x 4 box by 2.35 (#889), the geomancy
        /// models' 8 x 2 box at 0.75 by 3.53, where retail draws a luopan's orb ring (#901).
        /// </summary>
        [Fact]
        public void AWideBody_GrowsIt()
        {
            // Width 3.4: one body width over, twice the draw scale.
            Assert.Equal(0.5f * 2f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 0.5f, SkeletonBuilder.WithBody(3.4f, 1f)), 4);
            Assert.Equal(4f / 1.7f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 1f, SkeletonBuilder.WithBody(4f, 4f)), 4);
            Assert.Equal(0.75f * 8f / 1.7f, ActorEffectScale.Of(ParticleActorScale.Source, 1f, 0.75f, SkeletonBuilder.WithBody(8f, 2f)), 4);
        }

        /// <summary>
        /// The amount takes that share of the step (#827): a Tarutaru's Indi- cast arcs (amount 0.3) at 0.86, her Protect
        /// (amount 0.5) at 0.77; amount 0 takes all of it, as her Astral Flow rings show (#889).
        /// </summary>
        [Theory]
        [InlineData(0.3f, 1f - 0.3f * (1f - 1.04f / 1.9f))]
        [InlineData(0.5f, 1f - 0.5f * (1f - 1.04f / 1.9f))]
        [InlineData(1f, 1.04f / 1.9f)]
        [InlineData(0f, 1.04f / 1.9f)]
        public void TheAmount_TakesItsShareOfTheStep(float amount, float expected)
        {
            Assert.Equal(expected, ActorEffectScale.Of(ParticleActorScale.Target, amount, 1f, SkeletonBuilder.WithBody(0.8f, 1.04f)), 4);
        }

        /// <summary>
        /// A small body (a Tarutaru's 0.8 x 1.04) shrinks it to 0.55: retail draws a Tarutaru summoner's Astral Flow rings at
        /// 0.55 of their size (#889).
        /// </summary>
        [Fact]
        public void ASmallBody_ShrinksIt()
        {
            Assert.Equal(1.04f / 1.9f, ActorEffectScale.Of(ParticleActorScale.Source, 0f, 1f, SkeletonBuilder.WithBody(0.8f, 1.04f)), 4);
        }

        /// <summary>
        /// The retail geomancy models (#813): every generator of an Indi- aura's model and of a luopan scales its size by the
        /// source actor at amount 1 (the orb rings <c>mh02</c>-<c>mh06</c> at the float just below it) and its position by none,
        /// on a skeleton whose first box is 8 x 2, so at size class 1 (0.75) the bubble is drawn 3.53 times the DAT size (#901).
        /// </summary>
        [Theory]
        [InlineData(GeomancyModels.FirstSetStart + 6)]  // the Indi-Regen aura
        [InlineData(GeomancyModels.SecondSetStart + 6)] // Geo-Regen's luopan
        public void RetailGeomancyModel_DrawsItsBubble3Point5TimesTheDatSize(uint model)
        {
            var effects = RetailManager().GetActorEffects(model)!;

            var definitions = effects.Layers.Select(l => l.Emitter!.Definition).ToList();
            Assert.All(definitions, d => Assert.Equal(ParticleActorScale.Source, d.ScaleSizeActor));
            Assert.All(definitions, d => Assert.Equal(ParticleActorScale.None, d.ScalePositionActor));
            Assert.Equal(8f, effects.Skeleton!.Boxes[0].Width, 3);
            Assert.Equal(2f, effects.Skeleton.Boxes[0].Height, 3);
            Assert.All(definitions, d => Assert.Equal(1f, d.ScaleSizeAmount, 5));
            Assert.All(definitions, d => Assert.Equal(0.75f * 8f / 1.7f, ActorEffectScale.Of(d.ScaleSizeActor, d.ScaleSizeAmount, effects.SizeScaleFor(1), effects.Skeleton), 3));
            var sen8 = definitions.First(d => d.DatId == "sen8");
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

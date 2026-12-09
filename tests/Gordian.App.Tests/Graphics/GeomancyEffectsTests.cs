// tests/Gordian.App.Tests/Graphics/GeomancyEffectsTests.cs
using System.Collections.Generic;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.World;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The frame an Indi- aura is drawn in (#813): the player's place and heading, with the player's own size taken out and
    /// the aura model's size class scale put in; and the frame and size of a generator that names an actor to scale by.
    /// </summary>
    public class GeomancyEffectsTests
    {
        /// <summary>
        /// #889: an action effect's generator scales each axis by the actor it names: the source (a Tarutaru summoner, box
        /// 0.8 x 1.04: 0.547) or the target (Ifrit, 4 x 4: 2.35); a spanning generator keeps its positions at the placement's
        /// scale; an actor not drawn counts as a plain body at the placement's scale.
        /// </summary>
        [Theory]
        [InlineData(ParticleActorScale.Source, ParticleActorScale.Source, false, 0.547f, 0.547f)]
        [InlineData(ParticleActorScale.None, ParticleActorScale.Target, false, 1f, 2.353f)]
        [InlineData(ParticleActorScale.Target, ParticleActorScale.Source, true, 1.1f, 0.547f)]
        public void ActionEffectScales_FollowTheNamedActor(ParticleActorScale position, ParticleActorScale size, bool spans, float expectedPosition, float expectedSize)
        {
            var own = new ParticleGeneratorDefinition { ScalePositionActor = position, ScaleSizeActor = size };
            var taru = new ActorAnchor(Matrix4x4.Identity, SkeletonBuilder.WithBody(0.8f, 1.04f), default);
            var ifrit = new ActorAnchor(Matrix4x4.Identity, SkeletonBuilder.WithBody(4f, 4f), default);
            var placement = Matrix4x4.CreateScale(1.1f);

            var (p, z) = ZoneTerrainRenderer.ActionEffectScales(own, spans, taru, ifrit, placement);

            Assert.Equal(expectedPosition, p, 3);
            Assert.Equal(expectedSize, z, 3);
        }

        /// <summary>
        /// #827: each axis takes its own amount's share of the body step. On a Tarutaru (step -0.453), position at amount 0.3
        /// gives 0.864 and size at amount 0.5 gives 0.773, as a Tarutaru's Indi- arcs and Protect show in retail.
        /// </summary>
        [Fact]
        public void ActionEffectScales_TakeEachAxisOwnAmount()
        {
            var own = new ParticleGeneratorDefinition
            {
                ScalePositionActor = ParticleActorScale.Source, ScalePositionAmount = 0.3f,
                ScaleSizeActor = ParticleActorScale.Source, ScaleSizeAmount = 0.5f,
            };
            var taru = new ActorAnchor(Matrix4x4.Identity, SkeletonBuilder.WithBody(0.8f, 1.04f), default);

            var (p, z) = ZoneTerrainRenderer.ActionEffectScales(own, false, taru, null, Matrix4x4.Identity);

            Assert.Equal(1f - 0.3f * (1f - 1.04f / 1.9f), p, 3);
            Assert.Equal(1f - 0.5f * (1f - 1.04f / 1.9f), z, 3);
        }

        /// <summary>An action effect's named actor that is not drawn counts as a plain body at the placement's scale.</summary>
        [Fact]
        public void ActionEffectScales_ForAnActorNotDrawn_UseThePlacement()
        {
            var own = new ParticleGeneratorDefinition { ScaleSizeActor = ParticleActorScale.Target };
            Assert.Equal(0.9f, ZoneTerrainRenderer.ActionEffectScales(own, false, null, null, Matrix4x4.CreateScale(0.9f)).Size, 4);
        }

        [Fact]
        public void RescaledAnchor_KeepsPlaceAndHeading_AndSwapsTheSize()
        {
            var heading = Matrix4x4.CreateRotationY(0.7f);
            var player = Matrix4x4.CreateScale(1.3f) * heading * Matrix4x4.CreateTranslation(10f, -5f, 3f);

            var aura = ZoneTerrainRenderer.RescaledAnchor(player, 0.75f);

            Assert.Equal(new Vector3(10f, -5f, 3f), aura.Translation);
            var expected = Matrix4x4.CreateScale(0.75f) * heading * Matrix4x4.CreateTranslation(10f, -5f, 3f);
            Assert.True(Vector3.Distance(Vector3.Transform(Vector3.UnitX, expected), Vector3.Transform(Vector3.UnitX, aura)) < 1e-4f);
            Assert.True(Vector3.Distance(Vector3.Transform(Vector3.UnitY, expected), Vector3.Transform(Vector3.UnitY, aura)) < 1e-4f);
        }

        /// <summary>
        /// The ground frame a rider's anchor keeps beside its seat-shifted model frame; an anchor that never set one (a mount's
        /// own) falls back to its model frame.
        /// </summary>
        [Fact]
        public void ActorAnchorGround_IsTheFrameBeforeTheSeatShift()
        {
            var ground = Matrix4x4.CreateTranslation(10f, -5f, 3f);
            var seated = Matrix4x4.CreateTranslation(0f, -1.2f, 0.3f) * ground;
            var rider = new ActorAnchor(ground, null, default) { GroundToWorld = ground } with { ModelToWorld = seated };

            Assert.Equal(ground, rider.Ground);
            Assert.Equal(seated, new ActorAnchor(seated, null, default).Ground);
        }

        /// <summary>
        /// A generator that names an actor (#813): its particles' positions scale by the generator's position scale instead
        /// of the actor's draw scale, while the joint stays on the drawn body.
        /// </summary>
        [Fact]
        public void ActorScaledFrame_ScalesPositionsByTheGenerator_AndKeepsTheJointOnTheBody()
        {
            var actor = Matrix4x4.CreateScale(0.75f) * Matrix4x4.CreateTranslation(10f, -5f, 3f);
            var joint = Matrix4x4.CreateTranslation(0f, 1.8f, 0f);
            var particle = new Vector3(0.5f, 1f, 0f);

            var placed = Vector3.Transform(particle, ZoneTerrainRenderer.ActorScaledFrame(joint, actor, 1f));

            // The display flip, then the particle at full size from the joint, 1.8 x 0.75 up.
            var expected = new Vector3(-0.5f, -1f, 0f) + new Vector3(0f, 1.8f * 0.75f, 0f) + new Vector3(10f, -5f, 3f);
            Assert.True(Vector3.Distance(expected, placed) < 1e-4f, $"{placed}");
        }

        /// <summary>
        /// The size factor on top of that frame: all of the size scale for a particle facing the camera in world space (which
        /// takes only its position from the frame), the part beyond the position scale for one turned with the frame.
        /// </summary>
        [Theory]
        [InlineData(ParticleBillBoardType.XYZ, 3f)]
        [InlineData(ParticleBillBoardType.XZ, 3f)]
        [InlineData(ParticleBillBoardType.Camera, 1.5f)]
        [InlineData(ParticleBillBoardType.None, 1.5f)]
        public void ActorScaledSize_LeavesOutWhatTheFrameGives(ParticleBillBoardType billboard, float expected)
        {
            var definition = new ParticleGeneratorDefinition { Setup = new StandardParticleSetup { BillBoardType = billboard } };
            Assert.Equal(expected, ZoneTerrainRenderer.ActorScaledSize(definition, 3f, 2f), 4);
        }

        [Fact]
        public void RescaledAnchor_OfADegenerateTransform_LeavesItAlone()
        {
            var flat = Matrix4x4.CreateScale(0f);
            Assert.Equal(flat, ZoneTerrainRenderer.RescaledAnchor(flat, 0.75f));
        }

        /// <summary>
        /// #777: an actor keeps its anchor after its body stops being drawn, so the weapon Afterglow and Indi aura instances
        /// went on finishing their particles there; an actor the viewport no longer draws counts as gone.
        /// </summary>
        [Fact]
        public void IsActorDrawn_NeedsTheViewportToDrawTheActor()
        {
            var world = new WorldState();
            var player = new PlayerEntity(0x01000002, 0x401) { IsSpawned = true };
            world.UpsertEntity(player);
            var anchors = new Dictionary<uint, ActorAnchor> { [player.ServerId] = new ActorAnchor(Matrix4x4.Identity, null, default) };

            Assert.True(ZoneTerrainRenderer.IsActorDrawn(player.ServerId, anchors, world, e => e.IsDrawnToOthers));
            Assert.False(ZoneTerrainRenderer.IsActorDrawn(player.ServerId, new Dictionary<uint, ActorAnchor>(), world, e => true)); // no anchor

            player.ApplyInvisible(true, wasInView: false); // invisible, nothing kept: no longer drawn, the anchor stays
            Assert.False(ZoneTerrainRenderer.IsActorDrawn(player.ServerId, anchors, world, e => e.IsDrawnToOthers));
            Assert.False(ZoneTerrainRenderer.IsActorDrawn(0x01000009, anchors, world, e => true)); // not in the world
            Assert.False(ZoneTerrainRenderer.IsActorDrawn(player.ServerId, anchors, null, e => true));
        }
    }
}

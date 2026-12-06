// tests/Gordian.App.Tests/Graphics/GeomancyEffectsTests.cs
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The frame an Indi- aura is drawn in (#813): the player's place and heading, with the player's own size taken out and
    /// the aura model's size class scale put in; and the frame and size of a generator that names an actor to scale by.
    /// </summary>
    public class GeomancyEffectsTests
    {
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
    }
}

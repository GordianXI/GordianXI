// tests/Gordian.App.Tests/Graphics/BlurAuraPassTests.cs
using System;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Models;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    public class BlurAuraPassTests
    {
        private static readonly BlurAura Garuda = new(11, 7, 400, new Vector4(0.75f), new Vector4(0.5f), 50f,
            new[] { new BlurAuraRing(new Vector3(0.5f), 12, 60f), new BlurAuraRing(new Vector3(0.5f), 10, 130f) });

        /// <summary>
        /// #889: Carbuncle's rings (model 16, <c>ROM/97/66</c>: (0, 0, 255) at alpha 30 and 20, (98, 98, 255) at 15, (102, 102,
        /// 255) at 20 and 30, base 128) tint its body sky blue, (1.17, 1.17, 1.6); Garuda's grey ones with base 192 brighten
        /// her evenly; an aura with no strength leaves the body as it is.
        /// </summary>
        [Fact]
        public void BodyTint_FollowsTheRingsAndTheBaseColour()
        {
            static BlurAuraRing Ring(byte rg, byte alpha) => new(new Vector3(rg / 255f, rg / 255f, 1f), alpha, 40f);
            var carbuncle = new BlurAura(11, 7, 200, new Vector4(128f / 255f), new Vector4(0.5f), 50f, new[]
            {
                Ring(0, 30), Ring(98, 15), Ring(0, 20), Ring(102, 20), Ring(102, 30), Ring(102, 30), Ring(102, 30),
            });
            var tint = EntityRenderer.AuraBodyTint(carbuncle);
            Assert.Equal(1.17f, tint.X, 2);
            Assert.Equal(tint.X, tint.Y);
            Assert.Equal(1.6f, tint.Z, 2);

            var garuda = EntityRenderer.AuraBodyTint(Garuda);
            Assert.Equal(1.45f, garuda.X, 2);
            Assert.Equal(garuda.X, garuda.Z);

            Assert.Equal(Vector3.One, EntityRenderer.AuraBodyTint(Garuda with { Rings = new[] { new BlurAuraRing(Vector3.One, 0, 60f) } }));
        }

        [Fact]
        public void RingParams_WidthFollowsTheRadius_AndTheRimFollowsTheFalloff()
        {
            var inner = EntityRenderer.AuraRingParams(Garuda, 0, 0f);
            var outer = EntityRenderer.AuraRingParams(Garuda, 1, 0f);

            Assert.Equal(60f * EntityRenderer.AuraWidthPerRadius, inner.Z, 6);
            Assert.Equal(130f * EntityRenderer.AuraWidthPerRadius, outer.Z, 6);
            Assert.Equal(400f * EntityRenderer.AuraRimPerFalloff, inner.W, 5);
        }

        [Fact]
        public void ShadowLight_UsesTheSunWhileUp_TheMoonWhileDown_AndNeverDropsBelowTheMinimumElevation()
        {
            var noon = EntityRenderer.ShadowLightDirection(new Vector3(0f, 1f, 0f));
            Assert.Equal(Vector3.UnitY, noon);

            // 16:26: the sun at elevation 0.40 toward +X is raised to the minimum, keeping its bearing.
            var late = EntityRenderer.ShadowLightDirection(Vector3.Normalize(new Vector3(0.917f, 0.399f, 0f)));
            Assert.Equal(EntityRenderer.ShadowMinElevation, late.Y, 4);
            Assert.True(late.X > 0f);
            Assert.Equal(1f, late.Length(), 4);

            // Night: the sun is below the horizon, so the shadow follows the moon opposite it.
            var night = EntityRenderer.ShadowLightDirection(Vector3.Normalize(new Vector3(0.5f, -0.8f, 0f)));
            Assert.True(night.Y >= EntityRenderer.ShadowMinElevation);
            Assert.True(night.X < 0f);
        }

        [Fact]
        public void ShadowGround_FitsTheSlopeAroundTheFeet_AndCapsLedges()
        {
            // #559: flat (or no collision samples) is level.
            Assert.Equal(Vector3.UnitY, EntityRenderer.ShadowGroundNormal(5f, 5f, 5f, 5f, 5f));
            Assert.Equal(Vector3.UnitY, EntityRenderer.ShadowGroundNormal(5f, null, null, null, null));
            // Ground rising 0.5 per yalm to the east tilts the normal west.
            float r = EntityRenderer.ShadowGroundSampleRadius;
            var east = EntityRenderer.ShadowGroundNormal(0f, 0.5f * r, -0.5f * r, 0f, 0f);
            Assert.Equal(Vector3.Normalize(new Vector3(-0.5f, 1f, 0f)).X, east.X, 4);
            Assert.Equal(0f, east.Z, 4);
            // A sample on a 3-yalm ledge to the north is capped at the steepest slope.
            var ledge = EntityRenderer.ShadowGroundNormal(0f, 0f, 0f, 3f, 0f);
            Assert.Equal(Vector3.Normalize(new Vector3(0f, 1f, -EntityRenderer.ShadowMaxGroundGradient)).Z, ledge.Z, 4);
            // The caster's own nudge is far smaller than the ground pull.
            Assert.True(EntityRenderer.ShadowCasterPull < EntityRenderer.ShadowEyePull / 10f);
        }

        // #738: the model's world as the renderer builds it (Y flipped to display space, then placed at the feet), and the
        // level ground through the feet. Joints are in model space, +Y down.
        private static readonly Vector3 Feet = new(3f, 10f, -2f);
        private static readonly Matrix4x4 FeetWorld = Matrix4x4.CreateScale(1f, -1f, 1f) * Matrix4x4.CreateTranslation(Feet);

        private static bool UnderLevelGround(params Vector3[] joints) =>
            EntityRenderer.IsBodyUnderGround(joints, FeetWorld, Vector3.UnitY, Vector3.Dot(Vector3.UnitY, Feet));

        [Fact]
        public void IsBodyUnderGround_AStandingWormHasNotSunk_AWormRestingUnderHas()
        {
            // Joints as model 424's, standing (its tail below the feet) and on sp1's last frame.
            Assert.False(UnderLevelGround(Vector3.Zero, new Vector3(0f, -0.5f, 0f), new Vector3(0f, -0.98f, 0f), new Vector3(0f, 0.17f, 0f)));
            Assert.True(UnderLevelGround(Vector3.Zero, new Vector3(0.1f, 0.6f, 0f), new Vector3(0.2f, 1.31f, 0f)));
        }

        [Theory]
        [InlineData(0.9f, true)]
        [InlineData(1.1f, false)]
        public void IsBodyUnderGround_AJointWithinTheMarginAboveTheGroundStaysUnder(float marginsAbove, bool under)
        {
            var joint = new Vector3(0f, -marginsAbove * EntityRenderer.ShadowMinBodyAboveGround, 0f);
            Assert.Equal(under, UnderLevelGround(new Vector3(0f, 1f, 0f), joint));
        }

        [Fact]
        public void IsBodyUnderGround_JointsAtTheFeetOrNoJointsHaveNotSunk()
        {
            // The plain chair and the models whose idle keeps every joint at the root.
            Assert.False(UnderLevelGround(Vector3.Zero, Vector3.Zero));
            Assert.False(UnderLevelGround());
        }

        [Fact]
        public void IsBodyUnderGround_MeasuresFromTheTiltedGroundPlane()
        {
            // A joint 0.3 above the feet and a yalm east, where the ground rises 0.5 per yalm: under that slope.
            var slope = Vector3.Normalize(new Vector3(-0.5f, 1f, 0f));
            var joint = new Vector3(1f, -0.3f, 0f);
            Assert.False(UnderLevelGround(joint));
            Assert.True(EntityRenderer.IsBodyUnderGround(new[] { joint }, FeetWorld, slope, Vector3.Dot(slope, Feet)));
        }

        [Fact]
        public void StandsAtRest_AChainStandingFromTheRootCanSink_AFlatSkeletonCannot()
        {
            // #738: a worm-like chain standing up from the root in bind pose (model space, +Y down) can sink; the plain
            // chair's joints all sit at the root, so its idle tells nothing about its mesh and it keeps its shadow.
            var chain = new Skeleton(new[]
            {
                new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero),
                new SkeletonJoint(0, Quaternion.Identity, new Vector3(0f, -0.9f, 0f)),
                new SkeletonJoint(1, Quaternion.Identity, new Vector3(0f, -0.9f, 0f)),
            });
            var flat = new Skeleton(new[]
            {
                new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero),
                new SkeletonJoint(0, Quaternion.Identity, Vector3.Zero),
                new SkeletonJoint(0, Quaternion.Identity, new Vector3(0f, 0.2f, 0f)),
            });

            Assert.True(EntityRenderer.StandsAtRest(chain));
            Assert.False(EntityRenderer.StandsAtRest(flat));
        }

        [Theory]
        [InlineData(ActorShadowMode.High, true, true)]
        [InlineData(ActorShadowMode.High, false, true)]
        [InlineData(ActorShadowMode.Normal, true, true)]
        [InlineData(ActorShadowMode.Normal, false, false)]
        [InlineData(ActorShadowMode.Off, true, false)]
        [InlineData(ActorShadowMode.Off, false, false)]
        public void ShadowMode_OnNormalOnlyTheLocalPlayerCastsAShadow(ActorShadowMode mode, bool isLocalPlayer, bool casts)
        {
            Assert.Equal(casts, EntityRenderer.CastsShadow(mode, isLocalPlayer));
        }

        [Fact]
        public void PieceLightMultiplier_ScalesTheActorLightsAndTheirCap()
        {
            var uniform = new ZoneSceneUniform
            {
                SunColor = new Vector4(0.4f, 0.3f, 0.2f, 1f),
                MoonColor = new Vector4(0.1f, 0.1f, 0.2f, 1f),
                AmbientColor = new Vector4(0.2f, 0.2f, 0.2f, 1f),
                WeatherParams = new Vector4(0f, 0f, 0.75f, 0f)
            };
            var scaled = EntityRenderer.ScaledActorLight(uniform, 1.4f);
            Assert.Equal(0.56f, scaled.SunColor.X, 4);
            Assert.Equal(0.28f, scaled.AmbientColor.Y, 4);
            Assert.Equal(1.05f, scaled.WeatherParams.Z, 4);
            Assert.Equal(1f, scaled.AmbientColor.W);
        }

        [Fact]
        public void RingParams_DriftStaysWithinTheGhostOffset_AndMovesOverTime()
        {
            var a = EntityRenderer.AuraRingParams(Garuda, 0, 0f);
            var b = EntityRenderer.AuraRingParams(Garuda, 0, 0.5f);

            foreach (var p in new[] { a, b })
            {
                Assert.InRange(MathF.Abs(p.X), 0f, EntityRenderer.AuraGhostOffset + 1e-6f);
                Assert.InRange(MathF.Abs(p.Y), 0f, EntityRenderer.AuraGhostOffset + 1e-6f);
            }
            Assert.NotEqual(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y));
        }

        [Fact]
        public void EdgeBlur_TakesItsWidthFromTheWidestRing_AndItsOpacityFromTheMeanAlpha()
        {
            var (opacity, sigma) = EntityRenderer.AuraBlurParams(Garuda, 1440);
            Assert.Equal(11f * EntityRenderer.AuraBlurOpacityPerAlpha, opacity, 5);
            Assert.Equal(130f * EntityRenderer.AuraBlurSigmaPerRadius, sigma, 4);
            // The blur scales with the target's height.
            Assert.Equal(sigma / 2f, EntityRenderer.AuraBlurParams(Garuda, 720).SigmaPixels, 4);
        }

        [Fact]
        public void EdgeBlur_OpacityStopsAtTheMaximum()
        {
            var strong = new BlurAura(11, 7, 400, new Vector4(0.75f), new Vector4(0.5f), 50f,
                new[] { new BlurAuraRing(new Vector3(0.5f), 255, 110f) });
            Assert.Equal(EntityRenderer.AuraBlurMaxOpacity, EntityRenderer.AuraBlurParams(strong, 1080).Opacity);
        }

        [Fact]
        public void ScreenBounds_CoverTheJointsAndTheirMargin()
        {
            var view = Matrix4x4.CreateLookAt(new Vector3(0f, 0f, 10f), Vector3.Zero, Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.0f, 1f, 0.1f, 100f);
            var bounds = EntityRenderer.AuraScreenBounds(new[] { Vector3.Zero }, Matrix4x4.Identity, view * projection);
            Assert.True(bounds.X < 0f && bounds.Z > 0f && bounds.Y < 0f && bounds.W > 0f);
            Assert.True(bounds.Z - bounds.X < 0.5f);
            // Behind the eye: the whole screen.
            var behind = EntityRenderer.AuraScreenBounds(new[] { new Vector3(0f, 0f, 20f) }, Matrix4x4.Identity, view * projection);
            Assert.Equal(new Vector4(-1f, -1f, 1f, 1f), behind);
            Assert.Equal(new Vector4(-1f, -1f, 1f, 1f), EntityRenderer.AuraScreenBounds(null, Matrix4x4.Identity, view * projection));
        }
    }
}

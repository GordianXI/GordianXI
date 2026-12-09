// tests/Gordian.App.Tests/Audio/PositionalPanTests.cs
using System;
using System.Numerics;
using Gordian.App.Audio;
using Xunit;

namespace Gordian.App.Tests.Audio
{
    /// <summary>
    /// The pan law of positional voices (#875), against the retail levels it was fitted to (retail under Wine on local LSB,
    /// 2026-12-08, a caster 3 yalms from a first-person listener, per ear relative to straight ahead).
    /// </summary>
    public sealed class PositionalPanTests
    {
        private static readonly Vector3 Right = Vector3.UnitX;
        private static readonly Vector3 Forward = Vector3.UnitZ;

        private static (float Left, float Right) Decibels(float azimuthDegrees, float elevation = 0f)
        {
            float a = azimuthDegrees * MathF.PI / 180f;
            var (l, r) = PositionalPan.Gains(new Vector3(3f * MathF.Sin(a), elevation, 3f * MathF.Cos(a)), Right, Forward);
            return (20f * MathF.Log10(l), 20f * MathF.Log10(r));
        }

        [Fact]
        public void StraightAhead_IsUnityInBothEars()
        {
            Assert.Equal((1f, 1f), PositionalPan.Gains(Forward * 3f, Right, Forward));
            Assert.Equal((1f, 1f), PositionalPan.Gains(Vector3.Zero, Right, Forward));
        }

        /// <summary>Retail at the side: the near ear 3.2 dB up, the far ear silent; mirrored on the left.</summary>
        [Fact]
        public void AtTheSide_TheNearEarRises_AndTheFarEarIsSilent()
        {
            var (left, right) = Decibels(90f);
            Assert.Equal(3.2f, right, 2);
            Assert.True(left < -90f);
            var (mirrorLeft, mirrorRight) = Decibels(-90f);
            Assert.Equal(right, mirrorLeft, 3);
            Assert.Equal(left, mirrorRight, 3);
        }

        /// <summary>Retail 15 degrees right: near ear +0.5 dB, far ear 11 dB under it (here 16.7: on the listener's plane).</summary>
        [Fact]
        public void SlightlyOffCentre_TheFarEarFallsByTheLateralAngle()
        {
            var (left, right) = Decibels(15f);
            Assert.Equal(0.5f, right, 2);
            Assert.Equal(0.5f - 15f * PositionalPan.FarEarDecibelsPerDegree, left, 1);
        }

        /// <summary>
        /// The far ear follows the 3D angle off the median plane: a caster 3 yalms out at 30 degrees, 1.94 yalms below the
        /// eye (a first-person listener over the caster's feet), comes out within 1 dB of retail's 26.7 dB below the near ear.
        /// </summary>
        [Fact]
        public void BelowTheEye_TheLateralAngleIsTheThreeDimensionalOne()
        {
            var (left, right) = Decibels(30f, -1.94f);
            Assert.InRange(right - left, 25.7f, 27.7f);
        }

        /// <summary>
        /// A sound straight below the eye (a first-person player's own action, at its feet) reads as ahead whether the view
        /// tilts up or down: the azimuth is on the horizontal plane, not the camera's pitched one.
        /// </summary>
        [Theory]
        [InlineData(0.3f)]
        [InlineData(-0.3f)]
        public void StraightBelow_IsAhead_WhicheverWayTheViewTilts(float pitch)
        {
            var forward = Vector3.Normalize(new Vector3(0f, pitch, 1f));
            var (left, right) = PositionalPan.Gains(new Vector3(0f, -1.9f, 0f), Right, forward);
            Assert.Equal(1f, left, 3);
            Assert.Equal(1f, right, 3);
        }

        /// <summary>Retail straight behind: both ears 3.7 dB down.</summary>
        [Fact]
        public void Behind_BothEarsAreQuieter()
        {
            var (left, right) = Decibels(180f);
            Assert.Equal(-3.7f, left, 2);
            Assert.Equal(-3.7f, right, 2);
        }
    }
}

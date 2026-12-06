// tests/Gordian.Core.Tests/Resources/ActorEffectSetTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// The skeleton and size an effect set carries for effects drawn away from their model (#813: a geomancer's Indi- aura is
    /// a geomancy model's bubble drawn on the player, placed on that model's own skeleton at its size class).
    /// </summary>
    public class ActorEffectSetTests
    {
        private static ActorEffectSet Set(float referenceOffsetZ) =>
            new(Array.Empty<WeatherSkyLayer>(), Array.Empty<WeatherRoutineVariant>(), new Dictionary<string, DecodedTexture>())
            {
                Skeleton = EntityModelTestData.BodySkeleton(referenceOffsetZ),
                SizeScales = new[] { 0.37f, 0.75f, 1.12f, 1.51f },
            };

        /// <summary>
        /// A reference resolves on the set's own skeleton in its bind pose: its offset turned by its joint (the root's quarter
        /// turn about Y, as the retail models carry it); the same point on a second read, and the origin for a reference the
        /// skeleton lacks.
        /// </summary>
        [Fact]
        public void OwnJointReference_ResolvesOnTheBindPose()
        {
            var set = Set(-1.8f);
            var expected = Vector3.Transform(new Vector3(0f, 0f, -1.8f), new Quaternion(0f, 0.7071068f, 0f, -0.7071068f));

            var point = set.OwnJointReference(44);
            Assert.True(Vector3.Distance(expected, point) < 1e-4f, $"{point}");
            Assert.Equal(1.8f, point.Length(), 3);
            Assert.Equal(point, set.OwnJointReference(44));
            Assert.Equal(Vector3.Zero, set.OwnJointReference(0));
            Assert.Equal(Vector3.Zero, set.OwnJointReference(45));
            Assert.Equal(Vector3.Zero, set.OwnJointReference(-1));
        }

        [Theory]
        [InlineData(0, 0.37f)]
        [InlineData(1, 0.75f)] // LandSandBoat's Indi- aura size
        [InlineData(2, 1.12f)] // under Widened Compass
        [InlineData(3, 1.51f)]
        [InlineData(7, 1.51f)]
        public void SizeScaleFor_PicksTheSizeClass(byte sizeClass, float expected)
        {
            Assert.Equal(expected, Set(-1.8f).SizeScaleFor(sizeClass), 3);
        }
    }
}

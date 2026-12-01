// tests/Gordian.Core.Tests/Graphics/EnvironmentKeyframeReuseTests.cs
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Xunit;

namespace Gordian.Core.Tests.Graphics
{
    /// <summary>#724: a keyframe blend written into a reused keyframe is the blend a new one gets.</summary>
    public class EnvironmentKeyframeReuseTests
    {
        private static EnvironmentKeyframe Frame(int hour, float shade, int slices)
        {
            var frame = new EnvironmentKeyframe
            {
                Hour = hour,
                ClearColor = new Vector4(shade, shade * 0.5f, 0.2f, 1f),
                DrawDistance = 100f + shade * 100f,
                TerrainSunColor = new Vector4(shade, shade, shade, 1f),
                ModelFogEnd = 200f * shade,
            };
            for (int i = 0; i < slices; i++) frame.Slices.Add(new SkySlice(new Vector4(shade * i, 0.1f, 0.2f, 1f), i / 8f));
            return frame;
        }

        [Fact]
        public void Lerp_IntoAReusedKeyframe_MatchesANewOne()
        {
            var into = Frame(3, 0.9f, 8); // stale slices from an earlier frame are replaced
            var a = Frame(6, 0.2f, 4);
            var b = Frame(8, 0.7f, 5);
            var expected = EnvironmentKeyframe.Lerp(a, b, 0.3f, 7);
            var actual = EnvironmentKeyframe.Lerp(a, b, 0.3f, 7, into);
            Assert.Same(into, actual);
            Assert.Equal(expected.Hour, actual.Hour);
            Assert.Equal(expected.ClearColor, actual.ClearColor);
            Assert.Equal(expected.DrawDistance, actual.DrawDistance);
            Assert.Equal(expected.TerrainSunColor, actual.TerrainSunColor);
            Assert.Equal(expected.ModelFogEnd, actual.ModelFogEnd);
            Assert.Equal(expected.Slices, actual.Slices);
        }

        [Fact]
        public void InterpolateSubEnvironment_BetweenHours_WritesIntoTheGivenKeyframe()
        {
            var data = new ZoneEnvironmentData();
            data.AddSubEnvironmentKeyframe("ev01", "fine", Frame(6, 0.2f, 4));
            data.AddSubEnvironmentKeyframe("ev01", "fine", Frame(18, 0.8f, 4));
            var into = new EnvironmentKeyframe();
            var expected = data.InterpolateSubEnvironment("ev01", 9f, "fine");
            var actual = data.InterpolateSubEnvironment("ev01", 9f, "fine", into);
            Assert.Same(into, actual);
            Assert.Equal(expected!.TerrainSunColor, actual!.TerrainSunColor);
            Assert.Equal(expected.Slices, actual.Slices);
        }
    }
}

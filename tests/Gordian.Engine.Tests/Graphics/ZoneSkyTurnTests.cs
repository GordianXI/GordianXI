// tests/Gordian.Engine.Tests/Graphics/ZoneSkyTurnTests.cs
using System;
using System.Numerics;
using Gordian.Core.World;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>#936: on a voyage the sun keeps the scenery's bearings while the vessel's course swings.</summary>
    public class ZoneSkyTurnTests
    {
        private static void AssertClose(Vector3 expected, Vector3 actual)
        {
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");
        }

        [Fact]
        public void NoTurn_KeepsTheClockSun()
        {
            var environment = new ZoneEnvironmentSettings();
            environment.SetTimeOfDay(17.5f);
            environment.SetSkyTurn(Matrix4x4.Identity);

            AssertClose(VanaTime.GetSunDirection(17.5f), environment.SunDirection);
        }

        [Fact]
        public void ATurnedScenery_TurnsTheSunAndKeepsItThroughTheDay()
        {
            var environment = new ZoneEnvironmentSettings();
            environment.SetTimeOfDay(17.5f);
            // A scenery turned a quarter about the vertical, moved off the origin: only the turn reaches the sky.
            var scenery = Matrix4x4.CreateRotationY(MathF.PI / 2f) * Matrix4x4.CreateTranslation(120f, 0f, -40f);
            environment.SetSkyTurn(scenery);

            AssertClose(Vector3.TransformNormal(VanaTime.GetSunDirection(17.5f), scenery), environment.SunDirection);
            Assert.Equal(Vector3.Zero, environment.SkyTurn.Translation);

            environment.SetTimeOfDay(18f);
            AssertClose(Vector3.TransformNormal(VanaTime.GetSunDirection(18f), scenery), environment.SunDirection);

            environment.SetSkyTurn(Matrix4x4.Identity);
            AssertClose(VanaTime.GetSunDirection(18f), environment.SunDirection);
        }

        [Fact]
        public void Indoors_TheKeyframesLightIsLeftAlone()
        {
            var environment = new ZoneEnvironmentSettings { Indoors = true, SunDirection = Vector3.UnitY };
            environment.SetSkyTurn(Matrix4x4.CreateRotationY(1f));

            Assert.Equal(Vector3.UnitY, environment.SunDirection);
        }
    }
}

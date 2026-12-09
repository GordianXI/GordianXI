// tests/Gordian.Engine.Tests/Graphics/FirstPersonCameraTests.cs
using System;
using System.Numerics;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>The first-person camera's lens and eye against retail's (#746).</summary>
    public class FirstPersonCameraTests
    {
        [Fact]
        public void FirstPerson_DrawsWithItsOwnWiderLens_ThirdPersonKeepsTheDefault()
        {
            var camera = new ViewportCamera { Mode = CameraMode.FirstPerson };
            camera.Update(Vector3.Zero, 0f, 0f, 0.5f, 16f / 9f);
            Assert.Equal(ViewportCamera.FirstPersonFieldOfViewDegrees, camera.ViewFieldOfView * ViewportCamera.RadiansToDegrees, 3);
            Assert.Equal(1f / MathF.Tan(ViewportCamera.FirstPersonFieldOfViewDegrees * ViewportCamera.DegreesToRadians / 2f), camera.ProjectionMatrix.M22, 4);

            camera.Mode = CameraMode.ThirdPersonOrbital;
            camera.Update(Vector3.Zero, 15f, 0f, 8f, 16f / 9f);
            Assert.Equal(ViewportCamera.DefaultFieldOfViewDegrees, camera.ViewFieldOfView * ViewportCamera.RadiansToDegrees, 3);
        }

        /// <summary>The eye sits half a yalm behind the character's heading, whichever way the view looks.</summary>
        [Theory]
        [InlineData(0f, 90f)]   // facing east (display -X), looking south
        [InlineData(90f, 0f)]   // facing south (display -Z), looking east
        [InlineData(270f, 270f)] // facing north (display +Z)
        public void FirstPersonEye_SitsBehindTheHeading(float headingDegrees, float yaw)
        {
            var camera = new ViewportCamera
            {
                Mode = CameraMode.FirstPerson,
                FirstPersonEyeHeight = 1.9f,
                FirstPersonHeading = headingDegrees * ViewportCamera.DegreesToRadians,
            };
            var feet = new Vector3(10f, 2f, -4f);
            camera.Update(feet, 0f, yaw, 0.5f, 1f);

            // Display forward of a wire heading is (-cos, 0, -sin).
            float h = headingDegrees * ViewportCamera.DegreesToRadians;
            var forward = new Vector3(-MathF.Cos(h), 0f, -MathF.Sin(h));
            var expected = feet + new Vector3(0f, 1.9f, 0f) - (forward * ViewportCamera.FirstPersonEyeBack);
            Assert.True(Vector3.Distance(expected, camera.Position) < 1e-4f, $"{camera.Position} vs {expected}");
        }
    }
}

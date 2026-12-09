// tests/Gordian.Engine.Tests/Graphics/CameraPoseTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>The <c>/campose</c> camera (#766): server coordinates to the picture, straight up and down, roll, the report.</summary>
    public sealed class CameraPoseTests
    {
        private const float Width = 1920f, Height = 1080f;

        /// <summary>Where a server-coordinate point lands in a <see cref="Width"/> by <see cref="Height"/> picture (pixels from the top left).</summary>
        private static Vector2 PixelOf(ViewportCamera camera, Vector3 server)
        {
            var clip = Vector4.Transform(new Vector4(ViewportCamera.ServerToDisplay(server), 1f), camera.ViewProjectionMatrix);
            Assert.True(clip.W > 0f, "the point is behind the camera");
            return new Vector2((clip.X / clip.W + 1f) * 0.5f * Width, (1f - clip.Y / clip.W) * 0.5f * Height);
        }

        private static ViewportCamera Posed(Vector3 eye, Vector3 lookAt, float roll = 0f, float fov = 60f)
        {
            var camera = new ViewportCamera();
            camera.SetPose(new CameraPose(eye, lookAt, roll, fov), Width / Height);
            return camera;
        }

        /// <summary>
        /// Facing north from (100, -20, 50) with the 60 degree lens (focal length 540 / tan 30 = 935.3 px, as the retail side
        /// measured for GordianXI): a point 1 yalm east 10 ahead is 93.5 px right of centre, 1 yalm up (y - 1) 93.5 px above.
        /// </summary>
        [Fact]
        public void ServerPoint_ProjectsToTheKnownPixel()
        {
            var camera = Posed(new Vector3(100f, -20f, 50f), new Vector3(100f, -20f, 60f));
            float offset = 0.1f * (Height / 2f) / MathF.Tan(MathF.PI / 6f);

            var centre = PixelOf(camera, new Vector3(100f, -20f, 60f));
            Assert.Equal(Width / 2f, centre.X, 2);
            Assert.Equal(Height / 2f, centre.Y, 2);

            var east = PixelOf(camera, new Vector3(101f, -20f, 60f));
            Assert.Equal(Width / 2f + offset, east.X, 2);
            Assert.Equal(Height / 2f, east.Y, 2);

            var above = PixelOf(camera, new Vector3(100f, -21f, 60f));
            Assert.Equal(Width / 2f, above.X, 2);
            Assert.Equal(Height / 2f - offset, above.Y, 2);
        }

        [Fact]
        public void FieldOfView_SetsTheFocalLength()
        {
            var camera = Posed(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 10f), fov: 30f);
            var east = PixelOf(camera, new Vector3(1f, 0f, 10f));
            Assert.Equal(Width / 2f + 0.1f * (Height / 2f) / MathF.Tan(MathF.PI / 12f), east.X, 2);
            Assert.Equal(30f * MathF.PI / 180f, camera.ViewFieldOfView, 5);
            Assert.Equal(ViewportCamera.DefaultFieldOfViewDegrees * ViewportCamera.DegreesToRadians, camera.FieldOfView, 5); // the camera's own lens is left alone
        }

        /// <summary>A look straight down or up has no up of its own: the top of the picture is north, east is to the right looking down.</summary>
        [Fact]
        public void StraightDown_PutsNorthAtTheTop()
        {
            var camera = Posed(new Vector3(10f, -30f, 10f), new Vector3(10f, 0f, 10f)); // 30 yalms above the look-at point
            AssertFinite(camera.ViewProjectionMatrix);
            var north = PixelOf(camera, new Vector3(10f, 0f, 12f));
            var east = PixelOf(camera, new Vector3(12f, 0f, 10f));
            Assert.Equal(Width / 2f, north.X, 2);
            Assert.True(north.Y < Height / 2f - 10f);
            Assert.Equal(Height / 2f, east.Y, 2);
            Assert.True(east.X > Width / 2f + 10f);
            Assert.Equal(0f, camera.ViewRoll, 5);
        }

        /// <summary>The billboard basis follows the drawn up: finite looking straight down, turned with the roll.</summary>
        [Fact]
        public void RightAndUp_FollowTheDrawnView()
        {
            var down = Posed(new Vector3(10f, -30f, 10f), new Vector3(10f, 0f, 10f));
            Assert.Equal(new Vector3(0f, 0f, 1f), down.Up); // north (display +Z) at the top
            Assert.True(Vector3.Distance(new Vector3(-1f, 0f, 0f), down.Right) < 1e-5f); // east (display -X) to the right

            var rolled = Posed(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 10f), roll: 90f);
            // The picture turns clockwise, so the camera's up points west (display +X) and its right up.
            Assert.True(Vector3.Distance(new Vector3(1f, 0f, 0f), rolled.Up) < 1e-5f);
            Assert.True(Vector3.Distance(Vector3.UnitY, rolled.Right) < 1e-5f);
            // Cards that keep world up take the level right, so the roll does not shear them.
            Assert.True(Vector3.Distance(new Vector3(-1f, 0f, 0f), rolled.LevelRight) < 1e-5f);
            Assert.True(Vector3.Distance(new Vector3(-1f, 0f, 0f), down.LevelRight) < 1e-5f);
        }

        /// <summary>A set view's lens is held to 1 degree at the narrowest.</summary>
        [Theory]
        [InlineData(0.001f, ViewportCamera.MinViewFieldOfView)]
        [InlineData(0.05f, 0.05f)]
        public void EventCamera_NarrowestLens_IsOneDegree(float requested, float drawn)
        {
            var camera = new ViewportCamera();
            camera.SetEventView(Vector3.Zero, new Vector3(0f, 0f, 10f), requested, 0f, Width / Height);
            Assert.Equal(drawn, camera.ViewFieldOfView, 6);
        }

        /// <summary>
        /// The Mog House layout's view (<see cref="ViewportCamera.SetLookAt"/> with its own up) reports the roll of that up
        /// and the camera's own lens, and its basis stays finite looking straight down.
        /// </summary>
        [Fact]
        public void SetLookAt_ReportsItsUpsRoll_AndTheCamerasLens()
        {
            var camera = new ViewportCamera();
            camera.SetLookAt(new Vector3(0f, 10f, 0f), Vector3.Zero, Vector3.UnitZ); // straight down, north up
            Assert.Equal(0f, camera.ViewRoll, 5);
            Assert.Equal(camera.FieldOfView, camera.ViewFieldOfView);
            Assert.True(float.IsFinite(camera.Right.X) && float.IsFinite(camera.Up.Z));

            // Looking north with the up turned toward west (display +X): the picture turns clockwise, a positive roll.
            var tilted = Vector3.Normalize(new Vector3(0.5f, 1f, 0f));
            camera.SetLookAt(Vector3.Zero, new Vector3(0f, 0f, 10f), tilted);
            Assert.Equal(MathF.Atan2(0.5f, 1f), camera.ViewRoll, 4);
        }

        [Fact]
        public void EventCamera_StraightDown_PutsNorthAtTheTop()
        {
            var camera = new ViewportCamera();
            camera.SetEventView(new Vector3(0f, 10f, 0f), Vector3.Zero, MathF.PI / 3f, 0f, Width / Height); // display space: looking down
            AssertFinite(camera.ViewProjectionMatrix);
            Assert.True(PixelOf(camera, new Vector3(0f, 0f, 2f)).Y < Height / 2f - 10f);
        }

        [Fact]
        public void StraightUp_PutsNorthAtTheTop()
        {
            var camera = Posed(new Vector3(0f, 0f, 0f), new Vector3(0f, -10f, 0f));
            AssertFinite(camera.ViewProjectionMatrix);
            var north = PixelOf(camera, new Vector3(0f, -10f, 2f));
            Assert.Equal(Width / 2f, north.X, 2);
            Assert.True(north.Y < Height / 2f - 10f);
        }

        /// <summary>
        /// A positive roll turns the picture clockwise, as the retail side's pose tool does (an event camera's roll turns it
        /// the other way): at 90 degrees what was to the right is at the bottom.
        /// </summary>
        [Fact]
        public void Roll_TurnsThePictureClockwise()
        {
            var camera = Posed(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 10f), roll: 90f);
            var east = PixelOf(camera, new Vector3(1f, 0f, 10f));
            Assert.Equal(Width / 2f, east.X, 2);
            Assert.True(east.Y > Height / 2f + 10f);
            Assert.Equal(MathF.PI / 2f, camera.ViewRoll, 5);

            var eventCamera = new ViewportCamera();
            eventCamera.SetEventView(Vector3.Zero, new Vector3(0f, 0f, 10f), MathF.PI / 3f, MathF.PI / 2f, Width / Height);
            Assert.True(PixelOf(eventCamera, new Vector3(1f, 0f, 10f)).Y < Height / 2f - 10f);
            Assert.Equal(-MathF.PI / 2f, eventCamera.ViewRoll, 5);
        }

        [Theory]
        [InlineData(0f)]
        [InlineData(20f)]
        [InlineData(-135f)]
        public void RollOf_ReadsBackTheRollAView_WasDrawnWith(float rollDegrees)
        {
            var forward = Vector3.Normalize(new Vector3(0.3f, -0.4f, 0.8f));
            float roll = rollDegrees * MathF.PI / 180f;
            var up = Vector3.Transform(ViewportCamera.LevelUp(forward), Quaternion.CreateFromAxisAngle(forward, -roll));
            Assert.Equal(roll, ViewportCamera.RollOf(forward, up), 4);
        }

        [Fact]
        public void OrbitCamera_ReportsNoRollAndItsOwnLens()
        {
            var camera = Posed(new Vector3(0f, 0f, 0f), new Vector3(0f, 0f, 10f), roll: 20f, fov: 40f);
            camera.Update(Vector3.Zero, 15f, 0f, 6f, Width / Height);
            Assert.Equal(0f, camera.ViewRoll);
            Assert.Equal(camera.FieldOfView, camera.ViewFieldOfView);
        }

        [Fact]
        public void Override_KeepsTheFieldOfViewForTheNextLook_AndOffResetsIt()
        {
            var poses = new CameraPoseOverride();
            Assert.False(poses.IsPosed);
            poses.SetFieldOfView(45f);
            Assert.False(poses.IsPosed);
            var pose = poses.Look(new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f), 7f);
            Assert.Equal(new CameraPose(new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f), 7f, 45f), pose);
            Assert.Same(pose, poses.Pose);

            poses.SetFieldOfView(50f);
            Assert.Equal(50f, poses.Pose!.FieldOfViewDegrees);
            Assert.Equal(new Vector3(1f, 2f, 3f), poses.Pose.Eye);

            Assert.True(poses.Clear());
            Assert.Null(poses.Pose);
            Assert.Equal(CameraPoseOverride.DefaultFieldOfViewDegrees, poses.FieldOfViewDegrees);
            Assert.False(poses.Clear());
        }

        /// <summary><c>/campose get</c> reports exactly the requested pose, from the frame drawn after it is asked for, once.</summary>
        [Fact]
        public void Report_GivesTheDrawnPose_Once()
        {
            var poses = new CameraPoseOverride();
            var lines = new List<string>();
            poses.Reported += lines.Add;
            var pose = poses.Look(new Vector3(-392f, 27.98f, -462.5f), new Vector3(-392f, 27.98f, -452.5f), 20f);
            poses.SetFieldOfView(60f);
            var camera = new ViewportCamera();
            camera.SetPose(poses.Pose!, Width / Height);

            poses.Drawn(camera, "posed");
            Assert.Empty(lines);

            poses.RequestReport();
            poses.Drawn(camera, "posed");
            poses.Drawn(camera, "posed");
            Assert.Equal(new[] { "Camera pose (posed): look -392.000 27.980 -462.500 -392.000 27.980 -452.500 20.000, fov 60.000" }, lines);
            Assert.Equal(CameraPoseOverride.Describe(pose), lines[0]["Camera pose (posed): ".Length..]);
        }

        private static void AssertFinite(Matrix4x4 m)
        {
            for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
                Assert.True(float.IsFinite(m[row, column]));
        }
    }
}

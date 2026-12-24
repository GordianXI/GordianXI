// tests/Gordian.Engine.Tests/World/Collision/CameraCollisionTests.cs
using System.Numerics;
using Gordian.Engine.Graphics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.World.Collision;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.World.Collision
{
    public class CameraCollisionTests
    {
        // A 20 x 20 wall in the internal plane X = -5 (display X = +5), heights -10..10.
        private static ZoneCollisionMesh WallAtX5(bool cameraTransparent = false)
        {
            var a = new Vector3(-5, -10, -10);
            var b = new Vector3(-5, 10, -10);
            var c = new Vector3(-5, -10, 10);
            var d = new Vector3(-5, 10, 10);
            var n = new Vector3(1, 0, 0);
            return new ZoneCollisionMesh(new[]
            {
                new CollisionTriangle(a, b, c, n, true, default, cameraTransparent),
                new CollisionTriangle(b, d, c, n, true, default, cameraTransparent),
            });
        }

        [Fact]
        public void Raycast_FindsTheWallFraction_AndSkipsCameraTransparent()
        {
            var wall = WallAtX5();
            Assert.True(wall.TryRaycast(new Vector3(0, 0, 0), new Vector3(-10, 0, 0), true, out float f));
            Assert.Equal(0.5f, f, 3);
            Assert.False(wall.TryRaycast(new Vector3(0, 0, 0), new Vector3(-4, 0, 0), true, out _));
            Assert.False(WallAtX5(cameraTransparent: true).TryRaycast(new Vector3(0, 0, 0), new Vector3(-10, 0, 0), true, out _));

            // A segment starting on the wall touches it at once, unless the start clearance lets it go (#927).
            Assert.True(wall.TryRaycast(new Vector3(-5, 0, 0), new Vector3(0, 0, 0), true, out f));
            Assert.Equal(0f, f, 3);
            Assert.False(wall.TryRaycast(new Vector3(-5, 0, 0), new Vector3(0, 0, 0), true, out _, startClearance: 0.01f));
            Assert.True(wall.TryRaycast(new Vector3(0, 0, 0), new Vector3(-10, 0, 0), true, out _, startClearance: 0.01f));
        }

        [Fact]
        public void OrbitalCamera_PullsInFrontOfWall_ThenEasesBackOut()
        {
            var camera = new ViewportCamera { EyeOffset = Vector3.Zero, Collision = WallAtX5() };
            // Yaw 0 places the orbit toward display +X (internal -X), straight at the wall 5 yalms away.
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.016f);
            float first = Vector3.Distance(camera.Position, camera.Target);
            Assert.Equal(5f - ViewportCamera.CollisionMargin, first, 3);

            // Wall gone: the camera eases back (10 yalms/s) instead of jumping to 10.
            camera.Collision = null;
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.016f);
            Assert.Equal(10f, Vector3.Distance(camera.Position, camera.Target), 3); // no mesh: unrestricted

            camera.Collision = new ZoneCollisionMesh(System.Array.Empty<CollisionTriangle>());
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.016f);
            Assert.Equal(10f, Vector3.Distance(camera.Position, camera.Target), 3);

            camera.Collision = WallAtX5();
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.016f);
            camera.Collision = new ZoneCollisionMesh(new[] { new CollisionTriangle(new Vector3(50, 0, 50), new Vector3(51, 0, 50), new Vector3(50, 0, 51), -Vector3.UnitY, false, default, false) });
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.1f);
            float eased = Vector3.Distance(camera.Position, camera.Target);
            Assert.Equal(5.5f, eased, 3); // 4.5 + 10 * 0.1
        }

        /// <summary>
        /// #927: a wall through the look-at point itself (a character placed exactly on a wall's line) is not between it
        /// and the camera, so the camera keeps its distance on either side, as retail's does.
        /// </summary>
        [Theory]
        [InlineData(0f)]   // toward display +X, across the wall
        [InlineData(180f)] // toward display -X
        [InlineData(90f)]  // along the wall
        public void WallThroughTheLookAtPoint_DoesNotPullTheCameraIn(float yaw)
        {
            var camera = new ViewportCamera { EyeOffset = Vector3.Zero, Collision = WallAtX5() };
            camera.Update(new Vector3(5f, 0f, 0f), 0f, yaw, 6f, 1f, 0.016f);
            Assert.Equal(6f, Vector3.Distance(camera.Position, camera.Target), 3);
        }

        /// <summary>
        /// #927: a wall closer to the look-at point than the margin pulls the camera in no closer than
        /// <see cref="ViewportCamera.MinCollisionDistance"/>; with the eye on the look-at point the view matrix was NaN and
        /// the whole frame drew as the fog colour.
        /// </summary>
        [Fact]
        public void WallRightBehindTheLookAtPoint_LeavesTheViewDefined()
        {
            var camera = new ViewportCamera { EyeOffset = Vector3.Zero, Collision = WallAtX5() };
            camera.Update(new Vector3(4.9f, 0f, 0f), 0f, 0f, 6f, 1f, 0.016f);
            Assert.Equal(ViewportCamera.MinCollisionDistance, Vector3.Distance(camera.Position, camera.Target), 3);
            AssertFinite(camera.ViewProjectionMatrix);
        }

        /// <summary>
        /// #927 on the retail data: West Ronfaure's gate corner at server (-150, -60, 262), where a <c>!pos</c> puts the
        /// character on a 45-degree wall's line. Every orbit angle draws a defined view, and the camera behind a character
        /// facing north (yaw 270) stays out at its distance, as retail's does there.
        /// </summary>
        [Fact]
        public void WestRonfaureGateCorner_KeepsTheCameraOutOfTheWall()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory!);
            rm.InitializeFileTable();
            var collision = rm.TryLoadZoneCollision(100);
            Assert.NotNull(collision);
            var feet = ViewportCamera.ServerToDisplay(new Vector3(-150f, -60f, 262f));
            for (int yaw = 0; yaw < 360; yaw += 15)
            {
                var camera = new ViewportCamera { Collision = collision };
                camera.Update(feet, 15f, yaw, 8f, 16f / 9f, 0f);
                AssertFinite(camera.ViewProjectionMatrix);
                Assert.True(Vector3.Distance(camera.Position, camera.Target) >= ViewportCamera.MinCollisionDistance - 1e-4f, $"yaw {yaw}");
            }
            var behind = new ViewportCamera { Collision = collision };
            behind.Update(feet, 15f, 270f, 8f, 16f / 9f, 0f);
            Assert.Equal(8f, Vector3.Distance(behind.Position, behind.Target), 2);
        }

        // A door across the internal plane X = -5 (display X = +5), 4 wide, 5 tall and 1 deep, its doorway turned to face X.
        private static readonly DoorBlocker DoorAtX5 = new("_tst", new Vector3(-5, 0, 0), System.MathF.PI / 2, new Vector3(4, 5, 1));

        /// <summary>A door box is hit at its near face along its own turned axes, and never by a segment starting inside it.</summary>
        [Fact]
        public void DoorRaycast_FindsTheNearFace_OfTheTurnedBox()
        {
            Assert.True(DoorAtX5.TryRaycast(Vector3.Zero, new Vector3(-10, 0, 0), out float f));
            Assert.Equal(0.45f, f, 3);
            Assert.True(DoorAtX5.TryRaycast(new Vector3(-10, 0, 0), Vector3.Zero, out f));
            Assert.Equal(0.45f, f, 3);
            Assert.False(DoorAtX5.TryRaycast(Vector3.Zero, new Vector3(-4, 0, 0), out _));                          // short of it
            Assert.False(DoorAtX5.TryRaycast(new Vector3(0, 0, 2.1f), new Vector3(-10, 0, 2.1f), out _));           // beside it
            Assert.True(DoorAtX5.TryRaycast(new Vector3(0, 0, 1.9f), new Vector3(-10, 0, 1.9f), out _));
            Assert.False(DoorAtX5.TryRaycast(new Vector3(0, -2.6f, 0), new Vector3(-10, -2.6f, 0), out _));         // over it
            Assert.False(DoorAtX5.TryRaycast(new Vector3(-5, 0, 0), new Vector3(-10, 0, 0), out _));                // from inside
        }

        /// <summary>#1529: a shut door stops the camera as a wall does, whichever of the two is nearer; an open one is not in the list.</summary>
        [Fact]
        public void OrbitalCamera_PullsInFrontOfAShutDoor()
        {
            var far = new ZoneCollisionMesh(new[] { new CollisionTriangle(new Vector3(50, 0, 50), new Vector3(51, 0, 50), new Vector3(50, 0, 51), -Vector3.UnitY, false, default, false) });
            var camera = new ViewportCamera { EyeOffset = Vector3.Zero, Collision = far };
            camera.ClosedDoors.Add(DoorAtX5);
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.016f);
            Assert.Equal(4.5f - ViewportCamera.CollisionMargin, Vector3.Distance(camera.Position, camera.Target), 3);

            // It opens: the camera eases back out.
            camera.ClosedDoors.Clear();
            camera.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.1f);
            Assert.Equal(5f, Vector3.Distance(camera.Position, camera.Target), 3);

            // A wall in front of the door still wins.
            var walled = new ViewportCamera { EyeOffset = Vector3.Zero, Collision = WallAtX5() };
            walled.ClosedDoors.Add(DoorAtX5 with { Center = new Vector3(-8, 0, 0) });
            walled.Update(Vector3.Zero, 0f, 0f, 10f, 1f, 0.016f);
            Assert.Equal(5f - ViewportCamera.CollisionMargin, Vector3.Distance(walled.Position, walled.Target), 3);
        }

        /// <summary>The free camera entered from first person starts in front of a shut door, as the third-person view does (#1529).</summary>
        [Fact]
        public void FreeCameraFromFirstPerson_StartsInFrontOfAShutDoor()
        {
            var far = new ZoneCollisionMesh(new[] { new CollisionTriangle(new Vector3(50, 0, 50), new Vector3(51, 0, 50), new Vector3(50, 0, 51), -Vector3.UnitY, false, default, false) });
            var camera = new ViewportCamera { Mode = CameraMode.FirstPerson, EyeOffset = Vector3.Zero, Collision = far };
            camera.ClosedDoors.Add(DoorAtX5);
            camera.Update(Vector3.Zero, 0f, 0f, 8f, 1f, 0f);
            var (position, _, _) = ViewportCamera.FreeCamEntryPose(camera, CameraMode.FirstPerson, Vector3.Zero, 8f);
            Assert.Equal(4.5f - ViewportCamera.CollisionMargin, position.X, 3);
        }

        /// <summary>
        /// #1529 on the retail data: the camera at retail's pitch, straight behind a character with its back to a shut door or a
        /// wall, stands where the retail client's did on LSB (2026-12-23). Look-at points are retail's, in internal space.
        /// </summary>
        [Theory]
        [InlineData(165, -439.5f, -168.24f, -240.2f, 180f, 3.238f)] // the Shadow Lord arena's door _4l2
        [InlineData(165, -112.0f, -7.24f, 0.0f, 0f, 3.452f)]        // the battlefield door outside, _4l1
        [InlineData(237, -99.9f, 0.86f, -18.39f, 180f, 3.337f)]     // Metalworks' guild door _6l0
        [InlineData(237, -100.2f, 0.86f, -21.5f, 180f, 3.513f)]     // the wall beside it
        public void ShutDoorsAndWalls_StopTheCameraWhereRetailsStands(int zone, float x, float y, float z, float yaw, float distance)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory!);
            rm.InitializeFileTable();
            var camera = new ViewportCamera { EyeOffset = Vector3.Zero, Collision = rm.TryLoadZoneCollision(zone) };
            Assert.NotNull(camera.Collision);
            camera.ClosedDoors.AddRange(camera.Collision.Doors);
            camera.Update(new Vector3(-x, -y, z), 20.56f, yaw, 8f, 16f / 9f, 0f);
            Assert.InRange(Vector3.Distance(camera.Position, camera.Target), distance - 0.02f, distance + 0.02f);
        }

        private static void AssertFinite(Matrix4x4 m)
        {
            foreach (float v in new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 })
                Assert.True(float.IsFinite(v));
        }

        [Fact]
        public void MirroredPlacement_ReversesTriangleWinding()
        {
            Assert.True(ZoneDefDecoder.IsMirrored(Matrix4x4.CreateScale(-1, 1, 1)));
            Assert.False(ZoneDefDecoder.IsMirrored(Matrix4x4.CreateScale(-1, -1, 1)));
            Assert.False(ZoneDefDecoder.IsMirrored(Matrix4x4.CreateRotationY(1.0f)));
        }
    }
}

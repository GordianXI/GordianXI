// tests/Gordian.Engine.Tests/Input/TargetCyclingTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Engine.Graphics;
using Gordian.Engine.Input;
using Gordian.Core.World;
using Xunit;
using Candidate = Gordian.Engine.Input.TargetCycling.Candidate;

namespace Gordian.Engine.Tests.Input
{
    public sealed class TargetCyclingTests
    {
        private const uint Self = 1;

        // A (near, left), B (far, centre-left), C (mid, right), the player just below the centre.
        private static readonly List<Candidate> Scene =
        [
            new Candidate(0xA, -0.6f, 4, false),
            new Candidate(0xB, -0.05f, 900, false),
            new Candidate(0xC, 0.5f, 100, false),
            new Candidate(Self, 0.0f, 0, true),
        ];

        private static uint Pick(uint current, TargetCycleMode mode) => TargetCycling.Pick(Scene, Self, current, mode);

        [Theory]
        [InlineData(TargetCycleMode.TabRight)]
        [InlineData(TargetCycleMode.TabLeft)]
        [InlineData(TargetCycleMode.Closest)]
        public void Pick_TabOrConfirm_NothingTargeted_TakesClosestButNotSelf(TargetCycleMode mode)
        {
            Assert.Equal(0xAu, Pick(0, mode));
        }

        [Fact]
        public void Pick_Tab_StepsRightSkippingSelf_AndWrapsToLeftMost()
        {
            Assert.Equal(0xBu, Pick(0xA, TargetCycleMode.TabRight));
            Assert.Equal(0xCu, Pick(0xB, TargetCycleMode.TabRight));
            Assert.Equal(0xAu, Pick(0xC, TargetCycleMode.TabRight));
        }

        [Fact]
        public void Pick_ShiftTab_StepsLeft_AndWrapsToRightMost()
        {
            Assert.Equal(0xBu, Pick(0xC, TargetCycleMode.TabLeft));
            Assert.Equal(0xCu, Pick(0xA, TargetCycleMode.TabLeft));
        }

        [Fact]
        public void Pick_Tab_OnSelf_TakesClosest()
        {
            Assert.Equal(0xAu, Pick(Self, TargetCycleMode.TabRight));
        }

        [Fact]
        public void Pick_Tab_NothingButSelf_PicksNothing()
        {
            Assert.Equal(0u, TargetCycling.Pick([new Candidate(Self, 0.0f, 0, true)], Self, 0, TargetCycleMode.TabRight));
        }

        [Theory]
        [InlineData(TargetCycleMode.CursorRight)]
        [InlineData(TargetCycleMode.CursorLeft)]
        public void Pick_DPad_NothingTargeted_TargetsSelf(TargetCycleMode mode)
        {
            Assert.Equal(Self, Pick(0, mode));
            Assert.Equal(Self, Pick(0x77, mode)); // an off-screen target counts as nothing targeted
        }

        [Fact]
        public void Pick_DPadRight_StepsRightFromSelf_AndReturnsToSelfPastTheEdge()
        {
            Assert.Equal(0xCu, Pick(Self, TargetCycleMode.CursorRight));
            Assert.Equal(Self, Pick(0xC, TargetCycleMode.CursorRight));
            Assert.Equal(Self, Pick(0xB, TargetCycleMode.CursorRight));
        }

        [Fact]
        public void Pick_DPadLeft_StepsLeftFromSelf_AndReturnsToSelfPastTheEdge()
        {
            Assert.Equal(0xBu, Pick(Self, TargetCycleMode.CursorLeft));
            Assert.Equal(0xAu, Pick(0xB, TargetCycleMode.CursorLeft));
            Assert.Equal(Self, Pick(0xA, TargetCycleMode.CursorLeft));
        }

        [Fact]
        public void Pick_DPad_SelfOffScreen_SitsAtScreenCentre()
        {
            var noSelf = Scene.FindAll(c => !c.IsSelf);
            Assert.Equal(0xCu, TargetCycling.Pick(noSelf, Self, Self, TargetCycleMode.CursorRight));
            Assert.Equal(0xBu, TargetCycling.Pick(noSelf, Self, Self, TargetCycleMode.CursorLeft));
        }

        [Fact]
        public void Pick_SameScreenPosition_OrdersNearestFirst()
        {
            var stacked = new List<Candidate> { new(0x2, 0.3f, 400, false), new(0x3, 0.3f, 100, false), new(0x4, -0.3f, 50, false) };
            Assert.Equal(0x3u, TargetCycling.Pick(stacked, Self, 0x4, TargetCycleMode.TabRight));
            Assert.Equal(0x2u, TargetCycling.Pick(stacked, Self, 0x3, TargetCycleMode.TabRight));
        }

        private static ViewportCamera CameraAt(Vector3 player)
        {
            var camera = new ViewportCamera { AspectRatio = 16.0f / 9.0f };
            camera.Update(player, 10.0f, 30.0f, 6.0f, camera.AspectRatio);
            return camera;
        }

        /// <summary>
        /// The world position <paramref name="ahead"/> yalms in front of the player and <paramref name="right"/> to the
        /// right of the screen, as the camera sees it.
        /// </summary>
        internal static Vector3 InView(ViewportCamera camera, Vector3 player, float ahead, float right)
        {
            var (_, forward, screenRight) = TargetCycling.ViewBasis(camera, player);
            Vector2 view = TargetCycling.ToViewPlane(player) + (forward * ahead) + (screenRight * right);
            return new Vector3(-view.X, player.Y, view.Y);
        }

        private static WorldEntity Mob(uint id, Vector3 position) =>
            new(id, (ushort)id, EntityType.Monster) { Name = $"Mob{id}", Position = position, IsSpawned = true };

        /// <summary>
        /// #747: Sea Serpent Grotto's door <c>_4w0</c> (0x010B01ED) has no name in the zone's entity list, and retail targets
        /// it with Tab and opens it on Enter. A nameless door with LandSandBoat's untargetable flag (TargetOff) stays out.
        /// </summary>
        [Fact]
        public void Gather_TakesANamelessDoor_UnlessTheServerMakesItUntargetable()
        {
            var player = new Vector3(0, 0, 0);
            var camera = CameraAt(player);
            var door = new WorldEntity(0x010B01ED, 493, EntityType.Door)
            {
                Position = InView(camera, player, 2, 0),
                IsSpawned = true,
                IsListedUnnamed = true,
            };
            Assert.True(TargetCycling.IsTargetable(door));
            Assert.Equal(0x010B01EDu, TargetCycling.Pick(TargetCycling.Gather([door], Self, 0, player, camera), Self, 0, TargetCycleMode.TabRight));

            door.IsTargetOff = true;
            Assert.False(TargetCycling.IsTargetable(door));
            Assert.Empty(TargetCycling.Gather([door], Self, 0, player, camera));
        }

        /// <summary>
        /// The world position <paramref name="along"/> yalms out along the view's right edge on the ground plane, then
        /// <paramref name="past"/> yalms square to that edge, outwards.
        /// </summary>
        private static Vector3 PastRightEdge(ViewportCamera camera, Vector3 player, float along, float past)
        {
            var (eye, forward, right) = TargetCycling.ViewBasis(camera, player);
            float halfWidth = 1.0f / camera.ProjectionMatrix.M11;
            var edge = Vector2.Normalize(forward + (right * halfWidth));
            var outward = Vector2.Normalize((right) - (forward * halfWidth));
            Vector2 view = eye + (edge * along) + (outward * past);
            return new Vector3(-view.X, player.Y, view.Y);
        }

        /// <summary>
        /// #955: retail talks to an NPC up to a yalm past the view's left or right edge (0.94 talked, 1.09 refused at 5.8
        /// yalms) whatever the camera's pitch, and not to one behind the camera.
        /// </summary>
        [Fact]
        public void InView_TakesTheHorizontalFieldAndAYalmPastItsEdges()
        {
            var player = new Vector3(100, 0, 50);
            var camera = CameraAt(player);
            float margin = TargetCycling.TalkViewMarginYalms;
            Assert.True(TargetCycling.InView(camera, player, InView(camera, player, 3, 0), margin));
            Assert.True(TargetCycling.InView(camera, player, PastRightEdge(camera, player, 8, 0.9f), margin));
            Assert.False(TargetCycling.InView(camera, player, PastRightEdge(camera, player, 8, 1.1f), margin));
            // Far above or below the picture: only the ground plane counts.
            Assert.True(TargetCycling.InView(camera, player, InView(camera, player, 3, 0) + new Vector3(0, -40, 0), margin));
            // Behind the camera (it sits 6 yalms back at pitch 10).
            Assert.False(TargetCycling.InView(camera, player, InView(camera, player, -9, 0), margin));
        }

        [Fact]
        public void Gather_KeepsOnScreenTargetables_WithScreenSide()
        {
            var player = new Vector3(100, 0, 50);
            var camera = CameraAt(player);
            var self = new PlayerEntity(Self, 1) { Name = "Me", Position = player, IsSpawned = true };
            var entities = new List<WorldEntity>
            {
                self,
                Mob(0x10, InView(camera, player, 40, 12)),   // ahead, right, far
                Mob(0x11, InView(camera, player, 10, -3)),   // ahead, left
                Mob(0x12, InView(camera, player, -20, 0)),   // behind the camera
                Mob(0x13, InView(camera, player, 5, 40)),    // off the right edge
                Mob(0x14, InView(camera, player, 10, 0)),    // hidden
                new WorldEntity(0x15, 0x15, EntityType.Elevator) { Name = "Lift", Position = InView(camera, player, 5, 0), IsSpawned = true },
                Mob(0x16, InView(camera, player, 60, 0)),    // out of range
            };
            entities[5].IsHidden = true;

            var candidates = TargetCycling.Gather(entities, Self, 0, player, camera);

            Assert.Equal([Self, 0x10u, 0x11u], candidates.ConvertAll(c => c.ServerId));
            Assert.True(candidates[1].ScreenX > 0);
            Assert.True(candidates[2].ScreenX < 0);
            Assert.True(candidates[0].IsSelf);
        }

        [Theory]
        [InlineData(0.0f)]
        [InlineData(30.0f)]
        [InlineData(135.0f)]
        [InlineData(250.0f)]
        public void Gather_ScreenSideMatchesTheRenderedCamera(float yaw)
        {
            // The renderer's camera orbits the mirrored (display-space) player; project through its real matrices.
            var player = new Vector3(100, -5, 50);
            var display = new ViewportCamera { AspectRatio = 16.0f / 9.0f };
            display.Update(new Vector3(-player.X, -player.Y, player.Z), 10.0f, yaw, 6.0f, display.AspectRatio);
            var logical = new ViewportCamera { AspectRatio = 16.0f / 9.0f };
            logical.Update(player, 10.0f, yaw, 6.0f, logical.AspectRatio);

            var mobs = new List<WorldEntity> { Mob(0x20, InView(logical, player, 15, 4)), Mob(0x21, InView(logical, player, 25, -6)) };
            var candidates = TargetCycling.Gather(mobs, Self, 0, player, logical);
            Assert.Equal(2, candidates.Count);

            foreach (var candidate in candidates)
            {
                var world = mobs.Find(m => m.ServerId == candidate.ServerId)!.Position;
                var clip = Vector4.Transform(new Vector4(-world.X, -world.Y, world.Z, 1.0f), display.ViewProjectionMatrix);
                Assert.Equal(MathF.Sign(clip.X / clip.W), MathF.Sign(candidate.ScreenX));
            }
        }

        [Fact]
        public void Gather_KeepsAnOffScreenCurrentTarget_PastTheEdgeItLeftBy()
        {
            var player = new Vector3(0, 0, 0);
            var camera = CameraAt(player);
            var entities = new List<WorldEntity>
            {
                Mob(0x30, InView(camera, player, 10, 0)),
                Mob(0x31, InView(camera, player, -5, -8)),   // behind, to the left: the current target
                Mob(0x32, InView(camera, player, -5, 8)),    // behind, to the right: not targeted
            };

            var candidates = TargetCycling.Gather(entities, Self, 0x31, player, camera);

            Assert.Equal([0x30u, 0x31u], candidates.ConvertAll(c => c.ServerId));
            Assert.True(candidates[1].ScreenX < -1.0f);
            // Carrying on to the right from it reaches the on-screen target; left wraps round to the same one.
            Assert.Equal(0x30u, TargetCycling.Pick(candidates, Self, 0x31, TargetCycleMode.TabRight));
            Assert.Equal(Self, TargetCycling.Pick(candidates, Self, 0x31, TargetCycleMode.CursorLeft));
        }
    }
}

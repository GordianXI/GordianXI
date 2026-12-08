using System.Numerics;
using Gordian.Engine.Input;
using Gordian.Core.World;
using Gordian.Core.World.Collision;

namespace Gordian.Engine.Tests.World.Collision
{
    public class WallAndBumpCollisionTests
    {
        private static readonly Vector3 Up = new(0.0f, -1.0f, 0.0f);

        private static IEnumerable<CollisionTriangle> Floor(float x0, float z0, float x1, float z1, float y)
        {
            yield return new CollisionTriangle(new(x0, y, z0), new(x1, y, z0), new(x1, y, z1), Up, false, CollisionTerrain.Stone, false);
            yield return new CollisionTriangle(new(x0, y, z0), new(x1, y, z1), new(x0, y, z1), Up, false, CollisionTerrain.Stone, false);
        }

        /// <summary>
        /// A vertical wall in the plane x = <paramref name="x"/>, from the floor up <paramref name="height"/> yalms,
        /// facing -X (its solid side is +X).
        /// </summary>
        private static IEnumerable<CollisionTriangle> WallFacingMinusX(float x, float height)
        {
            var normal = new Vector3(-1, 0, 0);
            yield return new CollisionTriangle(new(x, 0, -20), new(x, -height, -20), new(x, -height, 20), normal, true, CollisionTerrain.Stone, false);
            yield return new CollisionTriangle(new(x, 0, -20), new(x, -height, 20), new(x, 0, 20), normal, true, CollisionTerrain.Stone, false);
        }

        private static ZoneCollisionMesh Room(float wallHeight)
        {
            var triangles = Floor(-20, -20, 20, 20, 0.0f).ToList();
            triangles.AddRange(WallFacingMinusX(5.0f, wallHeight));
            return new ZoneCollisionMesh(triangles);
        }

        [Fact]
        public void ResolveWalls_StopsAtAWallAndSlidesAlongIt()
        {
            var mesh = Room(4.0f);

            var stopped = mesh.ResolveWalls(new Vector3(4.0f, 0, 0), new Vector3(6.0f, 0, 0), 0.4f, 0.75f, 1.6f);
            Assert.InRange(stopped.X, 4.55f, 4.61f);

            var slid = mesh.ResolveWalls(new Vector3(4.5f, 0, 0), new Vector3(5.5f, 0, 1.0f), 0.4f, 0.75f, 1.6f);
            Assert.InRange(slid.X, 4.55f, 4.61f);
            Assert.Equal(1.0f, slid.Z, 3);
        }

        [Fact]
        public void ResolveWalls_LeavesCurbsToStepUpAndPassesBackFaces()
        {
            var curb = Room(0.5f);
            Assert.Equal(6.0f, curb.ResolveWalls(new Vector3(4.0f, 0, 0), new Vector3(6.0f, 0, 0), 0.4f, 0.75f, 1.6f).X, 3);

            var wall = Room(4.0f);
            Assert.True(wall.ResolveWalls(new Vector3(7.0f, 0, 0), new Vector3(3.0f, 0, 0), 0.4f, 0.75f, 1.6f).X <= 3.0f);
        }

        [Fact]
        public void Locomotion_WallsStopThePlayerUnlessToggledOff()
        {
            var world = new WorldState { Collision = Room(4.0f) };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var localEnt = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(3.0f, 0, 0), IsSpawned = true };
            world.UpsertEntity(localEnt);
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, InputProfile.CreateCompact(), world, player);

            input.SetKeyDown(GordianKey.W); // camera yaw 0: runs toward +X
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            float stop = 5.0f - PlayerLocomotionController.BodyRadius;
            Assert.InRange(localEnt.Position.X, stop - 0.02f, stop + 0.01f);

            controller.Collision.Requested &= ~CollisionLayers.Walls;
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.True(localEnt.Position.X > 5.5f);
        }

        private static (WorldState World, WorldEntity Self) Crowd(params Vector3[] others)
        {
            var world = new WorldState();
            var self = new PlayerEntity(1, 1) { Position = Vector3.Zero, IsSpawned = true };
            world.UpsertEntity(self);
            uint id = 100;
            foreach (var position in others)
            {
                world.UpsertEntity(new WorldEntity(id, (ushort)id, EntityType.Npc) { Position = position, IsSpawned = true, Hpp = 100 });
                id++;
            }
            return (world, self);
        }

        private static (WorldState World, WorldEntity Self, WorldEntity Other) Pair(WorldEntity other, float x = 1.0f)
        {
            var world = new WorldState();
            var self = new PlayerEntity(1, 1) { Position = Vector3.Zero, IsSpawned = true };
            world.UpsertEntity(self);
            other.Position = new Vector3(x, 0, 0);
            other.IsSpawned = true;
            other.Hpp = 100;
            world.UpsertEntity(other);
            return (world, self, other);
        }

        private static int BlockedTicks(EntityBumpCollision bump, WorldState world, WorldEntity self)
        {
            int ticks = 0;
            while (!bump.TryMove(world, self, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), Tick)) ticks++;
            return ticks;
        }

        private const float Tick = 1.0f / 60.0f;

        [Fact]
        public void Bump_NpcHoldsThePlayerEveryTime()
        {
            var (world, self, _) = Pair(new WorldEntity(100, 100, EntityType.Npc));
            var bump = new EntityBumpCollision();
            Assert.InRange(BlockedTicks(bump, world, self) * Tick, EntityBumpCollision.HoldSeconds - 0.05f, EntityBumpCollision.HoldSeconds + 0.02f);
            Assert.Equal(0, bump.PassedThroughCount);

            // Round 2 test (2026-10-22): NPCs and monsters always block, however recently passed through.
            Assert.True(BlockedTicks(bump, world, self) * Tick >= EntityBumpCollision.HoldSeconds - 0.05f);
        }

        [Fact]
        public void Bump_PlayerStaysPassableUntilOutOfRender()
        {
            var (world, self, other) = Pair(new PlayerEntity(100, 100));
            var bump = new EntityBumpCollision();
            Assert.InRange(BlockedTicks(bump, world, self) * Tick, EntityBumpCollision.HoldSeconds - 0.05f, EntityBumpCollision.HoldSeconds + 0.02f);
            Assert.Equal(1, bump.PassedThroughCount);
            var from = new Vector3(0.2f, 0, 0);
            var to = new Vector3(0.45f, 0, 0);
            Assert.True(bump.TryMove(world, self, from, to, 30.0f));

            // Despawned and respawned by the server while still near: the same player, still passable.
            world.RemoveEntity(100);
            world.UpsertEntity(new PlayerEntity(100, 100) { Position = other.Position, IsSpawned = true, Hpp = 100 });
            Assert.True(bump.TryMove(world, self, from, to, Tick));

            // Once the local player is beyond render distance of it, it blocks again.
            self.Position = new Vector3(EntityBumpCollision.RenderDistance + 5.0f, 0, 0);
            bump.TryMove(world, self, self.Position, self.Position, Tick);
            Assert.Equal(0, bump.PassedThroughCount);
            self.Position = Vector3.Zero;
            Assert.False(bump.TryMove(world, self, from, to, Tick));
        }

        [Fact]
        public void Bump_PassThroughEndsWithTheZone()
        {
            var (world, self, _) = Pair(new PlayerEntity(100, 100));
            world.CurrentZoneId = 246;
            var bump = new EntityBumpCollision();
            BlockedTicks(bump, world, self);
            Assert.Equal(1, bump.PassedThroughCount);

            world.CurrentZoneId = 243; // PCs keep their ids across zones
            Assert.False(bump.TryMove(world, self, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), Tick));
            Assert.Equal(0, bump.PassedThroughCount);
        }

        /// <summary>
        /// Pushes into the character for <paramref name="pushSeconds"/>, then stands for <paramref name="restSeconds"/>, as
        /// the locomotion tick drives the bump: time passes every tick, a push only while the key is held. True once the
        /// player passes through.
        /// </summary>
        private static bool Tap(EntityBumpCollision bump, WorldState world, WorldEntity self, float pushSeconds, float restSeconds)
        {
            for (float t = 0; t < pushSeconds; t += Tick)
            {
                bump.Advance(Tick);
                if (bump.TryMove(world, self, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), Tick)) return true;
            }
            for (float t = 0; t < restSeconds; t += Tick) bump.Advance(Tick);
            return false;
        }

        [Fact]
        public void Bump_TapsWithRestsNeverPass()
        {
            // #714: 0.2 s pushes with 0.4 s rests between them. Each rest is longer than the press gap, so every push starts
            // a fresh hold and none reaches HoldSeconds.
            var (world, self, _) = Pair(new WorldEntity(100, 100, EntityType.Npc));
            var bump = new EntityBumpCollision();
            for (int tap = 0; tap < 20; tap++) Assert.False(Tap(bump, world, self, 0.2f, 0.4f), $"passed through on tap {tap + 1}");
        }

        [Fact]
        public void Bump_RestsShorterThanTheGapKeepTheHold()
        {
            // A push that pauses for no longer than the press gap carries on: 0.2 s pushes with 0.1 s rests pass on the third.
            var (world, self, _) = Pair(new WorldEntity(100, 100, EntityType.Npc));
            var bump = new EntityBumpCollision();
            Assert.False(Tap(bump, world, self, 0.2f, 0.1f));
            Assert.False(Tap(bump, world, self, 0.2f, 0.1f));
            Assert.True(Tap(bump, world, self, 0.2f, 0.1f));
        }

        [Fact]
        public void Bump_TapsOfTheForwardKeyNeverPass_ButAHeldPushDoes_ThroughTheLocomotionController()
        {
            // #714 in game: walk into an NPC, then tap forward. The controller lets the pause pass while the player stands.
            var world = new WorldState();
            var player = new LocalPlayerState { ServerId = 0x12345678 };
            var me = new PlayerEntity(player.ServerId, 1) { Name = "T", Position = Vector3.Zero, IsSpawned = true, Hpp = 100 };
            world.UpsertEntity(me);
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, InputProfile.CreateCompact(), world, player);
            var step = TimeSpan.FromSeconds(Tick);
            void Hold(float seconds)
            {
                input.SetKeyDown(GordianKey.W);
                for (float t = 0; t < seconds; t += Tick) controller.Update(step);
                input.SetKeyUp(GordianKey.W);
            }
            void Rest(float seconds)
            {
                for (float t = 0; t < seconds; t += Tick) controller.Update(step);
            }

            // The way forward walks, then an NPC 2 yalms along it.
            Hold(0.1f);
            Assert.NotEqual(Vector3.Zero, me.Position);
            var ahead = Vector3.Normalize(me.Position with { Y = 0 });
            var npc = new WorldEntity(100, 100, EntityType.Npc) { Position = me.Position + ahead * 2.0f, IsSpawned = true, Hpp = 100 };
            world.UpsertEntity(npc);
            float contact = EntityBumpCollision.RadiusOf(me, null) + EntityBumpCollision.RadiusOf(npc, null);
            float Gap() => Vector2.Distance(new Vector2(me.Position.X, me.Position.Z), new Vector2(npc.Position.X, npc.Position.Z));

            // Walk up and push for a quarter second (shorter than the hold), rest, then tap.
            float speed = me.Position.Length() / 0.1f;
            Hold(((2.0f - contact) / speed) + 0.25f);
            Assert.InRange(Gap(), contact - 0.01f, contact + 0.3f);
            Rest(2.0f);
            for (int tap = 0; tap < 10; tap++)
            {
                Hold(0.2f);
                Rest(0.4f);
                Assert.True(Gap() >= contact - 0.01f, $"inside the NPC after tap {tap + 1}: {Gap():F3} < {contact:F3}");
            }

            // Holding on without a break still passes once the hold is over.
            Hold(EntityBumpCollision.HoldSeconds + 0.1f);
            Assert.True(Gap() < contact - 0.01f, $"still outside the NPC after a full hold: {Gap():F3}");
        }

        [Fact]
        public void Bump_HoldIsTwoPositionUpdates_ForEverySize()
        {
            Assert.Equal(0.5f, EntityBumpCollision.HoldSeconds, 3);
            Assert.Equal(2 * EntityBumpCollision.PositionUpdateSeconds, EntityBumpCollision.HoldSeconds, 3);

            // A large monster stops the player further out but holds it no longer (round 2 test).
            var (world, self, _) = Pair(new WorldEntity(100, 100, EntityType.Monster) { GraphSize = 2, Appearance = { ModelId = 300 } }, x: 2.0f);
            Assert.False(new EntityBumpCollision().TryMove(world, self, new Vector3(0.1f, 0, 0), new Vector3(0.35f, 0, 0), Tick));
            Assert.InRange(BlockedTicks(new EntityBumpCollision(), world, self) * Tick, EntityBumpCollision.HoldSeconds - 0.05f, EntityBumpCollision.HoldSeconds + 0.02f);
        }

        [Fact]
        public void Bump_IgnoresOverlappedHiddenNonBlockingUntargetableAndOtherFloors()
        {
            var (world, self) = Crowd(new Vector3(0.3f, 0, 0));
            Assert.True(new EntityBumpCollision().TryMove(world, self, Vector3.Zero, new Vector3(0.1f, 0, 0), 0.016f));

            var marks = new Action<WorldEntity>[]
            {
                e => e.IsHidden = true,
                e => e.IsSleeping = true,
                e => e.IsAutoTargetOnly = true,
                e => e.IsEventHidden = true, // opcodes 0x22 / 0x4E, or 0x38's NO_NPCS (#715)
                e => { e.IsHidden = true; e.IsInEvent = true; e.IsEventHidden = true; }, // an actor the event hides until it shows it (#715)
                e => e.IsInvisible = true,
                e => e.IsNonBlocking = true,
                e => e.IsTargetOff = true, // scenery props such as zone 260's campfires and fences (#425)
                e => e.Position = new Vector3(1, -5, 0),
            };
            foreach (var mark in marks)
            {
                var (w, s) = Crowd(new Vector3(1.0f, 0, 0));
                w.TryGetByServerId(100, out var npc);
                mark(npc!);
                Assert.True(new EntityBumpCollision().TryMove(w, s, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), 0.016f));
            }
        }

        [Theory]
        [InlineData(true, false)] // a cutscene-only NPC the server hides (HideFlag)
        [InlineData(false, true)] // an NPC the server makes invisible (InvisFlag)
        public void Bump_CharacterTheEventShowsBlocks(bool hidden, bool invisible)
        {
            // #715: the renderer draws a character that takes part in the running event whatever the server's flags say,
            // so it stops the player.
            var (world, self, _) = Pair(new WorldEntity(100, 100, EntityType.Npc) { IsHidden = hidden, IsInvisible = invisible, IsInEvent = true });
            Assert.False(new EntityBumpCollision().TryMove(world, self, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), Tick));
        }

        [Fact]
        public void Bump_InvisibleCharacterBlocksOnlyWhileItsBodyIsDrawn()
        {
            // #777: a character turning invisible in view keeps its body until the action lands, and is drawn, so it blocks.
            var npc = new WorldEntity(100, 100, EntityType.Npc);
            var (world, self, _) = Pair(npc);
            npc.ApplyInvisible(true, wasInView: true);
            Assert.False(new EntityBumpCollision().TryMove(world, self, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), Tick));

            npc.FadeOutInvisibleBody(WorldEntity.ClockSeconds - WorldEntity.InvisibleFadeOutSeconds - 0.01);
            Assert.True(new EntityBumpCollision().TryMove(world, self, new Vector3(0.2f, 0, 0), new Vector3(0.45f, 0, 0), Tick));
        }

        [Fact]
        public void Locomotion_LiftedPlayerHoldsHeightThenWalksOntoALedge()
        {
            // A 2-yalm ledge at x >= 5 (internal -Y up): too high to step onto from the floor.
            var triangles = Floor(-20, -20, 5, 20, 0.0f).ToList();
            triangles.AddRange(Floor(5, -20, 20, 20, -2.0f));
            triangles.AddRange(WallFacingMinusX(5.0f, 2.0f));
            var world = new WorldState { Collision = new ZoneCollisionMesh(triangles) };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var localEnt = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(4.0f, 0, 0), IsSpawned = true };
            world.UpsertEntity(localEnt);
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, InputProfile.CreateCompact(), world, player);

            // From the floor the ledge blocks.
            input.SetKeyDown(GordianKey.W);
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.True(localEnt.Position.X < 5.0f);
            input.SetKeyUp(GordianKey.W);

            // Lifted 3 yalms (a /moveto with a height): it floats while standing still...
            localEnt.Position = localEnt.Position with { Y = -3.0f };
            for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.Equal(-3.0f, localEnt.Position.Y, 3);

            // ...and walking forward lands it on the ledge.
            input.SetKeyDown(GordianKey.W);
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.True(localEnt.Position.X > 5.5f);
            Assert.Equal(-2.0f, localEnt.Position.Y, 3);
        }

        [Theory]
        [InlineData("!pos 124.1 -5.6 -588.2")]
        [InlineData("!pos 1 2 3 230")]
        [InlineData("!pos 25.6, -15, 35")]
        [InlineData("!pos")]
        [InlineData("!zone 230")]
        public void ServerPosCommand_IsSentAsTyped(string typed)
        {
            // #496: !pos takes the server's order (x, height, y), the order every readout prints; nothing is swapped.
            Assert.Equal(typed, Gordian.Core.Network.ChatCommandRouter.Parse(typed, Gordian.Core.Network.Packets.ChatSendKind.Say, null).Message);
        }

        [Fact]
        public void Locomotion_SteppingOffAHeightFallsUnderGravityWhileMovingForward()
        {
            var world = new WorldState { Collision = new ZoneCollisionMesh(Floor(-50, -50, 50, 50, 0.0f).ToList()) };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var localEnt = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(0, -10.0f, 0), IsSpawned = true };
            world.UpsertEntity(localEnt);
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, InputProfile.CreateCompact(), world, player);

            input.SetKeyDown(GordianKey.W);
            float previous = localEnt.Position.Y;
            int ticks = 0;
            do
            {
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
                Assert.True(localEnt.Position.Y >= previous); // only ever descends (internal +Y is down)
                previous = localEnt.Position.Y;
                ticks++;
            } while (controller.IsFalling || ticks < 2);

            // A 10-yalm drop at 5 yalms/s: accelerate to the top fall speed, then fall steadily; carried forward throughout.
            const float G = PlayerLocomotionController.Gravity, VMax = PlayerLocomotionController.MaxFallSpeed;
            float accelerating = VMax / G, acceleratedDrop = 0.5f * G * accelerating * accelerating;
            float fallSeconds = acceleratedDrop >= 10.0f
                ? MathF.Sqrt(2.0f * 10.0f / G)
                : accelerating + ((10.0f - acceleratedDrop) / VMax);
            Assert.Equal(0.0f, localEnt.Position.Y, 3);
            Assert.InRange(ticks / 60.0f, fallSeconds - 0.04f, fallSeconds + 0.04f);
            Assert.InRange(localEnt.Position.X, (5.0f * fallSeconds) - 0.3f, (5.0f * fallSeconds) + 0.3f);
        }

        [Fact]
        public void Locomotion_FallContinuesAfterReleasingForward_LikeRetail()
        {
            // Windower capture: a single tap off a 20-yalm height kept falling with no further horizontal movement,
            // landing about 0.8 s later.
            var world = new WorldState { Collision = new ZoneCollisionMesh(Floor(-50, -50, 50, 50, 0.0f).ToList()) };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var localEnt = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(0, -20.0f, 0), IsSpawned = true };
            world.UpsertEntity(localEnt);
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, InputProfile.CreateCompact(), world, player);

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            input.SetKeyUp(GordianKey.W);
            float x = localEnt.Position.X;

            int ticks = 0;
            while (controller.IsFalling && ticks < 600) { controller.Update(TimeSpan.FromSeconds(1.0 / 60.0)); ticks++; }

            Assert.Equal(0.0f, localEnt.Position.Y, 3);
            Assert.Equal(x, localEnt.Position.X, 3);
            Assert.InRange(ticks / 60.0f, 0.75f, 0.95f);
        }
    }
}

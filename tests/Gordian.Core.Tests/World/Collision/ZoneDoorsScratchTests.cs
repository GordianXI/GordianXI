// tests/Gordian.Core.Tests/World/Collision/ZoneDoorsScratchTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using Xunit;

namespace Gordian.Core.Tests.World.Collision
{
    /// <summary>#724: the door lookups the frame and the tick make fill caller-owned collections.</summary>
    public class ZoneDoorsScratchTests
    {
        private static WorldState World()
        {
            var world = new WorldState();
            world.UpsertEntity(new WorldEntity(0x01000001, 1, EntityType.Door) { TransportId = "_1a0", AnimationState = ZoneDoors.StatusOpen });
            world.UpsertEntity(new WorldEntity(0x01000002, 2, EntityType.Door) { TransportId = "_1a1" });
            world.UpsertEntity(new WorldEntity(0x01000003, 3, EntityType.Npc) { TransportId = "_1a2" });
            world.UpsertEntity(new WorldEntity(0x01000004, 4, EntityType.Door) { TransportId = "_1a3", IsSpawned = false });
            return world;
        }

        [Fact]
        public void DoorEntities_IntoADictionary_MatchesTheAllocatingLookup()
        {
            var world = World();
            var into = new Dictionary<string, WorldEntity>(StringComparer.Ordinal) { ["stale"] = new WorldEntity(9, 9, EntityType.Door) };
            var expected = ZoneDoors.DoorEntities(world);
            var actual = ZoneDoors.DoorEntities(world, into);
            Assert.Same(into, actual);
            Assert.Equal(new SortedSet<string>(expected.Keys), new SortedSet<string>(actual.Keys));
            Assert.Equal(new[] { "_1a0", "_1a1" }, new SortedSet<string>(actual.Keys));
        }

        [Fact]
        public void GetAllEntities_IntoAList_MatchesTheSnapshot()
        {
            var world = World();
            var list = new List<WorldEntity> { new WorldEntity(9, 9, EntityType.Npc) };
            world.GetAllEntities(list);
            Assert.Equal(world.GetAllEntities(), list);
        }

        [Fact]
        public void EvaluateClosed_IntoAList_MatchesTheArrayAndAllocatesNothing()
        {
            var world = World();
            var collision = new ZoneCollisionMesh(Array.Empty<CollisionTriangle>())
            {
                Doors = new[]
                {
                    new DoorBlocker("_1a0", Vector3.Zero, 0f, Vector3.One),
                    new DoorBlocker("_1a1", Vector3.UnitX, 0f, Vector3.One),
                    new DoorBlocker("_1a3", Vector3.UnitZ, 0f, Vector3.One),
                },
            };
            var closed = new List<DoorBlocker>();
            ZoneDoors.EvaluateClosed(collision, world, closed);
            Assert.Equal(ZoneDoors.EvaluateClosed(collision, world), closed);
            Assert.Equal("_1a1", Assert.Single(closed).Id);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < 100; tick++) ZoneDoors.EvaluateClosed(collision, world, closed);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}

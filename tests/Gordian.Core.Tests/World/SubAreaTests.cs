using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.World;
using Gordian.Core.World.Collision;

namespace Gordian.Core.Tests.World
{
    /// <summary>Building interiors (sub-areas, #68).</summary>
    public class SubAreaTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private readonly ITestOutputHelper _output;

        public SubAreaTests(ITestOutputHelper output) => _output = output;

        private static ZoneCollisionMesh Floor(float minX, float minZ, float maxX, float maxZ, float y = 0f) => new(new[]
        {
            new CollisionTriangle(new Vector3(minX, y, minZ), new Vector3(maxX, y, minZ), new Vector3(minX, y, maxZ), -Vector3.UnitY, false, default, false),
            new CollisionTriangle(new Vector3(maxX, y, minZ), new Vector3(maxX, y, maxZ), new Vector3(minX, y, maxZ), -Vector3.UnitY, false, default, false),
        });

        [Fact]
        public void InteriorFileId_FollowsTheTwoRanges()
        {
            Assert.Equal(554, ZoneSubAreas.InteriorFileId(454));     // Lower Jeuno m6t1, ROM/2/86
            Assert.Equal(566, ZoneSubAreas.InteriorFileId(466));
            Assert.Equal(0x14768, ZoneSubAreas.InteriorFileId(0x271)); // Escha - Ru'Aun
        }

        [Fact]
        public void RidRecord_CarriesTheInteriorId()
        {
            // RID header, the table at +0x14: count 1, pad, one 0x40-byte entry.
            byte[] payload = new byte[0x14 + 16 + 0x40];
            Encoding.ASCII.GetBytes("RID").CopyTo(payload, 0);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0x10), 0x14);
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0x14), 1);
            var entry = payload.AsSpan(0x24);
            BinaryPrimitives.WriteSingleLittleEndian(entry.Slice(0x18), 8f);
            BinaryPrimitives.WriteSingleLittleEndian(entry.Slice(0x1C), 5f);
            BinaryPrimitives.WriteSingleLittleEndian(entry.Slice(0x20), 10f);
            Encoding.ASCII.GetBytes("m6t9").CopyTo(entry.Slice(0x24));
            BinaryPrimitives.WriteInt32LittleEndian(entry.Slice(0x2C), 462);
            var record = Assert.Single(ZoneInteractionDecoder.Decode(payload));
            Assert.True(record.IsSubArea);
            Assert.Equal(462, record.Param);
            Assert.Single(ZoneSubAreas.Select(new[] { record }));
            Assert.Equal(462, ZoneSubAreas.FindActive(new[] { record }, new Vector3(1, 0, 1)));
            Assert.Equal(0, ZoneSubAreas.FindActive(new[] { record }, new Vector3(20, 0, 1)));
        }

        /// <summary>
        /// An indoor room an event opens (0x75 sub 0, #233: Windurst Woods' event 588 opens Apururu's house, 423) is near
        /// and active wherever the player stands, until the event closes it.
        /// </summary>
        [Fact]
        public void Tracker_ShowsTheRoomAnEventOpens_UntilItCloses()
        {
            var street = Floor(-50, -50, 50, 50);
            street.SubAreaVolumes = new[] { new ZoneInteraction("m6t9", Vector3.Zero, 0f, new Vector3(4, 5, 4), Param: 462) };
            var world = new WorldState { Collision = street };
            var previous = SubAreaTracker.InteriorCollisionLoader;
            SubAreaTracker.InteriorCollisionLoader = _ => null;
            try
            {
                world.SubMap.OpenIndoorRoom(462);
                world.SubAreas.Update(new Vector3(-40, 0, 0));
                Assert.Equal(new[] { 462 }, world.SubAreas.NearSubAreas);
                Assert.Equal(462, world.SubAreas.ActiveSubArea);

                world.SubMap.CloseIndoorRoom();
                world.SubAreas.Update(new Vector3(-40, 0, 0));
                Assert.Empty(world.SubAreas.NearSubAreas);
                Assert.Equal(0, world.SubAreas.ActiveSubArea);
            }
            finally
            {
                SubAreaTracker.InteriorCollisionLoader = previous;
            }
        }

        [Fact]
        public void Tracker_WalksNearInteriors_AndHoldsTheOneUnderfoot()
        {
            // A street floor and a doorway volume at x = 0; the interior's floor runs from x = 2 to 20, below the street.
            var street = Floor(-50, -50, 50, 50);
            street.SubAreaVolumes = new[] { new ZoneInteraction("m6t9", Vector3.Zero, 0f, new Vector3(4, 5, 4), Param: 462) };
            var interior = Floor(2, -5, 20, 5, 0.5f);
            var world = new WorldState { Collision = street };
            var previous = SubAreaTracker.InteriorCollisionLoader;
            SubAreaTracker.InteriorCollisionLoader = id => id == 462 ? interior : null;
            try
            {
                // Far away: nothing near.
                world.SubAreas.Update(new Vector3(-40, 0, 0));
                Assert.Empty(world.SubAreas.NearSubAreas);
                Assert.Same(street, world.Collision);

                // At the doorway: near and in; the merged collision follows once loaded.
                world.SubAreas.Update(new Vector3(0, 0, 0));
                Assert.Equal(new[] { 462 }, world.SubAreas.NearSubAreas);
                Assert.Equal(462, world.SubAreas.ActiveSubArea);
                for (int i = 0; i < 200 && ReferenceEquals(world.Collision, street); i++)
                {
                    world.SubAreas.Update(new Vector3(0, 0, 0));
                    Thread.Sleep(10);
                }
                Assert.NotSame(street, world.Collision);
                Assert.Equal(street.TriangleCount + interior.TriangleCount, world.Collision!.TriangleCount);
                Assert.Same(street, world.ZoneCollision);

                // Deep inside, past the volume: still in, over the interior's floor.
                world.SubAreas.Update(new Vector3(15, 0.5f, 0));
                Assert.Equal(462, world.SubAreas.ActiveSubArea);

                // Out in the street again: out, then the interior drops away and so does its collision.
                world.SubAreas.Update(new Vector3(-30, 0, 0));
                Assert.Equal(0, world.SubAreas.ActiveSubArea);
                Assert.Empty(world.SubAreas.NearSubAreas);
                for (int i = 0; i < 200 && !ReferenceEquals(world.Collision, street); i++)
                {
                    world.SubAreas.Update(new Vector3(-30, 0, 0));
                    Thread.Sleep(10);
                }
                Assert.Same(street, world.Collision);

                // A new zone mesh forgets the interiors.
                world.SubAreas.Update(new Vector3(0, 0, 0));
                world.Collision = Floor(-10, -10, 10, 10);
                Assert.Equal(0, world.SubAreas.ActiveSubArea);
                Assert.Empty(world.SubAreas.NearSubAreas);
            }
            finally
            {
                SubAreaTracker.InteriorCollisionLoader = previous;
            }
        }

        private static CollisionTriangle Wall(float x, float minZ, float maxZ, float bottom, float top) =>
            new(new Vector3(x, bottom, minZ), new Vector3(x, top, minZ), new Vector3(x, bottom, maxZ), Vector3.UnitX, true, default, false);

        [Fact]
        public void Merge_DropsTheZonesWallsInsideAnInteriorsRoom_AndKeepsTheRest()
        {
            // The interior: a floor from x = 2 to 20 at y = 0.5 under a ceiling at y = -4 (up is -Y).
            var room = new List<CollisionTriangle>(Floor(2, -5, 20, 5, 0.5f).Triangles.ToArray())
            {
                new(new Vector3(2, -4, -5), new Vector3(2, -4, 5), new Vector3(20, -4, -5), Vector3.UnitY, false, default, false),
            };
            var interior = new ZoneCollisionMesh(room);
            // The zone: its street floor, a wall through the middle of the room (Lower Jeuno's stables, round 3), one on the
            // room's side (a shop front) and one out in the street.
            var zone = new ZoneCollisionMesh(new List<CollisionTriangle>(Floor(-50, -50, 50, 50).Triangles.ToArray())
            {
                Wall(11, -1, 1, 0, -3),
                Wall(2, -1, 1, 0, -3),
                Wall(-10, -1, 1, 0, -3),
            });

            var merged = ZoneCollisionMesh.Merge(zone, new[] { interior });
            Assert.Equal(zone.TriangleCount - 1 + interior.TriangleCount, merged.TriangleCount);
            Assert.DoesNotContain(merged.Triangles.ToArray(), t => t.A.X == 11f);
            Assert.Contains(merged.Triangles.ToArray(), t => t.A.X == 2f && t.Normal == Vector3.UnitX);
            Assert.Contains(merged.Triangles.ToArray(), t => t.A.X == -10f);
        }

        /// <summary>
        /// Bastok Metalworks (#468): interior 310 (<c>m6li</c>) is a room 0.56 to 8 yalms below the street, under the street
        /// from X -35.6 to -20.6. The merge kept the zone's walls and floors within a yalm above an interior's top, so the
        /// street over it went: the maintainer was stopped at X -20 (no floor under the next step) and, going round, fell to
        /// Elayne's floor. The street stays now, and the basement keeps its floor.
        /// </summary>
        [Fact]
        public void Metalworks_StreetOverTheBasementRoom_StaysAFloor()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var zone = rm.TryLoadZoneCollision(237)!;
            var basement = rm.TryLoadSubAreaCollision(310)!;
            Assert.InRange(basement.MinBounds.Y, 0.5f, 0.6f);
            var merged = ZoneCollisionMesh.Merge(zone, new[] { basement });

            int streetPoints = 0;
            for (float x = -34f; x <= -20f; x += 1f)
            {
                for (float z = -5f; z <= 5f; z += 1f)
                {
                    var feet = new Vector3(x, 0f, z);
                    if (!zone.TryGetGround(feet, 0.5f, 60f, out var street) || MathF.Abs(street.Height) > 0.01f) continue;
                    streetPoints++;
                    Assert.True(merged.TryGetGround(feet, 0.5f, 60f, out var kept), $"no ground at ({x}, {z})");
                    Assert.True(MathF.Abs(kept.Height) < 0.01f, $"ground {kept.Height} at ({x}, {z})");
                }
            }
            Assert.True(streetPoints > 60, $"{streetPoints} street points");
            Assert.True(merged.TryGetGround(new Vector3(-27f, 7.5f, 0f), 0.5f, 60f, out var floor));
            Assert.Equal(8f, floor.Height, 0.01f);
        }

        /// <summary>
        /// Northern San d'Oria's Carpenters' Guild (round 2): Andreas stands on a platform at 11, up steps from the room's main
        /// floor at 12 (interior 349; retail client on LandSandBoat, 2026-11-06). The zone's closed building has only the 12, and
        /// the entity pass grounded him on the zone's mesh, a yalm into the platform.
        /// </summary>
        [Fact]
        public void CarpentersGuild_CharactersStandOnTheRoomsFloor()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var zone = rm.TryLoadZoneCollision(231)!;
            var merged = ZoneCollisionMesh.Merge(zone, new[] { rm.TryLoadSubAreaCollision(349)! });
            var andreas = new Vector3(-189.282f, 10.999f, 262.626f);
            Assert.Equal(12f, EntityGrounding.GetDisplayHeight(andreas, zone), 0.01f);
            Assert.Equal(11f, EntityGrounding.GetDisplayHeight(andreas, merged), 0.01f);
        }

        [Fact]
        public void Merge_MarksTheInteriorsTrianglesAsIndoors()
        {
            var street = Floor(-10, -10, 10, 10);
            var room = Floor(20, 20, 30, 30, 1f);
            var merged = ZoneCollisionMesh.Merge(street, new[] { room });
            Assert.All(street.Triangles.ToArray(), t => Assert.False(t.Interior));
            Assert.Equal(room.Triangles.Length, merged.Triangles.ToArray().Count(t => t.Interior));
            Assert.True(merged.TryGetGround(new Vector3(25, 0, 25), 2f, 4f, out var hit));
            Assert.True(merged.Triangles[hit.TriangleIndex].Interior);
        }

        [Fact]
        public void CollisionFor_AddsTheInteriorsOnlyForTheWorldsOwnZone()
        {
            var zone = Floor(-10, -10, 10, 10);
            var merged = Floor(-10, -10, 10, 10, 1f);
            var otherZone = Floor(-10, -10, 10, 10, 2f);
            var world = new WorldState { Collision = zone };

            Assert.Same(zone, world.CollisionFor(zone));
            world.SetSubAreaCollision(zone, merged);
            Assert.Same(merged, world.CollisionFor(zone));
            Assert.Same(otherZone, world.CollisionFor(otherZone));
            Assert.Null(world.CollisionFor(null));
        }

        [Fact]
        public void LowerJeuno_StablesRoom_HasNoZoneWallWhereTheMaintainerWasBlocked()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var zone = rm.TryLoadZoneCollision(245)!;
            var interiors = zone.SubAreaVolumes.Select(v => v.Param).Distinct()
                .Select(id => rm.TryLoadSubAreaCollision(id)).OfType<ZoneCollisionMesh>().ToList();
            var merged = ZoneCollisionMesh.Merge(zone, interiors);
            // !pos -87.19 -0.10 -186.15 245: every wall within 1.5 yalms there is an interior's own.
            var at = new Vector3(-87.19f, -0.10f, -186.15f);
            foreach (var triangle in merged.Triangles)
            {
                if (MathF.Abs(triangle.Normal.Y) > 0.5f) continue;
                var centroid = (triangle.A + triangle.B + triangle.C) / 3f;
                if (Vector2.Distance(new Vector2(centroid.X, centroid.Z), new Vector2(at.X, at.Z)) > 1.5f || MathF.Abs(centroid.Y - at.Y) > 2f) continue;
                Assert.True(triangle.Interior, $"a zone wall at {centroid}");
            }
        }

        [Fact]
        public void UnencryptedInteriors_KeepTheirNames_AndStayInTheirRoom()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            // Port Jeuno's shop (469, file 569) and Lower Jeuno's last three (464-466) have ZoneDefs of mode 0x1A: not
            // encrypted, names included. "Unmasking" their names threw parts out as kilometre-wide brown walls (round 1).
            foreach (int id in new[] { 469, 464, 465, 466 })
            {
                Assert.True(rm.TryLoadSubAreaInterior(id, out var interior, out _));
                Assert.All(interior!.Placements, p => Assert.True(p.Scale.Length() < 100f && p.Position.Length() < 2000f, $"{id}: {p.MeshId} {p.Position} {p.Scale}"));
                Assert.All(interior.MeshGroups, g => Assert.True((g.MaxBounds - g.MinBounds).Length() < 500f, $"{id}: {g.Name} {g.MinBounds}..{g.MaxBounds}"));
            }
        }

        [Fact]
        public void LowerJeuno_HasThirteenInteriors_EachWithItsPlaceholderAndDat()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(rm.TryLoadZone(245, out var zone, out _));
            var volumes = zone!.Collision!.SubAreaVolumes;
            Assert.Equal(17, volumes.Count);
            var ids = volumes.Select(v => v.Param).Distinct().OrderBy(id => id).ToArray();
            Assert.Equal(Enumerable.Range(454, 13).ToArray(), ids);
            foreach (int id in ids)
            {
                Assert.Contains(zone.MeshGroups, g => g.SubAreaLink == id);
                Assert.True(rm.TryLoadSubAreaInterior(id, out var interior, out var textures), $"interior {id}");
                Assert.NotNull(interior!.Collision);
                Assert.True(textures.Count > 0);
                Assert.Equal(interior.Collision!.TriangleCount, rm.TryLoadSubAreaCollision(id)!.TriangleCount);
                _output.WriteLine($"{id}: {interior.MeshGroups.Count} submeshes, {interior.Collision.TriangleCount} triangles");
            }

            // The headless loader reads the same volumes.
            var headless = new ResourceManager(GameDirectory);
            headless.InitializeFileTable();
            Assert.Equal(17, headless.TryLoadZoneCollision(245)!.SubAreaVolumes.Count);
        }
    }
}

// src/Gordian.Core/World/Collision/ZoneDoors.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Graphics;

namespace Gordian.Core.World.Collision
{
    /// <summary>
    /// A zone door's doorway: the thin box of its Section 0x36 record (<see cref="ZoneInteraction"/>), solid while the
    /// door is closed. The collision soup has no door leaves (a ray through every Metalworks doorway passes), so this box
    /// is what stops the player.
    /// </summary>
    public sealed record DoorBlocker(string Id, Vector3 Center, float RotationY, Vector3 Size)
    {
        /// <summary>
        /// The floor a trap door is while it is closed (<see cref="ZoneDoors.CreateTrapFloor"/>, #1448): the top of its box.
        /// Null for an ordinary door.
        /// </summary>
        public MovingPlatform? TrapFloor { get; init; }

        /// <summary>The box's width axis (its local X) in the XZ plane.</summary>
        public Vector2 WidthAxis => new(MathF.Cos(RotationY), -MathF.Sin(RotationY));

        /// <summary>The box's depth axis (its local Z, through the doorway) in the XZ plane.</summary>
        public Vector2 DepthAxis => new(MathF.Sin(RotationY), MathF.Cos(RotationY));
    }

    /// <summary>
    /// Zone doors for collision. A door blocks while its entity's status is anything but open (8), switching at once
    /// when the status changes rather than following the leaves: in retail a player walks through a door as soon as it
    /// starts to open, and a closing door blocks before its leaves are shut (maintainer, in-game, 2026-10-03). The
    /// status is the event's (<see cref="WorldEntity.EventStatus"/>, opcodes 0x4C / 0x4D) while one runs, else the
    /// server's (LandSandBoat opens a door with animation 8 and closes it with 9). A door whose entity has not been
    /// sent does not block, so a door the server never spawns cannot wall off a passage.
    /// Door volumes referenced from xi-tools (https://github.com/vekien/xi-tools, docs/zone/doors.md: the record's
    /// runtime flag is the collision toggle, 1 closed, 0 open).
    /// </summary>
    public static class ZoneDoors
    {
        /// <summary>Entity status: the door is open (LandSandBoat <c>Animation::OpenDoor</c>, event opcode 0x4C).</summary>
        public const byte StatusOpen = 8;

        /// <summary>Entity status: the door is closed (LandSandBoat <c>Animation::CloseDoor</c>, event opcode 0x4D).</summary>
        public const byte StatusClosed = 9;

        /// <summary>
        /// The height given a door box authored flat (height 0) so it still blocks while closed: the height of the zone's other
        /// doors (Alzadaal Undersea Ruins' doorways are 4 x 4.225 x 0.5; its four stone doors _20t-_20w, whose halves are
        /// effect meshes, have boxes of 1.73 x 0 x 1.5). *Inference* (round 4 E2, 2026-10-20): that retail blocks there is the
        /// maintainer's test (one walks through a closed _20t), the height and the footing on the box are GordianXI's.
        /// </summary>
        public const float FlatDoorHeight = 4.225f;

        /// <summary>The door blockers of a zone's Section 0x36 records.</summary>
        public static List<DoorBlocker> CreateBlockers(IEnumerable<ZoneInteraction> interactions)
        {
            var blockers = new List<DoorBlocker>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in interactions)
            {
                if (!record.IsDoor || record.Size.X <= 0.0f || record.Size.Y < 0.0f || !seen.Add(record.Id)) continue;
                if (record.Size.Y <= 0.0f)
                {
                    // A flat door box (Alzadaal's stone doors _20t-_20w: 1.73 x 0 x 1.5): a doorway of the usual height
                    // standing on it (internal +Y is down).
                    blockers.Add(new DoorBlocker(record.Id, record.Center with { Y = record.Center.Y - FlatDoorHeight * 0.5f }, record.RotationY,
                        record.Size with { Y = FlatDoorHeight }));
                    continue;
                }
                blockers.Add(new DoorBlocker(record.Id, record.Center, record.RotationY, record.Size));
            }
            return blockers;
        }

        /// <summary>The door blockers of a zone, its trap doors with their floor (<see cref="CreateTrapFloor"/>).</summary>
        public static List<DoorBlocker> CreateBlockers(IEnumerable<ZoneInteraction> interactions, ZoneCollisionMesh collision)
        {
            var blockers = CreateBlockers(interactions);
            for (int i = 0; i < blockers.Count; i++)
            {
                if (CreateTrapFloor(blockers[i], collision) is { } floor) blockers[i] = blockers[i] with { TrapFloor = floor };
            }
            return blockers;
        }

        /// <summary>Thickest box (yalms) that can be a trap door: Pso'Xja's are 1.0, the others 0.15 to 0.33.</summary>
        public const float TrapDoorMaxThickness = 1.0f;

        /// <summary>How far a trap door's top may lie under the floor beside it: 0.145 for Castle Oztroja's <c>_47d</c>, in a rim.</summary>
        public const float TrapDoorMaxRecess = 0.2f;

        /// <summary>How far a trap door's top may stand out of the floor beside it: 0.04 for one in Bostaunieux Oubliette.</summary>
        public const float TrapDoorMaxRise = 0.05f;

        /// <summary>The shallowest drop (yalms) under a trap door. The zone's own are 15 yalms and more.</summary>
        public const float TrapDoorMinDrop = 2.0f;

        /// <summary>How far outside a trap door's sides (yalms) the floor beside it is looked for.</summary>
        private const float TrapDoorSideProbe = 0.4f;

        /// <summary>
        /// The floor of a trap door, or null for any other door (#1448). Nothing in the Section 0x36 record tells the two apart,
        /// so it is read from the box and the zone's own floors: a lying slab (no thicker than
        /// <see cref="TrapDoorMaxThickness"/> and less than half as thick as it is wide and deep) over a hole (no floor within
        /// <see cref="TrapDoorMinDrop"/> under its top, but one further down), its top level with the floor on at least one side.
        /// *Inference* from the retail data of every zone: it picks the trap doors of Castle Oztroja (151 and 99) and
        /// Bostaunieux Oubliette, and the falling floors of Pso'Xja and The Shrouded Maw, and no upright door.
        /// </summary>
        public static MovingPlatform? CreateTrapFloor(DoorBlocker door, ZoneCollisionMesh collision)
        {
            ArgumentNullException.ThrowIfNull(door);
            ArgumentNullException.ThrowIfNull(collision);
            var size = door.Size;
            if (size.Y <= 0.0f || size.Y > TrapDoorMaxThickness || size.Y * 2.0f >= MathF.Min(size.X, size.Z)) return null;

            float top = door.Center.Y - (size.Y * 0.5f); // internal -Y is up
            var center = new Vector2(door.Center.X, door.Center.Z);
            if (!collision.TryGetGround(new Vector3(center.X, top, center.Y), EntityGrounding.StepUpHeight, EntityGrounding.MaxFallDistance, out var below)
                || below.Height < top + TrapDoorMinDrop) return null;

            var alongWidth = door.WidthAxis * ((size.X * 0.5f) + TrapDoorSideProbe);
            var alongDepth = door.DepthAxis * ((size.Z * 0.5f) + TrapDoorSideProbe);
            if (!IsLevel(center + alongWidth) && !IsLevel(center - alongWidth) && !IsLevel(center + alongDepth) && !IsLevel(center - alongDepth)) return null;

            // Every retail trap door is turned by a multiple of 90 degrees, so its bounds are the box itself.
            Vector2 w = door.WidthAxis * (size.X * 0.5f), d = door.DepthAxis * (size.Z * 0.5f);
            var half = new Vector2(MathF.Abs(w.X) + MathF.Abs(d.X), MathF.Abs(w.Y) + MathF.Abs(d.Y));
            return new MovingPlatform(door.Id, center - half, center + half, top, top, top, IsTrapDoor: true);

            bool IsLevel(Vector2 at) =>
                collision.TryGetGround(new Vector3(at.X, top, at.Y), TrapDoorMaxRecess, TrapDoorMaxRise, out _);
        }

        /// <summary>
        /// Writes the floors of the zone's closed trap doors to <paramref name="into"/> (not cleared). A trap door is closed
        /// unless its entity is here and open: one the server has not sent yet (or never sends) holds, so nobody falls through
        /// it on zoning in.
        /// </summary>
        public static void AddClosedTrapFloors(ZoneCollisionMesh? collision, WorldState world, List<PlatformHeight> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            if (collision == null) return;
            Dictionary<string, WorldEntity>? entities = null;
            for (int i = 0; i < collision.Doors.Count; i++)
            {
                var door = collision.Doors[i];
                if (door.TrapFloor is not { } floor) continue;
                entities ??= DoorEntities(world, t_doors ??= new Dictionary<string, WorldEntity>(StringComparer.Ordinal));
                if (entities.TryGetValue(door.Id, out var entity) && StatusOf(entity) == StatusOpen) continue;
                into.Add(new PlatformHeight(floor, floor.AuthoredHeight));
            }
            entities?.Clear();
        }

        /// <summary>The status that drives a door entity: the event's while it set one, else the server's.</summary>
        public static byte StatusOf(WorldEntity door) => door.EventStatus != 0 ? door.EventStatus : door.AnimationState;

        /// <summary>The spawned door entities of the world by door id (their 0x00E door FourCC).</summary>
        public static Dictionary<string, WorldEntity> DoorEntities(WorldState world) =>
            DoorEntities(world, new Dictionary<string, WorldEntity>(StringComparer.Ordinal));

        /// <summary>
        /// The spawned door entities of the world by door id, written to <paramref name="into"/> (cleared first; give it an
        /// ordinal comparer): for callers that look every frame or tick, so nothing is allocated (#724).
        /// </summary>
        public static Dictionary<string, WorldEntity> DoorEntities(WorldState world, Dictionary<string, WorldEntity> into)
        {
            ArgumentNullException.ThrowIfNull(world);
            ArgumentNullException.ThrowIfNull(into);
            into.Clear();
            var entities = t_entities ??= new List<WorldEntity>();
            world.GetAllEntities(entities);
            for (int i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                if (entity.IsSpawned && entity.Type == EntityType.Door && entity.TransportId.Length > 0) into[entity.TransportId] = entity;
            }
            entities.Clear();
            return into;
        }

        [ThreadStatic] private static List<WorldEntity>? t_entities;
        [ThreadStatic] private static Dictionary<string, WorldEntity>? t_doors;

        /// <summary>The zone's doors that block now, for one tick.</summary>
        public static DoorBlocker[] EvaluateClosed(ZoneCollisionMesh? collision, WorldState world)
        {
            var closed = new List<DoorBlocker>();
            EvaluateClosed(collision, world, closed);
            return closed.Count == 0 ? Array.Empty<DoorBlocker>() : closed.ToArray();
        }

        /// <summary>The zone's doors that block now, written to <paramref name="into"/> (cleared first; nothing allocated, #724).</summary>
        public static void EvaluateClosed(ZoneCollisionMesh? collision, WorldState world, List<DoorBlocker> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            into.Clear();
            if (collision == null || collision.Doors.Count == 0) return;
            var entities = DoorEntities(world, t_doors ??= new Dictionary<string, WorldEntity>(StringComparer.Ordinal));
            for (int i = 0; i < collision.Doors.Count && entities.Count > 0; i++)
            {
                var door = collision.Doors[i];
                if (entities.TryGetValue(door.Id, out var entity) && StatusOf(entity) != StatusOpen) into.Add(door);
            }
            entities.Clear();
        }

        /// <summary>
        /// Moves a body from <paramref name="start"/> toward <paramref name="end"/> (internal space, +Y down) and returns
        /// where it ends up outside every closed doorway, sliding along the door. The body is a vertical capsule of
        /// <paramref name="radius"/> from <paramref name="stepUp"/> above the feet to <paramref name="bodyHeight"/>. A
        /// body that already stands inside a doorway (a door closed on it) is let out freely.
        /// </summary>
        public static Vector3 Resolve(ReadOnlySpan<DoorBlocker> closed, Vector3 start, Vector3 end, float radius, float stepUp, float bodyHeight)
        {
            if (closed.IsEmpty) return end;
            var target = new Vector2(end.X, end.Z);
            var from = new Vector2(start.X, start.Z);
            float bodyTop = start.Y - bodyHeight, bodyBottom = start.Y - stepUp;

            foreach (var door in closed)
            {
                float halfHeight = door.Size.Y * 0.5f;
                if (bodyBottom < door.Center.Y - halfHeight || bodyTop > door.Center.Y + halfHeight) continue;

                var center = new Vector2(door.Center.X, door.Center.Z);
                Vector2 widthAxis = door.WidthAxis, depthAxis = door.DepthAxis;
                float halfWidth = (door.Size.X * 0.5f) + radius;
                float halfDepth = (door.Size.Z * 0.5f) + radius;

                var s = new Vector2(Vector2.Dot(from - center, widthAxis), Vector2.Dot(from - center, depthAxis));
                var t = new Vector2(Vector2.Dot(target - center, widthAxis), Vector2.Dot(target - center, depthAxis));
                // A body counts as inside only clearly inside: one this method stopped at a face, taken back through the
                // door's axes, can land a hair inside it (a door turned 180 degrees), and was then let out freely.
                bool startInside = MathF.Abs(s.X) < halfWidth - FaceTolerance && MathF.Abs(s.Y) < halfDepth - FaceTolerance;
                if (startInside || !SegmentHitsBox(s, t, halfWidth, halfDepth)) continue;

                // Stop just outside the face the body comes from and keep the motion along it.
                if (MathF.Abs(s.Y) >= halfDepth - FaceTolerance) t.Y = MathF.CopySign(halfDepth + FaceTolerance, s.Y);
                else t.X = MathF.CopySign(halfWidth + FaceTolerance, s.X);
                target = center + (widthAxis * t.X) + (depthAxis * t.Y);
            }

            return new Vector3(target.X, end.Y, target.Y);
        }

        /// <summary>
        /// How far outside a door face a stopped body is put, and how far inside one a body must be to count as standing
        /// in the doorway (yalms). Round 5 E2 (2026-10-20): Alzadaal's gates, turned 180 degrees, put a stopped body a
        /// rounding error inside the face, so the next step let it through.
        /// </summary>
        public const float FaceTolerance = 0.002f;

        /// <summary>Whether the segment from <paramref name="a"/> to <paramref name="b"/> enters the centred box.</summary>
        private static bool SegmentHitsBox(Vector2 a, Vector2 b, float halfX, float halfY)
        {
            float enter = 0.0f, exit = 1.0f;
            return Clip(a.X, b.X - a.X, halfX, ref enter, ref exit) && Clip(a.Y, b.Y - a.Y, halfY, ref enter, ref exit) && enter < exit;
        }

        private static bool Clip(float origin, float delta, float half, ref float enter, ref float exit)
        {
            if (MathF.Abs(delta) < 1e-7f) return MathF.Abs(origin) < half;
            float t0 = (-half - origin) / delta, t1 = (half - origin) / delta;
            if (t0 > t1) (t0, t1) = (t1, t0);
            enter = MathF.Max(enter, t0);
            exit = MathF.Min(exit, t1);
            return enter < exit;
        }
    }
}

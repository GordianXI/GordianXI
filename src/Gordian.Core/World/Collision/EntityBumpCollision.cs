// src/Gordian.Core/World/Collision/EntityBumpCollision.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.World.Collision
{
    /// <summary>
    /// The legacy client's soft collision between the local player and other characters: walking into a player, NPC
    /// or monster stops the player, but pressing on for a moment passes through it. Once passed through, another player
    /// never blocks again until it drops out of render distance or the player changes zone, so a crowd of players (auction
    /// house, zone line) never traps the player twice; NPCs and monsters block every time. Something the player already
    /// overlaps never blocks, so it can always walk out. Characters that are not drawn (hidden or made invisible by the
    /// server, or hidden by a running event) and server-flagged non-blocking entities are skipped, as the client skips them
    /// in its actor contact check, and so are untargetable ones (the server's TargetOff
    /// flag): scenery the server spawns as NPCs, such as the campfires and fences of Yahse Hunting Grounds' camps (#425).
    /// <para>
    /// The stop distance is the sum of the two characters' radii, and a radius is <see cref="BodyReachShare"/> times the
    /// model's <see cref="Skeleton.BodyReach"/> (skeleton reference 44) times its size scale. Retail
    /// measurement (#470, 2026-11-28: the retail client against LandSandBoat, a Hume male player walking into one monster
    /// model after another at <c>!speed 10</c>): one rule fits all 27 first stops within one step, the same from every side.
    /// The 0x00E hitbox byte plays no part. The hold before passing is the same for every model (the maintainer, round 2
    /// test, 2026-10-22). The pass-through lasting per player until it leaves render distance, and only for players, is
    /// the maintainer's retail observation (#16). The hold is an estimate.
    /// </para>
    /// </summary>
    public sealed class EntityBumpCollision
    {
        /// <summary>
        /// The share of a model's body reach (<see cref="Skeleton.BodyReach"/>, times its size scale) that is
        /// its bump radius. Retail measurement (#470, 2026-11-28): every one of 27 first stops lies in
        /// <c>0.7975 &lt; k &lt;= 0.7988</c>, from Mandragora (reach 0.2) to Behemoth (6.028) at size scales 0.85 to 1.4.
        /// </summary>
        public const float BodyReachShare = 0.8f;

        /// <summary>
        /// Body radius (yalms, before the draw scale, <see cref="EntityDrawScale"/>) of a character drawn from a race model whose body is not read yet
        /// (<see cref="ModelBodyCache"/>): a Hume's, whose skeleton reference 44 lies 0.4 from the origin, as Elvaan's and
        /// Mithra's do (#470). Tarutaru (reach 0.3) and Galka (reach 0.8) take their own once it is read. PROVISIONAL: a Hume's
        /// radius stands in for every race until then.
        /// </summary>
        public const float UnloadedCharacterRadius = BodyReachShare * 0.4f;

        /// <summary>
        /// The client's position update interval: C2S 0x015 goes out every 250 ms (<c>SessionNetworkManager</c>'s network tick).
        /// </summary>
        public const float PositionUpdateSeconds = 0.25f;

        /// <summary>
        /// How long the player must keep pushing into a character before passing through it, whatever its size: two position
        /// updates (provisional). Retail's hold of about 0.7-0.8 s against a Hume-size NPC (#16) reads as two of its ~400 ms
        /// updates; at GordianXI's 250 ms that is 0.5 s (round 1 test, 2026-10-21: 0.7 s felt slightly long). A larger model
        /// stops the player further out but does not hold it longer (round 2 test, 2026-10-22).
        /// </summary>
        public const float HoldSeconds = 2 * PositionUpdateSeconds;

        /// <summary>Characters further than this above or below the player are on another floor and never block.</summary>
        public const float MaxHeightDifference = 3.0f;

        /// <summary>
        /// A push that pauses for longer than this starts over, however long the player stands (<see cref="Advance"/>).
        /// PROVISIONAL: guessed; retail's gap is not measured.
        /// </summary>
        private const float PressGapSeconds = 0.25f;

        /// <summary>
        /// How far (yalms, across the ground) a player passed through may be from the local player before it blocks again: the
        /// server's entity render distance (LandSandBoat <c>zone_entities.cpp</c> ENTITY_RENDER_DISTANCE).
        /// </summary>
        public const float RenderDistance = 50.0f;

        /// <summary>The players passed through, by server id, with where each was last seen.</summary>
        private readonly Dictionary<uint, Vector3> _passedThrough = new();
        private ushort _zoneId;
        private uint _pressingId;
        private float _pressSeconds;
        private float _sincePress = float.MaxValue;

        /// <summary>The players passed through that are still in range; they no longer block.</summary>
        public int PassedThroughCount => _passedThrough.Count;

        /// <summary>
        /// How far (yalms) around the player's next position to look for characters it could walk into, past the largest
        /// contact distance: the largest radius of any monster-table model is 6.751 (Behemoth 404, 405 and 2866 at scale
        /// 1.4; a read of every retail monster file, 2026-11-28, #470), plus a large Galka's 0.68.
        /// </summary>
        public const float SearchRadius = 12.0f;

        /// <summary>
        /// Body radius of a character in yalms (#470): <see cref="BodyReachShare"/> times its model's
        /// <see cref="Skeleton.BodyReach"/> times the scale it is drawn at (<see cref="EntityDrawScale"/>). The reach and scale
        /// come from <paramref name="bodies"/> (#713, the session's <see cref="WorldState.ModelBodies"/>), never from a drawn
        /// model, so a session with no viewport stops where a drawn one does. Until the body is read (or without
        /// <paramref name="bodies"/>) it falls back to <see cref="UnloadedModelRadius"/> for a fixed model and
        /// <see cref="UnloadedCharacterRadius"/> for a race model. A race model's scale is its race DAT's <c>info</c> byte for
        /// a player's build, or for medium on an NPC (Hume 95 / 100 / 105, Tarutaru 82 / 87 / 92, Mithra 89 / 93 / 97, Galka
        /// 92 / 96 / 100; #717).
        /// </summary>
        public static float RadiusOf(WorldEntity entity, ModelBodyCache? bodies)
        {
            ArgumentNullException.ThrowIfNull(entity);
            return Measure(entity, bodies).Radius;
        }

        /// <summary>
        /// The body radius of <paramref name="entity"/> and where it came from: its model's reach, the size-class fallback
        /// or a Hume's (the contact log names it, so a wrong stop in game tells a fallback from a wrong rule).
        /// </summary>
        private static (float Radius, string Source) Measure(WorldEntity entity, ModelBodyCache? bodies)
        {
            ModelBody? body = bodies != null && bodies.TryGet(entity, out var read) ? read : null;
            bool fixedModel = body is { } known ? !known.IsCharacter : entity.DrawnAppearance.ModelId > 0;
            float scale = EntityDrawScale.Of(entity, body);
            if (body?.Reach is float reach) return (RadiusOf(reach, scale), "reach");
            return fixedModel ? (UnloadedModelRadius(entity.GraphSize), "size class") : (UnloadedCharacterRadius * scale, "Hume");
        }

        /// <summary>
        /// Body radius in yalms of a model whose skeleton reference 44 lies <paramref name="bodyReach"/> from its origin,
        /// drawn at <paramref name="sizeScale"/> (#470).
        /// </summary>
        public static float RadiusOf(float bodyReach, float sizeScale) => BodyReachShare * bodyReach * sizeScale;

        /// <summary>
        /// Body radius of a fixed-model character whose body is not read yet, or whose skeleton has no reference 44, by its
        /// size class (0 small, 1 medium, 2 and up large). PROVISIONAL: the size-class estimates of #16.
        /// </summary>
        public static float UnloadedModelRadius(byte graphSize) => graphSize switch
        {
            0 => 0.35f,
            1 => 0.7f,
            _ => 1.4f,
        };

        /// <summary>
        /// Lets <paramref name="deltaSeconds"/> pass for the press gap (<see cref="PressGapSeconds"/>). The locomotion tick
        /// calls it once per tick, moving or standing, so a pause between pushes counts while the player stands still and
        /// the next push starts a fresh hold (#714): taps with rests between them never add up to a pass-through.
        /// </summary>
        public void Advance(float deltaSeconds) => _sincePress += deltaSeconds;

        /// <summary>
        /// Whether the local player may move from <paramref name="from"/> to <paramref name="to"/> this tick, adding
        /// <paramref name="deltaSeconds"/> to the hold when a character blocks it. False means the player stops where it is.
        /// The time between pushes comes from <see cref="Advance"/>.
        /// </summary>
        public bool TryMove(WorldState world, WorldEntity self, Vector3 from, Vector3 to, float deltaSeconds)
        {
            ArgumentNullException.ThrowIfNull(world);
            ArgumentNullException.ThrowIfNull(self);
            ForgetDeparted(world, self);

            WorldEntity? blocker = FindBlocker(world, self, from, to);
            if (blocker == null) return true;

            if (blocker.ServerId != _pressingId || _sincePress > PressGapSeconds)
            {
                _pressingId = blocker.ServerId;
                _pressSeconds = 0.0f;
                var (theirs, theirSource) = Measure(blocker, world.ModelBodies);
                var (own, ownSource) = Measure(self, world.ModelBodies);
                GordianLog.Debug(LogCategories.Collision,
                    $"Bump: stopped by 0x{blocker.ServerId:X8} at {DistanceXZ(from, blocker.Position):F3} (its radius {theirs:F3} by {theirSource}, own {own:F3} by {ownSource}).");
            }
            _pressSeconds += deltaSeconds;
            _sincePress = 0.0f;

            if (_pressSeconds < HoldSeconds) return false;

            _pressSeconds = 0.0f;
            _pressingId = 0;
            // Only another player stays passable (round 2 test, 2026-10-22); an NPC or monster holds the player every time.
            if (blocker.Type == EntityType.Player) _passedThrough[blocker.ServerId] = blocker.Position;
            return true;
        }

        /// <summary>
        /// Forgets the players passed through that have left render distance (<see cref="RenderDistance"/>, measured from
        /// where each was last seen) or whose zone the player left. They are kept by server id, not by entity, so a player
        /// the server despawns and respawns while still near (as LandSandBoat does with entities every few seconds, a Port
        /// Jeuno log, 2026-10-21) stays the same character.
        /// </summary>
        private void ForgetDeparted(WorldState world, WorldEntity self)
        {
            if (world.CurrentZoneId != _zoneId)
            {
                _zoneId = world.CurrentZoneId;
                _passedThrough.Clear();
                return;
            }
            if (_passedThrough.Count == 0) return;

            List<uint>? gone = null;
            foreach (var (id, lastSeen) in _passedThrough)
            {
                Vector3 seen = world.TryGetByServerId(id, out var entity) && entity.IsSpawned ? entity.Position : lastSeen;
                if (DistanceXZ(self.Position, seen) > RenderDistance) (gone ??= new List<uint>()).Add(id);
                else if (seen != lastSeen) _passedThrough[id] = seen;
            }
            if (gone != null) foreach (uint id in gone) _passedThrough.Remove(id);
        }

        /// <summary>
        /// The nearest character the move would walk into from outside it, or null.
        /// </summary>
        private WorldEntity? FindBlocker(WorldState world, WorldEntity self, Vector3 from, Vector3 to)
        {
            WorldEntity? nearest = null;
            float nearestDistance = float.MaxValue;
            var bodies = world.ModelBodies;
            float ownRadius = RadiusOf(self, bodies);
            foreach (var other in world.GetEntitiesInRadius(to, SearchRadius))
            {
                if (!Blocks(other, self) || _passedThrough.ContainsKey(other.ServerId)) continue;
                var position = other.Position;
                if (MathF.Abs(position.Y - from.Y) > MaxHeightDifference) continue;

                float contact = ownRadius + RadiusOf(other, bodies);
                float before = DistanceXZ(from, position);
                float after = DistanceXZ(to, position);
                if (before < contact || after >= contact) continue; // already inside, or not reaching it
                if (after < nearestDistance)
                {
                    nearestDistance = after;
                    nearest = other;
                }
            }
            return nearest;
        }

        /// <summary>
        /// Whether a character can stop the player. Untargetable characters (Flags1 TargetOff) never do (#425): retail walks
        /// through the campfires (model 2411) and fences (2779) at Yahse Hunting Grounds' camp (zone 260, about (320, -200)),
        /// which LandSandBoat spawns as nameless NPCs with <c>entityFlags</c> 0x81B (<c>untargetable</c> 0x800), while every
        /// character that stopped the player in Collision_Bump.mp4 (Nunana, Castoff Point, Pollinating Swarm, a PC) is
        /// targetable. Those props do not carry the documented non-blocking bit (Flags3 bit 28; their name byte is 0x68,
        /// bits 27, 29 and 30). Only a character the renderer draws blocks (<see cref="WorldEntity.IsDrawnToOthers"/>, #715):
        /// one a running event hides never does, and one the server hides or makes invisible but the event shows does.
        /// *Inference*: the client's contact check is not documented beyond the non-blocking bit.
        /// </summary>
        private static bool Blocks(WorldEntity other, WorldEntity self)
        {
            if (ReferenceEquals(other, self) || other.ServerId == self.ServerId) return false;
            if (!other.IsSpawned || !other.IsDrawnToOthers || other.IsNonBlocking || other.IsTargetOff) return false;
            if (other.Type is not (EntityType.Player or EntityType.Npc or EntityType.Monster or EntityType.Pet or EntityType.Trust)) return false;
            return !(other.Type == EntityType.Monster && other.Hpp == 0); // defeated monsters
        }

        private static float DistanceXZ(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X, dz = a.Z - b.Z;
            return MathF.Sqrt((dx * dx) + (dz * dz));
        }
    }
}

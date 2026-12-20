// src/Gordian.Core/World/Collision/EntityGrounding.cs
using System;
using System.Numerics;

namespace Gordian.Core.World.Collision
{
    /// <summary>
    /// Where other characters are drawn vertically. The legacy client places every actor on the zone's collision floor
    /// under its reported position rather than at the reported height: a Windower capture (2026-09-25) shows a player
    /// holding itself 10 yalms up by position hacking drawn walking on the plaza floor on another client, before and
    /// after a teleport. Only actors whose server GroundFlag says they ignore world collision, and transports, keep the
    /// reported height. Display only: the server's positions are left untouched.
    /// </summary>
    public static class EntityGrounding
    {
        /// <summary>
        /// Highest floor rise, in yalms, the player steps onto without being blocked (stairs, curbs, ledges, steep slopes).
        /// Retail under Ashita on LandSandBoat (#810, 2026-12-06), walking straight at ledges whose riser is one full-height
        /// face: it steps up 0.508 (Northern San d'Oria's F-4 flights, which sit 1/128 yalm above the street), 0.509
        /// (Metalworks), 0.575 (a Bastok Mines crate), 0.584 (Metalworks), 0.602 and 0.603 (Northern San d'Oria), and stops
        /// at 0.750 (Southern San d'Oria, Port Windurst, Windurst Woods), 0.756 and 0.775 (Metalworks), 0.800 and 0.812
        /// (Aht Urhgan Whitegate) and 0.830 (Metalworks), a Hume and a Tarutaru alike. The town zones have no clean ledge
        /// between 0.61 and 0.74, so this is the measured lower bound. Retail also climbs some taller ledges where the riser
        /// is split into short faces (0.756 and 0.775 in Metalworks), which is not modelled.
        /// </summary>
        public const float StepUpHeight = 0.61f;

        /// <summary>
        /// Highest tread rise, in yalms, the foot rounding (<see cref="FootRadius"/>) eases the feet onto; a step between
        /// this and <see cref="StepUpHeight"/> is stepped onto once the feet are over it. Retail walking beside a 0.602-yalm
        /// ledge it climbs, 0.55 yalm from its edge, stays on the street (#810, 2026-12-06), where rounding over it would
        /// lift the feet 0.41; the stair capture the rounding was fitted to has 0.25-yalm risers.
        /// </summary>
        public const float RoundedStepHeight = 0.5f;

        /// <summary>
        /// Radius, in yalms, of the rounded foot the player rests on, which turns stairs into a ramp as in the legacy
        /// client (see <see cref="ZoneCollisionMesh.TryGetSteppedGround"/>).
        /// </summary>
        public const float FootRadius = 0.9f;

        /// <summary>
        /// Deepest floor, in yalms, a player falls to.
        /// </summary>
        public const float MaxFallDistance = 500.0f;

        /// <summary>
        /// Whether <paramref name="entity"/> is drawn on the floor.
        /// </summary>
        public static bool IsGrounded(WorldEntity entity) =>
            !entity.IgnoresWorldCollision &&
            entity.Type is not (EntityType.Door or EntityType.Elevator or EntityType.Ship);

        /// <summary>
        /// The height to draw <paramref name="entity"/> at (internal space, -Y up): the walkable floor at or below its
        /// reported position (at most a step above it), rounded over stair edges like the local player, or the reported
        /// height when there is no collision, no floor below, or the entity is not grounded.
        /// </summary>
        public static float GetDisplayHeight(WorldEntity entity, ZoneCollisionMesh? collision) =>
            GetDisplayHeight(entity, collision, ReadOnlySpan<PlatformHeight>.Empty);

        /// <summary>
        /// The walkable floor at or below a position (at most a step above it), or its own height without one: where an
        /// event places an entity (retail calibrates event positions to the floor, VCalibrate).
        /// </summary>
        public static float GetDisplayHeight(Vector3 position, ZoneCollisionMesh? collision) =>
            GetDisplayHeight(position, collision, StepUpHeight, RoundedStepHeight);

        /// <summary>How far above an event position its floor may be (event walks move their height in a line between floors).</summary>
        public const float EventStepUpHeight = 2.5f;

        /// <summary>
        /// The up component (of the unit normal) below which an event's near floor counts as a steep face that a flat floor
        /// up to <see cref="EventStepUpHeight"/> above replaces (#614; GordianXI's choice: the face in zone 540 is 0.60,
        /// its dais floor 0.97).
        /// </summary>
        public const float EventFlatFloorNormalY = 0.8f;

        /// <summary>
        /// Where an event draws an entity it does not keep at its placed height: the floor within a step of the event
        /// position, as for any character, else a floor up to <see cref="EventStepUpHeight"/> above it (a walk whose height
        /// runs below a floor it is crossing). Trying the near floor first keeps an actor standing at the foot of a ledge on
        /// the ground: Port Jeuno 324's Buntz stands at his server spot, beside a ledge 1.2 yalms high, and the wide search
        /// alone drew him on top of it.
        /// </summary>
        public static float GetEventDisplayHeight(Vector3 position, ZoneCollisionMesh? collision) =>
            GetEventDisplayHeight(position, collision, ReadOnlySpan<PlatformHeight>.Empty);

        /// <summary>
        /// As <see cref="GetEventDisplayHeight(Vector3, ZoneCollisionMesh?)"/>, with moving platforms: an actor whose event
        /// position is on a platform (a rider answering Palborough Mines' lever question on the lift, #66) stands on the
        /// platform, not on the shaft floor below it, by the same rule as <see cref="GetDisplayHeight(WorldEntity,
        /// ZoneCollisionMesh?, ReadOnlySpan{PlatformHeight})"/>; one riding <paramref name="ridingPlatformId"/> keeps riding it
        /// while the event position stays over its footprint.
        /// </summary>
        public static float GetEventDisplayHeight(Vector3 position, ZoneCollisionMesh? collision, ReadOnlySpan<PlatformHeight> platforms,
                                                  string ridingPlatformId = "")
        {
            if (ridingPlatformId.Length > 0)
            {
                foreach (var platform in platforms)
                {
                    if (platform.Platform.Id == ridingPlatformId && platform.Platform.Contains(position.X, position.Z)) return platform.Height;
                }
            }

            GroundHit near = default;
            bool found = collision != null && collision.TryGetSteppedGround(position, StepUpHeight,
                MaxFallDistance, FootRadius, RoundedStepHeight, out near);
            if (MovingPlatforms.TryGetPlatformUnder(platforms, position, StepUpHeight,
                    MaxFallDistance, out var under) &&
                (!found || under.Height <= near.Height + MovingPlatforms.LevelTolerance))
                return under.Height;
            if (found)
            {
                // A floor more than a step above that is nearer the event height wins over one further below, or replaces a
                // steep face under it (#614: Lower Delkfutt's Tower's event 39 runs Wolfgang over a steep face that slopes under
                // the dais floor; entities-and-animation.md). Buntz (Port Jeuno 324) stands on his floor at the foot of a ledge
                // 1.2 yalms up, which is further from his height, so he stays on the ground.
                if (near.Height > position.Y
                    && collision!.TryGetSteppedGround(position, EventStepUpHeight, MaxFallDistance, FootRadius, EventStepUpHeight, out var upper)
                    && upper.Height < near.Height
                    && (MathF.Abs(upper.Height - position.Y) < MathF.Abs(near.Height - position.Y)
                        || (near.Normal.Y > -EventFlatFloorNormalY && upper.Normal.Y <= -EventFlatFloorNormalY)))
                {
                    return upper.Height;
                }
                // On a steep face with no flat floor over it, the flat floor a foot's width away nearest the event height
                // (#614 round 1: Wolfgang still dipped 0.7 yalm for a tenth of a second at z -100.5 to -100.1, where the face
                // runs between the corridor floor and the dais with nothing flat above it).
                if (near.Normal.Y > -EventFlatFloorNormalY && FlatFloorAround(position, collision!) is { } beside) return beside;
                return near.Height;
            }
            return collision == null ? position.Y : GetDisplayHeight(position, collision, EventStepUpHeight, EventStepUpHeight);
        }

        /// <summary>
        /// The flat floor (up component at least <see cref="EventFlatFloorNormalY"/>) within <see cref="EventStepUpHeight"/>
        /// of <paramref name="position"/>'s height, probed <see cref="FootRadius"/> away along the four axes, nearest that
        /// height; null when there is none.
        /// </summary>
        private static float? FlatFloorAround(Vector3 position, ZoneCollisionMesh collision)
        {
            float? best = null;
            Span<Vector3> offsets = stackalloc Vector3[]
            {
                new(FootRadius, 0f, 0f), new(-FootRadius, 0f, 0f), new(0f, 0f, FootRadius), new(0f, 0f, -FootRadius),
            };
            foreach (var offset in offsets)
            {
                if (!collision.TryGetGround(position + offset, EventStepUpHeight, EventStepUpHeight, out var hit)
                    || hit.Normal.Y > -EventFlatFloorNormalY) continue;
                if (best is not { } current || MathF.Abs(hit.Height - position.Y) < MathF.Abs(current - position.Y)) best = hit.Height;
            }
            return best;
        }

        /// <summary>
        /// As <see cref="GetDisplayHeight(Vector3, ZoneCollisionMesh?)"/>, with the floor allowed up to <paramref name="stepUp"/>
        /// above and the foot rounded onto treads up to <paramref name="roundUp"/> above.
        /// </summary>
        public static float GetDisplayHeight(Vector3 position, ZoneCollisionMesh? collision, float stepUp, float roundUp) =>
            collision != null && collision.TryGetSteppedGround(position, stepUp,
                MaxFallDistance, FootRadius, roundUp, out var ground)
                ? ground.Height
                : position.Y;

        /// <summary>
        /// As <see cref="GetDisplayHeight(WorldEntity, ZoneCollisionMesh?)"/>, with moving platforms: a character
        /// standing on one is drawn on its floor and keeps riding it while it stays within the platform's footprint,
        /// however far it moves from the character's reported height (a Windower capture shows a player standing still
        /// on a Metalworks lift drawn riding it up and down on another client).
        /// </summary>
        public static float GetDisplayHeight(WorldEntity entity, ZoneCollisionMesh? collision, ReadOnlySpan<PlatformHeight> platforms) =>
            GetDisplayHeight(entity, entity.Position, collision, platforms);

        /// <summary>
        /// As above, with the character at <paramref name="position"/>: where a viewport draws it this frame
        /// (<see cref="WorldEntity.PoseAt"/>, #713), between two ticks of <see cref="WorldEntity.Position"/>.
        /// </summary>
        public static float GetDisplayHeight(WorldEntity entity, Vector3 position, ZoneCollisionMesh? collision, ReadOnlySpan<PlatformHeight> platforms)
        {
            if (!IsGrounded(entity))
            {
                entity.RidingPlatformId = string.Empty;
                return position.Y;
            }

            if (entity.RidingPlatformId.Length > 0)
            {
                foreach (var platform in platforms)
                {
                    if (platform.Platform.Id == entity.RidingPlatformId && platform.Platform.Contains(position.X, position.Z))
                    {
                        return platform.Height;
                    }
                }
                entity.RidingPlatformId = string.Empty;
            }

            float stepUp = StepUpHeight, maxDrop = MaxFallDistance;
            GroundHit ground = default;
            bool found = collision != null &&
                         collision.TryGetSteppedGround(position, stepUp, maxDrop, FootRadius, RoundedStepHeight, out ground);
            if (MovingPlatforms.TryGetPlatformUnder(platforms, position, stepUp, maxDrop, out var under) &&
                (!found || under.Height <= ground.Height + MovingPlatforms.LevelTolerance))
            {
                if (!under.Platform.IsTrapDoor) entity.RidingPlatformId = under.Platform.Id;
                return under.Height;
            }
            return found ? ground.Height : position.Y;
        }
    }
}

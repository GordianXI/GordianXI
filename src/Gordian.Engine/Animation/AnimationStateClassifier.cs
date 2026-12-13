// src/Gordian.Engine/Animation/AnimationStateClassifier.cs
using System;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// Derives a high-level AnimationCategory from live WorldEntity state (speed, HP, claim)
    /// and, for the local player, active combat engagement.
    /// </summary>
    public static class AnimationStateClassifier
    {
        /// <summary>
        /// Maximum duration (in milliseconds) a remote entity maintains its movement animation
        /// after the last server position packet without further updates or physical travel remaining.
        /// Defaults to 1750ms, set when a Debug LandSandBoat build batched entity updates ~1.4 s apart. With the Release server's
        /// 0.4 s updates it rarely decides anything: Core ends a move after <c>WorldEntity.StopTimeoutSeconds</c> of silence
        /// (0.9 s), which clears the speed once playback arrives (#359).
        /// </summary>
        public static int RemoteEntityIdleTimeoutMs { get; set; } = 1750;

        /// <summary>
        /// How long (in milliseconds) a remote entity still flagged as moving keeps its locomotion animation after its
        /// render position reaches the latest server position.
        /// </summary>
        public static int RemoteArrivalGraceMs { get; set; } = 300;

        /// <summary>
        /// Classifies an entity's current animation category.
        /// isEngaged should reflect CombatState.IsEngaged for the local player; for any other
        /// entity, callers should pass whether it currently has a claim (entity.ClaimServerId != 0)
        /// or active combat stance.
        /// </summary>
        public static AnimationCategory Classify(WorldEntity entity, bool isEngaged, bool isLocalPlayer = false, DateTime? utcNow = null)
        {
            ArgumentNullException.ThrowIfNull(entity);

            if (entity.Hpp == 0 || entity.AnimationState == 3)
            {
                return AnimationCategory.Death;
            }

            // An event (cutscene) moving the entity: the script's walk speed decides, not the server's movement.
            if (entity.EventPose is { } pose)
            {
                if (pose.Speed <= 0f) return AnimationCategory.Idle;
                return pose.Speed <= EventPose.WalkSpeedLimit ? AnimationCategory.Walk : AnimationCategory.Run;
            }

            DateTime now = utcNow ?? DateTime.UtcNow;
            bool isRemotePlayer = !isLocalPlayer && entity.Type == EntityType.Player;
            bool isTimedOut = !isLocalPlayer && entity.LastPositionChangeUtc != DateTime.MinValue && (now - entity.LastPositionChangeUtc).TotalMilliseconds >= RemoteEntityIdleTimeoutMs;
            bool isPhysicallyMoving = !isLocalPlayer && (entity.HasMotionTimeline
                ? entity.IsTranslating
                : Vector3.Distance(entity.Position, entity.TargetPosition) > 0.05f);

            bool isMoving;
            if (isLocalPlayer)
            {
                isMoving = entity.Speed > 0;
            }
            else
            {
                // Remote entities animate while their render position is travelling. The server often sends no separate
                // "stopped" update, so an entity still flagged as moving (a moving LastMovTime for players, Speed > 0 otherwise)
                // only keeps its locomotion pose for a short grace after arriving, to bridge a slightly late next update
                // without running in place.
                bool flaggedMoving = isRemotePlayer ? (S2C_0x00D_CharPc.IsMovingMovTime(entity.LastMovTime) || entity.Speed > 0) : entity.Speed > 0;
                if (entity.LastPositionChangeUtc == DateTime.MinValue && entity.ArrivedUtc == DateTime.MinValue)
                {
                    // Never observed moving: trust the flags alone.
                    isMoving = isPhysicallyMoving || flaggedMoving;
                }
                else
                {
                    // With a motion timeline the grace runs only from when playback actually stopped travelling; a packet that
                    // has arrived but not yet been played must not start a run in place.
                    DateTime arrived = entity.HasMotionTimeline
                        ? entity.ArrivedUtc
                        : (entity.ArrivedUtc > entity.LastPositionChangeUtc ? entity.ArrivedUtc : entity.LastPositionChangeUtc);
                    bool withinGrace = arrived != DateTime.MinValue && (now - arrived).TotalMilliseconds < RemoteArrivalGraceMs;
                    isMoving = isPhysicallyMoving || (flaggedMoving && withinGrace && !isTimedOut);
                }
            }

            if (isMoving)
            {
                // Unified speed-based walk/run threshold for all entities (PCs, NPCs, Monsters): at or below half the
                // base speed is a walk, falling back to the typical retail base run value (50 => 5.0 yalms/sec) when
                // SpeedBase is unset (e.g. NPCs/monsters that don't transmit it). The player's own walk, a third of the run
                // (PlayerLocomotionController.WalkFraction), is under it only while the run stays below 1.5 times the base
                // speed; above that retail plays the run cycle at walking pace too (#1104: walking at !speed 74 played the
                // walk, at 76 and 80 the run).
                int effectiveBase = entity.SpeedBase > 0 ? entity.SpeedBase : 50;
                int walkThreshold = Math.Max(1, effectiveBase / 2);
                // The local player moves mounted at twice the server's speed (#87): a mounted walk is not a run.
                if (isLocalPlayer && entity.Mount.IsMounted) walkThreshold *= MountAppearance.ServerSpeedFactor;
                int effectiveSpeed = (entity.Speed == 0 && isRemotePlayer && S2C_0x00D_CharPc.IsMovingMovTime(entity.LastMovTime))
                    ? (entity.LocomotionDirection == LocomotionDirection.Backward ? walkThreshold : effectiveBase)
                    : entity.Speed;
                bool isWalking = effectiveSpeed <= walkThreshold;

                if (entity.Type == EntityType.Player)
                {
                    if (isEngaged)
                    {
                        return entity.LocomotionDirection switch
                        {
                            LocomotionDirection.Backward => AnimationCategory.CombatMoveBackward,
                            LocomotionDirection.Left => AnimationCategory.CombatMoveLeft,
                            LocomotionDirection.Right => AnimationCategory.CombatMoveRight,
                            _ => isWalking ? AnimationCategory.CombatWalk : AnimationCategory.CombatRun
                        };
                    }

                    return entity.LocomotionDirection switch
                    {
                        LocomotionDirection.Backward => AnimationCategory.MoveBackward,
                        LocomotionDirection.Left => AnimationCategory.MoveLeft,
                        LocomotionDirection.Right => AnimationCategory.MoveRight,
                        _ => isWalking ? AnimationCategory.Walk : AnimationCategory.Run
                    };
                }

                // In retail FFXI, roaming monsters and patrolling NPCs walk unless actively engaged/chasing in combat
                // or under a high-speed / flee effect.
                if (!isEngaged && entity.Speed <= effectiveBase)
                {
                    return AnimationCategory.Walk;
                }

                return isWalking ? AnimationCategory.Walk : AnimationCategory.Run;
            }

            // Resting (/heal, status 33) or sitting (/sit, status 47) while standing still (#343). Movement comes first: the
            // player's own /heal-off goes out when they move, and the status follows a moment later. A crafter stands through
            // the start and end of its synthesis status (#1158).
            if (RestPosture.CategoryFor(entity.AnimationState) is { } seated
                && !(entity.AnimationState == RestPosture.StatusSynthesis && entity.StandsThroughSynthesis))
            {
                return seated;
            }

            if (isEngaged)
            {
                return AnimationCategory.Combat;
            }

            return AnimationCategory.Idle;
        }
    }
}

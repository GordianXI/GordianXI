// src/Gordian.Engine/Animation/HeadLook.cs
using System;
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// The head look of an event (<see cref="Gordian.Core.World.EventLook"/>, opcodes 0x1E / 0x4A / 0x79): the entity's head turns
    /// toward the entity it looks at while its body keeps its heading, as the maintainer's retail recording of the Southern
    /// San d'Oria intro shows (Ceraule's head turns to the player as they walk up, 2026-10-01). The head is the joint of
    /// skeleton reference 5: on every race skeleton and the fixed NPC models checked (Curilla 69, Trion 64) it is the joint
    /// the face mesh is bound to (Hume male 52, Hume female 30, Elvaan male 30, Elvaan female 57, Tarutaru 7, Mithra and
    /// Galka 40), with reference 3 the neck below it. The head turns and tilts toward a point on the target's skeleton: the
    /// reference the look's speech frame names (<see cref="LookReference"/>, #555), by default the one in front of its face.
    /// The maintainer's retail recording of the Windurst Waters intro as a Galka shows Ajido-Marujido and Apururu looking up
    /// at the player (2026-10-02). How far round a target is followed depends on the look: the server's face target within
    /// <see cref="FaceTargetFollowRange"/> (90 degrees, the turn held at <see cref="MaxYaw"/>; #1020, retail on LandSandBoat),
    /// an event look within <see cref="EventFollowRange"/> (45 degrees, #402). Past it the head looks straight ahead.
    /// How fast retail turns and tilts the head is not measured. 0x79 sub 2 holds the head on a
    /// fixed axis instead (<see cref="AxisAngles"/>, #188).
    /// </summary>
    public static class HeadLook
    {
        /// <summary>The skeleton reference whose joint is the head.</summary>
        public const int HeadReference = 5;

        /// <summary>
        /// The largest turn of the head from the body's heading: 45 degrees (#402). A face target further round, up to
        /// <see cref="FaceTargetFollowRange"/>, holds the head at this turn (#1020).
        /// </summary>
        public const float MaxYaw = MathF.PI / 4f;

        /// <summary>
        /// How far round from the body's heading the server's face target is still followed: 90 degrees. Past it the head
        /// looks straight ahead. Retail client against LandSandBoat, West Sarutabaruta, 2026-12-11 (#1020): an Elvaan female player targeting a
        /// player 3 yalms away, filmed face-on by a posed camera in another retail client and on her own, turns her head to
        /// its limit with the target at 60, 85 and 88 degrees either side, and looks straight ahead at 92, 95, 100 to 180
        /// degrees, whichever way the head was turned before.
        /// </summary>
        public const float FaceTargetFollowRange = MathF.PI / 2f;

        /// <summary>
        /// How far round from the body's heading an event look (0x1E / 0x4A / 0x79) is still followed: the turn limit itself,
        /// 45 degrees, so a target further round leaves the head straight ahead (#402, the maintainer's estimate). Not the
        /// face target's rule: in Northern San d'Oria event 37 retail looks hard down at the player's own hand, 96 degrees
        /// round from a Hume male's head joint, where a face target that close below barely tilts (#1020 review, retail on
        /// LandSandBoat, 2026-12-12). How retail limits event looks is not measured.
        /// </summary>
        public const float EventFollowRange = MaxYaw;

        /// <summary>
        /// The largest tilt of the head up or down toward the point looked at (40 degrees; not measured). 45 degrees looked
        /// a little unnatural at its highest in the in-game test (#402, round 1, 2026-10-21: a Tarutaru NPC looking up at a
        /// Galka), so it is 5 degrees lower. The maintainer's
        /// retail recording of the Windurst Waters intro as a Galka (2026-10-02, 2:04) shows Ajido-Marujido tilting his head
        /// well back to look up at the player's face from about a yalm and a half away.
        /// </summary>
        public const float MaxPitch = 40f * MathF.PI / 180f;

        /// <summary>How fast the head eases toward its angle (per second, exponential; the viewport's turn ease uses 8).</summary>
        public const float EaseRate = 8f;

        /// <summary>
        /// The skeleton reference of the target that a look aims at when the event names no other: lookatone's speech frame 6
        /// (0x1E, 0x4A and 0x79 sub 0, XiEvents), also used for the server's face target. On the race skeletons it hangs just
        /// in front of the face (Hume male: head joint 52 plus (0.05, -0.12, 0), 1.66 yalms up; the same on Elvaan male).
        /// </summary>
        public const int DefaultLookReference = 6;

        /// <summary>
        /// The skeleton reference of <paramref name="target"/> that a look with speech frame <paramref name="speechFrame"/>
        /// aims at (retail <c>NpcSpeechFrame</c>), or -1 when the target has neither that reference nor
        /// <see cref="DefaultLookReference"/>. <b>Beyond XiEvents</b>, which only stores the value: in the retail client against
        /// LandSandBoat, Rabao event 155 (NPC 0x010F7060 looking at a Hume male player; the value overwritten at the event's
        /// menu close-up, 2026-11-28, #555) aims the head at the player's reference of that index: 6 the face, 12 / 2 a little
        /// and 0.34 yalm above it (level, slightly up), 10 / 11 the hands, 8 a foot, 0 the root, 25 the ground 2 yalms in front
        /// (steepest down), and the unused reference 60 the root as well. The script itself gives 6, then 10 for 61 frames,
        /// then 6. A value past the skeleton's references (65535, i.e. -1, while the look is still set) broke the NPC's pose
        /// in retail until the event ended; here it falls back to <see cref="DefaultLookReference"/>.
        /// </summary>
        public static int LookReference(Skeleton target, int speechFrame)
        {
            if (IsReference(target, speechFrame)) return speechFrame;
            return IsReference(target, DefaultLookReference) ? DefaultLookReference : -1;
        }

        /// <summary>Whether <paramref name="skeleton"/> has reference <paramref name="reference"/> on one of its joints.</summary>
        private static bool IsReference(Skeleton skeleton, int reference) =>
            reference >= 0 && reference < skeleton.References.Count && skeleton.References[reference].Index < skeleton.Count;

        /// <summary>The head joint of a skeleton, or -1 when it has no head reference.</summary>
        public static int HeadJoint(Skeleton skeleton) =>
            IsReference(skeleton, HeadReference) ? skeleton.References[HeadReference].Index : -1;

        /// <summary>
        /// The point (model space) a look with speech frame <paramref name="speechFrame"/> aims at on a target posed as
        /// <paramref name="pose"/>: its reference <see cref="LookReference"/> names, or null when it has none. Looking at itself
        /// (<paramref name="self"/>), a point on its own head (6 in front of the face, 2 or 12 above it) is null too, and the
        /// head stays ahead: aimed from the head joint, such a point sits almost straight above or in front of it, and the
        /// tilt would hold at <see cref="MaxPitch"/> for the whole look (#555 review). PROVISIONAL: the retail self-looks
        /// checked all name a hand (10); what retail's head does for one on the head is not seen. A self-look at a hand is
        /// followed like any look, so a hand hanging at the side (about 90 degrees off the facing) is past
        /// <see cref="EventFollowRange"/> and the head stays ahead until the motion brings the hand forward. PROVISIONAL: in
        /// Northern San d'Oria event 37 retail looks hard down at a Hume male player's hand (#1020 review, 2026-12-12).
        /// </summary>
        public static Vector3? LookPoint(Skeleton skeleton, in SkeletonPoseEvaluator.EvaluatedPose pose, int speechFrame, bool self = false)
        {
            int reference = LookReference(skeleton, speechFrame);
            if (reference < 0) return null;
            int head = HeadJoint(skeleton);
            if (self && head >= 0 && IsBelow(skeleton, skeleton.References[reference].Index, head)) return null;
            return Skeleton.ResolveJointReference(skeleton, pose.Translations, pose.Rotations, pose.Scales, reference);
        }

        /// <summary>
        /// The head's turn (x, radians in the heading convention of <see cref="Gordian.Core.World.WorldEntity.HeadingOf"/>) and
        /// tilt (y, positive = up) for a head at <paramref name="head"/> looking at <paramref name="point"/>, both in display
        /// space (Y up; display X is the server's -x, display Z its z), clamped as <see cref="TryTargetYaw"/> and
        /// <see cref="TargetPitch"/> clamp them. False when the point is further round than <paramref name="followRange"/>
        /// (<see cref="FaceTargetFollowRange"/> or <see cref="EventFollowRange"/>).
        /// </summary>
        public static bool TryLookAngles(float heading, Vector3 head, Vector3 point, float followRange, out Vector2 angles)
        {
            angles = Vector2.Zero;
            if (!TryTargetYaw(heading, new Vector3(-head.X, -head.Y, head.Z), new Vector3(-point.X, -point.Y, point.Z), followRange, out float yaw)) return false;
            float distance = new Vector2(point.X - head.X, point.Z - head.Z).Length();
            angles = new Vector2(yaw, TargetPitch(head.Y, point.Y, distance));
            return true;
        }

        /// <summary>
        /// The head's turn (radians, in the heading convention of <see cref="Gordian.Core.World.WorldEntity.HeadingOf"/>) for an entity
        /// at <paramref name="from"/> with body heading <paramref name="heading"/> looking at <paramref name="to"/>, held at
        /// <see cref="MaxYaw"/> either way. False when the target is more than <paramref name="followRange"/> round from the
        /// body's heading: the head then looks straight ahead, turning back at the usual ease rather than snapping.
        /// Positions use the internal axes (X, Y = height, Z).
        /// </summary>
        public static bool TryTargetYaw(float heading, Vector3 from, Vector3 to, float followRange, out float yaw)
        {
            yaw = 0f;
            float dx = to.X - from.X, dz = to.Z - from.Z;
            if (dx * dx + dz * dz < 1e-6f) return true;
            float delta = WorldEntity.HeadingOf(dx, dz) - heading;
            delta -= MathF.Tau * MathF.Round(delta / MathF.Tau);
            if (MathF.Abs(delta) > followRange) return false;
            yaw = Math.Clamp(delta, -MaxYaw, MaxYaw);
            return true;
        }

        /// <summary>
        /// The head's tilt (radians, positive = up) for a head at height <paramref name="fromHeight"/> looking at a point at
        /// <paramref name="toHeight"/> <paramref name="horizontalDistance"/> away, clamped to <see cref="MaxPitch"/>.
        /// </summary>
        public static float TargetPitch(float fromHeight, float toHeight, float horizontalDistance)
        {
            float rise = toHeight - fromHeight;
            if (MathF.Abs(rise) < 1e-4f) return 0f;
            return Math.Clamp(MathF.Atan2(rise, Math.Max(horizontalDistance, 0.05f)), -MaxPitch, MaxPitch);
        }

        /// <summary>The event angle unit: 4096 steps to a turn, as the event headings use (0x37, 0x39).</summary>
        public const float RadiansPerStep = MathF.Tau / 4096f;

        /// <summary>
        /// The head turn speed of a fixed look axis when the event set none (0x59 sub 2 / 3), in steps per second (provisional).
        /// The maintainer's retail recording of Port Jeuno event 324 (Abyssea "A Journey Begins", 2026-10-02) holds the
        /// player's axis (0, 1024) for 2 s in a shot from behind, and the head barely moves in that time: a few degrees, not the
        /// quarter turn the value names. 50 steps per second (4.4 degrees) fits that; the scripts that set a speed use 20 to
        /// 1500, mostly 100 to 250.
        /// </summary>
        public const int DefaultAxisTurnSpeed = 50;

        /// <summary>
        /// The head turn (x) and tilt (y, positive = up) of a fixed look axis (0x79 sub 2), clamped like a look at a target.
        /// Provisional reading (#188): <c>LookAxisX</c> turns and <c>LookAxisY</c> tilts, 4096 steps to a turn. In Port Jeuno
        /// event 324 the player holds (0, 1024) right before the "pink flash of light in the sky" appears above them, and the
        /// retail shot from behind shows no sideways turn; the sign of the turn is not known.
        /// </summary>
        public static Vector2 AxisAngles(LookAxis axis) => new(
            Math.Clamp(axis.X * RadiansPerStep, -MaxYaw, MaxYaw),
            Math.Clamp(axis.Y * RadiansPerStep, -MaxPitch, MaxPitch));

        /// <summary>
        /// Moves the current turn and tilt toward <paramref name="target"/> at the event's head turn speed (steps per second,
        /// provisional; 0 = <see cref="DefaultAxisTurnSpeed"/>), at a constant rate rather than the target look's ease.
        /// </summary>
        public static Vector2 AxisStep(Vector2 current, Vector2 target, int speed, float deltaSeconds)
        {
            float step = (speed > 0 ? speed : DefaultAxisTurnSpeed) * RadiansPerStep * Math.Max(0f, deltaSeconds);
            return new Vector2(StepToward(current.X, target.X, step), StepToward(current.Y, target.Y, step));
        }

        private static float StepToward(float current, float target, float step) =>
            MathF.Abs(target - current) <= step ? target : current + MathF.CopySign(step, target - current);

        /// <summary>Eases the current turn toward <paramref name="target"/> over <paramref name="deltaSeconds"/>.</summary>
        public static float Ease(float current, float target, float deltaSeconds) =>
            current + (target - current) * (1f - MathF.Exp(-EaseRate * Math.Max(0f, deltaSeconds)));

        /// <summary>
        /// The model-space rotation of a turn by <paramref name="yaw"/>. Models are authored Y-down and drawn through a
        /// half turn about X (the renderer's <c>EntityRotMatrix</c>, diag(1, -1, -1)) and then the heading rotation
        /// RotY(-heading - π), so turning the body by yaw is RotY(-yaw) in display space, which is RotY(+yaw) in model space.
        /// </summary>
        public static Quaternion ModelRotation(float yaw) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        /// <summary>
        /// The model-space rotation of a turn by <paramref name="yaw"/> and a tilt by <paramref name="pitch"/> (positive =
        /// up). The model faces +X with Y down, so tilting up turns +X toward -Y: RotZ(-pitch), taken in the turned frame.
        /// </summary>
        public static Quaternion ModelRotation(float yaw, float pitch) =>
            ModelRotation(yaw) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -pitch);

        /// <summary>
        /// Turns the head joint and every joint below it (face, hair, helmet) by <paramref name="yaw"/> and tilts them by
        /// <paramref name="pitch"/> about the head joint, in place, on a pose already evaluated in model space.
        /// </summary>
        public static void Apply(Skeleton skeleton, in SkeletonPoseEvaluator.EvaluatedPose pose, int head, float yaw, float pitch = 0f)
        {
            int n = Math.Min(skeleton.Count, pose.Rotations.Length);
            if (head < 0 || head >= n || (MathF.Abs(yaw) < 1e-4f && MathF.Abs(pitch) < 1e-4f)) return;
            var turn = ModelRotation(yaw, pitch);
            Vector3 pivot = pose.Translations[head];
            for (int j = 0; j < n; j++)
            {
                if (!IsBelow(skeleton, j, head)) continue;
                pose.Translations[j] = pivot + Vector3.Transform(pose.Translations[j] - pivot, turn);
                pose.Rotations[j] = Quaternion.Normalize(turn * pose.Rotations[j]);
            }
        }

        /// <summary>Whether <paramref name="joint"/> is <paramref name="ancestor"/> or below it.</summary>
        private static bool IsBelow(Skeleton skeleton, int joint, int ancestor)
        {
            for (int guard = 0; joint >= 0 && joint < skeleton.Count && guard < skeleton.Count; guard++)
            {
                if (joint == ancestor) return true;
                joint = skeleton.Joints[joint].Parent;
            }
            return false;
        }
    }
}

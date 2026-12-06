// src/Gordian.Core/Resources/Models/Skeleton.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Graphics;

namespace Gordian.Core.Resources.Models
{
    /// <summary>
    /// Represents an individual bone or joint within an FFXI skeleton hierarchy.
    /// Skeleton and joint hierarchy structures referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
    /// </summary>
    public sealed class SkeletonJoint
    {
        public int Parent { get; }
        public Quaternion Rotation { get; }
        public Vector3 Translation { get; }

        public SkeletonJoint(int parent, Quaternion rotation, Vector3 translation)
        {
            Parent = parent;
            Rotation = rotation;
            Translation = translation;
        }

        public override string ToString() => $"Joint (Parent: {Parent}, Trans: {Translation}, Rot: {Rotation})";
    }

    /// <summary>
    /// Named attachment reference point into the skeleton (e.g., weapon grips, hands, head).
    /// </summary>
    public readonly record struct JointReference(ushort Index, Vector3 Offset);

    /// <summary>
    /// A box a skeleton section carries after its references (raw DAT axes, Y down), in model units.
    /// </summary>
    public readonly record struct SkeletonBox(Vector3 Min, Vector3 Max)
    {
        /// <summary>The box's extent along X.</summary>
        public float Width => Max.X - Min.X;

        /// <summary>The box's extent along Y.</summary>
        public float Height => Max.Y - Min.Y;
    }

    /// <summary>
    /// Complete skeletal structure containing joint nodes and socket references.
    /// </summary>
    public sealed class Skeleton
    {
        public IReadOnlyList<SkeletonJoint> Joints { get; }
        public IReadOnlyList<JointReference> References { get; }

        /// <summary>
        /// The boxes after the references (<see cref="SkeletonDecoder"/>), the first the body's: Hume male 1.4 wide and 1.9
        /// tall, Tarutaru 0.8 x 1.04, Galka 2 x 2.5, the geomancy models' <c>toum</c> 8 x 2 (read 2026-12-05, #813). The
        /// first sizes the particles of a generator scaled by its actor (<c>ActorEffectScale</c>).
        /// </summary>
        public IReadOnlyList<SkeletonBox> Boxes { get; }

        public Skeleton(IReadOnlyList<SkeletonJoint> joints, IReadOnlyList<JointReference>? references = null, IReadOnlyList<SkeletonBox>? boxes = null)
        {
            Joints = joints ?? Array.Empty<SkeletonJoint>();
            References = references ?? Array.Empty<JointReference>();
            Boxes = boxes ?? Array.Empty<SkeletonBox>();
            BodyReach = ComputeBodyReach(this);
        }

        public int Count => Joints.Count;

        /// <summary>
        /// The skeleton reference that marks the edge of the body for the bump between characters (#470): reference 44, the
        /// 45th after the joints. On almost every model it hangs on joint 0 at (0, 0, -L); Elvaan male's hangs on joint 52.
        /// Retail measurement (#470, 2026-11-28, the retail client against LandSandBoat): the stop between two characters is
        /// 0.8 times the sum of each one's <see cref="BodyReach"/> times its size scale, over 27 walk-ins. **Beyond
        /// xi-model-viewer**, which lists the references but names none of them.
        /// </summary>
        public const int BodyReferenceIndex = 44;

        /// <summary>
        /// How far reference <see cref="BodyReferenceIndex"/> lies from the model origin across the ground (X and Z, yalms)
        /// in bind pose, joint translations and rotations included (#470): Fafnir 4.0, Behemoth 6.028 (joint 0 at z -1.028),
        /// Adamantoise 4.2, Hume 0.4, Elvaan male 0.399, Ultima 0. Null when the skeleton has no such reference.
        /// </summary>
        public float? BodyReach { get; }

        /// <summary>
        /// The body's centre: reference 21, which hangs on joint 0 straight up at chest height (bind pose: Hume male 1.24,
        /// Tarutaru male 0.65, Galka 1.50, Fafnir (model 783) 3.0, the Macro Test dummy (431) 0.90; read 2026-11-29, #699).
        /// The most used target reference of the action effects (7,054 of the target-side generators of <c>ROM/0/0</c>
        /// and the presentation files 2800-5199). <b>Beyond xi-model-viewer.</b>
        /// </summary>
        public const int CentreReferenceIndex = 21;

        /// <summary>
        /// The hit point: reference 49, which every skeleton leaves empty (joint 0, no offset; references 46-56 of the Hume
        /// male skeleton are all zero), so the client fills it at run time. The hit sparks ride it (<c>hit1</c>,
        /// <c>hit2</c>, <c>hi29</c>... on the target, #699), as do 1,276 target-side generators of the presentation files.
        /// <see cref="ResolveHitPoint"/> places it. Read from the retail client (2026-11-29, Fafnir and a Hume male hitting
        /// each other in West Ronfaure): a hit on the Hume sparks at its chest, a hit on Fafnir low on Fafnir's flank next
        /// to the Hume. <b>Beyond xi-model-viewer.</b>
        /// </summary>
        public const int HitPointReferenceIndex = 49;

        /// <summary>
        /// Reference 50, empty like <see cref="HitPointReferenceIndex"/> and placed with it (#718): the hit effects' lead
        /// generators ride it (<c>hit2</c>'s <c>g023</c>, <c>hi12</c>'s <c>g124</c>, <c>hi29</c>'s <c>g297</c>,
        /// <c>hit6</c>, <c>hit8</c>, <c>hi15</c>... on the target), as do the spikes <c>sb00</c>-<c>sb09</c> on the
        /// spiked actor, aimed at the attacker's reference 49, and about 600 target-side generators of weapon skills and
        /// other presentations (Hume male Spirits Within, Wasp Sting, Viper Bite, the Final Heaven family), which set
        /// their reference 50 generators beside reference 49 ones at the same offsets. Read from the retail client (LSB, West Ronfaure, 2026-11-30, Fafnir hitting a Hume
        /// female, 30 fps): <c>hit2</c>'s orange dots (<c>g023</c>, one frame before the flash) appear at her chest on
        /// Fafnir's side and spread from there, where the flash at reference 49 follows. The weapon skills agree: Wasp Sting's,
        /// Viper Bite's and Spirits Within's generators at 49 and 50 sit at Fafnir's foreleg on the Hume's side in both
        /// clients (LSB, 2026-12-01, #731). Reference 48, empty too, needs
        /// nothing: as data it is joint 0, the carrier's feet, and the area spells that ride it (Curaga's star 2.5 above
        /// it) draw there in retail as well. <b>Beyond xi-model-viewer.</b>
        /// </summary>
        public const int HitEffectReferenceIndex = 50;

        /// <summary>Whether reference <paramref name="referenceIndex"/> is placed at the hit point (<see cref="ResolveHitPoint(Skeleton?, ReadOnlySpan{Vector3}, ReadOnlySpan{Quaternion}, ReadOnlySpan{Vector3}, Vector3, float?)"/>).</summary>
        public static bool IsHitPoint(int referenceIndex) => referenceIndex is HitPointReferenceIndex or HitEffectReferenceIndex;

        /// <summary>
        /// Where <see cref="HitPointReferenceIndex"/> lies on a posed carrier, in its model space: on the edge of its body
        /// (<see cref="BodyReach"/>) toward the other actor, at the lower of the two bodies' centres
        /// (<see cref="CentreReferenceIndex"/>), so a small attacker's hit sparks low on a large target and a large
        /// attacker's at a small target's chest. PROVISIONAL: the rule fits the two retail views (#699); retail's own rule
        /// is not known.
        /// </summary>
        /// <param name="carrier">The skeleton of the actor the effect rides.</param>
        /// <param name="translations">Its posed joint translations.</param>
        /// <param name="rotations">Its posed joint rotations.</param>
        /// <param name="scales">Its posed joint scales.</param>
        /// <param name="other">The other actor's origin in the carrier's model space (the carrier's origin when alone).</param>
        /// <param name="otherCentreHeight">The other actor's centre height in the carrier's model units; null when unknown.</param>
        public static Vector3 ResolveHitPoint(Skeleton? carrier, ReadOnlySpan<Vector3> translations, ReadOnlySpan<Quaternion> rotations,
            ReadOnlySpan<Vector3> scales, Vector3 other, float? otherCentreHeight)
        {
            float height = -ResolveJointReference(carrier, translations, rotations, scales, CentreReferenceIndex).Y;
            if (otherCentreHeight is > 0f and var h && (height <= 0f || h < height)) height = h;
            var across = new Vector2(other.X, other.Z);
            // Model space faces -Z (reference 44, the body's front edge, is at (0, 0, -L)).
            var direction = across.LengthSquared() > 1e-6f ? Vector2.Normalize(across) : new Vector2(0f, -1f);
            float reach = carrier?.BodyReach ?? 0f;
            return new Vector3(direction.X * reach, -MathF.Max(height, 0f), direction.Y * reach);
        }

        /// <summary>
        /// <see cref="ResolveHitPoint(Skeleton?, ReadOnlySpan{Vector3}, ReadOnlySpan{Quaternion}, ReadOnlySpan{Vector3}, Vector3, float?)"/>
        /// for two posed actors: <paramref name="otherToCarrier"/> takes the other actor's model space into the carrier's
        /// (both placements, sizes and headings included), which gives its origin and its centre's height there.
        /// </summary>
        /// <param name="carrier">The skeleton of the actor the effect rides.</param>
        /// <param name="carrierPose">Its pose.</param>
        /// <param name="otherToCarrier">The other actor's model space to the carrier's.</param>
        /// <param name="other">The other actor's skeleton; null when unknown (its centre then does not count).</param>
        /// <param name="otherPose">Its pose.</param>
        public static Vector3 ResolveHitPoint(Skeleton? carrier, in SkeletonPoseEvaluator.EvaluatedPose carrierPose, Matrix4x4 otherToCarrier,
            Skeleton? other, in SkeletonPoseEvaluator.EvaluatedPose otherPose)
        {
            Vector3 origin = Vector3.Transform(Vector3.Zero, otherToCarrier);
            float? centre = null;
            if (other != null)
            {
                Vector3 point = ResolveJointReference(other, otherPose.Translations, otherPose.Rotations, otherPose.Scales, CentreReferenceIndex);
                centre = origin.Y - Vector3.Transform(point, otherToCarrier).Y;
            }
            return ResolveHitPoint(carrier, carrierPose.Translations, carrierPose.Rotations, carrierPose.Scales, origin, centre);
        }

        /// <summary>The bind-pose reach of reference <see cref="BodyReferenceIndex"/>, or null without one.</summary>
        private static float? ComputeBodyReach(Skeleton skeleton)
        {
            if (skeleton.References.Count <= BodyReferenceIndex || skeleton.Joints.Count == 0) return null;
            var pose = SkeletonPoseEvaluator.ComputeBindPose(skeleton);
            var point = ResolveJointReference(skeleton, pose.Translations, pose.Rotations, pose.Scales, BodyReferenceIndex);
            return MathF.Sqrt((point.X * point.X) + (point.Z * point.Z));
        }

        /// <summary>
        /// Position of skeleton joint reference <paramref name="referenceIndex"/> in model space for a posed skeleton:
        /// the reference's joint plus its offset (scaled and turned by the joint). Returns the model origin when the
        /// skeleton has no such reference or the pose lacks the joint.
        /// </summary>
        public static Vector3 ResolveJointReference(
            Skeleton? skeleton,
            ReadOnlySpan<Vector3> translations,
            ReadOnlySpan<Quaternion> rotations,
            ReadOnlySpan<Vector3> scales,
            int referenceIndex)
        {
            if (skeleton == null || referenceIndex < 0 || referenceIndex >= skeleton.References.Count) return Vector3.Zero;
            var reference = skeleton.References[referenceIndex];
            int joint = reference.Index;
            if (joint >= translations.Length) return Vector3.Zero;
            Vector3 offset = reference.Offset * (joint < scales.Length ? scales[joint] : Vector3.One);
            if (joint < rotations.Length) offset = Vector3.Transform(offset, rotations[joint]);
            return translations[joint] + offset;
        }

        /// <summary>
        /// The model-space rotation of the joint skeleton reference <paramref name="referenceIndex"/> hangs on, for a posed
        /// skeleton: what a generator held in the hand turns with (attach type SourceActorWeapon, as xi-model-viewer
        /// <c>ui/js/particle/runtime.js</c> reads the grip's position and orientation). Identity when there is no such reference.
        /// </summary>
        public static Quaternion ResolveJointReferenceRotation(Skeleton? skeleton, ReadOnlySpan<Quaternion> rotations, int referenceIndex)
        {
            if (skeleton == null || referenceIndex < 0 || referenceIndex >= skeleton.References.Count) return Quaternion.Identity;
            int joint = skeleton.References[referenceIndex].Index;
            return joint < rotations.Length ? rotations[joint] : Quaternion.Identity;
        }
    }
}

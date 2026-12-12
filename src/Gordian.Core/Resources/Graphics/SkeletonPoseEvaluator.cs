// src/Gordian.Core/Resources/Graphics/SkeletonPoseEvaluator.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Evaluates skeletal joint hierarchies into bind-pose world transforms and CPU-skins
    /// SkeletonMeshGroup geometry into renderable MeshGroup batches.
    /// Clean-room implementation referencing FFXI skinning specifications in xi-model-viewer (https://github.com/vekien/xi-model-viewer) and xim.
    /// </summary>
    public static class SkeletonPoseEvaluator
    {
        public readonly struct EvaluatedPose
        {
            public Quaternion[] Rotations { get; }
            public Vector3[] Translations { get; }
            public Vector3[] Scales { get; }

            public EvaluatedPose(Quaternion[] rotations, Vector3[] translations, Vector3[]? scales = null)
            {
                Rotations = rotations;
                Translations = translations;
                Scales = scales ?? Array.Empty<Vector3>();
            }
        }

        /// <summary>
        /// Arrays a pose is evaluated into and reused from frame to frame (#724), so posing an animated character allocates
        /// nothing per frame. A pose evaluated into a buffer wraps its arrays and is overwritten by the next evaluation into it:
        /// keep one buffer per character (and per pose a frame needs at once), and read the pose before evaluating again.
        /// </summary>
        public sealed class PoseBuffer
        {
            public Quaternion[] Rotations { get; private set; } = Array.Empty<Quaternion>();
            public Vector3[] Translations { get; private set; } = Array.Empty<Vector3>();
            public Vector3[] Scales { get; private set; } = Array.Empty<Vector3>();

            /// <summary>The pose last written to the buffer.</summary>
            public EvaluatedPose Pose => new(Rotations, Translations, Scales);

            /// <summary>Sizes the arrays to exactly <paramref name="joints"/> (readers take the joint count from their length).</summary>
            public void EnsureSize(int joints)
            {
                if (Rotations.Length == joints) return;
                Rotations = new Quaternion[joints];
                Translations = new Vector3[joints];
                Scales = new Vector3[joints];
            }
        }

        /// <summary>
        /// A single-frame pose blended over whatever the clips produce, per joint in local space (rotation only): the
        /// transient hit flinch toward the model's damage pose (<c>dfm</c> / <c>dbm</c>) or the guard / parry pose flash.
        /// With a <paramref name="Reference"/> pose the overlay is additive: each joint turns by the pose's offset from the
        /// reference (<c>dfm</c> against the neutral <c>dfi</c>), scaled by the weight, on top of the playing clip. Without one
        /// the joint blends toward the pose itself.
        /// </summary>
        /// <param name="Clip">The pose clip; sampled at time 0.</param>
        /// <param name="Weight">0 = no effect, 1 = the full pose (or the full offset).</param>
        /// <param name="JointMask">Joints the overlay may move (true), or null for every joint the clip has a track for.</param>
        /// <param name="Reference">The neutral pose the offset is measured from, or null for an absolute blend.</param>
        /// <param name="Translations">An absolute blend also moves each joint's local translation toward the pose's (a whole-body
        /// pose that crouches, the PC guard / block / parry lunge, #546 round 6); otherwise only rotations are blended.</param>
        public readonly record struct PoseOverlay(AnimationClip Clip, float Weight, bool[]? JointMask = null, AnimationClip? Reference = null,
            bool Translations = false);

        /// <summary>
        /// Computes bind-pose world rotation and translation for each joint in the skeleton hierarchy.
        /// Optionally accepts parentOverrides mapping jointIndex -> replacementParentJointIndex (e.g. for re-parenting weapon grip joints to hands).
        /// </summary>
        public static EvaluatedPose ComputeBindPose(Skeleton skeleton, IReadOnlyDictionary<int, int>? parentOverrides = null)
        {
            return EvaluatePose(skeleton, null, 0f, false, parentOverrides);
        }

        /// <summary>
        /// Determines whether an animation clip represents an entity at rest (idle, stand, locomotion).
        /// Matches FFXI / xi-model-viewer protocol: idl, std, wlk, run, mvb, mvl, mvr.
        /// When at rest, weapon mount sockets remain driven by their authored idle tracks on the waist/back
        /// instead of being overridden into combat hand grips.
        /// Reference: xi-model-viewer (https://github.com/vekien/xi-model-viewer) pose.js.
        /// </summary>
        public static bool IsRestingClip(AnimationClip? clip)
        {
            return clip != null && IsRestingClipName(clip.Name);
        }

        /// <summary>
        /// Determines whether a clip name belongs to the resting category (ignoring numeric body-region suffixes like idl0, idl1, wlk0, etc.).
        /// </summary>
        public static bool IsRestingClipName(string? name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            int len = name.Length;
            while (len > 0 && char.IsAsciiDigit(name[len - 1])) len--;
            var prefix = name.AsSpan(0, len);
            return prefix.Equals("idl", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("std", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("wlk", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("run", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("mvb", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("mvl", StringComparison.OrdinalIgnoreCase) ||
                   prefix.Equals("mvr", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Evaluates world rotation/translation/scale for each joint at a given clip playback time.
        /// When a clip is active, keyframe translation deltas are added onto the skeleton's static bind-pose
        /// local translation, keyframe rotation deltas are applied onto the bind-pose local rotation,
        /// and keyframe scales are accumulated down the hierarchy.
        /// Joints without a track in the clip (or when clip is null) retain their static bind-pose transform.
        /// Reference: xi-model-viewer (https://github.com/vekien/xi-model-viewer) pose.js.
        /// </summary>
        /// <param name="into">
        /// Caller-owned arrays to evaluate into (#724): the returned pose wraps them, so it is only valid until the next
        /// evaluation into the same buffer. Null allocates new arrays for the pose.
        /// </param>
        public static EvaluatedPose EvaluatePose(Skeleton skeleton, AnimationClip? clip, float timeSeconds, bool loop, IReadOnlyDictionary<int, int>? parentOverrides = null, PoseOverlay? overlay = null,
            ReadOnlySpan<PoseOverlay> layers = default, PoseBuffer? into = null)
        {
            int n = skeleton.Count;
            if (n == 0)
            {
                return new EvaluatedPose(Array.Empty<Quaternion>(), Array.Empty<Vector3>(), Array.Empty<Vector3>());
            }

            var (rot, trans, scale) = Arrays(n, into);
            Span<bool> computed = n <= MaxStackJoints ? stackalloc bool[n] : new bool[n];

            bool isResting = clip != null && IsRestingClip(clip);

            // Resolve joint transforms in dependency order
            bool missing;
            int passes = 0;
            do
            {
                missing = false;
                bool progressed = false;

                for (int i = 0; i < n; i++)
                {
                    if (computed[i]) continue;

                    // Hand re-parenting override: weapons are only drawn into hands while engaged in combat.
                    // At rest (idle, walk, run), the grip joint retains its skeletal parent and authored tracks
                    // so 1-handers rest on the hip, 2-handers rest on the back, and off-hand weapons rest on the opposite hip.
                    // Reference: xi-model-viewer (https://github.com/vekien/xi-model-viewer) pose.js.
                    if (parentOverrides != null && !(isResting && clip!.HasTrack(i)) && parentOverrides.TryGetValue(i, out int overrideParent))
                    {
                        if (overrideParent >= 0 && overrideParent < n && !computed[overrideParent])
                        {
                            missing = true;
                            continue;
                        }

                        if (overrideParent >= 0 && overrideParent < n)
                        {
                            rot[i] = rot[overrideParent];
                            trans[i] = trans[overrideParent];
                            scale[i] = scale[overrideParent];
                        }
                        else
                        {
                            rot[i] = Quaternion.Identity;
                            trans[i] = Vector3.Zero;
                            scale[i] = Vector3.One;
                        }

                        computed[i] = true;
                        progressed = true;
                        continue;
                    }

                    var joint = skeleton.Joints[i];
                    int parent = joint.Parent;

                    if (parent >= 0 && parent < n && !computed[parent])
                    {
                        missing = true;
                        continue;
                    }

                    Vector3 t = joint.Translation;
                    Quaternion r = joint.Rotation;
                    Vector3 s = Vector3.One;
                    Quaternion deltaRot = Quaternion.Identity;
                    Vector3 transDelta = Vector3.Zero;
                    bool hasDelta = false;
                    if (clip != null && clip.TrySample(i, timeSeconds, loop, out var animRot, out var animTrans, out var animScale))
                    {
                        transDelta = animTrans;
                        deltaRot = animRot;
                        hasDelta = true;
                        if (i != 0)
                        {
                            s = animScale; // root scale ignored per FFXI spec
                        }
                    }
                    if (ApplyOverlays(overlay, layers, i, ref deltaRot, ref transDelta)) hasDelta = true;
                    t += transDelta;
                    if (hasDelta)
                    {
                        // Protocol spec referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) pose.js:
                        // anim applied after bind rotation: rotation = qMul(s.q, rotation).
                        // In .NET Quaternion.Multiply(a, b), animRot * r directly matches qMul(s.q, rotation).
                        r = deltaRot * r;
                    }

                    if (i == 0)
                    {
                        // FFXI root translation coordinate space: (x, y, z) -> (-z, y, x)
                        t = new Vector3(-t.Z, t.Y, t.X);
                        rot[i] = r;
                        trans[i] = t;
                        scale[i] = s;
                    }
                    else if (parent < 0 || parent >= n)
                    {
                        rot[i] = r;
                        trans[i] = t;
                        scale[i] = s;
                    }
                    else
                    {
                        // Child joint: accumulate parent scale, rotation and translation
                        Vector3 ps = scale[parent];
                        Vector3 scaled = ps * t;
                        Vector3 rotated = Vector3.Transform(scaled, rot[parent]);
                        trans[i] = trans[parent] + rotated;
                        scale[i] = ps * s;
                        rot[i] = Quaternion.Normalize(rot[parent] * r);
                    }

                    computed[i] = true;
                    progressed = true;
                }

                passes++;
                if (missing && !progressed)
                {
                    // Break possible cyclic or orphaned joints
                    for (int i = 0; i < n; i++)
                    {
                        if (!computed[i])
                        {
                            rot[i] = Quaternion.Identity;
                            trans[i] = Vector3.Zero;
                            scale[i] = Vector3.One;
                            computed[i] = true;
                        }
                    }
                    break;
                }
            } while (missing && passes < n + 2);

            return new EvaluatedPose(rot, trans, scale);
        }

        /// <summary>
        /// Samples joint <paramref name="joint"/> of one side of a blend: the clip, or with <paramref name="under"/> the blend
        /// from that (itself possibly blended) clip into it (a joint one of the two has no track for counts as the bind pose
        /// there).
        /// </summary>
        private static bool SampleSide(AnimationClip? clip, float time, bool loop, UnderClip? under, int joint,
            out Quaternion rot, out Vector3 trans, out Vector3 scale)
        {
            (rot, trans, scale) = (Quaternion.Identity, Vector3.Zero, Vector3.One);
            bool has = clip != null && clip.TrySample(joint, time, loop, out rot, out trans, out scale);
            if (!has) (rot, trans, scale) = (Quaternion.Identity, Vector3.Zero, Vector3.One);
            if (under == null) return has;
            bool hasUnder = SampleSide(under.Clip, under.Time, under.Loop, under.Under, joint, out var rotU, out var transU, out var scaleU);
            if (!has && !hasUnder) return false;
            float w = Math.Clamp(under.Weight, 0f, 1f);
            if (Quaternion.Dot(rotU, rot) < 0f) rot = -rot;
            rot = Quaternion.Normalize(Quaternion.Lerp(rotU, rot, w));
            trans = Vector3.Lerp(transU, trans, w);
            scale = Vector3.Lerp(scaleU, scale, w);
            return true;
        }

        private static bool UnderIsResting(UnderClip? under) => under == null || (IsRestingClip(under.Clip) && UnderIsResting(under.Under));

        private static bool UnderHasTrack(UnderClip? under, int joint) => under != null && (under.Clip.HasTrack(joint) || UnderHasTrack(under.Under, joint));

        /// <summary>
        /// A clip under the blend's first clip: the first side is itself a blend from this clip (and whatever it was blending
        /// from, <see cref="Under"/>) into clipA at <see cref="Weight"/> (clipA's share), a blend that was still running when
        /// the next clip started (#969). Its weight stays where the blend had come; its time runs on.
        /// </summary>
        public sealed class UnderClip
        {
            public UnderClip(AnimationClip clip, float time, bool loop, float weight, UnderClip? under = null)
            {
                Clip = clip;
                Time = time;
                Loop = loop;
                Weight = weight;
                Under = under;
            }

            public AnimationClip Clip { get; }

            /// <summary>The clip's time, in seconds; the owner advances it while the blend runs.</summary>
            public float Time { get; internal set; }

            public bool Loop { get; }

            public float Weight { get; }

            public UnderClip? Under { get; internal set; }

            /// <summary>How many clips deep the chain is (this one included).</summary>
            public int Depth => 1 + (Under?.Depth ?? 0);
        }

        /// <summary>
        /// Evaluates world rotation/translation/scale for each joint by interpolating between two animation clips
        /// in local joint space using vector Lerp (translation/scale) and quaternion NLERP (rotation) prior to
        /// hierarchy accumulation.
        /// When blendWeight is 0.0f, the pose exactly matches clipA; when blendWeight is 1.0f, it matches clipB.
        /// With <paramref name="underA"/> the clipA side is the blend from that clip into clipA at its weight.
        /// Reference: xi-model-viewer (https://github.com/vekien/xi-model-viewer) pose.js.
        /// </summary>
        public static EvaluatedPose EvaluateBlendedPose(
            Skeleton skeleton,
            AnimationClip? clipA,
            float timeA,
            bool loopA,
            AnimationClip? clipB,
            float timeB,
            bool loopB,
            float blendWeight,
            IReadOnlyDictionary<int, int>? parentOverrides = null,
            PoseOverlay? overlay = null,
            ReadOnlySpan<PoseOverlay> layers = default,
            PoseBuffer? into = null,
            UnderClip? underA = null)
        {
            if (underA != null && (underA.Weight >= 1f || clipA == null)) underA = null;
            if (blendWeight <= 0f || clipB == null)
            {
                return underA is { } u
                    ? EvaluateBlendedPose(skeleton, u.Clip, u.Time, u.Loop, clipA, timeA, loopA, u.Weight, parentOverrides, overlay, layers, into, u.Under)
                    : EvaluatePose(skeleton, clipA, timeA, loopA, parentOverrides, overlay, layers, into);
            }
            if (blendWeight >= 1f || clipA == null)
            {
                return EvaluatePose(skeleton, clipB, timeB, loopB, parentOverrides, overlay, layers, into);
            }

            int n = skeleton.Count;
            if (n == 0)
            {
                return new EvaluatedPose(Array.Empty<Quaternion>(), Array.Empty<Vector3>(), Array.Empty<Vector3>());
            }

            var (rot, trans, scale) = Arrays(n, into);
            Span<bool> computed = n <= MaxStackJoints ? stackalloc bool[n] : new bool[n];

            float w = Math.Clamp(blendWeight, 0f, 1f);
            bool isResting = (clipA == null || IsRestingClip(clipA)) && (clipB == null || IsRestingClip(clipB))
                && UnderIsResting(underA);

            bool missing;
            int passes = 0;
            do
            {
                missing = false;
                bool progressed = false;

                for (int i = 0; i < n; i++)
                {
                    if (computed[i]) continue;

                    // Hand re-parenting override: weapons are only drawn into hands while engaged in combat.
                    // At rest (idle, walk, run), the grip joint retains its skeletal parent and authored tracks
                    // so 1-handers rest on the hip, 2-handers rest on the back, and off-hand weapons rest on the opposite hip.
                    // Reference: xi-model-viewer (https://github.com/vekien/xi-model-viewer) pose.js.
                    if (parentOverrides != null && !(isResting && ((clipA != null && clipA.HasTrack(i)) || (clipB != null && clipB.HasTrack(i))
                            || UnderHasTrack(underA, i)))
                        && parentOverrides.TryGetValue(i, out int overrideParent))
                    {
                        if (overrideParent >= 0 && overrideParent < n && !computed[overrideParent])
                        {
                            missing = true;
                            continue;
                        }

                        if (overrideParent >= 0 && overrideParent < n)
                        {
                            rot[i] = rot[overrideParent];
                            trans[i] = trans[overrideParent];
                            scale[i] = scale[overrideParent];
                        }
                        else
                        {
                            rot[i] = Quaternion.Identity;
                            trans[i] = Vector3.Zero;
                            scale[i] = Vector3.One;
                        }

                        computed[i] = true;
                        progressed = true;
                        continue;
                    }

                    var joint = skeleton.Joints[i];
                    int parent = joint.Parent;

                    if (parent >= 0 && parent < n && !computed[parent])
                    {
                        missing = true;
                        continue;
                    }

                    Vector3 t = joint.Translation;
                    Quaternion r = joint.Rotation;
                    Vector3 s = Vector3.One;

                    Quaternion rotA = Quaternion.Identity, rotB = Quaternion.Identity;
                    Vector3 transA = Vector3.Zero, transB = Vector3.Zero;
                    Vector3 scaleA = Vector3.One, scaleB = Vector3.One;

                    bool hasA = SampleSide(clipA, timeA, loopA, underA, i, out rotA, out transA, out scaleA);
                    bool hasB = clipB != null && clipB.TrySample(i, timeB, loopB, out rotB, out transB, out scaleB);

                    if (hasA || hasB)
                    {
                        Vector3 transDelta;
                        Quaternion blendedDeltaRot;
                        Vector3 blendedScale;

                        if (hasA && hasB)
                        {
                            transDelta = Vector3.Lerp(transA, transB, w);
                            if (Quaternion.Dot(rotA, rotB) < 0f)
                            {
                                rotB = -rotB;
                            }
                            blendedDeltaRot = Quaternion.Normalize(Quaternion.Lerp(rotA, rotB, w));
                            blendedScale = Vector3.Lerp(scaleA, scaleB, w);
                        }
                        else if (hasA)
                        {
                            transDelta = Vector3.Lerp(transA, Vector3.Zero, w);
                            Quaternion idRot = Quaternion.Identity;
                            if (Quaternion.Dot(rotA, idRot) < 0f)
                            {
                                idRot = -idRot;
                            }
                            blendedDeltaRot = Quaternion.Normalize(Quaternion.Lerp(rotA, idRot, w));
                            blendedScale = Vector3.Lerp(scaleA, Vector3.One, w);
                        }
                        else
                        {
                            transDelta = Vector3.Lerp(Vector3.Zero, transB, w);
                            Quaternion idRot = Quaternion.Identity;
                            if (Quaternion.Dot(idRot, rotB) < 0f)
                            {
                                rotB = -rotB;
                            }
                            blendedDeltaRot = Quaternion.Normalize(Quaternion.Lerp(idRot, rotB, w));
                            blendedScale = Vector3.Lerp(Vector3.One, scaleB, w);
                        }

                        ApplyOverlays(overlay, layers, i, ref blendedDeltaRot, ref transDelta);
                        t += transDelta;
                        r = blendedDeltaRot * r;
                        if (i != 0)
                        {
                            s = blendedScale;
                        }
                    }
                    else
                    {
                        Quaternion overlayDelta = Quaternion.Identity;
                        Vector3 overlayTrans = Vector3.Zero;
                        if (ApplyOverlays(overlay, layers, i, ref overlayDelta, ref overlayTrans))
                        {
                            r = overlayDelta * r;
                            t += overlayTrans;
                        }
                    }

                    if (i == 0)
                    {
                        // FFXI root translation coordinate space: (x, y, z) -> (-z, y, x)
                        t = new Vector3(-t.Z, t.Y, t.X);
                        rot[i] = r;
                        trans[i] = t;
                        scale[i] = s;
                    }
                    else if (parent < 0 || parent >= n)
                    {
                        rot[i] = r;
                        trans[i] = t;
                        scale[i] = s;
                    }
                    else
                    {
                        // Child joint: accumulate parent scale, rotation and translation
                        Vector3 ps = scale[parent];
                        Vector3 scaled = ps * t;
                        Vector3 rotated = Vector3.Transform(scaled, rot[parent]);
                        trans[i] = trans[parent] + rotated;
                        scale[i] = ps * s;
                        rot[i] = Quaternion.Normalize(rot[parent] * r);
                    }

                    computed[i] = true;
                    progressed = true;
                }

                passes++;
                if (missing && !progressed)
                {
                    // Break possible cyclic or orphaned joints
                    for (int i = 0; i < n; i++)
                    {
                        if (!computed[i])
                        {
                            rot[i] = Quaternion.Identity;
                            trans[i] = Vector3.Zero;
                            scale[i] = Vector3.One;
                            computed[i] = true;
                        }
                    }
                    break;
                }
            } while (missing && passes < n + 2);

            return new EvaluatedPose(rot, trans, scale);
        }

        /// <summary>Skeletons up to this many joints take their per-joint "computed" flags from the stack (PC skeletons have about 130).</summary>
        private const int MaxStackJoints = 512;

        /// <summary>The arrays a pose of <paramref name="n"/> joints is written to: the buffer's, or new ones.</summary>
        private static (Quaternion[] Rotations, Vector3[] Translations, Vector3[] Scales) Arrays(int n, PoseBuffer? into)
        {
            if (into == null) return (new Quaternion[n], new Vector3[n], new Vector3[n]);
            into.EnsureSize(n);
            return (into.Rotations, into.Translations, into.Scales);
        }

        /// <summary>The overlay, then each of <paramref name="layers"/> in order (each with its own joint mask, weight and mode).</summary>
        private static bool ApplyOverlays(PoseOverlay? overlay, ReadOnlySpan<PoseOverlay> layers, int joint, ref Quaternion deltaRot, ref Vector3 transDelta)
        {
            bool touched = ApplyOverlay(overlay, joint, ref deltaRot, ref transDelta);
            foreach (var layer in layers) touched |= ApplyOverlay(layer, joint, ref deltaRot, ref transDelta);
            return touched;
        }

        /// <summary>
        /// Applies the overlay to a joint's local rotation delta: turns it by the weighted offset of the pose from its reference,
        /// or blends it toward the pose (quaternion NLERP along the shortest arc). Returns whether the overlay touched the joint.
        /// </summary>
        private static bool ApplyOverlay(PoseOverlay? overlay, int joint, ref Quaternion deltaRot, ref Vector3 transDelta)
        {
            if (overlay is not { } o || o.Weight <= 0f) return false;
            if (o.JointMask != null && (joint >= o.JointMask.Length || !o.JointMask[joint])) return false;
            if (!o.Clip.TrySample(joint, 0f, false, out var poseRot, out var poseTrans, out _)) return false;

            float w = Math.Min(o.Weight, 1f);
            if (o.Reference != null)
            {
                if (!o.Reference.TrySample(joint, 0f, false, out var referenceRot, out _, out _)) return false;
                var offset = Quaternion.Normalize(poseRot * Quaternion.Conjugate(referenceRot));
                if (offset.W < 0f) offset = -offset;
                var scaled = Quaternion.Normalize(Quaternion.Lerp(Quaternion.Identity, offset, w));
                deltaRot = Quaternion.Normalize(scaled * deltaRot);
                return true;
            }

            if (Quaternion.Dot(deltaRot, poseRot) < 0f) poseRot = -poseRot;
            deltaRot = Quaternion.Normalize(Quaternion.Lerp(deltaRot, poseRot, w));
            if (o.Translations) transDelta = Vector3.Lerp(transDelta, poseTrans, w);
            return true;
        }

        /// <summary>
        /// CPU-skins a single SkinnedVertex into world position and normal using the evaluated bind pose.
        /// </summary>
        public static (Vector3 Position, Vector3 Normal) SkinVertex(in SkinnedVertex v, in EvaluatedPose pose)
        {
            if (pose.Rotations.Length == 0)
            {
                return (v.Position0, v.Normal0);
            }

            int j0 = Math.Clamp(v.Joint0, 0, pose.Rotations.Length - 1);
            Vector3 s0 = j0 < pose.Scales.Length ? pose.Scales[j0] : Vector3.One;
            Vector3 p0 = Vector3.Transform(s0 * v.Position0, pose.Rotations[j0]);
            Vector3 t0 = pose.Translations[j0];
            Vector3 n0 = Vector3.Transform(v.Normal0, pose.Rotations[j0]);

            if (v.Joint1 < 0 || pose.Rotations.Length == 1)
            {
                Vector3 finalNormal = n0.LengthSquared() > 0.0001f ? Vector3.Normalize(n0) : Vector3.UnitY;
                return (t0 + p0, finalNormal);
            }

            int j1 = Math.Clamp(v.Joint1, 0, pose.Rotations.Length - 1);
            Vector3 s1 = j1 < pose.Scales.Length ? pose.Scales[j1] : Vector3.One;
            Vector3 p1 = Vector3.Transform(s1 * v.Position1, pose.Rotations[j1]);
            Vector3 t1 = pose.Translations[j1];
            Vector3 n1 = Vector3.Transform(v.Normal1, pose.Rotations[j1]);

            // Double joint: positions are pre-weighted: p_i = w_i * local
            Vector3 finalPos = p0 + (v.Weight0 * t0) + p1 + (v.Weight1 * t1);
            Vector3 normSum = (n0 * v.Weight0) + (n1 * v.Weight1);
            Vector3 finalNorm = normSum.LengthSquared() > 0.0001f ? Vector3.Normalize(normSum) : Vector3.UnitY;

            return (finalPos, finalNorm);
        }

        /// <summary>
        /// Evaluates an entire SkeletonMeshGroup into one or more renderable MeshGroup instances.
        /// </summary>
        public static List<MeshGroup> EvaluateMeshGroup(SkeletonMeshGroup meshGroup, in EvaluatedPose pose)
        {
            var results = new List<MeshGroup>();
            if (meshGroup.Pieces.Count == 0 || meshGroup.Vertices.Length == 0)
            {
                return results;
            }

            for (int p = 0; p < meshGroup.Pieces.Count; p++)
            {
                var piece = meshGroup.Pieces[p];
                if (piece.Corners.Length < 3) continue;

                var vertPool = piece.Mirrored && meshGroup.FlippedVertices != null
                    ? meshGroup.FlippedVertices
                    : meshGroup.Vertices;

                var outVerts = new List<MeshVertex>();
                var outIndices = new List<int>();

                Vector3 minBounds = new(float.MaxValue);
                Vector3 maxBounds = new(float.MinValue);

                if (piece.Topology == MeshTopology.TriangleList)
                {
                    for (int i = 0; i + 2 < piece.Corners.Length; i += 3)
                    {
                        int baseIdx = outVerts.Count;
                        for (int k = 0; k < 3; k++)
                        {
                            var corner = piece.Corners[i + k];
                            int vi = Math.Clamp(corner.VertexIndex, 0, vertPool.Length - 1);
                            var (pos, norm) = SkinVertex(vertPool[vi], pose);

                            minBounds = Vector3.Min(minBounds, pos);
                            maxBounds = Vector3.Max(maxBounds, pos);

                            outVerts.Add(new MeshVertex(pos, norm, corner.TexCoord, corner.ColorRgba));
                        }

                        outIndices.Add(baseIdx);
                        outIndices.Add(baseIdx + 1);
                        outIndices.Add(baseIdx + 2);
                    }
                }
                else if (piece.Topology == MeshTopology.TriangleStrip)
                {
                    // Triangle Strip unrolling
                    int vertBase = outVerts.Count;
                    for (int i = 0; i < piece.Corners.Length; i++)
                    {
                        var corner = piece.Corners[i];
                        int vi = Math.Clamp(corner.VertexIndex, 0, vertPool.Length - 1);
                        var (pos, norm) = SkinVertex(vertPool[vi], pose);

                        minBounds = Vector3.Min(minBounds, pos);
                        maxBounds = Vector3.Max(maxBounds, pos);

                        outVerts.Add(new MeshVertex(pos, norm, corner.TexCoord, corner.ColorRgba));
                    }

                    for (int i = 0; i < piece.Corners.Length - 2; i++)
                    {
                        int i0 = vertBase + i;
                        int i1 = vertBase + i + 1;
                        int i2 = vertBase + i + 2;

                        // Alternating winding order for strips
                        if ((i & 1) == 0)
                        {
                            outIndices.Add(i0);
                            outIndices.Add(i1);
                            outIndices.Add(i2);
                        }
                        else
                        {
                            outIndices.Add(i1);
                            outIndices.Add(i0);
                            outIndices.Add(i2);
                        }
                    }
                }

                if (outIndices.Count > 0)
                {
                    results.Add(new MeshGroup
                    {
                        Name = $"{piece.TextureName}_{(piece.Mirrored ? "Mirror" : "Normal")}_{p}",
                        TextureName = piece.TextureName,
                        Vertices = outVerts.ToArray(),
                        Indices = outIndices.ToArray(),
                        MinBounds = minBounds,
                        MaxBounds = maxBounds
                    });
                }
            }

            return results;
        }

        /// <summary>
        /// Unrolls a SkeletonMeshGroup into GPU-ready AnimatedMeshGroup batches carrying raw
        /// per-vertex joint/weight/position/normal data for real-time GPU skinning, instead of
        /// baking a final world-space position. bindPoseForBounds is used only to compute an
        /// approximate frustum-culling AABB per submesh; the position it yields is otherwise discarded.
        /// </summary>
        public static List<AnimatedMeshGroup> BuildAnimatedMeshGroups(SkeletonMeshGroup meshGroup, in EvaluatedPose bindPoseForBounds)
        {
            var results = new List<AnimatedMeshGroup>();
            if (meshGroup.Pieces.Count == 0 || meshGroup.Vertices.Length == 0)
            {
                return results;
            }

            // Copied to a local so the local function below (ToAnimated) can capture it -
            // 'in' parameters cannot be captured by closures.
            EvaluatedPose bindPose = bindPoseForBounds;

            for (int p = 0; p < meshGroup.Pieces.Count; p++)
            {
                var piece = meshGroup.Pieces[p];
                if (piece.Corners.Length < 3) continue;

                var vertPool = piece.Mirrored && meshGroup.FlippedVertices != null
                    ? meshGroup.FlippedVertices
                    : meshGroup.Vertices;

                var outVerts = new List<AnimatedMeshVertex>();
                var outIndices = new List<int>();

                Vector3 minBounds = new(float.MaxValue);
                Vector3 maxBounds = new(float.MinValue);

                AnimatedMeshVertex ToAnimated(int vi, in MeshCorner corner)
                {
                    ref var sv = ref vertPool[vi];
                    var (boundsPos, _) = SkinVertex(sv, bindPose);
                    minBounds = Vector3.Min(minBounds, boundsPos);
                    maxBounds = Vector3.Max(maxBounds, boundsPos);

                    return new AnimatedMeshVertex(
                        sv.Position0, sv.Position1,
                        sv.Normal0, sv.Normal1,
                        sv.Weight0, sv.Weight1,
                        sv.Joint0, sv.Joint1,
                        corner.TexCoord, corner.ColorRgba);
                }

                if (piece.Topology == MeshTopology.TriangleList)
                {
                    for (int i = 0; i + 2 < piece.Corners.Length; i += 3)
                    {
                        int baseIdx = outVerts.Count;
                        for (int k = 0; k < 3; k++)
                        {
                            var corner = piece.Corners[i + k];
                            int vi = Math.Clamp(corner.VertexIndex, 0, vertPool.Length - 1);
                            outVerts.Add(ToAnimated(vi, corner));
                        }

                        outIndices.Add(baseIdx);
                        outIndices.Add(baseIdx + 1);
                        outIndices.Add(baseIdx + 2);
                    }
                }
                else if (piece.Topology == MeshTopology.TriangleStrip)
                {
                    int vertBase = outVerts.Count;
                    for (int i = 0; i < piece.Corners.Length; i++)
                    {
                        var corner = piece.Corners[i];
                        int vi = Math.Clamp(corner.VertexIndex, 0, vertPool.Length - 1);
                        outVerts.Add(ToAnimated(vi, corner));
                    }

                    for (int i = 0; i < piece.Corners.Length - 2; i++)
                    {
                        int i0 = vertBase + i;
                        int i1 = vertBase + i + 1;
                        int i2 = vertBase + i + 2;

                        // Alternating winding order for strips
                        if ((i & 1) == 0)
                        {
                            outIndices.Add(i0);
                            outIndices.Add(i1);
                            outIndices.Add(i2);
                        }
                        else
                        {
                            outIndices.Add(i1);
                            outIndices.Add(i0);
                            outIndices.Add(i2);
                        }
                    }
                }

                if (outIndices.Count > 0)
                {
                    results.Add(new AnimatedMeshGroup
                    {
                        Name = $"{piece.TextureName}_{(piece.Mirrored ? "Mirror" : "Normal")}_{p}",
                        TextureName = piece.TextureName,
                        Vertices = outVerts.ToArray(),
                        Indices = outIndices.ToArray(),
                        MinBounds = minBounds,
                        MaxBounds = maxBounds,
                        AmbientMultiplier = piece.AmbientMultiplier,
                        DisplayType = piece.DisplayType
                    });
                }
            }

            return results;
        }
    }
}

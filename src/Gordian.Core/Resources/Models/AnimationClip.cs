// src/Gordian.Core/Resources/Models/AnimationClip.cs
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Gordian.Core.Resources.Models
{
    /// <summary>
    /// Per-joint rotation and translation keyframe arrays for one bone within an animation clip.
    /// Joints with no track present fall back to the skeleton's static bind-pose local transform.
    /// Format referenced from xi-tools (https://github.com/vekien/xi-tools) docs/anim/format.md.
    /// </summary>
    public sealed class BoneAnimationTrack
    {
        public int JointIndex { get; init; }
        public Quaternion[] Rotations { get; init; } = Array.Empty<Quaternion>();
        public Vector3[] Translations { get; init; } = Array.Empty<Vector3>();
        public Vector3[] Scales { get; init; } = Array.Empty<Vector3>();

        /// <summary>
        /// The length in seconds of the body-region part this track came from when a joined clip's parts differ in length
        /// (a bee's <c>idl1</c>, its wings, is 4 frames against the body's 80: each part loops at its own length, #132 round
        /// 1); 0 to follow the clip's <see cref="AnimationClip.DurationSeconds"/>.
        /// </summary>
        public float PartDurationSeconds { get; init; }

        /// <summary>
        /// Whether the clip stores the joint as a reset entry (negative channel offsets: the bind pose) rather than keys. In
        /// a motion stored as parts, a part's reset entries are the joints it leaves to the other parts (the bee's wing part
        /// <c>idl1</c> resets every joint but the two wings).
        /// </summary>
        public bool IsReset { get; init; }

        /// <summary>
        /// Whether the track loops even when its clip plays once: an overlay channel (the bee's 4-frame wing beat laid over
        /// its swings) keeps beating through a one-shot action clip instead of holding its last key after 4 frames (#132
        /// round 3: the wings stopped while the bee attacked).
        /// </summary>
        public bool LoopsAlways { get; init; }
    }

    /// <summary>
    /// Decoded FFXI Section 0x2B skeletal animation clip: a shared frame count/duration
    /// and a sparse set of per-joint keyframe tracks.
    /// Format referenced from xi-tools (https://github.com/vekien/xi-tools) docs/anim/format.md.
    /// </summary>
    public sealed class AnimationClip
    {
        public string Name { get; init; } = string.Empty;
        public int NumFrames { get; init; }
        public float KeyFrameDuration { get; init; }
        public IReadOnlyDictionary<int, BoneAnimationTrack> Tracks { get; init; } = new Dictionary<int, BoneAnimationTrack>();

        private int[]? _trackJoints;

        /// <summary>The joints <see cref="Tracks"/> has a track for, as an array (no boxed enumerator per frame, #724).</summary>
        public int[] TrackJoints => _trackJoints ??= [.. Tracks.Keys];

        private BoneAnimationTrack?[]? _trackByJoint;

        /// <summary>
        /// The track of <paramref name="jointIndex"/>, or null when the clip has none: <see cref="Tracks"/> as an array indexed
        /// by joint, built at first use (#754: a dictionary lookup per joint per character per frame was most of posing's
        /// cost). Like <see cref="TrackJoints"/>, it assumes <see cref="Tracks"/> does not change once the clip is sampled.
        /// </summary>
        public BoneAnimationTrack? TrackFor(int jointIndex)
        {
            var byJoint = _trackByJoint ??= BuildTrackArray();
            return (uint)jointIndex < (uint)byJoint.Length ? byJoint[jointIndex] : null;
        }

        /// <summary>Whether the clip has a track for <paramref name="jointIndex"/> (<see cref="TrackFor"/>).</summary>
        public bool HasTrack(int jointIndex) => TrackFor(jointIndex) != null;

        private BoneAnimationTrack?[] BuildTrackArray()
        {
            int length = 0;
            foreach (var joint in TrackJoints)
            {
                if (joint >= length) length = joint + 1;
            }
            var byJoint = new BoneAnimationTrack?[length];
            foreach (var joint in TrackJoints)
            {
                if (joint >= 0) byJoint[joint] = Tracks[joint];
            }
            return byJoint;
        }

        /// <summary>
        /// Total clip duration in seconds.
        /// Matches xi-model-viewer (Math.max(numFrames - 1, 1) / keyFrameDuration / 30).
        /// </summary>
        public float DurationSeconds
        {
            get
            {
                float fps = KeyFrameDuration * 30.0f;
                if (fps <= 0.0001f || NumFrames <= 0) return 0f;
                int intervals = Math.Max(NumFrames - 1, 1);
                return intervals / fps;
            }
        }

        /// <summary>
        /// Samples a joint's local rotation/translation at the given playback time using NLERP
        /// (shortest-path normalized-lerp, matching documented retail interpolation - not true SLERP).
        /// Returns false if this clip has no track for the requested joint.
        /// </summary>
        public bool TrySample(int jointIndex, float timeSeconds, bool loop, out Quaternion rotation, out Vector3 translation)
        {
            return TrySample(jointIndex, timeSeconds, loop, out rotation, out translation, out _);
        }

        /// <summary>
        /// Samples a joint's local rotation, translation, and scale at the given playback time using NLERP.
        /// Returns false if this clip has no track for the requested joint.
        /// </summary>
        public bool TrySample(int jointIndex, float timeSeconds, bool loop, out Quaternion rotation, out Vector3 translation, out Vector3 scale)
        {
            rotation = Quaternion.Identity;
            translation = Vector3.Zero;
            scale = Vector3.One;

            if (TrackFor(jointIndex) is not { } track || NumFrames <= 0)
            {
                return false;
            }

            int trackFrames = track.Rotations.Length;
            if (trackFrames == 0)
            {
                return true;
            }

            int last = trackFrames - 1;
            if (last <= 0)
            {
                rotation = track.Rotations[0];
                translation = track.Translations.Length > 0 ? track.Translations[0] : Vector3.Zero;
                scale = track.Scales.Length > 0 ? track.Scales[0] : Vector3.One;
                return true;
            }

            float duration = track.PartDurationSeconds > 0f ? track.PartDurationSeconds : DurationSeconds;
            float phase = duration > 0.0001f ? timeSeconds / duration : 0f;

            if (loop || track.LoopsAlways)
            {
                phase %= 1.0f;
                if (phase < 0f) phase += 1.0f;
            }
            else
            {
                phase = Math.Clamp(phase, 0f, 1f);
            }

            float pos = phase * last;
            int lower = Math.Min((int)MathF.Floor(pos), last - 1);
            int upper = lower + 1;
            float t = pos - lower;

            rotation = Nlerp(track.Rotations[lower], track.Rotations[upper], t);
            Vector3 t0 = track.Translations.Length > lower ? track.Translations[lower] : Vector3.Zero;
            Vector3 t1 = track.Translations.Length > upper ? track.Translations[upper] : Vector3.Zero;
            translation = Vector3.Lerp(t0, t1, t);

            Vector3 s0 = track.Scales.Length > lower ? track.Scales[lower] : Vector3.One;
            Vector3 s1 = track.Scales.Length > upper ? track.Scales[upper] : Vector3.One;
            scale = Vector3.Lerp(s0, s1, t);
            return true;
        }

        /// <summary>
        /// Normalized-lerp with shortest-path negation, matching the documented FFXI client
        /// interpolation behavior (xi-tools docs/anim/format.md): NOT true SLERP.
        /// </summary>
        private static Quaternion Nlerp(Quaternion q1, Quaternion q2, float t)
        {
            if (Quaternion.Dot(q1, q2) < 0f)
            {
                q2 = new Quaternion(-q2.X, -q2.Y, -q2.Z, -q2.W);
            }

            var lerped = new Quaternion(
                q1.X + (q2.X - q1.X) * t,
                q1.Y + (q2.Y - q1.Y) * t,
                q1.Z + (q2.Z - q1.Z) * t,
                q1.W + (q2.W - q1.W) * t);

            return lerped.LengthSquared() > 0.0001f ? Quaternion.Normalize(lerped) : Quaternion.Identity;
        }
    }
}

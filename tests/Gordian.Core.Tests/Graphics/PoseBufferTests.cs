// tests/Gordian.Core.Tests/Graphics/PoseBufferTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Xunit;

namespace Gordian.Core.Tests.Graphics
{
    /// <summary>
    /// #724: posing into caller-owned buffers gives exactly the pose the allocating evaluator gives, and allocates nothing
    /// once the buffers are sized.
    /// </summary>
    public class PoseBufferTests
    {
        /// <summary>A chain of six joints, a grip (5) re-parented into the hand (3), and a two-key clip on four of them.</summary>
        private static readonly Skeleton Chain = new(new[]
        {
            new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero),
            new SkeletonJoint(0, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f), new Vector3(0f, 1f, 0f)),
            new SkeletonJoint(1, Quaternion.Identity, new Vector3(0f, 2f, 0.5f)),
            new SkeletonJoint(2, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.4f), new Vector3(1f, 0f, 0f)),
            new SkeletonJoint(1, Quaternion.Identity, new Vector3(-1f, 0f, 0f)),
            new SkeletonJoint(0, Quaternion.Identity, new Vector3(0f, 0f, 2f)),
        });

        private static readonly IReadOnlyDictionary<int, int> Grip = new Dictionary<int, int> { [5] = 3 };

        private static AnimationClip Clip(string name, float angle) => new()
        {
            Name = name,
            NumFrames = 2,
            KeyFrameDuration = 1f,
            Tracks = new Dictionary<int, BoneAnimationTrack>
            {
                [0] = Track(0, angle, new Vector3(0.1f, 0f, 0.2f)),
                [1] = Track(1, angle * 0.5f, Vector3.Zero),
                [3] = Track(3, -angle, new Vector3(0f, 0.3f, 0f)),
                [4] = Track(4, angle * 2f, Vector3.Zero, new Vector3(1.2f, 1f, 0.8f)),
            },
        };

        private static BoneAnimationTrack Track(int joint, float angle, Vector3 move, Vector3? scale = null) => new()
        {
            JointIndex = joint,
            Rotations = new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1f, 1f, 0f)), angle) },
            Translations = new[] { Vector3.Zero, move },
            Scales = new[] { Vector3.One, scale ?? Vector3.One },
        };

        private static void AssertSame(SkeletonPoseEvaluator.EvaluatedPose expected, SkeletonPoseEvaluator.EvaluatedPose actual)
        {
            Assert.Equal(expected.Rotations, actual.Rotations);
            Assert.Equal(expected.Translations, actual.Translations);
            Assert.Equal(expected.Scales, actual.Scales);
        }

        [Fact]
        public void EvaluatePose_IntoBuffer_MatchesTheAllocatingPose()
        {
            var swing = Clip("atk", 0.9f);
            var buffer = new SkeletonPoseEvaluator.PoseBuffer();
            foreach (float t in new[] { 0f, 0.013f, 0.02f, 0.031f })
            {
                foreach (var overrides in new[] { null, Grip })
                {
                    var expected = SkeletonPoseEvaluator.EvaluatePose(Chain, swing, t, false, overrides);
                    var actual = SkeletonPoseEvaluator.EvaluatePose(Chain, swing, t, false, overrides, into: buffer);
                    AssertSame(expected, actual);
                    Assert.Same(buffer.Rotations, actual.Rotations);
                }
            }
        }

        [Fact]
        public void EvaluateBlendedPose_IntoBuffer_MatchesTheAllocatingPose()
        {
            var a = Clip("idl", 0.4f);
            var b = Clip("atk", -1.1f);
            var buffer = new SkeletonPoseEvaluator.PoseBuffer();
            var layer = new SkeletonPoseEvaluator.PoseOverlay(Clip("dfm", 0.7f), 0.5f);
            foreach (float w in new[] { 0f, 0.25f, 0.6f, 1f })
            {
                var expected = SkeletonPoseEvaluator.EvaluateBlendedPose(Chain, a, 0.01f, true, b, 0.02f, false, w, Grip,
                    layers: new[] { layer });
                var actual = SkeletonPoseEvaluator.EvaluateBlendedPose(Chain, a, 0.01f, true, b, 0.02f, false, w, Grip,
                    layers: new[] { layer }, into: buffer);
                AssertSame(expected, actual);
            }
        }

        [Fact]
        public void PoseBuffer_TakesTheSkeletonsJointCountExactly()
        {
            var buffer = new SkeletonPoseEvaluator.PoseBuffer();
            SkeletonPoseEvaluator.EvaluatePose(Chain, null, 0f, false, into: buffer);
            Assert.Equal(Chain.Count, buffer.Rotations.Length);

            var small = new Skeleton(new[] { new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero), new SkeletonJoint(0, Quaternion.Identity, Vector3.UnitY) });
            var pose = SkeletonPoseEvaluator.EvaluatePose(small, null, 0f, false, into: buffer);
            Assert.Equal(2, pose.Rotations.Length);
            Assert.Equal(2, pose.Translations.Length);
            Assert.Equal(2, pose.Scales.Length);
            AssertSame(SkeletonPoseEvaluator.ComputeBindPose(small), pose);
        }

        [Fact]
        public void EvaluatePose_IntoBuffer_AllocatesNothingOnceSized()
        {
            var swing = Clip("atk", 0.9f);
            var other = Clip("idl", 0.2f);
            var buffer = new SkeletonPoseEvaluator.PoseBuffer();
            var layers = new[] { new SkeletonPoseEvaluator.PoseOverlay(Clip("dfm", 0.7f), 0.5f) };
            SkeletonPoseEvaluator.EvaluatePose(Chain, swing, 0f, false, Grip, layers: layers, into: buffer);
            SkeletonPoseEvaluator.EvaluateBlendedPose(Chain, other, 0f, true, swing, 0f, false, 0.5f, Grip, layers: layers, into: buffer);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 100; frame++)
            {
                float t = frame * 0.0003f;
                SkeletonPoseEvaluator.EvaluatePose(Chain, swing, t, false, Grip, layers: layers, into: buffer);
                SkeletonPoseEvaluator.EvaluateBlendedPose(Chain, other, t, true, swing, t, false, 0.5f, Grip, layers: layers, into: buffer);
            }
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        [Fact]
        public void EvaluatePose_WithoutBuffer_StillReturnsFreshArrays()
        {
            var first = SkeletonPoseEvaluator.EvaluatePose(Chain, null, 0f, false);
            var second = SkeletonPoseEvaluator.EvaluatePose(Chain, null, 0f, false);
            Assert.NotSame(first.Rotations, second.Rotations);
        }

        [Fact]
        public void Combine_IntoBuffer_MatchesTheAllocatingPose()
        {
            // Without hand references the skeleton cannot be split and Combine hands back the upper pose either way.
            var upper = SkeletonPoseEvaluator.EvaluatePose(Chain, Clip("amf", 0.8f), 0.02f, false);
            var lower = SkeletonPoseEvaluator.EvaluatePose(Chain, Clip("run", 0.3f), 0.01f, true);
            var buffer = new SkeletonPoseEvaluator.PoseBuffer();
            AssertSame(LocomotionLayering.Combine(Chain, upper, lower), LocomotionLayering.Combine(Chain, upper, lower, into: buffer));
        }

        [Fact]
        public void AnimationClip_TrackJoints_ListsTheTrackedJoints()
        {
            var clip = Clip("idl", 0.1f);
            Assert.Equal(new[] { 0, 1, 3, 4 }, clip.TrackJoints);
            Assert.Same(clip.TrackJoints, clip.TrackJoints);
        }
    }
}

// tests/Gordian.Core.Tests/Resources/AnimationClipTrackLookupTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Models;
using Xunit;

namespace Gordian.Tests.Resources
{
    /// <summary>
    /// A clip's tracks looked up by joint through an array (#754) find exactly what the dictionary holds, and sampling through
    /// them gives the same pose.
    /// </summary>
    public class AnimationClipTrackLookupTests
    {
        private static BoneAnimationTrack Track(int joint) => new()
        {
            JointIndex = joint,
            Rotations = [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f + joint)],
            Translations = [Vector3.Zero, new Vector3(joint, 0f, 0f)],
        };

        private static AnimationClip Clip(params int[] joints)
        {
            var tracks = new Dictionary<int, BoneAnimationTrack>();
            foreach (int j in joints) tracks[j] = Track(j);
            return new AnimationClip { Name = "idl0", NumFrames = 2, KeyFrameDuration = 1f, Tracks = tracks };
        }

        [Fact]
        public void TrackForMatchesTheDictionaryForEveryJoint()
        {
            var clip = Clip(0, 3, 4, 17, 93);
            for (int j = -2; j < 100; j++)
            {
                clip.Tracks.TryGetValue(j, out var expected);
                Assert.Same(expected, clip.TrackFor(j));
                Assert.Equal(expected != null, clip.HasTrack(j));
            }
        }

        [Fact]
        public void AClipWithoutTracksHasNone()
        {
            var clip = Clip();
            Assert.Null(clip.TrackFor(0));
            Assert.False(clip.TrySample(0, 0f, true, out _, out _));
        }

        [Fact]
        public void SamplingFindsTheTrackThroughTheArray()
        {
            var clip = Clip(2, 5);
            Assert.True(clip.TrySample(5, clip.DurationSeconds, false, out var rotation, out var translation));
            Assert.Equal(new Vector3(5f, 0f, 0f), translation);
            Assert.Equal(1f, MathF.Abs(Quaternion.Dot(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 5.5f), rotation)), 4);
            Assert.False(clip.TrySample(3, 0f, false, out _, out _));
        }
    }
}

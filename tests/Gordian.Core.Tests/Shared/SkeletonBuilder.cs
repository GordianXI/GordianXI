// tests/Gordian.Core.Tests/Shared/SkeletonBuilder.cs
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Models;

namespace Gordian.Tests.Shared
{
    /// <summary>Synthetic skeletons for the actor scale tests (#813, #889). Compiled into the Engine and App test projects.</summary>
    internal static class SkeletonBuilder
    {
        /// <summary>A one-joint skeleton whose first box is <paramref name="width"/> wide and <paramref name="height"/> tall.</summary>
        internal static Skeleton WithBody(float width, float height) =>
            new(new List<SkeletonJoint> { new(-1, Quaternion.Identity, Vector3.Zero) }, null,
                new[] { new SkeletonBox(new Vector3(-width / 2f, -height, -1f), new Vector3(width / 2f, 0f, 1f)) });
    }
}

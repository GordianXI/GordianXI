// tests/Gordian.App.Tests/Graphics/JointPaletteTests.cs
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Joint palettes written straight into the upload ring for only the joints a model's pieces read (#754): the joints
    /// written hold exactly what the full palette held before, and every joint a vertex reads is among them.
    /// </summary>
    public class JointPaletteTests
    {
        private const int N = ZoneShaders.MaxPaletteJoints;
        private static readonly Vector4 Stale = new(9f, 9f, 9f, 9f);

        private readonly ITestOutputHelper _out;
        public JointPaletteTests(ITestOutputHelper o) => _out = o;

        private static SkeletonPoseEvaluator.EvaluatedPose Pose(int joints, bool withScales = true)
        {
            var rotations = new Quaternion[joints];
            var translations = new Vector3[joints];
            var scales = withScales ? new Vector3[joints] : null;
            for (int i = 0; i < joints; i++)
            {
                rotations[i] = Quaternion.Normalize(new Quaternion(i, 1f, -i, 2f));
                translations[i] = new Vector3(i, i * 2f, i * 3f);
                if (scales != null) scales[i] = new Vector3(1f + i, 2f + i, 3f + i);
            }
            return new SkeletonPoseEvaluator.EvaluatedPose(rotations, translations, scales);
        }

        private static Vector4[] StalePalette()
        {
            var palette = new Vector4[N * 3];
            palette.AsSpan().Fill(Stale);
            return palette;
        }

        [Fact]
        public void PaletteBlockIsTheShadersSize() =>
            Assert.Equal((uint)(N * 3 * 16), EntityRenderer.JointPaletteBytes);

        [Fact]
        public void WritesThePoseForEveryJointThePiecesRead()
        {
            var pose = Pose(94);
            var palette = StalePalette();
            EntityRenderer.WriteJointPalette(palette, pose, jointLimit: 94);
            for (int i = 0; i < 94; i++)
            {
                var r = pose.Rotations[i];
                Assert.Equal(new Vector4(r.X, r.Y, r.Z, r.W), palette[i]);
                Assert.Equal(new Vector4(pose.Translations[i], 0f), palette[N + i]);
                Assert.Equal(new Vector4(pose.Scales[i], 1f), palette[(N * 2) + i]);
            }
            // Past the joints read, the block is left as it was.
            Assert.Equal(Stale, palette[94]);
            Assert.Equal(Stale, palette[N + 94]);
            Assert.Equal(Stale, palette[(N * 2) + 94]);
        }

        [Fact]
        public void JointsPastTheSkeletonThatAVertexReadsAreTheIdentity()
        {
            // A piece reading joints the skeleton lacks gets what the full palette gave them: no rotation, translation or scale.
            var palette = StalePalette();
            EntityRenderer.WriteJointPalette(palette, Pose(10), jointLimit: 12);
            for (int i = 10; i < 12; i++)
            {
                Assert.Equal(new Vector4(0f, 0f, 0f, 1f), palette[i]);
                Assert.Equal(Vector4.Zero, palette[N + i]);
                Assert.Equal(Vector4.One, palette[(N * 2) + i]);
            }
            Assert.Equal(Stale, palette[12]);
        }

        [Fact]
        public void JointsThePiecesDoNotReadAreNotWritten()
        {
            var palette = StalePalette();
            EntityRenderer.WriteJointPalette(palette, Pose(94), jointLimit: 60);
            Assert.NotEqual(Stale, palette[59]);
            Assert.Equal(Stale, palette[60]);
            Assert.Equal(Stale, palette[N + 60]);
        }

        [Fact]
        public void APoseWithoutScalesIsUnscaled()
        {
            var palette = StalePalette();
            EntityRenderer.WriteJointPalette(palette, Pose(5, withScales: false), jointLimit: 5);
            for (int i = 0; i < 5; i++) Assert.Equal(Vector4.One, palette[(N * 2) + i]);
        }

        [Fact]
        public void ALimitPastThePaletteIsClamped()
        {
            var palette = StalePalette();
            EntityRenderer.WriteJointPalette(palette, Pose(N + 20), jointLimit: N + 20);
            Assert.DoesNotContain(Stale, palette);
        }

        [Fact]
        public void WritingAPaletteAllocatesNothing()
        {
            var pose = Pose(107);
            var palette = new Vector4[N * 3];
            EntityRenderer.WriteJointPalette(palette, pose, 107);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) EntityRenderer.WriteJointPalette(palette, pose, 107);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        private static AnimatedMeshVertex Vertex(int joint0, int joint1) =>
            new(Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero, 1f, 0f, joint0, joint1, Vector2.Zero, 0u);

        [Fact]
        public void JointLimitCoversBothJointsOfEveryVertex()
        {
            Assert.Equal(8, EntityRenderer.JointLimitOf(new[] { Vertex(3, -1), Vertex(1, 7), Vertex(5, 2) }));
            Assert.Equal(6, EntityRenderer.JointLimitOf(new[] { Vertex(5, -1) }));
        }

        [Fact]
        public void JointLimitFollowsTheShadersClamp()
        {
            // A negative first joint reads joint 0; past the palette the shader reads its last joint.
            Assert.Equal(1, EntityRenderer.JointLimitOf(new[] { Vertex(-1, -1) }));
            Assert.Equal(1, EntityRenderer.JointLimitOf(ReadOnlySpan<AnimatedMeshVertex>.Empty));
            Assert.Equal(N, EntityRenderer.JointLimitOf(new[] { Vertex(N + 5, -1) }));
        }

        /// <summary>
        /// The joints the benchmark's characters (#618's Konschtat crowd: every race and build in starting gear) and their
        /// pieces read, against their skeletons: the share of each palette now written. Retail data; skipped without it.
        /// </summary>
        [Fact]
        public void RetailCharactersReadNoJointPastTheirSkeleton()
        {
            if (RetailData.GameDirectory is not { } dir || !Directory.Exists(dir)) return;
            var rm = new Gordian.Core.Resources.ResourceManager(dir);
            rm.InitializeFileTable();
            for (int race = 1; race <= 8; race++)
            {
                var player = new PlayerEntity(0x01000001u + (uint)race, (ushort)race) { Hpp = 100 };
                player.Appearance.GrapIdTable[0] = (ushort)((race << 8) | 1);
                if (!rm.TryLoadEntityModel(player, out var model) || model?.Skeleton is not { Count: > 0 } skeleton) continue;
                int limit = model.AnimatedMeshGroups.Max(g => EntityRenderer.JointLimitOf(g.Vertices));
                _out.WriteLine($"race {race}: skeleton {skeleton.Count} joints, pieces read {limit}");
                Assert.True(limit <= skeleton.Count, $"race {race}: a piece reads joint {limit - 1} of a {skeleton.Count}-joint skeleton");
            }
        }
    }
}

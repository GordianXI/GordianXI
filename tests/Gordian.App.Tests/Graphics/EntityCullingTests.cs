// tests/Gordian.App.Tests/Graphics/EntityCullingTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The box an entity is frustum-culled against (#752): its model's own box, turned, scaled and placed as the model is
    /// drawn, never smaller than the minimum box at its feet (<c>MinimumCullBoxMin</c>).
    /// </summary>
    public class EntityCullingTests
    {
        /// <summary>A model whose one mesh spans <paramref name="min"/> to <paramref name="max"/> in raw model space.</summary>
        private static EntityModel Model(Vector3 min, Vector3 max, Skeleton? skeleton = null)
        {
            var model = new EntityModel { Name = "Test", Skeleton = skeleton };
            model.AnimatedMeshGroups.Add(new AnimatedMeshGroup
            {
                Vertices = new AnimatedMeshVertex[1],
                Indices = new[] { 0, 0, 0 },
                MinBounds = min,
                MaxBounds = max,
            });
            model.UpdateBounds();
            return model;
        }

        /// <summary>A Starlight-tree-sized model: 6 yalms across and 10 tall (raw model space is Y down).</summary>
        private static EntityModel Tree() => Model(new Vector3(-3f, -10f, -3f), new Vector3(3f, 0f, 3f));

        private static Matrix4x4 ModelToWorld(Vector3 position, float scale = 1f, float headingRadians = 0f) =>
            EntityRenderer.EntityRotMatrix * Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(-headingRadians - MathF.PI) * Matrix4x4.CreateTranslation(position);

        private static EntityRenderer.ModelBox BoxOf(EntityModel model) =>
            EntityRenderer.ModelCullBox(model, motion: null);

        /// <summary>An eye 9 yalms up looking level along +Z: the ground within a few yalms ahead is below the view.</summary>
        private static BoundingFrustum LevelView()
        {
            var camera = new ViewportCamera();
            camera.SetEventView(new Vector3(0f, 9f, -5f), new Vector3(0f, 9f, 10f), MathF.PI / 3f, 0f, 16f / 9f);
            return camera.Frustum;
        }

        [Fact]
        public void TallModel_StaysDrawnWhileItsTopIsInView()
        {
            var frustum = LevelView();
            var position = new Vector3(0f, 0f, 3f);
            Assert.False(frustum.IntersectsBox(position + EntityRenderer.MinimumCullBoxMin, position + EntityRenderer.MinimumCullBoxMax));

            var (min, max) = EntityRenderer.WorldCullBox(BoxOf(Tree()), ModelToWorld(position), position);

            Assert.True(frustum.IntersectsBox(min, max));
        }

        [Fact]
        public void TallModel_BehindTheCamera_IsCulled()
        {
            var position = new Vector3(0f, 0f, -30f);

            var (min, max) = EntityRenderer.WorldCullBox(BoxOf(Tree()), ModelToWorld(position), position);

            Assert.False(LevelView().IntersectsBox(min, max));
        }

        [Fact]
        public void ModelBox_IsTheMeshBoundsWithTheMargin()
        {
            var box = BoxOf(Tree());

            // The largest side is 10 yalms: a tenth of it is more than the minimum margin.
            Assert.Equal(new Vector3(-4f, -11f, -4f), box.Min);
            Assert.Equal(new Vector3(4f, 1f, 4f), box.Max);
        }

        [Fact]
        public void SmallModel_KeepsTheMinimumBox()
        {
            var position = new Vector3(5f, 1f, 7f);
            var tiny = Model(new Vector3(-0.005f, -0.01f, -0.005f), new Vector3(0.005f, 0f, 0.005f));

            var (min, max) = EntityRenderer.WorldCullBox(BoxOf(tiny), ModelToWorld(position), position);

            // Only the quarter-yalm margin under its feet reaches past the minimum box.
            Assert.Equal(position + new Vector3(-1f, -EntityRenderer.CullMarginYalms, -1f), min);
            Assert.Equal(position + EntityRenderer.MinimumCullBoxMax, max);
        }

        [Fact]
        public void NoModel_TakesTheMinimumBox()
        {
            var position = new Vector3(5f, 1f, 7f);

            var (min, max) = EntityRenderer.WorldCullBox(null, ModelToWorld(position), position);

            Assert.Equal((position + EntityRenderer.MinimumCullBoxMin, position + EntityRenderer.MinimumCullBoxMax), (min, max));
        }

        [Fact]
        public void LongModel_TurnsWithItsHeading()
        {
            // 20 yalms nose to tail along the model's X (its front), 2 wide: an airship or a wyrm.
            var box = BoxOf(Model(new Vector3(-10f, -4f, -1f), new Vector3(10f, 0f, 1f)));

            var (alongMin, alongMax) = EntityRenderer.WorldCullBox(box, ModelToWorld(Vector3.Zero), Vector3.Zero);
            var (turnedMin, turnedMax) = EntityRenderer.WorldCullBox(box, ModelToWorld(Vector3.Zero, headingRadians: MathF.PI / 2f), Vector3.Zero);

            // 20 by 2 with a 2-yalm margin (a tenth of 20) on every side.
            Assert.Equal(24f, alongMax.X - alongMin.X, 3);
            Assert.Equal(6f, alongMax.Z - alongMin.Z, 3);
            Assert.Equal(24f, turnedMax.Z - turnedMin.Z, 3);
            Assert.Equal(6f, turnedMax.X - turnedMin.X, 3);
        }

        [Fact]
        public void ModelBox_ScalesWithTheEntity()
        {
            var (min, max) = EntityRenderer.WorldCullBox(BoxOf(Tree()), ModelToWorld(Vector3.Zero, scale: 2f), Vector3.Zero);

            Assert.Equal(22f, max.Y, 3);
            Assert.Equal(-2f, min.Y, 3);
            Assert.Equal(16f, max.X - min.X, 3);
        }

        /// <summary>A one-joint skeleton at its origin.</summary>
        private static Skeleton OneJoint() => new(new List<SkeletonJoint> { new(-1, Quaternion.Identity, Vector3.Zero) });

        /// <summary>An idle loop that holds joint 0 <paramref name="lift"/> yalms up (raw model space is Y down).</summary>
        private static AnimationClip Hover(float lift) => new()
        {
            Name = "idl0",
            NumFrames = 2,
            KeyFrameDuration = 1f,
            Tracks = new Dictionary<int, BoneAnimationTrack>
            {
                [0] = new BoneAnimationTrack
                {
                    JointIndex = 0,
                    Rotations = new[] { Quaternion.Identity, Quaternion.Identity },
                    Translations = new[] { new Vector3(0f, -lift, 0f), new Vector3(0f, -lift, 0f) },
                    Scales = new[] { Vector3.One, Vector3.One },
                },
            },
        };

        [Fact]
        public void IdleLift_GrowsTheBox()
        {
            // One joint the idle loop lifts 3 yalms, as a flyer hovers.
            var skeleton = OneJoint();
            var idle = Hover(3f);
            var bird = Model(new Vector3(-0.5f, -1f, -0.5f), new Vector3(0.5f, 0f, 0.5f), skeleton);

            var motion = EntityRenderer.SampleIdleMotion(skeleton, idle, new SkeletonPoseEvaluator.PoseBuffer());
            var box = EntityRenderer.ModelCullBox(bird, motion);

            // The mesh's top at 1 yalm rises with the joint to 4 and its feet stay, plus a tenth of the 4 yalms.
            Assert.Equal(-4.4f, box.Min.Y, 3);
            Assert.Equal(0.4f, box.Max.Y, 3);
        }

        [Fact]
        public void IdleMotion_WithoutAnIdle_IsTheBindPose()
        {
            var skeleton = new Skeleton(new List<SkeletonJoint>
            {
                new(-1, Quaternion.Identity, Vector3.Zero),
                new(0, Quaternion.Identity, new Vector3(0f, -2f, 0f)),
            });

            var motion = EntityRenderer.SampleIdleMotion(skeleton, idle: null, new SkeletonPoseEvaluator.PoseBuffer());

            Assert.Equal((new Vector3(0f, -2f, 0f), Vector3.Zero), (motion.BindMin, motion.BindMax));
            Assert.Equal((motion.BindMin, motion.BindMax), (motion.IdleMin, motion.IdleMax));
        }

        [Fact]
        public void RideBox_HoldsTheMountWhereItIsDrawn()
        {
            // A rider raised 1.2 yalms onto its seat, and a mount 3 long and 2.5 tall at ride scale 1.2, leaving 3 yalms ahead,
            // on an entity drawn at scale 2 facing heading 0.3.
            var rider = new EntityRenderer.ModelBox(new Vector3(-0.5f, -2f, -0.5f), new Vector3(0.5f, 0f, 0.5f));
            var mount = new EntityRenderer.ModelBox(new Vector3(-1.5f, -2.5f, -0.5f), new Vector3(1.5f, 0f, 0.5f));
            var seat = Matrix4x4.CreateTranslation(0f, -1.2f, 0f);
            const float mountScale = 1.2f, forward = 3f, drawScale = 2f, heading = 0.3f;
            var position = new Vector3(10f, 0f, 20f);

            var ride = EntityRenderer.RideCullBox(rider, mount, seat, mountScale, forward, drawScale);
            var (min, max) = EntityRenderer.WorldCullBox(ride, ModelToWorld(position, drawScale, heading), position);

            // Where DrawMount draws it: given the entity's size scale and heading.
            var sizeHeading = Matrix4x4.CreateScale(drawScale) * Matrix4x4.CreateRotationY(-heading - MathF.PI);
            var (drawn, _) = EntityRenderer.MountPlacement(mountScale, forward, sizeHeading, position);
            var (mountMin, mountMax) = BoxBounds.Transform(mount.Min, mount.Max, drawn);
            var (riderMin, riderMax) = BoxBounds.Transform(rider.Min, rider.Max, seat * ModelToWorld(position, drawScale, heading));

            // It holds the drawn rider and mount, and, turned as one box, is at most a quarter yalm larger on any side.
            var drawnMin = Vector3.Min(Vector3.Min(mountMin, riderMin), position + EntityRenderer.MinimumCullBoxMin);
            var drawnMax = Vector3.Max(Vector3.Max(mountMax, riderMax), position + EntityRenderer.MinimumCullBoxMax);
            Assert.Equal(min, Vector3.Min(min, drawnMin));
            Assert.Equal(max, Vector3.Max(max, drawnMax));
            Assert.True(Vector3.Distance(min, drawnMin) < 0.25f && Vector3.Distance(max, drawnMax) < 0.25f, $"{min} {max} against {drawnMin} {drawnMax}");
        }

        [Fact]
        public void MountPlacement_RunsALeavingMountAheadAlongItsHeading()
        {
            // Heading 0 faces display -X (the renderer's turn of -heading - pi); a size scale of 2 doesn't scale the run.
            var sizeHeading = Matrix4x4.CreateScale(2f) * Matrix4x4.CreateRotationY(-MathF.PI);

            var (_, position) = EntityRenderer.MountPlacement(1.2f, 3f, sizeHeading, new Vector3(10f, 0f, 20f));

            Assert.Equal(7f, position.X, 4);
            Assert.Equal(20f, position.Z, 4);
        }

        private static readonly EntityRenderer.ModelBox RideBox = new(new Vector3(-2f), new Vector3(2f));
        private static readonly EntityRenderer.ModelBox OwnBox = new(new Vector3(-1f), new Vector3(1f));

        [Fact]
        public void CullBoxFor_ARiderWithARideBox_TakesIt() =>
            Assert.Equal(((EntityRenderer.ModelBox?)RideBox, false), EntityRenderer.CullBoxFor(rides: true, departing: false, RideBox, OwnBox));

        [Fact]
        public void CullBoxFor_ARiderWithoutARideBox_IsDrawnUntested() =>
            Assert.Equal(((EntityRenderer.ModelBox?)null, true), EntityRenderer.CullBoxFor(rides: true, departing: false, rideBox: null, OwnBox));

        [Fact]
        public void CullBoxFor_ALeavingMount_IsDrawnUntestedWhateverItsRideBox() =>
            Assert.Equal(((EntityRenderer.ModelBox?)null, true), EntityRenderer.CullBoxFor(rides: true, departing: true, RideBox, OwnBox));

        [Fact]
        public void CullBoxFor_OnFoot_TakesItsOwnBoxWhateverRideBoxIsLeft() =>
            Assert.Equal(((EntityRenderer.ModelBox?)OwnBox, false), EntityRenderer.CullBoxFor(rides: false, departing: false, RideBox, OwnBox));

        [Fact]
        public void CullBoxFor_NoModel_TakesTheMinimumBox()
        {
            Assert.Equal(((EntityRenderer.ModelBox?)null, false), EntityRenderer.CullBoxFor(rides: false, departing: false, rideBox: null, modelBox: null));
            Assert.Equal(((EntityRenderer.ModelBox?)null, false), EntityRenderer.CullBoxFor(rides: true, departing: true, rideBox: null, modelBox: null));
        }

        [Fact]
        public void RideBoxToKeep_OnFoot_KeepsNone() =>
            Assert.Null(EntityRenderer.RideBoxToKeep(rides: false, RideBox, OwnBox));

        [Fact]
        public void RideBoxToKeep_TheRideDrawn_KeepsIt() =>
            Assert.Equal(RideBox, EntityRenderer.RideBoxToKeep(rides: true, RideBox, OwnBox));

        [Fact]
        public void RideBoxToKeep_ARideNotPosed_KeepsTheRidersOwnBox() =>
            Assert.Equal(OwnBox, EntityRenderer.RideBoxToKeep(rides: true, drawnRide: null, OwnBox));

        [Fact]
        public void RideBoxToKeep_ARiderWithoutAModel_KeepsNone() =>
            Assert.Null(EntityRenderer.RideBoxToKeep(rides: true, drawnRide: null, riderBox: null));

        [Fact]
        public void IdleInsideTheBindPose_DoesNotShrinkTheBox()
        {
            // An idle that crouches: its joints stay inside their bind-pose extent on every side.
            var motion = new EntityRenderer.IdleMotion(new Vector3(-1f, -2f, -1f), new Vector3(1f, 0f, 1f),
                new Vector3(-0.5f, -1f, -0.5f), new Vector3(0.5f, -0.5f, 0.5f));
            var tree = Tree();

            Assert.Equal(BoxOf(tree), EntityRenderer.ModelCullBox(tree, motion));
        }

        [Fact]
        public void SharedIdleMotion_SamplesASkeletonAndIdleOnce()
        {
            // Two gear looks of one race: the same skeleton and idle clip.
            var skeleton = OneJoint();
            var idle = Hover(3f);
            var sampled = new EntityRenderer.IdleMotionSamples();
            var pose = new SkeletonPoseEvaluator.PoseBuffer();

            var first = EntityRenderer.SharedIdleMotion(sampled, skeleton, idle, pose);
            var second = EntityRenderer.SharedIdleMotion(sampled, skeleton, idle, pose);

            Assert.Single(sampled.ByIdle);
            Assert.Equal(first, second);
            Assert.Equal(-3f, first.IdleMin.Y, 4);
        }

        [Fact]
        public void SharedIdleMotion_ADifferentIdle_IsSampledOnItsOwn()
        {
            var skeleton = OneJoint();
            var sampled = new EntityRenderer.IdleMotionSamples();
            var pose = new SkeletonPoseEvaluator.PoseBuffer();

            var hover = EntityRenderer.SharedIdleMotion(sampled, skeleton, Hover(3f), pose);
            var still = EntityRenderer.SharedIdleMotion(sampled, skeleton, idle: null, pose);

            Assert.Single(sampled.ByIdle);
            Assert.NotNull(sampled.WithoutIdle);
            Assert.Equal(-3f, hover.IdleMin.Y, 4);
            Assert.Equal(0f, still.IdleMin.Y, 4);
        }

        /// <summary>#1409: a race's skeleton outlives its motion sets, so its samplings must not keep their old clips.</summary>
        [Fact]
        public void SharedIdleMotion_DoesNotKeepTheClipsOfDroppedMotionSets()
        {
            var skeleton = OneJoint();
            var sampled = new EntityRenderer.IdleMotionSamples();
            var pose = new SkeletonPoseEvaluator.PoseBuffer();
            var dropped = new List<WeakReference>();
            for (int i = 0; i < 5; i++) dropped.Add(SampleAndDrop(sampled, skeleton, pose));

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.All(dropped, clip => Assert.False(clip.IsAlive));
            Assert.Empty(sampled.ByIdle);
            GC.KeepAlive(skeleton);
        }

        /// <summary>Samples a new idle clip in a frame of its own, so nothing on the test's stack keeps it.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static WeakReference SampleAndDrop(EntityRenderer.IdleMotionSamples sampled, Skeleton skeleton, SkeletonPoseEvaluator.PoseBuffer pose)
        {
            var idle = Hover(3f);
            EntityRenderer.SharedIdleMotion(sampled, skeleton, idle, pose);
            return new WeakReference(idle);
        }
    }
}

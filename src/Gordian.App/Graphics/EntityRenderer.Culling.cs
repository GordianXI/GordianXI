// src/Gordian.App/Graphics/EntityRenderer.Culling.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Engine.Graphics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The box each entity is frustum-culled against (#752): its model's own box (<see cref="ModelCullBox"/>), turned, scaled
    /// and placed with the model's own transform, never smaller than the minimum box at its feet
    /// (<see cref="MinimumCullBoxMin"/>). A mounted entity's box also holds its mount. Name plates, shadows and blur auras are
    /// queued only for an entity that passes this test.
    /// </summary>
    public sealed partial class EntityRenderer
    {
        /// <summary>
        /// A box in raw model space (Y down, as <see cref="EntityModel.MinBounds"/>), about the model's origin and at its
        /// authored size.
        /// </summary>
        internal readonly record struct ModelBox(Vector3 Min, Vector3 Max)
        {
            /// <summary>The smallest box holding both.</summary>
            public ModelBox Union(in ModelBox other) => new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));

            /// <summary>The axis-aligned box holding this one moved by <paramref name="transform"/>.</summary>
            public ModelBox Transform(in Matrix4x4 transform)
            {
                var (min, max) = BoxBounds.Transform(Min, Max, transform);
                return new ModelBox(min, max);
            }
        }

        /// <summary>
        /// Where a skeleton's joints reach in raw model space (Y down): in the bind pose, and over its idle loop (the bind
        /// pose again for a model without one).
        /// </summary>
        internal readonly record struct IdleMotion(Vector3 BindMin, Vector3 BindMax, Vector3 IdleMin, Vector3 IdleMax);

        /// <summary>
        /// The least box an entity is culled against, about its feet in display space (yalms, Y up), whatever its model: a
        /// model smaller than this, a Home Point's one-triangle body (<see cref="EntityModel.HasNoBody"/>) among them, is
        /// culled against this box.
        /// </summary>
        internal static readonly Vector3 MinimumCullBoxMin = new(-1.0f, -0.2f, -1.0f);

        /// <summary>The top corner of <see cref="MinimumCullBoxMin"/>'s box.</summary>
        internal static readonly Vector3 MinimumCullBoxMax = new(1.0f, 2.2f, 1.0f);

        /// <summary>
        /// The least a model's cull box reaches beyond its posed bounds on every side (yalms, before the entity's size scale),
        /// for limbs and props a motion swings further than its idle loop does. PROVISIONAL: no retail measurement (#752).
        /// </summary>
        internal const float CullMarginYalms = 0.25f;

        /// <summary>
        /// The margin as a share of the model's largest side, when that is more than <see cref="CullMarginYalms"/>: a large
        /// monster's swing reaches further than a small one's. PROVISIONAL: no retail measurement (#752).
        /// </summary>
        internal const float CullMarginShare = 0.1f;

        /// <summary>Poses sampled across a model's idle loop (<see cref="SampleIdleMotion"/>).</summary>
        private const int IdleSamples = 32;

        /// <summary>Each skinned model's <see cref="IdleMotion"/>, looked up the first time it is needed.</summary>
        private readonly ConditionalWeakTable<EntityModel, StrongBox<IdleMotion>> _idleMotionByModel = new();

        /// <summary>
        /// The <see cref="IdleMotion"/>s sampled for each skeleton, by idle clip: every look of a race (each gear set its own
        /// model) shares its race's skeleton and clips, so one sampling serves them all. Usually one entry per skeleton.
        /// </summary>
        private readonly ConditionalWeakTable<Skeleton, IdleMotionSamples> _idleMotionBySkeleton = new();

        /// <summary>
        /// One skeleton's samplings. The clips are held weakly (#1409): a race's skeleton lives as long as the client, but its
        /// motion sets are dropped and built again with new clips, and a sampling must not keep the old ones.
        /// </summary>
        internal sealed class IdleMotionSamples
        {
            /// <summary>The sampling without an idle clip (the bind pose).</summary>
            public StrongBox<IdleMotion>? WithoutIdle { get; set; }

            public ConditionalWeakTable<AnimationClip, StrongBox<IdleMotion>> ByIdle { get; } = new();
        }

        /// <summary>The pose the idle loop is sampled into (render thread only).</summary>
        private readonly SkeletonPoseEvaluator.PoseBuffer _idlePose = new();

        /// <summary>
        /// The cull box of each mounted entity, rider and mount together (<see cref="RideCullBox"/>): from the last frame it
        /// was drawn, since the test comes before the ride is posed.
        /// </summary>
        private readonly Dictionary<uint, ModelBox> _rideCullBoxes = new();

        /// <summary>A skinned model's <see cref="IdleMotion"/>, cached per model.</summary>
        private IdleMotion IdleMotionOf(EntityModel model)
        {
            if (_idleMotionByModel.TryGetValue(model, out var cached)) return cached.Value;
            var skeleton = model.Skeleton!;
            var idle = NpcStanceResolver.ResolveTargetClip(model, AnimationCategory.Idle);
            var motion = SharedIdleMotion(_idleMotionBySkeleton.GetOrCreateValue(skeleton), skeleton, idle, _idlePose);
            _idleMotionByModel.AddOrUpdate(model, new StrongBox<IdleMotion>(motion));
            return motion;
        }

        /// <summary>
        /// <paramref name="skeleton"/>'s <see cref="IdleMotion"/> over <paramref name="idle"/>: the one already in
        /// <paramref name="sampled"/> (the skeleton's samplings, by idle clip), else sampled into <paramref name="pose"/> and
        /// added to it.
        /// </summary>
        internal static IdleMotion SharedIdleMotion(IdleMotionSamples sampled, Skeleton skeleton,
            AnimationClip? idle, SkeletonPoseEvaluator.PoseBuffer pose)
        {
            if (idle == null) return (sampled.WithoutIdle ??= new StrongBox<IdleMotion>(SampleIdleMotion(skeleton, null, pose))).Value;
            if (sampled.ByIdle.TryGetValue(idle, out var known)) return known.Value;
            var motion = SampleIdleMotion(skeleton, idle, pose);
            sampled.ByIdle.Add(idle, new StrongBox<IdleMotion>(motion));
            return motion;
        }

        /// <summary>
        /// Where <paramref name="skeleton"/>'s joints reach in the bind pose and over <paramref name="idle"/>, sampled at
        /// <see cref="IdleSamples"/> points into <paramref name="pose"/>.
        /// </summary>
        internal static IdleMotion SampleIdleMotion(Skeleton skeleton, AnimationClip? idle, SkeletonPoseEvaluator.PoseBuffer pose)
        {
            var (bindMin, bindMax) = JointExtent(SkeletonPoseEvaluator.EvaluatePose(skeleton, null, 0f, loop: false, into: pose).Translations);
            if (idle == null) return new IdleMotion(bindMin, bindMax, bindMin, bindMax);
            Vector3 idleMin = new(float.MaxValue), idleMax = new(float.MinValue);
            for (int i = 0; i < IdleSamples; i++)
            {
                var sample = SkeletonPoseEvaluator.EvaluatePose(skeleton, idle, i * idle.DurationSeconds / IdleSamples, loop: true, into: pose);
                var (min, max) = JointExtent(sample.Translations);
                idleMin = Vector3.Min(idleMin, min);
                idleMax = Vector3.Max(idleMax, max);
            }
            return new IdleMotion(bindMin, bindMax, idleMin, idleMax);
        }

        /// <summary>A model's cull box (<see cref="ModelCullBox"/>), from its cached idle motion.</summary>
        private ModelBox CullBox(EntityModel model) =>
            ModelCullBox(model, model.Skeleton is { Count: > 0 } ? IdleMotionOf(model) : null);

        /// <summary>
        /// A model's cull box: its bind-pose mesh bounds, grown by as far as its joints reach past their bind-pose extent
        /// over the idle loop (<paramref name="motion"/>: flyers hover in their idle, a Colibri's bind pose tops out at 0.71
        /// yalms against 2.11-2.29 idling), then by the margin (<see cref="CullMarginYalms"/>, <see cref="CullMarginShare"/>).
        /// </summary>
        internal static ModelBox ModelCullBox(EntityModel model, IdleMotion? motion)
        {
            var min = model.MinBounds;
            var max = model.MaxBounds;
            if (motion is { } m)
            {
                min += Vector3.Min(Vector3.Zero, m.IdleMin - m.BindMin);
                max += Vector3.Max(Vector3.Zero, m.IdleMax - m.BindMax);
            }
            var size = max - min;
            float margin = MathF.Max(CullMarginYalms, CullMarginShare * MathF.Max(size.X, MathF.Max(size.Y, size.Z)));
            return new ModelBox(min - new Vector3(margin), max + new Vector3(margin));
        }

        /// <summary>
        /// The cull box of a mounted entity: the <paramref name="rider"/>'s box moved onto its seat (<paramref name="riderShift"/>)
        /// with the <paramref name="mount"/>'s at <paramref name="mountScale"/> and, for a mount leaving after a dismount,
        /// <paramref name="forwardYalms"/> ahead (yalms in the world, which the entity's <paramref name="drawScale"/> does not
        /// scale), in the rider's raw model space.
        /// </summary>
        internal static ModelBox RideCullBox(in ModelBox rider, in ModelBox mount, in Matrix4x4 riderShift, float mountScale,
            float forwardYalms, float drawScale)
        {
            var mountPlacement = Matrix4x4.CreateScale(mountScale) * Matrix4x4.CreateTranslation(forwardYalms / drawScale, 0f, 0f);
            return rider.Transform(riderShift).Union(mount.Transform(mountPlacement));
        }

        /// <summary>
        /// The box an entity is culled against this frame, from its kept ride box (<paramref name="rideBox"/>) and its own
        /// model's (<paramref name="modelBox"/>): a rider its ride box, a model its own, no model the minimum box (null). An
        /// entity with a model is drawn without the test (<c>DrawUntested</c>) while its mount leaves after a dismount
        /// (<paramref name="departing"/>: it runs up to 10 yalms ahead in a few seconds, <c>MountTransitions</c>), and while
        /// it rides with no ride box yet (just seen, or mounted while culled), which makes one, so its mount can't pop at the
        /// screen edge.
        /// </summary>
        internal static (ModelBox? Box, bool DrawUntested) CullBoxFor(bool rides, bool departing, ModelBox? rideBox, ModelBox? modelBox)
        {
            if (departing && modelBox != null) return (null, true);
            if (rides && rideBox != null) return (rideBox, false);
            if (rides && modelBox != null) return (null, true);
            return (modelBox, false);
        }

        /// <summary>
        /// The ride box to keep for an entity's next frames after drawing it: none when it doesn't ride; else the ride drawn
        /// (<paramref name="drawnRide"/>), or, for a ride that could not be posed (its mount didn't load), the rider's own
        /// box (none for a rider without a model, which <see cref="CullBoxFor"/> tests against the minimum box).
        /// </summary>
        internal static ModelBox? RideBoxToKeep(bool rides, ModelBox? drawnRide, ModelBox? riderBox) =>
            rides ? drawnRide ?? riderBox : null;

        /// <summary>
        /// Where an entity's cull box lies in display space: <paramref name="box"/> through its model-to-display transform
        /// (<paramref name="modelToWorld"/>: the flip to Y up, size scale, heading and position), never smaller than the minimum
        /// box at <paramref name="position"/>.
        /// </summary>
        internal static (Vector3 Min, Vector3 Max) WorldCullBox(in ModelBox? box, in Matrix4x4 modelToWorld, Vector3 position)
        {
            Vector3 min = position + MinimumCullBoxMin, max = position + MinimumCullBoxMax;
            if (box is not { } model) return (min, max);
            var placed = model.Transform(modelToWorld);
            return (Vector3.Min(min, placed.Min), Vector3.Max(max, placed.Max));
        }

        /// <summary>The box holding every joint position of a pose.</summary>
        private static (Vector3 Min, Vector3 Max) JointExtent(Vector3[] translations)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var t in translations)
            {
                min = Vector3.Min(min, t);
                max = Vector3.Max(max, t);
            }
            return (min, max);
        }
    }
}

// tests/Gordian.Core.Tests/Animation/BlendHandoverTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Tests.Resources;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// A step that starts while the previous step is still blending in blends out of the pose on screen, not out of the
    /// previous step's clip at full weight (#969: the turn routine's 15-tick walk step has a 30-tick blend-in, so its idle
    /// step takes over with the walk half blended in; retail shows a small shuffle, GordianXI showed a full stride).
    /// </summary>
    public class BlendHandoverTests
    {
        private const float Tick = 1f / 60f;
        private const float WalkDegrees = 60f;

        private static Skeleton TwoJoints() => new(new[]
        {
            new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero),
            new SkeletonJoint(0, Quaternion.Identity, new Vector3(0, -0.5f, 0)),
        });

        /// <summary>A clip holding joint 1 turned about Y by <paramref name="degrees"/>.</summary>
        private static AnimationClip Held(string name, float degrees)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f);
            var tracks = new Dictionary<int, BoneAnimationTrack>
            {
                [1] = new BoneAnimationTrack { JointIndex = 1, Rotations = Enumerable.Repeat(turn, 31).ToArray(), Translations = new Vector3[31] },
            };
            return new AnimationClip { Name = name, NumFrames = 31, KeyFrameDuration = 1f / 15f, Tracks = tracks };
        }

        private static float JointDegrees(EntityAnimationState state, Skeleton skeleton)
        {
            var rot = state.EvaluatePose(skeleton).Rotations[1];
            return 2f * MathF.Acos(Math.Clamp(MathF.Abs(rot.W), 0f, 1f)) * 180f / MathF.PI;
        }

        [Fact]
        public void AStepStartingMidBlend_BlendsOutOfThePoseOnScreen()
        {
            var model = new EntityModel { Name = "Turner" };
            model.Animations["idl"] = Held("idl", 0f);
            model.Animations["wlk"] = Held("wlk", WalkDegrees);
            // @tl0's shape (ROM/37/31): wlk? for 15 ticks, then idl? for 240, both blending in over 30, turn flag 0x10.
            model.RawMotionRoutines["@tl0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(255,
                MotionRoutineBuilder.PlayClip("wlk?", 15, 48, 30, 0, 0x1001),
                MotionRoutineBuilder.PlayClip("idl?", 240, 240, 30, 0, 0x1001)), "@tl0")!;
            model.RebuildMotionRoutines();
            var skeleton = TwoJoints();

            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotion, Routine = "@tl0", ReceivedTimestamp = Stopwatch.GetTimestamp() });

            var angles = new List<float>();
            for (int tick = 0; tick < 60; tick++)
            {
                state.Advance(Tick, AnimationCategory.Idle, 0, model);
                angles.Add(JointDegrees(state, skeleton));
            }

            // The walk never comes in past the share its 30-tick blend reached in its 15-tick step, about half.
            Assert.InRange(angles.Max(), WalkDegrees * 0.4f, WalkDegrees * 0.6f);
            // And the pose moves smoothly through the handover: no frame jumps.
            for (int i = 1; i < angles.Count; i++) Assert.True(MathF.Abs(angles[i] - angles[i - 1]) < 3f, $"tick {i}: {angles[i - 1]:0.0} -> {angles[i]:0.0}");
        }

        /// <summary>Three steps each shorter than its blend-in: every handover keeps the pose on screen, so nothing jumps.</summary>
        [Fact]
        public void StepsStartingInsideEarlierHandovers_KeepThePoseOnScreen()
        {
            var model = new EntityModel { Name = "Chain" };
            model.Animations["idl"] = Held("idl", 0f);
            model.Animations["aa0"] = Held("aa0", 60f);
            model.Animations["bb0"] = Held("bb0", -60f);
            model.Animations["cc0"] = Held("cc0", 30f);
            model.RawMotionRoutines["chn0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(120,
                MotionRoutineBuilder.PlayClip("aa0?", 6, 6, 30, 0, 1),
                MotionRoutineBuilder.PlayClip("bb0?", 6, 6, 30, 0, 1),
                MotionRoutineBuilder.PlayClip("cc0?", 108, 108, 30, 0, 1)), "chn0")!;
            model.RebuildMotionRoutines();
            var skeleton = TwoJoints();

            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotion, Routine = "chn0", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            float previous = JointDegrees(state, skeleton);
            for (int tick = 0; tick < 50; tick++)
            {
                state.Advance(Tick, AnimationCategory.Idle, 0, model);
                float now = JointDegrees(state, skeleton);
                Assert.True(MathF.Abs(now - previous) < 4f, $"tick {tick}: {previous:0.0} -> {now:0.0}");
                previous = now;
            }
        }

        /// <summary>
        /// The under clip's joints count in the blend: a joint only the under clip tracks blends from it toward the bind pose,
        /// and a joint only clipA tracks blends from the bind pose toward clipA.
        /// </summary>
        [Fact]
        public void UnderClip_TracksTheOtherClipLacks_BlendWithTheBindPose()
        {
            var skeleton = TwoJoints();
            var underOnly = Held("und", 90f);
            var empty = new AnimationClip { Name = "emp", NumFrames = 31, KeyFrameDuration = 1f / 15f, Tracks = new Dictionary<int, BoneAnimationTrack>() };

            var halfUnder = SkeletonPoseEvaluator.EvaluateBlendedPose(skeleton, empty, 0f, true, empty, 0f, true, 0f,
                underA: new SkeletonPoseEvaluator.UnderClip(underOnly, 0f, true, 0.5f));
            Assert.Equal(45f, Degrees(halfUnder.Rotations[1]), 1);

            var halfA = SkeletonPoseEvaluator.EvaluateBlendedPose(skeleton, underOnly, 0f, true, empty, 0f, true, 0f,
                underA: new SkeletonPoseEvaluator.UnderClip(empty, 0f, true, 0.5f));
            Assert.Equal(45f, Degrees(halfA.Rotations[1]), 1);
        }

        private static (EntityModel Model, EntityAnimationState State) TurningOnItsIdleStep(int ticks)
        {
            var model = new EntityModel { Name = "Turner" };
            model.Animations["idl"] = Held("idl", 0f);
            model.Animations["wlk"] = Held("wlk", WalkDegrees);
            model.RawMotionRoutines["@tl0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(255,
                MotionRoutineBuilder.PlayClip("wlk?", 15, 48, 30, 0, 0x1001),
                MotionRoutineBuilder.PlayClip("idl?", 240, 240, 30, 0, 0x1001)), "@tl0")!;
            model.RebuildMotionRoutines();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotion, Routine = "@tl0", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            for (int i = 0; i < ticks; i++) state.Advance(Tick, AnimationCategory.Idle, 0, model);
            return (model, state);
        }

        /// <summary>
        /// #969: a turn routine stopped on its idle step (0x70's TurnCancel) leaves that idle playing, looping, with no
        /// restart and no new clip in the trace (retail carries Gondebaud's idle on from @tl0's end to tlk0).
        /// </summary>
        [Fact]
        public void TurnRoutineStoppedOnItsIdleStep_CarriesTheIdleOn()
        {
            var (model, state) = TurningOnItsIdleStep(40);
            var idle = state.CurrentClip;
            Assert.Equal("idl", idle?.Name);
            float elapsed = state.ElapsedSeconds;
            var traces = new List<MotionTrace>();
            state.AttachTrace(traces.Add);
            traces.Clear();

            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotionStop, Routine = "@tl0", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            state.Advance(Tick, AnimationCategory.Idle, 0, model);

            Assert.Null(state.ActiveRequest);
            Assert.Same(idle, state.CurrentClip);
            Assert.True(state.ElapsedSeconds > elapsed);
            Assert.True(state.LoopsCurrentClip);
            Assert.True(!traces.Any(t => t.Part == MotionTracePart.Clip), string.Join("; ", traces));
            Assert.Equal(MotionEndReason.Finished, Assert.Single(traces, t => t.Part == MotionTracePart.Routine).Why);

            // From here the idle is traced as looping: its loops are reported, so the capture gate can settle on it.
            for (int i = 0; i < 1000; i++) state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.True(traces.Any(t => t.Part == MotionTracePart.Clip && t.Kind == MotionTraceKind.Looped), string.Join("; ", traces) + $" elapsed {state.ElapsedSeconds} clip {state.CurrentClip?.DurationSeconds}");
            Assert.DoesNotContain(traces, t => t.Part == MotionTracePart.Clip && t.Kind != MotionTraceKind.Looped);
        }

        /// <summary>#969: the idle a TurnCancel left playing goes back to the stance at the event's end (an unnamed stop).</summary>
        [Fact]
        public void CarriedOnTurnIdle_ReturnsToTheStanceWhenTheEventEnds()
        {
            var (model, state) = TurningOnItsIdleStep(40);
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotionStop, Routine = "@tl0", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            var carried = state.CurrentClip;
            float elapsed = state.ElapsedSeconds;

            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotionStop, Routine = string.Empty, ReceivedTimestamp = Stopwatch.GetTimestamp() });
            state.Advance(Tick, AnimationCategory.Idle, 0, model);

            Assert.NotNull(carried);
            Assert.True(state.ElapsedSeconds < elapsed, "the stance starts again");
        }

        /// <summary>#969: a stop that is not 0x70's TurnCancel (the event's end, 0x5E) returns a turn routine to the stance.</summary>
        [Fact]
        public void TurnRoutineStoppedByAnUnnamedStop_ReturnsToTheStance()
        {
            var (model, state) = TurningOnItsIdleStep(40);
            var traces = new List<MotionTrace>();
            state.AttachTrace(traces.Add);
            traces.Clear();

            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotionStop, Routine = string.Empty, ReceivedTimestamp = Stopwatch.GetTimestamp() });
            state.Advance(Tick, AnimationCategory.Idle, 0, model);

            Assert.Null(state.ActiveRequest);
            Assert.Equal(MotionEndReason.Stopped, Assert.Single(traces, t => t.Part == MotionTracePart.Routine).Why);
            Assert.Contains(traces, t => t.Part == MotionTracePart.Clip && t.Kind == MotionTraceKind.Started);
        }

        /// <summary>#969: a turn routine that plays its idle step to the end restarts the idle, as retail does after the player's @tr0.</summary>
        [Fact]
        public void TurnRoutinePlayedToItsEnd_RestartsTheIdle()
        {
            var (model, state) = TurningOnItsIdleStep(250);
            var traces = new List<MotionTrace>();
            state.AttachTrace(traces.Add);
            traces.Clear();
            for (int i = 0; i < 10; i++) state.Advance(Tick, AnimationCategory.Idle, 0, model);

            Assert.Null(state.ActiveRequest);
            Assert.Contains(traces, t => t.Part == MotionTracePart.Clip && t.Kind == MotionTraceKind.Started);
            Assert.True(state.ElapsedSeconds < 0.2f);
        }

        private static float Degrees(Quaternion rot) => 2f * MathF.Acos(Math.Clamp(MathF.Abs(rot.W), 0f, 1f)) * 180f / MathF.PI;
    }
}

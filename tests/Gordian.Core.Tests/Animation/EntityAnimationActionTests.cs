// tests/Gordian.Core.Tests/Animation/EntityAnimationActionTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Tests.Resources;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    public class EntityAnimationActionTests
    {
        private const float Tick = 1f / 60f;

        private sealed class CountingSink : IActionHitSink
        {
            public int Deliveries { get; private set; }
            public void DeliverHits(ActionRequest request, int first, int count) => Deliveries++;
        }

        private static AnimationClip Clip(string name, float seconds) => new()
        {
            Name = name,
            KeyFrameDuration = 1f,
            NumFrames = (int)(seconds * 30f) + 1
        };

        /// <summary>A model with the stance clips, the given extra clips and the given Section 0x07 routines.</summary>
        private static EntityModel Model(IEnumerable<(string Name, float Seconds)> clips, params (string Name, byte[] Payload)[] routines)
        {
            var model = new EntityModel { Name = "Test" };
            foreach (var name in new[] { "idl", "btl", "wlk", "run" }) model.Animations[name] = Clip(name, 1f);
            foreach (var (name, seconds) in clips) model.Animations[name] = Clip(name, seconds);
            foreach (var (name, payload) in routines) model.RawMotionRoutines[name] = MotionRoutineDecoder.Decode(payload, name)!;
            model.RebuildMotionRoutines();
            return model;
        }

        private static (string, byte[]) Swing(string name, string clip, int total, int hitTick) =>
            (name, MotionRoutineBuilder.Routine(total,
                MotionRoutineBuilder.PlayClip(clip + "?", hitTick, total, 12, 20, 1),
                MotionRoutineBuilder.Link(0x03, "dada", total - hitTick)));

        private static ActionRequest Request(ActionMotion motion, IActionHitSink? sink = null, string routine = "", long? received = null) => new()
        {
            Motion = motion,
            Routine = routine,
            Hits = sink != null ? [new ActionHit(2, default)] : [],
            Sink = sink,
            ReceivedTimestamp = received ?? Stopwatch.GetTimestamp()
        };

        private static void Run(EntityAnimationState state, EntityModel model, AnimationCategory category, int ticks)
        {
            for (int i = 0; i < ticks; i++) state.Advance(Tick, category, 0, model);
        }

        private static ActionRequest ScriptGesture(string routine) => new()
        {
            Motion = ActionMotion.EventMotion,
            Routine = routine,
            IsScriptGesture = true,
            ReceivedTimestamp = Stopwatch.GetTimestamp(),
        };

        /// <summary>
        /// A script's event gesture shows its tick 0 on the frame it starts and plays from the next (#966); a swing and an
        /// event gesture no script asked for advance on their start frame as before.
        /// </summary>
        [Fact]
        public void EventMotion_ShowsTickZeroOnItsStartFrame()
        {
            var model = Model([("at0", 2f)], Swing("ati0", "at0", 120, 60));
            var bank = new EventMotionBank(32174, [Clip("tl10", 0.6f)],
                [MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(40, MotionRoutineBuilder.PlayClip("tl1?", 0, 40, 4, 4, 1)), "tlk0")!]);
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.AddEventMotionBank(bank);

            state.EnqueueAction(ScriptGesture("tlk0"));
            state.Advance(2 * Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("tlk0", state.ActiveRoutine!.Name);
            Assert.Equal(0f, state.ActionTicks);
            state.Advance(2 * Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal(2f, state.ActionTicks, 3);

            // A swing, and an event gesture no script asked for (a mount transition, another character's emote), advance on it.
            foreach (var request in new[] { Request(ActionMotion.Swing), Request(ActionMotion.EventMotion, routine: "tlk0") })
            {
                var other = new EntityAnimationState();
                other.Advance(0f, AnimationCategory.Idle, 0, model);
                other.AddEventMotionBank(bank);
                other.EnqueueAction(request);
                other.Advance(2 * Tick, AnimationCategory.Idle, 0, model);
                Assert.True(other.ActionTicks > 0f);
            }
        }

        /// <summary>
        /// Two loaded banks can hold a routine of one name: the bank loaded last wins, one loaded again included (#456, Tenzen's
        /// second <c>odo0</c> in Upper Jeuno event 10221).
        /// </summary>
        [Fact]
        public void AddEventMotionBank_LoadedAgain_IsTheOneItsRoutinePlaysFrom()
        {
            static EventMotionBank Bank(int file, string clip, int ticks) => new(file, [Clip(clip, ticks / 60f)],
                [MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(ticks, MotionRoutineBuilder.PlayClip(clip[..3] + "?", 0, ticks, 4, 4, 1)), "odo0")!]);
            EventMotionBank first = Bank(32531, "sc00", 160), second = Bank(49797, "aaf0", 112);
            var state = new EntityAnimationState();

            Assert.True(state.AddEventMotionBank(first));
            Assert.True(state.AddEventMotionBank(second));
            Assert.Equal(112, state.GetRoutineFrames("odo0"));
            Assert.False(state.AddEventMotionBank(first)); // not new: its motion read is not waited for again
            Assert.Equal(160, state.GetRoutineFrames("odo0"));
            Assert.Equal(new[] { second, first }, state.EventMotionBanks);
        }

        /// <summary>
        /// An event gesture that replaces another blends from the looping clip as it plays (#968): the looping clip, long past
        /// its own length, blends on as a loop instead of jumping to its last frame; one played once blends from where it holds.
        /// </summary>
        [Fact]
        public void EventMotion_ReplacingALoopingGesture_BlendsFromTheLoopAsItPlays()
        {
            var model = Model([]);
            var bank = new EventMotionBank(32174, [Clip("tk00", 0.5f), Clip("kn00", 0.5f), Clip("or00", 0.6f)],
            [
                MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(30, MotionRoutineBuilder.PlayClip("tk0?", 0, 30, 0, 0, 0)), "tlk0")!,
                MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(30, MotionRoutineBuilder.PlayClip("kn0?", 0, 30, 0, 0, 1)), "kesu")!,
                MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(36, MotionRoutineBuilder.PlayClip("or0?", 0, 36, 10, 0, 1)), "oro0")!,
            ]);
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.AddEventMotionBank(bank);

            state.EnqueueAction(ScriptGesture("tlk0"));
            Run(state, model, AnimationCategory.Idle, 100); // the 30-tick talk clip, three loops and more in
            float elapsed = state.ElapsedSeconds;
            Assert.True(elapsed > 1.5f);

            state.EnqueueAction(ScriptGesture("oro0"));
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("tk00", state.PreviousClip!.Name);
            Assert.True(state.PreviousClipLoops);
            Assert.Equal(elapsed + Tick, state.PreviousElapsedSeconds, 4); // the talk loop plays on through the start frame
            Assert.Equal(0f, state.BlendWeight); // tick 0 of the blend on the start frame

            state.EnqueueAction(ScriptGesture("kesu"));
            Run(state, model, AnimationCategory.Idle, 3);
            state.EnqueueAction(ScriptGesture("oro0"));
            Run(state, model, AnimationCategory.Idle, 1);
            Assert.Equal("kn00", state.PreviousClip!.Name);
            Assert.False(state.PreviousClipLoops);
        }

        /// <summary>
        /// An event gesture (#165) plays from the event motion bank loaded onto the entity, with the bank's clip, cutting
        /// off the action that was playing; a named stop ends it.
        /// </summary>
        [Fact]
        public void EventMotion_PlaysFromTheBank_ReplacesTheAction_AndStopsByName()
        {
            var model = Model([("at0", 2f)], Swing("ati0", "at0", 120, 60));
            var bankRoutine = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(40, MotionRoutineBuilder.PlayClip("tl1?", 0, 40, 4, 4, 1)), "tlk0")!;
            var bank = new EventMotionBank(32174, [Clip("tl10", 0.6f)], [bankRoutine]);
            Assert.Equal(40, bank.GetRoutineFrames("tlk0"));

            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.EnqueueAction(Request(ActionMotion.Swing));
            Run(state, model, AnimationCategory.Idle, 5);
            Assert.Equal("at0", state.CurrentClip!.Name);

            state.AddEventMotionBank(bank);
            Assert.Equal(40, state.GetRoutineFrames("tlk0"));
            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "tlk0"));
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("tlk0", state.ActiveRoutine!.Name);
            Assert.Equal("tl10", state.CurrentClip!.Name);

            state.EnqueueAction(Request(ActionMotion.EventMotionStop, routine: "tlk0"));
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.False(state.IsPlayingAction);

            state.ClearEventMotionBanks();
            Assert.Equal(0, state.GetRoutineFrames("tlk0"));
        }

        /// <summary>
        /// #772: a spell's <c>main</c> waits (0x3C) on the caster's release <c>shwh</c> (1 tick, then the shared <c>wash</c>'s 60)
        /// before its target stage <c>tgt0</c>, so the result <c>tgt0</c> shows at once lands at 4 + 61. An action on several
        /// targets waits too, on its faster clock (#773: 0.72 of each tick), so the result lands at 47; the release's own clip
        /// is the same either way.
        /// </summary>
        [Fact]
        public void Presentation_WaitsOnTheRelease_OnTheFasterClockForSeveral()
        {
            var model = Model([("mw1", 1f)],
                ("shwh", MotionRoutineBuilder.Routine(1, MotionRoutineBuilder.Link(0x03, "sswh", 1), MotionRoutineBuilder.Link(0x3B, "wash", 0))),
                ("sswh", MotionRoutineBuilder.Routine(60, MotionRoutineBuilder.PlayClip("mw1?", 60, 60, 10, 20, 1))));
            var main = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(200,
                MotionRoutineBuilder.Link(0x3C, "shwh", 4), MotionRoutineBuilder.Link(0x03, "tgt0", 0)), "main")!;
            var tgt0 = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(20, MotionRoutineBuilder.Link(0x03, "mdam", 0)), "tgt0")!;
            var bank = new EventMotionBank(2801, [], [main, tgt0]);

            var one = bank.BuildOnModel(model, ActionAsset.MainRoutine)!;
            var several = bank.BuildOnModel(model, ActionAsset.MainRoutine, severalTargets: true)!;
            Assert.Equal(new[] { 65 }, one.HitTicks);
            Assert.Equal(new[] { 47 }, several.HitTicks); // 65 x 0.72 (#773)
            Assert.Equal(one.Segments, several.Segments);
            Assert.Same(one, bank.BuildOnModel(model, ActionAsset.MainRoutine));
            Assert.Same(several, bank.BuildOnModel(model, ActionAsset.MainRoutine, severalTargets: true));
        }

        /// <summary>
        /// #888: on the several-target clock a presentation's own clips speed up with it (Healing Ruby II's leap, file
        /// 49396: <c>wr10</c> from tick 68, <c>wr20</c> from 188); an actor's own clip between them starts on the faster
        /// clock too, so the steps stay in order, but keeps its length.
        /// </summary>
        [Fact]
        public void SeveralTargets_SpeedUpThePresentationsOwnClips()
        {
            var model = Model([("mw1", 1f)]);
            var main = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(320,
                MotionRoutineBuilder.PlayClip("wr00", 60, 68, 10, 0, 1),
                MotionRoutineBuilder.PlayClip("mw1?", 8, 60, 10, 10, 1),
                MotionRoutineBuilder.PlayClip("wr10", 120, 20, 0, 0, 6),
                MotionRoutineBuilder.PlayClip("wr20", 0, 76, 0, 20, 1)), "main")!;
            var own = new[] { "wr00", "wr10", "wr20" }.Select(n => new AnimationClip { Name = n, KeyFrameDuration = 1f, NumFrames = 11 }).ToArray();
            var bank = new EventMotionBank(49396, own, [main]);

            var one = bank.BuildOnModel(model, ActionAsset.MainRoutine)!.Segments;
            var several = bank.BuildOnModel(model, ActionAsset.MainRoutine, severalTargets: true)!.Segments;
            Assert.Equal(new[] { "wr00", "mw1", "wr10", "wr20" }, several.Select(x => x.ClipName).ToArray());
            Assert.Equal((68, 20, 1f), (one[2].StartTick, one[2].DurationTicks, one[2].Speed));
            Assert.Equal((49, 14, 0, 0, 6), (several[2].StartTick, several[2].DurationTicks, several[2].BlendInTicks, several[2].BlendOutTicks, several[2].Loops));
            Assert.Equal(1f / TargetPasses.SeveralTargetsTimeScale, several[2].Speed, 4);
            Assert.Equal((135, 55, 14), (several[3].StartTick, several[3].DurationTicks, several[3].BlendOutTicks));
            // The actor's own clip (tick 60) starts on the faster clock, before the bank's wr10, and keeps its length and speed.
            Assert.Equal(one[1] with { StartTick = 43 }, several[1]);
        }

        /// <summary>
        /// #772: the playing routine is matched by reference (the sound and effect trackers), so threads that build a bank's
        /// <c>main</c> on a model for the first time at once all get the one cached routine, for each view. Each builder has
        /// its own thread, so all of them reach the barrier (#831: a thread-pool loop could hand one worker two builders and
        /// hang); a barrier that still does not fill fails the test instead of hanging it.
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task Presentation_FirstBuiltOnSeveralThreadsAtOnce_IsOneRoutine()
        {
            var main = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(200,
                MotionRoutineBuilder.Link(0x3C, "shwh", 4), MotionRoutineBuilder.Link(0x03, "mdam", 0)), "main")!;
            var bank = new EventMotionBank(2801, [], [main]);
            var model = PresentationDatBuilder.Caster();
            const int builders = 16;
            using var start = new System.Threading.Barrier(builders);

            var built = new MotionRoutine?[builders];
            var threads = Enumerable.Range(0, builders).Select(i => System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                if (!start.SignalAndWait(System.TimeSpan.FromSeconds(10))) throw new System.TimeoutException("the builders never all started");
                built[i] = bank.BuildOnModel(model, ActionAsset.MainRoutine, severalTargets: i % 2 == 1);
            }, TestContext.Current.CancellationToken, System.Threading.Tasks.TaskCreationOptions.LongRunning,
                System.Threading.Tasks.TaskScheduler.Default)).ToArray();
            await System.Threading.Tasks.Task.WhenAll(threads);

            Assert.All(built.Where((_, i) => i % 2 == 0), r => Assert.Same(built[0], r));
            Assert.All(built.Where((_, i) => i % 2 == 1), r => Assert.Same(built[1], r));
            Assert.NotSame(built[0], built[1]);
        }

        [Fact]
        public void Request_HasSeveralTargets_WhenItsResultsLandOnMoreThanOne()
        {
            var hit = new ActionHit(2, default);
            Assert.False(new ActionRequest().HasSeveralTargets);
            Assert.False(new ActionRequest { Hits = [hit] }.HasSeveralTargets);
            Assert.True(new ActionRequest { Hits = [hit, hit with { TargetId = 3 }] }.HasSeveralTargets);
        }

        /// <summary>
        /// A gesture named before the bank that holds it is loaded waits for that bank (#459 round 3: Jade Sepulcher's event
        /// 4 plays the Wivre's <c>hil2</c> through bank 57383 and loads 57384, which has it, 12 frames later); one that never
        /// turns up is dropped after <see cref="EntityAnimationState.EventMotionBankWaitSeconds"/>.
        /// </summary>
        [Fact]
        public void EventMotion_NamedBeforeItsBank_WaitsForTheBank()
        {
            var model = Model([]);
            var lie = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.PlayClip("hsg?", 2, 2, 0, 0, 0)), "hil2")!;
            var bank = new EventMotionBank(57384, [Clip("hsg0", 0.1f)], [lie]);

            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "hil2"));
            Run(state, model, AnimationCategory.Idle, 12);
            Assert.False(state.IsPlayingAction);

            state.AddEventMotionBank(bank);
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("hil2", state.ActiveRoutine!.Name);
            Assert.Equal("hsg0", state.CurrentClip!.Name);

            var other = new EntityAnimationState();
            other.Advance(0f, AnimationCategory.Idle, 0, model);
            long old = Stopwatch.GetTimestamp() - (long)((EntityAnimationState.EventMotionBankWaitSeconds + 0.5) * Stopwatch.Frequency);
            other.EnqueueAction(Request(ActionMotion.EventMotion, routine: "hil2", received: old));
            other.Advance(Tick, AnimationCategory.Idle, 0, model);
            other.AddEventMotionBank(bank);
            other.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.False(other.IsPlayingAction);
        }

        /// <summary>
        /// A gesture whose last clip loops until replaced (loop count 0, #193: package 9's <c>sha0</c> kneels down with
        /// <c>sm0</c> and holds the kneel <c>sm1</c>) keeps the pose past its routine's length, until the next gesture
        /// (<c>sha1</c> gets up) or a stop; the event still waits only one pass. The next gesture blends in from the held pose.
        /// </summary>
        [Fact]
        public void EventMotion_LoopingLastClip_HoldsThePoseUntilTheNextGesture()
        {
            var model = Model([]);
            var kneel = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(216,
                MotionRoutineBuilder.PlayClip("sm0?", 104, 104, 30, 0, 1),
                MotionRoutineBuilder.PlayClip("sm1?", 112, 112, 30, 0, 0)), "sha0")!;
            var getUp = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(108,
                MotionRoutineBuilder.PlayClip("sm2?", 108, 108, 30, 0, 1)), "sha1")!;
            var bank = new EventMotionBank(32721, [Clip("sm00", 1.7f), Clip("sm10", 1.8f), Clip("sm20", 1.8f)], [kneel, getUp]);
            Assert.True(bank.Routines["sha0"].HoldsLastClip);
            Assert.Equal(216, bank.GetRoutineFrames("sha0"));

            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.AddEventMotionBank(bank);
            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "sha0"));
            Run(state, model, AnimationCategory.Idle, 600);
            Assert.Equal("sha0", state.ActiveRoutine!.Name);
            Assert.Equal("sm10", state.CurrentClip!.Name);
            Assert.True(state.LoopsCurrentClip);

            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "sha1"));
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            // The get-up blends in from the held kneel, not from the idle stance (#614: a flash of standing between the two).
            Assert.Equal("sha1", state.ActiveRoutine!.Name);
            Assert.Equal("sm10", state.PreviousClip?.Name);
            Run(state, model, AnimationCategory.Idle, 120);
            Assert.False(state.IsPlayingAction);
            Assert.Equal("idl", state.CurrentClip!.Name);

            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "sha0"));
            Run(state, model, AnimationCategory.Idle, 600);
            state.EnqueueAction(Request(ActionMotion.EventMotionStop)); // the event's end, or a 0x5E / 0x6B reset
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.False(state.IsPlayingAction);
        }

        /// <summary>
        /// A gesture given while the entity was off screen (not advanced) is not dropped as stale: it starts where it would
        /// be by now (#193: Joachim's kneel arrives during Port Jeuno 324's blink and must already be held when he is shown),
        /// and a short one that would be over has ended.
        /// </summary>
        [Fact]
        public void EventMotion_GivenOffScreen_CatchesUpInsteadOfBeingDropped()
        {
            var model = Model([]);
            var kneel = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(216,
                MotionRoutineBuilder.PlayClip("sm0?", 104, 104, 30, 0, 1),
                MotionRoutineBuilder.PlayClip("sm1?", 112, 112, 30, 0, 0)), "sha0")!;
            var talk = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(52,
                MotionRoutineBuilder.PlayClip("tl2?", 52, 52, 30, 0, 1)), "tlk1")!;
            var bank = new EventMotionBank(32721, [Clip("sm00", 1.7f), Clip("sm10", 1.8f), Clip("tl20", 0.8f)], [kneel, talk]);
            long fiveSecondsAgo = Stopwatch.GetTimestamp() - 5 * Stopwatch.Frequency;

            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.AddEventMotionBank(bank);
            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "sha0", received: fiveSecondsAgo));
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("sha0", state.ActiveRoutine!.Name);
            Assert.Equal("sm10", state.CurrentClip!.Name);

            state.EnqueueAction(Request(ActionMotion.EventMotion, routine: "tlk1", received: fiveSecondsAgo));
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.False(state.IsPlayingAction);
        }

        /// <summary>Outside an event, an action whose last clip loops until replaced still ends with its routine.</summary>
        [Fact]
        public void Action_LoopingLastClip_EndsWithItsRoutine()
        {
            var model = Model([("cor", 0.1f)], ("corp", MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.PlayClip("cor?", 2, 2, 0, 0, 0))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            state.EnqueueAction(Request(ActionMotion.Routine, routine: "corp"));
            Run(state, model, AnimationCategory.Idle, 10);
            Assert.False(state.IsPlayingAction);
        }

        [Fact]
        public void Swing_PlaysRoutineClip_LandsHitAtHitTick_ThenBlendsBackToStance()
        {
            var model = Model([("at0", 1f)], Swing("ati0", "at0", 60, 30));
            var sink = new CountingSink();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);
            Assert.Equal("btl", state.CurrentClip!.Name);

            state.EnqueueAction(Request(ActionMotion.Swing, sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.True(state.IsPlayingAction);
            Assert.Equal("at0", state.CurrentClip!.Name);
            Assert.Equal("btl", state.PreviousClip!.Name); // blending in
            Assert.False(state.LoopsCurrentClip);
            Assert.Equal(0, sink.Deliveries);

            Run(state, model, AnimationCategory.Combat, 30);
            Assert.Equal(1, sink.Deliveries);

            Run(state, model, AnimationCategory.Combat, 30);
            Assert.False(state.IsPlayingAction);
            Assert.Equal("btl", state.CurrentClip!.Name);
            Assert.Equal("at0", state.PreviousClip!.Name);
            Assert.False(state.PreviousClipLoops); // the finished swing holds its last frame while fading out
            Assert.True(state.LoopsCurrentClip);
            Assert.Equal(1, sink.Deliveries);
        }

        [Fact]
        public void Swing_PicksAmongStandingSwingsWithRandomIndex()
        {
            var model = Model([("at0", 1f), ("at1", 1f)], Swing("ati0", "at0", 60, 30), Swing("ati1", "at1", 60, 30));
            var state = new EntityAnimationState { RandomIndex = count => count - 1 };
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueAction(Request(ActionMotion.Swing));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("ati1", state.ActiveRoutine!.Name);
        }

        [Fact]
        public void Swing_WhileMoving_PlaysMovingSwingAndEndsWhenActorStopsAfterHit()
        {
            var model = Model([("at0", 1f), ("amf", 1f)], Swing("ati0", "at0", 60, 30), Swing("atf0", "amf", 60, 20));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.CombatRun, 0, model);

            state.EnqueueAction(Request(ActionMotion.Swing));
            state.Advance(Tick, AnimationCategory.CombatRun, 0, model);
            Assert.Equal("atf0", state.ActiveRoutine!.Name);

            Run(state, model, AnimationCategory.CombatRun, 25); // past the hit, still running: keeps swinging
            Assert.True(state.IsPlayingAction);

            state.Advance(Tick, AnimationCategory.Combat, 0, model); // stops
            Assert.False(state.IsPlayingAction);
        }

        [Fact]
        public void Swing_WhileMovingWithoutMovingSwing_PlaysNothingButLandsHit()
        {
            var model = Model([("at0", 1f)], Swing("ati0", "at0", 60, 30));
            var sink = new CountingSink();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.CombatRun, 0, model);

            state.EnqueueAction(Request(ActionMotion.Swing, sink));
            state.Advance(Tick, AnimationCategory.CombatRun, 0, model);

            Assert.False(state.IsPlayingAction);
            Assert.Equal(1, sink.Deliveries);
        }

        [Fact]
        public void StandingSwing_IsCutShortByMovingAndByDeath_AndStillLandsItsHit()
        {
            var model = Model([("at0", 1f), ("ded", 1f)], Swing("ati0", "at0", 60, 30));
            var sink = new CountingSink();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);
            state.EnqueueAction(Request(ActionMotion.Swing, sink));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            state.Advance(Tick, AnimationCategory.CombatRun, 0, model);
            Assert.False(state.IsPlayingAction);
            Assert.Equal(1, sink.Deliveries);

            var sink2 = new CountingSink();
            state.EnqueueAction(Request(ActionMotion.Swing, sink2));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.True(state.IsPlayingAction);
            state.Advance(Tick, AnimationCategory.Death, 0, model);
            Assert.False(state.IsPlayingAction);
            Assert.Equal(1, sink2.Deliveries);
        }

        /// <summary>
        /// #885: a presentation gives the body back once its last clip step's clip has played, though the step runs on. Yonin
        /// (file 4630) plays <c>mn2?</c>, 40 ticks, in a 99-tick step from tick 60; retail is back at idle by 2.0 s.
        /// </summary>
        [Fact]
        public void Presentation_EndsWhenItsLastClipHasPlayed()
        {
            var model = Model([("mn1", 1f), ("mn2", 40 / 60f)],
                ("mot0", MotionRoutineBuilder.Routine(159,
                    MotionRoutineBuilder.PlayClip("mn1?", 60, 60, 10, 0, 1),
                    MotionRoutineBuilder.PlayClip("mn2?", 99, 99, 4, 0, 1))));
            var bank = new EventMotionBank(4630, [],
            [
                MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(150, MotionRoutineBuilder.Link(0x03, "mot0", 0)), "main")!
            ]);
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Combat, 1);
            state.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Ability,
                Category = ActionCategory.AbilityFinish,
                Asset = new ActionAsset(ActionAssetKind.JobAbility, 218, 4630, bank, null),
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            Run(state, model, AnimationCategory.Combat, 1);
            Assert.Equal("mn1", state.CurrentClip?.Name);
            Run(state, model, AnimationCategory.Combat, 97);
            Assert.True(state.IsPlayingAction);
            Run(state, model, AnimationCategory.Combat, 4);
            Assert.False(state.IsPlayingAction);
        }

        /// <summary>
        /// #885: the last-clip end applies to job abilities only (where Yonin and Innin were compared); a weapon skill with the
        /// same routine keeps its body to the step's length.
        /// </summary>
        [Fact]
        public void Presentation_OtherThanAJobAbility_HoldsItsLastStep()
        {
            var model = Model([("mn1", 1f), ("mn2", 40 / 60f)],
                ("mot0", MotionRoutineBuilder.Routine(159,
                    MotionRoutineBuilder.PlayClip("mn1?", 60, 60, 10, 0, 1),
                    MotionRoutineBuilder.PlayClip("mn2?", 99, 99, 4, 0, 1))));
            var bank = new EventMotionBank(4630, [],
            [
                MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(150, MotionRoutineBuilder.Link(0x03, "mot0", 0)), "main")!
            ]);
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Combat, 1);
            state.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Swing,
                Category = ActionCategory.SkillFinish,
                Asset = new ActionAsset(ActionAssetKind.WeaponSkill, 218, 4630, bank, null),
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            Run(state, model, AnimationCategory.Combat, 110);
            Assert.True(state.IsPlayingAction);
        }

        /// <summary>A KO'd character's get-up: the raise presentation links its <c>stnd</c>, the <c>std?</c> clip for 200 ticks (#812).</summary>
        private static EntityModel KnockedOutModel() =>
            Model([("std", 3.4f), ("ded", 1f), ("at0", 1f)],
                ("stnd", MotionRoutineBuilder.Routine(200, MotionRoutineBuilder.PlayClip("std?", 0, 200, 0, 20, 1))),
                Swing("ati0", "at0", 60, 30));

        private static ActionRequest RaiseAccept(ActionAsset? asset = null) => new()
        {
            Motion = ActionMotion.Routine,
            Routine = "stnd",
            Asset = asset,
            IsRaiseAccept = true,
            ReceivedTimestamp = Stopwatch.GetTimestamp()
        };

        /// <summary>Raise's <c>main</c> as file 3311 has it: op 0x09 <c>stnd</c> (on its target) at tick 29, the hit at 243.</summary>
        private static EventMotionBank RaiseBank() => new(3311, [],
        [
            MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(296,
                MotionRoutineBuilder.Link(0x03, "none", 29), MotionRoutineBuilder.Link(0x09, "stnd", 214), MotionRoutineBuilder.Link(0x03, "mdam", 0)), "main")!
        ]);

        /// <summary>
        /// #812: an action on its own actor runs its presentation's op 0x09 links (which run on the other actor) on the
        /// actor's body as well, at their ticks: Raise stands the character up from tick 29. Played on one target, the
        /// presentation moves no body (its hit alone).
        /// </summary>
        [Fact]
        public void Presentation_OnItself_RunsItsTargetLinksOnTheActor()
        {
            var model = KnockedOutModel();
            var bank = RaiseBank();

            Assert.Empty(bank.BuildOnModel(model, ActionAsset.MainRoutine)!.Segments);
            var self = bank.BuildOnModel(model, ActionAsset.MainRoutine, onItself: true)!;
            Assert.Equal([("std", 29)], self.Segments.Select(s => (s.ClipName, s.StartTick)));
            Assert.Equal(new[] { 243 }, self.HitTicks);
            Assert.Same(self, bank.BuildOnModel(model, ActionAsset.MainRoutine, onItself: true));
        }

        /// <summary>
        /// #812: a raise accept with its presentation plays the presentation's <c>main</c> on the dead body. The get-up clip
        /// holds its first frame (the body lying) until <c>stnd</c> starts at tick 29, then plays (retail: the body rises after
        /// the presentation's first sparkles).
        /// </summary>
        [Fact]
        public void RaiseAccept_PlaysThePresentation_AndGetsUpAtItsTick()
        {
            var model = KnockedOutModel();
            var bank = RaiseBank();
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Death, 5);

            state.EnqueueAction(RaiseAccept(asset: new ActionAsset(ActionAssetKind.Spell, 511, 3311, bank, null)));
            Run(state, model, AnimationCategory.Death, 1);
            Assert.Same(bank.BuildOnModel(model, ActionAsset.MainRoutine, onItself: true), state.ActiveRoutine);
            Assert.Equal("std", state.CurrentClip!.Name);
            Run(state, model, AnimationCategory.Death, 27);
            Assert.Equal(0f, state.ElapsedSeconds);
            Run(state, model, AnimationCategory.Death, 4);
            Assert.True(state.ElapsedSeconds > 0f);
        }

        /// <summary>
        /// #1243: a raise's get-up clip shorter than its 200-tick step plays slower, to last it: the Elvaan male's 100 ticks at
        /// half speed. One as long as the step (the other races') or longer keeps its own rate.
        /// </summary>
        [Theory]
        [InlineData(100f / 60f, 0.5f)]
        [InlineData(200f / 60f, 1f)]
        [InlineData(300f / 60f, 1f)]
        public void RaiseAccept_GetUpClipLastsItsStep(float clipSeconds, float speed)
        {
            var model = Model([("std", clipSeconds), ("ded", 1f)],
                ("stnd", MotionRoutineBuilder.Routine(200, MotionRoutineBuilder.PlayClip("std?", 0, 200, 0, 20, 1))));
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Death, 5);

            state.EnqueueAction(RaiseAccept());
            Run(state, model, AnimationCategory.Death, 90);
            Assert.Equal("std", state.CurrentClip!.Name);
            Assert.Equal(90 * Tick * speed, state.ElapsedSeconds, 3);
        }

        /// <summary>#1243: only a raise's get-up is fitted to its step; the same routine from another action keeps the clip's own rate.</summary>
        [Fact]
        public void ShortClip_OutsideARaise_KeepsItsOwnRate()
        {
            var model = Model([("std", 100f / 60f)],
                ("stnd", MotionRoutineBuilder.Routine(200, MotionRoutineBuilder.PlayClip("std?", 0, 200, 0, 20, 1))));
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Idle, 5);

            state.EnqueueAction(Request(ActionMotion.Routine, routine: "stnd"));
            Run(state, model, AnimationCategory.Idle, 60);
            Assert.Equal(60 * Tick, state.ElapsedSeconds, 3);
        }

        /// <summary>#1243: the fall of a KO plays at the clip's own rate, as retail plays the Elvaan male's (86 ticks).</summary>
        [Fact]
        public void KnockOut_FallPlaysAtTheClipsOwnRate()
        {
            var model = Model([("ded", 86f / 60f)]);
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Idle, 5);

            Run(state, model, AnimationCategory.Death, 1);
            float start = state.ElapsedSeconds;
            Run(state, model, AnimationCategory.Death, 40);
            Assert.Equal("ded", state.CurrentClip!.Name);
            Assert.Equal(40 * Tick, state.ElapsedSeconds - start, 3);
        }

        /// <summary>
        /// Accepting a Raise (#812): the action starts while the character still lies dead and keeps the body until it ends,
        /// through the server's status turning alive about 2 s later, as the retail client stands the character up before
        /// that status arrives.
        /// </summary>
        [Fact]
        public void RaiseAccept_StartsWhileDead_AndKeepsTheBodyWhenTheStatusComesBack()
        {
            var model = KnockedOutModel();
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Death, 5);

            state.EnqueueAction(RaiseAccept());
            Run(state, model, AnimationCategory.Death, 1);
            Assert.True(state.IsPlayingAction);
            Assert.Equal("std", state.CurrentClip!.Name);

            Run(state, model, AnimationCategory.Death, 120);
            Assert.True(state.IsPlayingAction);
            Run(state, model, AnimationCategory.Idle, 60);
            Assert.True(state.IsPlayingAction);
            Run(state, model, AnimationCategory.Idle, 40);
            Assert.False(state.IsPlayingAction);
        }

        /// <summary>
        /// #812: once the raised character has come alive, a second KO before the raise's routine ends ends it, as death
        /// ends any action.
        /// </summary>
        [Fact]
        public void RaiseAccept_IsEndedByASecondKOOnceAlive()
        {
            var model = KnockedOutModel();
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Death, 5);

            state.EnqueueAction(RaiseAccept());
            Run(state, model, AnimationCategory.Death, 60);
            Run(state, model, AnimationCategory.Idle, 30);
            Assert.True(state.IsPlayingAction);
            Run(state, model, AnimationCategory.Death, 1);
            Assert.False(state.IsPlayingAction);
        }

        /// <summary>While the entity lies dead, a routine that is not a raise accept waits, as before #812.</summary>
        [Fact]
        public void WhileDead_ARoutineThatIsNotARaiseWaits()
        {
            var model = KnockedOutModel();
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Death, 5);

            state.EnqueueAction(Request(ActionMotion.Routine, routine: "stnd"));
            Run(state, model, AnimationCategory.Death, 10);
            Assert.False(state.IsPlayingAction);
        }

        /// <summary>A swing queued while the entity lies dead waits, and plays once it is alive again.</summary>
        [Fact]
        public void WhileDead_ASwingWaitsUntilTheEntityIsAlive()
        {
            var model = KnockedOutModel();
            var state = new EntityAnimationState();
            Run(state, model, AnimationCategory.Death, 5);

            state.EnqueueAction(Request(ActionMotion.Swing));
            Run(state, model, AnimationCategory.Death, 10);
            Assert.False(state.IsPlayingAction);
            Run(state, model, AnimationCategory.Combat, 1);
            Assert.True(state.IsPlayingAction);
        }

        /// <summary>
        /// The work schedule (#455): an idle NPC with sub-animation 3 loops its model's <c>@scd</c>, whose blocking links to
        /// routines of length 0 chain one after another (as the Leathercraft crafters' <c>m000</c>-<c>m002</c> chain
        /// <c>l000</c>); it starts over at its end and stops when the NPC moves or the sub-animation changes.
        /// </summary>
        [Theory]
        [InlineData(3)] // a later update
        [InlineData(7)] // LandSandBoat's spawn packet: bit 2 set under the value (round 1: the crafters stood idle)
        public void WorkSchedule_LoopsWhileIdleWithSubAnimation3(byte working)
        {
            var model = Model([("g20", 1f), ("g21", 0.5f)],
                ("l000", MotionRoutineBuilder.Routine(60, MotionRoutineBuilder.PlayClip("g20?", 60, 60, 0, 0, 1))),
                ("m001", MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.Link(0x3B, "l000", 0), MotionRoutineBuilder.Link(0x3B, "l000", 0))),
                ("m100", MotionRoutineBuilder.Routine(30, MotionRoutineBuilder.PlayClip("g21?", 30, 30, 0, 0, 1))),
                ("@scd", MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.Link(0x3B, "m001", 0), MotionRoutineBuilder.Link(0x3B, "m100", 0))));

            var schedule = model.MotionRoutines[EntityAnimationState.WorkScheduleRoutine];
            Assert.Equal([("g20", 0), ("g20", 60), ("g21", 120)], schedule.Segments.Select(s => (s.ClipName, s.StartTick)));
            Assert.Equal(150, schedule.TotalTicks);

            var state = new EntityAnimationState();
            void Step(AnimationCategory category, byte sub, int ticks)
            {
                for (int i = 0; i < ticks; i++) state.Advance(Tick, category, sub, model);
            }

            Step(AnimationCategory.Idle, 0, 5);
            Assert.Null(state.ActiveRoutine);

            Step(AnimationCategory.Idle, working, 1);
            Assert.Equal("@scd", state.ActiveRoutine!.Name);
            Assert.Equal("g20", state.CurrentClip!.Name);
            Step(AnimationCategory.Idle, working, 125);
            Assert.Equal("g21", state.CurrentClip!.Name);
            Step(AnimationCategory.Idle, working, 30);
            Assert.Equal("@scd", state.ActiveRoutine!.Name);
            Assert.Equal("g20", state.CurrentClip!.Name);

            Step(AnimationCategory.Idle, 0, 1);
            Assert.Null(state.ActiveRoutine);
            Step(AnimationCategory.Idle, working, 1);
            Assert.NotNull(state.ActiveRoutine);
            Step(AnimationCategory.Walk, working, 1);
            Assert.Null(state.ActiveRoutine);
            Assert.Equal("wlk", state.CurrentClip!.Name);

            // Sub-animations 1 and 2 reach the client as 5 and 6 at spawn: those NPCs stand idle.
            Step(AnimationCategory.Idle, 5, 1);
            Assert.Null(state.ActiveRoutine);
            Step(AnimationCategory.Idle, 6, 1);
            Assert.Null(state.ActiveRoutine);
        }

        [Fact]
        public void Chant_LoopsUntilItsReleaseReplacesIt()
        {
            var model = Model([("mb0", 0.5f), ("mb1", 1f)],
                ("cabk", MotionRoutineBuilder.Routine(33, MotionRoutineBuilder.PlayClip("mb0?", 0, 33, 16, 10, 63))),
                ("shbk", MotionRoutineBuilder.Routine(60, MotionRoutineBuilder.PlayClip("mb1?", 0, 60, 10, 15, 1))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueAction(Request(ActionMotion.Routine, routine: "cabk"));
            Run(state, model, AnimationCategory.Combat, 300);
            Assert.Equal("cabk", state.ActiveRoutine!.Name);
            Assert.True(state.LoopsCurrentClip);

            state.EnqueueAction(Request(ActionMotion.CastRelease));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal("shbk", state.ActiveRoutine!.Name);
            Assert.Equal("cabk", state.LastChantRoutine);
        }

        [Fact]
        public void Interrupt_EndsTheChant()
        {
            var model = Model([("mb0", 0.5f)],
                ("cabk", MotionRoutineBuilder.Routine(33, MotionRoutineBuilder.PlayClip("mb0?", 0, 33, 16, 10, 63))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);
            state.EnqueueAction(Request(ActionMotion.Routine, routine: "cabk"));
            Run(state, model, AnimationCategory.Combat, 10);

            state.EnqueueAction(Request(ActionMotion.Interrupt, routine: "spbk"));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.False(state.IsPlayingAction);
            Assert.Equal("btl", state.CurrentClip!.Name);
        }

        [Fact]
        public void StaleRequest_IsSkippedAndItsHitShownAtOnce()
        {
            var model = Model([("at0", 1f)], Swing("ati0", "at0", 60, 30));
            var sink = new CountingSink();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            long old = Stopwatch.GetTimestamp() - (long)(Stopwatch.Frequency * 3.0);
            state.EnqueueAction(Request(ActionMotion.Swing, sink, received: old));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.False(state.IsPlayingAction);
            Assert.Equal(1, sink.Deliveries);
        }

        [Fact]
        public void HitReaction_FlinchesTowardFrontOrBackDamagePose()
        {
            var model = Model([("dfm", 0f), ("dbm", 0f)],
                ("damg", MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.Flinch(24))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueReaction(new HitReaction(ActionResolution.Hit, 0.5f, 0, false, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            Run(state, model, AnimationCategory.Combat, 6); // a quarter of the 24-tick flinch: the peak

            var overlay = state.Overlay;
            Assert.NotNull(overlay);
            Assert.Equal("dbm", overlay!.Value.Clip.Name);
            Assert.InRange(overlay.Value.Weight, 0.45f, 0.5f);
            Assert.Null(overlay.Value.Reference); // no neutral twin on this model: an absolute blend

            Run(state, model, AnimationCategory.Combat, 20);
            Assert.Null(state.Overlay);
        }

        [Fact]
        public void HitReaction_UsesTheNeutralTwinAsReference()
        {
            var model = Model([("dfm", 0f), ("dfi", 0f), ("dbm", 0f), ("dbi6", 0f)]);
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueReaction(new HitReaction(ActionResolution.Hit, 1f, 0, true, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            Run(state, model, AnimationCategory.Combat, 6);
            Assert.Equal("dfi", state.Overlay!.Value.Reference!.Name);

            state.EnqueueReaction(new HitReaction(ActionResolution.Hit, 1f, 0, false, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            Run(state, model, AnimationCategory.Combat, 6);
            Assert.Equal("dbi6", state.Overlay!.Value.Reference!.Name); // the PC motion packs name it with a 6
        }

        [Fact]
        public void HitReaction_WithoutDistortionOrOnMiss_DoesNotFlinch()
        {
            var model = Model([("dfm", 0f)]);
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueReaction(new HitReaction(ActionResolution.Hit, 0f, 0, true, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            state.EnqueueReaction(new HitReaction(ActionResolution.Miss, 1f, 0, true, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            Run(state, model, AnimationCategory.Combat, 4);

            Assert.Null(state.Overlay);
        }

        [Fact]
        public void Block_WithoutTheWholeBodyPose_FlashesTheGuardPoseAlone()
        {
            // A monster (no whole-body guard pose gdi6): the block routine's guard pose alone, one pose.
            var model = Model([("gdm", 0f), ("pym", 0f), ("dfm", 0f)],
                ("gur1", MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.PoseFlash(0, 16))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueReaction(new HitReaction(ActionResolution.Block, 1f, 0, true, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            Run(state, model, AnimationCategory.Combat, 4);

            Assert.Equal(1, state.OverlayLayers.Length);
            Assert.Equal("gdm", state.Overlay!.Value.Clip.Name);
        }

        [Theory]
        [InlineData(ActionResolution.Block, "gdi6", "gdm")]
        [InlineData(ActionResolution.Guard, "gdi6", "gdm")]
        [InlineData(ActionResolution.Parry, "pyi6", "pym")]
        public void PoseFlash_DrawsTheWholeBodyPose_OrAParrysUpperBodyOneWhileMoving(ActionResolution resolution, string body, string upper)
        {
            // #546 rounds 6-7: engaged and standing, pose 0 is gdi6 and pose 1 pyi6, absolute with the joint translations;
            // a parry on the move, pym over the walk or run.
            var model = Model([("gdm", 0f), ("gdi6", 0f), ("pym", 0f), ("pyi6", 0f), ("run", 0f)],
                ("gur1", MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.PoseFlash(0, 16))),
                ("gurd", MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.PoseFlash(0, 16))),
                ("pary", MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.PoseFlash(1, 16))));
            // (A block on the move moves the shield arm alone, which needs a skeleton: ShieldBlockRealPathTests.)
            var cases = resolution == ActionResolution.Parry
                ? new[] { (AnimationCategory.Combat, body, true), (AnimationCategory.Run, upper, false) }
                : new[] { (AnimationCategory.Combat, body, true) };
            foreach (var (category, clip, translations) in cases)
            {
                var state = new EntityAnimationState();
                state.Advance(0f, category, 0, model);
                state.EnqueueReaction(new HitReaction(resolution, 0.5f, 0, true, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
                Run(state, model, category, 8);

                var layers = state.OverlayLayers.ToArray();
                Assert.Single(layers);
                Assert.Equal(clip, layers[0].Clip.Name);
                Assert.Equal(translations, layers[0].Translations);
                Assert.Null(layers[0].Reference);
                Assert.Equal(1f, layers[0].Weight, 3); // held
            }
        }

        [Fact]
        public void HeldEnvelope_HoldsTheFlashBetweenAShortInAndOut()
        {
            // A PC guard / block / parry pose (#546 round 6): in over 2 ticks, the routine's 16 held, out over 4.
            const float tick = 1f / 60f;
            float duration = (16 + EntityAnimationState.FlashInTicks + EntityAnimationState.FlashOutTicks) * tick;
            Assert.Equal(0f, EntityAnimationState.HeldEnvelope(0f, duration));
            Assert.InRange(EntityAnimationState.HeldEnvelope(tick, duration), 0.1f, 0.9f);
            Assert.Equal(1f, EntityAnimationState.HeldEnvelope(2 * tick, duration), 3);
            Assert.Equal(1f, EntityAnimationState.HeldEnvelope(18 * tick, duration), 3);
            Assert.InRange(EntityAnimationState.HeldEnvelope(20 * tick, duration), 0.1f, 0.9f);
            Assert.Equal(0f, EntityAnimationState.HeldEnvelope(duration, duration));
        }

        [Fact]
        public void Parry_FlashesTheParryPose()
        {
            var model = Model([("gdm", 0f), ("pym", 0f)],
                ("pary", MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.PoseFlash(1, 16))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueReaction(new HitReaction(ActionResolution.Parry, 0f, 0, true, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            Run(state, model, AnimationCategory.Combat, 4);

            Assert.Equal("pym", state.Overlay!.Value.Clip.Name);
        }

        [Fact]
        public void Counter_MakesTheTargetStrikeBack()
        {
            var model = Model([("at1", 1f)],
                ("cni0", MotionRoutineBuilder.Routine(60, MotionRoutineBuilder.PlayClip("at1?", 0, 60, 10, 20, 1))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueReaction(new HitReaction(ActionResolution.Miss, 0f, 0, true, ActionReactKind.Counter, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal("cni0", state.ActiveRoutine!.Name);
        }

        [Fact]
        public void Engaging_DrawsTheWeapon_AndDisengaging_SheathesIt()
        {
            // "in" goes into battle (idle stance to battle stance), "out" out of it (#136).
            var model = Model([("ind", 1.2f), ("otd", 1.2f)],
                ("in 0", MotionRoutineBuilder.Routine(72, MotionRoutineBuilder.PlayClip("ind?", 36, 72, 8, 8, 1))),
                ("out0", MotionRoutineBuilder.Routine(72, MotionRoutineBuilder.PlayClip("otd?", 36, 72, 8, 8, 1))));
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            Assert.Null(state.WeaponGripOverride);

            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal("in 0", state.ActiveRoutine!.Name);
            Assert.Equal("ind", state.CurrentClip!.Name);
            Assert.False(state.WeaponGripOverride); // the clip carries the weapon from its mount to the hand

            Run(state, model, AnimationCategory.Combat, 40);
            Assert.False(state.WeaponGripOverride);

            Run(state, model, AnimationCategory.Combat, 40);
            Assert.False(state.IsPlayingAction);
            Assert.Null(state.WeaponGripOverride);
            Assert.Equal("btl", state.CurrentClip!.Name);

            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("out0", state.ActiveRoutine!.Name);
            Assert.False(state.WeaponGripOverride);
            Run(state, model, AnimationCategory.Idle, 80);
            Assert.Equal("idl", state.CurrentClip!.Name);
        }

        /// <summary>
        /// A basic attack's sub_kind picks the swing family where the pack has one (#138): off hand <c>bti*</c>, right kick
        /// <c>cti*</c>, left kick <c>dti*</c>; without one, and for the main hand, <c>ati*</c>.
        /// </summary>
        [Theory]
        [InlineData(0, "ati0")]
        [InlineData(1, "bti0")]
        [InlineData(2, "cti0")]
        [InlineData(3, "dti0")]
        [InlineData(4, "ati0")]
        public void HandToHandSwing_FollowsSubKind(ushort subKind, string expected)
        {
            var model = Model([("at0", 1.6f), ("at2", 0.8f), ("wa4", 1.5f), ("wa5", 1.3f)],
                Swing("ati0", "at0", 98, 36), Swing("bti0", "at2", 60, 26), Swing("cti0", "wa4", 98, 42), Swing("dti0", "wa5", 80, 24));
            var state = new EntityAnimationState { RandomIndex = _ => 0 };
            state.Advance(0f, AnimationCategory.Combat, 0, model);

            state.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Swing,
                SubKind = subKind,
                Hits = [],
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            state.Advance(Tick, AnimationCategory.Combat, 0, model);

            Assert.Equal(expected, state.ActiveRoutine!.Name);
        }

        /// <summary>A model with Fafnir's swings (model 783): <c>ati0</c>-<c>ati6</c> and the direction set linking them.</summary>
        private static EntityModel DirectionSwingModel()
        {
            var clips = Enumerable.Range(0, 7).Select(i => ($"at{i}", 2f)).ToArray();
            var routines = Enumerable.Range(0, 7).Select(i => Swing($"ati{i}", $"at{i}", 116, 56)).ToList();
            string[] clipOf = { "at0", "at2", "at2", "at4", "at6", "at5", "at3", "at3" };
            for (int i = 0; i < EntityAnimationState.DirectionSwings.Length; i++)
            {
                routines.Add(Swing(EntityAnimationState.DirectionSwings[i], clipOf[i], 116, 56));
            }
            return Model(clips, routines.ToArray());
        }

        private static string SwingPlayedAt(EntityModel model, float? bearingDegrees, AnimationCategory category = AnimationCategory.Combat)
        {
            var state = new EntityAnimationState { RandomIndex = _ => 0 };
            state.Advance(0f, category, 0, model);
            state.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Swing,
                TargetBearingRadians = bearingDegrees * (MathF.PI / 180f),
                Hits = [],
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            state.Advance(Tick, category, 0, model);
            return state.ActiveRoutine!.Name;
        }

        /// <summary>
        /// #637: retail plays Fafnir's swing for where its target stands, clockwise from its facing (58 rounds at the eight
        /// centres under NO_TURN, 2026-12-07); the boundaries lie halfway between them.
        /// </summary>
        [Theory]
        [InlineData(0f, "atnn")]
        [InlineData(20f, "atnn")]
        [InlineData(345f, "atnn")]
        [InlineData(359.9f, "atnn")]
        [InlineData(45f, "atne")]
        [InlineData(90f, "atee")]
        [InlineData(135f, "ates")]
        [InlineData(180f, "atss")]
        [InlineData(225f, "atsw")]
        [InlineData(270f, "atww")]
        [InlineData(315f, "atwn")]
        [InlineData(25f, "atne")]
        [InlineData(200f, "atss")]
        [InlineData(205f, "atsw")]
        public void DirectionSwing_FollowsTheTargetsBearing(float bearingDegrees, string expected)
        {
            Assert.Equal(expected, SwingPlayedAt(DirectionSwingModel(), bearingDegrees));
        }

        [Fact]
        public void DirectionSwing_WithoutABearingOrWithoutTheSet_PicksAStandingSwing()
        {
            Assert.Equal("ati0", SwingPlayedAt(DirectionSwingModel(), null));
            var plain = Model([("at0", 1f)], Swing("ati0", "at0", 60, 30));
            Assert.Equal("ati0", SwingPlayedAt(plain, 180f));
        }

        [Fact]
        public void DirectionSwing_WhileMoving_GivesWayToTheMovingSwing()
        {
            var model = DirectionSwingModel();
            model.Animations["amf"] = Clip("amf", 1f);
            model.RawMotionRoutines["atf0"] = MotionRoutineDecoder.Decode(Swing("atf0", "amf", 112, 50).Item2, "atf0")!;
            model.RebuildMotionRoutines();

            Assert.Equal("atf0", SwingPlayedAt(model, 180f, AnimationCategory.CombatRun));
        }

        [Fact]
        public void OffHandSwing_WithoutAnOffHandRoutine_UsesTheMainHandSwings()
        {
            var model = Model([("at0", 1.6f)], Swing("ati0", "at0", 98, 36));
            Assert.Equal("ati", EntityAnimationState.SwingPrefix(model, 1));
            Assert.Equal("ati", EntityAnimationState.SwingPrefix(model, 2));
        }

        [Fact]
        public void OverlayEnvelope_RisesToPeakAtAQuarterAndFallsToZero()
        {
            Assert.Equal(0f, EntityAnimationState.OverlayEnvelope(0f));
            Assert.Equal(1f, EntityAnimationState.OverlayEnvelope(0.25f), 3);
            Assert.InRange(EntityAnimationState.OverlayEnvelope(0.6f), 0.2f, 0.8f);
            Assert.Equal(0f, EntityAnimationState.OverlayEnvelope(1f));
        }

        [Fact]
        public void IncomingQueues_OfAnActorNeverAdvanced_StayBounded()
        {
            // #572: an actor that is never drawn (off screen, or in a character not on screen) is never advanced, so
            // nothing takes its queues; they keep only the newest entries.
            var state = new EntityAnimationState();
            for (int i = 0; i < 1000; i++)
            {
                state.EnqueueAction(new ActionRequest { Motion = ActionMotion.Swing, ReceivedTimestamp = Stopwatch.GetTimestamp() });
                state.EnqueueReaction(new HitReaction(ActionResolution.Hit, 0.5f, 0, false, ActionReactKind.None, 1, 0f, 0f, Stopwatch.GetTimestamp()));
            }

            Assert.Equal(EntityAnimationState.MaxIncoming, state.IncomingActionCount);
            Assert.Equal(EntityAnimationState.MaxIncoming, state.IncomingReactionCount);
        }
    }
}

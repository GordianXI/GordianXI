// tests/Gordian.Engine.Tests/Graphics/SceneEffectTargetPassTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Graphics;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    /// <summary>
    /// An action presentation's per-target block (ops 0x31 / 0x32) plays its effects once for each target of the action, in
    /// the S2C 0x028's target order, each pass the block's length after the one before (#773): the scene player runs the
    /// first target's pass and hands over the others, the action's effect player runs each on a follower bound to its
    /// target, and the tracker sends the shared routines once, to the first target. Synthetic DATs, no game data.
    /// </summary>
    public class SceneEffectTargetPassTests
    {
        private const float Tick = 1f / 60f;

        private static readonly ZoneParticleFrame Frame = new(Vector3.Zero, 0.5f, Vector3.One, Vector3.UnitZ);

        /// <summary>
        /// A scene file whose <c>main</c> opens the block at frame 0, starts <c>tgt0</c> in it at 2 and closes it at 10 (a
        /// 10-frame step), then links <c>post</c> at once. <c>tgt0</c> links <c>mark</c> at its frame 0 and, in a block of its
        /// own, <c>in</c> at its frame 2. The links are waiting ones (0x3C), so each run reports itself through
        /// <see cref="SceneEffectPlayer.ActorRoutineFrames"/>.
        /// </summary>
        private static EventSceneResource Scene() => EventSceneResource.Parse(PresentationDatBuilder.Dat(
            PresentationDatBuilder.Routine("main", 200,
                MotionRoutineBuilder.Command(0x31, 2, 2, 0),
                MotionRoutineBuilder.Link(0x03, "tgt0", 8),
                MotionRoutineBuilder.Command(0x32, 2, 0, 0),
                MotionRoutineBuilder.Link(0x3C, "post", 0)),
            PresentationDatBuilder.Routine("tgt0", 100,
                MotionRoutineBuilder.Link(0x3C, "mark", 1),
                MotionRoutineBuilder.Command(0x31, 2, 1, 0),
                MotionRoutineBuilder.Link(0x3C, "in", 4),
                MotionRoutineBuilder.Command(0x32, 2, 0, 0))));

        private static ActorEffectSet None() =>
            new(Array.Empty<WeatherSkyLayer>(), Array.Empty<WeatherRoutineVariant>(), new Dictionary<string, DecodedTexture>());

        /// <summary>What a player runs, frame by frame: its waiting links, and the passes it hands over.</summary>
        private sealed class Recorder
        {
            public readonly SceneEffectPlayer Player;
            public readonly List<(string Link, int Frame)> Links = new();
            public readonly List<(string Command, int Pass, int Frame)> Passes = new();
            public int Frame;

            public Recorder(int targets)
            {
                Player = new SceneEffectPlayer(Scene(), None())
                {
                    TargetCount = targets,
                    ActorRoutineFrames = name => { Links.Add((name, Frame)); return 0; },
                    TargetPassDue = (command, pass) => Passes.Add((command.Reference, pass, Frame)),
                };
                Assert.True(Player.Start(0, "main"));
            }

            public void Run(int frames)
            {
                for (int i = 0; i < frames; i++)
                {
                    Frame++;
                    Player.Advance(1f);
                }
            }
        }

        /// <summary>
        /// What <see cref="SceneEffectPlayer.PassesCommand"/> gets from a <c>main</c> whose block starts <c>tgt0</c> and holds
        /// <paramref name="inBlock"/>, followed after the block by <paramref name="afterBlock"/>.
        /// </summary>
        private static List<(SceneCommandKind Kind, string Reference)> PassesCommands(int targets, byte[] afterBlock, byte[]? inBlock = null)
        {
            var main = new List<byte[]> { MotionRoutineBuilder.Command(0x31, 2, 2, 0), MotionRoutineBuilder.Link(0x03, "tgt0", 8) };
            if (inBlock != null) main.Add(inBlock);
            main.Add(MotionRoutineBuilder.Command(0x32, 2, 20, 0));
            main.Add(afterBlock);
            var scene = EventSceneResource.Parse(PresentationDatBuilder.Dat(PresentationDatBuilder.Routine("main", 200, main.ToArray()),
                PresentationDatBuilder.Routine("tgt0", 100, MotionRoutineBuilder.Command(0x5F, 4, 0, 0, "none"))));
            var handed = new List<(SceneCommandKind, string)>();
            var player = new SceneEffectPlayer(scene, None()) { TargetCount = targets, PassesCommand = c => handed.Add((c.Kind, c.Reference)) };
            Assert.True(player.Start(0, "main"));
            for (int i = 0; i < 40; i++) player.Advance(1f);
            return handed;
        }

        /// <summary>
        /// A stop after the block (op 0x5F on <c>tgt0</c>) is handed to the further targets' passes too, as what the block
        /// started runs on their players; a single target hands over nothing, and a stop inside a one-target routine neither.
        /// </summary>
        [Fact]
        public void StopAfterTheBlock_GoesToTheOtherPasses()
        {
            byte[] stop = MotionRoutineBuilder.Command(0x5F, 4, 0, 0, "tgt0");

            Assert.Equal(new[] { (SceneCommandKind.StopRoutine, "tgt0") }, PassesCommands(3, stop));
            Assert.Empty(PassesCommands(1, stop));
        }

        /// <summary>A stop inside the block is the block's own command: it is queued as a pass, not handed over as a stop.</summary>
        [Fact]
        public void StopInsideTheBlock_IsNotHandedOverAsAStop()
        {
            Assert.Empty(PassesCommands(3, MotionRoutineBuilder.Command(0x01, 2, 0, 0), inBlock: MotionRoutineBuilder.Command(0x5F, 4, 0, 0, "tgt0")));
        }

        /// <summary>A 0x3F after the block hands over only its kill: its new generator belongs to the routine and plays once.</summary>
        [Fact]
        public void ReplaceAfterTheBlock_HandsOverOnlyTheKill()
        {
            var replace = MotionRoutineBuilder.Command(0x3F, 6, 0, 0, "gold");
            System.Text.Encoding.ASCII.GetBytes("gnew").CopyTo(replace, 16);

            Assert.Equal(new[] { (SceneCommandKind.KillGenerator, "gold") }, PassesCommands(3, replace));
        }

        [Fact]
        public void Decode_GivesOnlyTheBlocksCommandsTheStep()
        {
            var main = Scene().Routines["main"];

            Assert.Equal(10, Assert.Single(main.Commands, c => c.Reference == "tgt0").TargetStepTicks);
            Assert.Equal(0, Assert.Single(main.Commands, c => c.Reference == "post").TargetStepTicks);
        }

        [Fact]
        public void Block_RunsTheFirstPassAtOnce_AndHandsOverTheOthersOneStepApart()
        {
            var recorder = new Recorder(targets: 3);

            recorder.Run(40);

            Assert.Equal(new[] { ("tgt0", 1, 12), ("tgt0", 2, 22) }, recorder.Passes);
            Assert.Contains(("mark", 2), recorder.Links);
            Assert.Single(recorder.Links, l => l.Link == "mark");
        }

        [Fact]
        public void CommandsAfterTheBlock_KeepTheirOwnClock()
        {
            var recorder = new Recorder(targets: 4);

            recorder.Run(40);

            Assert.Contains(("post", 10), recorder.Links);
            Assert.Equal(32, recorder.Passes.Max(p => p.Frame));
        }

        [Fact]
        public void OneTarget_HandsOverNothing()
        {
            var recorder = new Recorder(targets: 1);

            recorder.Run(40);

            Assert.Empty(recorder.Passes);
            Assert.Equal(new[] { ("mark", 2), ("in", 3), ("post", 10) }, recorder.Links);
            Assert.True(recorder.Player.IsIdle);
        }

        [Fact]
        public void RoutineStartedInsideAPass_DoesNotRunItsOwnBlockPerTargetAgain()
        {
            var recorder = new Recorder(targets: 3);

            recorder.Run(40);

            // tgt0's own block (in) runs once, for the first target, and is not handed over.
            Assert.Single(recorder.Links, l => l.Link == "in");
            Assert.All(recorder.Passes, p => Assert.Equal("tgt0", p.Command));
        }

        [Fact]
        public void PendingPasses_KeepThePlayerBusy_AfterItsRoutinesEnd()
        {
            var recorder = new Recorder(targets: 3);

            recorder.Run(11);
            Assert.Equal(0, recorder.Player.RunningCount);
            Assert.Equal(2, recorder.Player.PendingPassCount);
            Assert.False(recorder.Player.IsIdle);

            recorder.Run(11);
            Assert.Equal(0, recorder.Player.PendingPassCount);
            Assert.True(recorder.Player.IsIdle);
        }

        [Fact]
        public void APassAlreadyDue_IsHandedOverInTheSameFrame()
        {
            var recorder = new Recorder(targets: 3);

            recorder.Frame = 1;
            recorder.Player.Advance(15f);

            // tgt0 ran at frame 2, 13 frames before the clock: pass 1 (due at 12) comes now, pass 2 (due at 22) later.
            Assert.Equal(new[] { ("tgt0", 1, 1) }, recorder.Passes);
            Assert.Equal(1, recorder.Player.PendingPassCount);
        }

        [Fact]
        public void Run_PlaysOnePassForItsTargetOnly()
        {
            var resource = Scene();
            var command = Assert.Single(resource.Routines["main"].Commands, c => c.Reference == "tgt0");
            var links = new List<string>();
            var passes = 0;
            var follower = new SceneEffectPlayer(resource, None())
            {
                TargetCount = 3,
                ActorRoutineFrames = name => { links.Add(name); return 0; },
                TargetPassDue = (_, _) => passes++,
            };

            follower.Run(command);
            for (int i = 0; i < 20; i++) follower.Advance(1f);

            Assert.Equal(new[] { "mark", "in" }, links);
            Assert.Equal(0, passes);
        }

        // --- The action's players and the tracker -------------------------------------------------------------------

        /// <summary>
        /// A synthetic Curaga (spell 7, file 2807), as the Core target-pass tests author it: <c>main</c> waits on the release
        /// (0x3C <c>shwh</c>), opens the block at tick 4, starts <c>tgt0</c> in it at 5 and closes it at 14 (a 10-tick step).
        /// <c>tgt0</c> starts the shared <c>eis9</c> at once and shows the result (<c>mdam</c>) 5 ticks later. Then
        /// <paramref name="afterBlock"/>.
        /// </summary>
        private static ActionAsset Curaga(params byte[][] afterBlock)
        {
            byte[] dat = PresentationDatBuilder.Dat(
                PresentationDatBuilder.SpellMainWithTargetBlock(afterBlock),
                PresentationDatBuilder.Routine("tgt0", 40,
                    MotionRoutineBuilder.Link(0x03, "eis9", 5),
                    MotionRoutineBuilder.Link(0x03, "mdam", 0)));
            return new ActionMotionLibrary(id => id == 2807 ? dat : null).Resolve(ActionCategory.MagicFinish, 7, CharacterRace.Unknown)!;
        }

        private static ActionRequest ThreeTargets(ActionAsset spell) => new()
        {
            Motion = ActionMotion.CastRelease,
            Category = ActionCategory.MagicFinish,
            Asset = spell,
            Hits = [new ActionHit(10, default), new ActionHit(11, default), new ActionHit(12, default)],
            ReceivedTimestamp = Stopwatch.GetTimestamp()
        };

        [Fact]
        public void EffectPlayer_RunsEachFurtherTargetsPassOnAFollowerBoundToThatTarget()
        {
            var spell = Curaga();
            var effect = new ActionEffectEvent(ActionEffectEventKind.Presentation, 1, 10, Request: ThreeTargets(spell));
            var player = ActionEffectPlayer.ForAction(spell, None(), effect, _ => null);
            Assert.True(player.Start());
            Assert.Equal(3, player.Player.TargetCount);

            var followers = new List<(ActionEffectPlayer Player, int Frame)>();
            var taken = new List<ActionEffectPlayer>();
            for (int frame = 1; frame <= 40; frame++)
            {
                player.Update(1f, Frame, Frame, Frame);
                taken.Clear();
                player.TakeTargetPasses(taken);
                foreach (var follower in taken) followers.Add((follower, frame));
            }

            // Routine frames 15 and 25 on the several-target clock (#773: 0.72 of each frame).
            Assert.Equal(new[] { (11u, 1, 11), (12u, 2, 18) }, followers.Select(f => (f.Player.TargetId, f.Player.TargetPass, f.Frame)));
            Assert.All(followers, f =>
            {
                Assert.Equal(1u, f.Player.ActorId);
                Assert.Same(spell, f.Player.Asset);
                Assert.Equal(1, f.Player.Player.TargetCount);
                Assert.Null(f.Player.Player.ActorRoutineFrames);
                Assert.Equal(player.ClockSpeed, f.Player.ClockSpeed);
            });
            Assert.Equal(10u, player.TargetId);
            Assert.Equal(0, player.TargetPass);
        }

        [Fact]
        public void EffectPlayer_ForOneTarget_MakesNoFollower()
        {
            var spell = Curaga();
            var request = new ActionRequest { Asset = spell, Hits = [new ActionHit(10, default)] };
            var player = ActionEffectPlayer.ForAction(spell, None(), new ActionEffectEvent(ActionEffectEventKind.Presentation, 1, 10, Request: request), _ => null);
            Assert.True(player.Start());

            var taken = new List<ActionEffectPlayer>();
            for (int frame = 0; frame < 40; frame++)
            {
                player.Update(1f, Frame, Frame, Frame);
                player.TakeTargetPasses(taken);
            }

            Assert.Empty(taken);
            Assert.Equal(1, player.Player.TargetCount);
        }

        /// <summary>
        /// A stop after the block, at routine frame 44, reaches the followers too: their <c>tgt0</c> (40 frames from 15 and
        /// 25) would still run.
        /// </summary>
        [Fact]
        public void EffectPlayer_HandsAStopAfterTheBlockToItsFollowers()
        {
            var spell = Curaga(MotionRoutineBuilder.Link(0x03, "none", 30), MotionRoutineBuilder.Command(0x5F, 4, 0, 0, "tgt0"));
            var player = ActionEffectPlayer.ForAction(spell, None(), new ActionEffectEvent(ActionEffectEventKind.Presentation, 1, 10, Request: ThreeTargets(spell)), _ => null);
            Assert.True(player.Start());

            var followers = new List<ActionEffectPlayer>();
            for (int frame = 0; frame < 35; frame++)
            {
                player.Update(1f, Frame, Frame, Frame);
                foreach (var follower in followers) follower.Update(1f, Frame, Frame, Frame);
                player.TakeTargetPasses(followers);
            }

            Assert.Equal(2, followers.Count);
            Assert.All(followers, f => Assert.Equal(0, f.Player.RunningCount));
        }

        /// <summary>
        /// A pass whose follower has finished before the pass's next command gets a new follower (the block here starts the
        /// 2-frame <c>tgt1</c> twice, 8 frames apart).
        /// </summary>
        [Fact]
        public void EffectPlayer_MakesANewFollowerWhenThePassesFollowerHasFinished()
        {
            byte[] dat = PresentationDatBuilder.Dat(
                PresentationDatBuilder.Routine("main", 200,
                    MotionRoutineBuilder.Command(0x31, 2, 1, 0),
                    MotionRoutineBuilder.Link(0x03, "tgt1", 8),
                    MotionRoutineBuilder.Link(0x03, "tgt1", 1),
                    MotionRoutineBuilder.Command(0x32, 2, 0, 0)),
                PresentationDatBuilder.Routine("tgt1", 2, MotionRoutineBuilder.Command(0x01, 2, 2, 0)));
            var spell = new ActionMotionLibrary(id => id == 2807 ? dat : null).Resolve(ActionCategory.MagicFinish, 7, CharacterRace.Unknown)!;
            var request = new ActionRequest { Asset = spell, Hits = [new ActionHit(10, default), new ActionHit(11, default)] };
            var player = ActionEffectPlayer.ForAction(spell, None(), new ActionEffectEvent(ActionEffectEventKind.Presentation, 1, 10, Request: request), _ => null);
            Assert.True(player.Start());

            var followers = new List<ActionEffectPlayer>();
            for (int frame = 0; frame < 30; frame++)
            {
                player.Update(1f, Frame, Frame, Frame);
                foreach (var follower in followers) follower.Update(1f, Frame, Frame, Frame);
                player.TakeTargetPasses(followers);
            }

            Assert.Equal(2, followers.Count);
            Assert.All(followers, f => Assert.Equal((11u, 1), (f.TargetId, f.TargetPass)));
            Assert.NotSame(followers[0], followers[1]);
        }

        /// <summary>Plays <paramref name="main"/> (and <paramref name="routines"/>) on two targets for 30 frames; the followers made.</summary>
        private static List<ActionEffectPlayer> FollowersOf(byte[] main, Action<List<ActionEffectPlayer>>? eachFrame = null, params byte[][] routines)
        {
            byte[] dat = PresentationDatBuilder.Dat(new[] { main }.Concat(routines).ToArray());
            var spell = new ActionMotionLibrary(id => id == 2807 ? dat : null).Resolve(ActionCategory.MagicFinish, 7, CharacterRace.Unknown)!;
            var request = new ActionRequest { Asset = spell, Hits = [new ActionHit(10, default), new ActionHit(11, default)] };
            var player = ActionEffectPlayer.ForAction(spell, None(), new ActionEffectEvent(ActionEffectEventKind.Presentation, 1, 10, Request: request), _ => null);
            Assert.True(player.Start());
            var followers = new List<ActionEffectPlayer>();
            for (int frame = 0; frame < 30; frame++)
            {
                player.Update(1f, Frame, Frame, Frame);
                foreach (var follower in followers) follower.Update(1f, Frame, Frame, Frame);
                player.TakeTargetPasses(followers);
                eachFrame?.Invoke(followers);
            }
            return followers;
        }

        /// <summary>
        /// Two spawns of one pass due in the same frame land on one follower, although a spawn only queues its trigger and the
        /// new follower looks idle until it is advanced.
        /// </summary>
        [Fact]
        public void EffectPlayer_TwoCommandsOfAPassInOneFrame_ShareTheFollower()
        {
            var followers = FollowersOf(PresentationDatBuilder.Routine("main", 200,
                MotionRoutineBuilder.Command(0x31, 2, 1, 0),
                MotionRoutineBuilder.Command(0x02, 4, 0, 30, "g001"),
                MotionRoutineBuilder.Command(0x02, 4, 8, 30, "g002"),
                MotionRoutineBuilder.Command(0x32, 2, 0, 0)));

            Assert.Single(followers);
        }

        /// <summary>A pass whose follower the renderer dropped while it still played gets a new follower for its next command.</summary>
        [Fact]
        public void EffectPlayer_MakesANewFollowerWhenThePassesFollowerWasDropped()
        {
            var followers = FollowersOf(PresentationDatBuilder.Routine("main", 200,
                    MotionRoutineBuilder.Command(0x31, 2, 1, 0),
                    MotionRoutineBuilder.Link(0x03, "long", 8),
                    MotionRoutineBuilder.Link(0x03, "long", 1),
                    MotionRoutineBuilder.Command(0x32, 2, 0, 0)),
                eachFrame: made => { if (made.Count == 1) made[0].Drop(); },
                PresentationDatBuilder.Routine("long", 100, MotionRoutineBuilder.Command(0x01, 2, 100, 0)));

            Assert.Equal(2, followers.Count);
            Assert.NotSame(followers[0], followers[1]);
        }

        /// <summary>
        /// The renderer's room-making choice: the oldest action's own player with no pass to come, else the oldest target's
        /// pass, else the oldest.
        /// </summary>
        [Fact]
        public void IndexToDrop_PrefersAFinishedActionThenAPassThenTheOldest()
        {
            var spell = Curaga();
            ActionEffectPlayer Parent(int targets)
            {
                var request = new ActionRequest { Asset = spell, Hits = Enumerable.Range(10, targets).Select(id => new ActionHit((uint)id, default)).ToArray() };
                var player = ActionEffectPlayer.ForAction(spell, None(), new ActionEffectEvent(ActionEffectEventKind.Presentation, 1, 10, Request: request), _ => null);
                Assert.True(player.Start());
                for (int i = 0; i < 12; i++) player.Update(1f, Frame, Frame, Frame); // its block's passes are queued by now
                return player;
            }
            var pending = Parent(3);
            var follower = new List<ActionEffectPlayer>();
            pending.TakeTargetPasses(follower);
            var done = Parent(1);
            Assert.True(pending.Player.PendingPassCount > 0);
            Assert.Single(follower);

            Assert.Equal(2, ActionEffectPlayer.IndexToDrop(new[] { pending, follower[0], done }, p => p));
            Assert.Equal(1, ActionEffectPlayer.IndexToDrop(new[] { pending, follower[0] }, p => p));
            Assert.Equal(0, ActionEffectPlayer.IndexToDrop(new[] { pending }, p => p));
        }

        [Fact]
        public void Tracker_SendsTheSharedRoutinesOnceToTheFirstTarget()
        {
            var spell = Curaga();
            var caster = PresentationDatBuilder.Caster();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            var tracker = new ActionEffectTracker();
            var events = new List<ActionEffectEvent>();
            entity.Animation.Advance(0f, AnimationCategory.Combat, 0, caster);
            tracker.Step(entity, events);
            tracker.EndFrame();
            Assert.Empty(events);

            // eis9 at 71 (the release's 61 + 5 + 5) x 0.72 = 51 (#773), once: the tracker's cues have no passes.
            entity.Animation.EnqueueAction(ThreeTargets(spell));
            for (int frame = 0; frame < 90; frame++)
            {
                entity.Animation.Advance(Tick, AnimationCategory.Combat, 0, caster);
                tracker.Step(entity, events);
                tracker.EndFrame();
            }

            Assert.Equal(10u, Assert.Single(events, e => e.Kind == ActionEffectEventKind.Presentation).TargetId);
            Assert.Equal(10u, Assert.Single(events, e => e.Kind == ActionEffectEventKind.SharedRoutine && e.Routine == "eis9").TargetId);
        }
    }
}

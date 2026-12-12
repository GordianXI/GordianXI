// tests/Gordian.Engine.Tests/Animation/ActionPresentationTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Engine.Animation;
using Gordian.Engine.Graphics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Tests.Resources;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    /// <summary>
    /// Weapon skills, monster moves, job abilities and spells play their own presentation DAT (#132). The retail data tests
    /// are skipped without the game install.
    /// </summary>
    public class ActionPresentationTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const float Tick = 1f / 60f;
        private readonly ITestOutputHelper _output;

        public ActionPresentationTests(ITestOutputHelper output) => _output = output;

        private sealed class CountingSink : IActionHitSink
        {
            public int Deliveries { get; private set; }
            public void DeliverHits(ActionRequest request, int first, int count) => Deliveries++;
        }

        // --- File ids -------------------------------------------------------------------------------------------------

        [Theory]
        [InlineData(CharacterRace.HumeMale, 1, 0, 33228)]      // Fast Blade, ROM/76/30
        [InlineData(CharacterRace.HumeMale, 1, 1, 33484)]      // its waist companion A, ROM/76/124
        [InlineData(CharacterRace.HumeMale, 1, 2, 33740)]      // companion B, ROM/77/80
        [InlineData(CharacterRace.HumeMale, 259, 0, 61454)]    // extended bank, ROM/204/17
        [InlineData(CharacterRace.HumeMale, 259, 1, 61470)]
        [InlineData(CharacterRace.HumeFemale, 166, 0, 34161)]  // Tachi: Enpi, ROM/101/76
        [InlineData(CharacterRace.TaruMale, 5, 0, 36304)]
        [InlineData(CharacterRace.TaruFemale, 5, 0, 36304)]    // both Tarutaru load one file
        [InlineData(CharacterRace.Galka, 271, 0, 61754)]
        [InlineData(CharacterRace.HumeMale, 272, 0, -1)]       // past the extended bank
        [InlineData(CharacterRace.Unknown, 1, 0, -1)]
        public void WeaponSkillFileId_FollowsThePerRaceBanks(CharacterRace race, int animation, int companion, int fileId) =>
            Assert.Equal(fileId, ActionMotionLibrary.WeaponSkillFileId(race, animation, companion));

        [Theory]
        [InlineData(186, 4086)]   // Bubble Shower (crab), ROM/14/50
        [InlineData(188, 4088)]   // Big Scissors
        [InlineData(505, 4405)]
        [InlineData(513, 50160)]  // Moonlit Charge (Fenrir)
        [InlineData(527, 50174)]  // Fire II (Ifrit)
        [InlineData(1791, 51438)]
        [InlineData(1792, -1)]    // not located
        [InlineData(0, -1)]       // the placeholder
        public void MonsterSkillFileId_UsesTheTwoLocatedRanges(int animation, int fileId) =>
            Assert.Equal(fileId, ActionMotionLibrary.MonsterSkillFileId(animation));

        [Theory]
        [InlineData(0, 49391)]    // Healing Ruby (Carbuncle), ROM/118/21
        [InlineData(86, 49477)]   // Predator Claws (Garuda), ROM/118/69 (#916)
        [InlineData(185, 49576)]  // the last file of the run
        [InlineData(186, -1)]
        [InlineData(-1, -1)]
        public void PetSkillFileId_IsTheirOwnRun(int animation, int fileId) =>
            Assert.Equal(fileId, ActionMotionLibrary.PetSkillFileId(animation));

        [Fact]
        public void AbilityAndSpellFileIds_AreOffsetsOfTheAnimation()
        {
            Assert.Equal(4412, ActionMotionLibrary.JobAbilityFileId(0));   // Berserk, ROM/15/89
            Assert.Equal(4429, ActionMotionLibrary.JobAbilityFileId(17));
            Assert.Equal(-1, ActionMotionLibrary.JobAbilityFileId(500));
            Assert.Equal(2801, ActionMotionLibrary.SpellFileId(1));        // Cure, ROM/10/9
            Assert.Equal(2944, ActionMotionLibrary.SpellFileId(144));      // Fire, ROM/11/17
            Assert.Equal(-1, ActionMotionLibrary.SpellFileId(0));
            Assert.Equal(-1, ActionMotionLibrary.SpellFileId(1100));
        }

        [Theory]
        [InlineData(ActionCategory.SkillFinish, ActionAssetKind.WeaponSkill)]
        [InlineData(ActionCategory.MobSkillFinish, ActionAssetKind.MonsterSkill)]
        [InlineData(ActionCategory.PetSkillFinish, ActionAssetKind.PetSkill)]
        [InlineData(ActionCategory.AbilityFinish, ActionAssetKind.JobAbility)]
        [InlineData(ActionCategory.Dancer, ActionAssetKind.JobAbility)]
        [InlineData(ActionCategory.RuneFencer, ActionAssetKind.JobAbility)]
        [InlineData(ActionCategory.MagicFinish, ActionAssetKind.Spell)]
        public void KindOf_MapsTheFinishPackets(ActionCategory category, ActionAssetKind kind) =>
            Assert.Equal(kind, ActionMotionLibrary.KindOf(category));

        [Fact]
        public void KindOf_HasNothingForStartsAttacksAndItems()
        {
            Assert.Null(ActionMotionLibrary.KindOf(ActionCategory.BasicAttack));
            Assert.Null(ActionMotionLibrary.KindOf(ActionCategory.MagicStart));
            Assert.Null(ActionMotionLibrary.KindOf(ActionCategory.ItemFinish));
        }

        // --- A synthetic job ability DAT -----------------------------------------------------------------------------

        /// <summary>
        /// A job ability DAT as retail lays it out (Sneak Attack, file 4429): <c>main</c> plays the actor's own
        /// <c>cm0?</c> and <c>cm1?</c>, starts <c>hit0</c> and shows the result through <c>mdam</c> at tick 90.
        /// </summary>
        private static byte[] JobAbilityDat() =>
            PresentationDatBuilder.Section("main", DatSectionType.EffectRoutine, MotionRoutineBuilder.Routine(120,
                    MotionRoutineBuilder.PlayClip("cm0?", 40, 40, 10, 10, 1),
                    MotionRoutineBuilder.PlayClip("cm1?", 0, 80, 10, 20, 1),
                    MotionRoutineBuilder.Link(0x03, "hit0", 50),
                    MotionRoutineBuilder.Link(0x03, "mdam", 30)))
                .Concat(PresentationDatBuilder.Section("hit0", DatSectionType.EffectRoutine, MotionRoutineBuilder.Routine(75)))
                .ToArray();

        private static AnimationClip Clip(string name, float seconds) => new()
        {
            Name = name,
            KeyFrameDuration = 1f,
            NumFrames = (int)(seconds * 30f) + 1
        };

        private static EntityModel Model()
        {
            var model = new EntityModel { Name = "Test" };
            foreach (var name in new[] { "idl", "btl", "wlk", "run" }) model.Animations[name] = Clip(name, 1f);
            model.Animations["cm0"] = Clip("cm0", 1f);
            model.Animations["cm1"] = Clip("cm1", 2f);
            model.RebuildMotionRoutines();
            return model;
        }

        [Fact]
        public void Library_ReadsTheFileOnceAndCachesMisses()
        {
            var asked = new List<int>();
            var library = new ActionMotionLibrary(id =>
            {
                asked.Add(id);
                return id == 4429 ? JobAbilityDat() : null;
            });

            var asset = library.Resolve(ActionCategory.AbilityFinish, 17, CharacterRace.Unknown);
            Assert.NotNull(asset);
            Assert.Equal(ActionAssetKind.JobAbility, asset!.Kind);
            Assert.Equal(4429, asset.FileId);
            Assert.NotNull(asset.Motion);
            Assert.True(asset.Effects!.Routines.ContainsKey("main"));
            Assert.Same(asset, library.Resolve(ActionCategory.Dancer, 17, CharacterRace.Unknown));

            Assert.Null(library.Resolve(ActionCategory.AbilityFinish, 18, CharacterRace.Unknown));
            Assert.Null(library.Resolve(ActionCategory.AbilityFinish, 18, CharacterRace.Unknown));
            Assert.Equal(new[] { 4429, 4430 }, asked);

            // A weapon skill needs a race; a basic attack has no presentation.
            Assert.Null(library.Resolve(ActionCategory.SkillFinish, 1, CharacterRace.Unknown));
            Assert.Null(library.Resolve(ActionCategory.BasicAttack, 1, CharacterRace.HumeMale));
        }

        [Fact]
        public void Presentation_LinksIntoTheActorsOwnClips()
        {
            var library = new ActionMotionLibrary(id => id == 4429 ? JobAbilityDat() : null);
            var asset = library.Resolve(ActionCategory.AbilityFinish, 17, CharacterRace.Unknown)!;
            var model = Model();
            var routine = asset.Motion!.BuildOnModel(model, ActionAsset.MainRoutine);
            Assert.NotNull(routine);
            Assert.Equal(new[] { ("cm0", 0), ("cm1", 40) }, routine!.Segments.Select(s => (s.ClipName, s.StartTick)).ToArray());
            Assert.Equal(new[] { 90 }, routine.HitTicks);
            Assert.Same(routine, asset.Motion.BuildOnModel(model, ActionAsset.MainRoutine)); // cached per model

            // A model without the clips gets nothing to play: the stand-in plays instead.
            var bare = new EntityModel { Name = "Bare" };
            bare.Animations["idl"] = Clip("idl", 1f);
            bare.RebuildMotionRoutines();
            Assert.Empty(asset.Motion.BuildOnModel(bare, ActionAsset.MainRoutine)?.Segments ?? []);
        }

        [Fact]
        public void BankClipForAnotherSkeleton_IsNotPlayed()
        {
            var clip = new AnimationClip
            {
                Name = "wz10",
                KeyFrameDuration = 1f,
                NumFrames = 2,
                Tracks = new Dictionary<int, BoneAnimationTrack> { [0] = new() { JointIndex = 0 }, [60] = new() { JointIndex = 60 } }
            };
            Assert.False(EventMotionBank.FitsSkeleton(clip, 48));
            Assert.True(EventMotionBank.FitsSkeleton(clip, 94));
        }

        [Fact]
        public void Presentation_PlaysItsMainAndLandsTheHitAtItsTick()
        {
            var library = new ActionMotionLibrary(id => id == 4429 ? JobAbilityDat() : null);
            var asset = library.Resolve(ActionCategory.AbilityFinish, 17, CharacterRace.Unknown)!;
            var model = Model();
            var sink = new CountingSink();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);
            state.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Ability,
                Category = ActionCategory.AbilityFinish,
                Asset = asset,
                Hits = [new ActionHit(2, default)],
                Sink = sink,
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal(ActionAsset.MainRoutine, state.ActiveRoutine!.Name);
            Assert.Equal("cm0", state.CurrentClip!.Name);

            for (int i = 0; i < 45; i++) state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal("cm1", state.CurrentClip!.Name);
            Assert.Equal(0, sink.Deliveries);

            for (int i = 0; i < 50; i++) state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Equal(1, sink.Deliveries);

            for (int i = 0; i < 30; i++) state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.False(state.IsPlayingAction);
            Assert.Equal("btl", state.CurrentClip!.Name);
        }

        /// <summary>
        /// A presentation whose result shows after its last clip (Cure: the release ends near tick 121, <c>mdam</c> at 265)
        /// gives the body back at the clip's end; the hit stays with the queue's timer instead of landing early.
        /// </summary>
        [Fact]
        public void Presentation_EndingBeforeItsHit_LeavesTheHitToTheTimer()
        {
            byte[] dat = PresentationDatBuilder.Section("main", DatSectionType.EffectRoutine, MotionRoutineBuilder.Routine(240,
                    MotionRoutineBuilder.PlayClip("cm0?", 200, 60, 10, 10, 1),
                    MotionRoutineBuilder.Link(0x03, "mdam", 40)));
            var library = new ActionMotionLibrary(id => id == 2801 ? dat : null);
            var asset = library.Resolve(ActionCategory.MagicFinish, 1, CharacterRace.Unknown)!;
            var model = Model();
            var sink = new CountingSink();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, model);
            var request = new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = asset,
                Hits = [new ActionHit(2, default)],
                Sink = sink,
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            };
            state.EnqueueAction(request);
            for (int i = 0; i < 80; i++) state.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.False(state.IsPlayingAction);
            Assert.Equal(0, sink.Deliveries);
            Assert.True(request.HitsDetached);
            Assert.Equal(200, request.HitTick);
        }

        /// <summary>
        /// #772: the body plays a spell on one target with its result after the caster's release (tick 65 of
        /// <see cref="PresentationDatBuilder.SpellMain"/>), and on several targets on the faster clock (#773: 65 x 0.72 = 47).
        /// </summary>
        [Theory]
        [InlineData(1, 65)]
        [InlineData(2, 47)]
        public void Presentation_HitWaitsOnTheRelease_FasterForSeveralTargets(int targets, int hitTick)
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain());
            var asset = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Combat, 0, caster);
            var request = new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = asset,
                Hits = Enumerable.Range(2, targets).Select(id => new ActionHit((uint)id, default)).ToArray(),
                Sink = new CountingSink(),
                ReceivedTimestamp = Stopwatch.GetTimestamp()
            };
            state.EnqueueAction(request);
            state.Advance(Tick, AnimationCategory.Combat, 0, caster);

            Assert.Same(asset.Motion!.BuildOnModel(caster, ActionAsset.MainRoutine, targets > 1), state.ActiveRoutine);
            Assert.Equal(hitTick, request.HitTick);
        }

        [Fact]
        public void Queue_ShowsDetachedHitsAtTheirTick()
        {
            var combat = new CombatState();
            var world = new WorldState();
            var queue = new ActionPlaybackQueue(combat, world);
            world.UpsertEntity(new WorldEntity(2, 2, EntityType.Monster) { Position = Vector3.Zero, Hpp = 100 });
            int landed = 0;
            queue.HitLanded += (_, _) => landed++;
            var record = new CombatActionRecord { ActorId = 1, Category = ActionCategory.AbilityFinish, ActionId = 17 };
            var target = new CombatActionTargetRecord { TargetId = 2 };
            target.Results.Add(new CombatActionResult { Animation = 17 });
            record.Targets.Add(target);
            queue.Dispatch(record);
            Assert.Equal(1, queue.OutstandingCount);

            // As if the actor had started it and its body motion ended before the hit tick.
            long start = Stopwatch.GetTimestamp();
            var posted = GetOutstanding(queue);
            posted.MarkAccepted(start);
            posted.MarkStarted(start, 120); // 2 s
            posted.DetachHits();
            queue.Update(start + Stopwatch.Frequency); // 1 s: not yet, although past the usual fallback of a started request
            Assert.Equal(0, landed);
            queue.Update(start + (long)(Stopwatch.Frequency * 2.01));
            Assert.Equal(1, landed);
        }

        private static ActionRequest GetOutstanding(ActionPlaybackQueue queue) => queue.Outstanding()[0];

        [Fact]
        public void Queue_AttachesThePresentationByCategoryAndRace()
        {
            var asked = new List<int>();
            var library = new ActionMotionLibrary(id =>
            {
                asked.Add(id);
                return id is 33228 or 4429 ? JobAbilityDat() : null;
            });
            var combat = new CombatState();
            var world = new WorldState();
            var queue = new ActionPlaybackQueue(combat, world, library);
            var player = new WorldEntity(1, 1, EntityType.Player);
            player.Appearance.GrapIdTable[0] = (ushort)((byte)CharacterRace.HumeMale << 8);
            world.UpsertEntity(player);
            world.UpsertEntity(new WorldEntity(2, 2, EntityType.Monster) { Hpp = 100 });

            ActionRequest Post(ActionCategory category, ushort animation)
            {
                var record = new CombatActionRecord { ActorId = 1, Category = category, ActionId = 32 };
                var target = new CombatActionTargetRecord { TargetId = 2 };
                target.Results.Add(new CombatActionResult { Animation = animation });
                record.Targets.Add(target);
                queue.Dispatch(record);
                var field = typeof(ActionPlaybackQueue).GetField("_outstanding", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var list = (List<ActionRequest>)field.GetValue(queue)!;
                return list[^1];
            }

            var ws = Post(ActionCategory.SkillFinish, 1);
            Assert.Equal(33228, ws.Asset!.FileId);
            Assert.Equal(ActionMotion.Swing, ws.Motion); // the stand-in if the body cannot play it
            Assert.Equal(2u, ws.PrimaryTargetId);
            Assert.Contains(33484, asked); // the waist companion

            var ja = Post(ActionCategory.AbilityFinish, 17);
            Assert.Equal(4429, ja.Asset!.FileId);

            // A fixed-model actor has no weapon skill bank.
            player.Appearance.ModelId = 300;
            Assert.Null(Post(ActionCategory.SkillFinish, 2).Asset);
        }

        /// <summary>A cast, weapon skill or ability request leaves at once, not on the next 250 ms tick (round 2: casting felt delayed).</summary>
        [Fact]
        public async System.Threading.Tasks.Task ActionRequests_AreFlushedAtOnce()
        {
            var priorities = new List<bool>();
            var module = new Gordian.Core.Network.Packets.CombatPacketModule(new CombatState(), new LocalPlayerState(),
                (_, highPriority) => { priorities.Add(highPriority); return System.Threading.Tasks.Task.CompletedTask; });
            await module.RequestCastMagicAsync(2, 2, 1);
            await module.RequestWeaponskillAsync(2, 2, 32);
            await module.RequestJobAbilityAsync(2, 2, 17);
            Assert.Equal(new[] { true, true, true }, priorities);
        }

        // --- Effects ---------------------------------------------------------------------------------------------------

        [Theory]
        [InlineData(ParticleAttachType.TargetActor, true)]
        [InlineData(ParticleAttachType.TargetActorSourceFacing, true)]
        [InlineData(ParticleAttachType.TargetToSourceBasis, true)]
        [InlineData(ParticleAttachType.SourceActor, false)]
        [InlineData(ParticleAttachType.SourceToTargetBasis, false)]
        [InlineData(ParticleAttachType.SourceActorWeapon, false)]
        [InlineData(ParticleAttachType.None, false)]
        public void TargetSideGenerators_RideTheTarget(ParticleAttachType attach, bool target)
        {
            var generator = new ParticleGeneratorDefinition { AttachType = attach };
            Assert.Equal(target, ActionEffectPlayer.IsTargetSide(generator));
        }

        private static List<ActionEffectEvent> Step(ActionEffectTracker tracker, WorldEntity entity)
        {
            var events = new List<ActionEffectEvent>();
            tracker.Step(entity, events);
            tracker.EndFrame();
            return events;
        }

        [Fact]
        public void Tracker_StartsEachPresentationOnce()
        {
            var library = new ActionMotionLibrary(id => id == 4429 ? JobAbilityDat() : null);
            var asset = library.Resolve(ActionCategory.AbilityFinish, 17, CharacterRace.Unknown)!;
            var model = Model();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            var tracker = new ActionEffectTracker();

            entity.Animation.Advance(0f, AnimationCategory.Combat, 0, model);
            Assert.Empty(Step(tracker, entity));

            entity.Animation.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.Ability, Asset = asset, Hits = [new ActionHit(7, default)], ReceivedTimestamp = Stopwatch.GetTimestamp()
            });
            entity.Animation.Advance(Tick, AnimationCategory.Combat, 0, model);
            var started = Assert.Single(Step(tracker, entity));
            Assert.Equal(ActionEffectEventKind.Presentation, started.Kind);
            Assert.Same(asset, started.Request!.Asset);
            Assert.Equal(7u, started.TargetId);
            entity.Animation.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Empty(Step(tracker, entity)); // the same action

            // An action without a presentation starts nothing.
            entity.Animation.EnqueueAction(new ActionRequest { Motion = ActionMotion.Ability, ReceivedTimestamp = Stopwatch.GetTimestamp() });
            for (int i = 0; i < 200; i++) entity.Animation.Advance(Tick, AnimationCategory.Combat, 0, model);
            Assert.Empty(Step(tracker, entity));
        }

        /// <summary>An op 0x19 command (spell effect): u32 spell animation at +8.</summary>
        private static byte[] SpellEffectCommand(int animation, int delay = 0)
        {
            var command = new byte[12];
            command[0] = 0x19;
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(1), 3);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(4), (ushort)delay);
            BinaryPrimitives.WriteUInt32LittleEndian(command.AsSpan(8), (uint)animation);
            return command;
        }

        /// <summary>
        /// A caster's effect links, after retail's: the chant <c>cawh</c> plays <c>mw0?</c> looping and links the shared circle
        /// <c>ner2</c>; the release <c>shwh</c> links the shared stop <c>stwh</c> and flash <c>eis4</c>, and the local
        /// <c>sswh</c> that plays the clips (without retail's wait on <c>wash</c>: <see cref="PresentationDatBuilder.Caster"/>
        /// has it); <c>spop</c> plays spell effect 921 (a Trust appearing).
        /// </summary>
        private static EntityModel Caster()
        {
            var model = new EntityModel { Name = "Caster" };
            foreach (var name in new[] { "idl", "btl", "wlk", "run", "mw0", "mw1" }) model.Animations[name] = Clip(name, 1f);
            void Add(string name, byte[] payload) => model.RawMotionRoutines[name] = MotionRoutineDecoder.Decode(payload, name)!;
            Add("cawh", MotionRoutineBuilder.Routine(93,
                MotionRoutineBuilder.PlayClip("mw0?", 0, 93, 10, 10, 23),
                MotionRoutineBuilder.Link(0x03, "hwmg", 0),
                MotionRoutineBuilder.Link(0x03, "ner2", 0)));
            Add("shwh", MotionRoutineBuilder.Routine(1,
                MotionRoutineBuilder.Link(0x03, "stwh", 0),
                MotionRoutineBuilder.Link(0x03, "eis4", 1),
                MotionRoutineBuilder.Link(0x03, "sswh", 0)));
            Add("sswh", MotionRoutineBuilder.Routine(60, MotionRoutineBuilder.PlayClip("mw1?", 60, 60, 10, 20, 1)));
            Add("spop", MotionRoutineBuilder.Routine(0, SpellEffectCommand(921)));
            model.RebuildMotionRoutines();
            return model;
        }

        [Fact]
        public void RoutineEffects_FollowLocalLinks_AndNameTheSharedRoutines()
        {
            var model = Caster();
            Assert.Equal(new[] { new RoutineEffectCue(0, "ner2") }, model.GetRoutineEffects("cawh"));
            Assert.Equal(new[] { new RoutineEffectCue(0, "stwh"), new RoutineEffectCue(0, "eis4") }, model.GetRoutineEffects("shwh"));
            Assert.Equal(new[] { new RoutineEffectCue(0, string.Empty, 921) }, model.GetRoutineEffects("spop"));
            Assert.Empty(model.GetRoutineEffects("sswh"));
        }

        /// <summary>
        /// The chant starts its circle; the release replaces the chant, so the circle is reported over (the renderer stops
        /// it, as the release's own <c>stwh</c> does) and the release's stop and flash start.
        /// </summary>
        [Fact]
        public void Tracker_ReportsSharedRoutinesOnTheRoutineClock_AndTheChantsEnd()
        {
            var model = Caster();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            var tracker = new ActionEffectTracker();
            entity.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            Assert.Empty(Step(tracker, entity));

            entity.Animation.EnqueueAction(new ActionRequest { Motion = ActionMotion.Routine, Routine = "cawh", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            var chant = Assert.Single(Step(tracker, entity));
            Assert.Equal((ActionEffectEventKind.SharedRoutine, "ner2"), (chant.Kind, chant.Routine));
            for (int i = 0; i < 60; i++) entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Empty(Step(tracker, entity));

            entity.Animation.EnqueueAction(new ActionRequest { Motion = ActionMotion.Routine, Routine = "shwh", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            var release = Step(tracker, entity);
            Assert.Equal(new[] { (ActionEffectEventKind.ActionEnded, "ner2"), (ActionEffectEventKind.SharedRoutine, "stwh"), (ActionEffectEventKind.SharedRoutine, "eis4") },
                release.Select(e => (e.Kind, e.Routine)).ToArray());
        }

        /// <summary>
        /// #710 round 5: a casket opened in view plays <c>sp00</c> as its state routine, and its glow <c>ef00</c> (the model's
        /// own generators) is asked for on the casket when the routine's clock reaches tick 24, once. Before, the link was
        /// followed only for its sound and nothing was reported, so the glow was never drawn.
        /// </summary>
        [Fact]
        public void Tracker_StartsTheModelsOwnEffectRoutine_ThatAStateRoutineLinks()
        {
            var casket = StateModelBuilder.Casket();
            var entity = new WorldEntity(0x0106428A, 1, EntityType.Npc);
            var tracker = new ActionEffectTracker();
            for (int i = 0; i < 5; i++) entity.Animation.Advance(Tick, AnimationCategory.Idle, 4, casket);
            Assert.Empty(Step(tracker, entity));

            var beforeTick24 = new List<ActionEffectEvent>();
            for (int i = 0; i < 20; i++)
            {
                entity.Animation.Advance(Tick, AnimationCategory.Idle, 1, casket);
                beforeTick24.AddRange(Step(tracker, entity));
            }
            Assert.True(entity.Animation.ActionTicks < 24);
            Assert.Empty(beforeTick24);

            var events = new List<ActionEffectEvent>();
            for (int i = 0; i < 20; i++)
            {
                entity.Animation.Advance(Tick, AnimationCategory.Idle, 1, casket);
                events.AddRange(Step(tracker, entity));
            }
            Assert.Equal("sp00", entity.Animation.ActiveRoutine?.Name);
            var glow = Assert.Single(events);
            Assert.Equal((ActionEffectEventKind.ModelRoutine, "ef00", 0x0106428Au), (glow.Kind, glow.Routine, glow.ActorId));
        }

        /// <summary>
        /// An S2C 0x038 routine the body plays as a motion (<see cref="ActorEffectRequest.PlaysAsMotion"/>) brings its model's
        /// own generators with it (#710 round 5): the viewport leaves them to the tracker, which names the routine as the
        /// model's own once the motion starts.
        /// </summary>
        [Fact]
        public void Tracker_StartsTheModelsOwnGenerators_OfAnEventMotionItPlays()
        {
            var model = Model();
            model.Animations["op0"] = Clip("op0", 1.56f);
            model.RawMotionRoutines["open"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(93,
                MotionRoutineBuilder.PlayClip("op0?", 0, 93, 0, 0, 1),
                MotionRoutineBuilder.Command(0x02, 4, 0, 30, "gl00")), "open")!;
            model.RebuildMotionRoutines();
            var entity = new WorldEntity(0x0106428B, 2, EntityType.Npc);
            var tracker = new ActionEffectTracker();
            entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Empty(Step(tracker, entity));

            entity.Animation.EnqueueAction(new ActionRequest { Motion = ActionMotion.EventMotion, Routine = "open", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            entity.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            var events = Step(tracker, entity);

            Assert.Equal("open", entity.Animation.ActiveRoutine?.Name);
            var own = Assert.Single(events);
            Assert.Equal((ActionEffectEventKind.ModelRoutine, "open"), (own.Kind, own.Routine));
        }

        /// <summary>
        /// A presentation's own effect routines are played by its own player, so of the effect routines its <c>main</c> reaches
        /// only the actor's are named (#710 round 5): <c>hit0</c> starts a generator of the presentation DAT, <c>glw0</c> one
        /// of the actor's.
        /// </summary>
        [Fact]
        public void PresentationEffects_NameTheActorsOwnRoutines_NotThePresentations()
        {
            byte[] dat = PresentationDatBuilder.Section("main", DatSectionType.EffectRoutine, MotionRoutineBuilder.Routine(120,
                    MotionRoutineBuilder.PlayClip("cm0?", 40, 40, 10, 10, 1),
                    MotionRoutineBuilder.Link(0x03, "hit0", 0),
                    MotionRoutineBuilder.Link(0x03, "glw0", 0)))
                .Concat(PresentationDatBuilder.Section("hit0", DatSectionType.EffectRoutine, MotionRoutineBuilder.Routine(75, MotionRoutineBuilder.Command(0x02, 4, 0, 30, "gp00"))))
                .ToArray();
            var asset = new ActionMotionLibrary(id => id == 4429 ? dat : null).Resolve(ActionCategory.AbilityFinish, 17, CharacterRace.Unknown)!;
            var model = Model();
            model.RawMotionRoutines["glw0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(30, MotionRoutineBuilder.Command(0x02, 4, 0, 30, "gl00")), "glw0")!;
            model.RebuildMotionRoutines();

            Assert.Equal(new[] { new RoutineEffectCue(40, "glw0", IsModelRoutine: true) }, asset.Motion!.GetEffectsOnModel(model, ActionAsset.MainRoutine));
        }

        [Fact]
        public void Tracker_PlaysTheSummonedEffect_WhenATrustAppears()
        {
            var model = Caster();
            var trust = new WorldEntity(9, 9, EntityType.Trust) { IsPetSpawning = true };
            double clock = 100.0;
            var tracker = new ActionEffectTracker(null, () => clock);
            // Its model loads a few frames after the spawn (#793): not seen until then, so its appearance still plays.
            Assert.Empty(Step(tracker, trust));
            trust.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            // First seen, it is hidden until its appearance starts (#889), a moment later.
            Assert.Empty(Step(tracker, trust));
            Assert.Equal(0f, trust.ActorColor.Sample(clock).W);
            clock += ActionEffectTracker.PetRoutineDelaySeconds;
            // Due, but drawn before the frame's step starts it: still hidden, not flashed in for a frame.
            Assert.Equal(0f, trust.ActorColor.Sample(clock).W);
            var appear = Assert.Single(Step(tracker, trust));
            Assert.Equal((ActionEffectEventKind.SpellEffect, 921, 9u), (appear.Kind, appear.SpellAnimation, appear.ActorId));
            // This spop's presentation has no file here, so nothing takes over: shown once the hide's overlap ends.
            Assert.Equal(1f, trust.ActorColor.Sample(clock + ActionEffectTracker.HideOverlapSeconds).W);
            Assert.Empty(Step(tracker, trust)); // once
        }

        /// <summary>
        /// A pet's appearance or departure presentation, after the avatars' (#889: Carbuncle's 600, file 3400): <c>main</c>
        /// plays the pet's own <c>cm0?</c> over 40 ticks, hides it at once (0x29 to alpha 0) and brings it in at tick 54
        /// (0x29 to <c>80808080</c> over 4).
        /// </summary>
        private static byte[] PetPresentationDat() => PresentationDatBuilder.Routine("main", 120,
            MotionRoutineBuilder.PlayClip("cm0?", 0, 40, 0, 0, 1),
            EffectRoutineBuilder.ColorCommand(0x29, 54, 0, 0x00808080),
            EffectRoutineBuilder.ColorCommand(0x29, 0, 4, 0x80808080));

        /// <summary>A pet model whose <c>spop</c> plays spell animation 600 and whose <c>sdep</c> plays 608, as Carbuncle's.</summary>
        private static EntityModel Avatar()
        {
            var model = Model();
            model.RawMotionRoutines["spop"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(0, SpellEffectCommand(600)), "spop")!;
            model.RawMotionRoutines["sdep"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(0, SpellEffectCommand(608)), "sdep")!;
            model.RebuildMotionRoutines();
            return model;
        }

        private static ActionMotionLibrary AvatarLibrary() =>
            new(id => id is 3400 or 3408 ? PetPresentationDat() : null);

        /// <summary>
        /// #889: a summoned avatar appearing plays its presentation's effects (the spell effect), and its colour and clips on
        /// its own body: hidden at first and brought in at tick 54 while its clip plays. The body's presentation brings no
        /// effects of its own: they came with the spell effect.
        /// </summary>
        [Fact]
        public void Tracker_PlaysAPetsAppearanceOnItsBody()
        {
            var library = AvatarLibrary();
            var model = Avatar();
            var pet = new WorldEntity(9, 9, EntityType.Pet) { IsPetSpawning = true };
            double clock = 100.0;
            var tracker = new ActionEffectTracker(library.ResolveSpellEffect, () => clock);
            pet.Animation.Advance(0f, AnimationCategory.Idle, 0, model);

            Assert.Empty(Step(tracker, pet));
            clock += ActionEffectTracker.PetRoutineDelaySeconds;
            var appear = Assert.Single(Step(tracker, pet));
            Assert.Equal((ActionEffectEventKind.SpellEffect, 600), (appear.Kind, appear.SpellAnimation));
            Assert.Equal(0f, pet.ActorColor.Sample(clock + 0.5).W, 3);
            Assert.Equal(1f, pet.ActorColor.Sample(clock + 2.0).W, 3);

            pet.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.True(pet.Animation.ActiveRequest?.IsPetPresentation);
            Assert.Equal("cm0", pet.Animation.ActiveRoutine?.Segments[0].ClipName);
            Assert.Empty(Step(tracker, pet));
        }

        /// <summary>
        /// #889: the PetKillFlag (with status 3, as a Release sends it) plays the pet's departure once, a moment later: its
        /// effects, and its clips on the body, which lies dead meanwhile.
        /// </summary>
        [Fact]
        public void Tracker_PlaysAPetsDepartureOnce_OnItsDeadBody()
        {
            var library = AvatarLibrary();
            var model = Avatar();
            var pet = new WorldEntity(9, 9, EntityType.Pet);
            double clock = 100.0;
            var tracker = new ActionEffectTracker(library.ResolveSpellEffect, () => clock);
            pet.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            Assert.Empty(Step(tracker, pet));

            pet.IsPetDeparting = true;
            Assert.Empty(Step(tracker, pet)); // a moment later
            clock += ActionEffectTracker.PetRoutineDelaySeconds;
            var leave = Assert.Single(Step(tracker, pet));
            Assert.Equal((ActionEffectEventKind.SpellEffect, 608), (leave.Kind, leave.SpellAnimation));
            Assert.Empty(Step(tracker, pet)); // once
            pet.Animation.Advance(Tick, AnimationCategory.Death, 0, model);
            pet.Animation.Advance(Tick, AnimationCategory.Death, 0, model);
            Assert.True(pet.Animation.ActiveRequest?.IsPetPresentation);
        }

        /// <summary>#889: a pet just summoned whose model has no <c>spop</c> (a jug pet, a wyvern) is not hidden.</summary>
        [Fact]
        public void Tracker_DoesNotHideAPetWithoutAnAppearance()
        {
            var pet = new WorldEntity(11, 11, EntityType.Pet) { IsPetSpawning = true };
            pet.Animation.Advance(0f, AnimationCategory.Idle, 0, Model());
            double clock = 100.0;
            Assert.Empty(Step(new ActionEffectTracker(AvatarLibrary().ResolveSpellEffect, () => clock), pet));
            Assert.Equal(1f, pet.ActorColor.Sample(clock).W);
        }

        /// <summary>#889: a pet first seen long after its PetKillFlag came shows no departure.</summary>
        [Fact]
        public void Tracker_DoesNotPlayAnOldDeparture()
        {
            var late = new WorldEntity(10, 10, EntityType.Pet) { IsPetDeparting = true };
            late.PetDepartureTimestamp = Stopwatch.GetTimestamp() - (long)((ActionEffectTracker.MaxPetEffectDelaySeconds + 1) * Stopwatch.Frequency);
            late.Animation.Advance(0f, AnimationCategory.Idle, 0, Avatar());
            double clock = 100.0;
            var tracker = new ActionEffectTracker(AvatarLibrary().ResolveSpellEffect, () => clock);
            Assert.Empty(Step(tracker, late));
            clock += ActionEffectTracker.PetRoutineDelaySeconds;
            Assert.Empty(Step(tracker, late));
        }

        /// <summary>
        /// #377: a Trust first drawn long after its spawn flag arrived (the viewport switched to the character who saw it
        /// appear while hidden; the flag stays set until the Trust's next general update) does not appear again, and a new
        /// tracker (a switch clears it) stays quiet for an actor whose last action is long under way.
        /// </summary>
        [Fact]
        public void Tracker_DoesNotReplayAnOldSpawn_OrAnActionUnderWay()
        {
            var model = Caster();
            var trust = new WorldEntity(9, 9, EntityType.Trust) { IsPetSpawning = true };
            trust.PetSpawnTimestamp = Stopwatch.GetTimestamp() - (long)((ActionEffectTracker.MaxPetEffectDelaySeconds + 1) * Stopwatch.Frequency);
            trust.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            Assert.Empty(Step(new ActionEffectTracker(), trust));
            Assert.False(ActionEffectTracker.IsFreshSpawn(new WorldEntity(10, 10, EntityType.Trust), Stopwatch.GetTimestamp()));

            var caster = new WorldEntity(1, 1, EntityType.Player);
            caster.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            caster.Animation.EnqueueAction(new ActionRequest { Motion = ActionMotion.Routine, Routine = "cawh", ReceivedTimestamp = Stopwatch.GetTimestamp() });
            for (int i = 0; i < 30; i++) caster.Animation.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Empty(Step(new ActionEffectTracker(), caster));
        }

        /// <summary>
        /// A cast's start and finish in one datagram (an instant cast, round 1 C7 / D3): the chant gives way to the waiting
        /// release after a few ticks instead of holding the body for 30 s until the release went stale.
        /// </summary>
        [Fact]
        public void Chant_WithTheReleaseAlreadyQueued_GivesWayAtOnce()
        {
            var model = Caster();
            var state = new EntityAnimationState();
            state.Advance(0f, AnimationCategory.Idle, 0, model);
            long now = Stopwatch.GetTimestamp();
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.Routine, Routine = "cawh", ReceivedTimestamp = now });
            state.EnqueueAction(new ActionRequest { Motion = ActionMotion.Routine, Routine = "shwh", ReceivedTimestamp = now });
            state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("cawh", state.ActiveRoutine!.Name);
            for (int i = 0; i < 10; i++) state.Advance(Tick, AnimationCategory.Idle, 0, model);
            Assert.Equal("shwh", state.ActiveRoutine!.Name);
        }

        // --- Retail data -----------------------------------------------------------------------------------------------

        /// <summary>
        /// #328: most spells and job abilities sound through audio generators. Fire (spell 144, file 2944) starts
        /// <c>gs00</c> (sound 3032) and Berserk (job ability 0, file 4412) <c>g00s</c> (7001); Cure (spell 1, file 2801) has
        /// no generator and plays its pointer <c>0303</c> (3037) as a sound command. The merged cues on the actor hold both
        /// kinds in tick order.
        /// </summary>
        [Fact]
        public void Retail_SpellsAndAbilities_SoundThroughTheirGeneratorsOrCommands()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            foreach (var (category, animation, sound, generator) in new[]
            {
                (ActionCategory.MagicFinish, 144, 3032, true), (ActionCategory.AbilityFinish, 0, 7001, true), (ActionCategory.MagicFinish, 1, 3037, false)
            })
            {
                var asset = library.Resolve(category, animation, CharacterRace.HumeMale)!;
                var all = asset.GetSoundsOnModel(model);
                _output.WriteLine($"{asset}: generators [{string.Join(", ", asset.GeneratorSounds.Select(c => $"{c.Tick}:{c.Choices[0]}"))}], " +
                    $"all [{string.Join(", ", all.Where(c => !c.IsTargetLink).Select(c => $"{c.Tick}:{string.Join("/", c.Choices)}"))}]");
                Assert.Equal(generator, asset.GeneratorSounds.Any(c => c.Choices.Contains(sound)));
                // Cure's 0x53 and 0x0B on the same pointer at the same tick both play, as in retail (#875); the others once.
                Assert.Equal(generator ? 1 : 2, all.Count(c => c.Choices.Contains(sound)));
                Assert.Equal(all.OrderBy(c => c.Tick).Select(c => c.Tick), all.Select(c => c.Tick));
            }
        }


        /// <summary>
        /// #875 / #876 (retail data): Fire IV's sound generator <c>gs00</c> rides its target (attach type 2), so its 3035 plays
        /// there, as in retail; Yonin's first tone (<c>2018</c>, 42018) rides the user and is killed two ticks after it starts.
        /// </summary>
        [Fact]
        public void Retail_FireIvSoundRidesTheTarget_YoninsFirstToneIsKilled()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var fire = library.Resolve(ActionCategory.MagicFinish, 147, CharacterRace.HumeMale)!.GetSoundsOnModel(model);
            Assert.Contains(fire, c => c.Choices.Contains(3035) && c.AtTarget);
            Assert.DoesNotContain(fire, c => c.Choices.Contains(3035) && !c.AtTarget);
            var yonin = library.Resolve(ActionCategory.AbilityFinish, 218, CharacterRace.HumeMale)!.GetSoundsOnModel(model);
            var tone = Assert.Single(yonin, c => c.Choices.Contains(42018));
            Assert.False(tone.AtTarget);
            Assert.Contains(yonin, c => c.IsKill && c.Generator == tone.Generator && c.Tick == tone.Tick + 2 && c.FadeTicks == 160);
            Assert.Equal(160, tone.FadeTicks);
        }

        /// <summary>
        /// #876 (retail data): the kills of the #876 survey carry the killed generator's life, over which retail's sound dies
        /// away: Sudden Lunge's second and third tones (<c>2157</c> / <c>2139</c>, life 20), Magic Hammer's <c>3074</c> (10), Dread
        /// Spikes' <c>se47</c> (20).
        /// </summary>
        [Theory]
        [InlineData(840, "2157", 20)] // Sudden Lunge, file 3640
        [InlineData(764, "3074", 10)] // Magic Hammer, file 3564
        [InlineData(484, "se47", 20)] // Dread Spikes, file 3284
        public void Retail_KilledSpellSounds_CarryTheGeneratorsLife(int animation, string generator, int life)
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var sounds = library.Resolve(ActionCategory.MagicFinish, animation, CharacterRace.HumeMale)!.GetSoundsOnModel(model);
            Assert.Contains(sounds, c => c.IsKill && c.Generator == generator && c.FadeTicks == life);
        }

        private static ResourceManager? Retail()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm;
        }

        private static EntityModel? HumeMale(ResourceManager rm)
        {
            var saved = EntityModelLoader.EnableSpeculativeMotionPacks;
            try
            {
                EntityModelLoader.EnableSpeculativeMotionPacks = true;
                return EntityModelLoader.AssembleCharacter(CharacterRace.HumeMale, 0, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId);
            }
            finally
            {
                EntityModelLoader.EnableSpeculativeMotionPacks = saved;
            }
        }

        /// <summary>
        /// Fast Blade on Hume male (ROM/76/30, waist from ROM/76/124): <c>main</c> plays the body DAT's <c>b00?</c> then
        /// <c>b02?</c> (parts 0-2 joined, every joint of the 94-joint skeleton keyed) and shows the hit at tick 80.
        /// </summary>
        [Fact]
        public void Retail_FastBlade_PlaysItsOwnClipsOnHumeMale()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var asset = library.Resolve(ActionCategory.SkillFinish, 1, CharacterRace.HumeMale);
            Assert.NotNull(asset);
            Assert.Equal(33228, asset!.FileId);
            var routine = asset.Motion!.BuildOnModel(model, ActionAsset.MainRoutine)!;
            Assert.Equal(new[] { "b00", "b02" }, routine.Segments.Select(s => s.ClipName).ToArray());
            Assert.Equal(new[] { 80 }, routine.HitTicks);
            Assert.Equal(model.Skeleton!.Joints.Count, asset.Motion.Clips["b00"].Tracks.Count);
            Assert.Equal(105f, EntityAnimationState.BodyEndTick(routine));
            Assert.True(asset.Effects!.Routines.ContainsKey("main"));
            // Its sound commands (0x0A on 8050 at the hit) play on the routine clock.
            Assert.Contains(asset.Motion.GetSoundsOnModel(model, ActionAsset.MainRoutine), c => !c.IsTargetLink && c.Choices.Any(id => id > 0));
        }

        /// <summary>
        /// Berserk (job ability animation 0, ROM/15/89) plays Hume male's own <c>cm0</c> / <c>cm1</c>; Cure (spell 1,
        /// ROM/10/9) links the caster's release <c>shwh</c> (<c>mw1?</c>, <c>mw2?</c>) and shows its result at tick 265,
        /// after the body is free (121): its <c>tgt0</c> starts 4 ticks after the release's 61 (#772) and lands 200 later.
        /// </summary>
        [Fact]
        public void Retail_AbilityAndSpell_UseTheActorsOwnMotions()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);

            var berserk = library.Resolve(ActionCategory.AbilityFinish, 0, CharacterRace.HumeMale)!.Motion!.BuildOnModel(model, ActionAsset.MainRoutine)!;
            Assert.Equal(new[] { "cm0", "cm1" }, berserk.Segments.Select(s => s.ClipName).ToArray());

            var cure = library.Resolve(ActionCategory.MagicFinish, 1, CharacterRace.HumeMale)!.Motion!.BuildOnModel(model, ActionAsset.MainRoutine)!;
            Assert.Equal(new[] { "mw1", "mw2" }, cure.Segments.Select(s => s.ClipName).ToArray());
            Assert.Equal(new[] { 265 }, cure.HitTicks);
            Assert.True(EntityAnimationState.BodyEndTick(cure) < 265);
        }

        /// <summary>
        /// #772: a spell's <c>main</c> waits (0x3C) on Hume male's release, 1 tick and then the shared <c>wash</c> / <c>waso</c>
        /// (60), before what follows. Retail plays those stages about a second after the release's ring (LSB, West
        /// Sarutabaruta, 2026-12-02).
        /// </summary>
        [Fact]
        public void Retail_EveryPcReleaseLasts61Ticks()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var cure = new ActionMotionLibrary(rm.LoadDatBytesByFileId).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.HumeMale)!;
            foreach (var release in new[] { "shwh", "shbk", "shbl", "shso", "shnj", "shge", "shsm", "shfa", "shit" })
            {
                Assert.Equal(61, cure.Motion!.GetWaitTicksOnModel(model, release));
            }
        }

        private static readonly ZoneParticleFrame EffectFrame = new(new Vector3(0, -2, -5), 0.5f, Vector3.One, Vector3.UnitZ, 0, 0);

        private static bool Emits(ActionEffectPlayer player, string generator, int frames)
        {
            for (int i = 0; i < frames; i++) player.Update(1f, EffectFrame, EffectFrame, EffectFrame);
            return player.Player.Instance.Emitters.Any(e => e.Layer.Name == generator && e.Emitter.Particles.Count > 0);
        }

        /// <summary>
        /// #772: Cure (spell 1) starts <c>tgt0</c>, and its first generator <c>kr11</c>, at tick 65 on one target; on several the
        /// routine clock runs faster (#773), so tick 65 comes after 47 frames.
        /// </summary>
        [Fact]
        public void Retail_CuresTargetStage_WaitsOnTheRelease_FasterForSeveralTargets()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var cure = new ActionMotionLibrary(rm.LoadDatBytesByFileId).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.HumeMale)!;
            var effects = rm.GetSceneEffects(cure.FileId)!;

            var one = new ActionEffectPlayer(cure, effects, 1, 2, actor: model);
            Assert.True(one.Start());
            Assert.False(Emits(one, "kr11", 60));
            Assert.True(Emits(one, "kr11", 10));

            var several = new ActionEffectPlayer(cure, effects, 1, 2, actor: model, severalTargets: true);
            Assert.True(several.Start());
            Assert.False(Emits(several, "kr11", 40));
            Assert.True(Emits(several, "kr11", 10));
        }

        /// <summary>#772: Fire (spell 144) sounds its audio generator <c>gs00</c> (3032) at 62 on one target, at 45 (62 x 0.72, #773) on several.</summary>
        [Fact]
        public void Retail_FiresGeneratorSound_WaitsOnTheRelease_FasterForSeveralTargets()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var fire = new ActionMotionLibrary(rm.LoadDatBytesByFileId).Resolve(ActionCategory.MagicFinish, 144, CharacterRace.HumeMale)!;
            Assert.Equal(1, Assert.Single(fire.GeneratorSounds, c => c.Choices.Contains(3032)).Tick);
            Assert.Equal(62, Assert.Single(fire.GetSoundsOnModel(model), c => c.Choices.Contains(3032)).Tick);
            Assert.Equal(45, Assert.Single(fire.GetSoundsOnModel(model, targets: 2), c => c.Choices.Contains(3032)).Tick);
        }

        /// <summary>#772: Fire lands at 111 (50 + 61); Curaga III (spell 9) at 79 + 61 + 131 on one target, 195 on several (x 0.72, #773).</summary>
        [Fact]
        public void Retail_SpellResults_WaitOnTheRelease_FasterForSeveralTargets()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var fire = library.Resolve(ActionCategory.MagicFinish, 144, CharacterRace.HumeMale)!.Motion!;
            var curaga = library.Resolve(ActionCategory.MagicFinish, 9, CharacterRace.HumeMale)!.Motion!;
            Assert.Equal(new[] { 111 }, fire.BuildOnModel(model, ActionAsset.MainRoutine)!.HitTicks);
            Assert.Equal(new[] { 79 + 61 + 131 }, curaga.BuildOnModel(model, ActionAsset.MainRoutine)!.HitTicks);
            Assert.Equal(new[] { 195 }, curaga.BuildOnModel(model, ActionAsset.MainRoutine, severalTargets: true)!.HitTicks);
        }

        /// <summary>
        /// #772, synthetic: the effect player waits on the actor's release when it is given the actor
        /// (<see cref="PresentationDatBuilder.SpellMain"/>, 61 ticks), on the faster clock for several targets (#773).
        /// </summary>
        [Fact]
        public void EffectPlayer_WaitsOnTheActorsRelease_WithTheActor()
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain());
            var spell = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var none = new ActorEffectSet(Array.Empty<WeatherSkyLayer>(), Array.Empty<WeatherRoutineVariant>(), new Dictionary<string, DecodedTexture>());

            Assert.Equal(61, new ActionEffectPlayer(spell, none, 1, 2, actor: caster).Player.ActorRoutineFrames!("shwh"));
            var several = new ActionEffectPlayer(spell, none, 1, 2, actor: caster, severalTargets: true);
            Assert.Equal(61, several.Player.ActorRoutineFrames!("shwh"));
            Assert.Equal(1f / TargetPasses.SeveralTargetsTimeScale, several.ClockSpeed);
            Assert.Equal(1f, new ActionEffectPlayer(spell, none, 1, 2, actor: caster).ClockSpeed);
            Assert.Null(new ActionEffectPlayer(spell, none, 1, 2).Player.ActorRoutineFrames);
        }

        /// <summary>
        /// #772, synthetic: the player for an action's effect finds the actor's model and waits on its release, for two targets
        /// on the faster clock (#773), and not when the actor is not found.
        /// </summary>
        [Fact]
        public void EffectPlayerForAction_WaitsWithTheActorsModel()
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain());
            var spell = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.Unknown)!;
            var none = new ActorEffectSet(Array.Empty<WeatherSkyLayer>(), Array.Empty<WeatherRoutineVariant>(), new Dictionary<string, DecodedTexture>());
            var caster = new WorldEntity(1, 1, EntityType.Player);
            caster.Animation.Advance(0f, AnimationCategory.Idle, 0, PresentationDatBuilder.Caster());
            Func<uint, WorldEntity?> find = id => id == 1 ? caster : null;
            var hit = new ActionHit(2, default);
            ActionEffectEvent Effect(uint actor, int targets) => new(ActionEffectEventKind.Presentation, actor, 2,
                Request: new ActionRequest { Asset = spell, Hits = Enumerable.Range(2, targets).Select(id => new ActionHit((uint)id, default)).ToArray() });

            Assert.Equal(61, ActionEffectPlayer.ForAction(spell, none, Effect(1, 1), find).Player.ActorRoutineFrames!("shwh"));
            var two = ActionEffectPlayer.ForAction(spell, none, Effect(1, 2), find);
            Assert.Equal(61, two.Player.ActorRoutineFrames!("shwh"));
            Assert.True(two.ClockSpeed > 1f);
            Assert.Null(ActionEffectPlayer.ForAction(spell, none, Effect(9, 1), find).Player.ActorRoutineFrames);
        }

        /// <summary>
        /// #772, synthetic: the tracker takes a presentation's cues from the view its request plays, so a request on two targets
        /// gets the release's <c>stwh</c> at once and the spell's <c>eis9</c> at 47 (#773: 65 x 0.72), and one on one target
        /// <c>eis9</c> at 65.
        /// </summary>
        [Fact]
        public void TrackerCues_FollowTheRequestsTargetCount()
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain());
            var spell = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var hit = new ActionHit(2, default);
            var several = new ActionRequest { Asset = spell, Hits = [hit, hit with { TargetId = 3 }] };
            var one = new ActionRequest { Asset = spell, Hits = [hit] };

            var severalCues = ActionEffectTracker.CuesOf(caster, spell.Motion!.BuildOnModel(caster, ActionAsset.MainRoutine, severalTargets: true)!, several);
            var oneCues = ActionEffectTracker.CuesOf(caster, spell.Motion!.BuildOnModel(caster, ActionAsset.MainRoutine)!, one);

            Assert.Contains(new RoutineEffectCue(47, "eis9"), severalCues);
            Assert.Contains(new RoutineEffectCue(65, "eis9"), oneCues);
            Assert.Contains(new RoutineEffectCue(0, "stwh"), severalCues);
            Assert.Empty(ActionEffectTracker.CuesOf(caster, spell.Motion!.BuildOnModel(caster, ActionAsset.MainRoutine)!, several));
        }

        /// <summary>
        /// #804: a song's release (Valor Minuet, spell animation 393) links the caster's <c>shso</c>, whose 0x77 kind 1 plays
        /// the singing <c>ls00</c> (<c>sk2?</c>) and whose flash is <c>eis6</c>.
        /// </summary>
        [Fact]
        public void Retail_SongRelease_PlaysTheSingingReleaseAndItsFlash()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);

            var song = library.Resolve(ActionCategory.MagicFinish, 393, CharacterRace.HumeMale)!;
            var release = song.Motion!.BuildOnModel(model, ActionAsset.MainRoutine)!;
            Assert.Equal(new[] { "sk2" }, release.Segments.Select(s => s.ClipName).ToArray());
            Assert.Contains(song.Motion.GetEffectsOnModel(model, ActionAsset.MainRoutine), c => c.Routine == "eis6");
        }

        /// <summary>
        /// #793: a model routine's sounds include those of the spell effects it plays (op 0x19): a Trust's departure
        /// <c>sdep</c> plays spell effect 922, whose file's <c>main</c> sounds its jingle.
        /// </summary>
        [Fact]
        public void EffectRoutineSounds_IncludeTheSpellEffectsSounds()
        {
            byte[] jingle = PresentationDatBuilder.Dat(
                PresentationDatBuilder.Routine("main", 80, MotionRoutineBuilder.Command(0x0A, 8, 0, 0, "jngl")),
                PresentationDatBuilder.SoundPointer("jngl", 16163));
            var library = new ActionMotionLibrary(id => id == 2800 + 922 ? jingle : null);
            var trust = Caster();
            trust.RawMotionRoutines["sdep"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(0, SpellEffectCommand(922)), "sdep")!;
            trust.RebuildMotionRoutines();

            var cue = Assert.Single(library.GetEffectRoutineSounds(trust, ActionEffectTracker.DepartedRoutine));

            Assert.Equal((0, 16163), (cue.Tick, cue.Choices[0]));
            Assert.Empty(library.GetEffectRoutineSounds(trust, ActionEffectTracker.SummonedRoutine)); // 921 has no file here
        }

        /// <summary>
        /// #793: a Trust's appearance <c>spop</c> plays spell effect 921, whose file sounds 16164, and its departure <c>sdep</c>
        /// spell effect 922, 16163 (Trust model 3000).
        /// </summary>
        [Fact]
        public void Retail_TrustAppearanceAndDeparture_PlayTheirSpellEffectsSounds()
        {
            if (Retail() is not { } rm) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var trust = EntityModelLoader.LoadMonsterModel(3000, rm.LoadDatBytesByFileId)!;
            Assert.Contains(library.GetEffectRoutineSounds(trust, ActionEffectTracker.SummonedRoutine), c => c.Choices.Contains(16164));
            Assert.Contains(library.GetEffectRoutineSounds(trust, ActionEffectTracker.DepartedRoutine), c => c.Choices.Contains(16163));
        }

        /// <summary>
        /// Hume male's chant <c>cawh</c> links the shared circle <c>ner2</c>, its release <c>shwh</c> the stop <c>stwh</c> and
        /// flash <c>eis4</c>; Fast Blade's <c>main</c> links <c>eis1</c>; Trust model 3000's <c>spop</c> plays spell effect 921;
        /// <c>ROM/0/0</c> holds those routines and their generators.
        /// </summary>
        [Fact]
        public void Retail_SharedEffects_AreLinkedFromTheActorsRoutines()
        {
            if (Retail() is not { } rm || HumeMale(rm) is not { } model) return;
            Assert.Contains(new RoutineEffectCue(0, "ner2"), model.GetRoutineEffects("cawh"));
            var release = model.GetRoutineEffects("shwh").Select(c => c.Routine).ToArray();
            Assert.Contains("stwh", release);
            Assert.Contains("eis4", release);

            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var fastBlade = library.Resolve(ActionCategory.SkillFinish, 1, CharacterRace.HumeMale)!;
            Assert.Contains(fastBlade.Motion!.GetEffectsOnModel(model, ActionAsset.MainRoutine), c => c.Routine == "eis1");

            var trust = EntityModelLoader.LoadMonsterModel(3000, rm.LoadDatBytesByFileId)!;
            Assert.Contains(new RoutineEffectCue(0, string.Empty, 921), trust.GetRoutineEffects(ActionEffectTracker.SummonedRoutine));
            Assert.NotNull(library.ResolveSpellEffect(921)?.Effects);

            var shared = rm.GetSharedRoutineEffects();
            Assert.NotNull(shared);
            foreach (var name in new[] { "ner1", "ner2", "nefa", "stwh", "eis1", "eis4" }) Assert.True(shared!.Value.Routines.TryGetRoutine(name, out _), name);
            var player = new ActionEffectPlayer(shared!.Value.Routines, shared.Value.Effects, 1, 1);
            Assert.True(player.Start("ner2"));
            var frame = new ZoneParticleFrame(new Vector3(0, -2, -5), 0.5f, Vector3.One, Vector3.UnitZ, 0, 0);
            for (int i = 0; i < 30; i++) player.Update(1f, frame, frame, frame);
            Assert.Contains(player.Player.Instance.Emitters, e => e.Emitter.Particles.Count > 0);
            Assert.True(player.StopIfSustained("ner2"));
            Assert.False(player.StopIfSustained("eis4"));
        }

        /// <summary>
        /// The bee (model 272, <c>ROM/172/70</c>) idles with <c>idl0</c> (80 frames, the body) and <c>idl1</c> (4 frames, the
        /// wings): joined into <c>idl</c>, the wing tracks keep their own length and flap through a whole cycle in 4 frames
        /// instead of being stretched over the body's 80 (round 1: "bees' wings aren't animating").
        /// </summary>
        [Fact]
        public void Retail_BeeWings_LoopAtTheirOwnLength()
        {
            if (Retail() is not { } rm) return;
            var bee = EntityModelLoader.LoadMonsterModel(272, rm.LoadDatBytesByFileId);
            Assert.NotNull(bee);
            var idle = bee!.Animations["idl"];
            var wing = bee.Animations["idl1"];
            Assert.True(wing.DurationSeconds < idle.DurationSeconds / 4);
            var joint = wing.Tracks.Keys.First(j => idle.Tracks[j].PartDurationSeconds > 0f);
            Assert.Equal(wing.DurationSeconds, idle.Tracks[joint].PartDurationSeconds, 3);
            // Sampled at the wing part's own times, the joined clip matches the part.
            float t = wing.DurationSeconds * 0.5f;
            Assert.True(idle.TrySample(joint, t, true, out var joined, out _));
            Assert.True(wing.TrySample(joint, t, true, out var own, out _));
            Assert.True(MathF.Abs(System.Numerics.Quaternion.Dot(joined, own)) > 0.9999f);
        }

        private static int LiveParticles(ActionEffectPlayer player)
        {
            int count = 0;
            foreach (var (_, emitter) in player.Player.Instance.Emitters) count += emitter.Particles.Count;
            return count;
        }

        /// <summary>
        /// The release's <c>stwh</c> stops the white-magic circle: its op 0x2D (StopGenerator) names <c>gn21</c> and
        /// <c>gn20</c>, which <c>ner2</c> started for 1800 frames; without it the circle went on for 30 s after the cast
        /// (round 2, D6). The circle's particles then die out.
        /// </summary>
        [Fact]
        public void Retail_ReleaseStop_EndsTheChantCircle()
        {
            if (Retail() is not { } rm || rm.GetSharedRoutineEffects() is not { } shared) return;
            Assert.True(shared.Routines.TryGetRoutine("stwh", out var stop));
            Assert.Contains(stop.Commands, c => c.Kind == Gordian.Core.Resources.Events.SceneCommandKind.StopGenerator && c.Reference == "gn20");

            var frame = new ZoneParticleFrame(new Vector3(0, -2, -5), 0.5f, Vector3.One, Vector3.UnitZ, 0, 0);
            var released = new ActionEffectPlayer(shared.Routines, shared.Effects, 1, 1);
            released.Start("ner2");
            for (int i = 0; i < 60; i++) released.Update(1f, frame, frame, frame);
            Assert.True(LiveParticles(released) > 0);
            released.Start("stwh");
            for (int i = 0; i < 600; i++) released.Update(1f, frame, frame, frame);
            Assert.Equal(0, LiveParticles(released));

            // A chant that ends without its release (interrupted, replaced, or the release skipped) is stopped the same way.
            var ended = new ActionEffectPlayer(shared.Routines, shared.Effects, 1, 1);
            ended.Start("ner2");
            for (int i = 0; i < 60; i++) ended.Update(1f, frame, frame, frame);
            Assert.True(ended.StopIfSustained("ner2"));
            for (int i = 0; i < 600; i++) ended.Update(1f, frame, frame, frame);
            Assert.Equal(0, LiveParticles(ended));

            // Left alone, the circle still runs.
            var alone = new ActionEffectPlayer(shared.Routines, shared.Effects, 1, 1);
            alone.Start("ner2");
            for (int i = 0; i < 660; i++) alone.Update(1f, frame, frame, frame);
            Assert.True(LiveParticles(alone) > 0);
        }

        /// <summary>
        /// The bee's wing beat (<c>idl1</c>) is laid over its single-part motions too: the walk, run and swings beat their
        /// wings at the idle's 4 frames (round 2, D10: they stopped while moving); the death and corpse clips do not.
        /// </summary>
        [Fact]
        public void Retail_BeeWings_BeatWhileMoving()
        {
            if (Retail() is not { } rm) return;
            var bee = EntityModelLoader.LoadMonsterModel(272, rm.LoadDatBytesByFileId)!;
            float wing = bee.Animations["idl1"].DurationSeconds;
            foreach (var name in new[] { "wlk", "run", "at0" })
            {
                Assert.True(bee.Animations.TryGetValue(name, out var clip), name);
                Assert.Contains(clip!.Tracks.Values, t => MathF.Abs(t.PartDurationSeconds - wing) < 0.001f);
            }
            Assert.DoesNotContain(bee.Animations["ded"].Tracks.Values, t => t.PartDurationSeconds > 0f);

            // A swing plays once (not looped), but its wing channel keeps beating (round 3, D12): sampled one-shot past the
            // wing loop's length, the swing's wing joint follows the looped wing part, not its held last key.
            var swing = bee.Animations["at0"];
            var wingPart = bee.Animations["idl1"];
            int joint = swing.Tracks.First(t => t.Value.LoopsAlways).Key;
            float t = wing * 2.5f;
            Assert.True(swing.TrySample(joint, t, false, out var swung, out _));
            Assert.True(wingPart.TrySample(joint, t, true, out var beat, out _));
            Assert.True(MathF.Abs(System.Numerics.Quaternion.Dot(swung, beat)) > 0.9999f);
        }

        /// <summary>
        /// The crab (model 356, ROM/5/27): Bubble Shower (186, ROM/14/50) carries its own 48-joint clips <c>wz10</c>-<c>wz30</c>;
        /// Big Scissors (188, ROM/14/52) plays the crab's <c>ma0</c>, <c>ma2</c>, <c>at2</c> and lands at tick 154.
        /// </summary>
        [Fact]
        public void Retail_CrabMoves_PlayOnTheCrab()
        {
            if (Retail() is not { } rm) return;
            var crab = EntityModelLoader.LoadMonsterModel(356, rm.LoadDatBytesByFileId);
            Assert.NotNull(crab);
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);

            var shower = library.Resolve(ActionCategory.MobSkillFinish, 186, CharacterRace.Unknown)!.Motion!.BuildOnModel(crab!, ActionAsset.MainRoutine)!;
            Assert.Equal(new[] { "wz10", "wz20", "wz30" }, shower.Segments.Select(s => s.ClipName).ToArray());

            var scissors = library.Resolve(ActionCategory.MobSkillFinish, 188, CharacterRace.Unknown)!.Motion!.BuildOnModel(crab!, ActionAsset.MainRoutine)!;
            Assert.Equal(new[] { "ma0", "ma2", "at2" }, scissors.Segments.Select(s => s.ClipName).ToArray());
            Assert.Equal(new[] { 154 }, scissors.HitTicks);

        }
    }
}

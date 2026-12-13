// tests/Gordian.App.Tests/Audio/ActionSoundTrackerTests.cs
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.App.Audio;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Xunit;

namespace Gordian.App.Tests.Audio
{
    /// <summary>Combat and action sounds on the routine clock (#41).</summary>
    public class ActionSoundTrackerTests
    {
        private static readonly EntityModel Monster = new() { Name = "monster" };
        private static readonly EntityModel Fighter = new() { Name = "fighter" };

        private static readonly Dictionary<(EntityModel, string, bool), RoutineSoundCue[]> Sounds = new()
        {
            [(Monster, "ati0", false)] = new[] { new RoutineSoundCue(0, new[] { 6062 }, 0x0A), new RoutineSoundCue(20, new[] { 6064 }, 0x0A) },
            [(Monster, "atk0", false)] = new[] { new RoutineSoundCue(1, new[] { 0, 0, 0, 220003, 220004, 220005, 220006 }, 0x0A) },
            [(Monster, "damg", false)] = new[] { new RoutineSoundCue(0, System.Array.Empty<int>(), 0x09, "chit"), new RoutineSoundCue(2, new[] { 0, 0, 7001 }, 0x0A) },
            [(Monster, "ldam", false)] = new[] { new RoutineSoundCue(0, System.Array.Empty<int>(), 0x09, "lhit"), new RoutineSoundCue(2, new[] { 7002 }, 0x0A) },
            [(Monster, "dead", false)] = new[] { new RoutineSoundCue(0, new[] { 7100 }, 0x0A) },
            [(Fighter, "chit", false)] = new[] { new RoutineSoundCue(0, new[] { 6031 }, 0x0A) },
            [(Fighter, "chit", true)] = new[] { new RoutineSoundCue(0, new[] { 6033 }, 0x0A) },
            [(Fighter, "lhit", false)] = new[] { new RoutineSoundCue(0, new[] { 6098 }, 0x0A) },
            [(Fighter, "ati0", false)] = new[] { new RoutineSoundCue(34, new[] { 6030 }, 0x0A) },
            [(Fighter, "ati0", true)] = new[] { new RoutineSoundCue(34, new[] { 6032 }, 0x0A) },
        };

        private static ActionSoundTracker NewTracker(int pick = 0) =>
            new(_ => pick, (model, name, offHand) => Sounds.TryGetValue((model, name, offHand), out var cues) ? cues : System.Array.Empty<RoutineSoundCue>());

        private static ActorSoundState Actor(uint id, EntityModel model, string? routine = null, int serial = 0, float ticks = 0,
            int reactions = 0, HitReaction reaction = default, bool dead = false, bool attack = false, bool offHand = false) =>
            new(id, new Vector3(id, 0, 0), model, routine, serial, ticks, reactions, reaction, dead, attack, offHand);

        private static List<int> Step(ActionSoundTracker tracker, ActorSoundState actor, params ActorSoundState[] others)
        {
            var into = new List<ActionSoundEvent>();
            tracker.Step(actor, id => others.Where(o => o.Id == id).Select(o => (ActorSoundState?)o).FirstOrDefault(), into);
            tracker.Forget(into);
            return into.Select(e => e.SoundId).ToList();
        }

        private static HitReaction HitFrom(uint attacker) => new(ActionResolution.Hit, 0.5f, 0, true, default, attacker, 0, 0, 0);

        [Fact]
        public void Swing_PlaysItsCuesAsTheRoutineClockPassesThem()
        {
            var tracker = NewTracker();
            Assert.Empty(Step(tracker, Actor(1, Monster)));                                  // first seen
            Assert.Equal(new[] { 6062 }, Step(tracker, Actor(1, Monster, "ati0", 1, 2)));    // started: tick 0
            Assert.Empty(Step(tracker, Actor(1, Monster, "ati0", 1, 10)));
            Assert.Equal(new[] { 6064 }, Step(tracker, Actor(1, Monster, "ati0", 1, 25)));
            Assert.Equal(new[] { 6062 }, Step(tracker, Actor(1, Monster, "ati0", 2, 1)));    // the same routine again
        }

        /// <summary>
        /// #377: after a character switch the same server id is another world's actor with other serials. Without the clear
        /// its last action read as a new one and replayed; cleared, it is first seen and stays quiet until its next action.
        /// </summary>
        [Fact]
        public void Clear_AfterASwitch_DoesNotReplayTheOtherWorldsLastAction()
        {
            var tracker = NewTracker();
            Step(tracker, Actor(1, Monster));
            Step(tracker, Actor(1, Monster, "ati0", 1, 30));
            Assert.Equal(new[] { 6062, 6064 }, Step(NewTrackerSeeing(Actor(1, Monster, "ati0", 1, 30)), Actor(1, Monster, "ati0", 7, 25))); // the replay

            tracker.Clear();
            Assert.Empty(Step(tracker, Actor(1, Monster, "ati0", 7, 25)));                   // other world: first seen
            Assert.Equal(new[] { 6062 }, Step(tracker, Actor(1, Monster, "ati0", 8, 1)));    // its next action plays
        }

        private static ActionSoundTracker NewTrackerSeeing(ActorSoundState actor)
        {
            var tracker = NewTracker();
            Step(tracker, actor);
            return tracker;
        }

        /// <summary>A presentation's own sounds (#132: a weapon skill's main) play on its clock instead of a model routine's.</summary>
        [Fact]
        public void Presentation_PlaysItsOwnCues()
        {
            var tracker = NewTracker();
            var cues = new[] { new RoutineSoundCue(0, new[] { 18050 }, 0x0A), new RoutineSoundCue(60, new[] { 18051 }, 0x0A) };
            Step(tracker, Actor(1, Fighter));
            Assert.Equal(new[] { 18050 }, Step(tracker, Actor(1, Fighter, serial: 1, ticks: 2) with { Cues = cues }));
            Assert.Empty(Step(tracker, Actor(1, Fighter, serial: 1, ticks: 30) with { Cues = cues }));
            Assert.Equal(new[] { 18051 }, Step(tracker, Actor(1, Fighter, serial: 1, ticks: 61) with { Cues = cues }));
        }

        /// <summary>
        /// #328: a presentation whose body ends before its routine (a spell's release ends long before its heal sound)
        /// keeps its clock on wall time, so the late cue still plays, once.
        /// </summary>
        [Fact]
        public void Presentation_LateCuesPlayAfterTheBodyEnds()
        {
            double now = 0;
            var tracker = new ActionSoundTracker(_ => 0, (_, _, _) => System.Array.Empty<RoutineSoundCue>(), clock: () => now);
            var cues = new[] { new RoutineSoundCue(0, new[] { 18050 }, 0x02), new RoutineSoundCue(200, new[] { 18052 }, 0x02) };
            Step(tracker, Actor(1, Fighter));
            Assert.Equal(new[] { 18050 }, Step(tracker, Actor(1, Fighter, serial: 1, ticks: 100) with { Cues = cues }));
            now = 1.0; // 60 ticks later, the body has ended
            Assert.Empty(Step(tracker, Actor(1, Fighter, serial: 1)));
            now = 1.8; // tick 208
            Assert.Equal(new[] { 18052 }, Step(tracker, Actor(1, Fighter, serial: 1)));
            now = 3.0;
            Assert.Empty(Step(tracker, Actor(1, Fighter, serial: 1)));
        }

        /// <summary>
        /// #581 round 2: the level up effect's sounds play from its start on wall time, apart from the body (whose queue
        /// holds the killing blow's finish), each once, where the actor is; an actor gone drops the rest.
        /// </summary>
        [Fact]
        public void Detached_PlaysEachCueOnce_OnWallTime()
        {
            double now = 10;
            var tracker = new ActionSoundTracker(_ => 0, (_, _, _) => System.Array.Empty<RoutineSoundCue>(), clock: () => now);
            var cues = new[] { new RoutineSoundCue(0, new[] { 7 }, 0x4A), new RoutineSoundCue(0, new[] { 12094 }, 0x02), new RoutineSoundCue(90, new[] { 500 }, 0x02) };
            ActorSoundState? me = Actor(1, Fighter) with { Position = new Vector3(3, 0, 4) };
            tracker.StartDetached(1, cues, 10);

            var into = new List<ActionSoundEvent>();
            tracker.PlayDetached(_ => me, into);
            Assert.Equal(new[] { 7, 12094 }, into.Select(e => e.SoundId));
            Assert.All(into, e => Assert.Equal(new Vector3(3, 0, 4), e.Position));

            into.Clear();
            now = 11; // tick 60
            tracker.PlayDetached(_ => me, into);
            Assert.Empty(into);
            now = 11.6; // tick 96
            tracker.PlayDetached(_ => me, into);
            Assert.Equal(new[] { 500 }, into.Select(e => e.SoundId));
            into.Clear();
            now = 20;
            tracker.PlayDetached(_ => me, into);
            Assert.Empty(into);

            tracker.StartDetached(1, cues, 20);
            tracker.PlayDetached(_ => null, into);
            Assert.Empty(into);
        }

        [Fact]
        public void AttackRound_AddsTheAttackCry()
        {
            var tracker = NewTracker(pick: 4);
            Step(tracker, Actor(1, Monster));
            Assert.Equal(new[] { 6062, 220004 }, Step(tracker, Actor(1, Monster, "ati0", 1, 2, attack: true)));
            Assert.Empty(Step(tracker, Actor(1, Monster, "ati0", 1, 10, attack: true)));      // once per swing
            Assert.Equal(new[] { 6062 }, Step(tracker, Actor(1, Monster, "ati0", 2, 2)));     // not a melee attack: no cry
        }

        [Fact]
        public void AttackCry_CanBeSilent()
        {
            var tracker = NewTracker(pick: 1);
            Step(tracker, Actor(1, Monster));
            Assert.Equal(new[] { 6062 }, Step(tracker, Actor(1, Monster, "ati0", 1, 2, attack: true)));
        }

        [Fact]
        public void FirstSighting_DoesNotReplayARoutineAlreadyPlaying()
        {
            var tracker = NewTracker();
            Assert.Empty(Step(tracker, Actor(1, Monster, "ati0", 5, 10)));
            Assert.Equal(new[] { 6064 }, Step(tracker, Actor(1, Monster, "ati0", 5, 30)));
        }

        [Fact]
        public void Hit_PlaysTheAttackersHitSoundAndTheTargetsCry()
        {
            var tracker = NewTracker(pick: 2);
            var attacker = Actor(7, Fighter);
            Step(tracker, Actor(1, Monster), attacker);
            Assert.Equal(new[] { 6031, 7001 }, Step(tracker, Actor(1, Monster, reactions: 1, reaction: HitFrom(7)), attacker));
            Assert.Empty(Step(tracker, Actor(1, Monster, reactions: 1, reaction: HitFrom(7)), attacker));
        }

        [Fact]
        public void DualWield_OffHandUsesTheSubWeapon()
        {
            var tracker = NewTracker(pick: 0);
            Step(tracker, Actor(7, Fighter));
            Assert.Equal(new[] { 6030 }, Step(tracker, Actor(7, Fighter, "ati0", 1, 40, attack: true)));
            Assert.Equal(new[] { 6032 }, Step(tracker, Actor(7, Fighter, "ati0", 2, 40, attack: true, offHand: true)));

            var target = NewTracker(pick: 0);
            Step(target, Actor(1, Monster));
            var offHandSwing = Actor(7, Fighter, "ati0", 2, 40, attack: true, offHand: true);
            Assert.Equal(new[] { 6033 }, Step(target, Actor(1, Monster, reactions: 1, reaction: HitFrom(7)), offHandSwing));
            var mainSwing = Actor(7, Fighter, "ati0", 3, 40, attack: true);
            Assert.Equal(new[] { 6031 }, Step(target, Actor(1, Monster, reactions: 2, reaction: HitFrom(7)), mainSwing));
        }

        [Fact]
        public void RandomChoice_CanBeSilent()
        {
            var tracker = NewTracker(pick: 0);
            Step(tracker, Actor(1, Monster));
            Assert.Empty(Step(tracker, Actor(1, Monster, reactions: 1, reaction: HitFrom(99)))); // attacker unknown, cry pick silent
        }

        /// <summary>
        /// #328: a melee hit also plays what the shared <c>ROM/0/0</c> hit routines pick for its result (here a critical
        /// hit), once per reaction and only for basic attacks.
        /// </summary>
        [Fact]
        public void MeleeHit_AddsTheSharedHitRoutineSounds()
        {
            var tracker = new ActionSoundTracker(_ => 2,
                (model, name, offHand) => Sounds.TryGetValue((model, name, offHand), out var cues) ? cues : System.Array.Empty<RoutineSoundCue>(),
                reaction => reaction.Result.IsCriticalInfo ? new[] { reaction.AttackerId < PartyMember.FirstNonPlayerId ? 5008 : 5031 } : System.Array.Empty<int>());
            var attacker = Actor(7, Fighter);
            var critical = HitFrom(7) with { Result = new CombatActionResult { Info = 2 }, Category = ActionCategory.BasicAttack };
            Step(tracker, Actor(1, Monster), attacker);
            Assert.Equal(new[] { 6031, 7001, 5008 }, Step(tracker, Actor(1, Monster, reactions: 1, reaction: critical), attacker)); // a player's crit: hi14
            Assert.Empty(Step(tracker, Actor(1, Monster, reactions: 1, reaction: critical), attacker));

            // A spell's result runs mdam, which plays no reaction (D8: Cure landing sounded like a hit).
            var spell = critical with { Category = ActionCategory.MagicFinish };
            Assert.Empty(Step(tracker, Actor(1, Monster, reactions: 2, reaction: spell), attacker));
        }

        /// <summary>
        /// #699: a ranged hit runs <c>ldad</c>, whose <c>daml</c> picks the target's <c>ldam</c>, which runs the attacker's
        /// <c>lhit</c> (its ranged weapon's hit sound), not the melee <c>damg</c> / <c>chit</c>; its shared sounds come too.
        /// </summary>
        [Fact]
        public void RangedHit_PlaysTheRangedReaction_AndTheSharedHitSounds()
        {
            var tracker = new ActionSoundTracker(_ => 2,
                (model, name, offHand) => Sounds.TryGetValue((model, name, offHand), out var cues) ? cues : System.Array.Empty<RoutineSoundCue>(),
                reaction => reaction.Result.IsCriticalInfo ? new[] { reaction.AttackerId < PartyMember.FirstNonPlayerId ? 5008 : 5031 } : System.Array.Empty<int>());
            var attacker = Actor(7, Fighter);
            var ranged = HitFrom(7) with { Result = new CombatActionResult { Info = 2 }, Category = ActionCategory.RangedFinish };
            Step(tracker, Actor(1, Monster), attacker);
            Assert.Equal(new[] { 6098, 7002, 5008 }, Step(tracker, Actor(1, Monster, reactions: 1, reaction: ranged), attacker));
        }

        [Fact]
        public void Miss_PlaysNoReaction()
        {
            var tracker = NewTracker();
            var attacker = Actor(7, Fighter);
            var miss = HitFrom(7) with { Resolution = ActionResolution.Miss, Category = ActionCategory.BasicAttack };
            Step(tracker, Actor(1, Monster), attacker);
            Assert.Empty(Step(tracker, Actor(1, Monster, reactions: 1, reaction: miss), attacker));
        }

        [Fact]
        public void Death_PlaysTheDeathRoutineOnce()
        {
            var tracker = NewTracker();
            Step(tracker, Actor(1, Monster));
            Assert.Equal(new[] { 7100 }, Step(tracker, Actor(1, Monster, dead: true)));
            Assert.Empty(Step(tracker, Actor(1, Monster, dead: true)));
        }

        /// <summary>
        /// #875: action sounds fade from the listener on (no full-volume zone) and are silent from 28.2 yalms, inside the
        /// tracker's hearing range; retail's per-ear level at 10 yalms, -7.0 dB, comes out within 0.3 dB.
        /// </summary>
        [Fact]
        public void Range_FadesFromTheListener_AndIsSilentPast28Yalms()
        {
            var (near, far) = GameAudioService.ActionSoundRange;
            Assert.Equal(30f, ActionSoundTracker.HearingRange);
            Assert.True(far <= ActionSoundTracker.HearingRange);
            Assert.Equal(0f, AudioMixer.Attenuation(28.2f, near, far));
            Assert.True(AudioMixer.Attenuation(1f, near, far) < 1f);
            float at10 = 20f * MathF.Log10(GameAudioService.ActionSoundGain * AudioMixer.Attenuation(10.19f, near, far));
            Assert.InRange(at10, -7.3f, -6.7f);
        }

        /// <summary>
        /// #772: an actor playing a spell on several targets is matched to that view of the presentation, so its sounds are
        /// found; the target sound after the release waits it out (65), on several targets on the faster clock (#773: 47).
        /// </summary>
        [Theory]
        [InlineData(1, 65)]
        [InlineData(2, 47)]
        public void Snapshot_FindsThePresentationsSounds_ForTheRequestsTargetCount(int targets, int tick)
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain(), PresentationDatBuilder.SoundPointer("0303", 3037));
            var spell = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, Gordian.Core.Resources.Tables.CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            entity.Animation.Advance(0f, AnimationCategory.Idle, 0, caster);
            entity.Animation.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = spell,
                Hits = Enumerable.Range(2, targets).Select(id => new ActionHit((uint)id, default)).ToArray(),
                ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            entity.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, caster);

            var cues = ActionSoundTracker.Snapshot(entity).Cues;

            Assert.NotNull(cues);
            Assert.Equal(tick, Assert.Single(cues!, c => c.Choices.Contains(3037)).Tick);
        }

        /// <summary>
        /// #889: a pet's presentation on its body brings no sounds of its own: its appearance or departure plays them (once,
        /// beside the body). The same presentation as an ordinary action does.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Snapshot_TakesNoSounds_FromAPetsPresentationOnItsBody(bool petPresentation)
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain(), PresentationDatBuilder.SoundPointer("0303", 3037));
            var spell = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, Gordian.Core.Resources.Tables.CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var entity = new WorldEntity(1, 1, EntityType.Pet);
            entity.Animation.Advance(0f, AnimationCategory.Idle, 0, caster);
            entity.Animation.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = spell,
                IsPetPresentation = petPresentation,
                ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            entity.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, caster);

            Assert.Equal(petPresentation, ActionSoundTracker.Snapshot(entity).Cues == null);
        }

        /// <summary>
        /// #773: an actor playing a presentation whose target sound sits in its per-target block (0x31 / 0x32, a 10-tick block
        /// after the release's wait) gets that sound once per target of its request, on the several-target clock.
        /// </summary>
        [Fact]
        public void Snapshot_PlaysTheBlocksSoundOncePerTarget()
        {
            byte[] dat = PresentationDatBuilder.Dat(
                PresentationDatBuilder.SpellMainWithTargetBlock(),
                PresentationDatBuilder.Routine("tgt0", 40, PresentationDatBuilder.TargetSound("0303", 0), MotionRoutineBuilder.Link(0x03, "mdam", 0)),
                PresentationDatBuilder.SoundPointer("0303", 3037));
            var spell = new ActionMotionLibrary(id => id == 2807 ? dat : null).Resolve(ActionCategory.MagicFinish, 7, Gordian.Core.Resources.Tables.CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            entity.Animation.Advance(0f, AnimationCategory.Idle, 0, caster);
            entity.Animation.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = spell,
                Hits = Enumerable.Range(2, 3).Select(id => new ActionHit((uint)id, default)).ToArray(),
                ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            entity.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, caster);

            var cues = ActionSoundTracker.Snapshot(entity).Cues;

            // tgt0 at 61 + 5 = 66 x 0.72 = 48, a 10-tick step x 0.72 = 7.
            Assert.Equal(new[] { 48, 55, 62 }, cues!.Where(c => c.Choices.Contains(3037)).Select(c => c.Tick));
        }

        /// <summary>
        /// #812: a KO'd character accepting a Raise plays the presentation on itself (its op 0x09 <c>stnd</c> on its own body),
        /// so its sound is found while the character still lies dead.
        /// </summary>
        [Fact]
        public void Snapshot_FindsTheRaisesSounds_OnTheDeadCharacter()
        {
            byte[] dat = PresentationDatBuilder.Dat(
                PresentationDatBuilder.Routine("main", 296,
                    MotionRoutineBuilder.Link(0x03, "none", 3), PresentationDatBuilder.TargetSound("0303", 26),
                    MotionRoutineBuilder.Link(0x09, "stnd", 214), MotionRoutineBuilder.Link(0x03, "mdam", 0)),
                PresentationDatBuilder.SoundPointer("0303", 3095));
            var raise = new ActionMotionLibrary(id => id == 3311 ? dat : null).Resolve(ActionCategory.MagicFinish, 511, Gordian.Core.Resources.Tables.CharacterRace.Unknown)!;
            var character = PresentationDatBuilder.Caster();
            character.Animations["std"] = new AnimationClip { Name = "std", KeyFrameDuration = 1f / 30f, NumFrames = 101 };
            character.RawMotionRoutines["stnd"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(200,
                MotionRoutineBuilder.PlayClip("std?", 0, 200, 0, 20, 1)), "stnd")!;
            character.RebuildMotionRoutines();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            entity.Animation.Advance(0f, AnimationCategory.Death, 0, character);
            entity.Animation.EnqueueAction(new ActionRequest
            {
                ActorId = 1,
                Motion = ActionMotion.Routine,
                Routine = "stnd",
                Category = ActionCategory.MagicFinish,
                Asset = raise,
                Hits = [new ActionHit(1, default)],
                IsRaiseAccept = true,
                ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            entity.Animation.Advance(1f / 60f, AnimationCategory.Death, 0, character);

            var cues = ActionSoundTracker.Snapshot(entity).Cues;

            Assert.NotNull(cues);
            Assert.Equal(3, Assert.Single(cues!, c => c.Choices.Contains(3095)).Tick);
        }

        /// <summary>#804: the shared ROM/0/0 routines a chant and a release link: the circle's held sound, the flash's.</summary>
        private static readonly Dictionary<string, RoutineSoundCue[]> SharedSounds = new()
        {
            ["ner2"] = new[] { new RoutineSoundCue(0, new[] { 5032 }, 0x02, Held: true, Generator: "gn2s") },
            ["stwh"] = new[] { new RoutineSoundCue(0, System.Array.Empty<int>(), 0x1E, Generator: "gn2s") },
            ["eis4"] = new[] { new RoutineSoundCue(0, new[] { 5017 }, 0x02) },
        };

        private static ActionSoundTracker NewCastTracker(System.Func<double>? clock = null) =>
            new(_ => 0, (_, _, _) => System.Array.Empty<RoutineSoundCue>(), clock: clock,
                sharedSounds: name => SharedSounds.TryGetValue(name, out var cues) ? cues : System.Array.Empty<RoutineSoundCue>());

        private static readonly RoutineEffectCue[] ChantEffects = { new(0, "ner2") };
        private static readonly RoutineEffectCue[] ReleaseEffects = { new(0, "stwh"), new(0, "eis4") };

        private static List<ActionSoundEvent> StepEvents(ActionSoundTracker tracker, ActorSoundState actor)
        {
            var into = new List<ActionSoundEvent>();
            tracker.Step(actor, _ => null, into);
            tracker.Forget(into);
            return into;
        }

        /// <summary>
        /// #804: the white-magic chant plays its circle's sound, held by the caster; the release stops it as it starts and
        /// plays its flash's, which is not held.
        /// </summary>
        [Fact]
        public void Chant_HoldsItsCircleSound_UntilTheReleaseStarts()
        {
            var tracker = NewCastTracker();
            StepEvents(tracker, Actor(1, Fighter));
            Assert.Equal(new[] { new ActionSoundEvent(5032, new Vector3(1, 0, 0), 1, Generator: "gn2s") },
                StepEvents(tracker, Actor(1, Fighter, "cawh", 1, 1) with { Effects = ChantEffects }));
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, "cawh", 1, 120) with { Effects = ChantEffects }));

            var release = Actor(1, Fighter, serial: 2, ticks: 1) with { Cues = System.Array.Empty<RoutineSoundCue>(), Effects = ReleaseEffects };
            Assert.Equal(new[] { new ActionSoundEvent(0, new Vector3(1, 0, 0), 1, Stop: true, Generator: "gn2s"), new ActionSoundEvent(5017, new Vector3(1, 0, 0)) },
                StepEvents(tracker, release));
            Assert.Empty(StepEvents(tracker, release with { ActionTicks = 60 }));
        }

        /// <summary>
        /// #804: a chant that ends without its release (interrupted) stops its sound once the actor has stood without an
        /// action for <see cref="ActionSoundTracker.HeldIdleGraceSeconds"/> (a release starts on the next frame).
        /// </summary>
        [Fact]
        public void Chant_EndingWithoutItsRelease_StopsItsSound()
        {
            double now = 0;
            var tracker = NewCastTracker(() => now);
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "cawh", 1, 1) with { Effects = ChantEffects });
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, serial: 1)));
            now = ActionSoundTracker.HeldIdleGraceSeconds;
            Assert.Equal(new[] { new ActionSoundEvent(0, new Vector3(1, 0, 0), 1, Stop: true, Generator: "gn2s") }, StepEvents(tracker, Actor(1, Fighter, serial: 1)));
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, serial: 1)));
        }

        /// <summary>#804: a caster no longer heard (out of range, not drawn) stops its chant's sound.</summary>
        [Fact]
        public void Chant_OfAnActorNoLongerHeard_StopsItsSound()
        {
            var tracker = NewCastTracker();
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "cawh", 1, 1) with { Effects = ChantEffects });
            var into = new List<ActionSoundEvent>();
            tracker.Forget(into);
            Assert.Equal(new[] { new ActionSoundEvent(0, default, 1, Stop: true, Generator: "gn2s") }, into);
        }

        /// <summary>
        /// A caster that left while another actor in range had no model yet (still loading, or a door) is still found stale,
        /// and its chant's sound stops.
        /// </summary>
        [Fact]
        public void Chant_OfAnActorNoLongerHeard_StopsItsSound_WhileAnotherHasNoModel()
        {
            var tracker = NewCastTracker();
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "cawh", 1, 1) with { Effects = ChantEffects });
            var into = new List<ActionSoundEvent>();
            tracker.Step(Actor(2, Fighter) with { Model = null }, _ => null, into);
            tracker.Forget(into);
            Assert.Equal(new[] { new ActionSoundEvent(0, default, 1, Stop: true, Generator: "gn2s") }, into);
        }

        /// <summary>
        /// A chant replaced at once by another that holds the same generator stops the old sound and keeps the new one: the
        /// old one's late stop would cut the new chant's sound too.
        /// </summary>
        [Fact]
        public void Chant_ReplacedByAChantOnTheSameGenerator_KeepsTheNewSound()
        {
            var tracker = NewCastTracker();
            var pos = new Vector3(1, 0, 0);
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "cawh", 1, 1) with { Effects = ChantEffects });
            Assert.Equal(new[] { new ActionSoundEvent(0, pos, 1, Stop: true, Generator: "gn2s"), new ActionSoundEvent(5032, pos, 1, Generator: "gn2s") },
                StepEvents(tracker, Actor(1, Fighter, "cawh", 2, 1) with { Effects = ChantEffects }));
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, "cawh", 2, 40) with { Effects = ChantEffects }));
        }

        /// <summary>A chant's snapshot carries what its sounds come from: its shared effects, and that it runs until replaced.</summary>
        [Fact]
        public void Snapshot_OfAChant_CarriesItsEffects_AndThatItIsSustained()
        {
            var model = new EntityModel { Name = "Caster" };
            foreach (var name in new[] { "idl", "btl", "wlk", "run", "mw0" })
            {
                model.Animations[name] = new AnimationClip { Name = name, KeyFrameDuration = 1f / 30f, NumFrames = 31 };
            }
            model.RawMotionRoutines["cawh"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(93,
                MotionRoutineBuilder.PlayClip("mw0?", 0, 93, 10, 10, 23), MotionRoutineBuilder.Link(0x03, "ner2", 0)), "cawh")!;
            model.RebuildMotionRoutines();
            var entity = new WorldEntity(1, 1, EntityType.Player);
            entity.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            entity.Animation.EnqueueAction(new ActionRequest { Motion = ActionMotion.Routine, Routine = "cawh", ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp() });
            entity.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, model);

            var chant = ActionSoundTracker.Snapshot(entity);

            Assert.Equal("cawh", chant.Routine);
            Assert.True(chant.IsSustained);
            Assert.Equal(new[] { new RoutineEffectCue(0, "ner2") }, chant.Effects);
        }

        /// <summary>A spell presentation's snapshot carries its shared effects (its flash), and it is not sustained.</summary>
        [Fact]
        public void Snapshot_OfAPresentation_CarriesItsEffects()
        {
            byte[] dat = PresentationDatBuilder.Dat(PresentationDatBuilder.SpellMain(), PresentationDatBuilder.SoundPointer("0303", 3037));
            var spell = new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, Gordian.Core.Resources.Tables.CharacterRace.Unknown)!;
            var caster = PresentationDatBuilder.Caster();
            var casting = new WorldEntity(2, 2, EntityType.Player);
            casting.Animation.Advance(0f, AnimationCategory.Idle, 0, caster);
            casting.Animation.EnqueueAction(new ActionRequest
            {
                Motion = ActionMotion.CastRelease,
                Category = ActionCategory.MagicFinish,
                Asset = spell,
                Hits = new[] { new ActionHit(3, default) },
                ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            casting.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, caster);

            var release = ActionSoundTracker.Snapshot(casting);

            Assert.False(release.IsSustained);
            Assert.Contains(release.Effects!, e => e.Routine == "eis9");
        }

        /// <summary>Without the shared routines (not read yet) a chant plays only its own sounds, as before.</summary>
        [Fact]
        public void Chant_WithoutSharedSounds_PlaysOnlyItsOwn()
        {
            var tracker = NewTracker();
            Step(tracker, Actor(1, Monster));
            Assert.Equal(new[] { 6062 }, Step(tracker, Actor(1, Monster, "ati0", 1, 2) with { Effects = ChantEffects }));
        }

        /// <summary>#805: a song chant's singing voice, a sound generator of the face (vsng), and the release's kill of it.</summary>
        private static ActionSoundTracker NewSingerTracker(System.Func<double>? clock = null) =>
            new(_ => 0, clock: clock, sounds: (model, name, _) => name switch
            {
                "caso" => new[] { new RoutineSoundCue(60, new[] { 21005 }, 0x02, Generator: "vsng") },
                "atg0" => new[] { new RoutineSoundCue(0, new[] { 7007 }, 0x02, Generator: "gs00") },
                // Yonin's cst0 (#876): the first tone's generator 2018 (life 160) is spawned at tick 10 and killed two ticks later.
                "yoni" => new[] { new RoutineSoundCue(10, new[] { 42018 }, 0x02, Generator: "2018", FadeTicks: 160), new RoutineSoundCue(12, System.Array.Empty<int>(), 0x1E, Generator: "2018", FadeTicks: 160) },
                _ => System.Array.Empty<RoutineSoundCue>(),
            });

        /// <summary>
        /// #805: the voice sounds through the chant and past the release's start, until the release kills it (ls00's ksng at
        /// tick 60), as in retail; it is not stopped when the release begins.
        /// </summary>
        [Fact]
        public void ChantVoice_SoundsUntilTheReleaseKillsIt()
        {
            var tracker = NewSingerTracker();
            var pos = new Vector3(1, 0, 0);
            StepEvents(tracker, Actor(1, Fighter));
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, "caso", 1, 30) with { IsSustained = true }));
            Assert.Equal(new[] { new ActionSoundEvent(21005, pos, 1, Generator: "vsng") },
                StepEvents(tracker, Actor(1, Fighter, "caso", 1, 61) with { IsSustained = true }));

            var release = Actor(1, Fighter, serial: 2, ticks: 1) with { Cues = new[] { new RoutineSoundCue(60, System.Array.Empty<int>(), 0x1E, Generator: "vsng") } };
            Assert.Empty(StepEvents(tracker, release));
            Assert.Empty(StepEvents(tracker, release with { ActionTicks = 29 }));
            // Retail stops it about 0.5 s into the release even when the release kills it later (HeldLingerTicks).
            Assert.Equal(new[] { new ActionSoundEvent(0, pos, 1, Stop: true, Generator: "vsng") }, StepEvents(tracker, release with { ActionTicks = 31 }));
            Assert.Empty(StepEvents(tracker, release with { ActionTicks = 61 }));
        }

        /// <summary>
        /// The linger's stop is merged into the release's sounds in tick order: a release presentation whose body ends before
        /// its last sound still plays that sound on wall time.
        /// </summary>
        [Fact]
        public void ChantVoice_ReleasesLateSound_StillPlaysAfterItsBodyEnds()
        {
            double now = 0;
            var tracker = NewSingerTracker(() => now);
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "caso", 1, 61) with { IsSustained = true });
            var release = Actor(1, Fighter, serial: 2, ticks: 1) with
            {
                Cues = new[] { new RoutineSoundCue(60, System.Array.Empty<int>(), 0x1E, Generator: "vsng"), new RoutineSoundCue(100, new[] { 7777 }, 0x0A) },
            };
            StepEvents(tracker, release);
            StepEvents(tracker, release with { ActionTicks = 40 });

            now = 1.0; // 60 ticks on: the body handed back at tick 40, the sound falls at 100
            Assert.Equal(new[] { 7777 }, StepEvents(tracker, Actor(1, Fighter, serial: 2)).Select(e => e.SoundId));
        }

        /// <summary>#805: a release that kills the held sound before the linger (the flute's sefl at tick 25) stops it there.</summary>
        [Fact]
        public void ChantInstrument_StopsAtTheReleasesEarlierKill()
        {
            var tracker = NewSingerTracker();
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "caso", 1, 61) with { IsSustained = true });
            var release = Actor(1, Fighter, serial: 2, ticks: 1) with { Cues = new[] { new RoutineSoundCue(25, System.Array.Empty<int>(), 0x1E, Generator: "vsng") } };
            Assert.Empty(StepEvents(tracker, release));
            Assert.Equal(new[] { new ActionSoundEvent(0, new Vector3(1, 0, 0), 1, Stop: true, Generator: "vsng") }, StepEvents(tracker, release with { ActionTicks = 26 }));
        }

        /// <summary>
        /// #805: a release that starts within the idle grace (the next frame after the chant gives way) keeps the voice
        /// until its kill.
        /// </summary>
        [Fact]
        public void ChantVoice_KeepsPlaying_InTheGapBeforeItsRelease()
        {
            double now = 0;
            var tracker = NewSingerTracker(() => now);
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "caso", 1, 61) with { IsSustained = true });
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, serial: 1)));
            now = 0.02;
            var release = Actor(1, Fighter, serial: 2, ticks: 1) with { Cues = new[] { new RoutineSoundCue(60, System.Array.Empty<int>(), 0x1E, Generator: "vsng") } };
            Assert.Empty(StepEvents(tracker, release));
        }

        /// <summary>#805: an interrupted song stops its voice once the actor has stood without an action for the idle grace.</summary>
        [Fact]
        public void ChantVoice_StopsWhenTheChantIsInterrupted()
        {
            double now = 0;
            var tracker = NewSingerTracker(() => now);
            StepEvents(tracker, Actor(1, Fighter));
            StepEvents(tracker, Actor(1, Fighter, "caso", 1, 61) with { IsSustained = true });
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, serial: 1)));
            now += ActionSoundTracker.HeldIdleGraceSeconds;
            Assert.Equal(new[] { new ActionSoundEvent(0, new Vector3(1, 0, 0), 1, Stop: true, Generator: "vsng") },
                StepEvents(tracker, Actor(1, Fighter, serial: 1)));
        }

        /// <summary>A generator sound of an action that is not a chant plays out, held by nothing.</summary>
        [Fact]
        public void GeneratorSound_OfAnActionThatIsNotAChant_IsNotHeld()
        {
            var tracker = NewSingerTracker();
            StepEvents(tracker, Actor(1, Fighter));
            Assert.Equal(new[] { new ActionSoundEvent(7007, new Vector3(1, 0, 0)) }, StepEvents(tracker, Actor(1, Fighter, "atg0", 1, 1)));
            Assert.Empty(StepEvents(tracker, Actor(1, Fighter, serial: 1)));
        }

        /// <summary>
        /// #876: a generator sound its action kills later is tagged with the actor, and the kill comes as a stop for that
        /// actor and generator (the sound dies away rather than playing out its file, as in retail's Yonin), both carrying the
        /// generator's life, over which the sound dies away.
        /// </summary>
        [Fact]
        public void GeneratorSound_KilledByItsAction_IsTaggedAndStopped()
        {
            var tracker = NewSingerTracker();
            var pos = new Vector3(1, 0, 0);
            StepEvents(tracker, Actor(1, Fighter));
            Assert.Equal(new[] { new ActionSoundEvent(42018, pos, Generator: "2018", Actor: 1, FadeTicks: 160) }, StepEvents(tracker, Actor(1, Fighter, "yoni", 1, 11)));
            Assert.Equal(new[] { new ActionSoundEvent(0, pos, Stop: true, Generator: "2018", Actor: 1, FadeTicks: 160) }, StepEvents(tracker, Actor(1, Fighter, "yoni", 1, 13)));
        }

        /// <summary>
        /// #876: a killed generator's sound falls 50 dB over the generator's life: Yonin's 2018 (160 frames) 18.75 dB a second,
        /// as retail's 18.5-19.3; a one-frame life is a cut; an unknown life keeps Yonin's measured fall.
        /// </summary>
        [Theory]
        [InlineData(160, 18.75f)]
        [InlineData(20, 150f)]
        [InlineData(1, 3000f)]
        [InlineData(0, GameAudioService.KilledSoundDefaultDecibelsPerSecond)]
        public void KilledSound_FallsFiftyDecibelsOverTheGeneratorsLife(int life, float decibelsPerSecond)
        {
            Assert.Equal(decibelsPerSecond, GameAudioService.KilledSoundDecayRate(life), 3);
        }

        /// <summary>
        /// #875: a presentation's sounds that ride its target (a target-side generator, the 0x0B commands) play where each
        /// pass's target stands, as retail plays Fire IV's spell sound at its target; the rest at the caster.
        /// </summary>
        [Fact]
        public void PresentationSound_ThatRidesTheTarget_PlaysAtEachPassesTarget()
        {
            var tracker = new ActionSoundTracker(_ => 0, (_, _, _) => System.Array.Empty<RoutineSoundCue>());
            var request = new ActionRequest { Hits = new[] { new ActionHit(7, default), new ActionHit(8, default) } };
            var cues = new[]
            {
                new RoutineSoundCue(1, new[] { 5009 }, 0x02, Generator: "eis3"),
                new RoutineSoundCue(2, new[] { 3035 }, 0x02, Generator: "gs00", TargetSide: true),
                new RoutineSoundCue(3, new[] { 3035 }, 0x02, Generator: "gs00", TargetSide: true, Pass: 1),
            };
            var caster = Actor(1, Fighter) with { Request = request };
            var targets = new[] { Actor(7, Monster), Actor(8, Monster) };
            var into = new List<ActionSoundEvent>();
            tracker.Step(caster, _ => null, into);
            tracker.Step(caster with { Cues = cues, ActionSerial = 1, ActionTicks = 4 }, id => targets.Where(t => t.Id == id).Select(t => (ActorSoundState?)t).FirstOrDefault(), into);
            Assert.Equal(new[] { new Vector3(1, 0, 0), new Vector3(7, 0, 0), new Vector3(8, 0, 0) }, into.Select(e => e.Position));
        }

        private static ActionSoundTracker NewTrustTracker(Func<double>? clock = null) =>
            new(_ => 0, (_, _, _) => System.Array.Empty<RoutineSoundCue>(), clock: clock ?? (() => 0),
                effectRoutineSounds: (_, routine) => routine == "spop" ? new[] { new RoutineSoundCue(0, new[] { 16164 }, 0x0A) } : System.Array.Empty<RoutineSoundCue>());

        private static List<int> StepAndPlayDetached(ActionSoundTracker tracker, params ActorSoundState[] frames)
        {
            var into = new List<ActionSoundEvent>();
            foreach (var frame in frames) tracker.Step(frame, _ => null, into);
            tracker.PlayDetached(id => frames[^1].Id == id ? frames[^1] : null, into);
            return into.Select(e => e.SoundId).ToList();
        }

        /// <summary>
        /// #793: a Trust first seen just summoned plays its appearance's sounds, from when its appearance starts, a moment
        /// after it is first drawn (#889, <c>ActionEffectTracker.PetRoutineDelaySeconds</c>).
        /// </summary>
        [Fact]
        public void TrustFirstSeenJustSummoned_PlaysItsAppearance()
        {
            double now = 0;
            var tracker = NewTrustTracker(() => now);
            var trust = Actor(7, Fighter) with { IsFreshSpawn = true };
            Assert.Empty(StepAndPlayDetached(tracker, trust));
            now = Gordian.Engine.Graphics.ActionEffectTracker.PetRoutineDelaySeconds;
            Assert.Equal(new[] { 16164 }, StepAndPlayDetached(tracker, trust));
        }

        /// <summary>#793: an actor already standing there when first seen plays no appearance.</summary>
        [Fact]
        public void ActorFirstSeenNotJustSummoned_PlaysNoAppearance()
        {
            Assert.Empty(StepAndPlayDetached(NewTrustTracker(), Actor(8, Fighter)));
        }

        /// <summary>#793: a Trust whose model loads a few frames after its spawn is first seen then, and still plays its appearance.</summary>
        [Fact]
        public void TrustWhoseModelLoadsLater_StillPlaysItsAppearance()
        {
            double now = 0;
            var tracker = NewTrustTracker(() => now);
            var loading = Actor(9, Fighter) with { IsFreshSpawn = true, Model = null };
            Assert.Empty(StepAndPlayDetached(tracker, loading, loading with { Model = Fighter }));
            now = Gordian.Engine.Graphics.ActionEffectTracker.PetRoutineDelaySeconds;
            Assert.Equal(new[] { 16164 }, StepAndPlayDetached(tracker, loading with { Model = Fighter }));
        }

        private static ActionSoundTracker NewAvatarTracker(Func<double> clock) =>
            new(_ => 0, (_, routine, _) => routine == "dead" ? new[] { new RoutineSoundCue(0, new[] { 500 }, 0x0A) } : System.Array.Empty<RoutineSoundCue>(),
                clock: clock,
                effectRoutineSounds: (_, routine) => routine == "sdep" ? new[] { new RoutineSoundCue(0, new[] { 2002 }, 0x0A) } : System.Array.Empty<RoutineSoundCue>());

        /// <summary>
        /// #889: the PetKillFlag (with status 3, as a Release sends it) plays the pet's departure sounds once, a moment later
        /// as its effects, and not its death cry.
        /// </summary>
        [Fact]
        public void ReleasedPet_PlaysItsDepartureOnce_NotItsDeathCry()
        {
            double now = 0;
            var tracker = NewAvatarTracker(() => now);
            var standing = Actor(7, Fighter);
            var leaving = standing with { IsDead = true, FreshDepartureTimestamp = 1234 };
            Assert.Empty(StepAndPlayDetached(tracker, standing));
            Assert.Empty(StepAndPlayDetached(tracker, leaving));
            now = Gordian.Engine.Graphics.ActionEffectTracker.PetRoutineDelaySeconds;
            Assert.Equal(new[] { 2002 }, StepAndPlayDetached(tracker, leaving));
            Assert.Empty(StepAndPlayDetached(tracker, leaving));
        }

        /// <summary>
        /// #889: a pet whose model has no departure keeps its death cry under the PetKillFlag (LandSandBoat sends the flag for
        /// any pet KO'd with HP left: a released jug pet, a wyvern).
        /// </summary>
        [Fact]
        public void ReleasedPetWithoutADeparture_KeepsItsDeathCry()
        {
            var tracker = new ActionSoundTracker(_ => 0,
                (_, routine, _) => routine == "dead" ? new[] { new RoutineSoundCue(0, new[] { 500 }, 0x0A) } : System.Array.Empty<RoutineSoundCue>(),
                clock: () => 0, effectRoutineSounds: (_, _) => System.Array.Empty<RoutineSoundCue>());
            var standing = Actor(7, Fighter);
            Assert.Equal(new[] { 500 }, StepAndPlayDetached(tracker, standing, standing with { IsDead = true, FreshDepartureTimestamp = 1234 }));
        }

        /// <summary>A pet's status 3 without the PetKillFlag is a death: it plays the death cry.</summary>
        [Fact]
        public void PetDyingWithoutTheFlag_PlaysItsDeathCry()
        {
            var standing = Actor(7, Fighter);
            Assert.Equal(new[] { 500 }, StepAndPlayDetached(NewAvatarTracker(() => 0), standing, standing with { IsDead = true }));
        }

        /// <summary>#889: a pet first seen already leaving (its flag fresh, it came into range) plays its departure.</summary>
        [Fact]
        public void PetFirstSeenLeaving_PlaysItsDeparture()
        {
            double now = 0;
            var tracker = NewAvatarTracker(() => now);
            var leaving = Actor(8, Fighter) with { IsDead = true, FreshDepartureTimestamp = 1234 };
            Assert.Empty(StepAndPlayDetached(tracker, leaving));
            now = Gordian.Engine.Graphics.ActionEffectTracker.PetRoutineDelaySeconds;
            Assert.Equal(new[] { 2002 }, StepAndPlayDetached(tracker, leaving));
        }

        /// <summary>#793: a departed Trust's sounds play where it stood, with no actor to follow, when the listener is in hearing range.</summary>
        [Fact]
        public void DetachedAt_PlaysWhereTheActorStood()
        {
            var tracker = new ActionSoundTracker(_ => 0, clock: () => 0);
            var jingle = new[] { new RoutineSoundCue(0, new[] { 16163 }, 0x0A) };
            tracker.StartDetachedAt(new Vector3(3, 0, 4), jingle, 0, listener: default);
            tracker.StartDetachedAt(new Vector3(40, 0, 0), jingle, 0, listener: default); // beyond hearing range
            var into = new List<ActionSoundEvent>();
            tracker.PlayDetached(_ => null, into);
            Assert.Equal(new[] { new ActionSoundEvent(16163, new Vector3(3, 0, 4)) }, into);
        }

        /// <summary>#1160: a sound command's own range rides its event, so the synthesis sounds fall off over their 10 yalms.</summary>
        [Fact]
        public void SoundCommandRange_RidesTheEvent()
        {
            var tracker = new ActionSoundTracker(_ => 0, clock: () => 0);
            tracker.StartDetachedAt(new Vector3(3, 0, 4), new[] { new RoutineSoundCue(0, new[] { 11060 }, 0x0A, Range: 10f) }, 0, listener: default);
            var into = new List<ActionSoundEvent>();
            tracker.PlayDetached(_ => null, into);
            Assert.Equal(new[] { new ActionSoundEvent(11060, new Vector3(3, 0, 4), Range: 10f) }, into);
        }

        /// <summary>
        /// #1160: under 30 yalms a sound command's range sets its curve, full level to 0.22 of it and silent at 0.94 of it
        /// (retail, synthesis, range 10: 2.2 and 9.4); no range, or 30 and more, keeps #875's curve, which is 0.94 of 30.
        /// </summary>
        [Theory]
        [InlineData(10f, 2.2f, 9.4f)]
        [InlineData(20f, 4.4f, 18.8f)]
        public void ShortRange_SetsTheCurve(float range, float near, float far)
        {
            var (n, f) = GameAudioService.ActionSoundRangeFor(range);
            Assert.Equal(near, n, 0.001f);
            Assert.Equal(far, f, 0.001f);
            Assert.Equal(GameAudioService.ActionSoundRange, GameAudioService.ActionSoundRangeFor(0f));
            Assert.Equal(GameAudioService.ActionSoundRange, GameAudioService.ActionSoundRangeFor(30f));
            Assert.Equal(GameAudioService.ActionSoundRange, GameAudioService.ActionSoundRangeFor(60f));
            Assert.Equal(GameAudioService.ShortRangeFarFactor * GameAudioService.ShortRangeLimit, GameAudioService.ActionSoundRange.Far, 0.001f);
        }
    }
}

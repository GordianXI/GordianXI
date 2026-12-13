// src/Gordian.App/Audio/ActionSoundTracker.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Engine.Graphics;

namespace Gordian.App.Audio
{
    /// <summary>
    /// A combat or action sound to play: which sound, where. <paramref name="HeldBy"/>: the actor holding it, with the
    /// sound generator that plays it (<paramref name="Generator"/>), so it can be stopped later (#804: a chant's sound; #805:
    /// a bard's singing voice). <paramref name="Actor"/>: for a sound generator's sound the action kills later (#876), the
    /// actor whose action plays it, with its <paramref name="Generator"/>, so the kill can find it. <paramref name="Stop"/>:
    /// no sound, but the end of that held sound (<paramref name="HeldBy"/>) or the kill of that generator
    /// (<paramref name="Actor"/>). <paramref name="FadeTicks"/>: a generator's particle life in frames, over which its sound
    /// dies away once killed (#876; 0 unknown). <paramref name="Range"/>: the sound command's own range in yalms
    /// (<see cref="RoutineSoundCue.Range"/>, #1160), which picks its distance curve (<c>GameAudioService.ActionSoundRangeFor</c>); 0 none.
    /// </summary>
    public readonly record struct ActionSoundEvent(int SoundId, Vector3 Position, uint HeldBy = 0, bool Stop = false, string Generator = "",
        uint Actor = 0, int FadeTicks = 0, float Range = 0f);

    /// <summary>What <see cref="ActionSoundTracker"/> needs of an actor each frame.</summary>
    /// <param name="Id">Server id.</param>
    /// <param name="Position">Position (internal space).</param>
    /// <param name="Model">The model its animation last used, or null.</param>
    /// <param name="Routine">The name of the action routine playing, or null.</param>
    /// <param name="ActionSerial">Changes with every routine start (<see cref="EntityAnimationState.ActionSerial"/>).</param>
    /// <param name="ActionTicks">Routine ticks since the start.</param>
    /// <param name="ReactionSerial">Changes with every hit reaction (<see cref="EntityAnimationState.ReactionSerial"/>).</param>
    /// <param name="LastReaction">The last hit reaction.</param>
    /// <param name="IsDead">Whether the actor is dead (its death motion plays).</param>
    /// <param name="IsAttackRound">Whether the playing action is a melee attack (a swing or counter, S2C 0x028 basic attack).</param>
    /// <param name="OffHand">Whether the playing action is an off-hand attack (the result's <c>sub_kind</c> 1).</param>
    /// <param name="Cues">
    /// The sounds of a playing action presentation (#132: a weapon skill's <c>main</c>, through its DAT's routines and the
    /// actor's), played instead of <paramref name="Routine"/>'s; null otherwise.
    /// </param>
    /// <param name="Effects">
    /// The effects the playing routine or presentation starts (<see cref="ActionEffectTracker.CuesOf"/>), whose shared
    /// <c>ROM/0/0</c> routines carry the chant and release sounds (#804); null for none.
    /// </param>
    /// <param name="IsSustained">
    /// Whether the playing routine is one of the model's that runs until replaced (<see cref="MotionRoutine.IsSustained"/>: a
    /// chant): the sounds its generators start are held until a kill or the next action (#805).
    /// </param>
    /// <param name="IsFreshSpawn">
    /// Whether the actor is a pet or Trust just spawned (<see cref="ActionEffectTracker.IsFreshSpawn"/>): first seen, it plays
    /// its appearance's sounds (#793).
    /// </param>
    /// <param name="FreshDepartureTimestamp">
    /// When a pet's departure started (<see cref="WorldEntity.PetDepartureTimestamp"/>) while it is recent
    /// (<see cref="ActionEffectTracker.IsFreshDeparture"/>), else 0: a new one plays its departure's sounds (#889).
    /// </param>
    /// <param name="Request">
    /// The action playing (<see cref="EntityAnimationState.ActiveRequest"/>), whose targets the sounds that ride a target
    /// play at (<see cref="RoutineSoundCue.AtTarget"/>, #875); null for none.
    /// </param>
    public readonly record struct ActorSoundState(uint Id, Vector3 Position, EntityModel? Model, string? Routine, int ActionSerial,
        float ActionTicks, int ReactionSerial, HitReaction LastReaction, bool IsDead, bool IsAttackRound = false, bool OffHand = false,
        IReadOnlyList<RoutineSoundCue>? Cues = null, IReadOnlyList<RoutineEffectCue>? Effects = null, bool IsSustained = false,
        bool IsFreshSpawn = false, long FreshDepartureTimestamp = 0, ActionRequest? Request = null);

    /// <summary>
    /// Combat and action sounds (#41): plays the sounds an actor's motion routines carry, on the routine clock, so they
    /// follow the motions the action playback (Phase 5D.1) starts from S2C 0x028: the swing's whoosh and the weapon's
    /// draw / sheathe, the attack cry (<c>atk0</c>), a hit's sounds (the target's <c>damg</c>, which runs the attacker's
    /// <c>chit</c>: its weapon's or its own hit sound), guard / parry / block, and the death cry of <c>dead</c>. Which
    /// routine holds which sound is documented on <see cref="Gordian.Core.Resources.Graphics.RoutineSoundCollector"/>.
    /// The shared <c>ROM/0/0</c> routines an action links play their sounds with it (#804, <see cref="SharedRoutineSounds"/>):
    /// a chant's circle (white magic <c>ner2</c>: 5032) and a release's flash (<c>eis4</c>: 5017). A chant's sounds are
    /// held, the circle's and the chant's own generators' (#805: a bard's voice, flute or harp): each stops at the next
    /// action's kill of its generator (the release's stop routine <c>stwh</c>: op 0x1E on <c>gn2s</c>, at once) or
    /// <see cref="HeldLingerTicks"/> into that action, whichever comes first, or <see cref="HeldIdleGraceSeconds"/> after
    /// the actor is left without an action (an interrupted chant).
    /// </summary>
    /// <remarks>
    /// Retail runs <c>atk0</c> for every melee attack: it links the cry <c>vatk</c> and picks the swing with op 0x24, which
    /// GordianXI's playback does instead (it plays the swing routine directly), so the tracker adds <c>atk0</c>'s sounds when
    /// a melee swing starts; before that no attack cry was ever heard (in-game round 1, Pinetorum Mandragora).
    /// With dual wield an off-hand swing or hit uses the sub weapon's routines (<see cref="EntityModel.GetRoutineSounds"/>).
    /// Provisional: a random choice (op 0x3D / 0x3E) is uniform, silent members included (a Mandragora's <c>vatk</c>: four
    /// cries, three silent, 57 %, close to the 60-70 % of rounds heard in retail); every sound plays at its actor; the
    /// reaction's routines play from their start when the reaction is applied, with the hand of the attacker's current swing.
    /// The shared hit routines' sounds come from <see cref="SharedHitRoutines"/> (#328), a presentation's from its own DAT
    /// (<see cref="ActorSoundState.Cues"/>), the shared routines an action links from <see cref="SharedRoutineSounds"/> (#804).
    /// </remarks>
    public sealed class ActionSoundTracker
    {
        /// <summary>
        /// Actors further than this from the listener are not tracked: retail combat sounds fade with distance and are
        /// silent by about 25-30 yalms (the maintainer's retail check, 2026-10-07; 30 chosen).
        /// </summary>
        public const float HearingRange = 30f;

        /// <summary>
        /// How long an actor holding sounds may stand without an action before they stop (#805). A chant with its release
        /// queued behind it ends one frame and the release starts the next, and the release may kill the held sound later
        /// (a song's voice at its tick 60): stopping at the first idle frame cut the voice at the release's start, about a
        /// second before retail. PROVISIONAL: a quarter second, longer than that gap.
        /// </summary>
        public const double HeldIdleGraceSeconds = 0.25;

        /// <summary>
        /// How long, in routine ticks, a held sound plays on into the action after the one that held it when that action
        /// kills it later or not at all (#805). Retail (rig, LSB, 2026-12-04): a bard's singing voice stops about 0.5 s
        /// into the song's release for an Elvaan female, whose release kills nothing, and for a Hume male, whose release
        /// kills it at tick 60; the flute stops at its release's kill, tick 25. PROVISIONAL: 30 ticks from those two voices.
        /// </summary>
        public const float HeldLingerTicks = 30f;

        /// <summary>The routine retail runs for each melee attack (its sounds: the attack cry).</summary>
        public const string AttackRoundRoutine = "atk0";

        private readonly Dictionary<uint, Tracked> _actors = new();
        private readonly HashSet<uint> _seen = new();
        private readonly Func<int, int> _random;
        private readonly Func<EntityModel, string, bool, IReadOnlyList<RoutineSoundCue>> _sounds;
        private readonly Func<HitReaction, IReadOnlyList<int>>? _sharedHitSounds;
        private readonly Func<string, IReadOnlyList<RoutineSoundCue>>? _sharedSounds;
        private readonly Func<string, int>? _sharedPointer;
        private readonly Func<EntityModel, string, IReadOnlyList<RoutineSoundCue>>? _effectRoutineSounds;
        private readonly Func<double> _clock;
        /// <summary>The sound generators each actor holds a sound of (#804, #805).</summary>
        private readonly Dictionary<uint, HashSet<string>> _holding = new();

        /// <summary>The sound generators each actor plays a sound of that its action kills later (#876).</summary>
        private readonly Dictionary<uint, HashSet<string>> _killable = new();

        /// <summary>When each actor holding sounds was first seen without an action (<see cref="HeldIdleGraceSeconds"/>).</summary>
        private readonly Dictionary<uint, double> _idleSince = new();
        private readonly Dictionary<uint, Tail> _tails = new();
        private readonly List<Detached> _detached = new();

        /// <summary>
        /// An effect's sounds playing on an actor apart from its body's routine (#581), on the scene clock (the game clock
        /// since #964).
        /// </summary>
        private sealed class Detached
        {
            public required uint ActorId { get; init; }

            /// <summary>Where the sounds play when they do not follow an actor (a Trust that has left, #793), else null.</summary>
            public Vector3? Position { get; init; }
            public required IReadOnlyList<RoutineSoundCue> Cues { get; init; }
            public required double Start { get; init; }
            public float Ticks { get; set; } = -1f;
        }

        /// <summary>
        /// A presentation whose body motion ended before its routine (#328): Cure's <c>main</c> runs 304 ticks on Hume male (#772), the body
        /// only 121, and the late sounds still play, on the scene clock (the game clock since #964) from the last routine tick
        /// seen.
        /// </summary>
        private sealed class Tail
        {
            public required IReadOnlyList<RoutineSoundCue> Cues { get; init; }
            public ActionRequest? Request { get; init; }
            public int Serial { get; set; }
            public float Ticks { get; set; }
            public double Seconds { get; set; }
        }

        /// <param name="random">Picks an index below its argument (a random choice); <see cref="Random.Shared"/> by default.</param>
        /// <param name="sounds">A model's sounds for a routine and hand; <see cref="EntityModel.GetRoutineSounds"/> by default.</param>
        /// <param name="sharedHitSounds">
        /// The sounds the shared <c>ROM/0/0</c> hit routines play for a melee or ranged hit (#328, <see cref="SharedHitRoutines.HitSounds"/>:
        /// additional effect, critical hit, spikes), or null for none.
        /// </param>
        /// <param name="clock">
        /// Time in seconds; the scene clock (<see cref="Gordian.Core.World.SceneClock"/>, the game clock since #964) by default,
        /// so detached sounds (a Trust's or pet's departure) and presentation tails keep time with the bodies and effects they
        /// belong to, which run on it too.
        /// </param>
        /// <param name="sharedSounds">
        /// A shared <c>ROM/0/0</c> routine's sounds by name (#804, <see cref="SharedRoutineSounds.Of"/>), or null for none.
        /// </param>
        /// <param name="sharedPointer">
        /// A shared <c>ROM/0/0</c> sound pointer's sound by name, 0 for none (#805, <see cref="SharedRoutineSounds.Pointer"/>:
        /// the race base's instrument generators link these), or null for none.
        /// </param>
        /// <param name="effectRoutineSounds">
        /// The sounds of a model's effect routine with the spell effects it plays (#793: a Trust's appearance <c>spop</c>,
        /// spell animation 921, sound 16164), or null for none.
        /// </param>
        public ActionSoundTracker(Func<int, int>? random = null, Func<EntityModel, string, bool, IReadOnlyList<RoutineSoundCue>>? sounds = null,
            Func<HitReaction, IReadOnlyList<int>>? sharedHitSounds = null, Func<double>? clock = null,
            Func<string, IReadOnlyList<RoutineSoundCue>>? sharedSounds = null, Func<string, int>? sharedPointer = null,
            Func<EntityModel, string, IReadOnlyList<RoutineSoundCue>>? effectRoutineSounds = null)
        {
            _clock = clock ?? (() => Gordian.Core.World.SceneClock.Seconds);
            _random = random ?? Random.Shared.Next;
            _sounds = sounds ?? ((model, name, offHand) => model.GetRoutineSounds(name, offHand));
            _sharedHitSounds = sharedHitSounds;
            _sharedSounds = sharedSounds;
            _sharedPointer = sharedPointer;
            _effectRoutineSounds = effectRoutineSounds;
        }

        /// <summary>
        /// Snapshot of a world entity. Only a routine of the actor's own model counts: an event gesture from a motion
        /// bank is not one, and the model's routine of the same name would be the wrong sounds.
        /// </summary>
        public static ActorSoundState Snapshot(WorldEntity entity)
        {
            EntityAnimationState a = entity.Animation;
            MotionRoutine? active = a.ActiveRoutine;
            string? routine = active is not null && a.Model is { } model && model.MotionRoutines.TryGetValue(active.Name, out var own)
                && ReferenceEquals(own, active) ? active.Name : null;
            ActionRequest? request = a.ActiveRequest;
            // A presentation's main (#132) is not the model's: its sounds come through the presentation's own routines. A pet's
            // presentation on its body has none: they play with its appearance or departure (#889).
            IReadOnlyList<RoutineSoundCue>? cues = null;
            if (routine == null && active is not null && a.Model is { } actorModel && request is { IsPetPresentation: false, Asset: not null }
                && ReferenceEquals(request.PresentationOn(actorModel), active))
            {
                // Its sound commands and its audio generators (#328: most spells and job abilities sound through these).
                // Those of its per-target block once per target (#773).
                cues = request.PresentationSoundsOn(actorModel);
            }
            bool attack = cues == null && request is { Motion: ActionMotion.Swing or ActionMotion.Counter };
            IReadOnlyList<RoutineEffectCue>? effects = (routine != null || cues != null) && active is not null && a.Model is { } effectModel
                ? ActionEffectTracker.CuesOf(effectModel, active, request) : null;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            return new ActorSoundState(entity.ServerId, entity.Position, a.Model, routine, a.ActionSerial, a.ActionTicks,
                a.ReactionSerial, a.LastReaction, a.Current == AnimationCategory.Death, attack, attack && a.IsOffHandAttack, cues, effects,
                routine != null && active!.IsSustained, ActionEffectTracker.IsFreshSpawn(entity, now),
                ActionEffectTracker.IsFreshDeparture(entity, now) ? entity.PetDepartureTimestamp : 0, request);
        }

        /// <summary>
        /// Snapshot of the mount <paramref name="entity"/> rides, as an actor of its own (<see cref="MountModels.ActorKey"/>):
        /// the routine its mount plays, when it is one of the mount model's own (#437: the chocobo's dig <c>chor</c> plays
        /// <c>ROM/169/11</c>'s sound pointer <c>8077</c>, op 0x0A, at ticks 64, 78, 102 and 110). Null for a player not riding.
        /// </summary>
        public static ActorSoundState? SnapshotMount(WorldEntity entity)
        {
            if (!entity.DrawnMount.IsMounted) return null;
            EntityAnimationState a = entity.MountAnimation;
            MotionRoutine? active = a.ActiveRoutine;
            string? routine = active is not null && a.Model is { } model && model.MotionRoutines.TryGetValue(active.Name, out var own)
                && ReferenceEquals(own, active) ? active.Name : null;
            return new ActorSoundState(MountModels.ActorKey(entity.ServerId), entity.Position, a.Model, routine, a.ActionSerial, a.ActionTicks,
                0, default, false);
        }

        /// <summary>Checks every drawn actor near the listener and adds the sounds due this frame.</summary>
        public void Update(IEnumerable<WorldEntity> entities, Vector3 listener, Func<uint, ActorSoundState?> lookup, List<ActionSoundEvent> into)
        {
            _seen.Clear();
            foreach (WorldEntity entity in entities)
            {
                if (entity.IsDrawn && Vector3.DistanceSquared(entity.Position, listener) <= HearingRange * HearingRange)
                {
                    Step(Snapshot(entity), lookup, into);
                    if (SnapshotMount(entity) is { } mount) Step(mount, lookup, into);
                }
            }

            Forget(into);
            PlayDetached(lookup, into);
        }

        /// <summary>
        /// Plays <paramref name="cues"/> on an actor from <paramref name="startSeconds"/> on the scene clock (the game clock
        /// since #964; the routine clock, 60 ticks a second), apart from its body: the level up and level down effects (#581), which play beside whatever
        /// the body is doing. Each sound plays where the actor is when it falls due; an actor no longer known drops them.
        /// </summary>
        public void StartDetached(uint actorId, IReadOnlyList<RoutineSoundCue> cues, double startSeconds)
        {
            ArgumentNullException.ThrowIfNull(cues);
            if (cues.Count > 0)
            {
                _detached.Add(new Detached { ActorId = actorId, Cues = cues, Start = startSeconds });
            }
        }

        /// <summary>
        /// Plays <paramref name="cues"/> at <paramref name="position"/> from <paramref name="startSeconds"/> on the scene clock
        /// (the game clock since #964), for an actor that is gone: a Trust's departure (#793), heard where it stood when within <see cref="HearingRange"/> of
        /// <paramref name="listener"/>.
        /// </summary>
        public void StartDetachedAt(Vector3 position, IReadOnlyList<RoutineSoundCue> cues, double startSeconds, Vector3 listener)
        {
            ArgumentNullException.ThrowIfNull(cues);
            if (cues.Count > 0 && Vector3.DistanceSquared(position, listener) <= HearingRange * HearingRange)
            {
                _detached.Add(new Detached { ActorId = 0, Position = position, Cues = cues, Start = startSeconds });
            }
        }

        /// <summary>Adds the detached sounds due by now (<see cref="Update"/> calls it; tests drive it directly).</summary>
        public void PlayDetached(Func<uint, ActorSoundState?> lookup, List<ActionSoundEvent> into)
        {
            if (_detached.Count == 0)
            {
                return;
            }

            double now = _clock();
            for (int i = _detached.Count - 1; i >= 0; i--)
            {
                Detached running = _detached[i];
                float ticks = (float)((now - running.Start) * EntityAnimationState.RoutineTicksPerSecond);
                ActorSoundState actor;
                if (running.Position is { } fixedPosition)
                {
                    actor = new ActorSoundState(0, fixedPosition, null, null, 0, 0f, 0, default, false);
                }
                else if (lookup(running.ActorId) is { } found)
                {
                    actor = found;
                }
                else
                {
                    _detached.RemoveAt(i);
                    continue;
                }

                Play(running.Cues, running.Ticks, ticks, actor, into, null, lookup);
                running.Ticks = ticks;
                if (ticks >= running.Cues[^1].Tick)
                {
                    _detached.RemoveAt(i);
                }
            }
        }

        /// <summary>Advances one actor (tests drive this directly); call <see cref="Forget"/> after a frame's steps.</summary>
        public void Step(ActorSoundState actor, Func<uint, ActorSoundState?> lookup, List<ActionSoundEvent> into)
        {
            if (!_actors.TryGetValue(actor.Id, out Tracked last))
            {
                if (actor.Model == null)
                {
                    // First seen once its model is there, as for its effects (a Trust's appearance, #793). Not counted as seen
                    // either: Forget looks for stale actors only while more are tracked than seen.
                    return;
                }

                _seen.Add(actor.Id);
                // First seen: nothing replays from before it came into range, but a pet or Trust just summoned plays its
                // appearance (#793), as its effects do (ActionEffectTracker).
                _actors[actor.Id] = new Tracked(actor.ActionSerial, actor.ActionTicks, actor.ReactionSerial, actor.IsDead, null, actor.FreshDepartureTimestamp);
                if (actor.IsFreshSpawn && actor.Model is { } spawned)
                {
                    // Its appearance starts a moment after it is first drawn, as its effects do (#889).
                    StartPetRoutine(actor.Id, spawned, ActionEffectTracker.SummonedRoutine);
                }
                if (actor.FreshDepartureTimestamp != 0 && actor.Model is { } leaving)
                {
                    StartPetRoutine(actor.Id, leaving, ActionEffectTracker.DepartedRoutine);
                }
                return;
            }

            _seen.Add(actor.Id);
            EntityModel? model = actor.Model;
            double now = _clock();
            if (actor.FreshDepartureTimestamp != 0 && actor.FreshDepartureTimestamp != last.DepartureTimestamp && model is not null)
            {
                // The PetKillFlag came (#889): the pet's departure plays its sounds a moment later, as its effects do.
                StartPetRoutine(actor.Id, model, ActionEffectTracker.DepartedRoutine);
            }
            bool started = actor.ActionSerial != last.ActionSerial;
            bool playing = actor.Cues != null || actor.Routine is { Length: > 0 };

            // The action's sounds with its shared routines' (#804), worked out once when it starts.
            IReadOnlyList<RoutineSoundCue>? sounds = !playing ? null : !started && last.Sounds is { } known ? known : ActionSounds(actor);
            if (started)
            {
                // The action that held sounds (a chant) is over: the release started, or it was replaced. A held sound the new
                // action kills later plays on until then (the release's ksng silences the singing voice, #805).
                _idleSince.Remove(actor.Id);
                sounds = StopHeld(actor.Id, actor.Position, sounds, into, "next action");
            }
            else if (!playing && _holding.ContainsKey(actor.Id))
            {
                // No action: interrupted, or between a chant and its release. Held sounds stop once that has lasted.
                if (!_idleSince.TryGetValue(actor.Id, out double since))
                {
                    _idleSince[actor.Id] = now;
                }
                else if (now - since >= HeldIdleGraceSeconds)
                {
                    _idleSince.Remove(actor.Id);
                    StopHeld(actor.Id, actor.Position, null, into, "no action (interrupted)");
                }
            }
            if (actor.Cues is null && _tails.TryGetValue(actor.Id, out Tail? tail))
            {
                float ticks = tail.Ticks + (float)((now - tail.Seconds) * EntityAnimationState.RoutineTicksPerSecond);
                Play(tail.Cues, tail.Ticks, ticks, actor, into, tail.Request, lookup);
                tail.Ticks = ticks;
                tail.Seconds = now;
                if (tail.Cues.Count == 0 || ticks >= tail.Cues[^1].Tick)
                {
                    _tails.Remove(actor.Id);
                }
            }

            if (actor.Cues != null && sounds is { } presentation)
            {
                Play(presentation, started ? -1f : last.ActionTicks, actor.ActionTicks, actor, into, actor.Request, lookup);
                if (presentation.Count > 0 && actor.ActionTicks < presentation[^1].Tick)
                {
                    if (!_tails.TryGetValue(actor.Id, out Tail? running) || running.Serial != actor.ActionSerial || !ReferenceEquals(running.Cues, presentation))
                    {
                        _tails[actor.Id] = running = new Tail { Cues = presentation, Request = actor.Request };
                    }
                    running.Serial = actor.ActionSerial;
                    running.Ticks = actor.ActionTicks;
                    running.Seconds = now;
                }
                else
                {
                    _tails.Remove(actor.Id);
                }
            }
            else if (model is not null && sounds is { } routineSounds)
            {
                float from = started ? -1f : last.ActionTicks;
                Play(routineSounds, from, actor.ActionTicks, actor, into, actor.Request, lookup);
                if (started && actor.IsAttackRound)
                {
                    Play(_sounds(model, AttackRoundRoutine, actor.OffHand), float.NegativeInfinity, float.PositiveInfinity, actor, into, actor.Request, lookup);
                }
            }

            if (model is not null && actor.ReactionSerial != last.ReactionSerial
                && SharedHitRoutines.ReactionRoutine(actor.LastReaction.Category, actor.LastReaction.Resolution) is { } reaction)
            {
                foreach (RoutineSoundCue cue in _sounds(model, reaction, false))
                {
                    if (!cue.IsTargetLink)
                    {
                        Emit(cue, actor, into);
                    }
                    else if (lookup(actor.LastReaction.AttackerId) is { Model: { } attackerModel } attacker)
                    {
                        // damg runs chit on the attacker (ldam lhit, #699): the hand's weapon (or its own) hit sound, heard
                        // where the hit lands.
                        foreach (RoutineSoundCue hit in _sounds(attackerModel, cue.TargetRoutine, attacker.OffHand))
                        {
                            if (!hit.IsTargetLink)
                            {
                                Emit(hit, actor, into);
                            }
                        }
                    }
                }
            }

            if (actor.ReactionSerial != last.ReactionSerial && SharedHitRoutines.HitRoutine(actor.LastReaction.Category) != null
                && _sharedHitSounds?.Invoke(actor.LastReaction) is { Count: > 0 } shared)
            {
                // A melee swing's dada or a ranged attack's ldad (#699): the shared routines' additional effect, critical and
                // spike sounds, at the target.
                foreach (int id in shared) into.Add(new ActionSoundEvent(id, actor.Position));
            }

            // A released avatar's status 3 comes with the PetKillFlag: it plays its departure, not its death cry (#889). A pet
            // with no departure (LandSandBoat sends the flag for any pet, mob or Trust KO'd with HP left) keeps its cry.
            if (model is not null && actor.IsDead && !last.IsDead
                && (actor.FreshDepartureTimestamp == 0 || _effectRoutineSounds?.Invoke(model, ActionEffectTracker.DepartedRoutine) is not { Count: > 0 }))
            {
                Play(_sounds(model, "dead", false), float.NegativeInfinity, float.PositiveInfinity, actor, into, null, lookup);
            }

            _actors[actor.Id] = new Tracked(actor.ActionSerial, actor.ActionTicks, actor.ReactionSerial, actor.IsDead, sounds, actor.FreshDepartureTimestamp);
        }

        /// <summary>
        /// The sounds of the actor's playing action: a presentation's <see cref="ActorSoundState.Cues"/>, else its model
        /// routine's, with the sounds of the shared routines it starts (#804: a chant's circle, a release's flash); null when
        /// no action plays.
        /// </summary>
        private IReadOnlyList<RoutineSoundCue>? ActionSounds(ActorSoundState actor)
        {
            IReadOnlyList<RoutineSoundCue>? own = actor.Cues
                ?? (actor.Model is { } model && actor.Routine is { Length: > 0 } routine ? _sounds(model, routine, actor.OffHand) : null);
            if (own == null)
            {
                return null;
            }

            if (_sharedPointer != null)
            {
                own = RoutineSoundCollector.ResolveSharedPointers(own, _sharedPointer);
            }

            if (actor.IsSustained)
            {
                // A chant's own sound generators sound until they are killed or the chant ends (#805: the singing voice, the flute).
                own = RoutineSoundCollector.HoldGenerators(own);
            }

            return _sharedSounds != null && actor.Effects is { Count: > 0 } effects
                ? RoutineSoundCollector.AddSharedSounds(own, effects, _sharedSounds)
                : own;
        }

        /// <summary>
        /// Stops the sound <paramref name="actorId"/> holds for <paramref name="generator"/>, if it holds one, and says why;
        /// false when it holds none.
        /// </summary>
        private bool Release(uint actorId, Vector3 position, string generator, List<ActionSoundEvent> into, string reason)
        {
            if (!_holding.TryGetValue(actorId, out HashSet<string>? generators) || !generators.Remove(generator)) return false;
            GordianLog.Debug(LogCategories.Audio, $"Held sound stopped: actor {actorId:X8}, generator {generator}, {reason}.");
            into.Add(new ActionSoundEvent(0, position, actorId, Stop: true, Generator: generator));
            if (generators.Count == 0) _holding.Remove(actorId);
            return true;
        }

        /// <summary>
        /// Stops the sounds <paramref name="actorId"/> holds when the action holding them ends. With <paramref name="next"/>
        /// (the new action's sounds) each plays on until the new action kills it or <see cref="HeldLingerTicks"/>, whichever
        /// comes first: a kill at tick 0 (a release's stop routine, <c>stwh</c>) stops it at once, the others get a kill cue
        /// added at their tick in the returned sounds. A new action that holds the same generator itself takes it over, so
        /// the old sound stops now. Without <paramref name="next"/> they all stop now.
        /// </summary>
        private IReadOnlyList<RoutineSoundCue>? StopHeld(uint actorId, Vector3 position, IReadOnlyList<RoutineSoundCue>? next, List<ActionSoundEvent> into,
            string reason)
        {
            if (!_holding.TryGetValue(actorId, out HashSet<string>? generators))
            {
                return next;
            }

            List<RoutineSoundCue>? added = null;
            foreach (string generator in System.Linq.Enumerable.ToArray(generators))
            {
                float until = HeldLingerTicks;
                if (next != null)
                {
                    foreach (var cue in next)
                    {
                        // A kill ends it there; an action that holds the same generator itself (a chant replaced by a chant)
                        // takes it over now, or the late kill would stop the new sound too.
                        if (cue.Generator == generator && (cue.IsKill || cue.Held)) until = Math.Min(until, cue.IsKill ? cue.Tick : 0);
                    }
                }

                if (next == null || until <= 0f)
                {
                    Release(actorId, position, generator, into, reason);
                }
                else
                {
                    GordianLog.Debug(LogCategories.Audio, $"Held sound stops at tick {(int)until} of the next action: actor {actorId:X8}, generator {generator}.");
                    (added ??= new List<RoutineSoundCue>()).Add(new RoutineSoundCue((int)until, Array.Empty<int>(), RoutineSoundCue.KillGeneratorOp, Generator: generator));
                }
            }

            // Kept in tick order (stable): the presentation tail reads the last cue as the last tick.
            return added == null ? next : [.. System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Concat(next!, added), c => c.Tick)];
        }

        /// <summary>
        /// Forgets every actor (#377: the heard character changed). Each session has its own world, so the same server id
        /// there is another object whose action and reaction serials differ: without this the first frame after a switch
        /// took every actor's last action as new and replayed its sounds (a Trust's summon, the last swing).
        /// </summary>
        public void Clear()
        {
            _actors.Clear();
            _tails.Clear();
            _seen.Clear();
            _detached.Clear();
            _holding.Clear();
            _killable.Clear();
            _idleSince.Clear();
        }

        /// <summary>
        /// Drops the actors not stepped since the last call; a dropped actor's held sounds stop (it went out of range or out
        /// of sight).
        /// </summary>
        public void Forget(List<ActionSoundEvent> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            if (_actors.Count > _seen.Count)
            {
                var stale = new List<uint>();
                foreach (uint id in _actors.Keys)
                {
                    if (!_seen.Contains(id))
                    {
                        stale.Add(id);
                    }
                }

                foreach (uint id in stale)
                {
                    _actors.Remove(id);
                    _tails.Remove(id);
                    StopHeld(id, default, null, into, "out of hearing");
                    _killable.Remove(id);
                    _idleSince.Remove(id);
                }
            }

            _seen.Clear();
        }

        /// <summary>
        /// Plays the cues of <paramref name="cues"/> past <paramref name="after"/> up to <paramref name="upTo"/>: at the actor, or
        /// those that ride a target (<see cref="RoutineSoundCue.AtTarget"/>) where that pass's target of
        /// <paramref name="request"/> stands (#875), when <paramref name="lookup"/> finds it.
        /// </summary>
        private void Play(IReadOnlyList<RoutineSoundCue> cues, float after, float upTo, in ActorSoundState actor, List<ActionSoundEvent> into,
            ActionRequest? request, Func<uint, ActorSoundState?>? lookup)
        {
            foreach (RoutineSoundCue cue in cues)
            {
                if (cue.Tick <= after || cue.Tick > upTo || cue.IsTargetLink)
                {
                    continue;
                }

                if (cue.IsKill)
                {
                    // Op 0x1E: the held sound of that generator stops (#805: the release's ksng, the flute's sefl); a sound
                    // the generator plays that no action holds dies away (#876: Yonin's first tone).
                    if (!Release(actor.Id, actor.Position, cue.Generator, into, $"killed at tick {cue.Tick}")
                        && _killable.TryGetValue(actor.Id, out HashSet<string>? killable) && killable.Remove(cue.Generator))
                    {
                        into.Add(new ActionSoundEvent(0, actor.Position, Stop: true, Generator: cue.Generator, Actor: actor.Id, FadeTicks: cue.FadeTicks));
                        if (killable.Count == 0) _killable.Remove(actor.Id);
                    }

                    continue;
                }

                Vector3 at = cue.AtTarget && request?.TargetIdOf(cue.Pass) is uint target && target != actor.Id && lookup?.Invoke(target) is { } found
                    ? found.Position : actor.Position;
                Emit(cue, actor, into, KilledLater(cues, cue), at);
            }
        }

        /// <summary>Whether <paramref name="cues"/> kill the sound generator that plays <paramref name="cue"/> at or after its tick.</summary>
        private static bool KilledLater(IReadOnlyList<RoutineSoundCue> cues, RoutineSoundCue cue)
        {
            if (cue.Generator.Length == 0 || cue.Held) return false;
            foreach (RoutineSoundCue other in cues)
            {
                if (other.IsKill && other.Tick >= cue.Tick && other.Generator == cue.Generator) return true;
            }

            return false;
        }

        /// <summary>
        /// Plays one cue at <paramref name="actor"/>; a held cue is held by the actor's action, and a generator's sound the
        /// action kills later (<paramref name="killedLater"/>, #876) is tagged with the actor so the kill finds it.
        /// </summary>
        private void Emit(RoutineSoundCue cue, in ActorSoundState actor, List<ActionSoundEvent> into, bool killedLater = false, Vector3? at = null)
        {
            Vector3 position = at ?? actor.Position;
            if (cue.Choices.Count == 0)
            {
                return;
            }

            int id = cue.Choices.Count == 1 ? cue.Choices[0] : cue.Choices[Math.Clamp(_random(cue.Choices.Count), 0, cue.Choices.Count - 1)];
            if (id <= 0)
            {
                return;
            }

            if (cue.Held)
            {
                if (!_holding.TryGetValue(actor.Id, out HashSet<string>? generators))
                {
                    _holding[actor.Id] = generators = new HashSet<string>(StringComparer.Ordinal);
                }

                generators.Add(cue.Generator);
                into.Add(new ActionSoundEvent(id, position, actor.Id, Generator: cue.Generator));
            }
            else if (killedLater)
            {
                if (!_killable.TryGetValue(actor.Id, out HashSet<string>? killable))
                {
                    _killable[actor.Id] = killable = new HashSet<string>(StringComparer.Ordinal);
                }

                killable.Add(cue.Generator);
                into.Add(new ActionSoundEvent(id, position, Generator: cue.Generator, Actor: actor.Id, FadeTicks: cue.FadeTicks));
            }
            else
            {
                into.Add(new ActionSoundEvent(id, position, Range: cue.Range));
            }
        }

        /// <summary>An actor as last stepped; <see cref="Sounds"/> are its action's (<see cref="ActionSounds"/>).</summary>
        private readonly record struct Tracked(int ActionSerial, float ActionTicks, int ReactionSerial, bool IsDead, IReadOnlyList<RoutineSoundCue>? Sounds,
            long DepartureTimestamp);

        /// <summary>
        /// Plays a pet's or Trust's appearance or departure routine's sounds, with those of the spell presentations it plays
        /// (#793), apart from its body, <see cref="ActionEffectTracker.PetRoutineDelaySeconds"/> from now, as its effects (#889).
        /// </summary>
        private void StartPetRoutine(uint actorId, EntityModel model, string routine)
        {
            if (_effectRoutineSounds?.Invoke(model, routine) is { Count: > 0 } cues)
            {
                StartDetached(actorId, cues, _clock() + ActionEffectTracker.PetRoutineDelaySeconds);
            }
        }
    }
}

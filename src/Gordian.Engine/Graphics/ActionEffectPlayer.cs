// src/Gordian.Engine/Graphics/ActionEffectPlayer.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// Plays the particle effects of one action presentation (#132: a weapon skill, monster move, job ability or spell DAT)
    /// from its <c>main</c> routine: the same command walk as a cutscene scene file (<see cref="SceneEffectPlayer"/>:
    /// generator starts 0x02, routine starts 0x03 / 0x73, kills 0x1E / 0x3F / 0x5F), with each generator placed on the
    /// actor it attaches to: source-side ones on the actor (its attach bits 4-9 joint reference), target-side ones
    /// (<see cref="ParticleAttachType.TargetActor"/>, <see cref="ParticleAttachType.TargetActorSourceFacing"/>,
    /// <see cref="ParticleAttachType.TargetToSourceBasis"/>) on the action's first target (bits 10-15).
    /// Attach semantics referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer, ui/js/renderer.js
    /// getActorAttachPosition) and xi-tools (docs/fx/effect_system.md).
    /// </summary>
    public sealed class ActionEffectPlayer
    {
        /// <summary>A player for one presentation DAT (<see cref="Start()"/> plays its <c>main</c>).</summary>
        public ActionEffectPlayer(ActionAsset asset, ActorEffectSet effects, uint actorId, uint targetId, int seed = 0)
            : this((asset ?? throw new ArgumentNullException(nameof(asset))).Effects
                   ?? throw new ArgumentException("The presentation has no effect routines.", nameof(asset)), effects, actorId, targetId, seed)
        {
            Asset = asset;
        }

        /// <summary>
        /// A player for any effect file's routines on one actor: a presentation DAT, or the shared effects DAT <c>ROM/0/0</c>
        /// whose routines the actors' motion routines link (one per actor, so a release's <c>stwh</c> stops the circle the
        /// chant's <c>ner2</c> started).
        /// </summary>
        public ActionEffectPlayer(EventSceneResource routines, ActorEffectSet effects, uint actorId, uint targetId, int seed = 0)
        {
            Routines = routines ?? throw new ArgumentNullException(nameof(routines));
            Effects = effects ?? throw new ArgumentNullException(nameof(effects));
            ActorId = actorId;
            TargetId = targetId != 0 ? targetId : actorId;
            Player = new SceneEffectPlayer(routines, effects, seed);
        }

        /// <summary>The presentation this player was made for, or null for a shared effects player.</summary>
        public ActionAsset? Asset { get; }

        /// <summary>The routines the player runs.</summary>
        public EventSceneResource Routines { get; }

        /// <summary>
        /// Routines at least this long (60 Hz frames) run until something stops them: the chant circles (1800). They are
        /// stopped when the action that started them ends (<see cref="ActionEffectEventKind.ActionEnded"/>).
        /// </summary>
        public const int SustainedRoutineFrames = 600;

        /// <summary>Starts routine <paramref name="routine"/> of the file (again, if it runs); false when the file has none.</summary>
        public bool Start(string routine)
        {
            Age = 0f;
            return Player.Start(0, routine);
        }

        /// <summary>
        /// Stops routine <paramref name="routine"/> if it runs on until stopped (<see cref="SustainedRoutineFrames"/>); its
        /// particles live out their life. Returns whether it was one.
        /// </summary>
        public bool StopIfSustained(string routine)
        {
            if (!Routines.TryGetRoutine(routine, out var found) || found.TotalFrames < SustainedRoutineFrames) return false;
            Player.StopRoutineAndGenerators(routine);
            return true;
        }

        public ActorEffectSet Effects { get; }

        /// <summary>The actor performing the action (source-side generators ride it).</summary>
        public uint ActorId { get; }

        /// <summary>The action's first target (target-side generators ride it); the actor itself when there is none.</summary>
        public uint TargetId { get; set; }

        public SceneEffectPlayer Player { get; }

        /// <summary>Frames played so far.</summary>
        public float Age { get; private set; }

        /// <summary>Starts the presentation's <c>main</c>; false when it has none.</summary>
        public bool Start() => Start(ActionAsset.MainRoutine);

        /// <summary>Whether everything has played out (no routine running, no particle alive).</summary>
        public bool IsFinished => Player.IsIdle;

        /// <summary>Whether a generator rides the action's target rather than its actor.</summary>
        public static bool IsTargetSide(ParticleGeneratorDefinition generator) => generator.AttachType is
            ParticleAttachType.TargetActor or ParticleAttachType.TargetActorSourceFacing or ParticleAttachType.TargetToSourceBasis;

        /// <summary>
        /// Whether a generator is authored in the frame that faces the other actor (<see cref="FacingBasis"/>) rather than in
        /// its carrier's own heading: attach type <see cref="ParticleAttachType.SourceActorTargetFacing"/>, 25 generators of
        /// <c>ROM/0/0</c> and none in the presentation files 2800-5199: the spikes' (<c>sb00</c>-<c>sb09</c>'s <c>gs??</c> and
        /// the routines they start, <c>dmmg</c>, <c>igi0</c>...), <c>hi26</c>'s <c>gs26</c> and <c>hov1</c>'s (in a zone DAT
        /// the type rides the viewer instead, Phanauet Channel's clouds). Only <c>sb00</c> was checked in retail; the rest
        /// follow it (PROVISIONAL). Retail capture (LSB,
        /// West Ronfaure, 2026-11-30, #718): Fafnir hitting a Hume female with Blaze Spikes up, seen from behind her and
        /// from her side, shows <c>sb00</c>'s rings standing side-on to the line toward Fafnir and a little to her left;
        /// in her heading's frame they faced Fafnir and sat on her. Turned 90 degrees away from Fafnir (facing east, Fafnir
        /// north of her), the ring still stood side-on to the line toward him (round from behind her), so the frame follows
        /// the other actor, not her heading. <see cref="ParticleAttachType.TargetActorSourceFacing"/>
        /// keeps its carrier's heading: no retail view has told its frame yet. <b>Beyond xi-tools and xi-model-viewer</b>,
        /// which name the attach type but place it in the actor's heading.
        /// </summary>
        public static bool FacesTheOtherActor(ParticleGeneratorDefinition generator) =>
            generator.AttachType == ParticleAttachType.SourceActorTargetFacing;

        /// <summary>
        /// The frame a <see cref="FacesTheOtherActor"/> generator is authored in, as a rotation in its carrier's raw model
        /// space (+X ahead, Y down, +Z on the left: the face, reference 6, lies at +X and the right hand, reference 127, at
        /// -Z): +Z points along the ground toward the other actor, +X to the carrier's right of that line, Y stays. So
        /// <c>gs00</c>'s ring, turned to face +X and placed 0.3 along -X, stands side-on to the line and 0.3 to the
        /// carrier's left. An other actor straight above or on the carrier faces it ahead.
        /// </summary>
        /// <param name="otherInCarrier">The other actor's origin in the carrier's raw model space.</param>
        public static Matrix4x4 FacingBasis(Vector3 otherInCarrier)
        {
            var across = new Vector2(otherInCarrier.X, otherInCarrier.Z);
            var ahead = across.LengthSquared() > 1e-6f ? Vector2.Normalize(across) : Vector2.UnitX;
            // Rows: where the generator's +X (the carrier's right), +Y and +Z (toward the other actor) land.
            return new Matrix4x4(
                ahead.Y, 0f, -ahead.X, 0f,
                0f, 1f, 0f, 0f,
                ahead.X, 0f, ahead.Y, 0f,
                0f, 0f, 0f, 1f);
        }

        /// <summary>
        /// Runs the commands due in the next <paramref name="frames"/> 60 Hz frames and advances the generators, each in its
        /// own actor's model space (<paramref name="actorFrame"/> / <paramref name="targetFrame"/> carry the camera there) or
        /// the camera's (<paramref name="cameraFrame"/>, for camera-following generators).
        /// </summary>
        public void Update(float frames, in ZoneParticleFrame actorFrame, in ZoneParticleFrame targetFrame, in ZoneParticleFrame cameraFrame)
        {
            Age += frames;
            Player.Advance(frames);
            foreach (var (_, emitter) in Player.Instance.Emitters)
            {
                var template = emitter.Template;
                if (SceneEffectPlayer.IsCameraSpace(template)) emitter.Update(frames, cameraFrame);
                else if (IsTargetSide(Player.Instance.PlacementOf(template))) emitter.Update(frames, targetFrame);
                else emitter.Update(frames, actorFrame);
            }
        }
    }

    /// <summary>What an <see cref="ActionEffectTracker"/> asks the renderer to start or stop.</summary>
    public enum ActionEffectEventKind : byte
    {
        /// <summary>Play the effect routines of <see cref="ActionEffectEvent.Request"/>'s presentation DAT.</summary>
        Presentation,

        /// <summary>Start the shared effect routine <see cref="ActionEffectEvent.Routine"/> (<c>ROM/0/0</c>) on the actor.</summary>
        SharedRoutine,

        /// <summary>Play spell animation <see cref="ActionEffectEvent.SpellAnimation"/>'s effects on the actor (op 0x19).</summary>
        SpellEffect,

        /// <summary>
        /// Start the actor's own effect routine <see cref="ActionEffectEvent.Routine"/>, the generators of its model DAT
        /// (<see cref="RoutineEffectCue.IsModelRoutine"/>: the casket's opening glow <c>ef00</c>, #710 round 5).
        /// </summary>
        ModelRoutine,

        /// <summary>
        /// The action that started shared routine <see cref="ActionEffectEvent.Routine"/> is over: a routine that would run on
        /// (a chant's 1800-frame circle) stops, as the release's <c>stwh</c> does; an interrupted or replaced chant has none.
        /// </summary>
        ActionEnded
    }

    /// <summary>One start or stop for the renderer (see <see cref="ActionEffectTracker"/>).</summary>
    public readonly record struct ActionEffectEvent(ActionEffectEventKind Kind, uint ActorId, uint TargetId, string Routine = "",
        int SpellAnimation = -1, ActionRequest? Request = null);

    /// <summary>
    /// Follows each drawn entity's motion routine on its clock (as <c>ActionSoundTracker</c> does for the sounds) and reports
    /// the effects it starts (#132): a presentation DAT's own effect routines when its action begins, the shared effect
    /// routines, the model's own effect routines and the spell effects the playing routine links as its clock passes them
    /// (<see cref="RoutineEffectCollector"/>: the chant's circle, the release's flash, a weapon skill's <c>eis1</c>, a
    /// casket's opening glow), the end of the action (so a chant's circle
    /// stops), a summoned pet's or Trust's appearance (its model's <c>spop</c> when first seen with the PetNewFlag), and a
    /// melee or ranged hit's sparks when a reaction lands on the entity (#699, <see cref="StepReaction"/>).
    /// </summary>
    public sealed class ActionEffectTracker
    {
        /// <summary>An action first seen this far into its routine (the entity came into view) shows no effects.</summary>
        public const float MaxLateStartTicks = 15f;

        /// <summary>The routine a summoned Trust or pet runs as it appears (Trust model 3000: op 0x19, spell animation 921).</summary>
        public const string SummonedRoutine = "spop";

        /// <summary>
        /// A pet or Trust first drawn more than this long after its spawn flag arrived (#377: the viewport switched to a
        /// character who saw it appear while not on screen, or it came into view later) shows no appearance effect. Covers
        /// its model's first load. GordianXI's limit (provisional).
        /// </summary>
        public const double MaxSpawnEffectDelaySeconds = 3.0;

        /// <summary>Whether a pet or Trust's spawn is recent enough for its appearance to play (see <see cref="MaxSpawnEffectDelaySeconds"/>).</summary>
        public static bool IsFreshSpawn(WorldEntity entity, long now)
        {
            ArgumentNullException.ThrowIfNull(entity);
            if (!entity.IsPetSpawning || entity.PetSpawnTimestamp == 0) return false;
            return (now - entity.PetSpawnTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency <= MaxSpawnEffectDelaySeconds;
        }

        private sealed class Tracked
        {
            public int Serial;
            public IReadOnlyList<RoutineEffectCue> Cues = Array.Empty<RoutineEffectCue>();
            public int Next;
            public uint TargetId;
            public int ReactionSerial;
            public readonly List<string> Started = new();
        }

        private readonly Dictionary<uint, Tracked> _entities = new();
        private readonly HashSet<uint> _seen = new();
        private readonly List<uint> _stale = new();

        /// <summary>Advances one entity (render thread, once per frame) and adds what starts or stops to <paramref name="into"/>.</summary>
        /// <param name="entity">The entity.</param>
        /// <param name="into">What starts or stops.</param>
        /// <param name="lookup">Finds an attacker by server id, for the hit sparks its routines carry; null for none.</param>
        /// <param name="hits">
        /// The shared hit routines (<c>ROM/0/0</c>): which of the attacker's links are shared effect routines, and a critical
        /// hit's, additional effect's and spikes' effects. While it is unread (null) hits show no sparks.
        /// </param>
        public void Step(WorldEntity entity, List<ActionEffectEvent> into, Func<uint, WorldEntity?>? lookup = null, SharedHitRoutines? hits = null)
        {
            ArgumentNullException.ThrowIfNull(entity);
            ArgumentNullException.ThrowIfNull(into);
            uint id = entity.ServerId;
            _seen.Add(id);
            var animation = entity.Animation;
            var model = animation.Model;
            bool known = _entities.TryGetValue(id, out var found);
            var tracked = found ?? new Tracked { Serial = animation.ActionSerial, ReactionSerial = animation.ReactionSerial };
            if (known && animation.ReactionSerial != tracked.ReactionSerial) StepReaction(entity, lookup, hits, into);
            tracked.ReactionSerial = animation.ReactionSerial;
            if (!known)
            {
                _entities[id] = tracked;
                if (model != null && IsFreshSpawn(entity, System.Diagnostics.Stopwatch.GetTimestamp()))
                {
                    foreach (var cue in model.GetRoutineEffects(SummonedRoutine)) Emit(id, id, cue, into, null);
                }
            }

            var routine = animation.ActiveRoutine;
            bool started = known ? animation.ActionSerial != tracked.Serial : routine != null && animation.ActionTicks <= MaxLateStartTicks;
            if ((started || routine == null) && tracked.Started.Count > 0)
            {
                foreach (string name in tracked.Started) into.Add(new ActionEffectEvent(ActionEffectEventKind.ActionEnded, id, tracked.TargetId, name));
                tracked.Started.Clear();
            }

            if (started && routine != null && model != null)
            {
                var request = animation.ActiveRequest;
                uint target = request?.PrimaryTargetId ?? 0;
                tracked.TargetId = target != 0 ? target : id;
                tracked.Cues = CuesOf(model, routine, request);
                tracked.Next = 0;
                if (request?.Asset?.Effects != null) into.Add(new ActionEffectEvent(ActionEffectEventKind.Presentation, id, tracked.TargetId, Request: request));
            }
            else if (routine == null)
            {
                tracked.Cues = Array.Empty<RoutineEffectCue>();
                tracked.Next = 0;
            }

            tracked.Serial = animation.ActionSerial;
            if (routine != null)
            {
                float ticks = animation.ActionTicks;
                while (tracked.Next < tracked.Cues.Count && tracked.Cues[tracked.Next].Tick <= ticks)
                {
                    Emit(id, tracked.TargetId, tracked.Cues[tracked.Next++], into, tracked);
                }
            }
        }

        /// <summary>
        /// The effects of the hit reaction that just landed on <paramref name="target"/> (#699), each started at once (the
        /// retail routines start them at tick 0). The reaction routine the hit picks (<see cref="SharedHitRoutines.ReactionRoutine"/>:
        /// <c>damg</c>, <c>gur1</c>, <c>ldam</c>) runs a routine on the attacker with op 0x09 (<c>chit</c>, <c>lhit</c>),
        /// whose shared routines are the spark (<c>hit1</c> from a character's weapon, <c>hit2</c> from most monsters,
        /// <c>sho1</c> for a ranged hit): they run on the attacker, their target-side generators at the target's hit point.
        /// The guard and parry reactions link nothing, and a miss runs no reaction, so they show no spark. Then the shared hit
        /// routines' own effects (<see cref="SharedHitRoutines.HitEffects"/>): the critical hit's, an additional effect's,
        /// and the spikes', which run on the target toward the attacker. An off-hand hit takes the sub weapon's spark
        /// (<c>efhl</c>), as its sound does. Only the last reaction of a frame counts (<see cref="EntityAnimationState.LastReaction"/>),
        /// as for the sounds: two attackers' hits landing on one target in the same frame show the later one's spark.
        /// </summary>
        private static void StepReaction(WorldEntity target, Func<uint, WorldEntity?>? lookup, SharedHitRoutines? hits, List<ActionEffectEvent> into)
        {
            var animation = target.Animation;
            var reaction = animation.LastReaction;
            uint targetId = target.ServerId, attackerId = reaction.AttackerId;
            if (hits == null || attackerId == 0 || attackerId == targetId) return;

            if (SharedHitRoutines.ReactionRoutine(reaction.Category, reaction.Resolution) is { } routine && animation.Model is { } model
                && lookup?.Invoke(attackerId) is { Animation.Model: { } attackerModel } attacker)
            {
                bool offHand = attacker.Animation.IsOffHandAttack;
                foreach (string link in model.GetTargetLinks(routine))
                {
                    foreach (var cue in attackerModel.GetRoutineEffects(link, offHand))
                    {
                        // A link the model does not resolve is a cue too (chit's se h when no weapon DAT carries it: 5 of
                        // 1,493 monster models): only ROM/0/0's own routines are effects.
                        if (cue.IsSpellEffect || !cue.IsModelRoutine && hits.HasRoutine(cue.Routine)) Emit(attackerId, targetId, cue, into, null);
                    }
                }
            }

            foreach (var effect in hits.HitEffects(reaction.Category, reaction.Result, attackerId))
            {
                into.Add(effect.OnTarget
                    ? new ActionEffectEvent(ActionEffectEventKind.SharedRoutine, targetId, attackerId, effect.Routine)
                    : new ActionEffectEvent(ActionEffectEventKind.SharedRoutine, attackerId, targetId, effect.Routine));
            }
        }

        private static void Emit(uint actor, uint target, RoutineEffectCue cue, List<ActionEffectEvent> into, Tracked? tracked)
        {
            if (cue.IsSpellEffect)
            {
                into.Add(new ActionEffectEvent(ActionEffectEventKind.SpellEffect, actor, target, SpellAnimation: cue.SpellAnimation));
                return;
            }
            if (cue.IsModelRoutine)
            {
                into.Add(new ActionEffectEvent(ActionEffectEventKind.ModelRoutine, actor, target, cue.Routine));
                return;
            }
            into.Add(new ActionEffectEvent(ActionEffectEventKind.SharedRoutine, actor, target, cue.Routine));
            tracked?.Started.Add(cue.Routine);
        }

        /// <summary>
        /// The effects the playing routine starts: a presentation's <c>main</c> through its DAT and the actor
        /// (<see cref="EventMotionBank.GetEffectsOnModel"/>), else the model's own routine of that name; none for an event
        /// gesture from a motion bank.
        /// </summary>
        internal static IReadOnlyList<RoutineEffectCue> CuesOf(EntityModel model, MotionRoutine routine, ActionRequest? request)
        {
            if (request?.Asset?.Motion is { } bank && ReferenceEquals(bank.BuildOnModel(model, ActionAsset.MainRoutine), routine))
            {
                return bank.GetEffectsOnModel(model, ActionAsset.MainRoutine);
            }
            return model.MotionRoutines.TryGetValue(routine.Name, out var own) && ReferenceEquals(own, routine)
                ? model.GetRoutineEffects(routine.Name)
                : Array.Empty<RoutineEffectCue>();
        }

        /// <summary>Forgets the entities not stepped since the last call (call once per frame).</summary>
        public void EndFrame()
        {
            _stale.Clear();
            foreach (uint id in _entities.Keys)
            {
                if (!_seen.Contains(id)) _stale.Add(id);
            }
            foreach (uint id in _stale) _entities.Remove(id);
            _seen.Clear();
        }

        /// <summary>Forgets every entity (a zone change).</summary>
        public void Clear()
        {
            _entities.Clear();
            _seen.Clear();
        }
    }
}

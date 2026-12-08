// src/Gordian.Engine/Graphics/ActionEffectPlayer.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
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
    /// <see cref="ParticleAttachType.TargetToSourceBasis"/>) on its target (bits 10-15).
    /// Attach semantics referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer, ui/js/renderer.js
    /// getActorAttachPosition) and xi-tools (docs/fx/effect_system.md).
    /// <para>
    /// A player has one target, the action's first. On an action with several targets (#773) the commands of the
    /// presentation's per-target block (ops 0x31 / 0x32, <see cref="SceneCommand.TargetStepTicks"/>) play once per target,
    /// in the S2C 0x028's target order, each pass the block's length after the one before: this player plays the first
    /// target's, and each further target's runs on a follower of its own (<see cref="TakeTargetPasses"/>), made when its pass
    /// is due, bound to that target and the same actor.
    /// </para>
    /// </summary>
    public sealed class ActionEffectPlayer
    {
        /// <summary>A player for one presentation DAT (<see cref="Start()"/> plays its <c>main</c>).</summary>
        /// <param name="asset">The presentation.</param>
        /// <param name="effects">Its generators.</param>
        /// <param name="actorId">The actor performing the action.</param>
        /// <param name="targetId">The action's first target (<see cref="TargetId"/>).</param>
        /// <param name="seed">The particles' random seed.</param>
        /// <param name="actor">
        /// The actor's model, whose routines the presentation's waiting links run (a spell's <c>main</c> waits on the caster's
        /// release before its target stages, #772: <see cref="SceneEffectPlayer.ActorRoutineFrames"/>); null waits for none.
        /// </param>
        /// <param name="severalTargets">
        /// Whether the action shows results on several targets (<see cref="ActionRequest.HasSeveralTargets"/>): its routines
        /// then run on the faster clock (<see cref="ClockSpeed"/>, <see cref="TargetPasses.SeveralTargetsTimeScale"/>, #773),
        /// as its sounds and results do (<see cref="EventMotionBank.BuildOnModel"/>).
        /// </param>
        public ActionEffectPlayer(ActionAsset asset, ActorEffectSet effects, uint actorId, uint targetId, int seed = 0, EntityModel? actor = null,
            bool severalTargets = false)
            : this((asset ?? throw new ArgumentNullException(nameof(asset))).Effects
                   ?? throw new ArgumentException("The presentation has no effect routines.", nameof(asset)), effects, actorId, targetId, seed)
        {
            Asset = asset;
            if (actor != null && asset.Motion is { } bank) Player.ActorRoutineFrames = bank.ActorWaitOnModel(actor);
            if (severalTargets) ClockSpeed = 1f / TargetPasses.SeveralTargetsTimeScale;
        }

        /// <summary>
        /// How many routine frames pass per 60 Hz frame: 1, or more for the presentation of an action on several targets, whose
        /// routines run faster (<see cref="TargetPasses.SeveralTargetsTimeScale"/>, #773). Its particles keep their own pace.
        /// </summary>
        public float ClockSpeed { get; private init; } = 1f;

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
            _seed = seed;
            Player = new SceneEffectPlayer(routines, effects, seed);
        }

        /// <summary>The particles' random seed (a follower's is offset by its pass).</summary>
        private readonly int _seed;

        /// <summary>The target of each pass of the per-target block (#773), pass 0 first; empty for one target.</summary>
        private uint[] _passTargets = Array.Empty<uint>();

        /// <summary>The follower playing each further pass (index 1 and up), once made.</summary>
        private ActionEffectPlayer?[] _followers = Array.Empty<ActionEffectPlayer?>();

        /// <summary>Followers made since the renderer last took them (<see cref="TakeTargetPasses"/>).</summary>
        private readonly List<ActionEffectPlayer> _newFollowers = new();

        /// <summary>
        /// The player for an action's presentation (<paramref name="effect"/>: the tracker's or a scheduler's): it waits on the
        /// actor's routines through the actor's model (<paramref name="findActor"/>; none without one, #772), on the faster
        /// clock of an action on several targets (<see cref="ClockSpeed"/>, #773), and plays its per-target block once per target.
        /// </summary>
        public static ActionEffectPlayer ForAction(ActionAsset asset, ActorEffectSet effects, in ActionEffectEvent effect,
            Func<uint, WorldEntity?> findActor, int seed = 0)
        {
            ArgumentNullException.ThrowIfNull(findActor);
            var player = new ActionEffectPlayer(asset, effects, effect.ActorId, effect.TargetId, seed, findActor(effect.ActorId)?.Animation.Model,
                effect.Request?.HasSeveralTargets == true);
            if (effect.Request is { TargetCount: > 1 } request) player.PlayPerTarget(request);
            return player;
        }

        /// <summary>
        /// Plays the per-target block once for each of <paramref name="request"/>'s targets (#773): this player keeps the
        /// first, and each further pass, when due (<see cref="SceneEffectPlayer.TargetPassDue"/>), runs on its target's follower.
        /// </summary>
        private void PlayPerTarget(ActionRequest request)
        {
            int count = request.TargetCount;
            // Pass 0 is this player's own; a follower made with target 0 rides the actor (the constructor's rule).
            _passTargets = new uint[count];
            for (int k = 1; k < count; k++) _passTargets[k] = request.TargetIdOf(k);
            _followers = new ActionEffectPlayer?[count];
            Player.TargetCount = count;
            Player.TargetPassDue = RunTargetPass;
            Player.PassesCommand = command =>
            {
                foreach (var follower in _followers) follower?.Player.Run(command);
            };
        }

        /// <summary>
        /// Runs a further target's pass of a per-target block command on that target's follower, made on its first pass (or
        /// again once the last has played out, as the renderer drops a finished player). The follower plays for that one
        /// target and waits on none of the actor's routines.
        /// </summary>
        private void RunTargetPass(SceneCommand command, int pass)
        {
            if (pass <= 0 || pass >= _followers.Length) return;
            var follower = _followers[pass];
            // One made this frame and not yet taken has run nothing a frame could show (a spawn only queues its trigger), so
            // it is not finished; one the renderer dropped is drawn by nothing.
            if (follower == null || follower.IsDropped || (follower.IsFinished && !_newFollowers.Contains(follower)))
            {
                follower = new ActionEffectPlayer(Routines, Effects, ActorId, _passTargets[pass], unchecked(_seed + pass * 7919))
                {
                    Asset = Asset,
                    TargetPass = pass,
                    ClockSpeed = ClockSpeed,
                };
                _followers[pass] = follower;
                _newFollowers.Add(follower);
            }
            follower.Player.Run(command);
        }

        /// <summary>
        /// Moves the followers made since the last call into <paramref name="into"/>: each plays one further target's pass of
        /// the per-target block (#773, <see cref="TargetPass"/>) and is placed and advanced like any player, with its own
        /// <see cref="TargetId"/>.
        /// </summary>
        public void TakeTargetPasses(List<ActionEffectPlayer> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            if (_newFollowers.Count == 0) return;
            into.AddRange(_newFollowers);
            _newFollowers.Clear();
        }

        /// <summary>
        /// The pass of the per-target block this player plays (#773): 0 for the action's own player (the first target's), k
        /// for the follower of the action's k-th target.
        /// </summary>
        public int TargetPass { get; private init; }

        /// <summary>
        /// Whether the renderer dropped this player before it finished (<see cref="Drop"/>): its action's later commands for
        /// its pass go to a new follower then (#773).
        /// </summary>
        public bool IsDropped { get; private set; }

        /// <summary>Marks the player dropped by the renderer (<see cref="IsDropped"/>).</summary>
        public void Drop() => IsDropped = true;

        /// <summary>
        /// Which of <paramref name="items"/> (oldest first) to drop to make room for one more action effect (#773: an action on
        /// many targets takes a slot per target): the oldest action's own player with no further target's pass still to come,
        /// else the oldest target's pass, else the oldest (0).
        /// </summary>
        public static int IndexToDrop<T>(IReadOnlyList<T> items, Func<T, ActionEffectPlayer> playerOf)
        {
            ArgumentNullException.ThrowIfNull(items);
            ArgumentNullException.ThrowIfNull(playerOf);
            int follower = -1;
            for (int i = 0; i < items.Count; i++)
            {
                var player = playerOf(items[i]);
                if (player.TargetPass == 0 && player.Player.PendingPassCount == 0) return i;
                if (player.TargetPass > 0 && follower < 0) follower = i;
            }
            return Math.Max(0, follower);
        }

        /// <summary>The presentation this player was made for, or null for a shared effects player.</summary>
        public ActionAsset? Asset { get; private init; }

        /// <summary>The routines the player runs.</summary>
        public EventSceneResource Routines { get; }

        /// <summary>Starts routine <paramref name="routine"/> of the file (again, if it runs); false when the file has none.</summary>
        public bool Start(string routine)
        {
            Age = 0f;
            return Player.Start(0, routine);
        }

        /// <summary>
        /// Stops routine <paramref name="routine"/> if it runs on until stopped (<see cref="SceneRoutine.IsSustained"/>: the
        /// chant circles, stopped when the action that started them ends, <see cref="ActionEffectEventKind.ActionEnded"/>); its
        /// particles live out their life. Returns whether it was one.
        /// </summary>
        public bool StopIfSustained(string routine)
        {
            if (!Routines.TryGetRoutine(routine, out var found) || !found.IsSustained) return false;
            Player.StopRoutineAndGenerators(routine);
            return true;
        }

        public ActorEffectSet Effects { get; }

        /// <summary>The actor performing the action (source-side generators ride it).</summary>
        public uint ActorId { get; }

        /// <summary>
        /// The target its target-side generators ride: the action's first, or for a follower its pass's target
        /// (<see cref="TargetPass"/>, #773); the actor itself when there is none.
        /// </summary>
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
        /// the other actor, not her heading. <see cref="ParticleAttachType.TargetActorSourceFacing"/> has its own frame
        /// (<see cref="FacesAlongTheAction"/>). <b>Beyond xi-tools and xi-model-viewer</b>, which name the attach type but
        /// place it in the actor's heading.
        /// </summary>
        public static bool FacesTheOtherActor(ParticleGeneratorDefinition generator) =>
            generator.AttachType == ParticleAttachType.SourceActorTargetFacing;

        /// <summary>
        /// Whether a generator is authored in the frame of the action's direction (<see cref="AlongTheActionBasis"/>) rather
        /// than its carrier's heading: attach type <see cref="ParticleAttachType.TargetActorSourceFacing"/> on the target (the
        /// melee sparks <c>hit1</c>'s <c>g012</c> and <c>hit2</c>'s <c>g022</c>, Wasp Sting's and Viper Bite's sting, Spirits
        /// Within's <c>g006</c> / <c>g007</c>). Retail (LSB, West Sarutabaruta, 2026-12-01, #731; <c>ffxi rig</c> cameras in
        /// front of and beside a goblin facing a Hume male): Spirits Within's rainbow crescents (mesh <c>0815</c>, based 0.9
        /// along -X from reference 49) stand between the hit point and the Hume in both views. In the goblin's heading
        /// they lay 0.9 behind the hit point. The frame's +X therefore runs from the source toward the target. Wasp Sting's
        /// flash and ring (based (0, 0.2, -0.2)) sat about 0.3 yalm off retail's in the goblin's heading and match it in
        /// this frame (same rig, before and after). PROVISIONAL: whether it follows the line or the source's heading is not told apart (the Hume faced
        /// the goblin). <b>Beyond xi-tools and xi-model-viewer</b>, which place the type in the carrier's heading.
        /// </summary>
        public static bool FacesAlongTheAction(ParticleGeneratorDefinition generator) =>
            generator.AttachType == ParticleAttachType.TargetActorSourceFacing;

        /// <summary>
        /// The frame a <see cref="FacesAlongTheAction"/> generator is authored in, as a rotation in its carrier's raw model
        /// space (+X ahead, Y down, +Z on the left): +X along the ground away from the other actor (the action's direction,
        /// from the source through the target), Y stays, +Z on that direction's left. A carrier facing the other actor gets
        /// its frame turned half round; one facing away keeps its own. An other actor straight above or on the carrier
        /// leaves the carrier's heading.
        /// </summary>
        /// <param name="otherInCarrier">The other actor's origin in the carrier's raw model space.</param>
        public static Matrix4x4 AlongTheActionBasis(Vector3 otherInCarrier)
        {
            var across = new Vector2(otherInCarrier.X, otherInCarrier.Z);
            if (across.LengthSquared() <= 1e-6f) return Matrix4x4.Identity;
            var ahead = -Vector2.Normalize(across);
            // Rows: where the generator's +X (away from the other actor), +Y and +Z (that direction's left) land.
            return new Matrix4x4(
                ahead.X, 0f, ahead.Y, 0f,
                0f, 1f, 0f, 0f,
                -ahead.Y, 0f, ahead.X, 0f,
                0f, 0f, 0f, 1f);
        }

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
        /// Whether a generator is authored on the line between the two actors (<see cref="SpanBasis"/>) rather than around its
        /// carrier: attach types <see cref="ParticleAttachType.SourceToTargetBasis"/> (on the actor, toward the target) and
        /// <see cref="ParticleAttachType.TargetToSourceBasis"/> (on the target, toward the actor). Of the 331 such generators
        /// with a start velocity in the presentation files 2800-5199 and the weapon skill banks 33200-33799 / 36000-36699
        /// (scan of 2026-12-01, #731), nearly all move along +X, and about 150 of them travel 1.00-1.09 over their life
        /// (86 more travel 1.41): one unit of +X is the whole way to the other actor. Across the line the units stay yalms:
        /// Spirits Within's <c>g010</c> (SourceToTargetBasis, reference 1 to 49) moves 0.86 along +X while its child <c>g000</c>'s
        /// sparks spread up to 1.1 across it. Retail (LSB, West Ronfaure, 2026-12-01, a Hume male's Spirits Within on Fafnir,
        /// watched from a second retail character): those sparks cross from him over Fafnir's flank and back, where GordianXI
        /// drew them within a yalm of him; the line ends at Fafnir's centre, not at the hit point on his near flank, so a
        /// span's ends at references 49 and 50 are the actors' centres (reference 21, which 151 of the 525 name at one end
        /// outright). <b>Beyond xi-tools and xi-model-viewer</b>, which name the types but place them as their carrier's own
        /// joint. PROVISIONAL: only Spirits Within was compared.
        /// </summary>
        public static bool SpansToTheOtherActor(ParticleGeneratorDefinition generator) =>
            generator.AttachType is ParticleAttachType.SourceToTargetBasis or ParticleAttachType.TargetToSourceBasis;

        /// <summary>
        /// The joint reference a <see cref="SpansToTheOtherActor"/> generator names on the other actor: the target reference
        /// (attach bits 10-15) for one on the actor, the source reference (bits 4-9) for one on the target.
        /// </summary>
        public static int OtherJointReference(ParticleGeneratorDefinition generator) =>
            generator.AttachType == ParticleAttachType.TargetToSourceBasis ? generator.AttachedJoint0 : generator.AttachedJoint1;

        /// <summary>
        /// The reference a <see cref="SpansToTheOtherActor"/> generator's line ends at on an actor: the actor's centre
        /// (<see cref="Skeleton.CentreReferenceIndex"/>) for the hit point references 49 and 50 (<see cref="Skeleton.IsHitPoint"/>),
        /// whose run-time place lies on the near edge rather than on the line retail draws, else the reference itself.
        /// </summary>
        public static int SpanEndReference(int reference) => Skeleton.IsHitPoint(reference) ? Skeleton.CentreReferenceIndex : reference;

        /// <summary>
        /// The frame a <see cref="SpansToTheOtherActor"/> generator is authored in, in its carrier's raw model space (+X ahead,
        /// Y down, +Z on the left): <c>Rotation</c> turns the generator's +X toward the other actor's end of the line (its Y
        /// stays as near the carrier's down as that allows), and <c>Length</c>, the line's length, stretches its particles'
        /// positions along +X, so +X 1 lands on the other end. Their size and their offsets across the line stay as authored.
        /// Two ends on the same spot leave the generator as authored.
        /// </summary>
        /// <param name="toOther">From the carrier's end of the line to the other actor's, in the carrier's raw model space.</param>
        public static (Matrix4x4 Rotation, float Length) SpanBasis(Vector3 toOther)
        {
            float length = toOther.Length();
            if (length < 1e-3f) return (Matrix4x4.Identity, 1f);
            var ahead = toOther / length;
            var down = Vector3.UnitY - Vector3.Dot(Vector3.UnitY, ahead) * ahead;
            // The other actor straight above or below: any down across the line does.
            if (down.LengthSquared() < 1e-6f) down = Vector3.Cross(Vector3.UnitZ, ahead);
            down = Vector3.Normalize(down);
            var side = Vector3.Cross(ahead, down);
            // Rows: where the generator's +X (toward the other actor), +Y and +Z land.
            return (new Matrix4x4(
                ahead.X, ahead.Y, ahead.Z, 0f,
                down.X, down.Y, down.Z, 0f,
                side.X, side.Y, side.Z, 0f,
                0f, 0f, 0f, 1f), length);
        }

        /// <summary>
        /// Runs the commands due in the next <paramref name="frames"/> 60 Hz frames (on the routines' clock, <see cref="ClockSpeed"/>)
        /// and advances the generators, each in its own actor's model space (<paramref name="actorFrame"/> /
        /// <paramref name="targetFrame"/> carry the camera there) or the camera's (<paramref name="cameraFrame"/>, for
        /// camera-following generators).
        /// </summary>
        public void Update(float frames, in ZoneParticleFrame actorFrame, in ZoneParticleFrame targetFrame, in ZoneParticleFrame cameraFrame)
        {
            Age += frames;
            Player.Advance(frames * ClockSpeed);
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
    /// stops), a summoned pet's or Trust's appearance and departure (its model's <c>spop</c> when first seen with the
    /// PetNewFlag, its <c>sdep</c> when the PetKillFlag comes; <see cref="StartPetRoutine"/>), and a melee or ranged hit's
    /// sparks when a reaction lands on the entity (#699, <see cref="StepReaction"/>).
    /// </summary>
    public sealed class ActionEffectTracker
    {
        /// <summary>An action first seen this far into its routine (the entity came into view) shows no effects.</summary>
        public const float MaxLateStartTicks = 15f;

        /// <summary>
        /// The routine a summoned Trust or pet runs as it appears (Trust model 3000: op 0x19, spell animation 921; the avatars:
        /// Carbuncle, model 16, 600; Garuda, 21, 605; Shiva, 22, 606; #889).
        /// </summary>
        public const string SummonedRoutine = "spop";

        /// <summary>
        /// The routine a pet or Trust runs as it leaves (Trust model 3000: op 0x19, spell animation 922, whose file 3722 plays
        /// sound 16163, #793; the avatars: Carbuncle 608, Garuda 613, Shiva 614, #889). A pet's starts with the PetKillFlag
        /// (<see cref="WorldEntity.IsPetDeparting"/>); a Trust's sounds start with the server's S2C 0x038 <c>kesu</c> on it
        /// (<see cref="Animation.SchedulerPlayback.TrustDepartureStarted"/>, <c>GameAudioService</c>).
        /// </summary>
        public const string DepartedRoutine = "sdep";

        /// <summary>
        /// A pet or Trust first drawn more than this long after its spawn flag arrived (#377: the viewport switched to a
        /// character who saw it appear while not on screen, or it came into view later) shows no appearance, and one whose
        /// departure flag is older shows no departure. Covers its model's first load. GordianXI's limit (provisional).
        /// </summary>
        public const double MaxPetEffectDelaySeconds = 3.0;

        /// <summary>
        /// How long after a just-summoned pet or Trust is first drawn its appearance starts (until then it is hidden, its name
        /// plate shown), and how long after its PetKillFlag its departure starts. Retail starts both later than GordianXI did
        /// without it: filmed on LandSandBoat (West Sarutabaruta, 2026-12-07, times from the action's S2C 0x028 finish, which
        /// arrives with the pet's spawn; retail from a posed camera, GordianXI from the summoner's), Carbuncle's disc shows at
        /// +0.6 s against +0.5, its pillar at +1.36 against +0.9 and its body at +1.6 against +1.24; Ifrit's and Garuda's discs
        /// and pillars come about 0.5 s later than GordianXI's, and an earlier check found retail draws a Trust about 0.4 s
        /// later (#793). On Release (the flag at +0.33-0.41) retail's Garuda curls into its orb at +1.27 against +0.75 and is
        /// gone at +3.0 against +2.5, Carbuncle gone at +4.5 against +4.2. Retail's name plate shows from +0.25-0.5. What retail
        /// waits for is not known (the pet's next update comes at +0.36-0.44 s; its model load is another candidate): fitted
        /// (PROVISIONAL). With it, Carbuncle's pillar shows at +1.25, its body at +1.5 and its leap at +1.75-2.25 (retail
        /// +1.86-2.36), Garuda's orb at +1.25.
        /// </summary>
        public const double PetRoutineDelaySeconds = 0.4;

        /// <summary>
        /// How long a summoned pet's hide outlasts <see cref="PetRoutineDelaySeconds"/>, so that no frame draws it between the
        /// hide's end and the step that schedules its presentation; that presentation's later colour commands take over.
        /// </summary>
        public const double HideOverlapSeconds = 0.25;

        /// <summary>Whether a pet or Trust's spawn is recent enough for its appearance to play (see <see cref="MaxPetEffectDelaySeconds"/>).</summary>
        public static bool IsFreshSpawn(WorldEntity entity, long now)
        {
            ArgumentNullException.ThrowIfNull(entity);
            return entity.IsPetSpawning && IsRecent(entity.PetSpawnTimestamp, now);
        }

        /// <summary>Whether a pet's departure is recent enough to play (see <see cref="MaxPetEffectDelaySeconds"/>).</summary>
        public static bool IsFreshDeparture(WorldEntity entity, long now)
        {
            ArgumentNullException.ThrowIfNull(entity);
            return entity.IsPetDeparting && IsRecent(entity.PetDepartureTimestamp, now);
        }

        private static bool IsRecent(long timestamp, long now) =>
            timestamp != 0 && (now - timestamp) / (double)System.Diagnostics.Stopwatch.Frequency <= MaxPetEffectDelaySeconds;

        private readonly Func<int, ActionAsset?>? _spellEffects;
        private readonly Func<double> _clock;

        /// <param name="spellEffects">
        /// The presentation of a spell animation an op 0x19 plays (<see cref="ActionMotionLibrary.ResolveSpellEffect"/>), for
        /// the colour and body of a pet's appearance and departure (<see cref="StartPetRoutine"/>); null for none.
        /// </param>
        /// <param name="clock">Seconds on the colour tracks' clock; <see cref="ActorColorTrack.Now"/> by default.</param>
        public ActionEffectTracker(Func<int, ActionAsset?>? spellEffects = null, Func<double>? clock = null)
        {
            _spellEffects = spellEffects;
            _clock = clock ?? (() => ActorColorTrack.Now);
        }

        private sealed class Tracked
        {
            public int Serial;
            public IReadOnlyList<RoutineEffectCue> Cues = Array.Empty<RoutineEffectCue>();
            public int Next;
            public uint TargetId;
            public int ReactionSerial;
            public long DepartureTimestamp;

            /// <summary>The appearance or departure waiting to start (<see cref="PetRoutineDelaySeconds"/>), or null.</summary>
            public string? PetRoutine;

            /// <summary>When <see cref="PetRoutine"/> starts (<see cref="ActorColorTrack.Now"/> seconds).</summary>
            public double PetRoutineDue;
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
            // An entity is first seen once its model is there: a Trust's model loads a few frames after its spawn, and seen
            // before, it never played its appearance (#793).
            if (!known && model == null) return;
            var tracked = found ?? new Tracked { Serial = animation.ActionSerial, ReactionSerial = animation.ReactionSerial };
            if (known && animation.ReactionSerial != tracked.ReactionSerial) StepReaction(entity, lookup, hits, into);
            tracked.ReactionSerial = animation.ReactionSerial;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double seconds = _clock();
            if (!known)
            {
                _entities[id] = tracked;
                if (model != null && IsFreshSpawn(entity, now) && model.GetRoutineEffects(SummonedRoutine).Count > 0)
                {
                    // Hidden, but for its name, until its appearance starts. The hide outlasts the due time: the renderer samples
                    // the colour before the frame's step schedules the presentation, whose own tick-0 colour then takes over.
                    tracked.PetRoutine = SummonedRoutine;
                    tracked.PetRoutineDue = seconds + PetRoutineDelaySeconds;
                    entity.ActorColor.Hide(seconds, tracked.PetRoutineDue + HideOverlapSeconds);
                }
            }
            if (entity.PetDepartureTimestamp != tracked.DepartureTimestamp)
            {
                tracked.DepartureTimestamp = entity.PetDepartureTimestamp;
                if (model != null && IsFreshDeparture(entity, now))
                {
                    tracked.PetRoutine = DepartedRoutine;
                    tracked.PetRoutineDue = seconds + PetRoutineDelaySeconds;
                }
            }
            if (tracked.PetRoutine is { } petRoutine && seconds >= tracked.PetRoutineDue && model != null)
            {
                tracked.PetRoutine = null;
                StartPetRoutine(entity, model, petRoutine, seconds, into);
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
                // A pet's presentation on its body brings none: its effects came with its spop or sdep (StartPetRoutine).
                tracked.Cues = request is { IsPetPresentation: true } ? Array.Empty<RoutineEffectCue>() : CuesOf(model, routine, request);
                tracked.Next = 0;
                if (request is { IsPetPresentation: false, Asset.Effects: not null }) into.Add(new ActionEffectEvent(ActionEffectEventKind.Presentation, id, tracked.TargetId, Request: request));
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
        /// A pet's or Trust's appearance (<see cref="SummonedRoutine"/>) or departure (<see cref="DepartedRoutine"/>): its
        /// model routine's effects start at once (the spell effects of its op 0x19, the model's own routines a spirit links),
        /// and each op 0x19 presentation does more than its particles (#889): its colour commands go on the pet's colour track,
        /// as the level change effects' do (<see cref="Animation.LevelChangeEffectController"/>), and its clips, stored in the
        /// presentation file on the pet's own skeleton, play on the pet's body (<see cref="ActionRequest.IsPetPresentation"/>).
        /// Carbuncle's appearance (spell animation 600, file 3400) hides it with 0x29 to alpha 0 at tick 0, brings it in white
        /// at tick 54 and back to its own colour by tick 150 while its clip <c>pp00</c> (ticks 50-230) leaps it out of the
        /// pillar; Garuda's (605, file 3405) fades her in white over ticks 30-90 as <c>pp00</c> brings her down; Carbuncle's
        /// departure (608, file 3408) rises with <c>gh00</c> and <c>gh10</c> and fades to alpha 0 by tick 178. A Trust's
        /// (921 / 922, files 3721 / 3722) only fade it in and out: they have no clip. Read from the retail DATs, 2026-12-07.
        /// </summary>
        private void StartPetRoutine(WorldEntity entity, EntityModel model, string routine, double now, List<ActionEffectEvent> into)
        {
            uint id = entity.ServerId;
            foreach (var cue in model.GetRoutineEffects(routine))
            {
                Emit(id, id, cue, into, null);
                if (cue.IsSpellEffect && _spellEffects?.Invoke(cue.SpellAnimation) is { } presentation)
                {
                    StartPresentationOnPet(entity, presentation, now + cue.Tick / ActorColorTrack.FramesPerSecond);
                }
            }
        }

        /// <summary>Puts <paramref name="presentation"/>'s colour commands on <paramref name="pet"/> from <paramref name="startSeconds"/> and queues its clips on its body.</summary>
        private static void StartPresentationOnPet(WorldEntity pet, ActionAsset presentation, double startSeconds)
        {
            bool colour = presentation.ScheduleColour(pet.ActorColor, startSeconds);
            if (presentation.Motion != null)
            {
                pet.Animation.EnqueueAction(new ActionRequest
                {
                    ActorId = pet.ServerId,
                    Category = ActionCategory.MagicFinish,
                    Motion = ActionMotion.None,
                    Asset = presentation,
                    TargetId = pet.ServerId,
                    IsPetPresentation = true,
                    ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
                });
            }
            GordianLog.Debug(LogCategories.Anim, $"Pet presentation {presentation} on {pet.ServerId:X8}: colour {(colour ? "scheduled" : "none")}, body {(presentation.Motion != null ? "queued" : "none")}.");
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
        /// (<see cref="EventMotionBank.GetEffectsOnModel"/>, on the faster clock of an action on several targets, #773), else
        /// the model's own routine of that name; none for an event gesture from a motion bank. No retail presentation reaches
        /// one of these from its per-target block, so they play once; the block's passes come from the effect players.
        /// </summary>
        public static IReadOnlyList<RoutineEffectCue> CuesOf(EntityModel model, MotionRoutine routine, ActionRequest? request)
        {
            if (request != null && ReferenceEquals(request.PresentationOn(model), routine))
            {
                return request.PresentationEffectsOn(model);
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

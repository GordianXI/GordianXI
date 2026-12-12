// src/Gordian.Engine/Graphics/ActorEffects.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// One actor's running copy of its model's effects: an emitter per layer, the auto-running (idle) generators emitting
    /// from spawn, the rest waiting for <see cref="Play"/>. Particles are simulated in the actor's model space (raw DAT
    /// axes, Y down, around the actor's feet); the renderer places them with the actor's transform, offset to the joint
    /// reference each generator attaches to (<see cref="GetJointReference"/>).
    /// Attachment semantics referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
    /// ui/js/particle/runtime.js attachment source and ui/js/renderer.js getActorAttachPosition).
    /// </summary>
    public sealed class ActorEffectInstance
    {
        private readonly Dictionary<ZoneEmitterTemplate, ZoneParticleEmitter> _byTemplate = new(ReferenceEqualityComparer.Instance);
        private readonly List<(WeatherSkyLayer Layer, ZoneParticleEmitter Emitter)> _emitters = new();
        private readonly Dictionary<ZoneEmitterTemplate, ZoneEmitterTemplate> _parentOf = new(ReferenceEqualityComparer.Instance);

        public ActorEffectInstance(ActorEffectSet effects, int seed = 0)
        {
            Effects = effects ?? throw new ArgumentNullException(nameof(effects));
            for (int i = 0; i < effects.Layers.Count; i++)
            {
                var layer = effects.Layers[i];
                var emitter = new ZoneParticleEmitter(layer.Emitter!, seed + i);
                // A state-driven model's state effects wait for their routine (#257).
                if (effects.StateTriggered.Contains(emitter.Template)) emitter.StartsOnTrigger = true;
                _emitters.Add((layer, emitter));
                _byTemplate[emitter.Template] = emitter;
            }
            foreach (var (_, emitter) in _emitters)
            {
                emitter.ChildResolver = template => _byTemplate.TryGetValue(template, out var child) ? child : null;
                foreach (var child in emitter.Template.Children.Values)
                {
                    if (!ReferenceEquals(child, emitter.Template)) _parentOf.TryAdd(child, emitter.Template);
                }
            }
            // A state-driven model appears in its idle state: the routines its ids0 links (the campfire's flames, #425).
            foreach (string link in effects.IdleStateLinks) Play(link);
            // A worn weapon's equip routines (the Afterglow, #8): the repeating ones replay at their own length.
            PlayStarts(effects.EquippedRoutines);
        }

        /// <summary>
        /// Plays each routine of <paramref name="starts"/> at its start frame; a repeating one replays at its own length until
        /// <see cref="Stop"/>. Returns whether any of them is a routine of the model.
        /// </summary>
        private bool PlayStarts(IReadOnlyList<EffectRoutineStart> starts, int delayFrames = 0)
        {
            bool played = false;
            foreach (var start in starts)
            {
                if (!Effects.Routines.TryGetValue(start.RoutineId, out var routine)) continue;
                PlayAt(routine, delayFrames + start.StartFrame);
                if (start.Repeats && routine.TotalFrames > 0) _loops.Add(new RoutineLoop(routine, delayFrames + start.StartFrame));
                played = true;
            }
            return played;
        }

        private sealed class RoutineLoop(WeatherRoutineVariant routine, float firstStart)
        {
            public WeatherRoutineVariant Routine { get; } = routine;

            /// <summary>Frames until the routine starts over.</summary>
            public float UntilNext { get; set; } = firstStart + routine.TotalFrames;
        }

        private readonly List<RoutineLoop> _loops = new();

        /// <summary>Whether <see cref="Stop"/> has ended the instance's emission; it is dropped once its particles are gone.</summary>
        public bool IsStopping { get; private set; }

        /// <summary>Whether any emitter still has live particles.</summary>
        public bool HasParticles
        {
            get
            {
                foreach (var (_, emitter) in _emitters)
                {
                    if (emitter.Particles.Count > 0) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Ends every loop and every emitter's emission; live particles finish their lives. A weapon taken off plays its
        /// <c>!kl?</c>, which stops its generators with op 0x2D the same way. An idle generator (auto-running from spawn) is
        /// held too, or it would emit on and the instance never empty (#813: Indi- aura model 1920's <c>tb01</c>, which no
        /// routine starts).
        /// </summary>
        public void Stop()
        {
            IsStopping = true;
            _loops.Clear();
            foreach (var (_, emitter) in _emitters)
            {
                if (emitter.Template.Definition.AutoRun) emitter.StartsOnTrigger = true;
                emitter.StopEmitting();
            }
        }

        public ActorEffectSet Effects { get; }

        public IReadOnlyList<(WeatherSkyLayer Layer, ZoneParticleEmitter Emitter)> Emitters => _emitters;

        /// <summary>
        /// The generator whose attachment places <paramref name="template"/>'s particles: its own for a generator a routine
        /// spawns, its parent's (up the chain) for a child-only one. A child particle is born at its parent particle's
        /// position (0x45) or its own base, in the space of the generator that emitted the parent, whatever attach its own
        /// header names. Retail level up (<c>ROM/13/35</c>): the text <c>g000</c> rides joint reference 1 and its trail
        /// child <c>g004</c> names no attach, so placing the child by its own (the model origin) drew a second "Level Up !!"
        /// at the feet (#581 round 2). Child placement referenced from xi-model-viewer
        /// (https://github.com/vekien/xi-model-viewer, ui/js/particle/runtime.js: a child takes its creator's associated
        /// position, <c>useParentAssociatedPositionOnly</c>).
        /// </summary>
        public ParticleGeneratorDefinition PlacementOf(ZoneEmitterTemplate template) => PlacingTemplate(template).Definition;

        /// <summary>The template <see cref="PlacementOf"/> reads: <paramref name="template"/>, or its parent up the chain for a child-only one.</summary>
        private ZoneEmitterTemplate PlacingTemplate(ZoneEmitterTemplate template)
        {
            ArgumentNullException.ThrowIfNull(template);
            var current = template;
            for (int depth = 0; depth < 8 && current.ChildOnly && _parentOf.TryGetValue(current, out var parent); depth++) current = parent;
            return current;
        }

        /// <summary>The actor each target-side generator a routine started toward one rides (#750).</summary>
        private readonly Dictionary<ZoneEmitterTemplate, uint> _targetOf = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The actor <paramref name="template"/>'s particles ride instead of this one (server id), or 0 for this actor: a
        /// target-side generator (<see cref="ActionEffectPlayer.IsTargetSide"/>, by its placement, <see cref="PlacementOf"/>)
        /// that the last routine to start it played toward a target. The Home Point's <c>bind</c>, played toward the player
        /// who sets it (#750), starts <c>pou1</c> on the crystal and <c>tub0</c> / <c>pou0</c> / <c>sil2</c>
        /// (<c>TargetActor</c>) on the player. The idle ones (auto-running from spawn, which 32 models have on the target
        /// side, e.g. model 1916's <c>yr01</c>, also started by its <c>eff0</c>) and those started without a target stay on
        /// the actor. A generator started again toward another actor (or none) takes its live particles there too: one
        /// emitter holds them all.
        /// </summary>
        public uint TargetOf(ZoneEmitterTemplate template) => _targetOf.TryGetValue(PlacingTemplate(template), out uint target) ? target : 0;

        /// <summary>Adds the actors the target-side generators ride (<see cref="TargetOf"/>) to <paramref name="into"/>.</summary>
        public void CollectTargets(ISet<uint> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            foreach (uint target in _targetOf.Values) into.Add(target);
        }

        /// <summary>
        /// Plays one of the model's routines on the actor toward <paramref name="targetId"/> (starts its generators at their
        /// routine times; 0 = no target). Returns false when the model has no routine of that name.
        /// </summary>
        public bool Play(string routineId, uint targetId = 0)
        {
            if (string.IsNullOrEmpty(routineId) || !Effects.Routines.TryGetValue(routineId, out var routine)) return false;
            PlayAt(routine, 0, targetId: targetId);
            return true;
        }

        /// <summary>
        /// Plays routine <paramref name="routineId"/> and every routine it starts (<see cref="ActorEffectSet.RoutineChain"/>), each
        /// at its start frame, all their generators included: a geomancy model's bubble, <c>star</c>, which starts <c>eff0</c>
        /// 70 frames in (#813). A repeating start replays at its own length, as an equipped weapon's loop does. The chain's
        /// auto-running generators wait for it to start them and then emit until <see cref="Stop"/>, as a state-driven model's
        /// state generators do (<see cref="ZoneParticleEmitter.StartsOnTrigger"/>, #257): <c>eff0</c> plays the bubble's burst
        /// once (every generator of model 1922 has a finite life) and starts the six auto-running ones that keep it up (the
        /// light shafts <c>sen8</c> / <c>sen9</c>, the sparkles <c>pk01</c>, the glow <c>gl01</c>, the arcs <c>yr01</c> /
        /// <c>yr02</c>), which the model's <c>stop</c> stops with op 0x2D (read 2026-12-04). Call it on a new instance, before
        /// its first <see cref="Update"/>. <paramref name="delayFrames"/> holds the whole chain back that many 60 Hz effect
        /// frames (an Indi- aura's, <see cref="GeomancyModels.IndiAuraStartDelayFrames"/>, #939). Returns false when the
        /// chain spawns nothing.
        /// </summary>
        public bool PlayChain(string routineId, int delayFrames = 0)
        {
            var chain = Effects.RoutineChain(routineId);
            foreach (var start in chain)
            {
                if (!Effects.Routines.TryGetValue(start.RoutineId, out var routine)) continue;
                foreach (var spawn in routine.Spawns)
                {
                    if (spawn.Template.Definition.AutoRun && _byTemplate.TryGetValue(spawn.Template, out var emitter)) emitter.StartsOnTrigger = true;
                }
            }
            return PlayStarts(chain, delayFrames);
        }

        /// <summary>
        /// Plays one of the model's routines that a motion routine reaches (<c>ActionEffectTracker</c>: the casket's opening
        /// glow <c>ef00</c>, #710 round 5), starting only the generators that end by themselves. A state-driven model's state
        /// generators (<see cref="ZoneParticleEmitter.StartsOnTrigger"/>) emit until a routine kills them, and a generator
        /// whose particles never expire keeps each start's particles; the routines that kill or stop them (ops 0x1E / 0x2D:
        /// model 1796's <c>rkil</c> after <c>sp00</c> starts <c>rlop</c>, Synthesis Focuser II's <c>bsof</c> after
        /// <c>sp01</c> starts <c>bson</c>, model 1056's <c>pstp</c> after <c>ini1</c> starts <c>pstr</c>) start nothing and
        /// are not played on actors, so those generators are left out. <paramref name="targetId"/> as for <see cref="Play"/>.
        /// Returns false when the model has no routine of that name.
        /// </summary>
        public bool PlayEnding(string routineId, uint targetId = 0)
        {
            if (string.IsNullOrEmpty(routineId) || !Effects.Routines.TryGetValue(routineId, out var routine)) return false;
            PlayAt(routine, 0, endingOnly: true, targetId);
            return true;
        }

        /// <summary>
        /// Plays routine <paramref name="routineId"/> as <paramref name="request"/> asks (an S2C 0x038's or an event 0x2C's
        /// routine, or one the shared routine of its name links): toward its target, and for an event's only the generators
        /// that end by themselves (<see cref="ActorEffectRequest.FromEvent"/>, <see cref="PlayEnding"/>). Returns false when
        /// the model has no routine of that name.
        /// </summary>
        public bool Play(ActorEffectRequest request, string routineId)
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.FromEvent ? PlayEnding(routineId, request.TargetServerId) : Play(routineId, request.TargetServerId);
        }

        private void PlayAt(WeatherRoutineVariant routine, int delayFrames, bool endingOnly = false, uint targetId = 0)
        {
            foreach (var spawn in routine.Spawns)
            {
                if (!_byTemplate.TryGetValue(spawn.Template, out var emitter)) continue;
                if (endingOnly && (emitter.StartsOnTrigger || emitter.LivesForever)) continue;
                emitter.Trigger(delayFrames + spawn.StartFrame, spawn.Duration);
                // An idle generator (auto-running from spawn) stays on the actor whatever starts it: models 1916-1919's eff0
                // starts their idle target-side yr01 / gl01 / sen8.
                bool idle = spawn.Template.Definition.AutoRun && !emitter.StartsOnTrigger;
                if (targetId != 0 && !idle && ActionEffectPlayer.IsTargetSide(PlacementOf(spawn.Template))) _targetOf[spawn.Template] = targetId;
                else _targetOf.Remove(spawn.Template);
            }
        }

        /// <summary>
        /// Advances every emitter by <paramref name="frames"/> 60 Hz effect frames. <paramref name="frame"/> carries the
        /// camera in the actor's model space; the generators that ride another actor (<see cref="TargetOf"/>) advance in
        /// its model space, from <paramref name="targetFrames"/> by server id, or in the actor's when it has none there
        /// (the target is not drawn).
        /// </summary>
        public void Update(float frames, in ZoneParticleFrame frame, IReadOnlyDictionary<uint, ZoneParticleFrame>? targetFrames = null)
        {
            foreach (var loop in _loops)
            {
                loop.UntilNext -= frames;
                while (loop.UntilNext <= 0f)
                {
                    // Started where it fell in this step, so the cycle keeps its length.
                    PlayAt(loop.Routine, Math.Max(0, (int)MathF.Round(loop.UntilNext + frames)));
                    loop.UntilNext += loop.Routine.TotalFrames;
                }
            }
            foreach (var (_, emitter) in _emitters)
            {
                uint target = targetFrames == null ? 0 : TargetOf(emitter.Template);
                if (target != 0 && targetFrames!.TryGetValue(target, out var targetFrame)) emitter.Update(frames, targetFrame);
                else emitter.Update(frames, frame);
            }
        }

        /// <summary>
        /// The skeleton joint reference a generator attaches to: the source reference (attach bits 4-9) for source-side
        /// attach types, the target reference (bits 10-15) for target-side ones, on the actor they ride
        /// (<see cref="TargetOf"/>). An action's effects (<see cref="ActionEffectPlayer"/>) place target-side ones on the
        /// action's target, the weapon skills' included (#731). A target-side generator whose target reference is 0 takes its
        /// source reference when its routine is played <paramref name="towardTarget"/> (PROVISIONAL, #750): the Home Point's
        /// <c>pou0</c> (<c>TargetActor</c>, bits 4-9 = 21, bits 10-15 = 0), played toward the player who sets it, glows at the
        /// player's chest in retail, not at the feet, and Protectra's crystal (file 2927) forms around the body centre.
        /// Played toward no target (a model's own routine, <see cref="TargetOf"/> 0), it keeps its target reference, 0
        /// included (#825): a luopan's orb and rings (<c>mh01</c>-<c>mh0b</c> of models 2850-2865: <c>TargetActor</c>, source
        /// reference 43, target reference 0, based 1 yalm up) sit 1 yalm up in retail, on reference 0; reference 43, 1.8 up the
        /// luopan's skeleton, put them 2.35 up. A source reference of <see cref="NoFallbackSourceReference"/> never stands in
        /// (#827). Evidence and counts: docs/rendering/particles.md (*A target-side generator with no target reference*,
        /// *Geomancy bubbles*).
        /// <b>Beyond xi-model-viewer.</b>
        /// </summary>
        public static int GetJointReference(ParticleGeneratorDefinition generator, bool towardTarget = true) => generator.AttachType switch
        {
            var attach when attach.RidesTarget()
                => generator.AttachedJoint1 != 0 || !towardTarget || generator.AttachedJoint0 == NoFallbackSourceReference
                    ? generator.AttachedJoint1
                    : generator.AttachedJoint0,
            _ => generator.AttachedJoint0
        };

        /// <summary>
        /// The source reference a target-side generator with target reference 0 does not take in its place (#827,
        /// PROVISIONAL). The Indi- and Geo- spells' cast effect (file 3661, Indi-Regen and Geo-Regen: the crossing arcs
        /// <c>rrg1</c> / <c>rrg3</c> and the glows, 43 in bits 4-9, based 1 yalm up) sits on the caster's reference 0 in
        /// retail; reference 43 (0.65 up a Tarutaru) drew the arcs 0.65 yalm too high (<c>ffxi rig</c>, a Tarutaru geomancer
        /// in West Sarutabaruta, 2026-12-06 and 2026-12-08). The luopan's orb and rings (#825) carry the same pair. 319
        /// generators in 47 of the presentation files 2800-5199 and the weapon skill banks carry it; the fall-back retail
        /// shows (Protectra, the Home Point) is reference 21, and the other references (10, 42, 6, 25...) are unchecked.
        /// </summary>
        public const int NoFallbackSourceReference = 43;
    }
}

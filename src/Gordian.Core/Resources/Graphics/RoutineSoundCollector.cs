// src/Gordian.Core/Resources/Graphics/RoutineSoundCollector.cs
using System;
using System.Collections.Generic;
using System.Text;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// The sounds of an actor's motion routines (#41: combat and action sounds). Retail keeps them in the routines
    /// themselves, so they play with the motion: a monster's swing <c>ati0</c> plays its <c>skaz</c> whoosh, its
    /// <c>atk0</c> links the cry <c>vatk</c> (a random pick between four cries and six silent entries), and a hit's
    /// reaction <c>damg</c> runs <c>chit</c> on the attacker (op 0x09: a monster's own <c>shit</c>; a character's
    /// <c>chit</c> in its base motion DAT links its weapon's <c>se h</c>, the weapon DAT's hit sound) plus the target's
    /// own <c>sdam</c> and cry <c>vdam</c>; <c>dead</c> links the death cry <c>vded</c>; a character's swing links its
    /// weapon's <c>skaz</c>, and the draw / sheathe its <c>sotr</c> / <c>sinr</c>.
    /// <para>Ops from xi-tools (docs/fx/effect_system.md: 0x0A / 0x0B / 0x4A / 0x53 / 0x60 sound effect, 0x03 / 0x3B /
    /// 0x57 / 0x3C linked routine, 0x09 linked routine on the target, 0x3D / 0x3E random child); the routine chains above
    /// were read from the retail data (monster model 10, Hume male base motion <c>ROM/27/82</c> and battle pack
    /// <c>ROM/32/13</c>, main weapon DATs 8393-8404). <b>Beyond xi-tools:</b> 0x50 as the silent member of a random
    /// choice, and a sound pointer resolving by name within the routine's own DAT.</para>
    /// </summary>
    public static class RoutineSoundCollector
    {
        /// <summary>Links followed at most this deep.</summary>
        public const int MaxLinkDepth = 4;

        private const byte OpLink = 0x03;
        private const byte OpLinkTarget = 0x09;
        private const byte OpLinkWait = 0x3B;
        private const byte OpLinkActorWait = 0x3C;
        private const byte OpRandomOpen = 0x3D;
        private const byte OpRandomClose = 0x3E;
        private const byte OpEmptyChoice = 0x50;
        private const byte OpLinkActor = 0x57;
        private const byte OpSpawnGenerator = 0x02;
        private const byte OpKillGenerator = RoutineSoundCue.KillGeneratorOp;

        /// <summary>Whether an op runs the actor's <c>lc&lt;NN&gt;</c> / <c>ls&lt;NN&gt;</c> (<see cref="MotionRoutineDecoder.RangedRoutineName"/>).</summary>
        internal static bool IsRangedOp(byte op) => op is MotionRoutineDecoder.OpRangedStart or MotionRoutineDecoder.OpRangedFinish;

        /// <summary>Whether an op is a sound command.</summary>
        public static bool IsSoundOp(byte op) => op is 0x0A or 0x0B or 0x4A or 0x53 or 0x60;

        private static bool IsLinkOp(byte op) => op is OpLink or OpLinkWait or OpLinkActor or OpLinkActorWait;

        /// <summary>
        /// Records one command if it matters for sound (called by <see cref="MotionRoutineDecoder.Decode"/> for each
        /// command; <paramref name="group"/> / <paramref name="groups"/> track the random choice the command is in;
        /// <paramref name="targetStep"/> is its per-target step, <see cref="MotionRoutineDecoder.TargetSteps"/>).
        /// </summary>
        internal static void ReadCommand(byte op, ReadOnlySpan<byte> command, int start, List<RoutineSoundCommand> into, ref int group, ref int groups,
            int targetStep = 0)
        {
            switch (op)
            {
                case OpRandomOpen:
                    group = groups++;
                    return;
                case OpRandomClose:
                    group = -1;
                    return;
                case OpEmptyChoice when group >= 0:
                    into.Add(new RoutineSoundCommand(op, start, string.Empty, 0, group, TargetStepTicks: targetStep));
                    return;
            }

            if (IsRangedOp(op))
            {
                into.Add(new RoutineSoundCommand(op, start, string.Empty, 0, group, MotionRoutineDecoder.ReadRangedKind(command), TargetStepTicks: targetStep));
                return;
            }

            // Generator spawns and kills are kept until ResolveSoundIds knows which generators play a sound (#805).
            if ((IsSoundOp(op) || IsLinkOp(op) || op is OpLinkTarget or OpSpawnGenerator or OpKillGenerator) && command.Length >= 12)
            {
                string name = ReadName(command.Slice(8, 4));
                if (name.Length > 0)
                {
                    into.Add(new RoutineSoundCommand(op, start, name, 0, group, TargetStepTicks: targetStep));
                }
            }
        }

        /// <summary>
        /// Resolves the sound pointer names of a DAT's routines against that DAT's Section 0x3D pointers
        /// (<paramref name="pointers"/>: name to sound id), and its generator spawns (op 0x02) and kills (0x1E) against its
        /// sound generators (<paramref name="audioGenerators"/>: generator name to the name of the sound pointer it links,
        /// #805): a spawn of one plays that pointer's sound, from this DAT or, when the pointer is not here, from the shared
        /// <c>ROM/0/0</c> (<see cref="RoutineSoundCommand.Pointer"/>); a spawn or kill of any other generator is dropped, as it
        /// plays no sound. Returns the routine itself when nothing changes.
        /// </summary>
        public static RawMotionRoutine ResolveSoundIds(RawMotionRoutine routine, IReadOnlyDictionary<string, int> pointers,
            IReadOnlyDictionary<string, string>? audioGenerators = null)
        {
            ArgumentNullException.ThrowIfNull(routine);
            ArgumentNullException.ThrowIfNull(pointers);
            if (routine.SoundCommands.Count == 0)
            {
                return routine;
            }

            var resolved = new List<RoutineSoundCommand>(routine.SoundCommands.Count);
            bool changed = false;
            foreach (RoutineSoundCommand original in routine.SoundCommands)
            {
                RoutineSoundCommand command = original;
                if (command.Op is OpSpawnGenerator or OpKillGenerator)
                {
                    if (audioGenerators == null || !audioGenerators.TryGetValue(command.Name, out string? pointer))
                    {
                        changed = true;
                        continue;
                    }

                    if (command.Op == OpSpawnGenerator)
                    {
                        command = pointers.TryGetValue(pointer, out int own) ? command with { SoundId = own } : command with { Pointer = pointer };
                        changed = true;
                    }
                }
                else if (IsSoundOp(command.Op) && command.SoundId == 0 && pointers.TryGetValue(command.Name, out int id))
                {
                    command = command with { SoundId = id };
                    changed = true;
                }

                resolved.Add(command);
            }

            return changed
                ? routine with { SoundCommands = resolved }
                : routine;
        }

        /// <summary>
        /// Flattens the sounds of routine <paramref name="name"/>, following its links into <paramref name="routines"/>
        /// (a blocking link, 0x3B / 0x3C, pushes the rest back by the child's length, as for the clips). Sorted by tick.
        /// Empty when the routine is unknown or plays no sound. A sound reached from a per-target block carries the block's
        /// step (<see cref="RoutineSoundCue.TargetStepTicks"/>, <see cref="MotionRoutineDecoder.TargetSteps"/>, #773).
        /// </summary>
        /// <param name="routines">The actor's routines by name.</param>
        /// <param name="name">The routine.</param>
        /// <param name="offHand">An off-hand action: links follow <see cref="OffHandRoutine"/> where the sub weapon has one.</param>
        /// <param name="rangeType">
        /// The ranged slot's RangeType (-1 for none): ops 0x76 / 0x77 run the <c>lc</c> / <c>ls</c> routine it and their kind
        /// pick (<see cref="MotionRoutineDecoder.RangedRoutineName"/>: a song's singing <c>lc00</c>, geomancy's <c>lc10</c>, #804).
        /// </param>
        public static IReadOnlyList<RoutineSoundCue> Collect(IReadOnlyDictionary<string, RawMotionRoutine> routines, string name, bool offHand = false,
            int rangeType = -1)
        {
            ArgumentNullException.ThrowIfNull(routines);
            if (string.IsNullOrEmpty(name) || !routines.TryGetValue(name, out RawMotionRoutine? root))
            {
                return Array.Empty<RoutineSoundCue>();
            }

            var cues = new List<RoutineSoundCue>();
            Walk(root, 0, 0, 0);
            if (cues.Count == 0)
            {
                return Array.Empty<RoutineSoundCue>();
            }

            cues.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            return DropTargetSoundVariants(cues);

            RawMotionRoutine? Resolve(string link) => ResolveLink(routines, link, offHand);

            // targetStep: the per-target step of the block the link reaching this routine was in (an outer block's wins), or 0.
            void Walk(RawMotionRoutine routine, int baseTick, int depth, int targetStep)
            {
                int shift = 0;
                var groups = new SortedDictionary<int, (int Tick, byte Op, List<int> Choices, int Step)>();
                foreach (RoutineSoundCommand command in routine.SoundCommands)
                {
                    int at = baseTick + command.StartTick + shift;
                    int step = targetStep != 0 ? targetStep : command.TargetStepTicks;
                    if (command.ChoiceGroup >= 0)
                    {
                        if (!groups.TryGetValue(command.ChoiceGroup, out var group))
                        {
                            group = (at, (byte)0, new List<int>(), step);
                        }

                        // A member that is not a resolved sound (0x50, a link, an unknown pointer) is a silent pick.
                        group.Choices.Add(IsSoundOp(command.Op) ? command.SoundId : 0);
                        if (group.Op == 0 && IsSoundOp(command.Op))
                        {
                            group.Op = command.Op;
                        }

                        groups[command.ChoiceGroup] = group;
                        continue;
                    }

                    if (IsSoundOp(command.Op))
                    {
                        if (command.SoundId > 0)
                        {
                            cues.Add(new RoutineSoundCue(at, new[] { command.SoundId }, command.Op, TargetStepTicks: step));
                        }
                    }
                    else if (command.Op == OpLinkTarget)
                    {
                        cues.Add(new RoutineSoundCue(at, Array.Empty<int>(), command.Op, command.Name, TargetStepTicks: step));
                    }
                    else if (command.Op == OpSpawnGenerator && (command.SoundId > 0 || command.Pointer.Length > 0))
                    {
                        // A sound generator of the actor's (#805: the face's singing voice vsng, the race base's flute sefl).
                        cues.Add(new RoutineSoundCue(at, command.SoundId > 0 ? new[] { command.SoundId } : Array.Empty<int>(), command.Op,
                            Generator: command.Name, SharedPointer: command.SoundId > 0 ? string.Empty : command.Pointer, TargetStepTicks: step));
                    }
                    else if (command.Op == OpKillGenerator)
                    {
                        cues.Add(new RoutineSoundCue(at, Array.Empty<int>(), command.Op, Generator: command.Name, TargetStepTicks: step));
                    }
                    else if (IsRangedOp(command.Op) && depth < MaxLinkDepth
                             && routines.TryGetValue(MotionRoutineDecoder.RangedRoutineName(command.Op == MotionRoutineDecoder.OpRangedFinish, command.RangedKind, rangeType), out var ranged))
                    {
                        Walk(ranged, at, depth + 1, step);
                    }
                    else if (IsLinkOp(command.Op) && depth < MaxLinkDepth && command.Name != routine.Name
                             && Resolve(command.Name) is { } child)
                    {
                        Walk(child, at, depth + 1, step);
                        if (command.Op is OpLinkWait or OpLinkActorWait)
                        {
                            shift += MotionRoutineDecoder.WaitTicks(child, routines);
                        }
                    }
                }

                foreach (var group in groups.Values)
                {
                    if (group.Choices.Exists(id => id > 0))
                    {
                        cues.Add(new RoutineSoundCue(group.Tick, group.Choices.ToArray(), group.Op, TargetStepTicks: group.Step));
                    }
                }
            }
        }

        /// <summary>
        /// The sounds routine <paramref name="name"/> of an effect file plays (a presentation DAT, or the shared
        /// <c>ROM/0/0</c>), through the routines it starts (0x03, one pass of 0x73, four deep), by tick: its sound
        /// generators (op 0x02, or the one an 0x3F swaps in, whose linked data is a sound pointer) and, with
        /// <paramref name="commands"/>, its sound commands (0x0A...). With <paramref name="holdSustained"/>, a sound from a
        /// routine that runs until stopped (<see cref="SceneRoutine.IsSustained"/>) is <see cref="RoutineSoundCue.Held"/>: the
        /// shared chant circles' sounds (#804), 25-second files the release's stop routine kills (<c>stwh</c>: op 0x1E on
        /// <c>gn2s</c>). The walk and the generator-to-sound reading are the cutscene scene files' (<c>EventPresentation</c>).
        /// </summary>
        /// <param name="resource">The effect file's routines.</param>
        /// <param name="name">The routine.</param>
        /// <param name="commands">
        /// Whether sound commands count: a presentation's come through its motion routines instead
        /// (<see cref="Gordian.Core.Animation.EventMotionBank.GetSoundsOnModel"/>).
        /// </param>
        /// <param name="holdSustained">
        /// Whether sustained routines' sounds are held: only the shared <c>ROM/0/0</c> routines' (<see cref="SharedRoutineSounds"/>).
        /// A presentation's own long routines are not chant circles (five monster TP moves run 612-795 frames), so their
        /// sounds play out.
        /// </param>
        /// <param name="actorWait">
        /// How long a waiting link (0x3C, <see cref="SceneCommand.Waits"/>) to the actor's routine of that name holds the rest
        /// of its routine back (a spell's <c>main</c> on the caster's release, #772: <c>EventMotionBank.ActorWaitOnModel</c>;
        /// <c>SceneEffectPlayer</c> does the same); null for none.
        /// </param>
        /// <remarks>
        /// A sound reached from a per-target block (<see cref="SceneCommand.TargetStepTicks"/>) carries the block's step
        /// (<see cref="RoutineSoundCue.TargetStepTicks"/>, #773).
        /// </remarks>
        public static IReadOnlyList<RoutineSoundCue> CollectScene(EventSceneResource resource, string name, bool commands, bool holdSustained = false,
            Func<string, int>? actorWait = null)
        {
            ArgumentNullException.ThrowIfNull(resource);
            if (string.IsNullOrEmpty(name) || !resource.TryGetRoutine(name, out var root)) return Array.Empty<RoutineSoundCue>();
            var cues = new List<RoutineSoundCue>();
            Walk(root, 0, 0, 0);
            if (cues.Count == 0) return Array.Empty<RoutineSoundCue>();
            cues.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            // The viewer variants of a target sound play once, as in the motion routines.
            return DropTargetSoundVariants(cues);

            // targetStep: the per-target step of the block the start reaching this routine was in (an outer block's wins), or 0.
            void Walk(SceneRoutine routine, int start, int depth, int targetStep)
            {
                bool held = holdSustained && routine.IsSustained;
                int shift = 0;
                foreach (var command in routine.Commands)
                {
                    int at = start + command.StartFrame + shift;
                    int step = targetStep != 0 ? targetStep : command.TargetStepTicks;
                    switch (command.Kind)
                    {
                        case SceneCommandKind.LinkActorRoutine when command.Waits && actorWait != null:
                            shift += Math.Max(0, actorWait(command.Reference));
                            break;
                        case SceneCommandKind.SpawnGenerator when resource.TryGetGeneratorSound(command.Reference, out var spawned):
                            cues.Add(new RoutineSoundCue(at, new[] { spawned.SoundId }, OpSpawnGenerator, Held: held, Generator: command.Reference, TargetStepTicks: step));
                            break;
                        case SceneCommandKind.ReplaceGenerator:
                            // The outgoing generator is killed, as in a cutscene (EventPresentation.AddSounds).
                            if (resource.TryGetGeneratorSound(command.Reference, out _))
                            {
                                cues.Add(new RoutineSoundCue(at, Array.Empty<int>(), OpKillGenerator, Generator: command.Reference, TargetStepTicks: step));
                            }

                            if (resource.TryGetGeneratorSound(command.Reference2, out var replacement))
                            {
                                cues.Add(new RoutineSoundCue(at, new[] { replacement.SoundId }, OpSpawnGenerator, Held: held, Generator: command.Reference2, TargetStepTicks: step));
                            }

                            break;
                        case SceneCommandKind.KillGenerator when resource.TryGetGeneratorSound(command.Reference, out _):
                            // A release's stop routine kills its chant's sound (stwh: gn2s, #804).
                            cues.Add(new RoutineSoundCue(at, Array.Empty<int>(), OpKillGenerator, Generator: command.Reference, TargetStepTicks: step));
                            break;
                        case SceneCommandKind.Sound when commands && resource.TryGetSound(command.Reference, out int sound):
                            cues.Add(new RoutineSoundCue(at, new[] { sound }, command.Opcode, Held: held, TargetStepTicks: step));
                            break;
                        case SceneCommandKind.StartRoutine or SceneCommandKind.LoopRoutine when depth < MaxLinkDepth
                            && command.Reference != routine.Name && resource.TryGetRoutine(command.Reference, out var child):
                            Walk(child, at, depth + 1, step);
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// <paramref name="sounds"/> with each generator sound whose pointer is in the shared <c>ROM/0/0</c>
        /// (<see cref="RoutineSoundCue.SharedPointer"/>) given that pointer's sound (#805: the race base's flute <c>sefl</c>
        /// plays 21001, the harp <c>sehp</c> 21002). Returns <paramref name="sounds"/> itself when none needs it.
        /// </summary>
        /// <param name="sounds">The routine's sounds.</param>
        /// <param name="pointer">A shared sound pointer's sound id by name, 0 when there is none (<see cref="SharedRoutineSounds.Pointer"/>).</param>
        public static IReadOnlyList<RoutineSoundCue> ResolveSharedPointers(IReadOnlyList<RoutineSoundCue> sounds, Func<string, int> pointer)
        {
            ArgumentNullException.ThrowIfNull(sounds);
            ArgumentNullException.ThrowIfNull(pointer);
            RoutineSoundCue[]? resolved = null;
            for (int i = 0; i < sounds.Count; i++)
            {
                if (sounds[i].SharedPointer.Length == 0) continue;
                resolved ??= System.Linq.Enumerable.ToArray(sounds);
                int id = pointer(sounds[i].SharedPointer);
                resolved[i] = sounds[i] with { Choices = id > 0 ? new[] { id } : Array.Empty<int>(), SharedPointer = string.Empty };
            }

            return resolved ?? sounds;
        }

        /// <summary>
        /// <paramref name="sounds"/> with the sounds of the shared routines <paramref name="effects"/> starts added at their
        /// cue ticks, by tick (#804). Chants and releases link routines of the shared effects file <c>ROM/0/0</c>, which hold
        /// their sounds: the white-magic chant <c>cawh</c> its circle <c>ner2</c> (sound 5032), the release <c>shwh</c> its
        /// flash <c>eis4</c> (5017). Model routines and spell effects among the cues are not shared routines and add nothing.
        /// Returns <paramref name="sounds"/> itself when nothing is added.
        /// </summary>
        /// <param name="sounds">The routine's own sounds.</param>
        /// <param name="effects">The effects the routine starts (<see cref="RoutineEffectCollector.Collect"/>).</param>
        /// <param name="shared">A shared routine's sounds by name (<see cref="SharedRoutineSounds.Of"/>).</param>
        public static IReadOnlyList<RoutineSoundCue> AddSharedSounds(IReadOnlyList<RoutineSoundCue> sounds, IReadOnlyList<RoutineEffectCue> effects,
            Func<string, IReadOnlyList<RoutineSoundCue>> shared)
        {
            ArgumentNullException.ThrowIfNull(shared);
            return AddEffectSounds(sounds, effects, effect => effect.IsModelRoutine || effect.IsSpellEffect ? Array.Empty<RoutineSoundCue>() : shared(effect.Routine));
        }

        /// <summary>
        /// <paramref name="cues"/> with their sound generators' sounds held (<see cref="RoutineSoundCue.Held"/>): those of a
        /// routine that runs until replaced (a chant's own: #805, a bard's voice, flute or harp), which sound until a kill or
        /// the next action. The same list when there are none.
        /// </summary>
        public static IReadOnlyList<RoutineSoundCue> HoldGenerators(IReadOnlyList<RoutineSoundCue> cues)
        {
            ArgumentNullException.ThrowIfNull(cues);
            RoutineSoundCue[]? held = null;
            for (int i = 0; i < cues.Count; i++)
            {
                if (cues[i] is { IsKill: false, Held: false, Generator.Length: > 0 })
                {
                    held ??= System.Linq.Enumerable.ToArray(cues);
                    held[i] = cues[i] with { Held = true };
                }
            }

            return held ?? cues;
        }

        /// <summary>
        /// <paramref name="sounds"/> with the sounds <paramref name="soundsOf"/> gives each of <paramref name="effects"/>, at
        /// the effect's tick plus their own, by tick; <paramref name="sounds"/> itself when none adds any. A stable sort: the
        /// routine's own sounds stay ahead of the added ones at the same tick.
        /// </summary>
        public static IReadOnlyList<RoutineSoundCue> AddEffectSounds(IReadOnlyList<RoutineSoundCue> sounds, IReadOnlyList<RoutineEffectCue> effects,
            Func<RoutineEffectCue, IReadOnlyList<RoutineSoundCue>> soundsOf)
        {
            ArgumentNullException.ThrowIfNull(sounds);
            ArgumentNullException.ThrowIfNull(effects);
            ArgumentNullException.ThrowIfNull(soundsOf);
            List<RoutineSoundCue>? all = null;
            foreach (var effect in effects)
            {
                foreach (var cue in soundsOf(effect))
                {
                    all ??= new List<RoutineSoundCue>(sounds);
                    all.Add(cue with { Tick = effect.Tick + cue.Tick });
                }
            }

            return all == null ? sounds : System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OrderBy(all, c => c.Tick));
        }

        /// <summary>
        /// Keeps one of the target sound commands that play the same sound at the same tick: 0x0B at the target, 0x4A
        /// (PS2 <c>IdlePlayerTargetSound</c>) and 0x53 (<c>IdleNearTargetSound</c>) are variants of it for different viewers
        /// (op names from xi-tools docs/reference/ps2_beta_2001.md). Which one retail picks for which viewer is not known, so
        /// one plays. Cure's <c>main</c> carries 0x53 and 0x0B on its pointer <c>0303</c> at tick 2, which round 1 played twice
        /// (#328, in-game test D8).
        /// </summary>
        internal static List<RoutineSoundCue> DropTargetSoundVariants(List<RoutineSoundCue> cues)
        {
            for (int i = cues.Count - 1; i > 0; i--)
            {
                var cue = cues[i];
                if (!IsTargetSoundOp(cue.Op)) continue;
                for (int j = i - 1; j >= 0 && cues[j].Tick == cue.Tick; j--)
                {
                    if (IsTargetSoundOp(cues[j].Op) && SameChoices(cues[j].Choices, cue.Choices))
                    {
                        cues.RemoveAt(i);
                        break;
                    }
                }
            }
            return cues;

            static bool IsTargetSoundOp(byte op) => op is 0x0B or 0x4A or 0x53;
            static bool SameChoices(IReadOnlyList<int> a, IReadOnlyList<int> b)
            {
                if (a.Count != b.Count) return false;
                for (int k = 0; k < a.Count; k++)
                {
                    if (a[k] != b[k]) return false;
                }
                return true;
            }
        }

        /// <summary>
        /// The routine a link reaches among <paramref name="routines"/>: for an off-hand action the sub weapon's left-hand
        /// routine where it has one (<see cref="OffHandRoutine"/>), else the routine of that name; null when there is none.
        /// The sounds and the effects (<see cref="RoutineEffectCollector"/>, #699) follow links the same way.
        /// </summary>
        internal static RawMotionRoutine? ResolveLink(IReadOnlyDictionary<string, RawMotionRoutine> routines, string link, bool offHand)
        {
            if (offHand && OffHandRoutine(link) is { } left && routines.TryGetValue(left, out RawMotionRoutine? sub))
            {
                return sub;
            }

            return routines.TryGetValue(link, out RawMotionRoutine? own) ? own : null;
        }

        /// <summary>
        /// The sub weapon's left-hand counterpart of a main weapon sound routine, or null. A weapon DAT for the main slot
        /// names its routines <c>skaz</c> (swing), <c>se h</c> (hit), <c>ef h</c> (hit effect), <c>sotr</c> / <c>sinr</c>
        /// (draw / sheathe); one for the sub slot names them <c>skal</c>, <c>sehl</c>, <c>efhl</c>, <c>sotl</c>,
        /// <c>sinl</c> (Hume male sub weapons 64-79, read 2026-10-07; shields carry none), so the two never replace each
        /// other. No battle pack routine links the left-hand names, so an off-hand swing or hit (S2C 0x028
        /// <c>sub_kind</c> 1) is read as using them in place of the right-hand ones. <b>Beyond xi-tools.</b>
        /// </summary>
        public static string? OffHandRoutine(string routine) => routine switch
        {
            "skaz" => "skal",
            "se h" => "sehl",
            "ef h" => "efhl",
            _ => null,
        };

        private static string ReadName(ReadOnlySpan<byte> span)
        {
            int end = span.IndexOf((byte)0);
            if (end < 0)
            {
                end = span.Length;
            }

            foreach (byte b in span.Slice(0, end))
            {
                if (b < 0x20 || b > 0x7E)
                {
                    return string.Empty;
                }
            }

            return Encoding.ASCII.GetString(span.Slice(0, end));
        }
    }
}

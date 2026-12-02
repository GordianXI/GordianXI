// src/Gordian.Core/Resources/Graphics/RoutineEffectCollector.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// The particle effects an actor's motion routines start (#132). The actors' own DATs carry no generators for their
    /// casts and releases: their routines link routines of the shared effects DAT <c>ROM/0/0</c>, which do. Read from the
    /// retail data (Hume male base motion <c>ROM/27/82</c> and <c>ROM/0/0</c>, 2026-10-12):
    /// <list type="bullet">
    /// <item>the chants link a circle that runs for 1800 frames: <c>cawh</c> (white magic) → <c>ner2</c> (<c>gn20</c>,
    /// <c>gn21</c>), <c>cabk</c> (black) → <c>ner1</c> (<c>gn10</c>-<c>gn13</c>), <c>cafa</c> (Trust) → <c>nefa</c>
    /// (<c>fa01</c>, <c>fa02</c>);</item>
    /// <item>the releases stop it and flash: <c>shwh</c> → <c>stwh</c> (op 0x5F stops <c>ner2</c>, op 0x1E kills its
    /// <c>gn2s</c>) and <c>eis4</c>; <c>shbk</c> → <c>stbk</c> and <c>eis3</c>; <c>shfa</c> → <c>stfa</c> and <c>eifa</c>;</item>
    /// <item>a weapon skill's <c>main</c> links <c>eis1</c>, a monster move's <c>stnm</c>;</item>
    /// <item>op 0x19 plays a spell presentation's effects: a Trust model's <c>spop</c> (summoned) plays spell animation 921.</item>
    /// </list>
    /// Links are followed into <paramref name="routines"/> as for the clips (a blocking link, 0x3B / 0x3C, pushes the rest
    /// back by the child's length); a link that leaves them becomes a cue naming the shared routine. A routine on the way
    /// that starts generators of its own DAT (op 0x02, <see cref="RawMotionRoutine.StartsGenerators"/>) is an effect
    /// routine of the model and becomes a cue too, at the tick it is reached (<see cref="RoutineEffectCue.IsModelRoutine"/>):
    /// the treasure casket's opening <c>sp00</c> links its glow <c>ef00</c> at tick 24, whose six generators are the
    /// casket's own (file 2265, read 2026-12-01, #710 round 5). Op table from xi-tools (docs/fx/effect_system.md,
    /// docs/ability/inspect.md).
    /// <para>
    /// The hit spark (#699) comes the same way: a reaction runs the attacker's <c>chit</c> (melee) or <c>lhit</c> (ranged),
    /// which links the weapon's <c>ef h</c> / <c>eflg</c>, which starts <c>hit1</c> / <c>sho1</c> (Hume male base motion
    /// <c>ROM/27/82</c>, main weapons 1-100, ranged 22-64); a monster's <c>chit</c> starts <c>hit2</c> (722 of 1,493 monster
    /// models), <c>hi12</c> or <c>hit1</c> itself, its <c>lhit</c> <c>sho1</c> (read 2026-11-29).
    /// </para>
    /// </summary>
    public static class RoutineEffectCollector
    {
        private const int MaxLinkDepth = 4;

        /// <summary>Links that name no effect: the result display and the weapon show / hide routines.</summary>
        private static bool IsNotAnEffect(string name) => name is "dada" or "mdam" or "ldad" or "proc"
            || SharedWeaponRoutines.ByName.ContainsKey(name);

        /// <summary>The effects routine <paramref name="name"/> starts, sorted by tick; empty when it starts none.</summary>
        /// <param name="routines">The actor's routines by name.</param>
        /// <param name="name">The routine.</param>
        /// <param name="offHand">
        /// An off-hand hit: links to the main weapon's routines go to the sub weapon's left-hand ones where it has them
        /// (<see cref="RoutineSoundCollector.OffHandRoutine"/>: <c>ef h</c> → <c>efhl</c>), as for the sounds.
        /// </param>
        public static IReadOnlyList<RoutineEffectCue> Collect(IReadOnlyDictionary<string, RawMotionRoutine> routines, string name, bool offHand = false)
        {
            ArgumentNullException.ThrowIfNull(routines);
            if (string.IsNullOrEmpty(name) || !routines.TryGetValue(name, out RawMotionRoutine? root)) return Array.Empty<RoutineEffectCue>();

            var cues = new List<RoutineEffectCue>();
            Walk(root, 0, 0);
            if (cues.Count == 0) return Array.Empty<RoutineEffectCue>();
            cues.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            return cues;

            void Walk(RawMotionRoutine routine, int baseTick, int depth)
            {
                int shift = 0;
                if (routine.StartsGenerators) cues.Add(new RoutineEffectCue(baseTick, routine.Name, IsModelRoutine: true));
                foreach (var effect in routine.SpellEffects) cues.Add(new RoutineEffectCue(baseTick + effect.StartTick, string.Empty, effect.Animation));
                foreach (var command in routine.SoundCommands)
                {
                    if (command.ChoiceGroup >= 0 || command.Op is not (0x03 or 0x3B or 0x57 or 0x3C) || command.Name == routine.Name) continue;
                    int at = baseTick + command.StartTick + shift;
                    if (RoutineSoundCollector.ResolveLink(routines, command.Name, offHand) is { } child)
                    {
                        if (depth < MaxLinkDepth) Walk(child, at, depth + 1);
                        if (command.Op is 0x3B or 0x3C) shift += MotionRoutineDecoder.WaitTicks(child, routines);
                    }
                    else if (!IsNotAnEffect(command.Name))
                    {
                        cues.Add(new RoutineEffectCue(at, command.Name));
                    }
                }
            }
        }
    }
}

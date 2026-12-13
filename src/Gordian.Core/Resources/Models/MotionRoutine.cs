// src/Gordian.Core/Resources/Models/MotionRoutine.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Resources.Graphics;

namespace Gordian.Core.Resources.Models
{
    /// <summary>
    /// One skeleton-animation step of a motion routine (Section 0x07 op 0x05): the clip it plays, when it starts, and how it
    /// blends in and out. Times are 60 Hz routine ticks.
    /// </summary>
    /// <param name="ClipName">Model clip key: the op's reference with its body-region wildcard <c>?</c> removed (<c>at0?</c> is <c>at0</c>).</param>
    /// <param name="StartTick">Tick the clip starts at (the sum of the delays before the op).</param>
    /// <param name="DurationTicks">The op's duration field: how long the step owns the body.</param>
    /// <param name="BlendInTicks">Cross-fade from the previous pose into this clip.</param>
    /// <param name="BlendOutTicks">Cross-fade from this clip back to the stance when the routine ends.</param>
    /// <param name="Loops">
    /// How many times the clip repeats, then holds its last frame (1 = once; the looping cast chants use 17-63), or 0 to
    /// loop until the next motion replaces it (the held kneel of <c>sha0</c>, the corpse <c>corp</c>, #193).
    /// </param>
    /// <param name="Speed">Playback rate (1 = authored speed).</param>
    public readonly record struct MotionSegment(
        string ClipName,
        int StartTick,
        int DurationTicks,
        int BlendInTicks,
        int BlendOutTicks,
        int Loops,
        float Speed);

    /// <summary>
    /// A routine showing or hiding one of the actor's weapon slots (op 0x75 <c>HideWepControl</c>): slot 0 the main weapon
    /// (<c>wep0</c> meshes), 1 the sub (<c>wep1</c>), 2 the ranged weapon (<c>wep2</c>).
    /// </summary>
    /// <param name="Tick">Routine tick the change applies at.</param>
    /// <param name="Slot">Weapon slot (the <c>N</c> of the <c>wepN</c> mesh sections).</param>
    /// <param name="Hide">True hides the slot's meshes, false shows them.</param>
    public readonly record struct WeaponVisibilityChange(int Tick, int Slot, bool Hide);

    /// <summary>
    /// A control lock (routine op 0x2E, <c>IdleLockCasterControl</c>): from <paramref name="StartTick"/> for
    /// <paramref name="Ticks"/> 60 Hz ticks the routine's caster cannot move (#511).
    /// </summary>
    public readonly record struct ControlLock(int StartTick, int Ticks)
    {
        /// <summary>The tick the lock lets go at.</summary>
        public int EndTick => StartTick + Ticks;
    }

    /// <summary>
    /// A motion routine flattened for playback: the clip steps in order, the ticks at which the action's result lands
    /// (the link to the shared hit routines <c>dada</c> / <c>mdam</c>), and the procedural reactions it carries.
    /// Built from the actor's own Section 0x07 routines (e.g. the swing <c>ati0</c>, the chant <c>cabk</c>, the guard
    /// <c>gurd</c>), following links into the actor's other routines.
    /// Format referenced from xi-tools (docs/fx/effect_system.md, docs/ability/mixer.md) and xi-model-viewer
    /// (https://github.com/vekien/xi-model-viewer, ui/js/dat.js parseRoutine).
    /// </summary>
    public sealed class MotionRoutine
    {
        public string Name { get; init; } = string.Empty;

        /// <summary>Routine length in 60 Hz ticks (the header total, or the sum of the command delays).</summary>
        public int TotalTicks { get; init; }

        public IReadOnlyList<MotionSegment> Segments { get; init; } = Array.Empty<MotionSegment>();

        /// <summary>
        /// Ticks at which the routine shows its result on the target (links to <c>dada</c> or <c>mdam</c>), on the first
        /// target's clock (see <see cref="HitTargetStepTicks"/>).
        /// </summary>
        public IReadOnlyList<int> HitTicks { get; init; } = Array.Empty<int>();

        /// <summary>
        /// How many ticks after one target's result the next target's shows, for an action on several targets: the first
        /// hit's per-target step when it comes from the routine's per-target block (<see cref="MotionRoutineCommand"/>'s
        /// <c>TargetStepTicks</c>, #773), else 0 (every target's result shows at once).
        /// </summary>
        public int HitTargetStepTicks { get; init; }

        /// <summary>
        /// Duration in ticks of the procedural flinch the routine plays on its actor (op 0x21, e.g. in <c>damg</c>), or 0.
        /// </summary>
        public int FlinchTicks { get; init; }

        /// <summary>
        /// The pose index of a procedural pose flash (op 0x5A, e.g. the PC <c>gurd</c> = 0 guard, <c>pary</c> = 1 parry), or -1.
        /// </summary>
        public int PoseFlashIndex { get; init; } = -1;

        /// <summary>Duration in ticks of the pose flash, or 0.</summary>
        public int PoseFlashTicks { get; init; }

        /// <summary>
        /// The weapon slots the routine shows or hides, in tick order: a cast or item use hides the main and sub weapons
        /// (<c>hwmg</c>), a ranged attack shows the ranged weapon and hides the others (<c>hwso</c>). They last until the
        /// routine ends, when the actor's default (<see cref="EntityModel.DefaultHiddenWeaponSlots"/>) comes back.
        /// </summary>
        public IReadOnlyList<WeaponVisibilityChange> WeaponChanges { get; init; } = Array.Empty<WeaponVisibilityChange>();

        /// <summary>
        /// The control locks (op 0x2E) the routine puts on its caster, by start tick, through its links and the shared
        /// <see cref="SharedControlLocks"/>: while one runs, a player character cannot move (#511).
        /// </summary>
        public IReadOnlyList<ControlLock> ControlLocks { get; init; } = Array.Empty<ControlLock>();

        /// <summary>The tick the first clip starts at (the routine's hit is timed from the routine start, not from this).</summary>
        public int FirstClipTick => Segments.Count > 0 ? Segments[0].StartTick : 0;

        /// <summary>
        /// Whether the routine's last clip loops for the length of an action rather than playing once (the cast chants),
        /// so the routine lasts until something replaces it.
        /// </summary>
        public bool IsSustained => Segments.Count > 0 && Segments[^1].Loops >= MotionRoutineDecoder.SustainedLoopCount;

        /// <summary>
        /// Whether the last clip loops until the next motion replaces it (op 0x05 loop count 0): the event gestures that
        /// end in a pose (<c>sha0</c> kneels, <c>tlk0</c> keeps talking, <c>corp</c> lies down) hold it until the script
        /// plays the next one.
        /// </summary>
        public bool HoldsLastClip => Segments.Count > 0 && Segments[^1].Loops == 0;

        public override string ToString() => $"MotionRoutine [{Name}] {Segments.Count} clip(s), {TotalTicks} ticks";

        /// <summary>
        /// A copy on another clock: its result ticks (<see cref="HitTicks"/>, <see cref="HitTargetStepTicks"/>) go through
        /// <paramref name="map"/>, and its clip steps through <paramref name="segments"/> when given, everything else as it
        /// is: an action on several targets shows its results, and plays the presentation's own clips, on a faster clock
        /// (<see cref="Animation.TargetPasses.SeveralTargetsTimeScale"/>, #773, #888).
        /// </summary>
        public MotionRoutine Retimed(Func<int, int> map, Func<MotionSegment, MotionSegment>? segments = null)
        {
            ArgumentNullException.ThrowIfNull(map);
            return new MotionRoutine
            {
                Name = Name,
                TotalTicks = TotalTicks,
                Segments = segments == null ? Segments : Segments.Select(segments).ToArray(),
                HitTicks = HitTicks.Select(map).ToArray(),
                HitTargetStepTicks = map(HitTargetStepTicks),
                FlinchTicks = FlinchTicks,
                PoseFlashIndex = PoseFlashIndex,
                PoseFlashTicks = PoseFlashTicks,
                WeaponChanges = WeaponChanges,
                ControlLocks = ControlLocks,
            };
        }
    }

    /// <summary>
    /// One command of a Section 0x07 routine as the decoder reads it, before links are followed. <c>TargetStepTicks</c>:
    /// for a command inside the routine's per-target block (ops 0x31 / 0x32, <see cref="MotionRoutineDecoder.TargetSteps"/>),
    /// the ticks between one target's pass of it and the next's; 0 outside one (#773).
    /// </summary>
    public readonly record struct MotionRoutineCommand(
        byte Op,
        int StartTick,
        int Duration,
        string Reference,
        int BlendInTicks,
        int BlendOutTicks,
        int Loops,
        float Speed,
        int PoseIndex,
        int ReactionTicks,
        int WeaponSlot = -1,
        bool HideWeapon = false,
        int RangedKind = 0,
        int TargetStepTicks = 0);

    /// <summary>
    /// The weapon show / hide routines of the shared <c>ROM/0/0.DAT</c> that the actors' own routines link (op 0x03), each a
    /// list of op 0x75 commands (slot, hide). Read from the retail <c>ROM/0/0.DAT</c> (2026-10-07,
    /// <c>SharedWeaponRoutines_MatchTheRetailDat</c>): the PC <c>init</c> links <c>hwpc</c> (the ranged weapon starts hidden),
    /// the casts and item uses link <c>hwmg</c>, the ranged routines <c>calg</c> / <c>shlg</c> / <c>ls06</c>... link
    /// <c>hwso</c>. <c>hwat</c>, <c>stlg</c> and <c>splg</c> put the melee weapons back: every battle pack's basic attack
    /// <c>atk0</c> and counter <c>cnt0</c> link <c>hwat</c>. Op meaning from xi-tools
    /// docs/reference/ps2_decomp_crosscheck.md (HideWepControl).
    /// </summary>
    public static class SharedWeaponRoutines
    {
        private static readonly (int Slot, bool Hide)[] Melee = [(0, false), (1, false), (2, true)];

        /// <summary>Routine name to its (slot, hide) commands, in file order.</summary>
        public static IReadOnlyDictionary<string, (int Slot, bool Hide)[]> ByName { get; } =
            new Dictionary<string, (int Slot, bool Hide)[]>(StringComparer.Ordinal)
            {
                ["hwpc"] = [(2, true)],
                ["hwmg"] = [(0, true), (1, true), (2, true)],
                ["hwso"] = [(2, false), (1, true), (0, true)],
                ["hwat"] = Melee,
                ["stlg"] = Melee,
                ["splg"] = Melee,
            };
    }

    /// <summary>
    /// The control locks (op 0x2E) of the shared <c>ROM/0/0.DAT</c> routines the actors' own routines link: <c>wash</c> and
    /// <c>waso</c>, which every spell release (<c>shbk</c>, <c>shwh</c>...), item use finish (<c>shit</c>) and ranged finish
    /// (<c>shlg</c>) waits on (op 0x3B), each lock the caster for 60 ticks from its start. Each routine is as long as its
    /// lock, so a release lasts until it ends (<see cref="MotionRoutineDecoder.WaitTicks"/>, #772). Read from the
    /// retail <c>ROM/0/0.DAT</c> (2026-11-12, #511; <c>SharedControlLocks_MatchTheRetailDat</c>).
    /// </summary>
    public static class SharedControlLocks
    {
        /// <summary>Routine name to its control lock length in ticks (the lock starts with the routine).</summary>
        public static IReadOnlyDictionary<string, int> ByName { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["wash"] = 60,
            ["waso"] = 60,
        };
    }

    /// <summary>A Section 0x07 routine's commands, before links are followed. A copy (<c>with</c>) keeps every property.</summary>
    public sealed record RawMotionRoutine
    {
        public string Name { get; init; } = string.Empty;
        public int TotalTicks { get; init; }
        public IReadOnlyList<MotionRoutineCommand> Commands { get; init; } = Array.Empty<MotionRoutineCommand>();

        /// <summary>
        /// The commands the routine's sounds depend on (#41), kept apart from <see cref="Commands"/> so playback is
        /// unchanged: sound commands, links, random-choice members. See <see cref="RoutineSoundCommand"/>.
        /// </summary>
        public IReadOnlyList<RoutineSoundCommand> SoundCommands { get; init; } = Array.Empty<RoutineSoundCommand>();

        /// <summary>
        /// The routine's op 0x19 commands (#132): each plays a spell effect, the presentation of spell animation
        /// <see cref="RoutineSpellEffect.Animation"/> (file 0xAF0 + animation), on the actor; e.g. a Trust model's <c>spop</c>
        /// (summoned) plays 921. Op meaning from xi-tools (docs/ability/inspect.md: "0x19's argument is a spell animation
        /// index"); the argument is the u32 at +8, read from the retail Trust model 3000 (<c>ROM/309/20</c>, 2026-10-12).
        /// </summary>
        public IReadOnlyList<RoutineSpellEffect> SpellEffects { get; init; } = Array.Empty<RoutineSpellEffect>();

        /// <summary>
        /// The stance the routine's first op 0x8C sets (u32 at +8), or null when it has none. A state-driven model's idle-state
        /// routines <c>ids0</c>-<c>ids3</c> each set one: the treasure casket's (file 2265) <c>ids0</c> sets 0 (closed) and
        /// <c>ids1</c> / <c>ids2</c> both set 1 (open); the Synergy Furnace's (file 52643) set 0-3. Read from the retail DATs
        /// (#582 round 3, 2026-11-15); the op's meaning (set the stance) is *inferred* from which clip each stance plays.
        /// </summary>
        public int? Stance { get; init; }

        /// <summary>
        /// Whether the routine starts a generator of its own DAT (op 0x02 naming a Section 0x05 generator): an effect routine
        /// of the model, which the motion routines link like any other. The treasure casket's (file 2265) <c>ef00</c>, the
        /// opening glow <c>sp00</c> links at tick 24, starts six (#710 round 5). Op meaning as <see cref="Graphics.EffectRoutineDecoder"/>.
        /// </summary>
        public bool StartsGenerators { get; init; }
    }

    /// <summary>One op 0x19 of a routine: at <paramref name="StartTick"/>, play spell animation <paramref name="Animation"/>'s effects.</summary>
    public readonly record struct RoutineSpellEffect(int StartTick, int Animation);

    /// <summary>
    /// An effect a motion routine starts on its actor (#132), flattened through the actor's own links: at <see cref="Tick"/>,
    /// the shared effect routine <see cref="Routine"/> (a routine of <c>ROM/0/0</c> such as the chant circles
    /// <c>ner1</c> / <c>ner2</c>, the release flash <c>eis4</c>, the stop <c>stwh</c>); with <see cref="IsModelRoutine"/>, the
    /// actor's own effect routine of that name (<see cref="RawMotionRoutine.StartsGenerators"/>: the casket's glow
    /// <c>ef00</c>, #710 round 5); or, when <see cref="SpellAnimation"/> is 0 or more, a spell presentation's effects.
    /// </summary>
    public readonly record struct RoutineEffectCue(int Tick, string Routine, int SpellAnimation = -1, bool IsModelRoutine = false)
    {
        public bool IsSpellEffect => SpellAnimation >= 0;
    }

    /// <summary>
    /// One sound-related command of a Section 0x07 routine (#41): a sound command (op 0x0A at the source, 0x0B at the
    /// target, 0x4A / 0x53 / 0x60 variants) naming a Section 0x3D sound pointer; a link to another routine (0x03 / 0x3B
    /// / 0x57 / 0x3C on the actor, 0x09 on the target); or the empty member 0x50 of a random choice. Commands between
    /// the random-choice markers 0x3D and 0x3E share a <see cref="ChoiceGroup"/>: one of them runs.
    /// Ops from xi-tools (docs/fx/effect_system.md command reference); the 0x50 empty member is our reading of the
    /// retail monster voice routines (<c>vatk</c>: four cries and six 0x50 entries).
    /// </summary>
    /// <param name="Op">The command's op.</param>
    /// <param name="StartTick">Tick it runs at (sum of the delays before it).</param>
    /// <param name="Name">The sound pointer's or linked routine's name (empty for 0x50).</param>
    /// <param name="SoundId">The <c>.spw</c> id the sound pointer resolves to in the routine's DAT, or 0.</param>
    /// <param name="ChoiceGroup">The random choice it belongs to, or -1.</param>
    /// <param name="RangedKind">For op 0x76 / 0x77, which routines it runs (<see cref="Gordian.Core.Resources.Graphics.MotionRoutineDecoder.RangedRoutineName"/>).</param>
    /// <param name="Pointer">
    /// For op 0x02 (spawn) on a sound generator whose sound pointer is not in its own DAT: that pointer's name, which the
    /// shared <c>ROM/0/0</c> holds (#805: the race base's flute <c>sefl</c>, 21001).
    /// </param>
    /// <param name="TargetStepTicks">As <see cref="MotionRoutineCommand"/>'s: the per-target step inside a block, else 0 (#773).</param>
    /// <param name="Range">For a sound command, its range in yalms (the <c>f32</c> at +0x14), else 0 (<see cref="RoutineSoundCue.Range"/>).</param>
    public readonly record struct RoutineSoundCommand(byte Op, int StartTick, string Name, int SoundId, int ChoiceGroup, int RangedKind = 0,
        string Pointer = "", int TargetStepTicks = 0, float Range = 0f);

    /// <summary>
    /// A sound a motion routine plays (#41), flattened through the actor's own links: at <see cref="Tick"/>, one of
    /// <see cref="Choices"/> (a 0 choice is silence), or, for <see cref="TargetRoutine"/>, the named routine of the
    /// action's other actor (op 0x09, e.g. <c>damg</c> runs the attacker's <c>chit</c>, its weapon's hit sound).
    /// <see cref="Held"/>: the sound lasts until the action that started it ends (#804: a chant's 25-second sound, which the
    /// release's stop routine kills). <see cref="Generator"/>: the sound generator that plays it (op 0x02), or for op 0x1E
    /// the one it kills (#805: the release's <c>ksng</c> silences the singing voice <c>vsng</c>). <see cref="SharedPointer"/>:
    /// a generator's sound pointer in the shared <c>ROM/0/0</c> rather than the actor's DAT, resolved when the action plays
    /// (<see cref="Gordian.Core.Resources.Graphics.RoutineSoundCollector.ResolveSharedPointers"/>). <see cref="TargetStepTicks"/>:
    /// for a sound from the routine's per-target block (ops 0x31 / 0x32), the ticks between one target's pass and the next's,
    /// else 0 (<see cref="Animation.TargetPasses"/>, #773), and <see cref="Pass"/> which target's pass it is (0 the first).
    /// <see cref="TargetSide"/>: a sound generator that rides the action's target (attach types 2, 4 and 6, as its effects
    /// are drawn there); with the target sound commands (<see cref="AtTarget"/>) it plays where that pass's target stands
    /// (#875: retail plays Fire IV's <c>gs00</c> sound 3035 at its target, the chant and release at the caster).
    /// <see cref="FadeTicks"/>: for a sound generator's spawn or kill, the generator's particle life in frames, over which
    /// its sound dies away once killed (#876), else 0. <see cref="Range"/>: a sound command's range in yalms (the <c>f32</c> at
    /// +0x14 of ops 0x0A / 0x0B / 0x4A / 0x53 / 0x60), else 0: 60 on most spells' (Cure's <c>0303</c>), 10 on the synthesis
    /// effects' (#1160), which retail hears only within about 9.4 yalms.
    /// </summary>
    public sealed record RoutineSoundCue(int Tick, IReadOnlyList<int> Choices, byte Op, string TargetRoutine = "", bool Held = false,
        string Generator = "", string SharedPointer = "", int TargetStepTicks = 0, bool TargetSide = false, int Pass = 0, int FadeTicks = 0,
        float Range = 0f)
    {
        /// <summary>
        /// Whether the sound plays at the action's target: a target-side sound generator, or sound command 0x0B (at the
        /// target) or its viewer variants 0x4A / 0x53 (xi-tools docs/fx/effect_system.md, docs/reference/ps2_beta_2001.md).
        /// </summary>
        public bool AtTarget => TargetSide || Op is 0x0B or 0x4A or 0x53;

        /// <summary>Whether this cue runs a routine on the other actor rather than playing a sound.</summary>
        public bool IsTargetLink => TargetRoutine.Length > 0;

        /// <summary>Whether this cue kills sound generator <see cref="Generator"/> (op 0x1E) rather than playing a sound.</summary>
        public bool IsKill => Op == KillGeneratorOp;

        /// <summary>Op 0x1E: kill a sound generator.</summary>
        public const byte KillGeneratorOp = 0x1E;
    }
}

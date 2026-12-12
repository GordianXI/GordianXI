// src/Gordian.Core/Resources/Graphics/MotionRoutineDecoder.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Clean-room decoder for the motion side of FFXI DAT Section 0x07 (EffectRoutine) chunks: the routines an actor's
    /// model and motion packs carry for its actions (the swings <c>ati0</c>-<c>ati2</c>, the moving swings
    /// <c>atf0</c>/<c>atb0</c>/<c>atl0</c>/<c>atr0</c>, the cast chants <c>ca??</c> and releases <c>sh??</c>/<c>ss??</c>, the
    /// reactions <c>damg</c>/<c>gurd</c>/<c>pary</c>, the weapon draw <c>out0</c> and sheathe <c>in 0</c>).
    /// Command layout as <see cref="EffectRoutineDecoder"/>: { u8 op, u16 size in dwords (low 5 bits), u8, u16 delay,
    /// u16 duration, 4-char reference, ... }, a command running at the sum of the delays before it. The ops read here:
    /// <list type="bullet">
    /// <item>0x05 play a Section 0x2B clip: +0x10 f32 speed, +0x18 u16 blend-in ticks, +0x1C u16 blend-out ticks, +0x1E u16
    /// loop count (0 = loop until replaced: xi-tools docs/anim/schedule.md <c>maxLoops</c>; seen on the event gestures' last
    /// clips and the PC <c>corp</c>, #193); the reference ends in <c>?</c> where the body-region digit goes.</item>
    /// <item>0x03 / 0x3B (this DAT or the shared <c>ROM/0/0</c>), 0x57 / 0x3C (the actor's own routines) link another
    /// routine; 0x3B and 0x3C wait for it to end (<see cref="WaitTicks"/>). A link to <c>dada</c>, <c>mdam</c> or <c>ldad</c> is
    /// the moment the result shows.</item>
    /// <item>0x21 / 0x25 procedural flinch: +0x18 f32 duration in ticks.</item>
    /// <item>0x5A procedural pose flash: +0x0E u16 pose index, +0x14 f32 duration in ticks.</item>
    /// <item>0x75 show / hide a weapon slot: +0x08 u32 hide, +0x0C u16 slot (0 main, 1 sub, 2 ranged).</item>
    /// <item>0x02 start a generator of the routine's own DAT (<see cref="RawMotionRoutine.StartsGenerators"/>; the timeline
    /// itself is <see cref="EffectRoutineDecoder"/>'s).</item>
    /// <item>0x2E control lock (+0x06 u16 duration in ticks, no other operand): while it runs the caster's player cannot
    /// move. Weapon skill and job ability <c>main</c>s carry it from tick 0 to about the hit (Fast Blade 90, job abilities
    /// 100 / 110), the weapon draw / sheathe <c>in 0</c> / <c>out0</c> for 72, an item use's start <c>cait</c> for 39, and the
    /// shared releases <c>wash</c> / <c>waso</c> of <c>ROM/0/0</c> (every spell, item and ranged release waits on one) for 60
    /// (<see cref="SharedControlLocks"/>). The swings and the cast chants carry none, so the player moves while attacking or
    /// casting. Named <c>IdleLockCasterControl</c> in xi-tools docs/reference/ps2_beta_2001.md and read as "the player
    /// cannot act" in docs/ability/mixer.md; the routines above were read from the retail DATs (2026-11-12, #511).</item>
    /// <item>0x31 / 0x32 open and close the per-target block (<see cref="TargetSteps"/>, #773): the commands between them
    /// play once for each target of the action.</item>
    /// <item>0x76 / 0x77 ranged start / finish: run the actor's <c>lc&lt;NN&gt;</c> / <c>ls&lt;NN&gt;</c> (xi-tools
    /// docs/fx/effect_system.md op list, docs/ability/mixer.md "lc&lt;NN&gt; (RangedStart) then ls&lt;NN&gt; (RangedFinish)"),
    /// NN from the u32 kind at +0x08 and the ranged slot's RangeType (<see cref="RangedRoutineName"/>): the ranged attack's
    /// <c>calg</c> / <c>shlg</c> carry 0, the song's <c>caso</c> / <c>shso</c> 1, the geomancy spell's <c>cage</c> /
    /// <c>shge</c> 2 (#804).</item>
    /// </list>
    /// Format referenced from xi-tools (docs/fx/effect_system.md op table, docs/ability/mixer.md link and lock rules) and
    /// xi-model-viewer (https://github.com/vekien/xi-model-viewer, ui/js/dat.js parseRoutine); the op 0x05 blend and loop
    /// fields and the 0x21 / 0x5A parameters were read from the retail PC battle packs (e.g. <c>ROM/32/13</c>) and base
    /// motion DATs (<c>ROM/27/82</c>).
    /// </summary>
    public static class MotionRoutineDecoder
    {
        /// <summary>A clip that repeats at least this often is treated as looping until replaced (the cast chants).</summary>
        public const int SustainedLoopCount = 8;

        private const int MaxLinkDepth = 4;

        private const byte OpEnd = 0x00;
        private const byte OpStartGenerator = 0x02;
        private const byte OpPlayClip = 0x05;
        /// <summary>Op 0x03: run a routine without waiting.</summary>
        internal const byte OpLink = 0x03;

        /// <summary>Op 0x09: run a routine on the action's other actor (xi-tools docs/fx/effect_system.md).</summary>
        internal const byte OpLinkTarget = 0x09;
        private const byte OpLinkWait = 0x3B;
        /// <summary>Op 0x57: run the actor's own routine without waiting.</summary>
        internal const byte OpLinkActor = 0x57;

        /// <summary>Op 0x3C: run the actor's own routine and wait for it to end (<see cref="WaitTicks"/>).</summary>
        internal const byte OpLinkActorWait = 0x3C;
        private const byte OpFlinchSource = 0x21;
        private const byte OpFlinchTarget = 0x25;
        private const byte OpPoseFlash = 0x5A;
        private const byte OpShowHideWeapon = 0x75;
        /// <summary>Op 0x76: run the actor's ranged chant <c>lc&lt;NN&gt;</c> (<see cref="RangedRoutineName"/>).</summary>
        internal const byte OpRangedStart = 0x76;

        /// <summary>Op 0x77: run the actor's ranged release <c>ls&lt;NN&gt;</c> (<see cref="RangedRoutineName"/>).</summary>
        internal const byte OpRangedFinish = 0x77;
        private const byte OpSpellEffect = 0x19;
        private const byte OpControlLock = 0x2E;

        /// <summary>Op 0x31: opens the per-target block (<see cref="TargetSteps"/>).</summary>
        internal const byte OpTargetBlockStart = 0x31;

        /// <summary>Op 0x32: closes the per-target block (<see cref="TargetSteps"/>).</summary>
        internal const byte OpTargetBlockEnd = 0x32;
        private const byte OpSetStance = 0x8C;
        private const byte OpBaseModel = 0x98;

        /// <summary>
        /// The shared hit routines a link to which marks the moment the result shows: <c>dada</c> (melee), <c>mdam</c>
        /// (magic) and <c>ldad</c> (ranged: the <c>ls??</c> finishes link it, e.g. <c>ls06</c> at tick 30).
        /// </summary>
        private static bool IsHitLink(string reference) => reference is "dada" or "mdam" or "ldad";

        /// <summary>
        /// The per-target step of each command of a routine's command list (starting at <paramref name="commandsOffset"/>),
        /// by its position in the list, or null when the routine has no per-target block. Ops 0x31 and 0x32 bracket the
        /// commands an action plays once for each of its targets, in the S2C 0x028's target order, each target's pass
        /// starting the block's length (the ticks from the 0x31 to the 0x32) after the one before; a command between them
        /// gets that length, every other command (the two markers included) 0. Nearly every block holds one routine start
        /// (0x03): 575 of the 578 blocks of the spell presentations 2800-3899, 1,073 of 1,082 of the job abilities' and
        /// monster moves' (scan of 2026-12-04), single-target spells included; Curaga II starts <c>tgt0</c> inside an 8-tick
        /// block, Protectra IV (file 2930) inside a 120-tick one.
        /// <para>
        /// Read against retail (LSB, West Sarutabaruta, 2026-12-04, #773, the camera rig): a white mage cast on herself and
        /// two party members. Curaga III (file 2809, a 10-tick block) lit its targets 1.97, 2.17 and about 2.30 s after the
        /// finish packet, and Protectra IV's per-target sound (file 2930, a 120-tick block) came 1.82, 3.25 and 4.70 s after
        /// it, each in the packet's target order: the third target twice the step after the first, so the delay follows the
        /// target's place, not one fixed wait. The step is on the several-target clock (Protectra IV's 120 ticks last 86,
        /// <c>TargetPasses.SeveralTargetsTimeScale</c>). The commands after the 0x32 are read as keeping their own
        /// clock rather than waiting for the last target's pass (PROVISIONAL: of every presentation only spell 218's
        /// <c>proc</c> follows a block long enough to tell). <b>Beyond xi-tools</b>, whose op tables leave 0x31 and 0x32 out.
        /// </para>
        /// </summary>
        internal static int[]? TargetSteps(ReadOnlySpan<byte> payload, int commandsOffset)
        {
            List<(byte Op, int Start)>? commands = null;
            int clock = 0;
            for (int p = commandsOffset; p >= 0 && p + 8 <= payload.Length;)
            {
                byte op = payload[p];
                if (op == OpEnd) break;
                (commands ??= new List<(byte, int)>()).Add((op, clock));
                clock += BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 4));
                p += Math.Max(1, BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
            }
            if (commands == null) return null;

            int[]? steps = null;
            for (int open = 0; open < commands.Count; open++)
            {
                if (commands[open].Op != OpTargetBlockStart) continue;
                int close = open + 1;
                while (close < commands.Count && commands[close].Op is not (OpTargetBlockEnd or OpTargetBlockStart)) close++;
                if (close >= commands.Count || commands[close].Op != OpTargetBlockEnd) continue;
                int step = commands[close].Start - commands[open].Start;
                if (step <= 0) continue;
                steps ??= new int[commands.Count];
                for (int i = open + 1; i < close; i++) steps[i] = step;
                open = close;
            }
            return steps;
        }

        /// <summary>
        /// Reads a routine's commands. Returns null when the payload is too short or its command offset is out of range.
        /// </summary>
        public static RawMotionRoutine? Decode(ReadOnlySpan<byte> payload, string name)
        {
            if (payload.Length < 0x20) return null;

            int commandsOffset = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x14)) - 16;
            int totalTicks = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x1C));
            if (commandsOffset < 0 || commandsOffset >= payload.Length) return null;
            int[]? targetSteps = TargetSteps(payload, commandsOffset);
            // A command in an if / else branch that does not run is left out, its delay with it (#888).
            bool[]? skipped = RoutineConditions.Skipped(payload, commandsOffset);
            int index = 0;

            var commands = new List<MotionRoutineCommand>();
            var sounds = new List<RoutineSoundCommand>();
            List<RoutineSpellEffect>? spellEffects = null;
            int? stance = null;
            bool startsGenerators = false;
            int choiceGroup = -1, choiceGroups = 0;
            int clock = 0;
            int p = commandsOffset;
            while (p + 8 <= payload.Length)
            {
                byte op = payload[p];
                int sizeBytes = Math.Max(1, BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
                if (op == OpEnd) break;
                if (skipped != null && skipped[index])
                {
                    index++;
                    p += sizeBytes;
                    continue;
                }

                int start = clock;
                int delay = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 4));
                clock += delay;
                int duration = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 6));
                var command = payload.Slice(p, Math.Min(sizeBytes, payload.Length - p));
                int targetStep = targetSteps?[index] ?? 0;
                index++;
                RoutineSoundCollector.ReadCommand(op, command, start, sounds, ref choiceGroup, ref choiceGroups, targetStep);
                if (op == OpSpellEffect && command.Length >= 12)
                {
                    (spellEffects ??= new List<RoutineSpellEffect>()).Add(new RoutineSpellEffect(start, (int)BinaryPrimitives.ReadUInt32LittleEndian(command.Slice(8))));
                }

                if (op == OpSetStance && stance == null && command.Length >= 12) stance = (int)BinaryPrimitives.ReadUInt32LittleEndian(command.Slice(8));
                if (op == OpStartGenerator && command.Length >= 12 && ReadId(command.Slice(8, 4)).Length > 0) startsGenerators = true;

                switch (op)
                {
                    case OpPlayClip when command.Length >= 0x20:
                    {
                        // The turn steps: +0x1F is 0x10 (@tl0) or 0x20 (@tr0) on the race bases' turn routines (wlk? for 15
                        // ticks, then idl? for 240) and 0 on every other clip command (Hume and Elvaan male bases and battle
                        // pack, 2026-12-09, #969), so the loop count is its low byte there. Each step plays for the command's
                        // delay, not its duration (wlk? 48): retail reports wlk0 under @tl0 / @tr0 ending 16 ticks after the
                        // routine starts, then idl0 for 240. Beyond xi-tools, which reads +0x1E as one 16-bit loop count.
                        bool turnStep = command[0x1F] is 0x10 or 0x20;
                        commands.Add(new MotionRoutineCommand(
                            op, start, turnStep ? delay : duration, ReadId(command.Slice(8, 4)),
                            BlendInTicks: BinaryPrimitives.ReadUInt16LittleEndian(command.Slice(0x18)),
                            BlendOutTicks: BinaryPrimitives.ReadUInt16LittleEndian(command.Slice(0x1C)),
                            Loops: turnStep ? command[0x1E] : BinaryPrimitives.ReadUInt16LittleEndian(command.Slice(0x1E)),
                            Speed: ReadPositiveFloat(command.Slice(0x10), 1.0f),
                            PoseIndex: -1,
                            ReactionTicks: 0));
                        break;
                    }

                    case OpLink or OpLinkWait or OpLinkActor or OpLinkActorWait when command.Length >= 12:
                        commands.Add(new MotionRoutineCommand(op, start, duration, ReadId(command.Slice(8, 4)), 0, 0, 1, 1.0f, -1, 0,
                            TargetStepTicks: targetStep));
                        break;

                    case OpFlinchSource or OpFlinchTarget when command.Length >= 0x1C:
                        commands.Add(new MotionRoutineCommand(op, start, duration, string.Empty, 0, 0, 1, 1.0f, -1,
                            ReactionTicks: (int)ReadPositiveFloat(command.Slice(0x18), 0f)));
                        break;

                    case OpShowHideWeapon when command.Length >= 0x10:
                        // u32 hide (1) or show (0), u16 weapon slot: ROM/0/0.DAT's hwmg stows slots 0 and 1 for a cast;
                        // a fixed NPC model's init runs wof4 to hide its wep4 weapon (Prince Trion, model 64). Op meaning
                        // from xi-tools docs/reference/ps2_decomp_crosscheck.md (HideWepControl).
                        commands.Add(new MotionRoutineCommand(op, start, duration, string.Empty, 0, 0, 1, 1.0f, -1, 0,
                            WeaponSlot: BinaryPrimitives.ReadUInt16LittleEndian(command.Slice(0x0C)),
                            HideWeapon: BinaryPrimitives.ReadUInt32LittleEndian(command.Slice(0x08)) != 0));
                        break;

                    case OpControlLock:
                        if (duration > 0) commands.Add(new MotionRoutineCommand(op, start, duration, string.Empty, 0, 0, 1, 1.0f, -1, 0));
                        break;

                    case OpRangedStart or OpRangedFinish:
                        commands.Add(new MotionRoutineCommand(op, start, duration, string.Empty, 0, 0, 1, 1.0f, -1, 0,
                            RangedKind: ReadRangedKind(command)));
                        break;

                    case OpPoseFlash when command.Length >= 0x18:
                        commands.Add(new MotionRoutineCommand(op, start, duration, string.Empty, 0, 0, 1, 1.0f,
                            PoseIndex: BinaryPrimitives.ReadUInt16LittleEndian(command.Slice(0x0E)),
                            ReactionTicks: (int)ReadPositiveFloat(command.Slice(0x14), 0f)));
                        break;
                }

                p += sizeBytes;
            }

            return new RawMotionRoutine
            {
                Name = name ?? string.Empty,
                TotalTicks = totalTicks > 0 ? totalTicks : clock,
                Commands = commands,
                SoundCommands = sounds,
                SpellEffects = spellEffects ?? (IReadOnlyList<RoutineSpellEffect>)Array.Empty<RoutineSpellEffect>(),
                Stance = stance,
                StartsGenerators = startsGenerators
            };
        }

        /// <summary>
        /// The model id a part model's <c>init</c> routine builds on: the first op 0x98 command's u32 at +0x08, or null
        /// when the routine has none (see <c>EntityModelLoader.FindBaseModel</c>, #608). *Inference* from the retail DATs:
        /// no reference documents this routine op.
        /// </summary>
        public static uint? FindBaseModel(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 0x20) return null;
            int p = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x14)) - 16;
            if (p < 0 || p >= payload.Length) return null;
            while (p + 8 <= payload.Length)
            {
                byte op = payload[p];
                if (op == OpEnd) break;
                int sizeBytes = Math.Max(1, BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
                if (op == OpBaseModel && sizeBytes >= 12 && p + 12 <= payload.Length)
                {
                    uint id = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(p + 8));
                    return id is > 0 and < 0x10000 ? id : null;
                }
                p += sizeBytes;
            }
            return null;
        }

        /// <summary>
        /// Flattens every routine in <paramref name="routines"/> that plays a clip, shows a hit or carries a reaction, following
        /// links into the same set (links to routines outside it, such as the shared <c>ROM/0/0</c> ones, are skipped). Clip
        /// references are kept only when <paramref name="clipExists"/> knows them. The weapon show / hide routines of
        /// <c>ROM/0/0</c> (<see cref="SharedWeaponRoutines"/>) are the exception: their changes are taken in. The ranged
        /// start / finish ops run the <c>lc</c> / <c>ls</c> routine their kind and <paramref name="rangeType"/> pick (<see cref="RangedRoutineName"/>).
        /// </summary>
        public static Dictionary<string, MotionRoutine> BuildAll(IReadOnlyDictionary<string, RawMotionRoutine> routines, Func<string, bool> clipExists,
            int rangeType = -1)
        {
            ArgumentNullException.ThrowIfNull(routines);
            ArgumentNullException.ThrowIfNull(clipExists);

            var result = new Dictionary<string, MotionRoutine>(StringComparer.Ordinal);
            foreach (var (name, _) in routines)
            {
                var built = Build(routines, name, clipExists, rangeType);
                if (built != null) result[name] = built;
            }
            return result;
        }

        /// <summary>
        /// How long a blocking link (0x3B / 0x3C) to <paramref name="child"/> waits: its own length plus what its own
        /// blocking links into <paramref name="routines"/> wait for, since each holds the rest of the child back as
        /// <see cref="Build"/> lays it out; and at least until the shared <c>ROM/0/0</c> <c>wash</c> / <c>waso</c> it waits on
        /// end, which last as long as their lock (<see cref="SharedControlLocks"/>, 60). Those do not push the child's later
        /// commands back, as <see cref="Build"/> lays them out: monster 1365's release <c>shso</c> waits on <c>waso</c> at
        /// tick 1 and still plays <c>ma3?</c> at 77, right after <c>ma2?</c>'s 77 ticks (*inference* from that authoring).
        /// <para>
        /// The work schedules of the fixed NPC models (<c>@scd</c>, #455) chain routines of length 0 with 0x3B: <c>@scd</c>
        /// chains <c>m000</c>, <c>m001</c>..., each chaining the work loop <c>l000</c> one, three or five times. Reading such
        /// a routine's own length (0) had every link start at once. *Inference* from the data.
        /// </para>
        /// <para>
        /// A spell's <c>main</c> waits on the caster's release (0x3C <c>shwh</c>), whose header says 1 tick and which then
        /// waits on <c>wash</c> (0x3B): 61 ticks in all, so the spell's target stages start about a second after the release
        /// does. Reading the header alone (1) started them 60 ticks early (#772: GordianXI 1.0-1.2 s ahead of retail in
        /// every filmed spell, LSB, West Sarutabaruta, 2026-12-02; Curaga's first light on the target 1.3-1.8 s ahead).
        /// <b>Beyond xi-tools</b>, which names 0x3B / 0x3C as waiting links but not what the wait counts.
        /// </para>
        /// </summary>
        public static int WaitTicks(RawMotionRoutine child, IReadOnlyDictionary<string, RawMotionRoutine> routines, int depth = 0)
        {
            ArgumentNullException.ThrowIfNull(child);
            ArgumentNullException.ThrowIfNull(routines);
            if (depth >= MaxLinkDepth) return child.TotalTicks;
            int shift = 0, sharedEnd = 0;
            foreach (var command in child.Commands)
            {
                if (command.Op is not (OpLinkWait or OpLinkActorWait) || command.Reference == child.Name) continue;
                if (routines.TryGetValue(command.Reference, out var grandchild)) shift += WaitTicks(grandchild, routines, depth + 1);
                else if (SharedControlLocks.ByName.TryGetValue(command.Reference, out int shared)) sharedEnd = Math.Max(sharedEnd, command.StartTick + shift + shared);
            }
            return Math.Max(child.TotalTicks + shift, sharedEnd);
        }

        /// <summary>Op 0x76 / 0x77's kind: the u32 at +0x08 (0 when the command is too short to carry it).</summary>
        internal static int ReadRangedKind(ReadOnlySpan<byte> command) =>
            command.Length >= 12 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(command.Slice(8)) : 0;

        /// <summary>
        /// The routine a ranged start (0x76) or finish (0x77) of kind <paramref name="kind"/> runs for a ranged slot of
        /// RangeType <paramref name="rangeType"/> (-1 for none), or empty:
        /// <list type="bullet">
        /// <item>kind 0, a ranged attack: <c>lc</c> / <c>ls</c> + the RangeType, <c>lc06</c> / <c>ls06</c> for a bow (#158);</item>
        /// <item>kind 1, a song: a wind or string instrument's <c>lc01</c> / <c>lc02</c>, else the singing <c>lc00</c> / <c>ls00</c>;</item>
        /// <item>kind 2, a geomancy spell: a handbell's <c>lc11</c>, else <c>lc10</c>, every weapon hidden.</item>
        /// </list>
        /// The kinds were read from the retail race bases (Hume male <c>ROM/27/82</c>, 2026-12-04): <c>calg</c> / <c>shlg</c>
        /// carry 0, <c>caso</c> / <c>shso</c> 1, <c>cage</c> / <c>shge</c> 2. Retail (LSB, a Hume male geomancer with no
        /// handbell casting Indi-Regen, 2026-12-04, #804) plays <c>lc10</c>'s chant sound and <c>ls10</c>'s release sound.
        /// The song's defaults follow the same rule (PROVISIONAL: a song with an instrument was not compared).
        /// <b>Beyond xi-tools</b>, which names the ops and the routines by RangeType but not the kind operand.
        /// </summary>
        public static string RangedRoutineName(bool finish, int kind, int rangeType)
        {
            int number = kind switch
            {
                0 => rangeType,
                1 => rangeType is 1 or 2 ? rangeType : 0,
                2 => rangeType is 10 or 11 ? rangeType : 10,
                _ => -1,
            };
            return number is >= 0 and < 100 ? (finish ? "ls" : "lc") + number.ToString("D2", System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        }

        /// <summary>
        /// Flattens one routine (see <see cref="BuildAll"/>); null when it has no clip, hit or reaction. A hit reached from a
        /// per-target block (<see cref="TargetSteps"/>; a link inside one carries the step on to everything it reaches) gives
        /// its step to <see cref="MotionRoutine.HitTargetStepTicks"/> when it is the first.
        /// </summary>
        public static MotionRoutine? Build(IReadOnlyDictionary<string, RawMotionRoutine> routines, string name, Func<string, bool> clipExists,
            int rangeType = -1)
        {
            if (!routines.TryGetValue(name, out var root)) return null;

            var segments = new List<MotionSegment>();
            var hits = new List<(int Tick, int Step)>();
            var weaponChanges = new List<WeaponVisibilityChange>();
            var controlLocks = new List<ControlLock>();
            int flinchTicks = 0, poseIndex = -1, poseTicks = 0;
            int end = Flatten(root, 0, 0, 0);

            // targetStep: the per-target step of the block the link reaching this routine was in (an outer block's wins), or 0.
            int Flatten(RawMotionRoutine routine, int baseTick, int depth, int targetStep)
            {
                int shift = 0; // blocking links push the rest of the routine back by the child's length
                int routineEnd = baseTick;
                foreach (var command in routine.Commands)
                {
                    int at = baseTick + command.StartTick + shift;
                    switch (command.Op)
                    {
                        case OpPlayClip:
                            string clip = command.Reference.TrimEnd('?').TrimEnd();
                            if (clip.Length > 0 && clipExists(clip))
                            {
                                segments.Add(new MotionSegment(clip, at, command.Duration, command.BlendInTicks, command.BlendOutTicks, command.Loops, command.Speed));
                            }
                            break;

                        case OpFlinchSource or OpFlinchTarget:
                            flinchTicks = Math.Max(flinchTicks, command.ReactionTicks);
                            break;

                        case OpPoseFlash:
                            poseIndex = command.PoseIndex;
                            poseTicks = command.ReactionTicks;
                            break;

                        case OpControlLock:
                            controlLocks.Add(new ControlLock(at, command.Duration));
                            break;

                        case OpShowHideWeapon:
                            if (command.WeaponSlot >= 0) weaponChanges.Add(new WeaponVisibilityChange(at, command.WeaponSlot, command.HideWeapon));
                            break;

                        case OpRangedStart or OpRangedFinish:
                            string ranged = RangedRoutineName(command.Op == OpRangedFinish, command.RangedKind, rangeType);
                            if (ranged.Length > 0 && depth < MaxLinkDepth && routines.TryGetValue(ranged, out var rangedChild))
                            {
                                routineEnd = Math.Max(routineEnd, Flatten(rangedChild, at, depth + 1, targetStep));
                            }
                            break;

                        default:
                            int step = targetStep != 0 ? targetStep : command.TargetStepTicks;
                            if (IsHitLink(command.Reference))
                            {
                                hits.Add((at, step));
                            }
                            else if (depth < MaxLinkDepth && command.Reference != routine.Name
                                     && routines.TryGetValue(command.Reference, out var child))
                            {
                                int childEnd = Flatten(child, at, depth + 1, step);
                                routineEnd = Math.Max(routineEnd, childEnd);
                                if (command.Op is OpLinkWait or OpLinkActorWait) shift += WaitTicks(child, routines);
                            }
                            else
                            {
                                if (SharedWeaponRoutines.ByName.TryGetValue(command.Reference, out var shared))
                                {
                                    foreach (var (slot, hide) in shared) weaponChanges.Add(new WeaponVisibilityChange(at, slot, hide));
                                }
                                if (SharedControlLocks.ByName.TryGetValue(command.Reference, out int lockTicks))
                                {
                                    controlLocks.Add(new ControlLock(at, lockTicks));
                                }
                            }
                            break;
                    }
                }
                return Math.Max(routineEnd, baseTick + routine.TotalTicks + shift);
            }

            if (segments.Count == 0 && hits.Count == 0 && flinchTicks == 0 && poseIndex < 0 && controlLocks.Count == 0) return null;

            segments.Sort((a, b) => a.StartTick.CompareTo(b.StartTick));
            hits.Sort();
            return new MotionRoutine
            {
                Name = name,
                TotalTicks = end,
                Segments = segments,
                HitTicks = hits.ConvertAll(h => h.Tick),
                HitTargetStepTicks = hits.Count > 0 ? hits[0].Step : 0,
                FlinchTicks = flinchTicks,
                PoseFlashIndex = poseIndex,
                PoseFlashTicks = poseTicks,
                // Stable by tick: changes at one tick apply in file order.
                WeaponChanges = weaponChanges.Count == 0 ? Array.Empty<WeaponVisibilityChange>() : weaponChanges.OrderBy(c => c.Tick).ToArray(),
                ControlLocks = controlLocks.Count == 0 ? Array.Empty<ControlLock>() : controlLocks.OrderBy(c => c.StartTick).ToArray()
            };
        }

        private static float ReadPositiveFloat(ReadOnlySpan<byte> span, float fallback)
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(span);
            return float.IsFinite(value) && value > 0f && value < 100000f ? value : fallback;
        }

        private static string ReadId(ReadOnlySpan<byte> span)
        {
            int end = span.IndexOf((byte)0);
            if (end < 0) end = span.Length;
            foreach (byte b in span.Slice(0, end))
            {
                if (b < 0x20 || b > 0x7E) return string.Empty;
            }
            return Encoding.ASCII.GetString(span.Slice(0, end));
        }
    }
}

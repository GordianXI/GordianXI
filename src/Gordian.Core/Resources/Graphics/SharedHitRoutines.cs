// src/Gordian.Core/Resources/Graphics/SharedHitRoutines.cs
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// The shared hit routines of <c>ROM/0/0.DAT</c> a melee or ranged hit runs (#328, #699): every swing links <c>dada</c>
    /// at its hit, which links <c>atpr</c> (the additional effect), <c>crtl</c> (the critical hit) and <c>dam0</c> (the
    /// target's reaction and spikes); a ranged attack links <c>ldad</c>, which links <c>atpr</c>, <c>daml</c> (the
    /// reaction) and <c>crtl</c>. They choose by conditional commands on action-result registers; this class evaluates them
    /// for one result and collects what they reach: sound commands (op 0x0A / 0x0B / 0x4A / 0x53 / 0x60, a 0x3D pointer
    /// name at +8), sound generators started with op 0x02 (a generator whose linked data is a 0x3D pointer), and the
    /// routines that spawn particle generators without choosing anything (<see cref="HitEffects"/>: the critical hit's
    /// <c>hi14</c> or <c>hi29</c>, an additional effect's <c>hit3</c>, the spikes' <c>sb00</c>), which the effect player then
    /// runs whole.
    /// <para>
    /// Conditionals (ops 0x64 / 0x67 / 0x69 / 0x6A / 0x6B) run through <see cref="RoutineConditions"/>, which holds their
    /// layout and the walker the effect and motion routine decoders use too.
    /// </para>
    /// <para>
    /// Registers, matched to the S2C 0x028 result fields (XiPackets world/server/0x0028) by the values the routines test
    /// (<b>Beyond XiPackets</b>): 0x28 <c>miss</c> (<c>dam0</c>: 0 → <c>damg</c>, 1 → <c>sway</c>, 2 → <c>gurd</c>, 3 →
    /// <c>pary</c>, 4 → <c>gur1</c>, the hit, miss, guard, parry and block reactions), 0x2B <c>info</c> (<c>crtl</c> tests
    /// bit 2: info 2 / 3 is a critical hit), 0x2F <c>proc_kind</c> (<c>atpr</c>: 0 → <c>wapr</c>, 1-23 → the additional
    /// effect hits <c>hit3</c>... in the order of XiPackets' proc list, Enfire first), 0x33 <c>react_kind</c> (<c>dam0</c>:
    /// 1-10 → the spikes <c>sb00</c>-<c>sb09</c>, 63 → <c>cnt0</c>, LandSandBoat's counter). 0x38 is not a result field
    /// (<see cref="Register"/>): set when the attacker is a player character, it makes <c>crtl</c> start <c>hi14</c> instead of
    /// <c>hi29</c>. Not known, read as 0: 0x3B (<c>damh</c> instead of <c>damg</c>). 0x3D (<c>nrm0</c>, the monster ready effect) reads
    /// 1 from retail's behaviour (<see cref="RoutineConditions.KnownRegisters"/>, #888). <c>daml</c> tests
    /// 0x28 too: 0 → <c>ldam</c>, 1 → <c>sway</c>, 2 → <c>gurd</c>, 3 → <c>pary</c> (read 2026-11-29, #699). Across every
    /// DAT of the install the routines test registers 0x28, 0x2B, 0x2D, 0x2F, 0x33, 0x38, 0x3A-0x3E and nothing else, and
    /// 0x38 only in <c>crtl</c> (scan of 2026-11-29).
    /// </para>
    /// </summary>
    public sealed class SharedHitRoutines
    {
        /// <summary>The routine every melee swing links at its hit.</summary>
        public const string MeleeHitRoutine = "dada";

        /// <summary>The routine a ranged attack links at its hit (#699).</summary>
        public const string RangedHitRoutine = "ldad";

        private const int MaxDepth = 6;
        private const byte OpGenerator = 0x02;
        private const byte OpLink = 0x03;
        private const byte OpLinkTarget = 0x09;
        private const byte OpLinkWait = 0x3B;

        private readonly record struct Command(string Name, RoutineConditions.Step Step)
        {
            public byte Op => Step.Op;
        }

        /// <summary>What one hit's routines reach: its sounds and its effect routines.</summary>
        private sealed record Reached(IReadOnlyList<int> Sounds, IReadOnlyList<SharedHitEffect> Effects);

        private static readonly Reached Nothing = new(Array.Empty<int>(), Array.Empty<SharedHitEffect>());

        /// <summary>One routine's walk: the registers, what it collects into, its link depth and which actor it runs on.</summary>
        private readonly record struct Walk(Func<int, int> Registers, List<int> Sounds, List<SharedHitEffect>? Effects, int Depth, bool OnTarget);

        private readonly Dictionary<string, Command[]> _routines;
        private readonly Func<string, int> _sound;
        private readonly Func<string, int> _generatorSound;
        private readonly ConcurrentDictionary<(string, int, int, int, int, int), Reached> _cache = new();
        private readonly ConcurrentDictionary<string, bool> _plainEffects = new(StringComparer.Ordinal);

        private SharedHitRoutines(Dictionary<string, Command[]> routines, Func<string, int> sound, Func<string, int> generatorSound)
        {
            _routines = routines;
            _sound = sound;
            _generatorSound = generatorSound;
        }

        /// <summary>Reads the routines and sounds of <c>ROM/0/0.DAT</c> (the first routine of each name counts).</summary>
        public static SharedHitRoutines Parse(ReadOnlySpan<byte> sharedDat)
        {
            var scene = EventSceneResource.Parse(sharedDat);
            var routines = new Dictionary<string, Command[]>(StringComparer.Ordinal);
            foreach (var header in DatSectionWalker.ReadHeaders(sharedDat))
            {
                if (header.RawTypeCode != 0x07 || routines.ContainsKey(header.DatId)) continue;
                if (header.DataOffset + header.DataSizeBytes > sharedDat.Length) continue;
                if (Decode(sharedDat.Slice(header.DataOffset, header.DataSizeBytes)) is { } commands) routines[header.DatId] = commands;
            }
            return new SharedHitRoutines(routines,
                name => scene.TryGetSound(name, out int id) ? id : 0,
                name => scene.TryGetGeneratorSound(name, out var g) ? g.SoundId : 0);
        }

        /// <summary>Builds from decoded routines (tests): <paramref name="routines"/> as raw section payloads by name.</summary>
        internal static SharedHitRoutines FromPayloads(IReadOnlyDictionary<string, byte[]> routines, Func<string, int> sound, Func<string, int> generatorSound)
        {
            var decoded = new Dictionary<string, Command[]>(StringComparer.Ordinal);
            foreach (var (name, payload) in routines)
            {
                if (Decode(payload) is { } commands) decoded[name] = commands;
            }
            return new SharedHitRoutines(decoded, sound, generatorSound);
        }

        /// <summary>Whether the file has routine <paramref name="name"/>.</summary>
        public bool HasRoutine(string name) => _routines.ContainsKey(name);

        /// <summary>
        /// The register values a result of <paramref name="attackerId"/>'s gives the shared routines (see the class remarks).
        /// 0x38 is 1 when the attacker is a player character (a server id below <see cref="PartyMember.FirstNonPlayerId"/>), so
        /// <c>crtl</c> starts <c>hi14</c> for a player's critical hit and <c>hi29</c> for anyone else's: a monster's, a pet's or
        /// a Trust's, on a player or a monster alike (retail, 2026-11-29, #699; no S2C 0x028 field follows it). The captures
        /// are in docs/design/audio.md (shared hit routines). <b>Beyond XiPackets</b>.
        /// </summary>
        public static int Register(int register, in CombatActionResult result, uint attackerId) => register switch
        {
            0x28 => (int)result.Resolution,
            0x2B => result.Info,
            0x2F => result.HasProc ? (int)result.ProcKind : 0,
            0x33 => result.HasReaction ? (int)result.ReactionKind : 0,
            0x38 => attackerId is > 0 and < PartyMember.FirstNonPlayerId ? 1 : 0,
            _ => RoutineConditions.KnownRegisters.TryGetValue((uint)register, out int known) ? known : 0,
        };

        /// <summary>
        /// The shared routine a result of <paramref name="category"/> links at its hit: <see cref="MeleeHitRoutine"/> for a
        /// melee swing, <see cref="RangedHitRoutine"/> for a ranged attack; null for the rest (spells, job abilities and
        /// weapon skills link <c>mdam</c>, which runs nothing: retail <c>ROM/0/0</c>, its only commands are 0x01 and 0x2B).
        /// </summary>
        public static string? HitRoutine(ActionCategory category) => category switch
        {
            ActionCategory.BasicAttack => MeleeHitRoutine,
            ActionCategory.RangedFinish => RangedHitRoutine,
            _ => null,
        };

        /// <summary>
        /// The target's own reaction routine the hit routine runs on it (op 0x09) for a result, or null for none. A melee
        /// hit's <c>dam0</c> picks <c>damg</c> (hit), <c>gurd</c> (guard), <c>pary</c> (parry) or <c>gur1</c> (block); a
        /// ranged hit's <c>daml</c> picks <c>ldam</c>, <c>gurd</c> or <c>pary</c> (#699, retail <c>ROM/0/0</c>). The
        /// reaction then runs the attacker's hit routine on it (<c>damg</c> / <c>gur1</c> → <c>chit</c>, <c>ldam</c> →
        /// <c>lhit</c>), which carries the weapon's hit sound and spark. A miss's <c>sway</c> is left out (not done). An
        /// unknown category (0) reads as melee; other categories run none (<see cref="HitRoutine"/>): round 1 of #328 played
        /// a hit's sounds when a Cure landed (in-game test D8).
        /// </summary>
        public static string? ReactionRoutine(ActionCategory category, ActionResolution resolution) => category switch
        {
            ActionCategory.None or ActionCategory.BasicAttack => resolution switch
            {
                ActionResolution.Hit => "damg",
                ActionResolution.Guard => "gurd",
                ActionResolution.Parry => "pary",
                ActionResolution.Block => "gur1",
                _ => null,
            },
            ActionCategory.RangedFinish => resolution switch
            {
                ActionResolution.Hit => "ldam",
                ActionResolution.Guard => "gurd",
                ActionResolution.Parry => "pary",
                _ => null,
            },
            _ => null,
        };

        /// <summary>
        /// The sounds a hit's shared routines play for <paramref name="result"/> (in file order, each a sound effect id),
        /// beside the reaction's own (<c>damg</c> and the attacker's <c>chit</c>, which the target's and attacker's models
        /// carry). Empty for a category with no hit routine (<see cref="HitRoutine"/>). Cached per distinct register values.
        /// <paramref name="attackerId"/> is the server id of the actor that scored the hit (<see cref="Register"/>).
        /// </summary>
        public IReadOnlyList<int> HitSounds(ActionCategory category, in CombatActionResult result, uint attackerId) =>
            Reach(category, result, attackerId).Sounds;

        /// <summary>
        /// The effect routines a hit's shared routines start for <paramref name="result"/>, in file order: a critical hit's
        /// <c>hi14</c> or <c>hi29</c>, an additional effect's <c>hit3</c>..., the spikes' <c>sb00</c>-<c>sb09</c> (run on
        /// the target, toward the attacker). Each is a routine that spawns particle generators and chooses nothing, so the
        /// effect player can run it whole; a normal hit reaches none (<c>atpr</c>'s <c>wapr</c> spawns no generator, #699).
        /// A player character's critical hit starts <c>hi14</c> and any other actor's <c>hi29</c>, by
        /// <paramref name="attackerId"/> (<see cref="Register"/>). The hit spark itself comes from the attacker's own routine
        /// (<see cref="ReactionRoutine"/>).
        /// </summary>
        public IReadOnlyList<SharedHitEffect> HitEffects(ActionCategory category, in CombatActionResult result, uint attackerId) =>
            Reach(category, result, attackerId).Effects;

        private Reached Reach(ActionCategory category, in CombatActionResult result, uint attackerId)
        {
            if (HitRoutine(category) is not { } routine) return Nothing;
            var key = (routine, Register(0x28, result, attackerId), Register(0x2B, result, attackerId), Register(0x2F, result, attackerId),
                Register(0x33, result, attackerId), Register(0x38, result, attackerId));
            if (_cache.TryGetValue(key, out var cached)) return cached;
            var copy = result;
            var sounds = new List<int>();
            var effects = new List<SharedHitEffect>();
            Run(routine, r => Register(r, copy, attackerId), sounds, effects, 0, onTarget: false);
            var reached = new Reached(sounds.Count == 0 ? Array.Empty<int>() : sounds.ToArray(),
                effects.Count == 0 ? Array.Empty<SharedHitEffect>() : effects.ToArray());
            _cache[key] = reached;
            return reached;
        }

        /// <summary>
        /// Runs routine <paramref name="name"/> with the given registers, collecting the sounds it reaches and, when
        /// <paramref name="effects"/> is not null, the effect routines it starts (<see cref="HitEffects"/>).
        /// </summary>
        private void Run(string name, Func<int, int> registers, List<int> sounds, List<SharedHitEffect>? effects, int depth, bool onTarget)
        {
            if (depth > MaxDepth || !_routines.TryGetValue(name, out var commands)) return;
            var runs = RoutineConditions.Runs(commands.Length, i => commands[i].Step, r => registers(r));
            var walk = new Walk(registers, sounds, effects, depth, onTarget);
            for (int i = 0; i < commands.Length; i++)
            {
                if (runs[i]) Execute(commands[i], walk);
            }
        }

        /// <summary>
        /// Follows a link into <paramref name="name"/> (on the other actor when <paramref name="onTarget"/> differs from the
        /// walk's). A routine the effect player can run whole (<see cref="IsPlainEffect"/>) is collected as an effect, and its
        /// own starts are not collected again; its sounds are.
        /// </summary>
        private void Follow(string name, in Walk walk, bool onTarget)
        {
            var effects = walk.Effects;
            if (effects != null && IsPlainEffect(name))
            {
                effects.Add(new SharedHitEffect(name, onTarget));
                effects = null;
            }
            Run(name, walk.Registers, walk.Sounds, effects, walk.Depth + 1, onTarget);
        }

        /// <summary>
        /// Whether routine <paramref name="name"/> spawns a particle generator (itself or through the routines it starts; a
        /// sound generator is not one) and chooses nothing on the way (no conditional, no op 0x09 on the other actor), so the
        /// effect player, which runs every command it meets, plays it as retail would. Cached per name.
        /// </summary>
        private bool IsPlainEffect(string name) => _plainEffects.GetOrAdd(name, n => Scan(n, 0) is { Spawns: true, Chooses: false });

        private (bool Chooses, bool Spawns) Scan(string name, int depth)
        {
            if (depth > MaxDepth || !_routines.TryGetValue(name, out var commands)) return (false, false);
            bool chooses = false, spawns = false;
            foreach (var c in commands)
            {
                if (c.Op is RoutineConditions.OpIf or RoutineConditions.OpElse or RoutineConditions.OpInstruction or OpLinkTarget)
                {
                    chooses = true;
                }
                else if (c.Op == OpGenerator)
                {
                    spawns |= _generatorSound(c.Name) == 0;
                }
                else if (c.Op is OpLink or OpLinkWait && c.Name != name)
                {
                    var child = Scan(c.Name, depth + 1);
                    chooses |= child.Chooses;
                    spawns |= child.Spawns;
                }
            }
            return (chooses, spawns);
        }

        /// <summary>What one command of a running branch does: a sound generator or sound command sounds, a link is followed.</summary>
        private void Execute(Command c, in Walk walk)
        {
            switch (c.Op)
            {
                case OpGenerator:
                    int generated = _generatorSound(c.Name);
                    if (generated > 0) walk.Sounds.Add(generated);
                    break;

                case OpLink or OpLinkWait:
                    Follow(c.Name, walk, walk.OnTarget);
                    break;

                case OpLinkTarget when c.Name.StartsWith("sb", StringComparison.Ordinal):
                    // 0x09 runs a routine on the other actor: dam0's spikes sb00-sb09 are shared routines; its damg /
                    // sway / gurd / cnt0 are the target's own, whose sounds and motion the reaction already plays.
                    Follow(c.Name, walk, !walk.OnTarget);
                    break;

                default:
                    if (RoutineSoundCollector.IsSoundOp(c.Op))
                    {
                        int id = _sound(c.Name);
                        if (id > 0) walk.Sounds.Add(id);
                    }
                    break;
            }
        }

        private static Command[]? Decode(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 0x20) return null;
            int p = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x14)) - 16;
            if (p < 0 || p >= payload.Length) return null;
            var commands = new List<Command>();
            while (p + 8 <= payload.Length)
            {
                byte op = payload[p];
                int size = Math.Max(1, BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
                if (op == 0) break;
                var command = payload.Slice(p, Math.Min(size, payload.Length - p));
                string name = op != RoutineConditions.OpInstruction && command.Length >= 12 ? ReadName(command.Slice(8, 4)) : string.Empty;
                commands.Add(new Command(name, RoutineConditions.Read(command)));
                p += size;
            }
            return commands.ToArray();
        }

        private static string ReadName(ReadOnlySpan<byte> span)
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

    /// <summary>
    /// An effect routine of <c>ROM/0/0</c> a hit starts (<see cref="SharedHitRoutines.HitEffects"/>, #699).
    /// </summary>
    /// <param name="Routine">The routine's name (<c>hi29</c>, <c>hit3</c>, <c>sb00</c>...).</param>
    /// <param name="OnTarget">
    /// Whether it runs on the hit's target with the attacker as its target (the spikes, started with op 0x09), rather than
    /// on the attacker toward the target.
    /// </param>
    public readonly record struct SharedHitEffect(string Routine, bool OnTarget);
}

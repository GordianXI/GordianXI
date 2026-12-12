// src/Gordian.Core/Animation/EventMotionBank.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Animation
{
    /// <summary>
    /// An event motion DAT (<c>mot_</c>): the gesture routines (Section 0x07: <c>tlk0</c>, <c>itl0</c>, <c>pas0</c>, ...)
    /// and the clips they play (Section 0x2B) that an event loads onto an entity with opcode 0x5B before playing one of
    /// them (XiEvents OpCodes/0x005B, ReadEventMotionRes; file ids in <see cref="MotionBankFileId"/>). The
    /// clips are authored for the skeleton of the models the event gives them to.
    /// </summary>
    public sealed class EventMotionBank
    {
        private readonly Dictionary<string, AnimationClip> _clips = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RawMotionRoutine> _raw = new(StringComparer.Ordinal);

        public EventMotionBank(int fileId, IEnumerable<AnimationClip> clips, IEnumerable<RawMotionRoutine> routines)
        {
            FileId = fileId;
            var all = new List<AnimationClip>(clips);
            foreach (var clip in all)
            {
                _clips[clip.Name] = clip;
                // Routines name a clip by its first three letters and a wildcard (tl1?), as on the models.
                if (clip.Name.Length >= 2 && clip.Name[^1] is >= '0' and <= '2') _clips.TryAdd(clip.Name[..^1], clip);
            }
            // A gesture is stored as body-region parts (tlk0 legs, tlk1 upper body with the weapon joints, tlk2 waist),
            // as on the fixed NPC models: the stem plays them together. With the legs part alone, Curilla's arms and
            // sheathed sword fell to the bind pose while she talked (#163, bank 140 = file 32244).
            foreach (var joined in EntityModelLoader.JoinBodyRegionParts(all)) _clips[joined.Name] = joined;
            foreach (var routine in routines)
            {
                if (routine.Name.Length > 0) _raw[routine.Name] = WithoutOwnGeneratorSounds(routine);
            }
            Routines = MotionRoutineDecoder.BuildAll(_raw, _clips.ContainsKey);
        }

        public int FileId { get; }

        /// <summary>
        /// <paramref name="routine"/> without the spawns (op 0x02) of its file's sound generators: an action presentation's
        /// are played from its effect routines (<see cref="ActionAsset.GeneratorSounds"/>), and counted again here they played
        /// twice (#805). Its kills (0x1E) stay, and the actor's own generators its links reach (a release's <c>ksng</c>) are
        /// the actor's routines, untouched.
        /// </summary>
        private static RawMotionRoutine WithoutOwnGeneratorSounds(RawMotionRoutine routine)
        {
            bool spawns = false;
            foreach (var command in routine.SoundCommands) spawns |= command.Op == 0x02;
            return !spawns ? routine : routine with { SoundCommands = routine.SoundCommands.Where(c => c.Op != 0x02).ToArray() };
        }

        /// <summary>The bank's routines, flattened against its own clips.</summary>
        public IReadOnlyDictionary<string, MotionRoutine> Routines { get; }

        public IReadOnlyDictionary<string, AnimationClip> Clips => _clips;

        /// <summary>The bank's routines as read, before links are followed (an action presentation links the actor's own).</summary>
        internal IReadOnlyDictionary<string, RawMotionRoutine> RawRoutines => _raw;

        /// <summary>
        /// Whether routine <paramref name="name"/>, or a routine of this bank it starts (op 0x03 / 0x3B), plays a clip (op 0x05),
        /// wherever the clip comes from: a cutscene scene file's routines name the actor's own clips (Northern San d'Oria 898's
        /// 70609 <c>star</c> starts <c>mot0</c>, which plays the crafter's <c>ri0?</c>; #238).
        /// </summary>
        public bool PlaysClip(string name) => FirstClipTick(name) >= 0;

        /// <summary>The routine tick its first clip (op 0x05) starts at, through the routines it starts; -1 when it plays none.</summary>
        public int FirstClipTick(string name) => FirstClipTick(name, 0);

        private int FirstClipTick(string name, int depth)
        {
            if (depth > 4 || !_raw.TryGetValue(name, out var routine)) return -1;
            int first = -1;
            foreach (var command in routine.Commands)
            {
                int tick = -1;
                if (command.Op == 0x05) tick = command.StartTick;
                else if (command.Op is 0x03 or 0x3B && command.Reference != name && FirstClipTick(command.Reference, depth + 1) is >= 0 and var inner)
                {
                    tick = command.StartTick + inner;
                }
                if (tick >= 0 && (first < 0 || tick < first)) first = tick;
            }
            return first;
        }

        /// <summary>
        /// Routine <paramref name="name"/> built on <paramref name="model"/> (<see cref="BuildOnModel"/>) with its clips moved to
        /// start at tick 0: a scene routine's clip plays partway through it (70609's <c>stop</c> stands the crafter up at tick
        /// 271), and the event dialog starts the gesture at that tick, as an event gesture's first clip starts at once.
        /// </summary>
        public MotionRoutine? BuildClipsOnModel(EntityModel model, string name)
        {
            var built = BuildOnModel(model, name);
            if (built == null || built.Segments.Count == 0 || built.FirstClipTick <= 0) return built;
            int shift = built.FirstClipTick;
            var segments = new List<MotionSegment>(built.Segments.Count);
            foreach (var segment in built.Segments) segments.Add(segment with { StartTick = segment.StartTick - shift });
            var locks = new List<ControlLock>(built.ControlLocks.Count);
            foreach (var controlLock in built.ControlLocks)
            {
                if (controlLock.EndTick <= shift) continue;
                int start = Math.Max(0, controlLock.StartTick - shift);
                locks.Add(new ControlLock(start, controlLock.EndTick - shift - start));
            }
            return new MotionRoutine { Name = built.Name, TotalTicks = Math.Max(0, built.TotalTicks - shift), Segments = segments, ControlLocks = locks };
        }

        /// <summary>
        /// The bank's routines as one action plays them, with what they give per actor model, cached for
        /// <see cref="ActionAsset.MainRoutine"/>: on the authored clock for an action on one target, on the faster clock of
        /// an action on several (<see cref="Scaled"/>, <see cref="TargetPasses.SeveralTargetsTimeScale"/>, #773), or with its
        /// links to the target's routines run on the actor for an action on itself (<see cref="OnItself"/>, #812).
        /// </summary>
        private sealed class View
        {
            /// <summary>The routines it reads: the bank's own, or <see cref="OnItself"/>'s for an action on itself.</summary>
            public required IReadOnlyDictionary<string, RawMotionRoutine> Raw;
            /// <summary>Whether what it gives is on a several-target presentation's clock (<see cref="TargetPasses.ScaleTicks"/>).</summary>
            public bool Scaled;
            public readonly System.Runtime.CompilerServices.ConditionalWeakTable<EntityModel, MotionRoutine?[]> OnModel = new();
            public readonly System.Runtime.CompilerServices.ConditionalWeakTable<EntityModel, IReadOnlyList<RoutineSoundCue>> Sounds = new();
            public readonly System.Runtime.CompilerServices.ConditionalWeakTable<EntityModel, IReadOnlyList<RoutineEffectCue>> Effects = new();
        }

        private View? _oneTarget;
        private View? _severalTargets;
        private View? _onItself;

        /// <summary>
        /// The view an action plays, made once per bank: the render thread and the network thread (the level-change sounds,
        /// <c>GameAudioService</c>) both ask, and a second view would hold second copies of the cached routines, which the
        /// sound and effect trackers match by reference.
        /// </summary>
        private View ViewFor(bool severalTargets, bool onItself = false) => onItself
            ? System.Threading.LazyInitializer.EnsureInitialized(ref _onItself, () => new View { Raw = OnItself(_raw) })
            : severalTargets
                ? System.Threading.LazyInitializer.EnsureInitialized(ref _severalTargets, () => new View { Raw = _raw, Scaled = true })
                : System.Threading.LazyInitializer.EnsureInitialized(ref _oneTarget, () => new View { Raw = _raw });

        /// <summary>
        /// The routines as an action whose actor is its own target plays them on the actor: each op 0x09 link, which runs a
        /// routine on the action's other actor, also runs it on the actor's body, as a plain link (op 0x03) at the same tick.
        /// A KO'd character accepting a Raise is the one such action (#812): Raise's <c>main</c> (file 3311) runs the
        /// character's get-up <c>stnd</c> with op 0x09 at tick 29, and the retail client stands the raised character up on
        /// that clock (retail client on LandSandBoat, 2026-12-05: its body rises 1.75-2.0 s after the 0x028, the
        /// presentation's rainbow wings at 1.25 s, its flash at 2 s). Among the 1,099 spell presentations only 496, 511, 512
        /// and 847 call <c>stnd</c> that way (LandSandBoat sends 511, 512 and 496 for Raise, Raise II and Raise III; 496 calls it
        /// at tick 64), and op 0x09 calls nothing else there but the hit <c>mdam</c> (scan of the retail
        /// DATs, 2026-12-05). The sound commands are kept as read, so the action's sounds and effects (collected from them) are
        /// those of the one-target view.
        /// </summary>
        private static IReadOnlyDictionary<string, RawMotionRoutine> OnItself(Dictionary<string, RawMotionRoutine> raw)
        {
            var result = new Dictionary<string, RawMotionRoutine>(raw.Count, StringComparer.Ordinal);
            foreach (var (name, routine) in raw)
            {
                var links = routine.SoundCommands.Where(c => c.Op == MotionRoutineDecoder.OpLinkTarget && c.Name.Length > 0)
                    .Select(c => new MotionRoutineCommand(MotionRoutineDecoder.OpLink, c.StartTick, 0, c.Name, 0, 0, 0, 1f, -1, 0))
                    .ToArray();
                result[name] = links.Length == 0 ? routine : routine with
                {
                    Commands = routine.Commands.Concat(links).OrderBy(c => c.StartTick).ToArray(),
                };
            }
            return result;
        }

        /// <summary>
        /// Routine <paramref name="name"/> flattened for one actor: links reach the bank's routines first, then the actor's
        /// own (a spell's <c>main</c> runs the caster's release <c>shwh</c>, a monster move its <c>stnm</c>), and clip
        /// references resolve against the bank's clips, then the actor's (a job ability's <c>cm0?</c> is the actor's).
        /// With <paramref name="severalTargets"/>, as an action on several targets plays it: its results and every clip's
        /// start come on the faster clock (<see cref="TargetPasses.SeveralTargetsTimeScale"/>, #773, #888), and the bank's own
        /// clips play faster too, while the actor's own clips keep their length; with <paramref name="onItself"/>, as an action on its own actor plays it
        /// (<see cref="OnItself"/>). Null when it plays no clip, hit or reaction. Cached per model, for <see cref="ActionAsset.MainRoutine"/> only.
        /// </summary>
        public MotionRoutine? BuildOnModel(EntityModel model, string name, bool severalTargets = false, bool onItself = false)
        {
            ArgumentNullException.ThrowIfNull(model);
            var view = ViewFor(severalTargets, onItself);
            // GetValue hands every thread the one stored routine: the trackers match the playing routine by reference.
            return name == ActionAsset.MainRoutine ? view.OnModel.GetValue(model, m => [Build(view, m, name)])[0] : Build(view, model, name);
        }

        private MotionRoutine? Build(View view, EntityModel model, string name)
        {
            var lookup = new LayeredRoutines(view.Raw, model.RawMotionRoutines);
            int joints = model.Skeleton?.Joints.Count ?? int.MaxValue;
            var built = MotionRoutineDecoder.Build(lookup, name,
                clip => _clips.TryGetValue(clip, out var own) ? FitsSkeleton(own, joints) : model.Animations.ContainsKey(clip), model.RangedType);
            // On the several-target clock every clip starts on it, and the presentation's own clips also play faster; the
            // actor's own (a linked release) keep their length, so the steps stay in start order.
            return built != null && view.Scaled
                ? built.Retimed(TargetPasses.ScaleTicks, s => _clips.ContainsKey(s.ClipName)
                    ? TargetPasses.ScaleSegment(s)
                    : s with { StartTick = TargetPasses.ScaleTicks(s.StartTick) })
                : built;
        }

        /// <summary>
        /// Whether a bank clip can play on a skeleton of <paramref name="joints"/> joints: a clip keying a joint the skeleton
        /// lacks is authored for another one (a monster move file of another family) and would tear the model apart.
        /// </summary>
        internal static bool FitsSkeleton(AnimationClip clip, int joints)
        {
            foreach (int joint in clip.Tracks.Keys)
            {
                if (joint >= joints) return false;
            }
            return true;
        }

        /// <summary>
        /// The sounds routine <see cref="ActionAsset.MainRoutine"/> plays on an actor, through the bank's routines and then
        /// the actor's (a weapon skill's own sound commands, the release's swish of a spell), on the routine clock; with
        /// <paramref name="severalTargets"/>, on the faster clock of an action on several targets
        /// (<see cref="TargetPasses.Scaled(IReadOnlyList{RoutineSoundCue})"/>, #773); cached per model. Generators that play a
        /// sound (the audio generators of spells and job abilities) are not included.
        /// </summary>
        public IReadOnlyList<RoutineSoundCue> GetSoundsOnModel(EntityModel model, string name, bool severalTargets = false)
        {
            ArgumentNullException.ThrowIfNull(model);
            var view = ViewFor(severalTargets);
            IReadOnlyList<RoutineSoundCue> Collect(EntityModel m)
            {
                var cues = RoutineSoundCollector.Collect(new LayeredRoutines(_raw, m.RawMotionRoutines), name, rangeType: m.RangedType);
                return view.Scaled ? TargetPasses.Scaled(cues) : cues;
            }
            return name == ActionAsset.MainRoutine ? view.Sounds.GetValue(model, Collect) : Collect(model);
        }

        /// <summary>
        /// The shared effect routines and spell effects routine <see cref="ActionAsset.MainRoutine"/> starts on an actor,
        /// through the bank's routines and then the actor's (a weapon skill's <c>eis1</c>, a spell's release <c>shwh</c> with
        /// its <c>stwh</c> / <c>eis4</c>), and the actor's own effect routines they reach (<see cref="RoutineEffectCue.IsModelRoutine"/>);
        /// with <paramref name="severalTargets"/>, on the faster clock of an action on several targets
        /// (<see cref="TargetPasses.Scaled(IReadOnlyList{RoutineEffectCue})"/>, #773); cached per model. The bank's own
        /// generators are played from its effect routines, so its routines are left out.
        /// </summary>
        public IReadOnlyList<RoutineEffectCue> GetEffectsOnModel(EntityModel model, string name, bool severalTargets = false)
        {
            ArgumentNullException.ThrowIfNull(model);
            var view = ViewFor(severalTargets);
            IReadOnlyList<RoutineEffectCue> Collect(EntityModel m)
            {
                IReadOnlyList<RoutineEffectCue> cues = RoutineEffectCollector.Collect(new LayeredRoutines(_raw, m.RawMotionRoutines), name, rangeType: m.RangedType)
                    .Where(cue => !(cue.IsModelRoutine && _raw.ContainsKey(cue.Routine))).ToArray();
                return view.Scaled ? TargetPasses.Scaled(cues) : cues;
            }
            return name == ActionAsset.MainRoutine ? view.Effects.GetValue(model, Collect) : Collect(model);
        }

        /// <summary>
        /// How long a blocking link (0x3B / 0x3C) to routine <paramref name="name"/> waits on an actor, its links reaching the
        /// bank's routines first, then the actor's (<see cref="MotionRoutineDecoder.WaitTicks"/>): a spell's <c>main</c> waits
        /// 61 ticks on Hume male's release <c>shwh</c> (#772). 0 when neither has it.
        /// </summary>
        public int GetWaitTicksOnModel(EntityModel model, string name)
        {
            ArgumentNullException.ThrowIfNull(model);
            var lookup = new LayeredRoutines(_raw, model.RawMotionRoutines);
            return lookup.TryGetValue(name, out var routine) ? MotionRoutineDecoder.WaitTicks(routine, lookup) : 0;
        }

        /// <summary>
        /// How long the bank's effect routines wait on a link (op 0x3C) to the actor's routine of a name, for the walkers of
        /// its scene routines (the effect player, the audio generators): <see cref="GetWaitTicksOnModel"/> on
        /// <paramref name="model"/>, in authored ticks. An action on several targets waits too, on its faster clock
        /// (<see cref="TargetPasses.SeveralTargetsTimeScale"/>, #773).
        /// </summary>
        public Func<string, int> ActorWaitOnModel(EntityModel model)
        {
            ArgumentNullException.ThrowIfNull(model);
            return name => GetWaitTicksOnModel(model, name);
        }

        /// <summary>Two routine sets read as one, the first winning a name both have.</summary>
        private sealed class LayeredRoutines : IReadOnlyDictionary<string, RawMotionRoutine>
        {
            private readonly IReadOnlyDictionary<string, RawMotionRoutine> _first;
            private readonly IReadOnlyDictionary<string, RawMotionRoutine> _second;

            public LayeredRoutines(IReadOnlyDictionary<string, RawMotionRoutine> first, IReadOnlyDictionary<string, RawMotionRoutine> second)
            {
                _first = first;
                _second = second;
            }

            public RawMotionRoutine this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

            public IEnumerable<string> Keys
            {
                get
                {
                    foreach (var key in _first.Keys) yield return key;
                    foreach (var key in _second.Keys)
                    {
                        if (!_first.ContainsKey(key)) yield return key;
                    }
                }
            }

            public IEnumerable<RawMotionRoutine> Values
            {
                get
                {
                    foreach (var key in Keys) yield return this[key];
                }
            }

            public int Count
            {
                get
                {
                    int count = _first.Count;
                    foreach (var key in _second.Keys)
                    {
                        if (!_first.ContainsKey(key)) count++;
                    }
                    return count;
                }
            }

            public bool ContainsKey(string key) => _first.ContainsKey(key) || _second.ContainsKey(key);

            public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out RawMotionRoutine value) =>
                _first.TryGetValue(key, out value) || _second.TryGetValue(key, out value);

            public IEnumerator<KeyValuePair<string, RawMotionRoutine>> GetEnumerator()
            {
                foreach (var key in Keys) yield return new KeyValuePair<string, RawMotionRoutine>(key, this[key]);
            }

            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>Reads a bank from its DAT; null when it has no routines.</summary>
        public static EventMotionBank? Parse(ReadOnlySpan<byte> file, int fileId)
        {
            var container = EntityModelLoader.ParseDatContainer(file, $"EventMotion_{fileId}");
            if (container.Routines.Count == 0) return null;
            return new EventMotionBank(fileId, container.Animations, container.Routines);
        }

        /// <summary>
        /// The two DATs of a 0x66 motion package (XiEvents OpCodes/0x005B, ReadTpcEventMotionRes; called a package, as in
        /// xi-tools, which gives Cornelia's <c>kka0</c> as package 12). Located in the retail DATs (2026-10-01): file
        /// 32360 + 2n holds package n with the waist part (the gestures' parts 0 and 1 and their routines in one folder,
        /// part 2 in another; file 32361 + 2n is a twin, presumably for robe bodies as with the emotes), and file 32712 + n
        /// holds it without the waist part. Some packages are only in the second (29, the Royal Knights' talk: 32418 is
        /// empty, 32741 has it). Every package whose few gestures pin it down (17, 22, 24, 25, 43, 51, 54, 57, 62, 63 over
        /// all zones' 0x66 uses) has them at both places. The San d'Oria packages (20, 21, 29) are authored for the Elvaan
        /// skeleton. These two tables hold packages 0-69 only: from 70 on see <see cref="PackageFiles"/>.
        /// </summary>
        public static (int WithWaist, int WithoutWaist) PackageFileIds(int package) => (32360 + 2 * package, 32712 + package);

        /// <summary>The first package of the race sets tables (<see cref="RaceSetFileBase"/>).</summary>
        public const int FirstRaceSetPackage = 70;

        /// <summary>One past the last package of the race sets tables (<see cref="ThirdRaceSetFileBase"/>).</summary>
        public const int RaceSetPackageEnd = 280;

        /// <summary>
        /// Packages 70-139 are file 61171 + n, ten per player race: 70-79 Hume male, 80-89 Hume female, 90-99 Elvaan male,
        /// 100-109 Elvaan female, 110-119 Tarutaru, 120-129 Mithra, 130-139 Galka, the same kinds of gesture at the same
        /// place in each ten (n0 <c>atp0</c> / <c>atp1</c> / <c>ec00</c>..., n1 <c>pas0</c> / <c>llz0</c>, n3 <c>dak0</c>-<c>dak3</c>, n4
        /// <c>pia0</c>-<c>pia2</c> ...). Located in the retail DATs (2026-10-03, #209): of the 1,264 uses of a literal
        /// package 70-139 in the event scripts of zones 0-299, 1,220 name a routine of that file and none one of 32360 + 2n
        /// or 32712 + n, which hold other gestures there (32500, package 70 by the first table, has <c>afr0</c> / <c>ure0</c>);
        /// the other 44 name routines found in none of the three.
        /// Port Jeuno 324 gives the player <c>atp0</c> from package skeleton slot · 10 + 70 at the cut to the front shot
        /// under the flash in the sky: a stand with the face tilted 28 degrees up, held, as the maintainer's retail recording
        /// shows (about 1:17-1:21).
        /// </summary>
        public const int RaceSetFileBase = 61171;

        /// <summary>
        /// Packages 140-209 are file 87685 + n (87825 = ROM/293/99 to 87894 = ROM/294/40), the second race sets table with
        /// the same ten-per-race layout as the first (140-149 Hume male ... 200-209 Galka): n0 <c>mab0</c> / <c>mab1</c> /
        /// <c>orz0</c> / <c>mal0</c>..., n1 <c>kiz0</c>-<c>kiz3</c> / <c>oou0</c>-<c>oou2</c>, n2 <c>kru0</c>-<c>kru2</c> /
        /// <c>mou0</c> / <c>slo0</c>, n3 <c>hnd0</c> / <c>wnd0</c>, n4 <c>uku0</c> / <c>bun0</c> / <c>mag0</c>, n5 <c>tri0</c> /
        /// <c>syo0</c>, n6 <c>fyu0</c> / <c>met0</c>, n9 the race's talk set <c>tlk0</c> / <c>tlk1</c> (149 adds <c>thk0</c> /
        /// <c>thk1</c> / <c>sas0</c> / <c>ude0</c>); n7 and n8 vary (148 <c>bed0</c>-<c>bed2</c>, 158 <c>tla0</c>-<c>tla2</c>,
        /// 198 <c>tob0</c>-<c>tob2</c>). Their waist parts (clips <c>...2</c>, no routines) are 70 files on (87895 + n - 140)
        /// and again at 87965 + n - 140, presumably for robe bodies; neither is read. Located in the retail DATs
        /// (2026-10-03, #228) by matching the routine names the scripts ask for against every DAT of the file table: of
        /// the 2,236 uses of a literal package 140-209 in zones 0-299, 2,233 name a routine of this file.
        /// </summary>
        public const int SecondRaceSetFileBase = 87685;

        /// <summary>
        /// Packages 210-279 are file 102029 + n (102239 = ROM/339/41 to 102308 = ROM/339/110), the third race sets table,
        /// ten per race again: n0 <c>uku0</c>-<c>uku2</c> / <c>gek0</c>, n1 <c>ihe0</c> / <c>tob0</c>, n2 <c>wlk0</c> /
        /// <c>wlk1</c> / <c>run0</c> / <c>run1</c> / <c>fra0</c> / <c>fra1</c>, n3 <c>fyu0</c>-<c>fyu3</c>, n4 <c>mae0</c> /
        /// <c>mae1</c> / <c>hav0</c> / <c>ed01</c> / <c>ed02</c>, n5 <c>jyo0</c>; n6-n9 are empty placeholders (48 bytes).
        /// Waist parts at 102309 on, not read. Used by the Rhapsodies finale scenes (Desuetia - Empyreal Paradox,
        /// Reisenjima Sanctorium) and Empyreal Paradox. Same scan as <see cref="SecondRaceSetFileBase"/>: 102 of the 104
        /// uses of a literal package 210-279 name a routine of this file (the other two ask package 238, an empty file,
        /// for <c>tlk0</c>).
        /// </summary>
        public const int ThirdRaceSetFileBase = 102029;

        /// <summary>The file of race sets package <paramref name="package"/> (70-279), or -1 outside the three tables.</summary>
        public static int RaceSetFileId(int package) => package switch
        {
            >= FirstRaceSetPackage and < 140 => RaceSetFileBase + package,
            >= 140 and < 210 => SecondRaceSetFileBase + package,
            >= 210 and < RaceSetPackageEnd => ThirdRaceSetFileBase + package,
            _ => -1,
        };

        /// <summary>
        /// The DATs that may hold 0x66 motion package <paramref name="package"/> (XiEvents OpCodes/0x005B,
        /// ReadTpcEventMotionRes), in the order to try them: for 0-69 the first and second tables
        /// (<see cref="PackageFileIds"/>), for 70-279 the three race sets tables (<see cref="RaceSetFileId"/>). From 280
        /// on the scripts' numbers are 0x5B bank numbers (<see cref="MotionBankFileId"/>): the nine
        /// such packages in zones 0-299 (337, 483, 627, 1310, 1443, 2134, 2158, 2161, 2404; 25 uses) name routines that
        /// eight of those bank files hold, several of them rare (1443's <c>tla0</c> / <c>tla1</c> / <c>tlb0</c> / <c>tlb1</c>
        /// at 57788, 2158's <c>sai1</c> at 61897, 627's <c>won2</c> / <c>wof2</c> at 49762). Whether retail plays them or
        /// ignores the package is not verified (#228); the file is read so the gesture the author named plays.
        /// </summary>
        public static int[] PackageFiles(int package)
        {
            if (package < 0) return [];
            if (package < FirstRaceSetPackage)
            {
                var (withWaist, withoutWaist) = PackageFileIds(package);
                return [withWaist, withoutWaist];
            }
            return package < RaceSetPackageEnd ? [RaceSetFileId(package)] : [MotionBankFileId(package)];
        }

        /// <summary>How many 60 Hz frames a routine of the bank plays (one pass of a looping one), 0 when it has none.</summary>
        public int GetRoutineFrames(string name) =>
            Routines.TryGetValue(name, out var routine) ? EntityAnimationState.OnePassTicks(routine) : 0;

        /// <summary>
        /// The event motion DAT of 0x5B's resource number (XiEvents OpCodes/0x005B, ReadEventMotionRes): 32104 + n below
        /// 512, then 49135 + n, 56345 + n (from 1024), 59739 + n (from 2048) and 66339 + n (from 3072).
        /// </summary>
        public static int MotionBankFileId(int resource) => resource switch
        {
            < 512 => resource + 32104,
            < 1024 => resource + 49135,
            < 2048 => resource + 56345,
            < 3072 => resource + 59739,
            _ => resource + 66339,
        };
    }
}

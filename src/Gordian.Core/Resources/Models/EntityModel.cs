// src/Gordian.Core/Resources/Models/EntityModel.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Tables;

namespace Gordian.Core.Resources.Models
{
    /// <summary>
    /// Complete assembled 3D entity model containing skeletal hierarchy,
    /// baked bind-pose submeshes, and texture palettes.
    /// Clean-room implementation referencing FFXI entity model specifications.
    /// </summary>
    public sealed class EntityModel
    {
        public string Name { get; set; } = string.Empty;
        public Skeleton? Skeleton { get; set; }
        public List<AnimatedMeshGroup> AnimatedMeshGroups { get; } = new();
        public Dictionary<string, DecodedTexture> Textures { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// The actor's clips by name. A player model shares its motion set's dictionary with every model of the same race
        /// and weapons (#573, <see cref="ShareMotionsFrom"/>), so it is not changed once the model is built.
        /// </summary>
        public Dictionary<string, AnimationClip> Animations { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyDictionary<int, int>? ParentOverrides { get; set; }


        /// <summary>
        /// The actor's motion routines by name (Section 0x07 of its model and motion packs, flattened for playback), e.g.
        /// the swings <c>ati0</c>-<c>ati2</c>, the chant <c>cabk</c>, the reactions <c>damg</c> and <c>gurd</c>.
        /// </summary>
        public Dictionary<string, MotionRoutine> MotionRoutines { get; private set; } = new(StringComparer.Ordinal);

        /// <summary>The raw routines <see cref="MotionRoutines"/> is built from; a later source replaces a same-named one.</summary>
        internal Dictionary<string, RawMotionRoutine> RawMotionRoutines { get; private set; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The shared gear parts a player model is drawn from (#573): its <see cref="AnimatedMeshGroups"/> are theirs, less
        /// the pieces its gear hides. Empty for a model built from one DAT.
        /// </summary>
        public IReadOnlyList<CharacterPart> Parts { get; internal set; } = Array.Empty<CharacterPart>();

        /// <summary>The shared motion set the model plays (#573, <see cref="ShareMotionsFrom"/>), or null when it has its own.</summary>
        internal EntityModel? MotionSet { get; private set; }

        /// <summary>
        /// Plays <paramref name="motionSet"/>'s clips and routines instead of its own (#573): the dictionaries and the routine
        /// sound and effect caches are shared, not copied, along with the fields the motions decide (ranged type, dual wield,
        /// the weapon slots <c>init</c> hides).
        /// </summary>
        internal void ShareMotionsFrom(EntityModel motionSet)
        {
            MotionSet = motionSet;
            Animations = motionSet.Animations;
            RawMotionRoutines = motionSet.RawMotionRoutines;
            MotionRoutines = motionSet.MotionRoutines;
            _routineEffects = motionSet._routineEffects;
            _routineSounds = motionSet._routineSounds;
            _offHandSounds = motionSet._offHandSounds;
            RangedType = motionSet.RangedType;
            IsDualWielding = motionSet.IsDualWielding;
            DefaultHiddenWeaponSlots = motionSet.DefaultHiddenWeaponSlots;
        }

        /// <summary>
        /// On a motion set: its routines from the race DAT alone, before any part's or pack's (#573).
        /// </summary>
        internal IReadOnlyDictionary<string, RawMotionRoutine>? BaseRoutines { get; set; }

        /// <summary>
        /// On a motion set: the routines its motion packs added or replaced over <see cref="BaseRoutines"/> (battle, dual
        /// wield, chair; #573), which win over a part's routines of the same name as they always did.
        /// </summary>
        internal IReadOnlyDictionary<string, RawMotionRoutine>? PackRoutines { get; set; }

        /// <summary>
        /// Plays <paramref name="motionSet"/>'s clips with routines of its own (#573): a face's voice routines, a body's
        /// damage sound and a weapon's swing and draw sounds make nearly every character's routines different, while
        /// its clips are the set's. <paramref name="routines"/> is the race's routines, then the parts', then the set's pack
        /// routines; <paramref name="hiddenWeaponSlots"/> what <c>init</c> hides with the parts' routines.
        /// </summary>
        internal void ShareClipsFrom(EntityModel motionSet, Dictionary<string, RawMotionRoutine> routines, int hiddenWeaponSlots, int rangedType)
        {
            MotionSet = motionSet;
            Animations = motionSet.Animations;
            RawMotionRoutines = routines;
            IsDualWielding = motionSet.IsDualWielding;
            DefaultHiddenWeaponSlots = hiddenWeaponSlots;
            RangedType = rangedType;
            RebuildMotionRoutines();
        }

        /// <summary>
        /// <paramref name="motionSet"/> for a character with a ranged weapon of RangeType <paramref name="rangedType"/> (#158,
        /// #573): the same clips and routines, flattened for that type (its <c>calg</c> / <c>shlg</c>, and a song's or geomancy
        /// spell's chant and release, reach <c>lc&lt;NN&gt;</c> / <c>ls&lt;NN&gt;</c>), with its own sound and effect caches.
        /// </summary>
        internal static EntityModel WithRangedType(EntityModel motionSet, int rangedType)
        {
            var variant = new EntityModel { Name = $"{motionSet.Name}_Ranged{rangedType}", Skeleton = motionSet.Skeleton, IsCharacter = motionSet.IsCharacter };
            variant.ShareMotionsFrom(motionSet);
            variant.RangedType = rangedType;
            variant.MotionRoutines = MotionRoutineDecoder.BuildAll(variant.RawMotionRoutines, clip => variant.Animations.ContainsKey(clip), rangedType);
            // Its own caches: the sounds and effects of lc / ls routines depend on the RangeType (#804).
            variant._routineSounds = new(StringComparer.Ordinal);
            variant._offHandSounds = new(StringComparer.Ordinal);
            variant._routineEffects = new(StringComparer.Ordinal);
            variant._offHandEffects = new(StringComparer.Ordinal);
            return variant;
        }

        /// <summary>
        /// Set when the resource manager drops the model from its cache (#573): holders of copies built from it (the GPU
        /// cache) free them at once instead of waiting for them to idle out.
        /// </summary>
        public bool IsReleased { get; internal set; }

        /// <summary>
        /// The equipped ranged weapon's RangeType (its DAT's Info byte 14: 1 wind instrument, 2 string instrument,
        /// 3 marksmanship, 4 / 5 throwing, 6 archery, 10 / 11 handbell), which picks the <c>lc&lt;NN&gt;</c> / <c>ls&lt;NN&gt;</c> routines a
        /// ranged attack plays; -1 without one.
        /// </summary>
        public int RangedType { get; set; } = -1;

        /// <summary>
        /// Bit mask of the weapon slots (bit n = the <c>wepN</c> meshes) hidden while no routine says otherwise: what the
        /// model's <c>init</c> routine hides. A PC's <c>init</c> links <c>hwpc</c>, so its ranged weapon (slot 2) is hidden
        /// until a ranged attack shows it.
        /// </summary>
        public int DefaultHiddenWeaponSlots { get; set; }

        /// <summary>
        /// Whether the character fights with the dual-wield motion packs (#308): a sub weapon held in the left hand, both
        /// weapons of types with a dual-wield pack. Its off-hand hits (S2C 0x028 <c>sub_kind</c> 1) play the off-hand
        /// pack's <c>bti*</c> and moving <c>btf0</c> / <c>btb0</c> / <c>btl0</c> / <c>btr0</c>.
        /// </summary>
        public bool IsDualWielding { get; set; }

        /// <summary>
        /// Whether the model is a player character assembled from a race and gear (<c>AssembleCharacter</c>), whose melee
        /// swings play at the retail swing pace (#307, <c>EntityAnimationState.SwingSpeed</c>); false for fixed models.
        /// </summary>
        public bool IsCharacter { get; set; }

        /// <summary>
        /// The race a player character model was assembled for (<c>AssembleCharacter</c>), or
        /// <see cref="CharacterRace.Unknown"/> for a fixed model. The first-person eye takes its race's height (#933,
        /// <c>FirstPersonEye</c>).
        /// </summary>
        public CharacterRace Race { get; set; }

        /// <summary>The model's blur aura (Section 0x5E: avatars, Prime avatars), or null when it has none (#82).</summary>
        public BlurAura? BlurAura { get; set; }

        /// <summary>
        /// The model's render scale per size class (its <c>info</c> section, Section 0x45, bytes 10-13 as fractions of 100;
        /// <see cref="SizeScaleFor"/>), or null when it has none. Byte 10 is xi-model-viewer's "Scale" (<c>dat/inspect.js</c>);
        /// xi-tools <c>docs/gear/pose.md</c> notes the client applies the <c>info</c> scale (scale / 100) to an actor.
        /// </summary>
        public float[]? SizeScales { get; set; }

        /// <summary>
        /// A player character's mount size class (#768): its race DAT's <c>info</c> byte 13, 1 for the Elvaan and the Galka,
        /// 0 for every other race and model. A mount is drawn at its own <c>info</c> size for this class
        /// (<see cref="SizeScaleFor"/>, <c>MountModels.MountScale</c>).
        /// </summary>
        public byte MountSizeClass { get; set; }

        /// <summary>
        /// The render scale for a size class (S2C 0x00E <c>GraphSize</c>: 0 small, 1 medium, 2 large, 3): <c>info</c> byte
        /// 10 + <paramref name="graphSize"/> over 100, else 1 (#82 round 5: Fenrir, file 1317, has 75 in all four, and retail
        /// draws the avatar at about 0.75-0.8 of the DAT size against an Elvaan, <c>Fenrir_AvatarSize_Retail_2026-11-19.png</c>).
        /// *Inference* that bytes 11-13 are the larger classes: 1,034 monster models carry 85 / 100 / 115 / 140, graded like
        /// the three sizes plus one. **Beyond xi-model-viewer** (which names only bytes 10 and 11).
        /// </summary>
        public float SizeScaleFor(byte graphSize) => SizeScaleFor(SizeScales, graphSize);

        /// <summary>The render scale for a size class from <paramref name="sizeScales"/> (<see cref="SizeScales"/>), as above.</summary>
        internal static float SizeScaleFor(float[]? sizeScales, byte graphSize) =>
            sizeScales is { Length: 4 } scales ? scales[Math.Min((int)graphSize, 3)] : 1f;

        /// <summary>Rebuilds <see cref="MotionRoutines"/> from <see cref="RawMotionRoutines"/> against the current clips.</summary>
        internal void RebuildMotionRoutines()
        {
            MotionRoutines = MotionRoutineDecoder.BuildAll(RawMotionRoutines, clip => Animations.ContainsKey(clip), RangedType);
            _routineSounds.Clear();
            _offHandSounds.Clear();
            _routineEffects.Clear();
            _offHandEffects.Clear();
        }

        private System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<RoutineEffectCue>> _routineEffects = new(StringComparer.Ordinal);
        private System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<RoutineEffectCue>> _offHandEffects = new(StringComparer.Ordinal);

        /// <summary>
        /// The shared effect routines and spell effects routine <paramref name="name"/> starts on the actor, through its own
        /// links (#132, <see cref="RoutineEffectCollector"/>: a chant's circle, a release's flash, a hit's spark); cached per
        /// name. With <paramref name="offHand"/> (an off-hand hit, #699) the main weapon's <c>ef h</c> reads as the sub
        /// weapon's <c>efhl</c>, as for <see cref="GetRoutineSounds"/>.
        /// </summary>
        public IReadOnlyList<RoutineEffectCue> GetRoutineEffects(string name, bool offHand = false) => offHand
            ? _offHandEffects.GetOrAdd(name, static (n, m) => RoutineEffectCollector.Collect(m.RawMotionRoutines, n, offHand: true, m.RangedType), this)
            : _routineEffects.GetOrAdd(name, static (n, m) => RoutineEffectCollector.Collect(m.RawMotionRoutines, n, rangeType: m.RangedType), this);

        /// <summary>
        /// The routines routine <paramref name="name"/> runs on the other actor (op 0x09, through the actor's own links), in
        /// tick order: a hit reaction's <c>damg</c> / <c>gur1</c> run the attacker's <c>chit</c>, a ranged one's <c>ldam</c>
        /// its <c>lhit</c> (#699). The sound collector keeps these links as cues (<see cref="RoutineSoundCue.IsTargetLink"/>).
        /// </summary>
        public IEnumerable<string> GetTargetLinks(string name)
        {
            foreach (var cue in GetRoutineSounds(name))
            {
                if (cue.IsTargetLink) yield return cue.TargetRoutine;
            }
        }

        private System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<RoutineSoundCue>> _routineSounds = new(StringComparer.Ordinal);
        private System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<RoutineSoundCue>> _offHandSounds = new(StringComparer.Ordinal);

        /// <summary>
        /// The sounds routine <paramref name="name"/> plays, through the actor's own links (#41,
        /// <see cref="RoutineSoundCollector"/>); empty when it has none. Cached per name. With <paramref name="offHand"/>
        /// (an off-hand swing or hit) links to the main weapon's sound routines go to the sub weapon's left-hand ones
        /// (<see cref="RoutineSoundCollector.OffHandRoutine"/>).
        /// </summary>
        public IReadOnlyList<RoutineSoundCue> GetRoutineSounds(string name, bool offHand = false) => offHand
            ? _offHandSounds.GetOrAdd(name, static (n, m) => RoutineSoundCollector.Collect(m.RawMotionRoutines, n, offHand: true, m.RangedType), this)
            : _routineSounds.GetOrAdd(name, static (n, m) => RoutineSoundCollector.Collect(m.RawMotionRoutines, n, rangeType: m.RangedType), this);

        /// <summary>
        /// Whether the model has no body: at most one mesh group with at most one triangle. Many fixed NPC models are only
        /// that placeholder (3 vertices, 1 triangle, bounds under a hundredth of a yalm), drawn by their effects if at all:
        /// the Home Point crystal (model 51, its crystal from the <c>aper</c> effects), the invisible event
        /// and "???" NPCs (models 50 and 52, over 10,000 NPCs in LandSandBoat's <c>data/zones/*/npcs.yaml</c>), the Yahse
        /// campfire (2411) and models 1525 and 2326 (read 2026-11-15, #577 round 2). Such a model casts no shadow:
        /// retail draws none under a Home Point, whose NPC data carries no ShadowFlag.
        /// </summary>
        public bool HasNoBody => AnimatedMeshGroups.Count <= 1 && TotalTriangles <= 1;

        public Vector3 MinBounds { get; private set; } = new(float.MaxValue);
        public Vector3 MaxBounds { get; private set; } = new(float.MinValue);

        public int TotalVertices
        {
            get
            {
                int count = 0;
                for (int i = 0; i < AnimatedMeshGroups.Count; i++) count += AnimatedMeshGroups[i].Vertices.Length;
                return count;
            }
        }

        public int TotalTriangles
        {
            get
            {
                int count = 0;
                for (int i = 0; i < AnimatedMeshGroups.Count; i++) count += AnimatedMeshGroups[i].TriangleCount;
                return count;
            }
        }

        /// <summary>
        /// Recalculates the composite bounding box across all constituent mesh groups.
        /// </summary>
        public void UpdateBounds()
        {
            if (AnimatedMeshGroups.Count == 0)
            {
                MinBounds = -Vector3.One;
                MaxBounds = Vector3.One;
                return;
            }

            Vector3 min = new(float.MaxValue);
            Vector3 max = new(float.MinValue);

            for (int i = 0; i < AnimatedMeshGroups.Count; i++)
            {
                var g = AnimatedMeshGroups[i];
                if (g.Vertices.Length == 0) continue;
                // A weapon hidden until an action shows it (a stowed bow) lies at its bind pose, by the feet: not part of the body.
                if (IsWeaponSlotHidden(DefaultHiddenWeaponSlots, g.WeaponSlot)) continue;

                min = Vector3.Min(min, g.MinBounds);
                max = Vector3.Max(max, g.MaxBounds);
            }

            if (min.X > max.X)
            {
                min = -Vector3.One;
                max = Vector3.One;
            }
            MinBounds = min;
            MaxBounds = max;
        }

        /// <summary>Whether a mesh group of weapon slot <paramref name="slot"/> (-1 for none) is hidden under a slot mask.</summary>
        public static bool IsWeaponSlotHidden(int hiddenSlotMask, int slot) => slot is >= 0 and < 32 && (hiddenSlotMask & (1 << slot)) != 0;

        public override string ToString() => $"EntityModel [{Name}] ({AnimatedMeshGroups.Count} meshes, {Textures.Count} textures, {TotalTriangles} tris)";
    }
}

// src/Gordian.Core/Resources/CharacterModelBuilder.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;

namespace Gordian.Core.Resources
{
    /// <summary>
    /// Builds player models from shared pieces (#573) instead of one full model per race, face and gear set:
    /// <list type="bullet">
    /// <item>a <b>race base</b> per race: the skeleton, its bind pose and the race DAT's own clips and routines, kept for the
    /// session;</item>
    /// <item>the <b>motion packs</b> (locomotion, battle, waist, chair, mannequin) parsed once per file, freed when no motion
    /// set build has read them for a while (the sets built from them keep the clips they use);</item>
    /// <item>a <b>motion set</b> per race, battle pack, waist set and mannequin pose: the merged clips and
    /// routines, immutable and shared by every model that matches;</item>
    /// <item>a <b>part</b> per gear piece (<see cref="CharacterPart"/>), shared by everyone wearing it and freed when no
    /// cached model uses it (<see cref="EvictParts"/>).</item>
    /// </list>
    /// A model (<see cref="Build"/>) is then a light object referencing those, plus what depends on the whole worn set: the
    /// pieces the gear hides, the weapon parent overrides and the merged texture names. Thread-safe: concurrent builds share
    /// pieces and build each one once.
    /// </summary>
    public sealed class CharacterModelBuilder
    {
        private readonly Func<string, byte[]?> _datByPath;
        private readonly Func<int, byte[]?> _datByFileId;
        private readonly ICharacterPartSource _partSource;

        private readonly ConcurrentDictionary<CharacterRace, Lazy<RaceBase?>> _raceBases = new();
        private readonly ConcurrentDictionary<string, CachedPack> _packsByPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<int, CachedPack> _packsByFileId = new();
        private readonly ConcurrentDictionary<MotionVariantKey, Lazy<EntityModel>> _motionSets = new();
        private readonly ConcurrentDictionary<CharacterPartKey, Lazy<CharacterPart?>> _parts = new();

        public CharacterModelBuilder(Func<string, byte[]?> datByPath, Func<int, byte[]?> datByFileId, ICharacterPartSource? partSource = null)
        {
            _datByPath = datByPath;
            _datByFileId = datByFileId;
            _partSource = partSource ?? new DatCharacterPartSource(datByFileId);
        }

        /// <summary>A race's skeleton, bind pose and race DAT, shared by every model of the race.</summary>
        internal sealed class RaceBase
        {
            public required string Path { get; init; }
            public required EntityModelLoader.RawDatContainer Container { get; init; }
            public Skeleton? Skeleton => Container.Skeleton;
            public BlurAura? BlurAura { get; init; }

            /// <summary>The race DAT's <c>info</c> scales, the race's size per build (#717, <see cref="EntityModel.SizeScales"/>).</summary>
            public float[]? SizeScales { get; init; }

            /// <summary>The race DAT's mount size class (#768, <see cref="EntityModel.MountSizeClass"/>).</summary>
            public byte MountSizeClass { get; init; }

            /// <summary>The race DAT's own mesh pieces (PC race DATs carry none), less the weapons its <c>init</c> hides.</summary>
            public required IReadOnlyList<AnimatedMeshGroup> Groups { get; init; }
            public required IReadOnlyList<byte> OccludeTypes { get; init; }
        }

        /// <summary>
        /// What picks a model's clips and pack routines: the race, the body's waist set, the battle pack's weapon type (the
        /// main weapon's Info type, or the race's hand-to-hand type unarmed), for dual wield the sub weapon's type and both
        /// weapons' sub-types (the draw routines; -1 otherwise), the mannequin pose, whether the motion packs load at all,
        /// and the parts that bring clips of their own (none in the retail gear DATs; their keys, comma-separated, else
        /// null). Only what the build reads, so characters with different weapons of one type share a set. The parts'
        /// routines are not in it: each model lays them in (<see cref="EntityModel.ShareClipsFrom"/>).
        /// </summary>
        internal readonly record struct MotionSetKey(
            CharacterRace Race,
            bool SecondWaistSet,
            int WeaponType,
            int DualSubType,
            int DualMainSubType,
            int DualSubSubType,
            bool Mannequin,
            bool MotionPacks,
            string? PartMotions)
        {
            public bool DualWield => DualSubType >= 0;
        }

        /// <summary>
        /// A motion set with the ranged weapon's type (#158), which only picks how the routines flatten (the
        /// <c>lc&lt;NN&gt;</c> / <c>ls&lt;NN&gt;</c> a ranged attack plays); -1, the set itself, without one.
        /// </summary>
        private readonly record struct MotionVariantKey(MotionSetKey Set, int RangedType);

        /// <summary>Distinct motion sets built so far.</summary>
        public int MotionSetCount => _motionSets.Count;

        /// <summary>Gear parts cached (missing files included).</summary>
        public int PartCount => _parts.Count;

        private long _partBytes;

        /// <summary>The <see cref="CharacterPart.ApproximateBytes"/> of every cached part (kept as a running total).</summary>
        public long PartBytes => Interlocked.Read(ref _partBytes);

        /// <summary>
        /// The model of a character of <paramref name="race"/> with face <paramref name="faceModel"/> (low byte) wearing the
        /// gear of <paramref name="grapTable"/> (slots 1-8: head, body, hands, legs, feet, main, sub, ranged), or null for an
        /// unknown race or a missing race DAT. Built from the shared pieces, building only the ones not cached yet.
        /// </summary>
        public EntityModel? Build(CharacterRace race, ushort faceModel, ReadOnlySpan<ushort> grapTable)
        {
            if (race == CharacterRace.Unknown) return null;
            var raceBase = GetRaceBase(race);
            if (raceBase == null) return null;

            // Face first, then head through ranged: the order the parts' textures and pieces were always merged in.
            var parts = new List<CharacterPart>(9);
            ushort faceId = (ushort)(faceModel & 0xFF);
            if (CharacterEquipmentResolver.TryResolveGearFileId(race, CharacterSlot.Face, faceId, out int faceFid)
                && GetPart(new CharacterPartKey(race, CharacterSlot.Face, faceFid), raceBase) is { } facePart)
            {
                parts.Add(facePart);
            }

            for (int slotIdx = 1; slotIdx < 9; slotIdx++)
            {
                var slot = (CharacterSlot)slotIdx;
                ushort modelId = (ushort)((slotIdx < grapTable.Length ? grapTable[slotIdx] : (ushort)0) & 0x0FFF);
                // Head, Main, Sub and Ranged are empty at 0 (no helmet, unarmed); Body, Hands, Legs and Feet draw the race's
                // default armour at 0.
                bool required = slot is CharacterSlot.Body or CharacterSlot.Hands or CharacterSlot.Legs or CharacterSlot.Feet;
                if (modelId == 0 && !required) continue;
                if (CharacterEquipmentResolver.TryResolveGearFileId(race, slot, modelId, out int gearFid)
                    && GetPart(new CharacterPartKey(race, slot, gearFid), raceBase) is { } part)
                {
                    parts.Add(part);
                }
            }

            int rangedType = -1;
            bool secondWaistSet = false;
            EntityModelLoader.WeaponInfo? main = null, sub = null;
            StringBuilder? partClips = null;
            bool hasWeapon = false;
            bool partRoutines = false;
            foreach (var part in parts)
            {
                switch (part.Key.Slot)
                {
                    case CharacterSlot.Ranged: rangedType = part.RangedType; break;
                    case CharacterSlot.Body: secondWaistSet = part.SecondWaistSet; break;
                    case CharacterSlot.Main: main = part.WeaponInfo; hasWeapon = true; break;
                    case CharacterSlot.Sub: sub = part.WeaponInfo; hasWeapon = true; break;
                }
                if (part.Animations.Count > 0)
                {
                    partClips ??= new StringBuilder();
                    partClips.Append(part.Key.Slot).Append(':').Append(part.Key.FileId).Append(',');
                }
                partRoutines |= part.Routines.Count > 0;
            }

            // Unarmed fights hand-to-hand: the race's hand-to-hand type (not index 0, the club pack on Hume male, #138). A sub
            // weapon held in the left hand (not a shield or grip) of a type with a dual-wield pack swaps in the pair (#308).
            int weaponType = main is { Type: not 0xFF } m ? m.Type : CharacterEquipmentResolver.GetUnarmedWeaponType(race);
            bool dualWield = main is { Type: not 0xFF } && sub is { IsHeldWeapon: true }
                && CharacterEquipmentResolver.TryGetDualWieldPackPaths(race, weaponType, sub.Value.Type, out _, out _);
            var key = new MotionSetKey(race, secondWaistSet, weaponType,
                dualWield ? sub!.Value.Type : -1, dualWield ? main!.Value.SubType : -1, dualWield ? sub!.Value.SubType : -1,
                faceId == CharacterEquipmentResolver.MannequinFace, EntityModelLoader.EnableSpeculativeMotionPacks, partClips?.ToString());

            var model = new EntityModel
            {
                Name = $"{race}_Face{faceId}",
                Skeleton = raceBase.Skeleton,
                BlurAura = raceBase.BlurAura,
                SizeScales = raceBase.SizeScales,
                MountSizeClass = raceBase.MountSizeClass,
                IsCharacter = true,
                Race = race,
            };
            if (!partRoutines)
            {
                model.ShareMotionsFrom(GetMotionSet(key, rangedType, raceBase, parts));
            }
            else
            {
                // A face's voice, a body's damage sound, a weapon's swing and draw sounds (#573): the race's routines, then the
                // parts' in order, then the packs', which win, as when the whole model was built in that order.
                var set = GetMotionSet(key, -1, raceBase, parts);
                var routines = new Dictionary<string, RawMotionRoutine>(set.BaseRoutines!, StringComparer.Ordinal);
                foreach (var part in parts)
                {
                    foreach (var routine in part.Routines) if (routine.Name.Length > 0) routines[routine.Name] = routine;
                }
                int hiddenSlots = 0;
                foreach (int slot in EntityModelLoader.InitialHiddenWeaponSlots(routines))
                {
                    if (slot is >= 0 and < 32) hiddenSlots |= 1 << slot;
                }
                foreach (var (name, routine) in set.PackRoutines!) routines[name] = routine;
                model.ShareClipsFrom(set, routines, hiddenSlots, rangedType);
            }

            foreach (var (name, texture) in raceBase.Container.Textures) model.Textures[name] = texture;
            foreach (var part in parts)
            {
                foreach (var (name, texture) in part.Textures) model.Textures[name] = texture;
            }

            // The pieces the worn set hides: the union of every worn mesh's occludeType against each piece's displayType.
            var occlusion = new GearOcclusion();
            foreach (byte type in raceBase.OccludeTypes) occlusion.Add(type);
            foreach (var part in parts)
            {
                foreach (byte type in part.OccludeTypes) occlusion.Add(type);
            }
            int hidden = AddVisible(model, raceBase.Groups, occlusion);
            foreach (var part in parts) hidden += AddVisible(model, part.Groups, occlusion);
            if (hidden > 0) GordianLog.Debug(LogCategories.Res, $"{model.Name}: gear occlusion hid {hidden} piece(s).");

            // Drawn weapons re-parent their grip joints onto the hands, main hand then sub hand.
            if (hasWeapon && raceBase.Skeleton is { References.Count: > 127 })
            {
                var overrides = new Dictionary<int, int>();
                foreach (var part in parts)
                {
                    foreach (var (grip, hand) in part.ParentOverrides) overrides[grip] = hand;
                }
                model.ParentOverrides = overrides;
            }

            model.Parts = parts;
            model.UpdateBounds();
            return model;
        }

        private static int AddVisible(EntityModel model, IReadOnlyList<AnimatedMeshGroup> groups, GearOcclusion occlusion)
        {
            int hidden = 0;
            foreach (var group in groups)
            {
                if (occlusion.Hides(group.DisplayType)) hidden++;
                else model.AnimatedMeshGroups.Add(group);
            }
            return hidden;
        }

        internal RaceBase? GetRaceBase(CharacterRace race) =>
            _raceBases.GetOrAdd(race, r => new Lazy<RaceBase?>(() => LoadRaceBase(r), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

        private RaceBase? LoadRaceBase(CharacterRace race)
        {
            string path = CharacterEquipmentResolver.GetBaseSkeletonPath(race);
            if (string.IsNullOrEmpty(path)) return null;
            byte[]? dat = _datByPath(path);
            if (dat == null || dat.Length == 0)
            {
                GordianLog.Warn(LogCategories.Res, $"Could not load base skeleton DAT for {race} at '{path}'");
                return null;
            }

            var container = EntityModelLoader.ParseDatContainer(dat, $"{race}_Base", path);
            var groups = new List<AnimatedMeshGroup>();
            var occludeTypes = new List<byte>();
            var meshes = new List<SkeletonMeshGroup>(container.Meshes);
            // A model's init may hide weapon folders of its own DAT for good (the fixed models' wof4); a PC race DAT has no
            // meshes, but the rule is the same as for any model.
            var routines = new Dictionary<string, RawMotionRoutine>(StringComparer.Ordinal);
            foreach (var routine in container.Routines) if (routine.Name.Length > 0) routines[routine.Name] = routine;
            var hiddenSlots = EntityModelLoader.InitialHiddenWeaponSlots(routines);
            if (hiddenSlots.Count > 0) meshes.RemoveAll(m => EntityModelLoader.WeaponSlotOf(m.SectionName) is int slot && hiddenSlots.Contains(slot));
            if (container.Skeleton != null)
            {
                var bindPose = SkeletonPoseEvaluator.ComputeBindPose(container.Skeleton, null);
                foreach (var mesh in meshes)
                {
                    occludeTypes.Add(mesh.OccludeType);
                    int slot = EntityModelLoader.WeaponSlotOf(mesh.SectionName) ?? -1;
                    foreach (var group in SkeletonPoseEvaluator.BuildAnimatedMeshGroups(mesh, bindPose))
                    {
                        group.WeaponSlot = slot;
                        groups.Add(group);
                    }
                }
            }

            return new RaceBase
            {
                Path = path,
                Container = container,
                BlurAura = BlurAura.Find(dat),
                SizeScales = EntityModelLoader.ReadSizeScales(dat),
                MountSizeClass = EntityModelLoader.ReadMountSizeClass(dat),
                Groups = groups,
                OccludeTypes = occludeTypes,
            };
        }

        private CharacterPart? GetPart(CharacterPartKey key, RaceBase raceBase)
        {
            var part = _parts.GetOrAdd(key, k => new Lazy<CharacterPart?>(() =>
            {
                // Only the stored Lazy is ever evaluated, so each cached part is counted once.
                var loaded = _partSource.LoadPart(k, raceBase.Skeleton);
                if (loaded != null) Interlocked.Add(ref _partBytes, loaded.ApproximateBytes);
                return loaded;
            }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            part?.Touch(Stopwatch.GetTimestamp());
            return part;
        }

        /// <summary>The motion set of <paramref name="key"/> with ranged type <paramref name="rangedType"/>, built once.</summary>
        private EntityModel GetMotionSet(MotionSetKey key, int rangedType, RaceBase raceBase, IReadOnlyList<CharacterPart> parts)
        {
            var baseSet = _motionSets.GetOrAdd(new MotionVariantKey(key, -1), k => new Lazy<EntityModel>(
                () => BuildMotionSet(k.Set, raceBase, parts), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
            if (rangedType < 0) return baseSet;
            return _motionSets.GetOrAdd(new MotionVariantKey(key, rangedType), k => new Lazy<EntityModel>(
                () => EntityModel.WithRangedType(baseSet, k.RangedType), LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        }

        private EntityModel BuildMotionSet(MotionSetKey key, RaceBase raceBase, IReadOnlyList<CharacterPart> parts)
        {
            var clipParts = new List<CharacterPart>();
            foreach (var part in parts) if (part.Animations.Count > 0) clipParts.Add(part);
            return EntityModelLoader.BuildMotionSet(key, raceBase, clipParts, Pack, PackByFileId);
        }

        /// <summary>A parsed motion pack and when a motion set build last read it.</summary>
        private sealed class CachedPack(Func<EntityModelLoader.RawDatContainer?> parse)
        {
            private readonly Lazy<EntityModelLoader.RawDatContainer?> _container = new(parse, LazyThreadSafetyMode.ExecutionAndPublication);
            private long _lastUsed = Stopwatch.GetTimestamp();

            public bool IsReady => _container.IsValueCreated;
            public long LastUsed => Volatile.Read(ref _lastUsed);

            public EntityModelLoader.RawDatContainer? Read()
            {
                Volatile.Write(ref _lastUsed, Stopwatch.GetTimestamp());
                return _container.Value;
            }
        }

        /// <summary>A motion pack by path, parsed once while motion sets keep being built from it (null when missing).</summary>
        internal EntityModelLoader.RawDatContainer? Pack(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return _packsByPath.GetOrAdd(path, p => new CachedPack(() =>
                _datByPath(p) is { Length: > 0 } dat ? EntityModelLoader.ParseDatContainer(dat, p) : null)).Read();
        }

        /// <summary>A motion pack by file id, parsed once while motion sets keep being built from it (null when missing).</summary>
        internal EntityModelLoader.RawDatContainer? PackByFileId(int fileId)
        {
            if (fileId < 0) return null;
            return _packsByFileId.GetOrAdd(fileId, id => new CachedPack(() =>
                _datByFileId(id) is { Length: > 0 } dat ? EntityModelLoader.ParseDatContainer(dat, DecodedTexture.FileLabel(id)) : null)).Read();
        }

        /// <summary>
        /// Frees the parts no model in <paramref name="models"/> uses (#573): first those unused for
        /// <paramref name="idleSeconds"/>, then, while the parts hold more than <paramref name="budgetBytes"/>, any unused
        /// part, least recently used first. The motion sets no model plays are dropped too, and the motion packs no build has
        /// read for <paramref name="idleSeconds"/> (the sets built from them hold the clips they use). A part a listed model
        /// uses is never freed, so a budget set too low costs rebuilds, never missing models. Returns how many parts were freed.
        /// </summary>
        public int EvictParts(IEnumerable<EntityModel> models, double idleSeconds, long budgetBytes)
        {
            var used = new HashSet<CharacterPart>(ReferenceEqualityComparer.Instance);
            var usedMotionSets = new HashSet<EntityModel>(ReferenceEqualityComparer.Instance);
            foreach (var model in models)
            {
                foreach (var part in model.Parts) used.Add(part);
                // The set the model plays and, for a ranged variant, the set it shares its clips with.
                for (var set = model.MotionSet; set != null && usedMotionSets.Add(set); set = set.MotionSet) { }
            }

            long now = Stopwatch.GetTimestamp();
            long idleTicks = (long)(idleSeconds * Stopwatch.Frequency);
            long bytes = 0;
            var unused = new List<KeyValuePair<CharacterPartKey, Lazy<CharacterPart?>>>();
            int freed = 0;
            foreach (var pair in _parts)
            {
                if (!pair.Value.IsValueCreated) continue; // being built
                var part = pair.Value.Value;
                if (part == null) continue;               // a missing file costs nothing to remember
                if (used.Contains(part)) { bytes += part.ApproximateBytes; continue; }
                if (now - part.LastUsed > idleTicks)
                {
                    if (_parts.TryRemove(pair))
                    {
                        Interlocked.Add(ref _partBytes, -part.ApproximateBytes);
                        freed++;
                    }
                    continue;
                }
                bytes += part.ApproximateBytes;
                unused.Add(pair);
            }

            if (bytes > budgetBytes && unused.Count > 0)
            {
                unused.Sort((a, b) => a.Value.Value!.LastUsed.CompareTo(b.Value.Value!.LastUsed));
                foreach (var pair in unused)
                {
                    if (bytes <= budgetBytes) break;
                    if (_parts.TryRemove(pair))
                    {
                        bytes -= pair.Value.Value!.ApproximateBytes;
                        Interlocked.Add(ref _partBytes, -pair.Value.Value!.ApproximateBytes);
                        freed++;
                    }
                }
            }

            foreach (var pair in _motionSets)
            {
                if (pair.Value.IsValueCreated && !usedMotionSets.Contains(pair.Value.Value)) _motionSets.TryRemove(pair);
            }
            EvictIdlePacks(_packsByPath, now, idleTicks);
            EvictIdlePacks(_packsByFileId, now, idleTicks);
            return freed;
        }

        private static void EvictIdlePacks<TKey>(ConcurrentDictionary<TKey, CachedPack> packs, long now, long idleTicks) where TKey : notnull
        {
            foreach (var pair in packs)
            {
                if (pair.Value.IsReady && now - pair.Value.LastUsed > idleTicks) packs.TryRemove(pair);
            }
        }
    }

    /// <summary>
    /// The retail source of gear parts (#573): parses the part's DAT (through the VFS, so DAT replacement packs work) and
    /// bakes its pieces against the race's bind pose.
    /// </summary>
    public sealed class DatCharacterPartSource : ICharacterPartSource
    {
        private readonly Func<int, byte[]?> _datByFileId;

        public DatCharacterPartSource(Func<int, byte[]?> datByFileId) => _datByFileId = datByFileId;

        public CharacterPart? LoadPart(CharacterPartKey key, Skeleton? skeleton)
        {
            byte[]? dat = _datByFileId(key.FileId);
            if (dat == null || dat.Length == 0) return null;

            var slot = key.Slot;
            var container = EntityModelLoader.ParseDatContainer(dat, $"Part_{slot}", DecodedTexture.FileLabel(key.FileId));
            int weaponSlot = slot switch { CharacterSlot.Main => 0, CharacterSlot.Sub => 1, CharacterSlot.Ranged => 2, _ => -1 };

            var groups = new List<AnimatedMeshGroup>();
            var occludeTypes = new List<byte>(container.Meshes.Count);
            foreach (var mesh in container.Meshes) occludeTypes.Add(mesh.OccludeType);
            if (skeleton != null && container.Meshes.Count > 0)
            {
                // Baked in the resting bind pose without the hand overrides, so the bounds keep weapons sheathed at rest.
                var bindPose = SkeletonPoseEvaluator.ComputeBindPose(skeleton, null);
                foreach (var mesh in container.Meshes)
                {
                    int meshSlot = weaponSlot >= 0 ? weaponSlot : EntityModelLoader.WeaponSlotOf(mesh.SectionName) ?? -1;
                    foreach (var group in SkeletonPoseEvaluator.BuildAnimatedMeshGroups(mesh, bindPose))
                    {
                        group.WeaponSlot = meshSlot;
                        groups.Add(group);
                    }
                }
            }

            IReadOnlyList<KeyValuePair<int, int>> overrides = Array.Empty<KeyValuePair<int, int>>();
            if (slot is CharacterSlot.Main or CharacterSlot.Sub && skeleton is { References.Count: > 127 })
            {
                overrides = [.. EntityModelLoader.ResolveWeaponParentOverrides(skeleton, [(slot, dat)])];
            }

            return new CharacterPart(key, groups, container.Textures)
            {
                OccludeTypes = occludeTypes,
                Animations = container.Animations,
                Routines = container.Routines,
                // The ranged weapon's RangeType picks the lc<NN> / ls<NN> routines of a ranged attack (#158).
                RangedType = slot == CharacterSlot.Ranged ? EntityModelLoader.ReadRangedType(dat) : -1,
                SecondWaistSet = slot == CharacterSlot.Body && CharacterEquipmentResolver.UsesSecondWaistSet(dat),
                WeaponInfo = slot is CharacterSlot.Main or CharacterSlot.Sub ? EntityModelLoader.ReadWeaponInfo(dat) : null,
                ParentOverrides = overrides,
                ApproximateBytes = CharacterPart.MeasureBytes(groups, container.Textures),
            };
        }
    }
}

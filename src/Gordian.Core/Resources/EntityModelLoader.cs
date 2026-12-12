// src/Gordian.Core/Resources/EntityModelLoader.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;

namespace Gordian.Core.Resources
{
    /// <summary>
    /// Loads and stitches 3D entity models from FFXI DAT containers.
    /// Supports modular player character assembly (Race Skeleton + Face + Armor Slots + Weapons)
    /// and monolithic NPC/Monster/Trust model loading.
    /// Clean-room implementation referencing FFXI entity model specifications.
    /// </summary>
    public static class EntityModelLoader
    {
        /// <summary>
        /// Controls automatic loading of the base+1 (upper body) / base+3 (waist) locomotion packs and
        /// the battle pack in <see cref="AssembleCharacter"/>. Defaults to true.
        /// </summary>
        public static bool EnableSpeculativeMotionPacks { get; set; } = true;

        public readonly record struct RawDatContainer(
            Skeleton? Skeleton,
            List<SkeletonMeshGroup> Meshes,
            Dictionary<string, DecodedTexture> Textures,
            List<AnimationClip> Animations,
            List<RawMotionRoutine> Routines
        );

        /// <summary>
        /// Reads and extracts Skeleton (0x29), SkeletonMesh (0x2A), SkeletonAnimation (0x2B), and
        /// Texture (0x20) sections from a raw DAT payload.
        /// </summary>
        /// <param name="datSource">The DAT the bytes came from (a file label or path): stamps the textures'
        /// <see cref="DecodedTexture.Source"/> so caches can share them safely.</param>
        public static RawDatContainer ParseDatContainer(ReadOnlySpan<byte> datBytes, string sourceName = "", string? datSource = null)
        {
            var meshes = new List<SkeletonMeshGroup>();
            var textures = new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase);
            var animations = new List<AnimationClip>();
            var routines = new List<RawMotionRoutine>();
            Dictionary<string, int>? soundPointers = null;
            Dictionary<string, (int Offset, int Size)>? generators = null;
            Skeleton? skeleton = null;

            var headers = DatSectionWalker.ReadHeaders(datBytes);
            for (int i = 0; i < headers.Count; i++)
            {
                var h = headers[i];
                if (h.DataOffset + h.DataSizeBytes > datBytes.Length) continue;

                var payload = datBytes.Slice(h.DataOffset, h.DataSizeBytes);

                // One malformed section must not drop the whole model (#310): skip it and keep the rest.
                try
                {
                    switch (h.TypeCode)
                    {
                        case DatSectionType.Skeleton:
                            if (skeleton == null)
                            {
                                skeleton = SkeletonDecoder.DecodeSkeleton(payload);
                            }
                            break;

                        case DatSectionType.SkeletonMesh:
                            var mesh = SkeletonMeshDecoder.DecodeMesh(payload, sourceName);
                            if (mesh != null)
                            {
                                mesh.SectionName = h.DatId;
                                meshes.Add(mesh);
                            }
                            break;

                        case DatSectionType.SkeletonAnimation:
                            var clip = SkeletonAnimationDecoder.DecodeClip(payload, h.DatId);
                            if (clip != null)
                            {
                                animations.Add(clip);
                            }
                            break;

                        case DatSectionType.EffectRoutine:
                            if (MotionRoutineDecoder.Decode(payload, h.DatId) is { } routine)
                            {
                                routines.Add(routine);
                            }
                            break;

                        case DatSectionType.Texture:
                            var tex = TextureDecoder.DecodeTexture(payload);
                            if (tex != null)
                            {
                                tex.Source = DecodedTexture.SourceOf(datSource, h.Offset);
                                // Mips are built on the loader's thread; the render thread only uploads them (#743).
                                tex.EnsureMipChain();
                                if (!textures.ContainsKey(tex.Name))
                                {
                                    textures[tex.Name] = tex;
                                }
                                if (tex.Name.Length > 8)
                                {
                                    string shortName = tex.Name.Substring(8).Trim();
                                    if (!string.IsNullOrEmpty(shortName) && !textures.ContainsKey(shortName))
                                    {
                                        textures[shortName] = tex;
                                    }
                                }
                            }
                            break;

                        case DatSectionType.ParticleGenerator:
                            // Kept by name: a routine that spawns one with a sound plays that sound (#805, decoded below).
                            if (h.DatId.Length > 0)
                            {
                                generators ??= new Dictionary<string, (int, int)>(StringComparer.Ordinal);
                                generators.TryAdd(h.DatId, (h.DataOffset, h.DataSizeBytes));
                            }
                            break;

                        case DatSectionType.SoundEffectPointer:
                            // The routines' sound commands name these (#41); the first of a name wins.
                            if (Gordian.Core.Resources.Containers.SoundEffectPointer.TryDecode(payload, out int soundId) && h.DatId.Length > 0)
                            {
                                soundPointers ??= new Dictionary<string, int>(StringComparer.Ordinal);
                                soundPointers.TryAdd(h.DatId, soundId);
                            }
                            break;
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException or OverflowException)
                {
                    GordianLog.Warn(LogCategories.Res, $"{sourceName}: skipped malformed section '{h.DatId}' (type 0x{(int)h.TypeCode:X2}) at 0x{h.Offset:X}: {ex.GetType().Name}");
                }
            }

            // Spawns and kills of generators without a sound are dropped here.
            var audioGenerators = AudioGenerators(datBytes, routines, generators, sourceName);
            for (int i = 0; i < routines.Count; i++)
            {
                routines[i] = RoutineSoundCollector.ResolveSoundIds(routines[i], soundPointers ?? EmptyPointers, audioGenerators);
            }

            return new RawDatContainer(skeleton, meshes, textures, animations, routines);
        }

        private static readonly Dictionary<string, int> EmptyPointers = new(StringComparer.Ordinal);

        /// <summary>
        /// The DAT's sound generators that its routines spawn or kill (op 0x02 / 0x1E), by name, each with the name of the
        /// sound pointer it links (#805): generators whose setup links audio data (<see cref="ParticleLinkedDataType.Audio"/>).
        /// The face's <c>vsng</c> links its own pointer (Hume male 21005), the race base's <c>sefl</c> / <c>sehp</c> pointers
        /// of the shared <c>ROM/0/0</c> (21001 / 21002); read from the retail DATs, 2026-12-04. Only the generators routines
        /// name are decoded; null when none links audio.
        /// </summary>
        private static Dictionary<string, string>? AudioGenerators(ReadOnlySpan<byte> datBytes, List<RawMotionRoutine> routines,
            Dictionary<string, (int Offset, int Size)>? generators, string sourceName)
        {
            if (generators == null) return null;
            Dictionary<string, string>? audio = null;
            var read = new HashSet<string>(StringComparer.Ordinal);
            foreach (var routine in routines)
            {
                foreach (var command in routine.SoundCommands)
                {
                    // Each generator is decoded (and a malformed one logged) once, whichever routines name it.
                    if (command.Op is not (0x02 or 0x1E) || !generators.TryGetValue(command.Name, out var section) || !read.Add(command.Name)) continue;
                    try
                    {
                        if (ParticleGeneratorDecoder.SoundPointerOf(ParticleGeneratorDecoder.DecodeGenerator(datBytes.Slice(section.Offset, section.Size), command.Name)) is { } pointer)
                        {
                            (audio ??= new Dictionary<string, string>(StringComparer.Ordinal))[command.Name] = pointer;
                        }
                    }
                    catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException or OverflowException)
                    {
                        GordianLog.Warn(LogCategories.Res, $"{sourceName}: generator '{command.Name}' not read for its sound: {ex.GetType().Name}");
                    }
                }
            }
            return audio;
        }

        /// <summary>
        /// Assembles an EntityModel from a primary skeleton container and any number of modular part containers.
        /// Supports optional skeletal joint parent overrides for weapon attachments.
        /// </summary>
        public static EntityModel AssembleModel(
            ReadOnlySpan<byte> primaryDat,
            IReadOnlyList<ReadOnlyMemory<byte>>? extraDats = null,
            string name = "",
            IReadOnlyDictionary<int, int>? parentOverrides = null,
            GearOcclusion? gearOcclusion = null,
            string? primarySource = null,
            IReadOnlyList<string?>? extraSources = null,
            IReadOnlyList<int>? extraWeaponSlots = null)
        {
            var model = new EntityModel { Name = name };

            var primary = ParseDatContainer(primaryDat, name, primarySource);
            model.Skeleton = primary.Skeleton;
            model.BlurAura = BlurAura.Find(primaryDat);
            model.SizeScales = ReadSizeScales(primaryDat);
            model.ParentOverrides = parentOverrides;

            foreach (var kvp in primary.Textures)
            {
                model.Textures[kvp.Key] = kvp.Value;
            }

            AddClipsWithStems(model, primary.Animations);
            MergeBodyRegionParts(model, primary.Animations);

            AddRoutines(model, primary.Routines);

            var allMeshes = new List<SkeletonMeshGroup>(primary.Meshes);
            var hiddenSlots = InitialHiddenWeaponSlots(model.RawMotionRoutines);
            if (hiddenSlots.Count > 0)
            {
                int removed = allMeshes.RemoveAll(m => WeaponSlotOf(m.SectionName) is int slot && hiddenSlots.Contains(slot));
                if (removed > 0) GordianLog.Debug(LogCategories.Res, $"{name}: init hides weapon slot(s) {string.Join(",", hiddenSlots)} ({removed} mesh(es)).");
            }
            // The weapon slot of each mesh: its wepN section, or the slot the caller gives its whole DAT.
            var meshSlots = new List<int>(allMeshes.Count);
            foreach (var mesh in allMeshes) meshSlots.Add(WeaponSlotOf(mesh.SectionName) ?? -1);

            if (extraDats != null)
            {
                for (int i = 0; i < extraDats.Count; i++)
                {
                    var extra = ParseDatContainer(extraDats[i].Span, $"Part_{i}", extraSources != null && i < extraSources.Count ? extraSources[i] : null);
                    if (model.Skeleton == null && extra.Skeleton != null)
                    {
                        model.Skeleton = extra.Skeleton;
                    }

                    foreach (var kvp in extra.Textures)
                    {
                        model.Textures[kvp.Key] = kvp.Value;
                    }

                    foreach (var clip in extra.Animations)
                    {
                        model.Animations[clip.Name] = clip;
                    }

                    AddRoutines(model, extra.Routines);
                    allMeshes.AddRange(extra.Meshes);
                    int datSlot = extraWeaponSlots != null && i < extraWeaponSlots.Count ? extraWeaponSlots[i] : -1;
                    foreach (var mesh in extra.Meshes) meshSlots.Add(datSlot >= 0 ? datSlot : WeaponSlotOf(mesh.SectionName) ?? -1);
                }
            }

            // Weapons the model's init hides (a PC's init links hwpc: the ranged weapon) stay out of sight until a routine
            // shows them; unlike the fixed models' init-hidden weapons above, they are kept, since an action shows them.
            foreach (int slot in InitialHiddenWeaponSlots(model.RawMotionRoutines))
            {
                if (slot is >= 0 and < 32) model.DefaultHiddenWeaponSlots |= 1 << slot;
            }

            if (gearOcclusion != null)
            {
                // The union spans every worn mesh (the hidden ranged weapon included) and whatever the caller seeded,
                // then each piece is kept or dropped against it.
                foreach (var mesh in allMeshes) gearOcclusion.Add(mesh.OccludeType);
                int hidden = 0;
                foreach (var mesh in allMeshes) hidden += gearOcclusion.RemoveHiddenPieces(mesh);
                if (hidden > 0) GordianLog.Debug(LogCategories.Res, $"{name}: gear occlusion hid {hidden} piece(s).");
            }

            if (model.Skeleton != null && allMeshes.Count > 0)
            {
                // bindPose for bounds is computed in natural resting bind pose without hand overrides,
                // ensuring unposed fallback meshes and initial bounds keep weapons sheathed at rest.
                var bindPose = SkeletonPoseEvaluator.ComputeBindPose(model.Skeleton, null);
                for (int m = 0; m < allMeshes.Count; m++)
                {
                    var evaluated = SkeletonPoseEvaluator.BuildAnimatedMeshGroups(allMeshes[m], bindPose);
                    foreach (var group in evaluated) group.WeaponSlot = meshSlots[m];
                    model.AnimatedMeshGroups.AddRange(evaluated);
                }
            }

            model.UpdateBounds();
            model.RebuildMotionRoutines();
            return model;
        }

        /// <summary>
        /// A weapon DAT's Info section (0x45) fields that pick its motions: byte 3 the animation type (the battle pack
        /// index), byte 4 its sub-type, byte 6 the skeleton reference of its mount (field names from xi-model-viewer
        /// ui/js/dat/inspect.js: weaponType, weaponSub, standard joint index).
        /// </summary>
        internal readonly record struct WeaponInfo(byte Type, byte SubType, byte MountReference)
        {
            /// <summary>
            /// Whether a sub-slot item is a weapon held in the left hand: shields have no type, mount 125 (the shield back
            /// mount) or none, and are skinned to the forearm (see <see cref="ResolveWeaponParentOverrides"/>).
            /// </summary>
            public bool IsHeldWeapon => Type != 0xFF && MountReference is not (125 or 0xFF);
        }

        internal static WeaponInfo? ReadWeaponInfo(ReadOnlySpan<byte> dat)
        {
            foreach (var head in DatSectionWalker.ReadHeaders(dat))
            {
                if (head.TypeCode != DatSectionType.Info) continue;
                if (head.DataOffset + 7 > dat.Length) return null;
                return new WeaponInfo(dat[head.DataOffset + 3], dat[head.DataOffset + 4], dat[head.DataOffset + 6]);
            }
            return null;
        }

        /// <summary>
        /// The dual-wield draw and sheathe (#308). The dual-wield main-hand pack's own <c>in 0</c> / <c>out0</c> play no
        /// clip (72 ticks); each hand has its own 36-tick routine instead: <c>in1N</c> / <c>ot1N</c> in the main-hand pack,
        /// <c>in2N</c> / <c>ot2N</c> in the off-hand pack, N the weapon's sub-type (Info byte 4; Tarutaru's pack for type 1
        /// has <c>in20</c>-<c>in22</c> for its three sub-types). Their clips say the order: the draw is the main hand's
        /// <c>i0?</c> (none drawn to one) then the off hand's <c>i1?</c>; the sheathe the off hand's <c>o0?</c> first, then the main
        /// hand's <c>o1?</c>: <c>o0?</c> starts at the battle stance and ends where <c>o1?</c> starts (checked by evaluating
        /// the retail clips, 2026-10-18; round 1 had the main hand first, and its sheathe started from the wrong pose, D5). So <c>in 0</c> / <c>out0</c> become the two in turn (the second linked at the first's length).
        /// Read from the retail packs (2026-10-18); the retail draw itself was not captured.
        /// </summary>
        internal static void AddDualWieldDrawRoutines(EntityModel model, int mainSubType, int subSubType)
        {
            string Pick(string stem, int subType)
            {
                string name = stem + (char)('0' + Math.Clamp(subType, 0, 9));
                return model.RawMotionRoutines.ContainsKey(name) ? name : stem + "0";
            }

            void Add(string name, string first, string second)
            {
                if (!model.RawMotionRoutines.TryGetValue(first, out var head) || !model.RawMotionRoutines.ContainsKey(second)) return;
                // Plain links at explicit ticks: a blocking link (0x3B) would count the first routine's length twice in the
                // flattened total and hold the last pose for another 72 ticks (round 1, D5: the sheathe "got stuck").
                const byte Link = 0x03;
                int at = head.TotalTicks;
                model.RawMotionRoutines[name] = new RawMotionRoutine
                {
                    Name = name,
                    TotalTicks = at + model.RawMotionRoutines[second].TotalTicks,
                    Commands =
                    [
                        new MotionRoutineCommand(Link, 0, 0, first, 0, 0, 1, 1f, -1, 0),
                        new MotionRoutineCommand(Link, at, 0, second, 0, 0, 1, 1f, -1, 0)
                    ],
                    SoundCommands =
                    [
                        new RoutineSoundCommand(Link, 0, first, 0, -1),
                        new RoutineSoundCommand(Link, at, second, 0, -1)
                    ]
                };
            }

            Add("in 0", Pick("in1", mainSubType), Pick("in2", subSubType));
            Add("out0", Pick("ot2", subSubType), Pick("ot1", mainSubType));
        }

        /// <summary>
        /// Adds a DAT's motion routines to the model, replacing any same-named routine from an earlier source (a PC's
        /// weapon battle pack overrides its race base).
        /// </summary>
        private static void AddRoutines(EntityModel model, IReadOnlyList<RawMotionRoutine>? routines)
        {
            if (routines == null) return;
            foreach (var routine in routines)
            {
                if (routine.Name.Length > 0) model.RawMotionRoutines[routine.Name] = routine;
            }
        }

        /// <summary>
        /// Modular character assembler stitching Race base skeleton, Face, and Armor/Weapon slots into a unified model.
        /// Automatically re-parents drawn weapon grip joints onto hand attach sockets. Builds the model from a fresh
        /// <see cref="CharacterModelBuilder"/>, sharing nothing with other calls; the resource manager keeps one builder so
        /// models share their race base, motion set and gear parts (#573).
        /// Clean-room implementation referencing FFXI weapon grip attach specifications in xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// </summary>
        public static EntityModel? AssembleCharacter(
            CharacterRace race,
            ushort faceModel,
            ReadOnlySpan<ushort> grapTable,
            Func<string, byte[]?> datByPath,
            Func<int, byte[]?> datByFileId) =>
            new CharacterModelBuilder(datByPath, datByFileId).Build(race, faceModel, grapTable);

        /// <summary>
        /// A character motion set (#573): a model with no meshes holding the merged clips and routines of a race, its worn
        /// weapons' battle packs, its body's waist set and the mannequin pose, which every model that matches shares
        /// (<see cref="EntityModel.ShareMotionsFrom"/>, <see cref="EntityModel.ShareClipsFrom"/>). Built the way a whole
        /// character always was: the race DAT's own clips and routines, then the clips of any part that carries some, then
        /// the locomotion, battle and waist packs, the reaction poses, the chair pack and the mannequin pose. The parts'
        /// routines are each model's (<see cref="EntityModel.BaseRoutines"/> and <see cref="EntityModel.PackRoutines"/>
        /// say where they go).
        /// </summary>
        internal static EntityModel BuildMotionSet(
            CharacterModelBuilder.MotionSetKey key,
            CharacterModelBuilder.RaceBase raceBase,
            IReadOnlyList<CharacterPart> clipParts,
            Func<string, RawDatContainer?> packByPath,
            Func<int, RawDatContainer?> packByFileId)
        {
            var race = key.Race;
            bool secondWaistSet = key.SecondWaistSet;
            var model = new EntityModel { Name = $"{race}_Motions", Skeleton = raceBase.Skeleton, IsCharacter = true };
            var primary = raceBase.Container;
            AddClipsWithStems(model, primary.Animations);
            MergeBodyRegionParts(model, primary.Animations);
            AddRoutines(model, primary.Routines);
            var baseRoutines = new Dictionary<string, RawMotionRoutine>(model.RawMotionRoutines, StringComparer.Ordinal);
            foreach (var part in clipParts)
            {
                foreach (var clip in part.Animations) model.Animations[clip.Name] = clip;
            }

            // Weapons the model's init hides (a PC's init links hwpc: the ranged weapon) stay out of sight until a routine shows them.
            foreach (int slot in InitialHiddenWeaponSlots(model.RawMotionRoutines))
            {
                if (slot is >= 0 and < 32) model.DefaultHiddenWeaponSlots |= 1 << slot;
            }
            model.RebuildMotionRoutines();

            // Layer upper-body (+1) and waist/skirt (+3) locomotion packs, plus weapon-specific battle pack,
            // on top of the base skeleton's own (lower-body) clips.
            // Format referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) ui/js/pclists.js.
            // Gated off by default - see EnableSpeculativeMotionPacks.
            if (key.MotionPacks)
            {
                var (_, upperPath, waistPath) = CharacterEquipmentResolver.GetLocomotionPackPaths(race, secondWaistSet);
                var overlaySources = new List<List<AnimationClip>>();
                if (packByPath(upperPath) is { } upper) overlaySources.Add(upper.Animations);
                if (packByPath(waistPath) is { } locomotionWaist) overlaySources.Add(locomotionWaist.Animations);

                // The weapon animation type: the equipped main weapon's Info section (0x45 byte 3), or the race's hand-to-hand
                // type unarmed (the key resolves it, CharacterModelBuilder.Build).
                int weaponAnimType = key.WeaponType;

                // Dual wield (#308): a sub weapon that is a weapon (not a shield or grip) swaps the battle pack for the
                // dual-wield pair, the main hand's (stance, ati*, moving swings, counters) and the off hand's (bti*, btf0...).
                string dualMainPath = string.Empty, dualSubPath = string.Empty;
                bool dualWield = key.DualWield
                    && CharacterEquipmentResolver.TryGetDualWieldPackPaths(race, weaponAnimType, key.DualSubType, out dualMainPath, out dualSubPath);

                // The battle pack loads by path only. A fallback through datByFileId once passed the pack's motion file
                // number (folder * 1000 + file, 32013 for Hume male club and staff) as a file id, which names no file or an
                // unrelated one (#203); the path already goes through the VFS and the game directory.
                string battlePath = dualWield ? dualMainPath : CharacterEquipmentResolver.GetBattlePackPath(race, weaponAnimType);
                var battle = packByPath(battlePath);
                var dualSub = dualWield ? packByPath(dualSubPath) : null;
                if (dualWield && (battle == null || dualSub == null))
                {
                    // A missing dual-wield pack falls back to the main weapon's own battle pack.
                    dualWield = false;
                    battlePath = CharacterEquipmentResolver.GetBattlePackPath(race, weaponAnimType);
                    battle = packByPath(battlePath);
                }

                List<AnimationClip>? battleAnims = null;
                if (battle != null)
                {
                    battleAnims = battle.Value.Animations;
                    // The weapon's swings, draw and sheathe (ati0-ati2, atf0, out0, in 0...) live in its battle pack.
                    AddRoutines(model, battle.Value.Routines);
                }

                if (dualWield && battleAnims != null)
                {
                    var off = dualSub!.Value;
                    battleAnims = [.. battleAnims, .. off.Animations];
                    AddRoutines(model, off.Routines);
                    AddDualWieldDrawRoutines(model, key.DualMainSubType, key.DualSubSubType);
                    model.IsDualWielding = true;
                }

                // The battle waist pack (#546): the skirt parts of the pack's stance, swings and draws (btl2, at02, inb2...) join
                // their stems below, so skirts and robes follow the battle motion instead of the idle's skirt tracks, plus the
                // whole-body reaction poses.
                List<AnimationClip>? battleWaist = null;
                if (battleAnims != null)
                {
                    battleWaist = LoadBattleWaist(packByPath, set => dualWield
                        ? CharacterEquipmentResolver.GetDualWieldWaistPackPath(race, weaponAnimType, set)
                        : CharacterEquipmentResolver.GetBattleWaistPackPath(race, weaponAnimType, set), secondWaistSet);
                    if (battleWaist != null) battleAnims = [.. battleAnims, .. BattleWaistParts(battleWaist, battleAnims)];
                }

                if (overlaySources.Count > 0 || (battleAnims != null && battleAnims.Count > 0))
                {
                    MergeLocomotionCategories(model, overlaySources, battleAnims);
                }

                if (battleAnims != null) ApplyReactionPoses(model, battleAnims, battleWaist);

                model.RebuildMotionRoutines();
            }

            // Last, as the motion packs above regroup the clips.
            ApplyChairPack(model, race, packByFileId);
            ApplyNpcMotionSet(model, race, secondWaistSet, packByFileId);
            if (key.Mannequin) ApplyMannequinPose(model, race, packByPath);

            var packRoutines = new Dictionary<string, RawMotionRoutine>(StringComparer.Ordinal);
            foreach (var (name, routine) in model.RawMotionRoutines)
            {
                if (!baseRoutines.TryGetValue(name, out var own) || !ReferenceEquals(own, routine)) packRoutines[name] = routine;
            }
            model.BaseRoutines = baseRoutines;
            model.PackRoutines = packRoutines;
            return model;
        }

        /// <summary>
        /// The weapon's whole-body reaction poses (#546 round 6): the guard / block pose <c>gdi6</c> and the parry pose
        /// <c>pyi6</c> from the battle waist pack (<see cref="CharacterEquipmentResolver.GetBattleWaistPackPath"/>), or the
        /// battle pack itself (Tarutaru). They replace the race's generic <c>gdi6</c> (from the locomotion waist pack) so the
        /// guard, block and parry are the weapon's: the sword's block is a braced lunge with the shield held up in front, its
        /// parry the sword raised across the body (checked against <c>Shield_Block_Retail.mp4</c>, 2026-11-13).
        /// </summary>
        private static void ApplyReactionPoses(EntityModel model, List<AnimationClip> battleAnims, List<AnimationClip>? waist)
        {
            foreach (var name in (ReadOnlySpan<string>)["gdi6", "pyi6"])
            {
                var clip = battleAnims.FirstOrDefault(a => a.Name == name) ?? waist?.FirstOrDefault(a => a.Name == name);
                if (clip != null) model.Animations[name] = clip;
            }
        }

        /// <summary>
        /// The clips of a battle waist pack, from the second waist set when the body takes it (<paramref name="secondWaistSet"/>),
        /// with the first set's clips for any name the second lacks: a few second-set packs leave out clips the first has
        /// (retail 2026-11-13: Hume male <c>ROM/32/31</c> has no <c>inb2</c> / <c>otb2</c>, the Kunai <c>98/57</c> no
        /// <c>pyi6</c>, Mithra <c>56/33</c> no <c>gdi6</c> / <c>dfi6</c> / <c>dbi6</c>; <c>BattleWaistPackRealDataTests</c>).
        /// Null when the pack is missing.
        /// </summary>
        private static List<AnimationClip>? LoadBattleWaist(Func<string, RawDatContainer?> packByPath, Func<bool, string> pathOf, bool secondWaistSet)
        {
            List<AnimationClip>? Load(bool set) => packByPath(pathOf(set))?.Animations;
            var first = Load(false);
            if (!secondWaistSet) return first;
            var second = Load(true);
            if (second == null || first == null) return second ?? first;
            var names = new HashSet<string>(second.Select(c => c.Name), StringComparer.Ordinal);
            return [.. second, .. first.Where(c => !names.Contains(c.Name))];
        }

        /// <summary>
        /// The skirt parts of a battle waist pack that belong to the battle pack's clips: a part-2 clip (<c>btl2</c>,
        /// <c>at02</c>-<c>at22</c>, <c>inb2</c> / <c>otb2</c>...) whose stem the battle pack has (<c>btl0</c> / <c>btl1</c>). Each
        /// keys only the waist joints (38-47 on Hume male) and has its stem's frame count. The whole-body poses (<c>gdi6</c>,
        /// <c>pyi6</c>, <c>dfi6</c>, <c>dbi6</c>) are left to <see cref="ApplyReactionPoses"/>; a part with no stem in the pack
        /// is left out, as it would add a clip of skirt tracks alone. Read from the retail packs (2026-11-13: Hume male sword
        /// <c>ROM/32/14</c> / <c>32/23</c>, <c>BattleWaistPackRealDataTests</c>).
        /// </summary>
        internal static IEnumerable<AnimationClip> BattleWaistParts(List<AnimationClip> waist, List<AnimationClip> battleAnims)
        {
            var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var clip in battleAnims) stems.Add(StripBodyRegionSuffix(clip.Name));
            foreach (var clip in waist)
            {
                if (clip.Name.Length != 4 || clip.Name[3] != '2') continue;
                if (stems.Contains(StripBodyRegionSuffix(clip.Name))) yield return clip;
            }
        }

        /// <summary>
        /// The <c>/sitchair</c> motions (#379): the race's chair pack (<see cref="CharacterEquipmentResolver.GetChairPackFileIds"/>)
        /// adds the clips <c>ci0</c> (sit down), <c>ci1</c> (the seated loop) and <c>ci2</c> (stand up), joined from the pack's
        /// legs and upper body and the waist file's parts, and the routines <c>chi0</c> (plays <c>ci0?</c>, then loops
        /// <c>ci1?</c>), <c>chi1</c> (<c>ci1?</c> alone) and <c>chi2</c> (<c>ci2?</c>). Read from the retail DATs (2026-11-13):
        /// the same three routines and clips in each race's pack, every track within that race's skeleton. No reference names
        /// the files. <b>Beyond xi-tools / XiPackets.</b>
        /// </summary>
        internal static void ApplyChairPack(EntityModel model, CharacterRace race, Func<int, RawDatContainer?> packByFileId)
        {
            var (packId, waistId) = CharacterEquipmentResolver.GetChairPackFileIds(race);
            if (JoinRacePack(model, packId, waistId, packByFileId) is not { } joined) return;
            foreach (var clip in joined.Clips) model.Animations.TryAdd(clip.Name, clip);
            AddRoutines(model, joined.Pack.Routines);
            model.RebuildMotionRoutines();
        }

        /// <summary>
        /// A race motion pack stored as a parts file (legs and upper body) and a waist file (<paramref name="waistId"/>, read
        /// when present), its clips joined by stem (<see cref="JoinBodyRegionParts"/>); null when the parts file is missing or
        /// any clip keys a joint <paramref name="model"/>'s skeleton lacks, as a pack meant for another skeleton would: it
        /// never replaces the race's own clips then. Used by the chair pack and the NPC motion set.
        /// </summary>
        private static (RawDatContainer Pack, List<AnimationClip> Clips)? JoinRacePack(EntityModel model, int partsId, int waistId, Func<int, RawDatContainer?> packByFileId)
        {
            if (partsId < 0 || packByFileId(partsId) is not { } pack) return null;
            var clips = new List<AnimationClip>(pack.Animations);
            if (packByFileId(waistId) is { } waist) clips.AddRange(waist.Animations);
            int count = model.Skeleton?.Count ?? 0;
            var joined = JoinBodyRegionParts(clips);
            foreach (var clip in joined)
            {
                foreach (int joint in clip.Tracks.Keys) if (count > 0 && joint >= count) return null;
            }
            return (pack, joined);
        }

        /// <summary>
        /// The race's NPC motion set (#967, <see cref="CharacterEquipmentResolver.GetNpcMotionSetFileIds"/>): its idle, walk and
        /// run, joined from the set's legs and upper body and the waist file's parts, go in beside the race's own under
        /// <see cref="NpcStanceResolver.NpcIdleClip"/>, <see cref="NpcStanceResolver.NpcWalkClip"/> and
        /// <see cref="NpcStanceResolver.NpcRunClip"/>, keeping their names (<c>idl</c>, <c>wlk</c>, <c>run</c>), as the retail
        /// client reports Gondebaud's NPC idle as <c>idl0</c>. <see cref="NpcStanceResolver"/> plays them for a race-model NPC
        /// sent with sub-animation 1. A set keyed to joints this skeleton lacks is left out.
        /// </summary>
        internal static void ApplyNpcMotionSet(EntityModel model, CharacterRace race, bool secondWaistSet, Func<int, RawDatContainer?> packByFileId)
        {
            var (partsId, waistId) = CharacterEquipmentResolver.GetNpcMotionSetFileIds(race, secondWaistSet);
            if (JoinRacePack(model, partsId, waistId, packByFileId) is not { } joined) return;
            foreach (var clip in joined.Clips)
            {
                string? key = clip.Name switch
                {
                    "idl" => NpcStanceResolver.NpcIdleClip,
                    "wlk" => NpcStanceResolver.NpcWalkClip,
                    "run" => NpcStanceResolver.NpcRunClip,
                    _ => null,
                };
                if (key != null) model.Animations[key] = clip;
            }
        }

        /// <summary>
        /// A mannequin stands still in its pose: its idle is the race's <c>mq0</c>, joined from the pose file's legs and upper body
        /// and the next file's waist, in place of the race's breathing idle (retail, 2026-11-07: the mannequin holds still while
        /// its window spins it). The pose byte of the item's extra data (LandSandBoat <c>Exdata::Mannequin::Pose</c>) would pick
        /// <c>mq1</c>-<c>mq4</c>; it is not read yet, as no retail mannequin was seen in another pose.
        /// </summary>
        public static void ApplyMannequinPose(EntityModel model, CharacterRace race, Func<string, byte[]?> datByPath, int pose = 0) =>
            ApplyMannequinPose(model, race, path => datByPath(path) is { Length: > 0 } dat ? ParseDatContainer(dat, path) : null, pose);

        internal static void ApplyMannequinPose(EntityModel model, CharacterRace race, Func<string, RawDatContainer?> packByPath, int pose = 0)
        {
            var (partsPath, waistPath) = CharacterEquipmentResolver.GetMannequinPosePaths(race);
            if (partsPath.Length == 0 || packByPath(partsPath) is not { } parts) return;
            var clips = new List<AnimationClip>(parts.Animations);
            if (packByPath(waistPath) is { } waist) clips.AddRange(waist.Animations);
            string stem = $"mq{pose}";
            clips.RemoveAll(c => !c.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) || c.Name.Length != stem.Length + 1);
            var joined = JoinBodyRegionParts(clips).Find(c => c.Name.Equals(stem, StringComparison.OrdinalIgnoreCase));
            if (joined == null) return;
            foreach (var name in new[] { "idl", "idl0", "idl1", "idl2", "std", "std0" }) model.Animations.Remove(name);
            model.Animations["idl"] = joined;
        }

        /// <summary>
        /// Groups a body's own clips plus any overlay-pack clips (upper body, waist/skirt)
        /// by their body-region-stripped category name (e.g. "idl0"/"idl1"/"idl2" -&gt; "idl"), and replaces
        /// EntityModel.Animations with composite AnimationClips per category.
        /// When a battle pack is provided, battle clips (e.g. "btl0"/"btl1" -&gt; "btl", attacks) are also merged.
        /// Locomotion clips from the battle pack (e.g. "wlk1", "run1") are mapped to combat variants ("cwlk", "crun")
        /// so they do not clobber normal resting locomotion clips.
        /// Format referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// </summary>
        internal static void MergeLocomotionCategories(
            EntityModel model,
            List<List<AnimationClip>> overlaySources,
            List<AnimationClip>? battleAnims = null)
        {
            var byCategory = new Dictionary<string, List<AnimationClip>>(StringComparer.OrdinalIgnoreCase);

            void AddClip(AnimationClip clip)
            {
                string category = StripBodyRegionSuffix(clip.Name);
                if (!byCategory.TryGetValue(category, out var list))
                {
                    list = new List<AnimationClip>();
                    byCategory[category] = list;
                }
                list.Add(clip);
            }

            foreach (var baseClip in model.Animations.Values)
            {
                AddClip(baseClip);
            }

            foreach (var source in overlaySources)
            {
                foreach (var clip in source)
                {
                    AddClip(clip);
                }
            }

            model.Animations.Clear();

            foreach (var kvp in byCategory)
            {
                var sources = kvp.Value;
                if (sources.Count == 0) continue;

                var tracks = new Dictionary<int, BoneAnimationTrack>();
                foreach (var clip in sources)
                {
                    foreach (var trackKvp in clip.Tracks)
                    {
                        tracks[trackKvp.Key] = trackKvp.Value;
                    }
                }

                var timingSource = sources[0];
                model.Animations[kvp.Key] = new AnimationClip
                {
                    Name = kvp.Key,
                    NumFrames = timingSource.NumFrames,
                    KeyFrameDuration = timingSource.KeyFrameDuration,
                    Tracks = tracks
                };
            }

            if (battleAnims != null && battleAnims.Count > 0)
            {
                var battleByCategory = new Dictionary<string, List<AnimationClip>>(StringComparer.OrdinalIgnoreCase);
                foreach (var clip in battleAnims)
                {
                    string category = StripBodyRegionSuffix(clip.Name);
                    if (!battleByCategory.TryGetValue(category, out var list))
                    {
                        list = new List<AnimationClip>();
                        battleByCategory[category] = list;
                    }
                    list.Add(clip);
                }

                foreach (var kvp in battleByCategory)
                {
                    string cat = kvp.Key;
                    var sources = kvp.Value;
                    if (sources.Count == 0) continue;

                    var tracks = new Dictionary<int, BoneAnimationTrack>();

                    // If an existing resting locomotion clip exists for this category (e.g. wlk, run, mvb, mvl, mvr),
                    // inherit its lower-body and waist tracks so the legs continue walking/running/strafing smoothly.
                    bool hasExisting = model.Animations.TryGetValue(cat, out var existingClip);
                    if (hasExisting && existingClip != null)
                    {
                        foreach (var (jointIdx, baseTrack) in existingClip.Tracks)
                        {
                            tracks[jointIdx] = baseTrack;
                        }
                    }

                    // Layer the combat battle pack tracks on top (overriding upper body arms/torso/hands with combat stance tracks)
                    foreach (var clip in sources)
                    {
                        foreach (var trackKvp in clip.Tracks)
                        {
                            tracks[trackKvp.Key] = trackKvp.Value;
                        }
                    }

                    var timingSource = hasExisting && existingClip != null ? existingClip : sources[0];

                    // Graft missing idle tracks (e.g. waist joints 4, 5, 18-25 and sheathed weapon mounts)
                    // onto the battle clip so skirts and resting mounts are not left in static bind pose.
                    // Clean-room implementation referencing xi-model-viewer (https://github.com/vekien/xi-model-viewer) graftIdleWaist.
                    if (model.Animations.TryGetValue("idl", out var idleClip))
                    {
                        foreach (var (jointIdx, idleTrack) in idleClip.Tracks)
                        {
                            if (!tracks.ContainsKey(jointIdx))
                            {
                                tracks[jointIdx] = idleTrack;
                            }
                        }
                    }

                    var compositeClip = new AnimationClip
                    {
                        Name = hasExisting ? $"c{cat}" : cat,
                        NumFrames = timingSource.NumFrames,
                        KeyFrameDuration = timingSource.KeyFrameDuration,
                        Tracks = tracks
                    };

                    if (!hasExisting)
                    {
                        model.Animations[cat] = compositeClip;
                    }
                    else
                    {
                        // Existing resting locomotion clips (e.g. wlk, run, mvb, mvl, mvr, ded):
                        // Do NOT overwrite the resting animation!
                        // Instead, save with a combat prefix (e.g. "cwlk", "crun", "cmvb", "cmvl", "cmvr")
                        model.Animations[$"c{cat}"] = compositeClip;
                    }
                }
            }
        }

        /// <summary>
        /// A ranged weapon DAT's RangeType: Info section (0x45) byte 14, or -1. Field from xi-model-viewer
        /// (https://github.com/vekien/xi-model-viewer, ui/js/dat/inspect.js RANGE_TYPE: 1 wind, 2 string, 3 marksmanship,
        /// 4 throwing weapon, 5 throwing ammo, 6 archery, 10 / 11 handbell); on the retail Hume male ranged DATs
        /// (2026-10-07) the flutes (model ids 64-71) carry 1, the harps (72-81) 2, the guns and crossbows 3, the bows (their
        /// meshes also bind to the bowstring joints) 6, the handbells (113, 121) 11, and the 3-vertex stubs (1-21, 159-255) 0. The values match the race base's ranged routines <c>lc01</c>-<c>lc11</c> /
        /// <c>ls01</c>-<c>ls11</c> (wind <c>sf?</c>, string <c>sh?</c>, gun <c>gu?</c>, throw <c>na?</c>, bow <c>yu?</c>,
        /// geomancy <c>gc?</c>), which xi-tools docs/ability/mixer.md numbers by the weapon's RangeType. A stub's 0 reads as
        /// none: <c>lc00</c> / <c>ls00</c> are the singing routines (played by songs, not by a ranged attack).
        /// </summary>
        internal static int ReadRangedType(ReadOnlySpan<byte> dat)
        {
            var headers = DatSectionWalker.ReadHeaders(dat);
            for (int h = 0; h < headers.Count; h++)
            {
                var head = headers[h];
                if (head.TypeCode == DatSectionType.Info && head.DataOffset + 15 <= dat.Length)
                {
                    byte value = dat[head.DataOffset + 14];
                    return value is 0 or 0xFF ? -1 : value;
                }
            }
            return -1;
        }

        /// <summary>
        /// The render scale per size class from the model's first <c>info</c> section (Section 0x45 bytes 10-13 over 100;
        /// see <see cref="EntityModel.SizeScaleFor"/>), or null without one. A byte of 0, 0xFF (unset, xi-model-viewer
        /// "default") or under 10 reads as 1: the player race DATs carry 0 or 1 in byte 13 next to 82 / 87 / 92, which is
        /// their mount size class, not a size (<see cref="ReadMountSizeClass"/>).
        /// Section format referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) <c>ui/js/dat/inspect.js</c>.
        /// </summary>
        internal static float[]? ReadSizeScales(ReadOnlySpan<byte> dat)
        {
            int offset = InfoOffset(dat, "info", 14);
            if (offset < 0) return null;
            var scales = new float[4];
            for (int i = 0; i < 4; i++)
            {
                byte b = dat[offset + 10 + i];
                scales[i] = b is < 10 or 0xFF ? 1f : b / 100f;
            }
            return scales;
        }

        /// <summary>
        /// A player race's mount size class (#768): its race DAT's <c>info</c> byte 13, 1 for the Elvaan (male and female) and
        /// the Galka, 0 for the Hume, Tarutaru and Mithra (read 2026-12-02). A mount is drawn at its own <c>info</c> size for
        /// this class (<see cref="EntityModel.SizeScaleFor"/>, <see cref="MountModels.MountScale"/>). 0 for any other value
        /// (the NPC child races carry a size there) or without an <c>info</c> section. **Beyond xi-model-viewer**, which does
        /// not name byte 13.
        /// </summary>
        internal static byte ReadMountSizeClass(ReadOnlySpan<byte> dat)
        {
            int offset = InfoOffset(dat, "info", 14);
            return offset >= 0 && dat[offset + 13] == 1 ? (byte)1 : (byte)0;
        }

        /// <summary>
        /// Where the data of the DAT's first Info section (0x45) named <paramref name="id"/> with at least
        /// <paramref name="minBytes"/> bytes starts (<c>info</c>, a mount's <c>moun</c>); -1 without one.
        /// </summary>
        internal static int InfoOffset(ReadOnlySpan<byte> dat, string id, int minBytes)
        {
            foreach (var head in DatSectionWalker.ReadHeaders(dat))
            {
                if (head.TypeCode == DatSectionType.Info && head.DatId.StartsWith(id, StringComparison.Ordinal)
                    && head.DataSizeBytes >= minBytes && head.DataOffset + minBytes <= dat.Length) return head.DataOffset;
            }
            return -1;
        }

        /// <summary>The weapon slot of a <c>wepN</c> mesh section, or null.</summary>
        internal static int? WeaponSlotOf(string sectionName) =>
            sectionName.Length == 4 && sectionName.StartsWith("wep", StringComparison.Ordinal) && char.IsDigit(sectionName[3])
                ? sectionName[3] - '0'
                : null;

        /// <summary>
        /// The weapon slots a model's <c>init</c> routine leaves hidden (op 0x75, following its links within the model):
        /// Prince Trion's model 64 runs <c>wof4</c> ("weapon off") from <c>init</c>, hiding the sword and scabbard of its
        /// <c>wep4</c> folder, which <c>won4</c> would show again; drawn anyway they hung at his hips pointing outward (#163).
        /// Links to the shared <c>ROM/0/0</c> weapon routines count too: a PC race base's <c>init</c> links <c>hwpc</c>, which
        /// hides the ranged weapon (slot 2, #158).
        /// </summary>
        internal static HashSet<int> InitialHiddenWeaponSlots(IReadOnlyDictionary<string, RawMotionRoutine> routines)
        {
            var state = new Dictionary<int, bool>();
            void Walk(RawMotionRoutine routine, int depth)
            {
                if (depth > 4) return;
                foreach (var command in routine.Commands)
                {
                    if (command.Op == 0x75 && command.WeaponSlot >= 0) state[command.WeaponSlot] = command.HideWeapon;
                    else if (command.Op is 0x03 or 0x3B && routines.TryGetValue(command.Reference, out var child)) Walk(child, depth + 1);
                    else if (command.Op is 0x03 or 0x3B && SharedWeaponRoutines.ByName.TryGetValue(command.Reference, out var shared))
                    {
                        foreach (var (slot, hide) in shared) state[slot] = hide;
                    }
                }
            }
            if (routines.TryGetValue("init", out var init)) Walk(init, 0);
            var hidden = new HashSet<int>();
            foreach (var (slot, hide) in state) if (hide) hidden.Add(slot);
            return hidden;
        }

        /// <summary>
        /// Adds a model's own clips under their names (the last copy in file order wins) and names each stem
        /// (<c>idl</c> for <c>idl0</c>-<c>idl2</c>) after its part 0, else its first part in file order. A stem never
        /// replaces a clip of that exact name. <see cref="MergeBodyRegionParts"/> then replaces the stems whose parts
        /// animate disjoint joints with the joined clip, so part 0 stands for the stem only where the parts overlap:
        /// alternative variants rather than body regions, e.g. the elemental models 11 and 12 (<c>ROM/97/61</c> stores
        /// <c>idl1</c> before <c>idl0</c>, each driving all 16 joints; #75).
        /// </summary>
        internal static void AddClipsWithStems(EntityModel model, List<AnimationClip> clips)
        {
            var ownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var clip in clips)
            {
                model.Animations[clip.Name] = clip;
                ownNames.Add(clip.Name);
            }
            foreach (var clip in clips)
            {
                string stem = StripBodyRegionSuffix(clip.Name);
                if (stem == clip.Name || ownNames.Contains(stem)) continue;
                if (clip.Name[^1] == '0') model.Animations[stem] = clip;
                else model.Animations.TryAdd(stem, clip);
            }
        }

        /// <summary>
        /// Joins a motion stored in body-region parts into one clip under its stem name: a fixed NPC model (Curilla,
        /// model 69) carries <c>wlk0</c> (16 joints: legs), <c>wlk1</c> (73: upper body, arms and the weapon joints) and
        /// <c>wlk2</c> (10: waist), and the stem used to name only the first part in file order, so a walk moved the legs
        /// alone, the upper body stayed in its bind pose with the sword at the floor (#163), and <c>run</c> was the
        /// waist part. Parts are joined only when they animate disjoint joints; same-stem clips that each move the whole
        /// skeleton (a monster's swings <c>at0</c>-<c>at2</c>) are different motions and keep the first as the stem.
        /// </summary>
        internal static void MergeBodyRegionParts(EntityModel model, List<AnimationClip> clips)
        {
            foreach (var joined in JoinBodyRegionParts(clips)) model.Animations[joined.Name] = joined;
            foreach (var carried in CarryIdleOverlay(clips)) model.Animations[carried.Name] = carried;
        }

        /// <summary>
        /// Lays the idle's short overlay part (see <see cref="OverlayParts"/>: the bee's 4-frame wing beat <c>idl1</c>) over
        /// every motion stored as a single part 0 of at least twice its length (<c>wlk0</c>, <c>run0</c>, the swings
        /// <c>at00</c>...). The parts play as separate channels and a motion with no part 1 leaves the wing channel playing,
        /// so the wings keep beating while the bee walks, runs or attacks (#132 round 2: they stopped while moving); not on
        /// the death and corpse clips (<c>ded</c>, <c>cor</c>), which is a guess. Joined
        /// under the stem name, which is what the routines (<c>wlk?</c>, <c>at0?</c>) and the stance resolver look up.
        /// </summary>
        internal static List<AnimationClip> CarryIdleOverlay(List<AnimationClip> clips)
        {
            var result = new List<AnimationClip>();
            var byName = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
            foreach (var clip in clips) byName[clip.Name] = clip;
            var idleParts = new List<AnimationClip>();
            foreach (var name in (ReadOnlySpan<string>)["idl0", "idl1", "idl2"])
            {
                if (byName.TryGetValue(name, out var part)) idleParts.Add(part);
            }
            if (idleParts.Count < 2 || OverlayParts(idleParts, out var idleBase) == null) return result;
            var overlays = idleParts.FindAll(p => !ReferenceEquals(p, idleBase));

            foreach (var clip in byName.Values)
            {
                string stem = StripBodyRegionSuffix(clip.Name);
                if (stem == clip.Name || clip.Name[^1] != '0' || stem.Equals("idl", StringComparison.OrdinalIgnoreCase)
                    || stem.Equals("ded", StringComparison.OrdinalIgnoreCase) || stem.Equals("cor", StringComparison.OrdinalIgnoreCase)) continue; // not on a corpse
                if (byName.ContainsKey(stem + "1") || byName.ContainsKey(stem + "2") || byName.ContainsKey(stem)) continue;
                var tracks = new Dictionary<int, BoneAnimationTrack>(clip.Tracks);
                bool applied = false;
                foreach (var overlay in overlays)
                {
                    if (overlay.DurationSeconds * 2 > clip.DurationSeconds) continue;
                    foreach (var (joint, track) in overlay.Tracks)
                    {
                        if (track.IsReset) continue;
                        tracks[joint] = new BoneAnimationTrack
                        {
                            JointIndex = track.JointIndex,
                            Rotations = track.Rotations,
                            Translations = track.Translations,
                            Scales = track.Scales,
                            PartDurationSeconds = overlay.DurationSeconds,
                            LoopsAlways = true
                        };
                        applied = true;
                    }
                }
                if (applied) result.Add(new AnimationClip { Name = stem, NumFrames = clip.NumFrames, KeyFrameDuration = clip.KeyFrameDuration, Tracks = tracks });
            }
            return result;
        }

        /// <summary>
        /// The joined clips of every stem whose parts animate disjoint joints (see <see cref="MergeBodyRegionParts"/>),
        /// named by the stem. Used for models and for event motion banks, which store gestures the same way.
        /// </summary>
        public static List<AnimationClip> JoinBodyRegionParts(IEnumerable<AnimationClip> clips)
        {
            // One clip per part name, the last in file order as the model's own entries keep it: some fixed models store
            // every part twice (the Tarutaru of Lower Jeuno event 70, models 1443-1445, carry two of each idl0-idl2,
            // wlk0-wlk2 and run0-run2), and the copies overlapping each other kept the parts from joining, so `run` was the
            // first part in the file, the waist alone on Makki-Chebukki (#197).
            var byStem = new Dictionary<string, Dictionary<string, AnimationClip>>(StringComparer.OrdinalIgnoreCase);
            foreach (var clip in clips)
            {
                string stem = StripBodyRegionSuffix(clip.Name);
                if (stem == clip.Name) continue;
                if (!byStem.TryGetValue(stem, out var named)) byStem[stem] = named = new Dictionary<string, AnimationClip>(StringComparer.OrdinalIgnoreCase);
                named[clip.Name] = clip;
            }
            var joinedClips = new List<AnimationClip>();
            foreach (var (stem, named) in byStem)
            {
                var parts = new List<AnimationClip>(named.Values);
                if (parts.Count < 2) continue;
                var tracks = new Dictionary<int, BoneAnimationTrack>();
                bool disjoint = true;
                foreach (var part in parts)
                {
                    foreach (var (joint, track) in part.Tracks)
                    {
                        if (!tracks.TryAdd(joint, track)) disjoint = false;
                    }
                }
                // Timing from the part that moves the most joints (the parts of one motion mostly share it in the retail models).
                var timing = parts[0];
                foreach (var part in parts) if (part.Tracks.Count > timing.Tracks.Count) timing = part;
                bool overlay = false;
                if (!disjoint)
                {
                    if (OverlayParts(parts, out timing) is not { } overlaid) continue;
                    tracks = overlaid;
                    overlay = true;
                }
                // A part of another length keeps it: each part plays as its own channel and loops at its own length (the
                // bee's wings, idl1 / btl1, flap in 4 frames while its body idles over 80; joined at the body's length they
                // barely moved, #132 round 1).
                foreach (var part in parts)
                {
                    if (ReferenceEquals(part, timing) || MathF.Abs(part.DurationSeconds - timing.DurationSeconds) < 0.001f) continue;
                    foreach (var (joint, track) in part.Tracks)
                    {
                        // Only the tracks the joined clip took from this part (an overlay part's reset entries are not).
                        if (!tracks.TryGetValue(joint, out var taken) || !ReferenceEquals(taken, track)) continue;
                        tracks[joint] = new BoneAnimationTrack
                        {
                            JointIndex = track.JointIndex,
                            Rotations = track.Rotations,
                            Translations = track.Translations,
                            Scales = track.Scales,
                            PartDurationSeconds = part.DurationSeconds,
                            LoopsAlways = overlay,
                            IsReset = track.IsReset
                        };
                    }
                }
                joinedClips.Add(new AnimationClip
                {
                    Name = stem,
                    NumFrames = timing.NumFrames,
                    KeyFrameDuration = timing.KeyFrameDuration,
                    Tracks = tracks
                });
            }
            return joinedClips;
        }

        /// <summary>
        /// Joins parts that all key every joint, some of them only as reset entries (<see cref="BoneAnimationTrack.IsReset"/>):
        /// the part that keys the most joints is the base, and each other part whose keyed joints are a small subset of it
        /// (at most half) and whose loop is at most half as long lays its keys over the base's. The bee (model 272, <c>ROM/172/70</c>, #132 round 1) idles with
        /// <c>idl0</c> (80 frames, every joint keyed, the wings held still) and <c>idl1</c> (4 frames, only the wings 14 and
        /// 15 keyed, the rest reset): the wings flap only with <c>idl1</c> laid over. Null when the parts are variants of a
        /// motion rather than an overlay (the elemental models 11 and 12, whose parts are as long as each other), which keep
        /// part 0. A scan of models 1-3500 (2026-10-12) finds 52 such stems on 15 models: the bees 272, 273, 1936 and 2919
        /// (12 joints keyed in 4 frames over 80), 448 / 449 (3 in 4 frames over 120), 1720 / 1721 / 2229 and 2012 / 2013 (4-5
        /// in 8 frames, every stance and locomotion stem), 1818 (2 in 2 frames), and 2162 / 2165 / 2168 (a 2-frame pose of
        /// 1-2 joints held over each stance).
        /// <b>Beyond xi-model-viewer</b>, which pins reset joints to the bind pose.
        /// </summary>
        private static Dictionary<int, BoneAnimationTrack>? OverlayParts(List<AnimationClip> parts, out AnimationClip timing)
        {
            static int Keyed(AnimationClip clip)
            {
                int count = 0;
                foreach (var track in clip.Tracks.Values) if (!track.IsReset) count++;
                return count;
            }

            timing = parts[0];
            foreach (var part in parts) if (Keyed(part) > Keyed(timing)) timing = part;
            var tracks = new Dictionary<int, BoneAnimationTrack>(timing.Tracks);
            int baseKeyed = Keyed(timing);
            foreach (var part in parts)
            {
                if (ReferenceEquals(part, timing)) continue;
                int keyed = Keyed(part);
                // A short loop (the wings beat in 4 frames against the body's 80); parts of one length are variants.
                if (keyed == 0 || keyed * 2 > baseKeyed || part.DurationSeconds * 2 > timing.DurationSeconds) return null;
                foreach (var (joint, track) in part.Tracks)
                {
                    if (!track.IsReset) tracks[joint] = track;
                }
            }
            return tracks;
        }

        /// <summary>
        /// Strips a trailing body-region digit (0=lower, 1=upper, 2=waist) from a clip name,
        /// e.g. "idl0" -&gt; "idl". Names without a recognized trailing digit are left unchanged.
        /// </summary>
        private static string StripBodyRegionSuffix(string clipName)
        {
            if (clipName.Length >= 2 && clipName[^1] is >= '0' and <= '2')
            {
                return clipName[..^1];
            }
            return clipName;
        }

        /// <summary>
        /// Builds parent joint overrides for drawn weapons by resolving grip references to hand sockets.
        /// Main hand maps to reference 127 (Right hand), Sub hand maps to reference 126 (Left hand).
        /// Format referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// </summary>
        public static Dictionary<int, int> ResolveWeaponParentOverrides(
            Skeleton skeleton,
            IReadOnlyList<(CharacterSlot Slot, ReadOnlyMemory<byte> Dat)> weaponDats)
        {
            var overrides = new Dictionary<int, int>();
            var refs = skeleton.References;
            if (refs.Count <= 127) return overrides;

            for (int w = 0; w < weaponDats.Count; w++)
            {
                var (slot, dat) = weaponDats[w];

                // 1. Check Info section (0x45) for weapon animation type (byte 3) and standardJointIndex (byte 6)
                byte animTypeByte = 0xFF;
                byte stdJointByte = 0xFF;
                var headers = DatSectionWalker.ReadHeaders(dat.Span);
                for (int h = 0; h < headers.Count; h++)
                {
                    var head = headers[h];
                    if (head.TypeCode == DatSectionType.Info && head.DataOffset + 7 <= dat.Length)
                    {
                        animTypeByte = dat.Span[head.DataOffset + 3];
                        stdJointByte = dat.Span[head.DataOffset + 6];
                        break;
                    }
                }

                // Shields (in Sub slot) have animType 0xFF or stdJoint 125 (shield back mount) or 0xFF,
                // and are skinned directly to the left hand (reference 126) or the forearm. They must NOT be re-parented.
                // The off-hand claw of a hand-to-hand weapon reads the same (animType 0xFF, stdJoint 125) but is skinned to
                // the mount itself, which the battle stance holds exactly on the left hand and the swings, flinches and
                // cross-fades let drift off it: that mount is re-parented into the left hand (#546).
                if (slot == CharacterSlot.Sub && (animTypeByte == 0xFF || stdJointByte == 125 || stdJointByte == 0xFF))
                {
                    if (stdJointByte == 125 && IsSkinnedOnlyTo(dat.Span, refs[125].Index) && refs[125].Index != refs[126].Index)
                    {
                        overrides[refs[125].Index] = refs[126].Index;
                    }
                    continue;
                }

                int handRefIdx = slot == CharacterSlot.Sub ? 126 : 127;
                int handJoint = refs[handRefIdx].Index;

                int? gripJoint = null;
                if (stdJointByte != 0xFF && stdJointByte < refs.Count)
                {
                    gripJoint = refs[stdJointByte].Index;
                }

                // 2. If no valid Info standardJointIndex, extract lowest positive vertex joint index
                if (!gripJoint.HasValue)
                {
                    var weaponContainer = ParseDatContainer(dat.Span, "WeaponInspect");
                    int minJoint = -1;
                    for (int m = 0; m < weaponContainer.Meshes.Count; m++)
                    {
                        var mesh = weaponContainer.Meshes[m];
                        for (int v = 0; v < mesh.Vertices.Length; v++)
                        {
                            int j0 = mesh.Vertices[v].Joint0;
                            int j1 = mesh.Vertices[v].Joint1;
                            if (j0 > 0 && (minJoint == -1 || j0 < minJoint)) minJoint = j0;
                            if (j1 > 0 && (minJoint == -1 || j1 < minJoint)) minJoint = j1;
                        }
                    }

                    if (minJoint > 0)
                    {
                        gripJoint = minJoint;
                    }
                }

                if (gripJoint.HasValue && gripJoint.Value != handJoint)
                {
                    overrides[gripJoint.Value] = handJoint;
                }
            }

            return overrides;
        }

        /// <summary>
        /// Whether every skinned vertex of a gear DAT's meshes binds to <paramref name="joint"/> alone: the hand-to-hand
        /// off-hand claws (Elvaan male sub looks 117-183 on mount joint 98), not the shields (skinned to the left hand, joint
        /// 66, or the forearm 68). Scan of Elvaan male sub looks 1-1099, 2026-11-13.
        /// </summary>
        private static bool IsSkinnedOnlyTo(ReadOnlySpan<byte> dat, int joint)
        {
            var container = ParseDatContainer(dat, "WeaponInspect");
            bool any = false;
            foreach (var mesh in container.Meshes)
            {
                foreach (var v in mesh.Vertices)
                {
                    if (v.Joint0 >= 0 && v.Joint0 != joint || v.Joint1 >= 0 && v.Joint1 != joint) return false;
                    any |= v.Joint0 >= 0;
                }
            }
            return any;
        }

        /// <summary>
        /// Loads an NPC, Monster, or Trust entity model from its numeric ModelId. A fixed humanoid NPC (Apururu, Curilla)
        /// bundles gear meshes in one DAT, so its own occludeTypes hide its hair and skin under the hat and sleeves, as on
        /// an assembled PC (#181). Monster DATs declare nothing that hides a piece.
        /// </summary>
        public static EntityModel? LoadMonsterModel(uint modelId, Func<int, byte[]?> datByFileId)
        {
            if (ReadMonsterDats(modelId, datByFileId) is not { } dats) return null;
            var (primary, primaryFile, parts) = dats;

            if (parts.Count > 0)
            {
                GordianLog.Debug(LogCategories.Res, $"Monster_{modelId}: built on {DecodedTexture.FileLabel(primaryFile)} with {parts.Count} part DAT(s) (#608).");
                return AssembleModel(primary, parts.ConvertAll(p => (ReadOnlyMemory<byte>)p.Dat), $"Monster_{modelId}",
                    gearOcclusion: new GearOcclusion(), primarySource: DecodedTexture.FileLabel(primaryFile),
                    extraSources: parts.ConvertAll(p => (string?)DecodedTexture.FileLabel(p.FileId)));
            }

            return AssembleModel(primary, null, $"Monster_{modelId}", gearOcclusion: new GearOcclusion(), primarySource: DecodedTexture.FileLabel(primaryFile));
        }

        /// <summary>
        /// The body of a monster-table model (#713): its skeleton's reference 44 reach and its <c>info</c> scales, read from
        /// the DATs <see cref="LoadMonsterModel"/> builds it from (the base a part model names, #608) without decoding meshes,
        /// textures or motions. The skeleton and scales come from the same DATs the built model takes them from. Null when
        /// the model's file is missing.
        /// </summary>
        internal static ModelBody? ReadMonsterBody(uint modelId, Func<int, byte[]?> datByFileId)
        {
            if (ReadMonsterDats(modelId, datByFileId) is not { } dats) return null;
            var skeleton = ReadSkeleton(dats.Primary, DecodedTexture.FileLabel(dats.PrimaryFile));
            for (int i = 0; skeleton == null && i < dats.Parts.Count; i++) skeleton = ReadSkeleton(dats.Parts[i].Dat, DecodedTexture.FileLabel(dats.Parts[i].FileId));
            return new ModelBody(skeleton?.BodyReach, ReadSizeScales(dats.Primary), IsCharacter: false);
        }

        /// <summary>
        /// The body of a race model (#713): the reach of the race's base skeleton (<see cref="CharacterEquipmentResolver.GetBaseSkeletonPath"/>),
        /// the skeleton every look of that race is built on, and that DAT's <c>info</c> scales, the race's size per build
        /// (#717). Null when the race has no base DAT or it is missing.
        /// </summary>
        internal static ModelBody? ReadRaceBody(CharacterRace race, Func<string, byte[]?> datByPath)
        {
            string path = CharacterEquipmentResolver.GetBaseSkeletonPath(race);
            if (string.IsNullOrEmpty(path)) return null;
            if (datByPath(path) is not { Length: > 0 } dat)
            {
                GordianLog.Warn(LogCategories.Res, $"Could not load base skeleton DAT for {race} at '{path}': its characters bump at a Hume's radius.");
                return null;
            }
            var scales = ReadSizeScales(dat);
            if (scales == null) GordianLog.Warn(LogCategories.Res, $"Base skeleton DAT for {race} at '{path}' has no info sizes: its characters are drawn at 1.");
            return new ModelBody(ReadSkeleton(dat, path)?.BodyReach, scales, IsCharacter: true);
        }

        /// <summary>
        /// The skeleton of a DAT's first Skeleton section (0x29) that decodes, decoding nothing else; null without one. A
        /// malformed section is skipped, as <see cref="ParseDatContainer"/> skips it (#310), so the read and the built model
        /// take the same skeleton.
        /// </summary>
        /// <param name="source">The DAT's label or path and the read it serves, for the log line.</param>
        internal static Skeleton? ReadSkeleton(ReadOnlySpan<byte> dat, string source)
        {
            var headers = DatSectionWalker.ReadHeaders(dat);
            foreach (var h in headers)
            {
                if (h.TypeCode != DatSectionType.Skeleton || h.DataOffset + h.DataSizeBytes > dat.Length) continue;
                Skeleton? skeleton;
                try
                {
                    skeleton = SkeletonDecoder.DecodeSkeleton(dat.Slice(h.DataOffset, h.DataSizeBytes));
                }
                catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException or OverflowException)
                {
                    GordianLog.Warn(LogCategories.Res, $"{source}: skeleton read skipped malformed skeleton section '{h.DatId}' at 0x{h.Offset:X}: {ex.GetType().Name}.");
                    continue;
                }
                if (skeleton != null) return skeleton;
            }
            return null;
        }

        /// <summary>
        /// The DATs a monster-table model is built from: its own file, or for a part model (#608) the base it names
        /// (<see cref="FindBaseModel"/>, followed up to <see cref="MaxBaseModelDepth"/> times) as the primary and the part DATs
        /// after it, base first. Null for model 0 or a missing file.
        /// </summary>
        private static (byte[] Primary, int PrimaryFile, List<(byte[] Dat, int FileId)> Parts)? ReadMonsterDats(uint modelId, Func<int, byte[]?> datByFileId)
        {
            if (modelId == 0) return null;

            int fileId = CharacterEquipmentResolver.GetMonsterFileId(modelId);
            byte[]? dat = datByFileId(fileId);
            if (dat == null || dat.Length == 0)
            {
                return null;
            }

            // A part model (#608) names the model it is built on: compose that base with this DAT's parts.
            var parts = new List<(byte[] Dat, int FileId)>();
            byte[] primary = dat;
            int primaryFile = fileId;
            var seen = new HashSet<uint> { modelId };
            while (parts.Count < MaxBaseModelDepth && FindBaseModel(primary) is uint baseId && seen.Add(baseId))
            {
                int baseFile = CharacterEquipmentResolver.GetMonsterFileId(baseId);
                if (baseFile == CharacterEquipmentResolver.NoModelFileId || datByFileId(baseFile) is not { Length: > 0 } baseDat) break;
                parts.Insert(0, (primary, primaryFile));
                primary = baseDat;
                primaryFile = baseFile;
            }
            return (primary, primaryFile, parts);
        }

        /// <summary>How many base models a part model may chain through (<see cref="FindBaseModel"/>).</summary>
        private const int MaxBaseModelDepth = 3;

        /// <summary>
        /// The model a part DAT is built on, or null for a complete model. A part DAT carries no skeleton; its
        /// <c>init</c> routine names the base with routine op 0x98 (u32 model id at +0x08). The Mamool Ja, Lamia, Troll and
        /// automaton NPCs that S2C 0x00E sends as SubKind 6 (#608) use such DATs: Molaal Ja's 1626 (<c>ROM4/8/22</c>: only
        /// the texture <c>tue</c> and the weapon mesh <c>wep3</c>) names 1625 (<c>ROM4/8/21</c>, the Mamool Ja mage pack:
        /// skeleton <c>rizm</c>, body <c>hh_b</c>, motions), Golaal Ja's 1603 names the sword pack 1600, and the automaton
        /// 1977 (Harlequin frame and head, LandSandBoat <c>calculateAutomatonModel</c>) names the automaton base 1976
        /// (skeleton <c>auto</c> and motions, no meshes).
        /// <para>
        /// **Beyond XiPackets / LandSandBoat / xi-tools:** none of them documents routine op 0x98 (xi-tools'
        /// <c>0x98</c> is the event opcode). Its meaning here is an *inference* from the retail DATs (2026-11-20).
        /// </para>
        /// </summary>
        public static uint? FindBaseModel(ReadOnlySpan<byte> datBytes)
        {
            var headers = DatSectionWalker.ReadHeaders(datBytes);
            uint? baseId = null;
            foreach (var h in headers)
            {
                if (h.DataOffset + h.DataSizeBytes > datBytes.Length) continue;
                if (h.TypeCode == DatSectionType.Skeleton) return null;
                if (baseId == null && h.TypeCode == DatSectionType.EffectRoutine && h.DatId.Trim() == "init")
                {
                    baseId = MotionRoutineDecoder.FindBaseModel(datBytes.Slice(h.DataOffset, h.DataSizeBytes));
                }
            }
            return baseId;
        }
    }
}

// src/Gordian.Core/Resources/Graphics/ActorEffectSet.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// The particle effects a model DAT carries for its actor: every Section 0x05 generator that draws a particle mesh or
    /// sprite sheet (as an emitter layer), the textures they sample, and the Section 0x07 routines the client plays on the
    /// actor. Effect-only models such as the Home Point crystal (model 51, <c>ROM/3/25.DAT</c>) are drawn entirely by
    /// their auto-running generators; their skeleton mesh is a placeholder.
    /// Effect-only entities referenced from xi-tools (docs/dats/ROM_3_25.md, docs/entity/npc-look.md).
    /// </summary>
    public sealed class ActorEffectSet
    {
        public ActorEffectSet(
            IReadOnlyList<WeatherSkyLayer> layers,
            IReadOnlyList<WeatherRoutineVariant> routines,
            IReadOnlyDictionary<string, DecodedTexture> textures)
        {
            Layers = layers ?? throw new ArgumentNullException(nameof(layers));
            Textures = textures ?? throw new ArgumentNullException(nameof(textures));
            var byName = new Dictionary<string, WeatherRoutineVariant>(StringComparer.OrdinalIgnoreCase);
            foreach (var routine in routines ?? throw new ArgumentNullException(nameof(routines))) byName.TryAdd(routine.DatId, routine);
            Routines = byName;
        }

        /// <summary>
        /// Emitter layers (child-only layers included), each with its <see cref="WeatherSkyLayer.Emitter"/> template and
        /// display-space mesh groups.
        /// </summary>
        public IReadOnlyList<WeatherSkyLayer> Layers { get; }

        /// <summary>
        /// The model's routines by FourCC (e.g. the Home Point's <c>aper</c>, its idle layers, and <c>bind</c>, played
        /// toward the player who sets it as their home point, #750).
        /// </summary>
        public IReadOnlyDictionary<string, WeatherRoutineVariant> Routines { get; }

        public IReadOnlyDictionary<string, DecodedTexture> Textures { get; }

        /// <summary>The routine a state-driven model plays for its idle state (<see cref="StateTriggered"/>).</summary>
        public const string IdleStateRoutine = "ids0";

        /// <summary>
        /// Auto-running generators that wait for a routine to start them instead of emitting from spawn (#257): in a model
        /// whose effects follow its state, those its routines start. Empty for other models.
        /// <para>
        /// A model is state-driven when it has the state routines <c>ids0</c>, <c>ids1</c>...: its <c>init</c> links a
        /// state routine (<c>mse0</c>-<c>mse3</c>) that picks one of them by the actor's state (ops 0x69 / 0x6B / 0x64 /
        /// 0x67 / 0x6A, not read yet). Their auto-run flag does not mean idle there: Synthesis Focuser II (model 2335,
        /// <c>ROM/.../52630</c>) flags all fifteen of its blue, yellow and red generators <c>md_s/?gp0</c>-<c>?fl0</c>
        /// auto-running, and <c>ids1</c> / <c>ids2</c> / <c>ids3</c> start one colour each (<c>bslp</c>, <c>yslp</c>,
        /// <c>rslp</c>) while <c>ids0</c> kills them all (<c>alkl</c>); the Synergy Furnace (model 2348, file 52643) flags
        /// 52 of its 163 synthesis effects <c>ren_/8???</c> auto-running, and its <c>ids0</c> stops <c>s112</c> /
        /// <c>s013</c> and kills the rest (<c>0kil</c>). Drawn from spawn, all three colours of orbs showed at once on an
        /// idle focuser, where the maintainer's retail capture of an idle furnace (Aht Urhgan Whitegate, 2026-10-17) shows
        /// no effect at all. A scan of models 1-3499 (2026-10-18) finds 437 models with auto-running drawn generators, 412
        /// of them started by a routine as well, 153 of those with <c>ids0</c>; the others (the Home Point's eight idle
        /// layers, which its <c>aper</c> also starts; the elementals' <c>aper</c>) keep emitting from spawn. The Home
        /// Point's <c>bind</c> starts none of them: its <c>pou1</c>, <c>tub0</c>, <c>pou0</c> and <c>sil2</c> are not
        /// auto-running (read 2026-12-02, #750).
        /// *Inference* from the data; which state values select which routine is not known.
        /// </para>
        /// </summary>
        public IReadOnlySet<ZoneEmitterTemplate> StateTriggered { get; init; } = new HashSet<ZoneEmitterTemplate>();

        /// <summary>
        /// The routines a state-driven model's idle state routine <c>ids0</c> links (op 0x03, in its order), which the actor
        /// plays on appearing (#425); empty for other models. <c>ids0</c> is what the state routine <c>mse0</c> picks when the
        /// state it tests is not 1 (<c>mse1</c> is its mirror), and <c>init</c> / <c>pop0</c> link <c>mse0</c>.
        /// <para>
        /// The Yahse Hunting Grounds campfire (model 2411, file 52706, directory <c>taki</c>) is drawn by nothing else: its skin
        /// mesh is a 3-vertex placeholder, and its <c>ids0</c> links <c>s000</c> (the ground shadow <c>kag0</c>) and <c>s001</c>
        /// (the flames <c>hon0</c>, embers <c>kk00</c>-<c>kk02</c>, lights <c>lt00</c>-<c>lt02</c>, <c>caf0</c> and the crackle
        /// sound <c>2056</c>), while <c>ids1</c> links <c>st01</c>, which stops them. For the crafting furnaces and focusers
        /// <c>ids0</c> links only their kill routines (<c>0kil</c>, <c>alkl</c>), so they stay dark at rest, as retail shows.
        /// </para>
        /// </summary>
        public IReadOnlyList<string> IdleStateLinks { get; init; } = Array.Empty<string>();

        /// <summary>Prefix of the routine a weapon's model DAT plays while the weapon is equipped (<see cref="EquippedRoutines"/>).</summary>
        public const string EquipRoutinePrefix = "!in";

        /// <summary>
        /// The routines that run while the weapon this DAT models is equipped (#8), reached from its <c>!in?</c> routine
        /// through the routines it starts: <see cref="EffectRoutineStart.Repeats"/> for one that op 0x73 repeats at its own
        /// length until the weapon comes off, once otherwise. Empty for every DAT without an <c>!in?</c> routine.
        /// <para>
        /// The Afterglow of the REMA and Prime weapons. Every such weapon DAT (read 2026-10-29, all three weapon slots of
        /// the Hume male's model ids 0-1499) carries one directory with two generators, <c>gp00</c> (particle mesh
        /// <c>pi1</c>) and <c>fr00</c> (mesh <c>flm</c>), both SourceActor at skeleton reference 43, and the routines
        /// <c>!in1</c> (op 0x03 <c>auon</c>, which repeats <c>lop0</c> with op 0x73), <c>!kl1</c> (op 0x03 <c>aukl</c>,
        /// which stops both generators with op 0x2D, and op 0x5F on <c>!in1</c>) and <c>lop0</c> (spawns <c>gp00</c> for
        /// 50 frames and <c>fr00</c> for 56, 56 frames long). Sub-slot DATs name them <c>!in3</c> / <c>!kl3</c> /
        /// <c>auo1</c> / <c>auk1</c> / <c>lop1</c> (<c>gp01</c>, <c>fr01</c>), ranged ones <c>!in2</c> / <c>!kl2</c> /
        /// <c>auo2</c> / <c>auk2</c> / <c>lop2</c>. Only the generators' base colours differ, one per family: Relic
        /// (0x80, 0x80, 0x76) white, Mythic (0x62, 0x76, 0x80) blue, Empyrean (0x80, 0x4E, 0x4E) red, Ergon
        /// (0x4E, 0x80, 0x4E) green, Prime (0x80, 0x12, 0x80) purple. *Inference*: that the client plays <c>!in?</c> when
        /// the weapon is equipped and <c>!kl?</c> when it comes off (no reference names these routines; the maintainer's
        /// account of retail is that the glow comes from having the weapon equipped). Other effect weapons use
        /// <c>!w00</c>-<c>!w02</c> (kill, repeat, stop their loop), which are not read.
        /// </para>
        /// </summary>
        public IReadOnlyList<EffectRoutineStart> EquippedRoutines { get; init; } = Array.Empty<EffectRoutineStart>();

        /// <summary>The model's routines with the routines each starts (ops 0x03 / 0x73), by FourCC; read by <see cref="RoutineChain"/>.</summary>
        internal IReadOnlyDictionary<string, EffectRoutine> RoutineTimelines { get; init; } =
            new Dictionary<string, EffectRoutine>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The routines <paramref name="root"/> leads to (#813): itself and each routine it starts once, followed in turn, with
        /// the frame each starts at; a repeating start (op 0x73) is listed with <see cref="EffectRoutineStart.Repeats"/> and
        /// not followed. Only routines that spawn generators (or repeat) are listed. A geomancy model's <c>star</c> starts
        /// <c>kill</c> at 0 (nothing to spawn) and <c>eff0</c>, the bubble, at 70 (<see cref="Gordian.Core.World.GeomancyModels"/>).
        /// Empty when the model has no such routine.
        /// </summary>
        public IReadOnlyList<EffectRoutineStart> RoutineChain(string root) => ActorEffectLoader.RoutineChain(root, RoutineTimelines);

        /// <summary>
        /// The DAT's own skeleton (its first Section 0x29), or null without one. Effects drawn away from their model resolve
        /// their joint references on it (<see cref="OwnJointReference"/>): a geomancer's Indi- aura is a luopan model's bubble
        /// drawn on the player (#813), authored on the luopan's two-joint skeleton, whose reference 0 is its origin on the
        /// ground and 1, 6, 21 and 43 sit 1.8 up (model 1922, file 52217, read 2026-12-04).
        /// </summary>
        public Skeleton? Skeleton { get; init; }

        private Vector3[]? _ownReferences;

        /// <summary>
        /// The DAT's render scale per size class (<c>info</c> bytes 10-13, <see cref="EntityModel.SizeScales"/>), or null
        /// without an <c>info</c> section. Effects drawn away from their model take their size from it as the model would
        /// (<see cref="SizeScaleFor"/>): the geomancy models carry 37 / 75 / 112 / 151 (#813).
        /// </summary>
        public float[]? SizeScales { get; init; }

        /// <summary>The render scale for size class <paramref name="sizeClass"/> (<see cref="EntityModel.SizeScaleFor(byte)"/>); 1 without one.</summary>
        public float SizeScaleFor(byte sizeClass) => EntityModel.SizeScaleFor(SizeScales, sizeClass);

        /// <summary>
        /// Where joint reference <paramref name="reference"/> lies in model space on the DAT's own skeleton in its bind pose
        /// (<see cref="Skeleton"/>); the origin without one or for a reference it lacks.
        /// </summary>
        public Vector3 OwnJointReference(int reference)
        {
            if (Skeleton == null || reference < 0 || reference >= Skeleton.References.Count) return Vector3.Zero;
            if (_ownReferences == null)
            {
                var pose = SkeletonPoseEvaluator.ComputeBindPose(Skeleton);
                var points = new Vector3[Skeleton.References.Count];
                for (int i = 0; i < points.Length; i++) points[i] = Skeleton.ResolveJointReference(Skeleton, pose.Translations, pose.Rotations, pose.Scales, i);
                _ownReferences = points;
            }
            return _ownReferences[reference];
        }
    }

    /// <summary>
    /// Builds an <see cref="ActorEffectSet"/> from a model DAT with the zone effect parser in actor mode.
    /// </summary>
    public static class ActorEffectLoader
    {
        /// <summary>
        /// Returns the model's effects, or null when it has no generator that draws anything. With
        /// <paramref name="cameraEffects"/> (a cutscene scene DAT or an action presentation, played by <c>SceneEffectPlayer</c>)
        /// the camera-following generators are kept as well: the scene draws them in front of the camera; and its Distortion
        /// generators load as shifted copies (#882, see <c>ZoneDataLoader.ParseZoneContainer</c>). <paramref name="table1"/>
        /// and <paramref name="table2"/> are the zone mesh key tables: a scene DAT's generators may draw Section 0x2E meshes,
        /// stored encrypted like a zone's (#459: Lower Delkfutt's Tower event 37's sea, coral and Bahamut, file 51252
        /// <c>1sea</c> / <c>3sea</c> / <c>4sea</c> / <c>1cor</c>), which without them do not decode and their generators drop.
        /// </summary>
        public static ActorEffectSet? Load(ReadOnlySpan<byte> datBytes, SharedEffectResources? sharedEffects = null, string? datSource = null, bool cameraEffects = false,
            ReadOnlySpan<byte> table1 = default, ReadOnlySpan<byte> table2 = default)
        {
            if (datBytes.IsEmpty) return null;
            // Most models carry no generators: skip the full parse (and a second decode of their body textures).
            bool hasGenerator = false, stateDriven = false;
            var idleLinks = new List<string>();
            string? equipRoutine = null;
            foreach (var header in DatSectionWalker.ReadHeaders(datBytes))
            {
                if (equipRoutine == null && header.TypeCode == DatSectionType.EffectRoutine &&
                    header.DatId.StartsWith(ActorEffectSet.EquipRoutinePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    equipRoutine = header.DatId;
                }
                if (header.TypeCode == DatSectionType.ParticleGenerator) hasGenerator = true;
                // ids0 starts nothing itself, so the parse below (routines with spawns) does not list it.
                else if (header.TypeCode == DatSectionType.EffectRoutine && string.Equals(header.DatId, ActorEffectSet.IdleStateRoutine, StringComparison.OrdinalIgnoreCase))
                {
                    stateDriven = true;
                    ReadRoutineLinks(datBytes.Slice(header.DataOffset, header.DataSizeBytes), idleLinks);
                }
            }
            if (!hasGenerator) return null;

            // The routine timelines with their links: a weapon's equip routine (#8) and a geomancy bubble (#813) lead through them.
            var routinesByName = new Dictionary<string, EffectRoutine>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in DatSectionWalker.ReadHeaders(datBytes))
            {
                if (header.TypeCode == DatSectionType.EffectRoutine &&
                    EffectRoutineDecoder.Decode(datBytes.Slice(header.DataOffset, header.DataSizeBytes), header.DatId) is { } routine)
                {
                    routinesByName.TryAdd(header.DatId, routine);
                }
            }

            var decoded = new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase);
            var parsed = ZoneDataLoader.ParseZoneContainer(datBytes, zoneId: -1, table1, table2, outTextures: decoded, sharedEffects: sharedEffects, actorEffects: true, datSource: datSource, cameraEffects: cameraEffects);

            var layers = new List<WeatherSkyLayer>();
            var textures = new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase);
            foreach (var layer in parsed.EffectLayers)
            {
                if (layer.Emitter == null || layer.MeshGroups.Count == 0) continue;
                layers.Add(layer);
                // Keep only the textures the effect meshes sample, under the trimmed name the texture cache looks up.
                foreach (var group in layer.MeshGroups)
                {
                    string name = group.TextureName.Trim();
                    if (name.Length > 0 && !textures.ContainsKey(name) && FindTexture(decoded, name) is { } texture) textures[name] = texture;
                }
            }
            if (layers.Count == 0) return null;
            var stateTriggered = new HashSet<ZoneEmitterTemplate>(ReferenceEqualityComparer.Instance);
            if (stateDriven)
            {
                foreach (var routine in parsed.ActorRoutines)
                {
                    foreach (var spawn in routine.Spawns)
                    {
                        if (spawn.Template.Definition.AutoRun) stateTriggered.Add(spawn.Template);
                    }
                }
            }
            return new ActorEffectSet(layers, parsed.ActorRoutines, textures)
            {
                Skeleton = EntityModelLoader.ReadSkeleton(datBytes, $"{datSource ?? "effect DAT"} effects"),
                SizeScales = EntityModelLoader.ReadSizeScales(datBytes),
                StateTriggered = stateTriggered,
                IdleStateLinks = stateDriven ? idleLinks : Array.Empty<string>(),
                EquippedRoutines = equipRoutine != null ? RoutineChain(equipRoutine, routinesByName) : Array.Empty<EffectRoutineStart>(),
                RoutineTimelines = routinesByName,
            };
        }

        /// <summary>
        /// The routines <paramref name="root"/> leads to (an equip routine, <see cref="ActorEffectSet.EquippedRoutines"/>, or
        /// <see cref="ActorEffectSet.RoutineChain"/>'s): each routine it starts once is followed in turn (to a few levels),
        /// and each it repeats is listed with <c>Repeats</c>, as is any routine on the way that spawns generators itself.
        /// </summary>
        internal static IReadOnlyList<EffectRoutineStart> RoutineChain(string root, IReadOnlyDictionary<string, EffectRoutine> routines)
        {
            var chain = new List<EffectRoutineStart>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Walk(string id, int startFrame, bool repeats, int depth)
            {
                if (depth > 4 || !seen.Add(id) || !routines.TryGetValue(id, out var routine)) return;
                if (repeats || routine.Spawns.Count > 0) chain.Add(new EffectRoutineStart(id, startFrame, repeats));
                if (repeats) return;
                foreach (var start in routine.Starts) Walk(start.RoutineId, startFrame + start.StartFrame, start.Repeats, depth + 1);
            }
            Walk(root, 0, false, 0);
            return chain;
        }

        /// <summary>
        /// Appends the routines a Section 0x07 routine links in its own DAT (op 0x03, the 4-char reference at +8), in command
        /// order. Command layout as <see cref="MotionRoutineDecoder"/> (xi-tools docs/fx/effect_system.md).
        /// </summary>
        private static readonly char[] Pad = { '\0', ' ' };

        internal static void ReadRoutineLinks(ReadOnlySpan<byte> payload, List<string> links)
        {
            if (payload.Length < 0x20) return;
            int p = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0x14)) - DatSectionHeader.HeaderSize;
            if (p < 0) return;
            while (p + 8 <= payload.Length)
            {
                byte op = payload[p];
                if (op == 0x00) break;
                int size = Math.Max(1, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(p + 1)) & 0x1F) * 4;
                if (op == 0x03 && p + 12 <= payload.Length)
                {
                    string reference = System.Text.Encoding.ASCII.GetString(payload.Slice(p + 8, 4)).TrimEnd(Pad);
                    if (reference.Length > 0) links.Add(reference);
                }
                p += size;
            }
        }

        /// <summary>A decoded texture by its trimmed name, or one whose name ends with it (or it with theirs).</summary>
        internal static DecodedTexture? FindTexture(Dictionary<string, DecodedTexture> decoded, string name)
        {
            if (decoded.TryGetValue(name, out var exact)) return exact;
            foreach (var (key, texture) in decoded)
            {
                if (key.EndsWith(name, StringComparison.OrdinalIgnoreCase) || name.EndsWith(key, StringComparison.OrdinalIgnoreCase)) return texture;
            }
            return null;
        }
    }
}

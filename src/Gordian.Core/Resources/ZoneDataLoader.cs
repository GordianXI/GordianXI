// src/Gordian.Core/Resources/ZoneDataLoader.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World.Collision;

namespace Gordian.Core.Resources
{
    /// <summary>
    /// Clean-room loader and section parser for FFXI Zone DAT files.
    /// Extracts 3D zone terrain geometry (Section 0x2E) and texture palettes (Section 0x20).
    /// Derived from community specifications in xi-model-viewer (https://github.com/vekien/xi-model-viewer)
    /// and LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    public static class ZoneDataLoader
    {
        private const int ModelBaseHi = 0x147B3;

        /// <summary>
        /// The cutscene stage zones (event zones) whose model DAT is 100 + the zone, as below 256 (#233): the retail scripts
        /// open 516-594 with 0x34 / 0x35, and files 604-694 hold their ZoneDefs. The 700-745 they also open are elsewhere.
        /// </summary>
        public const int EventStageZoneFirst = 500, EventStageZoneLast = 699;

        private static readonly HashSet<string> WeatherDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "fine", "suny", "clod", "mist", "dryw", "heat", "rain", "squl",
            "dust", "sand", "wind", "stom", "snow", "bliz", "thdr", "bolt",
            "aura", "ligt", "fogd", "dark", "even"
        };


        /// <summary>Whether the zone authors any outdoor (not indoor) weather keyframe.</summary>
        private static bool HasOutdoorKeyframe(ZoneEnvironmentData envData)
        {
            foreach (var frames in envData.WeatherKeyframes.Values)
            {
                foreach (var keyframe in frames)
                {
                    if (!keyframe.Indoors) return true;
                }
            }
            return false;
        }

        private static string? ResolveCurrentWeather(Stack<string> stack)
        {
            if (stack.Count == 0) return null;
            foreach (var dir in stack)
            {
                if (WeatherDirectoryNames.Contains(dir))
                {
                    return dir.ToLowerInvariant();
                }
            }
            return null;
        }

        /// <summary>
        /// Finds the Section 0x05 generator whose linked geometry is the given Section 0x2E mesh,
        /// preferring generators declared in the same weather directory.
        /// Generator linkage referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/js/particle/system.js linked-data resolution).
        /// </summary>
        private static (ParticleGeneratorDefinition? Generator, string? Weather) FindDrawingGenerator(
            List<(string DatId, string? Weather, string? ParentDir, ParticleGeneratorDefinition Generator)> generators,
            string meshDatId,
            string meshName,
            string? weather)
        {
            (ParticleGeneratorDefinition? Generator, string? Weather) best = (null, null);
            foreach (var (_, genWeather, _, gen) in generators)
            {
                var setup = gen.Setup;
                if (setup == null) continue;
                if (setup.LinkedDataType is ParticleLinkedDataType.SpriteSheet or ParticleLinkedDataType.LensFlare) continue;
                if (!string.Equals(setup.LinkedDataId, meshDatId, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(setup.LinkedDataId, meshName, StringComparison.OrdinalIgnoreCase)) continue;

                if (string.Equals(genWeather, weather, StringComparison.OrdinalIgnoreCase)) return (gen, genWeather);
                best.Generator ??= gen;
                best.Weather ??= genWeather;
            }
            return best;
        }

        /// <summary>
        /// Copies a generator's render state (rotation, color, blend, clock alpha curve and celestial tints) onto a sky layer.
        /// </summary>
        private static void ApplyGeneratorRenderState(
            WeatherSkyLayer layer,
            ParticleGeneratorDefinition? gen,
            string? genWeather,
            ZoneEnvironmentData envData,
            IReadOnlyDictionary<ParticleGeneratorDefinition, int> authoredOrder)
        {
            if (gen == null) return;

            layer.GeneratorId = gen.DatId;
            layer.Rotation = gen.Rotation;
            layer.RotationVelocity = gen.RotationVelocity;
            layer.BaseColor = gen.BaseColor;
            layer.BlendFunc = gen.BlendFunc;
            // Render-state bit 0x1000, or a zone generator's alpha override, makes the texture alpha opaque
            // (xi-model-viewer initializers.js: StandardSetup flag and BlendFuncInitializer.apply).
            layer.IgnoreTextureAlpha = (gen.Setup?.IgnoreTextureAlpha ?? false) || gen.IgnoreTextureAlpha;
            layer.AlphaOverride = gen.AlphaOverride;
            layer.GroundColored = gen.GroundColored;
            layer.AuthoredOrder = authoredOrder.TryGetValue(gen, out int order) ? order : int.MaxValue;
            layer.DepthOffset = gen.ProjectionBias;
            layer.DayOfWeekColors = gen.DayOfWeekColors;
            layer.MoonPhaseColors = gen.MoonPhaseColors;
            layer.ClockAlphaCurve = ResolveCurve(gen.ClockAlphaKeyFrameId);
            layer.ClockColorCurves = ResolveCurves(gen.ClockColorKeyFrameIds);
            layer.ClockPositionCurves = ResolveCurves(gen.ClockPositionKeyFrameIds);
            layer.ClockScaleCurves = ResolveCurves(gen.ClockScaleKeyFrameIds);

            KeyFrameCurve?[]? ResolveCurves(string?[] ids)
            {
                if (Array.TrueForAll(ids, string.IsNullOrEmpty)) return null;
                return Array.ConvertAll(ids, ResolveCurve);
            }

            KeyFrameCurve? ResolveCurve(string? id)
            {
                if (string.IsNullOrEmpty(id)) return null;
                KeyFrameCurve? curve = null;
                if (!string.IsNullOrEmpty(genWeather)) envData.KeyFrameCurves.TryGetValue($"{genWeather}/{id}", out curve);
                if (curve == null) envData.KeyFrameCurves.TryGetValue(id, out curve);
                return curve;
            }
        }

        private static bool IsSunMesh(string meshName, string datId) =>
            (ZoneDefDecoder.IsCelestialMesh(meshName) && meshName.StartsWith("sun", StringComparison.OrdinalIgnoreCase)) ||
            (ZoneDefDecoder.IsCelestialMesh(datId) && datId.StartsWith("sun", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Adds a sky layer's geometry converted to display coordinates (-x, -y, z), matching world placements. Each mesh
        /// keeps its double-sided flag (Section 0x2E flag 0x2000; Section 0x1F particle meshes are always double-sided):
        /// an entrance overlay drawn from a single-sided zone mesh is culled like the placement it copies (#414 round 6).
        /// </summary>
        /// <summary>
        /// The geometry of a Distortion generator (linked data type 0x22, #603): a unit quad (raw DAT space, +-1 in X and Y)
        /// that the generator's billboard turns to the camera and the renderer draws as a refraction of the scene behind it,
        /// with the neutral 0x80 colour (geometry as xi-model-viewer ui/js/particle/system.js DistortionMeshProvider).
        /// </summary>
        internal static MeshGroup DistortionQuad(string name)
        {
            const uint neutral = 0x80808080;
            var n = new Vector3(0f, 0f, 1f);
            return new MeshGroup
            {
                Name = name,
                Vertices =
                [
                    new MeshVertex(new Vector3(-1f, -1f, 0f), n, new Vector2(0f, 0f), neutral),
                    new MeshVertex(new Vector3(1f, -1f, 0f), n, new Vector2(1f, 0f), neutral),
                    new MeshVertex(new Vector3(1f, 1f, 0f), n, new Vector2(1f, 1f), neutral),
                    new MeshVertex(new Vector3(-1f, 1f, 0f), n, new Vector2(0f, 1f), neutral),
                ],
                Indices = [0, 1, 2, 0, 2, 3],
                MinBounds = new Vector3(-1f, -1f, 0f),
                MaxBounds = new Vector3(1f, 1f, 0f),
                IsBlend = true,
                NoCull = true
            };
        }

        /// <summary>
        /// A Distortion generator's haze offset: the second float of init op 0x32 (HazeOffset; xi-model-viewer
        /// ui/js/particle/ops/initializers.js HazeOffsetInitializer names it the horizontal offset; the first float is
        /// unread there). West Ronfaure's brazier hazes carry 0.02, Lower Delkfutt's stage zone 540's <c>dist</c> 0.018.
        /// </summary>
        internal static float HazeOffsetOf(ParticleGeneratorDefinition gen)
        {
            foreach (var op in gen.Initializers)
            {
                if (op.OpCode == 0x32 && op.Args.Length >= 2) return op.Float(1);
            }
            return 0f;
        }

        private static void AddDisplayMeshGroups(WeatherSkyLayer layer, List<MeshGroup> submeshes, string fallbackTexture)
        {
            foreach (var submesh in submeshes)
            {
                var srcVerts = submesh.Vertices;
                var dstVerts = new MeshVertex[srcVerts.Length];
                Vector3 minBounds = new(float.MaxValue);
                Vector3 maxBounds = new(float.MinValue);

                for (int v = 0; v < srcVerts.Length; v++)
                {
                    var sv = srcVerts[v];
                    var displayPos = new Vector3(-sv.Position.X, -sv.Position.Y, sv.Position.Z);
                    minBounds = Vector3.Min(minBounds, displayPos);
                    maxBounds = Vector3.Max(maxBounds, displayPos);
                    dstVerts[v] = new MeshVertex(displayPos, new Vector3(-sv.Normal.X, -sv.Normal.Y, sv.Normal.Z), sv.TexCoord, sv.ColorRgba);
                }

                layer.MeshGroups.Add(new MeshGroup
                {
                    Name = submesh.Name,
                    TextureName = !string.IsNullOrWhiteSpace(submesh.TextureName) ? submesh.TextureName : fallbackTexture,
                    Vertices = dstVerts,
                    Indices = (int[])submesh.Indices.Clone(),
                    MinBounds = minBounds,
                    MaxBounds = maxBounds,
                    IsBlend = true,
                    NoCull = submesh.NoCull
                });
            }
        }

        /// <summary>
        /// Puts a door's leaves in their routine part order: ZoneDef order, except that a pair named as left and right
        /// leaves of one mesh (<c>plgdoor2l</c> / <c>plgdoor2r</c>) puts the left leaf first. Checked on the retail zones
        /// (2026-10-03) by grouping identical doors (same meshes, leaf rotations and routines, whose leaves must swing
        /// alike): ZoneDef order keeps 53 of 55 groups consistent, and the left-first exception fixes Metalworks'
        /// side-by-side doors _6le / _6lf, whose ZoneDef order lists the right leaf first in one of them (*inference*).
        /// </summary>
        internal static void OrderDoorParts(List<DoorLeaf> leaves)
        {
            if (leaves.Count != 2) return;
            string first = leaves[0].Placement.MeshId, second = leaves[1].Placement.MeshId;
            if (first.Length < 2 || first.Length != second.Length || !first.AsSpan(0, first.Length - 1).SequenceEqual(second.AsSpan(0, second.Length - 1))) return;
            if (char.ToLowerInvariant(first[^1]) != 'r' || char.ToLowerInvariant(second[^1]) != 'l') return;
            var (right, left) = (leaves[0], leaves[1]);
            leaves[0] = left with { Part = right.Part };
            leaves[1] = right with { Part = left.Part };
        }

        /// <summary>
        /// Whether a ship zone's vessel directory (<c>&lt;zone code&gt;/mode/ship</c>) is open: its ZoneDef and meshes are the
        /// vessel's (#403). Dock zones carry only an empty 0x2E mesh section named <c>ship</c>, not a directory.
        /// </summary>
        private static bool IsInVesselDirectory(Stack<string> dirStack)
        {
            foreach (string dir in dirStack)
            {
                if (string.Equals(dir, "ship", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// The ZoneDef whose collision the player walks (#403): the zone's first ZoneDef outside a vessel directory, except in
        /// a voyage zone (a vessel ZoneDef and scenery Routes under <c>mode</c>), where it is the vessel's. Null when none.
        /// </summary>
        public static DatSectionHeader? FindCollisionZoneDef(ReadOnlySpan<byte> datBytes)
        {
            DatSectionHeader? zoneDef = null, vesselDef = null;
            bool routes = false;
            var dirStack = new Stack<string>();
            foreach (var header in DatSectionWalker.ReadHeaders(datBytes))
            {
                switch (header.TypeCode)
                {
                    case DatSectionType.Directory: dirStack.Push(header.DatId); break;
                    case DatSectionType.End: if (dirStack.Count > 0) dirStack.Pop(); break;
                    case DatSectionType.Route:
                        if (dirStack.Count > 0 && string.Equals(dirStack.Peek(), "mode", StringComparison.OrdinalIgnoreCase)) routes = true;
                        break;
                    case DatSectionType.ZoneDef:
                        if (header.DataOffset + header.DataSizeBytes > datBytes.Length) break;
                        if (IsInVesselDirectory(dirStack)) vesselDef ??= header;
                        else zoneDef ??= header;
                        break;
                }
            }
            return routes && vesselDef.HasValue ? vesselDef : zoneDef;
        }

        /// <summary>
        /// Whether a voyage zone's generator sits on its vessel though it is declared with the scenery's effects: the
        /// Manaclipper's wake and bow waves (<c>s_pa/effe/nami/yk*</c>, 0.8-26 yalms from the origin) and its manta
        /// (<c>mant</c>) are authored in the vessel's frame, where every scenery effect is hundreds of yalms out (round 2:
        /// the water around the boat was missing). Within the vessel's footprint plus 10 yalms counts.
        /// </summary>
        /// <remarks>
        /// A generator that spans the scenery is not, though it is centred on the origin too: the Manaclipper's base seas
        /// (<c>s_pa/effe/umi1</c> <c>g000</c> and <c>g001</c>, 4,260 and 2,469 yalms out) have a dark open sea and teal shallows
        /// around Purgonorgo that the vessel sails through (#430, retail rides of 2026-11-05). Its sparkle overlays (<c>umik</c>,
        /// <c>umis</c>, <c>umss</c>, <c>kuro</c>, up to 2,285 yalms out) stay with the vessel: in the scenery they fleck the dark sea
        /// white, which retail does not. Measured, so <see cref="SceneryScaleExtent"/> sits between the two.
        /// </remarks>
        private static bool IsOnVessel(ZoneVessel? vessel, WeatherSkyLayer effect) =>
            IsOnVessel(vessel, effect.Position) && !SpansScenery(effect);

        /// <summary>How far out, in yalms, a generator's mesh must reach to belong to the scenery.</summary>
        private const float SceneryScaleExtent = 2400f;

        private static bool SpansScenery(WeatherSkyLayer effect)
        {
            foreach (var group in effect.MeshGroups)
            {
                foreach (var vertex in group.Vertices)
                {
                    if (MathF.Abs(vertex.Position.X * effect.Scale.X) >= SceneryScaleExtent ||
                        MathF.Abs(vertex.Position.Z * effect.Scale.Z) >= SceneryScaleExtent)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsOnVessel(ZoneVessel? vessel, Vector3 position)
        {
            if (vessel is not { IsVoyage: true } || vessel.MeshGroups.Count == 0) return false;
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var group in vessel.MeshGroups)
            {
                min = Vector3.Min(min, group.MinBounds);
                max = Vector3.Max(max, group.MaxBounds);
            }
            const float margin = 10f;
            return position.X >= min.X - margin && position.X <= max.X + margin && position.Z >= min.Z - margin && position.Z <= max.Z + margin;
        }

        /// <summary>Whether a directory path (<c>s_ju/mode/ship</c>) is in a ship zone's vessel directory (#403).</summary>
        private static bool IsVesselPath(string path)
        {
            foreach (var part in path.Split('/'))
            {
                if (string.Equals(part, "ship", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Whether a directory path (<c>f_ro/mode/ligh/g_li</c>, <c>t_ba/effe/ligh</c>) is in a zone's light directory (#636).</summary>
        private static bool IsLightPath(string path)
        {
            foreach (var part in path.Split('/'))
            {
                if (string.Equals(part, "ligh", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Whether a directory path (<c>t_ju/mode/entr</c>) is a zone's entrance-overlay directory (#414).</summary>
        private static bool IsEntrancePath(string path)
        {
            var parts = path.Split('/');
            return parts.Length >= 2 &&
                   string.Equals(parts[^1], "entr", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(parts[^2], "mode", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Places a ship zone's vessel ZoneDef (#403): its meshes resolve the vessel directory's own meshes first, then the
        /// zone's. Every part is drawn static with the vessel (its doors and lifts are not animated yet).
        /// </summary>
        private static ZoneVessel ParseVessel(ReadOnlySpan<byte> datBytes, DatSectionHeader header, ReadOnlySpan<byte> table1,
            ZoneMeshTemplates vesselTemplates, ZoneMeshTemplates zoneTemplates, bool voyage)
        {
            var vessel = new ZoneVessel();
            var doorLeafCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            byte[] payload = datBytes.Slice(header.DataOffset, header.DataSizeBytes).ToArray();
            int nodeCount = ZoneDefDecoder.DecryptZoneObjects(payload, table1);
            vessel.Collision = ZoneCollisionDecoder.Decode(payload);
            foreach (var placement in ZoneDefDecoder.ParseZonePlacements(payload, nodeCount))
            {
                if (ZoneDefDecoder.IsSkyMesh(placement.MeshId)) continue;
                var template = ZoneDefDecoder.ResolveTemplate(placement.MeshId, vesselTemplates.Templates, vesselTemplates.RealNames)
                               ?? ZoneDefDecoder.ResolveTemplate(placement.MeshId, zoneTemplates.Templates, zoneTemplates.RealNames);
                if (template == null) continue;
                var trs = ZoneDefDecoder.CreateTrsMatrix(placement.Position, placement.Rotation, placement.Scale);
                // A voyage zone's vessel doors swing with their door entities (the ships' cabin doors _640-_645, round 2 J9):
                // their leaves go to the door list, in the passengers' frame. A ship model drawn at a dock keeps them shut.
                List<MeshGroup>? doorLeaf = null;
                if (voyage && placement.IsDoorPart)
                {
                    doorLeafCounts.TryGetValue(placement.BlockId, out int part);
                    doorLeafCounts[placement.BlockId] = part + 1;
                    if (!vessel.DoorLeaves.TryGetValue(placement.BlockId, out var leaves)) vessel.DoorLeaves[placement.BlockId] = leaves = new List<DoorLeaf>();
                    doorLeaf = new List<MeshGroup>();
                    leaves.Add(new DoorLeaf(part, placement, doorLeaf));
                }
                foreach (var submesh in template)
                {
                    var instantiated = ZoneDefDecoder.InstantiateSubmesh(submesh, trs, placement.MeshId);
                    instantiated.EnvironmentId = placement.EnvironmentId;
                    (doorLeaf ?? vessel.MeshGroups).Add(instantiated);
                }
            }
            foreach (var leaves in vessel.DoorLeaves.Values) OrderDoorParts(leaves);
            return vessel;
        }

        /// <summary>
        /// Whether the open directories are <c>&lt;zone code&gt;/door/&lt;door id&gt;</c> (xi-tools docs/zone/doors.md),
        /// and the door id.
        /// </summary>
        private static bool IsDoorDirectory(Stack<string> dirStack, out string doorId)
        {
            doorId = string.Empty;
            if (dirStack.Count < 2) return false;
            using var top = dirStack.GetEnumerator();
            top.MoveNext();
            string id = top.Current;
            top.MoveNext();
            if (!string.Equals(top.Current, "door", StringComparison.OrdinalIgnoreCase) || id.Length == 0 || id[0] != '_') return false;
            doorId = id;
            return true;
        }

        /// <summary>
        /// Whether the open directory is one level below a door's (<c>&lt;zone code&gt;/door/&lt;door id&gt;/&lt;dir&gt;</c>)
        /// and the door id. Lower Jeuno's street lamps keep their state routines there: <c>t_ju/door/_l00/ligh/</c> holds
        /// <c>ints</c> / <c>evst</c> (loop <c>lton</c>) and <c>inte</c> / <c>eved</c> (stop it), and <c>lton</c> sits in a
        /// sibling, <c>t_ju/door/_l00/lt08/</c>, spawning the lamp's <c>RR09</c> / <c>sw09</c> (retail DAT, read 2026-10-28).
        /// </summary>
        private static bool IsDoorSubdirectory(Stack<string> dirStack, out string doorId)
        {
            doorId = string.Empty;
            if (dirStack.Count < 3) return false;
            using var top = dirStack.GetEnumerator();
            top.MoveNext();
            top.MoveNext();
            string id = top.Current;
            top.MoveNext();
            if (!string.Equals(top.Current, "door", StringComparison.OrdinalIgnoreCase) || id.Length == 0 || id[0] != '_') return false;
            doorId = id;
            return true;
        }

        /// <summary>A door's state routine: <c>open</c> / <c>clos</c> / <c>into</c> / <c>intc</c>, or <c>evst</c> / <c>eved</c> / <c>ints</c> / <c>inte</c>.</summary>
        private static bool IsDoorStateRoutine(string name) =>
            name is "open" or "clos" or "into" or "intc" or "evst" or "eved" or "ints" or "inte";

        /// <summary>
        /// Whether a door's directory <c>&lt;zone code&gt;/door/&lt;door id&gt;</c> is open at any depth: the door's own
        /// routines and the effects under it (Alzadaal's <c>door/_20t/door/stat</c>) belong to that door entity.
        /// </summary>
        private static bool IsInDoorDirectory(Stack<string> dirStack)
        {
            string? below = null;
            foreach (string dir in dirStack)
            {
                if (below != null && below.Length > 0 && below[0] == '_' && string.Equals(dir, "door", StringComparison.OrdinalIgnoreCase)) return true;
                below = dir;
            }
            return false;
        }

        /// <summary>
        /// Whether a zone DAT generator of this attach type is drawn where the zone places it: unattached ones, and
        /// TargetActorSourceFacing (#121). The base positions of the latter are zone positions: of the 669 in zones 0-299
        /// (survey 2026-10-18), 658 lie tens to thousands of yalms from the origin along their zone's features (Phanauet
        /// Channel's birds <c>weat/*/tobi/wbi0</c>-<c>wbi6</c> 45 yalms over the river, its fireflies
        /// <c>hota/htr1</c>-<c>ht10</c> just over the water, owls, waterfalls, Manaclipper's <c>shio</c> shore effects),
        /// where an offset from an actor would put them out of sight. The few near the origin (Manaclipper's
        /// <c>umi1/g000</c>, the manta <c>mant</c>) are read the same way. *Inference* from the data: which actor retail
        /// binds them to is not known; the zone origin is their frame.
        /// </summary>
        internal static bool IsZonePlaced(ParticleAttachType attachType) =>
            attachType is ParticleAttachType.None or ParticleAttachType.TargetActorSourceFacing;

        /// <summary>
        /// Whether a zone DAT generator of this attach type rides an actor (#232): the source and target types, their
        /// basis and facing variants, the weapon, and the zone actor types 0xA-0xC. Their base positions are offsets of a
        /// few yalms (Alzadaal's door <c>_20t</c>: <c>door/g000</c>-<c>g009</c> about 2 yalms up), so they are placed on
        /// the entity the routine names. Sun and moon belong to the sky; see <see cref="IsZonePlaced"/> for the rest.
        /// </summary>
        internal static bool IsActorAttached(ParticleAttachType attachType) =>
            attachType is not (ParticleAttachType.None or ParticleAttachType.TargetActorSourceFacing or ParticleAttachType.Sun or ParticleAttachType.Moon);

        /// <summary>A FourCC stored in an opcode argument (little-endian ASCII, NUL-padded); empty when it is not printable.</summary>
        private static string FourCcOf(uint value)
        {
            Span<char> chars = stackalloc char[4];
            int length = 0;
            for (int i = 0; i < 4; i++)
            {
                byte b = (byte)(value >> (8 * i));
                if (b == 0) break;
                if (b < 0x20 || b > 0x7E) return string.Empty;
                chars[length++] = (char)b;
            }
            return new string(chars.Slice(0, length));
        }

        /// <summary>The door id of a path under <c>&lt;zone code&gt;/door/&lt;door id&gt;</c> (<c>_20t</c>), else null.</summary>
        internal static string? DoorIdOfPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var parts = path.Split('/');
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                if (string.Equals(parts[i], "door", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Length > 0 && parts[i + 1][0] == '_') return parts[i + 1];
            }
            return null;
        }

        /// <summary>The open directories as a path from the outermost, e.g. <c>d_at/effe/pba1/1pba</c>.</summary>
        private static string DirectoryPath(Stack<string> dirStack)
        {
            if (dirStack.Count == 0) return string.Empty;
            var dirs = dirStack.ToArray();
            Array.Reverse(dirs);
            return string.Join("/", dirs);
        }

        /// <summary>
        /// Calculates the canonical FFXI ROM File ID for a zone's 3D model container DAT.
        /// </summary>
        public static int GetZoneModelFileId(int zoneId)
        {
            // A Mog House room's map zone key (#354, World.MogHouseRooms).
            if (World.MogHouseRooms.TryGetRoomOfKey(zoneId, out int room) && World.MogHouseRooms.TryGetRoomFileId(room, out int roomFile)) return roomFile;
            // Below 256, and the cutscene stage zones 500-699 that event opcodes 0x34 / 0x35 open (#233: zone 14 event 50
            // opens 541, file 641 `e_cr`; the scripts open 516-594, files 616-694), the file is 100 + the zone.
            if (zoneId < 256 || (zoneId >= EventStageZoneFirst && zoneId <= EventStageZoneLast))
            {
                return 100 + zoneId;
            }

            return ModelBaseHi + (zoneId - 256);
        }

        /// <summary>
        /// Builds the zone's moving platforms (elevators) from the world-space parts of each <c>@</c> BlockID object: the
        /// footprint is the parts' XZ bounds and the authored floor is the first part's placement height. The travel comes
        /// from the Section 0x36 <c>@</c> record whose id is the BlockID (#66), the landing heuristic only without one.
        /// </summary>
        public static List<MovingPlatform> CreateMovingPlatforms(IReadOnlyList<ZonePlacement> placements,
                                                                IReadOnlyDictionary<string, List<MeshGroup>> partsById,
                                                                ZoneCollisionMesh collision,
                                                                IReadOnlyList<ZoneInteraction>? interactions = null)
        {
            var platforms = new List<MovingPlatform>();
            var lifts = new Dictionary<string, ZoneInteraction>(StringComparer.Ordinal);
            if (interactions != null)
            {
                foreach (var interaction in interactions)
                {
                    if (interaction.IsLift) lifts.TryAdd(interaction.Id, interaction);
                }
            }
            foreach (var (id, parts) in partsById)
            {
                if (parts.Count == 0) continue;
                float? authored = null;
                foreach (var placement in placements)
                {
                    if (placement.BlockId == id) { authored = placement.Position.Y; break; }
                }
                if (authored == null) continue;

                // Mesh bounds are in display space (-X, -Y, Z); the footprint is internal (X, Z).
                var min = new Vector2(float.MaxValue);
                var max = new Vector2(float.MinValue);
                foreach (var part in parts)
                {
                    min = Vector2.Min(min, new Vector2(-part.MaxBounds.X, part.MinBounds.Z));
                    max = Vector2.Max(max, new Vector2(-part.MinBounds.X, part.MaxBounds.Z));
                }

                ZoneInteraction? record = lifts.TryGetValue(id, out var lift) ? lift : null;
                var platform = MovingPlatforms.Create(id, min, max, authored.Value, collision, record);
                if (platform != null) platforms.Add(platform);
                if (platform != null && !platform.FromRecord)
                {
                    GordianLog.Debug(LogCategories.Res, $"Moving platform {id} has no Section 0x36 lift record; its travel {platform.UpperHeight:F2} / {platform.LowerHeight:F2} is the landing heuristic's.");
                }
            }
            return platforms;
        }

        /// <summary>
        /// Builds the moving platforms for a zone loaded for collision only: decrypts the zone's mesh sections (only when
        /// the zone has <c>@</c> objects) to find the parts' footprints. <paramref name="interactions"/> is the zone's
        /// Section 0x36 table, whose <c>@</c> records give each car's travel.
        /// </summary>
        public static List<MovingPlatform> CreateMovingPlatforms(ReadOnlySpan<byte> datBytes, ReadOnlySpan<byte> table1,
                                                                ReadOnlySpan<byte> table2, IReadOnlyList<ZonePlacement> placements,
                                                                ZoneCollisionMesh collision,
                                                                IReadOnlyList<ZoneInteraction>? interactions = null)
        {
            var wanted = new List<ZonePlacement>();
            foreach (var placement in placements) if (placement.IsMovingPlatformPart) wanted.Add(placement);
            if (wanted.Count == 0) return new List<MovingPlatform>();

            var templates = new Dictionary<string, List<MeshGroup>>(StringComparer.OrdinalIgnoreCase);
            var realNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in DatSectionWalker.ReadHeaders(datBytes))
            {
                if (header.TypeCode != DatSectionType.ZoneMesh || header.DataOffset + header.DataSizeBytes > datBytes.Length) continue;
                byte[] payload = datBytes.Slice(header.DataOffset, header.DataSizeBytes).ToArray();
                if (!table1.IsEmpty && !table2.IsEmpty && payload.Length >= 16) ZoneMeshDecoder.DecryptZoneMesh(payload, table1, table2);
                var submeshes = ZoneMeshDecoder.ParseZoneMesh(payload);
                if (submeshes.Count == 0) continue;
                string name = submeshes[0].Name;
                templates.TryAdd(name, submeshes);
                realNames.Add(name);
                int space = name.LastIndexOf(' ');
                if (space >= 0 && space < name.Length - 1)
                {
                    string tail = name.Substring(space + 1).Trim();
                    templates.TryAdd(tail, submeshes);
                    realNames.Add(tail);
                }
            }

            var partsById = new Dictionary<string, List<MeshGroup>>(StringComparer.Ordinal);
            foreach (var placement in wanted)
            {
                var template = ZoneDefDecoder.ResolveTemplate(placement.MeshId, templates, realNames);
                if (template == null) continue;
                var transform = ZoneDefDecoder.CreateTrsMatrix(placement.Position, placement.Rotation, placement.Scale);
                if (!partsById.TryGetValue(placement.BlockId, out var parts)) partsById[placement.BlockId] = parts = new List<MeshGroup>();
                foreach (var submesh in template) parts.Add(ZoneDefDecoder.InstantiateSubmesh(submesh, transform, placement.MeshId));
            }
            return CreateMovingPlatforms(placements, partsById, collision, interactions);
        }

        /// <summary>
        /// The point list <paramref name="listId"/> a generator in <paramref name="directory"/> names: looked up in that
        /// directory and its parents, then anywhere in the file, then, for an action or actor effect, in the shared effects
        /// DAT (<paramref name="shared"/>, null for a zone's own effects): Astral Flow's <c>sann</c> is only there (#889).
        /// </summary>
        internal static Vector3[]? ResolvePointList(string listId, string? directory, IReadOnlyDictionary<string, Vector3[]> pointLists,
            SharedEffectResources? shared)
        {
            Vector3[]? found = null;
            string dir = directory ?? string.Empty;
            while (found == null)
            {
                pointLists.TryGetValue($"dir:{dir}/{listId}", out found);
                if (dir.Length == 0) break;
                int slash = dir.LastIndexOf('/');
                dir = slash < 0 ? string.Empty : dir.Substring(0, slash);
            }
            if (found == null) pointLists.TryGetValue(listId, out found);
            if (found == null) shared?.PointLists.TryGetValue(listId, out found);
            return found;
        }

        /// <summary>
        /// Builds the mip chain of each texture a container decoded, on the loader's thread so the upload only copies it
        /// (#743). A texture that only opaque zone meshes draw gets a plain colour average, since the opaque pass ignores
        /// its alpha (#758, the Selbina ship's sea); one any blended, alpha-tested or generator-drawn mesh uses, or none
        /// does, keeps the alpha-weighted filter.
        /// </summary>
        internal static void BuildMipChains(List<DecodedTexture> textures, List<MeshGroup> submeshes, ZoneGeometry zone)
        {
            var opaque = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var withAlpha = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // The placed groups too: a placement named _... makes its group alpha-tested whatever the template's name.
            foreach (var group in submeshes.Concat(PlacedGroups(zone))) AddTextureKeys(group.DrawsOpaque ? opaque : withAlpha, group.TextureName);
            var footLayers = zone.FootEffects?.Effects.Layers ?? (IReadOnlyList<Graphics.WeatherSkyLayer>)Array.Empty<Graphics.WeatherSkyLayer>();
            foreach (var layer in zone.EffectLayers.Concat(zone.WeatherSkyLayers).Concat(footLayers))
            {
                AddTextureKeys(withAlpha, layer.TextureName);
                foreach (var group in layer.MeshGroups) AddTextureKeys(withAlpha, group.TextureName);
            }

            int plain = 0;
            foreach (var texture in textures)
            {
                bool opaqueOnly = UsesTexture(opaque, texture.Name) && !UsesTexture(withAlpha, texture.Name);
                if (opaqueOnly) plain++;
                texture.EnsureMipChain(alphaIsCoverage: !opaqueOnly);
            }
            if (plain > 0) GordianLog.Debug(LogCategories.Res, $"Mip chains: {plain} of {textures.Count} textures drawn only opaque, colour averaged plainly.");

            // A name is matched whole and by the part after its 8-character kind prefix ("model   em_umi01"), as the
            // texture dictionary's aliases are.
            static void AddTextureKeys(HashSet<string> keys, string? name)
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                keys.Add(name.Trim());
                if (name.Length > 8) keys.Add(name.Substring(8).Trim());
            }
            static bool UsesTexture(HashSet<string> keys, string name) =>
                keys.Contains(name.Trim()) || name.Length > 8 && keys.Contains(name.Substring(8).Trim());
        }

        /// <summary>Every placed mesh group of a zone: the scenery's, its lifts', its doors' and its vessel's.</summary>
        private static IEnumerable<MeshGroup> PlacedGroups(ZoneGeometry zone)
        {
            IEnumerable<MeshGroup> groups = zone.MeshGroups
                .Concat(zone.MovingPlatformGroups.Values.SelectMany(g => g))
                .Concat(zone.DoorLeaves.Values.SelectMany(leaves => leaves).SelectMany(leaf => leaf.Submeshes));
            if (zone.Vessel is { } vessel)
            {
                groups = groups.Concat(vessel.MeshGroups)
                    .Concat(vessel.DoorLeaves.Values.SelectMany(leaves => leaves).SelectMany(leaf => leaf.Submeshes));
            }
            return groups;
        }

        /// <summary>
        /// Parses an entire Zone DAT container buffer into structured ZoneGeometry and DecodedTextures.
        /// <paramref name="actorEffects"/> reads a model or scene DAT's generators as an actor's effects (see
        /// <see cref="Gordian.Core.Resources.Graphics.ActorEffectLoader"/>); <paramref name="cameraEffects"/> keeps its
        /// camera-following generators too (a cutscene scene DAT's screen overlays) and loads its Distortion generators as
        /// shifted copies (an action presentation's or scene DAT's, Utsusemi's images, #882). <paramref name="interior"/> marks a
        /// building interior's DAT (sub-area, #68), whose placements flagged <see cref="ZonePlacement.InteriorLightsOnly"/>
        /// keep their point lights.
        /// </summary>
        public static ZoneGeometry ParseZoneContainer(
            ReadOnlySpan<byte> datBytes,
            int zoneId,
            ReadOnlySpan<byte> table1 = default,
            ReadOnlySpan<byte> table2 = default,
            Dictionary<string, DecodedTexture>? outTextures = null,
            SharedEffectResources? sharedEffects = null,
            bool actorEffects = false,
            string? datSource = null,
            bool cameraEffects = false,
            bool interior = false)
        {
            var zone = new ZoneGeometry { ZoneId = zoneId, DatSource = datSource ?? string.Empty };
            var headers = DatSectionWalker.ReadHeaders(datBytes);

            int texCount = 0, meshSectionCount = 0;
            var meshTemplates = new ZoneMeshTemplates();
            var templates = meshTemplates.Templates;
            var realMeshNames = meshTemplates.RealNames;
            var raw0x2ESubmeshes = new List<MeshGroup>();
            var containerTextures = new List<DecodedTexture>();
            var pendingSkyMeshes = new List<(string Name, string DatId, string? Weather, List<MeshGroup> Submeshes)>();
            var generatorPlacements = new List<(string DatId, string? Weather, string? ParentDir, ParticleGeneratorDefinition Generator)>();
            var spriteSheets = new Dictionary<string, SpriteSheetMesh>(StringComparer.OrdinalIgnoreCase);
            var particleMeshes = new Dictionary<string, List<MeshGroup>>(StringComparer.OrdinalIgnoreCase);
            var weightedMeshes = new Dictionary<string, WeightedMesh>(StringComparer.OrdinalIgnoreCase);
            var pointLists = new Dictionary<string, Vector3[]>(StringComparer.OrdinalIgnoreCase);
            var zoneRoutines = new List<(string Path, string? Weather, EffectRoutine Routine)>();
            var routinesByPath = new Dictionary<string, Dictionary<string, EffectRoutine>>(StringComparer.OrdinalIgnoreCase);
            var generatorPaths = new Dictionary<ParticleGeneratorDefinition, string>(ReferenceEqualityComparer.Instance);
            var onDemandRoutines = new List<(string Directory, Events.SceneRoutine Routine)>();
            var zoneMeshSections = new Dictionary<string, List<MeshGroup>>(StringComparer.OrdinalIgnoreCase);
            var interactions = new List<ZoneInteraction>();
            var allInteractions = new List<ZoneInteraction>();
            var dirStack = new Stack<string>();
            var envData = new ZoneEnvironmentData();
            var indoorWeatherKeyframes = new List<(string Weather, EnvironmentKeyframe Keyframe)>();
            DatSectionHeader? zoneDefHeader = null;
            DatSectionHeader? vesselDefHeader = null;
            var vesselTemplates = new ZoneMeshTemplates();
            var sceneryRoutes = new List<Events.CameraRoute>();

            for (int i = 0; i < headers.Count; i++)
            {
                var header = headers[i];
                if (header.DataOffset + header.DataSizeBytes > datBytes.Length)
                {
                    continue;
                }

                var payload = datBytes.Slice(header.DataOffset, header.DataSizeBytes);

                switch (header.TypeCode)
                {
                    case DatSectionType.Texture:
                    {
                        texCount++;
                        var texture = TextureDecoder.DecodeTexture(payload);
                        if (texture != null)
                        {
                            texture.Source = DecodedTexture.SourceOf(datSource, header.Offset);
                            containerTextures.Add(texture);
                        }
                        if (texture != null && outTextures != null)
                        {
                            outTextures[texture.Name] = texture;
                            string trimmed = texture.Name.Trim();
                            if (!string.IsNullOrEmpty(trimmed) && !outTextures.ContainsKey(trimmed))
                            {
                                outTextures[trimmed] = texture;
                            }
                            if (texture.Name.Length > 8)
                            {
                                string shortName = texture.Name.Substring(8).Trim();
                                if (!string.IsNullOrEmpty(shortName) && !outTextures.ContainsKey(shortName))
                                {
                                    outTextures[shortName] = texture;
                                }
                            }
                        }
                        break;
                    }

                    case DatSectionType.ZoneMesh:
                    {
                        meshSectionCount++;
                        byte[] workingCopy = payload.ToArray();

                        // If key tables provided, attempt decryption
                        if (!table1.IsEmpty && !table2.IsEmpty && workingCopy.Length >= 16)
                        {
                            ZoneMeshDecoder.DecryptZoneMesh(workingCopy, table1, table2);
                        }

                        var submeshes = ZoneMeshDecoder.ParseZoneMesh(workingCopy);
                        if (submeshes.Count == 0)
                        {
                            // A mesh with a name and bounds but no triangles still owns its id in its directory (#636).
                            ZoneMeshTemplates.AddEmptySection(zoneMeshSections, ZoneMeshTemplates.DirectoryKey(DirectoryPath(dirStack), header.DatId));
                        }
                        else
                        {
                            raw0x2ESubmeshes.AddRange(submeshes);
                            string primaryName = submeshes[0].Name;
                            string? currentWeather = ResolveCurrentWeather(dirStack);
                            if (!string.IsNullOrEmpty(currentWeather))
                            {
                                ZoneMeshTemplates.AddSection(zoneMeshSections, $"{currentWeather}/{header.DatId}", header.DatId, submeshes);
                            }
                            ZoneMeshTemplates.AddSection(zoneMeshSections, header.DatId, header.DatId, submeshes);
                            ZoneMeshTemplates.AddSection(zoneMeshSections, ZoneMeshTemplates.DirectoryKey(DirectoryPath(dirStack), header.DatId), header.DatId, submeshes);

                            if (ZoneDefDecoder.IsSkyMesh(primaryName) || ZoneDefDecoder.IsSkyMesh(header.DatId))
                            {
                                pendingSkyMeshes.Add((primaryName, header.DatId, currentWeather, submeshes));
                            }

                            meshTemplates.Register(primaryName, submeshes, ZoneMeshTemplates.NameRank);
                            // A ship zone's vessel meshes (under mode/ship) resolve its vessel ZoneDef first (#403).
                            if (IsInVesselDirectory(dirStack))
                            {
                                vesselTemplates.Register(primaryName, submeshes, ZoneMeshTemplates.NameRank);
                                vesselTemplates.Register(header.DatId, submeshes, ZoneMeshTemplates.SectionIdRank);
                            }

                            int spaceIdx = primaryName.LastIndexOf(' ');
                            if (spaceIdx >= 0 && spaceIdx < primaryName.Length - 1)
                            {
                                string tail = primaryName.Substring(spaceIdx + 1).Trim();
                                if (!string.IsNullOrEmpty(tail))
                                {
                                    meshTemplates.Register(tail, submeshes, ZoneMeshTemplates.NameTailRank);
                                }
                            }

                            if (!string.IsNullOrEmpty(header.DatId) && !header.DatId.Equals(primaryName, StringComparison.OrdinalIgnoreCase))
                            {
                                meshTemplates.Register(header.DatId, submeshes, ZoneMeshTemplates.SectionIdRank);
                            }
                        }
                        break;
                    }

                    case DatSectionType.ParticleKeyFrameData:
                    {
                        var curve = ParticleKeyFrameDecoder.DecodeKeyFrame(payload, header.DatId);
                        if (curve != null)
                        {
                            string? weather = ResolveCurrentWeather(dirStack);
                            if (!string.IsNullOrEmpty(weather))
                            {
                                envData.AddKeyFrameCurve($"{weather}/{header.DatId}", curve);
                            }
                            envData.AddKeyFrameCurve(header.DatId, curve);
                            // Curve ids repeat across directories (umi2/uma1 vs umi5/uma1, and the same leaf name under
                            // different parents, #81); generators resolve their own directory first, then its parents.
                            if (dirStack.Count > 0) envData.AddKeyFrameCurve(DirectoryCurveKey(DirectoryPath(dirStack), header.DatId), curve);
                        }
                        break;
                    }

                    case DatSectionType.ParticleGenerator:
                    {
                        var generator = ParticleGeneratorDecoder.DecodeGenerator(payload, header.DatId);
                        if (generator != null)
                        {
                            string? weather = ResolveCurrentWeather(dirStack);
                            if (!string.IsNullOrEmpty(weather))
                            {
                                envData.AddParticleGenerator($"{weather}/{header.DatId}", generator);
                            }
                            envData.AddParticleGenerator(header.DatId, generator);
                            generatorPlacements.Add((header.DatId, weather, dirStack.Count > 0 ? dirStack.Peek() : null, generator));
                            generatorPaths[generator] = DirectoryPath(dirStack);

                            // Detect zone water surface generators with UV scroll velocity
                            if (generator.UVScrollVelocity != Vector2.Zero &&
                                (IsWaterGenerator(header.DatId) || IsWaterGenerator(generator.Setup?.LinkedDataId ?? string.Empty)))
                            {
                                // In retail FFXI, generator UVScrollVelocity is per-frame at 60 FPS (e.g. 0.0005).
                                // Scale to gentle per-second drift velocity (translateAmount * 30f, capped to 0.025f max for natural ocean pace).
                                float vx = Math.Clamp(generator.UVScrollVelocity.X * 30.0f, -0.025f, 0.025f);
                                float vy = Math.Clamp(generator.UVScrollVelocity.Y * 30.0f, -0.025f, 0.025f);
                                envData.WaterUVScroll = new Vector2(vx, vy);
                            }
                        }
                        break;
                    }

                    case DatSectionType.ParticleMesh:
                    {
                        // Only a zone DAT's mesh colours are doubled: a model or scene DAT's are used as authored (0x80 =
                        // neutral), as the client loads the shared effects DAT. Port Jeuno 324's blink cards measured about
                        // 2 x their colour alpha in retail, which needs this and the paletted texture alpha halved (#208).
                        var meshes = ParticleMeshDecoder.Decode(payload, header.DatId, zoneResource: !actorEffects);
                        if (meshes != null && meshes.Count > 0)
                        {
                            string? weather = ResolveCurrentWeather(dirStack);
                            if (!string.IsNullOrEmpty(weather))
                            {
                                particleMeshes.TryAdd($"{weather}/{header.DatId}", meshes);
                            }
                            particleMeshes.TryAdd(header.DatId, meshes);
                        }
                        break;
                    }

                    case DatSectionType.WeightedMesh:
                    {
                        var mesh = WeightedMeshDecoder.Decode(payload, header.DatId, zoneResource: !actorEffects);
                        if (mesh != null)
                        {
                            string? weather = ResolveCurrentWeather(dirStack);
                            if (!string.IsNullOrEmpty(weather))
                            {
                                weightedMeshes.TryAdd($"{weather}/{header.DatId}", mesh);
                            }
                            weightedMeshes.TryAdd(header.DatId, mesh);
                        }
                        break;
                    }

                    case DatSectionType.EffectRoutine:
                    {
                        // A door's routines live in <zone code>/door/<door id>/ (open, clos, into, intc).
                        bool isDoorRoutine = IsDoorDirectory(dirStack, out string doorId);
                        if (isDoorRoutine && DoorRoutineDecoder.Decode(payload) is { } doorRoutine)
                        {
                            if (!zone.DoorRoutines.TryGetValue(doorId, out var doorRoutines)) zone.DoorRoutines[doorId] = doorRoutines = new ZoneDoorRoutines();
                            doorRoutines.Set(header.DatId, doorRoutine);
                        }

                        // Ambient routines schedule their directory's generators (weather ones only under their weather);
                        // the rest wait for a trigger (map schedulers, #210).
                        var routine = EffectRoutineDecoder.Decode(payload, header.DatId);
                        string? routineWeather = ResolveCurrentWeather(dirStack);
                        string routinePath = DirectoryPath(dirStack);
                        if (routine != null)
                        {
                            if (routine.Spawns.Count > 0) zoneRoutines.Add((routinePath, routineWeather, routine));
                            if (!routinesByPath.TryGetValue(routinePath, out var inPath))
                            {
                                routinesByPath[routinePath] = inPath = new Dictionary<string, EffectRoutine>(StringComparer.OrdinalIgnoreCase);
                            }
                            inPath.TryAdd(routine.DatId, routine);
                        }
                        // A door directory's routines (and the effects under it, Alzadaal's door/_20t/door/stat) play on
                        // the door entity when its leaves move (#227): they join the library by path only, so a map
                        // scheduler's name never starts them.
                        if (!actorEffects && routineWeather == null &&
                            Events.SceneRoutine.Decode(payload, header.DatId) is { HasEffects: true } onDemand)
                        {
                            zone.MapRoutines.AddRoutine(routinePath, onDemand, byName: !IsInDoorDirectory(dirStack));
                            onDemandRoutines.Add((routinePath, onDemand));
                            if (isDoorRoutine) zone.DoorDirectories.TryAdd(doorId, routinePath);
                            // A door whose state routines sit one level down (Lower Jeuno's lamps, door/_l00/ligh/evst).
                            else if (IsDoorStateRoutine(header.DatId) && IsDoorSubdirectory(dirStack, out string subDoorId))
                            {
                                zone.DoorDirectories.TryAdd(subDoorId, routinePath);
                            }
                        }
                        break;
                    }

                    case DatSectionType.PointList:
                    {
                        // Particle paths (initializer 0x54 / updater 0x34): Phanauet Channel's bird circle tobi/tbil.
                        if (PointListDecoder.Decode(payload) is { } points)
                        {
                            pointLists.TryAdd($"dir:{DirectoryPath(dirStack)}/{header.DatId}", points);
                            pointLists.TryAdd(header.DatId, points);
                        }
                        break;
                    }

                    case DatSectionType.SpriteSheetMesh:
                    {
                        var sheet = SpriteSheetDecoder.Decode(payload, header.DatId);
                        if (sheet != null)
                        {
                            string? weather = ResolveCurrentWeather(dirStack);
                            if (!string.IsNullOrEmpty(weather))
                            {
                                spriteSheets.TryAdd($"{weather}/{header.DatId}", sheet);
                            }
                            spriteSheets.TryAdd(header.DatId, sheet);
                        }
                        break;
                    }

                    case DatSectionType.ZoneDef:
                    {
                        // A ship zone's second ZoneDef, under mode/ship, is its vessel (#403); the first other one is the zone.
                        if (IsInVesselDirectory(dirStack)) vesselDefHeader ??= header;
                        else zoneDefHeader ??= header;
                        break;
                    }

                    case DatSectionType.Route:
                    {
                        // A ship zone's scenery paths (mode/c000-c003), the vessel's place along its voyage (#403).
                        if (!actorEffects && dirStack.Count > 0 && string.Equals(dirStack.Peek(), "mode", StringComparison.OrdinalIgnoreCase) &&
                            Events.CameraRoute.Decode(payload, header.DatId) is { } route)
                        {
                            sceneryRoutes.Add(route);
                        }
                        break;
                    }

                    case DatSectionType.ZoneInteractions:
                    {
                        // Doors come from every table without a lift record (ZoneInteractionDecoder.DecodeDoorTablesFromDat);
                        // lifts and zone lines are read from every table.
                        var decoded = ZoneInteractionDecoder.Decode(payload);
                        ZoneInteractionDecoder.AddDoorTable(interactions, decoded);
                        allInteractions.AddRange(decoded);
                        break;
                    }

                    case DatSectionType.Directory:
                    {
                        dirStack.Push(header.DatId);
                        break;
                    }

                    case DatSectionType.End:
                    {
                        if (dirStack.Count > 0)
                        {
                            dirStack.Pop();
                        }
                        break;
                    }

                    case DatSectionType.Environment:
                    {
                        var keyframe = EnvironmentDecoder.DecodeEnvironmentKeyframe(payload, header.DatId);
                        if (keyframe != null)
                        {
                            // Outdoor celestial weather environments in FFXI reside under the 'weat' directory tree (or root in synthetic tests).
                            // Cave/tunnel sub-environments under 'ev01', 'ev02', etc. have Indoors=true, ClearColor=0, and all-zero
                            // black sky slices; they must not pollute the celestial sky dome.
                            bool isSubEnv = false;
                            bool underWeat = false;
                            foreach (var d in dirStack)
                            {
                                if (string.Equals(d, "weat", StringComparison.OrdinalIgnoreCase))
                                {
                                    underWeat = true;
                                }
                                if (d.StartsWith("ev", StringComparison.OrdinalIgnoreCase))
                                {
                                    isSubEnv = true;
                                }
                            }

                            // Sub-environments (indoor areas such as Metalworks' ev01/ev02) keep their own keyframes: the
                            // placements that link to them are lit by those, not by the outdoor weather.
                            if (isSubEnv)
                            {
                                string? subEnvironment = null;
                                foreach (var d in dirStack)
                                {
                                    if (d.StartsWith("ev", StringComparison.OrdinalIgnoreCase)) { subEnvironment = d; break; }
                                }
                                if (subEnvironment != null)
                                {
                                    envData.AddSubEnvironmentKeyframe(subEnvironment, ResolveCurrentWeather(dirStack) ?? "fine", keyframe);
                                }
                            }

                            if ((underWeat || dirStack.Count == 0 || !isSubEnv) && !keyframe.Indoors)
                            {
                                string weather = ResolveCurrentWeather(dirStack) ?? "fine";
                                if (string.Equals(weather, "weat", StringComparison.OrdinalIgnoreCase))
                                {
                                    weather = "fine";
                                }
                                envData.AddKeyframe(weather, keyframe);
                            }
                            else if (keyframe.Indoors && underWeat && !isSubEnv)
                            {
                                // A dungeon's own lighting (#612): its weather keyframes carry the indoor flag (Lower
                                // Delkfutt's Tower 184, stage zone 540). Kept aside and used only when the zone authors no
                                // outdoor keyframe at all (see after the walk).
                                indoorWeatherKeyframes.Add((ResolveCurrentWeather(dirStack) ?? "fine", keyframe));
                            }
                        }
                        break;
                    }
                }
            }

            // Dungeons author their main environment only as indoor keyframes under weat/<weather> (every 0x2F there has
            // +0x00 = 1: Lower Delkfutt's Tower 184, Castle Zvahl Keep 162, stage zone 540). With
            // no outdoor keyframe in the zone they are its lighting, ambient, fog and light direction (#612); before, they
            // were dropped and the zone kept whatever lighting was applied last. Zones that also author outdoor
            // keyframes (32, 73-77, 144, 293) keep those. Sub-environments (ev??) and the alternative `subl` set are not
            // taken here.
            if (envData.WeatherKeyframes.Count == 0)
            {
                foreach (var (weather, keyframe) in indoorWeatherKeyframes)
                {
                    envData.AddKeyframe(string.Equals(weather, "weat", StringComparison.OrdinalIgnoreCase) ? "fine" : weather, keyframe);
                }
            }

            // Sky painter's order: each generator's position among its weather directory's generators in the DAT.
            var authoredOrder = new Dictionary<ParticleGeneratorDefinition, int>(ReferenceEqualityComparer.Instance);
            var generatorsPerWeather = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, orderWeather, _, orderGen) in generatorPlacements)
            {
                string weatherKey = orderWeather ?? string.Empty;
                generatorsPerWeather.TryGetValue(weatherKey, out int ordinal);
                authoredOrder[orderGen] = ordinal;
                generatorsPerWeather[weatherKey] = ordinal + 1;
            }

            // Generators drawn as sky layers (celestial shells, sun, clouds, celestial sprites and flares); the weather
            // particle emitters below skip them.
            var skyGenerators = new HashSet<ParticleGeneratorDefinition>(ReferenceEqualityComparer.Instance);

            // Resolve celestial sky meshes (stars, stardust, moon halo). Clouds and the sun are generator-driven below.
            var celestialByMesh = new Dictionary<string, WeatherSkyLayer>(StringComparer.OrdinalIgnoreCase);
            for (int s = 0; s < pendingSkyMeshes.Count; s++)
            {
                var (meshName, datId, weather, submeshes) = pendingSkyMeshes[s];
                bool isCelestial = ZoneDefDecoder.IsCelestialMesh(meshName) || ZoneDefDecoder.IsCelestialMesh(datId);
                if (!isCelestial || IsSunMesh(meshName, datId)) continue;

                // Star/moon/sun are duplicated under each weather directory that shows them (not every weather:
                // clod/mist author none); keep one layer and record every weather it belongs to.
                if (celestialByMesh.TryGetValue(meshName, out var existingCelestial))
                {
                    if (!string.IsNullOrEmpty(weather)) existingCelestial.WeatherIds.Add(weather);
                    continue;
                }
                string? authoredWeather = weather;
                weather = null;

                // Match the generator that draws this mesh: a generator names its geometry by LinkedDataId,
                // and its own DatId may coincide with an unrelated mesh (weat/*/star: generator 'star' draws
                // mesh 'sta1', generator 'sta1' draws mesh 'star').
                var (matchedGen, matchedGenWeather) = FindDrawingGenerator(generatorPlacements, datId, meshName, weather);
                if (matchedGen == null)
                {
                    matchedGenWeather = weather;
                    if (!string.IsNullOrEmpty(weather))
                    {
                        envData.ParticleGenerators.TryGetValue($"{weather}/{datId}", out matchedGen);
                        if (matchedGen == null)
                        {
                            envData.ParticleGenerators.TryGetValue($"{weather}/{meshName}", out matchedGen);
                        }
                    }
                    if (matchedGen == null)
                    {
                        envData.ParticleGenerators.TryGetValue(datId, out matchedGen);
                    }
                    if (matchedGen == null)
                    {
                        envData.ParticleGenerators.TryGetValue(meshName, out matchedGen);
                    }
                }

                ParticleAttachType attachType = ParticleAttachType.None;
                if (matchedGen != null && matchedGen.AttachType != ParticleAttachType.None)
                {
                    attachType = matchedGen.AttachType;
                }
                else if (meshName.Contains("moon", StringComparison.OrdinalIgnoreCase) || datId.Contains("moon", StringComparison.OrdinalIgnoreCase) ||
                         meshName.Contains("kasa", StringComparison.OrdinalIgnoreCase) || datId.Contains("kasa", StringComparison.OrdinalIgnoreCase))
                {
                    attachType = ParticleAttachType.Moon;
                }

                // Untextured celestial meshes (e.g. the moon halo disc) are authentic and draw with a white texel.
                string textureName = submeshes.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.TextureName))?.TextureName ?? string.Empty;
                Vector3 layerScale = matchedGen?.Scale ?? Vector3.One;
                Vector3 rawBasePos = matchedGen?.Setup?.BasePosition ?? Vector3.Zero;
                Vector3 displayBasePos = new Vector3(-rawBasePos.X, -rawBasePos.Y, rawBasePos.Z);

                var layer = new WeatherSkyLayer
                {
                    Name = meshName,
                    DatId = datId,
                    WeatherId = weather,
                    IsCelestial = true,
                    AttachType = attachType,
                    UVScroll = matchedGen?.UVScrollVelocity ?? Vector2.Zero,
                    Position = displayBasePos,
                    Scale = layerScale,
                    TextureName = textureName,
                    FollowCamera = matchedGen?.Setup?.FollowCamera ?? true,
                    FogEnabled = matchedGen?.Setup?.FogEnabled ?? false,
                    IsBlend = true,
                    NoCull = true
                };
                ApplyGeneratorRenderState(layer, matchedGen, matchedGenWeather, envData, authoredOrder);
                if (matchedGen != null) skyGenerators.Add(matchedGen);
                AddDisplayMeshGroups(layer, submeshes, string.Empty);
                if (!string.IsNullOrEmpty(authoredWeather)) layer.WeatherIds.Add(authoredWeather);
                celestialByMesh[meshName] = layer;

                zone.WeatherSkyLayers.Add(layer);
                envData.AddWeatherSkyLayer(layer);
            }

            // Sun shells: every Sun-attached generator declared directly in a weather directory that draws a 0x2E sun mesh
            // is its own layer (e.g. weat/fine: sun1 daytime glow, sun2 sunset disc, sun3 clock-scaled sunset corona).
            // Weathers author different sun sets (clod/mist draw a single large 'sun2' glow), so these are not merged.
            foreach (var (genId, genWeather, parentDir, gen) in generatorPlacements)
            {
                if (gen.AttachType != ParticleAttachType.Sun || string.IsNullOrEmpty(genWeather) ||
                    !string.Equals(parentDir, genWeather, StringComparison.OrdinalIgnoreCase)) continue;
                var setup = gen.Setup;
                if (setup == null || setup.LinkedDataType != ParticleLinkedDataType.StaticMesh) continue;

                if (!zoneMeshSections.TryGetValue($"{genWeather}/{setup.LinkedDataId}", out var sunMeshes) &&
                    !zoneMeshSections.TryGetValue(setup.LinkedDataId, out sunMeshes)) continue;
                string sunMeshName = sunMeshes[0].Name;
                if (!IsSunMesh(sunMeshName, setup.LinkedDataId)) continue;

                var sun = new WeatherSkyLayer
                {
                    Name = sunMeshName,
                    DatId = setup.LinkedDataId,
                    WeatherId = genWeather,
                    IsCelestial = true,
                    AttachType = ParticleAttachType.Sun,
                    Scale = gen.Scale,
                    TextureName = sunMeshes.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.TextureName))?.TextureName ?? string.Empty,
                    FollowCamera = true,
                    FogEnabled = false,
                    IsBlend = true,
                    NoCull = true
                };
                ApplyGeneratorRenderState(sun, gen, genWeather, envData, authoredOrder);
                skyGenerators.Add(gen);
                sun.WeatherIds.Add(genWeather);
                AddDisplayMeshGroups(sun, sunMeshes, string.Empty);

                zone.WeatherSkyLayers.Add(sun);
                envData.AddWeatherSkyLayer(sun);
            }

            // Cloud shells: every camera-following generator declared directly in a weather directory that draws a
            // Section 0x2E cloud mesh becomes its own layer, so a mesh drawn by several generators (fine: cld1 + cld2
            // over 'cld_') composites as authored. The finite-life rain, lightning and smoke emitters beside them are not
            // shells.
            foreach (var (genId, genWeather, parentDir, gen) in generatorPlacements)
            {
                if (string.IsNullOrEmpty(genWeather) || !string.Equals(parentDir, genWeather, StringComparison.OrdinalIgnoreCase)) continue;
                var setup = gen.Setup;
                // A ship zone's clouds ride the source actor (the viewer) instead of following the camera: Phanauet Channel's
                // weat/fine/cld1 and cld2 (attach type 5, follow-camera clear). Drawn as camera-following shells (#403 round 1:
                // no clouds over the channel).
                if (setup == null || setup.LinkedDataType != ParticleLinkedDataType.StaticMesh ||
                    !(setup.FollowCamera || gen.AttachType == ParticleAttachType.SourceActorTargetFacing)) continue;

                if (!zoneMeshSections.TryGetValue($"{genWeather}/{setup.LinkedDataId}", out var cloudMeshes) &&
                    !zoneMeshSections.TryGetValue(setup.LinkedDataId, out cloudMeshes)) continue;
                string cloudMeshName = cloudMeshes[0].Name;
                // A never-expiring camera-following mesh is a cloud shell whatever its name, as the effect loader assumes
                // when it skips them: Pashhow Marshlands' and the Selbina ship's rain clouds are `rain_a01` (#1025). A walk of zones
                // 0-299 (2026-12-10) finds 97 such shells beyond the sky-named ones, in 31 zones: rain and squall `rain_a01` / `rain_a02` in 21 zones, and
                // cloud meshes named `kum*`, `c100`-`c700`, `w_cloud`, `clo2`, `kmo*`, `urk*`, `sek1` and `kat2`. Hot-spell `ka01` (`dryw00`,
                // ten zones) is a heat-haze mesh (render state 0x0010), a refraction rather than a shell, and stays out.
                bool persistentShell = setup.FollowCamera && setup.MaxLifeSpan == 0 && !setup.HazeEffect;
                if (!(ZoneDefDecoder.IsSkyMesh(cloudMeshName) || persistentShell) || ZoneDefDecoder.IsCelestialMesh(cloudMeshName)) continue;

                Vector3 rawBase = setup.BasePosition;
                var cloud = new WeatherSkyLayer
                {
                    Name = cloudMeshName,
                    DatId = setup.LinkedDataId,
                    WeatherId = genWeather,
                    IsCelestial = false,
                    AttachType = gen.AttachType,
                    UVScroll = gen.UVScrollVelocity,
                    Position = new Vector3(-rawBase.X, -rawBase.Y, rawBase.Z),
                    Scale = gen.Scale,
                    TextureName = cloudMeshes.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.TextureName))?.TextureName ?? string.Empty,
                    FollowCamera = true,
                    FogEnabled = setup.FogEnabled,
                    IsBlend = true,
                    NoCull = true
                };
                ApplyGeneratorRenderState(cloud, gen, genWeather, envData, authoredOrder);
                skyGenerators.Add(gen);
                cloud.WeatherIds.Add(genWeather);
                AddDisplayMeshGroups(cloud, cloudMeshes, string.Empty);

                zone.WeatherSkyLayers.Add(cloud);
                envData.AddWeatherSkyLayer(cloud);
            }

            // Celestial sprite sheets and lens flares: generators in a weather's star/moon directory that draw a
            // Section 0x21 sheet (the moon disc's twelve phases, the pole star), and sun/moon lens-flare sheets
            // (weat/*/lf01..lf03 for the sun, kas1 for the moon).
            // Sheets resolve from the weather directory, then the zone, then the shared ROM/0/0.DAT effects.
            var spriteLayersByGenerator = new Dictionary<string, WeatherSkyLayer>(StringComparer.OrdinalIgnoreCase);
            foreach (var (genId, genWeather, parentDir, gen) in generatorPlacements)
            {
                if (gen.Setup == null) continue;
                bool isFlare = gen.Setup.LinkedDataType == ParticleLinkedDataType.LensFlare;
                bool inCelestialDirectory = string.Equals(parentDir, "star", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(parentDir, "moon", StringComparison.OrdinalIgnoreCase);
                if (isFlare
                    ? gen.AttachType is not (ParticleAttachType.Sun or ParticleAttachType.Moon) || string.IsNullOrEmpty(genWeather)
                    : gen.Setup.LinkedDataType != ParticleLinkedDataType.SpriteSheet || !inCelestialDirectory) continue;
                if (spriteLayersByGenerator.TryGetValue(genId, out var existingSprite))
                {
                    if (!string.IsNullOrEmpty(genWeather)) existingSprite.WeatherIds.Add(genWeather);
                    skyGenerators.Add(gen);
                    continue;
                }

                string linkId = gen.Setup.LinkedDataId;
                SpriteSheetMesh? sheet = null;
                if (!string.IsNullOrEmpty(genWeather)) spriteSheets.TryGetValue($"{genWeather}/{linkId}", out sheet);
                if (sheet == null) spriteSheets.TryGetValue(linkId, out sheet);
                if (sheet == null && sharedEffects != null && sharedEffects.SpriteSheets.TryGetValue(linkId, out sheet) &&
                    outTextures != null && sharedEffects.Textures.TryGetValue(sheet.TextureName, out var sharedTexture))
                {
                    outTextures.TryAdd(sheet.TextureName, sharedTexture);
                }
                if (sheet == null || sheet.IsLensFlare != isFlare || sheet.Cards.Count == 0) continue;

                Vector3 rawBase = gen.Setup.BasePosition;
                var layer = new WeatherSkyLayer
                {
                    Name = genId,
                    DatId = linkId,
                    WeatherId = null,
                    IsCelestial = true,
                    AttachType = gen.AttachType,
                    Position = new Vector3(-rawBase.X, -rawBase.Y, rawBase.Z),
                    Scale = gen.Scale,
                    TextureName = sheet.TextureName,
                    FollowCamera = gen.Setup.FollowCamera,
                    FogEnabled = false,
                    IsSpriteSheet = !isFlare,
                    IsMoonPhaseSpriteSheet = !isFlare && gen.SpriteIndexFromMoonPhase,
                    IsLensFlare = isFlare,
                    FlareOffsets = sheet.FlareOffsets,
                    NoCull = true
                };
                ApplyGeneratorRenderState(layer, gen, genWeather, envData, authoredOrder);
                skyGenerators.Add(gen);
                if (!string.IsNullOrEmpty(genWeather)) layer.WeatherIds.Add(genWeather);
                spriteLayersByGenerator[genId] = layer;

                for (int c = 0; c < sheet.Cards.Count; c++)
                {
                    var card = sheet.Cards[c];
                    var dstVerts = new MeshVertex[card.Length];
                    var indices = new int[card.Length];
                    for (int v = 0; v < card.Length; v++)
                    {
                        var sv = card[v];
                        dstVerts[v] = new MeshVertex(new Vector3(-sv.Position.X, -sv.Position.Y, sv.Position.Z), sv.Normal, sv.TexCoord, sv.ColorRgba);
                        indices[v] = v;
                    }

                    layer.MeshGroups.Add(new MeshGroup
                    {
                        Name = $"{genId}#{c}",
                        TextureName = sheet.TextureName,
                        Vertices = dstVerts,
                        Indices = indices,
                        IsBlend = true,
                        NoCull = true
                    });
                }

                zone.WeatherSkyLayers.Add(layer);
                envData.AddWeatherSkyLayer(layer);
            }

            if (envData.WeatherKeyframes.Count > 0 || envData.WeatherSkyLayers.Count > 0 || envData.ParticleGenerators.Count > 0)
            {
                zone.EnvironmentData = envData;
            }

            // A DAT that authors no outdoor keyframe is an interior for its placements' point lights (#612): a dungeon, a Mog
            // House room or a cutscene stage room takes the lights its +0x46 bit 1 placements reference, as a building
            // interior's DAT does. Crawlers' Nest flags 1044 of its 1074 lit placements so, Gusgen Mines and the Mog House
            // rooms all of them; dropped, their torches and room lamps lit nothing. Lower Jeuno's step01 (an outdoor zone)
            // stays unlit, as retail shows (#428).
            bool interiorLights = interior || !HasOutdoorKeyframe(envData);

            // Phase 2: World Placement Instancing via Section 0x1C (ZoneDef)
            int placedCount = 0;
            var generatorBoundGroups = new Dictionary<string, List<MeshGroup>>(StringComparer.Ordinal);
            if (zoneDefHeader.HasValue && !table1.IsEmpty)
            {
                var zdHeader = zoneDefHeader.Value;
                byte[] zdPayload = datBytes.Slice(zdHeader.DataOffset, zdHeader.DataSizeBytes).ToArray();
                int nodeCount = ZoneDefDecoder.DecryptZoneObjects(zdPayload, table1);
                var placements = ZoneDefDecoder.ParseZonePlacements(zdPayload, nodeCount);
                zone.Placements.AddRange(placements);
                zone.PointLightIds.AddRange(ZoneDefDecoder.ParsePointLightTable(zdPayload));
                zone.Collision = ZoneCollisionDecoder.Decode(zdPayload);
                zone.CullingTables = ZoneCullingTables.Parse(zdPayload);
                var doorLeafCounts = new Dictionary<string, int>(StringComparer.Ordinal);

                for (int p = 0; p < placements.Count; p++)
                {
                    var placement = placements[p];
                    if (ZoneDefDecoder.IsSkyMesh(placement.MeshId)) continue;

                    // A door's leaves are its parts in ZoneDef order, counted whether or not their mesh resolves.
                    int doorPart = 0;
                    if (placement.IsDoorPart)
                    {
                        doorLeafCounts.TryGetValue(placement.BlockId, out doorPart);
                        doorLeafCounts[placement.BlockId] = doorPart + 1;
                    }

                    // Every detail variant the placement can show (#70), each tagged with the slots it fills.
                    var variants = ZoneDefDecoder.ResolveLodTemplates(placement.MeshId, templates, realMeshNames);
                    if (variants.Count == 0 || variants.TrueForAll(v => v.Template.Count == 0)) continue;

                    var trsMatrix = ZoneDefDecoder.CreateTrsMatrix(placement.Position, placement.Rotation, placement.Scale);
                    var origin = new Vector3(-placement.Position.X, -placement.Position.Y, placement.Position.Z);
                    float ownDistance = placement.HasOwnDrawDistance && placement.DrawDistance > 1.0f ? placement.DrawDistance : 0.0f;

                    // Door leaves move with their door; the renderer draws them at its live pose.
                    List<MeshGroup>? doorLeaf = null;
                    if (placement.IsDoorPart)
                    {
                        if (!zone.DoorLeaves.TryGetValue(placement.BlockId, out var leaves)) zone.DoorLeaves[placement.BlockId] = leaves = new List<DoorLeaf>();
                        doorLeaf = new List<MeshGroup>();
                        leaves.Add(new DoorLeaf(doorPart, placement, doorLeaf));
                    }

                    foreach (var (templateSubmeshes, slots) in variants)
                    for (int s = 0; s < templateSubmeshes.Count; s++)
                    {
                        var instantiated = ZoneDefDecoder.InstantiateSubmesh(templateSubmeshes[s], trsMatrix, placement.MeshId);
                        // Records with a BlockID (doors, lifts, generator-bound objects) keep their distance and detail
                        // level, but no culling table hides them (ZonePlacement.IgnoresCullingTables).
                        instantiated.Visibility = new PlacementVisibility(placement.IgnoresCullingTables ? -1 : placement.RecordIndex, origin,
                                                                          ownDistance, slots, placement.LodNear, placement.LodMid);
                        instantiated.EnvironmentId = placement.EnvironmentId;
                        // A placement flagged at +0x46 bit 0 takes no point lights, even where it references some;
                        // one flagged at bit 1 takes them only in an interior (a building interior's DAT, or a DAT with no
                        // outdoor keyframe: see interiorLights).
                        bool unlit = placement.NoPointLights || (placement.InteriorLightsOnly && !interiorLights);
                        instantiated.PointLightSlots = unlit ? Array.Empty<int>() : placement.PointLightSlots ?? Array.Empty<int>();
                        instantiated.SubAreaLink = placement.FileIdLink;
                        if (doorLeaf != null)
                        {
                            doorLeaf.Add(instantiated);
                        }
                        else if (placement.IsMovingPlatformPart)
                        {
                            // Elevator parts move with their platform; the renderer draws them at its live height.
                            if (!zone.MovingPlatformGroups.TryGetValue(placement.BlockId, out var parts))
                            {
                                zone.MovingPlatformGroups[placement.BlockId] = parts = new List<MeshGroup>();
                            }
                            parts.Add(instantiated);
                        }
                        else
                        {
                            zone.MeshGroups.Add(instantiated);
                            if (placement.IsGeneratorBound)
                            {
                                if (!generatorBoundGroups.TryGetValue(placement.BlockId, out var bound))
                                {
                                    generatorBoundGroups[placement.BlockId] = bound = new List<MeshGroup>();
                                }
                                bound.Add(instantiated);
                            }
                        }
                        placedCount++;
                    }
                }

                foreach (var (doorId, leaves) in zone.DoorLeaves)
                {
                    if (doorLeafCounts.TryGetValue(doorId, out int counted) && counted == leaves.Count) OrderDoorParts(leaves);
                }

                if (vesselDefHeader.HasValue)
                {
                    zone.Vessel = ParseVessel(datBytes, vesselDefHeader.Value, table1, vesselTemplates, meshTemplates, voyage: sceneryRoutes.Count > 0);
                    zone.Vessel.Routes.AddRange(sceneryRoutes);
                    foreach (var (doorId, leaves) in zone.Vessel.DoorLeaves) zone.DoorLeaves.TryAdd(doorId, leaves);
                    // In a voyage zone the passengers walk the deck; the scenery moving past has no collision of its own.
                    // Its culling tables are the scenery's, which no deck floor names: everything draws.
                    if (zone.Vessel.IsVoyage)
                    {
                        zone.Collision = zone.Vessel.Collision;
                        zone.CullingTables = null;
                    }
                }

                if (zone.Collision != null)
                {
                    zone.Collision.MovingPlatforms = CreateMovingPlatforms(placements, zone.MovingPlatformGroups, zone.Collision, allInteractions);
                    zone.Collision.Doors = ZoneDoors.CreateBlockers(interactions, zone.Collision);
                    zone.Collision.ZoneLineVolumes = World.MogHouseRooms.ZoneLineVolumes(zoneId, allInteractions);
                    zone.Collision.SubAreaVolumes = ZoneSubAreas.Select(allInteractions);
                }
            }

            // Phase 2b: World effects from zone-anchored Section 0x05 generators drawing a Section 0x1F / 0x2E mesh.
            // A generator whose particle never expires (max life span 0: sea surfaces, sunset glints on the water) keeps
            // one static effect mesh, drawn with its generator's color, alpha, blend, UV scroll and lighting, when it
            // auto-runs or a zone-load routine starts it.
            // A generator outside the weather directories whose particles have a finite life (shoreline surf, wave
            // crests) becomes a particle emitter simulated by ZoneParticleEmitter when it auto-runs, or when an ambient
            // Section 0x07 routine (one the client starts on zone load, EffectRoutine.StartsOnZoneLoad) or a routine it
            // starts runs it (e.g. Bibiki Bay's umi2/s000 rolls kwa1..kwa3 in). A generator only on-demand routines start
            // (Alzadaal's Runic Portal 1pa2 / 1pak, #210) gets an idle emitter that ZoneRoutinePlayer starts when a map
            // scheduler names its routine, never-expiring ones included (#225: the portals' idle and stage meshes g0b1 /
            // g0c1 / tw31-tw34 were static layers drawn from zone load; as idle emitters they appear with 1pa1 / s104 and
            // go with 1pak's 0x1E kills). Routines, generators and curves are matched by their full directory path
            // (#81: s_pa/effe/nami and s_pa/door/_030/nami hold generators of the same names).
            // Auto-running emitters in a weather directory (rain, snow, splashes, lightning bolts) run while their weather
            // is active, including camera-following and camera-anchored ones; the client starts the rest (lightning
            // strike routines, actor effects) itself.
            // With actorEffects (a model DAT, see ActorEffectLoader) every actor-attached generator becomes an emitter that
            // each actor runs for itself: auto-running ones idle, the rest wait for a routine played on the actor.
            // Generator semantics referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
            // ui/js/particle/runtime.js, ui/js/particle/system.js registerZoneEffects and ops/initializers.js, after xim).
            var ambientSpawns = BuildAmbientSpawns(zoneRoutines, routinesByPath, actorEffects);
            var onDemandSpawns = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (routineDir, onDemand) in onDemandRoutines)
            {
                foreach (var command in onDemand.Commands)
                {
                    foreach (string reference in command.Kind switch
                    {
                        Events.SceneCommandKind.SpawnGenerator => new[] { command.Reference },
                        Events.SceneCommandKind.ReplaceGenerator => new[] { command.Reference2 },
                        _ => Array.Empty<string>()
                    })
                    {
                        if (reference.Length == 0) continue;
                        if (!onDemandSpawns.TryGetValue(reference, out var dirs)) onDemandSpawns[reference] = dirs = new List<string>();
                        dirs.Add(routineDir);
                    }
                }
            }
            // Whether an on-demand routine in the generator's directory (or one below it, which resolves to it) starts it.
            bool StartedOnDemand(string genId, ParticleGeneratorDefinition gen)
            {
                if (!onDemandSpawns.TryGetValue(genId, out var dirs) || !generatorPaths.TryGetValue(gen, out string? genPath)) return false;
                foreach (string dir in dirs)
                {
                    if (string.Equals(dir, genPath, StringComparison.OrdinalIgnoreCase) ||
                        (dir.Length > genPath.Length && dir[genPath.Length] == '/' && dir.StartsWith(genPath, StringComparison.OrdinalIgnoreCase))) return true;
                }
                return false;
            }
            var layerDirectories = new Dictionary<WeatherSkyLayer, string?>(ReferenceEqualityComparer.Instance);
            // Generators other generators spawn as children (0x3C / 0x44 / 0x53 / 0x6A, expiration 0x01): a never-expiring
            // one among them is drawn by its parent's particles (the child pass below), not as a static layer (#225:
            // Alzadaal's stage meshes tw31-tw34, which the pillars tw21-tw24 leave behind when they expire, were both).
            var childGeneratorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (_, _, _, parentGen) in generatorPlacements)
            {
                foreach (string childId in ChildGeneratorIds(parentGen)) childGeneratorIds.Add(childId);
            }
            // The foot effects (#40): a zone's fses/fefs (dry) and fser/fefr (rain) roots, started where a foot lands on
            // their terrain. They ride no routine, so they are kept apart from the zone's effect layers.
            var footLayers = new List<WeatherSkyLayer>();
            var footDry = new Dictionary<int, WeatherSkyLayer>();
            var footWet = new Dictionary<int, WeatherSkyLayer>();
            var footLayerSet = new HashSet<WeatherSkyLayer>(ReferenceEqualityComparer.Instance);
            foreach (var (genId, genWeather, parentDir, gen) in generatorPlacements)
            {
                var setup = gen.Setup;
                if (setup == null) continue;
                bool isSprite = setup.LinkedDataType == ParticleLinkedDataType.SpriteSheet;
                bool isWeighted = setup.LinkedDataType == ParticleLinkedDataType.WeightedMesh;
                bool isDistortion = setup.LinkedDataType == ParticleLinkedDataType.Distortion;
                if (setup.LinkedDataType != ParticleLinkedDataType.StaticMesh && !isSprite && !isWeighted && !isDistortion) continue;
                if (skyGenerators.Contains(gen)) continue;
                // Heat haze (#603) is drawn where the zone places it; actor-attached distortions in zone DATs (every zone's
                // foot effect ai90) are not drawn. Which actor DATs' distortions load is decided in BuildEffectLayer.
                if (isDistortion && !actorEffects && gen.AttachType != ParticleAttachType.None) continue;
                if (!actorEffects && generatorPaths.TryGetValue(gen, out string? footPath) &&
                    Gordian.Core.Resources.Graphics.ZoneFootEffects.IsFootEffectDirectory(footPath, out bool footRain))
                {
                    int footTerrain = Gordian.Core.Resources.Graphics.ZoneFootEffects.TerrainOfRoot(genId);
                    if (footTerrain >= 0 && BuildEffectLayer(genId, genWeather, footPath, gen, isEmitter: true, null, 0, childOnly: false, sharedMeshes: true) is { } footLayer)
                    {
                        (footRain ? footWet : footDry).TryAdd(footTerrain, footLayer);
                        footLayers.Add(footLayer);
                        footLayerSet.Add(footLayer);
                        layerDirectories[footLayer] = footPath;
                    }
                    continue;
                }
                // In a zone DAT, a generator attached to an actor rides the entity its routine names (#232); one placed by
                // TargetActorSourceFacing is drawn where the zone puts it (IsZonePlaced, #121).
                bool actorAttached = !actorEffects && IsActorAttached(gen.AttachType);
                if (actorEffects ? gen.AttachType is ParticleAttachType.Sun or ParticleAttachType.Moon : !IsZonePlaced(gen.AttachType) && !actorAttached) continue;
                bool isWeather = !string.IsNullOrEmpty(genWeather);
                // Sprite-sheet and weighted-mesh particles always run through the emitter (billboarding, card selection and
                // morph weights are per particle); an actor's generators always do, so each actor runs its own instance.
                bool isEmitter = setup.MaxLifeSpan != 0 || isSprite || isWeighted || isDistortion || actorEffects || actorAttached;
                // Camera-following generators are weather emitters; the persistent ones are the sky layers above. A cutscene
                // scene DAT's (cameraEffects) are screen overlays the scene plays in front of the camera (Port Jeuno 324's blink).
                // The exception (#613): a finite-life one outside the weather directories that only an on-demand routine
                // starts is a screen overlay its map scheduler or event plays, as a scene file's are: Lower Delkfutt's
                // Tower's stage zone 540 `gass` -> `set1` starts `pwp2` / `pwp3`, camera-following `2fus` meshes that
                // reverse-subtract green from the view (retail's magenta grade from the white flash of event 36 on).
                bool onDemandOverlay = !isWeather && setup.MaxLifeSpan != 0 && !gen.AutoRun && StartedOnDemand(genId, gen);
                if (setup.FollowCamera && !cameraEffects && (!isWeather || setup.MaxLifeSpan == 0) && !onDemandOverlay) continue;

                // A non-auto-running generator only runs when a routine in its directory starts it: a looping ambient
                // routine (its schedule), or a short weather routine the client plays at random (lightning strikes).
                List<EffectRoutineSpawn>? schedule = null;
                int scheduleLoop = 0;
                generatorPaths.TryGetValue(gen, out string? genPath);
                genPath ??= string.Empty;
                string? ownerDoor = DoorIdOfPath(genPath);
                if (actorAttached)
                {
                    // Attached to an actor: a weather effect has none, and no zone-load schedule names one. It waits for
                    // an on-demand routine to name its actor or, auto-running under a door, rides that door.
                    if (isWeather || (gen.AutoRun ? ownerDoor == null : !StartedOnDemand(genId, gen))) continue;
                }
                // An actor's non-auto-running generators wait for the client to play one of its routines on the actor.
                else if (!gen.AutoRun && !actorEffects)
                {
                    bool sporadic = false;
                    foreach (var ambient in ambientSpawns)
                    {
                        if (!string.Equals(ambient.Directory, genPath, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(ambient.Weather, genWeather, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(ambient.Spawn.GeneratorId, genId, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ambient.Sporadic)
                        {
                            sporadic = true;
                            continue;
                        }
                        schedule ??= new List<EffectRoutineSpawn>();
                        schedule.Add(ambient.Spawn);
                        if (ambient.LoopFrames > 0) scheduleLoop = ambient.LoopFrames;
                    }
                    if (isEmitter)
                    {
                        if (schedule == null && !sporadic && (isWeather || !StartedOnDemand(genId, gen))) continue;
                    }
                    else if (schedule == null && !sporadic && !isWeather)
                    {
                        // A never-expiring generator only on-demand routines start waits for them as an idle emitter; one
                        // only a parent generator spawns is its child layer alone (#225).
                        if (StartedOnDemand(genId, gen)) isEmitter = true;
                        else if (childGeneratorIds.Contains(genId)) continue;
                    }
                }

                var effect = BuildEffectLayer(genId, genWeather, genPath, gen, isEmitter, schedule, scheduleLoop, childOnly: false, sharedMeshes: actorEffects);
                if (effect == null) continue;
                if (actorAttached)
                {
                    effect.IsActorAttached = true;
                    effect.AttachType = gen.AttachType;
                }
                effect.OwnerDoorId = ownerDoor;
                effect.IsEntranceOverlay = IsEntrancePath(genPath);
                effect.IsLightOverlay = !effect.IsParticleMesh && IsLightPath(genPath);
                effect.GeneratorPath = genPath;
                effect.OnVessel = IsVesselPath(genPath) || IsOnVessel(zone.Vessel, effect);
                zone.EffectLayers.Add(effect);
                layerDirectories[effect] = genPath;
                if (!actorEffects && !isWeather && effect.Emitter != null)
                {
                    zone.MapRoutines.AddGenerator(genPath, genId, effect.Emitter);
                }
            }

            // Point lights: a generator linked to a point light (0x47) lights only the placements that reference its slot
            // in the ZoneDef light table, which it finds by its own FourCC; one missing from the table is never created.
            // Binding referenced from xi-tools (docs/zone/format.md "Light table", src/xi/zone/xi_zonedef.py).
            var lightSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int slot = 0; slot < zone.PointLightIds.Count; slot++)
            {
                if (zone.PointLightIds[slot].Length > 0) lightSlots.TryAdd(zone.PointLightIds[slot], slot);
            }
            foreach (var (genId, genWeather, parentDir, gen) in generatorPlacements)
            {
                var setup = gen.Setup;
                if (setup == null || setup.LinkedDataType != ParticleLinkedDataType.PointLight ||
                    gen.AttachType != ParticleAttachType.None || !lightSlots.TryGetValue(genId, out int lightSlot)) continue;

                List<EffectRoutineSpawn>? schedule = null;
                int scheduleLoop = 0;
                generatorPaths.TryGetValue(gen, out string? lightPath);
                lightPath ??= string.Empty;
                if (!gen.AutoRun)
                {
                    foreach (var ambient in ambientSpawns)
                    {
                        if (!string.Equals(ambient.Directory, lightPath, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(ambient.Weather, genWeather, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(ambient.Spawn.GeneratorId, genId, StringComparison.OrdinalIgnoreCase)) continue;
                        schedule ??= new List<EffectRoutineSpawn>();
                        schedule.Add(ambient.Spawn);
                        if (ambient.LoopFrames > 0) scheduleLoop = ambient.LoopFrames;
                    }
                    if (schedule == null && (actorEffects || !string.IsNullOrEmpty(genWeather) || !StartedOnDemand(genId, gen))) continue;
                }

                Vector3 rawBase = setup.BasePosition;
                var light = new WeatherSkyLayer
                {
                    Name = genId,
                    DatId = genId,
                    WeatherId = genWeather,
                    IsWorldEffect = true,
                    AttachType = ParticleAttachType.None,
                    Position = new Vector3(-rawBase.X, -rawBase.Y, rawBase.Z),
                    FollowCamera = false,
                    PointLightSlot = lightSlot,
                    Emitter = new Gordian.Core.Resources.Graphics.ZoneEmitterTemplate(gen, ResolveEmitterCurves(gen, genWeather, lightPath, envData),
                        schedule, scheduleLoop, 0, childOnly: false, isWeather: !string.IsNullOrEmpty(genWeather))
                };
                ApplyGeneratorRenderState(light, gen, genWeather, envData, authoredOrder);
                if (!string.IsNullOrEmpty(genWeather)) light.WeatherIds.Add(genWeather);
                zone.EffectLayers.Add(light);
                layerDirectories[light] = lightPath;
                if (!actorEffects && string.IsNullOrEmpty(genWeather))
                {
                    zone.MapRoutines.AddGenerator(lightPath, genId, light.Emitter);
                }
            }

            // An actor's routines (e.g. the Home Point's `bind`) are played by name on the actor; each start resolves to the
            // emitter layer of the same generator in the routine's directory.
            if (actorEffects)
            {
                foreach (var (routinePath, routineWeather, routine) in zoneRoutines)
                {
                    var spawns = new List<Gordian.Core.Resources.Graphics.WeatherRoutineSpawn>();
                    foreach (var spawn in routine.Spawns)
                    {
                        var layer = zone.EffectLayers.FirstOrDefault(l =>
                            l.Emitter != null && string.Equals(l.Name, spawn.GeneratorId, StringComparison.OrdinalIgnoreCase) &&
                            layerDirectories.TryGetValue(l, out var dir) && string.Equals(dir, routinePath, StringComparison.OrdinalIgnoreCase));
                        if (layer != null) spawns.Add(new Gordian.Core.Resources.Graphics.WeatherRoutineSpawn(layer.Emitter!, spawn.StartFrame, spawn.Duration));
                    }
                    zone.ActorRoutines.Add(new Gordian.Core.Resources.Graphics.WeatherRoutineVariant(routine.DatId, routine.TotalFrames, spawns));
                }
            }

            // Short weather routines (lightning strikes) become groups the renderer plays one random routine at a time.
            var sporadicGroups = new Dictionary<(string Weather, string? Dir), Gordian.Core.Resources.Graphics.WeatherRoutineGroup>();
            foreach (var (routinePath, routineWeather, routine) in zoneRoutines)
            {
                if (actorEffects || routineWeather == null || !IsSporadicWeatherRoutine(routineWeather, routine)) continue;
                var spawns = new List<Gordian.Core.Resources.Graphics.WeatherRoutineSpawn>();
                foreach (var spawn in routine.Spawns)
                {
                    var layer = zone.EffectLayers.FirstOrDefault(l =>
                        l.Emitter != null && string.Equals(l.Name, spawn.GeneratorId, StringComparison.OrdinalIgnoreCase) &&
                        layerDirectories.TryGetValue(l, out var dir) && string.Equals(dir, routinePath, StringComparison.OrdinalIgnoreCase) &&
                        l.WeatherIds.Contains(routineWeather));
                    if (layer != null) spawns.Add(new Gordian.Core.Resources.Graphics.WeatherRoutineSpawn(layer.Emitter!, spawn.StartFrame, spawn.Duration));
                }
                if (spawns.Count == 0) continue;
                if (!sporadicGroups.TryGetValue((routineWeather, routinePath), out var group))
                {
                    group = new Gordian.Core.Resources.Graphics.WeatherRoutineGroup(routineWeather, routinePath);
                    sporadicGroups[(routineWeather, routinePath)] = group;
                    zone.WeatherRoutineGroups.Add(group);
                }
                group.Routines.Add(new Gordian.Core.Resources.Graphics.WeatherRoutineVariant(routine.DatId, routine.TotalFrames, spawns));
            }

            // Child generators (0x3C once at birth, 0x44 / 0x53 / 0x6A for the parent's life, expiration 0x01 on death):
            // each gets a child-only emitter layer that its parents spawn into, resolved from the parent's directory first.
            var childLayers = new Dictionary<ParticleGeneratorDefinition, WeatherSkyLayer>(ReferenceEqualityComparer.Instance);
            var pendingParents = new Queue<WeatherSkyLayer>(zone.EffectLayers.Concat(footLayers).Where(l => l.Emitter != null));
            while (pendingParents.Count > 0)
            {
                var parentLayer = pendingParents.Dequeue();
                var parentTemplate = parentLayer.Emitter!;
                layerDirectories.TryGetValue(parentLayer, out string? parentLayerDir);
                foreach (string childId in ChildGeneratorIds(parentTemplate.Definition))
                {
                    if (parentTemplate.Children.ContainsKey(childId)) continue;

                    (string Id, string? Weather, string? ParentDir, ParticleGeneratorDefinition Generator)? match = null;
                    foreach (var placement in generatorPlacements)
                    {
                        if (!string.Equals(placement.DatId, childId, StringComparison.OrdinalIgnoreCase)) continue;
                        bool sameDirectory = generatorPaths.TryGetValue(placement.Generator, out string? placementPath) &&
                                             string.Equals(placementPath, parentLayerDir, StringComparison.OrdinalIgnoreCase);
                        if (match == null || sameDirectory) match = placement;
                        if (sameDirectory) break;
                    }
                    if (match is not { } child) continue;

                    if (!childLayers.TryGetValue(child.Generator, out var childLayer))
                    {
                        generatorPaths.TryGetValue(child.Generator, out string? childPath);
                        var built = BuildEffectLayer(child.Id, child.Weather, childPath ?? string.Empty, child.Generator, isEmitter: true, null, 0, childOnly: true,
                            sharedMeshes: actorEffects || footLayerSet.Contains(parentLayer));
                        if (built == null) continue;
                        // A child takes its parent's place (xi-tools docs/fx/effect_system.md "Child generators"), so it
                        // rides the parent's actor.
                        built.IsActorAttached = parentLayer.IsActorAttached;
                        if (parentLayer.IsActorAttached) built.AttachType = parentLayer.AttachType;
                        built.OwnerDoorId = parentLayer.OwnerDoorId;
                        childLayer = built;
                        childLayers[child.Generator] = childLayer;
                        layerDirectories[childLayer] = childPath;
                        // A foot effect's children are foot effects too: they play only where a foot lands.
                        if (footLayerSet.Contains(parentLayer))
                        {
                            footLayers.Add(childLayer);
                            footLayerSet.Add(childLayer);
                        }
                        else zone.EffectLayers.Add(childLayer);
                        pendingParents.Enqueue(childLayer);
                    }
                    parentTemplate.Children[childId] = childLayer.Emitter!;
                }
            }

            if (footLayers.Count > 0)
            {
                // The textures the foot effects sample (sprite sheets from ROM/0/0 included), under the names the draw looks up.
                var footTextures = new Dictionary<string, DecodedTexture>(StringComparer.OrdinalIgnoreCase);
                if (outTextures != null)
                {
                    foreach (var layer in footLayers)
                    {
                        foreach (var group in layer.MeshGroups)
                        {
                            string name = group.TextureName.Trim();
                            if (name.Length > 0 && !footTextures.ContainsKey(name) &&
                                Gordian.Core.Resources.Graphics.ActorEffectLoader.FindTexture(outTextures, name) is { } texture) footTextures[name] = texture;
                        }
                    }
                }
                zone.FootEffects = new Gordian.Core.Resources.Graphics.ZoneFootEffects(
                    new Gordian.Core.Resources.Graphics.ActorEffectSet(footLayers, Array.Empty<Gordian.Core.Resources.Graphics.WeatherRoutineVariant>(), footTextures),
                    footDry, footWet);
            }

            WeatherSkyLayer? BuildEffectLayer(
                string genId,
                string? genWeather,
                string? parentDir,
                ParticleGeneratorDefinition gen,
                bool isEmitter,
                List<EffectRoutineSpawn>? schedule,
                int scheduleLoop,
                bool childOnly,
                bool sharedMeshes = false)
            {
                var setup = gen.Setup;
                if (setup == null) return null;
                bool isSprite = setup.LinkedDataType == ParticleLinkedDataType.SpriteSheet;
                bool isWeighted = setup.LinkedDataType == ParticleLinkedDataType.WeightedMesh;
                // A distortion draws a camera-facing unit quad over the scene behind it: a zone DAT's as heat haze (#603), an
                // action presentation's or scene file's (cameraEffects) as a shifted copy (#882). Model and worn-gear DATs'
                // are not loaded, nor the zones' actor-attached foot effects (ai90).
                bool isDistortion = setup.LinkedDataType == ParticleLinkedDataType.Distortion && (!actorEffects || cameraEffects);
                if (setup.LinkedDataType != ParticleLinkedDataType.StaticMesh && !isSprite && !isWeighted && !isDistortion) return null;

                string linkId = setup.LinkedDataId;
                if (string.IsNullOrWhiteSpace(linkId) || ZoneDefDecoder.IsSkyMesh(linkId)) return null;

                bool isParticleMesh = true;
                List<MeshGroup>? effectMeshes = null;
                WeightedMesh? weightedMesh = null;
                if (isDistortion)
                {
                    effectMeshes = [DistortionQuad(genId)];
                }
                else if (isSprite)
                {
                    effectMeshes = ResolveSpriteCards(linkId, genWeather, spriteSheets, sharedEffects, outTextures);
                    if (effectMeshes == null) return null;
                }
                else if (isWeighted)
                {
                    if (!string.IsNullOrEmpty(genWeather)) weightedMeshes.TryGetValue($"{genWeather}/{linkId}", out weightedMesh);
                    if (weightedMesh == null && !weightedMeshes.TryGetValue(linkId, out weightedMesh)) return null;
                    effectMeshes = [WeightedMeshGroup(weightedMesh)];
                }
                if (effectMeshes == null && !string.IsNullOrEmpty(genWeather)) particleMeshes.TryGetValue($"{genWeather}/{linkId}", out effectMeshes);
                if (effectMeshes == null) particleMeshes.TryGetValue(linkId, out effectMeshes);
                // A foot effect's mesh may live only in the shared effects DAT (ROM/0/0 syst/effe hit7, asi1, asi2), as may an
                // actor effect's (the chocobo dig's cho1 links hi16, #437).
                if (effectMeshes == null && sharedMeshes && sharedEffects != null && sharedEffects.ParticleMeshes.TryGetValue(linkId, out var sharedMeshGroups))
                {
                    effectMeshes = sharedMeshGroups;
                    if (outTextures != null)
                    {
                        foreach (var group in sharedMeshGroups)
                        {
                            if (sharedEffects.Textures.TryGetValue(group.TextureName, out var sharedTexture)) outTextures.TryAdd(group.TextureName, sharedTexture);
                        }
                    }
                }
                if (effectMeshes == null)
                {
                    isParticleMesh = false;
                    // An empty in-scope section (no triangles) ends the search: the generator draws nothing (#636).
                    effectMeshes = ZoneMeshTemplates.FindInScope(zoneMeshSections, generatorPaths.GetValueOrDefault(gen), linkId);
                    if (effectMeshes == null && !string.IsNullOrEmpty(genWeather)) zoneMeshSections.TryGetValue($"{genWeather}/{linkId}", out effectMeshes);
                    if (effectMeshes == null) zoneMeshSections.TryGetValue(linkId, out effectMeshes);
                }
                if (effectMeshes == null || effectMeshes.Count == 0) return null;

                Vector3 rawBase = setup.BasePosition;
                var effect = new WeatherSkyLayer
                {
                    Name = genId,
                    DatId = linkId,
                    WeatherId = genWeather,
                    IsWorldEffect = true,
                    AttachType = ParticleAttachType.None,
                    UVScroll = gen.UVScrollVelocity,
                    Position = new Vector3(-rawBase.X, -rawBase.Y, rawBase.Z),
                    Scale = gen.Scale,
                    TextureName = effectMeshes.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.TextureName))?.TextureName ?? string.Empty,
                    FollowCamera = setup.FollowCamera || setup.CameraAttachedBasePosition,
                    FogEnabled = setup.FogEnabled,
                    LightingEnabled = setup.LightingEnabled,
                    DepthWrite = setup.DepthMask,
                    IsParticleMesh = isParticleMesh || isSprite,
                    FadeNear = gen.FadeNear,
                    FadeFar = gen.FadeFar,
                    DistanceBand = gen.DistanceBand,
                    IsBlend = true,
                    NoCull = true
                };
                ApplyGeneratorRenderState(effect, gen, genWeather, envData, authoredOrder);
                if (!string.IsNullOrEmpty(genWeather)) effect.WeatherIds.Add(genWeather);
                if (isSprite) effect.IsSpriteSheet = true;
                // An actor effect's heat-haze mesh (setup render-state bit 0x0010) refracts in its own shape (#731). That
                // covers every actorEffects read: actions, models and worn gear, and cutscene scene-effect files (Port
                // Jeuno's blink cards in 51402, checked against retail in game, #769). Zone generators keep their path.
                if (isDistortion || (actorEffects && setup.HazeEffect))
                {
                    effect.IsDistortion = true;
                    effect.HazeOffset = HazeOffsetOf(gen);
                    effect.IsShiftedCopy = isDistortion && actorEffects;
                }
                effect.WeightedMesh = weightedMesh;
                if (isEmitter || isSprite)
                {
                    effect.Emitter = new Gordian.Core.Resources.Graphics.ZoneEmitterTemplate(gen, ResolveEmitterCurves(gen, genWeather, parentDir, envData),
                        schedule, scheduleLoop, isSprite ? effectMeshes.Count : 0, childOnly, isWeather: !string.IsNullOrEmpty(genWeather));
                    // Point lists: paths (0x54 names one at +16) and spawn points (0x4E / 0x4F name one at +4, xi-model-viewer
                    // FixedPointPositionVarianceSetup).
                    Vector3[]? FindPointList(string listId) => ResolvePointList(listId, parentDir, pointLists, sharedMeshes ? sharedEffects : null);
                    foreach (var op in gen.Initializers)
                    {
                        if (op.OpCode == 0x54 && op.Args.Length >= 5 && FourCcOf(op.Args[4]) is { Length: > 0 } pathId &&
                            FindPointList(pathId) is { } path)
                        {
                            effect.Emitter.PointLists[op.Allocation] = path;
                        }
                        else if (op.OpCode is 0x4E or 0x4F && op.Args.Length >= 2 && FourCcOf(op.Args[1]) is { Length: > 0 } spawnId &&
                                 FindPointList(spawnId) is { Length: > 0 } spawnPoints)
                        {
                            effect.Emitter.SpawnPoints = spawnPoints;
                        }
                    }
                    // Section 1 op 0x17: the emission count over the day (the birds' wabi, the fireflies' time).
                    if (gen.EmissionClockKeyFrameId.Length > 0)
                    {
                        effect.Emitter.EmissionClockCurve = ResolveCurve(gen.EmissionClockKeyFrameId, genWeather, parentDir, envData);
                    }
                }
                AddDisplayMeshGroups(effect, effectMeshes, string.Empty);
                return effect;
            }

            // A placement whose BlockID names a Section 0x05 generator is drawn by that generator, not by the placement
            // pass (xi-tools docs/zone/format.md, "Generator-bound objects"). Where the generator became an effect layer,
            // drop the static copy: Bibiki Bay's cave mouth (`yama_3c_ent`, generator `ent1`) is an alpha-blended fog
            // gradient, and a second, opaque copy z-fought with the tunnel mesh it overlays.
            if (generatorBoundGroups.Count > 0)
            {
                var drawnByEffect = new HashSet<MeshGroup>(ReferenceEqualityComparer.Instance);
                foreach (var layer in zone.EffectLayers)
                {
                    if (layer.GeneratorId != null && generatorBoundGroups.TryGetValue(layer.GeneratorId, out var bound))
                    {
                        foreach (var group in bound) drawnByEffect.Add(group);
                    }
                }
                if (drawnByEffect.Count > 0) zone.MeshGroups.RemoveAll(drawnByEffect.Contains);
            }

            // Fallback: If no placements were instantiated (e.g. non-world DAT or unit test without 0x1C). Not for a cutscene
            // stage zone: one with nothing placed draws nothing of its own (#459: stage zone 542, Lower Delkfutt's Tower
            // event 37, holds only the small sky pieces 3cors / 5cors / shp1, which stood as a dark block in mid-sea; the sea
            // is the scene file's).
            if (placedCount == 0 && raw0x2ESubmeshes.Count > 0 && !(zoneId >= EventStageZoneFirst && zoneId <= EventStageZoneLast))
            {
                for (int i = 0; i < raw0x2ESubmeshes.Count; i++)
                {
                    var raw = raw0x2ESubmeshes[i];
                    var convVerts = new MeshVertex[raw.Vertices.Length];
                    Vector3 minB = new(float.MaxValue);
                    Vector3 maxB = new(float.MinValue);
                    for (int v = 0; v < raw.Vertices.Length; v++)
                    {
                        var sv = raw.Vertices[v];
                        var dp = new Vector3(-sv.Position.X, -sv.Position.Y, sv.Position.Z);
                        var dn = new Vector3(-sv.Normal.X, -sv.Normal.Y, sv.Normal.Z);
                        minB = Vector3.Min(minB, dp);
                        maxB = Vector3.Max(maxB, dp);
                        convVerts[v] = new MeshVertex(dp, dn, sv.TexCoord, sv.ColorRgba);
                    }
                    zone.MeshGroups.Add(new MeshGroup
                    {
                        Name = raw.Name,
                        TextureName = raw.TextureName,
                        Vertices = convVerts,
                        Indices = raw.Indices,
                        MinBounds = minB,
                        MaxBounds = maxB,
                        IsBlend = raw.IsBlend,
                        NoCull = raw.NoCull,
                        IsFoliage = raw.IsFoliage,
                        IsWater = raw.IsWater
                    });
                }
            }

            BuildMipChains(containerTextures, raw0x2ESubmeshes, zone);

            // A weather directory with only world effects (Pashhow's wind) is still the zone's own for that weather (#1024).
            foreach (var effect in zone.EffectLayers)
            {
                foreach (var effectWeather in effect.WeatherIds) envData.AddEffectWeather(effectWeather);
            }

            GordianLog.Debug(LogCategories.Res, $"ParseZoneContainer(zone={zoneId}): {headers.Count} sections, {texCount} textures, {meshSectionCount} ZoneMesh(0x2E) sections, {zone.Placements.Count} placements → {zone.MeshGroups.Count} submeshes (placed={placedCount}). keysProvided={!table1.IsEmpty && !table2.IsEmpty}");

            return zone;
        }

        /// <summary>
        /// Attempts to scan FFXiMain.dll within the game directory
        /// to locate the two 256-byte substitution decryption key tables.
        /// </summary>
        public static bool TryExtractKeyTables(
            string gameDirectory,
            out byte[] table1,
            out byte[] table2)
        {
            table1 = Array.Empty<byte>();
            table2 = Array.Empty<byte>();

            if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            {
                return false;
            }

            string[] candidateDlls =
            {
                Path.Combine(gameDirectory, "FFXiMain.dll"),
            };

            foreach (var dllPath in candidateDlls)
            {
                if (!File.Exists(dllPath)) continue;

                try
                {
                    byte[] dllBytes = File.ReadAllBytes(dllPath);
                    if (TryExtractFromDllBytes(dllBytes, out table1, out table2))
                    {
                        GordianLog.Info(LogCategories.Res, $"Extracted zone decryption key tables from {Path.GetFileName(dllPath)}");
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Res, $"Could not read {dllPath} for key table extraction: {ex.Message}");
                }
            }

            return false;
        }

        /// <summary>
        /// Scans binary DLL memory bytes for Table1Sig and Table2Sig signatures.
        /// </summary>
        public static bool TryExtractFromDllBytes(
            ReadOnlySpan<byte> dllBytes,
            out byte[] table1,
            out byte[] table2)
        {
            table1 = Array.Empty<byte>();
            table2 = Array.Empty<byte>();

            const int scanStart = 0x30000;
            const int tableSize = 256;

            int idx1 = FindSignature(dllBytes, ZoneMeshDecoder.Table1Sig, scanStart);
            if (idx1 < 0) idx1 = FindSignature(dllBytes, ZoneMeshDecoder.Table1Sig, 0);

            int idx2 = FindSignature(dllBytes, ZoneMeshDecoder.Table2Sig, scanStart);
            if (idx2 < 0) idx2 = FindSignature(dllBytes, ZoneMeshDecoder.Table2Sig, 0);

            if (idx1 < 0 || idx2 < 0 || idx1 + tableSize > dllBytes.Length || idx2 + tableSize > dllBytes.Length)
            {
                return false;
            }

            table1 = dllBytes.Slice(idx1, tableSize).ToArray();
            table2 = dllBytes.Slice(idx2, tableSize).ToArray();
            return true;
        }

        private static int FindSignature(ReadOnlySpan<byte> data, ReadOnlySpan<byte> sig, int startOffset)
        {
            if (data.Length < sig.Length) return -1;
            int start = Math.Clamp(startOffset, 0, data.Length - sig.Length);

            for (int i = start; i <= data.Length - sig.Length; i++)
            {
                if (data.Slice(i, sig.Length).SequenceEqual(sig))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// Resolves a generator's Section 2 keyframe links to Section 0x19 curves by allocation slot, preferring curves
        /// declared in the generator's own directory (its full path, #81), then each parent directory's, then its weather
        /// directory, then any.
        /// </summary>
        private static Dictionary<ushort, KeyFrameCurve> ResolveEmitterCurves(ParticleGeneratorDefinition gen, string? genWeather, string? directoryPath, ZoneEnvironmentData envData)
        {
            var curves = new Dictionary<ushort, KeyFrameCurve>();
            foreach (var (slot, link) in gen.KeyFrameLinks)
            {
                if (ResolveCurve(link.CurveId, genWeather, directoryPath, envData) is { } curve) curves[slot] = curve;
            }
            return curves;
        }

        /// <summary>A curve as a generator in <paramref name="directoryPath"/> sees it: its directory and parents, its weather, then anywhere.</summary>
        private static KeyFrameCurve? ResolveCurve(string curveId, string? genWeather, string? directoryPath, ZoneEnvironmentData envData)
        {
            KeyFrameCurve? curve = null;
            string dir = directoryPath ?? string.Empty;
            while (curve == null && dir.Length > 0)
            {
                envData.KeyFrameCurves.TryGetValue(DirectoryCurveKey(dir, curveId), out curve);
                int slash = dir.LastIndexOf('/');
                dir = slash < 0 ? string.Empty : dir.Substring(0, slash);
            }
            if (curve == null && !string.IsNullOrEmpty(genWeather)) envData.KeyFrameCurves.TryGetValue($"{genWeather}/{curveId}", out curve);
            if (curve == null) envData.KeyFrameCurves.TryGetValue(curveId, out curve);
            return curve;
        }

        /// <summary>The key of a curve by its full directory path (<see cref="DirectoryPath"/>) and id.</summary>
        private static string DirectoryCurveKey(string directory, string curveId) => $"dir:{directory}/{curveId}";

        /// <summary>
        /// Routines in a weather directory shorter than this, without an op 0x52 timer, play one at a time at random
        /// (lightning strikes, 0-480 frames: 57 of the 164 short weather routines, 27 of them <c>kmi1</c>); longer ones are
        /// ambient loops (birds, butterflies, fireflies, 1890-9000 frames). A survey of all zone DATs separates the two
        /// cleanly; the client's own selection logic is not documented in any reference. A routine with op 0x52 (107 of
        /// the short ones, 125 of the long ones) plays by its own timer instead (#81, <see cref="RoutineReplayTimer"/>).
        /// </summary>
        private const int SporadicRoutineMaxFrames = 1000;

        private static bool IsSporadicWeatherRoutine(string? weather, EffectRoutine routine) =>
            !string.IsNullOrEmpty(weather) && routine.TotalFrames < SporadicRoutineMaxFrames && !routine.HasTimedReplay;

        /// <summary>
        /// One generator start an ambient routine schedules: the generator's directory (its full path) and weather, the
        /// start within the routine's cycle, the cycle length (0 = once, or a timed replay: <see cref="EffectRoutineSpawn.Timer"/>),
        /// and whether it belongs to a short weather routine the client plays at random (<see cref="IsSporadicWeatherRoutine"/>).
        /// </summary>
        internal readonly record struct AmbientSpawn(string? Directory, string? Weather, EffectRoutineSpawn Spawn, int LoopFrames, bool Sporadic);

        /// <summary>
        /// The replay timer of a routine with op 0x52: its windows, with an interval of the routine's own length where a
        /// command carries none, seeded by the routine's path so every emitter it starts replays together.
        /// </summary>
        private static RoutineReplayTimer CreateReplayTimer(string path, EffectRoutine routine)
        {
            var windows = new List<TimedReplayWindow>(routine.TimedReplays.Count);
            int ownLengthMs = Math.Max(1, (int)(routine.TotalFrames * 1000L / 60));
            foreach (var window in routine.TimedReplays)
            {
                windows.Add(window.MaxIntervalMs > 0 ? window : window with { MaxIntervalMs = ownLengthMs, MinIntervalMs = ownLengthMs });
            }
            return new RoutineReplayTimer(windows, StringComparer.OrdinalIgnoreCase.GetHashCode(path + "/" + routine.DatId));
        }

        /// <summary>Deepest chain of routines starting routines followed into an ambient schedule.</summary>
        private const int MaxRoutineChainDepth = 8;

        /// <summary>Most repeats of an op 0x73 child unrolled into one cycle of its ambient routine.</summary>
        private const int MaxChildRepeats = 256;

        /// <summary>
        /// The generator starts the client runs by itself (#210). Weather routines play under their weather as before (the
        /// long ones loop, the short ones without a timer are played at random). Outside the weather directories only the
        /// routines that start on zone load (<see cref="EffectRoutine.StartsOnZoneLoad"/>: op 0x01 in the third list, or
        /// op 0x52) run, together with the routines they start (op 0x03 once at its frame, op 0x73 repeating at the
        /// child's length until the root's length ends), resolved in the routine's directory and then its parents. A
        /// routine with the third-list loop runs at its own length; a routine of 0 frames runs once; a routine with op
        /// 0x52 (in a weather directory or not) replays on its timer inside its Vana'diel clock windows (#81,
        /// <see cref="RoutineReplayTimer"/>, carried on each start as <see cref="EffectRoutineSpawn.Timer"/>). Every
        /// other routine waits for a trigger (<c>ZoneRoutinePlayer</c>). Directories are
        /// full paths (<see cref="DirectoryPath"/>). With <paramref name="actorEffects"/> (a model DAT) every routine is
        /// listed as before; actors play their routines by name.
        /// </summary>
        internal static List<AmbientSpawn> BuildAmbientSpawns(
            List<(string Path, string? Weather, EffectRoutine Routine)> zoneRoutines,
            Dictionary<string, Dictionary<string, EffectRoutine>> routinesByPath,
            bool actorEffects)
        {
            var spawns = new List<AmbientSpawn>();
            foreach (var (routinePath, routineWeather, routine) in zoneRoutines)
            {
                if (actorEffects)
                {
                    foreach (var spawn in routine.Spawns) spawns.Add(new AmbientSpawn(routinePath, routineWeather, spawn, routine.TotalFrames, false));
                }
                else if (!string.IsNullOrEmpty(routineWeather))
                {
                    if (routine.HasTimedReplay)
                    {
                        var chain = new HashSet<EffectRoutine>(ReferenceEqualityComparer.Instance);
                        Expand(routine, routinePath, routineWeather, 0, 0, routine.TotalFrames, CreateReplayTimer(routinePath, routine), 0, chain);
                        continue;
                    }
                    bool sporadic = IsSporadicWeatherRoutine(routineWeather, routine);
                    foreach (var spawn in routine.Spawns) spawns.Add(new AmbientSpawn(routinePath, routineWeather, spawn, routine.TotalFrames, sporadic));
                }
            }
            if (actorEffects) return spawns;

            // Roots: every routine outside the weather directories that the client starts on zone load, with or without
            // spawns of its own (Windurst's kaza/tim1 only starts wkg1).
            foreach (var (path, routines) in routinesByPath)
            {
                foreach (var routine in routines.Values)
                {
                    if (!routine.StartsOnZoneLoad || IsWeatherPath(path)) continue;
                    var chain = new HashSet<EffectRoutine>(ReferenceEqualityComparer.Instance);
                    var timer = routine.HasTimedReplay ? CreateReplayTimer(path, routine) : null;
                    Expand(routine, path, null, 0, timer == null ? routine.TotalFrames : 0, routine.TotalFrames, timer, 0, chain);
                }
            }
            return spawns;

            // offset: the routine's start within the root's cycle; loop: the cycle length (0 = once or timed); span: the
            // root's length, which bounds the repeats of op 0x73 children.
            void Expand(EffectRoutine routine, string path, string? weather, int offset, int loop, int span, RoutineReplayTimer? timer, int depth, HashSet<EffectRoutine> chain)
            {
                if (depth > MaxRoutineChainDepth || !chain.Add(routine)) return;
                foreach (var spawn in routine.Spawns)
                {
                    spawns.Add(new AmbientSpawn(path, weather, spawn with { StartFrame = offset + spawn.StartFrame, Timer = timer }, loop, false));
                }
                foreach (var start in routine.Starts)
                {
                    if (!TryResolve(path, start.RoutineId, out string childPath, out var child)) continue;
                    int at = offset + start.StartFrame;
                    if (!start.Repeats || child.TotalFrames <= 0 || span <= 0)
                    {
                        Expand(child, childPath, weather, at, loop, span, timer, depth + 1, chain);
                        continue;
                    }
                    for (int k = 0; k < MaxChildRepeats && at + k * child.TotalFrames < span; k++)
                    {
                        Expand(child, childPath, weather, at + k * child.TotalFrames, loop, span, timer, depth + 1, chain);
                    }
                }
                chain.Remove(routine);
            }

            bool TryResolve(string path, string id, out string foundPath, out EffectRoutine found)
            {
                string dir = path;
                while (true)
                {
                    if (routinesByPath.TryGetValue(dir, out var inDir) && inDir.TryGetValue(id, out found!))
                    {
                        foundPath = dir;
                        return true;
                    }
                    int slash = dir.LastIndexOf('/');
                    if (slash < 0) break;
                    dir = dir.Substring(0, slash);
                }
                foundPath = string.Empty;
                found = null!;
                return false;
            }
        }

        private static string? LastSegment(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            int slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        private static bool IsWeatherPath(string path)
        {
            foreach (string dir in path.Split('/'))
            {
                if (WeatherDirectoryNames.Contains(dir)) return true;
            }
            return false;
        }

        /// <summary>
        /// DatIds of the child generators a generator's particles spawn: Section 2 opcodes 0x3C (once at birth) and
        /// 0x44 / 0x53 / 0x6A (for the particle's life), and Section 4 expiration handler 0x01 (on death).
        /// </summary>
        private static IEnumerable<string> ChildGeneratorIds(ParticleGeneratorDefinition gen)
        {
            foreach (var op in gen.Initializers)
            {
                if (op.OpCode is 0x3C or 0x44 or 0x53 or 0x6A)
                {
                    string id = op.Id(1);
                    if (id.Length > 0) yield return id;
                }
            }
            foreach (var op in gen.ExpirationOpcodes)
            {
                if (op.OpCode != 0x01) continue;
                string id = op.Id(1);
                if (id.Length > 0) yield return id;
            }
        }

        /// <summary>
        /// Resolves a Section 0x21 sprite sheet (weather directory, zone, then the shared ROM/0/0.DAT effects) into one
        /// raw-space triangle-list mesh per card, registering a shared sheet's texture with the zone's textures.
        /// </summary>
        private static List<MeshGroup>? ResolveSpriteCards(
            string linkId,
            string? genWeather,
            Dictionary<string, SpriteSheetMesh> spriteSheets,
            SharedEffectResources? sharedEffects,
            Dictionary<string, DecodedTexture>? outTextures)
        {
            SpriteSheetMesh? sheet = null;
            if (!string.IsNullOrEmpty(genWeather)) spriteSheets.TryGetValue($"{genWeather}/{linkId}", out sheet);
            if (sheet == null) spriteSheets.TryGetValue(linkId, out sheet);
            if (sheet == null && sharedEffects != null && sharedEffects.SpriteSheets.TryGetValue(linkId, out sheet) &&
                outTextures != null && sharedEffects.Textures.TryGetValue(sheet.TextureName, out var sharedTexture))
            {
                outTextures.TryAdd(sheet.TextureName, sharedTexture);
            }
            if (sheet == null || sheet.IsLensFlare || sheet.Cards.Count == 0) return null;

            var cards = new List<MeshGroup>(sheet.Cards.Count);
            for (int c = 0; c < sheet.Cards.Count; c++)
            {
                var card = sheet.Cards[c];
                var indices = new int[card.Length];
                for (int v = 0; v < card.Length; v++) indices[v] = v;
                cards.Add(new MeshGroup
                {
                    Name = $"{linkId}#{c}",
                    TextureName = sheet.TextureName,
                    Vertices = card,
                    Indices = indices,
                    IsBlend = true,
                    NoCull = true
                });
            }
            return cards;
        }

        /// <summary>
        /// A weighted mesh's first morph target as a raw-space triangle list: the layer's upload template (texture,
        /// vertex count), which each particle draw overwrites with its own blend.
        /// </summary>
        private static MeshGroup WeightedMeshGroup(WeightedMesh mesh)
        {
            var vertices = new MeshVertex[mesh.VertexCount];
            var indices = new int[mesh.VertexCount];
            for (int v = 0; v < vertices.Length; v++)
            {
                vertices[v] = new MeshVertex(mesh.Positions[0][mesh.PositionIndices[v]], mesh.Normals[0][mesh.NormalIndices[v]],
                    mesh.TexCoords[v], mesh.Colors[v]);
                indices[v] = v;
            }
            return new MeshGroup
            {
                Name = mesh.Name,
                TextureName = mesh.TextureName,
                Vertices = vertices,
                Indices = indices,
                IsBlend = true,
                NoCull = true
            };
        }

        public static bool IsWaterGenerator(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            return n.StartsWith("umi") || n.StartsWith("shi") || n.StartsWith("sea") ||
                   n.StartsWith("water") || n.StartsWith("ocean") || n.StartsWith("lowsea") ||
                   n.StartsWith("suimen") || n.StartsWith("huw") ||
                   n.StartsWith("ka") || n.StartsWith("kb") || n.StartsWith("hum") ||
                   n.StartsWith("hna") || n.StartsWith("mizu");
        }
    }
}

// src/Gordian.Core/Resources/Models/ZoneGeometry.cs
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Gordian.Core.Resources.Models
{
    /// <summary>
    /// Represents a single vertex in a decoded FFXI 3D mesh.
    /// </summary>
    public readonly record struct MeshVertex(
        Vector3 Position,
        Vector3 Normal,
        Vector2 TexCoord,
        uint ColorRgba
    );

    /// <summary>
    /// Represents a distinct submesh/batch within a zone or entity 3D model.
    /// </summary>
    public sealed class MeshGroup
    {
        public string Name { get; set; } = string.Empty;
        public string TextureName { get; set; } = string.Empty;
        public MeshVertex[] Vertices { get; set; } = Array.Empty<MeshVertex>();
        public int[] Indices { get; set; } = Array.Empty<int>();
        public Vector3 MinBounds { get; set; }
        public Vector3 MaxBounds { get; set; }
        public bool IsBlend { get; set; }
        public bool NoCull { get; set; }
        public bool IsFoliage { get; set; }
        public bool IsWater { get; set; }
        public Vector2 UVScroll { get; set; } = Vector2.Zero;

        /// <summary>Whether the renderer alpha-tests the group (the cutout pass): foliage, or a mesh named <c>_...</c>.</summary>
        public bool IsAlphaTested => IsFoliage || Name.StartsWith('_');

        /// <summary>Whether the group is drawn in the opaque pass, whose shader ignores the texture's alpha (#758).</summary>
        public bool DrawsOpaque => !IsBlend && !IsAlphaTested;

        /// <summary>
        /// Per-vertex wind offsets (#606), parallel to <see cref="Vertices"/>; null for a submesh that does not sway. A
        /// Section 0x2E mesh whose config word has bit 1 set (the 48-byte "vertex-blend" layout) stores a second vector per
        /// vertex, and the client draws the vertex at <c>position + windFactor * offset</c>, the factor one value shared by
        /// every mesh (xi-tools docs/zone/format.md; xi-model-viewer ui/js/renderer.js; its curve: <c>ZoneWind</c>). Trees,
        /// grass and webs carry it. In the same space as <see cref="Vertices"/> (a direction: placed by the rotation and
        /// scale only).
        /// </summary>
        public Vector3[]? WindDeltas { get; set; }

        /// <summary>
        /// The placement's sub-environment link (e.g. <c>ev01</c> for a cave interior); empty for the main environment.
        /// </summary>
        public string EnvironmentId { get; set; } = string.Empty;

        /// <summary>
        /// Zero-based indices into <see cref="ZoneGeometry.PointLightIds"/> of the (at most four) point lights that shine
        /// on this placement; empty when none do.
        /// </summary>
        public int[] PointLightSlots { get; set; } = Array.Empty<int>();

        /// <summary>
        /// The sub-area (building interior) whose closed exterior this placement is (<see cref="ZonePlacement.FileIdLink"/>):
        /// hidden while that interior is shown (#68); 0 for everything else.
        /// </summary>
        public int SubAreaLink { get; set; }

        /// <summary>
        /// How the placement this submesh belongs to is culled (#70): its culling-table record, origin, own draw distance
        /// and level-of-detail slots. <see cref="PlacementVisibility.Always"/> for anything not placed by the ZoneDef.
        /// </summary>
        public PlacementVisibility Visibility { get; set; } = PlacementVisibility.Always;

        private int _releasedVertexCount;
        private int _releasedIndexCount;

        /// <summary>
        /// True once <see cref="ReleaseRenderData"/> has run (#576): <see cref="Vertices"/> and <see cref="Indices"/> are
        /// empty, the GPU holds the mesh, and CPU ray queries read <see cref="RayPositions"/> / <see cref="RayIndices"/>.
        /// </summary>
        public bool IsRenderDataReleased { get; private set; }

        /// <summary>
        /// The vertex positions kept for CPU ray queries after <see cref="ReleaseRenderData"/> (sun occlusion and floor
        /// tests, <c>ZoneRaycaster</c>); null while <see cref="Vertices"/> is held, or when the group is not ray-tested.
        /// </summary>
        public Vector3[]? RayPositions { get; private set; }

        /// <summary>The triangle list over <see cref="RayPositions"/> (16-bit, as the GPU index buffer); null with it.</summary>
        public ushort[]? RayIndices { get; private set; }

        /// <summary>The vertex count, also after <see cref="ReleaseRenderData"/>.</summary>
        public int VertexCount => IsRenderDataReleased ? _releasedVertexCount : Vertices.Length;

        public int TriangleCount => (IsRenderDataReleased ? _releasedIndexCount : Indices.Length) / 3;

        /// <summary>
        /// Drops the vertex and index arrays once the GPU holds a copy (#576), keeping the counts and, when
        /// <paramref name="keepRayMesh"/>, the positions and 16-bit indices a CPU ray query needs (a third of the size).
        /// Nothing can upload the group again afterwards; the zone is read from its DAT anew instead.
        /// </summary>
        public void ReleaseRenderData(bool keepRayMesh)
        {
            if (IsRenderDataReleased) return;
            var vertices = Vertices;
            var indices = Indices;
            _releasedVertexCount = vertices.Length;
            _releasedIndexCount = indices.Length;
            if (keepRayMesh && vertices.Length > 0 && indices.Length > 0 && vertices.Length <= ushort.MaxValue + 1)
            {
                var positions = new Vector3[vertices.Length];
                for (int i = 0; i < vertices.Length; i++) positions[i] = vertices[i].Position;
                var rayIndices = new ushort[indices.Length];
                for (int i = 0; i < indices.Length; i++) rayIndices[i] = (ushort)indices[i];
                RayPositions = positions;
                RayIndices = rayIndices;
            }
            Vertices = Array.Empty<MeshVertex>();
            Indices = Array.Empty<int>();
            WindDeltas = null;
            IsRenderDataReleased = true;
        }

        public override string ToString() => $"SubMesh [{Name}] Tex: '{TextureName}' (Verts: {VertexCount}, Tris: {TriangleCount})";
    }

    /// <summary>
    /// The level-of-detail slots a placed submesh draws in (xi-tools docs/zone/lod-draw-distance.md "InitializeMeshLOD").
    /// </summary>
    [Flags]
    public enum LodSlots : byte
    {
        None = 0,
        High = 1,
        Mid = 2,
        Low = 4,
        All = High | Mid | Low
    }

    /// <summary>
    /// How one placed submesh is culled (#70), from its ZoneDef record: the record index the culling tables list, the
    /// placement origin the distances are measured to (display space), its own draw distance (0 = the environment's),
    /// the level-of-detail slots it serves and the slot thresholds.
    /// </summary>
    /// <param name="Record">ZoneDef record index; -1 for geometry no culling table can hide.</param>
    /// <param name="Origin">The placement's position in display space (-x, -y, z).</param>
    /// <param name="OwnDrawDistance">Record +0x40 when record +0x46 bit 0 is set, else 0 (the global draw distance applies).</param>
    /// <param name="Slots">The detail slots this submesh's variant fills.</param>
    /// <param name="LodNear">Record +0x38.</param>
    /// <param name="LodMid">Record +0x3C.</param>
    public readonly record struct PlacementVisibility(
        int Record,
        Vector3 Origin,
        float OwnDrawDistance,
        LodSlots Slots,
        float LodNear,
        float LodMid)
    {
        /// <summary>Never culled by table, distance or detail level (frustum culling still applies).</summary>
        public static readonly PlacementVisibility Always = new(-1, Vector3.Zero, 0.0f, LodSlots.All, 0.0f, 0.0f) { IsUnplaced = true };

        /// <summary>True for geometry that is not a ZoneDef placement: no distance or detail selection applies to it.</summary>
        public bool IsUnplaced { get; init; }
    }

    /// <summary>
    /// Represents an individual world placement entry decoded from Section 0x1C (ZoneDef).
    /// </summary>
    /// <param name="EnvironmentId">Sub-environment link at record +0x4C (e.g. <c>ev01</c>); empty for the main environment.</param>
    /// <param name="PointLightSlots">Zero-based light-table indices from the four 1-based references at record +0x54.</param>
    /// <param name="BlockId">Record +0x34 FourCC: empty for a static object; one starting <c>_</c>/<c>@</c> marks a part of
    /// an animated multi-part object (a door or an elevator) moved by the client.</param>
    /// <param name="FileIdLink">Record +0x50: the sub-area (building interior) this placement stands in for, hidden while
    /// that interior is shown; 0 for none (xi-tools docs/zone/subareas.md, #68).</param>
    /// <param name="NoPointLights">Record +0x46 bit 0: the placement takes no point lights although it references some
    /// (inferred from retail captures, #428 round 1; see docs/rendering/lighting.md).</param>
    /// <param name="InteriorLightsOnly">Record +0x46 bit 1: the placement takes point lights only in a building interior's
    /// DAT, never in a zone's (inferred from retail captures, #428 round 3; see docs/rendering/lighting.md).</param>
    /// <param name="RecordIndex">The record's index in the ZoneDef, the index the culling tables list; -1 when unknown.</param>
    /// <param name="LodNear">Record +0x38: within this distance (yalms, camera eye to placement origin) the high-detail
    /// <c>_h</c> variant draws.</param>
    /// <param name="LodMid">Record +0x3C: within this distance the mid-detail <c>_m</c> variant draws, beyond it <c>_l</c>.</param>
    /// <param name="HasOwnDrawDistance">Record +0x46 bit 0: the placement is culled at its own <see cref="DrawDistance"/>
    /// instead of the environment's (the "LoD-enabled" mode of xi-tools docs/zone/lod-draw-distance.md; the bit is
    /// *inferred* from the data, #70).</param>
    /// <param name="CullingTable">Record +0x48 resolved to a <see cref="Graphics.ZoneCullingTables"/> index (the table of
    /// the floor this placement is part of); -1 for none.</param>
    public readonly record struct ZonePlacement(
        string MeshId,
        Vector3 Position,
        Vector3 Rotation,
        Vector3 Scale,
        float DrawDistance,
        string EnvironmentId = "",
        int[]? PointLightSlots = null,
        string BlockId = "",
        int FileIdLink = 0,
        bool NoPointLights = false,
        bool InteriorLightsOnly = false,
        int RecordIndex = -1,
        float LodNear = 0.0f,
        float LodMid = 0.0f,
        bool HasOwnDrawDistance = false,
        int CullingTable = -1
    )
    {
        /// <summary>
        /// True for a part of an elevator or other moving platform (BlockID starting <c>@</c>).
        /// </summary>
        public bool IsMovingPlatformPart => BlockId.Length > 0 && BlockId[0] == '@';

        /// <summary>
        /// True for a leaf of a zone door (BlockID starting <c>_</c>, the door's Section 0x36 id).
        /// </summary>
        public bool IsDoorPart => BlockId.Length > 0 && BlockId[0] == '_';

        /// <summary>
        /// True for a placement drawn by the Section 0x05 generator its BlockID names (any FourCC not starting with
        /// <c>_</c> (doors) or <c>@</c> (elevators)); see xi-tools docs/zone/format.md, "Generator-bound objects".
        /// </summary>
        public bool IsGeneratorBound => BlockId.Length > 0 && BlockId[0] != '@' && BlockId[0] != '_';

        /// <summary>
        /// True for a placement no culling table hides: any BlockID takes the record out of the client's quad-tree pass
        /// (RenderType 0), the pass the tables gate. Door leaves and lift parts are drawn by their door or lift, the rest
        /// by their generator. Referenced from xi-tools (https://github.com/vekien/xi-tools, docs/zone/format.md, record
        /// <c>+0x34</c> "BlockID"). The tables do not list many door leaves (#751): Northern San d'Oria's street table
        /// leaves out the embassy doors, and Western Adoulin's tables list none of its 32 leaves.
        /// </summary>
        public bool IgnoresCullingTables => BlockId.Length > 0;
    }

    /// <summary>
    /// One leaf of a zone door: a placement with the door's BlockID and its submeshes (world space, authored pose).
    /// <see cref="Part"/> is the leaf's index in the door's routines: the placements of a door in ZoneDef order. Most
    /// two-leaf doors use the same mesh twice (1,098 of 1,146 in the retail zones), so the order is the only link
    /// (*inference*, to confirm in-game by which way the leaves swing).
    /// </summary>
    public sealed record DoorLeaf(int Part, ZonePlacement Placement, List<MeshGroup> Submeshes);

    /// <summary>
    /// A zone door's routines: <c>open</c> / <c>clos</c> animate it, <c>into</c> / <c>intc</c> are its poses at load
    /// (open / closed). Any of them may be missing.
    /// </summary>
    public sealed class ZoneDoorRoutines
    {
        public Graphics.DoorRoutine? Open { get; set; }
        public Graphics.DoorRoutine? Close { get; set; }
        public Graphics.DoorRoutine? InitOpen { get; set; }
        public Graphics.DoorRoutine? InitClose { get; set; }

        /// <summary>Stores a routine by its section name; false for names that are not door routines.</summary>
        public bool Set(string name, Graphics.DoorRoutine routine)
        {
            switch (name)
            {
                case "open": Open = routine; return true;
                case "clos": Close = routine; return true;
                case "into": InitOpen = routine; return true;
                case "intc": InitClose = routine; return true;
                default: return false;
            }
        }
    }

    /// <summary>
    /// A ship zone's vessel: a second ZoneDef under the zone's <c>mode/ship</c> directory with its own meshes and collision,
    /// in the vessel's frame (the frame the server places the passengers in: Phanauet Channel spawns them at (0, -2, -1)
    /// on the barge, LandSandBoat scripts/zones/Phanauet_Channel/Zone.lua). The zone's main ZoneDef is the scenery the
    /// vessel travels through, along the <c>mode/c000</c>-<c>c003</c> Routes (Section 0x06): each key's eye is the
    /// vessel's place in scenery coordinates, its look-at the next place. Found in the retail DATs (2026-10-20, #403):
    /// the ship zones 1, 3, 46, 47, 58-60, 220, 221 and 223-228 are the only files of the install with two ZoneDefs.
    /// **Beyond xi-tools / xi-model-viewer**, which read one ZoneDef per zone.
    /// </summary>
    public sealed class ZoneVessel
    {
        /// <summary>The vessel's submeshes in its own frame, display space (-X, -Y, Z) like the zone's.</summary>
        public List<MeshGroup> MeshGroups { get; } = new();

        /// <summary>The vessel ZoneDef's collision block (the deck); null when it has none.</summary>
        public World.Collision.ZoneCollisionMesh? Collision { get; set; }

        /// <summary>
        /// A voyage zone's vessel doors (its <c>_</c> placements), in the passengers' frame; they are also in the zone's
        /// <see cref="ZoneGeometry.DoorLeaves"/>, where the renderer draws them without the scenery transform.
        /// </summary>
        public Dictionary<string, List<DoorLeaf>> DoorLeaves { get; } = new(StringComparer.Ordinal);

        /// <summary>The scenery Routes the vessel follows (<c>mode/cNNN</c>), in file order; empty at a dock zone.</summary>
        public List<Events.CameraRoute> Routes { get; } = new();

        /// <summary>A voyage zone: the vessel stays put and the scenery moves past along <see cref="Routes"/>.</summary>
        public bool IsVoyage => Routes.Count > 0;
    }

    /// <summary>
    /// Represents a complete zone terrain model composed of multiple submeshes.
    /// </summary>
    public sealed class ZoneGeometry
    {
        public int ZoneId { get; set; }

        /// <summary>
        /// The DAT label the zone was parsed from (<see cref="Graphics.DecodedTexture.FileLabel"/>), the prefix of its own
        /// textures' <see cref="Graphics.DecodedTexture.Source"/>; empty when unknown.
        /// </summary>
        public string DatSource { get; init; } = string.Empty;

        /// <summary>
        /// True once <see cref="ReleaseRenderData"/> has run (#576): the GPU holds the meshes and textures, and this copy
        /// cannot be uploaded again (the zone is read from its DAT anew instead).
        /// </summary>
        public bool IsRenderDataReleased { get; private set; }

        /// <summary>
        /// Frees what only the GPU upload needed once the zone is resident (#576): the vertex and index arrays of the zone's
        /// meshes, moving platforms, doors and vessel, and the pixels of the zone's own textures (those whose source is this
        /// zone's DAT; shared effect textures stay). Kept: everything the per-frame runtime reads (placements, collision,
        /// routines, generator layers, environment) and, when <paramref name="keepRayMesh"/>, the positions of opaque zone
        /// meshes for CPU ray queries. A ship drawn at a dock zone and a building interior have their own shared GPU copies
        /// (the App's <c>ZoneModelCache</c>, #585): a ship model reads its vessel from its own copy of the ship zone when this
        /// one is released, and an interior is released through this method too (without the ray mesh, as nothing ray-tests it).
        /// </summary>
        public void ReleaseRenderData(IReadOnlyDictionary<string, Graphics.DecodedTexture>? textures, bool keepRayMesh = true)
        {
            if (IsRenderDataReleased) return;
            IsRenderDataReleased = true;

            foreach (var group in MeshGroups) group.ReleaseRenderData(keepRayMesh: keepRayMesh && !group.IsWater && !group.IsBlend);
            foreach (var parts in MovingPlatformGroups.Values)
            {
                foreach (var group in parts) group.ReleaseRenderData(keepRayMesh: false);
            }
            foreach (var leaves in DoorLeaves.Values)
            {
                foreach (var leaf in leaves)
                {
                    foreach (var group in leaf.Submeshes) group.ReleaseRenderData(keepRayMesh: false);
                }
            }
            if (Vessel != null)
            {
                foreach (var group in Vessel.MeshGroups) group.ReleaseRenderData(keepRayMesh: false);
            }

            if (textures == null || DatSource.Length == 0) return;
            string ownPrefix = DatSource + "@";
            foreach (var texture in textures.Values)
            {
                if (texture != null && texture.Source.StartsWith(ownPrefix, StringComparison.Ordinal)) texture.ReleasePixels();
            }
        }

        public List<MeshGroup> MeshGroups { get; } = new();
        public List<ZonePlacement> Placements { get; } = new();

        /// <summary>
        /// The ZoneDef light table: the point-light generator FourCC in each slot (empty for an unused slot).
        /// </summary>
        public List<string> PointLightIds { get; } = new();

        public List<Graphics.WeatherSkyLayer> WeatherSkyLayers { get; } = new();

        /// <summary>
        /// World-space zone effects driven by Section 0x05 generators (sea surfaces and similar persistent effect meshes).
        /// </summary>
        public List<Graphics.WeatherSkyLayer> EffectLayers { get; } = new();
        public Graphics.ZoneEnvironmentData? EnvironmentData { get; set; }

        /// <summary>
        /// Mesh groups of moving platforms (elevators), keyed by their BlockID FourCC, in world space at their authored
        /// pose. They are drawn offset by the platform's live height instead of with the static scenery.
        /// </summary>
        public Dictionary<string, List<MeshGroup>> MovingPlatformGroups { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The leaves of the zone's doors (placements whose BlockID starts with <c>_</c>), keyed by door id, in world space
        /// at their authored pose. They are drawn with their door's live pose instead of with the static scenery.
        /// </summary>
        public Dictionary<string, List<DoorLeaf>> DoorLeaves { get; } = new(StringComparer.Ordinal);

        /// <summary>The routines of the zone's doors (<c>&lt;zone code&gt;/door/&lt;door id&gt;/</c>), keyed by door id.</summary>
        public Dictionary<string, ZoneDoorRoutines> DoorRoutines { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The directory of each door that carries effect routines (<c>d_at/door/_20t</c>), keyed by door id: the door's
        /// <c>open</c> / <c>clos</c> / <c>into</c> / <c>intc</c> there play through <see cref="MapRoutines"/> on the door
        /// entity when its leaves move (#227).
        /// </summary>
        public Dictionary<string, string> DoorDirectories { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// The zone's player-collision mesh from the ZoneDef collision block; null when the zone has none. In a voyage zone
        /// (<see cref="Vessel"/> with scenery routes) it is the vessel's collision: the player walks the deck.
        /// </summary>
        public World.Collision.ZoneCollisionMesh? Collision { get; set; }

        /// <summary>
        /// The ZoneDef culling tables (#70): the collision floor under the camera picks one, and only the placements it
        /// lists draw. Null when the zone has none (everything draws).
        /// </summary>
        public Graphics.ZoneCullingTables? CullingTables { get; set; }

        /// <summary>
        /// The vessel of a ship zone or of a zone whose DAT carries one (the second ZoneDef, under a <c>ship</c>
        /// directory: Phanauet Channel's barge <c>s_ju/mode/ship/ship</c>, the Manaclipper's <c>s_pa/mode/ship/ship</c>);
        /// null for every other zone.
        /// </summary>
        public ZoneVessel? Vessel { get; set; }

        /// <summary>
        /// Short weather routines (lightning strikes) grouped by directory, played one random routine at a time.
        /// </summary>
        public List<Gordian.Core.Resources.Graphics.WeatherRoutineGroup> WeatherRoutineGroups { get; } = new();

        /// <summary>
        /// The zone's routines outside the weather directories with the emitters they start, which the client plays when a
        /// trigger names them (S2C 0x039 map schedulers, <c>ZoneRoutinePlayer</c>). Door
        /// directories' routines are in it by path only (<see cref="DoorDirectories"/>): a map scheduler's name never
        /// starts a door's <c>open</c>.
        /// </summary>
        public Gordian.Core.Resources.Graphics.ZoneRoutineLibrary MapRoutines { get; } = new();

        /// <summary>
        /// For an actor's effect DAT (<c>actorEffects</c> parse), its Section 0x07 routines by name, each with the effect
        /// layers it starts; the client plays them on the actor (e.g. the Home Point's <c>bind</c>).
        /// </summary>
        public List<Gordian.Core.Resources.Graphics.WeatherRoutineVariant> ActorRoutines { get; } = new();

        /// <summary>
        /// The zone's foot effects (#40): the <c>fses/fefs</c> and <c>fser/fefr</c> generators started where a foot lands,
        /// by terrain. Null when the zone has none (or for an actor's effect DAT).
        /// </summary>
        public Gordian.Core.Resources.Graphics.ZoneFootEffects? FootEffects { get; set; }

        public int TotalVertices
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < MeshGroups.Count; i++) sum += MeshGroups[i].VertexCount;
                return sum;
            }
        }

        public int TotalTriangles
        {
            get
            {
                int sum = 0;
                for (int i = 0; i < MeshGroups.Count; i++) sum += MeshGroups[i].TriangleCount;
                return sum;
            }
        }

        public override string ToString() => $"ZoneGeometry [ID: {ZoneId}] ({MeshGroups.Count} meshes, {TotalTriangles} tris)";
    }
}

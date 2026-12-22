// src/Gordian.Core/Resources/Graphics/ZoneDefDecoder.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Clean-room binary decoder for FFXI Section 0x1C ZoneDef (Object Placement) tables.
    /// Decrypts keyed XOR stream, unmasks object names, extracts world transforms (TRS),
    /// and instantiates 0x2E mesh templates into the 3D game world.
    /// Protocol and binary chunk layout referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer)
    /// and xi-tools (xi/zone/xi_export.py).
    /// </summary>
    public static class ZoneDefDecoder
    {
        public const int StrideModern = 0x64; // 100 bytes (retail standard)
        public const int StrideProto = 0x54;  // 84 bytes (pre-production / prototype)

        /// <summary>
        /// Decrypts a Section 0x1C ZoneDef data payload in place using Table 1.
        /// </summary>
        /// <param name="payload">Section 0x1C payload data (excluding the 16-byte chunk header).</param>
        /// <param name="table1">256-byte primary substitution table extracted from FFXiMain.dll.</param>
        /// <returns>Number of placement nodes contained in the table.</returns>
        public static int DecryptZoneObjects(Span<byte> payload, ReadOnlySpan<byte> table1)
        {
            if (payload.Length < 8 || table1.Length < 256) return 0;

            uint meta0 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            uint meta4 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));

            byte mode = (byte)((meta0 >> 24) & 0xFF);
            int nodeCount = (int)(meta4 & 0x00FFFFFF);

            if (mode > 0x1A)
            {
                int decodeLength = (int)(meta0 & 0x00FFFFFF);
                byte keySeed = (byte)((meta4 >> 24) & 0xFF);
                long key = table1[keySeed ^ 0xFF];
                long counter = 0;
                int consumed = 0;
                int p = 8;
                int sectionEnd = payload.Length;

                if (p + decodeLength > sectionEnd)
                {
                    decodeLength = Math.Max(0, sectionEnd - p);
                }

                while (consumed < decodeLength)
                {
                    int xorLength = (int)(((key >> 4) & 7) + 16);
                    bool applyMask = (key & 1) != 0;
                    bool hasRemaining = consumed + xorLength < decodeLength;

                    if (applyMask && hasRemaining)
                    {
                        for (int k = 0; k < xorLength && (p + k) < sectionEnd; k++)
                        {
                            payload[p + k] ^= 0xFF;
                        }
                    }

                    p += xorLength;
                    counter++;
                    key += counter;
                    consumed += xorLength;
                }
            }

            // A ZoneDef of mode 0x1A or below is not encrypted at all, its names included (xi-tools src/xi/zone/xi_decrypt.py
            // decrypt_zone_objects). Port Jeuno's shop interior (file 569, mode 0x1A) had its names "unmasked" into garbage
            // and its records read at the prototype stride, which threw parts kilometres out as flat brown walls (#68 round 1).
            if (mode <= 0x1A) return nodeCount;

            // Names are still XOR-masked here; detection must unmask them or '_' (0x0A masked) reads as a control byte.
            int stride = DetectObjectStride(payload, nodeCount, namesMasked: true);

            // Name unmasking: XOR 0x55 across each object's 16-byte name
            int namePos = 0x20;
            for (int i = 0; i < nodeCount; i++)
            {
                int baseOffset = namePos + (i * stride);
                if (baseOffset + 16 > payload.Length) break;

                for (int j = 0; j < 16; j++)
                {
                    payload[baseOffset + j] ^= 0x55;
                }
            }

            return nodeCount;
        }

        /// <summary>
        /// Detects whether the placement table uses modern 100-byte (0x64) or prototype 84-byte (0x54) records.
        /// </summary>
        /// <param name="namesMasked">True when object names still carry their 0x55 XOR mask.</param>
        public static int DetectObjectStride(ReadOnlySpan<byte> payload, int nodeCount, bool namesMasked = false)
        {
            byte mask = namesMasked ? (byte)0x55 : (byte)0;
            if (nodeCount < 2) return StrideModern;

            int limit = Math.Min(nodeCount, 32);
            int score54 = 0;
            int score64 = 0;

            for (int i = 0; i < limit; i++)
            {
                if (IsPrintableName(payload, 0x20 + (i * StrideProto), mask)) score54++;
                if (IsPrintableName(payload, 0x20 + (i * StrideModern), mask)) score64++;
            }

            if (score64 > score54 + 2) return StrideModern;
            if (score54 > score64 + 2) return StrideProto;

            return StrideModern;
        }

        private static bool IsPrintableName(ReadOnlySpan<byte> payload, int offset, byte mask)
        {
            if (offset + 16 > payload.Length) return false;
            int printable = 0;
            for (int i = 0; i < 16; i++)
            {
                byte c = (byte)(payload[offset + i] ^ mask);
                if (c == 0) break;
                if (c < 0x20 || c > 0x7E) return false;
                printable++;
            }
            return printable >= 2;
        }

        /// <summary>
        /// Parses decrypted Section 0x1C payload into structured ZonePlacement records.
        /// </summary>
        public static List<ZonePlacement> ParseZonePlacements(ReadOnlySpan<byte> payload, int nodeCount)
        {
            var placements = new List<ZonePlacement>(nodeCount);
            if (payload.Length < 0x20 || nodeCount <= 0) return placements;

            int stride = DetectObjectStride(payload, nodeCount);
            int namePos = 0x20;
            var cullingTables = stride >= StrideModern ? ZoneCullingTables.Parse(payload) : null;

            for (int i = 0; i < nodeCount; i++)
            {
                int b = namePos + (i * stride);
                if (b + 0x34 > payload.Length) break;

                string meshId = ReadCString(payload.Slice(b, 16));
                if (string.IsNullOrEmpty(meshId)) continue;

                float px = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x10, 4));
                float py = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x14, 4));
                float pz = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x18, 4));

                // Filter deleted/hidden instances (FFXI hides deleted objects at y ≈ -100,000)
                if (py <= -90000.0f || float.IsNaN(px) || float.IsNaN(py) || float.IsNaN(pz) ||
                    float.IsInfinity(px) || float.IsInfinity(py) || float.IsInfinity(pz))
                {
                    continue;
                }

                float rx = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x1C, 4));
                float ry = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x20, 4));
                float rz = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x24, 4));

                float sx = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x28, 4));
                float sy = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x2C, 4));
                float sz = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x30, 4));

                float drawDist = 0.0f;
                if (stride >= StrideModern && b + 0x44 <= payload.Length)
                {
                    drawDist = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x40, 4));
                }

                // 1.0 is the authoring sentinel for "collision only proxy, never rendered"
                if (MathF.Abs(drawDist - 1.0f) < 0.001f)
                {
                    continue;
                }

                string blockId = b + 0x38 <= payload.Length ? ReadCString(payload.Slice(b + 0x34, 4)) : string.Empty;
                string environmentId = string.Empty;
                int[] lightSlots = Array.Empty<int>();
                int fileIdLink = 0;
                bool noPointLights = false;
                bool interiorLightsOnly = false;
                float lodNear = 0.0f, lodMid = 0.0f;
                bool ownDrawDistance = false;
                int cullingTable = -1;
                if (stride >= StrideModern && b + 0x64 <= payload.Length)
                {
                    // Detail thresholds and the "LoD-enabled" cull mode (xi-tools docs/zone/format.md, record table, and
                    // docs/zone/lod-draw-distance.md). Which flag bit is that mode is an inference from the data (#70): with
                    // +0x46 bit 0 clear the +0x40 distance is 1000 (or 0) in nearly every record, with it set it is a real
                    // 10-400 yalms (Lower Jeuno 492 of 704, West Ronfaure 7,426 of 8,177).
                    lodNear = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x38, 4));
                    lodMid = BinaryPrimitives.ReadSingleLittleEndian(payload.Slice(b + 0x3C, 4));
                    ownDrawDistance = (payload[b + 0x46] & 0x01) != 0;
                    cullingTable = cullingTables?.TableAt(BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(b + 0x48, 4))) ?? -1;
                    noPointLights = (payload[b + 0x46] & 0x01) != 0;
                    interiorLightsOnly = (payload[b + 0x46] & 0x02) != 0;
                    environmentId = ReadCString(payload.Slice(b + 0x4C, 4));
                    fileIdLink = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(b + 0x50, 4));
                    lightSlots = ReadLightReferences(payload.Slice(b + 0x54, 16));
                }

                placements.Add(new ZonePlacement(
                    meshId,
                    new Vector3(px, py, pz),
                    new Vector3(rx, ry, rz),
                    new Vector3(sx, sy, sz),
                    drawDist,
                    environmentId,
                    lightSlots,
                    blockId,
                    fileIdLink,
                    noPointLights,
                    interiorLightsOnly,
                    i,
                    lodNear,
                    lodMid,
                    ownDrawDistance,
                    cullingTable
                ));
            }

            return placements;
        }

        /// <summary>
        /// Converts a record's four 1-based light-table references (0 = none) to zero-based slots.
        /// </summary>
        private static int[] ReadLightReferences(ReadOnlySpan<byte> refs)
        {
            int count = 0;
            Span<int> slots = stackalloc int[4];
            for (int i = 0; i < 4; i++)
            {
                uint reference = BinaryPrimitives.ReadUInt32LittleEndian(refs.Slice(i * 4, 4));
                if (reference is > 0 and <= LightTableEntries) slots[count++] = (int)reference - 1;
            }
            return count == 0 ? Array.Empty<int>() : slots.Slice(0, count).ToArray();
        }

        /// <summary>
        /// Number of entries in the ZoneDef point-light table (the client's fixed light pool).
        /// </summary>
        public const int LightTableEntries = 256;

        private const int LightTableEntrySize = 0x4C;

        /// <summary>
        /// Reads the decrypted ZoneDef point-light table: the table sits at the payload offset stored at header +0x18 and
        /// runs to the collision block (header +0x08) or the payload end, 256 entries of 0x4C bytes at most, each naming
        /// a point-light generator by its FourCC at +0 (all-zero for an unused slot). A point-light generator lights
        /// nothing unless its FourCC has a slot here and placements reference that slot.
        /// Table layout referenced from xi-tools (docs/zone/format.md "Light table", src/xi/zone/xi_zonedef.py).
        /// </summary>
        public static List<string> ParsePointLightTable(ReadOnlySpan<byte> payload)
        {
            var ids = new List<string>();
            if (payload.Length < 0x20) return ids;
            int tableOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0x18, 4));
            if (tableOffset <= 0 || tableOffset >= payload.Length) return ids;
            int collisionOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0x08, 4));
            int end = collisionOffset > tableOffset ? Math.Min(collisionOffset, payload.Length) : payload.Length;
            int count = Math.Min(LightTableEntries, (end - tableOffset) / LightTableEntrySize);
            for (int i = 0; i < count; i++)
            {
                ids.Add(ReadCString(payload.Slice(tableOffset + i * LightTableEntrySize, 4)));
            }
            return ids;
        }

        /// <summary>
        /// Creates a TRS transformation matrix matching FFXI's column-major T * Rz * Ry * Rx * S convention.
        /// </summary>
        public static Matrix4x4 CreateTrsMatrix(Vector3 pos, Vector3 rot, Vector3 scale)
        {
            float rx = rot.X, ry = rot.Y, rz = rot.Z;
            float sx = scale.X, sy = scale.Y, sz = scale.Z;
            float sinx = MathF.Sin(rx), siny = MathF.Sin(ry), sinz = MathF.Sin(rz);
            float cosx = MathF.Cos(rx), cosy = MathF.Cos(ry), cosz = MathF.Cos(rz);

            return new Matrix4x4(
                (cosy * cosz) * sx,
                (cosy * sinz) * sx,
                -siny * sx,
                0f,

                (sinx * siny * cosz - cosx * sinz) * sy,
                (sinx * siny * sinz + cosx * cosz) * sy,
                (sinx * cosy) * sy,
                0f,

                (cosx * siny * cosz + sinx * sinz) * sz,
                (cosx * siny * sinz - sinx * cosz) * sz,
                (cosx * cosy) * sz,
                0f,

                pos.X,
                pos.Y,
                pos.Z,
                1f
            );
        }

        /// <summary>
        /// Instantiates a template submesh into world space using the placement's TRS transform.
        /// </summary>
        public static MeshGroup InstantiateSubmesh(MeshGroup template, in Matrix4x4 transform, string placementName)
        {
            var srcVerts = template.Vertices;
            var dstVerts = new MeshVertex[srcVerts.Length];
            var srcWind = template.WindDeltas;
            Vector3[]? dstWind = srcWind != null && srcWind.Length == srcVerts.Length ? new Vector3[srcVerts.Length] : null;

            Vector3 minBounds = new(float.MaxValue);
            Vector3 maxBounds = new(float.MinValue);

            for (int v = 0; v < srcVerts.Length; v++)
            {
                var sv = srcVerts[v];
                var worldPos = Vector3.Transform(sv.Position, transform);
                var worldNormal = Vector3.Normalize(Vector3.TransformNormal(sv.Normal, transform));

                if (float.IsNaN(worldNormal.X) || float.IsNaN(worldNormal.Y) || float.IsNaN(worldNormal.Z))
                {
                    worldNormal = sv.Normal;
                }

                // Retail FFXI level editor toDisplay transform: (-x, -y, z).
                // Mapped into canonical +Y-up display space (180° rotation about Z).
                var displayPos = new Vector3(-worldPos.X, -worldPos.Y, worldPos.Z);
                var displayNormal = new Vector3(-worldNormal.X, -worldNormal.Y, worldNormal.Z);

                minBounds = Vector3.Min(minBounds, displayPos);
                maxBounds = Vector3.Max(maxBounds, displayPos);

                dstVerts[v] = new MeshVertex(displayPos, displayNormal, sv.TexCoord, sv.ColorRgba);

                if (dstWind != null)
                {
                    // The wind offset is a direction: rotated and scaled with the placement, not moved, then taken to
                    // display space like the normal.
                    var worldWind = Vector3.TransformNormal(srcWind![v], transform);
                    dstWind[v] = new Vector3(-worldWind.X, -worldWind.Y, worldWind.Z);
                }
            }

            int[] indices = new int[template.Indices.Length];
            Array.Copy(template.Indices, indices, template.Indices.Length);

            // A mirrored placement (negative scale determinant) reverses the triangles' winding; swap it back so the
            // face the normals point out of stays the front face (the client flips its cull test for these,
            // PositionedMeshBlock.ClockwiseCulling, per xi-tools docs/zone/lod-draw-distance.md).
            if (IsMirrored(transform))
            {
                for (int t = 0; t + 2 < indices.Length; t += 3) (indices[t + 1], indices[t + 2]) = (indices[t + 2], indices[t + 1]);
            }

            return new MeshGroup
            {
                Name = $"{template.Name}_{placementName}",
                TextureName = template.TextureName,
                Vertices = dstVerts,
                Indices = indices,
                MinBounds = minBounds,
                MaxBounds = maxBounds,
                IsBlend = template.IsBlend,
                NoCull = template.NoCull,
                WindDeltas = dstWind,
                IsFoliage = template.IsFoliage || template.Name.StartsWith("_") || placementName.StartsWith("_"),
                IsWater = template.IsBlend &&
                          (template.IsWater || IsWaterMesh(template.Name, template.TextureName) || IsWaterMesh(placementName, template.TextureName))
            };
        }

        /// <summary>
        /// Whether a Section 0x2E submesh is drawn as a translucent water surface: it must carry the 0x8000 blend flag and
        /// have a water name (<see cref="IsWaterMesh"/>). The client picks a zone submesh's render state from the flag
        /// word and the mesh name's first byte only (0x8000 blend, a leading <c>_</c> alpha test, otherwise opaque); a
        /// submesh without the blend flag is opaque whatever its texture is called, so a name can never make it
        /// translucent (#251: Fort Ghelsba's palisade logs use the bark textures <c>kawa</c> / <c>kawa_hos</c>, which the
        /// river hint <c>kawa</c> matched). Render state referenced from xi-tools (docs/zone/format.md, docs/zone/export.md
        /// "Clipped floors and walls") and xi-model-viewer (ui/js/zoneModel.js, after xim GLDrawer.drawXim).
        /// </summary>
        public static bool IsWaterSurface(bool isBlend, string meshName, string textureName) =>
            isBlend && IsWaterMesh(meshName, textureName);

        private static readonly string[] SkyPrefixes =
        {
            "sun", "moon", "star", "clod", "cld", "cloud", "suny", "sora", "dust", "fogd", "fog", "haze", "mist", "ykum"
        };

        /// <summary>
        /// Checks whether a mesh or texture name represents an ocean, sea, river, or water surface.
        /// Protocol specification and naming conventions referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// <para>
        /// GordianXI's own hint, not the client's (#251, #255); it only picks the water pass for blended (0x8000) submeshes.
        /// A survey of every blended placed submesh in zones 0-299 (2026-10-18) found the texture hints <c>quf</c> and
        /// <c>kawa</c> catching no water at all: 3,058 Qufim Island decals (<c>quf_f1</c>, <c>quf_wll1</c>, <c>quf_frs1</c>...,
        /// zones 41, 126, 127) and Fort Ghelsba's bark (<c>kawa_hos</c>, zone 141). They and <c>shir</c> (castle walls,
        /// <c>shiro</c>; no blended match) are gone. What still matches is water: <c>water</c>/<c>muzu</c> (186, 234, 295),
        /// <c>suimen</c> (79), <c>namiuchi</c> (250), and the sea overlays <c>em_umi01</c> (223-226) and <c>sea_00</c>
        /// (46, 47, 51, 52, 58, 59, 79).
        /// </para>
        /// </summary>
        public static bool IsWaterMesh(string meshName, string textureName)
        {
            string n = (meshName ?? string.Empty).ToLowerInvariant();
            string t = (textureName ?? string.Empty).ToLowerInvariant();

            if (n == "lowsea" || n == "2lowsea" || n == "lowcol" || n == "suimen" || n == "tamadai")
                return true;
            if (n.StartsWith("sea") || n.StartsWith("water") || n.StartsWith("ocean") || n.Contains("suimen") || n.EndsWith("sea"))
                return true;
            if (n.StartsWith("umw") || n.StartsWith("uma") || n.StartsWith("umb") || n.StartsWith("umn") || n.StartsWith("ucks"))
                return true;
            if (t.Contains("water") || t.Contains("sea") || t.Contains("suimen") || t.Contains("river") ||
                t.Contains("umi") || t.Contains("umw") || t.Contains("nami") || t.Contains("kiwa"))
                return true;

            return false;
        }

        /// <summary>
        /// Checks whether a mesh name represents dynamic weather/sky geometry that should not be baked into static world terrain.
        /// Derived from xi-model-viewer (https://github.com/vekien/xi-model-viewer) and xi-tools (https://github.com/vekien/xi-tools).
        /// </summary>
        public static bool IsSkyMesh(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            if (n.StartsWith("suna")) return false; // Wall texture (sunakabe), not sky

            for (int i = 0; i < SkyPrefixes.Length; i++)
            {
                if (n.StartsWith(SkyPrefixes[i])) return true;
            }
            return false;
        }

        /// <summary>
        /// Checks whether a mesh name represents a celestial body (Sun, Moon, Stars, celestial sphere, halo).
        /// Note that 'suny_*' represents sunshine cloud layers, not celestial bodies.
        /// Protocol specification referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// </summary>
        public static bool IsCelestialMesh(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            if (n.StartsWith("suny") || n.StartsWith("suna")) return false;
            return n.StartsWith("sun") || n.StartsWith("moon") || n.StartsWith("star") || n.Contains("sphere") || n.StartsWith("kasa");
        }


        private static string Norm(string s) => s.Replace(" ", "").Replace("_", "").ToLowerInvariant();

        /// <summary>
        /// Resolves a placement meshId to the best matching template mesh group list.
        /// Handles LOD detail suffixes (_h, _m, _l), exact names, aliases, and names that differ only in spaces and underscores.
        /// Clean-room implementation referencing xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// </summary>
        public static List<MeshGroup>? ResolveTemplate(
            string meshId,
            IReadOnlyDictionary<string, List<MeshGroup>> templates)
        {
            if (string.IsNullOrEmpty(meshId)) return null;

            // 1. LOD suffix resolution: prefer highest detail variant (_h, _m, _l)
            if (meshId.Length >= 2 && (meshId.EndsWith("_l", StringComparison.OrdinalIgnoreCase) ||
                                       meshId.EndsWith("_m", StringComparison.OrdinalIgnoreCase) ||
                                       meshId.EndsWith("_h", StringComparison.OrdinalIgnoreCase)))
            {
                string baseName = meshId.Substring(0, meshId.Length - 2);
                if (templates.TryGetValue(baseName + "_h", out var hList)) return hList;
                if (templates.TryGetValue(baseName + "_m", out var mList)) return mList;
                if (templates.TryGetValue(baseName + "_l", out var lList)) return lList;
            }

            // 2. Direct exact match
            if (templates.TryGetValue(meshId, out var directList)) return directList;

            // 3. Try appending detail suffix _h, _m, _l
            if (templates.TryGetValue(meshId + "_h", out var hList2)) return hList2;
            if (templates.TryGetValue(meshId + "_m", out var mList2)) return mList2;
            if (templates.TryGetValue(meshId + "_l", out var lList2)) return lList2;

            // 4. Normalized exact match (ignoring spaces and underscores)
            string want = Norm(meshId);
            if (want.Length < 2) return null;

            foreach (var (key, list) in templates)
            {
                if (Norm(key) == want) return list;
            }

            // No match by a name's ending. A placement whose mesh the DAT lacks draws nothing in the client: those are collision
            // only, named after the mesh they back with id_, hit_, col_, atari_ ("hit") or x in front (about 5,900 submeshes over
            // every retail zone, 2026-12-20). Matched by ending they drew that mesh a second time, and Ro'Maeve's id_door_mask
            // drew an unrelated untextured box through the moon doors (#1447).
            return null;
        }

        /// <summary>
        /// Resolves a placement's level-of-detail variants: for a mesh id ending <c>_h</c>, <c>_m</c> or <c>_l</c> the
        /// three variants of its base name, each with the detail slots it fills. A missing variant falls back as the
        /// client's <c>InitializeMeshLOD</c> does: a single variant fills every slot; with <c>_h</c> and <c>_m</c> the low
        /// slot takes <c>_m</c>; with <c>_h</c> and <c>_l</c> the mid slot takes <c>_h</c>; with <c>_m</c> and <c>_l</c>
        /// the high slot takes <c>_m</c> (that last case is not in the source, by symmetry). Any other id resolves through
        /// <see cref="ResolveTemplate"/> into all three slots. Empty when nothing resolves.
        /// Fallback rules referenced from xi-tools (docs/zone/lod-draw-distance.md "LoD — how mesh detail levels work",
        /// https://github.com/vekien/xi-tools).
        /// </summary>
        public static List<(List<MeshGroup> Template, LodSlots Slots)> ResolveLodTemplates(
            string meshId,
            IReadOnlyDictionary<string, List<MeshGroup>> templates)
        {
            var variants = new List<(List<MeshGroup> Template, LodSlots Slots)>(3);
            if (string.IsNullOrEmpty(meshId)) return variants;

            if (meshId.Length >= 2 && meshId[^2] == '_' && "hmlHML".Contains(meshId[^1]))
            {
                string baseName = meshId.Substring(0, meshId.Length - 2);
                templates.TryGetValue(baseName + "_h", out var high);
                templates.TryGetValue(baseName + "_m", out var mid);
                templates.TryGetValue(baseName + "_l", out var low);
                if (high != null || mid != null || low != null)
                {
                    var highSlot = high ?? mid ?? low!;
                    var midSlot = mid ?? high ?? low!;
                    var lowSlot = low ?? mid ?? high!;
                    Add(variants, highSlot, LodSlots.High);
                    Add(variants, midSlot, LodSlots.Mid);
                    Add(variants, lowSlot, LodSlots.Low);
                    return variants;
                }
            }

            var single = ResolveTemplate(meshId, templates);
            if (single != null) variants.Add((single, LodSlots.All));
            return variants;

            static void Add(List<(List<MeshGroup> Template, LodSlots Slots)> list, List<MeshGroup> template, LodSlots slot)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (ReferenceEquals(list[i].Template, template))
                    {
                        list[i] = (template, list[i].Slots | slot);
                        return;
                    }
                }
                list.Add((template, slot));
            }
        }

        /// <summary>True when a transform's linear part has a negative determinant (a mirroring placement).</summary>
        public static bool IsMirrored(Matrix4x4 m)
        {
            float det = m.M11 * (m.M22 * m.M33 - m.M23 * m.M32)
                      - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31)
                      + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);
            return det < 0.0f;
        }

        private static string ReadCString(ReadOnlySpan<byte> span)
        {
            int end = 0;
            while (end < span.Length && span[end] != 0) end++;
            return Encoding.ASCII.GetString(span.Slice(0, end)).Trim();
        }
    }
}

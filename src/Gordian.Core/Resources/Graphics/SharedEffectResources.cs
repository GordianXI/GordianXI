// src/Gordian.Core/Resources/Graphics/SharedEffectResources.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Effect resources from the shared ROM/0/0.DAT (`syst/effe`) tree that zone generators link into when a
    /// DatId is not found in the zone itself (e.g. the weather-sky pole star draws sprite sheet `hit6`).
    /// Link resolution order (local directory, zone root, then the shared effects DAT) referenced from
    /// xi-model-viewer (https://github.com/vekien/xi-model-viewer, ui/js/particle/system.js).
    /// </summary>
    public sealed class SharedEffectResources
    {
        public Dictionary<string, SpriteSheetMesh> SpriteSheets { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Decoded textures keyed by their full 16-character name.
        /// </summary>
        public Dictionary<string, DecodedTexture> Textures { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The Section 0x1F particle meshes, colours as authored (the shared DAT is not a zone resource). Only the zone's
        /// foot effects fall back to them (#40: Bibiki Bay's sand root <c>fses/fefs/0300</c> links <c>hit7</c>, the rain
        /// path <c>fser/fefr/0100</c> the ripple <c>asi2</c>, both only in <c>ROM/0/0</c>'s <c>syst/effe</c>).
        /// </summary>
        public Dictionary<string, List<MeshGroup>> ParticleMeshes { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The Section 0x3E point lists. An action effect's spawn points may live only here: <c>syst/effe/sann</c>, three
        /// points on a 0.5-yalm circle, places the orbs of Astral Flow's <c>g006</c> (file 4507), whose flame children leave
        /// its fire spiral and the trails along the ground; 96 generators of 67 presentation files name it, and no
        /// presentation file carries it (#889, retail DATs read 2026-12-07). **Beyond xi-model-viewer**, which reads the
        /// spawn point ops 0x4E / 0x4F but looks for the list in the generator's own file only.
        /// </summary>
        public Dictionary<string, Vector3[]> PointLists { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Decodes the sprite sheets and textures of a shared effects DAT. The first section with a given DatId wins.
        /// </summary>
        public static SharedEffectResources Parse(ReadOnlySpan<byte> datBytes, string? datSource = null)
        {
            var shared = new SharedEffectResources();
            foreach (var header in DatSectionWalker.ReadHeaders(datBytes))
            {
                if (header.DataOffset + header.DataSizeBytes > datBytes.Length) continue;
                var payload = datBytes.Slice(header.DataOffset, header.DataSizeBytes);

                if (header.TypeCode == DatSectionType.SpriteSheetMesh && !shared.SpriteSheets.ContainsKey(header.DatId))
                {
                    var sheet = SpriteSheetDecoder.Decode(payload, header.DatId);
                    if (sheet != null) shared.SpriteSheets[header.DatId] = sheet;
                }
                else if (header.TypeCode == DatSectionType.ParticleMesh && !shared.ParticleMeshes.ContainsKey(header.DatId))
                {
                    var meshes = ParticleMeshDecoder.Decode(payload, header.DatId, zoneResource: false);
                    if (meshes is { Count: > 0 }) shared.ParticleMeshes[header.DatId] = meshes;
                }
                else if (header.TypeCode == DatSectionType.PointList && !shared.PointLists.ContainsKey(header.DatId))
                {
                    if (PointListDecoder.Decode(payload) is { } points) shared.PointLists[header.DatId] = points;
                }
                else if (header.TypeCode == DatSectionType.Texture)
                {
                    var texture = TextureDecoder.DecodeTexture(payload);
                    if (texture != null)
                    {
                        texture.Source = DecodedTexture.SourceOf(datSource, header.Offset);
                        texture.EnsureMipChain(); // off the render thread (#743)
                        shared.Textures.TryAdd(texture.Name, texture);
                    }
                }
            }
            return shared;
        }
    }
}

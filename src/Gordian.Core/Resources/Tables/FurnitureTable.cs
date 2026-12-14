// src/Gordian.Core/Resources/Tables/FurnitureTable.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Tables
{
    /// <summary>How a furnishing stands (the <c>furn</c> table's first word).</summary>
    [Flags]
    public enum FurnitureFlags : ushort
    {
        /// <summary>Stands on the floor.</summary>
        Floor = 0,

        /// <summary>Hangs in a wall slot.</summary>
        Wall = 1,

        /// <summary>Stands on the floor and takes other pieces on top (tables, desks).</summary>
        Surface = 2,

        /// <summary>May stand on a <see cref="Surface"/> piece (vases, statues).</summary>
        OnTable = 4,

        /// <summary>A flowerpot (always with <see cref="OnTable"/> in the table, but placed on the floor by LandSandBoat).</summary>
        Flowerpot = 8,
    }

    /// <summary>A furnishing's layout data: footprint in grid cells and height in hundredths of a yalm.</summary>
    public readonly record struct FurnitureInfo(FurnitureFlags Flags, byte SizeX, byte SizeZ, ushort Height)
    {
        public bool IsWall => (Flags & FurnitureFlags.Wall) != 0;
        public bool IsSurface => (Flags & FurnitureFlags.Surface) != 0;
        public bool GoesOnTable => (Flags & FurnitureFlags.OnTable) != 0 && (Flags & FurnitureFlags.Flowerpot) == 0;

        /// <summary>The stacking level a piece standing on this one sends (C2S 0x0FA <c>y</c>): the height / 10.</summary>
        public byte StackLevel => (byte)(Height / 10);
    }

    /// <summary>
    /// A furnishing drawn as an actor, not a mesh (#509): the statues (Stuffed Chocobo 264 to Atomos 281, Yovra Replica 282,
    /// Goobbue 284, the Nanaa Mihgo statues 286 / 287) and the campfire and bonfire (294 / 295). Their file
    /// (<see cref="FurnitureTable.ModelFileId"/>, 51183 + item id) holds a skeleton (0x29), skinned meshes (0x2A), one clip
    /// <c>idl0</c> (0x2B) and the routines <c>pop0</c> and <c>init</c> (0x07); <see cref="ModelId"/> loads it as a client-side
    /// entity's model (<c>CharacterEquipmentResolver.FileModelId</c>). <see cref="Appear"/> is <c>pop0</c> read as a scene
    /// routine: in every statue the same fade in, op 0x29 to alpha 0 at tick 0, then op 0x29 to 80 80 80 80 over 86 ticks from
    /// tick 4, then op 0x03 <c>init</c> at tick 90 (<c>init</c> itself is empty); the chairs' <c>init</c> is the same fade.
    /// <see cref="HasEffectsRoutine"/>: the file has <c>efon</c>, which stops its generators (op 0x03 <c>efof</c>) and starts
    /// them again (op 0x02 <c>g004</c>-<c>g000</c>), the Atomos Statue's blue and purple wisps about its head; nothing in
    /// <c>pop0</c> or <c>init</c> links it, yet retail draws the wisps on a placed statue (local LSB, 2026-12-13,
    /// <c>509-atomos-statue-idle.mp4</c>), so the client starts it.
    /// **Beyond xi-tools / LandSandBoat**: read from the retail files, 2026-12-13.
    /// </summary>
    public sealed record FurnitureActor(ushort ItemId, uint ModelId, Events.SceneRoutine? Appear, bool HasEffectsRoutine = false)
    {
        /// <summary>The routine an actor furnishing plays as it appears.</summary>
        public const string AppearRoutine = "pop0";

        /// <summary>The routine that starts an actor furnishing's own effects.</summary>
        public const string EffectsRoutine = "efon";

        /// <summary>Whether a furniture model file is an actor's: it holds a skeleton section.</summary>
        public static bool IsActorFile(ReadOnlySpan<byte> dat)
        {
            foreach (var header in Containers.DatSectionWalker.ReadHeaders(dat))
            {
                if (header.TypeCode == Containers.DatSectionType.Skeleton) return true;
            }
            return false;
        }
    }

    /// <summary>A furnishing's mesh and textures (<see cref="FurnitureTable.ModelFileId"/>), the mesh in the room's display space around its origin.</summary>
    public sealed record FurnitureModel(ushort ItemId, IReadOnlyList<MeshGroup> Meshes, IReadOnlyDictionary<string, DecodedTexture> Textures)
    {
        /// <summary>
        /// True once <see cref="ReleaseRenderData"/> has run (#585): the GPU holds the meshes and textures and this copy cannot
        /// be uploaded again (the furnishing is read from its DAT anew instead).
        /// </summary>
        public bool IsRenderDataReleased { get; private set; }

        /// <summary>
        /// Frees the mesh arrays and the pixels of the furnishing's own textures (those whose source is its model DAT) once
        /// the shared GPU copy holds them (#585, the App's <c>ZoneModelCache</c>).
        /// </summary>
        public void ReleaseRenderData()
        {
            if (IsRenderDataReleased) return;
            IsRenderDataReleased = true;
            foreach (var mesh in Meshes) mesh.ReleaseRenderData(keepRayMesh: false);
            string ownPrefix = DecodedTexture.FileLabel(FurnitureTable.ModelFileId(ItemId)) + "@";
            foreach (var texture in Textures.Values)
            {
                if (texture != null && texture.Source.StartsWith(ownPrefix, StringComparison.Ordinal)) texture.ReleasePixels();
            }
        }
    }

    /// <summary>
    /// The client's furniture table: file 32922 (ROM directory <c>myro</c>), section type 0x59 <c>furn</c>, 1024 records of 8
    /// bytes: u16 flags (<see cref="FurnitureFlags"/>), u16 item id, u8 cells across, u8 cells deep, u16 height; 0 cells for an
    /// item that is not furniture. Found 2026-11-04 (#93): all 495 rows of LandSandBoat's <c>item_furnishing</c> are in it, 472 with
    /// the same size and height (flowerpots and mannequins differ: LandSandBoat keeps 1 x 1, height 0), and its placement column is
    /// this table's flags (0 floor, 1 surface = 2 here, 2 wall = 1 here, 3 on table = 4 here).
    /// **Beyond LandSandBoat / XiPackets**, neither of which names this table.
    /// A piece's model is one file per item in three runs of ids (<see cref="ModelFileId"/>; found by matching mesh sizes against
    /// this table): a Texture and a ZoneMesh section, the mesh's origin at the middle of its footprint on the floor (a wall piece: at the wall, facing -Z).
    /// Mannequins have no such file, and the statues from 264 are actors with routines, not meshes (<see cref="FurnitureActor"/>).
    /// </summary>
    public static class FurnitureTable
    {
        public const int FileId = 32922;
        private const int SectionType = 0x59, RecordSize = 8;

        /// <summary>The file of an item's furniture model; 0 for an id outside the three runs.</summary>
        public static int ModelFileId(ushort itemId) => itemId switch
        {
            < 256 => 32927 + itemId,
            >= 264 and < 512 => 51183 + itemId,
            >= 3584 and < 4096 => 59227 + itemId,
            _ => 0,
        };

        /// <summary>Reads the <c>furn</c> section of the table's file.</summary>
        public static Dictionary<ushort, FurnitureInfo> Parse(ReadOnlySpan<byte> dat)
        {
            var table = new Dictionary<ushort, FurnitureInfo>();
            foreach (var header in DatSectionWalker.ReadHeaders(dat))
            {
                if ((int)header.TypeCode != SectionType || header.DataOffset + header.DataSizeBytes > dat.Length) continue;
                var records = dat.Slice(header.DataOffset, header.DataSizeBytes);
                for (int at = 0; at + RecordSize <= records.Length; at += RecordSize)
                {
                    var record = records.Slice(at, RecordSize);
                    if (record[4] == 0) continue;
                    ushort id = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(2, 2));
                    table[id] = new FurnitureInfo((FurnitureFlags)BinaryPrimitives.ReadUInt16LittleEndian(record), record[4], record[5],
                        BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(6, 2)));
                }
            }
            return table;
        }
    }
}

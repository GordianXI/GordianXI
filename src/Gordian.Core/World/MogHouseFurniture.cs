// src/Gordian.Core/World/MogHouseFurniture.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World.Collision;

namespace Gordian.Core.World
{
    /// <summary>
    /// One furnishing held in a Mog Safe and where it stands in the room, read from its item's extra data (S2C 0x020
    /// <c>ExtData</c>): byte 1 bit 0 the second floor, bit 6 placed; +6 the grid column (C2S 0x0FA <c>x</c>), +7 the
    /// stacking level (<c>y</c>), +8 the grid row (<c>z</c>), +9 the rotation (<c>v</c>, 0-3).
    /// Extra data layout referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/items/exdata/furniture.h).
    /// </summary>
    public readonly record struct FurniturePlacement(
        ContainerId Container,
        byte Slot,
        ushort ItemId,
        bool Installed,
        bool SecondFloor,
        byte X,
        byte Level,
        byte Z,
        byte Rotation)
    {
        public const int MinExtDataLength = 10;

        /// <summary>Reads a furnishing's placement from its extra data; an item without enough bytes reads as not placed.</summary>
        public static FurniturePlacement Read(InventoryItem item)
        {
            var ext = item.ExtData;
            if (ext == null || ext.Length < MinExtDataLength)
            {
                return new FurniturePlacement(item.Container, item.Slot, item.ItemId, false, false, 0, 0, 0, 0);
            }
            return new FurniturePlacement(item.Container, item.Slot, item.ItemId,
                Installed: (ext[1] & 0x40) != 0, SecondFloor: (ext[1] & 0x01) != 0,
                X: ext[6], Level: ext[7], Z: ext[8], Rotation: (byte)(ext[9] & 3));
        }
    }

    /// <summary>
    /// A mannequin's worn items, read from its extra data: Storage slots (0 = none) for main, sub, ranged, head, body,
    /// hands, legs and feet at +10-+17 (the order of C2S 0x03B's <see cref="SubcontainerSlotIndex"/>), the race at +18
    /// and the pose at +19. The server takes mannequin gear from the Storage only.
    /// Extra data layout referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/items/exdata/mannequin.h).
    /// </summary>
    public readonly record struct MannequinGear(byte Main, byte Sub, byte Ranged, byte Head, byte Body, byte Hands, byte Legs, byte Feet, byte Race, byte Pose)
    {
        public const int SlotCount = 8;

        public static MannequinGear Read(InventoryItem item)
        {
            var ext = item.ExtData;
            if (ext == null || ext.Length < 20) return default;
            return new MannequinGear(ext[10], ext[11], ext[12], ext[13], ext[14], ext[15], ext[16], ext[17], ext[18], ext[19]);
        }

        /// <summary>The Storage slot worn in a mannequin slot (0-7, <see cref="SubcontainerSlotIndex"/> order); 0 for none.</summary>
        public byte this[int index] => index switch
        {
            0 => Main,
            1 => Sub,
            2 => Ranged,
            3 => Head,
            4 => Body,
            5 => Hands,
            6 => Legs,
            _ => index == 7 ? Feet : (byte)0,
        };
    }

    /// <summary>
    /// The Mog House layout grid and the furnishings in the Mog Safes. The grid is cells of 0.6 yalm seen from above, centred on
    /// the room: x 0-19 from west to east, z rows from the door side, (0, 0) the bottom left facing north. The first floor's rows
    /// run 0-23 with an 8 x 18 block in front of the door (x 6-13, z 0-17) that takes nothing, and five wall slots (0-4); the
    /// second floor's rows run 0-25, all usable, with 92 wall slots. Furnishings are item type 10, flowerpots 12 and mannequins 14
    /// in the item DAT (checked against the retail item DAT, 2026-11-02: Simple Bed 2 is 10, Brass Flowerpot 217 is 12, H♂
    /// Mannequin 256 is 14). Footprints and placement rules come from the client's <see cref="FurnitureTable"/>.
    /// **Beyond XiPackets / LandSandBoat:** the cell size and origin, from the San d'Oria room (file 389) against the retail video
    /// <c>20261104-0517-47</c>: the permanent rug is 4.8 x 7.2 yalms centred on the room and fills columns 6-13, rows 6-17; a
    /// Simple Bed's mesh (2.1 x 3.4) fits its 4 x 6 cells only at 0.6.
    /// Grid sizes referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x00FA) and
    /// LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x0fa_myroom_layout.cpp).
    /// </summary>
    public static class MogHouseFurniture
    {
        public const ushort FurnishingItemType = 10, FlowerpotItemType = 12, MannequinItemType = 14;

        public const int GridWidth = 20;
        public const int FirstFloorRows = 24, SecondFloorRows = 26;
        public const int FirstFloorWallSlots = 5, SecondFloorWallSlots = 92;

        /// <summary>The first floor's unusable block in front of the door: columns 6-13, rows 0-17.</summary>
        public const int DoorBlockLeft = 6, DoorBlockRight = 13, DoorBlockTop = 17;

        public static int Rows(bool secondFloor) => secondFloor ? SecondFloorRows : FirstFloorRows;

        /// <summary>The Storage's size limit (LandSandBoat <c>ITEM_MAX</c> for the container).</summary>
        public const int MaxStorage = 80;

        /// <summary>A grid cell's side in yalms.</summary>
        public const float CellSize = 0.6f;

        /// <summary>The east and west walls' distance from the room's middle (the plaster of room file 0x121, x = ±6.25). At 6.5, from the video, a flag hung inside the wall.</summary>
        public const float WallX = 6.25f;

        /// <summary>How high a wall piece's origin hangs: a San d'Orian Flag at slot 0 rendered at 3.0 matches retail's size and place (<c>Mog_House_Wall_Slot_Frame.png</c>, 2026-12-14).</summary>
        public const float WallHeight = 3.0f;

        /// <summary>
        /// The first floor's wall slots' places along the walls: slots 0-1 on the east wall (north, south), 2-4 on the west (south,
        /// middle, north) (XiPackets' diagram; slot 1 on the east wall's south end confirmed by retail 0x0FA, 2026-11-07). The
        /// end slots' z is from retail's frame at slot 0 (<c>Mog_House_Wall_Slot_Frame.png</c>, within 1 px, 2026-12-14); the others mirror it.
        /// </summary>
        private static readonly (bool East, float Z)[] FirstFloorWalls = { (true, 4.56f), (true, -4.56f), (false, -4.56f), (false, 0f), (false, 4.56f) };

        /// <summary>A cell corner's place on the floor, internal space: x east, z north (the room's middle is the origin).</summary>
        public static (float X, float Z) CellCorner(float x, float z, bool secondFloor) =>
            ((x - GridWidth / 2f) * CellSize, (z - Rows(secondFloor) / 2f) * CellSize);

        /// <summary>A footprint's cells across and deep at a rotation: quarter turns swap them.</summary>
        public static (int X, int Z) Footprint(in FurnitureInfo info, int rotation) =>
            (rotation & 1) != 0 ? (info.SizeZ, info.SizeX) : (info.SizeX, info.SizeZ);

        /// <summary>
        /// Where a floor piece's mesh goes in display space (-x, -y, z), its origin at the footprint's middle, raised by its
        /// stacking level (C2S 0x0FA <c>y</c>, tenths of a yalm), turned a quarter clockwise per <paramref name="rotation"/>
        /// (<b>provisional</b>: which way is not checked against retail for meshes; a mannequin's facing goes the other way as v
        /// rises, see <c>MogHouseMannequins</c>).
        /// </summary>
        public static Matrix4x4 FloorTransform(in FurnitureInfo info, int x, int z, int level, int rotation, bool secondFloor)
        {
            var (w, d) = Footprint(info, rotation);
            var (cx, cz) = CellCorner(x + w / 2f, z + d / 2f, secondFloor);
            return Matrix4x4.CreateRotationY(-rotation * MathF.PI / 2) * Matrix4x4.CreateTranslation(-cx, level * 0.1f, cz);
        }

        /// <summary>
        /// The wall slot a direction (x east, z north) leads to from <paramref name="slot"/>, as retail moves a held wall piece; the
        /// same slot when there is none that way. First floor (2026-11-07): Up and Down go to the next slot north or south on the
        /// same wall, Left and Right to the west or east wall's slot nearest the same place. Second floor: <see cref="SecondFloorWallSlotToward"/>.
        /// </summary>
        public static int WallSlotToward(int slot, int dx, int dz, bool secondFloor = false)
        {
            if (secondFloor) return SecondFloorWallSlotToward(slot, dx, dz);
            if (slot < 0 || slot >= FirstFloorWalls.Length) return 0;
            var (east, z) = FirstFloorWalls[slot];
            int best = slot;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < FirstFloorWalls.Length; i++)
            {
                var (otherEast, otherZ) = FirstFloorWalls[i];
                float distance;
                if (dx != 0)
                {
                    if (otherEast != dx > 0 || otherEast == east) continue;
                    distance = MathF.Abs(otherZ - z);
                }
                else if (dz != 0)
                {
                    if (otherEast != east || (otherZ - z) * dz <= 0) continue;
                    distance = MathF.Abs(otherZ - z);
                }
                else continue;
                if (distance < bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>
        /// A wall slot's place, display space, its mesh's back on the wall and facing into the room (the mesh faces -Z and is turned
        /// by <see cref="WallRotation"/> as a floor piece is, a quarter clockwise from above per step); null for a slot that does not
        /// exist on that floor.
        /// </summary>
        public static Matrix4x4? WallTransform(int slot, bool secondFloor)
        {
            if (secondFloor)
            {
                if (SecondFloorWallSlotPlace(slot) is not { } place) return null;
                var (eastOf, northOf) = place.Wall switch
                {
                    MogHouseWall.East => (SecondFloorSideWallX, place.Along),
                    MogHouseWall.West => (-SecondFloorSideWallX, place.Along),
                    MogHouseWall.North => (place.Along, SecondFloorEndWallZ),
                    _ => (place.Along, -SecondFloorEndWallZ),
                };
                return Matrix4x4.CreateRotationY(-WallRotation(slot, true) * MathF.PI / 2) * Matrix4x4.CreateTranslation(-eastOf, place.Height, northOf);
            }
            if (slot < 0 || slot >= FirstFloorWalls.Length) return null;
            var (east, z) = FirstFloorWalls[slot];
            return Matrix4x4.CreateRotationY(east ? -MathF.PI / 2 : MathF.PI / 2) * Matrix4x4.CreateTranslation(east ? -WallX : WallX, WallHeight, z);
        }

        /// <summary>
        /// The rotation C2S 0x0FA sends for a wall slot, which is the wall's: north 0, east 1, south 2, west 3 (retail on local LSB,
        /// 2026-12-13, #509: a San d'Orian Flag sent v1 on the east wall, v3 on the west, v0 on the north and v2 on the south; the
        /// first floor's east wall sent v1 on 2026-11-07). LandSandBoat stores whatever is sent.
        /// </summary>
        public static byte WallRotation(int slot, bool secondFloor)
        {
            if (!secondFloor) return slot is >= 0 and < 5 ? (FirstFloorWalls[slot].East ? (byte)1 : (byte)3) : (byte)0;
            return SecondFloorWallSlotPlace(slot)?.Wall switch
            {
                MogHouseWall.East => 1,
                MogHouseWall.South => 2,
                MogHouseWall.West => 3,
                _ => 0,
            };
        }

        /// <summary>The second floor's side walls' distance from the room's middle (the plaster of room files 83806-83808, x = ±6.2).</summary>
        public const float SecondFloorSideWallX = 6.2f;

        /// <summary>The second floor's north and south walls' distance from the room's middle (z = ±8.0 in the room files).</summary>
        public const float SecondFloorEndWallZ = 8.0f;

        /// <summary>
        /// The heights of a second-floor wall section's four rows, top first: one above the wood divider (4.11-4.73 in the room
        /// file) and three below it. From retail on local LSB, 2026-12-13 (#509): a San d'Orian Flag (mesh origin 1.06 below its
        /// hanger) hung at slot 43 and slot 40, seen face on from the doorway (48 px per yalm against the divider and skirting),
        /// put the bottom row at 1.8 and the top at 5.7; the Layout's frames seen from above, with its camera fitted to the room file
        /// (2026-12-14), give 5.6, 3.2, 2.5 and 1.8.
        /// </summary>
        public static readonly float[] SecondFloorRowHeights = { 5.6f, 3.2f, 2.5f, 1.8f };

        /// <summary>
        /// The wall slot frame's half width along the wall and half height on the second floor (retail's Layout frames, 2026-12-13:
        /// 1.0 x 0.6 yalms, centred on the slot) and how far into the room from the wall it is drawn.
        /// </summary>
        public const float SecondFloorFrameHalfWidth = 0.5f, SecondFloorFrameHalfHeight = 0.3f, SecondFloorFrameInset = 0.2f;

        /// <summary>
        /// Where a second-floor wall slot is, null outside 0-91. The 92 slots (counts: XiPackets <c>world/client/0x00FA</c>) are
        /// 12 on each of the side walls' three sections (west 0-35 = A-C, east 48-83 = G-I, south section first) and 4 on each of
        /// the north wall's three sections (36-47 = D-F, west first) and the south wall's two beside the stairs (84-87 = J west,
        /// 88-91 = K east). A side section is three columns along the wall, south first, of four rows, top first (slot = section x
        /// 12 + column x 4 + row); the others are one column of four rows. **Beyond XiPackets** (whose diagram gives the
        /// sections, letters and column-major order): the places, from retail on local LSB, 2026-12-13 (#509; 0x0FA packets for
        /// slots 19, 38-40, 43, 67, 83, 85, 87, 89-91 against the Layout's frames and the room file's posts at z = ±2.4 and
        /// x = ±1.8): a section's columns are centred on it, 1.0 apart in the middle sections and 1.05 in the end ones (centre
        /// ±5.18); the north and south walls' sections sit at x = ±4.0 and 0. Captures:
        /// <c>509-2f-wall-slots-notes.txt</c> in the Retail Captures library.
        /// </summary>
        public static WallSlotPlace? SecondFloorWallSlotPlace(int slot)
        {
            if (slot < 0 || slot >= SecondFloorWallSlots) return null;
            if (slot < 36 || slot is >= 48 and < 84)
            {
                var wall = slot < 36 ? MogHouseWall.West : MogHouseWall.East;
                int index = slot < 36 ? slot : slot - 48;
                int section = index / 12, sideColumn = index % 12 / 4, row = index % 4;
                float pitch = section == 1 ? 1.0f : 1.05f;
                return new WallSlotPlace(wall, section * 3 + sideColumn, row, (section - 1) * 5.18f + (sideColumn - 1) * pitch, SecondFloorRowHeights[row]);
            }
            bool north = slot < 48;
            int offset = north ? slot - 36 : slot - 84;
            int part = offset / 4;
            // North: D west, E middle, F east. South: J west of the stairs, K east.
            int column = north ? part : part * 2;
            return new WallSlotPlace(north ? MogHouseWall.North : MogHouseWall.South, column, offset % 4, (column - 1) * 4.0f, SecondFloorRowHeights[offset % 4]);
        }

        /// <summary>The second-floor slot at a place, or -1 when none is there.</summary>
        private static int SecondFloorSlotAt(MogHouseWall wall, int column, int row)
        {
            if (row is < 0 or > 3) return -1;
            switch (wall)
            {
                case MogHouseWall.West or MogHouseWall.East:
                    if (column is < 0 or > 8) return -1;
                    return (wall == MogHouseWall.West ? 0 : 48) + column / 3 * 12 + column % 3 * 4 + row;
                case MogHouseWall.North:
                    return column is >= 0 and <= 2 ? 36 + column * 4 + row : -1;
                default:
                    return column switch { 0 => 84 + row, 2 => 88 + row, _ => -1 };
            }
        }

        /// <summary>
        /// The second-floor slot a direction (x east, z north) leads to, as retail moves a held wall piece in the top-down Layout
        /// view: the way the slot lies on screen (local LSB, 2026-12-13, #509). On a side wall Up and Down walk its nine columns
        /// north and south and run on to the north or south wall's nearest section at the same row (C's north column to D, A's
        /// south column Down to J); the direction towards the wall's top raises a row (Right on the east wall), the other way
        /// lowers it, and past the bottom row crosses the floor to the other side wall's same column and row (67 Left to 19). On the
        /// north wall Up raises a row and Down lowers it, past the bottom crossing to the south wall (J's bottom Up to D's
        /// bottom, so D Down to J); Left and Right walk D, E, F and on to the side walls' north columns at the same row. The south
        /// wall turns that round: Up lowers a row (89, 90, 91), Down raises it, Left and Right go between J and K (91 Left to 87,
        /// 85 Right to 89) and on to the side walls' south columns. A move with nothing that way keeps the slot (Right at the
        /// east wall's top row). Seen: the moves named here; the others follow the same rule and are <b>provisional</b>.
        /// </summary>
        public static int SecondFloorWallSlotToward(int slot, int dx, int dz)
        {
            if (SecondFloorWallSlotPlace(slot) is not { } at) return slot;
            int next = -1;
            switch (at.Wall)
            {
                case MogHouseWall.West or MogHouseWall.East:
                {
                    int up = at.Wall == MogHouseWall.East ? 1 : -1; // the screen direction (x) towards the wall's top
                    if (dz != 0)
                    {
                        int column = at.Column + dz;
                        if (column is >= 0 and <= 8) next = SecondFloorSlotAt(at.Wall, column, at.Row);
                        else next = SecondFloorSlotAt(dz > 0 ? MogHouseWall.North : MogHouseWall.South,
                            at.Wall == MogHouseWall.West ? 0 : 2, at.Row);
                    }
                    else if (dx != 0)
                    {
                        int row = at.Row - dx * up;
                        next = row < 0 ? -1 : row <= 3 ? SecondFloorSlotAt(at.Wall, at.Column, row)
                            : SecondFloorSlotAt(at.Wall == MogHouseWall.West ? MogHouseWall.East : MogHouseWall.West, at.Column, 3);
                    }
                    break;
                }
                case MogHouseWall.North or MogHouseWall.South:
                {
                    int up = at.Wall == MogHouseWall.North ? 1 : -1; // the screen direction (z) towards the wall's top
                    if (dz != 0)
                    {
                        int row = at.Row - dz * up;
                        if (row is >= 0 and <= 3) next = SecondFloorSlotAt(at.Wall, at.Column, row);
                        else if (row > 3) next = SecondFloorSlotAt(at.Wall == MogHouseWall.North ? MogHouseWall.South : MogHouseWall.North, at.Column, 3);
                    }
                    else if (dx != 0)
                    {
                        int column = at.Column + dx;
                        if (at.Wall == MogHouseWall.South && column == 1) column += dx; // the stairs between J and K
                        next = column is >= 0 and <= 2 ? SecondFloorSlotAt(at.Wall, column, at.Row)
                            : SecondFloorSlotAt(dx > 0 ? MogHouseWall.East : MogHouseWall.West, at.Wall == MogHouseWall.North ? 8 : 0, at.Row);
                    }
                    break;
                }
            }
            return next < 0 ? slot : next;
        }

        /// <summary>
        /// The collision of the furniture standing on a floor (#509): a closed box per piece on the floor, over its footprint
        /// (<see cref="Footprint"/>, <see cref="CellCorner"/>) and as high as the table's height (hundredths of a yalm), internal
        /// space with the room's floor at 0. Taller than a step it blocks the player as a wall does; lower, the player steps
        /// onto it, as onto any low box in a zone. Wall pieces, pieces standing on a table (inside the table's box) and pieces
        /// with no height are left out. With <paramref name="cameraCollides"/> off (Config, Misc. 3 "Furniture Camera
        /// Collision") the boxes are camera-transparent: the camera passes through, the player still does not.
        /// <b>PROVISIONAL:</b> the box stands for the mesh; whether retail blocks the player with the footprint, the mesh, or not
        /// at all is the live test's to say.
        /// </summary>
        public static List<CollisionTriangle> CollisionTriangles(IEnumerable<FurniturePlacement> pieces, Func<ushort, FurnitureInfo?> infoOf,
            bool secondFloor, bool cameraCollides)
        {
            ArgumentNullException.ThrowIfNull(pieces);
            ArgumentNullException.ThrowIfNull(infoOf);
            var triangles = new List<CollisionTriangle>();
            foreach (var piece in pieces)
            {
                if (!piece.Installed || piece.SecondFloor != secondFloor || piece.Level != 0) continue;
                if (infoOf(piece.ItemId) is not { } info || info.IsWall || info.Height == 0) continue;
                var (w, d) = Footprint(info, piece.Rotation);
                if (w == 0 || d == 0) continue;
                var (x0, z0) = CellCorner(piece.X, piece.Z, secondFloor);
                var (x1, z1) = CellCorner(piece.X + w, piece.Z + d, secondFloor);
                AddBox(triangles, x0, z0, x1, z1, -info.Height / 100f, !cameraCollides);
            }
            return triangles;
        }

        /// <summary>A box from the floor (internal y 0) up to <paramref name="top"/> (-Y is up): four outward walls and a lid.</summary>
        private static void AddBox(List<CollisionTriangle> triangles, float x0, float z0, float x1, float z1, float top, bool cameraTransparent)
        {
            var a = new Vector3(x0, 0f, z0);
            var b = new Vector3(x1, 0f, z0);
            var c = new Vector3(x1, 0f, z1);
            var e = new Vector3(x0, 0f, z1);
            var lift = new Vector3(0f, top, 0f);
            Quad(a, b, -Vector3.UnitZ, true);
            Quad(b, c, Vector3.UnitX, true);
            Quad(c, e, Vector3.UnitZ, true);
            Quad(e, a, -Vector3.UnitX, true);
            Add(a + lift, b + lift, c + lift, -Vector3.UnitY, false);
            Add(a + lift, c + lift, e + lift, -Vector3.UnitY, false);

            void Quad(Vector3 p, Vector3 q, Vector3 normal, bool wall)
            {
                Add(p, q, q + lift, normal, wall);
                Add(p, q + lift, p + lift, normal, wall);
            }

            void Add(Vector3 p, Vector3 q, Vector3 r, Vector3 normal, bool wall) =>
                triangles.Add(new CollisionTriangle(p, q, r, normal, wall, CollisionTerrain.Wood, cameraTransparent));
        }

        /// <summary>Whether a footprint at a cell stays on usable floor.</summary>
        public static bool FootprintFits(int x, int z, int width, int depth, bool secondFloor)
        {
            for (int cx = x; cx < x + width; cx++)
            {
                for (int cz = z; cz < z + depth; cz++)
                {
                    if (!IsFloorCell(cx, cz, secondFloor)) return false;
                }
            }
            return true;
        }

        /// <summary>Whether a grid cell takes furniture on that floor.</summary>
        public static bool IsFloorCell(int x, int z, bool secondFloor)
        {
            if (x < 0 || z < 0 || x >= GridWidth || z >= Rows(secondFloor)) return false;
            if (secondFloor) return true;
            return x < DoorBlockLeft || x > DoorBlockRight || z > DoorBlockTop;
        }

        /// <summary>Whether an item type is one the layout places (a furnishing, flowerpot or mannequin).</summary>
        public static bool IsFurnishingType(ushort itemType) =>
            itemType is FurnishingItemType or FlowerpotItemType or MannequinItemType;

        /// <summary>Whether an item is furniture the layout can use.</summary>
        public static bool IsFurniture(ushort itemId, Func<ushort, ItemRecord?>? lookup) => lookup?.Invoke(itemId) is { } record && IsFurnishingType(record.ItemType);

        /// <summary>Whether an item is a mannequin (item ids 256-263: Hume ♂/♀, Elvaan ♂/♀, Tarutaru ♂/♀, Mithra, Galka).</summary>
        public static bool IsMannequin(ushort itemId) => itemId is >= 256 and <= 263;

        /// <summary>The Mog Safes the layout reads, the second only with the second floor (LandSandBoat's 0x03B handler).</summary>
        public static readonly ContainerId[] Containers = { ContainerId.MogSafe, ContainerId.MogSafe2 };

        /// <summary>
        /// Every furnishing in the Mog Safes, placed or not, by container and slot. <paramref name="lookup"/> tells
        /// furnishings from the other items kept there; without it nothing is listed.
        /// </summary>
        public static List<FurniturePlacement> Snapshot(InventoryState inventory, Func<ushort, ItemRecord?>? lookup)
        {
            var list = new List<FurniturePlacement>();
            if (lookup == null) return list;
            foreach (var container in Containers)
            {
                foreach (var item in inventory.SnapshotItems(container))
                {
                    if (item.ItemId == 0 || item.ItemId == InventoryState.GilItemId) continue;
                    if (lookup(item.ItemId) is not { } record || !IsFurnishingType(record.ItemType)) continue;
                    list.Add(FurniturePlacement.Read(item));
                }
            }
            list.Sort((a, b) => a.Container != b.Container ? a.Container.CompareTo(b.Container) : a.Slot.CompareTo(b.Slot));
            return list;
        }
    }

    /// <summary>The Mog House wall a slot is on.</summary>
    public enum MogHouseWall
    {
        North,
        East,
        South,
        West,
    }

    /// <summary>
    /// A second-floor wall slot's place: its wall, its column (side walls 0-8 from the south; north and south walls 0-2 from the
    /// west, the south wall using 0 and 2), its row (0 the top), how far along the wall it is (yalms north on a side wall, east on
    /// the others, from the room's middle) and its height above the floor.
    /// </summary>
    public readonly record struct WallSlotPlace(MogHouseWall Wall, int Column, int Row, float Along, float Height);
}

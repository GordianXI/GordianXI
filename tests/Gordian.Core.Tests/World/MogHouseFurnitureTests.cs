// tests/Gordian.Core.Tests/World/MogHouseFurnitureTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using Xunit;

namespace Gordian.Core.Tests.World
{
    /// <summary>The Mog House furniture (#93): placements from the Mog Safes' extra data, the layout grid, C2S 0x0FB, S2C 0x02E / 0x0FA events.</summary>
    public class MogHouseFurnitureTests
    {
        private const ushort SimpleBed = 2, BrassFlowerpot = 217, HumeMannequin = 256, Chestnut = 639;

        private static readonly Dictionary<ushort, ItemRecord> Records = new()
        {
            [SimpleBed] = new ItemRecord { ItemId = SimpleBed, Name = "Simple Bed", ItemType = MogHouseFurniture.FurnishingItemType },
            [BrassFlowerpot] = new ItemRecord { ItemId = BrassFlowerpot, Name = "Brass Flowerpot", ItemType = MogHouseFurniture.FlowerpotItemType },
            [HumeMannequin] = new ItemRecord { ItemId = HumeMannequin, Name = "H Mannequin", ItemType = MogHouseFurniture.MannequinItemType },
            [Chestnut] = new ItemRecord { ItemId = Chestnut, Name = "Ronfaure Chestnut", ItemType = 1 },
        };

        /// <summary>LandSandBoat's furniture extra data: byte 1 bit 0 second floor, bit 6 placed; x +6, level +7, row +8, rotation +9.</summary>
        internal static byte[] FurnitureExt(bool installed, bool secondFloor, byte x, byte level, byte z, byte rotation)
        {
            var ext = new byte[24];
            ext[1] = (byte)((installed ? 0x40 : 0) | (secondFloor ? 0x01 : 0));
            ext[6] = x;
            ext[7] = level;
            ext[8] = z;
            ext[9] = rotation;
            return ext;
        }

        [Fact]
        public void Placement_ReadsTheExtraData()
        {
            var item = new InventoryItem(SimpleBed, 1, 4, ContainerId.MogSafe, 0, ItemLockFlag.Normal, FurnitureExt(true, false, 2, 0, 21, 3));
            var p = FurniturePlacement.Read(item);
            Assert.True(p.Installed);
            Assert.False(p.SecondFloor);
            Assert.Equal((2, 0, 21, 3), (p.X, p.Level, p.Z, p.Rotation));
            Assert.Equal((ContainerId.MogSafe, (byte)4, SimpleBed), (p.Container, p.Slot, p.ItemId));

            var bare = FurniturePlacement.Read(new InventoryItem(SimpleBed, 1, 5, ContainerId.MogSafe2, 0, ItemLockFlag.Normal));
            Assert.False(bare.Installed);
        }

        [Fact]
        public void MannequinGear_ReadsTheStorageSlots()
        {
            var ext = FurnitureExt(true, false, 1, 0, 1, 0);
            for (int i = 0; i < 8; i++) ext[10 + i] = (byte)(i == 3 ? 7 : 0);
            ext[18] = 2;
            ext[19] = 1;
            var gear = MannequinGear.Read(new InventoryItem(HumeMannequin, 1, 1, ContainerId.MogSafe, 0, ItemLockFlag.Normal, ext));
            Assert.Equal(7, gear.Head);
            Assert.Equal(7, gear[3]);
            Assert.Equal(0, gear[0]);
            Assert.Equal((2, 1), (gear.Race, gear.Pose));
        }

        [Theory]
        [InlineData(0, 0, false, true)]
        [InlineData(5, 17, false, true)]
        [InlineData(6, 17, false, false)] // the block in front of the door
        [InlineData(13, 0, false, false)]
        [InlineData(13, 18, false, true)]
        [InlineData(19, 23, false, true)]
        [InlineData(19, 24, false, false)]
        [InlineData(10, 5, true, true)]   // the second floor has no block
        [InlineData(19, 25, true, true)]
        [InlineData(20, 0, true, false)]
        public void Grid_MatchesTheFloors(int x, int z, bool secondFloor, bool usable) =>
            Assert.Equal(usable, MogHouseFurniture.IsFloorCell(x, z, secondFloor));

        [Fact]
        public void Snapshot_ListsTheFurnishingsOfBothSafes()
        {
            var inv = new InventoryState();
            inv.SetItemAttributes(ContainerId.MogSafe, 3, SimpleBed, 1, 0, ItemLockFlag.Normal, FurnitureExt(true, false, 1, 0, 20, 0));
            inv.SetItemAttributes(ContainerId.MogSafe, 1, Chestnut, 5, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            inv.SetItemAttributes(ContainerId.MogSafe2, 2, BrassFlowerpot, 1, 0, ItemLockFlag.Normal, FurnitureExt(false, false, 0, 0, 0, 0));
            inv.SetItemAttributes(ContainerId.MogSafe, 2, HumeMannequin, 1, 0, ItemLockFlag.Normal, FurnitureExt(true, false, 3, 0, 20, 1));

            var list = MogHouseFurniture.Snapshot(inv, id => Records.TryGetValue(id, out var r) ? r : null);
            Assert.Equal(new[] { HumeMannequin, SimpleBed, BrassFlowerpot }, list.ConvertAll(p => p.ItemId));
            Assert.Empty(MogHouseFurniture.Snapshot(inv, null));
            Assert.True(MogHouseFurniture.IsMannequin(HumeMannequin));
            Assert.False(MogHouseFurniture.IsMannequin(SimpleBed));
        }

        [Fact]
        public void FurnitureTable_ReadsItsRecords_AndTheModelFileRuns()
        {
            // A container of one 0x59 section: the walker's 16-byte header, a record for a 4 x 6 bed and an empty one.
            var table = new byte[16];
            Array.Copy(new byte[] { 0, 0, 2, 0, 4, 6, 70, 0 }, table, 8);
            Array.Copy(new byte[] { 0, 0, 3, 0, 0, 0, 0, 0 }, 0, table, 8, 8);
            var dat = new byte[16 + 16 + 16];
            uint size = (uint)((16 + 16) / 16);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dat.AsSpan(4), 0x59u | (size << 7));
            Array.Copy(table, 0, dat, 16, 16);
            var parsed = FurnitureTable.Parse(dat);
            Assert.Single(parsed);
            Assert.Equal(new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 70), parsed[2]);

            Assert.Equal(32929, FurnitureTable.ModelFileId(2));
            Assert.Equal(0, FurnitureTable.ModelFileId(256)); // mannequins
            Assert.Equal(51464, FurnitureTable.ModelFileId(281));
            Assert.Equal(62825, FurnitureTable.ModelFileId(3598));
        }

        [Fact]
        public void RetailFurniture_MatchesTheTableAndItsMesh()
        {
            string game = RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(game);
            rm.InitializeFileTable();
            Assert.Equal(new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 70), rm.GetFurnitureInfo(SimpleBed));
            Assert.Equal(FurnitureFlags.Wall, rm.GetFurnitureInfo(181)!.Value.Flags); // San d'Orian Flag
            Assert.Null(rm.GetFurnitureInfo(4096));
            var bed = rm.TryLoadFurnitureModel(SimpleBed);
            Assert.NotNull(bed);
            Assert.StartsWith("m_bed_02", bed!.Meshes[0].Name);
            Assert.NotEmpty(bed.Textures);
            Assert.Null(rm.TryLoadFurnitureModel(HumeMannequin));
        }

        [Fact]
        public void RetailStatues_AreActorFiles_ThatFadeIn()
        {
            string game = RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(game);
            rm.InitializeFileTable();
            // Atomos Statue 281: file 51183 + 281 = 51464, a skeleton with one clip idl0, read as a model by its file (#509).
            var atomos = rm.GetFurnitureActor(281);
            Assert.NotNull(atomos);
            Assert.Equal(CharacterEquipmentResolver.FileModelId(51464), atomos!.ModelId);
            var model = Gordian.Core.Resources.EntityModelLoader.LoadMonsterModel(atomos.ModelId, rm.LoadDatBytesByFileId);
            Assert.NotNull(model?.Skeleton);
            Assert.Contains("idl0", model!.Animations.Keys);
            // pop0: to alpha 0 at once, back to the colour as drawn over 86 ticks from tick 4, init at 90.
            var colors = atomos.Appear!.Commands.Where(c => c.Kind == Gordian.Core.Resources.Events.SceneCommandKind.ActorColor).ToList();
            Assert.Equal(new[] { (0, 0, 0x00000000u), (4, 86, 0x80808080u) }, colors.Select(c => (c.StartFrame, c.Duration, c.Color)));
            Assert.Equal(90, atomos.Appear.TotalFrames);
            Assert.True(atomos.HasEffectsRoutine); // efon: its wisps
            Assert.NotNull(rm.GetFurnitureActor(264)); // Stuffed Chocobo
            Assert.NotNull(rm.GetFurnitureActor(294)); // Campfire
            // Meshes and mannequins are not actors.
            Assert.Null(rm.GetFurnitureActor(SimpleBed));
            Assert.Null(rm.GetFurnitureActor(HumeMannequin));
            Assert.Null(rm.GetFurnitureActor(303)); // CS Gold Cup, a mesh in the same run of files
            Assert.Null(rm.TryLoadFurnitureModel(281));
        }

        [Fact]
        public void FileModelIds_NameTheirFile_AndNeverAServersModel()
        {
            Assert.Equal(51464, CharacterEquipmentResolver.GetMonsterFileId(CharacterEquipmentResolver.FileModelId(51464)));
            Assert.True(CharacterEquipmentResolver.FileModelIdBase > ushort.MaxValue);
            Assert.Equal(1300 + 5, CharacterEquipmentResolver.GetMonsterFileId(5));
        }

        [Fact]
        public void WallSlots_AreWalkedByPlace()
        {
            // East: 0 north, 1 south. West: 2 south, 3 middle, 4 north (retail 0x0FA, 2026-11-07: slot 1 on the east wall's south end).
            Assert.Equal(1, MogHouseFurniture.WallSlotToward(0, 0, -1));
            Assert.Equal(0, MogHouseFurniture.WallSlotToward(0, 0, 1));
            Assert.Equal(4, MogHouseFurniture.WallSlotToward(0, -1, 0));
            Assert.Equal(2, MogHouseFurniture.WallSlotToward(1, -1, 0));
            Assert.Equal(1, MogHouseFurniture.WallSlotToward(2, 1, 0));
            Assert.Equal(2, MogHouseFurniture.WallSlotToward(2, -1, 0));
            Assert.Equal(3, MogHouseFurniture.WallSlotToward(2, 0, 1));
            Assert.Equal(4, MogHouseFurniture.WallSlotToward(3, 0, 1));
        }

        [Fact]
        public void Placement_PutsTheMeshAtTheFootprintsMiddle()
        {
            var bed = new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 70);
            // The room's middle is the grid's: (10, 12) on the first floor. x runs east, display x west.
            var at = MogHouseFurniture.FloorTransform(bed, 8, 9, 0, 0, false).Translation;
            Assert.Equal(0f, at.X, 3);
            Assert.Equal(0f, at.Z, 3);
            // Turned, the footprint is 6 x 4 and level 10 is a yalm up.
            at = MogHouseFurniture.FloorTransform(bed, 0, 0, 10, 1, false).Translation;
            Assert.Equal(6f - 3 * 0.6f, at.X, 3);
            Assert.Equal(1f, at.Y, 3);
            Assert.Equal(-7.2f + 2 * 0.6f, at.Z, 3);
            Assert.Equal((6, 4), MogHouseFurniture.Footprint(bed, 3));

            // The second floor's rows run 26, so its grid starts further south.
            Assert.Equal(-7.8f, MogHouseFurniture.CellCorner(0, 0, true).Z, 3);
            Assert.NotNull(MogHouseFurniture.WallTransform(4, false));
            Assert.Null(MogHouseFurniture.WallTransform(5, false));
            Assert.NotNull(MogHouseFurniture.WallTransform(0, true));
            Assert.Null(MogHouseFurniture.WallTransform(92, true));
        }

        [Theory]
        // Retail on local LSB, 2026-12-13 (#509): each slot a San d'Orian Flag was put in (C2S 0x0FA x and v) and where it hung.
        [InlineData(83, MogHouseWall.East, 8, 3, 1)] // east wall, north column, bottom row
        [InlineData(67, MogHouseWall.East, 4, 3, 1)] // east wall, middle section's middle column
        [InlineData(19, MogHouseWall.West, 4, 3, 3)]
        [InlineData(38, MogHouseWall.North, 0, 2, 0)] // D, the north wall's west section
        [InlineData(39, MogHouseWall.North, 0, 3, 0)]
        [InlineData(40, MogHouseWall.North, 1, 0, 0)] // E's top row, above the divider
        [InlineData(43, MogHouseWall.North, 1, 3, 0)]
        [InlineData(85, MogHouseWall.South, 0, 1, 2)] // J, west of the stairs
        [InlineData(89, MogHouseWall.South, 2, 1, 2)] // K, east of them
        public void SecondFloorWallSlots_AreWhereRetailHangsThem(int slot, MogHouseWall wall, int column, int row, int rotation)
        {
            var place = MogHouseFurniture.SecondFloorWallSlotPlace(slot)!.Value;
            Assert.Equal((wall, column, row), (place.Wall, place.Column, place.Row));
            Assert.Equal(rotation, MogHouseFurniture.WallRotation(slot, true));
        }

        [Fact]
        public void SecondFloorWallSlots_HangOnTheRoomsWalls()
        {
            // Display space: x west, y up, z north. Slot 83: the east wall (x -6.2), its north section's north column, bottom row.
            var at = MogHouseFurniture.WallTransform(83, true)!.Value;
            Assert.Equal(-MogHouseFurniture.SecondFloorSideWallX, at.Translation.X, 3);
            Assert.Equal(5.18f + 1.05f, at.Translation.Z, 3);
            Assert.Equal(1.8f, at.Translation.Y, 3);
            // The mesh faces -Z; on the east wall it faces west, into the room (display +x).
            Assert.Equal(1f, Vector3.TransformNormal(-Vector3.UnitZ, at).X, 3);
            // Slot 40, E's top row: the north wall's middle, facing south.
            at = MogHouseFurniture.WallTransform(40, true)!.Value;
            Assert.Equal(new Vector3(0f, 5.6f, MogHouseFurniture.SecondFloorEndWallZ), at.Translation);
            Assert.Equal(-1f, Vector3.TransformNormal(-Vector3.UnitZ, at).Z, 3);
            // J and K sit either side of the stairs, facing north.
            Assert.Equal(4.0f, MogHouseFurniture.WallTransform(84, true)!.Value.Translation.X, 3);
            Assert.Equal(-4.0f, MogHouseFurniture.WallTransform(88, true)!.Value.Translation.X, 3);
            Assert.Equal(1f, Vector3.TransformNormal(-Vector3.UnitZ, MogHouseFurniture.WallTransform(88, true)!.Value).Z, 3);
            // Every slot has a place, and no two share one.
            var places = new HashSet<Vector3>();
            for (int slot = 0; slot < MogHouseFurniture.SecondFloorWallSlots; slot++) Assert.True(places.Add(MogHouseFurniture.WallTransform(slot, true)!.Value.Translation));
        }

        [Fact]
        public void SecondFloorWallSlots_AreWalkedAsRetailWalksThem()
        {
            // Retail on local LSB, 2026-12-13 (#509), Layout with a San d'Orian Flag in hand.
            int Walk(int slot, params (int Dx, int Dz)[] moves)
            {
                foreach (var (dx, dz) in moves) slot = MogHouseFurniture.WallSlotToward(slot, dx, dz, secondFloor: true);
                return slot;
            }
            (int, int) up = (0, 1), down = (0, -1), left = (-1, 0), right = (1, 0);
            Assert.Equal(67, Walk(83, down, down, down, down)); // a column south each, across the post into H
            Assert.Equal(64, Walk(67, right, right, right)); // Right raises a row on the east wall
            Assert.Equal(64, Walk(64, right)); // and stops at the top row
            Assert.Equal(19, Walk(64, left, left, left, left)); // past the bottom row to the west wall's same column
            Assert.Equal(35, Walk(19, up, up, up, up)); // C's north column
            Assert.Equal(39, Walk(35, up)); // on to D, the north wall's west section, same row
            Assert.Equal(38, Walk(39, up)); // Up raises a row on the north wall
            Assert.Equal(34, Walk(38, left)); // D's third row to the west wall's north column, same row
            Assert.Equal(86, Walk(34, down, down, down, down, down, down, down, down, down)); // the whole west wall, on to J
            Assert.Equal(85, Walk(86, down)); // Down raises a row on the south wall
            Assert.Equal(89, Walk(85, right)); // J to K across the stairs
            Assert.Equal(91, Walk(89, up, up)); // Up lowers a row on the south wall
            Assert.Equal(87, Walk(91, left));
            Assert.Equal(39, Walk(87, up)); // past J's bottom row to D's
            Assert.Equal(43, Walk(39, right)); // D to E
            Assert.Equal(40, Walk(43, up, up, up));
        }

        [Fact]
        public void C2S_0x0FB_BankIn_Builds()
        {
            byte[] p = ProgressionPacketBuilder.BuildMyRoomBankIn(SimpleBed, 9, (byte)ContainerId.MogSafe2, 5);
            Assert.Equal(8, p.Length);
            Assert.Equal(0x0FB | (2 << 9), p[0] | (p[1] << 8));
            Assert.Equal(5, p[2] | (p[3] << 8));
            Assert.Equal(SimpleBed, p[4] | (p[5] << 8));
            Assert.Equal(9, p[6]);
            Assert.Equal((byte)ContainerId.MogSafe2, p[7]);
        }

        [Fact]
        public async Task Module_RaisesTheMoogleMenuAndOperationEvents_AndSendsBankIn()
        {
            var state = new ProgressionState();
            var sent = new List<byte[]>();
            var module = new ProgressionPacketModule(state, new LocalPlayerState(), (m, _) => { sent.Add(m.ToArray()); return Task.CompletedTask; });
            var dispatcher = new PacketDispatcher();
            module.Register(dispatcher);
            int menus = 0;
            MyRoomOperationInfo? op = null;
            state.MogMenuOpened += () => menus++;
            state.MyRoomOperationReceived += o => op = o;

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x02E, 4, 1), ReadOnlySpan<byte>.Empty));
            Assert.Equal(1, menus);
            Assert.True(state.MogMenuPending);

            var payload = new byte[12];
            payload[0] = (byte)SimpleBed;
            payload[2] = (byte)MyRoomOperationResult.Layout;
            payload[6] = 3;
            payload[7] = (byte)ContainerId.MogSafe;
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0FA, 16, 2), payload));
            Assert.Equal(new MyRoomOperationInfo(SimpleBed, MyRoomOperationResult.Layout, 3, ContainerId.MogSafe), op);

            await module.SendMyRoomBankInAsync(SimpleBed, 3, ContainerId.MogSafe);
            Assert.Equal(0x0FB, sent[^1][0] | ((sent[^1][1] & 1) << 8));
        }

        /// <summary>
        /// A zone-in empties the Mog Safes (#509): the server resends them, and on a visit with the host's pieces at slots 1-N,
        /// so a slot it does not resend must not keep the last zone's piece. Other containers and the mannequins' looks (S2C
        /// 0x026 may come before the zone-in) are left alone.
        /// </summary>
        [Fact]
        public void ZoneIn_EmptiesTheMogSafes()
        {
            var inv = new InventoryState();
            inv.SetItemAttributes(ContainerId.MogSafe, 3, SimpleBed, 1, 0, ItemLockFlag.Normal, FurnitureExt(true, false, 1, 0, 20, 0));
            inv.SetItemAttributes(ContainerId.MogSafe2, 2, BrassFlowerpot, 1, 0, ItemLockFlag.Normal, FurnitureExt(true, false, 0, 0, 0, 0));
            inv.SetItemAttributes(ContainerId.Inventory, 1, Chestnut, 5, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            inv.SetMannequinLook(ContainerId.MogSafe, 4, new MannequinLook(1, 2, 3, 4, 5, 6, 7, 8, 1, 0));
            var removed = new List<(ContainerId, byte)>();
            inv.ItemChanged += (container, slot, item) => { if (item == null) removed.Add((container, slot)); };

            Assert.Equal(2, inv.ClearMogSafesForZoneIn());

            Assert.Empty(inv.SnapshotItems(ContainerId.MogSafe));
            Assert.Empty(inv.SnapshotItems(ContainerId.MogSafe2));
            Assert.Single(inv.SnapshotItems(ContainerId.Inventory));
            Assert.NotNull(inv.GetMannequinLook(ContainerId.MogSafe, 4));
            Assert.Equal(new[] { (ContainerId.MogSafe, (byte)3), (ContainerId.MogSafe2, (byte)2) }, removed);
        }

        private static FurniturePlacement Piece(ushort itemId, byte x, byte z, byte rotation = 0, byte level = 0, bool installed = true, bool secondFloor = false) =>
            new(ContainerId.MogSafe, 1, itemId, installed, secondFloor, x, level, z, rotation);

        private static readonly Dictionary<ushort, FurnitureInfo> Infos = new()
        {
            [SimpleBed] = new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 120),
            [BrassFlowerpot] = new FurnitureInfo(FurnitureFlags.OnTable | FurnitureFlags.Flowerpot, 1, 1, 30),
            [900] = new FurnitureInfo(FurnitureFlags.Wall, 2, 1, 100),
        };

        private static FurnitureInfo? InfoOf(ushort id) => Infos.TryGetValue(id, out var info) ? info : null;

        private static readonly FurniturePlacement[] MixedPieces =
        {
            Piece(SimpleBed, 0, 18),
            Piece(SimpleBed, 14, 18, installed: false),
            Piece(SimpleBed, 14, 18, secondFloor: true),
            Piece(BrassFlowerpot, 1, 19, level: 12),
            Piece(900, 2, 0),
        };

        /// <summary>A placed floor piece is a closed box over its footprint (#509); wall pieces, stacked, unplaced and other-floor ones are not.</summary>
        [Fact]
        public void Collision_IsABoxOverEachPlacedFloorPiece()
        {
            var triangles = MogHouseFurniture.CollisionTriangles(MixedPieces, InfoOf, secondFloor: false, cameraCollides: true);
            Assert.Equal(10, triangles.Count); // four sides and a lid, two triangles each
            Assert.Equal(8, triangles.FindAll(t => t.IsWall).Count);
            Assert.All(triangles, t => Assert.False(t.CameraTransparent));

            var (x0, z0) = MogHouseFurniture.CellCorner(0, 18, false);
            var (x1, z1) = MogHouseFurniture.CellCorner(4, 24, false);
            var corners = triangles.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            Assert.Equal(x0, corners.Min(v => v.X), 4);
            Assert.Equal(x1, corners.Max(v => v.X), 4);
            Assert.Equal(z0, corners.Min(v => v.Z), 4);
            Assert.Equal(z1, corners.Max(v => v.Z), 4);
            Assert.Equal(-1.2f, corners.Min(v => v.Y), 4); // the table's 120 hundredths, -Y up
            Assert.Equal(0f, corners.Max(v => v.Y), 4);
        }

        /// <summary>A quarter turn swaps the footprint's cells across and deep.</summary>
        [Fact]
        public void Collision_QuarterTurn_SwapsTheFootprint()
        {
            var corners = MogHouseFurniture.CollisionTriangles(new[] { Piece(SimpleBed, 0, 18, rotation: 1) }, InfoOf, false, true)
                .SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
            var (x1, z1) = MogHouseFurniture.CellCorner(6, 22, false);
            Assert.Equal(x1, corners.Max(v => v.X), 4);
            Assert.Equal(z1, corners.Max(v => v.Z), 4);
        }

        /// <summary>Config's "Furniture Camera Collision" off: the boxes are camera-transparent and still walls.</summary>
        [Fact]
        public void Collision_CameraSettingOff_LetsTheCameraThrough()
        {
            var triangles = MogHouseFurniture.CollisionTriangles(MixedPieces, InfoOf, false, cameraCollides: false);
            Assert.All(triangles, t => Assert.True(t.CameraTransparent));
            Assert.Equal(8, triangles.FindAll(t => t.IsWall).Count);
        }

        private static ZoneCollisionMesh Floor() => new(new List<CollisionTriangle>
        {
            new(new Vector3(-10, 0, -10), new Vector3(10, 0, -10), new Vector3(10, 0, 10), -Vector3.UnitY, false, CollisionTerrain.Wood, false),
            new(new Vector3(-10, 0, -10), new Vector3(10, 0, 10), new Vector3(-10, 0, 10), -Vector3.UnitY, false, CollisionTerrain.Wood, false),
        });

        /// <summary>The furniture set before the room's mesh is added once the mesh comes (a zone-in's order), and cleared after (#509).</summary>
        [Fact]
        public void World_AddsTheFurnitureToTheRoomsCollision_WhicheverComesFirst()
        {
            var room = Floor();
            var world = new WorldState();
            world.SetMogHouseFurnitureCollision(MogHouseFurniture.CollisionTriangles(new[] { Piece(SimpleBed, 0, 18) }, InfoOf, false, true));
            Assert.Null(world.Collision);

            world.Collision = room;
            Assert.Equal(12, world.Collision!.TriangleCount);
            Assert.Same(room, world.ZoneCollision);
            Assert.Same(world.Collision, world.CollisionFor(room));

            // The same furniture read again (every Mog Safe slot and char sync) keeps the mesh rather than rebuilding it.
            var furnished = world.Collision;
            world.SetMogHouseFurnitureCollision(MogHouseFurniture.CollisionTriangles(new[] { Piece(SimpleBed, 0, 18) }, InfoOf, false, true));
            Assert.Same(furnished, world.Collision);

            world.SetMogHouseFurnitureCollision(Array.Empty<CollisionTriangle>());
            Assert.Same(room, world.Collision);
        }

        /// <summary>A zone change drops the furnished mesh with the room's.</summary>
        [Fact]
        public void World_ZoneChange_DropsTheFurnishedMesh()
        {
            var world = new WorldState();
            world.Collision = Floor();
            world.SetMogHouseFurnitureCollision(MogHouseFurniture.CollisionTriangles(new[] { Piece(SimpleBed, 0, 18) }, InfoOf, false, true));
            world.CurrentZoneId = 231;
            Assert.Null(world.Collision);
        }

        /// <summary>The player walking into the bed's side stops short of it, and the camera's ray from above meets its lid.</summary>
        [Fact]
        public void World_FurnishedRoom_BlocksThePlayerAndTheCamera()
        {
            var world = new WorldState();
            world.Collision = Floor();
            world.SetMogHouseFurnitureCollision(MogHouseFurniture.CollisionTriangles(new[] { Piece(SimpleBed, 0, 18) }, InfoOf, false, true));

            var (bedWest, bedSouth) = MogHouseFurniture.CellCorner(0, 18, false);
            var (bedEast, bedNorth) = MogHouseFurniture.CellCorner(4, 24, false);
            float z = (bedSouth + bedNorth) / 2;
            var end = world.Collision!.ResolveWalls(new Vector3(bedWest - 2f, 0f, z), new Vector3(bedEast, 0f, z), 0.3f, 0.61f, 1.6f);
            Assert.True(end.X < bedWest, $"walked to {end.X}, the bed starts at {bedWest}");
            Assert.True(world.Collision.TryRaycast(new Vector3(bedWest + 0.3f, -3f, z), new Vector3(bedWest + 0.3f, 1f, z), true, out _));
        }
    }
}

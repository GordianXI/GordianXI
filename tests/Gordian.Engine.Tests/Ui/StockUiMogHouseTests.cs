// tests/Gordian.Engine.Tests/Ui/StockUiMogHouseTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The Mog House menus (#93): the moogle's menu, Layout (C2S 0x0FA / 0x0FB), Open Mog House / Remodel (0x0CB), the mannequin (0x03B).</summary>
    public class StockUiMogHouseTests
    {
        private const ushort SimpleBed = 2, OakBed = 3, OakTable = 24, Vase = 150, Flag = 181, BrassFlowerpot = 217, HumeMannequin = 256, AtomosStatue = 281, BronzeCap = 12448, LeatherVest = 12568, BronzeSword = 16535, BronzeKnife = 16465;

        private static readonly Dictionary<ushort, ItemRecord> Records = new()
        {
            [SimpleBed] = new ItemRecord { ItemId = SimpleBed, Name = "Simple Bed", ItemType = MogHouseFurniture.FurnishingItemType, EquipSlotsMask = 2 },
            [OakBed] = new ItemRecord { ItemId = OakBed, Name = "Oak Bed", ItemType = MogHouseFurniture.FurnishingItemType },
            [OakTable] = new ItemRecord { ItemId = OakTable, Name = "Oak Table", ItemType = MogHouseFurniture.FurnishingItemType },
            [Vase] = new ItemRecord { ItemId = Vase, Name = "Vase", ItemType = MogHouseFurniture.FurnishingItemType },
            [Flag] = new ItemRecord { ItemId = Flag, Name = "San d'Orian Flag", ItemType = MogHouseFurniture.FurnishingItemType },
            [BrassFlowerpot] = new ItemRecord { ItemId = BrassFlowerpot, Name = "Brass Flowerpot", ItemType = MogHouseFurniture.FlowerpotItemType },
            [HumeMannequin] = new ItemRecord { ItemId = HumeMannequin, Name = "H Mannequin", ItemType = MogHouseFurniture.MannequinItemType, EquipSlotsMask = 28 },
            [AtomosStatue] = new ItemRecord { ItemId = AtomosStatue, Name = "Atomos Statue", ItemType = MogHouseFurniture.FurnishingItemType },
            [BronzeCap] = new ItemRecord { ItemId = BronzeCap, Name = "Bronze Cap", ItemType = 5, EquipSlotsMask = 1 << (int)EquipSlotId.Head },
            [LeatherVest] = new ItemRecord { ItemId = LeatherVest, Name = "Leather Vest", ItemType = 5, EquipSlotsMask = 1 << (int)EquipSlotId.Body },
            [BronzeSword] = new ItemRecord { ItemId = BronzeSword, Name = "Bronze Sword", ItemType = 4, EquipSlotsMask = (1 << (int)EquipSlotId.Main) | (1 << (int)EquipSlotId.Sub) },
            [BronzeKnife] = new ItemRecord { ItemId = BronzeKnife, Name = "Bronze Knife", ItemType = 4, EquipSlotsMask = (1 << (int)EquipSlotId.Main) | (1 << (int)EquipSlotId.Sub) },
        };

        private static readonly Dictionary<ushort, FurnitureInfo> Furniture = new()
        {
            [SimpleBed] = new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 70),
            [OakBed] = new FurnitureInfo(FurnitureFlags.Floor, 4, 6, 110),
            [OakTable] = new FurnitureInfo(FurnitureFlags.Surface, 3, 4, 100),
            [Vase] = new FurnitureInfo(FurnitureFlags.OnTable, 1, 1, 10),
            [Flag] = new FurnitureInfo(FurnitureFlags.Wall, 3, 1, 250),
            [BrassFlowerpot] = new FurnitureInfo(FurnitureFlags.OnTable | FurnitureFlags.Flowerpot, 1, 1, 100),
            [HumeMannequin] = new FurnitureInfo(FurnitureFlags.Floor, 3, 2, 1),
            [AtomosStatue] = new FurnitureInfo(FurnitureFlags.OnTable, 1, 1, 1),
        };

        private static UiMenuDefinition List(string name, short x, short y, int count)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= count; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 21, Y = (short)(5 + 16 * (i - 1)), Width = 88, Height = 16,
                    NavUp = (sbyte)(i == 1 ? count : i - 1), NavDown = (sbyte)(i == count ? 1 : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = x, Y = y, Width = 112, Height = (short)(8 + 16 * count) }, Buttons = buttons };
        }

        /// <summary><c>inspect</c> as the DAT authors it: the 4 x 4 grid by columns, button 17 under it.</summary>
        private static UiMenuDefinition MannequinFrame()
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= 16; i++)
            {
                int c = (i - 1) / 4, r = (i - 1) % 4;
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = (short)(24 + 34 * c), Y = (short)(11 + 34 * r), Width = 32, Height = 32,
                    NavUp = (sbyte)(r == 0 ? 17 : i - 1), NavDown = (sbyte)(r == 3 ? 17 : i + 1), NavLeft = (sbyte)(c == 0 ? i + 12 : i - 4), NavRight = (sbyte)(c == 3 ? i - 12 : i + 4),
                });
            }
            buttons.Add(new UiMenuButton { ButtonId = 17, X = 48, Y = 148, Width = 88, Height = 16, NavUp = 4, NavDown = 1, NavLeft = 17, NavRight = 17 });
            return new UiMenuDefinition { Name = StockUiCheck.MenuName, Frame = new UiMenuFrame { X = 16, Y = 48, Width = 182, Height = 190 }, Buttons = buttons };
        }

        private static UiMenuDefinition ItemList() => new()
        {
            Name = StockUiItems.ListMenu,
            Frame = new UiMenuFrame { X = 16, Y = 48, Width = 182, Height = 190, HelpTextId = 3 },
            Buttons = Enumerable.Range(1, StockUiItems.ListRows).Select(i => new UiMenuButton
            {
                ButtonId = (short)i, X = 3, Y = (short)(6 + 18 * (i - 1)), Width = 132, Height = 16,
                NavUp = (sbyte)(i == 1 ? 1 : i - 1), NavDown = (sbyte)(i == StockUiItems.ListRows ? i : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
            }).ToList(),
        };

        private static UiResourceLibrary Library() => UiResourceLibrary.FromDefinitions(new[]
        {
            List(StockUiMogHouse.MoogleMenu, 16, 208, 7),
            List(StockUiMogHouse.AwayMoogleMenu, 16, 272, 3),
            List(StockUiMenuEntries.MainMenu, 384, 48, 12),
            List(StockUiMogHouse.SafeMenu, 384, 48, 2),
            MannequinFrame(),
            ItemList(),
            List(StockUiMogHouse.LayoutFloorMenu, 16, 240, 3),
            List(StockUiMogHouse.LayoutPieceMenu, 16, 224, 4),
            List(StockUiMogHouse.ClearAllMenu, 16, 256, 2),
            List(StockUiMogHouse.LayoutMannequinMenu, 16, 208, 5),
            List(StockUiViewHouse.MenuName, 384, 48, 15),
            List(StockUiViewHouse.HomeMenuName, 16, 80, 15),
            List(StockUiViewHouse.AwayMenuName, 16, 96, 14),
            List(StockUiViewHouse.OptionsMenu, 384, 48, 3),
            List(StockUiMenuEntries.MessageYesNoMenu, 130, 200, 2),
            new UiMenuDefinition
            {
                Name = StockUiMogHouse.StyleListMenu,
                Frame = new UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88, HelpTextId = 937, TitleTextId = 182 },
                Buttons = Enumerable.Range(1, 5).Select(i => new UiMenuButton
                {
                    ButtonId = (short)i, X = 0, Y = (short)(4 + 16 * (i - 1)), Width = 356, Height = 16,
                    NavUp = (sbyte)Math.Max(1, i - 1), NavDown = (sbyte)Math.Min(5, i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                }).ToList(),
            },
            new UiMenuDefinition
            {
                Name = StockUiMenuController.QueryMenu,
                Frame = new UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88 },
                Buttons = Enumerable.Range(1, 3).Select(i => new UiMenuButton { ButtonId = (short)i, X = 28, Y = (short)(28 + 20 * (i - 1)), Width = 132, Height = 16 }).ToList(),
            },
        });

        private sealed class House : IStockUiMogHouse
        {
            public readonly List<string> Sent = new();
            public bool OnSecondFloor { get; set; }
            public bool ShowsFurniture { get; set; } = true;
            public bool ShowsOwnFurniture { get; set; } = true;
            public bool Visiting { get; set; }
            public bool SecondFloorUnlocked { get; set; } = true;

            private Task Record(string packet)
            {
                lock (Sent) Sent.Add(packet);
                return Task.CompletedTask;
            }

            public Task PlaceAsync(FurniturePlacement piece, bool secondFloor, byte x, byte level, byte z, byte rotation) =>
                Record($"0x0FA {piece.ItemId} {(byte)piece.Container}:{piece.Slot} f{(secondFloor ? 1 : 0)} {x},{level},{z} r{rotation}");
            public Task FinishLayoutAsync() => Record("0x0FA 0");
            public Task ClearAwayAsync(FurniturePlacement piece) => Record($"0x0FB {piece.ItemId} {(byte)piece.Container}:{piece.Slot}");
            public Task SetHouseOpenAsync(bool open) => Record(open ? "0x0CB Open" : "0x0CB Close");
            public Task RemodelAsync(ushort style) => Record($"0x0CB Remodel {style}");
            public Task MannequinAsync(SubcontainerKind kind, FurniturePlacement mannequin, SubcontainerSlotIndex slot, byte storageSlot) =>
                Record($"0x03B {kind} {(byte)mannequin.Container}:{mannequin.Slot} {slot} {storageSlot}");
        }

        private sealed class Harness
        {
            public readonly InventoryState Inventory = new();
            public readonly StockUiMenuController Menus = new() { Library = Library() };
            public readonly House House = new();
            public readonly List<string> Notices = new();
            public bool InMogHouse = true;

            public Harness()
            {
                Menus.Inventory = Inventory;
                Menus.ItemLookup = id => Records.TryGetValue(id, out var r) ? r : null;
                Menus.MogHouse = House;
                Menus.InMogHouse = () => InMogHouse;
                Menus.NoticePosted += Notices.Add;
                Menus.ReplyPosted += Notices.Add;
                Menus.MogHouseLayout.InfoOf = id => Furniture.TryGetValue(id, out var info) ? info : null;
                Inventory.SetContainerSizes(ContainerId.Inventory, 80, 80);
                Inventory.SetContainerSizes(ContainerId.MogSafe, 80, 80);
                Inventory.SetContainerSizes(ContainerId.MogSafe2, 80, 80);
                // A placed bed at (2, 16), a mannequin at (16, 4), an oak bed and a flowerpot in the safes.
                Inventory.SetItemAttributes(ContainerId.MogSafe, 1, SimpleBed, 1, 0, ItemLockFlag.Normal, Ext(true, 2, 16, 0));
                Inventory.SetItemAttributes(ContainerId.MogSafe, 2, HumeMannequin, 1, 0, ItemLockFlag.Normal, MannequinExt(16, 4, head: 3));
                Inventory.SetItemAttributes(ContainerId.MogSafe, 3, OakBed, 1, 0, ItemLockFlag.Normal, Ext(false, 0, 0, 0));
                Inventory.SetItemAttributes(ContainerId.MogSafe2, 1, BrassFlowerpot, 1, 0, ItemLockFlag.Normal, Ext(false, 0, 0, 0));
                Inventory.SetItemAttributes(ContainerId.Storage, 3, BronzeCap, 1, 0, ItemLockFlag.Mannequin, ReadOnlySpan<byte>.Empty);
                Inventory.SetItemAttributes(ContainerId.Storage, 4, LeatherVest, 1, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            }

            public void Moogle(int button)
            {
                Assert.True(Menus.OpenMoogleMenu());
                Assert.Equal(StockUiMogHouse.MoogleMenu, Menus.Top!.Name);
                Menus.Top!.SelectedButtonId = button;
                Menus.Activate();
            }

            public void Choose(int button)
            {
                Menus.Top!.SelectedButtonId = button;
                Menus.Activate();
            }

            /// <summary>Confirm on a query's option (1-based, the list's first rows).</summary>
            public void Answer(int option)
            {
                var query = Menus.Top!;
                Assert.True(query.IsQuery);
                query.FirstRow = Math.Max(0, option - query.VisibleRows);
                query.SelectedButtonId = option - query.FirstRow;
                Menus.Activate();
            }

            /// <summary>The piece in hand to a cell, a step at a time.</summary>
            public void HoldTo(int x, int z)
            {
                var layout = Menus.MogHouseLayout;
                while (layout.HeldX != x) Menus.MoveLayoutCursor(Math.Sign(x - layout.HeldX), 0);
                while (layout.HeldZ != z) Menus.MoveLayoutCursor(0, Math.Sign(z - layout.HeldZ));
            }

            /// <summary>Confirm on an item of the open Mog Safe list.</summary>
            public void Pick(ushort itemId)
            {
                var list = Menus.Top!;
                Assert.Equal(StockUiItemListKind.Picker, list.ItemListKind);
                list.FirstRow = 0;
                list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == itemId) + 1;
                Menus.Activate();
            }
        }

        private static byte[] Ext(bool installed, byte x, byte z, byte rotation, bool secondFloor = false)
        {
            var ext = new byte[24];
            ext[1] = (byte)((installed ? 0x40 : 0) | (secondFloor ? 0x01 : 0));
            ext[6] = x;
            ext[8] = z;
            ext[9] = rotation;
            return ext;
        }

        private static byte[] MannequinExt(byte x, byte z, byte head, byte main = 0)
        {
            var ext = Ext(true, x, z, 0);
            ext[10] = main;
            ext[13] = head;
            return ext;
        }

        [Fact]
        public void MoogleMenu_OpensMyroomAtHome_AndMogextAway()
        {
            var h = new Harness();
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
            h.InMogHouse = false;
            // Over a window it is ignored without a line (retail on local LSB, 2026-12-23, #1567).
            Assert.False(h.Menus.OpenMoogleMenu());
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
            Assert.Empty(h.Notices);
            h.Menus.CloseAll();
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.Equal(StockUiMogHouse.AwayMoogleMenu, h.Menus.Top!.Name);
            Assert.Single(h.Menus.OpenMenus);
        }

        /// <summary>
        /// #1596: the Mog House moogle's Storage opens the DAT's <c>storage</c> on the log, with Storage third and lit at no slots;
        /// Switch and Cancel both go back to it. The main menu's View House stays <c>mogcont</c> (retail on local LSB, 2026-12-23).
        /// </summary>
        [Fact]
        public void HomeMoogle_OpensItsOwnListOfStorages()
        {
            var h = new Harness();
            h.Moogle(1); // Storage
            var storages = h.Menus.Top!;
            Assert.Equal(StockUiViewHouse.HomeMenuName, storages.Name);
            Assert.True(StockUiViewHouse.IsStorageMenu(storages.Name));
            Assert.True(StockUiMogHouse.StandsOnLog(storages.Name));
            Assert.Equal(Enumerable.Range(1, 15), StockUiViewHouse.HomeStorages.Select(s => s.Button));
            Assert.Equal(new[] { ContainerId.MogSafe, ContainerId.MogSafe2, ContainerId.Storage, ContainerId.MogLocker }, StockUiViewHouse.HomeStorages.Take(4).Select(s => s.Container));
            Assert.False(storages.IsGreyed(3)); // Storage: no size from the server
            Assert.True(storages.IsGreyed(5)); // Mog Satchel: neither

            h.Choose(1); // Mog Safe
            var safe = h.Menus.Top!;
            Assert.Equal(ContainerId.MogSafe, safe.ItemContainer);
            Assert.Equal(ContainerId.Inventory, safe.StoragePartner);
            Assert.True(h.Menus.ToggleItemOptions());
            h.Choose(StockUiViewHouse.SwitchButton);
            Assert.Same(storages, h.Menus.Top);
            h.Choose(3);
            Assert.Equal(ContainerId.Storage, h.Menus.Top!.ItemContainer);
            h.Menus.CloseTop();
            Assert.Same(storages, h.Menus.Top);
            h.Menus.CloseTop();
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
        }

        /// <summary>
        /// #1482: a travelling moogle's own list of storages has no Storage and moves the Mog Safe's and Locker's items as at home
        /// (retail on local LSB, 2026-12-22); a Mog Locker with no access stays locked.
        /// </summary>
        [Fact]
        public void AwayMoogle_MovesTheSafesAndLockersItems()
        {
            var h = new Harness { InMogHouse = false };
            h.Inventory.SetContainerSizes(ContainerId.MogLocker, 80, 80);
            h.Inventory.SetItemAttributes(ContainerId.MogLocker, 1, BronzeCap, 1, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            Assert.True(h.Menus.OpenMoogleMenu());
            h.Choose(1); // Storage
            var storages = h.Menus.Top!;
            Assert.Equal(StockUiViewHouse.AwayMenuName, storages.Name);
            Assert.True(StockUiMogHouse.StandsOnLog(storages.Name));
            Assert.DoesNotContain(StockUiViewHouse.AwayStorages, s => s.Container == ContainerId.Storage);
            Assert.True(storages.IsGreyed(4)); // Mog Satchel: no size from the server

            foreach (int button in new[] { 1, 3 }) // Mog Safe, Mog Locker
            {
                h.Choose(button);
                var list = h.Menus.Top!;
                Assert.Equal(StockUiItemListKind.Storage, list.ItemListKind);
                Assert.Equal(ContainerId.Inventory, list.StoragePartner);
                Assert.Contains(list.ItemRows, row => !row.Greyed);
                h.Menus.CloseTop();
                Assert.Same(storages, h.Menus.Top);
            }
            Assert.False(h.Menus.CanMoveFromStorage(ContainerId.MogSafe)); // the main menu's View House

            h.Inventory.SetContainerSizes(ContainerId.MogLocker, 80, 0, locked: true);
            Assert.False(h.Menus.CanMoveFromStorage(ContainerId.MogLocker, throughMoogle: true));
        }

        [Fact]
        public void OnAVisit_TheHostsFurnitureShows_AndLayoutIsGreyed()
        {
            // #509: a visitor's Mog Safes hold the host's placed pieces (LandSandBoat SendInventory): they are drawn, not laid out.
            var h = new Harness();
            h.House.ShowsOwnFurniture = false;
            int read = 0;
            h.Menus.MogHouseFurnitureRead += () => read++;
            h.Menus.OnMogHouseFurnitureChanged();
            Assert.Equal(1, read);
            Assert.NotEmpty(h.Menus.MogHouseLayout.Pieces);
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.True(h.Menus.Top!.IsGreyed(StockUiMogHouse.LayoutButton));
            h.Choose(StockUiMogHouse.LayoutButton);
            Assert.False(h.Menus.MogHouseLayout.Active);
            Assert.Empty(h.House.Sent);
            Assert.Empty(h.Notices); // retail does nothing visible there (#951)
        }

        [Fact]
        public void AwayFromTheHomeNationsHouse_NoFurnitureShows_AndLayoutIsGreyed()
        {
            // #591 / #509: another city's house shows no furniture, and Layout cannot start.
            var h = new Harness();
            h.House.ShowsFurniture = false;
            h.House.ShowsOwnFurniture = false;
            h.Menus.OnMogHouseFurnitureChanged();
            Assert.Empty(h.Menus.MogHouseLayout.Pieces);
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.True(h.Menus.Top!.IsGreyed(StockUiMogHouse.LayoutButton));
            h.Choose(StockUiMogHouse.LayoutButton);
            Assert.False(h.Menus.MogHouseLayout.Active);
            Assert.Empty(h.House.Sent);

            // Back home the pieces come back and Layout works.
            h.Menus.CloseAll();
            h.House.ShowsFurniture = true;
            h.House.ShowsOwnFurniture = true;
            h.Menus.OnMogHouseFurnitureChanged();
            Assert.NotEmpty(h.Menus.MogHouseLayout.Pieces);
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.False(h.Menus.Top!.IsGreyed(StockUiMogHouse.LayoutButton));
        }

        [Fact]
        public void MoogleMenu_MogSafe_OpensTheStorageList_AndUnbuiltEntriesSaySo()
        {
            var h = new Harness();
            h.Moogle(1);
            Assert.Equal(StockUiViewHouse.HomeMenuName, h.Menus.Top!.Name);
            h.Menus.CloseAll();
            h.Moogle(4);
            Assert.Equal("Gardening is not available yet.", h.Notices.Last());
        }

        [Fact]
        public void Layout_StartsOnAPiece_AndTheDirectionsJumpBetweenPieces()
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            Assert.True(layout.Active);
            Assert.Empty(h.Menus.OpenMenus);
            Assert.Equal(SimpleBed, layout.Selected?.ItemId);

            // The mannequin lies to the south-east of the bed; nothing lies west of it.
            h.Menus.MoveLayoutCursor(-1, 0);
            Assert.Equal(SimpleBed, layout.Selected?.ItemId);
            h.Menus.MoveLayoutCursor(1, 0);
            Assert.Equal(HumeMannequin, layout.Selected?.ItemId);
            h.Menus.MoveLayoutCursor(0, 1);
            Assert.Equal(SimpleBed, layout.Selected?.ItemId);
        }

        /// <summary>
        /// #1039: the arrows move the Layout's cursor and the keypad's movement keys don't, as in retail (local LSB,
        /// 2026-12-13: with an Oak Table in hand, Right moved it a cell, keypad 6 and a held keypad 8 left it where it was).
        /// </summary>
        [Theory]
        [InlineData(GordianKey.Right, true)]
        [InlineData(GordianKey.NumPad6, false)]
        public void Layout_TheArrowsMoveTheCursor_TheKeypadDoesNot(GordianKey key, bool moves)
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            Assert.Equal(SimpleBed, layout.Selected?.ItemId);
            var input = new InputState { MenuContext = true };
            input.SetKeyDown(key);
            input.Update(InputProfile.CreateFullNumpad(), TimeSpan.FromMilliseconds(16));
            Assert.True(h.Menus.ProcessInput(input, TimeSpan.FromMilliseconds(16)));
            Assert.Equal(moves ? HumeMannequin : SimpleBed, layout.Selected?.ItemId);
        }

        [Fact]
        public void Layout_InAnEmptyRoom_OpensTheFloorMenuAtOnce()
        {
            // #1169: retail opens rmlo1 (Layout, Remove All, Back) on Layout with nothing placed; Cancel leaves the bare grid.
            var h = new Harness();
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 1, SimpleBed, 1, 0, ItemLockFlag.Normal, Ext(false, 0, 0, 0));
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 2, HumeMannequin, 1, 0, ItemLockFlag.Normal, Ext(false, 0, 0, 0));
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            Assert.True(layout.Active);
            Assert.Null(layout.Selected);
            Assert.Equal(StockUiMogHouse.LayoutFloorMenu, Assert.Single(h.Menus.OpenMenus).Name);
            Assert.Equal(1, h.Menus.Top!.SelectedButtonId); // Layout
            Assert.Equal(StockUiMogHouse.LayoutEntryNotice, h.Notices.Last());

            h.Menus.CloseTop();
            Assert.Empty(h.Menus.OpenMenus);
            Assert.True(layout.Active);

            // Back leaves the Layout, and the menu opens on Back the next time, as retail's does.
            h.Menus.ConfirmLayoutCell();
            h.Choose(3); // Back
            Assert.False(layout.Active);
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
            h.Choose(StockUiMogHouse.LayoutButton);
            Assert.Equal(StockUiMogHouse.LayoutFloorMenu, h.Menus.Top!.Name);
            Assert.Equal(3, h.Menus.Top!.SelectedButtonId);
        }

        [Fact]
        public void Layout_PlacesAPieceFromASafe_AndCancelBringsBackTheMoogleMenu()
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            h.Menus.ConfirmLayoutCell();
            Assert.Equal(StockUiMogHouse.LayoutPieceMenu, h.Menus.Top!.Name);
            h.Choose(3); // Layout
            Assert.Equal(StockUiMogHouse.SafeMenu, h.Menus.Top!.Name);
            h.Choose(1); // Mog Safe
            // The safe's list stands alone: the Mog Safe picker and the piece's menu closed as it opened (retail, #1150).
            Assert.True(Assert.Single(h.Menus.OpenMenus).IsItemList);
            h.Pick(OakBed);
            Assert.Empty(h.Menus.OpenMenus);
            Assert.Equal(OakBed, layout.Held?.ItemId);

            // Turned twice; the block in front of the door and the bed refuse it.
            h.Menus.TurnHeldPiece();
            h.Menus.TurnHeldPiece();
            Assert.Equal(2, layout.Rotation);
            h.HoldTo(8, 4);
            h.Menus.ConfirmLayoutCell();
            Assert.Equal(StockUiMogHouse.CellNotUsableNotice, h.Notices.Last());
            h.HoldTo(3, 15);
            Assert.False(layout.CanPlaceHeld());
            Assert.Empty(h.House.Sent);
            h.HoldTo(1, 4);
            h.Menus.ConfirmLayoutCell();
            Assert.Null(layout.Held);
            Assert.Equal(new[] { $"0x0FA {OakBed} {(byte)ContainerId.MogSafe}:3 f0 1,0,4 r2" }, h.House.Sent);
            Assert.Equal(OakBed, layout.Selected?.ItemId); // the cursor stays on it, before S2C 0x020 comes back

            // Cancel ends the Layout: 0x0FA with every field 0, and the moogle's menu is back on Layout.
            h.Menus.CancelLayout();
            Assert.False(layout.Active);
            Assert.Equal("0x0FA 0", h.House.Sent.Last());
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
            Assert.Equal(StockUiMogHouse.LayoutButton, h.Menus.Top!.SelectedButtonId);
        }

        [Fact]
        public void Layout_OnAPiece_RearrangesOrRemovesIt()
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            h.Menus.ConfirmLayoutCell();
            h.Choose(1); // Rearrange
            Assert.Equal(SimpleBed, layout.Held?.ItemId);
            Assert.Equal((2, 16), (layout.HeldX, layout.HeldZ));

            // Cancel puts it back without a packet, and the Layout stays.
            h.Menus.MoveLayoutCursor(1, 0);
            h.Menus.CancelLayout();
            Assert.Null(layout.Held);
            Assert.True(layout.Active);
            Assert.Empty(h.House.Sent);

            // Remove: 0x0FB, and the cursor goes on to the mannequin.
            h.Menus.ConfirmLayoutCell();
            Assert.False(h.Menus.Top!.IsGreyed(StockUiMogHouse.PieceRemoveButton));
            Assert.True(h.Menus.Top!.IsGreyed(StockUiMogHouse.PieceRemoveAllButton)); // the Storage still holds 2
            h.Choose(2);
            Assert.Equal(new[] { $"0x0FB {SimpleBed} {(byte)ContainerId.MogSafe}:1" }, h.House.Sent);
            Assert.Equal(HumeMannequin, layout.Selected?.ItemId);
        }

        [Fact]
        public void Layout_MovesTheFootprintWithItsRotation_OnTheGrid()
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            h.Menus.ConfirmLayoutCell();
            h.Choose(1);
            // 4 x 6 turned is 6 x 4; it stops at the grid's east edge.
            h.Menus.TurnHeldPiece();
            for (int i = 0; i < 30; i++) h.Menus.MoveLayoutCursor(1, 0);
            Assert.Equal(MogHouseFurniture.GridWidth - 6, layout.HeldX);
        }

        [Fact]
        public void Layout_ATableTakesItsPieces_AndAWallPieceWalksTheSlots()
        {
            var h = new Harness();
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 4, OakTable, 1, 0, ItemLockFlag.Normal, Ext(true, 2, 8, 0));
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 5, Vase, 1, 0, ItemLockFlag.Normal, Ext(false, 0, 0, 0));
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 6, Flag, 1, 0, ItemLockFlag.Normal, Ext(false, 0, 0, 0));
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;

            // A vase set on the table stands at the table's height / 10.
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            h.Choose(1);
            h.Pick(Vase);
            h.HoldTo(3, 9);
            Assert.Equal(10, layout.HeldLevel());
            h.Menus.ConfirmLayoutCell();
            Assert.Equal($"0x0FA {Vase} {(byte)ContainerId.MogSafe}:5 f0 3,10,9 r0", h.House.Sent.Last());

            // Moving the table sends the vase first, the same offset away.
            h.Menus.MoveLayoutCursor(0, 1); // onto the table
            Assert.Equal(OakTable, layout.Selected?.ItemId);
            h.Menus.ConfirmLayoutCell();
            h.Choose(1);
            h.HoldTo(3, 8);
            h.House.Sent.Clear();
            h.Menus.ConfirmLayoutCell();
            for (int i = 0; i < 200 && h.House.Sent.Count < 2; i++) Task.Delay(5).Wait();
            Assert.Equal(new[] { $"0x0FA {Vase} {(byte)ContainerId.MogSafe}:5 f0 4,10,9 r0", $"0x0FA {OakTable} {(byte)ContainerId.MogSafe}:4 f0 3,0,8 r0" }, h.House.Sent);

            // A wall piece: the slots, not the cells, moved as retail moves them (Up / Down along a wall, Left / Right across).
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            h.Choose(1);
            h.Pick(Flag);
            Assert.Equal(0, layout.HeldX); // east wall, north
            h.Menus.MoveLayoutCursor(1, 0);
            Assert.Equal(0, layout.HeldX); // no wall further east
            h.Menus.MoveLayoutCursor(0, -1);
            Assert.Equal(1, layout.HeldX); // east wall, south
            h.Menus.MoveLayoutCursor(-1, 0);
            Assert.Equal(2, layout.HeldX); // west wall, south
            h.Menus.MoveLayoutCursor(0, 1);
            h.Menus.MoveLayoutCursor(0, 1);
            h.Menus.MoveLayoutCursor(0, 1);
            Assert.Equal(4, layout.HeldX); // west wall, north, and no further
            h.Menus.TurnHeldPiece();
            h.Menus.ConfirmLayoutCell();
            // A wall piece sends its wall's rotation (retail: v1 on the east wall, v3 on the west), not the turns pressed.
            Assert.Equal($"0x0FA {Flag} {(byte)ContainerId.MogSafe}:6 f0 4,0,0 r3", h.House.Sent.Last());
        }

        [Fact]
        public void Layout_OnTheSecondFloor_AWallPieceWalksRetailsSlots()
        {
            // Retail on local LSB, 2026-12-13 (#509): a San d'Orian Flag at slot 83 went to 67 with four Downs, then Left
            // crossed the floor to 19, sending v1 on the east wall and v3 on the west.
            var h = new Harness();
            h.House.OnSecondFloor = true;
            var ext = new byte[24];
            ext[1] = 0x41; // placed, second floor
            ext[6] = 83;
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 3, Flag, 1, 0, ItemLockFlag.Normal, ext);
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            Assert.Equal(Flag, layout.Selected?.ItemId);
            Assert.NotNull(layout.CenterOf(layout.Selected!.Value));

            h.Menus.ConfirmLayoutCell();
            h.Choose(1); // Rearrange
            for (int i = 0; i < 4; i++) h.Menus.MoveLayoutCursor(0, -1);
            Assert.Equal(67, layout.HeldX);
            Assert.NotNull(layout.HeldTransform());
            h.Menus.ConfirmLayoutCell();
            Assert.Equal($"0x0FA {Flag} {(byte)ContainerId.MogSafe}:3 f1 67,0,0 r1", h.House.Sent.Last());

            h.Menus.ConfirmLayoutCell();
            h.Choose(1);
            h.Menus.MoveLayoutCursor(-1, 0);
            Assert.Equal(19, layout.HeldX);
            h.Menus.ConfirmLayoutCell();
            Assert.Equal($"0x0FA {Flag} {(byte)ContainerId.MogSafe}:3 f1 19,0,0 r3", h.House.Sent.Last());
        }

        [Fact]
        public void Layout_RemoveAll_ClearsEveryPieceOnTheFloor()
        {
            var h = new Harness();
            h.Inventory.RemoveItem(ContainerId.Storage, 3); // nothing in the Storage: the room may lose all its slots
            h.Inventory.RemoveItem(ContainerId.Storage, 4);
            h.Moogle(5);
            h.Menus.ConfirmLayoutCell();
            h.Choose(4); // rmlo2 Remove All
            Assert.Equal(StockUiMogHouse.ClearAllMenu, h.Menus.Top!.Name);
            h.Choose(2); // Exit
            Assert.Equal(StockUiMogHouse.LayoutPieceMenu, h.Menus.Top!.Name);
            h.Choose(4);
            h.Choose(1);
            Assert.Equal(2, h.House.Sent.Count(s => s.StartsWith("0x0FB")));
            Assert.Null(h.Menus.MogHouseLayout.Selected);

            // Nothing placed: Confirm opens the empty room's menu.
            h.Menus.ConfirmLayoutCell();
            Assert.Equal(StockUiMogHouse.LayoutFloorMenu, h.Menus.Top!.Name);
        }

        [Fact]
        public void Layout_OnTheSecondFloor_LeavesFlowerpotsOutAndShowsNoFirstFloorPieces()
        {
            var h = new Harness();
            h.House.OnSecondFloor = true;
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            Assert.True(layout.SecondFloor);
            Assert.Null(layout.Selected);
            Assert.Empty(h.Notices); // no moogle there to speak (retail on local LSB, 2026-12-23, #1619)
            h.Menus.ConfirmLayoutCell();
            h.Choose(1);
            h.Choose(2); // Mog Safe 2: only the flowerpot, which the second floor refuses
            Assert.True(h.Menus.Top!.ItemRows.Single().Greyed);
        }

        [Fact]
        public void MainMenu_InTheMogHouse_ReadsMogHouseAndOpensTheMooglesMenu()
        {
            var h = new Harness();
            Assert.True(h.Menus.OpenMainMenu());
            var main = h.Menus.Top!;
            Assert.Equal(StockUiMogHouse.MogHouseLabelImage, main.LabelImages[StockUiMogHouse.MainMenuButton].ImageIndex);
            Assert.Equal(StockUiMogHouse.MogHouseHelp, main.HelpTextIdOf(main.Menu.FindButton(StockUiMogHouse.MainMenuButton)!));
            main.SelectedButtonId = StockUiMogHouse.MainMenuButton;
            h.Menus.Activate();
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);

            h.Menus.CloseAll();
            h.InMogHouse = false;
            Assert.True(h.Menus.OpenMainMenu());
            Assert.Empty(h.Menus.Top!.LabelImages);
        }

        /// <summary>
        /// On a visit the main menu's Mog House row is greyed with help 42, "You cannot open the Mog House menu while in another
        /// person's Mog House.", and Confirm opens nothing (retail visitor on LSB, 2026-12-08, #509).
        /// </summary>
        [Fact]
        public void MainMenu_OnAVisit_GreysMogHouse()
        {
            var h = new Harness();
            h.House.Visiting = true;
            Assert.True(h.Menus.OpenMainMenu());
            var main = h.Menus.Top!;
            Assert.True(main.IsGreyed(StockUiMogHouse.MainMenuButton));
            Assert.Equal(StockUiMogHouse.VisitingMogHouseHelp, main.HelpTextIdOf(main.Menu.FindButton(StockUiMogHouse.MainMenuButton)!));
            main.SelectedButtonId = StockUiMogHouse.MainMenuButton;
            Assert.Equal(("t9", "h42"), StockUiMenuHelpBar.Of(main, id => $"t{id}", id => $"h{id}"));
            h.Menus.Activate();
            Assert.Same(main, h.Menus.Top);
            // Retail prints nothing either (#951): not "Map is not available.", the row's DAT label.
            Assert.Empty(h.Notices);
        }

        /// <summary>
        /// The help bar reads the Mog House's own lines (#509): "Mog House" / "Open the Mog House menu." over the main menu's
        /// Mog House row, which the DAT gives Map's, and "Close Mog House" / "Close your Mog House to visitors." over Close Mog
        /// (retail on local LSB, 2026-12-08).
        /// </summary>
        [Fact]
        public void HelpBar_ReadsTheMogHouseRows()
        {
            var h = new Harness();
            Assert.True(h.Menus.OpenMainMenu());
            var main = h.Menus.Top!;
            main.SelectedButtonId = StockUiMogHouse.MainMenuButton;
            Assert.Equal(("t9", "h41"), StockUiMenuHelpBar.Of(main, id => $"t{id}", id => $"h{id}"));

            h.Menus.CloseAll();
            h.Moogle(StockUiMogHouse.OpenHouseButton);
            var moogle = h.Menus.Top!;
            Assert.Equal(StockUiMogHouse.OpenHouseButton, moogle.SelectedButtonId);
            Assert.Equal(("t148", "h667"), StockUiMenuHelpBar.Of(moogle, id => $"t{id}", id => $"h{id}"));
            h.Choose(StockUiMogHouse.OpenHouseButton);
            // Closed again: the override is gone (this test menu's Open Mog button carries no help of its own).
            Assert.Null(StockUiMenuHelpBar.Of(moogle, id => $"t{id}", id => $"h{id}").Help);
        }

        /// <summary>#657: the mannequin's worn piece is described with the marks of its Storage item (an augmented cap: Aug, Ex).</summary>
        [Fact]
        public void Mannequin_DescribesTheWornPiecesMarks()
        {
            var h = new Harness();
            h.Inventory.SetItemAttributes(ContainerId.Storage, 3, BronzeCap, 1, 0, ItemLockFlag.Mannequin, ItemExtDataBuilder.OneAugment());
            h.Moogle(5);
            h.Menus.MoveLayoutCursor(1, 0);
            h.Menus.ConfirmLayoutCell();
            h.Choose(1); // Equip
            var window = h.Menus.Top!;
            Assert.True(window.IsMannequinWindow);
            window.SelectedButtonId = 2; // Head, worn from Storage slot 3
            Assert.Equal(BronzeCap, window.DescribedItem);
            Assert.Equal(StockUiItemMarks.Augmented | StockUiItemMarks.Exclusive, window.DescribedItemMarks);
        }

        [Fact]
        public void Mannequin_WindowDressesItFromTheStorage()
        {
            var h = new Harness();
            h.Moogle(5);
            h.Menus.MoveLayoutCursor(1, 0);
            h.Menus.ConfirmLayoutCell();
            Assert.Equal(StockUiMogHouse.LayoutMannequinMenu, h.Menus.Top!.Name);
            h.Choose(1); // Equip
            var window = h.Menus.Top!;
            Assert.True(window.IsMannequinWindow);
            Assert.Single(h.Menus.OpenMenus);
            Assert.Equal(HumeMannequin, h.Menus.OpenMannequin?.ItemId);
            Assert.Equal(StockUiMogHouse.UnequipAllImage, window.LabelImages[StockUiMogHouse.UnequipAllButton].ImageIndex);
            Assert.Equal(new ushort[] { BronzeCap, LeatherVest }, window.CompanionRows.Select(r => r.ItemId));
            Assert.True(window.IsGreyed(13)); // Ammo: dim
            Assert.False(window.IsGreyed(1));
            Assert.Equal(BronzeCap, window.MannequinItemIn(2)); // Head, worn from Storage slot 3

            // The cursor visits the dim slots, where Confirm only buzzes (retail on local LSB, 2026-12-23, #1619).
            var cues = new List<StockUiSoundCue>();
            h.Menus.SoundCue += cues.Add;
            h.Menus.Move(Gordian.Engine.Input.InputAction.MenuRight);
            Assert.Equal(5, window.SelectedButtonId);
            h.Menus.Move(Gordian.Engine.Input.InputAction.MenuRight);
            Assert.Equal(9, window.SelectedButtonId);
            h.Menus.Move(Gordian.Engine.Input.InputAction.MenuRight);
            Assert.Equal(13, window.SelectedButtonId);
            new MenuKeyboard(h.Menus).Press(GordianKey.Enter);
            Assert.Equal(StockUiSoundCue.Unavailable, cues.Last());
            Assert.Same(window, h.Menus.Top);
            Assert.Empty(h.Notices.Skip(1)); // the Layout's entry line alone
            h.Menus.Move(Gordian.Engine.Input.InputAction.MenuRight);
            Assert.Equal(1, window.SelectedButtonId);

            // Body: what fits, from the Storage, beside the grid; the pick goes out and the window stays.
            h.Choose(3);
            Assert.Equal(new ushort[] { LeatherVest }, h.Menus.Top!.ItemRows.Select(r => r.ItemId));
            h.Pick(LeatherVest);
            Assert.Same(window, h.Menus.Top);
            Assert.Equal($"0x03B Equip {(byte)ContainerId.MogSafe}:2 Body 4", h.House.Sent.Last());

            // Confirm on what a slot wears takes it off.
            h.Choose(2);
            Assert.True(h.Menus.Top!.ItemRows[0].Equipped);
            h.Pick(BronzeCap);
            Assert.Equal($"0x03B Unequip {(byte)ContainerId.MogSafe}:2 Head 3", h.House.Sent.Last());

            // Unequip All asks first, No under the cursor.
            h.Choose(StockUiMogHouse.UnequipAllButton);
            Assert.Equal(StockUiMenuEntries.MessageYesNoMenu, h.Menus.Top!.Name);
            Assert.Equal(StockUiMogHouse.UnequipAllPrompt, h.Menus.Top!.Message);
            Assert.Equal(2, h.Menus.Top!.SelectedButtonId);
            Assert.True(window.HidesPointerUnderChild);
            Assert.False(h.Menus.Top!.OverlapsAuthored(window)); // the window stays drawn
            h.Choose(1);
            for (int i = 0; i < 200 && !h.House.Sent.Last().Contains("UnequipAll"); i++) Task.Delay(5).Wait();
            Assert.Equal($"0x03B UnequipAll {(byte)ContainerId.MogSafe}:2 MainWeapon 0", h.House.Sent.Last());

            h.Menus.CloseTop();
            Assert.Null(h.Menus.OpenMannequin);
            Assert.True(h.Menus.MogHouseLayout.Active);
        }

        [Fact]
        public void Mannequins_AreEntitiesInTheRoom()
        {
            var h = new Harness();
            h.Moogle(5);
            var world = new WorldState();
            var mannequins = new MogHouseMannequins(world, h.Inventory, h.Menus.MogHouseLayout);
            mannequins.Sync(inRoom: true);
            var shown = world.Entities.Single();
            Assert.Equal(string.Empty, shown.Name);
            Assert.True(MogHouseMannequins.IsMannequin(shown));
            Assert.False(Gordian.Engine.Input.TargetCycling.IsTargetable(shown)); // client-side: nothing targets it (#747)
            Assert.Equal((1 << 8) | MogHouseMannequins.FaceModel, shown.Appearance.FaceModel);
            Assert.Equal(0x1000, shown.Appearance.Head);

            // The server's look replaces the bare one; a turn of the spin comes round.
            h.Inventory.SetMannequinLook(ContainerId.MogSafe, 2, new MannequinLook(0x1012, 0x2000, 0x3000, 0x4000, 0x5000, 0x6000, 0x7000, 0x8000, 3, 0));
            mannequins.Sync(inRoom: true);
            Assert.Equal(0x1012, shown.Appearance.Head);
            Assert.Equal((3 << 8) | MogHouseMannequins.FaceModel, shown.Appearance.FaceModel);
            Assert.Equal(MogHouseMannequins.FacingOf(h.Menus.MogHouseLayout.Pieces.Single(p => p.ItemId == HumeMannequin).Rotation), shown.Direction);
            Assert.Equal(new byte[] { 0, 64, 128, 192 }, new[] { 0, 1, 2, 3 }.Select(MogHouseMannequins.FacingOf)); // E, S, W, N
            byte facing = shown.Direction;
            mannequins.Spin(h.Menus.MogHouseLayout.Pieces.Single(p => p.ItemId == HumeMannequin), MogHouseMannequins.SpinSecondsPerTurn / 4);
            Assert.Equal((byte)(facing + 64), shown.Direction);

            // Moved in hand, it is placed where the hand is, not left to walk back to where it was first shown.
            var layout = h.Menus.MogHouseLayout;
            var start = shown.Position;
            Assert.Equal(start, shown.TargetPosition);
            layout.Held = layout.Pieces.Single(p => p.ItemId == HumeMannequin);
            (layout.HeldX, layout.HeldZ) = (layout.Held.Value.X + 2, layout.Held.Value.Z);
            mannequins.Sync(inRoom: true);
            Assert.NotEqual(start, shown.Position);
            Assert.Equal(shown.Position, shown.TargetPosition);

            mannequins.Sync(inRoom: false);
            Assert.Empty(world.Entities);
        }

        [Fact]
        public void Statues_AreEntitiesOfTheirActorFile_AndFadeInOnlyWithTheRoom()
        {
            // An Atomos Statue at (9, 12), v1: its file 51464 is an actor's (#509).
            var h = new Harness();
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 7, AtomosStatue, 1, 0, ItemLockFlag.Normal, Ext(true, 9, 12, 1));
            var fadeIn = new Gordian.Core.Resources.Events.SceneRoutine
            {
                Name = FurnitureActor.AppearRoutine,
                TotalFrames = 90,
                Commands = new[]
                {
                    new Gordian.Core.Resources.Events.SceneCommand(0x29, Gordian.Core.Resources.Events.SceneCommandKind.ActorColor, 0, 0, string.Empty, 0x00000000),
                    new Gordian.Core.Resources.Events.SceneCommand(0x29, Gordian.Core.Resources.Events.SceneCommandKind.ActorColor, 4, 86, string.Empty, 0x80808080),
                },
            };
            uint model = CharacterEquipmentResolver.FileModelId(FurnitureTable.ModelFileId(AtomosStatue));
            var layout = h.Menus.MogHouseLayout;
            layout.ActorOf = id => id == AtomosStatue ? new FurnitureActor(id, model, fadeIn, HasEffectsRoutine: true) : null;
            h.Moogle(5);
            var world = new WorldState();
            var statues = new MogHouseStatues(world, layout);

            // Entering the room: it fades in with its pop0.
            statues.NoteRoomEntered();
            statues.Sync(inRoom: true);
            var shown = world.Entities.Single();
            Assert.True(MogHouseStatues.IsStatue(shown));
            Assert.False(MogHouseMannequins.IsMannequin(shown));
            Assert.False(TargetCycling.IsTargetable(shown));
            Assert.Equal(model, shown.Appearance.ModelId);
            Assert.Equal(51464, CharacterEquipmentResolver.GetMonsterFileId(shown.Appearance.ModelId));
            Assert.Equal(MogHouseMannequins.FacingOf(1), shown.Direction);
            var center = layout.CenterOf(layout.Pieces.Single(p => p.ItemId == AtomosStatue))!.Value;
            Assert.Equal(new Vector3(-center.X, -center.Y, center.Z), shown.Position);
            Assert.True(shown.ActorColor.IsActive);
            Assert.Equal(FurnitureActor.EffectsRoutine, shown.Animation.PeekQueuedRoutine()); // its effects

            // Gone and back in the same visit (taken away, set down again): it appears at once, as retail's did.
            statues.Sync(inRoom: false);
            Assert.Empty(world.Entities);
            var later = new MogHouseStatues(world, layout);
            later.Sync(inRoom: true);
            Assert.False(world.Entities.Single().ActorColor.IsActive);

            // Pieces that are not actors are left to the mesh renderer.
            Assert.DoesNotContain(world.Entities, e => e.Appearance.ModelId == 0);
        }

        /// <summary>
        /// #1619: the list beside the grid and a slot's own list colour a piece alike whatever slot the cursor is on: what this
        /// mannequin wears green, what another wears grey, sorted by the Inventory Type (retail on local LSB, 2026-12-23). A lock flag
        /// the server left on an item no mannequin wears changes nothing.
        /// </summary>
        [Fact]
        public void Mannequin_ListsColourByWhoWearsThePiece()
        {
            var h = new Harness();
            h.Inventory.SetItemAttributes(ContainerId.Storage, 4, LeatherVest, 1, 0, ItemLockFlag.Mannequin, ReadOnlySpan<byte>.Empty);
            h.Inventory.SetItemAttributes(ContainerId.Storage, 6, BronzeSword, 1, 0, ItemLockFlag.Mannequin, ReadOnlySpan<byte>.Empty);
            h.Inventory.SetItemAttributes(ContainerId.Storage, 7, BronzeKnife, 1, 0, ItemLockFlag.Mannequin, ReadOnlySpan<byte>.Empty);
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 2, HumeMannequin, 1, 0, ItemLockFlag.Normal, MannequinExt(16, 4, head: 3, main: 6));
            h.Inventory.SetItemAttributes(ContainerId.MogSafe2, 5, HumeMannequin, 1, 0, ItemLockFlag.Normal, MannequinExt(16, 12, head: 0, main: 7));
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            layout.SelectedKey = (ContainerId.MogSafe, 2);
            h.Menus.ConfirmLayoutCell();
            h.Choose(1); // Equip
            var window = h.Menus.Top!;
            Assert.True(window.IsMannequinWindow);
            foreach (int button in new[] { 1, 2, 9, 13, StockUiMogHouse.UnequipAllButton })
            {
                window.SelectedButtonId = button;
                Assert.Equal(new[] { (BronzeKnife, false, true), (BronzeSword, true, false), (BronzeCap, true, false), (LeatherVest, false, false) },
                    window.CompanionRows.Select(r => (r.ItemId, r.Equipped, r.Greyed)));
            }

            // Sub: the knife another mannequin holds only buzzes, and the sword in this one's Main is green here too: Confirm empties Sub.
            var cues = new List<StockUiSoundCue>();
            h.Menus.SoundCue += cues.Add;
            h.Notices.Clear();
            h.Choose(5);
            var list = h.Menus.Top!;
            Assert.Equal(new[] { (BronzeKnife, false, true), (BronzeSword, true, false) }, list.ItemRows.Select(r => (r.ItemId, r.Equipped, r.Greyed)));
            list.SelectedButtonId = 1;
            new MenuKeyboard(h.Menus).Press(GordianKey.Enter);
            Assert.Equal(StockUiSoundCue.Unavailable, cues.Last());
            Assert.Same(list, h.Menus.Top);
            Assert.Empty(h.Notices);
            list.SelectedButtonId = 2;
            Assert.False(list.DescribedItemWorn); // its name is white in the item window
            h.Menus.Activate();
            Assert.Same(window, h.Menus.Top);
            Assert.Equal($"0x03B Unequip {(byte)ContainerId.MogSafe}:2 SubWeapon 6", h.House.Sent.Last());
        }

        /// <summary>#1619: Unequip All is greyed on a mannequin that wears nothing (retail on local LSB, 2026-12-23).</summary>
        [Fact]
        public void Mannequin_UnequipAll_IsGreyedWhenNothingIsWorn()
        {
            var h = new Harness();
            h.Moogle(5);
            h.Menus.MoveLayoutCursor(1, 0);
            h.Menus.ConfirmLayoutCell();
            h.Choose(1); // Equip
            var window = h.Menus.Top!;
            Assert.False(window.IsGreyed(StockUiMogHouse.UnequipAllButton));
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 2, HumeMannequin, 1, 0, ItemLockFlag.Normal, MannequinExt(16, 4, head: 0));
            h.Menus.OnItemsChanged();
            Assert.True(window.IsGreyed(StockUiMogHouse.UnequipAllButton));
            h.Choose(StockUiMogHouse.UnequipAllButton);
            Assert.Same(window, h.Menus.Top);
        }

        [Fact]
        public void Safe2_IsGreyedUntilUnlocked_AndReadsSafe2()
        {
            var h = new Harness();
            h.House.SecondFloorUnlocked = false;
            h.Moogle(5);
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            Assert.True(h.Menus.Top!.IsGreyed(StockUiMogHouse.SafeMenuSafe2Button));
            h.Menus.CloseAll();
            h.House.SecondFloorUnlocked = true;
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            Assert.False(h.Menus.Top!.IsGreyed(StockUiMogHouse.SafeMenuSafe2Button));

            h.Menus.CloseAll();
            h.Menus.CancelLayout();
            h.Menus.CloseAll();
            h.House.SecondFloorUnlocked = false;
            h.Moogle(1); // Storage
            Assert.True(h.Menus.Top!.IsGreyed(StockUiViewHouse.HomeStorages.Single(s => s.Container == ContainerId.MogSafe2).Button));
            h.Menus.CloseAll(); // an open window keeps the moogle's menu away (#1567)
            h.House.SecondFloorUnlocked = true;
            h.Moogle(1);
            Assert.False(h.Menus.Top!.IsGreyed(StockUiViewHouse.HomeStorages.Single(s => s.Container == ContainerId.MogSafe2).Button));
            Assert.Equal("Safe 2", StockUiViewHouse.Title(ContainerId.MogSafe2));
        }

        [Fact]
        public void SafeList_ShowsPlacedPiecesGreen_AndPickingOneTakesItUp()
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            h.Choose(1);
            var rows = h.Menus.Top!.ItemRows;
            Assert.Equal(new ushort[] { SimpleBed, HumeMannequin, OakBed }, rows.Select(r => r.ItemId).OrderBy(i => i == SimpleBed ? 0 : i == HumeMannequin ? 1 : 2));
            Assert.True(rows.Single(r => r.ItemId == SimpleBed).Equipped);
            Assert.False(rows.Single(r => r.ItemId == OakBed).Equipped);
            // Cancel goes back to the grid, the Layout still on (retail, #1150).
            h.Menus.CloseTop();
            Assert.Empty(h.Menus.OpenMenus);
            Assert.True(layout.Active);
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            h.Choose(1);
            h.Pick(SimpleBed);
            Assert.Equal(SimpleBed, layout.Held?.ItemId);
            Assert.Equal((2, 16), (layout.HeldX, layout.HeldZ));
        }

        /// <summary>
        /// #1619: a Mog Safe's list for Layout leaves out a piece placed on the other floor, from either floor, and keeps one not
        /// placed (retail on local LSB, 2026-12-23, seen from the first floor).
        /// </summary>
        [Theory]
        [InlineData(false, new[] { SimpleBed, HumeMannequin, OakBed })]
        [InlineData(true, new[] { OakBed, OakTable })]
        public void SafeList_LeavesOutTheOtherFloorsPieces(bool upstairs, ushort[] listed)
        {
            var h = new Harness();
            h.House.OnSecondFloor = upstairs;
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 4, OakTable, 1, 0, ItemLockFlag.Normal, Ext(true, 4, 4, 0, secondFloor: true));
            h.Moogle(5);
            h.Menus.ConfirmLayoutCell();
            h.Choose(3); // Layout
            h.Choose(1); // Mog Safe
            var list = h.Menus.Top!;
            Assert.Equal(listed.Order(), list.ItemRows.Select(r => r.ItemId).Order());
            Assert.All(list.ItemRows, r => Assert.False(r.Greyed));
            Assert.Equal((listed.Length, 80), (list.ItemHelpBar!.Value.Numerator, list.ItemHelpBar!.Value.Denominator));
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.Equipped) + 1;
            Assert.False(list.DescribedItemWorn); // its name is white in the item window
        }

        [Fact]
        public void SafeList_ANewPieceStartsWithItsMiddleOnTheCursorPiecesCorner()
        {
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            Assert.Equal(SimpleBed, layout.Selected?.ItemId); // at (2, 16)
            h.Menus.ConfirmLayoutCell();
            h.Choose(3);
            h.Choose(1);
            h.Pick(OakBed); // 4 x 6: its middle on (2, 16)
            Assert.Equal((0, 13), (layout.HeldX, layout.HeldZ));
        }

        /// <summary>Retail's starts (local LSB, 2026-12-12, #1152): an Oak Table in an empty room, then a Falsiam Vase beside it.</summary>
        [Fact]
        public void HoldNew_StartsAtTheRoomsMiddle_OrAtTheCursorPiecesCorner_RoundedDown()
        {
            const ushort falsiamVase = 126;
            var layout = new MogHouseLayoutState { Active = true };
            layout.InfoOf = id => id == falsiamVase ? new FurnitureInfo(FurnitureFlags.Floor, 2, 2, 50) : Furniture.TryGetValue(id, out var info) ? info : null;
            var table = new FurniturePlacement(ContainerId.MogSafe, 1, OakTable, false, false, 0, 0, 0, 0);
            var vase = new FurniturePlacement(ContainerId.MogSafe, 2, falsiamVase, false, false, 0, 0, 0, 0);
            layout.SetPieces(new List<FurniturePlacement> { table, vase });

            layout.HoldNew(table);
            Assert.Equal((8, 10), (layout.HeldX, layout.HeldZ)); // on the rug: refused until moved
            Assert.False(layout.CanPlaceHeld());

            layout.SetPieces(new List<FurniturePlacement> { table with { Installed = true, X = 3, Z = 11 }, vase });
            layout.Held = null;
            layout.SelectFirst();
            layout.HoldNew(vase);
            Assert.Equal((2, 10), (layout.HeldX, layout.HeldZ));

            // On the second floor the middle is row 13; a piece too close to an edge stays on the grid.
            layout.SetPieces(new List<FurniturePlacement> { table, vase });
            layout.SecondFloor = true;
            layout.SelectFirst();
            layout.HoldNew(table);
            Assert.Equal((8, 11), (layout.HeldX, layout.HeldZ));
            layout.SetPieces(new List<FurniturePlacement> { table with { Installed = true, SecondFloor = true }, vase });
            layout.SelectFirst();
            layout.HoldNew(vase);
            Assert.Equal((0, 0), (layout.HeldX, layout.HeldZ));
        }

        /// <summary>Retail keeps the piece in hand in the middle of the screen, easing each step at 10.5 per second (#1152).</summary>
        [Fact]
        public void Camera_FollowsThePieceInHand_ElseTheCursor_ElseTheRoomsMiddle()
        {
            var h = new Harness();
            var layout = h.Menus.MogHouseLayout;
            var camera = new MogHouseLayoutCamera();
            h.Moogle(5);
            camera.Update(layout, 1f);
            var bed = layout.CenterOf(layout.Selected!.Value)!.Value;
            Assert.Equal(new Vector2(bed.X, bed.Z), Focus(), new Vector2Comparer());

            h.Menus.ConfirmLayoutCell();
            h.Choose(1); // Rearrange
            h.Menus.MoveLayoutCursor(1, 0);
            var held = layout.HeldTransform()!.Value.Translation;
            camera.Update(layout, 1f / 30f);
            float left = Math.Abs(held.X - Focus().X) / MogHouseFurniture.CellSize;
            Assert.InRange(left, 0.69f, 0.72f); // a 30 fps frame leaves 0.705 of the step
            camera.Update(layout, 2f);
            Assert.Equal(new Vector2(held.X, held.Z), Focus(), new Vector2Comparer());

            Vector2 Focus()
            {
                var (_, target, _, _) = camera.View(Vector3.Zero, Vector3.Zero, 1f);
                return new Vector2(target.X, target.Z);
            }
        }

        /// <summary>
        /// The focus stops 4 yalms east and west of the room's middle and 5 (second floor 6) north and south, so a wall piece, in
        /// hand or under the cursor, is seen from inside the room (#509; display x runs west). The row does not move the view.
        /// </summary>
        [Theory]
        [InlineData(true, 83, -4f, 6f)]   // east wall, north column
        [InlineData(true, 80, -4f, 6f)]   // its top row
        [InlineData(true, 79, -4f, 5.18f)] // the next column south is level with the middle of the screen
        [InlineData(true, 67, -4f, 0f)]
        [InlineData(true, 19, 4f, 0f)]    // west wall
        [InlineData(true, 34, 4f, 6f)]
        [InlineData(true, 43, 0f, 6f)]    // north wall
        [InlineData(true, 85, 4f, -6f)]   // south wall, west of the stairs
        [InlineData(true, 89, -4f, -6f)]
        [InlineData(false, 0, -4f, 4.56f)]
        [InlineData(false, 3, 4f, 0f)]
        public void Camera_LooksAtWallPiecesFromInsideTheRoom(bool secondFloor, int slot, float x, float z)
        {
            var flag = new FurniturePlacement(ContainerId.MogSafe, 1, Flag, true, secondFloor, (byte)slot, 0, 0, MogHouseFurniture.WallRotation(slot, secondFloor));
            foreach (bool inHand in new[] { false, true })
            {
                var layout = new MogHouseLayoutState { InfoOf = _ => new FurnitureInfo(FurnitureFlags.Wall, 1, 1, 0), Active = true, SecondFloor = secondFloor };
                layout.SetPieces(new List<FurniturePlacement> { flag });
                layout.SelectFirst();
                if (inHand) layout.Hold(flag, slot, 0, flag.Rotation);
                var camera = new MogHouseLayoutCamera();
                camera.Update(layout, 1f);
                var (eye, target, up, fieldOfView) = camera.View(Vector3.Zero, Vector3.Zero, 1f);
                Assert.Equal(new Vector2(x, z), new Vector2(target.X, target.Z), new Vector2Comparer());
                Assert.Equal(secondFloor ? 9.34f : 7.33f, eye.Y, 2);
                Assert.InRange(target.Z - eye.Z, 0.1f, 0.25f); // the eye sits a little south
                Assert.Equal(74.5f * MathF.PI / 180f, fieldOfView, 3);
                Assert.Equal(Vector3.UnitZ, up);
            }
        }

        /// <summary>A floor piece stops at the same limits: retail's Oak Table at the first floor's north-west corner cell is off the screen's middle both ways.</summary>
        [Fact]
        public void Camera_StopsAtTheSameLimitsForFloorPieces()
        {
            var table = new FurniturePlacement(ContainerId.MogSafe, 1, OakTable, true, false, 0, 0, 20, 0);
            var layout = new MogHouseLayoutState { InfoOf = _ => new FurnitureInfo(FurnitureFlags.Floor, 3, 4, 0), Active = true };
            layout.SetPieces(new List<FurniturePlacement> { table });
            layout.SelectFirst();
            var center = layout.CenterOf(table)!.Value;
            Assert.Equal(new Vector2(5.1f, 6f), new Vector2(center.X, center.Z), new Vector2Comparer());
            var camera = new MogHouseLayoutCamera();
            camera.Update(layout, 1f);
            var target = camera.View(Vector3.Zero, Vector3.Zero, 1f).Target;
            Assert.Equal(new Vector2(4f, 5f), new Vector2(target.X, target.Z), new Vector2Comparer());
        }

        private sealed class Vector2Comparer : IEqualityComparer<Vector2>
        {
            public bool Equals(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < 1e-3f;
            public int GetHashCode(Vector2 v) => 0;
        }

        [Fact]
        public void ViewHouse_GreysPlacedFurniture()
        {
            var h = new Harness();
            h.Moogle(1);
            h.Choose(1); // Mog Safe
            var rows = h.Menus.Top!.ItemRows;
            Assert.True(rows.Single(r => r.ItemId == SimpleBed).Greyed);
            Assert.False(rows.Single(r => r.ItemId == OakBed).Greyed);
        }

        /// <summary>
        /// #1649: beside Storage the inventory's furnishings, flowerpots and mannequins are grey whichever list has the cursor, and
        /// Confirm on one sends nothing, and so they are beside a Mog Wardrobe, though the item DATs give a mannequin an equip slot
        /// mask; beside another storage they can be moved (retail on local LSB, 2026-12-24).
        /// </summary>
        [Theory]
        [InlineData(ContainerId.Storage, true)]
        [InlineData(ContainerId.Wardrobe, true)]
        [InlineData(ContainerId.MogSafe, false)]
        [InlineData(ContainerId.MogSafe2, false)]
        [InlineData(ContainerId.MogLocker, false)]
        [InlineData(ContainerId.MogSatchel, false)]
        public void StorageAndWardrobe_GreyTheInventorysFurniture(ContainerId storage, bool greyed)
        {
            var h = new Harness();
            h.Inventory.SetContainerSizes(storage, 80, 80);
            ushort[] items = { OakTable, BrassFlowerpot, HumeMannequin, BronzeSword };
            for (int i = 0; i < items.Length; i++)
                h.Inventory.SetItemAttributes(ContainerId.Inventory, (byte)(i + 1), items[i], 1, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            var moved = new List<(byte Slot, ContainerId To)>();
            h.Menus.ItemMove = (_, _, slot, to, _) =>
            {
                lock (moved) moved.Add((slot, to));
                return Task.CompletedTask;
            };

            h.Moogle(1);
            h.Choose(StockUiViewHouse.HomeStorages.Single(s => s.Container == storage).Button);
            var list = h.Menus.Top!;
            Assert.Equal(storage, list.ItemContainer);
            AssertGreyed(list.CompanionRows);
            h.Menus.Move(InputAction.MenuRight);
            Assert.True(list.StorageInventorySide);
            AssertGreyed(list.ItemRows);

            foreach (ushort item in new[] { OakTable, BronzeSword })
                h.Choose(list.ItemRows.ToList().FindIndex(r => r.ItemId == item) + 1);
            Assert.Equal(greyed ? new[] { ((byte)4, storage) } : new[] { ((byte)1, storage), ((byte)4, storage) }, moved);

            void AssertGreyed(IReadOnlyList<StockUiItemRow> rows)
            {
                Assert.Equal(items.Length, rows.Count);
                Assert.All(rows, r => Assert.Equal(greyed && r.ItemId != BronzeSword, r.Greyed));
            }
        }

        /// <summary>
        /// #1619: in a Mog Safe's storage list a piece placed on the home's other floor is marked apart and says so on Confirm, while
        /// this floor's only buzzes (retail on local LSB, 2026-12-23); away from the home's floors both are plain grey.
        /// </summary>
        [Theory]
        [InlineData(false, true, OakTable)]
        [InlineData(true, true, SimpleBed)]
        [InlineData(false, false, 0)]
        public void ViewHouse_MarksTheOtherFloorsPieces(bool upstairs, bool home, int marked)
        {
            var h = new Harness();
            h.House.OnSecondFloor = upstairs;
            h.House.ShowsOwnFurniture = home;
            h.Inventory.SetItemAttributes(ContainerId.MogSafe, 4, OakTable, 1, 0, ItemLockFlag.Normal, Ext(true, 4, 4, 0, secondFloor: true));
            h.Moogle(1);
            h.Choose(1); // Mog Safe
            var list = h.Menus.Top!;
            foreach (ushort id in new[] { SimpleBed, OakTable })
            {
                int index = list.ItemRows.ToList().FindIndex(r => r.ItemId == id);
                Assert.True(list.ItemRows[index].Greyed);
                Assert.Equal(id == marked, list.ItemRows[index].OnOtherFloor);
                h.Notices.Clear();
                list.SelectedButtonId = index + 1;
                h.Menus.Activate();
                Assert.Same(list, h.Menus.Top);
                Assert.Equal(id == marked ? new[] { StockUiMogHouse.OtherFloorNotice } : Array.Empty<string>(), h.Notices);
            }
        }

        [Fact]
        public void Remove_IsRefusedWhenTheStorageCouldNotShrink()
        {
            // The bed gives 2 slots, the mannequin 28: the Storage's 2 items need the mannequin, not the bed.
            var h = new Harness();
            h.Moogle(5);
            var layout = h.Menus.MogHouseLayout;
            for (byte slot = 10; slot < 38; slot++) h.Inventory.SetItemAttributes(ContainerId.Storage, slot, LeatherVest, 1, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            h.Menus.ConfirmLayoutCell();
            Assert.True(h.Menus.Top!.IsGreyed(StockUiMogHouse.PieceRemoveButton)); // the bed: 30 items, 28 slots left
            Assert.True(h.Menus.Top!.IsGreyed(StockUiMogHouse.PieceRemoveAllButton));
            h.Choose(2);
            Assert.Empty(h.House.Sent);
            Assert.Equal(SimpleBed, layout.Selected?.ItemId);
            h.Menus.CloseAll();

            for (byte slot = 12; slot < 38; slot++) h.Inventory.RemoveItem(ContainerId.Storage, slot);
            h.Menus.ConfirmLayoutCell();
            h.Choose(2);
            Assert.Equal(new[] { $"0x0FB {SimpleBed} {(byte)ContainerId.MogSafe}:1" }, h.House.Sent);
        }

        /// <summary>Open Mog and Close Mog act at once, asking nothing (retail host on LSB, 2026-12-08, #509).</summary>
        [Fact]
        public void OpenMog_ReadsCloseMog_AndGreysLayoutAndRemodel()
        {
            var h = new Harness();
            h.Moogle(6);
            Assert.Equal(new[] { "0x0CB Open" }, h.House.Sent);
            Assert.Empty(h.Notices);
            Assert.True(h.Menus.MogHouseOpenToVisitors);

            // The menu stays up with the new look.
            var menu = h.Menus.Top!;
            Assert.Equal(StockUiMogHouse.MoogleMenu, menu.Name);
            Assert.Equal(StockUiMogHouse.CloseMogLabelImage, menu.LabelImages[StockUiMogHouse.OpenHouseButton].ImageIndex);
            Assert.True(menu.IsGreyed(StockUiMogHouse.LayoutButton));
            Assert.True(menu.IsGreyed(StockUiMogHouse.RemodelButton));
            h.Choose(StockUiMogHouse.LayoutButton);
            Assert.False(h.Menus.MogHouseLayout.Active);
            h.Choose(StockUiMogHouse.RemodelButton);
            Assert.Same(menu, h.Menus.Top);
            Assert.Empty(h.Notices); // both greyed rows are silent, as retail's (#951)

            h.House.Sent.Clear();
            h.Choose(StockUiMogHouse.OpenHouseButton);
            Assert.Equal(new[] { "0x0CB Close" }, h.House.Sent);
            Assert.False(h.Menus.MogHouseOpenToVisitors);
            Assert.Empty(h.Menus.Top!.LabelImages);
            Assert.False(h.Menus.Top!.IsGreyed(StockUiMogHouse.LayoutButton));
        }

        /// <summary>
        /// Remodel lists the styles in <c>roomlist</c> under "No changes", which the cursor starts on; a style asks "Make
        /// changes?" over the list with No under the cursor, and Yes sends it and leaves the moogle's menu (retail on local
        /// LSB, 2026-12-20, #1483).
        /// </summary>
        [Fact]
        public async Task Remodel_AsksMakeChanges_ThenSendsTheChosenStyle()
        {
            var h = new Harness();
            h.Moogle(7);
            var list = h.Menus.Top!;
            Assert.Equal(StockUiMogHouse.StyleListMenu, list.Name);
            Assert.Equal(new[] { StockUiMogHouse.NoChangesLabel, "San d'Orian style", "Bastokan style", "Windurstian style", "Mog Patio" },
                list.Rows.Select(r => r.Text));
            Assert.Equal(1, list.SelectedButtonId);
            Assert.Empty(list.Comments);

            h.Answer(3);
            var prompt = h.Menus.Top!;
            Assert.Equal(StockUiMenuEntries.MessageYesNoMenu, prompt.Name);
            Assert.Equal(StockUiMogHouse.MakeChangesPrompt, prompt.Message);
            Assert.Equal(2, prompt.SelectedButtonId);
            var under = h.Menus.OpenMenus[^2];
            Assert.Equal(StockUiMogHouse.StyleListMenu, under.Name);
            Assert.Equal(3, under.SelectedButtonId);
            Assert.False(prompt.OverlapsAuthored(under)); // retail draws the list under the question
            Assert.True(under.HidesPointerUnderChild); // without its pointer
            Assert.Empty(h.House.Sent);

            h.Choose(1);
            for (int i = 0; i < 500 && h.Menus.Top?.Name != StockUiMogHouse.MoogleMenu; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            for (int i = 0; i < 500 && h.House.Sent.Count == 0; i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(new[] { "0x0CB Remodel 616" }, h.House.Sent);
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
            Assert.Equal(StockUiMogHouse.RemodelButton, h.Menus.Top!.SelectedButtonId);
        }

        /// <summary>No changes and Cancel step back to the moogle's menu; No on the question goes back to the list on that style.</summary>
        [Fact]
        public async Task Remodel_NoChangesOrNo_SendsNothing()
        {
            var h = new Harness();
            h.Moogle(7);
            h.Answer(1);
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);
            Assert.Equal(StockUiMogHouse.RemodelButton, h.Menus.Top!.SelectedButtonId);

            h.Choose(StockUiMogHouse.RemodelButton);
            h.Menus.CloseTop();
            Assert.Equal(StockUiMogHouse.MoogleMenu, h.Menus.Top!.Name);

            h.Choose(StockUiMogHouse.RemodelButton);
            h.Answer(4);
            h.Choose(2);
            for (int i = 0; i < 50; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(StockUiMogHouse.StyleListMenu, h.Menus.Top!.Name);
            Assert.Equal(4, h.Menus.Top!.SelectedButtonId);
            Assert.Empty(h.House.Sent);
            Assert.Empty(h.Notices);
        }

        /// <summary>
        /// Remodel changes the second floor's style, so it is greyed and silent until the second floor is unlocked (S2C 0x067
        /// <c>MogExpansionFlag</c>): retail greys it and Confirm does nothing (local LSB, 2026-12-20, #1483).
        /// </summary>
        [Fact]
        public void Remodel_IsGreyedUntilTheSecondFloorIsUnlocked()
        {
            var h = new Harness();
            h.House.SecondFloorUnlocked = false;
            Assert.True(h.Menus.OpenMoogleMenu());
            var menu = h.Menus.Top!;
            Assert.True(menu.IsGreyed(StockUiMogHouse.RemodelButton));
            Assert.False(menu.IsGreyed(StockUiMogHouse.LayoutButton));
            h.Choose(StockUiMogHouse.RemodelButton);
            Assert.Same(menu, h.Menus.Top);
            Assert.Empty(h.Notices);
            Assert.Empty(h.House.Sent);

            h.Menus.CloseAll();
            h.House.SecondFloorUnlocked = true;
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.False(h.Menus.Top!.IsGreyed(StockUiMogHouse.RemodelButton));
        }

        /// <summary>Mog Patio needs the Mog Patio Design Document (key item 3051): greyed, and sending nothing, without it.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Remodel_GreysMogPatioWithoutItsKeyItem(bool held)
        {
            var h = new Harness();
            h.Menus.KeyItemHeld = id => held && id == StockUiMogHouse.MogPatioKeyItem;
            h.Moogle(7);
            Assert.Equal(new[] { false, false, false, false, !held }, h.Menus.Top!.QueryOptions.Select(o => o.Greyed));
            h.Answer(5);
            // Greyed, Confirm asks nothing; held, it asks "Make changes?".
            Assert.Equal(held ? StockUiMenuEntries.MessageYesNoMenu : StockUiMogHouse.StyleListMenu, h.Menus.Top!.Name);
            Assert.Empty(h.House.Sent);
        }

        [Fact]
        public void ZoneChange_EndsTheLayout()
        {
            var h = new Harness();
            h.Moogle(5);
            h.Menus.OnMogHouseZoneChanged();
            Assert.False(h.Menus.MogHouseLayout.Active);
        }
    }
}

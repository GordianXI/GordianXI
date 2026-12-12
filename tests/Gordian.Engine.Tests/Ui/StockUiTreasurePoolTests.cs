// tests/Gordian.Engine.Tests/Ui/StockUiTreasurePoolTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The Treasure Pool window (#143): rows, countdown, Cast Lot / Pass, the command menus' Treasure entry.</summary>
    public class StockUiTreasurePoolTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const uint LocalId = 0x01000001;

        /// <summary>An S2C 0x0D2 payload as LandSandBoat lays it out (see TreasurePacketTests).</summary>
        private static byte[] TrophyList(byte slot, ushort itemId, uint startTime, byte entry = 0, ushort localLot = 0, string leader = "", ushort leaderLot = 0)
        {
            var p = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0, 4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4, 4), 0x01000200);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(12, 2), itemId);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(14, 2), 0x200);
            p[16] = slot;
            p[17] = entry;
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(20, 4), startTime);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(24, 2), (ushort)(localLot > 0 ? 1 : 0));
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(26, 2), localLot);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(34, 2), leaderLot);
            Encoding.ASCII.GetBytes(leader).CopyTo(p.AsSpan(36));
            return p;
        }

        private sealed class Fixture
        {
            public TreasurePoolState Pool { get; } = new();
            public PacketDispatcher Dispatcher { get; } = new();
            public long Now { get; set; } = 1_000_000;

            public Fixture()
            {
                Pool.LocalMilliseconds = () => Now;
                var module = new TreasurePacketModule(Pool, new LocalPlayerState { ServerId = LocalId }, null, (_, _) => Task.CompletedTask);
                module.Register(Dispatcher);
            }

            public void Found(byte slot, ushort itemId, uint startTime, byte entry = 0, ushort localLot = 0, string leader = "", ushort leaderLot = 0) =>
                Assert.True(Dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), TrophyList(slot, itemId, startTime, entry, localLot, leader, leaderLot)));
        }

        [Fact]
        public void Countdown_FollowsTheServerClockOfTheNewestItem()
        {
            var f = new Fixture();
            // Server time 500 000 ms at local 1 000 000: a new item (stamped 3 s early, as LandSandBoat does).
            f.Found(0, 4096, 497_000);
            var slot = f.Pool.GetSlot(0)!;
            Assert.Equal(TimeSpan.FromSeconds(300), f.Pool.GetRemaining(slot)); // the first item sets the estimate
            f.Now += 60_000;
            Assert.Equal(TimeSpan.FromSeconds(240), f.Pool.GetRemaining(slot));

            // A newer item moves the estimate up to it; an older one (re-sent) does not move it back.
            f.Found(1, 4097, 557_000 + 2_000);
            f.Found(2, 4098, 400_000);
            Assert.Equal(TimeSpan.FromSeconds(238), f.Pool.GetRemaining(slot));
            Assert.Equal(TimeSpan.FromSeconds(141), f.Pool.GetRemaining(f.Pool.GetSlot(2)!)); // found 159 s before now
            f.Now += 10 * 60_000;
            Assert.Equal(TimeSpan.Zero, f.Pool.GetRemaining(slot)); // never negative

            Assert.Equal("5:00", StockUiTreasurePool.FormatTimeLeft(TimeSpan.FromSeconds(300)));
            Assert.Equal("4:59", StockUiTreasurePool.FormatTimeLeft(TimeSpan.FromSeconds(298.2)));
            Assert.Equal("0:01", StockUiTreasurePool.FormatTimeLeft(TimeSpan.FromMilliseconds(10)));
            Assert.Equal("0:00", StockUiTreasurePool.FormatTimeLeft(TimeSpan.Zero));
        }

        [Fact]
        public void Row_LotAndPassRules()
        {
            var row = new StockUiTreasureRow(0, 4096, "Fire Crystal", 1, TreasureEntryKind.None, 0, string.Empty, 0);
            Assert.True(row.CanLot);
            row = row with { Entry = TreasureEntryKind.Lot, LocalLot = 337 };
            Assert.False(row.CanLot);
            Assert.True(row.CanPass);
            row = row with { Entry = TreasureEntryKind.Pass };
            Assert.False(row.CanPass);
        }

        [Fact]
        public void Row_ShowsTheCountOnStackableItems()
        {
            // Retail (#1080): "1" over a chunk of copper ore, nothing over a sallet.
            var ore = new StockUiTreasureRow(0, 640, "Copper Ore", 1, TreasureEntryKind.None, 0, string.Empty, 0, StackSize: 12);
            Assert.True(ore.ShowsCount);
            Assert.False((ore with { StackSize = 1 }).ShowsCount);
            Assert.True((ore with { StackSize = 1, Count = 2 }).ShowsCount);

            // The rows take the stack size from the item's record.
            var (f, menus, _, _) = Setup();
            menus.ItemLookup = id => new ItemRecord { ItemId = id, Name = $"Item {id}", StackSize = id == 640 ? (ushort)12 : (ushort)1 };
            f.Found(0, 640, 497_000);
            f.Found(1, 12544, 497_000);
            var list = menus.OpenTreasurePool(null)!;
            Assert.Equal(new[] { true, false }, list.TreasureRows.Select(r => r.ShowsCount));
            Assert.Equal(12, list.TreasureRows[0].StackSize);
        }

        [Fact]
        public void MemberEntries_FollowTheLotsAndPassesForTheRollColumn()
        {
            var f = new Fixture();
            const uint Knot = 0x01000002;
            f.Found(0, 4096, 497_000);
            Assert.Equal("?", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, LocalId, LocalId)));
            Assert.Equal("?", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, Knot, LocalId)));

            // 0x0D3 progress: we lot 408, Knot passes (the retail screenshots' "408" and "---").
            var lot = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(lot.AsSpan(0, 4), LocalId);
            BinaryPrimitives.WriteUInt32LittleEndian(lot.AsSpan(4, 4), LocalId);
            BinaryPrimitives.WriteInt16LittleEndian(lot.AsSpan(10, 2), 408);
            BinaryPrimitives.WriteUInt16LittleEndian(lot.AsSpan(12, 2), 0x8000);
            BinaryPrimitives.WriteInt16LittleEndian(lot.AsSpan(14, 2), 408);
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), lot));
            var pass = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(pass.AsSpan(0, 4), LocalId);
            BinaryPrimitives.WriteUInt32LittleEndian(pass.AsSpan(4, 4), Knot);
            BinaryPrimitives.WriteInt16LittleEndian(pass.AsSpan(10, 2), 408);
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), pass));
            Assert.Equal("408", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, LocalId, LocalId)));
            Assert.Equal("---", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, Knot, LocalId)));

            // A re-sent 0x0D2 (after a zone change) carries our own lot on the slot.
            f.Found(1, 4097, 497_000, entry: (byte)TreasureEntryKind.Lot, localLot: 120);
            Assert.Equal("120", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(1, LocalId, LocalId)));

            // A judgement forgets the slot's entries.
            var judge = new byte[56];
            judge[17] = (byte)TreasureJudge.Win;
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), judge));
            Assert.Null(f.Pool.GetMemberEntry(0, Knot, LocalId));
        }

        /// <summary>
        /// S2C 0x0D3 as LandSandBoat builds it (0x0d3_trophy_solution.cpp, treasure_pool.cpp): the highest lotter at 0,
        /// the entry's id at 4, the highest lot at 10, the entry's index at 12 with EntryFlg never set, the entry's roll at
        /// 14 (0xFFFF for a pass), the slot at 16, judge 0.
        /// </summary>
        private static byte[] LsbEntry(byte slot, uint entryId, ushort entryIndex, short entryPoint, uint leaderId, short leaderLot)
        {
            var p = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0, 4), leaderId);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4, 4), entryId);
            BinaryPrimitives.WriteInt16LittleEndian(p.AsSpan(10, 2), leaderLot);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(12, 2), entryIndex); // bit 15 (EntryFlg) clear, as LSB sends it
            BinaryPrimitives.WriteInt16LittleEndian(p.AsSpan(14, 2), entryPoint);
            p[16] = slot;
            return p;
        }

        [Fact]
        public void LandSandBoatLotAndPass_ColourTheRowsAndFillTheRollColumn()
        {
            var (f, menus, _, _) = Setup();
            const uint Knot = 0x01000002;
            f.Found(0, 4096, 497_000);
            f.Found(1, 4097, 497_000);
            var list = menus.OpenTreasurePool(null)!;

            // Our lot of 408 on slot 0: EntryFlg clear, the roll in EntryPoint.
            var lot = LsbEntry(0, LocalId, 0x0400, 408, LocalId, 408);
            var decoded = new S2C_0x0D3_TrophySolution(lot);
            Assert.True(decoded.EntryIsLot);
            Assert.Equal(408, decoded.EntryLot);
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), lot));
            Assert.Equal(TreasureEntryKind.Lot, list.TreasureRows[0].Entry); // orange-red, not the pass grey
            Assert.Equal(408, list.TreasureRows[0].LocalLot);
            Assert.Equal("408", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, LocalId, LocalId)));
            Assert.Equal("?", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, Knot, LocalId)));

            // Knot passes on slot 0 (EntryPoint 0xFFFF), we pass on slot 1.
            var knotPass = LsbEntry(0, Knot, 0x0401, -1, LocalId, 408);
            Assert.False(new S2C_0x0D3_TrophySolution(knotPass).EntryIsLot);
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), knotPass));
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(1, LocalId, 0x0400, -1, 0, 0)));
            Assert.Equal("---", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, Knot, LocalId)));
            Assert.Equal("408", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, LocalId, LocalId))); // Knot's pass leaves ours
            Assert.Equal(TreasureEntryKind.Lot, list.TreasureRows[0].Entry);
            Assert.Equal(TreasureEntryKind.Pass, list.TreasureRows[1].Entry); // grey
            Assert.Equal("---", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(1, LocalId, LocalId)));

            // XiPackets' layout (EntryFlg set on a lot) still reads as a lot.
            var retail = LsbEntry(1, Knot, 0x8401, 77, Knot, 77);
            Assert.True(new S2C_0x0D3_TrophySolution(retail).EntryIsLot);
        }

        [Fact]
        public void CastLot_FromTheWindow_SendsTheLot_AndAResentPoolLetsYouLotAgain()
        {
            // The real module: Cast Lot goes out as C2S 0x041 through it.
            var pool = new TreasurePoolState();
            var sentPackets = new List<byte[]>();
            var module = new TreasurePacketModule(pool, new LocalPlayerState { ServerId = LocalId }, null, (data, _) =>
            {
                sentPackets.Add(data.ToArray());
                return Task.CompletedTask;
            });
            var dispatcher = new PacketDispatcher();
            module.Register(dispatcher);
            var menus = new StockUiMenuController
            {
                Library = UiResourceLibrary.FromDefinitions(new[] { LootMenu(), LotMenu(), DoneMenu() }),
                TreasurePool = pool,
                ItemLookup = id => new ItemRecord { ItemId = id, Name = $"Item {id}", LogName = $"item {id}" },
                TreasureLot = slot => module.SendLotAsync(slot),
                TreasurePass = slot => module.SendPassAsync(slot),
            };
            var notices = new List<string>();
            menus.NoticePosted += notices.Add;
            pool.Changed += menus.OnTreasureChanged;

            // A party change makes LandSandBoat re-send the pool (updatePool): Entry 1 ("old item"), no dropper.
            var resent = TrophyList(4, 4096, 497_000, entry: 1);
            BinaryPrimitives.WriteUInt32LittleEndian(resent.AsSpan(4, 4), 0);
            int found = 0;
            pool.Found += _ => found++;
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), resent));
            Assert.Equal(0, found); // a re-sent item is not a find
            Assert.Equal(TreasureEntryKind.None, pool.GetSlot(4)!.Entry); // not a pass

            var list = menus.OpenTreasurePool(null)!;
            Assert.Equal(TreasureEntryKind.None, list.TreasureRows[0].Entry); // white, not the pass grey
            menus.Activate(); // the row: Cast Lot / Pass
            var action = menus.Top!;
            Assert.Equal((byte)4, action.TreasureActionSlot);
            Assert.False(action.IsGreyed(StockUiTreasurePool.LotButton));
            Assert.Equal(StockUiTreasurePool.LotButton, action.SelectedButtonId);
            menus.Activate(); // Cast Lot
            Assert.Empty(notices);
            var packet = Assert.Single(sentPackets);
            Assert.Equal(0x041, BinaryPrimitives.ReadUInt16LittleEndian(packet) & 0x1FF);
            Assert.Equal(4, packet[4]);
            Assert.Same(list, menus.Top);

            // LandSandBoat's answer: EntryFlg clear, the roll in EntryPoint.
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(4, LocalId, 0x0400, 512, LocalId, 512)));
            Assert.Equal(TreasureEntryKind.Lot, list.TreasureRows[0].Entry); // orange-red
            Assert.Equal("512", StockUiTreasurePool.RollText(pool.GetMemberEntry(4, LocalId, LocalId)));

            // Another member lots 300, then a zone change or party leave / rejoin re-sends the pool: retail lets you lot
            // again (the maintainer's retail check, 2026-10-10) and LandSandBoat's delMember erased your lot, so your own
            // entry resets; the other member's lot stays.
            const uint Knot = 0x01000002;
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(4, Knot, 0x0401, 300, LocalId, 512)));
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), resent));
            Assert.Equal(TreasureEntryKind.None, pool.GetSlot(4)!.Entry); // white again
            Assert.Equal(TreasureEntryKind.None, list.TreasureRows[0].Entry);
            Assert.Equal("?", StockUiTreasurePool.RollText(pool.GetMemberEntry(4, LocalId, LocalId)));
            Assert.Equal("300", StockUiTreasurePool.RollText(pool.GetMemberEntry(4, Knot, LocalId)));

            // Lot again: Cast Lot is enabled, a second 0x041 goes out, and LSB's reply gives the new number.
            menus.Activate(); // the row
            action = menus.Top!;
            Assert.False(action.IsGreyed(StockUiTreasurePool.LotButton));
            Assert.False(action.IsGreyed(StockUiTreasurePool.PassButton));
            menus.Activate(); // Cast Lot
            Assert.Equal(2, sentPackets.Count);
            Assert.Equal(0x041, BinaryPrimitives.ReadUInt16LittleEndian(sentPackets[1]) & 0x1FF);
            Assert.Equal(4, sentPackets[1][4]);
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(4, LocalId, 0x0400, 77, Knot, 300)));
            Assert.Equal(TreasureEntryKind.Lot, list.TreasureRows[0].Entry);
            Assert.Equal("77", StockUiTreasurePool.RollText(pool.GetMemberEntry(4, LocalId, LocalId)));
        }

        [Fact]
        public void ResentPool_ResetsYourOwnPassToo()
        {
            var f = new Fixture();
            f.Found(0, 4096, 497_000);
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(0, LocalId, 0x0400, -1, 0, 0)));
            Assert.Equal(TreasureEntryKind.Pass, f.Pool.GetSlot(0)!.Entry);
            var resent = TrophyList(0, 4096, 497_000, entry: 1);
            BinaryPrimitives.WriteUInt32LittleEndian(resent.AsSpan(4, 4), 0);
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), resent));
            Assert.Equal(TreasureEntryKind.None, f.Pool.GetSlot(0)!.Entry);
            Assert.Equal("?", StockUiTreasurePool.RollText(f.Pool.GetMemberEntry(0, LocalId, LocalId)));
        }

        private static (StockUiMenuController Menus, TreasurePoolState Pool, PacketDispatcher Dispatcher, List<byte[]> Sent, List<string> Notices, InventoryState Inventory)
            RealPath(UiResourceLibrary library)
        {
            var pool = new TreasurePoolState();
            var inventory = new InventoryState();
            var sent = new List<byte[]>();
            var module = new TreasurePacketModule(pool, new LocalPlayerState { ServerId = LocalId }, inventory, (data, _) =>
            {
                sent.Add(data.ToArray());
                return Task.CompletedTask;
            });
            var dispatcher = new PacketDispatcher();
            module.Register(dispatcher);
            var menus = new StockUiMenuController
            {
                Library = library,
                TreasurePool = pool,
                Inventory = inventory,
                ItemLookup = id => new ItemRecord { ItemId = id, Name = $"Item {id}", LogName = $"item {id}", Flags = id == 1234 ? StockUiTreasurePool.RareFlag : 0 },
                TreasureLot = slot => module.SendLotAsync(slot),
                TreasurePass = slot => module.SendPassAsync(slot),
            };
            var notices = new List<string>();
            menus.NoticePosted += notices.Add;
            pool.Changed += menus.OnTreasureChanged;
            // An 80-slot bag with a few things in it.
            inventory.SetContainerSizes(ContainerId.Inventory, 80, 80);
            inventory.SetItem(ContainerId.Inventory, 1, 4096, 12, ItemLockFlag.Normal);
            return (menus, pool, dispatcher, sent, notices, inventory);
        }

        private static StockUiOpenMenu OpenActionWindow(StockUiMenuController menus)
        {
            menus.OpenTreasurePool(null);
            menus.Activate();
            return menus.Top!;
        }

        [Fact]
        public void CastLot_WithAFullBag_ShowsRetailsMessageAndSendsNothing()
        {
            var (menus, pool, dispatcher, sent, notices, inventory) = RealPath(UiResourceLibrary.FromDefinitions(new[] { LootMenu(), LotMenu(), DoneMenu() }));
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), TrophyList(0, 4096, 497_000)));
            for (byte i = 2; i <= 80; i++) inventory.SetItem(ContainerId.Inventory, i, 4097, 1, ItemLockFlag.Normal);

            var action = OpenActionWindow(menus);
            menus.Activate(); // Cast Lot
            Assert.Empty(sent);
            Assert.Equal(StockUiTreasurePool.InventoryFullMessage, Assert.Single(notices));
            Assert.Same(action, menus.Top); // the window stays for Pass

            // Pass still goes out with a full bag.
            action.SelectedButtonId = StockUiTreasurePool.PassButton;
            menus.Activate();
            Assert.Equal(0x042, BinaryPrimitives.ReadUInt16LittleEndian(Assert.Single(sent)) & 0x1FF);
        }

        [Fact]
        public void CastLot_OnARareItemAlreadyHeld_ShowsRetailsMessageAndSendsNothing()
        {
            var (menus, pool, dispatcher, sent, notices, inventory) = RealPath(UiResourceLibrary.FromDefinitions(new[] { LootMenu(), LotMenu(), DoneMenu() }));
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), TrophyList(0, 1234, 497_000)));
            inventory.SetItem(ContainerId.MogSafe, 3, 1234, 1, ItemLockFlag.Normal); // held anywhere but the recycle bin

            OpenActionWindow(menus);
            menus.Activate();
            Assert.Empty(sent);
            Assert.Equal(StockUiTreasurePool.RareHeldMessage, Assert.Single(notices));
        }

        [Fact]
        public void CastLot_AfterAPass_IsGreyed_AsLandSandBoatRefusesIt()
        {
            // LSB's passItem adds the passer to the lotters, and lotItem is skipped once hasLottedItem is true.
            var (menus, pool, dispatcher, sent, notices, _) = RealPath(UiResourceLibrary.FromDefinitions(new[] { LootMenu(), LotMenu(), DoneMenu() }));
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), TrophyList(0, 4096, 497_000)));
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(0, LocalId, 0x0400, -1, 0, 0)));
            var action = OpenActionWindow(menus);
            Assert.True(action.IsGreyed(StockUiTreasurePool.LotButton));
            Assert.True(action.IsGreyed(StockUiTreasurePool.PassButton));
        }

        /// <summary>
        /// The maintainer's path through the real input: the target command menu on yourself, Treasure, a row, Cast Lot,
        /// by keyboard (Enter / Down) and by gamepad (A / d-pad), on the retail menu DAT; then LandSandBoat's lot reply.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CastLot_ThroughTheRealInputPath_SendsTheLotAndShowsIt(bool gamepad)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            if (library == null) return;
            var (menus, pool, dispatcher, sent, notices, _) = RealPath(library);
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), TrophyList(0, 4096, 497_000)));
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D2, 60, 1), TrophyList(1, 4097, 497_000)));

            var profile = gamepad ? InputProfile.CreateGamepadDefault() : InputProfile.CreateCompact();
            var input = new InputState();
            var dt = TimeSpan.FromMilliseconds(16);
            void Press(GordianKey key, GamepadButton button)
            {
                if (gamepad) input.SetGamepadState(new GamepadState(true, button, System.Numerics.Vector2.Zero, System.Numerics.Vector2.Zero, 0f, 0f, 1));
                else input.SetKeyDown(key);
                input.MenuContext = menus.IsOpen;
                input.Update(profile, dt);
                menus.ProcessInput(input, dt);
                if (gamepad) input.SetGamepadState(new GamepadState(true, GamepadButton.None, System.Numerics.Vector2.Zero, System.Numerics.Vector2.Zero, 0f, 0f, 2));
                else input.SetKeyUp(key);
                input.MenuContext = menus.IsOpen;
                input.Update(profile, dt);
                menus.ProcessInput(input, dt);
            }

            Assert.True(menus.OpenCommandMenu(new StockUiTargetContext(StockUiTargetKind.Self, LocalId, "Gordian", HasTreasure: true)));
            var command = menus.Top!;
            int treasure = command.CommandRows.ToList().FindIndex(r => r.Entry.Command == StockUiMenuCommand.TreasurePool);
            Assert.True(treasure >= 0);
            while (command.SelectedButtonId != treasure + 1) Press(GordianKey.Down, GamepadButton.DPadDown);
            Press(GordianKey.Enter, GamepadButton.A); // Treasure
            var list = menus.Top!;
            Assert.True(list.IsTreasureList);
            Press(GordianKey.Down, GamepadButton.DPadDown); // the second item, slot 1
            Assert.Equal(2, list.SelectedButtonId);
            Press(GordianKey.Enter, GamepadButton.A); // the row
            var action = menus.Top!;
            Assert.Equal((byte)1, action.TreasureActionSlot);
            Assert.Equal(StockUiTreasurePool.LotButton, action.SelectedButtonId);
            Press(GordianKey.Enter, GamepadButton.A); // Cast Lot
            Assert.Empty(notices);
            var packet = Assert.Single(sent);
            Assert.Equal(0x041, BinaryPrimitives.ReadUInt16LittleEndian(packet) & 0x1FF);
            Assert.Equal(1, packet[4]); // TrophyItemIndex
            Assert.Equal(2, packet[5]); // PropertyItemIndex: the first empty bag slot
            Assert.Same(list, menus.Top);

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(1, LocalId, 0x0400, 408, LocalId, 408)));
            Assert.Equal(TreasureEntryKind.Lot, list.TreasureRows[1].Entry);
            Assert.Equal("408", StockUiTreasurePool.RollText(pool.GetMemberEntry(1, LocalId, LocalId)));
        }

        [Fact]
        public void Done_PassesEveryItemNotLottedAndTogglesWithPlus()
        {
            var (f, menus, sent, _) = Setup();
            f.Found(0, 4096, 497_000);
            f.Found(1, 4097, 497_000, entry: (byte)TreasureEntryKind.Lot, localLot: 300);
            f.Found(2, 4098, 497_000);
            f.Found(3, 4099, 497_000);
            // Slot 2 already passed (LandSandBoat's 0x0D3: EntryPoint 0xFFFF).
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), LsbEntry(2, LocalId, 0x0400, -1, 0, 0)));
            var list = menus.OpenTreasurePool(null)!;

            // + / Y: the cursor to Done and back.
            Assert.True(menus.ToggleTreasureDone());
            Assert.True(menus.Top!.IsTreasureDone);
            Assert.True(menus.Top.IsTreasureWindow);
            Assert.True(menus.ToggleTreasureDone());
            Assert.Same(list, menus.Top);

            Assert.True(menus.ToggleTreasureDone());
            menus.Activate(); // Done
            Assert.Equal(new[] { ("pass", (byte)0), ("pass", (byte)3) }, sent.OrderBy(x => x.Item2));
            Assert.Same(list, menus.Top);

            // Outside the list + does nothing here.
            menus.CloseAll();
            Assert.False(menus.ToggleTreasureDone());
        }

        private static UiMenuDefinition LootMenu()
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= 10; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 0, Y = (short)(5 + 18 * (i - 1)), Width = 132, Height = 16,
                    NavUp = (sbyte)Math.Max(1, i - 1), NavDown = (sbyte)Math.Min(10, i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return new UiMenuDefinition { Category = "menu", Name = StockUiTreasurePool.ListMenu, Frame = new UiMenuFrame { X = 16, Y = 48, Width = 182, Height = 190 }, Buttons = buttons };
        }

        private static UiMenuDefinition LotMenu() => new()
        {
            Category = "menu",
            Name = StockUiTreasurePool.ActionMenu,
            Frame = new UiMenuFrame { X = 0, Y = 0, Width = 112, Height = 40 },
            Buttons = new[]
            {
                new UiMenuButton { ButtonId = 1, X = 21, Y = 5, Width = 88, Height = 16, NavUp = 2, NavDown = 2, NavLeft = 1, NavRight = 1 },
                new UiMenuButton { ButtonId = 2, X = 21, Y = 21, Width = 88, Height = 16, NavUp = 1, NavDown = 1, NavLeft = 2, NavRight = 2 },
            },
        };

        private static UiMenuDefinition DoneMenu() => new()
        {
            Category = "menu",
            Name = StockUiTreasurePool.DoneMenu,
            Frame = new UiMenuFrame { X = 384, Y = 48, Width = 112, Height = 45, Anchor = UiAnchor.TopRight },
            Buttons = new[] { new UiMenuButton { ButtonId = 1, X = 16, Y = 22, Width = 88, Height = 16, NavUp = -1, NavDown = -1, NavLeft = -1, NavRight = -1 } },
        };

        private static (Fixture F, StockUiMenuController Menus, List<(string, byte)> Sent, List<string> Notices) Setup()
        {
            var f = new Fixture();
            var sent = new List<(string, byte)>();
            var notices = new List<string>();
            var menus = new StockUiMenuController
            {
                Library = UiResourceLibrary.FromDefinitions(new[] { LootMenu(), LotMenu(), DoneMenu() }),
                TreasurePool = f.Pool,
                ItemLookup = id => new ItemRecord { ItemId = id, Name = $"Item {id}", LogName = $"item {id}" },
                TreasureLot = slot => { sent.Add(("lot", slot)); return Task.CompletedTask; },
                TreasurePass = slot => { sent.Add(("pass", slot)); return Task.CompletedTask; },
            };
            menus.NoticePosted += notices.Add;
            f.Pool.Changed += menus.OnTreasureChanged;
            return (f, menus, sent, notices);
        }

        [Fact]
        public void List_ShowsThePoolAndCastsLotsFromTheActionWindow()
        {
            var (f, menus, sent, _) = Setup();
            f.Found(3, 4096, 497_000);
            f.Found(7, 4097, 497_500);

            var list = menus.OpenTreasurePool(null);
            Assert.NotNull(list);
            Assert.True(list!.IsTreasureList);
            Assert.Equal(new byte[] { 3, 7 }, list.TreasureRows.Select(r => r.Slot));
            Assert.Equal("Item 4096", list.TreasureRows[0].Name);

            // Only rows with an item take the cursor.
            menus.Move(InputAction.MenuDown);
            Assert.Equal(2, list.SelectedButtonId);
            menus.Move(InputAction.MenuDown);
            Assert.Equal(2, list.SelectedButtonId);

            // Confirm opens Cast Lot / Pass over the list's right part, past the row's right edge and level with it (#1080:
            // retail's left edge at x 150).
            menus.Activate();
            var action = menus.Top!;
            Assert.Equal((byte)7, action.TreasureActionSlot);
            Assert.Equal((150, 48 + 23), ((int)action.Menu.Frame.X, (int)action.Menu.Frame.Y));
            Assert.False(action.OverlapsAuthored(list)); // the list stays drawn under it
            Assert.Equal(StockUiTreasurePool.LotButton, action.SelectedButtonId);
            menus.Activate();
            Assert.Equal(("lot", (byte)7), Assert.Single(sent));
            Assert.Same(list, menus.Top);
        }

        [Fact]
        public void ActionWindow_GreysWhatYouHaveDone_AndPassStaysAfterALot()
        {
            var (f, menus, sent, notices) = Setup();
            f.Found(0, 4096, 497_000, entry: (byte)TreasureEntryKind.Lot, localLot: 337);
            menus.OpenTreasurePool(null);
            menus.Activate();
            var action = menus.Top!;
            Assert.True(action.IsGreyed(StockUiTreasurePool.LotButton));
            Assert.False(action.IsGreyed(StockUiTreasurePool.PassButton));
            Assert.Equal(StockUiTreasurePool.PassButton, action.SelectedButtonId);

            action.SelectedButtonId = StockUiTreasurePool.LotButton;
            menus.Activate();
            Assert.Empty(sent);
            Assert.Single(notices);
            Assert.Same(action, menus.Top);

            action.SelectedButtonId = StockUiTreasurePool.PassButton;
            menus.Activate();
            Assert.Equal(("pass", (byte)0), Assert.Single(sent));
        }

        [Fact]
        public void PoolChanges_RefreshTheListAndCloseItWhenEmpty()
        {
            var (f, menus, _, _) = Setup();
            f.Found(2, 4096, 497_000);
            f.Found(5, 4097, 497_000);
            var list = menus.OpenTreasurePool(null)!;
            menus.Move(InputAction.MenuDown); // slot 5
            menus.Activate();
            Assert.Equal((byte)5, menus.Top!.TreasureActionSlot);

            // Slot 2 is given out (a judgement): the cursor follows slot 5 to the first row.
            var judge = new byte[56];
            judge[16] = 2;
            judge[17] = (byte)TreasureJudge.Win;
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), judge));
            Assert.Single(list.TreasureRows);
            Assert.Equal(1, list.SelectedButtonId);
            Assert.Equal((byte)5, menus.Top!.TreasureActionSlot);

            // Slot 5 goes too: the action window and the empty list close.
            judge[16] = 5;
            Assert.True(f.Dispatcher.Dispatch(new PacketHeader(0x0D3, 60, 1), judge));
            Assert.False(menus.IsOpen);
        }

        [Fact]
        public void EmptyPool_PostsANoticeInsteadOfOpening()
        {
            var (_, menus, _, notices) = Setup();
            Assert.Null(menus.OpenTreasurePool(null));
            Assert.Equal("There is nothing in the treasure pool.", Assert.Single(notices));
        }

        [Theory]
        [InlineData(StockUiTargetKind.Self, false, false)]
        [InlineData(StockUiTargetKind.Player, false, false)]
        [InlineData(StockUiTargetKind.Monster, false, false)]
        [InlineData(StockUiTargetKind.Monster, true, true)]
        public void CommandMenu_OffersTreasureBeforeCheckWhileThePoolHasItems(StockUiTargetKind kind, bool engaged, bool withTarget)
        {
            var context = new StockUiTargetContext(kind, 1, "X", engaged, withTarget);
            Assert.DoesNotContain(StockUiCommandMenu.Compose(context), r => r.Entry.Command == StockUiMenuCommand.TreasurePool);
            var rows = StockUiCommandMenu.Compose(context with { HasTreasure = true });
            int treasure = rows.ToList().FindIndex(r => r.Entry.Command == StockUiMenuCommand.TreasurePool);
            Assert.True(treasure >= 0);
            Assert.Equal(StockUiMenuCommand.Check, rows[treasure + 1].Entry.Command);
            Assert.Equal("Treasure", rows[treasure].Label.Text);
            // Pets and trusts list it too (#63); their position is provisional.
            foreach (var other in new[] { StockUiTargetKind.Pet, StockUiTargetKind.Trust })
            {
                Assert.Contains(StockUiCommandMenu.Compose(new StockUiTargetContext(other, 1, "X", HasTreasure: true)),
                    r => r.Entry.Command == StockUiMenuCommand.TreasurePool);
            }
        }

        [Fact]
        public void RetailMenus_LootWindowsResolve()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var ui = UiResourceLibrary.Load(rm);
            if (ui == null) return;

            Assert.True(ui.TryGetMenu(StockUiTreasurePool.ListMenu, out var loot));
            Assert.Equal((16, 48, 182, 190, UiAnchor.TopLeft), (loot.Frame.X, loot.Frame.Y, loot.Frame.Width, loot.Frame.Height, loot.Frame.Anchor));
            Assert.Equal(73, loot.Frame.TitleTextId);
            Assert.Equal(10, loot.Buttons.Count);
            for (int i = 1; i <= 10; i++) Assert.Equal((0, 5 + 18 * (i - 1)), ((int)loot.FindButton(i)!.X, (int)loot.FindButton(i)!.Y));

            Assert.True(ui.TryGetMenu(StockUiTreasurePool.ActionMenu, out var lootope));
            foreach (int id in new[] { StockUiTreasurePool.LotButton, StockUiTreasurePool.PassButton })
            {
                var button = lootope.FindButton(id)!;
                Assert.Contains(button.Shapes, s => s.Kind == 0 && ui.TryGetImage(s, out _));
                Assert.Contains(button.Shapes, s => s.Kind == 4 && ui.TryGetImage(s, out _)); // greyed
            }
            Assert.True(ui.TryGetMenu(StockUiTreasurePool.DoneMenu, out var done));
            Assert.Equal((384, 48, UiAnchor.TopRight), ((int)done.Frame.X, (int)done.Frame.Y, done.Frame.Anchor));
            Assert.NotNull(done.FindButton(StockUiTreasurePool.DoneButton));
            // The command menus' Treasure label resolves.
            Assert.True(ui.TryGetMenu(StockUiCommandMenu.Treasure.Menu, out var playermo));
            Assert.NotNull(playermo.FindButton(StockUiCommandMenu.Treasure.Button));
        }
    }
}

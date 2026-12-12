// tests/Gordian.Engine.Tests/Ui/StockUiAuctionTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Network.Search;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The stock Auction House windows (#90): open, browse, price history, bid, sell with the fee quote, Sales Status, cancel;
    /// Price Set's arrow keys (#944), the Escapes after a Yes / No (#945), retail's sell steps and cursor memory (#946), the bid
    /// lines (#947) and the help and history details (#948).
    /// </summary>
    public class StockUiAuctionTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private const ushort FireCrystal = 4096, BronzeDagger = 16449, Hatchet = 1021, BronzeCap = 12448;

        private static readonly Dictionary<ushort, ItemRecord> Records = new()
        {
            [FireCrystal] = new ItemRecord { ItemId = FireCrystal, Name = "Fire Crystal", LogName = "fire crystal", LogPlural = "fire crystals", StackSize = 12 },
            [BronzeDagger] = new ItemRecord { ItemId = BronzeDagger, Name = "Bronze Dagger", LogName = "bronze dagger", StackSize = 1 },
            [Hatchet] = new ItemRecord { ItemId = Hatchet, Name = "Hatchet", LogName = "hatchet", StackSize = 12, Flags = StockUiAuction.NoAuctionFlag },
            [BronzeCap] = new ItemRecord { ItemId = BronzeCap, Name = "Bronze Cap", LogName = "bronze cap", EquipSlotsMask = 1 << (int)EquipSlotId.Head, ItemType = 5 },
        };

        private static UiMenuDefinition List(string name, short x, short y, UiAnchor anchor, int count, short frameHelp = -1, int pitch = 16, short rowX = 16)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= count; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = rowX, Y = (short)(6 + pitch * (i - 1)), Width = 88, Height = 16,
                    NavUp = (sbyte)(i == 1 ? 1 : i - 1), NavDown = (sbyte)(i == count ? i : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                    HelpTextId = (short)(900 + i),
                });
            }
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = x, Y = y, Width = 112, Height = (short)(10 + pitch * count), Anchor = anchor, HelpTextId = frameHelp }, Buttons = buttons };
        }

        private static UiResourceLibrary Library() => UiResourceLibrary.FromDefinitions(new[]
        {
            List(StockUiAuction.MainMenu, 384, 48, UiAnchor.TopRight, 3),
            List(StockUiAuction.CategoryMenu, 384, 48, UiAnchor.TopRight, 9),
            List("aucweapo", 384, 48, UiAnchor.TopRight, 15),
            List(StockUiAuction.ItemMenu, 384, 48, UiAnchor.TopRight, 3),
            List(StockUiAuction.SaleMenu, 384, 48, UiAnchor.TopRight, 2),
            List(StockUiAuction.YesNoMenu, 384, 48, UiAnchor.TopRight, 2),
            List(StockUiAuction.ListMenu, 16, 48, UiAnchor.TopLeft, 10, 3, 18, 0),
            List(StockUiAuction.HistoryMenu, 16, 48, UiAnchor.TopLeft, 10, 548, 18, 0),
            new UiMenuDefinition { Name = StockUiAuction.PriceMenu, Frame = new UiMenuFrame { X = 130, Y = 240, Width = 366, Height = 56, HelpTextId = 352 } },
            List(StockUiMenuEntries.MessageYesNoMenu, 130, 200, UiAnchor.TopLeft, 2),
            List(StockUiItems.ListMenu, 16, 48, UiAnchor.TopLeft, 10, 3, 18, 3),
            SellConfirm(),
        });

        /// <summary><c>shopsell</c> as the DAT has it: Sell (help 466) over Cancel (help 421).</summary>
        private static UiMenuDefinition SellConfirm() => new()
        {
            Name = StockUiAuction.SellConfirmMenu,
            Frame = new UiMenuFrame { X = 16, Y = 256, Width = 112, Height = 40, Anchor = UiAnchor.BottomLeft },
            Buttons = new[]
            {
                new UiMenuButton { ButtonId = 1, X = 21, Y = 5, Width = 88, Height = 16, NavUp = 2, NavDown = 2, NavLeft = 1, NavRight = 1, HelpTextId = 466 },
                new UiMenuButton { ButtonId = 2, X = 21, Y = 21, Width = 88, Height = 16, NavUp = 1, NavDown = 1, NavLeft = 2, NavRight = 2, HelpTextId = 421 },
            },
        };

        private sealed class Harness
        {
            public readonly InventoryState Inventory = new();
            public readonly StockUiMenuController Menus = new() { Library = Library() };
            public readonly List<string> Notices = new();
            public readonly List<string> Errors = new();
            public readonly List<string> Sent = new();
            public readonly List<byte> ListsAsked = new();

            public Harness()
            {
                Menus.Inventory = Inventory;
                Menus.ItemLookup = id => Records.TryGetValue(id, out var r) ? r : null;
                Menus.MenuMessageText = id => id switch
                {
                    StockUiAuction.MessageBidSuccessful => "Your bid was successful.",
                    StockUiAuction.MessagePlaced => "Merchandise placed on auction.\nIf merchandise remains unsold after 30 weeks (Vana'diel time), it will be returned to your current residence.",
                    _ => null,
                };
                Menus.NoticePosted += Notices.Add;
                Menus.ErrorPosted += Errors.Add;
                Menus.AuctionHouse = () => Inventory.AuctionHouse;
                Menus.AuctionOpenRequested = () => Record("workcheck");
                Menus.AuctionSalesRequested = () => Record("info");
                Menus.AuctionBid = (item, price, stack, slot) => Record($"bid {item} {price} {(stack ? "stack" : "single")} {slot}");
                Menus.AuctionAskCommit = (slot, item, price, stack) => Record($"askcommit {slot} {item} {price} {(stack ? "stack" : "single")}");
                Menus.AuctionListForSale = (saleSlot, slot, price, stack) => Record($"lotin {saleSlot} {slot} {price} {(stack ? "stack" : "single")}");
                Menus.AuctionCancelSale = slot => Record($"lotcancel {slot}");
                Menus.AuctionListRequested = category =>
                {
                    lock (ListsAsked) ListsAsked.Add(category);
                    IReadOnlyList<AuctionListItem> items = category == 2
                        ? new[] { new AuctionListItem(BronzeDagger, 3, 0) }
                        : new[] { new AuctionListItem(FireCrystal, 2, 5) };
                    return Task.FromResult<IReadOnlyList<AuctionListItem>?>(items);
                };
                Menus.AuctionHistoryRequested = (item, stack) => Task.FromResult<IReadOnlyList<AuctionHistoryEntry>?>(new[]
                {
                    new AuctionHistoryEntry(stack ? 1800u : 160u, 1_700_000_000, "Seller", "Buyer"),
                });
                Inventory.AuctionHouse.Opened += Menus.OnAuctionOpened;
                Inventory.AuctionHouse.SalesChanged += Menus.OnAuctionSalesChanged;
                Inventory.AuctionHouse.ResponseReceived += Menus.OnAuctionResponse;
                Inventory.SetContainerSizes(ContainerId.Inventory, 30, 30);
                Inventory.SetItem(ContainerId.Inventory, 0, InventoryState.GilItemId, 5000, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 1, FireCrystal, 12, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 2, BronzeDagger, 1, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 3, Hatchet, 1, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 4, BronzeCap, 1, ItemLockFlag.Normal);
                Inventory.SetEquip(EquipSlotId.Head, ContainerId.Inventory, 4);
            }

            private Task Record(string what)
            {
                lock (Sent) Sent.Add(what);
                return Task.CompletedTask;
            }

            public bool HasSent(string what)
            {
                lock (Sent) return Sent.Contains(what);
            }

            public void Server(AuctionCommand command, sbyte slot, sbyte result, ushort itemId = 0, uint price = 0, byte quantity = 1, byte stat = 3,
                uint paramStacks = 0, ushort paramWorkIndex = 0) =>
                Inventory.SetAuctionResponse(new AuctionResponse(command, slot, result, 0, itemId != 0 ? stat : (byte)0, 1, itemId, quantity, price, string.Empty,
                    ParamStacks: paramStacks, ParamWorkIndex: paramWorkIndex));

            public StockUiOpenMenu Open()
            {
                Server(AuctionCommand.Open, -1, 1);
                Assert.True(Menus.IsAuctionOpen);
                SpinUntil(() => HasSent("workcheck"));
                return Menus.Top!;
            }

            public void Choose(int button)
            {
                Menus.Top!.SelectedButtonId = button;
                Menus.Activate();
            }

            public bool HasSentAny(string prefix)
            {
                lock (Sent) return Sent.Exists(s => s.StartsWith(prefix, StringComparison.Ordinal));
            }

            public void TypePrice(string digits)
            {
                Assert.True(Menus.MacroField.IsOpen);
                Menus.MacroField.InsertText(digits);
                Menus.MacroField.Commit();
            }
        }

        private static void SpinUntil(Func<bool> condition) =>
            Assert.True(System.Threading.SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)));

        [Fact]
        public void Mopen_OpensTheAuctionWindowAsTheRoot_AndSendsWorkCheck()
        {
            var h = new Harness();
            var root = h.Open();
            Assert.Equal(StockUiAuction.MainMenu, root.Name);
            Assert.Single(h.Menus.OpenMenus);
        }

        [Fact]
        public void Bid_BrowsesACategory_ShowsHistory_AndBidsAfterTheQuestion()
        {
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            Assert.Equal(StockUiAuction.CategoryMenu, h.Menus.Top!.Name);
            h.Choose(1); // Weapons
            Assert.Equal("aucweapo", h.Menus.Top!.Name);
            h.Choose(2); // Daggers: category 2
            var list = h.Menus.Top!;
            Assert.Equal(StockUiAuctionView.List, list.AuctionView);
            Assert.Equal(StockUiAuction.BidTitle, list.AuctionTitle);
            Assert.Equal(StockUiAuction.HelpSelectItem, list.AuctionHelpId);
            SpinUntil(() => !list.AuctionLoading);
            Assert.Equal(new byte[] { 2 }, h.ListsAsked);
            var row = Assert.Single(list.AuctionRows);
            Assert.Equal((BronzeDagger, false, 3u), (row.ItemId, row.Stack, row.Listings));
            Assert.Equal(BronzeDagger, list.DescribedItem);

            h.Menus.Activate();
            Assert.Equal(StockUiAuction.ItemMenu, h.Menus.Top!.Name);
            Assert.False(h.Menus.Top!.IsGreyed(StockUiAuction.ItemBidButton));
            h.Choose(StockUiAuction.ItemHistoryButton);
            var history = h.Menus.Top!;
            Assert.Equal(StockUiAuctionView.History, history.AuctionView);
            Assert.Same(list, history.Parent); // Price History / Bid / Sort gives way: Cancel goes back to the list
            Assert.Equal(BronzeDagger, history.DescribedItem);
            SpinUntil(() => history.AuctionHistory.Count == 1);
            string date = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).ToLocalTime().ToString("yy/M/d", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(new StockUiAuctionHistoryRow(date, "Seller", "Buyer", 160, 1_700_000_000), history.AuctionHistory[0]);
            h.Menus.Activate();
            Assert.Contains(StockUiAuction.HistoryLine(history.AuctionHistory[0]), h.Notices);
            h.Menus.CloseTop();
            Assert.Same(list, h.Menus.Top);

            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            // Bid closes auc3; the list gives way to the item's info while Price Set is up (retail, 2026-12-10).
            Assert.Equal(StockUiAuctionView.Price, h.Menus.Top!.AuctionView);
            Assert.Same(list, h.Menus.Top!.Parent);
            Assert.True(list.AuctionBidConfirm);
            h.TypePrice("1500");
            // Price Set and Price History / Bid / Sort close; the list gives way to the question, the cursor on No (image-27).
            var question = h.Menus.Top!;
            Assert.Equal((StockUiMenuEntries.MessageYesNoMenu, "Make a bid of 1,500 gil\nfor the bronze dagger?", 2),
                (question.Name, question.Message, question.SelectedButtonId));
            Assert.Same(list, question.Parent);
            Assert.True(list.AuctionBidConfirm);
            // Upright and left-aligned from the window's top left, as retail's (#948).
            Assert.True(question.IsPrompt);
            h.Choose(1); // Yes
            SpinUntil(() => h.HasSent($"bid {BronzeDagger} 1500 single 0"));
            SpinUntil(() => !list.AuctionBidConfirm);
            Assert.Same(list, h.Menus.Top);
            Assert.False(list.ShowsQuantity);
            Assert.True(list.AuctionBidPending); // "Placing bid . . ." until the answer (#947)

            h.Server(AuctionCommand.Bid, 0, 1, BronzeDagger, 1500);
            Assert.Contains("You buy the bronze dagger for 1,500 gil.", h.Notices);
            Assert.False(list.AuctionBidPending);
            SpinUntil(() => { lock (h.ListsAsked) return h.ListsAsked.Count == 2; });
        }

        [Fact]
        public void Bid_StackRowBidsAStack_AndRefusesMoreThanTheGil()
        {
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(8); // Crystals: category 35
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 2);
            Assert.Equal(new[] { (false, 2u), (true, 5u) }, list.AuctionRows.Select(r => (r.Stack, r.Listings)));
            list.SelectedButtonId = 2;
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("6000");
            Assert.Contains("You do not have enough gil.", h.Notices);
            Assert.True(h.Menus.MacroField.IsOpen); // the field opens again with the price
            Assert.Equal("6000", h.Menus.MacroField.Text);

            // A stack's question names the log plural; No sends nothing and brings the list back.
            for (int i = 0; i < 4; i++) h.Menus.MacroField.HandleKey(GordianKey.Backspace, InputModifiers.None);
            h.TypePrice("110");
            Assert.Equal("Make a bid of 110 gil\nfor the fire crystals?", h.Menus.Top!.Message);
            h.Menus.CloseTop();
            SpinUntil(() => !list.AuctionBidConfirm);
            Assert.Same(list, h.Menus.Top);
            Assert.False(h.HasSent($"bid {FireCrystal} 110 stack 0"));
        }

        [Fact]
        public void BidAnswer_NamesTheItemCountAndPrice_OnSuccessAndFailure()
        {
            // Retail on local LSB, 2026-12-08 (#947): "You were unable to buy the 12 fire crystals for 1 gil." (result 197).
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(8); // Crystals
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 2);
            list.SelectedButtonId = 2;
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("1");
            h.Choose(1);
            SpinUntil(() => list.AuctionBidPending);
            h.Server(AuctionCommand.Bid, 0, unchecked((sbyte)0xC5));
            Assert.Equal("You were unable to buy the 12 fire crystals for 1 gil.", h.Notices[^1]);
            Assert.False(list.AuctionBidPending);

            // A refusal XiPackets words keeps its own line.
            h.Server(AuctionCommand.Bid, 0, unchecked((sbyte)0xE5), FireCrystal, 1);
            Assert.Equal(StockUiAuction.CannotBidMessage, h.Notices[^1]);
        }

        [Fact]
        public void BidAnswer_WithNoBidPending_ReadsAStacksSizeFromTheAnswer()
        {
            // LandSandBoat's Bid answer carries the stack size for a stack and 1 for a single (packet logs on local LSB,
            // 2026-12-08 and 2026-12-10: item 4096 as a stack 12, item 16535 as a single 1).
            var h = new Harness();
            h.Open();
            h.Server(AuctionCommand.Bid, 0, 1, FireCrystal, 1080, paramStacks: 12);
            Assert.Equal("You buy the 12 fire crystals for 1,080 gil.", h.Notices[^1]);
            h.Server(AuctionCommand.Bid, 0, 1, BronzeDagger, 150, paramStacks: 1);
            Assert.Equal("You buy the bronze dagger for 150 gil.", h.Notices[^1]);
        }

        [Fact]
        public void BidAnswers_FromTwoLists_EachPrintTheirOwnItem()
        {
            // A bid on the daggers, Escape to the categories, a bid on the crystals before the first answer: each answer
            // prints its own item from the answer (LSB's Bid answer carries the stack size in ParamStacks), and the first
            // answer ends the pending bid, so no list stays on "Placing bid . . ." (#1002 review).
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(1);
            h.Choose(2); // Daggers
            var daggers = h.Menus.Top!;
            SpinUntil(() => daggers.AuctionRows.Count == 1);
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("150");
            h.Choose(1); // Yes
            SpinUntil(() => daggers.AuctionBidPending && h.HasSentAny($"bid {BronzeDagger} "));

            h.Menus.CloseTop();
            h.Menus.CloseTop();
            Assert.Equal(StockUiAuction.CategoryMenu, h.Menus.Top!.Name);
            h.Choose(8); // Crystals
            var crystals = h.Menus.Top!;
            SpinUntil(() => crystals.AuctionRows.Count == 2);
            crystals.SelectedButtonId = 2; // the stack
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("1080");
            h.Choose(1); // Yes
            SpinUntil(() => crystals.AuctionBidPending && h.HasSentAny($"bid {FireCrystal} "));

            h.Server(AuctionCommand.Bid, 0, 1, BronzeDagger, 150, paramStacks: 1);
            Assert.Equal("You buy the bronze dagger for 150 gil.", h.Notices[^1]);
            Assert.False(crystals.AuctionBidPending);
            h.Server(AuctionCommand.Bid, 0, 1, FireCrystal, 1080, paramStacks: 12);
            Assert.Equal("You buy the 12 fire crystals for 1,080 gil.", h.Notices[^1]);
            Assert.False(crystals.AuctionBidPending);
        }

        [Fact]
        public void Sell_WhileTheFeeIsAsked_ConfirmOnAnotherRowDoesNothing()
        {
            // #1002 review: after Sell, Confirm on another row before the fee comes opened a Price Set the fee's answer closed.
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            h.Menus.Activate();
            h.TypePrice("2000");
            h.Choose(StockUiAuction.SellConfirmSellButton);
            SpinUntil(() => h.HasSent($"askcommit 1 {FireCrystal} 2000 stack"));
            Assert.Same(list, h.Menus.Top);

            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == BronzeDagger) + 1;
            h.Menus.Activate();
            Assert.Same(list, h.Menus.Top);
        }

        [Fact]
        public void Sell_WhileTheListingIsSent_ConfirmOnAnotherRowDoesNothing()
        {
            // #1002 review: after Place's Yes, Confirm on another row before the LotIn answer opened a Price Set the answer closed.
            var h = new Harness();
            var list = QuoteFee(h, 15);
            h.Choose(1); // the fee: Yes
            SpinUntil(() => h.Menus.Top?.Message?.StartsWith("Place", StringComparison.Ordinal) == true);
            h.Choose(1); // Place: Yes
            SpinUntil(() => h.HasSent("lotin 0 1 2000 stack"));
            SpinUntil(() => ReferenceEquals(list, h.Menus.Top));

            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == BronzeDagger) + 1;
            h.Menus.Activate();
            Assert.Same(list, h.Menus.Top);

            h.Server(AuctionCommand.LotIn, -1, 1);
            Assert.Equal((StockUiAuction.MainMenu, StockUiAuction.SellButton), (h.Menus.Top!.Name, h.Menus.Top!.SelectedButtonId));
            Assert.Single(h.Menus.OpenMenus);
        }

        [Fact]
        public void Sell_AfterAFailedListing_TakesAnotherPick()
        {
            var h = new Harness();
            var list = QuoteFee(h, 15);
            h.Choose(1); // the fee: Yes
            SpinUntil(() => h.Menus.Top?.Message?.StartsWith("Place", StringComparison.Ordinal) == true);
            h.Choose(1); // Place: Yes
            SpinUntil(() => h.HasSentAny("lotin"));
            SpinUntil(() => ReferenceEquals(list, h.Menus.Top));
            h.Server(AuctionCommand.LotIn, -1, 0);

            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == BronzeDagger) + 1;
            h.Menus.Activate();
            Assert.Equal(StockUiAuctionView.Price, h.Menus.Top!.AuctionView);
        }

        [Fact]
        public void Bid_WhenTheSendFails_StopsPlacingTheBid()
        {
            var h = new Harness();
            bool tried = false;
            h.Menus.AuctionBid = (_, _, _, _) =>
            {
                tried = true;
                throw new InvalidOperationException("not connected");
            };
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(1);
            h.Choose(2); // Daggers
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 1);
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("150");
            h.Choose(1); // Yes
            SpinUntil(() => tried && h.Notices.Exists(n => n.StartsWith("Auction bid failed", StringComparison.Ordinal)));
            Assert.False(list.AuctionBidPending); // the help bar does not keep "Placing bid . . ."
        }

        [Fact]
        public void BidAnswer_PrintsTheSystemMessageTablesLines()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            string? Name(byte kind, int id) => (kind, id) switch
            {
                (0x25, FireCrystal) => "fire crystals",
                (_, FireCrystal) => "fire crystal",
                _ => "bronze dagger",
            };
            var messages = new Gordian.Engine.Events.ClientMessageController(new Gordian.Core.Resources.Tables.ClientMessageTables(rm.LoadDatBytesByFileId), _ => null) { NameResolver = Name };
            // The numbers are {item, count, price} (ROM/27/76 177 / 178 / 188 / 189); the gil takes separators.
            Assert.Equal("You buy the 12 fire crystals for 1,080 gil.", messages.FormatTableLine(StockUiAuction.BidBoughtStackMessage, new[] { (int)FireCrystal, 12, 1080 }));
            Assert.Equal("You were unable to buy the 12 fire crystals for 1 gil.", messages.FormatTableLine(StockUiAuction.BidFailedStackMessage, new[] { (int)FireCrystal, 12, 1 }));
            Assert.Equal("You buy the bronze dagger for 150 gil.", messages.FormatTableLine(StockUiAuction.BidBoughtMessage, new[] { (int)BronzeDagger, 1, 150 }));
            Assert.Equal("You were unable to buy the bronze dagger for 150 gil.", messages.FormatTableLine(StockUiAuction.BidFailedMessage, new[] { (int)BronzeDagger, 1, 150 }));

            var h = new Harness();
            h.Menus.SystemMessageNumbers = (id, numbers) => messages.FormatTableLine(id, numbers);
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(8);
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 2);
            list.SelectedButtonId = 2;
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("1080");
            h.Choose(1);
            SpinUntil(() => list.AuctionBidPending);
            h.Server(AuctionCommand.Bid, 0, 1, FireCrystal, 1080);
            Assert.Equal("You buy the 12 fire crystals for 1,080 gil.", h.Notices[^1]);
        }

        [Fact]
        public void PriceSet_TheArrowKeysPassTheFieldAndStepThePrice()
        {
            // #944: Bid on a Fire Crystal stack, Left x3, Up = 1,000, the keys routed as the viewport routes them.
            var h = new Harness();
            var keys = new MenuKeyboard(h.Menus);
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(8); // Crystals
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 2);
            keys.Press(GordianKey.Down, GordianKey.Enter); // the stack row, auc3
            Assert.Equal(StockUiAuction.ItemMenu, h.Menus.Top!.Name);
            keys.Press(GordianKey.Down, GordianKey.Enter); // Bid
            var price = h.Menus.Top!;
            Assert.Equal(StockUiAuctionView.Price, price.AuctionView);
            Assert.True(h.Menus.MacroField.PassesGameKeys);
            Assert.False(h.Menus.MacroField.HandleKey(GordianKey.Left, InputModifiers.None)); // the field leaves the arrows
            Assert.True(h.Menus.MacroField.OpensChatWith("/")); // "/" opens the chat line ("/logout")

            keys.Press(GordianKey.Left, GordianKey.Left, GordianKey.Left, GordianKey.Up);
            Assert.Equal(1000u, StockUiAuction.ParsePrice(h.Menus.MacroField.Text));
            Assert.Equal(3, price.AuctionPriceDigit);
            h.Menus.MacroField.InsertText("5"); // typed digits still go in (the maintainer's choice, 2026-12-10)
            Assert.Equal("10005", h.Menus.MacroField.Text);
            h.Menus.MacroField.HandleKey(GordianKey.Backspace, InputModifiers.None);
            keys.Press(GordianKey.Enter);
            Assert.Equal("Make a bid of 1,000 gil\nfor the fire crystals?", h.Menus.Top!.Message);
        }

        [Fact]
        public void TextField_KeepsTheArrowsAndSlash_UnlessItPassesTheGamesKeys()
        {
            var field = new StockUiTextField();
            Assert.False(field.OwnsKeyboard(chatOpen: false)); // closed
            field.Open("1", 9, (_, _) => { }, verticalMoves: false);
            Assert.True(field.HandleKey(GordianKey.Left, InputModifiers.None)); // Change Name, macro lines: the caret moves
            Assert.False(field.OpensChatWith("/"));
            Assert.True(field.OwnsKeyboard(chatOpen: true)); // keeps the keyboard under an open chat line
            field.Open("1", 9, (_, _) => { }, verticalMoves: false, passGameKeys: true);
            foreach (var arrow in new[] { GordianKey.Up, GordianKey.Down, GordianKey.Left, GordianKey.Right })
            {
                Assert.False(field.HandleKey(arrow, InputModifiers.None));
            }
            Assert.True(field.HandleKey(GordianKey.Backspace, InputModifiers.None));
            Assert.True(field.OpensChatWith("/"));
            Assert.False(field.OpensChatWith("5"));
            Assert.True(field.OwnsKeyboard(chatOpen: false));
            Assert.False(field.OwnsKeyboard(chatOpen: true)); // the chat line opened over Price Set takes the keys
        }

        [Fact]
        public void ItemMenus_ReopenOnTheirLastChoice_AndCancelScrollsTheRowToTheTop()
        {
            // #946: auc3 reopens on Bid after a bid's Price Set; Escape from Price Set goes back to the list; Cancel on auc3
            // puts the chosen row at the list's top.
            var h = new Harness();
            var list = OpenDaggers(h, 14);
            var keys = new MenuKeyboard(h.Menus);

            list.SelectedButtonId = 5; // the fifth item
            keys.Press(GordianKey.Enter);
            Assert.Equal(StockUiAuction.ItemHistoryButton, h.Menus.Top!.SelectedButtonId);
            Assert.True(list.AuctionRowChosen); // under auc3 the list shows no cursor (#948)
            keys.Press(GordianKey.Down, GordianKey.Enter); // Bid
            Assert.Equal(StockUiAuctionView.Price, h.Menus.Top!.AuctionView);
            keys.Press(GordianKey.Escape);
            Assert.Same(list, h.Menus.Top);
            Assert.False(list.AuctionBidConfirm);

            keys.Press(GordianKey.Enter);
            Assert.Equal((StockUiAuction.ItemMenu, StockUiAuction.ItemBidButton), (h.Menus.Top!.Name, h.Menus.Top!.SelectedButtonId));
            keys.Press(GordianKey.Escape);
            Assert.Same(list, h.Menus.Top);
            Assert.Equal((4, 1), (list.FirstRow, list.SelectedButtonId));

            keys.Press(GordianKey.Down);
            Assert.Equal((4, 2), (list.FirstRow, list.SelectedButtonId));
        }

        [Theory]
        [InlineData(12, 8)]
        [InlineData(14, 10)]
        public void ItemMenuCancel_NearTheListsEnd_ScrollsOnlyAsFarAsTheListGoes(int row, int selected)
        {
            // #946: 14 rows, 10 shown: the list scrolls no further than its last page, the chosen row keeps the cursor.
            var h = new Harness();
            var list = OpenDaggers(h, 14);
            var keys = new MenuKeyboard(h.Menus);

            keys.Press(Enumerable.Repeat(GordianKey.Down, row - 1).ToArray());
            Assert.Equal(row, list.FirstRow + list.SelectedButtonId);
            keys.Press(GordianKey.Enter);
            Assert.Equal(StockUiAuction.ItemMenu, h.Menus.Top!.Name);
            keys.Press(GordianKey.Escape);
            Assert.Same(list, h.Menus.Top);
            Assert.Equal((4, selected), (list.FirstRow, list.SelectedButtonId));
        }

        [Fact]
        public void AuctionList_DoesNotWrapAtItsEnds()
        {
            // #946: Up on the first row and Down on the last do nothing.
            var h = new Harness();
            var list = OpenDaggers(h, 14);
            var keys = new MenuKeyboard(h.Menus);

            keys.Press(GordianKey.Up);
            Assert.Equal((0, 1), (list.FirstRow, list.SelectedButtonId));

            keys.Press(Enumerable.Repeat(GordianKey.Down, 13).ToArray());
            Assert.Equal(13, list.FirstRow + list.SelectedButtonId - 1); // the last row
            var last = (list.FirstRow, list.SelectedButtonId);
            keys.Press(GordianKey.Down);
            Assert.Equal(last, (list.FirstRow, list.SelectedButtonId));
        }

        /// <summary>Opens Bid, Weapons, Daggers with <paramref name="count"/> single items listed and waits for the rows.</summary>
        private static StockUiOpenMenu OpenDaggers(Harness h, int count)
        {
            h.Menus.AuctionListRequested = _ =>
            {
                var items = new List<AuctionListItem>();
                for (int i = 0; i < count; i++) items.Add(new AuctionListItem((ushort)(20000 + i), 1, 0));
                return Task.FromResult<IReadOnlyList<AuctionListItem>?>(items);
            };
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(1);
            h.Choose(2); // Daggers
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == count);
            return list;
        }

        [Fact]
        public void SaleMenu_MarksTheChosenListing_WhileItIsOpen()
        {
            var h = new Harness();
            var keys = new MenuKeyboard(h.Menus);
            h.Open();
            h.Server(AuctionCommand.LotCancel, 0, 1, FireCrystal, 2000, quantity: 0);
            h.Choose(StockUiAuction.SalesButton);
            var list = h.Menus.Top!;
            Assert.Equal(StockUiAuction.HelpSelectItem, StockUiAuction.SaleHelp(list.SelectedAuctionRow!.Value.Stat)); // on auction: "Select an item." (#948)
            Assert.Equal(62, StockUiAuction.SaleHelp(AuctionParcelStat.SoldOut));
            Assert.False(list.AuctionRowChosen);
            Assert.False(list.ShowsChosenRow || list.HidesAuctionCursor);
            keys.Press(GordianKey.Enter);
            Assert.True(list.AuctionRowChosen); // the list dims, the listing's name green (#946)
            Assert.True(list.ShowsChosenRow && list.HidesAuctionCursor); // see-through, no cursor or bar (#948)
            keys.Press(GordianKey.Down, GordianKey.Escape);
            Assert.False(list.AuctionRowChosen);
            Assert.False(list.ShowsChosenRow || list.HidesAuctionCursor);
            keys.Press(GordianKey.Enter);
            Assert.Equal(StockUiAuction.SaleCancelButton, h.Menus.Top!.SelectedButtonId); // auc4 remembers too
        }

        [Fact]
        public void Sell_GoesThroughSellCancel_TheFeeAndPlaceQuestions_ThenBackToTheAuctionMenu()
        {
            // Retail on local LSB, 2026-12-08 and 2026-12-10 (#946): Price Set's Confirm gives way to Sell / Cancel (cursor on
            // Cancel); Sell asks the fee; the fee's Yes / No and "Place ... ?" both start on No; only the second Yes lists.
            var h = new Harness();
            h.Open();
            h.Server(AuctionCommand.LotCancel, 0, 1, BronzeDagger, 900); // slot 0 is taken
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            Assert.Equal(StockUiItemListKind.AuctionSell, list.ItemListKind);
            Assert.Equal(StockUiAuction.HelpSelectItem, list.AuctionHelpId); // "Select an item." (#948)
            var hatchet = list.ItemRows.Single(r => r.ItemId == Hatchet);
            var cap = list.ItemRows.Single(r => r.ItemId == BronzeCap);
            Assert.True(hatchet.Greyed && cap.Greyed);

            // A full stack sells as the stack with no question: its stack Price History, then Price Set over it (image-17).
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            h.Menus.Activate();
            var price = h.Menus.Top!;
            Assert.Equal(StockUiAuctionView.Price, price.AuctionView);
            Assert.True(price.AuctionItem.Stack);
            Assert.Equal(352, price.AuctionHelpId);
            var history = price.Parent!;
            Assert.True(history.AuctionForSale);
            SpinUntil(() => history.AuctionHistory.Count == 1);
            Assert.Equal(1800u, history.AuctionHistory[0].Price);
            h.TypePrice("2000");
            Assert.False(h.HasSentAny("askcommit"));
            h.Choose(StockUiAuction.SellConfirmSellButton);
            SpinUntil(() => h.HasSent($"askcommit 1 {FireCrystal} 2000 stack"));
            Assert.Same(list, h.Menus.Top);

            // The fee in a Yes / No window and the log (image-18).
            h.Server(AuctionCommand.AskCommit, -1, 1, FireCrystal, 15, paramStacks: 0, paramWorkIndex: 1);
            Assert.Contains("The total transaction fee for a set of 12 items is 15 gil.", h.Notices);
            SpinUntil(() => h.Menus.Top!.Name == StockUiMenuEntries.MessageYesNoMenu);
            SpinUntil(() => h.Menus.Top!.IsPrompt); // both questions, upright as every prompt (#948, #1023)
            h.Choose(1);
            SpinUntil(() => h.Menus.Top?.Message?.StartsWith("Place", StringComparison.Ordinal) == true);
            Assert.Equal(("Place fire crystals\nup on auction for 2,000 gil?", 2), (h.Menus.Top!.Message, h.Menus.Top!.SelectedButtonId));
            SpinUntil(() => h.Menus.Top!.IsPrompt);
            Assert.False(h.HasSentAny("lotin"));
            h.Choose(1);
            SpinUntil(() => h.HasSent("lotin 1 1 2000 stack"));
            SpinUntil(() => !list.AuctionSaleConfirm);

            // Placed: back to the Auction menu, its cursor still on Sell.
            h.Server(AuctionCommand.LotIn, -1, 1);
            Assert.Contains("Merchandise placed on auction.", h.Notices);
            Assert.Contains("If merchandise remains unsold after 30 weeks (Vana'diel time), it will be returned to your current residence.", h.Notices);
            Assert.Equal((StockUiAuction.MainMenu, StockUiAuction.SellButton), (h.Menus.Top!.Name, h.Menus.Top!.SelectedButtonId));
            Assert.Single(h.Menus.OpenMenus);
        }

        [Fact]
        public void Sell_SellCancelStartsOnCancel_AndTheFeeQuestionEmptiesTheHelpBar()
        {
            // Retail on local LSB, 2026-12-10 (#946, #948): Sell / Cancel over the sell list, the cursor on Cancel, the help
            // bar on 421; the fee's Yes / No starts on No with an empty help bar.
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            h.Menus.Activate();
            h.TypePrice("2000");

            var confirm = h.Menus.Top!;
            Assert.Equal((StockUiAuction.SellConfirmMenu, StockUiAuctionView.SellConfirm, StockUiAuction.SellConfirmCancelButton),
                (confirm.Name, confirm.AuctionView, confirm.SelectedButtonId));
            Assert.Same(list, confirm.Parent);
            Assert.True(list.AuctionRowChosen);
            Assert.Equal((string.Empty, 421), (h.Menus.ItemHelpBarFor(list)!.Value.Title, h.Menus.ItemHelpBarFor(list)!.Value.HelpTextId));

            h.Choose(StockUiAuction.SellConfirmSellButton);
            SpinUntil(() => h.HasSentAny("askcommit"));
            h.Server(AuctionCommand.AskCommit, -1, 1, FireCrystal, 15, paramStacks: 0, paramWorkIndex: 1);
            SpinUntil(() => h.Menus.Top!.Name == StockUiMenuEntries.MessageYesNoMenu);
            Assert.Equal(2, h.Menus.Top!.SelectedButtonId);
            Assert.True(list.AuctionSaleConfirm);
            Assert.Equal((string.Empty, -1), (h.Menus.ItemHelpBarFor(list)!.Value.Title, h.Menus.ItemHelpBarFor(list)!.Value.HelpTextId));
        }

        /// <summary>
        /// Sells the inventory's Fire Crystal stack for 2,000 gil up to the server's fee quote of <paramref name="fee"/> and
        /// waits for the fee's Yes / No; returns the sell list.
        /// </summary>
        private static StockUiOpenMenu QuoteFee(Harness h, uint fee)
        {
            h.Open();
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            h.Menus.Activate();
            h.TypePrice("2000");
            h.Choose(StockUiAuction.SellConfirmSellButton);
            SpinUntil(() => h.HasSentAny("askcommit"));
            h.Server(AuctionCommand.AskCommit, -1, 1, FireCrystal, fee, paramStacks: 0, paramWorkIndex: 1);
            SpinUntil(() => h.Menus.Top!.Name == StockUiMenuEntries.MessageYesNoMenu);
            Assert.True(list.AuctionSaleConfirm);
            return list;
        }

        [Fact]
        public void Sell_NoOnTheFee_ListsNothing()
        {
            var h = new Harness();
            var list = QuoteFee(h, 15);
            h.Choose(2); // No
            SpinUntil(() => !list.AuctionSaleConfirm);
            Assert.False(h.HasSentAny("lotin"));
        }

        [Fact]
        public void Sell_NoOnPlace_ListsNothing()
        {
            var h = new Harness();
            var list = QuoteFee(h, 15);
            h.Choose(1); // the fee: Yes
            SpinUntil(() => h.Menus.Top?.Message?.StartsWith("Place", StringComparison.Ordinal) == true);
            Assert.True(list.AuctionSaleConfirm);
            h.Choose(2); // Place: No
            SpinUntil(() => !list.AuctionSaleConfirm);
            Assert.False(h.HasSentAny("lotin"));
        }

        [Fact]
        public void Sell_FeeAboveTheGil_IsRefused()
        {
            var h = new Harness(); // 5,000 gil
            var list = QuoteFee(h, 6000);
            h.Choose(1); // the fee: Yes
            SpinUntil(() => !list.AuctionSaleConfirm);
            Assert.Contains("You do not have enough gil to pay the transaction fee.", h.Notices);
            Assert.False(h.HasSentAny("lotin"));
        }

        [Fact]
        public void ItemMenu_RememberedBid_GivesWayToPriceHistoryWhenBidIsGreyed()
        {
            var h = new Harness();
            h.Menus.AuctionListRequested = _ => Task.FromResult<IReadOnlyList<AuctionListItem>?>(new[]
            {
                new AuctionListItem(BronzeDagger, 3, 0),
                new AuctionListItem(BronzeCap, 0, 0),
            });
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(1);
            h.Choose(2); // Daggers
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 2);
            int Row(ushort itemId) => list.AuctionRows.ToList().FindIndex(r => r.ItemId == itemId) + 1;

            list.SelectedButtonId = Row(BronzeDagger);
            h.Menus.Activate();
            Assert.True(list.HidesAuctionCursor); // under auc3: no cursor or bar (#948)
            Assert.False(list.ShowsChosenRow); // a category list keeps its look
            h.Choose(StockUiAuction.ItemBidButton); // auc3 remembers Bid
            h.Menus.CloseTop(); // Price Set
            Assert.Same(list, h.Menus.Top);

            list.SelectedButtonId = Row(BronzeCap); // none listed: Bid is greyed
            h.Menus.Activate();
            Assert.Equal((StockUiAuction.ItemMenu, StockUiAuction.ItemHistoryButton), (h.Menus.Top!.Name, h.Menus.Top!.SelectedButtonId));
        }

        [Fact]
        public void Bid_WhilePlacingABid_ConfirmOnTheListDoesNothing()
        {
            // One bid at a time: a second bid would take the first one's answer line.
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(1);
            h.Choose(2); // Daggers
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 1);
            h.Menus.Activate();
            h.Choose(StockUiAuction.ItemBidButton);
            h.TypePrice("150");
            h.Choose(1); // Yes
            SpinUntil(() => list.AuctionBidPending && h.HasSentAny("bid "));

            h.Menus.Activate();
            Assert.Same(list, h.Menus.Top);
            Assert.False(list.AuctionRowChosen);

            h.Server(AuctionCommand.Bid, 0, 1, BronzeDagger, 150);
            Assert.Equal("You buy the bronze dagger for 150 gil.", h.Notices[^1]);
            Assert.False(list.AuctionBidPending);
            h.Menus.Activate();
            Assert.Equal(StockUiAuction.ItemMenu, h.Menus.Top!.Name);
        }

        [Fact]
        public void Sell_CancelOnSellCancel_GoesBackToTheSellList()
        {
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            h.Menus.Activate();
            h.TypePrice("2000");
            h.Choose(StockUiAuction.SellConfirmCancelButton);
            Assert.Same(list, h.Menus.Top);
            Assert.False(list.AuctionRowChosen);
            Assert.False(h.HasSentAny("askcommit"));
        }

        [Fact]
        public void SalePlaced_OneEscapeClosesTheAuctionMenu()
        {
            // #945: after "Place ... ?" Yes retail's first Escape leaves the Auction House's last window.
            var h = new Harness();
            var keys = new MenuKeyboard(h.Menus);
            h.Open();
            keys.Press(GordianKey.Down, GordianKey.Enter); // Sell
            var list = h.Menus.Top!;
            Assert.Equal(StockUiItemListKind.AuctionSell, list.ItemListKind);
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            keys.Press(GordianKey.Enter);
            h.Menus.MacroField.InsertText("2000");
            keys.Press(GordianKey.Enter); // the field keeps the price
            Assert.Equal(StockUiAuction.SellConfirmMenu, h.Menus.Top!.Name);
            keys.Press(GordianKey.Up, GordianKey.Enter); // Sell
            SpinUntil(() => h.HasSentAny("askcommit"));
            h.Server(AuctionCommand.AskCommit, -1, 1, FireCrystal, 15, paramStacks: 0, paramWorkIndex: 1);
            SpinUntil(() => h.Menus.Top!.Name == StockUiMenuEntries.MessageYesNoMenu);
            keys.Press(GordianKey.Up, GordianKey.Enter); // the fee: Yes
            SpinUntil(() => h.Menus.Top?.Message?.StartsWith("Place", StringComparison.Ordinal) == true);
            keys.Press(GordianKey.Up, GordianKey.Enter); // Place: Yes
            SpinUntil(() => h.HasSentAny("lotin"));
            h.Server(AuctionCommand.LotIn, -1, 1);
            Assert.Equal(StockUiAuction.MainMenu, h.Menus.Top!.Name);
            keys.Press(GordianKey.Escape);
            Assert.False(h.Menus.IsOpen);
        }

        [Fact]
        public void Sell_ShortOfAStack_WarnsAndSellsASingle()
        {
            var h = new Harness();
            h.Inventory.SetItem(ContainerId.Inventory, 1, FireCrystal, 5, ItemLockFlag.Normal);
            h.Open();
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == FireCrystal) + 1;
            h.Menus.Activate();
            // In the pink of the client's errors (#947).
            Assert.Contains("You can only place a single item or a set of 12 such items on auction.", h.Errors);
            Assert.False(h.Menus.Top!.AuctionItem.Stack);

            // Cancel closes Price Set and the history opened with it.
            h.Menus.CloseTop();
            SpinUntil(() => ReferenceEquals(h.Menus.Top, list));
        }

        [Fact]
        public void Bid_IsGreyedWhenNoneAreListed()
        {
            var h = new Harness();
            h.Menus.AuctionListRequested = _ => Task.FromResult<IReadOnlyList<AuctionListItem>?>(new[] { new AuctionListItem(BronzeDagger, 0, 0) });
            h.Open();
            h.Choose(StockUiAuction.BidButton);
            h.Choose(1);
            h.Choose(2);
            var list = h.Menus.Top!;
            SpinUntil(() => list.AuctionRows.Count == 1);
            h.Menus.Activate();
            var item = h.Menus.Top!;
            Assert.True(item.IsGreyed(StockUiAuction.ItemBidButton));
            h.Choose(StockUiAuction.ItemBidButton);
            Assert.Same(item, h.Menus.Top);
        }

        [Fact]
        public void MovingAwayFromTheCounter_ClosesTheWindow()
        {
            var h = new Harness();
            h.Open();
            h.Menus.SetAuctionAnchor(new System.Numerics.Vector3(10, 0, 10));
            h.Menus.CheckAuctionDistance(new System.Numerics.Vector3(16, 5, 16));
            Assert.True(h.Menus.IsAuctionOpen);
            h.Menus.CheckAuctionDistance(new System.Numerics.Vector3(18, 0, 18));
            Assert.False(h.Menus.IsAuctionOpen);
            Assert.Empty(h.Menus.OpenMenus);
        }

        [Fact]
        public void ListTones_FollowTheJobAndTheWornGear()
        {
            var character = new StockUiEquipCharacter((byte)JobId.Warrior, 10);
            var worn = new HashSet<ushort> { BronzeCap };
            var cap = new ItemRecord { ItemId = BronzeCap, EquipSlotsMask = 1, JobsMask = 1u << (int)JobId.Warrior, Level = 1 };
            var sword = new ItemRecord { ItemId = 1, EquipSlotsMask = 1, JobsMask = 1u << (int)JobId.Warrior, Level = 5 };
            var high = new ItemRecord { ItemId = 2, EquipSlotsMask = 1, JobsMask = 1u << (int)JobId.Warrior, Level = 50 };
            var mage = new ItemRecord { ItemId = 3, EquipSlotsMask = 1, JobsMask = 1u << (int)JobId.WhiteMage, Level = 1 };
            Assert.Equal(StockUiAuctionTone.Equipped, StockUiAuction.ToneOf(cap, character, worn));
            Assert.Equal(StockUiAuctionTone.Equippable, StockUiAuction.ToneOf(sword, character, worn));
            Assert.Equal(StockUiAuctionTone.Plain, StockUiAuction.ToneOf(high, character, worn));
            Assert.Equal(StockUiAuctionTone.Plain, StockUiAuction.ToneOf(mage, character, worn));
            Assert.Equal(StockUiAuctionTone.Plain, StockUiAuction.ToneOf(Records[FireCrystal], character, worn));
            Assert.Equal(new[] { StockUiAuctionTone.Plain, StockUiAuctionTone.Stack },
                StockUiAuction.ListRows(new[] { new AuctionListItem(FireCrystal, 0, 7) }, id => Records[id], r => StockUiAuction.ToneOf(r, character, worn)).Select(r => r.Tone));
            Assert.Equal(("", "[7]"), (StockUiAuction.ListingsText(0), StockUiAuction.ListingsText(7)));
        }

        [Fact]
        public void HistoryLine_PrintsTheSaleInFull()
        {
            var row = StockUiAuction.HistoryRows(new[] { new AuctionHistoryEntry(10, 1_760_685_476, "Gemini", "Gemini") }, TimeZoneInfo.Utc)[0];
            Assert.Equal("25/10/17", row.Date);
            Assert.Equal("(2025, Oct. 17 7:17:56) Gemini\u2192Gemini [10G]", StockUiAuction.HistoryLine(row, TimeZoneInfo.Utc));
            // The day and month without a leading zero, the price with separators (retail, 2026-12-08 / 12-10, #948).
            var dec = StockUiAuction.HistoryRows(new[] { new AuctionHistoryEntry(1080, 1_765_150_550, "Mogbroker", "Bevel") }, TimeZoneInfo.Utc)[0];
            Assert.Equal("25/12/7", dec.Date);
            Assert.EndsWith("Mogbroker\u2192Bevel [1,080G]", StockUiAuction.HistoryLine(dec, TimeZoneInfo.Utc));
        }

        [Fact]
        public void Notices_FillTheMenuTablesTexts_OrTheirOwn()
        {
            string? Table(int id) => id switch
            {
                StockUiAuction.NoticePartialStack => "Only %d.",
                StockUiAuction.NoticeFee => "Fee %s.",
                StockUiAuction.NoticeStackFee => "Set of %d: %s.",
                StockUiAuction.NoticeBidPrompt => "Bid {param1} on {param0}?",
                StockUiAuction.NoticePlacePrompt => "Place {param0} for {param1}?",
                _ => null,
            };
            Assert.Equal(("Only 12.", "Fee 2.", "Set of 12: 1,400."), (StockUiAuction.PartialStackMessage(12, Table), StockUiAuction.FeeMessage(2, 1, Table), StockUiAuction.FeeMessage(1400, 12, Table)));
            Assert.Equal(("Bid 1,000 on fire crystals?", "Place an ice crystal for 100?"),
                (StockUiAuction.BidPrompt(1000, "fire crystals", Table), StockUiAuction.PlacePrompt(100, "an ice crystal", Table)));
            Assert.Equal("Place an ice crystal\nup on auction for 100 gil?", StockUiAuction.PlacePrompt(100, "an ice crystal"));
            Assert.Equal("You have to pay a transaction fee of 2 gil.", StockUiAuction.FeeMessage(2));
        }

        [Fact]
        public void Sell_GreyedItem_SaysWhy()
        {
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.SellButton);
            var list = h.Menus.Top!;
            list.SelectedButtonId = list.ItemRows.ToList().FindIndex(r => r.ItemId == Hatchet) + 1;
            h.Menus.Activate();
            Assert.Contains("That item cannot be placed on auction.", h.Notices);
        }

        [Fact]
        public void SalesStatus_ListsTheSlots_AndCancelsASale()
        {
            var h = new Harness();
            h.Open();
            h.Choose(StockUiAuction.SalesButton);
            SpinUntil(() => h.HasSent("info"));
            var list = h.Menus.Top!;
            Assert.Equal(StockUiAuctionView.Sales, list.AuctionView);
            Assert.Empty(list.AuctionRows);

            h.Server(AuctionCommand.Info, -1, 1);
            h.Server(AuctionCommand.LotCancel, 0, 1, FireCrystal, 2000, quantity: 0);
            h.Server(AuctionCommand.LotCancel, 1, 1, BronzeDagger, 900);
            Assert.Equal(new[] { (FireCrystal, true, 2000u, (sbyte)0), (BronzeDagger, false, 900u, (sbyte)1) },
                list.AuctionRows.Select(r => (r.ItemId, r.Stack, r.Price, r.SaleSlot)));

            list.SelectedButtonId = 2;
            h.Menus.Activate();
            Assert.Equal(StockUiAuction.SaleMenu, h.Menus.Top!.Name);
            h.Choose(StockUiAuction.SaleCancelButton);
            Assert.Equal(StockUiMenuEntries.MessageYesNoMenu, h.Menus.Top!.Name);
            Assert.True(h.Menus.Top!.IsPrompt); // upright as every prompt (#948, #1023)
            h.Choose(1);
            SpinUntil(() => h.HasSent("lotcancel 1"));
            h.Server(AuctionCommand.LotCancel, 1, 0);
            Assert.Single(list.AuctionRows);
        }

        [Fact]
        public void StopSaleYes_ThenTwoEscapesCloseTheAuctionHouse()
        {
            // #945: retail needs two Escapes from Sales Status after Stop Sale's Yes (local LSB, 2026-12-08).
            var h = new Harness();
            var keys = new MenuKeyboard(h.Menus);
            h.Open();
            h.Server(AuctionCommand.LotCancel, 0, 1, FireCrystal, 2000, quantity: 0);
            h.Choose(StockUiAuction.SalesButton);
            var list = h.Menus.Top!;
            keys.Press(GordianKey.Enter); // auc4
            Assert.Equal(StockUiAuction.SaleMenu, h.Menus.Top!.Name);
            keys.Press(GordianKey.Down, GordianKey.Enter); // Stop Sale question
            Assert.Equal(StockUiMenuEntries.MessageYesNoMenu, h.Menus.Top!.Name);
            keys.Press(GordianKey.Up, GordianKey.Enter); // Yes
            SpinUntil(() => h.HasSent("lotcancel 0"));
            SpinUntil(() => ReferenceEquals(h.Menus.Top, list));
            keys.Press(GordianKey.Escape);
            Assert.Equal(StockUiAuction.MainMenu, h.Menus.Top?.Name);
            keys.Press(GordianKey.Escape);
            Assert.False(h.Menus.IsOpen);
        }

        [Fact]
        public void ResultMessages_FollowXiPackets()
        {
            AuctionResponse R(AuctionCommand c, byte result) => new(c, -1, (sbyte)result, 0, 0, 0, 0, 0, 0, string.Empty);
            Assert.Null(StockUiAuction.ResultMessage(R(AuctionCommand.Open, 1), null));
            Assert.Equal("Please try again in a little while.", StockUiAuction.ResultMessage(R(AuctionCommand.Info, 0xF6), null));
            Assert.Equal(StockUiAuction.SevenItemsMessage, StockUiAuction.ResultMessage(R(AuctionCommand.AskCommit, 0xF3), null));
            Assert.Equal(StockUiAuction.CannotBidMessage, StockUiAuction.ResultMessage(R(AuctionCommand.Bid, 0xE5), null));
            Assert.Equal("Your bid failed.", StockUiAuction.ResultMessage(R(AuctionCommand.Bid, 0xC5), null));
            Assert.Equal(StockUiAuction.CannotRemoveMessage, StockUiAuction.ResultMessage(R(AuctionCommand.LotCancel, 0xE5), null));
            Assert.Equal(StockUiAuction.UnavailableMessage, StockUiAuction.ResultMessage(R(AuctionCommand.Bid, 0xF5), null));
            Assert.Null(StockUiAuction.ResultMessage(R(AuctionCommand.LotCheck, 1), null));
        }

        [Theory]
        [InlineData("1,500 G", 1500u)]
        [InlineData("", 0u)]
        [InlineData("9999999999", 999_999_999u)]
        public void ParsePrice_KeepsDigits(string text, uint price) => Assert.Equal(price, StockUiAuction.ParsePrice(text));

        private static uint Keys(uint cap, params StockUiPriceKey[] keys)
        {
            uint price = 0;
            int digit = 0;
            foreach (var key in keys) (price, digit) = StockUiAuction.StepPrice(price, digit, key, cap);
            return price;
        }

        [Theory]
        [InlineData(StockUiAuctionPriceFor.Bid, 12_355u, 12_355u)]
        [InlineData(StockUiAuctionPriceFor.TradeGil, 12_355u, 12_355u)] // the gil prompt reads "/12,355 G" (#911)
        [InlineData(StockUiAuctionPriceFor.TradeGil, 0u, 0u)]
        [InlineData(StockUiAuctionPriceFor.Sell, 12_355u, StockUiAuction.MaxPrice)]
        public void PriceCap_IsTheGilHeld_ForABidAndATradesGil(StockUiAuctionPriceFor purpose, uint gil, uint cap)
        {
            Assert.Equal(cap, StockUiAuction.PriceCap(purpose, gil));
        }

        [Fact]
        public void StepPrice_FollowsRetailsDigitCursor()
        {
            const StockUiPriceKey L = StockUiPriceKey.Left, U = StockUiPriceKey.Up, D = StockUiPriceKey.Down, R = StockUiPriceKey.Right;
            // The maintainer's round 1 examples: 1000 is Left x3, Up; with 10 gil a second Left gives 10; with 11 gil Left, Up, Up gives 11.
            Assert.Equal(1000u, Keys(StockUiAuction.MaxPrice, L, L, L, U));
            Assert.Equal(10u, Keys(10, L, L));
            Assert.Equal(11u, Keys(11, L, U, U));
            Assert.Equal(1500u, Keys(StockUiAuction.MaxPrice, L, L, L, U, R, U, U, U, U, U));
            Assert.Equal(900u, Keys(StockUiAuction.MaxPrice, L, L, L, U, R, D));
            Assert.Equal(0u, Keys(StockUiAuction.MaxPrice, U, U, R));
            Assert.Equal(StockUiAuction.MaxPrice, Keys(StockUiAuction.MaxPrice, L, L, L, L, L, L, L, L, L));
            Assert.Equal("0000", StockUiAuction.PriceDigitsText(0, 3));
            Assert.Equal("1500", StockUiAuction.PriceDigitsText(1500, 2));
        }

        [Fact]
        public void ZoneChange_ClosesTheWindow()
        {
            var h = new Harness();
            h.Open();
            h.Menus.CloseAuctionHouse();
            Assert.False(h.Menus.IsAuctionOpen);
            Assert.False(h.Inventory.AuctionHouse.IsOpen);
            Assert.Empty(h.Menus.OpenMenus);
        }

        [Fact]
        public void Categories_CoverEveryLeafOnce()
        {
            var leaves = StockUiAuction.AllCategories().Where(c => c.Opens == null).Select(c => (int)c.Category).ToList();
            Assert.Equal(leaves.Count, leaves.Distinct().Count());
            // LandSandBoat's aH numbers 1-65 less 27 (unused).
            Assert.Equal(Enumerable.Range(1, 65).Where(c => c != 27), leaves.OrderBy(c => c));
        }

        /// <summary>The retail menu DAT's Auction House windows (skipped without the install).</summary>
        [Fact]
        public void RetailMenus_AuctionWindowsResolve()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            if (library == null) return;
            var help = rm.GetDMsgTable(DMsgCategory.MenuHelp);
            string Help(int id) => help!.Records[id].PrimaryText;

            Assert.True(library.TryGetMenu(StockUiAuction.MainMenu, out var main));
            Assert.Equal("View all merchandise up for auction.", Help(main.FindButton(StockUiAuction.BidButton)!.HelpTextId));
            Assert.Equal("Place unwanted items on auction.", Help(main.FindButton(StockUiAuction.SellButton)!.HelpTextId));
            Assert.Equal("Check your items currently placed on auction.", Help(main.FindButton(StockUiAuction.SalesButton)!.HelpTextId));
            Assert.True(library.TryGetMenu(StockUiAuction.ItemMenu, out var item));
            Assert.Equal("Place a bid on this merchandise.", Help(item.FindButton(StockUiAuction.ItemBidButton)!.HelpTextId));
            Assert.True(library.TryGetMenu(StockUiAuction.SaleMenu, out var sale));
            Assert.Equal("Remove merchandise from auction.", Help(sale.FindButton(StockUiAuction.SaleCancelButton)!.HelpTextId));
            foreach (var name in new[] { StockUiAuction.ListMenu, StockUiAuction.HistoryMenu, StockUiAuction.PriceMenu, StockUiAuction.YesNoMenu })
            {
                Assert.True(library.TryGetMenu(name, out _), name);
            }
            Assert.Equal("Place this bid?", Help(StockUiAuction.HelpPlaceBid));
            Assert.Equal("Set the reserve price.", Help(StockUiAuction.HelpSetReserve));
            // The Sell / Cancel window (#946): Sell over Cancel, with retail's help lines.
            Assert.True(library.TryGetMenu(StockUiAuction.SellConfirmMenu, out var sellConfirm));
            Assert.Equal("Sell this merchandise?", Help(sellConfirm.FindButton(StockUiAuction.SellConfirmSellButton)!.HelpTextId));
            Assert.Equal("Cancel search.", Help(sellConfirm.FindButton(StockUiAuction.SellConfirmCancelButton)!.HelpTextId));
            Assert.Equal(UiAnchor.BottomLeft, sellConfirm.Frame.Anchor);
            Assert.Equal("Weapons", rm.GetDMsgTable(DMsgCategory.MenuTitles)!.Records[library.Menus["aucweapo"].Frame.TitleTextId].PrimaryText); // #948

            // The menus' notices (ROM/165/73 27-31) through the window's formatters.
            var notices = Gordian.Core.Resources.Tables.MenuNoticeTable.Load(rm.LoadDatBytes)!;
            string? Notice(int id) => notices[id];
            Assert.Equal("You can only place a single item or a set of 12 such items on auction.", StockUiAuction.PartialStackMessage(12, Notice));
            Assert.Equal("You have to pay a transaction fee of 2 gil.", StockUiAuction.FeeMessage(2, 1, Notice));
            Assert.Equal("The total transaction fee for a set of 12 items is 14 gil.", StockUiAuction.FeeMessage(14, 12, Notice));
            Assert.Equal("Make a bid of 1,080 gil\nfor the fire crystals?", StockUiAuction.BidPrompt(1080, "fire crystals", Notice));
            Assert.Equal("Place fire crystals\nup on auction for 2,000 gil?", StockUiAuction.PlacePrompt(2000, "fire crystals", Notice));

            // Every category button exists, and a leaf's help names what it lists.
            foreach (var category in StockUiAuction.AllCategories())
            {
                string menu = new[] { StockUiAuction.CategoryMenu, "aucweapo", "aucammo", "aucarmor", "aucmagic", "aucmater", "aucfood", "aucmeals", "aucitem" }
                    .First(m => StockUiAuction.TryGetCategory(m, category.Button, out var c) && c == category);
                Assert.True(library.TryGetMenu(menu, out var definition), menu);
                Assert.NotNull(definition.FindButton(category.Button));
            }
            Assert.True(library.TryGetMenu("aucweapo", out var weapons));
            Assert.Equal("Daggers, knives, etc.", Help(weapons.FindButton(2)!.HelpTextId));
            Assert.True(library.TryGetMenu("aucitem", out var others));
            Assert.Equal("View miscellaneous items 3 on auction.", Help(others.FindButton(8)!.HelpTextId));
        }
    }
}

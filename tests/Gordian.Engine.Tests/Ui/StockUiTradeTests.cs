// tests/Gordian.Engine.Tests/Ui/StockUiTradeTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The trade windows (#486): player trade (C2S 0x032 / 0x033 / 0x034, S2C 0x021-0x025) and NPC trade (C2S 0x036).</summary>
    public class StockUiTradeTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private const ushort FireCrystal = 4096, Seashell = 1193, BronzeCap = 12448, Signet = 9999, Chestnut = 639, BronzeKnife = 16465;
        private const uint PartnerId = 0x0102_0304, NpcId = 0x0110_0042, MonsterId = 0x0110_0099, SelfId = 0x0101_0101;
        private const ushort PartnerIndex = 0x405, NpcIndex = 0x42;

        private static readonly Dictionary<ushort, ItemRecord> Records = new()
        {
            [FireCrystal] = new ItemRecord { ItemId = FireCrystal, Name = "Fire Crystal", LogName = "fire crystal", StackSize = 12 },
            [Seashell] = new ItemRecord { ItemId = Seashell, Name = "Seashell", LogName = "seashell", StackSize = 12 },
            [BronzeCap] = new ItemRecord { ItemId = BronzeCap, Name = "Bronze Cap", LogName = "bronze cap", EquipSlotsMask = 1 << (int)EquipSlotId.Head, ItemType = 5 },
            [Signet] = new ItemRecord { ItemId = Signet, Name = "Quest Letter", LogName = "quest letter", Flags = StockUiItems.ExclusiveFlag },
            [Chestnut] = new ItemRecord { ItemId = Chestnut, Name = "Ronfaure Chestnut", LogName = "Ronfaure chestnut", StackSize = 12 },
            [BronzeKnife] = new ItemRecord { ItemId = BronzeKnife, Name = "Bronze Knife", LogName = "bronze knife", Flags = 0x0824, EquipSlotsMask = 1 << (int)EquipSlotId.Main, ItemType = 4 },
        };

        private static UiMenuDefinition List(string name, short x, short y, UiAnchor anchor, int count)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= count; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 16, Y = (short)(6 + 16 * (i - 1)), Width = 88, Height = 16,
                    NavUp = (sbyte)(i == 1 ? count : i - 1), NavDown = (sbyte)(i == count ? 1 : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = x, Y = y, Width = 112, Height = (short)(10 + 16 * count), Anchor = anchor }, Buttons = buttons };
        }

        private static UiMenuDefinition ItemList()
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= StockUiItems.ListRows; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 3, Y = (short)(6 + 18 * (i - 1)), Width = 132, Height = 16,
                    NavUp = (sbyte)(i == 1 ? 1 : i - 1), NavDown = (sbyte)(i == StockUiItems.ListRows ? i : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return new UiMenuDefinition { Name = StockUiItems.ListMenu, Frame = new UiMenuFrame { X = 16, Y = 48, Width = 182, Height = 190, HelpTextId = 3 }, Buttons = buttons };
        }

        /// <summary>"trade" / "handover" as the DAT authors them: slots 1-4 over 5-8, OK (9), Cancel (10), the gil field (11).</summary>
        private static UiMenuDefinition TradeFrame(string name)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= 8; i++)
            {
                int c = (i - 1) % 4, r = (i - 1) / 4;
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = (short)(7 + 34 * c), Y = (short)(22 + 34 * r), Width = 32, Height = 32,
                    NavUp = (sbyte)(r == 0 ? 11 : i - 4), NavDown = (sbyte)(r == 1 ? i : i + 4), NavLeft = (sbyte)(c == 0 ? i : i - 1),
                    NavRight = (sbyte)(c == 3 ? (r == 0 ? 9 : 10) : i + 1),
                });
            }
            buttons.Add(new UiMenuButton { ButtonId = 9, X = 143, Y = 22, Width = 34, Height = 34, NavUp = 11, NavDown = 10, NavLeft = 4, NavRight = 9 });
            buttons.Add(new UiMenuButton { ButtonId = 10, X = 143, Y = 56, Width = 34, Height = 34, NavUp = 9, NavDown = 10, NavLeft = 8, NavRight = 10 });
            buttons.Add(new UiMenuButton { ButtonId = 11, X = 76, Y = 7, Width = 84, Height = 16, NavUp = 11, NavDown = 9, NavLeft = 11, NavRight = 11 });
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = 16, Y = 48, Width = 182, Height = 94 }, Buttons = buttons };
        }

        private static UiResourceLibrary Library() => UiResourceLibrary.FromDefinitions(new[]
        {
            List(StockUiMenuEntries.MainMenu, 384, 48, UiAnchor.TopRight, 12),
            List(StockUiCommandMenu.Template, 16, 128, UiAnchor.BottomLeft, 10),
            ItemList(),
            TradeFrame(StockUiTrade.Menu),
            TradeFrame(StockUiTrade.NpcMenu),
            new UiMenuDefinition
            {
                Name = StockUiShop.QuantityMenu,
                Frame = new UiMenuFrame { X = 16, Y = 240, Width = 112, Height = 56, HelpTextId = 268 },
                Buttons = new List<UiMenuButton> { new() { ButtonId = StockUiShop.QuantityField, X = 34, Y = 22, Width = 24, Height = 16, NavUp = 1, NavDown = 1, NavLeft = 1, NavRight = 1 } },
            },
            new UiMenuDefinition { Name = StockUiAuction.PriceMenu, Frame = new UiMenuFrame { X = 130, Y = 240, Width = 366, Height = 56, HelpTextId = 352 } },
            List(StockUiMenuEntries.MessageYesNoMenu, 130, 200, UiAnchor.TopLeft, 2),
        });

        private sealed class Harness
        {
            public readonly InventoryState Inventory = new();
            public readonly StockUiMenuController Menus = new() { Library = Library() };
            public readonly List<string> Notices = new();
            public readonly List<string> Errors = new();

            /// <summary>The pale yellow lines: "Target out of range." and "Select a target to trade with." (#1001).</summary>
            public readonly List<string> Echoes = new();
            public readonly List<(byte Code, string Text)> TableLines = new();
            public readonly List<string> Sent = new();
            public StockUiTradeTarget? Target;

            public readonly Dictionary<uint, StockUiTradeTarget> Known = new()
            {
                [PartnerId] = new StockUiTradeTarget(PartnerId, PartnerIndex, "Cybin", StockUiTradeTargetKind.Player),
                [0x0103_0000] = new StockUiTradeTarget(0x0103_0000, 0x406, "Tarudrake", StockUiTradeTargetKind.Player),
                [NpcId] = new StockUiTradeTarget(NpcId, NpcIndex, "Rycharde", StockUiTradeTargetKind.Npc),
                [MonsterId] = new StockUiTradeTarget(MonsterId, 0x99, "Wild Rabbit", StockUiTradeTargetKind.Other),
                [SelfId] = new StockUiTradeTarget(SelfId, 0x400, "Gordian", StockUiTradeTargetKind.Self),
            };

            /// <summary>The sub-target cursors Trade started (#756): where each started (0 = the cursor's pick) and its Confirm.</summary>
            public readonly List<(uint Start, Action<uint> Confirm)> Picks = new();

            /// <summary>The help bar line each of those cursors got.</summary>
            public readonly List<string> Helps = new();

            /// <summary>Whether the cursor can start (false: no one around it could land on).</summary>
            public bool CursorStarts = true;

            public Harness()
            {
                Menus.Inventory = Inventory;
                Menus.ItemLookup = id => Records.TryGetValue(id, out var r) ? r : null;
                Menus.MenuMessageText = id => id == StockUiTrade.AlreadyPlacedMenuMessage ? "Already placed in trade slot." : null;
                Menus.NoticePosted += Notices.Add;
                Menus.ErrorPosted += Errors.Add;
                Menus.EchoPosted += Echoes.Add;
                Menus.TableLinePosted += (code, text) => TableLines.Add((code, text));
                Menus.TradeTargetOf = id => id is { } serverId ? Known.TryGetValue(serverId, out var t) ? t : null : Target;
                Menus.TradeRequest = (id, index) => Record($"0x032 {id:X8} {index:X}");
                Menus.TradeRespond = (kind, counter) => Record($"0x033 {kind} {counter}");
                Menus.TradeOffer = (count, item, slot, index) => Record($"0x034 {count} {item} {slot} {index}");
                Menus.NpcTrade = (id, index, items) => Record($"0x036 {id:X8} {index:X} {string.Join(" ", items.Select(e => $"{e.Slot}:{e.Count}"))}");
                Menus.TradeSubTarget = (start, help, confirm) =>
                {
                    if (!CursorStarts) return false;
                    Picks.Add((start, confirm));
                    Helps.Add(help);
                    return true;
                };
                Inventory.TradeRequested += Menus.OnTradeRequested;
                Inventory.TradeResultReceived += Menus.OnTradeResult;
                Inventory.TradeChanged += Menus.OnTradeChanged;
                Inventory.SetContainerSizes(ContainerId.Inventory, 30, 30);
                Inventory.SetItem(ContainerId.Inventory, 0, InventoryState.GilItemId, 5000, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 1, FireCrystal, 9, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 2, Seashell, 12, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 3, BronzeCap, 1, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 4, Signet, 1, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 5, Chestnut, 1, ItemLockFlag.Normal);
                Inventory.SetEquip(EquipSlotId.Head, ContainerId.Inventory, 3);
            }

            private Task Record(string packet)
            {
                lock (Sent) Sent.Add(packet);
                return Task.CompletedTask;
            }

            /// <summary>Main menu > Trade with <paramref name="target"/> targeted (the menus closed first: Trade leaves them open).</summary>
            public void MainMenuTrade(StockUiTradeTarget? target)
            {
                Target = target;
                Menus.CloseAll();
                Assert.True(Menus.OpenMainMenu());
                Menus.Top!.SelectedButtonId = 7; // Trade
                Menus.Activate();
            }

            /// <summary>The command menu on <paramref name="kind"/> (yourself or a player) &gt; Trade.</summary>
            public StockUiOpenMenu CommandMenuTrade(StockUiTargetKind kind, uint serverId)
            {
                Assert.True(Menus.OpenCommandMenu(new StockUiTargetContext(kind, serverId, Known[serverId].Name)));
                var menu = Menus.Top!;
                Menus.Top!.SelectedButtonId = menu.CommandRows.ToList().FindIndex(r => r.Entry.Command == StockUiMenuCommand.Trade) + 1;
                Menus.Activate();
                return menu;
            }

            /// <summary>The server opens the trade (S2C 0x022 Start) and the window comes up.</summary>
            public StockUiOpenMenu Open()
            {
                Inventory.SetTradeStatus(TradeResultKind.Start, PartnerId, PartnerIndex);
                var window = Menus.TradeWindow;
                Assert.NotNull(window);
                return window!;
            }

            public static void Select(StockUiOpenMenu list, ushort itemId)
            {
                int index = list.ItemRows.ToList().FindIndex(r => r.ItemId == itemId);
                Assert.True(index >= 0, $"item {itemId} not listed");
                list.FirstRow = 0;
                list.SelectedButtonId = index + 1;
            }

            /// <summary>Confirm on a slot, then on an item, then (for a stack) the count.</summary>
            public void Place(StockUiOpenMenu window, int slot, ushort itemId, uint? count = null)
            {
                window.SelectedButtonId = slot;
                Menus.Activate();
                var list = Menus.Top!;
                Assert.Equal(StockUiItemListKind.Picker, list.ItemListKind);
                Select(list, itemId);
                Menus.Activate();
                if (count is { } n)
                {
                    var prompt = Menus.Top!;
                    Assert.True(prompt.IsQuantity);
                    prompt.Quantity = n;
                    Menus.Activate();
                }
            }

            public async Task AnswerPromptAsync(bool yes)
            {
                await WaitFor(() => Menus.Top?.Name == StockUiMenuEntries.MessageYesNoMenu);
                Menus.Top!.SelectedButtonId = yes ? 1 : 2;
                Menus.Activate();
            }
        }

        private static async Task WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++) await Task.Delay(5);
            Assert.True(condition());
        }

        [Fact]
        public void MainMenuAndCommandMenuTrade_AreWired()
        {
            Assert.True(StockUiMenuEntries.TryGet(StockUiMenuEntries.MainMenu, 7, out var entry));
            Assert.Equal(StockUiMenuCommand.Trade, entry.Command);
            var rows = StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.Player, PartnerId, "Cybin"));
            Assert.Equal(StockUiMenuCommand.Trade, rows.Single(r => r.Label == StockUiCommandMenu.Trade).Entry.Command);
        }

        [Fact]
        public void Trade_OnAMonster_IsRefusedWithTheRetailLine()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[MonsterId]);
            Assert.Equal("You cannot trade with that target.", h.Errors.Last());
            Assert.Empty(h.Sent);
            Assert.Empty(h.Picks);
        }

        [Fact]
        public void Trade_WithNothingTargeted_PicksWhomToTradeWithOnScreen()
        {
            // Retail on local LSB (2026-12-03, #756): the main menu's Trade with no target opens the sub-target cursor.
            var h = new Harness();
            h.MainMenuTrade(null);
            var pick = Assert.Single(h.Picks);
            Assert.Equal(0u, pick.Start); // the cursor's own pick: the nearest player or NPC
            Assert.Equal("Select target to trade with.", h.Helps.Single()); // typed when the help table is not loaded
            Assert.Empty(h.Notices);
            Assert.Empty(h.Sent);
            // No one around for the cursor: the client's "Select a target to trade with."
            h.Menus.CloseAll();
            h.CursorStarts = false;
            h.MainMenuTrade(null);
            Assert.Equal("Select a target to trade with.", h.Echoes.Last());
        }

        [Fact]
        public void Trade_FromYourOwnCommandMenu_StartsTheCursorOnYou()
        {
            // The issue's way (#756): target yourself, Confirm, Trade, then pick the partner with the cursor.
            var h = new Harness();
            h.CommandMenuTrade(StockUiTargetKind.Self, SelfId);
            Assert.Equal(SelfId, Assert.Single(h.Picks).Start);
            Assert.Empty(h.Errors);
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void Trade_CursorConfirmedOnYourself_IsRefused()
        {
            var h = new Harness();
            h.CommandMenuTrade(StockUiTargetKind.Self, SelfId);
            h.Picks.Single().Confirm(SelfId);
            Assert.Equal("You cannot trade with that target.", h.Errors.Last());
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void Trade_CursorConfirmedOnAPlayer_AsksThem_AndKeepsTheMenu()
        {
            var h = new Harness();
            var menu = h.CommandMenuTrade(StockUiTargetKind.Self, SelfId);
            h.Picks.Single().Confirm(PartnerId);
            Assert.Equal(new[] { "0x032 01020304 405" }, h.Sent);
            Assert.Equal("You offer to trade with Cybin.", h.Notices.Last());
            Assert.Same(menu, h.Menus.Top);
        }

        [Fact]
        public async Task Trade_FromYourOwnCommandMenu_OnAnNpc_HandOverCoversTheMenu_AndCancelBringsItBack()
        {
            // Retail (2026-12-03, Ceraule): the hand-over window comes up with the command menu gone, and Cancel on it
            // brings the command menu back.
            var h = new Harness();
            var menu = h.CommandMenuTrade(StockUiTargetKind.Self, SelfId);
            h.Picks.Single().Confirm(NpcId);
            var window = h.Menus.Top!;
            Assert.Equal(StockUiTrade.NpcMenu, window.Name);
            Assert.Equal("Rycharde", window.TradePartner.Name);
            Assert.Same(menu, window.Parent);
            Assert.True(window.OverlapsAuthored(menu)); // the HUD leaves the command menu out while the window is up
            window.SelectedButtonId = StockUiTrade.CancelButton;
            h.Menus.Activate();
            await WaitFor(() => ReferenceEquals(h.Menus.Top, menu));
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void Trade_FromTheMainMenuWithYourselfTargeted_StartsOnYou_AndAnNpcOpensOverTheMainMenu()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[SelfId]);
            var pick = Assert.Single(h.Picks);
            Assert.Equal(SelfId, pick.Start);
            var main = h.Menus.Top!;
            pick.Confirm(NpcId);
            Assert.Equal(StockUiTrade.NpcMenu, h.Menus.Top!.Name);
            Assert.Same(main, h.Menus.Top!.Parent);
        }

        [Fact]
        public void Trade_FromAPlayersCommandMenu_AsksAtOnce_AndKeepsTheMenu()
        {
            // Retail (2026-12-03): no cursor; "You offer to trade with Caliper." with the command menu still up.
            var h = new Harness();
            var menu = h.CommandMenuTrade(StockUiTargetKind.Player, PartnerId);
            Assert.Empty(h.Picks);
            Assert.Equal(new[] { "0x032 01020304 405" }, h.Sent);
            Assert.Equal("You offer to trade with Cybin.", h.Notices.Last());
            Assert.Same(menu, h.Menus.Top);
        }

        [Fact]
        public void CursorHelpLine_ComesFromTheMenuHelpTable()
        {
            var h = new Harness();
            h.Menus.MenuHelpText = id => id == StockUiTrade.HelpSelectTarget ? "Help row 45." : null;
            h.MainMenuTrade(null);
            Assert.Equal("Help row 45.", h.Helps.Single());
        }

        [Fact]
        public void OfferLine_ComesFromTheMenuNoticeTable()
        {
            var h = new Harness();
            h.Menus.MenuNoticeText = id => id == StockUiTrade.OfferToTrade ? "Offer to %s (table)." : null;
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal("Offer to Cybin (table).", h.Notices.Last());
        }

        [Fact]
        public void Trade_OnAPlayer_SendsTheRequest_AndAgainWithdrawsIt()
        {
            // Retail on local LSB (2026-12-03, #756): Trade while your own request is pending sends C2S 0x033 Cancel and
            // nothing else, however long ago it went out; the next Trade asks again.
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(new[] { "0x032 01020304 405" }, h.Sent);
            Assert.Equal("You offer to trade with Cybin.", h.Notices.Last());
            Assert.Equal(StockUiMenuEntries.MainMenu, h.Menus.Top!.Name); // the menu stays (retail, #756)
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(new[] { "0x032 01020304 405", "0x033 Cancel 0" }, h.Sent);
            Assert.Empty(h.Errors);
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal("0x032 01020304 405", h.Sent.Last());
            Assert.Equal(3, h.Sent.Count);
        }

        [Fact]
        public void Trade_OnAnotherPlayerWhileYourRequestIsPending_OnlyWithdrawsIt()
        {
            // LandSandBoat refuses a new request while ours is open (S2C 0x022 ErrYouTrade, both sides "cannot trade at this
            // time"; #756 live test, 4.5 minutes after the first), so the first Trade withdraws it, as retail's does.
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            h.MainMenuTrade(h.Known[0x0103_0000]);
            Assert.Equal(new[] { "0x032 01020304 405", "0x033 Cancel 0" }, h.Sent);
            h.MainMenuTrade(h.Known[0x0103_0000]);
            Assert.Equal("0x032 01030000 406", h.Sent.Last());
        }

        [Fact]
        public void Trade_WithYourselfTargetedWhileYourRequestIsPending_WithdrawsBeforeAnyCursor()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            h.MainMenuTrade(h.Known[SelfId]);
            Assert.Equal("0x033 Cancel 0", h.Sent.Last());
            Assert.Empty(h.Picks);
            h.MainMenuTrade(h.Known[SelfId]);
            Assert.Single(h.Picks);
        }

        [Fact]
        public void AWithdrawalThatFailedToSend_LeavesTheRequestPending()
        {
            // The server still holds it, so the next Trade withdraws again rather than asking (which LSB would refuse).
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            h.Menus.TradeRespond = (_, _) => throw new InvalidOperationException("offline");
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal("Trade failed: offline", h.Notices.Last());
            h.Menus.TradeRespond = (kind, counter) =>
            {
                lock (h.Sent) h.Sent.Add($"0x033 {kind} {counter}");
                return Task.CompletedTask;
            };
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(new[] { "0x032 01020304 405", "0x033 Cancel 0" }, h.Sent);
        }

        [Fact]
        public void Trade_WithTheirRequestWaitingAndYoursPending_AcceptsTheirs()
        {
            // Retail on local LSB (2026-12-03): with ours pending and theirs waiting, Trade sends 0x033 Start for theirs.
            var h = new Harness();
            h.MainMenuTrade(h.Known[0x0103_0000]);
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.MainMenuTrade(null);
            Assert.Equal(new[] { "0x032 01030000 406", "0x033 Start 0" }, h.Sent);
        }

        [Fact]
        public void ARequestThatFailedToSend_IsNotPending()
        {
            var h = new Harness();
            h.Menus.TradeRequest = (_, _) => throw new InvalidOperationException("offline");
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal("Trade failed: offline", h.Notices.Last());
            h.Menus.TradeRequest = (id, index) =>
            {
                lock (h.Sent) h.Sent.Add($"0x032 {id:X8} {index:X}");
                return Task.CompletedTask;
            };
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(new[] { "0x032 01020304 405" }, h.Sent); // asked, not a 0x033 Cancel for a request never sent
        }

        [Fact]
        public void TheServerAnsweringYourRequest_EndsIt()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            // The partner declines: LandSandBoat forwards their C2S 0x033 Cancel as S2C 0x022 Cancel.
            h.Inventory.SetTradeStatus(TradeResultKind.Cancel, PartnerId, PartnerIndex);
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(new[] { "0x032 01020304 405", "0x032 01020304 405" }, h.Sent);
        }

        [Fact]
        public void Trade_CursorConfirmedOnAThirdPlayer_AcceptsTheRequestThatArrivedMeanwhile()
        {
            // Retail on local LSB (2026-12-03): the request arrived while the cursor was up, the cursor was confirmed on a
            // third player, and the client sent 0x033 Start for the waiting request, with no prompt.
            var h = new Harness();
            h.MainMenuTrade(h.Known[SelfId]);
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.Picks.Single().Confirm(0x0103_0000);
            Assert.Equal(new[] { "0x033 Start 0" }, h.Sent);
            Assert.Null(h.Menus.OpenMenus.FirstOrDefault(m => m.Name == StockUiMenuEntries.MessageYesNoMenu));
        }

        [Fact]
        public void Trade_FromAThirdPlayersCommandMenu_AcceptsTheWaitingRequest()
        {
            // Retail on local LSB (2026-12-03): Divider's request waiting, Trade from Caliper's command menu traded with Divider.
            var h = new Harness();
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.CommandMenuTrade(StockUiTargetKind.Player, 0x0103_0000);
            Assert.Equal(new[] { "0x033 Start 0" }, h.Sent);
        }

        [Fact]
        public void IncomingRequest_PostsTheLine_AndTradeAcceptsItWhateverIsTargeted()
        {
            var h = new Harness();
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            Assert.Equal("Cybin wishes to trade with you.", h.Notices.Last());
            h.MainMenuTrade(null); // no target needed (round 1)
            Assert.Equal(new[] { "0x033 Start 0" }, h.Sent);
        }

        [Fact]
        public void Start_OpensTheTradeWindowOverTheMenuTradeCameFrom()
        {
            // The menu stays open after asking, so the partner's accept opens the window over it; it comes back on Cancel.
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            var main = h.Menus.Top!;
            var window = h.Open();
            Assert.Same(main, window.Parent);
            Assert.True(window.OverlapsAuthored(main)); // covered while the trade is open
        }

        [Fact]
        public void Start_WithNoTradeMenuOpen_OpensTheWindowAsTheRoot_ClosingOtherMenus()
        {
            var h = new Harness();
            Assert.True(h.Menus.Open(StockUiItems.ListMenu));
            var window = h.Open();
            Assert.Same(window, h.Menus.OpenMenus.Single());
        }

        [Fact]
        public void Start_OpensTheTradeWindow_WithTheInventoryBeside()
        {
            var h = new Harness();
            var window = h.Open();
            Assert.Same(window, h.Menus.OpenMenus.Single());
            Assert.Equal(StockUiTrade.Menu, window.Name);
            Assert.Equal("Cybin", window.TradePartner.Name);
            Assert.Equal(1, window.SelectedButtonId);
            Assert.Equal(new StockUiItemHelpBar("Items", 5, 30, -1), window.ItemHelpBar); // the inventory's used / total (#912)
            // Worn and Ex items cannot go to a player.
            Assert.True(window.CompanionRows.Single(r => r.ItemId == BronzeCap).Greyed);
            var ex = window.CompanionRows.Single(r => r.ItemId == Signet);
            Assert.True(ex.Greyed);
            Assert.Equal("You cannot trade the quest letter to Cybin.", ex.GreyedReason);
            Assert.False(window.CompanionRows.Single(r => r.ItemId == Seashell).Greyed);
        }

        [Fact]
        public void PlacingAStack_AsksTheCount_SendsTradeSlotOne_AndShowsOnceTheServerTakesIt()
        {
            var h = new Harness();
            var window = h.Open();
            h.Place(window, 1, Seashell, 5);
            Assert.Equal(new[] { "0x034 5 1193 2 1" }, h.Sent);
            Assert.Same(window, h.Menus.Top);
            Assert.Equal(1, window.SelectedButtonId); // the cursor stays on the slot (#913)
            Assert.Null(window.TradeSlots[0]); // not until S2C 0x025
            h.Inventory.SetMyTradeItem(1, Seashell, 5, 2);
            Assert.Equal(new StockUiTradeSlot(Seashell, 5, 2), window.TradeSlots[0]);
            window.SelectedButtonId = 1;
            Assert.Equal(Seashell, window.DescribedItem);
            var placed = window.CompanionRows.Single(r => r.ItemId == Seashell);
            Assert.Equal(StockUiRowPlacedIn.TradeSlot, placed.PlacedIn);
            Assert.Equal("Already placed in trade slot.", placed.GreyedReason);

            // A single item goes in at once.
            h.Place(window, 2, Chestnut);
            Assert.Equal("0x034 1 639 5 2", h.Sent.Last());

            // Confirm on a filled slot takes it back out.
            window.SelectedButtonId = 1;
            h.Menus.Activate();
            Assert.Equal("0x034 0 1193 2 1", h.Sent.Last());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void HelpBar_KeepsItsTitleOverThePickerAndItsPrompts_ItemsWithAPlayer_TradeWithAnNpc(bool npc)
        {
            // Retail on local LSB, 2026-12-07 (#912): "Items 2/80" over a player trade, its picker, the count prompt and the
            // gil prompt; "Trade" (no fraction) over the hand-over window and its prompts. Never "No. of Items".
            var h = new Harness();
            StockUiOpenMenu window;
            if (npc)
            {
                h.MainMenuTrade(h.Known[NpcId]);
                window = h.Menus.TradeWindow!;
            }
            else
            {
                window = h.Open();
            }
            var expected = npc ? ("Trade", (int?)null, (int?)null) : ("Items", 5, 30);
            void AssertBar(StockUiOpenMenu drawn)
            {
                var bar = drawn.ItemHelpBar!.Value;
                Assert.Equal(expected, (bar.Title, bar.Numerator, bar.Denominator));
            }

            AssertBar(window);
            window.SelectedButtonId = 1;
            h.Menus.Activate();
            var list = h.Menus.Top!;
            Assert.Null(window.ItemHelpBar); // the picker draws it
            AssertBar(list);
            Harness.Select(list, Seashell);
            h.Menus.Activate();
            Assert.True(h.Menus.Top!.IsQuantity);
            AssertBar(list);
            h.Menus.CloseTop();
            h.Menus.CloseTop();

            window.SelectedButtonId = StockUiTrade.GilButton;
            h.Menus.Activate();
            Assert.Equal(StockUiAuction.PriceMenu, h.Menus.Top!.Name);
            AssertBar(window);
        }

        [Fact]
        public void PlacingInTheHandOver_KeepsTheCursorOnTheSlot_AndMarksTheRowPlaced()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[NpcId]);
            var window = h.Menus.TradeWindow!;
            h.Place(window, 3, FireCrystal, 1);
            Assert.Equal(3, window.SelectedButtonId);
            Assert.Equal(new StockUiTradeSlot(FireCrystal, 1, 1), window.TradeSlots[2]);
            Assert.Equal(StockUiRowPlacedIn.TradeSlot, window.CompanionRows.Single(r => r.ItemId == FireCrystal).PlacedIn);
            Assert.Equal(StockUiRowPlacedIn.None, window.CompanionRows.Single(r => r.ItemId == Seashell).PlacedIn);
        }

        [Fact]
        public void EachSideKeepsItsSelection_AndOnlyTheSideWithTheCursorIsActive()
        {
            // Retail on local LSB, 2026-12-07 (#913 follow-up): our side and the partner's each keep their last selected
            // slot (slot 1 at first); neither is active while the picker or a prompt has the cursor.
            var h = new Harness();
            var window = h.Open();
            Assert.Equal(StockUiTradeSide.Own, window.TradeActiveSide);
            Assert.Equal((1, 0), (window.TradeOwnSelection, window.TradePartnerSelection));

            window.SelectedButtonId = 7;
            window.SelectedButtonId = StockUiTrade.PartnerSlotBase + 2;
            Assert.Equal(StockUiTradeSide.Partner, window.TradeActiveSide);
            Assert.Equal((7, 2), (window.TradeOwnSelection, window.TradePartnerSelection));

            window.SelectedButtonId = StockUiTrade.GilButton;
            Assert.Equal(StockUiTradeSide.Own, window.TradeActiveSide);
            Assert.Equal((StockUiTrade.GilButton, 2), (window.TradeOwnSelection, window.TradePartnerSelection));
            h.Menus.Activate(); // the gil prompt
            Assert.Equal(StockUiTradeSide.None, window.TradeActiveSide);
            h.Menus.CloseTop();
            Assert.Equal(StockUiTradeSide.Own, window.TradeActiveSide);
        }

        [Fact]
        public void UnderTheCountPrompt_ThePickerAndThePromptHideTheirCursor()
        {
            var h = new Harness();
            var window = h.Open();
            window.SelectedButtonId = 1;
            h.Menus.Activate();
            var list = h.Menus.Top!;
            Assert.False(list.HidesTradeCursor);
            Assert.Equal(StockUiTradeSide.None, window.TradeActiveSide);
            Harness.Select(list, Seashell);
            h.Menus.Activate();
            var prompt = h.Menus.Top!;
            Assert.True(prompt.IsQuantity);
            Assert.True(prompt.HidesTradeCursor);
            Assert.True(list.HidesTradeCursor);
            Assert.False(window.HidesTradeCursor);
        }

        [Theory]
        [InlineData(FireCrystal, 1u, true)]   // one from a stack: "1"
        [InlineData(FireCrystal, 12u, true)]
        [InlineData(BronzeKnife, 1u, false)]  // an item that does not stack: no count
        [InlineData(0x7FFF, 1u, false)]       // not in the item tables
        [InlineData(0x7FFF, 2u, true)]
        public void ShowsCount_OnItemsThatStack_EvenOne(ushort itemId, uint count, bool shows)
        {
            Assert.Equal(shows, StockUiTrade.ShowsCount(new StockUiTradeSlot(itemId, count, 1), id => Records.GetValueOrDefault(id)));
        }

        [Fact]
        public void PartnerOffer_FillsTheirSide_GilFromTradeSlotZero()
        {
            var h = new Harness();
            var window = h.Open();
            h.Inventory.SetPartnerTradeItem(3, FireCrystal, 4, ReadOnlySpan<byte>.Empty, 7);
            h.Inventory.SetPartnerTradeItem(0, StockUiTrade.GilItemId, 1200, ReadOnlySpan<byte>.Empty, 8);
            Assert.Equal(FireCrystal, window.PartnerSlots[2]!.Value.ItemId);
            Assert.Equal(4u, window.PartnerSlots[2]!.Value.Count);
            Assert.Equal(1200u, window.PartnerGil);
            h.Inventory.SetPartnerTradeItem(3, StockUiTrade.GilItemId, 0, ReadOnlySpan<byte>.Empty, 9);
            Assert.Null(window.PartnerSlots[2]);
        }

        /// <summary>
        /// #657: both sides' items show their marks; Aug comes from our item's extra data or the partner's, and only ours
        /// adds Ex (as the check window shows another player's augmented item).
        /// </summary>
        [Fact]
        public void DescribedItemMarks_ReadBothSidesAugments()
        {
            var h = new Harness();
            var augmented = ItemExtDataBuilder.OneAugment();
            h.Inventory.SetItemAttributes(ContainerId.Inventory, 3, BronzeCap, 1, 0, ItemLockFlag.Normal, augmented);
            var window = h.Open();
            h.Inventory.SetMyTradeItem(1, BronzeCap, 1, 3);
            h.Inventory.SetMyTradeItem(2, Signet, 1, 4);
            h.Inventory.SetPartnerTradeItem(3, BronzeCap, 1, augmented, 7);
            h.Inventory.SetPartnerTradeItem(4, BronzeCap, 1, ReadOnlySpan<byte>.Empty, 8);
            window.SelectedButtonId = 1;
            Assert.Equal(StockUiItemMarks.Augmented | StockUiItemMarks.Exclusive, window.DescribedItemMarks);
            window.SelectedButtonId = 2;
            Assert.Equal(StockUiItemMarks.Exclusive, window.DescribedItemMarks);
            window.SelectedButtonId = StockUiTrade.PartnerSlotBase + 2;
            Assert.Equal(BronzeCap, window.DescribedItem);
            Assert.Equal(StockUiItemMarks.Augmented, window.DescribedItemMarks);
            window.SelectedButtonId = StockUiTrade.PartnerSlotBase + 3;
            Assert.Equal(StockUiItemMarks.None, window.DescribedItemMarks);
            // The partner puts a plain cap in the augmented one's place: the marks follow the new offer.
            h.Inventory.SetPartnerTradeItem(3, BronzeCap, 1, ReadOnlySpan<byte>.Empty, 9);
            window.SelectedButtonId = StockUiTrade.PartnerSlotBase + 2;
            Assert.Equal(StockUiItemMarks.None, window.DescribedItemMarks);
        }

        /// <summary>
        /// #798: our augmented equipment is Ex to a player whatever its flags (a Bronze Knife, flags 0x0824, augmented: its
        /// item info window shows Aug, Ex), so the picker greys it as it greys flag-Ex items. A serial number is no augment,
        /// and an NPC takes the knife either way.
        /// </summary>
        [Theory]
        [InlineData(false, true)]  // augment kind 2, sub-kind 3: one standard augment
        [InlineData(true, false)]  // augment kind 2, sub-kind 0x10: a serial number, not Aug
        public void Picker_GreysOurAugmentedEquipment_ToAPlayer(bool serialized, bool greyed)
        {
            var h = new Harness();
            var ext = serialized ? new byte[] { 2, 0x10, 0, 0, 5, 0, 0xF4, 0x01 } : ItemExtDataBuilder.OneAugment();
            h.Inventory.SetItemAttributes(ContainerId.Inventory, 6, BronzeKnife, 1, 0, ItemLockFlag.Normal, ext);
            h.Inventory.SetItem(ContainerId.Inventory, 7, BronzeKnife, 1, ItemLockFlag.Normal);
            var window = h.Open();
            var augmented = window.CompanionRows.Single(r => r.Slot == 6);
            Assert.Equal(greyed, augmented.Greyed);
            Assert.Equal(greyed ? "You cannot trade the bronze knife to Cybin." : null, augmented.GreyedReason);
            Assert.False(window.CompanionRows.Single(r => r.Slot == 7).Greyed);

            h.MainMenuTrade(h.Known[NpcId]);
            Assert.False(h.Menus.TradeWindow!.CompanionRows.Single(r => r.Slot == 6).Greyed);
        }

        [Fact]
        public void Cursor_GoesDownIntoThePartnersSlots_ToDescribeTheirItems()
        {
            var h = new Harness();
            h.Menus.TradeOwnName = () => "Gemini";
            var window = h.Open();
            Assert.Equal("Gemini", window.TradeOwnName);
            h.Inventory.SetPartnerTradeItem(2, FireCrystal, 4, ReadOnlySpan<byte>.Empty, 1);
            // Our bottom row leads down into their top row; their slots have no art of their own and no OK / Cancel.
            var ours = window.Menu.FindButton(6)!;
            Assert.Equal(StockUiTrade.PartnerSlotBase + 1, ours.NavDown);
            Assert.Equal(StockUiTrade.PartnerSlotBase + 3, window.Menu.FindButton(StockUiTrade.CancelButton)!.NavDown);
            // Driven: each of our bottom-row slots and Cancel go down into their top row (round 2, B2), and back up.
            for (int slot = 5; slot <= StockUiTrade.SlotCount; slot++)
            {
                window.SelectedButtonId = slot;
                h.Menus.Move(InputAction.MenuDown);
                Assert.Equal(StockUiTrade.PartnerSlotBase + slot - 5, window.SelectedButtonId);
                h.Menus.Move(InputAction.MenuUp);
                Assert.Equal(slot, window.SelectedButtonId);
            }
            window.SelectedButtonId = StockUiTrade.CancelButton;
            h.Menus.Move(InputAction.MenuDown);
            Assert.Equal(StockUiTrade.PartnerSlotBase + 3, window.SelectedButtonId);
            var theirs = window.Menu.FindButton(StockUiTrade.PartnerSlotBase + 1)!;
            Assert.Equal(6, theirs.NavUp);
            Assert.Equal(StockUiTrade.PartnerY + 22, window.Menu.Frame.Y + theirs.Y);
            Assert.Empty(theirs.Shapes);
            Assert.Null(window.Menu.FindButton(StockUiTrade.PartnerSlotBase + StockUiTrade.SlotCount));
            window.SelectedButtonId = StockUiTrade.PartnerSlotBase + 1;
            Assert.Equal(FireCrystal, window.DescribedItem);
            h.Menus.Activate(); // their slots do nothing on Confirm
            Assert.Same(window, h.Menus.Top);
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void Ok_SendsMakeWithTheTradeCounter_AndAChangeWithdrawsBothOks()
        {
            var h = new Harness();
            var window = h.Open();
            h.Inventory.SetPartnerTradeItem(1, FireCrystal, 2, ReadOnlySpan<byte>.Empty, 3);
            window.SelectedButtonId = StockUiTrade.OkButton;
            h.Menus.Activate();
            Assert.Equal(new[] { "0x033 Make 3" }, h.Sent);
            Assert.True(window.TradeAccepted);
            h.Menus.Activate();
            Assert.Single(h.Sent); // once until the trade changes

            h.Inventory.SetTradeStatus(TradeResultKind.Make, PartnerId, PartnerIndex);
            Assert.True(window.PartnerAccepted);
            h.Inventory.SetPartnerTradeItem(2, Seashell, 1, ReadOnlySpan<byte>.Empty, 4);
            Assert.False(window.PartnerAccepted);
            Assert.False(window.TradeAccepted);
        }

        [Fact]
        public void Results_CloseTheWindowWithTheirLines()
        {
            var h = new Harness();
            h.Open();
            h.Inventory.SetTradeStatus(TradeResultKind.End, PartnerId, PartnerIndex);
            Assert.Null(h.Menus.TradeWindow);
            Assert.Equal("Trade complete.", h.Notices.Last());

            h.Open();
            h.Inventory.SetTradeStatus(TradeResultKind.Cancel, PartnerId, PartnerIndex);
            Assert.Null(h.Menus.TradeWindow);
            // The partner's Cancel prints what the retail client printed for ours (round 1, 2026-10-31).
            Assert.Equal("You cannot trade with Cybin at this time.", h.Errors.Last());

            h.MainMenuTrade(h.Known[PartnerId]);
            h.Inventory.SetTradeStatus(TradeResultKind.ErrYouTrade, PartnerId, PartnerIndex);
            Assert.Equal("You cannot trade with Cybin at this time.", h.Errors.Last());
            // The refused request is no longer pending: asking again sends it.
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(2, h.Sent.Count(p => p.StartsWith("0x032", StringComparison.Ordinal)));
        }

        [Fact]
        public void MovingPastSixYalms_CancelsTheTrade_WithTargetOutOfRange()
        {
            var h = new Harness();
            float distance = 5.9f;
            h.Menus.TradeDistanceTo = id => id == PartnerId ? distance : null;
            var window = h.Open();
            h.Menus.CheckTradeRange();
            Assert.Same(window, h.Menus.TradeWindow);

            // Past 6 yalms: closed, the line, and 0x033 Cancel with no prompt (the server never cancels for it, round 3, B3).
            distance = 6.1f;
            h.Menus.CheckTradeRange();
            h.Menus.CheckTradeRange();
            Assert.Null(h.Menus.TradeWindow);
            Assert.False(h.Menus.IsOpen);
            Assert.Equal("Target out of range.", h.Echoes.Single());
            Assert.Empty(h.Errors);
            Assert.Equal("0x033 Cancel 0", h.Sent.Single());
            // The partner's client cancelled for it too: no second line.
            h.Inventory.SetTradeStatus(TradeResultKind.Cancel, PartnerId, PartnerIndex);
            Assert.Single(h.Echoes);
            Assert.Empty(h.Errors);
        }

        [Fact]
        public void PartnersCancel_WhileOutOfRange_PrintsTargetOutOfRange()
        {
            var h = new Harness();
            h.Menus.TradeDistanceTo = _ => 8f;
            h.Open();
            h.Inventory.SetTradeStatus(TradeResultKind.Cancel, PartnerId, PartnerIndex);
            Assert.Null(h.Menus.TradeWindow);
            Assert.Equal("Target out of range.", h.Echoes.Single());
            Assert.Empty(h.Errors);
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void CancelKey_OnlyMovesTheCursorToCancel_AndAgainDoesNothing()
        {
            // Retail on local LSB (2026-12-03): Escape put the cursor on Cancel; a second Escape left the window open.
            var h = new Harness();
            var window = h.Open();
            h.Menus.CloseTop();
            Assert.Equal(StockUiTrade.CancelButton, window.SelectedButtonId);
            h.Menus.CloseTop();
            Assert.Same(window, h.Menus.TradeWindow);
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void CancelButton_SendsCancelAtOnce_NoPrompt_AndTheMenuComesBack()
        {
            // Retail on local LSB (2026-12-03): 0x033 Cancel straight away, and the command menu back with its cursor on Trade.
            var h = new Harness();
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            var menu = h.CommandMenuTrade(StockUiTargetKind.Player, PartnerId);
            var window = h.Open();
            Assert.Same(menu, window.Parent);
            window.SelectedButtonId = StockUiTrade.CancelButton;
            h.Menus.Activate();
            Assert.Equal(new[] { "0x033 Start 0", "0x033 Cancel 0" }, h.Sent);
            Assert.Null(h.Menus.TradeWindow);
            Assert.Same(menu, h.Menus.Top);
        }

        [Fact]
        public void CommandMenuTargetLost_DuringATrade_KeepsTheWindow_AndClosesTheMenuWithIt()
        {
            // The command menu's target despawning must not close the trade window: nothing would cancel the server's trade.
            var h = new Harness();
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.CommandMenuTrade(StockUiTargetKind.Player, 0x0103_0000);
            var window = h.Open();
            h.Menus.CloseCommandMenu();
            Assert.Same(window, h.Menus.TradeWindow);
            window.SelectedButtonId = StockUiTrade.CancelButton;
            h.Menus.Activate();
            Assert.Equal("0x033 Cancel 0", h.Sent.Last());
            Assert.False(h.Menus.IsOpen); // the stale command menu does not come back
        }

        [Fact]
        public void CursorConfirmedOnAnNpc_WithARequestWaiting_AcceptsTheRequest()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[SelfId]);
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.Picks.Single().Confirm(NpcId);
            Assert.Equal(new[] { "0x033 Start 0" }, h.Sent);
            Assert.Null(h.Menus.OpenMenus.FirstOrDefault(m => m.Name == StockUiTrade.NpcMenu));
        }

        [Fact]
        public async Task CancelButton_AfterTheServerClosedTheWindow_SendsNothing()
        {
            // The server's S2C 0x022 End closes the window on the network thread between the Cancel press reading the top
            // window and the cancel running: no 0x033 Cancel for a trade already over.
            var h = new Harness();
            var window = h.Open();
            h.Inventory.SetTradeStatus(TradeResultKind.End, PartnerId, PartnerIndex);
            await h.Menus.CancelTradeAsync(window);
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void Trade_WithTheRequesterGone_SaysOutOfRange_ForgetsTheRequest_AndTheNextTradeWorks()
        {
            // Retail on local LSB (2026-12-04, PR review): the asker ran off or zoned; Trade printed "Target out of range.",
            // sent nothing and kept the menu, and the next Trade opened the cursor.
            var h = new Harness();
            h.Menus.TradeEntityPresent = id => id != PartnerId;
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.MainMenuTrade(null);
            Assert.Equal("Target out of range.", h.Echoes.Single());
            Assert.Empty(h.Errors);
            Assert.Empty(h.Sent);
            Assert.Equal(0u, h.Inventory.TradeRequesterServerId);
            Assert.Equal(StockUiMenuEntries.MainMenu, h.Menus.Top!.Name);
            Assert.Empty(h.Picks);
            h.Menus.Activate(); // Trade again
            Assert.Single(h.Picks);
            Assert.Empty(h.Sent);
        }

        [Fact]
        public void ZoneChange_ForgetsTheWaitingRequest()
        {
            // Retail on local LSB (2026-12-04, PR review): we zoned with a request waiting; the next Trade opened the cursor.
            var h = new Harness();
            h.Inventory.ReceiveTradeRequest(PartnerId, PartnerIndex);
            h.Menus.CloseTrade();
            Assert.Equal(0u, h.Inventory.TradeRequesterServerId);
            h.MainMenuTrade(null);
            Assert.Single(h.Picks);
            Assert.Empty(h.Sent);
            Assert.Empty(h.Errors);
        }

        [Fact]
        public void TradeLines_TakeTheColourOfTheirTableCode_ElseTheFallbacks()
        {
            // With the table loaded the code its row opens with decides the colour (#1001); a row with none keeps the fallback's.
            var h = new Harness();
            h.Menus.SystemMessageColourCode = id => id == StockUiTrade.OutOfRange ? StandardMessages.BasicSystemCode : null;
            h.Menus.TradeDistanceTo = id => id == NpcId ? 8f : null;
            h.MainMenuTrade(h.Known[NpcId]);
            Assert.Equal(new[] { (StandardMessages.BasicSystemCode, "Target out of range.") }, h.TableLines);
            Assert.Empty(h.Echoes);
            Assert.Empty(h.Errors);

            h.Menus.SystemMessageColourCode = _ => null;
            h.MainMenuTrade(h.Known[NpcId]);
            Assert.Equal(new[] { "Target out of range." }, h.Echoes);
        }

        [Theory]
        [InlineData(5.9f, true)]
        [InlineData(6.0f, false)]
        [InlineData(9.7f, false)]
        public void NpcTrade_SixYalmsOrMore_IsOutOfRange(float distance, bool opens)
        {
            // Retail on local LSB (2026-12-03, Ceraule): the hand-over at 5.9 yalms, "Target out of range." at 6.0 and 9.7,
            // in the pale yellow of the client's lines (#1001).
            var h = new Harness();
            h.Menus.TradeDistanceTo = id => id == NpcId ? distance : null;
            h.MainMenuTrade(h.Known[NpcId]);
            Assert.Equal(opens, h.Menus.Top?.Name == StockUiTrade.NpcMenu);
            Assert.Equal(opens ? Array.Empty<string>() : new[] { "Target out of range." }, h.Echoes);
            Assert.Empty(h.Errors);
        }

        [Fact]
        public void CountAndGilPrompts_StandUnderTheWindows_InThePlaceOfCurrentGilOrTheDescription()
        {
            var h = new Harness();
            var window = h.Open();
            Assert.False(window.HasTradePromptOver);

            // The picker alone keeps "Current Gil"; its count prompt takes its place until the count is confirmed.
            window.SelectedButtonId = 1;
            h.Menus.Activate();
            var list = h.Menus.Top!;
            Assert.False(window.HasTradePromptOver);
            Harness.Select(list, Seashell);
            h.Menus.Activate();
            Assert.True(h.Menus.Top!.IsQuantity);
            Assert.True(window.HasTradePromptOver);
            h.Menus.CloseTop();
            Assert.Same(list, h.Menus.Top);
            Assert.False(window.HasTradePromptOver);
            h.Menus.CloseTop();

            // The gil's Price Set takes the description's place.
            window.SelectedButtonId = StockUiTrade.GilButton;
            h.Menus.Activate();
            Assert.Equal(StockUiAuction.PriceMenu, h.Menus.Top!.Name);
            Assert.True(window.HasTradePromptOver);
            h.Menus.CloseTop();
            Assert.Same(window, h.Menus.Top);
            Assert.False(window.HasTradePromptOver);
        }

        [Fact]
        public void Gil_IsTypedInThePriceWindow_AndGoesOutOnTradeSlotZero()
        {
            var h = new Harness();
            var window = h.Open();
            window.SelectedButtonId = StockUiTrade.GilButton;
            h.Menus.Activate();
            Assert.Equal(StockUiAuction.PriceMenu, h.Menus.Top!.Name);
            Assert.True(h.Menus.MacroField.IsOpen);
            h.Menus.MacroField.InsertText("1500");
            h.Menus.MacroField.Commit();
            Assert.Equal(new[] { "0x034 1500 65535 0 0" }, h.Sent);
            Assert.Same(window, h.Menus.Top);
            h.Inventory.SetMyTradeItem(0, StockUiTrade.GilItemId, 1500, 0);
            Assert.Equal(1500u, window.TradeGil);
        }

        [Fact]
        public void Gil_TheArrowKeysStepTheAmount_CappedAtTheGilHeld()
        {
            // The trade's gil prompt is Price Set (#944): Left x3, Up gives 1,000; Up past the 5,000 gil held stops there.
            var h = new Harness();
            var keys = new MenuKeyboard(h.Menus);
            var window = h.Open();
            window.SelectedButtonId = StockUiTrade.GilButton;
            h.Menus.Activate();
            var price = h.Menus.Top!;
            Assert.Equal(StockUiAuctionPriceFor.TradeGil, price.PriceFor);
            Assert.True(h.Menus.MacroField.PassesGameKeys);

            keys.Press(GordianKey.Left, GordianKey.Left, GordianKey.Left, GordianKey.Up);
            Assert.Equal(1000u, StockUiAuction.ParsePrice(h.Menus.MacroField.Text));
            Assert.Equal(3, price.AuctionPriceDigit);
            keys.Press(GordianKey.Up, GordianKey.Up, GordianKey.Up, GordianKey.Up, GordianKey.Up);
            Assert.Equal(5000u, StockUiAuction.ParsePrice(h.Menus.MacroField.Text));
            Assert.True(h.Menus.MacroField.PassesGameKeys);
            keys.Press(GordianKey.Enter);
            Assert.Equal(new[] { "0x034 5000 65535 0 0" }, h.Sent);
        }

        [Fact]
        public void NpcTrade_OpensTheHandOverWindow_AndOkSendsItemTransferWithTheGilFirst()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[NpcId]);
            var window = h.Menus.TradeWindow!;
            Assert.Equal(StockUiTrade.NpcMenu, window.Name);
            Assert.True(window.IsNpcTrade);
            Assert.Same(h.Menus.OpenMenus[0], window.Parent);
            // Ex items may go to an NPC (quest items).
            Assert.False(window.CompanionRows.Single(r => r.ItemId == Signet).Greyed);

            h.Place(window, 1, Signet);
            h.Place(window, 2, Seashell, 3);
            Assert.Equal(new StockUiTradeSlot(Signet, 1, 4), window.TradeSlots[0]);
            Assert.Equal(new StockUiTradeSlot(Seashell, 3, 2), window.TradeSlots[1]);
            window.SelectedButtonId = StockUiTrade.GilButton;
            h.Menus.Activate();
            h.Menus.MacroField.InsertText("100");
            h.Menus.MacroField.Commit();
            Assert.Equal(100u, window.TradeGil);
            Assert.Empty(h.Sent);

            window.SelectedButtonId = StockUiTrade.OkButton;
            h.Menus.Activate();
            Assert.Equal(new[] { "0x036 01100042 42 0:100 4:1 2:3" }, h.Sent);
            // Every menu closes, the main menu too, so the next Confirm continues the NPC's event (round 3, B3).
            Assert.False(h.Menus.IsOpen);
        }

        [Fact]
        public void NpcTrade_GilIsCappedAtTheGilHeld_AndAnEmptyOkSendsNothing()
        {
            var h = new Harness();
            h.MainMenuTrade(h.Known[NpcId]);
            var window = h.Menus.TradeWindow!;
            window.SelectedButtonId = StockUiTrade.OkButton;
            h.Menus.Activate();
            Assert.Empty(h.Sent);
            window.SelectedButtonId = StockUiTrade.GilButton;
            h.Menus.Activate();
            h.Menus.MacroField.InsertText("999999");
            h.Menus.MacroField.Commit();
            Assert.Equal(5000u, window.TradeGil);
        }

        [Fact]
        public void ZoneChange_ClosesTheWindow()
        {
            var h = new Harness();
            h.Open();
            h.Menus.CloseTrade();
            Assert.Null(h.Menus.TradeWindow);
        }

        [Fact]
        public void ZoneChange_EndsYourPendingRequest()
        {
            // The server drops a request across a zone change, so the next Trade asks again rather than withdrawing.
            var h = new Harness();
            h.MainMenuTrade(h.Known[PartnerId]);
            h.Menus.CloseTrade();
            h.MainMenuTrade(h.Known[PartnerId]);
            Assert.Equal(new[] { "0x032 01020304 405", "0x032 01020304 405" }, h.Sent);
        }

        [Fact]
        public void TradePackets_MatchLandSandBoatsLayout()
        {
            Span<byte> buf = stackalloc byte[64];
            Assert.Equal(12, InventoryPacketBuilders.BuildTradeList(buf, 1, 1500, StockUiTrade.GilItemId, 0, StockUiTrade.GilTradeIndex));
            Assert.Equal(new byte[] { 0xDC, 0x05, 0, 0, 0xFF, 0xFF, 0, 0 }, buf.Slice(4, 8).ToArray());
            var entries = StockUiTrade.NpcEntries(new StockUiTradeSlot?[] { null, new StockUiTradeSlot(Seashell, 3, 2), null, null, null, null, null, null }, 100);
            Assert.Equal(64, InventoryPacketBuilders.BuildItemTransfer(buf, 1, NpcId, NpcIndex, entries));
            Assert.Equal(100u, BitConverter.ToUInt32(buf.Slice(8, 4)));     // ItemNumTbl[0]: the gil
            Assert.Equal(3u, BitConverter.ToUInt32(buf.Slice(12, 4)));      // ItemNumTbl[1]
            Assert.Equal(0, buf[4 + 44]);                                    // PropertyItemIndexTbl[0]: gil is index 0
            Assert.Equal(2, buf[4 + 45]);
            Assert.Equal(NpcIndex, BitConverter.ToUInt16(buf.Slice(4 + 54, 2)));
            Assert.Equal(2, buf[4 + 56]);                                    // ItemNum
        }

        [Fact]
        public void RetailTable_TradeLinesMatchTheFallbacks()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var messages = new Gordian.Engine.Events.ClientMessageController(new Gordian.Core.Resources.Tables.ClientMessageTables(rm.LoadDatBytesByFileId), _ => null);
            foreach (int id in new[] { StockUiTrade.WishesToTrade, StockUiTrade.AlreadyRequested, StockUiTrade.CannotTradeNow, StockUiTrade.CannotTradeTarget,
                StockUiTrade.SelectTarget, StockUiTrade.TradeComplete, StockUiTrade.AlreadyInWindow, StockUiTrade.OutOfRange })
            {
                var lines = messages.FormatTableMessage(id, Array.Empty<int>(), new[] { "Cybin" });
                Assert.NotNull(lines);
                Assert.Equal(StockUiTrade.FallbackText(id, "Cybin"), string.Join(" ", lines!).Trim());
                // The colour with no table matches the code the row opens with (#1001); 138 is not measured, so a notice.
                var fromCode = messages.TableColourCode(id) switch
                {
                    StandardMessages.BasicSystemCode => ChatLogChannel.Echo,
                    StandardMessages.ErrorPinkCode => ChatLogChannel.Error,
                    _ => ChatLogChannel.Notice,
                };
                Assert.Equal(fromCode, StockUiTrade.ChannelOf(id));
            }
        }

        [Fact]
        public void RetailTables_OfferAndCursorHelpLinesMatchTheFallbacks()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var table = Gordian.Core.Resources.Tables.MenuNoticeTable.Load(rm.LoadDatBytes);
            Assert.NotNull(table);
            Assert.Equal(StockUiTrade.OfferFallback("Cybin"), table![StockUiTrade.OfferToTrade].Replace("%s", "Cybin", StringComparison.Ordinal));
            // The cursor's help line (ROM/165/75), typed the same way for when that table is not loaded.
            Assert.True(rm.TryGetString(DMsgCategory.MenuHelp, StockUiTrade.HelpSelectTarget, out var help));
            Assert.Equal(StockUiTrade.SelectTargetHelp, help.Trim());
        }

        [Fact]
        public void RetailMenus_TradeWindowsResolve()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            Assert.NotNull(library);
            foreach (string name in new[] { StockUiTrade.Menu, StockUiTrade.NpcMenu })
            {
                Assert.True(library!.TryGetMenu(name, out var menu));
                Assert.Equal((16, 48, 182, 94), ((int)menu.Frame.X, (int)menu.Frame.Y, (int)menu.Frame.Width, (int)menu.Frame.Height));
                for (int id = 1; id <= StockUiTrade.SlotCount; id++) Assert.Equal((32, 32), ((int)menu.FindButton(id)!.Width, (int)menu.FindButton(id)!.Height));
                Assert.NotNull(menu.FindButton(StockUiTrade.OkButton));
                Assert.NotNull(menu.FindButton(StockUiTrade.CancelButton));
                Assert.Equal((76, 7, 84), ((int)menu.FindButton(StockUiTrade.GilButton)!.X, (int)menu.FindButton(StockUiTrade.GilButton)!.Y, (int)menu.FindButton(StockUiTrade.GilButton)!.Width));
                // OK's lit alternate (kind 3) is what the window draws once OK is pressed.
                Assert.Contains(menu.FindButton(StockUiTrade.OkButton)!.Shapes, s => s.Kind == 3);
            }
            Assert.True(library!.TryGetMenu(StockUiAuction.PriceMenu, out _));
        }
    }
}

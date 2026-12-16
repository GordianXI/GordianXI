// src/Gordian.Engine/Ui/StockUiMenuController.Auction.cs
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Network.Search;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    public sealed partial class StockUiOpenMenu
    {
        /// <summary>What an Auction House list, history or price window shows (#90); <see cref="StockUiAuctionView.None"/> otherwise.</summary>
        public StockUiAuctionView AuctionView { get; init; }

        /// <summary>A list's rows (category items or listings), parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiAuctionRow> AuctionRows { get; internal set; } = Array.Empty<StockUiAuctionRow>();

        /// <summary>A Price History window's sales, parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiAuctionHistoryRow> AuctionHistory { get; internal set; } = Array.Empty<StockUiAuctionHistoryRow>();

        /// <summary>The item a history, an item / sale menu or a price window is about.</summary>
        public StockUiAuctionRow AuctionItem { get; init; }

        /// <summary>The category a list shows (the search server's number); 0 for the Sales Status list.</summary>
        public byte AuctionCategory { get; init; }

        /// <summary>The help bar's title over this window (the category's name over its list).</summary>
        public string? AuctionTitle { get; init; }

        /// <summary>What a Price Set window is for.</summary>
        public StockUiAuctionPriceFor PriceFor { get; init; }

        /// <summary>Whether the window waits for the search server ("Downloading" in retail, the capture at 1:50).</summary>
        public bool AuctionLoading { get; internal set; }

        /// <summary>The help line (ROM/165/75) the help bar shows over a window whose selected button has none; -1 for none.</summary>
        public int AuctionHelpId { get; internal set; } = -1;

        /// <summary>The Price Set cursor's digit (0 = ones; <see cref="StockUiAuction.StepPrice"/>).</summary>
        public int AuctionPriceDigit { get; internal set; }

        /// <summary>A Price History opened for a sale: the Price Set window sits under it and it closes with that window (image-17).</summary>
        public bool AuctionForSale { get; init; }

        /// <summary>
        /// A list giving way to a bid's Yes / No (image-27): only the item's info (at the list's top) and "Current Gil" are drawn
        /// while the question is up.
        /// </summary>
        public bool AuctionBidConfirm { get; internal set; }

        /// <summary>
        /// A category list whose bid waits for the server's answer: the help bar reads <see cref="StockUiAuction.PlacingBidText"/>
        /// (retail on local LSB, 2026-12-08, #947), and Confirm on the list does nothing until the answer.
        /// </summary>
        public bool AuctionBidPending { get; internal set; }

        /// <summary>
        /// The sell list while a sale's fee question or its "Place ... ?" question is up (#946; retail on local LSB, 2026-12-10):
        /// the list stays drawn with the item info under it (at the list's bottom), and the help bar is empty.
        /// </summary>
        public bool AuctionSaleConfirm { get; internal set; }

        /// <summary>The window opened over this list's chosen row (<c>auc3</c> over a category list, <c>auc4</c> over Sales Status, Sell / Cancel over the sell list).</summary>
        internal StockUiOpenMenu? AuctionChoiceMenu { get; set; }

        /// <summary>
        /// Whether a window is open over this list's chosen row: while <c>auc4</c> is up retail dims the Sales Status list and
        /// draws the chosen listing's name green (local LSB, 2026-12-08, #946); over the sell list the Sell / Cancel window keeps
        /// the chosen row in the selected colour (2026-12-10). Under <c>auc3</c> and <c>auc4</c> the list shows no cursor or
        /// highlight bar (retail on local LSB, 2026-12-10, #948). The chosen row is the one under the cursor.
        /// </summary>
        public bool AuctionRowChosen => AuctionChoiceMenu is { Cancelled: false };

        /// <summary>
        /// Whether a category or Sales Status list has <c>auc3</c> / <c>auc4</c> open over its chosen row: retail then draws
        /// neither its highlight bar nor its cursor (local LSB, 2026-12-10, #948).
        /// </summary>
        public bool HidesAuctionCursor => IsAuctionList && AuctionRowChosen;

        /// <summary>
        /// Whether a Sales Status list has a listing chosen for <c>auc4</c>: retail draws the list see-through then, the chosen
        /// name green (2026-12-10, #948).
        /// </summary>
        public bool ShowsChosenRow => AuctionView == StockUiAuctionView.Sales && AuctionRowChosen;

        /// <summary>A category list or the Sales Status list.</summary>
        public bool IsAuctionList => AuctionView is StockUiAuctionView.List or StockUiAuctionView.Sales;

        /// <summary>Any Auction House window (the DAT's <c>auc*</c> menus and the client's lists): they keep their authored places.</summary>
        public bool IsAuctionWindow => AuctionView != StockUiAuctionView.None || Name.StartsWith("auc", StringComparison.OrdinalIgnoreCase);

        /// <summary>The list row under the cursor, if any.</summary>
        public StockUiAuctionRow? SelectedAuctionRow
        {
            get
            {
                int index = EntryIndex(SelectedButtonId);
                return IsAuctionList && index >= 0 && index < AuctionRows.Count ? AuctionRows[index] : null;
            }
        }
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>C2S 0x04E WorkCheck, sent when the Auction House window opens.</summary>
        public Func<Task>? AuctionOpenRequested { get; set; }

        /// <summary>C2S 0x04E Info (the Sales Status window).</summary>
        public Func<Task>? AuctionSalesRequested { get; set; }

        /// <summary>A category's items from the search server; null when it did not answer.</summary>
        public Func<byte, Task<IReadOnlyList<AuctionListItem>?>>? AuctionListRequested { get; set; }

        /// <summary>An item's price history (item, stack) from the search server; null when it did not answer.</summary>
        public Func<ushort, bool, Task<IReadOnlyList<AuctionHistoryEntry>?>>? AuctionHistoryRequested { get; set; }

        /// <summary>C2S 0x04E Bid (item, price, stack, sale slot).</summary>
        public Func<ushort, uint, bool, sbyte, Task>? AuctionBid { get; set; }

        /// <summary>C2S 0x04E AskCommit (inventory slot, item, price, stack).</summary>
        public Func<byte, ushort, uint, bool, Task>? AuctionAskCommit { get; set; }

        /// <summary>C2S 0x04E LotIn (sale slot, inventory slot, price, stack).</summary>
        public Func<sbyte, byte, uint, bool, Task>? AuctionListForSale { get; set; }

        /// <summary>C2S 0x04E LotCancel (sale slot).</summary>
        public Func<sbyte, Task>? AuctionCancelSale { get; set; }

        /// <summary>The session's Auction House cache (the sale slots), or null.</summary>
        public Func<AuctionHouseState?>? AuctionHouse { get; set; }

        /// <summary>
        /// A system message of the client's table (ROM/27/76) with its numbers (a bid's {item, count, price}, #947), as one log
        /// line; null when the table is not loaded.
        /// </summary>
        public Func<int, IReadOnlyList<int>, string?>? SystemMessageNumbers { get; set; }

        private volatile bool _auctionOpen;
        private StockUiOpenMenu? _priceMenu;
        private bool _priceCommitted;
        private string _priceText = string.Empty;
        private (StockUiAuctionRow Item, uint Price, bool Stack)? _pendingSale;
        private System.Numerics.Vector3? _auctionAnchor;

        /// <summary>The bid waiting for its answer, read and written under <c>_sync</c>: the question's Yes sets it on the thread pool, the answer takes it on the network thread.</summary>
        private PendingBid? _pendingBid;

        /// <summary>A bid sent and not yet answered: the item, the price and the category list it was placed from.</summary>
        private readonly record struct PendingBid(StockUiAuctionRow Item, uint Price, StockUiOpenMenu? List);

        /// <summary>Whether the Auction House window is open.</summary>
        public bool IsAuctionOpen => _auctionOpen;

        /// <summary>
        /// How far (yalms, on the ground) the character may move from where the Auction House was opened before its windows
        /// close (the maintainer's round 1 note: retail closes them past about 10 yalms from the counter; PROVISIONAL distance).
        /// </summary>
        public const float AuctionReach = 10f;

        /// <summary>
        /// Where the Auction House was opened from: the counter talked to (or the character's place when no counter was
        /// targeted). Set by the session as S2C 0x04C MOPEN comes in.
        /// </summary>
        public void SetAuctionAnchor(System.Numerics.Vector3? anchor) => _auctionAnchor = anchor;

        /// <summary>How far apart two places are on the ground (yalms; height left out), for the walk-away checks.</summary>
        private static float GroundDistance(System.Numerics.Vector3 a, System.Numerics.Vector3 b)
        {
            float dx = a.X - b.X, dz = a.Z - b.Z;
            return MathF.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>The character moved: past <see cref="AuctionReach"/> from the anchor the Auction House closes.</summary>
        public void CheckAuctionDistance(System.Numerics.Vector3 position)
        {
            if (!_auctionOpen || _auctionAnchor is not { } anchor || GroundDistance(position, anchor) <= AuctionReach) return;
            GordianLog.Info(LogCategories.Auction, "Moved away from the Auction Counter; closing the Auction House.");
            CloseAuctionHouse();
            Changed?.Invoke();
        }

        /// <summary>
        /// The server opened the Auction House (S2C 0x04C MOPEN): <c>auc1</c> opens as the root, closing whatever menus were open,
        /// as the shops do, and C2S WorkCheck goes out.
        /// </summary>
        public void OnAuctionOpened()
        {
            StockUiOpenMenu[] closed;
            StockUiOpenMenu? root;
            lock (_sync)
            {
                closed = _open;
                foreach (var menu in closed) Remember(menu);
                _open = Array.Empty<StockUiOpenMenu>();
                root = Push(StockUiAuction.MainMenu, null, Array.Empty<string>(), null, null);
                _auctionOpen = root != null;
                _pendingSale = null;
                _pendingBid = null;
            }
            foreach (var menu in closed)
            {
                menu.Cancelled = true;
                menu.Prompt?.TrySetResult(false);
                menu.QueryCompleted?.Invoke(255);
            }
            if (root == null) return;
            Changed?.Invoke();
            if (AuctionOpenRequested is { } open) _ = SendAsync(open, "Auction House open");
        }

        /// <summary>A zone change (or the window's last Cancel) ends the Auction House: its windows close.</summary>
        public void CloseAuctionHouse()
        {
            if (!_auctionOpen) return;
            _auctionOpen = false;
            _pendingSale = null;
            lock (_sync) _pendingBid = null;
            _auctionAnchor = null;
            StockUiOpenMenu? root = null;
            foreach (var menu in _open)
            {
                if (menu.Name.Equals(StockUiAuction.MainMenu, StringComparison.OrdinalIgnoreCase)) root = menu;
            }
            if (MacroField.IsOpen && _priceMenu != null) MacroField.Cancel();
            _priceMenu = null;
            if (root != null) CloseMenu(root);
            AuctionHouse?.Invoke()?.Close();
        }

        /// <summary>
        /// An Auction House answer (S2C 0x04C): its message goes to the log (a bid's from the system messages, #947; ROM/165/72
        /// and XiPackets for the rest); a fee quote for the sale being placed asks for the fee; a bid refreshes the open lists,
        /// a listing closes the sell windows back to the Auction menu.
        /// </summary>
        public void OnAuctionResponse(AuctionResponse response)
        {
            bool bidAnswer = response.Command == AuctionCommand.Bid && response.ResultCode != AuctionResultCode.Interim;
            PendingBid? taken = null, answered = null;
            if (bidAnswer)
            {
                // Any final answer ends the pending bid, so no list stays on "Placing bid . . ." (#1002 review). The line is the
                // pending bid's when the answer is for its item; an answer for another item (another list's earlier bid) prints
                // from its own item, price and ParamStacks, which carry the whole line.
                lock (_sync)
                {
                    taken = _pendingBid;
                    _pendingBid = null;
                }
                if (taken is { } pending)
                {
                    if (response.ItemId == 0 || pending.Item.ItemId == response.ItemId) answered = pending;
                    else GordianLog.Info(LogCategories.Auction, $"Bid answer for item {response.ItemId} while item {pending.Item.ItemId} was pending; printed from the answer.");
                }
            }
            string? message = bidAnswer && BidAnswerLine(response, answered) is { } bidLine ? bidLine : StockUiAuction.ResultMessage(response, MenuMessageText);
            if (message is { Length: > 0 })
            {
                foreach (string line in message.Split('\n')) NoticePosted?.Invoke(line);
            }
            if (taken is { } bid)
            {
                if (bid.List != null) bid.List.AuctionBidPending = false;
                Changed?.Invoke();
            }
            if (!_auctionOpen) return;
            switch (response.Command)
            {
                case AuctionCommand.AskCommit:
                    OnFeeQuoted(response);
                    break;
                case AuctionCommand.Bid when response.ResultCode == AuctionResultCode.Success:
                    RefreshAuctionLists();
                    break;
                case AuctionCommand.LotIn when response.ResultCode == AuctionResultCode.Success:
                    CloseSellFlow();
                    break;
                case AuctionCommand.LotIn when response.ResultCode != AuctionResultCode.Interim:
                    // The listing failed: the sell list stays and takes picks again.
                    _pendingSale = null;
                    break;
            }
        }

        /// <summary>
        /// A bid's answer as retail prints it (#947): "You buy the 12 fire crystals for 1,080 gil." / "You were unable to buy the
        /// bronze sword for 150 gil." from the bid we sent (<paramref name="pending"/>; the answer's own item, count and price
        /// when none was pending); null when another line applies (<see cref="StockUiAuction.BidMessage"/>). The answer's <c>ParamStacks</c> is the stack size for a
        /// stack and 1 for a single (LandSandBoat's Bid answer; packet logs on local LSB, 2026-12-08 and 2026-12-10: item 4096
        /// bid as a stack carried 12, item 16535 as a single 1), unlike the AskCommit answer's 0 for a stack.
        /// </summary>
        private string? BidAnswerLine(AuctionResponse response, PendingBid? pending)
        {
            ushort itemId = pending?.Item.ItemId ?? response.ItemId;
            bool stack = pending?.Item.Stack ?? response.ParamStacks > 1;
            uint price = pending?.Price ?? response.Price;
            if (itemId == 0 || StockUiAuction.BidMessage(response.ResultCode, stack) is not { } id) return null;
            var record = StockUiShop.Lookup(ItemLookup, itemId);
            int count = !stack ? 1
                : pending != null ? Math.Max(1, pending.Value.Item.StackSize)
                : (int)response.ParamStacks;
            return SystemMessageNumbers?.Invoke(id, new[] { (int)itemId, count, unchecked((int)price) }) is { Length: > 0 } line
                ? line
                : StockUiAuction.BidLine(id, record, count, price);
        }

        /// <summary>The sale slots changed: open Sales Status lists take the new rows.</summary>
        public void OnAuctionSalesChanged()
        {
            if (!_auctionOpen) return;
            bool changed = false;
            lock (_sync)
            {
                foreach (var menu in _open)
                {
                    if (menu.AuctionView != StockUiAuctionView.Sales) continue;
                    FillAuctionRows(menu, StockUiAuction.SalesRows(AuctionHouse?.Invoke()?.SnapshotSales() ?? Array.Empty<AuctionSale?>(), ItemLookup));
                    menu.AuctionLoading = false;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }

        /// <summary>Confirm on an Auction House window; false when the top window is not one.</summary>
        private bool TryActivateAuction(StockUiOpenMenu top, UiMenuButton? button)
        {
            if (!_auctionOpen) return false;
            if (top.AuctionView == StockUiAuctionView.Price)
            {
                if (MacroField.IsOpen) MacroField.Commit();
                return true;
            }
            if (top.IsAuctionList)
            {
                ActivateAuctionRow(top);
                return true;
            }
            if (top.AuctionView == StockUiAuctionView.SellConfirm)
            {
                // Sell asks the server for the fee; Cancel goes back to the sell list (#946).
                CloseMenu(top);
                if (button?.ButtonId == StockUiAuction.SellConfirmSellButton) AskFee(top.AuctionItem, top.AuctionItem.Price);
                return true;
            }
            if (top.AuctionView == StockUiAuctionView.History)
            {
                // Confirm on a sale prints it in full (image-14).
                int index = top.EntryIndex(top.SelectedButtonId);
                if (index >= 0 && index < top.AuctionHistory.Count) NoticePosted?.Invoke(StockUiAuction.HistoryLine(top.AuctionHistory[index]));
                return true;
            }
            if (button == null) return false;
            if (top.IsGreyed(button.ButtonId)) return true;
            string name = top.Name;
            if (name.Equals(StockUiAuction.MainMenu, StringComparison.OrdinalIgnoreCase))
            {
                switch (button.ButtonId)
                {
                    case StockUiAuction.BidButton:
                        lock (_sync) Push(StockUiAuction.CategoryMenu, top, Array.Empty<string>(), null, null);
                        break;
                    case StockUiAuction.SellButton:
                        OpenAuctionSellList(top);
                        break;
                    case StockUiAuction.SalesButton:
                        OpenSalesStatus(top);
                        break;
                }
                return true;
            }
            if (StockUiAuction.TryGetCategory(name, button.ButtonId, out var category))
            {
                if (category.Opens != null) lock (_sync) Push(category.Opens, top, Array.Empty<string>(), null, null);
                else OpenAuctionList(top, category);
                return true;
            }
            if (name.Equals(StockUiAuction.ItemMenu, StringComparison.OrdinalIgnoreCase))
            {
                switch (button.ButtonId)
                {
                    case StockUiAuction.ItemHistoryButton:
                        OpenPriceHistoryInstead(top);
                        break;
                    case StockUiAuction.ItemBidButton:
                        OpenBidPrice(top);
                        break;
                    default:
                        NoticePosted?.Invoke("Sorting the Auction House list is not available yet.");
                        break;
                }
                return true;
            }
            if (name.Equals(StockUiAuction.SaleMenu, StringComparison.OrdinalIgnoreCase))
            {
                if (button.ButtonId == StockUiAuction.SaleHistoryButton) OpenPriceHistoryInstead(top);
                else AskCancelSale(top, top.AuctionItem);
                return true;
            }
            return false;
        }

        /// <summary>A leaf category: <c>auclist</c> with the category's name as its title, filled when the search server answers.</summary>
        private void OpenAuctionList(StockUiOpenMenu parent, StockUiAuctionCategory category)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiAuction.ListMenu, out var definition)) return;
            // The help bar reads "Bid" and "Select an item." over the list (image-11), the frame's title 121 and help 3.
            var list = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                AuctionView = StockUiAuctionView.List,
                AuctionCategory = category.Category,
                AuctionTitle = StockUiAuction.BidTitle,
                ItemLookup = ItemLookup,
                Inventory = Inventory, // "Current Gil" under a bid's Yes / No
            };
            list.AuctionLoading = true;
            list.AuctionHelpId = StockUiAuction.HelpSelectItem;
            list.SelectedButtonId = 1;
            lock (_sync) PushOpen(list);
            Changed?.Invoke();
            _ = LoadAuctionListAsync(list);
        }

        private async Task LoadAuctionListAsync(StockUiOpenMenu list)
        {
            if (AuctionListRequested is not { } request)
            {
                NoticePosted?.Invoke("The Auction House list is not available in this session.");
                return;
            }
            IReadOnlyList<AuctionListItem>? items = null;
            try
            {
                items = await request(list.AuctionCategory).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Auction, $"Category {list.AuctionCategory} list failed: {ex.Message}");
            }
            var character = Character();
            var worn = WornItemIds();
            lock (_sync)
            {
                list.AuctionLoading = false;
                FillAuctionRows(list, StockUiAuction.ListRows(items ?? Array.Empty<AuctionListItem>(), ItemLookup,
                    record => StockUiAuction.ToneOf(record, character, worn)));
            }
            if (items == null) NoticePosted?.Invoke(StockUiAuction.UnavailableMessage);
            Changed?.Invoke();
        }

        /// <summary>The item ids worn now (a category list draws them green).</summary>
        private HashSet<ushort> WornItemIds()
        {
            var worn = new HashSet<ushort>();
            foreach (EquipSlotId slot in Enum.GetValues<EquipSlotId>())
            {
                if (StockUiItems.EquippedItem(Inventory, slot) is { } item) worn.Add(item.ItemId);
            }
            return worn;
        }

        /// <summary>Puts rows into a list (under the lock), keeping the cursor on a row that exists.</summary>
        private static void FillAuctionRows(StockUiOpenMenu menu, List<StockUiAuctionRow> rows)
        {
            var listRows = new List<StockUiListRow>(rows.Count);
            foreach (var row in rows) listRows.Add(new StockUiListRow(listRows.Count + 1, row.Name, false));
            menu.AuctionRows = rows;
            menu.Rows = listRows;
            ClampRows(menu);
        }

        private static void ClampRows(StockUiOpenMenu menu)
        {
            int maxFirst = Math.Max(0, menu.Rows.Count - menu.VisibleRows);
            if (menu.FirstRow > maxFirst)
            {
                menu.FirstRow = maxFirst;
                menu.ScrollFrom = maxFirst;
            }
            int lastRow = Math.Max(1, Math.Min(menu.VisibleRows, menu.Rows.Count - menu.FirstRow));
            if (menu.SelectedButtonId < 1 || menu.SelectedButtonId > lastRow) menu.SelectedButtonId = Math.Min(Math.Max(1, menu.SelectedButtonId), lastRow);
        }

        /// <summary>
        /// Cancel on <c>auc3</c> back to its list: retail scrolls the chosen row to the top of the list, as far as the list
        /// scrolls (local LSB, 2026-12-08, #946).
        /// </summary>
        private static void ScrollChosenRowToTop(StockUiOpenMenu list)
        {
            int index = list.EntryIndex(list.SelectedButtonId);
            if (index < 0 || index >= list.Rows.Count || list.VisibleRows <= 0) return;
            int first = Math.Clamp(index, 0, Math.Max(0, list.Rows.Count - list.VisibleRows));
            list.FirstRow = first;
            list.ScrollFrom = first;
            list.SelectedButtonId = index - first + 1;
        }

        /// <summary>After a purchase the category lists are asked for again (their counts changed; PROVISIONAL).</summary>
        private void RefreshAuctionLists()
        {
            foreach (var menu in _open)
            {
                if (menu.AuctionView == StockUiAuctionView.List) _ = LoadAuctionListAsync(menu);
            }
        }

        /// <summary>
        /// Confirm on a list row: <c>auc3</c> (Price History, Bid, Sort) over a category list, <c>auc4</c> over a listing. Both
        /// open on their last choice (retail on local LSB, 2026-12-08, #946: Bid after a bid), the cursor the menus remember;
        /// a greyed Bid gives way to the first entry (PROVISIONAL: not captured). While the list's bid waits for the server's answer
        /// (<see cref="StockUiOpenMenu.AuctionBidPending"/>) Confirm does nothing, so one bid is pending at a time.
        /// </summary>
        private void ActivateAuctionRow(StockUiOpenMenu list)
        {
            if (list.AuctionBidPending)
            {
                GordianLog.Debug(LogCategories.Auction, "Confirm on the list refused: its bid is waiting for the server's answer.");
                return;
            }
            if (list.SelectedAuctionRow is not { } row) return;
            var library = _library;
            string name = list.AuctionView == StockUiAuctionView.Sales ? StockUiAuction.SaleMenu : StockUiAuction.ItemMenu;
            if (library == null || !library.TryGetMenu(name, out var definition)) return;
            var menu = new StockUiOpenMenu(definition, list, Array.Empty<string>(), null) { AuctionItem = row };
            // Nothing to buy: Bid is greyed (round 1, N4).
            bool noBid = list.AuctionView == StockUiAuctionView.List && row.Listings == 0;
            if (noBid) menu.SetGreyed(new HashSet<int> { StockUiAuction.ItemBidButton });
            lock (_sync)
            {
                menu.SelectedButtonId = _lastSelection.TryGetValue(name, out int last) && definition.FindButton(last) is { } remembered
                    && IsSelectable(remembered) && !menu.IsGreyed(last) ? last : FirstSelectable(definition);
                list.AuctionChoiceMenu = menu;
                PushOpen(menu);
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Price History from <c>auc3</c> / <c>auc4</c>: the item's menu gives way to it, so Cancel goes back to the list (round
        /// 1, N3: retail returns to the daggers, not to Price History / Bid / Sort).
        /// </summary>
        private void OpenPriceHistoryInstead(StockUiOpenMenu itemMenu)
        {
            var list = itemMenu.Parent;
            var item = itemMenu.AuctionItem;
            CloseMenu(itemMenu);
            OpenPriceHistory(list, item);
        }

        /// <summary>
        /// Bid from <c>auc3</c> (retail on local LSB, 2026-12-10): <c>auc3</c> closes, and while Price Set is up the list gives way
        /// to the item's info at its top, "Current Gil" and Price Set below (<see cref="StockUiOpenMenu.AuctionBidConfirm"/>, as under
        /// the bid's question); Cancel goes back to the list, not to <c>auc3</c>.
        /// </summary>
        private void OpenBidPrice(StockUiOpenMenu itemMenu)
        {
            var list = itemMenu.Parent;
            var item = itemMenu.AuctionItem;
            CloseMenu(itemMenu);
            if (list is not { IsAuctionList: true }) return;
            list.AuctionBidConfirm = true;
            OpenPriceSet(list, item, StockUiAuctionPriceFor.Bid);
            if (Top?.AuctionView != StockUiAuctionView.Price) list.AuctionBidConfirm = false;
        }

        /// <summary>Price History: <c>auchisto</c> with the item's last ten sales (singles or stacks, as the row is).</summary>
        private StockUiOpenMenu? OpenPriceHistory(StockUiOpenMenu? parent, StockUiAuctionRow item, bool forSale = false)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiAuction.HistoryMenu, out var definition)) return null;
            var history = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                AuctionView = StockUiAuctionView.History,
                AuctionItem = item,
                AuctionForSale = forSale,
                ItemLookup = ItemLookup,
            };
            history.AuctionLoading = true;
            history.SelectedButtonId = 1;
            lock (_sync) PushOpen(history);
            Changed?.Invoke();
            _ = LoadHistoryAsync(history);
            return history;
        }

        private async Task LoadHistoryAsync(StockUiOpenMenu history)
        {
            IReadOnlyList<AuctionHistoryEntry>? sales = null;
            if (AuctionHistoryRequested is { } request)
            {
                try
                {
                    sales = await request(history.AuctionItem.ItemId, history.AuctionItem.Stack).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Auction, $"Price history of item {history.AuctionItem.ItemId} failed: {ex.Message}");
                }
            }
            lock (_sync)
            {
                history.AuctionLoading = false;
                var rows = StockUiAuction.HistoryRows(sales ?? Array.Empty<AuctionHistoryEntry>());
                var listRows = new List<StockUiListRow>(rows.Count);
                foreach (var row in rows) listRows.Add(new StockUiListRow(listRows.Count + 1, row.Seller, false));
                history.AuctionHistory = rows;
                history.Rows = listRows;
                ClampRows(history);
            }
            if (sales == null) NoticePosted?.Invoke(StockUiAuction.UnavailableMessage);
            Changed?.Invoke();
        }

        /// <summary>Sell: the inventory in the item list, help 3 "Select an item." (retail on local LSB, 2026-12-08, #948).</summary>
        private void OpenAuctionSellList(StockUiOpenMenu parent)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiItems.ListMenu, out var definition)) return;
            var list = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                ItemListKind = StockUiItemListKind.AuctionSell,
                ItemContainer = ContainerId.Inventory,
                ItemLookup = ItemLookup,
                ItemOwner = this,
            };
            list.AuctionHelpId = StockUiAuction.HelpSelectItem;
            lock (_sync)
            {
                FillItemRows(list);
                list.SelectedButtonId = 1;
                PushOpen(list);
            }
            Changed?.Invoke();
        }

        /// <summary>The Sell list's rows: the inventory, worn and NoAuction items greyed.</summary>
        private List<StockUiItemRow> AuctionSellRows()
        {
            var rows = OrderedRows(ContainerId.Inventory);
            for (int i = 0; i < rows.Count; i++) rows[i] = StockUiAuction.SellRow(rows[i], ItemLookup);
            return rows;
        }

        /// <summary>
        /// Confirm on an item to sell (round 1, N6): a full stack of a stackable item goes on auction as the stack, with no
        /// question; one short of a stack prints "You can only place a single item or a set of 12 such items on auction."
        /// (image-16, ROM/165/73 #27) in the pink of the client's errors (retail on local LSB, 2026-12-08, #947) and sells as a single. The item's Price History (singles or stacks, as it sells) opens with the price
        /// under it (image-17).
        /// </summary>
        private void PickAuctionSale(StockUiOpenMenu list, StockUiItemRow row)
        {
            // One sale at a time: from the fee's question until the LotIn answer, Confirm on another row would open a Price Set
            // the sale's end then closes (#1002 review).
            if (_pendingSale is { } pending)
            {
                GordianLog.Debug(LogCategories.Auction, $"Sell pick of {row.Name} refused: the sale of {pending.Item.Name} is pending.");
                return;
            }
            if (row.Greyed)
            {
                NoticePosted?.Invoke(row.GreyedReason ?? $"{row.Name} cannot be placed on auction.");
                return;
            }
            bool stack = row.StackSize > 1 && row.Count >= row.StackSize;
            if (row.StackSize > 1 && !stack) ErrorPosted?.Invoke(StockUiAuction.PartialStackMessage(row.StackSize, MenuNoticeText));
            var item = new StockUiAuctionRow(row.ItemId, row.Name, stack, row.StackSize, 0, InventorySlot: row.Slot);
            var history = OpenPriceHistory(list, item, forSale: true);
            OpenPriceSet(history ?? list, item, StockUiAuctionPriceFor.Sell);
        }

        /// <summary>
        /// Price Set (<c>moneyctr</c> at 130,240 beside "Current Gil", title 88, help 352 for a bid, a sale and the trade gil alike): the price is typed in the
        /// shared text field (digits), or set with the frame's arrows (<see cref="StockUiAuction.StepPrice"/>: Up / Down change
        /// the digit under the cursor, Left moves it up a digit or reaches "All", Right moves it down or reaches "0"). Confirm
        /// keeps it, Cancel closes the window.
        /// </summary>
        private void OpenPriceSet(StockUiOpenMenu parent, StockUiAuctionRow item, StockUiAuctionPriceFor purpose, uint price = 0)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiAuction.PriceMenu, out var definition)) return;
            var menu = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null)
            {
                AuctionView = StockUiAuctionView.Price,
                AuctionItem = item,
                PriceFor = purpose,
                ItemLookup = ItemLookup,
                MacroField = MacroField,
                Inventory = Inventory,
            };
            // Price Set reads "Specify the price." (the frame's help 352) for a sale (image-17) and a bid alike (retail on local
            // LSB, 2026-12-10, #948; help 58 "Specify your bid." is not what retail shows).
            menu.AuctionHelpId = definition.Frame.HelpTextId;
            if (MacroField.IsOpen) MacroField.Commit();
            lock (_sync)
            {
                PushOpen(menu);
                _priceMenu = menu;
                _priceCommitted = false;
                // The list's item info gives way to the Price Set window at the bottom (as the shop's does to its count box).
                if (ListUnder(menu) is { } list) list.ShowsQuantity = true;
            }
            OpenPriceField(menu, price);
            Changed?.Invoke();
        }

        private void OpenPriceField(StockUiOpenMenu menu, uint price)
        {
            _priceText = price == 0 ? string.Empty : price.ToString(System.Globalization.CultureInfo.InvariantCulture);
            MacroField.Open(_priceText, StockUiAuction.PriceDigits, (text, _) =>
            {
                _priceCommitted = true;
                ConfirmPrice(menu, StockUiAuction.ParsePrice(text));
            }, escapeKeepsText: false, verticalMoves: false, passGameKeys: true); // the arrows step the price, "/" opens the chat line (#944)
        }

        /// <summary>
        /// The Price Set window's input while it is open: Confirm keeps the price, Cancel closes the window, the arrows step it
        /// (<see cref="StockUiAuction.StepPrice"/>, capped at the gil in hand for a bid); typed digits put the cursor back on
        /// the ones; a field the keyboard closed (Escape) closes the window on the next tick. Returns true while the window has
        /// the input.
        /// </summary>
        private bool ProcessAuctionPrice(InputState input)
        {
            if (_auctionOpen && !Array.Exists(_open, m => m.Name.Equals(StockUiAuction.MainMenu, StringComparison.OrdinalIgnoreCase)))
            {
                // Cancel on the Auction window (or any close of it) ends the Auction House; the next MOPEN opens it again.
                _auctionOpen = false;
                _pendingSale = null;
                AuctionHouse?.Invoke()?.Close();
            }
            var menu = _priceMenu;
            if (menu == null) return false;
            if (Array.IndexOf(_open, menu) < 0)
            {
                _priceMenu = null;
                _pendingSale = null;
                if (menu.PriceFor == StockUiAuctionPriceFor.Bid && ListUnder(menu) is { } shown) shown.AuctionBidConfirm = false;
                if (MacroField.IsOpen) MacroField.Cancel();
                if (menu.Parent is { AuctionForSale: true } history && ReferenceEquals(Top, history)) CloseMenu(history);
                return false;
            }
            if (!MacroField.IsOpen)
            {
                if (!_priceCommitted) ClosePriceSet(menu);
                return false;
            }
            if (!ReferenceEquals(Top, menu)) return false;
            if (MacroField.Text != _priceText)
            {
                // Typed digits: the cursor goes back to the ones.
                _priceText = MacroField.Text;
                menu.AuctionPriceDigit = 0;
            }
            StockUiPriceKey? key = input.WasActionTriggered(InputAction.MenuUp) ? StockUiPriceKey.Up
                : input.WasActionTriggered(InputAction.MenuDown) ? StockUiPriceKey.Down
                : input.WasActionTriggered(InputAction.MenuLeft) ? StockUiPriceKey.Left
                : input.WasActionTriggered(InputAction.MenuRight) ? StockUiPriceKey.Right
                : null;
            if (input.WasActionTriggered(InputAction.Confirm)) MacroField.Commit();
            else if (input.WasActionTriggered(InputAction.Cancel)) ClosePriceSet(menu);
            else if (key is { } k)
            {
                var (price, digit) = StockUiAuction.StepPrice(StockUiAuction.ParsePrice(MacroField.Text), menu.AuctionPriceDigit, k,
                    StockUiAuction.PriceCap(menu.PriceFor, Gil));
                menu.AuctionPriceDigit = digit;
                MacroField.Cancel();
                OpenPriceField(menu, price);
                Changed?.Invoke();
            }
            return true;
        }

        /// <summary>Closes Price Set, and with a sale's the Price History opened with it; a bid's list comes back.</summary>
        private void ClosePriceSet(StockUiOpenMenu menu)
        {
            if (MacroField.IsOpen) MacroField.Cancel();
            _priceMenu = null;
            if (ListUnder(menu) is { } list)
            {
                list.ShowsQuantity = false;
                if (menu.PriceFor == StockUiAuctionPriceFor.Bid) list.AuctionBidConfirm = false;
            }
            CloseMenu(menu.Parent is { AuctionForSale: true } history ? history : menu);
        }

        /// <summary>The Auction House list a window was opened over, if any.</summary>
        private static StockUiOpenMenu? ListUnder(StockUiOpenMenu menu)
        {
            for (var at = menu.Parent; at != null; at = at.Parent)
            {
                if (at.IsAuctionList) return at;
            }
            return null;
        }

        /// <summary>
        /// A price was kept: a bid asks "Make a bid of ... ?" (<see cref="ConfirmBid"/>), a sale gives way to the Sell / Cancel
        /// window (<see cref="OpenSellConfirm"/>), a trade's gil goes into the trade.
        /// </summary>
        private void ConfirmPrice(StockUiOpenMenu menu, uint price)
        {
            var item = menu.AuctionItem;
            if (menu.PriceFor == StockUiAuctionPriceFor.TradeGil)
            {
                // A trade window's gil (#486): 0 takes the gil back out.
                var window = menu.Parent;
                ClosePriceSet(menu);
                SetTradeGil(window, price);
                return;
            }
            if (menu.PriceFor == StockUiAuctionPriceFor.DeliveryGil)
            {
                var window = menu.Parent;
                ClosePriceSet(menu);
                if (price > 0) SetDeliveryGil(window, price);
                return;
            }
            if (price == 0)
            {
                // Nothing typed: the field opens again (the server takes 1 to 999,999,999).
                _priceCommitted = false;
                OpenPriceField(menu, 0);
                return;
            }
            if (menu.PriceFor == StockUiAuctionPriceFor.Bid)
            {
                if (Gil < price)
                {
                    _priceCommitted = false;
                    NoticePosted?.Invoke("You do not have enough gil.");
                    OpenPriceField(menu, price);
                    return;
                }
                ConfirmBid(menu, item, price);
                return;
            }
            if (AuctionHouse?.Invoke()?.NextFreeSlot is < 0)
            {
                ClosePriceSet(menu);
                NoticePosted?.Invoke(StockUiAuction.SevenItemsMessage);
                return;
            }
            var sellList = FindSellList();
            ClosePriceSet(menu);
            if (sellList != null) OpenSellConfirm(sellList, item with { Price = price });
            else AskFee(item, price);
        }

        /// <summary>The Auction House sell list, if it is open.</summary>
        private StockUiOpenMenu? FindSellList() => Array.Find(_open, m => m.ItemListKind == StockUiItemListKind.AuctionSell);

        /// <summary>
        /// A sale's price was kept (#946, retail on local LSB, 2026-12-08 and 2026-12-10): Price History and Price Set close, the
        /// sell list stays with the chosen row, and the Sell / Cancel window (<see cref="StockUiAuction.SellConfirmMenu"/>) opens at
        /// the bottom left with the cursor on Cancel; the help bar's title box is empty and its help is the button's (466 "Sell this
        /// merchandise?", 421 "Cancel search."). Without the window the fee is asked at once.
        /// </summary>
        private void OpenSellConfirm(StockUiOpenMenu sellList, StockUiAuctionRow sale)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiAuction.SellConfirmMenu, out var definition))
            {
                GordianLog.Warn(LogCategories.Auction, $"Menu {StockUiAuction.SellConfirmMenu} is missing; asking the fee without the Sell / Cancel window.");
                AskFee(sale, sale.Price);
                return;
            }
            var confirm = new StockUiOpenMenu(definition, sellList, Array.Empty<string>(), null)
            {
                AuctionView = StockUiAuctionView.SellConfirm,
                AuctionItem = sale,
            };
            confirm.SelectedButtonId = StockUiAuction.SellConfirmCancelButton;
            lock (_sync)
            {
                sellList.AuctionChoiceMenu = confirm;
                PushOpen(confirm);
            }
            Changed?.Invoke();
        }

        /// <summary>Sell on the Sell / Cancel window: C2S AskCommit asks the server for the fee (<see cref="OnFeeQuoted"/>).</summary>
        private void AskFee(StockUiAuctionRow item, uint price)
        {
            if (AuctionAskCommit is not { } ask)
            {
                NoticePosted?.Invoke("Selling is not available in this session.");
                return;
            }
            _pendingSale = (item, price, item.Stack);
            GordianLog.Info(LogCategories.Auction, $"Asking the fee of selling {(item.Stack ? "a stack of " : string.Empty)}{item.Name} (slot {item.InventorySlot}) for {price} gil.");
            _ = SendAsync(async () =>
            {
                try
                {
                    await ask(item.InventorySlot, item.ItemId, price, item.Stack).ConfigureAwait(false);
                }
                catch
                {
                    // No answer will come: the sell list must take picks again.
                    _pendingSale = null;
                    throw;
                }
            }, "Auction fee");
        }

        /// <summary>
        /// The fee came (AskCommit): the log shows it (ROM/165/73 #28 / #29) and a Yes / No asks it with the cursor on No (retail
        /// on local LSB, 2026-12-10, #946); Yes asks "Place fire crystals / up on auction for 2,000 gil?" (#31), cursor on No, and
        /// only that Yes sends LotIn. While the two questions are up the sell list is <see cref="StockUiOpenMenu.AuctionSaleConfirm"/>.
        /// The sale stays pending until it ends (No or a refusal on either question, a failed answer, or the LotIn answer), so one
        /// sale goes through at a time.
        /// </summary>
        private void OnFeeQuoted(AuctionResponse response)
        {
            if (_pendingSale is not { } sale) return;
            if (response.ResultCode != AuctionResultCode.Success)
            {
                _pendingSale = null;
                if (_priceMenu is { } failed) ClosePriceSet(failed);
                return;
            }
            string fee = StockUiAuction.FeeMessage(response.Price, sale.Stack ? sale.Item.StackSize : 1, MenuNoticeText);
            NoticePosted?.Invoke(fee);
            var sellList = FindSellList();
            void Asking(bool up)
            {
                if (sellList != null) sellList.AuctionSaleConfirm = up;
                Changed?.Invoke();
            }
            void Ended()
            {
                _pendingSale = null;
                Asking(false);
            }
            Asking(true);
            var feeQuestion = OpenYesNo(fee, defaultYes: false, answer =>
            {
                if (_priceMenu is { } menu) ClosePriceSet(menu);
                if (answer != true)
                {
                    Ended();
                    return;
                }
                sbyte slot = AuctionHouse?.Invoke()?.NextFreeSlot ?? 0;
                string? refused = slot < 0 ? StockUiAuction.SevenItemsMessage
                    : Gil < response.Price ? MenuText(StockUiAuction.MessageNoFeeGil, "You do not have enough gil to pay the transaction fee.")
                    : null;
                if (refused != null)
                {
                    Ended();
                    NoticePosted?.Invoke(refused);
                    return;
                }
                var record = ItemLookup?.Invoke(sale.Item.ItemId);
                string name = sale.Stack ? record != null ? StockUiShop.PluralName(record) : sale.Item.Name
                    : record != null ? StockUiShop.DescribeCount(record, 1) : sale.Item.Name;
                var placeQuestion = OpenYesNo(StockUiAuction.PlacePrompt(sale.Price, name, MenuNoticeText), defaultYes: false, place =>
                {
                    if (place != true || AuctionListForSale is not { } list)
                    {
                        Ended();
                        return;
                    }
                    Asking(false);
                    GordianLog.Info(LogCategories.Auction, $"Placing {sale.Item.Name} (slot {sale.Item.InventorySlot}) on auction in sale slot {slot} for {sale.Price} gil.");
                    _ = SendAsync(async () =>
                    {
                        try
                        {
                            await list(slot, sale.Item.InventorySlot, sale.Price, sale.Stack).ConfigureAwait(false);
                        }
                        catch
                        {
                            // No answer will come: the sell list must take picks again.
                            _pendingSale = null;
                            throw;
                        }
                    }, "Auction listing");
                });
                if (placeQuestion == null) Ended();
            });
            if (feeQuestion == null) Ended();
        }

        /// <summary>
        /// A sale was placed (LotIn): the sale ends, and the sell list and every window over it close, back to the Auction menu with its cursor on
        /// Sell (retail on local LSB, 2026-12-08 and 2026-12-10, #946).
        /// </summary>
        private void CloseSellFlow()
        {
            _pendingSale = null;
            if (_priceMenu is { } price) ClosePriceSet(price);
            if (FindSellList() is { } sellList) CloseMenu(sellList);
        }

        /// <summary>
        /// Sales Status: C2S Info and the listings in <c>auclist</c>, filled as the slot replies come; the help bar reads 3 "Select
        /// an item." on a listing still on auction (<see cref="StockUiAuction.SaleHelp"/>).
        /// </summary>
        private void OpenSalesStatus(StockUiOpenMenu parent)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiAuction.ListMenu, out var definition)) return;
            var list = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                AuctionView = StockUiAuctionView.Sales,
                AuctionTitle = StockUiAuction.AuctionTitle,
                ItemLookup = ItemLookup,
            };
            list.AuctionHelpId = StockUiAuction.HelpSelectItem;
            list.SelectedButtonId = 1;
            lock (_sync)
            {
                FillAuctionRows(list, StockUiAuction.SalesRows(AuctionHouse?.Invoke()?.SnapshotSales() ?? Array.Empty<AuctionSale?>(), ItemLookup));
                PushOpen(list);
            }
            Changed?.Invoke();
            if (AuctionSalesRequested is { } request) _ = SendAsync(request, "Auction sales status");
        }

        /// <summary>Cancel sale: "Remove merchandise from auction?" (ROM/165/72 #58), then LotCancel.</summary>
        private void AskCancelSale(StockUiOpenMenu saleMenu, StockUiAuctionRow sale)
        {
            OpenYesNo(MenuText(StockUiAuction.MessageRemovePrompt, "Remove merchandise from auction?"), defaultYes: false, answer =>
            {
                if (answer != true) return;
                CloseMenu(saleMenu);
                if (AuctionCancelSale is not { } cancel || sale.SaleSlot < 0) return;
                GordianLog.Info(LogCategories.Auction, $"Removing {sale.Name} from auction (sale slot {sale.SaleSlot}).");
                _ = SendAsync(() => cancel(sale.SaleSlot), "Auction cancel");
            });
        }

        /// <summary>
        /// A bid's question (round 2, image-27): Price Set closes, the list stays given way to the item's info and "Current Gil"
        /// (<see cref="StockUiOpenMenu.AuctionBidConfirm"/>, from Price Set on), and the message Yes / No asks "Make a bid of
        /// 110 gil for the fire crystals?" (ROM/165/73 #30) with the cursor on No. Yes sends the bid, and the list is
        /// <see cref="StockUiOpenMenu.AuctionBidPending"/> until the answer; either answer brings the list back.
        /// </summary>
        private void ConfirmBid(StockUiOpenMenu menu, StockUiAuctionRow item, uint price)
        {
            var list = ListUnder(menu);
            if (MacroField.IsOpen) MacroField.Cancel();
            _priceMenu = null;
            if (list != null)
            {
                list.ShowsQuantity = false;
                list.AuctionBidConfirm = true;
            }
            CloseMenu(menu.Parent is { IsAuctionList: false } itemMenu ? itemMenu : menu);
            var record = ItemLookup?.Invoke(item.ItemId);
            string name = (item.Stack ? record?.LogPlural : record?.LogName) is { Length: > 0 } logName ? logName : item.Name;
            var prompt = OpenYesNo(StockUiAuction.BidPrompt(price, name, MenuNoticeText), defaultYes: false, answer =>
            {
                if (list != null) list.AuctionBidConfirm = false;
                Changed?.Invoke();
                if (answer != true) return;
                if (AuctionBid is not { } bid)
                {
                    NoticePosted?.Invoke("Bidding is not available in this session.");
                    return;
                }
                sbyte slot = Math.Max((sbyte)0, AuctionHouse?.Invoke()?.NextFreeSlot ?? 0);
                var sent = new PendingBid(item, price, list);
                lock (_sync) _pendingBid = sent;
                if (list != null) list.AuctionBidPending = true;
                Changed?.Invoke();
                GordianLog.Info(LogCategories.Auction, $"Bidding {price} gil on {(item.Stack ? "a stack of " : string.Empty)}{item.Name} (item {item.ItemId}).");
                _ = SendAsync(async () =>
                {
                    try
                    {
                        await bid(item.ItemId, price, item.Stack, slot).ConfigureAwait(false);
                    }
                    catch
                    {
                        // No answer will come: the help bar must not keep "Placing bid . . .".
                        lock (_sync)
                        {
                            if (_pendingBid == sent) _pendingBid = null;
                        }
                        if (list != null) list.AuctionBidPending = false;
                        Changed?.Invoke();
                        throw;
                    }
                }, "Auction bid");
            });
            if (prompt == null && list != null) list.AuctionBidConfirm = false;
        }
    }
}

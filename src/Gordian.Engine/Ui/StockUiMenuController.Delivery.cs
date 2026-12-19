// src/Gordian.Engine/Ui/StockUiMenuController.Delivery.cs
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    public sealed partial class StockUiOpenMenu
    {
        /// <summary>What a delivery box window (Receive or Send, <see cref="StockUiDelivery"/>) shows; null for other windows.</summary>
        public StockUiDeliveryView? Delivery { get; init; }

        public bool IsDeliveryWindow => Delivery != null;

        /// <summary>Whether a delivery window's cursor is in its lower window (the sender's buttons, the recipient's name).</summary>
        public bool DeliveryPanelActive => IsDeliveryWindow && StockUiDelivery.IsPanelButton(SelectedButtonId);

        /// <summary>Whether a delivery window has the cursor: no picker, prompt or question over it.</summary>
        public bool DeliveryHasCursor => ItemOwner?.Top == this;

        /// <summary>The button drawn selected: a trade side's or a delivery window's last one in the upper window, else the cursor's.</summary>
        public int ShownSelection => IsTradeWindow ? TradeOwnSelection : Delivery is { } delivery ? delivery.GridSelection : SelectedButtonId;

        /// <summary>
        /// Whether the pointer may take the cursor to a button here. In a delivery window it stays in the part the cursor is in, as
        /// the client's two windows keep it: on its way from a slot to Take or Drop it would otherwise pick the slots it passes,
        /// and the button would act on another item. A click on a slot goes back from the sender's buttons to that slot.
        /// </summary>
        internal bool TakesDeliveryPointer(int buttonId, bool click) =>
            Delivery is not { } delivery || StockUiDelivery.IsPanelButton(buttonId) == DeliveryPanelActive
            || (click && !delivery.IsSend && buttonId is >= 1 and <= StockUiDelivery.SlotCount);

        /// <summary>A menu message (ROM/165/72) by id; null when the table is not loaded.</summary>
        public string? MenuMessage(int id) => ItemOwner?.MenuMessageText?.Invoke(id) is { Length: > 0 } text ? text : null;

        /// <summary>The item a delivery window describes: the one in its selected slot, none while Send's cursor is on the name.</summary>
        public DeliverySlot? DescribedDelivery => Delivery is { } delivery && !(delivery.IsSend && DeliveryPanelActive)
            ? delivery.SlotOf(delivery.GridSelection) : null;
    }

    public sealed partial class StockUiMenuController
    {
        private DeliveryBoxCommands? _delivery;
        private StockUiOpenMenu? _deliveryWindow;
        private int _deliveryBusy;
        private (int Slot, uint Gil)? _announcedSale;

        /// <summary>The delivery box's packets; null in a session without them.</summary>
        public DeliveryBoxCommands? DeliveryBoxCommands
        {
            get => _delivery;
            set
            {
                if (ReferenceEquals(_delivery, value)) return;
                if (_delivery is { } old)
                {
                    old.State.Answered -= OnDeliveryAnswered;
                    old.State.Changed -= OnDeliveryChanged;
                    Changed -= CloseDeliveryIfGone;
                }
                _delivery = value;
                if (value == null) return;
                value.State.Answered += OnDeliveryAnswered;
                value.State.Changed += OnDeliveryChanged;
                Changed += CloseDeliveryIfGone;
            }
        }

        /// <summary>
        /// Prints a delivery line: a system message of the client's table (ROM/27/76) and its numbers (the slot from 1, the item,
        /// the count or gil; <see cref="StockUiDelivery"/>), with the word for the box as string 2.
        /// </summary>
        public Action<int, IReadOnlyList<int>>? DeliveryLine { get; set; }

        /// <summary>Whether the character is resting (<c>/heal</c>): the delivery box does not open then.</summary>
        public Func<bool>? Resting { get; set; }

        /// <summary>The steps started that have not finished (tests wait on it).</summary>
        internal Task DeliveryWork { get; private set; } = Task.CompletedTask;

        /// <summary>The open delivery box window, if any.</summary>
        public StockUiOpenMenu? DeliveryWindow => Array.Find(_open, m => m.IsDeliveryWindow);

        /// <summary>Receive or Send on the moogle's menu: asks the server to open the box; its answer opens the window (<see cref="OnDeliveryAnswered"/>).</summary>
        private void RequestDeliveryBox(DeliveryBox box)
        {
            if (_delivery is not { } commands)
            {
                NoticePosted?.Invoke("Delivery Box is not available in this session.");
                return;
            }
            if (Resting?.Invoke() == true)
            {
                // Retail sends the open first and then shows no window, which leaves the box open on the server (local LSB, 2026-12-15).
                ErrorPosted?.Invoke(StockUiDelivery.RestingText);
                return;
            }
            RunDelivery(async () =>
            {
                var answer = await commands.OpenAsync(box).ConfigureAwait(false);
                if (answer is not { Succeeded: true }) PostDeliveryError(answer);
            });
        }

        /// <summary>
        /// The server opened a box: its answer to Receive or Send, or a delivery NPC's doing (LandSandBoat's
        /// <c>player:openSendBox()</c> sends the same S2C 0x04B DeliOpen with nothing asked; retail opens Send from it, local LSB,
        /// 2026-12-15, Lanqueron in Southern San d'Oria). Comes on the network thread.
        /// </summary>
        private void OnDeliveryAnswered(DeliveryResponse response)
        {
            if (!response.Succeeded || _delivery is not { } commands) return;
            DeliveryBox box = response.Command switch
            {
                DeliveryCommand.PostOpen => DeliveryBox.Incoming,
                DeliveryCommand.DeliOpen => DeliveryBox.Outgoing,
                _ => DeliveryBox.None,
            };
            if (box == DeliveryBox.None) return;
            if (OpenDeliveryWindow(box) is { } window) Track(() => LoadDeliveryAsync(commands, window));
            else Track(commands.CloseAsync); // no window (no menu DAT): the server must not keep the box open
        }

        private StockUiOpenMenu? OpenDeliveryWindow(DeliveryBox box)
        {
            var library = _library;
            bool send = box == DeliveryBox.Outgoing;
            if (library == null || !library.TryGetMenu(send ? StockUiDelivery.SendWindow : StockUiDelivery.ReceiveWindow, out var upper)
                || !library.TryGetMenu(send ? StockUiDelivery.SendPanel : StockUiDelivery.ReceivePanel, out var lower))
            {
                GordianLog.Warn(LogCategories.Ui, "The delivery box's windows are not available.");
                return null;
            }
            // A box the server opens over another closes that one without a PostalClose: the server has already switched.
            Volatile.Write(ref _deliveryWindow, null);
            if (DeliveryWindow is { } other) CloseMenu(other);
            // Over the moogle's Receive / Send, which comes back afterwards; from an NPC it stands alone.
            var over = Top is { } top && top.Name.Equals(StockUiDelivery.Menu, StringComparison.OrdinalIgnoreCase) ? top : null;
            if (over == null) CloseAll();
            var window = new StockUiOpenMenu(StockUiDelivery.Merge(upper, lower), over, Array.Empty<string>(), null)
            {
                Delivery = new StockUiDeliveryView(box),
                Inventory = Inventory,
                ItemLookup = ItemLookup,
                ItemOwner = this,
            };
            window.SelectedButtonId = send ? StockUiDelivery.NameButton : 1;
            lock (_sync)
            {
                _announcedSale = null;
                RefreshDelivery(window);
                PushOpen(window);
            }
            Volatile.Write(ref _deliveryWindow, window);
            GordianLog.Info(LogCategories.Delivery, $"Delivery box opened: {(send ? "Send" : "Receive")}.");
            Changed?.Invoke();
            return window;
        }

        /// <summary>What retail does as a box opens (<see cref="StockUiDelivery"/>): its slots, the count, then each item waiting.</summary>
        private async Task LoadDeliveryAsync(DeliveryBoxCommands commands, StockUiOpenMenu window)
        {
            var box = window.Delivery!.Box;
            await commands.RefreshAsync(box).ConfigureAwait(false);
            if (!IsDeliveryOpen(window)) return;
            var check = await commands.CheckAsync(box).ConfigureAwait(false);
            if (box == DeliveryBox.Incoming)
            {
                int waiting = check?.ResParam2 ?? 0;
                for (int slot = 0; slot < StockUiDelivery.SlotCount && waiting > 0; slot++)
                {
                    if (!IsDeliveryOpen(window)) return;
                    if (commands.State.GetSlot(box, slot) is { ItemId: not 0 }) continue;
                    if (await commands.ReceiveAsync(slot).ConfigureAwait(false) is not { Succeeded: true }) return;
                    waiting--;
                }
                return;
            }
            for (int delivered = check?.ResParam3 ?? 0; delivered > 0; delivered--)
            {
                if (!IsDeliveryOpen(window)) return;
                if (await commands.ConfirmDeliveredAsync().ConfigureAwait(false) is not { Succeeded: true }) break;
            }
            if (IsDeliveryOpen(window)) await commands.RefreshAsync(box).ConfigureAwait(false);
        }

        private bool IsDeliveryOpen(StockUiOpenMenu window) => Array.IndexOf(_open, window) >= 0;

        /// <summary>The box changed (S2C 0x04B): the open window shows it.</summary>
        private void OnDeliveryChanged()
        {
            if (DeliveryWindow is not { } window) return;
            lock (_sync) RefreshDelivery(window);
            AnnounceSale(window);
            Changed?.Invoke();
        }

        /// <summary>A delivery window's slots and the inventory beside it (under the lock).</summary>
        private void RefreshDelivery(StockUiOpenMenu window)
        {
            var view = window.Delivery!;
            if (_delivery is { } commands)
            {
                var slots = new DeliverySlot?[StockUiDelivery.SlotCount];
                for (int i = 0; i < slots.Length; i++) slots[i] = commands.State.GetSlot(view.Box, i) is { ItemId: not 0 } slot ? slot : null;
                view.Slots = slots;
            }
            window.CompanionRows = DeliveryRows(view, OrderedRows(ContainerId.Inventory));
            // Return is greyed for what an Auction House sent, once the cursor is on the buttons (retail, 2026-12-15).
            window.SetGreyed(!view.IsSend && window.DeliveryPanelActive && view.SlotOf(view.GridSelection) is { CanReturn: false }
                ? new HashSet<int> { StockUiDelivery.ReturnButton } : null);
        }

        private List<StockUiItemRow> DeliveryRows(StockUiDeliveryView view, List<StockUiItemRow> rows) =>
            StockUiDelivery.SendRows(rows, Inventory, ItemLookup, view.SameAccount && view.RecipientConfirmed);

        /// <summary>
        /// The cursor on gil an Auction House paid out prints what was sold for it, once each time it gets there ("Slot 2: The
        /// money the buyer paid for the fire crystal you put on auction, 100 gil.", retail on local LSB, 2026-12-15).
        /// </summary>
        private void AnnounceSale(StockUiOpenMenu window)
        {
            int message;
            int[] numbers;
            lock (_sync)
            {
                if (window.Delivery is not { IsSend: false } view || window.DeliveryPanelActive) return;
                if (view.SlotOf(window.SelectedButtonId) is not { SoldItemId: not 0 } slot)
                {
                    _announcedSale = null;
                    return;
                }
                if (_announcedSale == (slot.Slot, slot.Quantity)) return;
                _announcedSale = (slot.Slot, slot.Quantity);
                message = slot.SoldCount > 1 ? StockUiDelivery.SaleMany : StockUiDelivery.SaleOne;
                numbers = new[] { slot.Slot + 1, (int)slot.Quantity, slot.SoldItemId, slot.SoldCount };
            }
            DeliveryLine?.Invoke(message, numbers);
        }

        /// <summary>After the cursor moved: a delivery window says what it has come to.</summary>
        private void OnDeliveryCursorMoved()
        {
            if (Top is { IsDeliveryWindow: true } window) AnnounceSale(window);
        }

        /// <summary>
        /// A delivery window's help bar: "Deliveries" or "Delivery Box" with the line of what the cursor is on, the gil prompt's
        /// own title and line, and an empty bar over a question (retail, 2026-12-15). The picker and its count draw theirs.
        /// </summary>
        private StockUiItemHelpBar DeliveryHelpBar(StockUiDeliveryView view, StockUiOpenMenu window, StockUiOpenMenu top)
        {
            if (top.IsPrompt) return new StockUiItemHelpBar(string.Empty, null, null, -1);
            if (top.AuctionView == StockUiAuctionView.Price) return new StockUiItemHelpBar(StockUiAuction.PriceTitle, null, null, top.AuctionHelpId);
            int titleId = view.IsSend ? StockUiDelivery.SendTitleId : StockUiDelivery.ReceiveTitleId;
            string title = MenuTitleText?.Invoke(titleId) is { Length: > 0 } text ? text : view.IsSend ? StockUiDelivery.SendTitle : StockUiDelivery.ReceiveTitle;
            int help = view.IsSend ? StockUiDelivery.SendHelp
                : window.DeliveryPanelActive && window.SelectedButton is { HelpTextId: >= 0 } button ? button.HelpTextId : StockUiDelivery.ReceiveHelp;
            return new StockUiItemHelpBar(title, null, null, help);
        }

        private void SelectDelivery(StockUiOpenMenu window, int buttonId)
        {
            lock (_sync)
            {
                window.SelectedButtonId = buttonId;
                RefreshDelivery(window);
            }
            AnnounceSale(window);
            Changed?.Invoke();
        }

        /// <summary>Whether Confirm does nothing here: an empty slot in Receive, Return where it is greyed, gil with no free slot.</summary>
        private static bool RefusesDelivery(StockUiOpenMenu window)
        {
            var view = window.Delivery!;
            int button = window.SelectedButtonId;
            if (view.IsSend) return button == StockUiDelivery.GilButton && FreeDeliverySlot(view) < 0;
            return window.IsGreyed(button) || (!window.DeliveryPanelActive && view.SlotOf(button) == null);
        }

        private static int FreeDeliverySlot(StockUiDeliveryView view) => Array.FindIndex(view.Slots, s => s == null);

        /// <summary>Confirm in a delivery window; false when the top menu is not one.</summary>
        private bool TryActivateDelivery(StockUiOpenMenu top, UiMenuButton button)
        {
            if (top.Delivery is not { } view) return false;
            if (_delivery is not { } commands || RefusesDelivery(top)) return true;
            if (view.IsSend) ActivateSend(commands, top, view, button.ButtonId);
            else ActivateReceive(commands, top, view, button.ButtonId);
            return true;
        }

        #region Receive

        private void ActivateReceive(DeliveryBoxCommands commands, StockUiOpenMenu window, StockUiDeliveryView view, int button)
        {
            if (!window.DeliveryPanelActive)
            {
                SelectDelivery(window, StockUiDelivery.TakeButton);
                return;
            }
            if (view.SlotOf(view.GridSelection) is not { } item)
            {
                SelectDelivery(window, view.GridSelection);
                return;
            }
            switch (button)
            {
                case StockUiDelivery.TakeButton:
                    RunDelivery(async () =>
                    {
                        await commands.AcceptAsync(item.Slot).ConfigureAwait(false);
                        await Finish(await commands.TakeAsync(DeliveryBox.Incoming, item.Slot).ConfigureAwait(false)).ConfigureAwait(false);
                    });
                    break;
                case StockUiDelivery.DropButton:
                    AskDelivery(window, StockUiDelivery.DropQuestion, "Dispose of this item?", item, async () =>
                    {
                        await commands.AcceptAsync(item.Slot).ConfigureAwait(false);
                        await Finish(await commands.DropAsync(item.Slot).ConfigureAwait(false)).ConfigureAwait(false);
                    });
                    break;
                case StockUiDelivery.ReturnButton:
                    AskDelivery(window, StockUiDelivery.ReturnQuestion, "Return this item to sender?", item,
                        async () => await Finish(await commands.RejectAsync(item.Slot).ConfigureAwait(false)).ConfigureAwait(false));
                    break;
            }

            // Done or refused, the cursor goes back to the slot; after a refusal retail asks for the slots again (a full
            // inventory, local LSB, 2026-12-15).
            async Task Finish(DeliveryResponse? answer)
            {
                FinishDelivery(answer);
                if (answer is not { Succeeded: true }) await commands.RefreshAsync(DeliveryBox.Incoming).ConfigureAwait(false);
                if (IsDeliveryOpen(window)) SelectDelivery(window, view.GridSelection);
            }
        }

        /// <summary>
        /// Drop's and Return's question, No under the cursor. Yes acts only while the window still has the same item in that slot.
        /// </summary>
        private void AskDelivery(StockUiOpenMenu window, int message, string fallback, DeliverySlot item, Func<Task> confirmed)
        {
            string question = MenuMessageText?.Invoke(message) is { Length: > 0 } text ? text : fallback;
            OpenYesNo(question, defaultYes: false, answer =>
            {
                if (answer != true || window.Delivery is not { } view || !IsDeliveryOpen(window)) return;
                if (view.Slots[item.Slot] is not { } now || now.ItemId != item.ItemId || now.Quantity != item.Quantity || now.Name != item.Name) return;
                RunDelivery(confirmed);
            });
        }

        #endregion

        #region Send

        private void ActivateSend(DeliveryBoxCommands commands, StockUiOpenMenu window, StockUiDeliveryView view, int button)
        {
            // A click beside the name while it is typed keeps what was typed, as Enter does.
            if (button != StockUiDelivery.NameButton && MacroField.IsOpen && ReferenceEquals(window.SocialField, MacroField)) MacroField.Commit();
            switch (button)
            {
                case StockUiDelivery.NameButton:
                    BeginRecipientField(window, view);
                    break;
                case StockUiDelivery.NameOkButton:
                    ConfirmRecipient(commands, window, view);
                    break;
                case StockUiDelivery.ExitButton:
                    CloseMenu(window);
                    break;
                case StockUiDelivery.OkButton:
                    SendDeliveries(commands, window, view);
                    break;
                case StockUiDelivery.CancelButton:
                    RunDelivery(async () =>
                    {
                        if (await TakeUnsentBackAsync(commands, view).ConfigureAwait(false)) CloseMenu(window);
                    });
                    break;
                case StockUiDelivery.GilButton:
                    SelectDelivery(window, FreeDeliverySlot(view) + 1); // retail lights the slot the gil will go to
                    OpenPriceSet(window, default, StockUiAuctionPriceFor.DeliveryGil);
                    break;
                case >= 1 and <= StockUiDelivery.SlotCount:
                    ActivateSendSlot(commands, window, view, button - 1);
                    break;
            }
        }

        private void ActivateSendSlot(DeliveryBoxCommands commands, StockUiOpenMenu window, StockUiDeliveryView view, int index)
        {
            if (view.Slots[index] is { } item)
            {
                // Retail sends the same Get for an item already sent, which the server refuses.
                RunDelivery(async () => FinishDelivery(await commands.TakeAsync(DeliveryBox.Outgoing, item.Slot).ConfigureAwait(false)));
                return;
            }
            var picker = new StockUiItemPicker(rows => DeliveryRows(view, rows), row => row.Count,
                (row, count) =>
                {
                    foreach (var menu in _open)
                    {
                        if (!ReferenceEquals(menu.Parent, window)) continue;
                        view.ListRow = (menu.FirstRow, menu.SelectedButtonId);
                        CloseMenu(menu);
                        break;
                    }
                    PlaceDelivery(window, index, row.Slot, count, row.ItemId);
                }, StockUiItems.TitleItems);
            if (OpenItemPicker(window, StockUiTrade.ListX, picker) is not { } list) return;
            lock (_sync)
            {
                // The list opens where it was left, for as long as the window is open (retail, 2026-12-15).
                list.FirstRow = Math.Clamp(view.ListRow.First, 0, Math.Max(0, list.Rows.Count - list.VisibleRows));
                list.ScrollFrom = list.FirstRow;
                list.SelectedButtonId = Math.Clamp(view.ListRow.Button, 1, Math.Max(1, Math.Min(list.VisibleRows, list.Rows.Count - list.FirstRow)));
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Puts an inventory item (slot 0: gil) into a free slot of the outgoing box for the confirmed recipient (COM_SET). The
        /// slot shows it when the server says so, never before, and the server takes it from the inventory in the same step.
        /// </summary>
        private void PlaceDelivery(StockUiOpenMenu window, int index, byte inventorySlot, uint count, ushort itemId)
        {
            if (_delivery is not { } commands || window.Delivery is not { RecipientConfirmed: true } view || count == 0) return;
            string recipient = view.Recipient;
            RunDelivery(async () =>
            {
                // The inventory may have changed while the list or the count was open: the slot must still hold the item.
                if (inventorySlot != 0 && (Inventory is not { } inventory || !inventory.TryGetItem(ContainerId.Inventory, inventorySlot, out var held) || held.ItemId != itemId || held.Count < count)) return;
                if (!IsDeliveryOpen(window) || commands.State.GetSlot(DeliveryBox.Outgoing, index) is { ItemId: not 0 }) return;
                var answer = await commands.SetAsync(index, inventorySlot, (int)count, recipient).ConfigureAwait(false);
                if (answer is { Succeeded: true }) return;
                PostDeliveryError(answer);
                await commands.RefreshAsync(DeliveryBox.Outgoing).ConfigureAwait(false);
            });
        }

        /// <summary>The gil chosen in Price Set goes into the free slot the cursor is on.</summary>
        private void SetDeliveryGil(StockUiOpenMenu? window, uint gil)
        {
            if (window?.Delivery is not { } view) return;
            int free = view.GridSelection is >= 1 and <= StockUiDelivery.SlotCount && view.Slots[view.GridSelection - 1] == null
                ? view.GridSelection - 1 : FreeDeliverySlot(view);
            if (free >= 0) PlaceDelivery(window, free, 0, Math.Min(gil, Gil), InventoryState.GilItemId);
        }

        /// <summary>
        /// Send's OK: every item set goes to its recipient, one at a time; a refusal prints its line and leaves the item in its
        /// slot. Then the slots again, and the cursor back on the name, which stays but must be confirmed again; with nothing set
        /// retail does that much too.
        /// </summary>
        private void SendDeliveries(DeliveryBoxCommands commands, StockUiOpenMenu window, StockUiDeliveryView view)
        {
            RunDelivery(async () =>
            {
                for (int slot = 0; slot < StockUiDelivery.SlotCount; slot++)
                {
                    if (commands.State.GetSlot(DeliveryBox.Outgoing, slot) is not { Stat: DeliveryItemStat.Set }) continue;
                    var answer = await commands.SendAsync(slot).ConfigureAwait(false);
                    if (answer is not { Succeeded: true }) PostDeliveryError(answer);
                }
                await commands.RefreshAsync(DeliveryBox.Outgoing).ConfigureAwait(false);
                ReturnToRecipient(window, view);
            });
        }

        private void ReturnToRecipient(StockUiOpenMenu window, StockUiDeliveryView view)
        {
            if (!IsDeliveryOpen(window)) return;
            lock (_sync) view.RecipientConfirmed = false;
            SelectDelivery(window, StockUiDelivery.NameButton);
        }

        /// <summary>
        /// Takes every item set but not sent back to the inventory. False when one would not go (a full inventory): its line is
        /// printed and it stays in its slot.
        /// </summary>
        private async Task<bool> TakeUnsentBackAsync(DeliveryBoxCommands commands, StockUiDeliveryView view)
        {
            bool all = true;
            for (int slot = 0; slot < StockUiDelivery.SlotCount; slot++)
            {
                if (commands.State.GetSlot(view.Box, slot) is not { Stat: DeliveryItemStat.Set }) continue;
                var answer = await commands.TakeAsync(view.Box, slot).ConfigureAwait(false);
                FinishDelivery(answer);
                all &= answer is { Succeeded: true };
            }
            return all;
        }

        /// <summary>The recipient's name, typed in the shared text field; Enter keeps the text, Escape the old one.</summary>
        private void BeginRecipientField(StockUiOpenMenu window, StockUiDeliveryView view)
        {
            if (MacroField.IsOpen) MacroField.Commit();
            lock (_sync) window.SocialField = MacroField;
            MacroField.Open(view.Recipient, StockUiDelivery.MaxNameLength, (typed, _) =>
            {
                lock (_sync) view.Recipient = typed.Trim();
                Changed?.Invoke();
            }, escapeKeepsText: false, verticalMoves: false);
            Changed?.Invoke();
        }

        /// <summary>
        /// The name's OK (COM_QUERY): a name the server knows sends the cursor to the first slot; for any other retail prints
        /// nothing, asks for the slots again and puts the cursor back on the name.
        /// </summary>
        private void ConfirmRecipient(DeliveryBoxCommands commands, StockUiOpenMenu window, StockUiDeliveryView view)
        {
            if (view.Recipient.Length == 0)
            {
                SelectDelivery(window, StockUiDelivery.NameButton);
                return;
            }
            RunDelivery(async () =>
            {
                var answer = await commands.QueryAsync(view.Recipient).ConfigureAwait(false);
                if (!IsDeliveryOpen(window)) return;
                if (answer is { Succeeded: true })
                {
                    lock (_sync)
                    {
                        view.RecipientConfirmed = true;
                        view.SameAccount = answer.ResParam1 == 1;
                    }
                    SelectDelivery(window, 1);
                    return;
                }
                if (answer is not { Result: DeliveryResultCode.NoAddress }) PostDeliveryError(answer);
                SoundCue?.Invoke(StockUiSoundCue.Unavailable);
                await commands.RefreshAsync(DeliveryBox.Outgoing).ConfigureAwait(false);
                ReturnToRecipient(window, view);
            });
        }

        #endregion

        /// <summary>
        /// The cancel key in a delivery window: from the sender's buttons back to the slots; from Send's slots back to the name,
        /// with every item not sent taken back first. False where it closes the window.
        /// </summary>
        private bool TryCancelDelivery()
        {
            if (Top is not { Delivery: { } view } window || _delivery is not { } commands) return false;
            if (window.DeliveryPanelActive)
            {
                if (view.IsSend) return false;
                SelectDelivery(window, view.GridSelection);
                return true;
            }
            if (!view.IsSend) return false;
            RunDelivery(async () =>
            {
                await TakeUnsentBackAsync(commands, view).ConfigureAwait(false);
                await commands.RefreshAsync(DeliveryBox.Outgoing).ConfigureAwait(false);
                ReturnToRecipient(window, view);
            });
            return true;
        }

        /// <summary>
        /// Once the window is gone, however it was closed: what was set and not sent goes back to the inventory, then
        /// PostalClose, without which LandSandBoat keeps the character's container busy with the box.
        /// </summary>
        private void CloseDeliveryIfGone()
        {
            if (Volatile.Read(ref _deliveryWindow) is not { Delivery: { } view } window || IsDeliveryOpen(window)) return;
            if (Interlocked.CompareExchange(ref _deliveryWindow, null, window) != window) return;
            if (MacroField.IsOpen && ReferenceEquals(window.SocialField, MacroField)) MacroField.Cancel();
            if (_delivery is { } commands) Track(Close);

            async Task Close()
            {
                if (view.IsSend) await TakeUnsentBackAsync(commands, view).ConfigureAwait(false);
                await commands.CloseAsync().ConfigureAwait(false);
            }
        }

        /// <summary>A zone change: the server has closed the box, so the window goes without a packet.</summary>
        public void OnDeliveryZoneChanged()
        {
            if (Interlocked.Exchange(ref _deliveryWindow, null) is { } window) CloseMenu(window);
        }

        /// <summary>One step of the player's at a time: what is pressed before it ends is dropped, so no item is asked for twice.</summary>
        private void RunDelivery(Func<Task> step)
        {
            if (Interlocked.CompareExchange(ref _deliveryBusy, 1, 0) != 0) return;
            Track(Run);

            async Task Run()
            {
                try
                {
                    await step().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Delivery, $"Delivery box step failed: {ex}");
                }
                finally
                {
                    Interlocked.Exchange(ref _deliveryBusy, 0);
                }
            }
        }

        /// <summary>
        /// Starts work that <see cref="DeliveryWork"/> covers from before its first packet: a step runs on the caller's thread up to
        /// its first wait, so one tracked only after it started could have sent a packet while the old, finished work still stood (#1398).
        /// </summary>
        private void Track(Func<Task> start)
        {
            var started = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            var work = started.Task.Unwrap();
            lock (_sync) DeliveryWork = DeliveryWork.IsCompleted ? work : Task.WhenAll(DeliveryWork, work);
            started.SetResult(start());
        }

        /// <summary>The line of a finished Get, Clear or Reject, or the refusal's.</summary>
        private void FinishDelivery(DeliveryResponse? answer)
        {
            if (answer is not { Succeeded: true })
            {
                PostDeliveryError(answer);
                return;
            }
            int message = StockUiDelivery.DoneMessage(answer.Command, answer.ItemId, answer.Quantity);
            if (message != 0) DeliveryLine?.Invoke(message, new[] { answer.Slot + 1, answer.ItemId, (int)answer.Quantity });
        }

        private void PostDeliveryError(DeliveryResponse? answer)
        {
            int row = StockUiDelivery.ErrorRow(answer?.Result ?? DeliveryResultCode.Fail);
            if (row != 0) ErrorPosted?.Invoke(StockUiDelivery.ErrorFallback(row));
        }
    }
}

// src/Gordian.Engine/Ui/StockUiDelivery.cs
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The Delivery Box (#1153), from both moogle menus and, for Send, whenever the server opens it (a town's delivery NPCs),
    /// from the English menu DAT (39542, ROM/119/51) and the retail client on local LSB, 2026-12-15 (a packet log running):
    /// <list type="bullet">
    /// <item><c>mogpost</c> (16,256, 112 x 40, bottom left, title 87): Receive (help 715) and Send (716).</item>
    /// <item>Receive: <c>post1</c> (16,48, 182 x 94, title 87 "Delivery Box", help 380), eight slots and the gil they hold, over
    /// <c>post2</c> (16,144, 182 x 94): "Sender:", the name, Take (help 381), Drop (382) and Return (383). Confirm on an item goes
    /// to Take; Cancel goes back. Return is greyed for what an Auction House sent.</item>
    /// <item>Send: <c>delivery</c> (16,48, 182 x 94, title 16 "Deliveries", help 52), eight slots with OK, Cancel and the gil field,
    /// over <c>stringdl</c> (182 x 94, standing at 16,144): "Recipient", the name field, OK and Exit. The cursor starts on the
    /// name; OK asks the server for it and, when it exists, goes to the first slot. The label reads "Recipient (preparing)"
    /// over an item set in a slot, "(sent)" once it is on its way and "(canceled)".</item>
    /// <item>Both: the inventory beside the windows (x 198), "Current Gil" and the item info under them, as the trade window.</item>
    /// </list>
    /// What each step sends (C2S 0x04D) and waits for (S2C 0x04B), one command at a time:
    /// <list type="bullet">
    /// <item>Opening: PostOpen or DeliOpen, then Work with slot -1 (every slot) and Check. Receive then sends a Recv for each
    /// counted item into the free slots in order; Send a Confirm for each counted item, which the server then takes out of the
    /// box as delivered, and Work again.</item>
    /// <item>Take: Accept, Get. Drop, after its question: Accept, Clear. Return, after its question: Reject.</item>
    /// <item>Send's OK: Send for each item set, then Work; the cursor goes back to the name, which must be given again.</item>
    /// <item>Confirm on an item set: Get, back to the inventory. Cancel on the slots does that for every item set, and the
    /// Cancel button closes the window after it, so nothing is left in the box that was not sent.</item>
    /// <item>Closing: PostalClose.</item>
    /// <item>Not sent: Cancel, which would recall an item already sent. The client has texts for it ("Cancel Delivery", ROM/165/76
    /// #17, "You may be able to cancel deliveries ...", /75 #53), but no key or button tried in the retail client led there:
    /// Confirm on a sent item sends Get, which LandSandBoat refuses.</item>
    /// </list>
    /// Packets referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/client/0x004D</c>; the server's side
    /// from LandSandBoat (https://github.com/LandSandBoat/server), <c>src/map/utils/dboxutils.cpp</c>.
    /// </summary>
    public static class StockUiDelivery
    {
        public const string Menu = "mogpost";
        public const int ReceiveButton = 1, SendButton = 2;

        public const string ReceiveWindow = "post1", ReceivePanel = "post2", SendWindow = "delivery", SendPanel = "stringdl";

        public const int SlotCount = DeliveryBoxState.SlotsPerBox;

        /// <summary><c>delivery</c>'s buttons after the slots (1-8); <c>post1</c>'s gil field is 9 and takes no cursor of use.</summary>
        public const int OkButton = 9, CancelButton = 10, GilButton = 11, ReceiveGilButton = 9;

        /// <summary>The lower window's buttons stand in the merged definition (<see cref="Merge"/>) from here: its own id plus this.</summary>
        public const int PanelBase = 20;

        public const int TakeButton = PanelBase + 1, DropButton = PanelBase + 2, ReturnButton = PanelBase + 3;
        public const int NameButton = PanelBase + 1, NameOkButton = PanelBase + 2, ExitButton = PanelBase + 3;

        /// <summary>Layout y of the lower window (<c>post2</c>'s; <c>stringdl</c> is authored at 0,0 and stands there too).</summary>
        public const int PanelY = 144;

        /// <summary>Titles (ROM/165/76) and help (ROM/165/75).</summary>
        public const int SendTitleId = 16, ReceiveTitleId = 87, SendHelp = 52, ReceiveHelp = 380;
        public const string SendTitle = "Deliveries", ReceiveTitle = "Delivery Box";

        /// <summary>Menu messages (ROM/165/72): the labels over the name, and Drop's and Return's questions.</summary>
        public const int RecipientText = 46, PreparingText = 47, SentText = 48, CanceledText = 49, SenderText = 51, DropQuestion = 52, ReturnQuestion = 53;

        /// <summary>The longest name C2S 0x04D carries (16 bytes with its end).</summary>
        public const int MaxNameLength = 15;

        /// <summary>The flag of an item the delivery box refuses (LandSandBoat <c>ItemFlag::NoDelivery</c>); <see cref="StockUiItems.AltFlag"/> lets it go to the same account.</summary>
        public const uint NoDeliveryFlag = 0x2000;

        // System messages (ROM/27/76, file 7031). Their numbers are the slot (from 1), the item and the count or the gil; string 2
        // is "delivery" (they serve other boxes too). 171 / 199: the slot, the gil, the item and how many were sold.
        public const int TakeGil = 190, DropGil = 191, ReturnGil = 192, TakeOne = 193, TakeMany = 194, DropOne = 195, DropMany = 196,
            ReturnOne = 197, ReturnMany = 198, SaleOne = 171, SaleMany = 199;
        public const string BoxWord = "delivery";

        /// <summary>The refusal while resting (ROM/165/70 #81; retail on local LSB, 2026-12-15).</summary>
        public const string RestingText = "You cannot use that command while healing.";

        /// <summary>Whether a button is the lower window's.</summary>
        public static bool IsPanelButton(int buttonId) => buttonId > PanelBase;

        /// <summary>
        /// The upper window's definition with the lower window's buttons under it (no art: the App draws that window itself). The
        /// two groups are not linked: the cursor changes window only as the box's steps move it.
        /// </summary>
        public static UiMenuDefinition Merge(UiMenuDefinition upper, UiMenuDefinition lower)
        {
            ArgumentNullException.ThrowIfNull(upper);
            ArgumentNullException.ThrowIfNull(lower);
            var buttons = new List<UiMenuButton>(upper.Buttons.Count + lower.Buttons.Count);
            buttons.AddRange(upper.Buttons);
            foreach (var b in lower.Buttons)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)(PanelBase + b.ButtonId),
                    X = b.X,
                    Y = (short)(b.Y + PanelY - upper.Frame.Y),
                    Width = b.Width,
                    Height = b.Height,
                    CursorOffsetX = b.CursorOffsetX,
                    CursorOffsetY = b.CursorOffsetY,
                    SelectRectOffsetX = b.SelectRectOffsetX,
                    SelectRectOffsetY = b.SelectRectOffsetY,
                    NavUp = Moved(b.NavUp),
                    NavDown = Moved(b.NavDown),
                    NavLeft = Moved(b.NavLeft),
                    NavRight = Moved(b.NavRight),
                    HelpTextId = b.HelpTextId,
                    TitleTextId = b.TitleTextId,
                });
            }
            return new UiMenuDefinition
            {
                DatId = upper.DatId,
                Category = upper.Category,
                Name = upper.Name,
                MenuType = upper.MenuType,
                Frame = upper.Frame,
                Buttons = buttons,
            };

            static sbyte Moved(sbyte link) => link < 0 ? link : (sbyte)(link + PanelBase);
        }

        /// <summary>The label over the name in Send's lower window: plain, or the state of the item under the cursor.</summary>
        public static (int Message, string Fallback) RecipientLabel(DeliverySlot? item) => item?.Stat switch
        {
            DeliveryItemStat.Set => (PreparingText, "Recipient (preparing)"),
            DeliveryItemStat.SendGoing or DeliveryItemStat.SendDone => (SentText, "Recipient (sent)"),
            DeliveryItemStat.CancelGoing or DeliveryItemStat.CancelDone => (CanceledText, "Recipient (canceled)"),
            _ => (RecipientText, "Recipient"),
        };

        /// <summary>Whether an item in the outgoing box has not been sent, so it can go back to the inventory.</summary>
        public static bool IsUnsent(DeliverySlot? item) => item is { ItemId: not 0, Stat: DeliveryItemStat.Set or DeliveryItemStat.CancelDone };

        /// <summary>
        /// The error row (ROM/165/70) an answer prints, or 0 for none. Retail prints 137 for 0xBA and 136 for 0xB9 (local LSB,
        /// 2026-12-15); the others are matched by meaning and PROVISIONAL, with XiPackets' texts for 0xFA and 0xF9. An unknown name (0xFB) prints nothing.
        /// </summary>
        public static int ErrorRow(DeliveryResultCode code) => code switch
        {
            DeliveryResultCode.Success or DeliveryResultCode.Interim or DeliveryResultCode.NoAddress => 0,
            DeliveryResultCode.ProbInventoryFull => 136,
            DeliveryResultCode.YouAlreadyHaveLore => 137,
            DeliveryResultCode.BoxFull => 135,
            DeliveryResultCode.ServiceUnavailable => 185,
            _ => 134,
        };

        public static string ErrorFallback(int row) => row switch
        {
            135 => "Recipient's delivery box is full.",
            136 => "Your inventory is full.",
            137 => "You can only hold one item of that type.",
            185 => "The delivery service is currently unavailable.",
            _ => "Delivery orders are currently backlogged.",
        };

        /// <summary>The message of a finished Get, Clear or Reject, for the gil, one item or several.</summary>
        public static int DoneMessage(DeliveryCommand command, ushort itemId, uint quantity)
        {
            bool gil = itemId == InventoryState.GilItemId, many = quantity > 1;
            return command switch
            {
                DeliveryCommand.Get => gil ? TakeGil : many ? TakeMany : TakeOne,
                DeliveryCommand.Clear => gil ? DropGil : many ? DropMany : DropOne,
                DeliveryCommand.Reject => gil ? ReturnGil : many ? ReturnMany : ReturnOne,
                _ => 0,
            };
        }

        /// <summary>The line of a system message above in English, for when the table is not loaded (tests).</summary>
        public static string Fallback(int message, IReadOnlyList<int> n, string item) => message switch
        {
            TakeGil => $"You take the {n[2]} gil out of delivery slot {n[0]}.",
            DropGil => $"You dispose of the {n[2]} gil in delivery slot {n[0]}.",
            ReturnGil => $"You return the {n[2]} gil in delivery slot {n[0]} to its sender.",
            TakeOne => $"You take the {item} out of delivery slot {n[0]}.",
            TakeMany => $"You take the {n[2]} {item} out of delivery slot {n[0]}.",
            DropOne => $"You dispose of the {item} in delivery slot {n[0]}.",
            DropMany => $"You dispose of the {n[2]} {item} in delivery slot {n[0]}.",
            ReturnOne => $"You return the {item} in delivery slot {n[0]} to its sender.",
            ReturnMany => $"You return the {n[2]} {item} in delivery slot {n[0]} to their sender.",
            SaleOne => $"Slot {n[0]}: The money the buyer paid for the {item} you put on auction, {n[1]} gil.",
            SaleMany => $"Slot {n[0]}: The money the buyer paid for the {n[3]} {item} you put on auction, {n[1]} gil.",
            _ => string.Empty,
        };

        /// <summary>
        /// The inventory as Send lists it: greyed when worn, locked or priced in the bazaar (retail greyed a Fire Crystal stack of
        /// the character's own bazaar, a worn linkshell and worn gear), and when the item may not be delivered: the NoDelivery flag
        /// or Ex, unless it may go to the same account and the recipient is on it. LandSandBoat drops such a request without an
        /// answer (<c>dboxutils::AddItemsToBeSent</c>).
        /// </summary>
        public static List<StockUiItemRow> SendRows(List<StockUiItemRow> inventoryRows, InventoryState? inventory, Func<ushort, ItemRecord?>? lookup, bool sameAccount)
        {
            var rows = new List<StockUiItemRow>(inventoryRows.Count);
            foreach (var row in inventoryRows)
            {
                string? reason = null;
                if (row.Equipped) reason = $"{row.Name} is equipped.";
                else if (inventory != null && inventory.TryGetItem(row.Container, row.Slot, out var item) && (item.LockFlag != ItemLockFlag.Normal || item.Price > 0))
                    reason = $"{row.Name} is in use.";
                else if (lookup?.Invoke(row.ItemId) is { } record)
                {
                    bool refused = (record.Flags & NoDeliveryFlag) != 0 || !StockUiTrade.IsTradeable(record, npc: false, row.AugmentKind);
                    if (refused && !(sameAccount && (record.Flags & StockUiItems.AltFlag) != 0)) reason = $"{row.Name} cannot be delivered.";
                }
                rows.Add(reason == null ? row : row with { Greyed = true, GreyedReason = reason });
            }
            return rows;
        }
    }

    /// <summary>What a delivery window shows (<see cref="StockUiOpenMenu.Delivery"/>); written under the menus' lock.</summary>
    public sealed class StockUiDeliveryView
    {
        public StockUiDeliveryView(DeliveryBox box) => Box = box;

        public DeliveryBox Box { get; }

        public bool IsSend => Box == DeliveryBox.Outgoing;

        /// <summary>The box's slots as the server last described them.</summary>
        public DeliverySlot?[] Slots { get; internal set; } = new DeliverySlot?[StockUiDelivery.SlotCount];

        /// <summary>The recipient typed in Send.</summary>
        public string Recipient { get; internal set; } = string.Empty;

        /// <summary>Whether the server knows <see cref="Recipient"/>: the slots take the cursor, and the name's OK stays lit.</summary>
        public bool RecipientConfirmed { get; internal set; }

        /// <summary>Whether the recipient is on the character's own account (COM_QUERY's first result parameter).</summary>
        public bool SameAccount { get; internal set; }

        /// <summary>The upper window's last selected button: tinted while the cursor is elsewhere, as a trade side's.</summary>
        public int GridSelection { get; internal set; } = 1;

        /// <summary>Where Send's item list was left: its first row and the button under the cursor.</summary>
        internal (int First, int Button) ListRow { get; set; } = (0, 1);

        /// <summary>The gil in the slots.</summary>
        public uint Gil
        {
            get
            {
                ulong gil = 0;
                foreach (var slot in Slots)
                {
                    if (slot is { ItemId: InventoryState.GilItemId }) gil += slot.Quantity;
                }
                return (uint)Math.Min(gil, uint.MaxValue);
            }
        }

        /// <summary>The slot a button shows, or null.</summary>
        public DeliverySlot? SlotOf(int buttonId) => buttonId is >= 1 and <= StockUiDelivery.SlotCount && Slots[buttonId - 1] is { ItemId: not 0 } slot ? slot : null;
    }

    /// <summary>
    /// Sends the delivery box's commands one at a time, each after the last was answered, as retail does. A command the server
    /// never answers (LandSandBoat drops some refusals without a word) ends after <see cref="Timeout"/> with null.
    /// </summary>
    public sealed class DeliveryBoxCommands : IDisposable
    {
        private sealed record Waiting(DeliveryCommand Command, int Slot, TaskCompletionSource<DeliveryResponse?> Answer);

        private readonly SocialPacketModule _module;
        private readonly SemaphoreSlim _turn = new(1, 1);
        private volatile Waiting? _waiting;

        public DeliveryBoxCommands(SocialPacketModule module)
        {
            _module = module ?? throw new ArgumentNullException(nameof(module));
            _module.Delivery.Answered += OnAnswered;
        }

        public DeliveryBoxState State => _module.Delivery;

        /// <summary>How long a command waits for its answer.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

        public Task<DeliveryResponse?> OpenAsync(DeliveryBox box) => box == DeliveryBox.Incoming
            ? RunAsync(DeliveryCommand.PostOpen, -1, _module.OpenPostAsync)
            : RunAsync(DeliveryCommand.DeliOpen, -1, _module.OpenDeliveryAsync);

        public Task<DeliveryResponse?> CloseAsync() => RunAsync(DeliveryCommand.PostalClose, -1, _module.ClosePostalAsync);

        /// <summary>Every slot of a box; done with the answer for the last one.</summary>
        public Task<DeliveryResponse?> RefreshAsync(DeliveryBox box) =>
            RunAsync(DeliveryCommand.Work, DeliveryBoxState.SlotsPerBox - 1, () => _module.RefreshBoxAsync(box));

        public Task<DeliveryResponse?> CheckAsync(DeliveryBox box) => RunAsync(DeliveryCommand.Check, -1, () => _module.CheckBoxAsync(box));
        public Task<DeliveryResponse?> ReceiveAsync(int slot) => RunAsync(DeliveryCommand.Recv, slot, () => _module.ReceiveIncomingAsync(slot));
        public Task<DeliveryResponse?> ConfirmDeliveredAsync() => RunAsync(DeliveryCommand.Confirm, -1, _module.ConfirmDeliveredAsync);
        public Task<DeliveryResponse?> AcceptAsync(int slot) => RunAsync(DeliveryCommand.Accept, slot, () => _module.AcceptIncomingAsync(slot));
        public Task<DeliveryResponse?> RejectAsync(int slot) => RunAsync(DeliveryCommand.Reject, slot, () => _module.RejectIncomingAsync(slot));
        public Task<DeliveryResponse?> TakeAsync(DeliveryBox box, int slot) => RunAsync(DeliveryCommand.Get, slot, () => _module.TakeItemAsync(box, slot));
        public Task<DeliveryResponse?> DropAsync(int slot) => RunAsync(DeliveryCommand.Clear, slot, () => _module.ClearSlotAsync(DeliveryBox.Incoming, slot));
        public Task<DeliveryResponse?> SendAsync(int slot) => RunAsync(DeliveryCommand.Send, slot, () => _module.SendOutgoingAsync(slot));
        public Task<DeliveryResponse?> QueryAsync(string name) => RunAsync(DeliveryCommand.Query, -1, () => _module.QueryRecipientAsync(name));

        public Task<DeliveryResponse?> SetAsync(int slot, int inventoryIndex, int count, string recipient) =>
            RunAsync(DeliveryCommand.Set, slot, () => _module.SetOutgoingAsync(slot, inventoryIndex, count, recipient));

        private async Task<DeliveryResponse?> RunAsync(DeliveryCommand command, int slot, Func<Task> send)
        {
            await _turn.WaitAsync().ConfigureAwait(false);
            try
            {
                var waiting = new Waiting(command, slot, new(TaskCreationOptions.RunContinuationsAsynchronously));
                _waiting = waiting; // before the send: the answer comes on the network thread
                await send().ConfigureAwait(false);
                return await waiting.Answer.Task.WaitAsync(Timeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                GordianLog.Info(LogCategories.Delivery, $"The delivery box did not answer {command} (slot {slot}) in {Timeout.TotalSeconds:0.#} s.");
                return null;
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Delivery, $"Delivery box packet {command} failed: {ex.Message}");
                return null;
            }
            finally
            {
                _waiting = null;
                _turn.Release();
            }
        }

        private void OnAnswered(DeliveryResponse response)
        {
            // Interim says the server is at it; the end follows.
            if (_waiting is not { } waiting || response.Command != waiting.Command || response.Result == DeliveryResultCode.Interim) return;
            if (waiting.Slot >= 0 && response.Slot >= 0 && response.Slot != waiting.Slot) return;
            waiting.Answer.TrySetResult(response);
        }

        public void Dispose() => _module.Delivery.Answered -= OnAnswered;
    }
}

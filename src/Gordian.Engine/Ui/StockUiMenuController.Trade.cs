// src/Gordian.Engine/Ui/StockUiMenuController.Trade.cs
using System;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    public sealed partial class StockUiOpenMenu
    {
        /// <summary>A trade window (<see cref="StockUiTrade.Menu"/> with a player, <see cref="StockUiTrade.NpcMenu"/> with an NPC; #486).</summary>
        public bool IsTradeWindow { get; init; }

        /// <summary>Whether the trade window hands items to an NPC (C2S 0x036) rather than trading with a player.</summary>
        public bool IsNpcTrade { get; init; }

        /// <summary>Whom the trade window is with.</summary>
        public StockUiTradeTarget TradePartner { get; init; }

        /// <summary>Our offer's eight slots (null = empty): S2C 0x025's view with a player, chosen here with an NPC.</summary>
        public StockUiTradeSlot?[] TradeSlots { get; internal set; } = new StockUiTradeSlot?[StockUiTrade.SlotCount];

        /// <summary>The gil we offer.</summary>
        public uint TradeGil { get; internal set; }

        /// <summary>The partner's offer (S2C 0x023); empty with an NPC.</summary>
        public StockUiTradeSlot?[] PartnerSlots { get; internal set; } = new StockUiTradeSlot?[StockUiTrade.SlotCount];

        /// <summary>The gil the partner offers.</summary>
        public uint PartnerGil { get; internal set; }

        /// <summary>Whether we pressed OK (C2S 0x033 Make) since the trade last changed.</summary>
        public bool TradeAccepted { get; internal set; }

        /// <summary>Whether the partner pressed OK (S2C 0x022 Make) since the trade last changed.</summary>
        public bool PartnerAccepted { get; internal set; }

        /// <summary>Our own name, drawn in our window's top band.</summary>
        public string TradeOwnName { get; init; } = string.Empty;

        /// <summary>
        /// Which side of a player trade has the cursor. Retail draws each side as its own window with its own selection
        /// (retail on local LSB, 2026-12-07, #913 follow-up): the side with the cursor draws its selected button tinted
        /// orange under the cursor; the other side, and both while the picker or a prompt has the cursor, draws its buttons
        /// washed out and its last selected button tinted with no cursor (slot 1 until the cursor first goes there).
        /// </summary>
        public StockUiTradeSide TradeActiveSide => ItemOwner?.Top != this ? StockUiTradeSide.None
            : StockUiTrade.IsPartnerSlot(SelectedButtonId, out _) ? StockUiTradeSide.Partner : StockUiTradeSide.Own;

        /// <summary>Our side's last selected button (slot 1 at first): tinted while our side does not have the cursor.</summary>
        public int TradeOwnSelection { get; private set; } = 1;

        /// <summary>The partner's last selected slot (0-7, slot 1 at first): tinted while their side does not have the cursor.</summary>
        public int TradePartnerSelection { get; private set; }

        /// <summary>Records the cursor's button as its side's selection.</summary>
        private void NoteTradeSelection(int buttonId)
        {
            if (StockUiTrade.IsPartnerSlot(buttonId, out int index)) TradePartnerSelection = index;
            else if (buttonId > 0) TradeOwnSelection = buttonId;
        }

        /// <summary>
        /// Whether a prompt stands in a window's place under the trade windows (#868; retail on local LSB, 2026-12-07): the
        /// picker's count prompt (<c>itemctrl</c>) takes "Current Gil"'s, and the gil's Price Set (<c>moneyctr</c>, which
        /// draws "Current Gil" itself) takes the description's.
        /// </summary>
        public bool HasTradePromptOver => ItemOwner?.HasChild(this, m => m is { Picker: not null, ShowsQuantity: true }
            || m is { AuctionView: StockUiAuctionView.Price, PriceFor: StockUiAuctionPriceFor.TradeGil }) == true;

        /// <summary>
        /// Whether this window draws no cursor and no selected row or button: a trade's item picker under its count prompt,
        /// and the count prompt itself (retail on local LSB, 2026-12-07, #913 follow-up: no arrow, the row white, "All" in
        /// the prompt uncovered; PROVISIONAL: the Mog House pickers and the shop's count prompt are not checked).
        /// </summary>
        public bool HidesTradeCursor => (Picker != null && ShowsQuantity && Parent is { IsTradeWindow: true })
            || (PickerRow != null && Parent?.Parent is { IsTradeWindow: true });
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>Resolves a trade target: the given server id, or the current target when null; null when there is none.</summary>
        public Func<uint?, StockUiTradeTarget?>? TradeTargetOf { get; set; }

        /// <summary>Sends C2S 0x032 (the target's server id and index).</summary>
        public Func<uint, ushort, Task>? TradeRequest { get; set; }

        /// <summary>Sends C2S 0x033 (Start accepts a request, Cancel leaves, Make is OK; the trade counter).</summary>
        public Func<TradeClientKind, ushort, Task>? TradeRespond { get; set; }

        /// <summary>Sends C2S 0x034 (count, item id, inventory slot, trade slot; count 0 empties the slot).</summary>
        public Func<uint, ushort, byte, byte, Task>? TradeOffer { get; set; }

        /// <summary>Sends C2S 0x036 to an NPC (server id, index, the inventory slots and counts, the gil first).</summary>
        public Func<uint, ushort, (byte Slot, uint Count)[], Task>? NpcTrade { get; set; }

        /// <summary>The character's own name (shown on our side of the trade window).</summary>
        public Func<string>? TradeOwnName { get; set; }

        /// <summary>
        /// A system message of the client's table (ROM/27/76) with a player's name as string 0; null when not loaded. The
        /// trade window's lines and the talk refusals (<c>PlayerActionService.TalkToTargetAsync</c>) read it.
        /// </summary>
        public Func<int, string, string?>? SystemMessageText { get; set; }

        /// <summary>The colour code a system message of that table opens with, which sets its line's colour; null when not loaded.</summary>
        public Func<int, byte?>? SystemMessageColourCode { get; set; }

        /// <summary>A system table line for the log with the colour code its row opens with (<see cref="StandardMessages.TableLine"/>).</summary>
        public event Action<byte, string>? TableLinePosted;

        /// <summary>Whether an entity (server id) is in the world around us; null when not wired (then it is taken as present).</summary>
        public Func<uint, bool>? TradeEntityPresent { get; set; }

        /// <summary>The distance in yalms from the character to an entity (server id); null when either is not known.</summary>
        public Func<uint, float?>? TradeDistanceTo { get; set; }

        /// <summary>
        /// Starts the sub-target cursor for Trade (#756) on the given entity (server id, 0 = where the cursor picks), with its
        /// help bar line and the callback Confirm runs on the picked entity's server id; returns whether the cursor started.
        /// </summary>
        public Func<uint, string, Action<uint>, bool>? TradeSubTarget { get; set; }

        /// <summary>A notice of the menus' table (ROM/165/73, <c>Gordian.Core.Resources.Tables.MenuNoticeTable</c>); null when not loaded.</summary>
        public Func<int, string?>? MenuNoticeText { get; set; }

        /// <summary>
        /// The player our trade request went to, 0 for none. It stays pending until the server answers it (S2C 0x022), we
        /// zone or we withdraw it: LandSandBoat keeps an unanswered request open (4.5 minutes in the #756 test, never
        /// timed out), and refuses a new one while it is (S2C 0x022 ErrYouTrade).
        /// </summary>
        private uint _tradeRequestedTo;
        private StockUiOpenMenu? _rangeCancelled;

        /// <summary>The open trade window, if any.</summary>
        public StockUiOpenMenu? TradeWindow => Array.Find(_open, m => m.IsTradeWindow);

        private string TradeText(int message, string name = "") => SystemMessageText?.Invoke(message, name) ?? StockUiTrade.FallbackText(message, name);

        /// <summary>
        /// Posts a trade system message in the colour of the code its table row opens with
        /// (<see cref="TableLinePosted"/>, drawn by <see cref="StandardMessages.TableLine"/>), or <see cref="StockUiTrade.ChannelOf"/>
        /// with no table or no code: "Target out of range." pale yellow as retail draws it (#1001), the refusals pink, the
        /// others (the request, "Trade complete.") as notices.
        /// </summary>
        private void PostTradeLine(int message, string name = "")
        {
            string text = TradeText(message, name);
            if (SystemMessageColourCode?.Invoke(message) is { } code && TableLinePosted != null)
            {
                TableLinePosted(code, text);
                return;
            }
            switch (StockUiTrade.ChannelOf(message))
            {
                case ChatLogChannel.Echo: EchoPosted?.Invoke(text); break;
                case ChatLogChannel.Error: ErrorPosted?.Invoke(text); break;
                default: NoticePosted?.Invoke(text); break;
            }
        }

        /// <summary>
        /// The main menu's Trade ("Trade items or money with current target.") and the command menu's: a player is asked to
        /// trade (or, when they asked first, accepted), an NPC opens the hand-over window, a monster or pet is refused. With
        /// yourself or nothing as the target, the sub-target cursor picks whom to trade with (#756).
        /// </summary>
        private void RunTradeCommand(StockUiOpenMenu from)
        {
            // A request waiting for us: Trade opens it whatever is targeted (round 1, 2026-10-31), even with ours still
            // pending: retail sends C2S 0x033 Start for theirs, not a Cancel for ours (local LSB, 2026-12-03, #756).
            if (TryAcceptWaitingRequest()) return;
            // Otherwise our own request still pending: Trade withdraws it and does nothing else; the next Trade asks again
            // (retail on local LSB, 2026-12-03, #756: C2S 0x033 Cancel and no line, whatever was targeted, 98 s after).
            if (TradeWindow == null && _tradeRequestedTo != 0)
            {
                _ = WithdrawRequestAsync(_tradeRequestedTo);
                return;
            }
            uint? serverId = from.IsCommandMenu && CommandMenuTarget is { } context ? context.TargetServerId : null;
            var target = TradeTargetOf?.Invoke(serverId);
            if (target?.Kind is null or StockUiTradeTargetKind.None or StockUiTradeTargetKind.Self)
            {
                PickTradeTarget(from, target);
                return;
            }
            TradeWith(from, target.Value);
        }

        /// <summary>
        /// Trade with yourself or nothing as the target: the menus step aside for the sub-target cursor, which starts on
        /// yourself (when you are the target) or on the nearest player or NPC, and the target keys move it through the
        /// other players and NPCs; Confirm trades with the one under it as if it had been the target, and either way the
        /// menus come back. Retail on local LSB (2026-12-03, #756): the help bar reads "Trade" / "Select target to trade
        /// with.", Confirm on yourself prints "You cannot trade with that target.", Cancel brings the menu back with its
        /// cursor on Trade. Without the cursor (no session), or with no one around, posts "Select a target to trade with."
        /// </summary>
        private void PickTradeTarget(StockUiOpenMenu from, StockUiTradeTarget? self)
        {
            uint start = self is { Kind: StockUiTradeTargetKind.Self } me ? me.ServerId : 0;
            void Confirm(uint picked) =>
                TradeWith(from, TradeTargetOf?.Invoke(picked) ?? new StockUiTradeTarget(picked, 0, string.Empty, StockUiTradeTargetKind.Other));
            string help = MenuHelpText?.Invoke(StockUiTrade.HelpSelectTarget) is { Length: > 0 } text ? text : StockUiTrade.SelectTargetHelp;
            if (TradeSubTarget?.Invoke(start, help, Confirm) == true) return;
            GordianLog.Info(LogCategories.Trade, TradeSubTarget == null
                ? "Trade has no target and no cursor in this session; posting \"Select a target to trade with.\"."
                : "No player or NPC around for Trade's cursor; posting \"Select a target to trade with.\".");
            PostTradeLine(StockUiTrade.SelectTarget);
        }

        /// <summary>
        /// Trade with a resolved target: a request waiting for us is accepted whoever the target is, else a player is asked,
        /// an NPC gets the hand-over window and anyone else is refused.
        /// </summary>
        private void TradeWith(StockUiOpenMenu from, StockUiTradeTarget target)
        {
            // A request that arrived while the cursor was up wins over the pick (retail on local LSB, 2026-12-03, #756, the
            // cursor confirmed on a third player; PROVISIONAL: confirmed on an NPC or yourself).
            if (TryAcceptWaitingRequest()) return;
            switch (target.Kind)
            {
                case StockUiTradeTargetKind.Npc:
                    // Retail refuses an NPC 6 yalms or more away and opens nothing (local LSB, 2026-12-03, #756: the
                    // hand-over at 5.9 yalms, "Target out of range." at 6.0 and 9.7), the player trade range.
                    if (TradeDistanceTo?.Invoke(target.ServerId) is { } distance && distance >= StockUiTrade.Range)
                    {
                        PostTradeLine(StockUiTrade.OutOfRange);
                        return;
                    }
                    // Over the menu Trade came from: it covers the command menu, which comes back when the window is
                    // cancelled (retail, 2026-12-03, #756: gone while the hand-over is open, back after Cancel).
                    OpenNpcTrade(from, target);
                    return;
                case StockUiTradeTargetKind.Player:
                    _ = RequestTradeAsync(target);
                    return;
                default:
                    PostTradeLine(StockUiTrade.CannotTradeTarget);
                    return;
            }
        }

        /// <summary>
        /// Accepts the request waiting for us (C2S 0x033 Start), with no prompt, whoever Trade was aimed at: retail on local
        /// LSB (2026-12-03, #756) accepted it from a third player's command menu and from the cursor confirmed on a third
        /// player. False when no request waits or a trade window is open. The menus stay open; the trade window opens over
        /// them (<see cref="OnTradeResult"/>).
        /// </summary>
        private bool TryAcceptWaitingRequest()
        {
            if (TradeWindow != null || Inventory is not { TradeRequesterServerId: > 0 and var requester } inventory) return false;
            // The requester is gone (out of sight or zoned): "Target out of range.", nothing sent, and the request is forgotten,
            // so the next Trade works as usual (retail on local LSB, 2026-12-04, #756, after the PR review: Caliper asked
            // Bevel and then ran 50+ yalms off, or zoned; Bevel's client printed nothing and sent nothing then, and its next
            // Trade printed the line, sent nothing, and the Trade after opened the cursor).
            if (TradeEntityPresent?.Invoke(requester) == false)
            {
                GordianLog.Info(LogCategories.Trade, $"The trade request of {requester} is from someone no longer here; forgetting it.");
                inventory.ClearTradeRequest();
                PostTradeLine(StockUiTrade.OutOfRange);
                return true;
            }
            string asker = TradeTargetOf?.Invoke(requester)?.Name ?? string.Empty;
            GordianLog.Info(LogCategories.Trade, $"Accepting the trade request of {asker} ({requester}).");
            _ = SendTradeAsync(() => TradeRespond?.Invoke(TradeClientKind.Start, 0));
            return true;
        }

        /// <summary>
        /// Asks a player to trade (C2S 0x032) and prints the offer. A request waiting for us and our own pending request
        /// never reach here: Trade accepts the one (<see cref="TryAcceptWaitingRequest"/>) and withdraws the other
        /// (<see cref="RunTradeCommand"/>) first.
        /// </summary>
        public async Task RequestTradeAsync(StockUiTradeTarget target)
        {
            if (TradeWindow != null) return;
            // The menus stay open and the client prints the offer itself (retail on local LSB, 2026-12-03, #756: "You offer
            // to trade with Caliper." with the command menu still up; no server packet carries the line).
            _tradeRequestedTo = target.ServerId;
            GordianLog.Info(LogCategories.Trade, $"Asking {target.Name} ({target.ServerId}, index {target.Index}) to trade.");
            if (await SendTradeAsync(() => TradeRequest?.Invoke(target.ServerId, target.Index)).ConfigureAwait(false)) NoticePosted?.Invoke(OfferText(target.Name));
            else _tradeRequestedTo = 0; // it never reached the server, so there is nothing to withdraw
        }

        /// <summary>
        /// Withdraws our pending request (C2S 0x033 Cancel). A send that fails leaves the request pending, as it still is on
        /// the server, so the next Trade tries the withdrawal again rather than asking anew (which LSB would refuse).
        /// </summary>
        private async Task WithdrawRequestAsync(uint pending)
        {
            _tradeRequestedTo = 0;
            GordianLog.Info(LogCategories.Trade, "Withdrawing our pending trade request (C2S 0x033 Cancel).");
            if (!await SendTradeAsync(() => TradeRespond?.Invoke(TradeClientKind.Cancel, 0)).ConfigureAwait(false)) _tradeRequestedTo = pending;
        }

        /// <summary>"You offer to trade with {name}." (ROM/165/73 #20, its <c>%s</c> the name), or the same line typed here when the table is not loaded.</summary>
        private string OfferText(string name) =>
            MenuNoticeText?.Invoke(StockUiTrade.OfferToTrade) is { Length: > 0 } format ? format.Replace("%s", name, StringComparison.Ordinal) : StockUiTrade.OfferFallback(name);

        /// <summary>S2C 0x021: "{name} wishes to trade with you."; Trade on that player accepts.</summary>
        public void OnTradeRequested(uint serverId, ushort index)
        {
            string name = TradeTargetOf?.Invoke(serverId)?.Name ?? string.Empty;
            PostTradeLine(StockUiTrade.WishesToTrade, name);
        }

        /// <summary>
        /// S2C 0x022: Start opens the trade window over the main or command menu still open from Trade, which it covers and
        /// which comes back when the trade closes (retail on local LSB, 2026-12-03, #756: after Cancel the command menu was
        /// back with its cursor on Trade), or as the root with other menus closed; Make / MakeCancel light or clear the
        /// partner's OK; Cancel, End and the errors close it with their line.
        /// </summary>
        public void OnTradeResult(TradeResultKind kind, uint serverId, ushort index)
        {
            if (kind == TradeResultKind.Start)
            {
                _tradeRequestedTo = 0;
                var partner = TradeTargetOf?.Invoke(serverId) ?? new StockUiTradeTarget(serverId, index, string.Empty, StockUiTradeTargetKind.Player);
                _closeMenusAfterTrade = false;
                var over = Top is { IsCommandMenu: true } or { Name: StockUiMenuEntries.MainMenu or StockUiMenuEntries.MainMenuPage2 } ? Top : null;
                if (over == null) CloseAll();
                OpenTradeWindow(over, partner with { ServerId = serverId, Index = index }, npc: false);
                return;
            }
            if (!StockUiTrade.Closes(kind))
            {
                OnTradeChanged();
                return;
            }
            if (serverId == _tradeRequestedTo) _tradeRequestedTo = 0;
            var window = TradeWindow;
            string name = window?.TradePartner.Name is { Length: > 0 } open ? open : TradeTargetOf?.Invoke(serverId)?.Name ?? string.Empty;
            if (window != null && !window.IsNpcTrade) CloseTradeWindow(window);
            int message = StockUiTrade.ResultMessage(kind);
            // The partner's client cancelled for the distance before ours saw it: the same line as ours (round 3, B3).
            if (kind == TradeResultKind.Cancel && OutOfTradeRange(serverId))
            {
                if (window == null) return; // ours already cancelled for it and printed the line
                message = StockUiTrade.OutOfRange;
            }
            if (message >= 0) PostTradeLine(message, name);
        }

        /// <summary>The offers changed (S2C 0x023 / 0x025 / 0x022): the open player trade window takes them.</summary>
        public void OnTradeChanged()
        {
            var window = TradeWindow;
            if (window == null || window.IsNpcTrade) return;
            lock (_sync) RefreshTrade(window);
            Changed?.Invoke();
        }

        /// <summary>
        /// The character or the partner moved: past <see cref="StockUiTrade.Range"/> the player trade cancels with "Target out
        /// of range." and C2S 0x033 Cancel, no prompt. The server never cancels for the distance (it only refuses to start or
        /// commit), so the client does (retail, round 3, 2026-11-01). PROVISIONAL: that retail sends 0x033 Cancel here.
        /// </summary>
        public void CheckTradeRange()
        {
            if (TradeWindow is not { IsNpcTrade: false } window || !OutOfTradeRange(window.TradePartner.ServerId)) return;
            // Our movement and the partner's updates arrive on different threads: one cancel per window.
            if (System.Threading.Interlocked.Exchange(ref _rangeCancelled, window) == window) return;
            CloseTradeWindow(window);
            GordianLog.Info(LogCategories.Trade, $"{window.TradePartner.Name} is out of range; cancelling the trade (C2S 0x033 Cancel).");
            PostTradeLine(StockUiTrade.OutOfRange);
            _ = SendTradeAsync(() => TradeRespond?.Invoke(TradeClientKind.Cancel, 0));
        }

        private bool OutOfTradeRange(uint serverId) => TradeDistanceTo?.Invoke(serverId) is { } distance && distance > StockUiTrade.Range;

        /// <summary>A zone change: the trade window closes (the server ends the trade) and requests are forgotten.</summary>
        public void CloseTrade()
        {
            _tradeRequestedTo = 0;
            // A request waiting for us is forgotten too, silently (retail on local LSB, 2026-12-04, #756: Bevel zoned with
            // Caliper's request waiting and its first Trade after opened the cursor); LSB sends nothing for it.
            Inventory?.ClearTradeRequest();
            if (TradeWindow is { } window) CloseTradeWindow(window);
        }

        /// <summary>
        /// Set when the command menu under a player trade window lost its target: the window stays (closing it would leave
        /// the server's trade open, as nothing would send C2S 0x033 Cancel), and the command menu closes with it.
        /// </summary>
        private volatile bool _closeMenusAfterTrade;

        /// <summary>
        /// Closes a trade window, bringing back the menu under it, unless that menu's target changed while the trade was open
        /// (<see cref="CloseCommandMenu"/>), in which case every menu closes. Returns whether the window was still open.
        /// </summary>
        private bool CloseTradeWindow(StockUiOpenMenu window)
        {
            bool open = Array.IndexOf(_open, window) >= 0;
            CloseMenu(window);
            if (_closeMenusAfterTrade)
            {
                _closeMenusAfterTrade = false;
                CloseAll();
            }
            return open;
        }

        /// <summary>Opens a trade window over <paramref name="parent"/> (null = as the root), the cursor on the first slot.</summary>
        private StockUiOpenMenu? OpenTradeWindow(StockUiOpenMenu? parent, StockUiTradeTarget partner, bool npc)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(npc ? StockUiTrade.NpcMenu : StockUiTrade.Menu, out var definition)) return null;
            var window = new StockUiOpenMenu(npc ? definition : StockUiTrade.WithPartnerSlots(definition), parent, Array.Empty<string>(), null)
            {
                IsTradeWindow = true,
                IsNpcTrade = npc,
                TradePartner = partner,
                TradeOwnName = TradeOwnName?.Invoke() ?? string.Empty,
                Inventory = Inventory,
                ItemLookup = ItemLookup,
                ItemOwner = this,
            };
            window.SelectedButtonId = 1;
            lock (_sync)
            {
                RefreshTrade(window);
                PushOpen(window);
            }
            GordianLog.Info(LogCategories.Trade, $"Trade window opened with {partner.Name} ({partner.ServerId}){(npc ? " (NPC)" : string.Empty)}.");
            Changed?.Invoke();
            return window;
        }

        /// <summary>The main menu's Trade on an NPC: the hand-over window (<c>handover</c>), sent as C2S 0x036 on OK.</summary>
        public StockUiOpenMenu? OpenNpcTrade(StockUiOpenMenu? parent, StockUiTradeTarget npc) => OpenTradeWindow(parent, npc, npc: true);

        /// <summary>A trade window's offers and the inventory beside it (under the lock).</summary>
        private void RefreshTrade(StockUiOpenMenu window)
        {
            if (!window.IsNpcTrade && Inventory is { } inventory)
            {
                var (mine, partner) = inventory.SnapshotTrade();
                var (slots, gil) = StockUiTrade.FromOffer(mine, v => v);
                var (partnerSlots, partnerGil) = StockUiTrade.FromOffer(partner, v => (v.ItemId, v.Count, (byte)0));
                // Any change to either offer withdraws both OKs (LandSandBoat's setSlot); the partner's comes from Core.
                if (!SameSlots(slots, window.TradeSlots) || gil != window.TradeGil || !SameSlots(partnerSlots, window.PartnerSlots) || partnerGil != window.PartnerGil)
                {
                    window.TradeAccepted = false;
                }
                window.TradeSlots = slots;
                window.TradeGil = gil;
                window.PartnerSlots = partnerSlots;
                window.PartnerGil = partnerGil;
                window.PartnerAccepted = inventory.TradePartnerAccepted;
            }
            window.CompanionRows = StockUiTrade.OfferRows(OrderedRows(ContainerId.Inventory), window.TradeSlots, ItemLookup, window.IsNpcTrade,
                window.TradePartner.Name, MenuMessageText);
        }

        private static bool SameSlots(StockUiTradeSlot?[] a, StockUiTradeSlot?[] b)
        {
            for (int i = 0; i < a.Length && i < b.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return a.Length == b.Length;
        }

        /// <summary>Confirm in a trade window; false when the top menu is not one.</summary>
        private bool TryActivateTrade(StockUiOpenMenu top, UiMenuButton button)
        {
            if (!top.IsTradeWindow) return false;
            int id = button.ButtonId;
            if (id == StockUiTrade.OkButton) AcceptTrade(top);
            else if (id == StockUiTrade.CancelButton) _ = CancelTradeAsync(top);
            else if (id == StockUiTrade.GilButton) OpenPriceSet(top, default, StockUiAuctionPriceFor.TradeGil, top.TradeGil);
            else if (id >= 1 && id <= StockUiTrade.SlotCount) ActivateTradeSlot(top, id - 1);
            return true;
        }

        /// <summary>
        /// Confirm on a slot: an empty one opens the item picker beside the window, a filled one is emptied (C2S 0x034 with
        /// count 0 to a player; PROVISIONAL, as the synthesis grid does it).
        /// </summary>
        private void ActivateTradeSlot(StockUiOpenMenu window, int index)
        {
            if (window.TradeSlots[index] is { } filled)
            {
                if (window.IsNpcTrade)
                {
                    lock (_sync)
                    {
                        window.TradeSlots[index] = null;
                        RefreshTrade(window);
                    }
                    Changed?.Invoke();
                }
                else
                {
                    _ = SendTradeAsync(() => TradeOffer?.Invoke(0, filled.ItemId, filled.InventorySlot, (byte)(index + 1)));
                }
                return;
            }
            var picker = new StockUiItemPicker(
                rows => StockUiTrade.OfferRows(rows, window.TradeSlots, ItemLookup, window.IsNpcTrade, window.TradePartner.Name, MenuMessageText),
                row => row.Count,
                (row, count) => PlaceTradeItem(window, index, row, count),
                StockUiTrade.HelpTitle(window.IsNpcTrade));
            OpenItemPicker(window, StockUiTrade.ListX, picker);
        }

        /// <summary>
        /// An item picked for a slot: the picker closes and the cursor stays on the slot (retail on local LSB, 2026-12-07,
        /// #913, both windows). To a player it goes out as C2S 0x034 and shows once the server's S2C 0x025 has it; with an
        /// NPC it fills the slot at once.
        /// </summary>
        private void PlaceTradeItem(StockUiOpenMenu window, int index, StockUiItemRow row, uint count)
        {
            foreach (var menu in _open)
            {
                if (ReferenceEquals(menu.Parent, window))
                {
                    CloseMenu(menu);
                    break;
                }
            }
            if (window.IsNpcTrade)
            {
                lock (_sync)
                {
                    window.TradeSlots[index] = new StockUiTradeSlot(row.ItemId, count, row.Slot);
                    RefreshTrade(window);
                }
            }
            GordianLog.Debug(LogCategories.Trade, $"Trade slot {index + 1}: {count} x {row.Name} (item {row.ItemId}, inventory slot {row.Slot}).");
            if (!window.IsNpcTrade) _ = SendTradeAsync(() => TradeOffer?.Invoke(count, row.ItemId, row.Slot, (byte)(index + 1)));
            Changed?.Invoke();
        }

        /// <summary>The gil amount chosen in the gil window: to a player as C2S 0x034 on trade slot 0, with an NPC kept for OK.</summary>
        private void SetTradeGil(StockUiOpenMenu? window, uint gil)
        {
            if (window is not { IsTradeWindow: true }) return;
            gil = Math.Min(gil, Gil);
            if (window.IsNpcTrade)
            {
                lock (_sync) window.TradeGil = gil;
                Changed?.Invoke();
                return;
            }
            _ = SendTradeAsync(() => TradeOffer?.Invoke(gil, StockUiTrade.GilItemId, 0, StockUiTrade.GilTradeIndex));
        }

        /// <summary>
        /// OK: with a player, C2S 0x033 Make with the trade counter (once until the trade changes); the trade completes when
        /// both have pressed it. With an NPC, C2S 0x036 with the offer, and every menu closes (main menu included).
        /// </summary>
        private void AcceptTrade(StockUiOpenMenu window)
        {
            if (window.IsNpcTrade)
            {
                var entries = StockUiTrade.NpcEntries(window.TradeSlots, window.TradeGil);
                if (entries.Length == 0) return;
                var npc = window.TradePartner;
                GordianLog.Info(LogCategories.Trade, $"Trading {entries.Length} entries to {npc.Name} ({npc.ServerId}).");
                CloseAll(); // the main menu too, so the next Confirm goes to the NPC's event (round 3, B3)
                _ = SendTradeAsync(() => NpcTrade?.Invoke(npc.ServerId, npc.Index, entries));
                return;
            }
            if (window.TradeAccepted) return;
            ushort counter = Inventory?.TradeCounter ?? 0;
            lock (_sync) window.TradeAccepted = true;
            Changed?.Invoke();
            _ = SendTradeAsync(() => TradeRespond?.Invoke(TradeClientKind.Make, counter));
        }

        /// <summary>
        /// The Cancel button: closes the window, bringing back the menu under it, and with a player sends C2S 0x033 Cancel at
        /// once, with no prompt (retail on local LSB, 2026-12-03, #756; it used to ask "Cancel trade transaction?").
        /// </summary>
        internal async Task CancelTradeAsync(StockUiOpenMenu window)
        {
            // Already closed by the server's answer (S2C 0x022) on the network thread: nothing left to cancel.
            if (!CloseTradeWindow(window) || window.IsNpcTrade) return;
            GordianLog.Info(LogCategories.Trade, $"Cancelling the trade with {window.TradePartner.Name} (C2S 0x033 Cancel).");
            await SendTradeAsync(() => TradeRespond?.Invoke(TradeClientKind.Cancel, 0)).ConfigureAwait(false);
        }

        /// <summary>
        /// The Cancel key on a trade window only moves the cursor to its Cancel button, and does nothing more once it is
        /// there; Confirm on the button cancels (retail on local LSB, 2026-12-03, #756: a second Escape left the window open
        /// and sent nothing). False when the top is not a trade window.
        /// </summary>
        private bool TryCancelTrade()
        {
            if (Top is not { IsTradeWindow: true } window) return false;
            if (window.SelectedButtonId == StockUiTrade.CancelButton) return true;
            lock (_sync) window.SelectedButtonId = StockUiTrade.CancelButton;
            Changed?.Invoke();
            return true;
        }

        /// <summary>Sends a trade packet; false (with a notice posted) when the session has no sender or the send failed.</summary>
        private async Task<bool> SendTradeAsync(Func<Task?> send)
        {
            try
            {
                var task = send();
                if (task == null)
                {
                    NoticePosted?.Invoke("Trade is not available in this session.");
                    return false;
                }
                await task.ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Trade, $"Trade packet failed: {ex.Message}");
                NoticePosted?.Invoke($"Trade failed: {ex.Message}");
                return false;
            }
        }
    }
}

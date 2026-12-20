// src/Gordian.Engine/Ui/StockUiMenuController.Items.cs
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>Whom an item is used on: the entity's server id, target index and name.</summary>
    public readonly record struct StockUiItemTarget(uint ServerId, ushort TargetIndex, string Name);

    public sealed partial class StockUiOpenMenu
    {
        /// <summary>Which window an item list (<see cref="StockUiItems.ListMenu"/>) belongs to; null for other menus.</summary>
        public StockUiItemListKind? ItemListKind { get; init; }

        public bool IsItemList => ItemListKind != null;

        /// <summary>The container an item list shows (the Equipment list's storage changes with Storage Options).</summary>
        public ContainerId ItemContainer { get; internal set; }

        /// <summary>The equipment slot the Equipment list is for.</summary>
        public EquipSlotId ItemEquipSlot { get; init; }

        /// <summary>An item list's rows, parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiItemRow> ItemRows { get; internal set; } = Array.Empty<StockUiItemRow>();

        /// <summary>The item list row under the cursor, if any.</summary>
        public StockUiItemRow? SelectedItemRow
        {
            get
            {
                int index = EntryIndex(SelectedButtonId);
                var rows = ItemRows;
                return index >= 0 && index < rows.Count ? rows[index] : null;
            }
        }

        /// <summary>
        /// Rows drawn beside a window without taking the cursor: the inventory right of the Recycling Bin, the storage's
        /// equipment right of the Equipment grid (retail captures, 2026-10-11).
        /// </summary>
        public IReadOnlyList<StockUiItemRow> CompanionRows { get; internal set; } = Array.Empty<StockUiItemRow>();

        /// <summary>The target an Items window opened from the target command menu uses its items on; null from the main menu.</summary>
        public StockUiTargetContext? ItemTarget { get; init; }

        /// <summary>The row the Use / Drop window (<see cref="StockUiItems.ActionMenu"/>) acts on; null for other menus.</summary>
        public StockUiItemRow? ItemAction { get; init; }

        /// <summary>The row a Drop (or, with <see cref="ItemRestore"/>, a Recycling Bin restore) quantity prompt is for.</summary>
        public StockUiItemRow? ItemDropRow { get; init; }

        /// <summary>Whether the quantity prompt restores a Recycling Bin item rather than dropping one.</summary>
        public bool ItemRestore { get; init; }

        /// <summary>Whether the quantity prompt moves part of a View House stack to the other list (#23).</summary>
        public bool ItemStorageMove { get; init; }

        /// <summary>The main menu Items window's options (<see cref="StockUiItems.OptionsMenu"/>: Auto / Manual / Recycle Bin).</summary>
        public bool IsItemOptions { get; init; }

        /// <summary>Auto-sort's Yes / No (<see cref="StockUiItems.SortConfirmMenu"/>).</summary>
        public bool IsSortConfirm { get; init; }

        /// <summary>The row a Drop's Yes / No (<see cref="StockUiItems.SortConfirmMenu"/>, as retail's) is for; null for other menus.</summary>
        public StockUiItemRow? ItemDropConfirm { get; init; }

        /// <summary>How many of <see cref="ItemDropConfirm"/> the Yes drops.</summary>
        public uint ItemDropCount { get; init; }

        /// <summary>The Equipment list's storage choice (<see cref="StockUiItems.EquipStorageMenu"/>).</summary>
        public bool IsEquipStorageMenu { get; init; }

        /// <summary>The Equipment window's slot grid (<see cref="StockUiItems.EquipmentMenu"/>).</summary>
        public bool IsEquipment { get; init; }

        /// <summary>The storage the Equipment grid's companion list shows.</summary>
        public ContainerId EquipContainer { get; internal set; }

        /// <summary>The inventory the Equipment grid shows the worn items of.</summary>
        public InventoryState? Inventory { get; init; }

        /// <summary>The stats side the Equipment window draws (<see cref="StockUiItems.StatsMenu"/>).</summary>
        public Func<StockUiCharacterStats?>? CharacterStats { get; init; }

        /// <summary>The Items list is in Manual sort: the first Confirm picks the item to move, the second its place.</summary>
        public bool IsManualSort { get; internal set; }

        /// <summary>The entry index of the item picked to move in Manual sort; null before the first pick.</summary>
        public int? ManualSortFrom { get; internal set; }

        internal StockUiMenuController? ItemOwner { get; init; }

        /// <summary>Whether the Equipment grid has its item list open over it (the list then takes the cursor and the description).</summary>
        public bool IsListOpen => ItemOwner?.HasChild(this, m => m.IsItemList) == true;

        /// <summary>
        /// The main menu's Items list, its options and Use / Drop draw no cursor while a window over them takes input: no
        /// pointer, and on the list no slot box or highlight bar either (retail on local LSB, 2026-12-11, #1090). The
        /// Equipment window's list under its storage choice shows none either (#1091, same day), nor do the synthesis material
        /// list under its "No. of Items", that count prompt, and the History grid while the History list has the cursor
        /// (retail on local LSB, 2026-12-12, #1156). The synthesis grid shows none under its material list or count prompt
        /// either: only the slot's orange marks it (retail on local LSB, 2026-12-14, #1255).
        /// </summary>
        public bool HidesItemCursor =>
            ((ItemListKind == StockUiItemListKind.Items || (IsItemOptions || ItemAction != null) && Parent is { ItemListKind: StockUiItemListKind.Items }
                    || ItemListKind == StockUiItemListKind.Equipment && EquipSetNumber == 0 || IsSynthesisGrid)
                && ItemOwner is { } owner && !ReferenceEquals(owner.Top, this))
            || (ItemListKind == StockUiItemListKind.SynthesisMaterials && ShowsQuantity) || SynthesisPickRow != null;

        /// <summary>A History grid with the History list beside it taking the cursor.</summary>
        private bool ShowsHistoryList => IsSynthesisHistory && ItemOwner?.HasChild(this, m => m.ItemListKind == StockUiItemListKind.SynthesisHistory) == true;

        /// <summary>
        /// The options under Auto's question show no chosen option either: Auto goes back to its plain look (retail on local
        /// LSB, 2026-12-11, #1090). Use / Drop under Drop's question keeps Drop's orange. The History grid's OK is not drawn
        /// selected while the History list beside it has the cursor (retail on local LSB, 2026-12-12, #1156).
        /// </summary>
        public bool HidesItemSelection => (IsItemOptions && ItemOwner?.HasChild(this, m => m.IsSortConfirm) == true) || ShowsHistoryList;

        /// <summary>The help bar this window draws: only the item list or grid nearest the top of the stack draws one.</summary>
        public StockUiItemHelpBar? ItemHelpBar => ItemOwner?.ItemHelpBarFor(this);

        /// <summary>A menu help text (ROM/165/75) by id, null when the table is not loaded.</summary>
        public string? ItemHelpText(int id) => ItemOwner?.MenuHelpText?.Invoke(id);

        /// <summary>An Items or Equipment window: drawn at its own place rather than following the root.</summary>
        public bool IsItemWindow => IsItemList || ItemAction != null || ItemDropRow != null || IsItemOptions || IsSortConfirm || ItemDropConfirm != null || IsEquipStorageMenu || IsEquipment
            || IsSynthesisGrid || IsSynthesisOptions || IsTradeWindow || IsMannequinWindow || IsDeliveryWindow;

        /// <summary>The item worn in the slot a grid button shows (0 when empty or not the Equipment grid).</summary>
        public ushort EquippedItemIn(int buttonId) => IsEquipment ? WornPiece(buttonId).ItemId : (ushort)0;

        /// <summary>
        /// The Mog Wardrobe the item worn in a grid button's slot is worn from (1-8, drawn at its icon's top right), or 0 for one
        /// worn from the inventory, an empty slot or another window (#1091, retail on local LSB 2026-12-11).
        /// </summary>
        public int WornWardrobeIn(int buttonId) => IsEquipment && WornPiece(buttonId) is { ItemId: not 0 } worn ? StockUiItems.WardrobeNumber(worn.Container) : 0;

        /// <summary>The item worn in the slot a grid button shows, and where it is (none when empty).</summary>
        private DescribedInstance WornPiece(int buttonId) =>
            StockUiCheck.TryGetSlot(buttonId, out var slot) && StockUiItems.EquippedItem(Inventory, slot) is { } worn
                ? new(worn.ItemId, DescribedOrigin.Own, worn.Container, worn.Slot)
                : default;

        /// <summary>
        /// The item whose description the window shows in the item info window (#418: one source for every window that has
        /// one, <see cref="Described"/>): an item list's row under the cursor, the Equipment, Equipment Sets, mannequin, synthesis
        /// or trade grid's slot, the check window's slot, the Treasure Pool's, shop's or Auction House's row, an event query's
        /// option that names an item, or the item an event shows (<see cref="EventItem"/>); 0 for none.
        /// </summary>
        public ushort DescribedItem => Described().ItemId;

        /// <summary>Whose item <see cref="DescribedItem"/> is, and so where its own data (extra data, bag) is read.</summary>
        private enum DescribedOrigin : byte
        {
            /// <summary>Known by id only (the Treasure Pool, shops, the Auction House, a synthesis recipe's result).</summary>
            None,

            /// <summary>One of our items: <see cref="DescribedInstance.Container"/> and <see cref="DescribedInstance.Slot"/>.</summary>
            Own,

            /// <summary>The checked player's: equipment slot <see cref="DescribedInstance.Slot"/> of the check.</summary>
            Checked,

            /// <summary>The trade partner's: trade slot <see cref="DescribedInstance.Slot"/> of their offer.</summary>
            Partner,

            /// <summary>The delivery box's: slot <see cref="DescribedInstance.Slot"/> of the box shown.</summary>
            Delivery,
        }

        /// <summary>The described item and where it is (<see cref="Described"/>).</summary>
        private readonly record struct DescribedInstance(ushort ItemId, DescribedOrigin Origin = DescribedOrigin.None, ContainerId Container = default, byte Slot = 0);

        /// <summary>
        /// The item each kind of window describes and where it is: the one place a window says what its item info window
        /// shows (<see cref="DescribedItem"/>, <see cref="DescribedItemMarks"/>).
        /// </summary>
        private DescribedInstance Described()
        {
            int button = SelectedButtonId;
            if (IsItemList)
            {
                return SelectedItemRow is { IsStorageOptions: false } row ? new(row.ItemId, DescribedOrigin.Own, row.Container, row.Slot) : default;
            }
            if (IsSynthesisGrid)
            {
                // A slot's material. OK and Cancel describe nothing, a chosen History recipe's too: retail empties the item info
                // under the grid once a recipe is chosen (local LSB, 2026-12-12, #1255).
                return button is >= 1 and <= StockUiSynthesis.SlotCount && SynthesisSlots[button - 1] is { } s
                    ? new(s.ItemId, DescribedOrigin.Own, ContainerId.Inventory, s.InventorySlot)
                    : default;
            }
            if (IsTradeWindow)
            {
                if (button is >= 1 and <= StockUiTrade.SlotCount && TradeSlots[button - 1] is { } mine)
                {
                    return new(mine.ItemId, DescribedOrigin.Own, ContainerId.Inventory, mine.InventorySlot);
                }
                // The partner's offer is keyed by trade slot, one above the window's index (StockUiTrade.FromOffer).
                return StockUiTrade.IsPartnerSlot(button, out int i) && PartnerSlots[i] is { } theirs
                    ? new(theirs.ItemId, DescribedOrigin.Partner, Slot: (byte)(i + 1))
                    : default;
            }
            if (IsDeliveryWindow) return DescribedDelivery is { } parcel ? new(parcel.ItemId, DescribedOrigin.Delivery, Slot: (byte)parcel.Slot) : default;
            if (IsEquipSetGrid) return EquipSetPiece(button);
            if (IsEquipment) return WornPiece(button);
            if (IsMannequinWindow) return MannequinPiece(button);
            if (IsCheck)
            {
                return Check is { } check && StockUiCheck.TryGetSlot(button, out var checkedSlot)
                    ? new(check.Info.ItemIn(checkedSlot), DescribedOrigin.Checked, Slot: (byte)checkedSlot)
                    : default;
            }
            if (IsQuery)
            {
                // An event query's option that names an item (the Sparks exchange's rows, #1033); 0 for the others.
                int index = EntryIndex(button);
                return new(index >= 0 && index < QueryOptions.Count ? QueryOptions[index].ItemId : (ushort)0);
            }
            if (EventItem != 0) return new(EventItem);
            return new(IsTreasureList ? SelectedTreasureRow?.ItemId ?? 0
                : IsShopList ? SelectedShopRow?.ItemId ?? 0
                : IsAuctionList ? SelectedAuctionRow?.ItemId ?? 0
                : AuctionView == StockUiAuctionView.History ? AuctionItem.ItemId
                : (ushort)0);
        }

        /// <summary>
        /// The stack size the item info window draws over <see cref="DescribedItem"/>'s icon when the window describes a
        /// stack (an Auction House row or price history of a stack, and the bid question under it: retail's image-27 shows
        /// "12" on the Fire crystal, #464); null otherwise.
        /// </summary>
        public int? DescribedStackCount =>
            IsAuctionList ? SelectedAuctionRow is { Stack: true } row ? row.StackSize : null
            : AuctionView == StockUiAuctionView.History && AuctionItem.Stack ? AuctionItem.StackSize
            : null;

        /// <summary>
        /// The linkshell colour <see cref="DescribedItem"/>'s icon takes in the item info window: an item list's linkpearl,
        /// sack or shell row's (#490 round 6, as its row's icon); 0 for anything else.
        /// </summary>
        public ushort DescribedLinkshellColor => IsItemList && SelectedItemRow is { IsStorageOptions: false } row ? row.LinkshellColor : (ushort)0;

        /// <summary>
        /// The marks the item info window draws for <see cref="DescribedItem"/> (#657, <see cref="StockUiItemDescription.Marks"/>):
        /// Alt, Rare and Ex from its flags in every window; Tmp for an item in the Temporary Items bag; Aug from the item's
        /// extra data where the window knows the item itself (ours in the item lists, Equipment, Equipment Sets, the
        /// mannequins, the synthesis grid and our side of a trade; the trade partner's; the checked player's), with the
        /// added Ex for ours only. The Treasure Pool, shops and the Auction House know the item by id, so they show no Aug.
        /// </summary>
        public StockUiItemMarks DescribedItemMarks
        {
            get
            {
                var described = Described();
                if (described.ItemId == 0 || ItemLookup?.Invoke(described.ItemId) is not { } record) return StockUiItemMarks.None;
                var extData = ExtDataOf(described);
                byte augmentKind = StockUiItems.AugmentKindOf(extData);
                bool own = described.Origin == DescribedOrigin.Own;
                bool temporary = described.Origin == DescribedOrigin.Own && described.Container == ContainerId.TempItems;
                return StockUiItemDescription.Marks(record, augmentKind, temporary, own);
            }
        }

        /// <summary>The trade partner's item extra data as read for one offer and trade slot (<see cref="ExtDataOf"/>).</summary>
        private sealed record PartnerExtDataRead(StockUiTradeSlot?[]? Offer, byte Slot, ItemExtData ExtData);

        /// <summary>
        /// The trade partner's item extra data last read; null before the first. The render thread and the UI thread both read it,
        /// so it is replaced whole and read once (#828).
        /// </summary>
        private PartnerExtDataRead? _partnerExtData;

        /// <summary>
        /// The described item's 24 bytes of extra data (its augments, #657, #800): ours from the inventory, the trade partner's
        /// from their offer, the checked player's from the check packet; all 0 where the window knows the item by id only.
        /// </summary>
        private ItemExtData ExtDataOf(DescribedInstance described)
        {
            var inventory = ItemOwner?.Inventory ?? Inventory;
            switch (described.Origin)
            {
                case DescribedOrigin.Checked:
                    return Check is { } check ? check.Info.ExtDataIn((EquipSlotId)described.Slot) : default;
                case DescribedOrigin.Partner:
                    // Read once per offer and slot: PartnerSlots is a new array on every trade refresh. The read is a copy
                    // taken under the inventory's lock, since the network thread changes the offer as S2C 0x023 arrives.
                    var offer = PartnerSlots;
                    var read = _partnerExtData;
                    if (read == null || !ReferenceEquals(read.Offer, offer) || read.Slot != described.Slot)
                    {
                        var extData = inventory != null && inventory.SnapshotTrade().Partner.TryGetValue(described.Slot, out var theirs) && theirs.ItemId == described.ItemId
                            ? ItemExtData.From(theirs.ExtData) : default;
                        _partnerExtData = read = new PartnerExtDataRead(offer, described.Slot, extData);
                    }
                    return read.ExtData;
                case DescribedOrigin.Delivery:
                    return DescribedDelivery is { } parcel && parcel.ItemId == described.ItemId ? ItemExtData.From(parcel.ExtData) : default;
                case DescribedOrigin.Own:
                    // The item must still be the one described (a slot can change under a window between refreshes).
                    return inventory != null && ItemAt(inventory, described.Container, described.Slot) is { } item && item.ItemId == described.ItemId
                        ? ItemExtData.From(item.ExtData) : default;
                default:
                    return default;
            }
        }

        private static InventoryItem? ItemAt(InventoryState inventory, ContainerId container, byte slot) =>
            inventory.TryGetItem(container, slot, out var item) ? item : null;

        /// <summary>
        /// The live footer of the described enchanted equipment (<see cref="StockUiItems.UseFooter"/>: charges left and the
        /// countdown) and its colour by the charges left (#892), for an item list's row or the Equipment grid's slot; null for
        /// anything else (the page's own footer).
        /// </summary>
        public StockUiUseFooter? DescribedUseFooter(DateTime utcNow)
        {
            if (IsItemList)
            {
                if (SelectedItemRow is not { IsStorageOptions: false, UsableWhileWorn: true } row || ItemLookup?.Invoke(row.ItemId) is not { } known) return null;
                return new StockUiUseFooter(StockUiItems.UseFooter(known, row.ChargesLeft, row.UseReadyAtUtc, utcNow, row.Equipped),
                    StockUiItems.UseFooterTone(known, row.ChargesLeft));
            }
            if (!IsEquipment || !StockUiCheck.TryGetSlot(SelectedButtonId, out var slot) || Inventory is not { } inventory) return null;
            if (StockUiItems.EquippedItem(inventory, slot) is not { } item || ItemLookup?.Invoke(item.ItemId) is not { } record
                || StockUiItems.IsUsable(record) || !StockUiItems.IsUsableEquipment(record)) return null;
            var ready = StockUiItems.UsableAtUtc(record, item.ExtData, inventory.GetEquippedAtUtc(slot), utcNow, ItemOwner?.Clock);
            int charges = StockUiItems.ChargesLeft(record, item.ExtData);
            return new StockUiUseFooter(StockUiItems.UseFooter(record, charges, ready, utcNow), StockUiItems.UseFooterTone(record, charges));
        }

        /// <summary>
        /// Whether <see cref="DescribedItem"/> is one we wear: an item list's equipped row, or the Equipment grid's slot. Retail
        /// draws its name green in the item info window (#892: the Chocobo beret and Chrono bullet, local LSB, 2026-12-07).
        /// </summary>
        public bool DescribedItemWorn =>
            IsItemList ? SelectedItemRow is { IsStorageOptions: false, Equipped: true }
            : IsEquipment && DescribedItem != 0;

        /// <summary>
        /// The description pages built for one item, its extra data and the font measure they were wrapped with
        /// (<see cref="DescriptionPages"/>).
        /// </summary>
        private sealed record DescriptionBuild(ushort ItemId, ItemExtData ExtData, Func<string, float>? Measure, IReadOnlyList<StockUiItemDescriptionPage> Pages);

        /// <summary>
        /// The last description built; null before the first. The render thread (the item info windows) and the UI thread (a page
        /// turn) both build it, so it is replaced whole and read once: a reader never pairs one item's key with another's pages
        /// (#828).
        /// </summary>
        private DescriptionBuild? _descriptionBuild;

        /// <summary>
        /// The description pages of <see cref="DescribedItem"/> (empty without an item or its record), its augment page last
        /// (#800), built once per item and extra data (and again when the HUD's font measure arrives) rather than on every read.
        /// An item <see cref="ItemLookup"/> has no record for stays empty until the item changes: the lookup is fixed for the
        /// window's life and reads the install's item tables, so its answer for an id does not change. Until #863 an empty
        /// build was rebuilt on every read, which the item info windows do every frame.
        /// </summary>
        public IReadOnlyList<StockUiItemDescriptionPage> DescriptionPages => CurrentDescription().Pages;

        /// <summary>The build of <see cref="DescribedItem"/>'s description: the last one when it is still that item's, else a new one.</summary>
        private DescriptionBuild CurrentDescription()
        {
            var described = Described();
            ushort id = described.ItemId;
            var extData = ExtDataOf(described);
            var measure = StockUiItemDescription.FontMeasure;
            var build = _descriptionBuild;
            if (build == null || build.ItemId != id || build.ExtData != extData || !ReferenceEquals(build.Measure, measure))
            {
                // Two threads may build at once; each builds from what it read and publishes in one write, so the later write
                // wins and is whole.
                _descriptionBuild = build = new DescriptionBuild(id, extData, measure, BuildDescription(id, extData, measure));
            }
            return build;
        }

        /// <summary>The description pages of item <paramref name="id"/> with <paramref name="extData"/>, wrapped by <paramref name="measure"/>.</summary>
        private IReadOnlyList<StockUiItemDescriptionPage> BuildDescription(ushort id, ItemExtData extData, Func<string, float>? measure)
        {
            if (id == 0 || ItemLookup?.Invoke(id) is not { } record) return Array.Empty<StockUiItemDescriptionPage>();
            var augments = StockUiAugments.Describe(record, extData, measure);
            if (augments.Unknown > 0)
            {
                GordianLog.Debug(LogCategories.Item, $"Item {id}: {augments.Unknown} augment id(s) or index(es) no table knows; extra data {Convert.ToHexString(extData[..12])}.");
            }
            return StockUiItemDescription.Pages(record, measure, augments);
        }

        /// <summary>A turned description: the item it was turned for and the page (<see cref="DescriptionPage"/>).</summary>
        private sealed record DescriptionTurn(ushort ItemId, int Page);

        /// <summary>
        /// The description's turned page; null on the first page. Turned on the UI thread and read on the render thread, so it is
        /// replaced whole (#828).
        /// </summary>
        private DescriptionTurn? _descriptionTurn;

        /// <summary>
        /// The description page shown (0 = the first); it goes back to the first whenever the cursor moves or the described
        /// item changes.
        /// </summary>
        public int DescriptionPage => PageOf(_descriptionTurn, DescribedItem);

        /// <summary>The page <paramref name="turn"/> shows of item <paramref name="item"/>'s description: 0 when it was turned for another.</summary>
        private static int PageOf(DescriptionTurn? turn, ushort item) => turn != null && turn.ItemId == item ? turn.Page : 0;

        /// <summary>The page of <see cref="DescriptionPages"/> shown, null when there is no description.</summary>
        public StockUiItemDescriptionPage? ShownDescriptionPage
        {
            get
            {
                var build = CurrentDescription();
                var pages = build.Pages;
                return pages.Count == 0 ? null : pages[Math.Clamp(PageOf(_descriptionTurn, build.ItemId), 0, pages.Count - 1)];
            }
        }

        /// <summary>Turns the description to its next page, wrapping; false when it has one page.</summary>
        internal bool NextDescriptionPage()
        {
            var build = CurrentDescription();
            int count = build.Pages.Count;
            if (count <= 1) return false;
            _descriptionTurn = new DescriptionTurn(build.ItemId, (PageOf(_descriptionTurn, build.ItemId) + 1) % count);
            return true;
        }

        /// <summary>Back to the description's first page (the cursor moved).</summary>
        private void ResetDescriptionPage() => _descriptionTurn = null;
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>Sends C2S 0x037 (use an item: target id and index, container, slot).</summary>
        public Func<uint, ushort, ContainerId, byte, Task>? ItemUse { get; set; }

        /// <summary>Sends C2S 0x028 (drop: container, slot, count).</summary>
        public Func<ContainerId, byte, uint, Task>? ItemDrop { get; set; }

        /// <summary>Sends C2S 0x029 (move: count, from container and slot, to container and slot).</summary>
        public Func<uint, ContainerId, byte, ContainerId, byte, Task>? ItemMove { get; set; }

        /// <summary>Sends C2S 0x050 (equip: item index, 0 to unequip; slot; container).</summary>
        public Func<byte, EquipSlotId, ContainerId, Task>? ItemEquip { get; set; }

        /// <summary>Sends C2S 0x03A (merge a container's stacks; Auto-sort).</summary>
        public Func<ContainerId, Task>? ItemSort { get; set; }

        /// <summary>
        /// Whom an item with these valid targets (<see cref="StockUiItems.TargetSelf"/> ...) is used on without the sub-target
        /// cursor: the command menu's target when the Items window was opened from it, else the session's choice; an error
        /// message when none fits.
        /// </summary>
        public Func<ushort, StockUiTargetContext?, (StockUiItemTarget? Target, string? Error)>? ItemUseTarget { get; set; }

        /// <summary>
        /// Starts the sub-target cursor (retail's &lt;st&gt;) for an item that can be used on others (the maintainer's retail
        /// check, 2026-10-11: a Potion goes to the sub-target cursor). Arguments: the row (container, slot), the item's
        /// valid targets and the help bar's line under "Items" (<see cref="ItemSubTargetHelp"/>); true when the cursor
        /// started (the menus then close). Without it, <see cref="ItemUseTarget"/> picks the target.
        /// </summary>
        public Func<StockUiItemRow, ushort, string, bool>? ItemSubTarget { get; set; }

        /// <summary>
        /// The help bar's line over an item's sub-target cursor: "Select target to use item on." (help 4) from the main menu's
        /// Items, none from the command menu's (retail on local LSB, 2026-12-11, #1090: "Items" over an empty line).
        /// </summary>
        private string ItemSubTargetHelp(StockUiOpenMenu list) => list.ItemListKind == StockUiItemListKind.Usable ? string.Empty
            : MenuHelpText?.Invoke(StockUiItems.HelpSelectTargetToUseItem) is { Length: > 0 } line ? line : StockUiItems.SelectTargetToUseItem;

        /// <summary>The main job and level the Equipment list checks items against.</summary>
        public Func<StockUiEquipCharacter>? EquipCharacter { get; set; }

        /// <summary>The Equipment window's stats side.</summary>
        public Func<StockUiCharacterStats?>? CharacterStats { get; set; }

        /// <summary>The menu help text table (ROM/165/75) by id, for the item windows' help bar; set by the HUD.</summary>
        public Func<int, string?>? MenuHelpText { get; set; }

        /// <summary>The menu window title table (ROM/165/76) by id, for the help bar's title box (#313); set by the HUD.</summary>
        public Func<int, string?>? MenuTitleText { get; set; }

        /// <summary>A client message for the log in the error colour (a crystal used with a full inventory).</summary>
        public event Action<string>? ErrorPosted;

        /// <summary>The client's own order of a container's items (auto / manual sort), as slots; kept for the session.</summary>
        private readonly Dictionary<ContainerId, List<byte>> _itemOrder = new();

        /// <summary>
        /// Where the main menu Items list's options last had the cursor: they open there again, after closing the Items window
        /// too (retail on local LSB, 2026-12-11, #1090).
        /// </summary>
        private int _lastItemOptionsButton = StockUiItems.AutoSortButton;

        /// <summary>The Equipment grid's last slot and the Items list's last place, remembered as retail keeps the cursor.</summary>
        private int _lastEquipButton = 1;
        private (int First, int Selected) _lastItemsPlace = (0, 1);

        /// <summary>Whether a menu opened over <paramref name="parent"/> (directly) matches.</summary>
        internal bool HasChild(StockUiOpenMenu parent, Func<StockUiOpenMenu, bool> match)
        {
            foreach (var menu in _open)
            {
                if (ReferenceEquals(menu.Parent, parent) && match(menu)) return true;
            }
            return false;
        }

        /// <summary>
        /// Opens the Items window (#351) over <paramref name="parent"/>. From the main menu it lists the inventory; from the
        /// target command menu (<paramref name="target"/> set) only the usable items, which Confirm uses at once (the
        /// maintainer's retail captures, 2026-10-11). Returns the list, or null when the UI is not loaded.
        /// </summary>
        public StockUiOpenMenu? OpenItems(StockUiOpenMenu? parent, StockUiTargetContext? target = null)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiItems.ListMenu, out var definition)) return null;
            bool usable = target != null;
            var menu = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                ItemListKind = usable ? StockUiItemListKind.Usable : StockUiItemListKind.Items,
                ItemContainer = ContainerId.Inventory,
                ItemTarget = target,
                ItemLookup = ItemLookup,
                ItemOwner = this,
            };
            lock (_sync)
            {
                FillItemRows(menu);
                if (!usable)
                {
                    int maxFirst = Math.Max(0, menu.Rows.Count - menu.VisibleRows);
                    menu.FirstRow = Math.Clamp(_lastItemsPlace.First, 0, maxFirst);
                    menu.ScrollFrom = menu.FirstRow;
                    menu.SelectedButtonId = Math.Clamp(_lastItemsPlace.Selected, 1, Math.Max(1, Math.Min(menu.VisibleRows, menu.Rows.Count - menu.FirstRow)));
                }
                else
                {
                    menu.SelectedButtonId = 1;
                }
                PushOpen(menu);
            }
            Changed?.Invoke();
            return menu;
        }

        /// <summary>
        /// Opens the Equipment window (#352) over <paramref name="parent"/>: the slot grid with the worn items' icons, the stats
        /// side and the storage's equipment beside it, the cursor on the slot last chosen; asks for the status as retail does
        /// (<see cref="ClientStatusRequested"/>). Returns it, or null when the UI is not loaded.
        /// </summary>
        public StockUiOpenMenu? OpenEquipment(StockUiOpenMenu? parent)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiItems.EquipmentMenu, out var definition)) return null;
            var grid = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null)
            {
                IsEquipment = true,
                Inventory = Inventory,
                ItemLookup = ItemLookup,
                CharacterStats = CharacterStats,
                EquipContainer = ContainerId.Inventory,
                ItemOwner = this,
            };
            grid.SelectedButtonId = definition.FindButton(_lastEquipButton) != null ? _lastEquipButton : FirstSelectable(definition);
            ClientStatusRequested?.Invoke();
            lock (_sync)
            {
                grid.CompanionRows = StockUiItems.EquipRows(Inventory, grid.EquipContainer, null, ItemLookup, Character(), SortType);
                PushOpen(grid);
            }
            Changed?.Invoke();
            return grid;
        }

        private void PushOpen(StockUiOpenMenu menu)
        {
            var open = new StockUiOpenMenu[_open.Length + 1];
            Array.Copy(_open, open, _open.Length);
            open[^1] = menu;
            _open = open;
        }

        private static int VisibleRowsOf(UiMenuDefinition definition)
        {
            int visible = 0;
            foreach (var button in definition.Buttons)
            {
                if (IsSelectable(button)) visible++;
            }
            return visible;
        }

        private StockUiEquipCharacter Character() => EquipCharacter?.Invoke() ?? default;

        /// <summary>A container's rows in the client's order (auto / manual sort).</summary>
        private List<StockUiItemRow> OrderedRows(ContainerId container, bool usableOnly = false)
        {
            var rows = StockUiItems.Rows(Inventory, container, ItemLookup, usableOnly, Clock);
            StockUiItems.ApplyOrder(rows, _itemOrder.TryGetValue(container, out var order) ? order : null);
            return rows;
        }

        /// <summary>
        /// The inventory's rows with the temporary items (container 3) put first, as retail lists them at the top of the
        /// main menu's and the command menu's Items lists (#596). They keep their own container, so Use sends it in C2S 0x037
        /// and Drop in 0x028; they are in slot order and take no part in the inventory's sort.
        /// </summary>
        private List<StockUiItemRow> WithTemporaryItems(List<StockUiItemRow> inventoryRows, bool usableOnly)
        {
            var rows = StockUiItems.Rows(Inventory, ContainerId.TempItems, ItemLookup, usableOnly);
            if (rows.Count == 0) return inventoryRows;
            rows.AddRange(inventoryRows);
            return rows;
        }

        /// <summary>
        /// The command menu's Items list: the temporary items, the inventory's usable items (enchanted equipment while worn), then
        /// the enchanted equipment worn from the Mog Wardrobes (the maintainer's retail check, round 1, 2026-11-22: a Living
        /// Bullet Pouch equipped from a wardrobe is listed to use it; where in the list is not checked). Retail lists the same
        /// items whoever the target is (round 1: #625's per-target filter was wrong and is gone).
        /// </summary>
        private List<StockUiItemRow> CommandMenuRows()
        {
            var rows = WithTemporaryItems(OrderedRows(ContainerId.Inventory, usableOnly: true), usableOnly: true);
            foreach (var container in StockUiItems.EquippableContainers)
            {
                if (container == ContainerId.Inventory) continue;
                rows.AddRange(OrderedRows(container, usableOnly: true).FindAll(r => r.Equipped));
            }
            return rows;
        }

        /// <summary>The number of temporary item rows at the top of an item list (<see cref="WithTemporaryItems"/>).</summary>
        private static int TemporaryRowCount(IReadOnlyList<StockUiItemRow> rows)
        {
            int count = 0;
            while (count < rows.Count && rows[count].IsTemporary) count++;
            return count;
        }

        /// <summary>Config > Gameplay > Inventory Type: 1 by category, 2 by name.</summary>
        private int SortType => _settings.GetValue(StockUiSettingKey.InventoryType) == 2 ? 2 : 1;

        /// <summary>Filled inventory slots last seen (-1 before the first count), to notice an item obtained.</summary>
        private int _inventoryFilled = -1;
        private long _autoStackPending;

        /// <summary>The minimum time between two automatic 0x03A (LandSandBoat logs a player out who sorts too fast, LIGHTLUGGAGE_BLOCK).</summary>
        public static readonly TimeSpan AutoStackDelay = TimeSpan.FromSeconds(2);

        /// <summary>
        /// With Inventory Sort On, an item obtained (more filled inventory slots than before) sorts the inventory by the
        /// Inventory Type and sends one C2S 0x03A to merge the stacks, at most once per <see cref="AutoStackDelay"/>. Between
        /// items the order is left alone, so a manual order stays until the next item arrives.
        /// </summary>
        private void NoteInventoryCount()
        {
            int filled = StockUiItems.Fill(Inventory, ContainerId.Inventory).Used;
            int before = _inventoryFilled;
            _inventoryFilled = filled;
            if (before < 0 || filled <= before || !_settings.IsOn(StockUiSettingKey.InventorySort)) return;
            // The sort runs only when an item arrives: a manual order stays until then (the maintainer's round 2, 2026-10-12).
            lock (_sync) _itemOrder[ContainerId.Inventory] = StockUiItems.AutoOrder(StockUiItems.Rows(Inventory, ContainerId.Inventory, ItemLookup), ItemLookup, SortType);
            if (ItemSort is not { } sort) return;
            if (System.Threading.Interlocked.Exchange(ref _autoStackPending, 1) == 1) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(AutoStackDelay).ConfigureAwait(false);
                    GordianLog.Info(LogCategories.Item, "Inventory Sort: merging the inventory's stacks after an item was obtained.");
                    await sort(ContainerId.Inventory).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Item, $"Inventory Sort failed: {ex.Message}");
                }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _autoStackPending, 0);
                }
            });
        }

        /// <summary>Rebuilds an item list's rows (under the lock), keeping the cursor on the same item when it is still listed.</summary>
        private void FillItemRows(StockUiOpenMenu menu)
        {
            var before = menu.SelectedItemRow;
            var rows = menu.ItemListKind switch
            {
                StockUiItemListKind.Equipment when menu.EquipSetNumber > 0 => StockUiEquipSets.SetRows(Inventory, menu.ItemContainer, menu.ItemEquipSlot, ItemLookup, MenuMessageText),
                StockUiItemListKind.Equipment => StockUiItems.EquipRows(Inventory, menu.ItemContainer, menu.ItemEquipSlot, ItemLookup, Character(), SortType),
                StockUiItemListKind.Usable => CommandMenuRows(),
                StockUiItemListKind.Crystals => StockUiSynthesis.CrystalRows(OrderedRows(ContainerId.Inventory)),
                StockUiItemListKind.SynthesisMaterials when menu.Parent is { IsSynthesisGrid: true } grid =>
                    StockUiSynthesis.MaterialRows(OrderedRows(ContainerId.Inventory), grid.SynthesisCrystal, grid.SynthesisSlots, ItemLookup),
                StockUiItemListKind.SynthesisHistory => StockUiSynthesis.HistoryRows(HistoryEntries(), ItemLookup),
                StockUiItemListKind.AuctionSell => AuctionSellRows(),
                StockUiItemListKind.Picker when menu.Picker is { } picker => picker.Rows(OrderedRows(ContainerId.Inventory)),
                StockUiItemListKind.Items when menu.ItemContainer == ContainerId.Inventory => WithTemporaryItems(OrderedRows(ContainerId.Inventory), usableOnly: false),
                _ => OrderedRows(menu.ItemContainer),
            };
            if (menu.ItemListKind == StockUiItemListKind.RecycleBin) menu.CompanionRows = OrderedRows(ContainerId.Inventory);
            // A Mog Locker with no access shows its items greyed (retail on local LSB, 2026-12-14, #1200).
            if (menu.ItemListKind == StockUiItemListKind.Storage && IsLockedLocker(menu.StorageContainer))
            {
                var greyed = new List<StockUiItemRow>(rows.Count);
                foreach (var row in rows) greyed.Add(row with { Greyed = true });
                rows = greyed;
            }
            if (menu.ItemListKind == StockUiItemListKind.Storage && menu.StoragePartner is { } partner)
            {
                // A Mog Wardrobe takes equipment only: the inventory's other items are greyed (round 2).
                bool wardrobe = StockUiViewHouse.IsWardrobe(menu.StorageContainer);
                var companion = OrderedRows(partner);
                if (!menu.StorageInventorySide)
                {
                    rows = new List<StockUiItemRow>(rows);
                    GreyPlacedFurniture((List<StockUiItemRow>)rows);
                }
                else GreyPlacedFurniture(companion);
                if (wardrobe && !menu.StorageInventorySide) StockUiViewHouse.GreyForWardrobe(companion, menu.StorageContainer, ItemLookup);
                if (wardrobe && menu.StorageInventorySide) rows = StockUiViewHouse.GreyForWardrobe(new List<StockUiItemRow>(rows), menu.StorageContainer, ItemLookup);
                menu.CompanionRows = companion;
            }
            var listRows = new List<StockUiListRow>(rows.Count);
            foreach (var row in rows) listRows.Add(new StockUiListRow(listRows.Count + 1, row.Name, false));
            menu.ItemRows = rows;
            menu.Rows = listRows;

            int maxFirst = Math.Max(0, rows.Count - menu.VisibleRows);
            if (before is { } previous)
            {
                int index = rows.FindIndex(r => r.IsStorageOptions == previous.IsStorageOptions && r.Container == previous.Container && r.Slot == previous.Slot);
                if (index >= 0 && (index < menu.FirstRow || index >= menu.FirstRow + menu.VisibleRows))
                {
                    menu.FirstRow = Math.Clamp(index - menu.SelectedButtonId + 1, 0, maxFirst);
                    menu.ScrollFrom = menu.FirstRow;
                }
                if (index >= 0) menu.SelectedButtonId = index - menu.FirstRow + 1;
            }
            if (menu.FirstRow > maxFirst)
            {
                menu.FirstRow = maxFirst;
                menu.ScrollFrom = maxFirst;
            }
            int lastRow = Math.Max(1, Math.Min(menu.VisibleRows, rows.Count - menu.FirstRow));
            if (menu.SelectedButtonId < 1 || menu.SelectedButtonId > lastRow) menu.SelectedButtonId = lastRow;
        }

        /// <summary>
        /// The character's items or equipment changed (S2C 0x01F / 0x020 / 0x01E / 0x050): open item lists take the new rows,
        /// and a Use / Drop window whose item is gone closes. Cheap when no item window is open.
        /// </summary>
        public void OnItemsChanged()
        {
            NoteInventoryCount();
            StockUiOpenMenu? closeFrom = null;
            bool changed = false;
            lock (_sync)
            {
                foreach (var menu in _open)
                {
                    if (menu.IsItemList)
                    {
                        FillItemRows(menu);
                        changed = true;
                    }
                    else if (menu.PeoplePurpose == StockUiPeoplePurpose.LinkshellItems)
                    {
                        RefreshLinkshellItems(menu);
                        changed = true;
                    }
                    else if (menu.IsEquipment)
                    {
                        menu.CompanionRows = StockUiItems.EquipRows(Inventory, menu.EquipContainer, null, ItemLookup, Character(), SortType);
                        changed = true;
                    }
                    else if (menu.Mannequin is { } mannequin)
                    {
                        menu.CompanionRows = MannequinRows(mannequin, null);
                        changed = true;
                    }
                    else if (menu.IsTradeWindow)
                    {
                        RefreshTrade(menu);
                        changed = true;
                    }
                    else if (menu.IsDeliveryWindow)
                    {
                        RefreshDelivery(menu);
                        changed = true;
                    }
                    else if (menu.IsSynthesisGrid)
                    {
                        RefreshSynthesisRows(menu);
                        changed = true;
                    }
                    else if (menu.IsEquipSetGrid)
                    {
                        menu.CompanionRows = StockUiEquipSets.SetRows(Inventory, menu.EquipContainer, null, ItemLookup, MenuMessageText);
                        changed = true;
                    }
                    else if (menu.ItemAction is { } action && closeFrom == null)
                    {
                        if (Inventory is not { } inventory || !inventory.TryGetItem(action.Container, action.Slot, out var item) || item.ItemId != action.ItemId)
                        {
                            closeFrom = menu;
                        }
                    }
                }
            }
            if (closeFrom != null) CloseMenu(closeFrom);
            else if (changed) Changed?.Invoke();
        }

        /// <summary>Remembers where an item window's cursor was (the Items list's place, its options' choice, the Equipment grid's slot).</summary>
        private void RememberItemWindow(StockUiOpenMenu menu)
        {
            if (menu.IsEquipment) _lastEquipButton = menu.SelectedButtonId;
            else if (menu.ItemListKind == StockUiItemListKind.Items) _lastItemsPlace = (menu.FirstRow, menu.SelectedButtonId);
            else if (menu.IsItemOptions && menu.Parent is { ItemListKind: StockUiItemListKind.Items }) _lastItemOptionsButton = menu.SelectedButtonId;
        }

        /// <summary>
        /// Cancel in Manual sort (called under the lock), true when it applied: leaves the mode and returns the cursor to the
        /// options with Manual under it; a second Cancel then closes the options and returns to the list (the maintainer's
        /// round 1, 2026-10-12). In an action list a Cancel after the first pick only drops the pick, and the mode stays
        /// (retail's Trust list on local LSB, 2026-12-12, #1071: "Select a spell or song to move." again).
        /// </summary>
        private bool CancelItemMode(StockUiOpenMenu top)
        {
            if (!top.IsManualSort) return false;
            if (top.IsActionList && top.ManualSortFrom != null)
            {
                top.ManualSortFrom = null;
                return true;
            }
            top.IsManualSort = false;
            top.ManualSortFrom = null;
            var library = _library;
            if (library == null) return true;
            if (top.IsActionList)
            {
                if (library.TryGetMenu(OptionsMenuFor(top.ActionList, top.ActionCategory), out var actionOptions))
                {
                    var options = NewActionOptions(actionOptions, top);
                    options.SelectedButtonId = ManualButtonOf(options);
                    PushOpen(options);
                }
            }
            else if (library.TryGetMenu(OptionsMenuOf(top), out var definition))
            {
                var options = new StockUiOpenMenu(definition, top, Array.Empty<string>(), null) { IsItemOptions = true, ItemOwner = this };
                options.SelectedButtonId = StockUiItems.ManualSortButton;
                PushOpen(options);
            }
            return true;
        }

        /// <summary>The main menu's Items list, or a View House storage's list, nearest the top of the stack.</summary>
        private StockUiOpenMenu? ItemsList()
        {
            var open = _open;
            for (int i = open.Length - 1; i >= 0; i--)
            {
                if (open[i].ItemListKind is StockUiItemListKind.Items or StockUiItemListKind.Storage) return open[i];
            }
            return null;
        }

        /// <summary>The options window of a list: <c>itmsort2</c> for the Items list, <c>itmsortw</c> (with Switch) for a storage's.</summary>
        private static string OptionsMenuOf(StockUiOpenMenu list) =>
            list.ItemListKind == StockUiItemListKind.Storage ? StockUiViewHouse.OptionsMenu : StockUiItems.OptionsMenu;

        /// <summary>
        /// The help bar of the item windows (the maintainer's retail captures, 2026-10-11): the title ("Items", "Equipment",
        /// "Recycling Bin", "No. of Items" while a count is chosen), the fraction after it ("29/30" used / total for the
        /// inventory, "2/29" listed / held for the command menu's usable items, the bin's "0/10"; none for Equipment), and the
        /// help of the window taking input (its selected button's, else its own; the list's "Select an item.", Manual sort's
        /// "Select item to move.", Auto's "Sort items?"). Only the item list or grid nearest the top draws it. A trade keeps
        /// its title and fraction over its picker, the picker's count prompt and the gil prompt (<see cref="StockUiTrade.HelpTitle"/>:
        /// "Items 2/80" with a player, "Trade" in the hand-over; retail on local LSB, 2026-12-07, #912).
        /// </summary>
        internal StockUiItemHelpBar? ItemHelpBarFor(StockUiOpenMenu window)
        {
            var open = _open;
            StockUiOpenMenu? baseWindow = null;
            for (int i = open.Length - 1; i >= 0 && baseWindow == null; i--)
            {
                if (open[i].IsItemList || open[i].IsEquipment || open[i].IsEquipSetGrid || open[i].IsSynthesisGrid || open[i].IsTradeWindow || open[i].IsMannequinWindow || open[i].IsDeliveryWindow) baseWindow = open[i];
            }
            if (!ReferenceEquals(baseWindow, window) || open.Length == 0) return null;
            var top = open[^1];
            // A sale's Sell / Cancel window leaves the title box empty, and its fee and "Place ... ?" questions the whole bar
            // (retail on local LSB, 2026-12-10, #946).
            if (window.AuctionSaleConfirm) return new StockUiItemHelpBar(string.Empty, null, null, -1);
            if (window.Delivery is { } delivery) return DeliveryHelpBar(delivery, window, top);
            var trade = window.IsTradeWindow ? window : window.Picker != null && window.Parent is { IsTradeWindow: true } owner ? owner : null;
            string title = window.ItemListKind == StockUiItemListKind.AuctionSell
                    ? top.AuctionView == StockUiAuctionView.Price ? StockUiAuction.PriceTitle
                        : top.AuctionView == StockUiAuctionView.SellConfirm ? string.Empty : StockUiAuction.AuctionTitle
                : trade != null ? StockUiTrade.HelpTitle(trade.IsNpcTrade)
                : top.IsQuantity ? StockUiItems.TitleQuantity
                : window.ItemListKind == StockUiItemListKind.RecycleBin ? StockUiItems.TitleRecycleBin
                // View House: the storage's short name, or "Items" with the cursor on the inventory (round 2, retail).
                : window.ItemListKind == StockUiItemListKind.Storage ? window.StorageInventorySide ? StockUiItems.TitleItems : StockUiViewHouse.Title(window.StorageContainer)
                : window.IsSynthesisGrid || window.ItemListKind == StockUiItemListKind.SynthesisHistory ? StockUiSynthesis.Title
                : window.Picker is { } picker ? picker.Title
                : window.IsMannequinWindow ? StockUiMogHouse.LayoutTitle
                : window.EquipSetNumber > 0 ? StockUiEquipSets.Title
                : window.IsEquipment || window.ItemListKind == StockUiItemListKind.Equipment ? StockUiItems.TitleEquipment
                : StockUiItems.TitleItems;
            // The options name the one under the cursor in the title box, with no count (retail on local LSB, 2026-12-11,
            // #1090); Auto's question, Use / Drop and Drop's question show "Items" with no count.
            int titleId = top.IsItemOptions && ReferenceEquals(top.Parent, window) && window.ItemListKind == StockUiItemListKind.Items
                ? top.SelectedButtonId switch
                {
                    StockUiItems.AutoSortButton => StockUiItems.TitleAutoSortId,
                    StockUiItems.ManualSortButton => StockUiItems.TitleManualSortId,
                    StockUiItems.RecycleBinButton => StockUiItems.TitleRecycleBinId,
                    _ => -1,
                }
                : -1;
            if (titleId >= 0) title = MenuTitleText?.Invoke(titleId) is { Length: > 0 } optionTitle ? optionTitle
                : titleId switch
                {
                    StockUiItems.TitleAutoSortId => StockUiItems.TitleAutoSort,
                    StockUiItems.TitleManualSortId => StockUiItems.TitleManualSort,
                    _ => StockUiItems.TitleRecycleBin,
                };
            bool countless = titleId >= 0;
            for (int i = open.Length - 1; i >= 0 && !countless && !ReferenceEquals(open[i], window); i--)
            {
                countless = open[i].IsSortConfirm || open[i].ItemAction != null || open[i].ItemDropConfirm != null;
            }
            int? numerator = null, denominator = null;
            if (!countless && trade is { IsNpcTrade: false })
            {
                (numerator, denominator) = StockUiItems.Fill(Inventory, ContainerId.Inventory);
            }
            else if (!countless && !top.IsQuantity)
            {
                switch (window.ItemListKind)
                {
                    case StockUiItemListKind.Items when window.SelectedItemRow is { IsTemporary: true }:
                        // On a temporary item the fraction is the temporary container's ("Items 2/50", retail 2026-11-20, #596).
                        (numerator, denominator) = StockUiItems.Fill(Inventory, ContainerId.TempItems);
                        break;
                    case StockUiItemListKind.Items:
                    case StockUiItemListKind.RecycleBin:
                    case StockUiItemListKind.Storage:
                        (int used, int total) = StockUiItems.Fill(Inventory, window.ItemContainer);
                        numerator = used;
                        denominator = total;
                        break;
                    case StockUiItemListKind.Picker when window.Picker?.Count is { } counted:
                        (numerator, denominator) = StockUiItems.Fill(Inventory, counted);
                        break;
                    case StockUiItemListKind.Usable:
                    {
                        // Listed / held, of the selected row's container: "2/2" on a temporary item, "4/10" on an inventory
                        // item (retail 2026-11-20, #596).
                        int temporary = TemporaryRowCount(window.ItemRows);
                        bool onTemporary = window.SelectedItemRow is { IsTemporary: true };
                        numerator = onTemporary ? temporary : window.ItemRows.Count - temporary;
                        denominator = StockUiItems.Fill(Inventory, onTemporary ? ContainerId.TempItems : ContainerId.Inventory).Used;
                        break;
                    }
                    case StockUiItemListKind.Crystals:
                        // "Items 3/30" (capture Crystal_Synthesis.png): the crystals listed over the inventory's size.
                        numerator = window.ItemRows.Count;
                        denominator = StockUiItems.Fill(Inventory, ContainerId.Inventory).Total;
                        break;
                }
            }
            int help = -1;
            string? helpText = null;
            for (int i = open.Length - 1; i >= 0 && help < 0 && helpText == null; i--)
            {
                var menu = open[i];
                if (menu.AuctionHelpId >= 0) help = menu.AuctionHelpId; // the Auction House's Sell, Price Set and prompts (#90)
                // Auto's question is the menus' "Sort items?", not help 80 "Sort list?" (retail on local LSB, 2026-12-11, #1090).
                else if (menu.IsSortConfirm) helpText = MenuStringText?.Invoke(StockUiItems.SortItemsText) is { Length: > 0 } sortText ? sortText : StockUiItems.SortItemsPrompt;
                else if (menu.ItemDropConfirm != null) help = StockUiItems.HelpDisposeOfItem;
                else if (menu.ItemListKind == StockUiItemListKind.SynthesisMaterials) help = StockUiSynthesis.HelpSelectMaterials;
                else if (menu.Picker is { HelpTextId: >= 0 } pickerHelp) help = pickerHelp.HelpTextId;
                else if (menu.IsMannequinWindow) help = StockUiMogHouse.MannequinHelp;
                // The History capture shows "Synthesize this combination of items." while the list has the cursor.
                else if (menu.ItemListKind == StockUiItemListKind.SynthesisHistory) help = StockUiSynthesis.HelpSynthesize;
                else if (menu.IsManualSort) help = StockUiItems.HelpSelectItemToMove;
                // View House (#23): "Move an item to your inventory." / "... to your Mog Wardrobe." where it can be, else the
                // storage's own line ("View content of Mog Safe ..."). With no item under the cursor (an empty Mog Safe or
                // inventory) retail shows the title and count alone (local LSB, 2026-12-12, #1150).
                // A locked Mog Locker shows no help line at all (#1200).
                else if (menu.ItemListKind == StockUiItemListKind.Storage)
                    help = IsLockedLocker(menu.StorageContainer) ? -1
                        : !CanMoveFromStorage(menu.StorageContainer) ? menu.Parent?.SelectedButton?.HelpTextId ?? -1
                        : menu.SelectedItemRow == null ? -1
                        : menu.StorageInventorySide ? StockUiViewHouse.HelpMoveTo(menu.StorageContainer) : StockUiViewHouse.HelpMoveToInventory;
                else if (menu.SelectedButton is { HelpTextId: >= 0 } button) help = button.HelpTextId;
                else if (menu.Menu.Frame.HelpTextId >= 0) help = menu.Menu.Frame.HelpTextId;
                else if (menu.IsItemList) help = StockUiItems.HelpSelectItem;
                if (ReferenceEquals(menu, window)) break;
            }
            return new StockUiItemHelpBar(title, numerator, denominator, help, helpText);
        }

        /// <summary>
        /// + on the keyboard or Y on the gamepad in the main menu's Items window: from the list the cursor goes to the options
        /// at the top right ("+ : Sort": Auto, Manual, Recycle Bin; the maintainer's capture 2026-10-11); pressed again it goes
        /// back to the list. Returns whether it applied.
        /// </summary>
        public bool ToggleItemOptions()
        {
            var top = Top;
            if (top is { IsItemOptions: true })
            {
                CloseMenu(top);
                return true;
            }
            var library = _library;
            if (top is not { ItemListKind: StockUiItemListKind.Items or StockUiItemListKind.Storage, IsManualSort: false } || library == null
                || !HasStorageOptions(top) || !library.TryGetMenu(OptionsMenuOf(top), out var definition)) return false;
            var options = new StockUiOpenMenu(definition, top, Array.Empty<string>(), null) { IsItemOptions = true, ItemOwner = this };
            // The Items options open where their cursor last was (retail, #1090).
            options.SelectedButtonId = top.ItemListKind == StockUiItemListKind.Items ? _lastItemOptionsButton : StockUiItems.AutoSortButton;
            lock (_sync) PushOpen(options);
            Changed?.Invoke();
            return true;
        }

        /// <summary>Confirm in one of the Items or Equipment windows; false when the top menu is none of them.</summary>
        private bool TryActivateItemWindow(StockUiOpenMenu top, UiMenuButton button)
        {
            if (top.IsItemList) ActivateItemRow(top);
            else if (top.ItemAction is { } action) ActivateItemAction(top, button, action);
            else if (top.IsItemOptions) ActivateItemOptions(top, button);
            else if (top.IsSortConfirm) ActivateSortConfirm(top, button);
            else if (top.ItemDropConfirm is { } drop) ActivateDropConfirm(top, button, drop);
            else if (top.IsEquipStorageMenu) ActivateEquipStorage(top, button);
            else if (top.IsEquipment) ActivateEquipmentSlot(top, button);
            else if (top.IsMannequinWindow) ActivateMannequinWindow(top, button);
            else return false;
            return true;
        }

        /// <summary>Confirm on a list row, by list: Use / Drop, Manual sort, use at once, restore, equip.</summary>
        private void ActivateItemRow(StockUiOpenMenu list)
        {
            if (list.SelectedItemRow is not { } row) return;
            switch (list.ItemListKind)
            {
                case StockUiItemListKind.Equipment:
                    ActivateEquipRow(list, row);
                    return;
                case StockUiItemListKind.Usable:
                    // A grey row (a worn piece whose Use is not ready) does nothing: retail opens no sub-target cursor and
                    // sends nothing (round 3 of the 2026-11-22 test).
                    if (row.IsGreyedAt(DateTime.UtcNow)) return;
                    UseItem(row, list.ItemTarget, list);
                    return;
                case StockUiItemListKind.RecycleBin:
                    if (row.Count > 1) OpenItemQuantity(list, list, row, restore: true);
                    else RestoreItem(row, 1);
                    return;
                case StockUiItemListKind.Crystals:
                    OpenSynthesisGrid(list, row);
                    return;
                case StockUiItemListKind.SynthesisMaterials:
                    PickMaterial(list, row);
                    return;
                case StockUiItemListKind.SynthesisHistory:
                    ChooseHistoryRecipe(list);
                    return;
                case StockUiItemListKind.Storage:
                    MoveFromStorage(list, row);
                    return;
                case StockUiItemListKind.Picker:
                    PickItem(list, row);
                    return;
                case StockUiItemListKind.AuctionSell:
                    PickAuctionSale(list, row);
                    return;
            }
            if (list.IsManualSort)
            {
                ManualSortStep(list);
                return;
            }
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiItems.ActionMenu, out var definition)) return;
            var record = ItemLookup?.Invoke(row.ItemId);
            var greyed = new HashSet<int>();
            bool usable = StockUiItems.IsUsable(record, row.Equipped) && Contains(StockUiItems.UsableContainers, row.Container);
            if (!usable) greyed.Add(StockUiItems.UseButton);
            if (row.Equipped || row.Container == ContainerId.RecycleBin) greyed.Add(StockUiItems.DropButton);
            var menu = new StockUiOpenMenu(definition, list, Array.Empty<string>(), null) { ItemAction = row, ItemOwner = this };
            menu.SetGreyed(greyed.Count > 0 ? greyed : null);
            // Worn enchanted equipment: Use is greyed while its equip or reuse delay runs, and comes back when it ends
            // (the maintainer on retail, round 2 of the 2026-11-22 test).
            bool waiting = usable && row.UsableAtUtc is { } usableAt && usableAt > DateTime.UtcNow;
            if (waiting) menu.SetGreyedUntil(StockUiItems.UseButton, row.UsableAtUtc!.Value);
            // Retail opens it on Use every time, a greyed Use and after a Drop included (local LSB, 2026-12-11, #1090).
            menu.SelectedButtonId = StockUiItems.UseButton;
            lock (_sync) PushOpen(menu);
            Changed?.Invoke();
        }

        private static bool Contains(IReadOnlyList<ContainerId> containers, ContainerId container)
        {
            foreach (var c in containers)
            {
                if (c == container) return true;
            }
            return false;
        }

        /// <summary>
        /// Use: as <see cref="UseItem"/>. Drop: the yes/no prompt for the whole stack, with no count box (the maintainer on
        /// the official retail server, round 5 of the 2026-11-03 test). A greyed Use or Drop does nothing and prints nothing
        /// (retail on local LSB, 2026-12-13, #1089: Use on a Pebble, Drop on a worn Bronze cap).
        /// </summary>
        private void ActivateItemAction(StockUiOpenMenu menu, UiMenuButton button, StockUiItemRow row)
        {
            if (menu.IsGreyed(button.ButtonId)) return;
            if (button.ButtonId == StockUiItems.UseButton)
            {
                UseItem(row, (menu.Parent ?? menu).ItemTarget, menu.Parent ?? menu);
                return;
            }
            if (button.ButtonId != StockUiItems.DropButton) return;
            ConfirmDrop(menu, row, Math.Max(1u, row.Count));
        }

        /// <summary>
        /// Uses an item (the maintainer's retail checks, 2026-10-11 / 12): a crystal opens the synthesis window, or with a full
        /// inventory prints "Unable to execute that command. Your inventory is full." in red (ROM/165/70 #140); every other
        /// usable item goes to the sub-target cursor (<see cref="ItemSubTarget"/>; retail opens it for a Potion too, the cursor
        /// limited to the item's targets, so a self-only item gets it on yourself). Without the hook, C2S 0x037 goes out on
        /// the resolved target (count 0, as LandSandBoat requires). Either way the Items list stays (or comes back after the
        /// cursor, <see cref="ResumeItemWindow"/>): only the Use / Drop window closes.
        /// </summary>
        private void UseItem(StockUiItemRow row, StockUiTargetContext? context, StockUiOpenMenu list)
        {
            var known = ItemLookup?.Invoke(row.ItemId);
            var record = known ?? StockUiShop.Lookup(ItemLookup, row.ItemId);
            if (StockUiItems.IsCrystal(row.ItemId))
            {
                // The synthesis grid opens over the Items list (the video, 2026-10-16: Use on a Wind Crystal); Use / Drop closes.
                CloseItemAction(list);
                OpenSynthesisGrid(list, row);
                return;
            }
            if (!StockUiItems.IsUsable(known, row.Equipped)) return; // retail prints nothing (#1089)
            CloseItemAction(list);
            if (ItemSubTarget is { } subTarget)
            {
                // The cursor's owner closes the menus; remember the list so it can come back afterwards.
                _itemsResume = (list.ItemListKind ?? StockUiItemListKind.Items, context, list.FirstRow, list.SelectedButtonId, list);
                if (subTarget(row, record.ValidTargets, ItemSubTargetHelp(list))) return;
                _itemsResume = null;
            }
            var (target, error) = ItemUseTarget?.Invoke(record.ValidTargets, context) ?? (null, "Items cannot be used in this session.");
            var use = ItemUse;
            if (target is not { } t || use == null)
            {
                NoticePosted?.Invoke(error ?? "Items cannot be used in this session.");
                return;
            }
            GordianLog.Info(LogCategories.Item, $"Using {record.Name} (item {row.ItemId}, {row.Container} slot {row.Slot}) on {t.Name} ({t.ServerId}, index {t.TargetIndex}).");
            _ = SendItemAsync(() => use(t.ServerId, t.TargetIndex, row.Container, row.Slot), "Use");
        }

        /// <summary>Closes a Use / Drop window open over <paramref name="list"/>, if any (the list keeps the cursor).</summary>
        private void CloseItemAction(StockUiOpenMenu list)
        {
            foreach (var menu in _open)
            {
                if (menu.ItemAction != null && ReferenceEquals(menu.Parent, list))
                {
                    CloseMenu(menu);
                    return;
                }
            }
        }

        /// <summary>The Items list to bring back after the sub-target cursor: its kind, the command menu's target, its place.</summary>
        private (StockUiItemListKind Kind, StockUiTargetContext? Target, int First, int Selected, StockUiOpenMenu List)? _itemsResume;

        /// <summary>
        /// Brings the Items window back after the sub-target cursor used or dropped an item (the maintainer's round 1, 2026-10-12:
        /// using or cancelling returns to the Items list, the command menu's one included): the main menu's Items, or the
        /// command menu's on its target, at the place it was. The cursor's owner calls it when the cursor ends; nothing happens
        /// when no item started the cursor. Returns the reopened list.
        /// </summary>
        public StockUiOpenMenu? ResumeItemWindow()
        {
            if (_itemsResume is not { } resume) return null;
            _itemsResume = null;
            if (Array.IndexOf(_open, resume.List) >= 0)
            {
                // The list is still open (the cursor did not close the menus): only the windows over it go, so no second list
                // stacks on it. A stacked copy needed two Cancels to leave (the maintainer's round 2, 2026-10-12).
                for (var top = Top; top != null && !ReferenceEquals(top, resume.List); top = Top) CloseMenu(top);
                Changed?.Invoke();
                return resume.List;
            }
            // Anything else still open (not the list) goes first, so the reopened menus are the only ones.
            if (IsOpen) CloseAll();
            StockUiOpenMenu? parent = null;
            if (resume.Kind == StockUiItemListKind.Usable && resume.Target is { } target)
            {
                if (!OpenCommandMenu(target)) return null;
                parent = Top;
            }
            else
            {
                if (!OpenMainMenu()) return null;
                parent = Top;
                if (parent != null && parent.Menu.FindButton(StockUiItems.MainMenuItemsButton) != null && parent.PageRing.Count > 0
                    && parent.Name.Equals(StockUiMenuEntries.MainMenu, StringComparison.OrdinalIgnoreCase))
                {
                    parent.SelectedButtonId = StockUiItems.MainMenuItemsButton;
                }
            }
            var list = OpenItems(parent, resume.Kind == StockUiItemListKind.Usable ? resume.Target : null);
            if (list != null)
            {
                lock (_sync)
                {
                    list.FirstRow = Math.Clamp(resume.First, 0, Math.Max(0, list.Rows.Count - list.VisibleRows));
                    list.ScrollFrom = list.FirstRow;
                    list.SelectedButtonId = Math.Clamp(resume.Selected, 1, Math.Max(1, Math.Min(list.VisibleRows, list.Rows.Count - list.FirstRow)));
                }
                Changed?.Invoke();
            }
            return list;
        }

        /// <summary>
        /// The quantity prompt (<c>itemctrl</c>) for restoring part of a bin stack or moving part of a storage stack, starting at 1;
        /// the HUD draws it at the bottom left with the description beside it (retail capture 2026-10-11, the bin's restore).
        /// </summary>
        private void OpenItemQuantity(StockUiOpenMenu over, StockUiOpenMenu list, StockUiItemRow row, bool restore, bool storageMove = false)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiShop.QuantityMenu, out var definition)) return;
            var prompt = new StockUiOpenMenu(definition, list, Array.Empty<string>(), null)
            {
                IsQuantity = true,
                ItemDropRow = row,
                ItemRestore = restore,
                ItemStorageMove = storageMove,
                QuantityMax = Math.Max(1, row.Count),
                QuantityTotal = Math.Max(1, row.Count),
                ItemLookup = ItemLookup,
            };
            prompt.Quantity = 1;
            prompt.SelectedButtonId = StockUiShop.QuantityField;
            lock (_sync)
            {
                list.ShowsQuantity = true;
                PushOpen(prompt);
            }
            Changed?.Invoke();
        }

        /// <summary>Confirm on a restore / storage-move quantity prompt: closes it, then restores or moves at once.</summary>
        private void RunDropQuantity(StockUiOpenMenu prompt, StockUiItemRow row)
        {
            uint count = prompt.Quantity;
            lock (_sync)
            {
                if (ReferenceEquals(Top, prompt)) _open = _open[..^1];
                if (prompt.Parent is { } list) list.ShowsQuantity = false;
            }
            Changed?.Invoke();
            if (prompt.ItemRestore)
            {
                RestoreItem(row, count);
                return;
            }
            if (prompt.ItemStorageMove && prompt.Parent is { } storageList) SendStorageMove(storageList, row, count);
        }

        /// <summary>
        /// Asks to drop in auto-sort's Yes / No under the Use / Drop window ("Commands", No under the cursor), the help bar
        /// "Dispose of item?" (help 242): retail client on local LSB, 2026-11-07 (Items_Drop_Confirm.png, a single Fire
        /// Crystal). A stack drops whole, with no count box (the maintainer on retail, round 5). Yes sends 0x028
        /// and closes the Use / Drop window; a Rare or Ex item asks a second time first (<see cref="ActivateDropConfirm"/>).
        /// </summary>
        private void ConfirmDrop(StockUiOpenMenu? action, StockUiItemRow row, uint count)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiItems.SortConfirmMenu, out var definition))
            {
                NoticePosted?.Invoke("Drop: the prompt is not available.");
                return;
            }
            var confirm = new StockUiOpenMenu(definition, action ?? ItemsList() ?? Top, Array.Empty<string>(), null)
            {
                ItemDropConfirm = row,
                ItemDropCount = count,
            };
            confirm.SelectedButtonId = StockUiItems.SortNoButton;
            lock (_sync) PushOpen(confirm);
            Changed?.Invoke();
        }

        /// <summary>
        /// A Drop's Yes: closes the Use / Drop window and sends 0x028; No returns to it. A Rare or Ex item's Yes asks again
        /// in the message prompt on the log's top edge (<c>comyn</c>, <see cref="OpenYesNo"/>): "Really dispose of the
        /// Kraken Club?" with No under the cursor (retail client on local LSB, round 4 of the 2026-11-03 test,
        /// image-50.png). Yes there drops; No or cancel returns to Use / Drop.
        /// </summary>
        private void ActivateDropConfirm(StockUiOpenMenu confirm, UiMenuButton button, StockUiItemRow row)
        {
            CloseMenu(confirm);
            if (button.ButtonId != StockUiItems.SortYesButton) return;
            uint count = confirm.ItemDropCount;
            var record = StockUiShop.Lookup(ItemLookup, row.ItemId);
            var action = confirm.Parent is { ItemAction: not null } parent ? parent : null;
            if (StockUiItems.AsksTwiceToDrop(record))
            {
                OpenYesNo(StockUiItems.ReallyDisposePrompt(record.Name), defaultYes: false, answer =>
                {
                    if (answer == true) DropNow(action, row, count, record);
                });
                return;
            }
            DropNow(action, row, count, record);
        }

        /// <summary>Closes the Use / Drop window (if open) and sends C2S 0x028 for <paramref name="count"/> of the row.</summary>
        private void DropNow(StockUiOpenMenu? action, StockUiItemRow row, uint count, ItemRecord record)
        {
            if (action != null) CloseMenu(action);
            var drop = ItemDrop;
            if (drop == null)
            {
                NoticePosted?.Invoke("Items cannot be dropped in this session.");
                return;
            }
            GordianLog.Info(LogCategories.Item, $"Dropping {count} x {record.Name} (item {row.ItemId}, {row.Container} slot {row.Slot}).");
            _ = SendItemAsync(() => drop(row.Container, row.Slot, count), "Drop");
        }

        /// <summary>
        /// Restores a Recycling Bin item to the inventory: C2S 0x029 from container 17 to the inventory's first free slot
        /// (<see cref="StockUiItems.AnyFreeSlot"/>); LandSandBoat allows the bin's items to go back to the inventory or the
        /// Mog Locker only. A full inventory prints the error message instead.
        /// </summary>
        private void RestoreItem(StockUiItemRow row, uint count)
        {
            if (StockUiItems.IsInventoryFull(Inventory))
            {
                ErrorPosted?.Invoke(StockUiItems.InventoryFullMessage);
                return;
            }
            var move = ItemMove;
            if (move == null)
            {
                NoticePosted?.Invoke("Items cannot be restored in this session.");
                return;
            }
            GordianLog.Info(LogCategories.Item, $"Restoring {count} x item {row.ItemId} from the recycle bin slot {row.Slot}.");
            _ = SendItemAsync(() => move(count, ContainerId.RecycleBin, row.Slot, ContainerId.Inventory, StockUiItems.AnyFreeSlot), "Restore");
        }

        /// <summary>Auto asks to sort (Yes / No under the options); Manual returns to the list to move an item; Recycle Bin opens the bin.</summary>
        private void ActivateItemOptions(StockUiOpenMenu options, UiMenuButton button)
        {
            var list = ItemsList();
            var library = _library;
            if (list == null || library == null)
            {
                CloseMenu(options);
                return;
            }
            switch (button.ButtonId)
            {
                case StockUiItems.AutoSortButton:
                {
                    if (!library.TryGetMenu(StockUiItems.SortConfirmMenu, out var definition)) return;
                    var confirm = new StockUiOpenMenu(definition, options, Array.Empty<string>(), null) { IsSortConfirm = true };
                    confirm.SelectedButtonId = StockUiItems.SortNoButton; // No under the cursor (retail capture 2026-10-11)
                    lock (_sync) PushOpen(confirm);
                    Changed?.Invoke();
                    break;
                }
                case StockUiItems.ManualSortButton:
                    CloseMenu(options);
                    lock (_sync)
                    {
                        list.IsManualSort = true;
                        list.ManualSortFrom = null;
                    }
                    Changed?.Invoke();
                    break;
                case StockUiViewHouse.SwitchButton when list.ItemListKind == StockUiItemListKind.Storage:
                    SwitchStorage(options);
                    break;
                case StockUiItems.RecycleBinButton:
                {
                    if (!library.TryGetMenu(StockUiItems.ListMenu, out var definition)) return;
                    var bin = new StockUiOpenMenu(definition, options, Array.Empty<string>(), null, VisibleRowsOf(definition))
                    {
                        ItemListKind = StockUiItemListKind.RecycleBin,
                        ItemContainer = ContainerId.RecycleBin,
                        ItemLookup = ItemLookup,
                        ItemOwner = this,
                    };
                    lock (_sync)
                    {
                        FillItemRows(bin);
                        bin.SelectedButtonId = 1;
                        PushOpen(bin);
                    }
                    Changed?.Invoke();
                    break;
                }
            }
        }

        /// <summary>Auto-sort's Yes: sends 0x03A and orders the list by item; No returns to the options.</summary>
        private void ActivateSortConfirm(StockUiOpenMenu confirm, UiMenuButton button)
        {
            if (button.ButtonId != StockUiItems.SortYesButton)
            {
                CloseMenu(confirm);
                return;
            }
            var list = ItemsList();
            CloseMenu(confirm.Parent ?? confirm);
            if (list == null) return;
            var container = list.ItemContainer;
            lock (_sync)
            {
                _itemOrder[container] = StockUiItems.AutoOrder(StockUiItems.Rows(Inventory, container, ItemLookup), ItemLookup, SortType);
                FillItemRows(list);
            }
            Changed?.Invoke();
            if (ItemSort is { } sort)
            {
                GordianLog.Info(LogCategories.Item, $"Auto-sort of {container}.");
                _ = SendItemAsync(() => sort(container), "Sort");
            }
        }

        /// <summary>
        /// Manual sort: the first Confirm picks the item, the second the place; the first item takes the second's place (below
        /// it when it was above, above it when it was below; the maintainer's retail check, 2026-10-11), and the cursor stays
        /// on that row, now the moved item's (#1090). The order is the client's (LandSandBoat has no packet to reorder a
        /// container). The mode stays for the next pair until Cancel (the maintainer's round 1, 2026-10-12).
        /// </summary>
        private void ManualSortStep(StockUiOpenMenu list)
        {
            int index = list.EntryIndex(list.SelectedButtonId);
            if (index < 0 || index >= list.ItemRows.Count) return;
            // Temporary items stay at the top in slot order: Manual moves only the inventory's rows (#596).
            int temporary = TemporaryRowCount(list.ItemRows);
            if (index < temporary) return;
            lock (_sync)
            {
                if (list.ManualSortFrom is not { } from)
                {
                    list.ManualSortFrom = index;
                }
                else
                {
                    var inventoryRows = new List<StockUiItemRow>(list.ItemRows.Count - temporary);
                    for (int i = temporary; i < list.ItemRows.Count; i++) inventoryRows.Add(list.ItemRows[i]);
                    _itemOrder[list.ItemContainer] = StockUiItems.MoveInOrder(inventoryRows, from - temporary, index - temporary);
                    list.ManualSortFrom = null;
                    // The cursor stays on its row, where the moved item now is; it does not follow the item it was on
                    // (retail on local LSB, 2026-12-11, #1090).
                    (int cursor, int firstRow) = (list.SelectedButtonId, list.FirstRow);
                    FillItemRows(list);
                    (list.SelectedButtonId, list.FirstRow, list.ScrollFrom) = (cursor, firstRow, firstRow);
                }
            }
            Changed?.Invoke();
        }

        /// <summary>A storage of the Equipment list's choice: the list shows its items for the slot, and the cursor returns to the list.</summary>
        private void ActivateEquipStorage(StockUiOpenMenu storage, UiMenuButton button)
        {
            if (!StockUiItems.TryGetEquipStorage(button.ButtonId, out var container)) return;
            if (storage.IsGreyed(button.ButtonId))
            {
                NoticePosted?.Invoke($"{StockUiItems.ContainerName(container)} is not available.");
                return;
            }
            var list = storage.Parent;
            CloseMenu(storage);
            if (list is not { ItemListKind: StockUiItemListKind.Equipment }) return;
            lock (_sync)
            {
                list.ItemContainer = container;
                if (list.Parent is { IsEquipment: true } grid)
                {
                    grid.EquipContainer = container;
                    grid.CompanionRows = StockUiItems.EquipRows(Inventory, container, null, ItemLookup, Character(), SortType);
                }
                list.FirstRow = 0;
                list.ScrollFrom = 0;
                list.SelectedButtonId = 1;
                FillItemRows(list);
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Confirm on a grid slot: the list beside the grid shows that slot's items, from the storage the worn item is in (else
        /// the storage shown), the cursor on "Storage Options" with the item info window empty, and the grid's own list takes
        /// that storage too (#1091, retail on local LSB 2026-12-11).
        /// </summary>
        private void ActivateEquipmentSlot(StockUiOpenMenu grid, UiMenuButton button)
        {
            var library = _library;
            if (!StockUiCheck.TryGetSlot(button.ButtonId, out var slot) || library == null || !library.TryGetMenu(StockUiItems.ListMenu, out var template)) return;
            var frame = new UiMenuFrame
            {
                X = StockUiItems.EquipListX,
                Y = template.Frame.Y,
                Width = template.Frame.Width,
                Height = template.Frame.Height,
                Anchor = template.Frame.Anchor,
                Shapes = template.Frame.Shapes,
                CursorOffsetX = template.Frame.CursorOffsetX,
                CursorOffsetY = template.Frame.CursorOffsetY,
                HelpTextId = template.Frame.HelpTextId,
                TitleTextId = template.Frame.TitleTextId,
            };
            var definition = new UiMenuDefinition
            {
                DatId = template.DatId,
                Category = template.Category,
                Name = template.Name,
                MenuType = template.MenuType,
                Frame = frame,
                Buttons = template.Buttons,
            };
            var worn = StockUiItems.EquippedItem(Inventory, slot);
            var list = new StockUiOpenMenu(definition, grid, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                ItemListKind = StockUiItemListKind.Equipment,
                ItemEquipSlot = slot,
                ItemContainer = worn?.Container ?? grid.EquipContainer,
                ItemLookup = ItemLookup,
                ItemOwner = this,
            };
            lock (_sync)
            {
                FillItemRows(list);
                list.SelectedButtonId = 1;
                // The list beside the grid shows that storage from now on, after Cancel too (#1091, retail on local LSB 2026-12-11).
                grid.EquipContainer = list.ItemContainer;
                grid.CompanionRows = StockUiItems.EquipRows(Inventory, grid.EquipContainer, null, ItemLookup, Character(), SortType);
                PushOpen(list);
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Confirm on an Equipment list row: "Storage Options" opens the storage choice to the right; the worn item is removed
        /// (C2S 0x050 index 0; PROVISIONAL: how retail removes is not captured); another item is equipped (0x050). The list
        /// closes after a change.
        /// </summary>
        private void ActivateEquipRow(StockUiOpenMenu list, StockUiItemRow row)
        {
            var library = _library;
            if (row.IsStorageOptions)
            {
                if (library == null || !library.TryGetMenu(StockUiItems.EquipStorageMenu, out var definition)) return;
                var storage = new StockUiOpenMenu(definition, list, Array.Empty<string>(), null) { IsEquipStorageMenu = true };
                var greyed = new HashSet<int>();
                foreach (var b in definition.Buttons)
                {
                    if (StockUiItems.TryGetEquipStorage(b.ButtonId, out var c) && !StockUiItems.IsAvailable(Inventory, c)) greyed.Add(b.ButtonId);
                }
                storage.SetGreyed(greyed.Count > 0 ? greyed : null);
                int current = StockUiItems.EquipStorageButtonOf(list.ItemContainer);
                storage.SelectedButtonId = current > 0 ? current : FirstSelectable(definition);
                lock (_sync) PushOpen(storage);
                Changed?.Invoke();
                return;
            }
            if (row.Greyed)
            {
                NoticePosted?.Invoke(row.GreyedReason ?? $"{row.Name} cannot be equipped.");
                return;
            }
            var slot = list.ItemEquipSlot;
            var worn = StockUiItems.EquippedItem(Inventory, slot);
            bool remove = worn != null && worn.Container == row.Container && worn.Slot == row.Slot;
            CloseMenu(list);
            var equip = ItemEquip;
            if (equip == null)
            {
                NoticePosted?.Invoke("Equipment cannot be changed in this session.");
                return;
            }
            byte index = remove ? (byte)0 : row.Slot;
            var container = remove ? ContainerId.Inventory : row.Container;
            GordianLog.Info(LogCategories.Item, remove ? $"Removing {row.Name} from {slot}." : $"Equipping {row.Name} (item {row.ItemId}, {container} slot {row.Slot}) in {slot}.");
            _ = SendItemAsync(() => equip(index, slot, container), remove ? "Remove" : "Equip");
        }

        /// <summary>
        /// Turns the item description of the top window (Items, Equipment, Equipment Sets, synthesis, check, Treasure Pool,
        /// shop) to its next page, wrapping to the first (retail: the gamepad's X, here the main menu action, which these
        /// windows do not otherwise use). Returns whether a page turned.
        /// </summary>
        public bool NextItemPage()
        {
            bool turned = false;
            lock (_sync)
            {
                if (Top is { } top) turned = top.NextDescriptionPage();
            }
            if (turned) Changed?.Invoke();
            return turned;
        }

        private async Task SendItemAsync(Func<Task> send, string what)
        {
            try
            {
                await send().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Item, $"{what} failed: {ex.Message}");
                NoticePosted?.Invoke($"{what} failed: {ex.Message}");
            }
        }
    }
}

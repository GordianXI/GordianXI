// src/Gordian.Engine/Ui/StockUiMenuController.ViewHouse.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The stock View House window (#23) from the English menu DAT (39542, ROM/119/51; read 2026-10-24): main menu page 2
    /// View House opens <c>mogcont</c> (112 x 250 at 384,48, top right) listing Mog Safe, Mog Safe 2, Storage, Mog Locker, Mog
    /// Satchel, Mog Sack, Mog Case and Mog Wardrobe 1-8 (buttons 1, 8, 2-7, 9-15; help ROM/165/75 640, 935, 641, 642, 680,
    /// 682, 714, 801, 990-992, 1058-1061), as the maintainer's retail capture (<c>Main_Menu_Page2.mp4</c>, 1:15-1:30) shows.
    /// A storage opens the item list with its items and the inventory beside it (round 1 capture image-7, 2026-10-25: "M.Ward.
    /// 15/80" over the wardrobe's list at the left, the inventory's list at the right, the item description under both). Left /
    /// Right moves the cursor between the two lists, and Confirm moves the item under it to the other one ("Move an item to
    /// your inventory.", help 1069; "Move an item to your Mog Wardrobe.", 1070-1084 by storage). While a storage is open the
    /// View House list gives way to <c>itmsortw</c> ("Options", "+ : Sort": Auto, Manual, Switch; image-8): + / Y puts the
    /// cursor on it, Switch (help 1067 "Display a different storage system.") returns to the View House list, as Cancel does.
    /// The Mog Safes, Storage and Mog Locker can only be viewed outside the Mog House (help 640-642: "Items can only be removed
    /// or stored when inside your Mog House"): there they show their own list alone, without the inventory (round 2), but for the
    /// Safes and Locker through a travelling moogle (#1482). A stack
    /// asks how many to move first (the quantity prompt, under the lists), and what cannot move is greyed on both sides
    /// (<see cref="GreyUnmovable"/>). With the cursor on the inventory the help bar reads "Items" and the inventory's count / size
    /// (round 2, retail).
    /// </summary>
    public static class StockUiViewHouse
    {
        public const string MenuName = "mogcont";
        public const int HelpMoveToInventory = 1069;

        /// <summary>
        /// A travelling moogle's storages (<c>storage2</c>, 112 x 232 at 16,96, on the log; menu DAT read 2026-12-23): Mog Safe, Mog
        /// Safe 2, Mog Locker, Mog Satchel, Mog Sack, Mog Case and Mog Wardrobe 1-8 (buttons 1-14), without Storage, each with its
        /// own title ("Mog Safe" / "Leave items in the care of your moogle.", help 349). Retail opens it from a Nomad Moogle's
        /// Storage (local LSB, 2026-12-22, Rabao, #1482).
        /// </summary>
        public const string AwayMenuName = "storage2";

        /// <summary>
        /// The Mog House moogle's storages (<c>storage</c>, 112 x 248 at 16,80, on the log; menu DAT read 2026-12-23): <c>storage2</c>'s
        /// rows with Storage third (buttons 1-15; help 355). Retail opens it from the Mog House menu's Storage (the maintainer's
        /// capture, 2026-11-07, San d'Oria; local LSB, 2026-12-23, Bastok Mines, #1596).
        /// </summary>
        public const string HomeMenuName = "storage";

        /// <summary>Whether a menu is a list of storages: the main menu's View House, the Mog House moogle's or a travelling moogle's.</summary>
        public static bool IsStorageMenu(string name) =>
            name.Equals(MenuName, StringComparison.OrdinalIgnoreCase) || name.Equals(HomeMenuName, StringComparison.OrdinalIgnoreCase)
            || name.Equals(AwayMenuName, StringComparison.OrdinalIgnoreCase);

        /// <summary>The storage's options (<c>itmsortw</c>): Auto (1), Manual (2), Switch (3).</summary>
        public const string OptionsMenu = "itmsortw";
        public const int SwitchButton = 3;

        /// <summary>The inventory list's place beside a storage's list (layout x 198 = the list's 16 + its 182 width; image-7).</summary>
        public const int InventoryX = StockUiItems.RecycleInventoryX;

        /// <summary>"Move an item to your Mog Safe" ... "Move an item to your Mog Wardrobe 8." (ROM/165/75 1070-1084), by storage.</summary>
        public static int HelpMoveTo(ContainerId container) => container switch
        {
            ContainerId.MogSafe => 1070,
            ContainerId.MogSafe2 => 1071,
            ContainerId.Storage => 1072,
            ContainerId.MogLocker => 1073,
            ContainerId.MogSatchel => 1074,
            ContainerId.MogSack => 1075,
            ContainerId.MogCase => 1076,
            ContainerId.Wardrobe => 1077,
            >= ContainerId.Wardrobe2 and <= ContainerId.Wardrobe8 => 1078 + (int)container - (int)ContainerId.Wardrobe2,
            _ => -1,
        };

        /// <summary><c>mogcont</c>'s buttons by storage.</summary>
        private static readonly (int Button, ContainerId Container)[] Buttons =
        {
            (1, ContainerId.MogSafe), (8, ContainerId.MogSafe2), (2, ContainerId.Storage), (3, ContainerId.MogLocker),
            (4, ContainerId.MogSatchel), (5, ContainerId.MogSack), (6, ContainerId.MogCase), (7, ContainerId.Wardrobe),
            (9, ContainerId.Wardrobe2), (10, ContainerId.Wardrobe3), (11, ContainerId.Wardrobe4), (12, ContainerId.Wardrobe5),
            (13, ContainerId.Wardrobe6), (14, ContainerId.Wardrobe7), (15, ContainerId.Wardrobe8),
        };

        /// <summary><c>storage</c>'s buttons by storage.</summary>
        private static readonly (int Button, ContainerId Container)[] HomeButtons =
        {
            (1, ContainerId.MogSafe), (2, ContainerId.MogSafe2), (3, ContainerId.Storage), (4, ContainerId.MogLocker),
            (5, ContainerId.MogSatchel), (6, ContainerId.MogSack), (7, ContainerId.MogCase), (8, ContainerId.Wardrobe),
            (9, ContainerId.Wardrobe2), (10, ContainerId.Wardrobe3), (11, ContainerId.Wardrobe4), (12, ContainerId.Wardrobe5),
            (13, ContainerId.Wardrobe6), (14, ContainerId.Wardrobe7), (15, ContainerId.Wardrobe8),
        };

        /// <summary><c>storage2</c>'s buttons by storage.</summary>
        private static readonly (int Button, ContainerId Container)[] AwayButtons =
        {
            (1, ContainerId.MogSafe), (2, ContainerId.MogSafe2), (3, ContainerId.MogLocker), (4, ContainerId.MogSatchel),
            (5, ContainerId.MogSack), (6, ContainerId.MogCase), (7, ContainerId.Wardrobe), (8, ContainerId.Wardrobe2),
            (9, ContainerId.Wardrobe3), (10, ContainerId.Wardrobe4), (11, ContainerId.Wardrobe5), (12, ContainerId.Wardrobe6),
            (13, ContainerId.Wardrobe7), (14, ContainerId.Wardrobe8),
        };

        public static IReadOnlyList<(int Button, ContainerId Container)> Storages => Buttons;
        public static IReadOnlyList<(int Button, ContainerId Container)> HomeStorages => HomeButtons;
        public static IReadOnlyList<(int Button, ContainerId Container)> AwayStorages => AwayButtons;

        public static bool TryGetStorage(int button, out ContainerId container)
        {
            foreach (var (b, c) in Buttons)
            {
                if (b != button) continue;
                container = c;
                return true;
            }
            container = default;
            return false;
        }

        /// <summary>Whether a storage's items can be moved out away from the Mog House: the Satchel, Sack, Case and Wardrobes (LandSandBoat's 0x029 handler).</summary>
        public static bool MovableAnywhere(ContainerId container) =>
            container is ContainerId.MogSatchel or ContainerId.MogSack or ContainerId.MogCase || IsWardrobe(container);

        /// <summary>
        /// What retail prints in the error colour when a Mog Locker the server gives no access opens (S2C 0x01C usable size 0;
        /// retail on local LSB, 2026-12-12 and 2026-12-14, #1200).
        /// </summary>
        public const string LockerNoAccessMessage = "You do not currently have access to a Mog Locker.";

        /// <summary>Whether a storage is one of the Mog Wardrobes, which take equipment only.</summary>
        public static bool IsWardrobe(ContainerId container) =>
            container == ContainerId.Wardrobe || container is >= ContainerId.Wardrobe2 and <= ContainerId.Wardrobe8;

        /// <summary>The moogle's "I'll look after your items, kupo!" as a storage opens on the Mog House's first floor (ROM/27/76).</summary>
        public const int MoogleMessage = 46;
        public const string MoogleFallback = "I'll look after your items, kupo!";

        /// <summary>
        /// Greys the rows a View House list can't move to <paramref name="to"/>: every row while it is full, worn equipment, and
        /// beside a Mog Wardrobe what is not equipment. A Storage of no slots is full. Stacks priced in your bazaar and worn linkshell
        /// items (<see cref="ItemLockFlag.Linkshell"/>) are greyed too, and beside Storage furnishings, flowerpots and mannequins
        /// (retail on local LSB, 2026-12-24, #1649). Confirm on them only buzzes (retail on local LSB, 2026-12-22, #1482).
        /// </summary>
        public static void GreyUnmovable(List<StockUiItemRow> rows, InventoryState? inventory, ContainerId to, Func<ushort, ItemRecord?>? lookup)
        {
            var (used, total) = StockUiItems.Fill(inventory, to);
            bool full = used >= total;
            for (int i = 0; i < rows.Count; i++)
            {
                if (full || rows[i].Equipped || StockUiItems.IsInBazaar(inventory, rows[i]) || IsWornLinkshell(inventory, rows[i])
                    || (IsWardrobe(to) && !StockUiItems.IsEquipment(lookup?.Invoke(rows[i].ItemId)))
                    || (to == ContainerId.Storage && MogHouseFurniture.IsFurniture(rows[i].ItemId, lookup)))
                    rows[i] = rows[i] with { Greyed = true };
            }
        }

        private static bool IsWornLinkshell(InventoryState? inventory, StockUiItemRow row) =>
            inventory != null && inventory.TryGetItem(row.Container, row.Slot, out var item) && item.LockFlag == ItemLockFlag.Linkshell;

        /// <summary>
        /// The help bar's title over a storage's list. "Mog Safe", "Storage", "Locker", "Satchel" and "M.Ward." are retail's (local
        /// LSB, 2026-12-22, #1482). Retail's "Mog Sack", "Mog Case" and "M.Ward. 5" fit beside its raised count only: GordianXI's
        /// "12/80" on one line would print over their end, so they are shortened, as "Safe 2" is.
        /// </summary>
        public static string Title(ContainerId container) => container switch
        {
            ContainerId.MogSafe2 => "Safe 2",
            ContainerId.MogLocker => "Locker",
            ContainerId.MogSatchel => "Satchel",
            ContainerId.MogSack => "Sack",
            ContainerId.MogCase => "Case",
            ContainerId.Wardrobe => "M.Ward.",
            >= ContainerId.Wardrobe2 and <= ContainerId.Wardrobe8 => $"M.Ward.{(int)container - (int)ContainerId.Wardrobe2 + 2}",
            _ => StockUiItems.ContainerName(container),
        };
    }

    public sealed partial class StockUiOpenMenu
    {
        /// <summary>A View House list's other side: the inventory while the storage has the cursor, the storage while the inventory has it.</summary>
        public ContainerId? StoragePartner { get; internal set; }

        /// <summary>The other side's first row and cursor row, kept while this side has the cursor.</summary>
        internal (int FirstRow, int Selected) StoragePartnerPlace { get; set; } = (0, 1);

        /// <summary>A View House list with the cursor on the inventory: it draws at the right, the storage's list beside it at the left.</summary>
        public bool StorageInventorySide => ItemListKind == StockUiItemListKind.Storage && StoragePartner != null && ItemContainer == ContainerId.Inventory;

        /// <summary>The storage a View House list shows, whichever side has the cursor.</summary>
        public ContainerId StorageContainer => StorageInventorySide && StoragePartner is { } storage ? storage : ItemContainer;
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>Whether the character is in its Mog House (S2C 0x00A); set by the session.</summary>
        public Func<bool>? InMogHouse { get; set; }

        /// <summary>
        /// Whether a storage's items can be moved to the inventory here: never from a Mog Locker the server locked. Away from the Mog
        /// House a travelling moogle's Storage (<paramref name="throughMoogle"/>) moves the Mog Safes' and Locker's items too, while the
        /// main menu's View House beside that moogle only shows them (retail on local LSB, 2026-12-22, Rabao, #1482; LandSandBoat's
        /// 0x029 handler takes them anywhere in such a zone).
        /// </summary>
        public bool CanMoveFromStorage(ContainerId container, bool throughMoogle = false) =>
            !IsLockedLocker(container) && (StockUiViewHouse.MovableAnywhere(container) || InMogHouse?.Invoke() == true
                || (throughMoogle && container is ContainerId.MogSafe or ContainerId.MogSafe2 or ContainerId.MogLocker));

        /// <summary>
        /// Whether a storage is the Mog Locker with no access (an expired lease; S2C 0x01C usable size 0). Retail still opens it, even
        /// in the Mog House: its list alone with the items greyed, no help line, and <see cref="StockUiViewHouse.LockerNoAccessMessage"/>
        /// (XiPackets 0x001C; retail on local LSB, 2026-12-14, #1200).
        /// </summary>
        private bool IsLockedLocker(ContainerId container) => container == ContainerId.MogLocker && Inventory?.GetContainer(container).Locked == true;

        /// <summary>
        /// Whether a list has its storage options (<c>itmsortw</c>) beside it: every storage list but one only viewed, a locked Mog
        /// Locker's (retail on local LSB, 2026-12-14, #1200) or a Mog Safe's outside the Mog House (2026-12-22, #1482), which leaves
        /// the View House list up instead. True for any other list.
        /// </summary>
        public bool HasStorageOptions(StockUiOpenMenu list) =>
            list.ItemListKind != StockUiItemListKind.Storage || list.StoragePartner != null;

        /// <summary>
        /// Opens the list of storages over the main menu or a moogle's (the Mog House's and a travelling one's each have their own),
        /// the storages the server has not given greyed. Call under the lock.
        /// </summary>
        private StockUiOpenMenu? OpenViewHouse(StockUiOpenMenu from)
        {
            var (name, storages) =
                from.Name.Equals(StockUiMogHouse.MoogleMenu, StringComparison.OrdinalIgnoreCase) ? (StockUiViewHouse.HomeMenuName, StockUiViewHouse.HomeStorages)
                : from.Name.Equals(StockUiMogHouse.AwayMoogleMenu, StringComparison.OrdinalIgnoreCase) ? (StockUiViewHouse.AwayMenuName, StockUiViewHouse.AwayStorages)
                : (StockUiViewHouse.MenuName, StockUiViewHouse.Storages);
            var menu = Push(name, from, Array.Empty<string>(), null, null);
            if (menu == null) return null;
            var greyed = new HashSet<int>();
            foreach (var (button, container) in storages)
            {
                // The Mog Locker is never greyed: retail opens it with no slots or no lease ("Locker 0/0", #1200; XiPackets 0x001C). Nor
                // is Storage with no slots ("Storage 0/0", local LSB, 2026-12-22, #1482).
                if (container is ContainerId.MogLocker or ContainerId.Storage) continue;
                if (!StockUiItems.IsAvailable(Inventory, container) || (container == ContainerId.MogSafe2 && Safe2Locked)) greyed.Add(button);
            }
            menu.SetGreyed(greyed.Count > 0 ? greyed : null);
            return menu;
        }

        /// <summary>Opens a storage's item list (View House) over the storage list.</summary>
        private StockUiOpenMenu? OpenStorage(StockUiOpenMenu from, ContainerId container)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiItems.ListMenu, out var definition)) return null;
            bool throughMoogle = from.Name.Equals(StockUiViewHouse.AwayMenuName, StringComparison.OrdinalIgnoreCase);
            var menu = new StockUiOpenMenu(definition, from, Array.Empty<string>(), null, VisibleRowsOf(definition))
            {
                ItemListKind = StockUiItemListKind.Storage,
                ItemContainer = container,
                // A storage that can only be viewed here shows its own list alone (round 2).
                StoragePartner = CanMoveFromStorage(container, throughMoogle) ? ContainerId.Inventory : null,
                ItemLookup = ItemLookup,
                ItemOwner = this,
            };
            lock (_sync)
            {
                FillItemRows(menu);
                menu.SelectedButtonId = 1;
                PushOpen(menu);
            }
            if (IsLockedLocker(container)) ErrorPosted?.Invoke(StockUiViewHouse.LockerNoAccessMessage);
            // Every storage, each time it opens, but only on the Mog House's first floor: a travelling moogle's Storage prints nothing
            // (retail on local LSB, 2026-12-22, #1482), nor does one on the second floor (2026-12-23, #1619).
            else if (InMogHouse?.Invoke() == true) PostMoogleLine(StockUiViewHouse.MoogleMessage, StockUiViewHouse.MoogleFallback);
            Changed?.Invoke();
            return menu;
        }

        /// <summary>
        /// Confirm on a View House item: C2S 0x029 moves it to the other list's first free slot (the storage's item to the
        /// inventory, the inventory's to the storage), a stack after the quantity prompt asks how many. A greyed row does nothing
        /// but buzz (<see cref="RefusesConfirm"/>): in a storage only viewed here, with the other side full, and a worn or placed
        /// item (retail on local LSB, 2026-12-22, #1482). A piece placed on the home's other floor says so (2026-12-23, #1619).
        /// </summary>
        private void MoveFromStorage(StockUiOpenMenu list, StockUiItemRow row)
        {
            if (row.OnOtherFloor) ReplyPosted?.Invoke(MenuText(StockUiMogHouse.OtherFloorMessage, StockUiMogHouse.OtherFloorNotice));
            if (row.Greyed) return;
            if (ItemMove == null)
            {
                NoticePosted?.Invoke("Items cannot be moved in this session.");
                return;
            }
            if (row.Count > 1) OpenItemQuantity(list, list, row, restore: false, storageMove: true);
            else SendStorageMove(list, row, 1);
        }

        /// <summary>Sends C2S 0x029 for <paramref name="count"/> of a View House row to the other list's first free slot.</summary>
        private void SendStorageMove(StockUiOpenMenu list, StockUiItemRow row, uint count)
        {
            var move = ItemMove;
            if (move == null) return;
            var to = list.StorageInventorySide ? list.StorageContainer : ContainerId.Inventory;
            _ = SendItemAsync(() => move(count, row.Container, row.Slot, to, StockUiItems.AnyFreeSlot), "Move");
        }

        /// <summary>
        /// Left / Right in a View House list moves the cursor to the other list (Right from the storage to the inventory, Left
        /// back), each keeping its own place (image-7). False when the top menu is not one. Call under the lock.
        /// </summary>
        private bool TryMoveStorageSide(InputAction direction)
        {
            if (_open.Length == 0 || direction is not (InputAction.MenuLeft or InputAction.MenuRight)) return false;
            var list = _open[^1];
            if (list.ItemListKind != StockUiItemListKind.Storage || list.StoragePartner is not { } partner || list.IsManualSort) return false;
            bool toInventory = direction == InputAction.MenuRight;
            if (toInventory == list.StorageInventorySide) return true;
            var here = (list.FirstRow, list.SelectedButtonId);
            var there = list.StoragePartnerPlace;
            list.StoragePartner = list.ItemContainer;
            list.ItemContainer = partner;
            list.StoragePartnerPlace = here;
            FillItemRows(list);
            list.FirstRow = Math.Clamp(there.FirstRow, 0, Math.Max(0, list.ItemRows.Count - list.VisibleRows));
            list.ScrollFrom = list.FirstRow;
            list.SelectedButtonId = Math.Clamp(there.Selected, 1, Math.Max(1, Math.Min(list.VisibleRows, list.ItemRows.Count)));
            return true;
        }

        /// <summary>Switch in a storage's options: back to the View House list (the storage's list and its options close).</summary>
        private void SwitchStorage(StockUiOpenMenu options)
        {
            lock (_sync)
            {
                int index = Array.IndexOf(_open, options.Parent);
                if (index > 0) _open = _open[..index];
            }
            Changed?.Invoke();
        }
    }
}

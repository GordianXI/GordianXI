// src/Gordian.App/Graphics/StockUiItemWindow.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the Items window (#351) and the Equipment window (#352) client content over their DAT frames, laid out after
    /// the maintainer's retail captures (2026-10-11, 2560 x 1440, the UI 1:1; measured on 3-10x crops):
    /// <list type="bullet">
    /// <item>the item list (<c>inventor</c>): per row the item's icon in the row's 16 x 16 slot box with the count of a stack
    /// over the icon's bottom right (a small white digit, 2 px in from the box's right edge), the name from 19 px after the
    /// row's origin; worn items' names light green (sampled peak (183, 255, 213)), the row under the cursor pale yellow
    /// (peak (255, 255, 220)); the scrollbar at the right;</item>
    /// <item>the help bar at the top of the screen (<c>titlewin</c> "Items" with the fraction "29/30" after it, <c>helpwind</c>
    /// the help of the window taking input), as the check window's;</item>
    /// <item>the description window: at the bottom left (on the log's top edge, or the screen's bottom while the log is
    /// hidden) while the list or Use / Drop takes input (retail, #1090), beside the count box at the bottom while a count
    /// is chosen; under the grid at x 130 in the Equipment window; under a storage's list and the inventory beside it, the
    /// empty box on an empty slot (#1150), but at the bottom left for a storage only viewed (its list alone);</item>
    /// <item>the Equipment grid: the worn items' icons over the slots (the slot labels stay under them: weapon icons are
    /// transparent and show "Main" through them), the stats side (<c>persona</c>), the "Current Gil" window under it, the
    /// Attack / Defense values and the eight element marks drawn bright with their values, and the storage's equipment in
    /// the list beside the grid, headed "Storage Options ▶".</item>
    /// </list>
    /// </summary>
    public static class StockUiItemWindow
    {
        /// <summary>The description window's top under a list or the grid (layout y 240, the DAT's item info place).</summary>
        public const float DescriptionTop = StockUiItemInfoWindow.DefaultTop;

        /// <summary>
        /// The stats side (<c>persona</c>, retail capture 2026-10-11): the four top lines at y 6, 18, 31, 43 (12.5 px apart) from x 5; HP, MP
        /// "current/max" right-aligned at 104; TP right-aligned at 75; each stat's base right-aligned at 64 and its bonus
        /// from 66 on the baked rows (HP y 58 ... CHR y 174).
        /// </summary>
        private static readonly float[] TopLinesY = { 6, 18, 31, 43 };
        private static readonly float[] StatRowsY = { 58, 70, 82, 96, 109, 122, 135, 148, 161, 174 };
        private const float StatsTextX = 5, VitalsRight = 104, TpRight = 75, BaseRight = 64, BonusX = 66;

        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);
        private static readonly UiColor GreyTint = new(0x48, 0x48, 0x48, 0x80);

        /// <summary>Worn items' names (retail capture: peak (183, 255, 213), light green).</summary>
        internal static readonly UiColor EquippedTint = new(0x5C, 0x80, 0x6A, 0x80);

        /// <summary>
        /// Temporary items' names (#596): pale peach, sampled peak (255, 231, 198) on the retail client on local LSB
        /// (2026-11-20, <c>596-temp-items-main-list-on-inventory.png</c>). **Differs from the issue**, which said light blue.
        /// </summary>
        internal static readonly UiColor TemporaryTint = new(0x80, 0x74, 0x63, 0x80);

        /// <summary>
        /// Usable items' names in the main menu's and the command menu's Items lists (#624): pale yellow, sampled peak
        /// (255, 255, 194) on the retail client on local LSB (2026-11-20, <c>596-temp-items-main-list-on-inventory.png</c>:
        /// the crystals and Silent Oil; Carrot Broth, a jug with no CanUse flag, stays white).
        /// </summary>
        internal static readonly UiColor UsableTint = new(0x80, 0x80, 0x61, 0x80);

        /// <summary>
        /// A worn enchanted piece whose Use is ready (#624 round 3): light blue, sampled peak (159, 254, 255) on the maintainer's
        /// retail capture (2026-11-24, image-11: Hi-Elixir Tank in the Items list).
        /// </summary>
        internal static readonly UiColor UseReadyTint = new(0x50, 0x7F, 0x80, 0x80);

        /// <summary>The row under the cursor (retail capture: peak (255, 255, 220), pale yellow).</summary>
        private static readonly UiColor SelectedRowTint = new(0x80, 0x80, 0x6E, 0x80);

        /// <summary>A set list's "Remove piece." and "Keep same piece." (maintainer retail capture 2026-10-13, image-12: pale yellow).</summary>
        private static readonly UiColor SetActionTint = new(0x80, 0x80, 0x5C, 0x80);

        /// <summary>A set slot list's description: under the set's grid at x 16 (image-13).</summary>
        private const float EquipSetDescriptionX = 16;

        /// <summary>
        /// A material already in the synthesis grid: salmon, sampled peak (255, 161, 108) on the retail client on local LSB
        /// (2026-12-14, #1255; the sample includes the window's backdrop, #849), scaled from GordianXI's own render of the old
        /// red tint (0x80, 0x34, 0x34), which peaked at (255, 104, 104) on the same row.
        /// </summary>
        private static readonly UiColor SynthesisPlacedTint = new(0x80, 0x50, 0x36, 0x80);

        /// <summary>
        /// A stack already in a trade slot (#913): orange, sampled peak (255, 180, 123) on the retail client on local LSB
        /// (2026-12-07, Fire Crystal in a player trade and the hand-over window). The sample includes the window's backdrop
        /// (#849), as the other sampled list colours do.
        /// </summary>
        private static readonly UiColor TradePlacedTint = new(0x80, 0x5A, 0x3E, 0x80);

        /// <summary>
        /// The item picked to move in Manual sort: salmon, sampled peak (255, 157, 114) on the retail client on local LSB
        /// (2026-12-11, #1090; the sample includes the window's backdrop, #849). Scaled from GordianXI's own render of the old
        /// tint (0x80, 0x60, 0x2E), which peaked at (253, 189, 90) on the same row.
        /// </summary>
        internal static readonly UiColor PickedTint = new(0x80, 0x50, 0x3A, 0x80);

        /// <summary>The stats side's bonuses (peak (110, 212, 116), green).</summary>
        private static readonly UiColor BonusTint = new(0x37, 0x6A, 0x3A, 0x80),
            MalusTint = new(0x80, 0x40, 0x40, 0x80);

        /// <summary>
        /// The stats side's main job line while <see cref="StockUiCharacterStats.XpCappedOrMeritMode"/> is set (peak (58, 161,
        /// 214), blue: the Bard of the 2026-10-11 capture), white otherwise (#1170: retail under Ashita on local LSB,
        /// 2026-12-12, in the Equipment and Status windows; mastery and the level alone don't matter). The sub job stays white.
        /// </summary>
        internal static readonly UiColor MainJobTint = new(0x1D, 0x50, 0x6B, 0x80);

        /// <summary>The main job line's colour: <see cref="MainJobTint"/> on the capped-or-merit-mode bit, else white (#1170).</summary>
        internal static UiColor? MainJobLineTint(StockUiCharacterStats stats) => stats.XpCappedOrMeritMode ? MainJobTint : null;

        /// <summary>An item list: rows, scrollbar, the help bar, the bin's companion inventory list and the description.</summary>
        public static void DrawList(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, long timestamp, StockUiScreen screen)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            var frame = definition.Frame;
            float first = StockUiMenuWindow.ScrolledFirstRow(menu, timestamp);
            int picked = menu.ManualSortFrom ?? -1;
            int selected = menu.HidesTradeCursor || menu.HidesItemCursor ? -1 : menu.EntryIndex(menu.SelectedButtonId);
            DrawRows(renderer, library, font, logFont, menu, definition, placement, menu.ItemRows, first, selected, picked);

            if (menu.ItemListKind == StockUiItemListKind.RecycleBin && library.TryGetMenu(StockUiItems.ListMenu, out var inventor))
            {
                // The inventory beside the bin (retail capture: the two lists side by side, the inventory not taking the cursor).
                var at = StockUiWindowPlacement.Beside(placement, frame, StockUiItems.RecycleInventoryX, frame.Y);
                DrawCompanion(renderer, library, font, logFont, menu, inventor, at, menu.CompanionRows);
            }
            else if (menu.ItemListKind == StockUiItemListKind.Storage && menu.StoragePartner != null && library.TryGetMenu(StockUiItems.ListMenu, out var other))
            {
                // View House (#23, image-7): the storage at the left, the inventory at the right; the list with the cursor is
                // drawn on its own side (the HUD moved it right for the inventory), the other one beside it.
                float shift = (StockUiViewHouse.InventoryX - frame.X) * s;
                var at = placement with { X = menu.StorageInventorySide ? placement.X - shift : placement.X + shift };
                DrawCompanion(renderer, library, font, logFont, menu, other, at, menu.CompanionRows);
            }

            // The help bar and the description keep to the storage's place while the inventory beside it has the cursor (#23).
            if (menu.StorageInventorySide) placement = placement with { X = placement.X - (StockUiViewHouse.InventoryX - frame.X) * s };
            if (menu.ItemHelpBar is { } bar) DrawHelpBar(renderer, library, font, logFont, menu, bar, placement, screen);
            // Retail draws no item info while the Auction House's Sell / Cancel is open over the sell list (2026-12-10, #948).
            if (menu.ItemListKind == StockUiItemListKind.AuctionSell && menu.AuctionRowChosen && !menu.AuctionSaleConfirm) return;
            // On "Storage Options" the Equipment list's item info window is drawn empty (#1091, retail on local LSB 2026-12-11).
            if (menu.ItemListKind == StockUiItemListKind.Equipment) DrawDescription(renderer, library, font, logFont, menu, placement,
                menu.EquipSetNumber > 0 ? EquipSetDescriptionX : StockUiItems.EquipDescriptionX, placement.Y + (DescriptionTop - frame.Y) * s,
                emptyWhenNone: menu.EquipSetNumber == 0);
            else if (menu.ItemListKind == StockUiItemListKind.Picker && menu.Parent is { IsTradeWindow: true } or { IsDeliveryWindow: true }) DrawDescription(renderer, library, font, logFont, menu, placement,
                // The trade picker's: under the trade windows beside "Current Gil", with the count prompt open too (retail, 2026-12-07, #868).
                StockUiTrade.DescriptionX, placement.Y + (DescriptionTop - frame.Y) * s);
            else if (menu.ItemListKind is StockUiItemListKind.SynthesisMaterials or StockUiItemListKind.SynthesisHistory)
            {
                // Under the synthesis grid at (16, 240), as the video and the History capture show it; beside the count prompt
                // while that stands there (retail on local LSB, 2026-12-12, #1156).
                DrawDescription(renderer, library, font, logFont, menu, placement,
                    menu.ShowsQuantity ? StockUiItems.EquipDescriptionX : StockUiSynthesis.DescriptionX, placement.Y + (DescriptionTop - frame.Y) * s);
            }
            else if (menu.ShowsQuantity) DrawDescription(renderer, library, font, logFont, menu, placement,
                StockUiItems.EquipDescriptionX, null, screen);
            // The sell list under the Auction House's fee or "Place ... ?" question: the item under the list, at the list's bottom
            // (retail on local LSB, 2026-12-10, #946, #948); browsing it, at the bottom left as the Items list's.
            else if (menu.AuctionSaleConfirm) DrawDescription(renderer, library, font, logFont, menu, placement, frame.X,
                placement.Y + (DescriptionTop - frame.Y) * s);
            // A storage's list with the inventory beside it (View House, the moogle's Storage): right under the lists, its left
            // edge on the storage's, and the empty box with its bare slot on an empty slot (retail on local LSB, 2026-12-12,
            // #1150). A storage only viewed here (its list alone, an expired Mog Locker in the Mog House too) keeps the Items
            // list's place at the bottom left on the log (the maintainer's retail capture, PR #1167 review).
            else if (menu.ItemListKind == StockUiItemListKind.Storage && menu.StoragePartner != null) DrawDescription(renderer, library, font, logFont, menu, placement, frame.X,
                placement.Y + (DescriptionTop - frame.Y) * s, emptyWhenNone: true);
            // With Use / Drop open too it stays at the bottom left (retail on local LSB, 2026-12-11, #1090).
            else DrawDescription(renderer, library, font, logFont, menu, placement, frame.X, null, screen);
        }

        /// <summary>Draws item rows over a list frame's row buttons (clipped to the rows, sliding while the list scrolls).</summary>
        private static void DrawRows(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu, UiMenuDefinition definition,
            StockUiPlacement placement, IReadOnlyList<StockUiItemRow> rows, float first, int selected, int picked)
        {
            if (definition.FindButton(1) is not { } firstRow || rows.Count == 0) return;
            float s = placement.Scale;
            var frame = definition.Frame;
            var now = DateTime.UtcNow;
            var secondRow = definition.FindButton(2);
            float pitch = StockUiMenuWindow.RowPitch(firstRow, secondRow);
            int visible = 0;
            foreach (var b in definition.Buttons) if (StockUiMenuController.IsSelectable(b)) visible++;
            float areaX = placement.X + firstRow.X * s, areaY = placement.Y + firstRow.Y * s;
            renderer.SetClip(placement.X, areaY, frame.Width * s, visible * pitch * s);
            int from = Math.Max(0, (int)Math.Floor(first) - 1), to = Math.Min(rows.Count - 1, (int)Math.Ceiling(first) + visible);
            for (int i = from; i <= to; i++)
            {
                var row = rows[i];
                float ry = areaY + (i - first) * pitch * s;
                if (row.IsStorageOptions)
                {
                    // The wardrobe's number box is checked on the Equipment window's lists only (#1091), not Equipment Sets'.
                    int wardrobe = menu.EquipSetNumber == 0 ? StockUiItems.WardrobeNumber(row.Container) : 0;
                    DrawStorageOptions(renderer, library, font, areaX, ry, firstRow.Height, s, wardrobe);
                    continue;
                }
                // A worn piece whose Use is not ready: grey in the command menu's list, the worn green in the main menu's;
                // ready, light blue in both (round 3 of the 2026-11-22 test).
                bool commandList = menu.ItemListKind == StockUiItemListKind.Usable;
                bool grey = row.Greyed || (commandList && row.IsGreyedAt(now));
                // A stack in a trade slot is orange though Confirm refuses it; in the synthesis grid, salmon unless greyed, under
                // the cursor too (retail on local LSB, 2026-12-12, #1156).
                bool selectedTint = i == selected && row.PlacedIn != StockUiRowPlacedIn.SynthesisGrid;
                UiColor? tint = i == picked ? PickedTint : selectedTint ? SelectedRowTint : row.PlacedIn == StockUiRowPlacedIn.TradeSlot ? TradePlacedTint
                    : grey ? GreyTint : row.PlacedIn == StockUiRowPlacedIn.SynthesisGrid ? SynthesisPlacedTint
                    : row.IsUseReadyAt(now) && menu.ItemListKind is StockUiItemListKind.Items or StockUiItemListKind.Usable ? UseReadyTint
                    : row.Equipped ? EquippedTint
                    : row.IsTemporary ? TemporaryTint : row.SetAction != StockUiSetRowAction.None ? SetActionTint
                    // Crystal Synthesis's crystals too (retail on local LSB, 2026-12-12, #1156).
                    : row.Usable && menu.ItemListKind is StockUiItemListKind.Items or StockUiItemListKind.Usable or StockUiItemListKind.Crystals ? UsableTint : null;
                // A linkpearl, sack or shell takes its linkshell's colour (#490 round 1).
                UiColor? iconTint = null;
                if (row.LinkshellColor != 0)
                {
                    var (r, g, b) = StockUiLinkshellColors.Rgb(row.LinkshellColor);
                    iconTint = StockUiNamePlates.PearlTint(r, g, b);
                }
                StockUiItemRows.Draw(renderer, font, menu.ItemLookup, StockUiItemRowStyle.ItemList, areaX, ry, firstRow.Height, s, row.ItemId, row.Name, tint,
                    row.ShowsCount ? (int)row.Count : null, iconTint: iconTint, logFont: logFont);
            }
            renderer.ClearClip();
            if (rows.Count > visible) StockUiMenuWindow.DrawScrollbar(renderer, library, placement, frame, first, rows.Count, visible);
        }

        /// <summary>
        /// The Equipment list's first row (retail capture 2026-10-11): "Storage Options" in the menus' bold italic (the title
        /// font) from 34 px into the row, then the white right arrow the menu labels use ("Chat ▶": <c>keytop</c> 243,95
        /// 10 x 12 with its shadow 2 px down and right; #1091). With a Mog Wardrobe shown, the row's slot box holds the
        /// wardrobe's number (<see cref="DrawStorageNumber"/>).
        /// </summary>
        private static void DrawStorageOptions(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, float x, float y, float rowHeight, float s,
            int wardrobe)
        {
            const float TextX = 34, ArrowGap = 3;
            var titles = StockUiTitleText.For(library);
            float width = titles.Measure(StockUiItems.StorageOptionsText, font);
            float textY = y + (rowHeight - 11) * 0.5f * s;
            if (wardrobe > 0) DrawStorageNumber(renderer, font, x, y, s, wardrobe);
            titles.Draw(renderer, StockUiItems.StorageOptionsText, x + TextX * s, textY, s, font);
            float arrowX = x + (TextX + width + ArrowGap) * s, arrowY = y + (rowHeight - ArrowHeight) * 0.5f * s;
            renderer.DrawTextureRect(ArrowTexture, ArrowSourceX, ArrowSourceY, ArrowWidth, ArrowHeight, arrowX + 2 * s, arrowY + 2 * s,
                ArrowWidth * s, ArrowHeight * s, ArrowShadow);
            renderer.DrawTextureRect(ArrowTexture, ArrowSourceX, ArrowSourceY, ArrowWidth, ArrowHeight, arrowX, arrowY, ArrowWidth * s, ArrowHeight * s, White);
        }

        /// <summary>The menu labels' right arrow (<c>keytops3</c> #1 "Chat ▶" draws it from <c>keytop</c>).</summary>
        private const string ArrowTexture = "keytop";
        private const float ArrowSourceX = 243, ArrowSourceY = 95, ArrowWidth = 10, ArrowHeight = 12;
        private static readonly UiColor ArrowShadow = new(0x00, 0x00, 0x00, 0x60);

        /// <summary>
        /// The wardrobe's number on the Storage Options row's 16 x 16 slot box (#1091, retail on local LSB 2026-12-11): the
        /// wardrobe's colour over the box, strong at its top (alpha 0x70, estimated) and gone at its bottom, the digit white in the menu font, centred.
        /// The cursor's orange edge on the box in the captures is the cursor's own, as on any row.
        /// </summary>
        private static void DrawStorageNumber(StockUiRenderer renderer, UiFont font, float x, float y, float s, int wardrobe)
        {
            const short Box = 16;
            Quad(renderer, x, y, s, Box, Box, WardrobeColour(wardrobe, 0x70), WardrobeColour(wardrobe, 0x70), WardrobeColour(wardrobe, 0),
                WardrobeColour(wardrobe, 0));
            string digit = wardrobe.ToString(CultureInfo.InvariantCulture);
            renderer.DrawText(font, digit, x + (Box * s - font.MeasureWidth(digit) * s) * 0.5f, y + (Box * s - font.LineHeight * s) * 0.5f, s);
        }

        /// <summary>A list drawn beside another window without the cursor: its frame, slot boxes and rows from <paramref name="firstRow"/>.</summary>
        internal static void DrawCompanion(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            UiMenuDefinition inventor, StockUiPlacement at, IReadOnlyList<StockUiItemRow> rows, int firstRow = 0)
        {
            renderer.DrawMenu(inventor, at, includeButtons: true, opaqueBody: true);
            DrawRows(renderer, library, font, logFont, menu, inventor, at, rows, firstRow, -1, -1);
        }

        private static string SlotName(EquipSlotId slot) => slot switch
        {
            EquipSlotId.Ranged => "Range",
            EquipSlotId.Ear1 => "Left Ear",
            EquipSlotId.Ear2 => "Right Ear",
            EquipSlotId.Ring1 => "Left Ring",
            EquipSlotId.Ring2 => "Right Ring",
            _ => slot.ToString(),
        };

        /// <summary>
        /// The Equipment grid: the worn items' icons, the stats side and gil at its left, Attack / Defense and the resistances,
        /// the storage's equipment beside it (until Confirm on a slot opens the slot's list there), the help bar and the slot's
        /// item description under the grid.
        /// </summary>
        public static void DrawEquipment(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, StockUiScreen screen)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            var frame = definition.Frame;
            // A piece worn from a Mog Wardrobe shows the wardrobe's number at its icon's top right (#1091, retail on local LSB
            // 2026-12-11), as a stack's count is drawn over a list icon.
            StockUiItemGrid.Draw(renderer, menu.ItemLookup, definition, placement, menu.EquippedItemIn, (button, item, x, y) =>
            {
                if (item != 0 && menu.WornWardrobeIn(button.ButtonId) is int wardrobe and > 0) DrawWardrobeNumber(renderer, font, x, y, s, wardrobe);
            });
            DrawStats(renderer, library, font, menu, placement);
            DrawCombatStats(renderer, font, menu, placement);
            if (library.TryGetMenu(StockUiItems.GilMenu, out var gil) && menu.Inventory is { } inventory)
            {
                // "Current Gil" under the stats side (retail capture: 16,240 as the DAT authors it), the amount right-aligned.
                StockUiMenuWindow.DrawGilWindow(renderer, font, gil, StockUiWindowPlacement.Beside(placement, frame, gil.Frame), inventory.Gil);
            }
            if (!menu.IsListOpen && library.TryGetMenu(StockUiItems.ListMenu, out var inventor))
            {
                var at = StockUiWindowPlacement.Beside(placement, frame, StockUiItems.EquipListX, inventor.Frame.Y);
                DrawCompanion(renderer, library, font, logFont, menu, inventor, at, menu.CompanionRows);
            }
            if (menu.ItemHelpBar is { } bar) DrawHelpBar(renderer, library, font, logFont, menu, bar, placement, screen);
            // With the cursor on the grid the item info window stands beside "Current Gil", empty on an empty slot (#1172).
            if (!menu.IsListOpen) DrawDescription(renderer, library, font, logFont, menu, placement, StockUiItems.EquipDescriptionX,
                placement.Y + (DescriptionTop - frame.Y) * s, emptyWhenNone: true);
        }

        /// <summary>
        /// Where a grid icon's wardrobe number goes: its right edge <see cref="WardrobeDigitRight"/> px into the 32 x 32 slot and
        /// its cell's top <see cref="WardrobeDigitTop"/> px down, in the stack counts' small white font (#1091: the retail
        /// capture's digits end 2 px in from the slot's right edge and start 5 px below its top, measured beside GordianXI's).
        /// </summary>
        private const float WardrobeDigitRight = 30, WardrobeDigitTop = 2;

        /// <summary>
        /// Each Mog Wardrobe's colour (#1091): retail on local LSB, 2026-12-11, a WAR/SAM wearing pieces from all eight, the peak
        /// of the tab at each worn icon's top right: 1 (47, 47, 182) blue, 2 (182, 182, 1) yellow, 3 (47, 182, 47) green,
        /// 4 (182, 47, 47) red, 5 (138, 1, 138) purple, 6 (92, 138, 182) light blue, 7 (182, 182, 182) white, 8 (47, 47, 47).
        /// </summary>
        private static readonly UiColor[] WardrobeColours =
        {
            new(0x18, 0x18, 0x5B, 0x80), new(0x5B, 0x5B, 0x01, 0x80), new(0x18, 0x5B, 0x18, 0x80), new(0x5B, 0x18, 0x18, 0x80),
            new(0x45, 0x01, 0x45, 0x80), new(0x2E, 0x45, 0x5B, 0x80), new(0x5B, 0x5B, 0x5B, 0x80), new(0x18, 0x18, 0x18, 0x80),
        };

        /// <summary>The wardrobe's colour at <paramref name="alpha"/> (0x80 = opaque).</summary>
        private static UiColor WardrobeColour(int wardrobe, byte alpha) => WardrobeColours[(wardrobe - 1) % WardrobeColours.Length] with { A = alpha };

        /// <summary>
        /// The wardrobe's tab over a grid icon's top right quarter (#1091, same capture): a 2 px edge along the slot's top (full
        /// from the corner, fading toward the slot's middle) and right (about 0.8 at the corner, gone 16 px down), and a faint
        /// tint of the quarter fading toward its bottom left. The shape is read off 20x crops; the tint's strength is an estimate.
        /// </summary>
        private static void DrawWardrobeTab(StockUiRenderer renderer, float x, float y, float s, int wardrobe)
        {
            const short Half = 16, Edge = 2;
            byte none = 0, faint = 0x24, tint = 0x58, edge = 0x68, full = 0x80;
            Quad(renderer, x + Half * s, y, s, Half, Half, WardrobeColour(wardrobe, faint), WardrobeColour(wardrobe, tint),
                WardrobeColour(wardrobe, none), WardrobeColour(wardrobe, faint));
            Quad(renderer, x + Half * s, y, s, Half, Edge, WardrobeColour(wardrobe, edge), WardrobeColour(wardrobe, full),
                WardrobeColour(wardrobe, edge), WardrobeColour(wardrobe, full));
            Quad(renderer, x + (2 * Half - Edge) * s, y + Edge * s, s, Edge, Half - Edge, WardrobeColour(wardrobe, edge),
                WardrobeColour(wardrobe, edge), WardrobeColour(wardrobe, none), WardrobeColour(wardrobe, none));
        }

        /// <summary>
        /// A flat quad <paramref name="width"/> x <paramref name="height"/> layout px at screen (<paramref name="x"/>,
        /// <paramref name="y"/>), with a colour at each corner, from a white texel of <c>gauge</c>.
        /// </summary>
        private static void Quad(StockUiRenderer renderer, float x, float y, float s, short width, short height, UiColor topLeft, UiColor topRight,
            UiColor bottomLeft, UiColor bottomRight)
        {
            renderer.DrawPart(new UiSpritePart
            {
                TopLeft = new UiPoint(0, 0), TopRight = new UiPoint(width, 0), BottomLeft = new UiPoint(0, height), BottomRight = new UiPoint(width, height),
                SourceX = 1, SourceY = 1, SourceWidth = 1, SourceHeight = 1,
                ColorTopLeft = topLeft, ColorTopRight = topRight, ColorBottomLeft = bottomLeft, ColorBottomRight = bottomRight,
                TextureName = "menu    gauge",
            }, x, y, s);
        }

        /// <summary>The wardrobe's tab and number over a worn grid icon at screen (<paramref name="x"/>, <paramref name="y"/>) (#1091).</summary>
        private static void DrawWardrobeNumber(StockUiRenderer renderer, UiFont font, float x, float y, float s, int wardrobe)
        {
            DrawWardrobeTab(renderer, x, y, s, wardrobe);
            float ts = s * StockUiPartyWindow.TextScale;
            string text = wardrobe.ToString(CultureInfo.InvariantCulture);
            renderer.DrawText(font, text, x + WardrobeDigitRight * s - font.MeasureWidth(text) * ts, y + WardrobeDigitTop * s, ts);
        }

        /// <summary>
        /// The Mannequin window (#93, image-49): what it wears over the <c>inspect</c> grid, the Storage's equipment beside it until a
        /// slot's list opens there, the help bar and, under both, the item window with the item under the cursor.
        /// </summary>
        public static void DrawMannequin(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, StockUiScreen screen)
        {
            float s = placement.Scale;
            var frame = menu.Menu.Frame;
            StockUiItemGrid.Draw(renderer, menu.ItemLookup, menu.Menu, placement, menu.MannequinItemIn);
            if (!menu.IsListOpen && library.TryGetMenu(StockUiItems.ListMenu, out var inventor))
            {
                var at = StockUiWindowPlacement.Beside(placement, frame, StockUiMogHouse.MannequinListX, inventor.Frame.Y);
                DrawCompanion(renderer, library, font, logFont, menu, inventor, at, menu.CompanionRows);
            }
            if (menu.ItemHelpBar is { } bar) DrawHelpBar(renderer, library, font, logFont, menu, bar, placement, screen);
            if (!menu.IsListOpen) DrawDescription(renderer, library, font, logFont, menu, placement, frame.X, placement.Y + (DescriptionTop - frame.Y) * s, emptyWhenNone: true);
        }

        /// <summary>The stats side (<c>persona</c>, authored at 16,48 left of the grid), as the retail capture lays it out.</summary>
        internal static void DrawStats(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiOpenMenu menu, StockUiPlacement placement)
        {
            if (!library.TryGetMenu(StockUiItems.StatsMenu, out var persona)) return;
            float s = placement.Scale;
            var frame = menu.Menu.Frame;
            var at = StockUiWindowPlacement.Beside(placement, frame, persona.Frame);
            DrawStatsSide(renderer, font, persona, at, menu.CharacterStats?.Invoke());
        }

        /// <summary>
        /// A stats side (<c>windowps</c> #8: the Equipment window's <c>persona</c> and the Status window's <c>statuswi</c>) at
        /// <paramref name="at"/>, with <paramref name="stats"/> laid out in it.
        /// </summary>
        internal static void DrawStatsSide(StockUiRenderer renderer, UiFont font, UiMenuDefinition panel, StockUiPlacement at, StockUiCharacterStats? stats)
        {
            float s = at.Scale;
            renderer.DrawMenu(panel, at, includeButtons: false, opaqueBody: true);
            if (stats == null) return;
            float ts = s * StockUiPartyWindow.TextScale;
            // A long main job ("Lv99 Puppetmaster") is squeezed into the panel, as retail does (Status capture 0:08).
            void Left(int line, string text, UiColor? tint = null) => StockUiTextBoxes.DrawFitted(renderer, font, text, at.X + StatsTextX * s,
                at.Y + TopLinesY[line] * s, ts, (panel.Frame.Width - StatsTextX - 2) * s, font.LineHeight * ts, tint);
            void Right(float right, float y, string text, UiColor? tint = null) =>
                renderer.DrawText(font, text, at.X + right * s - font.MeasureWidth(text) * ts, at.Y + y * s, ts, tint);
            Left(0, stats.Name);
            Left(1, stats.MainJob, MainJobLineTint(stats));
            Left(2, stats.SubJob);
            Left(3, stats.ItemLevelLine);
            var inv = CultureInfo.InvariantCulture;
            Right(VitalsRight, StatRowsY[0], string.Create(inv, $"{stats.Hp}/{stats.MaxHp}"));
            Right(VitalsRight, StatRowsY[1], string.Create(inv, $"{stats.Mp}/{stats.MaxMp}"));
            Right(TpRight, StatRowsY[2], stats.Tp.ToString(inv));
            for (int i = 0; i < 7 && i < stats.BaseStats.Count; i++)
            {
                float y = StatRowsY[3 + i];
                Right(BaseRight, y, stats.BaseStats[i].ToString(inv));
                int bonus = i < stats.StatBonuses.Count ? stats.StatBonuses[i] : 0;
                if (bonus != 0)
                {
                    renderer.DrawText(font, string.Create(inv, $"{(bonus > 0 ? "+" : "")}{bonus}"), at.X + BonusX * s, at.Y + y * s, ts, bonus > 0 ? BonusTint : MalusTint);
                }
            }
        }

        /// <summary>
        /// The grid frame (<c>frames</c> #13) bakes in "Attack" (4..47, y 148) and "Defense" (98..142) under the slots and two
        /// rows of four faint element marks (<c>colorbal</c>, 10 x 10) at x 6, 50, 94, 138 and y 162 / 176, coloured (read from
        /// the texture) Fire, Wind, Thunder, Light over Ice, Earth, Water, Dark. Retail (capture 2026-10-11) draws the marks
        /// bright and the values right after them: Attack from x 46, Defense from 142, each resistance from the mark's x + 12.
        /// </summary>
        private static readonly (float X, float Y, int Element, float SourceX, float SourceY)[] ElementMarks =
        {
            (6, 162, 0, 32, 1), (50, 162, 2, 16, 1), (94, 162, 4, 48, 16), (138, 162, 6, 0, 16),
            (6, 176, 1, 48, 1), (50, 176, 3, 16, 16), (94, 176, 5, 0, 1), (138, 176, 7, 32, 16),
        };

        private const float AttackX = 46, DefenseX = 142, CombatY = 150, ResistInset = 12;

        private static void DrawCombatStats(StockUiRenderer renderer, UiFont font, StockUiOpenMenu menu, StockUiPlacement placement)
        {
            float s = placement.Scale;
            float ts = s * StockUiPartyWindow.TextScale;
            foreach (var (x, y, _, sx, sy) in ElementMarks)
            {
                renderer.DrawTextureRect("colorbal", sx, sy, 14, 14, placement.X + x * s, placement.Y + y * s, 10 * s, 10 * s, White);
            }
            if (menu.CharacterStats?.Invoke() is not { } stats) return;
            var inv = CultureInfo.InvariantCulture;
            renderer.DrawText(font, stats.Attack.ToString(inv), placement.X + AttackX * s, placement.Y + CombatY * s, ts);
            renderer.DrawText(font, stats.Defense.ToString(inv), placement.X + DefenseX * s, placement.Y + CombatY * s, ts);
            if (stats.Resistances is not { } resistances) return;
            foreach (var (x, y, element, _, _) in ElementMarks)
            {
                if (element >= resistances.Count) continue;
                renderer.DrawText(font, resistances[element].ToString(inv), placement.X + (x + ResistInset) * s, placement.Y + y * s, ts);
            }
        }

        /// <summary>
        /// An item window's help bar (<see cref="StockUiHelpBar"/>) at its authored places beside the window: the title with the
        /// list's "23/30" fraction, and the help line of the window taking input.
        /// </summary>
        internal static void DrawHelpBar(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiItemHelpBar bar, StockUiPlacement placement, StockUiScreen screen)
        {
            string? text = bar.HelpText ?? (bar.HelpTextId >= 0 ? menu.ItemHelpText(bar.HelpTextId) : null);
            StockUiHelpBar.DrawBeside(renderer, library, font, logFont, bar.Title, text, placement, menu.Menu.Frame, screen, bar.Numerator, bar.Denominator);
        }

        /// <summary>
        /// The described item's page in the item info window (<see cref="StockUiItemInfoWindow"/>) at layout x
        /// <paramref name="layoutX"/>: at <paramref name="top"/> (screen px) when given, else with its bottom
        /// <see cref="StockUiWindowPlacement.ItemInfoLogGap"/> above the log's top edge (level with the count prompt beside it
        /// while one is open), or on the screen's bottom while the log is hidden (<see cref="StockUiWindowPlacement.ItemInfoTopOnLog"/>). <paramref name="emptyWhenNone"/> draws the empty window
        /// off an item.
        /// </summary>
        internal static void DrawDescription(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, float layoutX, float? top, StockUiScreen screen = default, bool emptyWhenNone = false)
        {
            var page = menu.ShownDescriptionPage;
            if (page == null && !emptyWhenNone) return;
            float s = placement.Scale;
            var frame = menu.Menu.Frame;
            // The item info window has a size of its own (#621 round 2): placed by its bottom, it is measured at that size.
            float h = StockUiItemInfoWindow.HeightOf(library, page, StockUiItemInfoWindow.ScaleOf(renderer, s));
            var at = StockUiWindowPlacement.Beside(placement, frame, layoutX, DescriptionTop);
            bool onLog = top == null && StockUiWindowPlacement.HasScreen(screen);
            // Beside a count prompt the box stands level with it (retail's Recycle Bin restore, PR #1388 review).
            float y = top ?? (!onLog ? at.Y
                : menu.ShowsQuantity ? StockUiWindowPlacement.TopOnLog(screen, s, h, at.Y)
                : StockUiWindowPlacement.ItemInfoTopOnLog(screen, s, h, at.Y));
            StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu, at with { Y = Math.Max(0, y) }, emptyWhenNone,
                onLog ? UiAnchor.BottomLeft : UiAnchor.TopLeft);
        }

        /// <summary>
        /// The Items list's options window (<c>itmsort2</c>, "+ : Sort": Auto, Manual, Recycle Bin) at its authored place
        /// while the list takes input (retail capture 2026-10-11).
        /// </summary>
        public static void DrawOptions(StockUiRenderer renderer, UiResourceLibrary library, StockUiPlacement placement)
        {
            if (!library.TryGetMenu(StockUiItems.OptionsMenu, out var options)) return;
            renderer.DrawMenu(options, placement, includeButtons: true, opaqueBody: true);
        }
    }
}

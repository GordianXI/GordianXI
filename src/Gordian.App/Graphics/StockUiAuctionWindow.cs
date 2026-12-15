// src/Gordian.App/Graphics/StockUiAuctionWindow.cs
using System;
using System.Globalization;
using System.Text;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the Auction House windows' client content (#90) on the retail frames (<see cref="StockUiAuction"/>): the category
    /// list and the Sales Status list in <c>auclist</c> (the shop's row layout: the icon in the frame's slot at x 3, the name
    /// from x 22 in the log font, the listings or a sale's price in the small text 86 px from the frame's edge) with the item
    /// described under the list, the Price History in <c>auchisto</c>, and the price in <c>moneyctr</c>'s number field. The
    /// rows, the history's columns and the price were measured on retail's 1:1 captures (local LSB, 2026-12-08 and 2026-12-10,
    /// Bastok Markets, #948). PROVISIONAL: "Downloading..." while the search server answers.
    /// </summary>
    internal static class StockUiAuctionWindow
    {
        /// <summary>The Price Set field (the red bar of <c>moneyctr</c>), read from the frame's composite: x 32-116, y 22-37.</summary>
        private const float PriceFieldRight = 113, PriceFieldY = 22, PriceFieldHeight = 15;

        /// <summary>"G" after the field and the "/999,999,999 G" cap line under it (image-17: x 120, and x 127 at y 41).</summary>
        private const float PriceGilX = 120, PriceCapX = 127, PriceCapY = 41;

        /// <summary>
        /// The history columns in the small text, the pens' x in the window: retail's 1:1 capture of a Fire Crystal's history
        /// (local LSB, 2026-12-10, Bastok Markets, #948; the window at 16) has the first ink of "26/12/8" at x 22, "Mogbrok..."
        /// at 86, the arrow at 166 and "Astrola..." at 187, the glyphs starting a pixel right of the pen; the price right-aligned
        /// 16 px in (its "G" ending at 367).
        /// </summary>
        private const float HistoryDateX = 5, HistorySellerX = 69, HistoryArrowX = 149, HistoryBuyerX = 170, HistoryPriceInset = 16;

        /// <summary>
        /// The characters of a seller's or buyer's name the history keeps before "...": retail shows "Mogbrok..." and
        /// "Astrola..." (2026-12-10, #948), seven each, where "Bevel" stands whole. The buyer's column had room for the whole
        /// name, so the cut is by characters, not by width. PROVISIONAL: how long a name may be before it is cut (more than
        /// seven characters here) is not captured.
        /// </summary>
        internal const int HistoryNameChars = 7;

        /// <summary>
        /// A sale's history header on the first row: retail draws "Crystals :   Fire Crystal   12   [83]" (2026-12-10, #948),
        /// the item's name in the log font with its first ink at x 139 (the window at 16, so the pen at 122) and the stack size
        /// in the small text ending its ink at 292 (right edge 278 in the window, the small digits' ink ending two pixels before
        /// their text's edge).
        /// </summary>
        private const float HeaderNameX = 122, HeaderStackRight = 278;

        /// <summary>Where the empty or loading text stands in a list (image-10, image-12: from (36, 26)).</summary>
        private const float EmptyTextX = 36, EmptyTextY = 26;

        /// <summary>
        /// The right column's right edge in from the frame's (the listings "[83]", a sale's "2,000 G"): retail's ink ends at x 294
        /// with the list from 16 to 382 (1:1 captures, 2026-12-08 and 2026-12-10, #948), two pixels before the text's edge, so
        /// 86 px in.
        /// </summary>
        private const float ListingsInset = 86;

        /// <summary>Retail's name tones in a category list (half-scale RGBA, sampled from image-11 and image-15).</summary>
        private static readonly UiColor EquippableTint = new(0x80, 0x80, 0x55, 0x80), EquippedTint = new(0x58, 0x80, 0x64, 0x80),
            StackTint = new(0x80, 0x4C, 0x70, 0x80);

        /// <summary>The pink of "No applicable entries." (image-12: 255, 140, 171).</summary>
        internal static readonly UiColor NoticeTint = new(0x80, 0x46, 0x56, 0x80);

        /// <summary>
        /// The price digit under the cursor: orange, the other digits and the separators white (retail's Price Set on local LSB,
        /// 2026-12-08 and 2026-12-10: "1,080" with the cursor on the 8, "2,000" on the 2; the cursor digit's cores read
        /// (229, 159, 116) where the white ones read (230, 206, 210) over the red field, so (255, 197, 141) at white's scale).
        /// </summary>
        private static readonly UiColor PriceCursorTint = new(0x80, 0x63, 0x46, 0x80);

        /// <summary>
        /// The name of the listing chosen for <c>auc4</c> (Price History / Stop Sale) over Sales Status: retail's "Fire Crystal"
        /// cores read (195, 255, 206) while the list behind is see-through (local LSB, 2026-12-10, Bastok Markets, #948).
        /// </summary>
        private static readonly UiColor ChosenTint = new(0x62, 0x80, 0x67, 0x80);

        /// <summary>The item info's top left under the list: the shop's item info place (16, 240) less the list's (16, 48).</summary>
        private const float InfoOffsetY = 192;

        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, long timestamp)
        {
            switch (menu.AuctionView)
            {
                case StockUiAuctionView.List:
                case StockUiAuctionView.Sales:
                    DrawList(renderer, library, font, logFont, menu, placement, timestamp);
                    break;
                case StockUiAuctionView.History:
                    DrawHistory(renderer, library, font, logFont, menu, placement, timestamp);
                    break;
                case StockUiAuctionView.Price:
                    DrawPrice(renderer, library, font, menu, placement);
                    break;
            }
        }

        private static void DrawList(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, long timestamp)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            var frame = definition.Frame;
            if (definition.FindButton(1) is not { } firstRow) return;
            float pitch = StockUiMenuWindow.RowPitch(firstRow, definition.FindButton(2));
            float first = StockUiMenuWindow.ScrolledFirstRow(menu, timestamp);
            float areaY = placement.Y + firstRow.Y * s;
            if (menu.AuctionRows.Count == 0)
            {
                DrawEmpty(renderer, font, logFont, placement, menu.AuctionLoading ? null
                    : menu.AuctionView == StockUiAuctionView.Sales ? StockUiAuction.NoSalesText : StockUiAuction.NoEntriesText);
            }
            else
            {
                renderer.SetClip(placement.X, areaY, frame.Width * s, menu.VisibleRows * pitch * s);
                int from = Math.Max(0, (int)Math.Floor(first) - 1), to = Math.Min(menu.AuctionRows.Count - 1, (int)Math.Ceiling(first) + menu.VisibleRows);
                float rightEdge = placement.X + frame.Width * s;
                int chosen = menu.ShowsChosenRow ? menu.EntryIndex(menu.SelectedButtonId) : -1;
                for (int i = from; i <= to; i++)
                {
                    var row = menu.AuctionRows[i];
                    float ry = areaY + (i - first) * pitch * s;
                    // Items none of are listed are not greyed (round 1, N2); the name's tone says equippable, worn or stack, and the
                    // cursor's row keeps it (#948: retail does not turn it orange). The names are in the log font, as retail's. A
                    // listing chosen for auc4 is green.
                    StockUiItemRows.Draw(renderer, font, menu.ItemLookup, StockUiItemRowStyle.FramedList, placement.X, ry, firstRow.Height, s,
                        row.ItemId, row.Name, i == chosen ? ChosenTint : RowTint(row.Tone), count: row.Stack ? row.StackSize : null, logFont: logFont);
                    // The listings ("[7]", nothing when none are listed; image-15) or a sale's price, in the small text at the right.
                    string right = menu.AuctionView == StockUiAuctionView.Sales ? StockUiShop.FormatPrice(row.Price) : StockUiAuction.ListingsText(row.Listings);
                    if (right.Length > 0) DrawSmallRight(renderer, font, right, rightEdge - ListingsInset * s, ry, firstRow.Height, s);
                }
                renderer.ClearClip();
                if (menu.CanScroll) StockUiMenuWindow.DrawScrollbar(renderer, library, placement, frame, first, menu.Rows.Count, menu.VisibleRows);
            }
            if (!menu.ShowsQuantity)
            {
                // The capture (0:55-1:20): the item under the cursor is described under the list.
                StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu, placement with { Y = placement.Y + InfoOffsetY * s }, emptyWhenNone: true);
            }
        }

        /// <summary>
        /// The item info's top while a bid's Yes / No is up: image-27 has it just under the help bar, 6 px above the list's top
        /// (layout y 42 of the list's 48, measured on the 2556-px capture).
        /// </summary>
        private const float BidInfoOffsetY = -6;

        /// <summary>
        /// A list under a bid's Yes / No (round 2, image-27): the list and its frame give way; the item's info sits at the list's
        /// top and "Current Gil" (<c>money</c>, 16,240) at its own place.
        /// </summary>
        public static void DrawBidConfirm(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement)
        {
            float s = placement.Scale;
            // The item's name is yellow over the question, white under the list (#948).
            StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu, placement with { Y = placement.Y + BidInfoOffsetY * s }, emptyWhenNone: true,
                nameTint: StockUiItemInfoWindow.NameHighlightTint);
            if (menu.Inventory != null && library.TryGetMenu(StockUiItems.GilMenu, out var gil))
            {
                StockUiMenuWindow.DrawGilWindow(renderer, font, gil, StockUiWindowPlacement.Beside(placement, menu.Menu.Frame, gil.Frame), StockUiShop.Gil(menu.Inventory));
            }
        }

        /// <summary>A list row's name colour by its tone (null: the font's white).</summary>
        private static UiColor? RowTint(StockUiAuctionTone tone) => tone switch
        {
            StockUiAuctionTone.Equippable => EquippableTint,
            StockUiAuctionTone.Equipped => EquippedTint,
            StockUiAuctionTone.Stack => StackTint,
            _ => null,
        };

        /// <summary>
        /// <paramref name="text"/> in the small text, right-aligned at <paramref name="right"/> (screen px) and centred on a row
        /// <paramref name="rowHeight"/> layout px tall whose top is at <paramref name="rowY"/>.
        /// </summary>
        private static void DrawSmallRight(StockUiRenderer renderer, UiFont font, string text, float right, float rowY, float rowHeight, float s)
        {
            float ts = s * StockUiPartyWindow.TextScale;
            renderer.DrawText(font, text, right - font.MeasureWidth(text) * ts, rowY + (rowHeight * s - font.LineHeight * ts) * 0.5f, ts);
        }

        /// <summary>"Downloading..." while the search server answers, else a list's empty text in retail's pink.</summary>
        private static void DrawEmpty(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, StockUiPlacement placement, string? empty)
        {
            float s = placement.Scale;
            float x = placement.X + EmptyTextX * s, y = placement.Y + EmptyTextY * s;
            if (empty == null) StockUiTextBoxes.DrawLine(renderer, font, logFont, "Downloading...", x, y, s);
            else if (logFont != null) logFont.Draw(renderer, empty, x, y + s, s, NoticeTint);
            else renderer.DrawText(font, empty, x, y, s, NoticeTint);
        }

        /// <summary>
        /// Price History (image-13; the 1:1 captures of #948): each sale in the small text, the date, the seller, an arrow, the
        /// buyer and the price, a name longer than <see cref="HistoryNameChars"/> cut with "..."; the item described under the
        /// window (image-12, image-13). A sale's history has its header row first (<see cref="DrawSaleHeader"/>). Without sales
        /// either draws only "No applicable entries." (#948).
        /// </summary>
        private static void DrawHistory(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, long timestamp)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            var frame = definition.Frame;
            if (definition.FindButton(1) is not { } firstRow) return;
            float pitch = StockUiMenuWindow.RowPitch(firstRow, definition.FindButton(2));
            float first = StockUiMenuWindow.ScrolledFirstRow(menu, timestamp);
            float areaY = placement.Y + firstRow.Y * s;
            float x = placement.X + firstRow.X * s;
            if (!menu.AuctionForSale)
            {
                StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu, placement with { Y = placement.Y + InfoOffsetY * s }, emptyWhenNone: true);
            }
            if (menu.AuctionHistory.Count == 0)
            {
                DrawEmpty(renderer, font, logFont, placement, menu.AuctionLoading ? null : StockUiAuction.NoEntriesText);
                return;
            }
            int offset = HistoryFirstSaleRow(menu);
            if (menu.AuctionForSale) DrawSaleHeader(renderer, font, logFont, x, areaY, firstRow.Height, s, menu.AuctionItem);
            float ts = s * StockUiPartyWindow.TextScale;
            renderer.SetClip(placement.X, areaY, frame.Width * s, menu.VisibleRows * pitch * s);
            int from = Math.Max(0, (int)Math.Floor(first) - 1), to = Math.Min(menu.AuctionHistory.Count - 1, (int)Math.Ceiling(first) + menu.VisibleRows);
            for (int i = from; i <= to; i++)
            {
                var row = menu.AuctionHistory[i];
                float ry = areaY + (i + offset - first) * pitch * s + (firstRow.Height * s - font.LineHeight * ts) * 0.5f;
                renderer.DrawText(font, row.Date, x + HistoryDateX * s, ry, ts);
                renderer.DrawText(font, HistoryName(row.Seller), x + HistorySellerX * s, ry, ts);
                DrawArrow(renderer, font, x + HistoryArrowX * s, ry, ts);
                renderer.DrawText(font, HistoryName(row.Buyer), x + HistoryBuyerX * s, ry, ts);
                string price = StockUiShop.FormatPrice(row.Price);
                renderer.DrawText(font, price, placement.X + (frame.Width - HistoryPriceInset) * s - font.MeasureWidth(price) * ts, ry, ts);
            }
            renderer.ClearClip();
            if (menu.CanScroll) StockUiMenuWindow.DrawScrollbar(renderer, library, placement, frame, first, menu.Rows.Count, menu.VisibleRows);
        }

        /// <summary>A seller's or buyer's name as the history shows it: its first <see cref="HistoryNameChars"/> characters and "..." when longer.</summary>
        internal static string HistoryName(string name) =>
            name.Length > HistoryNameChars ? string.Concat(name.AsSpan(0, HistoryNameChars), "...") : name;

        /// <summary>The row a history's first sale is drawn on: a sale's history has its header row (<see cref="SaleHeader"/>) above it.</summary>
        internal static int HistoryFirstSaleRow(StockUiOpenMenu menu) => menu.AuctionForSale ? 1 : 0;

        /// <summary>
        /// A sale's history header for <paramref name="item"/>: its name and a stack's size (null for a single). Retail's row,
        /// "Crystals :   Fire Crystal   12   [83]" (2026-12-10, #948), also has the category and the listings, which the client
        /// cannot know for an item from the inventory: it has no item-to-category data, and the listings come from the category's
        /// search list (a known gap).
        /// </summary>
        internal static (string Name, string? Stack) SaleHeader(StockUiAuctionRow item) =>
            (item.Name, item.Stack ? item.StackSize.ToString(CultureInfo.InvariantCulture) : null);

        /// <summary>
        /// Draws <paramref name="item"/>'s header (<see cref="SaleHeader"/>) on the row whose top is at <paramref name="rowY"/>
        /// (screen px; the window's left at <paramref name="x"/>, the row <paramref name="rowHeight"/> layout px high, as
        /// <c>auchisto</c>'s buttons): the name in the log font from <see cref="HeaderNameX"/>, the stack size in the small text
        /// ending at <see cref="HeaderStackRight"/>.
        /// </summary>
        private static void DrawSaleHeader(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, float x, float rowY, float rowHeight, float s,
            StockUiAuctionRow item)
        {
            var (name, stack) = SaleHeader(item);
            StockUiTextBoxes.DrawLine(renderer, font, logFont, name, x + HeaderNameX * s, rowY + StockUiItemRows.LogNameY * s, s);
            if (stack != null) DrawSmallRight(renderer, font, stack, x + HeaderStackRight * s, rowY, rowHeight, s);
        }

        /// <summary>
        /// The "→" between seller and buyer: the menu font has no arrow glyph, so its "-" and "&gt;" are drawn into one
        /// (PROVISIONAL: retail's glyph is a thin arrow in the same font, image-13).
        /// </summary>
        private static void DrawArrow(StockUiRenderer renderer, UiFont font, float x, float y, float scale)
        {
            renderer.DrawText(font, "-", x, y, scale);
            renderer.DrawText(font, ">", x + font.MeasureWidth("-") * scale * 0.6f, y, scale);
        }

        /// <summary>
        /// The Price Set field's text: <paramref name="digits"/> (the price padded to the cursor's digit,
        /// <see cref="StockUiAuction.PriceDigitsText"/>) with a separator before every third digit from the right ("1,080",
        /// "0,000"), and the index in it of the digit <paramref name="cursorDigit"/> places from the right, never a separator.
        /// </summary>
        internal static (string Text, int Cursor) PriceFieldText(string digits, int cursorDigit)
        {
            int n = digits.Length;
            if (n == 0) return (string.Empty, -1);
            var sb = new StringBuilder(n + n / 3);
            for (int i = 0; i < n; i++)
            {
                sb.Append(digits[i]);
                int after = n - 1 - i;
                if (after > 0 && after % 3 == 0) sb.Append(',');
            }
            int d = Math.Clamp(cursorDigit, 0, n - 1);
            return (sb.ToString(), sb.Length - 1 - d - d / 3);
        }

        /// <summary>
        /// Price Set (image-17; #948): the price right-aligned in the red field with thousands separators ("2,000"), the digit
        /// under the cursor in orange (<see cref="PriceFieldText"/>), "G" after it and the most the field takes
        /// ("/999,999,999 G") under it; "Current Gil" (<c>money</c>, 16,240) beside it. A typed price is drawn the same way.
        /// </summary>
        private static void DrawPrice(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiOpenMenu menu, StockUiPlacement placement)
        {
            float s = placement.Scale;
            var frame = menu.Menu.Frame;
            string typed = menu.MacroField is { IsOpen: true } field ? field.Text : string.Empty;
            uint price = StockUiAuction.ParsePrice(typed);
            var (text, cursor) = PriceFieldText(StockUiAuction.PriceDigitsText(price, menu.AuctionPriceDigit), menu.AuctionPriceDigit);
            float y = placement.Y + PriceFieldY * s + (PriceFieldHeight * s - font.LineHeight * s) * 0.5f;
            float right = placement.X + PriceFieldRight * s;
            float x = right - font.MeasureWidth(text) * s;
            for (int i = 0; i < text.Length; i++)
            {
                var glyph = text.AsSpan(i, 1);
                renderer.DrawText(font, glyph, x, y, s, i == cursor ? PriceCursorTint : null);
                x += font.MeasureWidth(glyph) * s;
            }
            renderer.DrawText(font, "G", placement.X + PriceGilX * s, y, s);
            float ts = s * StockUiPartyWindow.TextScale;
            uint cap = StockUiAuction.PriceCap(menu.PriceFor, StockUiShop.Gil(menu.Inventory));
            renderer.DrawText(font, "/" + StockUiShop.FormatPrice(cap), placement.X + PriceCapX * s, placement.Y + PriceCapY * s, ts);
            // A bid's Price Set stands over the list's bid layout, which draws "Current Gil" itself (DrawBidConfirm).
            if (menu.Parent is not { AuctionBidConfirm: true } && menu.Inventory != null && library.TryGetMenu(StockUiItems.GilMenu, out var gil))
            {
                StockUiMenuWindow.DrawGilWindow(renderer, font, gil, StockUiWindowPlacement.Beside(placement, frame, gil.Frame), StockUiShop.Gil(menu.Inventory));
            }
        }

        /// <summary>
        /// The help bar's title and help line over the top Auction House window (the capture: the window's title in the title box,
        /// the selected entry's help line), or null when the top window is not one. A menu of the DAT shows its frame's title
        /// (<paramref name="titleText"/>, ROM/165/76): "Weapons" over <c>aucweapo</c> (retail on local LSB, 2026-12-08, #948),
        /// "Armor", "Magic Scrolls" and so on over the other category menus, "Auction" over <c>auc1</c> to <c>auc4</c>.
        /// While a bid waits for the server the help reads "Placing bid . . ." (#947).
        /// </summary>
        public static (string Title, string? Help)? HelpBar(StockUiOpenMenu top, Func<int, string?>? helpText, Func<int, string?>? titleText = null)
        {
            if (!top.IsAuctionWindow && top.ItemListKind != StockUiItemListKind.AuctionSell) return null;
            // Under a bid's Yes / No the bar reads only "Auction" (image-27).
            if (top.AuctionBidConfirm) return (StockUiAuction.AuctionTitle, null);
            string title = top.AuctionView switch
            {
                StockUiAuctionView.List => top.AuctionTitle ?? StockUiAuction.BidTitle,
                StockUiAuctionView.History => StockUiAuction.HistoryTitle,
                StockUiAuctionView.Price => StockUiAuction.PriceTitle,
                StockUiAuctionView.None when top.Menu.Frame.TitleTextId >= 0 && titleText?.Invoke(top.Menu.Frame.TitleTextId) is { Length: > 0 } framed => framed,
                _ => StockUiAuction.AuctionTitle,
            };
            if (top.AuctionBidPending) return (title, StockUiAuction.PlacingBidText);
            int helpId = top.SelectedButton is { HelpTextId: >= 0 } button && top.AuctionView == StockUiAuctionView.None ? button.HelpTextId
                : top.AuctionView == StockUiAuctionView.History ? top.Menu.Frame.HelpTextId
                : top.AuctionView == StockUiAuctionView.Sales && top.SelectedAuctionRow is { } sale ? StockUiAuction.SaleHelp(sale.Stat)
                : top.AuctionHelpId;
            return (title, helpId >= 0 ? helpText?.Invoke(helpId) : null);
        }
    }
}

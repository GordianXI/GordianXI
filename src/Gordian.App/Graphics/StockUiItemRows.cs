// src/Gordian.App/Graphics/StockUiItemRows.cs
using System;
using System.Globalization;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Where an item row's parts sit, in layout px from the x the row is drawn at: the 16 x 16 icon, the name after it, the
    /// stack count over the icon's bottom right (its right edge and the font cell's bottom), and the right-hand column's inset
    /// from the right edge the caller gives.
    /// </summary>
    public readonly record struct StockUiItemRowStyle(float IconX, float IconSize, float NameX, float CountRight, float CountBottom, float RightInset)
    {
        /// <summary>
        /// The Items, Equipment and synthesis lists (<c>inventor</c>, retail captures 2026-10-11): drawn from the row button's
        /// origin, the icon in its 16 x 16 slot box there, the name from 19 px in, the count's right edge 15 px into the box and
        /// its cell's bottom 17 px down (the digit ends about 1 px above the icon's bottom; lowered after the maintainer's
        /// round 1, 2026-10-12).
        /// </summary>
        public static readonly StockUiItemRowStyle ItemList = new(0, 16, 19, 15, 17, 8);

        /// <summary>
        /// The shop and Treasure Pool lists (<c>shop</c>, <c>loot</c>): drawn from the frame's left edge, the 16 x 16 icon box at
        /// x 3, the name from x 22, the price or time left right-aligned 8 px from the frame's right edge (Tier 2 chunk 6c,
        /// the Treasure Pool's retail screenshots 2026-10-07).
        /// </summary>
        public static readonly StockUiItemRowStyle FramedList = new(3, 16, 22, 15, 17, 8);

        /// <summary>
        /// The shop's lists (<c>shop</c>, drawn 274 px wide): as <see cref="FramedList"/>, the price's last pixel 15 px in from the
        /// frame's right edge (retail at UI 1:1, Mjoll's Goods, local LSB 2026-12-10, #1010: "2,698 G" ends at x 274 of a frame
        /// ending at 290).
        /// </summary>
        public static readonly StockUiItemRowStyle ShopList = FramedList with { RightInset = 14 };
    }

    /// <summary>
    /// One item row of a list, the layout the Items, Equipment, synthesis, shop and Treasure Pool lists share (#418): the
    /// item's icon, its name centred on the row's height, the stack count over the icon in the small font, and an optional
    /// right-aligned column (a price, the time left). The name and the column are upright (the log font) when the caller
    /// gives one, as retail draws the Items window, the storages, the shop and Auction House lists (#1003), else in the
    /// menu font. The caller chooses the row's place, colours and clipping, so a list (or later a <c>gordian.ui</c> addon)
    /// can draw rows from any frame.
    /// </summary>
    public static class StockUiItemRows
    {
        /// <summary>
        /// Where a name drawn in the log font has its cell's top, layout px below the row's: the Auction House's lists (#948),
        /// whose "Fire Crystal" has its first ink at y 57 on the row at 53 (retail on local LSB, 1:1 capture of 2026-12-10,
        /// Bastok Markets), the log font's capitals starting three pixels into the cell.
        /// </summary>
        public const float LogNameY = 1;

        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>
        /// Draws a row at (<paramref name="x"/>, <paramref name="y"/>) (screen px) <paramref name="rowHeight"/> layout px tall;
        /// <paramref name="count"/> is drawn over the icon when given, <paramref name="right"/> right-aligned before
        /// <paramref name="rightEdge"/> (screen px) less the style's inset, in <paramref name="rightTint"/> (else the name's),
        /// and followed by <paramref name="rightSuffix"/> in <paramref name="suffixTint"/> (the shop's " G", #1010). The name is in the
        /// menu font, or in <paramref name="logFont"/> when given (the Auction House's lists, #948; the item lists and the shop, #1003), its cell <see cref="LogNameY"/> below the row's top.
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiFont font, Func<ushort, ItemRecord?>? itemLookup, in StockUiItemRowStyle style,
            float x, float y, float rowHeight, float scale, ushort itemId, string name, UiColor? tint = null, int? count = null,
            string? right = null, float rightEdge = 0, UiColor? iconTint = null, StockUiLogFont? logFont = null, UiColor? rightTint = null,
            string? rightSuffix = null, UiColor? suffixTint = null)
        {
            float s = scale;
            float iconX = x + style.IconX * s;
            if (itemId != 0) StockUiMenuWindow.DrawItemIcon(renderer, itemLookup, itemId, iconX, y, style.IconSize * s, iconTint);
            if (count is { } n)
            {
                float ts = s * StockUiPartyWindow.TextScale;
                string text = n.ToString(CultureInfo.InvariantCulture);
                renderer.DrawText(font, text, iconX + style.CountRight * s - font.MeasureWidth(text) * ts, y + style.CountBottom * s - font.LineHeight * ts, ts);
            }
            float textY = TextY(font, y, rowHeight, s);
            if (logFont != null) logFont.Draw(renderer, name, x + style.NameX * s, y + LogNameY * s, s, tint ?? White);
            else renderer.DrawText(font, name, x + style.NameX * s, textY, s, tint);
            if (!string.IsNullOrEmpty(right))
            {
                float end = rightEdge - style.RightInset * s;
                if (!string.IsNullOrEmpty(rightSuffix))
                {
                    end -= font.MeasureWidth(rightSuffix) * s;
                    renderer.DrawText(font, rightSuffix, end, textY, s, suffixTint ?? rightTint ?? tint);
                }
                renderer.DrawText(font, right, end - font.MeasureWidth(right) * s, textY, s, rightTint ?? tint);
            }
        }

        /// <summary>The menu font's line centred on a row <paramref name="rowHeight"/> layout px tall at screen y <paramref name="y"/>.</summary>
        public static float TextY(UiFont font, float y, float rowHeight, float scale) => y + (rowHeight * scale - font.LineHeight * scale) * 0.5f;
    }

    /// <summary>
    /// An equipment grid's items (#418: the Equipment, Equipment Sets and check windows' 4 x 4 slot grids, and the synthesis
    /// grid's slots): each slot button's item as its 32 x 32 icon over the button, from a per-window lookup of the item a
    /// button holds. Slot labels and marks (the red X of a removed set piece, the synthesis counts) stay the window's own.
    /// </summary>
    public static class StockUiItemGrid
    {
        /// <summary>The icon size over a slot button (the slot art is the empty slot's look).</summary>
        public const float SlotIconSize = 32;

        /// <summary>
        /// Draws the icon of <paramref name="itemIn"/>(button id) over every button of <paramref name="grid"/> drawn at
        /// <paramref name="at"/> that holds an item (0 = empty); <paramref name="drawn"/> is told of each slot drawn with its
        /// screen place, for the window's own marks; <paramref name="tintOf"/> tints a slot's icon.
        /// </summary>
        public static void Draw(StockUiRenderer renderer, Func<ushort, ItemRecord?>? itemLookup, UiMenuDefinition grid, StockUiPlacement at,
            Func<int, ushort> itemIn, Action<UiMenuButton, ushort, float, float>? drawn = null, Func<int, UiColor?>? tintOf = null)
        {
            float s = at.Scale;
            foreach (var button in grid.Buttons)
            {
                ushort item = itemIn(button.ButtonId);
                float x = at.X + button.X * s, y = at.Y + button.Y * s;
                if (item != 0) StockUiMenuWindow.DrawItemIcon(renderer, itemLookup, item, x, y, SlotIconSize * s, tintOf?.Invoke(button.ButtonId));
                drawn?.Invoke(button, item, x, y);
            }
        }
    }
}

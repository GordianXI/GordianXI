// src/Gordian.App/Graphics/StockUiTreasureWindow.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the Treasure Pool list's client content (#143) over the <c>loot</c> DAT frame (whose ten 16 x 16 icon boxes
    /// are frame art): per row the item's icon in the box, its name after it and the time left before the item is given
    /// out on the right; the selected item's description in the item info window above the log; the Spoils Options window
    /// (<c>lnowin</c>) at the top right; the "roll" column beside the party and alliance windows
    /// (<see cref="DrawRollColumn"/>); and the pool's chest on the party window while the pool holds an item
    /// (<see cref="DrawChest"/>). Laid out after the maintainer's retail screenshots (2026-10-07) and a 1:1 retail capture
    /// on local LSB (2026-12-11, #1080).
    /// </summary>
    public static class StockUiTreasureWindow
    {
        /// <summary>Row name colours (half scale): white until you lot, orange-red after a lot (sampled (255, 148, 103)), grey after a pass.</summary>
        private static readonly UiColor LottedTint = new(0x80, 0x4A, 0x34, 0x80);
        private static readonly UiColor PassedTint = new(0x48, 0x48, 0x48, 0x80);

        /// <summary>The row name's colour for the local player's entry.</summary>
        public static UiColor? RowTint(TreasureEntryKind entry) => entry switch
        {
            TreasureEntryKind.Lot => LottedTint,
            TreasureEntryKind.Pass => PassedTint,
            _ => null,
        };

        /// <summary>
        /// Draws the list's rows and the selected item's description. The countdowns are left out while
        /// <paramref name="countdowns"/> is false: Cast Lot / Pass stands over them, see-through, and retail has none (#1080).
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, StockUiScreen screen = default, bool countdowns = true)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            var frame = definition.Frame;
            var rows = menu.TreasureRows;
            var pool = menu.TreasurePool;
            float right = placement.X + frame.Width * s;
            for (int i = 0; i < rows.Count; i++)
            {
                var button = definition.FindButton(i + 1);
                if (button == null) break;
                var row = rows[i];
                float y = placement.Y + button.Y * s;
                // The icon box (frame art) with a stack's count over the icon, the name upright as retail's (the log font), and
                // the time left before the item is given out on the right (#1080).
                string? left = countdowns && pool?.GetSlot(row.Slot) is { } slot ? StockUiTreasurePool.FormatTimeLeft(pool.GetRemaining(slot)) : null;
                StockUiItemRows.Draw(renderer, font, menu.ItemLookup, StockUiItemRowStyle.FramedList, placement.X, y, button.Height, s,
                    row.ItemId, row.Name, RowTint(row.Entry), row.ShowsCount ? (int)row.Count : null, right: left, rightEdge: right,
                    logFont: logFont);
            }

            DrawDescription(renderer, library, font, logFont, menu, placement, screen);
        }

        /// <summary>
        /// The selected item's description in the item info window (<see cref="StockUiItemInfoWindow"/>, the same pages as the
        /// Items window's, turned with X), its bottom on Window 1's top edge (retail screenshots; while the log is hidden, the
        /// list's own bottom-left place, 152 px above the screen's bottom).
        /// </summary>
        private static void DrawDescription(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            StockUiOpenMenu menu, StockUiPlacement placement, StockUiScreen screen)
        {
            var page = menu.ShownDescriptionPage;
            if (page == null) return;
            float s = placement.Scale;
            float h = StockUiItemInfoWindow.HeightOf(library, page, StockUiItemInfoWindow.ScaleOf(renderer, s));
            var frame = menu.Menu.Frame;
            var at = StockUiWindowPlacement.Beside(placement, frame, StockUiItemInfoWindow.FrameOf(library, page)?.Frame.X ?? frame.X, StockUiItemInfoWindow.DefaultTop);
            float y = StockUiWindowPlacement.TopOnLog(screen, s, h, at.Y, screen.Height - h - HiddenLogBottom * s);
            StockUiItemInfoWindow.Draw(renderer, library, font, logFont, menu, at with { Y = y }, fixedCorner: UiAnchor.BottomLeft);
        }

        /// <summary>The description's bottom above the screen's bottom while the log is hidden (layout 448 - 296).</summary>
        private const float HiddenLogBottom = 448 - 296;

        /// <summary>
        /// The "roll" column (retail screenshots, 2026-10-07, 1:1): while the Treasure Pool list is open, each member's entry
        /// on the selected item stands in a box 26 x 13 px added onto the scene (<see cref="RollBoxTint"/>) just left of its
        /// party (or alliance) row, level with the name (<see cref="StockUiTreasurePool.RollText"/>: the lot, "---" after a
        /// pass, "?" before either); the label "roll" in gold sits above the column at the window's top edge.
        /// </summary>
        public static void DrawRollColumn(StockUiRenderer renderer, UiFont font, UiMenuDefinition window, StockUiPlacement placement,
            IReadOnlyList<string> texts, bool label)
        {
            float s = placement.Scale;
            float ts = s * StockUiPartyWindow.TextScale;
            float boxX = placement.X - RollBoxLeft * s;
            if (label) renderer.DrawText(font, "roll", boxX, placement.Y - 2 * s, ts, RollLabelTint);
            for (int i = 0; i < texts.Count && i < window.Buttons.Count; i++)
            {
                var button = window.Buttons[i];
                float y = placement.Y + button.Y * s;
                renderer.FillRect(boxX, y, RollBoxWidth * s, RollBoxHeight * s, RollBoxTint, UiBlendMode.Add);
                string text = texts[i];
                float tx = boxX + (RollBoxWidth * s - font.MeasureWidth(text) * ts) * 0.5f;
                renderer.DrawText(font, text, tx, y + (RollBoxHeight * s - font.LineHeight * ts) * 0.5f, ts);
            }
        }

        private const float RollBoxLeft = 27, RollBoxWidth = 26, RollBoxHeight = 13;

        /// <summary>
        /// The box's colour (half scale), added onto the scene: retail's box reads as what is behind it plus (133, 72, 62)
        /// (1:1 captures on local LSB, West Ronfaure, 2026-12-11, #1080: (199, 151, 123) over grass at about (68, 80, 61);
        /// (176, 112, 139) and (164, 95, 126) over the log window's stripes at (44, 44, 76) and (30, 24, 63), the stripes
        /// showing through at full strength), so it looks peach over grass and pink over the log. Until #1080 it was a
        /// mostly opaque reddish fill.
        /// </summary>
        private static readonly UiColor RollBoxTint = new(0x42, 0x24, 0x1F, 0x80);

        /// <summary>The "roll" label's gold (sampled (198, 150, 29)).</summary>
        private static readonly UiColor RollLabelTint = new(0x63, 0x4B, 0x0E, 0x80);

        /// <summary>
        /// The pool's chest on the party window's top border, shown whenever the pool holds an item, list open or closed
        /// (retail on local LSB, 2026-12-11, #1080).
        /// </summary>
        public static void DrawChest(StockUiRenderer renderer, UiFont font, StockUiPlacement placement)
        {
            if (ChestImage >= font.Group.Images.Count) return;
            float s = placement.Scale;
            renderer.DrawImage(font.Group.Images[ChestImage], placement.X + ChestX * s, placement.Y + ChestY * s, s * ChestScale);
        }

        /// <summary>The <c>fontshp</c> image of the treasure chest (ustatsHD (128,32)).</summary>
        private const int ChestImage = 122;

        /// <summary>
        /// The chest's place from the party window's top-left and its scale (layout px). Retail draws it at full size, its
        /// ink 15 x 14 px from 8 px in and 8 px above the window's top edge (1:1 capture on local LSB, 2026-12-11, #1080;
        /// until then 9 px in, 5 px above, at the text scale).
        /// </summary>
        public const float ChestX = 8, ChestY = -8, ChestScale = 1;
    }
}

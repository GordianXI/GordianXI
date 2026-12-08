// src/Gordian.App/Graphics/StockUiItemInfoWindow.cs
using System;
using System.Diagnostics;
using System.Globalization;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The item info window, one layout for every window that describes an item (#418): Items, Equipment, Equipment Sets,
    /// synthesis, the check window, the Treasure Pool and the shop / guild shop's Buy and Sell lists. Until #418 the
    /// Treasure Pool and the shop each drew their own copy (a fixed-height window in the menu font, the short name, no level
    /// line and no paging; #417). Laid out after the maintainer's retail captures (2026-10-07 check, 2026-10-11 Items):
    /// <list type="bullet">
    /// <item>the window is sized to the page's lines (<see cref="StockUiItemDescription.FrameFor"/>: <c>iteminfo</c> up to
    /// three, <c>item4inf</c> ... <c>item12in</c>, 8 + 16 n px tall, 366 wide);</item>
    /// <item>the 32 x 32 icon at (8,12); the lines in the log font 16 px apart from (48,4), clipped to the window
    /// (<see cref="StockUiTextBoxes"/>);</item>
    /// <item>a stack's size over the icon's bottom right in pale yellow <c>fontshp</c> (the Auction House's bid question on a
    /// stack of Fire crystals, round 2 of the 2026-10-24 test, image-27, #464);</item>
    /// <item>the footer ("&lt;Item Level:119&gt;") right-aligned 8 px from the right edge under the lines, with the log's
    /// page-wait arrow (<c>kaipage</c>) after it while another page follows;</item>
    /// <item>the Alt / Aug / Rare / Ex / Tmp marks at the top right (<see cref="StockUiItemDescription.MarkX"/>, #657), the
    /// menu DAT's <c>windowps</c> orbs, on every page (PROVISIONAL: only first pages were compared with retail);</item>
    /// <item>without an item (an empty grid slot, the guild Sell list's "Select from your inventory.") the empty
    /// <c>iteminfo</c> window with its bare slot box (the synthesis video and the guild shop's image-5, 2026-10-16).</item>
    /// </list>
    /// The window takes plain inputs (an item id, its page and an item lookup), not a menu, so other windows and later the
    /// <c>gordian.ui</c> addon API can draw it the same way. Where it goes is the caller's: <see cref="HeightOf"/> gives its
    /// height for a window placed by its bottom (<see cref="StockUiWindowPlacement.TopOnLog"/>).
    /// </summary>
    public static class StockUiItemInfoWindow
    {
        /// <summary>The window's top under a list or a grid: layout y 240, the DAT's item info place.</summary>
        public const float DefaultTop = 240;

        private const float IconX = 8, IconY = 12, IconSize = 32, TextX = 48, TextY = 4, RightInset = 8;

        /// <summary>
        /// The stack count's place, measured on image-27 (UI 1:1 on the 2556-px capture): the digits' ink (9 px tall, the
        /// font's own size) ends 2 px right of the icon and on its bottom row, in (226, 226, 134) with the font's dark outline.
        /// These are the font cell's right and bottom edges that put the ink there (checked offscreen).
        /// </summary>
        private const float CountRight = IconX + IconSize + 3, CountBottom = IconY + IconSize + 3;

        /// <summary>The count's colour, (226, 226, 134) at the 0x80 half scale.</summary>
        internal static readonly UiColor CountTint = new(0x71, 0x71, 0x43, 0x80);

        /// <summary>
        /// The augment lines' colour (#800), at the 0x80 half scale: retail's text cores read (255, 255, 214-223) where plain
        /// lines read white, ours (255, 251, 218) on the same knife side by side (local LSB, 2026-12-05).
        /// </summary>
        internal static readonly UiColor AugmentTint = new(0x80, 0x80, 0x6D, 0x80);

        /// <summary>A highlighted footer's colour (a bundle at its top rank): retail's cores read (175, 255, 255). PROVISIONAL.</summary>
        internal static readonly UiColor FooterHighlightTint = new(0x58, 0x80, 0x80, 0x80);

        /// <summary>The element group that holds the marks' orbs (the English menu DAT, ROM/119/51).</summary>
        internal const string MarkGroup = "windowps";

        /// <summary>
        /// Each mark's image in <see cref="MarkGroup"/>, each one 16 x 16 part: 293 Aug, 294 Rare, 295 Ex and 296 Tmp from the
        /// <c>itemgenr</c> texture, 842 Alt from <c>itm2genr</c> (the only images that use either texture; found by listing every
        /// <c>windowps</c> image's parts, 2026-12-03). <c>itm2genr</c> also holds Rare, Ex and Tmp, which no image uses.
        /// </summary>
        internal static readonly (StockUiItemMarks Mark, int Image)[] MarkImages =
        {
            (StockUiItemMarks.Alt, 842), (StockUiItemMarks.Augmented, 293), (StockUiItemMarks.Rare, 294),
            (StockUiItemMarks.Exclusive, 295), (StockUiItemMarks.Temporary, 296),
        };

        /// <summary>
        /// The window for a page (sized to its lines), or the empty <c>iteminfo</c> window without one; null when the UI DAT lacks it.
        /// At a larger log text size (#617, <see cref="StockUiItemDescription.TextSize"/>) each line takes that many 16-px rows.
        /// </summary>
        public static UiMenuDefinition? FrameOf(UiResourceLibrary library, StockUiItemDescriptionPage? page)
        {
            string name = page != null ? StockUiItemDescription.FrameFor(Rows(page)) : StockUiShop.InfoMenu;
            if (library.TryGetMenu(name, out var info) || library.TryGetMenu(StockUiShop.InfoMenu, out info)) return info;
            return null;
        }

        /// <summary>The 16-px rows a page takes at the current text size (#617).</summary>
        private static int Rows(StockUiItemDescriptionPage page) => page.LineCount * Math.Max(1, StockUiItemDescription.TextSize);

        /// <summary>
        /// The window's drawn height in layout px: its frame's, or taller (8 + 16 per row, the frames' own pitch) when a page at a
        /// larger text size (#617) takes more rows than the tallest frame holds.
        /// </summary>
        public static float FrameHeightOf(UiMenuDefinition info, StockUiItemDescriptionPage? page)
        {
            if (page == null) return info.Frame.Height;
            int rows = Rows(page);
            return rows > StockUiItemDescription.MaxLines ? Math.Max(info.Frame.Height, 8 + 16 * rows) : info.Frame.Height;
        }

        /// <summary>The window's own screen scale (#621 round 2), else its parent's <paramref name="parentScale"/>.</summary>
        public static float ScaleOf(StockUiRenderer renderer, float parentScale) => renderer.ScaleOf(StockUiWindowIds.ItemInfo, parentScale);

        /// <summary>The window's height in screen px at <paramref name="scale"/> for a page (0 when the UI DAT lacks it).</summary>
        public static float HeightOf(UiResourceLibrary library, StockUiItemDescriptionPage? page, float scale) =>
            FrameOf(library, page) is { } info ? FrameHeightOf(info, page) * scale : 0;

        /// <summary>
        /// Draws the item info window with its top left at <paramref name="at"/>: the item's icon (with
        /// <paramref name="stackCount"/> over it when given) and the page's lines, footer and page arrow, or the empty window
        /// when <paramref name="page"/> is null. A linkshell item's icon takes its <paramref name="linkshellColor"/> (#490 round 6);
        /// <paramref name="marks"/> are drawn at the top right (#657).
        /// <para>
        /// The window has a size of its own wherever it shows (#621 round 2, <see cref="StockUiWindowIds.ItemInfo"/>): drawn at
        /// <see cref="StockUiRenderer.ScaleOf"/> rather than <paramref name="at"/>'s scale, its <paramref name="fixedCorner"/>
        /// (the top left, or the bottom left for a window standing on the log, whose caller places it by <see cref="HeightOf"/> at
        /// that scale) where <paramref name="at"/> puts it.
        /// </para>
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            Func<ushort, ItemRecord?>? itemLookup, ushort itemId, StockUiItemDescriptionPage? page, StockUiPlacement at, long timestamp,
            int? stackCount = null, ushort linkshellColor = 0, string? footer = null, StockUiItemMarks marks = StockUiItemMarks.None,
            UiAnchor fixedCorner = UiAnchor.TopLeft)
        {
            if (FrameOf(library, page) is not { } info) return;
            at = at with { Scale = ScaleOf(renderer, at.Scale) };
            float s = at.Scale;
            float frameHeight = FrameHeightOf(info, page);
            renderer.ReportResizable(StockUiWindowIds.ItemInfo, info.Frame, at, info.Frame.Width * s, frameHeight * s, fixedCorner);
            if (page == null)
            {
                renderer.DrawMenu(info, at, includeButtons: true, opaqueBody: true);
                return;
            }
            int t = Math.Max(1, StockUiItemDescription.TextSize);
            renderer.DrawMenu(info, at, includeButtons: false, opaqueBody: true, frameHeight: frameHeight != info.Frame.Height ? frameHeight : null);
            UiColor? iconTint = null;
            if (linkshellColor != 0)
            {
                var (r, g, b) = StockUiLinkshellColors.Rgb(linkshellColor);
                iconTint = StockUiNamePlates.PearlTint(r, g, b);
            }
            StockUiMenuWindow.DrawItemIcon(renderer, itemLookup, itemId, at.X + IconX * s, at.Y + IconY * s, IconSize * s, iconTint);
            if (stackCount is { } count) DrawCount(renderer, font, count, at);
            // The text box: from (48,4) to 8 px before the right edge, the window's height (StockUiTextBoxes clips to it).
            // An augment page (#800) draws its augment lines in the augment colour, the name and slot line plain.
            // At a larger log text size (#617) the lines are that much larger and further apart; the pages were wrapped for it.
            StockUiTextBoxes.DrawLines(renderer, font, logFont, page.Lines, at.X + TextX * s, at.Y + TextY * s,
                info.Frame.Width - TextX - RightInset, frameHeight - TextY, s,
                tinted: page.AugmentLines, tint: AugmentTint, textSize: t);
            DrawMarks(renderer, library, marks, at);
            // Enchanted equipment's live footer (its countdown) in place of the page's (#624 round 3), but not on an augment page.
            footer = page.IsAugmentPage ? page.Footer : footer ?? page.Footer;
            float right = at.X + (info.Frame.Width - RightInset) * s;
            float ts = s * t;
            float footerY = at.Y + (TextY + page.Lines.Count * StockUiLogFont.CellHeight * t) * s;
            // The augments' footer (#800): on a line of its own above the item's own footer, else in the footer's place.
            var footerTint = (UiColor?)null;
            if (page.AugmentFooter.Length > 0)
            {
                var augmentTint = page.AugmentFooterHighlighted ? FooterHighlightTint : (UiColor?)null;
                if (page.AugmentFooterOwnLine)
                {
                    StockUiTextBoxes.DrawLine(renderer, font, logFont, page.AugmentFooter, right - StockUiTextBoxes.MeasureLine(font, logFont, page.AugmentFooter) * ts, footerY, ts, augmentTint);
                    footerY += StockUiLogFont.CellHeight * ts;
                }
                else
                {
                    footer = page.AugmentFooter;
                    footerTint = augmentTint;
                }
            }
            if (footer.Length == 0 && !page.HasMore) return;
            if (page.HasMore && library.TryGetGroup("kaipage", out var arrow) && arrow.Images.Count > 0)
            {
                // The page arrow after the footer: the log's page-wait arrow, stepped like the target cursor.
                int step = (int)(timestamp / (Stopwatch.Frequency * StockUiTargetWindow.CursorStepSeconds));
                int cycle = Math.Max(1, 2 * arrow.Images.Count - 2);
                int index = step % cycle;
                if (index >= arrow.Images.Count) index = cycle - index;
                right -= 12 * ts;
                renderer.DrawImage(arrow.Images[index], right + 2 * ts, footerY + 3 * ts, ts);
            }
            // Right-aligned, but never left of the text box (a footer wider than the box at a larger size ran off the window's left, #617).
            float footerX = Math.Max(at.X + TextX * s, right - StockUiTextBoxes.MeasureLine(font, logFont, footer) * ts);
            StockUiTextBoxes.DrawLine(renderer, font, logFont, footer, footerX, footerY, ts, footerTint);
        }

        /// <summary>
        /// Draws the description a window shows (<see cref="StockUiOpenMenu.DescribedItem"/> on its
        /// <see cref="StockUiOpenMenu.ShownDescriptionPage"/>) with its top left at <paramref name="at"/>; the empty window when
        /// <paramref name="emptyWhenNone"/> and nothing is described, else nothing.
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            StockUiOpenMenu menu, StockUiPlacement at, long timestamp, bool emptyWhenNone = false, UiAnchor fixedCorner = UiAnchor.TopLeft)
        {
            var page = menu.ShownDescriptionPage;
            if (page == null && !emptyWhenNone) return;
            Draw(renderer, library, font, logFont, menu.ItemLookup, menu.DescribedItem, page, at, timestamp, menu.DescribedStackCount, menu.DescribedLinkshellColor,
                menu.DescribedUseFooter(DateTime.UtcNow), page != null ? menu.DescribedItemMarks : StockUiItemMarks.None, fixedCorner);
        }

        /// <summary>
        /// The item's marks over the window's top right, each at its <see cref="StockUiItemDescription.MarkX"/>, added onto the
        /// window rather than blended over it. The DAT gives the parts the plain alpha blend of any button, but retail's orbs
        /// are the texture plus the window behind them: on the 2026-12-03 captures that predicts retail's pixels to 9-16
        /// levels on average where the alpha blend is 46-56 levels too dark, and the "Tmp" letters (alpha 0) show the window.
        /// </summary>
        private static void DrawMarks(StockUiRenderer renderer, UiResourceLibrary library, StockUiItemMarks marks, StockUiPlacement at)
        {
            if (marks == StockUiItemMarks.None || !library.TryGetGroup(MarkGroup, out var group)) return;
            float s = at.Scale;
            foreach (var (mark, image) in MarkImages)
            {
                if ((marks & mark) == 0 || image >= group.Images.Count) continue;
                float x = StockUiItemDescription.MarkX(marks, mark);
                renderer.DrawImage(group.Images[image], at.X + x * s, at.Y + StockUiItemDescription.MarkY * s, s, blend: UiBlendMode.Add);
            }
        }

        /// <summary>The stack count right-aligned on the icon's bottom right, in <c>fontshp</c> with its own outline.</summary>
        private static void DrawCount(StockUiRenderer renderer, UiFont font, int count, StockUiPlacement at)
        {
            float s = at.Scale;
            string text = count.ToString(CultureInfo.InvariantCulture);
            float right = at.X + CountRight * s, bottom = at.Y + CountBottom * s;
            renderer.DrawText(font, text, right - font.MeasureWidth(text) * s, bottom - font.LineHeight * s, s, CountTint);
        }
    }
}

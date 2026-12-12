// src/Gordian.App/Graphics/StockUiItemInfoWindow.cs
using System;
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
    /// <item>the 32 x 32 icon at (8,12); the lines in the log font 16 px apart from (51,4)
    /// (<see cref="StockUiItemDescription.TextX"/>, #823), clipped to the window (<see cref="StockUiTextBoxes"/>); the name in
    /// the worn green while we wear the item (#892);</item>
    /// <item>a stack's size over the icon's bottom right in pale yellow <c>fontshp</c> (the Auction House's bid question on a
    /// stack of Fire crystals, round 2 of the 2026-10-24 test, image-27, #464);</item>
    /// <item>the footer ("&lt;Item Level:119&gt;") right-aligned under the lines, in its colour (<see cref="StockUiFooterTone"/>,
    /// #892), and while another page follows the page arrow at the right end of its line, the footer moved left of it
    /// (<see cref="PageArrowX"/>, #823);</item>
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

        private const float IconX = 8, IconY = 12, IconSize = 32, TextX = StockUiItemDescription.TextX, TextY = 4;

        /// <summary>
        /// The footer's right end (where its pen stops), in layout px before the window's right edge. Retail ends the
        /// footer's ink on x 374 of a window whose pixels run 16-381 (the Blind ring's "&lt;100/100 0:30/[1:00, 0:30]&gt;" and
        /// the Skeleton robe's, local LSB, 2026-12-10, #823): its last ink column 358 of the window's 366, and the last glyph's
        /// ink ends 2 px before its pen. With 5 GordianXI's ink ended a pixel further right, on x 375.
        /// </summary>
        private const float FooterRightInset = 6;

        /// <summary>
        /// The page arrow's pen, in layout px from the window's right edge, and the gap between the footer's pen and the
        /// arrow's. Retail draws the arrow as the log font's "▼" (13 x 12 px of solid white ink, still, no outline in its
        /// captures) on the footer's line, its ink ending 7 px inside the window's right edge and the footer's ink 7 px before
        /// it (the Nyame helm: arrow ink x 362-374, "&lt;Item Level:119&gt;" to x 354, window 16-381; local LSB, 2026-12-07,
        /// #823). The glyph's ink starts a pixel after its pen. Until #823 the arrow was the log's small animated page-wait
        /// arrow (<c>kaipage</c>) after the footer.
        /// </summary>
        private const float PageArrowX = 21, PageArrowGap = 5;

        /// <summary>
        /// The footer line in a window <paramref name="width"/> layout px wide: where the footer's pen ends and, with
        /// <paramref name="hasMore"/>, where the page arrow's pen starts (layout px from the window's left).
        /// </summary>
        internal static (float FooterRight, float? ArrowX) FooterLine(float width, bool hasMore)
        {
            if (!hasMore) return (width - FooterRightInset, null);
            float arrowX = width - PageArrowX;
            return (arrowX - PageArrowGap, arrowX);
        }

        /// <summary>The page arrow's glyph (CP932 0x81A5, the log font's cell 196).</summary>
        private const string PageArrow = "▼";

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

        /// <summary>
        /// A highlighted footer's colour (a bundle at its top rank): retail's cores read (175, 255, 255). PROVISIONAL. Retail's
        /// use footer with every charge left is the same pale blue, cores (173-175, 255, 255) (#892).
        /// </summary>
        internal static readonly UiColor FooterHighlightTint = new(0x58, 0x80, 0x80, 0x80);

        /// <summary>
        /// The name line's yellow over the Auction House's bid question (#948): retail on local LSB (2026-12-08, Bastok Markets)
        /// draws "Fire crystal" with cores of (235, 234, 160) where the white line under it reads (243, 242, 248), so
        /// (255, 255, 170) at white's scale, the Auction House list's equippable yellow.
        /// </summary>
        internal static readonly UiColor NameHighlightTint = new(0x80, 0x80, 0x55, 0x80);

        /// <summary>
        /// The use footer of enchanted equipment with no charge left (#892): retail's cores read (255, 172-174, 147-151), the
        /// Orc belt and Moogle suit at 0/1 (local LSB, 2026-12-07).
        /// </summary>
        internal static readonly UiColor NoChargesTint = new(0x80, 0x57, 0x4B, 0x80);

        /// <summary>The colour of a footer drawn in <paramref name="tone"/>; null for plain white.</summary>
        internal static UiColor? FooterTint(StockUiFooterTone tone) => tone switch
        {
            StockUiFooterTone.FullCharges => FooterHighlightTint,
            StockUiFooterTone.NoCharges => NoChargesTint,
            _ => null,
        };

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

        /// <summary>The window for a page (sized to its lines), or the empty <c>iteminfo</c> window without one; null when the UI DAT lacks it.</summary>
        public static UiMenuDefinition? FrameOf(UiResourceLibrary library, StockUiItemDescriptionPage? page)
        {
            string name = page != null ? StockUiItemDescription.FrameFor(page.LineCount) : StockUiShop.InfoMenu;
            if (library.TryGetMenu(name, out var info) || library.TryGetMenu(StockUiShop.InfoMenu, out info)) return info;
            return null;
        }

        /// <summary>The window's own screen scale (#621 round 2), else its parent's <paramref name="parentScale"/>.</summary>
        public static float ScaleOf(StockUiRenderer renderer, float parentScale) => renderer.ScaleOf(StockUiWindowIds.ItemInfo, parentScale);

        /// <summary>The window's height in screen px at <paramref name="scale"/> for a page (0 when the UI DAT lacks it).</summary>
        public static float HeightOf(UiResourceLibrary library, StockUiItemDescriptionPage? page, float scale) =>
            FrameOf(library, page) is { } info ? info.Frame.Height * scale : 0;

        /// <summary>
        /// Draws the item info window with its top left at <paramref name="at"/>: the item's icon (with
        /// <paramref name="stackCount"/> over it when given) and the page's lines, footer and page arrow, or the empty window
        /// when <paramref name="page"/> is null. A linkshell item's icon takes its <paramref name="linkshellColor"/> (#490 round 6);
        /// <paramref name="marks"/> are drawn at the top right (#657). <paramref name="useFooter"/> is enchanted equipment's live
        /// footer in place of the page's; <paramref name="worn"/> draws the name in the worn green (#892); <paramref name="nameTint"/>, when given and not worn, colours the name line (the bid question's yellow name, #948).
        /// <para>
        /// The window has a size of its own wherever it shows (#621 round 2, <see cref="StockUiWindowIds.ItemInfo"/>): drawn at
        /// <see cref="StockUiRenderer.ScaleOf"/> rather than <paramref name="at"/>'s scale, its <paramref name="fixedCorner"/>
        /// (the top left, or the bottom left for a window standing on the log, whose caller places it by <see cref="HeightOf"/> at
        /// that scale) where <paramref name="at"/> puts it.
        /// </para>
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            Func<ushort, ItemRecord?>? itemLookup, ushort itemId, StockUiItemDescriptionPage? page, StockUiPlacement at,
            int? stackCount = null, ushort linkshellColor = 0, StockUiUseFooter? useFooter = null, StockUiItemMarks marks = StockUiItemMarks.None,
            UiAnchor fixedCorner = UiAnchor.TopLeft, bool worn = false, UiColor? nameTint = null)
        {
            if (FrameOf(library, page) is not { } info) return;
            at = at with { Scale = ScaleOf(renderer, at.Scale) };
            float s = at.Scale;
            renderer.ReportResizable(StockUiWindowIds.ItemInfo, info.Frame, at, info.Frame.Width * s, info.Frame.Height * s, fixedCorner);
            if (page == null)
            {
                renderer.DrawMenu(info, at, includeButtons: true, opaqueBody: true);
                return;
            }
            renderer.DrawMenu(info, at, includeButtons: false, opaqueBody: true);
            UiColor? iconTint = null;
            if (linkshellColor != 0)
            {
                var (r, g, b) = StockUiLinkshellColors.Rgb(linkshellColor);
                iconTint = StockUiNamePlates.PearlTint(r, g, b);
            }
            StockUiMenuWindow.DrawItemIcon(renderer, itemLookup, itemId, at.X + IconX * s, at.Y + IconY * s, IconSize * s, iconTint);
            if (stackCount is { } count) DrawCount(renderer, font, count, at);
            // The text box: from (51,4) to the right edge, the window's height (StockUiTextBoxes clips to it). An augment page
            // (#800) draws its augment lines in the augment colour; the name is the worn green while we wear the item (#892).
            StockUiTextBoxes.DrawLines(renderer, font, logFont, page.Lines, at.X + TextX * s, at.Y + TextY * s,
                info.Frame.Width - TextX, info.Frame.Height - TextY, s,
                tinted: page.AugmentLines, tint: AugmentTint, firstLineColor: worn ? StockUiItemWindow.EquippedTint : nameTint);
            DrawMarks(renderer, library, marks, at);
            // Enchanted equipment's live footer (its countdown) in place of the page's (#624 round 3), but not on an augment page.
            var live = page.IsAugmentPage ? null : useFooter;
            string footer = live?.Text ?? page.Footer;
            var footerTint = FooterTint(live?.Tone ?? page.FooterTone);
            float right = at.X + FooterLine(info.Frame.Width, hasMore: false).FooterRight * s;
            float footerY = at.Y + (TextY + page.Lines.Count * StockUiLogFont.CellHeight) * s;
            // The augments' footer (#800): on a line of its own above the item's own footer, else in the footer's place.
            if (page.AugmentFooter.Length > 0)
            {
                var augmentTint = page.AugmentFooterHighlighted ? FooterHighlightTint : (UiColor?)null;
                if (page.AugmentFooterOwnLine)
                {
                    StockUiTextBoxes.DrawLine(renderer, font, logFont, page.AugmentFooter, right - StockUiTextBoxes.MeasureLine(font, logFont, page.AugmentFooter) * s, footerY, s, augmentTint);
                    footerY += StockUiLogFont.CellHeight * s;
                }
                else
                {
                    footer = page.AugmentFooter;
                    footerTint = augmentTint;
                }
            }
            if (footer.Length == 0 && !page.HasMore) return;
            if (page.HasMore)
            {
                // The page arrow at the line's right end, the footer moved left of it.
                var (footerRight, arrowX) = FooterLine(info.Frame.Width, hasMore: true);
                StockUiTextBoxes.DrawLine(renderer, font, logFont, PageArrow, at.X + arrowX!.Value * s, footerY, s);
                right = at.X + footerRight * s;
            }
            // Right-aligned, but never left of the text box (a footer wider than the box ran off the window's left, #621 round 2).
            float footerX = Math.Max(at.X + TextX * s, right - StockUiTextBoxes.MeasureLine(font, logFont, footer) * s);
            StockUiTextBoxes.DrawLine(renderer, font, logFont, footer, footerX, footerY, s, footerTint);
        }

        /// <summary>
        /// Draws the description a window shows (<see cref="StockUiOpenMenu.DescribedItem"/> on its
        /// <see cref="StockUiOpenMenu.ShownDescriptionPage"/>) with its top left at <paramref name="at"/>; the empty window when
        /// <paramref name="emptyWhenNone"/> and nothing is described, else nothing; <paramref name="nameTint"/> colours the name line.
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            StockUiOpenMenu menu, StockUiPlacement at, bool emptyWhenNone = false, UiAnchor fixedCorner = UiAnchor.TopLeft,
            UiColor? nameTint = null)
        {
            var page = menu.ShownDescriptionPage;
            if (page == null && !emptyWhenNone) return;
            Draw(renderer, library, font, logFont, menu.ItemLookup, menu.DescribedItem, page, at, menu.DescribedStackCount, menu.DescribedLinkshellColor,
                menu.DescribedUseFooter(DateTime.UtcNow), page != null ? menu.DescribedItemMarks : StockUiItemMarks.None, fixedCorner, menu.DescribedItemWorn, nameTint);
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

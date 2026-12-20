// src/Gordian.App/Graphics/StockUiWindowPlacement.cs
using System;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Where a window goes relative to another or to the log (#418: one rule each instead of a copy per window). The menu DAT
    /// authors a window's companions (the help bar, the item info window, the gil window, the list beside a grid) at layout
    /// places in the same 512 x 448 space as the window itself, so a companion keeps its authored offset from the window
    /// wherever the window was moved; a window at the bottom left sits on the log's top edge and rises with it. The log's top edge is
    /// Window 1's, or Window 2's while Vertical stacks it on Window 1 (<see cref="LogTop(float, float?, bool, bool)"/>).
    /// </summary>
    public static class StockUiWindowPlacement
    {
        /// <summary>
        /// Gap between the screen's bottom and a window placed at the bottom while the log is hidden (PROVISIONAL: the
        /// capture shows the description close to the bottom; its exact margin depends on how the capture was cropped).
        /// </summary>
        public const float BottomMargin = 16;

        /// <summary>
        /// A window authored at layout (<paramref name="layoutX"/>, <paramref name="layoutY"/>) placed beside a parent window
        /// drawn at <paramref name="parent"/> whose authored frame is <paramref name="parentFrame"/>: the authored offset
        /// between the two, at the parent's scale.
        /// </summary>
        public static StockUiPlacement Beside(StockUiPlacement parent, UiMenuFrame parentFrame, float layoutX, float layoutY)
        {
            float s = parent.Scale;
            return new StockUiPlacement(parent.X + (layoutX - parentFrame.X) * s, parent.Y + (layoutY - parentFrame.Y) * s, s, false);
        }

        /// <summary>A companion window at its own authored place beside the parent (<see cref="Beside(StockUiPlacement, UiMenuFrame, float, float)"/>).</summary>
        public static StockUiPlacement Beside(StockUiPlacement parent, UiMenuFrame parentFrame, UiMenuFrame companion) =>
            Beside(parent, parentFrame, companion.X, companion.Y);

        /// <summary>
        /// The screen y a window at the bottom ends on: the log's top edge, or the screen's bottom less
        /// <see cref="BottomMargin"/> while the log is hidden (0 without a screen).
        /// </summary>
        public static float BottomOf(StockUiScreen screen, float scale) =>
            screen.LogTop ?? (screen.Height > 0 ? screen.Height - BottomMargin * scale : 0);

        /// <summary>
        /// The log's top edge, which what stands on the log stands on: Window 1's (<paramref name="window1Top"/>), or Window
        /// 2's (<paramref name="window2Top"/>, null when it is not drawn) while Vertical stacks it on Window 1 unmoved (#1257:
        /// retail puts the item info box, the event question and the compass on Window 2, local LSB, 2026-12-14). Beside
        /// Window 1 (Horizontal) or moved, Window 2 leaves them on Window 1.
        /// </summary>
        public static float LogTop(float window1Top, float? window2Top, bool window2Moved, bool horizontal) =>
            window2Top is { } top && !window2Moved && !horizontal ? top : window1Top;

        /// <summary>Whether the screen is known (a size or the log's edge), so windows can be placed against it.</summary>
        public static bool HasScreen(StockUiScreen screen) => screen.Height > 0 || screen.LogTop != null;

        /// <summary>
        /// Whether a sub-window stays at its authored place rather than following the root window: the shop's list and quantity
        /// prompt, the Treasure Pool, Items / Equipment, Auction House, Blue Magic and macro windows, and a spell list's Options.
        /// The Options window is shown at its authored place until + / Y opens it, so following the command menu, which rides
        /// on the log's line count, made it slide down when opened (round 2 of the 2026-11-03 test).
        /// </summary>
        public static bool KeepsOwnPlace(StockUiOpenMenu menu) =>
            menu.ShopSide != null || menu.IsTreasureWindow || menu.IsItemWindow || menu.IsAuctionWindow || menu.IsBlueMagicWindow || menu.IsActionOptions
            || menu.MacroView is StockUiMacroView.PaletteEditor or StockUiMacroView.Editor or StockUiMacroView.LineOptions or StockUiMacroView.ButtonOptions;

        /// <summary>
        /// How far (layout px) the command menu and its chat modes stand above the log's top edge: their bottom border 5 px
        /// above the log's where they stood 3 px above it (retail on local LSB, 2026-12-13, #1173).
        /// </summary>
        public const float CommandMenuLogGap = 2;

        /// <summary>
        /// How far (layout px) an item window's item info box stands above the log's top edge: retail's bottom border 5 px
        /// above the log's where GordianXI's stood 3 px above it, with Multi-window off, Horizontal and Vertical (retail on
        /// local LSB at UI 1:1, the Items list, 2026-12-14 and 2026-12-17, #1338). Only the item box: the Check window's box
        /// stands elsewhere on retail, and the event's item window and the synthesis result keep their own 2 px
        /// (<c>StockUiMenuWindow.QueryItemInfoGap</c>). While the log is hidden the box keeps its place on the screen's bottom.
        /// </summary>
        public const float ItemInfoLogGap = 2;

        /// <summary>
        /// Whether a root window the player has not moved stands with its bottom on the log's top edge, rising and falling
        /// with the log's line count: the command menu, the shop's Buy / Sell window, the moogle's menus and an event's
        /// question. The DAT authors them for the eight-line log only. Retail's question box (366 x 88) ends on the log's top
        /// border with its left edge level with the log's at 4, 8 and 9 lines (retail on local LSB, 1920x1080, UI 1:1,
        /// Bastok Mog House event 30000, 2026-12-12; #1175).
        /// </summary>
        public static bool StandsOnLog(StockUiOpenMenu menu) =>
            menu.IsCommandMenu || menu.IsShopMenu || SubMenuStandsOnLog(menu);

        /// <summary>
        /// Whether a window opened over another menu still stands on the log's top edge rather than following its root: the
        /// moogle's menus and Layout menus, and a question (Remodel's house styles over the moogle's menu; PROVISIONAL, retail
        /// greyed Remodel for the tester, so only the event question's place is retail's).
        /// </summary>
        public static bool SubMenuStandsOnLog(StockUiOpenMenu menu) => menu.IsQuery || StockUiMogHouse.StandsOnLog(menu.Name);

        /// <summary>
        /// The top of a root window placed on the log (<see cref="StandsOnLog"/>), or null when it keeps its own place: the
        /// player moved it (its layout slot, <c>/uilayout query</c> for a question), the log is not shown, or it is not one
        /// of those windows.
        /// </summary>
        public static float? RootTopOnLog(StockUiOpenMenu root, bool moved, float? logTop, float scale, float height) =>
            !moved && logTop is { } top && StandsOnLog(root)
                ? TopOnLogEdge(root.Menu.Frame, top - (root.IsCommandMenu ? CommandMenuLogGap * scale : 0), scale, height)
                : null;

        /// <summary>
        /// Where a window goes with its bottom on Window 1 top edge and its authored offset from the log left edge (the confirm
        /// windows, the chat modes): it moves with the log and follows its line count.
        /// </summary>
        public static (float X, float Y) OnLog(UiMenuFrame frame, float logLeft, float logTop, float scale, float width, float height) =>
            (Math.Clamp(logLeft + (frame.X - LogAuthoredX) * scale, 0, Math.Max(0, width - frame.Width * scale)), TopOnLogEdge(frame, logTop, scale, height));

        /// <summary>The top of a window whose bottom is on the log's top edge (<paramref name="logTop"/>), kept on screen.</summary>
        public static float TopOnLogEdge(UiMenuFrame frame, float logTop, float scale, float height) =>
            Math.Clamp(logTop - frame.Height * scale, 0, Math.Max(0, height - frame.Height * scale));

        /// <summary>
        /// A window at its authored place under the help bar, moved down so a help bar larger than it (the help bar's own size,
        /// #621 round 2) never covers it: by how far the help bar's bottom (<see cref="StockUiRenderer.HelpBarBottom"/>) lies
        /// below where it would be at the window's scale. Only windows hanging from the top of the screen below the help bar's
        /// top move (not the Status window's stats side, which stands in the title box's place); unchanged while no help bar
        /// shows. The menus the player has moved keep their place: the caller does not ask for them.
        /// </summary>
        public static StockUiPlacement BelowHelpBar(StockUiRenderer renderer, UiMenuFrame frame, StockUiPlacement at, float screenHeight = 0)
        {
            float push = HelpBarPush(renderer, frame, at.Scale);
            if (push <= 0) return at;
            float y = at.Y + push;
            if (screenHeight > 0) y = Math.Min(y, Math.Max(0, screenHeight - frame.Height * at.Scale));
            return at with { Y = y };
        }

        /// <summary>How far (screen px) <see cref="BelowHelpBar"/> moves a window authored at <paramref name="frame"/> at a scale.</summary>
        public static float HelpBarPush(StockUiRenderer renderer, UiMenuFrame frame, float scale) =>
            HelpBarPush(renderer.HelpBarBottom, renderer.HelpBarAuthoredTop, renderer.HelpBarAuthoredBottom, frame, scale);

        /// <summary>
        /// How far (screen px) a window authored at <paramref name="frame"/> drawn at <paramref name="scale"/> moves down to clear
        /// a help bar whose bottom is at <paramref name="helpBarBottom"/> (screen px; null: no help bar) and whose authored edges
        /// are <paramref name="authoredTop"/> and <paramref name="authoredBottom"/> (layout px).
        /// </summary>
        public static float HelpBarPush(float? helpBarBottom, float authoredTop, float authoredBottom, UiMenuFrame frame, float scale)
        {
            if (helpBarBottom is not { } bottom || ((int)frame.Anchor & 2) != 0 || frame.Y <= authoredTop) return 0;
            float push = bottom - authoredBottom * scale;
            return push > 0.5f ? push : 0;
        }

        /// <summary>The log window's authored left edge (<c>logwindo</c>, 16): a window's offset on the log is measured from it.</summary>
        private const float LogAuthoredX = 16;

        /// <summary>
        /// The top of a window <paramref name="height"/> screen px tall with its bottom on the log's top edge; while the log
        /// is hidden, the screen's bottom (<see cref="BottomOf"/>), or <paramref name="hiddenLogTop"/> when the window has
        /// its own place then; without a screen, <paramref name="fallbackTop"/>. Never above the screen's top.
        /// </summary>
        public static float TopOnLog(StockUiScreen screen, float scale, float height, float fallbackTop, float? hiddenLogTop = null)
        {
            float y = screen.LogTop is { } top ? top - height
                : screen.Height > 0 ? hiddenLogTop ?? BottomOf(screen, scale) - height
                : fallbackTop;
            return y < 0 ? 0 : y;
        }

        /// <summary>
        /// The top of an item window's item info box placed by its bottom: <see cref="ItemInfoLogGap"/> above the log's top
        /// edge, else as <see cref="TopOnLog"/> (the screen's bottom while the log is hidden, or <paramref name="fallbackTop"/>).
        /// </summary>
        public static float ItemInfoTopOnLog(StockUiScreen screen, float scale, float height, float fallbackTop) =>
            TopOnLog(screen, scale, height + (screen.LogTop != null ? ItemInfoLogGap * scale : 0), fallbackTop);
    }
}

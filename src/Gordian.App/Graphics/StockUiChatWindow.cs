// src/Gordian.App/Graphics/StockUiChatWindow.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the stock chat (Tier 2 chunk 5): a log window (frame, title over the top border, text rows) and the chat
    /// input line (<c>inline</c>) with the chat mode's tab above it. Frames are DAT menus; the text is composed by
    /// the client in the log font (<see cref="StockUiLogFont"/>).
    /// <para>
    /// Layout measured from retail at 1:1: a log window is its DAT frame ("log1".."log8": 22 px + 16 per extra line,
    /// so 6 + 16 a line) from its border's outer row to the bottom border's (local LSB, 2026-12-14, #1207: 898 to 1063 at
    /// ten lines, the bright middle rows 16 + 3 px a line apart: 163, 147 and 131 at ten, nine and eight); rows
    /// are 16 px from 2 px below the frame top, text 6 px in; the title ends 45 px from the right edge, centred on the
    /// top border, which breaks around it (capture of 2026-09-27, 2560 x 1440). The input line takes the bottom 22 px
    /// of Window 1 and the rows that no longer fit above it are not shown (the log keeps its top).
    /// </para>
    /// </summary>
    public static class StockUiChatWindow
    {
        /// <summary>First row's top below the frame top, row pitch, and the text's side insets (layout pixels).</summary>
        public const float RowTop = 2, RowPitch = 16, TextLeft = 6, TextRight = 6, BottomPadding = 3;

        /// <summary>The title's right end (from the frame's right edge), its top (from the frame top), and the border break around it.</summary>
        public const float TitleRightInset = 45, TitleTop = -3, TitleGap = 4;

        /// <summary>
        /// The chat mode's tab (a 64 x 12 <c>fep</c> pill): the DAT's <c>insay</c>/<c>inshout</c>/<c>intell</c>/
        /// <c>inparty</c>/<c>inlink</c> menus place it at (16, 400), the input line being at (16, 410), so it sits
        /// 10 px above the line's top, overlapping its edge.
        /// </summary>
        public const float TabLeft = 0, TabTop = -10, TabHeight = 12;

        /// <summary>
        /// The input line's text inset from its left edge: retail's "/tell Bevel" starts 4 px left of where the log's inset put
        /// it (local LSB, 2026-12-13, #1115).
        /// </summary>
        public const float InputTextLeft = 2;

        /// <summary>
        /// The password window an event opens (opcode 0x71 sub 0x00): the chat line's strip with the DAT's "Password:" label, its
        /// own 366 px wide. The text starts 80 px in, 1 px lower than the chat line's (retail on local LSB, 2026-12-18, UI 1:1:
        /// "Buxu" is lit from screen x 98, y 1409, where the chat line's is from 20, 1408; #1321).
        /// </summary>
        public const string PasswordMenu = "passinpu";
        private const float PasswordTextLeft = 80, PasswordTextDrop = 1;

        // The caret is a 1-px bar from the pale texel of the "gauge" strip (the chat filter scrollbar's thumb colour).
        private const string CaretTexture = "gauge";
        private const float CaretSourceX = 30, CaretSourceY = 12, CaretHeight = 13;
        private static readonly UiColor Neutral = new(0x80, 0x80, 0x80, 0x80);

        // The "kaipage" page-wait arrow (anc "btwait", 10 x 11) marks a window scrolled back from the newest line.
        private const float MoreMarkerInset = 14;

        // The same arrow after a dialog line that waits for Confirm: 2 px past the text, 3 px below the row's top
        // (the retail recording shows it centred on the text's height).
        private const float WaitArrowGap = 2, WaitArrowTop = 3;

        /// <summary>
        /// A channel's default log colour (half scale, 0x80 = 1.0): its Font Colors row's retail default
        /// (<see cref="StockUiFontColors"/>, read from a fresh character's cnf.dat), or the fixed colour of channels
        /// without a row (system text white, server chat-type text violet).
        /// </summary>
        public static UiColor ChannelColor(ChatLogChannel channel) => StockUiFontColors.ForChannel(channel) is { } id
            ? StockUiFontColors.Get(id).Default.ToUiColor()
            : StockUiFontColors.FixedColor(channel);

        /// <summary>
        /// A line's colour: its Font Colors row as the player has set it (<paramref name="settings"/>; the retail default
        /// without one), or its channel's fixed colour.
        /// </summary>
        public static UiColor LineColor(ChatLogLine line, StockUiSettings? settings)
        {
            if (line.Tint is { } tint) return tint;
            if (line.FontColor is not { } id) return StockUiFontColors.FixedColor(line.Channel);
            return (settings?.GetFontColor(id) ?? StockUiFontColors.Get(id).Default).ToUiColor();
        }

        /// <summary>
        /// Advances a window's slide: the offset decays at one row per <see cref="RowSlideSeconds"/>, and the rows of
        /// lines added since the last frame are added to it, so they start below the window's bottom edge. Returns
        /// the offset in rows (0 when idle or without a state).
        /// </summary>
        private static float UpdateSlide(LogScrollState? scroll, IReadOnlyList<ChatLogLine> lines, StockUiLogFont logFont, float textWidth,
            int timestampMode, int rows)
        {
            if (scroll == null) return 0;
            long now = Stopwatch.GetTimestamp();
            if (scroll.LastTimestamp != 0)
            {
                double elapsed = (now - scroll.LastTimestamp) / (double)Stopwatch.Frequency;
                scroll.OffsetRows = Math.Max(0, scroll.OffsetRows - (float)(elapsed / RowSlideSeconds));
            }
            scroll.LastTimestamp = now;

            var newest = lines.Count > 0 ? lines[^1] : null;
            if (!ReferenceEquals(newest, scroll.Newest))
            {
                if (scroll.Newest != null && newest != null)
                {
                    int newRows = 0;
                    bool found = false;
                    for (int i = lines.Count - 1; i >= 0 && newRows < rows; i--)
                    {
                        if (ReferenceEquals(lines[i], scroll.Newest))
                        {
                            found = true;
                            break;
                        }
                        newRows += StockUiChatLog.GetWrappedRows(lines[i], logFont.GetAdvance, textWidth, timestampMode).Count;
                    }
                    // The previous newest line may have left the copied window; the rows counted are still the new ones.
                    _ = found;
                    scroll.OffsetRows = Math.Min(rows, scroll.OffsetRows + newRows);
                }
                scroll.Newest = newest;
            }
            return scroll.OffsetRows;
        }

        /// <summary>
        /// Timestamp colour: the <c>/echo</c> lines' pale yellow (<see cref="StockUiFontColors.EchoColor"/>); about
        /// (255, 255, 228) over the log in a retail capture (2026-09-27).
        /// </summary>
        public static readonly UiColor TimestampColor = StockUiFontColors.EchoColor;

        /// <summary>
        /// A log window's height (layout px) for a fractional line count: the frame "logN", 22 px + 16 per line after the
        /// first; below one line it shrinks to nothing.
        /// </summary>
        public static float WindowHeight(float lines) => lines >= 1 ? 22 + RowPitch * (lines - 1) : Math.Max(0, lines) * 22;

        /// <summary>Rows that fit in a window of <paramref name="textBottom"/> layout pixels (from its top) of text area.</summary>
        public static int RowsThatFit(float textBottom, int maxRows)
        {
            int rows = (int)Math.Floor((textBottom - RowTop) / RowPitch);
            return Math.Clamp(rows, 0, maxRows);
        }

        /// <summary>
        /// The slide of a log window's new rows (retail recording, 2026-09-28): a new row enters from the window's
        /// bottom edge and every row above moves up one pitch over about a third of a second, a wrapped line's rows
        /// one after another. Kept per window by the HUD; <see cref="OffsetRows"/> is how many rows the content
        /// still sits below its resting place.
        /// </summary>
        public sealed class LogScrollState
        {
            public ChatLogLine? Newest;
            public float OffsetRows;
            public long LastTimestamp;

            /// <summary>Starts over: the next frame takes the log as it stands, with nothing sliding in (a character switch, #377).</summary>
            public void Reset()
            {
                Newest = null;
                OffsetRows = 0;
                LastTimestamp = 0;
            }
        }

        /// <summary>Seconds a new row takes to slide up one pitch (about ten 30 fps frames in the recording).</summary>
        public const double RowSlideSeconds = 0.3;

        /// <summary>Rows drawn beyond the window's count while sliding, so the rows leaving the top move out rather than vanish.</summary>
        private const int SlideExtraRows = 2;

        /// <summary>
        /// Draws a log window: the frame (<paramref name="frameWidth"/> x <paramref name="frameHeight"/>, opaque when
        /// <paramref name="selected"/> for scrolling), its title over the top border, and <paramref name="rows"/>
        /// rows of text from the top, the newest line on the last row; the page-wait arrow when scrolled back. With a
        /// <paramref name="scroll"/> state, rows that arrived since the last frame slide in from the bottom.
        /// <paramref name="dialogWaitLine"/>: the line carrying the page-wait arrow, counted from the newest (0): the last line
        /// of the event line waiting for Confirm (<c>EventDialogController.DialogLogEnd</c>); -1 when none waits in this log.
        /// </summary>
        public static void DrawLog(StockUiRenderer renderer, UiResourceLibrary library, UiMenuDefinition frame, StockUiLogFont logFont,
            UiFont? titleFallback, StockUiPlacement placement, float frameWidth, float frameHeight, int rows,
            IReadOnlyList<ChatLogLine> lines, int timestampMode, bool scrolledBack, string title, bool selected, int dialogWaitLine = -1,
            LogScrollState? scroll = null, StockUiSettings? settings = null, float riseRows = 0)
        {
            float s = placement.Scale;
            var titles = StockUiTitleText.For(library);
            float titleWidth = string.IsNullOrEmpty(title) ? 0 : titles.Measure(title, titleFallback);
            float titleLeft = frameWidth - TitleRightInset - titleWidth;
            (float, float)? gap = titleWidth > 0 ? (titleLeft - TitleGap, frameWidth - TitleRightInset + TitleGap) : null;
            renderer.DrawMenu(frame, placement, includeButtons: false, frameWidth, opaqueBody: selected, frameHeight: frameHeight,
                topBorderGap: gap);
            if (titleWidth > 0) titles.Draw(renderer, title, placement.X + titleLeft * s, placement.Y + TitleTop * s, s, titleFallback);

            float textWidth = frameWidth - TextLeft - TextRight;
            if (rows <= 0 || textWidth <= 0) return;

            // Collect wrapped rows from the newest line back until the window is full (and a little past it, for the
            // rows leaving the top while the content slides).
            int collect = rows + SlideExtraRows;
            var visible = new List<(ChatLogRow Row, ChatLogLine Line)>(collect);
            for (int i = lines.Count - 1; i >= 0 && visible.Count < collect; i--)
            {
                var wrapped = StockUiChatLog.GetWrappedRows(lines[i], logFont.GetAdvance, textWidth, timestampMode);
                for (int r = wrapped.Count - 1; r >= 0 && visible.Count < collect; r--) visible.Add((wrapped[r], lines[i]));
            }

            float slide = scrolledBack ? 0 : UpdateSlide(scroll, lines, logFont, textWidth, timestampMode, rows);
            // A window being resized (reactive sizing) is drawn shorter than its rows: they keep their place against the
            // bottom edge (moved up by riseRows) and the ones above the top are clipped.
            riseRows = Math.Clamp(riseRows, 0, rows);
            bool clipped = slide > 0 || riseRows > 0;
            if (clipped) renderer.SetClip(placement.X, placement.Y + RowTop * s, frameWidth * s, Math.Max(0, rows - riseRows) * RowPitch * s);

            int waitRow = dialogWaitLine >= 0 && !scrolledBack ? WaitingLineRow(visible, dialogWaitLine) : -1;
            float waitEnd = 0, waitY = 0;
            bool waitDrawn = false;
            for (int k = 0; k < visible.Count; k++)
            {
                float row = rows - 1 - k + slide;
                if (row >= rows || row <= -1) continue;
                float x = placement.X + TextLeft * s, y = placement.Y + (RowTop + (row - riseRows) * RowPitch) * s;
                float end = DrawRow(renderer, library, logFont, visible[k].Line, visible[k].Row, timestampMode, x, y, s, settings);
                if (k == waitRow)
                {
                    waitEnd = end;
                    waitY = y;
                    waitDrawn = true;
                }
            }
            if (clipped) renderer.ClearClip();

            // An event line waiting for Confirm carries the page-wait arrow right after its text (a retail recording,
            // 2026-09-28): the "kaipage" group's six-frame gold arrow, stepped like the target cursor. It stays on that line
            // when other lines print below it (#1192: retail kept it after Endracion's line with "<name> falls to the ground."
            // under it, local LSB, 2026-12-13).
            if (waitDrawn && library.TryGetGroup("kaipage", out var wait) && wait.Images.Count > 0)
            {
                int step = (int)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency * StockUiTargetWindow.CursorStepSeconds));
                int cycle = Math.Max(1, 2 * wait.Images.Count - 2);
                int frameIndex = step % cycle;
                if (frameIndex >= wait.Images.Count) frameIndex = cycle - frameIndex;
                renderer.DrawImage(wait.Images[frameIndex], waitEnd + WaitArrowGap * s, waitY + WaitArrowTop * s, s);
            }

            if (scrolledBack && library.TryGetGroup("kaipage", out var marker) && marker.Images.Count > 0)
            {
                float bottom = RowTop + (rows - riseRows) * RowPitch;
                renderer.DrawImage(marker.Images[0], placement.X + (frameWidth - MoreMarkerInset) * s,
                    placement.Y + (bottom - MoreMarkerInset + 2) * s, s);
            }
        }

        /// <summary>
        /// Which of the rows (newest first) carries the page-wait arrow: the last row of line <paramref name="waitLine"/>
        /// (counted from the newest, 0), the waiting event line's last, whatever printed after it, zone messages on the
        /// Dialog channel included (#1360); -1 when that line is not in view.
        /// </summary>
        internal static int WaitingLineRow(IReadOnlyList<(ChatLogRow Row, ChatLogLine Line)> rows, int waitLine)
        {
            int seen = -1;
            ChatLogLine? previous = null;
            for (int k = 0; k < rows.Count; k++)
            {
                var line = rows[k].Line;
                if (ReferenceEquals(line, previous)) continue;
                previous = line;
                if (++seen == waitLine) return k;
            }
            return -1;
        }

        private static readonly List<StockUiChatLog.Piece> RowPieces = new();

        /// <summary>
        /// The gaiji group the auto-translate markers come from: image 8 is 0xEF 0x27 (the opening marker, the left half of
        /// <c>markgree</c>), image 9 is 0xEF 0x28 (the closing one, the right half of <c>markred</c>); images 0-7 are the
        /// element icons 0xEF 0x1F-0x26. Read from the English menu DAT (#650).
        /// </summary>
        public const string GaijiGroup = "usgaiji";
        public const int AutoTranslateOpenImage = 8, AutoTranslateCloseImage = 9;

        /// <summary>
        /// The colours of the markers when the gaiji group is missing (a font mod without it): braces from the log font in
        /// the markers' greens and reds (the half-balls' middle texels, 3C9E4C and BD3020 at full scale). An interim fallback
        /// only: retail draws the gaiji images.
        /// </summary>
        public static readonly UiColor FallbackOpenColor = new(0x1E, 0x4F, 0x26, 0x80), FallbackCloseColor = new(0x5E, 0x18, 0x10, 0x80);

        /// <summary>
        /// Draws one wrapped row of a log line from <paramref name="x"/>: the timestamp in its own colour on the first row
        /// (retail draws it pale yellow whatever the line's colour), then the text run by run: a run's colour, else the
        /// line's; auto-translate markers as their gaiji images (8 px each). Returns the pen position after the row. The glyphs
        /// are added to the window behind them, as retail draws its log (#849).
        /// </summary>
        public static float DrawRow(StockUiRenderer renderer, UiResourceLibrary library, StockUiLogFont logFont, ChatLogLine line, ChatLogRow row,
            int timestampMode, float x, float y, float s, StockUiSettings? settings)
        {
            string text = StockUiChatLog.DisplayText(line, timestampMode);
            if (row.Start + row.Length > text.Length) return x;
            int stamp = text.Length - line.Text.Length;
            UiColor lineColor = LineColor(line, settings);
            StockUiChatLog.Pieces(line, row, stamp, RowPieces);
            foreach (var piece in RowPieces)
            {
                var span = text.AsSpan(piece.Start, piece.Length);
                if (piece.Timestamp)
                {
                    x = logFont.Draw(renderer, span, x, y, s, TimestampColor, blend: UiBlendMode.Add);
                    continue;
                }
                if (piece.Run is { Kind: not ChatLogRunKind.Text } marker)
                {
                    int image = marker.Kind == ChatLogRunKind.AutoTranslateOpen ? AutoTranslateOpenImage : AutoTranslateCloseImage;
                    if (library.TryGetGroup(GaijiGroup, out var gaiji) && image < gaiji.Images.Count)
                    {
                        renderer.DrawImage(gaiji.Images[image], x, y, s);
                        x += StockUiChatLog.MarkerAdvance * s;
                    }
                    else
                    {
                        x = logFont.Draw(renderer, span, x, y, s,
                            marker.Kind == ChatLogRunKind.AutoTranslateOpen ? FallbackOpenColor : FallbackCloseColor, blend: UiBlendMode.Add);
                    }
                    continue;
                }
                x = logFont.Draw(renderer, span, x, y, s, piece.Run is { } run ? RunColor(run, settings) ?? lineColor : lineColor, blend: UiBlendMode.Add);
            }
            return x;
        }

        /// <summary>A run's colour: its Font Colors row as the player has set it (a <c>1F c</c> code, #814), else its own, else null.</summary>
        public static UiColor? RunColor(ChatLogRun run, StockUiSettings? settings) =>
            run.FontColor is { } id && settings != null ? settings.GetFontColor(id).ToUiColor() : run.Color;

        /// <summary>The full-screen log's window (16,48, 366 x 384 authored, no title; its button 1 at (3,3) 64 x 16 is the selected tab's place).</summary>
        public const string FullLogMenu = "fulllog";

        /// <summary>
        /// The full-screen log's tab strip (retail capture 2026-10-04): the <c>fep</c> chat-mode pills (64 x 12) along the
        /// window's top edge, the selected tab orange and whole, the others grey and 30 px apart, each covering the right of
        /// the one before (so their labels show cut: "Wind", "Part", "Assi"). The strip starts at the window's left edge and
        /// 9 px above its top (retail 1:1 at 1920 x 1080, 2026-12-11, #1083: the selected pill at x 16-77, y 39-50 over a
        /// window whose top border is at y 48-50).
        /// </summary>
        public const float TabStripLeft = 0, TabStripRaise = 9, TabPitch = 30, SelectedTabWidth = 64;

        /// <summary>
        /// The most rows the full-screen log shows at once. Retail at 1920 x 1080 (local LSB, 2026-12-11, #1083) showed the
        /// newest 50 of 70 lines with the window's top 13 rows empty and the scroll bar up.
        /// </summary>
        public const int FullLogMaxRows = 50;

        /// <summary>
        /// The full-screen log's first row top below its top edge (layout px): the page is counted from here down to the
        /// bottom room, its rows held against the bottom, so the last row ends 3 px above the bottom border at 1920 x 1080,
        /// within 2 px of retail's (local LSB, 2026-12-14).
        /// </summary>
        public const float FullLogRowTop = 18;

        /// <summary>
        /// The full-screen log's body: the <c>fulllog</c> gradient twice over its authored 384 px and opaque below
        /// (<see cref="StockUiRenderer.DrawMenu"/>'s <c>bodyLayers</c>), which fits retail's opacity at 1920 x 1080 within
        /// 0.03 row by row (2026-12-11, #1083): see-through at the top, the scene gone a third of the way down.
        /// </summary>
        public const int FullLogBodyLayers = 2;

        /// <summary>
        /// The help bar while the log is selected (#1083): the title "Log Window" (ROM/165/76 #72) and "Press the confirm
        /// button to display full-screen log window." (ROM/165/75 #298), as retail shows them (local LSB, 2026-12-11).
        /// </summary>
        public const int LogHelpTitle = 72, LogHelpText = 298;

        /// <summary>
        /// The full-screen log's top edge on the screen: the <c>fulllog</c> window's authored y (48, 2 px under the help bar,
        /// which stays up over it), kept under the help bar when that bar is drawn larger (#621). Retail at 1920 x 1080
        /// (2026-12-11, #1083) draws the tabs at y 39-50 and the window from y 48.
        /// </summary>
        public static float FullLogTop(UiResourceLibrary library, float helpBarScale, float scale, uint width, uint height)
        {
            if (!library.TryGetMenu(FullLogMenu, out var menu)) return 0;
            var f = menu.Frame;
            float top = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height).Y;
            if (StockUiHelpBar.AuthoredEdges(library) is not { } edges) return top;
            return top + StockUiWindowPlacement.HelpBarPush(StockUiHelpBar.OnScreenBottom(library, helpBarScale, width, height), edges.Top, edges.Bottom, f, scale);
        }

        /// <summary>The <c>fep</c> images of each full-log tab: (grey, orange). Read from the group's sheet (10-32).</summary>
        public static (int Grey, int Orange) TabImages(StockUiLogTab tab) => tab switch
        {
            StockUiLogTab.Window1 => (18, 27),
            StockUiLogTab.Window2 => (19, 28),
            StockUiLogTab.Say => (10, 20),
            StockUiLogTab.Tell => (12, 22),
            StockUiLogTab.Party => (13, 23),
            StockUiLogTab.Linkshell => (14, 24),
            StockUiLogTab.Linkshell2 => (16, 25),
            StockUiLogTab.AssistE => (30, 32),
            StockUiLogTab.AssistJ => (29, 31),
            StockUiLogTab.Unity => (17, 26),
            _ => (11, 21), // Shout
        };

        private static readonly List<ChatLogLine> FullLogLines = new();

        /// <summary>
        /// Draws the full-screen log (Confirm while the log is selected): the <c>fulllog</c> frame from
        /// <paramref name="top"/> (<see cref="FullLogTop"/>) down to the log's bottom edge at <paramref name="width"/> (Window 1's
        /// width), see-through at the top as retail draws it (<see cref="FullLogBodyLayers"/>; 2026-12-03, #780, and 2026-12-11, #1083), the
        /// tab strip over its top edge (no Window 2 tab unless the log is split), the tab's lines from the bottom up (timestamps
        /// and colours as the log windows draw them, at most <see cref="FullLogMaxRows"/>) and, while the tab has lines out of
        /// view, a scrollbar on the right. Returns the rows shown (the page size).
        /// The rows end <paramref name="bottomRoom"/> above the bottom edge (<see cref="BottomPadding"/>, or the input line's
        /// room when it is open over the log).
        /// </summary>
        public static int DrawFullLog(StockUiRenderer renderer, UiResourceLibrary library, StockUiLogFont logFont, StockUiChat chat,
            float x, float top, float bottom, float width, float scale, int timestampMode, StockUiSettings? settings, float bottomRoom = BottomPadding)
        {
            if (!library.TryGetMenu(FullLogMenu, out var frame)) return 0;
            float s = scale;
            float height = Math.Max(FullLogRowTop + RowPitch, (bottom - top) / s);
            var placement = new StockUiPlacement(x, top, s, false);
            renderer.DrawMenu(frame, placement, includeButtons: false, width, frameHeight: height, bodyLayers: FullLogBodyLayers);

            if (library.TryGetGroup("fep", out var fep))
            {
                float tx = x + TabStripLeft * s, ty = top - TabStripRaise * s;
                foreach (var tab in Enum.GetValues<StockUiLogTab>())
                {
                    if (!chat.HasFullLogTab(tab)) continue;
                    bool selected = tab == chat.FullLogTab;
                    var (grey, orange) = TabImages(tab);
                    int image = selected ? orange : grey;
                    if (image < fep.Images.Count) renderer.DrawImage(fep.Images[image], tx, ty, s);
                    tx += (selected ? SelectedTabWidth : TabPitch) * s;
                }
            }

            var (fit, rows) = FullLogPage(height, bottomRoom);
            float rowsTop = top + (FullLogRowTop + (fit - rows) * RowPitch) * s;
            float textWidth = width - TextLeft - TextRight - ScrollbarRoom;
            int total = chat.Log.CopyTab(chat.FullLogTab, chat.FullLogScroll, rows, FullLogLines);
            var visible = new List<(ChatLogRow Row, ChatLogLine Line)>(rows);
            int wholeLines = 0;
            for (int i = FullLogLines.Count - 1; i >= 0 && visible.Count < rows; i--)
            {
                var wrapped = StockUiChatLog.GetWrappedRows(FullLogLines[i], logFont.GetAdvance, textWidth, timestampMode);
                if (visible.Count + wrapped.Count <= rows) wholeLines++;
                for (int r = wrapped.Count - 1; r >= 0 && visible.Count < rows; r--) visible.Add((wrapped[r], FullLogLines[i]));
            }
            for (int k = 0; k < visible.Count; k++)
            {
                float rx = x + TextLeft * s, ry = rowsTop + (rows - 1 - k) * RowPitch * s;
                DrawRow(renderer, library, logFont, visible[k].Line, visible[k].Row, timestampMode, rx, ry, s, settings);
            }

            // The lists' scrollbar (#1222): the menu DAT's caps and pale blue track in the 8 px column at the window's right
            // edge, from its top to its bottom border, as retail draws it (y 48 to 1063 at 1920 x 1080, local LSB,
            // 2026-12-14); the thumb as long as the page's share of the tab's lines, at the bottom at the newest lines and
            // rising by the share scrolled back. None while every line is in view (#1083).
            if (ShowsFullLogScrollbar(total, wholeLines, chat.FullLogScroll))
            {
                StockUiMenuWindow.DrawScrollbar(renderer, library, x + (width - StockUiMenuWindow.ScrollbarWidth) * s, top, top + height * s, s,
                    FullLogFirstLine(total, rows, chat.FullLogScroll), total, Math.Min(rows, total));
            }
            return rows;
        }

        /// <summary>
        /// The full-screen log's page in a window <paramref name="height"/> layout px tall: the rows that fit above
        /// <paramref name="bottomRoom"/> (<c>Fit</c>), and the rows used (<c>Rows</c>, at most <see cref="FullLogMaxRows"/>), which
        /// are held against the bottom, the top <c>Fit - Rows</c> left empty as retail leaves them.
        /// </summary>
        internal static (int Fit, int Rows) FullLogPage(float height, float bottomRoom)
        {
            int fit = Math.Max(1, (int)Math.Floor((height - FullLogRowTop - bottomRoom) / RowPitch));
            return (fit, Math.Min(fit, FullLogMaxRows));
        }

        /// <summary>
        /// Whether the full-screen log draws its scrollbar: while any of the tab's <paramref name="total"/> lines is not wholly on
        /// the page (only <paramref name="wholeLines"/> are) or the page is scrolled back (#1083).
        /// </summary>
        internal static bool ShowsFullLogScrollbar(int total, int wholeLines, int scroll) => total > wholeLines || scroll > 0;

        /// <summary>
        /// The scrollbar's first entry for a page of <paramref name="rows"/> of the tab's <paramref name="total"/> lines,
        /// <paramref name="scroll"/> lines back from the newest: the thumb sits at the track's bottom at the newest lines.
        /// </summary>
        internal static int FullLogFirstLine(int total, int rows, int scroll) => Math.Clamp(total - Math.Min(rows, total) - scroll, 0, total);

        private const float ScrollbarRoom = StockUiMenuWindow.ScrollbarWidth;

        /// <summary>
        /// A chosen auto-translate phrase on the input line: pale blue, no braces (retail client on local LSB, 2026-12-08,
        /// #844: peak about #9EBEFF on the line's backdrop; half scale).
        /// </summary>
        public static readonly UiColor InputPhraseColor = new(0x4F, 0x5F, 0x7F, 0x7F);

        /// <summary>The auto-translate menu's highlighted row, previewed on the line in bright green (retail peak #1CFF3F, #844).</summary>
        public static readonly UiColor InputPreviewColor = new(0x0E, 0x7F, 0x1F, 0x7F);

        /// <summary>
        /// Draws the chat input line: the <c>inline</c> strip opaque (as menus are) and stretched to
        /// <paramref name="frameWidth"/>, the tab of the line's chat mode on its top edge (<see cref="StockUiChatInput.TabMode"/>;
        /// none on a slash line that is not a chat-mode command, #1115), the text in the log font added to the line as the log's is, with no outline (retail on
        /// local LSB, 2026-12-13, #1115; scrolled left so the caret stays in view) and a blinking caret; chosen
        /// auto-translate phrases in pale blue and the menu's highlighted row in green where the word it completes was
        /// typed, then the menu above the line (<see cref="DrawCompletion"/>).
        /// </summary>
        public static void DrawInput(StockUiRenderer renderer, UiResourceLibrary library, StockUiLogFont logFont, UiMenuDefinition inline,
            StockUiPlacement placement, float frameWidth, StockUiChatInput input, long timestamp, UiFont? font = null,
            StockUiMenuController? menus = null)
        {
            float s = placement.Scale;
            bool password = inline.Name.Equals(PasswordMenu, StringComparison.OrdinalIgnoreCase);
            float textLeft = password ? PasswordTextLeft : InputTextLeft;
            renderer.DrawMenu(inline, placement, includeButtons: password, frameWidth, opaqueBody: true);

            var view = input.View;
            string text = view.Text;
            var tab = password ? null : StockUiChatInput.TabModeFor(text, input.Mode);
            if (tab is { } shown && library.TryGetGroup("fep", out var fep) && (int)shown < fep.Images.Count)
            {
                renderer.DrawImage(fep.Images[(int)shown], placement.X + TabLeft * s, placement.Y + TabTop * s, s);
            }
            if (!password && font != null && menus?.ChatInputTarget(tab) is { } target)
                DrawTarget(renderer, font, menus.ItemLookup, target, placement.X + TabLeft * s, placement.Y + TabTop * s, s);

            int caret = Math.Clamp(view.Caret, 0, text.Length);
            float available = frameWidth - textLeft - TextRight;
            int start = VisibleStart(logFont, text, caret, available);
            int end = start;
            float width = 0;
            while (end < text.Length && width + logFont.GetAdvance(text[end]) <= available) width += logFont.GetAdvance(text[end++]);

            float textX = placement.X + textLeft * s;
            float rowY = placement.Y + ((inline.Frame.Height - StockUiLogFont.CellHeight) * 0.5f + (password ? PasswordTextDrop : 0)) * s;
            UiColor plain = StockUiFontColors.FixedColor(ChatLogChannel.Say);
            float x = textX;
            for (int i = start; i < end;)
            {
                UiColor color = plain;
                int next = end;
                if (view.PreviewLength > 0 && i >= view.PreviewStart && i < view.PreviewStart + view.PreviewLength)
                    (color, next) = (InputPreviewColor, view.PreviewStart + view.PreviewLength);
                else
                {
                    if (view.PreviewLength > 0 && view.PreviewStart > i) next = Math.Min(next, view.PreviewStart);
                    foreach (var phrase in view.Phrases)
                    {
                        if (i >= phrase.Start && i < phrase.Start + phrase.Length) { (color, next) = (InputPhraseColor, phrase.Start + phrase.Length); break; }
                        if (phrase.Start > i) next = Math.Min(next, phrase.Start);
                    }
                }
                next = Math.Min(next, end);
                x = logFont.Draw(renderer, text.AsSpan(i, next - i), x, rowY, s, color, blend: UiBlendMode.Add);
                i = next;
            }

            if (view.Completion.IsOpen)
            {
                float anchorX = textX + logFont.MeasureWidth(text.AsSpan(start, Math.Clamp(view.PreviewStart, start, end) - start)) * s;
                DrawCompletion(renderer, library, logFont, view.Completion, anchorX, placement.Y, placement.X + frameWidth * s, s);
            }

            // Blink at 0.5 s on, 0.5 s off.
            if (Stopwatch.GetElapsedTime(0, timestamp).TotalMilliseconds % 1000 < 500)
            {
                float caretX = textX + (logFont.MeasureWidth(text.AsSpan(start, caret - start)) + 1) * s;
                float caretY = rowY + (StockUiLogFont.CellHeight - CaretHeight) * 0.5f * s;
                renderer.DrawTextureRect(CaretTexture, CaretSourceX, CaretSourceY, 1, 1, caretX, caretY, Math.Max(1, s), CaretHeight * s, Neutral);
            }
        }

        /// <summary>
        /// Where the text beside the tab goes (#1267): <see cref="TargetTextLeft"/> from the tab's left edge. A linkshell's item
        /// icon (<see cref="ShellIconSize"/> square, centred on the row, from <see cref="ShellIconLeft"/> px left of where the
        /// text would start) goes there first and its name <see cref="ShellNameLeft"/> px further right; the chat-mode list
        /// draws its shell the same way. Retail on local LSB, 2026-12-14, UI 1:1: the tab's 64 px from x 16, "No Linkshell",
        /// "No Unity" and "Maat" from x 83, a pearlsack's icon over x 83-97 and y 1029-1042 under a tab from y 1030 to 1041,
        /// "Chatmodes" from x 99 (its "C" starts a column into the glyph cell).
        /// </summary>
        public const float TargetTextLeft = 67, ShellIconLeft = 1, ShellNameLeft = 15, ShellIconSize = 16;

        /// <summary>
        /// Draws the text beside the tab (<see cref="StockUiMenuController.ChatInputTarget"/>) with the tab's top left at
        /// (<paramref name="tabX"/>, <paramref name="tabY"/>): at the chat-mode list's smaller text scale, added to what is
        /// behind it as that list draws it, a linkshell's name after its item's icon (<see cref="DrawShellIcon"/>).
        /// </summary>
        private static void DrawTarget(StockUiRenderer renderer, UiFont font, Func<ushort, ItemRecord?>? itemLookup, StockUiSideText target,
            float tabX, float tabY, float s)
        {
            float x = tabX + TargetTextLeft * s;
            if (target.Shell is { } shell) x = DrawShellIcon(renderer, itemLookup, shell, target.ShellColor, x, tabY, TabHeight, s);
            float ts = s * StockUiPartyWindow.TextScale;
            renderer.DrawText(font, target.Text, x, tabY + (TabHeight * s - font.LineHeight * ts) * 0.5f, ts, target.Tint, blend: UiBlendMode.Add);
        }

        /// <summary>
        /// Draws a linkshell item's icon in the shell's <paramref name="color"/> where a name beside a row would start
        /// (<paramref name="x"/>, screen px), centred on the row (<paramref name="rowTop"/>, <paramref name="rowHeight"/> layout
        /// px tall), and returns where the shell's name goes.
        /// </summary>
        public static float DrawShellIcon(StockUiRenderer renderer, Func<ushort, ItemRecord?>? itemLookup, StockUiLinkshellKind shell, ushort color,
            float x, float rowTop, float rowHeight, float s)
        {
            var (r, g, b) = StockUiLinkshellColors.Rgb(color);
            StockUiMenuWindow.DrawItemIcon(renderer, itemLookup, (ushort)shell, x - ShellIconLeft * s, rowTop + (rowHeight - ShellIconSize) * 0.5f * s,
                ShellIconSize * s, StockUiNamePlates.PearlTint(r, g, b));
            return x + ShellNameLeft * s;
        }

        /// <summary>
        /// The auto-translate menu (#845): the menu DAT's <c>fep</c> window (ROM/119/51, 96 x 134: a header row and seven
        /// 16-px rows from y 4), measured against the retail client on local LSB (2026-12-08, UI 1:1, 1920 x 1080):
        /// its bottom <see cref="CompletionLineGap"/> px above the input line's top and its left <see cref="CompletionTextLeft"/> px
        /// before the completed word,
        /// as wide as the list's widest row plus <see cref="CompletionPadding"/> up to <see cref="CompletionMaxWidth"/>
        /// (a row longer than that menu's text room is cut with "..."), and as tall for a short list. The header holds the log font's "▲" and an
        /// <c>n/N</c> counter in grey <c>fontshp</c>; the highlighted row sits on the group's cursor bar (<c>fep</c> image 2)
        /// from x 3 to the right edge, its text peach.
        /// </summary>
        public const string CompletionMenu = "fep";

        /// <summary>The menu's layout (layout pixels, from its top left).</summary>
        public const float CompletionRowTop = 4, CompletionTextLeft = 4, CompletionBarLeft = 3, CompletionPadding = 14,
            CompletionMaxWidth = 200, CompletionTextRight = 3, CompletionTriangleLeft = 12, CompletionCounterLeft = 42, CompletionLineGap = 1;

        /// <summary>The <c>fep</c> image the highlighted row sits on (the menu's cursor shape).</summary>
        public const int CompletionBarImage = 2;

        /// <summary>Highlighted row text (retail peak (218, 182, 163) over the bar) and the counter's grey (about (174, 171, 181)), half scale.</summary>
        public static readonly UiColor CompletionSelectedColor = new(0x6D, 0x5B, 0x51, 0x7F), CompletionCounterColor = new(0x57, 0x55, 0x5A, 0x7F);

        /// <summary>What the menu shows: its width, the rows of the selected row's page (cut to fit), the highlighted row on it and the counter.</summary>
        public sealed record CompletionLayout(float Width, IReadOnlyList<string> Rows, int Highlight, string Counter);

        /// <summary>
        /// Lays out the menu for <paramref name="view"/>: pages of <see cref="StockUiChatInput.CompletionPage"/> rows (the
        /// selected row's page), the counter <c>n/N</c>, or the notice as the only row when there is nothing to choose.
        /// </summary>
        public static CompletionLayout LayoutCompletion(StockUiChatInput.CompletionView view, Func<char, float> advance)
        {
            float Measure(string text) { float w = 0; foreach (char c in text) w += advance(c); return w; }
            // A row is cut when it would run past 3 px before the widest menu's edge (retail: "Can I add you to my f...",
            // "What's the battle plan?" whole, in a 200-px menu).
            float maxText = CompletionMaxWidth - CompletionTextLeft - CompletionTextRight;
            if (view.Rows.Count == 0)
            {
                string notice = Fit(view.Notice ?? string.Empty);
                return new(Math.Min(CompletionMaxWidth, Measure(notice) + CompletionPadding), [notice], -1, "0/0");
            }
            float widest = 0;
            foreach (var row in view.Rows) widest = Math.Max(widest, Measure(row.Label));
            int first = view.Selected / StockUiChatInput.CompletionPage * StockUiChatInput.CompletionPage;
            var rows = new List<string>(StockUiChatInput.CompletionPage);
            for (int i = first; i < Math.Min(first + StockUiChatInput.CompletionPage, view.Rows.Count); i++) rows.Add(Fit(view.Rows[i].Label));
            return new(Math.Min(CompletionMaxWidth, widest + CompletionPadding), rows, view.Selected - first, $"{view.Selected + 1}/{view.Rows.Count}");

            string Fit(string label)
            {
                float width = Measure(label);
                if (width <= maxText) return label;
                float room = maxText - Measure("...");
                int count = label.Length;
                while (count > 0 && width > room) width -= advance(label[--count]);
                return label[..count].TrimEnd() + "...";
            }
        }

        /// <summary>
        /// Draws the auto-translate menu (<see cref="CompletionMenu"/>) with its text <paramref name="anchorX"/> (screen px,
        /// where the completed word starts) and its bottom just above <paramref name="lineTop"/>, kept left of <paramref name="rightLimit"/>.
        /// With <paramref name="lineBottom"/> (the macro editor, #388), a menu with no room above the line goes just below it
        /// instead (PROVISIONAL: retail's macro editor menu is not captured).
        /// </summary>
        public static void DrawCompletion(StockUiRenderer renderer, UiResourceLibrary library, StockUiLogFont logFont,
            StockUiChatInput.CompletionView view, float anchorX, float lineTop, float rightLimit, float s, float? lineBottom = null)
        {
            if (!library.TryGetMenu(CompletionMenu, out var menu)) return;
            var layout = LayoutCompletion(view, logFont.GetAdvance);
            float height = menu.Frame.Height;
            float x = Math.Max(0, Math.Min(anchorX - CompletionTextLeft * s, rightLimit - layout.Width * s));
            float y = lineTop - (height + CompletionLineGap) * s;
            y = y < 0 && lineBottom is float below ? below + CompletionLineGap * s : Math.Max(0, y);
            renderer.DrawMenu(menu, new StockUiPlacement(x, y, s, false), includeButtons: false, frameWidth: layout.Width,
                frameHeight: height, opaqueBody: true);

            float headerY = y + CompletionRowTop * s;
            logFont.Draw(renderer, "▲", x + CompletionTriangleLeft * s, headerY, s, StockUiFontColors.FixedColor(ChatLogChannel.Say));
            if (renderer.HintFont is { } counterFont)
                renderer.DrawText(counterFont, layout.Counter, x + CompletionCounterLeft * s, headerY, s, CompletionCounterColor);

            for (int i = 0; i < layout.Rows.Count; i++)
            {
                float rowY = headerY + (i + 1) * StockUiLogFont.CellHeight * s;
                bool selected = i == layout.Highlight;
                // The bar's one part spreads a 16-px cell of "gauge" (an orange ramp, peak EE6118) over its width; it is drawn
                // the same way at the menu's width (a stretched part would sample on into the texture's neighbouring cells),
                // added at the part's alpha (32 of 128) as retail adds it: its peak row is the body plus (3D, 1D, 0), a quarter
                // of the texel, with the body's blue kept.
                if (selected && library.TryGetGroup(CompletionMenu, out var group) && CompletionBarImage < group.Images.Count
                    && group.Images[CompletionBarImage].Parts is [var bar, ..])
                {
                    var add = new UiColor(0x80, 0x80, 0x80, bar.ColorTopLeft.A);
                    renderer.DrawTextureRect(bar.TrimmedTextureName, bar.SourceX, bar.SourceY, bar.SourceWidth, bar.SourceHeight,
                        x + CompletionBarLeft * s, rowY, (layout.Width - CompletionBarLeft) * s, (bar.BottomLeft.Y - bar.TopLeft.Y) * s,
                        add, add, UiBlendMode.Add);
                }
                logFont.Draw(renderer, layout.Rows[i], x + CompletionTextLeft * s, rowY, s,
                    selected ? CompletionSelectedColor : StockUiFontColors.FixedColor(ChatLogChannel.Say));
            }
        }

        /// <summary>First character drawn so the caret fits in <paramref name="available"/> layout pixels.</summary>
        public static int VisibleStart(StockUiLogFont font, string text, int caret, float available)
        {
            int start = 0;
            float width = font.MeasureWidth(text.AsSpan(0, caret));
            while (start < caret && width > available) width -= font.GetAdvance(text[start++]);
            return start;
        }
    }
}

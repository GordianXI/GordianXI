// src/Gordian.App/Graphics/StockUiChatWindow.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the stock chat (Tier 2 chunk 5): a log window (frame, title over the top border, text rows) and the chat
    /// input line (<c>inline</c>) with the chat mode's tab above it. Frames are DAT menus; the text is composed by
    /// the client in the log font (<see cref="StockUiLogFont"/>).
    /// <para>
    /// Layout measured from a retail capture at 1:1 (2026-09-27, 2560 x 1440, two log windows side by side): a log
    /// window is its DAT frame ("log1".."log8": 22 px + 16 per extra line) plus a 16-px band at the top, so eight
    /// lines make a 150-px window; rows are 16 px from 18 px below the frame top, text 6 px in; the title ends 45 px
    /// from the right edge, centred on the top border, which breaks around it. The input line takes the bottom 22 px
    /// of Window 1 and the rows that no longer fit above it are not shown (the log keeps its top).
    /// </para>
    /// </summary>
    public static class StockUiChatWindow
    {
        /// <summary>Extra height over the DAT log frame (the title band), layout pixels.</summary>
        public const float TitleBand = 16;

        /// <summary>First row's top below the frame top, row pitch, and the text's side insets (layout pixels).</summary>
        public const float RowTop = 18, RowPitch = 16, TextLeft = 6, TextRight = 6, BottomPadding = 3;

        /// <summary>The title's right end (from the frame's right edge), its top (from the frame top), and the border break around it.</summary>
        public const float TitleRightInset = 45, TitleTop = -3, TitleGap = 4;

        /// <summary>
        /// The chat mode's tab (a 64 x 12 <c>fep</c> pill): the DAT's <c>insay</c>/<c>inshout</c>/<c>intell</c>/
        /// <c>inparty</c>/<c>inlink</c> menus place it at (16, 400), the input line being at (16, 410), so it sits
        /// 10 px above the line's top, overlapping its edge.
        /// </summary>
        public const float TabLeft = 0, TabTop = -10, TabHeight = 12;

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

        /// <summary>Timestamp colour: pale yellow, about (255, 255, 228), in a retail capture (2026-09-27).</summary>
        public static readonly UiColor TimestampColor = new(0x7F, 0x7F, 0x72, 0x7F);

        /// <summary>
        /// A log window's height (layout px, title band included) for a fractional line count: the frame "logN" is 22 px
        /// + 16 per line after the first, plus the 16-px band; below one line it shrinks to nothing.
        /// </summary>
        public static float WindowHeight(float lines) => lines >= 1 ? 22 + 16 * (lines - 1) + TitleBand : Math.Max(0, lines) * (22 + TitleBand);

        /// <summary>
        /// Rows that fit in a window of <paramref name="textBottom"/> layout pixels (from its top) of text area. At a larger log
        /// text size (#617) a row is <paramref name="textSize"/> times the pitch, so the same frame shows fewer, larger rows.
        /// </summary>
        public static int RowsThatFit(float textBottom, int maxRows, int textSize = 1)
        {
            int rows = (int)Math.Floor((textBottom - RowTop) / (RowPitch * Math.Max(1, textSize)));
            return Math.Clamp(rows, 0, maxRows);
        }

        /// <summary>
        /// The chat input line's height (layout px) at a log text size (#617): the <c>inline</c> strip's own height at size 1, a
        /// 16-px row taller per size above it, so the larger text and caret keep the strip's margins.
        /// </summary>
        public static float InputHeight(float frameHeight, int textSize) => frameHeight + StockUiLogFont.CellHeight * (Math.Max(1, textSize) - 1);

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
        /// </summary>
        public static void DrawLog(StockUiRenderer renderer, UiResourceLibrary library, UiMenuDefinition frame, StockUiLogFont logFont,
            UiFont? titleFallback, StockUiPlacement placement, float frameWidth, float frameHeight, int rows,
            IReadOnlyList<ChatLogLine> lines, int timestampMode, bool scrolledBack, string title, bool selected, bool dialogWaiting = false,
            LogScrollState? scroll = null, StockUiSettings? settings = null, float riseRows = 0, int textSize = 1)
        {
            float s = placement.Scale;
            // The log text size (#617): rows are t pitches tall and their glyphs t times larger, wrapped to the same width (in
            // the text's own units, the width over t). riseRows stays in frame lines (16 px), as the frame's sizing counts them.
            int t = Math.Max(1, textSize);
            float pitch = RowPitch * t, ts = s * t;
            var titles = StockUiTitleText.For(library);
            float titleWidth = string.IsNullOrEmpty(title) ? 0 : titles.Measure(title, titleFallback);
            float titleLeft = frameWidth - TitleRightInset - titleWidth;
            (float, float)? gap = titleWidth > 0 ? (titleLeft - TitleGap, frameWidth - TitleRightInset + TitleGap) : null;
            renderer.DrawMenu(frame, placement, includeButtons: false, frameWidth, opaqueBody: selected, frameHeight: frameHeight,
                topBorderGap: gap);
            if (titleWidth > 0) titles.Draw(renderer, title, placement.X + titleLeft * s, placement.Y + TitleTop * s, s, titleFallback);

            float textWidth = (frameWidth - TextLeft - TextRight) / t;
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
            float rise = Math.Clamp(riseRows * RowPitch, 0, rows * pitch);
            bool clipped = slide > 0 || rise > 0;
            if (clipped) renderer.SetClip(placement.X, placement.Y + RowTop * s, frameWidth * s, Math.Max(0, rows * pitch - rise) * s);

            float newestEnd = 0, newestY = 0;
            for (int k = 0; k < visible.Count; k++)
            {
                float row = rows - 1 - k + slide;
                if (row >= rows || row <= -1) continue;
                float x = placement.X + TextLeft * s, y = placement.Y + (RowTop + row * pitch - rise) * s;
                float end = DrawRow(renderer, library, logFont, visible[k].Line, visible[k].Row, timestampMode, x, y, ts, settings);
                if (k == 0)
                {
                    newestEnd = end;
                    newestY = y;
                }
            }
            if (clipped) renderer.ClearClip();

            // An event line waiting for Confirm carries the page-wait arrow right after its text (a retail recording,
            // 2026-09-28): the "kaipage" group's six-frame gold arrow, stepped like the target cursor.
            if (dialogWaiting && !scrolledBack && visible.Count > 0 && lines[^1].Channel == ChatLogChannel.Dialog
                && library.TryGetGroup("kaipage", out var wait) && wait.Images.Count > 0)
            {
                int step = (int)(Stopwatch.GetTimestamp() / (Stopwatch.Frequency * StockUiTargetWindow.CursorStepSeconds));
                int cycle = Math.Max(1, 2 * wait.Images.Count - 2);
                int frameIndex = step % cycle;
                if (frameIndex >= wait.Images.Count) frameIndex = cycle - frameIndex;
                renderer.DrawImage(wait.Images[frameIndex], newestEnd + WaitArrowGap * ts, newestY + WaitArrowTop * ts, ts);
            }

            if (scrolledBack && library.TryGetGroup("kaipage", out var marker) && marker.Images.Count > 0)
            {
                float bottom = RowTop + rows * pitch - rise;
                renderer.DrawImage(marker.Images[0], placement.X + (frameWidth - MoreMarkerInset) * s,
                    placement.Y + (bottom - MoreMarkerInset + 2) * s, s);
            }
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
        /// line's; auto-translate markers as their gaiji images (8 px each). Returns the pen position after the row.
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
                    x = logFont.Draw(renderer, span, x, y, s, TimestampColor);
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
                            marker.Kind == ChatLogRunKind.AutoTranslateOpen ? FallbackOpenColor : FallbackCloseColor);
                    }
                    continue;
                }
                x = logFont.Draw(renderer, span, x, y, s, piece.Run?.Color ?? lineColor);
            }
            return x;
        }

        /// <summary>The full-screen log's window (16,48, 366 x 384 authored, no title; its button 1 at (3,3) 64 x 16 is the selected tab's place).</summary>
        public const string FullLogMenu = "fulllog";

        /// <summary>
        /// The full-screen log's tab strip (retail capture 2026-10-04): the <c>fep</c> chat-mode pills (64 x 12) along the
        /// window's top edge from 5 px in, 11 px above it; the selected tab orange and whole, the others grey and 30 px
        /// apart, each covering the right of the one before (so their labels show cut: "Wind", "Part", "Assi"), and the
        /// window's top 22 px below the screen's.
        /// </summary>
        public const float FullLogTop = 22, TabStripLeft = 5, TabStripRaise = 11, TabPitch = 30, SelectedTabWidth = 64;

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
        /// <see cref="FullLogTop"/> down to the log's bottom edge at <paramref name="width"/> (Window 1's width), opaque,
        /// the tab strip over its top edge, the tab's lines from the bottom up (timestamps and colours as the log
        /// windows draw them) and a scrollbar on the right. Returns the rows shown (the page size).
        /// The rows end <paramref name="bottomRoom"/> above the bottom edge (<see cref="BottomPadding"/>, or the input line's
        /// room when it is open over the log). With the line open the frame is drawn see-through (<paramref name="seeThrough"/>),
        /// as retail draws it while you type (2026-12-03, #780).
        /// </summary>
        public static int DrawFullLog(StockUiRenderer renderer, UiResourceLibrary library, StockUiLogFont logFont, StockUiChat chat,
            float x, float bottom, float width, float scale, int timestampMode, StockUiSettings? settings, float bottomRoom = BottomPadding,
            bool seeThrough = false, int textSize = 1)
        {
            int t = Math.Max(1, textSize);
            if (!library.TryGetMenu(FullLogMenu, out var frame)) return 0;
            float s = scale;
            float top = FullLogTop * s;
            float height = Math.Max(RowTop + RowPitch, (bottom - top) / s);
            var placement = new StockUiPlacement(x, top, s, false);
            renderer.DrawMenu(frame, placement, includeButtons: false, width, opaqueBody: !seeThrough, frameHeight: height);

            if (library.TryGetGroup("fep", out var fep))
            {
                float tx = x + TabStripLeft * s, ty = top - TabStripRaise * s;
                foreach (var tab in Enum.GetValues<StockUiLogTab>())
                {
                    bool selected = tab == chat.FullLogTab;
                    var (grey, orange) = TabImages(tab);
                    int image = selected ? orange : grey;
                    if (image < fep.Images.Count) renderer.DrawImage(fep.Images[image], tx, ty, s);
                    tx += (selected ? SelectedTabWidth : TabPitch) * s;
                }
            }

            // At a larger log text size (#617) the rows are t pitches tall, so a page holds fewer of them.
            float pitch = RowPitch * t;
            int rows = Math.Max(1, (int)Math.Floor((height - RowTop - bottomRoom) / pitch));
            float textWidth = (width - TextLeft - TextRight - ScrollbarRoom) / t;
            int total = chat.Log.CopyTab(chat.FullLogTab, chat.FullLogScroll, rows, FullLogLines);
            var visible = new List<(ChatLogRow Row, ChatLogLine Line)>(rows);
            for (int i = FullLogLines.Count - 1; i >= 0 && visible.Count < rows; i--)
            {
                var wrapped = StockUiChatLog.GetWrappedRows(FullLogLines[i], logFont.GetAdvance, textWidth, timestampMode);
                for (int r = wrapped.Count - 1; r >= 0 && visible.Count < rows; r--) visible.Add((wrapped[r], FullLogLines[i]));
            }
            for (int k = 0; k < visible.Count; k++)
            {
                float rx = x + TextLeft * s, ry = top + (RowTop + (rows - 1 - k) * pitch) * s;
                DrawRow(renderer, library, logFont, visible[k].Line, visible[k].Row, timestampMode, rx, ry, s * t, settings);
            }

            // The scrollbar (retail: a pale pink thumb at the right edge): the track over the text area, the thumb as
            // long as the rows' share of the tab's lines, at the scroll position.
            if (total > 0)
            {
                float trackX = x + (width - ScrollbarInset) * s, trackY = top + RowTop * s, trackH = rows * pitch * s;
                renderer.DrawTextureRect(CaretTexture, 30, 3, 1, 1, trackX, trackY, ScrollbarWidth * s, trackH, ScrollTrackTint);
                float share = Math.Min(1f, rows / (float)total);
                float thumbH = Math.Max(4 * s, trackH * share);
                float back = Math.Clamp(chat.FullLogScroll / (float)total, 0f, 1f);
                // At the newest lines the thumb sits at the bottom; scrolled back it rises by the share scrolled.
                float thumbY = Math.Clamp(trackY + (trackH - thumbH) - trackH * back, trackY, trackY + trackH - thumbH);
                renderer.DrawTextureRect(CaretTexture, 30, 12, 1, 1, trackX, thumbY, ScrollbarWidth * s, thumbH, ScrollThumbTint);
            }
            return rows;
        }

        private const float ScrollbarWidth = 6, ScrollbarInset = 4, ScrollbarRoom = 8;
        private static readonly UiColor ScrollTrackTint = new(0x80, 0x80, 0x80, 0x30);
        private static readonly UiColor ScrollThumbTint = new(0x93, 0x6E, 0x73, 0x80);

        /// <summary>
        /// Draws the chat input line: the <c>inline</c> strip opaque (as menus are) and stretched to
        /// <paramref name="frameWidth"/>, the chat mode's tab on its top edge (while the line is not a slash
        /// command), the text in the log font (scrolled left so the caret stays in view) and a blinking caret. At a larger
        /// log text size (#617) the strip is taller (<see cref="InputHeight"/>) and the text, caret and completion list larger.
        /// </summary>
        public static void DrawInput(StockUiRenderer renderer, UiResourceLibrary library, StockUiLogFont logFont, UiMenuDefinition inline,
            StockUiPlacement placement, float frameWidth, StockUiChatInput input, long timestamp, int textSize = 1)
        {
            float s = placement.Scale;
            int t = Math.Max(1, textSize);
            float ts = s * t;
            float stripHeight = InputHeight(inline.Frame.Height, t);
            renderer.DrawMenu(inline, placement, includeButtons: false, frameWidth, opaqueBody: true, frameHeight: t > 1 ? stripHeight : null);

            var rich = input.RichText;
            string text = rich.Display;
            if (!text.StartsWith('/') && library.TryGetGroup("fep", out var fep) && (int)input.Mode < fep.Images.Count)
            {
                renderer.DrawImage(fep.Images[(int)input.Mode], placement.X + TabLeft * s, placement.Y + TabTop * s, s);
            }

            int plainCaret = input.Caret;
            int caret = plainCaret;
            foreach (var phrase in rich.Phrases)
            {
                if (phrase.Start <= plainCaret) caret++;
                if (phrase.Start + phrase.Length <= plainCaret) caret++;
            }
            caret = Math.Clamp(caret, 0, text.Length);
            float available = (frameWidth - TextLeft - TextRight) / t;
            int start = VisibleStart(logFont, text, caret, available);
            int end = start;
            float width = 0;
            while (end < text.Length && width + logFont.GetAdvance(text[end]) <= available) width += logFont.GetAdvance(text[end++]);

            float textX = placement.X + TextLeft * s;
            float rowY = placement.Y + (stripHeight - StockUiLogFont.CellHeight * t) * 0.5f * s;
            logFont.Draw(renderer, text.AsSpan(start, end - start), textX, rowY, ts, StockUiFontColors.FixedColor(ChatLogChannel.Say));

            int markers = 0;
            foreach (var phrase in rich.Phrases)
            {
                int from = Math.Max(start, phrase.Start + markers);
                int to = Math.Min(end, phrase.Start + markers + phrase.Length + 2);
                if (to > from) logFont.Draw(renderer, text.AsSpan(from, to - from),
                    textX + logFont.MeasureWidth(text.AsSpan(start, from - start)) * ts, rowY, ts, new UiColor(100, 255, 150, 255));
                markers += 2;
            }
            var lines = CompletionLines(input.Completion);
            if (lines.Count > 0)
            {
                float height = lines.Count * StockUiLogFont.CellHeight * t + 12;
                float top = Math.Max(0, placement.Y - height * s);
                renderer.DrawMenu(inline, new StockUiPlacement(placement.X, top, s, false), includeButtons: false,
                    frameWidth: frameWidth, frameHeight: height, opaqueBody: true);
                for (int i = 0; i < lines.Count; i++)
                {
                    string label = lines[i];
                    int count = 0; float lineWidth = 0;
                    while (count < label.Length && lineWidth + logFont.GetAdvance(label[count]) <= available)
                        lineWidth += logFont.GetAdvance(label[count++]);
                    logFont.Draw(renderer, label.AsSpan(0, count), textX, top + (6 + i * StockUiLogFont.CellHeight * t) * s,
                        ts, StockUiFontColors.FixedColor(ChatLogChannel.Say));
                }
            }

            // Blink at 0.5 s on, 0.5 s off.
            if (Stopwatch.GetElapsedTime(0, timestamp).TotalMilliseconds % 1000 < 500)
            {
                float caretX = textX + (logFont.MeasureWidth(text.AsSpan(start, caret - start)) + 1) * ts;
                float caretY = rowY + (StockUiLogFont.CellHeight - CaretHeight) * 0.5f * ts;
                renderer.DrawTextureRect(CaretTexture, CaretSourceX, CaretSourceY, 1, 1, caretX, caretY, Math.Max(1, ts), CaretHeight * ts, Neutral);
            }
        }

        /// <summary>Bounded menu rows; Tab/Shift+Tab and Up/Down cycle, Enter selects, Escape dismisses.</summary>
        public static IReadOnlyList<string> CompletionLines(StockUiChatInput.CompletionView view)
        {
            if (!view.IsOpen) return Array.Empty<string>();
            var lines = new List<string> { "Auto-translate (EN fixed phrases) - Enter select / Esc close" };
            if (view.Rows.Count == 0) { lines.Add(view.Notice ?? "No matching phrases"); return lines; }
            if (view.Notice != null) lines[0] = view.Notice;
            int first = view.Selected / 8 * 8;
            for (int i = first; i < Math.Min(first + 8, view.Rows.Count); i++)
                lines.Add((i == view.Selected ? "> " : "  ") + (view.Rows[i].Key == 0 ? "[" + view.Rows[i].Label + "]" : view.Rows[i].Label));
            return lines;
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

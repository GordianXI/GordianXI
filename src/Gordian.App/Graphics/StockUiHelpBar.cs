// src/Gordian.App/Graphics/StockUiHelpBar.cs
using System;
using System.Diagnostics;
using System.Globalization;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The help bar at the top of the screen, one layout for every window that has one (#418; until then the Items, check and
    /// Magic / Key Items windows each drew their own copy): the title in <c>titlewin</c> (16,16) and the help line in
    /// <c>helpwind</c> (130,16) stretched to 16 px short of the screen's right edge, both in the log font centred on the box's
    /// height, the help line 8 px in (retail captures 2026-10-11/12 of the Items, Magic and check windows) and the title 4 px
    /// in (<see cref="TitleTextX"/>, #948). An item list's title
    /// carries the "23/30" fraction after it in the small font, the "/" at x 88 and y 12 (retail raises the used count above
    /// the "/"; the maintainer asked for it inline after rounds 2 and 3, 2026-10-12).
    /// <para>
    /// The bar goes either at the DAT's places on the screen (<see cref="DrawOnScreen"/>) or at those places relative to a
    /// window that was moved (<see cref="DrawBeside"/>), so it follows the window as the authored layout has it.
    /// </para>
    /// <para>
    /// It has one size wherever it shows (#621 round 2): the global scale times its own (<see cref="StockUiWindowIds.HelpBar"/>,
    /// <see cref="StockUiRenderer.OwnWindowScale"/>), not the scale of the window it belongs to. Beside a moved window it keeps
    /// its bottom-left corner where the authored layout puts it, so a larger bar grows up and right, away from the window.
    /// </para>
    /// </summary>
    public static class StockUiHelpBar
    {
        private const float TextX = 8, HelpRightMargin = 16, FractionSlashX = 88, FractionY = 12;

        /// <summary>
        /// The title's inset from either side of <c>titlewin</c> (layout px). Retail on local LSB (1:1 captures of 2026-12-08 and
        /// 2026-12-10, Bastok Markets, #948) starts "Bid", "Price Set" and "Price History" with their first ink 5 px into the
        /// 112-px box (the log font's capitals start a pixel right of the pen) and fits "Price History" (103 px in the log font)
        /// with its last ink 10 px before the box's right edge. With the help line's 8 px on both sides (96 px of room) that
        /// title scrolled as "History  Pr".
        /// </summary>
        private const float TitleTextX = 4;

        /// <summary>A scrolling title's speed (layout px a second) and the gap before it comes round again (about three spaces).</summary>
        private const float MarqueeSpeed = 22, MarqueeGap = 24;

        /// <summary>
        /// A help line too long for its box (#313, <c>Long_Help.png</c> and the maintainer's description): it waits at its start,
        /// scrolls left until its end shows, waits there, then jumps back to the start. PROVISIONAL: the speed and the pauses
        /// are not measured (no video yet).
        /// </summary>
        private const float HelpScrollSpeed = 30, HelpScrollPause = 1.5f;

        /// <summary>
        /// How long the bar stays up, empty, after the last help bar went away (#1127). Retail on local LSB (2026-12-12, Southern
        /// San d'Oria, 1920 x 1080 at UI 1:1): Escape on the main menu left the title and help boxes empty for 3.16 s on both of
        /// two recordings, from the menu starting to close to the bar's last frame, then took them down in one frame; letting go
        /// of Ctrl after the macro palette's bar left it up about as long. With no help bar since login, and for the chat line or
        /// a target picked with F8, retail drew no bar.
        /// </summary>
        public const double LingerSeconds = 3.16;

        /// <summary>Whether the bar still shows empty <paramref name="secondsSinceLastBar"/> after the last help bar (NaN: none yet).</summary>
        internal static bool Lingers(double secondsSinceLastBar) => secondsSinceLastBar >= 0 && secondsSinceLastBar < LingerSeconds;

        /// <summary>The width (layout px) a title fits in without scrolling, in a title box <paramref name="boxWidth"/> wide.</summary>
        internal static float TitleRoom(float boxWidth) => boxWidth - 2 * TitleTextX;

        /// <summary>
        /// How far (layout px) a help line <paramref name="overflow"/> px wider than its box has scrolled left at
        /// <paramref name="seconds"/>: 0 during the first pause, <paramref name="overflow"/> during the last, then round again.
        /// </summary>
        internal static float HelpScrollOffset(float overflow, double seconds)
        {
            if (overflow <= 0) return 0;
            double scroll = overflow / HelpScrollSpeed;
            double t = seconds % (scroll + 2 * HelpScrollPause);
            if (t < HelpScrollPause) return 0;
            if (t < HelpScrollPause + scroll) return (float)((t - HelpScrollPause) * HelpScrollSpeed);
            return overflow;
        }

        /// <summary>
        /// The help bar's authored top and bottom edges (layout px, the title and help boxes together), or null when the UI DAT
        /// lacks both.
        /// </summary>
        public static (float Top, float Bottom)? AuthoredEdges(UiResourceLibrary library)
        {
            float top = float.MaxValue, bottom = float.MinValue;
            foreach (string name in new[] { StockUiCheck.TitleMenu, StockUiCheck.HelpMenu })
            {
                if (!library.TryGetMenu(name, out var menu)) continue;
                top = Math.Min(top, menu.Frame.Y);
                bottom = Math.Max(bottom, menu.Frame.Y + menu.Frame.Height);
            }
            return top <= bottom ? (top, bottom) : null;
        }

        /// <summary>The help bar's bottom edge (screen px) at its authored places at <paramref name="scale"/>, or null when the UI DAT lacks it.</summary>
        public static float? OnScreenBottom(UiResourceLibrary library, float scale, uint width, uint height)
        {
            float? bottom = null;
            foreach (string name in new[] { StockUiCheck.TitleMenu, StockUiCheck.HelpMenu })
            {
                if (!library.TryGetMenu(name, out var menu)) continue;
                var f = menu.Frame;
                float b = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height).Bottom(f.Height);
                bottom = bottom is { } other ? Math.Max(other, b) : b;
            }
            return bottom;
        }

        /// <summary>
        /// The help bar at its authored places on a screen <paramref name="width"/> x <paramref name="height"/> px, at its own size
        /// (<see cref="StockUiRenderer.ScaleOf"/>; <paramref name="scale"/> without one).
        /// </summary>
        public static void DrawOnScreen(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            string? title, string? text, float scale, uint width, uint height, int? numerator = null, int? denominator = null)
        {
            scale = renderer.ScaleOf(StockUiWindowIds.HelpBar, scale);
            StockUiPlacement? titleAt = null, helpAt = null;
            // No title (the Status window, whose stats side stands where the title box would): the help line alone.
            if (title != null && library.TryGetMenu(StockUiCheck.TitleMenu, out var titleWindow))
            {
                var f = titleWindow.Frame;
                titleAt = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height);
            }
            if (library.TryGetMenu(StockUiCheck.HelpMenu, out var help))
            {
                var f = help.Frame;
                helpAt = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height);
            }
            Draw(renderer, library, font, logFont, title, text, titleAt, helpAt, width, numerator, denominator, UiAnchor.TopLeft);
        }

        /// <summary>
        /// The help bar at its authored places relative to a window drawn at <paramref name="placement"/> whose authored frame is
        /// <paramref name="frame"/> (<see cref="StockUiWindowPlacement.Beside(StockUiPlacement, UiMenuFrame, UiMenuFrame)"/>);
        /// the help line stretches to the screen's right edge when the screen is known.
        /// </summary>
        public static void DrawBeside(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            string title, string? text, StockUiPlacement placement, UiMenuFrame frame, StockUiScreen screen, int? numerator = null, int? denominator = null)
        {
            StockUiPlacement? titleAt = library.TryGetMenu(StockUiCheck.TitleMenu, out var titleWindow)
                ? StockUiWindowPlacement.Beside(placement, frame, titleWindow.Frame) : null;
            StockUiPlacement? helpAt = library.TryGetMenu(StockUiCheck.HelpMenu, out var help)
                ? StockUiWindowPlacement.Beside(placement, frame, help.Frame) : null;
            float ps = placement.Scale, hs = renderer.ScaleOf(StockUiWindowIds.HelpBar, ps);
            if (Math.Abs(hs - ps) > 0.001f && (titleAt ?? helpAt) is { } first)
            {
                // A window at its own place (moved down under the help bar, StockUiWindowPlacement.BelowHelpBar) has its help bar
                // at the bar's own place on the screen, at the bar's own size.
                var firstFrame = titleAt != null ? titleWindow!.Frame : help!.Frame;
                if (screen.Width > 0 && screen.Height > 0)
                {
                    var authored = StockUiLayout.Place(firstFrame.Anchor, firstFrame.X, firstFrame.Y, firstFrame.Width, firstFrame.Height, ps, screen.Width, screen.Height);
                    float push = StockUiWindowPlacement.HelpBarPush(renderer, frame, ps);
                    if (Math.Abs(first.X - authored.X) < 0.5f && Math.Abs(first.Y - authored.Y - push) < 0.5f)
                    {
                        DrawOnScreen(renderer, library, font, logFont, title, text, ps, (uint)screen.Width, (uint)screen.Height, numerator, denominator);
                        return;
                    }
                }
                // Beside a moved window: the bar's bottom-left corner stays where the authored layout puts it, the bar at its own size.
                float left = first.X, bottom = float.MinValue;
                if (titleAt is { } t0) bottom = Math.Max(bottom, t0.Y + titleWindow!.Frame.Height * ps);
                if (helpAt is { } h0) bottom = Math.Max(bottom, h0.Y + help!.Frame.Height * ps);
                float ratio = hs / ps;
                StockUiPlacement Rescale(StockUiPlacement at) => new(left + (at.X - left) * ratio, bottom - (bottom - at.Y) * ratio, hs, false);
                if (titleAt is { } t1) titleAt = Rescale(t1);
                if (helpAt is { } h1) helpAt = Rescale(h1);
            }
            Draw(renderer, library, font, logFont, title, text, titleAt, helpAt, screen.Width > 0 ? screen.Width : null, numerator, denominator, UiAnchor.BottomLeft);
        }

        private static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            string? title, string? text, StockUiPlacement? titleAt, StockUiPlacement? helpAt, float? screenWidth, int? numerator, int? denominator,
            UiAnchor fixedCorner)
        {
            renderer.HelpBarsDrawn++;
            ReportResizable(renderer, library, title != null ? titleAt : null, helpAt, fixedCorner);
            if (titleAt is { } t && title != null && library.TryGetMenu(StockUiCheck.TitleMenu, out var titleWindow))
            {
                float s = t.Scale;
                // The help bar keeps the DAT's translucent fade (the maintainer's retail check, #454 round A2).
                renderer.DrawMenu(titleWindow, t, includeButtons: false);
                float titleY = t.Y + (titleWindow.Frame.Height - StockUiLogFont.CellHeight) * 0.5f * s;
                float room = TitleRoom(titleWindow.Frame.Width);
                float titleWidth = StockUiTextBoxes.MeasureLine(font, logFont, title);
                if (titleWidth <= room)
                {
                    StockUiTextBoxes.DrawLine(renderer, font, logFont, title, t.X + TitleTextX * s, titleY, s);
                }
                else
                {
                    // A title too long for the box scrolls left through it, wrapping round after a gap (retail video of
                    // "Communication", #490 round 1: about 4.5 s a turn). PROVISIONAL: the speed and gap are read off that video.
                    // Round 2 found it jittery: the clock is now read in double (a float of the seconds since boot steps by
                    // hundredths) and the glyphs are placed at sub-pixel positions instead of snapping one by one.
                    float period = titleWidth + MarqueeGap;
                    double seconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    float offset = (float)(seconds * MarqueeSpeed % period);
                    renderer.SetClip(t.X + TitleTextX * s, t.Y, room * s, titleWindow.Frame.Height * s);
                    for (int copy = 0; copy < 2; copy++)
                    {
                        float x = t.X + (TitleTextX - offset + copy * period) * s;
                        if (logFont != null) logFont.Draw(renderer, title, x, titleY, s, StockUiMenuWindow.White, snap: false);
                        else StockUiTextBoxes.DrawLine(renderer, font, logFont, title, x, titleY, s);
                    }
                    renderer.ClearClip();
                }
                if (numerator is { } used && denominator is { } total)
                {
                    float ts = s * StockUiPartyWindow.TextScale;
                    string usedText = used.ToString(CultureInfo.InvariantCulture);
                    renderer.DrawText(font, usedText + "/" + total.ToString(CultureInfo.InvariantCulture),
                        t.X + FractionSlashX * s - font.MeasureWidth(usedText) * ts, t.Y + FractionY * s, ts);
                }
            }
            if (helpAt is { } h && library.TryGetMenu(StockUiCheck.HelpMenu, out var help))
            {
                float s = h.Scale;
                var f = help.Frame;
                float? width = screenWidth is { } sw ? Math.Max(f.Width, (sw - h.X) / s - HelpRightMargin) : null;
                renderer.DrawMenu(help, h, includeButtons: false, frameWidth: width);
                if (!string.IsNullOrEmpty(text))
                {
                    // One line: retail never wraps the help (Long_Help.png); a line longer than the box scrolls (#313).
                    string line = text.Replace("\n", " ");
                    float y = h.Y + (f.Height - StockUiLogFont.CellHeight) * 0.5f * s;
                    float room = (width ?? f.Width) - 2 * TextX;
                    float overflow = StockUiTextBoxes.MeasureLine(font, logFont, line) - room;
                    if (overflow <= 0)
                    {
                        StockUiTextBoxes.DrawLine(renderer, font, logFont, line, h.X + TextX * s, y, s);
                    }
                    else
                    {
                        double seconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                        float x = h.X + (TextX - HelpScrollOffset(overflow, seconds)) * s;
                        renderer.SetClip(h.X + TextX * s, h.Y, room * s, f.Height * s);
                        if (logFont != null) logFont.Draw(renderer, line, x, y, s, StockUiMenuWindow.White, snap: false);
                        else StockUiTextBoxes.DrawLine(renderer, font, logFont, line, x, y, s);
                        renderer.ClearClip();
                    }
                }
            }
        }

        /// <summary>
        /// The help bar's extent for its resize handle in the unlocked UI (#621 round 2): the title box and the help box at its
        /// authored width (not stretched to the screen's edge, so the handle stays within reach and the bar can grow).
        /// </summary>
        private static void ReportResizable(StockUiRenderer renderer, UiResourceLibrary library, StockUiPlacement? titleAt, StockUiPlacement? helpAt,
            UiAnchor fixedCorner)
        {
            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            UiMenuFrame? frame = null;
            StockUiPlacement origin = default;
            void Add(StockUiPlacement? at, string name)
            {
                if (at is not { } a || !library.TryGetMenu(name, out var menu)) return;
                var f = menu.Frame;
                if (frame == null)
                {
                    frame = f;
                    origin = a;
                }
                left = Math.Min(left, a.X);
                top = Math.Min(top, a.Y);
                right = Math.Max(right, a.X + f.Width * a.Scale);
                bottom = Math.Max(bottom, a.Y + f.Height * a.Scale);
            }
            Add(titleAt, StockUiCheck.TitleMenu);
            Add(helpAt, StockUiCheck.HelpMenu);
            if (frame == null) return;
            renderer.ReportResizable(StockUiWindowIds.HelpBar, frame, origin with { X = left, Y = top }, right - left, bottom - top, fixedCorner);
        }
    }
}

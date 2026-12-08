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
    /// <c>helpwind</c> (130,16) stretched to 16 px short of the screen's right edge, both in the log font 8 px in and centred
    /// on the box's height (retail captures 2026-10-11/12 of the Items, Magic and check windows). An item list's title
    /// carries the "23/30" fraction after it in the small font, the "/" at x 88 and y 12 (retail raises the used count above
    /// the "/"; the maintainer asked for it inline after rounds 2 and 3, 2026-10-12).
    /// <para>
    /// The bar goes either at the DAT's places on the screen (<see cref="DrawOnScreen"/>) or at those places relative to a
    /// window that was moved (<see cref="DrawBeside"/>), so it follows the window as the authored layout has it.
    /// </para>
    /// </summary>
    public static class StockUiHelpBar
    {
        private const float TextX = 8, HelpRightMargin = 16, FractionSlashX = 88, FractionY = 12;

        /// <summary>A scrolling title's speed (layout px a second) and the gap before it comes round again (about three spaces).</summary>
        private const float MarqueeSpeed = 22, MarqueeGap = 24;

        /// <summary>
        /// A help line too long for its box (#313, <c>Long_Help.png</c> and the maintainer's description): it waits at its start,
        /// scrolls left until its end shows, waits there, then jumps back to the start. PROVISIONAL: the speed and the pauses
        /// are not measured (no video yet).
        /// </summary>
        private const float HelpScrollSpeed = 30, HelpScrollPause = 1.5f;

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
        /// A help bar box's height (layout px) at a log text size (#617): the frame's at size 1, one 16-px row taller per size
        /// above it, so the larger text keeps the frame's margins.
        /// </summary>
        public static float BoxHeight(float frameHeight, int textSize) => frameHeight + StockUiLogFont.CellHeight * (Math.Max(1, textSize) - 1);

        /// <summary>The help bar at its authored places on a screen <paramref name="width"/> x <paramref name="height"/> px.</summary>
        public static void DrawOnScreen(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            string? title, string? text, float scale, uint width, uint height, int? numerator = null, int? denominator = null)
        {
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
            Draw(renderer, library, font, logFont, title, text, titleAt, helpAt, width, numerator, denominator);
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
            Draw(renderer, library, font, logFont, title, text, titleAt, helpAt, screen.Width > 0 ? screen.Width : null, numerator, denominator);
        }

        private static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            string? title, string? text, StockUiPlacement? titleAt, StockUiPlacement? helpAt, float? screenWidth, int? numerator, int? denominator)
        {
            renderer.HelpBarsDrawn++;
            int size = renderer.LogTextSize;
            if (titleAt is { } t && title != null && library.TryGetMenu(StockUiCheck.TitleMenu, out var titleWindow))
            {
                float s = t.Scale;
                // The help bar keeps the DAT's translucent fade (the maintainer's retail check, #454 round A2). At a larger log
                // text size (#617) the box is that many rows taller and the text that much larger.
                float boxHeight = BoxHeight(titleWindow.Frame.Height, size);
                renderer.DrawMenu(titleWindow, t, includeButtons: false, frameHeight: size > 1 ? boxHeight : null);
                float titleY = t.Y + (boxHeight - StockUiLogFont.CellHeight * size) * 0.5f * s;
                float room = (titleWindow.Frame.Width - 2 * TextX) / size;
                float titleWidth = StockUiTextBoxes.MeasureLine(font, logFont, title);
                float ts = s * size;
                if (titleWidth <= room)
                {
                    StockUiTextBoxes.DrawLine(renderer, font, logFont, title, t.X + TextX * s, titleY, ts);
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
                    renderer.SetClip(t.X + TextX * s, t.Y, room * ts, boxHeight * s);
                    for (int copy = 0; copy < 2; copy++)
                    {
                        float x = t.X + TextX * s + (copy * period - offset) * ts;
                        if (logFont != null) logFont.Draw(renderer, title, x, titleY, ts, StockUiMenuWindow.White, snap: false);
                        else StockUiTextBoxes.DrawLine(renderer, font, logFont, title, x, titleY, ts);
                    }
                    renderer.ClearClip();
                }
                if (numerator is { } used && denominator is { } total)
                {
                    float fs = s * StockUiPartyWindow.TextScale;
                    string usedText = used.ToString(CultureInfo.InvariantCulture);
                    renderer.DrawText(font, usedText + "/" + total.ToString(CultureInfo.InvariantCulture),
                        t.X + FractionSlashX * s - font.MeasureWidth(usedText) * fs, t.Y + FractionY * s, fs);
                }
            }
            if (helpAt is { } h && library.TryGetMenu(StockUiCheck.HelpMenu, out var help))
            {
                float s = h.Scale;
                var f = help.Frame;
                float? width = screenWidth is { } sw ? Math.Max(f.Width, (sw - h.X) / s - HelpRightMargin) : null;
                float boxHeight = BoxHeight(f.Height, size);
                renderer.DrawMenu(help, h, includeButtons: false, frameWidth: width, frameHeight: size > 1 ? boxHeight : null);
                if (!string.IsNullOrEmpty(text))
                {
                    // One line: retail never wraps the help (Long_Help.png); a line longer than the box scrolls (#313). The room
                    // and the scroll are in the text's own units (layout px at text size 1, #617).
                    string line = text.Replace("\n", " ");
                    float ts = s * size;
                    float y = h.Y + (boxHeight - StockUiLogFont.CellHeight * size) * 0.5f * s;
                    float room = ((width ?? f.Width) - 2 * TextX) / size;
                    float overflow = StockUiTextBoxes.MeasureLine(font, logFont, line) - room;
                    if (overflow <= 0)
                    {
                        StockUiTextBoxes.DrawLine(renderer, font, logFont, line, h.X + TextX * s, y, ts);
                    }
                    else
                    {
                        double seconds = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                        float x = h.X + TextX * s - HelpScrollOffset(overflow, seconds) * ts;
                        renderer.SetClip(h.X + TextX * s, h.Y, room * ts, boxHeight * s);
                        if (logFont != null) logFont.Draw(renderer, line, x, y, ts, StockUiMenuWindow.White, snap: false);
                        else StockUiTextBoxes.DrawLine(renderer, font, logFont, line, x, y, ts);
                        renderer.ClearClip();
                    }
                }
            }
        }
    }
}

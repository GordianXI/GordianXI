// src/Gordian.App/Graphics/StockUiEventTimerWindow.cs
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the event timer window (<see cref="StockUiEventTimer"/>, #1035): the <c>eventtim</c> frame without its button
    /// (the DAT's gauge strip and digit, which retail does not draw for an event timer) and the time left in the menu font at
    /// the party rows' 7/8 scale, a light grey, centred across the window (retail on local LSB, 2026-12-10, the Rune Fencer
    /// quiz at UI 1:1: "0:04" 26 px wide and 8 px tall, its ink 10 px below the window's top edge, peaking at (213, 212, 221)).
    /// Retail opens and closes it with the windows' grow animation, which GordianXI does not draw for any window.
    /// </summary>
    public static class StockUiEventTimerWindow
    {
        /// <summary>
        /// The window's top (layout px from the screen's top): retail draws it at (16, 46) at UI 1:1, under the help bar's place
        /// (the Rune Fencer quiz, local LSB 2026-12-10, #1035: its top edge's light line at y 47 of 1080), where the DAT authors
        /// y 94.
        /// </summary>
        public const float Top = 46;

        /// <summary>The text's top (layout px below the window's top) that puts its ink where retail's is.</summary>
        private const float TextTop = 11;

        /// <summary>The text's colour, (213, 212, 221) at the 0x80 half scale.</summary>
        internal static readonly UiColor TextTint = new(0x6A, 0x6A, 0x6E, 0x80);

        /// <summary>Draws the timer window at <paramref name="at"/> with <paramref name="frames"/> left (60 a second).</summary>
        public static void Draw(StockUiRenderer renderer, UiFont font, UiMenuDefinition window, StockUiPlacement at, int frames)
        {
            float s = at.Scale;
            var frame = window.Frame;
            renderer.DrawMenu(window, at, includeButtons: false, opaqueBody: true);
            string text = StockUiEventTimer.Text(frames);
            float ts = s * StockUiPartyWindow.TextScale;
            float x = at.X + frame.Width * 0.5f * s - font.MeasureWidth(text) * 0.5f * ts;
            renderer.DrawText(font, text, x, at.Y + TextTop * s, ts, TextTint);
        }
    }
}

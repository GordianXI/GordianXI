// src/Gordian.App/Graphics/StockUiVitalsWindow.cs
using System;
using System.Globalization;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The player's own HP / MP / TP block that retail draws at the top left, under the help bar, while engaged (#391; the
    /// maintainer's capture of 2026-10-13 described in the issue): the menu DAT's <c>gaugewin</c> frame (16,48, 128 x 44, the
    /// "about 125 px" block) with three rows, each a bold italic label, a gauge and the value right-aligned. The macro palette
    /// moves right by <see cref="StockUiMacroWindow.CombatShift"/> to make room.
    /// <para>
    /// The labels are the <c>font</c> texture glyphs the Status window's frame (<c>statuswi</c>, <c>windowps</c> #8) bakes in for
    /// its HP / MP / TP rows (9 x 11 cells H (31,39), M (80,39), T (31,52), P (113,39)), white as the capture shows. The gauges
    /// are the party window's strips (HP and MP tints as there, the capture's pink and pale green); the TP gauge fills in
    /// layers of 1,000 TP (#711, <see cref="TpGaugeAt"/>). <b>Provisional:</b> the capture is not in the repository, so the
    /// rows' placement inside the frame (label at x 6, gauge at x 26, value ending at x 122, rows 14 px apart from y 2) is
    /// an estimate; the row of three small round icons under the block is not drawn.
    /// </para>
    /// </summary>
    public static class StockUiVitalsWindow
    {
        public const string MenuName = "gaugewin";

        /// <summary>The TP the gauge counts as one full bar: it fills once per 1,000 TP and refills in the next layer's colour (#711).</summary>
        public const int TpPerLayer = 1000;

        // TP gauge tints (half scale), measured at the strip's brightest row in the retail capture of 2026-11-30 (#711: the
        // retail client under Ashita on LSB, West Ronfaure, engaged, TP set from 0 to 3000) and halved, red also divided by
        // the strip's 0.87 red at that row (a 0x3A red tint, 116 doubled, drew as 101); channels that read
        // 255 are taken as full.

        /// <summary>The first layer, 0-999 TP: blue (116, 184, 250).</summary>
        public static readonly UiColor TpBlue = new(0x43, 0x5C, 0x7D, 0x80);

        /// <summary>The second layer's fill, 1000-1999 TP: cyan (113, 253, 255).</summary>
        public static readonly UiColor TpCyan = new(0x41, 0x7F, 0x80, 0x80);

        /// <summary>The second layer under the third (2000-2999 TP), and where the cyan fill dims to: teal (117, 225, 212).</summary>
        public static readonly UiColor TpTeal = new(0x43, 0x71, 0x6A, 0x80);

        /// <summary>The third layer's fill, 2000-2999 TP: pale cyan (154, 255, 255).</summary>
        public static readonly UiColor TpPale = new(0x58, 0x80, 0x80, 0x80);

        /// <summary>The bar at 3000 TP, and where the pale fill dims to: lavender (157, 182, 255).</summary>
        public static readonly UiColor TpLavender = new(0x5A, 0x5B, 0x80, 0x80);

        /// <summary>
        /// At this much TP a weapon skill can be used and the TP gauge pulses: each layer eases from its colour to a dimmer
        /// one and back (<see cref="TpLayers"/>).
        /// </summary>
        public const int WeaponSkillTp = 1000;

        /// <remarks>
        /// A smooth cosine ease, 1.25 cycles a second. Retail flickers much faster (a dip about every 0.135 s, 4 frames at its
        /// 30 fps, in the #711 capture); #711 kept this slower pulse on purpose, as the maintainer set it in the #391 rounds,
        /// well under the 3 flashes a second photosensitivity guidance such as WCAG 2.3.1 allows.
        /// </remarks>
        public const double TpFlashPeriod = 0.8;

        /// <summary>
        /// The TP gauge's layers by <c>tp / 1000</c>: the fill's colour and the colour it dims to, and the colour of the part
        /// not yet filled (the full layer under it), which dims to the empty colour. The 0-999 layer is steady; the 3000 bar is
        /// always full, so its rest is never drawn.
        /// </summary>
        private static readonly (UiColor Fill, UiColor FillDim, UiColor Under)[] TpLayers =
        {
            (TpBlue, TpBlue, StockUiPartyWindow.EmptyGaugeColor),
            (TpCyan, TpTeal, TpBlue),
            (TpPale, TpLavender, TpTeal),
            (TpLavender, StockUiPartyWindow.EmptyGaugeColor, StockUiPartyWindow.EmptyGaugeColor),
        };

        /// <summary>What the TP gauge shows: the filled share (0-100), its colour, and the colour of the rest of the strip.</summary>
        public readonly record struct TpGauge(int Percent, UiColor Fill, UiColor Rest);

        /// <summary>
        /// The TP gauge at <paramref name="tp"/> and <paramref name="seconds"/> (#711, the retail capture of 2026-11-30): the
        /// bar fills once per 1,000 TP, then fills again from empty in the next layer's colour over the full layer below it.
        /// At exactly 1000, 2000 or 3000 the bar is full in the new layer's colour, so 1000 shows a full cyan bar and 1001 a
        /// blue one. (Retail also showed 2001 as a full pale bar but 2002 as an empty one, an off-by-one not copied here.)
        /// From <see cref="WeaponSkillTp"/> both parts pulse together.
        /// </summary>
        public static TpGauge TpGaugeAt(int tp, double seconds)
        {
            tp = Math.Max(tp, 0);
            int layer = Math.Min(tp / TpPerLayer, TpLayers.Length - 1);
            int into = tp - layer * TpPerLayer;
            bool full = layer == TpLayers.Length - 1 || (layer > 0 && into == 0);
            int percent = full ? 100 : Percent(into, TpPerLayer);
            var (fill, fillDim, under) = TpLayers[layer];
            if (tp < WeaponSkillTp) return new TpGauge(percent, fill, under);

            float t = 0.5f - 0.5f * (float)Math.Cos(2 * Math.PI * seconds / TpFlashPeriod);
            return new TpGauge(percent, Mix(fill, fillDim, t), Mix(under, StockUiPartyWindow.EmptyGaugeColor, t));
        }

        private static UiColor Mix(UiColor a, UiColor b, float t)
        {
            byte Channel(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
            return new UiColor(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B), a.A);
        }

        private const float LabelX = 6, GaugeX = 26, ValueRight = 122, FirstRowY = 2, RowPitch = 14, GaugeDy = 2, GlyphWidth = 9, GlyphHeight = 11;

        // Glyph cells in the "font" texture, from the Status frame's HP / MP / TP rows.
        private static readonly (float X, float Y) GlyphH = (31, 39), GlyphM = (80, 39), GlyphT = (31, 52), GlyphP = (113, 39);

        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>The block's rows' gauge fill, 0-100.</summary>
        public static int Percent(int value, int max) => max > 0 ? Math.Clamp((int)((long)value * 100 / max), 0, 100) : 0;

        /// <summary>
        /// Draws the block at its authored place; returns where, or null when the menu DAT has no <c>gaugewin</c>.
        /// </summary>
        public static StockUiPlacement? Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font,
            int hp, int maxHp, int mp, int maxMp, int tp, float scale, uint width, uint height, double seconds = 0)
        {
            if (!library.TryGetMenu(MenuName, out var menu)) return null;
            var f = menu.Frame;
            var at = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height);
            renderer.DrawMenu(menu, at, includeButtons: false);

            DrawRow(renderer, font, at, 0, GlyphH, hp, Percent(hp, maxHp), StockUiPartyWindow.HpGaugeColor, StockUiPartyWindow.EmptyGaugeColor, scale);
            DrawRow(renderer, font, at, 1, GlyphM, mp, Percent(mp, maxMp), StockUiPartyWindow.MpGaugeColor, StockUiPartyWindow.EmptyGaugeColor, scale);
            var tpGauge = TpGaugeAt(tp, seconds);
            DrawRow(renderer, font, at, 2, GlyphT, tp, tpGauge.Percent, tpGauge.Fill, tpGauge.Rest, scale);
            return at;
        }

        private static void DrawRow(StockUiRenderer renderer, UiFont font, StockUiPlacement at, int row, (float X, float Y) first, int value,
            int percent, UiColor gauge, UiColor rest, float s)
        {
            float y = at.Y + (FirstRowY + row * RowPitch) * s;
            renderer.DrawTextureRect("font", first.X, first.Y, GlyphWidth, GlyphHeight, at.X + LabelX * s, y, GlyphWidth * s, GlyphHeight * s, White);
            renderer.DrawTextureRect("font", GlyphP.X, GlyphP.Y, GlyphWidth, GlyphHeight, at.X + (LabelX + GlyphWidth) * s, y, GlyphWidth * s, GlyphHeight * s, White);
            StockUiPartyWindow.DrawGauge(renderer, at.X + GaugeX * s, y + GaugeDy * s, 64, withKnob: true, gauge, percent, s, rest);

            string text = value.ToString(CultureInfo.InvariantCulture);
            float textScale = s * StockUiPartyWindow.TextScale;
            renderer.DrawText(font, text, at.X + ValueRight * s - font.MeasureWidth(text) * textScale, y + 1 * s, textScale);
        }
    }
}

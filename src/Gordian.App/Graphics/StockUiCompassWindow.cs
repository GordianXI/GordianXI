// src/Gordian.App/Graphics/StockUiCompassWindow.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>One radar dot: its offset from the ring's centre (layout pixels) and what it stands for.</summary>
    public readonly record struct StockUiCompassDot(Vector2 Offset, StockUiCompass.DotKind Kind);

    /// <summary>
    /// Draws retail's compass above the log (#485; layout and evidence on <see cref="StockUiCompass"/>): the menu DAT's
    /// <c>compass</c> ring flattened and turned with the camera, the radar dots (in the order given, later on top), the
    /// four letters, the weather's element icons at its top left (#604), then the day's orb, the time and the map square
    /// under it.
    /// </summary>
    public static class StockUiCompassWindow
    {
        /// <summary>
        /// The dots' colours (half scale), opaque, as retail's read over a plain grey floor (local LSB, 2026-12-10, East
        /// Ronfaure, 1920 x 1080, #925): NPC green (104, 183, 133), player blue (104, 135, 202), party and alliance member
        /// pink (200, 151, 198), pet and Trust yellow (197, 205, 109).
        /// </summary>
        public static readonly UiColor NpcDotColor = new(0x34, 0x5C, 0x42, 0x80),
            PlayerDotColor = new(0x34, 0x44, 0x65, 0x80),
            PartyMemberDotColor = new(0x64, 0x4C, 0x63, 0x80),
            PetDotColor = new(0x63, 0x67, 0x37, 0x80);

        /// <summary>The colour of a dot kind's dot; <see cref="StockUiCompass.DotKind.None"/> has none.</summary>
        public static UiColor? ColorOf(StockUiCompass.DotKind kind) => kind switch
        {
            StockUiCompass.DotKind.Npc => NpcDotColor,
            StockUiCompass.DotKind.Player => PlayerDotColor,
            StockUiCompass.DotKind.PartyMember => PartyMemberDotColor,
            StockUiCompass.DotKind.Pet => PetDotColor,
            _ => null,
        };

        /// <summary>How far below fontshp's glyph top its digits' bottom row ends (measured offscreen at full size).</summary>
        private const float DigitBottom = 10;

        // A 4 x 4 white dot with soft corners, tinted per kind (the captures' dots are 4 px with dimmer corners).
        private static readonly DecodedTexture Dot = MakeDot();

        private static DecodedTexture MakeDot()
        {
            var rgba = new byte[4 * 4 * 4];
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    int i = (y * 4 + x) * 4;
                    rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;
                    bool corner = (x == 0 || x == 3) && (y == 0 || y == 3);
                    rgba[i + 3] = corner ? (byte)96 : (byte)255;
                }
            }
            return new DecodedTexture("gordian:compass-dot", 4, 4, rgba);
        }

        /// <summary>
        /// Draws the compass with its text line's bottom at <paramref name="lineBottom"/> (screen pixels), at
        /// <paramref name="scale"/> screen pixels per layout pixel. Returns false when the DAT has no <c>compass</c> group.
        /// </summary>
        public static bool Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, float cameraBearing,
            int dayOfWeek, string line, IReadOnlyList<StockUiCompassDot> dots, float lineBottom, float scale, int weather = 0)
        {
            if (!library.TryGetGroup(StockUiCompass.GroupName, out var group) || group.Images.Count <= StockUiCompass.DotImage) return false;
            var center = new Vector2(StockUiCompass.CenterX * scale, lineBottom - StockUiCompass.CenterRise * scale);

            renderer.DrawImage(group.Images[StockUiCompass.RingImage], StockUiCompass.RingTransform(center, cameraBearing, scale));

            float dot = StockUiCompass.DotSize * scale;
            foreach (var d in dots)
            {
                if (ColorOf(d.Kind) is not { } color) continue;
                var at = center + d.Offset * scale;
                renderer.DrawTexture(Dot.Name, Dot, at.X - dot / 2, at.Y - dot / 2, dot, dot, color);
            }

            foreach (var (image, bearing) in StockUiCompass.Letters)
            {
                var at = center + StockUiCompass.Project(bearing, StockUiCompass.LetterRadius, cameraBearing) * scale;
                renderer.DrawImage(group.Images[image], at.X, at.Y, scale);
            }

            // The weather's element icons at the top left (#604): one for single weather, two for double.
            if (StockUiCompass.WeatherIcons(weather) is { } icons)
            {
                float size = StockUiCompass.WeatherIconSize * scale;
                for (int i = 0; i < icons.Count; i++)
                {
                    var (ix, iy) = StockUiCompass.WeatherIconAt(i, lineBottom, scale);
                    renderer.DrawTextureRect(StockUiTextBoxes.ElementIconTextures[icons.Element], 0, 0, 16, 16, ix, iy, size, size,
                        new UiColor(0x80, 0x80, 0x80, 0x80));
                }
            }

            var (cellX, cellY) = StockUiCompass.DayOrbCell(dayOfWeek);
            float orb = StockUiCompass.OrbSize * scale;
            renderer.DrawTextureRect("colorbal", cellX, cellY, 16, 16, StockUiCompass.OrbX * scale,
                lineBottom - StockUiCompass.OrbRise * scale - orb * 0.5f, orb, orb, new UiColor(0x80, 0x80, 0x80, 0x80));
            // fontshp's digits run from 1 px to 10 px below the glyph's top; their bottom row sits on the line's bottom.
            float textScale = scale * StockUiCompass.TextScale;
            renderer.DrawText(font, line, StockUiCompass.TextX * scale, lineBottom - DigitBottom * textScale, textScale);
            return true;
        }
    }
}

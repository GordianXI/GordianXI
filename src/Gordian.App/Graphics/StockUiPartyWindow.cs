// src/Gordian.App/Graphics/StockUiPartyWindow.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// One party (or alliance) window row's contents.
    /// </summary>
    /// <param name="HpPercent">0-100.</param>
    /// <param name="ZoneName">Set for a member in another zone: the text in parentheses ("(SSandOria)") drawn in place of the HP/MP numbers and gauges.</param>
    /// <param name="StatusIds">Status effect ids in icon order, for the opt-in party status icons (null = none known).</param>
    public readonly record struct PartyRowVitals(string Name, int Hp, int HpPercent, int Mp, int MpPercent, int Tp, bool IsLeader,
        bool IsAllianceLeader = false, IReadOnlyList<ushort>? StatusIds = null, string? ZoneName = null,
        PartyRowMark Mark = PartyRowMark.None);

    /// <summary>
    /// A party row's balls at the window's right edge: the party's quartermaster (green: the member treasure goes to while
    /// distribution is not Lottery) and the member the party's levels are synced to (red); one member can be both.
    /// </summary>
    [Flags]
    public enum PartyRowMark
    {
        None = 0,
        Quartermaster = 1,
        LevelSyncTarget = 2,
    }

    /// <summary>
    /// Draws the party window rows (name, HP/MP numbers and gauges, leader marker) inside a "ptw0".."ptw6" frame.
    /// <para>
    /// The DAT authors only the frame and one 106 x 14 button per row; the row contents are composed by the client
    /// from the "gauge" texture and the "fontshp" font. Placement, sizes and gauge tints were measured from a
    /// Windower capture at 1:1 scale (2026-09-25, 2560 x 1440): the name sits at the row origin; the HP number is
    /// right-aligned at row x + 87 on the name line and the MP number at row x + 96, 10 pixels lower; text is
    /// fontshp at 7/8 size ("Tarudra" 49.5 px vs 57 authored) (glyphs carry their own dark outline), names cut to fit with ".."; the HP gauge is a
    /// 5 x 5 knob at row x + 25, 7 pixels below the name, then the strip's middle stretched to 64 pixels and its right cap; the MP gauge is the
    /// unstretched strip at row x + 48, 15 pixels below. Only the gauge middles are tinted (the knob and end caps
    /// keep their olive/grey texels).
    /// </para>
    /// <para>
    /// Alliance windows ("raid1"/"raid2", 16-pixel rows) carry the same name, HP number and HP gauge at the same
    /// offsets from each row, and no MP (measured from 1:1 retail captures of an alliance, 2026-09-26). The leader
    /// balls are the "colorbal" texture's yellow (party leader) and white (alliance leader) balls, which match the
    /// captures' greenish yellow (DFF44D) and cream white (D5EEEC); the alliance leader shows both, white in the usual
    /// place and yellow beside it.
    /// </para>
    /// </summary>
    public static class StockUiPartyWindow
    {
        public const float TextScale = 0.875f;

        /// <summary>
        /// The pending-invite icon at the party window's top-left corner while an invite waits (S2C 0x0DC; #397; the maintainer's
        /// round 1 note and retail image-18): a small version of the Seek Party icon, a black circle with a silvery outline and a
        /// green "!" (the <c>fontshp</c> icon <see cref="SeekPartyIconIndex"/>, the name plate's seeking-party icon, 16 x 16),
        /// drawn at <see cref="InviteIconScale"/>. <b>Provisional:</b> its exact size and place on retail.
        /// </summary>
        public static void DrawInviteIcon(StockUiRenderer renderer, UiFont font, StockUiPlacement placement)
        {
            if (SeekPartyIconIndex >= font.Group.Images.Count) return;
            var image = font.Group.Images[SeekPartyIconIndex];
            if (image.Parts.Length == 0) return;
            float s = placement.Scale;
            renderer.DrawImage(image, placement.X + InviteIconX * s, placement.Y + InviteIconY * s, s * InviteIconScale);
        }

        public const int SeekPartyIconIndex = 113;
        public const float InviteIconX = -4, InviteIconY = -5, InviteIconScale = 0.7f;

        /// <summary>Right edge of the "(zone)" text on a party row's second line, from the row origin: the MP number's (layout pixels).</summary>
        public const float ZoneTextRight = 96;

        /// <summary>The "(SSandOria)" row text for a zone's compact name (ROM/165/85).</summary>
        public static string ZoneRowText(string compactName) => string.Concat("(", compactName, ")");

        /// <summary>
        /// A name on a row that shows a zone instead of vitals has no HP number beside it, so it may use the row's whole
        /// width (up to the HP number's right edge at row x + 87).
        /// </summary>
        public static string FitZoneRowName(UiFont font, string name) => FitName(font, name, 87);

        private const string GaugeTexture = "gauge";

        // Gauge strip in the 64 x 64 "gauge" texture: rows 8-15; knob x 0-8, strip x 9-63 (left cap 9-12,
        // tinted middle 13-58, right cap 59-63).
        private const float StripTop = 8, StripHeight = 8;
        private const float KnobX = 0, KnobWidth = 9;
        private const float LeftCapX = 9, LeftCapWidth = 4;
        private const float MiddleX = 13, MiddleWidth = 46;
        private const float RightCapX = 59, RightCapWidth = 5;

        // Leader balls in the 64 x 64 "colorbal" texture: 16 x 16 cells (the ball fills 14 of them), white at (0, 16),
        // yellow at (16, 16).
        private const string BallTexture = "colorbal";
        private const float BallCell = 16, WhiteBallX = 0, YellowBallX = 16, BallY = 16;

        // The same texture's green (16, 0) and red (32, 0) balls: the quartermaster's and the Level Sync target's marks at a row's right (round 1 image-27, round 2).
        private const float GreenBallX = 16, RedBallX = 32, SyncBallY = 0;

        /// <summary>Screen size of a ball cell so the ball shows 8 pixels across (retail ~6; 8 by request).</summary>
        private const float BallSize = 8 * BallCell / 14;

        /// <summary>How far right of the alliance leader's white ball its yellow party-leader ball sits.</summary>
        private const float SecondBallOffset = 7;

        /// <summary>Opt-in party status icons: drawn this size, this far from the window's side, one row per member.</summary>
        public const float StatusIconSize = 16, StatusIconGap = 2;

        /// <summary>HP gauge tint (half scale), from the capture's full-HP fill (255, 155, 155).</summary>
        public static readonly UiColor HpGaugeColor = new(0x9A, 0x4E, 0x4E, 0x80);

        /// <summary>MP gauge tint (half scale), from the capture's full-MP fill (213, 244, 154).</summary>
        public static readonly UiColor MpGaugeColor = new(0x7A, 0x7A, 0x4D, 0x80);

        /// <summary>TP number tint for the opt-in TP display (not in the legacy client).</summary>
        public static readonly UiColor TpColor = new(0x60, 0x70, 0x80, 0x80);

        /// <summary>
        /// Depleted gauge share: a light lavender (137, 144, 187 over the strip's near-white texels in a Windower
        /// capture of a damaged target).
        /// </summary>
        public static readonly UiColor EmptyGaugeColor = new(0x4E, 0x48, 0x5E, 0x80);

        private static readonly UiColor Neutral = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>
        /// HP number colours by remaining HP, as the "hpcol" group authors them: white, yellow, orange, red.
        /// The thresholds (75 / 50 / 25 percent) follow the retail party list.
        /// </summary>
        public static UiColor HpNumberColor(int hpPercent) => hpPercent switch
        {
            >= 75 => new UiColor(0x7F, 0x7F, 0x7F, 0x7F),
            >= 50 => new UiColor(0x7F, 0x7F, 0x40, 0x7F),
            >= 25 => new UiColor(0x7F, 0x60, 0x40, 0x7F),
            _ => new UiColor(0x7F, 0x40, 0x40, 0x7F),
        };

        /// <summary>The pet's name colour (retail image-45 / -48, 2026-10-12: sampled (194, 255, 255), the party members' pale cyan).</summary>
        public static readonly UiColor PetNameColor = new(0x61, 0x80, 0x80, 0x80);

        /// <summary>
        /// Where the pet row sits against your own party row: 113 px to its left and 5 px lower (retail image-45 / -48:
        /// "Garuda" / "WarlikePatrick" beside "Cybin"; no window frame), its HP gauge 25 px right of and 7 px under the name's
        /// top, as a party row's.
        /// </summary>
        public const float PetRowOffsetX = -113, PetRowOffsetY = 5, PetGaugeDx = 25, PetGaugeDy = 7;

        /// <summary>
        /// The pet row (retail image-45 / -48): the pet's name in <c>fontshp</c> at 7/8 in pale cyan and its HP gauge, no
        /// frame and no MP or TP (the captures show none). <paramref name="x"/> / <paramref name="y"/> are the name's top-left.
        /// </summary>
        public static void DrawPetRow(StockUiRenderer renderer, UiFont font, string name, int hpPercent, float x, float y, float s,
            float gaugeDx = PetGaugeDx, float gaugeDy = PetGaugeDy)
        {
            DrawGauge(renderer, x + gaugeDx * s, y + gaugeDy * s, 64, withKnob: true, HpGaugeColor, hpPercent, s);
            renderer.DrawText(font, name, x, y, s * TextScale, PetNameColor);
        }

        /// <summary>The pet row beside your own row of the party window (row <paramref name="ownRow"/>).</summary>
        public static void DrawPetRow(StockUiRenderer renderer, UiFont font, UiMenuDefinition menu, StockUiPlacement placement, int ownRow,
            string name, int hpPercent)
        {
            if (ownRow < 0 || ownRow >= menu.Buttons.Count) return;
            float s = placement.Scale;
            var button = menu.Buttons[ownRow];
            float x = placement.X + (button.X + PetRowOffsetX) * s, y = placement.Y + (button.Y + PetRowOffsetY) * s;
            DrawPetRow(renderer, font, name, hpPercent, x, y, s);
        }

        public static void Draw(StockUiRenderer renderer, UiFont font, UiMenuDefinition menu, StockUiPlacement placement,
            IReadOnlyList<PartyRowVitals> rows, bool showTp)
        {
            float s = placement.Scale;
            float textScale = s * TextScale;
            for (int i = 0; i < rows.Count && i < menu.Buttons.Count; i++)
            {
                var row = rows[i];
                var button = menu.Buttons[i];
                float rx = placement.X + button.X * s;
                float ry = placement.Y + button.Y * s;

                if (row.ZoneName != null)
                {
                    // A member in another zone has no vitals: retail shows the name and "(zone)" on the second row.
                    DrawLeaderBalls(renderer, row, placement.X, ry, s);
                    DrawMarkBall(renderer, row, placement.X + menu.Frame.Width * s, ry, s);
                    renderer.DrawText(font, FitZoneRowName(font, row.Name), rx, ry, textScale);
                    DrawRightAligned(renderer, font, row.ZoneName, rx + ZoneTextRight * s, ry + 10 * s, textScale, null);
                    continue;
                }

                // Gauges first: the numbers overlap them.
                DrawGauge(renderer, rx + 25 * s, ry + 7 * s, 64, withKnob: true, HpGaugeColor, row.HpPercent, s);
                DrawGauge(renderer, rx + 48 * s, ry + 15 * s, MiddleWidth, withKnob: false, MpGaugeColor, row.MpPercent, s);

                DrawLeaderBalls(renderer, row, placement.X, ry, s);
                DrawMarkBall(renderer, row, placement.X + menu.Frame.Width * s, ry, s);

                renderer.DrawText(font, FitName(font, row.Name), rx, ry, textScale);
                DrawRightAligned(renderer, font, row.Hp.ToString(CultureInfo.InvariantCulture), rx + 87 * s, ry, textScale, HpNumberColor(row.HpPercent));
                DrawRightAligned(renderer, font, row.Mp.ToString(CultureInfo.InvariantCulture), rx + 96 * s, ry + 10 * s, textScale, null);

                if (showTp)
                {
                    // The space under the name, left of the HP knob, is empty in the retail layout.
                    renderer.DrawText(font, row.Tp.ToString(CultureInfo.InvariantCulture), rx + 1 * s, ry + 10 * s, textScale * 0.85f, TpColor);
                }
            }
        }

        /// <summary>
        /// Draws alliance window rows ("raid1"/"raid2"): name, HP number and HP gauge at the party rows' offsets, no MP.
        /// </summary>
        public static void DrawAllianceRows(StockUiRenderer renderer, UiFont font, UiMenuDefinition menu, StockUiPlacement placement,
            IReadOnlyList<PartyRowVitals> rows)
        {
            float s = placement.Scale;
            float textScale = s * TextScale;
            for (int i = 0; i < rows.Count && i < menu.Buttons.Count; i++)
            {
                var row = rows[i];
                var button = menu.Buttons[i];
                float rx = placement.X + button.X * s;
                float ry = placement.Y + button.Y * s;

                if (row.ZoneName != null)
                {
                    // The 16-pixel row has no second line: the zone takes the gauge's place.
                    DrawLeaderBalls(renderer, row, placement.X, ry, s);
                    renderer.DrawText(font, FitZoneRowName(font, row.Name), rx, ry, textScale);
                    DrawRightAligned(renderer, font, row.ZoneName, rx + 87 * s, ry + 4 * s, textScale, null);
                    continue;
                }

                DrawGauge(renderer, rx + 25 * s, ry + 7 * s, 64, withKnob: true, HpGaugeColor, row.HpPercent, s);
                DrawLeaderBalls(renderer, row, placement.X, ry, s);
                renderer.DrawText(font, FitName(font, row.Name), rx, ry, textScale);
                DrawRightAligned(renderer, font, row.Hp.ToString(CultureInfo.InvariantCulture), rx + 87 * s, ry, textScale, HpNumberColor(row.HpPercent));
            }
        }

        /// <summary>
        /// Opt-in enhancement (not in the legacy client): each row's status icons in a line beside the party window,
        /// on the chosen side, the first icon nearest the window, centred on the row's name line.
        /// </summary>
        public static void DrawStatusIcons(StockUiRenderer renderer, StatusIconLibrary icons, UiMenuDefinition menu,
            StockUiPlacement placement, IReadOnlyList<PartyRowVitals> rows, PartyStatusIconSide side)
        {
            float s = placement.Scale;
            float size = StatusIconSize * s;
            float step = size;
            float start = side == PartyStatusIconSide.Right
                ? placement.X + (menu.Frame.Width + StatusIconGap) * s
                : placement.X - (StatusIconGap + StatusIconSize) * s;
            if (side == PartyStatusIconSide.Left) step = -step;

            for (int i = 0; i < rows.Count && i < menu.Buttons.Count; i++)
            {
                var ids = rows[i].StatusIds;
                if (ids == null) continue;
                float y = placement.Y + (menu.Buttons[i].Y - 1) * s;
                float x = start;
                foreach (ushort id in ids)
                {
                    if (!icons.TryGetIcon(id, out var icon)) continue;
                    renderer.DrawTexture($"status:{id}", icon, x, y, size, size, Neutral);
                    x += step;
                }
            }
        }

        /// <summary>
        /// The leader markers left of a row, centred 1 pixel inside the frame's left edge and 12 pixels below the row's
        /// top: yellow for the party leader; the alliance leader gets white there and yellow beside it.
        /// </summary>
        private static void DrawLeaderBalls(StockUiRenderer renderer, PartyRowVitals row, float frameX, float rowY, float s)
        {
            if (!row.IsLeader && !row.IsAllianceLeader) return;
            float size = BallSize * s;
            float x = frameX + 1 * s - size / 2, y = rowY + 12 * s - size / 2;
            if (row.IsAllianceLeader)
            {
                renderer.DrawTextureRect(BallTexture, WhiteBallX, BallY, BallCell, BallCell, x, y, size, size, Neutral);
                x += SecondBallOffset * s;
            }
            renderer.DrawTextureRect(BallTexture, YellowBallX, BallY, BallCell, BallCell, x, y, size, size, Neutral);
        }

        /// <summary>
        /// A row's ball on the window's right edge, level with the leader balls: red beside the member the party is synced to
        /// (LandSandBoat's <c>PARTY_SYNC</c> in S2C 0x0DD), green beside the quartermaster (PartyRFlg; none under Lottery), on a
        /// member in another zone too (round 3). Round 1 image-27 showed one of each; round 2 (the maintainer's retail check) found
        /// the green one is the quartermaster, not the other synced members; round 3 image-77 shows a member who is both with
        /// both balls.
        /// </summary>
        private static void DrawMarkBall(StockUiRenderer renderer, PartyRowVitals row, float frameRight, float rowY, float s)
        {
            if (row.Mark == PartyRowMark.None) return;
            float size = BallSize * s;
            float x = frameRight - 1 * s - size / 2, y = rowY + 12 * s - size / 2;
            bool both = row.Mark == (PartyRowMark.Quartermaster | PartyRowMark.LevelSyncTarget);
            if ((row.Mark & PartyRowMark.Quartermaster) != 0)
            {
                // Beside the red one, the green ball sits up and to the left of it (round 3 image-77: about 4 px each way).
                float shift = both ? BothBallsShift * s : 0;
                renderer.DrawTextureRect(BallTexture, GreenBallX, SyncBallY, BallCell, BallCell, x - shift, y - shift, size, size, Neutral);
            }
            if ((row.Mark & PartyRowMark.LevelSyncTarget) != 0)
                renderer.DrawTextureRect(BallTexture, RedBallX, SyncBallY, BallCell, BallCell, x, y, size, size, Neutral);
        }

        /// <summary>How far up and left the quartermaster's ball moves when the same member is the Level Sync target (image-77).</summary>
        private const float BothBallsShift = 4;

        /// <summary>
        /// Width (layout pixels at <see cref="TextScale"/>) a name may take: up to the left edge of a four-digit HP
        /// number right-aligned at row x + 87.
        /// </summary>
        public static float NameLimit(UiFont font) => 87 - font.MeasureWidth("9999") * TextScale - 1;

        /// <summary>
        /// Retail keeps the longest prefix of a too-wide name that fits the limit and appends ".." after it (the dots
        /// may run into the HP number): "Tarudrake" shows as "Tarudra.." beside 9999 HP.
        /// </summary>
        public static string FitName(UiFont font, string name) => FitName(font, name, NameLimit(font));

        /// <summary>Fits a name into <paramref name="limit"/> layout pixels at <see cref="TextScale"/>.</summary>
        public static string FitName(UiFont font, string name, float limit)
        {
            if (font.MeasureWidth(name) * TextScale <= limit) return name;
            for (int length = name.Length - 1; length > 0; length--)
            {
                if (font.MeasureWidth(name.AsSpan(0, length)) * TextScale <= limit) return string.Concat(name.AsSpan(0, length), "..");
            }
            return "..";
        }

        private static void DrawRightAligned(StockUiRenderer renderer, UiFont font, string text, float right, float y, float scale, UiColor? color)
        {
            float width = font.MeasureWidth(text) * scale;
            renderer.DrawText(font, text, right - width, y, scale, color);
        }

        /// <summary>
        /// Draws a gauge strip whose tinted middle spans <paramref name="middleWidth"/> layout pixels (46 = unstretched),
        /// filled to <paramref name="percent"/>; the rest is <paramref name="rest"/>, or <see cref="EmptyGaugeColor"/> when null (the
        /// TP gauge shows the full layer under its fill there, #711).
        /// </summary>
        internal static void DrawGauge(StockUiRenderer renderer, float x, float y, float middleWidth, bool withKnob, UiColor color, int percent, float s,
            UiColor? rest = null)
        {
            float pen = x;
            float h = StripHeight * s;
            if (withKnob)
            {
                // The HP gauge starts with the knob drawn at about 5 x 5 over the strip's left end (no left cap).
                renderer.DrawTextureRect(GaugeTexture, KnobX, StripTop, KnobWidth, StripHeight, pen, y + 2 * s, 5 * s, 5 * s, Neutral);
                pen += 4 * s;
            }
            else
            {
                renderer.DrawTextureRect(GaugeTexture, LeftCapX, StripTop, LeftCapWidth, StripHeight, pen, y, LeftCapWidth * s, h, Neutral);
                pen += LeftCapWidth * s;
            }

            float fill = Math.Clamp(percent, 0, 100) / 100.0f;
            float filled = middleWidth * fill;
            if (filled > 0)
            {
                renderer.DrawTextureRect(GaugeTexture, MiddleX, StripTop, MiddleWidth * fill, StripHeight, pen, y, filled * s, h, color);
            }
            if (fill < 1)
            {
                renderer.DrawTextureRect(GaugeTexture, MiddleX + MiddleWidth * fill, StripTop, MiddleWidth * (1 - fill), StripHeight,
                    pen + filled * s, y, (middleWidth - filled) * s, h, rest ?? EmptyGaugeColor);
            }
            pen += middleWidth * s;
            renderer.DrawTextureRect(GaugeTexture, RightCapX, StripTop, RightCapWidth, StripHeight, pen, y, RightCapWidth * s, h, Neutral);
        }
    }
}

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
    /// from the "gauge" texture and the "fontshp" font. Text placement was measured from a Windower capture at 1:1 scale
    /// (2026-09-25, 2560 x 1440): the name sits at the row origin; the HP number is right-aligned at row x + 87 on the
    /// name line and the MP number at row x + 96, 10 pixels lower; text is fontshp at 7/8 size ("Tarudra" 49.5 px vs 57
    /// authored) (glyphs carry their own dark outline), names over eight characters cut (<see cref="FitName"/>). The gauges are drawn by
    /// <see cref="DrawGauge"/> (#734, retail capture of 2026-12-06): the HP gauge at row (25, 6), the MP gauge at 3/4 size
    /// at row (48, 16).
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

        private const string GaugeTexture = "gauge";

        // A gauge in the 64 x 64 "gauge" texture, as the menu DAT's frames #8 template (the engaged vitals block) composes it
        // (#734): the 64 x 8 bar at (0, 0) as the body, and the 8 x 8 ball at (0, 8) cut in halves for the ends.
        private const float BarWidth = 64, BarHeight = 8, BallTop = 8, BallHalf = 4;

        /// <summary>
        /// The party row's MP gauge: the gauge at 3/4 size, its top-left 48 px right of and 16 px under the row's (retail under
        /// Ashita on LSB, 2026-12-06, #734: 3 + 48 + 3 px wide from screen x 1843, 6 rows from 1053, a four-row fill).
        /// </summary>
        private const float MpGaugeSize = 0.75f, MpGaugeX = 48, MpGaugeY = 16;

        /// <summary>
        /// A party or alliance row's HP gauge, against the row's top-left (#734: its body on screen rows 1043-1050 and its knob
        /// from x 1820 in the retail capture above).
        /// </summary>
        private const float HpGaugeX = 25, HpGaugeY = 6;

        /// <summary>Rows of the bar the fill takes: the six it covers of the body, 1-6 (0-5 in the vitals block, see <see cref="DrawGauge"/>).</summary>
        private const float FillHeight = 6;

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

        /// <summary>
        /// HP gauge tint (half scale), from the full-HP fill (255, 155, 155) on the bar's white fourth row (retail under Ashita on
        /// LSB, 2026-12-06, #734: party, target and vitals gauges alike). Red is over 1.0 so the fill's dimmer rows still
        /// saturate as retail's do (the EXP gauge's first fill row: 190-200 here, 203 there).
        /// </summary>
        public static readonly UiColor HpGaugeColor = new(0x9A, 0x4E, 0x4E, 0x80);

        /// <summary>MP gauge tint (half scale), from the party MP fill (216, 244, 154) on the bar's white fourth row (#734, as above).</summary>
        public static readonly UiColor MpGaugeColor = new(0x6C, 0x7A, 0x4D, 0x80);

        /// <summary>TP number tint for the opt-in TP display (not in the legacy client).</summary>
        public static readonly UiColor TpColor = new(0x60, 0x70, 0x80, 0x80);

        /// <summary>
        /// The gauge body, the bar's whole width, added onto the window behind it at 98/255 of the texel in every channel: the
        /// empty share is the window seen through the bar (#734: retail under Ashita on LSB, 2026-12-06, the Status EXP, target
        /// and vitals gauges; each channel's sum less the window stripes behind it is the bar's texel x 0.384 to within two
        /// levels on every row). The DAT authors the body (frames #8) at alpha 0x20 with attributes 01 00 02 01, which would
        /// add only 64; the 0x31 here is the measured strength.
        /// </summary>
        public static readonly UiColor GaugeBodyColor = new(0x80, 0x80, 0x80, 0x31);

        /// <summary>
        /// A party row's gauge for a value of 0 (an HP or MP of 0, a job with no MP included) is dimmed: retail draws its balls
        /// at about 0.35 opacity (<see cref="EmptyGaugeEndColor"/>) and its body at about 0.23 of the usual strength, so the bar
        /// mostly disappears into the window (#1079: retail on local LandSandBoat, 2026-12-11; a WAR, a Trust and a BRD at 0
        /// MP, a KO'd WAR's HP gauge, each sampled over the window stripes; a BRD at 1 MP keeps the bright gauge).
        /// </summary>
        public static readonly UiColor EmptyGaugeBodyColor = GaugeBodyColor with { A = 0x0B };

        /// <summary>The dimmed gauge's ball halves (<see cref="EmptyGaugeBodyColor"/>).</summary>
        public static readonly UiColor EmptyGaugeEndColor = new(0x80, 0x80, 0x80, 0x2D);

        /// <summary>
        /// No gauge layer: a fill or the layer under it that is this (alpha 0) draws nothing, leaving the body. The TP gauge's
        /// layers ease to it (#711).
        /// </summary>
        public static readonly UiColor NoGaugeLayer = default;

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
        /// Where the pet row sits against the party window's bottom row, whoever's row that is: 108 px to its left and 1 px
        /// higher (#904: retail under Ashita on LSB, West Ronfaure, 2026-12-08, 1920 x 1080 at UI scale 1, Zenith with Carbuncle
        /// solo, with two Trusts and with five, the log closed; the pet row matched against GordianXI's side by side, and the
        /// issue's solo capture of 2026-12-07: the pet's name 108 px left of your own and its first ink row 1 px higher). Its HP
        /// gauge sits against the name's top as a party row's (<see cref="HpGaugeX"/>, <see cref="HpGaugeY"/>).
        /// </summary>
        public const float PetRowOffsetX = -108, PetRowOffsetY = -1, PetGaugeDx = HpGaugeX, PetGaugeDy = HpGaugeY;

        /// <summary>
        /// The pet row (retail image-45 / -48): the pet's name in <c>fontshp</c> at 7/8 in pale cyan and its HP gauge, no
        /// frame and no MP or TP (the captures show none). <paramref name="x"/> / <paramref name="y"/> are the name's top-left.
        /// </summary>
        public static void DrawPetRow(StockUiRenderer renderer, UiFont font, string name, int hpPercent, float x, float y, float s,
            float gaugeDx = PetGaugeDx, float gaugeDy = PetGaugeDy)
        {
            DrawGauge(renderer, x + gaugeDx * s, y + gaugeDy * s, HpGaugeColor, hpPercent, s);
            renderer.DrawText(font, name, x, y, s * TextScale, PetNameColor);
        }

        /// <summary>
        /// How far the pet row's top sits above the top edge of a log window that covers its place (#867), layout pixels.
        /// Retail under Ashita on LSB, West Ronfaure, 2026-12-07, 1920 x 1080 at UI scale 1 (Zenith with Carbuncle): the pet's
        /// name has its first ink row 23 px above the log's top border with the log at full height (876 / 899), shrunk to
        /// five lines (956 / 979) and at one line (1020 / 1043), and follows the border as the log opens and closes. 22 here
        /// puts GordianXI's first ink row there (side by side, same day).
        /// </summary>
        public const float PetRowAboveLog = 22;

        /// <summary>The pet row's width from its name's left edge to its HP gauge's right end, layout pixels.</summary>
        private const float PetRowWidth = PetGaugeDx + BarWidth + 2 * BallHalf;

        /// <summary>
        /// The pet row's place beside the bottom row of a party window showing <paramref name="rowCount"/> rows (#904): its
        /// name's top-left, or null when the window has no such row.
        /// </summary>
        public static (float X, float Y)? PetRowPlace(UiMenuDefinition menu, StockUiPlacement placement, int rowCount)
        {
            if (rowCount < 1 || rowCount > menu.Buttons.Count) return null;
            float s = placement.Scale;
            var button = menu.Buttons[rowCount - 1];
            return (placement.X + (button.X + PetRowOffsetX) * s, placement.Y + (button.Y + PetRowOffsetY) * s);
        }

        /// <summary>
        /// The pet row's top for its place (<paramref name="x"/>, <paramref name="y"/>) with the log windows drawn this frame
        /// (#867), or null while the full-screen log is open, which hides the row in retail (2026-12-07). Retail lifts the row
        /// to <see cref="PetRowAboveLog"/> above a log window's top edge while that window covers its place, so it moves with
        /// the log as reactive sizing grows and shrinks it, and puts it back beside the party row once the log closes. A window
        /// that the lifted row would land on (Window 2 stacked above Window 1) lifts it again.
        /// </summary>
        public static float? PetRowTop(float x, float y, float s, IReadOnlyList<(float X, float Y, float Width, float Height)> logWindows,
            bool fullLogOpen)
        {
            if (fullLogOpen) return null;
            float right = x + PetRowWidth * s;
            bool lifted;
            do
            {
                lifted = false;
                for (int i = 0; i < logWindows.Count; i++)
                {
                    var w = logWindows[i];
                    float top = w.Y - PetRowAboveLog * s;
                    if (x >= w.X + w.Width || right <= w.X || y <= top || y >= w.Y + w.Height) continue;
                    y = top;
                    lifted = true;
                }
            }
            while (lifted);
            return y;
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
                    renderer.DrawText(font, FitName(row.Name), rx, ry, textScale);
                    DrawRightAligned(renderer, font, row.ZoneName, rx + ZoneTextRight * s, ry + 10 * s, textScale, null);
                    continue;
                }

                // Gauges first: the numbers overlap them.
                DrawGauge(renderer, rx + HpGaugeX * s, ry + HpGaugeY * s, HpGaugeColor, row.HpPercent, s, dim: row.Hp == 0);
                DrawGauge(renderer, rx + MpGaugeX * s, ry + MpGaugeY * s, MpGaugeColor, row.MpPercent, s, size: MpGaugeSize, dim: row.Mp == 0);

                DrawLeaderBalls(renderer, row, placement.X, ry, s);
                DrawMarkBall(renderer, row, placement.X + menu.Frame.Width * s, ry, s);

                renderer.DrawText(font, FitName(row.Name), rx, ry, textScale);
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
                    renderer.DrawText(font, FitName(row.Name), rx, ry, textScale);
                    DrawRightAligned(renderer, font, row.ZoneName, rx + 87 * s, ry + 4 * s, textScale, null);
                    continue;
                }

                DrawGauge(renderer, rx + HpGaugeX * s, ry + HpGaugeY * s, HpGaugeColor, row.HpPercent, s, dim: row.Hp == 0);
                DrawLeaderBalls(renderer, row, placement.X, ry, s);
                renderer.DrawText(font, FitName(row.Name), rx, ry, textScale);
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

        /// <summary>The most characters a party or alliance row shows of a name whole, and how many a longer name keeps (#926).</summary>
        public const int NameMaxLength = 8, NameCutLength = 7;

        /// <summary>
        /// A party or alliance row's name as retail shows it (#926): cut by its length, not its width. A name of up to
        /// <see cref="NameMaxLength"/> characters shows whole, even where it runs into the HP number ("Abquhbah", "Amchuchu",
        /// 63 px); a longer one shows its first <see cref="NameCutLength"/> characters and "..." ("Shantotto", 62 px, as
        /// "Shantot...", "Inclinometer" as "Inclino..."), the dots running into the HP number where they meet it, and the same on
        /// a row that shows a zone instead of vitals. Retail under Ashita on LSB, West Ronfaure, 2026-12-08, Zenith with Trusts of
        /// seven to fourteen characters and Inclinometer in another zone.
        /// </summary>
        public static string FitName(string name) =>
            name.Length <= NameMaxLength ? name : string.Concat(name.AsSpan(0, NameCutLength), "...");

        private static void DrawRightAligned(StockUiRenderer renderer, UiFont font, string text, float right, float y, float scale, UiColor? color)
        {
            float width = font.MeasureWidth(text) * scale;
            renderer.DrawText(font, text, right - width, y, scale, color);
        }

        /// <summary>
        /// Draws a gauge as retail composes every one of them (#734: the Status EXP, target, party and vitals gauges in the
        /// retail capture of 2026-12-06, and the menu DAT's frames #8 template): the ball's left half (4 x 8) at
        /// (<paramref name="x"/>, <paramref name="y"/>), the 64 x 8 bar as the body, added onto the window
        /// (<see cref="GaugeBodyColor"/>), and the ball's right half after it. Over the body, <paramref name="under"/> (the TP
        /// gauge's full layer below its fill, #711) and then the fill: the bar tinted and opaque, cut to
        /// <paramref name="percent"/> of the width, on the body's rows 1-6 and sampling those rows of the bar.
        /// <paramref name="template"/> draws the template's gauge (the vitals block): the fill on rows 0-5, and the ball's halves
        /// added onto the window as the template's other parts are (its knob reads the window plus the texel; the EXP and
        /// target gauges show the texels themselves). <paramref name="size"/> scales the whole gauge, the fill keeping two rows
        /// fewer than the body (the party window's MP gauge is 0.75: 3 + 48 + 3 x 6 with a four-row fill). A layer whose alpha
        /// is 0 (<see cref="NoGaugeLayer"/>, the default under-layer) is not drawn. <paramref name="dim"/> draws a party row's
        /// gauge for a value of 0: balls and body dimmed (<see cref="EmptyGaugeBodyColor"/>), no fill.
        /// </summary>
        internal static void DrawGauge(StockUiRenderer renderer, float x, float y, UiColor color, int percent, float s,
            UiColor under = default, float size = 1, bool template = false, bool dim = false)
        {
            float k = s * size;
            float bodyX = x + BallHalf * k, bodyWidth = BarWidth * k, bodyHeight = BarHeight * k;
            var ends = template ? UiBlendMode.Add : UiBlendMode.Alpha;
            var end = dim ? EmptyGaugeEndColor : Neutral;
            var body = dim ? EmptyGaugeBodyColor : GaugeBodyColor;
            renderer.DrawTextureRect(GaugeTexture, 0, BallTop, BallHalf, BarHeight, x, y, BallHalf * k, bodyHeight, end, end, ends);
            renderer.DrawTextureRect(GaugeTexture, 0, 0, BarWidth, BarHeight, bodyX, y, bodyWidth, bodyHeight, body, body, UiBlendMode.Add);
            renderer.DrawTextureRect(GaugeTexture, BallHalf, BallTop, BallHalf, BarHeight, bodyX + bodyWidth, y, BallHalf * k, bodyHeight,
                end, end, ends);
            if (dim) return;

            float fillRow = template ? 0 : 1;
            float fillY = y + fillRow * s, fillHeight = bodyHeight - 2 * s;
            if (under.A > 0)
            {
                renderer.DrawTextureRect(GaugeTexture, 0, fillRow, BarWidth, FillHeight, bodyX, fillY, bodyWidth, fillHeight, under);
            }
            float share = Math.Clamp(percent, 0, 100) / 100.0f;
            if (share > 0 && color.A > 0)
            {
                renderer.DrawTextureRect(GaugeTexture, 0, fillRow, BarWidth * share, FillHeight, bodyX, fillY, bodyWidth * share, fillHeight, color);
            }
        }
    }
}

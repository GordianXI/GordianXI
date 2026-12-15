// src/Gordian.App/Graphics/StockUiTargetWindow.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the target window ("targetwi", 112 x 44 above the party window) and the status-icon row.
    /// <para>
    /// The DAT authors only the target window's frame and title; the client adds the target's name and HP gauge.
    /// Measured from Windower captures (2026-09-25): the name at (3, 13) in fontshp at 7/8 size, and the HP gauge (the
    /// party window's, <see cref="StockUiPartyWindow.DrawGauge"/>) with no number, at (28, 29) (#734). The name takes its
    /// name plate's colour (<see cref="NameColor"/>), a player's pet adds its owner on the next line
    /// (<see cref="TargetLines"/>), and the plate's icon sits above the frame's top-right corner (<see cref="DrawIcon"/>):
    /// retail on local LandSandBoat, West Ronfaure, 2026-12-07 (#902, #907).
    /// </para>
    /// <para>
    /// Status icons use the "buff" menu grid (frame (142, 48), top-left; 36 slots of 24 x 24 at a 26-pixel pitch,
    /// nine per row), which matches the icon row of the captures; icons come from <see cref="StatusIconLibrary"/>.
    /// </para>
    /// </summary>
    public static class StockUiTargetWindow
    {
        /// <summary>Pale yellow, sampled from a Windower capture of an unclaimed monster (2026-09-25).</summary>
        public static readonly UiColor UnclaimedNameColor = new(0x7F, 0x7F, 0x6F, 0x7F);
        /// <summary>Red, sampled from a Windower capture of a monster claimed by you or your party (2026-09-25).</summary>
        public static readonly UiColor ClaimedNameColor = new(0x7F, 0x48, 0x48, 0x7F);
        /// <summary>
        /// Magenta-purple (255, 128, 255; half scale 7F 40 7F), the <c>ncol</c> #7 colour the name plates use. Sampled from
        /// a retail capture of a monster claimed by another player (2026-10-16, issue #18).
        /// </summary>
        public static readonly UiColor OtherClaimNameColor = new(0x7F, 0x40, 0x7F, 0x7F);

        private static readonly UiColor Neutral = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>
        /// The colour of a target's name: its name plate's (<see cref="NamePlateStyle.Color"/>, the <c>ncol</c> group), with
        /// the monster colours sampled from the target window itself. Retail on local LandSandBoat (West Ronfaure,
        /// 2026-12-07): an NPC pale green, an anonymous player dark blue, every player's pet pale cyan (#902), players white.
        /// </summary>
        public static UiColor NameColor(UiResourceLibrary library, NamePlateColor color) => color switch
        {
            NamePlateColor.UnclaimedMonster => UnclaimedNameColor,
            NamePlateColor.ClaimedByParty => ClaimedNameColor,
            NamePlateColor.ClaimedByOther => OtherClaimNameColor,
            _ => StockUiNamePlates.ColorOf(library, color),
        };

        /// <summary>Left edge of the name's first line (layout pixels from the window's left edge).</summary>
        public const float NameX = 3;

        /// <summary>Top of a name that fits on one line (measured with the HP gauge shown, 2026-09-25).</summary>
        public const float NameY = 13;

        /// <summary>
        /// Top of a wrapped name's first line: 6 pixels above <see cref="NameY"/> (retail captures of "Synthesis Focuser
        /// II", "Door: Chocobo Stables" and "Door: Jeuno Duty-Free", 2026-10-04, all without the gauge; baselines 17
        /// pixels below the top of the "Target" title against 23 for a one-line name).
        /// </summary>
        public const float WrappedNameY = 7;

        /// <summary>Distance between the tops of a wrapped name's lines (12 pixels in the same captures).</summary>
        public const float LinePitch = 12;

        /// <summary>Each line after the first starts this much further right than the one before it (same captures).</summary>
        public const float LineIndent = 4;

        /// <summary>
        /// Width (layout pixels, at <see cref="StockUiPartyWindow.TextScale"/>) the name's first line may take; each
        /// following line has <see cref="LineIndent"/> less, so all lines end at the same right edge. Retail keeps
        /// "Mewk Chorosap" (95.4) on one line and wraps "Treasure Coffer" (104.1), so the limit lies between them; 98 is
        /// the 112-pixel frame width in unscaled font pixels (112 x 7/8). Provisional within that range.
        /// </summary>
        public const float NameWidth = 98;

        /// <summary>
        /// Width a pet's or Trust's name may take on its one line above the owner's (layout pixels, as <see cref="NameWidth"/>):
        /// a longer name is cut to the longest prefix that fits, with "..." after it. Retail on local LandSandBoat (West
        /// Sarutabaruta, 2026-12-13/14, #1252) keeps "SheepFamiliar" (89.25) and "NajaSalaheem" (87.5) whole and cuts
        /// "Savanna Rarab" and "AmbusherAllie" (both 91.875) to "Savanna Rara..." and "AmbusherAlli...", so the limit lies
        /// between 89.25 and 91.875; 90 is provisional within that range.
        /// </summary>
        public const float OwnedNameWidth = 90;

        /// <summary>
        /// The HP gauge's top-left in the window (#734: its body on screen rows 1013-1020 and its knob from x 1820 in the
        /// retail capture of 2026-12-06 under Ashita on LSB).
        /// </summary>
        private const float GaugeX = 28, GaugeY = 29;

        /// <summary>Lines a name may take with the HP gauge shown (the gauge at y 29 leaves room for two).</summary>
        public const int MaxLinesWithGauge = 2;

        /// <summary>Lines a name may take without the HP gauge (retail: "Door:" / "Chocobo" / "Stables").</summary>
        public const int MaxLinesWithoutGauge = 3;

        /// <summary>
        /// Draws the target's name in <paramref name="color"/> and, when <paramref name="showGauge"/> is set, its HP gauge.
        /// Retail draws no gauge for an NPC without a name plate (<see cref="Gordian.Engine.Ui.NamePlateStyle.ShowsTargetHealthBar"/>,
        /// #259); a long name wraps onto up to two lines with the gauge or three without it (#258), and a pet's
        /// <paramref name="owner"/> takes the last line (<see cref="TargetLines"/>, #902).
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiFont font, UiMenuDefinition menu, StockUiPlacement placement,
            string name, int hpPercent, UiColor color, bool showGauge = true, string? owner = null)
        {
            float s = placement.Scale;
            if (showGauge)
            {
                StockUiPartyWindow.DrawGauge(renderer, placement.X + GaugeX * s, placement.Y + GaugeY * s, StockUiPartyWindow.HpGaugeColor, hpPercent, s);
            }

            var lines = TargetLines(font, name, owner, showGauge);
            float top = lines.Count > 1 ? WrappedNameY : NameY;
            for (int i = 0; i < lines.Count; i++)
            {
                renderer.DrawText(font, lines[i], placement.X + (NameX + i * LineIndent) * s, placement.Y + (top + i * LinePitch) * s,
                    s * StockUiPartyWindow.TextScale, color);
            }
        }

        /// <summary>
        /// The lines the target window prints: the name wrapped as <see cref="WrapName(TextMeasure, string, float, float, int)"/>
        /// does, and for a player's pet whose owner is known, the owner in brackets on one more line, laid out as a wrapped
        /// name's next line (retail on local LandSandBoat, West Ronfaure, 2026-12-07, #902: "Luopan" / "(Inclinometer)",
        /// "Carbuncle" / "(Zenith)", "Azure" / "(Tally)", the owner in the name's colour; a Trust's too, "Naji" / "(Bevel)",
        /// #1253). The owner's line comes out of the name's allowance, so a name that would wrap keeps one line fewer; a name
        /// left one line is cut to <see cref="OwnedNameWidth"/> with "..." ("Savanna Rara...", #1252), and an owner too long
        /// for its line is cut with "..".
        /// </summary>
        public static IReadOnlyList<string> TargetLines(TextMeasure measure, string name, string? owner, bool showGauge)
        {
            int maxLines = showGauge ? MaxLinesWithGauge : MaxLinesWithoutGauge;
            if (string.IsNullOrWhiteSpace(owner)) return WrapName(measure, name, NameWidth, LineIndent, maxLines);
            var lines = new List<string>(maxLines - 1 == 1
                ? [measure(name.Trim()) <= OwnedNameWidth ? name.Trim() : Truncate(measure, name.Trim(), OwnedNameWidth, "...")]
                : WrapName(measure, name, NameWidth, LineIndent, maxLines - 1));
            string ownerLine = $"({owner.Trim()})";
            float limit = NameWidth - lines.Count * LineIndent;
            lines.Add(measure(ownerLine) <= limit ? ownerLine : Truncate(measure, ownerLine, limit));
            return lines;
        }

        /// <summary>
        /// Where the target window draws its icon (<see cref="DrawIcon"/>): the top-left of the 16 x 16 <c>fontshp</c> cell
        /// in window pixels, above the frame's top-right corner, where the "?" sits in retail (local LandSandBoat, West
        /// Ronfaure, 2026-12-07, #907).
        /// </summary>
        public const float IconX = 88, IconY = -8;

        /// <summary>
        /// Draws the name plate's icon (<see cref="NamePlateStyle.Icon"/>: the new adventurer "?", away, mentor, the
        /// linkshell pearl...) at <see cref="IconX"/>, <see cref="IconY"/>, at full size. Retail shows the same single icon
        /// there as on the plate: the "?" for a new adventurer, the away face for a player who is away (#907).
        /// </summary>
        public static void DrawIcon(StockUiRenderer renderer, UiFont font, StockUiPlacement placement, NamePlateIcon icon, UiColor? tint = null)
        {
            if (icon == NamePlateIcon.None || (int)icon >= font.Group.Images.Count) return;
            var image = font.Group.Images[(int)icon];
            if (image.Parts.Length == 0) return;
            var at = IconPosition(placement);
            renderer.DrawImage(image, at.X, at.Y, placement.Scale, tint);
        }

        /// <summary>The screen point <see cref="DrawIcon"/> puts the icon's cell's top-left at: (<see cref="IconX"/>, <see cref="IconY"/>) scaled from the window's corner.</summary>
        public static Vector2 IconPosition(StockUiPlacement placement) =>
            new(placement.X + IconX * placement.Scale, placement.Y + IconY * placement.Scale);

        /// <summary>
        /// The lines the target window prints in <paramref name="font"/> (<see cref="TargetLines(TextMeasure, string, string?, bool)"/>):
        /// the name on up to <see cref="MaxLinesWithGauge"/> lines with the HP gauge, <see cref="MaxLinesWithoutGauge"/>
        /// without it, and a pet's owner on the last.
        /// </summary>
        public static IReadOnlyList<string> TargetLines(UiFont font, string name, string? owner, bool showGauge) =>
            TargetLines(text => font.MeasureWidth(text) * StockUiPartyWindow.TextScale, name, owner, showGauge);

        /// <summary>
        /// The owner the target window names under a player's pet (#902) or a Trust (#1253): the entity at its <see cref="WorldEntity.OwnerTargetIndex"/>
        /// when it is in the world with a name; null for anything else, or a pet whose owner is unknown or out of view.
        /// </summary>
        public static string? OwnerOf(WorldState world, WorldEntity target) =>
            target.Type is EntityType.Pet or EntityType.Trust && target.OwnerTargetIndex != 0
            && world.TryGetByTargetIndex(target.OwnerTargetIndex, out var owner) && owner is { Name.Length: > 0 }
                ? owner.Name : null;

        /// <summary>Measures text in layout pixels.</summary>
        public delegate float TextMeasure(ReadOnlySpan<char> text);

        /// <summary>
        /// Wraps a name the way the retail target window does (captures 2026-10-04, #258):
        /// <list type="bullet">
        /// <item>A name that fits in <paramref name="width"/> stays on one line.</item>
        /// <item>Otherwise the first line ends at the name's first break: "Synthesis" / "Focuser II", and "Door:" /
        /// "Chocobo" / "Stables" although "Door: Chocobo" is no wider than "Mewk Chorosap", which retail keeps whole.</item>
        /// <item>The rest is filled greedily, each line <paramref name="indent"/> narrower than the one before: "Jeuno
        /// Duty-" / "Free".</item>
        /// <item>A line can break at a space (dropped) or after a hyphen (kept). A piece with no break that fits is cut
        /// at the last character that fits.</item>
        /// <item>What does not fit on the last allowed line is cut with "..", as the one-line window did before.</item>
        /// </list>
        /// </summary>
        public static IReadOnlyList<string> WrapName(TextMeasure measure, string name, float width, float indent, int maxLines)
        {
            var lines = new List<string>(3);
            string rest = name.Trim();
            if (rest.Length == 0) return lines;
            if (maxLines < 1) maxLines = 1;

            for (int line = 0; rest.Length > 0; line++)
            {
                float limit = width - line * indent;
                if (measure(rest) <= limit)
                {
                    lines.Add(rest);
                    break;
                }
                if (line == maxLines - 1)
                {
                    lines.Add(Truncate(measure, rest, limit));
                    break;
                }

                int end = line == 0 ? FirstBreak(rest) : LastBreakThatFits(measure, rest, limit);
                if (end <= 0 || measure(rest.AsSpan(0, end).TrimEnd()) > limit) end = HardBreak(measure, rest, limit);
                lines.Add(rest[..end].TrimEnd());
                rest = rest[end..].TrimStart();
            }
            return lines;
        }

        /// <summary>The end of the first line-break opportunity: just before a space, or just after a hyphen.</summary>
        private static int FirstBreak(string text)
        {
            for (int i = 1; i < text.Length; i++)
            {
                if (text[i] == ' ') return i;
                if (text[i - 1] == '-') return i;
            }
            return 0;
        }

        /// <summary>The end of the last line-break opportunity whose line fits in <paramref name="limit"/>; 0 when none does.</summary>
        private static int LastBreakThatFits(TextMeasure measure, string text, float limit)
        {
            int best = 0;
            for (int i = 1; i < text.Length; i++)
            {
                bool opportunity = text[i] == ' ' || text[i - 1] == '-';
                if (!opportunity) continue;
                if (measure(text.AsSpan(0, i).TrimEnd()) > limit) break;
                best = i;
            }
            return best;
        }

        /// <summary>The longest prefix (at least one character) that fits in <paramref name="limit"/>.</summary>
        private static int HardBreak(TextMeasure measure, string text, float limit)
        {
            int end = 1;
            while (end < text.Length && measure(text.AsSpan(0, end + 1)) <= limit) end++;
            return end;
        }

        /// <summary>
        /// The longest prefix that fits with <paramref name="dots"/> after it (".." by default; the dots may overhang).
        /// </summary>
        private static string Truncate(TextMeasure measure, string text, float limit, string dots = "..")
        {
            for (int length = text.Length - 1; length > 0; length--)
            {
                if (measure(text.AsSpan(0, length)) <= limit) return string.Concat(text.AsSpan(0, length).TrimEnd(), dots);
            }
            return dots;
        }

        /// <summary>
        /// Locked on: draws the "targetlo" menu's overlay (windowps image 212: red corner brackets over the frame,
        /// "Locked" between two arrow key-tops along the bottom edge, glow bars at both sides) over the target window.
        /// </summary>
        public static void DrawLockOverlay(StockUiRenderer renderer, UiResourceLibrary library, StockUiPlacement placement)
        {
            if (!library.TryGetMenu("targetlo", out var locked)) return;
            float s = placement.Scale;
            foreach (var button in locked.Buttons)
            {
                foreach (var shape in button.Shapes)
                {
                    if (shape.Kind == 0 && library.TryGetImage(shape, out var image))
                    {
                        renderer.DrawImage(image, placement.X + button.X * s, placement.Y + button.Y * s, s);
                    }
                }
            }
        }

        /// <summary>Seconds per step of the target cursor's shading cycle.</summary>
        public const double CursorStepSeconds = 0.067;

        /// <summary>
        /// The target cursor: the "anc_s" cursor sprite (a diamond and an arrowhead) turned to point down, its tip at
        /// <paramref name="tip"/> (screen pixels), drawn at <paramref name="scale"/> screen pixels per layout pixel like
        /// the rest of the UI. Retail shades it through the group's six frames and back, about 67 ms a step (a 0.8 s
        /// cycle, measured from a capture, 2026-09-26); <paramref name="timestamp"/> is a Stopwatch timestamp.
        /// </summary>
        /// <summary>
        /// The frame of an animated cursor group ("anc_s" and its siblings) at a Stopwatch timestamp: the frames play
        /// forward then backward at <see cref="CursorStepSeconds"/> per step.
        /// </summary>
        public static UiImage SelectCursorFrame(UiElementGroup group, long timestamp)
        {
            int frames = group.Images.Count;
            int step = (int)(timestamp / (Stopwatch.Frequency * CursorStepSeconds) % (2 * frames));
            return group.Images[step < frames ? step : 2 * frames - 1 - step];
        }

        /// <summary>
        /// The small selector the party and alliance windows show beside the member the sub-target cursor is on (retail
        /// image-26, 2026-10-12): the menu cursor pointing right at half size (about 13 x 7 px), its tip at the row's left
        /// edge, level with the name.
        /// </summary>
        public static void DrawRowSelector(StockUiRenderer renderer, UiResourceLibrary library, Vector2 tip, float scale, long timestamp)
        {
            if (!library.TryGetGroup("anc_s", out var group) || group.Images.Count == 0) return;
            var image = SelectCursorFrame(group, timestamp);
            if (image.Parts.Length == 0) return;
            float right = float.MinValue, top = float.MaxValue, bottom = float.MinValue;
            foreach (var part in image.Parts)
            {
                right = Math.Max(right, Math.Max(part.TopRight.X, part.BottomRight.X));
                top = Math.Min(top, Math.Min(part.TopLeft.Y, part.TopRight.Y));
                bottom = Math.Max(bottom, Math.Max(part.BottomLeft.Y, part.BottomRight.Y));
            }
            float s = scale * RowSelectorScale;
            var transform = Matrix3x2.CreateTranslation(-right, -(top + bottom) * 0.5f) * Matrix3x2.CreateScale(s) * Matrix3x2.CreateTranslation(tip);
            renderer.DrawImage(image, transform);
        }

        public const float RowSelectorScale = 0.5f;

        public static void DrawCursor(StockUiRenderer renderer, UiResourceLibrary library, Vector2 tip, float scale, long timestamp, UiColor? tint = null)
        {
            if (!library.TryGetGroup("anc_s", out var group) || group.Images.Count == 0) return;
            var image = SelectCursorFrame(group, timestamp);
            if (image.Parts.Length == 0) return;

            // The authored sprite points right; its tip is the rightmost point, halfway down.
            float right = float.MinValue, top = float.MaxValue, bottom = float.MinValue;
            foreach (var part in image.Parts)
            {
                right = Math.Max(right, Math.Max(part.TopRight.X, part.BottomRight.X));
                top = Math.Min(top, Math.Min(part.TopLeft.Y, part.TopRight.Y));
                bottom = Math.Max(bottom, Math.Max(part.BottomLeft.Y, part.BottomRight.Y));
            }
            var transform = Matrix3x2.CreateTranslation(-right, -(top + bottom) * 0.5f) *
                            Matrix3x2.CreateRotation(MathF.PI / 2) *
                            Matrix3x2.CreateScale(scale) *
                            Matrix3x2.CreateTranslation(tip);
            renderer.DrawImage(image, transform, tint);
        }

        /// <summary>
        /// The status cursor's colour at the renderer's half scale, (250, 130, 58) on screen: retail's orange bracket, whose
        /// line pixels read 216-255 / 114-138 / 47-63 with a median of about (250, 130, 58) over a dark backdrop (retail under
        /// Ashita on local LandSandBoat, 1:1 at 1920 x 1080, Bastok Markets, 2026-12-13, #952; the maintainer's earlier
        /// estimate was about (248, 113, 43)). Drawn opaque.
        /// </summary>
        public static readonly UiColor StatusCursorColor = new(125, 65, 29, 0x80);

        /// <summary>
        /// The status cursor's box around a 24-px icon slot of the <c>buff</c> grid (layout px): a 2-px orange rectangle 34 x 34,
        /// from <see cref="StatusCursorLeft"/> left of the slot and <see cref="StatusCursorTop"/> above it, so it takes in the
        /// time left under the icon and overlaps its neighbours' edges (26-px pitch). Retail under Ashita on local LandSandBoat
        /// (1:1 at 1920 x 1080, Bastok Markets, 2026-12-13, #952), the icon slot at (144, 76) on the second row: the lines on
        /// columns 138-139 and 170-171 and rows 70-71 and 102-103. On the top row the top line falls under the help bar, which
        /// is drawn over it, so retail looks to have none there (the maintainer's 2026-12-08 captures).
        /// </summary>
        public const float StatusCursorWidth = 34, StatusCursorHeight = 34, StatusCursorLeft = 6, StatusCursorTop = 6, StatusCursorLine = 2;

        /// <summary>
        /// The selection cursor over status icon <paramref name="index"/> (keypad + twice, #952): retail's orange bracket around
        /// the icon and its time left, drawn before the help bar so the bar covers its top line on the first row; with
        /// <paramref name="pointer"/> (the selection has the keys), the small bronze selection pointer with its tip on the
        /// bracket's bottom-right corner, as the selected log carries it on its top-left corner (#1083).
        /// </summary>
        public static void DrawStatusCursor(StockUiRenderer renderer, UiMenuDefinition grid, StockUiPlacement placement, int index, bool pointer)
        {
            if (index < 0 || index >= grid.Buttons.Count) return;
            float s = placement.Scale;
            var slot = grid.Buttons[index];
            float x = placement.X + (slot.X - StatusCursorLeft) * s, y = placement.Y + (slot.Y - StatusCursorTop) * s;
            float w = StatusCursorWidth * s, h = StatusCursorHeight * s, t = StatusCursorLine * s;
            renderer.FillRect(x, y, w, t, StatusCursorColor);
            renderer.FillRect(x, y + h - t, w, t, StatusCursorColor);
            renderer.FillRect(x, y + t, t, h - 2 * t, StatusCursorColor);
            renderer.FillRect(x + w - t, y + t, t, h - 2 * t, StatusCursorColor);
            // Its tip on the bracket's outer bottom-right pixel (retail, 2026-12-13: (171, 103) for the bracket above).
            if (pointer) StockUiMenuWindow.DrawSelectionPointer(renderer, x + w - t, y + h - t, s);
        }

        /// <summary>
        /// The status icon of the first <paramref name="count"/> slots of the <c>buff</c> grid at <paramref name="placement"/> under
        /// the screen point (<paramref name="x"/>, <paramref name="y"/>), or -1 (#952, the mouse while the icons are selected).
        /// Each slot takes in half the gap to its neighbours, so the pointer moving along a row never falls between two icons.
        /// </summary>
        public static int StatusIconAt(UiMenuDefinition grid, StockUiPlacement placement, int count, float x, float y)
        {
            float s = placement.Scale;
            if (s <= 0) return -1;
            float lx = (x - placement.X) / s, ly = (y - placement.Y) / s;
            int slots = Math.Min(count, grid.Buttons.Count);
            for (int i = 0; i < slots; i++)
            {
                var slot = grid.Buttons[i];
                const float half = (StatusIconPitch - StatusIconSize) / 2f;
                if (lx >= slot.X - half && lx < slot.X + slot.Width + half && ly >= slot.Y - half && ly < slot.Y + slot.Height + half) return i;
            }
            return -1;
        }

        /// <summary>The <c>buff</c> grid's icon size and pitch (layout px).</summary>
        private const float StatusIconSize = 24, StatusIconPitch = 26;

        /// <summary>
        /// The screen rectangle the first <paramref name="count"/> status icon slots of the "buff" grid cover at a
        /// placement (all of them when <paramref name="count"/> is 0 or more than the grid has); the grid's authored
        /// frame is only a strip, the icons are its buttons. Falls back to the frame when the grid has no buttons.
        /// </summary>
        public static (float X, float Y, float Width, float Height) StatusGridExtent(UiMenuDefinition grid, StockUiPlacement placement, int count)
        {
            float s = placement.Scale;
            int slots = count <= 0 || count > grid.Buttons.Count ? grid.Buttons.Count : count;
            if (slots == 0) return (placement.X, placement.Y, grid.Frame.Width * s, grid.Frame.Height * s);
            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            for (int i = 0; i < slots; i++)
            {
                var slot = grid.Buttons[i];
                left = Math.Min(left, slot.X);
                top = Math.Min(top, slot.Y);
                right = Math.Max(right, slot.X + slot.Width);
                bottom = Math.Max(bottom, slot.Y + slot.Height);
            }
            return (placement.X + left * s, placement.Y + top * s, (right - left) * s, (bottom - top) * s);
        }

        /// <summary>
        /// The time left under a status icon (retail screenshot, 2026-10-07, 1:1): <c>fontshp</c> at 7/8, centred on the
        /// icon, its glyphs from about 19 px below the icon's top, so they overlap the icon's bottom edge and run 4 px below it.
        /// </summary>
        private const float DurationTextTop = 19;

        /// <summary>
        /// Draws the status icons on the "buff" grid. <paramref name="opacities"/> (one per icon, optional) fades the
        /// icons that blink before they expire, and <paramref name="durations"/> (one per icon, null for none) is the time
        /// left drawn under each (#17, <see cref="StockUiStatusBlink"/>).
        /// </summary>
        public static void DrawStatusIcons(StockUiRenderer renderer, StatusIconLibrary icons, UiMenuDefinition grid,
            StockUiPlacement placement, IReadOnlyList<ushort> statusIds, IReadOnlyList<float>? opacities = null,
            IReadOnlyList<string?>? durations = null, UiFont? font = null)
        {
            float s = placement.Scale;
            for (int i = 0; i < statusIds.Count && i < grid.Buttons.Count; i++)
            {
                if (!icons.TryGetIcon(statusIds[i], out DecodedTexture icon)) continue;
                var slot = grid.Buttons[i];
                float opacity = opacities != null && i < opacities.Count ? Math.Clamp(opacities[i], 0f, 1f) : 1f;
                var tint = opacity >= 1f ? Neutral : Neutral with { A = (byte)Math.Round(Neutral.A * opacity) };
                renderer.DrawTexture($"status:{statusIds[i]}", icon, placement.X + slot.X * s, placement.Y + slot.Y * s,
                    slot.Width * s, slot.Height * s, tint);
            }
            if (font == null || durations == null) return;
            float ts = s * StockUiPartyWindow.TextScale;
            for (int i = 0; i < statusIds.Count && i < grid.Buttons.Count && i < durations.Count; i++)
            {
                if (durations[i] is not { Length: > 0 } text) continue;
                var slot = grid.Buttons[i];
                float x = placement.X + (slot.X + slot.Width * 0.5f) * s - font.MeasureWidth(text) * ts * 0.5f;
                renderer.DrawText(font, text, x, placement.Y + (slot.Y + DurationTextTop) * s, ts);
            }
        }
    }
}

// src/Gordian.App/Graphics/StockUiNamePlates.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Network;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// An entity's overhead point projected to the screen: <paramref name="Screen"/> in pixels, its
    /// <paramref name="Depth"/> in front of the camera (yalms), which sizes the plate, and <paramref name="ClipDepth"/>, the
    /// depth-buffer value the plate is drawn at (null = drawn over everything).
    /// </summary>
    public readonly record struct NamePlateAnchor(uint ServerId, Vector2 Screen, float Depth, float? ClipDepth = null);

    /// <summary>
    /// Where the target's name plate was drawn this frame, so the target cursor can sit above it: the name's centre, the top of
    /// the plate (the stars' when they show) and the glyph height.
    /// </summary>
    public readonly record struct NamePlateBounds(Vector2 Center, float Top, float GlyphHeight);

    /// <summary>
    /// Draws the in-world name plates: each entity's name in the stock <c>fontshp</c> glyphs, with one status icon left of it,
    /// the two centred together on its overhead point (<see cref="EntityRenderer.OverheadAnchors"/>), coloured from the "ncol"
    /// group, and the job mastery stars above.
    /// <para>
    /// Size (#1021, both clients posed at the same eye in Bastok Mines on local LandSandBoat, 2026-12-10, 1920 x 1080): retail
    /// sizes a plate by its view depth alone, in screen pixels: neither the camera's field of view nor its aspect changes it
    /// (the same plate measured the same at 40, 57.5 and 80 degrees, and with the camera turned so the entity sat 37 degrees
    /// off the axis it took the size of its depth, not of its distance). The glyphs are 12.44 / depth + 0.111 times their font
    /// size in height, never more than 2.33 times (a plate nearer than about 5.6 yalms stops growing), with no lower limit (at
    /// 28 yalms they were 0.55 times, still drawn and not faded; GordianXI shrinks them more slowly past 19.5 yalms,
    /// <see cref="SoftFloorScale"/>), and 1.69 times as wide as tall: the whole plate, icon and
    /// stars included, is stretched sideways, which is why retail's pearl and seek orb look 1.7 : 1. Sizes scale with the
    /// screen height from 1080 (PROVISIONAL: only 1080 was measured), and players scale them with
    /// <c>/uilayout names &lt;n&gt;</c> (<see cref="StockUiLayout.NamePlateScale"/>).
    /// </para>
    /// <para>
    /// Each plate is a flat card at its entity's depth (<see cref="NamePlateAnchor.ClipDepth"/>), tested against the
    /// scene's depth buffer: walls and models in front cut it pixel by pixel, as retail does (a wall edge crossing the
    /// A.M.A.N. Liaison's name, in-game comparison 2026-09-29).
    /// </para>
    /// </summary>
    public static class StockUiNamePlates
    {
        /// <summary>
        /// A plate's glyph scale (screen pixels per font pixel, on a 1080-line screen) is <see cref="ScaleTimesDepth"/> / depth
        /// + <see cref="ScaleOffset"/>, capped at <see cref="MaxScale"/>: the line that fits retail's 9 px capitals at 7, 10, 14,
        /// 20 and 28 yalms (17, 12, 8-9, 6-7 and 5 px tall) and its names' widths, which shrink a little slower than 1 / depth
        /// (#1021). Pure 1 / depth left the far names about 15% narrower than retail's.
        /// </summary>
        public const float ScaleTimesDepth = 12.44f, ScaleOffset = 0.111f;

        /// <summary>The screen height the size constants are measured at.</summary>
        public const float ReferenceScreenHeight = 1080f;

        /// <summary>
        /// The largest glyph scale on a 1080-line screen: retail's capitals stay 21 px tall from about 5.6 yalms in (measured
        /// at 3, 4 and 5 yalms, #1021).
        /// </summary>
        public const float MaxScale = 2.33f;

        /// <summary>
        /// How much wider than tall retail draws a plate: the name, the icon and the stars (#1021: 1.66-1.75 on every plate
        /// measured, 1.69 where the glyphs are largest). It is the aspect retail's 3D projection assumes at 1920 x 1080 (1.685, fx / fy 1.0547 on a 16:9 screen, #746), *inference* that it is the same value; PROVISIONAL whether it follows the screen's aspect: only 16:9 was measured.
        /// </summary>
        public const float WidthStretch = 1.69f;

        /// <summary>
        /// How far below the overhead point retail centres the name, in font pixels (of the height scale): 15-16 px at the
        /// 2.33 cap (2.5-5.5 yalms), 12 at 7 yalms, 6 at 14, the same share of the size at every depth, so it is placement,
        /// not a lower point in the world (#1021).
        /// </summary>
        public const float NameDrop = 6.3f;

        /// <summary>Half a texel trimmed from each glyph and icon so bilinear scaling does not pick up neighbouring atlas cells.</summary>
        private const float GlyphTexelInset = 0.5f;

        /// <summary>Plates nearer the camera than this (yalms) are skipped: the local player's own in first person.</summary>
        public const float NearestDepth = 1.0f;

        /// <summary>S2C 0x067 mode 2 <c>NameFlags</c> bit 2: the player is under Level Sync (LandSandBoat <c>char_sync.cpp</c>).</summary>
        private const uint LevelSyncNameFlag = 0x04;

        /// <summary>
        /// Font pixels between the icon's cell and the name (before <see cref="WidthStretch"/>): retail leaves 8.4-8.9 between
        /// the "?" icon's ink and the name's, where 2 left 6.9-7.2 (#1021).
        /// </summary>
        public const float IconGap = 3.5f;

        /// <summary>
        /// Between the name's centre and the target cursor's tip, as a share of the line height (about 0.75 of the name's
        /// glyph height, measured from the Raven / Marine Dhalmel / Island Rarab screenshots, 2026-09-29).
        /// </summary>
        public const float CursorGapShare = 0.75f;

        /// <summary>The small job mastery star: a 16 x 16 cell in the top-left block of <c>ustatsHD</c>.</summary>
        private const float SmallStarX = 112, SmallStarY = 16, SmallStarSize = 16;

        /// <summary>
        /// The job mastery stars, in font pixels from the name's top (#1021, retail Fathom and Caliper at 3-5 yalms): the large
        /// star's 16 px cell starts <see cref="StarsHeight"/> above it, its ink ending 5.2 above the capitals; the small stars
        /// are drawn <see cref="SmallStarDrawSize"/> square, their centres <see cref="SmallStarOffset"/> either side of the
        /// large one's, with their ink ending about where the large star's does.
        /// </summary>
        private const float StarsHeight = 19, SmallStarDrawSize = 8, SmallStarOffset = 12.5f, SmallStarTop = 12.3f;

        /// <summary>fontshp image of the large star (ustatsHD (192, 64)).</summary>
        private const int LargeStarGlyph = 138;

        /// <summary>The ncol colours, used when the group is missing (half scale, read from the DAT).</summary>
        private static readonly UiColor[] FallbackColors =
        {
            new(127, 127, 127, 127), new(96, 127, 127, 127), new(96, 96, 127, 127), new(64, 96, 127, 127),
            new(96, 127, 96, 127), new(127, 127, 96, 127), new(127, 64, 64, 127), new(127, 64, 127, 127),
            new(127, 96, 64, 127), new(64, 64, 64, 127),
        };

        /// <summary>
        /// Below this height scale a plate shrinks more slowly than retail's (<see cref="ScaleFor"/>): from about 19.5 yalms
        /// on 1080 lines. **Differs from retail:** the fontshp bitmap glyphs shrunk under about 0.75 shimmer badly on the
        /// stock UI's bilinear, unmipped sampler as the camera or the entity moves, since the scale changes a little each
        /// frame (the maintainer's Windows test of #1021, 2026-12-11). A hard floor read as plates growing with distance; a
        /// soft floor was the best of the fixes tried.
        /// </summary>
        public const float SoftFloorScale = 0.75f;

        /// <summary>
        /// Glyph scale (screen pixels per font pixel, the height; the width is <see cref="WidthStretch"/> times it) of a plate
        /// at <paramref name="depth"/> yalms on a screen <paramref name="screenHeight"/> pixels tall: retail's size for that
        /// depth, capped, down to <see cref="SoftFloorScale"/>; below it the square root of the share of the floor, so far
        /// plates keep shrinking, more slowly than retail's (28 yalms: 0.65 against retail's 0.56; 50: 0.52 against 0.36).
        /// Then times the player's size setting.
        /// </summary>
        public static float ScaleFor(float depth, float screenHeight, float sizeMultiplier = 1.0f)
        {
            float retail = Math.Min(ScaleTimesDepth / Math.Max(depth, NearestDepth) + ScaleOffset, MaxScale);
            float s = retail >= SoftFloorScale ? retail : SoftFloorScale * MathF.Sqrt(retail / SoftFloorScale);
            return s * (screenHeight / ReferenceScreenHeight) * sizeMultiplier;
        }

        /// <summary>A name colour from the "ncol" group (the corner colour of its image), or the fallback table.</summary>
        public static UiColor ColorOf(UiResourceLibrary library, NamePlateColor color)
        {
            int index = (int)color;
            if (library.TryGetGroup("ncol", out var group) && index < group.Images.Count && group.Images[index].Parts.Length > 0)
            {
                return group.Images[index].Parts[0].ColorTopLeft;
            }
            return FallbackColors[Math.Clamp(index, 0, FallbackColors.Length - 1)];
        }

        /// <summary>How much larger the plates of <see cref="MagnifiedPlates"/> are drawn (#356 rounds 1-2).</summary>
        public const float SubTargetScale = 2.0f;

        /// <summary>
        /// The plates drawn at <see cref="SubTargetScale"/> while the sub-target cursor is up (#356, the maintainer's retail
        /// checks, TESTING-2026-11-12 D1 / D2): the entity under the cursor, for any action, and every entity its AoE circle
        /// would affect (your party for a party action, the monsters inside for an enemy one); never your own plate.
        /// </summary>
        public static HashSet<uint> MagnifiedPlates(CharacterSession session)
        {
            var ids = new HashSet<uint>();
            if (session.ActionService.SubTargeting is not { } picking) return ids;
            ids.Add(picking.Current.ServerId);
            foreach (var affected in session.ActionService.AreaOfEffectTargets()) ids.Add(affected.ServerId);
            ids.Remove(session.LocalPlayer.ServerId);
            return ids;
        }

        [ThreadStatic] private static List<NamePlateAnchor>? t_ordered;
        [ThreadStatic] private static List<uint>? t_claimGroup;
        private static readonly Comparison<NamePlateAnchor> FarToNear = static (a, b) => b.Depth.CompareTo(a.Depth);

        /// <summary>
        /// Draws every plate far to near and returns where the target's went (null when it has none on screen).
        /// </summary>
        public static NamePlateBounds? Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font,
            CharacterSession session, IReadOnlyList<NamePlateAnchor> anchors, IReadOnlyCollection<uint> ownPartyIds,
            uint width, uint height, float sizeMultiplier = 1.0f) => Draw(renderer, library, font, session, anchors, ownPartyIds, width, height, out _, sizeMultiplier);

        /// <summary>As <see cref="Draw(StockUiRenderer, UiResourceLibrary, UiFont, CharacterSession, IReadOnlyList{NamePlateAnchor}, IReadOnlyCollection{uint}, uint, uint, float)"/>, also returning the sub-target's plate (#240).</summary>
        public static NamePlateBounds? Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font,
            CharacterSession session, IReadOnlyList<NamePlateAnchor> anchors, IReadOnlyCollection<uint> ownPartyIds,
            uint width, uint height, out NamePlateBounds? subTarget, float sizeMultiplier = 1.0f)
        {
            subTarget = null;
            if (anchors.Count == 0) return null;
            // Scratch lists kept per thread and reused each frame (#724).
            var ordered = t_ordered ??= new List<NamePlateAnchor>();
            ordered.Clear();
            for (int i = 0; i < anchors.Count; i++) ordered.Add(anchors[i]);
            ordered.Sort(FarToNear);

            uint localId = session.LocalPlayer.ServerId;
            var claimGroup = ClaimGroup(session);
            uint targetId = session.ActionService.CurrentTarget?.ServerId ?? 0;
            uint subTargetId = session.ActionService.SubTargeting?.Current.ServerId ?? 0;
            var magnified = MagnifiedPlates(session);
            // A stage zone, or the session's own zone after 0x34 remade the scene's actors (#614).
            bool inStageZone = session.World.EventZoneId != 0 || session.World.EventActorsRemade;

            NamePlateBounds? target = null;
            foreach (var anchor in ordered)
            {
                if (anchor.Depth < NearestDepth) continue;
                if (!session.World.TryGetByServerId(anchor.ServerId, out var entity) || entity == null) continue;

                var flags = FlagsOf(session, entity);
                if (!NamePlateStyle.ShowsName(entity, flags, inStageZone)) continue;

                var color = ColorOf(library, NamePlateStyle.Color(entity, flags, localId, ownPartyIds, claimGroup));
                var (icon, iconTint) = IconOf(session, entity, flags);

                var bounds = DrawPlate(renderer, font, entity.Name, anchor, color, icon, iconTint,
                    (flags & NamePlateFlags.JobMaster) != 0, width, height,
                    magnified.Contains(entity.ServerId) ? sizeMultiplier * SubTargetScale : sizeMultiplier);
                if (bounds is { } drawn && entity.ServerId == targetId) target = drawn;
                if (bounds is { } drawnSub && subTargetId != 0 && entity.ServerId == subTargetId) subTarget = drawnSub;
            }
            return target;
        }

        /// <summary>
        /// Everyone whose claim counts as yours (party and alliance), for <see cref="NamePlateStyle.Color"/>: a list kept
        /// per thread and refilled on each call (#724).
        /// </summary>
        public static IReadOnlyCollection<uint> ClaimGroup(CharacterSession session)
        {
            var claimGroup = t_claimGroup ??= new List<uint>();
            claimGroup.Clear();
            foreach (var member in session.Party.Members) claimGroup.Add(member.ServerId);
            return claimGroup;
        }

        /// <summary>
        /// The name plate flags of an entity as its plate and the target window read them: the local player's own come from
        /// S2C 0x037 as well, and show the link-dead circle while the server has stopped answering (#235).
        /// </summary>
        public static NamePlateFlags FlagsOf(CharacterSession session, WorldEntity entity)
        {
            if (entity.ServerId != session.LocalPlayer.ServerId) return entity.NamePlate;
            var flags = session.LocalPlayer.NamePlate | entity.NamePlate;
            if (session.NetworkManager.IsConnectionLost) flags |= NamePlateFlags.LinkDead;
            return flags;
        }

        /// <summary>
        /// The one icon beside an entity's name (<see cref="NamePlateStyle.Icon"/>) and its tint: the linkshell pearl takes
        /// the linkshell colour (<see cref="PearlTint"/>), every other icon none.
        /// </summary>
        public static (NamePlateIcon Icon, UiColor? Tint) IconOf(CharacterSession session, WorldEntity entity, NamePlateFlags flags)
        {
            bool isLocal = entity.ServerId == session.LocalPlayer.ServerId;
            byte gmLevel = isLocal ? session.LocalPlayer.GmLevel : (entity as PlayerEntity)?.GmLevel ?? 0;
            var icon = NamePlateStyle.Icon(flags, gmLevel, (entity.SyncNameFlags & LevelSyncNameFlag) != 0);
            if (icon != NamePlateIcon.Linkshell) return (icon, null);
            var (r, g, b) = isLocal ? session.LocalPlayer.LinkshellColor
                : entity is PlayerEntity p ? (p.LsColorR, p.LsColorG, p.LsColorB) : ((byte)0x80, (byte)0x80, (byte)0x80);
            return (icon, PearlTint(r, g, b));
        }

        /// <summary>
        /// The linkshell pearl's tint: the entity update's colour bytes used as they are, as a half-scale UI colour
        /// (0x80 = the texture unchanged, 0xFF about double). The pearl art is mid grey, so halving them first came out
        /// at less than half retail's brightness; retail samples 2.1-2.6 times the halved result (in-game comparison,
        /// 2026-09-29). LandSandBoat sends each 4-bit channel as (c &lt;&lt; 4) + 15 (packets/char_update.cpp).
        /// </summary>
        public static UiColor PearlTint(byte r, byte g, byte b) => new(r, g, b, 0x80);

        /// <summary>
        /// Draws one plate, its icon and name together centred on the anchor; null when it lies off screen.
        /// </summary>
        public static NamePlateBounds? DrawPlate(StockUiRenderer renderer, UiFont font, string name, NamePlateAnchor anchor,
            UiColor color, NamePlateIcon icon, UiColor? iconTint, bool jobMaster, uint width, uint height, float sizeMultiplier = 1.0f)
        {
            var at = Layout(anchor, font.MeasureWidth(name), font.LineHeight, icon != NamePlateIcon.None, jobMaster, height, sizeMultiplier);
            float s = at.Scale, top = at.NameTop, left = at.NameLeft, groupLeft = at.GroupLeft;
            if (left + at.NameWidth < 0 || groupLeft > width || top + at.LineHeight < 0 || at.Bounds.Top > height) return null;

            renderer.TexelInset = GlyphTexelInset;
            renderer.Depth = anchor.ClipDepth;
            renderer.WidthScale = WidthStretch;
            if (icon != NamePlateIcon.None && (int)icon < font.Group.Images.Count)
            {
                var image = font.Group.Images[(int)icon];
                if (image.Parts.Length > 0) renderer.DrawImage(image, groupLeft, top, s, iconTint);
            }

            renderer.DrawText(font, name, left, top, s, color);

            if (jobMaster) DrawStars(renderer, font, anchor.Screen.X, top, s);
            renderer.WidthScale = 1f;
            renderer.TexelInset = 0;
            renderer.Depth = null;

            return at.Bounds;
        }

        /// <summary>
        /// Where a plate's parts go, in screen pixels: <paramref name="Scale"/> (the height scale), the icon's left edge
        /// (<paramref name="GroupLeft"/>; the name's when there is no icon), the name's left edge, top and width, the line
        /// height, and the bounds the target cursor reads.
        /// </summary>
        public readonly record struct PlateLayout(float Scale, float GroupLeft, float NameLeft, float NameTop, float NameWidth, float LineHeight, NamePlateBounds Bounds);

        /// <summary>
        /// Lays out a plate whose name is <paramref name="nameFontWidth"/> font pixels wide: retail's size for the anchor's
        /// depth, stretched sideways by <see cref="WidthStretch"/>, the icon and the name centred together on the anchor and
        /// the name's centre <see cref="NameDrop"/> below it (#1021).
        /// </summary>
        public static PlateLayout Layout(NamePlateAnchor anchor, float nameFontWidth, float lineFontHeight, bool hasIcon, bool jobMaster,
            float screenHeight, float sizeMultiplier = 1.0f)
        {
            float s = ScaleFor(anchor.Depth, screenHeight, sizeMultiplier);
            float sx = s * WidthStretch;
            float textWidth = nameFontWidth * sx;
            float lineHeight = lineFontHeight * s;
            float iconWidth = hasIcon ? (16 + IconGap) * sx : 0;
            // Retail centres the icon and the name together, not the name alone (#1021: the "?" plates' stars, centred on the
            // entity, sit over the gap between the icon and the name).
            float groupLeft = anchor.Screen.X - (iconWidth + textWidth) * 0.5f;
            float top = anchor.Screen.Y - lineHeight * 0.5f + NameDrop * s;
            float starHeight = jobMaster ? StarsHeight * s : 0;
            var bounds = new NamePlateBounds(new Vector2(anchor.Screen.X, top + lineHeight * 0.5f), top - starHeight, lineHeight);
            return new PlateLayout(s, groupLeft, groupLeft + iconWidth, top, textWidth, lineHeight, bounds);
        }

        /// <summary>
        /// Job mastery: a large star centred over the entity between two small ones (a retail capture of Cybin; the sizes and
        /// places measured in #1021). The large star is an image, stretched by the renderer's <see cref="StockUiRenderer.WidthScale"/>
        /// (set to <see cref="WidthStretch"/>); the small stars are texture rectangles, which it does not reach, so their width
        /// is stretched here.
        /// </summary>
        private static void DrawStars(StockUiRenderer renderer, UiFont font, float centerX, float nameTop, float s)
        {
            float sx = s * WidthStretch;
            float bigTop = nameTop - StarsHeight * s;
            if (LargeStarGlyph < font.Group.Images.Count && font.Group.Images[LargeStarGlyph].Parts.Length > 0)
            {
                // fontshp icons are authored from y -2 to 14; lift by their own offset so the cell starts at bigTop.
                renderer.DrawImage(font.Group.Images[LargeStarGlyph], centerX - 8 * sx, bigTop + 2 * s, s);
            }
            float smallWidth = SmallStarDrawSize * sx, smallHeight = SmallStarDrawSize * s;
            float smallTop = nameTop - SmallStarTop * s;
            var white = new UiColor(0x80, 0x80, 0x80, 0x80);
            renderer.DrawTextureRect("ustatsHD", SmallStarX, SmallStarY, SmallStarSize, SmallStarSize,
                centerX - SmallStarOffset * sx - smallWidth * 0.5f, smallTop, smallWidth, smallHeight, white);
            renderer.DrawTextureRect("ustatsHD", SmallStarX, SmallStarY, SmallStarSize, SmallStarSize,
                centerX + SmallStarOffset * sx - smallWidth * 0.5f, smallTop, smallWidth, smallHeight, white);
        }
    }
}

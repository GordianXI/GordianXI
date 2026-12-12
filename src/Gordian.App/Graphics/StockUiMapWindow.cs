// src/Gordian.App/Graphics/StockUiMapWindow.cs
using System;
using System.Diagnostics;
using System.Numerics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Events;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the Map window's map (#23, <see cref="StockUiMap"/>): the zone map's texture covering the whole window at the open
    /// window's zoom (1 = the map's shorter side fits the window, the rest runs off the edges; up to
    /// <see cref="StockUiMap.MaxZoom"/>) around its centre point, with the help bar "Map" / the zone's name over it (round 1
    /// captures image-4 and image-5, 2026-10-25: the map fills the 2560 x 1440 window behind the help bar and the chat). The
    /// <c>map0</c> list draws over it like any menu. The zone's home points show on it as the event map's pale-blue
    /// <c>maphp</c> crystal, without a label, on the maps with a calibrated scale (<see cref="ZoneMapProjection.ScaleOf"/>;
    /// maintainer's request, round 1 of #168: retail shows them; every home point of the zone is drawn, registered or not,
    /// as retail does: the maintainer's check, round 2), with the survival guides' <c>mapsg</c> book (#479), each on the floor
    /// it stands on (#481).
    /// <para>
    /// <b>As retail opens it (#1030; retail on local LSB, 2026-12-10, West Ronfaure and Southern San d'Oria, 1920 x 1080 at
    /// UI 1:1).</b> The map lies over the scene, which shows through faintly: a least-squares fit of two screenshots with the
    /// camera turned between them, each beside the scene alone, against the map image gives the screen as 0.474 x the map
    /// image + 0.056 x the scene, per channel alike (rms 1.1 of 255), so the scene is darkened to <see cref="SceneLevel"/>
    /// and the map drawn over it at <see cref="MapAlpha"/>; the name plates show through as they do in retail. The window
    /// opens at <see cref="StockUiMap.OpeningZoom"/> with the character at <see cref="StockUiMap.AnchorX"/> /
    /// <see cref="StockUiMap.AnchorY"/>. The character's grid square is written under the help bar's title box ("(G-9)",
    /// <see cref="GridX"/>). The character is <c>keytops3</c> #159: the <c>marker</c> texture's red ball with a red
    /// <c>btwait</c> arrow on its right, turned to the character's heading (retail's points east at heading 0), blinking
    /// (<see cref="PulseSeconds"/>). The compass is not drawn while the window is open (retail).
    /// </para>
    /// <para>
    /// <b>Markers (#1029, <see cref="StockUiMapMarkers"/>).</b> While the Markers list is open, each placed marker of the page
    /// shown is its slot's ball (<c>keytops3</c> #150 / #152, 12 px) centred on its point with its name in the menu font to
    /// its right (<see cref="MarkerNameX"/>); a marker being placed is its ball alone, and the help bar's title is empty
    /// meanwhile ("Markers" over the list and the slot's options).
    /// </para>
    /// <para>
    /// <b>Beyond retail</b> (maintainer's request, round 2, 2026-10-26): the map can be panned a margin past each edge, the
    /// help bar's height (<see cref="Margin"/>), with black behind it, so the grid letters along the map's top edge come out
    /// from under the help bar. Retail stops the map at the window's edge, the help bar over the letters.
    /// </para>
    /// </summary>
    public static class StockUiMapWindow
    {
        /// <summary>The scene's brightness under the map: 0.056 of the screen's / (1 - <see cref="MapAlpha"/>) (#1030 fit).</summary>
        public const float SceneLevel = 0.106f;

        /// <summary>The map image's opacity over the darkened scene: the fit's 0.474 (#1030), as a vertex alpha byte (0x80 = 1).</summary>
        public const byte MapAlpha = 0x3D;

        private static readonly UiColor MapColor = new(0x80, 0x80, 0x80, MapAlpha);

        /// <summary>The space between the help bar's bottom edge and the map's top edge when panned up to it, layout px.</summary>
        private const float MarginGap = 4;

        /// <summary>
        /// The grid square's left edge and its text's top below the help bar's bottom edge, layout px, and the text's scale:
        /// retail's "(G-9)" runs from x 16, its glyphs (the compass line's size) from 5 px under the bar (2026-12-10; the
        /// text's cell starts 2 px above its glyphs).
        /// </summary>
        public const float GridX = 16, GridGap = 3;

        /// <summary>The character's marker (<c>keytops3</c> #159: the red ball centred on its origin, the arrow pointing east).</summary>
        public const int PlayerImage = 159;

        /// <summary>
        /// The character's marker blinks (#1030; a 30 fps recording of retail's map, West Ronfaure, 2026-12-10, the marker's
        /// red read every frame): every 23 frames (<see cref="PulseSeconds"/>) it stays full for 9 (<see cref="PulseHold"/>),
        /// fades out to nothing over 7 and comes back over 7, straight lines both ways.
        /// </summary>
        public const float PulseSeconds = 23f / 30f, PulseHold = 9f / 30f;

        /// <summary>
        /// A marker's name: its left edge right of the point and its scale. Retail's "Camp" (2026-12-10, measured against
        /// GordianXI's at the same zoom): its glyphs from 11 px right of the ball's centre, 29 px wide where the menu font at
        /// full size is 32, centred on the ball, in a lavender grey of about (169, 166, 182) (<see cref="MarkerNameColor"/>).
        /// </summary>
        public const float MarkerNameX = 9, MarkerNameScale = 0.9f;

        /// <summary>The marker name's tint (#1029): retail's (169, 166, 182) over the white font, in vertex colour (0x80 = 1).</summary>
        private static readonly UiColor MarkerNameColor = new(0x57, 0x55, 0x5E, 0x80);

        /// <summary>The ball images' centre in their cell (the <c>marker</c> cell drawn from 2,2 to 14,14).</summary>
        private const float BallCentre = 8;

        /// <summary>How close to the window's edge a marker being placed may come before the map scrolls after it, as a share of the window.</summary>
        private const float PlacingEdge = 0.1f;

        /// <param name="player">The character's world x / z and heading (wire radians, 0 east, clockwise) when it stands on the zone and floor shown (#481), else null.</param>
        /// <param name="grid">The character's grid square ("G-9"), written under the help bar; null for none.</param>
        /// <param name="markerList">The open Markers list, whose page's markers are drawn (#1029); null when it is closed.</param>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu map,
            DecodedTexture? texture, string zoneName, float scale, uint width, uint height, ZoneMapOrigin? origin = null,
            (float X, float Z, float Heading)? player = null, string? grid = null, StockUiOpenMenu? markerList = null, long? timestamp = null)
        {
            if (texture != null && texture.Width > 0 && texture.Height > 0 && width > 0 && height > 0)
            {
                float? mapScale = origin != null ? ZoneMapProjection.ScaleOf(map.MapZone, map.MapNumber) : null;
                float margin = Margin(library, scale, width, height);
                float cover = Math.Max(width / (float)texture.Width, height / (float)texture.Height) * map.MapZoom;
                if (map.MapFocus is { } focus)
                {
                    map.MapFocus = null;
                    Focus(map, focus.U, focus.V, texture.Width, texture.Height, cover, width, height);
                }
                if (map.MarkerPlacing is { } placing) KeepInView(map, placing.U, placing.V, texture.Width, texture.Height, cover, width, height);
                var (x, y, w, h) = Placement(map, texture.Width, texture.Height, width, height, margin);
                renderer.DrawScreenTint(width, height, new Vector3(SceneLevel));
                renderer.DrawTexture("zonemap:" + texture.Source, texture, x, y, w, h, MapColor);
                float px = w / texture.Width, py = h / texture.Height;
                if (origin is { } o && mapScale is float s)
                {
                    DrawPoints(renderer, HomePoints.InZone(map.MapZone), EventMapPin.HomePoint, map.MapNumber, o, s, x, y, px, py, scale);
                    DrawPoints(renderer, SurvivalGuides.InZone(map.MapZone), EventMapPin.SurvivalGuide, map.MapNumber, o, s, x, y, px, py, scale);
                    if (player is { } me && library.TryGetGroup(StockUiMapMarkers.LabelGroup, out var keytops) && keytops.Images.Count > PlayerImage)
                    {
                        var (u, v) = ZoneMapProjection.ToMap(o, s, me.X, me.Z);
                        renderer.DrawImage(keytops.Images[PlayerImage], PlayerTransform(x + u * px, y + v * py, me.Heading, scale), new UiColor(0x80, 0x80, 0x80, PulseAlpha(timestamp ?? Stopwatch.GetTimestamp())));
                    }
                }
                if (markerList != null) DrawMarkers(renderer, library, font, map, markerList, x, y, px, py, scale);
            }
            string? title = map.MarkerPlacing != null ? string.Empty : markerList != null ? StockUiMapMarkers.Title : StockUiMap.Title;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, logFont, title, zoneName, scale, width, height);
            if (grid != null && StockUiHelpBar.OnScreenBottom(library, renderer.ScaleOf(StockUiWindowIds.HelpBar, scale), width, height) is float bar)
            {
                renderer.DrawText(font, Gordian.Engine.Macros.ChatTextTokens.MapPosition(grid), GridX * scale, bar + GridGap * scale, scale * StockUiCompass.TextScale);
            }
        }

        /// <summary>A slot's ball left of its text (its cell's origin from the slot's top left) and the name's left edge, layout px (retail 2026-12-10).</summary>
        public const float SlotBallX = -1, SlotBallY = -2, SlotNameX = 15;

        /// <summary>The width a slot's name or the field typing it may take, layout px (the 88 px slot less the ball and the rounded end).</summary>
        public const float SlotNameWidth = 68;

        /// <summary>
        /// The Markers list's content over its <c>mapv3</c> frame (#1029): each slot's ball (dark while empty, pale once
        /// placed; purple on page 1, green on page 2), its name in the menu font (white; italic, as retail's "Camp"), the field
        /// typing a name in the slot itself (the log font, upright, with its caret, as the equipment sets' Change Name), and
        /// the page arrows either side of the first slot (the pages wrap, so both always show).
        /// </summary>
        public static void DrawMarkerList(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu list,
            StockUiPlacement placement, long timestamp)
        {
            float s = placement.Scale;
            var definition = list.Menu;
            library.TryGetGroup(StockUiMapMarkers.LabelGroup, out var keytops);
            int first = list.MarkerPage * StockUiMapMarkers.SlotsPerPage;
            var edit = list.MarkerNameEdit;
            for (int b = 1; b <= StockUiMapMarkers.SlotsPerPage; b++)
            {
                if (definition.FindButton(b) is not { } button) continue;
                int slot = first + b - 1;
                var marker = list.MarkerAt(slot);
                float bx = placement.X + button.X * s, by = placement.Y + button.Y * s;
                if (keytops != null && StockUiMapMarkers.BallImage(slot, marker.Placed) is int ball && ball < keytops.Images.Count)
                {
                    renderer.DrawImage(keytops.Images[ball], bx + SlotBallX * s, by + SlotBallY * s, s);
                }
                float nx = bx + SlotNameX * s;
                renderer.SetClip(nx, by, SlotNameWidth * s, button.Height * s);
                if (edit != null && edit.Slot == slot)
                {
                    float ty = by + (button.Height * s - StockUiLogFont.CellHeight * s) * 0.5f;
                    StockUiTextFieldView.Draw(renderer, font, logFont, edit.Field, nx, ty, s, timestamp, SlotNameWidth - StockUiEquipSets.CaretWidth);
                }
                else if (marker.Name.Length > 0)
                {
                    renderer.DrawText(font, marker.Name, nx, by + (button.Height * s - font.LineHeight * s) * 0.5f, s);
                }
                renderer.ClearClip();
            }
            StockUiMenuWindow.DrawPageArrows(renderer, library, definition, placement, StockUiMapMarkers.PreviousPageButton, StockUiMapMarkers.NextPageButton);
        }

        /// <summary>
        /// Where the character's marker image goes: scaled to the UI, turned by the heading (wire radians: 0 east, clockwise on a
        /// north-up map, which is clockwise on the screen too, so the image's eastward arrow points the way the character
        /// faces) and moved to its point on the map.
        /// </summary>
        public static Matrix3x2 PlayerTransform(float x, float y, float heading, float scale) =>
            Matrix3x2.CreateScale(scale) * Matrix3x2.CreateRotation(heading) * Matrix3x2.CreateTranslation(x, y);

        /// <summary>
        /// Whether the open Markers <paramref name="list"/> draws slot <paramref name="slot"/>'s <paramref name="marker"/> on
        /// <paramref name="map"/>: a placed marker of the page shown, on the map shown, and not the one being placed (that one
        /// is drawn where it is now).
        /// </summary>
        public static bool ShowsMarker(StockUiOpenMenu map, StockUiOpenMenu list, int slot, StockUiMapMarker marker) =>
            marker.Placed && marker.Map == map.MapNumber && slot / StockUiMapMarkers.SlotsPerPage == list.MarkerPage && map.MarkerPlacing?.Slot != slot;

        /// <summary>The character marker's alpha byte at <paramref name="timestamp"/>: full, then out and back in a straight line (<see cref="PulseSeconds"/>).</summary>
        public static byte PulseAlpha(long timestamp)
        {
            float t = (float)((double)timestamp / Stopwatch.Frequency % PulseSeconds);
            float fade = (PulseSeconds - PulseHold) * 0.5f;
            float level = t < PulseHold ? 1 : t < PulseHold + fade ? 1 - (t - PulseHold) / fade : (t - PulseHold - fade) / fade;
            return (byte)Math.Round(0x80 * Math.Clamp(level, 0, 1));
        }

        /// <summary>The page's placed markers on the map shown (and the one being placed): the slot's ball and its name.</summary>
        private static void DrawMarkers(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiOpenMenu map, StockUiOpenMenu list,
            float x, float y, float px, float py, float scale)
        {
            if (!library.TryGetGroup(StockUiMapMarkers.LabelGroup, out var keytops)) return;
            int first = list.MarkerPage * StockUiMapMarkers.SlotsPerPage;
            for (int slot = first; slot < first + StockUiMapMarkers.SlotsPerPage; slot++)
            {
                var marker = list.MarkerAt(slot);
                if (!ShowsMarker(map, list, slot, marker)) continue;
                float mx = x + marker.U * px, my = y + marker.V * py;
                DrawBall(renderer, keytops, StockUiMapMarkers.BallImage(slot, placed: true), mx, my, scale);
                if (marker.Name.Length > 0)
                {
                    float ns = scale * MarkerNameScale;
                    renderer.DrawText(font, marker.Name, mx + MarkerNameX * scale, my - font.LineHeight * ns * 0.5f, ns, MarkerNameColor);
                }
            }
            if (map.MarkerPlacing is { } placing && placing.Map == map.MapNumber)
            {
                DrawBall(renderer, keytops, StockUiMapMarkers.BallImage(placing.Slot, placed: true), x + placing.U * px, y + placing.V * py, scale);
            }
        }

        private static void DrawBall(StockUiRenderer renderer, UiElementGroup keytops, int image, float x, float y, float scale)
        {
            if (image < keytops.Images.Count) renderer.DrawImage(keytops.Images[image], x - BallCentre * scale, y - BallCentre * scale, scale);
        }

        /// <summary>Scrolls the map so map point (<paramref name="u"/>, <paramref name="v"/>) stands at retail's opening anchor.</summary>
        public static void Focus(StockUiOpenMenu map, float u, float v, int textureWidth, int textureHeight, float cover, uint width, uint height)
        {
            float w = textureWidth * cover, h = textureHeight * cover;
            map.SetMapCenter(u / textureWidth + (0.5f - StockUiMap.AnchorX) * width / w, v / textureHeight + (0.5f - StockUiMap.AnchorY) * height / h);
        }

        /// <summary>Scrolls the map after a marker being placed that nears the window's edge, so it stays in view.</summary>
        public static void KeepInView(StockUiOpenMenu map, float u, float v, int textureWidth, int textureHeight, float cover, uint width, uint height)
        {
            float w = textureWidth * cover, h = textureHeight * cover;
            float sx = width * 0.5f + (u / textureWidth - map.MapCenterX) * w, sy = height * 0.5f + (v / textureHeight - map.MapCenterY) * h;
            float minX = width * PlacingEdge, maxX = width * (1 - PlacingEdge), minY = height * PlacingEdge, maxY = height * (1 - PlacingEdge);
            float dx = sx < minX ? sx - minX : sx > maxX ? sx - maxX : 0;
            float dy = sy < minY ? sy - minY : sy > maxY ? sy - maxY : 0;
            if (dx != 0 || dy != 0) map.SetMapCenter(map.MapCenterX + dx / w, map.MapCenterY + dy / h);
        }

        /// <summary>The travel points on the map shown: those on its floor, as their pins, without labels.</summary>
        private static void DrawPoints(StockUiRenderer renderer, System.Collections.Generic.IReadOnlyList<ZoneMapPoint> points, EventMapPin pin, int mapNumber,
            ZoneMapOrigin origin, float mapScale, float x, float y, float px, float py, float scale)
        {
            foreach (var point in points)
            {
                if (point.Map != mapNumber) continue;
                var (u, v) = ZoneMapProjection.ToMap(origin, mapScale, point.X, point.Z);
                StockUiEventMapWindow.DrawPin(renderer, null, pin, string.Empty, x + u * px, y + v * py, scale);
            }
        }

        /// <summary>The margin the map may be panned past each window edge (screen px): the help bar's bottom edge and a small gap.</summary>
        public static float Margin(UiResourceLibrary library, float scale, uint width, uint height)
        {
            if (!library.TryGetMenu(StockUiCheck.HelpMenu, out var help)) return 0;
            var f = help.Frame;
            var at = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height);
            return at.Y + (f.Height + MarginGap) * scale;
        }

        /// <summary>
        /// Where the map texture goes on screen: scaled to cover the window times the zoom, the map's centre point on the window's
        /// centre, kept covering the window but for <paramref name="margin"/> px at each edge (the centre point is clamped on the
        /// map first).
        /// </summary>
        public static (float X, float Y, float Width, float Height) Placement(StockUiOpenMenu map, int textureWidth, int textureHeight, uint width, uint height, float margin = 0)
        {
            float cover = Math.Max(width / (float)textureWidth, height / (float)textureHeight) * map.MapZoom;
            float w = textureWidth * cover, h = textureHeight * cover;
            map.ClampMapCenter((width * 0.5f - margin) / w, (height * 0.5f - margin) / h);
            return (width * 0.5f - map.MapCenterX * w, height * 0.5f - map.MapCenterY * h, w, h);
        }
    }
}

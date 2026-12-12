// tests/Gordian.App.Tests/Graphics/StockUiMapWindowTests.cs
using System.Diagnostics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The Map window (#23): Northern San d'Oria's retail map behind the <c>map0</c> list, the help bar over it (GORDIAN_UI_DUMP writes the frame).</summary>
    public class StockUiMapWindowTests
    {
        [Fact]
        public void RendersZoneMapBehindTheMapList()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = new StockUiMenuController
            {
                Library = screen.Library,
                CurrentZone = () => 231,
                ZoneName = z => screen.Resources.TryGetString(Gordian.Core.Resources.Models.DMsgCategory.ZoneNames, z, out var n) ? n : null,
                RegionName = r => screen.Resources.TryGetString(Gordian.Core.Resources.Models.DMsgCategory.RegionNames, r, out var n) ? n : null,
            };
            Assert.True(menus.OpenMainMenu());
            menus.Top!.SelectedButtonId = 12; // Map
            menus.Activate();
            var map = menus.MapWindow;
            Assert.NotNull(map);
            var texture = ZoneMapFiles.Load(screen.Resources, map!.MapZone, map.MapNumber);
            Assert.NotNull(texture);
            var shot = screen.Render(r =>
            {
                StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, texture, "Northern San d'Oria", 1, screen.Width, screen.Height);
                var frame = map.Menu.Frame;
                var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
                StockUiMenuWindow.Draw(r, screen.Library, screen.Font, map, at, Stopwatch.GetTimestamp(), logFont: screen.LogFont);
            }, "gpu_map_window.png");
            // The parchment fills the middle of the screen (warm: red above blue), not the green clear colour.
            var middle = screen.Pixel(shot, (int)screen.Width / 2, (int)screen.Height / 2 + 20);
            Assert.True(middle.R > middle.B && middle.R > 80, $"map pixel {middle}");
            // It covers the whole window (round 1): the corners are parchment too.
            var corner = screen.Pixel(shot, 4, (int)screen.Height - 4);
            Assert.True(corner.R > corner.G - 20 && corner.R > 60, $"corner pixel {corner}");

            // Change Map: the area list over the chat, "Current Area (Area)" then the regions by name.
            menus.Move(Gordian.Engine.Input.InputAction.MenuDown);
            menus.Move(Gordian.Engine.Input.InputAction.MenuDown);
            menus.Activate();
            var areas = menus.Top!;
            Assert.Equal(StockUiMap.AreaListMenu, areas.Name);
            Assert.Equal("San d'Oria", areas.Rows[1].Text);
            menus.MoveMapView(0, 0, 0, 3);
            var areaFrame = areas.Menu.Frame;
            var areaAt = StockUiLayout.Place(areaFrame.Anchor, areaFrame.X, areaFrame.Y, areaFrame.Width, areaFrame.Height, 1, screen.Width, screen.Height);
            var areaRow = areas.Menu.FindButton(1)!;
            var listShot = screen.Render(r =>
            {
                StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, texture, "Northern San d'Oria", 1, screen.Width, screen.Height);
                foreach (var open in new[] { map, areas })
                {
                    var frame = open.Menu.Frame;
                    var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
                    StockUiMenuWindow.Draw(r, screen.Library, screen.Font, open, at, Stopwatch.GetTimestamp(), logFont: screen.LogFont);
                }
            }, "gpu_map_arealist.png");
            // The selected row's red bar (retail round 3 gap, image-25): about (112, 54, 51) just below the row's middle.
            var bar = screen.Pixel(listShot, (int)(areaAt.X + 200), (int)(areaAt.Y + areaRow.Y + areaRow.Height * 0.55f));
            Assert.True(bar.R > 80 && bar.R > bar.G + 30 && bar.R > bar.B + 30, $"selected row bar pixel {bar}");
            var unselected = screen.Pixel(listShot, (int)(areaAt.X + 200), (int)(areaAt.Y + areaRow.Y + areaRow.Height * 1.55f));
            Assert.True(unselected.R - unselected.G < 25, $"unselected row pixel {unselected}");

            // Beyond retail (round 2): zoomed out and panned to the top, the map stops a margin under the help bar, black above.
            menus.CloseTop();
            menus.MoveMapView(0, -10, 0, -100);
            shot = screen.Render(r => StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, texture, "Northern San d'Oria", 1, screen.Width, screen.Height),
                "gpu_map_margin.png");
            float margin = StockUiMapWindow.Margin(screen.Library, 1, screen.Width, screen.Height);
            Assert.True(margin > 20, $"margin {margin}");
            var above = screen.Pixel(shot, (int)screen.Width / 2, (int)margin - 3);
            Assert.True(above.R < 16 && above.G < 16 && above.B < 16, $"margin pixel {above}");
            var below = screen.Pixel(shot, (int)screen.Width / 2, (int)margin + 6);
            Assert.True(below.R > 60, $"map's top edge pixel {below}");
        }

        /// <summary>
        /// #481, #1030: the Map window opens on the character, at retail's anchor left of the centre, with its red marker on it,
        /// here in Northern San d'Oria near the survival guide.
        /// </summary>
        [Fact]
        public void OpensOnTheCharacter_WithItsRedDot()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var loaded = ZoneMapFiles.LoadWithOrigin(screen.Resources, 231, 0)!.Value;
            (float X, float Z, float Heading) player = (-150, 150, 0);
            var menus = new StockUiMenuController
            {
                Library = screen.Library, CurrentZone = () => 231, CurrentMapFloor = () => 0,
                PlayerMapPoint = (zone, map) => ZoneMapProjection.ToMap(loaded.Origin!.Value, ZoneMapProjection.TownScale, player.X, player.Z),
            };
            Assert.True(menus.OpenMainMenu());
            menus.Top!.SelectedButtonId = 12; // Map
            menus.Activate();
            var map = menus.MapWindow!;
            var shot = screen.Render(r => StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, loaded.Texture, "Northern San d'Oria", 1,
                screen.Width, screen.Height, loaded.Origin, player, timestamp: 0), "gpu_map_character.png");
            Assert.Null(map.MapFocus);
            var (u, v) = ZoneMapProjection.ToMap(loaded.Origin!.Value, ZoneMapProjection.TownScale, player.X, player.Z);
            var (x, y, w, h) = StockUiMapWindow.Placement(map, loaded.Texture.Width, loaded.Texture.Height, screen.Width, screen.Height,
                StockUiMapWindow.Margin(screen.Library, 1, screen.Width, screen.Height));
            int px = (int)(x + u * w / loaded.Texture.Width), py = (int)(y + v * h / loaded.Texture.Height);
            // Retail's anchor (#1030): the character at 0.393 / 0.503 of the window, not its centre.
            Assert.InRange(px, StockUiMap.AnchorX * screen.Width - 2, StockUiMap.AnchorX * screen.Width + 2);
            Assert.InRange(py, StockUiMap.AnchorY * screen.Height - 2, StockUiMap.AnchorY * screen.Height + 2);
            bool red = false;
            for (int dy = -4; dy <= 4 && !red; dy++)
            {
                for (int dx = -4; dx <= 4 && !red; dx++)
                {
                    var p = screen.Pixel(shot, px + dx, py + dy);
                    red = p.R > 150 && p.R > p.G + 60 && p.R > p.B + 60;
                }
            }
            Assert.True(red, $"no red dot near ({px}, {py})");
        }

        /// <summary>The zone's home points on the Map window (round 1 of #168): the pale-blue crystal on each, here Northern San d'Oria #4.</summary>
        [Fact]
        public void ShowsTheZonesHomePoints()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var loaded = ZoneMapFiles.LoadWithOrigin(screen.Resources, 231, 0)!.Value;
            // The map opens zoomed in on the character (#1030), so stand on the home point to keep it on screen.
            var menus = new StockUiMenuController
            {
                Library = screen.Library, CurrentZone = () => 231,
                PlayerMapPoint = (zone, map) => ZoneMapProjection.ToMap(loaded.Origin!.Value, ZoneMapProjection.TownScale, -133, 195),
            };
            Assert.True(menus.OpenMainMenu());
            menus.Top!.SelectedButtonId = 12; // Map
            menus.Activate();
            var map = menus.MapWindow!;
            var shot = screen.Render(r => StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, loaded.Texture, "Northern San d'Oria", 1,
                screen.Width, screen.Height, loaded.Origin), "gpu_map_home_points.png");
            var (x, y, w, h) = StockUiMapWindow.Placement(map, loaded.Texture.Width, loaded.Texture.Height, screen.Width, screen.Height,
                StockUiMapWindow.Margin(screen.Library, 1, screen.Width, screen.Height));
            var (u, v) = ZoneMapProjection.ToMap(loaded.Origin!.Value, ZoneMapProjection.TownScale, -133, 195);
            int px = (int)(x + u * w / loaded.Texture.Width), py = (int)(y + v * h / loaded.Texture.Height);
            bool blue = false;
            for (int dy = -6; dy <= 6 && !blue; dy++)
            {
                for (int dx = -6; dx <= 6 && !blue; dx++)
                {
                    var p = screen.Pixel(shot, px + dx, py + dy);
                    blue = p.B > p.R + 20 && p.B > 120;
                }
            }
            Assert.True(blue, $"no crystal near ({px}, {py})");
        }

        /// <summary>
        /// #1030: the scene shows through the map as retail's does: the screen is 0.474 x the map image + 0.056 x what was
        /// behind it (here the offscreen clear colour), and the character's grid square is written under the help bar.
        /// </summary>
        [Fact]
        public void DrawsTheMapOverTheScene_AtRetailsStrength_WithTheGridSquare()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = new StockUiMenuController { Library = screen.Library, CurrentZone = () => 231 };
            Assert.True(menus.OpenMainMenu());
            menus.Top!.SelectedButtonId = 12; // Map
            menus.Activate();
            var map = menus.MapWindow!;
            var loaded = ZoneMapFiles.LoadWithOrigin(screen.Resources, map.MapZone, map.MapNumber)!.Value;
            var shot = screen.Render(r => StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, loaded.Texture, "Northern San d'Oria", 1,
                screen.Width, screen.Height, loaded.Origin, grid: "F-4"), "gpu_map_strength.png");
            var (x, y, w, h) = StockUiMapWindow.Placement(map, loaded.Texture.Width, loaded.Texture.Height, screen.Width, screen.Height,
                StockUiMapWindow.Margin(screen.Library, 1, screen.Width, screen.Height));
            var rgba = loaded.Texture.RgbaPixels;
            int checkedPixels = 0;
            for (int sy = (int)screen.Height / 3; sy < screen.Height * 2 / 3; sy += 17)
            {
                for (int sx = (int)screen.Width / 4; sx < screen.Width * 3 / 4; sx += 23)
                {
                    int tu = (int)((sx + 0.5f - x) / w * loaded.Texture.Width), tv = (int)((sy + 0.5f - y) / h * loaded.Texture.Height);
                    if (tu < 1 || tv < 1 || tu >= loaded.Texture.Width - 1 || tv >= loaded.Texture.Height - 1) continue;
                    // Only flat parts of the image (all four neighbours), where the filtering cannot move the colour.
                    int i = (tv * loaded.Texture.Width + tu) * 4;
                    int row = loaded.Texture.Width * 4;
                    if (System.Math.Abs(rgba[i] - rgba[i + 4]) > 3 || System.Math.Abs(rgba[i] - rgba[i - 4]) > 3 ||
                        System.Math.Abs(rgba[i] - rgba[i + row]) > 3 || System.Math.Abs(rgba[i] - rgba[i - row]) > 3) continue;
                    var p = screen.Pixel(shot, sx, sy);
                    float expected = 0.474f * rgba[i] + 0.056f * 41; // the clear colour's red
                    Assert.InRange(p.R, expected - 6, expected + 6);
                    checkedPixels++;
                }
            }
            Assert.True(checkedPixels > 10, $"only {checkedPixels} flat pixels");
            // "(F-4)" under the help bar's title box, from x 16.
            float bar = StockUiHelpBar.OnScreenBottom(screen.Library, 1, screen.Width, screen.Height)!.Value;
            Assert.True(screen.HasLightPixel(shot, 16, 60, (int)(bar + StockUiMapWindow.GridGap + 5), 150), "no grid square under the help bar");
        }

        /// <summary>
        /// #1029: while the Markers list is open, its page's placed markers show on the map as their slot's pale ball; the list's
        /// slots show their balls and names.
        /// </summary>
        [Fact]
        public void DrawsThePagesMarkers_WhileTheListIsOpen()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = new StockUiMenuController { Library = screen.Library, CurrentZone = () => 231 };
            Assert.True(menus.OpenMainMenu());
            menus.Top!.SelectedButtonId = 12; // Map
            menus.Activate();
            var map = menus.MapWindow!;
            menus.MapMarkers.Set(231, 0, new StockUiMapMarker("Camp", true, map.MapNumber, 256, 256));
            menus.Top!.SelectedButtonId = StockUiMap.MarkersButton;
            menus.Activate();
            var list = menus.MarkerList!;
            var loaded = ZoneMapFiles.LoadWithOrigin(screen.Resources, map.MapZone, map.MapNumber)!.Value;
            var shot = screen.Render(r =>
            {
                StockUiMapWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, map, loaded.Texture, "Northern San d'Oria", 1,
                    screen.Width, screen.Height, loaded.Origin, markerList: list);
                var frame = list.Menu.Frame;
                var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
                StockUiMenuWindow.Draw(r, screen.Library, screen.Font, list, at, Stopwatch.GetTimestamp(), logFont: screen.LogFont);
            }, "gpu_map_markers.png");
            var (x, y, w, h) = StockUiMapWindow.Placement(map, loaded.Texture.Width, loaded.Texture.Height, screen.Width, screen.Height,
                StockUiMapWindow.Margin(screen.Library, 1, screen.Width, screen.Height));
            var ball = screen.Pixel(shot, (int)(x + 256 * w / loaded.Texture.Width), (int)(y + 256 * h / loaded.Texture.Height));
            Assert.True(ball.R > 180 && ball.B > 150, $"marker ball pixel {ball}"); // pale lilac
            // The name to its right.
            Assert.True(screen.HasLightPixel(shot, (int)(x + 256 * w / loaded.Texture.Width) + 10, (int)(x + 256 * w / loaded.Texture.Width) + 40,
                (int)(y + 256 * h / loaded.Texture.Height), 120), "no marker name");
        }

        /// <summary>#1030: the character marker blinks as retail's: full for 9/30 s, out to nothing over 7/30 s and back over 7/30 s.</summary>
        [Theory]
        [InlineData(0.0, 0x80)]
        [InlineData(8.5 / 30, 0x80)]
        [InlineData(12.5 / 30, 0x40)]
        [InlineData(16.0 / 30, 0x00)]
        [InlineData(19.5 / 30, 0x40)]
        [InlineData(23.0 / 30 + 1.0 / 60, 0x80)]
        public void PlayerMarker_BlinksAsRetails(double seconds, int alpha)
        {
            long timestamp = (long)(seconds * Stopwatch.Frequency);
            Assert.InRange(StockUiMapWindow.PulseAlpha(timestamp), alpha - 2, alpha + 2);
        }

        /// <summary>A Map window on West Ronfaure's map from a controller with two synthetic menus (no GPU or install needed).</summary>
        private static (StockUiMenuController Menus, StockUiOpenMenu Map) OpenWestRonfaure()
        {
            static Gordian.Core.Resources.Ui.UiMenuButton Row(int id) => new()
            {
                ButtonId = (short)id, X = 16, Y = 6, Width = 88, Height = 16, NavUp = (sbyte)id, NavDown = (sbyte)id, NavLeft = (sbyte)id, NavRight = (sbyte)id,
            };
            static Gordian.Core.Resources.Ui.UiMenuDefinition Menu(string name, int id) => new()
            {
                Name = name,
                Frame = new Gordian.Core.Resources.Ui.UiMenuFrame { X = 384, Y = 48, Width = 112, Height = 26, Anchor = Gordian.Core.Resources.Ui.UiAnchor.TopRight },
                Buttons = new[] { Row(id) },
            };
            var menus = new StockUiMenuController
            {
                Library = Gordian.Core.Resources.Ui.UiResourceLibrary.FromDefinitions(new[]
                {
                    Menu(StockUiMenuEntries.MainMenu, 12), Menu(StockUiMap.MenuName, 1), Menu(StockUiMapMarkers.ListMenu, 1),
                }),
                CurrentZone = () => 100,
            };
            Assert.True(menus.OpenMainMenu());
            menus.Activate(); // Map
            return (menus, menus.MapWindow!);
        }

        /// <summary>#1030: Focus scrolls the map so a map point stands at retail's anchor, at the opening zoom.</summary>
        [Fact]
        public void Focus_PutsTheMapPointAtRetailsAnchor()
        {
            var (_, map) = OpenWestRonfaure();
            uint width = 1920, height = 1080;
            Assert.Equal(StockUiMap.OpeningZoom, map.MapZoom);
            float cover = System.Math.Max(width / 512f, height / 512f) * map.MapZoom;
            StockUiMapWindow.Focus(map, 281, 197, 512, 512, cover, width, height);
            var (x, y, w, h) = StockUiMapWindow.Placement(map, 512, 512, width, height);
            Assert.Equal(StockUiMap.AnchorX * width, x + 281 * w / 512, 1);
            Assert.Equal(StockUiMap.AnchorY * height, y + 197 * h / 512, 1);
        }

        /// <summary>#1029: a marker being placed that nears the window's edge scrolls the map after it; one well inside leaves it.</summary>
        [Fact]
        public void KeepInView_ScrollsAfterAMarkerAtTheEdge_Only()
        {
            var (_, map) = OpenWestRonfaure();
            uint width = 1920, height = 1080;
            float cover = System.Math.Max(width / 512f, height / 512f) * map.MapZoom;
            StockUiMapWindow.KeepInView(map, 256, 256, 512, 512, cover, width, height); // at the centre
            Assert.Equal((0.5f, 0.5f), (map.MapCenterX, map.MapCenterY));
            StockUiMapWindow.KeepInView(map, 400, 256, 512, 512, cover, width, height); // 1080 px right of the centre
            var (x, _, w, _) = StockUiMapWindow.Placement(map, 512, 512, width, height);
            Assert.Equal(width * 0.9f, x + 400 * w / 512, 1);
        }

        /// <summary>#1030: the character's marker turns with the heading: its eastward arrow points south at heading 64 (a quarter turn).</summary>
        [Fact]
        public void PlayerMarker_TurnsToTheHeading()
        {
            var tip = System.Numerics.Vector2.Transform(new System.Numerics.Vector2(16, 0), StockUiMapWindow.PlayerTransform(100, 200, 0, 1));
            Assert.Equal(116, tip.X, 3);
            Assert.Equal(200, tip.Y, 3);
            tip = System.Numerics.Vector2.Transform(new System.Numerics.Vector2(16, 0), StockUiMapWindow.PlayerTransform(100, 200, System.MathF.PI / 2, 2));
            Assert.Equal(100, tip.X, 3);
            Assert.Equal(232, tip.Y, 3); // south is down the map
        }

        /// <summary>#1029: the Markers list draws only its page's placed markers on the map shown, and not the one being placed.</summary>
        [Fact]
        public void Markers_ShowOnlyThePagesPlacedMarkersOnTheMapShown()
        {
            var (menus, map) = OpenWestRonfaure();
            menus.Top!.SelectedButtonId = StockUiMap.MarkersButton;
            menus.Activate();
            var list = menus.MarkerList!;
            var onPage = new StockUiMapMarker("Camp", true, map.MapNumber, 10, 10);
            Assert.True(StockUiMapWindow.ShowsMarker(map, list, 0, onPage));
            Assert.False(StockUiMapWindow.ShowsMarker(map, list, 0, onPage with { Placed = false }));
            Assert.False(StockUiMapWindow.ShowsMarker(map, list, 0, onPage with { Map = map.MapNumber + 1 }));
            Assert.False(StockUiMapWindow.ShowsMarker(map, list, 10, onPage)); // page 2
            menus.Move(Gordian.Engine.Input.InputAction.MenuRight);
            Assert.True(StockUiMapWindow.ShowsMarker(map, list, 10, onPage));
            Assert.False(StockUiMapWindow.ShowsMarker(map, list, 0, onPage));
        }
    }
}

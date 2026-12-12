// tests/Gordian.App.Tests/Graphics/StockUiCompassRenderTests.cs
using System;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The compass above the log (#485) rendered from the retail menu DAT on D3D11, set up as the maintainer's turned
    /// capture (image-2, 2026-10-31): Iceday 11:25 in Lower Jeuno (J-5), the camera looking about 123 degrees, an NPC dot
    /// and a player dot, plus a party member, a pet and a monster's empty kind (#925). GORDIAN_UI_DUMP writes
    /// <c>gpu_compass.png</c>.
    /// </summary>
    public class StockUiCompassRenderTests
    {
        [Fact]
        public void LowerJeunoCapturePosition_ReadsJ5()
        {
            using var screen = StockUiOffscreen.TryCreate(64, 64);
            if (screen == null) return;
            var map = ZoneMapFiles.LoadWithOrigin(screen.Resources, 245, 0);
            Assert.NotNull(map?.Origin);
            float scale = ZoneMapProjection.ScaleOf(245, 0)!.Value;
            // The captures' /pos (Windower x, y): east 31.353, north 70.201.
            var (u, v) = ZoneMapProjection.ToMap(map!.Value.Origin!.Value, scale, 31.353f, 70.201f);
            Assert.Equal("J-5", StockUiCompass.GridLabel(u, v));
        }

        [Fact]
        public void FieldMaps_HaveASquare()
        {
            // Round 2 of #485: no square outside towns. West Ronfaure's Gachemage (-176, 382.4 in LandSandBoat's npc_list),
            // near the gate to San d'Oria, is on the drawn land at I-5; Konschtat Highlands' centre has a square too.
            using var screen = StockUiOffscreen.TryCreate(64, 64);
            if (screen == null) return;
            ZoneMapOrigin? OriginOf(int zone, int map) => ZoneMapFiles.LoadWithOrigin(screen.Resources, zone, map)?.Origin;
            Assert.Equal("I-5", StockUiCompass.MapSquare(100, 0, -176f, 382.4f, OriginOf));
            Assert.NotNull(StockUiCompass.MapSquare(108, 0, 0, 0, OriginOf));
            Assert.Equal("J-5", StockUiCompass.MapSquare(245, 0, 31.353f, 70.201f, OriginOf));
        }

        [Fact]
        public void RendersRingLettersDotsAndTheTimeLine()
        {
            using var screen = StockUiOffscreen.TryCreate(200, 120);
            if (screen == null) return;
            const float camera = 123.3f;
            var dots = new[]
            {
                new StockUiCompassDot(StockUiCompass.DotOffset(-6, 6, camera)!.Value, StockUiCompass.DotKind.Npc),
                new StockUiCompassDot(StockUiCompass.DotOffset(15, -3, camera)!.Value, StockUiCompass.DotKind.Player),
                new StockUiCompassDot(StockUiCompass.DotOffset(4, -8, camera)!.Value, StockUiCompass.DotKind.PartyMember),
                new StockUiCompassDot(StockUiCompass.DotOffset(-8, -4, camera)!.Value, StockUiCompass.DotKind.Pet),
                new StockUiCompassDot(StockUiCompass.DotOffset(8, 8, camera)!.Value, StockUiCompass.DotKind.None),
            };
            const float lineBottom = 100;
            bool drawn = false;
            var shot = screen.Render(r => drawn = StockUiCompassWindow.Draw(r, screen.Library, screen.Font, camera, 4,
                StockUiCompass.LineText(11, 25, "J-5"), dots, lineBottom, 1), "gpu_compass.png");
            Assert.True(drawn);

            var center = new Vector2(StockUiCompass.CenterX, lineBottom - StockUiCompass.CenterRise);
            // The red N sits down and left of the centre at this camera bearing, as in the capture (about 38 left, 11 down).
            var n = center + StockUiCompass.Project(0, StockUiCompass.LetterRadius, camera);
            Assert.InRange(n.X - center.X, -42, -34);
            Assert.InRange(n.Y - center.Y, 8, 14);
            Assert.True(HasReddishPixel(screen, shot, (int)n.X - 5, (int)n.X + 5, (int)n.Y - 5, (int)n.Y + 5), "red N");

            // The NPC dot is green.
            var npc = center + dots[0].Offset;
            var g = screen.Pixel(shot, (int)npc.X, (int)npc.Y);
            Assert.True(g.G > g.R + 30 && g.G > g.B, $"NPC dot {g}");
            // #925: the stranger blue, the party member pink, the pet yellow, and no dot for None.
            var blue = DotPixel(dots[1]);
            Assert.True(blue.B > blue.R + 60 && blue.B > blue.G + 30, $"player dot {blue}");
            var pink = DotPixel(dots[2]);
            Assert.True(pink.R > pink.G + 30 && pink.B > pink.G + 30, $"party member dot {pink}");
            var yellow = DotPixel(dots[3]);
            Assert.True(yellow.R > yellow.B + 60 && yellow.G > yellow.B + 60, $"pet dot {yellow}");
            var none = DotPixel(dots[4]);
            Assert.True(Math.Abs(none.R - none.G) < 25 && Math.Abs(none.G - none.B) < 25, $"no dot for None {none}");

            // The Iceday orb is light blue, and the time's digits are light, on the text line.
            var orb = screen.Pixel(shot, (int)(StockUiCompass.OrbX + StockUiCompass.OrbSize / 2), (int)(lineBottom - StockUiCompass.OrbRise));
            Assert.True(orb.B > 150 && orb.B > orb.R, $"orb {orb}");
            bool light = false;
            for (int y = (int)(lineBottom - StockUiCompass.LineHeight); y < lineBottom; y++)
                light |= screen.HasLightPixel(shot, (int)StockUiCompass.TextX, (int)StockUiCompass.TextX + 60, y, 160);
            Assert.True(light, "time text");

            (byte R, byte G, byte B) DotPixel(StockUiCompassDot d)
            {
                var at = center + d.Offset;
                return screen.Pixel(shot, (int)at.X, (int)at.Y);
            }
        }

        [Theory]
        [InlineData(5, 2)]  // Heat Wave: two fire icons
        [InlineData(4, 1)]  // Hot Spell: one
        [InlineData(1, 0)]  // Sunshine: none
        public void WeatherIcons_StandAtTheTopLeft_AsRetail(int weather, int icons)
        {
            // #604, retail on local LSB 2026-11-20 (604-compass-weather-heat-wave.png, UI 1:1): the fire icons' coloured texels
            // span x 22-34 and 38-50, y 78-63 above the line's bottom (1252 against icons at 1174-1189).
            using var screen = StockUiOffscreen.TryCreate(200, 120);
            if (screen == null) return;
            const float lineBottom = 110;
            var shot = screen.Render(r => StockUiCompassWindow.Draw(r, screen.Library, screen.Font, 0, 0,
                StockUiCompass.LineText(10, 12, "G-8"), System.Array.Empty<StockUiCompassDot>(), lineBottom, 1, weather),
                $"gpu_compass_weather_{weather}.png");
            int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
            for (int y = 0; y < (int)(lineBottom - StockUiCompass.CenterRise - 20); y++)
            {
                for (int x = 0; x < 80; x++)
                {
                    var p = screen.Pixel(shot, x, y);
                    if (System.Math.Max(p.R, System.Math.Max(p.G, p.B)) - System.Math.Min(p.R, System.Math.Min(p.G, p.B)) <= 60) continue;
                    minX = System.Math.Min(minX, x); maxX = System.Math.Max(maxX, x);
                    minY = System.Math.Min(minY, y); maxY = System.Math.Max(maxY, y);
                }
            }
            if (icons == 0)
            {
                Assert.Equal(-1, maxX);
                return;
            }
            Assert.InRange(minX, 21, 23);
            Assert.InRange(maxX, icons == 2 ? 49 : 33, icons == 2 ? 51 : 35);
            Assert.InRange(lineBottom - minY, 77, 79);
            Assert.InRange(lineBottom - maxY, 62, 64);
        }

        [Fact]
        public void ItemInfoWindowOnTheLog_CoversTheCompass()
        {
            // #506: the item info window over the log's top edge is no menu placement, yet hides the compass.
            using var screen = StockUiOffscreen.TryCreate(640, 480);
            if (screen == null) return;
            const float logTop = 400;
            int coverFrom = 0;
            screen.Render(r =>
            {
                coverFrom = r.DrawnWindows.Count;
                float h = StockUiItemInfoWindow.HeightOf(screen.Library, null, 1);
                StockUiItemInfoWindow.Draw(r, screen.Library, screen.Font, screen.LogFont, null, 0, null,
                    new StockUiPlacement(16, logTop - h, 1, false));
            });
            Assert.True(screen.Renderer.DrawnWindows.Count > coverFrom);
            Assert.True(StockUiCompass.IsCovered(StockUiCompass.Bounds(StockUiCompass.LineBottom(logTop, 480, 1), 1),
                screen.Renderer.DrawnWindows, coverFrom));
        }

        [Fact]
        public void ConfirmWindowBesideTheCompass_LeavesItUp_AWindowOverTheDialDoesNot()
        {
            // Round 2 of the 2026-11-03 test: comyn keeps the DAT's x 130, past the dial's centre, and the compass stays.
            Assert.True(StockUiCompass.ClearsDial(130, 1));
            Assert.True(StockUiCompass.ClearsDial(114, 1)); // the log moved to the screen's left edge
            Assert.False(StockUiCompass.ClearsDial(16, 1));

            using var screen = StockUiOffscreen.TryCreate(640, 480);
            if (screen == null) return;
            const float logTop = 400;
            var bounds = StockUiCompass.Bounds(StockUiCompass.LineBottom(logTop, 480, 1), 1);
            Assert.True(screen.Library.TryGetMenu("comyn", out var comyn));
            bool coveredBefore = false, coveredAfter = true;
            screen.Render(r =>
            {
                int before = r.DrawnWindows.Count;
                r.DrawMenu(comyn, new StockUiPlacement(130, logTop - comyn.Frame.Height, 1, false), includeButtons: false, opaqueBody: true);
                coveredBefore = StockUiCompass.IsCovered(bounds, r.DrawnWindows, before);
                r.ForgetDrawnWindows(before);
                coveredAfter = StockUiCompass.IsCovered(bounds, r.DrawnWindows, before);
            });
            Assert.True(coveredBefore);
            Assert.False(coveredAfter);
        }

        private static bool HasReddishPixel(StockUiOffscreen screen, byte[] shot, int x0, int x1, int y0, int y1)
        {
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    var p = screen.Pixel(shot, x, y);
                    if (p.R > 120 && p.R > p.G + 40) return true;
                }
            }
            return false;
        }
    }
}

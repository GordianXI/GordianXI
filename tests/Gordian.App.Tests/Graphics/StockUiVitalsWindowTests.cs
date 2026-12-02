// tests/Gordian.App.Tests/Graphics/StockUiVitalsWindowTests.cs
using System;
using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The engaged HP / MP / TP block (#391) and the pending-invite orb (#397) rendered from the retail DATs on D3D11 (GORDIAN_UI_DUMP writes the frames).</summary>
    public class StockUiVitalsWindowTests
    {
        [Fact]
        public void RendersVitalsBlockAtThePalettesAuthoredPlace()
        {
            using var screen = StockUiOffscreen.TryCreate(640, 200);
            if (screen == null) return;

            StockUiPlacement? at = null;
            var shot = screen.Render(r => at = StockUiVitalsWindow.Draw(r, screen.Library, screen.Font, 9999, 9999, 1400, 2794, 3000, 1, screen.Width, screen.Height), "gpu_vitals_block.png");

            Assert.NotNull(at);
            Assert.Equal(16, at!.Value.X);
            Assert.Equal(48, at.Value.Y);
            // The "HP" label's light glyph pixels sit near the first row's left.
            Assert.True(screen.HasLightPixel(shot, 16 + 6, 16 + 24, 48 + 6, 150) || screen.HasLightPixel(shot, 16 + 6, 16 + 24, 48 + 8, 150));
        }

        [Fact]
        public void GaugeShareFollowsTheValues()
        {
            Assert.Equal(50, StockUiVitalsWindow.Percent(1400, 2800));
            Assert.Equal(0, StockUiVitalsWindow.Percent(5, 0));
            Assert.Equal(100, StockUiVitalsWindow.Percent(20, 10));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(500, 50)]
        [InlineData(999, 99)]
        [InlineData(1000, 100)]
        [InlineData(1001, 0)]
        [InlineData(1500, 50)]
        [InlineData(2000, 100)]
        [InlineData(2466, 46)]
        [InlineData(3000, 100)]
        [InlineData(3500, 100)]
        public void TpGaugeFillsOncePerThousand(int tp, int percent)
        {
            Assert.Equal(percent, StockUiVitalsWindow.TpGaugeAt(tp, 0).Percent);
        }

        [Fact]
        public void TpGaugeRefillsInTheNextLayerOverTheFullOne()
        {
            var empty = StockUiPartyWindow.EmptyGaugeColor;
            Assert.Equal(new StockUiVitalsWindow.TpGauge(50, StockUiVitalsWindow.TpBlue, empty), StockUiVitalsWindow.TpGaugeAt(500, 0));
            Assert.Equal(new StockUiVitalsWindow.TpGauge(100, StockUiVitalsWindow.TpCyan, StockUiVitalsWindow.TpBlue), StockUiVitalsWindow.TpGaugeAt(1000, 0));
            Assert.Equal(new StockUiVitalsWindow.TpGauge(0, StockUiVitalsWindow.TpCyan, StockUiVitalsWindow.TpBlue), StockUiVitalsWindow.TpGaugeAt(1001, 0));
            Assert.Equal(new StockUiVitalsWindow.TpGauge(46, StockUiVitalsWindow.TpPale, StockUiVitalsWindow.TpTeal), StockUiVitalsWindow.TpGaugeAt(2466, 0));
            Assert.Equal(StockUiVitalsWindow.TpLavender, StockUiVitalsWindow.TpGaugeAt(3000, 0).Fill);
        }

        [Fact]
        public void TpGaugePulsesOnlyFromAThousand()
        {
            Assert.Equal(StockUiVitalsWindow.TpGaugeAt(999, 0), StockUiVitalsWindow.TpGaugeAt(999, StockUiVitalsWindow.TpFlashPeriod / 2));

            // Half a cycle in, each part has eased to its dim colour: the fill to the next colour down, the rest to empty.
            var dim = StockUiVitalsWindow.TpGaugeAt(1500, StockUiVitalsWindow.TpFlashPeriod / 2);
            Assert.Equal(StockUiVitalsWindow.TpTeal, dim.Fill);
            Assert.Equal(StockUiPartyWindow.EmptyGaugeColor, dim.Rest);
            Assert.Equal(StockUiVitalsWindow.TpLavender, StockUiVitalsWindow.TpGaugeAt(2500, StockUiVitalsWindow.TpFlashPeriod / 2).Fill);
            Assert.Equal(StockUiPartyWindow.EmptyGaugeColor, StockUiVitalsWindow.TpGaugeAt(3000, StockUiVitalsWindow.TpFlashPeriod / 2).Fill);
        }

        [Theory]
        [InlineData(1500)]
        [InlineData(2500)]
        [InlineData(3000)]
        public void TpPulseIsASmoothLowFrequencyEase(int tp)
        {
            Assert.True(1 / StockUiVitalsWindow.TpFlashPeriod < 3);
            // No step between neighbouring frames (60 fps) in any channel of either part.
            var previous = StockUiVitalsWindow.TpGaugeAt(tp, 0);
            int max = 0;
            for (double t = 1.0 / 60; t < 2; t += 1.0 / 60)
            {
                var g = StockUiVitalsWindow.TpGaugeAt(tp, t);
                foreach (var (a, b) in new[] { (g.Fill, previous.Fill), (g.Rest, previous.Rest) })
                {
                    max = Math.Max(max, Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B))));
                }
                previous = g;
            }
            Assert.True(max <= 8, $"largest per-frame step {max}");
        }

        [Fact]
        public void RendersPartyWindowWithThePendingInviteIcon()
        {
            using var screen = StockUiOffscreen.TryCreate(640, 200);
            if (screen == null) return;
            Assert.True(screen.Library.TryGetMenu("ptw0", out var menu));
            var f = menu.Frame;
            var placement = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, 1, screen.Width, screen.Height);
            var shot = screen.Render(r =>
            {
                r.DrawMenu(menu, placement, includeButtons: false);
                StockUiPartyWindow.DrawInviteIcon(r, screen.Font, placement);
            }, "gpu_party_invite_icon.png");

            // Some pixel of the icon's box differs from the grey window frame behind it.
            int x0 = (int)(placement.X + StockUiPartyWindow.InviteIconX), y0 = (int)(placement.Y + StockUiPartyWindow.InviteIconY);
            bool greenFound = false;
            for (int y = y0; y < y0 + 12 && !greenFound; y++)
            {
                for (int x = x0; x < x0 + 12; x++)
                {
                    var (red, green, blue) = screen.Pixel(shot, x, y);
                    if (green > red + 40 && green > blue + 40 && green > 120) { greenFound = true; break; }
                }
            }
            Assert.True(greenFound, "expected the icon's green '!'");
        }
    }
}

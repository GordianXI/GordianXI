// tests/Gordian.App.Tests/Graphics/StockUiWindowEffectViewTests.cs
using System;
using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The opening effect's panels drawn over the offscreen backdrop (#698; GORDIAN_UI_DUMP writes the frames).</summary>
    public class StockUiWindowEffectViewTests
    {
        [Fact]
        public void OpeningPanels_GrowFromTheWindowsCentre_ThenOvershootIt()
        {
            using var screen = StockUiOffscreen.TryCreate(512, 448);
            if (screen == null) return;
            Assert.True(screen.Library.TryGetMenu("menuwind", out var definition));
            var menu = new StockUiOpenMenu(definition, null, Array.Empty<string>(), null);
            var frame = definition.Frame;
            var at = new StockUiPlacement(200, 100, 1, false);
            int cx = (int)(at.X + frame.Width / 2f), cy = (int)(at.Y + frame.Height / 2f);
            // Drawn = no longer the backdrop's colour.
            var backdrop = screen.Pixel(screen.Render(_ => { }), 10, 10);
            bool Lit(byte[] shot, int x, int y)
            {
                var p = screen.Pixel(shot, x, y);
                return Math.Abs(p.R - backdrop.R) + Math.Abs(p.G - backdrop.G) + Math.Abs(p.B - backdrop.B) > 6;
            }

            // Frame 5: the filled panel (a quarter of the size) at the centre; the window's corner is still empty.
            var early = screen.Render(r => StockUiWindowEffectView.Draw(r, menu, at, StockUiWindowEffect.Opening(5 * StockUiWindowEffect.FrameSeconds)),
                "gpu_window_effect_frame5.png");
            Assert.True(Lit(early, cx, cy), "no panel at the centre");
            Assert.False(Lit(early, (int)at.X + 3, (int)at.Y + 3), "the window's corner is drawn");

            // Frame 10: larger than the window, so it shows past the window's own edge.
            var over = screen.Render(r => StockUiWindowEffectView.Draw(r, menu, at, StockUiWindowEffect.Opening(10 * StockUiWindowEffect.FrameSeconds)),
                "gpu_window_effect_frame10.png");
            Assert.True(Lit(over, cx, cy));
            Assert.True(Lit(over, (int)at.X - 10, cy), "the oversized panel stops at the window's edge");

            // The panels do not hide the compass (#1337): they leave no window behind for it.
            // They mark where they start, so the compass goes under them (PR #1388 review).
            int added = -1;
            int? panelsFrom = null;
            screen.Render(r =>
            {
                int before = r.DrawnWindows.Count;
                StockUiWindowEffectView.Draw(r, menu, at, StockUiWindowEffect.Opening(10 * StockUiWindowEffect.FrameSeconds));
                added = r.DrawnWindows.Count - before;
                panelsFrom = r.EffectPanelsFrom;
            });
            Assert.Equal(0, added);
            Assert.NotNull(panelsFrom);
        }
    }
}

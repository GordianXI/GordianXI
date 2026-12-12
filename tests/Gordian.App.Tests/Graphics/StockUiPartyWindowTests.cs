// tests/Gordian.App.Tests/Graphics/StockUiPartyWindowTests.cs
using Gordian.App.Graphics;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>Party window rows rendered from the retail DATs on D3D11 (GORDIAN_UI_DUMP writes the frames).</summary>
    public class StockUiPartyWindowTests
    {
        /// <summary>
        /// A row at 0 MP draws its MP gauge dimmed into the window, where a row at 1 MP (0 %, no fill either) keeps the bright
        /// empty body (#1079: retail adds about (85, 100, 99) over the window for the bright body, (19, 23, 23) for the dim one).
        /// </summary>
        [Fact]
        public void DimsTheMpGaugeOfAMemberWithNoMp()
        {
            using var screen = StockUiOffscreen.TryCreate(128, 80);
            if (screen == null || !screen.Library.TryGetMenu("ptw2", out var menu)) return;
            var placement = new StockUiPlacement(3, 8, 1, false);
            var shot = screen.Render(r =>
            {
                r.DrawMenu(menu, placement, includeButtons: false);
                StockUiPartyWindow.Draw(r, screen.Font, menu, placement, new[]
                {
                    new PartyRowVitals("Metronome", 1600, 100, 1, 0, 0, IsLeader: true),
                    new PartyRowVitals("Gauge", 2028, 100, 0, 0, 0, IsLeader: false),
                }, showTp: false);
            }, "party_rows_no_mp.png");

            // The MP gauge's body at 3/4 size from the row's (48, 16), left of the MP number.
            int x = (int)placement.X + menu.Buttons[0].X + 56;
            var bright = screen.Pixel(shot, x, (int)placement.Y + menu.Buttons[0].Y + 19);
            var dim = screen.Pixel(shot, x, (int)placement.Y + menu.Buttons[1].Y + 19);
            Assert.True(bright.R + bright.G + bright.B > dim.R + dim.G + dim.B + 150, $"bright {bright}, dim {dim}");
        }
    }
}

// tests/Gordian.App.Tests/Graphics/StockUiSearchResultsRenderTests.cs
using Gordian.App.Graphics;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The "Search Results" bar rendered from the retail DATs on D3D11 (#1260): its text stays near-white with the cursor on
    /// it or on a person, never the selection's orange, and its bar is brighter under the cursor (retail client on local
    /// LSB, 2026-12-14). GORDIAN_UI_DUMP writes the frames.
    /// </summary>
    public class StockUiSearchResultsRenderTests
    {
        [Fact]
        public void ResultsBar_StaysNearWhite_AndBrightensItsBarUnderTheCursor()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = new StockUiMenuController { Library = screen.Library };
            menus.OpenSearchResults(new StockUiPeopleResult(new[] { new StockUiPerson("Gemini", CharacterId: 1), new StockUiPerson("Claude", CharacterId: 2) }));
            var menu = menus.Top!;
            Assert.Equal(StockUiPeoplePurpose.SearchResults, menu.PeoplePurpose);
            menu.SelectedButtonId = 1;

            var frame = menu.Menu.Frame;
            var placement = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var firstRow = menu.Menu.FindButton(1)!;
            byte[] onBar = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, menu, placement, 0, logFont: screen.LogFont),
                "gpu_search_results_bar_selected.png");
            menus.Move(InputAction.MenuDown);
            Assert.Equal(1, menu.EntryIndex(menu.SelectedButtonId));
            byte[] offBar = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, menu, placement, 0, logFont: screen.LogFont),
                "gpu_search_results_bar_idle.png");

            // "Search Results" spans about x 9-140 of the row; orange is red well above blue, near-white has blue close to red.
            (int White, int Orange) Glyphs(byte[] rgba)
            {
                int white = 0, orange = 0;
                for (int y = 0; y < firstRow.Height; y++)
                    for (int x = 9; x < 140; x++)
                    {
                        var (r, g, b) = screen.Pixel(rgba, (int)(placement.X + firstRow.X + x), (int)(placement.Y + firstRow.Y + y));
                        if (r > 200 && b > 190) white++;
                        if (r > 200 && r - b > 90) orange++;
                    }
                return (white, orange);
            }
            foreach (var (rgba, state) in new[] { (onBar, "under the cursor"), (offBar, "with the cursor on a person") })
            {
                var (white, orange) = Glyphs(rgba);
                Assert.True(white > 20, $"no near-white text on the bar {state} ({white} px)");
                Assert.True(orange < 5, $"orange text on the bar {state} ({orange} px)");
            }

            // Between "[2]" and the triangle (x 210 of the row) the bar alone shows: red under the cursor, grey-lavender otherwise.
            var lit = screen.Pixel(onBar, (int)(placement.X + firstRow.X + 210), (int)(placement.Y + firstRow.Y + firstRow.Height / 2));
            var idle = screen.Pixel(offBar, (int)(placement.X + firstRow.X + 210), (int)(placement.Y + firstRow.Y + firstRow.Height / 2));
            Assert.True(lit.R > idle.R + 40, $"the bar under the cursor should be redder than the idle one ({lit} vs {idle})");
            Assert.True(idle.B > idle.R, $"the idle bar should lean lavender ({idle})");
        }
    }
}

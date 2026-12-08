// tests/Gordian.App.Tests/Graphics/StockUiResizeLayoutTests.cs
using System.Linq;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The layout side of drag-to-resize in the App (#621): the unlocked overlay's resize handle, and how far a window under a
    /// larger help bar moves down.
    /// </summary>
    public class StockUiResizeLayoutTests
    {
        [Fact]
        public void ResizeHandle_IsDrawnOnlyForWindows()
        {
            var window = new StockUiDragRegion(StockUiWindowIds.Party, new UiMenuFrame(), 100, 100, 1, 100, 100, 112, 34, false,
                UiAnchor.BottomRight, StockUiDragController.HandleUnits);
            Assert.Equal((95f, 95f, 10f, 10f), window.HandleRect);
            var button = new StockUiDragRegion(StockUiDragController.ResetPositionsButton, new UiMenuFrame(), 0, 0, 1, 0, 0, 50, 18, false,
                UiAnchor.TopLeft, 10);
            Assert.Equal(0f, button.HandleRect.Width);
            Assert.Equal("Default layout", StockUiDragOverlay.ResetButtonLabel);
        }

        // The help bar's boxes (titlewin, helpwind) span layout y 16-40; the main menu hangs at 384,48 from the top right.
        private static readonly UiMenuFrame MainMenu = new() { X = 384, Y = 48, Width = 112, Height = 202, Anchor = UiAnchor.TopRight };

        [Fact]
        public void AWindowUnderALargerHelpBar_MovesDownByTheDifference()
        {
            // #621 round 2: the help bar at 1.5x ends at 40 * 1.5 = 60 px; a 1x main menu authored 8 px under it goes to 68.
            float push = StockUiWindowPlacement.HelpBarPush(60, 16, 40, MainMenu, 1);
            Assert.Equal(20, push);
            Assert.Equal(48 + 20, 48 + push);
            // At the bar's own size, or with no bar, nothing moves.
            Assert.Equal(0, StockUiWindowPlacement.HelpBarPush(60, 16, 40, MainMenu, 1.5f));
            Assert.Equal(0, StockUiWindowPlacement.HelpBarPush(null, 16, 40, MainMenu, 1));
        }

        [Fact]
        public void OnlyWindowsHangingFromTheTopBelowTheBarsTop_Move()
        {
            var bottomLeft = new UiMenuFrame { X = 16, Y = 128, Width = 112, Height = 168, Anchor = UiAnchor.BottomLeft };
            var statsSide = new UiMenuFrame { X = 16, Y = 16, Width = 112, Height = 120, Anchor = UiAnchor.TopLeft }; // in the title box's place
            Assert.Equal(0, StockUiWindowPlacement.HelpBarPush(80, 16, 40, bottomLeft, 1));
            Assert.Equal(0, StockUiWindowPlacement.HelpBarPush(80, 16, 40, statsSide, 1));
        }

        /// <summary>
        /// The status icons (<c>buff</c>) and the macro palettes in play (Full and Compact, Ctrl and Alt) hang from the top below
        /// the help bar's top, so a larger help bar moves them down by the difference (#621 round 3), and the bar at retail
        /// size leaves them where they are.
        /// </summary>
        [Fact]
        public void TheStatusIconsAndMacroPalettes_MoveBelowALargerHelpBar()
        {
            Gordian.Tests.Shared.RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(Gordian.Tests.Shared.RetailData.GameDirectory!);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            Assert.NotNull(library);
            var edges = StockUiHelpBar.AuthoredEdges(library!);
            Assert.NotNull(edges);
            var (top, bottom) = edges.Value;
            foreach (string name in new[] { "buff", "mcr1long", "mcr2long", "mcr1pall", "mcr2pall" })
            {
                Assert.True(library!.TryGetMenu(name, out var menu), name);
                // The bar at 1.5x: its bottom at 1.5 * its authored bottom; a window at 1x moves down by the difference.
                Assert.Equal(bottom * 0.5f, StockUiWindowPlacement.HelpBarPush(bottom * 1.5f, top, bottom, menu.Frame, 1), 3);
                Assert.Equal(0, StockUiWindowPlacement.HelpBarPush(bottom, top, bottom, menu.Frame, 1));
            }
        }

        /// <summary>
        /// The log frames log1..log8 share their bottom edge, anchored bottom-left (#621 round 3): so the HUD places Window 1 by
        /// the eight-line frame whatever its line count, and a log at its retail place, scaled or not, keeps its bottom edge as
        /// reactive sizing changes its frame, while a moved log keeps the bottom edge its saved position gives the eight-line frame.
        /// </summary>
        [Fact]
        public void TheLogFrames_ShareTheirBottomEdge()
        {
            Gordian.Tests.Shared.RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(Gordian.Tests.Shared.RetailData.GameDirectory!);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            Assert.NotNull(library);
            for (int lines = 1; lines <= 8; lines++)
            {
                Assert.True(library!.TryGetMenu($"log{lines}", out var log), $"log{lines}");
                Assert.Equal(UiAnchor.BottomLeft, log.Frame.Anchor);
                Assert.Equal(432, log.Frame.Y + log.Frame.Height);
                Assert.Equal(22 + 16 * (lines - 1), log.Frame.Height);
            }
        }
    }
}

// tests/Gordian.App.Tests/Graphics/StockUiTextSizeLayoutTests.cs
using System.Linq;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The log text size's layout (#617): rows that fit a log frame, the input line's and help bar's heights, the Check comment's
    /// rows and the log's one-row floor; and the unlocked overlay's resize handle (#621).
    /// </summary>
    public class StockUiTextSizeLayoutTests
    {
        // log8: 22 + 16 * 7 = 134 px, plus the 16-px title band.
        private const float Log8Height = 134 + StockUiChatWindow.TitleBand;

        [Theory]
        [InlineData(1, 8)]
        [InlineData(2, 4)]
        [InlineData(3, 2)]
        public void TheSameFrame_ShowsFewerLargerRows(int size, int rows) =>
            Assert.Equal(rows, StockUiChatWindow.RowsThatFit(Log8Height - StockUiChatWindow.BottomPadding, 8, size));

        [Theory]
        [InlineData(1, 6)]
        [InlineData(2, 2)] // 93 px of text area above the 38-px line: two 32-px rows
        [InlineData(3, 1)]
        public void UnderTheInputLine_TheRowsLeftFollowTheTallerLine(int size, int rows)
        {
            float strip = StockUiChatWindow.InputHeight(22, size);
            Assert.Equal(22 + 16 * (size - 1), strip);
            Assert.Equal(rows, StockUiChatWindow.RowsThatFit(Log8Height - strip - 1, 8, size));
        }

        [Fact]
        public void RetailSize_KeepsRetailHeights()
        {
            Assert.Equal(22, StockUiChatWindow.InputHeight(22, 1));
            Assert.Equal(20, StockUiHelpBar.BoxHeight(20, 1));
            Assert.Equal(56, StockUiCheckWindow.CommentHeight(56, 3, 1));
            Assert.Equal(1.5f, StockUiHud.AtLeastOneRow(1.5f, 1));
        }

        [Fact]
        public void HelpBar_GrowsARowPerSize() => Assert.Equal(20 + 32, StockUiHelpBar.BoxHeight(20, 3));

        [Fact]
        public void OpenLog_IsAtLeastOneRowOfTheTextSize_WhileOpeningAndClosingAsBefore()
        {
            Assert.Equal(2, StockUiHud.AtLeastOneRow(1, 2));  // a one-line window holds one 2x row
            Assert.Equal(5, StockUiHud.AtLeastOneRow(5, 2));
            Assert.Equal(0.4f, StockUiHud.AtLeastOneRow(0.4f, 2)); // a window sliding shut is left alone
        }

        [Fact]
        public void CheckComment_WrapsAgainAtALargerSize_AndTheWindowGrowsToFit()
        {
            // A fixed advance of 7 px a character: the comment window's 182 - 12 = 170 px hold 24 characters at 1x, 12 at 2x.
            static float Measure(string text) => text.Length * 7f;
            var lines = new[] { "Selling crystals cheap", "Come see!" };
            Assert.Equal(lines, StockUiCheckWindow.CommentRows(lines, Measure, 182, 1));
            var rows = StockUiCheckWindow.CommentRows(lines, Measure, 182, 2);
            Assert.Equal(new[] { "Selling", "crystals", "cheap", "Come see!" }, rows);
            Assert.Equal(4 + 4 * 32 + 4, StockUiCheckWindow.CommentHeight(56, rows.Count, 2));
            // At most three of the message's own lines, as retail.
            Assert.Equal(3, StockUiCheckWindow.CommentRows(new[] { "a", "b", "c", "d" }, Measure, 182, 1).Count);
        }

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
}
}

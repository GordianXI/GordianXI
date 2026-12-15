// tests/Gordian.App.Tests/Graphics/StockUiLogWindowHeightTests.cs
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>A log window's height and rows against retail (#1207).</summary>
    public class StockUiLogWindowHeightTests
    {
        /// <summary>
        /// Retail's log window is its DAT frame, 6 + 16 px a line between the borders' outer rows (local LSB, 2026-12-14: 898 to
        /// 1063 at ten lines; the bright middle rows 163, 147 and 131 px apart at ten, nine and eight), with no band above the
        /// first row.
        /// </summary>
        [Theory]
        [InlineData(1, 22)]
        [InlineData(4, 70)]
        [InlineData(7, 118)]
        [InlineData(8, 134)]
        [InlineData(10, 166)]
        public void TheWindow_IsSixPlusSixteenALine(int lines, float height) =>
            Assert.Equal(height, StockUiChatWindow.WindowHeight(lines));

        /// <summary>Below one line the window shrinks to nothing, without a jump at one line.</summary>
        [Fact]
        public void BelowOneLine_TheWindowShrinksToNothing()
        {
            Assert.Equal(0, StockUiChatWindow.WindowHeight(0));
            Assert.Equal(11, StockUiChatWindow.WindowHeight(0.5f));
            Assert.Equal(StockUiChatWindow.WindowHeight(1), StockUiChatWindow.WindowHeight(0.999f), 0.1);
        }

        /// <summary>
        /// Every line's row fits in the window above the bottom padding, none more; with the input line open (22 px and 1 px
        /// above it) an eight-line window shows six rows, as retail.
        /// </summary>
        [Theory]
        [InlineData(4)]
        [InlineData(8)]
        [InlineData(10)]
        public void EveryLine_HasItsRow(int lines)
        {
            float height = StockUiChatWindow.WindowHeight(lines);
            Assert.Equal(lines, StockUiChatWindow.RowsThatFit(height - StockUiChatWindow.BottomPadding, 20));
            Assert.Equal(lines - 2, StockUiChatWindow.RowsThatFit(height - 23, 20));
        }
    }
}

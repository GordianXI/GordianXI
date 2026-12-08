// tests/Gordian.App.Tests/Graphics/StockUiDragOverlayLabelTests.cs
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>Where the unlocked UI's overlay puts a window's id label (round 2 of the #211 test).</summary>
    public class StockUiDragOverlayLabelTests
    {
        private static StockUiDragRegion Region(string id, float x, float y, float w, float h, bool placeholder = false) =>
            new(id, new UiMenuFrame(), x, y, 1, x, y, w, h, placeholder);

        [Fact]
        public void WindowLabel_SitsInsideTheTopLeftCorner()
        {
            Assert.Equal((104f, 203f), StockUiDragOverlay.LabelOrigin(Region(StockUiWindowIds.Party, 100, 200, 300, 120), 40, 12));
        }

        [Fact]
        public void ChatInputLabel_SitsAboveTheLine_RightAligned_SoItNeverCoversTypedText()
        {
            var input = Region(StockUiWindowIds.ChatInput, 10, 1000, 500, 20, placeholder: true);
            var (x, y) = StockUiDragOverlay.LabelOrigin(input, 80, 12);
            Assert.Equal(10 + 500 - 80 - 4f, x);
            Assert.Equal(1000 - 12 - 1f, y);
            Assert.True(y + 12 <= input.Y); // clear of the line's text
        }

        [Fact]
        public void ChatInputLabel_AtTheTopOfTheScreen_GoesBelowTheLine()
        {
            var (_, y) = StockUiDragOverlay.LabelOrigin(Region(StockUiWindowIds.ChatInput, 0, 4, 500, 20), 80, 12);
            Assert.Equal(25f, y);
        }
    }
}

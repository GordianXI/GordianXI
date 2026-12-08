// tests/Gordian.App.Tests/Graphics/StockUiDragOverlayLabelTests.cs
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>Which windows the unlocked UI's overlay labels (round 3 of the #211 test).</summary>
    public class StockUiDragOverlayLabelTests
    {
        private static StockUiDragRegion Region(string id, bool placeholder = false) =>
            new(id, new UiMenuFrame(), 10, 1000, 1, 10, 1000, 500, 20, placeholder);

        [Fact]
        public void Windows_AreLabelled()
        {
            Assert.True(StockUiDragOverlay.ShowsLabel(Region(StockUiWindowIds.Party)));
            Assert.True(StockUiDragOverlay.ShowsLabel(Region(StockUiWindowIds.Log)));
            Assert.True(StockUiDragOverlay.ShowsLabel(Region(StockUiWindowIds.StatusIcons, placeholder: true)));
        }

        [Fact]
        public void ClosedChatInput_IsLabelled() =>
            Assert.True(StockUiDragOverlay.ShowsLabel(Region(StockUiWindowIds.ChatInput, placeholder: true))); // "chat (empty)"

        [Fact]
        public void OpenChatInput_HasNoLabel_SoTypedTextIsClear() =>
            Assert.False(StockUiDragOverlay.ShowsLabel(Region(StockUiWindowIds.ChatInput)));
    }
}

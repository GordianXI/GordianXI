// tests/Gordian.App.Tests/Graphics/StockUiWindowBorderTests.cs
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>Where a window's client border starts (#1023: the Raise window's art starts above its frame).</summary>
    public class StockUiWindowBorderTests
    {
        private static UiSpritePart Part(string texture, short top, short bottom) => new()
        {
            TextureName = texture,
            TopLeft = new UiPoint(0, top), TopRight = new UiPoint(112, top),
            BottomLeft = new UiPoint(0, bottom), BottomRight = new UiPoint(112, bottom),
        };

        [Fact]
        public void BorderTop_FollowsABackgroundAuthoredAboveTheFrame()
        {
            // resynus: its newtex runs from y -8 to 56, the question's glyphs from y -4.
            var raise = new UiImage { Parts = new[] { Part("menu    newtex", -8, 56), Part("FONT    font", -4, 7) } };
            Assert.Equal(-8, StockUiRenderer.BorderTop(raise));
        }

        [Fact]
        public void BorderTop_IsTheFramesTop_ForEveryOtherWindow()
        {
            // comyn's background starts at 0; a glyph above the frame (a title) does not move the border.
            var comyn = new UiImage { Parts = new[] { Part("menu    newtex", 0, 88), Part("FONT    font", -6, 4) } };
            Assert.Equal(0, StockUiRenderer.BorderTop(comyn));
        }
    }
}

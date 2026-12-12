// tests/Gordian.App.Tests/Graphics/StockUiNamePlateSizeTests.cs
using System.Numerics;
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// A name plate's size by view depth, as retail sizes it (#1021: both clients posed at the same eye in Bastok Mines,
    /// 2026-12-10, 1920 x 1080). Retail's capitals were 21 px tall at 3-5 yalms, 17 at 7, 12 at 10, 8-9 at 14, 6-7 at 20
    /// and 5 at 28; the fontshp capital is 9 font pixels tall. GordianXI follows it to about 19.5 yalms.
    /// </summary>
    public class StockUiNamePlateSizeTests
    {
        private const float CapitalFontPixels = 9;

        [Theory]
        [InlineData(3f, 21f)]
        [InlineData(5f, 21f)]
        [InlineData(7f, 17f)]
        [InlineData(10f, 12f)]
        [InlineData(14f, 8.8f)]
        [InlineData(19f, 6.9f)]
        public void CapitalHeight_FollowsRetailByDepth(float depth, float pixels)
        {
            Assert.Equal(pixels, StockUiNamePlates.ScaleFor(depth, 1080) * CapitalFontPixels, 0.35f);
        }

        /// <summary>
        /// Past about 19.5 yalms the plates shrink more slowly than retail's, so the bitmap glyphs don't go far below 0.75 and
        /// shimmer (the maintainer's Windows test, #1021): still smaller with every yalm, never a fixed size.
        /// </summary>
        [Theory]
        [InlineData(22f, 0.71f)]
        [InlineData(28f, 0.65f)]
        [InlineData(50f, 0.52f)]
        public void FarPlates_ShrinkMoreSlowlyThanRetail(float depth, float scale)
        {
            Assert.Equal(scale, StockUiNamePlates.ScaleFor(depth, 1080), 0.01f);
            float retail = StockUiNamePlates.ScaleTimesDepth / depth + StockUiNamePlates.ScaleOffset;
            Assert.True(StockUiNamePlates.ScaleFor(depth, 1080) > retail);
            Assert.True(StockUiNamePlates.ScaleFor(depth + 1, 1080) < StockUiNamePlates.ScaleFor(depth, 1080));
        }

        [Fact]
        public void SoftFloor_JoinsRetailsCurveWithoutAJump()
        {
            // 12.44 / d + 0.111 = 0.75 at d = 19.47.
            const float joint = 12.44f / (0.75f - 0.111f);
            Assert.Equal(StockUiNamePlates.ScaleFor(joint - 0.01f, 1080), StockUiNamePlates.ScaleFor(joint + 0.01f, 1080), 0.002f);
        }

        [Fact]
        public void Size_ScalesWithScreenHeightAndTheSizeSetting()
        {
            float at1080 = StockUiNamePlates.ScaleFor(10, 1080);
            Assert.Equal(at1080 * 2, StockUiNamePlates.ScaleFor(10, 2160), 0.001f);
            Assert.Equal(at1080 * 1.5f, StockUiNamePlates.ScaleFor(10, 1080, 1.5f), 0.001f);
            // The cap applies before the size setting, so a magnified plate (the sub-target's, #356) still doubles up close.
            Assert.Equal(StockUiNamePlates.MaxScale * 2, StockUiNamePlates.ScaleFor(2, 1080, 2f), 0.001f);
        }

        /// <summary>
        /// #1021: the icon and the name are centred together on the anchor, stretched sideways by 1.69, the name's centre
        /// 6.3 font pixels below the anchor (the bounds the target cursor reads), the stars 19 font pixels over the name.
        /// </summary>
        [Fact]
        public void Layout_CentresIconAndNameTogether_StretchedAndDropped()
        {
            var anchor = new NamePlateAnchor(1, new Vector2(500, 300), 10);
            float s = StockUiNamePlates.ScaleFor(10, 1080);
            var at = StockUiNamePlates.Layout(anchor, nameFontWidth: 40, lineFontHeight: 12, hasIcon: true, jobMaster: true, screenHeight: 1080);

            float iconWidth = (16 + StockUiNamePlates.IconGap) * s * StockUiNamePlates.WidthStretch;
            Assert.Equal(s, at.Scale, 0.001f);
            Assert.Equal(40 * s * StockUiNamePlates.WidthStretch, at.NameWidth, 0.01f);
            Assert.Equal(at.GroupLeft + iconWidth, at.NameLeft, 0.01f);
            Assert.Equal(500f, (at.GroupLeft + at.NameLeft + at.NameWidth) * 0.5f, 0.01f); // the group's middle on the anchor
            Assert.Equal(300 + StockUiNamePlates.NameDrop * s, at.Bounds.Center.Y, 0.01f);
            Assert.Equal(500f, at.Bounds.Center.X, 0.01f);
            Assert.Equal(at.NameTop - 19 * s, at.Bounds.Top, 0.01f);
            Assert.Equal(12 * s, at.Bounds.GlyphHeight, 0.01f);

            var plain = StockUiNamePlates.Layout(anchor, 40, 12, hasIcon: false, jobMaster: false, screenHeight: 1080);
            Assert.Equal(500f, plain.NameLeft + plain.NameWidth * 0.5f, 0.01f);
            Assert.Equal(plain.NameTop, plain.Bounds.Top, 0.01f);
        }
    }
}

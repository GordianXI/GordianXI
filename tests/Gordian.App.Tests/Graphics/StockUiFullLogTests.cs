// tests/Gordian.App.Tests/Graphics/StockUiFullLogTests.cs
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The full-screen log's place, page and scrollbar against retail (#1083).</summary>
    public class StockUiFullLogTests
    {
        /// <summary>
        /// The full-screen log stands at the <c>fulllog</c> window's authored y, 2 px under the help bar that stays up over it,
        /// and moves down with a larger help bar (#1083, #621); the log's help bar reads retail's lines (#1083).
        /// </summary>
        [Fact]
        public void TheFullLog_StandsUnderTheHelpBar()
        {
            Gordian.Tests.Shared.RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(Gordian.Tests.Shared.RetailData.GameDirectory!);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            Assert.NotNull(library);
            Assert.Equal(48, StockUiChatWindow.FullLogTop(library!, 1, 1, 1920, 1080), 3);
            Assert.Equal(96, StockUiChatWindow.FullLogTop(library!, 2, 2, 1920, 1080), 3);
            // The help bar at 1.5x ends at 69: the log 2 px under it.
            Assert.Equal(71, StockUiChatWindow.FullLogTop(library!, 1.5f, 1, 1920, 1080), 3);

            Assert.True(rm.TryGetString(Gordian.Core.Resources.Models.DMsgCategory.MenuTitles, StockUiChatWindow.LogHelpTitle, out var title));
            Assert.Equal("Log Window", title);
            Assert.True(rm.TryGetString(Gordian.Core.Resources.Models.DMsgCategory.MenuHelp, StockUiChatWindow.LogHelpText, out var help));
            Assert.Equal("Press the confirm button to display full-screen log window.", help);
        }

        /// <summary>
        /// A tall full log uses at most 50 rows, held against the bottom with the top left empty; a short one uses every row
        /// that fits above the bottom room (retail at 1920 x 1080 showed 50 of about 63, #1083).
        /// </summary>
        [Fact]
        public void ThePage_IsAtMostFiftyRows_HeldAtTheBottom()
        {
            float RowsHeight(int rows) => StockUiChatWindow.FullLogRowTop + rows * StockUiChatWindow.RowPitch + StockUiChatWindow.BottomPadding;
            Assert.Equal((63, 50), StockUiChatWindow.FullLogPage(RowsHeight(63), StockUiChatWindow.BottomPadding));
            Assert.Equal((50, 50), StockUiChatWindow.FullLogPage(RowsHeight(50), StockUiChatWindow.BottomPadding));
            Assert.Equal((20, 20), StockUiChatWindow.FullLogPage(RowsHeight(20), StockUiChatWindow.BottomPadding));
            Assert.Equal((1, 1), StockUiChatWindow.FullLogPage(0, StockUiChatWindow.BottomPadding));
        }

        /// <summary>
        /// The scrollbar's thumb (#1222): at the newest lines it covers the page's share at the track's bottom; scrolled back it
        /// rises by the lines scrolled, and stops at the top.
        /// </summary>
        [Fact]
        public void TheScrollbarThumb_SitsAtTheBottomAtTheNewestLines()
        {
            Assert.Equal(20, StockUiChatWindow.FullLogFirstLine(total: 70, rows: 50, scroll: 0));
            Assert.Equal(15, StockUiChatWindow.FullLogFirstLine(total: 70, rows: 50, scroll: 5));
            Assert.Equal(0, StockUiChatWindow.FullLogFirstLine(total: 70, rows: 50, scroll: 40));
            Assert.Equal(0, StockUiChatWindow.FullLogFirstLine(total: 12, rows: 50, scroll: 0));
        }

        /// <summary>
        /// The scrollbar shows only while a line of the tab is not wholly on the page (one out of view, or a wrapped line cut at
        /// the top) or the page is scrolled back; with every line in view there is none, as in retail (#1083).
        /// </summary>
        [Fact]
        public void TheScrollbar_ShowsOnlyWithLinesOutOfView()
        {
            Assert.False(StockUiChatWindow.ShowsFullLogScrollbar(total: 12, wholeLines: 12, scroll: 0));
            Assert.True(StockUiChatWindow.ShowsFullLogScrollbar(total: 70, wholeLines: 50, scroll: 0));
            Assert.True(StockUiChatWindow.ShowsFullLogScrollbar(total: 49, wholeLines: 48, scroll: 0)); // the oldest line cut
            Assert.True(StockUiChatWindow.ShowsFullLogScrollbar(total: 70, wholeLines: 50, scroll: 5));
        }

        /// <summary>
        /// The full log's body over a window taller than the <c>fulllog</c> frame (#1083): the layered background keeps its authored
        /// 384 px (only stretched across), and the rows below are one part from its bottom edge to the window's, in its bottom
        /// colours, its texture rows running on; a window no taller than authored has no part below and keeps its stretch.
        /// </summary>
        [Fact]
        public void TheLayeredBody_KeepsTheGradientAtItsAuthoredHeight_AndFillsBelow()
        {
            var top = new UiColor(64, 64, 64, 64);
            var bottom = new UiColor(127, 127, 127, 127);
            var part = new UiSpritePart
            {
                TopLeft = new UiPoint(0, 0), TopRight = new UiPoint(366, 0), BottomLeft = new UiPoint(0, 384), BottomRight = new UiPoint(366, 384),
                SourceX = 0, SourceY = 0, SourceWidth = 366, SourceHeight = 384, TextureName = "menu    newtex",
                ColorTopLeft = top, ColorTopRight = top, ColorBottomLeft = bottom, ColorBottomRight = bottom,
            };
            var tall = new UiStretch(183, 400, 192, 600);
            var (across, below) = StockUiRenderer.LayeredBodyParts(part, tall);
            Assert.Equal(new UiStretch(183, 400, float.MaxValue, 0), across);
            Assert.NotNull(below);
            Assert.Equal(new UiPoint(0, 384), below!.TopLeft);
            Assert.Equal(new UiPoint(366, 984), below.BottomRight);
            Assert.Equal((384, 600), ((int)below.SourceY, (int)below.SourceHeight));
            Assert.Equal(bottom, below.ColorTopLeft);
            Assert.Equal(bottom, below.ColorBottomRight);
            Assert.Equal(part.TextureName, below.TextureName);

            var shorter = new UiStretch(183, 400, 192, -100);
            Assert.Equal((shorter, (UiSpritePart?)null), StockUiRenderer.LayeredBodyParts(part, shorter));
        }

        /// <summary>
        /// The selected log's pointer is retail's small arrowhead (#1083, PR #1126 review): its tip at the image's top-left, its
        /// lit edge running right and down to about (7, 5), its tail down to about (4, 10), and nothing outside that.
        /// </summary>
        [Fact]
        public void TheSelectionPointer_IsASmallArrowheadPointingUpLeft()
        {
            var art = StockUiPointerArt.Selection;
            byte Alpha(int x, int y) => art.RgbaPixels[(y * art.Width + x) * 4 + 3];
            Assert.True(art.Width <= 10 && art.Height <= 12, $"{art.Width} x {art.Height}");
            Assert.True(Alpha(0, 0) > 0);       // the tip
            Assert.Equal(255, Alpha(4, 4));     // inside, near the lit edge
            Assert.Equal(255, Alpha(3, 6));     // inside, toward the tail
            Assert.Equal(0, Alpha(8, 0));       // above the lit edge
            Assert.Equal(0, Alpha(0, 10));      // left of the tail
            Assert.True(art.RgbaPixels[(4 * art.Width + 4) * 4] > art.RgbaPixels[(6 * art.Width + 3) * 4]); // lit edge brighter
        }
    }
}

// tests/Gordian.App.Tests/Graphics/StockUiWindowPlacementTests.cs
using System.Collections.Generic;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The shared window placement rules (#418): companions at their authored offset, windows on the log's top edge.</summary>
    public class StockUiWindowPlacementTests
    {
        [Fact]
        public void Beside_KeepsTheAuthoredOffsetAtTheParentsScale()
        {
            var parent = new UiMenuFrame { X = 16, Y = 48 };
            var at = StockUiWindowPlacement.Beside(new StockUiPlacement(100, 200, 2, false), parent, 130, 240);
            Assert.Equal(new StockUiPlacement(100 + 114 * 2, 200 + 192 * 2, 2, false), at);
        }

        [Fact]
        public void TopOnLog_SitsOnWindow1_ElseTheScreensBottom_ElseTheFallback()
        {
            // On Window 1's top edge.
            Assert.Equal(700 - 72, StockUiWindowPlacement.TopOnLog(new StockUiScreen(1280, 900, 700), 1, 72, 240));
            // The log hidden: the screen's bottom less the margin, or the window's own place when it has one.
            Assert.Equal(900 - StockUiWindowPlacement.BottomMargin * 2 - 72, StockUiWindowPlacement.TopOnLog(new StockUiScreen(1280, 900, null), 2, 72, 240));
            Assert.Equal(500, StockUiWindowPlacement.TopOnLog(new StockUiScreen(1280, 900, null), 1, 72, 240, hiddenLogTop: 500));
            // No screen: the authored place; never above the top.
            Assert.Equal(240, StockUiWindowPlacement.TopOnLog(default, 1, 72, 240));
            Assert.Equal(0, StockUiWindowPlacement.TopOnLog(new StockUiScreen(1280, 900, 40), 1, 72, 240));
            Assert.False(StockUiWindowPlacement.HasScreen(default));
        }

        /// <summary>
        /// #1338: the item info box's bottom border stands 5 px above the log's on retail, 2 px further up than a window on
        /// the log's edge; with the log hidden it keeps the screen's bottom.
        /// </summary>
        [Fact]
        public void ItemInfoTopOnLog_StandsTwoPixelsAboveTheLog_ButNotOnTheScreensBottom()
        {
            Assert.Equal(700 - 72 - 2, StockUiWindowPlacement.ItemInfoTopOnLog(new StockUiScreen(1280, 900, 700), 1, 72, 240));
            Assert.Equal(700 - 144 - 4, StockUiWindowPlacement.ItemInfoTopOnLog(new StockUiScreen(1280, 900, 700), 2, 144, 240));
            Assert.Equal(900 - StockUiWindowPlacement.BottomMargin * 2 - 72, StockUiWindowPlacement.ItemInfoTopOnLog(new StockUiScreen(1280, 900, null), 2, 72, 240));
            Assert.Equal(240, StockUiWindowPlacement.ItemInfoTopOnLog(default, 1, 72, 240));
        }

        /// <summary>
        /// #1257: with Vertical, Window 2 stacked on Window 1 is the log's top, as retail; Horizontal, a moved Window 2 or none
        /// drawn leaves the log's top on Window 1.
        /// </summary>
        [Fact]
        public void TheLogsTop_IsWindow2s_OnlyWhileStackedOnWindow1()
        {
            Assert.Equal(764, StockUiWindowPlacement.LogTop(916, 764, window2Moved: false, horizontal: false));
            Assert.Equal(916, StockUiWindowPlacement.LogTop(916, 916, window2Moved: false, horizontal: true));
            Assert.Equal(916, StockUiWindowPlacement.LogTop(916, 300, window2Moved: true, horizontal: false));
            Assert.Equal(916, StockUiWindowPlacement.LogTop(916, null, window2Moved: false, horizontal: false));
        }

        [Fact]
        public void AnEventQuestion_StandsOnTheLog_UnlessMoved()
        {
            // #1175: retail's box (366 x 88) ends on Window 1's top border at any line count. Retail on local LSB at UI 1:1:
            // the log's top border at 995, 931 and 915 (4, 8 and 9 lines), the box's top at 905, 841 and 825.
            var query = new UiMenuDefinition
            {
                Name = StockUiMenuController.QueryMenu,
                Frame = new UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88, Anchor = UiAnchor.BottomLeft },
                Buttons = new List<UiMenuButton> { new() { ButtonId = 1, X = 28, Y = 28, Width = 132, Height = 16 } },
            };
            var menus = new StockUiMenuController { Library = UiResourceLibrary.FromDefinitions(new[] { query }) };
            var open = menus.OpenQuery(new[] { "What do you want to know about?" },
                new[] { new StockUiQueryOption(1, "The Mog Safe."), new StockUiQueryOption(2, "Storage."), new StockUiQueryOption(3, "The Delivery Box.") }, 0, _ => { });
            Assert.NotNull(open);
            Assert.True(StockUiWindowPlacement.StandsOnLog(open));
            Assert.True(StockUiWindowPlacement.SubMenuStandsOnLog(open));

            // Window 1's top edge 88 px below each box top (the frames' own edge lines make the 2-3 px between them on screen).
            foreach (var (logTop, boxTop) in new[] { (993f, 905f), (929f, 841f), (913f, 825f) })
                Assert.Equal(boxTop, StockUiWindowPlacement.RootTopOnLog(open, moved: false, logTop, 1, 1080));
            // Moved with /uilayout query, or no log on screen: it keeps its own place.
            Assert.Null(StockUiWindowPlacement.RootTopOnLog(open, moved: true, 929, 1, 1080));
            Assert.Null(StockUiWindowPlacement.RootTopOnLog(open, moved: false, null, 1, 1080));
            // Kept on screen when the log stands higher than the box is tall.
            Assert.Equal(0, StockUiWindowPlacement.RootTopOnLog(open, moved: false, 40, 1, 1080));
        }

        [Fact]
        public void TheCommandMenu_StandsTwoPixelsAboveTheLog()
        {
            // #1173: the command menu's bottom border 5 px above the log's in retail (local LSB, 2026-12-13), 2 px higher
            // than the windows that stand on the log (CommandMenuLogGap), at the menu's scale.
            var buttons = new List<UiMenuButton>();
            for (short b = 1; b <= 10; b++) buttons.Add(new UiMenuButton { ButtonId = b, X = 8, Y = (short)(8 + (b - 1) * 16), Width = 80, Height = 16 });
            var template = new UiMenuDefinition
            {
                Name = StockUiCommandMenu.Template,
                Frame = new UiMenuFrame { X = 16, Y = 128, Width = 112, Height = 176, Anchor = UiAnchor.BottomLeft },
                Buttons = buttons,
            };
            var menus = new StockUiMenuController { Library = UiResourceLibrary.FromDefinitions(new[] { template }) };
            Assert.True(menus.OpenCommandMenu(new StockUiTargetContext(StockUiTargetKind.Self, 1, "Me")));
            var open = menus.Top!;
            float height = open.Menu.Frame.Height;
            Assert.Equal(929 - 2 - height, StockUiWindowPlacement.RootTopOnLog(open, moved: false, 929, 1, 1080));
            Assert.Equal(929 - 2 * 2 - height * 2, StockUiWindowPlacement.RootTopOnLog(open, moved: false, 929, 2, 1080));
        }
    }
}

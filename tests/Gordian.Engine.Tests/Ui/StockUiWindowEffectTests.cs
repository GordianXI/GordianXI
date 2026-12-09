// tests/Gordian.Engine.Tests/Ui/StockUiWindowEffectTests.cs
using System;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The stock windows' opening and closing effect (#698), against AkadenTK's retail frame counts.</summary>
    public class StockUiWindowEffectTests
    {
        private const double Frame = StockUiWindowEffect.FrameSeconds;

        private static StockUiOpenMenu Window(string name, short x = 0, short y = 0, short width = 112, short height = 202) =>
            new(new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = x, Y = y, Width = width, Height = height } },
                null, Array.Empty<string>(), null);

        [Fact]
        public void Opening_ShowsTheContentsOnFrame12_ThePanelsBefore()
        {
            // Retail's main menu and Items list: 12 frames at 30 fps from the first panel to the rows (0.40 s).
            Assert.Equal(0.4, StockUiWindowEffect.OpenSeconds, 6);
            for (int f = 0; f < 12; f++)
            {
                var effect = StockUiWindowEffect.Opening((f + 0.5) * Frame);
                Assert.False(effect.ShowsContents, $"frame {f}");
                Assert.True(effect.GhostScale > 0 || effect.PanelScale > 0, $"frame {f} draws nothing");
            }
            Assert.True(StockUiWindowEffect.Opening(12 * Frame).ShowsContents);
            Assert.Equal(StockUiWindowEffectFrame.Done, StockUiWindowEffect.Opening(5));
        }

        [Fact]
        public void Opening_FollowsTheRetailStrip()
        {
            // The ghost: a small filled panel at frame 0 growing to the window's size by frame 7, fading, gone at 8.
            var first = StockUiWindowEffect.Opening(0);
            Assert.InRange(first.GhostScale, 0.1f, 0.16f);
            Assert.Equal(1f, first.GhostOpacity, 3);
            Assert.Equal(0f, first.PanelScale);
            Assert.InRange(StockUiWindowEffect.Opening(7 * Frame).GhostScale, 0.95f, 1.0f);
            Assert.True(StockUiWindowEffect.Opening(4 * Frame).GhostOpacity < StockUiWindowEffect.Opening(1 * Frame).GhostOpacity);
            Assert.Equal(0f, StockUiWindowEffect.Opening(8 * Frame).GhostScale);
            // The filled panel inside it from frame 3, about half the size at frame 8.
            Assert.Equal(0f, StockUiWindowEffect.Opening(2 * Frame).PanelScale);
            Assert.InRange(StockUiWindowEffect.Opening(4 * Frame).PanelScale, 0.12f, 0.18f);
            Assert.InRange(StockUiWindowEffect.Opening(8 * Frame).PanelScale, 0.5f, 0.6f);
            Assert.Equal(1f, StockUiWindowEffect.Opening(8 * Frame).PanelOpacity);
            // Then larger than the window for frames 9-11 (1.30 to 1.48 of its size), see-through.
            var over = StockUiWindowEffect.Opening(9 * Frame);
            Assert.InRange(over.PanelScale, 1.28f, 1.32f);
            Assert.True(over.PanelOpacity < 1);
            Assert.InRange(StockUiWindowEffect.Opening(11 * Frame).PanelScale, 1.45f, 1.5f);
        }

        [Fact]
        public void Closing_ShrinksTheOversizedPanelAwayIn3Frames()
        {
            Assert.InRange(StockUiWindowEffect.Closing(0).PanelScale, 1.28f, 1.32f);
            Assert.True(StockUiWindowEffect.Closing(2 * Frame).PanelScale < StockUiWindowEffect.Closing(1 * Frame).PanelScale);
            Assert.Equal(StockUiWindowEffectFrame.Nothing, StockUiWindowEffect.Closing(3 * Frame));
            Assert.False(StockUiWindowEffect.Closing(0).ShowsContents);
        }

        [Fact]
        public void Tracker_OpensANewWindow_AndKeepsAnOpenOneDrawn()
        {
            var effects = new StockUiWindowEffects();
            var main = Window("menuwind");
            effects.Update(new[] { main }, 10, enabled: true);
            effects.Placed(main, new StockUiPlacement(100, 50, 1, false));
            effects.EndFrame(10);
            Assert.False(effects.Opening(main, 10).ShowsContents);
            Assert.True(effects.Opening(main, 10).GhostScale > 0); // nothing collapsed with it: the ghost shows from the first frame
            Assert.True(effects.Opening(main, 10.4).ShowsContents);
            // The help bar opened with it fades in over the same 0.4 s.
            Assert.Equal(0f, effects.HelpBarOpacity(10));
            Assert.Equal(0.5f, effects.HelpBarOpacity(10.2), 3);
            Assert.Equal(1f, effects.HelpBarOpacity(11));
            // Next frames, unchanged: no restart.
            effects.Update(new[] { main }, 10.5, enabled: true);
            Assert.True(effects.Opening(main, 10.5).ShowsContents);
        }

        [Fact]
        public void Tracker_AWindowThatReplacesAnother_CollapsesTheOld_AndShowsItsFirstPanelAfter()
        {
            // Retail's item action menu: the Options window it replaces collapses over ~3 frames, then 9 frames to its contents.
            var effects = new StockUiWindowEffects();
            var items = Window("inventor", 16, 48, 182, 190);
            effects.Update(new[] { items }, 0, enabled: true);
            effects.Placed(items, new StockUiPlacement(16, 48, 1, false));
            effects.EndFrame(0);

            var action = Window("itemctrl", 16, 240, 112, 56);
            effects.Update(new[] { items, action }, 5, enabled: true);
            // The action menu covers the list: the HUD draws only the action menu.
            effects.Placed(action, new StockUiPlacement(16, 240, 1, false));
            effects.EndFrame(5);
            var closing = Assert.Single(effects.Closing);
            Assert.Same(items, closing.Menu);
            Assert.Equal(new StockUiPlacement(16, 48, 1, false), closing.Placement);

            Assert.Equal(StockUiWindowEffectFrame.Nothing, effects.Opening(action, 5 + Frame));
            Assert.False(effects.Opening(action, 5 + 3.5 * Frame).ShowsContents);
            Assert.True(effects.Opening(action, 5 + 3.5 * Frame).PanelScale > 0 || effects.Opening(action, 5 + 3.5 * Frame).GhostScale > 0);
            Assert.True(effects.Opening(action, 5 + 12 * Frame).ShowsContents);
            // The collapse ends.
            effects.Update(new[] { items, action }, 5 + 4 * Frame, enabled: true);
            Assert.Empty(effects.Closing);
        }

        [Fact]
        public void Tracker_AClosedWindowCollapses_ARebuiltOneDoesNotOpenAgain()
        {
            var effects = new StockUiWindowEffects();
            var page1 = Window("menuwind", 400, 48);
            effects.Update(new[] { page1 }, 0, enabled: true);
            effects.Placed(page1, new StockUiPlacement(400, 48, 1, false));
            effects.EndFrame(0);

            // The main menu's page turn swaps in a window with the same frame: no effect.
            var page2 = Window("socialme", 400, 48);
            effects.Update(new[] { page2 }, 1, enabled: true);
            effects.Placed(page2, new StockUiPlacement(400, 48, 1, false));
            effects.EndFrame(1);
            Assert.True(effects.Opening(page2, 1).ShowsContents);
            Assert.Empty(effects.Closing);

            // Closed with Cancel: it collapses where it was.
            effects.Update(Array.Empty<StockUiOpenMenu>(), 2, enabled: true);
            effects.EndFrame(2);
            Assert.Same(page2, Assert.Single(effects.Closing).Menu);
            Assert.Equal(1f, effects.HelpBarOpacity(2));
        }

        [Fact]
        public void Tracker_WindowEffectOff_OrMenusSteppedAside_DrawsWindowsAtOnce()
        {
            var effects = new StockUiWindowEffects();
            var main = Window("menuwind");
            effects.Update(new[] { main }, 0, enabled: false);
            Assert.True(effects.Opening(main, 0).ShowsContents);

            // While the menus step aside (sub-targeting) a window that opened does not play its effect when they come back.
            var other = new StockUiWindowEffects();
            other.Update(new[] { main }, 0, enabled: true, visible: false);
            other.Update(new[] { main }, 1, enabled: true);
            other.EndFrame(1);
            Assert.True(other.Opening(main, 1).ShowsContents);
            Assert.Empty(other.Closing);
        }
    }
}

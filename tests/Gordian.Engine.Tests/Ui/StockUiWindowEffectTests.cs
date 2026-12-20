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
        public void Opening_FollowsTheRetailFrames()
        {
            // AkadenTK's main menu, 2026-12-12 (116 px wide): a solid panel 14, 28, 40 px wide on frames 0-2.
            var first = StockUiWindowEffect.Opening(0);
            Assert.Equal(0.12f, first.PanelScale, 2);
            Assert.Equal(1f, first.PanelOpacity);
            Assert.Equal(0f, first.GhostScale);
            Assert.Equal(0.34f, StockUiWindowEffect.Opening(2 * Frame).PanelScale, 2);
            // Frames 3-7: that panel turns see-through and grows to about the window's size while it fades; a second solid
            // panel grows inside it, speeding up, to half the size at frame 8, when the ghost is gone.
            var f3 = StockUiWindowEffect.Opening(3 * Frame);
            Assert.Equal(0.49f, f3.GhostScale, 2);
            Assert.True(f3.GhostOpacity is > 0 and < 1);
            Assert.Equal(0.12f, f3.PanelScale, 2);
            var f7 = StockUiWindowEffect.Opening(7 * Frame);
            Assert.Equal(0.93f, f7.GhostScale, 2);
            Assert.True(f7.GhostOpacity < f3.GhostOpacity);
            var f8 = StockUiWindowEffect.Opening(8 * Frame);
            Assert.Equal(0f, f8.GhostScale);
            Assert.Equal(0.50f, f8.PanelScale, 2);
            // Frames 9-11: solid and past the window's size (124 %, 130 %, 137 %).
            Assert.Equal(1.24f, StockUiWindowEffect.Opening(9 * Frame).PanelScale, 2);
            Assert.Equal(1.37f, StockUiWindowEffect.Opening(11 * Frame).PanelScale, 2);
            Assert.Equal(1f, StockUiWindowEffect.Opening(10 * Frame).PanelOpacity);
        }

        [Fact]
        public void Closing_IsTheOpeningBackwards_In10Frames_OrA3FrameCollapseWhenReplaced()
        {
            // Escape on the main menu: the oversized panel 134 % to 117 % on frames 0-2, then a small solid panel shrinking
            // (52 px down to 8 px wide) while the ghost fades; nothing by frame 10.
            Assert.Equal(1.34f, StockUiWindowEffect.Closing(0).PanelScale, 2);
            Assert.True(StockUiWindowEffect.Closing(0).GhostScale > StockUiWindowEffect.Closing(0).PanelScale);
            Assert.Equal(1.17f, StockUiWindowEffect.Closing(2 * Frame).PanelScale, 2);
            Assert.Equal(0.45f, StockUiWindowEffect.Closing(3 * Frame).PanelScale, 2);
            Assert.Equal(0.07f, StockUiWindowEffect.Closing(8 * Frame).PanelScale, 2);
            Assert.False(StockUiWindowEffect.Closing(9.5 * Frame).ShowsContents);
            Assert.Equal(StockUiWindowEffectFrame.Nothing, StockUiWindowEffect.Closing(10 * Frame));
            // A window another replaces (the main menu under Magic) collapses for only 3 frames.
            Assert.Equal(1.34f, StockUiWindowEffect.Closing(0, replaced: true).PanelScale, 2);
            Assert.Equal(StockUiWindowEffectFrame.Nothing, StockUiWindowEffect.Closing(3 * Frame, replaced: true));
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
            Assert.True(effects.Opening(main, 10).PanelScale > 0); // nothing collapsed with it: the first panel shows at once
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
            Assert.True(closing.Replaced);
            Assert.Equal(new StockUiPlacement(16, 48, 1, false), closing.Placement);

            Assert.Equal(StockUiWindowEffectFrame.Nothing, effects.Opening(action, 5 + Frame));
            Assert.False(effects.Opening(action, 5 + 3.5 * Frame).ShowsContents);
            Assert.True(effects.Opening(action, 5 + 3.5 * Frame).PanelScale > 0 || effects.Opening(action, 5 + 3.5 * Frame).GhostScale > 0);
            Assert.True(effects.Opening(action, 5 + 12 * Frame).ShowsContents);
            // The collapse ends.
            effects.Update(new[] { items, action }, 5 + 4 * Frame, enabled: true);
            effects.Placed(action, new StockUiPlacement(16, 240, 1, false));
            effects.EndFrame(5 + 4 * Frame);
            Assert.Empty(effects.Closing);

            // Escape on the action menu: it collapses and the list it covered opens again (retail's Options reopening).
            effects.Update(new[] { items }, 7, enabled: true);
            effects.Placed(items, new StockUiPlacement(16, 48, 1, false));
            effects.EndFrame(7);
            Assert.Same(action, Assert.Single(effects.Closing).Menu);
            Assert.False(effects.Opening(items, 7 + 6 * Frame).ShowsContents);
            Assert.True(effects.Opening(items, 7 + 12 * Frame).ShowsContents);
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
            var closed = Assert.Single(effects.Closing);
            Assert.Same(page2, closed.Menu);
            Assert.False(closed.Replaced); // nothing opened with it: the whole 10-frame close
            Assert.True(closed.At(2 + 5 * Frame).PanelScale > 0);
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

        [Fact]
        public void Tracker_OptionsAListShowsBesideItself_NeitherOpenNorCollapse_WhenPlusMovesTheCursor()
        {
            // Round 2 of the 2026-12-09 test: + / Y on the Items list puts the cursor on its Options, already on screen; the
            // window effect played on them again.
            var effects = new StockUiWindowEffects();
            var items = Window("inventor", 16, 48, 182, 190);
            effects.Update(new[] { items }, 0, enabled: true);
            effects.Placed(items, new StockUiPlacement(16, 48, 1, false));
            effects.EndFrame(0);

            var options = new StockUiOpenMenu(new UiMenuDefinition { Name = "itemsort", Frame = new UiMenuFrame { X = 400, Y = 16, Width = 96, Height = 64 } },
                items, Array.Empty<string>(), null) { IsItemOptions = true };
            Assert.True(options.IsShownCompanion);
            effects.Update(new[] { items, options }, 1, enabled: true);
            effects.Placed(items, new StockUiPlacement(16, 48, 1, false));
            effects.Placed(options, new StockUiPlacement(400, 16, 1, false));
            effects.EndFrame(1);
            Assert.True(effects.Opening(options, 1).ShowsContents);
            Assert.Equal(double.NegativeInfinity, effects.InputHeldUntil(options));
            Assert.Empty(effects.Closing);

            // + again: the cursor back on the list, the options still beside it.
            effects.Update(new[] { items }, 2, enabled: true);
            effects.Placed(items, new StockUiPlacement(16, 48, 1, false));
            effects.EndFrame(2);
            Assert.Empty(effects.Closing);
            Assert.True(effects.Opening(items, 2).ShowsContents);
        }

        [Fact]
        public void Tracker_HoldsInputOverTheFirst9FramesOfAnOpening()
        {
            // Retail acted on a Confirm pressed 0.1 s into the main menu's opening about 0.30 s in, where the oversized panel starts.
            Assert.Equal(0.3, StockUiWindowEffect.InputHoldSeconds, 6);
            var effects = new StockUiWindowEffects();
            var main = Window("menuwind");
            effects.Update(new[] { main }, 10, enabled: true);
            effects.Placed(main, new StockUiPlacement(100, 50, 1, false));
            effects.EndFrame(10);
            Assert.Equal(10.3, effects.InputHeldUntil(main), 6);

            var off = new StockUiWindowEffects();
            off.Update(new[] { main }, 10, enabled: false);
            Assert.Equal(double.NegativeInfinity, off.InputHeldUntil(main));
        }

        /// <summary>
        /// #1337: a window outside the stack (the synthesis result's box) opens over 12 frames from the frame it is first
        /// shown, and when it goes collapses over 10; with the effect off it comes and goes at once.
        /// </summary>
        [Fact]
        public void TransientWindow_OpensWhenShown_AndCollapsesWhenItGoes()
        {
            var effect = new StockUiTransientWindowEffect();
            var box = Window("iteminfo");
            Assert.Equal(StockUiWindowEffectFrame.Nothing, effect.Update(null, 1, enabled: true));

            Assert.False(effect.Update(box, 10, enabled: true).ShowsContents);
            Assert.False(effect.Update(box, 10 + 11 * Frame, enabled: true).ShowsContents);
            Assert.True(effect.Update(box, 10 + 12 * Frame, enabled: true).ShowsContents);
            Assert.True(effect.Update(box, 15, enabled: true).ShowsContents);

            var closing = effect.Update(null, 15.01, enabled: true);
            Assert.False(closing.ShowsContents);
            Assert.True(closing.PanelScale > 1, "the oversized panel first");
            Assert.True(effect.Update(null, 15.01 + 5 * Frame, enabled: true).PanelScale > 0);
            Assert.Equal(StockUiWindowEffectFrame.Nothing, effect.Update(null, 15.01 + 10 * Frame, enabled: true));

            // Another result opens again from its own first frame.
            var next = Window("iteminfo");
            Assert.False(effect.Update(next, 20, enabled: true).ShowsContents);

            var off = new StockUiTransientWindowEffect();
            Assert.True(off.Update(box, 10, enabled: false).ShowsContents);
            Assert.Equal(StockUiWindowEffectFrame.Nothing, off.Update(null, 15, enabled: false));
        }

        [Fact]
        public void TransientWindow_ResetWhileHidden_DoesNotCollapseAfterwards()
        {
            var effect = new StockUiTransientWindowEffect();
            var box = Window("iteminfo");
            Assert.True(effect.Update(box, 10, enabled: false).ShowsContents);

            // Zoning with the box up: no windows drawn, then the box is gone on arrival.
            effect.Reset();
            Assert.Equal(StockUiWindowEffectFrame.Nothing, effect.Update(null, 20, enabled: true));

            // Menus hidden and shown again with the box still up: it comes back whole, and a later result opens as usual.
            Assert.False(effect.Update(box, 30, enabled: true).ShowsContents);
            effect.Reset();
            Assert.True(effect.Update(box, 30.1, enabled: true).ShowsContents);
            Assert.False(effect.Update(Window("iteminfo"), 40, enabled: true).ShowsContents);
        }
    }
}

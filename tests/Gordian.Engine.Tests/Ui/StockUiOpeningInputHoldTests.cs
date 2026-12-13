// tests/Gordian.Engine.Tests/Ui/StockUiOpeningInputHoldTests.cs
using System.Collections.Generic;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// Confirm and the arrows pressed while a window opens wait for the hold's end and then act, as retail's do (#698, round 2
    /// of the 2026-12-09 test: the maintainer chose retail's hold).
    /// </summary>
    public class StockUiOpeningInputHoldTests
    {
        private static StockUiMenuController Controller(out List<StockUiSoundCue> cues, out double[] clock)
        {
            var menus = new StockUiMenuController { Library = StockUiMenuControllerTests.SyntheticLibrary() };
            var heard = new List<StockUiSoundCue>();
            var now = new double[1];
            menus.SoundCue += heard.Add;
            menus.HoldClock = () => now[0];
            cues = heard;
            clock = now;
            return menus;
        }

        [Fact]
        public void ArrowsDuringTheOpening_WaitForTheHold_ThenActInOrder()
        {
            var menus = Controller(out var cues, out var clock);
            Assert.True(menus.OpenMainMenu());
            var main = menus.Top!;
            menus.SetInputHold(new StockUiInputHold(main, 0.3));
            var keys = new MenuKeyboard(menus);

            clock[0] = 0.1;
            keys.Press(GordianKey.Down, GordianKey.Down);
            Assert.Equal(1, main.SelectedButtonId);
            Assert.DoesNotContain(StockUiSoundCue.CursorMove, cues);

            // Past the hold the two presses act first, then the new one.
            clock[0] = 0.31;
            keys.Press(GordianKey.Up);
            Assert.Equal(2, main.SelectedButtonId);
            Assert.Equal(3, cues.FindAll(c => c == StockUiSoundCue.CursorMove).Count);
        }

        [Fact]
        public void ConfirmDuringTheOpening_PlaysItsSoundAndActsAtTheHoldsEnd()
        {
            var menus = Controller(out var cues, out var clock);
            Assert.True(menus.OpenMainMenu());
            menus.SetInputHold(new StockUiInputHold(menus.Top!, 0.3));
            var keys = new MenuKeyboard(menus);

            clock[0] = 0.1;
            keys.Press(GordianKey.Enter);
            Assert.DoesNotContain(StockUiSoundCue.Select, cues);

            clock[0] = 0.31;
            keys.Press(GordianKey.Up);
            Assert.Contains(StockUiSoundCue.Select, cues);
        }

        [Fact]
        public void CancelActsAtOnce_AndDropsThePressesHeld()
        {
            var menus = Controller(out _, out var clock);
            Assert.True(menus.OpenMainMenu());
            var main = menus.Top!;
            menus.SetInputHold(new StockUiInputHold(main, 0.3));
            var keys = new MenuKeyboard(menus);

            clock[0] = 0.1;
            keys.Press(GordianKey.Down);
            keys.Press(GordianKey.Escape);
            Assert.False(menus.IsOpen);

            clock[0] = 1;
            Assert.True(menus.OpenMainMenu());
            menus.SetInputHold(null);
            keys.Press(GordianKey.Up);
            Assert.Equal(3, menus.Top!.SelectedButtonId); // only the new press: the held Down was dropped
        }

        [Fact]
        public void NoHold_OrAHoldForAnotherWindow_ActsAtOnce()
        {
            var menus = Controller(out _, out var clock);
            Assert.True(menus.OpenMainMenu());
            var keys = new MenuKeyboard(menus);
            keys.Press(GordianKey.Down);
            Assert.Equal(2, menus.Top!.SelectedButtonId);

            // A hold the HUD published for a window that is no longer the top does not hold the new one.
            var other = new StockUiOpenMenu(menus.Top.Menu, null, System.Array.Empty<string>(), null);
            menus.SetInputHold(new StockUiInputHold(other, 5));
            clock[0] = 0.1;
            keys.Press(GordianKey.Down);
            Assert.Equal(3, menus.Top.SelectedButtonId);
        }
    }
}

// tests/Gordian.Engine.Tests/Ui/StockUiQueryMenuTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Engine.Input;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The event query window: options over the "query" DAT frame, answered with the option's number.</summary>
    public class StockUiQueryMenuTests
    {
        /// <summary>The retail "query" window: three invisible 132 x 16 rows at (28, 28/48/68) in a 366 x 88 bottom-left frame.</summary>
        internal static UiMenuDefinition QueryTemplate() => new()
        {
            Name = StockUiMenuController.QueryMenu,
            Frame = new UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88, Anchor = UiAnchor.BottomLeft },
            Buttons = new List<UiMenuButton>
            {
                new() { ButtonId = 1, X = 28, Y = 28, Width = 132, Height = 16, NavUp = 1, NavDown = 2, NavLeft = 1, NavRight = 1 },
                new() { ButtonId = 2, X = 28, Y = 48, Width = 132, Height = 16, NavUp = 1, NavDown = 3, NavLeft = 2, NavRight = 2 },
                new() { ButtonId = 3, X = 28, Y = 68, Width = 132, Height = 16, NavUp = 2, NavDown = 3, NavLeft = 3, NavRight = 3 },
            },
        };

        private static StockUiMenuController Controller() => new() { Library = UiResourceLibrary.FromDefinitions(new[] { QueryTemplate() }) };

        private static IReadOnlyList<StockUiQueryOption> Options(params string[] texts) =>
            texts.Select((t, i) => new StockUiQueryOption(i + 1, t)).ToList();

        [Fact]
        public void OpenQuery_BuildsOneRowPerOptionUnderTheComments()
        {
            var menus = Controller();
            int answer = -1;
            var menu = menus.OpenQuery(new[] { "What will you do?" }, Options("Travel.", "Set.", "Other.", "Never mind."), 0, n => answer = n);
            Assert.NotNull(menu);
            Assert.True(menu!.IsQuery);
            // Three rows show at a time (the DAT's), the fourth option scrolls in; with one comment line the window is
            // the authored 366 x 88 (a retail recording of this menu, 2026-09-28).
            Assert.Equal(3, menu.Menu.Buttons.Count);
            Assert.Equal(3, menu.VisibleRows);
            Assert.True(menu.CanScroll);
            Assert.Equal(new[] { "Travel.", "Set.", "Other.", "Never mind." }, menu.Rows.Select(r => r.Text));
            Assert.Equal(28, menu.Menu.Buttons[0].Y);
            Assert.Equal(48, menu.Menu.Buttons[1].Y);
            Assert.Equal(88, menu.Menu.Frame.Height);
            Assert.Equal(366, menu.Menu.Frame.Width);
            Assert.Equal(UiAnchor.BottomLeft, menu.Menu.Frame.Anchor);
            Assert.Equal(1, menu.SelectedButtonId);
            Assert.Equal(-1, answer);
        }

        [Fact]
        public void TwoOptions_KeepTheThreeRowsHeight_ALongerQuestionStretchesTheImages()
        {
            // Retail's two-option "Are you sure?" (Mog House tutorial, #1175) is the authored 88 px, its third row empty.
            var menu = Controller().OpenQuery(new[] { "Are you sure?" }, Options("I'm sure!", "Maybe I'm not so sure..."), 0, _ => { });
            Assert.Equal(88, menu!.Menu.Frame.Height);
            Assert.Equal(2, menu.Menu.Buttons.Count);

            // A second question line makes it 16 px taller, and the 88 px background stretches to it (#405 round 1, image-45).
            menu = Controller().OpenQuery(new[] { "Which rank", "of synthesis?" }, Options("Never mind.", "Amateur."), 1, _ => { });
            Assert.Equal(104, menu!.Menu.Frame.Height);
            Assert.Equal(88, menu.Menu.Frame.ImageHeight);
        }

        [Fact]
        public void Confirm_AnswersWithTheOptionNumber_CancelWith255()
        {
            var menus = Controller();
            int answer = -1;
            menus.OpenQuery(Array.Empty<string>(), Options("Yes.", "No."), 1, n => answer = n);
            Assert.Equal(2, menus.Top!.SelectedButtonId); // the cursor starts on the default option
            menus.Move(InputAction.MenuUp);
            Assert.Equal(1, menus.Top.SelectedButtonId);
            menus.Activate();
            Assert.Equal(1, answer);
            Assert.False(menus.IsOpen);

            menus.OpenQuery(Array.Empty<string>(), Options("Yes.", "No."), 0, n => answer = n);
            menus.CloseTop();
            Assert.Equal(255, answer);
        }

        [Fact]
        public void ConfirmByKey_AnswersAndPlaysMenuSelection()
        {
            // Retail plays se2 when an event's choice is taken (#706, 2026-12-06).
            var menus = Controller();
            var cues = new List<StockUiSoundCue>();
            menus.SoundCue += cues.Add;
            int answer = -1;
            menus.OpenQuery(new[] { "Set this as current home point?" }, Options("Yes.", "No."), 1, n => answer = n);
            var profile = InputProfile.CreateCompact();
            var input = new InputState();
            var dt = TimeSpan.FromMilliseconds(16);
            input.SetKeyDown(GordianKey.Enter);
            input.MenuContext = menus.IsOpen;
            input.Update(profile, dt);
            menus.ProcessInput(input, dt);

            Assert.Equal(2, answer);
            Assert.False(menus.IsOpen);
            Assert.Equal(new[] { StockUiSoundCue.Select }, cues);
        }

        [Theory]
        [InlineData(false, -1, StockUiSoundCue.Unavailable)]
        [InlineData(true, 255, StockUiSoundCue.MenuCancel)]
        public void CancelByKey_ClosesTheQuery_OrBuzzesWhereTheEventRefusesCancel(bool cancellable, int expectedAnswer, StockUiSoundCue expectedCue)
        {
            // Retail, Escape on Keturah's "Square your love?" (event 546, which runs 0x42): se4 and the question stays;
            // on Arva's "What would you like to know?" (event 3): se3 and it closes (#1076, 2026-12-11).
            var menus = Controller();
            var cues = new List<StockUiSoundCue>();
            menus.SoundCue += cues.Add;
            int answer = -1;
            menus.OpenQuery(new[] { "Square your love?" }, Options("Let's play.", "Not today."), 0, n => answer = n, refusesCancel: !cancellable);
            var profile = InputProfile.CreateCompact();
            var input = new InputState();
            var dt = TimeSpan.FromMilliseconds(16);
            input.SetKeyDown(GordianKey.Escape);
            input.MenuContext = menus.IsOpen;
            input.Update(profile, dt);
            menus.ProcessInput(input, dt);

            Assert.Equal(expectedAnswer, answer);
            Assert.Equal(!cancellable, menus.IsOpen);
            Assert.Equal(new[] { expectedCue }, cues);

            menus.CloseTop(); // closing it directly is refused too; only the event closes it
            Assert.Equal(!cancellable, menus.IsOpen);
        }

        [Fact]
        public void RightClick_OnAQueryThatRefusesCancel_BuzzesAndKeepsIt()
        {
            // A right click is the Cancel key (#1075), so it is refused the same way (#1076; not checked on retail).
            var menus = Controller();
            int answer = -1;
            menus.OpenQuery(new[] { "Square your love?" }, Options("Let's play.", "Not today."), 0, n => answer = n, refusesCancel: true);
            menus.SetScreenPlacements(new[] { new StockUiMenuPlacement(menus.Top!, 0, 0, 1) });
            var cues = new List<StockUiSoundCue>();
            menus.SoundCue += cues.Add;

            Assert.True(menus.OnMouseDown(MouseButton.Right, 30, 10));

            Assert.True(menus.IsOpen);
            Assert.Equal(-1, answer);
            Assert.Equal(new[] { StockUiSoundCue.Unavailable }, cues);
        }

        [Fact]
        public void MaxRows_ShowsMoreRowsAtOnce_AndAGreyedOptionIgnoresConfirm()
        {
            // The Mog House exit menu (#354, image-23): four rows under the question, "Change floors." greyed.
            var menus = Controller();
            int answer = -1;
            var options = new[]
            {
                new StockUiQueryOption(1, "Stay in your room."), new StockUiQueryOption(2, "Area you entered from."),
                new StockUiQueryOption(3, "Change floors.", Greyed: true), new StockUiQueryOption(4, "Select an area to exit to."),
            };
            var menu = menus.OpenQuery(new[] { "Which area do you want to exit to?" }, options, 2, n => answer = n, maxRows: 4);
            Assert.Equal(4, menu!.VisibleRows);
            Assert.False(menu.CanScroll);
            Assert.Equal(108, menu.Menu.Frame.Height);
            Assert.Equal(88, menu.Menu.Frame.ImageHeight); // the background stretches from the authored 88 px to the rows shown
            Assert.True(menu.IsQueryOptionGreyed(3));
            menus.Activate();
            Assert.Equal(-1, answer);
            Assert.True(menus.IsOpen);
            menus.Move(InputAction.MenuDown);
            menus.Activate();
            Assert.Equal(4, answer);
        }

        [Fact]
        public void HiddenOptions_KeepTheirNumbers()
        {
            var menus = Controller();
            int answer = -1;
            // The script hid option 2: the window shows options 1 and 3, and choosing the second row reports 3.
            var shown = new[] { new StockUiQueryOption(1, "Travel."), new StockUiQueryOption(3, "Other.") };
            menus.OpenQuery(Array.Empty<string>(), shown, 0, n => answer = n);
            menus.Move(InputAction.MenuDown);
            menus.Activate();
            Assert.Equal(3, answer);
        }

        [Fact]
        public void LongLists_ScrollPastTheVisibleRows()
        {
            var menus = Controller();
            var options = Options(Enumerable.Range(1, 12).Select(i => $"Home Point #{i}").ToArray());
            var menu = menus.OpenQuery(Array.Empty<string>(), options, 0, _ => { })!;
            Assert.Equal(StockUiMenuController.QueryMaxRows, menu.VisibleRows);
            Assert.True(menu.CanScroll);
            for (int i = 0; i < StockUiMenuController.QueryMaxRows - 1; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(StockUiMenuController.QueryMaxRows, menu.SelectedButtonId);
            Assert.Equal(0, menu.FirstRow);
            menus.Move(InputAction.MenuDown); // past the last visible row: the list scrolls one entry
            Assert.Equal(1, menu.FirstRow);
            Assert.Equal(StockUiMenuController.QueryMaxRows, menu.SelectedButtonId);
            Assert.Equal(StockUiMenuController.QueryMaxRows + 1, menu.QueryOptionNumber(menu.SelectedButtonId));
        }

        [Fact]
        public void CloseQuery_RemovesTheWindowWithoutAnswering()
        {
            var menus = Controller();
            int answer = -1;
            var menu = menus.OpenQuery(Array.Empty<string>(), Options("A", "B"), 0, n => answer = n)!;
            menus.CloseQuery(menu);
            Assert.False(menus.IsOpen);
            Assert.Equal(-1, answer);
        }

        [Theory]
        [InlineData(4)]
        [InlineData(2)]
        public void Cursor_StopsAtTheFirstAndLastOption(int count)
        {
            // Retail's cursor stays put at both ends of an event menu (#956): the Field Manual's "What will you do?" and the
            // field support lists, the Sparks exchange's Yes / No (local LSB, 2026-12-08 and 2026-12-10).
            var menus = Controller();
            var menu = menus.OpenQuery(new[] { "What will you do?" }, Options(Enumerable.Range(1, count).Select(i => $"Option {i}.").ToArray()), 0, _ => { })!;
            menus.Move(InputAction.MenuUp);
            Assert.Equal(1, menu.QueryOptionNumber(menu.SelectedButtonId));
            Assert.Equal(0, menu.FirstRow);
            for (int i = 0; i < count + 2; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(count, menu.QueryOptionNumber(menu.SelectedButtonId));
            menus.Move(InputAction.MenuDown);
            Assert.Equal(count, menu.QueryOptionNumber(menu.SelectedButtonId));
        }

        [Fact]
        public void PressQuery_AnswersWithTheCursorsOption_WithoutASound()
        {
            // Opcode 0xB4 sub 6 (#1035): a timed question running out answers with the option under the cursor.
            var menus = Controller();
            var cues = new List<StockUiSoundCue>();
            menus.SoundCue += cues.Add;
            int answer = -1;
            var menu = menus.OpenQuery(new[] { "Choose a rune!" }, Options("Ignis.", "Gelus.", "Flabra."), 0, n => answer = n)!;
            menus.Move(InputAction.MenuDown);
            Assert.True(menus.PressQuery(menu));
            Assert.Equal(2, answer);
            Assert.False(menus.IsOpen);
            Assert.Empty(cues); // retail plays no se2 when the timer runs out (the recording, r 0.12)
            Assert.False(menus.PressQuery(menu)); // no longer open
        }

        [Fact]
        public void PressQuery_LeavesAGreyedOptionUnanswered_AsConfirmDoes()
        {
            var menus = Controller();
            int answer = -1;
            var options = new[] { new StockUiQueryOption(1, "Stay."), new StockUiQueryOption(2, "Change floors.", Greyed: true) };
            var menu = menus.OpenQuery(Array.Empty<string>(), options, 1, n => answer = n)!;
            Assert.False(menus.PressQuery(menu));
            Assert.Equal(-1, answer);
            Assert.True(menus.IsOpen);
        }

        [Fact]
        public void ItemOption_IsDescribedWhileTheCursorIsOnIt()
        {
            // The Sparks exchange (#1033): each row names an item, and the item info window shows the one under the cursor.
            var menus = Controller();
            var options = new[]
            {
                new StockUiQueryOption(1, "Scroll of Instant Warp. (10)", ItemId: 4181),
                new StockUiQueryOption(2, "Scroll of Instant Reraise. (10)", ItemId: 4182),
                new StockUiQueryOption(3, "Previous page."),
            };
            var menu = menus.OpenQuery(new[] { "Exchange up to 100 Spa." }, options, 0, _ => { })!;
            Assert.Equal(4181, menu.DescribedItem);
            menus.Move(InputAction.MenuDown);
            Assert.Equal(4182, menu.DescribedItem);
            menus.Move(InputAction.MenuDown);
            Assert.Equal(0, menu.DescribedItem);
        }

        [Fact]
        public void EventItemWindow_DescribesTheItem_AndClosesForZero()
        {
            // Opcode 0x93 (#1033): the "Are you sure" line's item window, outside the menu stack.
            var info = new UiMenuDefinition { Name = StockUiShop.InfoMenu, Frame = new UiMenuFrame { X = 16, Y = 240, Width = 366, Height = 56 } };
            var menus = new StockUiMenuController { Library = UiResourceLibrary.FromDefinitions(new[] { QueryTemplate(), info }) };
            Assert.Null(menus.EventItemWindow);
            menus.ShowEventItem(4181);
            Assert.Equal(4181, menus.EventItemWindow!.DescribedItem);
            Assert.False(menus.IsOpen); // it never takes the cursor
            menus.ShowEventItem(0);
            Assert.Null(menus.EventItemWindow);
        }

        [Fact]
        public void OpenQuery_WithoutTheLibrary_ReturnsNull()
        {
            var menus = new StockUiMenuController();
            Assert.Null(menus.OpenQuery(Array.Empty<string>(), Options("A"), 0, _ => { }));
        }
    }
}

// tests/Gordian.Engine.Tests/Ui/Lobby/LobbyConfigTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.Core.Profiles;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Gordian.Engine.Ui.Lobby;
using Xunit;
using static Gordian.Engine.Tests.Ui.LobbyControllerTests;

namespace Gordian.Engine.Tests.Ui.Lobby
{
    /// <summary>The lobby Config window (#554): title music, volume, logout destination and the gamepad list.</summary>
    public class LobbyConfigTests
    {
        private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(16);

        private static (LobbyController Lobby, List<LobbySettings> Changes) OpenConfig(LobbySettings? settings = null)
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot")), null, null, showLicence: false);
            if (settings != null) lobby.Settings = settings;
            var changes = new List<LobbySettings>();
            lobby.SettingsChanged += changes.Add;
            // Select, Create, Delete, Config: three down.
            for (int i = 0; i < 3; i++) lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(LobbyController.ConfigButton, lobby.MainMenu!.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            return (lobby, changes);
        }

        [Fact]
        public void Config_OpensTheWindowOnTheChosenSong_AndCancelClosesIt()
        {
            var (lobby, _) = OpenConfig(new LobbySettings { TitleMusic = LobbyTitleMusic.Unity });
            Assert.NotNull(lobby.ConfigWindow);
            Assert.Same(lobby.ConfigWindow, lobby.ActiveMenu);
            Assert.Equal(LobbyController.TitleMusicButtons[(int)LobbyTitleMusic.Unity], lobby.ConfigWindow!.SelectedButtonId);
            Assert.True(lobby.ConfigView!.IsMarked(LobbyController.TitleMusicButtons[(int)LobbyTitleMusic.Unity]));
            Assert.True(lobby.ConfigView.IsMarked(LobbyController.ConfigLogoutTitleButton));

            lobby.HandleInput(LobbyInput.Cancel);
            Assert.Null(lobby.ConfigWindow);
            Assert.Same(lobby.MainMenu, lobby.ActiveMenu);
            Assert.Equal(LobbyController.ConfigButton, lobby.MainMenu!.SelectedButtonId);
        }

        [Fact]
        public void TitleMusic_RightMovesAlongTheIconsAndConfirmChoosesOne()
        {
            var (lobby, changes) = OpenConfig();
            lobby.HandleInput(LobbyInput.Right);
            lobby.HandleInput(LobbyInput.Right);
            Assert.Equal(LobbyController.TitleMusicButtons[2], lobby.ConfigWindow!.SelectedButtonId);
            Assert.Empty(changes); // moving does not choose
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyTitleMusic.Unity, Assert.Single(changes).TitleMusic);
            Assert.True(lobby.ConfigView!.IsMarked(LobbyController.TitleMusicButtons[2]));
            Assert.False(lobby.ConfigView.IsMarked(LobbyController.TitleMusicButtons[0]));

            // Left from the orb wraps to the globe (Random).
            for (int i = 0; i < 3; i++) lobby.HandleInput(LobbyInput.Left);
            Assert.Equal(LobbyController.TitleMusicButtons[(int)LobbyTitleMusic.Random], lobby.ConfigWindow.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyTitleMusic.Random, changes[^1].TitleMusic);
            Assert.Equal(LobbyTitleMusic.Random, lobby.Settings.TitleMusic);
        }

        [Fact]
        public void TheIconsInWindowOrder_AreTheButtonsOfLobycwin()
        {
            // The orb (5), the icons 1-6 (7-12), the globe (6): ROM/119/50 lobycwin, read 2026-12-07.
            Assert.Equal(new[] { 5, 7, 8, 9, 10, 11, 12, 6 }, LobbyController.TitleMusicButtons);
            Assert.Equal(Enum.GetValues<LobbyTitleMusic>().Length, LobbyController.TitleMusicButtons.Length);
        }

        [Fact]
        public void Volume_LeftAndRightStepTheSlider_ClampedToItsEnds()
        {
            var (lobby, changes) = OpenConfig();
            lobby.HandleInput(LobbyInput.Down); // the icons -> the volume slider
            Assert.Equal(LobbyController.ConfigVolumeButton, lobby.ConfigWindow!.SelectedButtonId);
            Assert.Equal(1f, lobby.ConfigView!.SliderFractions[LobbyController.ConfigVolumeButton]);
            lobby.HandleInput(LobbyInput.Right); // already full: no change
            Assert.Empty(changes);
            lobby.HandleInput(LobbyInput.Left);
            lobby.HandleInput(LobbyInput.Left);
            Assert.Equal(LobbySettings.VolumeMax - 2 * LobbyController.ConfigSliderStep, changes[^1].Volume);
            Assert.Equal(0.9f, lobby.ConfigView.SliderFractions[LobbyController.ConfigVolumeButton], 3);
            Assert.Equal(LobbyController.ConfigVolumeButton, lobby.ConfigWindow.SelectedButtonId); // the slider keeps the cursor
            for (int i = 0; i < 30; i++) lobby.HandleInput(LobbyInput.Left);
            Assert.Equal(0, lobby.Settings.Volume);
        }

        [Fact]
        public void LogoutDestination_ConfirmChoosesSelectCharacter()
        {
            var (lobby, changes) = OpenConfig();
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Down); // the volume slider -> Title Screen
            lobby.HandleInput(LobbyInput.Right); // Select Character
            Assert.Equal(LobbyController.ConfigLogoutSelectButton, lobby.ConfigWindow!.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyLogoutDestination.SelectCharacter, Assert.Single(changes).LogoutDestination);
            Assert.True(lobby.ConfigView!.IsMarked(LobbyController.ConfigLogoutSelectButton));
            Assert.False(lobby.ConfigView.IsMarked(LobbyController.ConfigLogoutTitleButton));
        }

        [Fact]
        public void BackgroundAspect_IsLeftOut_DownFromTheDestinationsGoesToGamepad()
        {
            // GordianXI fits the 3D view to the window's own shape, so retail's aspect slider has nothing to correct.
            var (lobby, _) = OpenConfig();
            Assert.Null(lobby.ConfigWindow!.Definition.FindButton(LobbyController.ConfigAspectButton));
            for (int i = 0; i < 3; i++) lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(LobbyController.ConfigGamepadButton, lobby.ConfigWindow.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Up);
            Assert.Equal(LobbyController.ConfigLogoutTitleButton, lobby.ConfigWindow.SelectedButtonId);
            // The Gamepad row moves up into the aspect row's place, and the window ends a row sooner.
            var gamepad = lobby.ConfigWindow.Definition.FindButton(LobbyController.ConfigGamepadButton)!;
            Assert.Equal(191 - 38, gamepad.Y);
            Assert.Equal(248 - 38, lobby.ConfigWindow.Definition.Frame.Height);
            Assert.Same(lobby.ConfigWindow.Definition, lobby.ConfigView!.Menu);
        }

        [Fact]
        public void ShowCharacterSelect_OpensTheListToPlay()
        {
            var lobby = new LobbyController(Backend(Free(1), Character(2, "Knot")), null, null, showLicence: false);
            lobby.ShowCharacterSelect();
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            Assert.False(lobby.IsDeleteList);
            Assert.Equal(2, lobby.CharacterList!.SelectedButtonId);

            // Without a character the title menu stays.
            var empty = new LobbyController(Backend(Free(1)), null, null, showLicence: false);
            empty.ShowCharacterSelect();
            Assert.Equal(LobbyScreen.MainMenu, empty.Screen);
        }

        [Fact]
        public void ShowCharacterSelect_WaitsBehindTheLicencePage()
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot")), null, null, showLicence: true);
            lobby.ShowCharacterSelect();
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
        }

        private static LobbyController OpenGamepadList(InputProfile profile, List<Action<InputProfile>>? edits = null)
        {
            var (lobby, _) = OpenConfig();
            lobby.GamepadProfile = () => profile;
            lobby.GamepadProfileEdited = edit =>
            {
                edits?.Add(edit);
                edit(profile);
            };
            lobby.HandleInput(LobbyInput.Up); // the icons' up link -> Gamepad
            Assert.Equal(LobbyController.ConfigGamepadButton, lobby.ConfigWindow!.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.NotNull(lobby.GamepadList);
            Assert.Same(lobby.GamepadList, lobby.ActiveMenu);
            return lobby;
        }

        [Fact]
        public void Gamepad_OpensTheAssignmentListWithEveryFunctionAndReset()
        {
            var profile = InputProfile.CreateCompact();
            var lobby = OpenGamepadList(profile);
            var rows = lobby.GamepadListView!.Rows;
            Assert.Equal(GamepadAssignments.Functions.Count + 1, rows.Count);
            Assert.Equal("Confirm", rows[0].Text);
            Assert.Equal(GamepadAssignments.Describe(profile, GamepadAssignments.Functions[0]), rows[0].Value);
            Assert.Equal(StockUiMenuController.GamepadResetLabel, rows[^1].Text);

            lobby.HandleInput(LobbyInput.Cancel);
            Assert.Null(lobby.GamepadList);
            Assert.Same(lobby.ConfigWindow, lobby.ActiveMenu);
            Assert.Equal(LobbyController.ConfigGamepadButton, lobby.ConfigWindow!.SelectedButtonId);
        }

        [Fact]
        public void Gamepad_TheListScrollsPastItsFourteenRows_AndWraps()
        {
            var lobby = OpenGamepadList(InputProfile.CreateCompact());
            var view = lobby.GamepadListView!;
            for (int i = 0; i < 14; i++) lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(1, view.FirstRow);
            Assert.Equal(14, view.SelectedButtonId);
            Assert.Equal(14, view.EntryIndex(view.SelectedButtonId));
            lobby.HandleInput(LobbyInput.Up);
            Assert.Equal(13, view.EntryIndex(view.SelectedButtonId));
            // Up from the first row wraps to the last (Reset to Default).
            for (int i = 0; i < 13; i++) lobby.HandleInput(LobbyInput.Up);
            Assert.Equal(0, view.EntryIndex(view.SelectedButtonId));
            lobby.HandleInput(LobbyInput.Up);
            Assert.Equal(view.Rows.Count - 1, view.EntryIndex(view.SelectedButtonId));
        }

        [Fact]
        public void Gamepad_ConfirmWaitsForAButtonAndAssignsIt()
        {
            var profile = InputProfile.CreateCompact();
            var lobby = OpenGamepadList(profile);
            var confirm = GamepadAssignments.Functions[0];
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.True(lobby.IsCapturingGamepad);
            Assert.Equal(StockUiMenuController.GamepadCapturePrompt, lobby.GamepadListView!.Rows[0].Value);
            // Keys other than Cancel do nothing meanwhile.
            lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(1, lobby.GamepadList!.SelectedButtonId);

            Assert.True(lobby.UpdateGamepadCapture(GamepadButton.Y, Tick));
            Assert.False(lobby.IsCapturingGamepad);
            Assert.Contains(GamepadButton.Y, GamepadAssignments.ButtonsOf(profile, confirm));
            Assert.Equal(GamepadAssignments.Describe(profile, confirm), lobby.GamepadListView.Rows[0].Value);
        }

        [Fact]
        public void Gamepad_CaptureEndsOnTheKeyboardsCancelOrAfterFiveSeconds()
        {
            var profile = InputProfile.CreateCompact();
            var edits = new List<Action<InputProfile>>();
            var lobby = OpenGamepadList(profile, edits);
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Cancel);
            Assert.False(lobby.IsCapturingGamepad);
            Assert.NotNull(lobby.GamepadList); // the first Cancel only gave up the wait

            lobby.HandleInput(LobbyInput.Confirm);
            Assert.True(lobby.UpdateGamepadCapture(GamepadButton.None, StockUiMenuController.GamepadCaptureTimeout - TimeSpan.FromMilliseconds(10)));
            Assert.True(lobby.IsCapturingGamepad);
            lobby.UpdateGamepadCapture(GamepadButton.None, TimeSpan.FromMilliseconds(20));
            Assert.False(lobby.IsCapturingGamepad);
            Assert.Empty(edits);
        }

        [Fact]
        public void Gamepad_ResetAsksFirstAndResetsOnYes()
        {
            var profile = InputProfile.CreateCompact();
            var confirm = GamepadAssignments.Functions[0];
            GamepadAssignments.Assign(profile, confirm, GamepadButton.Y);
            var lobby = OpenGamepadList(profile);
            lobby.HandleInput(LobbyInput.Up); // wraps to Reset to Default
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.NotNull(lobby.Prompt);
            Assert.Equal(StockUiMenuController.GamepadResetPrompt, Assert.Single(lobby.Prompt!.Lines));
            Assert.Equal(LobbyController.PromptSecondButton, lobby.Prompt.Menu.SelectedButtonId); // No first
            lobby.HandleInput(LobbyInput.Left);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Null(lobby.Prompt);
            lobby.UpdateGamepadCapture(GamepadButton.None, Tick); // applied on the next input tick
            var defaults = InputProfile.CreateCompact();
            GamepadAssignments.ResetDefaults(defaults);
            Assert.Equal(GamepadAssignments.Describe(defaults, confirm), GamepadAssignments.Describe(profile, confirm));
        }

        [Fact]
        public void Gamepad_ThePadsNextButtonIsAssignedThroughLobbyGamepad_AndDoesNotAlsoAct()
        {
            var profile = InputProfile.CreateCompact();
            var lobby = OpenGamepadList(profile);
            var pad = new LobbyGamepad();
            static GamepadState Pad(GamepadButton b) => new(true, b, Vector2.Zero, Vector2.Zero, 0f, 0f);
            pad.Update(lobby, Pad(GamepadButton.None), profile, Tick);
            lobby.HandleInput(LobbyInput.Confirm); // wait for Confirm's button
            // B (Cancel by default) is taken for Confirm: the list stays open.
            Assert.Empty(pad.Update(lobby, Pad(GamepadButton.B), profile, Tick));
            Assert.NotNull(lobby.GamepadList);
            Assert.False(lobby.IsCapturingGamepad);
            Assert.Contains(GamepadButton.B, GamepadAssignments.ButtonsOf(profile, GamepadAssignments.Functions[0]));
            // Still held: nothing; let go and pressed again, B now confirms (the row waits again).
            Assert.Empty(pad.Update(lobby, Pad(GamepadButton.B), profile, Tick));
            pad.Update(lobby, Pad(GamepadButton.None), profile, Tick);
            Assert.Equal(new[] { LobbyInput.Confirm }, pad.Update(lobby, Pad(GamepadButton.B), profile, Tick));
            Assert.True(lobby.IsCapturingGamepad);
        }

        [Fact]
        public void Mouse_PointsAtAndActivatesConfigButtons()
        {
            var (lobby, changes) = OpenConfig();
            lobby.PointAt(lobby.ConfigWindow!, LobbyController.ConfigLogoutSelectButton);
            Assert.Equal(LobbyController.ConfigLogoutSelectButton, lobby.ConfigWindow!.SelectedButtonId);
            lobby.Activate(lobby.ConfigWindow, LobbyController.ConfigLogoutSelectButton);
            Assert.Equal(LobbyLogoutDestination.SelectCharacter, Assert.Single(changes).LogoutDestination);
            // The title menu behind does not take the mouse meanwhile.
            lobby.Activate(lobby.MainMenu!, LobbyController.SelectButton);
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
        }

        [Fact]
        public void Settings_AreCopied_SoTheCallersObjectIsNotChanged()
        {
            var mine = new LobbySettings();
            var (lobby, _) = OpenConfig(mine);
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Left);
            Assert.Equal(LobbySettings.VolumeMax, mine.Volume);
            Assert.Equal(LobbySettings.VolumeMax - LobbyController.ConfigSliderStep, lobby.Settings.Volume);
        }
    }
}

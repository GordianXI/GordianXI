// src/Gordian.Engine/Ui/Lobby/LobbyController.Config.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui.Lobby
{
    /// <summary>
    /// The lobby Config window (#554): the title menu's Config opens <c>lobycwin</c> (ROM/119/50, the PC variant; frame
    /// (100, 100), 366 x 248, labels baked into <c>lobbywin</c> #184) over the title menu. Its rows, top to bottom:
    /// <list type="bullet">
    /// <item><b>Title Music</b>: eight 16 x 16 icons at y 38, buttons 5, 7-12, 6 left to right (the orb = the most recent
    /// version's song, 1-6, the globe = at random). Confirm chooses one (the red bar under it), and the title music changes.</item>
    /// <item><b>Title Music and Sound Effects Volume</b>: one 192 x 16 slider (button 1). Confirm starts adjusting it
    /// (<see cref="AdjustingSlider"/>; the cursor hides and the fill brightens), left / right then move it one step of 100,
    /// up / down do nothing, and Confirm or Cancel stops, keeping the value. A mouse click sets it to the clicked place
    /// (<see cref="SetSlider"/>, GordianXI's own: retail's mouse was not tried). Measured in the retail client under Ashita
    /// on LSB (PR #930, 2026-12-08).</item>
    /// <item><b>Logout Destination</b>: Title Screen (2) / Select Character (3); Confirm chooses.</item>
    /// <item><b>Background Aspect Ratio</b> (slider 4) is left out: retail's slider corrects the 3D view's horizontal
    /// stretch when it does not match the screen's shape, and GordianXI always sets the view's aspect from the window's
    /// own size. The window is drawn without that row (<see cref="WithoutAspectRow"/>).</item>
    /// <item><b>Gamepad Settings</b>: Gamepad (13) opens GordianXI's gamepad assignment list (Config -> Gamepad in game,
    /// #21) in the window's place; retail's PC client starts its separate gamepad program here.</item>
    /// </list>
    /// The cursor follows the buttons' authored links. Cancel closes the window (the list first). Help lines: ROM/97/36
    /// (<see cref="LobbyTextTables.Config"/>). The settings are client-wide (<see cref="LobbySettings"/>, kept by the App in app_settings.json):
    /// every change raises <see cref="SettingsChanged"/>, which the launcher saves and the audio service applies.
    /// </summary>
    public sealed partial class LobbyController
    {
        /// <summary>The PC Config window (the Xbox 360 one, <c>lobyc360</c>, has no Gamepad button and no aspect slider).</summary>
        public const string ConfigMenuName = "lobycwin";

        /// <summary>lobycwin ButtonIds (4, Background Aspect Ratio, is left out of the window).</summary>
        public const int ConfigVolumeButton = 1, ConfigLogoutTitleButton = 2, ConfigLogoutSelectButton = 3, ConfigAspectButton = 4,
            ConfigGamepadButton = 13;

        /// <summary>
        /// The Background Aspect Ratio row in <c>lobycwin</c>'s frame image (#184): its bullet, label and slider run from
        /// y 139 to 170; the rows are 38 px apart, so the Gamepad row below moves up by that much and the window ends 38 px
        /// sooner (248 -> 210).
        /// </summary>
        private const int AspectRowTop = 136, AspectRowBottom = 172, ConfigRowPitch = 38;

        /// <summary>
        /// The Title Music icons' ButtonIds, indexed by <see cref="LobbyTitleMusic"/>: the window's order left to right
        /// (5 the orb, 7-12 the icons 1-6, 6 the globe). Button 12 (icon 6, <c>lobbywin</c> #204 where the others are
        /// <c>lobbyps2</c> images) is missing from the Xbox 360 window, which has seven icons: it is the later
        /// "We Are Vana'diel" (ROM/97/36 entry 270, after the original 251-257).
        /// </summary>
        public static readonly int[] TitleMusicButtons = { 5, 7, 8, 9, 10, 11, 12, 6 };

        /// <summary>
        /// How far one left / right moves the volume while it is being adjusted: one step of 0-100, retail's fill moving 1.92
        /// px of its 192 px bar a press (PR #930, retail client under Ashita on LSB, 2026-12-08).
        /// </summary>
        public const int ConfigSliderStep = 1;

        /// <summary>The gamepad list's window: the in-game list frame (<c>conf11s</c>, 366 x 248 like the Config window).</summary>
        public const string GamepadListMenuName = StockUiConfigPages.GamepadAssignMenu;

        private LobbySettings _settings = new();

        /// <summary>The lobby Config window's settings (a copy; the launcher passes the client-wide ones in).</summary>
        public LobbySettings Settings
        {
            get { lock (SyncRoot) return _settings.Clone(); }
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                lock (SyncRoot)
                {
                    _settings = value.Clone();
                    Touch();
                }
            }
        }

        /// <summary>
        /// Raised with a copy of the settings after the Config window changed one, once <see cref="SyncRoot"/> is let go: the
        /// handler saves the settings file, and the renderer takes that lock every frame.
        /// </summary>
        public event Action<LobbySettings>? SettingsChanged;

        private LobbySettings? _changedSettings;

        /// <summary>The slider being adjusted (<see cref="ConfigVolumeButton"/>), or 0.</summary>
        public int AdjustingSlider { get; private set; }

        /// <summary>The volume slider's fill, 0-1.</summary>
        public float VolumeFraction
        {
            get { lock (SyncRoot) return _settings.Volume / (float)LobbySettings.VolumeMax; }
        }

        /// <summary>Whether a Config button shows its row's chosen value (the red underline): the chosen song and destination.</summary>
        public bool IsChosen(int buttonId)
        {
            lock (SyncRoot)
            {
                int music = Array.IndexOf(TitleMusicButtons, buttonId);
                if (music >= 0) return music == (int)_settings.TitleMusic;
                return buttonId switch
                {
                    ConfigLogoutTitleButton => _settings.LogoutDestination == LobbyLogoutDestination.TitleScreen,
                    ConfigLogoutSelectButton => _settings.LogoutDestination == LobbyLogoutDestination.SelectCharacter,
                    _ => false,
                };
            }
        }

        /// <summary>The Config window while it is open (input and hit testing).</summary>
        public LobbyMenu? ConfigWindow { get; private set; }

        /// <summary>The Config window as the stock windows draw it: its slider fills, the chosen music and destination marked.</summary>
        public StockUiOpenMenu? ConfigView { get; private set; }

        /// <summary>The gamepad assignment list while it is open (over the Config window).</summary>
        public LobbyMenu? GamepadList { get; private set; }

        /// <summary>The gamepad assignment list as the stock list windows draw it (rows, scroll, the row waiting for a button).</summary>
        public StockUiOpenMenu? GamepadListView { get; private set; }

        /// <summary>The user's input profile the gamepad list shows (the launcher wires the shared profile; null shows no buttons).</summary>
        public Func<InputProfile?>? GamepadProfile { get; set; }

        /// <summary>Applies an edit to the user's input profile (the launcher wires <see cref="InputProfileHub.Edit"/>).</summary>
        public Action<Action<InputProfile>>? GamepadProfileEdited { get; set; }

        private int _captureEntry = -1;
        private TimeSpan _captureLeft;

        /// <summary>Whether the gamepad list waits for a button (<see cref="LobbyGamepad"/> then hands it the next press).</summary>
        public bool IsCapturingGamepad
        {
            get { lock (SyncRoot) return GamepadList != null && _captureEntry >= 0; }
        }

        /// <summary>The account's features (<see cref="ILobbyBackend.AccountFeatures"/>): the Mog Wardrobe bits, or null when not known.</summary>
        public uint? AccountFeatures => _backend.AccountFeatures;

        private void OpenConfig()
        {
            var definition = WithoutAspectRow(Menu(ConfigMenuName, TitleMusicButtons[(int)_settings.TitleMusic]).Definition, _library, out var frameImage);
            ConfigWindow = new LobbyMenu(definition, TitleMusicButtons[(int)_settings.TitleMusic]);
            ConfigView = new StockUiOpenMenu(definition, null, Array.Empty<string>(), null) { FrameImage = frameImage };
            AdjustingSlider = 0;
            UpdateHelp();
        }

        private void CloseConfig()
        {
            ConfigWindow = null;
            ConfigView = null;
            AdjustingSlider = 0;
            CloseGamepadList();
            UpdateHelp();
        }

        private void HandleConfig(LobbyInput input)
        {
            var window = ConfigWindow!;
            int selected = window.SelectedButtonId;
            if (AdjustingSlider != 0)
            {
                switch (input)
                {
                    case LobbyInput.Left: ChangeSettings(s => s.Volume -= ConfigSliderStep); break;
                    case LobbyInput.Right: ChangeSettings(s => s.Volume += ConfigSliderStep); break;
                    case LobbyInput.Confirm:
                    case LobbyInput.Cancel: AdjustingSlider = 0; break; // the value stays: retail has no undo
                }
                return;
            }
            switch (input)
            {
                case LobbyInput.Left:
                case LobbyInput.Right:
                    Navigate(window, input, _ => true);
                    UpdateHelp();
                    break;
                case LobbyInput.Up:
                case LobbyInput.Down:
                    Navigate(window, input, _ => true);
                    UpdateHelp();
                    break;
                case LobbyInput.Confirm:
                    ConfirmConfig(selected);
                    break;
                case LobbyInput.Cancel:
                    CloseConfig();
                    break;
            }
        }

        private void ConfirmConfig(int buttonId)
        {
            int music = Array.IndexOf(TitleMusicButtons, buttonId);
            if (music >= 0)
            {
                ChangeSettings(s => s.TitleMusic = (LobbyTitleMusic)music);
                return;
            }
            switch (buttonId)
            {
                case ConfigLogoutTitleButton: ChangeSettings(s => s.LogoutDestination = LobbyLogoutDestination.TitleScreen); break;
                case ConfigLogoutSelectButton: ChangeSettings(s => s.LogoutDestination = LobbyLogoutDestination.SelectCharacter); break;
                case ConfigVolumeButton: AdjustingSlider = ConfigVolumeButton; break;
                case ConfigGamepadButton: OpenGamepadList(); break;
            }
        }

        /// <summary>
        /// A mouse click on a Config window slider: sets it to the clicked place, <paramref name="fraction"/> 0 at its left
        /// end and 1 at its right, and ends any adjusting. GordianXI's own behaviour (retail's mouse was not tried, PR #930).
        /// </summary>
        public void SetSlider(LobbyMenu menu, int buttonId, float fraction)
        {
            lock (SyncRoot)
            {
                if (IsBusy || Prompt != null || !ReferenceEquals(menu, ConfigWindow) || GamepadList != null || buttonId != ConfigVolumeButton) return;
                menu.SelectedButtonId = buttonId;
                AdjustingSlider = 0;
                int volume = (int)MathF.Round(Math.Clamp(fraction, 0f, 1f) * LobbySettings.VolumeMax);
                ChangeSettings(s => s.Volume = volume);
                UpdateHelp();
                Touch();
            }
            RaiseSettingsChanged();
        }

        /// <summary>Raises <see cref="SettingsChanged"/> for a change made under the lock (call with the lock let go).</summary>
        private void RaiseSettingsChanged()
        {
            LobbySettings? changed;
            lock (SyncRoot)
            {
                changed = _changedSettings;
                _changedSettings = null;
            }
            if (changed != null) SettingsChanged?.Invoke(changed);
        }

        /// <summary>Applies a change; <see cref="SettingsChanged"/> follows once the lock is let go when it changed anything.</summary>
        private void ChangeSettings(Action<LobbySettings> change)
        {
            var before = _settings.Clone();
            change(_settings);
            if (before.TitleMusic == _settings.TitleMusic && before.Volume == _settings.Volume
                && before.LogoutDestination == _settings.LogoutDestination) return;
            GordianLog.Info(LogCategories.Lobby, $"Lobby config: title music {_settings.TitleMusic}, volume {_settings.Volume}, " +
                $"logout to {_settings.LogoutDestination}.");
            _changedSettings = _settings.Clone();
        }

        /// <summary>The Config window's help line (ROM/97/36), or null for a button without one (Gamepad).</summary>
        private string? ConfigHelpLine()
        {
            if (ConfigWindow == null || GamepadList != null) return null;
            int id = ConfigWindow.SelectedButtonId;
            int music = Array.IndexOf(TitleMusicButtons, id);
            int row = music >= 0
                ? (LobbyTitleMusic)music switch
                {
                    LobbyTitleMusic.WeAreVanadiel => LobbyTextTables.HelpTitleMusicWeAreVanadiel,
                    LobbyTitleMusic.Random => LobbyTextTables.HelpTitleMusicRandom,
                    _ => LobbyTextTables.HelpTitleMusicLatest + music,
                }
                : id switch
                {
                    ConfigVolumeButton => LobbyTextTables.HelpVolume,
                    ConfigLogoutTitleButton => LobbyTextTables.HelpLogoutTitleScreen,
                    ConfigLogoutSelectButton => LobbyTextTables.HelpLogoutSelectCharacter,
                    _ => -1,
                };
            return row >= 0 ? _text?.Config(row) ?? string.Empty : string.Empty;
        }

        /// <summary>Brings the drawn views up to date with the input state (every <see cref="Touch"/>).</summary>
        private void SyncConfigViews()
        {
            if (ConfigView is { } view && ConfigWindow is { } window)
            {
                // While a slider is adjusted retail hides the cursor (PR #930). The chosen values' underlines and the slider's
                // fill are drawn by the lobby itself in retail's colours (StockUiLobby), not as the in-game pages' marks.
                view.SelectedButtonId = AdjustingSlider != 0 ? 0 : window.SelectedButtonId;
            }
            if (GamepadListView is { } list && GamepadList is { } input)
            {
                RefreshGamepadRows(list);
                list.SelectedButtonId = input.SelectedButtonId;
            }
        }

        /// <summary>
        /// <c>lobycwin</c> without its Background Aspect Ratio row: button 4 removed, the Gamepad button and the frame
        /// image's parts below the row moved up a row, the frame (and its background, sampled 1:1) 38 px shorter, and the
        /// links that led to button 4 led to Gamepad. <paramref name="frameImage"/> is the rebuilt frame image (null when
        /// the DAT has none, as in the fallback layout).
        /// </summary>
        internal static UiMenuDefinition WithoutAspectRow(UiMenuDefinition source, UiResourceLibrary? library, out UiImage? frameImage)
        {
            frameImage = null;
            if (source.FindButton(ConfigAspectButton) == null) return source;
            var buttons = new List<UiMenuButton>();
            foreach (var button in source.Buttons)
            {
                if (button.ButtonId == ConfigAspectButton) continue;
                buttons.Add(new UiMenuButton
                {
                    X = button.X, Y = (short)(button.Y > AspectRowBottom ? button.Y - ConfigRowPitch : button.Y),
                    CursorOffsetX = button.CursorOffsetX, CursorOffsetY = button.CursorOffsetY, Width = button.Width, Height = button.Height,
                    SelectRectOffsetX = button.SelectRectOffsetX, SelectRectOffsetY = button.SelectRectOffsetY, ButtonId = button.ButtonId,
                    NavUp = button.NavUp == ConfigAspectButton ? (sbyte)ConfigLogoutTitleButton : button.NavUp,
                    NavDown = button.NavDown == ConfigAspectButton ? (sbyte)ConfigGamepadButton : button.NavDown,
                    NavLeft = button.NavLeft, NavRight = button.NavRight, Shapes = button.Shapes,
                    HelpTextId = button.HelpTextId, TitleTextId = button.TitleTextId,
                });
            }
            var frame = source.Frame;
            short height = (short)(frame.Height - ConfigRowPitch);
            foreach (var shape in frame.Shapes)
            {
                if (shape.Kind != 0 || library == null || !library.TryGetImage(shape, out var image)) continue;
                var parts = new List<UiSpritePart>();
                foreach (var part in image.Parts)
                {
                    if (part.TrimmedTextureName.Equals("newtex", StringComparison.OrdinalIgnoreCase))
                    {
                        parts.Add(ShortenBackground(part, ConfigRowPitch));
                        continue;
                    }
                    int top = part.TopLeft.Y;
                    if (top >= AspectRowTop && top <= AspectRowBottom) continue;
                    parts.Add(top > AspectRowBottom ? MovePart(part, -ConfigRowPitch) : part);
                }
                frameImage = new UiImage { Parts = parts.ToArray() };
                break;
            }
            return new UiMenuDefinition
            {
                DatId = source.DatId, Category = source.Category, Name = source.Name, MenuType = source.MenuType,
                Frame = new UiMenuFrame
                {
                    X = frame.X, Y = frame.Y, CursorOffsetX = frame.CursorOffsetX, CursorOffsetY = frame.CursorOffsetY,
                    Width = frame.Width, Height = height, DrawOffsetX = frame.DrawOffsetX, DrawOffsetY = frame.DrawOffsetY,
                    Anchor = frame.Anchor, Shapes = frame.Shapes, HelpTextId = frame.HelpTextId, TitleTextId = frame.TitleTextId,
                },
                Buttons = buttons,
            };
        }

        private static UiSpritePart MovePart(UiSpritePart part, int dy) => CopyPart(part, dy, 0);

        /// <summary>The background quad with its bottom edge (and its source rectangle) <paramref name="by"/> px shorter.</summary>
        private static UiSpritePart ShortenBackground(UiSpritePart part, int by) => CopyPart(part, 0, by);

        private static UiSpritePart CopyPart(UiSpritePart part, int dy, int shorten) => new()
        {
            TopLeft = new UiPoint(part.TopLeft.X, (short)(part.TopLeft.Y + dy)),
            TopRight = new UiPoint(part.TopRight.X, (short)(part.TopRight.Y + dy)),
            BottomLeft = new UiPoint(part.BottomLeft.X, (short)(part.BottomLeft.Y + dy - shorten)),
            BottomRight = new UiPoint(part.BottomRight.X, (short)(part.BottomRight.Y + dy - shorten)),
            SourceX = part.SourceX,
            SourceY = part.SourceY,
            SourceWidth = part.SourceWidth,
            SourceHeight = (ushort)Math.Max(1, part.SourceHeight - shorten),
            Flags = part.Flags,
            ColorTopLeft = part.ColorTopLeft,
            ColorTopRight = part.ColorTopRight,
            ColorBottomLeft = part.ColorBottomLeft,
            ColorBottomRight = part.ColorBottomRight,
            TextureAttributes = part.TextureAttributes,
            TextureName = part.TextureName,
        };

        // ---- The gamepad assignment list ----

        private void OpenGamepadList()
        {
            var definition = Menu(GamepadListMenuName, 1).Definition;
            GamepadList = new LobbyMenu(definition, 1);
            GamepadListView = new StockUiOpenMenu(definition, null, Array.Empty<string>(), null, listKind: StockUiListKind.GamepadAssign);
            _captureEntry = -1;
            RefreshGamepadRows(GamepadListView);
            UpdateHelp();
        }

        private void CloseGamepadList()
        {
            GamepadList = null;
            GamepadListView = null;
            _captureEntry = -1;
            UpdateHelp();
        }

        /// <summary>The rows: each function and its buttons, then "Reset to Default" (as the in-game list, #21).</summary>
        private void RefreshGamepadRows(StockUiOpenMenu list)
        {
            var profile = GamepadProfile?.Invoke();
            var functions = GamepadAssignments.Functions;
            var rows = new List<StockUiListRow>(functions.Count + 1);
            for (int i = 0; i < functions.Count; i++)
            {
                string value = _captureEntry == i ? StockUiMenuController.GamepadCapturePrompt
                    : profile != null ? GamepadAssignments.Describe(profile, functions[i]) : "-";
                rows.Add(new StockUiListRow(rows.Count + 1, functions[i].Label, false, Value: value));
            }
            rows.Add(new StockUiListRow(rows.Count + 1, StockUiMenuController.GamepadResetLabel, false));
            list.Rows = rows;
        }

        private int GamepadRowCount => GamepadAssignments.Functions.Count + 1;

        /// <summary>How many rows the list shows at once (its 14 row buttons, or fewer without the DAT).</summary>
        private int GamepadVisibleRows => GamepadListView is { VisibleRows: > 0 } view ? view.VisibleRows : StockUiConfigPages.GamepadAssignRows;

        private bool IsGamepadRow(int buttonId)
        {
            if (GamepadListView is not { } view || buttonId < 1 || buttonId > GamepadVisibleRows) return false;
            return view.EntryIndex(buttonId) < GamepadRowCount && GamepadList?.Definition.FindButton(buttonId) != null;
        }

        private void HandleGamepadList(LobbyInput input)
        {
            var list = GamepadList!;
            var view = GamepadListView!;
            if (_captureEntry >= 0)
            {
                // Waiting for a button: the keyboard's Cancel gives up (the pad's buttons are assigned, LobbyGamepad).
                if (input == LobbyInput.Cancel) EndGamepadCapture();
                return;
            }
            int visible = Math.Min(GamepadVisibleRows, GamepadRowCount);
            int maxFirst = Math.Max(0, GamepadRowCount - visible);
            switch (input)
            {
                case LobbyInput.Up:
                case LobbyInput.Down:
                {
                    // One row at a time, scrolling at the ends and wrapping, as the in-game lists do.
                    int entry = view.EntryIndex(list.SelectedButtonId) + (input == LobbyInput.Down ? 1 : -1);
                    if (entry < 0) entry = GamepadRowCount - 1;
                    if (entry >= GamepadRowCount) entry = 0;
                    ScrollGamepadListTo(entry, visible, maxFirst);
                    break;
                }
                case LobbyInput.Left:
                case LobbyInput.Right:
                {
                    // A page at a time.
                    int entry = Math.Clamp(view.EntryIndex(list.SelectedButtonId) + (input == LobbyInput.Right ? visible : -visible), 0, GamepadRowCount - 1);
                    ScrollGamepadListTo(entry, visible, maxFirst);
                    break;
                }
                case LobbyInput.Confirm:
                    ActivateGamepadRow(view.EntryIndex(list.SelectedButtonId));
                    break;
                case LobbyInput.Cancel:
                    CloseGamepadList();
                    break;
            }
        }

        private void ScrollGamepadListTo(int entry, int visible, int maxFirst)
        {
            var view = GamepadListView!;
            int first = view.FirstRow;
            if (entry < first) first = entry;
            else if (entry >= first + visible) first = entry - visible + 1;
            first = Math.Clamp(first, 0, maxFirst);
            if (first != view.FirstRow)
            {
                view.ScrollFrom = Math.Abs(first - view.FirstRow) == 1 ? view.FirstRow : first;
                view.ScrollStartedAt = Stopwatch.GetTimestamp();
                view.FirstRow = first;
            }
            GamepadList!.SelectedButtonId = entry - first + 1;
        }

        private void ActivateGamepadRow(int entry)
        {
            if (entry < 0 || entry >= GamepadRowCount) return;
            if (entry >= GamepadAssignments.Functions.Count)
            {
                ShowChoice(YesNoPromptMenu, new[] { StockUiMenuController.GamepadResetPrompt }, PromptSecondButton, yes =>
                {
                    UpdateHelp();
                    if (yes) _pendingGamepadEdit = GamepadAssignments.ResetDefaults;
                });
                return;
            }
            if (GamepadProfile?.Invoke() == null || GamepadProfileEdited == null) return;
            _captureEntry = entry;
            _captureLeft = StockUiMenuController.GamepadCaptureTimeout;
        }

        private void EndGamepadCapture() => _captureEntry = -1;

        /// <summary>An edit of the input profile to apply once the lock is let go (the hub tells its listeners synchronously).</summary>
        private Action<InputProfile>? _pendingGamepadEdit;

        /// <summary>
        /// One input tick of the gamepad list (<see cref="LobbyGamepad"/>): while it waits, <paramref name="pressed"/> (the
        /// first button pressed this tick, or none) is assigned to the row's function, swapping as the in-game list does;
        /// five seconds without one give up. Also applies a confirmed reset. Returns true while the list owns the pad.
        /// </summary>
        public bool UpdateGamepadCapture(GamepadButton pressed, TimeSpan elapsed)
        {
            Action<InputProfile>? edit;
            bool owned;
            lock (SyncRoot)
            {
                edit = _pendingGamepadEdit;
                _pendingGamepadEdit = null;
                owned = GamepadList != null && _captureEntry >= 0;
                if (owned)
                {
                    if (pressed != GamepadButton.None)
                    {
                        var function = GamepadAssignments.Functions[_captureEntry];
                        edit += profile => GamepadAssignments.Assign(profile, function, pressed);
                        GordianLog.Info(LogCategories.Input, $"Gamepad (lobby): {GamepadAssignments.ButtonName(pressed)} assigned to {function.Label}.");
                        EndGamepadCapture();
                    }
                    else
                    {
                        _captureLeft -= elapsed;
                        if (_captureLeft <= TimeSpan.Zero) EndGamepadCapture();
                    }
                }
                if (owned || edit != null) Touch();
            }
            if (edit != null && GamepadProfileEdited is { } apply)
            {
                apply(edit);
                lock (SyncRoot) Touch();
            }
            return owned;
        }
    }
}

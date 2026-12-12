using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Gordian.App.Common;
using Gordian.App.Services;
using Gordian.App.ViewModels;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Engine.Sessions;

namespace Gordian.App
{
    public partial class MainWindow : Window
    {
        private readonly MainWindowViewModel _viewModel;
        private readonly DispatcherTimer _inputLoopTimer;
        private readonly IGamepadDriver _gamepadDriver;
        private long _lastInputLoopTimestamp;

        private DispatcherTimer? _logsPollTimer;

        /// <summary>
        /// Wires the Logs tab (#566): the tree and status file load now, a half-second timer follows the shown file and
        /// the folder, and the status box keeps its newest line in view.
        /// </summary>
        private void InitializeLogsTab()
        {
            var logs = _viewModel.Logs;
            logs.OpenFolderRequested += path => _ = OpenLogsFolderAsync(path);
            // Following scrolls the viewer's ScrollViewer to its end rather than calling ScrollIntoView on the last line:
            // with tens of thousands of wrapped lines of varying height, ScrollIntoView realized and then recycled rows one
            // by one for up to a minute on the UI thread, stalling the game loop with it (#1036).
            ScrollViewer? LogScroll() => this.FindControl<ListBox>("LogLinesListBox")?.FindDescendantOfType<ScrollViewer>();
            logs.LinesAppended += () =>
            {
                if (!logs.Follow) return;
                Dispatcher.UIThread.Post(() => LogScroll()?.ScrollToEnd());
            };
            logs.LinesReplaced += () => Dispatcher.UIThread.Post(() =>
            {
                // Start every newly shown file or filter from the top, so a short file never keeps the long one's offset
                // (and sits at the bottom); then follow to the newest line, which leaves a short file at the top.
                if (LogScroll() is not { } scroll) return;
                scroll.Offset = default;
                if (logs.Follow) scroll.ScrollToEnd();
            }, DispatcherPriority.Background);
            _viewModel.RecentStatusLines.CollectionChanged += (_, _) =>
                Dispatcher.UIThread.Post(() => this.FindControl<ScrollViewer>("StatusHistoryScroll")?.ScrollToEnd());

            logs.Start();
            _logsPollTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => logs.Poll());
            _logsPollTimer.Start();
            Closed += (_, _) => _logsPollTimer?.Stop();
        }

        /// <summary>
        /// Opens the folder the logs are written to in the OS file manager. It is <c>GordianLog.LogsDirectory</c> (next to
        /// the exe, or the user's application data folder when the exe is in Program Files), never a path built here.
        /// </summary>
        private async System.Threading.Tasks.Task OpenLogsFolderAsync(string path)
        {
            try
            {
                System.IO.Directory.CreateDirectory(path);
                var launcher = TopLevel.GetTopLevel(this)?.Launcher;
                bool opened = launcher != null && await launcher.LaunchDirectoryInfoAsync(new System.IO.DirectoryInfo(path));
                if (!opened) Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.App, $"The OS did not open the logs folder {path}.");
            }
            catch (Exception ex)
            {
                Gordian.Core.Diagnostics.GordianLog.Error(Gordian.Core.Diagnostics.LogCategories.App, $"Could not open the logs folder {path}", ex);
            }
        }

        /// <summary>Copies the selected log lines, or every shown line when none is selected.</summary>
        private async void OnCopyLogLinesClick(object? sender, RoutedEventArgs e)
        {
            var listBox = this.FindControl<ListBox>("LogLinesListBox");
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (listBox == null || clipboard == null) return;
            // A set: Ctrl+A on a large log selects tens of thousands of lines, and a list's Contains made Copy quadratic (#1036).
            var selected = listBox.SelectedItems?.OfType<LogLineItem>().ToHashSet();
            var lines = selected is { Count: > 0 }
                ? _viewModel.Logs.Lines.Where(selected.Contains)
                : _viewModel.Logs.Lines;
            try
            {
                await clipboard.SetTextAsync(LogsViewModel.JoinLines(lines));
            }
            catch (Exception ex)
            {
                Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Clipboard, $"Could not copy log lines: {ex.Message}");
            }
        }

        public MainWindow()
        {
            InitializeComponent();
            WindowPlacementManager.Default.TrackWindow(this, "MainWindow");

            var consoleListBox = this.FindControl<ListBox>("ConsoleListBox");
            if (consoleListBox != null)
            {
                AutoCopyBehavior.Attach(consoleListBox);
            }
            var chatListBox = this.FindControl<ListBox>("MainChatListBox");
            if (chatListBox != null)
            {
                AutoCopyBehavior.Attach(chatListBox);
            }

            // The profiles load once the window is up: reading them looks up the master key, and an OS key store may first
            // ask to unlock or allow access (#531, PR #830).
            _viewModel = new MainWindowViewModel(loadProfilesLater: true);
            DataContext = _viewModel;
            _viewModel.LsbAccounts.CopyToClipboard = async text =>
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard != null) await clipboard.SetTextAsync(text);
            };

            string? launchProfile = Services.DevLaunchOptions.Current.ProfileName;
            Opened += async (s, e) =>
            {
                try
                {
                    await _viewModel.LoadProfilesAsync();
                }
                catch (Exception ex)
                {
                    Gordian.Core.Diagnostics.GordianLog.Error(Gordian.Core.Diagnostics.LogCategories.Profile, $"Loading the profiles failed: {ex.Message}");
                    _viewModel.StatusMessage = $"Loading the profiles failed: {ex.Message}";
                    return;
                }
                if (launchProfile != null) _viewModel.LaunchProfileByName(launchProfile);
            };

            _viewModel.Chat.RequestScrollToEnd += (s, e) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    var listBox = this.FindControl<ListBox>("MainChatListBox");
                    if (listBox != null && listBox.ItemCount > 0)
                    {
                        listBox.ScrollIntoView(listBox.ItemCount - 1);
                    }
                });
            };

            InitializeLogsTab();

            _viewModel.Chat.RequestOpenPopOutWindow += (s, e) =>
            {
                var chatWin = new ChatWindow(_viewModel.Chat);
                chatWin.Show(this);
            };

            _viewModel.Console.RequestScrollToEnd += (s, e) =>
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    var listBox = this.FindControl<ListBox>("ConsoleListBox");
                    if (listBox != null && listBox.ItemCount > 0)
                    {
                        listBox.ScrollIntoView(listBox.ItemCount - 1);
                    }
                });
            };

            // Initialize cross-platform Gamepad Driver via SDL3 (ppy.SDL3-CS; supports XInput, DirectInput, DualSense, HID)
            var sdlDriver = new SdlGamepadDriver();
            if (sdlDriver.IsAvailable)
            {
                _gamepadDriver = sdlDriver;
            }
            else if (OperatingSystem.IsWindows())
            {
                _gamepadDriver = new XInputGamepadDriver();
            }
            else
            {
                _gamepadDriver = new VirtualGamepadDriver();
            }

            // Gameplay keyboard/mouse input (movement, camera, actions) is captured on ViewportWindow,
            // the window that actually renders and receives focus during play — not here. MainWindow
            // only needs to let Escape unfocus a text box so keyboard control can resume.
            AddHandler(InputElement.KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);

            _lastInputLoopTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            _inputLoopTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _inputLoopTimer.Tick += OnInputLoopTick;
            _inputLoopTimer.Start();
            // The game itself steps 30 times a second on the game loop's schedule (#964).
            Gordian.App.Services.GameLoop.Start(RunGameStep);
            // Capture mode: the capturing viewport runs the game step and the input tick once per frame instead
            // (docs/events/capture-mode.md), the step first as the game loop's would come before the input it follows.
            if (Gordian.App.Capture.CaptureDriver.Current is { } capture) capture.GameTick = step =>
            {
                RunGameStep(step);
                RunInputLoop(step);
            };
        }

        protected override void OnUnloaded(RoutedEventArgs e)
        {
            _inputLoopTimer.Stop();
            _inputLoopTimer.Tick -= OnInputLoopTick;
            Gordian.App.Services.GameLoop.Stop();
            if (Gordian.App.Capture.CaptureDriver.Current is { } capture) capture.GameTick = null;

            _gamepadDriver.Dispose();
            _viewModel.Dispose();
            SessionRegistry.Default.Clear();
            base.OnUnloaded(e);
        }

        private bool IsTextBoxFocused()
        {
            var focused = FocusManager?.GetFocusedElement();
            return focused is TextBox;
        }

        private void OnWindowKeyDown(object? sender, KeyEventArgs e)
        {
            // When typing in a text box, Escape unfocuses it so keyboard control can resume elsewhere.
            if (IsTextBoxFocused() && e.Key == Key.Escape)
            {
                FocusManager?.Focus(null, NavigationMethod.Unspecified);
                e.Handled = true;
            }
        }

        private CharacterSession? _lastGamepadTarget;
        private readonly Gordian.Engine.Ui.Lobby.LobbyGamepad _lobbyGamepad = new();

        private void OnInputLoopTick(object? sender, EventArgs e)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            TimeSpan elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(_lastInputLoopTimestamp, now);
            _lastInputLoopTimestamp = now;

            // Clamp max single frame delta to prevent teleporting after a long freeze or window drag
            if (elapsed > TimeSpan.FromMilliseconds(100))
            {
                elapsed = TimeSpan.FromMilliseconds(100);
            }

            // In capture mode the capturing viewport runs this tick once per frame, with the frame's step.
            if (Gordian.App.Capture.CaptureDriver.Current is { DrivesTicks: true }) return;
            RunInputLoop(elapsed);
        }

        /// <summary>
        /// One game step (#964): every session's event VM advances by <paramref name="step"/>, whole 60 Hz frames of the game
        /// clock. The game loop runs it 30 times a second, or in capture mode the capturing viewport once per presented frame.
        /// </summary>
        private static void RunGameStep(TimeSpan step)
        {
            foreach (var session in SessionRegistry.Default.ActiveSessions)
            {
                using (Gordian.Core.Diagnostics.GordianLog.BeginScope(session.LogScope))
                {
                    session.StepGame(step);
                }
            }
        }

        /// <summary>
        /// One input-loop tick: polls the gamepad and runs every session's update by <paramref name="elapsed"/>. The 16 ms
        /// timer runs it, or in capture mode the capturing viewport, once per presented frame.
        /// </summary>
        private void RunInputLoop(TimeSpan elapsed)
        {
            // The gamepad drives one character: the one in the focused viewport window (main or popped out), else the
            // one in the viewport focused last (#150). Every other character gets a disconnected pad.
            var viewports = ViewportWindowManager.Default;
            var gamepadTarget = viewports.WindowFocus.ResolveGamepadTarget(
                viewports.PrimaryViewModel.ActiveTab?.Session ?? _viewModel.Console.SelectedSession);

            // Enable, Always Enable and Rumble are the pad's own settings (Controls & Input), the same whichever character
            // it drives. Read from the character's profile they only held for the console's selected character: the
            // others run on a default profile, so a popped-out character lost the pad on alt-tab (#150, round 2).
            bool isGamepadEnabled = _viewModel.Controls.GamepadEnabled;
            bool alwaysEnable = _viewModel.Controls.AlwaysEnableGamepad;
            bool rumbleEnabled = _viewModel.Controls.GamepadRumbleEnabled;
            bool windowFocused = this.IsActive || viewports.WindowFocus.IsAppFocused;

            _gamepadDriver.RumbleEnabled = rumbleEnabled;

            // Polling only occurs if enabled AND (a GordianXI window is active OR AlwaysEnableGamepad is set)
            bool shouldPoll = isGamepadEnabled && (windowFocused || alwaysEnable);
            var padState = shouldPoll ? _gamepadDriver.Poll(0) : GamepadState.Disconnected;

            // The character lobby takes the pad while its window is the one in use (#553): its menus, with the profile's
            // menu buttons; no character gets it meanwhile.
            var lobby = viewports.GamepadLobby;
            _lobbyGamepad.Update(lobby, padState, Gordian.Engine.Input.InputProfileHub.Default.Profile, elapsed);
            if (lobby != null) gamepadTarget = null;
            // Next Character from the lobby: on to the first character, the lobby parked behind it (as Ctrl+Tab).
            if (lobby != null && _lobbyGamepad.NextCharacterPressed)
            {
                var chosen = viewports.PrimaryViewModel.CycleNextCharacter();
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Viewport, $"Next Character (gamepad): lobby -> {chosen?.CharacterName ?? "none"}");
            }

            // A character that takes the pad from another ignores the buttons still held from it until they are let go:
            // otherwise LB (Next Character) fired again on every character it landed on (round 1, B7).
            if (!ReferenceEquals(gamepadTarget, _lastGamepadTarget))
            {
                gamepadTarget?.InputState.IgnoreHeldGamepadButtons();
                _lastGamepadTarget = gamepadTarget;
            }

            var activeSessions = SessionRegistry.Default.ActiveSessions;
            foreach (var session in activeSessions)
            {
                if (ReferenceEquals(session, gamepadTarget))
                {
                    session.InputState.SetGamepadState(padState);
                }
                else if (session.InputState.CurrentGamepad.IsConnected)
                {
                    // Characters that are not the gamepad's must never receive its input
                    session.InputState.SetGamepadState(GamepadState.Disconnected);
                }

                using (Gordian.Core.Diagnostics.GordianLog.BeginScope(session.LogScope))
                {
                    session.Update(elapsed);
                }
            }
            if (activeSessions.Count == 0 && gamepadTarget != null)
            {
                gamepadTarget.InputState.SetGamepadState(padState);
                using (Gordian.Core.Diagnostics.GordianLog.BeginScope(gamepadTarget.LogScope))
                {
                    gamepadTarget.Update(elapsed);
                }
            }

            // Next Character (the gamepad's L1 by default, #326): the next character in tab order, as Ctrl+Tab does (#151);
            // a popped-out one has its window brought forward, and the pad follows the focus there.
            if (gamepadTarget != null && gamepadTarget.InputState.WasActionTriggered(Gordian.Engine.Input.InputAction.CycleCharacter))
            {
                var chosen = viewports.PrimaryViewModel.CycleFrom(gamepadTarget, +1);
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Viewport, $"Next Character (gamepad): {gamepadTarget.CharacterName} -> {chosen?.CharacterName ?? "none"}");
            }

            _viewModel.Controls.UpdateTelemetry();
        }

        private void OnColumnHeaderDragDelta(object? sender, VectorEventArgs e)
        {
            if (sender is Control control && control.Tag is string colName && DataContext is MainWindowViewModel mainVm)
            {
                mainVm.StateInspector.AdjustColumnWidth(colName, e.Vector.X);
            }
        }

        private void OnMainChatMessageInputKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && _viewModel.Chat.CanSendMessage())
            {
                _ = _viewModel.Chat.ExecuteSendMessageAsync();
                e.Handled = true;
            }
        }

        private void OnConsoleInputKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                _ = _viewModel.Console.ExecuteInputAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                _viewModel.Console.HistoryPrevious();
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                _viewModel.Console.HistoryNext();
                e.Handled = true;
            }
        }

        private ProfileItemViewModel? _draggedProfile;

        private void OnRenameTextBoxKeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is TextBox tb && tb.DataContext is LaunchFolderViewModel folder)
            {
                if (e.Key == Key.Enter)
                {
                    folder.CommitRename();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape)
                {
                    folder.CancelRename();
                    e.Handled = true;
                }
            }
        }

        private async void OnProfilePointerPressed(object? sender, PointerPressedEventArgs e)
        {
            // Do not initiate drag if user clicked interactive buttons or checkboxes
            if (e.Source is Button || e.Source is CheckBox || e.Source is TextBox)
            {
                return;
            }

            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
                sender is Control ctrl &&
                ctrl.DataContext is ProfileItemViewModel profile)
            {
                _draggedProfile = profile;
                var data = new DataTransfer();
                data.Add(DataTransferItem.CreateText(profile.ProfileName));
                try
                {
                    await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
                }
                finally
                {
                    _draggedProfile = null;
                }
            }
        }

        private void OnFolderDragOver(object? sender, DragEventArgs e)
        {
            e.DragEffects = _draggedProfile != null ? DragDropEffects.Move : DragDropEffects.None;
        }

        private void OnFolderDrop(object? sender, DragEventArgs e)
        {
            if (_draggedProfile != null &&
                sender is Control ctrl &&
                ctrl.DataContext is LaunchFolderViewModel folder)
            {
                _viewModel.MoveProfileToFolder(_draggedProfile, folder);
            }
        }

        private void OnProfileDragOver(object? sender, DragEventArgs e)
        {
            if (_draggedProfile != null &&
                sender is Control ctrl &&
                ctrl.DataContext is ProfileItemViewModel targetProfile &&
                targetProfile != _draggedProfile)
            {
                e.DragEffects = DragDropEffects.Move;
            }
            else
            {
                e.DragEffects = DragDropEffects.None;
            }
        }

        private void OnProfileDrop(object? sender, DragEventArgs e)
        {
            if (_draggedProfile != null &&
                sender is Control ctrl &&
                ctrl.DataContext is ProfileItemViewModel targetProfile &&
                targetProfile != _draggedProfile)
            {
                var pos = e.GetPosition(ctrl);
                bool insertAfter = pos.Y > (ctrl.Bounds.Height / 2);
                _viewModel.MoveProfileRelative(_draggedProfile, targetProfile, insertAfter);
            }
        }

        /// <summary>The profile editor's Browse button: picks the profile's FFXI install folder.</summary>
        private async void OnBrowseGameDirectoryClick(object? sender, RoutedEventArgs e)
        {
            string? path = await PickGameDirectoryAsync(_viewModel.FormGameDirectory);
            if (path == null) return;
            _viewModel.FormGameDirectory = path;
            if (!AppResourceManager.LooksLikeGameDirectory(path))
            {
                _viewModel.StatusMessage = $"'{path}' has no VTABLE.DAT and FTABLE.DAT: pick the FFXI folder itself (e.g. ...{System.IO.Path.DirectorySeparatorChar}SquareEnix{System.IO.Path.DirectorySeparatorChar}FINAL FANTASY XI).";
            }
        }

        /// <summary>The Profiles tab's Browse button: picks the app-wide default FFXI install folder.</summary>
        private async void OnBrowseDefaultGameDirectoryClick(object? sender, RoutedEventArgs e)
        {
            string? path = await PickGameDirectoryAsync(_viewModel.DefaultGameDirectory);
            if (path != null) _viewModel.DefaultGameDirectory = path;
        }

        /// <summary>A folder picker for an FFXI install, starting at <paramref name="current"/> when it exists; null when cancelled.</summary>
        private async System.Threading.Tasks.Task<string?> PickGameDirectoryAsync(string? current)
        {
            try
            {
                var options = new Avalonia.Platform.Storage.FolderPickerOpenOptions
                {
                    Title = "Choose the FFXI install folder (the one with VTABLE.DAT)",
                    AllowMultiple = false,
                };
                if (!string.IsNullOrWhiteSpace(current) && System.IO.Directory.Exists(current))
                {
                    options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(new Uri(System.IO.Path.GetFullPath(current)));
                }

                var folders = await StorageProvider.OpenFolderPickerAsync(options);
                return folders.Count > 0 ? Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(folders[0]) : null;
            }
            catch (Exception ex)
            {
                Gordian.Core.Diagnostics.GordianLog.Error(Gordian.Core.Diagnostics.LogCategories.App, "Could not open the folder picker", ex);
                _viewModel.StatusMessage = $"Could not open the folder picker: {ex.Message}";
                return null;
            }
        }

        private void OnRootDragOver(object? sender, DragEventArgs e)
        {
            e.DragEffects = _draggedProfile != null ? DragDropEffects.Move : DragDropEffects.None;
        }

        private void OnRootDrop(object? sender, DragEventArgs e)
        {
            if (_draggedProfile != null)
            {
                _viewModel.MoveProfileToFolder(_draggedProfile, null);
            }
        }
    }
}


// src/Gordian.App/Services/ViewportWindowManager.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia.Threading;
using Gordian.App.Graphics;
using Gordian.App.ViewModels;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network;
using Gordian.Engine.Sessions;

namespace Gordian.App.Services
{
    /// <summary>
    /// Coordinates the lifecycle of 3D viewport rendering windows, supporting automatic
    /// launch on character connection, character tab management, and multi-monitor tear-off pop-out windows.
    /// </summary>
    public sealed class ViewportWindowManager : IDisposable
    {
        private static readonly Lazy<ViewportWindowManager> _defaultInstance =
            new(() => new ViewportWindowManager());

        public static ViewportWindowManager Default => _defaultInstance.Value;

        /// <summary>
        /// Optional UI dispatcher override for testing environments where the Avalonia UIThread is not running.
        /// </summary>
        public static Action<Action>? UiDispatcher { get; set; }

        private static void PostToUi(Action action)
        {
            if (UiDispatcher != null)
            {
                UiDispatcher(action);
            }
            else
            {
                Dispatcher.UIThread.Post(action);
            }
        }

        private readonly SessionRegistry _sessionRegistry;
        private readonly ConcurrentDictionary<Guid, ViewportWindow> _secondaryWindows = new();
        private ViewportWindow? _primaryWindow;
        private ViewportViewModel _primaryViewModel;
        private bool _isDisposed;

        public ViewportWindowManager(
            SessionRegistry? sessionRegistry = null,
            ViewportViewModel? primaryViewModel = null)
        {
            _sessionRegistry = sessionRegistry ?? SessionRegistry.Default;
            _primaryViewModel = primaryViewModel ?? new ViewportViewModel(enableAutoSave: false);

            _sessionRegistry.SessionRegistered += OnSessionRegistered;
            _sessionRegistry.SessionUnregistered += OnSessionUnregistered;

            _primaryViewModel.TabPoppedOut += OnTabPoppedOut;
            _primaryViewModel.ViewportWindowRequested += OnViewportWindowRequested;
            _primaryViewModel.ViewportReopenRequested += OnViewportReopenRequested;
            _primaryViewModel.PropertyChanged += OnPrimaryViewModelPropertyChanged;
        }

        public ViewportViewModel PrimaryViewModel => _primaryViewModel;

        public ViewportWindow? PrimaryWindow => _primaryWindow;

        /// <summary>Whether the primary viewport window or any pop-out is open (each reads the DATs, #665).</summary>
        public bool HasOpenWindows => _primaryWindow != null || !_secondaryWindows.IsEmpty;

        /// <summary>
        /// Which viewport window (primary or popped out) has the focus and which character it shows (#150), and whether
        /// any GordianXI window is active: the gamepad and the sound controls both follow it (#304).
        /// </summary>
        public WindowFocusTracker WindowFocus { get; } = new();

        /// <summary>
        /// Checks whether the primary or any secondary popped-out 3D viewport window currently has keyboard/window focus.
        /// </summary>
        public bool IsAnyViewportActive() => WindowFocus.IsViewportFocused;

        public void SetPrimaryViewModel(ViewportViewModel viewModel)
        {
            ArgumentNullException.ThrowIfNull(viewModel);

            if (_primaryViewModel != null)
            {
                _primaryViewModel.TabPoppedOut -= OnTabPoppedOut;
                _primaryViewModel.ViewportWindowRequested -= OnViewportWindowRequested;
                _primaryViewModel.ViewportReopenRequested -= OnViewportReopenRequested;
                _primaryViewModel.PropertyChanged -= OnPrimaryViewModelPropertyChanged;
            }

            _primaryViewModel = viewModel;
            _primaryViewModel.TabPoppedOut += OnTabPoppedOut;
            _primaryViewModel.ViewportWindowRequested += OnViewportWindowRequested;
            _primaryViewModel.ViewportReopenRequested += OnViewportReopenRequested;
            _primaryViewModel.PropertyChanged += OnPrimaryViewModelPropertyChanged;
        }

        private void OnViewportWindowRequested(object? sender, EventArgs e) => ShowPrimaryWindow();

        private void OnViewportReopenRequested(object? sender, EventArgs e) => ReopenViewports();

        private bool _reopening;

        /// <summary>How long to wait for the closed windows to release the shared device before reopening anyway.</summary>
        private static readonly TimeSpan ReopenDeviceWait = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Closes the main viewport window and every pop-out and opens them again, so a changed graphics backend applies
        /// (#319, #320). The device is created again when the last window has released it. The sessions stay connected;
        /// each character keeps its window (main or pop-out) and the main window its active tab, and the windows return to
        /// their saved placement.
        /// </summary>
        public void ReopenViewports()
        {
            PostToUi(() =>
            {
                if (_reopening || (_primaryWindow == null && _secondaryWindows.IsEmpty)) return;
                _reopening = true;

                bool primaryOpen = _primaryWindow != null;
                var activeTab = _primaryViewModel.ActiveTab;
                var poppedOut = new System.Collections.Generic.List<Guid>(_secondaryWindows.Keys);
                GordianLog.Info(LogCategories.ViewportManager, $"Reopening the viewport for the {_primaryViewModel.SelectedBackend} backend ({poppedOut.Count} pop-out(s)).");

                foreach (var window in new System.Collections.Generic.List<ViewportWindow>(_secondaryWindows.Values))
                {
                    try { window.Close(); }
                    catch (Exception ex) { GordianLog.Warn(LogCategories.ViewportManager, $"Failed to close a pop-out for the reopen: {ex.Message}"); }
                }
                try { _primaryWindow?.Close(); }
                catch (Exception ex) { GordianLog.Warn(LogCategories.ViewportManager, $"Failed to close the primary viewport for the reopen: {ex.Message}"); }
                _primaryWindow = null;

                var deadline = DateTime.UtcNow + ReopenDeviceWait;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (_, _) =>
                {
                    // The device goes when the last window has released it; the next window creates it with the new choice.
                    if (SharedGraphicsDevice.Current != null && DateTime.UtcNow < deadline) return;
                    timer.Stop();
                    if (SharedGraphicsDevice.Current != null) GordianLog.Warn(LogCategories.ViewportManager, "The viewport device was still open after the wait; reopening on it.");
                    try
                    {
                        if (primaryOpen)
                        {
                            if (activeTab != null && _primaryViewModel.CharacterTabs.Contains(activeTab)) _primaryViewModel.ActiveTab = activeTab;
                            ShowPrimaryWindow();
                        }
                        foreach (var sessionId in poppedOut)
                        {
                            foreach (var tab in _primaryViewModel.CharacterTabs)
                            {
                                if (tab.SessionId == sessionId) OnTabPoppedOut(this, tab);
                            }
                        }
                    }
                    finally
                    {
                        _reopening = false;
                        _primaryViewModel.RefreshBackendState();
                    }
                };
                timer.Start();
                _primaryViewModel.RefreshBackendState();
            });
        }

        /// <summary>
        /// Pop-out windows follow the switcher style, dock edges and auto-hide timing (#321) chosen in the settings (they
        /// show their one character).
        /// </summary>
        private void OnPrimaryViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(ViewportViewModel.SelectedTabStyle) or nameof(ViewportViewModel.SideRailEdge)
                or nameof(ViewportViewModel.TopRibbonEdge) or nameof(ViewportViewModel.SwitcherAutoHideDelayMs)
                or nameof(ViewportViewModel.SwitcherRevealEdgeDip))) return;
            foreach (var window in _secondaryWindows.Values)
            {
                if (window.DataContext is ViewportViewModel secondary) CopySwitcherSettings(secondary);
            }
        }

        private void CopySwitcherSettings(ViewportViewModel secondary)
        {
            secondary.SelectedTabStyle = _primaryViewModel.SelectedTabStyle;
            secondary.SideRailEdge = _primaryViewModel.SideRailEdge;
            secondary.TopRibbonEdge = _primaryViewModel.TopRibbonEdge;
            secondary.SwitcherAutoHideDelayMs = _primaryViewModel.SwitcherAutoHideDelayMs;
            secondary.SwitcherRevealEdgeDip = _primaryViewModel.SwitcherRevealEdgeDip;
        }

        /// <summary>Reports a viewport window's focus and the character it shows to <see cref="WindowFocus"/> until it closes.</summary>
        private void TrackFocus(ViewportWindow window, ViewportViewModel viewModel)
        {
            void Sync() => WindowFocus.SetWindowSession(window, viewModel.ShownLobby == null ? viewModel.ActiveTab?.Session : null);
            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName is nameof(ViewportViewModel.ActiveTab) or nameof(ViewportViewModel.Lobby)) Sync();
            }

            // The focus target draws every frame, the other viewport windows at the background rate (#301).
            void OnFocusChanged(object? sender, EventArgs e) => window.SetFocusTarget(WindowFocus.IsFocusTarget(window));

            viewModel.PropertyChanged += OnChanged;
            WindowFocus.Changed += OnFocusChanged;
            window.Activated += (_, _) => WindowFocus.Activated(window);
            window.Deactivated += (_, _) =>
            {
                WindowFocus.Deactivated(window);
                // Keys and buttons released while another window has the focus never reach this one: let them go now.
                viewModel.ReleaseHeldInput();
            };
            window.Closed += (_, _) =>
            {
                viewModel.PropertyChanged -= OnChanged;
                WindowFocus.Changed -= OnFocusChanged;
                WindowFocus.Remove(window);
            };
            Sync();
            OnFocusChanged(this, EventArgs.Empty);
        }

        /// <summary>
        /// Displays the primary 3D viewport window, creating it if not already open.
        /// </summary>
        public ViewportWindow ShowPrimaryWindow()
        {
            if (_primaryWindow == null)
            {
                // An empty viewport (no lobby, no character) shows the default install; switch to it if nothing uses
                // another one (#665). A lobby or a character keeps the install its launch selected.
                if (_primaryViewModel.Lobby == null && _primaryViewModel.CharacterTabs.Count == 0) AppResourceManager.SelectDefaultForViewport();

                _primaryWindow = new ViewportWindow("ViewportWindow")
                {
                    DataContext = _primaryViewModel
                };

                var window = _primaryWindow;
                window.Closed += (_, _) =>
                {
                    if (ReferenceEquals(_primaryWindow, window)) _primaryWindow = null;
                };
                TrackFocus(window, _primaryViewModel);

                window.Show();
            }
            else
            {
                _primaryWindow.Activate();
            }

            return _primaryWindow;
        }

        /// <summary>The lobbies opened and not yet closed, for callers on any thread (the view model's list is the UI thread's).</summary>
        private readonly HashSet<Gordian.Engine.Ui.Lobby.LobbyController> _openLobbies = new();

        /// <summary>
        /// Opens a character lobby in the primary viewport window (opening it), in place of the session tabs. With another
        /// lobby already open it waits behind it (#1385: profiles logging in together each get a character select screen,
        /// one after another, reached with Ctrl+Tab or when the one before closes), unless <paramref name="showNow"/>.
        /// Callable from any thread.
        /// </summary>
        /// <param name="showNow">Show it at once even with another lobby open (a Log Out returning to character select).</param>
        /// <returns>Whether it waits behind another lobby.</returns>
        public bool ShowLobby(Gordian.Engine.Ui.Lobby.LobbyController lobby, bool showNow = false)
        {
            ArgumentNullException.ThrowIfNull(lobby);
            bool waits, alreadyAccepted;
            lock (_openLobbies)
            {
                waits = !showNow && _openLobbies.Count > 0;
                alreadyAccepted = _openLobbies.Any(open => !open.IsLicencePending);
                _openLobbies.Add(lobby);
            }
            lobby.LicenceAccepted += () => AcceptWaitingLicences(lobby);
            // Joining a queue the player has already accepted the licence page in: no page to wait on.
            if (waits && alreadyAccepted) lobby.AcceptLicence();
            PostToUi(() =>
            {
                _primaryViewModel.AddLobby(lobby, showNow);
                ShowPrimaryWindow();
            });
            return waits;
        }

        /// <summary>
        /// The player accepted the licence page on one character select screen: the others open accept it too (#1385).
        /// Retail drops a session left on the licence page after a short while, far sooner than one on the title menu
        /// (maintainer, 2026-12-18), so the screens waiting behind it skip the page rather than wait on it.
        /// </summary>
        private void AcceptWaitingLicences(Gordian.Engine.Ui.Lobby.LobbyController accepted)
        {
            Gordian.Engine.Ui.Lobby.LobbyController[] others;
            lock (_openLobbies)
            {
                others = _openLobbies.Where(open => !ReferenceEquals(open, accepted)).ToArray();
            }
            foreach (var other in others) other.AcceptLicence();
        }

        /// <summary>
        /// Takes a lobby off the primary window (the next waiting one, if any, takes its place); the window closes when no
        /// lobby and no character tab is left to show.
        /// </summary>
        public void CloseLobby(Gordian.Engine.Ui.Lobby.LobbyController lobby)
        {
            lock (_openLobbies)
            {
                if (!_openLobbies.Remove(lobby)) return;
            }
            PostToUi(() =>
            {
                _primaryViewModel.RemoveLobby(lobby);
                CloseIdlePrimaryWindow();
            });
        }

        /// <summary>Whether a lobby is open (shown, parked or waiting).</summary>
        public bool IsLobbyOpen
        {
            get
            {
                lock (_openLobbies) return _openLobbies.Count > 0;
            }
        }

        /// <summary>
        /// The lobby the gamepad drives (#553): the one on show while its window (the primary viewport) is the one the player
        /// is looking at (focused, or focused last while another program has the focus); null otherwise.
        /// </summary>
        public Gordian.Engine.Ui.Lobby.LobbyController? GamepadLobby =>
            _primaryViewModel.ShownLobby is { } lobby && _primaryWindow != null && WindowFocus.IsFocusTarget(_primaryWindow) ? lobby : null;

        private int _lobbyReturns;

        /// <summary>Whether a Log Out is returning to the character select screen (between Begin and End).</summary>
        public bool IsReturningToLobby => Volatile.Read(ref _lobbyReturns) > 0;

        /// <summary>
        /// Starts a Log Out's return to the character select screen (#32): until <see cref="EndLobbyReturn"/>, the primary
        /// window stays open when its last tab goes and shows black, so the lobby appears in the same window. Callable from
        /// any thread; call it before the session disconnects.
        /// </summary>
        public void BeginLobbyReturn()
        {
            Interlocked.Increment(ref _lobbyReturns);
            PostToUi(() => _primaryViewModel.IsReturningToLobby = IsReturningToLobby);
        }

        /// <summary>
        /// Ends a return begun by <see cref="BeginLobbyReturn"/>, once the lobby is shown (or could not be): with no lobby
        /// and no tab left, the window closes as it would have.
        /// </summary>
        public void EndLobbyReturn()
        {
            if (Interlocked.Decrement(ref _lobbyReturns) < 0) Interlocked.Exchange(ref _lobbyReturns, 0);
            PostToUi(() =>
            {
                _primaryViewModel.IsReturningToLobby = IsReturningToLobby;
                CloseIdlePrimaryWindow();
            });
        }

        /// <summary>Closes the primary window when it has nothing to show: no tab, no lobby, no return under way.</summary>
        private void CloseIdlePrimaryWindow()
        {
            if (_primaryViewModel.CharacterTabs.Count != 0 || _primaryViewModel.Lobby != null || IsReturningToLobby || _primaryWindow == null) return;
            try
            {
                _primaryWindow.Close();
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.ViewportManager, $"Failed to cleanly close primary viewport window: {ex.Message}");
            }
            _primaryWindow = null;
        }

        private void OnSessionRegistered(object? sender, CharacterSession session)
        {
            // /perf drives the viewport performance overlay (#30), a process-wide viewport setting.
            session.ActionService.PerformanceOverlayCommand = Gordian.App.Graphics.PerformanceOverlayModes.HandleCommand;
            // /coords drives the position overlay, also process-wide.
            session.ActionService.PositionOverlayCommand = Gordian.App.Graphics.PositionOverlay.HandleCommand;
            // /capture exists only in capture mode (--capture, docs/events/capture-mode.md).
            if (Gordian.App.Capture.CaptureDriver.Current is { } capture) session.ActionService.CaptureCommand = capture.HandleCommand;
            PostToUi(() =>
            {
                _primaryViewModel.AddSession(session);

                if (_primaryViewModel.AutoLaunchOnConnect && _primaryWindow == null)
                {
                    ShowPrimaryWindow();
                }
            });
        }

        private void OnSessionUnregistered(object? sender, CharacterSession session)
        {
            PostToUi(() =>
            {
                _primaryViewModel.RemoveSession(session);

                // If this session had a popped-out window, close it cleanly
                if (_secondaryWindows.TryRemove(session.SessionId, out var secondaryWindow))
                {
                    try
                    {
                        secondaryWindow.Close();
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Warn(LogCategories.ViewportManager, $"Failed to cleanly close secondary window for {session.CharacterName}: {ex.Message}");
                    }
                }

                // If the primary viewport window has no remaining connected character tabs, close it cleanly (not while a
                // Log Out is returning to the lobby in it)
                CloseIdlePrimaryWindow();
            });
        }

        private void OnTabPoppedOut(object? sender, ViewportCharacterTabViewModel tab)
        {
            PostToUi(() =>
            {
                if (_secondaryWindows.ContainsKey(tab.SessionId))
                {
                    // Already popped out; bring to focus
                    _secondaryWindows[tab.SessionId].Activate();
                    return;
                }

                var secondaryVm = new ViewportViewModel(enableAutoSave: false)
                {
                    IsPrimary = false,
                    SwitchTarget = _primaryViewModel,
                    SelectedBackend = _primaryViewModel.SelectedBackend,
                    SelectedDisplayMode = ViewportDisplayMode.Windowed,
                    SelectedTabStyle = _primaryViewModel.SelectedTabStyle
                };
                CopySwitcherSettings(secondaryVm);

                var secondaryTab = secondaryVm.AddSession(tab.Session);
                secondaryVm.ActiveTab = secondaryTab;

                var secondaryWindow = new ViewportWindow($"ViewportWindow_{tab.CharacterName}")
                {
                    Title = $"GordianXI - {tab.CharacterName} (Dedicated Viewport)",
                    DataContext = secondaryVm
                };

                secondaryWindow.Closed += (_, _) =>
                {
                    _secondaryWindows.TryRemove(tab.SessionId, out _);
                    tab.IsPoppedOut = false;
                    _primaryViewModel.RefreshPipThumbnails();
                };

                tab.IsPoppedOut = true;
                _secondaryWindows[tab.SessionId] = secondaryWindow;
                TrackFocus(secondaryWindow, secondaryVm);
                // The primary window moves on to a character that is not popped out, so one character is not drawn
                // and driven from two windows at once.
                _primaryViewModel.MoveOffPoppedOutTab();
                secondaryWindow.Show();
            });
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _sessionRegistry.SessionRegistered -= OnSessionRegistered;
            _sessionRegistry.SessionUnregistered -= OnSessionUnregistered;

            if (_primaryViewModel != null)
            {
                _primaryViewModel.TabPoppedOut -= OnTabPoppedOut;
                _primaryViewModel.ViewportWindowRequested -= OnViewportWindowRequested;
                _primaryViewModel.ViewportReopenRequested -= OnViewportReopenRequested;
                _primaryViewModel.PropertyChanged -= OnPrimaryViewModelPropertyChanged;
            }

            foreach (var kvp in _secondaryWindows)
            {
                try { kvp.Value.Close(); } catch { }
            }
            _secondaryWindows.Clear();

            try { _primaryWindow?.Close(); } catch { }
            _primaryWindow = null;
        }
    }
}

// src/Gordian.App/ViewportWindow.axaml.cs
using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Gordian.App.Graphics;
using Gordian.App.Services;
using Gordian.App.ViewModels;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;

namespace Gordian.App
{
    /// <summary>
    /// Dedicated 3D graphics rendering window for GordianXI character sessions.
    /// Supports BorderlessWindow, Windowed, and Fullscreen modes with auto-hiding tabs.
    /// </summary>
    public partial class ViewportWindow : Window
    {
        private readonly System.Collections.Generic.Dictionary<PhysicalKey, (InputState State, GordianKey Key)> _symbolShortcutKeys = new();
        private readonly string _windowKey;
        private ViewportViewModel? _viewModel;
        private VeldridViewportControl? _viewportControl;
        private DispatcherTimer? _telemetryTimer;
        private readonly Gordian.Engine.Input.MouseCameraDrag _cameraDrag = new();

        // When the window last came to the front (Environment.TickCount64): the press that did it is not a click on the world
        // (#1375), or picking another character's window would open its command menu each time. PROVISIONAL: not compared with retail.
        private long _activatedAt;
        private const long ActivatingPressMs = 200;
        private bool PressActivatedWindow => Environment.TickCount64 - _activatedAt < ActivatingPressMs;

        /// <summary>Whether a held mouse button is turning the active character's camera (the left one too in Compact 2, #1375).</summary>
        private bool IsCameraDragging => _cameraDrag.IsTurning(_viewModel?.ActiveTab?.Session?.Locomotion.LeftButtonTurnsCamera == true);

        /// <summary>The pointer moved: turns the camera by its travel while a held button does that.</summary>
        private void DragCamera(CharacterSession session, double x, double y)
        {
            var travel = _cameraDrag.Move(new System.Numerics.Vector2((float)x, (float)y), session.Locomotion.LeftButtonTurnsCamera);
            if (travel != System.Numerics.Vector2.Zero) session.InputState.AddMouseDelta(travel.X, travel.Y);
        }
        private readonly Popup? _pillPopup;
        private readonly Popup? _pipPopup;
        private readonly Popup? _freeCamPopup;
        private readonly Popup? _ribbonPopup;
        private readonly Popup? _railPopup;
        private readonly ComboBox? _displayModeCombo;
        private readonly DispatcherTimer _repositionTimer;
        private bool _isShown;
        private bool _ribbonRevealed;
        private bool _railRevealed;
        private readonly Border? _ribbonBorder;
        private readonly Border? _railBorder;
        private readonly DispatcherTimer? _autoHideTimer;

        /// <summary>How long a revealed ribbon or rail stays after the pointer leaves it (Settings → 3D Viewport, #321).</summary>
        private int AutoHideDelayMs => _viewModel?.SwitcherAutoHideDelayMs ?? ViewportSwitcherDock.DefaultAutoHideDelayMs;

        /// <summary>How close to its edge of the view (device-independent pixels) reveals the ribbon / rail (#321).</summary>
        private double EdgeRevealDip => _viewModel?.SwitcherRevealEdgeDip ?? ViewportSwitcherDock.DefaultRevealEdgeDip;

        // The last pointer position over the rendering surface (framebuffer pixels), from the raw Win32 mouse
        // messages; a raw button event carries no position of its own, but a move always precedes it.
        private Point? _lastRawMouse;

        // Mouse buttons (bit 0 left, 1 right, 2 middle) whose press an interactive ImGui overlay took (#380): their
        // release goes to ImGui too, and the game never saw the press.
        private int _imguiButtons;

        /// <summary>The ImGui input bridge while an interactive overlay is visible, else null: the game keeps all input.</summary>
        private ImGuiInputBridge? ImGuiBridge => ImGuiInputBridge.Accepting ? _viewportControl?.ImGuiInput : null;

        private static int ToImGuiButton(Avalonia.Input.MouseButton button) => button switch
        {
            Avalonia.Input.MouseButton.Left => 0,
            Avalonia.Input.MouseButton.Right => 1,
            Avalonia.Input.MouseButton.Middle => 2,
            _ => -1,
        };

        /// <summary>Feeds a press to ImGui; true when ImGui took it (the pointer is over one of its windows), so it is not game input.</summary>
        private bool ImGuiPress(Avalonia.Input.MouseButton button)
        {
            int index = ToImGuiButton(button);
            if (ImGuiBridge is not { } gui || index < 0) return false;
            gui.MouseButton(index, true);
            if (!gui.WantCaptureMouse) return false;
            _imguiButtons |= 1 << index;
            return true;
        }

        /// <summary>Feeds a release to ImGui; true when ImGui took the matching press, so the game never sees the release.</summary>
        private bool ImGuiRelease(Avalonia.Input.MouseButton button)
        {
            int index = ToImGuiButton(button);
            if (index < 0) return false;
            ImGuiBridge?.MouseButton(index, false);
            int bit = 1 << index;
            if ((_imguiButtons & bit) == 0) return false;
            _imguiButtons &= ~bit;
            return true;
        }

        /// <summary>Feeds the pointer position to ImGui; true while the pointer belongs to ImGui (over a window of its or dragging in one).</summary>
        private bool ImGuiMove(double x, double y)
        {
            if (ImGuiBridge is not { } gui) return false;
            gui.MouseMove((float)x, (float)y);
            return gui.WantCaptureMouse || _imguiButtons != 0;
        }

        /// <summary>Feeds the wheel to ImGui; true when ImGui took it.</summary>
        private bool ImGuiWheel(Vector delta)
        {
            if (ImGuiBridge is not { } gui) return false;
            gui.MouseWheel((float)delta.X, (float)delta.Y);
            return gui.WantCaptureMouse;
        }

        public ViewportWindow() : this("ViewportWindow")
        {
        }

        public ViewportWindow(string windowKey)
        {
            _windowKey = string.IsNullOrWhiteSpace(windowKey) ? "ViewportWindow" : windowKey;
            InitializeComponent();
            WindowPlacementManager.Default.TrackWindow(this, _windowKey);

            _viewportControl = this.FindControl<VeldridViewportControl>("ViewportControl");
            if (_viewportControl != null)
            {
                // Bypasses Avalonia's routed-event tree entirely for mouse buttons/move: see
                // Win32ChildWindowHelper for why the native rendering surface's own mouse messages
                // never reach the InputElement.PointerPressed/Moved handlers below. Wheel is
                // unaffected (Windows routes it by keyboard focus, not hit-test), so it's already
                // handled correctly by the ordinary routed PointerWheelChanged handler.
                _viewportControl.RawMouseButtonDown += OnRawMouseButtonDown;
                _viewportControl.RawMouseButtonUp += OnRawMouseButtonUp;
                _viewportControl.RawMouseMoved += OnRawMouseMoved;
                _viewportControl.RawMouseLeft += OnRawMouseLeft;
                _viewportControl.CursorRefreshRequested += UpdateViewportCursor;
                _viewportControl.PointerExited += OnViewportPointerExited;

                // The focused window's character is the one heard (Phase 5H).
                var viewport = _viewportControl;
                Activated += (_, _) =>
                {
                    _activatedAt = Environment.TickCount64;
                    Audio.GameAudioService.Instance.Claim(viewport);
                    viewport.ImGuiInput.Focus(true);
                };
                Deactivated += (_, _) =>
                {
                    // ImGui drops its focus and held buttons; the game's own press, if any, is released by the OS as before.
                    viewport.ImGuiInput.Focus(false);
                    foreach (var held in _symbolShortcutKeys.Values) held.State.SetKeyUp(held.Key);
                    _symbolShortcutKeys.Clear();
                    _imguiButtons = 0;
                };
            }

            var minimizeBtn = this.FindControl<Button>("MinimizeButton");
            if (minimizeBtn != null)
            {
                minimizeBtn.Click += (_, _) => WindowState = WindowState.Minimized;
            }

            var closeBtn = this.FindControl<Button>("CloseButton");
            if (closeBtn != null)
            {
                closeBtn.Click += (_, _) => Close();
            }

            DataContextChanged += OnDataContextChanged;

            // Overlays over the native 3D surface are popups (it cannot be drawn over in this window; see the .axaml).
            _pillPopup = this.FindControl<Popup>("FloatingPillPopup");
            _pipPopup = this.FindControl<Popup>("PipDeckPopup");
            _freeCamPopup = this.FindControl<Popup>("FreeCamPopup");
            _ribbonPopup = this.FindControl<Popup>("TopRibbonPopup");
            _railPopup = this.FindControl<Popup>("SideRailPopup");
            _displayModeCombo = this.FindControl<ComboBox>("DisplayModeCombo");
            Opened += (_, _) =>
            {
                _isShown = true;
                UpdateOverlayPopups();
                ApplyRenderMode();
            };
            PropertyChanged += (_, e) =>
            {
                if (e.Property == WindowStateProperty || e.Property == IsVisibleProperty)
                {
                    UpdateOverlayPopups();
                    ApplyRenderMode();
                }
                else if (e.Property == IsActiveProperty)
                {
                    // On Wayland an inactive focus target is paced by frame callbacks, not VSync (#694).
                    ApplyRenderMode();
                }
            };

            // The floating pill is minimal until the pointer is over it, then lists every character.
            if (this.FindControl<Panel>("PillRoot") is { } pillRoot)
            {
                var collapsed = this.FindControl<Border>("PillCollapsed");
                var expanded = this.FindControl<Border>("PillExpanded");
                bool pillPointerOver = false;
                bool backendOpen = false;
                pillRoot.PointerEntered += (_, _) =>
                {
                    pillPointerOver = true;
                    SetPillExpanded(collapsed, expanded, true);
                };
                // The backend drop-down is its own popup, so the pointer leaves the pill while it is open: stay expanded.
                pillRoot.PointerExited += (_, _) =>
                {
                    pillPointerOver = false;
                    if (!backendOpen) SetPillExpanded(collapsed, expanded, false);
                };
                if (this.FindControl<ComboBox>("PillBackendCombo") is { } backendCombo)
                {
                    backendCombo.DropDownOpened += (_, _) => backendOpen = true;
                    backendCombo.DropDownClosed += (_, _) =>
                    {
                        backendOpen = false;
                        if (!pillPointerOver) SetPillExpanded(collapsed, expanded, false);
                    };
                }
            }
            if (this.FindControl<Button>("PillMinimizeButton") is { } pillMinimize) pillMinimize.Click += (_, _) => WindowState = WindowState.Minimized;
            if (this.FindControl<Button>("PillCloseButton") is { } pillClose) pillClose.Click += (_, _) => Close();

            // The auto-hiding ribbon and rail stay while the pointer is over them (or a drop-down of theirs is open) and
            // hide a moment after it leaves them.
            _ribbonBorder = this.FindControl<Border>("TopRibbonBorder");
            _railBorder = this.FindControl<Border>("SideRailBorder");
            foreach (var bar in new[] { _ribbonBorder, _railBorder })
            {
                if (bar == null) continue;
                bar.PointerEntered += (_, _) => _autoHideTimer?.Stop();
                bar.PointerExited += (_, _) => ScheduleAutoHide();
            }
            _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ViewportSwitcherDock.DefaultAutoHideDelayMs) };
            if (_displayModeCombo != null) _displayModeCombo.DropDownClosed += (_, _) => ScheduleAutoHide();
            _autoHideTimer.Tick += (_, _) =>
            {
                _autoHideTimer.Stop();
                HideBarsThePointerLeft();
            };

            // Popups follow the window when it moves; the PiP deck was left behind on the old monitor in game, so once a
            // move settles every open popup is placed again from scratch.
            _repositionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _repositionTimer.Tick += (_, _) =>
            {
                _repositionTimer.Stop();
                ReopenOverlayPopups();
            };
            // The PiP deck and free camera banner anchor at a point inside the 3D view (see PlaceBottomPopups).
            if (this.FindControl<Border>("ViewportHost") is { } host)
            {
                host.SizeChanged += (_, e) =>
                {
                    PlaceBottomPopups(e.NewSize);
                    PlaceSwitcherBars(e.NewSize);
                    _repositionTimer.Stop();
                    _repositionTimer.Start();
                };
            }
            PositionChanged += (_, _) =>
            {
                _repositionTimer.Stop();
                _repositionTimer.Start();
            };
            ScalingChanged += (_, _) =>
            {
                _repositionTimer.Stop();
                _repositionTimer.Start();
            };

            // Gameplay keyboard/mouse-button input is captured here (the window that actually
            // renders and receives focus during play), not on MainWindow, which never has focus
            // while this window is active and would otherwise miss every key/click.
            AddHandler(InputElement.KeyDownEvent, OnGameKeyDown, RoutingStrategies.Tunnel);
            AddHandler(InputElement.KeyUpEvent, OnGameKeyUp, RoutingStrategies.Tunnel);
            AddHandler(InputElement.TextInputEvent, OnGameTextInput, RoutingStrategies.Tunnel);

            // Pointer press/release/move/wheel are observed on the Bubble phase, after
            // VeldridViewportControl's own handling has already run (on the platforms where it
            // actually fires - see below), so we never pre-empt or race the viewport's own camera
            // input handling. handledEventsToo is required because the control marks these Handled.
            //
            // On Windows the viewport renders into a real native Win32 child window (see
            // Win32ChildWindowHelper), which now claims its own mouse messages, so over the viewport
            // only the Raw* handlers above fire; these routed handlers see the wheel (routed by focus)
            // and, on platforms where NativeControlHost is Avalonia-composited, the pointer too.
            AddHandler(InputElement.PointerPressedEvent, OnGamePointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(InputElement.PointerReleasedEvent, OnGamePointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(InputElement.PointerMovedEvent, OnGamePointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            AddHandler(InputElement.PointerWheelChangedEvent, OnGamePointerWheelChanged, RoutingStrategies.Bubble, handledEventsToo: true);

            // Start live telemetry syncing between ViewportControl and ViewModel
            _telemetryTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            _telemetryTimer.Tick += OnTelemetryTick;
            _telemetryTimer.Start();
        }

        private void OnDataContextChanged(object? sender, EventArgs e)
        {
            if (_viewModel != null)
            {
                _viewModel.DisplayModeChanged -= OnDisplayModeChanged;
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel.WindowActivationRequested -= OnWindowActivationRequested;
            }

            _viewModel = DataContext as ViewportViewModel;
            // Only the main viewport window draws at the render scale from Settings (#410).
            if (_viewportControl != null) _viewportControl.IsMainViewport = _viewModel?.IsPrimary ?? true;

            if (_viewModel != null)
            {
                _viewModel.DisplayModeChanged += OnDisplayModeChanged;
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
                _viewModel.WindowActivationRequested += OnWindowActivationRequested;
                ApplyDisplayMode(_viewModel.SelectedDisplayMode);
                SyncActiveSessionToViewport();
            }
            ApplySwitcherDockEdges();
            UpdateOverlayPopups();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ViewportViewModel.ActiveTab) or nameof(ViewportViewModel.Lobby) or nameof(ViewportViewModel.IsReturningToLobby))
            {
                SyncActiveSessionToViewport();
            }
            if (e.PropertyName is nameof(ViewportViewModel.ShowFloatingPill) or nameof(ViewportViewModel.ShowPipDeck)
                or nameof(ViewportViewModel.ShowTopRibbon) or nameof(ViewportViewModel.ShowSideRail)
                or nameof(ViewportViewModel.IsFreeCamActive) or nameof(ViewportViewModel.Lobby) or nameof(ViewportViewModel.IsReturningToLobby))
            {
                UpdateOverlayPopups();
            }
            if (e.PropertyName is nameof(ViewportViewModel.SideRailEdge) or nameof(ViewportViewModel.TopRibbonEdge))
            {
                ApplySwitcherDockEdges();
            }
        }

        /// <summary>
        /// Docks the ribbon on the top or bottom edge of the view and the rail on its left or right edge (#321): the
        /// popup's anchor and gravity, and the border line on the side that faces the view. An open bar is placed again.
        /// </summary>
        private void ApplySwitcherDockEdges()
        {
            bool bottom = _viewModel?.TopRibbonEdge == TopRibbonEdge.Bottom;
            bool right = _viewModel?.SideRailEdge == SideRailEdge.Right;
            if (_ribbonPopup != null)
            {
                _ribbonPopup.PlacementAnchor = bottom ? PopupAnchor.BottomLeft : PopupAnchor.TopLeft;
                _ribbonPopup.PlacementGravity = bottom ? PopupGravity.TopRight : PopupGravity.BottomRight;
            }
            if (_ribbonBorder != null) _ribbonBorder.BorderThickness = bottom ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 0, 1);
            if (_railPopup != null)
            {
                _railPopup.PlacementAnchor = right ? PopupAnchor.TopRight : PopupAnchor.TopLeft;
                _railPopup.PlacementGravity = right ? PopupGravity.BottomLeft : PopupGravity.BottomRight;
            }
            if (_railBorder != null) _railBorder.BorderThickness = right ? new Thickness(1, 0, 0, 0) : new Thickness(0, 0, 1, 0);
            if (this.FindControl<Border>("ViewportHost") is { } host) PlaceSwitcherBars(host.Bounds.Size);
            foreach (var popup in new[] { _ribbonPopup, _railPopup })
            {
                if (popup is not { IsOpen: true }) continue;
                SetPopupOpen(popup, false);
                SetPopupOpen(popup, true);
            }
        }

        private bool _isFocusTarget = true;

        /// <summary>
        /// Whether this window is the viewport focus target (#301): the focused viewport window, or the one focused last
        /// while no viewport window has the focus. Set by <see cref="Services.ViewportWindowManager"/> from its
        /// <see cref="Services.WindowFocusTracker"/>; the target draws every frame, the other windows at the background rate.
        /// </summary>
        public void SetFocusTarget(bool isFocusTarget)
        {
            if (_isFocusTarget == isFocusTarget) return;
            _isFocusTarget = isFocusTarget;
            ApplyRenderMode();
        }

        /// <summary>
        /// The viewport draws every frame, at the background rate, or not at all (minimised or hidden), #301. Wayland
        /// reports no minimised state; there the viewport's frame callbacks catch it (#694; see
        /// <see cref="ViewportRenderPolicy.Resolve"/>).
        /// </summary>
        private void ApplyRenderMode()
        {
            if (_viewportControl == null) return;
            _viewportControl.RenderMode = ViewportRenderPolicy.Resolve(
                minimized: WindowState == WindowState.Minimized,
                shown: _isShown && IsVisible,
                isFocusTarget: _isFocusTarget,
                isActive: IsActive,
                onWayland: Graphics.AvaloniaWaylandHandles.IsWayland(this));
        }

        /// <summary>
        /// A switcher chose this window's character (a click, or Ctrl+Tab from another window): take the focus, so the
        /// gamepad and keyboard follow at once. The switchers are popups that never activate the window themselves.
        /// </summary>
        private void OnWindowActivationRequested(object? sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>
        /// Opens or closes the popups drawn over the native 3D surface: the floating pill, PiP deck and free camera banner
        /// while their view model flag is set, the ribbon and rail while also revealed by the pointer; all closed while the
        /// window is hidden or minimised (a popup is its own window and would otherwise be left floating).
        /// </summary>
        private void UpdateOverlayPopups()
        {
            bool onScreen = _isShown && IsVisible && WindowState != WindowState.Minimized;
            bool showsWorld = _viewModel is { IsLobbyOpen: false, IsReturningToLobby: false } && _viewModel.ActiveTab != null;
            SetPopupOpen(_pillPopup, onScreen && _viewModel?.ShowFloatingPill == true);
            SetPopupOpen(_pipPopup, onScreen && _viewModel?.ShowPipDeck == true);
            SetPopupOpen(_freeCamPopup, onScreen && showsWorld && _viewModel?.IsFreeCamActive == true);
            SetPopupOpen(_ribbonPopup, onScreen && _ribbonRevealed && _viewModel?.ShowTopRibbon == true);
            SetPopupOpen(_railPopup, onScreen && _railRevealed && _viewModel?.ShowSideRail == true);
        }

        /// <summary>Closes and reopens every open popup so it is placed again against the window where it now is.</summary>
        private void ReopenOverlayPopups()
        {
            foreach (var popup in new[] { _pillPopup, _pipPopup, _freeCamPopup, _ribbonPopup, _railPopup })
            {
                if (popup is not { IsOpen: true }) continue;
                SetPopupOpen(popup, false);
                SetPopupOpen(popup, true);
            }
        }

        /// <summary>
        /// The pointer over the 3D surface itself (surface pixels): at the ribbon's edge (top, or bottom, #321) it reveals
        /// the ribbon, at the rail's edge (left, or right) the rail; elsewhere on the surface a revealed bar is hidden after <see cref="AutoHideDelayMs"/> unless the
        /// pointer is back over it by then.
        /// </summary>
        private void UpdateEdgeReveal(Point surfacePoint)
        {
            if (_viewModel == null || IsCameraDragging) return;
            double scale = RenderScaling;
            double edge = EdgeRevealDip * scale;
            var surface = _viewportControl?.Bounds.Size ?? default;
            bool revealRibbon = _viewModel.ShowTopRibbon
                && ViewportSwitcherDock.RevealsRibbon(_viewModel.TopRibbonEdge, surfacePoint.Y, surface.Height * scale, edge);
            bool revealRail = _viewModel.ShowSideRail
                && ViewportSwitcherDock.RevealsRail(_viewModel.SideRailEdge, surfacePoint.X, surface.Width * scale, edge);
            if (revealRibbon || revealRail)
            {
                _autoHideTimer?.Stop();
                if ((revealRibbon && !_ribbonRevealed) || (revealRail && !_railRevealed))
                {
                    _ribbonRevealed |= revealRibbon;
                    _railRevealed |= revealRail;
                    UpdateOverlayPopups();
                }
                return;
            }
            if (_ribbonRevealed || _railRevealed) ScheduleAutoHide();
        }

        /// <summary>Margin (device-independent pixels) between the PiP deck and the bottom-right corner of the view.</summary>
        private const double PipMargin = 12.0;

        /// <summary>Gap (device-independent pixels) between the free camera banner and the bottom of the view.</summary>
        private const double FreeCamBannerMargin = 24.0;

        /// <summary>
        /// Anchors the PiP deck and the free camera banner at points inside the view (<see cref="Popup.PlacementRect"/>),
        /// not on its bottom / right edge. The positioner keeps a popup on the screen that holds its anchor point, and the
        /// view's bottom-right corner of a window filling its monitor (borderless) is the first pixel of the monitor to
        /// its right or below: the PiP deck was slid onto that monitor, whatever the window did after (round 3).
        /// </summary>
        private void PlaceBottomPopups(Size viewSize)
        {
            double width = Math.Max(1.0, viewSize.Width);
            double height = Math.Max(1.0, viewSize.Height);
            if (_pipPopup != null)
            {
                _pipPopup.PlacementRect = new Rect(0, 0, Math.Max(1.0, width - PipMargin), Math.Max(1.0, height - PipMargin));
            }
            if (_freeCamPopup != null)
            {
                _freeCamPopup.PlacementRect = new Rect(0, 0, width, Math.Max(1.0, height - FreeCamBannerMargin));
            }
        }

        /// <summary>
        /// Anchors a bar docked on the bottom or right edge (#321) one device pixel inside the view, as the PiP deck is
        /// (see <see cref="PlaceBottomPopups"/>): the view's bottom / right edge of a window filling its monitor is the
        /// first pixel of the next monitor, and the positioner would keep the bar on that one. A bar on the top or left
        /// edge anchors at the view's top-left corner, as before.
        /// </summary>
        private void PlaceSwitcherBars(Size viewSize)
        {
            double width = Math.Max(1.0, viewSize.Width);
            double height = Math.Max(1.0, viewSize.Height);
            double inset = 1.0 / Math.Max(1.0, RenderScaling);
            if (_ribbonPopup != null)
            {
                _ribbonPopup.PlacementRect = _viewModel?.TopRibbonEdge == TopRibbonEdge.Bottom
                    ? new Rect(0, 0, width, Math.Max(1.0, height - inset))
                    : null;
            }
            if (_railPopup != null)
            {
                _railPopup.PlacementRect = _viewModel?.SideRailEdge == SideRailEdge.Right
                    ? new Rect(0, 0, Math.Max(1.0, width - inset), height)
                    : null;
            }
        }

        /// <summary>Starts (or restarts) the delay after which a revealed bar the pointer has left is hidden.</summary>
        private void ScheduleAutoHide()
        {
            if (_autoHideTimer == null) return;
            _autoHideTimer.Stop();
            _autoHideTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, AutoHideDelayMs));
            _autoHideTimer.Start();
        }

        /// <summary>Hides the ribbon and rail unless the pointer is over them or one of their drop-downs is open.</summary>
        private void HideBarsThePointerLeft()
        {
            bool keepRibbon = _ribbonBorder?.IsPointerOver == true || _displayModeCombo?.IsDropDownOpen == true;
            bool keepRail = _railBorder?.IsPointerOver == true;
            bool changed = false;
            if (_ribbonRevealed && !keepRibbon) { _ribbonRevealed = false; changed = true; }
            if (_railRevealed && !keepRail) { _railRevealed = false; changed = true; }
            if (changed) UpdateOverlayPopups();
        }

        /// <summary>
        /// True when a routed pointer event came from one of this window's popups (pill, ribbon, rail, PiP deck,
        /// banner). Popup content routes its events up through the Popup into this window, so without this check a
        /// move over the ribbon read as a move over the 3D surface (hiding the ribbon at once) and a switcher click
        /// reached the character as a game mouse press.
        /// </summary>
        private bool IsFromOverlay(RoutedEventArgs e) =>
            e.Source is Visual source && TopLevel.GetTopLevel(source) is { } root && !ReferenceEquals(root, this);

        private static void SetPillExpanded(Border? collapsed, Border? expanded, bool expand)
        {
            if (collapsed != null) collapsed.IsVisible = !expand;
            if (expanded != null) expanded.IsVisible = expand;
        }

        private static void SetPopupOpen(Popup? popup, bool open)
        {
            if (popup == null || popup.IsOpen == open) return;
            try
            {
                popup.IsOpen = open;
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Viewport, $"Could not {(open ? "open" : "close")} the {popup.Name} overlay: {ex.Message}");
            }
        }

        private void SyncActiveSessionToViewport()
        {
            var viewportControl = this.FindControl<VeldridViewportControl>("ViewportControl");
            if (viewportControl != null)
            {
                viewportControl.ResourceManager = AppResourceManager.Instance;
                viewportControl.ActiveSession = _viewModel?.ActiveTab?.Session;
                viewportControl.Lobby = _viewModel?.ShownLobby;
                viewportControl.HoldBlack = _viewModel?.IsReturningToLobby == true;
            }
        }

        /// <summary>The character lobby on show in this window, if any (it takes the keyboard and mouse).</summary>
        private Gordian.Engine.Ui.Lobby.LobbyController? ActiveLobby => _viewModel?.ShownLobby;

        /// <summary>
        /// The lobby's keys: the arrows and numeric keypad 8/2/4/6 move the cursor, Enter / keypad 5 confirm, Escape
        /// cancels, Backspace deletes a letter of a name being typed. Every key is the lobby's while it is open.
        /// </summary>
        private static void HandleLobbyKey(Gordian.Engine.Ui.Lobby.LobbyController lobby, KeyEventArgs e)
        {
            Gordian.Engine.Ui.Lobby.LobbyInput? input = e.Key switch
            {
                Key.Up or Key.NumPad8 => Gordian.Engine.Ui.Lobby.LobbyInput.Up,
                Key.Down or Key.NumPad2 => Gordian.Engine.Ui.Lobby.LobbyInput.Down,
                Key.Left or Key.NumPad4 => Gordian.Engine.Ui.Lobby.LobbyInput.Left,
                Key.Right or Key.NumPad6 => Gordian.Engine.Ui.Lobby.LobbyInput.Right,
                Key.Enter or Key.NumPad5 => Gordian.Engine.Ui.Lobby.LobbyInput.Confirm,
                Key.Escape => Gordian.Engine.Ui.Lobby.LobbyInput.Cancel,
                Key.Back => Gordian.Engine.Ui.Lobby.LobbyInput.Backspace,
                _ => null,
            };
            // Letter keys stay unhandled so their text input follows (the name step types it, OnGameTextInput); Avalonia
            // drops the WM_CHAR text input after a handled key press on Windows.
            if (input is not { } action) return;
            lobby.HandleInput(action);
            e.Handled = true;
        }

        /// <summary>The mouse over the lobby: hovering a button moves the cursor there, a left press activates it, a right press cancels.</summary>
        private void LobbyPointer(Gordian.Engine.Ui.Lobby.LobbyController lobby, Point point, Avalonia.Input.MouseButton? pressed)
        {
            if (_viewportControl == null) return;
            var (width, height) = _viewportControl.SurfaceSize;
            if (pressed == Avalonia.Input.MouseButton.Right)
            {
                lobby.HandleInput(Gordian.Engine.Ui.Lobby.LobbyInput.Cancel);
                return;
            }
            if (StockUiLobby.HitTest(lobby, width, height, (float)point.X, (float)point.Y) is not { } hit) return;
            if (pressed == Avalonia.Input.MouseButton.Left)
            {
                // A click on the Config window's volume slider sets it to that place (#554).
                if (StockUiLobby.SliderFractionAt(lobby, hit.Menu, hit.ButtonId, (float)point.X) is { } fraction) lobby.SetSlider(hit.Menu, hit.ButtonId, fraction);
                else lobby.Activate(hit.Menu, hit.ButtonId);
            }
            else if (pressed == null) lobby.PointAt(hit.Menu, hit.ButtonId);
        }

        private void OnDisplayModeChanged(object? sender, ViewportDisplayMode mode)
        {
            Dispatcher.UIThread.Post(() => ApplyDisplayMode(mode));
        }

        /// <summary>
        /// Applies the requested display mode (Borderless, Windowed, Fullscreen).
        /// </summary>
        public void ApplyDisplayMode(ViewportDisplayMode mode)
        {
            switch (mode)
            {
                case ViewportDisplayMode.BorderlessWindow:
                    WindowDecorations = Avalonia.Controls.WindowDecorations.None;
                    // A Wayland client cannot place itself, so Position is ignored there (#687), and a maximised
                    // window stops at the desktop's panels. Wayland fullscreen is already borderless (the compositor
                    // composites it; there is no exclusive mode), so borderless is fullscreen there and covers them.
                    if (Graphics.AvaloniaWaylandHandles.IsWayland(this))
                    {
                        WindowState = WindowState.FullScreen;
                        break;
                    }
                    WindowState = WindowState.Normal;
                    var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
                    if (screen != null)
                    {
                        var area = screen.WorkingArea;
                        Position = new PixelPoint(area.X, area.Y);
                        Width = area.Width / (screen.Scaling > 0 ? screen.Scaling : 1.0);
                        Height = area.Height / (screen.Scaling > 0 ? screen.Scaling : 1.0);
                    }
                    break;

                case ViewportDisplayMode.Fullscreen:
                    WindowDecorations = Avalonia.Controls.WindowDecorations.None;
                    WindowState = WindowState.FullScreen;
                    break;

                case ViewportDisplayMode.Windowed:
                default:
                    WindowDecorations = Avalonia.Controls.WindowDecorations.Full;
                    WindowState = WindowState.Normal;
                    var placement = WindowPlacementManager.Default.GetPlacement(_windowKey);
                    if (placement != null && placement.Width > 0 && placement.Height > 0)
                    {
                        Width = placement.Width;
                        Height = placement.Height;
                        Position = new PixelPoint(placement.X, placement.Y);
                    }
                    else
                    {
                        Width = 1280;
                        Height = 720;
                    }
                    break;
            }
        }

        /// <summary>
        /// The window's own shortcuts (see <see cref="ViewportShortcuts"/>): character switching, display mode, and the
        /// fog / post-process / ocean / weather / time-of-day debug toggles. They never reach the character's input.
        /// </summary>
        private void ApplyShortcut(ViewportShortcut shortcut)
        {
            switch (shortcut)
            {
                case ViewportShortcut.NextCharacter:
                case ViewportShortcut.PreviousCharacter:
                    if (_viewModel == null) return;
                    var before = _viewModel.ActiveTab;
                    var chosen = shortcut == ViewportShortcut.NextCharacter ? _viewModel.CycleNextCharacter() : _viewModel.CyclePreviousCharacter();
                    GordianLog.Info(LogCategories.Viewport, $"{(shortcut == ViewportShortcut.NextCharacter ? "Ctrl+Tab" : "Ctrl+Shift+Tab")}: " +
                        $"{before?.CharacterName ?? "none"} -> {chosen?.CharacterName ?? "none"}{(chosen?.IsPoppedOut == true ? " (its own window)" : string.Empty)}");
                    break;
                case ViewportShortcut.ToggleFullscreen:
                    if (_viewModel == null) return;
                    _viewModel.SelectedDisplayMode = _viewModel.SelectedDisplayMode == ViewportDisplayMode.Fullscreen
                        ? ViewportDisplayMode.BorderlessWindow
                        : ViewportDisplayMode.Fullscreen;
                    break;
                case ViewportShortcut.ToggleFog: _viewportControl?.ToggleFog(); break;
                case ViewportShortcut.TogglePostProcess: _viewportControl?.TogglePostProcess(); break;
                case ViewportShortcut.ToggleOceanWater: _viewportControl?.ToggleOceanWater(); break;
                case ViewportShortcut.ToggleZoneBackFaceCulling: _viewportControl?.ToggleZoneBackFaceCulling(); break;
                case ViewportShortcut.CycleWeather: _viewportControl?.CycleWeather(); break;
                case ViewportShortcut.CycleTimeOfDay: _viewportControl?.CycleTimeOfDay(); break;
                case ViewportShortcut.RestoreStockUi:
                    // The way back from /stockui hide chat (#29): every hide of the shown character's stock UI is dropped.
                    if (_viewModel?.ActiveTab?.Session is { } restored)
                    {
                        restored.ActionService.UiVisibility.ReleaseAll();
                        restored.ActionService.Menus.PostNotice("Stock UI restored (Ctrl+Shift+F12).");
                        GordianLog.Info(LogCategories.Viewport, $"Ctrl+Shift+F12: stock UI restored for {restored.CharacterName}.");
                    }
                    break;
                case ViewportShortcut.ToggleImGuiTestWindow:
                    GordianLog.Info(LogCategories.Viewport, ImGuiInputTestWindow.Instance.Toggle() ? "ImGui input test window shown." : "ImGui input test window hidden.");
                    break;
                case ViewportShortcut.TogglePositionOverlay:
                    GordianLog.Info(LogCategories.Viewport, Gordian.App.Graphics.PositionOverlay.HandleCommand(string.Empty));
                    break;
                case ViewportShortcut.CyclePerformanceOverlay:
                    ViewportRenderSettings.PerformanceOverlay = PerformanceOverlayModes.Next(ViewportRenderSettings.PerformanceOverlay);
                    break;
            }
        }

        private void OnGameKeyDown(object? sender, KeyEventArgs e)
        {
            // Window-level shortcuts are taken here, on the tunnelling pass, before a focused control (or Avalonia's
            // Tab navigation) can take the key, and are not fed into the character's InputState.
            var shortcut = ViewportShortcuts.Classify(e.Key, e.KeyModifiers, _viewModel?.ActiveTab?.Session?.Locomotion.Profile);
            if (shortcut != ViewportShortcut.None)
            {
                ApplyShortcut(shortcut);
                e.Handled = true;
                return;
            }

            // An interactive ImGui overlay (#380) sees every key (it tracks the modifiers); it keeps the key from the
            // game only while one of its items is active (a text field, a drag). Character keys are left unhandled so
            // the platform's text input for them follows (OnGameTextInput).
            if (ImGuiBridge is { } gui)
            {
                gui.Key(ImGuiKeyMap.FromAvalonia(e.Key), true);
                if (gui.WantCaptureKeyboard && !IsModifierKey(e.Key))
                {
                    bool character = StockUiChatInput.IsTypedSymbol(e.KeySymbol) && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == 0;
                    if (!character) e.Handled = true;
                    return;
                }
            }

            if (ActiveLobby is { } lobby)
            {
                HandleLobbyKey(lobby, e);
                return;
            }

            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            var gKey = AvaloniaInputMapper.ToGordianKey(e.Key);
            var mods = AvaloniaInputMapper.ToInputModifiers(e.KeyModifiers);

            // Assignment owns the press before any chat shortcut or Full type-to-chat interpretation.
            // IsCapturingKeyboard also covers the assigned key's repeats until every key is released.
            if (session.ActionService.Menus.IsCapturingKeyboard)
            {
                session.InputState.SetModifiers(mods);
                session.InputState.SetKeyDown(AvaloniaInputMapper.ToGordianKey(e.Key, e.PhysicalKey));
                e.Handled = true;
                return;
            }

            // The stock chat input line owns the keyboard while it is open (the character does not move while you
            // type); Space or the chat key opens it from gameplay (Enter is Confirm, #673). Characters arrive as text
            // input (OnGameTextInput); Avalonia drops the WM_CHAR text input that follows a handled key press on
            // Windows, so character keys are not handled here.
            var chat = session.Chat;
            bool typed = AvaloniaInputMapper.IsTextInputKey(e.Key, e.KeySymbol, e.KeyModifiers);
            // A hidden stock chat (#29, /stockui) takes no keys: they go to the game (or whatever replaces the chat).
            bool chatHidden = session.ActionService.UiVisibility.IsHidden(StockUiElement.Chat);
            if (chatHidden && chat.Input.IsOpen) chat.Input.Cancel();
            // A macro title, line or book name, an equipment set's Change Name or a Price Set (#339, #384, #400, #90) being typed
            // owns the keyboard as the chat line does: one shared field. Price Set's field passes the game's keys on (#944): the
            // arrow keys go to the game input, where they step the price (HandleKey returns false for them and they go on
            // below), and "/" opens the chat line, which then owns the keyboard (Escape closes the line first, then Price Set). Only
            // such a field gives way to an open chat line; any other field keeps the keyboard.
            var macroField = session.ActionService.Menus.MacroField;
            if (macroField.OwnsKeyboard(chat.Input.IsOpen))
            {
                if (typed)
                {
                    // The character's text input follows into the line just opened (OnGameTextInput).
                    if (!chatHidden && macroField.OpensChatWith(e.KeySymbol)) chat.Input.Open();
                    return;
                }
                bool fieldKey = true;
                if (gKey == GordianKey.V && mods == InputModifiers.Control) _ = PasteIntoFieldAsync(macroField);
                else fieldKey = macroField.HandleKey(gKey, mods);
                if (fieldKey)
                {
                    e.Handled = true;
                    return;
                }
            }
            if (chat.Input.IsOpen)
            {
                // Chat owns Tab for auto-translate; gameplay target bindings apply only outside chat.
                // A character key is left unhandled so the platform's text input for it follows (OnGameTextInput):
                // that text carries Shift, Caps Lock and the keyboard layout, which the key symbol does not (it
                // reports letters in upper case). Handling the key press would make Avalonia drop that text.
                if (typed) return;
                if (gKey == GordianKey.V && mods == InputModifiers.Control) _ = PasteIntoChatAsync(chat.Input);
                else chat.Input.HandleKey(gKey, mods);
                e.Handled = true;
                return;
            }
            gKey = AvaloniaInputMapper.ToGordianKey(e.Key, e.PhysicalKey);
            // Shared layout edits block held gameplay keys until KeyUp. Native repeat must not
            // reinterpret them as either a chat shortcut or Full typing before InputState sees them.
            if (session.InputState.IsKeyBlockedUntilRelease(gKey))
            {
                e.Handled = true;
                return;
            }
            // Space opens the input line over a target, a menu (the engaged command menu included), an event or a
            // selected log, as retail does (#780). No chat key opens it while an event's message mode hides the log it is
            // drawn on (Space is then Confirm). Enter is never a chat key (#673).
            if (gKey != GordianKey.None && !chatHidden && !session.Events.HidesLog
                && chat.TryOpen(gKey, mods, session.Locomotion.Profile, e.KeySymbol))
            {
                e.Handled = true;
                return;
            }

            // Full-size typing starts the line before gameplay sees the key, but only platform TextInput inserts
            // the character, preserving the platform's layout, Shift and Caps Lock handling.
            if (!chatHidden && typed && chat.TryOpenForTyping(gKey, mods, session.Locomotion.Profile)) return;

            // Escape locks an unlocked stock UI (once no menu is open for it to cancel first).
            bool menusShown = !session.ActionService.UiVisibility.IsHidden(StockUiElement.Menus);
            if (e.Key == Key.Escape && !(menusShown && session.ActionService.Menus.IsOpen) && session.ActionService.UiDrag.Unlocked)
            {
                session.ActionService.UiLayout.SetUnlocked(false);
                e.Handled = true;
                return;
            }

            if (gKey is GordianKey.T or GordianKey.NumPadMultiply)
            {
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"KeyDown {e.Key} -> {gKey} reached the game input (modifiers {mods})");
            }

            // X11 German AltGr+] reports logical D9 with symbol "]" and no Ctrl/Alt modifiers.
            // Only documented bound display shortcuts use the symbol; chat/editor text has already returned above.
            // Remember the physical press so releasing AltGr first cannot leave a translated key held.
            if (mods == InputModifiers.None && e.PhysicalKey != PhysicalKey.None
                && session.Locomotion.Profile.KeyboardLayout is { Supported: true } keyboardLayout
                && !(session.Locomotion.Profile.TryGetAction(new InputChord(gKey, mods), out var logicalAction)
                    && keyboardLayout.Overrides.ContainsKey(logicalAction.ToString())))
            {
                var symbolKey = e.KeySymbol switch { "[" => GordianKey.OemOpenBracket, "]" => GordianKey.OemCloseBracket, _ => GordianKey.None };
                if (symbolKey != GordianKey.None
                    && session.Locomotion.Profile.TryGetAction(new InputChord(symbolKey), out var symbolAction)
                    && symbolAction is InputAction.Screenshot or InputAction.ToggleWindows)
                {
                    gKey = symbolKey;
                    _symbolShortcutKeys[e.PhysicalKey] = (session.InputState, gKey);
                }
            }
            if (gKey != GordianKey.None)
            {
                session.InputState.SetModifiers(mods);
                session.InputState.SetKeyDown(gKey);

                // Suppress default UI focus navigation for gameplay keys like Tab or arrows
                if (e.Key is Key.Tab or Key.Up or Key.Down or Key.Left or Key.Right)
                {
                    e.Handled = true;
                }
            }
        }

        /// <summary>Typed text for the stock chat input line (shifted and layout-specific characters included).</summary>
        private void OnGameTextInput(object? sender, TextInputEventArgs e)
        {
            if (ImGuiBridge is { WantTextInput: true } gui)
            {
                gui.Text(e.Text ?? string.Empty);
                e.Handled = true;
                return;
            }
            if (ActiveLobby is { } lobby)
            {
                if (!string.IsNullOrEmpty(e.Text)) lobby.HandleText(e.Text);
                e.Handled = true;
                return;
            }
            var textSession = _viewModel?.ActiveTab?.Session;
            // A chat line opened over a field that passes the game's keys (Price Set, #944) takes the text before that field.
            if (textSession?.ActionService.Menus.MacroField is { } field && field.OwnsKeyboard(textSession.Chat.Input.IsOpen))
            {
                if (!string.IsNullOrEmpty(e.Text)) field.InsertText(e.Text);
                e.Handled = true;
                return;
            }
            var input = textSession?.Chat.Input;
            if (input == null || !input.IsOpen || string.IsNullOrEmpty(e.Text)) return;
            if (textSession!.ActionService.UiVisibility.IsHidden(StockUiElement.Chat)) return;
            input.InsertText(e.Text);
            e.Handled = true;
        }

        private async System.Threading.Tasks.Task PasteIntoFieldAsync(StockUiTextField field)
        {
            var clipboard = Clipboard;
            if (clipboard == null) return;
            string? text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text)) field.InsertText(text.Replace("\r", string.Empty).Replace('\n', ' '));
        }

        private async System.Threading.Tasks.Task PasteIntoChatAsync(StockUiChatInput input)
        {
            var clipboard = Clipboard;
            if (clipboard == null) return;
            string? text = await clipboard.TryGetTextAsync();
            if (!string.IsNullOrEmpty(text)) input.InsertText(text.Replace("\r", string.Empty).Replace('\n', ' '));
        }

        private static bool IsModifierKey(Key key) => key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

        private void OnGameKeyUp(object? sender, KeyEventArgs e)
        {
            // ImGui sees every release (it ignores keys it never saw go down); the game gets it too, so a key held
            // before an ImGui text field took the keyboard is not left down.
            ImGuiBridge?.Key(ImGuiKeyMap.FromAvalonia(e.Key), false);
            if (_symbolShortcutKeys.Remove(e.PhysicalKey, out var translated)) translated.State.SetKeyUp(translated.Key);
            if (ActiveLobby != null) return;
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            var gKey = AvaloniaInputMapper.ToGordianKey(e.Key, e.PhysicalKey);
            var mods = AvaloniaInputMapper.ToInputModifiers(e.KeyModifiers);

            if (gKey != GordianKey.None)
            {
                session.InputState.SetModifiers(mods);
                session.InputState.SetKeyUp(gKey);
            }
        }

        private void OnGamePointerPressed(object? sender, PointerPressedEventArgs e)
        {
            if (IsFromOverlay(e)) return; // a switcher or the PiP deck, not the 3D view
            if (ImGuiBridge != null)
            {
                if (TryGetViewportPoint(e, out var imguiPoint)) ImGuiMove(imguiPoint.X, imguiPoint.Y);
                var pressed = e.Properties.IsLeftButtonPressed ? Avalonia.Input.MouseButton.Left
                    : e.Properties.IsRightButtonPressed ? Avalonia.Input.MouseButton.Right
                    : e.Properties.IsMiddleButtonPressed ? Avalonia.Input.MouseButton.Middle : Avalonia.Input.MouseButton.None;
                if (ImGuiPress(pressed)) return;
            }
            if (ActiveLobby is { } lobby)
            {
                if (TryGetViewportPoint(e, out var lobbyPoint))
                {
                    LobbyPointer(lobby, lobbyPoint, e.Properties.IsRightButtonPressed ? Avalonia.Input.MouseButton.Right
                        : e.Properties.IsLeftButtonPressed ? Avalonia.Input.MouseButton.Left : null);
                }
                return;
            }
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            // Use e.Properties directly rather than GetCurrentPoint(this): the latter needs a
            // coordinate transform from wherever the pointer actually is (including from inside
            // the native-embedded viewport surface) into this Window's space, which is exactly
            // the kind of cross-boundary transform NativeControlHost content cannot reliably
            // provide. Properties only reports button state, so no transform is needed.
            var btn = AvaloniaInputMapper.ToMouseButton(e.Properties);

            // An unlocked stock UI takes a left press over one of its windows as the start of a drag, and an open
            // menu takes presses over it; neither is game input.
            if (TryGetViewportPoint(e, out var point) && TryStockUiPress("avalonia", session, btn, point)) return;
            session.InputState.SetMouseButtonDown(btn, click: !PressActivatedWindow);
            var pressedAt = e.GetPosition(this);
            _cameraDrag.Press(btn, new System.Numerics.Vector2((float)pressedAt.X, (float)pressedAt.Y));
        }

        private void OnGamePointerReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (IsFromOverlay(e)) return; // a switcher or the PiP deck, not the 3D view
            if (ImGuiRelease(e.InitialPressMouseButton)) return;
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            // InitialPressMouseButton identifies which button this release corresponds to; by
            // release time e.Properties would already show it as up. Also avoids GetCurrentPoint
            // (see OnGamePointerPressed).
            var btn = AvaloniaInputMapper.ToMouseButton(e.InitialPressMouseButton);
            if (TryGetViewportPoint(e, out var point) && TryStockUiRelease(session, btn, point))
            {
                return; // the release ends a stock UI press (window drag, menu click) that never reached the input bus
            }
            session.InputState.SetMouseButtonUp(btn);

            _cameraDrag.Release(btn);
        }

        private void OnGamePointerMoved(object? sender, PointerEventArgs e)
        {
            if (IsFromOverlay(e)) return; // a switcher or the PiP deck, not the 3D view
            if (TryGetViewportPoint(e, out var edgePoint))
            {
                UpdateEdgeReveal(edgePoint);
                if (ImGuiMove(edgePoint.X, edgePoint.Y))
                {
                    _viewModel?.ActiveTab?.Session?.ActionService.UiPointer.Leave();
                    UpdateViewportCursor();
                    return;
                }
            }
            if (ActiveLobby is { } lobby)
            {
                if (TryGetViewportPoint(e, out var lobbyPoint)) LobbyPointer(lobby, lobbyPoint, null);
                return;
            }
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;
            if (TryGetViewportPoint(e, out var point)) StockUiMove(session, point);
            UpdateViewportCursor();
            var currentPos = e.GetPosition(this);
            DragCamera(session, currentPos.X, currentPos.Y);
        }

        private void OnGamePointerWheelChanged(object? sender, PointerWheelEventArgs e)
        {
            if (IsFromOverlay(e)) return; // a switcher or the PiP deck, not the 3D view
            if (ImGuiWheel(e.Delta)) return;
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            // The wheel is routed by focus, not by position, so on Windows it arrives here with the viewport's
            // pointer known only from the raw moves.
            Point? point = _lastRawMouse;
            if (point == null && TryGetViewportPoint(e, out var routed)) point = routed;
            if (point is { } p && session.ActionService.Menus.OnMouseWheel((float)p.X, (float)p.Y, (float)e.Delta.Y)) return;
            session.InputState.AddMouseWheel((float)e.Delta.Y);
        }

        /// <summary>
        /// Offers a mouse press to the stock UI: the unlocked UI's drag (left button), then an open menu under the
        /// pointer. Returns true when the stock UI took it, so it is not game input.
        /// </summary>
        private bool TryStockUiPress(string path, CharacterSession session, Gordian.Engine.Input.MouseButton button, Point point)
        {
            float x = (float)point.X, y = (float)point.Y;
            if (button == Gordian.Engine.Input.MouseButton.Left)
            {
                var drag = session.ActionService.UiDrag;
                bool taken = drag.OnMouseDown(x, y);
                if (drag.Unlocked) LogUnlockedPress(path, drag, x, y);
                if (taken) return true;
            }
            // The selected status icons take the mouse first (#952): a left click on an icon confirms it, a right click ends
            // the selection; a left click off the icons goes on to the menus and the game.
            if (StatusSelectionHasKeys(session) && session.Chat.OnStatusMouseDown(button, x, y)) return true;
            if (session.ActionService.Menus.OnMouseDown(button, x, y)) return true;
            if (button == Gordian.Engine.Input.MouseButton.Left)
            {
                // A left click confirms the sub-target cursor and an NPC's waiting line, as Enter does (the maintainer's
                // round 1 note, 2026-10-12).
                var actions = session.ActionService;
                if (actions.SubTargeting != null)
                {
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        var result = await actions.ConfirmSubTargetAsync().ConfigureAwait(false);
                        if (result.Kind is Gordian.Engine.Actions.PlayerActionResultKind.Warning or Gordian.Engine.Actions.PlayerActionResultKind.Error)
                        {
                            actions.Menus.PostNotice(result.Message);
                        }
                    });
                    return true;
                }
                if (session.Events.IsWaitingForConfirm)
                {
                    session.Events.Confirm();
                    return true;
                }
            }
            return false;
        }

        /// <summary>Offers a mouse release to the stock UI; true when its press was the stock UI's.</summary>
        private static bool TryStockUiRelease(CharacterSession session, Gordian.Engine.Input.MouseButton button, Point point)
        {
            float x = (float)point.X, y = (float)point.Y;
            bool dragged = button == Gordian.Engine.Input.MouseButton.Left && session.ActionService.UiDrag.OnMouseUp(x, y);
            bool status = session.Chat.OnStatusMouseUp(button);
            bool menu = session.ActionService.Menus.OnMouseUp(button, x, y);
            return dragged || status || menu;
        }

        /// <summary>Whether the status icon selection has the keys, and so the mouse (#952).</summary>
        private static bool StatusSelectionHasKeys(CharacterSession session) =>
            session.Chat.StatusSelectionHasKeys(session.ActionService.Menus, session.ActionService.SubTargeting != null);

        /// <summary>The pointer moved over the viewport: the stock pointer, the unlocked UI's drag and menu hover follow it.</summary>
        private void StockUiMove(CharacterSession session, Point point)
        {
            float x = (float)point.X, y = (float)point.Y;
            session.ActionService.UiPointer.MoveTo(x, y, IsActive);
            session.ActionService.UiDrag.OnMouseMove(x, y);
            // Hovering a status icon moves the cursor to it, only while the icons are selected (#952).
            if (StatusSelectionHasKeys(session)) session.Chat.OnStatusMouseMove(x, y);
            session.ActionService.Menus.OnMouseMove(x, y);
        }

        private void OnViewportPointerExited(object? sender, PointerEventArgs e) => _viewModel?.ActiveTab?.Session?.ActionService.UiPointer.Leave();

        private void OnRawMouseLeft()
        {
            _lastRawMouse = null;
            ImGuiBridge?.MouseLeave();
            _viewModel?.ActiveTab?.Session?.ActionService.UiPointer.Leave();
        }

        /// <summary>
        /// The pointer's position in the rendering surface's pixels (the stock UI's screen space), for the Avalonia
        /// pointer events that do fire (platforms where the viewport is composited rather than a native child).
        /// </summary>
        /// <summary>
        /// Logs an unlocked-UI press: which pointer path delivered it, where, what it hit and the surface size, so a
        /// drag that does not start in-game can be traced (the viewport's mouse reaches us by different routes per
        /// platform and host window).
        /// </summary>
        private void LogUnlockedPress(string path, StockUiDragController drag, float x, float y)
        {
            var regions = drag.Regions;
            // A press on a resize handle (#621) is named as such: the handle sticks out of its window.
            string hit = drag.ResizingWindow is { } handle ? handle + " (resize handle)" : drag.HitTest(x, y) ?? "nothing";
            double scale = RenderScaling;
            var bounds = _viewportControl?.Bounds ?? default;
            GordianLog.Info(LogCategories.Ui, $"Stock UI unlocked press ({path}) at ({x:0}, {y:0}) hit {hit}; {regions.Count} regions; " +
                $"viewport {bounds.Width:0} x {bounds.Height:0} at scale {scale:0.##}");
        }

        private bool TryGetViewportPoint(PointerEventArgs e, out Point point)
        {
            if (_viewportControl == null)
            {
                point = default;
                return false;
            }
            var position = e.GetPosition(_viewportControl);
            double scale = RenderScaling;
            point = new Point(position.X * scale, position.Y * scale);
            return true;
        }

        private void OnRawMouseButtonDown(Avalonia.Input.MouseButton button)
        {
            if (ImGuiPress(button)) return;
            if (ActiveLobby is { } lobby)
            {
                if (_lastRawMouse is { } lobbyPoint) LobbyPointer(lobby, lobbyPoint, button);
                return;
            }
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            var btn = AvaloniaInputMapper.ToMouseButton(button);
            if (_lastRawMouse is { } point && TryStockUiPress("raw", session, btn, point)) return;
            session.InputState.SetMouseButtonDown(btn, click: !PressActivatedWindow);
            _cameraDrag.Press(btn);
        }

        private void OnRawMouseButtonUp(Avalonia.Input.MouseButton button)
        {
            if (ImGuiRelease(button)) return;
            if (ActiveLobby != null) return;
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;

            var btn = AvaloniaInputMapper.ToMouseButton(button);
            if (TryStockUiRelease(session, btn, _lastRawMouse ?? default)) return;
            session.InputState.SetMouseButtonUp(btn);

            _cameraDrag.Release(btn);
        }

        private void OnRawMouseMoved(double x, double y)
        {
            _lastRawMouse = new Point(x, y);
            UpdateEdgeReveal(new Point(x, y));
            if (ImGuiMove(x, y))
            {
                _viewModel?.ActiveTab?.Session?.ActionService.UiPointer.Leave();
                return;
            }
            if (ActiveLobby is { } lobby)
            {
                LobbyPointer(lobby, new Point(x, y), null);
                return;
            }
            var session = _viewModel?.ActiveTab?.Session;
            if (session == null) return;
            StockUiMove(session, new Point(x, y));
            DragCamera(session, x, y);
        }

        private void OnTelemetryTick(object? sender, EventArgs e)
        {
            var viewportControl = this.FindControl<VeldridViewportControl>("ViewportControl");
            if (viewportControl != null && _viewModel != null)
            {
                if (viewportControl.ActiveSession != _viewModel.ActiveTab?.Session)
                {
                    viewportControl.ActiveSession = _viewModel.ActiveTab?.Session;
                }
                if (!ReferenceEquals(viewportControl.Lobby, _viewModel.ShownLobby)) viewportControl.Lobby = _viewModel.ShownLobby;
                viewportControl.HoldBlack = _viewModel.IsReturningToLobby;
                if (viewportControl.ResourceManager == null)
                {
                    viewportControl.ResourceManager = AppResourceManager.Instance;
                }

                _viewModel.Fps = viewportControl.CurrentFps;
                _viewModel.FrameTimeMs = viewportControl.FrameTimeMs;
                _viewModel.ActiveBackend = viewportControl.ActiveBackendName;
                _viewModel.GpuName = viewportControl.GpuDeviceName;
                _viewModel.SyncFromActiveSession();
                _viewModel.RefreshBackendState();

                UpdateViewportCursor();
            }
        }

        /// <summary>
        /// The pointer over the viewport is the stock arrow, hidden while the HUD draws the hover pointer over a menu
        /// entry. On Windows the native surface picks it itself (WM_SETCURSOR); elsewhere the control's cursor is set.
        /// </summary>
        private void UpdateViewportCursor()
        {
            if (OperatingSystem.IsWindows() || _viewportControl == null) return;
            if (_viewportControl.ImGuiInput.WantCaptureMouse)
            {
                var shape = ImGuiKeyMap.ToAvaloniaCursor(_viewportControl.ImGuiInput.MouseCursor);
                if (_viewportControl.Cursor is not { } current || !_imguiCursors.TryGetValue(shape, out var cached) || !ReferenceEquals(current, cached))
                {
                    if (!_imguiCursors.TryGetValue(shape, out cached)) _imguiCursors[shape] = cached = new Cursor(shape);
                    _viewportControl.Cursor = cached;
                }
                return;
            }
            var cursor = _viewportControl.StockUi.PointerDrawn || _viewModel?.ActiveTab?.Session?.ActionService.UiPointer.Hidden == true ? HiddenCursor : ArrowCursor.Value;
            if (!ReferenceEquals(_viewportControl.Cursor, cursor)) _viewportControl.Cursor = cursor;
        }

        private readonly System.Collections.Generic.Dictionary<StandardCursorType, Cursor> _imguiCursors = new();

        private static readonly Cursor HiddenCursor = new(StandardCursorType.None);

        private static readonly Lazy<Cursor> ArrowCursor = new(() =>
        {
            var art = StockUiPointerArt.Arrow;
            var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new PixelSize(art.Width, art.Height), new Vector(96, 96),
                Avalonia.Platform.PixelFormat.Rgba8888, Avalonia.Platform.AlphaFormat.Unpremul);
            using (var buffer = bitmap.Lock())
            {
                for (int row = 0; row < art.Height; row++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(art.RgbaPixels, row * art.Width * 4, buffer.Address + row * buffer.RowBytes, art.Width * 4);
                }
            }
            return new Cursor(bitmap, new PixelPoint(StockUiPointerArt.HotspotX, StockUiPointerArt.HotspotY));
        });

        /// <summary>
        /// Once the close is certain, stops the viewport drawing before Avalonia destroys the window's surface: on
        /// Wayland that comes before the control unloads, and the render loop must not present to its orphaned
        /// sub-surface (#687).
        /// </summary>
        protected override void OnClosing(WindowClosingEventArgs e)
        {
            base.OnClosing(e);
            if (!e.Cancel) _viewportControl?.StopDrawingBeforeWindowCloses();
        }

        protected override void OnClosed(EventArgs e)
        {
            _telemetryTimer?.Stop();
            _telemetryTimer = null;
            _repositionTimer.Stop();
            _isShown = false;
            UpdateOverlayPopups();
            if (_viewModel != null) _viewModel.WindowActivationRequested -= OnWindowActivationRequested;

            if (_viewModel != null)
            {
                _viewModel.DisplayModeChanged -= OnDisplayModeChanged;
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }

            if (_viewportControl != null)
            {
                _viewportControl.RawMouseButtonDown -= OnRawMouseButtonDown;
                _viewportControl.RawMouseButtonUp -= OnRawMouseButtonUp;
                _viewportControl.RawMouseMoved -= OnRawMouseMoved;
            }

            base.OnClosed(e);
        }
    }
}

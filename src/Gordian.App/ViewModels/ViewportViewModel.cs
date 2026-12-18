// src/Gordian.App/ViewModels/ViewportViewModel.cs
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using Gordian.App.Common;
using Gordian.App.Graphics;
using Gordian.Engine.Graphics;
using Gordian.Core.Network;
using Gordian.Engine.Sessions;

namespace Gordian.App.ViewModels
{
    /// <summary>
    /// ViewModel managing 3D viewport settings, graphics backend selection, display modes,
    /// character tabs, and real-time GPU telemetry.
    /// </summary>
    public sealed class ViewportViewModel : ViewModelBase
    {
        private GraphicsBackendPreference _selectedBackend = GraphicsBackendPreference.Auto;
        private ViewportDisplayMode _selectedDisplayMode = ViewportDisplayMode.BorderlessWindow;
        private ViewportTabStyle _selectedTabStyle = ViewportTabStyle.FloatingPill;
        private SideRailEdge _sideRailEdge = SideRailEdge.Left;
        private TopRibbonEdge _topRibbonEdge = TopRibbonEdge.Top;
        private int _switcherAutoHideDelayMs = ViewportSwitcherDock.DefaultAutoHideDelayMs;
        private int _switcherRevealEdgeDip = ViewportSwitcherDock.DefaultRevealEdgeDip;
        private bool _autoLaunchOnConnect = true;
        private bool _isPipEnabled = false;
        private int _maxPipStreams = 5;
        private bool _livePipThumbnails = true;
        private string _activeBackend = "Detecting...";
        private string _gpuName = "Detecting GPU...";
        private double _fps = 0.0;
        private double _frameTimeMs = 0.0;
        private string _resolution = "1920 x 1080";
        private bool _isVsyncEnabled = true;
        private int _backgroundFrameRate = ViewportRenderSettings.DefaultBackgroundFrameRate;
        private int _zoneCacheBudgetMb = ViewportRenderSettings.DefaultZoneCacheBudgetMb;
        private int _entityPartBudgetMb = ViewportRenderSettings.DefaultEntityPartBudgetMb;
        private PerformanceOverlayMode _performanceOverlay = PerformanceOverlayMode.Hidden;
        private bool _zoneBackFaceCulling = true;
        private ZoneDrawPreset _drawDistancePreset = ZoneDrawPreset.Retail;
        private bool _drawFullZone;
        private RenderScaleMode _renderScaleMode = RenderScaleMode.Native;
        private float _simpleRenderScale = 1.0f;
        private float _sharpness;
        private int _anisotropy = TextureSampling.DefaultAnisotropy;
        private int _mipLevels = TextureSampling.DefaultMipLevels;
        private readonly object _saveLock = new();

        /// <summary>Whether the notice for a saved OpenGL backend was logged (once per run, not once per view model).</summary>
        private static int s_openGlNoticeLogged;
        private CameraMode _activeCameraMode = CameraMode.ThirdPersonOrbital;
        private int _drawCalls;
        private int _visibleMeshes;
        private int _culledMeshes;

        private ViewportCharacterTabViewModel? _activeTab;

        public event EventHandler<ViewportCharacterTabViewModel>? TabPoppedOut;
        public event EventHandler<ViewportDisplayMode>? DisplayModeChanged;
        public event EventHandler? ViewportWindowRequested;

        private readonly string _settingsPath;
        private readonly ViewportSettings _settings;
        private readonly bool _enableAutoSave;

        private void AutoSaveSettings()
        {
            if (!_enableAutoSave) return;

            try
            {
                _settings.SelectedBackend = _selectedBackend;
                _settings.SelectedDisplayMode = _selectedDisplayMode;
                _settings.SelectedTabStyle = _selectedTabStyle;
                _settings.SideRailEdge = _sideRailEdge;
                _settings.TopRibbonEdge = _topRibbonEdge;
                _settings.SwitcherAutoHideDelayMs = _switcherAutoHideDelayMs;
                _settings.SwitcherRevealEdgeDip = _switcherRevealEdgeDip;
                _settings.AutoLaunchOnConnect = _autoLaunchOnConnect;
                _settings.IsPipEnabled = _isPipEnabled;
                _settings.MaxPipStreams = _maxPipStreams;
                _settings.LivePipThumbnails = _livePipThumbnails;
                _settings.IsVsyncEnabled = _isVsyncEnabled;
                _settings.BackgroundFrameRate = _backgroundFrameRate;
                _settings.ZoneCacheBudgetMb = _zoneCacheBudgetMb;
                _settings.EntityPartBudgetMb = _entityPartBudgetMb;
                _settings.PerformanceOverlay = _performanceOverlay;
                _settings.ZoneBackFaceCulling = _zoneBackFaceCulling;
                _settings.DrawDistancePreset = _drawDistancePreset;
                _settings.DrawFullZone = _drawFullZone;
                _settings.RenderScaleMode = _renderScaleMode;
                _settings.SimpleRenderScale = _simpleRenderScale;
                _settings.Sharpness = _sharpness;
                _settings.Anisotropy = _anisotropy;
                _settings.MipLevels = _mipLevels;
                // The overlay mode can change on a viewport's render or key thread (Ctrl+F12, /perf).
                lock (_saveLock) _settings.SaveToFile(_settingsPath);
            }
            catch (Exception ex)
            {
                Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Viewport, $"Auto-save failed: {ex.Message}");
            }
        }

        public ICommand LaunchViewportCommand { get; }

        /// <summary>Closes and reopens the viewport windows so a changed graphics backend applies (#319, #320).</summary>
        public ICommand ReopenViewportCommand { get; }

        /// <summary>Raised on the primary view model when <see cref="ReopenViewportCommand"/> runs (the manager handles it).</summary>
        public event EventHandler? ViewportReopenRequested;
        public ICommand ToggleCameraModeCommand { get; }
        public ICommand ToggleFreeCamCommand { get; }

        public ViewportViewModel(string? customSettingsPath = null, bool enableAutoSave = true)
        {
            _enableAutoSave = enableAutoSave;
            _settingsPath = customSettingsPath ?? ViewportSettings.GetDefaultSettingsPath();
            _settings = _enableAutoSave
                ? ViewportSettings.LoadOrCreate(_settingsPath)
                : ViewportSettings.LoadOrDefault(_settingsPath);

            _selectedBackend = _settings.SelectedBackend;
            if (_selectedBackend == GraphicsBackendPreference.OpenGL)
            {
                // OpenGL is no longer a choice (#390; it always ran the automatic backend): the saved setting loads as Auto,
                // saved as Auto at the next settings change.
                if (System.Threading.Interlocked.Exchange(ref s_openGlNoticeLogged, 1) == 0)
                {
                    Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Viewport, "The saved OpenGL backend is no longer offered (#390); using Auto (Direct3D 11 on Windows, Vulkan elsewhere).");
                }
                _selectedBackend = GraphicsBackendPreference.Auto;
            }
            _selectedDisplayMode = _settings.SelectedDisplayMode;
            _selectedTabStyle = _settings.SelectedTabStyle;
            _sideRailEdge = Enum.IsDefined(_settings.SideRailEdge) ? _settings.SideRailEdge : SideRailEdge.Left;
            _topRibbonEdge = Enum.IsDefined(_settings.TopRibbonEdge) ? _settings.TopRibbonEdge : TopRibbonEdge.Top;
            _switcherAutoHideDelayMs = ViewportSwitcherDock.ClampAutoHideDelay(_settings.SwitcherAutoHideDelayMs);
            _switcherRevealEdgeDip = ViewportSwitcherDock.ClampRevealEdge(_settings.SwitcherRevealEdgeDip);
            _autoLaunchOnConnect = _settings.AutoLaunchOnConnect;
            _isPipEnabled = _settings.IsPipEnabled;
            _maxPipStreams = _settings.MaxPipStreams;
            _livePipThumbnails = _settings.LivePipThumbnails;
            _isVsyncEnabled = _settings.IsVsyncEnabled;
            _backgroundFrameRate = ViewportRenderSettings.ClampFrameRate(_settings.BackgroundFrameRate);
            _zoneCacheBudgetMb = Math.Max(0, _settings.ZoneCacheBudgetMb);
            _entityPartBudgetMb = Math.Max(0, _settings.EntityPartBudgetMb);
            _performanceOverlay = _settings.PerformanceOverlay;
            _zoneBackFaceCulling = _settings.ZoneBackFaceCulling;
            _drawDistancePreset = Enum.IsDefined(_settings.DrawDistancePreset) ? _settings.DrawDistancePreset : ZoneDrawPreset.Retail;
            _drawFullZone = _settings.DrawFullZone;
            _renderScaleMode = Enum.IsDefined(_settings.RenderScaleMode) ? _settings.RenderScaleMode : RenderScaleMode.Native;
            _simpleRenderScale = RenderScale.SnapSimple(_settings.SimpleRenderScale);
            _sharpness = SceneScaler.SnapSharpness(_settings.Sharpness);
            _anisotropy = TextureSampling.SnapAnisotropy(_settings.Anisotropy);
            _mipLevels = TextureSampling.ClampMipLevels(_settings.MipLevels);
            // Every viewport window reads these each frame (#301, #322).
            ViewportRenderSettings.Apply(_settings);
            // Settings shows the main viewport's scene size next to the render scale (#410).
            if (_enableAutoSave) ViewportRenderSettings.MainRenderSizeChanged += OnMainRenderSizeChanged;
            if (_enableAutoSave)
            {
                // The shortcut and /perf set the overlay mode directly (#30); the saving view model keeps the file current.
                ViewportRenderSettings.PerformanceOverlayChanged += OnPerformanceOverlayChanged;
                // Ctrl+Shift+F9 in a viewport window toggles culling directly (#45); keep the file and checkbox current.
                ViewportRenderSettings.ZoneBackFaceCullingChanged += OnZoneBackFaceCullingChanged;
            }

            LaunchViewportCommand = new RelayCommand(() => ViewportWindowRequested?.Invoke(this, EventArgs.Empty));
            ReopenViewportCommand = new RelayCommand(() => (SwitchTarget ?? this).ViewportReopenRequested?.Invoke(this, EventArgs.Empty));
            ToggleCameraModeCommand = new RelayCommand(() =>
            {
                ActiveCameraMode = ActiveCameraMode switch
                {
                    CameraMode.ThirdPersonOrbital => CameraMode.FirstPerson,
                    CameraMode.FirstPerson => CameraMode.FreeCam,
                    CameraMode.FreeCam => CameraMode.ThirdPersonOrbital,
                    _ => CameraMode.ThirdPersonOrbital
                };
            });
            ToggleFreeCamCommand = new RelayCommand(() =>
            {
                ActiveCameraMode = ActiveCameraMode == CameraMode.FreeCam
                    ? CameraMode.ThirdPersonOrbital
                    : CameraMode.FreeCam;
            });

            CharacterTabs.CollectionChanged += (_, _) =>
            {
                RaiseSwitcherVisibility();
                OnPropertyChanged(nameof(CharacterCountText));
            };
        }

        /// <summary>
        /// True for the main viewport window's view model, which decides the registry's primary rendering session; false
        /// for a popped-out window's, which shows one character and must not take that role from the main window.
        /// </summary>
        public bool IsPrimary { get; init; } = true;

        /// <summary>
        /// The active character's camera mode. Setting it switches that character's camera (the switcher's camera
        /// button and the free camera banner); <see cref="SyncFromActiveSession"/> follows changes made by key.
        /// </summary>
        public CameraMode ActiveCameraMode
        {
            get => _activeCameraMode;
            set
            {
                if (SetProperty(ref _activeCameraMode, value))
                {
                    OnPropertyChanged(nameof(IsFreeCamActive));
                    if (_activeTab?.Session.Locomotion is { } locomotion && locomotion.CameraMode != value)
                    {
                        locomotion.CameraMode = value;
                    }
                }
            }
        }

        /// <summary>
        /// Refreshes what the switchers show from the sessions (names, jobs, vitals, the camera mode); the viewport
        /// window calls it on its telemetry tick.
        /// </summary>
        public void SyncFromActiveSession()
        {
            foreach (var tab in CharacterTabs) tab.RefreshDisplay();
            if (_activeTab?.Session.Locomotion is { } locomotion && locomotion.CameraMode != _activeCameraMode)
            {
                _activeCameraMode = locomotion.CameraMode;
                OnPropertyChanged(nameof(ActiveCameraMode));
                OnPropertyChanged(nameof(IsFreeCamActive));
            }
        }

        /// <summary>
        /// Lets go of every key and mouse button the active character holds (the window lost the focus, so their
        /// releases will not arrive).
        /// </summary>
        public void ReleaseHeldInput()
        {
            _activeTab?.Session.InputState.Reset();
            _activeTab?.Session.ActionService.UiPointer.Leave(); // the screen's edge stops panning the camera (#1285)
        }

        public bool IsFreeCamActive => ActiveCameraMode == CameraMode.FreeCam;

        public int DrawCalls
        {
            get => _drawCalls;
            set => SetProperty(ref _drawCalls, value);
        }

        public int VisibleMeshes
        {
            get => _visibleMeshes;
            set => SetProperty(ref _visibleMeshes, value);
        }

        public int CulledMeshes
        {
            get => _culledMeshes;
            set => SetProperty(ref _culledMeshes, value);
        }

        public GraphicsBackendPreference SelectedBackend
        {
            get => _selectedBackend;
            set
            {
                if (SetProperty(ref _selectedBackend, value))
                {
                    OnPropertyChanged(nameof(BackendStatus));
                    RefreshBackendState();
                    AutoSaveSettings();
                    // A pop-out's drop-down (the floating pill, #320) sets the choice for the whole app.
                    if (!IsPrimary && SwitchTarget != null) SwitchTarget.SelectedBackend = value;
                }
            }
        }

        private bool _backendReopenNeeded;

        /// <summary>
        /// The selected backend differs from the one the open viewport device runs (#319): the viewport windows have to be
        /// reopened for the choice to apply. False while no viewport is open (the next one uses the selection).
        /// </summary>
        public bool BackendReopenNeeded
        {
            get => _backendReopenNeeded;
            private set => SetProperty(ref _backendReopenNeeded, value);
        }

        /// <summary>Recomputes <see cref="BackendReopenNeeded"/> and <see cref="BackendStatus"/> from the open device.</summary>
        public void RefreshBackendState()
        {
            var device = SharedGraphicsDevice.Current;
            BackendReopenNeeded = device != null
                && SharedGraphicsDevice.ReopenNeeded(_selectedBackend, device.RequestedPreference, device.Device.BackendType);
        }

        public ViewportDisplayMode SelectedDisplayMode
        {
            get => _selectedDisplayMode;
            set
            {
                if (SetProperty(ref _selectedDisplayMode, value))
                {
                    DisplayModeChanged?.Invoke(this, value);
                    AutoSaveSettings();
                }
            }
        }

        public ViewportTabStyle SelectedTabStyle
        {
            get => _selectedTabStyle;
            set
            {
                if (SetProperty(ref _selectedTabStyle, value))
                {
                    OnPropertyChanged(nameof(IsFloatingPill));
                    OnPropertyChanged(nameof(IsTopRibbon));
                    OnPropertyChanged(nameof(IsSideRail));
                    OnPropertyChanged(nameof(IsHotkeysOnly));
                    RaiseSwitcherVisibility();
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>The edge the Side Rail docks on (#321): left by default.</summary>
        public SideRailEdge SideRailEdge
        {
            get => _sideRailEdge;
            set
            {
                if (SetProperty(ref _sideRailEdge, value)) AutoSaveSettings();
            }
        }

        /// <summary>The edge the Top Ribbon docks on (#321): top by default.</summary>
        public TopRibbonEdge TopRibbonEdge
        {
            get => _topRibbonEdge;
            set
            {
                if (SetProperty(ref _topRibbonEdge, value)) AutoSaveSettings();
            }
        }

        /// <summary>How long (ms) a revealed ribbon or rail stays after the pointer leaves it (#321): 300 by default.</summary>
        public int SwitcherAutoHideDelayMs
        {
            get => _switcherAutoHideDelayMs;
            set
            {
                if (SetProperty(ref _switcherAutoHideDelayMs, ViewportSwitcherDock.ClampAutoHideDelay(value))) AutoSaveSettings();
            }
        }

        /// <summary>How close (device-independent pixels) to its edge the pointer reveals the ribbon or rail (#321): 6 by default.</summary>
        public int SwitcherRevealEdgeDip
        {
            get => _switcherRevealEdgeDip;
            set
            {
                if (SetProperty(ref _switcherRevealEdgeDip, ViewportSwitcherDock.ClampRevealEdge(value))) AutoSaveSettings();
            }
        }

        public ObservableCollection<SideRailEdge> AvailableSideRailEdges { get; } = new() { SideRailEdge.Left, SideRailEdge.Right };

        public ObservableCollection<TopRibbonEdge> AvailableTopRibbonEdges { get; } = new() { TopRibbonEdge.Top, TopRibbonEdge.Bottom };

        /// <summary>The auto-hide delays offered (ms), with the saved one added when a settings file holds another.</summary>
        public ObservableCollection<int> AvailableSwitcherAutoHideDelays => _availableAutoHideDelays ??= WithValue(ViewportSwitcherDock.AutoHideDelayChoices, _switcherAutoHideDelayMs);
        private ObservableCollection<int>? _availableAutoHideDelays;

        /// <summary>The reveal edge sizes offered (DIP), with the saved one added when a settings file holds another.</summary>
        public ObservableCollection<int> AvailableSwitcherRevealEdges => _availableRevealEdges ??= WithValue(ViewportSwitcherDock.RevealEdgeChoices, _switcherRevealEdgeDip);
        private ObservableCollection<int>? _availableRevealEdges;

        private static ObservableCollection<int> WithValue(int[] choices, int value) =>
            new(choices.Contains(value) ? choices : choices.Append(value).Order());

        public bool IsFloatingPill => SelectedTabStyle == ViewportTabStyle.FloatingPill;
        public bool IsTopRibbon => SelectedTabStyle == ViewportTabStyle.TopRibbon;
        public bool IsSideRail => SelectedTabStyle == ViewportTabStyle.SideRail;
        public bool IsHotkeysOnly => SelectedTabStyle == ViewportTabStyle.HotkeysOnly;

        /// <summary>True while the window shows characters (not a lobby, not black on the way back to one).</summary>
        private bool ShowsCharacters => CharacterTabs.Count > 0 && ShownLobby == null && !_isReturningToLobby;

        /// <summary>Whether the floating pill is on screen: the style is chosen and a character is shown.</summary>
        public bool ShowFloatingPill => IsFloatingPill && ShowsCharacters;

        /// <summary>Whether the side rail is on screen: the style is chosen and a character is shown.</summary>
        public bool ShowSideRail => IsSideRail && ShowsCharacters;

        /// <summary>
        /// Whether the top ribbon is on screen: whenever the style is chosen, also over a lobby, since it carries the
        /// window's display mode, minimise and close buttons.
        /// </summary>
        public bool ShowTopRibbon => IsTopRibbon;

        /// <summary>Whether the PiP deck is on screen: enabled and at least one background character to show.</summary>
        public bool ShowPipDeck => IsPipEnabled && ShowsCharacters && PipThumbnails.Count > 0;

        private void RaiseSwitcherVisibility()
        {
            OnPropertyChanged(nameof(ShowFloatingPill));
            OnPropertyChanged(nameof(ShowSideRail));
            OnPropertyChanged(nameof(ShowTopRibbon));
            OnPropertyChanged(nameof(ShowPipDeck));
        }

        public bool IsPipEnabled
        {
            get => _isPipEnabled;
            set
            {
                if (SetProperty(ref _isPipEnabled, value))
                {
                    RaiseSwitcherVisibility();
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>Whether the PiP cards render the background characters' scenes (#302) rather than show status only.</summary>
        public bool LivePipThumbnails
        {
            get => _livePipThumbnails;
            set
            {
                if (SetProperty(ref _livePipThumbnails, value))
                {
                    RefreshPipThumbnails();
                    AutoSaveSettings();
                }
            }
        }

        public int MaxPipStreams
        {
            get => _maxPipStreams;
            set
            {
                if (SetProperty(ref _maxPipStreams, value))
                {
                    RefreshPipThumbnails();
                    AutoSaveSettings();
                }
            }
        }

        public bool AutoLaunchOnConnect
        {
            get => _autoLaunchOnConnect;
            set
            {
                if (SetProperty(ref _autoLaunchOnConnect, value))
                {
                    AutoSaveSettings();
                }
            }
        }

        public string ActiveBackend
        {
            get => _activeBackend;
            set
            {
                if (SetProperty(ref _activeBackend, value)) OnPropertyChanged(nameof(BackendStatus));
            }
        }

        /// <summary>
        /// The backend the viewport really runs, for Settings, with the reason when it is not the selected one (a failed
        /// or unimplemented backend, or the shared device already open with another; the device is chosen again when
        /// every viewport window has closed and one opens).
        /// </summary>
        public string BackendStatus
        {
            get
            {
                if (!Enum.TryParse<NeoVeldrid.GraphicsBackend>(_activeBackend, out var running)) return "Running: no viewport open yet.";
                return SharedGraphicsDevice.FallbackNote(_selectedBackend, running) is { } note ? "Running: " + note : $"Running: {running}.";
            }
        }

        public string GpuName
        {
            get => _gpuName;
            set => SetProperty(ref _gpuName, value);
        }

        public double Fps
        {
            get => _fps;
            set => SetProperty(ref _fps, value);
        }

        public double FrameTimeMs
        {
            get => _frameTimeMs;
            set => SetProperty(ref _frameTimeMs, value);
        }

        public string Resolution
        {
            get => _resolution;
            set => SetProperty(ref _resolution, value);
        }

        public bool IsVsyncEnabled
        {
            get => _isVsyncEnabled;
            set
            {
                if (SetProperty(ref _isVsyncEnabled, value))
                {
                    ViewportRenderSettings.VsyncEnabled = value;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>Frames per second of viewport windows other than the focused one (#301); applies at once to every window.</summary>
        public int BackgroundFrameRate
        {
            get => _backgroundFrameRate;
            set
            {
                if (SetProperty(ref _backgroundFrameRate, ViewportRenderSettings.ClampFrameRate(value)))
                {
                    ViewportRenderSettings.BackgroundFrameRate = _backgroundFrameRate;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>What the viewport performance overlay shows (#30): Settings, Ctrl+F12 or /perf; every window at once.</summary>
        public PerformanceOverlayMode PerformanceOverlay
        {
            get => _performanceOverlay;
            set
            {
                if (SetProperty(ref _performanceOverlay, value))
                {
                    ViewportRenderSettings.PerformanceOverlay = value;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>The performance overlay modes offered in Settings.</summary>
        public ObservableCollection<PerformanceOverlayMode> AvailablePerformanceOverlayModes { get; } = new()
        {
            PerformanceOverlayMode.Hidden,
            PerformanceOverlayMode.Fps,
            PerformanceOverlayMode.Detailed,
        };

        private void OnPerformanceOverlayChanged(PerformanceOverlayMode mode)
        {
            if (_performanceOverlay == mode) return;
            _performanceOverlay = mode;
            AutoSaveSettings();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(PerformanceOverlay)));
        }

        /// <summary>
        /// Cull back faces of zone meshes not flagged double-sided, as retail does (#45; on by default). Off draws every
        /// zone mesh double-sided. Ctrl+Shift+F9 in a viewport window toggles the same setting.
        /// </summary>
        public bool ZoneBackFaceCulling
        {
            get => _zoneBackFaceCulling;
            set
            {
                if (SetProperty(ref _zoneBackFaceCulling, value))
                {
                    ViewportRenderSettings.ZoneBackFaceCulling = value;
                    AutoSaveSettings();
                }
            }
        }

        private void OnZoneBackFaceCullingChanged(bool enabled)
        {
            if (_zoneBackFaceCulling == enabled) return;
            _zoneBackFaceCulling = enabled;
            AutoSaveSettings();
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ZoneBackFaceCulling)));
        }

        /// <summary>
        /// The draw-distance preset (#606 round 4): Retail (default), Extended, Low or Minimum; every window at once.
        /// </summary>
        public ZoneDrawPreset DrawDistancePreset
        {
            get => _drawDistancePreset;
            set
            {
                if (SetProperty(ref _drawDistancePreset, value))
                {
                    ViewportRenderSettings.DrawDistancePreset = value;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>
        /// Draw the full zone, ignoring the culling tables (#500); off by default (retail). Every window at once.
        /// </summary>
        public bool DrawFullZone
        {
            get => _drawFullZone;
            set
            {
                if (SetProperty(ref _drawFullZone, value))
                {
                    ViewportRenderSettings.DrawFullZone = value;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>An anisotropic filtering level as Settings lists it ("4x").</summary>
        public sealed record AnisotropyOption(int Level)
        {
            public override string ToString() => $"{Level}x";
        }

        /// <summary>A mip mapping level as Settings lists it: Off, retail's 1-6, or Full.</summary>
        public sealed record MipLevelOption(int Level)
        {
            public override string ToString() => Level switch
            {
                0 => "Off (default)",
                TextureSampling.FullMipChain => "Full",
                _ => Level.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
        }

        /// <summary>Anisotropic filtering of zone and entity textures (#743): 1x-16x, 4x by default; every window at once.</summary>
        public AnisotropyOption Anisotropy
        {
            get => new(_anisotropy);
            set
            {
                int level = TextureSampling.SnapAnisotropy(value?.Level ?? TextureSampling.DefaultAnisotropy);
                if (level == _anisotropy) return;
                _anisotropy = level;
                OnPropertyChanged();
                ViewportRenderSettings.Anisotropy = level;
                AutoSaveSettings();
            }
        }

        /// <summary>The anisotropic levels offered in Settings.</summary>
        public ObservableCollection<AnisotropyOption> AvailableAnisotropyLevels { get; } =
            new(TextureSampling.AnisotropyLevels.Select(level => new AnisotropyOption(level)));

        /// <summary>Mip mapping (#743): Off, retail's levels 1-6, or the full chain; every window at once.</summary>
        public MipLevelOption MipLevels
        {
            get => new(_mipLevels);
            set
            {
                int level = TextureSampling.ClampMipLevels(value?.Level ?? TextureSampling.DefaultMipLevels);
                if (level == _mipLevels) return;
                _mipLevels = level;
                OnPropertyChanged();
                ViewportRenderSettings.MipLevels = level;
                AutoSaveSettings();
            }
        }

        /// <summary>The mip mapping levels offered in Settings.</summary>
        public ObservableCollection<MipLevelOption> AvailableMipLevels { get; } =
            new(Enumerable.Range(0, TextureSampling.MaxRetailMipLevel + 1).Append(TextureSampling.FullMipChain).Select(level => new MipLevelOption(level)));

        /// <summary>The draw-distance presets offered in Settings.</summary>
        public ObservableCollection<ZoneDrawPreset> AvailableDrawDistancePresets { get; } = new()
        {
            ZoneDrawPreset.Retail,
            ZoneDrawPreset.Extended,
            ZoneDrawPreset.Low,
            ZoneDrawPreset.Minimum,
        };

        /// <summary>
        /// The main viewport's render scale mode (#410): Native (default, the scene at the window's size) or Simple (the
        /// scene at the window's size times <see cref="SimpleRenderScale"/>, resampled). Applies on the next frame.
        /// </summary>
        public RenderScaleMode RenderScaleMode
        {
            get => _renderScaleMode;
            set
            {
                if (SetProperty(ref _renderScaleMode, value))
                {
                    ViewportRenderSettings.RenderScaleMode = value;
                    AutoSaveSettings();
                    OnRenderScaleChanged();
                }
            }
        }

        /// <summary>The render scale modes offered in Settings (FSR comes with #411).</summary>
        public ObservableCollection<RenderScaleMode> AvailableRenderScaleModes { get; } = new() { RenderScaleMode.Native, RenderScaleMode.Simple };

        /// <summary>The Simple scale, 0.5-2.0 in 0.05 steps (#410): below 1.0 faster and softer, above 1.0 supersampled.</summary>
        public double SimpleRenderScale
        {
            get => _simpleRenderScale;
            set
            {
                float snapped = RenderScale.SnapSimple((float)value);
                if (SetProperty(ref _simpleRenderScale, snapped))
                {
                    ViewportRenderSettings.SimpleRenderScale = snapped;
                    AutoSaveSettings();
                    OnRenderScaleChanged();
                }
            }
        }

        /// <summary>
        /// Sharpness of the main viewport's 3D scene (#742): AMD CAS, 0 (off, default) to 1 in 0.05 steps, in every render
        /// scale mode. Above 0 at Native the scene takes one extra pass. Applies on the next frame.
        /// </summary>
        public double Sharpness
        {
            get => _sharpness;
            set
            {
                float snapped = SceneScaler.SnapSharpness((float)value);
                if (SetProperty(ref _sharpness, snapped))
                {
                    ViewportRenderSettings.Sharpness = snapped;
                    AutoSaveSettings();
                    OnPropertyChanged(nameof(SharpnessReadout));
                }
            }
        }

        /// <summary>The Sharpness as Settings shows it: "Off" at 0, else a percentage.</summary>
        public string SharpnessReadout => FormatSharpness(_sharpness);

        /// <summary>The text of <see cref="SharpnessReadout"/>.</summary>
        public static string FormatSharpness(float sharpness) =>
            sharpness <= 0f ? "Off" : string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0}%", sharpness * 100f);

        /// <summary>Whether the Simple slider and its readout show.</summary>
        public bool IsSimpleRenderScale => _renderScaleMode == RenderScaleMode.Simple;

        /// <summary>
        /// The Simple scale with its pixel multiple ("0.50 (0.25x the pixels)"), and the resulting sizes once the main viewport
        /// has drawn ("2880x1800 window, 1440x900 scene"), with the scale actually used when a clamp applies.
        /// </summary>
        public string RenderScaleReadout => FormatRenderScaleReadout(_renderScaleMode, _simpleRenderScale, ViewportRenderSettings.MainRenderSize);

        /// <summary>The text of <see cref="RenderScaleReadout"/>.</summary>
        public static string FormatRenderScaleReadout(RenderScaleMode mode, float simpleScale, (uint WindowWidth, uint WindowHeight, RenderSize Scene) main)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            float scale = RenderScale.For(mode, simpleScale);
            string text = string.Format(inv, "{0:0.00} ({1:0.##}x the pixels)", scale, RenderScale.PixelMultiple(scale));
            if (main.WindowWidth == 0) return text;
            // The window may have changed since the main viewport's last frame; the sizes are worked out from it here.
            var scene = RenderScale.RenderSize(main.WindowWidth, main.WindowHeight, scale, RenderScale.DefaultMaxTextureSize);
            text += string.Format(inv, ": {0}x{1} window, {2}x{3} scene", main.WindowWidth, main.WindowHeight, scene.Width, scene.Height);
            if (MathF.Abs(scene.Scale - scale) > 0.001f) text += string.Format(inv, " (limited to {0:0.00})", scene.Scale);
            return text;
        }

        private void OnRenderScaleChanged()
        {
            OnPropertyChanged(nameof(IsSimpleRenderScale));
            OnPropertyChanged(nameof(RenderScaleReadout));
        }

        private void OnMainRenderSizeChanged() =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(RenderScaleReadout)));

        /// <summary>The background frame rates offered in Settings.</summary>
        public ObservableCollection<int> AvailableBackgroundFrameRates { get; } = new() { 10, 15, 20, 30, 60 };

        /// <summary>GPU memory (MB) for zones kept loaded for characters in other zones (#322); 0 keeps only zones on screen.</summary>
        public int ZoneCacheBudgetMb
        {
            get => _zoneCacheBudgetMb;
            set
            {
                if (SetProperty(ref _zoneCacheBudgetMb, Math.Max(0, value)))
                {
                    ViewportRenderSettings.ZoneCacheBudgetMb = _zoneCacheBudgetMb;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>
        /// Memory (MB) the shared character gear parts may hold (#573); applies at the next sweep (within 10 seconds).
        /// </summary>
        public int EntityPartBudgetMb
        {
            get => _entityPartBudgetMb;
            set
            {
                if (SetProperty(ref _entityPartBudgetMb, Math.Max(0, value)))
                {
                    ViewportRenderSettings.EntityPartBudgetMb = _entityPartBudgetMb;
                    AutoSaveSettings();
                }
            }
        }

        /// <summary>The character part memory limits offered in Settings (MB).</summary>
        public ObservableCollection<int> AvailableEntityPartBudgets { get; } = new() { 128, 256, 512, 1024, 2048, 4096 };

        private string _datReloadStatus = string.Empty;

        /// <summary>The last Reload DATs report (#374), shown under the button.</summary>
        public string DatReloadStatus
        {
            get => _datReloadStatus;
            private set => SetProperty(ref _datReloadStatus, value);
        }

        /// <summary>What Reload DATs runs (<see cref="Services.DatReload.Reload"/>; replaced in tests).</summary>
        internal Func<string> DatReloader { get; set; } = Services.DatReload.Reload;

        private ICommand? _reloadDatsCommand;

        /// <summary>
        /// Reload DATs (#374): re-reads the VFS packs and every DAT, as <c>/reloaddats</c> does, for edits the hot reload
        /// does not see or when it is off.
        /// </summary>
        public ICommand ReloadDatsCommand => _reloadDatsCommand ??= new RelayCommand(() => DatReloadStatus = DatReloader());

        /// <summary>The zone cache budgets offered in Settings (MB).</summary>
        public ObservableCollection<int> AvailableZoneCacheBudgets { get; } = new() { 0, 512, 1024, 1536, 2048, 4096 };

        public ObservableCollection<GraphicsBackendPreference> AvailableBackends { get; } = new()
        {
            GraphicsBackendPreference.Auto,
            GraphicsBackendPreference.Direct3D11,
            GraphicsBackendPreference.Vulkan,
        };

        public ObservableCollection<ViewportDisplayMode> AvailableDisplayModes { get; } = new()
        {
            ViewportDisplayMode.BorderlessWindow,
            ViewportDisplayMode.Windowed,
            ViewportDisplayMode.Fullscreen
        };

        public ObservableCollection<ViewportTabStyle> AvailableTabStyles { get; } = new()
        {
            ViewportTabStyle.FloatingPill,
            ViewportTabStyle.TopRibbon,
            ViewportTabStyle.SideRail,
            ViewportTabStyle.HotkeysOnly
        };

        public ObservableCollection<ViewportCharacterTabViewModel> CharacterTabs { get; } = new();

        private Gordian.Engine.Ui.Lobby.LobbyController? _lobby;
        private readonly System.Collections.Generic.List<Gordian.Engine.Ui.Lobby.LobbyController> _lobbies = new();

        /// <summary>
        /// The current character lobby, if any: shown, or parked behind a character (<see cref="IsLobbyParked"/>). While
        /// it is shown the viewport draws it and sends it the keyboard and mouse instead of the active tab's session. Other
        /// open lobbies wait in <see cref="Lobbies"/> (#1385): profiles logging in together each get their own.
        /// </summary>
        public Gordian.Engine.Ui.Lobby.LobbyController? Lobby => _lobby;

        /// <summary>
        /// Every open lobby, in Ctrl+Tab order: the queue of character select screens (#1385). <see cref="Lobby"/> is one
        /// of them; the others wait until the player moves on to them, or until the current one closes.
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<Gordian.Engine.Ui.Lobby.LobbyController> Lobbies => _lobbies;

        /// <summary>
        /// Opens a lobby. With no lobby open it becomes the current one and is shown. Otherwise it waits at the end of the
        /// queue (a launch's character select behind another's), unless <paramref name="showNow"/> (a Log Out returning
        /// to character select, which the player asked for): then it is shown at once, ahead of the one it replaces.
        /// </summary>
        public void AddLobby(Gordian.Engine.Ui.Lobby.LobbyController lobby, bool showNow = false)
        {
            ArgumentNullException.ThrowIfNull(lobby);
            if (_lobbies.Contains(lobby)) return;
            if (_lobby == null || !showNow)
            {
                _lobbies.Add(lobby);
                if (_lobby == null) SetCurrentLobby(lobby, parked: false);
                return;
            }
            _lobbies.Insert(_lobbies.IndexOf(_lobby), lobby);
            SetCurrentLobby(lobby, parked: false);
        }

        /// <summary>
        /// Closes a lobby (a character entered from it, Back, or its connection went). A waiting one just leaves the
        /// queue. When the current one goes, the next in the queue takes its place: shown if the closed one was (after a
        /// character is chosen the next character select screen comes up), parked if the closed one was parked.
        /// </summary>
        public void RemoveLobby(Gordian.Engine.Ui.Lobby.LobbyController lobby)
        {
            int index = _lobbies.IndexOf(lobby);
            if (index < 0) return;
            _lobbies.RemoveAt(index);
            if (!ReferenceEquals(_lobby, lobby)) return;
            var next = _lobbies.Count > 0 ? _lobbies[Math.Min(index, _lobbies.Count - 1)] : null;
            SetCurrentLobby(next, parked: next != null && _lobbyParked);
        }

        private void SetCurrentLobby(Gordian.Engine.Ui.Lobby.LobbyController? lobby, bool parked)
        {
            bool changed = !ReferenceEquals(_lobby, lobby) || _lobbyParked != parked;
            _lobby = lobby;
            _lobbyParked = parked;
            if (!changed) return;
            OnPropertyChanged(nameof(Lobby));
            OnPropertyChanged(nameof(IsLobbyParked));
            OnPropertyChanged(nameof(ShownLobby));
            OnPropertyChanged(nameof(IsLobbyOpen));
            RaiseSwitcherVisibility();
        }

        private bool _lobbyParked;

        /// <summary>
        /// The lobby the window draws and sends its input to: <see cref="Lobby"/>, unless Ctrl+Tab moved on from it to a
        /// character (#553 round 1: "we should be able to swap from lobby to other chars and back to that lobby"). A
        /// parked lobby stays open (its connection and screen as they were) and is one more stop in the Ctrl+Tab order,
        /// after the last character.
        /// </summary>
        public Gordian.Engine.Ui.Lobby.LobbyController? ShownLobby => _lobbyParked ? null : _lobby;

        /// <summary>Whether a lobby is open but parked behind a character (see <see cref="ShownLobby"/>).</summary>
        public bool IsLobbyParked
        {
            get => _lobbyParked;
            private set
            {
                if (_lobbyParked == value || (value && _lobby == null)) return;
                _lobbyParked = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShownLobby));
                OnPropertyChanged(nameof(IsLobbyOpen));
                // Everything that follows the lobby (the viewport's lobby, the focus session) follows the shown one.
                OnPropertyChanged(nameof(Lobby));
                RaiseSwitcherVisibility();
            }
        }

        /// <summary>Whether the window shows a lobby (not a parked one).</summary>
        public bool IsLobbyOpen => ShownLobby != null;

        private bool _isReturningToLobby;

        /// <summary>
        /// A Log Out is on its way back to the character select screen (#32): the window stays open with no tab and no
        /// lobby, and the viewport shows black until the lobby appears.
        /// </summary>
        public bool IsReturningToLobby
        {
            get => _isReturningToLobby;
            set
            {
                if (SetProperty(ref _isReturningToLobby, value)) RaiseSwitcherVisibility();
            }
        }

        public ObservableCollection<ViewportCharacterTabViewModel> PipThumbnails { get; } = new();

        public ViewportCharacterTabViewModel? ActiveTab
        {
            get => _activeTab;
            set
            {
                var previous = _activeTab;
                if (SetProperty(ref _activeTab, value))
                {
                    foreach (var tab in CharacterTabs)
                    {
                        tab.IsActive = (tab == value);
                    }

                    // Keys held for the character switched away from (Ctrl of Ctrl+Tab, a movement key) would be
                    // released into the new one; let them go so the old character does not keep running.
                    if (previous != null && (value == null || previous.Session != value.Session))
                    {
                        previous.Session.InputState.Reset();
                        previous.Session.ActionService.UiPointer.Leave();
                    }

                    if (value != null && IsPrimary)
                    {
                        SessionRegistry.Default.SetPrimaryRenderingSession(value.Session);
                    }

                    if (value?.Session.Locomotion is { } locomotion && locomotion.CameraMode != _activeCameraMode)
                    {
                        _activeCameraMode = locomotion.CameraMode;
                        OnPropertyChanged(nameof(ActiveCameraMode));
                        OnPropertyChanged(nameof(IsFreeCamActive));
                    }

                    RefreshPipThumbnails();
                }
            }
        }

        /// <summary>
        /// The background characters shown as PiP thumbnails: every tab but the active one and those popped out into
        /// their own window, up to <see cref="MaxPipStreams"/>.
        /// </summary>
        public void RefreshPipThumbnails()
        {
            // Cards that stay keep their live thumbnail (a new one starts a render loop and a swapchain), so only the
            // difference is applied.
            var wanted = CharacterTabs.Where(t => t != ActiveTab && !t.IsPoppedOut).Take(MaxPipStreams).ToList();
            for (int i = PipThumbnails.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(PipThumbnails[i])) PipThumbnails.RemoveAt(i);
            }
            for (int i = 0; i < wanted.Count; i++)
            {
                wanted[i].ShowLiveThumbnail = _livePipThumbnails;
                if (i < PipThumbnails.Count && ReferenceEquals(PipThumbnails[i], wanted[i])) continue;
                int at = PipThumbnails.IndexOf(wanted[i]);
                if (at >= 0) PipThumbnails.Move(at, i);
                else PipThumbnails.Insert(i, wanted[i]);
            }
            OnPropertyChanged(nameof(ShowPipDeck));
        }

        public ViewportCharacterTabViewModel AddSession(CharacterSession session)
        {
            ArgumentNullException.ThrowIfNull(session);

            var existing = CharacterTabs.FirstOrDefault(t => t.SessionId == session.SessionId);
            if (existing != null)
            {
                existing.RefreshDisplay();
                return existing;
            }

            if (Gordian.App.Services.AppResourceManager.Loaded is { } resources)
            {
                session.Chat.Input.Catalog = resources.AutoTranslate;
                session.ChatModule.AutoTranslate = resources.AutoTranslate;
            }

            var newTab = new ViewportCharacterTabViewModel(
                session,
                onSelect: SelectTab,
                onPopOut: RequestPopOut
            );

            CharacterTabs.Add(newTab);

            if (ActiveTab == null)
            {
                ActiveTab = newTab;
            }
            else
            {
                RefreshPipThumbnails();
            }

            return newTab;
        }

        public void RemoveSession(CharacterSession session)
        {
            if (session == null) return;

            var existing = CharacterTabs.FirstOrDefault(t => t.SessionId == session.SessionId);
            if (existing != null)
            {
                bool wasActive = (ActiveTab == existing);
                CharacterTabs.Remove(existing);

                if (wasActive)
                {
                    ActiveTab = CharacterTabs.FirstOrDefault(t => !t.IsPoppedOut) ?? CharacterTabs.FirstOrDefault();
                }
                else
                {
                    RefreshPipThumbnails();
                }
            }
        }

        /// <summary>
        /// For a pop-out window's view model: the main window's view model, whose tab order Ctrl+Tab follows from the
        /// pop-out (so it can move on to the main window or another pop-out). Null for the main window.
        /// </summary>
        public ViewportViewModel? SwitchTarget { get; set; }

        /// <summary>
        /// Raised when a switcher click or Ctrl+Tab chose this window's character, so the window takes the focus (the
        /// switchers are popups that never activate it, and the gamepad follows the focused window).
        /// </summary>
        public event EventHandler? WindowActivationRequested;

        /// <summary>
        /// Tears a character off into its own window (the switchers' <c>⧉</c>), when this window has another character to
        /// move on to. Otherwise (the only character, or the last one not already popped out) a pop-out would leave this
        /// window drawing the same world as the new one, and every per-frame entity update ran twice (movement, head turns,
        /// animation: round 3 test D23, #307). Then the character stays here and this window switches to Windowed instead,
        /// which is what the tear-off is for (a movable window); already windowed, nothing changes. The maintainer's design
        /// (2026-10-20).
        /// </summary>
        public void RequestPopOut(ViewportCharacterTabViewModel tab)
        {
            ArgumentNullException.ThrowIfNull(tab);
            if (tab.IsPoppedOut || CharacterTabs.Any(t => !ReferenceEquals(t, tab) && !t.IsPoppedOut))
            {
                TabPoppedOut?.Invoke(this, tab);
                return;
            }

            ActiveTab = tab;
            SelectedDisplayMode = ViewportDisplayMode.Windowed;
            WindowActivationRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Chooses a character from a switcher or Ctrl+Tab: one popped out into its own window brings that window to the
        /// front (<see cref="TabPoppedOut"/>, which the window manager answers by activating it); any other becomes the
        /// active character here and this window takes the focus.
        /// </summary>
        public void SelectTab(ViewportCharacterTabViewModel tab)
        {
            ArgumentNullException.ThrowIfNull(tab);
            if (tab.IsPoppedOut)
            {
                TabPoppedOut?.Invoke(this, tab);
                return;
            }
            ActiveTab = tab;
            WindowActivationRequested?.Invoke(this, EventArgs.Empty);
            ViewportWindowRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Ctrl+Tab: the next character in tab order, popped-out ones included (their window is focused).</summary>
        public ViewportCharacterTabViewModel? CycleNextCharacter() => Cycle(+1);

        /// <summary>Ctrl+Shift+Tab: the previous character in tab order, popped-out ones included.</summary>
        public ViewportCharacterTabViewModel? CyclePreviousCharacter() => Cycle(-1);

        private ViewportCharacterTabViewModel? Cycle(int step)
        {
            var target = SwitchTarget ?? this;
            // From a lobby on show (only ever the primary window's), on to the first (or, backwards, the last) character.
            if (SwitchTarget == null && ShownLobby != null) return CycleFromLobby(step);
            return target.CycleFrom(ActiveTab?.Session, step);
        }

        /// <summary>
        /// From the lobby on show: the next waiting lobby (or, backwards, the one before), and past the last (or first)
        /// lobby the first character (<paramref name="step"/> &gt; 0) or the last, the lobby parked. With no character the
        /// lobbies wrap round.
        /// </summary>
        private ViewportCharacterTabViewModel? CycleFromLobby(int step)
        {
            int at = _lobby != null ? _lobbies.IndexOf(_lobby) : -1;
            int to = at + step;
            if (at >= 0 && to >= 0 && to < _lobbies.Count)
            {
                SetCurrentLobby(_lobbies[to], parked: false);
                return null;
            }
            int count = CharacterTabs.Count;
            if (count == 0)
            {
                if (_lobbies.Count > 1) SetCurrentLobby(_lobbies[step > 0 ? 0 : _lobbies.Count - 1], parked: false);
                return null;
            }
            IsLobbyParked = true;
            var next = CharacterTabs[step > 0 ? 0 : count - 1];
            SelectTab(next);
            return next;
        }

        /// <summary>
        /// Shows a lobby again (the first, Ctrl+Tab past the last character; the last, Ctrl+Shift+Tab before the first)
        /// and brings its window to the front.
        /// </summary>
        private void ShowParkedLobby(int step)
        {
            if (_lobbies.Count == 0) return;
            SetCurrentLobby(_lobbies[step > 0 ? 0 : _lobbies.Count - 1], parked: false);
            WindowActivationRequested?.Invoke(this, EventArgs.Empty);
            ViewportWindowRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Chooses the character <paramref name="step"/> tabs on from <paramref name="from"/> (the active tab when it is
        /// not one of ours), wrapping, with <see cref="SelectTab"/>.
        /// </summary>
        public ViewportCharacterTabViewModel? CycleFrom(CharacterSession? from, int step)
        {
            int count = CharacterTabs.Count;
            if (count == 0) return null;
            int start = -1;
            for (int i = 0; i < count && from != null; i++)
            {
                if (ReferenceEquals(CharacterTabs[i].Session, from)) start = i;
            }
            if (start < 0) start = ActiveTab != null ? CharacterTabs.IndexOf(ActiveTab) : 0;
            // The open lobbies are the stops after the last character (and before the first, going back).
            if (_lobby != null && (start + step >= count || start + step < 0))
            {
                ShowParkedLobby(step);
                return null;
            }
            if (count == 1 && ReferenceEquals(CharacterTabs[0].Session, from)) return null;

            var next = CharacterTabs[((start + step) % count + count) % count];
            SelectTab(next);
            return next;
        }

        /// <summary>
        /// After the active tab was popped out into its own window, shows the next character that is not popped out
        /// (the popped-out one stays when every character is popped out).
        /// </summary>
        public void MoveOffPoppedOutTab()
        {
            if (ActiveTab is { IsPoppedOut: true })
            {
                int at = CharacterTabs.IndexOf(ActiveTab);
                for (int i = 1; i < CharacterTabs.Count; i++)
                {
                    var candidate = CharacterTabs[(at + i) % CharacterTabs.Count];
                    if (!candidate.IsPoppedOut)
                    {
                        ActiveTab = candidate;
                        break;
                    }
                }
            }
            RefreshPipThumbnails();
        }

        /// <summary>The collapsed floating pill's hint: how many characters the switcher holds.</summary>
        public string CharacterCountText => CharacterTabs.Count == 1 ? "1 char" : $"{CharacterTabs.Count} chars";
    }
}

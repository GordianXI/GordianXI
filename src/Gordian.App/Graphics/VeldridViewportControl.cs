// src/Gordian.App/Graphics/VeldridViewportControl.cs
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Gordian.App.Services;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Graphics;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using Gordian.Engine.Sessions;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Avalonia control embedding a native hardware-accelerated Veldrid 3D viewport surface.
    /// Supports Direct3D 11 (Windows) and Vulkan (Windows, Linux, and macOS through MoltenVK).
    /// </summary>
    public partial class VeldridViewportControl : NativeControlHost
    {
        public static readonly StyledProperty<GraphicsBackendPreference> BackendPreferenceProperty =
            AvaloniaProperty.Register<VeldridViewportControl, GraphicsBackendPreference>(
                nameof(BackendPreference),
                GraphicsBackendPreference.Auto);

        public GraphicsBackendPreference BackendPreference
        {
            get => GetValue(BackendPreferenceProperty);
            set => SetValue(BackendPreferenceProperty, value);
        }

        public static readonly DirectProperty<VeldridViewportControl, string> ActiveBackendNameProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, string>(
                nameof(ActiveBackendName),
                o => o.ActiveBackendName);

        public static readonly DirectProperty<VeldridViewportControl, string> GpuDeviceNameProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, string>(
                nameof(GpuDeviceName),
                o => o.GpuDeviceName);

        public static readonly DirectProperty<VeldridViewportControl, double> CurrentFpsProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, double>(
                nameof(CurrentFps),
                o => o.CurrentFps);

        public static readonly DirectProperty<VeldridViewportControl, double> FrameTimeMsProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, double>(
                nameof(FrameTimeMs),
                o => o.FrameTimeMs);

        private string _activeBackendName = "None";
        public string ActiveBackendName
        {
            get => _activeBackendName;
            private set => SetAndRaise(ActiveBackendNameProperty, ref _activeBackendName, value);
        }

        private string _gpuDeviceName = "None";
        public string GpuDeviceName
        {
            get => _gpuDeviceName;
            private set => SetAndRaise(GpuDeviceNameProperty, ref _gpuDeviceName, value);
        }

        private double _currentFps;
        public double CurrentFps
        {
            get => _currentFps;
            private set => SetAndRaise(CurrentFpsProperty, ref _currentFps, value);
        }

        private double _frameTimeMs;
        public double FrameTimeMs
        {
            get => _frameTimeMs;
            private set => SetAndRaise(FrameTimeMsProperty, ref _frameTimeMs, value);
        }

        public static readonly DirectProperty<VeldridViewportControl, int> DrawCallsProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, int>(
                nameof(DrawCalls),
                o => o.DrawCalls);

        public static readonly DirectProperty<VeldridViewportControl, int> VisibleMeshesProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, int>(
                nameof(VisibleMeshes),
                o => o.VisibleMeshes);

        public static readonly DirectProperty<VeldridViewportControl, int> CulledMeshesProperty =
            AvaloniaProperty.RegisterDirect<VeldridViewportControl, int>(
                nameof(CulledMeshes),
                o => o.CulledMeshes);

        private int _drawCalls;
        public int DrawCalls
        {
            get => _drawCalls;
            private set => SetAndRaise(DrawCallsProperty, ref _drawCalls, value);
        }

        private int _visibleMeshes;
        public int VisibleMeshes
        {
            get => _visibleMeshes;
            private set => SetAndRaise(VisibleMeshesProperty, ref _visibleMeshes, value);
        }

        private int _culledMeshes;
        public int CulledMeshes
        {
            get => _culledMeshes;
            private set => SetAndRaise(CulledMeshesProperty, ref _culledMeshes, value);
        }

        /// <summary>The camera of the character drawn now (each character keeps its own, see <see cref="SessionView"/>).</summary>
        public ViewportCamera Camera
        {
            get => _view.Camera;
            set => _view.Camera = value ?? throw new ArgumentNullException(nameof(value));
        }

        public VeldridViewportControl()
        {
            _view = _sessionlessView;
        }
        public ZoneEnvironmentSettings Environment { get; set; } = ZoneEnvironmentSettings.CreateDay();
        public ZoneTerrainRenderer? TerrainRenderer => _renderer;

        /// <summary>
        /// Whether the camera stands on a floor linked to a sub-environment, for the ambient loop (#1026). While an event
        /// shows another zone (0x34 / 0x35) the camera is in that zone, so the session's outdoor loop plays on (false);
        /// otherwise null until the renderer shows the session's zone, so a zone-in does not start the outdoor loop first.
        /// A <paramref name="paused"/> window draws no frame, so its floor test never comes: there the outdoor loop plays
        /// (false), or the last frame's test while it shows this zone.
        /// </summary>
        private bool? ListenerIndoors(CharacterSession? session, bool paused = false)
        {
            if (session is null) return null;
            WorldState world = session.World;
            if (world.EventZoneId != 0 && world.EventZoneId != world.MapZoneId) return false;
            // The renderer's own floor test from its last frame (taken under the render lock), once it shows this zone.
            if (_renderer?.ViewerFloor is { } floor && floor.ZoneId == world.MapZoneId) return floor.InSubEnvironment;
            return paused ? false : null;
        }


        // The session drawn, and the one the window asked for: a switch to a character in a zone that is not on the GPU
        // waits (at most DeferredSwitchTimeout) while the zone uploads in the background, showing the old view (#322).
        private CharacterSession? _activeSession;
        // The world the zone pass drew last (render thread): a frame drawing another shows its entities without fade-ins (#575).
        private WorldState? _fadeInWorld;
        private readonly ViewportScreenshot _screenshot = new();
        private CharacterSession? _requestedSession;
        private long _deferredSince;
        private ZoneTerrainRenderer.ResidentZone? _preparedZone;
        private int _preparingZoneId;

        /// <summary>Longest a switch to a character in another zone waits for that zone's upload before showing it anyway.</summary>
        public static readonly TimeSpan DeferredSwitchTimeout = TimeSpan.FromSeconds(3);

        /// <summary>
        /// The character this viewport shows. Switching to one whose zone is not resident on the GPU keeps drawing the
        /// current character until that zone has uploaded in the background (#322); <see cref="DisplayedSession"/> is the one
        /// drawn meanwhile.
        /// </summary>
        public CharacterSession? ActiveSession
        {
            get => _requestedSession;
            set
            {
                lock (_sessionGate)
                {
                    if (ReferenceEquals(_requestedSession, value)) return;
                    _requestedSession = value;
                    if (ShouldDeferSwitch(value))
                    {
                        _deferredSince = Stopwatch.GetTimestamp();
                        PrepareZone(value!.World.MapZoneId);
                        GordianLog.Info(LogCategories.Graphics, $"Switching the view to {value.CharacterName}: Zone {value.World.MapZoneId} is not on the GPU yet; showing the current view while it loads.");
                        return;
                    }
                    ShowSession(value);
                }
            }
        }

        /// <summary>The character drawn now (lags <see cref="ActiveSession"/> while a deferred switch waits for its zone).</summary>
        public CharacterSession? DisplayedSession => _activeSession;

        // Serialises the window's session changes (UI thread) with deferred switches applied by the render thread.
        private readonly object _sessionGate = new();

        private void ShowSession(CharacterSession? value)
        {
            lock (_sessionGate)
            {
                if (_activeSession != value)
                {
                    if (_activeSession != null)
                    {
                        if (!IsThumbnail) _activeSession.ActionService.ScreenshotHandler = null;
                        _activeSession.World.MapZoneChanged -= OnWorldZoneChanged;
                        if (_activeSession.Locomotion != null)
                        {
                            _activeSession.Locomotion.CameraUpdated -= OnLocomotionCameraUpdated;
                        }
                    }

                    if (_activeSession?.Locomotion is { } previousLocomotion) previousLocomotion.InputBlocked = false;
                    _activeSession = value;
                    // The new character's own camera, kept up to date while it was not shown (#322 round 2).
                    _view = ViewFor(value);
                    WorldState = value?.World;
                    // A session still connecting starts black (#36); one already in the world shows at once.
                    _loadingScreen.Reset(black: value != null && value.State != SessionState.ActiveInWorld);
                    // Switching characters shows the other one's zone at once (#322), not under a zoning fade.
                    _ungatedZoneSwap = value != null && value.State == SessionState.ActiveInWorld;

                    if (_activeSession != null)
                    {
                        _activeSession.IsRendering3D = true;
                        if (!IsThumbnail)
                        {
                            var chat = _activeSession.Chat;
                            _screenshot.Report = line => chat.Log.Add(Gordian.Engine.Ui.ChatLogChannel.System, line);
                            _activeSession.ActionService.ScreenshotHandler = _screenshot.Request;
                        }
                        _activeSession.World.MapZoneChanged += OnWorldZoneChanged;
                        if (_activeSession.Locomotion != null)
                        {
                            Camera.Pitch = _activeSession.Locomotion.CameraPitch;
                            Camera.Yaw = _activeSession.Locomotion.CameraYaw;
                            Camera.Distance = _activeSession.Locomotion.CameraDistance;
                            Camera.Mode = _activeSession.Locomotion.Camera.Mode;
                            _activeSession.Locomotion.CameraUpdated += OnLocomotionCameraUpdated;
                        }
                        if (_activeSession.World.MapZoneId != 0)
                        {
                            OnWorldZoneChanged(_activeSession.World.MapZoneId);
                        }
                    }
                }
            }
        }

        private void OnLocomotionCameraUpdated(float pitch, float yaw, float distance)
        {
            Camera.Pitch = pitch;
            Camera.Yaw = yaw;
            Camera.Distance = distance;
        }

        /// <summary>
        /// Whether a switch to <paramref name="next"/> waits for its zone (#322): another character is on screen, the new
        /// one is in the world in a zone other than the one shown, and that zone is not resident on the GPU.
        /// </summary>
        private bool ShouldDeferSwitch(CharacterSession? next)
        {
            if (next == null || _activeSession == null || _renderer == null || Lobby != null || HoldBlack) return false;
            if (next.State != SessionState.ActiveInWorld) return false;
            ushort zone = next.World.MapZoneId;
            return zone != 0 && zone != _loadedZoneId && !IsZoneResident(zone);
        }

        private bool IsZoneResident(int zoneId)
        {
            var zones = _renderer?.SharedResources.Zones;
            if (zones == null) return false;
            var prepared = Volatile.Read(ref _preparedZone);
            if (prepared != null && prepared.ZoneId == zoneId && !prepared.IsDisposed) return true;
            return ResourceManager?.TryGetLoadedZone(zoneId) is { } geometry && zones.IsResident(geometry);
        }

        /// <summary>
        /// Uploads a zone in the background and holds it (<see cref="_preparedZone"/>) until the view shows it, so the zone
        /// cache cannot drop it first whatever its budget.
        /// </summary>
        private void PrepareZone(int zoneId)
        {
            var rm = ResourceManager;
            var zones = _renderer?.SharedResources.Zones;
            if (rm == null || zones == null || Interlocked.Exchange(ref _preparingZoneId, zoneId) == zoneId) return;
            Task.Run(() =>
            {
                try
                {
                    var watch = Stopwatch.StartNew();
                    int generation = rm.CacheGeneration;
                    if (!zones.TryReadZone(rm, zoneId, out var geometry, out var textures)) return;
                    double readMs = watch.Elapsed.TotalMilliseconds;
                    var resident = zones.Acquire(geometry, textures, generation);
                    zones.Release(Interlocked.Exchange(ref _preparedZone, resident));
                    GordianLog.Info(LogCategories.Graphics, $"Zone {zoneId} ready for the switch: DATs {readMs:F0} ms, GPU upload {watch.Elapsed.TotalMilliseconds - readMs:F0} ms.");
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Graphics, $"Could not prepare Zone {zoneId} for the switch: {ex.Message}");
                }
                finally
                {
                    Interlocked.CompareExchange(ref _preparingZoneId, 0, zoneId);
                }
            });
        }

        /// <summary>Gives back the reference <see cref="PrepareZone"/> held (once the zone is shown or no longer wanted).</summary>
        private void ReleasePreparedZone()
        {
            var prepared = Interlocked.Exchange(ref _preparedZone, null);
            if (prepared != null) _renderer?.SharedResources.Zones.Release(prepared);
        }

        /// <summary>
        /// Shows the requested character once a deferred switch can go ahead (render thread): its zone is resident, it left
        /// the world, or <see cref="DeferredSwitchTimeout"/> passed.
        /// </summary>
        private void ApplyDeferredSession()
        {
            var requested = _requestedSession;
            if (ReferenceEquals(requested, _activeSession)) return;
            bool ready = requested == null
                         || requested.State != SessionState.ActiveInWorld
                         || requested.World.MapZoneId == 0
                         || requested.World.MapZoneId == _loadedZoneId
                         || IsZoneResident(requested.World.MapZoneId)
                         || Stopwatch.GetElapsedTime(_deferredSince) >= DeferredSwitchTimeout;
            if (!ready) return;
            lock (_sessionGate)
            {
                if (!ReferenceEquals(requested, _requestedSession)) return;
                if (requested != null) GordianLog.Info(LogCategories.Graphics, $"Showing {requested.CharacterName} after {Stopwatch.GetElapsedTime(_deferredSince).TotalMilliseconds:F0} ms (Zone {requested.World.MapZoneId}).");
                ShowSession(requested);
            }
        }

        private WorldState? _worldState;
        public WorldState? WorldState
        {
            get => _worldState;
            set
            {
                if (_worldState != value)
                {
                    if (_worldState != null)
                    {
                        _worldState.MapZoneChanged -= OnWorldZoneChanged;
                    }
                    _worldState = value;
                    if (_worldState != null)
                    {
                        _worldState.MapZoneChanged += OnWorldZoneChanged;
                        if (_worldState.MapZoneId != 0)
                        {
                            OnWorldZoneChanged(_worldState.MapZoneId);
                        }
                    }
                }
            }
        }

        private ResourceManager? _resourceManager;
        public ResourceManager? ResourceManager
        {
            get => _resourceManager ?? AppResourceManager.Instance;
            set => _resourceManager = value;
        }

        private ushort _loadedZoneId;
        // ResourceManager.CacheGeneration the loaded zone was read under; a change (a VFS reload) reloads the zone.
        private int _loadedZoneGeneration;
        private static double TickSeconds(long timestamp) => (double)timestamp / Stopwatch.Frequency;


        private volatile int _pendingZoneLoad;
        private int _isZoneLoading;
        private ZoneGeometry? _currentZoneGeom;
        private float _lastVanaHour = -1f;
        private string? _lastWeatherId;
        /// <summary>Fades the environment across a weather change (#6 round 1); a zone's arrival weather shows at once.</summary>
        private readonly WeatherCrossFade _weatherFade = new();
        private int _timeOfDayCycleIndex = 0;

        private void OnWorldZoneChanged(ushort zoneId)
        {
            ShareZoneCollision();
            if (zoneId == 0 || zoneId == _loadedZoneId) return;
            _pendingZoneLoad = zoneId;
        }

        /// <summary>
        /// Hands the loaded zone's collision mesh to the displayed world states that are in that zone, so local movement
        /// follows the ground (a world state clears its collision whenever its zone changes).
        /// </summary>
        private void ShareZoneCollision()
        {
            var zone = _currentZoneGeom;
            ushort loaded = _loadedZoneId;
            if (zone?.Collision == null || loaded == 0) return;
            foreach (var world in new[] { _activeSession?.World, _worldState })
            {
                // Only when it changes: setting it drops the interiors near the player (WorldState.Collision), so a character
                // switch, or a thumbnail showing a character, would hide a shop's interior until the next locomotion tick found
                // it again (#585 round 1: the Lower Jeuno tavern flashed empty on each switch, every character in it).
                if (world != null && world.MapZoneId == loaded && !ReferenceEquals(world.ZoneCollision, zone.Collision)) world.Collision = zone.Collision;
            }
        }

        /// <summary>
        /// A reload of the zone already on screen (after a VFS reload) that fails keeps drawing the loaded zone rather
        /// than retrying every frame; a later reload tries again.
        /// </summary>
        private bool KeepLoadedZoneAfterFailedReload(ushort zoneId, int generation)
        {
            if (zoneId != _loadedZoneId) return false;
            _loadedZoneGeneration = generation;
            GordianLog.Warn(LogCategories.Graphics, $"Could not reload Zone {zoneId} after a resource reload; keeping the loaded zone.");
            return true;
        }

        // Bumped whenever the view picks a zone to show, so a background load that finishes after a newer choice (a switch
        // to a resident zone meanwhile) does not replace it.
        private int _zoneLoadSerial;

        /// <summary>The message of the error the last frame threw, or null after a frame drawn: a new error is logged with its stack trace.</summary>
        private string? _lastFrameError;

        /// <summary>A zone loaded while the screen was still fading out, waiting for full black (under <see cref="_renderLock"/>).</summary>
        private (ushort Zone, ZoneGeometry Geometry, ZoneTerrainRenderer.ResidentZone Resident, int Generation, int Serial)? _deferredZone;

        /// <summary>Set when the viewport switches to another session: its zone is shown at once (the #322 switch), not under a fade.</summary>
        private volatile bool _ungatedZoneSwap;

        /// <summary>
        /// Whether a zone swap must wait (#350 round 3): a session is shown and its screen is not fully black. The new zone
        /// is drawn only under the black, so neither its half-loaded parts nor the camera moving to it show through the fade.
        /// </summary>
        private bool ZoneSwapGated => _activeSession != null && !_ungatedZoneSwap && !_loadingScreen.IsFullyBlack;

        /// <summary>Whether the zone to draw (the session's, or an event's scene zone) is not the one on screen.</summary>
        private bool ZoneSwapPending(CharacterSession session)
        {
            ushort scene = session.World.SceneZoneId;
            ushort wanted = scene != 0 ? scene : session.World.MapZoneId;
            if (_ungatedZoneSwap)
            {
                // The switched-to session's zone is on screen already (or it has none yet): later swaps fade again.
                if (wanted == 0 || wanted == _loadedZoneId) _ungatedZoneSwap = false;
                return false;
            }
            return wanted != 0 && wanted != _loadedZoneId;
        }

        /// <summary>Shows the deferred zone once the screen is black (render thread).</summary>
        private void ShowDeferredZone()
        {
            if (ZoneSwapGated) return;
            lock (_renderLock)
            {
                if (_deferredZone is not { } deferred) return;
                _deferredZone = null;
                if (_renderer != null && deferred.Serial == Volatile.Read(ref _zoneLoadSerial)) ShowZone(deferred.Zone, deferred.Geometry, deferred.Resident, deferred.Generation);
                else _renderer?.SharedResources.Zones.Release(deferred.Resident);
            }
        }

        /// <summary>Drops a deferred zone that a newer choice replaced (under <see cref="_renderLock"/>); it stays resident.</summary>
        private void ReleaseDeferredZone()
        {
            if (_deferredZone is { } stale) _renderer?.SharedResources.Zones.Release(stale.Resident);
            _deferredZone = null;
        }

        private CameraFrame? _heldCameraFrame;
        private bool _presentationHeld;
        private ushort _fadeStartZone;

        /// <summary>
        /// Whether the view holds its last camera and player pose this frame (#350 round 4): from the moment a zone change
        /// is under way during a fade-out (the session left the world or is between servers, its zone changed, or a zone
        /// swap is waiting) until the screen is fully black. The maintainer's recording of 2026-10-13 showed the player and
        /// camera at the next zone's arrival point (S2C 0x00A) while the old zone still faded out, for zone lines and the GM
        /// <c>!zone</c> alike. Before that moment the player keeps moving through the fade, as in retail.
        /// </summary>
        private bool HoldPresentation(CharacterSession? session)
        {
            if (session == null || !_loadingScreen.IsLoading || _loadingScreen.IsFullyBlack)
            {
                _presentationHeld = false;
                if (session != null) _fadeStartZone = session.World.MapZoneId;
                return false;
            }
            if (!_presentationHeld)
            {
                _presentationHeld = session.State != SessionState.ActiveInWorld || session.NetworkManager.PositionUpdatesSuspended
                    || session.World.MapZoneId != _fadeStartZone || ZoneSwapPending(session);
            }
            return _presentationHeld;
        }

        /// <param name="lobby">The lobby's title fly-through asks (#552): no session's event scene zone applies.</param>
        private void CheckAndLoadPendingZone(bool lobby = false)
        {
            ShowDeferredZone();
            var rm = ResourceManager;
            var zones = _renderer?.SharedResources.Zones;
            if (rm == null || zones == null) return;

            int generation = rm.CacheGeneration;
            // An event may show another zone for a scene (0x34 / 0x35) and then the session's own again.
            if (!lobby && Volatile.Read(ref _isZoneLoading) == 0 && (_activeSession?.World ?? WorldState) is { } sceneWorld)
            {
                ushort sceneZone = sceneWorld.SceneZoneId;
                if (sceneZone != 0 && sceneZone != _loadedZoneId) _pendingZoneLoad = sceneZone;
            }
            bool loadedZoneStale = _loadedZoneId != 0 && generation != _loadedZoneGeneration;
            int targetZone = _pendingZoneLoad != 0 ? _pendingZoneLoad : (loadedZoneStale ? _loadedZoneId : 0);
            if (targetZone == 0 || (targetZone == _loadedZoneId && !loadedZoneStale)) return;

            // Under a fade-out the new zone waits for full black (#350 round 3): it may load meanwhile, but is shown only then.
            if (ZoneSwapGated && !loadedZoneStale)
            {
                if (rm.TryGetLoadedZone((ushort)targetZone) is { } residentGeometry && zones.IsResident(residentGeometry)) return;
            }
            // A zone already on the GPU (shown in another window, preloaded for a character in it, or shown before) is
            // only rebound, on this frame: the Ctrl+Tab case of #322.
            if (TryShowResidentZone((ushort)targetZone, generation, rm, zones)) return;

            if (Interlocked.CompareExchange(ref _isZoneLoading, 1, 0) != 0)
            {
                // Already loading a zone in the background
                return;
            }

            _pendingZoneLoad = 0;
            ushort zoneToLoad = (ushort)targetZone;
            int serial = Interlocked.Increment(ref _zoneLoadSerial);

            Task.Run(() =>
            {
                try
                {
                    GordianLog.Info(LogCategories.Graphics, $"Starting background load for Zone {zoneToLoad}...");
                    var watch = Stopwatch.StartNew();
                    if (zones.TryReadZone(rm, zoneToLoad, out var zoneGeom, out var zoneTextures))
                    {
                        double readMs = watch.Elapsed.TotalMilliseconds;
                        // Uploads in chunks under the device lock; other windows (and this one's old zone) keep drawing.
                        var resident = zones.Acquire(zoneGeom, zoneTextures, generation);
                        double uploadMs = watch.Elapsed.TotalMilliseconds - readMs;
                        bool shown = false;
                        lock (_renderLock)
                        {
                            if (_renderer != null && serial == Volatile.Read(ref _zoneLoadSerial))
                            {
                                if (ZoneSwapGated)
                                {
                                    // Loaded before the screen is black: shown by ShowDeferredZone once it is.
                                    ReleaseDeferredZone();
                                    _deferredZone = (zoneToLoad, zoneGeom, resident, generation, serial);
                                }
                                else
                                {
                                    ShowZone(zoneToLoad, zoneGeom, resident, generation);
                                }
                                shown = true;
                            }
                        }
                        if (!shown)
                        {
                            // A newer choice won meanwhile; the zone stays resident for later.
                            zones.Release(resident);
                            GordianLog.Info(LogCategories.Graphics, $"Loaded Zone {zoneToLoad} after the view moved on; kept resident.");
                        }
                        else
                        {
                            GordianLog.Info(LogCategories.Graphics, $"Successfully loaded and streamed Zone {zoneToLoad} to GPU (DATs {readMs:F0} ms, GPU upload {uploadMs:F0} ms).");
                        }
                    }
                    else if (!KeepLoadedZoneAfterFailedReload(zoneToLoad, generation))
                    {
                        // Re-queue so the render loop retries on the next frame
                        _pendingZoneLoad = zoneToLoad;
                        GordianLog.Warn(LogCategories.Graphics, $"ResourceManager could not find or load Zone {zoneToLoad}. Will retry.");
                    }
                }
                catch (ObjectDisposedException) when (zones.IsDisposed)
                {
                    // The last viewport window closed mid-upload and took the device with it: nothing left to show it in.
                    GordianLog.Info(LogCategories.Graphics, $"Stopped loading Zone {zoneToLoad}: the graphics device closed.");
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Graphics, $"Failed to load Zone {zoneToLoad}: {ex.Message}");
                    if (!KeepLoadedZoneAfterFailedReload(zoneToLoad, generation)) _pendingZoneLoad = zoneToLoad;
                }
                finally
                {
                    Interlocked.Exchange(ref _isZoneLoading, 0);
                }
            });
        }

        /// <summary>
        /// Shows a zone that is resident on the GPU right away (render thread), with no DAT read or upload (#322). False
        /// when it is not resident (it then loads in the background).
        /// </summary>
        private bool TryShowResidentZone(ushort zoneId, int generation, ResourceManager rm, ZoneResidencyCache zones)
        {
            var geometry = rm.TryGetLoadedZone(zoneId);
            if (geometry == null || !zones.TryAcquireResident(geometry, out var resident) || resident == null) return false;
            var watch = Stopwatch.StartNew();
            _pendingZoneLoad = 0;
            Interlocked.Increment(ref _zoneLoadSerial);
            lock (_renderLock)
            {
                if (_renderer == null)
                {
                    zones.Release(resident);
                    return false;
                }
                ShowZone(zoneId, geometry, resident, generation);
            }
            GordianLog.Info(LogCategories.Graphics, $"Showing Zone {zoneId} from the GPU zone cache in {watch.Elapsed.TotalMilliseconds:F1} ms ({zones.Count} zones resident, {zones.ResidentBytes >> 20} MB).");
            return true;
        }

        /// <summary>
        /// Makes a resident zone the one drawn (under the render lock): the renderer takes over the reference, collision is
        /// handed to the worlds in it, and its 0x2F environment lighting applies.
        /// </summary>
        private void ShowZone(ushort zoneId, ZoneGeometry zoneGeom, ZoneTerrainRenderer.ResidentZone resident, int generation)
        {
            _renderer!.ActivateZone(resident);
            _ungatedZoneSwap = false;
            _loadedZoneId = zoneId;
            // Read before the load, so a reload that lands mid-load triggers another one.
            _loadedZoneGeneration = generation;
            _currentZoneGeom = zoneGeom;
            ShareZoneCollision();
            foreach (var world in new[] { _activeSession?.World, WorldState })
            {
                if (world != null) world.DisplayedZoneId = zoneId;
            }
            ReleasePreparedZone();

            if (zoneGeom.EnvironmentData != null)
            {
                float vanaHour = CurrentVanaHour();
                string weather = _activeSession?.World.WeatherId ?? WorldState?.WeatherId ?? Environment.WeatherId ?? "fine";
                _lastVanaHour = vanaHour;
                _lastWeatherId = weather;
                _weatherFade.Reset(weather);
                var keyframe = zoneGeom.EnvironmentData.Interpolate(vanaHour, weather);
                if (keyframe != null)
                {
                    Environment.ApplyKeyframe(keyframe);
                    Environment.SetTimeOfDay(vanaHour);
                    _weatherFade.ApplyTo(Environment);
                    _renderer.SkyDomeRenderer?.UpdateDome(Environment);
                    GordianLog.Info(LogCategories.Graphics, $"Applied Zone {zoneId} 0x2F environment lighting and sky dome slices (weather={weather}, hour={vanaHour:F1}).");
                }
                // Without keyframes the weather still picks the zone's weather effect directories (#613).
                else _weatherFade.ApplyTo(Environment);
            }
        }

        private VeldridDeviceManager _deviceManager = new();
        private ZoneTerrainRenderer? _renderer;
        private Gordian.Engine.Actions.SubTargetSelection? _flashingSubTarget;
        private long _subTargetFlashStart;
        private StockUiRenderer? _stockUiRenderer;
        private IntPtr _childHwnd = IntPtr.Zero;
        private IntPtr _arrowCursor = IntPtr.Zero;

        private static IntPtr ImGuiSystemCursor(Hexa.NET.ImGui.ImGuiMouseCursor cursor)
        {
            if (!OperatingSystem.IsWindows()) return IntPtr.Zero;
            int id = cursor switch
            {
                Hexa.NET.ImGui.ImGuiMouseCursor.None => 0,
                Hexa.NET.ImGui.ImGuiMouseCursor.TextInput => 32513,
                Hexa.NET.ImGui.ImGuiMouseCursor.ResizeAll => 32646,
                Hexa.NET.ImGui.ImGuiMouseCursor.ResizeNs => 32645,
                Hexa.NET.ImGui.ImGuiMouseCursor.ResizeEw => 32644,
                Hexa.NET.ImGui.ImGuiMouseCursor.ResizeNesw => 32643,
                Hexa.NET.ImGui.ImGuiMouseCursor.ResizeNwse => 32642,
                Hexa.NET.ImGui.ImGuiMouseCursor.Hand => 32649,
                Hexa.NET.ImGui.ImGuiMouseCursor.NotAllowed => 32648,
                _ => 32512,
            };
            return id == 0 ? IntPtr.Zero : Win32ChildWindowHelper.LoadSystemCursor(id);
        }

        // Every window's frames and zone uploads share the device's lock (#300): one frame is recorded, submitted and
        // presented at a time across all viewport windows.
        private object _renderLock => _deviceManager.GpuLock;
        private CancellationTokenSource? _renderLoopCts;
        private Task? _renderTask;
        private long _pendingSurfaceSize;
        private long _nextSurfaceReconcileTicks; // worker-owned, reset for each generation
        // UI-thread ownership: a new native child may attach while the old generation drains,
        // but must not replace the fields still used by that generation's worker.
        private bool _retiring;
        private IPlatformHandle? _activeNativeControl;
        private IPlatformHandle? _pendingNativeControl;
        private Action? _pendingInitialization;

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                throw new PlatformNotSupportedException($"Native viewport hosting is not implemented for {System.Runtime.InteropServices.RuntimeInformation.OSDescription}.");
            IPlatformHandle child = OperatingSystem.IsWindows()
                ? new PlatformHandle(Win32ChildWindowHelper.CreateChildWindow(parent.Handle, 1, 1), "HWND")
                : base.CreateNativeControlCore(parent);
            if (_retiring)
            {
                _pendingNativeControl = child;
                _pendingInitialization = () => InitializeNativeViewport(parent, child);
                return child;
            }
            try { InitializeNativeViewport(parent, child); }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Graphics, $"Viewport initialization failed ({child.HandleDescriptor}): {ex.Message}");
                DisposeViewportResources();
                DestroyNativeChild(child);
                _activeNativeControl = null;
                ActiveBackendName = "None";
                GpuDeviceName = "None";
                throw;
            }
            return child;
        }

        private void InitializeNativeViewport(IPlatformHandle parent, IPlatformHandle child)
        {
            _activeNativeControl = child;
            SwapchainSource source;
            if (OperatingSystem.IsWindows())
            {
                _childHwnd = child.Handle;
                Win32ChildWindowHelper.SetRawMouseHandler(_childHwnd, OnRawMouseEvent);
                if (_arrowCursor == IntPtr.Zero)
                {
                    var arrow = StockUiPointerArt.Arrow;
                    _arrowCursor = Win32ChildWindowHelper.CreateCursorFromRgba(arrow.RgbaPixels, arrow.Width, arrow.Height,
                        StockUiPointerArt.HotspotX, StockUiPointerArt.HotspotY);
                }
                Win32ChildWindowHelper.SetCursorQuery(_childHwnd, () =>
                {
                    if (ImGuiInput.WantCaptureMouse) return ImGuiSystemCursor(ImGuiInput.MouseCursor);
                    return StockUi.PointerDrawn || _activeSession?.ActionService.UiPointer.Hidden == true ? IntPtr.Zero : _arrowCursor != IntPtr.Zero ? _arrowCursor : null;
                });
                source = SwapchainSource.CreateWin32(child.Handle, IntPtr.Zero);
            }
            else if (OperatingSystem.IsMacOS())
            {
                // Avalonia.Native's default child is an NSView; no display connection is needed (#392). Its Metal
                // layer must carry the same scale the swapchain is sized with, or MoltenVK reports every present as
                // suboptimal and the swapchain is recreated each frame (MacMetalLayer).
                source = NativeViewportSource.CreateNSView(child);
                MacMetalLayer.Prepare(child.Handle, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0);
            }
            else
            {
                _x11Display = new X11DisplayConnection(parent, child);
                source = NativeViewportSource.CreateXlib(child, _x11Display.Handle);
            }
            (uint pixelW, uint pixelH) = PixelSize(Bounds.Size);
            InitializeViewport(source, pixelW, pixelH, OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "nsview" : "x11");
        }

        private X11DisplayConnection? _x11Display;

        // GORDIAN_BENCH_SECONDS frame benchmark (#687), labelled with the presentation path; null without the variable.
        private FrameBenchmark? _benchmark;

        // Internal deterministic seams for the isolated native lifecycle fixture (never configured by the app).
        internal Action<string>? InitializationCheckpoint { get; set; }
        internal Action? BeforeRenderFrame { get; set; }

        /// <summary>
        /// Creates this window's swapchain on <paramref name="source"/> and starts the render loop.
        /// <paramref name="presentation"/> names the path (win32, x11, nsview, wayland) in benchmark lines.
        /// </summary>
        private void InitializeViewport(SwapchainSource source, uint pixelW, uint pixelH, string presentation)
        {
            Interlocked.Exchange(ref _pendingSurfaceSize, 0);
            _benchmark = IsThumbnail ? null : FrameBenchmark.FromEnvironment(presentation);
            // One swapchain per window on the process's shared device (#300); the first window creates the device. It
            // starts as a full-rate window's would (a Wayland one without VSync, #702), and the render loop changes it.
            bool vsync = ViewportRenderPolicy.PresentsOnVerticalBlank(ViewportRenderMode.Full, ViewportRenderSettings.VsyncEnabled, _presentsToWayland);
            _deviceManager = new VeldridDeviceManager();
            _deviceManager.InitializeShared(
                source,
                pixelW,
                pixelH,
                BackendPreference,
                vsync: vsync);
            InitializationCheckpoint?.Invoke("swapchain");
            _swapchainVsync = vsync;

            lock (_renderLock)
            {
                if (_deviceManager.Device != null && _deviceManager.SharedDevice is { } sharedDevice && _deviceManager.Framebuffer is { } framebuffer)
                {
                    ActiveBackendName = _deviceManager.ActiveBackend.ToString();
                    GpuDeviceName = _deviceManager.DeviceName;
                    var outputs = framebuffer.OutputDescription;
                    _renderer = new ZoneTerrainRenderer(sharedDevice.Resources, outputs,
                        () => InitializationCheckpoint?.Invoke("terrain-pipeline"));
                    InitializationCheckpoint?.Invoke("terrain");
                    _stockUiRenderer = new StockUiRenderer(_deviceManager.Device, outputs);
                    InitializationCheckpoint?.Invoke("stock-ui");

                    ushort initialZone = _activeSession?.World.MapZoneId ?? _worldState?.MapZoneId ?? 0;
                    if (initialZone != 0)
                    {
                        OnWorldZoneChanged(initialZone);
                    }
                }
            }

            StartRenderLoop();
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            if (ReferenceEquals(control, _pendingNativeControl))
            {
                _pendingNativeControl = null;
                _pendingInitialization = null;
                DestroyNativeChild(control);
                return;
            }
            if (_retiring || !ReferenceEquals(control, _activeNativeControl)) return;
            // Avalonia disposes the attachment FIRST, reparenting this exact child
            // to its orphan/offscreen parent. Retaining its destroyable handle is safe.
            RetireViewport(() =>
            {
                DestroyNativeChild(control);
                _activeNativeControl = null;
            });
        }

        /// <summary>
        /// Retires this viewport's surface: the render worker joins and the GPU resources are freed off the dispatcher
        /// (no timeout frees anything), then on the UI thread <paramref name="releaseSurface"/> frees the surface (the
        /// native child, or the Wayland sub-surface) and an initialization that arrived meanwhile runs. Never frees a
        /// surface after a cleanup that failed.
        /// </summary>
        private void RetireViewport(Action releaseSurface)
        {
            _retiring = true;
            _renderLoopCts?.Cancel();
            var retirement = Task.Run(() =>
            {
                StopRenderLoop();
                DisposeViewportResources();
            });
            _ = ReportDelayedRetirement(retirement);
            _ = retirement.ContinueWith(completed => Dispatcher.UIThread.Post(() =>
            {
                if (completed.IsFaulted)
                {
                    GordianLog.Error(LogCategories.Graphics, $"Viewport cleanup failed; native resources retained, restart required: {completed.Exception}");
                    return; // Never free a surface after an unproven cleanup.
                }
                releaseSurface();
                ActiveBackendName = "None";
                GpuDeviceName = "None";
                _retiring = false;
                var initialize = _pendingInitialization;
                _pendingInitialization = null;
                _pendingNativeControl = null;
                if (initialize == null) return;
                try { initialize(); }
                catch (Exception ex)
                {
                    // The new child belongs to Avalonia until its own destruction callback.
                    DisposeViewportResources();
                    ActiveBackendName = "None";
                    GpuDeviceName = "None";
                    GordianLog.Error(LogCategories.Graphics, $"Viewport reinitialization failed: {ex.Message}");
                }
            }), TaskScheduler.Default);
        }

        private static async Task ReportDelayedRetirement(Task retirement)
        {
            if (await Task.WhenAny(retirement, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false) != retirement)
                GordianLog.Warn(LogCategories.Graphics,
                    "Viewport shutdown is still waiting for GPU/worker completion; resources retained and reinitialization deferred. If the driver never returns, restart the process.");
        }

        private void DisposeViewportResources()
        {
            lock (_renderLock)
            {
                // A stopped CPU worker does not imply that submitted uploads/draws completed.
                // In normal shutdown this wait is on the retirement worker, never the dispatcher.
                _deviceManager.Device?.WaitForIdle();
                _loadedZoneId = 0;
                _currentZoneGeom = null;
                _lastVanaHour = -1f;
                _lastWeatherId = null;
                ReleasePreparedZone();
                // Gives back the resident zone's reference; the zone stays in the shared cache for other windows.
                _renderer?.Dispose();
                _renderer = null;
                _stockUiRenderer?.Dispose();
                _stockUiRenderer = null;
                _lobbyRenderer?.Dispose();
                _lobbyRenderer = null;
                DisposeOverlays();
                _blackCommands?.Dispose();
                _blackCommands = null;
                _blackRecording = false;
                _screenshot.Dispose();
            }
            // This window's swapchain; the last window to close also disposes the shared device. Outside the render lock,
            // which is the device's GPU lock: the close waits for background zone uploads, and they take that lock per
            // chunk (#697: holding it here stalled the close for the full upload timeout).
            _deviceManager.Dispose();
            _x11Display?.Dispose();
            _x11Display = null;
        }

        private void DestroyNativeChild(IPlatformHandle control)
        {
            if (OperatingSystem.IsWindows())
            {
                Win32ChildWindowHelper.DestroyChildWindow(control.Handle);
                if (_childHwnd == control.Handle) _childHwnd = IntPtr.Zero;
                if (_arrowCursor != IntPtr.Zero && ReferenceEquals(control, _activeNativeControl))
                {
                    Win32ChildWindowHelper.DestroyCursor(_arrowCursor);
                    _arrowCursor = IntPtr.Zero;
                }
            }
            else base.DestroyNativeControlCore(control);
        }

        /// <summary>
        /// Raised for mouse buttons pressed while the pointer is over this control's rendering
        /// surface. See <see cref="Win32ChildWindowHelper.CreateChildWindow"/> for why this exists
        /// instead of the normal Avalonia PointerPressed routed event.
        /// </summary>
        public event Action<Avalonia.Input.MouseButton>? RawMouseButtonDown;

        /// <summary>Raised for mouse buttons released while over this control's rendering surface.</summary>
        public event Action<Avalonia.Input.MouseButton>? RawMouseButtonUp;

        /// <summary>Raised on mouse move while over this control's rendering surface, in raw child-local pixels.</summary>
        public event Action<double, double>? RawMouseMoved;

        /// <summary>Raised when the pointer leaves this control's rendering surface.</summary>
        public event Action? RawMouseLeft;

        [SupportedOSPlatform("windows")]
        private void OnRawMouseEvent(Win32ChildWindowHelper.RawMouseEvent e)
        {
            if (e.Left)
            {
                RawMouseLeft?.Invoke();
                return;
            }
            RawMouseMoved?.Invoke(e.X, e.Y);

            if (e.ButtonDown.HasValue)
            {
                RawMouseButtonDown?.Invoke(ToAvaloniaButton(e.ButtonDown.Value));
            }

            if (e.ButtonUp.HasValue)
            {
                RawMouseButtonUp?.Invoke(ToAvaloniaButton(e.ButtonUp.Value));
            }
        }

        private static Avalonia.Input.MouseButton ToAvaloniaButton(RawMouseButton button) => button switch
        {
            RawMouseButton.Left => Avalonia.Input.MouseButton.Left,
            RawMouseButton.Right => Avalonia.Input.MouseButton.Right,
            RawMouseButton.Middle => Avalonia.Input.MouseButton.Middle,
            _ => Avalonia.Input.MouseButton.None
        };

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            PublishSurfaceSize(e.NewSize);
        }

        private TopLevel? _scalingSource;

        // The window's render scaling (2 on Retina, 1.5 at 150 %), read on the UI thread for the render thread: the stock UI
        // and the ImGui overlays follow it when the layout says so (#696).
        private volatile float _displayScale = 1.0f;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _scalingSource = TopLevel.GetTopLevel(this);
            if (_scalingSource != null)
            {
                _scalingSource.ScalingChanged += OnTopLevelScalingChanged;
                _displayScale = (float)_scalingSource.RenderScaling;
            }
            base.OnAttachedToVisualTree(e);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (_scalingSource != null) _scalingSource.ScalingChanged -= OnTopLevelScalingChanged;
            _scalingSource = null;
            base.OnDetachedFromVisualTree(e);
        }

        /// <summary>
        /// A new scale (the window moved to a display or output of another scale, or that display's scale changed) keeps
        /// the logical size, so <see cref="OnSizeChanged"/> does not run: size the swapchain to the new pixel size here,
        /// or the frame is stretched. One handler for every presentation path (#392, #687): it also moves the macOS
        /// Metal layer to the new scale (in <see cref="PublishSurfaceSize"/>) and the Wayland sub-surface.
        /// </summary>
        private void OnTopLevelScalingChanged(object? sender, EventArgs e)
        {
            if (_scalingSource != null) _displayScale = (float)_scalingSource.RenderScaling;
            if (_retiring || _deviceManager.Device == null) return;
            if (_waylandSurface != null)
                GordianLog.Info(LogCategories.Graphics, $"Wayland viewport: scale {_scalingSource?.RenderScaling:0.##}.");
            PublishSurfaceSize(Bounds.Size);
            UpdateWaylandSubsurface();
        }

        /// <summary><paramref name="size"/> (logical) in pixels at the window's current scale, at least 1x1.</summary>
        private (uint Width, uint Height) PixelSize(Size size)
        {
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            return ((uint)Math.Max(1, (int)(size.Width * scale)), (uint)Math.Max(1, (int)(size.Height * scale)));
        }

        /// <summary>
        /// Asks the render loop to size the swapchain to <paramref name="size"/> (logical) at the window's current scale:
        /// a coalesced request, so the dispatcher never waits for a GPU lock. On macOS the Metal layer takes the same
        /// scale first (<see cref="MacMetalLayer"/>).
        /// </summary>
        private void PublishSurfaceSize(Size size)
        {
            if (_retiring || _deviceManager.Device == null) return;
            (uint pixelW, uint pixelH) = PixelSize(size);

            if (OperatingSystem.IsWindows())
                Win32ChildWindowHelper.ResizeChildWindow(_childHwnd, (int)pixelW, (int)pixelH);
            else if (OperatingSystem.IsMacOS() && _activeNativeControl is { } view)
                MacMetalLayer.SetContentsScale(view.Handle, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0);
            Interlocked.Exchange(ref _pendingSurfaceSize, (long)(((ulong)pixelW << 32) | pixelH));
        }

        private void StartRenderLoop()
        {
            if (_renderTask != null) throw new InvalidOperationException("Previous viewport worker has not retired.");

            _nextSurfaceReconcileTicks = 0;
            _renderLoopCts = new CancellationTokenSource();
            var token = _renderLoopCts.Token;

            _renderTask = Task.Run(() => RenderLoopWorker(token), token);
        }

        private void StopRenderLoop()
        {
            if (_renderLoopCts != null)
            {
                _renderLoopCts.Cancel();
                try
                {
                    // A timeout is not completion: the worker may still use the swapchain and X11 display.
                    // The worker posts UI notifications; it must never synchronously wait for the UI thread.
                    _renderTask?.GetAwaiter().GetResult();
                }
                catch
                {
                    // Ignore cancellation wait exceptions
                }
                _renderLoopCts.Dispose();
                _renderLoopCts = null;
                _renderTask = null;
                Audio.GameAudioService.ReleaseIfCreated(this);
            }
        }

        private void ApplyPendingSurfaceSize(long elapsedTicks)
        {
            ulong size = (ulong)Interlocked.Exchange(ref _pendingSurfaceSize, 0);
            // Bounds can arrive before native positioning. Keep reconciling the actual
            // framebuffer without requiring another UI resize or driver out-of-date event.
            // A still-clamped/hidden surface gets at most ten retries/second; new requests
            // are immediate. Settled checks allocate nothing and never recreate a swapchain.
            if (size == 0 && elapsedTicks < _nextSurfaceReconcileTicks) return;
            lock (_renderLock)
            {
                _deviceManager.Resize(size != 0 ? (uint)(size >> 32) : _deviceManager.CurrentWidth,
                    size != 0 ? (uint)size : _deviceManager.CurrentHeight);
            }
            _nextSurfaceReconcileTicks = elapsedTicks + Stopwatch.Frequency / 10;
        }

        private void RenderLoopWorker(CancellationToken cancellationToken)
        {
            var sw = Stopwatch.StartNew();
            long lastTicks = sw.ElapsedTicks;
            double lastSceneSeconds = 0;
            long fpsLastTicks = lastTicks;
            int frameCount = 0;

            while (!cancellationToken.IsCancellationRequested)
            {
                if (BeforeRenderFrame is { } beforeFrame)
                {
                    lock (_renderLock) beforeFrame();
                }
                if (cancellationToken.IsCancellationRequested) break;
                ApplyPendingSurfaceSize(sw.ElapsedTicks);
                // Capture mode (docs/events/capture-mode.md): this viewport paces the frames at 30 fps and runs one game
                // update per frame, and the frame renders with the game's step instead of the real interval.
                var capture = IsThumbnail ? null : Gordian.App.Capture.CaptureDriver.Current;
                bool capturing = capture != null && capture.TryClaim(this);
                float captureStep = 0f;
                if (capturing && !capture!.BeginFrame(_activeSession, cancellationToken, out captureStep)) break;
                long currentTicks = sw.ElapsedTicks;
                float deltaSeconds = capturing ? captureStep : (float)(currentTicks - lastTicks) / Stopwatch.Frequency;
                lastTicks = currentTicks;
                // The scene pass (animation, event poses, head turns, effects and particles) runs on the game clock (#964),
                // which falls behind real time when the game's updates come late, as retail's does; the camera, sound and
                // interface keep the real interval.
                double sceneSeconds = Gordian.Core.World.SceneClock.Seconds;
                float sceneDeltaSeconds = capturing ? captureStep
                    : lastSceneSeconds == 0 ? deltaSeconds : (float)Math.Max(0, sceneSeconds - lastSceneSeconds);
                lastSceneSeconds = sceneSeconds;

                var frameStart = Stopwatch.GetTimestamp();

                // #301: the focused window draws every frame, the others at the background rate, and a minimised, hidden or
                // covered one not at all (its game logic still ticks). The capturing viewport draws every frame it can.
                var mode = EffectiveRenderMode();
                if (capturing && mode != ViewportRenderMode.Paused) mode = ViewportRenderMode.Full;
                ApplyDeferredSession();
                if (!IsThumbnail) PreloadSessionZones();
                if (mode == ViewportRenderMode.Paused)
                {
                    // No presents carry a frame callback while paused, so an outstanding one says nothing (#694).
                    if (OperatingSystem.IsLinux()) _waylandFrames?.Reset();
                    TickWhilePaused(deltaSeconds);
                    if ((currentTicks - fpsLastTicks) >= Stopwatch.Frequency)
                    {
                        frameCount = 0;
                        fpsLastTicks = currentTicks;
                        Dispatcher.UIThread.Post(() => CurrentFps = 0);
                    }
                    if (!capturing) WaitForNextFrame(frameStart, ViewportRenderPolicy.PausedTickInterval, cancellationToken);
                    continue;
                }
                UpdateSwapchainSync(mode, capturing);
                RecordPerformanceFrame(frameStart, mode);
                ApplyRenderScale();

                // The character lobby takes the viewport while it is open (#32): its screens and the preview model.
                if (Lobby is { } lobby)
                {
                    _fadeInWorld = null; // the world shown after the lobby shows without fade-ins (#575)
                    SilenceWorldAudio(deltaSeconds, lobby);
                    RenderLobbyFrame(lobby, deltaSeconds);
                    if (!capturing) ThrottleFrame(frameStart, mode, cancellationToken);
                    continue;
                }
                _lobbyShown = null;
                LeaveTitleScene();

                // Between a Log Out and the lobby's title menu (the launcher logging in again): a black screen in the
                // same window, which the lobby then fades in over.
                if (HoldBlack)
                {
                    SilenceWorldAudio(deltaSeconds, null);
                    RenderBlackFrame();
                    if (capturing) continue;
                    if (mode == ViewportRenderMode.Background) ThrottleFrame(frameStart, mode, cancellationToken);
                    else Thread.Sleep(15);
                    continue;
                }

                CheckAndLoadPendingZone();

                float aspect = Math.Max(0.1f, (float)_deviceManager.CurrentWidth / Math.Max(1, _deviceManager.CurrentHeight));

                uint localPlayerServerId = 0;
                bool isLocalPlayerEngaged = false;
                bool isLocalPlayerKnockoutHeld = false;
                if (_activeSession != null)
                {
                    localPlayerServerId = LocalPlayerServerId(_activeSession);
                    isLocalPlayerEngaged = _activeSession.Combat.IsEngaged;
                    // A knockout during an event waits for the event to end (#1192).
                    isLocalPlayerKnockoutHeld = _activeSession.ActionService.HoldsKnockout;

                    // Shows the hits of actions whose actor is not animated this frame (off screen, no model).
                    if (!IsThumbnail) _activeSession.ActionPlayback.Update();
                }

                // The shown character's camera, then the cameras of the characters not on screen, kept up to date so a
                // switch to one shows its view at once (#322 round 2).
                var view = _view;
                bool snap = view.NeedsSnap();
                // While the screen fades out over a zone change, the view holds the last camera and player pose (#350 round 4):
                // the new zone's arrival position (S2C 0x00A) and camera only show once the screen is fully black.
                var cameraFrame = HoldPresentation(_activeSession) && _heldCameraFrame is { } held
                    ? held
                    : UpdateSessionCamera(view, _activeSession, WorldState, snap ? 0.0f : deltaSeconds, aspect);
                _heldCameraFrame = cameraFrame;
                // /campose get (#766): the view this frame is drawn with, once asked for.
                if (!IsThumbnail && _activeSession is { Locomotion: { } reportLocomotion } reportSession)
                {
                    using (GordianLog.BeginScope(reportSession.LogScope)) reportLocomotion.CameraOverride.Drawn(Camera, _view.CameraName);
                }
                Vector3 playerPos = cameraFrame.PlayerPosition;
                bool hasPlayerPos = cameraFrame.HasPlayerPosition;
                Vector3? displayPlayerPos = cameraFrame.DisplayPlayerPosition;
                if (!IsThumbnail) TickHiddenCameras(aspect);

                // Sound follows the viewport that last had focus (Phase 5H); never let it break a frame. A thumbnail has none.
                if (!IsThumbnail)
                {
                    try
                    {
                        Audio.GameAudioService.Instance.Update(this, _activeSession, Camera, deltaSeconds, ListenerIndoors(_activeSession));
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Warn(LogCategories.Audio, $"Audio update failed: {ex.Message}");
                    }
                }

                lock (_renderLock)
                {
                    if (_renderer != null)
                    {
                        // Drops the entity models nobody has used for a minute (#572), every 10 seconds across all windows.
                        // The gear part memory limit from Settings (#573) applies at that sweep.
                        if (ResourceManager is { } partBudgetResources) partBudgetResources.EntityPartBudgetBytes = (long)ViewportRenderSettings.EntityPartBudgetMb << 20;
                        _renderer.SharedResources.SweepEntityModels(ResourceManager, LiveEntities);
                        // Texture sampling from Settings and the main viewport's render scale (#743): rebinds only on a change.
                        _renderer.SharedResources.ApplyTextureSampling(ViewportRenderSettings.TextureSampling);
                        _renderer.World = _activeSession?.World ?? WorldState;
                        _renderer.EventPresentation = _activeSession?.Events.Presentation;
                        _renderer.LocalPlayerRidingPlatformId = _activeSession?.Locomotion?.RidingPlatformId ?? string.Empty;
                        _renderer.LocalPlayerDisplayHeading = cameraFrame.DisplayPlayerHeading;
                        _renderer.Furniture = _activeSession is { } roomSession ? MogHouseFurnitureScene.Build(roomSession, ResourceManager, _furnitureInstances) : null;
                        _renderer.HideSceneryAbove = _activeSession?.ActionService.Menus.MogHouseCamera.InUse == true ? MogHouseFurnitureScene.CeilingHeight : null;
                        _renderer.SoftTerrainHighlights = ViewportRenderSettings.SoftTerrainHighlights;
                        _renderer.DisableZoneBackFaceCulling = !ViewportRenderSettings.ZoneBackFaceCulling;
                        // The draw-distance preset (#606 round 4): distances, sub-pixel cull and sway range. A change
                        // re-applies the environment keyframe, whose fog (outdoors and in dungeons) scales with the preset (#653).
                        var drawPolicy = ZoneDrawPolicy.For(ViewportRenderSettings.DrawDistancePreset);
                        if (Environment.DrawDistanceMultiplier != drawPolicy.LargeMultiplier || Environment.FogDistanceMultiplier != drawPolicy.FogMultiplier) _lastVanaHour = -1f;
                        drawPolicy.ApplyTo(Environment);
                        _renderer.SubPixelCull = drawPolicy.SubPixelCull;
                        _renderer.EnableCullingTables = !ViewportRenderSettings.DrawFullZone;
                        _renderer.SwayRange = drawPolicy.SwayRange;
                        // Config > Misc. "Shadows" (High / Normal / Off) picks which actor shadows are drawn (#7 round 2).
                        if (_renderer.EntityRenderer is { } shadowRenderer && _activeSession?.ActionService.UiSettings is { } uiSettings)
                            shadowRenderer.ShadowMode = (ActorShadowMode)uiSettings.GetValue(Gordian.Engine.Ui.StockUiSettingKey.Shadows);
                        // Config "Footstep Effects" draws the footprints and foot effects or not (#40).
                        if (_activeSession?.ActionService.UiSettings is { } footSettings)
                            _renderer.EnableFootEffects = footSettings.IsOn(Gordian.Engine.Ui.StockUiSettingKey.FootstepEffects);
                    }
                    if (_renderer != null && _deviceManager.IsInitialized)
                    {
                        try
                        {
                            // Dynamic Vana'diel time and weather evaluation for 0x2F environment lighting and sky dome
                            // Only advances automatically when in live mode (_timeOfDayCycleIndex == 0); manual F10 presets are preserved.
                            if (_currentZoneGeom?.EnvironmentData != null && _timeOfDayCycleIndex == 0)
                            {
                                float vanaHour = CurrentVanaHour();
                                string activeWeather = _activeSession?.World.WeatherId ?? WorldState?.WeatherId ?? Environment.WeatherId ?? "fine";
                                // A weather change fades in over WeatherCrossFade.DurationSeconds, as retail eases it.
                                bool fading = _weatherFade.Advance(activeWeather, deltaSeconds);
                                if (fading || Math.Abs(vanaHour - _lastVanaHour) >= 0.05f)
                                {
                                    _lastVanaHour = vanaHour;
                                    _lastWeatherId = activeWeather;
                                    var kf = _weatherFade.Resolve(_currentZoneGeom.EnvironmentData, vanaHour);
                                    if (kf != null)
                                    {
                                        Environment.ApplyKeyframe(kf);
                                        Environment.SetTimeOfDay(vanaHour);
                                        _weatherFade.ApplyTo(Environment);
                                        _renderer.SkyDomeRenderer?.UpdateDome(Environment);
                                    }
                                    else
                                    {
                                        // A zone without 0x2F keyframes (Lower Delkfutt's Tower's stage zone 540) still runs its
                                        // weather's effect directories: event 36 sets weather 16, whose weat/aura holds the
                                        // crystal's column, rays and sparks (#613). Before, the weather never reached the renderer.
                                        _weatherFade.ApplyTo(Environment);
                                    }
                                }
                            }

                            // The current target flashes for a moment after it is selected (see TargetFlash).
                            if (_renderer.EntityRenderer is { } entityRenderer)
                            {
                                var actions = _activeSession?.ActionService;
                                var target = actions?.CurrentTarget;
                                // The sub-target cursor (#240) has its own anchor; the target keeps its cursor (retail capture 2026-10-11).
                                entityRenderer.SubTargetServerId = actions?.SubTargeting?.Current.ServerId ?? 0;
                                // Retail's area-of-effect range guide around the entity under the cursor (#356).
                                var subTargeting = actions?.HighlightedSubTargeting;
                                _renderer.AoeGuide = actions?.AreaOfEffect is { } guide ? (guide.Center.ServerId, guide.Radius) : null;
                                // The sub-target and the characters its circle would affect flash continuously while the cursor is up
                                // (#356 round 1), from when it opened.
                                if (!ReferenceEquals(subTargeting, _flashingSubTarget))
                                {
                                    _flashingSubTarget = subTargeting;
                                    _subTargetFlashStart = Stopwatch.GetTimestamp();
                                }
                                entityRenderer.SubTargetFlashServerIds.Clear();
                                if (subTargeting != null)
                                {
                                    entityRenderer.SubTargetFlashServerIds.Add(subTargeting.Current.ServerId);
                                    // Characters only: the monsters an enemy AoE would hit get the larger name plate, not the flash (round 2, D2).
                                    foreach (var affected in actions!.AreaOfEffectTargets())
                                        if (affected.Type != EntityType.Monster) entityRenderer.SubTargetFlashServerIds.Add(affected.ServerId);
                                }
                                entityRenderer.SubTargetFlashAmount = subTargeting != null
                                    ? TargetFlash.Continuous(Stopwatch.GetElapsedTime(_subTargetFlashStart).TotalSeconds)
                                    : 0.0f;
                                entityRenderer.TargetServerId = target?.ServerId ?? 0;
                                entityRenderer.TargetFlashAmount = target != null && actions!.TargetSelectedTimestamp != 0
                                    ? TargetFlash.Intensity(Stopwatch.GetElapsedTime(actions.TargetSelectedTimestamp).TotalSeconds)
                                    : 0.0f;
                            }

                            // Zoning (#36), worked out before the scene so this frame already hides the placeholder: black while the session connects or zones and until its zone and the player's
                            // own model are on screen.
                            if (_activeSession is { } fadeSession)
                            {
                                // An event's fade to black that its end clears at once (a home point's teleport): the black stays
                                // until the zone change takes it over (ZoneLoadingScreen.TakeOverEventBlack).
                                var scene = fadeSession.Events.Presentation.SceneColor;
                                float sceneLevel = MathF.Max(scene.X, MathF.Max(scene.Y, scene.Z));
                                if (_eventSceneBlack && sceneLevel > 0.5f) _loadingScreen.TakeOverEventBlack(Gordian.Core.World.SceneClock.Seconds);
                                _eventSceneBlack = sceneLevel < 0.02f;
                            }
                            StockUi.LoadingOpacity = _activeSession is { } loadingSession
                                ? _loadingScreen.Update(loadingSession.State, loadingSession.World.MapZoneId, loadingSession.World.EventZoneId, _loadedZoneId,
                                    Gordian.Core.World.SceneClock.Seconds, LocalPlayerModelReady(loadingSession, localPlayerServerId) && ArrivalReady(loadingSession),
                                    loadingSession.NetworkManager.ZoneLines.PendingId != null, ZoneSwapPending(loadingSession),
                                    loadingSession.World.EventZoneId != 0 && !loadingSession.Events.Presentation.TryGetCamera(out _))
                                : 0f;
                            StockUi.LoadingIndicatorVisible = _activeSession != null && _loadingScreen.IndicatorVisible;
                            StockUi.InterfaceHidden = _activeSession != null && _loadingScreen.IsLoading;
                            // No input moves the player while the screen is black for a zone change (#350, as retail).
                            if (_activeSession?.Locomotion is { } blockedLocomotion) blockedLocomotion.InputBlocked = _loadingScreen.IsLoading && _loadingScreen.Opacity >= 1f;
                            // Never the placeholder model while the screen is not fully clear (it showed during the fade), and no fade-in
                            // for what is drawn while it is black (#575).
                            var drawnWorld = WorldState;
                            if (_renderer.EntityRenderer is { } fadeEntities)
                            {
                                fadeEntities.LoadingScreenOpacity = StockUi.LoadingOpacity;
                                // Another world than the last frame's (a character switch, the return from the lobby): its
                                // entities are simply there, not fading in (#575).
                                if (!ReferenceEquals(drawnWorld, _fadeInWorld))
                                {
                                    fadeEntities.ShowWithoutFadeIn();
                                    _fadeInWorld = drawnWorld;
                                }
                                // First person looks out of the character's eyes, so its own body is not drawn (#305), except
                                // while an event's camera holds the view.
                                // A /campose pose hides it too: the posed camera usually stands where the character does (#766).
                                fadeEntities.HideLocalPlayer = (Camera.Mode == CameraMode.FirstPerson
                                    && !(_activeSession?.Events.Presentation.TryGetCamera(out _) ?? false))
                                    || _view.Posed
                                    // The Layout's view of the room has no character in it (video, #93).
                                    || _activeSession?.ActionService.Menus.MogHouseCamera.InUse == true;
                            }

                            // Tier 1: 3D Scene Pass (Terrain, Sky Dome, Cutout Foliage, Entities, Blend Water)
                            _screenshot.CollectIfReady(_deviceManager.Device!);
                            BeginPerformancePasses();
                            _renderer.Render(
                                Camera,
                                Environment,
                                sceneDeltaSeconds,
                                _deviceManager.CurrentWidth,
                                _deviceManager.CurrentHeight,
                                _presentationHeld ? HeldPoseEntities(drawnWorld, localPlayerServerId)
                                    : (_activeSession?.World ?? drawnWorld)?.EventZoneId is > 0 ? SceneZoneEntities(drawnWorld) : FrameEntities(drawnWorld),
                                ResourceManager,
                                localPlayerServerId,
                                isLocalPlayerEngaged,
                                displayPlayerPos,
                                present: false,
                                targetFramebuffer: _deviceManager.Framebuffer,
                                isLocalPlayerKnockoutHeld: isLocalPlayerKnockoutHeld);

                            EndPerformancePass(ViewportPass.Scene);
                            _screenshot.CaptureIfDue(_deviceManager.Device!, _deviceManager.Framebuffer!, uiDrawn: false);
                            // The frame's motion starts have happened: its timeline row and stamp.
                            if (capturing) capture!.AfterScene();

                            // Tier 2: Stock FFXI 2D UI Pass (gated by StockUiVisibilityState); a thumbnail shows the scene only
                            if (!IsThumbnail) RenderTier2_StockUi();
                            EndPerformancePass(ViewportPass.StockUi);

                            // Tier 3: ImGui Overlays & Addons Pass
                            if (!IsThumbnail) RenderTier3_ImGuiOverlays();
                            EndPerformancePass(ViewportPass.Overlay);
                            EndPerformanceFrame();
                            _screenshot.CaptureIfDue(_deviceManager.Device!, _deviceManager.Framebuffer!, uiDrawn: true);
                            if (capturing) capture!.CopyFrame(_deviceManager.Device!, _deviceManager.Framebuffer!);

                            // Final composite present
                            PresentFrame();
                            if (capturing) capture!.FramePresented(_deviceManager.Device!, _renderLock);
                            _lastFrameError = null;
                        }
                        catch (Exception ex)
                        {
                            // A new error is logged with where it was thrown; the same one again on the next frames, by its message.
                            bool repeated = ex.Message == _lastFrameError;
                            _lastFrameError = ex.Message;
                            GordianLog.Warn(LogCategories.Graphics, $"Frame render error: {(repeated ? ex.Message : ex.ToString())}");
                        }
                    }
                }

                var frameEnd = Stopwatch.GetTimestamp();
                double frameElapsedMs = (double)(frameEnd - frameStart) / Stopwatch.Frequency * 1000.0;
                _benchmark?.Record(frameStart, frameElapsedMs);

                frameCount++;
                if ((currentTicks - fpsLastTicks) >= Stopwatch.Frequency)
                {
                    double fps = (double)frameCount * Stopwatch.Frequency / (currentTicks - fpsLastTicks);
                    frameCount = 0;
                    fpsLastTicks = currentTicks;

                    int dc = _renderer?.DrawCalls ?? 0;
                    int vis = _renderer?.VisibleMeshes ?? 0;
                    int culled = _renderer?.CulledMeshes ?? 0;

                    GordianLog.Debug(LogCategories.Graphics, $"RenderStats: DrawCalls={dc}, VisibleMeshes={vis}, CulledMeshes={culled}, " +
                        $"OceanWaterActive={_renderer?.IsOceanWaterPlaneActive ?? false}, " +
                        $"CameraPos={Camera.Position:F1}, CameraTarget={Camera.Target:F1}, PlayerPos={playerPos:F1}, hasPlayerPos={hasPlayerPos}, " +
                        $"ZoneSubmeshCount={_renderer?.LoadedZoneSubmeshCount ?? -1}, " +
                        $"FirstSubmeshBounds=[{_renderer?.FirstSubmeshMinBounds:F1} .. {_renderer?.FirstSubmeshMaxBounds:F1}]");

                    Dispatcher.UIThread.Post(() =>
                    {
                        CurrentFps = Math.Round(fps, 1);
                        FrameTimeMs = Math.Round(frameElapsedMs, 2);
                        DrawCalls = dc;
                        VisibleMeshes = vis;
                        CulledMeshes = culled;
                    });
                }

                if (!capturing) ThrottleFrame(frameStart, mode, cancellationToken);
            }
            if (!IsThumbnail && Gordian.App.Capture.CaptureDriver.Current is { } stopped)
            {
                stopped.Release(this, _renderLock);
            }
        }

        /// <summary>
        /// One character's view in this viewport: its camera (orbit, zoom, follow height, the collision-resolved eye, free
        /// camera) and the smoothing state that feeds it. Every character logged in keeps one, updated while it is not on
        /// screen (<see cref="TickHiddenCameras"/>), so a switch shows its view where it already is instead of easing in
        /// from the previous character's camera (#322 round 2; pop-out windows already behaved so, each with its own camera).
        /// </summary>
        private sealed class SessionView
        {
            public ViewportCamera Camera { get; set; } = new();
            public TickPositionSmoother PlayerSmoother { get; } = new();
            public TickPositionSmoother OrbitSmoother { get; } = new(snapDistance: 120.0f);

            /// <summary>The local player's heading (unwrapped radians, in X), on the same tick timeline as its position (#547).</summary>
            public TickPositionSmoother HeadingSmoother { get; } = new(snapDistance: 1000.0f);
            public float LastRawHeading { get; set; }
            public float UnwrappedHeading { get; set; }
            public bool HasHeading { get; set; }

            /// <summary>The session's <c>ArrivalSettleCount</c> this view last snapped to (#350).</summary>
            public int ArrivalSettleCount { get; set; }

            /// <summary>The session's <c>ArrivalFacingCount</c> this view last snapped its orbit to (#588).</summary>
            public int ArrivalFacingCount { get; set; }

            /// <summary>Frames left in which a drawn heading or camera off the arrival heading is logged (#588).</summary>
            public int ArrivalCheckFrames { get; set; }
            public uint SmoothedPlayerServerId { get; set; }
            public float LastRawCameraYaw { get; set; }
            public float UnwrappedCameraYaw { get; set; }
            public bool HasYaw { get; set; }
            public bool FreeCamActive { get; set; }

            /// <summary>Whether the last update drew a <c>/campose</c> pose (#766): the first update after it places the camera outright.</summary>
            public bool Posed { get; set; }

            /// <summary>The camera the last update drew with, named where it was chosen, for a <c>/campose get</c> report (#766).</summary>
            public string CameraName { get; set; } = "third person";

            /// <summary>The camera mode of the last frame drawn outside the free camera (where a free camera is entered from).</summary>
            public CameraMode ViewModeBeforeFreeCam { get; set; } = CameraMode.ThirdPersonOrbital;
            public Vector3 FreeCamStart { get; set; }
            public Vector3 FreeCamControllerStart { get; set; }

            /// <summary>When the camera was last updated (0: never).</summary>
            public long LastUpdate { get; set; }

            /// <summary>
            /// Whether the next update should place the camera outright (no follow-height ease, no collision release): it
            /// has never been updated, or not for longer than <see cref="StaleAfter"/>.
            /// </summary>
            public bool NeedsSnap() => LastUpdate == 0 || Stopwatch.GetElapsedTime(LastUpdate) > StaleAfter;

            public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(0.5);
        }

        /// <summary>The camera state of the characters this viewport may show, by session.</summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<CharacterSession, SessionView> _views = new(System.Collections.Generic.ReferenceEqualityComparer.Instance);

        /// <summary>The view of a world shown without a session (offscreen tools, previews).</summary>
        private readonly SessionView _sessionlessView = new();

        /// <summary>The view drawn now: the displayed session's.</summary>
        private SessionView _view;

        private SessionView ViewFor(CharacterSession? session) =>
            session == null ? _sessionlessView : _views.GetOrAdd(session, _ => new SessionView());

        private long _lastHiddenCameraTick;

        /// <summary>How often the cameras of characters not on screen are updated.</summary>
        private static readonly TimeSpan HiddenCameraInterval = TimeSpan.FromMilliseconds(33);

        private readonly record struct CameraFrame(Vector3 PlayerPosition, bool HasPlayerPosition, Vector3? DisplayPlayerPosition, float? DisplayPlayerHeading = null);

        private static uint LocalPlayerServerId(CharacterSession session) =>
            session.LocalPlayer.ServerId != 0 ? session.LocalPlayer.ServerId : session.CharacterId;

        /// <summary>
        /// Where the first-person camera sits above the character's feet: its own model's eye level times its size scale
        /// (#305), or null (the camera's fixed eye offset) while the model has not loaded.
        /// </summary>
        private float? FirstPersonEyeHeight(WorldEntity? entity)
        {
            if (entity == null || ResourceManager is not { } resources || !resources.TryLoadEntityModel(entity, out var model) || model == null) return null;
            float size = EntityDrawScale.Of(entity, model);
            return Gordian.Engine.Animation.FirstPersonEye.HeightOf(model) * size;
        }

        /// <summary>
        /// Advances one character's camera: its player position (tick-smoothed, on a ridden lift's live height), the
        /// locomotion orbit (yaw unwrapped, tick-smoothed), lock-on aim, collision against its own zone, an event's camera
        /// or the free camera. <paramref name="deltaSeconds"/> 0 places the camera outright.
        /// </summary>
        private CameraFrame UpdateSessionCamera(SessionView view, CharacterSession? session, WorldState? world, float deltaSeconds, float aspect)
        {
            var camera = view.Camera;
            // A /campose pose (#766) holds the view; once it lets go the character's own camera is placed outright where it
            // now is (no follow-height ease or collision release from where it stood when the pose was set).
            var pose = session?.Locomotion?.CameraOverride.Pose;
            if (view.Posed && pose == null) deltaSeconds = 0.0f;
            view.Posed = pose != null;
            bool snap = deltaSeconds <= 0.0f;
            // A zone-in settled onto the floor (#350): take the new height at once rather than easing the drop into view.
            if (session?.Locomotion is { } arrivalLocomotion && arrivalLocomotion.ArrivalSettleCount != view.ArrivalSettleCount)
            {
                view.ArrivalSettleCount = arrivalLocomotion.ArrivalSettleCount;
                camera.ResetFollowHeight();
                view.PlayerSmoother.Reset();
                view.HeadingSmoother.Reset();
                view.HasHeading = false;
            }
            // A zone-in put the camera behind the player's new heading (#588): take that angle at once, no swing round.
            if (session?.Locomotion is { } facingLocomotion && facingLocomotion.ArrivalFacingCount != view.ArrivalFacingCount)
            {
                view.ArrivalFacingCount = facingLocomotion.ArrivalFacingCount;
                view.OrbitSmoother.Reset();
                view.HasYaw = false;
                // The model takes the arrival heading at once too, not eased from the previous zone's.
                view.HeadingSmoother.Reset();
                view.HasHeading = false;
                view.ArrivalCheckFrames = 300;
            }
            if (snap)
            {
                view.PlayerSmoother.Reset();
                view.OrbitSmoother.Reset();
                view.HeadingSmoother.Reset();
                view.HasYaw = false;
                view.HasHeading = false;
            }

            // The latest finished locomotion tick, read once (#547): its position, heading and orbit angles are all from
            // that tick, never a tick still running on the UI thread. One older than a few ticks (no ticks running) is not
            // used, so a server placement still shows.
            long frameNow = Stopwatch.GetTimestamp();
            var lastTick = session?.Locomotion?.LastTick;
            if (lastTick != null && Stopwatch.GetElapsedTime(lastTick.Timestamp, frameNow) > TimeSpan.FromSeconds(0.25)) lastTick = null;

            Vector3 playerPos = Vector3.Zero;
            bool hasPlayerPos = false;
            uint localPlayerServerId = 0;
            WorldEntity? cameraEntity = null;
            if (session != null)
            {
                localPlayerServerId = LocalPlayerServerId(session);
                if (localPlayerServerId != 0 && session.World.TryGetByServerId(localPlayerServerId, out var localEnt) && localEnt != null)
                {
                    playerPos = localEnt.Position;
                    hasPlayerPos = true;
                    cameraEntity = localEnt;
                }
            }
            if (!hasPlayerPos && world != null)
            {
                foreach (var ent in world.Entities)
                {
                    if (ent.Type == EntityType.Player)
                    {
                        playerPos = ent.Position;
                        hasPlayerPos = true;
                        break;
                    }
                }
            }

            if (session?.Locomotion is { } locomotion)
            {
                // The orbit angles also advance on the locomotion tick (turning, swinging in behind a runner), so
                // interpolate them too; yaw is unwrapped first so 359 -> 1 degrees never spins the long way round.
                float rawYaw = lastTick?.CameraYaw ?? locomotion.CameraYaw;
                if (!view.HasYaw)
                {
                    view.UnwrappedCameraYaw = rawYaw;
                    view.HasYaw = true;
                }
                else
                {
                    float yawStep = rawYaw - view.LastRawCameraYaw;
                    yawStep -= 360.0f * MathF.Round(yawStep / 360.0f);
                    view.UnwrappedCameraYaw += yawStep;
                }
                view.LastRawCameraYaw = rawYaw;
                var orbit = lastTick != null
                    ? view.OrbitSmoother.Update(new Vector3(view.UnwrappedCameraYaw, lastTick.CameraPitch, lastTick.CameraDistance),
                        TickSeconds(lastTick.Timestamp), TickSeconds(frameNow))
                    : view.OrbitSmoother.Update(new Vector3(view.UnwrappedCameraYaw, locomotion.CameraPitch, locomotion.EffectiveCameraDistance),
                        TickSeconds(locomotion.LastUpdateTimestamp != 0 ? locomotion.LastUpdateTimestamp : frameNow), TickSeconds(frameNow));
                camera.Yaw = orbit.X;
                camera.Pitch = orbit.Y;
                camera.Distance = orbit.Z;
                camera.Mode = locomotion.Camera.Mode;
                // Lock-on: the view turns toward the target (the zoom is in EffectiveCameraDistance above).
                locomotion.ApplyLockOnAim(camera);
            }

            // Locomotion ticks on a UI timer (irregular ~16/31 ms); interpolate between ticks so the camera and the
            // player move evenly every frame instead of in uneven jumps.
            if (localPlayerServerId != view.SmoothedPlayerServerId)
            {
                view.PlayerSmoother.Reset();
                view.HeadingSmoother.Reset();
                view.HasHeading = false;
                view.SmoothedPlayerServerId = localPlayerServerId;
            }
            float? displayHeading = null;
            if (hasPlayerPos)
            {
                // Riding a moving platform: stand on its live height this frame. The tick-smoothed height trails a
                // moving lift by a tick, which sinks the feet into it going up and floats them going down.
                string ridingId = session?.Locomotion?.RidingPlatformId ?? string.Empty;
                float? rideHeight = null;
                if (ridingId.Length > 0 && session != null)
                {
                    foreach (var platform in Gordian.Core.World.Collision.MovingPlatforms.Evaluate(
                                 session.World.Collision, session.World, session.World.Clock.GetEarthSecondsSinceEpoch(DateTime.UtcNow)))
                    {
                        if (platform.Platform.Id == ridingId) rideHeight = platform.Height;
                    }
                }

                long frameTimestamp = frameNow;
                if (lastTick != null && lastTick.PlayerServerId == localPlayerServerId && localPlayerServerId != 0)
                {
                    playerPos = view.PlayerSmoother.Update(lastTick.PlayerPosition, TickSeconds(lastTick.Timestamp), TickSeconds(frameTimestamp));

                    // The heading on the same timeline (#547): it turns on the tick, so drawn as it was the model turned in
                    // steps, ahead of its smoothed position, while the camera turned evenly.
                    float rawHeading = lastTick.PlayerHeadingRadians;
                    if (!view.HasHeading)
                    {
                        view.UnwrappedHeading = rawHeading;
                        view.HasHeading = true;
                    }
                    else
                    {
                        float headingStep = rawHeading - view.LastRawHeading;
                        headingStep -= MathF.Tau * MathF.Round(headingStep / MathF.Tau);
                        view.UnwrappedHeading += headingStep;
                    }
                    view.LastRawHeading = rawHeading;
                    displayHeading = view.HeadingSmoother.Update(new Vector3(view.UnwrappedHeading, 0f, 0f), TickSeconds(lastTick.Timestamp), TickSeconds(frameTimestamp)).X;
                    displayHeading -= MathF.Tau * MathF.Floor(displayHeading.Value / MathF.Tau);
                }
                else
                {
                    long tick = session?.Locomotion?.LastUpdateTimestamp ?? 0;
                    playerPos = view.PlayerSmoother.Update(playerPos, TickSeconds(tick != 0 ? tick : frameTimestamp), TickSeconds(frameTimestamp));
                    view.HeadingSmoother.Reset();
                    view.HasHeading = false;
                }
                if (rideHeight is { } ride) playerPos = playerPos with { Y = ride };
            }

            if (view.ArrivalCheckFrames > 0 && lastTick != null && displayHeading is { } drawn)
            {
                // #588 round 1: the camera faced the arrival heading but the character did not. Log a mismatch once.
                view.ArrivalCheckFrames--;
                static float Off(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360.0f));
                float tickDeg = lastTick.PlayerHeadingRadians * (180.0f / MathF.PI);
                float drawnDeg = drawn * (180.0f / MathF.PI);
                if (Off(drawnDeg, tickDeg) > 15.0f || Off(camera.Yaw, tickDeg) > 15.0f)
                {
                    GordianLog.Warn(LogCategories.Lifecycle, $"Zone-in view check: tick heading {tickDeg:F0}, drawn {drawnDeg:F0}, camera yaw {camera.Yaw:F0}, tick camera yaw {lastTick.CameraYaw:F0}, entity direction {(cameraEntity?.Direction ?? 0)} (wire; the others in degrees).");
                    view.ArrivalCheckFrames = 0;
                }
            }

            Vector3? displayPlayerPos = hasPlayerPos
                ? new Vector3(-playerPos.X, -playerPos.Y, playerPos.Z)
                : null;

            // The orbital camera stays in front of its zone's walls and shut doors (it pulls in rather than clipping outside).
            var cameraWorld = session?.World ?? world;
            camera.Collision = cameraWorld?.Collision;
            if (cameraWorld != null) ZoneDoors.EvaluateClosed(camera.Collision, cameraWorld, camera.ClosedDoors);
            else camera.ClosedDoors.Clear();
            // The far clip is the zone environment's draw distance, as the client's (#70).
            camera.FarClip = ZoneVisibility.GlobalDrawDistance(Environment.DrawDistance, Environment.DrawDistanceMultiplier);

            if (pose != null)
            {
                // The pose overrides every other camera, an event's included; the others keep their state for afterwards.
                camera.SetPose(pose, aspect);
                view.CameraName = "posed";
            }
            else if (session?.Events.Presentation is { } presentation && presentation.TryGetCamera(out var shot))
            {
                // An event's cutscene camera (#165) holds the view; the orbit camera keeps its state for afterwards.
                camera.SetEventView(ViewportCamera.ServerToDisplay(shot.Eye), ViewportCamera.ServerToDisplay(shot.LookAt), shot.FieldOfView, shot.Roll, aspect);
                view.CameraName = "event camera";
            }
            else if (camera.Mode == CameraMode.FreeCam && session?.Locomotion is { } freeLocomotion)
            {
                // The free camera starts outside the character on the view the player had (#551: from first person, the
                // third-person view of the same look; ViewportCamera.FreeCamEntryPose) and moves by what the controller's
                // free camera has moved since (WASD / left stick, display space), looking along the controller's free
                // camera look, which the view on screen sets on entry.
                var controllerEye = freeLocomotion.Camera.Position;
                if (!view.FreeCamActive)
                {
                    view.FreeCamActive = true;
                    float thirdPersonDistance = MathF.Max(freeLocomotion.CameraDistance, Gordian.Engine.Input.PlayerLocomotionController.FirstPersonExitDistance);
                    var entry = ViewportCamera.FreeCamEntryPose(camera, view.ViewModeBeforeFreeCam, displayPlayerPos, thirdPersonDistance);
                    view.FreeCamStart = entry.Position;
                    view.FreeCamControllerStart = controllerEye;
                    // Only the view on screen steers the controller (a thumbnail or a hidden character's view must not).
                    if (view == _view && !IsThumbnail) freeLocomotion.BeginFreeCam(entry.Pitch, entry.Yaw);
                }
                var look = freeLocomotion.FreeCamLook;
                camera.SetFreeCamPose(view.FreeCamStart + (controllerEye - view.FreeCamControllerStart), look.Pitch, look.Yaw, aspect);
                view.CameraName = "free camera";
            }
            else if (camera.Mode != CameraMode.FreeCam)
            {
                view.FreeCamActive = false;
                view.ViewModeBeforeFreeCam = camera.Mode;
                camera.FirstPersonEyeHeight = camera.Mode == CameraMode.FirstPerson ? FirstPersonEyeHeight(cameraEntity) : null;
                // The first-person eye sits behind the drawn heading (#746).
                camera.FirstPersonHeading = camera.Mode != CameraMode.FirstPerson ? null
                    : displayHeading ?? (cameraEntity != null ? cameraEntity.Direction / 256.0f * MathF.Tau : null);
                view.CameraName = camera.Mode == CameraMode.FirstPerson ? "first person" : "third person";
                if (displayPlayerPos.HasValue)
                {
                    camera.Update(displayPlayerPos.Value, camera.Pitch, camera.Yaw, camera.Distance, aspect, deltaSeconds);
                }
                else
                {
                    camera.AspectRatio = aspect;
                }
            }
            // The Mog House Layout's camera (#93) eases up from the view just worked out and back down to it.
            if (session?.ActionService.Menus is { } layoutMenus)
            {
                if (!IsThumbnail) session.UpdateMogHouseView(deltaSeconds);
                if (layoutMenus.MogHouseCamera.InUse && pose == null)
                {
                    var (eye, target, up, fov) = layoutMenus.MogHouseCamera.View(camera.Position, camera.Target, camera.ViewFieldOfView);
                    camera.SetLookAt(eye, target, up, fov);
                    view.CameraName = "Mog House layout";
                }
            }
            else
            {
                camera.AspectRatio = aspect;
            }

            // Mouse Control Type 2 runs from the character on screen toward the cursor (#1285).
            if (view == _view && !IsThumbnail)
            {
                session?.ActionService.UiPointer.SetCharacterPoint(displayPlayerPos is { } me && camera.Mode == CameraMode.ThirdPersonOrbital
                    ? camera.ScreenFraction(me + new Vector3(0.0f, Gordian.Engine.Input.PlayerLocomotionController.MouseReferenceHeight, 0.0f)) : null);
            }

            view.LastUpdate = Stopwatch.GetTimestamp();
            return new CameraFrame(playerPos, hasPlayerPos, displayPlayerPos, displayHeading);
        }

        /// <summary>
        /// Keeps the cameras of the logged-in characters not on screen moving with them (about 30 times a second), each
        /// against its own zone's collision, so a Ctrl+Tab to one shows its settled view on the first frame. Their action
        /// hits and log window sizing keep up too (#377).
        /// </summary>
        private void TickHiddenCameras(float aspect)
        {
            long now = Stopwatch.GetTimestamp();
            if (_lastHiddenCameraTick != 0 && Stopwatch.GetElapsedTime(_lastHiddenCameraTick, now) < HiddenCameraInterval) return;
            _lastHiddenCameraTick = now;
            foreach (var (session, view) in _views)
            {
                if (ReferenceEquals(session, _activeSession) || session.State != SessionState.ActiveInWorld) continue;
                try
                {
                    float delta = view.NeedsSnap() ? 0.0f : (float)Stopwatch.GetElapsedTime(view.LastUpdate, now).TotalSeconds;
                    UpdateSessionCamera(view, session, session.World, delta, aspect);
                    // #377: the hits of its actions land now (not all at once when it is shown, replaying their
                    // reactions), and its log windows keep their size, so a switch shows the character as it already is.
                    session.ActionPlayback.Update();
                    StockUi.TickHiddenLog(session);
                }
                catch (Exception ex)
                {
                    GordianLog.Debug(LogCategories.Graphics, $"Background camera update for {session.CharacterName} failed: {ex.Message}");
                }
            }
        }

        /// <summary>Starts a view for every logged-in character and forgets those that left (once a second).</summary>
        private void SyncSessionViews(System.Collections.Generic.IReadOnlyList<CharacterSession> sessions)
        {
            foreach (var session in sessions) ViewFor(session);
            foreach (var session in _views.Keys)
            {
                if (!ReferenceEquals(session, _activeSession) && !ReferenceEquals(session, _requestedSession) && !System.Linq.Enumerable.Contains(sessions, session))
                {
                    _views.TryRemove(session, out _);
                }
            }
        }

        private volatile ViewportRenderMode _renderMode = ViewportRenderMode.Full;

        /// <summary>
        /// A small live view of one background character, in a PiP deck card (#302; see <see cref="PipThumbnailControl"/>).
        /// It draws only the 3D scene, at <see cref="ViewportRenderSettings.PipThumbnailFrameRate"/>, without VSync, and
        /// leaves the game logic the main viewport already ticks for background characters (their cameras, action
        /// playback, zone preload) and the sound to it, so nothing is run or drawn twice. Set before the control is shown;
        /// its owner sets <see cref="RenderMode"/> to Background while it shows a character and Paused otherwise.
        /// </summary>
        public bool IsThumbnail { get; set; }

        private volatile bool _isMainViewport = true;

        /// <summary>
        /// Whether this is the main viewport window (#410): only it draws at the render scale from Settings; pop-out windows
        /// and PiP thumbnails draw at Native. Set by <c>ViewportWindow</c> from its view model.
        /// </summary>
        public bool IsMainViewport
        {
            get => _isMainViewport;
            set => _isMainViewport = value;
        }

        /// <summary>
        /// Gives the renderer this frame's render scale (#410) and sharpness (#742), read from Settings each frame so a change applies on the next
        /// frame, and reports the main viewport's window and scene sizes (from the last frame) for Settings' readout.
        /// </summary>
        private void ApplyRenderScale()
        {
            if (_renderer is not { } renderer) return;
            bool main = IsMainViewport && !IsThumbnail;
            renderer.RenderScale = main ? ViewportRenderSettings.EffectiveRenderScale : 1.0f;
            renderer.Sharpness = main ? ViewportRenderSettings.Sharpness : 0f;
            if (main && renderer.LastRenderSize.Width != 0)
                ViewportRenderSettings.ReportMainRenderSize(_deviceManager.CurrentWidth, _deviceManager.CurrentHeight, renderer.LastRenderSize);
        }

        /// <summary>
        /// How often this viewport draws (#301), set by its window from focus and window state
        /// (<see cref="ViewportRenderPolicy.Resolve"/>). A background window that other windows fully cover pauses too.
        /// </summary>
        public ViewportRenderMode RenderMode
        {
            get => _renderMode;
            set
            {
                if (_renderMode == value) return;
                _renderMode = value;
                GordianLog.Debug(LogCategories.Graphics, $"Viewport render mode: {value}.");
            }
        }

        private bool _swapchainVsync = true;
        private long _lastOcclusionCheck;
        private bool _surfaceCovered;
        private long _lastPreloadTick;

        /// <summary>
        /// <see cref="RenderMode"/>, paused while a background window is fully covered (checked twice a second) and while
        /// the Wayland sub-surface is unmapped (#687); on Wayland a focus target goes to the background while the
        /// compositor is not drawing it, and is paced by frame callbacks while its window is inactive (#694) and while
        /// VSync is on (#702).
        /// </summary>
        private ViewportRenderMode EffectiveRenderMode()
        {
            if (_waylandUnmapped) return ViewportRenderMode.Paused;
            var mode = WaylandRenderMode(_renderMode);
            if (mode != ViewportRenderMode.Background || !OperatingSystem.IsWindows())
            {
                _surfaceCovered = false;
                return mode;
            }
            if (_lastOcclusionCheck == 0 || Stopwatch.GetElapsedTime(_lastOcclusionCheck) >= ViewportRenderPolicy.OcclusionCheckInterval)
            {
                _lastOcclusionCheck = Stopwatch.GetTimestamp();
                bool covered = Win32OcclusionProbe.IsFullyCovered(_childHwnd);
                if (covered != _surfaceCovered) GordianLog.Debug(LogCategories.Graphics, covered ? "Viewport fully covered: paused." : "Viewport visible again.");
                _surfaceCovered = covered;
            }
            return _surfaceCovered ? ViewportRenderMode.Paused : mode;
        }

        /// <summary>
        /// Presents the frame (under the render lock). On Wayland it first asks for a frame callback, which the present's
        /// commit carries (#694; see <see cref="WaylandRenderMode"/>).
        /// </summary>
        private void PresentFrame()
        {
            if (OperatingSystem.IsLinux()) _waylandFrames?.BeforePresent();
            _deviceManager.Present();
        }

        /// <summary>
        /// The focused window presents on the vertical blank (when VSync is on); background windows and every Wayland
        /// viewport (#694, #702) never wait for it (<see cref="ViewportRenderPolicy.PresentsOnVerticalBlank"/>). A change
        /// rebuilds the swapchain, so on Wayland it is never rebuilt for VSync.
        /// </summary>
        private void UpdateSwapchainSync(ViewportRenderMode mode, bool capturing = false)
        {
            // The capturing viewport paces itself at 30 fps and never waits for the vertical blank.
            bool vsync = !capturing && ViewportRenderPolicy.PresentsOnVerticalBlank(mode, ViewportRenderSettings.VsyncEnabled, _presentsToWayland);
            if (vsync == _swapchainVsync) return;
            _swapchainVsync = vsync;
            lock (_renderLock)
            {
                try
                {
                    _deviceManager.SyncToVerticalBlank = vsync;
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Graphics, $"Could not change VSync: {ex.Message}");
                }
            }
        }

        /// <summary>The game logic a paused viewport still runs: zone loads, action playback, the cameras and sound.</summary>
        private void TickWhilePaused(float deltaSeconds)
        {
            CheckAndLoadPendingZone();
            if (IsThumbnail) return;
            var session = _activeSession;
            session?.ActionPlayback.Update();
            float aspect = Math.Max(0.1f, (float)_deviceManager.CurrentWidth / Math.Max(1, _deviceManager.CurrentHeight));
            try
            {
                var view = _view;
                UpdateSessionCamera(view, session, WorldState, view.NeedsSnap() ? 0.0f : deltaSeconds, aspect);
                TickHiddenCameras(aspect);
            }
            catch (Exception ex)
            {
                GordianLog.Debug(LogCategories.Graphics, $"Paused camera update failed: {ex.Message}");
            }
            if (Lobby != null || HoldBlack)
            {
                SilenceWorldAudio(deltaSeconds, Lobby);
                return;
            }
            try
            {
                Audio.GameAudioService.Instance.Update(this, session, Camera, deltaSeconds, ListenerIndoors(session, paused: true));
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Audio, $"Audio update failed: {ex.Message}");
            }
        }

        /// <summary>The entities of every logged-in character's world, whose models the entity model sweep keeps (#572).</summary>
        private static System.Collections.Generic.IEnumerable<WorldEntity> LiveEntities()
        {
            foreach (var session in SessionRegistry.Default.ActiveSessions)
            {
                foreach (var entity in session.World.GetAllEntities()) yield return entity;
            }
        }

        /// <summary>Keeps the zones of the logged-in characters resident on the GPU (#322), checked once a second.</summary>
        private void PreloadSessionZones()
        {
            if (_lastPreloadTick != 0 && Stopwatch.GetElapsedTime(_lastPreloadTick).TotalSeconds < 1.0) return;
            _lastPreloadTick = Stopwatch.GetTimestamp();
            try
            {
                var sessions = SessionRegistry.Default.ActiveSessions;
                SyncSessionViews(sessions);
                _renderer?.SharedResources.Zones.PreloadSessionZones(ResourceManager, sessions);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Graphics, $"Zone preload check failed: {ex.Message}");
            }
        }

        /// <summary>Waits out the rest of the frame: a 1 ms yield at full rate, the frame callback when paced (#694), the background frame interval otherwise.</summary>
        private void ThrottleFrame(long frameStart, ViewportRenderMode mode, CancellationToken cancellationToken)
        {
            if (mode == ViewportRenderMode.Paced)
            {
                WaitForFrameCallback(frameStart, cancellationToken);
                return;
            }
            if (mode == ViewportRenderMode.Full)
            {
                // If VSync is off or running faster than display, yield slightly
                Thread.Sleep(1);
                return;
            }
            int rate = IsThumbnail ? ViewportRenderSettings.PipThumbnailFrameRate : ViewportRenderSettings.BackgroundFrameRate;
            WaitForNextFrame(frameStart, ViewportRenderPolicy.FrameInterval(rate), cancellationToken);
        }

        private static void WaitForNextFrame(long frameStart, TimeSpan interval, CancellationToken cancellationToken)
        {
            var remaining = interval - Stopwatch.GetElapsedTime(frameStart);
            if (remaining <= TimeSpan.Zero)
            {
                Thread.Sleep(1);
                return;
            }
            cancellationToken.WaitHandle.WaitOne(remaining);
        }

        /// <summary>
        /// The stock FFXI 2D HUD (Tier 2): layout, visibility and resources.
        /// </summary>
        public StockUiHud StockUi { get; } = new();

        private readonly System.Collections.Generic.List<FurnitureInstance> _furnitureInstances = new();

        private readonly Gordian.Engine.Ui.ZoneLoadingScreen _loadingScreen = new();

        /// <summary>Whether the active session's event had the scene faded to black last frame.</summary>
        private bool _eventSceneBlack;

        /// <summary>
        /// Whether the session's own character is in the world with a model that loads (its look has arrived): until then
        /// the entity renderer would draw the placeholder model, so the loading screen stays black (#36).
        /// </summary>
        /// <summary>
        /// Whether the zone-in has settled (#350): the player stands on the new zone's floor and the camera follows it, so
        /// the fade-in shows no drop or camera jump. A zone without a collision mesh (its geometry loaded and still none)
        /// has nothing to settle on.
        /// </summary>
        private static bool ArrivalReady(CharacterSession session) =>
            session.Locomotion is not { } locomotion || locomotion.ArrivalReady || session.World.Collision == null;

        private bool LocalPlayerModelReady(CharacterSession session, uint localPlayerServerId)
        {
            if (localPlayerServerId == 0 || !session.World.TryGetByServerId(localPlayerServerId, out var player) || player == null) return false;
            return ResourceManager is { } resources && resources.TryLoadEntityModel(player, out var model) && model != null;
        }
        private volatile Gordian.Engine.Ui.Lobby.LobbyController? _lobby;
        private LobbyFrameRenderer? _lobbyRenderer;
        private readonly Gordian.Engine.Ui.Lobby.LobbyPreview _lobbyPreview = new();

        /// <summary>The character lobby to draw instead of the session's scene, or null (#32).</summary>
        public Gordian.Engine.Ui.Lobby.LobbyController? Lobby
        {
            get => _lobby;
            set => _lobby = value;
        }

        /// <summary>
        /// Draws a black screen instead of the scene while no lobby is set (a Log Out returning to the character select
        /// screen, #32).
        /// </summary>
        public bool HoldBlack
        {
            get => _holdBlack;
            set => _holdBlack = value;
        }
        private volatile bool _holdBlack;

        /// <summary>How long the lobby takes to fade in from black when it appears (seconds).</summary>
        public const float LobbyFadeInSeconds = 0.5f;

        /// <summary>The lobby being drawn and when it first was (render thread only), for its fade in.</summary>
        private Gordian.Engine.Ui.Lobby.LobbyController? _lobbyShown;
        private long _lobbyShownAt;

        /// <summary>
        /// The lobby and the black screen of a Log Out show no world, so the last zone's music, ambience and sounds stop
        /// there (#368) when this viewport is the one heard; before, the render loop skipped the audio update on those
        /// frames and the zone music played on in the character select screen. The lobby's screens play the title music
        /// (#378) until a character is chosen.
        /// </summary>
        private void SilenceWorldAudio(float deltaSeconds, Gordian.Engine.Ui.Lobby.LobbyController? lobby)
        {
            try
            {
                bool titleMusic = lobby is { Screen: not (Gordian.Engine.Ui.Lobby.LobbyScreen.Entering or Gordian.Engine.Ui.Lobby.LobbyScreen.Closed) };
                Audio.GameAudioService.UpdateWithoutWorld(this, Camera, deltaSeconds, titleMusic);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Audio, $"Audio update failed: {ex.Message}");
            }
        }

        private void RenderBlackFrame()
        {
            lock (_renderLock)
            {
                var gd = _deviceManager.Device;
                var framebuffer = _deviceManager.Framebuffer;
                if (gd == null || framebuffer == null || !_deviceManager.IsInitialized) return;
                try
                {
                    _blackCommands ??= gd.ResourceFactory.CreateCommandList();
                    FrameRecording.Begin(gd, _blackCommands, ref _blackRecording);
                    _blackCommands.SetFramebuffer(framebuffer);
                    _blackCommands.ClearColorTarget(0, RgbaFloat.Black);
                    FrameRecording.End(_blackCommands, ref _blackRecording);
                    gd.SubmitCommands(_blackCommands);
                    PresentFrame();
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Graphics, $"Black frame render error: {ex.Message}");
                }
            }
        }
        private CommandList? _blackCommands;
        /// <summary>Whether <c>_blackCommands</c> is recording: still true after a frame threw before ending it (<see cref="FrameRecording"/>).</summary>
        private bool _blackRecording;

        /// <summary>The viewport's size in rendering-surface pixels (for the lobby's mouse hit tests).</summary>
        public (uint Width, uint Height) SurfaceSize => (_deviceManager.CurrentWidth, _deviceManager.CurrentHeight);

        private void RenderLobbyFrame(Gordian.Engine.Ui.Lobby.LobbyController lobby, float deltaSeconds)
        {
            lock (_renderLock)
            {
                var gd = _deviceManager.Device;
                var framebuffer = _deviceManager.Framebuffer;
                if (gd == null || framebuffer == null || !_deviceManager.IsInitialized) return;
                try
                {
                    _lobbyRenderer ??= new LobbyFrameRenderer(gd, framebuffer.OutputDescription);
                    long now = Stopwatch.GetTimestamp();
                    if (!ReferenceEquals(_lobbyShown, lobby))
                    {
                        _lobbyShown = lobby;
                        _lobbyShownAt = now;
                    }
                    float brightness = Math.Min(1f, (float)Stopwatch.GetElapsedTime(_lobbyShownAt, now).TotalSeconds / LobbyFadeInSeconds);
                    BeginPerformancePasses();
                    uint width = _deviceManager.CurrentWidth, height = _deviceManager.CurrentHeight;
                    // Behind the windows (#552), drawn by the zone renderer first: the title fly-through on the title menu, the
                    // stage (LobbyStage) under the character on select, delete and creation.
                    LobbySceneLayer scene;
                    if (Gordian.Engine.Ui.Lobby.LobbyStage.Shows(lobby))
                    {
                        bool stageDrawn = UpdateStageScene(lobby, deltaSeconds);
                        if (stageDrawn) RenderStageZone(lobby, framebuffer, width, height, deltaSeconds);
                        scene = new LobbySceneLayer(Flythrough: true, Drawn: stageDrawn, Tint: Vector3.One);
                    }
                    else
                    {
                        var title = UpdateTitleScene(lobby, deltaSeconds, out bool sceneDrawn);
                        if (title != null && sceneDrawn) RenderTitleZone(title, framebuffer, width, height, deltaSeconds);
                        scene = title == null ? default
                            : new LobbySceneLayer(Flythrough: true, Drawn: sceneDrawn, Tint: sceneDrawn ? title.Presentation.SceneColor : Vector3.Zero);
                    }
                    _lobbyRenderer.Render(lobby, _lobbyPreview, _renderer?.EntityRenderer, ResourceManager, framebuffer,
                        width, height, deltaSeconds, brightness, scene);
                    EndPerformancePass(ViewportPass.Scene);
                    RenderTier3_ImGuiOverlays();
                    EndPerformancePass(ViewportPass.Overlay);
                    EndPerformanceFrame();
                    PresentFrame();
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Graphics, $"Lobby frame render error: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Tier 2: Stock FFXI 2D UI render pass, drawn in screen space over the finished 3D scene.
        /// </summary>
        /// <summary>This frame's entities while an event shows another zone (render thread only).</summary>
        private readonly System.Collections.Generic.List<WorldEntity> _sceneZoneEntities = new();

        /// <summary>The drawn world's entities, refilled each frame into one list (#724); null without a world.</summary>
        private System.Collections.Generic.List<WorldEntity>? FrameEntities(WorldState? world)
        {
            if (world == null) return null;
            world.GetAllEntities(_frameEntities);
            return _frameEntities;
        }

        private readonly System.Collections.Generic.List<WorldEntity> _frameEntities = new();

        /// <summary>
        /// The entities drawn while an event shows another zone (0x34 / 0x35): only those the event has placed. Retail deletes
        /// every actor when it opens the zone and the scene places its own again (Lower Jeuno event 70 stands seven NPCs in
        /// Ru'Lude Gardens, #197); the Windurst intros place none and show only camera shots.
        /// </summary>
        /// <summary>
        /// The Vana'diel hour now for the displayed scene: the active session's (its server clock, or an event's stopped
        /// clock), else the shown world's clock, else the local clock (no session: lobby, previews).
        /// </summary>
        private float CurrentVanaHour()
        {
            DateTime now = DateTime.UtcNow;
            if (_activeSession is { } session) return session.World.GetTimeOfDayHours(now);
            return WorldState?.Clock.GetTimeOfDayHours(now) ?? VanaTime.GetTimeOfDayHours(now);
        }

        /// <summary>
        /// While the pose is held (<see cref="HoldPresentation"/>), only the local player is drawn: the old zone's actors are
        /// gone with S2C 0x00B and the next zone's, at that zone's coordinates, must not appear in the old scene.
        /// </summary>
        private System.Collections.Generic.List<WorldEntity> HeldPoseEntities(WorldState? world, uint localPlayerServerId)
        {
            _sceneZoneEntities.Clear();
            if (world != null && localPlayerServerId != 0 && world.TryGetByServerId(localPlayerServerId, out var local) && local != null) _sceneZoneEntities.Add(local);
            return _sceneZoneEntities;
        }

        private System.Collections.Generic.List<WorldEntity> SceneZoneEntities(WorldState? world)
        {
            _sceneZoneEntities.Clear();
            if (world == null) return _sceneZoneEntities;
            foreach (var entity in world.Entities)
            {
                if (entity.EventPose != null) _sceneZoneEntities.Add(entity);
            }
            return _sceneZoneEntities;
        }

        private void RenderTier2_StockUi()
        {
            var gd = _deviceManager.Device;
            var framebuffer = _deviceManager.Framebuffer;
            if (_stockUiRenderer == null || gd == null || framebuffer == null) return;
            StockUi.EnsureLoading(ResourceManager);
            uint width = _deviceManager.CurrentWidth, height = _deviceManager.CurrentHeight;
            var viewProjection = Camera.ViewMatrix * Camera.ProjectionMatrix;
            Vector2? cursor = _renderer?.EntityRenderer?.TargetAnchor is { } anchor
                ? ProjectToScreen(anchor, viewProjection, width, height, gd.IsClipSpaceYInverted)
                : null;
            Vector2? subCursor = _renderer?.EntityRenderer?.SubTargetAnchor is { } subAnchor
                ? ProjectToScreen(subAnchor, viewProjection, width, height, gd.IsClipSpaceYInverted)
                : null;
            _namePlateAnchors.Clear();
            if (_renderer?.EntityRenderer is { } entities)
            {
                foreach (var overhead in entities.OverheadAnchors)
                {
                    if (ProjectToScreen(overhead.Point, viewProjection, width, height, gd.IsClipSpaceYInverted, out float depth) is { } screen)
                    {
                        _namePlateAnchors.Add(new NamePlateAnchor(overhead.ServerId, screen, depth,
                            NamePlateClipDepth(overhead.Point, viewProjection)));
                    }
                }
            }
            // The camera works in display space (-x, -y, z): world east is -X there (#485's compass turns with the view).
            // The Layout looks straight down with north at the top (#93).
            bool layoutView = _activeSession?.ActionService.Menus.MogHouseCamera.InUse == true;
            StockUi.CameraBearing = Gordian.Engine.Ui.StockUiCompass.BearingOf(layoutView ? 0f : -Camera.Forward.X, layoutView ? 1f : Camera.Forward.Z);
            StockUi.ViewProjection = Camera.ViewProjectionMatrix;
            StockUi.DisplayScale = _displayScale;
            StockUi.Render(_stockUiRenderer, _activeSession, framebuffer, width, height, cursor, _namePlateAnchors, subCursor);
            if (StockUi.PointerHidden && !_pointerWasHidden)
            {
                // Cancel hid the pointer (#605): take the cursor away now, not at the next mouse message.
                var hwnd = _childHwnd;
                Dispatcher.UIThread.Post(() =>
                {
                    if (OperatingSystem.IsWindows()) Win32ChildWindowHelper.RefreshCursor(hwnd);
                    CursorRefreshRequested?.Invoke();
                });
            }
            _pointerWasHidden = StockUi.PointerHidden;
        }

        private bool _pointerWasHidden;

        /// <summary>Raised on the UI thread when the viewport's cursor should be picked again without a mouse move (#605).</summary>
        public event Action? CursorRefreshRequested;

        private readonly System.Collections.Generic.List<NamePlateAnchor> _namePlateAnchors = new();

        /// <summary>Yalms toward the camera a name plate's depth is taken, so its own entity's head does not cut it.</summary>
        private const float NamePlateDepthBias = 0.5f;

        /// <summary>
        /// The depth-buffer value of a name plate (clip z / w, the 3D pass's convention), taken
        /// <see cref="NamePlateDepthBias"/> nearer the camera than the overhead point.
        /// </summary>
        private float NamePlateClipDepth(Vector3 point, Matrix4x4 viewProjection)
        {
            var toCamera = Camera.Position - point;
            float distance = toCamera.Length();
            if (distance > NamePlateDepthBias) point += toCamera * (NamePlateDepthBias / distance);
            var clip = Vector4.Transform(new Vector4(point, 1.0f), viewProjection);
            return clip.W > 0.0001f ? Math.Clamp(clip.Z / clip.W, 0.0f, 1.0f) : 0.0f;
        }

        /// <summary>
        /// Screen pixel of a display-space point (null behind the camera), matching the 3D pass's clip space.
        /// </summary>
        internal static Vector2? ProjectToScreen(Vector3 point, Matrix4x4 viewProjection, uint width, uint height, bool clipSpaceYInverted) =>
            ProjectToScreen(point, viewProjection, width, height, clipSpaceYInverted, out _);

        /// <summary>
        /// As <see cref="ProjectToScreen(Vector3, Matrix4x4, uint, uint, bool)"/>, with the point's view depth (clip W).
        /// </summary>
        internal static Vector2? ProjectToScreen(Vector3 point, Matrix4x4 viewProjection, uint width, uint height, bool clipSpaceYInverted, out float depth)
        {
            Vector4 clip = Vector4.Transform(new Vector4(point, 1.0f), viewProjection);
            depth = clip.W;
            if (clip.W <= 0.0001f) return null;
            float x = clip.X / clip.W, y = clip.Y / clip.W;
            return new Vector2((x * 0.5f + 0.5f) * width, (clipSpaceYInverted ? y * 0.5f + 0.5f : 0.5f - y * 0.5f) * height);
        }

        /// <summary>
        /// Sets a specific time-of-day environment preset (day, dusk, night, overcast, live) or evaluates from 0x2F keyframes.
        /// </summary>
        public void SetTimeOfDayPreset(string preset)
        {
            string currentWeather = Environment.WeatherId ?? "fine";
            string p = (preset ?? string.Empty).Trim().ToLowerInvariant();

            if (p == "live")
            {
                _timeOfDayCycleIndex = 0;
                if (_currentZoneGeom?.EnvironmentData != null)
                {
                    float vanaHour = CurrentVanaHour();
                    var kf = _currentZoneGeom.EnvironmentData.Interpolate(vanaHour, currentWeather);
                    if (kf != null)
                    {
                        Environment.ApplyKeyframe(kf);
                        Environment.SetTimeOfDay(vanaHour);
                        _weatherFade.Reset(currentWeather);
                        _weatherFade.ApplyTo(Environment);
                        _lastVanaHour = vanaHour;
                        _lastWeatherId = currentWeather;
                        _renderer?.SkyDomeRenderer?.UpdateDome(Environment);
                        GordianLog.Info(LogCategories.Graphics, $"Returned to live Vana'diel time ({vanaHour:F1}, weather={currentWeather}).");
                        return;
                    }
                }
                Environment = ZoneEnvironmentSettings.CreateDay();
                Environment.WeatherId = currentWeather;
                _renderer?.SkyDomeRenderer?.UpdateDome(Environment);
                return;
            }

            float targetHour = p switch
            {
                "day" => 12.0f,
                "dusk" or "sunset" => 18.0f,
                "night" or "midnight" => 0.0f,
                "overcast" or "cloudy" => 12.0f,
                _ => float.TryParse(p, out float h) ? h : 12.0f
            };
            string targetWeather = (p is "overcast" or "cloudy") ? "clod" : currentWeather;

            if (_currentZoneGeom?.EnvironmentData != null)
            {
                var kf = _currentZoneGeom.EnvironmentData.Interpolate(targetHour, targetWeather);
                if (kf != null)
                {
                    Environment.ApplyKeyframe(kf);
                    Environment.SetTimeOfDay(targetHour);
                    _weatherFade.Reset(targetWeather);
                    _weatherFade.ApplyTo(Environment);
                    _lastVanaHour = targetHour;
                    _lastWeatherId = targetWeather;
                    _renderer?.SkyDomeRenderer?.UpdateDome(Environment);
                    GordianLog.Info(LogCategories.Graphics, $"Applied 0x2F environment for preset '{p}' (hour={targetHour:F1}, weather={targetWeather}).");
                    return;
                }
            }

            // Fallback presets if the zone has no 0x2F environment data
            Environment = p switch
            {
                "day" => ZoneEnvironmentSettings.CreateDay(),
                "dusk" or "sunset" => ZoneEnvironmentSettings.CreateDusk(),
                "night" or "midnight" => ZoneEnvironmentSettings.CreateNight(),
                "overcast" or "cloudy" => ZoneEnvironmentSettings.CreateOvercast(),
                _ => ZoneEnvironmentSettings.CreateDay()
            };
            Environment.WeatherId = targetWeather;
            _lastWeatherId = targetWeather;
            _renderer?.SkyDomeRenderer?.UpdateDome(Environment);
            GordianLog.Info(LogCategories.Graphics, $"Switched fallback time of day to {preset} (weather={targetWeather}).");
        }

        /// <summary>
        /// Cycles through time-of-day presets (Day -> Dusk -> Night -> Overcast -> Live).
        /// </summary>
        public void CycleTimeOfDay()
        {
            _timeOfDayCycleIndex = (_timeOfDayCycleIndex + 1) % 5;
            switch (_timeOfDayCycleIndex)
            {
                case 1:
                    SetTimeOfDayPreset("day");
                    break;
                case 2:
                    SetTimeOfDayPreset("dusk");
                    break;
                case 3:
                    SetTimeOfDayPreset("night");
                    break;
                case 4:
                    SetTimeOfDayPreset("overcast");
                    break;
                default:
                    SetTimeOfDayPreset("live");
                    break;
            }
        }

        /// <summary>
        /// Cycles through active weather presets (fine [Clear] -> suny [Sunshine] -> clod [Clouds] -> mist [Fog]).
        /// </summary>
        public void CycleWeather()
        {
            string current = Environment.WeatherId ?? "fine";
            string next = current switch
            {
                "fine" => "suny",
                "suny" => "clod",
                "clod" => "mist",
                _ => "fine"
            };
            SetWeather(next);
        }

        /// <summary>
        /// Sets a specific weather preset ("fine", "suny", "clod", "mist") and updates environment lighting and sky layers.
        /// </summary>
        public void SetWeather(string weatherId)
        {
            Environment.WeatherId = weatherId;
            if (WorldState != null)
            {
                WorldState.WeatherId = weatherId;
            }
            _lastWeatherId = weatherId;
            _weatherFade.Reset(weatherId);
            Environment.PreviousWeatherId = null;
            Environment.WeatherBlend = 1.0f;
            if (_renderer?.LoadedZone?.EnvironmentData != null)
            {
                float vanaHour = CurrentVanaHour();
                var kf = _renderer.LoadedZone.EnvironmentData.Interpolate(vanaHour, weatherId);
                if (kf != null)
                {
                    Environment.ApplyKeyframe(kf);
                    Environment.SetTimeOfDay(vanaHour);
                    _renderer?.SkyDomeRenderer?.UpdateDome(Environment);
                }
            }
            GordianLog.Info(LogCategories.Graphics, $"Switched weather to {weatherId}.");
        }

        /// <summary>
        /// Toggles distance fog on/off for the active 3D environment.
        /// </summary>
        public void ToggleFog()
        {
            Environment.FogEnabled = !Environment.FogEnabled;
            GordianLog.Info(LogCategories.Graphics, $"Distance fog {(Environment.FogEnabled ? "enabled" : "disabled")}.");
        }

        /// <summary>
        /// Toggles base sea-level ocean water plane rendering on/off.
        /// </summary>
        public void ToggleOceanWater()
        {
            if (_renderer != null)
            {
                _renderer.EnableOceanWaterPlane = !_renderer.EnableOceanWaterPlane;
                GordianLog.Info(LogCategories.Graphics, $"Ocean water plane {(_renderer.EnableOceanWaterPlane ? "enabled" : "disabled")}.");
            }
        }

        /// <summary>
        /// Toggles zone back-face culling in every viewport window (Ctrl+Shift+F9, #45): off draws every zone mesh
        /// double-sided, to tell a face GordianXI culls wrongly from geometry retail leaves open too.
        /// </summary>
        public void ToggleZoneBackFaceCulling()
        {
            ViewportRenderSettings.ZoneBackFaceCulling = !ViewportRenderSettings.ZoneBackFaceCulling;
            GordianLog.Info(LogCategories.Graphics, $"Zone back-face culling {(ViewportRenderSettings.ZoneBackFaceCulling ? "enabled" : "disabled (every zone mesh double-sided)")}.");
        }

        /// <summary>
        /// Toggles the cutscene post-process (the scene routines' blur and cross-dissolve, #205) on/off.
        /// </summary>
        public void TogglePostProcess()
        {
            if (_renderer != null)
            {
                _renderer.EnablePostProcess = !_renderer.EnablePostProcess;
                GordianLog.Info(LogCategories.Graphics, $"Cutscene post-process (blur, cross-dissolve) {(_renderer.EnablePostProcess ? "enabled" : "disabled")}.");
            }
        }

        // Right-click-drag camera look and wheel zoom are NOT handled here. On Windows this
        // control's rendering surface is a real native Win32 child window (see
        // Win32ChildWindowHelper), so the OS delivers its mouse messages directly to that child
        // HWND rather than through Avalonia's routed-event tree - Avalonia InputElement pointer
        // overrides on this control never actually fire. Camera look/zoom is instead driven by
        // ViewportWindow's own pointer handlers feeding the shared InputState bus, consumed by
        // PlayerLocomotionController - the same architecture keyboard movement already uses.
    }
}

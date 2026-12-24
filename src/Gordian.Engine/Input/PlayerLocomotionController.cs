// src/Gordian.Engine/Input/PlayerLocomotionController.cs
// Clean-room player locomotion and camera control loop for GordianXI.
// FFXI coordinate space specifications: 0=East (+X), 64=South (-Z), 128=West (-X), 192=North (+Z).

using System;
using System.Collections.Generic;
using Gordian.Core.Profiles;
using System.Numerics;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Engine.Graphics;
using Gordian.Core.World;
using Gordian.Core.World.Collision;

namespace Gordian.Engine.Input
{
    /// <summary>
    /// Coordinates continuous keyboard and mouse input evaluation, updating player
    /// locomotion, orientation, speed, and 3D camera angles in real time.
    /// </summary>
    public sealed class PlayerLocomotionController
    {
        private readonly InputState _inputState;
        private readonly WorldState _world;
        private readonly LocalPlayerState _localPlayer;
        private readonly PlayerActionService? _actionService;
        private readonly ViewportCamera _camera = new();
        private InputProfile _profile;

        public ViewportCamera Camera => _camera;

        /// <summary>
        /// The character's <c>/campose</c> override (#766). While it holds a pose the camera takes no input (look, zoom,
        /// view changes, the lock-on swing and the follow behind a runner all wait), so turning it off shows the view the
        /// character had; movement keeps driving the character, in the free camera too.
        /// </summary>
        public CameraPoseOverride CameraOverride { get; } = new();

        public CameraMode CameraMode
        {
            get => _camera.Mode;
            set
            {
                var previous = _camera.Mode;
                // The free camera remembers the view it was entered from, for the zoom that is saved meanwhile (#550).
                if (value == CameraMode.FreeCam && previous != CameraMode.FreeCam) _modeBeforeFreeCam = previous;
                if (value != CameraMode.FreeCam) lock (_freeCamLock) _pendingFreeCamLook = null;
                // First person starts a little below level, as retail's does (#746); the orbit pitch comes back with third person.
                if (value == CameraMode.FirstPerson && previous != CameraMode.FirstPerson)
                {
                    if (previous == CameraMode.ThirdPersonOrbital) _orbitPitchBeforeFirstPerson = CameraPitch;
                    CameraPitch = FirstPersonPitch;
                }
                else if (previous == CameraMode.FirstPerson && value == CameraMode.ThirdPersonOrbital)
                {
                    CameraPitch = _orbitPitchBeforeFirstPerson;
                }
                _camera.Mode = value;
            }
        }

        private readonly object _freeCamLock = new();
        private (float Pitch, float Yaw)? _pendingFreeCamLook;

        /// <summary>
        /// Starts the free camera looking along <paramref name="pitch"/> / <paramref name="yaw"/> (degrees,
        /// <see cref="ViewportCamera.FreeCamForward"/>): the viewport works out where the free camera opens
        /// (<see cref="ViewportCamera.FreeCamEntryPose"/>, #551) and hands its look here, since the free camera's pitch tilts
        /// the other way to first person's and a lock-on view looks off the orbit yaw. Thread-safe (the viewport renders on
        /// its own thread); the next input tick takes it, and <see cref="FreeCamLook"/> reports it until then.
        /// </summary>
        public void BeginFreeCam(float pitch, float yaw)
        {
            if (_camera.Mode != CameraMode.FreeCam) return;
            lock (_freeCamLock) _pendingFreeCamLook = (Math.Clamp(pitch, -80.0f, 80.0f), NormalizeDegrees(yaw));
        }

        /// <summary>The free camera's look (pitch, yaw in degrees): one <see cref="BeginFreeCam"/> asked for, else the controller's.</summary>
        public (float Pitch, float Yaw) FreeCamLook
        {
            get
            {
                lock (_freeCamLock) return _pendingFreeCamLook ?? (CameraPitch, CameraYaw);
            }
        }

        private CameraMode _modeBeforeFreeCam = CameraMode.ThirdPersonOrbital;
        private float _orbitPitchBeforeFirstPerson = DefaultCameraPitch;

        /// <summary>The third-person camera's pitch at start and after Reset Camera (Home), in degrees above its target.</summary>
        public const float DefaultCameraPitch = 15.0f;

        /// <summary>
        /// The first-person view's pitch on entering first person and after Reset Camera (Home), in degrees (negative looks
        /// down): retail settles 2.9 degrees below level in both cases (#746, LSB 2026-12-07, Elvaan M). Retail also eases
        /// the pitch in over about a second and springs a keyboard look back to it; GordianXI keeps the look where it is left.
        /// </summary>
        public const float FirstPersonPitch = -2.9f;

        public void ToggleCameraMode()
        {
            CameraMode = CameraMode switch
            {
                CameraMode.ThirdPersonOrbital => CameraMode.FirstPerson,
                CameraMode.FirstPerson => CameraMode.FreeCam,
                CameraMode.FreeCam => CameraMode.ThirdPersonOrbital,
                _ => CameraMode.ThirdPersonOrbital
            };
        }

        public void ToggleFreeCam()
        {
            CameraMode = CameraMode == CameraMode.FreeCam
                ? CameraMode.ThirdPersonOrbital
                : CameraMode.FreeCam;
        }

        /// <summary>
        /// Rate at which camera-relative input turns the character toward the input direction, instead of snapping.
        /// </summary>
        private const float FacingTurnSpeedDegreesPerSec = 720.0f;

        /// <summary>
        /// Fraction per second of the remaining gap by which the orbital camera swings in behind a character running with
        /// camera-relative input in any direction but straight back, by the gap in degrees. Because the input direction is
        /// camera-relative, the gap holds at the input's angle and the swing curves the run into a circle when held, as in
        /// the legacy client. Measured in retail as the steady swing of a held run: forward plus left (gap 45) closes a circle
        /// in about 11.75 s, 30.6 degrees/s; left alone (gap 90) swings 49 degrees/s; back-left (gap 135) 89.5 degrees/s
        /// (#1085: retail on LSB, 2026-12-11, West Ronfaure, headings after 2, 4 and 6 s holds). Between them the rate is
        /// interpolated; a smaller gap uses the 45-degree rate and a larger one the 135-degree rate.
        /// </summary>
        private static readonly (float GapDegrees, float Rate)[] CameraFollowRates =
        {
            (45f, 30.6f / 45f),
            (90f, 49f / 90f),
            (135f, 89.5f / 135f),
        };

        /// <summary>
        /// The camera swings in behind a camera-relative run only while the stick (or the movement keys) points less than
        /// this many degrees off straight ahead (#1085). Retail swung behind back-left (135) and held still for straight
        /// back (180); this line halfway between is estimated (keys give only 135 and 180; a pad pulled almost straight back
        /// is unchecked), so a pad's slight drift off straight back doesn't spin the view at the 135-degree rate.
        /// </summary>
        private const float CameraFollowMaxStickDegrees = 157.5f;

        /// <summary>The <see cref="CameraFollowRates"/> rate for a gap of <paramref name="gapDegrees"/> (either side).</summary>
        private static float CameraFollowRate(float gapDegrees)
        {
            float gap = MathF.Abs(gapDegrees);
            var rates = CameraFollowRates;
            if (gap <= rates[0].GapDegrees) return rates[0].Rate;
            for (int i = 1; i < rates.Length; i++)
            {
                if (gap <= rates[i].GapDegrees)
                {
                    float t = (gap - rates[i - 1].GapDegrees) / (rates[i].GapDegrees - rates[i - 1].GapDegrees);
                    return rates[i - 1].Rate + (t * (rates[i].Rate - rates[i - 1].Rate));
                }
            }
            return rates[^1].Rate;
        }

        private bool _cameraYawInputThisFrame;

        /// <summary>
        /// Camera View's Chase Cam (#1285): the camera swings in behind a run by this fraction of the remaining gap per second,
        /// at every angle, two to three times Normal's <see cref="CameraFollowRates"/>. Measured on retail (local LSB, 2026-12-15,
        /// West Ronfaure at -120, -60, 225, keys held 4 s): W+A 67 degrees/s, A alone 143, S+A 205, against Normal's 54 for A.
        /// </summary>
        public const float ChaseCameraFollowRate = 1.53f;

        /// <summary>
        /// Chase Cam's swing runs out after the character stops instead of ending with the run (#1285: retail's camera went on
        /// turning after A was let go, slowing with about the 0.4 s time constant its start has, and never past the heading;
        /// Normal's stayed beside the character). Standing still the view stays where the player puts it, in retail too.
        /// </summary>
        private void CoastChaseCamera(float dt)
        {
            if (_cameraFollowSpeed == 0f || !MouseCamera.ChaseCam || _cameraFollowTick == _locomotionTick) return;
            uint localId = GetOrResolveLocalServerId();
            if (_cameraYawInputThisFrame || _camera.Mode != CameraMode.ThirdPersonOrbital || GetLockOnTarget() != null || InputBlocked
                || localId == 0 || !_world.TryGetByServerId(localId, out var localEnt) || localEnt == null)
            {
                _cameraFollowSpeed = 0f;
                return;
            }
            float diff = WrapDegrees(LocalHeadingDegrees(localEnt) - CameraYaw);
            float step = Math.Clamp(_cameraFollowSpeed * dt, MathF.Min(0f, diff), MathF.Max(0f, diff));
            _cameraFollowSpeed -= _cameraFollowSpeed * MathF.Min(1.0f, dt / CameraFollowEaseSeconds);
            if (step == 0f || MathF.Abs(_cameraFollowSpeed) < 0.5f) _cameraFollowSpeed = 0f;
            CameraYaw = NormalizeDegrees(CameraYaw + step);
        }

        /// <summary>
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> of the latest tick, so a renderer can interpolate the
        /// tick-driven position and camera angles by when they were actually simulated.
        /// </summary>
        public long LastUpdateTimestamp { get; private set; }

        /// <summary>
        /// What the latest tick left, published in one piece once the tick has finished (#547): the player's position and
        /// precise heading and the orbit angles, with the time the tick ran. A renderer on another thread reads this
        /// instead of the live fields, which a running tick changes one by one: reading them mid-tick paired the new
        /// tick's time with the old position or yaw, so the shown player and camera stepped back for a frame and on again.
        /// Null until the first tick.
        /// </summary>
        public LocomotionTick? LastTick => System.Threading.Volatile.Read(ref _lastTick);

        private LocomotionTick? _lastTick;

        /// <summary>See <see cref="EntityGrounding.StepUpHeight"/>.</summary>
        public const float StepUpHeight = EntityGrounding.StepUpHeight;

        /// <summary>See <see cref="EntityGrounding.FootRadius"/>.</summary>
        public const float FootRadius = EntityGrounding.FootRadius;

        /// <summary>See <see cref="EntityGrounding.RoundedStepHeight"/>.</summary>
        public const float RoundedStepHeight = EntityGrounding.RoundedStepHeight;

        /// <summary>
        /// Deepest drop, in yalms, the player falls to a floor below; beyond it the height is left alone.
        /// </summary>
        public const float MaxGroundDrop = 60.0f;

        private readonly CollisionSettings _ownCollision = new();
        private readonly EntityBumpCollision _entityBump = new();
        private float _tickSeconds;
        private bool _airborne;
        private float _fallSpeed;
        private PlatformHeight[] _platforms = Array.Empty<PlatformHeight>();
        private double _platformClock; // when _platforms was evaluated, and the server clock offset it was read with
        private long _platformClockOffset;
        private readonly List<DoorBlocker> _closedDoors = new(); // refilled each tick (#724)

        /// <summary>
        /// Test hook: the Earth seconds since the Vana'diel epoch used to place moving platforms (defaults to now on the session's <see cref="WorldState.Clock"/>).
        /// </summary>
        internal Func<double>? PlatformClock { get; set; }

        private double PlatformNow() => PlatformClock?.Invoke() ?? _world.Clock.GetEarthSecondsSinceEpoch(DateTime.UtcNow);

        /// <summary>Places the zone's platforms (<see cref="_platforms"/>) where they are now.</summary>
        private void EvaluatePlatforms()
        {
            _platformClockOffset = _world.Clock.ServerClockOffsetSeconds;
            _platformClock = PlatformNow();
            _platforms = MovingPlatforms.Evaluate(_world.Collision, _world, _platformClock);
        }

        /// <summary>
        /// Downward acceleration of a falling player, in yalms per second squared. Fitted to a Windower capture of three
        /// falls (12 and 20 yalms) in Southern San d'Oria (2026-09-25): the legacy client falls far faster than real
        /// gravity, reaching <see cref="MaxFallSpeed"/> in under half a second.
        /// </summary>
        public const float Gravity = 66.0f;

        /// <summary>
        /// Fastest a falling player descends, in yalms per second: the same capture shows a steady 1.001 yalms per
        /// 1/30-second frame once up to speed.
        /// </summary>
        public const float MaxFallSpeed = 30.0f;

        /// <summary>
        /// A floor further than this below the feet (yalms) is fallen to under gravity instead of settled on at once.
        /// </summary>
        public const float FallThreshold = 0.5f;

        /// <summary>See <see cref="EntityGrounding.MaxFallDistance"/>.</summary>
        public const float MaxFallDistance = EntityGrounding.MaxFallDistance;

        /// <summary>
        /// How far above the feet (yalms) the zone-in settle looks for the floor when there is none in the usual window
        /// (<see cref="StepUpHeight"/> up, <see cref="MaxFallDistance"/> down), i.e. when the server put the character
        /// under the floor. LandSandBoat's Western Adoulin Mog House exit is at height +0.75 (internal +Y down) where the
        /// floor is at -0.75 (its Eastern Adoulin one, -0.15, sits on its floor), 1.5 yalms under: #427, round 2 test
        /// 2026-10-22, floors read from the retail zone 256 collision. Retail stands the player on the floor there.
        /// </summary>
        public const float ArrivalRiseLimit = 2.0f;

        /// <summary>
        /// True while the player is falling.
        /// </summary>
        public bool IsFalling => _airborne;

        /// <summary>
        /// Set by the view while the screen is black for a zone change (#350): input does not move the player and
        /// auto-run is cancelled, as retail disables the controls until the zone is shown. Server placements and the
        /// zone-in ground settle still apply.
        /// </summary>
        public bool InputBlocked { get; set; }

        /// <summary>
        /// Counts zone-in ground settles (<see cref="SettleOnGround"/>), so a view can snap its own camera and position
        /// smoothing once after each instead of easing the drop onto the floor into view.
        /// </summary>
        public int ArrivalSettleCount { get; private set; }

        /// <summary>
        /// Counts zone-in camera turns (#588): after each S2C 0x00A the camera is put behind the player's new heading, and a
        /// view snaps its orbit smoothing once rather than swinging round from the previous zone's angle.
        /// </summary>
        public int ArrivalFacingCount { get; private set; }

        // Set on the network thread by WorldState.ZoneEntered (once per S2C 0x00A), taken by the locomotion tick.
        private volatile bool _arrivalFacingPending;

        /// <summary>How long after the zone-in's reveal (ticks) heading changes are still logged (#588).</summary>
        internal const int ArrivalWatchTicks = 600;

        /// <summary>
        /// How long (seconds) the zone-in hold waits for a view to black the screen (#588 round 2): with no loading screen
        /// gating this session (a headless client, a session not on screen), input comes back after this instead.
        /// </summary>
        internal const float ArrivalUngatedHoldSeconds = 3.0f;

        /// <summary>The longest the zone-in hold lasts (seconds), matching the loading screen's own 20 s limit.</summary>
        internal const float ArrivalMaxHoldSeconds = 20.0f;

        private bool _arrivalRevealPending;
        private int _arrivalWatchTicks;
        private byte _arrivalWatchDirection;
        private bool _arrivalSawBlock;
        private float _arrivalHoldSeconds;

        /// <summary>
        /// True from the zone-in (S2C 0x00A) until the screen is revealed (#588 round 2): input neither moves nor turns the
        /// player, so it arrives facing the S2C 0x00A heading with the camera behind it. <see cref="InputBlocked"/> alone
        /// starts only once the fade is fully black, and the 0x00A often arrives before that (a cached zone: 0.4 s after
        /// the zone-line request, against the 1.0 s fade), so held keys turned the player at the arrival point.
        /// </summary>
        public bool ArrivalHeld => _arrivalRevealPending;

        private int _ticksSinceSettle = int.MaxValue;
        private ushort _lastZoneId;

        /// <summary>
        /// Whether the zone-in has settled: no ground settle is waiting and at least one tick has passed since the last
        /// one, so the settled position has been reported. The loading screen waits for it before fading in (#350).
        /// </summary>
        public bool ArrivalReady => !_localPlayer.GroundSettlePending && _ticksSinceSettle >= 1;

        private readonly object _knockbackLock = new();
        private (Vector2 Direction, int Level)? _pendingKnockback;
        private Vector2 _knockbackDirection;
        private float _knockbackPush;
        private float _knockbackDamper;
        private float _knockbackTicksLeft;

        /// <summary>Whether a knockback slide is moving the player.</summary>
        public bool IsKnockedBack => _knockbackTicksLeft > 0f;

        /// <summary>
        /// Knocks the player back (thread-safe; the slide starts on the next tick): pushed along the ground-plane (X, Z)
        /// direction by the level's slide (<see cref="KnockbackSettings.ProfileOf"/>), stopped by walls and ledges like
        /// walking. The new position goes to the server in the usual 0x015 reports; LandSandBoat trusts it.
        /// </summary>
        public void ApplyKnockback(Vector2 direction, int level)
        {
            if (level <= 0 || direction.LengthSquared() < 1e-6f) return;
            lock (_knockbackLock) _pendingKnockback = (Vector2.Normalize(direction), level);
        }

        /// <summary>
        /// Advances the knockback slide by one update: the push each 60 Hz tick shrinks by the damper, summed over the ticks
        /// this update spans.
        /// </summary>
        private void StepKnockback(WorldEntity localEnt, float dt)
        {
            lock (_knockbackLock)
            {
                if (_pendingKnockback is { } pending)
                {
                    var slide = KnockbackSettings.ProfileOf(pending.Level);
                    _knockbackDirection = pending.Direction;
                    _knockbackPush = slide.PushPerTick;
                    _knockbackDamper = slide.Damper;
                    _knockbackTicksLeft = slide.Ticks;
                    _pendingKnockback = null;
                }
            }
            if (_knockbackTicksLeft <= 0f) return;

            float ticks = MathF.Min(dt * 60.0f, _knockbackTicksLeft);
            float keep = 1.0f - _knockbackDamper;
            float keepPow = MathF.Pow(keep, ticks);
            float distance = _knockbackDamper > 0f ? _knockbackPush * (1.0f - keepPow) / _knockbackDamper : _knockbackPush * ticks;
            _knockbackPush *= keepPow;
            _knockbackTicksLeft -= ticks;

            MoveHorizontally(localEnt, _knockbackDirection.X * distance, _knockbackDirection.Y * distance);
        }

        private void CancelKnockback()
        {
            lock (_knockbackLock) _pendingKnockback = null;
            _knockbackTicksLeft = 0f;
        }

        /// <summary>
        /// Radius, in yalms, of the player's body against walls. Measured from a Windower capture of a character pressed
        /// into a Southern San d'Oria wall corner: 0.529 and 0.535 yalms from the two walls.
        /// </summary>
        public const float BodyRadius = 0.53f;

        /// <summary>
        /// Height, in yalms, of the player's body against walls (overhangs above it do not block).
        /// </summary>
        public const float BodyHeight = 1.6f;

        /// <summary>
        /// The session's collision toggles (shared with <see cref="PlayerActionService.Collision"/> when there is one).
        /// </summary>
        public CollisionSettings Collision => _actionService?.Collision ?? _ownCollision;

        /// <summary>
        /// The collision layers local movement obeys right now, after server policy.
        /// </summary>
        public CollisionLayers EffectiveCollision => Collision.GetEffective(_actionService?.Profile);

        // Camera Spherical Angles (in degrees and yalms)
        public float CameraPitch { get; set; } = DefaultCameraPitch; // degrees (-80 to +80)
        public float CameraYaw { get; set; } = 0.0f;    // degrees (0 to 360)
        public float CameraDistance { get; set; } = DefaultCameraDistance; // yalms (0.5 to 30.0)

        /// <summary>
        /// The third-person camera distance a profile starts at before it has saved a zoom of its own, in yalms (#550): two
        /// mouse-wheel notches (<see cref="InputProfile.MouseWheelZoomStep"/>, 1 yalm) further out than the 6.0 the camera
        /// used to start at, which the maintainer found too close (2026-11-13). Not derived from retail.
        /// </summary>
        public const float DefaultCameraDistance = 8.0f;

        /// <summary>Nearest and furthest third-person camera distance the zoom allows, in yalms.</summary>
        public const float MinCameraDistance = 0.5f, MaxCameraDistance = 30.0f;

        /// <summary>The distance the first-person camera keeps, and the one zooming out of first person jumps to.</summary>
        public const float FirstPersonCameraDistance = 0.5f, FirstPersonExitDistance = 2.0f;

        /// <summary>Zooming in from this third-person distance or closer switches to first person, in yalms.</summary>
        public const float FirstPersonZoomThreshold = 1.6f;

        /// <summary>
        /// How long the zoom must stay unchanged before <see cref="ZoomSettled"/> reports it for saving, in seconds, so a
        /// run of wheel notches or a held zoom key writes the profile once, not on every step (#550).
        /// </summary>
        public const float ZoomSaveDelaySeconds = 1.0f;

        /// <summary>
        /// Raised (on the input thread) once the zoom has stayed at a new value for <see cref="ZoomSaveDelaySeconds"/>:
        /// the session saves it in the character's <c>ui_settings.json</c> (#550, #680). Not raised for the zoom
        /// <see cref="RestoreZoom"/> put back.
        /// </summary>
        public event Action<CameraZoom>? ZoomSettled;

        /// <summary>
        /// The zoom to save: the base <see cref="CameraDistance"/> (never <see cref="EffectiveCameraDistance"/>, which
        /// carries the lock-on zoom) and whether the view is first person. In the free camera it is the view the free
        /// camera was entered from.
        /// </summary>
        public CameraZoom CurrentZoom => new()
        {
            Distance = CameraDistance,
            FirstPerson = (_camera.Mode == CameraMode.FreeCam ? _modeBeforeFreeCam : _camera.Mode) == CameraMode.FirstPerson,
        };

        // The default zoom counts as saved: a character that never zooms writes nothing.
        private CameraZoom _settledZoom = new() { Distance = DefaultCameraDistance };
        private CameraZoom _watchedZoom = new() { Distance = DefaultCameraDistance };
        private float _zoomQuietSeconds;

        /// <summary>
        /// Puts back a saved zoom (#550): the distance (clamped to the zoom range) and first or third person. Call before
        /// the first frame so the camera does not visibly jump; null keeps <see cref="DefaultCameraDistance"/>.
        /// </summary>
        public void RestoreZoom(CameraZoom? zoom)
        {
            if (zoom == null) return;
            float distance = float.IsFinite(zoom.Distance) ? Math.Clamp(zoom.Distance, MinCameraDistance, MaxCameraDistance) : DefaultCameraDistance;
            if (zoom.FirstPerson)
            {
                CameraMode = CameraMode.FirstPerson;
                // Zoomed in to first person, the distance is the first-person one; switched by Change View, the third-person
                // distance it keeps for the way back.
                CameraDistance = distance;
            }
            else
            {
                if (_camera.Mode == CameraMode.FirstPerson) CameraMode = CameraMode.ThirdPersonOrbital;
                // A third-person distance inside the first-person threshold would zoom straight into first person.
                CameraDistance = distance <= FirstPersonZoomThreshold ? FirstPersonExitDistance : distance;
            }
            EffectiveCameraDistance = CameraDistance;
            _settledZoom = _watchedZoom = CurrentZoom;
            _zoomQuietSeconds = 0f;
        }

        /// <summary>
        /// Raises <see cref="ZoomSettled"/> once the zoom has stayed at a value other than the last saved one for
        /// <see cref="ZoomSaveDelaySeconds"/> of input ticks.
        /// </summary>
        private void TrackZoomForSave(float dt)
        {
            var zoom = CurrentZoom;
            if (zoom != _watchedZoom)
            {
                _watchedZoom = zoom;
                _zoomQuietSeconds = 0f;
                return;
            }
            if (zoom == _settledZoom) return;
            _zoomQuietSeconds += dt;
            if (_zoomQuietSeconds < ZoomSaveDelaySeconds) return;
            _settledZoom = zoom;
            ZoomSettled?.Invoke(zoom);
        }

        public InputProfile Profile
        {
            get => _profile;
            set => _profile = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// The camera axes this character inverts, per view, for mouse look, the right stick and the keyboard pan keys
        /// alike. The session sets it from the character's Mouse/Cam. config rows (#672); the default is Normal.
        /// </summary>
        public CameraInversion CameraInversion { get; set; }

        /// <summary>
        /// Mouse Control, Screen Edge Panning and Camera View of this character's Mouse/Cam. rows (#1285), set by the session as
        /// <see cref="CameraInversion"/> is; the default is each row's fresh value.
        /// </summary>
        public MouseCameraOptions MouseCamera { get; set; }

        /// <summary>The mouse pointer over the viewport (the action service's), for moving and panning with the mouse (#1285).</summary>
        public Ui.StockUiPointer? Pointer { get; set; }

        /// <summary>
        /// The height above the feet (yalms) Mouse Control Type 2 measures from: the middle of a character. PROVISIONAL: not
        /// measured on retail.
        /// </summary>
        public const float MouseReferenceHeight = 0.9f;

        private Vector2? _mousePress;
        private Vector2 _mouseStick;
        private float _leftHeldFor;
        private bool _leftDown, _leftMayClick, _leftClicked;

        /// <summary>Whether the left button is the player's own binding (Controls &amp; Input), which then keeps it whole.</summary>
        private bool LeftButtonBound => _profile.TryGetAction(new InputChord(MouseButton.Left), out _);

        /// <summary>
        /// Whether the held left button turns the camera as the right one does instead of moving the character: in Keyboard Size
        /// Compact 2 (retail, the maintainer, 2026-12-17, #1375). Read from the current profile, so a new size counts at once.
        /// </summary>
        public bool LeftButtonTurnsCamera => _profile.KeyboardLayout?.Mode == KeyboardMode.Compact2 && !LeftButtonBound;

        /// <summary>
        /// The left button over the world. Held for <see cref="MouseSticks.HoldSeconds"/> it is the left stick (#1285,
        /// <see cref="MouseSticks.Move"/>): from where it went down (Mouse Control Type 1) or from the character on screen (Type 2)
        /// toward the pointer, except where it turns the camera (<see cref="LeftButtonTurnsCamera"/>). Let go sooner, without
        /// having strayed, it is a click (<see cref="_leftClicked"/>, for this tick), in every Keyboard Size. A press the stock UI
        /// took never gets here, and a left button the player bound to an action keeps that action. With the pointer off the
        /// viewport or hidden the last direction holds until the button is let go.
        /// </summary>
        /// <param name="dt">Seconds since the last tick.</param>
        /// <param name="worldTakesClick">Whether a click now is the world's: the press and the release both have to find it so.</param>
        private void UpdateLeftButton(float dt, bool worldTakesClick)
        {
            _leftClicked = false;
            bool pressed = (_inputState.TakeMousePresses() & MouseButton.Left) != 0;
            bool held = (_inputState.CurrentMouseButtons & MouseButton.Left) != 0;
            Vector2? at = Pointer is { } pointer && pointer.TryGetPosition(out float x, out float y) ? new Vector2(x, y) : null;
            if (pressed || (held && !_leftDown))
            {
                _leftDown = true;
                _leftMayClick = pressed && worldTakesClick;
                _leftHeldFor = 0f;
                _mousePress = null;
                _mouseStick = Vector2.Zero;
            }
            else if (_leftDown) _leftHeldFor += dt;
            if (!_leftDown) return;

            _mousePress ??= at;
            if (at is { } now && _mousePress is { } press && Vector2.Distance(press, now) >= MouseSticks.MoveDeadZone) _leftMayClick = false;
            if (_leftHeldFor >= MouseSticks.HoldSeconds || LeftButtonBound) _leftMayClick = false;
            if (!held)
            {
                _leftClicked = _leftMayClick && worldTakesClick;
                _leftDown = false;
                _mousePress = null;
                _mouseStick = Vector2.Zero;
                return;
            }
            if (_leftHeldFor < MouseSticks.HoldSeconds || _inputState.MovementCaptured || LeftButtonBound || LeftButtonTurnsCamera)
            {
                _mouseStick = Vector2.Zero;
            }
            else if (at is { } to && _mousePress is { } from)
            {
                _mouseStick = MouseSticks.Move(MouseCamera.CharacterReference ? Pointer!.CharacterPoint : from, to);
            }
        }

        /// <summary>
        /// Whether a left click over the world opens the command menu (<see cref="PlayerActionService.OpenUntargetedCommandMenu"/>):
        /// nothing targeted, and no menu, cursor, event, chat line or selected log that has the input.
        /// </summary>
        private bool WorldTakesClick(Ui.StockUiMenuController? menus, Ui.StockUiChat? chat) =>
            _actionService is { CurrentTarget: null, SubTargeting: null } && menus is { IsOpen: false, MenusHeld: false, MogHouseLayout.Active: false }
            && chat is null or { Input.IsOpen: false, IsSelecting: false, FullLogOpen: false }
            && !InputBlocked && !_inputState.MovementCaptured && _camera.Mode != CameraMode.FreeCam;

        /// <summary>The pointer at the screen's edge as the camera stick (#1285), not while a held mouse button turns the camera.</summary>
        private Vector2 EdgePanStick(bool firstPerson)
        {
            if (!MouseCamera.ScreenEdgePanning || _inputState.MovementCaptured || InputBlocked || _camera.Mode == CameraMode.FreeCam
                || (_inputState.CurrentMouseButtons & MouseButton.Right) != 0
                || (LeftButtonTurnsCamera && (_inputState.CurrentMouseButtons & MouseButton.Left) != 0)
                || Pointer is not { Focused: true } pointer || !pointer.TryGetPosition(out float x, out float y)) return Vector2.Zero;
            return MouseSticks.EdgePan(new Vector2(x, y), pointer.Surface, firstPerson);
        }

        public InputState InputState => _inputState;

        /// <summary>
        /// Optional client-side speed multiplier (e.g. set by addons, GM commands, or custom modes). Default is 1.0f.
        /// Gated by FeatureRestrictions.
        /// </summary>
        public float SpeedMultiplier { get; set; } = 1.0f;

        /// <summary>
        /// Optional explicit client-side speed override (e.g. set by addons or GM tools).
        /// Null by default. Gated by FeatureRestrictions.
        /// </summary>
        public byte? SpeedOverride { get; set; }

        /// <summary>
        /// Calculates the effective run speed for the local player entity.
        /// Priority:
        /// 1. Authoritative server speed from LocalPlayerState (updated via 0x037 / 0x00A)
        /// 2. Active speed from localEnt if moving
        /// 3. Profile default (RunSpeed = 50)
        /// Speed manipulation (SpeedOverride, SpeedMultiplier) is permitted unless the server has set the
        /// FeatureRestrictions.SpeedOverride restriction.
        /// </summary>
        public byte GetEffectiveRunSpeed(WorldEntity? localEnt)
        {
            byte baseRun;
            if (_localPlayer.Speed > 0)
            {
                // Mounted, the server reports half the mount's speed (#87, MountAppearance.ServerSpeedFactor).
                int factor = _localPlayer.IsMounted ? MountAppearance.ServerSpeedFactor : 1;
                baseRun = (byte)Math.Clamp(_localPlayer.Speed * factor, 1, 255);
            }
            else if (localEnt != null && localEnt.SpeedBase > 0)
            {
                baseRun = localEnt.SpeedBase;
            }
            else
            {
                baseRun = _profile.RunSpeed;
            }

            // Gated by FeatureRestrictions: speed tampering is blocked when SpeedOverride is restricted
            bool policyAllowsOverride = _actionService == null || !_actionService.Profile.IsRestricted(FeatureRestrictions.SpeedOverride);
            if (policyAllowsOverride)
            {
                if (SpeedOverride.HasValue && SpeedOverride.Value > 0)
                {
                    return SpeedOverride.Value;
                }

                if (Math.Abs(SpeedMultiplier - 1.0f) > 0.001f)
                {
                    return (byte)Math.Clamp((int)MathF.Round(baseRun * SpeedMultiplier), 1, 255);
                }
            }

            return baseRun;
        }

        /// <summary>
        /// Walking, and backing away (locked on, or any step backward), go at this fraction of the run speed (#1084: retail
        /// on LSB, 2026-12-11, walked and backed up 1.65-1.67 yalms/s at speed 50, 2.67 at <c>!speed</c> 80, 1.0 at 30 and
        /// 4.0 at 120).
        /// </summary>
        public const float WalkFraction = 1f / 3f;

        /// <summary>
        /// Strafing (stepping left or right round a locked-on target) goes at this speed in yalms per second whatever the
        /// run speed or walk mode, twice that mounted (#1084: retail on LSB, 2026-12-11, 3.7-3.75 yalms/s at <c>!speed</c>
        /// 30, 50, 80 and 120, walking or running; about 7.5 on a raptor, where the walk and the step back were a third of
        /// the mounted 8.0).
        /// </summary>
        public const float StrafeSpeedYalms = 3.75f;

        /// <summary>The run speed in yalms per second (<see cref="GetEffectiveRunSpeed"/> is in tenths).</summary>
        private float RunSpeedYalms(WorldEntity? localEnt) => GetEffectiveRunSpeed(localEnt) * 0.1f;

        /// <summary>The walk speed in yalms per second: <see cref="WalkFraction"/> of the run speed.</summary>
        public float GetEffectiveWalkSpeedYalms(WorldEntity? localEnt) => RunSpeedYalms(localEnt) * WalkFraction;

        /// <summary>
        /// How fast the player moves, in yalms per second, the way it steps relative to its facing (#1084): a strafe at
        /// <see cref="StrafeSpeedYalms"/> (doubled mounted, as the run is: <see cref="MountAppearance.ServerSpeedFactor"/>), a
        /// step back or a walk at <see cref="WalkFraction"/> of the run, else the run.
        /// </summary>
        private float MoveSpeedYalms(WorldEntity localEnt, LocomotionDirection direction, bool walking) => direction switch
        {
            LocomotionDirection.Left or LocomotionDirection.Right => StrafeSpeedYalms * (_localPlayer.IsMounted ? MountAppearance.ServerSpeedFactor : 1),
            LocomotionDirection.Backward => GetEffectiveWalkSpeedYalms(localEnt),
            _ => walking ? GetEffectiveWalkSpeedYalms(localEnt) : RunSpeedYalms(localEnt),
        };

        /// <summary>A speed in yalms per second as the entity's speed byte (tenths of a yalm per second, at least 1).</summary>
        private static byte SpeedByte(float yalmsPerSecond) => (byte)Math.Clamp((int)MathF.Round(yalmsPerSecond * 10f), 1, 255);

        public event Action<Vector3, byte, byte>? LocomotionUpdated; // position, direction, speed
        public event Action<float, float, float>? CameraUpdated;     // pitch, yaw, distance

        public PlayerLocomotionController(
            InputState inputState,
            InputProfile profile,
            WorldState world,
            LocalPlayerState localPlayer,
            PlayerActionService? actionService = null)
        {
            _inputState = inputState ?? throw new ArgumentNullException(nameof(inputState));
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _localPlayer = localPlayer ?? throw new ArgumentNullException(nameof(localPlayer));
            _actionService = actionService;
            Pointer = actionService?.UiPointer;
            // Zone-in (#588): the 0x00A heading faces the player away from the zone line (LandSandBoat sends the zone line's
            // destination rotation there); the camera goes behind it so camera-relative movement walks into the zone.
            _world.ZoneEntered += _ => _arrivalFacingPending = true;
        }

        /// <summary>
        /// Executes a single input evaluation and locomotion update tick.
        /// </summary>
        /// <param name="elapsed">The delta time elapsed since the last update tick.</param>
        public void Update(TimeSpan elapsed)
        {
            if (elapsed <= TimeSpan.Zero) return;
            long stamp = System.Diagnostics.Stopwatch.GetTimestamp();
            LastUpdateTimestamp = stamp;
            try
            {
                // Before anything else in the tick: an early return (the chat line opening) still publishes the tick, which
                // takes the new heading up, and the view would miss it.
                if (FollowServerHeading()) CameraUpdated?.Invoke(CameraPitch, CameraYaw, CameraDistance);
                UpdateTick(elapsed);
            }
            finally
            {
                PublishTick(stamp);
            }
        }

        /// <summary>Publishes <see cref="LastTick"/> for the tick that started at <paramref name="stamp"/>.</summary>
        private void PublishTick(long stamp)
        {
            uint localId = GetOrResolveLocalServerId();
            WorldEntity? me = localId != 0 && _world.TryGetByServerId(localId, out var found) ? found : null;
            var tick = new LocomotionTick(
                stamp,
                me?.ServerId ?? 0,
                me?.Position ?? Vector3.Zero,
                me != null ? LocalHeadingDegrees(me) * (MathF.PI / 180.0f) : 0.0f,
                CameraYaw,
                CameraPitch,
                EffectiveCameraDistance);
            System.Threading.Volatile.Write(ref _lastTick, tick);
        }

        private void UpdateTick(TimeSpan elapsed)
        {
            _updateSeconds = elapsed.TotalSeconds;
            // The pause between pushes into a character counts on every tick, moving or not (#714).
            _entityBump.Advance((float)elapsed.TotalSeconds);

            // 1. Evaluate physical keys and mouse against active profile. While a stock menu is open the menu
            //    navigation bindings win over the camera/party-targeting keys they share (retail behaviour).
            // Stock elements hidden at run time (#29) take no input: the keys are left for whatever replaces them.
            var hidden = _actionService?.UiVisibility.Hidden ?? Ui.StockUiElement.None;
            var menus = (hidden & Ui.StockUiElement.Menus) != 0 ? null : _actionService?.Menus;
            var chat = (hidden & Ui.StockUiElement.Chat) != 0 ? null : Chat;
            if (chat == null && Chat is { } hiddenChat) ReleaseHiddenChat(hiddenChat);
            // The sub-target cursor (an action waiting for its target) takes the menu keys as a menu does.
            bool subTargeting = _actionService?.SubTargeting != null;
            // The Mog House Layout takes the menu keys with no menu open (#93).
            bool menuOpen = (menus?.IsOpen ?? false) || subTargeting || (menus?.MogHouseLayout.Active ?? false);
            // A selected log window takes the menu navigation keys (Up/Down scroll it) as an open menu does.
            _inputState.MenuContext = menuOpen || (chat?.IsSelecting ?? false);
            // The gamepad key-assignment list is waiting for a button: the pad drives nothing until it is let go (#21).
            _inputState.SuppressGamepadActions = menus?.IsCapturingGamepad ?? false;
            // A keyboard key-assignment window is waiting for a key: the keyboard drives nothing until it is let go (#337).
            _inputState.SuppressKeyboardActions = menus?.IsCapturingKeyboard ?? false;
            _inputState.SuppressCharacterKeys = menus?.TakesCharacterKeys ?? false;
            _inputState.Update(_profile, elapsed);
            UpdateLeftButton((float)elapsed.TotalSeconds, WorldTakesClick(menus, chat));

            // 1a. The macro palettes (#339): Ctrl / Alt (LT / RT) show them and their keys run macros, except while a menu,
            //     the chat line or a selected log window has the input.
            //     The command menu alone does not block them: it stays up while fighting (round 1, A16: macros did nothing in combat).
            string? macroBlock = Gordian.Engine.Macros.MacroController.BlockReason(menus, chat, subTargeting);
            Macros?.Update(_inputState, blocked: macroBlock != null, _profile, macroBlock);

            // 1b. A running event's dialog advances on the game step (CharacterSession.StepGame, #964), not here; its
            //     Confirm/Cancel are taken at 1d, also while the chat line or a selected log has the input (#780).
            var events = Events;

            // 1c. The stock chat. While the input line is open the keyboard is its own (the window feeds it directly):
            //     the gamepad's cancel button drops it as Escape does, and Tab / Shift+Tab still cycle targets. The
            //     chat button opens it; keypad + (gamepad Y) cycles the log window selected for scrolling.
            if (chat != null)
            {
                if (chat.Input.IsOpen)
                {
                    if (_inputState.WasActionTriggered(InputAction.Cancel)) chat.Input.Cancel();
                    UpdateTargetCycling();
                    UpdateCamera(elapsed);
                    UpdateLocomotion(elapsed);
                    return;
                }
                // Not while an event's message mode hides the log the line is drawn on (#780).
                if (_inputState.WasActionTriggered(InputAction.OpenChat) && !menuOpen && !(events?.HidesLog ?? false))
                {
                    chat.Input.Open();
                    return;
                }
                // The engaged target command menu alone (always up in combat) does not keep keypad + / Y from selecting the
                // log or the status icons, nor the selection from taking the keys (round 4: retail lets you read back and
                // cancel a buff mid-fight). Any other open menu keeps + / Y for itself (item options, Button / Line Edit).
                bool chatGated = !Ui.StockUiMenuController.LeaveSelectionTheKeys(menus, subTargeting);
                if (_inputState.WasActionTriggered(InputAction.CycleLogWindow) && !chatGated) chat.CycleLogWindow();
                if (chat.FullLogOpen && !chatGated)
                {
                    UpdateFullLog(chat, elapsed);
                    UpdateCamera(elapsed);
                    UpdateLocomotion(elapsed);
                    return;
                }
                if (chat.SelectedLogWindow != 0 && !chatGated)
                {
                    UpdateLogScroll(chat, elapsed);
                    UpdateCamera(elapsed);
                    UpdateLocomotion(elapsed);
                    return;
                }
                if (chat.SelectedStatusIcon >= 0 && !chatGated)
                {
                    UpdateStatusSelection(chat);
                    UpdateCamera(elapsed);
                    UpdateLocomotion(elapsed);
                    return;
                }
            }

            // 1d. A running event: a waiting line takes Confirm/Cancel. Its query window is an open menu and takes the
            //     menu input below.
            bool inEvent = events != null && !menuOpen && events.ProcessInput(_inputState);

            // 2. Feed the stock menus: with one open, Confirm/Cancel and targeting belong to it (movement keys and
            //    the left stick still move the character, as in retail).
            if (subTargeting)
            {
                UpdateSubTarget();
                _menuOpen = true;
            }
            else
            {
                _menuOpen = (menus != null && menus.ProcessInput(_inputState, elapsed)) || inEvent;
            }

            // 2b. The Map window takes the movement and camera input to pan and zoom the map (#23), a Region Info map the
            //     movement input to pan it (#488); the character stands.
            var map = menus?.PannedMap;
            _inputState.MovementCaptured = map != null;
            if (map != null) UpdateMapView(menus!, elapsed);

            // 3. Update Camera from keyboard & mouse impulses
            UpdateCamera(elapsed);

            // 4. Update Locomotion (movement, strafing, turning)
            UpdateLocomotion(elapsed);

            // 4a. Hold the locked-on camera in its arc again for where this tick moved the player (#547 round 2). The hold in
            //     UpdateCamera ran before the move, so riding the arc limit the yaw trailed the player by a tick: it was
            //     stamped with this tick's time but took the previous tick's step, which after a long tick (31 ms) left
            //     the view behind and then caught it up double, a visible jerk at the edge of the arc while strafing.
            if (!CameraOverride.IsPosed && ClampLockOnCamera()) CameraUpdated?.Invoke(CameraPitch, CameraYaw, CameraDistance);

            // 4b. Lock-on works with a stock menu open too (the command menu stays up while engaged in retail, 2026-10-03
            //     recording); before #137 it sat behind the menu gate below, so T / NumPad * did nothing while it was open.
            //     Not during an event: retail's H, NumPad * and T printed and sent nothing with Keturah's question open
            //     (local LSB with a packet log, 2026-12-11, #1043).
            if (_actionService?.IsInEvent != true) UpdateLockOnToggle();

            // 5. Evaluate Action Triggers (Targeting, Selection); a menu takes Confirm/Cancel and targeting keys.
            if (!_menuOpen)
            {
                UpdateActionTriggers();
                // A left click over the world with nothing targeted opens the command menu (retail, the maintainer, 2026-12-17, #1375).
                if (_leftClicked && _actionService?.OpenUntargetedCommandMenu() == true) _actionService.Menus.RaiseSoundCue(Ui.StockUiSoundCue.TargetMenuOpen);
            }
            else if (!subTargeting && !inEvent && menus is { OpenMenus.Count: 1 }
                && menus.Top is { IsCommandMenu: true }) UpdateCombatShortcuts();
        }

        /// <summary>
        /// Pans the open Map window with the movement keys and the left stick (forward = up the map) and zooms it with the
        /// camera's zoom and pitch keys, the right stick's up/down and the mouse wheel (#23, round 1: retail's map takes
        /// movement to pan and the camera controls to zoom). The mouse's look deltas are used up so the camera stays put.
        /// </summary>
        private void UpdateMapView(Ui.StockUiMenuController menus, TimeSpan elapsed)
        {
            float dt = (float)elapsed.TotalSeconds;
            float x = 0, y = 0, zoom = 0;
            if (_inputState.IsActionHeldRaw(InputAction.MoveForward)) y -= 1;
            if (_inputState.IsActionHeldRaw(InputAction.MoveBackward)) y += 1;
            if (_inputState.IsActionHeldRaw(InputAction.StrafeLeft) || _inputState.IsActionHeldRaw(InputAction.TurnLeft)) x -= 1;
            if (_inputState.IsActionHeldRaw(InputAction.StrafeRight) || _inputState.IsActionHeldRaw(InputAction.TurnRight)) x += 1;
            if (_inputState.IsActionHeldRaw(InputAction.CameraZoomIn) || _inputState.IsActionHeldRaw(InputAction.CameraPitchUp)) zoom += 1;
            if (_inputState.IsActionHeldRaw(InputAction.CameraZoomOut) || _inputState.IsActionHeldRaw(InputAction.CameraPitchDown)) zoom -= 1;
            var pad = _inputState.RawGamepad;
            if (pad.IsConnected)
            {
                var padSettings = _profile.GamepadSettings ?? new GamepadSettings();
                var left = GamepadState.ApplyRadialDeadzone(pad.LeftThumb, padSettings.LeftStickDeadzone);
                x += left.X;
                y -= left.Y;
                var right = GamepadState.ApplyRadialDeadzone(pad.RightThumb, padSettings.RightStickDeadzone);
                zoom += right.Y;
            }
            _inputState.ConsumeMouseDeltas(out _, out _, out float wheel);
            menus.MoveMapView(Math.Clamp(x, -1, 1) * dt, Math.Clamp(y, -1, 1) * dt, Math.Clamp(zoom, -1, 1) * dt, wheel);
        }

        /// <summary>The session's stock chat (null outside a session).</summary>
        public Ui.StockUiChat? Chat { get; set; }

        /// <summary>The session's macro palettes (null outside a session); fed each tick (#339).</summary>
        public Macros.MacroController? Macros { get; set; }

        /// <summary>
        /// The stock chat was hidden (#29): its input line, a selected log window and the full-screen log let go of the
        /// keyboard, so nothing typed or pressed goes to a chat the player cannot see.
        /// </summary>
        private static void ReleaseHiddenChat(Ui.StockUiChat chat)
        {
            if (chat.Input.IsOpen) chat.Input.Cancel();
            if (chat.FullLogOpen) chat.CloseFullLog();
            if (chat.IsSelecting) chat.ReleaseLogWindow();
        }

        /// <summary>The session's event dialog (null outside a session): its input is read here; it advances on the game step.</summary>
        public Events.EventDialogController? Events { get; set; }

        // Held Up/Down on a selected log window repeat as menu cursors do: after 0.4 s, then every 60 ms.
        private const double ScrollRepeatDelay = 0.4, ScrollRepeatInterval = 0.06;
        private double _scrollHeld;
        private int _scrollDirection;

        /// <summary>
        /// Scrolls the selected log with Up/Down (repeating while held); Confirm opens the full-screen log, Cancel
        /// releases the log.
        /// </summary>
        private void UpdateLogScroll(Ui.StockUiChat chat, TimeSpan elapsed)
        {
            if (_inputState.WasActionTriggered(InputAction.Cancel))
            {
                chat.ReleaseLogWindow();
                return;
            }
            if (_inputState.WasActionTriggered(InputAction.Confirm))
            {
                chat.OpenFullLog();
                return;
            }
            UpdateHeldScroll(elapsed, steps => chat.Log.Scroll(chat.SelectedLogWindow, steps));
        }

        /// <summary>
        /// The full-screen log: Up/Down scroll a line (repeating), Left/Right a page, keypad + / Y the tabs (handled by
        /// the cycle), Cancel closes it back to the selected log.
        /// </summary>
        private void UpdateFullLog(Ui.StockUiChat chat, TimeSpan elapsed)
        {
            if (_inputState.WasActionTriggered(InputAction.Cancel))
            {
                chat.CloseFullLog();
                return;
            }
            int page = Math.Max(1, chat.FullLogPageLines - 1);
            if (_inputState.WasActionTriggered(InputAction.MenuLeft)) chat.ScrollFullLog(page);
            if (_inputState.WasActionTriggered(InputAction.MenuRight)) chat.ScrollFullLog(-page);
            UpdateHeldScroll(elapsed, chat.ScrollFullLog);
        }

        /// <summary>Up/Down held: one step at once, then repeating after 0.4 s every 60 ms (positive = back).</summary>
        private void UpdateHeldScroll(TimeSpan elapsed, Action<int> scroll)
        {
            int direction = _inputState.IsActionHeld(InputAction.MenuUp) ? 1 : _inputState.IsActionHeld(InputAction.MenuDown) ? -1 : 0;
            if (direction == 0)
            {
                _scrollDirection = 0;
                return;
            }
            if (direction != _scrollDirection)
            {
                _scrollDirection = direction;
                _scrollHeld = 0;
                scroll(direction);
                return;
            }
            double before = _scrollHeld;
            _scrollHeld += elapsed.TotalSeconds;
            if (_scrollHeld < ScrollRepeatDelay) return;
            int steps = (int)((_scrollHeld - ScrollRepeatDelay) / ScrollRepeatInterval) - (int)(Math.Max(0, before - ScrollRepeatDelay) / ScrollRepeatInterval);
            if (before < ScrollRepeatDelay) steps++;
            if (steps > 0) scroll(direction * steps);
        }

        /// <summary>
        /// The status-icon step of the selection cycle: the menu directions move the cursor over the icons, Confirm
        /// cancels the status under it when it can be cancelled (the cursor keeps its slot), Cancel ends the selection (#952).
        /// </summary>
        private void UpdateStatusSelection(Ui.StockUiChat chat)
        {
            if (_inputState.WasActionTriggered(InputAction.Cancel))
            {
                chat.ReleaseLogWindow();
                return;
            }
            if (_inputState.WasActionTriggered(InputAction.Confirm))
            {
                chat.ConfirmStatusSelection();
                return;
            }
            if (_inputState.WasActionTriggered(InputAction.MenuLeft)) chat.MoveStatusSelection(-1, 0);
            if (_inputState.WasActionTriggered(InputAction.MenuRight)) chat.MoveStatusSelection(1, 0);
            if (_inputState.WasActionTriggered(InputAction.MenuUp)) chat.MoveStatusSelection(0, -1);
            if (_inputState.WasActionTriggered(InputAction.MenuDown)) chat.MoveStatusSelection(0, 1);
        }

        /// <summary>True while a stock menu took this tick's input (movement keys and stick still work, as in retail).</summary>
        private bool _menuOpen;

        private void UpdateCamera(TimeSpan elapsed)
        {
            if (CameraOverride.IsPosed)
            {
                // A /campose pose holds the view (#766): drop the mouse movement so it does not turn the camera afterwards.
                _inputState.ConsumeMouseDeltas(out _, out _, out _);
                _cameraYawInputThisFrame = false;
                return;
            }
            float dt = (float)elapsed.TotalSeconds;
            bool cameraChanged = false;
            TrackZoomForSave(dt);

            // Keyboard Camera Controls
            float pitchDelta = 0;
            float yawDelta = 0;
            float zoomDelta = 0;

            if (_inputState.IsActionHeld(InputAction.CameraPitchUp)) pitchDelta -= 60.0f * dt;
            if (_inputState.IsActionHeld(InputAction.CameraPitchDown)) pitchDelta += 60.0f * dt;
            if (_inputState.IsActionHeld(InputAction.CameraYawLeft)) yawDelta -= 120.0f * dt;
            if (_inputState.IsActionHeld(InputAction.CameraYawRight)) yawDelta += 120.0f * dt;
            // The camera keys follow the third-person Mouse/Cam. rows as retail's do (retail client on local LSB, 2026-12-12,
            // #1146: switching either row reversed the arrows' turn). The signs above are X Normal and Y Inverted, so a Normal Y
            // row and an Inverted X row reverse them. In first person they keep these signs (not compared with retail).
            if (_camera.Mode != CameraMode.FirstPerson)
            {
                if (!CameraInversion.ThirdPersonY) pitchDelta = -pitchDelta;
                if (CameraInversion.ThirdPersonX) yawDelta = -yawDelta;
            }
            if (_inputState.IsActionHeld(InputAction.CameraZoomIn)) zoomDelta -= 10.0f * dt;
            if (_inputState.IsActionHeld(InputAction.CameraZoomOut)) zoomDelta += 10.0f * dt;

            // Mouse Look (Right Mouse Drag or raw delta) and Mouse Wheel Zoom.
            // VeldridViewportControl's own OnPointerMoved/OnPointerWheelChanged overrides never
            // actually fire on Windows: the viewport surface is a real native Win32 child window
            // (see Win32ChildWindowHelper), so the OS delivers its mouse messages directly to that
            // child HWND, not through Avalonia's routed-event tree. The only reliable path is via
            // this InputState bus, fed by the viewport window's own pointer handlers.
            _inputState.ConsumeMouseDeltas(out float mouseDx, out float mouseDy, out float mouseWheel);
            if (mouseWheel != 0)
            {
                zoomDelta -= mouseWheel * _profile.MouseWheelZoomStep;
            }
            // First and third person can have their own sensitivity (#306; by default they share one) and always have
            // their own inversion, from the Mouse/Cam. rows (#672).
            bool firstPerson = _camera.Mode == CameraMode.FirstPerson;
            bool invertX = CameraInversion.X(firstPerson), invertY = CameraInversion.Y(firstPerson);
            if (mouseDx != 0 || mouseDy != 0)
            {
                var mouse = _profile.MouseCamera(firstPerson);
                float mx = mouseDx * mouse.SensitivityX * 0.15f;
                yawDelta += invertX ? -mx : mx;
                float my = mouseDy * mouse.SensitivityY * 0.15f;
                pitchDelta += invertY ? -my : my;
            }

            // Gamepad Analog Camera Look (Right Thumbstick). The camera pan keys (Q / E on the compact keyboard) push it
            // fully sideways while the stick itself is idle, so they pan exactly as the stick does (round 5 of the
            // 2026-11-03 test: the maintainer on retail).
            var pad = _inputState.CurrentGamepad;
            {
                var padSettings = _profile.GamepadSettings ?? new GamepadSettings();
                var filteredRightStick = pad.IsConnected ? GamepadState.ApplyRadialDeadzone(pad.RightThumb, padSettings.RightStickDeadzone) : Vector2.Zero;
                if (filteredRightStick == Vector2.Zero) filteredRightStick = KeyboardRightStick();
                if (filteredRightStick == Vector2.Zero) filteredRightStick = EdgePanStick(firstPerson);
                if (filteredRightStick != Vector2.Zero)
                {
                    var stick = padSettings.Camera(firstPerson);
                    float padYaw = filteredRightStick.X * 180.0f * stick.SensitivityX * dt;
                    // Owner's retail comparison (#648): Normal orbits opposite horizontal stick
                    // input in third person, but looks with it in first person. The common yaw
                    // negation below remains shared with mouse/keyboard; correct only the pad here.
                    if (firstPerson) padYaw = -padYaw;
                    if (invertX) padYaw = -padYaw;
                    yawDelta += padYaw;

                    float padPitch = -filteredRightStick.Y * 120.0f * stick.SensitivityY * dt;
                    // Normal up looks down in orbit and up in first person. Their rendered
                    // pitch signs differ; both need positive pitch for normalized stick-up.
                    // Free camera retains its existing baseline.
                    if (firstPerson || _camera.Mode == CameraMode.ThirdPersonOrbital) padPitch = -padPitch;
                    if (invertY) padPitch = -padPitch;
                    pitchDelta += padPitch;
                }
            }

            // Camera yaw shares the wire heading convention (increasing yaw turns the view right); positive
            // input yaw deltas orbit the camera the other way, as the camera controls always have.
            yawDelta = -yawDelta;
            _cameraYawInputThisFrame = yawDelta != 0;
            float yawBeforeCoast = CameraYaw;
            CoastChaseCamera(dt);
            cameraChanged |= CameraYaw != yawBeforeCoast;

            // Mode toggling shortcuts
            if (_inputState.WasActionTriggered(InputAction.ToggleCameraMode))
            {
                ToggleCameraMode();
                cameraChanged = true;
            }

            if (_inputState.WasActionTriggered(InputAction.ToggleFreeCam))
            {
                ToggleFreeCam();
                cameraChanged = true;
            }

            // FreeCam Handling
            if (_camera.Mode == CameraMode.FreeCam)
            {
                float flySpeed = _inputState.IsWalking ? 6.0f : 18.0f; // yalms/sec
                var moveDelta = Vector3.Zero;
                if (_inputState.IsActionHeld(InputAction.MoveForward)) moveDelta.Z += flySpeed * dt;
                if (_inputState.IsActionHeld(InputAction.MoveBackward)) moveDelta.Z -= flySpeed * dt;
                if (_inputState.IsActionHeld(InputAction.StrafeLeft) || _inputState.IsActionHeld(InputAction.TurnLeft)) moveDelta.X -= flySpeed * dt;
                if (_inputState.IsActionHeld(InputAction.StrafeRight) || _inputState.IsActionHeld(InputAction.TurnRight)) moveDelta.X += flySpeed * dt;

                if (pad.IsConnected)
                {
                    var padSettings = _profile.GamepadSettings ?? new GamepadSettings();
                    var leftStick = GamepadState.ApplyRadialDeadzone(pad.LeftThumb, padSettings.LeftStickDeadzone);
                    moveDelta.X += leftStick.X * flySpeed * dt;
                    moveDelta.Z += leftStick.Y * flySpeed * dt;
                }

                lock (_freeCamLock)
                {
                    if (_pendingFreeCamLook is { } look)
                    {
                        _camera.SetFreeCamPose(_camera.Position, look.Pitch, look.Yaw, _camera.AspectRatio);
                        CameraPitch = look.Pitch;
                        CameraYaw = look.Yaw;
                        _pendingFreeCamLook = null;
                    }
                }
                _camera.MoveFreeCam(moveDelta, pitchDelta, yawDelta);
                CameraPitch = _camera.Pitch;
                CameraYaw = _camera.Yaw;
                CameraUpdated?.Invoke(CameraPitch, CameraYaw, CameraDistance);
                return;
            }

            // Reset Camera shortcut
            if (_inputState.WasActionTriggered(InputAction.ResetCamera))
            {
                uint localId = GetOrResolveLocalServerId();
                if (localId != 0 && _world.TryGetByServerId(localId, out var localEnt) && localEnt != null)
                {
                    CameraYaw = LocalHeadingDegrees(localEnt);
                }
                CameraPitch = _camera.Mode == CameraMode.FirstPerson ? FirstPersonPitch : DefaultCameraPitch;
                cameraChanged = true;
            }

            if (pitchDelta != 0 || yawDelta != 0 || zoomDelta != 0)
            {
                float minPitch = _camera.Mode == CameraMode.ThirdPersonOrbital ? -15.0f : -80.0f;
                CameraPitch = Math.Clamp(CameraPitch + pitchDelta, minPitch, 80.0f);
                CameraYaw = NormalizeDegrees(CameraYaw + yawDelta);

                // Smooth First-Person / Orbital transition on zoom
                if (_camera.Mode == CameraMode.FirstPerson && zoomDelta > 0)
                {
                    CameraMode = CameraMode.ThirdPersonOrbital;
                    CameraDistance = FirstPersonExitDistance;
                }
                else if (_camera.Mode == CameraMode.ThirdPersonOrbital && CameraDistance <= FirstPersonZoomThreshold && zoomDelta < 0)
                {
                    CameraMode = CameraMode.FirstPerson;
                    CameraDistance = FirstPersonCameraDistance;
                }
                else
                {
                    CameraDistance = Math.Clamp(CameraDistance + zoomDelta, MinCameraDistance, MaxCameraDistance);
                }

                cameraChanged = true;
            }

            if (ClampLockOnCamera()) cameraChanged = true;

            // Update underlying ViewportCamera matrices and frustum
            var targetPos = Vector3.Zero;
            uint targetServerId = GetOrResolveLocalServerId();
            if (targetServerId != 0 && _world.TryGetByServerId(targetServerId, out var targetEnt) && targetEnt != null)
            {
                targetPos = targetEnt.Position;
            }
            float lockDistance = LockOnZoomedDistance(dt);
            // The view re-aims at the target on the same eased blend as the zoom (retail recording 2026-10-03).
            var aimTarget = _camera.Mode == CameraMode.ThirdPersonOrbital ? GetLockOnTarget() : null;
            if (aimTarget is { IsSpawned: true })
            {
                _lastAimPoint = aimTarget.Position; // kept while the aim eases back out
                _lastAimEntity = aimTarget;
            }
            _camera.AimPoint = _lastAimPoint;
            _camera.AimBlend = LockOnAimBlend = _lastAimPoint != null ? LockOnAimWeight * _lockZoomBlend * _lockZoomBlend * (3f - (2f * _lockZoomBlend)) : 0f;
            if (_lockZoomBlend <= 0f)
            {
                _lastAimPoint = null;
                _lastAimEntity = null;
            }
            _camera.Update(targetPos, CameraPitch, CameraYaw, lockDistance, _camera.AspectRatio);

            if (cameraChanged)
            {
                CameraUpdated?.Invoke(CameraPitch, CameraYaw, CameraDistance);
            }
        }

        private uint GetOrResolveLocalServerId()
        {
            if (_localPlayer.ServerId != 0) return _localPlayer.ServerId;

            foreach (var ent in _world.Entities)
            {
                if (ent.Type == EntityType.Player)
                {
                    _localPlayer.ServerId = ent.ServerId;
                    return ent.ServerId;
                }
            }
            return 0;
        }

        /// <summary>LandSandBoat's Healing animation status (<c>xi.animation.HEALING</c>), sent in S2C 0x037.</summary>
        public const byte StatusHealing = Gordian.Core.Animation.RestPosture.StatusHealing;

        /// <summary>LandSandBoat's Sit animation status (<c>xi.animation.SIT</c>), sent in S2C 0x037.</summary>
        public const byte StatusSitting = Gordian.Core.Animation.RestPosture.StatusSitting;

        /// <summary>
        /// Whether a control lock (routine op 0x2E) of a routine the player's character is playing holds it at
        /// <paramref name="now"/>, leaving out the sources the player chose to ignore (<c>/actionfreeze</c>, unless the server's
        /// <see cref="Gordian.Core.Config.FeatureRestrictions.ActionFreezeOverride"/> bit forbids it). #511.
        /// </summary>
        internal bool IsActionFrozen(WorldEntity localEnt, long now)
        {
            var locks = localEnt.Animation.ControlLocksAt(now);
            if (locks == Gordian.Core.Animation.ActionFreezeSource.None) return false;
            var ignored = _actionService?.ActionFreeze.GetIgnored(_actionService.Profile) ?? Gordian.Core.Animation.ActionFreezeSource.None;
            return (locks & ~ignored) != 0;
        }

        private bool _healCancelSent;
        private readonly SeatedMovementHold _seatedHold = new();

        /// <summary>
        /// Moving while resting or sitting stands the character up (the maintainer's request, round 3; /sit in #343 round 1):
        /// any movement input (keys, stick, auto-run) while the server reports the Healing status sends /heal off (C2S 0x0E8),
        /// while it reports Sit, /sit off (C2S 0x0EA), or while it reports a chair status (63-73), /sitchair off (C2S 0x113,
        /// #379), once; it is sent again only after the status has changed. LandSandBoat
        /// does not end a sit on movement by itself (<c>c2s/0x015_pos.cpp</c> leaves the animation alone, <c>0x0ea_sit.cpp</c>
        /// sets it), so without the /sit off the server would keep the character sitting. The character stays rooted until
        /// the stand-up has played (<see cref="SeatedMovementHold"/>).
        /// </summary>
        private void UpdateHealCancel()
        {
            byte status = _localPlayer.ServerStatus;
            int chair = Gordian.Core.Animation.RestPosture.ChairFor(status);
            if (_actionService == null || (status != StatusHealing && status != StatusSitting && chair < 0))
            {
                _healCancelSent = false;
                return;
            }
            if (_healCancelSent || !HasMovementInput()) return;
            _healCancelSent = true;
            var service = _actionService;
            bool sitting = status == StatusSitting;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                // In a chair (#379), /sitchair off (C2S 0x113 mode Off); LandSandBoat ends it like /sit off.
                var result = chair >= 0
                    ? await service.SitChairAsync((uint)chair, Gordian.Core.Network.Packets.RestMode.Off).ConfigureAwait(false)
                    : sitting
                        ? await service.SitAsync(Gordian.Core.Network.Packets.RestMode.Off).ConfigureAwait(false)
                        : await service.HealAsync(Gordian.Core.Network.Packets.RestMode.Off).ConfigureAwait(false);
                string what = chair >= 0 ? "in a chair" : sitting ? "sitting" : "healing";
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Input, $"Moved while {what}: {result.Message}");
            });
        }

        /// <summary>
        /// The movement keys as a stick: Move Left / Right (<see cref="InputAction.TurnLeft"/> / <see cref="InputAction.TurnRight"/>,
        /// A / D on the compact keyboard) its X, Move Up / Down (W / S) its Y, at full tilt (a diagonal is scaled to 1).
        /// </summary>
        private Vector2 KeyboardLeftStick()
        {
            float x = 0f, y = 0f;
            if (_inputState.IsActionHeld(InputAction.TurnRight)) x += 1.0f;
            if (_inputState.IsActionHeld(InputAction.TurnLeft)) x -= 1.0f;
            if (_inputState.IsActionHeld(InputAction.MoveForward)) y += 1.0f;
            if (_inputState.IsActionHeld(InputAction.MoveBackward)) y -= 1.0f;
            var stick = new Vector2(x, y);
            return stick.LengthSquared() > 1f ? Vector2.Normalize(stick) : stick;
        }

        /// <summary>The camera pan keys (<see cref="InputAction.CameraPanLeft"/> / <see cref="InputAction.CameraPanRight"/>, Q / E) as the right stick pushed fully sideways.</summary>
        private Vector2 KeyboardRightStick()
        {
            float x = 0f;
            if (_inputState.IsActionHeld(InputAction.CameraPanRight)) x += 1.0f;
            if (_inputState.IsActionHeld(InputAction.CameraPanLeft)) x -= 1.0f;
            return new Vector2(x, 0f);
        }

        private bool HasMovementInput()
        {
            if (_inputState.AutorunActive || _mouseStick != Vector2.Zero) return true;
            foreach (var action in new[] { InputAction.MoveForward, InputAction.MoveBackward, InputAction.TurnLeft, InputAction.TurnRight, InputAction.StrafeLeft, InputAction.StrafeRight })
            {
                if (_inputState.IsActionHeld(action)) return true;
            }
            var pad = _inputState.CurrentGamepad;
            return pad.IsConnected && GamepadState.ApplyRadialDeadzone(pad.LeftThumb, (_profile.GamepadSettings ?? new GamepadSettings()).LeftStickDeadzone) != Vector2.Zero;
        }

        private void UpdateLocomotion(TimeSpan elapsed)
        {
            UpdateHealCancel();
            if (_camera.Mode == CameraMode.FreeCam && !CameraOverride.IsPosed)
            {
                // In FreeCam, player entity remains stationary while camera flies (a /campose pose holds the free camera,
                // so the character moves, #766)
                return;
            }

            uint localServerId = GetOrResolveLocalServerId();
            if (localServerId == 0) return;
            if (!_world.TryGetByServerId(localServerId, out var localEnt) || localEnt == null)
            {
                // After a zone change clears the world, before the S2C 0x00A login (about 0.8 s on retail): start alive (#579).
                localEnt = new PlayerEntity(localServerId, 0)
                {
                    IsSpawned = true,
                    Hpp = _localPlayer.EntitySeedHpp,
                };
                _world.UpsertEntity(localEnt);
            }
            // The player's status (S2C 0x037) on its entity, also when the entity was made after the status came (#343).
            // Not while the server sends the living character away: status 3 there is no death (round 2 of the 2026-11-03 test).
            if (!_localPlayer.IsVanishing) localEnt.AnimationState = _localPlayer.ServerStatus;
            localEnt.Mount = _localPlayer.Mount;

            float dt = (float)elapsed.TotalSeconds;
            _tickSeconds = dt;
            _locomotionTick++;

            // Server placements (warps, draw-ins, charm) win over local movement: apply them before moving.
            if (_localPlayer.TryTakePositionCorrection(out var correctedPosition, out byte correctedDirection))
            {
                if (correctedPosition is { } placed)
                {
                    localEnt.Position = placed;
                    _airborne = false; // a placement in mid-air holds until the player moves
                    _fallSpeed = 0.0f;
                    if ((EffectiveCollision & CollisionLayers.Ground) != 0 && _world.Collision is { } mesh
                        && TryFindGround(mesh, placed, FootRadius, out var ground) && MathF.Abs(ground.Height - placed.Y) <= PlacedOnFloorTolerance)
                    {
                        StartSlide(mesh, localEnt, ground);
                    }
                }
                bool turned = localEnt.Direction != correctedDirection;
                localEnt.Direction = correctedDirection;
                // The view goes behind a heading the server or an event sets, as retail's does (#746 first person, #1087 third).
                if (turned && ViewFollowsServerTurn(localEnt))
                {
                    TurnViewBehind(localEnt, "server placement");
                    CameraUpdated?.Invoke(CameraPitch, CameraYaw, CameraDistance);
                }
                CancelKnockback(); // a server placement ends any slide
            }

            // Building interiors near the player are drawn and walked (#68).
            _world.SubAreas.Update(localEnt.Position);

            // Zone-in (S2C 0x00A): stand on the floor under the arrival position once the zone's collision is there.
            if (_localPlayer.GroundSettlePending && _world.Collision != null)
            {
                _localPlayer.ClearGroundSettle();
                SettleOnGround(localEnt);
                _camera.ResetFollowHeight();
                ArrivalSettleCount++;
                _ticksSinceSettle = 0;
            }
            else if (_ticksSinceSettle < int.MaxValue)
            {
                _ticksSinceSettle++;
            }

            // Zone-in (S2C 0x00A, #588): the camera starts behind the player's arrival heading, as in retail, instead of
            // keeping the previous zone's angle; held movement keys are camera-relative, so they now walk away from the
            // zone line. Taken apart from the ground settle, which can run before the zone-entered notice arrives.
            // From the zone-in until the reveal no input moves or turns the player (ArrivalHeld, round 2 of the 2026-11-20
            // test: the 0x00A came while the fade was still going, and held keys turned the player before the black).
            if (_arrivalFacingPending)
            {
                _arrivalFacingPending = false;
                FaceArrival(localEnt, "zone-in");
                _arrivalRevealPending = true;
                _arrivalSawBlock = InputBlocked;
                _arrivalHoldSeconds = 0.0f;
                _arrivalWatchTicks = 0;
                _arrivalWatchDirection = localEnt.Direction;
            }
            else if (_arrivalRevealPending || _arrivalWatchTicks > 0)
            {
                // Log whatever turns the player from the zone-in until 10 s after the reveal (wire heading and degrees).
                if (localEnt.Direction != _arrivalWatchDirection)
                {
                    Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Lifecycle,
                        $"Zone-in watch: heading {_arrivalWatchDirection} -> {localEnt.Direction} (wire; {LocalHeadingDegrees(localEnt):F0} deg), camera yaw {CameraYaw:F0} deg, input blocked {InputBlocked}, held {_arrivalRevealPending}, speed {localEnt.Speed}.");
                    _arrivalWatchDirection = localEnt.Direction;
                }
                if (_arrivalRevealPending)
                {
                    _arrivalHoldSeconds += dt;
                    if (InputBlocked) _arrivalSawBlock = true;
                    string? release = _arrivalSawBlock && !InputBlocked ? "reveal"
                        : !_arrivalSawBlock && _arrivalHoldSeconds >= ArrivalUngatedHoldSeconds ? "no loading screen"
                        : _arrivalHoldSeconds >= ArrivalMaxHoldSeconds ? "time limit"
                        : null;
                    if (release != null)
                    {
                        _arrivalRevealPending = false;
                        _arrivalWatchTicks = ArrivalWatchTicks;
                        FaceArrival(localEnt, release);
                    }
                }
                else
                {
                    _arrivalWatchTicks--;
                }
            }

            // A zone change ends auto-run: it is not carried into the next zone (round 2 of in-game testing).
            ushort zone = _world.CurrentZoneId;
            if (zone != _lastZoneId)
            {
                _lastZoneId = zone;
                _inputState.AutorunActive = false;
                localEnt.Animation.ClearControlLocks(); // no action freeze crosses a zone line
            }

            // Zoning (the screen is black, or the zone-in waits for its reveal: ArrivalHeld): no input moves the player, as in
            // retail, and auto-run stops. The Mog House Layout has the keys and the view too (#93).
            if (InputBlocked || _arrivalRevealPending || _actionService?.Menus.MogHouseLayout.Active == true)
            {
                _inputState.AutorunActive = false;
                localEnt.Speed = 0;
                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            // Locked by the server (an event) or charmed (the server drives the character): no input movement.
            bool serverDriven = _localPlayer.IsMovementLocked || localEnt is PlayerEntity { IsCharmed: true };
            bool seated = !serverDriven
                && _seatedHold.IsRooted(_localPlayer.ServerStatus, localEnt.Animation, System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency);
            if (serverDriven)
            {
                localEnt.Speed = 0;
                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            var previousPlatforms = _platforms;
            double previousClock = _platformClock;
            long previousOffset = _platformClockOffset;
            EvaluatePlatforms();
            ZoneDoors.EvaluateClosed(_world.Collision, _world, _closedDoors);
            // Where the present legs put the platforms at the last tick, for one that has moved far since; with the clock corrected
            // in between, the two can't be compared. Their heights now are then read again: the network thread may have been
            // half way through writing a new leg, and that one height would take a rider to the other stop.
            var retraced = Array.Empty<PlatformHeight>();
            if (PlatformMovedFar(previousPlatforms))
            {
                retraced = MovingPlatforms.Evaluate(_world.Collision, _world, previousClock);
                EvaluatePlatforms();
                if (previousOffset != _platformClockOffset) retraced = Array.Empty<PlatformHeight>();
            }
            LogPlatformJumps(previousPlatforms, retraced);
            RideMovingPlatform(localEnt, previousPlatforms, retraced);
            DropThroughOpenedDoor(localEnt);

            // A fall, once started by stepping off a height, continues whether or not the player keeps moving.
            if (_airborne) FallStep(localEnt, dt);

            // Resting or sitting, and standing up from either, roots the player in place (#343), but the floor still moves it: a
            // lift carries it, and it falls through a trap door that opens under it (retail, /heal on Castle Oztroja's _478, #1448).
            if (seated)
            {
                localEnt.Speed = 0;
                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            // A knockback slides the player on top of whatever it does itself.
            StepKnockback(localEnt, dt);

            // An action freeze (a control lock of a routine the player is playing) or the server's 0x037 FreezeFlag holds the
            // player's own movement and turning only (#511): falls, moving platforms and knockback still move it. Stun, sleep,
            // petrification and terror hold them the same way, bind only the movement (#540): the server enforces none of
            // these, and no option lifts them. Auto-run is kept, so it carries on when the effect wears off.
            var hold = _localPlayer.MovementHold;
            _inputRooted = hold == PlayerMovementHold.Rooted;
            if (hold == PlayerMovementHold.Immobile || _localPlayer.IsServerFrozen || IsActionFrozen(localEnt, localEnt.Animation.Now))
            {
                localEnt.Speed = 0;
                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            // Check gamepad analog left stick
            var pad = _inputState.CurrentGamepad;
            var padSettings = _profile.GamepadSettings ?? new GamepadSettings();
            Vector2 leftStick = pad.IsConnected
                ? GamepadState.ApplyRadialDeadzone(pad.LeftThumb, padSettings.LeftStickDeadzone)
                : Vector2.Zero;
            // The movement keys are a virtual left stick (W / S up and down, A / D left and right on the compact keyboard),
            // taken while the stick itself is idle, so they move exactly as the stick does (round 5 of the 2026-11-03 test:
            // the maintainer on retail).
            if (leftStick == Vector2.Zero) leftStick = KeyboardLeftStick();
            // Then the held left mouse button (#1285), which always runs relative to the view.
            bool mouseMove = leftStick == Vector2.Zero && _mouseStick != Vector2.Zero;
            if (mouseMove) leftStick = _mouseStick;

            // Lock-On Locomotion:
            // When locked onto a target, the character continuously faces the target directly.
            // Locomotion moves the character forward/backward or strafes left/right relative to the target line,
            // assigning LocomotionDirection accordingly without rotating character away from target.
            WorldEntity? lockTgt = GetLockOnTarget();

            if (lockTgt != null && lockTgt.IsSpawned)
            {
                float toTgtX = lockTgt.Position.X - localEnt.Position.X;
                float toTgtZ = lockTgt.Position.Z - localEnt.Position.Z;
                float distSq = (toTgtX * toTgtX) + (toTgtZ * toTgtZ);

                float lockFwd = 0f;
                if (_inputState.AutorunActive && leftStick.Y <= 0f) lockFwd += 1.0f;

                float lockStrafe = 0f;
                if (_inputState.IsActionHeld(InputAction.StrafeRight)) lockStrafe += 1.0f;
                if (_inputState.IsActionHeld(InputAction.StrafeLeft)) lockStrafe -= 1.0f;

                if (leftStick != Vector2.Zero)
                {
                    lockFwd += leftStick.Y;
                    lockStrafe += leftStick.X;
                }

                float inputLen = MathF.Sqrt(lockFwd * lockFwd + lockStrafe * lockStrafe);
                if (inputLen > 0.001f)
                {
                    if (inputLen > 1.0f)
                    {
                        lockFwd /= inputLen;
                        lockStrafe /= inputLen;
                    }

                    // Facing toward the target starts once the player moves (never on the engage or lock frame), at the
                    // stick-turn rate rather than as a snap (#137, provisional: see docs/input/console-and-input.md).
                    if (distSq > 0.0001f) FaceTarget(localEnt, toTgtX, toTgtZ, dt);

                    float inputAngle = MathF.Atan2(lockStrafe, lockFwd);
                    if (MathF.Abs(inputAngle) <= (MathF.PI / 4.0f))
                    {
                        localEnt.LocomotionDirection = LocomotionDirection.Forward;
                    }
                    else if (MathF.Abs(inputAngle) >= (3.0f * MathF.PI / 4.0f))
                    {
                        localEnt.LocomotionDirection = LocomotionDirection.Backward;
                    }
                    else if (inputAngle > 0f)
                    {
                        localEnt.LocomotionDirection = LocomotionDirection.Right;
                    }
                    else
                    {
                        localEnt.LocomotionDirection = LocomotionDirection.Left;
                    }

                    bool walking = _inputState.IsWalking || (leftStick != Vector2.Zero && leftStick.Length() < padSettings.WalkTiltThreshold);
                    float speedYalmsPerSec = MoveSpeedYalms(localEnt, localEnt.LocomotionDirection, walking);
                    localEnt.Speed = SpeedByte(speedYalmsPerSec);
                    float distance = speedYalmsPerSec * dt;

                    var fwd = WorldEntity.ForwardOf(LocalHeadingRadians(localEnt));
                    var right = WorldEntity.RightOf(LocalHeadingRadians(localEnt));
                    float dx = (fwd.X * lockFwd + right.X * lockStrafe) * distance;
                    float dz = (fwd.Y * lockFwd + right.Y * lockStrafe) * distance;

                    MoveByInput(localEnt, dx, dz);

                    // Re-align facing to target after displacement
                    toTgtX = lockTgt.Position.X - localEnt.Position.X;
                    toTgtZ = lockTgt.Position.Z - localEnt.Position.Z;
                    if ((toTgtX * toTgtX) + (toTgtZ * toTgtZ) > 0.0001f) FaceTarget(localEnt, toTgtX, toTgtZ, dt);
                }
                else
                {
                    localEnt.Speed = 0;
                    localEnt.LocomotionDirection = LocomotionDirection.Forward;
                }

                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            // Auto-run (retail, the maintainer's check 2026-10-10): the character keeps running the way it faces; left and
            // right (keys or stick) steer it round in an arc and it carries on the new way; running backwards (the back
            // key, which InputState handles, or the stick pulled back) ends it.
            if (_inputState.AutorunActive && leftStick != Vector2.Zero && leftStick.Y < -AutorunCancelStickY && MathF.Abs(leftStick.Y) >= MathF.Abs(leftStick.X))
            {
                _inputState.AutorunActive = false;
            }
            if (_inputState.AutorunActive)
            {
                float steer = Math.Clamp(leftStick.X, -1.0f, 1.0f);
                if (steer != 0f)
                {
                    SetLocalHeading(localEnt, LocalHeadingDegrees(localEnt) + (steer * _profile.TurnSpeedDegreesPerSec * dt));
                }
                localEnt.LocomotionDirection = LocomotionDirection.Forward;
                FollowHeadingWithCamera(localEnt, dt);

                float autoSpeed = MoveSpeedYalms(localEnt, LocomotionDirection.Forward, _inputState.IsWalking);
                localEnt.Speed = SpeedByte(autoSpeed);
                float autoDistance = autoSpeed * dt;
                var autoFwd = WorldEntity.ForwardOf(LocalHeadingRadians(localEnt));
                MoveByInput(localEnt, autoFwd.X * autoDistance, autoFwd.Y * autoDistance);
                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            // Camera-Relative 3D Locomotion (Standard FFXI Type A)
            if (leftStick != Vector2.Zero && (mouseMove || padSettings.LocomotionMode == GamepadLocomotionMode.CameraRelative))
            {
                // Angle relative to Camera Yaw: stick Up (0, 1) is 0 offset, Right (1, 0) is +90, Down is +180, Left is -90.
                // Increasing heading turns right on screen, so camera-right is CameraYaw + 90.
                float stickAngleDeg = MathF.Atan2(leftStick.X, leftStick.Y) * (180.0f / MathF.PI);
                TurnTowards(localEnt, NormalizeDegrees(CameraYaw + stickAngleDeg), dt);
                localEnt.LocomotionDirection = LocomotionDirection.Forward;
                // The camera swings in behind the run for every direction but (nearly) straight back (#1085). Rooted by
                // bind the player only turns, and a camera chasing it would spin the view on the spot.
                if (!_inputRooted && MathF.Abs(stickAngleDeg) < CameraFollowMaxStickDegrees) FollowHeadingWithCamera(localEnt, dt);

                bool walking = leftStick.Length() < padSettings.WalkTiltThreshold || _inputState.IsWalking;
                float speedYalmsPerSec = MoveSpeedYalms(localEnt, LocomotionDirection.Forward, walking);
                localEnt.Speed = SpeedByte(speedYalmsPerSec);
                float distance = speedYalmsPerSec * dt;

                var fwd = WorldEntity.ForwardOf(LocalHeadingRadians(localEnt));
                MoveByInput(localEnt, fwd.X * distance, fwd.Y * distance);
                LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
                return;
            }

            // 1. Determine Forward/Backward intent (the movement keys are in the stick, above)
            float forwardInput = 0;

            // Character-relative analog stick injection
            if (leftStick != Vector2.Zero && padSettings.LocomotionMode == GamepadLocomotionMode.CharacterRelative)
            {
                forwardInput += leftStick.Y;
            }

            // 2. Determine Strafe intent, and Turn intent from the gamepad's tank-style mode (the stick, keys included).
            float turnInput = 0;
            if (leftStick != Vector2.Zero && padSettings.LocomotionMode == GamepadLocomotionMode.CharacterRelative)
            {
                turnInput += leftStick.X;
            }

            float strafeInput = 0;
            if (_inputState.IsActionHeld(InputAction.StrafeLeft)) strafeInput -= 1.0f;
            if (_inputState.IsActionHeld(InputAction.StrafeRight)) strafeInput += 1.0f;

            // 3. Update Heading if turning
            if (turnInput != 0)
            {
                // Positive turn input (stick right) turns right, which is an increasing wire heading.
                SetLocalHeading(localEnt, LocalHeadingDegrees(localEnt) + (turnInput * _profile.TurnSpeedDegreesPerSec * dt));
            }

            // 4. Calculate displacement
            bool isMoving = forwardInput != 0 || strafeInput != 0;

            if (isMoving)
            {
                if (forwardInput < 0 && MathF.Abs(forwardInput) >= MathF.Abs(strafeInput))
                {
                    localEnt.LocomotionDirection = LocomotionDirection.Backward;
                }
                else if (strafeInput > 0 && MathF.Abs(strafeInput) > MathF.Abs(forwardInput))
                {
                    localEnt.LocomotionDirection = LocomotionDirection.Right;
                }
                else if (strafeInput < 0 && MathF.Abs(strafeInput) > MathF.Abs(forwardInput))
                {
                    localEnt.LocomotionDirection = LocomotionDirection.Left;
                }
                else
                {
                    localEnt.LocomotionDirection = LocomotionDirection.Forward;
                }

                float speedYalmsPerSec = MoveSpeedYalms(localEnt, localEnt.LocomotionDirection, _inputState.IsWalking);
                localEnt.Speed = SpeedByte(speedYalmsPerSec);
                float distance = speedYalmsPerSec * dt;

                // Normalize diagonal movement
                if (forwardInput != 0 && strafeInput != 0)
                {
                    distance /= MathF.Sqrt(2.0f);
                }

                var fwd = WorldEntity.ForwardOf(LocalHeadingRadians(localEnt));
                var right = WorldEntity.RightOf(LocalHeadingRadians(localEnt));
                float dx = (fwd.X * forwardInput + right.X * strafeInput) * distance;
                float dz = (fwd.Y * forwardInput + right.Y * strafeInput) * distance;

                MoveByInput(localEnt, dx, dz);
            }
            else
            {
                localEnt.Speed = 0;
                localEnt.LocomotionDirection = LocomotionDirection.Forward;
            }

            LocomotionUpdated?.Invoke(localEnt.Position, localEnt.Direction, localEnt.Speed);
        }

        /// <summary>
        /// Bind holds this tick's input movement (#540): set by <see cref="UpdateLocomotion"/> before any input moves the player.
        /// </summary>
        private bool _inputRooted;

        /// <summary>
        /// Moves the player by the displacement its own input asks for, unless bind roots it (#540): then the player only turns,
        /// standing (speed 0, so the server and the animation see it stand).
        /// </summary>
        private void MoveByInput(WorldEntity localEnt, float dx, float dz)
        {
            if (_inputRooted)
            {
                localEnt.Speed = 0;
                localEnt.LocomotionDirection = LocomotionDirection.Forward;
                return;
            }
            MoveHorizontally(localEnt, dx, dz);
        }

        /// <summary>
        /// Moves the player across the ground by a horizontal displacement and settles it onto the floor there. Height is
        /// only settled when the player moves: a placement in mid-air (<c>/moveto</c> or <c>!pos</c> with a height) holds
        /// until the next step, which drops the player onto whatever is below, e.g. a ledge it was lifted above.
        /// </summary>
        private void MoveHorizontally(WorldEntity localEnt, float dx, float dz)
        {
            var layers = EffectiveCollision;
            var start = localEnt.Position;
            var target = new Vector3(start.X + dx, start.Y, start.Z + dz);

            // Characters stop the player briefly (the legacy soft bump), then let it through.
            if ((layers & CollisionLayers.Entities) != 0 && !_entityBump.TryMove(_world, localEnt, start, target, _tickSeconds))
            {
                target = start;
            }

            var collision = _world.Collision;
            if (collision != null && (layers & CollisionLayers.Walls) != 0 && target != start)
            {
                target = ResolveWallsAndDoors(collision, start, target);

                // The shaft doors keep the player out of an elevator shaft unless its platform is at the player's level.
                if (MovingPlatforms.EntersEmptyShaft(_platforms, start, target, StepUpHeight)) target = start;

                // A riser lower than a step that carries a 60-degree face stops the feet too (#632).
                if ((layers & CollisionLayers.Ground) != 0 && !_airborne && target != start)
                {
                    target = LimitLowWalls(collision, start, target);
                }

                // Never step off the collision mesh onto nothing (a gap, a cliff top out of reach): stay put instead.
                if ((layers & CollisionLayers.Ground) != 0 &&
                    TryFindGround(collision, start, 0.0f, out _) &&
                    !TryFindGround(collision, target, 0.0f, out _))
                {
                    target = start;
                }

                // Too steep to walk up (#610), or back up while sliding down it: move along the slope instead, or stay put.
                if ((layers & CollisionLayers.Ground) != 0 && target != start)
                {
                    target = LimitClimb(collision, start, target);
                }
            }

            localEnt.Position = target;
            if (!_airborne) SnapToGround(localEnt); // an airborne player's height is owned by FallStep
        }

        /// <summary>
        /// Where a move ends against the zone's walls and its closed doors, which fill their doorway (the collision soup has
        /// none of their leaves).
        /// </summary>
        private Vector3 ResolveWallsAndDoors(ZoneCollisionMesh collision, Vector3 start, Vector3 target) =>
            ZoneDoors.Resolve(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_closedDoors), start,
                collision.ResolveWalls(start, target, BodyRadius, StepUpHeight, BodyHeight), BodyRadius, StepUpHeight, BodyHeight);

        /// <summary>
        /// Puts the camera behind the player's heading (#588): the zone-in heading of S2C 0x00A, as retail starts the view.
        /// </summary>
        private void FaceArrival(WorldEntity localEnt, string when)
        {
            CameraYaw = LocalHeadingDegrees(localEnt);
            ArrivalFacingCount++;
            CameraUpdated?.Invoke(CameraPitch, CameraYaw, CameraDistance);
            Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Lifecycle,
                $"Zone-in facing ({when}): heading {localEnt.Direction} (wire; {CameraYaw:F0} deg), camera behind it.");
        }

        /// <summary>
        /// Keeps the local player off faces steeper than <see cref="CollisionSettings.MaxSlopeDegrees"/>, and off faces with the wall bit (#610): a
        /// move that would rise onto one keeps only its part along the slope (across it, or down), re-checked against walls; with nothing left, the
        /// player stays put. A steep face no taller than a step (a curb's lip, a
        /// small bump) is still stepped up, so stairs and the calibrated step-up are untouched. Local player only: remote
        /// players and NPCs go where the server puts them.
        /// </summary>
        private Vector3 LimitClimb(ZoneCollisionMesh collision, Vector3 start, Vector3 target)
        {
            if (!ClimbsTooSteep(collision, start, target, out Vector3 normal)) return target;

            var downhill = new Vector2(normal.X, normal.Z);
            if (downhill.LengthSquared() > 1e-8f)
            {
                downhill = Vector2.Normalize(downhill);
                var move = new Vector2(target.X - start.X, target.Z - start.Z);
                float into = Vector2.Dot(move, downhill); // negative: uphill
                if (into < 0.0f)
                {
                    move -= downhill * into;
                    if (move.LengthSquared() > 1e-8f)
                    {
                        var slid = collision.ResolveWalls(start, new Vector3(start.X + move.X, start.Y, start.Z + move.Y), BodyRadius, StepUpHeight, BodyHeight);
                        if (TryFindGround(collision, slid, 0.0f, out _) && !ClimbsTooSteep(collision, start, slid, out _)) return slid;
                    }
                }
            }
            return start;
        }

        /// <summary>
        /// Keeps the local player's feet from stepping up a riser lower than a step onto a 60-degree face (#632,
        /// <see cref="ZoneCollisionMesh.CrossesLowWall"/>): a move into one keeps only its part along the riser, re-checked
        /// against walls; with nothing left, the player stops just short of it (where the stop is does not depend on the tick
        /// size). Curbs and stair risers under floors are stepped up as before.
        /// </summary>
        private Vector3 LimitLowWalls(ZoneCollisionMesh collision, Vector3 start, Vector3 target)
        {
            if (!collision.CrossesLowWall(start, target, StepUpHeight, FootRadius, RoundedStepHeight, MaxFallDistance, out Vector3 normal, out float distance)) return target;

            var across = new Vector2(normal.X, normal.Z);
            if (across.LengthSquared() > 1e-8f)
            {
                across = Vector2.Normalize(across);
                var move = new Vector2(target.X - start.X, target.Z - start.Z);
                move -= across * Vector2.Dot(move, across); // only the part along the face
                if (move.LengthSquared() > 1e-8f)
                {
                    var slid = collision.ResolveWalls(start, new Vector3(start.X + move.X, start.Y, start.Z + move.Y), BodyRadius, StepUpHeight, BodyHeight);
                    if (TryFindGround(collision, slid, 0.0f, out _)
                        && !collision.CrossesLowWall(start, slid, StepUpHeight, FootRadius, RoundedStepHeight, MaxFallDistance, out _, out _)) return slid;
                }
            }

            // Up to the face, a hair short of it, if there is floor there and nothing else in the way.
            var full = new Vector2(target.X - start.X, target.Z - start.Z);
            float reach = distance - LowWallClearance;
            if (reach > 0.0f)
            {
                var stop = start + (new Vector3(full.X, 0.0f, full.Y) * (reach / full.Length()));
                if (TryFindGround(collision, stop, 0.0f, out _)
                    && !collision.CrossesLowWall(start, stop, StepUpHeight, FootRadius, RoundedStepHeight, MaxFallDistance, out _, out _)) return stop;
            }
            return start;
        }

        /// <summary>How far short of a low wall face (yalms) a blocked move stops (#632).</summary>
        private const float LowWallClearance = 0.01f;

        /// <summary>
        /// Whether the floor at <paramref name="target"/> is higher than the feet at <paramref name="start"/> and on a face too
        /// steep to stand on (<see cref="SlidesOff"/>), or carrying the wall bit and rising more than a step.
        /// </summary>
        private bool ClimbsTooSteep(ZoneCollisionMesh collision, Vector3 start, Vector3 target, out Vector3 normal)
        {
            normal = default;
            if (!TryFindGround(collision, target, FootRadius, out var ground)) return false;
            if (ground.Height >= start.Y - 1e-3f) return false; // level or down (internal -Y is up)
            var triangles = collision.Triangles;
            if ((uint)ground.TriangleIndex >= (uint)triangles.Length) return false; // a moving platform's floor
            ref readonly var face = ref triangles[ground.TriangleIndex];
            if (!SlidesOff(collision, target with { Y = ground.Height }, ground))
            {
                // A face with the wall bit is never climbed (the maintainer's ask, #610 round 3), however gentle.
                float rise = MathF.Max(face.A.Y, MathF.Max(face.B.Y, face.C.Y)) - MathF.Min(face.A.Y, MathF.Min(face.B.Y, face.C.Y));
                if (!face.IsWall || rise <= StepUpHeight) return false;
            }
            normal = ground.Normal;
            return true;
        }

        /// <summary>
        /// Whether a player at <paramref name="feet"/> on <paramref name="ground"/> slides off it: a face steeper than
        /// <see cref="CollisionSettings.MaxSlopeDegrees"/> on a steep stretch taller than a step, followed straight up and down
        /// the slope from the feet to gentler floor. A lower one (a curb's lip, the 0.15-yalm bevels of Southern San d'Oria's
        /// ramp strip, #632) is walked over.
        /// </summary>
        private bool SlidesOff(ZoneCollisionMesh collision, Vector3 feet, in GroundHit ground)
        {
            if (!CollisionSettings.IsTooSteep(ground.Normal)) return false;
            var uphill = Vector3.Normalize(new Vector3(-ground.Normal.X, 0.0f, -ground.Normal.Z)) * SteepProbeSpacing;
            float height = 0.0f;
            for (int side = 0; side < 2; side++)
            {
                var at = feet;
                bool steep = true;
                while (steep)
                {
                    at += side == 0 ? uphill : -uphill;
                    if (!TryFindGround(collision, at, 0.0f, out var next)) return true;
                    float change = side == 0 ? at.Y - next.Height : next.Height - at.Y;
                    if (change <= 0.0f) break; // over the top, or past the foot
                    height += change;
                    if (height > StepUpHeight) return true;
                    at.Y = next.Height;
                    steep = CollisionSettings.IsTooSteep(next.Normal);
                }
            }
            return false;
        }

        /// <summary>Horizontal spacing (yalms) of the floor probes that measure a steep stretch (<see cref="SlidesOff"/>).</summary>
        private const float SteepProbeSpacing = 0.1f;

        /// <summary>
        /// Sets the player's height to the walkable surface under it: the highest floor at most
        /// <see cref="StepUpHeight"/> above its feet, rounded over tread edges by <see cref="FootRadius"/>, so it
        /// climbs stairs and slopes, descends them, and drops off
        /// ledges, but never pops up onto a bridge or upper floor overhead. Leaves the height alone where the zone has
        /// no collision (not yet loaded, or a gap in the mesh) or when ground collision is off. A face too steep to stand on
        /// starts a slide (<see cref="FallStep"/>).
        /// </summary>
        private void SnapToGround(WorldEntity localEnt)
        {
            if ((EffectiveCollision & CollisionLayers.Ground) == 0) return;
            var collision = _world.Collision;
            if (collision == null) return;
            var position = localEnt.Position;
            if (!TryFindGround(collision, position, FootRadius, out var ground)) return;

            // Stairs, slopes and small ledges settle at once; anything deeper is a fall (internal +Y is down).
            if (ground.Height - position.Y > FallThreshold)
            {
                _airborne = true;
                _fallSpeed = 0.0f;
                return;
            }
            localEnt.Position = new Vector3(position.X, ground.Height, position.Z);
            StartSlide(collision, localEnt, ground);
        }

        /// <summary>How near the floor (yalms) a server placement stands on it, and slides if it is too steep; one higher up holds.</summary>
        private const float PlacedOnFloorTolerance = 0.1f;

        /// <summary>Starts a slide (<see cref="FallStep"/>) for a player standing on <paramref name="ground"/> too steep to stand on (#1521).</summary>
        private void StartSlide(ZoneCollisionMesh collision, WorldEntity localEnt, in GroundHit ground)
        {
            if (!SlidesOff(collision, localEnt.Position, ground)) return;
            _airborne = true;
            _fallSpeed = 0.0f;
        }

        /// <summary>
        /// Puts the player on the floor under its feet at once (no fall), for the zone-in position: LandSandBoat sends the
        /// arrival point of a zone line, the centre of the next zone's landing box (e.g. Southern San d'Oria's <c>z6e1</c>,
        /// 4 yalms tall, its centre about two yalms above the street), and the legacy client shows the player standing
        /// (round 1 of in-game testing, 2026-10-12, saw GordianXI's player floating there). The floor is the highest one at
        /// most <see cref="StepUpHeight"/> above the feet and at most <see cref="MaxFallDistance"/> below, or, with none
        /// there (a position under the floor), the highest at most <see cref="ArrivalRiseLimit"/> above; nothing changes
        /// where there is none or ground collision is off.
        /// A zone-in over a lift the server has already placed goes to its car first, at any height of its travel (#1629).
        /// </summary>
        internal void SettleOnGround(WorldEntity localEnt)
        {
            bool zoneIn = _world.ArrivalPosition == null; // else an event left the player here
            _world.ArrivalPosition = localEnt.Position; // a lift the server hasn't sent yet waits under these feet (#1629)
            if ((EffectiveCollision & CollisionLayers.Ground) == 0) return;
            var collision = _world.Collision;
            if (collision == null) return;
            // Until the next tick _platforms holds the last zone's, which miss a closed drop floor under the arrival (#1463).
            EvaluatePlatforms();
            if (zoneIn) MoveToPlacedCar(localEnt);
            // Under the floor (#427): rise onto the highest floor within ArrivalRiseLimit above the feet.
            if (!TryFindGround(collision, localEnt.Position, FootRadius, out var ground)
                && !collision.TryGetGround(localEnt.Position, ArrivalRiseLimit, MaxFallDistance, out ground)) return;
            localEnt.Position = new Vector3(localEnt.Position.X, ground.Height, localEnt.Position.Z);
            _airborne = false;
            _fallSpeed = 0.0f;
            StartSlide(collision, localEnt, ground);
            RideMovingPlatform(localEnt, _platforms, Array.Empty<PlatformHeight>()); // so a lift's first update during the zone-in hold takes the player along (#1629)
            _doorFloorId = DoorFloorUnder(localEnt); // an open door the server sends during the zone-in hold then drops the player
        }

        /// <summary>
        /// Puts a player who zoned in over a lift's travel at the height of its car, when the server placed the car before the
        /// zone's collision was there to settle on; a car placed later takes its rider along (<see cref="TryKeepRiding"/>).
        /// </summary>
        private void MoveToPlacedCar(WorldEntity localEnt)
        {
            var feet = localEnt.Position;
            foreach (var car in _platforms)
            {
                if (car.Platform.IsDoor || car.Waiting || !car.Platform.Contains(feet.X, feet.Z)) continue;
                if (feet.Y < car.Platform.UpperHeight - StepUpHeight || feet.Y > car.Platform.LowerHeight + StepUpHeight) continue;
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Elevator,
                    $"Zone-in over {car.Platform.Id}, already placed: feet {feet.Y:F3} -> {car.Height:F3}");
                localEnt.Position = feet with { Y = car.Height };
                return;
            }
        }

        /// <summary>
        /// Advances a fall by one tick under <see cref="Gravity"/> and lands on the floor below. Horizontal input keeps
        /// moving the player meanwhile, so the higher the drop the further forward it carries, as in the legacy client. Walls
        /// push the body out as it drops, and a face too steep to stand on doesn't end the fall: the player slides down it, at
        /// the speed of a fall (#1503, #1521: retail comes 3 yalms down a 60-degree face in Valkurm Dunes in about 0.4 s).
        /// </summary>
        private void FallStep(WorldEntity localEnt, float dt)
        {
            var layers = EffectiveCollision;
            var collision = _world.Collision;
            if (collision == null || (layers & CollisionLayers.Ground) == 0)
            {
                _airborne = false;
                return;
            }

            var position = localEnt.Position;
            if (!TryFindGround(collision, position, FootRadius, out var ground))
            {
                _airborne = false; // nothing below at all: hold the height rather than fall forever
                return;
            }

            _fallSpeed = MathF.Min(_fallSpeed + (Gravity * dt), MaxFallSpeed);
            float left = _fallSpeed * dt;
            bool falling = true;
            for (int i = 0; falling && left > MinSlideLeft && i < MaxSlideFacesPerTick; i++)
            {
                float drop = ground.Height - position.Y; // negative when the feet are inside a face
                if (drop > left)
                {
                    position.Y += left;
                    break;
                }
                left -= MathF.Max(drop, 0.0f);
                position.Y = ground.Height;
                falling = SlidesOff(collision, position, ground) && TrySlideDown(collision, layers, ref position, ref ground, ref left);
            }

            if ((layers & CollisionLayers.Walls) != 0)
            {
                // Clear of the walls beside the shaft or ledge, which may be off the floor just landed on.
                var clear = ResolveWallsAndDoors(collision, position, position);
                if (clear != position && TryFindGround(collision, clear, FootRadius, out var under))
                {
                    position = clear;
                    if (!falling && under.Height - position.Y > FallThreshold)
                    {
                        falling = true;
                    }
                    else if (!falling)
                    {
                        falling = under.Height > position.Y && SlidesOff(collision, position with { Y = under.Height }, under); // only ever further down
                        position.Y = under.Height;
                    }
                }
            }

            if (!falling)
            {
                _airborne = false;
                _fallSpeed = 0.0f;
            }
            localEnt.Position = position;
        }

        /// <summary>The most faces one tick of a slide crosses (<see cref="FallStep"/>); the rest of the drop is left for the next.</summary>
        private const int MaxSlideFacesPerTick = 4;

        /// <summary>Less of a tick's drop than this (yalms) is float rounding, not a drop still to make.</summary>
        private const float MinSlideLeft = 1e-4f;

        /// <summary>A slide that would come down less than this (yalms) has nowhere to go: the player rests there.</summary>
        private const float MinSlideDrop = 1e-3f;

        /// <summary>
        /// Moves a player resting on the steep <paramref name="ground"/> down it by up to <paramref name="left"/> yalms of height,
        /// or down the crease where it meets another steep face when that is itself too steep to stand on. False, with nothing
        /// moved, when the slide is held (a crease, a wall, no floor below).
        /// </summary>
        private bool TrySlideDown(ZoneCollisionMesh collision, CollisionLayers layers, ref Vector3 position, ref GroundHit ground, ref float left)
        {
            Vector3 down = DownSlope(ground.Normal);
            if (TrySlideAlong(collision, layers, down, ref position, ref ground, ref left, out var blocking)) return true;
            if (blocking is not { } other || !CollisionSettings.IsTooSteep(other.Normal)) return false;

            var crease = Vector3.Cross(ground.Normal, other.Normal);
            if (crease.LengthSquared() < 1e-6f) return false;
            crease = Vector3.Normalize(crease.Y < 0.0f ? -crease : crease); // +Y is down
            if (crease.Y < MathF.Sin(CollisionSettings.MaxSlopeDegrees * (MathF.PI / 180.0f))) return false;
            return TrySlideAlong(collision, layers, crease, ref position, ref ground, ref left, out _);
        }

        /// <summary>The unit direction straight down a face with this normal (internal space, +Y down).</summary>
        private static Vector3 DownSlope(Vector3 normal)
        {
            float across = MathF.Sqrt((normal.X * normal.X) + (normal.Z * normal.Z));
            float up = -normal.Y;
            return new Vector3(normal.X / across * up, across, normal.Z / across * up);
        }

        /// <summary>
        /// One straight piece of a slide: along the unit <paramref name="direction"/> until <paramref name="left"/> is used up or
        /// the floor there is met. False, with nothing moved, when that comes down less than <see cref="MinSlideDrop"/>;
        /// <paramref name="blocking"/> is then the floor that was in the way, null for none.
        /// </summary>
        private bool TrySlideAlong(ZoneCollisionMesh collision, CollisionLayers layers, Vector3 direction, ref Vector3 position,
                                   ref GroundHit ground, ref float left, out GroundHit? blocking)
        {
            blocking = null;
            float reach = left / direction.Y;
            var next = position + new Vector3(direction.X * reach, 0.0f, direction.Z * reach);
            if ((layers & CollisionLayers.Walls) != 0) next = ResolveWallsAndDoors(collision, position, next);
            if (!TryFindGround(collision, next, FootRadius, out var under)) return false;

            float drop = MathF.Min(under.Height - position.Y, left);
            if (drop < MathF.Min(MinSlideDrop, left * 0.5f))
            {
                blocking = under;
                return false;
            }
            position = next with { Y = position.Y + drop };
            ground = under;
            left -= drop;
            return true;
        }

        /// <summary>
        /// The floor under <paramref name="feet"/>: the zone's static collision (rounded over tread edges when
        /// <paramref name="footRadius"/> is positive), or a moving platform's floor above it.
        /// </summary>
        private bool TryFindGround(ZoneCollisionMesh collision, Vector3 feet, float footRadius, out GroundHit ground)
        {
            // On a platform the treads beside it are measured from its floor, not from feet still above it, or the ledge round a
            // Garlaige Citadel plate holds the feet up as it sinks (retail stands on the pressed plate, #1463).
            var from = feet;
            if (footRadius > 0.0f && MovingPlatforms.TryGetPlatformUnder(_platforms, feet, StepUpHeight, MaxFallDistance, out var platform)
                && (!collision.TryGetGround(feet, StepUpHeight, MaxFallDistance, out var under) || under.Height > platform.Height))
            {
                from.Y = MathF.Max(feet.Y, platform.Height); // +Y is down: only ever lower, never up to a platform above the feet
            }
            bool found = footRadius > 0.0f
                ? collision.TryGetSteppedGround(from, StepUpHeight, MaxFallDistance, footRadius, RoundedStepHeight, out ground)
                : collision.TryGetGround(feet, StepUpHeight, MaxFallDistance, out ground);
            return MovingPlatforms.TryOverride(_platforms, feet, StepUpHeight, MaxFallDistance, found, ref ground) || found;
        }

        /// <summary>
        /// Carries a player standing on a moving platform with it, even while it stands still: the legacy client moves
        /// riders itself, and the server keeps whatever position the client reports. A player already riding goes with the
        /// platform however far it moved since the last tick (#1625: a stall of 150 ms takes a fast lift past a step), unless
        /// it jumped (<see cref="MovedAlongItsLeg"/>); then, and for anyone else, only a floor within a step takes the player up.
        /// </summary>
        private void RideMovingPlatform(WorldEntity localEnt, PlatformHeight[] previous, PlatformHeight[] retraced)
        {
            if (_platforms.Length == 0 || _airborne || (EffectiveCollision & CollisionLayers.Ground) == 0) return;
            var feet = localEnt.Position;
            string riding = string.Empty;
            if (TryKeepRiding(feet, previous, retraced, out var platform)
                || (MovingPlatforms.TryGetPlatformUnder(_platforms, feet, StepUpHeight, StepUpHeight, out platform) && !platform.Platform.IsDoor))
            {
                localEnt.Position = feet with { Y = platform.Height };
                riding = platform.Platform.Id;
            }
            if (riding != _ridingPlatformId)
            {
                string nearby = string.Empty;
                foreach (var candidate in _platforms)
                {
                    if (candidate.Platform.Contains(feet.X, feet.Z)) nearby = $" (over {candidate.Platform.Id} at {candidate.Height:F3})";
                }
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Elevator, riding.Length > 0
                    ? $"Riding {riding}: feet {feet.Y:F3} -> {platform.Height:F3}"
                    : $"Stopped riding {_ridingPlatformId}: feet ({feet.X:F2},{feet.Y:F3},{feet.Z:F2}){nearby}");
                _ridingPlatformId = riding;
            }
        }

        /// <summary>
        /// The platform the player rode at the last tick, when it has moved far along its leg since and the feet, still inside
        /// its footprint, are where it was then (a player the server placed elsewhere in the shaft has left it).
        /// </summary>
        private bool TryKeepRiding(Vector3 feet, PlatformHeight[] previous, PlatformHeight[] retraced, out PlatformHeight platform)
        {
            platform = default;
            if (_ridingPlatformId.Length == 0) return false;
            foreach (var last in previous)
            {
                if (last.Platform.IsDoor || last.Platform.Id != _ridingPlatformId) continue;
                if (!last.Platform.Contains(feet.X, feet.Z) || MathF.Abs(last.Height - feet.Y) > StepUpHeight) return false;
                // A waiting car goes to its elevator with its rider: retail takes a player who zoned in at either stop along (#1629).
                return (last.Waiting || MovedAlongItsLeg(last, retraced)) && TryFindPlatform(_platforms, last.Platform, out platform);
            }
            return false;
        }

        /// <summary>A platform that moves further than this (yalms) between two ticks is checked for a jump: about 75 ms of the fastest lift.</summary>
        private const float FarPlatformMove = 0.3f;

        /// <summary>Whether an elevator moved further than <see cref="FarPlatformMove"/> since <paramref name="previous"/>.</summary>
        private bool PlatformMovedFar(PlatformHeight[] previous)
        {
            foreach (var last in previous)
            {
                if (!last.Platform.IsDoor && TryFindPlatform(_platforms, last.Platform, out var now)
                    && MathF.Abs(now.Height - last.Height) > FarPlatformMove) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether a platform got from where it was at the last tick to where it is now by its leg, however long the tick, and
        /// not by a jump (its elevator first seen, a leg that starts elsewhere, the clock corrected): its present leg, traced
        /// back to the last tick's time (<paramref name="retraced"/>), has it where it was. A leg that started since then
        /// traces back to the stop it left.
        /// </summary>
        private static bool MovedAlongItsLeg(PlatformHeight last, PlatformHeight[] retraced) =>
            TryFindPlatform(retraced, last.Platform, out var then) && MathF.Abs(then.Height - last.Height) <= MovingPlatforms.LevelTolerance;

        /// <summary>The entry of this very <paramref name="platform"/> (another zone's lift can share its id).</summary>
        private static bool TryFindPlatform(PlatformHeight[] platforms, MovingPlatform platform, out PlatformHeight found)
        {
            foreach (var candidate in platforms)
            {
                if (!ReferenceEquals(candidate.Platform, platform)) continue;
                found = candidate;
                return true;
            }
            found = default;
            return false;
        }

        /// <summary>
        /// Starts the fall of a player standing on a closed door as it opens (#1448), moving or not: a height is otherwise only
        /// settled when the player moves.
        /// </summary>
        private void DropThroughOpenedDoor(WorldEntity localEnt)
        {
            string standingOn = _airborne || (EffectiveCollision & CollisionLayers.Ground) == 0 ? string.Empty : DoorFloorUnder(localEnt);
            if (_doorFloorId.Length > 0 && standingOn.Length == 0 && !_airborne)
            {
                _airborne = true;
                _fallSpeed = 0.0f;
            }
            _doorFloorId = standingOn;
        }

        /// <summary>The closed door whose top is at the player's feet; empty for none.</summary>
        private string DoorFloorUnder(WorldEntity localEnt) =>
            MovingPlatforms.TryGetPlatformUnder(_platforms, localEnt.Position, MovingPlatforms.LevelTolerance, MovingPlatforms.LevelTolerance, out var floor)
            && floor.Platform.IsDoor ? floor.Platform.Id : string.Empty;

        /// <summary>The closed door the player stood on top of at the last tick; empty for none.</summary>
        private string _doorFloorId = string.Empty;

        private string _ridingPlatformId = string.Empty;

        /// <summary>
        /// The moving platform the player is riding (empty when none), so a renderer can draw the player on the
        /// platform's live height instead of the last tick's.
        /// </summary>
        public string RidingPlatformId => _ridingPlatformId;

        /// <summary>
        /// Diagnostics: logs a platform that jumped since the last tick (an elevator glitch), not one that a slow frame let
        /// travel far along its leg (<see cref="MovedAlongItsLeg"/>). A waiting car's move to where its elevator's first update
        /// has it gets a line of its own (#1629).
        /// </summary>
        private void LogPlatformJumps(PlatformHeight[] previous, PlatformHeight[] retraced)
        {
            foreach (var last in previous)
            {
                if (last.Platform.IsDoor || !TryFindPlatform(_platforms, last.Platform, out var now)) continue;
                if (MathF.Abs(now.Height - last.Height) <= FarPlatformMove || MovedAlongItsLeg(last, retraced)) continue;
                string detail = "no elevator";
                foreach (var entity in _world.Entities)
                {
                    if (entity.Type != EntityType.Elevator) continue;
                    if (!ReferenceEquals(MovingPlatforms.PlatformOf(_world.Collision!.MovingPlatforms, entity), now.Platform)) continue;
                    detail = $"elevator 0x{entity.ServerId:X8} anim={entity.AnimationState} stamp={entity.TransportStartSeconds} observed={entity.TransportObservedSeconds:F3} legStart={MovingPlatforms.LegStart(entity, _world.TransportClockSkewSeconds):F3}";
                }
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Elevator, $"Platform {now.Platform.Id} {(last.Waiting ? "placed by its first update" : "jumped")} {last.Height:F3} -> {now.Height:F3} at clock {_platformClock:F3}; {detail}");
            }
        }

        /// <summary>
        /// Turns the locked-on character toward the target at <see cref="FacingTurnSpeedDegreesPerSec"/>, so locking on
        /// (including the automatic lock when engaging) never snaps the heading in one frame (#137). PROVISIONAL: whether
        /// retail's lock-on turns gradually or at once is unconfirmed.
        /// </summary>
        private void FaceTarget(WorldEntity localEnt, float toTgtX, float toTgtZ, float dt)
        {
            float toTargetDeg = WorldEntity.HeadingOf(toTgtX, toTgtZ) * (180.0f / MathF.PI);
            TurnTowards(localEnt, NormalizeDegrees(toTargetDeg), dt);
            localEnt.RenderHeadingRadians = LocalHeadingRadians(localEnt);
        }

        private void TurnTowards(WorldEntity localEnt, float targetHeadingDeg, float dt)
        {
            float headingDeg = LocalHeadingDegrees(localEnt);
            float diff = WrapDegrees(targetHeadingDeg - headingDeg);
            float maxStep = FacingTurnSpeedDegreesPerSec * dt;
            headingDeg = MathF.Abs(diff) <= maxStep ? targetHeadingDeg : headingDeg + (MathF.Sign(diff) * maxStep);
            SetLocalHeading(localEnt, headingDeg);
        }

        private float _localHeadingDeg;
        private byte _localHeadingByte;
        private uint _localHeadingEntity;
        private bool _hasLocalHeading;

        /// <summary>
        /// The player's heading in wire degrees, kept to full precision (#547). The entity's <c>Direction</c> is the
        /// wire byte (256 steps, 1.4 degrees each); turning from that byte and moving along it stepped the facing and
        /// the strafe direction by whole steps, unevenly from tick to tick, so circling a mob ran a polygon and the
        /// model turned in jerks. Anything else that sets <c>Direction</c> (a server placement, an event) is taken up
        /// here as soon as the byte no longer matches.
        /// </summary>
        private float LocalHeadingDegrees(WorldEntity localEnt)
        {
            if (!_hasLocalHeading || _localHeadingEntity != localEnt.ServerId || _localHeadingByte != localEnt.Direction)
            {
                _localHeadingDeg = (localEnt.Direction / 256.0f) * 360.0f;
                _localHeadingByte = localEnt.Direction;
                _localHeadingEntity = localEnt.ServerId;
                _hasLocalHeading = true;
            }
            return _localHeadingDeg;
        }

        private float LocalHeadingRadians(WorldEntity localEnt) => LocalHeadingDegrees(localEnt) * (MathF.PI / 180.0f);

        /// <summary>Turns the player to <paramref name="headingDeg"/>: kept precisely here, sent as the wire byte.</summary>
        private void SetLocalHeading(WorldEntity localEnt, float headingDeg)
        {
            _localHeadingDeg = NormalizeDegrees(headingDeg);
            _localHeadingByte = WorldEntity.DirectionFromDegrees(_localHeadingDeg);
            localEnt.Direction = _localHeadingByte;
            _localHeadingEntity = localEnt.ServerId;
            _hasLocalHeading = true;
        }

        /// <summary>
        /// A heading written straight onto the entity from outside (a server placement that rebuilds the entity) puts the
        /// view behind it at once, as retail's does: in first person (#746: <c>setPos</c> with a rotation turned retail's
        /// view the next frame) and in third person (#1087: the same <c>setPos</c> swung retail's camera behind the
        /// character the next frame). Corrections through <c>LocalPlayerState.RequestPositionCorrection</c> turn it where
        /// they are applied. True when it turned.
        /// </summary>
        private bool FollowServerHeading()
        {
            uint localId = GetOrResolveLocalServerId();
            if (localId == 0 || !_world.TryGetByServerId(localId, out var localEnt) || localEnt == null) return false;
            if (!ViewFollowsServerTurn(localEnt)) return false;
            // Only a change that did not come through SetLocalHeading: the byte no longer matches the one kept here.
            if (!_hasLocalHeading || _localHeadingEntity != localEnt.ServerId || _localHeadingByte == localEnt.Direction) return false;
            TurnViewBehind(localEnt, "server heading");
            return true;
        }

        /// <summary>
        /// Whether a heading the server or an event sets puts the view behind the player: first person always; the orbit
        /// camera unless the player is charmed (the server then steers it every update, and the camera would jump with
        /// each one). Never a posed or free camera.
        /// </summary>
        private bool ViewFollowsServerTurn(WorldEntity localEnt) => !CameraOverride.IsPosed && _camera.Mode switch
        {
            CameraMode.FirstPerson => true,
            CameraMode.ThirdPersonOrbital => localEnt is not PlayerEntity { IsCharmed: true },
            _ => false,
        };

        /// <summary>Puts the camera behind the player's heading (<see cref="FollowServerHeading"/>).</summary>
        private void TurnViewBehind(WorldEntity localEnt, string why)
        {
            CameraYaw = LocalHeadingDegrees(localEnt);
            Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Lifecycle,
                $"Camera behind the player ({why}): heading {localEnt.Direction} (wire; {CameraYaw:F0} deg), {_camera.Mode}.");
        }

        private void FollowHeadingWithCamera(WorldEntity localEnt, float dt)
        {
            if (_cameraYawInputThisFrame || _camera.Mode != CameraMode.ThirdPersonOrbital || CameraOverride.IsPosed) return;

            float headingDeg = LocalHeadingDegrees(localEnt);
            float diff = WrapDegrees(headingDeg - CameraYaw);

            // The swing eases in: a follow that didn't run last tick starts from rest (#1123 review).
            // Chase Cam's swing is still coasting when the character sets off again (CoastChaseCamera ends it).
            if (_cameraFollowTick != _locomotionTick - 1 && !MouseCamera.ChaseCam) _cameraFollowSpeed = 0f;
            _cameraFollowTick = _locomotionTick;
            float wanted = diff * (MouseCamera.ChaseCam ? ChaseCameraFollowRate : CameraFollowRate(diff));
            _cameraFollowSpeed += (wanted - _cameraFollowSpeed) * MathF.Min(1.0f, dt / CameraFollowEaseSeconds);

            // Never past the heading, and never away from it.
            float step = Math.Clamp(_cameraFollowSpeed * dt, MathF.Min(0f, diff), MathF.Max(0f, diff));
            if (step == 0f) _cameraFollowSpeed = 0f;
            CameraYaw = NormalizeDegrees(CameraYaw + step);
        }

        /// <summary>
        /// Time constant, in seconds, with which the camera's swing behind a run eases up to its <see cref="CameraFollowRates"/>
        /// speed (#1123 review): retail on LSB, 2026-12-12, West Ronfaure (-120, -60, 225), back-left held 0.5, 1, 1.5, 2 and
        /// 3 s from the same start swung the heading 7, 25, 65, 92 and 150 of 256, where an immediate swing gave 34, 65, 97,
        /// 128 and 191; 0.4 fits those and held left (58, 127, 197 of 256 at 2, 4 and 6 s) within 6 of 256.
        /// </summary>
        private const float CameraFollowEaseSeconds = 0.4f;

        private float _cameraFollowSpeed;
        private long _cameraFollowTick = -2, _locomotionTick;

        private static float WrapDegrees(float deg)
        {
            deg = NormalizeDegrees(deg);
            return deg > 180.0f ? deg - 360.0f : deg;
        }

        /// <summary>
        /// Tab / Shift+Tab (and the triggers) and the d-pad's left / right target cursor (see <see cref="TargetCycling"/>).
        /// </summary>
        /// <summary>
        /// Holding a target-cycling key or button keeps cycling that way: after <see cref="TargetRepeatDelay"/>, then every
        /// <see cref="TargetRepeatInterval"/> (the maintainer's values, in-game rounds 2-3), so a single press never races
        /// through targets.
        /// </summary>
        public const double TargetRepeatDelay = 0.5, TargetRepeatInterval = 0.10;

        private double _updateSeconds;
        private InputAction _cycleHeld;
        private double _cycleHeldFor, _cycleNextRepeat;

        private static readonly (InputAction Action, TargetCycleMode Mode)[] CycleActions =
        {
            (InputAction.TargetNearest, TargetCycleMode.TabRight),
            (InputAction.TargetPrevious, TargetCycleMode.TabLeft),
            (InputAction.TargetCursorRight, TargetCycleMode.CursorRight),
            (InputAction.TargetCursorLeft, TargetCycleMode.CursorLeft),
        };

        private void UpdateTargetCycling()
        {
            foreach (var (action, mode) in CycleActions)
            {
                if (!_inputState.WasActionTriggered(action)) continue;
                CycleTarget(mode);
                _cycleHeld = action;
                _cycleHeldFor = 0;
                _cycleNextRepeat = TargetRepeatDelay;
                return;
            }
            if (_cycleHeld == InputAction.None) return;
            if (!_inputState.IsActionHeld(_cycleHeld))
            {
                _cycleHeld = InputAction.None;
                return;
            }
            _cycleHeldFor += _updateSeconds;
            if (_cycleHeldFor < _cycleNextRepeat) return;
            _cycleNextRepeat += TargetRepeatInterval;
            foreach (var (action, mode) in CycleActions)
            {
                if (action == _cycleHeld) CycleTarget(mode);
            }
        }

        /// <summary>Targets what <see cref="TargetCycling.Pick"/> chooses for <paramref name="mode"/>.</summary>
        private void CycleTarget(TargetCycleMode mode)
        {
            if (_actionService == null || _localPlayer.ServerId == 0 || !_world.TryGetByServerId(_localPlayer.ServerId, out var localEnt) || localEnt == null) return;

            uint current = _actionService.CurrentTarget?.ServerId ?? 0;
            var nearby = _world.GetEntitiesInRadius(localEnt.Position, TargetCycling.Range);
            // A current target out of range still counts, past the screen edge it left by.
            if (_actionService.CurrentTarget is { } target && !nearby.Contains(target)) nearby.Add(target);
            var candidates = TargetCycling.Gather(nearby, _localPlayer.ServerId, current, localEnt.Position, _camera);
            uint pick = TargetCycling.Pick(candidates, _localPlayer.ServerId, current, mode);
            if (pick != 0) _actionService.SetTargetByServerId(pick);
        }

        /// <summary>
        /// The sub-target cursor (<see cref="PlayerActionService.SubTargeting"/>, #240 / #353): Cancel drops the action,
        /// Confirm runs it on the entity under the cursor, the menu and target-cycling keys move the cursor through the
        /// entities the action may land on in screen order (wrapping), F1 puts it on yourself and F2-F6 on party members.
        /// </summary>
        private void UpdateSubTarget()
        {
            var service = _actionService;
            var selection = service?.SubTargeting;
            if (service == null || selection == null) return;
            if (_inputState.WasActionTriggered(InputAction.Cancel))
            {
                service.CancelSubTarget();
                // Retail plays "Target Selection" (se9) as Cancel hands back the target you hold, and nothing with none (#1073,
                // local LSB 2026-12-11: r 0.68-0.97 over four takes, typed and list cursors alike).
                if (service.CurrentTarget != null) service.Menus.RaiseSoundCue(Ui.StockUiSoundCue.TargetSelect);
                return;
            }
            if (_inputState.WasActionTriggered(InputAction.Confirm))
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    var result = await service.ConfirmSubTargetAsync().ConfigureAwait(false);
                    if (result.Kind is PlayerActionResultKind.Warning or PlayerActionResultKind.Error) service.Menus.PostNotice(result.Message);
                });
                return;
            }
            if (_inputState.WasActionTriggered(InputAction.TargetSelf))
            {
                service.MoveSubTarget(_localPlayer.ServerId);
                return;
            }
            for (int slot = 1; slot <= 5; slot++)
            {
                if (_inputState.WasActionTriggered((InputAction)((int)InputAction.TargetParty1 + slot - 1))
                    && service.ResolveTargetToken("p" + slot, out _) is { } member)
                {
                    service.MoveSubTarget(member.ServerId);
                    return;
                }
            }
            // Up / Down (the D-pad's, or the arrow keys': Menu Up / Down win the shared buttons while the cursor's menus are
            // up) walk the party and alliance windows' rows, as D-pad party cycling does outside the cursor (#675 round 2);
            // Left / Right and Tab keep screen order.
            int partyStep = _inputState.WasActionTriggered(InputAction.MenuDown) || _inputState.WasActionTriggered(InputAction.TargetPartyDown) ? 1
                : _inputState.WasActionTriggered(InputAction.MenuUp) || _inputState.WasActionTriggered(InputAction.TargetPartyUp) ? -1 : 0;
            if (partyStep != 0 && service.StepAllianceSubTarget(partyStep) is var partyPick and not 0)
            {
                service.MoveSubTarget(partyPick);
                return;
            }
            int step = 0;
            if (_inputState.WasActionTriggered(InputAction.MenuRight) || _inputState.WasActionTriggered(InputAction.MenuDown)
                || _inputState.WasActionTriggered(InputAction.TargetCursorRight) || _inputState.WasActionTriggered(InputAction.TargetNearest)) step = 1;
            else if (_inputState.WasActionTriggered(InputAction.MenuLeft) || _inputState.WasActionTriggered(InputAction.MenuUp)
                || _inputState.WasActionTriggered(InputAction.TargetCursorLeft) || _inputState.WasActionTriggered(InputAction.TargetPrevious)) step = -1;
            if (step == 0) return;
            // A party-only cursor walks the party window's rows in order; any other moves in screen order.
            uint pick = service.StepPartySubTarget(step);
            if (pick == 0) pick = SubTargetSelection.Step(service.SubTargetCandidates(_camera), selection.Current.ServerId, step, _localPlayer.ServerId);
            service.MoveSubTarget(pick);
        }

        private bool _lockKeyLogged;

        /// <summary>How far back the left stick must be pulled (past the deadzone, mostly backwards) to end auto-run.</summary>
        public const float AutorunCancelStickY = 0.5f;

        private void UpdateLockOnToggle()
        {
            if (_actionService == null) return;
            bool keyHeld = _inputState.IsKeyHeld(GordianKey.T) || _inputState.IsKeyHeld(GordianKey.NumPadMultiply);
            if (keyHeld && !_lockKeyLogged)
            {
                // Diagnosis of a key that does nothing: it reached InputState; is it bound, and did the action fire?
                _lockKeyLogged = true;
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Lock-on key held (action bound and held={_inputState.IsActionHeld(InputAction.ToggleLockOn)}, triggered={_inputState.WasActionTriggered(InputAction.ToggleLockOn)}, menuOpen={_menuOpen})");
            }
            else if (!keyHeld) _lockKeyLogged = false;
            if (_inputState.WasActionTriggered(InputAction.LockOnOrHeal))
            {
                // Retail's L3: lock-on with a target (or a fight to lock on to), /heal without one.
                bool hasTarget = _actionService.CurrentTarget != null || _actionService.IsLockedOn
                    || _actionService.Combat is { IsEngaged: true, TargetServerId: not 0 };
                if (hasTarget)
                {
                    _actionService.ToggleLockOn();
                    Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Lock-on toggled by L3: locked={_actionService.IsLockedOn}, target={_actionService.CurrentTarget?.Name ?? "none"}");
                }
                else if (!_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.Heal, say: true))
                {
                    var service = _actionService;
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        var result = await service.HealAsync().ConfigureAwait(false);
                        Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Input, $"L3 with no target: {result.Message}");
                    });
                }
            }
            if (_inputState.WasActionTriggered(InputAction.Heal) && !_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.Heal, say: true))
            {
                // Retail's Heal key (H on the compact keyboard): /heal.
                var service = _actionService;
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    var result = await service.HealAsync().ConfigureAwait(false);
                    Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Input, $"Heal key: {result.Message}");
                });
            }
            if (!_inputState.WasActionTriggered(InputAction.ToggleLockOn)) return;
            _actionService.ToggleLockOn();
            Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Lock-on toggled by key: locked={_actionService.IsLockedOn}, target={_actionService.CurrentTarget?.Name ?? "none"}");
        }

        private void UpdateCombatShortcuts()
        {
            if (_actionService == null) return;
            if (_inputState.WasActionTriggered(InputAction.ToggleAttack) && !_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.CombatAttack, say: false))
            {
                if (_actionService.Combat is { IsEngaged: true }) _ = _actionService.DisengageAsync();
                else _ = CommandByKeyAsync(_actionService, _actionService.AttackAsync());
            }
            if (_inputState.WasActionTriggered(InputAction.RangedAttack) && !_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.CombatRanged, say: false))
                _ = CommandByKeyAsync(_actionService, _actionService.ShootAsync());
            if (_inputState.WasActionTriggered(InputAction.CallForHelp) && !_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.CallForHelp, say: false))
                _ = CommandByKeyAsync(_actionService, _actionService.CallForHelpAsync());
            if (_inputState.WasActionTriggered(InputAction.CheckTarget) && !_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.Check, say: false))
                _ = _actionService.CheckAsync();
        }

        /// <summary>
        /// The command a key stands for (Attack, Ranged Attack, Call For Help): an error result (the client's own "Cannot attack
        /// target.", #739, or a failed send) goes to the log in the error colour, as a typed one does. A command error (Ranged
        /// Attack with nothing targeted) prints its line alone in white, without the echo a typed command gets (retail on local
        /// LSB, 2026-12-20, #1484). Warnings (nothing to attack, mounted) print nothing.
        /// </summary>
        private async Task CommandByKeyAsync(PlayerActionService service, Task<PlayerActionResult> command)
        {
            var result = await command.ConfigureAwait(false);
            if (result.Kind == PlayerActionResultKind.Error && !string.IsNullOrEmpty(result.Message)) service.Menus.PostError(result.Message);
            if (result.Kind == PlayerActionResultKind.CommandError) Chat?.Log.Add(Ui.ChatLogChannel.System, result.Message);
        }

        private void UpdateActionTriggers()
        {
            if (_actionService == null) return;

            // Start (retail): /logout, a toggle (again cancels the 30 s countdown).
            if (_inputState.WasActionTriggered(InputAction.Logout) && !_actionService.RefuseKeyWhileUnconscious(Gordian.Core.Network.ChatCommandResultKind.Logout, say: false))
            {
                var service = _actionService;
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    var result = await service.RequestLogoutAsync(shutdown: false).ConfigureAwait(false);
                    Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Input, $"Log Out button: {result.Message}");
                });
            }

            if (_inputState.WasActionTriggered(InputAction.ToggleWindows))
            {
                // An independent transient owner: restore never clears user/addon/per-window hides.
                const string owner = "keyboard-windows";
                var visibility = _actionService.UiVisibility;
                if (visibility.HiddenBy(owner) == Ui.StockUiElement.None) visibility.Hide(owner, Ui.StockUiElement.All);
                else visibility.Release(owner);
            }
            if (_inputState.WasActionTriggered(InputAction.Screenshot))
                _actionService.ScreenshotHandler?.Invoke(new ScreenshotRequest(false, null));
            UpdateCombatShortcuts();

            // Explicit keyboard requests use the same menu constructors as their main-menu entries, and like the main
            // menu open nothing while the character is unconscious (#843) or an event holds it (#1166).
            var menus = _actionService.Menus;
            if (!menus.MenusHeld)
            {
                if (_inputState.WasActionTriggered(InputAction.OpenEquipment)) menus.OpenEquipment(null);
                if (_inputState.WasActionTriggered(InputAction.OpenItems)) menus.OpenItems(null);
                if (_inputState.WasActionTriggered(InputAction.OpenPetCommands)) menus.OpenActionList(Ui.StockUiActionList.PetCommands, 0, null);
                if (_inputState.WasActionTriggered(InputAction.OpenJobAbilities)) menus.OpenActionList(Ui.StockUiActionList.JobAbilities, 0, null);
                if (_inputState.WasActionTriggered(InputAction.OpenWeaponSkills)) menus.OpenActionList(Ui.StockUiActionList.WeaponSkills, 0, null);
                if (_inputState.WasActionTriggered(InputAction.OpenMagic)) menus.OpenActionList(Ui.StockUiActionList.Spells, 0, null);
            }

            UpdateTargetCycling();
            if (_inputState.WasActionTriggered(InputAction.TargetNearestNpc)) _actionService.TargetClosestCharacter(false);
            if (_inputState.WasActionTriggered(InputAction.TargetNearestPc)) _actionService.TargetClosestCharacter(true);

            if (_inputState.WasActionTriggered(InputAction.TargetAllianceFirst)
                && _actionService.ResolveTargetToken("a10", out _) is { IsSpawned: true } first) _actionService.SetTarget(first);
            if (_inputState.WasActionTriggered(InputAction.TargetAllianceSecond)
                && _actionService.ResolveTargetToken("a20", out _) is { IsSpawned: true } second) _actionService.SetTarget(second);

            if (_inputState.WasActionTriggered(InputAction.TargetPartyUp)) _actionService.CyclePartyTarget(-1);
            if (_inputState.WasActionTriggered(InputAction.TargetPartyDown)) _actionService.CyclePartyTarget(1);

            // Target Self (F1) and the other members of your party (F2-F6, in party window order)
            if (_inputState.WasActionTriggered(InputAction.TargetSelf))
            {
                _actionService.SetTargetByServerId(_localPlayer.ServerId);
            }
            for (int slot = 1; slot <= 5; slot++)
            {
                if (_inputState.WasActionTriggered((InputAction)((int)InputAction.TargetParty1 + slot - 1))) _actionService.SetTargetByPartySlot(slot);
            }

            // Confirm on a targeted NPC or door talks to it; on yourself, another player, a monster, a pet or a trust
            // it opens the target command menu (retail). With nothing targeted, Confirm targets the closest thing, from
            // the gamepad (A) and every keyboard Confirm key alike: Enter and keypad Enter in every layout, Y and Space in
            // the Compact layouts (#673). Space reaches here only when the chat line does not take it first. Talking plays
            // "Target Selection" (se9) and the command menu "Target Menu Open" (se11), as retail does (#705, 2026-12-06).
            if (_inputState.WasActionTriggered(InputAction.Confirm))
            {
                if (_actionService.CurrentTarget == null) CycleTarget(TargetCycleMode.Closest);
                else if (_actionService.CanTalkToTarget)
                {
                    _actionService.Menus.RaiseSoundCue(Ui.StockUiSoundCue.TargetSelect);
                    _ = _actionService.TalkToTargetAsync(_camera);
                }
                else if (_actionService.OpenTargetCommandMenu()) _actionService.Menus.RaiseSoundCue(Ui.StockUiSoundCue.TargetMenuOpen);
            }

            // Cancel with no menu open hides the mouse cursor until the mouse moves again (retail, #605).
            if (_inputState.WasActionTriggered(InputAction.Cancel)) _actionService.UiPointer.HideUntilMoved();

            // Cancel / Clear Target. While locked on, Cancel does nothing else (retail; the lock-on key toggles it;
            // maintainer, 2026-10-20).
            if (_inputState.WasActionTriggered(InputAction.Cancel) && !_actionService.IsLockedOn)
            {
                if (_actionService.CurrentTarget != null)
                {
                    _actionService.ClearTarget();
                }
                else
                {
                    // Nothing targeted: Cancel gives back a line of the log windows.
                    Chat?.RequestLogShrink();
                }
            }
        }

        private static float NormalizeDegrees(float deg)
        {
            deg %= 360.0f;
            if (deg < 0) deg += 360.0f;
            return deg;
        }
        /// <summary>
        /// The one place that decides whether the character and camera are tied to the target (#137). PROVISIONAL: only
        /// an explicit player lock-on (<see cref="PlayerActionService.IsLockedOn"/>) does; being engaged on its own
        /// leaves movement and heading free (retail recording 2026-10-03: engaging does not turn you).
        /// </summary>
        private WorldEntity? GetLockOnTarget()
        {
            if (_actionService == null || !_actionService.IsLockedOn) return null;
            var target = _actionService.CurrentTarget;
            if (target == null && _actionService.Combat != null && _actionService.Combat.TargetServerId != 0)
            {
                _world.TryGetByServerId(_actionService.Combat.TargetServerId, out target);
            }
            return target;
        }

        // Locked-on camera, measured from the maintainer's retail recording of 2026-10-03 (1438p, 10 fps frames t001-t287,
        // where tNNN is (NNN - 1) / 10 s). Method: through retail's third-person lens (57.5 degrees vertical, 5.5% wide
        // stretch: fx 346 px at 640 wide, #746; first worked out through an assumed 60-degree lens) the character's screen
        // offset from the view centre at each limit gives the angle between the view and the character, and the
        // camera-to-character parallax (target 10 yalms away, camera about 3 yalms behind) adds about 7 degrees to get the
        // camera's yaw against the character-to-target line.

        /// <summary>
        /// Furthest the locked-on camera may swing RIGHT of the character-to-target line (degrees). Retail recording
        /// 2026-10-03, about 10.2-10.6 s: the camera sits at its right limit with the character at x = 175 of 640
        /// (145 px left of centre: 22.7 degrees of view through retail's lens, fx 346 px at 640 wide (#746), about 30
        /// degrees of yaw with parallax; 32 when the angle was taken through a 60-degree lens).
        /// </summary>
        public const float LockOnCameraArcRightDegrees = 30.0f;

        /// <summary>
        /// Furthest the locked-on camera may swing LEFT of the line (degrees). Retail recording 2026-10-03, about
        /// 11.8-12.6 s: left limit with the character at x = 460 of 640 (140 px right of centre, 22.0 degrees of view
        /// through retail's lens, about 29 degrees of yaw; 31 through a 60-degree lens). Left and right agree within the
        /// measuring error.
        /// </summary>
        public const float LockOnCameraArcLeftDegrees = 29.0f;

        /// <summary>
        /// Lowest the locked-on camera pitch may go (degrees above the horizon looking down; 0 = level). Retail recording
        /// 2026-10-03, 17.8-18.0 s: the horizon sits on the view centre (262 of 540 rows), a level view.
        /// </summary>
        public const float LockOnCameraPitchMinDegrees = 0.0f;

        /// <summary>
        /// Highest the locked-on camera pitch may go (degrees looking down). Retail recording 2026-10-03, 16.7-17.3 s:
        /// the distant horizon sits 120 of 540 rows above the view centre: atan(120 / 270 x tan 28.75 degrees) = 13.7 degrees
        /// down through retail's 57.5-degree lens (#746; 14.4 through the 60-degree lens first assumed). Estimated from the
        /// horizon of far hills, so good to a few degrees.
        /// </summary>
        public const float LockOnCameraPitchMaxDegrees = 13.7f;

        /// <summary>
        /// Locking on pulls the camera in to this share of its distance. Retail recording 2026-10-03, 4.2-4.5 s (engage):
        /// the character's on-screen height grows from about 125 px to about 250-275 px of 1438, 2.0-2.2 times, so the
        /// distance drops to about 0.48. One sample, so it is not known whether retail uses a share or a fixed distance.
        /// </summary>
        public const float LockOnZoomFactor = 0.48f;

        /// <summary>
        /// How far the locked-on view turns toward the target's bearing (1 = faces it exactly). Retail recording
        /// 2026-10-03, 10-18 s: the Rarab stays at x = 290-350 of 640 (about plus or minus 5 degrees of the centre) while
        /// the character moves across the whole screen, with the pitch left to the camera (the Rarab is on the view's
        /// centre row when level, 17.8-18.0 s, and 45 rows of 540 above it when pitched down, 16.7-17.3 s). So the view
        /// faces the target in yaw only. The plus or minus 5 degrees is not modelled (likely lag in the aim).
        /// </summary>
        public const float LockOnAimWeight = 1.0f;

        /// <summary>
        /// Time the lock-on zoom takes, eased (smoothstep). Retail recording 2026-10-03: nothing at 4.1-4.2 s, 40% done at
        /// 4.3 s, 95% at 4.4 s, done at 4.5 s, so about 0.3 s; turning lock-on off was not recorded and eases back at the
        /// same speed.
        /// </summary>
        public const float LockOnZoomSeconds = 0.3f;

        private float LockOnCameraDiff(float yawDeg, WorldEntity localEnt, WorldEntity target)
        {
            float dx = target.Position.X - localEnt.Position.X;
            float dz = target.Position.Z - localEnt.Position.Z;
            if ((dx * dx) + (dz * dz) < 0.0001f) return 0f;
            return WrapDegrees(yawDeg - (WorldEntity.HeadingOf(dx, dz) * (180.0f / MathF.PI)));
        }

        private bool _hasLockCameraDiff;
        private float _lockCameraDiff;
        private float _lockCameraPitch;
        private float _lockZoomBlend;
        private Vector3? _lastAimPoint;

        /// <summary>
        /// Holds the locked-on camera inside the measured yaw arc (<see cref="LockOnCameraArcRightDegrees"/> /
        /// <see cref="LockOnCameraArcLeftDegrees"/>) and pitch range, whether the player pushes it past a limit or the
        /// target drifts there as the player runs around it: the camera stays at the limit (no ease, no return behind the
        /// player; retail recording 2026-10-03, 12-16 s: starting from the left limit the camera does not turn on its
        /// own while the player runs left, the character crosses the screen until the right limit is reached and the
        /// camera is then carried along there). A camera already outside the range (locked on from behind) is not moved
        /// by this, it just cannot go further out. Returns true when it moved the camera.
        /// </summary>
        private bool ClampLockOnCamera()
        {
            var target = _camera.Mode == CameraMode.ThirdPersonOrbital ? GetLockOnTarget() : null;
            uint localId = GetOrResolveLocalServerId();
            if (target == null || !target.IsSpawned || localId == 0 || !_world.TryGetByServerId(localId, out var me) || me == null)
            {
                _hasLockCameraDiff = false;
                return false;
            }

            float diff = LockOnCameraDiff(CameraYaw, me, target);
            bool moved = false;
            if (_hasLockCameraDiff)
            {
                float limit = diff >= 0 ? LockOnCameraArcRightDegrees : LockOnCameraArcLeftDegrees;
                if (MathF.Abs(diff) > limit && MathF.Abs(diff) > MathF.Abs(_lockCameraDiff))
                {
                    float oldMag = MathF.Abs(_lockCameraDiff);
                    float allowed = MathF.Max(limit, oldMag);
                    CameraYaw = NormalizeDegrees(CameraYaw - diff + (MathF.Sign(diff) * allowed));
                    diff = MathF.Sign(diff) * allowed;
                    moved = true;
                }

                float lo = MathF.Min(LockOnCameraPitchMinDegrees, _lockCameraPitch);
                float hi = MathF.Max(LockOnCameraPitchMaxDegrees, _lockCameraPitch);
                float pitch = Math.Clamp(CameraPitch, lo, hi);
                if (pitch != CameraPitch)
                {
                    CameraPitch = pitch;
                    moved = true;
                }
            }
            _lockCameraDiff = diff;
            _lockCameraPitch = CameraPitch;
            _hasLockCameraDiff = true;
            return moved;
        }

        /// <summary>
        /// The camera distance to draw with: <see cref="CameraDistance"/> scaled toward <see cref="LockOnZoomFactor"/>
        /// while locked on, eased over <see cref="LockOnZoomSeconds"/> (smoothstep) both ways. The user's own distance is
        /// never changed, so it is back where it was when lock-on ends.
        /// </summary>
        private float LockOnZoomedDistance(float dt)
        {
            bool zoomed = _camera.Mode == CameraMode.ThirdPersonOrbital && (_actionService?.IsLockedOn ?? false);
            float previousBlend = _lockZoomBlend;
            float step = dt / LockOnZoomSeconds;
            _lockZoomBlend = Math.Clamp(_lockZoomBlend + (zoomed ? step : -step), 0f, 1f);
            float eased = _lockZoomBlend * _lockZoomBlend * (3f - (2f * _lockZoomBlend));
            float distance = CameraDistance * (1f + ((LockOnZoomFactor - 1f) * eased));

            // Trace the zoom (the real renderer draws from EffectiveCameraDistance, not from the controller's own camera).
            float zoomedDistance = CameraDistance * LockOnZoomFactor;
            if (previousBlend == 0f && _lockZoomBlend > 0f)
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Zoom in starts: distance {CameraDistance:F2} -> {zoomedDistance:F2} over {LockOnZoomSeconds:F2} s");
            else if (previousBlend == 1f && _lockZoomBlend < 1f)
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Zoom out starts: distance {zoomedDistance:F2} -> {CameraDistance:F2} over {LockOnZoomSeconds:F2} s");
            else if (previousBlend < 1f && _lockZoomBlend == 1f)
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Zoom in done: distance {distance:F2}");
            else if (previousBlend > 0f && _lockZoomBlend == 0f)
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.LockOn, $"Zoom out done: distance {distance:F2}");

            EffectiveCameraDistance = distance;
            LockOnAimBlend = _lastAimPoint != null ? LockOnAimWeight * eased : 0f;
            return distance;
        }

        /// <summary>
        /// The camera distance to draw with: <see cref="CameraDistance"/> with the lock-on zoom applied. The viewport
        /// draws with its own camera, so it must read this, not <see cref="CameraDistance"/> (#137).
        /// </summary>
        public float EffectiveCameraDistance { get; private set; } = DefaultCameraDistance;

        /// <summary>How far the view is turned toward <see cref="LockOnAimPoint"/> (0 when not locked on).</summary>
        public float LockOnAimBlend { get; private set; }

        /// <summary>The locked-on target's position (internal space), kept while the aim eases back out; null when none.</summary>
        public Vector3? LockOnAimPoint => _lastAimPoint;

        private WorldEntity? _lastAimEntity;

        /// <summary>
        /// Sets <paramref name="renderCamera"/>'s aim for this frame: the viewport's own camera works in display space
        /// (-x, -y, z), so the aim point is mirrored the same way the player position is.
        /// </summary>
        public void ApplyLockOnAim(ViewportCamera renderCamera)
        {
            ArgumentNullException.ThrowIfNull(renderCamera);
            // The target's live position (#547): where it is drawn this frame (WorldEntity.PoseAt, #713), while LockOnAimPoint
            // is sampled on the irregular input tick (16 / 31 ms). Aiming at that sample stepped the view yaw toward a target
            // that moves on each tick, which shook the whole view while circling or strafing a mob.
            var aim = _lastAimPoint is null ? null : _lastAimEntity is { IsSpawned: true } live ? live.PoseAt(WorldEntity.ClockSeconds).Position : _lastAimPoint;
            renderCamera.AimPoint = aim is { } a ? new Vector3(-a.X, -a.Y, a.Z) : null;
            renderCamera.AimBlend = LockOnAimBlend;
        }
    }
}

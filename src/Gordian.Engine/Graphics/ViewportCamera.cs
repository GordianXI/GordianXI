// src/Gordian.Engine/Graphics/ViewportCamera.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.World;
using Gordian.Core.World.Collision;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// High-performance 3D viewport camera supporting Third-Person Orbital, First-Person,
    /// and 6-DOF Freecam perspectives with real-time frustum plane extraction.
    /// Clean-room implementation referencing FFXI spherical coordinate systems.
    /// </summary>
    public sealed class ViewportCamera
    {
        private CameraMode _mode = CameraMode.ThirdPersonOrbital;
        private Vector3 _position = new(0, 5, -10);
        private Vector3 _target = Vector3.Zero;
        private Vector3 _eyeOffset = new(0, 1.3f, 0); // Average character eye level
        private float _pitch = 15.0f;                 // degrees (-80 to +80)
        private float _yaw = 0.0f;                     // degrees (0 to 360)
        private float _distance = 6.0f;                // yalms (1.5 to 25.0)
        private float _fov = DefaultFieldOfViewDegrees * DegreesToRadians;
        private float _nearClip = 0.1f;
        private float _farClip = 5000.0f;
        private float _aspectRatio = 16.0f / 9.0f;

        private Matrix4x4 _viewMatrix = Matrix4x4.Identity;
        private Vector3 _viewUp = Vector3.UnitY; // the up the view matrix was built with (rolled, or north looking straight down)
        private Matrix4x4 _projectionMatrix = Matrix4x4.Identity;
        private Matrix4x4 _viewProjectionMatrix = Matrix4x4.Identity;
        private readonly BoundingFrustum _frustum = new();

        public CameraMode Mode
        {
            get => _mode;
            set => _mode = value;
        }

        public Vector3 Position => _position;

        /// <summary>
        /// Zone collision the orbital camera keeps in front of (null = the camera passes through walls). The camera
        /// pulls in to the first wall between the character and its orbit position, as the legacy client's does,
        /// ignoring triangles marked camera-transparent.
        /// </summary>
        public ZoneCollisionMesh? Collision { get; set; }

        /// <summary>
        /// The zone's shut doors, which stop the orbital camera as walls do (#1529): the collision mesh has no door leaves.
        /// The viewport refills it every frame by the player's own rule (<see cref="ZoneDoors.EvaluateClosed(ZoneCollisionMesh?, WorldState, List{DoorBlocker})"/>).
        /// </summary>
        public List<DoorBlocker> ClosedDoors { get; } = new();

        /// <summary>
        /// Gap kept between the camera and a blocking wall or shut door along the camera's line, in yalms. Measured on the
        /// retail client (LSB, 2026-12-23, #1529): 0.50 at three doors and a wall of the Throne Room and Metalworks.
        /// </summary>
        public const float CollisionMargin = 0.5f;

        /// <summary>
        /// Surfaces closer than this to the look-at point (yalms) do not block the camera: a wall the look-at point lies on
        /// (a character placed exactly on a wall's line, #927) is not between it and the camera. Retail keeps its camera
        /// out past such a wall (West Ronfaure's gate corner, 2026-12-08).
        /// </summary>
        public const float CollisionStartTolerance = 0.01f;

        /// <summary>
        /// The closest a wall pulls the orbital camera to its look-at point, in yalms. With the eye on the look-at point
        /// the view has no direction, and the whole frame drew as the fog colour (#927). Not measured on retail.
        /// </summary>
        public const float MinCollisionDistance = 0.2f;

        /// <summary>How fast a pulled-in camera eases back out once the wall is gone, in yalms per second.</summary>
        public const float CollisionReleaseSpeed = 10.0f;

        private float _collisionDistance = float.MaxValue;
        public Vector3 Target => _target;

        /// <summary>
        /// A point the third-person view turns toward, in the same space as the position passed to
        /// <see cref="Update(Vector3, float, float, float, float, float)"/> (the lock-on target, #137). Only its bearing
        /// from the camera is used: the view yaw swings to face it while the pitch stays the orbit pitch, and the camera
        /// keeps orbiting the character. <see cref="AimBlend"/> says how far.
        /// </summary>
        public Vector3? AimPoint { get; set; }

        /// <summary>0 = look at the character as always, 1 = view yaw fully toward <see cref="AimPoint"/>.</summary>
        public float AimBlend { get; set; }

        public Vector3 EyeOffset
        {
            get => _eyeOffset;
            set => _eyeOffset = value;
        }

        /// <summary>
        /// The first-person camera's height above the character's feet (yalms): the drawn character's eye level
        /// (<see cref="Animation.FirstPersonEye"/> times its size scale, #305), or null to use <see cref="EyeOffset"/>.
        /// </summary>
        public float? FirstPersonEyeHeight { get; set; }

        /// <summary>
        /// The character's heading (radians, the wire convention of <see cref="Yaw"/>) the first-person eye sits
        /// <see cref="FirstPersonEyeBack"/> behind, or null to put the eye over the character's position.
        /// </summary>
        public float? FirstPersonHeading { get; set; }

        /// <summary>
        /// How far behind the character's position the first-person eye sits, in yalms: retail's first-person eye
        /// measured 0.51 behind an Elvaan M and 0.50 behind a Galka on local LSB (#746, 2026-12-07).
        /// </summary>
        public const float FirstPersonEyeBack = 0.5f;

        /// <summary>
        /// The first-person camera's vertical field of view, in degrees: retail's projection read 68.88 for an Elvaan M and
        /// fitted 68.9 for a Galka (#746, 2026-12-07), against the third-person <see cref="DefaultFieldOfViewDegrees"/>.
        /// </summary>
        public const float FirstPersonFieldOfViewDegrees = 68.88f;

        public float Pitch
        {
            get => _pitch;
            set
            {
                float minPitch = _mode == CameraMode.ThirdPersonOrbital ? -15.0f : -80.0f;
                _pitch = Math.Clamp(value, minPitch, 80.0f);
            }
        }

        public float Yaw
        {
            get => _yaw;
            set => _yaw = NormalizeDegrees(value);
        }

        public float Distance
        {
            get => _distance;
            set => _distance = Math.Clamp(value, 0.5f, 50.0f);
        }

        public float FieldOfView
        {
            get => _fov;
            set => _fov = Math.Clamp(value, 0.1f, MathF.PI - 0.1f);
        }

        public float NearClip
        {
            get => _nearClip;
            set => _nearClip = Math.Max(0.01f, value);
        }

        public float FarClip
        {
            get => _farClip;
            set => _farClip = Math.Max(_nearClip + 1.0f, value);
        }

        public float AspectRatio
        {
            get => _aspectRatio;
            set => _aspectRatio = Math.Max(0.1f, value);
        }

        public Matrix4x4 ViewMatrix => _viewMatrix;
        public Matrix4x4 ProjectionMatrix => _projectionMatrix;
        public Matrix4x4 ViewProjectionMatrix => _viewProjectionMatrix;
        public BoundingFrustum Frustum => _frustum;

        public Vector3 Forward
        {
            get
            {
                var dir = _target - _position;
                return dir.LengthSquared() >= MinViewDistance * MinViewDistance ? Vector3.Normalize(dir) : -Vector3.UnitZ;
            }
        }

        /// <summary>
        /// The picture's right and up in display space: they follow the up the view was built with, so billboards and
        /// particles turn with an event's or a <c>/campose</c> pose's roll and stay finite looking straight down (#766).
        /// </summary>
        public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, _viewUp));

        /// <inheritdoc cref="Right"/>
        public Vector3 Up => Vector3.Normalize(Vector3.Cross(Right, Forward));

        /// <summary>
        /// The picture's right without the roll, kept level (display space): for cards that keep world up and turn only
        /// about it (XZ billboards), which a rolled <see cref="Right"/> would shear (#766).
        /// </summary>
        public Vector3 LevelRight => Vector3.Normalize(Vector3.Cross(Forward, LevelUp(Forward)));

        /// <summary>
        /// The shortest eye to look-at distance with a direction (yalms): <see cref="Forward"/> has none closer, a set view
        /// that close is ignored and <c>/campose look</c> refuses it.
        /// </summary>
        public const float MinViewDistance = 0.01f;

        /// <summary>
        /// Where a point (display space) is drawn, as a fraction of the picture from its top left; null when it is behind the
        /// camera. Off the picture it runs past 0 or 1.
        /// </summary>
        public Vector2? ScreenFraction(Vector3 point)
        {
            var clip = Vector4.Transform(new Vector4(point, 1.0f), _viewProjectionMatrix);
            return clip.W < _nearClip ? null : new Vector2((clip.X / clip.W + 1.0f) / 2.0f, (1.0f - (clip.Y / clip.W)) / 2.0f);
        }

        public ViewportCamera()
        {
            UpdateMatrices();
        }

        /// <summary>
        /// Rate (per second) at which the orbital camera's follow height closes the gap to the character's height, so
        /// steps and slopes raise and lower the view smoothly instead of jolting it. About 95% of a step is absorbed
        /// in half a second.
        /// </summary>
        public const float FollowHeightRate = 6.0f;

        /// <summary>
        /// Height changes larger than this (yalms) are teleports or zone-ins, which the camera follows immediately.
        /// </summary>
        public const float FollowHeightSnapDistance = 8.0f;

        private float _followHeight;
        private bool _hasFollowHeight;

        /// <summary>
        /// Makes the next update follow the character's height at once instead of easing to it (a zone-in settled onto
        /// the floor, #350: the ease would show as a camera drift after the screen fades in).
        /// </summary>
        public void ResetFollowHeight() => _hasFollowHeight = false;

        /// <summary>
        /// Updates the camera from the target player position and spherical angles.
        /// </summary>
        public void Update(Vector3 targetPosition, float pitch, float yaw, float distance, float aspectRatio)
            => Update(targetPosition, pitch, yaw, distance, aspectRatio, deltaSeconds: 0.0f);

        /// <summary>
        /// Updates the camera from the target player position and spherical angles, easing the orbital camera's
        /// follow height toward the character's height over <paramref name="deltaSeconds"/> (0 snaps to it).
        /// </summary>
        public void Update(Vector3 targetPosition, float pitch, float yaw, float distance, float aspectRatio, float deltaSeconds)
        {
            float followHeight = EaseFollowHeight(targetPosition.Y, deltaSeconds);

            _pitch = Math.Clamp(pitch, -80.0f, 80.0f);
            _yaw = NormalizeDegrees(yaw);
            _distance = Math.Clamp(distance, 0.5f, 50.0f);
            _aspectRatio = Math.Max(0.1f, aspectRatio);

            float pitchRad = _pitch * (MathF.PI / 180.0f);
            float yawRad = _yaw * (MathF.PI / 180.0f);

            // Forward vector in standard coordinate space
            float cosP = MathF.Cos(pitchRad);
            float sinP = MathF.Sin(pitchRad);
            float cosY = MathF.Cos(yawRad);
            float sinY = MathF.Sin(yawRad);

            // Yaw is expressed in the wire heading convention shared with WorldEntity.Direction
            // (0=East/+X, 90=South/-Z; increasing yaw turns the view right), whose world forward is (cos, -sin) on (X, Z).
            // The renderer displays entities at a mirrored X coordinate (see EntityRenderer/VeldridViewportControl:
            // pos = (-x, -y, z)), so the camera's forward vector is mirrored the same way (negate X) to stay
            // aimed at wherever the mirrored player mesh actually is.
            var forwardDir = new Vector3(-cosY * cosP, sinP, -sinY * cosP);

            switch (_mode)
            {
                case CameraMode.ThirdPersonOrbital:
                    // Orbital pitch floor: retail FFXI limits downward pitch to prevent swinging below feet
                    _pitch = Math.Clamp(pitch, -15.0f, 80.0f);
                    pitchRad = _pitch * (MathF.PI / 180.0f);
                    cosP = MathF.Cos(pitchRad);
                    sinP = MathF.Sin(pitchRad);

                    _target = new Vector3(targetPosition.X, followHeight, targetPosition.Z) + _eyeOffset;
                    float camY = _target.Y + (sinP * _distance);

                    // Ground floor safeguard: when orbiting an avatar (EyeOffset.Y > 0),
                    // ensure camera elevation never drops below the character's ground plane (+ small margin)
                    if (_eyeOffset.Y > 0.0f)
                    {
                        float groundFloor = targetPosition.Y + 0.25f;
                        if (camY < groundFloor)
                        {
                            camY = groundFloor;
                        }
                    }

                    _position = new Vector3(
                        _target.X - (-cosY * cosP * _distance),
                        camY,
                        _target.Z - (-sinY * cosP * _distance)
                    );
                    _position = KeepInFrontOfWalls(_target, _position, deltaSeconds);
                    if (AimPoint is { } aim && AimBlend > 0.0f)
                    {
                        // Turn the view toward the aim point's bearing, keeping the orbit pitch: retail's lock-on view
                        // faces the target while the character moves about the screen (#137).
                        float ax = aim.X - _position.X;
                        float az = aim.Z - _position.Z;
                        float len = MathF.Sqrt((ax * ax) + (az * az));
                        if (len > 1e-3f)
                        {
                            var aimed = new Vector3(ax / len * cosP, -sinP, az / len * cosP);
                            var orbit = _target - _position;
                            float orbitLen = orbit.Length();
                            if (orbitLen > 1e-4f)
                            {
                                var current = orbit / orbitLen;
                                var blended = Vector3.Normalize(Vector3.Lerp(current, aimed, Math.Clamp(AimBlend, 0.0f, 1.0f)));
                                _target = _position + (blended * orbitLen);
                            }
                        }
                    }
                    break;

                case CameraMode.FirstPerson:
                    _position = targetPosition + (FirstPersonEyeHeight is { } eye ? new Vector3(0.0f, eye, 0.0f) : _eyeOffset);
                    // Behind the character: its display forward is (-cos, 0, -sin) of the heading (see forwardDir).
                    if (FirstPersonHeading is { } heading)
                        _position += new Vector3(MathF.Cos(heading), 0.0f, MathF.Sin(heading)) * FirstPersonEyeBack;
                    _target = _position + forwardDir;
                    break;

                case CameraMode.FreeCam:
                    // In FreeCam, position is maintained independently; the view looks along the free camera's
                    // direction (pitch tilts it the way the orbit camera's does, see FreeCamForward)
                    _target = _position + FreeCamForward(_pitch, _yaw);
                    break;
            }

            UpdateMatrices();
        }

        /// <summary>
        /// Pulls an orbital camera position in along the line from the look-at point until no wall or shut door lies
        /// between them. Hits snap the camera in at once; a cleared line lets it ease back out at
        /// <see cref="CollisionReleaseSpeed"/> so it does not jump when the wall leaves view.
        /// </summary>
        private Vector3 KeepInFrontOfWalls(Vector3 target, Vector3 desired, float deltaSeconds)
        {
            var offset = desired - target;
            float full = offset.Length();
            var collision = Collision;
            if (collision == null || full < 1e-4f)
            {
                _collisionDistance = float.MaxValue;
                return desired;
            }

            // Collision is in internal space; the camera works in display space (-x, -y, z).
            static Vector3 ToInternal(Vector3 v) => new(-v.X, -v.Y, v.Z);
            var direction = offset / full;
            Vector3 from = ToInternal(target), to = ToInternal(target + direction * (full + CollisionMargin));
            float allowed = full;
            // A surface through the look-at point does not stop the camera (#927).
            bool hit = collision.TryRaycast(from, to, skipCameraTransparent: true, out float fraction, startClearance: CollisionStartTolerance);
            foreach (var door in ClosedDoors)
            {
                if (!door.TryRaycast(from, to, out float doorFraction) || (hit && doorFraction >= fraction)) continue;
                fraction = doorFraction;
                hit = true;
            }
            if (hit) allowed = MathF.Max(0.0f, fraction * (full + CollisionMargin) - CollisionMargin);

            if (allowed < _collisionDistance || deltaSeconds <= 0.0f) _collisionDistance = allowed;
            else _collisionDistance = MathF.Min(allowed, _collisionDistance + CollisionReleaseSpeed * deltaSeconds);

            return target + direction * MathF.Min(full, MathF.Max(MinCollisionDistance, _collisionDistance));
        }

        /// <summary>
        /// Moves the camera in FreeCam mode using 6-DOF translation deltas.
        /// </summary>
        public void MoveFreeCam(Vector3 translationDelta, float pitchDelta, float yawDelta)
        {
            if (_mode != CameraMode.FreeCam) return;

            _pitch = Math.Clamp(_pitch + pitchDelta, -80.0f, 80.0f);
            _yaw = NormalizeDegrees(_yaw + yawDelta);

            var forward = FreeCamForward(_pitch, _yaw);
            var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
            var up = Vector3.Normalize(Vector3.Cross(right, forward));

            _position += (right * translationDelta.X) + (up * translationDelta.Y) + (forward * translationDelta.Z);
            _target = _position + forward;

            UpdateMatrices();
        }

        /// <summary>
        /// The free camera's view direction (display space) for a pitch and yaw in degrees. A positive pitch looks down,
        /// as the orbit camera does from above its target, so switching to the free camera keeps the view where it was
        /// and the pitch controls tilt it the same way. (It had looked up, the mirror of the orbit view.)
        /// </summary>
        public static Vector3 FreeCamForward(float pitch, float yaw)
        {
            float pitchRad = pitch * (MathF.PI / 180.0f);
            float yawRad = yaw * (MathF.PI / 180.0f);
            float cosP = MathF.Cos(pitchRad);
            return new Vector3(-MathF.Cos(yawRad) * cosP, -MathF.Sin(pitchRad), -MathF.Sin(yawRad) * cosP);
        }

        /// <summary>
        /// The pitch and yaw (degrees) whose <see cref="FreeCamForward"/> is <paramref name="forward"/> (display space).
        /// </summary>
        public static (float Pitch, float Yaw) FreeCamAngles(Vector3 forward)
        {
            if (forward.LengthSquared() < 1e-8f) return (0f, 0f);
            forward = Vector3.Normalize(forward);
            float pitch = -MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)) * (180.0f / MathF.PI);
            float yaw = MathF.Atan2(-forward.Z, -forward.X) * (180.0f / MathF.PI);
            return (pitch, NormalizeDegrees(yaw));
        }

        /// <summary>
        /// Where the free camera starts (#551): outside the character, looking where the view did. From third person it
        /// is the view <paramref name="current"/> showed (its eye, after wall pull-in, and its look direction, lock-on aim
        /// included), so nothing jumps. From first person (Change View cycles third, first, free) the eye was inside the
        /// head, so it starts at the third-person view of the same look direction at <paramref name="thirdPersonDistance"/>
        /// around <paramref name="displayPlayerPosition"/>, kept in front of walls as the orbit camera is; the pitch is
        /// held to the orbit range (-15 to 80 degrees) and the eye kept above the feet, as the orbit camera's are, and the
        /// free camera looks along the orbit view from there.
        /// </summary>
        public static (Vector3 Position, float Pitch, float Yaw) FreeCamEntryPose(
            ViewportCamera current, CameraMode fromMode, Vector3? displayPlayerPosition, float thirdPersonDistance)
        {
            ArgumentNullException.ThrowIfNull(current);
            var (pitch, yaw) = FreeCamAngles(current.Forward);
            if (fromMode != CameraMode.FirstPerson || displayPlayerPosition is not { } player) return (current.Position, pitch, yaw);

            float orbitPitch = Math.Clamp(pitch, -15.0f, 80.0f);
            var orbit = new ViewportCamera
            {
                Mode = CameraMode.ThirdPersonOrbital,
                EyeOffset = current.EyeOffset,
                Collision = current.Collision,
            };
            orbit.ClosedDoors.AddRange(current.ClosedDoors);
            orbit.Update(player, orbitPitch, yaw, thirdPersonDistance, current.AspectRatio);
            // The orbit's own look (the ground guard can lift the eye above its pitch line).
            var (lookPitch, lookYaw) = FreeCamAngles(orbit.Forward);
            return (orbit.Position, lookPitch, lookYaw);
        }

        /// <summary>
        /// Places the free camera (display space) at <paramref name="position"/>, looking along
        /// <see cref="FreeCamForward"/> of <paramref name="pitch"/> and <paramref name="yaw"/>. The viewport draws the
        /// free camera with this, moving its own camera by the locomotion controller's free camera movement.
        /// </summary>
        public void SetFreeCamPose(Vector3 position, float pitch, float yaw, float aspectRatio)
        {
            _position = position;
            _pitch = Math.Clamp(pitch, -80.0f, 80.0f);
            _yaw = NormalizeDegrees(yaw);
            _aspectRatio = Math.Max(0.1f, aspectRatio);
            _target = _position + FreeCamForward(_pitch, _yaw);
            UpdateMatrices();
        }

        /// <summary>
        /// Directly positions the camera and look-at target (useful for scripted events, cutscenes, and tests),
        /// with the camera's own field of view unless <paramref name="fieldOfView"/> (vertical, radians) gives one for this view.
        /// </summary>
        public void SetLookAt(Vector3 eye, Vector3 target, Vector3? up = null, float? fieldOfView = null)
        {
            _position = eye;
            _target = target;
            var upVec = up ?? Vector3.UnitY;

            float fov = fieldOfView ?? _fov;
            _viewMatrix = Matrix4x4.CreateLookAt(_position, _target, upVec);
            _projectionMatrix = Matrix4x4.CreatePerspectiveFieldOfView(fov, _aspectRatio, _nearClip, _farClip);
            _viewProjectionMatrix = Matrix4x4.Multiply(_viewMatrix, _projectionMatrix);
            _frustum.Update(_viewProjectionMatrix);
            _viewUp = upVec;
            ViewRoll = RollOf(_target - _position, upVec);
            ViewFieldOfView = fov;
        }

        /// <summary>
        /// Shows an event's cutscene camera (display space): eye, look-at point, vertical field of view (radians) and roll
        /// around the view direction (radians; positive turns the camera's up about the view direction by the right-hand
        /// rule, so the picture turns anticlockwise: the opposite sign to <see cref="ViewRoll"/>). The camera's own field
        /// of view and orbit are left as they were, so the player's view comes back unchanged when the event lets go. A
        /// look straight up or down has north at the top of the picture before the roll (<see cref="LevelUp"/>).
        /// <see cref="SetPose"/> shows a <c>/campose</c> pose with it.
        /// </summary>
        public void SetEventView(Vector3 eye, Vector3 target, float fieldOfView, float roll, float aspectRatio)
        {
            var forward = target - eye;
            if (forward.LengthSquared() < MinViewDistance * MinViewDistance) return;
            _aspectRatio = Math.Max(0.1f, aspectRatio);
            _position = eye;
            _target = target;
            var up = LevelUp(forward);
            if (!float.IsFinite(roll)) roll = 0f;
            if (roll != 0f) up = Vector3.Transform(up, Quaternion.CreateFromAxisAngle(Vector3.Normalize(forward), roll));
            float fov = Math.Clamp(float.IsFinite(fieldOfView) ? fieldOfView : _fov, MinViewFieldOfView, MathF.PI - 0.1f);
            _viewMatrix = Matrix4x4.CreateLookAt(_position, _target, up);
            _projectionMatrix = Matrix4x4.CreatePerspectiveFieldOfView(fov, _aspectRatio, _nearClip, _farClip);
            _viewProjectionMatrix = Matrix4x4.Multiply(_viewMatrix, _projectionMatrix);
            _frustum.Update(_viewProjectionMatrix);
            _viewUp = up;
            ViewRoll = -roll;
            ViewFieldOfView = fov;
        }

        /// <summary>
        /// Shows a <c>/campose</c> pose (#766): <paramref name="pose"/>'s eye and look-at point are server coordinates,
        /// converted to display space as entities are (<see cref="ServerToDisplay"/>), with its roll (<see cref="ViewRoll"/>'s
        /// sign) and vertical field of view in degrees. Like an event's camera it leaves the orbit and the camera's own field
        /// of view as they were.
        /// </summary>
        public void SetPose(CameraPose pose, float aspectRatio)
        {
            ArgumentNullException.ThrowIfNull(pose);
            SetEventView(ServerToDisplay(pose.Eye), ServerToDisplay(pose.LookAt), pose.FieldOfViewDegrees * DegreesToRadians,
                -pose.RollDegrees * DegreesToRadians, aspectRatio);
        }

        /// <summary>
        /// The camera's own vertical field of view, in degrees (the viewport's third-person and free-camera lens): retail's
        /// third-person projection read 57.496 at every window, background and menu resolution tried (16:9 and 4:3, LSB,
        /// #746, 2026-12-08). Retail also stretches the picture 5.5% wide (fx / fy 1.0547); the maintainer chose square
        /// pixels (2026-12-08). It was 60.
        /// </summary>
        public const float DefaultFieldOfViewDegrees = 57.5f;

        /// <summary>
        /// The smallest vertical field of view a set view takes (degrees): narrow enough for a camera far from what it
        /// films (<c>/campose fov</c>, #766).
        /// </summary>
        public const float MinViewFieldOfViewDegrees = 1.0f;

        /// <summary><see cref="MinViewFieldOfViewDegrees"/> in radians.</summary>
        public const float MinViewFieldOfView = MinViewFieldOfViewDegrees * DegreesToRadians;

        /// <summary>Degrees to radians.</summary>
        public const float DegreesToRadians = MathF.PI / 180.0f;

        /// <summary>Radians to degrees.</summary>
        public const float RadiansToDegrees = 180.0f / MathF.PI;

        /// <summary>
        /// The roll about the line of sight (radians) the last view was drawn with: 0 for the orbit, first-person and free
        /// cameras, an event's or a <c>/campose</c> pose's own roll. Positive turns the picture clockwise (the camera turns
        /// anticlockwise as seen from behind it), the sign <c>/campose</c> takes, as the retail side's pose tool does, so the
        /// same numbers give the same picture in both clients (#766).
        /// </summary>
        public float ViewRoll { get; private set; }

        /// <summary>The vertical field of view (radians) the last view was drawn with: <see cref="LensFieldOfView"/> (first person's own lens in first person), or an event's or pose's own.</summary>
        public float ViewFieldOfView { get; private set; }

        /// <summary>
        /// Display space (what the renderer draws in) from server coordinates (<c>!pos</c>, packet positions: x east, y
        /// down, z north): the renderer negates x and y (#766; the same as the entities' <c>(-x, -y, z)</c>). The conversion
        /// is its own inverse, so it also turns a display point back into server coordinates.
        /// </summary>
        public static Vector3 ServerToDisplay(Vector3 server) => new(-server.X, -server.Y, server.Z);

        /// <summary>
        /// The up direction (display space) of an unrolled view along <paramref name="forward"/>: world up, or north (+Z)
        /// for a look straight up or down, which has no up of its own (#766: the top of the picture is north, as a pose
        /// nudged a hair north of vertical would show looking down).
        /// </summary>
        public static Vector3 LevelUp(Vector3 forward)
        {
            float horizontal = MathF.Sqrt((forward.X * forward.X) + (forward.Z * forward.Z));
            return horizontal <= VerticalLookTolerance * forward.Length() ? Vector3.UnitZ : Vector3.UnitY;
        }

        /// <summary>How close to vertical (horizontal part over length) a look counts as straight up or down.</summary>
        private const float VerticalLookTolerance = 1e-6f;

        /// <summary>
        /// The roll (radians, as <see cref="ViewRoll"/>: positive turns the picture clockwise) of a view along
        /// <paramref name="forward"/> drawn with <paramref name="up"/>: the angle about the line of sight from
        /// <paramref name="up"/> back to <see cref="LevelUp"/>.
        /// </summary>
        public static float RollOf(Vector3 forward, Vector3 up)
        {
            if (forward.LengthSquared() < 1e-8f) return 0f;
            var f = Vector3.Normalize(forward);
            var level = LevelUp(f);
            level -= Vector3.Dot(level, f) * f;
            up -= Vector3.Dot(up, f) * f;
            if (level.LengthSquared() < 1e-12f || up.LengthSquared() < 1e-12f) return 0f;
            return MathF.Atan2(Vector3.Dot(Vector3.Cross(up, level), f), Vector3.Dot(level, up));
        }

        private float EaseFollowHeight(float height, float deltaSeconds)
        {
            if (!_hasFollowHeight || deltaSeconds <= 0.0f || MathF.Abs(height - _followHeight) > FollowHeightSnapDistance)
            {
                _followHeight = height;
                _hasFollowHeight = true;
                return height;
            }
            _followHeight += (height - _followHeight) * (1.0f - MathF.Exp(-FollowHeightRate * deltaSeconds));
            return _followHeight;
        }

        private void UpdateMatrices()
        {
            float fov = LensFieldOfView;
            _viewMatrix = Matrix4x4.CreateLookAt(_position, _target, Vector3.UnitY);
            _projectionMatrix = Matrix4x4.CreatePerspectiveFieldOfView(fov, _aspectRatio, _nearClip, _farClip);
            _viewProjectionMatrix = Matrix4x4.Multiply(_viewMatrix, _projectionMatrix);
            _frustum.Update(_viewProjectionMatrix);
            _viewUp = Vector3.UnitY;
            ViewRoll = 0f;
            ViewFieldOfView = fov;
        }

        /// <summary>
        /// The vertical field of view (radians) the orbit, first-person and free cameras draw with: first person has its
        /// own wider lens (<see cref="FirstPersonFieldOfViewDegrees"/>), the others <see cref="FieldOfView"/>.
        /// </summary>
        public float LensFieldOfView => _mode == CameraMode.FirstPerson ? FirstPersonFieldOfViewDegrees * DegreesToRadians : _fov;

        private static float NormalizeDegrees(float deg)
        {
            deg %= 360.0f;
            if (deg < 0.0f) deg += 360.0f;
            return deg;
        }
    }
}

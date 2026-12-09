// src/Gordian.Engine/Graphics/CameraPoseOverride.cs
using System;
using System.Globalization;
using System.Numerics;
using System.Threading;
using Gordian.Core.Diagnostics;

namespace Gordian.Engine.Graphics
{
    /// <summary>
    /// One character's <c>/campose</c> override (#766): while <see cref="Pose"/> is set the viewport draws the character's
    /// view from it instead of the orbit, first-person, free or event camera, and the locomotion controller leaves the
    /// camera alone (no look, zoom or view change), so <see cref="Clear"/> shows the view the character had before. Movement
    /// still drives the character. The pose is coordinates, so it survives zoning; it lives with the session and goes when
    /// the character logs out. Nothing writes it to the profile.
    /// <para>
    /// Written by the chat command, read by the locomotion tick and the render thread: the pose is an immutable record
    /// swapped whole.
    /// </para>
    /// </summary>
    public sealed class CameraPoseOverride
    {
        /// <summary>
        /// The posed camera's vertical field of view until <c>/campose fov</c> sets one: 60 degrees, the lens the camera rig
        /// films both clients with (the viewport's own is <see cref="ViewportCamera.DefaultFieldOfViewDegrees"/>, #746).
        /// </summary>
        public const float DefaultFieldOfViewDegrees = 60.0f;

        /// <summary>The narrowest field of view <c>/campose fov</c> takes (degrees): the narrowest a set view draws.</summary>
        public const float MinFieldOfViewDegrees = ViewportCamera.MinViewFieldOfViewDegrees;

        /// <summary>The widest field of view <c>/campose fov</c> takes (degrees).</summary>
        public const float MaxFieldOfViewDegrees = 170.0f;

        private volatile CameraPose? _pose;
        private float _fieldOfViewDegrees = DefaultFieldOfViewDegrees;
        private int _reportPending;

        /// <summary>The pose the camera is held at, or null when the character's own camera shows.</summary>
        public CameraPose? Pose => _pose;

        /// <summary>Whether a pose holds the camera.</summary>
        public bool IsPosed => _pose != null;

        /// <summary>The field of view (degrees) a pose is drawn with: <see cref="DefaultFieldOfViewDegrees"/> until <see cref="SetFieldOfView"/>.</summary>
        public float FieldOfViewDegrees => Volatile.Read(ref _fieldOfViewDegrees);

        /// <summary>A line for the chat log when a report is written (<see cref="Drawn"/>); null logs it only.</summary>
        public event Action<string>? Reported;

        /// <summary>Holds the camera at <paramref name="eye"/> looking at <paramref name="lookAt"/> (server coordinates), rolled <paramref name="rollDegrees"/>.</summary>
        public CameraPose Look(Vector3 eye, Vector3 lookAt, float rollDegrees)
        {
            var pose = new CameraPose(eye, lookAt, rollDegrees, FieldOfViewDegrees);
            _pose = pose;
            GordianLog.Info(LogCategories.Graphics, $"Camera pose set: {Describe(pose)}.");
            return pose;
        }

        /// <summary>Sets the posed camera's vertical field of view (degrees), for the pose held now and those set later.</summary>
        public void SetFieldOfView(float degrees)
        {
            Volatile.Write(ref _fieldOfViewDegrees, degrees);
            if (_pose is { } pose) _pose = pose with { FieldOfViewDegrees = degrees };
            GordianLog.Info(LogCategories.Graphics, $"Camera pose field of view: {Format(degrees)} degrees.");
        }

        /// <summary>Lets the camera go back to the character's own view, and the field of view back to the default. Returns whether a pose was held.</summary>
        public bool Clear()
        {
            bool wasPosed = _pose != null;
            _pose = null;
            Volatile.Write(ref _fieldOfViewDegrees, DefaultFieldOfViewDegrees);
            if (wasPosed) GordianLog.Info(LogCategories.Graphics, "Camera pose off: the character's own camera shows again.");
            return wasPosed;
        }

        /// <summary>Asks for the next frame drawn of this character to be reported (<c>/campose get</c>, <see cref="Drawn"/>).</summary>
        public void RequestReport() => Interlocked.Exchange(ref _reportPending, 1);

        /// <summary>
        /// The viewport drew a frame of this character with <paramref name="camera"/> (<paramref name="view"/> names the
        /// camera: posed, third person, ...). After <see cref="RequestReport"/> it writes the frame's eye, look-at point
        /// (server coordinates), roll and field of view as an Info line in the app log, in <c>/campose look</c>'s order so
        /// a tool can read it back, and raises <see cref="Reported"/>. Otherwise it does nothing.
        /// </summary>
        public void Drawn(ViewportCamera camera, string view)
        {
            ArgumentNullException.ThrowIfNull(camera);
            if (Volatile.Read(ref _reportPending) == 0 || Interlocked.Exchange(ref _reportPending, 0) == 0) return;
            var drawn = new CameraPose(ViewportCamera.ServerToDisplay(camera.Position), ViewportCamera.ServerToDisplay(camera.Target),
                camera.ViewRoll * ViewportCamera.RadiansToDegrees, camera.ViewFieldOfView * ViewportCamera.RadiansToDegrees);
            string line = $"Camera pose ({view}): {Describe(drawn)}";
            GordianLog.Info(LogCategories.Graphics, line);
            Reported?.Invoke(line);
        }

        /// <summary>A pose as <c>look EX EY EZ TX TY TZ ROLL, fov DEG</c> (server coordinates, three decimals, invariant culture).</summary>
        public static string Describe(CameraPose pose)
        {
            ArgumentNullException.ThrowIfNull(pose);
            return $"look {Format(pose.Eye.X)} {Format(pose.Eye.Y)} {Format(pose.Eye.Z)} {Format(pose.LookAt.X)} {Format(pose.LookAt.Y)} {Format(pose.LookAt.Z)} "
                + $"{Format(pose.RollDegrees)}, fov {Format(pose.FieldOfViewDegrees)}";
        }

        private static string Format(float value) => (value == 0f ? 0f : value).ToString("F3", CultureInfo.InvariantCulture);
    }
}

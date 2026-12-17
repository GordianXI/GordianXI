// src/Gordian.Engine/Input/MouseCameraOptions.cs
using System.Collections.Generic;
using System.Numerics;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Input
{
    /// <summary>
    /// What a character's Mouse/Cam. rows beside the axis inversions select (#1285): Mouse Control, Screen Edge Panning and
    /// Camera View. Retail's own help lines (ROM/165/75 #213-#218) say what each does; the default is every row's fresh value
    /// (Type 1, Off, Normal).
    /// </summary>
    /// <param name="CharacterReference">
    /// Mouse Control Type 2, "Use your character as point of reference for movement.": the held left button runs from the
    /// character on screen toward the cursor. False is Type 1, "Use cursor as point of reference for movement.": it runs the
    /// way the cursor was dragged from where the button went down.
    /// </param>
    /// <param name="ScreenEdgePanning">"The camera will rotate when the mouse pointer is moved to the edge of the screen."</param>
    /// <param name="ChaseCam">"Locks the third-person camera behind your character."</param>
    public readonly record struct MouseCameraOptions(bool CharacterReference, bool ScreenEdgePanning, bool ChaseCam)
    {
        /// <summary>The rows this reads.</summary>
        public static IReadOnlyList<StockUiSettingKey> Rows { get; } = new[]
        {
            StockUiSettingKey.MouseControlType, StockUiSettingKey.ScreenEdgePanning, StockUiSettingKey.CameraView,
        };

        /// <summary>The options a character's rows select.</summary>
        public static MouseCameraOptions FromSettings(StockUiSettings settings) => new(
            settings.GetValue(StockUiSettingKey.MouseControlType) == 2,
            settings.IsOn(StockUiSettingKey.ScreenEdgePanning),
            settings.GetValue(StockUiSettingKey.CameraView) == 1);
    }

    /// <summary>
    /// The mouse as sticks (#1285): the held left button as the left stick (the official manual: "Hold down the left mouse
    /// button and move the mouse to make your character move in the specified direction"), and the pointer at the edge of the
    /// screen as the right stick pushed that way. Positions are viewport pixels, y down; sticks are x right, y up.
    /// </summary>
    public static class MouseSticks
    {
        /// <summary>
        /// How far (pixels) the cursor has to be from its point of reference before the character moves, and how far it may stray
        /// from where the button went down in a click. Matches retail by feel in the maintainer's
        /// side-by-side check, 2026-12-17 (#1375); the number was not measured.
        /// </summary>
        public const float MoveDeadZone = 12.0f;

        /// <summary>
        /// How long (seconds) the left button is held before the character moves; let go sooner it is a click. Retail moves only
        /// on a press and hold, and this long matches it by feel in the maintainer's side-by-side check, 2026-12-17 (#1375); the number
        /// was not measured.
        /// </summary>
        public const float HoldSeconds = 0.25f;

        /// <summary>How near the edge (pixels) the pointer pans the camera. PROVISIONAL: not measured on retail.</summary>
        public const float EdgeWidth = 8.0f;

        /// <summary>
        /// How far the edge pushes the camera stick: half, 90 degrees a second sideways and 60 up and down at the default
        /// sensitivity. PROVISIONAL: not measured on retail.
        /// </summary>
        public const float EdgeTilt = 0.5f;

        /// <summary>The run from <paramref name="reference"/> toward <paramref name="pointer"/> at full tilt, zero within the dead zone.</summary>
        public static Vector2 Move(Vector2 reference, Vector2 pointer)
        {
            var offset = pointer - reference;
            float length = offset.Length();
            return length < MoveDeadZone ? Vector2.Zero : new Vector2(offset.X, -offset.Y) / length;
        }

        /// <summary>
        /// The camera stick the pointer's place pushes: toward every edge it is at, in first person only left and right (the
        /// official manual: third person "will move the camera in that direction", first person "the right or left edge of the
        /// screen will make your character turn in that direction").
        /// </summary>
        public static Vector2 EdgePan(Vector2 pointer, Vector2 surface, bool firstPerson)
        {
            if (surface.X <= EdgeWidth * 2 || surface.Y <= EdgeWidth * 2) return Vector2.Zero;
            float x = pointer.X < EdgeWidth ? -EdgeTilt : pointer.X >= surface.X - EdgeWidth ? EdgeTilt : 0f;
            float y = firstPerson ? 0f : pointer.Y < EdgeWidth ? EdgeTilt : pointer.Y >= surface.Y - EdgeWidth ? -EdgeTilt : 0f;
            return new Vector2(x, y);
        }
    }

    /// <summary>
    /// The pointer's travel while a button that turns the camera is held: the right one, and in Keyboard Size Compact 2 the left
    /// one too (retail, the maintainer, 2026-12-17, #1375). The viewport window feeds it from both of its mouse paths.
    /// </summary>
    public sealed class MouseCameraDrag
    {
        private MouseButton _held;
        private Vector2? _last;

        /// <summary>Whether a held button turns the camera.</summary>
        /// <param name="leftTurnsCamera">Whether the left button does now (<see cref="PlayerLocomotionController.LeftButtonTurnsCamera"/>).</param>
        public bool IsTurning(bool leftTurnsCamera) =>
            (_held & MouseButton.Right) != 0 || (leftTurnsCamera && (_held & MouseButton.Left) != 0);

        /// <summary>A press that went to the game, at <paramref name="at"/> when it is known.</summary>
        public void Press(MouseButton button, Vector2? at = null)
        {
            button &= MouseButton.Left | MouseButton.Right;
            if (button == MouseButton.None) return;
            if (_held == MouseButton.None) _last = at;
            _held |= button;
        }

        public void Release(MouseButton button)
        {
            _held &= ~button;
            if (_held == MouseButton.None) _last = null;
        }

        /// <summary>The pointer moved: how far to turn the camera, zero when no held button turns it.</summary>
        public Vector2 Move(Vector2 at, bool leftTurnsCamera)
        {
            if (_held == MouseButton.None) return Vector2.Zero;
            // Followed for a left button that only moves the character too, so that a Keyboard Size change under it does not jump.
            var travel = _last is { } last ? at - last : Vector2.Zero;
            _last = at;
            return IsTurning(leftTurnsCamera) ? travel : Vector2.Zero;
        }
    }
}

// src/Gordian.Engine/Ui/StockUiPointer.cs
namespace Gordian.Engine.Ui
{
    /// <summary>
    /// Where the mouse pointer is over the viewport (screen pixels), for the stock UI's pointer: over a clickable menu
    /// entry retail hides the system arrow and draws its hover pointer itself. The viewport feeds it (UI thread)
    /// and the HUD reads it (render thread).
    /// </summary>
    public sealed class StockUiPointer
    {
        private readonly object _sync = new();
        private float _x, _y;
        private bool _inside, _hidden, _focused = true;
        private System.Numerics.Vector2 _surface;
        private System.Numerics.Vector2? _character;

        /// <summary>
        /// Raised (on the input thread) when <see cref="HideUntilMoved"/> hides the pointer, so the viewport can take the
        /// system cursor away at once rather than at the next mouse message.
        /// </summary>
        public event System.Action? HideRequested;

        /// <summary>
        /// Whether the pointer is hidden until the mouse moves (<see cref="HideUntilMoved"/>): the viewport shows no system
        /// cursor and the HUD no hover pointer.
        /// </summary>
        public bool Hidden
        {
            get { lock (_sync) return _hidden; }
        }

        /// <summary>The pointer moved over the viewport. A real move (a new position) shows a hidden pointer again.</summary>
        /// <param name="x">Screen pixels from the left.</param>
        /// <param name="y">Screen pixels from the top.</param>
        /// <param name="focused">Whether the viewport's window has the focus: only then does the screen's edge pan the camera (#1285).</param>
        public void MoveTo(float x, float y, bool focused = true)
        {
            lock (_sync)
            {
                _focused = focused;
                // Windows can repeat a WM_MOUSEMOVE at the same place (a cursor change, a window under the pointer
                // changing): only a move to a new place counts.
                if (_hidden && (!_inside || x != _x || y != _y)) _hidden = false;
                _x = x;
                _y = y;
                _inside = true;
            }
        }

        /// <summary>
        /// Hides the pointer until the mouse moves again: retail does this when Cancel (Esc or the gamepad's cancel
        /// button) is pressed with no menu open (#605).
        /// </summary>
        public void HideUntilMoved()
        {
            lock (_sync)
            {
                if (_hidden) return;
                _hidden = true;
            }
            HideRequested?.Invoke();
        }

        /// <summary>The pointer left the viewport.</summary>
        public void Leave()
        {
            lock (_sync) _inside = false;
        }

        /// <summary>
        /// Where the mouse control (#1285) measures from: the viewport's size in pixels and where the character is drawn in it,
        /// as a fraction of that size (null when it is not on screen, in first person for one). The HUD and the viewport feed
        /// them each frame.
        /// </summary>
        public void SetSurface(float width, float height)
        {
            lock (_sync) _surface = new System.Numerics.Vector2(width, height);
        }

        /// <inheritdoc cref="SetSurface"/>
        public void SetCharacterPoint(System.Numerics.Vector2? fraction)
        {
            lock (_sync) _character = fraction;
        }

        /// <summary>The viewport's size in pixels, zero before the first frame.</summary>
        public System.Numerics.Vector2 Surface
        {
            get { lock (_sync) return _surface; }
        }

        /// <summary>Where the character is drawn, in pixels: the middle of the screen when it is not on it.</summary>
        public System.Numerics.Vector2 CharacterPoint
        {
            get { lock (_sync) return (_character ?? new System.Numerics.Vector2(0.5f)) * _surface; }
        }

        /// <summary>Whether the window under the pointer had the focus when it last moved.</summary>
        public bool Focused
        {
            get { lock (_sync) return _focused; }
        }

        /// <summary>The pointer's position while it is over the viewport and not hidden.</summary>
        public bool TryGetPosition(out float x, out float y)
        {
            lock (_sync)
            {
                x = _x;
                y = _y;
                return _inside && !_hidden;
            }
        }
    }
}

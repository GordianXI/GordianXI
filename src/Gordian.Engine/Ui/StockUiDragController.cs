// src/Gordian.Engine/Ui/StockUiDragController.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// A persistent stock window's on-screen extent for one frame, as the HUD drew it: the hit rectangle the player
    /// can grab (screen pixels) and the placement origin (the DAT frame's top-left) that a move writes back through
    /// <see cref="StockUiLayout.MoveTo"/>. The two differ when the client draws the window other than its frame (a log
    /// window is placed by its eight-line frame and drawn at its line count). The overlay's own controls (the default-layout button) are regions too,
    /// with <see cref="IsButton"/> set; they are clicked, not dragged. <see cref="Anchor"/> is the screen corner the window
    /// hugs; its resize handle (#621) sits on the opposite corner (<see cref="HandleRect"/>). A region that is not
    /// <see cref="Movable"/> (a window with a size of its own but no place of its own, <see cref="StockUiWindowIds.IsScaleOnly"/>)
    /// is resized by its handle and not dragged.
    /// </summary>
    public readonly record struct StockUiDragRegion(string WindowId, UiMenuFrame Frame, float OriginX, float OriginY, float Scale,
        float X, float Y, float Width, float Height, bool Placeholder, UiAnchor Anchor = UiAnchor.TopLeft, float HandleSize = 0, bool Movable = true)
    {
        public bool Contains(float px, float py) => px >= X && py >= Y && px < X + Width && py < Y + Height;

        public bool IsButton => WindowId.StartsWith(StockUiDragController.ButtonPrefix, StringComparison.Ordinal);

        /// <summary>True when the window hugs the right (or bottom) side of the screen.</summary>
        public bool AnchoredRight => ((int)Anchor & 1) != 0;

        public bool AnchoredBottom => ((int)Anchor & 2) != 0;

        /// <summary>
        /// The resize handle (#621): a square of <see cref="HandleSize"/> screen pixels centred on the corner opposite the
        /// anchored one, so the window grows away from the screen edge it hugs. Empty for buttons.
        /// </summary>
        public (float X, float Y, float Width, float Height) HandleRect
        {
            get
            {
                if (IsButton || HandleSize <= 0) return default;
                float cx = AnchoredRight ? X : X + Width, cy = AnchoredBottom ? Y : Y + Height;
                return (cx - HandleSize * 0.5f, cy - HandleSize * 0.5f, HandleSize, HandleSize);
            }
        }

        /// <summary>Whether a point is on the resize handle.</summary>
        public bool HandleContains(float px, float py)
        {
            var h = HandleRect;
            return h.Width > 0 && px >= h.X && py >= h.Y && px < h.X + h.Width && py < h.Y + h.Height;
        }

        /// <summary>The anchored corner of the hit rectangle (screen pixels): the point a resize keeps fixed.</summary>
        public (float X, float Y) AnchoredCorner => (AnchoredRight ? X + Width : X, AnchoredBottom ? Y + Height : Y);
    }

    /// <summary>
    /// The opt-in "unlocked" stock UI (Tier 2 chunk 4b): while unlocked, the persistent windows are outlined and can
    /// be dragged with the mouse, writing the layout's per-window overrides. Locked by default (legacy parity: retail
    /// cannot drag its stock windows); the unlocked state lives on the layout (<see cref="StockUiLayout.Unlocked"/>)
    /// and is saved with it.
    /// <para>
    /// The HUD registers each window's region as it draws it (render thread); the viewport feeds mouse events (UI
    /// thread). A drag keeps a transient position that the HUD reads back through <see cref="TryGetDragPosition"/>, so
    /// the layout (and its file) is only written once, when the button is released. Runtime-placed windows
    /// (sub-menus, prompts) are never registered: they follow their parent.
    /// </para>
    /// <para>
    /// Each window also has a resize handle on the corner opposite its anchor (#621, opt-in like the rest): dragging it sets
    /// the window's own scale (<see cref="StockUiWindowOverride.Scale"/>) in <see cref="StockUiLayout.WindowScaleStep"/> steps
    /// between <see cref="StockUiLayout.MinWindowScale"/> and <see cref="StockUiLayout.MaxWindowScale"/>, no larger than fits
    /// on the screen, the anchored corner staying put. The scale is transient (<see cref="TryGetDragScale"/>) until the
    /// release writes it (<see cref="StockUiLayout.ResizeTo"/>). Runtime-placed windows draw at their root's scale, so a
    /// menu's sub-windows resize with it.
    /// </para>
    /// </summary>
    public sealed class StockUiDragController
    {
        /// <summary>Region ids starting with this are the overlay's buttons rather than windows.</summary>
        public const string ButtonPrefix = "button:";

        /// <summary>
        /// The overlay's "Default layout" button: puts every window back at its retail position and size
        /// (<see cref="StockUiLayout.ResetPositionsAndSizes"/>, #621).
        /// </summary>
        public const string ResetPositionsButton = ButtonPrefix + "reset-positions";

        /// <summary>The resize handle's side in UI units (times the UI scale on screen), centred on the window's corner.</summary>
        public const float HandleUnits = 10;

        private static readonly UiMenuFrame ButtonFrame = new();

        private readonly object _sync = new();
        private readonly List<StockUiDragRegion> _building = new();
        private List<StockUiDragRegion> _regions = new();
        private StockUiLayout? _layout;
        private float _screenWidth, _screenHeight;
        private float _mouseX = float.NaN, _mouseY = float.NaN;

        private float _uiScale = 1;

        private StockUiDragRegion? _drag;
        private float _grabX, _grabY;   // where inside the region the pointer grabbed it (screen pixels)
        private float _dragX, _dragY;   // the region's current top-left while dragging (screen pixels)

        // A resize (#621): the drag is a resize when set; the window's own scale when grabbed and now, and whether the
        // window had been placed (its anchored corner is then held on screen and the release writes its position).
        private bool _resizing;
        private float _startWindowScale, _windowScale;
        private bool _placed;

        /// <summary>The layout whose <see cref="StockUiLayout.Unlocked"/> flag drives the mode and that a drag writes to.</summary>
        public StockUiLayout? Layout
        {
            get { lock (_sync) return _layout; }
            set { lock (_sync) _layout = value; }
        }

        /// <summary>True while the player may drag windows (the layout's persisted flag).</summary>
        public bool Unlocked { get { lock (_sync) return IsUnlocked(); } }

        private bool IsUnlocked()
        {
            if (_layout is { Unlocked: true }) return true;
            _drag = null; // locking (by command or reset) drops a drag in progress
            return false;
        }

        /// <summary>The window being dragged (moved or resized), or null.</summary>
        public string? DraggingWindow { get { lock (_sync) return IsUnlocked() ? _drag?.WindowId : null; } }

        /// <summary>The window being resized by its handle (#621), or null.</summary>
        public string? ResizingWindow { get { lock (_sync) return IsUnlocked() && _resizing ? _drag?.WindowId : null; } }

        /// <summary>The window whose resize handle is under the pointer (or being dragged), or null; only while unlocked.</summary>
        public string? HoveredHandle
        {
            get
            {
                lock (_sync)
                {
                    if (!IsUnlocked()) return null;
                    if (_drag is { } d) return _resizing ? d.WindowId : null;
                    return float.IsNaN(_mouseX) ? null : HandleHit(_regions, _mouseX, _mouseY)?.WindowId;
                }
            }
        }

        /// <summary>The window (or button) under the pointer, topmost first, or null; only while unlocked.</summary>
        public string? HoveredWindow
        {
            get
            {
                lock (_sync)
                {
                    if (!IsUnlocked()) return null;
                    if (_drag is { } d) return d.WindowId;
                    return float.IsNaN(_mouseX) ? null : HitTest(_regions, _mouseX, _mouseY)?.WindowId;
                }
            }
        }

        /// <summary>The regions registered on the last completed frame, in draw order (last on top).</summary>
        public IReadOnlyList<StockUiDragRegion> Regions { get { lock (_sync) return _regions; } }

        /// <summary>Starts a frame's registration; the layout is the one a released drag writes to.</summary>
        public void BeginFrame(StockUiLayout layout, float screenWidth, float screenHeight)
        {
            lock (_sync)
            {
                _layout = layout;
                _screenWidth = screenWidth;
                _screenHeight = screenHeight;
                _uiScale = layout.EffectiveScale;
                _building.Clear();
            }
        }

        /// <summary>
        /// Registers a window drawn this frame. <paramref name="placement"/> is the frame's resolved placement (its
        /// origin is what a move writes back); the hit rectangle defaults to the frame's extent at that placement.
        /// <paramref name="placeholder"/> marks a window drawn only because the UI is unlocked (it has no content).
        /// <paramref name="fixedCorner"/> is the corner a resize keeps in place when the window has no placement of its own
        /// (default: the layout's anchor for it, else the frame's). Windows with a size but no place of their own
        /// (<see cref="StockUiWindowIds.IsScaleOnly"/>) are resized but not moved.
        /// </summary>
        public void Register(string windowId, UiMenuFrame frame, StockUiPlacement placement,
            float? hitX = null, float? hitY = null, float? hitWidth = null, float? hitHeight = null, bool placeholder = false, UiAnchor? fixedCorner = null)
        {
            lock (_sync)
            {
                bool placed = _layout?.HasPositionOverride(windowId) ?? false;
                var anchor = !placed && fixedCorner is { } corner ? corner : _layout?.AnchorOf(windowId, frame) ?? frame.Anchor;
                var region = new StockUiDragRegion(windowId, frame, placement.X, placement.Y, placement.Scale,
                    hitX ?? placement.X, hitY ?? placement.Y,
                    hitWidth ?? frame.Width * placement.Scale, hitHeight ?? frame.Height * placement.Scale, placeholder,
                    anchor, HandleUnits * _uiScale, !StockUiWindowIds.IsScaleOnly(windowId));
                _building.Add(region);
            }
        }

        /// <summary>Registers one of the overlay's buttons (an id with <see cref="ButtonPrefix"/>) at a screen rectangle.</summary>
        public void RegisterButton(string buttonId, float x, float y, float width, float height, float scale)
        {
            var region = new StockUiDragRegion(buttonId, ButtonFrame, x, y, scale, x, y, width, height, false);
            lock (_sync) _building.Add(region);
        }

        /// <summary>Publishes the frame's regions for hit testing.</summary>
        public void EndFrame()
        {
            lock (_sync)
            {
                _regions = new List<StockUiDragRegion>(_building);
                _building.Clear();
            }
        }

        /// <summary>
        /// The pointer pressed (left button) at a screen point. Returns true when the press was the unlocked UI's (a
        /// drag started, or a button was clicked), in which case it is not game input.
        /// </summary>
        public bool OnMouseDown(float x, float y)
        {
            StockUiLayout? layout;
            StockUiDragRegion region;
            lock (_sync)
            {
                _mouseX = x;
                _mouseY = y;
                if (!IsUnlocked() || _drag != null) return false;
                layout = _layout;
                if (HandleHit(_regions, x, y) is { } handle)
                {
                    // A press on a window's resize handle (#621) resizes it; the handles win over the windows' bodies.
                    _drag = handle;
                    _resizing = true;
                    float hx = handle.AnchoredRight ? handle.X : handle.X + handle.Width;
                    float hy = handle.AnchoredBottom ? handle.Y : handle.Y + handle.Height;
                    _grabX = x - hx;
                    _grabY = y - hy;
                    _startWindowScale = _windowScale = layout?.WindowScale(handle.WindowId) ?? 1.0f;
                    _placed = handle.Movable && (layout?.HasPositionOverride(handle.WindowId) ?? false);
                    _dragX = handle.X;
                    _dragY = handle.Y;
                    return true;
                }
                var hit = HitTest(_regions, x, y);
                if (hit is not { } r) return false;
                region = r;
                // A window that only resizes (#621 round 2) lets the press through: its menu (a prompt's Yes / No) still takes it.
                if (!region.Movable) return false;
                if (!region.IsButton)
                {
                    _drag = region;
                    _resizing = false;
                    _grabX = x - region.X;
                    _grabY = y - region.Y;
                    _dragX = region.X;
                    _dragY = region.Y;
                    return true;
                }
            }
            if (region.WindowId == ResetPositionsButton) layout?.ResetPositionsAndSizes();
            return true;
        }

        /// <summary>
        /// The pointer moved. Returns true while a drag is in progress (the move is the drag's). With the layout's
        /// <see cref="StockUiLayout.SnapToGrid"/> or <see cref="StockUiLayout.SnapToEdges"/> on (#211) the window's
        /// position is snapped (<see cref="StockUiSnap"/>), so the release writes the snapped position.
        /// </summary>
        public bool OnMouseMove(float x, float y)
        {
            lock (_sync)
            {
                _mouseX = x;
                _mouseY = y;
                if (!IsUnlocked() || _drag is not { } region) return false;
                if (_resizing)
                {
                    _windowScale = ResizeScale(region, x - _grabX, y - _grabY, _startWindowScale, _screenWidth, _screenHeight);
                    return true;
                }
                _dragX = Math.Clamp(x - _grabX, 0, Math.Max(0, _screenWidth - region.Width));
                _dragY = Math.Clamp(y - _grabY, 0, Math.Max(0, _screenHeight - region.Height));
                if (_layout is { } layout && (layout.SnapToGrid || layout.SnapToEdges))
                {
                    (_dragX, _dragY) = StockUiSnap.Snap(_dragX, _dragY, region.Width, region.Height, _screenWidth, _screenHeight,
                        layout.SnapToGrid, layout.SnapToEdges, layout.GridSize, layout.EffectiveScale, OtherWindows(region.WindowId));
                }
                return true;
            }
        }

        /// <summary>
        /// The window scale a resize handle dragged to (<paramref name="cornerX"/>, <paramref name="cornerY"/>) gives (#621): the
        /// region grows or shrinks about its anchored corner so its far corner follows the pointer, on whichever axis has moved
        /// it further; snapped to <see cref="StockUiLayout.WindowScaleStep"/>, kept between
        /// <see cref="StockUiLayout.MinWindowScale"/> and <see cref="StockUiLayout.MaxWindowScale"/>, and no larger than fits
        /// between the anchored corner and the screen's edges.
        /// </summary>
        public static float ResizeScale(StockUiDragRegion region, float cornerX, float cornerY, float startWindowScale, float screenWidth, float screenHeight)
        {
            if (region.Width <= 0 || region.Height <= 0 || startWindowScale <= 0) return startWindowScale;
            var (fx, fy) = region.AnchoredCorner;
            float width = region.AnchoredRight ? fx - cornerX : cornerX - fx;
            float height = region.AnchoredBottom ? fy - cornerY : cornerY - fy;
            // A window whose width follows the screen (the log windows and the input line, #621 round 4) is sized by its
            // height alone: its drawn width is capped at the screen, so it does not grow with the scale.
            bool widthFollowsScreen = StockUiWindowIds.WidthFollowsScreen(region.WindowId);
            float ratio = widthFollowsScreen ? height / region.Height : Math.Max(width / region.Width, height / region.Height);
            float step = StockUiLayout.WindowScaleStep;
            float scale = MathF.Round(startWindowScale * ratio / step, MidpointRounding.AwayFromZero) * step;
            // The largest step that still fits on the screen from the anchored corner.
            float roomX = region.AnchoredRight ? fx : screenWidth - fx;
            float roomY = region.AnchoredBottom ? fy : screenHeight - fy;
            float fits = startWindowScale * (widthFollowsScreen ? roomY / region.Height : Math.Min(roomX / region.Width, roomY / region.Height));
            float largest = MathF.Floor(fits / step + 0.001f) * step;
            scale = Math.Min(scale, Math.Max(StockUiLayout.MinWindowScale, largest));
            return Math.Clamp(scale, StockUiLayout.MinWindowScale, StockUiLayout.MaxWindowScale);
        }

        /// <summary>The rectangles of the last frame's windows other than <paramref name="windowId"/> (no buttons), for edge snapping.</summary>
        private List<(float X, float Y, float Width, float Height)> OtherWindows(string windowId)
        {
            var others = new List<(float, float, float, float)>(_regions.Count);
            foreach (var r in _regions)
            {
                if (r.IsButton || string.Equals(r.WindowId, windowId, StringComparison.OrdinalIgnoreCase)) continue;
                others.Add((r.X, r.Y, r.Width, r.Height));
            }
            return others;
        }

        /// <summary>
        /// The pointer was released. Ends the drag, writing the window's new placement to the layout (re-anchored to
        /// the nearest screen corner). Returns true when a drag ended.
        /// </summary>
        public bool OnMouseUp(float x, float y)
        {
            StockUiDragRegion region;
            StockUiLayout? layout;
            float originX, originY, screenWidth, screenHeight, windowScale;
            bool resizing, placed;
            lock (_sync)
            {
                _mouseX = x;
                _mouseY = y;
                if (!IsUnlocked() || _drag is not { } d) return false;
                region = d;
                _drag = null;
                layout = _layout;
                resizing = _resizing;
                placed = _placed;
                windowScale = _windowScale;
                _resizing = false;
                (originX, originY) = resizing ? ResizedOrigin(region, _startWindowScale, windowScale)
                    : (_dragX + (region.OriginX - region.X), _dragY + (region.OriginY - region.Y));
                screenWidth = _screenWidth;
                screenHeight = _screenHeight;
            }
            if (!resizing)
            {
                layout?.MoveTo(region.WindowId, region.Frame, originX, originY, screenWidth, screenHeight);
            }
            else if (layout != null && windowScale != layout.WindowScale(region.WindowId))
            {
                // A placed window keeps its anchored corner where it is; one at its retail place keeps the retail stacking.
                layout.ResizeTo(region.WindowId, region.Frame, windowScale, placed ? originX : null, placed ? originY : null, screenWidth, screenHeight);
            }
            return true;
        }

        /// <summary>
        /// The frame origin of a region scaled about its anchored corner from <paramref name="fromScale"/> to
        /// <paramref name="toScale"/> (window scales; the hit rectangle and the origin scale together).
        /// </summary>
        public static (float X, float Y) ResizedOrigin(StockUiDragRegion region, float fromScale, float toScale)
        {
            float ratio = fromScale > 0 ? toScale / fromScale : 1;
            var (fx, fy) = region.AnchoredCorner;
            return (fx + (region.OriginX - fx) * ratio, fy + (region.OriginY - fy) * ratio);
        }

        /// <summary>Drops the current drag without moving the window (the layout is untouched).</summary>
        public void CancelDrag()
        {
            lock (_sync)
            {
                _drag = null;
                _resizing = false;
            }
        }

        /// <summary>
        /// While <paramref name="windowId"/> is being dragged, its frame's current top-left (screen pixels). While a placed
        /// window is resized (#621), the top-left that keeps its anchored corner where it is; a window at its retail place
        /// being resized has none (the HUD places it at the transient scale, <see cref="TryGetDragScale"/>).
        /// </summary>
        public bool TryGetDragPosition(string windowId, out float originX, out float originY)
        {
            lock (_sync)
            {
                if (IsUnlocked() && _drag is { } region && string.Equals(region.WindowId, windowId, StringComparison.OrdinalIgnoreCase)
                    && (!_resizing || _placed))
                {
                    (originX, originY) = _resizing ? ResizedOrigin(region, _startWindowScale, _windowScale)
                        : (_dragX + (region.OriginX - region.X), _dragY + (region.OriginY - region.Y));
                    return true;
                }
            }
            originX = originY = 0;
            return false;
        }

        /// <summary>While <paramref name="windowId"/> is being resized (#621), its transient own scale (the layout's is untouched until release).</summary>
        public bool TryGetDragScale(string windowId, out float windowScale)
        {
            lock (_sync)
            {
                if (IsUnlocked() && _resizing && _drag is { } region && string.Equals(region.WindowId, windowId, StringComparison.OrdinalIgnoreCase))
                {
                    windowScale = _windowScale;
                    return true;
                }
            }
            windowScale = 1;
            return false;
        }

        /// <summary>The region under a point on the last frame (topmost first), for diagnostics.</summary>
        public string? HitTest(float x, float y)
        {
            lock (_sync) return HitTest(_regions, x, y)?.WindowId;
        }

        /// <summary>The window whose resize handle is under a point (topmost first).</summary>
        private static StockUiDragRegion? HandleHit(List<StockUiDragRegion> regions, float x, float y)
        {
            for (int i = regions.Count - 1; i >= 0; i--)
            {
                if (!regions[i].IsButton && regions[i].HandleContains(x, y)) return regions[i];
            }
            return null;
        }

        private static StockUiDragRegion? HitTest(List<StockUiDragRegion> regions, float x, float y)
        {
            // Regions are in draw order, so the last hit is the one on top.
            for (int i = regions.Count - 1; i >= 0; i--)
            {
                if (regions[i].Contains(x, y)) return regions[i];
            }
            return null;
        }
    }
}

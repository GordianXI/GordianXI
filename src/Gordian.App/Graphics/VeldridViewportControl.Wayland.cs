// src/Gordian.App/Graphics/VeldridViewportControl.Wayland.cs
using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Gordian.Core.Diagnostics;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The viewport on Avalonia's Wayland backend (#687, opt-in with <c>GORDIAN_WAYLAND=1</c>). There
    /// <see cref="NativeControlHost"/> never creates a native child, so the swapchain presents to a
    /// <see cref="WaylandSubsurface"/> of the control's window (or PiP popup) instead. It is created when the control is
    /// loaded (the window's surface exists by then), kept over the control's bounds on every layout pass, unmapped while
    /// the control is not effectively visible, resized when the window's scale changes (the shared
    /// <c>OnTopLevelScalingChanged</c>), and torn down when the control
    /// unloads. A load during that teardown waits for it, as a native child created while the old one retires does.
    /// </summary>
    public partial class VeldridViewportControl
    {
        private WaylandSubsurface? _waylandSurface;
        private TopLevel? _waylandTopLevel;

        /// <summary>How long to wait before asking again for a window surface Avalonia has not created yet.</summary>
        private static readonly TimeSpan WaylandSurfaceWait = TimeSpan.FromMilliseconds(50);

        /// <summary>How many times to ask again (two seconds in all) before giving up with an error.</summary>
        private const int MaxWaylandSurfaceWaits = 40;

        private int _waylandSurfaceWaits;
        private IDisposable? _waylandSurfaceWait;

        // Set on the UI thread, read by the render loop: an unmapped surface draws nothing, and a VSync present to it
        // waits for frame callbacks the compositor never sends (about 34 ms each on NVIDIA; a driver may wait longer).
        private volatile bool _waylandUnmapped;

        protected override void OnLoaded(RoutedEventArgs e)
        {
            base.OnLoaded(e);
            if (!OperatingSystem.IsLinux() || _waylandSurface != null || _activeNativeControl != null) return;
            if (TopLevel.GetTopLevel(this) is not { } top || !AvaloniaWaylandHandles.IsWayland(top)) return;
            if (_retiring)
            {
                _pendingInitialization = InitializeWaylandViewport;
                return;
            }
            InitializeWaylandViewport();
        }

        private void InitializeWaylandViewport()
        {
            _waylandSurfaceWait?.Dispose();
            _waylandSurfaceWait = null;
            if (!OperatingSystem.IsLinux() || !IsLoaded || _retiring || _waylandSurface != null || TopLevel.GetTopLevel(this) is not { } top) return;
            if (!AvaloniaWaylandHandles.TryGet(top, out var display, out var parent, out string error, out bool notCreatedYet))
            {
                if (notCreatedYet && ++_waylandSurfaceWaits <= MaxWaylandSurfaceWaits)
                {
                    // A popup's surface (a PiP thumbnail's) is made on Avalonia's Wayland thread after the control loads.
                    _waylandSurfaceWait = DispatcherTimer.RunOnce(InitializeWaylandViewport, WaylandSurfaceWait);
                    return;
                }
                GordianLog.Error(LogCategories.Graphics, notCreatedYet
                    ? $"Wayland viewport: the window's wl_surface was still not created after {MaxWaylandSurfaceWaits * WaylandSurfaceWait.TotalSeconds:0.#} s ({error})."
                    : $"Wayland viewport: cannot reach the window's wl_surface ({error}); Avalonia.Wayland " +
                      $"{typeof(AvaloniaWaylandPlatformExtensions).Assembly.GetName().Version} may have changed its internals.");
                return;
            }
            _waylandSurfaceWaits = 0;
            try
            {
                _waylandSurface = WaylandSubsurface.Create(display, parent);
                _waylandTopLevel = top;
                UpdateWaylandSubsurface();
                LayoutUpdated += OnWaylandLayoutUpdated;
                double scale = top.RenderScaling;
                GordianLog.Info(LogCategories.Graphics,
                    $"Wayland viewport: presenting to a subsurface (scale {scale:0.##}).");
                (uint pixelW, uint pixelH) = PixelSize(Bounds.Size);
                InitializeViewport(SwapchainSource.CreateWayland(display.Handle, _waylandSurface.Surface!.Handle), pixelW, pixelH, "wayland");
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Graphics, $"Wayland viewport initialization failed: {ex.Message}");
                UnhookWayland();
                DisposeViewportResources();
                _waylandSurface?.Dispose();
                _waylandSurface = null;
                ActiveBackendName = "None";
                GpuDeviceName = "None";
            }
        }

        protected override void OnUnloaded(RoutedEventArgs e)
        {
            base.OnUnloaded(e);
            if (_pendingInitialization == InitializeWaylandViewport) _pendingInitialization = null;
            _waylandSurfaceWait?.Dispose();
            _waylandSurfaceWait = null;
            _waylandSurfaceWaits = 0;
            if (_waylandSurface is not { } surface) return;
            _waylandSurface = null;
            UnhookWayland();
            RetireViewport(() =>
            {
                if (OperatingSystem.IsLinux()) surface.Dispose();
            });
        }

        /// <summary>
        /// Called by the window once its close is certain. On Wayland, Avalonia destroys the window's surface before this
        /// control unloads, so the render loop stops here, while the parent still exists, rather than presenting to an
        /// orphaned sub-surface. Elsewhere (the native child outlives the close) it does nothing.
        /// </summary>
        internal void StopDrawingBeforeWindowCloses()
        {
            if (_waylandSurface == null || _retiring) return;
            _waylandUnmapped = true;
            _renderLoopCts?.Cancel();
        }

        private void UnhookWayland()
        {
            LayoutUpdated -= OnWaylandLayoutUpdated;
            _waylandTopLevel = null;
            _waylandUnmapped = false;
        }

        private void OnWaylandLayoutUpdated(object? sender, EventArgs e) => UpdateWaylandSubsurface();

        /// <summary>
        /// Keeps the sub-surface over the control (its offset in the window and its logical size), and unmapped (the
        /// render loop paused) while the control is not effectively visible: a sub-surface is not clipped or hidden with
        /// the controls under it.
        /// </summary>
        private void UpdateWaylandSubsurface()
        {
            if (!OperatingSystem.IsLinux() || _waylandSurface is not { } surface || _waylandTopLevel is not { } top) return;
            if (!IsEffectivelyVisible)
            {
                if (surface.IsAttached) GordianLog.Debug(LogCategories.Graphics, "Wayland viewport: hidden, subsurface unmapped.");
                surface.Detach();
                _waylandUnmapped = true;
                return;
            }
            if (!surface.IsAttached)
            {
                surface.Attach();
                GordianLog.Debug(LogCategories.Graphics, "Wayland viewport: shown, subsurface mapped.");
            }
            _waylandUnmapped = false;
            // Surface-local: relative to the visual root (Avalonia's TopLevelHost), which spans the whole wl_surface.
            // Drawn (client-side) decorations, as on GNOME, put the TopLevel inside it, below the title bar and
            // inside the shadow, so a point relative to the TopLevel would land the sub-surface on the title bar.
            Visual root = this.GetVisualAncestors().LastOrDefault() ?? top;
            Avalonia.Point origin = this.TranslatePoint(default, root) ?? default;
            int x = (int)Math.Round(origin.X), y = (int)Math.Round(origin.Y);
            if (surface.Update(x, y, (int)Math.Round(Bounds.Width), (int)Math.Round(Bounds.Height)))
            {
                GordianLog.Debug(LogCategories.Graphics, $"Wayland viewport: subsurface at {x},{y}, {Bounds.Width:0}x{Bounds.Height:0}.");
                // The position (like a new sub-surface) is parent state: it applies when Avalonia next commits the
                // window's surface, which it does only when it draws a frame. Ask for one (see Render), or a move with
                // nothing else to redraw does not show until something else does.
                InvalidateVisual();
            }
        }

        /// <summary>
        /// On Wayland, fills the area under the sub-surface. Avalonia draws (and commits) a frame only for a visual
        /// whose drawing changed, and this control draws nothing otherwise, so without it the
        /// <see cref="Visual.InvalidateVisual"/> after a move would not reach the compositor. The fill shows only
        /// where the sub-surface lags a resize.
        /// </summary>
        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (_waylandSurface != null) context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        }
    }
}

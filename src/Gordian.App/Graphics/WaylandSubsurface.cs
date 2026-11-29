// src/Gordian.App/Graphics/WaylandSubsurface.cs
using System;
using System.Runtime.Versioning;
using NWayland.Protocols.Viewporter;
using NWayland.Protocols.Wayland;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The <c>wl_surface</c> the 3D viewport's Vulkan swapchain presents to on Avalonia's Wayland backend (#687), shown as a
    /// <c>wl_subsurface</c> of the Avalonia window's (or popup's) <c>wl_surface</c>. It stands in for the X11 child window,
    /// which Avalonia's Wayland backend cannot host. It has an empty input region, so the pointer and keyboard stay with the
    /// Avalonia window, and runs desynchronised, so Vulkan commits frames without waiting for Avalonia's.
    /// <c>wp_viewport</c> maps the pixel-sized swapchain onto the logical area, which keeps fractional scales right.
    /// <para>
    /// The surface lives as long as the swapchain; the sub-surface role does not. <see cref="Attach"/> gives the surface its
    /// role on the parent and <see cref="Detach"/> removes it, which unmaps the surface at once (the hidden-control case)
    /// while the swapchain keeps presenting to it. Every object lives on a private <see cref="WaylandQueue"/>, never on
    /// Avalonia's queue, and every request is made on the UI thread.
    /// </para>
    /// Protocol (wl_compositor, wl_subcompositor, wl_surface, wl_region, wl_subsurface, wp_viewporter) referenced from the
    /// Wayland protocol specification (https://wayland.freedesktop.org/docs/html/apa.html) and wayland-protocols
    /// viewporter.xml (https://gitlab.freedesktop.org/wayland/wayland-protocols), through NWayland's bindings.
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal sealed class WaylandSubsurface : IDisposable
    {
        private readonly WaylandQueue _queue;
        private readonly WlSurface _parent;
        private WlCompositor? _compositor;
        private WlSubcompositor? _subcompositor;
        private WpViewporter? _viewporter;
        private WpViewport? _viewport;
        private WlSubsurface? _subsurface;
        private int _lastX = int.MinValue, _lastY = int.MinValue, _lastW, _lastH;

        /// <summary>The surface the swapchain presents to; its <c>Handle</c> goes to <c>SwapchainSource.CreateWayland</c>.</summary>
        public WlSurface? Surface { get; private set; }

        /// <summary>Whether the surface is a sub-surface of its parent now (shown), rather than unmapped.</summary>
        public bool IsAttached => _subsurface != null;

        private WaylandSubsurface(WaylandQueue queue, WlSurface parent)
        {
            _queue = queue;
            _parent = parent;
        }

        /// <summary>Creates the surface on Avalonia's <paramref name="display"/> as a sub-surface of <paramref name="parent"/>, its parent for life.</summary>
        public static WaylandSubsurface Create(WlDisplay display, WlSurface parent)
        {
            ArgumentNullException.ThrowIfNull(parent);
            var s = new WaylandSubsurface(WaylandQueue.Create(display), parent);
            try
            {
                s.Build();
                s.Attach();
            }
            catch { s.Dispose(); throw; }
            return s;
        }

        private void Build()
        {
            // Every major compositor has wp_viewporter (KWin, Mutter, wlroots, Weston). Without it the swapchain would
            // need an integer buffer scale and a size that is a multiple of it, or the compositor ends the connection.
            _compositor = _queue.Bind<WlCompositor>("wl_compositor", 4);
            _subcompositor = _queue.Bind<WlSubcompositor>("wl_subcompositor", 1);
            _viewporter = _queue.Bind<WpViewporter>("wp_viewporter", 1);
            Surface = _compositor.CreateSurface();

            // An empty input region: pointer events fall through to the Avalonia window under it.
            using (WlRegion region = _compositor.CreateRegion())
            {
                Surface.SetInputRegion(region);
                region.Destroy();
            }

            _viewport = _viewporter.GetViewport(Surface);
            Surface.Commit();
            _queue.Flush();
        }

        /// <summary>
        /// Makes the surface a desynchronised sub-surface of its parent again (a no-op when it is one). It shows from the
        /// parent's next commit, with the position <see cref="Update"/> sends next.
        /// </summary>
        public void Attach()
        {
            if (_subsurface != null) return;
            _subsurface = _subcompositor!.GetSubsurface(Surface, _parent);
            _subsurface.SetDesync();
            // A new sub-surface starts at the parent's origin: the next Update sends the position again.
            _lastX = _lastY = int.MinValue;
            _queue.Flush();
        }

        /// <summary>
        /// Removes the sub-surface role, which unmaps the surface at once. The surface itself (and the swapchain on it)
        /// stays, so <see cref="Attach"/> can show it again.
        /// </summary>
        public void Detach()
        {
            if (_subsurface == null) return;
            _subsurface.Destroy();
            _subsurface.Dispose();
            _subsurface = null;
            _queue.Flush();
        }

        /// <summary>
        /// Places the sub-surface at <paramref name="x"/>,<paramref name="y"/> on the parent (surface-local logical pixels)
        /// and sizes it to <paramref name="width"/> x <paramref name="height"/> logical pixels. The position applies with
        /// the parent's next commit, the size with the next presented frame. A detached surface keeps only the size.
        /// Returns whether the position changed, so the caller can make the parent commit.
        /// </summary>
        public bool Update(int x, int y, int width, int height)
        {
            bool changed = false, moved = false;
            if (_subsurface != null && (x != _lastX || y != _lastY))
            {
                _subsurface.SetPosition(x, y);
                _lastX = x; _lastY = y;
                changed = moved = true;
            }
            width = Math.Max(1, width); height = Math.Max(1, height);
            if (width != _lastW || height != _lastH)
            {
                _viewport!.SetDestination(width, height);
                _lastW = width; _lastH = height;
                changed = true;
            }
            // Surface events (enter, leave) have no listener; drain them so the private queue stays empty.
            _queue.DispatchPending();
            if (changed) _queue.Flush();
            return moved;
        }

        /// <summary>Destroys the surface and every object made for it. The swapchain on it must be gone first.</summary>
        public void Dispose()
        {
            if (_viewport != null) { _viewport.Destroy(); _viewport.Dispose(); _viewport = null; }
            Detach();
            if (Surface != null) { Surface.Destroy(); Surface.Dispose(); Surface = null; }
            if (_viewporter != null) { _viewporter.Destroy(); _viewporter.Dispose(); _viewporter = null; }
            if (_subcompositor != null) { _subcompositor.Destroy(); _subcompositor.Dispose(); _subcompositor = null; }
            // wl_compositor has no destroy request at the version bound here (4): drop the client proxy.
            _compositor?.Dispose();
            _compositor = null;
            _queue.Flush();
            _queue.Dispose();
        }
    }
}

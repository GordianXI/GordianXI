// src/Gordian.App/Graphics/WaylandWindowIcon.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Gordian.Core.Diagnostics;
using Microsoft.Win32.SafeHandles;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgToplevelIconV1;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The GordianXI icon on every window on Avalonia's Wayland backend (#687). A Wayland window has no icon of its own:
    /// the compositor shows the icon of the desktop file named by the window's app id, and with none installed (a portable
    /// build) KDE shows its generic Wayland icon. Avalonia.Wayland 12.2 ignores <see cref="Window.Icon"/>, so this sets
    /// the icon itself through <c>xdg_toplevel_icon_v1</c>: one icon for the process, from <c>Assets/gordian.png</c> at
    /// 256 and 64 pixels in <c>wl_shm</c> buffers, assigned to each window as it opens. The icon and its buffers live as
    /// long as the process (the protocol forbids destroying a buffer before its icon). A compositor without the
    /// protocol (GNOME's Mutter, for one) keeps showing the desktop file's icon.
    /// Protocol referenced from wayland-protocols staging/xdg-toplevel-icon/xdg-toplevel-icon-v1.xml and the Wayland
    /// protocol specification for wl_shm (https://gitlab.freedesktop.org/wayland/wayland-protocols,
    /// https://wayland.freedesktop.org/docs/html/apa.html), through NWayland's bindings.
    /// </summary>
    [SupportedOSPlatform("linux")]
    internal static unsafe class WaylandWindowIcon
    {
        private static readonly int[] IconSizes = { 256, 64 };

        // Kept for the icon's (the process's) life: the protocol forbids destroying a buffer before its icon.
        private static readonly List<WlBuffer> Buffers = new();

        private static WaylandQueue? _queue;
        private static XdgToplevelIconManagerV1? _manager;
        private static XdgToplevelIconV1? _icon;
        private static bool _unavailable;

        /// <summary>
        /// Gives <paramref name="window"/> the GordianXI icon when it runs on Wayland; called as it opens (a window's
        /// <c>xdg_toplevel</c> exists from its construction). UI thread only.
        /// </summary>
        public static void Apply(Window window)
        {
            if (_unavailable || !AvaloniaWaylandHandles.IsWayland(window)) return;
            if (!AvaloniaWaylandHandles.TryGetToplevel(window, out WlDisplay? display, out var toplevel, out string error))
            {
                GordianLog.Warn(LogCategories.App, $"Wayland window icon: no xdg_toplevel for '{window.Title}' ({error}); it keeps the compositor's default icon.");
                return;
            }
            try
            {
                if (_icon == null && !CreateIcon(display)) return;
                // Applied with the window's next commit, which its first frame makes.
                _manager!.SetIcon(toplevel, _icon);
                _queue!.Flush();
            }
            catch (Exception ex)
            {
                _unavailable = true;
                GordianLog.Warn(LogCategories.App, $"Wayland window icon: could not be set ({ex.Message}); windows keep the compositor's default icon.");
            }
        }

        private static bool CreateIcon(WlDisplay display)
        {
            _queue = WaylandQueue.Create(display);
            if (!_queue.Has("xdg_toplevel_icon_manager_v1"))
            {
                _unavailable = true;
                GordianLog.Info(LogCategories.App, "Wayland window icon: the compositor has no xdg_toplevel_icon_manager_v1; windows show its default icon.");
                _queue.Dispose();
                _queue = null;
                return false;
            }
            _manager = _queue.Bind<XdgToplevelIconManagerV1>("xdg_toplevel_icon_manager_v1", 1);
            var icon = _manager.CreateIcon();
            using (WlShm shm = _queue.Bind<WlShm>("wl_shm", 1))
            using (var source = new Bitmap(AssetLoader.Open(new Uri("avares://GordianXI/Assets/gordian.png"))))
            {
                foreach (int size in IconSizes)
                {
                    WlBuffer buffer = Buffer(shm, source, size);
                    Buffers.Add(buffer);
                    icon.AddBuffer(buffer, 1);
                }
            }
            _icon = icon;
            // The icon's queue is never dispatched: stop the registry's events, and drop the manager's and wl_shm's
            // first ones (icon_size, done, format), which nothing needs.
            _queue.CloseRegistry();
            _queue.DispatchPending();
            _queue.Flush();
            GordianLog.Debug(LogCategories.App, "Wayland window icon: created from Assets/gordian.png.");
            return true;
        }

        /// <summary>A <paramref name="size"/>-pixel square <c>wl_buffer</c> holding <paramref name="source"/>.</summary>
        private static WlBuffer Buffer(WlShm shm, Bitmap source, int size)
        {
            int stride = size * 4, length = stride * size;
            byte[] pixels = Pixels(source, size);
            using SafeFileHandle fd = MemoryFile(length);
            RandomAccess.Write(fd, pixels, 0);
            // libwayland duplicates the descriptor as it sends the request, so ours closes when this returns; the
            // buffer keeps the memory once the pool is gone.
            using WlShmPool pool = shm.CreatePool((int)fd.DangerousGetHandle(), length);
            WlBuffer buffer = pool.CreateBuffer(0, size, size, stride, WlShm.FormatEnum.Argb8888);
            pool.Destroy();
            return buffer;
        }

        /// <summary><paramref name="source"/> scaled to <paramref name="size"/> pixels, as premultiplied B, G, R, A bytes.</summary>
        private static byte[] Pixels(Bitmap source, int size)
        {
            using var scaled = source.CreateScaledBitmap(new PixelSize(size, size), BitmapInterpolationMode.HighQuality);
            var pixels = new byte[size * size * 4];
            fixed (byte* p = pixels) scaled.CopyPixels(new PixelRect(0, 0, size, size), (IntPtr)p, pixels.Length, size * 4);
            bool rgba = scaled.Format == PixelFormats.Rgba8888;
            bool premultiplied = scaled.AlphaFormat != AlphaFormat.Unpremul;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (rgba) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                if (premultiplied) continue;
                int a = pixels[i + 3];
                pixels[i] = (byte)(pixels[i] * a / 255);
                pixels[i + 1] = (byte)(pixels[i + 1] * a / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * a / 255);
            }
            return pixels;
        }

        /// <summary>An anonymous in-memory file of <paramref name="length"/> bytes (<c>memfd_create</c>).</summary>
        private static SafeFileHandle MemoryFile(int length)
        {
            int fd = memfd_create("gordianxi-icon", MfdCloexec);
            if (fd < 0) throw new InvalidOperationException($"memfd_create failed (errno {Marshal.GetLastPInvokeError()}).");
            var handle = new SafeFileHandle(fd, ownsHandle: true);
            if (ftruncate(fd, length) != 0)
            {
                handle.Dispose();
                throw new InvalidOperationException($"ftruncate failed (errno {Marshal.GetLastPInvokeError()}).");
            }
            return handle;
        }

        private const uint MfdCloexec = 1;

        [DllImport("libc", SetLastError = true)] private static extern int memfd_create(string name, uint flags);
        [DllImport("libc", SetLastError = true)] private static extern int ftruncate(int fd, long length);
    }
}

// src/Gordian.App/Graphics/AvaloniaWaylandHandles.cs
using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Avalonia.Controls;
using NWayland.Protocols.Wayland;
using NWayland.Protocols.XdgShell;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Reads the NWayland <c>wl_display</c>, <c>wl_surface</c> and <c>xdg_toplevel</c> objects behind an Avalonia window
    /// or popup on Avalonia's Wayland backend (#687), which exposes none of them: its platform handle is null and it hosts
    /// no native controls. This walks internal members of Avalonia.Wayland 12.2 (<c>WindowBaseImpl.SurfaceProxy</c> to the
    /// worker-side <c>WSurface</c>), so an Avalonia update can break it. It then returns false, and the viewport stays
    /// blank and the window keeps the compositor's default icon rather than anything crashing;
    /// <c>AvaloniaWaylandHandlesTests</c> fails on the bump, since it runs <see cref="CheckMembers"/> against the
    /// referenced assembly. Until Avalonia offers a supported handle (or Wayland <see cref="NativeControlHost"/> support),
    /// keep the member names here and that test in step. The objects themselves are NWayland's public types, which
    /// <see cref="WaylandSubsurface"/> and <see cref="WaylandWindowIcon"/> pass straight to NWayland's requests.
    /// Member names read from the decompiled Avalonia.Wayland 12.2.0 (MIT, https://github.com/AvaloniaUI/Avalonia).
    /// </summary>
    internal static class AvaloniaWaylandHandles
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>The window and popup implementation's base class, which has the surface proxy.</summary>
        internal const string WindowBaseImplType = "Avalonia.Wayland.WindowBaseImpl";

        /// <summary>The worker-side surface the proxy targets, which owns the <c>wl_surface</c>.</summary>
        internal const string SurfaceType = "Avalonia.Wayland.Server.Persistent.WSurface";

        /// <summary><c>WindowBaseImpl</c>'s proxy for the current <c>xdg_surface</c> (null while none is created).</summary>
        internal const string SurfaceProxyProperty = "SurfaceProxy";

        /// <summary>The private field in which each generated proxy keeps its worker-side target.</summary>
        internal const string ProxyTargetField = "_target";

        /// <summary><c>WSurface</c>'s <see cref="WlSurface"/> (null while disconnected).</summary>
        internal const string WlSurfaceProperty = "WlSurface";

        /// <summary><c>WSurface</c>'s <see cref="WlDisplay"/> (null while disconnected).</summary>
        internal const string DisplayProperty = "CurrentDisplay";

        /// <summary>The worker-side surface of a window (not a popup), which owns its <c>xdg_toplevel</c>.</summary>
        internal const string TopLevelSurfaceType = "Avalonia.Wayland.Server.Persistent.WXdgTopLevel";

        /// <summary><c>WXdgTopLevel</c>'s <see cref="XdgToplevel"/> (null while not created).</summary>
        internal const string XdgToplevelField = "_xdgTopLevel";

        /// <summary>Whether <paramref name="topLevel"/> runs on Avalonia's Wayland backend.</summary>
        public static bool IsWayland(TopLevel topLevel) =>
            topLevel.PlatformImpl?.GetType().Namespace?.StartsWith("Avalonia.Wayland", StringComparison.Ordinal) == true;

        /// <summary>
        /// Reads the window's display and surface, or explains in <paramref name="error"/> why it could not.
        /// <paramref name="notCreatedYet"/> is set when the members were found but the surface does not exist yet: a
        /// popup's <c>wl_surface</c> is created on Avalonia's Wayland thread after the popup opens, so a control in it can
        /// load first. Asking again shortly can then succeed; any other failure is final.
        /// </summary>
        public static bool TryGet(TopLevel topLevel, [NotNullWhen(true)] out WlDisplay? display, [NotNullWhen(true)] out WlSurface? surface,
            out string error, out bool notCreatedYet)
        {
            display = null;
            surface = null;
            notCreatedYet = false;
            try
            {
                if (!TryGetSurfaceObject(topLevel, out object? wsurface, out error, out notCreatedYet)) return false;
                PropertyInfo? surfaceProperty = FindProperty(wsurface.GetType(), WlSurfaceProperty);
                PropertyInfo? displayProperty = FindProperty(wsurface.GetType(), DisplayProperty);
                if (surfaceProperty?.PropertyType != typeof(WlSurface) || displayProperty?.PropertyType != typeof(WlDisplay))
                {
                    error = $"{wsurface.GetType().Name} has no {WlSurfaceProperty} ({nameof(WlSurface)}) or {DisplayProperty} ({nameof(WlDisplay)})";
                    return false;
                }
                surface = (WlSurface?)surfaceProperty.GetValue(wsurface);
                display = (WlDisplay?)displayProperty.GetValue(wsurface);
                if (surface == null || display == null) { error = "the surface or display is not created yet"; notCreatedYet = true; return false; }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Reads a window's display and <c>xdg_toplevel</c>, or explains in <paramref name="error"/> why it could not
        /// (a popup has none).
        /// </summary>
        public static bool TryGetToplevel(TopLevel topLevel, [NotNullWhen(true)] out WlDisplay? display,
            [NotNullWhen(true)] out XdgToplevel? toplevel, out string error)
        {
            display = null;
            toplevel = null;
            try
            {
                if (!TryGetSurfaceObject(topLevel, out object? wsurface, out error, out _)) return false;
                toplevel = FindField(wsurface.GetType(), XdgToplevelField)?.GetValue(wsurface) as XdgToplevel;
                display = FindProperty(wsurface.GetType(), DisplayProperty)?.GetValue(wsurface) as WlDisplay;
                if (toplevel == null || display == null) { error = $"{wsurface.GetType().Name} has no xdg_toplevel or display"; return false; }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>The worker-side <c>WSurface</c> behind <paramref name="topLevel"/>'s current surface proxy.</summary>
        private static bool TryGetSurfaceObject(TopLevel topLevel, [NotNullWhen(true)] out object? wsurface, out string error, out bool notCreatedYet)
        {
            wsurface = null;
            notCreatedYet = false;
            object? impl = topLevel.PlatformImpl;
            if (impl == null) { error = "no platform implementation"; return false; }

            PropertyInfo? proxyProperty = FindProperty(impl.GetType(), SurfaceProxyProperty);
            if (proxyProperty == null) { error = $"{impl.GetType().Name}.{SurfaceProxyProperty} is missing"; return false; }
            object? proxy = proxyProperty.GetValue(impl);
            if (proxy == null) { error = $"{impl.GetType().Name}.{SurfaceProxyProperty} is null"; notCreatedYet = true; return false; }

            wsurface = FindField(proxy.GetType(), ProxyTargetField)?.GetValue(proxy);
            if (wsurface == null) { error = $"{proxy.GetType().Name}.{ProxyTargetField} is null"; return false; }
            error = "";
            return true;
        }

        /// <summary>
        /// Checks that every member <see cref="TryGet"/> and <see cref="TryGetToplevel"/> read exists in
        /// <paramref name="waylandAssembly"/> with the NWayland type they expect: null when the path holds, otherwise the
        /// first member that is missing. Needs no compositor.
        /// </summary>
        internal static string? CheckMembers(Assembly waylandAssembly)
        {
            ArgumentNullException.ThrowIfNull(waylandAssembly);
            Type? windowBase = waylandAssembly.GetType(WindowBaseImplType);
            if (windowBase == null) return $"type {WindowBaseImplType}";
            if (FindProperty(windowBase, SurfaceProxyProperty) is not { } proxyProperty) return $"{WindowBaseImplType}.{SurfaceProxyProperty}";
            if (FindField(proxyProperty.PropertyType, ProxyTargetField) is not { } targetField)
                return $"{proxyProperty.PropertyType.FullName}.{ProxyTargetField}";

            Type? wsurface = waylandAssembly.GetType(SurfaceType);
            if (wsurface == null) return $"type {SurfaceType}";
            // The field is declared as an interface; the surfaces behind it (WXdgTopLevel, WXdgPopup) derive from WSurface.
            if (!Array.Exists(waylandAssembly.GetTypes(), t => targetField.FieldType.IsAssignableFrom(t) && wsurface.IsAssignableFrom(t)))
                return $"{ProxyTargetField} ({targetField.FieldType.FullName}) no longer holds a {SurfaceType}";
            if (FindProperty(wsurface, WlSurfaceProperty)?.PropertyType != typeof(WlSurface)) return $"{SurfaceType}.{WlSurfaceProperty} ({nameof(WlSurface)})";
            if (FindProperty(wsurface, DisplayProperty)?.PropertyType != typeof(WlDisplay)) return $"{SurfaceType}.{DisplayProperty} ({nameof(WlDisplay)})";

            Type? topLevelSurface = waylandAssembly.GetType(TopLevelSurfaceType);
            if (topLevelSurface == null || !wsurface.IsAssignableFrom(topLevelSurface)) return $"type {TopLevelSurfaceType}";
            if (FindField(topLevelSurface, XdgToplevelField)?.FieldType != typeof(XdgToplevel)) return $"{TopLevelSurfaceType}.{XdgToplevelField} ({nameof(XdgToplevel)})";
            return null;
        }

        // Walks the type and its bases, taking the most derived declaration (proxies hide ProxyTarget with `new`).
        private static PropertyInfo? FindProperty(Type? type, string name)
        {
            for (; type != null; type = type.BaseType)
                if (type.GetProperty(name, Any | BindingFlags.DeclaredOnly) is { } p) return p;
            return null;
        }

        private static FieldInfo? FindField(Type? type, string name)
        {
            for (; type != null; type = type.BaseType)
                if (type.GetField(name, Any | BindingFlags.DeclaredOnly) is { } f) return f;
            return null;
        }
    }
}

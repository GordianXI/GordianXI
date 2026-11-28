using System;
using System.Runtime.InteropServices;

namespace Gordian.App.Graphics;

/// <summary>
/// Keeps the viewport NSView's <c>CAMetalLayer</c> at the scale the swapchain is sized with (#392). MoltenVK sizes the
/// surface as the layer's bounds times its <c>contentsScale</c> and reports <c>VK_SUBOPTIMAL_KHR</c> on every present
/// when the swapchain differs, which NeoVeldrid answers by recreating the swapchain each frame (the screen flickers).
/// NeoVeldrid 1.3.1 sets <c>contentsScale</c> only for views with <c>wantsBestResolutionOpenGLSurface</c>, which
/// Avalonia's child NSView lacks, so on a Retina display the layer stayed at 1.0 while the swapchain was sized in
/// pixels (2880x1740 against a 1440x870 layer on a reporter's M1, 2026-11-28). The layer is created here before
/// NeoVeldrid's surface creation, which reuses an existing <c>CAMetalLayer</c>. Call on the UI thread only.
/// </summary>
internal static class MacMetalLayer
{
    private const string ObjCLib = "/usr/lib/libobjc.A.dylib";

    /// <summary>Gives <paramref name="nsView"/> a <c>CAMetalLayer</c> (if it has none) at <paramref name="scale"/>.</summary>
    public static void Prepare(IntPtr nsView, double scale)
    {
        if (!OperatingSystem.IsMacOS() || nsView == IntPtr.Zero) return;
        if (GetMetalLayer(nsView) == IntPtr.Zero)
        {
            IntPtr layer = MsgSend(MsgSend(objc_getClass("CAMetalLayer"), Sel("alloc")), Sel("init"));
            MsgSend(nsView, Sel("setLayer:"), layer); // the view retains it
            MsgSend(layer, Sel("release"));
            MsgSend(nsView, Sel("setWantsLayer:"), true);
        }
        SetContentsScale(nsView, scale);
    }

    /// <summary>Sets the view's Metal layer to <paramref name="scale"/>; does nothing when it is already there.</summary>
    public static void SetContentsScale(IntPtr nsView, double scale)
    {
        if (!OperatingSystem.IsMacOS() || nsView == IntPtr.Zero || scale <= 0) return;
        IntPtr layer = GetMetalLayer(nsView);
        if (layer == IntPtr.Zero || MsgSendDouble(layer, Sel("contentsScale")) == scale) return;
        MsgSend(layer, Sel("setContentsScale:"), scale);
    }

    private static IntPtr GetMetalLayer(IntPtr nsView)
    {
        IntPtr layer = MsgSend(nsView, Sel("layer"));
        return layer != IntPtr.Zero && MsgSendBool(layer, Sel("isKindOfClass:"), objc_getClass("CAMetalLayer")) ? layer : IntPtr.Zero;
    }

    private static IntPtr Sel(string name) => sel_registerName(name);

    [DllImport(ObjCLib)]
    private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjCLib)]
    private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern IntPtr MsgSend(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend(IntPtr receiver, IntPtr selector, IntPtr arg);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool arg);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern void MsgSend(IntPtr receiver, IntPtr selector, double arg);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    private static extern double MsgSendDouble(IntPtr receiver, IntPtr selector);

    [DllImport(ObjCLib, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool MsgSendBool(IntPtr receiver, IntPtr selector, IntPtr arg);
}

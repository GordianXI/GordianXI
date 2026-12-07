// src/Gordian.App/Graphics/ViewportSwitcherDock.cs
using System;

namespace Gordian.App.Graphics
{
    /// <summary>The edge of the 3D view the Side Rail switcher docks on (#321).</summary>
    public enum SideRailEdge
    {
        /// <summary>The left edge (the default).</summary>
        Left,

        /// <summary>The right edge.</summary>
        Right,
    }

    /// <summary>The edge of the 3D view the Top Ribbon switcher docks on (#321).</summary>
    public enum TopRibbonEdge
    {
        /// <summary>The top edge (the default).</summary>
        Top,

        /// <summary>The bottom edge.</summary>
        Bottom,
    }

    /// <summary>
    /// The auto-hiding Top Ribbon and Side Rail switchers' timing and reveal edge (#321): the defaults are the values the
    /// bars had before they were settings, the ranges are what Settings → 3D Viewport offers.
    /// </summary>
    public static class ViewportSwitcherDock
    {
        /// <summary>How long a revealed bar stays after the pointer leaves it (ms), by default.</summary>
        public const int DefaultAutoHideDelayMs = 300;

        /// <summary>How close to its edge of the view (device-independent pixels) the pointer reveals a bar, by default.</summary>
        public const int DefaultRevealEdgeDip = 6;

        public const int MinAutoHideDelayMs = 0, MaxAutoHideDelayMs = 5000;
        public const int MinRevealEdgeDip = 1, MaxRevealEdgeDip = 64;

        /// <summary>The auto-hide delays the settings offer (ms).</summary>
        public static readonly int[] AutoHideDelayChoices = { 0, 100, 200, 300, 500, 750, 1000, 1500, 2000, 3000 };

        /// <summary>The reveal edge sizes the settings offer (device-independent pixels).</summary>
        public static readonly int[] RevealEdgeChoices = { 2, 4, 6, 8, 12, 16, 24, 32 };

        public static int ClampAutoHideDelay(int ms) => Math.Clamp(ms, MinAutoHideDelayMs, MaxAutoHideDelayMs);

        public static int ClampRevealEdge(int dip) => Math.Clamp(dip, MinRevealEdgeDip, MaxRevealEdgeDip);

        /// <summary>
        /// Whether a pointer at <paramref name="y"/> on a surface <paramref name="surfaceHeight"/> tall reveals the ribbon
        /// docked on <paramref name="edge"/>: within <paramref name="edgePixels"/> of that edge (all in surface pixels).
        /// </summary>
        public static bool RevealsRibbon(TopRibbonEdge edge, double y, double surfaceHeight, double edgePixels) =>
            edge == TopRibbonEdge.Bottom ? surfaceHeight > 0 && y >= surfaceHeight - edgePixels : y <= edgePixels;

        /// <summary>
        /// Whether a pointer at <paramref name="x"/> on a surface <paramref name="surfaceWidth"/> wide reveals the rail
        /// docked on <paramref name="edge"/>: within <paramref name="edgePixels"/> of that edge (all in surface pixels).
        /// </summary>
        public static bool RevealsRail(SideRailEdge edge, double x, double surfaceWidth, double edgePixels) =>
            edge == SideRailEdge.Right ? surfaceWidth > 0 && x >= surfaceWidth - edgePixels : x <= edgePixels;
    }
}

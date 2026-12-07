// src/Gordian.Engine/Ui/StockUiSnap.cs
using System;
using System.Collections.Generic;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The unlocked stock UI's alignment aids (#211, opt-in, not in the legacy client): snapping a dragged window to the
    /// alignment grid and, optionally, to the screen's and the other windows' edges. Pure math on screen pixels, so the
    /// drag controller and the overlay share it.
    /// <para>
    /// The grid starts at the screen's top-left corner and its cell is <see cref="StockUiLayout.GridSize"/> UI units
    /// times the UI scale (<see cref="CellPixels"/>), so it follows <c>/uilayout scale</c> and the display's scale.
    /// Edge snapping wins over the grid: a window edge within <see cref="EdgeSnapDistance"/> UI units of a screen edge or
    /// another window's edge lands on it; otherwise, with grid snap on, the window's top-left lands on the nearest grid
    /// line.
    /// </para>
    /// </summary>
    public static class StockUiSnap
    {
        /// <summary>How close (UI units, times the UI scale) a window edge must come to an edge to snap to it.</summary>
        public const float EdgeSnapDistance = 8.0f;

        /// <summary>The grid's cell in screen pixels: <paramref name="gridSize"/> UI units at <paramref name="scale"/> (never under 1).</summary>
        public static float CellPixels(int gridSize, float scale) =>
            Math.Max(1.0f, gridSize * (float.IsFinite(scale) && scale > 0 ? scale : 1.0f));

        /// <summary>The grid line nearest <paramref name="value"/> (lines at multiples of <paramref name="cell"/>).</summary>
        public static float ToGrid(float value, float cell) =>
            cell > 0 ? MathF.Round(value / cell, MidpointRounding.AwayFromZero) * cell : value;

        /// <summary>
        /// Snaps one axis of a dragged rectangle that starts at <paramref name="start"/> and is <paramref name="length"/>
        /// long on a screen <paramref name="limit"/> long. With <paramref name="snapEdges"/> either end of the rectangle
        /// lands on the nearest of the screen's ends and <paramref name="edges"/> (other windows' edges on this axis)
        /// within <paramref name="threshold"/>; failing that, with <paramref name="snapGrid"/> the start lands on the
        /// nearest grid line of <paramref name="cell"/>. The result is kept on screen.
        /// </summary>
        public static float SnapAxis(float start, float length, float limit, bool snapGrid, float cell,
            bool snapEdges, IReadOnlyList<float> edges, float threshold)
        {
            float result = start;
            bool snapped = false;
            if (snapEdges)
            {
                float best = threshold;
                void Consider(float edge)
                {
                    float toStart = Math.Abs(edge - start);
                    if (toStart <= best) { best = toStart; result = edge; snapped = true; }
                    float toEnd = Math.Abs(edge - (start + length));
                    if (toEnd < best) { best = toEnd; result = edge - length; snapped = true; }
                }
                Consider(0);
                Consider(limit);
                for (int i = 0; i < edges.Count; i++) Consider(edges[i]);
            }
            if (!snapped && snapGrid) result = ToGrid(start, cell);
            return Math.Clamp(result, 0, Math.Max(0, limit - length));
        }

        /// <summary>
        /// Snaps a dragged rectangle's top-left (screen pixels) with the layout's grid and edge settings.
        /// <paramref name="others"/> are the other windows' rectangles (the dragged one and the overlay's buttons left out).
        /// </summary>
        public static (float X, float Y) Snap(float x, float y, float width, float height, float screenWidth, float screenHeight,
            bool snapGrid, bool snapEdges, int gridSize, float scale, IReadOnlyList<(float X, float Y, float Width, float Height)> others)
        {
            if (!snapGrid && !snapEdges) return (x, y);
            float cell = CellPixels(gridSize, scale);
            float threshold = EdgeSnapDistance * (float.IsFinite(scale) && scale > 0 ? scale : 1.0f);
            var xEdges = new List<float>(others.Count * 2);
            var yEdges = new List<float>(others.Count * 2);
            if (snapEdges)
            {
                foreach (var r in others)
                {
                    xEdges.Add(r.X);
                    xEdges.Add(r.X + r.Width);
                    yEdges.Add(r.Y);
                    yEdges.Add(r.Y + r.Height);
                }
            }
            return (SnapAxis(x, width, screenWidth, snapGrid, cell, snapEdges, xEdges, threshold),
                SnapAxis(y, height, screenHeight, snapGrid, cell, snapEdges, yEdges, threshold));
        }
    }
}

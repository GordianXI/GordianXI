// src/Gordian.App/Graphics/ScreenRect.cs
using System;
using System.Numerics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The part of the screen a set of world points covers, for the passes that copy only that part of the scene: the
    /// blur aura's edge blur (#82) and the distortion pass's shifted copies (#882). An NDC rectangle is
    /// (min x, min y, max x, max y).
    /// </summary>
    internal static class ScreenRect
    {
        /// <summary>The whole screen in NDC.</summary>
        public static readonly Vector4 FullScreen = new(-1f, -1f, 1f, 1f);

        /// <summary>An NDC rectangle with no point in it yet, to grow with <see cref="Include"/>.</summary>
        public static readonly Vector4 Empty = new(float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);

        /// <summary>
        /// Grows <paramref name="ndc"/> to hold <paramref name="world"/> projected; false when the point is at or behind the
        /// eye, where the caller takes <see cref="FullScreen"/>.
        /// </summary>
        public static bool Include(Vector3 world, Matrix4x4 viewProjection, ref Vector4 ndc)
        {
            var clip = Vector4.Transform(new Vector4(world, 1f), viewProjection);
            if (clip.W <= 0.01f) return false;
            float x = clip.X / clip.W, y = clip.Y / clip.W;
            ndc = new Vector4(MathF.Min(ndc.X, x), MathF.Min(ndc.Y, y), MathF.Max(ndc.Z, x), MathF.Max(ndc.W, y));
            return true;
        }

        /// <summary>The rectangle cut to the screen.</summary>
        public static Vector4 Clamp(Vector4 ndc) =>
            new(Math.Clamp(ndc.X, -1f, 1f), Math.Clamp(ndc.Y, -1f, 1f), Math.Clamp(ndc.Z, -1f, 1f), Math.Clamp(ndc.W, -1f, 1f));

        /// <summary>
        /// The pixel rectangle (x, y, width, height; rows from the top) of an NDC rectangle on a <paramref name="width"/> x
        /// <paramref name="height"/> target, grown by <paramref name="padPixels"/>; empty when it is off the target.
        /// </summary>
        public static (uint X, uint Y, uint Width, uint Height) Pixels(Vector4 ndc, uint width, uint height, float padPixels, bool clipYInverted)
        {
            float x0 = (ndc.X + 1f) * 0.5f * width - padPixels;
            float x1 = (ndc.Z + 1f) * 0.5f * width + padPixels;
            float top = clipYInverted ? (ndc.Y + 1f) * 0.5f : (1f - ndc.W) * 0.5f;
            float bottom = clipYInverted ? (ndc.W + 1f) * 0.5f : (1f - ndc.Y) * 0.5f;
            float y0 = top * height - padPixels, y1 = bottom * height + padPixels;
            uint ix0 = (uint)Math.Clamp(MathF.Floor(x0), 0f, width), ix1 = (uint)Math.Clamp(MathF.Ceiling(x1), 0f, width);
            uint iy0 = (uint)Math.Clamp(MathF.Floor(y0), 0f, height), iy1 = (uint)Math.Clamp(MathF.Ceiling(y1), 0f, height);
            return ix1 <= ix0 || iy1 <= iy0 ? (0, 0, 0, 0) : (ix0, iy0, ix1 - ix0, iy1 - iy0);
        }
    }
}

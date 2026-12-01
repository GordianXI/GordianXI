// src/Gordian.App/Graphics/RenderScale.cs
using System;

namespace Gordian.App.Graphics
{
    /// <summary>How the main viewport sizes its 3D scene against the window (#410; FSR is #411).</summary>
    public enum RenderScaleMode
    {
        /// <summary>The scene draws straight into the window at its size: today's pipeline, no extra pass (default).</summary>
        Native,

        /// <summary>
        /// The scene draws offscreen at the window size times <see cref="ViewportRenderSettings.SimpleRenderScale"/> and is
        /// resampled to the window: below 1.0 a sharp upsample (cheaper), above 1.0 an area downsample (SSAA).
        /// </summary>
        Simple,
    }

    /// <summary>The filter that upsamples a scene drawn below the window size (#410).</summary>
    public enum RenderScaleUpsampleFilter
    {
        /// <summary>Catmull-Rom bicubic from nine bilinear taps: sharper (default).</summary>
        Sharp,

        /// <summary>One bilinear tap: the cheapest, softer.</summary>
        Bilinear,
    }

    /// <summary>A scene size worked out from a window size and a render scale: the scale actually used after the clamps.</summary>
    public readonly record struct RenderSize(uint Width, uint Height, float Scale)
    {
        /// <summary>Whether this size is the window's own (no offscreen scene).</summary>
        public bool IsNative => Scale == 1.0f;
    }

    /// <summary>
    /// The render scale's limits and the render size it gives (#410). The scale is per axis and uniform, derived from the
    /// window's size, so it follows resizes, monitor moves and display scale changes. The render size is capped at
    /// <see cref="MaxRenderWidth"/> x <see cref="MaxRenderHeight"/> (about 265 MB of colour and depth) and the device's
    /// largest texture, and floored at <see cref="MinRenderWidth"/> x <see cref="MinRenderHeight"/> (or the window, when smaller).
    /// </summary>
    public static class RenderScale
    {
        public const float MinSimple = 0.5f;
        public const float MaxSimple = 2.0f;
        public const float Step = 0.05f;
        public const uint MaxRenderWidth = 7680;
        public const uint MaxRenderHeight = 4320;
        public const uint MinRenderWidth = 320;
        public const uint MinRenderHeight = 240;

        /// <summary>The largest texture assumed when the device does not say: D3D11 feature level 11's 16384.</summary>
        public const uint DefaultMaxTextureSize = 16384;

        /// <summary>A Simple scale clamped to 0.5-2.0 and rounded to the slider's 0.05 steps (a saved 1.0 stays exactly 1.0).</summary>
        public static float SnapSimple(float scale)
        {
            if (!float.IsFinite(scale)) return 1.0f;
            float clamped = Math.Clamp(scale, MinSimple, MaxSimple);
            // Whole hundredths, so 20 steps of 0.05 land exactly on 1.0f.
            return MathF.Round(MathF.Round(clamped / Step) * Step * 100f) / 100f;
        }

        /// <summary>The scale a mode draws at: 1.0 for Native, the snapped Simple scale for Simple.</summary>
        public static float For(RenderScaleMode mode, float simpleScale) => mode == RenderScaleMode.Simple ? SnapSimple(simpleScale) : 1.0f;

        /// <summary>
        /// The scene size for a <paramref name="width"/> x <paramref name="height"/> window at <paramref name="scale"/>, with
        /// the limits applied uniformly to both axes (so the scene keeps the window's shape) and the scale they leave.
        /// </summary>
        public static RenderSize RenderSize(uint width, uint height, float scale, uint maxTextureSize)
        {
            width = Math.Max(width, 1u);
            height = Math.Max(height, 1u);
            if (!float.IsFinite(scale) || scale <= 0f || scale == 1.0f) return new RenderSize(width, height, 1.0f);
            uint maxW = Math.Min(MaxRenderWidth, Math.Max(maxTextureSize, 1u));
            uint maxH = Math.Min(MaxRenderHeight, Math.Max(maxTextureSize, 1u));
            double factor = Math.Min(scale, Math.Min((double)maxW / width, (double)maxH / height));
            // The floor never asks for more than the window itself.
            double floor = Math.Min(1.0, Math.Max((double)MinRenderWidth / width, (double)MinRenderHeight / height));
            factor = Math.Max(factor, floor);
            if (Math.Abs(factor - 1.0) < 1e-6) return new RenderSize(width, height, 1.0f);
            uint w = (uint)Math.Clamp(Math.Round(width * factor), 1, maxW);
            uint h = (uint)Math.Clamp(Math.Round(height * factor), 1, maxH);
            return new RenderSize(w, h, (float)factor);
        }

        /// <summary>The pixel multiple of a scale (0.5 -> 0.25x, 2.0 -> 4x), as Settings shows it.</summary>
        public static float PixelMultiple(float scale) => scale * scale;
    }
}

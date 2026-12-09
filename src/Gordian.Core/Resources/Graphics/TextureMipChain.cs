// src/Gordian.Core/Resources/Graphics/TextureMipChain.cs
using System;
using System.Collections.Generic;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Builds the mip chain of a decoded RGBA texture on the CPU (#743). FFXI's texture sections hold one level only (the
    /// 0x20 section's header names one size and the pixels that follow fill exactly that size, DXT or paletted), so the
    /// client makes the smaller levels itself; retail generates them at load time. Built off the render thread by the
    /// loaders (<see cref="DecodedTexture.EnsureMipChain"/>), never per texture on the render thread: generating mips on
    /// the GPU per texture at first use made the camera lag.
    /// <para>Each level halves the one above it (at least 1 texel per side) with a 2x2 box filter whose colour is weighted
    /// by alpha, so the black RGB under fully transparent texels (cut-out foliage, DXT1 punch-through) does not darken the
    /// edges of what stays visible at range. A 2x2 block that is fully transparent keeps the plain average, and so does a
    /// texture whose alpha is not coverage (only opaque surfaces draw it, #758).</para>
    /// </summary>
    public static class TextureMipChain
    {
        /// <summary>The number of levels below the base a <paramref name="width"/> x <paramref name="height"/> texture has (down to 1x1).</summary>
        public static int LevelsBelowBase(int width, int height)
        {
            int levels = 0;
            int w = Math.Max(1, width), h = Math.Max(1, height);
            while (w > 1 || h > 1)
            {
                w = Math.Max(1, w >> 1);
                h = Math.Max(1, h >> 1);
                levels++;
            }
            return levels;
        }

        /// <summary>The size of level <paramref name="level"/> (0 = the base).</summary>
        public static (int Width, int Height) LevelSize(int width, int height, int level) =>
            (Math.Max(1, Math.Max(1, width) >> level), Math.Max(1, Math.Max(1, height) >> level));

        /// <summary>
        /// The levels below the base (level 1 first, down to 1x1) of a <paramref name="width"/> x <paramref name="height"/>
        /// RGBA texture. Empty for a 1x1 texture or a buffer too short for its size.
        /// </summary>
        /// <param name="alphaTestReference">
        /// When set (0-1), each level's alpha is rescaled so the share of texels at or above this reference matches the
        /// base level's: alpha-tested cut-outs (foliage) keep their coverage at range instead of thinning out as the
        /// averaged alpha drops below the test (#518, the opt-in coverage-preserving mips). Null keeps the plain filter.
        /// </param>
        /// <param name="alphaIsCoverage">
        /// False for a texture only opaque surfaces draw, whose alpha the shader ignores: the colour is a plain average.
        /// Weighted by alpha, the Selbina ship's sea (<c>em_umi01</c>, alpha 0 on 84 % of its texels) turned brighter and
        /// warmer in the small levels, (94, 93, 87) at level 6 against the base's (69, 77, 81), and those texels showed as
        /// warm dashes near the horizon at Mip mapping Full (#758).
        /// </param>
        public static byte[][] Build(ReadOnlySpan<byte> rgba, int width, int height, float? alphaTestReference = null, bool alphaIsCoverage = true)
        {
            if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) return Array.Empty<byte[]>();
            int count = LevelsBelowBase(width, height);
            if (count == 0) return Array.Empty<byte[]>();

            var levels = new byte[count][];
            float baseCoverage = alphaTestReference is { } reference ? Coverage(rgba.Slice(0, width * height * 4), reference) : 0f;
            ReadOnlySpan<byte> source = rgba;
            int sw = width, sh = height;
            for (int level = 0; level < count; level++)
            {
                int dw = Math.Max(1, sw >> 1), dh = Math.Max(1, sh >> 1);
                var dest = new byte[dw * dh * 4];
                Downsample(source, sw, sh, dest, dw, dh, alphaIsCoverage);
                if (alphaTestReference is { } r) PreserveCoverage(dest, r, baseCoverage);
                levels[level] = dest;
                source = dest;
                sw = dw;
                sh = dh;
            }
            return levels;
        }

        /// <summary>The bytes the levels below the base of a texture this size take.</summary>
        public static long BytesBelowBase(int width, int height)
        {
            long bytes = 0;
            int count = LevelsBelowBase(width, height);
            for (int level = 1; level <= count; level++)
            {
                var (w, h) = LevelSize(width, height, level);
                bytes += (long)w * h * 4;
            }
            return bytes;
        }

        private static void Downsample(ReadOnlySpan<byte> src, int sw, int sh, Span<byte> dst, int dw, int dh, bool alphaIsCoverage)
        {
            // An odd or 1-texel side folds onto itself (the last row / column is read twice), which keeps every
            // texel of the level above in the filter without a third tap.
            for (int y = 0; y < dh; y++)
            {
                int y0 = Math.Min(sh - 1, y * 2);
                int y1 = Math.Min(sh - 1, y * 2 + 1);
                for (int x = 0; x < dw; x++)
                {
                    int x0 = Math.Min(sw - 1, x * 2);
                    int x1 = Math.Min(sw - 1, x * 2 + 1);
                    int a = (y0 * sw + x0) * 4, b = (y0 * sw + x1) * 4, c = (y1 * sw + x0) * 4, d = (y1 * sw + x1) * 4;
                    int wa = src[a + 3], wb = src[b + 3], wc = src[c + 3], wd = src[d + 3];
                    int alphaSum = wa + wb + wc + wd;
                    int o = (y * dw + x) * 4;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        int value = alphaIsCoverage && alphaSum > 0
                            ? (src[a + ch] * wa + src[b + ch] * wb + src[c + ch] * wc + src[d + ch] * wd + alphaSum / 2) / alphaSum
                            : (src[a + ch] + src[b + ch] + src[c + ch] + src[d + ch] + 2) >> 2;
                        dst[o + ch] = (byte)value;
                    }
                    dst[o + 3] = (byte)((alphaSum + 2) >> 2);
                }
            }
        }

        /// <summary>The share of texels whose alpha is at or above <paramref name="reference"/> (0-1).</summary>
        internal static float Coverage(ReadOnlySpan<byte> rgba, float reference)
        {
            int texels = rgba.Length / 4;
            if (texels == 0) return 0f;
            int threshold = (int)MathF.Ceiling(Math.Clamp(reference, 0f, 1f) * 255f);
            int covered = 0;
            for (int i = 3; i < rgba.Length; i += 4)
            {
                if (rgba[i] >= threshold) covered++;
            }
            return (float)covered / texels;
        }

        /// <summary>
        /// Scales the level's alpha so its coverage at <paramref name="reference"/> matches <paramref name="target"/>
        /// (Castaño's coverage-preserving mips: a binary search on the scale). Fully opaque or fully clear levels are left alone.
        /// </summary>
        private static void PreserveCoverage(byte[] level, float reference, float target)
        {
            if (target <= 0f || target >= 1f) return;
            float lo = 0f, hi = 4f, best = 1f;
            float bestError = MathF.Abs(ScaledCoverage(level, reference, 1f) - target);
            for (int step = 0; step < 10; step++)
            {
                float mid = (lo + hi) * 0.5f;
                float coverage = ScaledCoverage(level, reference, mid);
                float error = MathF.Abs(coverage - target);
                if (error < bestError)
                {
                    bestError = error;
                    best = mid;
                }
                if (coverage < target) lo = mid;
                else hi = mid;
            }
            if (best == 1f) return;
            for (int i = 3; i < level.Length; i += 4)
            {
                level[i] = (byte)Math.Min(255, (int)MathF.Round(level[i] * best));
            }
        }

        private static float ScaledCoverage(byte[] level, float reference, float scale)
        {
            int texels = level.Length / 4;
            float threshold = Math.Clamp(reference, 0f, 1f) * 255f;
            int covered = 0;
            for (int i = 3; i < level.Length; i += 4)
            {
                if (MathF.Min(255f, MathF.Round(level[i] * scale)) >= threshold) covered++;
            }
            return (float)covered / texels;
        }
    }
}

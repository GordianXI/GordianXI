// tests/Gordian.Core.Tests/Resources/TextureMipChainTests.cs
using System;
using Gordian.Core.Resources.Graphics;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>The CPU mip chain of decoded textures (#743).</summary>
    public class TextureMipChainTests
    {
        private static byte[] Solid(int w, int h, byte r, byte g, byte b, byte a)
        {
            var px = new byte[w * h * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = a; }
            return px;
        }

        [Fact]
        public void Chain_HalvesEachLevel_DownToOneTexel()
        {
            var levels = TextureMipChain.Build(Solid(256, 64, 10, 20, 30, 255), 256, 64);
            Assert.Equal(8, levels.Length); // 128x32 ... 1x1
            Assert.Equal(128 * 32 * 4, levels[0].Length);
            Assert.Equal(2 * 1 * 4, levels[6].Length);
            Assert.Equal(4, levels[7].Length);
            Assert.Equal(new byte[] { 10, 20, 30, 255 }, levels[7]);
            Assert.Equal(TextureMipChain.LevelsBelowBase(256, 64), levels.Length);
        }

        [Fact]
        public void Chain_CostsAThirdOfTheBase()
        {
            long baseBytes = 256L * 256 * 4;
            long below = TextureMipChain.BytesBelowBase(256, 256);
            Assert.InRange(below / (double)baseBytes, 0.33, 0.34);
            Assert.Empty(TextureMipChain.Build(Solid(1, 1, 0, 0, 0, 255), 1, 1));
            Assert.Empty(TextureMipChain.Build(new byte[3], 4, 4)); // too short for its size
        }

        /// <summary>
        /// Colour is weighted by alpha: a cut-out's clear texels (black RGB) do not darken the leaf beside them at range.
        /// </summary>
        [Fact]
        public void ClearTexels_DoNotDarkenTheVisibleColour()
        {
            // 2x2: one green opaque texel, three black clear ones.
            byte[] px = { 0, 200, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            var levels = TextureMipChain.Build(px, 2, 2);
            Assert.Single(levels);
            Assert.Equal(200, levels[0][1]);
            Assert.Equal(64, levels[0][3]);
        }

        /// <summary>Coverage-preserving alpha (#518): the share of texels passing the alpha test holds down the chain.</summary>
        [Fact]
        public void CoveragePreservingAlpha_KeepsTheTestedShare()
        {
            // Leaf-like noise skewed toward clear (alpha = u^2): about 29 % of the base passes a 0.5 test, and the plain
            // average, pulled toward the mean (a third), loses most of it down the chain.
            const int n = 64;
            var px = new byte[n * n * 4];
            uint seed = 12345;
            for (int i = 0; i < px.Length; i += 4)
            {
                seed = seed * 1664525 + 1013904223;
                px[i + 1] = 180;
                float u = (seed >> 8) / 16777216f;
                px[i + 3] = (byte)(u * u * 255f);
            }
            float target = TextureMipChain.Coverage(px, 0.5f);
            var plain = TextureMipChain.Build(px, n, n);
            var kept = TextureMipChain.Build(px, n, n, alphaTestReference: 0.5f);
            for (int level = 0; level < 3; level++)
            {
                float plainError = MathF.Abs(TextureMipChain.Coverage(plain[level], 0.5f) - target);
                float keptError = MathF.Abs(TextureMipChain.Coverage(kept[level], 0.5f) - target);
                Assert.True(keptError < plainError, $"level {level + 1}: kept {keptError:0.000} vs plain {plainError:0.000}");
                Assert.True(keptError < 0.06f, $"level {level + 1}: {keptError:0.000}");
            }
        }

        [Fact]
        public void DecodedTexture_BuildsItsChainOnce_AndReleasesIt()
        {
            var texture = new DecodedTexture("t", 8, 8, Solid(8, 8, 1, 2, 3, 255));
            Assert.False(texture.HasMipChain);
            Assert.Equal(8 * 8 * 4, texture.PixelBytes);
            texture.EnsureMipChain();
            var first = texture.MipLevels;
            Assert.Equal(3, first.Count);
            texture.EnsureMipChain();
            Assert.Same(first, texture.MipLevels);
            Assert.Equal(8 * 8 * 4 + (16 + 4 + 1) * 4, texture.PixelBytes);
            texture.ReleasePixels();
            Assert.Empty(texture.MipLevels);
            Assert.Equal(0, texture.PixelBytes);
        }
    }
}

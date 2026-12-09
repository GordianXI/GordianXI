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

        /// <summary>
        /// A texture only opaque surfaces draw averages its colour plainly: the Selbina ship's sea (em_umi01) has alpha 0 on
        /// most texels, and weighting by it pulled the small levels toward the few others (#758).
        /// </summary>
        [Fact]
        public void OpaqueOnlyTexture_AveragesItsColourPlainly()
        {
            byte[] px = { 0, 200, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            var levels = TextureMipChain.Build(px, 2, 2, alphaIsCoverage: false);
            Assert.Equal(50, levels[0][1]);
            Assert.Equal(64, levels[0][3]);
        }

        [Fact]
        public void ZoneLoader_AveragesPlainlyOnlyTheTexturesNoAlphaUserDraws()
        {
            // 2x2: one bright texel with alpha, three dark clear ones, as em_umi01 is mostly.
            byte[] Pixels() => new byte[] { 200, 200, 200, 128, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            var sea = new DecodedTexture("model   sea", 2, 2, Pixels());
            var shared = new DecodedTexture("model   shared", 2, 2, Pixels());
            var unused = new DecodedTexture("model   unused", 2, 2, Pixels());
            var submeshes = new System.Collections.Generic.List<Gordian.Core.Resources.Models.MeshGroup>
            {
                new() { Name = "sea1_h", TextureName = "model   sea" },
                new() { Name = "wall", TextureName = "model   shared" },
                new() { Name = "_grate", TextureName = "model   shared" } // alpha-tested
            };
            var zone = new Gordian.Core.Resources.Models.ZoneGeometry();
            // A grate placed under a _ name is alpha-tested though its template is not.
            var grate = new DecodedTexture("model   grate", 2, 2, Pixels());
            submeshes.Add(new() { Name = "bars", TextureName = "model   grate" });
            zone.MeshGroups.Add(new() { Name = "_bars", TextureName = "model   grate" });
            // A texture a generator layer draws keeps the weighted filter though a zone mesh draws it opaque.
            var foam = new DecodedTexture("model   foam", 2, 2, Pixels());
            submeshes.Add(new() { Name = "pier", TextureName = "model   foam" });
            zone.EffectLayers.Add(new Gordian.Core.Resources.Graphics.WeatherSkyLayer { TextureName = "model   foam" });
            // A foot effect's layer too (they are kept out of EffectLayers).
            var puff = new DecodedTexture("model   puff", 2, 2, Pixels());
            submeshes.Add(new() { Name = "sand", TextureName = "model   puff" });
            zone.FootEffects = new ZoneFootEffects(
                new ActorEffectSet(new[] { new WeatherSkyLayer { TextureName = "model   puff" } }, Array.Empty<WeatherRoutineVariant>(),
                    new System.Collections.Generic.Dictionary<string, DecodedTexture>()),
                new System.Collections.Generic.Dictionary<int, WeatherSkyLayer>(), new System.Collections.Generic.Dictionary<int, WeatherSkyLayer>());

            Gordian.Core.Resources.ZoneDataLoader.BuildMipChains(new() { sea, shared, unused, grate, foam, puff }, submeshes, zone);

            Assert.Equal(50, sea.MipLevels[0][0]);
            Assert.Equal(200, shared.MipLevels[0][0]);
            Assert.Equal(200, unused.MipLevels[0][0]);
            Assert.Equal(200, grate.MipLevels[0][0]);
            Assert.Equal(200, foam.MipLevels[0][0]);
            Assert.Equal(200, puff.MipLevels[0][0]);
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

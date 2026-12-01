// tests/Gordian.App.Tests/Graphics/TextureSamplingTests.cs
using System;
using System.IO;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>Zone and entity texture sampling (#743): mip levels, anisotropy and the render-scale LOD bias.</summary>
    public class TextureSamplingTests
    {
        [Fact]
        public void Defaults_MipmapsOff_At4xAnisotropic()
        {
            var sampling = TextureSampling.Default;
            Assert.Equal(4, sampling.Anisotropy);
            Assert.Equal(0, sampling.MipLevels); // the maintainer's retail config (0000 = 0)
            Assert.Equal(0, sampling.LodBias);
            var settings = new ViewportSettings();
            Assert.Equal(TextureSampling.DefaultAnisotropy, settings.Anisotropy);
            Assert.Equal(TextureSampling.DefaultMipLevels, settings.MipLevels);
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(3, 4)]
        [InlineData(6, 8)] // a tie takes the higher level
        [InlineData(7, 8)]
        [InlineData(12, 16)]
        [InlineData(99, 16)]
        public void Anisotropy_SnapsToAnOfferedLevel(int asked, int expected) => Assert.Equal(expected, TextureSampling.SnapAnisotropy(asked));

        [Theory]
        [InlineData(-3, 0)]
        [InlineData(0, 0)]
        [InlineData(6, 6)]
        [InlineData(7, TextureSampling.FullMipChain)]
        [InlineData(10, TextureSampling.FullMipChain)]
        public void MipLevels_ClampToTheRetailRangeOrFull(int asked, int expected) => Assert.Equal(expected, TextureSampling.ClampMipLevels(asked));

        /// <summary>The bias follows Simple render scale below 1.0, in whole levels, and never blurs.</summary>
        [Theory]
        [InlineData(2.0f, 0)]
        [InlineData(1.0f, 0)]
        [InlineData(0.75f, 0)]
        [InlineData(0.65f, 0)]
        [InlineData(0.6f, -1)]
        [InlineData(0.5f, -1)]
        public void LodBias_FollowsRenderScaleBelowOne(float scale, int expected) => Assert.Equal(expected, TextureSampling.LodBiasFor(scale));

        [Fact]
        public void Sampler_OffSamplesTheBaseOnly_AndOnUsesTheLevels()
        {
            var off = GpuTextureCache.SamplerFor(new TextureSampling(4, 0, -1));
            Assert.Equal(0u, off.MaximumLod);
            Assert.Equal(0, off.LodBias);
            var on = GpuTextureCache.SamplerFor(new TextureSampling(1, 6, -1));
            Assert.Equal(6u, on.MaximumLod);
            Assert.Equal(-1, on.LodBias);
            Assert.Equal(SamplerFilter.MinLinear_MagLinear_MipLinear, on.Filter);
            Assert.Equal(SamplerFilter.Anisotropic, GpuTextureCache.SamplerFor(new TextureSampling(8, 6, 0)).Filter);
        }

        [Fact]
        public void Settings_RoundTripThroughTheFile()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_sampling_{Guid.NewGuid():N}.json");
            try
            {
                new ViewportSettings { Anisotropy = 16, MipLevels = 2 }.SaveToFile(path);
                var loaded = ViewportSettings.LoadOrDefault(path);
                Assert.Equal(16, loaded.Anisotropy);
                Assert.Equal(2, loaded.MipLevels);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}

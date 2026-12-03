// tests/Gordian.App.Tests/Graphics/RenderScaleTests.cs
using Gordian.App.Graphics;
using Gordian.App.ViewModels;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The render scale's limits, render sizes and Settings readout (#410).</summary>
    public class RenderScaleTests
    {
        [Theory]
        [InlineData(1.0f, 1.0f)]
        [InlineData(0.5f, 0.5f)]
        [InlineData(0.3f, 0.5f)]
        [InlineData(2.4f, 2.0f)]
        [InlineData(0.77f, 0.75f)]
        [InlineData(1.33f, 1.35f)]
        [InlineData(1.024f, 1.0f)]
        [InlineData(float.NaN, 1.0f)]
        public void SnapSimple_ClampsAndRoundsToTheSlidersSteps(float input, float expected) =>
            Assert.Equal(expected, RenderScale.SnapSimple(input));

        [Fact]
        public void TwentySteps_LandExactlyOnOne()
        {
            float scale = 0.5f;
            for (int i = 0; i < 10; i++) scale = RenderScale.SnapSimple(scale + RenderScale.Step);
            Assert.Equal(1.0f, scale);
            Assert.Equal(1.0f, RenderScale.For(RenderScaleMode.Simple, scale));
            Assert.True(RenderScale.RenderSize(2560, 1440, scale, 16384).IsNative);
        }

        [Fact]
        public void Native_AlwaysDrawsAtOne() => Assert.Equal(1.0f, RenderScale.For(RenderScaleMode.Native, 0.5f));

        [Theory]
        [InlineData(2880u, 1800u, 0.5f, 1440u, 900u, 0.5f)]
        [InlineData(2560u, 1440u, 0.75f, 1920u, 1080u, 0.75f)]
        [InlineData(2560u, 1440u, 1.5f, 3840u, 2160u, 1.5f)]
        [InlineData(1920u, 1080u, 2.0f, 3840u, 2160u, 2.0f)]
        // 2.0 of 4K is the 7680 x 4320 ceiling exactly; of a wider window the ceiling limits both axes alike.
        [InlineData(3840u, 2160u, 2.0f, 7680u, 4320u, 2.0f)]
        [InlineData(5120u, 2160u, 2.0f, 7680u, 3240u, 1.5f)]
        // The floor: a 640 x 480 window at 0.5 stays at 320 x 240, and a window smaller than that is not enlarged.
        [InlineData(640u, 480u, 0.5f, 320u, 240u, 0.5f)]
        [InlineData(800u, 480u, 0.5f, 400u, 240u, 0.5f)]
        [InlineData(400u, 300u, 0.5f, 320u, 240u, 0.8f)]
        [InlineData(300u, 200u, 0.5f, 300u, 200u, 1.0f)]
        public void RenderSize_KeepsTheWindowsShape_WithinTheLimits(uint w, uint h, float scale, uint ew, uint eh, float eScale)
        {
            var size = RenderScale.RenderSize(w, h, scale, 16384);
            Assert.Equal(ew, size.Width);
            Assert.Equal(eh, size.Height);
            Assert.Equal(eScale, size.Scale, 3);
        }

        [Fact]
        public void RenderSize_HonoursTheDevicesLargestTexture()
        {
            var size = RenderScale.RenderSize(3840, 2160, 2.0f, 4096);
            Assert.Equal(4096u, size.Width);
            Assert.Equal(2304u, size.Height);
            Assert.Equal(4096f / 3840f, size.Scale, 4);
        }

        [Fact]
        public void Readout_ShowsThePixelMultipleAndTheSizes()
        {
            Assert.Equal("0.50 (0.25x the pixels)", ViewportViewModel.FormatRenderScaleReadout(RenderScaleMode.Simple, 0.5f, default));
            Assert.Equal("1.50 (2.25x the pixels): 2560x1440 window, 3840x2160 scene",
                ViewportViewModel.FormatRenderScaleReadout(RenderScaleMode.Simple, 1.5f, (2560, 1440, default)));
            Assert.Equal("2.00 (4x the pixels): 5120x2160 window, 7680x3240 scene (limited to 1.50)",
                ViewportViewModel.FormatRenderScaleReadout(RenderScaleMode.Simple, 2.0f, (5120, 2160, default)));
            Assert.Equal("1.00 (1x the pixels): 1920x1080 window, 1920x1080 scene",
                ViewportViewModel.FormatRenderScaleReadout(RenderScaleMode.Native, 2.0f, (1920, 1080, default)));
        }

        [Fact]
        public void Settings_RoundTripThroughTheFile()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gordian_scale_{System.Guid.NewGuid():N}.json");
            try
            {
                new ViewportSettings { RenderScaleMode = RenderScaleMode.Simple, SimpleRenderScale = 0.75f }.SaveToFile(path);
                var loaded = ViewportSettings.LoadOrDefault(path);
                Assert.Equal(RenderScaleMode.Simple, loaded.RenderScaleMode);
                Assert.Equal(0.75f, loaded.SimpleRenderScale);

                // A file saved while the upsample filter was a setting (before the 2026-12-01 in-game test) still loads.
                System.IO.File.WriteAllText(path, "{ \"RenderScaleMode\": \"Simple\", \"SimpleRenderScale\": 0.5, \"RenderScaleUpsampleFilter\": \"Bilinear\" }");
                loaded = ViewportSettings.LoadOrDefault(path);
                Assert.Equal(RenderScaleMode.Simple, loaded.RenderScaleMode);
                Assert.Equal(0.5f, loaded.SimpleRenderScale);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }

        [Theory]
        [InlineData(0f, 0f)]
        [InlineData(-1f, 0f)]
        [InlineData(0.02f, 0f)]
        [InlineData(0.03f, 0.05f)]
        [InlineData(0.52f, 0.5f)]
        [InlineData(7f, 1f)]
        [InlineData(float.NaN, 0f)]
        public void SnapSharpness_ClampsAndRoundsToTheSlidersSteps(float input, float expected) =>
            Assert.Equal(expected, SceneScaler.SnapSharpness(input));

        [Fact]
        public void CasPeak_IsOffAtZero_AndCassSharpestAtOne()
        {
            Assert.Equal(0f, SceneScaler.CasPeak(0f));
            Assert.Equal(-0.2f, SceneScaler.CasPeak(1f), 5);
            // CAS's own sharpness 0 (a peak of -1/8) sits at 0.625 of the slider.
            Assert.Equal(-0.125f, SceneScaler.CasPeak(0.625f), 2);
        }

        [Fact]
        public void SharpnessReadout_IsOffOrAPercentage()
        {
            Assert.Equal("Off", Gordian.App.ViewModels.ViewportViewModel.FormatSharpness(0f));
            Assert.Equal("35%", Gordian.App.ViewModels.ViewportViewModel.FormatSharpness(0.35f));
        }

        [Fact]
        public void Sharpness_RoundTripsThroughTheFile_AndAnOlderFileLoadsOff()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"gordian_sharp_{System.Guid.NewGuid():N}.json");
            try
            {
                Assert.Equal(0f, new ViewportSettings().Sharpness);
                new ViewportSettings { Sharpness = 0.4f }.SaveToFile(path);
                Assert.Equal(0.4f, ViewportSettings.LoadOrDefault(path).Sharpness);
                System.IO.File.WriteAllText(path, "{ \"RenderScaleMode\": \"Simple\", \"SimpleRenderScale\": 0.5 }");
                Assert.Equal(0f, ViewportSettings.LoadOrDefault(path).Sharpness);
            }
            finally
            {
                System.IO.File.Delete(path);
            }
        }
    }
}

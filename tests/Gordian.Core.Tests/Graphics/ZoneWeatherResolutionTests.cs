// tests/Gordian.Core.Tests/Graphics/ZoneWeatherResolutionTests.cs
using System.Linq;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Xunit;

namespace Gordian.Core.Tests.Graphics
{
    /// <summary>
    /// #1024: a weather the zone authors no sky for shows the clear set, as retail does.
    /// #1025: a rain directory's own cloud mesh is a sky layer.
    /// </summary>
    public class ZoneWeatherResolutionTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static EnvironmentKeyframe Frame(float shade) =>
            new() { Hour = 12, TerrainSunColor = new Vector4(shade, shade, shade, 1f) };

        private static ZoneEnvironmentData FineAndCloudy()
        {
            var data = new ZoneEnvironmentData();
            data.AddKeyframe("fine", Frame(0.9f));
            data.AddKeyframe("clod", Frame(0.4f));
            return data;
        }

        [Theory]
        [InlineData("rain")]
        [InlineData("squl")]
        [InlineData("thdr")]
        [InlineData("snow")]
        [InlineData("wind")]
        [InlineData(null)]
        public void AWeatherTheZoneLacks_ShowsTheClearSet(string? weather)
        {
            var data = FineAndCloudy();

            Assert.Equal("fine", data.ResolveWeather(weather));
            Assert.Equal(0.9f, data.Interpolate(12f, weather)!.TerrainSunColor.X);
        }

        [Fact]
        public void AnAuthoredWeather_ShowsItsOwnSet()
        {
            var data = FineAndCloudy();
            data.AddKeyframe("rain", Frame(0.5f));

            Assert.Equal("rain", data.ResolveWeather("rain"));
            Assert.Equal(0.5f, data.Interpolate(12f, "rain")!.TerrainSunColor.X);
            Assert.Equal("clod", data.ResolveWeather("clod"));
        }

        [Fact]
        public void SkyLayersMakeAWeatherTheZones_EffectsOnlyTheirOwn()
        {
            var data = FineAndCloudy();
            var layer = new WeatherSkyLayer();
            layer.WeatherIds.Add("squl");
            data.AddWeatherSkyLayer(layer);
            data.AddEffectWeather("wind");

            Assert.Equal("squl", data.ResolveWeather("squl"));
            // No keyframes of its own: the lighting is the clear set's.
            Assert.Equal(0.9f, data.Interpolate(12f, "squl")!.TerrainSunColor.X);
            // Effects alone don't make a sky: wind keeps the clear sky and runs its own effects.
            Assert.Equal("fine", data.ResolveWeather("wind"));
            Assert.Equal("wind", data.ResolveEffectWeather("wind"));
            Assert.Equal("fine", data.ResolveEffectWeather("rain"));
            Assert.Equal("squl", data.ResolveEffectWeather("squl"));
        }

        [Fact]
        public void AZoneWithoutAClearSet_FallsBackToItsFirstOfSunshineCloudsMist()
        {
            var data = new ZoneEnvironmentData();
            data.AddKeyframe("snow", Frame(0.7f));
            data.AddKeyframe("mist", Frame(0.6f));
            data.AddKeyframe("clod", Frame(0.4f));

            Assert.Equal("clod", data.ResolveWeather("rain"));
            Assert.Equal(0.4f, data.Interpolate(12f, "rain")!.TerrainSunColor.X);
        }

        /// <summary>
        /// West Ronfaure (100) authors fine, sunshine, clouds and fog only: its rain day shows the clear sky retail shows.
        /// Pashhow Marshlands (109) authors rain, whose sky is its own `rain_a01` clouds, and no squall.
        /// </summary>
        [Fact]
        public void RetailZones_ResolveTheirAuthoredWeathers()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();

            Assert.True(rm.TryLoadZone(100, out var ronfaure, out _));
            Assert.Equal("fine", ronfaure!.EnvironmentData!.ResolveWeather("rain"));
            Assert.Equal("clod", ronfaure.EnvironmentData.ResolveWeather("clod"));

            Assert.True(rm.TryLoadZone(109, out var pashhow, out _));
            var data = pashhow!.EnvironmentData!;
            Assert.Equal("rain", data.ResolveWeather("rain"));
            Assert.Equal("thdr", data.ResolveWeather("thdr"));
            Assert.Equal("fine", data.ResolveWeather("squl"));
            // Wind has world effects only (its gusts): the clear sky, with the wind's own effects.
            Assert.Equal("fine", data.ResolveWeather("wind"));
            Assert.Equal("wind", data.ResolveEffectWeather("wind"));

            var rainClouds = pashhow.WeatherSkyLayers.Where(l => l.WeatherIds.Contains("rain") && !l.IsCelestial).ToList();
            Assert.Equal(new[] { "cld2", "~4cl" }, rainClouds.Select(l => l.GeneratorId).OrderBy(id => id, System.StringComparer.Ordinal));
            Assert.All(rainClouds, l => Assert.Equal("rain_a01", l.Name));
        }

        /// <summary>
        /// A hot spell's `ka01` is a camera-following heat-haze mesh (render state 0x0010), not a cloud shell (#1025).
        /// </summary>
        [Fact]
        public void HotSpellHaze_IsNotACloudShell()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();

            Assert.True(rm.TryLoadZone(97, out var zone, out _));
            Assert.True(zone!.EnvironmentData!.ParticleGenerators.ContainsKey("dryw/ka01"));
            Assert.DoesNotContain(zone.WeatherSkyLayers, l => l.GeneratorId == "ka01");
        }
    }
}

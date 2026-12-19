// tests/Gordian.App.Tests/Graphics/DrawFullZoneSettingTests.cs
using System;
using System.IO;
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The "Draw full zone (ignore culling tables)" graphics option (#500): off by default for retail parity, saved with
    /// the other viewport options, and copied to the process-wide render settings every viewport window reads.
    /// </summary>
    // Every view model another test builds applies its settings file to the same statics (#1397).
    [Collection(ViewportRenderSettingsCollection.Name)]
    public class DrawFullZoneSettingTests
    {
        [Fact]
        public void Default_IsOff()
        {
            Assert.False(new ViewportSettings().DrawFullZone);
        }

        [Fact]
        public void OlderSettingsFile_WithoutTheOption_LoadsOff()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_fullzone_{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(path, "{ \"MipLevels\": 2 }");
                var loaded = ViewportSettings.LoadOrDefault(path);
                Assert.False(loaded.DrawFullZone);
                Assert.Equal(2, loaded.MipLevels);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void On_RoundTripsThroughTheFile_AndApplies()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_fullzone_{Guid.NewGuid():N}.json");
            bool before = ViewportRenderSettings.DrawFullZone;
            try
            {
                new ViewportSettings { DrawFullZone = true }.SaveToFile(path);
                var loaded = ViewportSettings.LoadOrDefault(path);
                Assert.True(loaded.DrawFullZone);
                ViewportRenderSettings.Apply(loaded);
                Assert.True(ViewportRenderSettings.DrawFullZone);
                ViewportRenderSettings.Apply(new ViewportSettings());
                Assert.False(ViewportRenderSettings.DrawFullZone);
            }
            finally
            {
                ViewportRenderSettings.DrawFullZone = before;
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}

// tests/Gordian.Engine.Tests/Input/CameraZoomSessionTests.cs
using System;
using System.IO;
using Gordian.Core.Network;
using Gordian.Core.Profiles;
using Gordian.Engine.Input;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Input;

/// <summary>
/// The camera zoom is saved per character in <c>ui_settings.json</c> (#680): restored before the first frame, seeded
/// once from the zoom an older build saved on the launching profile, and saved again when it settles.
/// </summary>
public class CameraZoomSessionTests
{
    private static CharacterSession NewSession(string name, CameraZoom? seed) =>
        new(name, 1001, "fixture", new SessionNetworkManager("127.0.0.1", 54230),
            new InputProfileHub(InputProfile.CreateCompact()), seedCameraZoom: seed);

    [Fact]
    public void Settings_SaveAndLoadTheZoom()
    {
        string path = Path.Combine(Path.GetTempPath(), "GordianXI_Zoom_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settings = new StockUiSettings();
            Assert.Null(settings.CameraZoom);
            Assert.True(settings.SetCameraZoom(new CameraZoom { Distance = 12.5f, FirstPerson = false }));
            Assert.False(settings.SetCameraZoom(new CameraZoom { Distance = 12.5f, FirstPerson = false }));
            settings.SaveToFile(path);

            var loaded = StockUiSettings.LoadOrDefault(path);
            Assert.Equal(new CameraZoom { Distance = 12.5f }, loaded.CameraZoom);
            // Not a menu setting: Reset All keeps it.
            loaded.ResetAll();
            Assert.NotNull(loaded.CameraZoom);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CharacterWithoutAZoom_IsSeededFromTheProfile_Once()
    {
        string name = "ZoomSeed_" + Guid.NewGuid().ToString("N");
        string path = CameraConfigSessionTests.SettingsPath(name);
        try
        {
            var seed = new CameraZoom { Distance = 14f };
            using (var session = NewSession(name, seed))
            {
                Assert.Equal(14f, session.Locomotion.CameraDistance, 3);
                Assert.Equal(seed, session.ActionService.UiSettings.CameraZoom);
            }
            Assert.Equal(seed, StockUiSettings.LoadOrDefault(path).CameraZoom);

            // The character's own zoom now wins over the profile's.
            using var again = NewSession(name, new CameraZoom { Distance = 3f });
            Assert.Equal(14f, again.Locomotion.CameraDistance, 3);
        }
        finally
        {
            CameraConfigSessionTests.DeleteSettings(path);
        }
    }

    [Fact]
    public void CharacterWithNoZoomAndNoSeed_StartsAtTheDefault_AndWritesNothing()
    {
        string name = "ZoomNone_" + Guid.NewGuid().ToString("N");
        string path = CameraConfigSessionTests.SettingsPath(name);
        try
        {
            using var session = NewSession(name, null);
            Assert.Equal(PlayerLocomotionController.DefaultCameraDistance, session.Locomotion.CameraDistance, 3);
            for (int i = 0; i < 20; i++) session.Locomotion.Update(TimeSpan.FromMilliseconds(100));
            Assert.Null(session.ActionService.UiSettings.CameraZoom);
            Assert.False(File.Exists(path));
        }
        finally
        {
            CameraConfigSessionTests.DeleteSettings(path);
        }
    }

    [Fact]
    public void SettledZoom_IsSavedForTheCharacter()
    {
        string name = "ZoomSettle_" + Guid.NewGuid().ToString("N");
        string path = CameraConfigSessionTests.SettingsPath(name);
        try
        {
            using var session = NewSession(name, null);
            session.Locomotion.CameraDistance = 20f;
            for (int i = 0; i < 20; i++) session.Locomotion.Update(TimeSpan.FromMilliseconds(100));
            Assert.Equal(new CameraZoom { Distance = 20f }, StockUiSettings.LoadOrDefault(path).CameraZoom);
        }
        finally
        {
            CameraConfigSessionTests.DeleteSettings(path);
        }
    }
}

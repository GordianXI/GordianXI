using System;
using System.IO;
using System.Linq;
using Gordian.App.ViewModels;
using Gordian.Engine.Input;
using Xunit;

namespace Gordian.App.Tests.ViewModels;
public class KeyboardPresetUiTests
{
    [Fact]
    public void AutomaticMigrationAndConfirmedRestore_PreserveOriginalAndNonKeyboard_AndReload()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var legacy = InputProfile.CreateCompact();
        legacy.MouseSensitivityX = 3.25f;
        legacy.Bindings[InputAction.MoveForward] = new() { new InputChord(GordianKey.B) };
        legacy.Bindings[InputAction.ToggleCameraMode] = new();
        legacy.SaveToFile(path);
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            void Execute(string property)
            {
                var p = typeof(ControlsInputViewModel).GetProperty(property);
                Assert.NotNull(p);
                Assert.IsAssignableFrom<System.Windows.Input.ICommand>(p.GetValue(vm)).Execute(null);
            }
            Assert.NotNull(hub.Profile.KeyboardLayout);
            Assert.Equal(legacy.SaveToJson(), hub.Profile.KeyboardLayout.LegacySnapshot);
            Assert.Equal(KeyboardMode.Compact2, hub.Profile.KeyboardLayout.Mode);
            Assert.Contains(new InputChord(GordianKey.B), KeyboardLayout.Resolve(hub.Profile, KeyboardMode.Full).GetChords(InputAction.MoveForward));
            Assert.Empty(KeyboardLayout.Resolve(hub.Profile, KeyboardMode.Full).GetChords(InputAction.ToggleCameraMode));
            vm.LoadFullNumpadPresetCommand.Execute(null);
            var converted = hub.Profile.SaveToJson();
            vm.ResetDefaultsCommand.Execute(null);
            Assert.Equal(converted, hub.Profile.SaveToJson());
            Execute("CancelKeyboardChangeCommand");
            Assert.Equal(converted, hub.Profile.SaveToJson());
            vm.ResetDefaultsCommand.Execute(null);
            Execute("ConfirmKeyboardChangeCommand");
            var loaded = InputProfile.LoadOrCreate(path);
            Assert.Equal(3.25f, loaded.MouseSensitivityX);
            Assert.Equal(legacy.GamepadSettings.CameraSensitivityX, loaded.GamepadSettings.CameraSensitivityX);
            Assert.Contains(new InputChord(GamepadButton.RightShoulder), loaded.GetChords(InputAction.ToggleAutorun));
            Assert.Contains(new InputChord(GordianKey.NumPad8), KeyboardLayout.Resolve(loaded, KeyboardMode.Full).GetChords(InputAction.MoveForward));
            Assert.Contains("legacySnapshot", loaded.SaveToJson());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DashboardAndMenu_ShareModeAcrossCharacterSwitchAndDiskRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            using var a = new Gordian.Engine.Sessions.CharacterSession("KeyboardA_" + Guid.NewGuid().ToString("N"), 1001, "fixture", new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230), hub);
            using var b = new Gordian.Engine.Sessions.CharacterSession("KeyboardB_" + Guid.NewGuid().ToString("N"), 1002, "fixture", new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230), hub);
            vm.SetSession(a);
            vm.LoadCompactPresetCommand.Execute(null);
            Assert.Equal(KeyboardMode.Compact2, hub.Profile.KeyboardLayout!.Mode);
            vm.SetSession(b);
            Assert.Contains("W", vm.Bindings.Single(r => r.Action == InputAction.MoveForward).BoundChords);
            b.ActionService.Menus.SetSetting(Gordian.Engine.Ui.StockUiSettingKey.KeyboardSize, 1);
            Assert.Equal("Compact 1", vm.ActivePresetName);
            var fresh = new InputProfileHub();
            var restarted = new ControlsInputViewModel(path, fresh);
            Assert.Equal(KeyboardMode.Compact1, fresh.Profile.KeyboardLayout!.Mode);
            Assert.Equal("Compact 1", restarted.ActivePresetName);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FreshDashboard_SelectsActualLayersAndShowsEffectiveKeys()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            Assert.NotNull(hub.Profile.KeyboardLayout);
            vm.LoadFullNumpadPresetCommand.Execute(null);
            Assert.Contains("NumPad8", vm.Bindings.Single(b => b.Action == InputAction.MoveForward).BoundChords);
            vm.LoadCompactPresetCommand.Execute(null);
            Assert.Equal(KeyboardMode.Compact2, hub.Profile.KeyboardLayout.Mode);
            Assert.Contains("W", vm.Bindings.Single(b => b.Action == InputAction.MoveForward).BoundChords);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Dashboard_FollowsSharedProfileReplacement()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            var replacement = InputProfile.CreateDefault();
            replacement.KeyboardLayout!.Overrides["MoveForward"] = new() { "B" };
            hub.SetProfile(replacement);
            Assert.Equal("B", vm.Bindings.Single(b => b.Action == InputAction.MoveForward).BoundChords);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LegacyPresetSelection_DoesNotSilentlyOverwriteCustomKeys()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var legacy = InputProfile.CreateCompact();
        legacy.Bindings[InputAction.MoveForward] = new() { new InputChord(GordianKey.B) };
        legacy.SaveToFile(path);
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            var before = hub.Profile.KeyboardLayout!.Overrides["MoveForward"].ToArray();
            vm.LoadFullNumpadPresetCommand.Execute(null);
            Assert.Equal(KeyboardMode.Full, hub.Profile.KeyboardLayout.Mode);
            Assert.Equal(before, hub.Profile.KeyboardLayout.Overrides["MoveForward"]);
            var restarted = new ControlsInputViewModel(path, new InputProfileHub());
            Assert.Equal("B", restarted.Bindings.Single(r => r.Action == InputAction.MoveForward).BoundChords);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LayoutCard_NamesLayoutsAsPlayersSeeThem_ThroughRestoreAndCancel()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var vm = new ControlsInputViewModel(path, new InputProfileHub());
            vm.LoadCompact1PresetCommand.Execute(null);
            Assert.Equal("Compact 1", vm.ActivePresetName);
            Assert.Equal("Keyboard layout set to Compact 1. Keys you changed yourself are kept.", vm.StatusMessage);

            vm.ResetDefaultsCommand.Execute(null);
            Assert.True(vm.KeyboardChangePending);
            Assert.StartsWith("Restore the default Compact 1 keys for every character?", vm.StatusMessage);
            vm.CancelKeyboardChangeCommand.Execute(null);
            Assert.False(vm.KeyboardChangePending);
            Assert.Equal("Cancelled. Nothing was changed.", vm.StatusMessage);

            vm.LoadCompactPresetCommand.Execute(null);
            vm.ResetDefaultsCommand.Execute(null);
            vm.ConfirmKeyboardChangeCommand.Execute(null);
            Assert.False(vm.KeyboardChangePending);
            Assert.Equal("Default Compact 2 keys restored.", vm.StatusMessage);
            Assert.Equal("Compact 2", vm.ActivePresetName);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LayoutCard_LayoutChangedWhileRestoreIsPending_AsksAgainAndRestoresNothing()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            vm.ResetDefaultsCommand.Execute(null);
            // An edit from elsewhere (the in-game key-assignment list) while the question is open.
            hub.Edit(p => p.KeyboardLayout!.Overrides["MoveForward"] = new() { "B" });
            vm.ConfirmKeyboardChangeCommand.Execute(null);
            Assert.False(vm.KeyboardChangePending);
            Assert.Equal("Your settings changed before you confirmed. Choose Restore default keys again.", vm.StatusMessage);
            Assert.Equal(new[] { "B" }, hub.Profile.KeyboardLayout!.Overrides["MoveForward"]);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LayoutCard_RestoreQuestion_KeepsItsTextUnderOtherStatusLines_AndClosesOnALayoutSwitch()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var vm = new ControlsInputViewModel(path, new InputProfileHub());
            vm.ResetDefaultsCommand.Execute(null);
            string question = vm.KeyboardChangeQuestion;
            Assert.StartsWith("Restore the default Full keys for every character?", question);

            vm.SaveProfileCommand.Execute(null);
            Assert.True(vm.KeyboardChangePending);
            Assert.StartsWith("Input profile saved to:", vm.StatusMessage);
            Assert.Equal(question, vm.KeyboardChangeQuestion);

            vm.LoadCompact1PresetCommand.Execute(null);
            Assert.False(vm.KeyboardChangePending);
            Assert.Equal("Keyboard layout set to Compact 1. Keys you changed yourself are kept.", vm.StatusMessage);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LayoutCard_RestoreQuestion_ClosesWhenTheLayoutIsChosenInGame()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            using var session = new Gordian.Engine.Sessions.CharacterSession("KeyboardQ_" + Guid.NewGuid().ToString("N"), 1003, "fixture", new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230), hub);
            vm.ResetDefaultsCommand.Execute(null);
            hub.Edit(p => p.MouseSensitivityX = 2f);
            Assert.True(vm.KeyboardChangePending);
            session.ActionService.Menus.SetSetting(Gordian.Engine.Ui.StockUiSettingKey.KeyboardSize, 2);
            Assert.False(vm.KeyboardChangePending);
            Assert.Equal("Compact 2", vm.ActivePresetName);
            Assert.Equal("Keyboard layout set to Compact 2. Keys you changed yourself are kept.", vm.StatusMessage);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LayoutCard_ProfileFromANewerCatalog_IsShownAsUnknownAndLeftAlone()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var newer = InputProfile.CreateDefault();
        newer.KeyboardLayout!.Revision = 2;
        newer.SaveToFile(path);
        try
        {
            var hub = new InputProfileHub();
            var vm = new ControlsInputViewModel(path, hub);
            Assert.Equal("Unknown (saved by a newer version)", vm.ActivePresetName);
            vm.LoadCompact1PresetCommand.Execute(null);
            Assert.Equal(KeyboardMode.Full, hub.Profile.KeyboardLayout!.Mode);
            Assert.Contains("newer version of GordianXI", vm.StatusMessage);
            vm.ResetDefaultsCommand.Execute(null);
            Assert.False(vm.KeyboardChangePending);
        }
        finally { File.Delete(path); }
    }
}

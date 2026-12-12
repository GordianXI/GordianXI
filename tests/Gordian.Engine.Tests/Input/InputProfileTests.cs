// tests/Gordian.Engine.Tests/Input/InputProfileTests.cs
using System;
using System.IO;
using Gordian.Engine.Input;
using Xunit;

namespace Gordian.Engine.Tests.Input
{
    public sealed class InputProfileTests
    {
        [Fact]
        public void RetailCompactKeys_ReachAProfileSavedWithTheOldDefaults()
        {
            // A compact profile as saved before round 3 of the 2026-11-07 test: A / D turn, Q / E strafe, H resets the
            // camera, F targets, and no V / Y / N / Z / . / , keys.
            var old = InputProfile.CreateCompact();
            foreach (var key in new[] { GordianKey.A, GordianKey.D, GordianKey.Q, GordianKey.E, GordianKey.H, GordianKey.F,
                GordianKey.V, GordianKey.Y, GordianKey.N, GordianKey.Z, GordianKey.OemPeriod, GordianKey.OemComma })
            {
                foreach (var chords in old.Bindings.Values) chords.Remove(new InputChord(key));
            }
            old.Bindings.Remove(InputAction.Heal);
            old.Bindings.Remove(InputAction.CameraPanLeft);
            old.Bindings.Remove(InputAction.CameraPanRight);
            old.Bind(InputAction.TurnLeft, new InputChord(GordianKey.A));
            old.Bind(InputAction.TurnRight, new InputChord(GordianKey.D));
            old.Bind(InputAction.StrafeLeft, new InputChord(GordianKey.Q));
            old.Bind(InputAction.StrafeRight, new InputChord(GordianKey.E));
            old.Bind(InputAction.ResetCamera, new InputChord(GordianKey.H));
            old.Bind(InputAction.TargetNearest, new InputChord(GordianKey.F));
            old.Bind(InputAction.ToggleWalkRun, new InputChord(GordianKey.Y)); // the player's own key stays theirs

            var profile = InputProfile.FromJson(old.SaveToJson());
            // Automatic migration preserves keys. These historical helpers are explicit-only compatibility APIs.
            Assert.Equal(InputAction.StrafeLeft, profile.TryGetAction(new InputChord(GordianKey.Q), out var preserved) ? preserved : InputAction.None);
            profile.EnsureRetailCompactKeys();
            profile.EnsureCompactStickKeys();

            InputAction Action(GordianKey key) => profile.TryGetAction(new InputChord(key), out var a) ? a : InputAction.None;
            Assert.Equal(InputAction.TurnLeft, Action(GordianKey.A));
            Assert.Equal(InputAction.TurnRight, Action(GordianKey.D));
            Assert.Equal(InputAction.CameraPanLeft, Action(GordianKey.Q));
            Assert.Equal(InputAction.CameraPanRight, Action(GordianKey.E));
            Assert.Empty(profile.GetChords(InputAction.StrafeLeft));
            Assert.Equal(InputAction.Heal, Action(GordianKey.H));
            Assert.Equal(InputAction.CycleLogWindow, Action(GordianKey.F));
            Assert.Equal(InputAction.ToggleCameraMode, Action(GordianKey.V));
            Assert.Equal(InputAction.ToggleWalkRun, Action(GordianKey.Y));
            Assert.DoesNotContain(new InputChord(GordianKey.Y), profile.GetChords(InputAction.Confirm));
            Assert.Equal(InputAction.CameraZoomIn, Action(GordianKey.OemPeriod));

            // Once migrated, the player's later changes stay.
            profile.Unbind(InputAction.TurnLeft, new InputChord(GordianKey.A));
            profile.Bind(InputAction.StrafeLeft, new InputChord(GordianKey.A));
            Assert.Equal(InputAction.StrafeLeft, InputProfile.FromJson(profile.SaveToJson()).TryGetAction(new InputChord(GordianKey.A), out var again) ? again : InputAction.None);
        }

        [Fact]
        public void StickKeys_ReachAProfileSavedWithRound3sKeys()
        {
            // Round 3 of the 2026-11-03 test saved A / D on Strafe and Q / E on Turn (its Heal entry marks it as migrated
            // once); round 5 moves them to the left stick's sideways push and the camera pan.
            var saved = InputProfile.CreateCompact();
            saved.Bindings.Remove(InputAction.CameraPanLeft);
            saved.Bindings.Remove(InputAction.CameraPanRight);
            foreach (var key in new[] { GordianKey.A, GordianKey.D, GordianKey.Q, GordianKey.E })
            {
                foreach (var chords in saved.Bindings.Values) chords.Remove(new InputChord(key));
            }
            saved.Bind(InputAction.StrafeLeft, new InputChord(GordianKey.A));
            saved.Bind(InputAction.StrafeRight, new InputChord(GordianKey.D));
            saved.Bind(InputAction.TurnLeft, new InputChord(GordianKey.Q));
            saved.Bind(InputAction.TurnRight, new InputChord(GordianKey.E));

            var profile = InputProfile.FromJson(saved.SaveToJson());
            Assert.Contains(new InputChord(GordianKey.A), profile.GetChords(InputAction.StrafeLeft));
            profile.EnsureCompactStickKeys();

            InputAction Action(GordianKey key) => profile.TryGetAction(new InputChord(key), out var a) ? a : InputAction.None;
            Assert.Equal(InputAction.TurnLeft, Action(GordianKey.A));
            Assert.Equal(InputAction.TurnRight, Action(GordianKey.D));
            Assert.Equal(InputAction.CameraPanLeft, Action(GordianKey.Q));
            Assert.Equal(InputAction.CameraPanRight, Action(GordianKey.E));
            Assert.Equal(new[] { new InputChord(GordianKey.A) }, profile.GetChords(InputAction.TurnLeft));
        }

        [Fact]
        public void CreateCompact_BindsExpectedDefaultActions()
        {
            var profile = InputProfile.CreateCompact();

            Assert.Equal("Compact (WASD)", profile.Name);

            // Movement
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.W), out var actW));
            Assert.Equal(InputAction.MoveForward, actW);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.S), out var actS));
            Assert.Equal(InputAction.MoveBackward, actS);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.A), out var actA));
            Assert.Equal(InputAction.TurnLeft, actA); // retail: A / D the left stick's left / right, Q / E pan the camera (round 5)

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.D), out var actD));
            Assert.Equal(InputAction.TurnRight, actD);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.Q), out var actQ));
            Assert.Equal(InputAction.CameraPanLeft, actQ);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.E), out var actE));
            Assert.Equal(InputAction.CameraPanRight, actE);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.R), out var actR));
            Assert.Equal(InputAction.ToggleAutorun, actR);

            // Camera
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.I), out var actI));
            Assert.Equal(InputAction.CameraPitchUp, actI);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.K), out var actK));
            Assert.Equal(InputAction.CameraPitchDown, actK);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.J), out var actJ));
            Assert.Equal(InputAction.CameraYawLeft, actJ);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.L), out var actL));
            Assert.Equal(InputAction.CameraYawRight, actL);

            // Targeting
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.Tab), out var actTab));
            Assert.Equal(InputAction.TargetNearest, actTab);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.Tab, InputModifiers.Shift), out var actShiftTab));
            Assert.Equal(InputAction.TargetPrevious, actShiftTab);

            // Macros
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.D1, InputModifiers.Control), out var actCtrl1));
            Assert.Equal(InputAction.MacroCtrl1, actCtrl1);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.D2, InputModifiers.Alt), out var actAlt2));
            Assert.Equal(InputAction.MacroAlt2, actAlt2);
        }

        [Fact]
        public void CreateFullNumpad_BindsExpectedDefaultActions()
        {
            var profile = InputProfile.CreateFullNumpad();

            Assert.Equal("Full (Numpad)", profile.Name);

            // Movement on Numpad
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad8), out var act8));
            Assert.Equal(InputAction.MoveForward, act8);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad2), out var act2));
            Assert.Equal(InputAction.MoveBackward, act2);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad4), out var act4));
            Assert.Equal(InputAction.TurnLeft, act4);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad6), out var act6));
            Assert.Equal(InputAction.TurnRight, act6);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad7), out var act7));
            Assert.Equal(InputAction.StrafeLeft, act7);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad9), out var act9));
            Assert.Equal(InputAction.StrafeRight, act9);

            // Confirm on Numpad Enter and Numpad 5
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPadEnter), out var actEnter));
            Assert.Equal(InputAction.Confirm, actEnter);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad5), out var act5));
            Assert.Equal(InputAction.Confirm, act5);

            // Cancel on Numpad 0
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad0), out var act0));
            Assert.Equal(InputAction.Cancel, act0);
        }

        [Fact]
        public void RebindAndUnbind_UpdatesMappingCorrectly()
        {
            var profile = new InputProfile("Custom", "Test Profile");
            var chord = new InputChord(GordianKey.Space, InputModifiers.Control);

            profile.Bind(InputAction.Confirm, chord);
            Assert.True(profile.TryGetAction(chord, out var action));
            Assert.Equal(InputAction.Confirm, action);

            bool unbound = profile.Unbind(InputAction.Confirm, chord);
            Assert.True(unbound);
            Assert.False(profile.TryGetAction(chord, out _));
        }

        [Fact]
        public void JsonSerialization_RoundTripsAccurately()
        {
            var profile = InputProfile.CreateCompact();
            profile.MouseSensitivityY = 2.25f;
            profile.MouseSensitivityX = 1.75f;
            profile.RunSpeed = 60;

            string json = profile.SaveToJson(indented: true);
            var deserialized = InputProfile.FromJson(json);

            Assert.Equal(profile.Name, deserialized.Name);
            Assert.Equal(profile.MouseSensitivityY, deserialized.MouseSensitivityY);
            Assert.Equal(profile.MouseSensitivityX, deserialized.MouseSensitivityX);
            Assert.Equal(profile.RunSpeed, deserialized.RunSpeed);

            Assert.True(deserialized.TryGetAction(new InputChord(GordianKey.W), out var actW));
            Assert.Equal(InputAction.MoveForward, actW);

            Assert.True(deserialized.TryGetAction(new InputChord(GordianKey.D1, InputModifiers.Control), out var actCtrl1));
            Assert.Equal(InputAction.MacroCtrl1, actCtrl1);
        }

        [Fact]
        public void CreateGamepadDefault_IncludesFullCompactKeyboardLayout()
        {
            var profile = InputProfile.CreateGamepadDefault();

            Assert.Equal("Gamepad (Standard)", profile.Name);

            // The gamepad default must never leave keyboard coverage incomplete - it must include
            // every keyboard action from the Compact preset (camera, targeting, etc.), not just a
            // partial movement/menu subset.
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.I), out var actPitchUp));
            Assert.Equal(InputAction.CameraPitchUp, actPitchUp);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.J), out var actYawLeft));
            Assert.Equal(InputAction.CameraYawLeft, actYawLeft);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.PageUp), out var actZoomIn));
            Assert.Equal(InputAction.CameraZoomIn, actZoomIn);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.F1), out var actTargetSelf));
            Assert.Equal(InputAction.TargetSelf, actTargetSelf);

            Assert.True(profile.TryGetAction(new InputChord(GordianKey.F6), out var actParty5));
            Assert.Equal(InputAction.TargetParty5, actParty5);

            // The slash key opens the chat line (it starts the line with the slash); walk/run moved to keypad /.
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.OemSlash), out var actChat));
            Assert.Equal(InputAction.OpenChat, actChat);
            Assert.Contains(new InputChord(GordianKey.NumPadDivide), profile.GetChords(InputAction.ToggleWalkRun));

            // Gamepad buttons are still bound as usual.
            Assert.True(profile.TryGetAction(new InputChord(GamepadButton.A), out var actConfirm));
            Assert.Equal(InputAction.Confirm, actConfirm);
        }

        [Fact]
        public void ReplaceKeyboardBindings_PreservesExistingGamepadBindingsAndSettings()
        {
            var profile = InputProfile.CreateCompact();

            // Simulate a user who customized their gamepad button mapping.
            profile.ClearAction(InputAction.Confirm);
            profile.Bind(InputAction.Confirm, new InputChord(GamepadButton.X));
            profile.GamepadSettings.LeftStickDeadzone = 0.33f;

            profile.ReplaceKeyboardBindings(InputProfile.CreateFullNumpad());

            // Keyboard layout switched to Full (Numpad)...
            Assert.Equal("Full (Numpad)", profile.Name);
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.NumPad8), out var actForward));
            Assert.Equal(InputAction.MoveForward, actForward);

            // ...but the custom gamepad button binding and gamepad settings survived untouched.
            Assert.True(profile.TryGetAction(new InputChord(GamepadButton.X), out var actConfirm));
            Assert.Equal(InputAction.Confirm, actConfirm);
            Assert.Equal(0.33f, profile.GamepadSettings.LeftStickDeadzone);
        }

        [Fact]
        public void ApplyGamepadDefaults_LeavesKeyboardBindingsUntouched()
        {
            var profile = InputProfile.CreateFullNumpad();

            // Simulate a user who rebound a keyboard key away from the preset default.
            profile.ClearAction(InputAction.MoveForward);
            profile.Bind(InputAction.MoveForward, new InputChord(GordianKey.Up));

            profile.ApplyGamepadDefaults();

            // Keyboard rebind survives...
            Assert.True(profile.TryGetAction(new InputChord(GordianKey.Up), out var actForward));
            Assert.Equal(InputAction.MoveForward, actForward);
            Assert.Equal("Full (Numpad)", profile.Name);

            // ...and gamepad buttons are reset to the standard defaults.
            Assert.True(profile.TryGetAction(new InputChord(GamepadButton.A), out var actConfirm));
            Assert.Equal(InputAction.Confirm, actConfirm);
        }

        [Fact]
        public void InputChord_StringParsingAndFormatting_Succeeds()
        {
            var chord1 = new InputChord(GordianKey.W, InputModifiers.Control);
            Assert.Equal("Ctrl+W", chord1.ToString());

            var chord2 = new InputChord(GordianKey.Tab, InputModifiers.Shift | InputModifiers.Control);
            Assert.Equal("Ctrl+Shift+Tab", chord2.ToString());

            var chord3 = new InputChord(MouseButton.Right, InputModifiers.Alt);
            Assert.Equal("Alt+MouseRight", chord3.ToString());

            Assert.True(InputChord.TryParse("Ctrl+W", out var parsed1));
            Assert.Equal(chord1, parsed1);

            Assert.True(InputChord.TryParse("Ctrl+Shift+Tab", out var parsed2));
            Assert.Equal(chord2, parsed2);

            Assert.True(InputChord.TryParse("Alt+MouseRight", out var parsed3));
            Assert.Equal(chord3, parsed3);

            Assert.False(InputChord.TryParse("InvalidKey_xyz", out _));
        }

        /// <summary>
        /// #358: the gamepad and camera settings survive a restart, even when the file was written by another build that
        /// knows actions or chords this one does not (a newer branch's action names). Such a file used to fail to load,
        /// and the load then saved the default profile over it, losing every setting.
        /// </summary>
        [Fact]
        public void LoadOrCreate_KeepsSettings_WhenTheFileHasUnknownActionsOrChords()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_profile_{Guid.NewGuid():N}.json");
            try
            {
                var profile = InputProfile.CreateCompact();
                profile.GamepadSettings.CameraSensitivityX = 2.5f;
                profile.GamepadSettings.RumbleEnabled = false;
                profile.GamepadSettings.SeparateFirstPersonCamera = true;
                profile.GamepadSettings.FirstPersonCameraSensitivityY = 1.5f;
                profile.MouseSensitivityY = 2.25f;
                profile.SaveToFile(path);

                // Another build's names: an action and a chord this build does not know.
                string json = File.ReadAllText(path).Replace("\"bindings\": {", "\"bindings\": {\n    \"SomeFutureAction\": [ \"Pad:FutureButton\" ],");
                json = json.Replace("\"MoveForward\": [", "\"MoveForward\": [\n      \"NotAKey\",");
                File.WriteAllText(path, json);

                var loaded = InputProfile.LoadOrCreate(path);
                Assert.Equal(2.5f, loaded.GamepadSettings.CameraSensitivityX);
                Assert.False(loaded.GamepadSettings.RumbleEnabled);
                Assert.True(loaded.GamepadSettings.SeparateFirstPersonCamera);
                Assert.Equal(1.5f, loaded.GamepadSettings.FirstPersonCameraSensitivityY);
                Assert.Equal(2.25f, loaded.MouseSensitivityY);
                Assert.Equal(new[] { new InputChord(GordianKey.W) }, loaded.GetChords(InputAction.MoveForward));

                // What this build cannot read is written back unchanged, for the build that can.
                loaded.SaveToFile(path);
                string saved = File.ReadAllText(path);
                Assert.Contains("SomeFutureAction", saved);
                Assert.Contains("Pad:FutureButton", saved);
                Assert.Contains("NotAKey", saved);
                Assert.Equal(new[] { new InputChord(GordianKey.W) }, InputProfile.LoadOrCreate(path).GetChords(InputAction.MoveForward));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        /// <summary>An unreadable file is set aside (".bad") rather than overwritten with the defaults, and the save is atomic.</summary>
        [Fact]
        public void LoadOrCreate_SetsAnUnreadableFileAside_InsteadOfOverwritingIt()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_profile_{Guid.NewGuid():N}.json");
            string bad = path + ".bad";
            try
            {
                File.WriteAllText(path, "{ \"gamepadSettings\": { \"rumbleEnabled\": fa");
                var loaded = InputProfile.LoadOrCreate(path);
                Assert.True(loaded.GamepadSettings.RumbleEnabled);
                Assert.True(File.Exists(bad));
                Assert.StartsWith("{ \"gamepadSettings\"", File.ReadAllText(bad));

                loaded.GamepadSettings.RumbleEnabled = false;
                loaded.SaveToFile(path);
                Assert.False(InputProfile.LoadOrCreate(path).GamepadSettings.RumbleEnabled);
                Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*.tmp"));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(bad)) File.Delete(bad);
            }
        }

    }
}

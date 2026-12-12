// tests/Gordian.Engine.Tests/Input/InputStateTests.cs
using System;
using Gordian.Engine.Input;
using Xunit;

namespace Gordian.Engine.Tests.Input
{
    public sealed class InputStateTests
    {
        [Fact]
        public void KeyDownAndUp_TracksHeldState()
        {
            var state = new InputState();
            Assert.False(state.IsKeyHeld(GordianKey.W));

            state.SetKeyDown(GordianKey.W);
            Assert.True(state.IsKeyHeld(GordianKey.W));

            state.SetKeyUp(GordianKey.W);
            Assert.False(state.IsKeyHeld(GordianKey.W));
        }

        [Fact]
        public void FrameUpdate_ResolvesActiveAndTriggeredActions()
        {
            var state = new InputState();
            var profile = InputProfile.CreateCompact();

            // Press W (MoveForward)
            state.SetKeyDown(GordianKey.W);

            // Frame 1: Action should be both held and triggered
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.IsActionHeld(InputAction.MoveForward));
            Assert.True(state.WasActionTriggered(InputAction.MoveForward));
            Assert.False(state.WasActionReleased(InputAction.MoveForward));

            // Frame 2: Still held, but no longer triggered
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.IsActionHeld(InputAction.MoveForward));
            Assert.False(state.WasActionTriggered(InputAction.MoveForward));
            Assert.False(state.WasActionReleased(InputAction.MoveForward));

            // Release W
            state.SetKeyUp(GordianKey.W);

            // Frame 3: No longer held, now released
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.False(state.IsActionHeld(InputAction.MoveForward));
            Assert.False(state.WasActionTriggered(InputAction.MoveForward));
            Assert.True(state.WasActionReleased(InputAction.MoveForward));
        }

        [Fact]
        public void ModifierChord_DistinguishesBetweenPlainAndModifiedActions()
        {
            var state = new InputState();
            var profile = InputProfile.CreateCompact();

            // Tab = TargetNearest, Shift+Tab = TargetPrevious
            state.SetKeyDown(GordianKey.Tab);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.IsActionHeld(InputAction.TargetNearest));
            Assert.False(state.IsActionHeld(InputAction.TargetPrevious));

            state.SetKeyUp(GordianKey.Tab);
            state.SetKeyDown(GordianKey.LeftShift);
            state.SetKeyDown(GordianKey.Tab);
            state.Update(profile, TimeSpan.FromMilliseconds(16));

            Assert.True(state.IsActionHeld(InputAction.TargetPrevious));
        }

        [Fact]
        public void AutorunToggle_TogglesOnTriggerAndCancelsOnMoveBackward()
        {
            var state = new InputState();
            var profile = InputProfile.CreateCompact();

            Assert.False(state.AutorunActive);

            // Trigger ToggleAutorun (R)
            state.SetKeyDown(GordianKey.R);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.AutorunActive);

            // Release R
            state.SetKeyUp(GordianKey.R);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.AutorunActive); // stays on!

            // Press MoveBackward (S)
            state.SetKeyDown(GordianKey.S);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.False(state.AutorunActive); // automatically cancelled!
        }

        [Fact]
        public void WalkRunToggle_TogglesWalkingMode()
        {
            var state = new InputState();
            var profile = InputProfile.CreateCompact();

            Assert.False(state.IsWalking);

            // Trigger ToggleWalkRun (keypad /; the main slash key opens the chat line)
            state.SetKeyDown(GordianKey.NumPadDivide);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.IsWalking);

            state.SetKeyUp(GordianKey.NumPadDivide);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.True(state.IsWalking);

            // Toggle again
            state.SetKeyDown(GordianKey.NumPadDivide);
            state.Update(profile, TimeSpan.FromMilliseconds(16));
            Assert.False(state.IsWalking);
        }

        [Fact]
        public void MouseDeltas_AccumulateAndResetOnConsume()
        {
            var state = new InputState();

            state.AddMouseDelta(15.5f, -8.0f);
            state.AddMouseWheel(1.0f);

            Assert.Equal(15.5f, state.MouseDeltaX);
            Assert.Equal(-8.0f, state.MouseDeltaY);
            Assert.Equal(1.0f, state.MouseWheelDelta);

            state.ConsumeMouseDeltas(out float dx, out float dy, out float wheel);

            Assert.Equal(15.5f, dx);
            Assert.Equal(-8.0f, dy);
            Assert.Equal(1.0f, wheel);

            Assert.Equal(0.0f, state.MouseDeltaX);
            Assert.Equal(0.0f, state.MouseDeltaY);
            Assert.Equal(0.0f, state.MouseWheelDelta);
        }

        /// <summary>
        /// #1029, #1030: with the Map window open the keypad's movement keys stay movement (the map pans, a marker being placed
        /// moves) while the arrows keep moving the menu cursor; without the map the keypad is the menu's, as before.
        /// </summary>
        [Fact]
        public void MapContext_KeepsTheKeypadsMovement_AndTheArrowsMenuMoves()
        {
            var profile = InputProfile.CreateFullNumpad();
            var dt = TimeSpan.FromMilliseconds(16);
            var state = new InputState { MenuContext = true };
            state.SetKeyDown(GordianKey.NumPad6);
            state.Update(profile, dt);
            Assert.True(state.IsActionHeldRaw(InputAction.MenuRight));
            Assert.False(state.IsActionHeldRaw(InputAction.TurnRight));

            state.SetKeyUp(GordianKey.NumPad6);
            state.Update(profile, dt);
            state.MapContext = true;
            state.SetKeyDown(GordianKey.NumPad6);
            state.SetKeyDown(GordianKey.Up);
            state.Update(profile, dt);
            Assert.True(state.IsActionHeldRaw(InputAction.TurnRight));
            Assert.False(state.WasActionTriggered(InputAction.MenuRight));
            Assert.True(state.WasActionTriggered(InputAction.MenuUp));
        }

        /// <summary>
        /// #1029: a keypad key still held as the map closes does not turn into a fresh menu move on the main menu under it; it
        /// waits for its release.
        /// </summary>
        [Fact]
        public void MapContext_Ending_BlocksTheKeysHeldAsMovement()
        {
            var profile = InputProfile.CreateFullNumpad();
            var dt = TimeSpan.FromMilliseconds(16);
            var state = new InputState { MenuContext = true, MapContext = true };
            state.SetKeyDown(GordianKey.NumPad8);
            state.Update(profile, dt);
            Assert.True(state.IsActionHeldRaw(InputAction.MoveForward));

            state.MapContext = false;
            state.Update(profile, dt);
            Assert.False(state.WasActionTriggered(InputAction.MenuUp));
            Assert.False(state.IsActionHeldRaw(InputAction.MenuUp));

            state.SetKeyUp(GordianKey.NumPad8);
            state.Update(profile, dt);
            state.SetKeyDown(GordianKey.NumPad8);
            state.Update(profile, dt);
            Assert.True(state.WasActionTriggered(InputAction.MenuUp));
        }

        /// <summary>#1029: a key that is movement in the menu context too (W in the compact layout) keeps walking after the map closes.</summary>
        [Fact]
        public void MapContext_Ending_LeavesKeysThatStayMovement()
        {
            var profile = InputProfile.CreateCompact();
            var dt = TimeSpan.FromMilliseconds(16);
            var state = new InputState { MenuContext = true, MapContext = true };
            state.SetKeyDown(GordianKey.W);
            state.Update(profile, dt);
            state.MapContext = false;
            state.Update(profile, dt);
            Assert.True(state.IsActionHeldRaw(InputAction.MoveForward));
            Assert.False(state.IsKeyBlockedUntilRelease(GordianKey.W));
        }
    }
}

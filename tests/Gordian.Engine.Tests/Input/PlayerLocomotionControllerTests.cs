// tests/Gordian.Engine.Tests/Input/PlayerLocomotionControllerTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Engine.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Input
{
    public sealed class PlayerLocomotionControllerTests
    {
        /// <summary>
        /// A survival guide's teleport sends status 3 at 100% HP (round 2 of the 2026-11-03 test): the tick must not copy it to
        /// the entity, or the death motion starts. A real death's status reaches the entity.
        /// </summary>
        [Theory]
        [InlineData(100, 0)]
        [InlineData(0, 3)]
        public void StatusThree_ReachesTheEntityOnlyWithoutHp(byte hpp, byte expected)
        {
            var (controller, _, _, player, localEnt) = CreateTestHarness();
            byte[] payload = new byte[0x60];
            payload[38] = hpp;
            payload[44] = LocalPlayerState.StatusDead;
            player.UpdateFromCharStatus(new Gordian.Core.Network.Packets.S2C_0x037_CharStatus(payload));
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(expected, localEnt.AnimationState);
        }

        private (PlayerLocomotionController controller, InputState input, WorldState world, LocalPlayerState player, PlayerEntity localEnt) CreateTestHarness()
        {
            var world = new WorldState();
            var player = new LocalPlayerState { ServerId = 0x12345678 };
            var localEnt = new PlayerEntity(player.ServerId, 1)
            {
                Name = "TestPlayer",
                Position = Vector3.Zero,
                Direction = 0, // Facing East (+X)
                Speed = 0,
                IsSpawned = true
            };
            world.UpsertEntity(localEnt);

            var profile = InputProfile.CreateCompact();
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, profile, world, player);

            return (controller, input, world, player, localEnt);
        }

        /// <summary>
        /// Zone-in (#588): the camera goes behind the S2C 0x00A heading (wire 64 = south), so holding forward walks the way
        /// the player faces, away from the zone line, instead of along the previous zone's camera angle.
        /// </summary>
        [Fact]
        public void ZoneIn_PutsTheCameraBehindTheArrivalHeading_SoForwardWalksAwayFromTheLine()
        {
            var (controller, input, world, _, localEnt) = CreateTestHarness();
            controller.Update(TimeSpan.FromMilliseconds(16));
            float previousYaw = controller.CameraYaw;

            localEnt.Direction = 64; // the 0x00A heading: south
            world.NotifyZoneEntered(231);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(90.0f, controller.CameraYaw, 2);
            Assert.NotEqual(previousYaw, controller.CameraYaw);
            Assert.Equal(1, controller.ArrivalFacingCount);

            // The screen goes black and is revealed: the zone-in hold ends.
            controller.InputBlocked = true;
            controller.Update(TimeSpan.FromMilliseconds(16));
            controller.InputBlocked = false;
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(controller.ArrivalHeld);
            Assert.Equal(2, controller.ArrivalFacingCount); // the reveal turns the camera behind it again

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.True(localEnt.Position.Z < -2.0f, $"walked to {localEnt.Position}");
            Assert.True(MathF.Abs(localEnt.Position.X) < 0.1f, $"walked to {localEnt.Position}");
            Assert.Equal(64, localEnt.Direction);
            Assert.Equal(2, controller.ArrivalFacingCount);
        }

        /// <summary>
        /// #588 round 2 (the maintainer's logs of 2026-11-21): the S2C 0x00A came while the fade was still going, before
        /// <see cref="PlayerLocomotionController.InputBlocked"/>, and a held key turned the player at the arrival point
        /// (Valkurm Dunes to Selbina: 0x00A heading 63, turned to 1 within 0.13 s). From the zone-in until the reveal no
        /// input moves or turns the player.
        /// </summary>
        [Fact]
        public void ZoneIn_HeldKeys_DoNotTurnThePlayer_UntilTheReveal()
        {
            var (controller, input, world, _, localEnt) = CreateTestHarness();
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(GordianKey.D); // held through the zone line

            localEnt.Direction = 63;
            world.NotifyZoneEntered(248);
            for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromMilliseconds(16)); // fading, not yet black
            Assert.True(controller.ArrivalHeld);
            Assert.Equal(63, localEnt.Direction);
            Assert.Equal(Vector3.Zero, localEnt.Position);

            controller.InputBlocked = true; // fully black
            for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(63, localEnt.Direction);

            controller.InputBlocked = false; // revealed: facing 63 with the camera behind it, then the key acts again
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(controller.ArrivalHeld);
            // Behind it, give or take the one frame of swing the held key starts at once (#1085).
            Assert.Equal(63 * 360.0f / 256.0f, controller.CameraYaw, 1.5f);
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.NotEqual(Vector3.Zero, localEnt.Position);
        }

        /// <summary>With no loading screen gating the session (headless), the zone-in hold lets go after a few seconds.</summary>
        [Fact]
        public void ZoneIn_WithNoLoadingScreen_TheHoldEndsByItself()
        {
            var (controller, _, world, _, _) = CreateTestHarness();
            controller.Update(TimeSpan.FromMilliseconds(16));
            world.NotifyZoneEntered(248);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(controller.ArrivalHeld);
            controller.Update(TimeSpan.FromSeconds(PlayerLocomotionController.ArrivalUngatedHoldSeconds));
            Assert.False(controller.ArrivalHeld);
        }

        /// <summary>The server's FreezeFlag (S2C 0x037 flags1 bit 13) holds the player, and lets go when it clears (#511).</summary>
        [Fact]
        public void ServerFreezeFlag_HoldsThePlayer()
        {
            var (controller, input, _, player, localEnt) = CreateTestHarness();
            byte[] payload = new byte[0x60];
            payload[38] = 100;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(40), (1u << 13) | 50u);
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(payload));
            Assert.True(player.IsServerFrozen);

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(Vector3.Zero, localEnt.Position);
            Assert.Equal(0, localEnt.Speed);

            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(40), 50u);
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(payload));
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.True(localEnt.Position.X > 2f);
        }

        /// <summary>A S2C 0x037 status with the given speed (flags1 bits 0-11), flags2 and status effect ids in its buff list.</summary>
        private static byte[] CharStatus(ushort speed, uint flags2 = 0, params byte[] buffs)
        {
            byte[] payload = new byte[0x60];
            for (int i = 0; i < 32; i++) payload[i] = i < buffs.Length ? buffs[i] : (byte)0xFF;
            payload[38] = 100;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(40), speed);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(48), flags2);
            return payload;
        }

        /// <summary>
        /// Stun, sleep, petrification and terror (from the 0x037 buff list) hold the player's movement and turning, and let go
        /// when the effect wears off (#540). The server enforces none of them.
        /// </summary>
        [Theory]
        [InlineData(StatusEffectHolds.Stun)]
        [InlineData(StatusEffectHolds.Sleep)]
        [InlineData(StatusEffectHolds.SleepII)]
        [InlineData(StatusEffectHolds.Lullaby)]
        [InlineData(StatusEffectHolds.Petrification)]
        [InlineData(StatusEffectHolds.Terror)]
        public void CrowdControl_HoldsMovementAndTurning(ushort effect)
        {
            var (controller, input, _, player, localEnt) = CreateTestHarness();
            controller.CameraYaw = 0.0f;
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(50, 0, (byte)effect)));
            Assert.Equal(PlayerMovementHold.Immobile, player.MovementHold);

            input.SetKeyDown(GordianKey.D);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(Vector3.Zero, localEnt.Position);
            Assert.Equal(0, localEnt.Direction);
            Assert.Equal(0, localEnt.Speed);

            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(50)));
            Assert.Equal(PlayerMovementHold.None, player.MovementHold);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(64, localEnt.Direction);
            Assert.True(localEnt.Position.Z < -2f);
        }

        /// <summary>
        /// A dead character cannot move or turn (#578 round 4): retail logged in dead sends status 2 with 0% HP in S2C 0x00A and
        /// no freeze or speed of 0, and the player walked around in the death pose. It moves again once alive.
        /// </summary>
        [Theory]
        [InlineData(LocalPlayerState.StatusDeadUnengaged)]
        [InlineData(LocalPlayerState.StatusDead)]
        public void Dead_HoldsMovementAndTurning(byte status)
        {
            var (controller, input, _, player, localEnt) = CreateTestHarness();
            controller.CameraYaw = 0.0f;
            player.ApplyLoginStatus(new LoginStatus(status, 0, 0));
            Assert.Equal(PlayerMovementHold.Immobile, player.MovementHold);

            input.SetKeyDown(GordianKey.D);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(Vector3.Zero, localEnt.Position);
            Assert.Equal(0, localEnt.Direction);

            player.ApplyLoginStatus(new LoginStatus(0, 100, 0));
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(64, localEnt.Direction);
        }

        /// <summary>
        /// Terror's 0x037 MotStopFlag (flags2 bit 19) holds the player even before the buff list shows it (#540), and a status
        /// icon from S2C 0x063 holds it as the 0x037 buff list does.
        /// </summary>
        [Fact]
        public void MotStopFlag_AndStatusIcons_HoldThePlayer()
        {
            var (controller, input, _, player, localEnt) = CreateTestHarness();
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(50, 1u << 19)));
            Assert.True(player.IsMotionStopped);
            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(Vector3.Zero, localEnt.Position);

            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(50)));
            byte[] misc = new byte[4 + 32 * 6];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(misc.AsSpan(0), 0x09);
            for (int i = 0; i < 32; i++) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(misc.AsSpan(4 + 2 * i), 0xFF);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(misc.AsSpan(4), StatusEffectHolds.Stun);
            var icons = new S2C_0x063_MiscData(misc);
            Assert.Equal(StatusEffectHolds.Stun, icons.GetStatusIcon(0));
            player.UpdateStatusIcons(icons);
            Assert.Equal(PlayerMovementHold.Immobile, player.MovementHold);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(Vector3.Zero, localEnt.Position);
        }

        /// <summary>
        /// The player's own chocobo dig freezes it on the job-ability path (#540 round 3): <c>chor</c> carries no op 0x2E, so
        /// <c>MountTransitions.PlayDig</c> holds a 168-tick control lock itself, under a source no option lifts (round 4). The
        /// player cannot move or turn until the dig has played, and rider and chocobo keep the dig while the player is still
        /// moving when it starts, so neither is cut short (round 4: the chocobo gave way to its run).
        /// </summary>
        [Fact]
        public void ChocoboDig_FreezesThePlayerAndPlaysInFull()
        {
            var (controller, input, _, _, localEnt) = CreateTestHarness();
            controller.CameraYaw = 0.0f;
            localEnt.Mount = MountAppearance.FromWire(MountAppearance.StatusChocobo, 0, 1);
            var model = new Gordian.Core.Resources.Models.EntityModel { Name = "Test" };
            foreach (var name in new[] { "idl", "wlk", "run", "chh" })
            {
                model.Animations[name] = new Gordian.Core.Resources.Models.AnimationClip { Name = name, KeyFrameDuration = 1f, NumFrames = 31 };
            }
            model.RawMotionRoutines["chor"] = Gordian.Core.Resources.Graphics.MotionRoutineDecoder.Decode(Gordian.Tests.Shared.MotionRoutineBuilder.Routine(168,
                Gordian.Tests.Shared.MotionRoutineBuilder.PlayClip("chh?", 0, 168, 4, 4, 1)), "chor")!;
            model.RebuildMotionRoutines();
            // The rider's clock stands still at start, so the lock starts there however long a loaded machine takes to reach
            // the Advance that starts the dig, and the controller's Update reads the same moment (#1264).
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            localEnt.Animation.Clock = () => start;
            var running = Gordian.Core.Animation.AnimationCategory.Run;
            localEnt.Animation.Advance(0f, running, 0, model);
            localEnt.MountAnimation.Advance(0f, running, 0, model);

            Gordian.Engine.Animation.MountTransitions.PlayDig(localEnt);
            for (int i = 0; i < 2; i++)
            {
                localEnt.Animation.Advance(1f / 60f, running, 0, model);
                localEnt.MountAnimation.Advance(1f / 60f, running, 0, model);
            }
            Assert.Equal("chor", localEnt.Animation.ActiveRoutine?.Name);             // still moving: the rider's dig is not cut
            Assert.Equal("chor", localEnt.MountAnimation.ActiveRoutine?.Name);        // nor the chocobo's

            long freq = System.Diagnostics.Stopwatch.Frequency;
            Assert.True(controller.IsActionFrozen(localEnt, start + freq * 2));       // 2 s into the 2.8 s dig
            Assert.False(controller.IsActionFrozen(localEnt, start + freq * 3));      // the dig is over
            var source = localEnt.Animation.ControlLocksAt(start + freq * 2);
            Assert.Equal(Gordian.Core.Animation.ActionFreezeSource.Held, source);
            var everything = new Gordian.Core.Animation.ActionFreezeSettings { IgnoreRequested = (Gordian.Core.Animation.ActionFreezeSource)0xFF };
            Assert.Equal(Gordian.Core.Animation.ActionFreezeSource.None, source & everything.GetIgnored(null)); // /actionfreeze off does not lift it

            byte heading = localEnt.Direction;
            input.SetKeyDown(GordianKey.D);
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(heading, localEnt.Direction);                                  // no turning either
            Assert.Equal(Vector3.Zero, localEnt.Position);
            Assert.Equal(0, localEnt.Speed);
        }

        /// <summary>
        /// Bind (a 0x037 speed of 0, LandSandBoat's <c>bind.lua</c>) holds the player's movement but lets it turn in place; the
        /// speed it had comes back when the bind wears off (#540). A speed override does not lift it.
        /// </summary>
        [Fact]
        public void Bind_RootsThePlayerButLetsItTurn()
        {
            var (controller, input, _, player, localEnt) = CreateTestHarness();
            controller.CameraYaw = 0.0f;
            controller.SpeedOverride = 120;
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(60)));
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(0)));
            Assert.True(player.IsSpeedHeld);
            Assert.Equal(PlayerMovementHold.Rooted, player.MovementHold);
            Assert.Equal(60, player.Speed);

            input.SetKeyDown(GordianKey.D);
            controller.Update(TimeSpan.FromSeconds(1.0));
            Assert.Equal(64, localEnt.Direction);
            Assert.Equal(Vector3.Zero, localEnt.Position);
            Assert.Equal(0, localEnt.Speed);
            Assert.Equal(0f, controller.CameraYaw); // turning on the spot doesn't drag the view round (#1085)

            controller.SpeedOverride = null;
            player.UpdateFromCharStatus(new S2C_0x037_CharStatus(CharStatus(60)));
            Assert.Equal(PlayerMovementHold.None, player.MovementHold);
            controller.Update(TimeSpan.FromSeconds(1.0));
            Assert.Equal(6f, new Vector2(localEnt.Position.X, localEnt.Position.Z).Length(), 0.01f);
        }

        /// <summary>
        /// A control lock (routine op 0x2E) of a routine the player is playing holds it until the lock ends (#511); a player
        /// controller with no action service ignores nothing.
        /// </summary>
        [Fact]
        public void ActionControlLock_HoldsThePlayerUntilItEnds()
        {
            var (controller, input, _, _, localEnt) = CreateTestHarness();
            var model = new Gordian.Core.Resources.Models.EntityModel { Name = "Test" };
            foreach (var name in new[] { "idl", "btl", "wlk", "run", "cm0" })
            {
                model.Animations[name] = new Gordian.Core.Resources.Models.AnimationClip { Name = name, KeyFrameDuration = 1f, NumFrames = 31 };
            }
            model.RawMotionRoutines["cmd0"] = Gordian.Core.Resources.Graphics.MotionRoutineDecoder.Decode(Gordian.Tests.Shared.MotionRoutineBuilder.Routine(60,
                Gordian.Tests.Shared.MotionRoutineBuilder.Command(0x2E, 2, 0, 30),
                Gordian.Tests.Shared.MotionRoutineBuilder.PlayClip("cm0?", 0, 60, 4, 4, 1)), "cmd0")!;
            model.RebuildMotionRoutines();
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            localEnt.Animation.Clock = () => start; // the lock starts at start, whatever the machine's load (#1264)
            localEnt.Animation.Advance(0f, Gordian.Core.Animation.AnimationCategory.Idle, 0, model);
            localEnt.Animation.EnqueueAction(new Gordian.Core.Animation.ActionRequest
            {
                Motion = Gordian.Core.Animation.ActionMotion.Routine, Routine = "cmd0", ReceivedTimestamp = start
            });
            localEnt.Animation.Advance(1f / 60f, Gordian.Core.Animation.AnimationCategory.Idle, 0, model);

            Assert.True(controller.IsActionFrozen(localEnt, start + System.Diagnostics.Stopwatch.Frequency / 4));
            Assert.False(controller.IsActionFrozen(localEnt, start + System.Diagnostics.Stopwatch.Frequency));

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(0.1));
            Assert.Equal(Vector3.Zero, localEnt.Position);
        }

        [Fact]
        public void Update_WhenHoldingMoveForward_MovesPlayerAlongHeadingAtRunSpeed()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            // Heading 0 = East (+X)
            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;

            // Press W (MoveForward)
            input.SetKeyDown(GordianKey.W);

            // Update for 1.0 second
            controller.Update(TimeSpan.FromSeconds(1.0));

            // Standard run speed = 50 => 5.0 yalms/sec along +X
            Assert.Equal(50, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 4.99f, 5.01f);
            Assert.InRange(localEnt.Position.Y, -0.01f, 0.01f);
            Assert.InRange(localEnt.Position.Z, -0.01f, 0.01f);
        }

        [Fact]
        public void Update_WhenFacingNorth_MovesPlayerAlongZAxisAndKeepsElevationConstant()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            // W is camera-relative (see Update_WhenHoldingTurnRight_... below): facing follows the
            // camera, not whatever the character happened to already be facing. Point the camera
            // North (wire heading 192 = 270 degrees) so pressing W faces and moves that way.
            controller.CameraYaw = 270.0f;
            localEnt.Direction = 192;
            localEnt.Position = new Vector3(10f, 15f, 20f);

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0));

            // Standard run speed = 50 => 5.0 yalms/sec along +Z
            Assert.Equal(50, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 9.99f, 10.01f);
            Assert.Equal(15.0f, localEnt.Position.Y); // Elevation unchanged
            Assert.InRange(localEnt.Position.Z, 24.99f, 25.01f); // 20 + 5 = 25 along +Z
        }

        [Fact]
        public void Update_WhenWalking_MovesPlayerAtWalkSpeed()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;

            input.SetKeyDown(GordianKey.W);
            input.IsWalking = true;

            controller.Update(TimeSpan.FromSeconds(1.0));

            // #1084: a third of the run (5.0 yalms/s) along +X, as retail walks
            Assert.Equal(17, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 1.66f, 1.68f);
        }

        [Fact]
        public void Update_WhenHoldingTurnRight_FacesAndMovesToCameraRelativeRight()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.CameraYaw = 0.0f; // Camera facing East

            // D (TurnRight) now faces the character camera-relative-right and runs, like a
            // gamepad stick pushed right, instead of turning in place.
            input.SetKeyDown(GordianKey.D);
            controller.Update(TimeSpan.FromSeconds(1.0));

            // Mirrors the tested gamepad CameraRelative "strafe right" behavior: with the camera
            // facing world East, the right side of the screen is world South (wire Direction 64).
            Assert.Equal(64, localEnt.Direction);
            Assert.Equal(50, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, -0.01f, 0.01f);
            Assert.InRange(localEnt.Position.Z, -5.01f, -4.99f);
        }

        [Fact]
        public void Update_WhenHoldingTurnLeft_FacesAndMovesToCameraRelativeLeft()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.CameraYaw = 0.0f;

            // A (TurnLeft) mirrors D: faces camera-relative-left and runs.
            input.SetKeyDown(GordianKey.A);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(192, localEnt.Direction);
            Assert.Equal(50, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, -0.01f, 0.01f);
            Assert.InRange(localEnt.Position.Z, 4.99f, 5.01f);
        }

        [Fact]
        public void Update_CameraMouseDrag_UpdatesPitchAndYaw()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            controller.CameraPitch = 15.0f;
            controller.CameraYaw = 0.0f;

            input.AddMouseDelta(100.0f, -50.0f);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.True(controller.CameraYaw > 0.0f);
            Assert.True(controller.CameraPitch < 15.0f);
        }

        [Fact]
        public void Autorun_RunsTheWayTheCharacterFaces_SteersInArcs_AndKeepsTheNewWay()
        {
            // Retail (round 1, B7): left/right during auto-run steer it round, then it carries on the new way.
            var (controller, input, world, player, localEnt) = CreateTestHarness();
            localEnt.Direction = 0;           // East
            controller.CameraYaw = 90.0f;     // the camera looking elsewhere does not pull the run round
            input.AutorunActive = true;
            controller.Update(TimeSpan.FromSeconds(0.5));
            Assert.Equal(0, localEnt.Direction);
            Assert.InRange(localEnt.Position.X, 2.4f, 2.6f);

            input.SetKeyDown(GordianKey.D);   // steer right for a quarter second: 45 degrees at 180 degrees/s
            controller.Update(TimeSpan.FromSeconds(0.25));
            input.SetKeyUp(GordianKey.D);
            Assert.InRange(localEnt.Direction, (byte)31, (byte)33);
            Assert.True(input.AutorunActive);

            byte heading = localEnt.Direction;
            controller.Update(TimeSpan.FromSeconds(0.5)); // released: still running, the new way
            Assert.Equal(heading, localEnt.Direction);
            Assert.Equal(50, localEnt.Speed);
        }

        [Fact]
        public void Autorun_EndsWhenRunningBackwards_KeyOrStick()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();
            input.AutorunActive = true;
            input.SetKeyDown(GordianKey.S);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(input.AutorunActive);
            input.SetKeyUp(GordianKey.S);

            input.AutorunActive = true;
            input.SetGamepadState(new GamepadState(true, GamepadButton.None, new Vector2(0.1f, -0.9f), Vector2.Zero, 0f, 0f, 1));
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(input.AutorunActive);

            input.AutorunActive = true;       // the stick sideways steers instead
            input.SetGamepadState(new GamepadState(true, GamepadButton.None, new Vector2(0.9f, 0.1f), Vector2.Zero, 0f, 0f, 2));
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(input.AutorunActive);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Update_FirstPersonMouseInversion_IsItsOwn_WhateverTheSensitivitySetting(bool separateSensitivity)
        {
            // #672: each view has its own inversion (the Mouse/Cam. rows); the separate first-person setting (#306)
            // covers sensitivity only.
            var (controller, input, world, player, localEnt) = CreateTestHarness();
            controller.Profile.SeparateFirstPersonMouse = separateSensitivity;
            controller.CameraInversion = new CameraInversion(ThirdPersonX: false, ThirdPersonY: true, FirstPersonX: false, FirstPersonY: false);
            controller.CameraMode = CameraMode.FirstPerson;

            controller.CameraPitch = 15.0f;
            input.AddMouseDelta(0f, -50.0f);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(controller.CameraPitch < 15.0f); // first person: Normal

            controller.CameraMode = CameraMode.ThirdPersonOrbital; // third person: Inverted
            controller.CameraPitch = 15.0f;
            input.AddMouseDelta(0f, -50.0f);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(controller.CameraPitch > 15.0f);
        }

        [Fact]
        public void Update_MouseWheel_ZoomsCameraDistance()
        {
            // Regression guard: the rendering viewport's own OnPointerWheelChanged override never
            // fires on Windows (its surface is a real native child window, bypassing Avalonia's
            // routed-event tree), so wheel zoom must be driven through InputState.AddMouseWheel,
            // consumed here.
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            controller.CameraDistance = 6.0f;

            input.AddMouseWheel(1.0f);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.True(controller.CameraDistance < 6.0f);
        }

        [Fact]
        public void Update_WhenHoldingStrafeRight_MovesToTheSameSideAsCameraRelativeRight()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();
            controller.Profile.Bind(InputAction.StrafeRight, new InputChord(GordianKey.X)); // no compact key since round 5

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.CameraYaw = 0.0f;

            // Strafe Right steps without turning; it must land on the side D (camera-relative right) runs to: -Z, at the
            // strafe speed (#1084).
            input.SetKeyDown(GordianKey.X);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(0, localEnt.Direction);
            Assert.Equal(LocomotionDirection.Right, localEnt.LocomotionDirection);
            Assert.InRange(localEnt.Position.X, -0.01f, 0.01f);
            Assert.InRange(localEnt.Position.Z, -3.76f, -3.74f);
        }

        [Fact]
        public void Update_WhenHoldingForwardAndLeft_RunsInACircleToTheLeft()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.CameraYaw = 0.0f;

            input.SetKeyDown(GordianKey.W);
            input.SetKeyDown(GordianKey.A);

            // Retail reference: a held W+A run completes a full circle in about 11.75 seconds (60 Hz frames).
            float totalTurnDeg = 0f;
            float maxDistance = 0f;
            float previousDeg = 0f;
            for (int frame = 0; frame < (int)(11.75f * 60); frame++)
            {
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
                float headingDeg = localEnt.Direction / 256.0f * 360.0f;
                float step = headingDeg - previousDeg;
                if (step > 180f) step -= 360f;
                if (step < -180f) step += 360f;
                totalTurnDeg += step;
                previousDeg = headingDeg;
                maxDistance = MathF.Max(maxDistance, new Vector2(localEnt.Position.X, localEnt.Position.Z).Length());
            }

            // The camera swings in behind the character, so the camera-relative 45-degree offset keeps turning it left
            // (decreasing heading). Beyond the initial 45-degree turn, it sweeps one full circle and arrives back at the
            // start, having reached the far side of a circle about 19 yalms across.
            Assert.InRange(totalTurnDeg + 45f, -380f, -340f);
            float endDistance = new Vector2(localEnt.Position.X, localEnt.Position.Z).Length();
            Assert.True(endDistance < 2.0f, $"Ended {endDistance:F1} yalms from the start");
            Assert.InRange(maxDistance, 16f, 22f);
        }

        /// <summary>
        /// #1085: held left alone, the camera swings in behind the run as it does for W+A, at 49 degrees a second, so the
        /// character runs a circle about 5.85 yalms in radius (retail on LSB, 2026-12-11: 8.8, 11.6 and 6.8 yalms from the
        /// start after 2, 4 and 6 s).
        /// </summary>
        [Fact]
        public void Update_WhenHoldingLeftAlone_RunsATightCircle()
        {
            var (controller, input, _, _, localEnt) = CreateTestHarness();
            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.CameraYaw = 0.0f;

            input.SetKeyDown(GordianKey.A);
            var distanceAt = new float[7];
            for (int frame = 1; frame <= 6 * 60; frame++)
            {
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
                if (frame % 60 == 0) distanceAt[frame / 60] = new Vector2(localEnt.Position.X, localEnt.Position.Z).Length();
                if (frame == 4 * 60) Assert.InRange(controller.CameraYaw, 360f - 190f, 360f - 168f); // retail: 179 degrees by 4 s
            }

            Assert.InRange(distanceAt[2], 7.6f, 9.6f);
            Assert.InRange(distanceAt[4], 10.6f, 12.4f);
            Assert.InRange(distanceAt[6], 5.8f, 8.0f);
        }

        /// <summary>
        /// #1085: straight back turns the character to face the camera and runs at it; the camera stays where it is, as in
        /// retail. Back-left still swings it round (retail: 89-90 degrees per second).
        /// </summary>
        [Fact]
        public void Update_WhenHoldingBack_KeepsTheCamera_ButBackLeftSwingsIt()
        {
            var (controller, input, _, _, localEnt) = CreateTestHarness();
            localEnt.Direction = 0;
            controller.CameraYaw = 0.0f;

            input.SetKeyDown(GordianKey.S);
            for (int frame = 0; frame < 60; frame++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.Equal(0f, controller.CameraYaw, 1);

            input.SetKeyDown(GordianKey.A);
            for (int frame = 0; frame < 60; frame++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            float swung = 360f - controller.CameraYaw;
            Assert.InRange(swung, 30f, 120f);
        }

        /// <summary>
        /// #1123 review: the swing eases in, so back-left held from a standing start swings the heading as retail's did
        /// (retail on LSB, 2026-12-12: 25, 92 and 150 of 256 past the first back-left facing after 1, 2 and 3 s).
        /// </summary>
        [Theory]
        [InlineData(1, 25)]
        [InlineData(2, 92)]
        [InlineData(3, 150)]
        public void Update_WhenHoldingBackLeft_SwingEasesInLikeRetail(int seconds, int retailSwing)
        {
            var (controller, input, _, _, localEnt) = CreateTestHarness();
            localEnt.Direction = 0;
            controller.CameraYaw = 0.0f;

            input.SetKeyDown(GordianKey.S);
            input.SetKeyDown(GordianKey.A);
            for (int frame = 0; frame < seconds * 60; frame++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));

            int swing = ((160 - localEnt.Direction) % 256 + 256) % 256; // back-left first faces 160 of 256
            Assert.InRange(swing, retailSwing - 12, retailSwing + 12);
        }

        [Fact]
        public void Update_WhenHoldingForward_TurnsTowardCameraGraduallyInsteadOfSnapping()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 128; // Facing the camera
            localEnt.Position = Vector3.Zero;
            controller.CameraYaw = 0.0f;

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));

            // One frame at 720 degrees/sec turns 12 degrees (about 8.5 heading steps), not the full half turn.
            int turned = Math.Abs(localEnt.Direction - 128);
            Assert.InRange(turned, 7, 10);
        }

        [Fact]
        public void Update_ResetCamera_AlignsWithPlayerHeading()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            // Set player facing South (wire 64 = 90 degrees)
            localEnt.Direction = 64;
            controller.CameraYaw = 270.0f;

            input.SetKeyDown(GordianKey.End); // ResetCamera
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.InRange(controller.CameraYaw, 89.0f, 91.0f);
            Assert.Equal(15.0f, controller.CameraPitch);
        }

        /// <summary>
        /// #746: first person starts 2.9 degrees below level, as retail's settles; going back to third person brings the
        /// orbit pitch back.
        /// </summary>
        [Fact]
        public void FirstPerson_StartsBelowLevel_AndThirdPersonGetsItsPitchBack()
        {
            var (controller, _, _, _, _) = CreateTestHarness();
            controller.CameraPitch = 30f;

            controller.ToggleCameraMode();
            Assert.Equal(CameraMode.FirstPerson, controller.CameraMode);
            Assert.Equal(PlayerLocomotionController.FirstPersonPitch, controller.CameraPitch);

            controller.CameraPitch = 20f; // a look up
            controller.CameraMode = CameraMode.ThirdPersonOrbital;
            Assert.Equal(30f, controller.CameraPitch);

            controller.RestoreZoom(new Gordian.Core.Profiles.CameraZoom { Distance = 0.5f, FirstPerson = true });
            Assert.Equal(PlayerLocomotionController.FirstPersonPitch, controller.CameraPitch);
        }

        /// <summary>#746: Reset Camera in first person looks 2.9 degrees down along the heading (it looked 15 degrees up).</summary>
        [Fact]
        public void ResetCamera_InFirstPerson_LooksAlongTheHeadingBelowLevel()
        {
            var (controller, input, _, _, localEnt) = CreateTestHarness();
            localEnt.Direction = 64;
            controller.CameraMode = CameraMode.FirstPerson;
            controller.CameraYaw = 270f;
            controller.CameraPitch = 40f;

            input.SetKeyDown(GordianKey.End); // ResetCamera
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.InRange(controller.CameraYaw, 89.0f, 91.0f);
            Assert.Equal(PlayerLocomotionController.FirstPersonPitch, controller.CameraPitch);
        }

        /// <summary>
        /// #746, #1087: a heading the server sets (<c>setPos</c> with a rotation) puts the view behind it at once, as
        /// retail's does, in first and third person.
        /// </summary>
        [Theory]
        [InlineData(CameraMode.FirstPerson, 270f)]
        [InlineData(CameraMode.ThirdPersonOrbital, 270f)]
        public void ServerHeading_PutsTheViewBehindThePlayer(CameraMode mode, float expectedYaw)
        {
            var (controller, _, _, _, localEnt) = CreateTestHarness();
            controller.CameraMode = mode;
            controller.CameraYaw = 10f;
            controller.Update(TimeSpan.FromMilliseconds(16));

            localEnt.Direction = 192; // north, from outside the controller
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(expectedYaw, controller.CameraYaw, 1);
        }

        /// <summary>
        /// #746, #1087: a heading that arrives as a correction (an S2C placement or rotate-only move, an event's placement)
        /// puts the view behind it too, not only one written straight onto the entity.
        /// </summary>
        [Theory]
        [InlineData(CameraMode.FirstPerson)]
        [InlineData(CameraMode.ThirdPersonOrbital)]
        public void HeadingCorrection_PutsTheViewBehindThePlayer(CameraMode mode)
        {
            var (controller, _, _, player, _) = CreateTestHarness();
            controller.CameraMode = mode;
            controller.CameraYaw = 10f;
            controller.Update(TimeSpan.FromMilliseconds(16));

            player.RequestPositionCorrection(new Vector3(1f, 0f, 1f), 192); // north
            controller.Update(TimeSpan.FromMilliseconds(16));
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(270f, controller.CameraYaw, 1);
        }

        /// <summary>
        /// #1087: while charmed the server steers the player with every update; the orbit camera is left where it is
        /// rather than jumping behind each new heading.
        /// </summary>
        [Fact]
        public void HeadingCorrection_WhileCharmed_LeavesTheOrbitCamera()
        {
            var (controller, _, _, player, localEnt) = CreateTestHarness();
            controller.CameraYaw = 10f;
            controller.Update(TimeSpan.FromMilliseconds(16));
            ((PlayerEntity)localEnt).IsCharmed = true;

            player.RequestPositionCorrection(new Vector3(1f, 0f, 1f), 192);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(10f, controller.CameraYaw, 1);
        }

        [Fact]
        public void ToggleCameraMode_CyclesModesCorrectly()
        {
            var (controller, _, _, _, _) = CreateTestHarness();

            Assert.Equal(CameraMode.ThirdPersonOrbital, controller.CameraMode);

            controller.ToggleCameraMode();
            Assert.Equal(CameraMode.FirstPerson, controller.CameraMode);

            controller.ToggleCameraMode();
            Assert.Equal(CameraMode.FreeCam, controller.CameraMode);

            controller.ToggleCameraMode();
            Assert.Equal(CameraMode.ThirdPersonOrbital, controller.CameraMode);
        }

        [Fact]
        public void Update_InFreeCam_DoesNotMovePlayerEntity()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            controller.CameraMode = CameraMode.FreeCam;
            var initialPlayerPos = localEnt.Position;

            input.SetKeyDown(GordianKey.W); // MoveForward in FreeCam
            controller.Update(TimeSpan.FromSeconds(1.0));

            // Player entity must remain stationary in FreeCam
            Assert.Equal(initialPlayerPos, localEnt.Position);
            Assert.Equal(0, localEnt.Speed);

            // But Camera eye position should have moved
            Assert.NotEqual(Vector3.Zero, controller.Camera.Position);
        }

        private (PlayerLocomotionController controller, InputState input, WorldState world, LocalPlayerState player, PlayerEntity localEnt, PlayerActionService actionService) CreateTestHarnessWithActionService()
        {
            var world = new WorldState();
            var player = new LocalPlayerState { ServerId = 0x12345678 };
            var localEnt = new PlayerEntity(player.ServerId, 1)
            {
                Name = "TestPlayer",
                Position = Vector3.Zero,
                Direction = 0,
                Speed = 0,
                IsSpawned = true
            };
            world.UpsertEntity(localEnt);

            var profile = InputProfile.CreateCompact();
            var input = new InputState();
            var combatState = new CombatState();
            var partyState = new PartyState();
            Task CaptureChunk(ReadOnlyMemory<byte> m, bool u) => Task.CompletedTask;
            var combatModule = new CombatPacketModule(combatState, player, CaptureChunk);
            var chatModule = new ChatPacketModule(CaptureChunk);
            var partyModule = new PartyPacketModule(partyState, CaptureChunk);
            var entityModule = new EntityPacketModule(world, player, CaptureChunk);
            var lifecycleModule = new LifecyclePacketModule(new SessionProfile(), CaptureChunk);

            var actionService = new PlayerActionService(
                new SessionProfile(),
                world,
                player,
                combatModule,
                chatModule,
                partyModule,
                entityModule,
                lifecycleModule,
                CaptureChunk);

            var controller = new PlayerLocomotionController(input, profile, world, player, actionService);
            return (controller, input, world, player, localEnt, actionService);
        }

        private static (WorldEntity left, WorldEntity right) PlaceTwoMobs(PlayerLocomotionController controller, WorldState world)
        {
            var leftMob = new WorldEntity(0x30, 0x30, EntityType.Monster) { Name = "Left", Position = TargetCyclingTests.InView(controller.Camera, Vector3.Zero, 10, -4), IsSpawned = true };
            var rightMob = new WorldEntity(0x31, 0x31, EntityType.Monster) { Name = "Right", Position = TargetCyclingTests.InView(controller.Camera, Vector3.Zero, 30, 6), IsSpawned = true };
            world.UpsertEntity(leftMob);
            world.UpsertEntity(rightMob);
            return (leftMob, rightMob);
        }

        private static GamepadState Pad(GamepadButton buttons) => new(true, buttons, Vector2.Zero, Vector2.Zero, 0f, 0f, 1);

        [Fact]
        public void Update_TabWithNoTarget_TargetsClosest()
        {
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            PlaceTwoMobs(controller, world);

            input.SetKeyDown(GordianKey.Tab);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(0x30u, actionService.CurrentTarget?.ServerId);
        }

        [Fact]
        public void Update_TabFromLeftMob_SkipsSelfToTheRightMob()
        {
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var (leftMob, _) = PlaceTwoMobs(controller, world);
            actionService.SetTarget(leftMob);

            input.SetKeyDown(GordianKey.Tab);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(0x31u, actionService.CurrentTarget?.ServerId);
        }

        [Fact]
        public void Update_EnterWithNoTarget_TargetsClosest()
        {
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            PlaceTwoMobs(controller, world);

            input.SetKeyDown(GordianKey.Enter);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(0x30u, actionService.CurrentTarget?.ServerId);
        }

        [Fact]
        public void Update_EnterWithATarget_ConfirmsWithoutRetargeting()
        {
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var (leftMob, _) = PlaceTwoMobs(controller, world);
            actionService.Menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            actionService.SetTarget(leftMob);

            input.SetKeyDown(GordianKey.Enter);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(leftMob.ServerId, actionService.CurrentTarget?.ServerId);
            Assert.True(actionService.Menus.IsOpen); // Confirm on a monster opens the target command menu
        }

        [Fact]
        public void Update_EnterOnAMonster_PlaysTargetMenuOpen()
        {
            // Retail plays se11 when Confirm opens the command menu (#705, 2026-12-06).
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var (leftMob, _) = PlaceTwoMobs(controller, world);
            actionService.Menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            actionService.SetTarget(leftMob);
            var cues = new List<Gordian.Engine.Ui.StockUiSoundCue>();
            actionService.Menus.SoundCue += cues.Add;

            input.SetKeyDown(GordianKey.Enter);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.True(actionService.Menus.IsOpen);
            Assert.Equal(new[] { Gordian.Engine.Ui.StockUiSoundCue.TargetMenuOpen }, cues);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CancelInTheSubTargetCursor_PlaysTargetSelectionOnlyWithATargetHeld(bool targeted)
        {
            // Retail on local LSB, 2026-12-11 (#1073): Escape in the cursor plays se9 when it hands back a target, nothing without one.
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var (leftMob, _) = PlaceTwoMobs(controller, world);
            if (targeted) actionService.SetTarget(leftMob);
            Assert.True(actionService.BeginSubTarget("Dia", ActionTargetFlags.Enemy, _ => Task.FromResult(PlayerActionResult.Ok("", default))).Success);
            var cues = new List<Gordian.Engine.Ui.StockUiSoundCue>();
            actionService.Menus.SoundCue += cues.Add;

            input.SetKeyDown(GordianKey.Escape);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Null(actionService.SubTargeting);
            Assert.Equal(targeted ? new[] { Gordian.Engine.Ui.StockUiSoundCue.TargetSelect } : Array.Empty<Gordian.Engine.Ui.StockUiSoundCue>(), cues);
        }

        [Fact]
        public void CancelOnTheCommandMenu_PlaysMenuCancel()
        {
            // Retail plays se3 when Escape closes the target command menu (#705, 2026-12-06).
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var (leftMob, _) = PlaceTwoMobs(controller, world);
            actionService.Menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            actionService.SetTarget(leftMob);
            input.SetKeyDown(GordianKey.Enter);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(actionService.Menus.Top is { IsCommandMenu: true });
            var cues = new List<Gordian.Engine.Ui.StockUiSoundCue>();
            actionService.Menus.SoundCue += cues.Add;

            var profile = InputProfile.CreateCompact();
            var menuInput = new InputState();
            var dt = TimeSpan.FromMilliseconds(16);
            menuInput.SetKeyDown(GordianKey.Escape);
            menuInput.MenuContext = true;
            menuInput.Update(profile, dt);
            actionService.Menus.ProcessInput(menuInput, dt);

            Assert.False(actionService.Menus.IsOpen);
            Assert.Equal(new[] { Gordian.Engine.Ui.StockUiSoundCue.MenuCancel }, cues);
        }

        [Fact]
        public void Update_EnterOnAMonster_WithNoMenuToOpen_PlaysNothing()
        {
            // No UI loaded: the command menu cannot open, so no sound.
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var (leftMob, _) = PlaceTwoMobs(controller, world);
            actionService.SetTarget(leftMob);
            var cues = new List<Gordian.Engine.Ui.StockUiSoundCue>();
            actionService.Menus.SoundCue += cues.Add;

            input.SetKeyDown(GordianKey.Enter);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.False(actionService.Menus.IsOpen);
            Assert.Empty(cues);
        }

        [Fact]
        public void Update_EnterOnAnNpc_TalksAndPlaysTargetSelect()
        {
            // Retail plays se9 when Confirm on a targeted NPC talks to it (#705, #706, 2026-12-06).
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            var npc = new WorldEntity(0x01000040, 0x40, EntityType.Npc)
            {
                Name = "Leonie", Position = TargetCyclingTests.InView(controller.Camera, Vector3.Zero, 4, 0), IsSpawned = true,
            };
            world.UpsertEntity(npc);
            actionService.SetTarget(npc);
            var cues = new List<Gordian.Engine.Ui.StockUiSoundCue>();
            actionService.Menus.SoundCue += cues.Add;

            input.SetKeyDown(GordianKey.Enter);
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(npc.ServerId, actionService.LastTalkedToId);
            Assert.Equal(new[] { Gordian.Engine.Ui.StockUiSoundCue.TargetSelect }, cues);
        }

        [Fact]
        public void Update_GamepadAWithNoTarget_TargetsClosest()
        {
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            PlaceTwoMobs(controller, world);

            input.SetGamepadState(Pad(GamepadButton.A));
            controller.Update(TimeSpan.FromMilliseconds(16));

            Assert.Equal(0x30u, actionService.CurrentTarget?.ServerId);
        }

        [Fact]
        public void Update_DPadWithNoTarget_TargetsSelf_ThenStepsFromSelf()
        {
            var (controller, input, world, player, _, actionService) = CreateTestHarnessWithActionService();
            controller.Update(TimeSpan.FromMilliseconds(16));
            PlaceTwoMobs(controller, world);

            input.SetGamepadState(Pad(GamepadButton.DPadRight));
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(player.ServerId, actionService.CurrentTarget?.ServerId);

            input.SetGamepadState(Pad(GamepadButton.None));
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetGamepadState(Pad(GamepadButton.DPadLeft));
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(0x30u, actionService.CurrentTarget?.ServerId);
        }

        /// <summary>
        /// #739: the attack key on an NPC is refused by the client, as a typed <c>/attack</c> is: "Cannot attack target." in the
        /// error colour, and nothing else from the key path.
        /// </summary>
        [Fact]
        public async Task AttackKey_OnAnNpc_PostsTheRefusalInTheErrorColour()
        {
            var (controller, input, world, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Profile.Bind(InputAction.ToggleAttack, new InputChord(GordianKey.A, InputModifiers.Control));
            var npc = new WorldEntity(0x01000100, 0x100, EntityType.Npc) { Name = "Guard", Position = new Vector3(0f, 0f, 3f), IsSpawned = true };
            world.UpsertEntity(npc);
            actionService.SetTarget(npc);
            var errors = new List<string>();
            actionService.Menus.ErrorPosted += message => { lock (errors) errors.Add(message); };

            input.SetKeyDown(GordianKey.A);
            input.SetModifiers(InputModifiers.Control);
            controller.Update(TimeSpan.FromMilliseconds(16));
            for (int i = 0; i < 100 && errors.Count == 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);

            Assert.Equal(new[] { PlayerActionService.CannotAttackTarget }, errors);
            Assert.False(actionService.Combat!.IsEngaged);
        }

        /// <summary>#739: the attack key with nothing targeted is a warning, which the key path does not print.</summary>
        [Fact]
        public async Task AttackKey_WithNothingTargeted_PrintsNothing()
        {
            var (controller, input, _, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Profile.Bind(InputAction.ToggleAttack, new InputChord(GordianKey.A, InputModifiers.Control));
            actionService.ClearTarget();
            var posted = new List<string>();
            actionService.Menus.ErrorPosted += message => { lock (posted) posted.Add(message); };
            actionService.Menus.NoticePosted += message => { lock (posted) posted.Add(message); };

            input.SetKeyDown(GordianKey.A);
            input.SetModifiers(InputModifiers.Control);
            controller.Update(TimeSpan.FromMilliseconds(16));
            var result = await actionService.AttackAsync();

            Assert.Equal(PlayerActionResultKind.Warning, result.Kind);
            Assert.Empty(posted);
        }

        // Retail recording 2026-10-03 (docs/input/console-and-input.md): lock-on neither turns the character nor
        // moves the camera; the character runs in its input direction and the camera stays where the player put it.
        private (PlayerLocomotionController c, InputState i, WorldState w, WorldEntity me, PlayerActionService a, WorldEntity mob) EngagedHarness(bool lockOn)
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();
            var target = new WorldEntity(0x9999, 2, EntityType.Monster) { Position = new Vector3(0f, 0f, 10f), IsSpawned = true };
            world.UpsertEntity(target);
            localEnt.Direction = 0;
            actionService.SetTarget(target);
            actionService.UiSettings.SetValue(Gordian.Engine.Ui.StockUiSettingKey.AutoLockOnEngage, 0);
            actionService.Combat!.Engage(target.ServerId, target.TargetIndex);
            if (lockOn) actionService.SetLockOn(true);
            return (controller, input, world, localEnt, actionService, target);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Update_WhenEngagedWithOrWithoutLockOn_DoesNotTurnTowardTarget(bool lockOn)
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn);
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(0, me.Direction);
        }

        private const float NorthYaw = 270f; // camera yaw looking at +Z (wire heading 192)

        [Fact]
        public void Update_LockedOnAndIdle_DoesNotTurnTheCharacter()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(0, me.Direction);
        }

        [Fact]
        public void Update_LockedOnAndMovingForward_RunsTowardTargetTurningGraduallyToFaceIt()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.InRange(me.Direction, 193, 255); // one tick: a step toward 192 the short way, not the whole turn

            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.InRange(me.Direction, 190, 194);
            Assert.Equal(LocomotionDirection.Forward, me.LocomotionDirection);
            Assert.True(me.Position.Z > 3f, "Forward while locked runs toward the target at +Z");
        }

        [Fact]
        public void Update_LockedOnAndBackingUp_MovesAwayFromTargetStillFacingIt()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            me.Direction = 192;

            input.SetKeyDown(GordianKey.S);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(LocomotionDirection.Backward, me.LocomotionDirection);
            // #1084: retail backs away at its walk speed, a third of the run (5.0 yalms/s)
            Assert.InRange(me.Position.Z, -1.68f, -1.66f);
            Assert.Equal(192, me.Direction);
        }

        /// <summary>
        /// #1084: retail strafes round a locked-on target at 3.75 yalms/s whether walking or running and whatever the
        /// server's speed (measured at 30, 50, 80 and 120).
        /// </summary>
        [Theory]
        [InlineData(false, 50)]
        [InlineData(true, 50)]
        [InlineData(false, 80)]
        public void Update_LockedOnAndStrafing_MovesAtTheFixedStrafeSpeed(bool walking, int speed)
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            controller.SpeedOverride = (byte)speed;
            me.Direction = 192;
            input.IsWalking = walking;

            input.SetKeyDown(GordianKey.D);
            controller.Update(TimeSpan.FromSeconds(0.5));

            float moved = new Vector2(me.Position.X, me.Position.Z).Length();
            Assert.InRange(moved, (PlayerLocomotionController.StrafeSpeedYalms * 0.5f) - 0.01f, (PlayerLocomotionController.StrafeSpeedYalms * 0.5f) + 0.01f);
            Assert.Equal(38, me.Speed);
        }

        /// <summary>#1084: backing away and walking follow the run speed at a third of it (retail at <c>!speed</c> 80: 2.67 yalms/s).</summary>
        [Theory]
        [InlineData(GordianKey.S, false)]
        [InlineData(GordianKey.W, true)]
        public void Update_LockedOn_BackingAwayAndWalkingAreAThirdOfTheRunSpeed(GordianKey key, bool walking)
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            controller.SpeedOverride = 80;
            me.Direction = 192;
            input.IsWalking = walking;

            input.SetKeyDown(key);
            controller.Update(TimeSpan.FromSeconds(0.5));

            Assert.InRange(MathF.Abs(me.Position.Z), (8f / 3f * 0.5f) - 0.01f, (8f / 3f * 0.5f) + 0.01f);
            Assert.Equal(27, me.Speed);
        }

        [Fact]
        public void Update_LockedOnAndStrafing_CirclesTheTargetFacingIt()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            me.Direction = 192;

            input.SetKeyDown(GordianKey.D); // the left stick pushed right
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(LocomotionDirection.Right, me.LocomotionDirection);
            Assert.True(Math.Abs(me.Position.X) > 3f, "Strafing moves sideways to the target line");
            Assert.True(Math.Abs(me.Position.Z) < 1f);
            // still facing the target, which is now off to the side of the original line
            float expected = WorldEntity.DirectionFromRadians(WorldEntity.HeadingOf(mob.Position.X - me.Position.X, mob.Position.Z - me.Position.Z));
            Assert.InRange(me.Direction, expected - 10, expected + 10);
        }

        private static float YawOffFromNorth(PlayerLocomotionController c) => ((c.CameraYaw - NorthYaw + 540f) % 360f) - 180f;

        [Theory]
        [InlineData(GordianKey.L)]
        [InlineData(GordianKey.J)]
        public void Update_LockedOn_CameraStopsAtTheMeasuredArcLimitAndStaysThere(GordianKey key)
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            controller.Update(TimeSpan.FromMilliseconds(16));

            input.SetKeyDown(key);
            for (int i = 0; i < 90; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            float atLimit = controller.CameraYaw;
            float off = YawOffFromNorth(controller);
            float limit = off > 0 ? PlayerLocomotionController.LockOnCameraArcRightDegrees : PlayerLocomotionController.LockOnCameraArcLeftDegrees;
            Assert.Equal(limit, Math.Abs(off), 1);

            input.SetKeyUp(key);
            for (int i = 0; i < 90; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(atLimit, controller.CameraYaw, 3); // no ease, no snap back behind the player
        }

        [Fact]
        public void Update_LockedOnAtTheLimit_RunningAroundTheTargetCarriesTheCameraAlongWithoutInput()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(GordianKey.L);
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            input.SetKeyUp(GordianKey.L);
            float before = YawOffFromNorth(controller);

            // Run around the target with no camera input: the camera holds its world yaw while it can, then rides the limit.
            input.SetKeyDown(GordianKey.A);
            for (int i = 0; i < 90; i++) controller.Update(TimeSpan.FromMilliseconds(33));

            var target = mob.Position - me.Position;
            float line = WorldEntity.HeadingOf(target.X, target.Z) * (180f / MathF.PI);
            float diff = ((controller.CameraYaw - line + 540f) % 360f) - 180f;
            float limit = diff > 0 ? PlayerLocomotionController.LockOnCameraArcRightDegrees : PlayerLocomotionController.LockOnCameraArcLeftDegrees;
            Assert.True(Math.Abs(diff) <= limit + 2f, $"camera {diff} degrees off the line, limit {limit} (was {before} off north)");
        }

        private static float ScreenX(PlayerLocomotionController c, Vector3 p)
        {
            var v = Vector4.Transform(new Vector4(p, 1f), c.Camera.ViewProjectionMatrix);
            return v.X / v.W;
        }

        [Fact]
        public void Update_LockedOnAtAnArcLimit_ViewFacesTheTargetAndTheCharacterStaysOnScreen()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(GordianKey.L);
            for (int i = 0; i < 90; i++) controller.Update(TimeSpan.FromMilliseconds(33)); // eased in, at the limit
            input.SetKeyUp(GordianKey.L);

            Assert.InRange(Math.Abs(ScreenX(controller, mob.Position)), 0f, 0.15f); // the target sits at the view centre
            Assert.InRange(Math.Abs(ScreenX(controller, me.Position)), 0.2f, 0.95f); // the character is off to the side but visible
        }

        [Fact]
        public void Update_NotLockedOn_ViewStaysOnTheCharacterAndAimEasesInAndOut()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: false);
            controller.CameraYaw = NorthYaw + 25f;
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.InRange(Math.Abs(ScreenX(controller, me.Position)), 0f, 0.01f);
            Assert.Null(controller.Camera.AimPoint);

            actionService.SetLockOn(true);
            controller.Update(TimeSpan.FromMilliseconds(100));
            Assert.InRange(controller.Camera.AimBlend, 0.01f, 0.99f); // eased, as the zoom
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(PlayerLocomotionController.LockOnAimWeight, controller.Camera.AimBlend, 3);

            actionService.SetLockOn(false);
            controller.Update(TimeSpan.FromMilliseconds(100));
            Assert.InRange(controller.Camera.AimBlend, 0.01f, 0.99f);
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(0f, controller.Camera.AimBlend, 3);
            Assert.InRange(Math.Abs(ScreenX(controller, me.Position)), 0f, 0.01f);
        }

        // The viewport draws with its own ViewportCamera in display space, fed from the controller's public values; this
        // does what VeldridViewportControl does each frame and measures the eye that would be drawn.
        private static (float eyeDistance, Vector3 view) RenderedEye(PlayerLocomotionController controller, WorldEntity me, ViewportCamera camera)
        {
            camera.Mode = controller.Camera.Mode;
            camera.Pitch = controller.CameraPitch;
            camera.Yaw = controller.CameraYaw;
            camera.Distance = controller.EffectiveCameraDistance;
            controller.ApplyLockOnAim(camera);
            var display = new Vector3(-me.Position.X, -me.Position.Y, me.Position.Z);
            camera.Update(display, camera.Pitch, camera.Yaw, camera.Distance, 16f / 9f, 0f);
            var lookAtCharacter = display + camera.EyeOffset;
            return ((camera.Position - lookAtCharacter).Length(), Vector3.Normalize(camera.Target - camera.Position));
        }

        [Theory]
        [InlineData(false)] // manual T / /lockon
        [InlineData(true)]  // auto-lock on engage
        public void RenderedCamera_ZoomsInWhenLockedOnAndOutWhenReleased(bool auto)
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: false);
            controller.CameraDistance = 8f;
            var camera = new ViewportCamera();
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(8f, RenderedEye(controller, me, camera).eyeDistance, 1);

            if (auto)
            {
                actionService.UiSettings.SetValue(Gordian.Engine.Ui.StockUiSettingKey.AutoLockOnEngage, 1);
                actionService.Combat!.Disengage();
                actionService.Combat.Engage(mob.ServerId, mob.TargetIndex); // the engage itself locks on
            }
            else
            {
                actionService.ToggleLockOn();
            }
            Assert.True(actionService.IsLockedOn);

            controller.Update(TimeSpan.FromMilliseconds(100));
            float partway = RenderedEye(controller, me, camera).eyeDistance;
            Assert.InRange(partway, 8f * PlayerLocomotionController.LockOnZoomFactor + 0.05f, 7.95f);
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(8f * PlayerLocomotionController.LockOnZoomFactor, RenderedEye(controller, me, camera).eyeDistance, 1);

            actionService.ToggleLockOn();
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(8f, RenderedEye(controller, me, camera).eyeDistance, 1);
        }

        [Fact]
        public void RenderedCamera_WhenLockedOn_FacesTheTargetOnScreen()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw + 25f;
            var camera = new ViewportCamera();
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            RenderedEye(controller, me, camera);
            var v = Vector4.Transform(new Vector4(-mob.Position.X, -mob.Position.Y, mob.Position.Z, 1f), camera.ViewProjectionMatrix);
            Assert.InRange(Math.Abs(v.X / v.W), 0f, 0.15f);
        }

        [Fact]
        public void Update_LockedOn_CameraPitchIsHeldInsideTheMeasuredRange()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            // A fresh character's Inverted Y row: the camera keys follow the rows (#1146), K raising the camera.
            controller.CameraInversion = new CameraInversion(false, ThirdPersonY: true, false, false);
            controller.CameraPitch = 10f;
            controller.Update(TimeSpan.FromMilliseconds(16));

            input.SetKeyDown(GordianKey.K); // pitch up (camera higher)
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(PlayerLocomotionController.LockOnCameraPitchMaxDegrees, controller.CameraPitch, 2);
            input.SetKeyUp(GordianKey.K);

            input.SetKeyDown(GordianKey.I); // pitch down
            for (int i = 0; i < 90; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(PlayerLocomotionController.LockOnCameraPitchMinDegrees, controller.CameraPitch, 2);
        }

        [Fact]
        public void Update_LockingOn_ZoomsTheCameraInEasedAndOutAgainWhenReleased()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: false);
            controller.CameraDistance = 8f;
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(8f, controller.Camera.Distance, 2);

            actionService.SetLockOn(true);
            controller.Update(TimeSpan.FromMilliseconds(100));
            float partway = controller.Camera.Distance;
            Assert.InRange(partway, 8f * PlayerLocomotionController.LockOnZoomFactor + 0.05f, 7.95f); // eased, not instant
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(8f * PlayerLocomotionController.LockOnZoomFactor, controller.Camera.Distance, 2);
            Assert.Equal(8f, controller.CameraDistance); // the player's own distance is untouched

            actionService.SetLockOn(false);
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            Assert.Equal(8f, controller.Camera.Distance, 2);
        }

        [Fact]
        public void Update_NotLockedOn_CameraYawIsFree()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: false);
            controller.CameraYaw = NorthYaw;
            controller.Update(TimeSpan.FromMilliseconds(16));

            input.SetKeyDown(GordianKey.L);
            for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            float off = Math.Abs(((controller.CameraYaw - NorthYaw + 540f) % 360f) - 180f);
            Assert.True(off > PlayerLocomotionController.LockOnCameraArcRightDegrees + 20f);
        }

        [Fact]
        public void Update_WhenLockedOn_DisengagingKeepsPlayersLockChoice()
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: true);
            actionService.Combat!.Disengage();
            Assert.True(actionService.IsLockedOn);
        }

        [Theory]
        [InlineData(GordianKey.T)]
        [InlineData(GordianKey.NumPadMultiply)]
        public void Update_LockOnKeyTogglesLock_EvenWithAStockMenuOpen(GordianKey key)
        {
            var (controller, input, world, me, actionService, mob) = EngagedHarness(lockOn: false);
            actionService.Menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            Assert.True(actionService.Menus.OpenMainMenu());
            Assert.True(actionService.Menus.IsOpen);
            controller.Update(TimeSpan.FromMilliseconds(16));

            input.SetKeyDown(key);
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyUp(key);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(actionService.IsLockedOn);

            input.SetKeyDown(key);
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyUp(key);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(actionService.IsLockedOn);
        }

        [Fact]
        public void Engage_WithAutoLockOnEngageDefault_LocksOnWithoutTurning()
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();
            var target = new WorldEntity(0x9999, 2, EntityType.Monster) { Position = new Vector3(0f, 0f, 10f), IsSpawned = true };
            world.UpsertEntity(target);
            localEnt.Direction = 0;
            actionService.SetTarget(target);
            Assert.True(actionService.UiSettings.IsOn(Gordian.Engine.Ui.StockUiSettingKey.AutoLockOnEngage));

            actionService.Combat!.Engage(target.ServerId, target.TargetIndex);
            Assert.True(actionService.IsLockedOn);
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(0, localEnt.Direction);
        }

        [Fact]
        public void Engage_WithAutoLockOnEngageOff_DoesNotLockOn()
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();
            var target = new WorldEntity(0x9999, 2, EntityType.Monster) { Position = new Vector3(0f, 0f, 10f), IsSpawned = true };
            world.UpsertEntity(target);
            actionService.SetTarget(target);
            actionService.UiSettings.SetValue(Gordian.Engine.Ui.StockUiSettingKey.AutoLockOnEngage, 0);
            actionService.Combat!.Engage(target.ServerId, target.TargetIndex);
            Assert.False(actionService.IsLockedOn);
        }

        [Fact]
        public void ToggleLockOn_EngagedByServerWithNothingSelected_LocksOntoTheFight()
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();
            var target = new WorldEntity(0x9999, 2, EntityType.Monster) { Position = new Vector3(0f, 0f, 10f), IsSpawned = true };
            world.UpsertEntity(target);
            actionService.UiSettings.SetValue(Gordian.Engine.Ui.StockUiSettingKey.AutoLockOnEngage, 0);
            actionService.Combat!.Engage(target.ServerId, target.TargetIndex);
            Assert.Null(actionService.CurrentTarget);

            actionService.ToggleLockOn();

            Assert.True(actionService.IsLockedOn);
            Assert.Same(target, actionService.CurrentTarget);
        }

        [Fact]
        public void FromJson_ProfileWithoutLockOnKeys_RemainsUnbound()
        {
            var p = InputProfile.CreateCompact();
            p.Bindings.Remove(InputAction.ToggleLockOn);
            var loaded = InputProfile.FromJson(p.SaveToJson());
            Assert.False(loaded.TryGetAction(new InputChord(GordianKey.T), out _));
            Assert.False(loaded.TryGetAction(new InputChord(GordianKey.NumPadMultiply), out _));
        }

        [Fact]
        public void Update_WhenTriggeringToggleLockOn_TogglesLockOn()
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();

            var target = new WorldEntity(0x9999, 2, EntityType.Monster)
            {
                Position = new Vector3(10f, 0f, 0f),
                IsSpawned = true
            };
            world.UpsertEntity(target);

            actionService.SetTarget(target);
            Assert.False(actionService.IsLockedOn);

            // Press T (ToggleLockOn)
            input.SetKeyDown(GordianKey.T);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(actionService.IsLockedOn);

            // Release and press again
            input.SetKeyUp(GordianKey.T);
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(GordianKey.T);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(actionService.IsLockedOn);
        }

        [Fact]
        public void Update_WhenCancelTriggeredWhileLockedOn_DoesNothing()
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();

            var target = new WorldEntity(0x9999, 2, EntityType.Monster)
            {
                Position = new Vector3(10f, 0f, 0f),
                IsSpawned = true
            };
            world.UpsertEntity(target);

            actionService.SetTarget(target);
            actionService.SetLockOn(true);

            // While locked on, Cancel leaves both the target and the lock alone (retail; the lock-on key releases it).
            input.SetKeyDown(GordianKey.Escape);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Same(target, actionService.CurrentTarget);
            Assert.True(actionService.IsLockedOn);

            // Released, Cancel clears the target as usual.
            actionService.SetLockOn(false);
            input.SetKeyUp(GordianKey.Escape);
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(GordianKey.Escape);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Null(actionService.CurrentTarget);
        }

        [Fact]
        public void Update_WhenLocalPlayerSpeedIsSetToMount_MovesAtMountSpeed()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            player.SetSpeed(80); // Mount speed: 80 => 8.0 yalms/sec

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(80, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 7.99f, 8.01f);
        }

        [Fact]
        public void Update_WhenSpeedMultiplierApplied_ScalesRunSpeed()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.SpeedMultiplier = 1.5f; // 50 * 1.5 = 75 => 7.5 yalms/sec

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(75, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 7.49f, 7.51f);
        }

        [Fact]
        public void Update_WhenSpeedOverrideApplied_OverridesRunSpeed()
        {
            var (controller, input, world, player, localEnt) = CreateTestHarness();

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;
            controller.SpeedOverride = 100; // 10.0 yalms/sec

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0));

            Assert.Equal(100, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 9.99f, 10.01f);
        }

        [Fact]
        public void Update_WhenSpeedOverrideRestricted_IgnoresSpeedTampering()
        {
            var (controller, input, world, player, localEnt, actionService) = CreateTestHarnessWithActionService();

            actionService.Profile.Restrict(FeatureRestrictions.SpeedOverride);
            controller.SpeedMultiplier = 2.0f;
            controller.SpeedOverride = 120;

            localEnt.Direction = 0;
            localEnt.Position = Vector3.Zero;

            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromSeconds(1.0));

            // Must strictly adhere to base server speed (50) when SpeedOverride is restricted
            Assert.Equal(50, localEnt.Speed);
            Assert.InRange(localEnt.Position.X, 4.99f, 5.01f);
        }

        /// <summary>A profile with no saved zoom starts two wheel notches further out than the old 6.0 (#550).</summary>
        [Fact]
        public void CameraZoom_DefaultsToTwoNotchesOut()
        {
            var (controller, _, _, _, _) = CreateTestHarness();
            Assert.Equal(8.0f, PlayerLocomotionController.DefaultCameraDistance);
            Assert.Equal(6.0f + (2 * controller.Profile.MouseWheelZoomStep), controller.CameraDistance);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(8.0f, controller.EffectiveCameraDistance);
            controller.RestoreZoom(null);
            Assert.Equal(8.0f, controller.CameraDistance);
        }

        /// <summary>A run of wheel notches is reported once, after the zoom has stayed put for the save delay (#550).</summary>
        [Fact]
        public void CameraZoom_SettledZoomIsReportedOnce()
        {
            var (controller, input, _, _, _) = CreateTestHarness();
            var saved = new System.Collections.Generic.List<Gordian.Core.Profiles.CameraZoom>();
            controller.ZoomSettled += saved.Add;
            for (int notch = 0; notch < 3; notch++)
            {
                input.AddMouseWheel(-1f); // three notches out
                controller.Update(TimeSpan.FromMilliseconds(100));
            }
            Assert.Equal(11.0f, controller.CameraDistance, 3);
            Assert.Empty(saved);
            for (int i = 0; i < 15; i++) controller.Update(TimeSpan.FromMilliseconds(100));
            var only = Assert.Single(saved);
            Assert.Equal(11.0f, only.Distance, 3);
            Assert.False(only.FirstPerson);
        }

        /// <summary>Zooming into first person saves first person (#550).</summary>
        [Fact]
        public void CameraZoom_FirstPersonIsSaved()
        {
            var (controller, input, _, _, _) = CreateTestHarness();
            Gordian.Core.Profiles.CameraZoom? saved = null;
            controller.ZoomSettled += z => saved = z;
            controller.RestoreZoom(new Gordian.Core.Profiles.CameraZoom { Distance = 2.0f });
            input.AddMouseWheel(1f);
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.AddMouseWheel(1f);
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.Equal(CameraMode.FirstPerson, controller.CameraMode);
            for (int i = 0; i < 15; i++) controller.Update(TimeSpan.FromMilliseconds(100));
            Assert.NotNull(saved);
            Assert.True(saved!.FirstPerson);
        }

        /// <summary>The lock-on zoom only scales what is drawn: it is never the zoom that is saved (#550).</summary>
        [Fact]
        public void CameraZoom_LockOnZoomIsNotSaved()
        {
            var (controller, _, _, _, actionService, _) = EngagedHarness(lockOn: false);
            int reports = 0;
            controller.ZoomSettled += _ => reports++;
            actionService.ToggleLockOn();
            Assert.True(actionService.IsLockedOn);
            for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromMilliseconds(100));
            Assert.True(controller.EffectiveCameraDistance < PlayerLocomotionController.DefaultCameraDistance - 1f);
            Assert.Equal(PlayerLocomotionController.DefaultCameraDistance, controller.CurrentZoom.Distance);
            Assert.Equal(0, reports);
        }

        /// <summary>A saved zoom comes back as it was, third and first person, without being reported again (#550).</summary>
        [Theory]
        [InlineData(13.0f, false, 13.0f, CameraMode.ThirdPersonOrbital)]
        [InlineData(0.5f, true, 0.5f, CameraMode.FirstPerson)]
        [InlineData(9.0f, true, 9.0f, CameraMode.FirstPerson)] // switched by Change View: keeps the way-back distance
        [InlineData(1.2f, false, 2.0f, CameraMode.ThirdPersonOrbital)] // inside the first-person threshold
        [InlineData(99f, false, 30.0f, CameraMode.ThirdPersonOrbital)]
        public void CameraZoom_RestoreRoundTrip(float distance, bool firstPerson, float expectedDistance, CameraMode expectedMode)
        {
            var (first, input, _, _, _) = CreateTestHarness();
            first.RestoreZoom(new Gordian.Core.Profiles.CameraZoom { Distance = distance, FirstPerson = firstPerson });
            var saved = first.CurrentZoom;

            var (second, _, _, _, _) = CreateTestHarness();
            int reports = 0;
            second.ZoomSettled += _ => reports++;
            second.RestoreZoom(saved);
            Assert.Equal(expectedDistance, second.CameraDistance);
            Assert.Equal(expectedMode, second.CameraMode);
            Assert.Equal(saved, second.CurrentZoom);
            for (int i = 0; i < 15; i++) second.Update(TimeSpan.FromMilliseconds(100));
            Assert.Equal(0, reports);
        }

        /// <summary>The free camera saves the zoom of the view it was entered from (#550).</summary>
        [Fact]
        public void CameraZoom_FreeCameraKeepsTheViewItCameFrom()
        {
            var (controller, _, _, _, _) = CreateTestHarness();
            controller.RestoreZoom(new Gordian.Core.Profiles.CameraZoom { Distance = 10f, FirstPerson = true });
            controller.ToggleCameraMode(); // first person -> free camera
            Assert.Equal(CameraMode.FreeCam, controller.CameraMode);
            Assert.True(controller.CurrentZoom.FirstPerson);
            Assert.Equal(10f, controller.CurrentZoom.Distance);
        }
    
        /// <summary>
        /// The view hands the free camera its entry look (#551); the controller reports it at once and flies along it from
        /// the next tick. Outside the free camera it is ignored.
        /// </summary>
        [Fact]
        public void BeginFreeCam_SetsTheFreeCameraLook()
        {
            var (controller, input, _, _, _) = CreateTestHarness();
            controller.BeginFreeCam(30f, 100f);
            Assert.Equal((controller.CameraPitch, controller.CameraYaw), controller.FreeCamLook);

            controller.ToggleFreeCam();
            controller.BeginFreeCam(30f, 100f);
            Assert.Equal((30f, 100f), controller.FreeCamLook);
            input.SetKeyDown(GordianKey.W);
            var before = controller.Camera.Position;
            controller.Update(TimeSpan.FromMilliseconds(100));
            Assert.Equal(30f, controller.CameraPitch, 3);
            Assert.Equal(100f, controller.CameraYaw, 3);
            var moved = Vector3.Normalize(controller.Camera.Position - before);
            Assert.True(Vector3.Dot(moved, ViewportCamera.FreeCamForward(30f, 100f)) > 0.999f);

            controller.ToggleFreeCam(); // leaving drops a look not yet taken
            controller.BeginFreeCam(-10f, 5f);
            Assert.Equal((controller.CameraPitch, controller.CameraYaw), controller.FreeCamLook);
        }
        /// <summary>
        /// The lock-on view aims at the target where it is drawn now, not where the last input tick saw it (#547): a mob's
        /// position is played back every frame, between the ticks.
        /// </summary>
        [Fact]
        public void LockOnAim_FollowsTheTargetsLivePosition()
        {
            var (controller, _, _, _, _, mob) = EngagedHarness(lockOn: true);
            for (int i = 0; i < 20; i++) controller.Update(TimeSpan.FromMilliseconds(16));
            mob.Position = new Vector3(3f, 0f, 11f); // moved by playback since the tick
            var camera = new ViewportCamera();
            controller.ApplyLockOnAim(camera);
            Assert.Equal(new Vector3(-3f, 0f, 11f), camera.AimPoint);
            Assert.True(camera.AimBlend > 0.99f);
        }

        /// <summary>Strafing round a locked-on target carries the camera along the arc's edge.</summary>
        [Fact]
        public void LockOnArc_CarriesTheCamera()
        {
            var (before, after) = LockOnStrafeYaw(posed: false);
            Assert.NotEqual(before, after);
        }

        /// <summary>A /campose pose (#766) holds the camera: the arc does not carry it.</summary>
        [Fact]
        public void LockOnArc_DoesNotCarryAPosedCamera()
        {
            var (before, after) = LockOnStrafeYaw(posed: true);
            Assert.Equal(before, after);
        }

        /// <summary>The camera yaw before and after strafing right round a locked-on mob 10 yalms north for 2 s.</summary>
        private (float Before, float After) LockOnStrafeYaw(bool posed)
        {
            var (controller, input, _, _, _, _) = EngagedHarness(lockOn: true);
            controller.CameraYaw = NorthYaw;
            controller.Update(TimeSpan.FromMilliseconds(16));
            float before = controller.CameraYaw;
            if (posed) controller.CameraOverride.Look(Vector3.Zero, Vector3.UnitZ, 0f);
            input.SetKeyDown(GordianKey.D);
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromMilliseconds(33));
            return (before, controller.CameraYaw);
        }

        /// <summary>
        /// Locked on and strafing round a mob that moves (#547), with input ticks of 16 ms and an occasional 31 ms, drawn at
        /// 144 fps through the viewport's path (tick smoothers, orbit camera, lock-on aim): the view turns at an even rate.
        /// The aim at the tick's sample of the target and a render delay that jumped with the tick intervals made the view
        /// yaw rate jump from frame to frame.
        /// </summary>
        [Fact]
        public void LockOnCircling_ViewTurnsEvenly()
        {
            var (controller, input, _, me, _, mob) = EngagedHarness(lockOn: true);
            controller.CameraDistance = 8f;
            input.SetKeyDown(GordianKey.D); // strafe right round the mob
            var camera = new ViewportCamera();
            var playerSmoother = new TickPositionSmoother();
            var orbitSmoother = new TickPositionSmoother(snapDistance: 120.0f);
            double tickTime = 0.0, nextTick = 0.0;
            int tick = 0;
            float unwrappedYaw = controller.CameraYaw, lastRawYaw = controller.CameraYaw;
            float? lastHeading = null, lastRate = null;
            float largestRateChange = 0f;
            const double frame = 1.0 / 144.0;
            for (int f = 0; f < 144 * 3; f++)
            {
                double now = f * frame;
                mob.Position += new Vector3(1.5f * (float)frame, 0f, 0f); // the mob drifts, played back every frame
                while (nextTick <= now)
                {
                    double interval = ++tick % 12 == 0 ? 0.031 : 0.016;
                    controller.Update(TimeSpan.FromSeconds(nextTick - tickTime));
                    tickTime = nextTick;
                    nextTick += interval;
                }

                float yawStep = controller.CameraYaw - lastRawYaw;
                yawStep -= 360f * MathF.Round(yawStep / 360f);
                unwrappedYaw += yawStep;
                lastRawYaw = controller.CameraYaw;
                var orbit = orbitSmoother.Update(new Vector3(unwrappedYaw, controller.CameraPitch, controller.EffectiveCameraDistance), tickTime, now);
                var player = playerSmoother.Update(me.Position, tickTime, now);
                camera.Mode = controller.Camera.Mode;
                controller.ApplyLockOnAim(camera);
                camera.Update(new Vector3(-player.X, -player.Y, player.Z), orbit.Y, orbit.X, orbit.Z, 16f / 9f, (float)frame);

                var view = camera.Forward;
                float heading = MathF.Atan2(view.Z, view.X) * (180f / MathF.PI);
                if (lastHeading is { } previous)
                {
                    float turned = heading - previous;
                    turned -= 360f * MathF.Round(turned / 360f);
                    float rate = turned / (float)frame;
                    if (f > 144 && lastRate is { } lr) largestRateChange = MathF.Max(largestRateChange, MathF.Abs(rate - lr));
                    lastRate = rate;
                }
                lastHeading = heading;
            }

            Assert.True(Vector3.Distance(me.Position, Vector3.Zero) > 5f, "the player moved round the mob");
            // Degrees per second, frame to frame: 57.8 before #547 (a 0.4 degree jolt in a frame), 7.3 after (the turn of a
            // path drawn straight between ticks).
            Assert.True(largestRateChange < 12f, $"view yaw rate jumped by {largestRateChange:F1} degrees/s between frames");
        }
        /// <summary>
        /// Locked on with the camera riding the arc limit (#547 round 2: "at the edge of the camera angle while strafing"):
        /// pushed to the limit, then strafing so the target drags the camera along. Drawn at 144 fps through the viewport's
        /// path (the published tick, tick smoothers, orbit camera, lock-on aim), the view turns evenly, the character moves
        /// evenly across the screen and the model turns evenly. The heading kept only as the wire byte (1.4 degree steps)
        /// made the strafe run a polygon and the facing step unevenly from tick to tick.
        /// </summary>
        [Theory]
        [InlineData(GordianKey.A, GordianKey.L)]
        [InlineData(GordianKey.D, GordianKey.J)]
        [InlineData(GordianKey.S, GordianKey.L)]
        public void LockOnAtTheArcLimit_StrafingStaysSmooth(GordianKey strafe, GordianKey pushCamera)
        {
            var (controller, input, _, me, _, mob) = EngagedHarness(lockOn: true);
            controller.CameraDistance = 8f;
            controller.CameraYaw = NorthYaw;
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(pushCamera);
            for (int i = 0; i < 60; i++) controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyUp(pushCamera);
            controller.Update(TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(strafe);

            var camera = new ViewportCamera();
            var playerSmoother = new TickPositionSmoother();
            var orbitSmoother = new TickPositionSmoother(snapDistance: 120.0f);
            var headingSmoother = new TickPositionSmoother(snapDistance: 1000.0f);
            double tickTime = 0.0, nextTick = 0.0;
            int tick = 0;
            float unwrappedYaw = controller.CameraYaw, lastRawYaw = controller.CameraYaw;
            float unwrappedHeading = controller.LastTick!.PlayerHeadingRadians, lastRawHeading = unwrappedHeading;
            float? lastView = null, lastViewRate = null, lastScreenX = null, lastScreenStep = null, lastHeading = null, lastHeadingRate = null;
            float viewRateJump = 0f, screenJump = 0f, headingRateJump = 0f;
            const double frame = 1.0 / 144.0;
            for (int f = 0; f < 144 * 3; f++)
            {
                double now = f * frame;
                while (nextTick <= now)
                {
                    double interval = ++tick % 12 == 0 ? 0.031 : 0.016;
                    controller.Update(TimeSpan.FromSeconds(Math.Max(nextTick - tickTime, 0.016)));
                    tickTime = nextTick;
                    nextTick += interval;
                }

                var last = controller.LastTick!;
                float yawStep = last.CameraYaw - lastRawYaw;
                yawStep -= 360f * MathF.Round(yawStep / 360f);
                unwrappedYaw += yawStep;
                lastRawYaw = last.CameraYaw;
                float headingStep = last.PlayerHeadingRadians - lastRawHeading;
                headingStep -= MathF.Tau * MathF.Round(headingStep / MathF.Tau);
                unwrappedHeading += headingStep;
                lastRawHeading = last.PlayerHeadingRadians;

                var orbit = orbitSmoother.Update(new Vector3(unwrappedYaw, last.CameraPitch, last.CameraDistance), tickTime, now);
                var player = playerSmoother.Update(last.PlayerPosition, tickTime, now);
                float heading = headingSmoother.Update(new Vector3(unwrappedHeading, 0f, 0f), tickTime, now).X;
                camera.Mode = controller.Camera.Mode;
                controller.ApplyLockOnAim(camera);
                var shown = new Vector3(-player.X, -player.Y, player.Z);
                camera.Update(shown, orbit.Y, orbit.X, orbit.Z, 16f / 9f, (float)frame);

                var view = camera.Forward;
                float viewHeading = MathF.Atan2(view.Z, view.X) * (180f / MathF.PI);
                var clip = Vector4.Transform(new Vector4(shown + new Vector3(0f, -1f, 0f), 1f), camera.ViewProjectionMatrix);
                float screenX = clip.X / clip.W;
                if (f > 144)
                {
                    if (lastView is { } lv)
                    {
                        float turned = viewHeading - lv;
                        turned -= 360f * MathF.Round(turned / 360f);
                        float rate = turned / (float)frame;
                        if (lastViewRate is { } lr) viewRateJump = MathF.Max(viewRateJump, MathF.Abs(rate - lr));
                        lastViewRate = rate;
                    }
                    if (lastScreenX is { } lx)
                    {
                        float step = screenX - lx;
                        if (lastScreenStep is { } ls) screenJump = MathF.Max(screenJump, MathF.Abs(step - ls));
                        lastScreenStep = step;
                    }
                    if (lastHeading is { } lh)
                    {
                        float rate = (heading - lh) * (180f / MathF.PI) / (float)frame;
                        if (lastHeadingRate is { } lr) headingRateJump = MathF.Max(headingRateJump, MathF.Abs(rate - lr));
                        lastHeadingRate = rate;
                    }
                }
                lastView = viewHeading;
                lastScreenX = screenX;
                lastHeading = heading;
            }

            var toMob = mob.Position - me.Position;
            float line = WorldEntity.HeadingOf(toMob.X, toMob.Z) * (180f / MathF.PI);
            float diff = ((controller.CameraYaw - line + 540f) % 360f) - 180f;
            float limit = diff > 0 ? PlayerLocomotionController.LockOnCameraArcRightDegrees : PlayerLocomotionController.LockOnCameraArcLeftDegrees;
            Assert.True(Math.Abs(Math.Abs(diff) - limit) < 1f, $"the camera rides the arc limit ({diff:F1} off the line, limit {limit})");
            Assert.True(viewRateJump < 6f, $"view yaw rate jumped by {viewRateJump:F2} degrees/s between frames");
            Assert.True(screenJump < 0.0015f, $"the character's screen step jumped by {screenJump:F5} between frames");
            Assert.True(headingRateJump < 20f, $"the model's turn rate jumped by {headingRateJump:F2} degrees/s between frames");
        }

        /// <summary>
        /// The heading is kept to full precision (#547 round 2): turning in small steps turns the player by exactly the
        /// steps taken, where reading the wire byte back each tick rounded every step to 1.4 degrees. The wire byte
        /// still follows it, and a heading set from outside (a server placement) is taken up.
        /// </summary>
        [Fact]
        public void LocalHeading_KeepsFullPrecisionAndFollowsTheWireByte()
        {
            var (controller, input, _, me, _, mob) = EngagedHarness(lockOn: true);
            input.SetKeyDown(GordianKey.A); // strafing faces the target after every step
            for (int i = 0; i < 120; i++)
            {
                controller.Update(TimeSpan.FromMilliseconds(16));
                float expected = WorldEntity.HeadingOf(mob.Position.X - me.Position.X, mob.Position.Z - me.Position.Z);
                if (i < 30) continue; // turning to face it first
                float off = MathF.Abs(MathF.IEEERemainder(controller.LastTick!.PlayerHeadingRadians - expected, MathF.Tau));
                Assert.True(off < 0.002f, $"tick {i}: heading {off} rad off the target line (a wire step is {MathF.Tau / 256f})");
                Assert.Equal(WorldEntity.DirectionFromRadians(controller.LastTick!.PlayerHeadingRadians), me.Direction);
            }
            input.SetKeyUp(GordianKey.A);

            me.Direction = 128; // set from outside
            controller.Update(TimeSpan.FromMilliseconds(1));
            Assert.InRange(controller.LastTick!.PlayerHeadingRadians, MathF.PI - 0.1f, MathF.PI + 0.1f);
        }

        /// <summary>The published tick carries the position, heading and orbit the tick left, with the tick's time (#547 round 2).</summary>
        [Fact]
        public void LastTick_IsPublishedWhenTheTickEnds()
        {
            var (controller, input, _, _, me) = CreateTestHarness();
            Assert.Null(controller.LastTick);
            input.SetKeyDown(GordianKey.W);
            controller.Update(TimeSpan.FromMilliseconds(16));
            var last = controller.LastTick!;
            Assert.Equal(controller.LastUpdateTimestamp, last.Timestamp);
            Assert.Equal(me.ServerId, last.PlayerServerId);
            Assert.Equal(me.Position, last.PlayerPosition);
            Assert.Equal(controller.CameraYaw, last.CameraYaw);
            Assert.Equal(controller.CameraPitch, last.CameraPitch);
            Assert.Equal(controller.EffectiveCameraDistance, last.CameraDistance);
        }

        /// <summary>
        /// #1029, #1030: with the Map window open the keypad's turn key pans the map (retail) and leaves the Map list's cursor
        /// where it is; the character stays put.
        /// </summary>
        [Fact]
        public void MapWindow_TakesTheKeypadsMovementKeys_ToPan()
        {
            var (controller, input, _, _, _, actionService) = CreateTestHarnessWithActionService();
            controller.Profile.Bind(InputAction.TurnRight, new InputChord(GordianKey.NumPad6));
            var menus = actionService.Menus;
            menus.Library = UiResourceLibrary.FromDefinitions(new[]
            {
                Ui.StockUiMapTests.List(Engine.Ui.StockUiMenuEntries.MainMenu, 12),
                Ui.StockUiMapTests.List(Engine.Ui.StockUiMap.MenuName, 1, 2, 3),
            });
            menus.CurrentZone = () => 50; // Aht Urhgan Whitegate has maps
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(menus.OpenMainMenu());
            menus.Top!.SelectedButtonId = 12;
            menus.Activate();
            var map = menus.MapWindow!;
            int selected = map.SelectedButtonId;
            float x = map.MapCenterX;

            input.SetKeyDown(GordianKey.NumPad6);
            controller.Update(TimeSpan.FromMilliseconds(100));
            controller.Update(TimeSpan.FromMilliseconds(100));

            Assert.True(map.MapCenterX > x, $"map centre {map.MapCenterX} from {x}");
            Assert.Equal(selected, map.SelectedButtonId);
        }

        /// <summary>
        /// #1039: with the main menu open, holding keypad 2 walks the character back and leaves the menu's cursor where it
        /// was, as retail does; a saved profile's keypad menu binding doesn't change that.
        /// </summary>
        [Fact]
        public void MainMenu_KeypadMovementWalks_AndLeavesTheCursor()
        {
            var (controller, input, _, _, me, actionService) = CreateTestHarnessWithActionService();
            controller.Profile.Bind(InputAction.MoveBackward, new InputChord(GordianKey.NumPad2));
            controller.Profile.Bind(InputAction.MenuDown, new InputChord(GordianKey.NumPad2));
            var menus = actionService.Menus;
            menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            controller.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(menus.OpenMainMenu());
            int selected = menus.Top!.SelectedButtonId;
            var start = me.Position;

            input.SetKeyDown(GordianKey.NumPad2);
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromMilliseconds(50));

            Assert.True(menus.IsOpen);
            Assert.Equal(selected, menus.Top!.SelectedButtonId);
            Assert.True(Vector3.Distance(start, me.Position) > 0.5f, $"moved {Vector3.Distance(start, me.Position)}");
        }
    }
}

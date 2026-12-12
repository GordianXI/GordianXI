// tests/Gordian.Engine.Tests/Actions/EventCommandRefusalTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    /// <summary>
    /// Commands while an event runs (#1043): retail refuses most with "You cannot use that command at this time." and
    /// sends nothing, but takes chat, <c>/echo</c>, <c>/random</c> and <c>/macro</c> (retail client under Ashita on
    /// LandSandBoat, 2026-12-11, Keturah's question in Bastok Mines open).
    /// </summary>
    public class EventCommandRefusalTests
    {
        private const uint PlayerId = 0x01020304;

        private sealed class Harness
        {
            public readonly LocalPlayerState Player = new() { ServerId = PlayerId };
            public readonly WorldState World = new();
            public readonly ProgressionState Progression = new();
            public readonly List<byte[]> Sent = new();
            public readonly PlayerActionService Actions;

            public Harness()
            {
                var profile = new SessionProfile();
                Task Capture(ReadOnlyMemory<byte> chunk, bool urgent)
                {
                    lock (Sent) Sent.Add(chunk.ToArray());
                    return Task.CompletedTask;
                }
                Actions = new PlayerActionService(profile, World, Player,
                    new CombatPacketModule(new CombatState(), Player, Capture),
                    new ChatPacketModule(Capture),
                    new PartyPacketModule(new PartyState(), Capture),
                    new EntityPacketModule(World, Player, Capture),
                    new LifecyclePacketModule(profile, Capture),
                    Capture);
                Actions.ProgressionModule = new ProgressionPacketModule(Progression, Player, Capture);
                Actions.CommandModule = new PlayerCommandPacketModule(new PlayerCommandState(), World, Capture);
                World.UpsertEntity(new WorldEntity(PlayerId, 10, EntityType.Player) { Name = "Tester", Position = Vector3.Zero });
                World.UpsertEntity(new WorldEntity(0x02020202, 25, EntityType.Monster) { Name = "Forest_Hare", Position = new Vector3(3, 0, 0), Hpp = 100 });
            }

            public void StartEvent() => Progression.StartEvent(0x010EA0AB, 171, 546, 546, 0);

            public int SentCount
            {
                get { lock (Sent) return Sent.Count; }
            }
        }

        [Theory]
        [InlineData("/check Forest_Hare")]
        [InlineData("/wave")]
        [InlineData("/target Forest_Hare")]
        [InlineData("/lockon")]
        [InlineData("/attack Forest_Hare")]
        [InlineData("/attackoff")]
        [InlineData("/ma \"Cure\" <me>")]
        [InlineData("/ja \"Provoke\" <me>")]
        [InlineData("/lockstyle")]
        [InlineData("/blockaid")]
        [InlineData("/clock")]
        [InlineData("/autotarget")]
        [InlineData("/heal")]
        [InlineData("/sit")]
        [InlineData("/sea all")]
        [InlineData("/recast Provoke")]
        [InlineData("/pcmd leave")]
        [InlineData("/invite")]
        [InlineData("/help")]
        public async Task DuringAnEvent_RefusesTheCommandAsRetailDoes(string line)
        {
            var h = new Harness();
            h.StartEvent();

            var result = await h.Actions.ExecuteCommandAsync(line);

            Assert.Equal((PlayerActionResultKind.Error, PlayerActionService.EventRefusal), (result.Kind, result.Message));
            Assert.Equal(0, h.SentCount);
        }

        [Theory]
        [InlineData("hello")]
        [InlineData("/sh hello")]
        [InlineData("/p hello")]
        [InlineData("/l hello")]
        [InlineData("/tell Someone hello")]
        [InlineData("!pos")]
        public async Task DuringAnEvent_StillSendsTheLinesRetailTakes(string line)
        {
            var h = new Harness();
            h.StartEvent();

            var result = await h.Actions.ExecuteCommandAsync(line);

            Assert.NotEqual(PlayerActionService.EventRefusal, result.Message);
            Assert.Equal(1, h.SentCount);
        }

        [Theory]
        [InlineData("/echo hello")]
        [InlineData("/random")]
        [InlineData("/macro set 5")]
        [InlineData("/pos")]
        [InlineData("/foo")]
        public async Task DuringAnEvent_KeepsTheClientCommandsRetailTakes(string line)
        {
            var h = new Harness();
            h.StartEvent();

            var result = await h.Actions.ExecuteCommandAsync(line);

            Assert.NotEqual(PlayerActionService.EventRefusal, result.Message);
        }

        [Fact]
        public async Task AfterTheEventEnds_TheCommandRunsAgain()
        {
            var h = new Harness();
            h.StartEvent();
            Assert.Equal(PlayerActionService.EventRefusal, (await h.Actions.ExecuteCommandAsync("/clock")).Message);

            h.Progression.EndEvent();

            Assert.NotEqual(PlayerActionService.EventRefusal, (await h.Actions.ExecuteCommandAsync("/clock")).Message);
        }

        [Fact]
        public async Task DuringAnEvent_TheHealAndLockOnKeysDoNothing()
        {
            // Retail with Keturah's question open (local LSB with a packet log, 2026-12-11): H, NumPad * and T printed and
            // sent nothing.
            var h = new Harness();
            h.Actions.UiVisibility.Hide("test", StockUiElement.Menus);
            var errors = new List<string>();
            h.Actions.Menus.ErrorPosted += errors.Add;
            var input = new InputState();
            var controller = new PlayerLocomotionController(input, KeyboardLayout.Catalog(KeyboardMode.Full), h.World, h.Player, h.Actions);
            void Press(params GordianKey[] keys)
            {
                foreach (var key in keys) input.SetKeyDown(key);
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
                foreach (var key in keys) input.SetKeyUp(key);
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            }

            h.StartEvent();
            Press(GordianKey.LeftCtrl, GordianKey.H);
            Press(GordianKey.NumPadMultiply);
            await Task.Delay(100);
            Assert.Equal(0, h.SentCount);
            Assert.Empty(errors);
            Assert.False(h.Actions.IsLockedOn);

            h.Progression.EndEvent();
            Press(GordianKey.LeftCtrl, GordianKey.H);
            for (int i = 0; i < 100 && h.SentCount == 0; i++) await Task.Delay(10);
            Assert.Equal(1, h.SentCount);
        }

        [Fact]
        public async Task Unconscious_TakesPrecedenceOverTheEvent()
        {
            var h = new Harness();
            h.StartEvent();
            var status = new byte[0x60];
            status[44] = LocalPlayerState.StatusDead;
            h.Player.UpdateFromCharStatus(new S2C_0x037_CharStatus(status));

            Assert.Equal(PlayerActionService.UnconsciousRefusal, (await h.Actions.ExecuteCommandAsync("/clock")).Message);
        }
    }
}

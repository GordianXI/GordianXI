// tests/Gordian.Engine.Tests/Events/ChocoboOpcodeTests.cs
using System;
using System.Linq;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Gordian.Engine.Animation;
using Gordian.Engine.Events;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Opcode 0x7E <c>CodeCHOCOBO</c> (#1034): the chocobo stables' rental events (Southern San d'Oria 230 event 599) seat the
    /// player on a chocobo with subs 1 and 2 for the ride out of town.
    /// </summary>
    public class ChocoboOpcodeTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint Keeper = 0x010E6001;
        private const uint Player = 0x7FFFFFF0;
        private const uint Absent = 0x010E6FFF;

        private static byte[] U32(uint value) => BitConverter.GetBytes(value);

        private static byte[] Chocobo(byte sub, uint actor, params byte[] rest) =>
            new byte[] { 0x7E, sub }.Concat(U32(actor)).Concat(rest).ToArray();

        private static EventVm Make(byte[] code, RecordingHost host, uint[]? references = null)
        {
            var block = new EventBlock(Keeper, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 100 }, references ?? Array.Empty<uint>(), code);
            return new EventVm(block, 100, new EventWorkZone(), host, Keeper, 1);
        }

        [Fact]
        public void Sub1_SeatsThePlayerOnAChocobo_Sub2ThenPasses_EachYieldingAFrame()
        {
            // The rental's pair, then the end.
            var code = Chocobo(1, Player).Concat(Chocobo(2, Player)).Concat(new byte[] { 0x21 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host);

            vm.Tick(Frame);
            Assert.Equal((0u, (MountAppearance?)new MountAppearance(MountKind.Chocobo, 0)), Assert.Single(host.Mounts));
            Assert.False(vm.IsFinished);
            vm.Tick(Frame); // sub 2: the mount is drawn as soon as it is set
            Assert.False(vm.IsFinished);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Single(host.Mounts);
            Assert.DoesNotContain((byte)0x7E, host.Skipped);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(5)]
        [InlineData(8)]
        public void Subs0_5_8_GiveTheActorBackTheServersMount(byte sub)
        {
            var host = new RecordingHost();
            Make(Chocobo(sub, Keeper).Concat(new byte[] { 0x21 }).ToArray(), host).Tick(Frame);
            Assert.Equal((Keeper, (MountAppearance?)null), Assert.Single(host.Mounts));
        }

        [Fact]
        public void Sub7_SeatsTheActorOnTheMountOfTheWorkValue()
        {
            // 7E 07 actor work(ref 0 = mount 1, the raptor).
            var host = new RecordingHost();
            var code = Chocobo(7, Keeper, 0x00, 0x80).Concat(new byte[] { 0x21 }).ToArray();
            Make(code, host, new uint[] { 1 }).Tick(Frame);
            var mount = Assert.Single(host.Mounts).Mount;
            Assert.Equal(MountKind.Mount, mount?.Kind);
            Assert.Equal((byte)1, mount?.MountId);
        }

        [Fact]
        public void AnActorNotInTheZone_IsPassedOverWithoutAYield()
        {
            var host = new RecordingHost();
            var vm = Make(Chocobo(1, Absent).Concat(new byte[] { 0x21 }).ToArray(), host);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Mounts);
        }

        [Fact]
        public void Subs3And6_AreSteppedOver_Sub4DoesNothing()
        {
            var host = new RecordingHost();
            var code = Chocobo(3, Keeper, new byte[10]).Concat(Chocobo(6, Keeper, new byte[12])).Concat(Chocobo(4, Keeper))
                .Concat(new byte[] { 0x21 }).ToArray();
            var vm = Make(code, host);
            for (int i = 0; i < 5 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Mounts);
            Assert.Equal(new byte[] { 0x7E, 0x7E }, host.Skipped);
        }

        [Fact]
        public void Controller_RidesForTheEvent_ThenTheServersMountComesBack()
        {
            // The keeper's script: 7E 01 player ; 7E 02 player ; wait 5 ; 00.
            var code = Chocobo(1, Player).Concat(Chocobo(2, Player)).Concat(new byte[] { 0x1C, 0x00, 0x80, 0x00 }).ToArray();
            var script = EventDatBuilder.Build((Keeper, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 5 }, code));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden");
            parser.World.UpsertEntity(new WorldEntity(Keeper, (ushort)(Keeper & 0x3FF), EntityType.Npc));
            const uint PlayerId = 0x00012345;
            parser.LocalPlayer.ServerId = PlayerId;
            var player = new PlayerEntity(PlayerId, 0x400) { IsSpawned = true };
            parser.World.UpsertEntity(player);
            Assert.False(player.DrawnMount.IsMounted);

            parser.Progression.StartEvent(Keeper, 0x60, 0, 155, 0);
            for (int i = 0; i < 3; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.True(player.DrawnMount.RidesChocobo);
            Assert.False(player.Mount.IsMounted); // the server's mount is untouched
            Assert.True(MountTransitions.Observe(player, moving: true).RiderSeated);

            for (int i = 0; i < 60 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.Null(player.EventMount);
            Assert.False(player.DrawnMount.IsMounted);
            // The end is no dismount: nothing leaves, and the rider plays no knocked-off routine.
            Assert.Equal(MountFrame.None, MountTransitions.Observe(player, moving: false, isLocalPlayer: true));
            Assert.NotEqual(MountTransitions.KnockedOffRoutine, player.Animation.PeekQueuedRoutine());
            Assert.NotEqual(MountTransitions.KnockedOffRoutine, player.MountAnimation.PeekQueuedRoutine());
        }
    }
}

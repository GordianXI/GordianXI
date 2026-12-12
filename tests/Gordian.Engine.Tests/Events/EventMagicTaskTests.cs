// tests/Gordian.Engine.Tests/Events/EventMagicTaskTests.cs
using System.Collections.Generic;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Event opcode 0x73 as the controller plays it (#953): the spell animation it names goes to the session's S2C 0x03A
    /// playback as a type 0 (spell) magic scheduler from the first actor on the second.
    /// </summary>
    public class EventMagicTaskTests
    {
        private const uint FieldManual = 0x010642DD;
        private const uint Player = 0x00000007;

        private static (IEventVmHost Host, List<MagicSchedulerRequest> Played) Attached()
        {
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            parser.LocalPlayer.ServerId = Player;
            var controller = new EventDialogController();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Fathom");
            var played = new List<MagicSchedulerRequest>();
            controller.PlayMagic = played.Add;
            return (controller, played);
        }

        [Fact]
        public void StartMagicTask_PlaysTheSpellFromTheBookOnThePlayer()
        {
            var (host, played) = Attached();

            host.StartMagicTask(137, FieldManual, 0); // West Ronfaure 61: Reraise from the field manual on the buyer

            var request = Assert.Single(played);
            Assert.Equal(137, request.FileNumber);
            Assert.Equal(MagicSchedulerType.CastSpell, request.Type);
            Assert.Equal(FieldManual, request.CasterServerId);
            Assert.Equal(Player, request.TargetServerId);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(70000)]
        public void StartMagicTask_NoSpellAnimation_PlaysNothing(int animation)
        {
            var (host, played) = Attached();

            host.StartMagicTask(animation, FieldManual, Player);

            Assert.Empty(played);
        }
    }
}

// tests/Gordian.Engine.Tests/Events/EventDialogLogMarkTests.cs
using System;
using System.Linq;
using System.Text;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Engine.Tests.Resources;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Where the event line waiting for Confirm sits in the log (<see cref="EventDialogController.DialogLogMark"/> and
    /// <see cref="EventDialogController.DialogLogEnd"/>): only the event's own lines move it (#1360).
    /// </summary>
    public class EventDialogLogMarkTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint Actor = 0x010F0061;

        private static byte[] Prompted(string text) => Encoding.ASCII.GetBytes(text).Concat(new byte[] { 0x7F, 0x31, 0x00 }).ToArray();

        [Fact]
        public void AZoneMessageDuringTheWait_LeavesTheMarkOnTheEventsLine()
        {
            // 1D msg 0 ; 23 (wait for the page) ; 21 (end). Message 1 is the zone message.
            var code = new byte[] { 0x1D, 0x00, 0x80, 0x23, 0x21 };
            var script = EventDatBuilder.Build((Actor, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 0 }, code));
            var dialog = ZoneDialogTableTests.BuildDialogDat(Prompted("Good to see you."), Encoding.ASCII.GetBytes("Somebody caught a monster!"));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : id == ZoneDialogTable.GetFileId(0) ? dialog : null);
            var chat = new StockUiChat();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, chat, new StockUiMenuController(), () => "Gauge");
            parser.World.UpsertEntity(new WorldEntity(Actor, (ushort)(Actor & 0x3FF), EntityType.Npc) { Name = "Naji" });
            chat.Log.Add(new ChatLogLine(ChatLogChannel.Say, "An earlier line.", DateTime.UnixEpoch));

            parser.Progression.StartEvent(Actor, 0x61, 0, 155, 0);
            for (int i = 0; i < 60 && !controller.IsWaitingForConfirm; i++) controller.Tick(Frame);
            Assert.True(controller.IsWaitingForConfirm);
            Assert.Equal(1, controller.DialogLogMark.Window1);
            Assert.Equal(2, controller.DialogLogEnd.Window1);

            parser.Progression.PostDialogMessage(new DialogMessageInfo(1, 0, 0, HideName: true, 0, new int[8], string.Empty));
            controller.Tick(Frame);

            Assert.Equal(3, chat.Log.AddedCount(1));
            Assert.True(controller.IsWaitingForConfirm);
            Assert.Equal(1, controller.DialogLogMark.Window1); // the log's floor still holds the NPC's line
            Assert.Equal(2, controller.DialogLogEnd.Window1); // the arrow stays on it, one line up
        }

        [Fact]
        public void InTheMessageMode_TheMarksCloseOnTheLogsNewestLine()
        {
            // 67 x y (message mode: the line shows on the screen) ; 1D msg 0 ; 23 (wait for the line) ; 21 (end)
            var code = new byte[] { 0x67, 0x01, 0x80, 0x02, 0x80, 0x1D, 0x00, 0x80, 0x23, 0x21 };
            var script = EventDatBuilder.Build((Actor, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 0, 80, 340 }, code));
            var dialog = ZoneDialogTableTests.BuildDialogDat(Prompted("Halt!"));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : id == ZoneDialogTable.GetFileId(0) ? dialog : null);
            var chat = new StockUiChat();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, chat, new StockUiMenuController(), () => "Gauge");
            parser.World.UpsertEntity(new WorldEntity(Actor, (ushort)(Actor & 0x3FF), EntityType.Npc));
            chat.Log.Add(new ChatLogLine(ChatLogChannel.Dialog, "An earlier conversation.", DateTime.UnixEpoch));

            parser.Progression.StartEvent(Actor, 0x60, 0, 155, 0);
            for (int i = 0; i < 60 && !controller.IsWaitingForConfirm; i++) controller.Tick(Frame);
            Assert.True(controller.IsWaitingForConfirm);
            Assert.True(controller.IsCutsceneHud);

            // The earlier line holds no floor and carries no arrow.
            Assert.Equal(1, controller.DialogLogMark.Window1);
            Assert.Equal(controller.DialogLogMark, controller.DialogLogEnd);
        }
    }
}

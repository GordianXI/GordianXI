// tests/Gordian.Engine.Tests/Events/EventMessageModeTests.cs
using System;
using System.Linq;
using System.Text;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Engine.Tests.Resources;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// The event message mode (0x67) and the log it hides between the lines that wait for Confirm (#369, #780), and the
    /// event running on under an open chat line (#780).
    /// </summary>
    public class EventMessageModeTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint Actor = 0x010F0061;

        private static byte[] Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        [Fact]
        public void HidesLog_InTheMessageMode_ExceptWhileALineWaitsForConfirm()
        {
            // 67 x y (message mode) ; 1C 30 (wait 30 frames) ; 1D msg 0 ; 23 (wait for the line) ; 21 (end)
            var code = new byte[] { 0x67 }.Concat(Ref(1)).Concat(Ref(2))
                .Concat(new byte[] { 0x1C }).Concat(Ref(3))
                .Concat(new byte[] { 0x1D }).Concat(Ref(0))
                .Concat(new byte[] { 0x23, 0x21 }).ToArray();
            var script = EventDatBuilder.Build((Actor, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 0, 80, 340, 30 }, code));
            var dialog = ZoneDialogTableTests.BuildDialogDat(Encoding.ASCII.GetBytes("Halt!").Concat(new byte[] { 0x7F, 0x31, 0x00 }).ToArray());
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : id == ZoneDialogTable.GetFileId(0) ? dialog : null);
            var chat = new Gordian.Engine.Ui.StockUiChat();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, chat,
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden");
            parser.World.UpsertEntity(new WorldEntity(Actor, (ushort)(Actor & 0x3FF), EntityType.Npc));
            Assert.False(controller.HidesLog);

            parser.Progression.StartEvent(Actor, 0x60, 0, 155, 0);
            for (int i = 0; i < 5; i++) controller.Tick(Frame);
            Assert.True(controller.IsCutsceneHud);
            Assert.False(controller.IsWaitingForConfirm);
            Assert.True(controller.HidesLog); // between lines: no log, so no chat line either
            chat.Input.Open();
            Assert.False(controller.HidesLog); // a chat line already open keeps its log up
            chat.Input.Close();
            Assert.True(controller.HidesLog);

            for (int i = 0; i < 60 && !controller.IsWaitingForConfirm; i++) controller.Tick(Frame);
            Assert.True(controller.IsWaitingForConfirm);
            Assert.True(controller.IsCutsceneHud);
            Assert.False(controller.HidesLog); // the line waits for Confirm: the log shows (#369)

            controller.Confirm();
            for (int i = 0; i < 60 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.False(controller.HidesLog);
        }

        [Fact]
        public void EventTick_ContinuesWhileTheChatLineIsOpen()
        {
            // 1C 30 (wait 30 frames) ; 21 (end). Space opens the chat line during a dialog (#780); the event's waits,
            // timed lines and end must not stop while the player types.
            var code = new byte[] { 0x1C }.Concat(Ref(0)).Concat(new byte[] { 0x21 }).ToArray();
            var script = EventDatBuilder.Build((Actor, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 30 }, code));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var events = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            var chat = new Gordian.Engine.Ui.StockUiChat();
            events.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, chat,
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden");
            parser.World.UpsertEntity(new WorldEntity(Actor, (ushort)(Actor & 0x3FF), EntityType.Npc));
            var locomotion = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                Gordian.Engine.Input.InputProfile.CreateCompact(), parser.World, parser.LocalPlayer) { Chat = chat, Events = events };

            parser.Progression.StartEvent(Actor, 0x60, 0, 155, 0);
            events.Tick(Frame);
            locomotion.Update(Frame);
            Assert.True(events.IsActive);
            chat.Input.Open();
            // The game step, then the input tick, as the App runs them (#964).
            for (int i = 0; i < 90 && events.IsActive; i++)
            {
                events.Tick(Frame);
                locomotion.Update(Frame);
            }
            Assert.True(chat.Input.IsOpen);
            Assert.False(events.IsActive);
        }
    }
}

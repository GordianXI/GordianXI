// tests/Gordian.Engine.Tests/Events/EventPasswordTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// An event's password (#1321, opcode 0x71 subs 0x00-0x02): the window takes the text, C2S 0x060 carries it with the
    /// event's ids, and the script waits for the server's S2C 0x052 mode 3.
    /// </summary>
    public class EventPasswordTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint Actor = 0x010971E1;
        private const ushort ActIndex = 0x1E1;

        private sealed class Run
        {
            public required EventDialogController Controller { get; init; }
            public required Gordian.Core.Network.PacketParser Parser { get; init; }
            public required StockUiChat Chat { get; init; }
            public required List<byte[]> Sent { get; init; }

            public void Tick(int frames = 10)
            {
                for (int i = 0; i < frames; i++) Controller.Tick(Frame);
            }

            public byte[][] Passwords => Sent.Where(p => (p[0] | ((p[1] & 1) << 8)) == 0x060).ToArray();
            public bool Ended => Sent.Any(p => (p[0] | ((p[1] & 1) << 8)) == 0x05B);
        }

        /// <summary>Starts an event of 71 00 ; 71 01 ; 71 02 ; 21 (open, send, wait for the answer, end).</summary>
        private static Run Start()
        {
            var script = EventDatBuilder.Build((Actor, new ushort[] { 13 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0x71, 0x00, 0x71, 0x01, 0x71, 0x02, 0x21 }));
            var sent = new List<byte[]>();
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (packet, _) =>
            {
                sent.Add(packet.ToArray());
                return Task.CompletedTask;
            });
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            var chat = new StockUiChat();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, chat, new StockUiMenuController(), () => "Gauge");
            parser.World.UpsertEntity(new WorldEntity(Actor, ActIndex, EntityType.Npc));
            parser.Progression.StartEvent(Actor, ActIndex, 0, 13, 0);
            var run = new Run { Controller = controller, Parser = parser, Chat = chat, Sent = sent };
            run.Tick();
            Assert.True(chat.Input.IsPasswordEntry);
            return run;
        }

        [Theory]
        [InlineData(GordianKey.Enter)]
        [InlineData(GordianKey.Escape)] // retail sends the typed text on Escape too
        public void TheTextIsSent_AndTheScriptWaitsForTheAnswer(GordianKey key)
        {
            var run = Start();
            run.Chat.Input.InsertText("Buxu");
            run.Tick();
            Assert.Empty(run.Passwords);

            run.Chat.Input.HandleKey(key, InputModifiers.None);
            run.Tick();
            byte[] packet = Assert.Single(run.Passwords);
            Assert.Equal((Actor, ActIndex), (BitConverter.ToUInt32(packet, 4), BitConverter.ToUInt16(packet, 8)));
            Assert.Equal("Buxu", Encoding.ASCII.GetString(packet, 12, 16).TrimEnd('\0'));
            Assert.False(run.Ended);

            run.Parser.Progression.AcknowledgeEventUpdate(); // mode 1 is not the answer
            run.Tick();
            Assert.False(run.Ended);
            run.Parser.Progression.CancelEventInput(); // mode 3
            run.Tick();
            Assert.True(run.Ended);
            Assert.Single(run.Passwords);
        }

        [Fact]
        public void ZoningWhileTyping_ClosesTheWindowAndSendsNothing()
        {
            var run = Start();
            run.Chat.Input.InsertText("Bu");
            run.Parser.World.CurrentZoneId = 151;
            run.Tick();
            Assert.False(run.Chat.Input.IsOpen);
            Assert.Empty(run.Passwords);
        }
    }
}

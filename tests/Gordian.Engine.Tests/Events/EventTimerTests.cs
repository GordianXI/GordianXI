// tests/Gordian.Engine.Tests/Events/EventTimerTests.cs
using System;
using Gordian.Engine.Events;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>The event timer window (#1035): its count as the controller keeps it, and the text it shows.</summary>
    public class EventTimerTests
    {
        [Fact]
        public void Timer_CountsDownAtSixtyFramesASecond_NeverBelowZero_AndOpensOnce()
        {
            var controller = new EventDialogController();
            var host = (IEventVmHost)controller;
            Assert.Null(controller.EventTimerFrames);
            Assert.Equal(0, host.EventTimerFrames);

            host.OpenEventTimer(600); // the Rune Fencer quiz's ten seconds
            Assert.Equal(600, controller.EventTimerFrames);
            controller.Tick(TimeSpan.FromSeconds(1));
            Assert.Equal(540, host.EventTimerFrames);
            host.OpenEventTimer(60); // already open: 0xB4 sub 0x0A does nothing
            Assert.Equal(540, controller.EventTimerFrames);
            controller.Tick(TimeSpan.FromSeconds(10));
            Assert.Equal(0, controller.EventTimerFrames);

            host.CloseEventTimer();
            Assert.Null(controller.EventTimerFrames);
            Assert.Equal(0, host.EventTimerFrames);
        }

        [Fact]
        public void EventWindows_CloseWhenTheEventIsDropped()
        {
            // A timer or item window the script left open (0xB4 sub 0x0A, 0x93) goes with the event: here a zone change drops it.
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var info = new Gordian.Core.Resources.Ui.UiMenuDefinition
            {
                Name = StockUiShop.InfoMenu,
                Frame = new Gordian.Core.Resources.Ui.UiMenuFrame { X = 16, Y = 240, Width = 366, Height = 56 },
            };
            var menus = new StockUiMenuController { Library = Gordian.Core.Resources.Ui.UiResourceLibrary.FromDefinitions(new[] { info }) };
            var controller = new EventDialogController();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new StockUiChat(), menus, () => "Ledger");
            var host = (IEventVmHost)controller;
            host.OpenEventTimer(600);
            host.ShowItemInfo(4181);
            Assert.Equal(4181, menus.EventItemWindow!.DescribedItem);

            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), 0x0100_0001);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 230);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            controller.Tick(TimeSpan.FromSeconds(1.0 / 60));

            Assert.Null(controller.EventTimerFrames);
            Assert.Null(menus.EventItemWindow);
        }

        [Theory]
        [InlineData(600, "0:09")] // retail shows 0:09 as the window opens
        [InlineData(541, "0:09")]
        [InlineData(540, "0:08")]
        [InlineData(61, "0:01")]
        [InlineData(60, "0:00")] // 0:00 for the last second
        [InlineData(1, "0:00")]
        [InlineData(0, "0:00")]
        [InlineData(3661, "1:01")]
        public void Text_ShowsTheWholeSecondsBelowTheCount(int frames, string text) =>
            Assert.Equal(text, StockUiEventTimer.Text(frames));
    }
}

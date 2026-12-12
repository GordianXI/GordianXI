// tests/Gordian.Engine.Tests/Events/EventTimerOpcodeTests.cs
using System;
using System.Collections.Generic;
using Gordian.Engine.Events;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>Event opcodes 0xB4 subs 0x06 / 0x0A-0x0C (the event timer and pressing the query, #1035) and 0x93 (the item window, #1033).</summary>
    public class EventTimerOpcodeTests
    {
        private sealed class TimerHost : IEventVmHost
        {
            public List<string> Calls { get; } = new();
            public List<byte> Skipped { get; } = new();
            public int Frames { get; set; }

            public double PrintMessage(int messageId, EventSpeaker speaker, uint speakerServerId, ushort speakerIndex) => 0;
            public void OpenQuery(int messageId, int defaultIndex, uint hiddenMask) { }
            public int QueryResult => 0;
            public void CloseQuery() { }
            public void SendEventUpdate(uint endParameter) { }
            public void SendEventUpdateXzy(uint endParameter, float x, float y, float z, float heading) { }
            public bool ReceivePending => false;
            public void SetControlLock(bool locked) { }
            public bool EntityExists(uint serverId) => false;
            public int GetEntityValue(uint serverId, int key) => 0;
            public int GameTime => 0;
            public void OnSkippedOpcode(byte opcode, int pc) => Skipped.Add(opcode);

            public void ShowItemInfo(ushort itemId) => Calls.Add($"item {itemId}");
            public void OpenEventTimer(int frames) => Calls.Add($"open {frames}");
            public void CloseEventTimer() => Calls.Add("close");
            public int EventTimerFrames => Frames;
            public void PressQuery() => Calls.Add("press");
        }

        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);

        private static EventVm Make(byte[] code, TimerHost host, EventWorkZone zone, uint[]? references = null)
        {
            var block = new EventBlock(0x010E6001, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 100 }, references ?? Array.Empty<uint>(), code);
            return new EventVm(block, 100, zone, host, 0x010E6001, 1);
        }

        [Fact]
        public void B4_OpensReadsAndClosesTheTimer_EachSubYieldingAFrame()
        {
            // The Rune Fencer quiz's helper (Port Windurst event 889, entity 0x010F00F8): B4 0A ref0 (600) ; B4 0C zone[0] ;
            // B4 0B ; 00.
            var code = new byte[] { 0xB4, 0x0A, 0x00, 0x80, 0xB4, 0x0C, 0x00, 0x10, 0xB4, 0x0B, 0x00 };
            var host = new TimerHost { Frames = 432 };
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone, new uint[] { 600 });

            vm.Tick(Frame);
            Assert.Equal(new[] { "open 600" }, host.Calls);
            vm.Tick(Frame);
            Assert.Equal(432, zone.Zone[0]);
            vm.Tick(Frame);
            Assert.Equal(new[] { "open 600", "close" }, host.Calls);
            Assert.False(vm.IsFinished);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Skipped);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(1, false)]
        [InlineData(2, false)]
        public void B4_06_PressesTheQueryOnlyWithFlagZero(byte flag, bool presses)
        {
            // The helper's time-out ends with B4 06 00 (as if Confirm were pressed on the open query); answering in time runs
            // B4 06 01, which leaves the (already answered) query alone.
            var code = new byte[] { 0xB4, 0x06, flag, 0x00 };
            var host = new TimerHost();
            var vm = Make(code, host, new EventWorkZone());
            vm.Tick(Frame);
            Assert.Equal(presses ? new[] { "press" } : Array.Empty<string>(), host.Calls);
            Assert.False(vm.IsFinished); // it yields
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void B4_OtherSubsAreStillSteppedOver()
        {
            // Sub 0x07 (the cast bar, B4 07 work) is not run.
            var code = new byte[] { 0xB4, 0x07, 0x00, 0x80, 0x00 };
            var host = new TimerHost();
            var vm = Make(code, host, new EventWorkZone(), new uint[] { 60 });
            vm.Tick(Frame);
            Assert.Equal(new byte[] { 0xB4 }, host.Skipped);
            Assert.Empty(host.Calls);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void Op93_OpensTheItemWindowOnTheItem_AndClosesItForZero()
        {
            // 93 ref0 (4181, Scroll of Instant Warp) ; 93 ref1 (0) ; 00: neither yields (XiEvents OpCodes/0x0093).
            var code = new byte[] { 0x93, 0x00, 0x80, 0x93, 0x01, 0x80, 0x00 };
            var host = new TimerHost();
            var vm = Make(code, host, new EventWorkZone(), new uint[] { 4181, 0 });
            vm.Tick(Frame);
            Assert.Equal(new[] { "item 4181", "item 0" }, host.Calls);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Skipped);
        }
    }
}

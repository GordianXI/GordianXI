// tests/Gordian.Engine.Tests/Events/NameSlotOpcodeTests.cs
using System;
using System.Linq;
using System.Text;
using Gordian.Engine.Events;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Event opcodes 0xB4 subs 0x00 / 0x01 / 0x13 (copy a string into a work string) and 0xC3 (fill a name slot), and the
    /// chocobo trainer's condition report that reads them through the 0x01 kinds 0x84 / 0x85 (#1042).
    /// </summary>
    public class NameSlotOpcodeTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);

        private static EventVm Make(byte[] code, RecordingHost host, EventWorkZone zone, uint[]? references = null)
        {
            var block = new EventBlock(0x010EA090, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 509 }, references ?? Array.Empty<uint>(), code);
            return new EventVm(block, 509, zone, host, 0x010EA090, 0x90);
        }

        /// <summary>B4 sub dest:work, then 16 bytes of text (NUL-padded): 20 bytes.</summary>
        private static byte[] CopyInline(byte sub, ushort dest, string text)
        {
            var code = new byte[20];
            code[0] = 0xB4;
            code[1] = sub;
            code[2] = (byte)dest;
            code[3] = (byte)(dest >> 8);
            Encoding.ASCII.GetBytes(text).CopyTo(code, 4);
            return code;
        }

        /// <summary>The text a work string at zone work <paramref name="index"/> holds (four values, little-endian bytes).</summary>
        private static string ZoneString(EventWorkZone zone, int index)
        {
            var bytes = new byte[16];
            for (int i = 0; i < 4; i++) BitConverter.GetBytes(zone.Zone[index + i]).CopyTo(bytes, 4 * i);
            return EventMessageDecoder.DecodeText(bytes);
        }

        [Fact]
        public void B4_00_CopiesItsTextIntoTheWorkString_KeepingFifteenCharacters()
        {
            // B4 00 zone[0x3F] "ABCDEFGHIJKLMNOP" ; 00: the 16th byte is the NUL, and the sub yields a frame.
            var code = CopyInline(0x00, 0x103F, "ABCDEFGHIJKLMNOP").Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone);

            vm.Tick(Frame);
            Assert.Equal("ABCDEFGHIJKLMNO", ZoneString(zone, 0x3F));
            Assert.False(vm.IsFinished);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void B4_13_TurnsEveryAtSignIntoASpace()
        {
            var code = CopyInline(0x13, 0x1010, "Mog@House@").Concat(new byte[] { 0x00 }).ToArray();
            var zone = new EventWorkZone();
            var vm = Make(code, new RecordingHost(), zone);
            vm.Tick(Frame);
            Assert.Equal("Mog House ", ZoneString(zone, 0x10));
        }

        [Theory]
        [InlineData(0u, "GFat")]
        [InlineData(2u, "Fat")]
        [InlineData(4u, "GFat")] // out of 0-3: string 0
        public void B4_01_CopiesTheEventStringItNames(uint index, string expected)
        {
            // B4 01 zone[0x3F] ref0 ; 00
            var code = new byte[] { 0xB4, 0x01, 0x3F, 0x10, 0x00, 0x80, 0x00 };
            var host = new RecordingHost { EventStrings = new[] { "GFat", "G", "Fat", "" } };
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone, new[] { index });
            vm.Tick(Frame);
            Assert.Equal(expected, ZoneString(zone, 0x3F));
            Assert.False(vm.IsFinished);
        }

        [Fact]
        public void B4_01_CutsALongStringToFifteenCharacters()
        {
            var code = new byte[] { 0xB4, 0x01, 0x20, 0x10, 0x00, 0x80, 0x00 };
            var host = new RecordingHost { EventStrings = new[] { "Abcdefghijklmnopqrst" } };
            var zone = new EventWorkZone();
            zone.Zone[0x24] = 77;
            Make(code, host, zone, new uint[] { 0 }).Tick(Frame);
            Assert.Equal("Abcdefghijklmno", ZoneString(zone, 0x20));
            Assert.Equal(77, zone.Zone[0x24]); // the value after the string's four is not touched
        }

        [Fact]
        public void C3_FillsTheSlotFromTheWorkStringAndValue()
        {
            // Zopago's event 509 (pc 0x0667): B4 01 zone[0x3F] ref0 (string 0) ; 03 zone[0x43] zone[4] ; C3 ref0 zone[0x3F] zone[0x43] ; 00.
            var code = new byte[]
            {
                0xB4, 0x01, 0x3F, 0x10, 0x00, 0x80,
                0x03, 0x43, 0x10, 0x04, 0x10,
                0xC3, 0x00, 0x80, 0x3F, 0x10, 0x43, 0x10,
                0x00,
            };
            var host = new RecordingHost { EventStrings = new[] { "GFat", "G", "Fat", "" } };
            var zone = new EventWorkZone();
            zone.SetParameters(new[] { 0, 1, 1 }); // LandSandBoat: 0, infoFlag, sex (1 female)
            var vm = Make(code, host, zone, new uint[] { 0 });

            for (int i = 0; i < 4 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Equal(new EventNameSlot("GFat", 1), zone.NameSlots[0]);
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void C3_LeavesASlotOutOfRangeAlone_AndMovesOn()
        {
            // C3 ref0 (8) zone[0x3F] zone[0x43] ; 00
            var code = new byte[] { 0xC3, 0x00, 0x80, 0x3F, 0x10, 0x43, 0x10, 0x00 };
            var zone = new EventWorkZone();
            var vm = Make(code, new RecordingHost(), zone, new uint[] { 8 });
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.All(zone.NameSlots, slot => Assert.Equal(default, slot));
        }

        /// <summary>
        /// Work keys 2048-4095 name no value (XiEvents getworkofs / setworkofs: 0 when read, nothing written); they used to
        /// index the zone values below 0 and throw out of the VM.
        /// </summary>
        [Fact]
        public void WorkKeysBelowTheZoneValuesReadZero_AndTakeNoWrite()
        {
            // 03 key 0x0800 ref0 (5) ; 03 zone[0] key 0x0FFF ; 00: write 5 to an unnamed key, then copy another into zone 0.
            var code = new byte[] { 0x03, 0x00, 0x08, 0x00, 0x80, 0x03, 0x00, 0x10, 0xFF, 0x0F, 0x00 };
            var zone = new EventWorkZone();
            zone.Zone[0] = 9;
            var vm = Make(code, new RecordingHost(), zone, new uint[] { 5 });
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Equal(0, zone.Zone[0]);
        }

        [Fact]
        public void TheWorkZoneClearClearsTheSlots()
        {
            var zone = new EventWorkZone();
            zone.NameSlots[0] = new EventNameSlot("GFat", 1);
            zone.Clear();
            Assert.Equal(default, zone.NameSlots[0]);
        }

        /// <summary>
        /// Retail Bastok Mines (zone 234), Zopago (0x010EA090), event 509 with the start LandSandBoat sends for a hen
        /// (<c>startEventString(509, fullName, firstName, lastName, '', 0, infoFlag, sex, ...)</c>, event_playout.lua): the
        /// event fills name slot 0 with the chocobo's name and sex before its first update (pc 0x0667-0x0672), and the condition report's
        /// "Your chocobo seems to be a [male/female]!" (13560) reads "female" from it, the name tags its name.
        /// </summary>
        [Theory]
        [InlineData(1, "female")]
        [InlineData(0, "male")]
        public void BastokMines_Zopago509_FillsSlotZero_AndTheConditionLineNamesTheSex(int sex, string word)
        {
            RetailData.SkipIfMissing();
            const int BastokMines = 234;
            var rm = new ResourceManager(RetailData.GameDirectory!);
            rm.InitializeFileTable();
            var script = ZoneEventScript.Parse(rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(BastokMines))!)!;
            var dialog = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(BastokMines))!)!;
            Assert.True(script.TryGetBlock(0x010EA090, out var block));

            var host = new RecordingHost { EventStrings = new[] { "GFat", "G", "Fat", "" }, PromptAll = true };
            var zone = new EventWorkZone();
            zone.SetParameters(new[] { 0, 1, sex, 0, 0, 0, 0, 0 });
            var vm = new EventVm(block, 509, zone, host, block.ActorId, (ushort)(block.ActorId & 0x3FF));
            // It runs to its first update (0x43 at pc 0x3220), which waits for the server.
            for (int i = 0; i < 600 && !host.ReceivePending && !vm.IsFinished; i++) vm.Tick(Frame);

            Assert.True(host.ReceivePending);
            Assert.Equal(new EventNameSlot("GFat", sex), zone.NameSlots[0]);

            var context = new SimpleMessageContext(new[] { 0 }) { NameSlots = zone.NameSlots };
            Assert.Equal($"Your chocobo seems to be a {word}!", Assert.Single(EventMessageFormatter.FormatLines(dialog.GetMessage(13560)!, context)));
            Assert.StartsWith("Lately, GFat has", Assert.Single(EventMessageFormatter.FormatLines(dialog.GetMessage(13187)!, context)));
        }
    }
}

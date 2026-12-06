// tests/Gordian.Engine.Tests/Events/EventMessageFormatterRunTests.cs
using System.Linq;
using System.Text;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Events;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// The formatter keeps what the message codes say about colour (#633): <c>1F c</c> and <c>1E n</c> runs and each
    /// substitution's category. The synthetic messages copy the code layout of retail lines (written by hand from the
    /// decoded bytes, not the files).
    /// </summary>
    public class EventMessageFormatterRunTests
    {
        private static byte[] Bytes(params object[] parts) =>
            parts.SelectMany(p => p is string s ? Encoding.ASCII.GetBytes(s) : (byte[])p).ToArray();

        private static ChatLogText Single(byte[] raw, SimpleMessageContext? context = null) =>
            Assert.Single(EventMessageFormatter.FormatRichLines(EventMessageDecoder.Decode(raw), context ?? new SimpleMessageContext()));

        [Fact]
        public void LeadingColourCode_CoversTheWholeLine()
        {
            // The system table's "1F y Target out of range." (ROM/27/76 message 9).
            var line = Single(Bytes(new byte[] { 0x1F, 0x79 }, "Target out of range.", new byte[] { 0x7F, 0x31, 0x00 }));
            Assert.Equal("Target out of range.", line.Text);
            var run = Assert.Single(line.Runs);
            Assert.Equal((0, 20, ChatLogRunCategory.Code, (byte)0x79), (run.Start, run.Length, run.Category, run.Code));
            // Retail draws "attains level" (1F 79) like the code-less experience lines: the line's own colour (#633 round 1).
            Assert.Null(run.Color);
        }

        [Fact]
        public void ColourCode_HoldsAcrossTheMessagesLineBreaks()
        {
            // 7027 message 810: "Master chain #n!" 07 1F y "... gains n exemplar points." (the code opens the second line).
            var raw = Bytes("Master chain #", new byte[] { 0x12, 0x01 }, "!", new byte[] { 0x07, 0x1F, 0x79 }, "Gemini gains points.");
            var lines = EventMessageFormatter.FormatRichLines(EventMessageDecoder.Decode(raw), new SimpleMessageContext(new[] { 0, 3 }));
            Assert.Equal(new[] { "Master chain #3!", "Gemini gains points." }, lines.Select(l => l.Text));
            Assert.DoesNotContain(lines[0].Runs, r => r.Category == ChatLogRunCategory.Code);
            Assert.Equal(ChatLogRunCategory.Number, Assert.Single(lines[0].Runs).Category);
            var coloured = Assert.Single(lines[1].Runs);
            Assert.Equal((0, 20, (byte)0x79), (coloured.Start, coloured.Length, coloured.Code));
        }

        [Fact]
        public void Highlight_CoversOnlyTheWordBetweenItsCodes()
        {
            // A zone line: "Your 1E 05 EF Badge 1E 01 vanishes!"
            var line = Single(Bytes("Your ", new byte[] { 0x1E, 0x05 }, "EF Badge", new byte[] { 0x1E, 0x01 }, " vanishes!"));
            Assert.Equal("Your EF Badge vanishes!", line.Text);
            var run = Assert.Single(line.Runs);
            Assert.Equal((5, 8, ChatLogRunCategory.Highlight, (byte)0x05), (run.Start, run.Length, run.Category, run.Code));
        }

        [Fact]
        public void Substitutions_AreTaggedByWhatTheyName()
        {
            // "Obtained: <item>." then "<player> gets <n> of <key item>."
            var raw = Bytes("Obtained: ", new byte[] { 0x01, 0x05, (byte)'#', 0x82, 0x80, 0x80, 0x80 }, ".", new byte[] { 0x07, 0x08 },
                " gets ", new byte[] { 0x0A, 0x01 }, " of ", new byte[] { 0x01, 0x05, (byte)'3', 0x82, 0x82, 0x80, 0x80 }, ".");
            var context = new SimpleMessageContext(new[] { 4096, 2, 7 }, "Gemini", string.Empty,
                (kind, id) => (kind, id) switch { ((byte)'#', 4096) => "Fire Crystal", ((byte)'3', 7) => "Zeruhn Report", _ => null });
            var lines = EventMessageFormatter.FormatRichLines(EventMessageDecoder.Decode(raw), context);
            Assert.Equal(new[] { "Obtained: Fire Crystal.", "Gemini gets 2 of Zeruhn Report." }, lines.Select(l => l.Text));
            Assert.Equal((10, 12, ChatLogRunCategory.Item), lines[0].Runs.Select(r => (r.Start, r.Length, r.Category)).Single());
            // Retail on local LSB (2026-12-04): the item's name green, the key item's lavender blue; names and numbers keep the line's.
            Assert.Equal(new Gordian.Core.Resources.Ui.UiColor(0x50, 0x80, 0x14, 0x80), lines[0].Runs[0].Color);
            Assert.Equal(new Gordian.Core.Resources.Ui.UiColor(0x52, 0x4F, 0x80, 0x80), lines[1].Runs[2].Color);
            Assert.Null(lines[1].Runs[0].Color);
            Assert.Null(lines[1].Runs[1].Color);
            Assert.Equal(new[] { (0, 6, ChatLogRunCategory.Name), (12, 1, ChatLogRunCategory.Number), (17, 13, ChatLogRunCategory.KeyItem) },
                lines[1].Runs.Select(r => (r.Start, r.Length, r.Category)));
        }

        [Fact]
        public void ItemNames_KeepTheItemColourInsideAColourCode()
        {
            // The system table's message 18: "1F 7F 1C 02 obtains 01 01 01 <item 0x27>." (another player's treasure win).
            var raw = Bytes(new byte[] { 0x1F, 0x7F, 0x1C, 0x02 }, " obtains ", new byte[] { 0x01, 0x01, 0x01, 0x20, 0x01, 0x05, 0x27, 0x82, 0x80, 0x80, 0x80 }, ".");
            var context = new SimpleMessageContext(new[] { 4096 }, resolveName: (kind, id) => id == 4096 ? "fire crystal" : null)
            {
                Strings = new[] { string.Empty, string.Empty, "Ayame" },
            };
            var line = Single(raw, context);
            Assert.Equal("Ayame obtains a fire crystal.", line.Text);
            var item = Assert.Single(line.Runs, r => r.Category == ChatLogRunCategory.Item);
            Assert.Equal("fire crystal", line.Text.Substring(item.Start, item.Length));
            Assert.Equal(StockUiTextColors.ForCategory(ChatLogRunCategory.Item), item.Color);
        }

        [Fact]
        public void ActionNames_AreSpellsAndAbilities()
        {
            // 7027 message 2's first line: "{caster} casts 10 00." and message 43: "readies 16 01."
            var context = new SimpleMessageContext(new[] { 1, 257 })
            {
                ActionNames = (code, id) => (code, id) switch { (0x10, 1) => "Cure", (0x16, 257) => "Foot Kick", _ => null },
            };
            var cast = Single(Bytes("Gemini casts ", new byte[] { 0x10, 0x00 }, "."), context);
            Assert.Equal((13, 4, ChatLogRunCategory.Spell), cast.Runs.Select(r => (r.Start, r.Length, r.Category)).Single());
            var readies = Single(Bytes("The Rabbit readies ", new byte[] { 0x16, 0x01 }, "."), context);
            Assert.Equal("The Rabbit readies Foot Kick.", readies.Text);
            Assert.Equal(ChatLogRunCategory.Ability, Assert.Single(readies.Runs).Category);
        }

        [Fact]
        public void PlainLines_HaveTheSameTextAsBefore()
        {
            var raw = Bytes(new byte[] { 0x1F, 0x7B }, "You must wait longer to perform that action.", new byte[] { 0x7F, 0x31, 0x00, 0x07 });
            var message = EventMessageDecoder.Decode(raw);
            Assert.Equal(EventMessageFormatter.FormatLines(message, new SimpleMessageContext()),
                EventMessageFormatter.FormatRichLines(message, new SimpleMessageContext()).Select(l => l.Text));
        }
    }
}

// tests/Gordian.Engine.Tests/Events/EventMessageFormatterRunTests.cs
using System;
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
            // 1F 79 is chat mode 121's colour, the Basic system messages row (retail, #814, 2026-12-09), which the
            // experience lines take too: "attains level" draws like "gains 500 experience points." (#633 round 1).
            Assert.Equal(StockUiFontColorId.BasicSystem, run.FontColor);
            Assert.Equal(StockUiFontColors.Get(StockUiFontColorId.BasicSystem).Default.ToUiColor(), run.Color);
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
        public void Highlights_TakeTheirPaletteColour_WhateverTheLine()
        {
            // Retail on local LSB (#814, 2026-12-09): 1E n is an absolute palette, 1E 01 ends it.
            var line = Single(Bytes(new byte[] { 0x1F, 0x79 }, "A ", new byte[] { 0x1E, 0x03 }, "word", new byte[] { 0x1E, 0x01 }, " b"));
            var word = Assert.Single(line.Runs, r => r.Category == ChatLogRunCategory.Highlight);
            Assert.Equal("word", line.Text.Substring(word.Start, word.Length));
            Assert.Equal(StockUiTextColors.ForHighlight(3), word.Color);
            Assert.Null(word.FontColor);
            Assert.Equal(new Gordian.Core.Resources.Ui.UiColor(0x80, 0x80, 0x80, 0x80), StockUiTextColors.ForHighlight(7));
            Assert.Null(StockUiTextColors.ForHighlight(1));
        }

        [Fact]
        public void ColourCodes_AreTheChatModesColours()
        {
            // Modes with a Font Colors row take the row (its default here; the player's colour where drawn).
            Assert.Equal(StockUiFontColorId.Party, StockUiTextColors.FontColorForCode(0x05));
            Assert.Equal(StockUiFontColors.Get(StockUiFontColorId.Party).Default.ToUiColor(), StockUiTextColors.ForCode(0x05));
            // The census codes without a row: 0x8D bright yellow ("Changing your job will result in the cancellation of your
            // current training regime.", West Ronfaure 10451), 0x7B red-pink, 0xA1 grey; 0x92 white; 253 is not a colour.
            Assert.Null(StockUiTextColors.FontColorForCode(0x8D));
            var yellow = StockUiTextColors.ForCode(0x8D)!.Value;
            Assert.True(yellow.R == 0x80 && yellow.G == 0x80 && yellow.B < 0x20, yellow.ToString());
            var red = StockUiTextColors.ForCode(0x7B)!.Value;
            Assert.True(red.R == 0x80 && red.G < 0x40, red.ToString());
            var grey = StockUiTextColors.ForCode(0xA1)!.Value;
            Assert.True(grey.R < 0x48 && Math.Abs(grey.R - grey.G) < 4 && Math.Abs(grey.R - grey.B) < 6, grey.ToString());
            Assert.Equal(new Gordian.Core.Resources.Ui.UiColor(0x80, 0x80, 0x80, 0x80), StockUiTextColors.ForCode(0x13));
            // Codes AkadenTK's census and the Font Colors capture tie to rows (2026-12-12): 0x92 NPC conversations, 0xD0
            // Emotes, 0x7A Standard battle, 0x83 / 0x8A Basic system, 0x0A Shout.
            Assert.Equal(StockUiFontColorId.Npc, StockUiTextColors.FontColorForCode(0x92));
            Assert.Equal(StockUiFontColorId.Emote, StockUiTextColors.FontColorForCode(0xD0));
            Assert.Equal(StockUiFontColorId.StandardBattle, StockUiTextColors.FontColorForCode(0x7A));
            Assert.Equal(StockUiFontColorId.BasicSystem, StockUiTextColors.FontColorForCode(0x83));
            Assert.Equal(StockUiFontColorId.BasicSystem, StockUiTextColors.FontColorForCode(0x8A));
            Assert.Equal(StockUiFontColorId.Shout, StockUiTextColors.FontColorForCode(0x0A));
            Assert.Null(StockUiTextColors.ForCode(0xFD));
            Assert.Null(StockUiTextColors.ForCode(0));

            var line = Single(Bytes(new byte[] { 0x1F, 0x8D }, "Changing your job will result in the cancellation of your current training regime.",
                new byte[] { 0x7F, 0x31, 0x00, 0x07 }));
            Assert.Equal(yellow, Assert.Single(line.Runs).Color);
        }

        [Fact]
        public void QueryChoices_QuoteKeyItems_InTheirColour()
        {
            // West Ronfaure 11485's shape: "Which one?" 07 0B "Nothing for now." 07 7F 80 01 <key item 01 05 33> "(100)."
            var raw = Bytes("Which one?", new byte[] { 0x07, 0x0B }, "Nothing for now.", new byte[] { 0x07, 0x7F, 0x80, 0x01, 0x01, 0x05, 0x33, 0x82, 0x80, 0x80, 0x80 },
                "(100).", new byte[] { 0x7F, 0x31, 0x00, 0x07 });
            var context = new SimpleMessageContext(new[] { 2541 }, "Gemini", string.Empty,
                (kind, id) => (kind, id) == ((byte)'3', 2541) ? "elite Training: Introduction" : null);
            var message = EventMessageDecoder.Decode(raw);

            var (_, options) = EventMessageFormatter.FormatQueryOptions(message, context);
            var choice = options[1].Text;
            Assert.Equal("\"Elite Training: Introduction\"(100).", choice.Text);
            var keyItem = Assert.Single(choice.Runs);
            Assert.Equal((0, 30, ChatLogRunCategory.KeyItem), (keyItem.Start, keyItem.Length, keyItem.Category));
            Assert.Equal(StockUiTextColors.ForCategory(ChatLogRunCategory.KeyItem), keyItem.Color);

            // The log keeps the name without quotes ("Obtained key item: Blue acidity tester.").
            Assert.Equal("Elite Training: Introduction(100).", EventMessageFormatter.FormatLines(message, context)[2]);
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
            Assert.Equal(new Gordian.Core.Resources.Ui.UiColor(0x41, 0x80, 0x02, 0x80), lines[0].Runs[0].Color);
            Assert.Equal(new Gordian.Core.Resources.Ui.UiColor(0x41, 0x41, 0x80, 0x80), lines[1].Runs[2].Color);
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

// tests/Gordian.Engine.Tests/Ui/ChatLogRunTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The log line's styled runs (#633) and the auto-translate markers drawn from phrase identity (#650).</summary>
    public class ChatLogRunTests
    {
        private static readonly UiColor Red = new(0x7F, 0x10, 0x10, 0x80);

        /// <summary>Every glyph 6 px, as the stock log font's narrow fixture.</summary>
        private static float Advance(char c) => 6;

        private static ChatLogLine Line(ChatLogText text, ChatLogChannel channel = ChatLogChannel.Say) =>
            new(channel, text, new DateTime(2026, 12, 4, 7, 5, 9));

        private static List<(string Text, ChatLogRun? Run, bool Stamp)> Pieces(ChatLogLine line, int width, int timestamp)
        {
            var rows = StockUiChatLog.GetWrappedRows(line, Advance, width, timestamp);
            string display = StockUiChatLog.DisplayText(line, timestamp);
            int stamp = StockUiChatLog.TimestampLength(timestamp);
            var all = new List<(string, ChatLogRun?, bool)>();
            var pieces = new List<StockUiChatLog.Piece>();
            foreach (var row in rows)
            {
                StockUiChatLog.Pieces(line, row, stamp, pieces);
                foreach (var p in pieces) all.Add((display.Substring(p.Start, p.Length), p.Run, p.Timestamp));
            }
            return all;
        }

        [Fact]
        public void Line_KeepsValidRunsAndDropsOverlappingOrOutOfRangeOnes()
        {
            var line = Line(new ChatLogText("Gemini obtains a potion.", new[]
            {
                new ChatLogRun(0, 6, Color: Red, Category: ChatLogRunCategory.Name),
                new ChatLogRun(3, 4, Color: Red),          // overlaps the first
                new ChatLogRun(17, 6, Category: ChatLogRunCategory.Item),
                new ChatLogRun(20, 40),                    // leaves the text
                new ChatLogRun(23, 1, ChatLogRunKind.AutoTranslateClose), // a marker is one character
            }));
            Assert.Equal(new[] { (0, 6), (17, 6), (23, 1) }, line.Runs.Select(r => (r.Start, r.Length)));
            Assert.Equal(ChatLogRunCategory.Name, line.RunAt(5)?.Category);
            Assert.Null(line.RunAt(6));
            Assert.Equal(ChatLogRunCategory.Item, line.RunAt(17)?.Category);
        }

        [Fact]
        public void Pieces_SplitATimestampedRowByRuns()
        {
            var line = Line(new ChatLogText("Gemini obtains a potion.", new[]
            {
                new ChatLogRun(0, 6, Color: Red, Category: ChatLogRunCategory.Name),
                new ChatLogRun(17, 6, Category: ChatLogRunCategory.Item),
            }));
            var pieces = Pieces(line, 400, timestamp: 1);
            Assert.Equal(new[] { "[07:05] ", "Gemini", " obtains a ", "potion", "." }, pieces.Select(p => p.Text));
            Assert.True(pieces[0].Stamp);
            Assert.Equal(Red, pieces[1].Run?.Color);
            Assert.Null(pieces[2].Run);
            Assert.Equal(ChatLogRunCategory.Item, pieces[3].Run?.Category);
        }

        [Fact]
        public void Wrapping_KeepsRunOffsetsAcrossRows()
        {
            // 6 px glyphs, 60 px rows: ten characters a row. The coloured name spans the break.
            var line = Line(new ChatLogText("Hello there Gemini friend", new[] { new ChatLogRun(12, 13, Color: Red) }));
            var rows = StockUiChatLog.GetWrappedRows(line, Advance, 60, 0);
            string display = StockUiChatLog.DisplayText(line, 0);
            Assert.Equal(new[] { "Hello", "there", "Gemini", "friend" }, rows.Select(r => display.Substring(r.Start, r.Length)));
            var pieces = Pieces(line, 60, 0);
            Assert.Equal(new[] { "Hello", "there", "Gemini", "friend" }, pieces.Select(p => p.Text));
            Assert.Equal(new bool[] { false, false, true, true }, pieces.Select(p => p.Run?.Color == Red));
        }

        [Fact]
        public void Wrapping_WithATimestampKeepsTheStampOnTheFirstRowOnly()
        {
            var line = Line(new ChatLogText("abcdefghij klm", new[] { new ChatLogRun(11, 3, Color: Red) }));
            // The stamp's space is a break like any other (as before the runs): "[07:05]" / "abcdefghij" / "klm".
            var pieces = Pieces(line, 60, timestamp: 1);
            Assert.Equal(new[] { "[07:05]", "abcdefghij", "klm" }, pieces.Select(p => p.Text));
            Assert.Equal(new[] { true, false, false }, pieces.Select(p => p.Stamp));
            Assert.Equal(Red, pieces[2].Run?.Color);
            Assert.Null(pieces[1].Run);
        }

        [Fact]
        public void WrapStrings_AreUnchangedForPlainText()
        {
            Assert.Equal(new[] { "hello", "world" }, StockUiChatLog.Wrap(Advance, "hello world", 60));
            Assert.Equal(new[] { "abcdefghij", "klm" }, StockUiChatLog.Wrap(Advance, "abcdefghijklm", 60));
            Assert.Equal(new[] { string.Empty }, StockUiChatLog.Wrap(Advance, string.Empty, 60));
        }

        [Fact]
        public void Phrases_BecomeGreenAndRedMarkersAroundTheChannelColouredBody()
        {
            var text = ChatLogText.WithPhrases("Knot : {Hello!} and {Thank you.}", new[] { (7, 8), (20, 12) });
            var line = Line(text, ChatLogChannel.Party);
            Assert.Equal(new[]
            {
                (7, 1, ChatLogRunKind.AutoTranslateOpen), (8, 6, ChatLogRunKind.Text), (14, 1, ChatLogRunKind.AutoTranslateClose),
                (20, 1, ChatLogRunKind.AutoTranslateOpen), (21, 10, ChatLogRunKind.Text), (31, 1, ChatLogRunKind.AutoTranslateClose),
            }, line.Runs.Select(r => (r.Start, r.Length, r.Kind)));
            // The phrase body keeps the channel's colour: no colour of its own.
            Assert.All(line.Runs, r => Assert.Null(r.Color));
            Assert.All(line.Runs, r => Assert.Equal(ChatLogRunCategory.AutoTranslate, r.Category));
        }

        [Fact]
        public void Phrases_MarkersMeasureTheGaijiCellWhenWrapping()
        {
            // "{ab}" with markers: 8 + 6 + 6 + 8 = 28 px; as plain braces it would be 24.
            var line = Line(ChatLogText.WithPhrases("{ab}{ab}", new[] { (0, 4), (4, 4) }));
            var rows = StockUiChatLog.GetWrappedRows(line, Advance, 30, 0);
            Assert.Equal(new[] { (0, 4), (4, 4) }, rows.Select(r => (r.Start, r.Length)));
            var plain = Line(ChatLogText.Plain("{ab}{ab}"));
            Assert.Single(StockUiChatLog.GetWrappedRows(plain, Advance, 48, 0));
        }

        [Fact]
        public void Phrases_SplitAcrossAWrapKeepTheirMarkers()
        {
            var line = Line(ChatLogText.WithPhrases("aaaa {Hello there friend}", new[] { (5, 20) }));
            var pieces = Pieces(line, 60, 0);
            Assert.Equal(new[] { "aaaa", "{", "Hello", "there", "friend", "}" }, pieces.Select(p => p.Text));
            Assert.Equal(ChatLogRunKind.AutoTranslateOpen, pieces[1].Run?.Kind);
            Assert.Equal(ChatLogRunKind.AutoTranslateClose, pieces[5].Run?.Kind);
            Assert.Equal(ChatLogRunCategory.AutoTranslate, pieces[3].Run?.Category);
        }

        [Fact]
        public void LiteralBraces_StayText()
        {
            // Typed braces carry no phrase identity: no markers, whatever they hold.
            Assert.Empty(Line(ChatLogText.WithPhrases("{Hello!}", null)).Runs);
            Assert.Empty(Line(ChatLogText.Plain("Knot : {Hello!}")).Runs);
            // A span that does not sit on a brace pair is ignored rather than drawn as a marker.
            Assert.Empty(Line(ChatLogText.WithPhrases("Hello!", new[] { (0, 6) })).Runs);
        }

        [Fact]
        public void Incoming_UsesTheDecodedPhrasesAndLeavesTypedBracesAlone()
        {
            var chat = new StockUiChat();
            var phrase = new ChatPhraseSpan(0, 8, 0x05010202);
            chat.OnChatMessage(new ChatMessage(ChatMessageType.Party, "Knot", "{Hello!} {typed}", 0, false, 0, 0, DateTime.UtcNow, true,
                Phrases: new[] { phrase }));
            chat.OnChatMessage(new ChatMessage(ChatMessageType.Say, "Knot", "{Hello!}", 0, false, 0, 0, DateTime.UtcNow, false));
            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 10, lines);
            Assert.Equal("(Knot) {Hello!} {typed}", lines[0].Text);
            Assert.Equal(new[] { (7, ChatLogRunKind.AutoTranslateOpen), (8, ChatLogRunKind.Text), (14, ChatLogRunKind.AutoTranslateClose) },
                lines[0].Runs.Select(r => (r.Start, r.Kind)));
            Assert.Equal("Knot : {Hello!}", lines[1].Text);
            Assert.Empty(lines[1].Runs);
        }

        [Fact]
        public void PhraseText_UnknownIdentityIsStillAPhraseAndAMismatchIsPlain()
        {
            var unknown = StockUiChat.PhraseText("Knot : {Unknown phrase}", "{Unknown phrase}", new[] { new ChatPhraseSpan(0, 16, 0x05070202) });
            Assert.Equal(3, unknown.Runs.Count);
            Assert.Empty(StockUiChat.PhraseText("Knot : other", "{Hello!}", new[] { new ChatPhraseSpan(0, 8, 1) }).Runs);
        }

        [Fact]
        public async Task Outgoing_EchoKeepsThePhraseIdentityAndTheWireBytes()
        {
            var chat = new StockUiChat();
            chat.Input.Catalog = AutoTranslateInputTests.Catalog();
            ChatText? sent = null;
            chat.ExecuteRich = (_, text) => { sent = text; return Task.FromResult(Gordian.Engine.Actions.PlayerActionResult.Ok("")); };
            chat.Input.Open();
            chat.Input.InsertText("/p Syn");
            chat.Input.HandleKey(GordianKey.Tab, InputModifiers.None);
            chat.Input.InsertText(" {typed}");
            await chat.SubmitAsync(chat.Input.RichText, ChatInputMode.Say);

            Assert.NotNull(sent);
            var wire = new byte[128];
            int size = sent!.Encode(wire);
            Assert.Equal(new byte[] { 0xFD, 2, 2, 1, 5, 0xFD }, wire[..6]);
            Assert.Equal(" {typed}", System.Text.Encoding.ASCII.GetString(wire, 6, size - 6));

            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 10, lines);
            var line = Assert.Single(lines);
            Assert.EndsWith("{Synthetic greeting!} {typed}", line.Text);
            int open = line.Text.IndexOf('{');
            Assert.Equal(new[] { (open, ChatLogRunKind.AutoTranslateOpen), (open + 1, ChatLogRunKind.Text), (open + 20, ChatLogRunKind.AutoTranslateClose) },
                line.Runs.Select(r => (r.Start, r.Kind)));
        }

        [Fact]
        public void Prefixed_MovesRunsWithTheSpeaker()
        {
            var text = new ChatLogText("a potion", new[] { new ChatLogRun(2, 6, Category: ChatLogRunCategory.Item) }).Prefixed("Pulloie : ");
            Assert.Equal("Pulloie : a potion", text.Text);
            Assert.Equal(12, text.Runs[0].Start);
        }
    }
}

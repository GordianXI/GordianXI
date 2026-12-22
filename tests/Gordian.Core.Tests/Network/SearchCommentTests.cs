// tests/Gordian.Core.Tests/Network/SearchCommentTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>The three-line search comment on the wire and the session's copy of it (#1494).</summary>
    public class SearchCommentTests
    {
        private const uint Hello = 0x0B010202; // FD 02 02 01 0B FD in the retail packet log, 2026-12-21

        [Fact]
        public void Encode_PadsEachLineAndWritesAPhraseAsSixBytes()
        {
            var comment = new SearchComment(new ChatText("Hello!", new[] { new ChatPhraseSpan(0, 6, Hello) }), new ChatText(string.Empty), new ChatText(new string('1', 40)));
            var wire = new byte[SearchComment.WireLength];
            comment.Encode(wire);

            Assert.Equal(new byte[] { 0xFD, 0x02, 0x02, 0x01, 0x0B, 0xFD, 0x20 }, wire[..7]);
            Assert.Equal(new string(' ', 74) + new string('1', 40) + "   ", Encoding.ASCII.GetString(wire, 6, 117));
        }

        [Fact]
        public void Encode_AnEmptyCommentIsZeros()
        {
            var wire = Enumerable.Repeat((byte)0xFF, SearchComment.WireLength).ToArray();
            SearchComment.Empty.Encode(wire);
            Assert.All(wire, b => Assert.Equal(0, b));
        }

        [Fact]
        public void AComment_RefusesAFourthLineAndALineOverFortyBytes()
        {
            var line = new ChatText(string.Empty);
            Assert.Throws<ArgumentException>(() => new SearchComment(line, line, line, line));
            Assert.Throws<ArgumentException>(() => new SearchComment(new ChatText(new string('1', 41))).Encode(new byte[SearchComment.WireLength]));
        }

        [Fact]
        public void ReadLines_LeavesOutEmptyLinesAndKeepsThePhrases()
        {
            var wire = new byte[SearchComment.WireLength];
            new SearchComment(new ChatText("Hello!", new[] { new ChatPhraseSpan(0, 6, Hello) }), new ChatText(string.Empty), new ChatText("third")).Encode(wire);

            var lines = SearchComment.ReadLines(wire, AutoTranslateCatalog.Empty);

            Assert.Equal(new[] { "{Unknown phrase}", "third" }, lines.Select(l => l.Text));
            Assert.Equal(new ChatPhraseSpan(0, 16, Hello), Assert.Single(lines[0].Phrases));
            Assert.Empty(SearchComment.ReadLines(new byte[SearchComment.WireLength], AutoTranslateCatalog.Empty));
        }

        [Fact]
        public async Task Module_SendsTheSetCommentAgainWithItsType()
        {
            var sent = new List<byte[]>();
            var module = new ChatPacketModule((chunk, _) => { sent.Add(chunk.ToArray()); return Task.CompletedTask; });

            await module.SendSearchMessageAsync(); // a zone-in before any comment: zeros, type 0
            await module.SetSearchMessageAsync(new SearchComment(new ChatText("LFG")), SearchMessageType.Others);
            await module.SendSearchMessageAsync();

            Assert.Equal(3, sent.Count);
            Assert.All(sent[0].AsSpan(4, 128).ToArray(), b => Assert.Equal(0, b));
            Assert.Equal(0, sent[0][148]);
            Assert.Equal(sent[1].AsSpan(4).ToArray(), sent[2].AsSpan(4).ToArray());
            Assert.Equal((byte)SearchMessageType.Others, sent[2][148]);
        }

        [Fact]
        public async Task Module_FillsTheInstallTimeAndExpansions()
        {
            byte[] sent = Array.Empty<byte>();
            var module = new ChatPacketModule((chunk, _) => { sent = chunk.ToArray(); return Task.CompletedTask; })
            {
                InstallTime = 0x64D459AA,
                ServerExpansions = 0x0001,
            };

            await module.SendSearchMessageAsync();

            // Install time, "WIN" 08, the lobby's expansions, ours, type 0 (retail packet log on local LSB, 2026-12-22, #1582).
            Assert.Equal("AA59D464" + "57494E08" + "01000000" + "FF0F0000" + "00000000", Convert.ToHexString(sent, 0x84, 20));
        }
    }
}

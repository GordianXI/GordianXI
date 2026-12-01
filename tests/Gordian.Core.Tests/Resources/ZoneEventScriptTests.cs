// tests/Gordian.Core.Tests/Resources/ZoneEventScriptTests.cs
using System;
using Gordian.Core.Resources.Events;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    public class ZoneEventScriptTests
    {
        [Fact]
        public void Parse_ReadsBlocksEventsAndReferences()
        {
            var file = EventDatBuilder.Build(
                (EventBlock.PlayerActor, new ushort[] { 100, EventBlock.AnyEventId }, new ushort[] { 0, 3 }, new uint[] { 7 }, new byte[] { 0x21, 0x00, 0x00, 0x00, 0x00 }),
                (0x010E6001, new ushort[] { 615 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0x00 }));
            var script = ZoneEventScript.Parse(file);
            Assert.NotNull(script);
            Assert.Equal(2, script!.Blocks.Count);

            Assert.True(script.TryGetBlock(EventBlock.PlayerActor, out var player));
            Assert.Equal(new uint[] { 7 }, player.References);
            Assert.True(player.TryGetEvent(100, out int start, out int end));
            Assert.Equal((0, 3), (start, end));
            // An unknown id falls back to the block's 0xFFFE event.
            Assert.True(player.TryGetEvent(999, out start, out end));
            Assert.Equal((3, 5), (start, end));

            Assert.True(script.TryGetBlock(0x010E6001, out var npc));
            Assert.False(npc.TryGetEvent(999, out _, out _));
            Assert.Same(npc, script.FindEvent(615));
            Assert.Null(script.FindEvent(616));
        }

        [Fact]
        public void Parse_RejectsTruncatedFiles()
        {
            var file = EventDatBuilder.Build((1, new ushort[] { 1 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0 }));
            Assert.Null(ZoneEventScript.Parse(file.AsSpan(0, file.Length - 4)));
            Assert.Null(ZoneEventScript.Parse(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }));
        }

        [Theory]
        [InlineData(230, 6050)]
        [InlineData(0, 5820)]
        [InlineData(256, 84991)]
        [InlineData(300, -1)]
        public void GetFileId_FollowsTheRetailFileTable(int zone, int expected)
        {
            Assert.Equal(expected, ZoneEventScript.GetFileId(zone));
        }
    }
}

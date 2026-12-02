// tests/Gordian.App.Tests/Graphics/ZoneVertexPoolTests.cs
using Gordian.App.Graphics;
using Xunit;
using Pool = Gordian.App.Graphics.ZoneTerrainRenderer.ZoneVertexPool;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// How <see cref="ZoneTerrainRenderer.ZoneVertexPool"/> plans a zone's shared vertex chunks (#735): submeshes in
    /// authored order, still and swaying ones in chunks of their own, a new chunk when one would pass 16-bit indices.
    /// </summary>
    public class ZoneVertexPoolTests
    {
        private const int Chunk = ZoneTerrainRenderer.BatchVertexPool.ChunkVertices;

        [Fact]
        public void ConsecutiveSubmeshesShareAChunk()
        {
            var pool = new Pool();
            var a = pool.Reserve(100, sway: false);
            var b = pool.Reserve(250, sway: false);
            Assert.True(a.Reserved);
            Assert.Equal(new Pool.Slot(0, 0, true), a);
            Assert.Equal(new Pool.Slot(0, 100, true), b);
            Assert.Equal(1, pool.ChunkCount);
        }

        [Fact]
        public void SwayingSubmeshesFillChunksOfTheirOwn()
        {
            var pool = new Pool();
            var still = pool.Reserve(10, sway: false);
            var swaying = pool.Reserve(20, sway: true);
            var stillAgain = pool.Reserve(30, sway: false);
            var swayingAgain = pool.Reserve(40, sway: true);
            Assert.Equal(new Pool.Slot(0, 0, true), still);
            Assert.Equal(new Pool.Slot(1, 0, true), swaying);
            Assert.Equal(new Pool.Slot(0, 10, true), stillAgain);
            Assert.Equal(new Pool.Slot(1, 20, true), swayingAgain);
        }

        [Fact]
        public void ASubmeshThatWouldPassTheChunkStartsANewOne()
        {
            var pool = new Pool();
            pool.Reserve(Chunk - 10, sway: false);
            var exact = pool.Reserve(10, sway: false);
            var next = pool.Reserve(1, sway: false);
            var full = pool.Reserve(Chunk, sway: false);
            Assert.Equal(new Pool.Slot(0, Chunk - 10, true), exact);
            Assert.Equal(new Pool.Slot(1, 0, true), next);
            Assert.Equal(new Pool.Slot(2, 0, true), full);
            // Every rebased index still fits 16 bits.
            Assert.True(exact.FirstVertex + 10 - 1 <= ushort.MaxValue);
        }

        [Fact]
        public void TheDefaultSlotIsNoPlace() => Assert.False(default(Pool.Slot).Reserved);
    }
}

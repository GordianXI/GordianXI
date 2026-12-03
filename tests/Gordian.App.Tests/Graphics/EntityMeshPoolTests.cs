// tests/Gordian.App.Tests/Graphics/EntityMeshPoolTests.cs
using System;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The shared vertex and index chunks of the entity mesh pieces (#736): ranges are taken first fit, merged when freed,
    /// and a freed range is reused only after the next recycle (the entity sweep), never while a frame may still read it.
    /// </summary>
    public class EntityMeshPoolTests
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Size = 76)]
        private struct Vertex
        {
            public float X;
        }

        [Fact]
        public void ChunkTakesFirstFitAndMergesFreedRanges()
        {
            var chunk = new EntityMeshPool.Chunk(null!, 100);
            Assert.Equal(0, chunk.Take(10));
            Assert.Equal(10, chunk.Take(20));
            Assert.Equal(30, chunk.Take(30));
            Assert.Equal(-1, chunk.Take(50));
            chunk.Return(10, 20);
            Assert.Equal(60, chunk.FreeElements);
            // The hole fits 15; 50 does not fit anywhere until its neighbours come back and merge.
            Assert.Equal(10, chunk.Take(15));
            chunk.Return(10, 15);
            chunk.Return(0, 10);
            chunk.Return(30, 30);
            Assert.Equal(100, chunk.FreeElements);
            Assert.Equal(0, chunk.Take(100));
        }

        [Theory]
        [MemberData(nameof(FrameUploadRingTests.Backends), MemberType = typeof(FrameUploadRingTests))]
        public void FreedRangesWaitForTheNextRecycle(GraphicsBackend backend)
        {
            using var gd = FrameUploadRingTests.TryCreateDevice(backend);
            if (gd == null) return;
            using var pool = new EntityMeshPool(gd, EntityRenderer.SkinnedVertexStride);
            Assert.Equal(76u, EntityRenderer.SkinnedVertexStride);
            var vertices = new Vertex[3];
            var indices = new ushort[] { 0, 1, 2 };

            var first = pool.Add(vertices, indices);
            var second = pool.Add(vertices, indices);
            Assert.Same(first.VertexBuffer, second.VertexBuffer);
            Assert.Same(first.IndexBuffer, second.IndexBuffer);
            Assert.Equal((0, 0u), (first.VertexStart, first.IndexStart));
            Assert.Equal((3, 3u), (second.VertexStart, second.IndexStart));

            pool.Free(first);
            var third = pool.Add(vertices, indices);
            Assert.Equal((6, 6u), (third.VertexStart, third.IndexStart)); // the freed range is not reused yet

            pool.Recycle();
            var fourth = pool.Add(vertices, indices);
            Assert.Equal((0, 0u), (fourth.VertexStart, fourth.IndexStart));
            Assert.InRange(pool.Bytes, 1, EntityMeshPool.VertexChunkBytes + EntityMeshPool.IndexChunkBytes);
        }
    }
}

// src/Gordian.App/Graphics/EntityMeshPool.cs
using System;
using System.Collections.Generic;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The vertices and 16-bit indices of the entity mesh pieces (<see cref="GpuSharedResources.EntityMeshes"/>) in shared
    /// buffers (#736), so a character's pieces bind one vertex and one index buffer instead of one each per piece. Every
    /// piece was drawn with its own buffers: binding the index buffer per piece was 10 % of the render thread at Konschtat's
    /// valley view on D3D11 (the shadow passes redraw every caster's pieces). A piece takes a range of a chunk and draws with
    /// its first index and base vertex.
    /// <para>
    /// A freed range is not reused until the next <see cref="Recycle"/> (the entity sweep, every 10 s), so a frame still in
    /// flight never reads a range written again. The chunks live as long as the device's shared resources.
    /// Call under <see cref="GpuSharedResources.GpuLock"/>.
    /// </para>
    /// </summary>
    internal sealed class EntityMeshPool : IDisposable
    {
        /// <summary>Bytes of a vertex chunk: 8 MB, about 110,000 skinned vertices.</summary>
        public const int VertexChunkBytes = 8 << 20;

        /// <summary>Bytes of an index chunk: 2 MB, a million 16-bit indices.</summary>
        public const int IndexChunkBytes = 2 << 20;

        private readonly GraphicsDevice _gd;
        private readonly Arena _vertices;
        private readonly Arena _indices;

        public EntityMeshPool(GraphicsDevice gd, uint vertexStride)
        {
            _gd = gd;
            _vertices = new Arena(gd, vertexStride, VertexChunkBytes, BufferUsage.VertexBuffer);
            _indices = new Arena(gd, sizeof(ushort), IndexChunkBytes, BufferUsage.IndexBuffer);
        }

        /// <summary>A piece's place in the pool: its chunks and its first vertex and index there.</summary>
        public readonly record struct Slot(DeviceBuffer VertexBuffer, int VertexStart, int VertexCount, DeviceBuffer IndexBuffer, uint IndexStart, int IndexCount);

        /// <summary>Bytes held by the chunks.</summary>
        public long Bytes => _vertices.Bytes + _indices.Bytes;

        /// <summary>Copies a piece's vertices and indices into the pool.</summary>
        public Slot Add<TVertex>(TVertex[] vertices, ushort[] indices) where TVertex : unmanaged
        {
            var (vb, vertexStart) = _vertices.Allocate(vertices.Length);
            var (ib, indexStart) = _indices.Allocate(indices.Length);
            _gd.UpdateBuffer(vb, (uint)vertexStart * _vertices.Stride, vertices);
            _gd.UpdateBuffer(ib, (uint)indexStart * sizeof(ushort), indices);
            return new Slot(vb, vertexStart, vertices.Length, ib, (uint)indexStart, indices.Length);
        }

        /// <summary>Returns a piece's ranges; they are reused from the next <see cref="Recycle"/> on.</summary>
        public void Free(in Slot slot)
        {
            _vertices.Free(slot.VertexBuffer, slot.VertexStart, slot.VertexCount);
            _indices.Free(slot.IndexBuffer, (int)slot.IndexStart, slot.IndexCount);
        }

        /// <summary>Makes the ranges freed before this call reusable (the entity sweep: no frame in flight still reads them).</summary>
        public void Recycle()
        {
            _vertices.Recycle();
            _indices.Recycle();
        }

        public void Dispose()
        {
            _vertices.Dispose();
            _indices.Dispose();
        }

        /// <summary>Elements in buffers of a fixed size, each with a sorted list of free ranges (first fit, merged on free).</summary>
        private sealed class Arena : IDisposable
        {
            private readonly GraphicsDevice _gd;
            private readonly int _chunkElements;
            private readonly BufferUsage _usage;
            private readonly List<Chunk> _chunks = new();
            private readonly List<(Chunk Chunk, int Start, int Count)> _pending = new();

            public Arena(GraphicsDevice gd, uint stride, int chunkBytes, BufferUsage usage)
            {
                _gd = gd;
                Stride = stride;
                _chunkElements = (int)(chunkBytes / stride);
                _usage = usage;
            }

            public uint Stride { get; }

            public long Bytes { get; private set; }

            public (DeviceBuffer Buffer, int Start) Allocate(int count)
            {
                foreach (var chunk in _chunks)
                {
                    int start = chunk.Take(count);
                    if (start >= 0) return (chunk.Buffer, start);
                }
                // A piece larger than a chunk gets a chunk of its own size.
                int elements = Math.Max(_chunkElements, count);
                var buffer = _gd.ResourceFactory.CreateBuffer(new BufferDescription((uint)elements * Stride, _usage));
                var added = new Chunk(buffer, elements);
                _chunks.Add(added);
                Bytes += buffer.SizeInBytes;
                return (buffer, added.Take(count));
            }

            public void Free(DeviceBuffer buffer, int start, int count)
            {
                foreach (var chunk in _chunks)
                {
                    if (chunk.Buffer != buffer) continue;
                    _pending.Add((chunk, start, count));
                    return;
                }
            }

            public void Recycle()
            {
                foreach (var (chunk, start, count) in _pending) chunk.Return(start, count);
                _pending.Clear();
            }

            public void Dispose()
            {
                foreach (var chunk in _chunks) chunk.Buffer.Dispose();
                _chunks.Clear();
                _pending.Clear();
            }
        }

        internal sealed class Chunk
        {
            /// <summary>Free ranges, sorted by start, never touching (merged).</summary>
            private readonly List<(int Start, int Count)> _free = new();

            public Chunk(DeviceBuffer buffer, int elements)
            {
                Buffer = buffer;
                _free.Add((0, elements));
            }

            public DeviceBuffer Buffer { get; }

            /// <summary>The first free range that fits <paramref name="count"/>: its start, or -1.</summary>
            public int Take(int count)
            {
                for (int i = 0; i < _free.Count; i++)
                {
                    var (start, free) = _free[i];
                    if (free < count) continue;
                    if (free == count) _free.RemoveAt(i);
                    else _free[i] = (start + count, free - count);
                    return start;
                }
                return -1;
            }

            public void Return(int start, int count)
            {
                int i = 0;
                while (i < _free.Count && _free[i].Start < start) i++;
                _free.Insert(i, (start, count));
                // Merge with the next, then the previous range.
                if (i + 1 < _free.Count && _free[i].Start + _free[i].Count == _free[i + 1].Start)
                {
                    _free[i] = (_free[i].Start, _free[i].Count + _free[i + 1].Count);
                    _free.RemoveAt(i + 1);
                }
                if (i > 0 && _free[i - 1].Start + _free[i - 1].Count == _free[i].Start)
                {
                    _free[i - 1] = (_free[i - 1].Start, _free[i - 1].Count + _free[i].Count);
                    _free.RemoveAt(i);
                }
            }

            /// <summary>Free elements (tests).</summary>
            public int FreeElements
            {
                get
                {
                    int sum = 0;
                    foreach (var (_, count) in _free) sum += count;
                    return sum;
                }
            }
        }
    }
}

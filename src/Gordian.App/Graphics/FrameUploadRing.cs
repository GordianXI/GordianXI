// src/Gordian.App/Graphics/FrameUploadRing.cs
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The per-draw data of one window's frames (#695): each draw's uniform block, joint palette or transient vertices and
    /// indices take their own slice of a frame's buffers instead of overwriting one shared buffer between draws.
    /// <para>
    /// A <c>CommandList.UpdateBuffer</c> inside the scene pass cost a render pass per draw on Vulkan (NeoVeldrid 1.3.1 copies
    /// through a staging buffer, which ends the pass) and raced the draws recorded before it: nothing ordered the copy after
    /// their reads, so a body part could be placed with the next entity's world matrix (the stretched parts on MoltenVK,
    /// discussion #571). Here the slices are written on the CPU while the frame is recorded and copied to the GPU in one
    /// <see cref="GraphicsDevice.UpdateBuffer(DeviceBuffer, uint, IntPtr, uint)"/> per buffer before the command list is
    /// submitted (<see cref="Submit"/>): a memcpy into mapped memory on Vulkan, one <c>Map(WriteDiscard)</c> per buffer on
    /// D3D11, and no copy inside any pass.
    /// </para>
    /// <para>
    /// Each frame in flight has its own buffers, guarded by a fence: a frame's slot is written again only once the GPU has
    /// finished the frame that last used it (<see cref="FramesInFlight"/> frames back). A uniform slice is bound through a
    /// resource set over its range of the buffer (<see cref="GraphicsDeviceFeatures.BufferRangeBinding"/>), created once and
    /// reused every time the slot comes round, so the layouts and shaders are unchanged. Without range binding (a D3D11
    /// feature level 11.0 device) each uniform slice is a buffer of its own.
    /// </para>
    /// Call from the render loop under the device lock; <see cref="BeginFrame"/> before recording, <see cref="Submit"/> in
    /// place of <see cref="GraphicsDevice.SubmitCommands(CommandList)"/>.
    /// </summary>
    public sealed class FrameUploadRing : IDisposable
    {
        /// <summary>Frames recorded ahead of the GPU before <see cref="BeginFrame"/> waits for the oldest.</summary>
        public const int FramesInFlight = 3;

        /// <summary>Bytes in a uniform buffer: D3D11 binds at most 4,096 constants (64 KB) of one.</summary>
        internal const uint UniformChunkBytes = 64 * 1024;

        /// <summary>Bytes in a vertex / index buffer.</summary>
        internal const uint GeometryChunkBytes = 1024 * 1024;

        /// <summary>
        /// The alignment of a uniform slice: D3D11.1 binds ranges in whole multiples of 16 constants (256 bytes), and no
        /// Vulkan device asks for more than 256 (<see cref="GraphicsDevice.UniformBufferMinOffsetAlignment"/> is honoured if it does).
        /// </summary>
        private const uint MinUniformAlignment = 256;

        private readonly GraphicsDevice _gd;
        private readonly bool _rangeBinding;
        private readonly bool _wholeBufferWrites;
        private readonly uint _uniformAlignment;
        private readonly FrameSlot[] _slots = new FrameSlot[FramesInFlight];
        private int _current;
        private bool _open;
        private bool _disposed;

        public FrameUploadRing(GraphicsDevice gd)
        {
            _gd = gd ?? throw new ArgumentNullException(nameof(gd));
            _rangeBinding = gd.Features.BufferRangeBinding;
            // D3D11 writes a Dynamic buffer with Map(WriteDiscard) only when the whole buffer is written; a part goes through a
            // staging copy. Vulkan copies just the bytes used into the mapped memory.
            _wholeBufferWrites = gd.BackendType == GraphicsBackend.Direct3D11;
            _uniformAlignment = Math.Max(MinUniformAlignment, gd.UniformBufferMinOffsetAlignment);
            for (int i = 0; i < _slots.Length; i++) _slots[i] = new FrameSlot(gd.ResourceFactory.CreateFence(signaled: true));
            _current = _slots.Length - 1;
        }

        /// <summary>Whether a frame is being recorded (between <see cref="BeginFrame"/> and <see cref="Submit"/>).</summary>
        public bool IsRecording => _open;

        /// <summary>Uniform slices written in the frame being recorded (diagnostics and tests).</summary>
        public int UniformSlices { get; private set; }

        /// <summary>Uniform buffers this ring holds across all frames in flight (diagnostics and tests).</summary>
        public int UniformBuffers
        {
            get
            {
                int count = 0;
                foreach (var slot in _slots)
                {
                    foreach (var pool in slot.Uniforms.Values) count += pool.Chunks.Count;
                }
                return count;
            }
        }

        /// <summary>
        /// Starts recording a frame: takes the next slot, waiting for the GPU to finish the frame that last used it, and
        /// rewinds its buffers. A frame begun but never submitted is begun again in the same slot.
        /// </summary>
        public void BeginFrame()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_open)
            {
                _current = (_current + 1) % _slots.Length;
                var fence = _slots[_current].Fence;
                if (!fence.Signaled) _gd.WaitForFence(fence);
                // The frame that last used this slot is finished, and with it every frame before: what was retired then
                // is no longer read by the GPU.
                _slots[_current].DisposeRetired();
                _open = true;
            }
            _slots[_current].Rewind();
            UniformSlices = 0;
        }

        /// <summary>
        /// Writes one draw's uniform block and returns the resource set (on <paramref name="layout"/>, whose only element is
        /// that uniform buffer) to bind for the draw. The set is valid until the frame is submitted.
        /// </summary>
        public ResourceSet PushUniform<T>(ResourceLayout layout, in T value) where T : unmanaged
        {
            var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value));
            return PushUniform(layout, bytes);
        }

        /// <summary>Writes one draw's uniform block from raw bytes (see <see cref="PushUniform{T}(ResourceLayout, in T)"/>).</summary>
        public ResourceSet PushUniform(ResourceLayout layout, ReadOnlySpan<byte> bytes)
        {
            var set = ReserveUniform(layout, (uint)bytes.Length, out var destination);
            bytes.CopyTo(destination);
            return set;
        }

        /// <summary>
        /// Takes one draw's uniform slice of <paramref name="size"/> bytes and returns the set to bind with, the caller writing
        /// the block straight into <paramref name="destination"/> (#754: a joint palette is posed into the ring with no copy
        /// in between). The destination holds whatever an earlier frame left there: write every byte the shader reads.
        /// Valid until the frame is submitted.
        /// </summary>
        public ResourceSet ReserveUniform(ResourceLayout layout, uint size, out Span<byte> destination)
        {
            EnsureOpen();
            var slot = _slots[_current];
            var key = new UniformKey(layout, size);
            if (!slot.Uniforms.TryGetValue(key, out var pool))
            {
                uint stride = AlignUp(size, _uniformAlignment);
                int perChunk = _rangeBinding ? (int)Math.Max(1u, UniformChunkBytes / stride) : 1;
                pool = new UniformPool(layout, size, stride, perChunk);
                slot.Uniforms[key] = pool;
            }
            UniformSlices++;
            return pool.Reserve(_gd, out destination);
        }

        /// <summary>
        /// Copies transient vertices (or indices) into this frame's geometry buffer: the buffer and byte offset to bind.
        /// Valid until the frame is submitted.
        /// </summary>
        public (DeviceBuffer Buffer, uint Offset) PushGeometry<T>(ReadOnlySpan<T> data) where T : unmanaged
        {
            EnsureOpen();
            return _slots[_current].Geometry.Push(_gd, MemoryMarshal.AsBytes(data));
        }

        /// <summary>
        /// Copies the frame's slices to the GPU and submits <paramref name="commandList"/> with the slot's fence. Use in place
        /// of <see cref="GraphicsDevice.SubmitCommands(CommandList)"/> for a command list recorded after <see cref="BeginFrame"/>.
        /// </summary>
        public void Submit(CommandList commandList)
        {
            ArgumentNullException.ThrowIfNull(commandList);
            if (!_open)
            {
                // Nothing pushed: an ordinary submission.
                _gd.SubmitCommands(commandList);
                return;
            }
            var slot = _slots[_current];
            foreach (var pool in slot.Uniforms.Values) pool.Upload(_gd, _wholeBufferWrites);
            slot.Geometry.Upload(_gd, _wholeBufferWrites);
            _gd.ResetFence(slot.Fence);
            _gd.SubmitCommands(commandList, slot.Fence);
            _open = false;
        }

        /// <summary>
        /// Disposes <paramref name="resource"/> once the GPU has finished every frame submitted so far and the one being
        /// recorded (<see cref="FramesInFlight"/> frames on), for a texture, framebuffer or resource set replaced while
        /// earlier frames may still use it. On Vulkan a framebuffer or resource set in flight keeps only its image views
        /// alive, not the texture's image: disposing a render target the GPU is still drawing into or sampling frees its
        /// memory under the GPU (an Xid 13 graphics exception and a device reset on NVIDIA, #410). Use for resources only
        /// this ring's command lists use. After <see cref="Dispose"/> it disposes at once.
        /// </summary>
        public void DisposeLater(IDisposable? resource)
        {
            if (resource == null) return;
            if (_disposed)
            {
                resource.Dispose();
                return;
            }
            _slots[_current].Retired.Add(resource);
        }

        /// <summary>Resources waiting in <see cref="DisposeLater"/> (tests).</summary>
        internal int RetiredCount
        {
            get
            {
                int count = 0;
                foreach (var slot in _slots) count += slot.Retired.Count;
                return count;
            }
        }

        /// <summary>Waits until the GPU has finished every frame submitted through this ring.</summary>
        public void WaitIdle()
        {
            if (_disposed) return;
            foreach (var slot in _slots)
            {
                if (!slot.Fence.Signaled) _gd.WaitForFence(slot.Fence);
            }
        }

        private void EnsureOpen()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_open) throw new InvalidOperationException("FrameUploadRing.BeginFrame was not called for this frame.");
        }

        internal static uint AlignUp(uint value, uint alignment) => (value + alignment - 1) / alignment * alignment;

        public void Dispose()
        {
            if (_disposed) return;
            // The GPU may still read the last frames' buffers.
            WaitIdle();
            _disposed = true;
            foreach (var slot in _slots) slot.Dispose();
        }

        private readonly record struct UniformKey(ResourceLayout Layout, uint Size);

        private sealed class FrameSlot : IDisposable
        {
            public FrameSlot(Fence fence) => Fence = fence;

            public Fence Fence { get; }
            public Dictionary<UniformKey, UniformPool> Uniforms { get; } = new();
            public GeometryPool Geometry { get; } = new();
            /// <summary>Resources retired while this slot was current, disposed when it comes round again.</summary>
            public List<IDisposable> Retired { get; } = new();

            public void DisposeRetired()
            {
                foreach (var resource in Retired) resource.Dispose();
                Retired.Clear();
            }

            public void Rewind()
            {
                foreach (var pool in Uniforms.Values) pool.Rewind();
                Geometry.Rewind();
            }

            public void Dispose()
            {
                DisposeRetired();
                foreach (var pool in Uniforms.Values) pool.Dispose();
                Uniforms.Clear();
                Geometry.Dispose();
                Fence.Dispose();
            }
        }

        /// <summary>A buffer of a pool with its CPU copy and, for uniforms, a resource set per slice.</summary>
        private sealed class Chunk : IDisposable
        {
            public Chunk(DeviceBuffer buffer, int sets)
            {
                Buffer = buffer;
                Cpu = new byte[buffer.SizeInBytes];
                Sets = sets > 0 ? new ResourceSet?[sets] : Array.Empty<ResourceSet?>();
            }

            public DeviceBuffer Buffer { get; }
            public byte[] Cpu { get; }
            public ResourceSet?[] Sets { get; }
            public uint Used { get; set; }

            public unsafe void Upload(GraphicsDevice gd, bool wholeBuffer)
            {
                if (Used == 0) return;
                uint size = wholeBuffer ? Buffer.SizeInBytes : Used;
                fixed (byte* source = Cpu) gd.UpdateBuffer(Buffer, 0, (IntPtr)source, size);
            }

            public void Dispose()
            {
                foreach (var set in Sets) set?.Dispose();
                Buffer.Dispose();
            }
        }

        private sealed class UniformPool : IDisposable
        {
            private readonly ResourceLayout _layout;
            private readonly uint _size;
            private readonly uint _stride;
            private readonly int _perChunk;
            private int _chunk;
            private int _index;

            public UniformPool(ResourceLayout layout, uint size, uint stride, int perChunk)
            {
                _layout = layout;
                _size = size;
                _stride = stride;
                _perChunk = perChunk;
            }

            public List<Chunk> Chunks { get; } = new();

            public void Rewind()
            {
                foreach (var chunk in Chunks) chunk.Used = 0;
                _chunk = 0;
                _index = 0;
            }

            public ResourceSet Reserve(GraphicsDevice gd, out Span<byte> destination)
            {
                if (_index == _perChunk)
                {
                    _chunk++;
                    _index = 0;
                }
                if (_chunk == Chunks.Count)
                {
                    uint bufferSize = _perChunk == 1 ? AlignUp(_size, 16) : _stride * (uint)_perChunk;
                    var buffer = gd.ResourceFactory.CreateBuffer(new BufferDescription(bufferSize, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
                    Chunks.Add(new Chunk(buffer, _perChunk));
                }
                var chunk = Chunks[_chunk];
                uint offset = (uint)_index * _stride;
                destination = chunk.Cpu.AsSpan((int)offset, (int)_size);
                chunk.Used = offset + _size;
                var set = chunk.Sets[_index] ??= gd.ResourceFactory.CreateResourceSet(new ResourceSetDescription(_layout,
                    _perChunk == 1 ? chunk.Buffer : new DeviceBufferRange(chunk.Buffer, offset, _stride)));
                _index++;
                return set;
            }

            public void Upload(GraphicsDevice gd, bool wholeBuffer)
            {
                for (int i = 0; i <= _chunk && i < Chunks.Count; i++) Chunks[i].Upload(gd, wholeBuffer);
            }

            public void Dispose()
            {
                foreach (var chunk in Chunks) chunk.Dispose();
                Chunks.Clear();
            }
        }

        private sealed class GeometryPool : IDisposable
        {
            /// <summary>Slices start on 16 bytes (any vertex or index offset is valid there).</summary>
            private const uint Alignment = 16;

            private readonly List<Chunk> _chunks = new();
            private int _chunk;

            public void Rewind()
            {
                foreach (var chunk in _chunks) chunk.Used = 0;
                _chunk = 0;
            }

            public (DeviceBuffer Buffer, uint Offset) Push(GraphicsDevice gd, ReadOnlySpan<byte> bytes)
            {
                uint size = (uint)bytes.Length;
                while (true)
                {
                    if (_chunk == _chunks.Count)
                    {
                        uint bufferSize = Math.Max(GeometryChunkBytes, AlignUp(size, Alignment));
                        var buffer = gd.ResourceFactory.CreateBuffer(new BufferDescription(bufferSize,
                            BufferUsage.VertexBuffer | BufferUsage.IndexBuffer | BufferUsage.Dynamic));
                        _chunks.Add(new Chunk(buffer, 0));
                    }
                    var chunk = _chunks[_chunk];
                    uint offset = AlignUp(chunk.Used, Alignment);
                    if (offset + size <= chunk.Buffer.SizeInBytes)
                    {
                        bytes.CopyTo(chunk.Cpu.AsSpan((int)offset));
                        chunk.Used = offset + size;
                        return (chunk.Buffer, offset);
                    }
                    _chunk++;
                }
            }

            public void Upload(GraphicsDevice gd, bool wholeBuffer)
            {
                for (int i = 0; i <= _chunk && i < _chunks.Count; i++) _chunks[i].Upload(gd, wholeBuffer);
            }

            public void Dispose()
            {
                foreach (var chunk in _chunks) chunk.Dispose();
                _chunks.Clear();
            }
        }
    }
}

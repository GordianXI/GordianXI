// src/Gordian.App/Graphics/CaptureReadback.cs
using System;
using System.Collections.Concurrent;
using System.Threading;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Reads the capture's frames back from the GPU with as little as possible on the render thread
    /// (<c>docs/events/capture-mode.md</c>). The render thread reserves a staging texture before its frame (outside the GPU
    /// lock), copies the finished back buffer into it and submits the copy with a fence. The capture's worker thread waits
    /// for that fence, then maps the texture under the GPU lock, takes its rows and gives the texture back. A frame only
    /// waits when every staging texture is still with the worker.
    /// </summary>
    internal sealed class CaptureReadback : IDisposable
    {
        /// <summary>Staging textures in the ring: the frame being drawn, and three the worker may still be reading.</summary>
        public const int Slots = 4;

        /// <summary>One staging texture with its fence and the command list that copies into it.</summary>
        internal sealed class Slot
        {
            public Texture? Staging;
            public Fence? Fence;
            public CommandList? Commands;
            public bool Recording;
        }

        /// <summary>
        /// The rows of a frame read back (each <paramref name="rowPitch"/> bytes apart, <paramref name="width"/> x
        /// <paramref name="height"/> 32-bit pixels in the back buffer's byte order), valid during the call.
        /// </summary>
        public delegate void RowsRead(ReadOnlySpan<byte> rows, int width, int height, int rowPitch);

        private readonly ConcurrentQueue<Slot> _free = new();
        private readonly SemaphoreSlim _freeCount = new(0, Slots);
        private Slot? _reserved;

        public CaptureReadback()
        {
            for (int i = 0; i < Slots; i++) Give(new Slot());
        }

        /// <summary>
        /// Holds a staging texture for this frame's copy (render thread, outside the GPU lock), waiting while all of them are
        /// with the worker. False when <paramref name="token"/> is cancelled first.
        /// </summary>
        public bool Reserve(CancellationToken token)
        {
            if (_reserved != null) return true;
            try
            {
                _freeCount.Wait(token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            _free.TryDequeue(out _reserved);
            return _reserved != null;
        }

        /// <summary>
        /// Copies <paramref name="source"/> (the back buffer, before present) into the reserved staging texture and submits
        /// the copy with its fence (render thread, under the GPU lock). Returns the slot for <see cref="Read"/>, or null when
        /// none was reserved.
        /// </summary>
        public Slot? Copy(GraphicsDevice gd, Texture source)
        {
            var slot = _reserved;
            if (slot == null) return null;
            _reserved = null;
            try
            {
                if (slot.Staging is not { } staging || staging.Width != source.Width || staging.Height != source.Height || staging.Format != source.Format)
                {
                    slot.Staging?.Dispose();
                    slot.Staging = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
                        source.Width, source.Height, 1, 1, source.Format, TextureUsage.Staging));
                }
                slot.Fence ??= gd.ResourceFactory.CreateFence(signaled: false);
                slot.Commands ??= gd.ResourceFactory.CreateCommandList();
                gd.ResetFence(slot.Fence);
                FrameRecording.Begin(gd, slot.Commands, ref slot.Recording);
                slot.Commands.CopyTexture(source, slot.Staging);
                FrameRecording.End(slot.Commands, ref slot.Recording);
                gd.SubmitCommands(slot.Commands, slot.Fence);
                return slot;
            }
            catch
            {
                Give(slot);
                throw;
            }
        }

        /// <summary>
        /// Reads a copied frame (worker thread, outside the GPU lock): waits for its fence, maps the staging texture under
        /// <paramref name="gpuLock"/> and hands its rows to <paramref name="read"/>, then gives the slot back.
        /// </summary>
        public void Read(GraphicsDevice gd, object gpuLock, Slot slot, RowsRead read)
        {
            try
            {
                if (slot.Staging is not { } staging || slot.Fence is not { } fence) return;
                if (!fence.Signaled) gd.WaitForFence(fence);
                lock (gpuLock)
                {
                    var mapped = gd.Map(staging, MapMode.Read, 0);
                    try
                    {
                        unsafe
                        {
                            var rows = new ReadOnlySpan<byte>((void*)mapped.Data, (int)mapped.SizeInBytes);
                            read(rows, (int)staging.Width, (int)staging.Height, (int)mapped.RowPitch);
                        }
                    }
                    finally
                    {
                        gd.Unmap(staging, 0);
                    }
                }
            }
            finally
            {
                Give(slot);
            }
        }

        /// <summary>Gives back a slot whose frame will not be read.</summary>
        public void Give(Slot slot)
        {
            _free.Enqueue(slot);
            _freeCount.Release();
        }

        /// <summary>Call under the GPU lock, once the worker reads no slot.</summary>
        public void Dispose()
        {
            if (_reserved != null) Give(_reserved);
            _reserved = null;
            while (_free.TryDequeue(out var slot))
            {
                slot.Staging?.Dispose();
                slot.Fence?.Dispose();
                slot.Commands?.Dispose();
            }
        }
    }
}

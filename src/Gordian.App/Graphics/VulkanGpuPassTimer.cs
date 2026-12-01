// src/Gordian.App/Graphics/VulkanGpuPassTimer.cs
using System;
using NeoVeldrid;
using Silk.NET.Vulkan;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Vulkan pass timing (#381) with timestamp queries: NeoVeldrid has no query API, so this timer works on the device's
    /// own handles (<see cref="GraphicsDevice.GetVulkanInfo"/>). Each timestamp is a small pre-recorded command buffer
    /// (<c>vkCmdWriteTimestamp</c> at the bottom of the pipe, the frame's first also resetting its slot of the query pool)
    /// submitted on the graphics queue between the viewport's own submissions, so it lands after the work submitted before
    /// it: a pass's start mark right before the pass's submission, its end mark right after. A ring of slots is read back a
    /// few frames later with <c>vkGetQueryPoolResults</c> (each written stamp) without the wait flag, so
    /// measuring never waits for the GPU; a frame that finds no free slot is skipped. Ticks become milliseconds through the
    /// device's <c>timestampPeriod</c> (nanoseconds per tick), masked to the queue family's <c>timestampValidBits</c>.
    /// Written from the Vulkan specification (Khronos, "Queries" chapter: timestamp queries). Every call is made under the
    /// device's GPU lock, which also serialises this timer's queue submissions with NeoVeldrid's. Works on MoltenVK (#392).
    /// </summary>
    internal sealed unsafe class VulkanGpuPassTimer : GpuPassTimer
    {
        /// <summary>Frames in flight the ring covers; a frame finds no free slot only if the GPU is that far behind.</summary>
        private const int RingSize = 5;

        private const int StampsPerFrame = StampCount;

        private readonly Vk _vk;
        private readonly Device _device;
        private readonly Queue _queue;
        private readonly QueryPool _pool;
        private readonly CommandPool _commandPool;
        private readonly CommandBuffer[] _buffers = new CommandBuffer[RingSize * StampsPerFrame];
        private readonly bool[] _pending = new bool[RingSize];
        private readonly int[] _written = new int[RingSize];
        private readonly double _nanosecondsPerTick;
        private readonly ulong _validMask;
        private readonly float[] _latest = new float[PassCount];
        private int _current = -1;
        private int _next;
        private bool _hasLatest;
        private bool _disposed;

        public VulkanGpuPassTimer(GraphicsDevice device)
        {
            var info = device.GetVulkanInfo();
            _vk = Vk.GetApi();
            var instance = new Instance(info.Instance);
            _device = new Device(info.Device);
            _vk.CurrentInstance = instance;
            _vk.CurrentDevice = _device;
            _queue = new Queue(info.GraphicsQueue);
            var physical = new PhysicalDevice(info.PhysicalDevice);

            var properties = _vk.GetPhysicalDeviceProperties(physical);
            _nanosecondsPerTick = properties.Limits.TimestampPeriod;
            uint familyCount = 0;
            _vk.GetPhysicalDeviceQueueFamilyProperties(physical, &familyCount, null);
            var families = new QueueFamilyProperties[familyCount];
            fixed (QueueFamilyProperties* familyPtr = families) _vk.GetPhysicalDeviceQueueFamilyProperties(physical, &familyCount, familyPtr);
            uint family = info.GraphicsQueueFamilyIndex;
            uint validBits = family < familyCount ? families[family].TimestampValidBits : 0;
            if (validBits == 0 || _nanosecondsPerTick <= 0)
                throw new NotSupportedException("the graphics queue has no timestamps");
            _validMask = validBits >= 64 ? ulong.MaxValue : (1UL << (int)validBits) - 1;

            try
            {
                var poolInfo = new QueryPoolCreateInfo
                {
                    SType = StructureType.QueryPoolCreateInfo,
                    QueryType = QueryType.Timestamp,
                    QueryCount = (uint)(RingSize * StampsPerFrame),
                };
                QueryPool pool;
                Check(_vk.CreateQueryPool(_device, &poolInfo, null, &pool), "vkCreateQueryPool");
                _pool = pool;

                var commandPoolInfo = new CommandPoolCreateInfo
                {
                    SType = StructureType.CommandPoolCreateInfo,
                    QueueFamilyIndex = family,
                };
                CommandPool commandPool;
                Check(_vk.CreateCommandPool(_device, &commandPoolInfo, null, &commandPool), "vkCreateCommandPool");
                _commandPool = commandPool;

                var allocate = new CommandBufferAllocateInfo
                {
                    SType = StructureType.CommandBufferAllocateInfo,
                    CommandPool = _commandPool,
                    Level = CommandBufferLevel.Primary,
                    CommandBufferCount = (uint)_buffers.Length,
                };
                fixed (CommandBuffer* buffers = _buffers) Check(_vk.AllocateCommandBuffers(_device, &allocate, buffers), "vkAllocateCommandBuffers");

                // Recorded once: a slot's first stamp resets the slot's queries, then every stamp writes its own query.
                for (int slot = 0; slot < RingSize; slot++)
                {
                    for (int stamp = 0; stamp < StampsPerFrame; stamp++)
                    {
                        var cb = _buffers[slot * StampsPerFrame + stamp];
                        var begin = new CommandBufferBeginInfo
                        {
                            SType = StructureType.CommandBufferBeginInfo,
                            Flags = CommandBufferUsageFlags.SimultaneousUseBit,
                        };
                        Check(_vk.BeginCommandBuffer(cb, &begin), "vkBeginCommandBuffer");
                        uint first = (uint)(slot * StampsPerFrame);
                        if (stamp == 0) _vk.CmdResetQueryPool(cb, _pool, first, StampsPerFrame);
                        _vk.CmdWriteTimestamp(cb, PipelineStageFlags.BottomOfPipeBit, _pool, first + (uint)stamp);
                        Check(_vk.EndCommandBuffer(cb), "vkEndCommandBuffer");
                    }
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static void Check(Result result, string call)
        {
            if (result != Result.Success) throw new InvalidOperationException($"{call} failed: {result}");
        }

        public override bool IsSupported => true;
        public override string Description => "Vulkan timestamp queries";

        public override void BeginFrame()
        {
            if (_disposed) return;
            Collect();
            _current = -1;
            // Take the next slot whose results have been read; none free means the GPU is far behind, so skip this frame.
            for (int i = 0; i < RingSize; i++)
            {
                int slot = (_next + i) % RingSize;
                if (_pending[slot]) continue;
                _current = slot;
                _next = (slot + 1) % RingSize;
                break;
            }
            if (_current < 0) return;
            _written[_current] = 0;
            if (!Submit(0)) _current = -1;
        }

        public override void BeginPass(ViewportPass pass)
        {
            if (_current < 0 || (_written[_current] & (1 << BeginStamp(pass))) != 0) return;
            if (!Submit(BeginStamp(pass))) _current = -1;
        }

        public override void EndPass(ViewportPass pass)
        {
            if (_current < 0) return;
            if (!Submit(EndStamp(pass))) _current = -1;
        }

        public override void EndFrame()
        {
            if (_current < 0) return;
            _pending[_current] = true;
            _current = -1;
        }

        /// <summary>Submits one stamp of the current slot; false (the frame is dropped) when the queue refuses it.</summary>
        private bool Submit(int stamp)
        {
            var cb = _buffers[_current * StampsPerFrame + stamp];
            var submit = new SubmitInfo
            {
                SType = StructureType.SubmitInfo,
                CommandBufferCount = 1,
                PCommandBuffers = &cb,
            };
            if (_vk.QueueSubmit(_queue, 1, &submit, default) != Result.Success) return false;
            _written[_current] |= 1 << stamp;
            return true;
        }

        /// <summary>Reads every pending slot whose results are ready, keeping the newest frame's times.</summary>
        private void Collect()
        {
            Span<ulong> stamps = stackalloc ulong[StampsPerFrame];
            // Oldest first, so the newest ready frame is the one kept.
            for (int i = 0; i < RingSize; i++)
            {
                int slot = (_next + i) % RingSize;
                if (!_pending[slot]) continue;
                // Only the stamps written this frame: an unwritten query would never become available.
                int written = _written[slot];
                Result result = Result.Success;
                fixed (ulong* data = stamps)
                {
                    for (int s = 0; s < StampsPerFrame && result == Result.Success; s++)
                    {
                        if ((written & (1 << s)) == 0) continue;
                        result = _vk.GetQueryPoolResults(_device, _pool, (uint)(slot * StampsPerFrame + s), 1,
                            sizeof(ulong), data + s, sizeof(ulong), QueryResultFlags.Result64Bit);
                    }
                }
                if (result == Result.NotReady) continue;
                _pending[slot] = false;
                if (result != Result.Success) continue;
                PassTimes(stamps, written, _nanosecondsPerTick / 1_000_000.0, _validMask, _latest);
                _hasLatest = true;
            }
        }

        public override bool TryReadLatest(Span<float> passMs)
        {
            if (!_hasLatest) return false;
            _latest.AsSpan(0, Math.Min(PassCount, passMs.Length)).CopyTo(passMs);
            return true;
        }

        public override void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            // The stamps already submitted must finish before their buffers and queries go (under the GPU lock).
            if (_device.Handle != IntPtr.Zero && _queue.Handle != IntPtr.Zero) _vk.QueueWaitIdle(_queue);
            if (_commandPool.Handle != 0) _vk.DestroyCommandPool(_device, _commandPool, null);
            if (_pool.Handle != 0) _vk.DestroyQueryPool(_device, _pool, null);
            _vk.Dispose();
        }
    }
}

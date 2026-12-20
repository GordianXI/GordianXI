// src/Gordian.Core/Diagnostics/AllocationRate.cs
using System;
using System.Runtime;

namespace Gordian.Core.Diagnostics
{
    /// <summary>
    /// The managed allocation rate the performance displays show, in bytes per second, from the runtime's allocated-bytes
    /// totals (#1383).
    /// <para>
    /// Under Server GC with dynamic adaptation (the client's settings) .NET 10 sums the per-heap totals over the heaps in
    /// use only, so the raw total drops by a heap's bytes when the GC stops using that heap and jumps back when it uses it
    /// again (dotnet/runtime#122299, fixed by dotnet/runtime#131069 on main, not yet in a 10.0 release). The cheap
    /// <see cref="GC.GetTotalAllocatedBytes(bool)"/> with <c>precise: false</c> never reports less than it has before, so
    /// after a drop it stands still until the remaining heaps catch up: 40 s seen in the App tests on 10.0.16, 13 s in a
    /// bare program on 10.0.9, which reads as 0 MB/s while the client allocates. The precise reading does not stand still
    /// but moves backwards and forwards with the heap count (-30 GB and +60 GB in one interval in the bare program), and it
    /// pauses every thread to read: 0.05 to 1.4 ms measured with 4 to 64 busy threads, too dear to take twice a second all
    /// the time.
    /// </para>
    /// <para>
    /// So the cheap total is read each sample, and under Server GC the precise one only while the cheap one stands still
    /// (a stall, or nothing allocated since the last sample), for the sample after it moves again, and for the first
    /// interval. A delta is only ever taken between two readings of the same kind: the two kinds were seen
    /// 14 MB apart in the test host. The heap count only changes during a collection, so a delta with no collection in its
    /// interval is exact, and with workstation GC there is one heap and every delta is. Under Server GC a delta across a
    /// collection is taken only when it is not negative and no larger than the heap could have held
    /// (<see cref="MaxBytesPerCollection"/>); otherwise the heap count changed and the last rate is kept for that sample, as
    /// it is for the first sample of a stall (no precise reading to measure from yet). Sampling forces no collection and
    /// allocates nothing unless a collection happened since the last sample.
    /// </para>
    /// </summary>
    public sealed class AllocationRate
    {
        private readonly IAllocationCounters _counters;
        private bool _started;
        private long _lastTimestamp;
        private long _lastApproximate;
        private long _lastPrecise;
        private bool _hasPrecise;
        private int _lastCollections;

        /// <summary>Reads the runtime's counters.</summary>
        public AllocationRate() : this(RuntimeAllocationCounters.Instance) { }

        internal AllocationRate(IAllocationCounters counters)
        {
            _counters = counters ?? throw new ArgumentNullException(nameof(counters));
        }

        /// <summary>Bytes allocated per second over the last accepted interval; 0 before the second sample.</summary>
        public double BytesPerSecond { get; private set; }

        /// <summary>
        /// Reads the counters and updates <see cref="BytesPerSecond"/> over the time since the previous sample
        /// (<paramref name="timestamp"/> in <see cref="System.Diagnostics.Stopwatch"/> ticks). The caller decides how often;
        /// a sample at or before the last one's timestamp does nothing.
        /// </summary>
        public void Sample(long timestamp)
        {
            if (_started && timestamp <= _lastTimestamp) return;
            // A collection that ends between the count and the reading shows in the next count, so each interval runs from
            // the count before the previous reading to the count after this one.
            int collectionsBefore = _counters.CollectionCount();
            long approximate = _counters.ApproximateAllocatedBytes();
            if (!_started)
            {
                // Under Server GC the first interval is measured with the precise reading, so it is right even when the
                // cheap total is already standing still.
                _started = true;
                _hasPrecise = _counters.HeapCountCanChange;
                if (_hasPrecise) _lastPrecise = _counters.PreciseAllocatedBytes();
                Remember(timestamp, approximate, collectionsBefore);
                return;
            }
            // With one heap the cheap total cannot stall, so standing still there means nothing was allocated.
            bool stalled = approximate <= _lastApproximate && _counters.HeapCountCanChange;
            bool measured = true;
            long delta = 0;
            if (stalled || _hasPrecise)
            {
                long precise = _counters.PreciseAllocatedBytes();
                if (_hasPrecise) delta = precise - _lastPrecise;
                else measured = false; // the stall's first sample: nothing of the same kind to measure from
                _lastPrecise = precise;
                _hasPrecise = stalled;
            }
            else
            {
                delta = approximate - _lastApproximate;
            }

            if (measured)
            {
                int collections = _counters.CollectionCount() - _lastCollections;
                double seconds = (timestamp - _lastTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
                if (collections == 0 || !_counters.HeapCountCanChange)
                {
                    // The heap count did not change: exact, and below zero only by the threads' unused allocation buffers.
                    BytesPerSecond = Math.Max(0, delta) / seconds;
                }
                else if (delta >= 0 && delta <= (collections + 1L) * MaxBytesPerCollection())
                {
                    BytesPerSecond = delta / seconds;
                }
                // Otherwise the heap count changed in the interval: keep the last rate.
            }
            Remember(timestamp, approximate, collectionsBefore);
        }

        /// <summary>
        /// The most that can be allocated between two collections: new objects go into gen0 or the large and pinned object
        /// heaps, and everything allocated since the earlier collection is still there when the later one starts. The last
        /// collection's sizes stand for every collection in the interval. Read only after a collection, as
        /// <see cref="GC.GetGCMemoryInfo()"/> allocates.
        /// </summary>
        private long MaxBytesPerCollection() => Math.Max(1L, _counters.NewObjectBytesAtLastCollection());

        private void Remember(long timestamp, long approximate, int collections)
        {
            _lastTimestamp = timestamp;
            _lastApproximate = approximate;
            _lastCollections = collections;
        }
    }

    /// <summary>The runtime readings <see cref="AllocationRate"/> uses, so tests can feed it a heap-count change.</summary>
    internal interface IAllocationCounters
    {
        /// <summary>Whether the GC can change its heap count (Server GC); with workstation GC there is one heap.</summary>
        bool HeapCountCanChange { get; }

        /// <summary>Collections so far, of every generation (<see cref="GC.CollectionCount"/> of generation 0).</summary>
        int CollectionCount();

        /// <summary><see cref="GC.GetTotalAllocatedBytes(bool)"/>, not precise.</summary>
        long ApproximateAllocatedBytes();

        /// <summary><see cref="GC.GetTotalAllocatedBytes(bool)"/>, precise: pauses every thread to read.</summary>
        long PreciseAllocatedBytes();

        /// <summary>
        /// The size of gen0 and the large and pinned object heaps when the last completed collection started, where new
        /// objects go; 0 before the first one completes.
        /// </summary>
        long NewObjectBytesAtLastCollection();
    }

    /// <summary>The runtime's own counters.</summary>
    internal sealed class RuntimeAllocationCounters : IAllocationCounters
    {
        /// <summary>The one instance.</summary>
        public static readonly RuntimeAllocationCounters Instance = new RuntimeAllocationCounters();

        private RuntimeAllocationCounters() { }

        /// <inheritdoc/>
        public bool HeapCountCanChange => GCSettings.IsServerGC;

        /// <inheritdoc/>
        public int CollectionCount() => GC.CollectionCount(0);

        /// <inheritdoc/>
        public long ApproximateAllocatedBytes() => GC.GetTotalAllocatedBytes(precise: false);

        /// <inheritdoc/>
        public long PreciseAllocatedBytes() => GC.GetTotalAllocatedBytes(precise: true);

        /// <inheritdoc/>
        public long NewObjectBytesAtLastCollection()
        {
            // GenerationInfo: gen0, gen1, gen2, the large object heap, the pinned object heap.
            ReadOnlySpan<GCGenerationInfo> generations = GC.GetGCMemoryInfo().GenerationInfo;
            long bytes = 0;
            for (int i = 0; i < generations.Length; i++)
            {
                if (i != 1 && i != 2) bytes += generations[i].SizeBeforeBytes;
            }
            return bytes;
        }
    }
}

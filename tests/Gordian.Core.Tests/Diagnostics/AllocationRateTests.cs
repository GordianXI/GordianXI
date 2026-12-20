// tests/Gordian.Core.Tests/Diagnostics/AllocationRateTests.cs
using System;
using System.Diagnostics;
using Gordian.Core.Diagnostics;
using Xunit;

namespace Gordian.Core.Tests.Diagnostics
{
    public sealed class AllocationRateTests
    {
        private const long MB = 1024 * 1024;
        private static readonly long Second = Stopwatch.Frequency;

        /// <summary>
        /// Runtime counters as .NET 10 shows them under Server GC with dynamic adaptation (#1383): the raw total sums the
        /// heaps in use, the cheap reading never goes below its highest value, the precise one is the raw total.
        /// </summary>
        private sealed class FakeCounters : IAllocationCounters
        {
            /// <summary>Bytes allocated so far, on every heap.</summary>
            public long Allocated;
            /// <summary>Bytes the heaps out of use allocated before they left; not in the runtime's total.</summary>
            public long Frozen;
            public int Collections;
            public long NewObjectBytes = 200 * MB;
            public bool ServerGc = true;
            public int PreciseReads;
            public int HeapReads;
            private long _highest;

            private long Raw => Allocated - Frozen;

            public bool HeapCountCanChange => ServerGc;

            public int CollectionCount() => Collections;

            public long ApproximateAllocatedBytes()
            {
                _highest = Math.Max(_highest, Raw);
                return _highest;
            }

            public long PreciseAllocatedBytes()
            {
                PreciseReads++;
                return Raw;
            }

            public long NewObjectBytesAtLastCollection()
            {
                HeapReads++;
                return NewObjectBytes;
            }

            /// <summary>A collection that stops using heaps holding <paramref name="bytes"/> (negative: uses them again).</summary>
            public void Collect(long frozenChange = 0)
            {
                Collections++;
                Frozen += frozenChange;
            }
        }

        [Fact]
        public void Steady_UsesTheCheapTotalOnly()
        {
            var counters = new FakeCounters { Allocated = 100 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            Assert.Equal(0, rate.BytesPerSecond);
            int startReads = counters.PreciseReads;

            counters.Allocated += 4 * MB;
            rate.Sample(2 * Second); // measured from the first sample's precise reading
            Assert.Equal(4 * MB, rate.BytesPerSecond);
            int reads = counters.PreciseReads;

            for (int i = 3; i < 10; i++)
            {
                counters.Allocated += 2 * MB;
                rate.Sample(i * Second);
                Assert.Equal(2 * MB, rate.BytesPerSecond);
            }
            Assert.Equal(reads, counters.PreciseReads);
            Assert.True(startReads >= 1);
        }

        [Fact]
        public void HeapCountDrop_RateKeepsMovingWhileTheCheapTotalStandsStill()
        {
            var counters = new FakeCounters { Allocated = 1000 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 3 * MB;
            rate.Sample(2 * Second);

            // The GC stops using heaps that had allocated 400 MB: the runtime's total drops below its highest reading.
            counters.Collect(frozenChange: 400 * MB);
            counters.Allocated += 3 * MB;
            rate.Sample(3 * Second);
            Assert.Equal(3 * MB, rate.BytesPerSecond); // the stall's first sample: the last rate is kept

            long stalledTotal = counters.ApproximateAllocatedBytes();
            for (int i = 4; i < 20; i++)
            {
                counters.Allocated += 5 * MB;
                rate.Sample(i * Second);
                Assert.Equal(stalledTotal, counters.ApproximateAllocatedBytes()); // what the old rate read as 0 MB/s
                Assert.Equal(5 * MB, rate.BytesPerSecond);
            }
        }

        [Fact]
        public void HeapCountDrop_WhileReadingPrecisely_KeepsTheLastRate()
        {
            var counters = new FakeCounters { Allocated = 1000 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 2 * MB;
            rate.Sample(2 * Second);
            rate.Sample(3 * Second); // idle: the next interval is measured with the precise reading
            Assert.Equal(2 * MB, rate.BytesPerSecond);
            int reads = counters.PreciseReads;

            // Then the GC stops using heaps that had allocated 400 MB: the precise total goes back 399 MB.
            counters.Collect(frozenChange: 400 * MB);
            counters.Allocated += 1 * MB;
            rate.Sample(4 * Second);
            Assert.Equal(reads + 1, counters.PreciseReads);
            Assert.Equal(2 * MB, rate.BytesPerSecond);
        }

        [Fact]
        public void HeapCountRise_JumpIsNotTakenAsAllocation()
        {
            var counters = new FakeCounters { Allocated = 5000 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Collect(frozenChange: 2000 * MB);
            counters.Allocated += 2 * MB;
            rate.Sample(2 * Second);
            counters.Allocated += 2 * MB;
            rate.Sample(3 * Second);
            Assert.Equal(2 * MB, rate.BytesPerSecond);

            // The GC uses the heaps again: their 2000 MB come back into the total in one collection.
            counters.Collect(frozenChange: -2000 * MB);
            counters.Allocated += 2 * MB;
            rate.Sample(4 * Second);
            Assert.Equal(2 * MB, rate.BytesPerSecond);

            counters.Allocated += 6 * MB;
            rate.Sample(5 * Second);
            Assert.Equal(6 * MB, rate.BytesPerSecond);
        }

        [Fact]
        public void CollectionWithoutHeapCountChange_IsMeasured()
        {
            var counters = new FakeCounters { Allocated = 100 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 50 * MB;
            counters.Collect();
            counters.Collect();
            rate.Sample(2 * Second);
            Assert.Equal(50 * MB, rate.BytesPerSecond);
            Assert.True(counters.HeapReads > 0);

            int heapReads = counters.HeapReads;
            counters.Allocated += 1 * MB;
            rate.Sample(3 * Second);
            Assert.Equal(1 * MB, rate.BytesPerSecond);
            Assert.Equal(heapReads, counters.HeapReads); // no collection: no GC memory info read (it allocates)
        }

        [Fact]
        public void Idle_ReadsZero()
        {
            var counters = new FakeCounters { Allocated = 100 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 8 * MB;
            rate.Sample(2 * Second);
            Assert.Equal(8 * MB, rate.BytesPerSecond);
            rate.Sample(3 * Second); // standing still: idle or a stall, so it is measured from here with the precise reading
            Assert.Equal(8 * MB, rate.BytesPerSecond);
            rate.Sample(4 * Second);
            Assert.Equal(0, rate.BytesPerSecond);
        }

        [Fact]
        public void WorkstationGc_IdleReadsZeroWithoutThePreciseReading()
        {
            var counters = new FakeCounters { Allocated = 100 * MB, ServerGc = false };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 8 * MB;
            rate.Sample(2 * Second);
            Assert.Equal(8 * MB, rate.BytesPerSecond);
            rate.Sample(3 * Second);
            Assert.Equal(0, rate.BytesPerSecond);
            Assert.Equal(0, counters.PreciseReads);
        }

        [Fact]
        public void WorkstationGc_TakesEveryDeltaAcrossCollections()
        {
            var counters = new FakeCounters { Allocated = 100 * MB, ServerGc = false, NewObjectBytes = 10 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 500 * MB;
            counters.Collect();
            rate.Sample(2 * Second);
            Assert.Equal(500 * MB, rate.BytesPerSecond);
            Assert.Equal(0, counters.HeapReads);
            Assert.Equal(0, counters.PreciseReads);
        }

        [Fact]
        public void SameTimestamp_KeepsTheRate()
        {
            var counters = new FakeCounters { Allocated = 100 * MB };
            var rate = new AllocationRate(counters);
            rate.Sample(Second);
            counters.Allocated += 8 * MB;
            rate.Sample(2 * Second);
            counters.Allocated += 1 * MB;
            int reads = counters.PreciseReads;
            rate.Sample(2 * Second);
            Assert.Equal(8 * MB, rate.BytesPerSecond);
            Assert.Equal(reads, counters.PreciseReads);
        }

        [Fact]
        public void Runtime_MeasuresAnAllocation()
        {
            var rate = new AllocationRate();
            long t0 = Stopwatch.GetTimestamp();
            rate.Sample(t0);
            byte[] buffer = new byte[4 * MB];
            rate.Sample(t0 + Second);
            Assert.True(rate.BytesPerSecond > 0);
            GC.KeepAlive(buffer);
        }
    }
}

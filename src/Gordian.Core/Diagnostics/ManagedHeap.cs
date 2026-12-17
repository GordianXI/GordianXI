using System;

namespace Gordian.Core.Diagnostics
{
    /// <summary>The managed heap size the performance displays show.</summary>
    public static class ManagedHeap
    {
        /// <summary>
        /// The memory in use when the last collection of any kind ended: its heap size less its free space. What was
        /// allocated since is not in it, so it steps at each collection. Before the first collection nothing has been freed,
        /// so it is everything allocated so far.
        /// <para>
        /// Not <see cref="GC.GetTotalMemory"/> (#1378): between collections that counts gen0 only up to the region being
        /// allocated from, but subtracts the free space of every gen0 region. When pinned objects leave many mostly free
        /// regions behind it reads too low by up to that free space, below zero when little else is in use. Seen on .NET
        /// 10.0.16: 3.4 MB for a real 10.3 MB in a bare program, and -4 to -14 MB in the App tests.
        /// </para>
        /// Reading it forces no collection.
        /// </summary>
        /// <param name="lastGc">The last collection: <see cref="GC.GetGCMemoryInfo(GCKind)"/> with <see cref="GCKind.Any"/>.</param>
        public static long SizeAtLastGc(in GCMemoryInfo lastGc) =>
            lastGc.Index == 0 ? GC.GetTotalAllocatedBytes(precise: false) : lastGc.HeapSizeBytes - lastGc.FragmentedBytes;
    }
}

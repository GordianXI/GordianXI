using System;

namespace Gordian.Tests.Shared;

/// <summary>Checks that code which runs every frame allocates nothing.</summary>
internal static class AllocationCheck
{
    private const int Passes = 5;

    /// <summary>
    /// The bytes every pass of <paramref name="work"/> allocates on this thread: the lowest of up to five passes, so 0 as
    /// soon as one allocates nothing. An allocation the work makes shows in every pass, so it still fails the test.
    /// <para>
    /// One pass is not enough (#1374): <see cref="GC.GetAllocatedBytesForCurrentThread"/> can rise without any allocation
    /// while the runtime runs a background collection for other threads, by up to the unused part of this thread's 8 KB
    /// allocation buffer. Seen on .NET 10.0.16 in a bare console program and around the viewport's resize check in the
    /// parallel App suite (12-16 times in 35 s, 640-6,976 bytes), and never with <c>DOTNET_gcConcurrent=0</c>. The
    /// collection counts do not change in such a pass, so they cannot tell it apart.
    /// </para>
    /// </summary>
    public static long BytesPerPass(Action work)
    {
        long lowest = long.MaxValue;
        for (int pass = 0; pass < Passes && lowest != 0; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            work();
            lowest = Math.Min(lowest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return lowest;
    }
}

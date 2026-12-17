using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Gordian.Core.Diagnostics;
using Xunit;

namespace Gordian.Core.Tests.Diagnostics
{
    /// <summary>The heap size the performance displays show (#1378).</summary>
    public class ManagedHeapTests
    {
        [Fact]
        public void SizeAtLastGc_IsNotLoweredByMostlyFreeGen0Regions()
        {
            var kept = new byte[10 << 20];
            var pins = new List<GCHandle>();
            try
            {
                for (int i = 0; i < 100; i++)
                {
                    pins.Add(GCHandle.Alloc(new byte[64], GCHandleType.Pinned));
                    for (int k = 0; k < 100; k++) GC.KeepAlive(new byte[10_000]);
                }
                GC.Collect(0); // leaves gen0 regions holding little but the pinned arrays
                Assert.True(ManagedHeap.SizeAtLastGc(GC.GetGCMemoryInfo(GCKind.Any)) >= kept.Length);
            }
            finally
            {
                foreach (var pin in pins) pin.Free();
            }
            GC.KeepAlive(kept);
        }
    }
}

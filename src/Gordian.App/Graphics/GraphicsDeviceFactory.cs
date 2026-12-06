// src/Gordian.App/Graphics/GraphicsDeviceFactory.cs
using System;
using System.Runtime;
using Gordian.Core.Diagnostics;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Creates every NeoVeldrid <see cref="GraphicsDevice"/> in the process, the app's and the tests' alike, so a Vulkan
    /// device is never created while the garbage collector can run (#771). NeoVeldrid 1.3.1 hands <c>vkCreateDevice</c>
    /// extension names that point into a managed array it no longer pins; a collection that moves the array makes
    /// device creation fail and the Vulkan loader abort the process. A Vulkan device is therefore created inside a no-GC
    /// region (<see cref="WithoutGc{T}"/>), one at a time; Direct3D 11 devices are created as they are. Evidence and
    /// measurements: docs/rendering/viewport-and-terrain.md, "Creating a device (#771)".
    /// <para>
    /// Nothing else calls <c>GraphicsDevice.Create*</c> (<c>GraphicsDeviceFactoryTests.OnlyTheFactoryCreatesDevices</c>).
    /// </para>
    /// </summary>
    public static class GraphicsDeviceFactory
    {
        /// <summary>
        /// What the whole process may allocate while a Vulkan device is created before a collection runs anyway and the
        /// device is exposed to the race again, largest first: the runtime refuses a large budget now and then, and a
        /// smaller one still covers many times what the device itself allocates.
        /// </summary>
        internal static readonly long[] VulkanNoGcBudgetsBytes = { 256L * 1024 * 1024, 64L * 1024 * 1024, 16L * 1024 * 1024 };

        private static readonly object s_vulkanGate = new();

        /// <summary>
        /// A device for <paramref name="backend"/>, with a main swapchain when <paramref name="swapchain"/> is given.
        /// Throws <see cref="PlatformNotSupportedException"/> for a backend GordianXI does not use.
        /// </summary>
        public static GraphicsDevice Create(GraphicsBackend backend, GraphicsDeviceOptions options, SwapchainDescription? swapchain = null)
        {
            return backend switch
            {
                GraphicsBackend.Direct3D11 => swapchain is { } d3dSwapchain ? GraphicsDevice.CreateD3D11(options, d3dSwapchain) : GraphicsDevice.CreateD3D11(options),
                GraphicsBackend.Vulkan => WithoutGc(() => swapchain is { } vkSwapchain ? GraphicsDevice.CreateVulkan(options, vkSwapchain) : GraphicsDevice.CreateVulkan(options)),
                _ => throw new PlatformNotSupportedException($"Backend {backend} is not supported.")
            };
        }

        /// <summary>
        /// Runs <paramref name="create"/> with garbage collection held off, one call at a time (the process has only one
        /// no-GC region), and puts the latency mode back afterwards, also when it throws. Without a region (none of the
        /// budgets started) it runs anyway, logged.
        /// </summary>
        internal static T WithoutGc<T>(Func<T> create)
        {
            lock (s_vulkanGate)
            {
                bool inRegion = TryStartNoGcRegion();
                try
                {
                    return create();
                }
                finally
                {
                    if (inRegion) EndNoGcRegion();
                }
            }
        }

        /// <summary>
        /// Starts the region; false when none was started. A region something else started already holds collection
        /// off, and is left alone: asking for a second one fails, and the runtime then ends the open one too. The start
        /// may run a full blocking collection to make room; that is allowed on purpose, since without it the region
        /// did not hold through the device's creation.
        /// </summary>
        private static bool TryStartNoGcRegion()
        {
            if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) return false;
            long budget = FirstBudgetThatStarts(GC.TryStartNoGCRegion);
            if (budget != 0)
            {
                GordianLog.Info(LogCategories.Graphics, $"Creating the Vulkan device with garbage collection held off ({budget / (1024 * 1024)} MB budget, #771).");
                return true;
            }
            GordianLog.Warn(LogCategories.Graphics, "Could not hold off garbage collection while creating the Vulkan device (#771).");
            return false;
        }

        /// <summary>
        /// The first of <see cref="VulkanNoGcBudgetsBytes"/> that <paramref name="tryStart"/> starts a region with, or 0
        /// when it starts none. A refused start leaves no region behind, so the next size can be asked for at once. A
        /// budget can be refused by returning false ("not enough memory") or by throwing
        /// <see cref="ArgumentOutOfRangeException"/> (larger than the segments GC's ephemeral segment).
        /// </summary>
        internal static long FirstBudgetThatStarts(Func<long, bool> tryStart)
        {
            foreach (long budget in VulkanNoGcBudgetsBytes)
            {
                try
                {
                    if (tryStart(budget)) return budget;
                }
                catch (ArgumentOutOfRangeException)
                {
                    // too large for this GC; try the next size
                }
            }
            return 0;
        }

        /// <summary>
        /// Ends the region. It throws when the region has already ended, which happens when the process allocated more
        /// than the budget: a collection may then have run while the device was created.
        /// </summary>
        private static void EndNoGcRegion()
        {
            try { GC.EndNoGCRegion(); }
            catch (InvalidOperationException ex)
            {
                GordianLog.Warn(LogCategories.Graphics, $"Garbage collection resumed while the Vulkan device was being created (#771): {ex.Message}");
            }
        }
    }
}

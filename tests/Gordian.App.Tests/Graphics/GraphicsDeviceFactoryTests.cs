// tests/Gordian.App.Tests/Graphics/GraphicsDeviceFactoryTests.cs
using System;
using System.Linq;
using System.Reflection;
using System.Runtime;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The garbage collector's no-GC mode is process-wide, so the tests that look at it run alone (a collection without
    /// parallelization runs after every other one).
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class NoGcRegionCollection
    {
        public const string Name = "NoGcRegion";
    }

    /// <summary>
    /// Every graphics device is made by <see cref="GraphicsDeviceFactory"/>, which creates a Vulkan device with garbage
    /// collection held off (#771: a collection during NeoVeldrid's <c>vkCreateDevice</c> made the Vulkan loader abort
    /// the test host). They use a stand-in creation, so they run without a Vulkan driver; the check with real devices
    /// is the stress run in docs/rendering/viewport-and-terrain.md, "Creating a device (#771)".
    /// </summary>
    [Collection(NoGcRegionCollection.Name)]
    public sealed class GraphicsDeviceFactoryTests
    {
        [Fact]
        public void OnlyTheFactoryCreatesDevices()
        {
            var creators = typeof(GraphicsDevice)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name.StartsWith("Create", StringComparison.Ordinal) && m.ReturnType == typeof(GraphicsDevice))
                .ToList();
            Assert.Contains(creators, m => m.Name == nameof(GraphicsDevice.CreateVulkan));

            var callers = new[] { typeof(GraphicsDeviceFactory).Assembly, typeof(GraphicsDeviceFactoryTests).Assembly }
                .SelectMany(a => creators.SelectMany(c => TypeDependencyScanner.FindCallers(a, c)))
                .Distinct()
                .ToList();

            Assert.NotEmpty(callers);
            string factory = typeof(GraphicsDeviceFactory).FullName + ".";
            var others = callers.Where(c => !c.StartsWith(factory, StringComparison.Ordinal)).OrderBy(c => c, StringComparer.Ordinal).ToList();
            Assert.True(others.Count == 0,
                "Create graphics devices through GraphicsDeviceFactory.Create (#771), not GraphicsDevice.Create*:\n  " + string.Join("\n  ", others));
        }

        [Fact]
        public void TheFactoryCreatesVulkanDevices_OnlyFromALambda()
        {
            // The scanner names a lambda by its compiler-generated method (<Create>b__...), so this catches a CreateVulkan
            // call made straight from a factory method (Create skipping WithoutGc). It cannot tell whether the lambda is
            // the one handed to WithoutGc.
            var callers = typeof(GraphicsDevice)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == nameof(GraphicsDevice.CreateVulkan))
                .SelectMany(c => TypeDependencyScanner.FindCallers(typeof(GraphicsDeviceFactory).Assembly, c))
                .Distinct()
                .ToList();

            Assert.NotEmpty(callers);
            var direct = callers.Where(c => !c.Substring(c.LastIndexOf('.') + 1).StartsWith('<')).ToList();
            Assert.True(direct.Count == 0, "Call GraphicsDevice.CreateVulkan only inside GraphicsDeviceFactory.WithoutGc (#771):\n  " + string.Join("\n  ", direct));
        }

        [Fact]
        public void NoGcBudget_FallsBackToASmallerOne_WhenTheRuntimeRefusesTheLargest()
        {
            long[] sizes = GraphicsDeviceFactory.VulkanNoGcBudgetsBytes;
            Assert.Equal(sizes[0], GraphicsDeviceFactory.FirstBudgetThatStarts(_ => true));
            Assert.Equal(sizes[1], GraphicsDeviceFactory.FirstBudgetThatStarts(b => b < sizes[0]));
            Assert.Equal(sizes[^1], GraphicsDeviceFactory.FirstBudgetThatStarts(b => b == sizes[^1]));
        }

        [Fact]
        public void NoGcBudget_IsNone_WhenEverySizeIsRefused()
        {
            Assert.Equal(0, GraphicsDeviceFactory.FirstBudgetThatStarts(_ => false));
        }

        [Fact]
        public void NoGcBudget_TooLargeForTheGc_CountsAsARefusal()
        {
            // The segments GC throws for a budget larger than its ephemeral segment.
            long[] sizes = GraphicsDeviceFactory.VulkanNoGcBudgetsBytes;
            Assert.Equal(sizes[1], GraphicsDeviceFactory.FirstBudgetThatStarts(b => b < sizes[0] ? true : throw new ArgumentOutOfRangeException(nameof(b))));
        }

        [Fact]
        public void WithoutGc_HoldsCollectionOffWhileItRuns_ThenPutsTheModeBack()
        {
            var before = GCSettings.LatencyMode;
            var during = GraphicsDeviceFactory.WithoutGc(() => GCSettings.LatencyMode);
            Assert.Equal(GCLatencyMode.NoGCRegion, during);
            Assert.Equal(before, GCSettings.LatencyMode);
        }

        [Fact]
        public void WithoutGc_PutsTheModeBack_WhenTheCreationThrows()
        {
            var before = GCSettings.LatencyMode;
            Assert.Throws<InvalidOperationException>(() => GraphicsDeviceFactory.WithoutGc<int>(() => throw new InvalidOperationException("no device")));
            Assert.Equal(before, GCSettings.LatencyMode);
        }

        [Fact]
        public void WithoutGc_ReturnsTheDevice_WhenTheRegionEndedWhileItRan()
        {
            // An induced collection ends the region, as an allocation over the budget does; ending it then throws.
            var before = GCSettings.LatencyMode;
            Assert.Equal(1, GraphicsDeviceFactory.WithoutGc(() => { GC.Collect(); return 1; }));
            Assert.Equal(before, GCSettings.LatencyMode);
        }

        [Fact]
        public void WithoutGc_LeavesARegionSomethingElseStartedOpen()
        {
            Assert.True(GC.TryStartNoGCRegion(16L * 1024 * 1024));
            try
            {
                // Asking for a second region would have ended this one.
                Assert.Equal(GCLatencyMode.NoGCRegion, GraphicsDeviceFactory.WithoutGc(() => GCSettings.LatencyMode));
                Assert.Equal(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode);
            }
            finally
            {
                try { GC.EndNoGCRegion(); } catch (InvalidOperationException) { /* the budget ran out */ }
            }
        }
    }
}

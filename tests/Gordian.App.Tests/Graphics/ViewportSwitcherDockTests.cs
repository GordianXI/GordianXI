// tests/Gordian.App.Tests/Graphics/ViewportSwitcherDockTests.cs
using System;
using System.IO;
using Gordian.App.Graphics;
using Gordian.App.ViewModels;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The Top Ribbon / Side Rail dock edges and auto-hide timing (#321): defaults, persistence and the reveal test.</summary>
    // Building a view model resets the process-wide render settings: run with the other tests that do (#451).
    [Collection(ViewportRenderSettingsCollection.Name)]
    public class ViewportSwitcherDockTests
    {
        [Fact]
        public void Defaults_AreTheBehaviourBefore321()
        {
            var settings = new ViewportSettings();
            Assert.Equal(TopRibbonEdge.Top, settings.TopRibbonEdge);
            Assert.Equal(SideRailEdge.Left, settings.SideRailEdge);
            Assert.Equal(300, settings.SwitcherAutoHideDelayMs);
            Assert.Equal(6, settings.SwitcherRevealEdgeDip);
        }

        [Fact]
        public void Settings_AreSavedAndLoaded()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_switcher_dock_{Guid.NewGuid():N}.json");
            try
            {
                var vm = new ViewportViewModel(path);
                vm.TopRibbonEdge = TopRibbonEdge.Bottom;
                vm.SideRailEdge = SideRailEdge.Right;
                vm.SwitcherAutoHideDelayMs = 1000;
                vm.SwitcherRevealEdgeDip = 12;

                var loaded = ViewportSettings.LoadOrDefault(path);
                Assert.Equal(TopRibbonEdge.Bottom, loaded.TopRibbonEdge);
                Assert.Equal(SideRailEdge.Right, loaded.SideRailEdge);
                Assert.Equal(1000, loaded.SwitcherAutoHideDelayMs);
                Assert.Equal(12, loaded.SwitcherRevealEdgeDip);

                var reloaded = new ViewportViewModel(path, enableAutoSave: false);
                Assert.Equal(TopRibbonEdge.Bottom, reloaded.TopRibbonEdge);
                Assert.Equal(SideRailEdge.Right, reloaded.SideRailEdge);
                Assert.Equal(1000, reloaded.SwitcherAutoHideDelayMs);
                Assert.Equal(12, reloaded.SwitcherRevealEdgeDip);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void OutOfRangeValues_AreClampedOnLoad_AndOfferedInTheLists()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_switcher_dock_{Guid.NewGuid():N}.json");
            try
            {
                new ViewportSettings { SwitcherAutoHideDelayMs = 99999, SwitcherRevealEdgeDip = -3, TopRibbonEdge = (TopRibbonEdge)7 }.SaveToFile(path);
                var vm = new ViewportViewModel(path, enableAutoSave: false);
                Assert.Equal(ViewportSwitcherDock.MaxAutoHideDelayMs, vm.SwitcherAutoHideDelayMs);
                Assert.Equal(ViewportSwitcherDock.MinRevealEdgeDip, vm.SwitcherRevealEdgeDip);
                Assert.Equal(TopRibbonEdge.Top, vm.TopRibbonEdge);
                // A value the drop-down does not offer is added, so the drop-down still shows it.
                Assert.Contains(ViewportSwitcherDock.MaxAutoHideDelayMs, vm.AvailableSwitcherAutoHideDelays);
                Assert.Contains(ViewportSwitcherDock.MinRevealEdgeDip, vm.AvailableSwitcherRevealEdges);
                Assert.Contains(300, vm.AvailableSwitcherAutoHideDelays);
                Assert.Contains(6, vm.AvailableSwitcherRevealEdges);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Theory]
        [InlineData(TopRibbonEdge.Top, 0, true)]
        [InlineData(TopRibbonEdge.Top, 6, true)]
        [InlineData(TopRibbonEdge.Top, 7, false)]
        [InlineData(TopRibbonEdge.Top, 1079, false)]
        [InlineData(TopRibbonEdge.Bottom, 0, false)]
        [InlineData(TopRibbonEdge.Bottom, 1073, false)]
        [InlineData(TopRibbonEdge.Bottom, 1074, true)]
        [InlineData(TopRibbonEdge.Bottom, 1079, true)]
        public void Ribbon_IsRevealedAtItsEdge(TopRibbonEdge edge, double y, bool reveals) =>
            Assert.Equal(reveals, ViewportSwitcherDock.RevealsRibbon(edge, y, 1080, 6));

        [Theory]
        [InlineData(SideRailEdge.Left, 0, true)]
        [InlineData(SideRailEdge.Left, 12, true)]
        [InlineData(SideRailEdge.Left, 13, false)]
        [InlineData(SideRailEdge.Right, 12, false)]
        [InlineData(SideRailEdge.Right, 1907, false)]
        [InlineData(SideRailEdge.Right, 1908, true)]
        public void Rail_IsRevealedAtItsEdge(SideRailEdge edge, double x, bool reveals) =>
            Assert.Equal(reveals, ViewportSwitcherDock.RevealsRail(edge, x, 1920, 12));

        [Fact]
        public void BottomAndRightEdges_NeedASurfaceSize()
        {
            // Before the view has a size nothing is at its far edge.
            Assert.False(ViewportSwitcherDock.RevealsRibbon(TopRibbonEdge.Bottom, 0, 0, 6));
            Assert.False(ViewportSwitcherDock.RevealsRail(SideRailEdge.Right, 0, 0, 6));
        }
    }
}

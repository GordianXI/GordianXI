// tests/Gordian.Engine.Tests/Ui/StockUiSnapTests.cs
using System;
using System.IO;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The unlocked stock UI's alignment grid and snapping (#211): the math and the layout's persisted options.</summary>
    public class StockUiSnapTests
    {
        private static readonly (float X, float Y, float Width, float Height)[] NoOthers = Array.Empty<(float, float, float, float)>();

        [Theory]
        [InlineData(16, 1.0f, 16f)]
        [InlineData(16, 2.0f, 32f)]
        [InlineData(8, 1.5f, 12f)]
        [InlineData(4, 0.1f, 1f)]  // never under a pixel
        [InlineData(16, float.NaN, 16f)]
        public void Cell_IsTheGridSizeAtTheUiScale(int gridSize, float scale, float expected) =>
            Assert.Equal(expected, StockUiSnap.CellPixels(gridSize, scale));

        [Theory]
        [InlineData(0f, 16f, 0f)]
        [InlineData(7.9f, 16f, 0f)]
        [InlineData(8f, 16f, 16f)]
        [InlineData(100f, 16f, 96f)]
        [InlineData(105f, 16f, 112f)]
        [InlineData(105f, 0f, 105f)]
        public void ToGrid_RoundsToTheNearestLine(float value, float cell, float expected) =>
            Assert.Equal(expected, StockUiSnap.ToGrid(value, cell));

        [Fact]
        public void BothOff_LeavesThePositionAlone()
        {
            Assert.Equal((101.5f, 203.25f), StockUiSnap.Snap(101.5f, 203.25f, 100, 50, 1920, 1080, false, false, 16, 1, NoOthers));
        }

        [Fact]
        public void GridSnap_SnapsTheTopLeft_AtTheUiScale()
        {
            Assert.Equal((96f, 208f), StockUiSnap.Snap(101, 203, 100, 50, 1920, 1080, true, false, 16, 1, NoOthers));
            // At UI scale 2 a 16-unit cell is 32 px.
            Assert.Equal((96f, 192f), StockUiSnap.Snap(101, 203, 100, 50, 1920, 1080, true, false, 16, 2, NoOthers));
        }

        [Fact]
        public void GridSnap_StaysOnScreen()
        {
            // The nearest line (1856) would push a 100-px window off the right edge: it is clamped back.
            var (x, _) = StockUiSnap.Snap(1860, 0, 100, 50, 1920, 1080, true, false, 64, 1, NoOthers);
            Assert.Equal(1820f, x);
        }

        [Fact]
        public void EdgeSnap_SnapsToTheScreenEdges()
        {
            // 5 px from the left edge and the bottom edge (1080 - 50 - 1025 = 5), within 8 UI units.
            Assert.Equal((0f, 1030f), StockUiSnap.Snap(5, 1025, 100, 50, 1920, 1080, false, true, 16, 1, NoOthers));
            // 9 px away is outside the distance at scale 1, inside it at scale 2 (16 px).
            Assert.Equal((9f, 300f), StockUiSnap.Snap(9, 300, 100, 50, 1920, 1080, false, true, 16, 1, NoOthers));
            Assert.Equal((0f, 300f), StockUiSnap.Snap(9, 300, 100, 50, 1920, 1080, false, true, 16, 2, NoOthers));
        }

        [Fact]
        public void EdgeSnap_SnapsToAnotherWindowsEdges()
        {
            var others = new[] { (X: 500f, Y: 400f, Width: 200f, Height: 100f) };
            // The dragged window's left edge 4 px right of the other's right edge (700): butts against it.
            Assert.Equal(700f, StockUiSnap.Snap(704, 600, 100, 50, 1920, 1080, false, true, 16, 1, others).X);
            // Its right edge (403 + 100) 3 px past the other's left edge (500): its right edge lands on it.
            Assert.Equal(400f, StockUiSnap.Snap(403, 600, 100, 50, 1920, 1080, false, true, 16, 1, others).X);
            // Its top 6 px under the other's bottom (500): sits on it.
            Assert.Equal(500f, StockUiSnap.Snap(1000, 506, 100, 50, 1920, 1080, false, true, 16, 1, others).Y);
        }

        [Fact]
        public void EdgeSnap_WinsOverTheGrid_TheGridTakesTheRest()
        {
            var others = new[] { (X: 500f, Y: 400f, Width: 205f, Height: 100f) };
            // x: 3 px from the other's right edge (705, not a grid line) snaps to the edge; y: no edge near, grid.
            Assert.Equal((705f, 608f), StockUiSnap.Snap(708, 603, 100, 50, 1920, 1080, true, true, 16, 1, others));
        }

        [Fact]
        public void EdgeSnap_PicksTheNearestEdge()
        {
            var axis = StockUiSnap.SnapAxis(105, 50, 1000, false, 16, true, new[] { 100f, 108f, 158f }, 8);
            Assert.Equal(108f, axis); // start 105: 108 is 3 away, 100 is 5 away, the end (155) is 3 from 158 but not nearer
        }

        [Fact]
        public void Layout_OptionsDefaultOff_AndPersist()
        {
            var fresh = new StockUiLayout();
            Assert.False(fresh.ShowGrid);
            Assert.False(fresh.SnapToGrid);
            Assert.False(fresh.SnapToEdges);
            Assert.Equal(32, fresh.GridSize); // the maintainer's default (round 1)

            string path = Path.Combine(Path.GetTempPath(), "gordian_ui_grid_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var layout = new StockUiLayout();
                int changes = 0;
                layout.Changed += () => changes++;
                layout.SetShowGrid(true);
                layout.SetSnapToGrid(true);
                layout.SetSnapToEdges(true);
                layout.SetGridSize(48);
                Assert.Equal(4, changes);
                layout.SaveToFile(path);

                var loaded = StockUiLayout.LoadOrDefault(path);
                Assert.True(loaded.ShowGrid);
                Assert.True(loaded.SnapToGrid);
                Assert.True(loaded.SnapToEdges);
                Assert.Equal(48, loaded.GridSize);

                loaded.ResetAll();
                Assert.False(loaded.ShowGrid);
                Assert.False(loaded.SnapToGrid);
                Assert.False(loaded.SnapToEdges);
                Assert.Equal(StockUiLayout.DefaultGridSize, loaded.GridSize);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Fact]
        public void Layout_GridSizeIsClamped()
        {
            var layout = new StockUiLayout();
            layout.SetGridSize(1);
            Assert.Equal(StockUiLayout.MinGridSize, layout.GridSize);
            layout.SetGridSize(1000);
            Assert.Equal(StockUiLayout.MaxGridSize, layout.GridSize);

            string path = Path.Combine(Path.GetTempPath(), "gordian_ui_grid_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, "{ \"GridSize\": 0 }");
                Assert.Equal(StockUiLayout.MinGridSize, StockUiLayout.LoadOrDefault(path).GridSize);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}

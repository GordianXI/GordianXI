// tests/Gordian.Engine.Tests/Ui/StockUiDragControllerTests.cs
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class StockUiDragControllerTests
    {
        // The retail solo party window (112 x 34 at (384, 398), bottom-right) and log window (366 x 134 at (16, 298), bottom-left).
        private static readonly UiMenuFrame Party = new() { X = 384, Y = 398, Width = 112, Height = 34, Anchor = UiAnchor.BottomRight };
        private static readonly UiMenuFrame Log = new() { X = 16, Y = 298, Width = 366, Height = 134, Anchor = UiAnchor.BottomLeft };
        private const float ScreenWidth = 1920, ScreenHeight = 1080;

        private static (StockUiDragController Drag, StockUiLayout Layout, StockUiPlacement Party, StockUiPlacement Log) Frame(bool unlocked)
        {
            var layout = new StockUiLayout { Unlocked = unlocked };
            var drag = new StockUiDragController();
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            var log = layout.Resolve(StockUiWindowIds.Log, Log, ScreenWidth, ScreenHeight);
            var party = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            // The log window is drawn with a 16-px title band above its frame and stretched to the party window.
            drag.Register(StockUiWindowIds.Log, Log, log, log.X, log.Y - 16, party.X - 2 - log.X, Log.Height + 16);
            drag.Register(StockUiWindowIds.Party, Party, party);
            drag.RegisterButton(StockUiDragController.ResetPositionsButton, 900, 6, 120, 18, 1);
            drag.EndFrame();
            return (drag, layout, party, log);
        }

        [Fact]
        public void Locked_IgnoresTheMouse()
        {
            var (drag, layout, party, _) = Frame(unlocked: false);
            Assert.False(drag.Unlocked);
            Assert.False(drag.OnMouseDown(party.X + 5, party.Y + 5));
            Assert.False(drag.OnMouseMove(100, 100));
            Assert.False(drag.OnMouseUp(100, 100));
            Assert.Null(drag.HoveredWindow);
            Assert.Empty(layout.Windows);
        }

        [Fact]
        public void PressOutsideEveryWindow_IsNotADrag()
        {
            var (drag, _, _, _) = Frame(unlocked: true);
            Assert.False(drag.OnMouseDown(960, 100));
            Assert.Null(drag.DraggingWindow);
        }

        [Fact]
        public void Drag_KeepsTheGrabPoint_ClampsToTheScreen_AndWritesTheLayoutOnRelease()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            int changes = 0;
            layout.Changed += () => changes++;

            Assert.True(drag.OnMouseDown(party.X + 10, party.Y + 8));
            Assert.Equal(StockUiWindowIds.Party, drag.DraggingWindow);
            Assert.Equal(StockUiWindowIds.Party, drag.HoveredWindow);

            // Moving the pointer moves the window by the same amount, without touching the layout yet.
            Assert.True(drag.OnMouseMove(party.X + 10 - 700, party.Y + 8 - 500));
            Assert.True(drag.TryGetDragPosition(StockUiWindowIds.Party, out float x, out float y));
            Assert.Equal((party.X - 700, party.Y - 500), (x, y));
            Assert.Equal(0, changes);
            Assert.Empty(layout.Windows);

            // Dragged past the top-left corner the window stops at the screen edge.
            drag.OnMouseMove(-50, -50);
            drag.TryGetDragPosition(StockUiWindowIds.Party, out x, out y);
            Assert.Equal((0f, 0f), (x, y));

            Assert.True(drag.OnMouseUp(-50, -50));
            Assert.Null(drag.DraggingWindow);
            Assert.False(drag.TryGetDragPosition(StockUiWindowIds.Party, out _, out _));
            Assert.Equal(1, changes);
            var moved = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            Assert.Equal((0f, 0f), (moved.X, moved.Y));
            Assert.Equal(UiAnchor.TopLeft, layout.Windows[StockUiWindowIds.Party].Anchor);
        }

        [Fact]
        public void HitRectangleAboveTheFrame_MovesTheFrameOrigin()
        {
            var (drag, layout, _, log) = Frame(unlocked: true);
            // Grab the log window by its title band (above the frame's top).
            Assert.True(drag.OnMouseDown(log.X + 40, log.Y - 8));
            drag.OnMouseMove(log.X + 40 + 100, log.Y - 8 - 300);
            Assert.True(drag.TryGetDragPosition(StockUiWindowIds.Log, out float x, out float y));
            Assert.Equal((log.X + 100, log.Y - 300), (x, y));
            drag.OnMouseUp(log.X + 140, log.Y - 308);
            var moved = layout.Resolve(StockUiWindowIds.Log, Log, ScreenWidth, ScreenHeight);
            Assert.Equal(log.X + 100, moved.X, 3);
            Assert.Equal(log.Y - 300, moved.Y, 3);
        }

        [Fact]
        public void TopmostRegistration_WinsWhereWindowsOverlap()
        {
            var layout = new StockUiLayout { Unlocked = true };
            var drag = new StockUiDragController();
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            var below = new StockUiPlacement(100, 100, 1, false);
            var above = new StockUiPlacement(150, 150, 1, false);
            drag.Register(StockUiWindowIds.Log, Log, below);     // 366 x 134 from (100, 100)
            drag.Register(StockUiWindowIds.Party, Party, above); // 112 x 34 from (150, 150), drawn later
            drag.EndFrame();

            drag.OnMouseMove(160, 160);
            Assert.Equal(StockUiWindowIds.Party, drag.HoveredWindow);
            drag.OnMouseMove(110, 110);
            Assert.Equal(StockUiWindowIds.Log, drag.HoveredWindow);
            Assert.True(drag.OnMouseDown(160, 160));
            Assert.Equal(StockUiWindowIds.Party, drag.DraggingWindow);
        }

        [Fact]
        public void Locking_CancelsADrag()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            Assert.True(drag.OnMouseDown(party.X + 1, party.Y + 1));
            layout.SetUnlocked(false);
            Assert.Null(drag.DraggingWindow);
            Assert.False(drag.OnMouseUp(0, 0));
            Assert.Empty(layout.Windows);
        }

        [Fact]
        public void DefaultLayoutButton_ResetsEveryWindowPositionAndSize_KeepingOtherOverrides()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            layout.MoveTo(StockUiWindowIds.Party, Party, 10, 10, ScreenWidth, ScreenHeight);
            layout.SetWindowScale(StockUiWindowIds.Log, 0.75f);
            layout.SetHidden(StockUiWindowIds.Target, true);

            Assert.Equal(StockUiDragController.ResetPositionsButton, drag.HitTest(950, 10));
            Assert.True(drag.OnMouseDown(950, 10)); // a click, not a drag
            Assert.Null(drag.DraggingWindow);

            Assert.False(layout.Windows.ContainsKey(StockUiWindowIds.Party)); // back at retail, override dropped
            Assert.False(layout.Windows.ContainsKey(StockUiWindowIds.Log)); // its size too (#621: the button resets everything)
            Assert.True(layout.Windows[StockUiWindowIds.Target].Hidden);
            Assert.True(layout.Unlocked); // still editing
            var reset = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            Assert.Equal((party.X, party.Y), (reset.X, reset.Y));
        }
    
        [Fact]
        public void GridSnap_MovesTheDraggedWindowToTheGrid_AndTheReleaseWritesIt()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            layout.SetSnapToGrid(true); // #211; the grid need not be shown

            Assert.True(drag.OnMouseDown(party.X + 10, party.Y + 8));
            Assert.True(drag.OnMouseMove(1003 + 10, 495 + 8)); // the window's top-left would be (1003, 495)
            Assert.True(drag.TryGetDragPosition(StockUiWindowIds.Party, out float x, out float y));
            Assert.Equal((992f, 480f), (x, y)); // the nearest lines of the default 32-px grid

            Assert.True(drag.OnMouseUp(1013, 503));
            var moved = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            Assert.Equal(992f, moved.X, 3);
            Assert.Equal(480f, moved.Y, 3);
        }

        [Fact]
        public void EdgeSnap_ButtsTheDraggedWindowAgainstAnotherWindow()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            layout.SetSnapToEdges(true);
            float logRight = party.X - 2; // the log region stretches to 2 px short of the party window

            // Grabbed clear of the top-left corner, where the window's resize handle sits (#621).
            Assert.True(drag.OnMouseDown(party.X + 10, party.Y + 8));
            Assert.True(drag.OnMouseMove(logRight + 5 + 10, 700 + 8)); // 5 px right of the log's right edge
            Assert.True(drag.TryGetDragPosition(StockUiWindowIds.Party, out float x, out float y));
            Assert.Equal((logRight, 700f), (x, y));

            // Snapping off: the window follows the pointer exactly again.
            layout.SetSnapToEdges(false);
            drag.OnMouseMove(logRight + 5 + 10, 700 + 8);
            drag.TryGetDragPosition(StockUiWindowIds.Party, out x, out _);
            Assert.Equal(logRight + 5, x);
        }

        // ---- #621: drag-to-resize ----

        [Fact]
        public void ResizeHandle_SitsOnTheCornerOppositeTheAnchor()
        {
            var (drag, _, party, log) = Frame(unlocked: true);
            var regions = drag.Regions;
            var partyRegion = regions[1];
            // The party window hugs the bottom-right corner: its handle is on its top-left corner, 10 UI units square.
            Assert.Equal((party.X - 5, party.Y - 5, 10f, 10f), partyRegion.HandleRect);
            // The log hugs the bottom-left: its handle is on the top-right of its drawn rectangle (title band included).
            var logRegion = regions[0];
            Assert.Equal(logRegion.X + logRegion.Width - 5, logRegion.HandleRect.X);
            Assert.Equal(log.Y - 16 - 5, logRegion.HandleRect.Y);
            // The buttons have none.
            Assert.Equal(0f, regions[2].HandleRect.Width);

            drag.OnMouseMove(party.X, party.Y);
            Assert.Equal(StockUiWindowIds.Party, drag.HoveredHandle);
            drag.OnMouseMove(party.X + 20, party.Y + 20);
            Assert.Null(drag.HoveredHandle);
        }

        [Fact]
        public void ResizeHandle_ScalesARetailWindowInQuarterSteps_AndTheReleaseWritesOnlyItsScale()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            int changes = 0;
            layout.Changed += () => changes++;

            // Grab the handle on the top-left corner and pull it up and left to half the window's size again.
            Assert.True(drag.OnMouseDown(party.X, party.Y));
            Assert.Equal(StockUiWindowIds.Party, drag.ResizingWindow);
            Assert.Equal(StockUiWindowIds.Party, drag.DraggingWindow);
            Assert.True(drag.OnMouseMove(party.X - Party.Width * 0.6f, party.Y - Party.Height * 0.4f));
            Assert.True(drag.TryGetDragScale(StockUiWindowIds.Party, out float scale));
            Assert.Equal(1.5f, scale); // 1.6 on the wider axis, snapped to the nearest quarter
            // A window at its retail place has no transient position: the HUD places it at the transient scale.
            Assert.False(drag.TryGetDragPosition(StockUiWindowIds.Party, out _, out _));
            Assert.Equal(0, changes);

            Assert.True(drag.OnMouseUp(0, 0));
            Assert.Null(drag.ResizingWindow);
            Assert.Equal(1, changes);
            var o = layout.Windows[StockUiWindowIds.Party];
            Assert.Equal(1.5f, o.Scale);
            Assert.Null(o.X); // still at its retail place, so the HUD keeps stacking the target window on it
            Assert.Null(o.Anchor);
            var resized = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            Assert.Equal(ScreenWidth - (512 - 384) * 1.5f, resized.X, 3); // still hugging the bottom-right, its authored margin scaled with it
        }

        [Fact]
        public void ResizeHandle_KeepsAPlacedWindowsAnchoredCorner()
        {
            var layout = new StockUiLayout { Unlocked = true };
            layout.MoveTo(StockUiWindowIds.Party, Party, 400, 300, ScreenWidth, ScreenHeight); // top-left quarter: anchored top-left
            var drag = new StockUiDragController();
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            var party = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            drag.Register(StockUiWindowIds.Party, Party, party);
            drag.EndFrame();
            Assert.Equal((400f, 300f), (party.X, party.Y));

            // The handle is on the bottom-right corner; pulling it out to twice the size keeps the top-left where it is.
            float right = party.X + Party.Width, bottom = party.Y + Party.Height;
            Assert.True(drag.OnMouseDown(right, bottom));
            Assert.True(drag.OnMouseMove(party.X + Party.Width * 2, party.Y + Party.Height * 2));
            Assert.True(drag.TryGetDragScale(StockUiWindowIds.Party, out float scale));
            Assert.Equal(2f, scale);
            Assert.True(drag.TryGetDragPosition(StockUiWindowIds.Party, out float x, out float y));
            Assert.Equal((400f, 300f), (x, y));
            drag.OnMouseUp(0, 0);

            var resized = layout.Resolve(StockUiWindowIds.Party, Party, ScreenWidth, ScreenHeight);
            Assert.Equal(2f, resized.Scale);
            Assert.Equal(400f, resized.X, 3);
            Assert.Equal(300f, resized.Y, 3);
        }

        [Fact]
        public void ResizeScale_ClampsToTheRange_AndToTheScreen()
        {
            // A 100 x 100 window anchored bottom-right with its corner at (1000, 600): 1000 px of room left of it, 600 above.
            var region = new StockUiDragRegion("w", new UiMenuFrame { Width = 100, Height = 100 }, 900, 500, 1, 900, 500, 100, 100, false,
                UiAnchor.BottomRight, 10);
            Assert.Equal(StockUiLayout.MaxWindowScale, StockUiDragController.ResizeScale(region, 1000 - 900, 600 - 350, 1, 1920, 1080)); // 9x asked
            Assert.Equal(StockUiLayout.MinWindowScale, StockUiDragController.ResizeScale(region, 990, 590, 1, 1920, 1080)); // 0.1x asked
            Assert.Equal(1.25f, StockUiDragController.ResizeScale(region, 1000 - 120, 600 - 110, 1, 1920, 1080));
            // Only 150 px above the corner: never taller than that, so 1.5x at most.
            var nearTop = region with { Y = 50, OriginY = 50 };
            Assert.Equal(1.5f, StockUiDragController.ResizeScale(nearTop, 1000 - 300, 150 - 300, 1, 1920, 1080));
            // The scale is the window's own: from 2x, pulling to half the size gives 1x.
            Assert.Equal(1f, StockUiDragController.ResizeScale(region, 950, 550, 2, 1920, 1080));
        }

        /// <summary>
        /// #621 round 4: a log window stretched across the screen still grows: its width follows the screen (capped there when
        /// drawn), so its scale is limited by the room above its anchored bottom edge alone. Other windows keep the clamp to both.
        /// </summary>
        [Theory]
        [InlineData(StockUiWindowIds.Log)]
        [InlineData(StockUiWindowIds.Log2)]
        [InlineData(StockUiWindowIds.ChatInput)]
        public void ResizeScale_AFullWidthLog_GrowsByItsHeight(string window)
        {
            // 1880 x 150, anchored bottom-left at (20, 1060) on a 1920 x 1080 screen: 1900 px to its right, 1060 above.
            var region = new StockUiDragRegion(window, new UiMenuFrame { Width = 366, Height = 134 }, 20, 910, 1, 20, 910, 1880, 150, false,
                UiAnchor.BottomLeft, 10);
            Assert.Equal(2f, StockUiDragController.ResizeScale(region, 1900, 1060 - 300, 1, 1920, 1080));
            Assert.Equal(StockUiLayout.MaxWindowScale, StockUiDragController.ResizeScale(region, 1900, 0, 1, 1920, 1080));
            // Pulled right only (the corner cannot pass the screen's edge): the height decides, so it stays.
            Assert.Equal(1f, StockUiDragController.ResizeScale(region, 1920, 910, 1, 1920, 1080));
            // The screen's height still clamps: 300 px above the bottom edge hold 2x at most.
            var nearTop = new StockUiDragRegion(window, region.Frame, 20, 150, 1, 20, 150, 1880, 150, false, UiAnchor.BottomLeft, 10);
            Assert.Equal(2f, StockUiDragController.ResizeScale(nearTop, 1900, -500, 1, 1920, 1080));

            // Any other window as wide is held at the width that fits, as before.
            var party = region with { WindowId = StockUiWindowIds.Party };
            Assert.Equal(1f, StockUiDragController.ResizeScale(party, 1900, 1060 - 300, 1, 1920, 1080));
        }

        [Fact]
        public void ResizeBackToOne_DropsTheScaleOverride()
        {
            var (drag, layout, party, _) = Frame(unlocked: true);
            layout.SetWindowScale(StockUiWindowIds.Party, 2f);
            // The regions are as drawn last frame (scale 1); a 2x window being shrunk to half its size is back at 1x.
            Assert.True(drag.OnMouseDown(party.X, party.Y));
            drag.OnMouseMove(party.X + Party.Width * 0.5f, party.Y + Party.Height * 0.5f);
            Assert.True(drag.TryGetDragScale(StockUiWindowIds.Party, out float scale));
            Assert.Equal(1f, scale);
            drag.OnMouseUp(0, 0);
            Assert.False(layout.Windows.ContainsKey(StockUiWindowIds.Party));
        }

        [Fact]
        public void ResizeHandle_WinsOverAWindowDrawnOnTop()
        {
            var layout = new StockUiLayout { Unlocked = true };
            var drag = new StockUiDragController();
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            drag.Register(StockUiWindowIds.Log, Log, new StockUiPlacement(100, 100, 1, false));     // bottom-left: handle at its top-right (466, 100)
            drag.Register(StockUiWindowIds.Party, Party, new StockUiPlacement(440, 80, 1, false)); // drawn later, over that corner
            drag.EndFrame();

            Assert.True(drag.OnMouseDown(466, 100));
            Assert.Equal(StockUiWindowIds.Log, drag.ResizingWindow);
        }
    
        private static readonly UiMenuFrame Comment = new() { X = 16, Y = 240, Width = 252, Height = 56, Anchor = UiAnchor.TopLeft };

        [Fact]
        public void AScaleOnlyWindow_ResizesByItsHandle_ButIsNotDragged_AndItsPressGoesThrough()
        {
            // The Check comment (#621 round 2): its own size, no place of its own. Registered with its bottom-left held (on the log).
            var layout = new StockUiLayout { Unlocked = true };
            var drag = new StockUiDragController();
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            drag.Register(StockUiWindowIds.CheckComment, Comment, new StockUiPlacement(100, 500, 1, false), fixedCorner: UiAnchor.BottomLeft);
            drag.EndFrame();

            var region = drag.Regions[0];
            Assert.False(region.Movable);
            Assert.Equal(UiAnchor.BottomLeft, region.Anchor);
            // A press on the body is not the unlocked UI's: the window's own buttons still take it.
            Assert.False(drag.OnMouseDown(150, 530));
            Assert.Null(drag.DraggingWindow);

            // Its handle (top-right, away from the held bottom-left corner) resizes it; the release writes the scale only.
            Assert.True(drag.OnMouseDown(352, 500));
            Assert.Equal(StockUiWindowIds.CheckComment, drag.ResizingWindow);
            Assert.False(drag.TryGetDragPosition(StockUiWindowIds.CheckComment, out _, out _));
            drag.OnMouseMove(352 + 126, 500 - 28);
            Assert.True(drag.TryGetDragScale(StockUiWindowIds.CheckComment, out float scale));
            Assert.Equal(1.5f, scale);
            drag.OnMouseUp(352 + 126, 500 - 28);
            Assert.Equal(1.5f, layout.WindowScale(StockUiWindowIds.CheckComment));
            Assert.False(layout.HasPositionOverride(StockUiWindowIds.CheckComment));
        }

        [Fact]
        public void TheFixedCorner_IsTheLayoutsAnchor_OnceTheWindowIsPlaced()
        {
            // Log Window 2 (#621 round 2) beside Window 1 holds its bottom-right until the player moves it.
            var layout = new StockUiLayout { Unlocked = true };
            var drag = new StockUiDragController();
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            drag.Register(StockUiWindowIds.Log2, Log, new StockUiPlacement(600, 800, 1, false), fixedCorner: UiAnchor.BottomRight);
            drag.EndFrame();
            Assert.Equal(UiAnchor.BottomRight, drag.Regions[0].Anchor);
            Assert.True(drag.Regions[0].Movable);

            layout.MoveTo(StockUiWindowIds.Log2, Log, 100, 100, ScreenWidth, ScreenHeight); // the top-left quarter
            drag.BeginFrame(layout, ScreenWidth, ScreenHeight);
            drag.Register(StockUiWindowIds.Log2, Log, new StockUiPlacement(100, 100, 1, false), fixedCorner: UiAnchor.BottomRight);
            drag.EndFrame();
            Assert.Equal(UiAnchor.TopLeft, drag.Regions[0].Anchor);
        }
}
}

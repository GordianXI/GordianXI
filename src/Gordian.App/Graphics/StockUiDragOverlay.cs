// src/Gordian.App/Graphics/StockUiDragOverlay.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The unlocked stock UI's editing overlay (Tier 2 chunk 4b, opt-in): an outline and the window id over every
    /// draggable window, brighter under the pointer and while dragged; placeholders (windows drawn only because the
    /// UI is unlocked, with no content) get a faint fill so an empty frame such as the status icon grid is visible;
    /// a resize handle on the corner of each window opposite its anchor (#621); and, at the top of the screen, a hint line
    /// with the "Default layout" button that puts every window back at its retail position and size.
    /// With <see cref="StockUiLayout.ShowGrid"/> on (#211) the alignment grid is drawn under the outlines.
    /// Not a retail look: retail cannot drag its windows.
    /// </summary>
    public static class StockUiDragOverlay
    {
        // A 1 x 1 pale texel of the "gauge" strip (the chat caret's) stands in for a solid colour.
        private const string SolidTexture = "gauge";
        private const float SolidX = 30, SolidY = 12;
        private const float OutlineThickness = 2;

        public const string ResetButtonLabel = "Default layout";
        public const string Hint = "Stock UI unlocked: drag windows, or their corner handles to resize.  Esc or /uilayout lock when done.";
        private const float ButtonPaddingX = 8, ButtonHeight = 18, ButtonTop = 6;

        // Half-scale colours (0x80 = 1.0): the resting outline is a translucent white, the hovered window pale yellow,
        // the dragged window orange; placeholders are filled with a faint blue; the button is a dark filled box.
        private static readonly UiColor Resting = new(0x80, 0x80, 0x80, 0x48);
        private static readonly UiColor Hovered = new(0x80, 0x78, 0x40, 0x78);
        private static readonly UiColor Dragging = new(0x80, 0x58, 0x18, 0x80);
        private static readonly UiColor PlaceholderFill = new(0x30, 0x38, 0x70, 0x14);
        private static readonly UiColor ButtonFill = new(0x18, 0x18, 0x30, 0x60);
        private static readonly UiColor ButtonHoverFill = new(0x40, 0x38, 0x20, 0x70);
        private static readonly UiColor LabelColor = new(0x80, 0x80, 0x80, 0x80);

        // The alignment grid (#211): faint white lines, every fourth one a little brighter.
        private const int GridMajorEvery = 4;
        private static readonly UiColor GridMinor = new(0x80, 0x80, 0x80, 0x10);
        private static readonly UiColor GridMajor = new(0x80, 0x80, 0x80, 0x24);

        /// <summary>
        /// The screen rectangle of the "Default layout" button: centred at the top of the screen, sized to its
        /// label at the UI scale. The HUD registers it (as <see cref="StockUiDragController.ResetPositionsButton"/>)
        /// before the frame's regions are published so it can be clicked.
        /// </summary>
        public static (float X, float Y, float Width, float Height) ResetButtonRect(UiFont? font, float screenWidth, float scale)
        {
            float textWidth = font != null ? font.MeasureWidth(ResetButtonLabel) : ResetButtonLabel.Length * 8;
            float width = (textWidth + 2 * ButtonPaddingX) * scale, height = ButtonHeight * scale;
            return ((screenWidth - width) * 0.5f, ButtonTop * scale, width, height);
        }

        /// <summary>
        /// Draws the overlay for the regions registered this frame (each window once, even when it registered
        /// several rectangles, as a split log window does), the hint and the button.
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiFont? font, IReadOnlyList<StockUiDragRegion> regions,
            string? hovered, string? dragging, string? hoveredHandle = null, string? resizing = null, float resizingScale = 1)
        {
            var labelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var region in regions)
            {
                bool isDragging = dragging != null && string.Equals(dragging, region.WindowId, StringComparison.OrdinalIgnoreCase);
                bool isHovered = hovered != null && string.Equals(hovered, region.WindowId, StringComparison.OrdinalIgnoreCase);

                if (region.IsButton)
                {
                    DrawButton(renderer, font, region, isHovered);
                    continue;
                }

                var color = isDragging ? Dragging : isHovered ? Hovered : Resting;
                if (region.Placeholder) Fill(renderer, region.X, region.Y, region.Width, region.Height, PlaceholderFill);
                Outline(renderer, region.X, region.Y, region.Width, region.Height, color);

                if (font != null && ShowsLabel(region) && labelled.Add(region.WindowId))
                {
                    string label = region.Placeholder ? region.WindowId + " (empty)" : region.WindowId;
                    // While resized the label shows the window's scale (#621).
                    bool isResizing = resizing != null && string.Equals(resizing, region.WindowId, StringComparison.OrdinalIgnoreCase);
                    if (isResizing) label += FormattableString.Invariant($" x{resizingScale:0.##}");
                    float scale = region.Scale * 0.875f;
                    renderer.DrawText(font, label, region.X + OutlineThickness + 2, region.Y + OutlineThickness + 1, scale, LabelColor);
                }
            }
            // The resize handles (#621) go over every outline, so a window drawn later cannot hide another's handle.
            foreach (var region in regions)
            {
                if (region.IsButton) continue;
                bool active = (resizing != null && string.Equals(resizing, region.WindowId, StringComparison.OrdinalIgnoreCase))
                    || (hoveredHandle != null && string.Equals(hoveredHandle, region.WindowId, StringComparison.OrdinalIgnoreCase));
                DrawHandle(renderer, region, active ? (resizing != null ? Dragging : Hovered) : Resting);
            }
        }

        private static readonly UiColor HandleFill = new(0x10, 0x10, 0x20, 0x60);

        /// <summary>
        /// Draws a window's resize handle (#621): a small dark square outlined in the window's outline colour, centred on the
        /// corner opposite its anchor, with a short diagonal grip of two dots toward that corner.
        /// </summary>
        public static void DrawHandle(StockUiRenderer renderer, StockUiDragRegion region, UiColor color)
        {
            var (x, y, w, h) = region.HandleRect;
            if (w <= 0 || h <= 0) return;
            Fill(renderer, x, y, w, h, HandleFill);
            Outline(renderer, x, y, w, h, color);
            float dot = Math.Max(1, MathF.Round(w / 5));
            float cx = x + (w - dot) * 0.5f, cy = y + (h - dot) * 0.5f;
            Fill(renderer, cx, cy, dot, dot, color);
        }

        /// <summary>
        /// Whether the overlay labels a window with its id (inside its top-left corner). Every window is labelled except
        /// the chat input line while it is open for typing (registered without <see cref="StockUiDragRegion.Placeholder"/>):
        /// the label would cover what the player types, such as the <c>/uilayout</c> commands themselves (round 3 of the
        /// #211 test). The line keeps its outline and stays draggable; the label comes back when the input closes.
        /// </summary>
        public static bool ShowsLabel(StockUiDragRegion region) =>
            region.Placeholder || !string.Equals(region.WindowId, StockUiWindowIds.ChatInput, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Draws the unlocked UI's alignment grid (#211, opt-in): one-pixel lines every <paramref name="cell"/> screen
        /// pixels from the screen's top-left (the lines <see cref="StockUiSnap"/> snaps to), every fourth line brighter.
        /// </summary>
        public static void DrawGrid(StockUiRenderer renderer, float screenWidth, float screenHeight, float cell)
        {
            if (cell < 2 || screenWidth <= 0 || screenHeight <= 0) return;
            int index = 0;
            for (float x = 0; x < screenWidth; x += cell, index++)
            {
                Fill(renderer, MathF.Floor(x), 0, 1, screenHeight, index % GridMajorEvery == 0 ? GridMajor : GridMinor);
            }
            index = 0;
            for (float y = 0; y < screenHeight; y += cell, index++)
            {
                Fill(renderer, 0, MathF.Floor(y), screenWidth, 1, index % GridMajorEvery == 0 ? GridMajor : GridMinor);
            }
        }

        private static void DrawButton(StockUiRenderer renderer, UiFont? font, StockUiDragRegion region, bool hovered)
        {
            Fill(renderer, region.X, region.Y, region.Width, region.Height, hovered ? ButtonHoverFill : ButtonFill);
            Outline(renderer, region.X, region.Y, region.Width, region.Height, hovered ? Hovered : Resting);
            if (font == null) return;
            float s = region.Scale;
            if (region.WindowId == StockUiDragController.ResetPositionsButton)
            {
                float textY = region.Y + (region.Height - font.LineHeight * s) * 0.5f;
                renderer.DrawText(font, ResetButtonLabel, region.X + ButtonPaddingX * s, textY, s, LabelColor);
                // The hint sits to the right of the button.
                renderer.DrawText(font, Hint, region.X + region.Width + 12 * s, textY, s * 0.875f, LabelColor);
            }
        }

        /// <summary>Draws a rectangle outline of <see cref="OutlineThickness"/> pixels inside the rectangle.</summary>
        public static void Outline(StockUiRenderer renderer, float x, float y, float width, float height, UiColor color)
        {
            float t = Math.Min(OutlineThickness, Math.Min(width, height) * 0.5f);
            Fill(renderer, x, y, width, t, color);                       // top
            Fill(renderer, x, y + height - t, width, t, color);          // bottom
            Fill(renderer, x, y + t, t, height - 2 * t, color);          // left
            Fill(renderer, x + width - t, y + t, t, height - 2 * t, color); // right
        }

        private static void Fill(StockUiRenderer renderer, float x, float y, float width, float height, UiColor color) =>
            renderer.DrawTextureRect(SolidTexture, SolidX, SolidY, 1, 1, x, y, width, height, color);
    }
}

// src/Gordian.App/Graphics/StockUiWindowEffectView.cs
using System;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws a frame of a stock window's opening or closing effect (#698, <see cref="StockUiWindowEffect"/>): the window's own
    /// background and border, without its title, rows or pointer, scaled about the centre of the window's rectangle.
    /// </summary>
    public static class StockUiWindowEffectView
    {
        public static void Draw(StockUiRenderer renderer, StockUiOpenMenu menu, StockUiPlacement placement, StockUiWindowEffectFrame effect)
        {
            if (placement.Hidden) return;
            DrawPanel(renderer, menu, placement, effect.GhostScale, effect.GhostOpacity);
            DrawPanel(renderer, menu, placement, effect.PanelScale, effect.PanelOpacity);
        }

        private static void DrawPanel(StockUiRenderer renderer, StockUiOpenMenu menu, StockUiPlacement placement, float share, float opacity)
        {
            if (share <= 0 || opacity <= 0) return;
            var frame = menu.Menu.Frame;
            float s = placement.Scale;
            float cx = placement.X + frame.Width * s * 0.5f, cy = placement.Y + frame.Height * s * 0.5f;
            float ps = s * share;
            var at = new StockUiPlacement(cx - frame.Width * ps * 0.5f, cy - frame.Height * ps * 0.5f, ps, false);
            float before = renderer.Opacity;
            renderer.Opacity = before * Math.Clamp(opacity, 0f, 1f);
            // The background parts only: every other frame part (title, band, labels) is left out.
            renderer.DrawMenu(menu.Menu, at, includeButtons: false, excludeFramePart: static _ => true, opaqueBody: true,
                frameHeight: frame.AuthoredHeight > 0 ? frame.Height : null, frameImage: menu.FrameImage);
            renderer.Opacity = before;
        }
    }
}

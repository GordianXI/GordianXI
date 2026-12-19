// src/Gordian.App/Graphics/StockUiWindowEffectView.cs
using System;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws a frame of a stock window's opening or closing effect (#698, <see cref="StockUiWindowEffect"/>): the window's own
    /// background and border, without its title, rows or pointer, scaled about the centre of the window's rectangle. The
    /// panels do not hide the compass but cover it: retail draws it around the synthesis result's box and the target command
    /// menu while they open and collapse over it, and hides it only while the window itself is up (local LSB, 2026-12-17,
    /// #1337; PR #1388 review). The HUD moves the compass under them (<see cref="StockUiRenderer.EffectPanelsFrom"/>).
    /// </summary>
    public static class StockUiWindowEffectView
    {
        public static void Draw(StockUiRenderer renderer, StockUiOpenMenu menu, StockUiPlacement placement, StockUiWindowEffectFrame effect) =>
            Draw(renderer, menu.Menu, placement, effect, menu.FrameImage);

        /// <summary>The effect of a window drawn from <paramref name="definition"/> outside the menu stack (the synthesis result's item info, #1337).</summary>
        public static void Draw(StockUiRenderer renderer, UiMenuDefinition definition, StockUiPlacement placement, StockUiWindowEffectFrame effect,
            UiImage? frameImage = null)
        {
            if (placement.Hidden) return;
            int drawn = renderer.DrawnWindows.Count;
            DrawPanel(renderer, definition, frameImage, placement, effect.GhostScale, effect.GhostOpacity);
            DrawPanel(renderer, definition, frameImage, placement, effect.PanelScale, effect.PanelOpacity);
            renderer.ForgetDrawnWindows(drawn);
        }

        private static void DrawPanel(StockUiRenderer renderer, UiMenuDefinition definition, UiImage? frameImage, StockUiPlacement placement, float share,
            float opacity)
        {
            if (share <= 0 || opacity <= 0) return;
            renderer.MarkEffectPanel();
            var frame = definition.Frame;
            float s = placement.Scale;
            float cx = placement.X + frame.Width * s * 0.5f, cy = placement.Y + frame.Height * s * 0.5f;
            float ps = s * share;
            var at = new StockUiPlacement(cx - frame.Width * ps * 0.5f, cy - frame.Height * ps * 0.5f, ps, false);
            float before = renderer.Opacity;
            renderer.Opacity = before * Math.Clamp(opacity, 0f, 1f);
            // The background parts only: every other frame part (title, band, labels) is left out.
            renderer.DrawMenu(definition, at, includeButtons: false, excludeFramePart: static _ => true, opaqueBody: true,
                frameHeight: frame.AuthoredHeight > 0 ? frame.Height : null, frameImage: frameImage);
            renderer.Opacity = before;
        }
    }
}

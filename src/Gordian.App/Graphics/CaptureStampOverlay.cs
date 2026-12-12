// src/Gordian.App/Graphics/CaptureStampOverlay.cs
using System;
using System.Numerics;
using Hexa.NET.ImGui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the capture stamp (cutscene capture spec, "The stamp"; <c>docs/events/capture-mode.md</c>): one line of white
    /// text on a black box in the top-left corner, 8 px from both edges, 14 px high on a 1080-line frame and scaled with the
    /// frame's height. It goes on ImGui's foreground draw list in the frame's last pass, over the game, its fades and its UI;
    /// while capturing nothing else is drawn in that pass.
    /// </summary>
    public static class CaptureStampOverlay
    {
        /// <summary>Distance from the top and left edges, in pixels.</summary>
        public const float Margin = 8f;

        /// <summary>Text height on a 1080-line frame, in pixels.</summary>
        public const float HeightAt1080 = 14f;

        /// <summary>Space between the text and the box's edge, as a fraction of the text height.</summary>
        private const float PaddingFraction = 0.2f;

        /// <summary>The text height for a frame <paramref name="frameHeight"/> pixels high.</summary>
        public static float TextHeight(float frameHeight) => MathF.Max(8f, HeightAt1080 * frameHeight / 1080f);

        /// <summary>Draws <paramref name="text"/> for a frame <paramref name="frameHeight"/> pixels high (inside an ImGui frame).</summary>
        public static void Draw(string text, float frameHeight)
        {
            ArgumentNullException.ThrowIfNull(text);
            float size = TextHeight(frameHeight);
            float pad = MathF.Round(size * PaddingFraction);
            ImGui.PushFont(ImGui.GetFont(), size);
            try
            {
                var extent = ImGui.CalcTextSize(text);
                var drawList = ImGui.GetForegroundDrawList();
                var origin = new Vector2(Margin, Margin);
                drawList.AddRectFilled(origin, origin + extent + new Vector2(2 * pad, 2 * pad), 0xFF000000);
                drawList.AddText(origin + new Vector2(pad, pad), 0xFFFFFFFF, text);
            }
            finally
            {
                ImGui.PopFont();
            }
        }
    }
}

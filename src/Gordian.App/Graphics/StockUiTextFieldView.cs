// src/Gordian.App/Graphics/StockUiTextFieldView.cs
using System;
using System.Diagnostics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws a <see cref="StockUiTextField"/> being typed in (#400): its text scrolled to keep the caret in view and the
    /// blinking caret. The one drawing the macro editor and an equipment set's Change Name share.
    /// </summary>
    public static class StockUiTextFieldView
    {
        private const double CaretBlinkSeconds = 0.5;
        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>
        /// Draws the field's text with its left edge at <paramref name="x"/> and its top at <paramref name="y"/> (screen pixels,
        /// <paramref name="scale"/> the UI scale); <paramref name="maxWidth"/> is the room in authored pixels, past which the
        /// text scrolls left so the caret stays in view.
        /// </summary>
        public static void Draw(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, StockUiTextField field, float x, float y, float scale,
            long timestamp, float maxWidth = float.MaxValue)
        {
            var view = field.View;
            string text = view.Text;
            int caret = Math.Clamp(view.Caret, 0, text.Length);
            Func<string, float> measure = logFont != null ? t => logFont.MeasureWidth(t) : t => font.MeasureWidth(t);
            float caretX = measure(text[..caret]);
            float shift = caretX > maxWidth ? caretX - maxWidth : 0;
            if (logFont != null && (view.Phrases.Count > 0 || view.PreviewLength > 0)) DrawRich(renderer, logFont, view, x - shift * scale, y, scale);
            else DrawLine(renderer, font, logFont, text, x - shift * scale, y, scale);
            bool on = (timestamp / (long)(Stopwatch.Frequency * CaretBlinkSeconds)) % 2 == 0;
            if (on)
            {
                float height = logFont != null ? StockUiLogFont.CellHeight - 2 : font.LineHeight;
                renderer.DrawTextureRect("colorbal", 7, 23, 1, 1, x + (caretX - shift) * scale, y + 1 * scale, 1 * scale, height * scale, White);
            }
        }

        /// <summary>
        /// Where the field's text starts on screen, scrolled as <see cref="Draw"/> scrolls it, and the x of the completed word
        /// (the auto-translate menu's anchor; #388).
        /// </summary>
        public static float PreviewX(StockUiLogFont logFont, StockUiTextField field, float x, float scale, float maxWidth = float.MaxValue)
        {
            var view = field.View;
            string text = view.Text;
            int caret = Math.Clamp(view.Caret, 0, text.Length);
            float caretX = logFont.MeasureWidth(text.AsSpan(0, caret));
            float shift = caretX > maxWidth ? caretX - maxWidth : 0;
            return x + (logFont.MeasureWidth(text.AsSpan(0, Math.Clamp(view.PreviewStart, 0, text.Length))) - shift) * scale;
        }

        /// <summary>
        /// A macro line being typed (#388): the chosen auto-translate phrases in pale blue with no markers, as retail's macro
        /// editor draws a line under edit (the maintainer's retail capture <c>388-macro-phrase-editing.png</c>, 2026-12-09:
        /// "/ma Stone &lt;t&gt;" with "Stone" blue), the menu's highlighted row in green where the word it completes was typed
        /// (the chat input line's colours, <see cref="StockUiChatWindow.InputPhraseColor"/>).
        /// </summary>
        private static void DrawRich(StockUiRenderer renderer, StockUiLogFont logFont, StockUiChatInput.LineView view, float x, float y, float scale)
        {
            string text = view.Text;
            for (int i = 0; i < text.Length;)
            {
                UiColor color = White;
                int next = text.Length;
                if (view.PreviewLength > 0 && i >= view.PreviewStart && i < view.PreviewStart + view.PreviewLength)
                    (color, next) = (StockUiChatWindow.InputPreviewColor, view.PreviewStart + view.PreviewLength);
                else
                {
                    if (view.PreviewLength > 0 && view.PreviewStart > i) next = Math.Min(next, view.PreviewStart);
                    foreach (var phrase in view.Phrases)
                    {
                        if (i >= phrase.Start && i < phrase.Start + phrase.Length) { (color, next) = (StockUiChatWindow.InputPhraseColor, phrase.Start + phrase.Length); break; }
                        if (phrase.Start > i) next = Math.Min(next, phrase.Start);
                    }
                }
                x = logFont.Draw(renderer, text.AsSpan(i, next - i), x, y, scale, color);
                i = next;
            }
        }

        private static void DrawLine(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, string text, float x, float y, float scale)
        {
            if (text.Length == 0) return;
            if (logFont != null) logFont.Draw(renderer, text, x, y, scale, White);
            else renderer.DrawText(font, text, x, y + 2 * scale, scale);
        }
    }
}

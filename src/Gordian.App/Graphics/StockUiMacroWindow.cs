// src/Gordian.App/Graphics/StockUiMacroWindow.cs
using System;
using System.Diagnostics;
using Gordian.Engine.Macros;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Draws the macro windows' client content (#339) over their DAT frames (<see cref="StockUiMacroMenus"/>): the book
    /// list's book names, the palettes' macro titles on their keys, the macro editor's key label, title and lines, and the
    /// field being typed in with its caret. Also the palette shown in play while Ctrl / Alt (LT / RT) is held.
    /// Layout is ours where no capture shows it (PROVISIONAL): titles in <c>fontshp</c> at 7/8 from a key's top left, lines in
    /// the log font 6 px into their boxes, the editor's key label centred in its box (BG-Wiki's editor screenshot).
    /// </summary>
    public static class StockUiMacroWindow
    {
        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);

        /// <summary>The macro title on a palette key: 4 px in from the key's top left.</summary>
        private const float KeyTitleX = 4, KeyTitleY = 3;

        /// <summary>Text inside the editor's boxes and the book rows.</summary>
        private const float FieldTextX = 6, BookTextX = 10;

        /// <summary>The caret blinks every half second, as the chat input line's.</summary>
        private const double CaretBlinkSeconds = 0.5;

        /// <summary>Draws a macro window's content (the frame and the DAT labels are drawn already).</summary>
        public static void Draw(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            StockUiPlacement placement, long timestamp)
        {
            var macros = menu.MacroLibrary;
            if (macros == null) return;
            switch (menu.MacroView)
            {
                case StockUiMacroView.BookList:
                    DrawBookList(renderer, library, font, menu, macros, placement, timestamp);
                    break;
                case StockUiMacroView.PaletteEditor:
                    DrawKeyTitles(renderer, font, menu.Menu, placement, macros.GetSet(menu.MacroBook, menu.MacroSet));
                    break;
                case StockUiMacroView.Editor:
                    DrawEditor(renderer, library, font, logFont, menu, macros, placement, timestamp);
                    break;
            }
        }

        private static void DrawBookList(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiOpenMenu menu, MacroLibrary macros,
            StockUiPlacement placement, long timestamp)
        {
            float s = placement.Scale;
            var definition = menu.Menu;
            for (int row = 1; row <= StockUiMacroMenus.BooksPerPage; row++)
            {
                if (definition.FindButton(row) is not { } button) continue;
                int book = menu.MacroBookPage * StockUiMacroMenus.BooksPerPage + row - 1;
                float x = placement.X + (button.X + BookTextX) * s;
                float y = placement.Y + button.Y * s + (button.Height - font.LineHeight) * 0.5f * s;
                if (menu.MacroFieldButton == row && menu.MacroField is { IsOpen: true } field)
                {
                    DrawField(renderer, font, null, field, x, y, s, timestamp);
                    continue;
                }
                UiColor? tint = row == menu.SelectedButtonId ? StockUiMenuWindow.SelectedGlyphTint : null;
                renderer.DrawText(font, macros.GetBookTitle(book), x, y, s, tint);
                if (book == macros.CurrentBook)
                {
                    // The current book's red underline under its row (maintainer retail capture 2026-10-13).
                    renderer.DrawTextureRect("colorbal", 7, 23, 1, 1, placement.X + button.X * s, placement.Y + (button.Y + button.Height) * s,
                        button.Width * s, 2 * s, CurrentBookBar);
                }
            }
            // The page arrows beside the list (buttons 21 / 22, outside the frame, which the menu drawing leaves out).
            foreach (int id in new[] { StockUiMacroMenus.BookPrevPage, StockUiMacroMenus.BookNextPage })
            {
                if (definition.FindButton(id) is not { } arrow) continue;
                foreach (var shape in arrow.Shapes)
                {
                    if (shape.Kind == 0 && library.TryGetImage(shape, out var image)) renderer.DrawImage(image, placement.X + arrow.X * s, placement.Y + arrow.Y * s, s);
                }
            }
        }

        /// <summary>The macro titles on a palette's keys (buttons 1-10 Ctrl, 11-20 Alt of a set's 20 macros).</summary>
        private static void DrawKeyTitles(StockUiRenderer renderer, UiFont font, UiMenuDefinition definition, StockUiPlacement placement, Macro[] set,
            int firstButton = 1, int count = MacroLibrary.MacrosPerSet)
        {
            float s = placement.Scale;
            float ts = s * StockUiPartyWindow.TextScale;
            for (int i = 0; i < count && i < set.Length; i++)
            {
                if (set[i].Title.Length == 0 || definition.FindButton(firstButton + i) is not { } button) continue;
                float x = placement.X + (button.X + KeyTitleX) * s, y = placement.Y + (button.Y + KeyTitleY) * s;
                renderer.SetClip(placement.X + button.X * s, placement.Y + button.Y * s, button.Width * s, button.Height * s);
                renderer.DrawText(font, set[i].Title, x, y, ts);
                renderer.ClearClip();
            }
        }

        private static void DrawEditor(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont, StockUiOpenMenu menu,
            MacroLibrary macros, StockUiPlacement placement, long timestamp)
        {
            float s = placement.Scale;
            var slot = menu.MacroSlot;
            var macro = macros.Get(slot);
            // ("Edit Macros" above the window is the help bar's title, drawn by the HUD, as the BG-Wiki screenshot shows.)
            // The key ("Ctrl 1") centred in its box.
            string key = (slot.Palette == MacroPalette.Alt ? "Alt " : "Ctrl ") + ((slot.Key + 1) % 10).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var keyBox = StockUiMacroMenus.KeyBox;
            renderer.DrawText(font, key, placement.X + (keyBox.X + (keyBox.Width - font.MeasureWidth(key)) * 0.5f) * s,
                placement.Y + (keyBox.Y + (keyBox.Height - font.LineHeight) * 0.5f) * s, s);

            var field = menu.MacroField;
            bool editing(int button) => menu.MacroFieldButton == button && field is { IsOpen: true };

            var titleBox = StockUiMacroMenus.TitleBox;
            float titleY = placement.Y + (titleBox.Y + (titleBox.Height - StockUiLogFont.CellHeight) * 0.5f) * s;
            float titleX = placement.X + (titleBox.X + FieldTextX) * s;
            if (editing(StockUiMacroMenus.EditorTitle)) DrawField(renderer, font, logFont, field!, titleX, titleY, s, timestamp);
            else DrawLine(renderer, font, logFont, macro.Title, titleX, titleY, s);

            Action? completion = null;
            for (int line = 0; line < MacroLibrary.LinesPerMacro; line++)
            {
                var box = StockUiMacroMenus.LineBox(line);
                float x = placement.X + (box.X + FieldTextX) * s;
                float y = placement.Y + (box.Y + (box.Height - StockUiLogFont.CellHeight) * 0.5f) * s;
                renderer.SetClip(placement.X + box.X * s, placement.Y + box.Y * s, box.Width * s, box.Height * s);
                if (editing(StockUiMacroMenus.EditorFirstLine + line))
                {
                    float room = box.Width - 2 * FieldTextX;
                    DrawField(renderer, font, logFont, field!, x, y, s, timestamp, room);
                    // The auto-translate menu (#388) over the window, drawn once the line's clip is gone.
                    if (logFont != null && field!.View.Completion.IsOpen)
                    {
                        var lineBox = box;
                        float anchor = StockUiTextFieldView.PreviewX(logFont, field, x, s, room);
                        completion = () => StockUiChatWindow.DrawCompletion(renderer, library, logFont, field.View.Completion, anchor,
                            placement.Y + lineBox.Y * s, placement.X + (lineBox.X + lineBox.Width) * s, s, placement.Y + (lineBox.Y + lineBox.Height) * s);
                    }
                }
                else DrawPhraseLine(renderer, library, font, logFont, macro.RichLines[line], x, y, s);
                renderer.ClearClip();
            }
            completion?.Invoke();
        }

        /// <summary>
        /// A macro line not being typed (#388): each auto-translate phrase between the green and red markers, its label in the
        /// line's own colour, as retail's macro editor shows it (the maintainer's retail capture
        /// <c>388-macro-phrase-not-editing.png</c>, 2026-12-09: "/ma {Stone} &lt;t&gt;"); the markers are the chat log's
        /// (<see cref="StockUiChatWindow.GaijiGroup"/>, coloured braces without it).
        /// </summary>
        private static void DrawPhraseLine(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, StockUiLogFont? logFont,
            Gordian.Core.Network.ChatText line, float x, float y, float s)
        {
            if (line.Phrases.Count == 0 || logFont == null)
            {
                DrawLine(renderer, font, logFont, line.Phrases.Count == 0 ? line.Text : line.Display, x, y, s);
                return;
            }
            int pos = 0;
            foreach (var phrase in line.Phrases)
            {
                x = logFont.Draw(renderer, line.Text.AsSpan(pos, phrase.Start - pos), x, y, s, White);
                x = DrawMarker(StockUiChatWindow.AutoTranslateOpenImage, "{", StockUiChatWindow.FallbackOpenColor, x);
                x = logFont.Draw(renderer, line.Text.AsSpan(phrase.Start, phrase.Length), x, y, s, White);
                x = DrawMarker(StockUiChatWindow.AutoTranslateCloseImage, "}", StockUiChatWindow.FallbackCloseColor, x);
                pos = phrase.Start + phrase.Length;
            }
            logFont.Draw(renderer, line.Text.AsSpan(pos), x, y, s, White);

            float DrawMarker(int image, string brace, UiColor fallback, float at)
            {
                if (library.TryGetGroup(StockUiChatWindow.GaijiGroup, out var gaiji) && image < gaiji.Images.Count)
                {
                    renderer.DrawImage(gaiji.Images[image], at, y, s);
                    return at + StockUiChatLog.MarkerAdvance * s;
                }
                return logFont.Draw(renderer, brace, at, y, s, fallback);
            }
        }

        /// <summary>The field being typed in (<see cref="StockUiTextFieldView"/>).</summary>
        private static void DrawField(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, StockUiTextField field, float x, float y, float s,
            long timestamp, float maxWidth = float.MaxValue) =>
            StockUiTextFieldView.Draw(renderer, font, logFont, field, x, y, s, timestamp, maxWidth);

        private static void DrawLine(StockUiRenderer renderer, UiFont font, StockUiLogFont? logFont, string text, float x, float y, float s)
        {
            if (text.Length == 0) return;
            if (logFont != null) logFont.Draw(renderer, text, x, y, s, White);
            else renderer.DrawText(font, text, x, y + 2 * s, s);
        }

        /// <summary>The current book's red underline in the book list (maintainer retail capture 2026-10-13), as the config pages mark the value in effect.</summary>
        private static readonly UiColor CurrentBookBar = new(0x80, 0x18, 0x18, 0x80);

        /// <summary>
        /// How far right the palette moves when Macro Palette Position shifts it (Static always, Dynamic while engaged): retail
        /// draws your own HP / MP / TP bars at its left then (maintainer retail capture 2026-10-13, 1:1; measured to about
        /// 4 px on a cropped capture).
        /// </summary>
        public const float CombatShift = 128;

        /// <summary>
        /// Button Edit / Line Edit beside the palettes and the editor (always shown while those have the cursor; + / Y moves the
        /// cursor onto them). The first entry, Copy, is drawn highlighted as in the capture.
        /// </summary>
        public static void DrawOptions(StockUiRenderer renderer, UiResourceLibrary library, UiMenuDefinition options, StockUiPlacement at)
        {
            renderer.DrawMenu(options, at, includeButtons: false, opaqueBody: true);
            foreach (var button in options.Buttons)
            {
                foreach (var shape in button.Shapes)
                {
                    if (shape.Kind != 0 || !library.TryGetImage(shape, out var label)) continue;
                    DrawLabel(renderer, label, at.X + button.X * at.Scale, at.Y + button.Y * at.Scale, at.Scale, button.ButtonId == StockUiMacroMenus.OptionCopy);
                }
            }
        }

        private static void DrawLabel(StockUiRenderer renderer, UiImage label, float x, float y, float scale, bool selected)
        {
            if (!selected)
            {
                renderer.DrawImage(label, x, y, scale);
                return;
            }
            foreach (var part in label.Parts)
            {
                UiColor? tint = part.BlendMode != UiBlendMode.Alpha ? null
                    : StockUiMenuWindow.IsGlyph(part) ? StockUiMenuWindow.SelectedGlyphTint : StockUiMenuWindow.SelectedCapsuleTint;
                renderer.DrawPart(part, x, y, scale, tint);
            }
        }

        /// <summary>
        /// The palette in play (#339): the held palette's row (Full <c>mcr1long</c> / <c>mcr2long</c>, or the Compact
        /// <c>mcr1pall</c> / <c>mcr2pall</c>) at its authored place (16,48), moved <see cref="CombatShift"/> right when Misc. 2
        /// "Macro Palette Position" says so (Static always, Dynamic while engaged), with each key's macro title and the key picked
        /// with Left / Right (the d-pad on a pad) highlighted as a selected menu entry. <paramref name="helpBarPush"/> gives how far
        /// (screen px) the palette moves down to clear a larger help bar (#621 round 3). Returns where it was drawn.
        /// </summary>
        public static StockUiPlacement? DrawPlayPalette(StockUiRenderer renderer, UiResourceLibrary library, UiFont font, MacroController macros,
            bool compact, bool shifted, float scale, uint width, uint height, Func<UiMenuFrame, float, float>? helpBarPush = null)
        {
            var palette = macros.ShownPalette;
            if (palette == MacroPalette.None || !library.TryGetMenu(StockUiMacroMenus.PaletteMenu(palette, compact), out var definition)) return null;
            var f = definition.Frame;
            var at = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height);
            if (shifted) at = at with { X = at.X + CombatShift * scale };
            if (helpBarPush?.Invoke(f, scale) is float push && push > 0) at = at with { Y = Math.Min(at.Y + push, Math.Max(0, height - f.Height * scale)) };
            // Opaque like the menu windows: the maintainer's retail check (#454, round A1 of the 2026-10-27 test).
            renderer.DrawMenu(definition, at, includeButtons: false, opaqueBody: true);
            int selected = macros.SelectedKey + 1;
            foreach (var button in definition.Buttons)
            {
                foreach (var shape in button.Shapes)
                {
                    if (shape.Kind != 0 || !library.TryGetImage(shape, out var label)) continue;
                    DrawLabel(renderer, label, at.X + button.X * scale, at.Y + button.Y * scale, scale, button.ButtonId == selected);
                }
            }
            var set = macros.Library.GetSet(macros.Library.CurrentBook, macros.Library.CurrentSet);
            var row = new Macro[MacroLibrary.KeysPerPalette];
            Array.Copy(set, palette == MacroPalette.Alt ? MacroLibrary.KeysPerPalette : 0, row, 0, row.Length);
            DrawKeyTitles(renderer, font, definition, at, row, 1, MacroLibrary.KeysPerPalette);
            return at;
        }
    }
}

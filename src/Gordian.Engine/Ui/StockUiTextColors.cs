// src/Gordian.Engine/Ui/StockUiTextColors.cs
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The colours of a log line's styled runs (#633): the message tables' in-line codes (<c>1F c</c> text colour,
    /// <c>1E n</c> highlight) and the substitutions the client colours by what they are. Half scale (0x80 = the glyph's own
    /// colour), as every log colour. A null colour keeps the line's own (its channel's or Font Colors row's).
    /// <para>
    /// What the tables hold (a census of every English client and zone table, 2026-12-04, #633): <c>1F c</c> opens a line
    /// (36,000 uses; 0x8D 10,271, 0x79 9,176, 0xA1 5,742, 0x7B 5,463, 0x0F 3,113, 0x8A 1,701, 0x92 442, 0x97 78, 0xC8 77,
    /// 0x7A 60, 0xD0 40, 0x83 37, 0x09 21, others under 10) and only five times stands inside one; <c>1E n</c> is the
    /// in-line highlight (<c>1E 05</c> word <c>1E 01</c>, 2,325 pairs in the zone tables: "Your <c>1E 05</c>EF Badge<c>1E 01</c>
    /// vanishes!"). The lines that name an item or a key item ("Obtained: ...", "Obtained key item: ...") carry no code at
    /// all, so a colour retail gives such a name comes from the client, by the 0x01 tag's kind.
    /// </para>
    /// </summary>
    public static class StockUiTextColors
    {
        /// <summary>The colour of a run of <paramref name="category"/> (with <paramref name="code"/> for the code kinds), or null.</summary>
        public static UiColor? Resolve(ChatLogRunCategory category, byte code) => category switch
        {
            ChatLogRunCategory.Code => ForCode(code),
            ChatLogRunCategory.Highlight => ForHighlight(code),
            _ => ForCategory(category),
        };

        /// <summary>
        /// The colour of a <c>1F c</c> code, or null (the line's colour). None is known: the tables' codes open whole lines,
        /// and the one checked against retail, <c>1F 79</c> on "Gemini attains level 2!" (7027 message 9), is drawn like the
        /// code-less "Gemini gains 160 experience points." and "Gemini falls to level 1." (the maintainer's retail screenshot,
        /// round 1 of #633, 2026-12-05). A first reading of <c>c</c> as a chat mode with a Font Colors row (121 Basic
        /// system messages, after the labels of a Windower <c>colortest.lua</c>) drew that line yellow and was wrong, so the
        /// codes keep the line's colour until retail shows a code that changes it (#814).
        /// </summary>
        public static UiColor? ForCode(byte code) => Codes.TryGetValue(code, out var color) ? color : null;

        /// <summary>The colour of a <c>1E n</c> highlight, or null when not known.</summary>
        public static UiColor? ForHighlight(byte code) => Highlights.TryGetValue(code, out var color) ? color : null;

        /// <summary>The colour the client gives a substitution of <paramref name="category"/>, or null (the line's colour).</summary>
        public static UiColor? ForCategory(ChatLogRunCategory category) => Categories.TryGetValue(category, out var color) ? color : null;

        private static readonly Dictionary<byte, UiColor> Codes = new();

        private static readonly Dictionary<byte, UiColor> Highlights = new();

        /// <summary>
        /// The substitutions retail colours on their own, read from the retail client on local LSB (2026-12-04,
        /// <c>633-log-obtained-item-green.png</c>, <c>633-log-key-item-and-cure.png</c>): "Obtained: Flask of distilled
        /// water." draws the item's name green after a white "Obtained:"; "Obtained key item: Blue acidity tester." draws the
        /// key item's name lavender blue. The log adds its glyphs to the backdrop (#849), so the colours are retail's peaks
        /// less the backdrop under them, halved (local LSB 2026-12-11): the item (163, 255, 43) over (33, 28, 39), the key
        /// items (166, 165, 255) over (37, 35, 58) and (176, 175, 255) over (46, 45, 85). Spell and ability names, entity
        /// names and numbers keep their line's colour ("Gemini casts Cure.", "Gemini uses Divine Seal.", "Gemini gains 3500
        /// limit points." are one colour each), so they have no entry.
        /// </summary>
        private static readonly Dictionary<ChatLogRunCategory, UiColor> Categories = new()
        {
            [ChatLogRunCategory.Item] = new UiColor(0x41, 0x80, 0x02, 0x80),
            [ChatLogRunCategory.KeyItem] = new UiColor(0x41, 0x41, 0x80, 0x80),
        };
    }
}

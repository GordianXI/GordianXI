// src/Gordian.Engine/Ui/StockUiTextColors.cs
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The colours of a log line's styled runs (#633, #814): the message tables' in-line codes (<c>1F c</c> text colour,
    /// <c>1E n</c> highlight) and the substitutions the client colours by what they are. Half scale (0x80 = the glyph's own
    /// colour), as every log colour. A null colour keeps the line's own (its channel's or Font Colors row's).
    /// <para>
    /// What the tables hold (a census of every English client and zone table, 2026-12-04, #633): <c>1F c</c> opens a line
    /// (36,000 uses; 0x8D 10,271, 0x79 9,176, 0xA1 5,742, 0x7B 5,463, 0x0F 3,113, 0x8A 1,701, 0x92 442, 0x97 78, 0xC8 77,
    /// 0x7A 60, 0xD0 40, 0x83 37, 0x09 21, others under 10) and only five times stands inside one; <c>1E n</c> is the
    /// in-line highlight (<c>1E 05</c> word <c>1E 01</c>, 2,325 pairs in the zone tables: "Your <c>1E 05</c>EF Badge<c>1E 01</c>
    /// vanishes!"). The lines that name an item or a key item ("Obtained: ...", "Obtained key item: ...") carry no code
    /// at all, so a colour retail gives such a name comes from the client, by the 0x01 tag's kind.
    /// </para>
    /// <para>
    /// Measured on the retail client with Windower on local LSB (2026-12-09, #814; <c>814-1F-codes-1-255.png</c>,
    /// <c>814-1E-highlights-*.png</c> and the notes in <c>814-log-colour-codes.txt</c>, Retail Captures), by printing a line
    /// per code with the code's bytes in it (Windower's <c>add_to_chat</c>). <c>1F c</c> draws the text after it in the
    /// colour of chat mode <c>c</c>, at the start of a line too: <c>1F 79</c> "Gemini attains level 2!" is the same pale
    /// yellow as chat mode 121 (Basic system messages) and as the code-less "Gemini gains 500 experience points.", which
    /// is why round 1 of #633 saw them alike. The fixed colours are each code's glyph median, corrected for the navy the
    /// glyph edges blend with (true = (median - 51) / 0.8 per channel under 240, the fit that brings the 23 Font Colors
    /// modes back to their defaults within about 20), halved to the half scale. <b>Beyond xi-tools:</b> the palette.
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
        /// The colour of a <c>1F c</c> code: its Font Colors row's retail default (<see cref="FontColorForCode"/>; the
        /// player's own colour is applied where the line is drawn), else its fixed colour; white for the codes retail
        /// draws white (most of 1-252), null for 0 and 253-255 (253 is the auto-translate marker, not a colour).
        /// </summary>
        public static UiColor? ForCode(byte code)
        {
            if (FontColorForCode(code) is { } row) return StockUiFontColors.Get(row).Default.ToUiColor();
            if (Codes.TryGetValue(code, out var color)) return color;
            return code is >= 1 and <= 252 ? White : null;
        }

        /// <summary>
        /// The Font Colors row whose colour a <c>1F c</c> code takes, or null. The chat modes Windower's
        /// <c>colortest.lua</c> names after Font Colors rows, each measured at that row's retail default: 1 Say, 2 Shout,
        /// 4 Tell, 5 Party, 6 Linkshell, 7 Emotes, 8 Calls for help, 17 Messages, 142 NPC conversations, 50 Standard battle,
        /// 121 Basic system, 20-22 / 60 / 61 / 63 others', 28-30 / 56 / 57 / 59 your own. PROVISIONAL: that these follow the
        /// player's colours (only the defaults were seen), and that the codes of other modes do not.
        /// </summary>
        public static StockUiFontColorId? FontColorForCode(byte code) => Rows.TryGetValue(code, out var row) ? row : null;

        /// <summary>
        /// The colour of a <c>1E n</c> highlight, or null (1 ends a highlight; 0 and 9 on are not known). The same on every
        /// line (a Say line and a Basic system line, 2026-12-09): 2 green, 3 and 4 lavender blue, 5 magenta, 6 cyan, 7 white,
        /// 8 salmon.
        /// </summary>
        public static UiColor? ForHighlight(byte code) => Highlights.TryGetValue(code, out var color) ? color : null;

        /// <summary>The colour the client gives a substitution of <paramref name="category"/>, or null (the line's colour).</summary>
        public static UiColor? ForCategory(ChatLogRunCategory category) => Categories.TryGetValue(category, out var color) ? color : null;

        private static readonly UiColor White = new(0x80, 0x80, 0x80, 0x80);

        private static readonly Dictionary<byte, StockUiFontColorId> Rows = new()
        {
            [0x01] = StockUiFontColorId.Say,
            [0x02] = StockUiFontColorId.Shout,
            [0x04] = StockUiFontColorId.Tell,
            [0x05] = StockUiFontColorId.Party,
            [0x06] = StockUiFontColorId.Linkshell,
            [0x07] = StockUiFontColorId.Emote,
            [0x08] = StockUiFontColorId.CallForHelp,
            [0x11] = StockUiFontColorId.Message,
            [0x14] = StockUiFontColorId.OthersDamage,
            [0x15] = StockUiFontColorId.OthersMiss,
            [0x16] = StockUiFontColorId.OthersRecover,
            [0x1C] = StockUiFontColorId.SelfDamage,
            [0x1D] = StockUiFontColorId.SelfMiss,
            [0x1E] = StockUiFontColorId.SelfRecover,
            [0x32] = StockUiFontColorId.StandardBattle,
            [0x38] = StockUiFontColorId.SelfBeneficial,
            [0x39] = StockUiFontColorId.SelfDetrimental,
            [0x3B] = StockUiFontColorId.SelfNoEffect,
            [0x3C] = StockUiFontColorId.OthersBeneficial,
            [0x3D] = StockUiFontColorId.OthersDetrimental,
            [0x3F] = StockUiFontColorId.OthersNoEffect,
            [0x79] = StockUiFontColorId.BasicSystem,
            [0x8E] = StockUiFontColorId.Npc,
        };

        /// <summary>The codes with a colour of their own that is not white (the comment is the measured glyph median, R, G, B).</summary>
        private static readonly Dictionary<byte, UiColor> Codes = new()
        {
            [0x03] = new(0x80, 0x40, 0x35, 0x80), // 255, 154, 136
            [0x0A] = new(0x80, 0x50, 0x5A, 0x80), // 255, 179, 196
            [0x0B] = new(0x80, 0x44, 0x32, 0x80), // 255, 160, 130
            [0x0C] = new(0x80, 0x3C, 0x80, 0x80), // 255, 148, 255
            [0x0D] = new(0x1C, 0x80, 0x80, 0x80), // 95, 255, 255
            [0x0E] = new(0x51, 0x80, 0x69, 0x80), // 181, 255, 219
            [0x0F] = new(0x6A, 0x54, 0x80, 0x80), // 221, 185, 255
            [0x10] = new(0x80, 0x5A, 0x80, 0x80), // 255, 196, 255
            [0x1F] = new(0x63, 0x80, 0x80, 0x80), // 209, 255, 255
            [0x24] = new(0x80, 0x80, 0x16, 0x80), // 255, 255, 86
            [0x25] = new(0x75, 0x71, 0x54, 0x80), // 238, 232, 185
            [0x26] = new(0x80, 0x24, 0x46, 0x80), // 255, 108, 163
            [0x27] = new(0x80, 0x14, 0x31, 0x80), // 255, 84, 129
            [0x33] = new(0x80, 0x80, 0x0B, 0x80), // 255, 255, 69
            [0x34] = new(0x80, 0x80, 0x0B, 0x80), // 255, 255, 69
            [0x35] = new(0x75, 0x72, 0x49, 0x80), // 238, 233, 168
            [0x37] = new(0x80, 0x80, 0x13, 0x80), // 255, 255, 81
            [0x3A] = new(0x80, 0x80, 0x1C, 0x80), // 255, 255, 96
            [0x3E] = new(0x80, 0x80, 0x0B, 0x80), // 255, 255, 69
            [0x42] = new(0x80, 0x80, 0x15, 0x80), // 255, 255, 85
            [0x43] = new(0x80, 0x80, 0x50, 0x80), // 255, 255, 179
            [0x44] = new(0x80, 0x80, 0x54, 0x80), // 255, 255, 185
            [0x45] = new(0x80, 0x80, 0x57, 0x80), // 255, 255, 190
            [0x50] = new(0x80, 0x80, 0x22, 0x80), // 255, 255, 105
            [0x53] = new(0x80, 0x80, 0x0C, 0x80), // 255, 255, 71
            [0x55] = new(0x80, 0x80, 0x12, 0x80), // 255, 255, 80
            [0x58] = new(0x80, 0x80, 0x1C, 0x80), // 255, 255, 95
            [0x59] = new(0x80, 0x80, 0x80, 0x80), // 250, 242, 255
            [0x5A] = new(0x80, 0x80, 0x22, 0x80), // 255, 255, 105
            [0x5D] = new(0x80, 0x80, 0x0C, 0x80), // 255, 255, 70
            [0x64] = new(0x80, 0x80, 0x22, 0x80), // 255, 255, 105
            [0x67] = new(0x80, 0x80, 0x0B, 0x80), // 255, 255, 69
            [0x69] = new(0x80, 0x80, 0x11, 0x80), // 255, 255, 78
            [0x6C] = new(0x80, 0x80, 0x1C, 0x80), // 255, 255, 95
            [0x6D] = new(0x80, 0x80, 0x80, 0x80), // 248, 242, 255
            [0x6E] = new(0x80, 0x80, 0x22, 0x80), // 255, 255, 105
            [0x71] = new(0x80, 0x80, 0x0A, 0x80), // 255, 255, 68
            [0x7A] = new(0x80, 0x80, 0x08, 0x80), // 255, 255, 64
            [0x7B] = new(0x80, 0x22, 0x36, 0x80), // 255, 106, 137
            [0x7C] = new(0x80, 0x24, 0x38, 0x80), // 255, 108, 141
            [0x7D] = new(0x80, 0x23, 0x3A, 0x80), // 255, 107, 144
            [0x7E] = new(0x80, 0x23, 0x3D, 0x80), // 255, 107, 149
            [0x7F] = new(0x80, 0x80, 0x5B, 0x80), // 255, 255, 197
            [0x80] = new(0x80, 0x80, 0x60, 0x80), // 255, 255, 205
            [0x81] = new(0x80, 0x80, 0x64, 0x80), // 255, 255, 211
            [0x82] = new(0x80, 0x80, 0x66, 0x80), // 255, 255, 215
            [0x83] = new(0x80, 0x80, 0x49, 0x80), // 255, 255, 168
            [0x84] = new(0x80, 0x80, 0x4C, 0x80), // 255, 255, 172
            [0x85] = new(0x80, 0x80, 0x4E, 0x80), // 255, 255, 175
            [0x86] = new(0x80, 0x80, 0x51, 0x80), // 255, 255, 181
            [0x87] = new(0x80, 0x80, 0x53, 0x80), // 255, 255, 184
            [0x88] = new(0x80, 0x80, 0x57, 0x80), // 255, 255, 190
            [0x89] = new(0x80, 0x80, 0x5A, 0x80), // 255, 255, 196
            [0x8A] = new(0x80, 0x80, 0x60, 0x80), // 255, 255, 205
            [0x8B] = new(0x80, 0x80, 0x64, 0x80), // 255, 255, 211
            [0x8C] = new(0x80, 0x80, 0x66, 0x80), // 255, 255, 215
            [0x8D] = new(0x80, 0x80, 0x06, 0x80), // 255, 255, 60
            [0x9A] = new(0x80, 0x80, 0x0C, 0x80), // 255, 255, 71
            [0x9B] = new(0x80, 0x80, 0x10, 0x80), // 255, 255, 76
            [0x9C] = new(0x80, 0x80, 0x14, 0x80), // 255, 255, 82
            [0x9E] = new(0x00, 0x80, 0x08, 0x80), // 29, 255, 64
            [0x9F] = new(0x80, 0x80, 0x1F, 0x80), // 255, 255, 101
            [0xA0] = new(0x44, 0x3E, 0x5C, 0x80), // 160, 151, 199
            [0xA1] = new(0x3E, 0x3C, 0x41, 0x80), // 151, 147, 155
            [0xA4] = new(0x80, 0x80, 0x80, 0x80), // 248, 242, 255
            [0xA6] = new(0x72, 0x6E, 0x4F, 0x80), // 233, 227, 177
            [0xA7] = new(0x80, 0x14, 0x28, 0x80), // 255, 82, 115
            [0xA8] = new(0x80, 0x80, 0x1C, 0x80), // 255, 255, 95
            [0xA9] = new(0x80, 0x80, 0x1F, 0x80), // 255, 255, 101
            [0xAA] = new(0x80, 0x80, 0x58, 0x80), // 255, 255, 192
            [0xAB] = new(0x80, 0x80, 0x05, 0x80), // 255, 255, 59
            [0xAC] = new(0x80, 0x80, 0x07, 0x80), // 255, 255, 62
            [0xAD] = new(0x80, 0x80, 0x80, 0x80), // 245, 240, 255
            [0xB1] = new(0x80, 0x80, 0x16, 0x80), // 255, 255, 87
            [0xB3] = new(0x80, 0x80, 0x1E, 0x80), // 255, 255, 100
            [0xB4] = new(0x80, 0x80, 0x22, 0x80), // 255, 255, 105
            [0xB5] = new(0x80, 0x80, 0x80, 0x80), // 246, 242, 250
            [0xB8] = new(0x80, 0x80, 0x80, 0x80), // 247, 242, 255
            [0xBA] = new(0x80, 0x80, 0x80, 0x80), // 249, 243, 255
            [0xBD] = new(0x80, 0x80, 0x57, 0x80), // 255, 255, 190
            [0xC8] = new(0x4B, 0x16, 0x80, 0x80), // 171, 86, 255
            [0xC9] = new(0x42, 0x0F, 0x80, 0x80), // 156, 75, 255
            [0xCC] = new(0x00, 0x80, 0x00, 0x80), // 27, 255, 42
            [0xCD] = new(0x46, 0x80, 0x62, 0x80), // 162, 255, 208
            [0xCE] = new(0x80, 0x80, 0x55, 0x80), // 255, 255, 187
            [0xCF] = new(0x3F, 0x4F, 0x80, 0x80), // 152, 177, 255
            [0xD0] = new(0x62, 0x4C, 0x80, 0x80), // 208, 173, 255
            [0xD1] = new(0x4A, 0x14, 0x80, 0x80), // 170, 84, 255
            [0xD2] = new(0x1A, 0x80, 0x80, 0x80), // 93, 255, 255
            [0xD3] = new(0x80, 0x80, 0x36, 0x80), // 255, 255, 137
            [0xD4] = new(0x80, 0x80, 0x38, 0x80), // 255, 255, 140
            [0xD5] = new(0x00, 0x80, 0x00, 0x80), // 26, 255, 38
            [0xD6] = new(0x00, 0x80, 0x00, 0x80), // 27, 255, 42
            [0xD7] = new(0x00, 0x80, 0x00, 0x80), // 28, 255, 47
            [0xD8] = new(0x00, 0x80, 0x00, 0x80), // 28, 255, 52
            [0xD9] = new(0x00, 0x80, 0x04, 0x80), // 28, 255, 57
            [0xDA] = new(0x00, 0x80, 0x08, 0x80), // 29, 255, 64
            [0xDB] = new(0x00, 0x46, 0x80, 0x80), // 31, 162, 255
            [0xDC] = new(0x00, 0x46, 0x80, 0x80), // 32, 163, 255
            [0xDD] = new(0x00, 0x64, 0x80, 0x80), // 25, 212, 255
            [0xDE] = new(0x00, 0x64, 0x80, 0x80), // 25, 211, 255
        };

        /// <summary>The <c>1E n</c> highlights, measured as the codes are (medians (148, 255, 58), (148, 143, 255), (146, 142, 255), (255, 86, 255), (63, 246, 255), (255, 255, 234), (254, 137, 132)).</summary>
        private static readonly Dictionary<byte, UiColor> Highlights = new()
        {
            [0x02] = new UiColor(0x3C, 0x80, 0x04, 0x80),
            [0x03] = new UiColor(0x3C, 0x3A, 0x80, 0x80),
            [0x04] = new UiColor(0x3C, 0x39, 0x80, 0x80),
            [0x05] = new UiColor(0x80, 0x16, 0x80, 0x80),
            [0x06] = new UiColor(0x08, 0x80, 0x80, 0x80),
            [0x07] = new UiColor(0x80, 0x80, 0x72, 0x80),
            [0x08] = new UiColor(0x80, 0x36, 0x32, 0x80),
        };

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

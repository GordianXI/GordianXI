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
    /// Settled on the retail client with Windower on local LSB (#814; Retail Captures <c>814-1F-codes-*.png</c>,
    /// <c>814-font-colors-row-mapping.png</c> and <c>814-log-colour-codes.txt</c>): every code 1-255 printed once at the
    /// default Font Colors (2026-12-09) and once with all 28 rows set to distinct colours (2026-12-12). <c>1F c</c> draws the
    /// text after it, at the start of a line too, in the colour of chat mode <c>c</c>: 156 codes take a Font Colors row (the
    /// colour moved with the row, so it is the player's colour), 28 have a fixed colour of their own and the rest are white.
    /// AkadenTK's census of real server lines (#814, Ashita) found the same rows for every code it sent and the same fixed
    /// <c>7B</c> / <c>8D</c> / <c>A1</c> / <c>C8</c>. Colours are the glyph's own, as the log adds glyphs to its backdrop
    /// (#849): the 95th percentile of the glyph's pixels minus the row's backdrop, halved; a channel that clipped at 255 is
    /// 0x80. <c>1E n</c> is a fixed palette that did not move with any row. <b>Beyond xi-tools:</b> the palette and the
    /// mapping. <b>Differs from #1094</b> (<c>StandardMessages</c>' first table): 121 is the Basic system row (not a fixed
    /// pale yellow) and 208 the Emotes row (not a fixed lavender).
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
        /// draws white, null for 0 and 0xFD (the auto-translate marker, not a colour).
        /// </summary>
        public static UiColor? ForCode(byte code)
        {
            if (FontColorForCode(code) is { } row) return StockUiFontColors.Get(row).Default.ToUiColor();
            if (Codes.TryGetValue(code, out var color)) return color;
            return code is >= 1 and not AutoTranslateMarker ? White : null;
        }

        /// <summary>
        /// The Font Colors row whose colour a <c>1F c</c> code takes, or null: every code whose retail colour moved with that
        /// row when all 28 rows were set to distinct colours (2026-12-12), e.g. 0x01 / 0x09 Say, 0x0A Shout, 0x0D Party,
        /// 0x0F / 0xD0 Emotes, 0xD6 Linkshell 2, 0x79 / 0x7F / 0x83 / 0x88 / 0x8A Basic system, 0x7A Standard battle,
        /// 0x92 / 0x97 NPC conversations.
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

        /// <summary>The auto-translate marker byte, which the decoder reads before any <c>1F</c> could take it.</summary>
        private const byte AutoTranslateMarker = 0xFD;

        private static readonly Dictionary<byte, StockUiFontColorId> Rows = new()
        {
            [0x01] = StockUiFontColorId.Say,
            [0x02] = StockUiFontColorId.Shout,
            [0x03] = StockUiFontColorId.Yell,
            [0x04] = StockUiFontColorId.Tell,
            [0x05] = StockUiFontColorId.Party,
            [0x06] = StockUiFontColorId.Linkshell,
            [0x07] = StockUiFontColorId.Emote,
            [0x08] = StockUiFontColorId.CallForHelp,
            [0x09] = StockUiFontColorId.Say,
            [0x0A] = StockUiFontColorId.Shout,
            [0x0B] = StockUiFontColorId.Yell,
            [0x0C] = StockUiFontColorId.Tell,
            [0x0D] = StockUiFontColorId.Party,
            [0x0E] = StockUiFontColorId.Linkshell,
            [0x0F] = StockUiFontColorId.Emote,
            [0x10] = StockUiFontColorId.CallForHelp,
            [0x11] = StockUiFontColorId.Message,
            [0x12] = StockUiFontColorId.Message,
            [0x14] = StockUiFontColorId.OthersDamage,
            [0x15] = StockUiFontColorId.OthersMiss,
            [0x16] = StockUiFontColorId.OthersRecover,
            [0x17] = StockUiFontColorId.OthersRecover,
            [0x18] = StockUiFontColorId.OthersRecover,
            [0x19] = StockUiFontColorId.OthersDamage,
            [0x1A] = StockUiFontColorId.OthersMiss,
            [0x1B] = StockUiFontColorId.OthersRecover,
            [0x1C] = StockUiFontColorId.SelfDamage,
            [0x1D] = StockUiFontColorId.SelfMiss,
            [0x1E] = StockUiFontColorId.SelfRecover,
            [0x1F] = StockUiFontColorId.SelfRecover,
            [0x20] = StockUiFontColorId.OthersDamage,
            [0x21] = StockUiFontColorId.OthersMiss,
            [0x22] = StockUiFontColorId.OthersRecover,
            [0x23] = StockUiFontColorId.OthersRecover,
            [0x28] = StockUiFontColorId.OthersDamage,
            [0x29] = StockUiFontColorId.OthersMiss,
            [0x2A] = StockUiFontColorId.OthersRecover,
            [0x2B] = StockUiFontColorId.OthersRecover,
            [0x32] = StockUiFontColorId.StandardBattle,
            [0x33] = StockUiFontColorId.StandardBattle,
            [0x34] = StockUiFontColorId.StandardBattle,
            [0x37] = StockUiFontColorId.StandardBattle,
            [0x38] = StockUiFontColorId.SelfBeneficial,
            [0x39] = StockUiFontColorId.SelfDetrimental,
            [0x3A] = StockUiFontColorId.StandardBattle,
            [0x3B] = StockUiFontColorId.SelfNoEffect,
            [0x3C] = StockUiFontColorId.OthersBeneficial,
            [0x3D] = StockUiFontColorId.OthersDetrimental,
            [0x3E] = StockUiFontColorId.StandardBattle,
            [0x3F] = StockUiFontColorId.OthersNoEffect,
            [0x40] = StockUiFontColorId.OthersBeneficial,
            [0x41] = StockUiFontColorId.OthersDetrimental,
            [0x42] = StockUiFontColorId.StandardBattle,
            [0x43] = StockUiFontColorId.OthersNoEffect,
            [0x44] = StockUiFontColorId.OthersNoEffect,
            [0x45] = StockUiFontColorId.OthersNoEffect,
            [0x46] = StockUiFontColorId.SelfMiss,
            [0x47] = StockUiFontColorId.OthersMiss,
            [0x48] = StockUiFontColorId.OthersMiss,
            [0x50] = StockUiFontColorId.StandardBattle,
            [0x51] = StockUiFontColorId.SelfBeneficial,
            [0x52] = StockUiFontColorId.SelfDetrimental,
            [0x53] = StockUiFontColorId.StandardBattle,
            [0x54] = StockUiFontColorId.SelfMiss,
            [0x55] = StockUiFontColorId.StandardBattle,
            [0x56] = StockUiFontColorId.OthersBeneficial,
            [0x57] = StockUiFontColorId.OthersDetrimental,
            [0x58] = StockUiFontColorId.StandardBattle,
            [0x59] = StockUiFontColorId.OthersMiss,
            [0x5A] = StockUiFontColorId.StandardBattle,
            [0x5B] = StockUiFontColorId.OthersBeneficial,
            [0x5C] = StockUiFontColorId.OthersDetrimental,
            [0x5D] = StockUiFontColorId.StandardBattle,
            [0x5E] = StockUiFontColorId.OthersMiss,
            [0x64] = StockUiFontColorId.StandardBattle,
            [0x65] = StockUiFontColorId.SelfBeneficial,
            [0x66] = StockUiFontColorId.SelfDetrimental,
            [0x67] = StockUiFontColorId.StandardBattle,
            [0x68] = StockUiFontColorId.SelfMiss,
            [0x69] = StockUiFontColorId.StandardBattle,
            [0x6A] = StockUiFontColorId.OthersBeneficial,
            [0x6B] = StockUiFontColorId.OthersDetrimental,
            [0x6C] = StockUiFontColorId.StandardBattle,
            [0x6D] = StockUiFontColorId.OthersMiss,
            [0x6E] = StockUiFontColorId.StandardBattle,
            [0x6F] = StockUiFontColorId.OthersBeneficial,
            [0x70] = StockUiFontColorId.OthersDetrimental,
            [0x71] = StockUiFontColorId.StandardBattle,
            [0x72] = StockUiFontColorId.OthersMiss,
            [0x79] = StockUiFontColorId.BasicSystem,
            [0x7A] = StockUiFontColorId.StandardBattle,
            [0x7F] = StockUiFontColorId.BasicSystem,
            [0x80] = StockUiFontColorId.BasicSystem,
            [0x81] = StockUiFontColorId.BasicSystem,
            [0x82] = StockUiFontColorId.BasicSystem,
            [0x83] = StockUiFontColorId.BasicSystem,
            [0x84] = StockUiFontColorId.BasicSystem,
            [0x85] = StockUiFontColorId.BasicSystem,
            [0x86] = StockUiFontColorId.BasicSystem,
            [0x87] = StockUiFontColorId.BasicSystem,
            [0x88] = StockUiFontColorId.BasicSystem,
            [0x89] = StockUiFontColorId.BasicSystem,
            [0x8A] = StockUiFontColorId.BasicSystem,
            [0x8B] = StockUiFontColorId.BasicSystem,
            [0x8C] = StockUiFontColorId.BasicSystem,
            [0x8E] = StockUiFontColorId.Npc,
            [0x8F] = StockUiFontColorId.Npc,
            [0x90] = StockUiFontColorId.Npc,
            [0x91] = StockUiFontColorId.Npc,
            [0x92] = StockUiFontColorId.Npc,
            [0x93] = StockUiFontColorId.Npc,
            [0x94] = StockUiFontColorId.Npc,
            [0x95] = StockUiFontColorId.Npc,
            [0x96] = StockUiFontColorId.Npc,
            [0x97] = StockUiFontColorId.Npc,
            [0x98] = StockUiFontColorId.Npc,
            [0x99] = StockUiFontColorId.Npc,
            [0xA2] = StockUiFontColorId.OthersRecover,
            [0xA3] = StockUiFontColorId.OthersDamage,
            [0xA4] = StockUiFontColorId.OthersMiss,
            [0xA5] = StockUiFontColorId.OthersRecover,
            [0xA8] = StockUiFontColorId.StandardBattle,
            [0xA9] = StockUiFontColorId.StandardBattle,
            [0xAA] = StockUiFontColorId.OthersNoEffect,
            [0xAB] = StockUiFontColorId.StandardBattle,
            [0xAC] = StockUiFontColorId.StandardBattle,
            [0xAD] = StockUiFontColorId.OthersMiss,
            [0xAE] = StockUiFontColorId.OthersDetrimental,
            [0xAF] = StockUiFontColorId.OthersBeneficial,
            [0xB0] = StockUiFontColorId.OthersDetrimental,
            [0xB1] = StockUiFontColorId.StandardBattle,
            [0xB2] = StockUiFontColorId.OthersBeneficial,
            [0xB3] = StockUiFontColorId.StandardBattle,
            [0xB4] = StockUiFontColorId.StandardBattle,
            [0xB5] = StockUiFontColorId.OthersMiss,
            [0xB6] = StockUiFontColorId.OthersDetrimental,
            [0xB7] = StockUiFontColorId.OthersBeneficial,
            [0xB8] = StockUiFontColorId.OthersMiss,
            [0xB9] = StockUiFontColorId.OthersDamage,
            [0xBA] = StockUiFontColorId.OthersMiss,
            [0xBB] = StockUiFontColorId.OthersRecover,
            [0xBC] = StockUiFontColorId.OthersRecover,
            [0xBD] = StockUiFontColorId.OthersNoEffect,
            [0xBE] = StockUiFontColorId.Npc,
            [0xCD] = StockUiFontColorId.Linkshell,
            [0xD0] = StockUiFontColorId.Emote,
            [0xD2] = StockUiFontColorId.Party,
            [0xD3] = StockUiFontColorId.Unity,
            [0xD4] = StockUiFontColorId.Unity,
            [0xD5] = StockUiFontColorId.Linkshell2,
            [0xD6] = StockUiFontColorId.Linkshell2,
            [0xD9] = StockUiFontColorId.Linkshell2,
            [0xDB] = StockUiFontColorId.AssistJ,
            [0xDC] = StockUiFontColorId.AssistJ,
            [0xDD] = StockUiFontColorId.AssistE,
            [0xDE] = StockUiFontColorId.AssistE,
        };

        /// <summary>The codes with a colour of their own that is not white (the comment is the glyph colour, R, G, B; + = clipped at 255).</summary>
        private static readonly Dictionary<byte, UiColor> Codes = new()
        {
            [0x24] = new(0x80, 0x80, 0x12, 0x80), // 214+, 214+, 35
            [0x25] = new(0x80, 0x80, 0x41, 0x80), // 209+, 210+, 130
            [0x26] = new(0x80, 0x2C, 0x36, 0x80), // 212+, 89, 107
            [0x27] = new(0x80, 0x21, 0x21, 0x80), // 211+, 66, 66
            [0x35] = new(0x80, 0x80, 0x41, 0x80), // 211+, 210+, 130
            [0x7B] = new(0x80, 0x2E, 0x35, 0x80), // 221+, 91, 106
            [0x7C] = new(0x80, 0x2D, 0x34, 0x80), // 221+, 90, 105
            [0x7D] = new(0x80, 0x2D, 0x36, 0x80), // 220+, 90, 107
            [0x7E] = new(0x80, 0x2C, 0x35, 0x80), // 217+, 89, 106
            [0x8D] = new(0x80, 0x80, 0x12, 0x80), // 214+, 214+, 35
            [0x9A] = new(0x80, 0x80, 0x10, 0x80), // 223+, 221+, 33
            [0x9B] = new(0x80, 0x80, 0x12, 0x80), // 221+, 220+, 35
            [0x9C] = new(0x80, 0x80, 0x12, 0x80), // 218+, 218+, 35
            [0x9E] = new(0x06, 0x80, 0x06, 0x80), // 13, 214+, 13
            [0x9F] = new(0x80, 0x80, 0x12, 0x80), // 211+, 211+, 35
            [0xA0] = new(0x40, 0x40, 0x41, 0x80), // 129, 129, 130
            [0xA1] = new(0x40, 0x40, 0x41, 0x80), // 129, 129, 130
            [0xA6] = new(0x68, 0x68, 0x42, 0x80), // 209, 209, 131
            [0xA7] = new(0x80, 0x21, 0x22, 0x80), // 216+, 66, 67
            [0xC8] = new(0x50, 0x20, 0x80, 0x80), // 161, 65, 169+
            [0xC9] = new(0x50, 0x21, 0x80, 0x80), // 161, 66, 200+
            [0xCC] = new(0x04, 0x80, 0x04, 0x80), // 7, 225+, 7
            [0xCE] = new(0x80, 0x80, 0x51, 0x80), // 221+, 220+, 162
            [0xCF] = new(0x40, 0x51, 0x80, 0x80), // 129, 162, 190+
            [0xD1] = new(0x50, 0x20, 0x80, 0x80), // 161, 65, 174+
            [0xD7] = new(0x04, 0x80, 0x04, 0x80), // 9, 223+, 9
            [0xD8] = new(0x05, 0x80, 0x05, 0x80), // 10, 221+, 10
            [0xDA] = new(0x06, 0x80, 0x06, 0x80), // 13, 215+, 13
        };

        /// <summary>
        /// The <c>1E n</c> highlights' glyph colours (2026-12-12, with every Font Colors row changed: none moved): 2 (128,
        /// 219+, 7), 3 (129, 128, 203+), 4 (129, 129, 196+), 5 (216+, 63, 189+), 6 (32, 214+, 182+), 7 white, 8 (208+, 128,
        /// 65); AkadenTK's real lines agree for 2, 4 and 5 (#814).
        /// </summary>
        private static readonly Dictionary<byte, UiColor> Highlights = new()
        {
            [0x02] = new UiColor(0x40, 0x80, 0x04, 0x80),
            [0x03] = new UiColor(0x40, 0x40, 0x80, 0x80),
            [0x04] = new UiColor(0x40, 0x40, 0x80, 0x80),
            [0x05] = new UiColor(0x80, 0x20, 0x80, 0x80),
            [0x06] = new UiColor(0x10, 0x80, 0x80, 0x80),
            [0x07] = new UiColor(0x80, 0x80, 0x80, 0x80),
            [0x08] = new UiColor(0x80, 0x40, 0x20, 0x80),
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

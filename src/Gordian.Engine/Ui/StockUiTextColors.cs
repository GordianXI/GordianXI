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
        /// The Font Colors row a <c>1F c</c> code draws with, or null. The code's argument is a chat mode (the mode numbers
        /// Windower's <c>add_to_chat</c> takes), and a mode with a Font Colors row is drawn in that row's colour as the player
        /// has set it: 0x79 (121) "Basic system messages" is the code of "Gemini attains level 14!" (file 7027 message 9),
        /// drawn pale yellow in the maintainer's retail capture beside the white chat lines (<c>581-retail-level-up-log.png</c>).
        /// PROVISIONAL: the mode-to-row pairs are the labels of the <c>colortest.lua</c> script in the maintainer's Windower
        /// <c>scripts</c> folder, which prints a line in each mode; checking them against a retail screenshot of that script is
        /// still to do (#633).
        /// </summary>
        public static StockUiFontColorId? FontColorForCode(byte code) => code switch
        {
            1 => StockUiFontColorId.Say,
            2 => StockUiFontColorId.Shout,
            4 => StockUiFontColorId.Tell,
            5 => StockUiFontColorId.Party,
            6 => StockUiFontColorId.Linkshell,
            7 => StockUiFontColorId.Emote,
            8 => StockUiFontColorId.CallForHelp,
            17 => StockUiFontColorId.Message,
            20 => StockUiFontColorId.OthersDamage,
            21 => StockUiFontColorId.OthersMiss,
            22 => StockUiFontColorId.OthersRecover,
            28 => StockUiFontColorId.SelfDamage,
            29 => StockUiFontColorId.SelfMiss,
            30 => StockUiFontColorId.SelfRecover,
            50 => StockUiFontColorId.StandardBattle,
            56 => StockUiFontColorId.SelfBeneficial,
            57 => StockUiFontColorId.SelfDetrimental,
            59 => StockUiFontColorId.SelfNoEffect,
            60 => StockUiFontColorId.OthersBeneficial,
            61 => StockUiFontColorId.OthersDetrimental,
            63 => StockUiFontColorId.OthersNoEffect,
            121 => StockUiFontColorId.BasicSystem,
            142 => StockUiFontColorId.Npc,
            _ => null,
        };

        /// <summary>
        /// The fixed colour of a <c>1F c</c> code whose chat mode has no Font Colors row, or null when not known yet (the
        /// line's colour is drawn): the codes the tables use most (0x8D, 0x7B, 0xA1, 0x0F, 0x8A, 0x92) are such modes, and
        /// their colours wait for the retail capture of every mode (#633).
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
        /// water." draws the item's name green, peak (160, 255, 40), after a white "Obtained:"; "Obtained key item: Blue
        /// acidity tester." draws the key item's name lavender blue, peak (164, 158, 255). Spell and ability names, entity
        /// names and numbers keep their line's colour ("Gemini casts Cure.", "Gemini uses Divine Seal.", "Gemini gains 3500
        /// limit points." are one colour each), so they have no entry.
        /// </summary>
        private static readonly Dictionary<ChatLogRunCategory, UiColor> Categories = new()
        {
            [ChatLogRunCategory.Item] = new UiColor(0x50, 0x80, 0x14, 0x80),
            [ChatLogRunCategory.KeyItem] = new UiColor(0x52, 0x4F, 0x80, 0x80),
        };
    }
}

// src/Gordian.Engine/Ui/StockUiConfigPages.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Network.Packets;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// One value of an option row: the DAT button that shows it and the setting value it stands for. A greyed choice is
    /// drawn grey and cannot be chosen (Software Keyboard's Compact, greyed on retail's PC client, #1146).
    /// </summary>
    public readonly record struct StockUiConfigChoice(int ButtonId, int Value, string Name, bool Greyed = false);

    /// <summary>A row of a config page: a setting and how the page's buttons present it.</summary>
    public abstract class StockUiConfigRow
    {
        protected StockUiConfigRow(string label, StockUiSettingKey key)
        {
            Label = label;
            Key = key;
        }

        /// <summary>The row's caption as the page art shows it.</summary>
        public string Label { get; }
        public StockUiSettingKey Key { get; }
        public StockUiSettingDefinition Definition => StockUiSettings.Definitions[Key];
    }

    /// <summary>A multiple-choice row: one button per value, the value in effect underlined with retail's red bar.</summary>
    public sealed class StockUiOptionRow : StockUiConfigRow
    {
        public StockUiOptionRow(string label, StockUiSettingKey key, params StockUiConfigChoice[] choices) : base(label, key)
        {
            Choices = choices;
        }

        public IReadOnlyList<StockUiConfigChoice> Choices { get; }

        public bool TryGetChoice(int buttonId, out StockUiConfigChoice choice)
        {
            foreach (var c in Choices)
            {
                if (c.ButtonId == buttonId) { choice = c; return true; }
            }
            choice = default;
            return false;
        }

        /// <summary>The button showing the given value, or 0.</summary>
        public int ButtonFor(int value)
        {
            foreach (var c in Choices) if (c.Value == value) return c.ButtonId;
            return 0;
        }
    }

    /// <summary>
    /// A slider row ("Min ... Max"): the DAT button is an invisible 192 x 16 hit region over the bar authored in
    /// the frame art; left/right move the value by the setting's step and the client fills the bar to the value.
    /// </summary>
    public sealed class StockUiSliderRow : StockUiConfigRow
    {
        public StockUiSliderRow(string label, StockUiSettingKey key, int buttonId) : base(label, key)
        {
            ButtonId = buttonId;
        }

        public int ButtonId { get; }

        /// <summary>True when the row shows its value as a number beside the label (the log windows' line counts).</summary>
        public bool ShowValue { get; init; }

        /// <summary>
        /// Text under the bar's right end, whatever the value: Background Aspect Ratio's "(16:9)" (retail client on local
        /// LSB, 2026-12-12, #1146). PROVISIONAL: the bar did not move there, so what the text reads at other values is not known.
        /// </summary>
        public string? Caption { get; init; }

        /// <summary>The bar's fill fraction for a value (0 at Min, 1 at Max).</summary>
        public float Fraction(int value)
        {
            var d = Definition;
            return d.Max <= d.Min ? 0f : (float)(Math.Clamp(value, d.Min, d.Max) - d.Min) / (d.Max - d.Min);
        }
    }

    /// <summary>One row of the Log page's lists: its text and the message type it routes.</summary>
    public readonly record struct StockUiLogRow(string Label, ChatLogType Type, int TextIndex = -1);

    /// <summary>A config page: the DAT menu that draws it and its rows.</summary>
    public sealed class StockUiConfigPage
    {
        public StockUiConfigPage(string menu, string title, params StockUiConfigRow[] rows)
        {
            Menu = menu;
            Title = title;
            Rows = rows;
        }

        public string Menu { get; }
        public string Title { get; }
        public IReadOnlyList<StockUiConfigRow> Rows { get; }

        /// <summary>
        /// Where a slider's track lies inside its button (layout px from the button's left edge, its width, and the
        /// fill's top and height): the whole 192 x 16 button on the settings pages (null), the 64 x 8 gauge strip
        /// drawn from x 13 in each 82-wide bar of the colour editor (its label image: the letter, the strip, knobs).
        /// </summary>
        public (float Left, float Width, float FillTop, float FillHeight)? SliderTrack { get; init; }

        /// <summary>The option row (and choice) a button belongs to.</summary>
        public bool TryGetOption(int buttonId, out StockUiOptionRow row, out StockUiConfigChoice choice)
        {
            foreach (var r in Rows)
            {
                if (r is StockUiOptionRow option && option.TryGetChoice(buttonId, out choice)) { row = option; return true; }
            }
            row = null!;
            choice = default;
            return false;
        }

        /// <summary>The slider row a button is.</summary>
        public bool TryGetSlider(int buttonId, out StockUiSliderRow row)
        {
            foreach (var r in Rows)
            {
                if (r is StockUiSliderRow slider && slider.ButtonId == buttonId) { row = slider; return true; }
            }
            row = null!;
            return false;
        }
    }

    /// <summary>
    /// The states a Chat Filters row cycles through on Confirm (retail on local LSB, 2026-12-09, #24:
    /// <c>24-chat-filters-*.png</c> in Retail Captures).
    /// </summary>
    public enum StockUiChatFilterCycle : byte
    {
        /// <summary>OFF, ON (Yell and every battle and system row).</summary>
        OnOff,
        /// <summary>OFF, ON, Hold (Say, Shout, Emotes, Assist J; Assist E taken to be the same).</summary>
        OnHoldOff,
        /// <summary>OFF, Hold: no ON (Party, Linkshell, Linkshell 2, Unity, which the server has no filter bit for).</summary>
        HoldOff,
        /// <summary>OFF and Hold, each with or without the music note: OFF + note, Hold + note, OFF, Hold (Tell).</summary>
        HoldAndNote,
    }

    /// <summary>What a Chat Filters row's ball shows.</summary>
    public enum StockUiChatFilterState : byte
    {
        Off,
        /// <summary>The message kind is filtered (hidden): a bit of the server's filter words.</summary>
        On,
        /// <summary>
        /// Retail's green "Hold" ball (<c>framesus</c> #83): "Will hold the message, so as to not scroll by" (retail's
        /// description, from the maintainer, 2026-12-12). It changes nothing that could be found in retail: with Say on Hold, your own say
        /// printed, was pushed out by later lines and shrank away with the log like any other line (local LSB, 2026-12-12,
        /// <c>24-chat-filters-say-on-hold.txt</c>). Other players' lines on Hold printed exactly as with OFF: the same
        /// window, gone after the same ~30 s (local LSB, 2026-12-13, <c>24-say-hold-others-lines.txt</c>). GordianXI stores
        /// it and changes nothing for it. A busy log and a scrolled-back one make no difference either (Tell on Hold, 2026-12-15,
        /// <c>24-tell-hold.txt</c>).
        /// </summary>
        Hold,
    }

    /// <summary>
    /// One entry of the Chat Filters list: which filter word (1 or 2 = the server's words sent in C2S 0x0DB; 0 = none, for
    /// the channels the server has no bit for) and which bit it toggles, the states Confirm cycles it through, and its bit
    /// in the client-only mask (<see cref="StockUiSettingKey.ClientChatFilters"/>) that holds its Hold state. A set server
    /// bit means the filter is ON (the message kind is hidden).
    /// </summary>
    public readonly record struct StockUiChatFilterEntry(string Label, int Word, uint Bit,
        StockUiChatFilterCycle Cycle = StockUiChatFilterCycle.OnOff, uint HoldBit = 0)
    {
        /// <summary>A bit of one of the server's two filter words.</summary>
        public bool IsServerBit => Word is 1 or 2;

        /// <summary>A "System Lv. N" row: <see cref="Bit"/> is the level (1-3) of the server's 2-bit SysMesFilterLevel.</summary>
        public bool IsSystemLevel => Word == StockUiConfigPages.SystemLevelWord;

        public bool IsFiltered(uint filter1, uint filter2, int systemLevel) => Word switch
        {
            1 => (filter1 & Bit) != 0,
            2 => (filter2 & Bit) != 0,
            StockUiConfigPages.SystemLevelWord => systemLevel >= Bit,
            _ => false,
        };

        /// <summary>The row's state: ON when filtered, else Hold when its hold bit is set, else OFF.</summary>
        public StockUiChatFilterState StateOf(uint filter1, uint filter2, uint clientMask, int systemLevel) =>
            IsFiltered(filter1, filter2, systemLevel) ? StockUiChatFilterState.On
            : HoldBit != 0 && (clientMask & HoldBit) != 0 ? StockUiChatFilterState.Hold
            : StockUiChatFilterState.Off;

        /// <summary>Whether the row shows the music note (Tell's, while the tell sound is on).</summary>
        public bool ShowsNote(uint clientMask) =>
            Cycle == StockUiChatFilterCycle.HoldAndNote && (clientMask & StockUiConfigPages.ClientChatTellSoundOff) == 0;
    }

    /// <summary>
    /// The stock config menu's pages: which DAT menu draws each page and what its buttons mean. The DAT only carries
    /// the label sprites and navigation links; the meaning of every button was read from the page art (composited
    /// from ROM/119/51 with <c>GORDIAN_UI_DUMP_MENUS</c>, 2026-09-26). Option values: ON = 1 / OFF = 0, otherwise the
    /// index of the choice in its authored order; sliders hold the setting's value directly.
    /// </summary>
    public static class StockUiConfigPages
    {
        public const string GameplayPage = "conf2win";
        public const string ChatFiltersPage = "cfilter";
        public const string WindowSettingsPage = "conf5win";
        public const string Window1SettingsPage = "conf5w1";
        public const string Window2SettingsPage = "conf5w2";
        public const string MiscPage = "conf3win";
        public const string Misc2Page = "conf6win";
        public const string Misc3Page = "conf12wi";
        public const string Misc4Page = "conf13wi";
        public const string MouseCameraPage = "conf7";
        public const string GlobalPage = "conf4";

        /// <summary>Rows per page of the Chat Filters list (its 14 invisible row buttons).</summary>
        public const int ChatFilterRowsPerPage = 14;

        /// <summary>
        /// The Font Colors page: <c>conftxtc</c> (top right, the config list's corner: Chat, For Self, For Others,
        /// System, Default; help 234-238), its lists <c>textcol1</c> (16,106, 366 x 206: eleven invisible 356 x 16
        /// rows at an 18 px pitch, their links wrapping 11 to 1; help 488 "Select a text category.") and the R/G/B
        /// editor <c>textcol3</c> (16,48, 366 x 56, right above the list: three 82-wide bars at x 210 with R, G, B
        /// baked into the frame, then OK (button 4, help 490) and Cancel (5, help 491); help 489 "Set RGB color
        /// values."). Menu names and help text from the English menu DAT (ROM/119/51) and ROM/165/75.
        /// </summary>
        public const string FontColorCategoryMenu = "conftxtc";
        public const string FontColorListMenu = "textcol1";

        /// <summary>The box above the list (16,48, 366 x 56, no buttons): the selected row's sample in its colour; the editor takes its place.</summary>
        public const string FontColorSampleBox = "textcol2";
        public const string FontColorEditPage = "textcol3";
        public const int FontColorListRows = 11;
        public const int FontColorOkButton = 4, FontColorCancelButton = 5, FontColorDefaultButton = 5;

        /// <summary>
        /// The Log page (help 900 "Designate which messages appear in which window. Only active when multiple log
        /// windows are displayed."): <c>conf11m</c> (top right: Window 1, Window 2, Default; help 905 / 906), then
        /// <c>conf11l</c> (the same corner: Chat, For Self, For Others, System; help 901-904), then <c>conf11s</c>
        /// (16,48, 366 x 248: fourteen invisible 256 x 16 rows at x 34 like the Chat Filters list; help 907 "Select
        /// items to be displayed in the log."), whose rows are ON when the chosen window shows that message type.
        /// The order of the three windows is our reading of their help text and of cnf.dat (each type sits in exactly
        /// one window, so "ON in Window 1" is "OFF in Window 2"); to confirm in retail.
        /// </summary>
        public const string LogWindowMenu = "conf11m";
        public const string LogCategoryMenu = "conf11l";
        public const string LogListMenu = "conf11s";
        public const int LogListRows = 14;
        public const int LogDefaultButton = 3;

        /// <summary>The Effects page (<c>fxfilter</c>, help 599 "Remove onscreen battle effects to improve frame rate."): fourteen rows like the Chat Filters list.</summary>
        public const string EffectsPage = "fxfilter";
        public const int EffectRows = 14;

        /// <summary>
        /// The gamepad key-assignment list (#21) uses the Log list's frame (<c>conf11s</c>: 16,48, 366 x 248, fourteen
        /// invisible 256 x 16 rows, no title baked into the art). Retail has no in-game window for it: its Gamepad entry
        /// boots the external Gamepad Config program (help 1092). The keyboard's own assignment windows, <c>k1assign</c>
        /// ("Key Assignment (Movement/Camera/Cursor, etc.)", help 277) and <c>k2assign</c> ("Key Assignment (Shortcut
        /// Commands)", help 278), belong to Misc. 2's Key Assignment row and bake their titles in.
        /// </summary>
        public const string GamepadAssignMenu = LogListMenu;
        public const int GamepadAssignRows = 14;

        /// <summary>Which client-drawn list a DAT menu is.</summary>
        public static StockUiListKind ListKindOf(string menuName)
        {
            if (menuName.Equals(ChatFiltersPage, StringComparison.OrdinalIgnoreCase)) return StockUiListKind.ChatFilters;
            if (menuName.Equals(FontColorListMenu, StringComparison.OrdinalIgnoreCase)) return StockUiListKind.FontColors;
            if (menuName.Equals(LogListMenu, StringComparison.OrdinalIgnoreCase)) return StockUiListKind.LogRouting;
            if (menuName.Equals(EffectsPage, StringComparison.OrdinalIgnoreCase)) return StockUiListKind.Effects;
            return StockUiListKind.None;
        }

        /// <summary>How many rows a list page shows at once (its DAT row buttons).</summary>
        public static int VisibleRowsOf(StockUiListKind kind) => kind switch
        {
            StockUiListKind.ChatFilters => ChatFilterRowsPerPage,
            StockUiListKind.FontColors => FontColorListRows,
            StockUiListKind.LogRouting => LogListRows,
            StockUiListKind.Effects => EffectRows,
            StockUiListKind.GamepadAssign => GamepadAssignRows,
            StockUiListKind.KeyAssign => StockUiMenuController.KeyAssignRows,
            StockUiListKind.MapAreas => StockUiMap.ListRows,
            _ => 0,
        };

        /// <summary>
        /// The Log page's rows per category: the Font Colors page's rows (<see cref="StockUiFontColors"/>), which list
        /// the same message types (config row table 36-62, 196) in retail's order (the Font Colors screenshots,
        /// 2026-10-04; the Log page's order checked on the retail client, 2026-12-12). The System list's first row
        /// reads "Battle Messages" there (<see cref="LogBattleMessagesTextIndex"/>), not Font Colors' "Standard battle messages".
        /// </summary>
        public static IReadOnlyList<StockUiLogRow> LogRows(StockUiFontColorCategory category)
        {
            var rows = new List<StockUiLogRow>();
            foreach (var e in StockUiFontColors.InCategory(category))
            {
                rows.Add(e.Id == StockUiFontColorId.StandardBattle
                    ? new StockUiLogRow("Battle Messages", ChatLogType.StandardBattle, LogBattleMessagesTextIndex)
                    : new StockUiLogRow(e.Label, LogTypeOf(e.Id), e.LabelIndex));
            }
            return rows;
        }

        /// <summary>The config row table's "Battle Messages" (ROM/165/74 202), the Log page's System row (retail client, 2026-12-12, #1145).</summary>
        public const int LogBattleMessagesTextIndex = 202;

        /// <summary>The Log page message type a Font Colors row stands for.</summary>
        public static ChatLogType LogTypeOf(StockUiFontColorId id) => id switch
        {
            StockUiFontColorId.Say => ChatLogType.Say,
            StockUiFontColorId.Shout => ChatLogType.Shout,
            StockUiFontColorId.Yell => ChatLogType.Yell,
            StockUiFontColorId.Tell => ChatLogType.Tell,
            StockUiFontColorId.Party => ChatLogType.Party,
            StockUiFontColorId.Linkshell => ChatLogType.Linkshell,
            StockUiFontColorId.Linkshell2 => ChatLogType.Linkshell2,
            StockUiFontColorId.AssistJ => ChatLogType.AssistJ,
            StockUiFontColorId.AssistE => ChatLogType.AssistE,
            StockUiFontColorId.Unity => ChatLogType.Unity,
            StockUiFontColorId.Emote => ChatLogType.Emote,
            StockUiFontColorId.Message => ChatLogType.Message,
            StockUiFontColorId.Npc => ChatLogType.NpcConversation,
            StockUiFontColorId.SelfRecover => ChatLogType.SelfRecover,
            StockUiFontColorId.SelfDamage => ChatLogType.SelfLose,
            StockUiFontColorId.SelfBeneficial => ChatLogType.SelfBeneficial,
            StockUiFontColorId.SelfDetrimental => ChatLogType.SelfDetrimental,
            StockUiFontColorId.SelfNoEffect => ChatLogType.SelfResist,
            StockUiFontColorId.SelfMiss => ChatLogType.SelfEvade,
            StockUiFontColorId.OthersRecover => ChatLogType.OthersRecover,
            StockUiFontColorId.OthersDamage => ChatLogType.OthersLose,
            StockUiFontColorId.OthersBeneficial => ChatLogType.OthersBeneficial,
            StockUiFontColorId.OthersDetrimental => ChatLogType.OthersDetrimental,
            StockUiFontColorId.OthersNoEffect => ChatLogType.OthersResist,
            StockUiFontColorId.OthersMiss => ChatLogType.OthersEvade,
            StockUiFontColorId.StandardBattle => ChatLogType.StandardBattle,
            StockUiFontColorId.CallForHelp => ChatLogType.CallsForHelp,
            _ => ChatLogType.BasicSystem,
        };

        /// <summary>The config row table index of the Effects page's first row.</summary>
        public const int EffectFiltersTextIndex = 153;

        /// <summary>
        /// The Effects page's rows, worded as the config row table (ROM/165/74 153-170); a row's index is its bit in
        /// <see cref="StockUiSettingKey.EffectFilters"/>. The arrow is CP932 0x81A8, drawn with the log font's own glyph
        /// as retail draws it (#1145).
        /// </summary>
        public static IReadOnlyList<string> EffectFilters { get; } = new[]
        {
            "All effects during battle",
            "You → you", "You → monster", "You → party", "You → non-party PC",
            "Monster → you", "Monster → monster", "Monster → party", "Monster → non-party PC",
            "Party → you", "Party → monster", "Party → party", "Party → non-party PC",
            "Non-party PC → you", "Non-party PC → monster", "Non-party PC → party", "Non-party PC → non-party PC",
            "Screen shaking",
        };

        private static StockUiConfigChoice On(int button) => new(button, 1, "ON");
        private static StockUiConfigChoice Off(int button) => new(button, 0, "OFF");

        private static readonly Dictionary<string, StockUiConfigPage> Pages = new(StringComparer.OrdinalIgnoreCase);

        static StockUiConfigPages()
        {
            void Add(StockUiConfigPage page) => Pages[page.Menu] = page;

            Add(new StockUiConfigPage(GameplayPage, "Game Settings",
                new StockUiOptionRow("Controls: Auto-target during battle", StockUiSettingKey.AutoTarget, On(1), Off(2)),
                new StockUiSliderRow("Sound Effects Volume", StockUiSettingKey.SoundEffectsVolume, 3),
                new StockUiSliderRow("Music Volume", StockUiSettingKey.MusicVolume, 4),
                new StockUiSliderRow("Gamma Adjustment R", StockUiSettingKey.GammaRed, 5),
                new StockUiSliderRow("Gamma Adjustment G", StockUiSettingKey.GammaGreen, 6),
                new StockUiSliderRow("Gamma Adjustment B", StockUiSettingKey.GammaBlue, 7),
                new StockUiOptionRow("Inventory Sort", StockUiSettingKey.InventorySort, On(8), Off(9)),
                new StockUiOptionRow("Inventory Type", StockUiSettingKey.InventoryType, new(10, 1, "Type 1"), new(11, 2, "Type 2"))));

            Add(new StockUiConfigPage(WindowSettingsPage, "Window Settings (Shared)",
                new StockUiOptionRow("Log Window Multi-window", StockUiSettingKey.LogMultiWindow, new(1, 1, "Vertical"), new(2, 2, "Horizontal"), Off(3)),
                new StockUiOptionRow("Timestamp", StockUiSettingKey.LogTimestamp, new(4, 1, "00:00"), new(5, 2, "00:00:00"), Off(6)),
                new StockUiOptionRow("Window Type", StockUiSettingKey.WindowType,
                    new(7, 1, "1"), new(8, 2, "2"), new(9, 3, "3"), new(10, 4, "4"), new(11, 5, "5"), new(12, 6, "6"), new(13, 7, "7"), new(14, 8, "8")),
                new StockUiOptionRow("Window Effect", StockUiSettingKey.WindowEffect, On(15), Off(16))));

            Add(new StockUiConfigPage(Window1SettingsPage, "Window Settings (Window 1)",
                new StockUiOptionRow("Reactive window sizing", StockUiSettingKey.Window1ReactiveSizing, On(1), Off(2)),
                new StockUiSliderRow("Maximum lines displayed", StockUiSettingKey.Window1MaxLines, 3) { ShowValue = true },
                new StockUiSliderRow("Minimum lines displayed", StockUiSettingKey.Window1MinLines, 4) { ShowValue = true },
                new StockUiSliderRow("Window Width", StockUiSettingKey.Window1Width, 5),
                new StockUiSliderRow("Resize Time", StockUiSettingKey.Window1ResizeTime, 6)));

            Add(new StockUiConfigPage(Window2SettingsPage, "Window Settings (Window 2)",
                new StockUiOptionRow("Reactive window sizing", StockUiSettingKey.Window2ReactiveSizing, On(1), Off(2)),
                new StockUiSliderRow("Maximum lines displayed", StockUiSettingKey.Window2MaxLines, 3) { ShowValue = true },
                new StockUiSliderRow("Minimum lines displayed", StockUiSettingKey.Window2MinLines, 4) { ShowValue = true },
                new StockUiSliderRow("Window Width", StockUiSettingKey.Window2Width, 5),
                new StockUiSliderRow("Resize Time", StockUiSettingKey.Window2ResizeTime, 6)));

            Add(new StockUiConfigPage(MiscPage, "Misc.",
                new StockUiOptionRow("On-screen damage display", StockUiSettingKey.DamageDisplay, new(1, 0, "Log"), new(2, 1, "Both"), new(5, 2, "Screen")),
                new StockUiOptionRow("Character Information", StockUiSettingKey.CharacterInfoHidden, new(3, 0, "Show"), new(4, 1, "Hide")),
                new StockUiOptionRow("Shadows", StockUiSettingKey.Shadows, new(6, 0, "High"), new(7, 1, "Normal"), new(8, 2, "Off")),
                new StockUiOptionRow("Weather Effects", StockUiSettingKey.WeatherEffects, On(9), Off(10)),
                new StockUiSliderRow("Character Models Displayed", StockUiSettingKey.CharacterModelsDisplayed, 11),
                new StockUiOptionRow("Icon Type", StockUiSettingKey.IconType, new(12, 1, "1"), new(13, 2, "2")),
                new StockUiOptionRow("PC Armor Display", StockUiSettingKey.PcArmorDisplay, new(14, 0, "Normal"), new(15, 1, "Static"))));

            Add(new StockUiConfigPage(Misc2Page, "Misc. 2",
                new StockUiSliderRow("Clipping Plane", StockUiSettingKey.ClippingPlane, 1),
                new StockUiOptionRow("Footstep Effects", StockUiSettingKey.FootstepEffects, On(2), Off(3)),
                new StockUiSliderRow("Animation Frame Rate", StockUiSettingKey.AnimationFrameRate, 4),
                new StockUiOptionRow("Keyboard Size", StockUiSettingKey.KeyboardSize, new(5, 0, "Full"), new(6, 1, "Compact 1"), new(11, 2, "Compact 2")),
                new StockUiSliderRow("Background Aspect Ratio", StockUiSettingKey.BackgroundAspectRatio, 7) { Caption = "(16:9)" },
                // Key Assignment's Movement / Commands / Default (8, 9, 10) open the keyboard windows and reset the keys
                // (StockUiMenuController.Keyboard, #337): buttons, not a choice.
                new StockUiOptionRow("Macro Palette Size", StockUiSettingKey.MacroPaletteSize, new(12, 0, "Full"), new(13, 1, "Compact")),
                new StockUiOptionRow("Macro Palette Position", StockUiSettingKey.MacroPalettePosition, new(14, 0, "Dynamic"), new(15, 1, "Static"))));

            Add(new StockUiConfigPage(Misc3Page, "Misc. 3",
                new StockUiOptionRow("Weapon Effect", StockUiSettingKey.WeaponEffect, On(1), Off(2)),
                new StockUiOptionRow("Style Lock", StockUiSettingKey.StyleLock, new(3, 0, "Normal"), new(4, 1, "Static")),
                new StockUiOptionRow("Area Display", StockUiSettingKey.AreaDisplay, On(5), Off(6)),
                new StockUiOptionRow("Target Expressions", StockUiSettingKey.TargetExpressions, On(7), Off(8)),
                new StockUiOptionRow("Status Icons: Party Icon Display", StockUiSettingKey.PartyIconDisplay, On(9), Off(10)),
                new StockUiOptionRow("Status Icons: Timer Display", StockUiSettingKey.TimerDisplay, On(11), Off(12)),
                new StockUiOptionRow("Furniture Camera Collision", StockUiSettingKey.FurnitureCameraCollision, On(13), Off(14))));

            Add(new StockUiConfigPage(Misc4Page, "Misc. 4",
                new StockUiOptionRow("Software Keyboard", StockUiSettingKey.SoftwareKeyboard, new(1, 0, "Off"), new(2, 1, "Full"), new(3, 2, "Compact", Greyed: true)),
                new StockUiOptionRow("Term Filter", StockUiSettingKey.TermFilter, new(4, 0, "On"), new(5, 1, "Display Name Only"), new(6, 2, "Off"))));

            Add(new StockUiConfigPage(MouseCameraPage, "Mouse/Camera",
                new StockUiOptionRow("Mouse Control", StockUiSettingKey.MouseControlType, new(1, 1, "Type 1"), new(2, 2, "Type 2")),
                new StockUiOptionRow("Screen Edge Panning", StockUiSettingKey.ScreenEdgePanning, On(3), Off(4)),
                new StockUiOptionRow("Camera View", StockUiSettingKey.CameraView, new(5, 0, "Normal"), new(6, 1, "Chase Cam")),
                new StockUiOptionRow("Third-Person Camera Y Axis", StockUiSettingKey.ThirdPersonInvertY, new(7, 0, "Normal"), new(8, 1, "Inverted")),
                new StockUiOptionRow("Third-Person Camera X Axis", StockUiSettingKey.ThirdPersonInvertX, new(9, 0, "Normal"), new(10, 1, "Inverted")),
                new StockUiOptionRow("First-Person Camera Y Axis", StockUiSettingKey.FirstPersonInvertY, new(11, 0, "Normal"), new(12, 1, "Inverted")),
                new StockUiOptionRow("First-Person Camera X Axis", StockUiSettingKey.FirstPersonInvertX, new(13, 0, "Normal"), new(14, 1, "Inverted"))));

            // The colour editor: three bars over the colour being set (transient values, 0-255 in the 0x80 half scale).
            Add(new StockUiConfigPage(FontColorEditPage, "Font Colors",
                new StockUiSliderRow("R", StockUiSettingKey.FontColorEditRed, 1),
                new StockUiSliderRow("G", StockUiSettingKey.FontColorEditGreen, 2),
                new StockUiSliderRow("B", StockUiSettingKey.FontColorEditBlue, 3))
            {
                // Each bar's label ("frames" #37-#39): the letter at -1, the gauge strip at (13, 0) 64 x 8, knobs at 9 and 77.
                SliderTrack = (13, 64, 1, 6),
            });

            Add(new StockUiConfigPage(GlobalPage, "Global",
                new StockUiOptionRow("Chat Language Filter", StockUiSettingKey.ChatLanguageFilter, On(1), Off(2)),
                new StockUiOptionRow("Idle time (min.) until auto-disconnect", StockUiSettingKey.AutoDisconnectMinutes,
                    new(3, 10, "10"), new(4, 20, "20"), new(5, 30, "30"), new(6, 40, "40"), new(7, 50, "50"), new(8, 60, "60"), new(9, 0, "OFF"))));
        }

        public static IReadOnlyCollection<StockUiConfigPage> All => Pages.Values;

        public static bool TryGet(string menuName, out StockUiConfigPage page) => Pages.TryGetValue(menuName, out page!);

        /// <summary>
        /// The Chat Filters list in retail's order and wording, read from captures of all four screens (2026-09-26):
        /// one continuous list of 55 entries that scrolls 14 visible rows at a time. The row text is client-drawn
        /// (the DAT rows are invisible hit regions). Tell, Party, Linkshell, Linkshell 2 and Unity have no server
        /// bit (LandSandBoat's filter words carry none) and retail never filters them: they cycle OFF / Hold (Tell with
        /// its music note too); Say, Shout, Emotes and Assist J / E add Hold after ON (#24, 2026-12-09); the three
        /// "System Lv." rows stack on the flag word's 2-bit SysMesFilterLevel (word 3, bit = level). Server bits
        /// referenced from LandSandBoat (<c>filters1_t</c> / <c>filters2_t</c>, <c>src/common/mmo.h</c>).
        /// </summary>
        public static IReadOnlyList<StockUiChatFilterEntry> ChatFilters { get; } = new[]
        {
            new StockUiChatFilterEntry("Say", 1, (uint)ChatFilter1.Say, StockUiChatFilterCycle.OnHoldOff, ClientChatHoldSay),
            new StockUiChatFilterEntry("Tell", 0, 0, StockUiChatFilterCycle.HoldAndNote, ClientChatHoldTell),
            new StockUiChatFilterEntry("Party", 0, 0, StockUiChatFilterCycle.HoldOff, ClientChatHoldParty),
            new StockUiChatFilterEntry("Linkshell", 0, 0, StockUiChatFilterCycle.HoldOff, ClientChatHoldLinkshell),
            new StockUiChatFilterEntry("Linkshell 2", 0, 0, StockUiChatFilterCycle.HoldOff, ClientChatHoldLinkshell2),
            new StockUiChatFilterEntry("Assist J", 2, (uint)ChatFilter2.AssistJ, StockUiChatFilterCycle.OnHoldOff, ClientChatHoldAssistJ),
            new StockUiChatFilterEntry("Assist E", 2, (uint)ChatFilter2.AssistE, StockUiChatFilterCycle.OnHoldOff, ClientChatHoldAssistE),
            new StockUiChatFilterEntry("Unity", 0, 0, StockUiChatFilterCycle.HoldOff, ClientChatHoldUnity),
            new StockUiChatFilterEntry("Emotes", 1, (uint)ChatFilter1.Emotes, StockUiChatFilterCycle.OnHoldOff, ClientChatHoldEmotes),
            new StockUiChatFilterEntry("Shout", 1, (uint)ChatFilter1.Shout, StockUiChatFilterCycle.OnHoldOff, ClientChatHoldShout),
            new StockUiChatFilterEntry("Yell", 2, (uint)ChatFilter2.Yell),
            new StockUiChatFilterEntry("Special actions started on/by you", 1, (uint)ChatFilter1.SpecialActionsStartedByYou),
            new StockUiChatFilterEntry("Special action effects on/by you", 1, (uint)ChatFilter1.SpecialActionEffectsByYou),
            new StockUiChatFilterEntry("Attacks by you", 1, (uint)ChatFilter1.AttacksByYou),
            new StockUiChatFilterEntry("Missed attacks by you", 1, (uint)ChatFilter1.MissedAttacksByYou),
            new StockUiChatFilterEntry("Attacks you evade", 1, (uint)ChatFilter1.AttacksYouEvade),
            new StockUiChatFilterEntry("Damage you take", 1, (uint)ChatFilter1.DamageYouTake),
            new StockUiChatFilterEntry("Special actions started on/by party", 1, (uint)ChatFilter1.SpecialActionsStartedByParty),
            new StockUiChatFilterEntry("Special action effects on/by party", 1, (uint)ChatFilter1.SpecialActionEffectsByParty),
            new StockUiChatFilterEntry("Attacks by party", 1, (uint)ChatFilter1.AttacksByParty),
            new StockUiChatFilterEntry("Missed attacks by party", 1, (uint)ChatFilter1.MissedAttacksByParty),
            new StockUiChatFilterEntry("Attacks evaded by party", 1, (uint)ChatFilter1.AttacksEvadedByParty),
            new StockUiChatFilterEntry("Damage taken by party", 1, (uint)ChatFilter1.DamageTakenByParty),
            new StockUiChatFilterEntry("Special actions started on/by allies", 1, (uint)ChatFilter1.SpecialActionsStartedByAllies),
            new StockUiChatFilterEntry("Special action effects on/by allies", 1, (uint)ChatFilter1.SpecialActionEffectsByAllies),
            new StockUiChatFilterEntry("Attacks by allies", 1, (uint)ChatFilter1.AttacksByAllies),
            new StockUiChatFilterEntry("Missed attacks by allies", 1, (uint)ChatFilter1.MissedAttacksByAllies),
            new StockUiChatFilterEntry("Attacks evaded by allies", 1, (uint)ChatFilter1.AttacksEvadedByAllies),
            new StockUiChatFilterEntry("Damage taken by allies", 1, (uint)ChatFilter1.DamageTakenByAllies),
            new StockUiChatFilterEntry("Special actions started on/by foes", 2, (uint)ChatFilter2.SpecialActionsStartedByFoes),
            new StockUiChatFilterEntry("Special action effects on/by foes", 2, (uint)ChatFilter2.SpecialActionEffectsByFoes),
            new StockUiChatFilterEntry("Attacks by foes", 2, (uint)ChatFilter2.AttacksByFoes),
            new StockUiChatFilterEntry("Missed attacks by foes", 2, (uint)ChatFilter2.MissedAttacksByFoes),
            new StockUiChatFilterEntry("Attacks evaded by foes", 2, (uint)ChatFilter2.AttacksEvadedByFoes),
            new StockUiChatFilterEntry("Damage taken by foes", 2, (uint)ChatFilter2.DamageTakenByFoes),
            new StockUiChatFilterEntry("Special actions started on/by others", 2, (uint)ChatFilter2.SpecialActionsStartedByOthers),
            new StockUiChatFilterEntry("Special action effects on/by others", 2, (uint)ChatFilter2.SpecialActionEffectsByOthers),
            new StockUiChatFilterEntry("Attacks by others", 1, (uint)ChatFilter1.AttacksByOthers),
            new StockUiChatFilterEntry("Missed attacks by others", 1, (uint)ChatFilter1.MissedAttacksByOthers),
            new StockUiChatFilterEntry("Attacks evaded by others", 2, (uint)ChatFilter2.AttacksEvadedByOthers),
            new StockUiChatFilterEntry("Damage taken by others", 2, (uint)ChatFilter2.DamageTakenByOthers),
            new StockUiChatFilterEntry("Special actions started on/by NPCs", 1, (uint)ChatFilter1.SpecialActionsStartedByNpcs),
            new StockUiChatFilterEntry("Special action effects on/by NPCs", 1, (uint)ChatFilter1.SpecialActionEffectsByNpcs),
            new StockUiChatFilterEntry("Attacks by NPCs", 1, (uint)ChatFilter1.AttacksByNpcs),
            new StockUiChatFilterEntry("Missed attacks by NPCs", 1, (uint)ChatFilter1.MissedAttacksByNpcs),
            new StockUiChatFilterEntry("Others' synthesis and fishing results", 1, (uint)ChatFilter1.OthersSynthesisAndFishingResults),
            new StockUiChatFilterEntry("Lot results", 1, (uint)ChatFilter1.LotResults),
            new StockUiChatFilterEntry("Campaign-Related Data", 2, (uint)ChatFilter2.CampaignRelatedData),
            new StockUiChatFilterEntry("Tell messages deemed spam", 2, (uint)ChatFilter2.TellMessagesDeemedSpam),
            new StockUiChatFilterEntry("Shout/Yell messages deemed spam", 2, (uint)ChatFilter2.ShoutYellMessagesDeemedSpam),
            new StockUiChatFilterEntry("Job-specific emote", 2, (uint)ChatFilter2.JobSpecificEmote),
            new StockUiChatFilterEntry("Messages from alter egos", 2, (uint)ChatFilter2.MessagesFromAlterEgos),
            new StockUiChatFilterEntry("System Lv. 1 (\"Check\" notices)", SystemLevelWord, 1),
            new StockUiChatFilterEntry("System Lv. 2 (Bazaar notices)", SystemLevelWord, 2),
            new StockUiChatFilterEntry("System Lv. 3 (Countdowns)", SystemLevelWord, 3),
        };

        /// <summary>The <see cref="StockUiChatFilterEntry.Word"/> of the "System Lv." rows.</summary>
        public const int SystemLevelWord = 3;

        /// <summary>
        /// Bits of the client-only chat filter mask (<see cref="StockUiSettingKey.ClientChatFilters"/>): each row's Hold
        /// state, and the Tell row's music note. Bits 0-4 are the ones the five server-less rows used when GordianXI took
        /// them for ON / OFF filters, so a saved mask now reads as Hold.
        /// </summary>
        public const uint ClientChatHoldTell = 1u << 0;
        public const uint ClientChatHoldParty = 1u << 1;
        public const uint ClientChatHoldLinkshell = 1u << 2;
        public const uint ClientChatHoldLinkshell2 = 1u << 3;
        public const uint ClientChatHoldUnity = 1u << 4;
        public const uint ClientChatHoldSay = 1u << 5;
        public const uint ClientChatHoldAssistJ = 1u << 6;
        public const uint ClientChatHoldAssistE = 1u << 7;
        public const uint ClientChatHoldEmotes = 1u << 8;
        public const uint ClientChatHoldShout = 1u << 9;

        /// <summary>
        /// Set when the Tell row's music note is off. Retail shows the note by default (<c>framesus</c> #136 OFF + note,
        /// #137 Hold + note); the note is the tell chime (retail's description, from the maintainer, 2026-12-12).
        /// </summary>
        public const uint ClientChatTellSoundOff = 1u << 16;

        /// <summary>
        /// Whether an incoming tell plays its chime under <paramref name="clientMask"/>: retail's music note ("Will give a
        /// chime when receiving a message, for example with /tell", the maintainer's description, 2026-12-12). Only the
        /// Tell row has a note (the 2026-12-09 captures of all 55 rows), so the tell is the only channel that chimes.
        /// </summary>
        public static bool PlaysTellSound(uint clientMask) => (clientMask & ClientChatTellSoundOff) == 0;

        /// <summary>
        /// Whether the server filter words hide another player's line on <paramref name="channel"/>: the row is ON
        /// ("On - Filter is on, as in filter is active", the maintainer's description of retail, 2026-12-12). LandSandBoat
        /// applies only "Others' synthesis and fishing results" itself (<c>CCharEntity::pushPacket</c>) and sends every
        /// chat line, so the client hides the rest. <b>Differs from the retail client</b>, which still printed another player's
        /// S2C 0x017 say, shout and emote lines with those rows ON (local LSB, 2026-12-15, #1195); it seems to
        /// leave them to its server. The emotes' own lines (S2C 0x05A) it hides with Emotes ON, your own too (2026-12-16). Your
        /// own chat always shows: retail printed Gemini's
        /// own say with Say ON (local LSB, 2026-12-12, <c>24-say-on-own-say-still-printed.png</c>). The battle
        /// rows are <see cref="StockUiBattleFilter"/>'s, the alter ego row is <see cref="StockUiChat"/>'s and System Lv.
        /// <see cref="SystemLevelHiding"/>. The lot and job emote rows hide nothing in the retail client (2026-12-16), so they
        /// hide nothing here; the campaign row (#1195) and the two spam rows (#1364) are not applied.
        /// </summary>
        public static bool HidesOthers(ChatLogChannel channel, uint filter1, uint filter2) => channel switch
        {
            ChatLogChannel.Say => (filter1 & (uint)ChatFilter1.Say) != 0,
            ChatLogChannel.Shout => (filter1 & (uint)ChatFilter1.Shout) != 0,
            ChatLogChannel.Emote => (filter1 & (uint)ChatFilter1.Emotes) != 0,
            ChatLogChannel.Yell => (filter2 & (uint)ChatFilter2.Yell) != 0,
            ChatLogChannel.AssistJ => (filter2 & (uint)ChatFilter2.AssistJ) != 0,
            ChatLogChannel.AssistE => (filter2 & (uint)ChatFilter2.AssistE) != 0,
            _ => false,
        };

        /// <summary>
        /// The lowest System Lv. row that hides a system message (S2C 0x009), 0 when none does. Retail client on local LSB:
        /// "... examines you." (89) goes from Lv. 1 up (2026-12-16) and the two bazaar visitor lines, which GordianXI does not
        /// print, from Lv. 2 up (2026-12-15). Lv. 3's countdowns have not been read, so no row hides them here (#1195).
        /// </summary>
        public static int SystemLevelHiding(ushort messageId) => messageId == StandardMessages.ExamineMessage ? 1 : 0;

        /// <summary>
        /// The state after Confirm on <paramref name="entry"/>, as the new server words and client mask. Retail's cycles
        /// (2026-12-09): OFF, ON (and Hold) for rows with a server bit; OFF, Hold for the others; Tell OFF + note, Hold +
        /// note, OFF, Hold.
        /// </summary>
        public static (uint Filter1, uint Filter2, uint ClientMask) NextState(StockUiChatFilterEntry entry, uint filter1, uint filter2, uint clientMask)
        {
            var state = entry.StateOf(filter1, filter2, clientMask, 0);
            void SetServer(bool on)
            {
                if (entry.Word == 1) filter1 = on ? filter1 | entry.Bit : filter1 & ~entry.Bit;
                else if (entry.Word == 2) filter2 = on ? filter2 | entry.Bit : filter2 & ~entry.Bit;
            }
            switch (entry.Cycle)
            {
                case StockUiChatFilterCycle.OnHoldOff:
                    if (state == StockUiChatFilterState.Off) SetServer(true);
                    else if (state == StockUiChatFilterState.On) { SetServer(false); clientMask |= entry.HoldBit; }
                    else clientMask &= ~entry.HoldBit;
                    break;
                case StockUiChatFilterCycle.HoldOff:
                    clientMask ^= entry.HoldBit;
                    break;
                case StockUiChatFilterCycle.HoldAndNote:
                    // Hold flips every press; the note flips after each Hold, so the four states come round in order.
                    if (state == StockUiChatFilterState.Hold) clientMask ^= ClientChatTellSoundOff;
                    clientMask ^= entry.HoldBit;
                    break;
                default:
                    SetServer(state != StockUiChatFilterState.On);
                    break;
            }
            return (filter1, filter2, clientMask);
        }

    }
}

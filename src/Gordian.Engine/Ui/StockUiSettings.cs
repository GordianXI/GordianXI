// src/Gordian.Engine/Ui/StockUiSettings.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;

namespace Gordian.Engine.Ui
{
    /// <summary>Where a config-menu setting lives.</summary>
    public enum StockUiSettingScope
    {
        /// <summary>Client-only; persisted per character in the settings file.</summary>
        Client,

        /// <summary>Held by the server (S2C 0x0B4) and changed with C2S 0x0DB / 0x0DC; mirrored here, not persisted.</summary>
        Server,

        /// <summary>Stored on the <see cref="StockUiLayout"/> (window skin, party status icons); routed there by the menu controller.</summary>
        Layout,

        /// <summary>A working value of an open page (the Font Colors R/G/B sliders while a colour is edited); never saved.</summary>
        Transient,
    }

    /// <summary>
    /// Every option of the stock config menu (its pages were read from the menu DAT's label sprites, 2026-09-26).
    /// Values are small integers: 0/1 for ON/OFF rows, an index for multi-choice rows, the slider position otherwise.
    /// </summary>
    public enum StockUiSettingKey
    {
        // Gameplay ("Game Settings", conf2win)
        AutoTarget,
        SoundEffectsVolume,
        MusicVolume,
        GammaRed,
        GammaGreen,
        GammaBlue,
        InventorySort,
        InventoryType,

        // Window Settings (Shared) (conf5win)
        LogMultiWindow,
        LogTimestamp,
        WindowType,
        WindowEffect,

        // Window Settings (Window 1 / Window 2) (conf5w1 / conf5w2)
        Window1ReactiveSizing,
        Window1MaxLines,
        Window1MinLines,
        Window1Width,
        Window1ResizeTime,
        Window2ReactiveSizing,
        Window2MaxLines,
        Window2MinLines,
        Window2Width,
        Window2ResizeTime,

        // Misc. (conf3win)
        DamageDisplay,
        CharacterInfoHidden,
        Shadows,
        WeatherEffects,
        CharacterModelsDisplayed,
        IconType,
        PcArmorDisplay,

        // Misc. 2 (conf6win)
        ClippingPlane,
        FootstepEffects,
        AnimationFrameRate,
        KeyboardSize,
        BackgroundAspectRatio,
        KeyAssignment,
        MacroPaletteSize,
        MacroPalettePosition,

        // Misc. 3 (conf12wi)
        WeaponEffect,
        StyleLock,
        AreaDisplay,
        TargetExpressions,
        PartyIconDisplay,
        TimerDisplay,
        FurnitureCameraCollision,

        // Misc. 4 (conf13wi)
        SoftwareKeyboard,
        TermFilter,

        // Mouse/Camera (conf7)
        MouseControlType,
        ScreenEdgePanning,
        CameraView,
        ThirdPersonInvertY,
        ThirdPersonInvertX,
        FirstPersonInvertY,
        FirstPersonInvertX,

        // Global (conf4)
        ChatLanguageFilter,
        AutoDisconnectMinutes,

        /// <summary>
        /// The Chat Filters' client-only states: each row's Hold and the Tell row's music note
        /// (<c>StockUiConfigPages.ClientChatHold*</c>, <c>ClientChatTellSoundOff</c>). Retail never filters the rows the
        /// server has no bit for (#24), so nothing here hides a line.
        /// </summary>
        ClientChatFilters,

        /// <summary>The server's 2-bit system message filter level (0-3): the Chat Filters list's three "System Lv." rows stack on it.</summary>
        SystemMessageFilterLevel,

        /// <summary>
        /// GordianXI-only (#137): lock on automatically when the character engages. Not a row of retail's config pages
        /// (none of the ten decoded pages has one; "Auto-target during battle" is the server's re-target-after-a-kill
        /// flag), so it is set with <c>/lockon auto [on|off]</c>. Default on.
        /// </summary>
        AutoLockOnEngage,

        /// <summary>
        /// GordianXI-only (#627): refuse a spell, job ability or weapon skill the server is sure to decline, at once and with
        /// the server's own lines, instead of sending it. Retail sends these, so it is set with <c>/precheck [on|off]</c>.
        /// Default off.
        /// </summary>
        ActionPreCheck,

        /// <summary>
        /// Log page (conf11m -> conf11l -> conf11s): the message types shown in Window 2 when the log is split, one
        /// bit per <see cref="ChatLogType"/>. Independent of <see cref="LogWindow1Types"/>, as retail's two lists are
        /// (a type can show in both windows or neither). Default: the chat types (#1146).
        /// </summary>
        LogWindow2Types,

        /// <summary>
        /// Effects page (fxfilter): one bit per <see cref="StockUiConfigPages.EffectFilters"/> row; a set bit filters
        /// the effect out (ON). Stored only: battle effects are not drawn yet.
        /// </summary>
        EffectFilters,

        /// <summary>
        /// The Party menu's Alarm Type (<c>alarm</c>, #489): 0 no sound when invited to a party (retail's default), 1-7 one
        /// of the seven sounds. Stored only: which sound effect each plays is not known yet.
        /// </summary>
        PartyInviteAlarm,

        /// <summary>
        /// Log page: the message types shown in Window 1 when the log is split, as <see cref="LogWindow2Types"/>.
        /// Default: everything but chat (#1146). A settings file from before #1146 that saved only Window 2's types
        /// gets the rest here, the one-window-per-type split those builds had.
        /// </summary>
        LogWindow1Types,

        // Font Colors (conftxtc -> textcol1 -> textcol3): the colour being edited, 0-255 per channel in the 0x80
        // half scale. Transient: OK copies them into the row's colour (StockUiSettings.SetFontColor).
        FontColorEditRed,
        FontColorEditGreen,
        FontColorEditBlue,

        /// <summary>
        /// Unity Info's "Unity chat settings:" (#94): 1 Active, 0 Inactive. Not a config-menu row. The server forgets it at
        /// every zone-in, so the session sends it again at each one (C2S 0x118, #1413).
        /// </summary>
        UnityChat,
    }

    /// <summary>A setting's range, default and scope; <see cref="Step"/> is a slider's increment per key press.</summary>
    public sealed record StockUiSettingDefinition(StockUiSettingKey Key, int Default, int Min, int Max, StockUiSettingScope Scope = StockUiSettingScope.Client, int Step = 1)
    {
        public int Clamp(int value) => Math.Clamp(value, Min, Max);
    }

    /// <summary>
    /// The character's stock config-menu settings: one integer per <see cref="StockUiSettingKey"/> (defaults are
    /// the retail defaults where known) plus the two chat-filter words mirrored from the server. Client settings are
    /// saved per character (<c>CharConfig/&lt;server&gt;/&lt;world&gt;/&lt;character&gt;/ui_settings.json</c>, #639); server settings are mirrored from S2C 0x0B4 and
    /// sent back through the config packets when changed; layout settings live on <see cref="StockUiLayout"/>.
    /// Consumers (the HUD, the input profile, the renderer) read the values they understand; the rest are kept so
    /// the menu shows and remembers them.
    /// </summary>
    public sealed class StockUiSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        private readonly object _sync = new();
        private readonly Dictionary<StockUiSettingKey, int> _values = new();

        /// <summary>Every setting's definition, in menu order.</summary>
        public static IReadOnlyDictionary<StockUiSettingKey, StockUiSettingDefinition> Definitions { get; } = BuildDefinitions();

        private static Dictionary<StockUiSettingKey, StockUiSettingDefinition> BuildDefinitions()
        {
            var d = new Dictionary<StockUiSettingKey, StockUiSettingDefinition>();
            void Add(StockUiSettingKey key, int @default, int min, int max, StockUiSettingScope scope = StockUiSettingScope.Client, int step = 1) =>
                d[key] = new StockUiSettingDefinition(key, @default, min, max, scope, step);
            void Toggle(StockUiSettingKey key, bool on, StockUiSettingScope scope = StockUiSettingScope.Client) => Add(key, on ? 1 : 0, 0, 1, scope);
            void Slider(StockUiSettingKey key, int @default, int min = 0, int max = 100, int step = 5) => Add(key, @default, min, max, StockUiSettingScope.Client, step);

            Toggle(StockUiSettingKey.AutoTarget, true, StockUiSettingScope.Server);
            Slider(StockUiSettingKey.SoundEffectsVolume, 100);
            Slider(StockUiSettingKey.MusicVolume, 100);
            Slider(StockUiSettingKey.GammaRed, 50);
            Slider(StockUiSettingKey.GammaGreen, 50);
            Slider(StockUiSettingKey.GammaBlue, 50);
            Toggle(StockUiSettingKey.InventorySort, false);
            Add(StockUiSettingKey.InventoryType, 1, 1, 2);

            Add(StockUiSettingKey.LogMultiWindow, 0, 0, 2); // OFF / Vertical / Horizontal (Window 2 takes combat lines)
            Add(StockUiSettingKey.LogTimestamp, 0, 0, 2);
            Add(StockUiSettingKey.WindowType, 1, 1, 8, StockUiSettingScope.Layout);
            Toggle(StockUiSettingKey.WindowEffect, true);

            Toggle(StockUiSettingKey.Window1ReactiveSizing, true);
            // Retail defaults (captures 2026-10-16, #24): Maximum lines 10 (the bar filled 48 %, which fits a 1-20 range;
            // the top of the range is inferred), Minimum 0, Resize Time near its minimum (14 of 200 px = 7 % of its 0-27 range = 2).
            Slider(StockUiSettingKey.Window1MaxLines, 10, 0, 20, 1);
            Slider(StockUiSettingKey.Window1MinLines, 0, 0, 20, 1);
            Slider(StockUiSettingKey.Window1Width, 100);
            Slider(StockUiSettingKey.Window1ResizeTime, 2, 0, 27, 1); // 3 s + 1 s per step: default 5 s (7 % of the bar)
            Toggle(StockUiSettingKey.Window2ReactiveSizing, true);
            Slider(StockUiSettingKey.Window2MaxLines, 10, 0, 20, 1); // the same defaults for both windows
            Slider(StockUiSettingKey.Window2MinLines, 0, 0, 20, 1);
            Slider(StockUiSettingKey.Window2Width, 100);
            Slider(StockUiSettingKey.Window2ResizeTime, 2, 0, 27, 1);

            Add(StockUiSettingKey.DamageDisplay, 1, 0, 2);
            Toggle(StockUiSettingKey.CharacterInfoHidden, false, StockUiSettingScope.Server);
            Add(StockUiSettingKey.Shadows, 1, 0, 2);
            Toggle(StockUiSettingKey.WeatherEffects, true);
            Slider(StockUiSettingKey.CharacterModelsDisplayed, 100);
            Add(StockUiSettingKey.IconType, 2, 1, 2); // retail default 2 (capture 2026-10-16, #24)
            Add(StockUiSettingKey.PcArmorDisplay, 0, 0, 1);

            Slider(StockUiSettingKey.ClippingPlane, 100);
            Toggle(StockUiSettingKey.FootstepEffects, true);
            Slider(StockUiSettingKey.AnimationFrameRate, 100);
            Add(StockUiSettingKey.KeyboardSize, 2, 0, 2); // Compact 2, a new input profile's (the shared layout is what the page shows, #1146)
            // Retail's bar sits about 61 % full on a fresh character (2026-12-12, #1146); its range is not known.
            Slider(StockUiSettingKey.BackgroundAspectRatio, BackgroundAspectRatioDefault);
            Add(StockUiSettingKey.KeyAssignment, 2, 0, 2);
            Add(StockUiSettingKey.MacroPaletteSize, 0, 0, 1);
            Add(StockUiSettingKey.MacroPalettePosition, 0, 0, 1);

            Toggle(StockUiSettingKey.WeaponEffect, true);
            Add(StockUiSettingKey.StyleLock, 0, 0, 1);
            Toggle(StockUiSettingKey.AreaDisplay, true);
            Toggle(StockUiSettingKey.TargetExpressions, true);
            Toggle(StockUiSettingKey.PartyIconDisplay, true, StockUiSettingScope.Layout);
            Toggle(StockUiSettingKey.TimerDisplay, true);
            Toggle(StockUiSettingKey.FurnitureCameraCollision, true);

            Add(StockUiSettingKey.SoftwareKeyboard, 0, 0, 2);
            Add(StockUiSettingKey.TermFilter, 2, 0, 2); // Off (#1146)

            Add(StockUiSettingKey.MouseControlType, 1, 1, 2);
            Toggle(StockUiSettingKey.ScreenEdgePanning, false);
            Add(StockUiSettingKey.CameraView, 0, 0, 1);
            // A fresh retail character's third-person axes are Inverted (#1146); a settings file from before #1146 keeps
            // Normal for the rows it never set (OlderFileDefaults).
            Toggle(StockUiSettingKey.ThirdPersonInvertY, true);
            Toggle(StockUiSettingKey.ThirdPersonInvertX, true);
            Toggle(StockUiSettingKey.FirstPersonInvertY, false);
            Toggle(StockUiSettingKey.FirstPersonInvertX, false);

            Toggle(StockUiSettingKey.ChatLanguageFilter, true);
            Add(StockUiSettingKey.AutoDisconnectMinutes, 20, 0, 60, StockUiSettingScope.Client, 10);
            Add(StockUiSettingKey.ClientChatFilters, 0, 0, int.MaxValue);
            Add(StockUiSettingKey.SystemMessageFilterLevel, 0, 0, 3, StockUiSettingScope.Server);
            Toggle(StockUiSettingKey.AutoLockOnEngage, true);
            Toggle(StockUiSettingKey.ActionPreCheck, false);
            Add(StockUiSettingKey.LogWindow2Types, (int)StockUiChatLog.DefaultWindow2Types, 0, int.MaxValue);
            Add(StockUiSettingKey.LogWindow1Types, (int)StockUiChatLog.DefaultWindow1Types, 0, int.MaxValue);
            Add(StockUiSettingKey.EffectFilters, 0, 0, int.MaxValue);
            Add(StockUiSettingKey.PartyInviteAlarm, 0, 0, StockUiParty.AlarmSounds);
            // Retail's step per key press is not captured; 4 reaches every default in the cnf.dat table but 0xFF / 0x3F / 0xAF.
            Add(StockUiSettingKey.FontColorEditRed, 0x80, 0, 255, StockUiSettingScope.Transient, FontColorStep);
            Add(StockUiSettingKey.FontColorEditGreen, 0x80, 0, 255, StockUiSettingScope.Transient, FontColorStep);
            Add(StockUiSettingKey.FontColorEditBlue, 0x80, 0, 255, StockUiSettingScope.Transient, FontColorStep);
            Toggle(StockUiSettingKey.UnityChat, true);
            return d;
        }

        /// <summary>
        /// Background Aspect Ratio's default: where retail's bar sits on a fresh character (about 61 %, #1146). PROVISIONAL:
        /// retail's range is not known, so this is the nearest step of GordianXI's 0-100 bar to the fill.
        /// </summary>
        public const int BackgroundAspectRatioDefault = 60;

        /// <summary>
        /// The defaults a settings file saved before #1146 keeps for the rows it never set, so nothing an existing
        /// character has turns the other way after an update: the third-person camera axes were Normal then, and the Log
        /// page put the battle types (For Self, For Others, battle messages, calls for help) in Window 2 and the rest in
        /// Window 1. The #672 seed still sees the camera rows as unchosen (<see cref="HasValue"/>). Such a file keeps no
        /// <see cref="Document.DefaultsVersion"/> when saved again, so these stay its defaults.
        /// </summary>
        private static readonly Dictionary<StockUiSettingKey, int> OlderFileDefaults = new()
        {
            [StockUiSettingKey.ThirdPersonInvertY] = 0,
            [StockUiSettingKey.ThirdPersonInvertX] = 0,
            [StockUiSettingKey.LogWindow2Types] = (int)OlderWindow2Types,
            [StockUiSettingKey.LogWindow1Types] = (int)(StockUiChatLog.AllTypes & ~OlderWindow2Types),
        };

        /// <summary>The Log page's Window 2 types before #1146: every For Self and For Others type, battle messages and calls for help.</summary>
        private const uint OlderWindow2Types =
            ((1u << ((int)ChatLogType.CallsForHelp + 1)) - 1) & ~((1u << (int)ChatLogType.SelfRecover) - 1);

        /// <summary>The defaults generation <see cref="SaveToFile"/> writes; files without one predate #1146.</summary>
        private const int CurrentDefaultsVersion = 1;

        private IReadOnlyDictionary<StockUiSettingKey, int>? _defaultOverrides;

        /// <summary>The Font Colors sliders' step per key press (provisional).</summary>
        public const int FontColorStep = 4;

        private readonly Dictionary<StockUiFontColorId, StockUiRgb> _fontColors = new();

        /// <summary>Raised after a Font Colors row changed (or all were reset): the id, or null for all.</summary>
        public event Action<StockUiFontColorId?>? FontColorsChanged;

        /// <summary>A Font Colors row's colour: the one set, else the retail default (<see cref="StockUiFontColors"/>).</summary>
        public StockUiRgb GetFontColor(StockUiFontColorId id)
        {
            lock (_sync) return _fontColors.TryGetValue(id, out var rgb) ? rgb : StockUiFontColors.Get(id).Default;
        }

        /// <summary>True when the row's colour was set (saved or edited) rather than left at its default.</summary>
        public bool HasFontColor(StockUiFontColorId id)
        {
            lock (_sync) return _fontColors.ContainsKey(id);
        }

        /// <summary>Sets a Font Colors row; true when it changed. Raises <see cref="FontColorsChanged"/>.</summary>
        public bool SetFontColor(StockUiFontColorId id, StockUiRgb rgb)
        {
            lock (_sync)
            {
                if (GetFontColorLocked(id) == rgb && _fontColors.ContainsKey(id)) return false;
                _fontColors[id] = rgb;
            }
            FontColorsChanged?.Invoke(id);
            return true;
        }

        private StockUiRgb GetFontColorLocked(StockUiFontColorId id) =>
            _fontColors.TryGetValue(id, out var rgb) ? rgb : StockUiFontColors.Get(id).Default;

        /// <summary>The Font Colors page's Default: every row back to its retail default.</summary>
        public void ResetFontColors()
        {
            lock (_sync) _fontColors.Clear();
            FontColorsChanged?.Invoke(null);
        }

        /// <summary>Raised after a local edit of a client or server setting (not for values applied from the server).</summary>
        public event Action<StockUiSettingKey, int>? Changed;

        /// <summary>Raised after a local edit of the chat filters: (filter word 1, filter word 2).</summary>
        public event Action<uint, uint>? ChatFiltersChanged;

        /// <summary>Raised after server values were applied (mirrors refreshed; open menus re-read their markers).</summary>
        public event Action? Synchronized;

        /// <summary>The first chat-filter word (mirrored from the server; a set bit hides that message kind).</summary>
        public uint MessageFilter1 { get; private set; }

        /// <summary>The second chat-filter word.</summary>
        public uint MessageFilter2 { get; private set; }

        /// <summary>The value in effect (the default until set).</summary>
        public int GetValue(StockUiSettingKey key)
        {
            lock (_sync) return _values.TryGetValue(key, out int v) ? v : DefaultOf(key);
        }

        /// <summary>The value a setting has until set: its definition's default, or the older one a pre-#1146 file keeps.</summary>
        private int DefaultOf(StockUiSettingKey key)
        {
            return _defaultOverrides != null && _defaultOverrides.TryGetValue(key, out int older) ? older : Definitions[key].Default;
        }

        public bool IsOn(StockUiSettingKey key) => GetValue(key) != 0;

        /// <summary>True when the setting has been set explicitly (saved or edited), rather than left at its default.</summary>
        public bool HasValue(StockUiSettingKey key)
        {
            lock (_sync) return _values.ContainsKey(key);
        }

        /// <summary>The lowest "Maximum lines displayed" value.</summary>
        public const int MinimumMaxLines = 4;

        /// <summary>Sets a value (clamped to its range); true when it changed. Raises <see cref="Changed"/>.</summary>
        public bool SetValue(StockUiSettingKey key, int value)
        {
            var definition = Definitions[key];
            value = definition.Clamp(value);
            // Maximum lines displayed cannot go below 4 although its bar spans 0-20 (retail capture, 2026-10-18).
            if (key is StockUiSettingKey.Window1MaxLines or StockUiSettingKey.Window2MaxLines) value = Math.Max(MinimumMaxLines, value);
            lock (_sync)
            {
                if (_values.TryGetValue(key, out int current) && current == value) return false;
                _values[key] = value;
            }
            Changed?.Invoke(key, value);
            // Raising a window's Minimum lines past its Maximum pushes the Maximum up with it (retail, 2026-10-18).
            if (key == StockUiSettingKey.Window1MinLines && value > GetValue(StockUiSettingKey.Window1MaxLines)) SetValue(StockUiSettingKey.Window1MaxLines, value);
            if (key == StockUiSettingKey.Window2MinLines && value > GetValue(StockUiSettingKey.Window2MaxLines)) SetValue(StockUiSettingKey.Window2MaxLines, value);
            return true;
        }

        /// <summary>Sets both chat-filter words from the menu and raises <see cref="ChatFiltersChanged"/>.</summary>
        public void SetChatFilters(uint messageFilter1, uint messageFilter2)
        {
            lock (_sync)
            {
                MessageFilter1 = messageFilter1;
                MessageFilter2 = messageFilter2;
            }
            ChatFiltersChanged?.Invoke(messageFilter1, messageFilter2);
        }

        /// <summary>
        /// Mirrors the server's configuration (S2C 0x0B4) into the server-scoped settings and the chat filters
        /// without raising <see cref="Changed"/>, then raises <see cref="Synchronized"/>.
        /// </summary>
        public void ApplyServer(bool autoTargetOff, bool anonymous, int systemMessageFilterLevel, uint messageFilter1, uint messageFilter2)
        {
            lock (_sync)
            {
                _values[StockUiSettingKey.AutoTarget] = autoTargetOff ? 0 : 1;
                _values[StockUiSettingKey.CharacterInfoHidden] = anonymous ? 1 : 0;
                _values[StockUiSettingKey.SystemMessageFilterLevel] = Math.Clamp(systemMessageFilterLevel, 0, 3);
                MessageFilter1 = messageFilter1;
                MessageFilter2 = messageFilter2;
            }
            Synchronized?.Invoke();
        }

        private Gordian.Core.Profiles.CameraZoom? _cameraZoom;

        /// <summary>
        /// The camera zoom the character last settled on (#550, #680), or null before it has one: the camera then starts
        /// at the default distance. Not a menu setting, so <see cref="ResetAll"/> leaves it.
        /// </summary>
        public Gordian.Core.Profiles.CameraZoom? CameraZoom
        {
            get { lock (_sync) return _cameraZoom; }
        }

        /// <summary>Raised when <see cref="SetCameraZoom"/> changed the zoom.</summary>
        public event Action<Gordian.Core.Profiles.CameraZoom>? CameraZoomChanged;

        /// <summary>Sets the saved camera zoom; true when it changed. Raises <see cref="CameraZoomChanged"/>.</summary>
        public bool SetCameraZoom(Gordian.Core.Profiles.CameraZoom zoom)
        {
            ArgumentNullException.ThrowIfNull(zoom);
            lock (_sync)
            {
                if (_cameraZoom == zoom) return false;
                _cameraZoom = zoom;
            }
            CameraZoomChanged?.Invoke(zoom);
            return true;
        }

        /// <summary>Restores every client setting to its default.</summary>
        public void ResetAll()
        {
            lock (_sync)
            {
                foreach (var key in new List<StockUiSettingKey>(_values.Keys))
                {
                    if (Definitions[key].Scope == StockUiSettingScope.Client) _values.Remove(key);
                }
                _fontColors.Clear();
            }
            Synchronized?.Invoke();
        }

        #region Persistence

        /// <summary>The persisted document: client-scoped values by key name.</summary>
        private sealed class Document
        {
            public Dictionary<string, int> Values { get; set; } = new();

            /// <summary>The defaults generation the file was saved under; null in files saved before #1146.</summary>
            public int? DefaultsVersion { get; set; }

            /// <summary>Font Colors rows set by the player, by row name, as "RRGGBB" in the 0x80 half scale.</summary>
            public Dictionary<string, string>? FontColors { get; set; }

            /// <summary>The settled camera zoom (#680), or null before the character has one.</summary>
            public Gordian.Core.Profiles.CameraZoom? CameraZoom { get; set; }
        }

        /// <summary>The settings file in the character's <see cref="CharacterConfigStorage"/> folder (#639), and the flat folder older builds used.</summary>
        public static readonly CharacterConfigFile ConfigFile = new("ui_settings.json", "ui_settings");

        public void SaveToFile(string path)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var document = new Document();
            lock (_sync)
            {
                // A file from before #1146 stays one, so its unset rows keep their older defaults (OlderFileDefaults).
                if (_defaultOverrides == null) document.DefaultsVersion = CurrentDefaultsVersion;
                foreach (var (key, value) in _values)
                {
                    if (Definitions[key].Scope == StockUiSettingScope.Client) document.Values[key.ToString()] = value;
                }
                if (_fontColors.Count > 0)
                {
                    document.FontColors = new Dictionary<string, string>();
                    foreach (var (id, rgb) in _fontColors) document.FontColors[id.ToString()] = rgb.ToString();
                }
                document.CameraZoom = _cameraZoom;
            }
            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }

        /// <summary>
        /// Loads a settings file, or the defaults when it is missing or unreadable. Unknown keys are ignored. An unreadable
        /// file is copied to <c>&lt;path&gt;.bad</c> first, as <c>InputProfile.LoadOrCreate</c> does (#358), because the
        /// next save writes the defaults over it, and the camera-row seed (#672) saves without the player editing anything.
        /// </summary>
        public static StockUiSettings LoadOrDefault(string path)
        {
            var settings = new StockUiSettings();
            if (!File.Exists(path)) return settings;
            try
            {
                var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), JsonOptions);
                if (document != null)
                {
                    foreach (var (name, value) in document.Values)
                    {
                        if (Enum.TryParse<StockUiSettingKey>(name, ignoreCase: true, out var key) && Definitions.TryGetValue(key, out var definition)
                            && definition.Scope == StockUiSettingScope.Client)
                        {
                            settings._values[key] = definition.Clamp(value);
                        }
                    }
                    if (document.DefaultsVersion is null)
                    {
                        settings._defaultOverrides = OlderFileDefaults;
                        // Before #1146 each type went to exactly one window and only Window 2's were saved.
                        bool window2Saved = settings._values.TryGetValue(StockUiSettingKey.LogWindow2Types, out int window2);
                        bool window1Saved = settings._values.ContainsKey(StockUiSettingKey.LogWindow1Types);
                        bool derived = window2Saved && !window1Saved;
                        if (derived) settings._values[StockUiSettingKey.LogWindow1Types] = (int)(StockUiChatLog.AllTypes & ~(uint)window2);
                        string log = derived ? "Window 1 takes the types its saved Window 2 lacks"
                            : window2Saved && window1Saved ? "the Log page keeps its saved lists"
                            : window1Saved ? "the Log page keeps its saved Window 1 and the old battle Window 2"
                            : "the Log page keeps battle in Window 2, the rest in Window 1";
                        GordianLog.Info(LogCategories.Ui, $"UI settings '{path}' predate #1146: unset camera axes stay Normal and {log}.");
                    }
                    if (document.CameraZoom is { } zoom && float.IsFinite(zoom.Distance)) settings._cameraZoom = zoom;
                    if (document.FontColors != null)
                    {
                        foreach (var (name, text) in document.FontColors)
                        {
                            if (Enum.TryParse<StockUiFontColorId>(name, ignoreCase: true, out var id) && StockUiRgb.TryParse(text, out var rgb))
                            {
                                settings._fontColors[id] = rgb;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                string aside = path + ".bad";
                try
                {
                    File.Copy(path, aside, overwrite: true);
                    GordianLog.Warn(LogCategories.Ui, $"Failed to load UI settings '{path}': {ex.Message}. Using the defaults; the file was kept as '{aside}'.");
                }
                catch (Exception copyEx)
                {
                    GordianLog.Warn(LogCategories.Ui, $"Failed to load UI settings '{path}': {ex.Message}. Using the defaults; could not keep the file as '{aside}': {copyEx.Message}");
                }
            }
            return settings;
        }

        #endregion
    }

    /// <summary>
    /// One shared <see cref="StockUiSettings"/> per character, loaded on first use and saved whenever a client
    /// setting changes.
    /// </summary>
    public static class StockUiSettingsStore
    {
        private static readonly ConcurrentDictionary<string, StockUiSettings> Settings = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The settings of the character <paramref name="key"/> names.</summary>
        public static StockUiSettings GetForCharacter(CharacterFolderKey key)
        {
            return Settings.GetOrAdd(CharacterConfigStorage.GetDirectory(key), _ =>
            {
                string path = CharacterConfigStorage.Resolve(StockUiSettings.ConfigFile, key);
                var settings = StockUiSettings.LoadOrDefault(path);
                // The input thread (menus, the zoom) and the network thread (the zoom at logout) both save.
                object saveSync = new();
                void Save()
                {
                    try
                    {
                        lock (saveSync) settings.SaveToFile(path);
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Warn(LogCategories.Ui, $"Could not save the UI settings '{path}': {ex.Message}");
                    }
                }
                settings.Changed += (k, _) =>
                {
                    if (StockUiSettings.Definitions[k].Scope == StockUiSettingScope.Client) Save();
                };
                settings.FontColorsChanged += _ => Save();
                settings.CameraZoomChanged += _ => Save();
                return settings;
            });
        }
    }
}

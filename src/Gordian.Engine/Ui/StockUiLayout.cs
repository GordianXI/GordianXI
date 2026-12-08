// src/Gordian.Engine/Ui/StockUiLayout.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// A player's placement of one stock UI window. Null fields keep the authored value.
    /// Positions use the authored convention: 512 x 448 layout pixels, measured from the anchor corner's side of the
    /// layout (a bottom-right window at X = 384 keeps its right edge 128 - width pixels from the screen's right edge).
    /// </summary>
    public sealed class StockUiWindowOverride
    {
        public UiAnchor? Anchor { get; set; }
        public float? X { get; set; }
        public float? Y { get; set; }

        /// <summary>Multiplies the global UI scale for this window.</summary>
        public float? Scale { get; set; }

        public bool Hidden { get; set; }

        [JsonIgnore]
        public bool IsEmpty => Anchor == null && X == null && Y == null && Scale == null && !Hidden;
    }

    /// <summary>
    /// Where a stock window lands on screen: its top-left corner in screen pixels and the pixels per layout pixel.
    /// </summary>
    public readonly record struct StockUiPlacement(float X, float Y, float Scale, bool Hidden)
    {
        public float Right(float layoutWidth) => X + layoutWidth * Scale;
        public float Bottom(float layoutHeight) => Y + layoutHeight * Scale;
    }

    /// <summary>
    /// Which side of the party window the opt-in party member status icons are drawn on.
    /// </summary>
    public enum PartyStatusIconSide
    {
        Left,
        Right,
    }

    /// <summary>
    /// Logical ids of the persistent stock windows a player can place.
    /// </summary>
    public static class StockUiWindowIds
    {
        public const string Log = "log";
        public const string ChatInput = "chat";
        public const string Party = "party";

        /// <summary>The upper alliance window ("raid1"): the first other party of an alliance.</summary>
        public const string Alliance1 = "alliance1";

        /// <summary>The lower alliance window ("raid2"): the second other party of an alliance.</summary>
        public const string Alliance2 = "alliance2";
        public const string Target = "target";
        public const string StatusIcons = "status";
        public const string MainMenu = "menu";

        /// <summary>The event query window ("query": an NPC's choices).</summary>
        public const string Query = "query";

        /// <summary>The target command menu (Confirm on a target; composed from "playermo", bottom-left).</summary>
        public const string CommandMenu = "command";

        /// <summary>The NPC shop's Buy / Sell window ("shopmain", bottom-left); its list and prompts follow it.</summary>
        public const string Shop = "shop";

        /// <summary>The dead character's home point window ("dead", top-left); its prompts follow it.</summary>
        public const string Death = "dead";

        /// <summary>The player check window ("inspect", top-left); its item and comment windows follow it.</summary>
        public const string Check = "check";

        /// <summary>
        /// Log Window 2 (#621 round 2): placed and sized on its own. Until moved it sits above Window 1 (Vertical) or beside it
        /// (Horizontal), as retail has it.
        /// </summary>
        public const string Log2 = "log2";

        /// <summary>The help bar at the top of the screen (<c>titlewin</c> and <c>helpwind</c>): one size wherever it shows (#621 round 2).</summary>
        public const string HelpBar = "help";

        /// <summary>The item info window, whichever window it describes an item for (#621 round 2).</summary>
        public const string ItemInfo = "iteminfo";

        /// <summary>The yes / no prompts on the log (Log Out, Shut Down and the like: <c>comyn</c>, <c>yesno</c>; #621 round 2).</summary>
        public const string Prompt = "prompt";

        /// <summary>The Check window's bazaar comment (<c>comment</c>), on the log (#621 round 2).</summary>
        public const string CheckComment = "comment";

        /// <summary>The event's screen text in its message mode (#621 round 2).</summary>
        public const string EventText = "eventtext";

        /// <summary>
        /// Windows with a size of their own but no place of their own (#621 round 2): each goes where its parent or the screen
        /// puts it, so the unlocked UI resizes them but does not move them, and <c>/uilayout &lt;window&gt;</c> only scales or
        /// resets them.
        /// </summary>
        public static bool IsScaleOnly(string windowId) => windowId is HelpBar or ItemInfo or Prompt or CheckComment or EventText;
    }

    /// <summary>
    /// Whether the stock UI and the ImGui overlays follow the display's scale (#696): on a Retina display (2x) or at Windows'
    /// 150 % one layout pixel is then 2 or 1.5 screen pixels, so the UI is the size the same window shows on a 1x display.
    /// </summary>
    public enum StockUiDisplayScaling
    {
        /// <summary>Follow the display's scale, on every platform (the default).</summary>
        Auto,

        /// <summary>Never: one screen pixel per layout pixel, as the retail client draws whatever the display's scale.</summary>
        Off,
    }

    /// <summary>
    /// The stock UI layout: a global scale plus optional per-window overrides, persisted per character.
    /// <para>
    /// Every persistent window's screen position is resolved here: the authored position (Section 0x30 frame) is
    /// kept at its distance from its anchor corner, so a bottom-right window stays in the bottom-right at any
    /// resolution. With no overrides and scale 1 this is the retail PC layout: one screen pixel per layout pixel,
    /// windows hugging their corners. Overrides move, re-anchor, rescale or hide a window; placements are clamped so
    /// a window never leaves the screen.
    /// </para>
    /// </summary>
    public sealed class StockUiLayout
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() },
        };

        /// <summary>
        /// The player's scale (<c>/uilayout scale</c>): screen pixels per layout pixel for every window (retail: 1). Any other
        /// value wins over the display's scale; the scale drawn with is <see cref="EffectiveScale"/>.
        /// </summary>
        public float Scale { get; set; } = 1.0f;

        /// <summary>Whether the UI follows the display's scale while <see cref="Scale"/> is 1 (<c>/uilayout display</c>, #696).</summary>
        public StockUiDisplayScaling DisplayScaling { get; set; } = StockUiDisplayScaling.Auto;

        /// <summary>
        /// The scale of the display the UI is drawn on (the viewport window's render scaling: 2 on Retina, 1.5 at 150 %), set by
        /// the viewport each frame; not saved.
        /// </summary>
        [JsonIgnore]
        public float DisplayScale
        {
            get => _displayScale;
            set => _displayScale = float.IsFinite(value) && value > 0f ? value : 1.0f;
        }

        private volatile float _displayScale = 1.0f;

        /// <summary>Whether the UI follows the display's scale (<see cref="DisplayScaling"/> is not Off).</summary>
        [JsonIgnore]
        public bool FollowsDisplay => DisplayScaling != StockUiDisplayScaling.Off;

        /// <summary>
        /// Screen pixels per layout pixel for every window this frame (#696): the player's <see cref="Scale"/> when they set one
        /// (any value but 1), else the display's scale when the UI follows it (<see cref="DisplayScaling"/>), else 1.
        /// Per-window scales multiply it.
        /// </summary>
        [JsonIgnore]
        public float EffectiveScale
        {
            get { lock (_sync) return EffectiveScaleLocked(); }
        }

        private float EffectiveScaleLocked() =>
            Scale != 1.0f || !FollowsDisplay ? Scale : Math.Clamp(DisplayScale, 0.25f, 8.0f);

        /// <summary>
        /// Opt-in enhancement (not in the legacy client): show each party member's TP in the party window.
        /// </summary>
        public bool ShowPartyTp { get; set; }

        /// <summary>
        /// Opt-in enhancement (not in the legacy client): show each party member's status icons beside their row.
        /// </summary>
        public bool ShowPartyStatusIcons { get; set; }

        /// <summary>
        /// Opt-in enhancement (not in the legacy client, #491): show each merit category's upgrades and most ("12/75") in the
        /// merit categories list. Retail's list has names only; <c>meritinf</c> shows the figure of the one under the cursor.
        /// </summary>
        public bool ShowMeritCategoryTotals { get; set; }

        /// <summary>The side of the party window the party member status icons are drawn on.</summary>
        public PartyStatusIconSide PartyStatusIconSide { get; set; } = PartyStatusIconSide.Left;

        /// <summary>
        /// Multiplies the size of the in-world name plates (1 = the default; <c>/uilayout names &lt;n&gt;</c>).
        /// </summary>
        public float NamePlateScale { get; set; } = 1.0f;

        public const float MinNamePlateScale = 0.5f, MaxNamePlateScale = 3.0f;

        /// <summary>
        /// The window skin (1-8, ROM/0/14-21), chosen on the config menu's Windows page ("Window Type") as in retail.
        /// </summary>
        public int WindowSkin { get; set; } = 1;

        /// <summary>
        /// Opt-in (not in the legacy client): the stock windows are outlined and can be dragged with the mouse
        /// (<c>/uilayout unlock</c>). Saved with the layout, so a player who unlocked their UI keeps it unlocked.
        /// </summary>
        public bool Unlocked { get; set; }

        /// <summary>
        /// Opt-in (#211, not in the legacy client): draw the alignment grid over the screen while the UI is unlocked
        /// (<c>/uilayout grid on</c>). Independent of <see cref="SnapToGrid"/>.
        /// </summary>
        public bool ShowGrid { get; set; }

        /// <summary>
        /// Opt-in (#211): a dragged window's top-left lands on the nearest grid line (<c>/uilayout snap on</c>), whether
        /// or not the grid is shown.
        /// </summary>
        public bool SnapToGrid { get; set; }

        /// <summary>
        /// Opt-in (#211): a dragged window's edges land on the screen's and the other windows' edges within a few UI units
        /// (<c>/uilayout snap edges on</c>); wins over the grid.
        /// </summary>
        public bool SnapToEdges { get; set; }

        /// <summary>The grid's cell in UI units (#211; times the UI scale on screen): <see cref="MinGridSize"/>-<see cref="MaxGridSize"/>, 32 by default (maintainer's pick, round 1).</summary>
        public int GridSize { get; set; } = DefaultGridSize;

        public const int DefaultGridSize = 32, MinGridSize = 4, MaxGridSize = 64;

        /// <summary>
        /// Opt-in (#617, not in the legacy client): the size of the free-flowing log-font text, a whole multiple of retail's
        /// 16-px row (<c>/uilayout font log size &lt;n&gt;</c>). It applies to the chat log and its timestamps, the chat input
        /// line and caret, the help bar, the Check window's comment, the item info description and the event's screen text;
        /// menus keep retail size (their rows are fixed-size sprites). 1 (retail) by default.
        /// </summary>
        public int LogTextSize { get; set; } = 1;

        public const int MinLogTextSize = 1, MaxLogTextSize = 3;

        /// <summary>
        /// The range and step of a window's own scale set by dragging its resize handle in the unlocked UI (#621): 0.5x to 3x in
        /// quarter steps. <c>/uilayout &lt;window&gt; scale</c> still takes any value in its wider range.
        /// </summary>
        public const float MinWindowScale = 0.5f, MaxWindowScale = 3.0f, WindowScaleStep = 0.25f;

        /// <summary>
        /// Overrides keyed by logical window id (<see cref="StockUiWindowIds"/>), case-insensitive. Ids are logical
        /// rather than menu names because a window swaps layouts at runtime (the party window uses "ptw1".."ptw6" by
        /// member count, the log window "log1".."log8" by line count), all sharing one anchor.
        /// </summary>
        public Dictionary<string, StockUiWindowOverride> Windows { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Raised after any override or the scale changes (outside the layout's lock).</summary>
        public event Action? Changed;

        // Overrides are edited by commands and (later) the drag mode while the render thread resolves placements.
        private readonly object _sync = new();

        /// <summary>
        /// Resolves a window's screen placement from its authored frame and any override.
        /// </summary>
        public StockUiPlacement Resolve(string windowId, UiMenuFrame frame, float screenWidth, float screenHeight)
        {
            UiAnchor anchor;
            float x, y, scale;
            bool hidden;
            lock (_sync)
            {
                Windows.TryGetValue(windowId, out var o);
                anchor = o?.Anchor ?? frame.Anchor;
                x = o?.X ?? frame.X;
                y = o?.Y ?? frame.Y;
                scale = Math.Max(0.1f, EffectiveScaleLocked() * (o?.Scale ?? 1.0f));
                hidden = o?.Hidden ?? false;
            }
            return Place(anchor, x, y, frame.Width, frame.Height, scale, screenWidth, screenHeight, hidden);
        }

        /// <summary>The window's own scale (its override's, else 1), which multiplies <see cref="EffectiveScale"/>.</summary>
        public float WindowScale(string windowId)
        {
            lock (_sync) return Windows.TryGetValue(windowId, out var o) && o.Scale is { } s ? s : 1.0f;
        }

        /// <summary>The corner the window hugs: its override's anchor, else the authored one.</summary>
        public UiAnchor AnchorOf(string windowId, UiMenuFrame frame)
        {
            lock (_sync) return Windows.TryGetValue(windowId, out var o) && o.Anchor is { } a ? a : frame.Anchor;
        }

        /// <summary>
        /// Resolves a window's placement as <see cref="Resolve"/> does, but with <paramref name="windowScale"/> in place of its
        /// own scale (the unlocked UI's resize preview, #621).
        /// </summary>
        public StockUiPlacement ResolveWithWindowScale(string windowId, UiMenuFrame frame, float windowScale, float screenWidth, float screenHeight)
        {
            UiAnchor anchor;
            float x, y, scale;
            bool hidden;
            lock (_sync)
            {
                Windows.TryGetValue(windowId, out var o);
                anchor = o?.Anchor ?? frame.Anchor;
                x = o?.X ?? frame.X;
                y = o?.Y ?? frame.Y;
                scale = Math.Max(0.1f, EffectiveScaleLocked() * windowScale);
                hidden = o?.Hidden ?? false;
            }
            return Place(anchor, x, y, frame.Width, frame.Height, scale, screenWidth, screenHeight, hidden);
        }

        /// <summary>
        /// Sets a window's own scale from the unlocked UI's resize handle (#621), in one change: <paramref name="windowScale"/> (1
        /// drops the override) and, when <paramref name="screenX"/> / <paramref name="screenY"/> are given (a window the player
        /// has placed, whose anchored corner stays where it was), its new top-left on screen, re-anchored as <see cref="MoveTo"/>
        /// does. A window at its retail place keeps its authored position, so the HUD keeps stacking it (the target window on
        /// the party window, the command menu on the log); its anchored corner then keeps its authored distance from the screen
        /// edges, scaled with the window.
        /// </summary>
        public void ResizeTo(string windowId, UiMenuFrame frame, float windowScale, float? screenX, float? screenY, float screenWidth, float screenHeight)
        {
            lock (_sync)
            {
                var o = GetOrAdd(windowId);
                o.Scale = Math.Abs(windowScale - 1.0f) < 0.001f ? null : Math.Clamp(windowScale, 0.25f, 8.0f);
                if (screenX is { } sx && screenY is { } sy) MoveToLocked(o, frame, sx, sy, screenWidth, screenHeight);
                Prune(windowId);
            }
            Changed?.Invoke();
        }

        /// <summary>True when the player has moved or re-anchored the window.</summary>
        public bool HasPositionOverride(string windowId)
        {
            lock (_sync) return Windows.TryGetValue(windowId, out var o) && (o.X != null || o.Y != null || o.Anchor != null);
        }

        /// <summary>
        /// Places a layout rectangle anchored to a screen corner and clamps it onto the screen.
        /// </summary>
        public static StockUiPlacement Place(UiAnchor anchor, float x, float y, float width, float height, float scale,
            float screenWidth, float screenHeight, bool hidden = false)
        {
            bool right = ((int)anchor & 1) != 0;
            bool bottom = ((int)anchor & 2) != 0;
            float sx = right ? screenWidth - (UiResourceLibrary.LayoutWidth - x) * scale : x * scale;
            float sy = bottom ? screenHeight - (UiResourceLibrary.LayoutHeight - y) * scale : y * scale;

            sx = Math.Clamp(sx, 0.0f, Math.Max(0.0f, screenWidth - width * scale));
            sy = Math.Clamp(sy, 0.0f, Math.Max(0.0f, screenHeight - height * scale));
            return new StockUiPlacement(sx, sy, scale, hidden);
        }

        /// <summary>
        /// Moves a window so its top-left lands on the given screen point, re-anchoring it to the nearest screen
        /// corner (so a window dragged to the right side keeps hugging the right edge when the window resizes).
        /// </summary>
        public void MoveTo(string windowId, UiMenuFrame frame, float screenX, float screenY, float screenWidth, float screenHeight)
        {
            lock (_sync) MoveToLocked(GetOrAdd(windowId), frame, screenX, screenY, screenWidth, screenHeight);
            Changed?.Invoke();
        }

        private void MoveToLocked(StockUiWindowOverride o, UiMenuFrame frame, float screenX, float screenY, float screenWidth, float screenHeight)
        {
            float scale = Math.Max(0.1f, EffectiveScaleLocked() * (o.Scale ?? 1.0f));
            float centerX = screenX + frame.Width * scale * 0.5f;
            float centerY = screenY + frame.Height * scale * 0.5f;
            bool right = centerX > screenWidth * 0.5f;
            bool bottom = centerY > screenHeight * 0.5f;

            o.Anchor = (UiAnchor)((right ? 1 : 0) | (bottom ? 2 : 0));
            o.X = right ? UiResourceLibrary.LayoutWidth - (screenWidth - screenX) / scale : screenX / scale;
            o.Y = bottom ? UiResourceLibrary.LayoutHeight - (screenHeight - screenY) / scale : screenY / scale;
        }

        /// <summary>
        /// Sets a window's position in the authored convention (layout pixels, measured from its anchor corner's side
        /// of the 512 x 448 layout), optionally re-anchoring it.
        /// </summary>
        public void SetPosition(string windowId, float x, float y, UiAnchor? anchor = null)
        {
            lock (_sync)
            {
                var o = GetOrAdd(windowId);
                o.X = x;
                o.Y = y;
                if (anchor != null) o.Anchor = anchor;
            }
            Changed?.Invoke();
        }

        public void SetWindowScale(string windowId, float? scale)
        {
            lock (_sync)
            {
                GetOrAdd(windowId).Scale = scale is { } s ? Math.Clamp(s, 0.25f, 8.0f) : null;
                Prune(windowId);
            }
            Changed?.Invoke();
        }

        public void SetHidden(string windowId, bool hidden)
        {
            lock (_sync)
            {
                GetOrAdd(windowId).Hidden = hidden;
                Prune(windowId);
            }
            Changed?.Invoke();
        }

        public void SetScale(float scale)
        {
            lock (_sync) Scale = Math.Clamp(scale, 0.25f, 8.0f);
            Changed?.Invoke();
        }

        /// <summary>Sets whether the UI follows the display's scale (#696).</summary>
        public void SetDisplayScaling(StockUiDisplayScaling scaling)
        {
            lock (_sync) DisplayScaling = scaling;
            Changed?.Invoke();
        }

        public void SetNamePlateScale(float scale)
        {
            lock (_sync) NamePlateScale = Math.Clamp(scale, MinNamePlateScale, MaxNamePlateScale);
            Changed?.Invoke();
        }

        public void SetShowPartyTp(bool show)
        {
            lock (_sync) ShowPartyTp = show;
            Changed?.Invoke();
        }

        public void SetShowMeritCategoryTotals(bool show)
        {
            lock (_sync) ShowMeritCategoryTotals = show;
            Changed?.Invoke();
        }

        public void SetShowPartyStatusIcons(bool show, PartyStatusIconSide? side = null)
        {
            lock (_sync)
            {
                ShowPartyStatusIcons = show;
                if (side is { } s) PartyStatusIconSide = s;
            }
            Changed?.Invoke();
        }

        /// <summary>Selects the window skin (clamped to 1-8).</summary>
        public void SetWindowSkin(int skin)
        {
            lock (_sync) WindowSkin = Math.Clamp(skin, 1, UiResourceLibrary.WindowSkinCount);
            Changed?.Invoke();
        }

        /// <summary>Unlocks or locks the drag mode (persisted).</summary>
        public void SetUnlocked(bool unlocked)
        {
            lock (_sync) Unlocked = unlocked;
            Changed?.Invoke();
        }

        /// <summary>Shows or hides the unlocked UI's alignment grid (#211).</summary>
        public void SetShowGrid(bool show)
        {
            lock (_sync) ShowGrid = show;
            Changed?.Invoke();
        }

        /// <summary>Turns grid snapping for dragged windows on or off (#211).</summary>
        public void SetSnapToGrid(bool snap)
        {
            lock (_sync) SnapToGrid = snap;
            Changed?.Invoke();
        }

        /// <summary>Turns edge snapping for dragged windows on or off (#211).</summary>
        public void SetSnapToEdges(bool snap)
        {
            lock (_sync) SnapToEdges = snap;
            Changed?.Invoke();
        }

        /// <summary>Sets the grid's cell in UI units (#211), clamped to <see cref="MinGridSize"/>-<see cref="MaxGridSize"/>.</summary>
        public void SetGridSize(int size)
        {
            lock (_sync) GridSize = Math.Clamp(size, MinGridSize, MaxGridSize);
            Changed?.Invoke();
        }

        /// <summary>Sets the log-font text size (#617), clamped to <see cref="MinLogTextSize"/>-<see cref="MaxLogTextSize"/>.</summary>
        public void SetLogTextSize(int size)
        {
            lock (_sync) LogTextSize = Math.Clamp(size, MinLogTextSize, MaxLogTextSize);
            Changed?.Invoke();
        }

        /// <summary>Restores one window's authored placement.</summary>
        public void Reset(string windowId)
        {
            bool removed;
            lock (_sync) removed = Windows.Remove(windowId);
            if (removed) Changed?.Invoke();
        }

        /// <summary>
        /// Puts every window back at its retail position (<c>/uilayout reset positions</c>; the unlocked UI's button also resets
        /// sizes, <see cref="ResetPositionsAndSizes"/>), keeping
        /// per-window scales and hidden flags, the global scale, the skin and the other options.
        /// </summary>
        public void ResetPositions()
        {
            lock (_sync)
            {
                foreach (var id in new List<string>(Windows.Keys))
                {
                    var o = Windows[id];
                    o.X = null;
                    o.Y = null;
                    o.Anchor = null;
                    Prune(id);
                }
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Drops every window's own scale (<c>/uilayout reset sizes</c>, #621), keeping positions, hidden flags and the other
        /// options.
        /// </summary>
        public void ResetSizes()
        {
            lock (_sync)
            {
                foreach (var id in new List<string>(Windows.Keys))
                {
                    Windows[id].Scale = null;
                    Prune(id);
                }
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Puts every window back at its retail position and size (the unlocked UI's "Default layout" button, #621): drops
        /// every position, anchor and scale override, keeping hidden flags, the global scale, the skin and the other options.
        /// </summary>
        public void ResetPositionsAndSizes()
        {
            lock (_sync)
            {
                foreach (var id in new List<string>(Windows.Keys))
                {
                    var o = Windows[id];
                    o.X = null;
                    o.Y = null;
                    o.Anchor = null;
                    o.Scale = null;
                    Prune(id);
                }
            }
            Changed?.Invoke();
        }

        /// <summary>Restores the authored layout for every window, the retail scale and the locked UI.</summary>
        public void ResetAll()
        {
            lock (_sync)
            {
                Windows.Clear();
                Scale = 1.0f;
                DisplayScaling = StockUiDisplayScaling.Auto;
                WindowSkin = 1;
                Unlocked = false;
                ShowGrid = false;
                SnapToGrid = false;
                SnapToEdges = false;
                GridSize = DefaultGridSize;
                ShowPartyTp = false;
                ShowPartyStatusIcons = false;
                ShowMeritCategoryTotals = false;
                PartyStatusIconSide = PartyStatusIconSide.Left;
                NamePlateScale = 1.0f;
                LogTextSize = 1;
            }
            Changed?.Invoke();
        }

        /// <summary>A snapshot of the overrides, for reporting.</summary>
        public IReadOnlyList<KeyValuePair<string, StockUiWindowOverride>> GetOverrides()
        {
            lock (_sync) return new List<KeyValuePair<string, StockUiWindowOverride>>(Windows);
        }

        private StockUiWindowOverride GetOrAdd(string windowId)
        {
            if (!Windows.TryGetValue(windowId, out var o))
            {
                o = new StockUiWindowOverride();
                Windows[windowId] = o;
            }
            return o;
        }

        private void Prune(string windowId)
        {
            if (Windows.TryGetValue(windowId, out var o) && o.IsEmpty) Windows.Remove(windowId);
        }

        /// <summary>The layout file in the character's <see cref="CharacterConfigStorage"/> folder (#639), and the flat folder older builds used.</summary>
        public static readonly CharacterConfigFile ConfigFile = new("ui_layout.json", "ui_layouts");

        public void SaveToFile(string path)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json;
            lock (_sync) json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }

        /// <summary>Loads a layout file, or the retail defaults when it is missing or unreadable.</summary>
        public static StockUiLayout LoadOrDefault(string path)
        {
            if (File.Exists(path))
            {
                try
                {
                    var layout = JsonSerializer.Deserialize<StockUiLayout>(File.ReadAllText(path), JsonOptions);
                    if (layout != null)
                    {
                        // Re-key case-insensitively (the deserializer builds a case-sensitive dictionary).
                        layout.Windows = new Dictionary<string, StockUiWindowOverride>(layout.Windows, StringComparer.OrdinalIgnoreCase);
                        layout.Scale = Math.Clamp(layout.Scale, 0.25f, 8.0f);
                        layout.WindowSkin = Math.Clamp(layout.WindowSkin, 1, UiResourceLibrary.WindowSkinCount);
                        layout.GridSize = Math.Clamp(layout.GridSize, MinGridSize, MaxGridSize);
                        layout.LogTextSize = Math.Clamp(layout.LogTextSize, MinLogTextSize, MaxLogTextSize);
                        return layout;
                    }
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Ui, $"Failed to load UI layout '{path}': {ex.Message}. Using the retail layout.");
                }
            }
            return new StockUiLayout();
        }
    }
}

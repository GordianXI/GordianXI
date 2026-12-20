// src/Gordian.Engine/Ui/StockUiMenuController.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Input;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// One client-drawn row of a list page (the Chat Filters list): its hit button, text and whether it is marked
    /// (a filter that is ON, drawn with the "ON" ball instead of "OFF").
    /// </summary>
    /// <param name="Value">Client text drawn at the row's right (the gamepad key-assignment list's buttons); null for none.</param>
    public readonly record struct StockUiListRow(int ButtonId, string Text, bool Marked, UiColor? Color = null, string? Value = null, UiColor? ValueColor = null, string? Note = null, bool Header = false,
        StockUiChatFilterState FilterState = StockUiChatFilterState.Off, bool FilterNote = false);

    /// <summary>
    /// The client-drawn list pages: rows over the DAT's invisible row buttons. The Chat Filters, Log and Effects lists draw
    /// an ON/OFF ball per row; the Font Colors list draws each row's sample text in its colour.
    /// </summary>
    public enum StockUiListKind
    {
        None,
        ChatFilters,
        FontColors,
        /// <summary>The Log page's list (<c>conf11s</c>): ON = the chosen window shows the message type.</summary>
        LogRouting,
        /// <summary>The Effects page (<c>fxfilter</c>): ON = the effect is filtered out.</summary>
        Effects,
        /// <summary>
        /// The gamepad key-assignment list (#21, GordianXI's stand-in for retail's external Gamepad Config program): each
        /// row a function and its buttons; Confirm waits for the button to assign.
        /// </summary>
        GamepadAssign,

        /// <summary>The keyboard's key-assignment windows (<c>k1assign</c>, <c>k2assign</c>, #337): each row a function and its keys.</summary>
        KeyAssign,

        /// <summary>The Map window's Change Map lists (<c>arealist</c>, <c>maplist</c>, #23): areas, an area's zones, a zone's maps.</summary>
        MapAreas,

        /// <summary>The Status window's Currencies, Job Points and Alter Ego Points lists (#487): each row a name and its amount.</summary>
        StatusValues,

        /// <summary>A people list (<see cref="StockUiPeople"/>, #489 / #490): member lists, search results, friends, the blacklist.</summary>
        People,
    }

    /// <summary>
    /// One option of an event query: its number in the message's choice list (1-based, hidden ones counted) and its text.
    /// A greyed option is drawn in grey and Confirm on it does nothing (the Mog House exit menu's "Change floors.", #354).
    /// <paramref name="Runs"/> colour parts of the text (an item's name green, #1033); <paramref name="ItemId"/> is the item
    /// the option names (its first item tag), which the item info window describes while the cursor is on it (#1033).
    /// </summary>
    public readonly record struct StockUiQueryOption(int Number, string Text, bool Greyed = false, IReadOnlyList<ChatLogRun>? Runs = null,
        ushort ItemId = 0);

    /// <summary>
    /// Client text drawn beside a button's label, starting at layout <paramref name="X"/> from the frame's left edge, in
    /// <paramref name="Tint"/> (half-scale, 0x80 = the font's own colour) or the font's own colour when null. With
    /// <paramref name="Added"/> the glyphs are added to the window behind them, so their dark outline shows none and
    /// <paramref name="Tint"/> is what each glyph adds (the chat-mode list's, #1173). With <paramref name="Shell"/> the text
    /// is a linkshell's name and the item's icon goes first, drawn in <paramref name="ShellColor"/> (#1267).
    /// </summary>
    public readonly record struct StockUiSideText(string Text, float X, float Y = 0, UiColor? Tint = null, bool Added = false,
        StockUiLinkshellKind? Shell = null, ushort ShellColor = 0);

    /// <summary>
    /// Where the HUD drew an open menu on the last frame (its frame's top-left in screen pixels and the UI scale),
    /// for hit-testing the mouse against its buttons. Menus the HUD hides (covered by a later window) are not listed.
    /// </summary>
    public readonly record struct StockUiMenuPlacement(StockUiOpenMenu Menu, float X, float Y, float Scale);

    /// <summary>
    /// One stock menu window currently open: its DAT layout, the button under the cursor and its place in the stack.
    /// Instances are immutable to readers except the fields the controller updates (selection, markers, slider
    /// fills, list rows), which are replaced whole so the render thread can read them without a lock.
    /// </summary>
    public sealed partial class StockUiOpenMenu
    {
        private static readonly IReadOnlyDictionary<int, float> NoSliders = new Dictionary<int, float>();
        private HashSet<int>? _marked;

        private static readonly IReadOnlyDictionary<int, StockUiSideText> NoTexts = new Dictionary<int, StockUiSideText>();
        private HashSet<int>? _greyed;

        internal StockUiOpenMenu(UiMenuDefinition menu, StockUiOpenMenu? parent, IReadOnlyList<string> pageRing, string? message,
            int visibleRows = 0, StockUiListKind? listKind = null)
        {
            Menu = menu;
            Parent = parent;
            PageRing = pageRing;
            Message = message;
            StockUiConfigPages.TryGet(menu.Name, out var page);
            ConfigPage = page;
            ListKind = listKind ?? StockUiConfigPages.ListKindOf(menu.Name);
            VisibleRows = ListKind != StockUiListKind.None && StockUiConfigPages.VisibleRowsOf(ListKind) is > 0 and var rows ? rows : visibleRows;
        }

        /// <summary>The Log page's window (1 or 2) a category menu or list is for.</summary>
        public int LogWindow { get; internal set; } = 1;

        /// <summary>The Log page's category a list shows.</summary>
        public StockUiFontColorCategory LogCategory { get; init; }

        /// <summary>
        /// Text the client draws in the window's title band, for a window whose DAT frame has an empty band (the Log
        /// page's lists: "Log Settings (Window 1)", #1145).
        /// </summary>
        public string? ClientTitle { get; internal set; }

        /// <summary>
        /// Whether Up on the first row and Down on the last stay put rather than wrap: Chat Filters, Effects, the Log page's
        /// lists (#1145) and Search's area, zone and Unity lists (retail on local LSB, 2026-12-14, #1260).
        /// </summary>
        public bool StopsAtEnds => ListKind is StockUiListKind.ChatFilters or StockUiListKind.Effects or StockUiListKind.LogRouting
            || SearchList != StockUiSearchList.None;

        /// <summary>The Log page list's rows, parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiLogRow> LogRows { get; internal set; } = Array.Empty<StockUiLogRow>();

        /// <summary>Which client-drawn list this menu is, if any.</summary>
        public StockUiListKind ListKind { get; }

        /// <summary>The Font Colors list's category (Chat, For Self, For Others, System).</summary>
        public StockUiFontColorCategory FontColorCategory { get; init; }

        /// <summary>The Font Colors list's rows, parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiFontColorEntry> FontColorRows { get; internal set; } = Array.Empty<StockUiFontColorEntry>();

        /// <summary>
        /// Each Font Colors row's sample text and colour, parallel to <see cref="Rows"/>: the box above the list
        /// (<c>textcol2</c>) shows the selected row's.
        /// </summary>
        public IReadOnlyList<(string Text, UiColor Color)> FontColorSamples { get; internal set; } = Array.Empty<(string, UiColor)>();

        /// <summary>The sample the Font Colors box shows: the selected row's, if any.</summary>
        public (string Text, UiColor Color)? SelectedFontColorSample
        {
            get
            {
                int index = EntryIndex(SelectedButtonId);
                return index >= 0 && index < FontColorSamples.Count ? FontColorSamples[index] : null;
            }
        }

        /// <summary>Sample text the colour editor (<c>textcol3</c>) draws at its left in the colour being set; null elsewhere.</summary>
        public string? SampleText { get; internal set; }
        public UiColor SampleColor { get; internal set; }

        public UiMenuDefinition Menu { get; }
        public string Name => Menu.Name;
        public StockUiOpenMenu? Parent { get; }

        /// <summary>
        /// A window its parent already shows beside itself that + / Y pushes to take the cursor: the Items, storage, spell list
        /// and History options, Spoils Options, a macro's Button Edit and Line Edit. It is on screen before it is pushed and
        /// after it goes back, so it plays no opening or closing effect (#698, round 2 of the 2026-12-09 test).
        /// </summary>
        public bool IsShownCompanion => IsItemOptions || IsActionOptions || IsTreasureDone || IsSynthesisOptions
            || MacroView is StockUiMacroView.LineOptions or StockUiMacroView.ButtonOptions;

        /// <summary>
        /// A composed target command menu's rows (<see cref="StockUiCommandMenu"/>), indexed by ButtonId - 1; empty
        /// for DAT menus, whose entries come from <see cref="StockUiMenuEntries"/>.
        /// </summary>
        public IReadOnlyList<StockUiCommandRow> CommandRows { get; init; } = Array.Empty<StockUiCommandRow>();

        public bool IsCommandMenu => CommandRows.Count > 0;

        /// <summary>The target a command menu was opened on (null for other menus).</summary>
        public StockUiTargetContext? Target { get; init; }

        /// <summary>
        /// A frame image drawn in place of the frame's kind-0 shape references (a command menu's frame rebuilt for
        /// its row count); null for DAT windows.
        /// </summary>
        public UiImage? FrameImage { get; init; }

        /// <summary>
        /// Whether a button is drawn with its kind-4 alternate, the greyed look (Invite when you cannot invite; the
        /// chat modes without a linkshell or Unity). Confirm on it posts why instead of acting.
        /// </summary>
        public bool IsGreyed(int buttonId) => IsGreyedAt(buttonId, DateTime.UtcNow);

        /// <summary>
        /// Whether a button is greyed at <paramref name="utcNow"/>: always (<see cref="SetGreyed"/>), or until a time
        /// (<see cref="SetGreyedUntil"/>; Use on a worn enchanted item while its equip or reuse delay runs).
        /// </summary>
        public bool IsGreyedAt(int buttonId, DateTime utcNow) =>
            _greyed?.Contains(buttonId) == true || (_greyedUntil is { } until && until.ButtonId == buttonId && until.UtcTime > utcNow);

        internal void SetGreyed(HashSet<int>? greyed) => _greyed = greyed;

        private (int ButtonId, DateTime UtcTime)? _greyedUntil;

        /// <summary>Greys one button until <paramref name="utcTime"/>, when it is enabled again without reopening the menu.</summary>
        internal void SetGreyedUntil(int buttonId, DateTime utcTime) => _greyedUntil = (buttonId, utcTime);

        /// <summary>
        /// Client text drawn to the right of a button's label, keyed by ButtonId (the tell partner's name after the
        /// red arrow, "No Linkshell" / "No Unity" beside greyed chat modes).
        /// </summary>
        public IReadOnlyDictionary<int, StockUiSideText> SideTexts { get; internal set; } = NoTexts;

        /// <summary>The chat-mode list's tell candidates and which one the Tell row shows.</summary>
        public IReadOnlyList<string> TellCandidates { get; internal set; } = Array.Empty<string>();

        /// <summary>Whether the Tell row has been put on the command menu's target (once, when the list opens; #1066).</summary>
        internal bool TellTargetPlaced { get; set; }
        public int TellIndex { get; internal set; }

        /// <summary>ButtonId of the button under the cursor (0 when the menu has no selectable button).</summary>
        public int SelectedButtonId
        {
            get => _selectedButtonId;
            internal set
            {
                if (_selectedButtonId != value) ResetDescriptionPage(); // the item description starts on its first page
                _selectedButtonId = value;
                if (IsTradeWindow) NoteTradeSelection(value);
                if (Delivery is { } delivery && !StockUiDelivery.IsPanelButton(value)) delivery.GridSelection = value;
            }
        }

        private int _selectedButtonId;

        /// <summary>Menus this one flips between with left/right (the main menu's two pages); empty otherwise.</summary>
        public IReadOnlyList<string> PageRing { get; }

        /// <summary>Text the client draws inside the window (yes/no prompts); null for DAT-only windows.</summary>
        public string? Message { get; }

        /// <summary>The config page this menu draws, if it is one (<see cref="StockUiConfigPages"/>).</summary>
        public StockUiConfigPage? ConfigPage { get; }

        /// <summary>Whether this is the Chat Filters list (client-drawn rows over invisible hit buttons).</summary>
        public bool IsChatFilterList => ListKind == StockUiListKind.ChatFilters;

        /// <summary>Whether a button carries the "value in effect" marker (retail's red bar).</summary>
        public bool IsMarked(int buttonId) => _marked?.Contains(buttonId) == true;

        internal void SetMarks(HashSet<int>? marked) => _marked = marked;

        /// <summary>Fill fraction (0-1) of each slider button on a config page, keyed by ButtonId.</summary>
        public IReadOnlyDictionary<int, float> SliderFractions { get; internal set; } = NoSliders;

        /// <summary>Every entry of a list page (client-drawn text), in list order; empty for other menus.</summary>
        public IReadOnlyList<StockUiListRow> Rows { get; internal set; } = Array.Empty<StockUiListRow>();

        /// <summary>How many rows a list page shows at once (its row buttons); 0 for other menus.</summary>
        public int VisibleRows { get; }

        /// <summary>Index into <see cref="Rows"/> of the entry on the first visible row.</summary>
        public int FirstRow { get; internal set; }

        /// <summary>The entry a row button (1-based) shows.</summary>
        public int EntryIndex(int buttonId) => FirstRow + buttonId - 1;

        public bool CanScroll => VisibleRows > 0 && Rows.Count > VisibleRows;

        /// <summary>
        /// Smooth scrolling (retail slides the rows rather than jumping): the first-row value the list is scrolling
        /// away from and when the scroll started (Stopwatch ticks); the drawer interpolates towards <see cref="FirstRow"/>.
        /// </summary>
        public float ScrollFrom { get; internal set; }
        public long ScrollStartedAt { get; internal set; }

        /// <summary>Completes a prompt when set: true on Yes, false on No or cancel.</summary>
        internal TaskCompletionSource<bool>? Prompt { get; init; }

        /// <summary>Set when the menu was closed without an answer (Cancel, or closed from outside) rather than answered.</summary>
        internal bool Cancelled { get; set; }

        /// <summary>
        /// A window that stays open until its owner closes it (the dead character's home point window): Cancel does not
        /// close it and closing every menu leaves it, but the main menu can still open over it.
        /// </summary>
        public bool Pinned { get; init; }

        /// <summary>
        /// An event query the event won't let the player back out of (opcode 0x42, #1076): Cancel only buzzes (se4) and
        /// leaves it open, as retail does on Keturah's "Square your love?" (Bastok Mines event 546).
        /// </summary>
        public bool RefusesCancel { get; init; }

        /// <summary>
        /// Client text drawn after the frame's title at <see cref="TitleSuffixX"/> (layout px from the frame's left), read
        /// every frame (the dead window's time left); null for other windows.
        /// </summary>
        public Func<string?>? TitleSuffix { get; init; }
        public float TitleSuffixX { get; init; }

        public bool IsPrompt => Prompt != null;

        /// <summary>An event query's comment lines (the question), drawn above its options.</summary>
        public IReadOnlyList<string> Comments { get; internal set; } = Array.Empty<string>();

        /// <summary>An event query's options in row order (their numbers are the choice numbers reported to the script).</summary>
        public IReadOnlyList<StockUiQueryOption> QueryOptions { get; internal set; } = Array.Empty<StockUiQueryOption>();

        /// <summary>Receives an event query's answer: an option number, or 255 when cancelled.</summary>
        internal Action<int>? QueryCompleted { get; init; }

        public bool IsQuery => QueryCompleted != null;

        /// <summary>
        /// The item an event's item window shows (<see cref="StockUiMenuController.EventItemWindow"/>, opcode 0x93, #1033), or
        /// the synthesis result's (<see cref="StockUiMenuController.SynthesisResultWindow"/>, #1156); 0 on every other window.
        /// </summary>
        public ushort EventItem { get; init; }

        /// <summary>The number of the option a row button shows, or 0 past the end.</summary>
        public int QueryOptionNumber(int buttonId)
        {
            int index = EntryIndex(buttonId);
            return index >= 0 && index < QueryOptions.Count ? QueryOptions[index].Number : 0;
        }

        /// <summary>Whether the option a row button shows is greyed (Confirm on it does nothing).</summary>
        public bool IsQueryOptionGreyed(int buttonId)
        {
            int index = EntryIndex(buttonId);
            return index >= 0 && index < QueryOptions.Count && QueryOptions[index].Greyed;
        }

        /// <summary>Whether this is the shop's Buy / Sell window ("shopmain", the root of the shop windows).</summary>
        public bool IsShopMenu => Menu.Name.Equals(StockUiShop.MenuName, StringComparison.OrdinalIgnoreCase)
            || Menu.Name.Equals(StockUiGuildShop.MenuName, StringComparison.OrdinalIgnoreCase);

        /// <summary>The shop side a list or quantity prompt belongs to; null for other menus.</summary>
        public StockUiShopSide? ShopSide { get; init; }

        /// <summary>Whether this is a shop item list (the "shop" frame with client-drawn rows).</summary>
        public bool IsShopList => ShopSide != null && !IsQuantity && !IsShopConfirm;

        /// <summary>
        /// Whether this is a purchase's or a sale's last step, Buy / Cancel or Sell / Cancel (<see cref="StockUiShop.ConfirmBuyMenu"/>,
        /// #1011): it carries the row (<see cref="QuantityRow"/>), the count (<see cref="Quantity"/>) and the unit price.
        /// </summary>
        public bool IsShopConfirm { get; init; }

        /// <summary>
        /// Whether a Buy / Cancel or Sell / Cancel window is open over this shop list: the list keeps its row in orange and
        /// hides the "Current Gil" window (retail, local LSB 2026-12-10, #1011).
        /// </summary>
        public bool ShowsShopConfirm { get; internal set; }

        /// <summary>
        /// Whether this shop list's selected row is being bought or sold (a count or a Buy / Cancel window open over it): the
        /// list then has no cursor, and a row being sold (or bought from a guild) has an orange name (retail, local LSB 2026-12-10,
        /// #1010).
        /// </summary>
        public bool IsInTransaction => ShowsQuantity || ShowsShopConfirm;

        /// <summary>A shop list's rows (icon, name, price or count), parallel to <see cref="Rows"/>.</summary>
        public IReadOnlyList<StockUiShopRow> ShopRows { get; internal set; } = Array.Empty<StockUiShopRow>();

        /// <summary>The shop row under the cursor, if any.</summary>
        public StockUiShopRow? SelectedShopRow
        {
            get
            {
                int index = EntryIndex(SelectedButtonId);
                return index >= 0 && index < ShopRows.Count ? ShopRows[index] : null;
            }
        }

        /// <summary>The character's gil as of the last refresh (drawn in the "Current Gil" window).</summary>
        public uint Gil { get; internal set; }

        /// <summary>
        /// Whether a quantity prompt is open over this shop list: the prompt takes the gil window's place and draws
        /// the item info window itself, so the list leaves both out.
        /// </summary>
        public bool ShowsQuantity { get; internal set; }

        /// <summary>Item records for the rows' icons and descriptions (the controller's lookup).</summary>
        public Func<ushort, ItemRecord?>? ItemLookup { get; init; }

        /// <summary>Whether this is the shop's quantity prompt ("itemctrl"): Confirm buys or sells <see cref="Quantity"/>.</summary>
        public bool IsQuantity { get; init; }

        /// <summary>The row a quantity prompt is for.</summary>
        public StockUiShopRow QuantityRow { get; init; }

        /// <summary>The count chosen in a quantity prompt (1 to <see cref="QuantityMax"/>).</summary>
        public uint Quantity { get; internal set; }
        public uint QuantityMax { get; init; }

        /// <summary>
        /// The total the prompt prints after the count ("1 /12", the maintainer's capture 2026-09-28): the stack size
        /// when buying, the count held when selling.
        /// </summary>
        public uint QuantityTotal { get; init; }

        /// <summary>The unit price a quantity prompt shows: the shop's price when buying, the appraisal when selling.</summary>
        public uint UnitPrice { get; init; }

        public uint TotalPrice => Quantity * UnitPrice;

        /// <summary>
        /// The layout rectangle this window occupies (512 x 448 layout space): its frame, extended for a shop list
        /// by the gil and item info windows drawn under it (<see cref="StockUiShop.CompanionBottom"/>).
        /// </summary>
        public (int X, int Y, int Right, int Bottom) AuthoredBounds
        {
            get
            {
                var f = Menu.Frame;
                int right = f.X + f.Width, bottom = f.Y + f.Height;
                if (IsShopList)
                {
                    right = Math.Max(right, StockUiShop.CompanionRight);
                    bottom = Math.Max(bottom, StockUiShop.CompanionBottom);
                }
                // The Items list's options stand at the top right beside it, the Recycling Bin's inventory list right of the
                // bin, and the Equipment grid's stats side at its left and the storage's list at its right (retail captures
                // 2026-10-11).
                if (ItemListKind == StockUiItemListKind.Items) right = Math.Max(right, UiResourceLibrary.LayoutWidth - 16);
                // The crystal list and the synthesis grid leave the right of the screen empty (Crystal_Synthesis.png, the
                // video 2026-10-16): the Synthesis menu and main menu there are hidden (#330).
                if (ItemListKind == StockUiItemListKind.Crystals || IsSynthesisGrid) right = Math.Max(right, UiResourceLibrary.LayoutWidth - 16);
                // A trade window: the inventory beside it and (with a player) the partner's offer under it (#486).
                if (IsTradeWindow) return (f.X, f.Y, UiResourceLibrary.LayoutWidth - 16, Math.Max(bottom, StockUiTrade.PartnerY + f.Height));
                // A delivery window: its lower window, the inventory beside both and the gil under them (#1153).
                if (IsDeliveryWindow) return (f.X, f.Y, UiResourceLibrary.LayoutWidth - 16, StockUiJobChange.ListBottom);
                if (ItemListKind == StockUiItemListKind.RecycleBin) right = Math.Max(right, StockUiItems.RecycleInventoryX + f.Width);
                if (IsEquipment) return (Math.Min((int)f.X, 16), f.Y, UiResourceLibrary.LayoutWidth - 16, bottom);
                // A set's grid while it is edited: the storage's list beside it, and the options and set list gone (image-12).
                if (IsEquipSetGrid) return (f.X, f.Y, UiResourceLibrary.LayoutWidth - 16, bottom);
                return (f.X, f.Y, right, bottom);
            }
        }

        /// <summary>
        /// Whether this window, opened after <paramref name="other"/>, covers it: this window's bounds (with any
        /// companion windows) overlap the other's frame, both in 512 x 448 layout space. The HUD then leaves the
        /// earlier window out, as retail replaces a parent whose corner a later window takes.
        /// </summary>
        public bool OverlapsAuthored(StockUiOpenMenu other)
        {
            // An Auction House list under a bid's Yes / No keeps its item info and "Current Gil" drawn (image-27), and the sell list
            // stays drawn with the item under it while a sale's fee or "Place ... ?" question is up (retail on local LSB,
            // 2026-12-10, #948).
            if (other.AuctionBidConfirm || other.AuctionSaleConfirm) return false;
            // A shop list stays drawn under its Buy / Cancel window, which stands where the Buy / Sell window was (#1011).
            if (IsShopConfirm && other.IsShopList) return false;
            // A set's options lie 17 px over the Equipment Sets list's frame, and the list stays drawn beside them (#385, retail
            // capture 2026-11-08; round 1 of 2026-11-12: the list went away while the options were open).
            if (IsEquipSetOptions && other.IsEquipSetList) return false;
            // Cast Lot / Pass lies over the Treasure Pool list's right part, and the list stays drawn under it (#1080).
            if (TreasureActionSlot != null && other.IsTreasureList) return false;
            // The Equipment list and its item info window stay drawn beside the storage choice (#1091, retail on local LSB 2026-12-11).
            if (IsEquipStorageMenu && other.ItemListKind == StockUiItemListKind.Equipment) return false;
            // Auto's Yes / No touches the options' bottom edge, and the options stay drawn over it (retail on local LSB,
            // 2026-12-11, #1090).
            if (IsSortConfirm && other.IsItemOptions) return false;
            var a = AuthoredBounds;
            var b = other.Menu.Frame;
            return a.X < b.X + b.Width && b.X < a.Right && a.Y < b.Y + b.Height && b.Y < a.Bottom;
        }

        /// <summary>The selected button, if any.</summary>
        public UiMenuButton? SelectedButton => Menu.FindButton(SelectedButtonId);
    }

    /// <summary>
    /// The stock menu system: a stack of open DAT menus (Section 0x30) driven by the logical input actions.
    /// <para>
    /// <see cref="InputAction.OpenMenu"/> opens the main "Commands" menu (and turns its page while it is open); the
    /// menu navigation actions move the cursor
    /// along each button's authored navigation links (with key repeat), left/right on a link that points back at the
    /// button flips the main menu's pages, <see cref="InputAction.Confirm"/> activates the selected entry
    /// (<see cref="StockUiMenuEntries"/>) and <see cref="InputAction.Cancel"/> closes the top window. Menus that
    /// need a decision call <see cref="PromptYesNoAsync"/>. The controller is UI-agnostic: the HUD draws the stack
    /// from <see cref="OpenMenus"/> and the locomotion controller feeds it input each tick.
    /// </para>
    /// <para>
    /// Config pages (<see cref="StockUiConfigPages"/>) read and write <see cref="Settings"/>: confirm on an option
    /// selects it (the value in effect is marked), left/right on a slider move it by its step, and the Chat Filters
    /// list toggles a filter per row across its pages. Window Type and Party Icon Display live on the layout and go
    /// through the delegates below.
    /// </para>
    /// The retail client remembers the cursor position of each menu; so does this controller (per menu name).
    /// </summary>
    public sealed partial class StockUiMenuController
    {
        /// <summary>Delay before a held direction starts repeating, then the interval between repeats.</summary>
        public static readonly TimeSpan RepeatDelay = TimeSpan.FromSeconds(0.4);
        public static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(0.09);

        private readonly object _sync = new();
        private volatile StockUiOpenMenu[] _open = Array.Empty<StockUiOpenMenu>();
        private readonly Dictionary<string, int> _lastSelection = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _lastPage = new(StringComparer.OrdinalIgnoreCase);
        private string _mainMenuPage = StockUiMenuEntries.MainMenu;
        private volatile UiResourceLibrary? _library;
        private StockUiSettings _settings = new();

        private readonly TimeSpan?[] _repeat = new TimeSpan?[4];
        private volatile StockUiInputHold? _inputHold;
        private readonly List<(StockUiOpenMenu Menu, InputAction Action)> _heldInput = new();

        /// <summary>
        /// The top window's input hold while it opens (#698), set by the HUD each frame from the window effect; null when the top
        /// window is not opening or the effect is off. Confirm and the arrows pressed on that window wait until the hold ends and
        /// then act in the order pressed, as retail's do (<see cref="StockUiWindowEffect.InputHoldFrames"/>).
        /// </summary>
        public void SetInputHold(StockUiInputHold? hold) => _inputHold = hold;

        /// <summary>The clock the input hold is read against, in Stopwatch seconds (tests set it).</summary>
        internal Func<double> HoldClock { get; set; } = () => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        /// <summary>Whether Confirm and the arrows on the top window wait (it is opening: <see cref="SetInputHold"/>).</summary>
        private bool OpeningHoldsInput() => _inputHold is { } hold && ReferenceEquals(hold.Top, Top) && HoldClock() < hold.HeldUntil;

        /// <summary>Queues the Confirm and arrow presses made on the opening top window.</summary>
        private void HoldInput(InputState input, ReadOnlySpan<InputAction> directions)
        {
            if (Top is not { } top) return;
            if (input.WasActionTriggered(InputAction.Confirm)) _heldInput.Add((top, InputAction.Confirm));
            for (int i = 0; i < directions.Length; i++)
            {
                if (!input.WasActionTriggered(directions[i])) continue;
                _heldInput.Add((top, directions[i]));
                // A direction still held when the hold ends repeats after the usual delay, not at once.
                _repeat[i] = RepeatDelay;
            }
        }

        /// <summary>
        /// Acts on the presses held during an opening, in order, once it has reached the hold's end (retail plays se2 then).
        /// Presses made on a window that is no longer the top (closed, or replaced by what an earlier press opened) are dropped.
        /// </summary>
        private void ReplayHeldInput()
        {
            while (_heldInput.Count > 0 && !OpeningHoldsInput())
            {
                var (menu, action) = _heldInput[0];
                _heldInput.RemoveAt(0);
                if (!ReferenceEquals(menu, Top))
                {
                    _heldInput.Clear();
                    return;
                }
                if (action == InputAction.Confirm) ConfirmWithCue();
                else MoveWithCue(action);
            }
        }

        public StockUiMenuController()
        {
            _settings.Synchronized += OnSettingsSynchronized;
            _settings.FontColorsChanged += OnFontColorsChanged;
        }

        /// <summary>The menu layouts; navigation needs it. Set by the HUD once the UI resources have loaded.</summary>
        public UiResourceLibrary? Library
        {
            get => _library;
            set => _library = value;
        }

        /// <summary>
        /// The config row table's text by index (ROM/165/74, <c>DMsgCategory.MenuConfigRows</c>), for the list pages'
        /// rows; set by the HUD once the resources are known. Without it the pages use their English fallbacks.
        /// </summary>
        public Func<int, string?>? ConfigRowText { get; set; }

        /// <summary>The config-menu settings the pages show and edit (the character's, once the session knows it).</summary>
        public StockUiSettings Settings
        {
            get => _settings;
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                if (ReferenceEquals(_settings, value)) return;
                _settings.Synchronized -= OnSettingsSynchronized;
                _settings.FontColorsChanged -= OnFontColorsChanged;
                _settings = value;
                _settings.Synchronized += OnSettingsSynchronized;
                _settings.FontColorsChanged += OnFontColorsChanged;
                RefreshAll();
            }
        }

        /// <summary>The open menus from the root (the first opened) to the top (the one taking input).</summary>
        public IReadOnlyList<StockUiOpenMenu> OpenMenus => _open;

        public bool IsOpen => _open.Length > 0;

        /// <summary>
        /// Whether a window past the main menu and the target command menu is open, which makes retail refuse <c>/equip</c>
        /// with "You must close the currently open window to use that command." (retail on local LSB, 2026-12-13, #1089: refused
        /// over the Items list and its Use / Drop window, the Status list, the Equipment window and the command menu's Items;
        /// carried out with the main menu or the command menu alone open).
        /// </summary>
        public bool HasWindowOpen
        {
            get
            {
                foreach (var menu in _open)
                {
                    if (menu is not ({ IsCommandMenu: true } or { Name: StockUiMenuEntries.MainMenu or StockUiMenuEntries.MainMenuPage2 })) return true;
                }
                return false;
            }
        }

        /// <summary>
        /// Whether a selection of the log, the status icons or the full-screen log has the keys: no menu, sub-target cursor
        /// (<paramref name="subTargeting"/>) or Mog House layout has taken them, the engaged target command menu alone
        /// excepted (#339 round 4: retail lets you read back and cancel a buff mid-fight). <paramref name="menus"/> is null
        /// while the menus are hidden. The input and the selected log's help bar and pointer (#1083) both follow it.
        /// </summary>
        public static bool LeaveSelectionTheKeys(StockUiMenuController? menus, bool subTargeting)
        {
            bool menuOpen = (menus?.IsOpen ?? false) || subTargeting || (menus?.MogHouseLayout.Active ?? false);
            return !menuOpen || (menus is { OpenMenus.Count: 1 } && menus.Top is { IsCommandMenu: true } && !subTargeting);
        }

        public StockUiOpenMenu? Top
        {
            get
            {
                var open = _open;
                return open.Length > 0 ? open[^1] : null;
            }
        }

        /// <summary>Raised after the stack or a selection changes (on the input thread).</summary>
        public event Action? Changed;

        /// <summary>A client message for the log window (entries without a window, the current time).</summary>
        public event Action<string>? NoticePosted;

        /// <summary>
        /// A client message for the log in the Standard battle messages colour, as retail prints an action list's "You must wait
        /// longer to use that spell." (#1068).
        /// </summary>
        public event Action<string>? SystemPosted;

        /// <summary>A line in the log's system text in the Basic system messages row, as the server's answers to <c>/sea</c> print (the Search menu's result count, #1147, #1358).</summary>
        public event Action<string>? ReplyPosted;

        /// <summary>A notice drawn in a colour of its own (a search comment in its type's colour, #490).</summary>
        public event Action<string, UiColor>? TintedNoticePosted;

        /// <summary>Posts a client message to the log, as the menus' own notices are (used by windows driven from outside, like the dead window).</summary>
        public void PostNotice(string message) => NoticePosted?.Invoke(message);

        /// <summary>Posts a client message to the log in the error colour (the attack key's "Cannot attack target.", #739).</summary>
        public void PostError(string message) => ErrorPosted?.Invoke(message);

        /// <summary>Posts a client message to the log in the echo colour (talking to an NPC out of range, "Target out of range.", #955).</summary>
        public void PostEcho(string message) => EchoPosted?.Invoke(message);

        /// <summary>Posts a notice drawn in its own colour.</summary>
        public void PostTinted(string message, UiColor tint) => TintedNoticePosted?.Invoke(message, tint);

        /// <summary>
        /// A system sound the stock UI calls for: the menus' keyboard / gamepad input (cursor, select, cancel, open, page),
        /// and the cues others raise through <see cref="RaiseSoundCue"/>.
        /// </summary>
        public event Action<StockUiSoundCue>? SoundCue;

        /// <summary>
        /// Raises a system sound for stock UI input handled outside the menus: Confirm on a target (#705) and on an
        /// event's message page (#706).
        /// </summary>
        public void RaiseSoundCue(StockUiSoundCue cue) => SoundCue?.Invoke(cue);

        /// <summary>
        /// Cancel (the key, or a right click over a menu): closes the top window with the cancel sound. A pinned window stays, and
        /// so does the command menu while fighting (the maintainer's round 1 note, 2026-10-12). An event query that refuses Cancel
        /// stays too, with the buzz (<see cref="StockUiOpenMenu.RefusesCancel"/>, #1076).
        /// </summary>
        private void CancelWithCue()
        {
            if (Top is { Pinned: true }) return;
            if (Top is { RefusesCancel: true })
            {
                SoundCue?.Invoke(StockUiSoundCue.Unavailable);
                return;
            }
            if (_open.Length == 1 && Top is { IsCommandMenu: true } && InCombat?.Invoke() == true) return;
            CloseTop();
            // Retail plays se3, not "Close Menu" (se15), when Cancel closes the main or the command menu (#705), and for a right
            // click (#1075).
            SoundCue?.Invoke(StockUiSoundCue.MenuCancel);
        }

        /// <summary>
        /// Confirm (the key, or a left click on an entry): activates the selected entry with the selection sound, or only the
        /// buzz when it is refused (retail se4: a shop row you cannot take, #1012; an action the list refuses, #1072).
        /// </summary>
        private void ConfirmWithCue()
        {
            SoundCue?.Invoke(RefusesConfirm() ? StockUiSoundCue.Unavailable : StockUiSoundCue.Select);
            Activate();
        }

        /// <summary>
        /// Moves the cursor and cues the cursor sound when the selection (or a slider / count) changed, or the menu-open sound
        /// when it turned the main menu's page (retail, #1074). Left out of the chat modes plays nothing: retail recorded on
        /// local LSB, 2026-12-14, had neither the cursor nor the cancel sound there, where Escape out of them played the cancel
        /// sound (#1173).
        /// </summary>
        private void MoveWithCue(InputAction direction)
        {
            if (direction == InputAction.MenuLeft && LeavesChatModes())
            {
                Move(direction);
                return;
            }
            bool moved = false;
            Action onChanged = () => moved = true;
            var before = Top;
            Changed += onChanged;
            try
            {
                Move(direction);
            }
            finally
            {
                Changed -= onChanged;
            }
            if (moved) SoundCue?.Invoke(TurnedPage(before, Top) ? StockUiSoundCue.MainMenuOpen : StockUiSoundCue.CursorMove);
        }

        /// <summary>Whether <paramref name="after"/> is another page of <paramref name="before"/>'s ring (<see cref="FlipPage"/>).</summary>
        private static bool TurnedPage(StockUiOpenMenu? before, StockUiOpenMenu? after) =>
            before is { PageRing.Count: > 1 } && after != null && !ReferenceEquals(before, after) && ReferenceEquals(before.PageRing, after.PageRing);

        /// <summary>Whether the character is engaged: the target command menu cannot be cancelled then.</summary>
        public Func<bool>? InCombat { get; set; }

        /// <summary>Whether the character is riding a mount: the Mount list refuses its rows then (<see cref="RowRefusal"/>).</summary>
        public Func<bool>? Mounted { get; set; }

        /// <summary>
        /// The text of the key / button hint the windows with a baked "+ : ..." hint show (#360), from the device in use and
        /// the user's mapping (<see cref="StockUiButtonHints.Label"/>); null keeps the DAT's own glyph.
        /// </summary>
        public Func<StockUiHint>? HintLabel { get; set; }

        /// <summary>Called after the player confirms "Log out?"; the argument is true for Shut Down.</summary>
        public Func<bool, Task>? LogoutRequested { get; set; }

        /// <summary>
        /// Whether the character is unconscious (<c>LocalPlayerState.IsDead</c>). While it is, the main menu and its
        /// keyboard shortcuts open nothing (#843): retail under Ashita on LSB after <c>!hp 0</c>, 2026-12-07, opens no
        /// window for the menu key or Ctrl+I, E, M, J and W, which all open theirs once the character is raised. So the
        /// menu's Log Out cannot get round the refused <c>/logout</c>.
        /// </summary>
        public Func<bool> IsUnconscious { get; set; } = () => false;

        /// <summary>
        /// Whether an event holds the character (<c>PlayerActionService.IsInEvent</c>). While it does, the main menu and its
        /// keyboard shortcuts open nothing and the macro palettes stay down (#1166): retail under Ashita on LSB, 2026-12-12,
        /// the moogle's welcome (event 30000) in Bastok's Mog House, opened nothing for the menu key, Ctrl+I, E, M or a held
        /// Ctrl / Alt at a plain line, at a choice or at "Are you sure?", and the main menu after the event ended. What the
        /// menu would send there the server refuses ("Invalid state: InEvent").
        /// </summary>
        public Func<bool> IsInEvent { get; set; } = () => false;

        /// <summary>
        /// Whether the menu key and the menu shortcuts open nothing: the character is unconscious (<see cref="IsUnconscious"/>,
        /// #843) or an event holds it (<see cref="IsInEvent"/>, #1166).
        /// </summary>
        public bool MenusHeld => IsUnconscious() || IsInEvent();

        /// <summary>
        /// The session's Vana'diel clock (<see cref="WorldState.Clock"/>) for the "Current Time" entry; without one the
        /// entry reads the local clock.
        /// </summary>
        public VanaClock? Clock { get; set; }

        /// <summary>The window skin currently in effect (1-8), for the Windows config page's marker.</summary>
        public Func<int>? CurrentWindowSkin { get; set; }

        /// <summary>Applies a window skin (1-8) chosen on the Windows config page.</summary>
        public Action<int>? WindowSkinSelected { get; set; }

        /// <summary>Whether party status icons are shown, for the Misc. 3 page's marker.</summary>
        public Func<bool>? CurrentPartyIcons { get; set; }

        /// <summary>Applies the Misc. 3 page's "Party Icon Display" choice.</summary>
        public Action<bool>? PartyIconsSelected { get; set; }

        /// <summary>Sets the default chat mode picked in the chat-mode list (as <c>/chatmode</c> does).</summary>
        public Action<ChatInputMode>? ChatModeSelected { get; set; }

        /// <summary>The last tell partner's name (shown after Tell's red arrow; empty when there is none).</summary>
        public Func<string>? TellTarget { get; set; }

        /// <summary>
        /// The names the Tell row cycles through with left/right (retail offers the last tell partner and the
        /// players around you, yourself included); the one shown is taken on Confirm.
        /// </summary>
        public Func<IReadOnlyList<string>>? TellCandidates { get; set; }

        /// <summary>Makes a name the tell partner (Confirm on the Tell row).</summary>
        public Action<string>? TellTargetSelected { get; set; }

        /// <summary>
        /// Opens the input line with "/tell &lt;name&gt; " typed (the command menu's Chat on yourself or another player, #1066).
        /// </summary>
        public Action<string>? TellOpened { get; set; }

        /// <summary>Whether a linkshell (1 or 2) is equipped; without one its chat mode is greyed "No Linkshell".</summary>
        public Func<int, bool>? HasLinkshell { get; set; }

        /// <summary>
        /// The character's Unity leader (1-11, S2C 0x061's unity_info), 0 outside a Unity: then its chat mode is greyed "No Unity".
        /// </summary>
        public Func<int>? UnityLeader { get; set; }

        /// <summary>
        /// Runs a command menu action on the target the menu was opened for (Attack, Disengage, Invite, Check); a
        /// warning or error result is posted to the log.
        /// </summary>
        public Func<StockUiMenuCommand, StockUiTargetContext, Task<PlayerActionResult>>? TargetCommand { get; set; }

        /// <summary>The session's inventory: the shop's items, the appraisal, the character's items and gil.</summary>
        public InventoryState? Inventory { get; set; }

        /// <summary>Item records (name, stack size, icon, description); without one names come from the item DATs alone.</summary>
        public Func<ushort, ItemRecord?>? ItemLookup { get; set; }

        /// <summary>The dead window's "Back to Home Point" was confirmed (<see cref="StockUiDeathMenu"/> asks and answers).</summary>
        public Action? HomePointSelected { get; set; }

        /// <summary>Sends C2S 0x083 (count, ShopNo, shop slot).</summary>
        public Func<uint, ushort, ushort, Task>? ShopBuy { get; set; }

        /// <summary>Sends C2S 0x084 (count, item id, inventory slot): the appraisal request, and the count before a sale.</summary>
        public Func<uint, ushort, byte, Task>? ShopAppraise { get; set; }

        /// <summary>Sends C2S 0x085 (SellFlag 1): completes the appraised sale.</summary>
        public Func<Task>? ShopSellConfirm { get; set; }

        #region Opening and closing

        /// <summary>
        /// Opens the target command menu (<see cref="StockUiCommandMenu"/>) composed for a target, when no menu is
        /// open; false when the target's kind has no menu or the UI resources are not loaded.
        /// </summary>
        public bool OpenCommandMenu(in StockUiTargetContext context)
        {
            var rows = StockUiCommandMenu.Compose(context);
            if (rows.Count == 0) return false;
            var library = _library;
            if (library == null) return false;
            lock (_sync)
            {
                if (_open.Length > 0) return false;
                var definition = StockUiCommandMenu.Build(library, rows, out var frameImage);
                if (definition == null)
                {
                    GordianLog.Warn(LogCategories.Ui, $"Stock menu '{StockUiCommandMenu.Template}' is not available.");
                    return false;
                }
                var menu = new StockUiOpenMenu(definition, null, Array.Empty<string>(), null)
                {
                    CommandRows = rows,
                    Target = context,
                    FrameImage = frameImage,
                };
                var greyed = new HashSet<int>();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Greyed) greyed.Add(i + 1);
                }
                menu.SetGreyed(greyed.Count > 0 ? greyed : null);
                // The cursor starts on the top entry every time (the maintainer's round 2 note, 2026-10-12: retail does not
                // remember it).
                menu.SelectedButtonId = FirstSelectable(definition);

                _open = new[] { menu };
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>The target the open command menu is for, if the root menu is one.</summary>
        public StockUiTargetContext? CommandMenuTarget
        {
            get
            {
                var open = _open;
                return open.Length > 0 ? open[0].Target : null;
            }
        }

        /// <summary>
        /// Closes the command menu and everything opened from it (the target changed or went away). A player trade window
        /// over it stays open until the trade ends, and the command menu closes with it (#756).
        /// </summary>
        public void CloseCommandMenu()
        {
            if (CommandMenuTarget == null) return;
            if (TradeWindow is { IsNpcTrade: false })
            {
                _closeMenusAfterTrade = true;
                return;
            }
            CloseAll();
        }

        /// <summary>
        /// Opens the main menu on the page it was last on; false when the UI resources are not loaded, the character is
        /// unconscious (#843) or an event holds it (#1166, <see cref="MenusHeld"/>).
        /// </summary>
        public bool OpenMainMenu()
        {
            if (MenusHeld) return false;
            lock (_sync)
            {
                // The main menu opens over the target command menu (the maintainer's round 1 note, 2026-10-12).
                if (_open.Length > 0 && !(_open.Length == 1 && (_open[0].Pinned || _open[0].IsCommandMenu))) return true;
                return Push(_mainMenuPage, null, StockUiMenuEntries.MainMenuPages, null, null) != null;
            }
        }

        public void ToggleMainMenu()
        {
            if (IsOpen) CloseAll();
            else OpenMainMenu();
        }

        /// <summary>Opens a DAT menu by name on top of the stack; false when it does not exist.</summary>
        public bool Open(string menuName)
        {
            lock (_sync) return Push(menuName, Top, Array.Empty<string>(), null, null) != null;
        }

        /// <summary>Closes the top menu (a prompt closes as "No").</summary>
        public void CloseTop()
        {
            // On a trade window or the synthesis grid the key only moves the cursor to Cancel (#756, #1156).
            if (TryMoveToCancel(m => m.IsTradeWindow, StockUiTrade.CancelButton)
                || TryMoveToCancel(m => m.IsSynthesisGrid, StockUiSynthesis.CancelButton)) return;
            if (TryCancelDelivery() || TryEndNamingColor()) return;
            StockUiOpenMenu? closed;
            lock (_sync)
            {
                if (_open.Length == 0) return;
                closed = _open[^1];
                if (closed.Pinned || closed.RefusesCancel) return;
                if (CancelItemMode(closed))
                {
                    closed = null;
                }
                else
                {
                    Remember(closed);
                    _open = _open[..^1];
                    // Cancel on the History list leaves History: its grid goes with it (#330).
                    if (closed.ItemListKind == StockUiItemListKind.SynthesisHistory && _open.Length > 0 && ReferenceEquals(_open[^1], closed.Parent)
                        && closed.Parent is { IsSynthesisHistory: true }) _open = _open[..^1];
                    // Cancel on a sale's Price Set closes the Price History opened with it (#90).
                    if (closed.AuctionView == StockUiAuctionView.Price && _open.Length > 0 && ReferenceEquals(_open[^1], closed.Parent)
                        && closed.Parent is { AuctionForSale: true }) _open = _open[..^1];
                }
            }
            if (closed == null)
            {
                // Cancel in the Items list's Manual sort leaves the mode; the list stays.
                Changed?.Invoke();
                return;
            }
            closed.Cancelled = true;
            closed.Prompt?.TrySetResult(false);
            closed.QueryCompleted?.Invoke(255);
            if (IsFontColorEditor(closed)) _fontColorEditing = null;
            if (closed.IsQuantity && closed.Parent is { } list) list.ShowsQuantity = false;
            if (closed.IsShopConfirm && closed.Parent is { } shopList) shopList.ShowsShopConfirm = false;
            if (closed.BlueMagicView == StockUiBlueMagicView.Learned && closed.Parent is { } slots) slots.BlueLearnedOpen = false;
            if (closed.IsShopList) lock (_sync) _confirmPending = null;
            // Cancel on Price History / Bid / Sort scrolls the chosen row to the list's top (#946).
            if (closed.Name.Equals(StockUiAuction.ItemMenu, StringComparison.OrdinalIgnoreCase) && closed.Parent is { IsAuctionList: true } auctionList
                && ReferenceEquals(Top, auctionList)) lock (_sync) ScrollChosenRowToTop(auctionList);
            if (closed.IsShopMenu) EndShopSession();
            Changed?.Invoke();
        }

        /// <summary>
        /// The cancel key on a window that keeps it open: the cursor moves to the window's Cancel button and a second press does
        /// nothing; Confirm on the button cancels. The trade window (retail on local LSB, 2026-12-03, #756: a second Escape left
        /// it open and sent nothing) and the synthesis grid (2026-12-12, #1156). False when the top window is not one.
        /// </summary>
        private bool TryMoveToCancel(Func<StockUiOpenMenu, bool> isWindow, int cancelButton)
        {
            if (Top is not { } top || !isWindow(top)) return false;
            if (top.SelectedButtonId == cancelButton) return true;
            lock (_sync) top.SelectedButtonId = cancelButton;
            Changed?.Invoke();
            return true;
        }

        /// <summary>Closes every menu (prompts close as "No") except a <see cref="StockUiOpenMenu.Pinned"/> root.</summary>
        public void CloseAll()
        {
            StockUiOpenMenu[] closed;
            lock (_sync)
            {
                int keep = _open.Length > 0 && _open[0].Pinned ? 1 : 0;
                if (_open.Length <= keep) return;
                closed = _open[keep..];
                foreach (var menu in closed) Remember(menu);
                _open = _open[..keep];
            }
            bool shop = false;
            foreach (var menu in closed)
            {
                menu.Cancelled = true;
                menu.Prompt?.TrySetResult(false);
                menu.QueryCompleted?.Invoke(255);
                shop |= menu.IsShopMenu;
            }
            if (shop) EndShopSession();
            Changed?.Invoke();
        }

        /// <summary>
        /// Asks a yes/no question with the stock prompt window ("comyn" with a message, the bare "yesno" list without
        /// one) and completes with the answer; cancelling answers No. Fails with false when the UI is not loaded.
        /// </summary>
        public Task<bool> PromptYesNoAsync(string? message = null, bool defaultYes = true)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            StockUiOpenMenu? prompt;
            lock (_sync)
            {
                string name = string.IsNullOrEmpty(message) ? StockUiMenuEntries.YesNoMenu : StockUiMenuEntries.MessageYesNoMenu;
                prompt = Push(name, Top, Array.Empty<string>(), message, tcs);
                if (prompt != null) prompt.SelectedButtonId = defaultYes ? 1 : 2;
            }
            if (prompt == null) tcs.TrySetResult(false);
            else Changed?.Invoke();
            return tcs.Task;
        }

        /// <summary>
        /// Asks a yes/no question with the stock prompt window ("comyn") and reports the answer through
        /// <paramref name="answered"/>: true on Yes, false on No, null when the prompt was cancelled or closed without
        /// an answer. Returns the open prompt (for <see cref="CloseMenu"/>), or null when the UI is not loaded.
        /// </summary>
        public StockUiOpenMenu? OpenYesNo(string message, bool defaultYes, Action<bool?> answered) =>
            OpenYesNoWindow(StockUiMenuEntries.MessageYesNoMenu, message, defaultYes, answered);

        /// <summary>
        /// As <see cref="OpenYesNo"/>, in a DAT window of its own whose frame carries the question and whose buttons 1 and 2
        /// are Yes and No (the Raise window, <c>resynus</c>, #1023); <paramref name="message"/> is null for such a window.
        /// </summary>
        public StockUiOpenMenu? OpenYesNoWindow(string menuName, string? message, bool defaultYes, Action<bool?> answered)
        {
            ArgumentNullException.ThrowIfNull(answered);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            StockUiOpenMenu? prompt;
            lock (_sync)
            {
                prompt = Push(menuName, Top, Array.Empty<string>(), message, tcs);
                if (prompt != null) prompt.SelectedButtonId = defaultYes ? 1 : 2;
            }
            if (prompt == null) return null;
            var menu = prompt;
            _ = tcs.Task.ContinueWith(t => answered(menu.Cancelled ? null : t.Result), TaskScheduler.Default);
            Changed?.Invoke();
            return prompt;
        }

        /// <summary>
        /// Opens a <see cref="StockUiOpenMenu.Pinned"/> DAT window as the root, closing whatever was open (prompts
        /// answer No): it stays until <see cref="CloseMenu"/>. Returns it, or null when the UI is not loaded.
        /// </summary>
        public StockUiOpenMenu? OpenPinned(string menuName, Func<string?>? titleSuffix = null, float titleSuffixX = 0)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(menuName, out var definition)) return null;
            StockUiOpenMenu[] closed;
            var menu = new StockUiOpenMenu(definition, null, Array.Empty<string>(), null)
            {
                Pinned = true,
                TitleSuffix = titleSuffix,
                TitleSuffixX = titleSuffixX,
            };
            menu.SelectedButtonId = FirstSelectable(definition);
            lock (_sync)
            {
                closed = _open;
                foreach (var m in closed) Remember(m);
                _open = new[] { menu };
            }
            bool shop = false;
            foreach (var m in closed)
            {
                m.Cancelled = true;
                m.Prompt?.TrySetResult(false);
                m.QueryCompleted?.Invoke(255);
                shop |= m.IsShopMenu;
            }
            if (shop) EndShopSession();
            Changed?.Invoke();
            return menu;
        }

        /// <summary>
        /// Closes one menu and every window opened over it, whatever kind it is (a pinned window included); prompts
        /// among them close unanswered. Does nothing when the menu is no longer open.
        /// </summary>
        public void CloseMenu(StockUiOpenMenu menu)
        {
            StockUiOpenMenu[] closed;
            lock (_sync)
            {
                int index = Array.IndexOf(_open, menu);
                if (index < 0) return;
                closed = _open[index..];
                foreach (var m in closed) Remember(m);
                _open = _open[..index];
            }
            bool shop = false;
            foreach (var m in closed)
            {
                m.Cancelled = true;
                m.Prompt?.TrySetResult(false);
                m.QueryCompleted?.Invoke(255);
                shop |= m.IsShopMenu;
            }
            if (shop) EndShopSession();
            Changed?.Invoke();
        }

        /// <summary>The DAT window an event query is built from (bottom-left, three invisible 20 px rows authored).</summary>
        public const string QueryMenu = "query";

        /// <summary>
        /// Rows an event query shows at once before it scrolls: the DAT's three. A retail recording (2026-09-28) shows the
        /// home point menu's four options in the authored 366 x 88 window, three at a time with a scrollbar.
        /// </summary>
        public const int QueryMaxRows = 3;

        /// <summary>The first comment line sits at y 8 and the rows follow from y 28 at the DAT's 20 px pitch (recording 2026-09-28).</summary>
        private const int QueryRowPitch = 20, QueryFirstRowY = 28, QueryCommentPitch = 16, QueryRowX = 28, QueryRowRightPad = 16;

        /// <summary>
        /// Opens an event query (opcode 0x24): a window built from the "query" DAT frame with one row per shown
        /// option (up to <paramref name="maxRows"/>, by default <see cref="QueryMaxRows"/>, then scrolling) under the comment
        /// lines; with one comment and three rows it is the authored 366 x 88 window. Fewer options keep the three rows' height:
        /// retail's two-option "Are you sure?" in the Mog House tutorial (event 30000) is 88 px tall, its third row empty
        /// (retail on local LSB, UI 1:1, 2026-12-13, #1175). Confirm answers with
        /// the option's number, Cancel with 255, through <paramref name="completed"/>; with <paramref name="refusesCancel"/>
        /// Cancel only buzzes (<see cref="StockUiOpenMenu.RefusesCancel"/>). Returns the open menu, or null when the UI is
        /// not loaded (the caller then treats the query as cancelled).
        /// </summary>
        public StockUiOpenMenu? OpenQuery(IReadOnlyList<string> comments, IReadOnlyList<StockUiQueryOption> options, int cursorIndex, Action<int> completed,
            int maxRows = QueryMaxRows, bool refusesCancel = false)
        {
            var library = _library;
            if (library == null || options.Count == 0 || !library.TryGetMenu(QueryMenu, out var template)) return null;
            int visible = Math.Min(options.Count, Math.Max(1, maxRows));
            var rowTemplate = template.FindButton(1) ?? new UiMenuButton { X = QueryRowX, Y = 28, Width = 132, Height = 16 };
            int top = QueryFirstRowY + Math.Max(0, comments.Count - 1) * QueryCommentPitch;
            var buttons = new List<UiMenuButton>(visible);
            for (int i = 0; i < visible; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)(i + 1),
                    X = rowTemplate.X,
                    Y = (short)(top + i * QueryRowPitch),
                    Width = (short)(template.Frame.Width - rowTemplate.X - QueryRowRightPad),
                    Height = rowTemplate.Height,
                    NavUp = (sbyte)(i == 0 ? visible + 1 : i),
                    NavDown = (sbyte)(i + 2),
                    NavLeft = (sbyte)(i + 1),
                    NavRight = (sbyte)(i + 1),
                    Shapes = rowTemplate.Shapes,
                });
            }
            var frame = new UiMenuFrame
            {
                X = template.Frame.X,
                Y = template.Frame.Y,
                Width = template.Frame.Width,
                Height = (short)(top + Math.Max(visible, QueryMaxRows) * QueryRowPitch),
                // The background image is authored for the template's height; the window stretches it to the rows shown.
                AuthoredHeight = template.Frame.ImageHeight,
                Anchor = template.Frame.Anchor,
                Shapes = template.Frame.Shapes,
                CursorOffsetX = template.Frame.CursorOffsetX,
                CursorOffsetY = template.Frame.CursorOffsetY,
            };
            var definition = new UiMenuDefinition
            {
                DatId = template.DatId,
                Category = template.Category,
                Name = template.Name,
                MenuType = template.MenuType,
                Frame = frame,
                Buttons = buttons,
            };
            var rows = new List<StockUiListRow>(options.Count);
            foreach (var option in options) rows.Add(new StockUiListRow(rows.Count + 1, option.Text, false));

            var menu = new StockUiOpenMenu(definition, Top, Array.Empty<string>(), null, visible) { QueryCompleted = completed, ItemLookup = ItemLookup, RefusesCancel = refusesCancel };
            menu.Comments = comments;
            menu.QueryOptions = options;
            menu.Rows = rows;
            int cursor = Math.Clamp(cursorIndex, 0, options.Count - 1);
            menu.FirstRow = Math.Clamp(cursor - visible + 1, 0, Math.Max(0, options.Count - visible));
            menu.ScrollFrom = menu.FirstRow;
            menu.SelectedButtonId = cursor - menu.FirstRow + 1;
            lock (_sync)
            {
                var open = new StockUiOpenMenu[_open.Length + 1];
                Array.Copy(_open, open, _open.Length);
                open[^1] = menu;
                _open = open;
            }
            Changed?.Invoke();
            return menu;
        }

        /// <summary>
        /// Answers an open event query with the option under its cursor, as Confirm would, without the menu having the cursor
        /// or playing a sound (opcode 0xB4 sub 6: a timed question running out, #1035). False when <paramref name="query"/> is
        /// not open or its cursor is on no option or a greyed one.
        /// </summary>
        public bool PressQuery(StockUiOpenMenu query)
        {
            int number;
            lock (_sync)
            {
                if (!query.IsQuery || Array.IndexOf(_open, query) < 0) return false;
                // As Confirm: no answer on a greyed option (XiEvents: the press acts as Enter).
                number = query.QueryOptionNumber(query.SelectedButtonId);
                if (number == 0 || query.IsQueryOptionGreyed(query.SelectedButtonId)) return false;
                RemoveOpen(query);
            }
            query.QueryCompleted!.Invoke(number);
            Changed?.Invoke();
            return true;
        }

        /// <summary>Takes <paramref name="menu"/> out of the open stack (under <see cref="_sync"/>); false when it is not open.</summary>
        private bool RemoveOpen(StockUiOpenMenu menu)
        {
            int index = Array.IndexOf(_open, menu);
            if (index < 0) return false;
            var open = new StockUiOpenMenu[_open.Length - 1];
            Array.Copy(_open, 0, open, 0, index);
            Array.Copy(_open, index + 1, open, index, _open.Length - index - 1);
            _open = open;
            return true;
        }

        /// <summary>
        /// The item window an event opened (opcode 0x93, #1033): the <c>iteminfo</c> window describing
        /// <see cref="StockUiOpenMenu.EventItem"/>, drawn beside the menus but never taking the cursor; null when none is open.
        /// </summary>
        public StockUiOpenMenu? EventItemWindow => _eventItemWindow;

        private volatile StockUiOpenMenu? _eventItemWindow;

        /// <summary>Opens the event's item window on <paramref name="itemId"/>, or closes it for 0 (opcode 0x93, #1033).</summary>
        public void ShowEventItem(ushort itemId)
        {
            var library = _library;
            var shown = _eventItemWindow;
            if (itemId == 0 || library == null || !library.TryGetMenu(StockUiShop.InfoMenu, out var info))
            {
                _eventItemWindow = null;
            }
            else if (shown?.EventItem != itemId)
            {
                _eventItemWindow = new StockUiOpenMenu(info, null, Array.Empty<string>(), null) { EventItem = itemId, ItemLookup = ItemLookup };
            }
            if (!ReferenceEquals(shown, _eventItemWindow)) Changed?.Invoke();
        }

        /// <summary>Closes an event query the script no longer waits on (the event ended); it answers nothing.</summary>
        public void CloseQuery(StockUiOpenMenu query)
        {
            bool removed;
            lock (_sync) removed = RemoveOpen(query);
            if (removed) Changed?.Invoke();
        }

        private StockUiOpenMenu? Push(string menuName, StockUiOpenMenu? parent, IReadOnlyList<string> pageRing, string? message,
            TaskCompletionSource<bool>? prompt)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(menuName, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{menuName}' is not available.");
                return null;
            }

            // The Status list as the character has it: entries greyed without their key items (#487).
            bool statusList = menuName.Equals(StockUiStatus.CommandMenu, StringComparison.OrdinalIgnoreCase);
            var greyed = statusList ? StatusListGreyed() : null;
            if (statusList) ClientStatusRequested?.Invoke();
            var menu = new StockUiOpenMenu(definition, parent, pageRing, message) { Prompt = prompt, ItemLookup = ItemLookup };
            menu.SelectedButtonId = _lastSelection.TryGetValue(menuName, out int last) && definition.FindButton(last) != null
                ? last
                : FirstSelectable(definition);
            Refresh(menu);
            if (greyed != null) menu.SetGreyed(greyed);
            if (menuName.Equals(StockUiStatusPages.MeritModeMenu, StringComparison.OrdinalIgnoreCase)) menu.SetMarks(MeritModeMarks());
            if (menu.VisibleRows > 0 && _lastPage.TryGetValue(menuName, out int first))
            {
                menu.FirstRow = Math.Clamp(first, 0, Math.Max(0, menu.Rows.Count - menu.VisibleRows));
                menu.ScrollFrom = menu.FirstRow;
            }

            var open = new StockUiOpenMenu[_open.Length + 1];
            Array.Copy(_open, open, _open.Length);
            open[^1] = menu;
            _open = open;
            if (prompt == null) Changed?.Invoke();
            return menu;
        }

        private string? _lastCommandLabel;
        private readonly Dictionary<(StockUiActionList List, int Category), ushort> _lastAction = new();

        private void Remember(StockUiOpenMenu menu)
        {
            if (menu.IsPrompt || menu.IsQuery || menu.ShopSide != null) return;
            if (menu.IsItemWindow)
            {
                RememberItemWindow(menu);
                return;
            }
            if (menu.IsCommandMenu)
            {
                int index = menu.SelectedButtonId - 1;
                if (index >= 0 && index < menu.CommandRows.Count) _lastCommandLabel = menu.CommandRows[index].Label.Text;
                return;
            }
            if (menu.IsActionList)
            {
                // A spell or ability list remembers the action the cursor was on, by list and category, so Abilities > Weapon Skill
                // opens on the weapon skill last used (maintainer D16 note, 2026-10-18); rows change, so it is the id, not the row.
                if (menu.SelectedActionRow is { } row) _lastAction[(menu.ActionList, menu.ActionCategory)] = row.Id;
                return;
            }
            _lastSelection[menu.Name] = menu.SelectedButtonId;
            if (menu.VisibleRows > 0) _lastPage[menu.Name] = menu.FirstRow;
            if (menu.PageRing.Count > 0) _mainMenuPage = menu.Name;
        }

        /// <summary>
        /// The first button that can take the cursor: the topmost (then leftmost) one with a navigation link.
        /// Buttons without links are decorations (title bands).
        /// </summary>
        public static int FirstSelectable(UiMenuDefinition menu)
        {
            UiMenuButton? best = null;
            foreach (var button in menu.Buttons)
            {
                if (!IsSelectable(button)) continue;
                if (best == null || button.Y < best.Y || (button.Y == best.Y && button.X < best.X)) best = button;
            }
            return best?.ButtonId ?? 0;
        }

        public static bool IsSelectable(UiMenuButton button) =>
            button.NavUp != -1 || button.NavDown != -1 || button.NavLeft != -1 || button.NavRight != -1;

        #endregion

        #region Settings

        /// <summary>The value a config page shows for a setting (layout-backed keys come from the delegates).</summary>
        public int GetSetting(StockUiSettingKey key) => key switch
        {
            StockUiSettingKey.KeyboardSize => (int)(GamepadProfile?.Invoke()?.KeyboardLayout?.Mode ?? KeyboardMode.Full),
            StockUiSettingKey.WindowType => Math.Clamp(CurrentWindowSkin?.Invoke() ?? 1, 1, UiResourceLibrary.WindowSkinCount),
            StockUiSettingKey.PartyIconDisplay => CurrentPartyIcons?.Invoke() == true ? 1 : 0,
            _ => _settings.GetValue(key),
        };

        /// <summary>Applies a config page's choice: the layout delegates for layout-backed keys, <see cref="Settings"/> otherwise.</summary>
        public void SetSetting(StockUiSettingKey key, int value)
        {
            switch (key)
            {
                case StockUiSettingKey.KeyboardSize:
                    if (Enum.IsDefined((KeyboardMode)value) && GamepadProfile?.Invoke() is { Version: 1, KeyboardLayout.Supported: true })
                        GamepadProfileEdited?.Invoke(profile => profile.KeyboardLayout!.Mode = (KeyboardMode)value);
                    RefreshAll();
                    break;
                case StockUiSettingKey.WindowType:
                    WindowSkinSelected?.Invoke(value);
                    break;
                case StockUiSettingKey.PartyIconDisplay:
                    PartyIconsSelected?.Invoke(value != 0);
                    break;
                default:
                    _settings.SetValue(key, value);
                    break;
            }
        }

        private const float SliderValueRight = 181, SliderValueDigitWidth = 8.5f, SliderValueRise = -16;

        /// <summary>A slider caption's start from the bar's left edge and its drop below the bar's row (layout px, #1146).</summary>
        private const float SliderCaptionX = 173, SliderCaptionDrop = 18;

        /// <summary>Rebuilds a menu's markers, slider fills and list rows from the current settings.</summary>
        private void Refresh(StockUiOpenMenu menu)
        {
            RefreshMogHouseMenu(menu);
            if (menu.ConfigPage is { } page)
            {
                var marked = new HashSet<int>();
                HashSet<int>? greyed = null;
                var sliders = new Dictionary<int, float>();
                Dictionary<int, StockUiSideText>? values = null;
                foreach (var row in page.Rows)
                {
                    int value = GetSetting(row.Key);
                    switch (row)
                    {
                        case StockUiOptionRow option:
                            int button = option.ButtonFor(value);
                            if (button != 0) marked.Add(button);
                            foreach (var choice in option.Choices) if (choice.Greyed) (greyed ??= new()).Add(choice.ButtonId);
                            break;
                        case StockUiSliderRow slider:
                            sliders[slider.ButtonId] = slider.Fraction(value);
                            if (slider.ShowValue && menu.Menu.FindButton(slider.ButtonId) is { } bar)
                            {
                                // The value in numbers above the bar's right end, right-aligned to its last digit (retail's
                                // Maximum / Minimum lines rows; placed from a capture, 2026-10-18).
                                string text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                (values ??= new())[slider.ButtonId] = new StockUiSideText(text, bar.X + SliderValueRight - SliderValueDigitWidth * text.Length, SliderValueRise);
                            }
                            else if (slider.Caption is { } caption && menu.Menu.FindButton(slider.ButtonId) is { } captioned)
                            {
                                // Under the bar, ending past its right knob (retail capture 1:1, 2026-12-12, #1146).
                                (values ??= new())[slider.ButtonId] = new StockUiSideText(caption, captioned.X + SliderCaptionX, SliderCaptionDrop);
                            }
                            break;
                    }
                }
                menu.SetMarks(marked);
                menu.SetGreyed(greyed);
                menu.SliderFractions = sliders;
                if (values != null) menu.SideTexts = values;
                if (page.Menu.Equals(StockUiConfigPages.FontColorEditPage, StringComparison.OrdinalIgnoreCase))
                {
                    // The colour editor shows the row being set in the colour of its sliders (provisional: where retail
                    // draws it in the window's empty left part is not captured).
                    menu.SampleText = _fontColorEditing is { } edited ? StockUiFontColors.Text(ConfigRowText, edited.SampleIndex, edited.Sample) : null;
                    menu.SampleColor = EditedFontColor().ToUiColor();
                }
            }
            else if (menu.ListKind == StockUiListKind.LogRouting)
            {
                // A row is ON when the list's window shows the type; each window has its own list (retail, #1146).
                uint shown = (uint)_settings.GetValue(LogWindowKey(menu.LogWindow));
                var entries = StockUiConfigPages.LogRows(menu.LogCategory);
                var rows = new List<StockUiListRow>(entries.Count);
                foreach (var entry in entries)
                {
                    rows.Add(new StockUiListRow(rows.Count + 1, StockUiFontColors.Text(ConfigRowText, entry.TextIndex, entry.Label), (shown & StockUiChatLog.Bit(entry.Type)) != 0));
                }
                // The frame's own title (175 "Log Settings", which the help bar shows too) and the window (retail, #1145).
                string title = menu.Menu.Frame.TitleTextId >= 0 && MenuTitleText?.Invoke(menu.Menu.Frame.TitleTextId) is { Length: > 0 } framed
                    ? framed.Trim() : LogListTitle;
                menu.ClientTitle = $"{title} (Window {menu.LogWindow})";
                menu.LogRows = entries;
                menu.Rows = rows;
            }
            else if (menu.ListKind == StockUiListKind.GamepadAssign)
            {
                RefreshGamepadAssign(menu);
            }
            else if (menu.ListKind == StockUiListKind.KeyAssign)
            {
                RefreshKeyAssign(menu);
            }
            else if (menu.ListKind == StockUiListKind.Effects)
            {
                uint filtered = (uint)_settings.GetValue(StockUiSettingKey.EffectFilters);
                var labels = StockUiConfigPages.EffectFilters;
                var rows = new List<StockUiListRow>(labels.Count);
                for (int i = 0; i < labels.Count; i++)
                {
                    // ROM/165/74 153-170, the arrow drawn with the log font's glyph (#1145).
                    string label = StockUiFontColors.Text(ConfigRowText, StockUiConfigPages.EffectFiltersTextIndex + i, labels[i]);
                    rows.Add(new StockUiListRow(i + 1, label, (filtered & (1u << i)) != 0));
                }
                menu.Rows = rows;
            }
            else if (menu.ListKind == StockUiListKind.FontColors)
            {
                // Retail lists the message types in white and shows the selected row's sample in its colour in the
                // box above (the maintainer's screenshots, 2026-10-04).
                var entries = StockUiFontColors.InCategory(menu.FontColorCategory);
                var rows = new List<StockUiListRow>(entries.Count);
                var samples = new List<(string, UiColor)>(entries.Count);
                foreach (var entry in entries)
                {
                    rows.Add(new StockUiListRow(rows.Count + 1, StockUiFontColors.Text(ConfigRowText, entry.LabelIndex, entry.Label), false));
                    samples.Add((StockUiFontColors.Text(ConfigRowText, entry.SampleIndex, entry.Sample), _settings.GetFontColor(entry.Id).ToUiColor()));
                }
                menu.FontColorRows = entries;
                menu.FontColorSamples = samples;
                menu.Rows = rows;
            }
            else if (menu.IsChatFilterList)
            {
                var entries = StockUiConfigPages.ChatFilters;
                uint filter1 = _settings.MessageFilter1, filter2 = _settings.MessageFilter2;
                uint clientMask = (uint)_settings.GetValue(StockUiSettingKey.ClientChatFilters);
                int systemLevel = _settings.GetValue(StockUiSettingKey.SystemMessageFilterLevel);
                var rows = new List<StockUiListRow>(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    var state = entries[i].StateOf(filter1, filter2, clientMask, systemLevel);
                    rows.Add(new StockUiListRow(i + 1, entries[i].Label, state == StockUiChatFilterState.On,
                        FilterState: state, FilterNote: entries[i].ShowsNote(clientMask)));
                }
                menu.Rows = rows;
                menu.SetMarks(null);
            }
            else if (StockUiParty.TitleOf(menu.Name) != null)
            {
                RefreshPartyMenu(menu);
            }
            else if (StockUiSearch.TitleOf(menu.Name) != null)
            {
                RefreshSearchMenu(menu);
            }
            else if (menu.Name.Equals(StockUiMenuEntries.ChatModeMenu, StringComparison.OrdinalIgnoreCase))
            {
                // Chat modes: the tell partner's name after Tell's red arrow; beside Linkshell, Linkshell 2 and Unity what the
                // input line shows beside their tab (the worn shell with its icon, the Unity leader), greyed (their kind-4
                // alternates) with "No Linkshell" / "No Unity" when there is none (retail on local LSB, 2026-12-14, #1267).
                var greyed = new HashSet<int>();
                var texts = new Dictionary<int, StockUiSideText>();
                var arrow = menu.Menu.FindButton(StockUiMenuEntries.ChatModeArrowButton);
                float textX = arrow?.X ?? ChatModeSideTextX;
                float nameX = arrow != null ? arrow.X + arrow.Width + ChatModeNameGap : textX;
                string tell = TellTarget?.Invoke() ?? string.Empty;
                var candidates = TellCandidates?.Invoke() ?? Array.Empty<string>();
                if (candidates.Count == 0 && tell.Length > 0) candidates = new[] { tell };
                if (menu.Parent?.Target is { Kind: StockUiTargetKind.Self or StockUiTargetKind.Player, Mounted: false, TargetName.Length: > 0 } target)
                {
                    // Opened from the command menu on yourself or another player: the target is a candidate, and the Tell
                    // row starts on it (retail on local LSB, 2026-12-11, #1066).
                    int at = IndexOfName(candidates, target.TargetName);
                    if (at < 0) candidates = [target.TargetName, .. candidates];
                    if (!menu.TellTargetPlaced) menu.TellIndex = Math.Max(at, 0);
                }
                menu.TellTargetPlaced = true;
                menu.TellCandidates = candidates;
                if (menu.TellIndex >= candidates.Count) menu.TellIndex = 0;
                if (candidates.Count > 0) texts[StockUiMenuEntries.ChatModeTellButton] = new StockUiSideText(candidates[menu.TellIndex], nameX, Tint: TellNameTint, Added: true);
                Target(StockUiMenuEntries.ChatModeLinkshellButton, ChatInputMode.Linkshell, HasLinkshell?.Invoke(1) == true);
                Target(StockUiMenuEntries.ChatModeLinkshell2Button, ChatInputMode.Linkshell2, HasLinkshell?.Invoke(2) == true);
                Target(StockUiMenuEntries.ChatModeUnityButton, ChatInputMode.Unity, UnityLeader?.Invoke() is > 0);
                menu.SetGreyed(greyed.Count > 0 ? greyed : null);
                menu.SideTexts = texts;

                void Target(int button, ChatInputMode mode, bool available)
                {
                    if (!available) greyed.Add(button);
                    if (ChatInputTarget(mode) is { } target) texts[button] = target with { X = textX };
                }
            }
        }

        private static int IndexOfName(IReadOnlyList<string> names, string name)
        {
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        /// <summary>The chat-mode list's client text beside a greyed mode (retail wording per the issue's DAT notes).</summary>
        public const string NoLinkshellText = "No Linkshell", NoUnityText = "No Unity";

        /// <summary>
        /// The chat-mode list's client text is added to the window (<see cref="StockUiSideText.Added"/>): retail draws it with
        /// no outline, and these are what its glyphs add to the backdrop (local LSB, 2026-12-13, #1173: cores of "No
        /// Linkshell" (206, 204, 214), the tell candidate (196, 195, 108) and "No Unity" (206, 80, 116) over a backdrop of
        /// about (24, 21, 49), the brightest 15 pixels of each). The tell candidate is pale gold and "No Unity" red, cursor on
        /// the row or not (#1066).
        /// </summary>
        public static readonly UiColor NoLinkshellTint = new(0x5A, 0x59, 0x51, 0x80), TellNameTint = new(0x59, 0x58, 0x21, 0x80),
            NoUnityTint = new(0x58, 0x17, 0x1A, 0x80);

        /// <summary>
        /// The client text beside the chat input line's tab (#1267), for a line whose tab is <paramref name="tab"/>: a linkshell's
        /// name with its item (Linkshell, Linkshell 2) or "No Linkshell", the Unity leader's name or "No Unity", and nothing for
        /// the other modes. Retail on local LSB, 2026-12-14: "/l2 " with a pearlsack of "Chatmodes" worn shows its icon in the
        /// shell's colour and the name in a pink that does not follow it (cores (210, 160, 166) for a black shell and a red one);
        /// "/u " in Maat's Unity "Maat" in the "No Linkshell" grey (cores (211, 211, 219)); "No Linkshell" and "No Unity" as
        /// the chat-mode list draws them. A worn shell whose item the server hasn't placed (S2C 0x0E0) shows nothing. The
        /// text is added (<see cref="StockUiSideText.Added"/>) at X 0: the chat-mode list places it, the input line ignores X.
        /// </summary>
        public StockUiSideText? ChatInputTarget(ChatInputMode? tab)
        {
            switch (tab)
            {
                case ChatInputMode.Linkshell or ChatInputMode.Linkshell2:
                    int slot = tab == ChatInputMode.Linkshell ? 1 : 2;
                    if (HasLinkshell?.Invoke(slot) != true) return new StockUiSideText(NoLinkshellText, 0, Tint: NoLinkshellTint, Added: true);
                    return Social?.WornLinkshell(slot) is { Name.Length: > 0 } shell
                        ? new StockUiSideText(shell.Name, 0, Tint: LinkshellNameTint, Added: true, Shell: shell.Kind, ShellColor: shell.Color)
                        : null;
                case ChatInputMode.Unity:
                    return StockUiProgression.UnityLeaderName(UnityLeader?.Invoke() ?? 0, MenuStringText) is { } name
                        ? new StockUiSideText(name, 0, Tint: NoLinkshellTint, Added: true)
                        : new StockUiSideText(NoUnityText, 0, Tint: NoUnityTint, Added: true);
                default:
                    return null;
            }
        }

        /// <summary>
        /// The linkshell's name beside the input line's tab, added like the chat-mode list's text: retail's cores (210, 160, 166)
        /// over a backdrop of about (43, 42, 75) (#1267).
        /// </summary>
        public static readonly UiColor LinkshellNameTint = new(0x56, 0x3D, 0x2F, 0x80);

        /// <summary>Where the chat-mode list's client text starts when the DAT lacks the arrow button: its authored x.</summary>
        private const float ChatModeSideTextX = 81;

        /// <summary>Gap between Tell's red arrow and the tell partner's name.</summary>
        private const float ChatModeNameGap = 2;

        private void RefreshAll()
        {
            lock (_sync)
            {
                foreach (var menu in _open) Refresh(menu);
            }
            if (IsOpen) Changed?.Invoke();
        }

        /// <summary>Refreshes open config and assignment windows after a shared profile edit.</summary>
        internal void OnInputProfileChanged() => RefreshAll();

        private void OnSettingsSynchronized() => RefreshAll();

        private void OnFontColorsChanged(StockUiFontColorId? id) => RefreshAll();

        #endregion

        #region Input

        /// <summary>
        /// Handles this tick's menu input: opening/closing, cursor movement (with repeat), confirm and cancel.
        /// Returns true when a menu was open at the start of the tick, in which case the caller should leave the
        /// camera keys, targeting and gamepad stick movement alone.
        /// </summary>
        public bool ProcessInput(InputState input, TimeSpan elapsed)
        {
            if (ProcessGamepadCapture(input, elapsed)) return true;
            if (ProcessKeyboardCapture(input, elapsed)) return true;
            if (CursorHasInput) return true;
            if (ProcessAuctionPrice(input)) return true; // the Auction House's Price Set (#90)
            if (ProcessMacroField(input)) return true; // a macro title or line being typed (#339)
            if (ProcessMogHouseLayout(input, elapsed)) return true; // the Mog House layout grid (#93)
            if (ProcessMarkerPlacing(input)) return true; // a map marker being placed (#1029)
            bool wasOpen = IsOpen;
            if (input.WasActionTriggered(InputAction.OpenMenu))
            {
                // The menu button opens the main menu; pressed again it turns the page of a paged menu (retail
                // behaviour, confirmed in-game 2026-09-26). Only Cancel closes menus.
                if (!wasOpen || Top is { Pinned: true } || (_open.Length == 1 && Top is { IsCommandMenu: true }))
                {
                    int before = _open.Length;
                    if (OpenMainMenu() && _open.Length > before) SoundCue?.Invoke(StockUiSoundCue.MainMenuOpen);
                }
                else if (Top is { PageRing.Count: > 1 })
                {
                    // Retail chimes the menu-open sound for every page turn of the main menu, never se13 (#1074).
                    Move(InputAction.MenuRight);
                    SoundCue?.Invoke(StockUiSoundCue.MainMenuOpen);
                }
                else if (NextItemPage())
                {
                    // A window with an item description pages it (retail screenshot of the check window, 2026-10-07: the
                    // gamepad's X; the other item info windows the same way, PROVISIONAL).
                    SoundCue?.Invoke(StockUiSoundCue.PageSwitch);
                }
                Array.Clear(_repeat);
                return wasOpen;
            }
            if (!wasOpen)
            {
                Array.Clear(_repeat);
                _heldInput.Clear();
                return false;
            }

            ReadOnlySpan<InputAction> directions = stackalloc InputAction[]
            {
                InputAction.MenuUp, InputAction.MenuDown, InputAction.MenuLeft, InputAction.MenuRight,
            };
            // Confirm and the arrows pressed while the top window opens wait for the hold's end, then act (#698).
            bool held = OpeningHoldsInput();
            if (held) HoldInput(input, directions);
            else ReplayHeldInput();

            if (input.WasActionTriggered(InputAction.CycleLogWindow) && (ToggleTreasureDone() || ToggleItemOptions() || ToggleActionOptions() || ToggleMacroOptions() || ToggleSynthesisOptions()))
            {
                // The Treasure Pool's + / Y: the cursor to Done and back; the Items window's: to its options and back.
                SoundCue?.Invoke(StockUiSoundCue.CursorMove);
                return true;
            }
            if (input.WasActionTriggered(InputAction.Cancel))
            {
                _heldInput.Clear();
                CancelWithCue();
                return true;
            }
            if (held) return true;
            if (input.WasActionTriggered(InputAction.Confirm))
            {
                ConfirmWithCue();
                return true;
            }

            for (int i = 0; i < directions.Length; i++)
            {
                var action = directions[i];
                if (!input.IsActionHeld(action))
                {
                    _repeat[i] = null;
                    continue;
                }
                if (input.WasActionTriggered(action) || _repeat[i] == null)
                {
                    MoveWithCue(action);
                    _repeat[i] = RepeatDelay;
                    continue;
                }
                var remaining = _repeat[i]!.Value - elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    MoveWithCue(action);
                    remaining = RepeatInterval;
                }
                _repeat[i] = remaining;
            }
            return true;
        }

        /// <summary>
        /// Moves the cursor of the top menu along the selected button's navigation link. On a slider, left/right
        /// move the value instead; on a multi-page list, a link past the page turns it.
        /// </summary>
        public void Move(InputAction direction)
        {
            bool changed = false;
            (StockUiSettingKey Key, int Value)? edit = null;
            bool pageMoved;
            lock (_sync) pageMoved = TryMoveStatusPage(direction) || TryMoveJobPointPage(direction) || TryMoveRoeCategory(direction) || TryMoveStorageSide(direction) || TryMoveQuestLog(direction) || TryMoveMannequin(direction);
            if (pageMoved)
            {
                Changed?.Invoke();
                return;
            }
            if (direction == InputAction.MenuLeft && LeavesChatModes())
            {
                // Left in the chat modes goes back to the command menu, as Right came in (retail on local LSB, 2026-12-13,
                // #1173); on Tell with several candidates it cycles them instead (below).
                CloseTop();
                return;
            }
            lock (_sync)
            {
                var top = Top;
                var button = top?.SelectedButton;
                if (top == null || button == null) return;

                bool horizontal = direction is InputAction.MenuLeft or InputAction.MenuRight;
                if (TryMoveMacro(top, direction, ref changed))
                {
                    // The macro windows' own moves (#339): the book list's pages, the palette editor's sets.
                }
                else if (horizontal && top.IsMarkerList)
                {
                    changed = TurnMarkerPage(top, direction == InputAction.MenuRight); // the Markers list's two pages (#1029)
                }
                else if (top.IsQuantity)
                {
                    // The quantity control: + / - step the count (up/down), "All" (left) and "1" (right) jump to the ends.
                    changed = AdjustQuantity(top, direction switch
                    {
                        InputAction.MenuUp => StockUiShop.QuantityUpButton,
                        InputAction.MenuDown => StockUiShop.QuantityDownButton,
                        InputAction.MenuLeft => StockUiShop.QuantityAllButton,
                        _ => StockUiShop.QuantityOneButton,
                    });
                }
                else if (top.Naming is { Adjusting: { } channel } naming)
                {
                    // A colour slider being set takes Left / Right; Up / Down do nothing (retail, #1164).
                    changed = horizontal && naming.Step(channel, direction == InputAction.MenuRight ? 1 : -1);
                    if (changed) Refresh(top);
                }
                else if (horizontal && top.ConfigPage is { } page && page.TryGetSlider(button.ButtonId, out var slider))
                {
                    var d = slider.Definition;
                    int value = d.Clamp(GetSetting(slider.Key) + (direction == InputAction.MenuRight ? d.Step : -d.Step));
                    if (value != GetSetting(slider.Key)) edit = (slider.Key, value);
                }
                else
                {
                    int link = direction switch
                    {
                        InputAction.MenuUp => button.NavUp,
                        InputAction.MenuDown => button.NavDown,
                        InputAction.MenuLeft => button.NavLeft,
                        InputAction.MenuRight => button.NavRight,
                        _ => -1,
                    };

                    if (!horizontal && top.StopsAtEnds)
                    {
                        // Chat Filters, Effects, the Log page's lists and Search's lists stop at their first and last rows
                        // (retail on local LSB, 2026-12-12, #1145, and 2026-12-14, #1260); short of an end the cursor
                        // moves one row, and the edge rows scroll a longer list.
                        bool down = direction == InputAction.MenuDown;
                        int entry = top.EntryIndex(button.ButtonId);
                        bool atEnd = down ? entry >= top.Rows.Count - 1 : entry <= 0;
                        if (!atEnd && (down ? top.SelectedButtonId >= top.VisibleRows : top.SelectedButtonId <= 1)) changed = ScrollList(top, down, wrap: false);
                        else if (!atEnd)
                        {
                            top.SelectedButtonId += down ? 1 : -1;
                            changed = true;
                        }
                    }
                    else if (horizontal && top.ListKind == StockUiListKind.LogRouting)
                    {
                        // Left and right show the same category for the other window, the title band's arrows (retail, 2026-12-12).
                        top.LogWindow = top.LogWindow == 2 ? 1 : 2;
                        if (top.Parent is { } category) category.LogWindow = top.LogWindow;
                        Refresh(top);
                        changed = true;
                    }
                    else if (!horizontal && top.ListKind is StockUiListKind.FontColors or StockUiListKind.GamepadAssign or StockUiListKind.KeyAssign or StockUiListKind.MapAreas or StockUiListKind.StatusValues or StockUiListKind.People && top.CanScroll
                        && (direction == InputAction.MenuDown ? top.SelectedButtonId == top.VisibleRows : top.SelectedButtonId == 1))
                    {
                        // The Font Colors list's DAT rows wrap (11 down to 1), as do conf11s's (14 down to 1), which the
                        // gamepad key-assignment list uses; with more rows than fit (the Font Colors chat list's thirteen,
                        // the gamepad list's twenty) the edge rows scroll it instead, as the other lists do. Without this the
                        // gamepad list's last rows (Reset to Default) could never be reached (round 1, B5).
                        changed = ScrollList(top, direction == InputAction.MenuDown);
                    }
                    else if (horizontal && top.ListKind == StockUiListKind.People && top.PeoplePurpose == StockUiPeoplePurpose.SearchResults)
                    {
                        // Left and right turn the search results' page, as the shop list's do (#642, round 6 of the 2026-11-22 wave).
                        changed = PageList(top, direction == InputAction.MenuRight);
                    }
                    else if (link >= 0 && link != button.ButtonId && top.Menu.FindButton(link) != null && IsPopulated(top, link))
                    {
                        top.SelectedButtonId = link;
                        changed = true;
                    }
                    else if (horizontal && IsChatModeTell(top, button.ButtonId) && top.TellCandidates.Count > 1)
                    {
                        // The Tell row cycles through the tell candidates (retail: left/right on Tell).
                        int count = top.TellCandidates.Count;
                        top.TellIndex = (top.TellIndex + (direction == InputAction.MenuRight ? 1 : -1) + count) % count;
                        Refresh(top);
                        changed = true;
                    }
                    else if (direction == InputAction.MenuRight && ToggleHelpRow(top, button.ButtonId))
                    {
                        changed = true;
                    }
                    else if (direction == InputAction.MenuRight && TryGetEntry(top, button.ButtonId, out var arrowed) && arrowed.Opens != null
                        && !top.IsGreyed(button.ButtonId) && top.IsCommandMenu)
                    {
                        // Right on an arrowed entry (Chat ▶, Magic ▶) opens its list, as Confirm does (retail). Only the command
                        // menu's drawn arrows do this: every other menu (the main menu, Config and its pages) opens a sub-menu
                        // with Confirm alone, and the main menu's Right turns the page (#375).
                        Push(arrowed.Opens, top, Array.Empty<string>(), null, null);
                    }
                    else if (horizontal && top.PageRing.Count > 1)
                    {
                        changed = FlipPage(top, direction == InputAction.MenuRight ? 1 : -1);
                    }
                    else if (!horizontal && (top.IsShopList || top.IsItemList))
                    {
                        // The shop list's end rows link to themselves: up from the first row and down from the last
                        // (or from the last row with an item) scroll the list, wrapping at the ends. The item list
                        // (inventor) is authored the same way. The synthesis material list stops at its ends (retail on
                        // local LSB, 2026-12-14, #1255).
                        changed = ScrollList(top, direction == InputAction.MenuDown, wrap: top.ItemListKind != StockUiItemListKind.SynthesisMaterials);
                    }
                    else if (top.IsActionList || top.PagesAsList)
                    {
                        // The spell and ability lists' end rows link to themselves, as the shop list's do: up and down
                        // past them scroll (wrapping), left and right page.
                        // The Auction House lists stop at their ends (retail on local LSB, 2026-12-08, #946).
                        changed = horizontal && top.IsEquipSetList ? TurnEquipSetPage(top, direction == InputAction.MenuRight)
                            : horizontal ? PageList(top, direction == InputAction.MenuRight)
                            : ScrollList(top, direction == InputAction.MenuDown, wrap: !top.IsAuctionList);
                    }
                    else if (horizontal && (top.IsShopList || top.IsItemList))
                    {
                        // Right (d-pad right) turns a page or, on the last page, goes to the bottom; left the reverse.
                        changed = PageList(top, direction == InputAction.MenuRight);
                    }
                    else if (link >= 0 && link != button.ButtonId && top.VisibleRows > 0)
                    {
                        // A link past the visible rows or to a row with no entry scrolls the list by one entry
                        // (forward from the bottom, back from the top), wrapping at the ends; an event query's cursor
                        // stops there instead (retail, #956). The lists that stop (StopsAtEnds) never get here.
                        bool forward = direction is InputAction.MenuDown or InputAction.MenuRight;
                        changed = ScrollList(top, forward, wrap: !top.IsQuery);
                    }
                }
            }
            if (changed)
            {
                lock (_sync)
                {
                    if (Top is { } moved) OnSynthesisCursorMoved(moved);
                }
                OnDeliveryCursorMoved();
            }
            if (edit is { } e)
            {
                SetSetting(e.Key, e.Value);
                lock (_sync)
                {
                    if (Top is { } top) Refresh(top);
                }
                changed = true;
            }
            if (changed) Changed?.Invoke();
        }

        /// <summary>
        /// Right on the engaged command list's Disengage ▶ swaps the row to Call for Help ▶, and Right on that back (retail, the
        /// maintainer's note 2026-10-18). The open menu is rebuilt with the other label under the same cursor; the greyed
        /// set, target and frame art stay.
        /// </summary>
        private bool ToggleHelpRow(StockUiOpenMenu top, int buttonId)
        {
            if (!top.IsCommandMenu || _library is not { } library || buttonId < 1 || buttonId > top.CommandRows.Count) return false;
            var command = top.CommandRows[buttonId - 1].Entry.Command;
            if (command is not (StockUiMenuCommand.Disengage or StockUiMenuCommand.CallForHelp)) return false;
            var rows = new List<StockUiCommandRow>(top.CommandRows);
            rows[buttonId - 1] = StockUiCommandMenu.DisengageRow(callForHelp: command == StockUiMenuCommand.Disengage);
            var definition = StockUiCommandMenu.Build(library, rows, out var frameImage);
            if (definition == null) return false;
            var menu = new StockUiOpenMenu(definition, null, Array.Empty<string>(), null)
            {
                CommandRows = rows,
                Target = top.Target,
                FrameImage = frameImage,
            };
            menu.SetGreyed(null);
            menu.SelectedButtonId = buttonId;
            var open = (StockUiOpenMenu[])_open.Clone();
            for (int i = 0; i < open.Length; i++)
            {
                if (ReferenceEquals(open[i], top)) open[i] = menu;
            }
            _open = open;
            return true;
        }

        /// <summary>Whether the top window is the chat modes opened from the command menu, and Left there leaves them.</summary>
        private bool LeavesChatModes()
        {
            lock (_sync)
            {
                return Top is { Parent.IsCommandMenu: true } top && top.Name.Equals(StockUiMenuEntries.ChatModeMenu, StringComparison.OrdinalIgnoreCase)
                    && !(IsChatModeTell(top, top.SelectedButtonId) && top.TellCandidates.Count > 1);
            }
        }

        private static bool IsChatModeTell(StockUiOpenMenu menu, int buttonId) =>
            buttonId == StockUiMenuEntries.ChatModeTellButton && menu.Name.Equals(StockUiMenuEntries.ChatModeMenu, StringComparison.OrdinalIgnoreCase);

        /// <summary>What a menu's button does: a composed command menu's row, else the entry table.</summary>
        private static bool TryGetEntry(StockUiOpenMenu menu, int buttonId, out StockUiMenuEntry entry)
        {
            if (menu.IsCommandMenu)
            {
                int index = buttonId - 1;
                if (index >= 0 && index < menu.CommandRows.Count)
                {
                    entry = menu.CommandRows[index].Entry;
                    return true;
                }
                entry = default;
                return false;
            }
            return StockUiMenuEntries.TryGet(menu.Name, buttonId, out entry);
        }

        /// <summary>On a list page, only rows showing an entry take the cursor (the rows past the end do not).</summary>
        private static bool IsPopulated(StockUiOpenMenu menu, int buttonId)
        {
            if (menu.IsTreasureList) return buttonId >= 1 && buttonId <= menu.TreasureRows.Count;
            if (menu.QuestLogView == StockUiQuestLogView.Pages) return menu.IsQuestLogEntry(menu.EntryIndex(buttonId));
            if (menu.VisibleRows == 0) return true;
            int index = menu.EntryIndex(buttonId);
            return index >= 0 && index < menu.Rows.Count;
        }

        /// <summary>How long a list takes to slide one entry (retail scrolls smoothly rather than jumping).</summary>
        public static readonly TimeSpan ScrollDuration = TimeSpan.FromSeconds(0.12);

        /// <summary>
        /// Replaces the top menu with the previous/next page of its ring, keeping the cursor on the same row.
        /// </summary>
        private bool FlipPage(StockUiOpenMenu top, int step)
        {
            int index = -1;
            for (int i = 0; i < top.PageRing.Count; i++)
            {
                if (top.PageRing[i].Equals(top.Name, StringComparison.OrdinalIgnoreCase)) index = i;
            }
            if (index < 0) return false;
            string next = top.PageRing[(index + step + top.PageRing.Count) % top.PageRing.Count];
            var library = _library;
            if (library == null || !library.TryGetMenu(next, out var definition)) return false;

            var page = new StockUiOpenMenu(definition, top.Parent, top.PageRing, null);
            var current = top.SelectedButton;
            int selected = 0;
            if (current != null)
            {
                foreach (var button in definition.Buttons)
                {
                    if (IsSelectable(button) && button.Y == current.Y && button.X == current.X) selected = button.ButtonId;
                }
            }
            page.SelectedButtonId = selected != 0 ? selected : FirstSelectable(definition);
            RefreshMogHouseMenu(page);
            Remember(top);
            _mainMenuPage = next;

            var open = (StockUiOpenMenu[])_open.Clone();
            open[^1] = page;
            _open = open;
            return true;
        }

        /// <summary>
        /// Scrolls a list by one entry with the cursor staying on the edge row (the rows slide, as retail's do),
        /// or wraps to the other end when there is nothing further (unless <paramref name="wrap"/> is off: then nothing moves).
        /// </summary>
        private static bool ScrollList(StockUiOpenMenu top, bool forward, bool wrap = true)
        {
            int total = top.Rows.Count, visible = top.VisibleRows;
            if (visible <= 0 || total == 0) return false;
            int maxFirst = Math.Max(0, total - visible);
            int lastRow = Math.Min(visible, total);
            if (forward)
            {
                if (top.FirstRow < maxFirst) { BeginScroll(top, top.FirstRow + 1); top.SelectedButtonId = lastRow; }
                else if (!wrap) return false;
                else { BeginScroll(top, 0); top.SelectedButtonId = 1; }
            }
            else
            {
                if (top.FirstRow > 0) { BeginScroll(top, top.FirstRow - 1); top.SelectedButtonId = 1; }
                else if (!wrap) return false;
                else { BeginScroll(top, maxFirst); top.SelectedButtonId = lastRow; }
            }
            return true;
        }

        /// <summary>
        /// Pages a list: forward shows the next page (the cursor keeps its row), or on the last page puts the cursor on
        /// the last entry; backward the previous page, or on the first page the first entry.
        /// </summary>
        private static bool PageList(StockUiOpenMenu top, bool forward)
        {
            int total = top.Rows.Count, visible = top.VisibleRows;
            if (visible <= 0 || total == 0) return false;
            int maxFirst = Math.Max(0, total - visible);
            if (forward)
            {
                if (top.FirstRow < maxFirst)
                {
                    BeginScroll(top, Math.Min(maxFirst, top.FirstRow + visible));
                    top.SelectedButtonId = Math.Min(top.SelectedButtonId, total - top.FirstRow);
                    return true;
                }
                int last = Math.Min(visible, total - top.FirstRow);
                if (top.SelectedButtonId == last) return false;
                top.SelectedButtonId = last;
                return true;
            }
            if (top.FirstRow > 0)
            {
                BeginScroll(top, Math.Max(0, top.FirstRow - visible));
                return true;
            }
            if (top.SelectedButtonId == 1) return false;
            top.SelectedButtonId = 1;
            return true;
        }

        /// <summary>Moves the first row, animating a one-entry step (a wrap to the other end jumps).</summary>
        private static void BeginScroll(StockUiOpenMenu top, int first)
        {
            top.ScrollFrom = Math.Abs(first - top.FirstRow) == 1 ? top.FirstRow : first;
            top.ScrollStartedAt = Stopwatch.GetTimestamp();
            top.FirstRow = first;
        }

        /// <summary>Activates the top menu's selected button.</summary>
        public void Activate()
        {
            StockUiOpenMenu? top;
            UiMenuButton? button;
            lock (_sync)
            {
                top = StatusPageConfirm() ?? Top;
                button = top?.SelectedButton;
            }
            // The Auction House windows (#90): the Price Set window has no button to select.
            if (top != null && (TryActivateAuction(top, button) || TryActivateBlueMagic(top))) return;
            if (top == null || button == null) return;

            if (top.IsPrompt)
            {
                bool yes = button.ButtonId == 1;
                lock (_sync)
                {
                    if (ReferenceEquals(Top, top)) _open = _open[..^1];
                }
                top.Prompt!.TrySetResult(yes);
                Changed?.Invoke();
                return;
            }

            if (top.IsQuery)
            {
                int number = top.QueryOptionNumber(button.ButtonId);
                if (number == 0 || top.IsQueryOptionGreyed(button.ButtonId)) return;
                lock (_sync)
                {
                    if (ReferenceEquals(Top, top)) _open = _open[..^1];
                }
                top.QueryCompleted!.Invoke(number);
                Changed?.Invoke();
                return;
            }

            if (top.IsQuantity)
            {
                if (top.SynthesisPickRow is { } pick) RunSynthesisQuantity(top, pick);
                else if (top.PickerRow is { } picked) RunPickerQuantity(top, picked);
                else if (top.ItemDropRow is { } drop) RunDropQuantity(top, drop);
                else RunQuantity(top);
                return;
            }

            if (top.IsShopConfirm)
            {
                RunShopConfirm(top);
                return;
            }

            if (top.IsShopList)
            {
                ActivateShopRow(top);
                return;
            }

            if (top.IsTreasureList)
            {
                ActivateTreasureRow(top);
                return;
            }

            if (top.IsActionList)
            {
                ActivateActionRow(top);
                return;
            }

            if (top.IsActionOptions)
            {
                ActivateActionOptions(top, button.ButtonId);
                return;
            }

            if (top.TreasureActionSlot != null)
            {
                ActivateTreasureAction(top, button);
                return;
            }

            if (top.IsTreasureDone)
            {
                ActivateTreasureDone(top);
                return;
            }

            if (top.IsCheck)
            {
                ActivateCheck(top, button);
                return;
            }

            if (TryActivateKeyItems(top, button) || TryActivateEquipSets(top, button) || TryActivateMacroWindow(top, button)) return;
            if (TryActivateMarkers(top, button)) return;
            if (TryActivateJobList(top, button) || TryActivateDelivery(top, button)) return;
            if (TryActivateQuestLog(top, button)) return;
            if (TryActivateSynthesis(top, button) || TryActivateTrade(top, button) || TryActivateItemWindow(top, button) || TryActivateSocial(top, button)) return;

            if (TryActivateKeyAssignment(top, button)) return;
            if (top.ConfigPage is { } page)
            {
                if (page.TryGetOption(button.ButtonId, out var row, out var choice))
                {
                    if (choice.Greyed) return;
                    SetSetting(row.Key, choice.Value);
                    lock (_sync) Refresh(top);
                    Changed?.Invoke();
                    return;
                }
                if (page.TryGetSlider(button.ButtonId, out _))
                {
                    // Sliders take left/right; Confirm on the colour editor's R/G/B bars is its OK (its OK and Cancel
                    // buttons cannot be reached from the bars with the keys: their left/right move the value).
                    if (IsFontColorEditor(top)) ApplyFontColorEdit(top);
                    return;
                }
            }

            if (top.IsChatFilterList)
            {
                ToggleChatFilter(top, button.ButtonId);
                return;
            }

            if (top.ListKind == StockUiListKind.FontColors)
            {
                int index = top.EntryIndex(button.ButtonId);
                if (index >= 0 && index < top.FontColorRows.Count) BeginFontColorEdit(top, top.FontColorRows[index]);
                return;
            }

            if (top.ListKind == StockUiListKind.LogRouting)
            {
                // A row switches the type ON or OFF in this window only: the other window's list is its own (retail, #1146).
                int index = top.EntryIndex(button.ButtonId);
                if (index < 0 || index >= top.LogRows.Count) return;
                var key = LogWindowKey(top.LogWindow);
                uint mask = (uint)_settings.GetValue(key) ^ StockUiChatLog.Bit(top.LogRows[index].Type);
                _settings.SetValue(key, (int)mask);
                lock (_sync) Refresh(top);
                Changed?.Invoke();
                return;
            }

            if (top.ListKind == StockUiListKind.GamepadAssign)
            {
                ActivateGamepadAssign(top, button.ButtonId);
                return;
            }

            if (top.ListKind == StockUiListKind.KeyAssign)
            {
                ActivateKeyAssign(top, button.ButtonId);
                return;
            }

            if (top.ListKind == StockUiListKind.MapAreas)
            {
                ActivateMapList(top, button.ButtonId);
                return;
            }

            if (top.ListKind == StockUiListKind.StatusValues)
            {
                ActivateStatusList(top);
                return;
            }

            if (top.ListKind == StockUiListKind.Effects)
            {
                int index = top.EntryIndex(button.ButtonId);
                if (index < 0 || index >= top.Rows.Count) return;
                uint mask = (uint)_settings.GetValue(StockUiSettingKey.EffectFilters) ^ (1u << index);
                _settings.SetValue(StockUiSettingKey.EffectFilters, (int)mask);
                lock (_sync) Refresh(top);
                Changed?.Invoke();
                return;
            }

            if (!TryGetEntry(top, button.ButtonId, out var entry)) return;
            if (top.IsGreyed(button.ButtonId))
            {
                // Lower at 0 upgrades, the Mog House's greyed rows and the Search menu's (#1147): the retail client does nothing
                // and says nothing.
                if (!top.Name.Equals(StockUiProgression.MeritEditMenu, StringComparison.OrdinalIgnoreCase) && !IsSilentMogHouseRow(top, button.ButtonId)
                    && !top.Name.Equals(StockUiSearch.SearchMenu, StringComparison.OrdinalIgnoreCase))
                {
                    NoticePosted?.Invoke(DescribeGreyed(top, button.ButtonId, entry));
                }
                return;
            }
            // An entry with both a window and a command (the command menu's Magic: Confirm lists all castable magic,
            // right opens the categories) runs the command on Confirm.
            if (entry.Opens != null && entry.Command == StockUiMenuCommand.None)
            {
                lock (_sync) Push(entry.Opens, top, Array.Empty<string>(), null, null);
                return;
            }
            Run(entry, top);
        }

        /// <summary>Why a greyed entry does nothing: the chat modes name what is missing, Invite that you do not lead.</summary>
        private static string DescribeGreyed(StockUiOpenMenu menu, int buttonId, StockUiMenuEntry entry)
        {
            if (menu.SideTexts.TryGetValue(buttonId, out var side) && !string.IsNullOrEmpty(side.Text)) return $"{entry.Label}: {side.Text.ToLowerInvariant()}.";
            return entry.Command == StockUiMenuCommand.Invite
                ? "Invite: only the party leader can invite."
                : $"{entry.Label} is not available.";
        }

        private void ToggleChatFilter(StockUiOpenMenu list, int rowButton)
        {
            int index = list.EntryIndex(rowButton);
            var entries = StockUiConfigPages.ChatFilters;
            if (index < 0 || index >= entries.Count) return;
            var entry = entries[index];
            if (entry.IsSystemLevel)
            {
                // The levels stack: turning Lv. N on raises the level to N, turning it off drops it to N - 1.
                int level = _settings.GetValue(StockUiSettingKey.SystemMessageFilterLevel), n = (int)entry.Bit;
                _settings.SetValue(StockUiSettingKey.SystemMessageFilterLevel, level >= n ? n - 1 : n);
            }
            else
            {
                uint filter1 = _settings.MessageFilter1, filter2 = _settings.MessageFilter2;
                uint clientMask = (uint)_settings.GetValue(StockUiSettingKey.ClientChatFilters);
                var (next1, next2, nextMask) = StockUiConfigPages.NextState(entry, filter1, filter2, clientMask);
                if (nextMask != clientMask) _settings.SetValue(StockUiSettingKey.ClientChatFilters, (int)nextMask);
                if (next1 != filter1 || next2 != filter2) _settings.SetChatFilters(next1, next2);
            }
            lock (_sync) Refresh(list);
            Changed?.Invoke();
        }

        #region Font Colors

        // The row the colour editor (textcol3) is setting; its working colour is the three transient slider settings.
        private volatile StockUiFontColorEntry? _fontColorEditing;

        /// <summary>The row the Font Colors editor is setting, if it is open.</summary>
        public StockUiFontColorEntry? FontColorEditing => _fontColorEditing;

        private static bool IsFontColorEditor(StockUiOpenMenu menu) =>
            menu.Name.Equals(StockUiConfigPages.FontColorEditPage, StringComparison.OrdinalIgnoreCase);

        /// <summary>The colour the editor's sliders hold.</summary>
        private StockUiRgb EditedFontColor() => new(
            (byte)_settings.GetValue(StockUiSettingKey.FontColorEditRed),
            (byte)_settings.GetValue(StockUiSettingKey.FontColorEditGreen),
            (byte)_settings.GetValue(StockUiSettingKey.FontColorEditBlue));

        /// <summary>
        /// Opens a Font Colors list (<c>textcol1</c>, 16,106: eleven invisible 356 x 16 rows at an 18 px pitch) for one
        /// of the <c>conftxtc</c> categories. Call under the lock.
        /// </summary>
        private StockUiOpenMenu? OpenFontColorList(StockUiFontColorCategory category, StockUiOpenMenu parent)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiConfigPages.FontColorListMenu, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{StockUiConfigPages.FontColorListMenu}' is not available.");
                return null;
            }
            var menu = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null) { FontColorCategory = category };
            Refresh(menu);
            menu.SelectedButtonId = 1;
            var open = new StockUiOpenMenu[_open.Length + 1];
            Array.Copy(_open, open, _open.Length);
            open[^1] = menu;
            _open = open;
            return menu;
        }

        /// <summary>Confirm on a Font Colors row: the R/G/B editor (<c>textcol3</c>, above the list) opens on its colour.</summary>
        private void BeginFontColorEdit(StockUiOpenMenu list, StockUiFontColorEntry entry)
        {
            var rgb = _settings.GetFontColor(entry.Id);
            _fontColorEditing = entry;
            _settings.SetValue(StockUiSettingKey.FontColorEditRed, rgb.R);
            _settings.SetValue(StockUiSettingKey.FontColorEditGreen, rgb.G);
            _settings.SetValue(StockUiSettingKey.FontColorEditBlue, rgb.B);
            StockUiOpenMenu? editor;
            lock (_sync)
            {
                editor = Push(StockUiConfigPages.FontColorEditPage, list, Array.Empty<string>(), null, null);
                if (editor != null) editor.SelectedButtonId = 1;
            }
            if (editor == null) _fontColorEditing = null;
            else Changed?.Invoke();
        }

        /// <summary>OK: the edited colour becomes the row's, and the editor closes.</summary>
        private void ApplyFontColorEdit(StockUiOpenMenu editor)
        {
            var entry = _fontColorEditing;
            if (entry != null && IsFontColorEditor(editor)) _settings.SetFontColor(entry.Id, EditedFontColor());
            CloseTop();
        }

        /// <summary>Opens the Log page's list for a category, for the window its category menu was opened for. Call under the lock.</summary>
        private StockUiOpenMenu? OpenLogList(StockUiFontColorCategory category, StockUiOpenMenu parent)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiConfigPages.LogListMenu, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{StockUiConfigPages.LogListMenu}' is not available.");
                return null;
            }
            var menu = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null) { LogCategory = category };
            menu.LogWindow = parent.LogWindow;
            Refresh(menu);
            menu.SelectedButtonId = 1;
            var open = new StockUiOpenMenu[_open.Length + 1];
            Array.Copy(_open, open, _open.Length);
            open[^1] = menu;
            _open = open;
            return menu;
        }

        /// <summary>The Log page's Default: asks, then returns both windows' lists to a fresh character's.</summary>
        private async Task ConfirmLogResetAsync()
        {
            bool yes = await PromptYesNoAsync(null, defaultYes: false).ConfigureAwait(false);
            if (!yes) return;
            _settings.SetValue(StockUiSettingKey.LogWindow1Types, (int)StockUiChatLog.DefaultWindow1Types);
            _settings.SetValue(StockUiSettingKey.LogWindow2Types, (int)StockUiChatLog.DefaultWindow2Types);
            RefreshAll();
        }

        /// <summary>The Log rows window's title when the menu title table is not read (its text 175).</summary>
        private const string LogListTitle = "Log Settings";

        /// <summary>The setting that holds a Log page window's list (1 or 2).</summary>
        private static StockUiSettingKey LogWindowKey(int window) =>
            window == 2 ? StockUiSettingKey.LogWindow2Types : StockUiSettingKey.LogWindow1Types;

        /// <summary>The Font Colors page's Default: asks (the bare yes/no window, No by default), then returns every row to its retail default.</summary>
        private async Task ConfirmFontColorResetAsync()
        {
            bool yes = await PromptYesNoAsync(null, defaultYes: false).ConfigureAwait(false);
            if (yes) _settings.ResetFontColors();
        }

        #endregion

        private void Run(StockUiMenuEntry entry, StockUiOpenMenu from)
        {
            switch (entry.Command)
            {
                case StockUiMenuCommand.NotAvailable:
                    NoticePosted?.Invoke($"{entry.Label}: this window is not available yet.");
                    break;

                case StockUiMenuCommand.PartyMenu:
                    lock (_sync) OpenPartyMenu(from);
                    break;

                case StockUiMenuCommand.PartyDisband:
                    _ = DisbandPartyAsync(CurrentParty.IsLeader);
                    break;

                case StockUiMenuCommand.PartyAction:
                    RunPartyAction(entry, from);
                    break;

                case StockUiMenuCommand.PersonAction:
                    RunPersonAction(entry, from);
                    break;

                case StockUiMenuCommand.SearchAction:
                    RunSearchAction(entry, from);
                    break;

                case StockUiMenuCommand.MogHouseAction:
                    RunMogHouseAction(entry, from);
                    break;

                case StockUiMenuCommand.CurrentTime:
                    NoticePosted?.Invoke(DescribeCurrentTime(DateTime.UtcNow, Clock));
                    break;

                case StockUiMenuCommand.Map when InMogHouse?.Invoke() == true:
                    // In the Mog House this button reads Mog House and opens the moogle's menu (#93).
                    lock (_sync) Push(StockUiMogHouse.MoogleMenu, from, Array.Empty<string>(), null, null);
                    break;

                case StockUiMenuCommand.Map:
                    bool mapped;
                    lock (_sync) mapped = OpenMap(from) != null;
                    if (mapped) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.ViewHouse:
                    bool housed;
                    lock (_sync) housed = OpenViewHouse(from) != null;
                    if (housed) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.ViewStorage:
                    OpenStorage(from, (Gordian.Core.Network.Packets.ContainerId)entry.Argument);
                    break;

                case StockUiMenuCommand.MapChange:
                    ChangeMap(from);
                    break;

                case StockUiMenuCommand.MapMarkers:
                    OpenMarkers(from);
                    break;

                case StockUiMenuCommand.MapWideScan:
                    if (WideScanRequested is { } wideScan) _ = wideScan();
                    else NoticePosted?.Invoke("Wide Scan is not available in this session.");
                    break;

                case StockUiMenuCommand.StatusPage:
                    bool paged;
                    lock (_sync) paged = OpenStatusPage((StockUiStatusPage)entry.Argument, from) != null;
                    if (paged) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.MeritMode:
                    SwitchMeritMode(entry, from);
                    break;

                case StockUiMenuCommand.Progression:
                    RunProgression((StockUiProgressionAction)entry.Argument, from);
                    break;

                case StockUiMenuCommand.LogOut:
                case StockUiMenuCommand.ShutDown:
                    _ = ConfirmLogoutAsync(entry.Command == StockUiMenuCommand.ShutDown);
                    break;

                case StockUiMenuCommand.ChatMode:
                    var mode = (ChatInputMode)entry.Argument;
                    if (mode == ChatInputMode.Tell)
                    {
                        // The Tell row's shown candidate becomes the tell partner.
                        var candidates = from.TellCandidates;
                        if (candidates.Count == 0)
                        {
                            NoticePosted?.Invoke("Tell: no one to send tells to. Use /tell <name> <message> first.");
                            break;
                        }
                        TellTargetSelected?.Invoke(candidates[Math.Clamp(from.TellIndex, 0, candidates.Count - 1)]);
                    }
                    // The menus close first: the handler opens the input line, which takes the keyboard.
                    CloseAll();
                    ChatModeSelected?.Invoke(mode);
                    break;

                case StockUiMenuCommand.TellTarget:
                    if (from.Target is not { TargetName.Length: > 0 } tellTarget) break;
                    // The menus close first: the input line takes the keyboard.
                    CloseAll();
                    TellOpened?.Invoke(tellTarget.TargetName);
                    break;

                case StockUiMenuCommand.FontColorList:
                    bool listed;
                    lock (_sync) listed = OpenFontColorList((StockUiFontColorCategory)entry.Argument, from) != null;
                    if (listed) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.FontColorDefault:
                    _ = ConfirmFontColorResetAsync();
                    break;

                case StockUiMenuCommand.LogWindowSelect:
                case StockUiMenuCommand.LogCategory:
                    StockUiOpenMenu? opened2;
                    lock (_sync)
                    {
                        opened2 = entry.Command == StockUiMenuCommand.LogWindowSelect
                            ? Push(StockUiConfigPages.LogCategoryMenu, from, Array.Empty<string>(), null, null)
                            : OpenLogList((StockUiFontColorCategory)entry.Argument, from);
                        if (opened2 != null && entry.Command == StockUiMenuCommand.LogWindowSelect) opened2.LogWindow = entry.Argument;
                    }
                    if (opened2 != null) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.LogDefault:
                    _ = ConfirmLogResetAsync();
                    break;

                case StockUiMenuCommand.FontColorApply:
                    ApplyFontColorEdit(from);
                    break;

                case StockUiMenuCommand.FontColorCancel:
                    CloseTop();
                    break;

                case StockUiMenuCommand.ShopBuy:
                case StockUiMenuCommand.ShopSell:
                    bool opened;
                    lock (_sync) opened = OpenShopList(entry.Command == StockUiMenuCommand.ShopBuy ? StockUiShopSide.Buy : StockUiShopSide.Sell, from) != null;
                    if (opened) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.GamepadAssign:
                    bool assignOpened;
                    lock (_sync) assignOpened = OpenGamepadAssignList(from) != null;
                    if (assignOpened) Changed?.Invoke();
                    break;

                case StockUiMenuCommand.TreasurePool:
                    OpenTreasurePool(from);
                    break;

                case StockUiMenuCommand.SpellList:
                    OpenActionList(StockUiActionList.Spells, entry.Argument, from);
                    break;

                case StockUiMenuCommand.JobAbilityList:
                    OpenActionList(StockUiActionList.JobAbilities, 0, from);
                    break;

                case StockUiMenuCommand.WeaponSkillList:
                    OpenActionList(StockUiActionList.WeaponSkills, 0, from);
                    break;

                case StockUiMenuCommand.RangedAttack:
                    RunRangedAttack(from);
                    break;

                case StockUiMenuCommand.Trade:
                    RunTradeCommand(from);
                    break;

                case StockUiMenuCommand.Items:
                    OpenItems(from, from.Target);
                    break;

                case StockUiMenuCommand.Equipment:
                    OpenEquipment(from);
                    break;

                case StockUiMenuCommand.GuildBuy:
                    OpenGuildList(StockUiShopSide.Buy, from);
                    break;

                case StockUiMenuCommand.GuildSell:
                    OpenGuildList(StockUiShopSide.Sell, from);
                    break;

                case StockUiMenuCommand.SynthesisCrystals:
                    OpenCrystalList(from);
                    break;

                case StockUiMenuCommand.SynthesisHistory:
                    OpenSynthesisHistory(from);
                    break;

                case StockUiMenuCommand.KeyItems:
                    OpenKeyItems(from);
                    break;

                case StockUiMenuCommand.MissionGroup:
                    OpenMissionGroup(entry.Argument, from);
                    break;

                case StockUiMenuCommand.Quests:
                    OpenQuests(from);
                    break;

                case StockUiMenuCommand.RegionConquest:
                    OpenConquest(from);
                    break;

                case StockUiMenuCommand.RegionMapPage:
                    OpenRegionInfo((Core.Resources.Tables.RegionMap)entry.Argument, from);
                    break;

                case StockUiMenuCommand.EquipmentSets:
                    OpenEquipmentSets(from);
                    break;

                case StockUiMenuCommand.MacroBooks:
                    OpenMacroBooks(from);
                    break;

                case StockUiMenuCommand.JobTraitList:
                    OpenActionList(StockUiActionList.JobTraits, 0, from);
                    break;

                case StockUiMenuCommand.MountList:
                    OpenActionList(StockUiActionList.Mounts, 0, from);
                    break;

                case StockUiMenuCommand.PetCommandList:
                    OpenActionList(StockUiActionList.PetCommands, 0, from);
                    break;

                case StockUiMenuCommand.HomePoint:
                    if (HomePointSelected != null) HomePointSelected();
                    else NoticePosted?.Invoke("Back to Home Point is not available in this session.");
                    break;

                case StockUiMenuCommand.Check when CommandMenuTarget is { } checkTarget && !StockUiCheck.OpensWindow(checkTarget.Kind):
                    // Checking a monster prints the check lines and leaves the command menu open with the cursor
                    // still on Check, so it can check again or Attack at once (retail, #580). A player's check window
                    // (S2C 0x0C9) closes the menus itself when it opens.
                    _ = RunTargetCommandAsync(entry, checkTarget);
                    break;

                case StockUiMenuCommand.SwitchTarget when CommandMenuTarget is { } switchFrom:
                    // The sub-target cursor opens over the menu, which stays on screen (retail, #770).
                    _ = RunTargetCommandAsync(entry, switchFrom);
                    break;

                case StockUiMenuCommand.Attack:
                case StockUiMenuCommand.Disengage:
                case StockUiMenuCommand.CallForHelp:
                case StockUiMenuCommand.Invite:
                case StockUiMenuCommand.Check:
                case StockUiMenuCommand.ReleaseTrust:
                case StockUiMenuCommand.ChocoboDig:
                    var target = CommandMenuTarget;
                    CloseAll();
                    if (target is { } t) _ = RunTargetCommandAsync(entry, t);
                    break;
                case StockUiMenuCommand.Dismount:
                    _ = ConfirmDismountAsync(entry);
                    break;
            }
        }

        private async Task RunTargetCommandAsync(StockUiMenuEntry entry, StockUiTargetContext target)
        {
            var run = TargetCommand;
            if (run == null)
            {
                NoticePosted?.Invoke($"{entry.Label} is not available in this session.");
                return;
            }
            try
            {
                var result = await run(entry.Command, target).ConfigureAwait(false);
                if (result.Kind is PlayerActionResultKind.Warning or PlayerActionResultKind.Error && !string.IsNullOrEmpty(result.Message))
                {
                    NoticePosted?.Invoke(result.Message);
                }
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"{entry.Label} failed: {ex.Message}");
                NoticePosted?.Invoke($"{entry.Label} failed: {ex.Message}");
            }
        }

        private async Task ConfirmLogoutAsync(bool shutdown)
        {
            bool yes = await PromptYesNoAsync(shutdown ? "Shut down?" : "Log out?", defaultYes: false).ConfigureAwait(false);
            if (!yes) return;
            CloseAll();
            try
            {
                if (LogoutRequested != null) await LogoutRequested(shutdown).ConfigureAwait(false);
                else NoticePosted?.Invoke("Log out is not available in this session.");
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"Logout request failed: {ex.Message}");
                NoticePosted?.Invoke($"Log out failed: {ex.Message}");
            }
        }

        /// <summary>
        /// The "Current Time" entry's text: Vana'diel date and time on <paramref name="clock"/> (the local clock when
        /// null), then Earth time.
        /// </summary>
        public static string DescribeCurrentTime(DateTime utcNow, VanaClock? clock = null)
        {
            var (year, month, dayOfMonth, weekday, hour, minute) = VanaTime.GetDate(clock?.GetVanadielSeconds(utcNow) ?? VanaTime.GetVanadielSeconds(utcNow));
            return $"Vana'diel time: {VanaTime.WeekdayNames[weekday]}, {year}/{month}/{dayOfMonth} {hour:00}:{minute:00}. Earth time: {utcNow.ToLocalTime():HH:mm:ss}.";
        }

        #endregion

        #region Shop

        private bool _shopOpen;

        /// <summary>
        /// Appraisals the server has answered, by item id: retail shows the price on every stack of that item and
        /// keeps it until the shop closes (in-game check 2026-09-28).
        /// </summary>
        private readonly Dictionary<ushort, uint> _sellPrices = new();
        private int _appraisalsSeen;

        /// <summary>The Sell row confirmed and sent for appraisal, until 0x03D answers (a second Confirm meanwhile asks nothing more).</summary>
        private (ushort ItemId, StockUiOpenMenu List)? _confirmPending;

        /// <summary>Whether the shop windows are open (the server opened a shop and the Buy / Sell window is up).</summary>
        public bool IsShopOpen => _shopOpen;

        /// <summary>
        /// The inventory's shop state changed (S2C 0x03E opened a shop, 0x03C listed items, 0x03D appraised, or the
        /// shop closed): opens the Buy / Sell window or refreshes an open list. An appraisal only prices the rows: retail
        /// asks for a second Confirm to sell (#1011). Called from the packet thread.
        /// </summary>
        public void OnShopChanged()
        {
            var inventory = Inventory;
            if (inventory == null) return;
            if (!inventory.IsShopOpen)
            {
                if (_shopOpen)
                {
                    _shopOpen = false;
                    ClearAppraisals();
                    CloseAll();
                }
                return;
            }
            if (!_shopOpen)
            {
                OpenShopWindow();
                return;
            }
            bool changed = false;
            lock (_sync)
            {
                if (inventory.AppraisalCount != _appraisalsSeen)
                {
                    // 0x03D: the unit price of the appraised slot; it is the price of that item on every row.
                    _appraisalsSeen = inventory.AppraisalCount;
                    byte slot = inventory.AppraisedSlot;
                    foreach (var menu in _open)
                    {
                        if (menu.ShopSide != StockUiShopSide.Sell || menu.IsQuantity) continue;
                        foreach (var row in menu.ShopRows)
                        {
                            if (row.Slot == slot) _sellPrices[row.ItemId] = inventory.AppraisedSellPrice;
                        }
                    }
                }
                foreach (var menu in _open)
                {
                    if (menu.IsShopList) { FillShopRows(menu); changed = true; }
                }
                if (_confirmPending is { } pending && _sellPrices.ContainsKey(pending.ItemId)) _confirmPending = null;
            }
            if (changed) Changed?.Invoke();
        }

        private void ClearAppraisals()
        {
            _sellPrices.Clear();
            _confirmPending = null;
        }

        /// <summary>The character's items or gil changed: refreshes open item lists (<see cref="OnItemsChanged"/>), an open Sell list and the gil shown.</summary>
        public void OnInventoryChanged()
        {
            OnItemsChanged();
            if (_guildOpen) OnGuildListChanged();
            if (!_shopOpen) return;
            lock (_sync)
            {
                foreach (var menu in _open)
                {
                    if (menu.IsShopList && !menu.IsGuild) FillShopRows(menu);
                    else if (menu.IsQuantity) menu.Gil = Gil;
                }
            }
            Changed?.Invoke();
        }

        /// <summary>The character's gil (inventory slot 0).</summary>
        public uint Gil => StockUiShop.Gil(Inventory);

        /// <summary>Opens the Buy / Sell window as the root, closing whatever menus were open (prompts answer No).</summary>
        private void OpenShopWindow()
        {
            StockUiOpenMenu[] closed;
            StockUiOpenMenu? root;
            lock (_sync)
            {
                closed = _open;
                foreach (var menu in closed) Remember(menu);
                _open = Array.Empty<StockUiOpenMenu>();
                root = Push(StockUiShop.MenuName, null, Array.Empty<string>(), null, null);
                _shopOpen = root != null;
                _shopAnchor = MerchantPosition?.Invoke();
                ClearAppraisals();
                _appraisalsSeen = Inventory?.AppraisalCount ?? 0;
            }
            foreach (var menu in closed)
            {
                menu.Cancelled = true;
                menu.Prompt?.TrySetResult(false);
                menu.QueryCompleted?.Invoke(255);
            }
            if (root == null) Inventory?.CloseShop();
            else Changed?.Invoke();
        }

        /// <summary>The shop's root window closed (Cancel, or every menu closing): the shop session ends with it.</summary>
        private void EndShopSession()
        {
            _guildOpen = false; // the guild shop has no closing packet (#330)
            _shopAnchor = null;
            if (!_shopOpen) return;
            _shopOpen = false;
            ClearAppraisals();
            Inventory?.CloseShop();
        }

        /// <summary>Opens a shop list on the "shop" frame (under the lock); null when the frame is not in the library.</summary>
        private StockUiOpenMenu? OpenShopList(StockUiShopSide side, StockUiOpenMenu parent)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiShop.ListMenu, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{StockUiShop.ListMenu}' is not available.");
                return null;
            }
            int visible = 0;
            foreach (var button in definition.Buttons)
            {
                if (IsSelectable(button)) visible++;
            }
            var menu = new StockUiOpenMenu(definition, parent, Array.Empty<string>(), null, visible) { ShopSide = side, ItemLookup = ItemLookup };
            FillShopRows(menu);
            menu.SelectedButtonId = 1;
            var open = new StockUiOpenMenu[_open.Length + 1];
            Array.Copy(_open, open, _open.Length);
            open[^1] = menu;
            _open = open;
            return menu;
        }

        /// <summary>Rebuilds a shop list's rows from the inventory (under the lock), keeping the cursor on a row that exists.</summary>
        private void FillShopRows(StockUiOpenMenu menu)
        {
            var inventory = Inventory;
            var shopRows = menu.ShopSide == StockUiShopSide.Buy
                ? StockUiShop.BuyRows(inventory?.SnapshotShopItems() ?? Array.Empty<ShopItemEntry>(), ItemLookup, Gil)
                : StockUiShop.SellRows(inventory, ItemLookup);
            if (menu.ShopSide == StockUiShopSide.Sell)
            {
                for (int i = 0; i < shopRows.Count; i++)
                {
                    if (_sellPrices.TryGetValue(shopRows[i].ItemId, out uint price)) shopRows[i] = shopRows[i] with { Price = price };
                }
            }
            var rows = new List<StockUiListRow>(shopRows.Count);
            foreach (var row in shopRows) rows.Add(new StockUiListRow(rows.Count + 1, row.Name, false));
            menu.ShopRows = shopRows;
            menu.Rows = rows;
            menu.Gil = Gil;
            int maxFirst = Math.Max(0, rows.Count - menu.VisibleRows);
            if (menu.FirstRow > maxFirst)
            {
                menu.FirstRow = maxFirst;
                menu.ScrollFrom = maxFirst;
            }
            int lastRow = Math.Max(1, Math.Min(menu.VisibleRows, rows.Count - menu.FirstRow));
            if (menu.SelectedButtonId < 1 || menu.SelectedButtonId > lastRow) menu.SelectedButtonId = lastRow;
        }

        /// <summary>
        /// Confirm on a shop row (#1011, retail on local LSB 2026-12-10): buying opens the count, capped by the stack size and
        /// the gil in hand; selling first asks the server for the price (0x084 with count 1) and only prints it on the rows, and
        /// a second Confirm opens the count, or the Sell / Cancel window straight away for a single item. A row you cannot take
        /// (greyed) does nothing; the Confirm only buzzes (<see cref="RefusesConfirm"/>, #1012).
        /// </summary>
        private void ActivateShopRow(StockUiOpenMenu list)
        {
            if (list.IsGuild)
            {
                ActivateGuildRow(list);
                return;
            }
            bool changed = false;
            string? notice = null;
            (uint Count, ushort ItemId, byte Slot)? appraise = null;
            lock (_sync)
            {
                if (!ReferenceEquals(Top, list) || list.SelectedShopRow is not { } row || IsRefused(list, row)) return;
                if (list.ShopSide == StockUiShopSide.Buy)
                {
                    changed = OpenQuantity(list, row, row.Price, StockUiShop.MaxBuyCount(row, Gil)) != null;
                }
                else if (ShopAppraise == null)
                {
                    notice = "Selling is not available in this session.";
                }
                else if (_sellPrices.TryGetValue(row.ItemId, out uint price))
                {
                    changed = OpenSaleCount(list, row with { Price = price }, Math.Max(1, row.Count));
                }
                else if (_confirmPending is not { } pending || pending.ItemId != row.ItemId || !ReferenceEquals(pending.List, list))
                {
                    _confirmPending = (row.ItemId, list);
                    appraise = (1, row.ItemId, row.Slot);
                }
            }
            if (notice != null) NoticePosted?.Invoke(notice);
            if (appraise is { } a && ShopAppraise is { } send) _ = SendAsync(() => send(a.Count, a.ItemId, a.Slot), "Appraisal");
            if (changed) Changed?.Invoke();
        }

        /// <summary>
        /// Whether Confirm on the menu taking input would be refused: a shop row you cannot take (greyed: too dear, out of the
        /// guild's stock, or one the shop will not buy), for which retail plays se4 and nothing else (#1012); or an action list's
        /// row the list refuses (<see cref="RowRefusal"/>), for which retail plays se4 before its line (#1072).
        /// </summary>
        private bool RefusesConfirm()
        {
            var top = Top;
            if (top is { IsShopList: true }) return top.SelectedShopRow is { } row && IsRefused(top, row);
            // A greyed Search entry (Friend, Linkshell, Ballista): retail buzzes (se4; #1147, local LSB 2026-12-12).
            if (top != null && top.Name.Equals(StockUiSearch.SearchMenu, StringComparison.OrdinalIgnoreCase))
                return top.SelectedButton is { } entry && top.IsGreyed(entry.ButtonId);
            if (top is { IsJobList: true }) return RefusesJob(top);
            // Support Job before the character has one (retail, maintainer's check 2026-12-16, #1284).
            if (top is { IsJobChangeMenu: true }) return top.IsGreyed(top.SelectedButtonId);
            if (top is { IsDeliveryWindow: true }) return RefusesDelivery(top);
            return top is { IsActionList: true, IsManualSort: false } && top.SelectedActionRow is { } action
                && RowRefusal(action, Stopwatch.GetTimestamp()) != null;
        }

        /// <summary>Whether a shop row can't be taken: greyed, or a Buy row dearer than the gil in hand.</summary>
        private bool IsRefused(StockUiOpenMenu list, in StockUiShopRow row) =>
            row.Greyed || (list.ShopSide == StockUiShopSide.Buy && Gil < row.Price);

        /// <summary>
        /// A priced row to sell (under the lock): the count up to <paramref name="max"/>, or, for a single item, the Sell / Cancel
        /// window at once (retail skips the count for one item, #1011).
        /// </summary>
        private bool OpenSaleCount(StockUiOpenMenu list, in StockUiShopRow row, uint max)
        {
            if (row.Count <= 1) return OpenShopConfirm(list, row, 1, row.Price, StockUiShopSide.Sell) != null;
            return (list.IsGuild ? OpenGuildQuantity(list, row, max, StockUiShopSide.Sell) : OpenQuantity(list, row, row.Price, max)) != null;
        }

        /// <summary>Opens the quantity prompt ("itemctrl") over a list (under the lock); null when the frame is missing.</summary>
        private StockUiOpenMenu? OpenQuantity(StockUiOpenMenu list, in StockUiShopRow row, uint unitPrice, uint max)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiShop.QuantityMenu, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{StockUiShop.QuantityMenu}' is not available.");
                return null;
            }
            var menu = new StockUiOpenMenu(definition, list, Array.Empty<string>(), null)
            {
                IsQuantity = true,
                ShopSide = list.ShopSide,
                QuantityRow = row,
                QuantityMax = Math.Max(1, max),
                // "1 / 3": the most the gil buys (or the stack) when buying, the count held when selling (retail, #1010).
                QuantityTotal = list.ShopSide == StockUiShopSide.Buy ? Math.Max(1, max) : Math.Max(1, row.Count),
                UnitPrice = unitPrice,
                ItemLookup = ItemLookup,
            };
            menu.Quantity = 1;
            menu.Gil = Gil;
            menu.SelectedButtonId = StockUiShop.QuantityField;
            list.ShowsQuantity = true;
            var open = new StockUiOpenMenu[_open.Length + 1];
            Array.Copy(_open, open, _open.Length);
            open[^1] = menu;
            _open = open;
            return menu;
        }

        /// <summary>Applies one of the quantity control's buttons: + / - step by one, "All" and "1" jump to the ends.</summary>
        private static bool AdjustQuantity(StockUiOpenMenu menu, int buttonId)
        {
            uint value = buttonId switch
            {
                StockUiShop.QuantityUpButton => menu.Quantity + 1,
                StockUiShop.QuantityDownButton => menu.Quantity == 0 ? 0 : menu.Quantity - 1,
                StockUiShop.QuantityAllButton => menu.QuantityMax,
                StockUiShop.QuantityOneButton => 1,
                _ => menu.Quantity,
            };
            value = Math.Clamp(value, 1, menu.QuantityMax);
            if (value == menu.Quantity) return false;
            menu.Quantity = value;
            return true;
        }

        /// <summary>Confirm on a shop's count prompt: the count goes to the Buy / Cancel or Sell / Cancel window (#1011).</summary>
        private void RunQuantity(StockUiOpenMenu prompt)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(Top, prompt) || prompt.Parent is not { } list || prompt.ShopSide is not { } side) return;
                _open = _open[..^1];
                list.ShowsQuantity = false;
                OpenShopConfirm(list, prompt.QuantityRow, prompt.Quantity, prompt.UnitPrice, side);
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Opens Buy / Cancel or Sell / Cancel over a shop list (under the lock), the cursor on Cancel (retail, #1011); null when
        /// the frame is missing.
        /// </summary>
        private StockUiOpenMenu? OpenShopConfirm(StockUiOpenMenu list, in StockUiShopRow row, uint count, uint unitPrice, StockUiShopSide side)
        {
            var library = _library;
            string name = side == StockUiShopSide.Buy ? StockUiShop.ConfirmBuyMenu : StockUiShop.ConfirmSellMenu;
            if (library == null || !library.TryGetMenu(name, out var definition))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{name}' is not available.");
                return null;
            }
            var menu = new StockUiOpenMenu(definition, list, Array.Empty<string>(), null)
            {
                IsShopConfirm = true,
                IsGuild = list.IsGuild,
                ShopSide = side,
                QuantityRow = row,
                UnitPrice = unitPrice,
                ItemLookup = ItemLookup,
            };
            menu.Quantity = Math.Max(1, count);
            menu.Gil = Gil;
            menu.SelectedButtonId = StockUiShop.ConfirmCancelButton;
            list.ShowsShopConfirm = true;
            PushOpen(menu);
            return menu;
        }

        /// <summary>
        /// Confirm on Buy / Cancel or Sell / Cancel: Cancel steps back to the list; Buy sends the purchase (0x083, or the guild's
        /// 0x0AA), Sell the sale (0x084 with the count, then 0x085; or the guild's 0x0AC).
        /// </summary>
        private void RunShopConfirm(StockUiOpenMenu confirm)
        {
            if (confirm.SelectedButtonId != StockUiShop.ConfirmButton)
            {
                CloseTop();
                return;
            }
            lock (_sync)
            {
                if (!ReferenceEquals(Top, confirm)) return;
                _open = _open[..^1];
                if (confirm.Parent is { } list) list.ShowsShopConfirm = false;
            }
            Changed?.Invoke();
            if (confirm.IsGuild) SendGuildTransaction(confirm);
            else SendShopTransaction(confirm);
        }

        /// <summary>Sends an NPC shop purchase (0x083) or sale (0x084 with the count, then 0x085) for a confirmed window.</summary>
        private void SendShopTransaction(StockUiOpenMenu confirm)
        {
            uint count = confirm.Quantity;
            var row = confirm.QuantityRow;
            if (confirm.ShopSide == StockUiShopSide.Buy)
            {
                uint total = count * confirm.UnitPrice;
                if (Gil < total)
                {
                    NoticePosted?.Invoke("You do not have enough gil.");
                    return;
                }
                var buy = ShopBuy;
                if (buy == null)
                {
                    NoticePosted?.Invoke("Buying is not available in this session.");
                    return;
                }
                ushort shopNo = StockUiShop.ShopNo(Inventory?.ShopListNum ?? 0);
                GordianLog.Info(LogCategories.Shop, $"Buying {count} x {row.Name} (item {row.ItemId}, shop slot {row.ShopIndex}) for {total} gil.");
                _ = SendAsync(() => buy(count, shopNo, (ushort)row.ShopIndex), "Purchase");
            }
            else
            {
                var appraise = ShopAppraise;
                var sellConfirm = ShopSellConfirm;
                if (appraise == null || sellConfirm == null)
                {
                    NoticePosted?.Invoke("Selling is not available in this session.");
                    return;
                }
                GordianLog.Info(LogCategories.Shop, $"Selling {count} x {row.Name} (item {row.ItemId}, slot {row.Slot}) at {confirm.UnitPrice} gil each.");
                _ = SendAsync(async () =>
                {
                    await appraise(count, row.ItemId, row.Slot).ConfigureAwait(false);
                    await sellConfirm().ConfigureAwait(false);
                }, "Sale");
            }
        }

        #region Walking away

        /// <summary>Where the merchant stood when the shop (or the guild shop) opened; null when unknown.</summary>
        private System.Numerics.Vector3? _shopAnchor;

        /// <summary>The position of the NPC the character last talked to (the merchant), set by the session; null when unknown.</summary>
        public Func<System.Numerics.Vector3?>? MerchantPosition { get; set; }

        /// <summary>
        /// The character moved: past <see cref="StockUiShop.ReachYalms"/> (on the ground) from the merchant the shop closes, the
        /// NPC shop through <see cref="InventoryState.CloseShop"/> (no packet), the guild shop with its windows (#1011).
        /// </summary>
        public void CheckShopDistance(System.Numerics.Vector3 position)
        {
            if ((!_shopOpen && !_guildOpen) || _shopAnchor is not { } anchor) return;
            float distance = GroundDistance(position, anchor);
            if (distance <= StockUiShop.ReachYalms) return;
            GordianLog.Info(LogCategories.Shop, $"Walked {distance:F1} yalms from the merchant at ({anchor.X:F1}, {anchor.Z:F1}); closing the shop.");
            _shopAnchor = null;
            if (_guildOpen) CloseGuildShop();
            if (_shopOpen) Inventory?.CloseShop();
            Changed?.Invoke();
        }

        #endregion

        private async Task SendAsync(Func<Task> send, string what)
        {
            try
            {
                await send().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Shop, $"{what} failed: {ex.Message}");
                NoticePosted?.Invoke($"{what} failed: {ex.Message}");
            }
        }

        #endregion

        #region Mouse

        private volatile StockUiMenuPlacement[] _placements = Array.Empty<StockUiMenuPlacement>();
        private MouseButton _pressesTaken;
        private StockUiOpenMenu? _sliderMenu;
        private UiMenuButton? _sliderButton;
        private StockUiMenuPlacement _sliderPlacement;

        /// <summary>
        /// Publishes where the HUD drew the visible menus this frame (render thread), root first; the mouse handlers
        /// hit-test against the last published set.
        /// </summary>
        public void SetScreenPlacements(IReadOnlyList<StockUiMenuPlacement> placements)
        {
            var current = _placements;
            if (current.Length == placements.Count)
            {
                bool same = true;
                for (int i = 0; i < current.Length && same; i++) same = current[i] == placements[i];
                if (same) return;
            }
            var copy = new StockUiMenuPlacement[placements.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = placements[i];
            _placements = copy;
        }

        /// <summary>
        /// The pointer moved (screen pixels). Over a button of the menu taking input, the cursor follows the pointer
        /// (the hovered entry is the selected one); while a slider is held, the value follows it. Returns true when
        /// the pointer is over an open menu.
        /// </summary>
        public bool OnMouseMove(float x, float y)
        {
            // Held menus still follow the pointer (retail on local LSB, 2026-12-03, #770); set-aside ones are not drawn.
            if (_suspended) return false;
            (StockUiSettingKey Key, int Value)? edit = null;
            bool changed = false, hovered = false, over;
            lock (_sync)
            {
                if (_sliderMenu != null && _sliderButton != null && ReferenceEquals(Top, _sliderMenu))
                {
                    edit = SliderValueAt(_sliderMenu, _sliderPlacement, _sliderButton, x);
                }
                over = TryHit(x, y, out var menu, out var button, out _);
                if (_sliderMenu == null && over && button != null && menu!.TakesDeliveryPointer(button.ButtonId, click: false) && ReferenceEquals(menu, Top) && !IsPageArrow(menu!, button) && !IsQuestLogArrow(menu!, button)
                    && !menu!.IsQuantity && menu.SelectedButtonId != button.ButtonId)
                {
                    menu.SelectedButtonId = button.ButtonId;
                    changed = hovered = true;
                }
            }
            if (edit is { } e) changed |= ApplyEdit(e.Key, e.Value);
            if (changed) Changed?.Invoke();
            // The pointer onto another row ticks, as the keys' cursor does (retail se1, #1075).
            if (hovered) SoundCue?.Invoke(StockUiSoundCue.CursorMove);
            return over;
        }

        /// <summary>
        /// A mouse button was pressed (screen pixels). Returns true when the press was the menus' (it landed on an
        /// open menu window), in which case it is not game input. Left on an entry selects and activates it (a
        /// parent menu still on screen first closes the windows opened from it; a slider takes the value under the
        /// pointer and follows it until release; a page arrow turns the page); right over a menu cancels, as the
        /// Cancel key does. Each plays the sound its key would (retail, #1075).
        /// </summary>
        public bool OnMouseDown(MouseButton mouseButton, float x, float y)
        {
            if (mouseButton is not (MouseButton.Left or MouseButton.Right) || CursorHasInput) return false;
            StockUiOpenMenu[] closed = Array.Empty<StockUiOpenMenu>();
            (StockUiSettingKey Key, int Value)? edit = null;
            bool activate = false, changed = false;
            StockUiSoundCue? cue = null;
            lock (_sync)
            {
                if (!TryHit(x, y, out var menu, out var button, out var placement)) return false;
                _pressesTaken |= mouseButton;
                if (button != null && !menu!.TakesDeliveryPointer(button.ButtonId, click: true)) button = null;
                // A right press cancels (below, outside the lock); a left press on a window's body only stops there.
                if (mouseButton == MouseButton.Left && button != null && menu != null)
                {
                    var top = Top!;
                    // A prompt takes its own answer only; the windows behind it wait.
                    if (top.IsPrompt && !ReferenceEquals(top, menu)) return true;
                    if (!ReferenceEquals(top, menu))
                    {
                        // Clicking an entry of a parent window still on screen leaves the windows opened from it.
                        int index = Array.IndexOf(_open, menu);
                        closed = _open[(index + 1)..];
                        foreach (var m in closed) Remember(m);
                        _open = _open[..(index + 1)];
                        changed = true;
                    }

                    // A click raises the sound its key would (#1075): a page turn the menu-open chime, a step the cursor tick.
                    if (IsPageArrow(menu, button))
                    {
                        if (FlipPage(menu, button.X < 0 ? -1 : 1))
                        {
                            changed = true;
                            cue = StockUiSoundCue.MainMenuOpen;
                        }
                    }
                    else if (IsQuestLogArrow(menu, button))
                    {
                        TurnQuestLogPage(menu, button.ButtonId == StockUiQuestLog.NextPageButton ? 1 : -1);
                        changed = true;
                        cue = StockUiSoundCue.CursorMove;
                    }
                    else if (menu.IsQuantity && button.ButtonId != StockUiShop.QuantityField)
                    {
                        if (AdjustQuantity(menu, button.ButtonId))
                        {
                            changed = true;
                            cue = StockUiSoundCue.CursorMove;
                        }
                    }
                    else
                    {
                        changed |= menu.SelectedButtonId != button.ButtonId;
                        menu.SelectedButtonId = button.ButtonId;
                        if (menu.ConfigPage is { } page && page.TryGetSlider(button.ButtonId, out _))
                        {
                            _sliderMenu = menu;
                            _sliderButton = button;
                            _sliderPlacement = placement;
                            edit = SliderValueAt(menu, placement, button, x);
                        }
                        else
                        {
                            activate = true;
                        }
                    }
                }
            }

            if (mouseButton == MouseButton.Right)
            {
                CancelWithCue();
                return true;
            }
            foreach (var m in closed)
            {
                m.Cancelled = true;
                m.Prompt?.TrySetResult(false);
            }
            if (edit is { } e) changed |= ApplyEdit(e.Key, e.Value);
            if (changed) Changed?.Invoke();
            if (cue is { } c) SoundCue?.Invoke(c);
            if (activate) ConfirmWithCue();
            return true;
        }

        /// <summary>
        /// A mouse button was released. Ends a slider drag; returns true when the matching press was the menus'
        /// (so the release is not game input either).
        /// </summary>
        public bool OnMouseUp(MouseButton mouseButton, float x, float y)
        {
            lock (_sync)
            {
                if (mouseButton == MouseButton.Left)
                {
                    _sliderMenu = null;
                    _sliderButton = null;
                }
                bool taken = (_pressesTaken & mouseButton) != 0;
                _pressesTaken &= ~mouseButton;
                return taken;
            }
        }

        /// <summary>
        /// The mouse wheel turned over the screen (<paramref name="delta"/> in notches, positive away from the
        /// player). Over a scrolling list it scrolls by one entry a notch (no wrap); over any other menu it is only
        /// swallowed (not the camera's zoom). Returns true when the pointer is over an open menu.
        /// </summary>
        public bool OnMouseWheel(float x, float y, float delta)
        {
            if (CursorHasInput) return false;
            bool changed = false;
            lock (_sync)
            {
                if (!TryHit(x, y, out var menu, out _, out _)) return false;
                if (menu is { IsQuantity: true } && delta != 0)
                {
                    int steps = Math.Max(1, (int)Math.Round(Math.Abs(delta)));
                    for (int i = 0; i < steps; i++) changed |= AdjustQuantity(menu, delta > 0 ? StockUiShop.QuantityUpButton : StockUiShop.QuantityDownButton);
                }
                else if (menu is { CanScroll: true } && delta != 0)
                {
                    int steps = Math.Max(1, (int)Math.Round(Math.Abs(delta)));
                    int maxFirst = Math.Max(0, menu.Rows.Count - menu.VisibleRows);
                    int first = Math.Clamp(menu.FirstRow + (delta > 0 ? -steps : steps), 0, maxFirst);
                    if (first != menu.FirstRow)
                    {
                        BeginScroll(menu, first);
                        changed = true;
                    }
                }
            }
            if (changed) Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Whether a screen point is over an entry the pointer can click (retail then shows its hover pointer).
        /// </summary>
        public bool IsOverEntry(float x, float y)
        {
            if (_open.Length == 0) return false;
            lock (_sync) return TryHit(x, y, out _, out var button, out _) && button != null;
        }

        /// <summary>
        /// The topmost visible menu under a screen point and the entry there (null over the window's body). Page
        /// arrows sit outside their frame, so buttons are tested before the frame.
        /// </summary>
        private bool TryHit(float x, float y, out StockUiOpenMenu? menu, out UiMenuButton? button, out StockUiMenuPlacement placement)
        {
            var placements = _placements;
            var open = _open;
            for (int i = placements.Length - 1; i >= 0; i--)
            {
                var p = placements[i];
                if (Array.IndexOf(open, p.Menu) < 0 || p.Scale <= 0) continue;
                float lx = (x - p.X) / p.Scale, ly = (y - p.Y) / p.Scale;
                UiMenuButton? hit = null;
                foreach (var b in p.Menu.Menu.Buttons)
                {
                    if (lx >= b.X && ly >= b.Y && lx < b.X + b.Width && ly < b.Y + b.Height && IsClickable(p.Menu, b))
                    {
                        hit = b;
                        break;
                    }
                }
                var frame = p.Menu.Menu.Frame;
                if (hit != null || (lx >= 0 && ly >= 0 && lx < frame.Width && ly < frame.Height))
                {
                    menu = p.Menu;
                    button = hit;
                    placement = p;
                    return true;
                }
            }
            menu = null;
            button = null;
            placement = default;
            return false;
        }

        /// <summary>
        /// Buttons the pointer can take: those the cursor can reach (list rows only while they show an entry) and a
        /// paged menu's page arrows (drawn outside the frame only on paged menus).
        /// </summary>
        private static bool IsClickable(StockUiOpenMenu menu, UiMenuButton button) =>
            IsPageArrow(menu, button) || IsQuestLogArrow(menu, button) || (menu.IsQuantity && !IsOutsideFrame(menu, button))
            || (IsSelectable(button) && IsPopulated(menu, button.ButtonId) && !IsOutsideFrame(menu, button));

        private static bool IsOutsideFrame(StockUiOpenMenu menu, UiMenuButton button) =>
            button.X < 0 || button.X >= menu.Menu.Frame.Width;

        private static bool IsPageArrow(StockUiOpenMenu menu, UiMenuButton button) =>
            menu.PageRing.Count > 1 && IsOutsideFrame(menu, button);

        /// <summary>A slider's value at a screen x: the share of the bar left of the pointer, snapped to the setting's step.</summary>
        private (StockUiSettingKey Key, int Value)? SliderValueAt(StockUiOpenMenu menu, StockUiMenuPlacement placement, UiMenuButton button, float x)
        {
            if (menu.ConfigPage is not { } page || !page.TryGetSlider(button.ButtonId, out var slider) || button.Width <= 0) return null;
            var d = slider.Definition;
            int step = Math.Max(1, d.Step);
            var track = page.SliderTrack ?? (0, button.Width, 0, 0);
            float fraction = track.Width <= 0 ? 0f : Math.Clamp(((x - placement.X) / placement.Scale - button.X - track.Left) / track.Width, 0f, 1f);
            int value = d.Clamp(d.Min + (int)Math.Round(fraction * (d.Max - d.Min) / step) * step);
            return value != GetSetting(slider.Key) ? (slider.Key, value) : null;
        }

        private bool ApplyEdit(StockUiSettingKey key, int value)
        {
            SetSetting(key, value);
            lock (_sync)
            {
                if (Top is { } top) Refresh(top);
            }
            return true;
        }

        #endregion
    }
}

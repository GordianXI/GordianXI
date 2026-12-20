// src/Gordian.App/Graphics/StockUiHud.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Composes the stock 2D HUD each frame: decides which persistent windows show, places them through the
    /// session's <see cref="StockUiLayout"/> (shared with <c>/uilayout</c>), and draws them with a
    /// <see cref="StockUiRenderer"/>.
    /// UI resources load once in the background; the HUD draws nothing until they are ready.
    /// </summary>
    public sealed class StockUiHud
    {
        private volatile UiResourceLibrary? _library;
        private volatile UiFont? _font;
        private volatile StatusIconLibrary? _statusIcons;
        private volatile StockUiLogFont? _logFont;
        private int _loadStarted;
        private ResourceManager? _resources;
        private int _skinReloading;
        // ResourceManager.CacheGeneration the current library was read under; a change (a VFS reload) reloads it.
        private int _libraryGeneration;

        /// <summary>The layout used for the last frame (the session's shared layout, see StockUiLayoutStore).</summary>
        public StockUiLayout Layout { get; private set; } = new();

        /// <summary>The session's config-menu settings (log window lines, party icons...).</summary>
        public StockUiSettings Settings { get; private set; } = new();

        /// <summary>
        /// The scale of the display the viewport is on (its window's render scaling, #696), handed to the session's layout
        /// each frame (<see cref="StockUiLayout.DisplayScale"/>).
        /// </summary>
        public float DisplayScale { get; set; } = 1.0f;

        /// <summary>Master switch for the whole stock HUD.</summary>
        public bool Enabled { get; set; } = true;

        public UiResourceLibrary? Library => _library;

        /// <summary>The unlocked-UI drag state used for the last frame (the session's, see PlayerActionService.UiDrag).</summary>
        public StockUiDragController Drag { get; private set; } = new();

        /// <summary>
        /// Whether the last frame drew the hover pointer (the pointer over a clickable menu entry), in which case the
        /// viewport hides the system cursor; otherwise the system cursor is the arrow.
        /// </summary>
        public bool PointerDrawn { get; private set; }

        /// <summary>
        /// Whether the pointer is hidden until the mouse moves (Cancel with no menu open, #605): the viewport shows no system
        /// cursor. Read from the session's <c>StockUiPointer</c> each frame.
        /// </summary>
        public bool PointerHidden { get; private set; }

        /// <summary>The zoning overlay's opacity (0 clear, 1 black), drawn over the scene and the interface (<see cref="Gordian.Engine.Ui.ZoneLoadingScreen"/>).</summary>
        public float LoadingOpacity { get; set; }

        /// <summary>Whether the view counts as loading this frame, which shows retail's "Downloading data ..." over the black (<see cref="ZoneLoadingIndicator"/>).</summary>
        public bool LoadingIndicatorVisible { get; set; }

        /// <summary>Whether the view is zoning (fading out or black): the interface and name plates are not drawn.</summary>
        public bool InterfaceHidden { get; set; }

        /// <summary>Where the camera looks, in degrees clockwise from north: the compass turns with it (#485).</summary>
        public float CameraBearing { get; set; }

        private long _loadingIndicatorSince;

        /// <summary>The stock elements hidden at run time this frame (<see cref="StockUiVisibilityState"/>, #29).</summary>
        private StockUiElement _hiddenElements;

        /// <summary>Whether the character is in a party this frame: the party window then counts as Party, else as Vitals.</summary>
        private bool _inParty;

        /// <summary>
        /// Starts loading the UI resources in the background (idempotent).
        /// </summary>
        public void EnsureLoading(ResourceManager? resources)
        {
            if (resources == null || Interlocked.CompareExchange(ref _loadStarted, 1, 0) != 0) return;
            _resources = resources;
            int generation = resources.CacheGeneration;
            Task.Run(() =>
            {
                try
                {
                    var library = UiResourceLibrary.Load(resources, Layout.WindowSkin);
                    if (library == null) return;
                    _font = UiFont.FromLibrary(library);
                    _statusIcons = StatusIconLibrary.Load(resources);
                    _logFont = StockUiLogFont.FromLibrary(library);
                    // Item descriptions wrap with the log font they are drawn in (StockUiTextLayout).
                    if (_logFont is { } wrapFont) StockUiItemDescription.FontMeasure = StockUiTextBoxes.Measure(_font!, wrapFont);
                    _libraryGeneration = generation;
                    _library = library;
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Ui, $"Failed to load stock UI resources: {ex.Message}");
                }
            });
        }

        /// <summary>
        /// Reloads the UI resources in the background when the layout's window skin (1-8) changed (the config menu's
        /// "Window Type", or <c>/uilayout skin</c>) or the resource caches were cleared by a VFS reload; the current
        /// library draws until the new one is ready. A new library makes the renderer drop its uploaded textures.
        /// </summary>
        private void EnsureWindowSkin(UiResourceLibrary current, int skin)
        {
            var resources = _resources;
            if (resources == null) return;
            int generation = resources.CacheGeneration;
            bool reloaded = generation != _libraryGeneration;
            if ((current.WindowSkin == skin && !reloaded) || Interlocked.CompareExchange(ref _skinReloading, 1, 0) != 0) return;
            Task.Run(() =>
            {
                try
                {
                    var library = UiResourceLibrary.Load(resources, skin);
                    if (library == null) return;
                    _font = UiFont.FromLibrary(library);
                    _logFont = StockUiLogFont.FromLibrary(library);
                    // Item descriptions wrap with the log font they are drawn in (StockUiTextLayout).
                    if (_logFont is { } wrapFont) StockUiItemDescription.FontMeasure = StockUiTextBoxes.Measure(_font!, wrapFont);
                    if (reloaded) _statusIcons = StatusIconLibrary.Load(resources);
                    _library = library;
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Ui, $"Failed to load window skin {skin}: {ex.Message}");
                }
                finally
                {
                    // Also on failure: a reload that cannot read the UI DATs keeps the current library, not retry each frame.
                    _libraryGeneration = generation;
                    Interlocked.Exchange(ref _skinReloading, 0);
                }
            });
        }

        /// <summary>
        /// Draws the HUD for a session over the framebuffer's current contents. <paramref name="targetCursor"/> is the
        /// screen point of the target's overhead point, when the target is on screen; <paramref name="namePlates"/> are
        /// the overhead points of the entities drawn this frame, where their names go. The target cursor sits above the
        /// target's name, or on the overhead point when it has none.
        /// </summary>
        public void Render(StockUiRenderer renderer, CharacterSession? session, Framebuffer framebuffer, uint width, uint height,
            Vector2? targetCursor = null, IReadOnlyList<NamePlateAnchor>? namePlates = null, Vector2? subTargetCursor = null)
        {
            var library = _library;
            PointerHidden = session?.ActionService.UiPointer.Hidden ?? false;
            if (!Enabled || library == null || session == null)
            {
                PointerDrawn = false;
                _statusIconsDrawn = null;
                return;
            }
            // In the event message mode the waiting line is on the screen, not in the log (#1192 round 1).
            _dialogWaiting = session.Events.IsWaitingForConfirm && !session.Events.IsCutsceneHud;
            _dialogMark = session.Events.DialogLogMark;
            _dialogEnd = session.Events.DialogLogEnd;
            Layout = session.ActionService.UiLayout;
            Layout.DisplayScale = DisplayScale;
            Settings = session.ActionService.UiSettings;
            Drag = session.ActionService.UiDrag;
            EnsureWindowSkin(library, Layout.WindowSkin);
            Drag.BeginFrame(Layout, width, height);
            session.ActionService.UiPointer.SetSurface(width, height);
            // The windows with a size but no place of their own (#621 round 2): the help bar, item info, the prompts on the log,
            // the Check comment and the event text.
            renderer.OwnWindowScale = _ownWindowScale ??= OwnWindowScale;

            var menus = session.ActionService.Menus;
            if (!ReferenceEquals(menus.Library, library)) menus.Library = library;
            renderer.HintLabel = menus.HintLabel;
            renderer.HintFont = _font;
            if (menus.ConfigRowText == null && _resources is { } strings)
            {
                // The list pages' row text comes from the config row table (ROM/165/74).
                menus.ConfigRowText = i => strings.TryGetString(DMsgCategory.MenuConfigRows, i, out var text) ? text : null;
                menus.MenuHelpText = i => strings.TryGetString(DMsgCategory.MenuHelp, i, out var help) ? help : null;
                // The window titles (ROM/165/76) for the help bar's title box (#313).
                menus.MenuTitleText = i => strings.TryGetString(DMsgCategory.MenuTitles, i, out var title) ? title : null;
                // A selected status icon's name (ROM/180/102) and its help line and cancel flag (ROM/119/57; #952).
                session.Chat.StatusName = i => strings.TryGetString(DMsgCategory.StatusNames, i, out var name) ? name : null;
                session.Chat.StatusInfo = i => strings.StatusInfo?[i];
                session.Chat.StatusIconAt = StatusIconAt;
                // The menus' own texts (ROM/165/72): "Examine %s?", "Remove piece.", the equipment set prompts (#91, #92).
                menus.MenuMessageText = i => strings.TryGetString(DMsgCategory.MenuMessages, i, out var text) ? text : null;
                // The menus' notices (ROM/165/73, XISTRING): "You offer to trade with %s." (#756).
                var notices = Gordian.Core.Resources.Tables.MenuNoticeTable.Load(strings.LoadDatBytes);
                menus.MenuNoticeText = i => notices?[i] is { Length: > 0 } notice ? notice : null;
                // The Status window's currency names (ROM/165/77, #487).
                menus.MenuStringText = i => strings.TryGetString(DMsgCategory.MenuStrings, i, out var text) ? text : null;
                // Job Points' and Alter Ego Points' names and info lines (ROM/314/62, ROM/384/121; #487 round 1).
                menus.JobPointText = i => strings.TryGetString(DMsgCategory.JobPointStrings, i, out var text) ? text : null;
                menus.AlterEgoText = i => strings.TryGetString(DMsgCategory.AlterEgoStrings, i, out var text) ? text : null;
                // Merit Points' categories and merits (ROM/169/75, #491).
                menus.MeritText = i => strings.TryGetString(DMsgCategory.MeritStrings, i, out var text) ? text : null;
                menus.JobGiftText = i => strings.TryGetString(DMsgCategory.JobGiftStrings, i, out var text) ? text : null;
                // The Status window's Profile (#23): the title (ROM/180/78) and the home point's compact zone name (ROM/165/85).
                menus.TitleName = i => strings.TryGetString(DMsgCategory.Titles, i, out var title) ? title : null;
                menus.ZoneCompactName = i => strings.TryGetString(DMsgCategory.ZoneNamesCompact, i, out var zone) ? zone : null;
                // The Map window's Change Map lists (#23): zone names (ROM/165/84) and region names (ROM/165/78).
                menus.ZoneName = i => strings.TryGetString(DMsgCategory.ZoneNames, i, out var zone) ? zone : null;
                menus.RegionName = i => strings.TryGetString(DMsgCategory.RegionNames, i, out var region) ? region : null;
                // The conquest map's zone labels (#488): the short zone names (ROM/165/83, "Onzozo Lbrth.").
                menus.ZoneShortName = i => strings.TryGetString(DMsgCategory.ZoneNamesShort, i, out var zone) ? zone : null;
            }
            if (session.ActionService.MountName == null && _resources is { } mountStrings)
            {
                // The mount list and /mount (#87): names and help lines by mount id (ROM/351/84, 85).
                session.ActionService.MountName = i => mountStrings.TryGetString(DMsgCategory.MountNames, i, out var name) ? name : null;
                session.ActionService.MountHelp = i => mountStrings.TryGetString(DMsgCategory.MountHelp, i, out var help) ? help : null;
            }
            if (menus.PlayerMapPoint == null)
            {
                // Where a map marker being placed starts (#1029): the character's map point on the map shown.
                menus.PlayerMapPoint = (zone, map) => PlayerMapPoint(session, zone, map);
            }
            if (session.ActionService.MapSquare == null)
            {
                // The <pos> placeholder (#387): the character's map grid square, as the compass shows it.
                session.ActionService.MapSquare = () => CharacterGrid(session);
            }
            if (session.ActionService.ZoneName == null && _resources is { } zoneStrings)
            {
                // The Mog House exit's area list (#354): zone names by zone id (ROM/165/84).
                session.ActionService.ZoneName = i => zoneStrings.TryGetString(DMsgCategory.ZoneNames, i, out var name) ? name : null;
            }
            if (_resources is { } game && session.Chat.GameDirectory() == null)
            {
                // /importretail reads the install's USER folder (read-only).
                string directory = game.GameDirectory;
                session.Chat.GameDirectory = () => directory;
            }
            if (menus.ItemLookup == null && _resources is { } items)
            {
                // The shop windows' names, stack sizes, icons and descriptions come from the item DATs.
                menus.ItemLookup = id => items.TryGetItem(id, out var record) ? record : null;
                Gordian.Engine.Ui.StandardMessages.ItemLookup ??= menus.ItemLookup;
                // The item description's augment page (#800): the augment strings (ROM/220/58) and the bundled augment table
                // (ROM/118/114), bound again with each session's lookup so an install switch reads the new install.
                StockUiAugments.Bundles = () => items.AugmentBundles;
                StockUiAugments.Strings = row => items.TryGetString(DMsgCategory.AugmentStrings, row, out var text) ? text : null;
                menus.MogHouseLayout.InfoOf = items.GetFurnitureInfo;
                menus.MogHouseLayout.ActorOf = items.GetFurnitureActor;
                menus.OnMogHouseFurnitureChanged();
            }
            if (menus.KeyItemCatalog == null && _resources is { } keyItems)
            {
                // The Key Items window's categories, names and descriptions (ROM/175/35, #91), read once when first opened.
                var catalog = new Lazy<StockUiKeyItemCatalog?>(() => StockUiKeyItemCatalog.FromTable(keyItems.GetDMsgTable(DMsgCategory.KeyItems)));
                menus.KeyItemCatalog = () => catalog.Value;
            }
            if (menus.RoeTables == null && _resources is { } roeResources)
            {
                // The Records of Eminence objectives and categories (ROM/307/16, ROM/307/24; #493), read once on first use.
                menus.RoeTables = () => roeResources.RecordsOfEminence;
            }
            if (menus.QuestLogCatalog == null && _resources is { } questLog)
            {
                // The Missions and Quests windows' names and texts (the quest and mission d_msg tables, #488), read per book.
                var catalog = StockUiQuestLogCatalog.FromTables(questLog.GetDMsgTable);
                menus.QuestLogCatalog = () => catalog;
            }

            renderer.Begin(library);
            // An event's screen fades (#165): the 3D scene's under the interface (and its 0x72 flashes, #192), then the interface's own.
            var presentation = session.Events.Presentation;
            renderer.DrawScreenTint(width, height, presentation.SceneColor);
            renderer.DrawScreenFlash(width, height, presentation.SceneFlash);
            renderer.Opacity = presentation.InterfaceOpacity;
            var groups = GroupParty(session);
            // Elements an addon, an ImGui replacement or /stockui hides this frame (#29); hidden like a /uilayout hide.
            _hiddenElements = session.ActionService.UiVisibility.Hidden;
            _inParty = groups.InGroup;
            // An event's message mode (opcode 0x67) hides the HUD windows and shows the event's lines on the screen instead; name plates stay (the retail recording shows them through the aerial shots).
            bool cutscene = session.Events.IsCutsceneHud;
            NamePlateBounds? targetPlate = null, subTargetPlate = null;
            // Zoning (#350): retail closes the interface and the name plates the moment the player crosses, before the scene
            // fades, and opens them again as the next zone starts to fade in (the 2026-10-11 retail recording).
            bool zoning = InterfaceHidden;
            // Your own party's ids, for the plates' and the target window's party cyan; reused each frame (#724).
            var ownParty = _ownPartyIds;
            ownParty.Clear();
            foreach (var member in groups.Own) ownParty.Add(member.ServerId);
            if (namePlates != null && _font is { } plateFont && !zoning && (_hiddenElements & StockUiElement.NamePlates) == 0)
            {
                // The plates belong to the scene: they fade to black with it (the fdo? / fdi? fades) and come back with it.
                var scene = presentation.SceneColor;
                renderer.Opacity = presentation.InterfaceOpacity * Math.Clamp((scene.X + scene.Y + scene.Z) / 3f, 0f, 1f);
                targetPlate = StockUiNamePlates.Draw(renderer, library, plateFont, session, namePlates, ownParty, width, height, out subTargetPlate, Layout.NamePlateScale);
                renderer.Opacity = presentation.InterfaceOpacity;
            }
            long now = Stopwatch.GetTimestamp();
            Vector2? targetTip = null;
            bool cursorsHidden = (_hiddenElements & StockUiElement.TargetCursor) != 0;
            if (targetCursor is { } cursor && session.ActionService.CurrentTarget != null && !cutscene && !zoning && !cursorsHidden)
            {
                targetTip = CursorTip(cursor, targetPlate);
                StockUiTargetWindow.DrawCursor(renderer, library, targetTip.Value, Layout.EffectiveScale, now);
            }
            if (subTargetCursor is { } subCursor && session.ActionService.SubTargeting is { } picking && !cutscene && !cursorsHidden)
            {
                // The sub-target cursor (#240): the target cursor in violet; on your own target it sits 12 px above
                // that target's cursor (retail capture 2026-10-11, maintainer: video frames at 2556 x 1434, 1:1).
                var tip = CursorTip(subCursor, subTargetPlate);
                if (picking.Current.ServerId == session.ActionService.CurrentTarget?.ServerId && targetTip is { } shared)
                {
                    tip = shared - new Vector2(0, SubTargetCursorRise * Layout.EffectiveScale);
                }
                StockUiTargetWindow.DrawCursor(renderer, library, tip, Layout.EffectiveScale, now, SubTargetTint(session.ActionService.SubTargetBand));
            }
            // The Map window's map goes under the party, log and target windows (retail round 1 image-4: the chat over the map).
            _mapDrawn = false;
            // The status icons the mouse can point at are only those drawn this frame (#952), published once the frame is done
            // (the mouse reads them on another thread, and must not find none halfway through a frame).
            _statusIconsBuilding = null;
            if (!zoning && !cutscene && (_hiddenElements & StockUiElement.Menus) == 0) DrawMap(renderer, library, session, width, height);
            // The event map (#168) likewise goes over the scene and under the HUD, in a cutscene too (the intro's map tutorial).
            if (!zoning) DrawEventMap(renderer, library, session, width, height);
            if (zoning)
            {
                // Nothing but the black and the loading sprite below. A result box up as the zone began doesn't collapse after it
                // (PR #1388 review).
                _synthesisResultEffect.Reset();
            }
            else if (!cutscene)
            {
                _rollColumns.Clear();
                var party = DrawPartyWindow(renderer, library, session, groups, width, height);
                _partyPlacement = party?.Placement;
                DrawAllianceWindows(renderer, library, session, groups, width, height);
                DrawLogWindows(renderer, library, session, party, width, height);
                DrawRollColumns(renderer);
                if (party?.Pet is { } petRow) DrawPetRow(renderer, session, petRow);
                DrawTargetWindow(renderer, library, session, party?.Placement, ownParty, width, height);
                DrawStatusIcons(renderer, library, session, width, height);
            }
            else
            {
                // The log stays up while an event line waits for Confirm, even in the event message mode (#369), and while
                // a chat line is open on it (#780).
                if (!session.Events.HidesLog) DrawLogWindows(renderer, library, session, null, width, height);
                if (session.Events.EventText is { } eventText) DrawEventText(renderer, eventText, width, height);
            }
            if (!zoning)
            {
                // Every window drawn from here on (menus, the item info window and other boxes they draw) hides the compass (#506).
                int coverFrom = renderer.DrawnWindows.Count;
                // The menus at the top left that the player has not moved go below the help bar, whatever its size (#621 round 2).
                if (!cutscene && (_hiddenElements & StockUiElement.Menus) == 0 && menus.OpenMenus.Count > 0 && !menus.Suspended && !session.Chat.HidesMenus
                    && StockUiHelpBar.AuthoredEdges(library) is { } helpEdges)
                {
                    renderer.HelpBarAuthoredTop = helpEdges.Top;
                    renderer.HelpBarAuthoredBottom = helpEdges.Bottom;
                    renderer.HelpBarBottom = StockUiHelpBar.OnScreenBottom(library, renderer.ScaleOf(StockUiWindowIds.HelpBar, Layout.EffectiveScale), width, height);
                }
                DrawMogHouseLayout(renderer, library, menus, width, height);
                DrawMenus(renderer, library, session, menus, width, height);
                if ((_hiddenElements & StockUiElement.Menus) == 0) DrawEventWindows(renderer, library, session, menus, width, height);
                else _synthesisResultEffect.Reset();
                if (!cutscene && (_hiddenElements & StockUiElement.Menus) == 0) DrawActionHelpBar(renderer, library, session, width, height);
                if (!cutscene) DrawMacros(renderer, library, session, width, height);
                if (!cutscene && (_hiddenElements & StockUiElement.Menus) == 0)
                {
                    DrawPartyHelpBar(renderer, library, session, width, height);
                    DrawStatus(renderer, library, session, width, height);
                    DrawAuctionHelpBar(renderer, library, session, width, height);
                    DrawBlueMagicHelpBar(renderer, library, session, width, height);
                    DrawRoe(renderer, library, session, width, height);
                    DrawVitals(renderer, library, session, width, height);
                    // Last: the help bar for an open menu whose window drew none of its own (#313).
                    DrawMenuHelpBar(renderer, library, session, width, height);
                    DrawLingeringHelpBar(renderer, library, session, width, height);
                }
                if (!cutscene && Drag.Unlocked) DrawResizePlaceholders(renderer, library, session, width, height);
                // The server's FreezeFlag (S2C 0x037) removes the compass while it holds the player (XiPackets, #511).
                // Nor is it drawn over the Map window's map (#1030: retail).
                // The full-screen log covers it (retail, 2026-12-11, #1083).
                if (!cutscene && (_hiddenElements & StockUiElement.Compass) == 0 && !session.LocalPlayer.IsServerFrozen && !_mapDrawn
                    && !session.Chat.FullLogOpen)
                {
                    // Under the window effect panels drawn this frame, which cover it (PR #1388 review).
                    int compassFrom = renderer.Mark();
                    DrawCompass(renderer, library, session, coverFrom, width, height);
                    if (renderer.EffectPanelsFrom is { } panels) renderer.MoveUnder(compassFrom, panels);
                }
            }
            // The windows drawn this frame that have a size but no place of their own get their resize handles (#621 round 2).
            foreach (var w in renderer.ResizableWindows)
            {
                Drag.Register(w.WindowId, w.Frame, w.At, w.At.X, w.At.Y, w.Width, w.Height, fixedCorner: w.FixedCorner);
            }
            bool unlocked = Drag.Unlocked;
            if (unlocked)
            {
                var button = StockUiDragOverlay.ResetButtonRect(_font, width, Layout.EffectiveScale);
                Drag.RegisterButton(StockUiDragController.ResetPositionsButton, button.X, button.Y, button.Width, button.Height, Layout.EffectiveScale);
            }
            Drag.EndFrame();
            if (unlocked)
            {
                // The opt-in alignment grid (#211) goes under the outlines.
                if (Layout.ShowGrid) StockUiDragOverlay.DrawGrid(renderer, width, height, StockUiSnap.CellPixels(Layout.GridSize, Layout.EffectiveScale));
                // A window being resized (#621) shows its scale beside its id.
                string? resizing = Drag.ResizingWindow;
                float resizingScale = resizing != null && Drag.TryGetDragScale(resizing, out float scale) ? scale : 1;
                StockUiDragOverlay.Draw(renderer, _font, Drag.Regions, Drag.HoveredWindow, Drag.DraggingWindow, Drag.HoveredHandle, resizing, resizingScale);
            }
            PointerDrawn = DrawPointer(renderer, session);
            if (LoadingOpacity > 0f)
            {
                // Zoning (#36): the scene and the interface go black together.
                renderer.Opacity = 1f;
                renderer.DrawScreenTint(width, height, new Vector3(1f - Math.Clamp(LoadingOpacity, 0f, 1f)));
            }
            DrawLoadingIndicator(renderer, library, width, height);
            _statusIconsDrawn = _statusIconsBuilding;
            renderer.End(framebuffer, width, height);
        }

        private Func<string, float>? _ownWindowScale;

        /// <summary>
        /// A window's screen scale (#621): the global scale times its own, or the transient scale while its resize handle is
        /// dragged. The renderer reads it for the windows with a size but no place of their own (<see cref="StockUiRenderer.OwnWindowScale"/>).
        /// </summary>
        private float OwnWindowScale(string windowId) =>
            Math.Max(0.1f, Layout.EffectiveScale * (Drag.TryGetDragScale(windowId, out float dragging) ? dragging : Layout.WindowScale(windowId)));

        /// <summary>The event text's place while none shows (#621 round 2): the message mode's own default (x 80, y 340).</summary>
        private const float EventTextDefaultX = 80, EventTextDefaultY = 340;

        private static readonly string[] EventTextSample = { "Event text" };

        /// <summary>
        /// While the UI is unlocked, the windows with a size of their own that have nothing to show are drawn empty so their
        /// handles can be reached (#621 round 2): the help bar at its place on the screen (no menu open), the prompt on the log
        /// (none open) and a line of event text at the message mode's default place. The item info window and the Check comment
        /// get theirs when a menu shows them.
        /// </summary>
        private void DrawResizePlaceholders(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            if (_font is not { } font) return;
            var menus = session.ActionService.Menus;
            if ((_hiddenElements & StockUiElement.Menus) == 0)
            {
                if (renderer.HelpBarsDrawn == 0) StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, string.Empty, null, Layout.EffectiveScale, width, height);
                if (!menus.OpenMenus.Any(m => m.IsPrompt) && _logTop is { } logTop && library.TryGetMenu(PromptPlaceholderMenu, out var prompt))
                {
                    float ps = renderer.ScaleOf(StockUiWindowIds.Prompt, Layout.EffectiveScale);
                    var (x, y) = StockUiWindowPlacement.OnLog(prompt.Frame, _window1Left.X, logTop, ps, width, height);
                    var at = new StockUiPlacement(x, y, ps, false);
                    renderer.DrawMenu(prompt, at, includeButtons: false, opaqueBody: true);
                    renderer.ReportResizable(StockUiWindowIds.Prompt, prompt.Frame, at, prompt.Frame.Width * ps, prompt.Frame.Height * ps, UiAnchor.BottomLeft);
                }
            }
            DrawEventLines(renderer, EventTextSample, EventTextDefaultX, EventTextDefaultY, height);
        }

        /// <summary>The prompt drawn empty on the log while the UI is unlocked (the stock yes / no window).</summary>
        private const string PromptPlaceholderMenu = "comyn";

        /// <summary>
        /// Retail's loading indicator (#350) in the bottom-right corner while the view is loading: the menu DAT's own
        /// "Downloading data ..." sprite (<see cref="ZoneLoadingIndicator"/>), its dimmed dot pair cycling, appearing with
        /// the black (<see cref="Gordian.Engine.Ui.ZoneLoadingScreen.IndicatorVisible"/>) and gone as soon as loading ends.
        /// </summary>
        private void DrawLoadingIndicator(StockUiRenderer renderer, UiResourceLibrary library, uint width, uint height)
        {
            if (!LoadingIndicatorVisible)
            {
                _loadingIndicatorSince = 0;
                return;
            }
            long now = Stopwatch.GetTimestamp();
            if (_loadingIndicatorSince == 0) _loadingIndicatorSince = now;
            int index = ZoneLoadingIndicator.ImageAt(Stopwatch.GetElapsedTime(_loadingIndicatorSince, now).TotalSeconds);
            if (!library.TryGetGroup(ZoneLoadingIndicator.GroupName, out var group) || index >= group.Images.Count) return;
            float s = Layout.EffectiveScale;
            var (x, y) = ZoneLoadingIndicator.Position(width, height, s);
            renderer.Opacity = 1f;
            renderer.DrawImage(group.Images[index], x, y, s);
            renderer.Opacity = 1f;
        }

        /// <summary>
        /// The help bar over the Magic and Abilities lists (the list's title and the selected action's help line) and over the
        /// sub-target cursor (the action's name and "Select target of spell."; the retail video, 2026-10-11), except a cursor over
        /// menus left on screen, whose own help bar shows (Switch Target, #770).
        /// </summary>
        private void DrawActionHelpBar(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            if (_font is not { } font) return;
            var actions = session.ActionService;
            if (actions.SubTargeting is { } picking)
            {
                // A cursor over menus left on screen (Switch Target, #770) keeps the menu's own help bar (retail, 2026-12-03).
                if (picking.Menus == Gordian.Engine.Actions.SubTargetMenus.Stay) return;
                // All three lines confirmed as retail's (the maintainer's round 2 check, 2026-10-12); Trade brings its own
                // "Select target to trade with." (retail on local LSB, 2026-12-03, #756), and an item from the Items windows
                // "Items" / "Select target to use item on." (#1090).
                string line = picking.Help ?? picking.Kind switch
                {
                    Gordian.Engine.Actions.ActionKind.Spell => "Select target of spell.",
                    Gordian.Engine.Actions.ActionKind.Item => "Select target of item.",
                    _ => "Select target of ability.",
                };
                StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, picking.HelpTitle ?? picking.Name, line, Layout.EffectiveScale, width, height);
                return;
            }
            if (actions.Menus.Suspended || actions.Menus.OpenMenus.LastOrDefault(m => m.IsActionList) is not { } list) return;
            // Set Spells over the Magic list draws its own help bar; only one is ever drawn (round 1, N11, image-19).
            if (actions.Menus.OpenMenus.Any(m => m.IsBlueMagicWindow)) return;
            // The Options window's bar is its own button's title and help, as any menu's ("Manual Sort" / "Manually rearrange
            // abilities.", and the spell lists' "Auto-sort"; retail 2026-12-12, #1071).
            if (actions.Menus.OpenMenus.LastOrDefault() is { IsActionOptions: true }) return;
            string title = list.ActionList == StockUiActionList.Spells ? "Magic List" : "Abilities";
            // Manual sort: the list's own "Select ... to move.", then "... to switch places with." after the first pick (#1071).
            string? help = list.IsManualSort ? actions.Menus.MenuHelpText?.Invoke(StockUiActionMenu.ManualSortHelp(list.ActionList, list.ManualSortFrom != null))
                : list.SelectedActionRow?.Help;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, title, help, Layout.EffectiveScale, width, height);
        }

        /// <summary>
        /// The help bar over the Party menu (#397, the maintainer's captures 2026-10-16): "Party" or "Party Leader" and the
        /// selected entry's help line.
        /// </summary>
        private void DrawPartyHelpBar(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (_font is not { } font || menus.Suspended || menus.OpenMenus.LastOrDefault() is not { } top) return;
            // The people lists and a person's options (#489, #490) name their purpose; their rows have no help line, so the
            // frame's help (Level Sync's "Please select the player ...") shows.
            string? title = top.HelpTitle ?? (top.Parent is { ListKind: StockUiListKind.People } list ? list.HelpTitle : null) ?? StockUiParty.TitleOf(top.Name) ?? StockUiSearch.TitleOf(top.Name);
            if (title == null) return;
            int helpId = StockUiMenuHelpBar.HelpIdOf(top);
            string? help = helpId >= 0 ? menus.MenuHelpText?.Invoke(helpId) : null;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, title, help, Layout.EffectiveScale, width, height);
        }


        /// <summary>
        /// The help bar over any open menu that drew no bar of its own this frame (#313): the window's title and the selected
        /// entry's help line (<see cref="StockUiMenuHelpBar"/>). Retail shows the bar whenever a menu is open.
        /// </summary>
        private void DrawMenuHelpBar(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (renderer.HelpBarsDrawn > 0 || _font is not { } font || menus.Suspended || session.Chat.HidesMenus
                || menus.OpenMenus.LastOrDefault() is not { } top) return;
            var (title, help) = StockUiMenuHelpBar.Of(top, menus.MenuTitleText, menus.MenuHelpText);
            if (title == null && help == null) return;
            // The main menu opened from nothing fades its help bar in over its opening (#698; the Items list's bar, opened from
            // nothing, was there from the first frame).
            float before = renderer.Opacity;
            if (menus.OpenMenus is { Count: > 0 } stack && stack[0].PageRing.Count > 0)
                renderer.Opacity = before * _windowEffects.HelpBarOpacity(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, title, help, Layout.EffectiveScale, width, height);
            renderer.Opacity = before;
        }

        /// <summary>When a help bar was last drawn (seconds, the <see cref="Stopwatch"/> clock), or NaN before any.</summary>
        private double _helpBarLastDrawn = double.NaN;

        /// <summary>The character whose help bar <see cref="_helpBarLastDrawn"/> times: another one on screen starts with none.</summary>
        private CharacterSession? _helpBarSession;

        /// <summary>
        /// The help bar drawn empty for <see cref="StockUiHelpBar.LingerSeconds"/> after the last one went away (#1127): retail
        /// keeps the title and help boxes up, empty, after a menu or the macro palette goes, then takes them down at once.
        /// </summary>
        private void DrawLingeringHelpBar(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            // Not while the menus are put away (the chat line over them): their own bar goes with them (DrawMenuHelpBar).
            bool hidden = menus.Suspended || session.Chat.HidesMenus;
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            if (!HelpBarLingers(session, renderer.HelpBarsDrawn, hidden, now) || _font is not { } font) return;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, string.Empty, null, Layout.EffectiveScale, width, height);
        }

        /// <summary>
        /// Times the empty help bar for <paramref name="session"/> at <paramref name="now"/> (seconds) after a frame's other bars
        /// (<paramref name="helpBarsDrawn"/>): any bar restarts the hold, another character on screen starts with none, and while
        /// the menus are put away (<paramref name="menusHidden"/>) none lingers. Returns whether to draw it this frame.
        /// </summary>
        internal bool HelpBarLingers(CharacterSession session, int helpBarsDrawn, bool menusHidden, double now)
        {
            if (!ReferenceEquals(session, _helpBarSession))
            {
                _helpBarSession = session;
                _helpBarLastDrawn = double.NaN;
            }
            if (helpBarsDrawn > 0)
            {
                _helpBarLastDrawn = now;
                return false;
            }
            return !menusHidden && StockUiHelpBar.Lingers(now - _helpBarLastDrawn);
        }

        /// <summary>The Map window's zone map and help bar under the open <c>map0</c> list (#23); maps decode once and stay cached.</summary>
        private void DrawMap(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (_font is not { } font || menus.Suspended || session.Chat.HidesMenus) return;
            if (menus.PannedMap is { RegionMap: { } regionMap } page)
            {
                // A Region Info page's map (#488): under the HUD's windows like the Map window's.
                StockUiRegionMapWindow.Draw(renderer, page, LoadRegionMap(regionMap), width, height, library, _logFont, Layout.EffectiveScale, Stopwatch.GetTimestamp());
                return;
            }
            if (menus.MapWindow is not { } map) return;
            _mapDrawn = true;
            var loaded = LoadZoneMap(map.MapZone, map.MapNumber);
            string zoneName = _resources != null && _resources.TryGetString(DMsgCategory.ZoneNames, map.MapZone, out var name) ? name : string.Empty;
            StockUiMapWindow.Draw(renderer, library, font, _logFont, map, loaded?.Texture, zoneName, Layout.EffectiveScale, width, height, loaded?.Origin,
                PlayerOnMap(session, map.MapZone, map.MapNumber), CharacterGrid(session), menus.MarkerList);
        }

        /// <summary>Whether the Map window's map was drawn this frame: the compass is not drawn over it (#1030).</summary>
        private bool _mapDrawn;

        /// <summary>The zone maps the Map window and the event map have loaded, with where each one's image sits.</summary>
        private readonly Dictionary<(int Zone, int Map), (Gordian.Core.Resources.Graphics.DecodedTexture Texture, Gordian.Core.Resources.Tables.ZoneMapOrigin? Origin)?> _zoneMaps = new();

        private (Gordian.Core.Resources.Graphics.DecodedTexture Texture, Gordian.Core.Resources.Tables.ZoneMapOrigin? Origin)? LoadZoneMap(int zone, int mapNumber)
        {
            var key = (zone, mapNumber);
            if (!_zoneMaps.TryGetValue(key, out var map))
            {
                map = _resources != null ? Gordian.Core.Resources.Tables.ZoneMapFiles.LoadWithOrigin(_resources, zone, mapNumber) : null;
                if (map == null) GordianLog.Warn(LogCategories.Ui, $"Zone map {zone} / {mapNumber} could not be loaded.");
                _zoneMaps[key] = map;
            }
            return map;
        }
        /// <summary>The region maps Region Info has loaded.</summary>
        private readonly Dictionary<Gordian.Core.Resources.Tables.RegionMap, Gordian.Core.Resources.Graphics.DecodedTexture?> _regionMaps = new();

        private Gordian.Core.Resources.Graphics.DecodedTexture? LoadRegionMap(Gordian.Core.Resources.Tables.RegionMap regionMap)
        {
            if (!_regionMaps.TryGetValue(regionMap, out var texture))
            {
                texture = _resources != null ? Gordian.Core.Resources.Tables.RegionMapFiles.Load(_resources, regionMap) : null;
                if (texture == null) GordianLog.Warn(LogCategories.Ui, $"Region map {regionMap} could not be loaded.");
                _regionMaps[regionMap] = texture;
            }
            return texture;
        }

        private readonly StockUiEventMapWindow _eventMap = new();

        /// <summary>The event map (#168): an event's map tutorial, or the map behind a home point list at the option under the cursor.</summary>
        private void DrawEventMap(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            if (_font is not { } font || session.Events.EventMapFocus is not { } focus || _resources == null)
            {
                _eventMap.Reset();
                return;
            }
            if (focus.MapNumber == Gordian.Engine.Events.EventMapFocus.NoMap)
            {
                _eventMap.Reset();
                return;
            }
            int mapNumber = Gordian.Core.Resources.Tables.ZoneMapFiles.Resolve(focus.Zone, focus.MapNumber);
            if (mapNumber < 0) return;
            if (LoadZoneMap(focus.Zone, mapNumber) is not { } loaded) return;
            string zoneName = _resources.TryGetString(DMsgCategory.ZoneNames, focus.Zone, out var name) ? name : string.Empty;
            _eventMap.Draw(renderer, library, font, _logFont, focus, mapNumber, loaded.Texture, loaded.Origin, zoneName, Layout.EffectiveScale, width, height);
        }

        private readonly List<StockUiCompassDot> _compassDots = new();
        private readonly List<(WorldEntity Entity, StockUiCompass.DotKind Kind)> _radarEntities = new();

        /// <summary>
        /// The compass above the log (#485): hidden while a window sits in its place (the target command menu and the like),
        /// any window drawn after the log, from <paramref name="coverFrom"/> in <see cref="StockUiRenderer.DrawnWindows"/>: a
        /// menu placement or a box a window draws beside it, such as the item info window (#506).
        /// </summary>
        private void DrawCompass(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, int coverFrom, uint width, uint height)
        {
            if (_font is not { } font) return;
            float s = Layout.EffectiveScale;
            float lineBottom = StockUiCompass.LineBottom(_logTop, height, s);
            var world = session.World;
            int weather = world.WeatherNumber;
            if (StockUiCompass.IsCovered(StockUiCompass.Bounds(lineBottom, s, StockUiCompass.WeatherIcons(weather) != null), renderer.DrawnWindows, coverFrom)) return;

            _compassDots.Clear();
            string? grid = null;
            if (world.TryGetByServerId(session.LocalPlayer.ServerId, out var me) && me != null)
            {
                StockUiCompass.RadarDots(world.GetEntitiesInRadius(me.Position, StockUiCompass.RangeYalms), me, session.Party, _radarEntities);
                foreach (var (entity, kind) in _radarEntities)
                {
                    var offset = entity.Position - me.Position;
                    if (StockUiCompass.DotOffset(offset.X, offset.Z, CameraBearing) is { } at)
                        _compassDots.Add(new StockUiCompassDot(at, kind));
                }
                grid = CompassGrid(world, me.Position);
            }
            var now = DateTime.UtcNow;
            var (hour, minute) = StockUiCompass.TimeOfDay(world.Clock, now);
            StockUiCompassWindow.Draw(renderer, library, font, CameraBearing, world.Clock.GetDayOfWeekIndex(now),
                StockUiCompass.LineText(hour, minute, grid), _compassDots, lineBottom, s, weather);
        }

        /// <summary>
        /// The map grid square of the character's position on the floor it stands on (<see cref="StockUiCompass.MapSquare"/>,
        /// <see cref="StockUiMap.FloorOf"/>, #481). Also the <c>&lt;pos&gt;</c> placeholder's, from the chat's thread (#387).
        /// </summary>
        private string? CompassGrid(WorldState world, Vector3 position) =>
            StockUiCompass.MapSquare(world.CurrentZoneId, StockUiMap.FloorOf(world, position), position.X, position.Z, ZoneMapOrigin);

        /// <summary>The character's map grid square, or null (the <c>&lt;pos&gt;</c> placeholder, #387).</summary>
        private string? CharacterGrid(CharacterSession session) =>
            session.World.TryGetByServerId(session.LocalPlayer.ServerId, out var me) && me != null ? CompassGrid(session.World, me.Position) : null;

        /// <summary>
        /// The character's world x / z and heading (wire radians, as drawn) when it stands in <paramref name="zone"/> on map
        /// <paramref name="mapNumber"/> (#481), else null.
        /// </summary>
        private static (float X, float Z, float Heading)? PlayerOnMap(CharacterSession session, int zone, int mapNumber)
        {
            var world = session.World;
            if (world.CurrentZoneId != zone || !world.TryGetByServerId(session.LocalPlayer.ServerId, out var me) || me == null) return null;
            return StockUiMap.FloorOf(world, me.Position) == mapNumber ? (me.Position.X, me.Position.Z, me.RenderHeadingRadians) : null;
        }

        /// <summary>The character's map point (map pixels) on map <paramref name="mapNumber"/> of <paramref name="zone"/>, when it stands there and the map has a known scale.</summary>
        private (float U, float V)? PlayerMapPoint(CharacterSession session, int zone, int mapNumber) =>
            PlayerOnMap(session, zone, mapNumber) is { } at && Gordian.Core.Resources.Tables.ZoneMapProjection.ScaleOf(zone, mapNumber) is float scale
                && ZoneMapOrigin(zone, mapNumber) is { } origin
                ? Gordian.Core.Resources.Tables.ZoneMapProjection.ToMap(origin, scale, at.X, at.Z)
                : null;

        /// <summary>
        /// Where each zone map's image sits, read from its DAT without decoding the image (the compass's map square). Read from
        /// the render thread and the chat's (<c>&lt;pos&gt;</c>).
        /// </summary>
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Zone, int Map), Gordian.Core.Resources.Tables.ZoneMapOrigin?> _zoneMapOrigins = new();

        private Gordian.Core.Resources.Tables.ZoneMapOrigin? ZoneMapOrigin(int zone, int map) =>
            _zoneMapOrigins.GetOrAdd((zone, map), key =>
            {
                string? path = Gordian.Core.Resources.Tables.ZoneMapFiles.PathOf(key.Zone, key.Map);
                return path != null && _resources?.LoadDatBytes(path) is { } dat ? Gordian.Core.Resources.Tables.ZoneMapProjection.ReadOrigin(dat) : null;
            });

        /// <summary>The Status window's stats side, level box and help bar while its list is open (#23).</summary>
        private void DrawStatus(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (_font is not { } font || menus.Suspended || session.Chat.HidesMenus || !menus.IsStatusOpen) return;
            StockUiStatusWindow.DrawPanels(renderer, library, font, _logFont, menus, Layout.EffectiveScale, width, height, _partyPlacement);
        }

        /// <summary>
        /// The help bar over the Auction House windows (#90; capture Aucion_House.mp4): the window's title ("Auction", "Bid" or the
        /// category, "Price Set", "Price History") and the selected entry's help line. The Sell list's item list draws its own.
        /// </summary>
        private void DrawAuctionHelpBar(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (_font is not { } font || menus.Suspended || !menus.IsAuctionOpen || menus.OpenMenus.LastOrDefault() is not { } top) return;
            if (menus.OpenMenus.Any(m => m.ItemListKind == StockUiItemListKind.AuctionSell)) return;
            var prompt = top.IsPrompt && menus.OpenMenus.Count > 1 ? top : null;
            if (StockUiAuctionWindow.HelpBar(prompt != null && !prompt.IsAuctionWindow ? menus.OpenMenus[^2] : top, menus.MenuHelpText, menus.MenuTitleText) is not { } bar) return;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, bar.Title, bar.Help, Layout.EffectiveScale, width, height);
        }

        /// <summary>The Records of Eminence lists' help bar and objective box (#493).</summary>
        private void DrawRoe(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (_font is not { } font || menus.Suspended || session.Chat.HidesMenus) return;
            StockUiStatusPagesWindow.DrawRoe(renderer, library, font, _logFont, menus, Layout.EffectiveScale, width, height);
        }

        /// <summary>The help bar over Blue Magic's Set Spells windows (#363): "Blue Magic" and the window's help line.</summary>
        /// <summary>The frame's camera, for what the HUD draws in the 3D scene.</summary>
        public Matrix4x4 ViewProjection { get; set; }

        /// <summary>The Mog House Layout's lines and cursor (#93) under any menu, and its help bar while no menu is up.</summary>
        private void DrawMogHouseLayout(StockUiRenderer renderer, UiResourceLibrary library, StockUiMenuController menus, uint width, uint height)
        {
            var layout = menus.MogHouseLayout;
            if (_font is not { } font || !layout.Active) return;
            var resources = _resources;
            StockUiMogHouseLayoutWindow.Draw(renderer, library, layout, ViewProjection, id => resources?.TryLoadFurnitureModel(id) != null, Layout.EffectiveScale, width, height, Stopwatch.GetTimestamp());
            if (menus.OpenMenus.Count == 0)
            {
                StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, StockUiMogHouseLayoutWindow.Title, StockUiMogHouseLayoutWindow.HelpLine,
                    Layout.EffectiveScale, width, height);
            }
            else if (menus.OpenMenus[^1] is { IsItemWindow: false, SelectedButton: { } button } top && menus.MenuHelpText?.Invoke(top.HelpTextIdOf(button)) is { } line)
            {
                // The Layout's menus keep its title; the safes' list names the safe under the cursor (video at 0:27-0:30).
                string title = !top.Name.Equals(StockUiMogHouse.SafeMenu, StringComparison.OrdinalIgnoreCase) ? StockUiMogHouseLayoutWindow.Title
                    : button.ButtonId == StockUiMogHouse.SafeMenuSafe2Button ? StockUiMogHouse.Safe2Title : StockUiMogHouse.SafeTitle;
                StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, title, line, Layout.EffectiveScale, width, height);
            }
        }

        private void DrawBlueMagicHelpBar(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var menus = session.ActionService.Menus;
            if (_font is not { } font || menus.Suspended || menus.OpenMenus.LastOrDefault() is not { } top) return;
            if (StockUiBlueMagicWindow.HelpBar(top, menus.MenuHelpText) is not { } bar) return;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, bar.Title, bar.Help, Layout.EffectiveScale, width, height);
        }

        /// <summary>
        /// Your own HP / MP / TP block at the top left while engaged (#391). It gives way to any window opened over that corner
        /// (the menus' left-hand lists, the macro editor) and to the macro palette's own room: the palette sits to its right.
        /// </summary>
        private void DrawVitals(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            if (_font is not { } font || session.ActionService.Combat?.IsEngaged != true) return;
            var menus = session.ActionService.Menus;
            if (!menus.Suspended && menus.OpenMenus.Any(m => !m.IsCommandMenu && m.Menu.Frame.Anchor == UiAnchor.TopLeft && m.Menu.Frame.X < 144 && m.Menu.Frame.Y < 92)) return;
            var local = session.LocalPlayer;
            StockUiVitalsWindow.Draw(renderer, library, font, local.CurrentHp, local.MaxHp, local.CurrentMp, local.MaxMp, local.CurrentTp,
                Layout.EffectiveScale, width, height, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency);
        }

        /// <summary>
        /// The macro palette in play while Ctrl / Alt (LT / RT) is held, and the help bar over it and over the macro windows
        /// (#339): the book under the cursor and "Macro Book (#n)" over the book list (#1176), "MacroPalette" over the book
        /// options, else the macro under the cursor or picked in play (#1081, retail on
        /// local LSB 2026-12-11; "Edit Macros" in the editors and "MacroPalette" in play when it has no title, and "Edit Macros"
        /// while a field is typed in), and "Macro Set &lt;book&gt; (#&lt;set&gt;)" beside it, empty over the macro editor, as
        /// the maintainer's retail captures (2026-10-13) and #1081's show; over a window whose selected entry has a help line
        /// (the book options, Line / Button Edit), that line.
        /// </summary>
        private void DrawMacros(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            if (_font is not { } font) return;
            var menus = session.ActionService.Menus;
            if (menus.Suspended) return;
            var top = menus.OpenMenus.LastOrDefault(m => m.IsMacroWindow);
            if (top != null)
            {
                string? help = top.SelectedButton is { } button && top.HelpTextIdOf(button) >= 0 ? menus.MenuHelpText?.Invoke(top.HelpTextIdOf(button)) : null;
                string title = top.MacroHelpTitle;
                help ??= top.MacroHelpCaption;
                StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, title, help, Layout.EffectiveScale, width, height);
                return;
            }
            var macros = session.Macros;
            // The same rule as the input tick: the target command menu alone, which stays up while engaged, does not hide the
            // palette (round 2, A22: this check hid it whenever any menu was open, so never while engaged).
            // One reading of the palette and its pick for the whole frame: the input tick changes them meanwhile.
            var picked = macros.Picked;
            if (picked.Palette == Gordian.Engine.Macros.MacroPalette.None
                || Gordian.Engine.Macros.MacroController.IsBlockedBy(menus, session.Chat, session.ActionService.SubTargeting != null)) return;
            var settings = session.ActionService.UiSettings;
            bool compact = settings.GetValue(StockUiSettingKey.MacroPaletteSize) == 1;
            // Static: always shifted right; Dynamic: while engaged, when retail draws your own HP / MP / TP bars at its left.
            bool shifted = settings.GetValue(StockUiSettingKey.MacroPalettePosition) == 1 || session.ActionService.Combat?.IsEngaged == true;
            // The palette always shows with its help bar, so it goes below that bar at its own size (#621 round 3).
            StockUiMacroWindow.DrawPlayPalette(renderer, library, font, _logFont, macros, picked, compact, shifted, Layout.EffectiveScale, width, height,
                Stopwatch.GetTimestamp(), (frame, scale) => BelowHelpBarPush(renderer, library, frame, scale, width, height));
            var library2 = macros.Library;
            StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, macros.TitleOf(picked.Palette, picked.Key) ?? StockUiMacroMenus.PaletteTitle,
                $"Macro Set {library2.GetBookTitle(library2.CurrentBook)} (#{library2.CurrentSet + 1})", Layout.EffectiveScale, width, height);
        }

        /// <summary>The cursor's tip above the name plate (when the entity has one), else on the overhead point.</summary>
        private static Vector2 CursorTip(Vector2 cursor, NamePlateBounds? plate)
        {
            if (plate is not { } p) return cursor;
            float tip = Math.Min(p.Center.Y - p.GlyphHeight * StockUiNamePlates.CursorGapShare, p.Top);
            return new Vector2(p.Center.X, tip);
        }

        /// <summary>
        /// The sub-target cursor's colour: the gold target arrow turned violet (peak (132, 102, 213) in the maintainer's
        /// retail video, 2026-10-11, against the gold's ~(230, 170, 110)), and how far above a shared target's cursor it sits.
        /// </summary>
        private static readonly UiColor SubTargetCursorTint = new(0x49, 0x4D, 0xF8, 0x80);
        private const float SubTargetCursorRise = 12;

        /// <summary>
        /// The sub-target cursor out of range (#589): yellow up to a yalm beyond the action's range, red further out. The
        /// <c>anc</c> texture holds only the gold arrow (ROM/0/1, every <c>anc*</c> group samples it with neutral vertex
        /// colours), so the colours are tints the client applies, as the violet is. Retail on local LSB (2026-11-15, Retail
        /// Captures <c>589-subtarget-colour-*</c>): the arrow body averages about (100, 88, 185) violet, (190, 180, 70) yellow
        /// and (178, 74, 58) red in the same scene, so each tint is the violet tint scaled per channel by those ratios.
        /// CALIBRATE against a side-by-side capture (docs/reference/calibrations.md).
        /// </summary>
        private static readonly UiColor SubTargetNearMissTint = new(0x8B, 0x9E, 0x5E, 0x80);
        private static readonly UiColor SubTargetOutOfRangeTint = new(0x82, 0x41, 0x4E, 0x80);

        private static UiColor SubTargetTint(Gordian.Engine.Actions.SubTargetRangeBand band) => band switch
        {
            Gordian.Engine.Actions.SubTargetRangeBand.JustOutOfRange => SubTargetNearMissTint,
            Gordian.Engine.Actions.SubTargetRangeBand.OutOfRange => SubTargetOutOfRangeTint,
            _ => SubTargetCursorTint,
        };

        /// <summary>The screen height the event text positions were measured at (the maintainer's 1440p retail client area).</summary>
        public const float EventTextReferenceHeight = 1416f;

        /// <summary>
        /// An event line in the event message mode (opcode 0x67): white log-font text with a dark shadow, its lines
        /// <see cref="StockUiLogFont.CellHeight"/> apart. Its position is the line's own 0x02 code (else the mode's two
        /// values): the left edge at x, the first line's middle at y, in pixels of a client area
        /// <see cref="EventTextReferenceHeight"/> high, scaled to the screen's height so the text keeps its place near the
        /// top left at any resolution. Measured on the maintainer's retail recording (Southern San d'Oria intro,
        /// 2026-09-30: lines coded x 80, y 340 drawn at x 78, top 332 of a 2544 x 1416 client area at UI scale 1).
        /// </summary>
        private void DrawEventText(StockUiRenderer renderer, Gordian.Engine.Events.EventScreenText text, uint width, uint height)
        {
            if (text.Lines.Count == 0) return;
            DrawEventLines(renderer, text.Lines, text.X, text.Y, height);
        }

        /// <summary>
        /// The event's screen lines at (<paramref name="codeX"/>, <paramref name="codeY"/>) in the reference client area, at the
        /// event text's own size (#621 round 2, <see cref="StockUiWindowIds.EventText"/>), reported for its resize handle.
        /// </summary>
        private void DrawEventLines(StockUiRenderer renderer, IReadOnlyList<string> lines, float codeX, float codeY, uint height)
        {
            var font = _logFont;
            if (font == null || lines.Count == 0) return;
            float s = renderer.ScaleOf(StockUiWindowIds.EventText, Layout.EffectiveScale);
            float k = height / EventTextReferenceHeight;
            float x = codeX * k;
            float y = codeY * k - StockUiLogFont.CellHeight * s / 2f;
            var shadow = new UiColor(0, 0, 0, 0x80);
            var white = new UiColor(0x80, 0x80, 0x80, 0x80);
            float widest = 0;
            for (int i = 0; i < lines.Count; i++)
            {
                float lineY = y + i * StockUiLogFont.CellHeight * s;
                font.Draw(renderer, lines[i], x + s, lineY + s, s, shadow);
                float end = font.Draw(renderer, lines[i], x, lineY, s, white);
                widest = Math.Max(widest, end - x);
            }
            float h = lines.Count * StockUiLogFont.CellHeight * s;
            var frame = new UiMenuFrame { Width = (short)Math.Ceiling(widest / s), Height = (short)Math.Ceiling(h / s) };
            renderer.ReportResizable(StockUiWindowIds.EventText, frame, new StockUiPlacement(x, y, s, false), widest, h, UiAnchor.TopLeft);
        }

        /// <summary>
        /// Resolves a persistent window's placement, substituting the transient position while the player drags it
        /// (the layout is only written when the drag ends). <paramref name="moved"/> is true when the window has left
        /// its retail place, by override or by the drag in progress, so the default stacking (target on party, log
        /// stretched to the party window, input line on Window 1) no longer applies.
        /// </summary>
        private StockUiPlacement ResolveWindow(string windowId, UiMenuFrame frame, uint width, uint height, out bool moved)
        {
            // A window being resized by its handle (#621) draws at the transient scale (the layout is written on release).
            var placement = Drag.TryGetDragScale(windowId, out float dragScale)
                ? Layout.ResolveWithWindowScale(windowId, frame, dragScale, width, height)
                : Layout.Resolve(windowId, frame, width, height);
            if (StockUiVisibilityState.HidesWindow(_hiddenElements, windowId, _inParty)) placement = placement with { Hidden = true };
            moved = Layout.HasPositionOverride(windowId);
            if (Drag.TryGetDragPosition(windowId, out float x, out float y))
            {
                placement = placement with { X = x, Y = y };
                moved = true;
            }
            return placement;
        }

        /// <summary>
        /// While unlocked, a window with nothing to show (no target, no status effects, no alliance, closed menu or
        /// input line) is drawn as an empty frame so it can still be placed.
        /// </summary>
        private void DrawPlaceholder(StockUiRenderer renderer, string windowId, UiMenuDefinition menu, StockUiPlacement placement)
        {
            if (!Drag.Unlocked || placement.Hidden) return;
            renderer.DrawMenu(menu, placement, includeButtons: false, opaqueBody: true);
            Drag.Register(windowId, menu.Frame, placement, placeholder: true);
        }

        /// <summary>
        /// Draws the open stock menus, root first. The root (the main menu, or a prompt opened on its own) takes the
        /// layout's placement for the main menu; sub-menus keep their authored place relative to it (they follow a
        /// moved main menu rather than taking overrides of their own). A window whose authored rectangle a later
        /// window covers is not drawn: a sub-menu opened in the same corner replaces its parent, as in retail.
        /// </summary>
        private void DrawMenus(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session,
            StockUiMenuController menus, uint width, uint height)
        {
            var open = menus.OpenMenus;
            _menuPlacements.Clear();
            // The opening and closing effects (#698); the menus hold Confirm and the arrows over the first 0.3 s of an opening.
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            bool menusShown = !menus.Suspended && !session.Chat.HidesMenus;
            _windowEffects.Update(open, now, session.ActionService.UiSettings.IsOn(StockUiSettingKey.WindowEffect), menusShown);
            // While the sub-target cursor picks the target of an action chosen in the menus they step aside (#240); an exclusive
            // view (the full-screen log) hides them too, and with no placements published the mouse cannot reach them (#339 round 5).
            if (open.Count == 0 || !menusShown)
            {
                menus.SetScreenPlacements(_menuPlacements);
                _windowEffects.EndFrame(now);
                PublishInputHold(menus, open, now);
                if (open.Count > 0) return;
                DrawClosingWindows(renderer, now);
                if (Drag.Unlocked && library.TryGetMenu("menuwind", out var closedMenu))
                {
                    DrawPlaceholder(renderer, StockUiWindowIds.MainMenu, closedMenu, ResolveWindow(StockUiWindowIds.MainMenu, closedMenu.Frame, width, height, out _));
                }
                return;
            }
            long timestamp = Stopwatch.GetTimestamp();

            var rootFrame = open[0].Menu.Frame;
            string rootId = open[0].IsQuery ? StockUiWindowIds.Query
                : open[0].IsCommandMenu ? StockUiWindowIds.CommandMenu
                : open[0].IsShopMenu ? StockUiWindowIds.Shop
                : open[0].IsCheck || open[0].IsMannequinWindow ? StockUiWindowIds.Check
                : open[0].Pinned && open[0].Name.Equals(StockUiDeathMenu.MenuName, StringComparison.OrdinalIgnoreCase) ? StockUiWindowIds.Death
                // A prompt opened on its own (Log Out, Shut Down) has the prompts' own size (#621 round 2) and its authored place.
                : open[0].IsPrompt && !StockUiWindowPlacement.KeepsOwnPlace(open[0]) ? StockUiWindowIds.Prompt
                : StockUiWindowIds.MainMenu;
            var root = ResolveWindow(rootId, rootFrame, width, height, out bool rootMoved);
            var unclampedRoot = root;
            // Retail keeps the command menu's bottom on the log's top edge whatever the log's line count
            // (in-game check 2026-09-28); the DAT's authored place only fits the eight-line window. The shop's
            // Buy / Sell window sits there too, while its item list and the gil, item info and quantity windows
            // under the list keep their authored places at the top (the maintainer's in-game check 2026-09-28).
            // So does an event's question (#1175).
            if (StockUiWindowPlacement.RootTopOnLog(open[0], rootMoved, _logTop, root.Scale, height) is { } rootTop)
                root = root with { Y = rootTop };
            // A root at its place at the top left goes below the help bar (#621 round 2); its sub-menus follow it.
            if (!rootMoved) root = StockUiWindowPlacement.BelowHelpBar(renderer, rootFrame, root, height);
            if (root.Hidden)
            {
                menus.SetScreenPlacements(_menuPlacements);
                PublishInputHold(menus, open, now);
                return;
            }
            var authoredRoot = StockUiLayout.Place(rootFrame.Anchor, rootFrame.X, rootFrame.Y, rootFrame.Width, rootFrame.Height, root.Scale, width, height);
            float dx = root.X - authoredRoot.X, dy = root.Y - authoredRoot.Y;
            // The moogle's menu stands on the log, but what it opens (View House, the Storage and Safe lists) stays under the help
            // bar where the main menu's windows sit, not moving with the log (round 3).
            bool rootOnLog = StockUiMogHouse.StandsOnLog(open[0].Name);
            float mainDx = unclampedRoot.X - authoredRoot.X, mainDy = unclampedRoot.Y - authoredRoot.Y;

            // A companion window at its authored place (the options at the top right, Spoils Options), below the help bar.
            StockUiPlacement AtOwnPlace(UiMenuFrame f, float scale) => StockUiWindowPlacement.BelowHelpBar(renderer, f,
                StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, scale, width, height), height);

            for (int i = 0; i < open.Count; i++)
            {
                var menu = open[i];
                if (i > 0 && menu.PageRing.Count > 0)
                {
                    // The main menu opened over the target command menu takes its own place, not the command menu's offset, and
                    // the pages it opens follow it as they do with no command menu under it: engaged, Config and Chat Filters sit
                    // below the help bar, not raised by the command menu's drop onto the log (#1367). Before the covered check:
                    // the page opened over it covers it.
                    var own = ResolveWindow(StockUiWindowIds.MainMenu, menu.Menu.Frame, width, height, out bool ownMoved);
                    if (!ownMoved) own = StockUiWindowPlacement.BelowHelpBar(renderer, menu.Menu.Frame, own, height);
                    var f = menu.Menu.Frame;
                    var ownAuthored = StockUiLayout.Place(f.Anchor, f.X, f.Y, f.Width, f.Height, own.Scale, width, height);
                    root = own;
                    rootMoved = ownMoved;
                    rootOnLog = false;
                    dx = mainDx = own.X - ownAuthored.X;
                    dy = mainDy = own.Y - ownAuthored.Y;
                }
                bool covered = false;
                for (int j = i + 1; j < open.Count && !covered; j++) covered = open[j].OverlapsAuthored(menu);
                // A main-menu spell list puts its Options window where the Magic categories were (retail image-16), and Job Abil.,
                // Weapon Skl. and Mount theirs where the Abilities window was; Pet Command's lists leave it empty (retail 2026-12-12, #1071).
                for (int j = i + 1; j < open.Count && !covered; j++) covered = open[j].HidesActionCategories && (menu.Name.Equals(StockUiActionMenu.MagicCategoryMenu, StringComparison.OrdinalIgnoreCase)
                    || menu.Name.Equals(StockUiActionMenu.AbilityMenu, StringComparison.OrdinalIgnoreCase));
                // A View House storage puts its Options window where the storage list was (#23, round 1 image-8).
                for (int j = i + 1; j < open.Count && !covered; j++) covered = open[j].ItemListKind == StockUiItemListKind.Storage && menu.Name.Equals(StockUiViewHouse.MenuName, StringComparison.OrdinalIgnoreCase);
                if (covered) continue;

                StockUiPlacement placement;
                if (i == 0)
                {
                    placement = root;
                    if (StockUiWindowIds.IsScaleOnly(rootId)) Drag.Register(rootId, rootFrame, root, fixedCorner: rootFrame.Anchor);
                    else Drag.Register(rootId, rootFrame, root);
                }
                else
                {
                    var frame = menu.Menu.Frame;
                    float? promptScale = null;
                    var authored = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, root.Scale, width, height);
                    bool shopWindow = StockUiWindowPlacement.KeepsOwnPlace(menu);
                    bool underHelp = rootOnLog && !StockUiWindowPlacement.SubMenuStandsOnLog(menu);
                    float x = shopWindow ? authored.X : Math.Clamp(authored.X + (underHelp ? mainDx : dx), 0, Math.Max(0, width - frame.Width * root.Scale));
                    float y = shopWindow ? authored.Y : Math.Clamp(authored.Y + (underHelp ? mainDy : dy), 0, Math.Max(0, height - frame.Height * root.Scale));
                    // Below the help bar, whatever its size (#621 round 2): the windows at their own places at the top, and those
                    // following a root the player has not moved (a root at the top left has already gone below it).
                    float push = shopWindow || underHelp || !rootMoved ? StockUiWindowPlacement.HelpBarPush(renderer, frame, root.Scale) : 0;
                    if (push > 0)
                    {
                        float lowest = Math.Max(0, height - frame.Height * root.Scale);
                        y = Math.Min(lowest, shopWindow || underHelp ? y + push : Math.Max(y, authored.Y + push));
                    }
                    if (menu.ItemDropRow != null && menu.PickerRow == null && menu.SynthesisPickRow == null)
                    {
                        // A Drop / Recycling Bin count box sits at the bottom left, its description beside it (retail capture 2026-10-11).
                        // A picker's count box keeps its authored place under the trade windows, in Current Gil's (retail 2026-12-07, #868),
                        // and a synthesis material's under the grid (retail on local LSB, 2026-12-12, #1156).
                        y = Math.Max(0, StockUiWindowPlacement.BottomOf(new StockUiScreen(width, height, _logTop), root.Scale) - frame.Height * root.Scale);
                    }
                    else if (menu.Name.Equals(StockUiMenuEntries.ChatModeMenu, StringComparison.OrdinalIgnoreCase) && !rootMoved && _logTop is { } chatLogTop)
                    {
                        // The chat modes stand on the log's top edge at their DAT offset from its left edge, as the command menu
                        // does: Say level with Chat on the seven-row list, and following the log when it shrinks (retail on local
                        // LSB, 2026-12-11, #1066). The DAT authors them 16 px lower (bottom at 312, the command menu's 296). A
                        // command menu the player has moved keeps them at its offset, as its other lists.
                        (x, y) = StockUiWindowPlacement.OnLog(frame, _window1Left.X, chatLogTop - StockUiWindowPlacement.CommandMenuLogGap * root.Scale,
                            root.Scale, width, height);
                    }
                    else if (menu.PageRing.Count > 0)
                    {
                        // The main menu over the command menu: its own place, taken as the root above.
                        x = root.X;
                        y = root.Y;
                    }
                    else if (menu.MacroView == StockUiMacroView.BookOptions && menu.Parent is { } bookList
                        && _menuPlacements.FirstOrDefault(p => ReferenceEquals(p.Menu, bookList)) is { Menu: not null } listAt
                        && bookList.Menu.FindButton(bookList.SelectedButtonId) is { } bookRow)
                    {
                        // A book's options open beside its row, left of the book list (PROVISIONAL: authored at 0,0; retail's place not captured).
                        x = Math.Max(0, listAt.X - (frame.Width + 4) * root.Scale);
                        y = Math.Clamp(listAt.Y + (bookRow.Y - 6) * root.Scale, 0, Math.Max(0, height - frame.Height * root.Scale));
                    }
                    else if (menu.IsPrompt && !shopWindow && _logTop is { } promptLogTop)
                    {
                        // The confirm windows (comyn, yesno) stand on the log's top edge whatever its line count, at their
                        // DAT offset from its left edge (round 1 of the 2026-11-03 test; authored for the eight-line log only),
                        // at the prompts' own size (#621 round 2).
                        promptScale = renderer.ScaleOf(StockUiWindowIds.Prompt, root.Scale);
                        (x, y) = StockUiWindowPlacement.OnLog(frame, _window1Left.X, promptLogTop, promptScale.Value, width, height);
                    }
                    else if (StockUiWindowPlacement.SubMenuStandsOnLog(menu) && _logTop is { } roomLogTop)
                    {
                        // The moogle's menu and the Layout's menus stand on the log's top edge, opened from anywhere (round 2),
                        // as a question does over another menu (Remodel's house styles, #1175).
                        x = authored.X;
                        y = StockUiWindowPlacement.TopOnLogEdge(frame, roomLogTop, root.Scale, height);
                    }
                    else if (menu.IsActionList && _logTop is { } listTop)
                    {
                        // The spell and ability lists sit on the log's top edge as the command menu does (retail image-14, the video).
                        x = authored.X;
                        y = Math.Clamp(listTop - frame.Height * root.Scale, 0, Math.Max(0, height - frame.Height * root.Scale));
                    }
                    float scale = promptScale ?? root.Scale;
                    if ((menu.ListKind == StockUiListKind.MapAreas || menu.ProgressionList == StockUiProgressionList.UnityLeaders)
                        && _logTop is { } chatTop && _window1Left.Scale > 0)
                    {
                        // The Change Map lists sit on the chat log at its left edge and scale, moving with it (#23, round 2;
                        // retail round 1 image-6); Unity Lists, also arealist, does the same (#94, round 3).
                        scale = _window1Left.Scale;
                        x = Math.Clamp(_window1Left.X, 0, Math.Max(0, width - frame.Width * scale));
                        y = Math.Clamp(chatTop - frame.Height * scale, 0, Math.Max(0, height - frame.Height * scale));
                    }
                    placement = new StockUiPlacement(x, y, scale, false);
                    if (promptScale != null) Drag.Register(StockUiWindowIds.Prompt, frame, placement, fixedCorner: UiAnchor.BottomLeft);
                }
                // A View House list with the cursor on the inventory draws at the inventory's place, the storage beside it (#23).
                if (menu.StorageInventorySide) placement = placement with { X = placement.X + (StockUiViewHouse.InventoryX - menu.Menu.Frame.X) * placement.Scale };
                _windowEffects.Placed(menu, placement);
                var effect = _windowEffects.Opening(menu, now);
                if (!effect.ShowsContents)
                {
                    // Opening: the panels in the window's place; its contents and companion windows come on the last frame.
                    StockUiWindowEffectView.Draw(renderer, menu, placement, effect);
                    _menuPlacements.Add(new StockUiMenuPlacement(menu, placement.X, placement.Y, placement.Scale));
                    continue;
                }
                int drawnBefore = renderer.DrawnWindows.Count;
                StockUiMenuWindow.Draw(renderer, library, _font, menu, placement, timestamp, logFont: _logFont,
                    screen: new StockUiScreen(width, height, _logTop),
                    treasureActionOpen: menu.IsTreasureList && HasTreasureAction(open),
                    // The command menu under its chat modes keeps Chat orange but shows no pointer (retail on local LSB,
                    // 2026-12-13, #1173), as do the main menu and the Search menu under a window opened over them (#1260).
                    hideCursor: HasChatModesOver(open, menu) || (menu.HidesPointerUnderChild && i < open.Count - 1));
                // A confirm window beside the compass leaves it up (round 2 of the 2026-11-03 test: it only reaches the E's edge).
                if (menu.IsPrompt && !StockUiWindowPlacement.KeepsOwnPlace(menu) && StockUiCompass.ClearsDial(placement.X, placement.Scale))
                    renderer.ForgetDrawnWindows(drawnBefore);
                if (menu.IsTreasureList && !open.Any(m => m.IsTreasureDone) && library.TryGetMenu(StockUiTreasurePool.DoneMenu, out var spoils))
                {
                    // The Spoils Options window shows beside the Treasure Pool list (retail screenshots); + / Y puts the cursor on its Done.
                    var f = spoils.Frame;
                    renderer.DrawMenu(spoils, AtOwnPlace(f, placement.Scale), opaqueBody: true);
                }
                if (menu.ItemListKind == StockUiItemListKind.Storage && i == open.Count - 1 && menus.HasStorageOptions(menu)
                    && library.TryGetMenu(StockUiViewHouse.OptionsMenu, out var storageOptions))
                {
                    // A storage's options ("+ : Sort": Auto, Manual, Switch) stand at the top right while its list takes input (image-8);
                    // a locked Mog Locker has none (#1200).
                    var f = storageOptions.Frame;
                    renderer.DrawMenu(storageOptions, AtOwnPlace(f, placement.Scale), includeButtons: true, opaqueBody: true);
                }
                if (menu.ItemListKind == StockUiItemListKind.Items && i == open.Count - 1 && library.TryGetMenu(StockUiItems.OptionsMenu, out var itemOptions))
                {
                    // The Items window's options ("+ : Sort") stand at the top right while the list takes input; + / Y puts the cursor on them.
                    var f = itemOptions.Frame;
                    StockUiItemWindow.DrawOptions(renderer, library, AtOwnPlace(f, placement.Scale));
                }
                if ((menu.ItemListKind == StockUiItemListKind.SynthesisHistory || menu.IsSynthesisHistory) && i == open.Count - 1
                    && library.TryGetMenu(StockUiSynthesis.OptionsMenu, out var synthesisOptions))
                {
                    // "+ : Synthesis Options" (Favorite / Unfavorite) stands at the top right while the History list takes input
                    // (capture Synthesis_History.png), and while its grid does (retail on local LSB, 2026-12-12, #1156); + / Y
                    // puts the cursor on it from the list.
                    var f = synthesisOptions.Frame;
                    renderer.DrawMenu(synthesisOptions, AtOwnPlace(f, placement.Scale), includeButtons: true, opaqueBody: true);
                }
                if (i == open.Count - 1 && menu.MacroView is StockUiMacroView.PaletteEditor or StockUiMacroView.Editor
                    && library.TryGetMenu(menu.MacroView == StockUiMacroView.PaletteEditor ? StockUiMacroMenus.ButtonOptions : StockUiMacroMenus.LineOptions, out var macroOptions))
                {
                    // Button Edit beside the palettes and Line Edit beside the editor stand at their authored places at the top right
                    // whenever those windows have the cursor (maintainer retail capture 2026-10-13); + / Y puts the cursor on them.
                    var f = macroOptions.Frame;
                    StockUiMacroWindow.DrawOptions(renderer, library, macroOptions, AtOwnPlace(f, placement.Scale));
                }
                if (menu.ShowsActionOptions && !open.Any(m => m.IsActionOptions)
                    && library.TryGetMenu(menus.OptionsMenuFor(menu.ActionList, menu.ActionCategory), out var options))
                {
                    var f = options.Frame;
                    renderer.DrawMenu(options, AtOwnPlace(f, placement.Scale), opaqueBody: true);
                }
                _menuPlacements.Add(new StockUiMenuPlacement(menu, placement.X, placement.Y, placement.Scale));
            }
            _windowEffects.EndFrame(now);
            PublishInputHold(menus, open, now);
            DrawClosingWindows(renderer, now);
            if (_font is { } infoFont && open.LastOrDefault(m => m.IsActionList) is { } actionList && _windowEffects.Opening(actionList, now).ShowsContents)
            {
                var petNow = session.Pet.Current;
                StockUiMenuWindow.DrawActionInfo(renderer, library, infoFont, actionList, _actionInfoAnchor, root.Scale, timestamp,
                    session.LocalPlayer.CurrentTp, petNow != null ? (petNow.Name, petNow.Hpp) : null);
            }
            menus.SetScreenPlacements(_menuPlacements);
        }

        /// <summary>The open menus' opening and closing effects (#698).</summary>
        private readonly StockUiWindowEffects _windowEffects = new();

        /// <summary>Tells the menus whether the top window is still in its opening's input hold (#698).</summary>
        private void PublishInputHold(StockUiMenuController menus, IReadOnlyList<StockUiOpenMenu> open, double now)
        {
            var top = open.Count > 0 ? open[^1] : null;
            double until = top != null ? _windowEffects.InputHeldUntil(top) : double.NegativeInfinity;
            menus.SetInputHold(top != null && until > now ? new StockUiInputHold(top, until) : null);
        }

        /// <summary>The windows that closed collapsing where they were last drawn (#698).</summary>
        private void DrawClosingWindows(StockUiRenderer renderer, double now)
        {
            foreach (var closing in _windowEffects.Closing)
            {
                StockUiWindowEffectView.Draw(renderer, closing.Menu, closing.Placement, closing.At(now));
            }
        }

        /// <summary>
        /// The windows an event shows beside its dialog: the item window, describing the open query's option under the cursor
        /// when it names an item, else the item the script opened (opcode 0x93), above the query or else on the log's top edge
        /// at its left (#1033; retail has the one item window: the Sparks exchange's list, and its "Are you sure" line 2 px above
        /// the log), and the event timer (opcode 0xB4, #1035). The synthesis result's item info (#1156) stands in the item
        /// window's place on the log, opening and closing with the window effect as retail's (#1337).
        /// </summary>
        private void DrawEventWindows(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, StockUiMenuController menus,
            uint width, uint height)
        {
            if (_font is not { } font) return;
            var query = _menuPlacements.LastOrDefault(p => p.Menu is { IsQuery: true });
            var synthesisResult = menus.SynthesisResultWindow;
            var described = query.Menu is { ShownDescriptionPage: not null } ? query.Menu : menus.EventItemWindow ?? synthesisResult;
            // Beside a query still opening, the item window comes with the query's contents (#698).
            bool queryOpening = query.Menu != null
                && !_windowEffects.Opening(query.Menu, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency).ShowsContents;
            var page = queryOpening ? null : described?.ShownDescriptionPage;
            // A result box hidden for a query's opening stays shown: it neither collapses nor opens again (PR #1388 review).
            var shownResult = synthesisResult is { ShownDescriptionPage: not null } && ReferenceEquals(described, synthesisResult) ? synthesisResult : null;
            var resultEffect = _synthesisResultEffect.Update(shownResult, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency,
                session.ActionService.UiSettings.IsOn(StockUiSettingKey.WindowEffect));
            if (page != null)
            {
                float s = query.Menu != null ? query.Scale : Layout.EffectiveScale;
                float h = StockUiItemInfoWindow.HeightOf(library, page, StockUiItemInfoWindow.ScaleOf(renderer, s));
                float x = query.Menu != null ? query.X : _window1Left.X;
                float bottom = query.Menu != null ? query.Y : StockUiWindowPlacement.BottomOf(new StockUiScreen(width, height, _logTop), s);
                var at = new StockUiPlacement(x, Math.Max(0, bottom - StockUiMenuWindow.QueryItemInfoGap * s - h), s, false);
                if (shownResult != null && StockUiItemInfoWindow.FrameOf(library, page) is { } box)
                    _synthesisResultBox = (box, at with { Scale = StockUiItemInfoWindow.ScaleOf(renderer, s) });
                if (shownResult == null || resultEffect.ShowsContents)
                    StockUiItemInfoWindow.Draw(renderer, library, font, _logFont, described!, at, fixedCorner: UiAnchor.BottomLeft);
            }
            // The result's box opening, or collapsing where it was last drawn.
            if ((shownResult == null || (page != null && !resultEffect.ShowsContents)) && _synthesisResultBox is { } last)
                StockUiWindowEffectView.Draw(renderer, last.Box, last.At, resultEffect);
            if (session.Events.EventTimerFrames is int frames && library.TryGetMenu(StockUiEventTimer.MenuName, out var timer))
            {
                var f = timer.Frame;
                var at = StockUiWindowPlacement.BelowHelpBar(renderer, f, StockUiLayout.Place(f.Anchor, f.X, StockUiEventTimerWindow.Top, f.Width, f.Height, Layout.EffectiveScale, width, height), height);
                StockUiEventTimerWindow.Draw(renderer, font, timer, at, frames);
            }
        }

        /// <summary>The synthesis result's item info box's window effect (#1337), and its frame and place when last drawn.</summary>
        private readonly StockUiTransientWindowEffect _synthesisResultEffect = new();
        private (UiMenuDefinition Box, StockUiPlacement At)? _synthesisResultBox;

        /// <summary>The target window's (or, with no target, the party window's) left and top edge: the action info window sits on it.</summary>
        private (float X, float Top)? _actionInfoAnchor;

        /// <summary>The party window's placement on the last frame: the Status window's Unity Points box docks on top of it (#487).</summary>
        private StockUiPlacement? _partyPlacement;

        private readonly List<StockUiMenuPlacement> _menuPlacements = new();

        /// <summary>
        /// The log's top edge (screen px) as drawn this frame, null while the log is hidden: the command menu, prompts, the item
        /// info box and the compass sit on it (<see cref="StockUiWindowPlacement.LogTop(float, float?, bool, bool)"/>).
        /// </summary>
        private float? _logTop;

        /// <summary>Window 1's left edge (screen px) and scale as drawn this frame: the Map window's Change Map lists sit on the log.</summary>
        private (float X, float Scale) _window1Left;

        /// <summary>The log windows (Window 1, Window 2) as drawn this frame, screen px: the pet row clears them (#867).</summary>
        private readonly List<(float X, float Y, float Width, float Height)> _logWindowRects = new();

        /// <summary>
        /// Over a clickable menu entry the system cursor is hidden and the hover pointer (arrow and ring) is drawn here,
        /// over everything; elsewhere the system cursor is the arrow itself. Returns whether it was drawn.
        /// </summary>
        private static bool DrawPointer(StockUiRenderer renderer, CharacterSession session)
        {
            if (!session.ActionService.UiPointer.TryGetPosition(out float x, out float y)) return false;
            if (!session.ActionService.Menus.IsOverEntry(x, y)) return false;
            StockUiMenuWindow.DrawHoverPointer(renderer, x, y);
            return true;
        }

        /// <summary>
        /// The party list split for the windows: your own party (bottom "Party" window) and the alliance's other
        /// parties in party-number order (the "raid1" window above, then "raid2").
        /// </summary>
        private readonly record struct PartyGroups(bool InGroup, IReadOnlyList<PartyMember> Own, IReadOnlyList<IReadOnlyList<PartyMember>> Others);

        private static PartyGroups GroupParty(CharacterSession session)
        {
            var members = session.Party.Members;
            if (members.Count == 0) return new PartyGroups(false, Array.Empty<PartyMember>(), Array.Empty<IReadOnlyList<PartyMember>>());

            uint localId = session.LocalPlayer.ServerId;
            return new PartyGroups(true, PartyWindowOrder.OwnParty(members, localId).ToList(), PartyWindowOrder.OtherParties(members, localId).ToList());
        }

        /// <summary>Your own party's server ids this frame (<see cref="Render"/>), for the name colours.</summary>
        private readonly List<uint> _ownPartyIds = new();

        /// <summary>
        /// The target window shows while something is targeted. By default it sits on top of the party window with a
        /// 2-pixel gap, as retail does (its authored y of 252 only fits a six-member party); a moved target window
        /// keeps its own placement.
        /// </summary>
        private void DrawTargetWindow(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session,
            StockUiPlacement? party, IReadOnlyCollection<uint> ownParty, uint width, uint height)
        {
            // The target window follows the sub-target cursor while it is up (retail note C3 and image-26, 2026-10-12).
            var picking = session.ActionService.SubTargeting;
            var target = picking?.Current ?? session.ActionService.CurrentTarget;
            var font = _font;
            if (!library.TryGetMenu("targetwi", out var menu)) return;

            var placement = ResolveWindow(StockUiWindowIds.Target, menu.Frame, width, height, out bool moved);
            _actionInfoAnchor = party is { Hidden: false } anchorParty ? (placement.X, anchorParty.Y) : null;
            if (placement.Hidden) return;
            // The Status window's Unity Points box takes the target window's place on top of the party window (#487, image-10).
            if (StockUiStatusPagesWindow.DocksOverParty(session.ActionService.Menus)) return;
            if (!moved && party is { Hidden: false } p)
            {
                placement = placement with { Y = Math.Max(0, p.Y - (menu.Frame.Height + 2) * placement.Scale) };
            }
            if (font != null && session.ActionService.Menus.PannedMap is { ConquestView: { } conquest })
            {
                // The Conquest map puts its Conquest Points in the target window's place (#488, round 1).
                StockUiQuestLogWindow.DrawConquestPoints(renderer, library, font, _logFont, conquest, placement, menu.Frame.Width, menu.Frame.Height);
                return;
            }
            if (font != null && session.ActionService.Menus.PannedMap is { RegionInfoView: { BoxWindow.Length: > 0 } regionInfo })
            {
                // Besieged, Campaign and Colonization put Imperial Standing, Allied Notes and Bayld there (#492).
                StockUiRegionInfoWindow.DrawBox(renderer, library, font, _logFont, regionInfo, placement, menu.Frame.Width, menu.Frame.Height);
                return;
            }
            if (target != null && font != null) _actionInfoAnchor = (placement.X, placement.Y);
            if (target == null || font == null)
            {
                DrawPlaceholder(renderer, StockUiWindowIds.Target, menu, placement);
                return;
            }
            renderer.DrawMenu(menu, placement, includeButtons: false, opaqueBody: true);
            Drag.Register(StockUiWindowIds.Target, menu.Frame, placement);

            // The name takes its plate's colour (#902): claims count for the whole party and alliance, the party cyan for
            // your own party only.
            var flags = StockUiNamePlates.FlagsOf(session, target);
            var color = StockUiTargetWindow.NameColor(library,
                NamePlateStyle.Color(target, flags, session.LocalPlayer.ServerId, ownParty, StockUiNamePlates.ClaimGroup(session)));
            string? owner = StockUiTargetWindow.OwnerOf(session.World, target);
            // No HP gauge for an NPC without a name plate (#259); its name then has room for a third line (#258).
            bool showGauge = NamePlateStyle.ShowsTargetHealthBar(target, target.NamePlate);
            StockUiTargetWindow.Draw(renderer, font, menu, placement, target.Name, target.Hpp, color, showGauge, owner);
            // The plate's icon (the new adventurer "?", away...) sits above the window's top-right corner (#907).
            var (icon, iconTint) = StockUiNamePlates.IconOf(session, target, flags);
            StockUiTargetWindow.DrawIcon(renderer, font, placement, icon, iconTint);

            if (session.ActionService.IsLockedOn && picking == null) StockUiTargetWindow.DrawLockOverlay(renderer, library, placement);
        }

        /// <summary>
        /// How far (screen px) a window authored at <paramref name="frame"/>, drawn at <paramref name="scale"/>, moves down to
        /// clear the help bar at its own size (#621 round 3), whether or not a help bar shows this frame; 0 at the bar's retail
        /// size, or for a window not hanging from the top below the bar's top (<see cref="StockUiWindowPlacement.HelpBarPush(float?, float, float, UiMenuFrame, float)"/>).
        /// </summary>
        private float BelowHelpBarPush(StockUiRenderer renderer, UiResourceLibrary library, UiMenuFrame frame, float scale, uint width, uint height)
        {
            if (StockUiHelpBar.AuthoredEdges(library) is not { } edges) return 0;
            float? bottom = StockUiHelpBar.OnScreenBottom(library, renderer.ScaleOf(StockUiWindowIds.HelpBar, Layout.EffectiveScale), width, height);
            return StockUiWindowPlacement.HelpBarPush(bottom, edges.Top, edges.Bottom, frame, scale);
        }

        private readonly List<float> _statusOpacities = new();
        private readonly List<string?> _statusDurations = new();

        private void DrawStatusIcons(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, uint width, uint height)
        {
            var icons = _statusIcons;
            if (icons == null || !library.TryGetMenu("buff", out var grid)) return;
            var ids = session.LocalPlayer.GetStatusEffectIds();
            var placement = ResolveWindow(StockUiWindowIds.StatusIcons, grid.Frame, width, height, out bool moved);
            if (placement.Hidden) return;
            // Unless moved, the icons stand below the help bar at its own size (#621 round 3), whether or not one shows this
            // frame, so they do not jump as menus open and close; at the bar's retail size nothing moves.
            if (!moved)
            {
                float push = BelowHelpBarPush(renderer, library, grid.Frame, placement.Scale, width, height);
                if (push > 0) placement = placement with { Y = placement.Y + push };
            }
            // The grid's frame is only a strip; the draggable extent is the icon slots in use (all of them when empty).
            var extent = StockUiTargetWindow.StatusGridExtent(grid, placement, ids.Count);
            if (ids.Count == 0)
            {
                if (Drag.Unlocked) Drag.Register(StockUiWindowIds.StatusIcons, grid.Frame, placement, extent.X, extent.Y, extent.Width, extent.Height, placeholder: true);
                return;
            }
            // Icons blink before they expire (#17): the end times come from S2C 0x063 type 0x09, on the server's clock.
            double now = session.World.Clock.GetEarthSecondsSinceEpoch(DateTime.UtcNow);
            var remaining = StockUiStatusBlink.MatchRemaining(ids, session.LocalPlayer.GetStatusIconTimers(now));
            double clock = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            _statusOpacities.Clear();
            _statusDurations.Clear();
            foreach (var left in remaining)
            {
                _statusOpacities.Add(StockUiStatusBlink.Opacity(left, clock));
                _statusDurations.Add(StockUiStatusBlink.DurationText(left));
            }
            StockUiTargetWindow.DrawStatusIcons(renderer, icons, grid, placement, ids, _statusOpacities, _statusDurations, _font);
            // The same record while nothing moves, so a frame allocates none.
            if (_statusIconsDrawn is { } last && ReferenceEquals(last.Grid, grid) && last.Placement == placement && last.Count == ids.Count) _statusIconsBuilding = last;
            else _statusIconsBuilding = new StatusIconsDrawn(grid, placement, ids.Count);
            var chat = session.Chat;
            int selected = chat.SelectedStatusIcon;
            if (selected >= 0)
            {
                // The help bar, the cursor's bracket and the pointer at its corner, while the selection has the keys (#952), as the
                // selected log's (#1083): a menu or sub-target cursor opened over it shows its own bar.
                bool hasKeys = chat.StatusSelectionHasKeys(session.ActionService.Menus, session.ActionService.SubTargeting != null);
                StockUiTargetWindow.DrawStatusCursor(renderer, grid, placement, selected, hasKeys);
                if (hasKeys && (_hiddenElements & StockUiElement.Menus) == 0 && _font is { } font && chat.SelectedStatusHelp is { } help)
                {
                    StockUiHelpBar.DrawOnScreen(renderer, library, font, _logFont, help.Name, help.Effect, Layout.EffectiveScale, width, height);
                }
            }
            Drag.Register(StockUiWindowIds.StatusIcons, grid.Frame, placement, extent.X, extent.Y, extent.Width, extent.Height);
        }

        /// <summary>The status icons as last drawn, for the mouse (<see cref="StatusIconAt"/>); null while none are drawn.</summary>
        private sealed record StatusIconsDrawn(UiMenuDefinition Grid, StockUiPlacement Placement, int Count);

        private volatile StatusIconsDrawn? _statusIconsDrawn;

        /// <summary>The status icons drawn so far this frame, published to <see cref="_statusIconsDrawn"/> at its end.</summary>
        private StatusIconsDrawn? _statusIconsBuilding;

        /// <summary>The status icon under a screen point as last drawn (the slot and the gap to its neighbours), or -1 (#952).</summary>
        private int StatusIconAt(float x, float y) =>
            _statusIconsDrawn is { } drawn ? StockUiTargetWindow.StatusIconAt(drawn.Grid, drawn.Placement, drawn.Count, x, y) : -1;

        private readonly List<ChatLogLine> _logLines = new();

        /// <summary>
        /// The log window(s) and the chat input line. Window 1 keeps its authored left edge and stretches right to
        /// meet the party window (retail spans the bottom of the screen up to it; the authored 366 x 134 frame only
        /// fills the 512-wide layout). That width is the retail arrangement's and stays when either window is moved
        /// (a moved party window counts at its retail place), so a dragged log keeps its size. The Window 1/2 settings pick each window's frame ("log1".."log8" by "Maximum lines displayed")
        /// and its share of that width ("Window Width"); "Log Window Multi-window" adds Window 2 above
        /// Window 1 (Vertical) or beside it (Horizontal). The input line takes the bottom of Window 1, whose rows that
        /// no longer fit above it are not shown (retail capture, 2026-09-27). Each window is titled with the chat
        /// mode ("Say"; "Window 1:Say" and "Window 2" when split).
        /// </summary>
        private void DrawLogWindows(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session,
            PartyWindow? party, uint width, uint height)
        {
            var chat = session.Chat;
            int multi = Settings.GetValue(StockUiSettingKey.LogMultiWindow);
            chat.SetMultiWindow(multi != 0);
            var logFont = _logFont;
            _logTop = null;
            _logWindowRects.Clear();
            UseLogSession(session);
            // Reactive sizing picks each window's line count (and so its frame) from the lines arriving; it shows the
            // maximum while the player reads the window (selected, scrolled back, typing, or placing the UI).
            double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            UpdateLogSizing(_logSizing, chat, Settings, Drag.Unlocked, QuestionOpen(session), multi, now, DialogFloors(session, chat, _logFont, _logTextWidth),
                NewestRows(chat, _logFont, _logTextWidth, Settings.GetValue(StockUiSettingKey.LogTimestamp)));
            // The drawn height follows the line count smoothly: the frame is the next whole line count up, drawn
            // shorter, its rows held against the bottom edge (StockUiChatWindow.DrawLog's riseRows).
            float display1 = _logSizing[0].DisplayLines;
            if (!TryGetLogFrame(library, (int)Math.Ceiling(display1), out var menu1, out int maxRows1)
                || !TryGetLogFrame(library, 8, out var place1, out _)) return;
            // Window 1 is placed by the eight-line frame whatever its line count (#621 round 3), as Window 2 is: a moved log's
            // saved position is that frame's corner, so the log keeps its bottom edge as reactive sizing grows and shrinks it
            // (placed by the frame of the moment, a moved log kept its top instead, and its bottom rose as it shrank). The
            // authored frames log1..log8 share their bottom edge (layout y 432), so a log at its retail place is unchanged.
            var placement = ResolveWindow(StockUiWindowIds.Log, place1.Frame, width, height, out _);
            if (placement.Hidden) return;
            float s = placement.Scale;

            // Retail leaves a 2-pixel gap between the log and the party window (366 wide at 16 vs 384), measured in
            // the retail arrangement: the log at its authored left edge, the party window at its authored place.
            var retailLog = StockUiLayout.Place(place1.Frame.Anchor, place1.Frame.X, place1.Frame.Y, place1.Frame.Width, place1.Frame.Height, s, width, height);
            float rightEdge = width - 16 * s;
            if (party is { Placement.Hidden: false } p)
            {
                var pf = p.Frame;
                float partyLeft = p.Moved ? StockUiLayout.Place(pf.Anchor, pf.X, pf.Y, pf.Width, pf.Height, p.Placement.Scale, width, height).X : p.Placement.X;
                rightEdge = partyLeft - 2 * s;
            }
            // Never wider than the screen (#621 round 4): a log scaled past the width that fits keeps growing in height and
            // text, its width capped at the screen and its lines wrapped there.
            float fullWidth = Math.Min(Math.Max(place1.Frame.Width, (rightEdge - retailLog.X) / s), width / s);
            // A moved log keeps that width, so keep it on screen.
            placement = placement with { X = Math.Clamp(placement.X, 0, Math.Max(0, width - fullWidth * s)) };
            float logBottom = placement.Y + place1.Frame.Height * s;

            bool horizontal = multi == 2;
            float width1 = fullWidth, width2 = 0;
            if (horizontal)
            {
                width1 = (fullWidth - 2) * 0.5f;
                width2 = width1;
            }
            width1 = ApplyWidthSetting(width1, StockUiSettingKey.Window1Width);
            _logTextWidth[0] = width1 - StockUiChatWindow.TextLeft - StockUiChatWindow.TextRight;

            var input = chat.Input;
            // An event's password is typed in its own window (passinpu) in the chat line's place, not stretched (#1321).
            bool hasInline = library.TryGetMenu("inline", out var inline);
            bool passwordEntry = false;
            if (input.IsPasswordEntry && library.TryGetMenu(StockUiChatWindow.PasswordMenu, out var passwordLine))
            {
                passwordEntry = true;
                inline = passwordLine;
            }
            bool inputOpen = input.IsOpen && hasInline;

            // The input line sits over the bottom of Window 1 (retail) unless the player has placed it ("chat")
            // elsewhere, in which case it keeps its authored width and Window 1 shows all its rows.
            StockUiPlacement inputPlacement = default;
            bool inputMoved = false;
            if (hasInline)
            {
                var chatPlacement = ResolveWindow(StockUiWindowIds.ChatInput, inline.Frame, width, height, out inputMoved);
                inputPlacement = inputMoved ? chatPlacement : new StockUiPlacement(placement.X, logBottom - inline.Frame.Height * s, s, chatPlacement.Hidden);
            }
            bool inputOnWindow1 = inputOpen && !inputMoved && !inputPlacement.Hidden;
            // The room below the rows of Window 1 or the full log: the input line and 1 px above it, else the padding.
            float bottomRoom = inputOnWindow1 ? inline.Frame.Height + 1 : StockUiChatWindow.BottomPadding;

            // The help bar over the log (#1083, retail 2026-12-11): while the log is selected, "Log Window" and how to open the
            // full-screen log; over the full-screen log, both boxes empty. Drawn here, under the full log's tabs.
            bool helpBars = (_hiddenElements & StockUiElement.Menus) == 0 && _font != null;
            float helpBarScale = renderer.ScaleOf(StockUiWindowIds.HelpBar, Layout.EffectiveScale);

            // The full-screen log (Confirm with the log selected) takes the log's place: Window 1's left edge and width,
            // from under the help bar down to the log's bottom edge. An input line opened over it (Space, the chat key) takes
            // its bottom as it takes Window 1's (retail, 2026-12-03, #780).
            if (chat.FullLogOpen && logFont != null)
            {
                if (helpBars) StockUiHelpBar.DrawOnScreen(renderer, library, _font!, logFont, string.Empty, null, Layout.EffectiveScale, width, height);
                float top = StockUiChatWindow.FullLogTop(library, helpBarScale, s, width, height);
                int pageRows = StockUiChatWindow.DrawFullLog(renderer, library, logFont, chat, placement.X, top, logBottom, width1, s,
                    Settings.GetValue(StockUiSettingKey.LogTimestamp), Settings, bottomRoom);
                if (pageRows > 0) chat.FullLogPageLines = pageRows;
                _logTop = top;
                _window1Left = (placement.X, s);
                DrawInputLine();
                return;
            }
            // Only while the selection has the keys: a menu opened over the selected log shows its own bar (#1083 round 3), and
            // the input line takes the keys while it is open.
            bool selectionHasKeys = chat.IsLogSelected && !input.IsOpen
                && StockUiMenuController.LeaveSelectionTheKeys(session.ActionService.Menus, session.ActionService.SubTargeting != null);
            if (helpBars && selectionHasKeys)
            {
                var menus = session.ActionService.Menus;
                StockUiHelpBar.DrawOnScreen(renderer, library, _font!, logFont, menus.MenuTitleText?.Invoke(StockUiChatWindow.LogHelpTitle),
                    menus.MenuHelpText?.Invoke(StockUiChatWindow.LogHelpText), Layout.EffectiveScale, width, height);
            }

            string modeLabel = StockUiChatInput.Label(input.Mode);
            float fullHeight1 = menu1.Frame.Height;
            float height1 = Math.Min(fullHeight1, StockUiChatWindow.WindowHeight(display1));
            float rise1 = (fullHeight1 - height1) / StockUiChatWindow.RowPitch;
            var window1 = new StockUiPlacement(placement.X, logBottom - height1 * s, s, false);
            _logTop = window1.Y;
            _window1Left = (placement.X, s);
            float textBottom1 = fullHeight1 - bottomRoom;
            // Minimum lines 0: a quiet log closes entirely (the command menu then sits on its bottom edge).
            if (display1 > 0.01f)
            {
                DrawLog(renderer, library, chat.Log, 1, menu1, window1, width1, height1,
                    StockUiChatWindow.RowsThatFit(textBottom1, maxRows1), multi != 0 ? $"Window 1:{modeLabel}" : modeLabel,
                    chat.IsLogSelected, logFont, rise1);
                // Selected, the log carries the pointer's arrow on its top-left corner (retail, 2026-12-11, #1083).
                if (selectionHasKeys) StockUiMenuWindow.DrawSelectionPointer(renderer, window1.X, window1.Y, s);
                Drag.Register(StockUiWindowIds.Log, place1.Frame, placement, window1.X, window1.Y, width1 * s, height1 * s);
                _logWindowRects.Add((window1.X, window1.Y, width1 * s, height1 * s));
            }

            float display2 = _logSizing[1].DisplayLines;
            if (multi != 0 && display2 > 0.01f && TryGetLogFrame(library, (int)Math.Ceiling(display2), out var menu2, out int maxRows2)
                && TryGetLogFrame(library, 8, out var place2, out _))
            {
                // Window 2 is placed and sized on its own (#621 round 2, "log2"), by the eight-line frame whatever its line count, so
                // a moved Window 2 keeps its bottom edge as it grows and shrinks. Until moved it stands above Window 1 (Vertical)
                // or at the right of the log's width beside it (Horizontal), and follows Window 1.
                var placement2 = ResolveWindow(StockUiWindowIds.Log2, place2.Frame, width, height, out bool moved2);
                if (!placement2.Hidden)
                {
                    float s2 = placement2.Scale;
                    // Vertical: Window 2 shares the log's full width on the screen whatever its own scale (#621 round 4), so a
                    // larger Window 2 has larger text in the same width. Either way never wider than the screen.
                    if (!horizontal) width2 = fullWidth * s / s2;
                    width2 = Math.Min(ApplyWidthSetting(width2, StockUiSettingKey.Window2Width), width / s2);
                    _logTextWidth[1] = width2 - StockUiChatWindow.TextLeft - StockUiChatWindow.TextRight;
                    float fullHeight2 = menu2.Frame.Height;
                    float height2 = Math.Min(fullHeight2, StockUiChatWindow.WindowHeight(display2));
                    float rise2 = (fullHeight2 - height2) / StockUiChatWindow.RowPitch;
                    float x2, bottom2;
                    if (moved2)
                    {
                        x2 = Math.Clamp(placement2.X, 0, Math.Max(0, width - width2 * s2));
                        bottom2 = Math.Clamp(placement2.Y + place2.Frame.Height * s2, Math.Min(height2 * s2, height), height);
                    }
                    else if (horizontal)
                    {
                        x2 = Math.Max(0, placement.X + fullWidth * s - width2 * s2);
                        bottom2 = logBottom;
                    }
                    else
                    {
                        x2 = placement.X;
                        bottom2 = window1.Y - 2 * s;
                    }
                    var window2 = new StockUiPlacement(x2, bottom2 - height2 * s2, s2, false);
                    _logTop = StockUiWindowPlacement.LogTop(window1.Y, window2.Y, moved2, horizontal);
                    DrawLog(renderer, library, chat.Log, 2, menu2, window2, width2, height2,
                        StockUiChatWindow.RowsThatFit(fullHeight2 - StockUiChatWindow.BottomPadding, maxRows2), "Window 2",
                        chat.IsLogSelected, logFont, rise2);
                    var origin2 = new StockUiPlacement(x2, bottom2 - place2.Frame.Height * s2, s2, false);
                    Drag.Register(StockUiWindowIds.Log2, place2.Frame, origin2, window2.X, window2.Y, width2 * s2, height2 * s2,
                        fixedCorner: horizontal ? UiAnchor.BottomRight : UiAnchor.BottomLeft);
                    _logWindowRects.Add((window2.X, window2.Y, width2 * s2, height2 * s2));
                }
            }

            DrawInputLine();

            void DrawInputLine()
            {
                if (!hasInline || inputPlacement.Hidden) return;
                float inputScale = inputPlacement.Scale;
                // Window 1's width, never wider than the screen at the line's own scale when it was moved (#621 round 4).
                float inputWidth = passwordEntry ? inline.Frame.Width : Math.Min(width1, width / inputScale);
                if (inputMoved) inputPlacement = inputPlacement with { X = Math.Clamp(inputPlacement.X, 0, Math.Max(0, width - inputWidth * inputScale)) };
                float stripHeight = inline.Frame.Height;
                if (!inputOpen || logFont == null)
                {
                    if (Drag.Unlocked)
                    {
                        renderer.DrawMenu(inline, inputPlacement, includeButtons: false, inputWidth, opaqueBody: true);
                        Drag.Register(StockUiWindowIds.ChatInput, inline.Frame, inputPlacement, hitWidth: inputWidth * inputScale, hitHeight: stripHeight * inputScale, placeholder: true);
                    }
                    return;
                }
                StockUiChatWindow.DrawInput(renderer, library, logFont, inline, inputPlacement, inputWidth, input, Stopwatch.GetTimestamp(),
                    _font, session.ActionService.Menus);
                Drag.Register(StockUiWindowIds.ChatInput, inline.Frame, inputPlacement, hitWidth: inputWidth * inputScale, hitHeight: stripHeight * inputScale);
            }
        }

        private void DrawLog(StockUiRenderer renderer, UiResourceLibrary library, StockUiChatLog log, int window,
            UiMenuDefinition menu, StockUiPlacement placement, float frameWidth, float frameHeight, int rows, string title, bool selected,
            StockUiLogFont? logFont, float riseRows = 0)
        {
            if (logFont == null)
            {
                renderer.DrawMenu(menu, placement, includeButtons: false, frameWidth, frameHeight: frameHeight);
                return;
            }
            // A window shows at most as many lines as rows (each line wraps to one row or more); two more are copied
            // for the rows that slide out of the top while new ones slide in.
            log.CopyVisible(window, rows + 2, _logLines);
            StockUiChatWindow.DrawLog(renderer, library, menu, logFont, _font, placement, frameWidth, frameHeight, rows, _logLines,
                Settings.GetValue(StockUiSettingKey.LogTimestamp), log.ScrollOffset(window) > 0, title, selected, DialogWaitLine(log, window),
                _logScroll[Math.Clamp(window - 1, 0, 1)], Settings, riseRows);
        }

        /// <summary>Each log window's slide of newly arrived rows (see StockUiChatWindow.LogScrollState).</summary>
        private readonly StockUiChatWindow.LogScrollState[] _logScroll = { new(), new() };

        /// <summary>
        /// Which of a log window's lines, counted from the newest (0), is the last line of the event line waiting for Confirm, for
        /// its page-wait arrow: the number of lines printed below it (#1360); -1 when no line waits in this window.
        /// </summary>
        private int DialogWaitLine(StockUiChatLog log, int window) => !_dialogWaiting ? -1
            : DialogWaitLine(log.AddedCount(window), window == 2 ? _dialogMark.Window2 : _dialogMark.Window1,
                window == 2 ? _dialogEnd.Window2 : _dialogEnd.Window1);

        /// <summary>
        /// <see cref="DialogWaitLine(StockUiChatLog, int)"/> from a window's line count (<paramref name="added"/>) and the counts
        /// before (<paramref name="mark"/>) and after (<paramref name="end"/>) the waiting event line printed.
        /// </summary>
        internal static int DialogWaitLine(long added, long mark, long end)
        {
            long below = added - end;
            return below >= 0 && end > mark ? (int)Math.Min(below, int.MaxValue) : -1;
        }

        private (long Window1, long Window2) _dialogMark, _dialogEnd;

        /// <summary>Whether the session's event dialog waits for Confirm this frame (the log then shows the wait arrow).</summary>
        private bool _dialogWaiting;

        /// <summary>The drawn session's log windows' reactive sizing (Window 1, Window 2): one of <see cref="_logSizings"/>.</summary>
        private StockUiLogSizing[] _logSizing = { new(), new() };

        /// <summary>
        /// Each character's own log window sizing (#377). One HUD draws whichever character the viewport shows; with a shared
        /// sizing a switch read the other log's arrived-line counter as that many new lines and grew the window line by line,
        /// as if the log replayed. The characters not shown keep theirs up to date (<see cref="TickHiddenLog"/>).
        /// </summary>
        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<CharacterSession, StockUiLogSizing[]> _logSizings = new();

        /// <summary>The session whose log was drawn last (render thread).</summary>
        private CharacterSession? _logSession;

        private StockUiLogSizing[] LogSizingFor(CharacterSession session) =>
            _logSizings.GetValue(session, _ => new StockUiLogSizing[] { new(), new() });

        /// <summary>A character's reactive sizing of log window 1 or 2 (its own, #377).</summary>
        public StockUiLogSizing LogSizing(CharacterSession session, int window) => LogSizingFor(session)[window == 2 ? 1 : 0];

        /// <summary>
        /// Takes the drawn session's log state. On a switch the rows' slide starts over from the log as it stands, so the
        /// other character's lines do not slide in as new ones (#377).
        /// </summary>
        private void UseLogSession(CharacterSession session)
        {
            if (ReferenceEquals(session, _logSession)) return;
            _logSession = session;
            _logSizing = LogSizingFor(session);
            foreach (var scroll in _logScroll) scroll.Reset();
        }

        /// <summary>
        /// Whether an event question (the query window, opcode 0x24) is open: Window 1, which it stands on, stays at its full size
        /// meanwhile (#1125). Retail on local LSB (2026-12-12, Northern San d'Oria) kept the whole log up under the Seekers of
        /// Adoulin prompt for minutes on the black screen, so the prompt stood over the compass and hid it; GordianXI's reactive
        /// log had shut, leaving the prompt alone at the bottom with the compass and clock beside it. PROVISIONAL: an NPC's
        /// question in play is assumed to keep the log up the same way (not seen in retail past the log's own idle time).
        /// </summary>
        private static bool QuestionOpen(CharacterSession session) => session.ActionService.Menus.OpenMenus.Any(m => m.IsQuery);

        /// <summary>
        /// Advances a log's reactive sizing (Window 2's only while the log is split); it shows the maximum while the player
        /// reads the window (selected, scrolled back, typing, or placing the UI), and Window 1's under an event question.
        /// </summary>
        private static void UpdateLogSizing(StockUiLogSizing[] sizing, StockUiChat chat, StockUiSettings settings, bool unlocked, bool question, int multi, double now, (int Window1, int Window2) dialogFloor,
            Func<int, int, int>? newestRows)
        {
            // Window 2 is a copy of Window 1 with its own settings: one routine, configured per window (#369: an NPC line
            // waiting for Confirm keeps either window up, whichever the dialog channel is routed to).
            UpdateWindowSizing(sizing[0], 1, chat, settings, unlocked || question || chat.Input.IsOpen, now, dialogFloor.Window1, newestRows,
                StockUiSettingKey.Window1ReactiveSizing, StockUiSettingKey.Window1MinLines, StockUiSettingKey.Window1MaxLines, StockUiSettingKey.Window1ResizeTime);
            if (multi != 0)
            {
                UpdateWindowSizing(sizing[1], 2, chat, settings, unlocked, now, dialogFloor.Window2, newestRows,
                    StockUiSettingKey.Window2ReactiveSizing, StockUiSettingKey.Window2MinLines, StockUiSettingKey.Window2MaxLines, StockUiSettingKey.Window2ResizeTime);
            }
        }

        private static void UpdateWindowSizing(StockUiLogSizing sizing, int window, StockUiChat chat, StockUiSettings settings, bool expanded, double now,
            int dialogFloor, Func<int, int, int>? newestRows, StockUiSettingKey reactive, StockUiSettingKey minLines, StockUiSettingKey maxLines, StockUiSettingKey resizeTime) =>
            sizing.Update(now, chat.Log.AddedCount(window), settings.IsOn(reactive), settings.GetValue(minLines), settings.GetValue(maxLines),
                StockUiLogSizing.ResizeSeconds(settings.GetValue(resizeTime)),
                expanded: expanded || chat.IsLogSelected || chat.Log.ScrollOffset(window) > 0, floor: dialogFloor,
                shrinkRequests: chat.LogShrinkRequests,
                rowsOfNewest: newestRows == null ? null : lines => newestRows(window, lines));

        /// <summary>
        /// Counts the wrapped rows of a log window's newest lines (window, line count), as the log draws them, so a line that wraps
        /// grows the window by all its rows (#519). Null before the log font loads (each line then counts one row).
        /// </summary>
        private static Func<int, int, int>? NewestRows(StockUiChat chat, StockUiLogFont? logFont, float[] textWidth, int timestamp)
        {
            if (logFont == null) return null;
            return (window, count) =>
            {
                var lines = new List<ChatLogLine>(count);
                chat.Log.CopyVisible(window, count, lines);
                int rows = 0;
                foreach (var line in lines) rows += StockUiChatLog.GetWrappedRows(line, logFont.GetAdvance, textWidth[window - 1], timestamp).Count;
                return Math.Max(count, rows);
            };
        }

        /// <summary>Each log window's text width as last drawn (authored pixels), for working out how many rows a dialog line takes.</summary>
        private readonly float[] _logTextWidth = { 366 - StockUiChatWindow.TextLeft - StockUiChatWindow.TextRight, 366 - StockUiChatWindow.TextLeft - StockUiChatWindow.TextRight };

        /// <summary>
        /// The rows each log window must keep while an event line waits for Confirm (#369): the wrapped rows of the lines that dialog
        /// added to that window (<see cref="Gordian.Engine.Events.EventDialogController.DialogLogMark"/>), the window still growing and
        /// shrinking above that. Zero when nothing waits.
        /// </summary>
        private static (int Window1, int Window2) DialogFloors(CharacterSession session, StockUiChat chat, StockUiLogFont? logFont, float[] textWidth)
        {
            if (!session.Events.IsWaitingForConfirm) return (0, 0);
            var mark = session.Events.DialogLogMark;
            int timestamp = session.ActionService.UiSettings.GetValue(StockUiSettingKey.LogTimestamp);
            int Rows(int window, long marked)
            {
                long added = chat.Log.AddedCount(window) - marked;
                if (added <= 0) return 0;
                var lines = new List<ChatLogLine>();
                chat.Log.CopyVisible(window, (int)Math.Min(added, 40), lines);
                if (logFont == null) return lines.Count;
                int rows = 0;
                foreach (var line in lines) rows += StockUiChatLog.GetWrappedRows(line, logFont.GetAdvance, textWidth[window - 1], timestamp).Count;
                return Math.Max(1, rows);
            }
            return (Rows(1, mark.Window1), chat.Log.MultiWindow ? Rows(2, mark.Window2) : 0);
        }

        /// <summary>
        /// Keeps the log windows of a character not on screen sized as its lines arrive (#377), so a switch to it shows its
        /// log at once, as it already was. Render thread; the session being drawn is skipped.
        /// </summary>
        public void TickHiddenLog(CharacterSession session)
        {
            ArgumentNullException.ThrowIfNull(session);
            if (ReferenceEquals(session, _logSession)) return;
            var settings = session.ActionService.UiSettings;
            int multi = settings.GetValue(StockUiSettingKey.LogMultiWindow);
            session.Chat.SetMultiWindow(multi != 0);
            UpdateLogSizing(LogSizingFor(session), session.Chat, settings, session.ActionService.UiDrag.Unlocked, QuestionOpen(session), multi,
                Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, DialogFloors(session, session.Chat, _logFont, _logTextWidth),
                NewestRows(session.Chat, _logFont, _logTextWidth, settings.GetValue(StockUiSettingKey.LogTimestamp)));
        }

        /// <summary>
        /// The frame for a log window showing <paramref name="lines"/> lines ("log1".."log8"; "logwindo" is the same
        /// frame as "log8") and its row count.
        /// </summary>
        private static bool TryGetLogFrame(UiResourceLibrary library, int lines, out UiMenuDefinition menu, out int rows)
        {
            rows = Math.Clamp(lines, 1, 20);
            if (rows > 8)
            {
                // The UI DAT authors "log1".."log8" only (checked 2026-10-18); retail's way past 8 lines is not known,
                // so the log8 frame grows 16 px per extra line (the pitch of log1..log8), bottom edge fixed.
                if (!library.TryGetMenu("log8", out var log8)) { menu = null!; return false; }
                var cache = TallLogFrames.GetValue(library, _ => new Dictionary<int, UiMenuDefinition>());
                if (!cache.TryGetValue(rows, out menu!)) cache[rows] = menu = StretchedLogFrame(log8, rows);
                return true;
            }
            if (library.TryGetMenu($"log{rows}", out menu)) return true;
            rows = 8;
            return library.TryGetMenu("logwindo", out menu);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UiResourceLibrary, Dictionary<int, UiMenuDefinition>> TallLogFrames = new();

        private static UiMenuDefinition StretchedLogFrame(UiMenuDefinition log8, int rows)
        {
            short extra = (short)((rows - 8) * 16);
            var f = log8.Frame;
            return new UiMenuDefinition
            {
                DatId = log8.DatId, Category = log8.Category, Name = $"log{rows}", MenuType = log8.MenuType, Buttons = log8.Buttons,
                Frame = new UiMenuFrame
                {
                    X = f.X, Y = (short)(f.Y - extra), CursorOffsetX = f.CursorOffsetX, CursorOffsetY = f.CursorOffsetY,
                    Width = f.Width, Height = (short)(f.Height + extra), AuthoredHeight = f.Height, DrawOffsetX = f.DrawOffsetX, DrawOffsetY = f.DrawOffsetY,
                    Anchor = f.Anchor, Shapes = f.Shapes, HelpTextId = f.HelpTextId, TitleTextId = f.TitleTextId,
                },
            };
        }

        /// <summary>A window's "Window Width" setting (percent of its full width; never narrower than 128 px).</summary>
        private float ApplyWidthSetting(float fullWidth, StockUiSettingKey key)
        {
            int percent = Math.Clamp(Settings.GetValue(key), 0, 100);
            return Math.Max(Math.Min(128, fullWidth), fullWidth * percent / 100f);
        }

        /// <summary>A party or alliance window's Treasure Pool roll column, kept until the log is drawn.</summary>
        private readonly record struct RollColumn(UiMenuDefinition Window, StockUiPlacement Placement, List<string> Texts, bool Label);

        /// <summary>This frame's roll columns (<see cref="DrawRollColumns"/>).</summary>
        private readonly List<RollColumn> _rollColumns = new();

        /// <summary>
        /// The Treasure Pool's roll columns beside the party and alliance windows, drawn after the log windows: retail's
        /// boxes stand over the log where it reaches them (local LSB, 2026-12-11, #1080).
        /// </summary>
        private void DrawRollColumns(StockUiRenderer renderer)
        {
            if (_font is not { } font) return;
            foreach (var column in _rollColumns)
            {
                StockUiTreasureWindow.DrawRollColumn(renderer, font, column.Window, column.Placement, column.Texts, column.Label);
            }
        }

        /// <summary>Whether the chat modes are open over <paramref name="menu"/> (a loop: this runs every frame).</summary>
        private static bool HasChatModesOver(IReadOnlyList<StockUiOpenMenu> open, StockUiOpenMenu menu)
        {
            for (int i = 0; i < open.Count; i++)
            {
                if (ReferenceEquals(open[i].Parent, menu) && open[i].Name.Equals(StockUiMenuEntries.ChatModeMenu, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Whether a Cast Lot / Pass window is among the open menus (a loop: this runs every frame the list is open).</summary>
        private static bool HasTreasureAction(IReadOnlyList<StockUiOpenMenu> open)
        {
            for (int i = 0; i < open.Count; i++)
            {
                if (open[i].TreasureActionSlot != null) return true;
            }
            return false;
        }

        /// <summary>
        /// The party window as drawn this frame: its placement, its frame, whether the player moved it, and the pet row to draw
        /// beside it once the log is drawn (null with no pet).
        /// </summary>
        private readonly record struct PartyWindow(StockUiPlacement Placement, UiMenuFrame Frame, bool Moved, PetRow? Pet = null);

        /// <summary>The pet row: the pet's name and HP, and its place beside the party window's bottom row (name's top-left, screen px).</summary>
        private readonly record struct PetRow(string Name, int Hpp, float X, float Y, float Scale);

        /// <summary>
        /// The pet row, drawn after the log windows, which it clears: lifted above the one that covers its place while the log
        /// is shown, and not drawn while the full-screen log is open (#867, <see cref="StockUiPartyWindow.PetRowTop"/>).
        /// </summary>
        private void DrawPetRow(StockUiRenderer renderer, CharacterSession session, PetRow pet)
        {
            if (_font is not { } font
                || StockUiPartyWindow.PetRowTop(pet.X, pet.Y, pet.Scale, _logWindowRects, session.Chat.FullLogOpen) is not { } y) return;
            StockUiPartyWindow.DrawPetRow(renderer, font, pet.Name, pet.Hpp, pet.X, y, pet.Scale);
        }

        /// <summary>
        /// The party window shows your own party: "ptw0" (titled Solo) outside a party and "ptw1".."ptw6" by member
        /// count in one (or in an alliance).
        /// </summary>
        private PartyWindow? DrawPartyWindow(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session,
            PartyGroups groups, uint width, uint height)
        {
            int count = groups.InGroup ? Math.Clamp(groups.Own.Count, 1, 6) : 1;
            if (!library.TryGetMenu(groups.InGroup ? $"ptw{count}" : "ptw0", out var menu)) return null;

            var placement = ResolveWindow(StockUiWindowIds.Party, menu.Frame, width, height, out bool moved);
            var result = new PartyWindow(placement, menu.Frame, moved);
            if (placement.Hidden) return result;
            renderer.DrawMenu(menu, placement, includeButtons: false, opaqueBody: true);
            Drag.Register(StockUiWindowIds.Party, menu.Frame, placement);
            if (session.Party.HasPendingInvite && _font is { } inviteFont) StockUiPartyWindow.DrawInviteIcon(renderer, inviteFont, placement);

            var font = _font;
            if (font == null) return result;
            var rows = GetPartyRows(session, groups, count, _resources);
            StockUiPartyWindow.Draw(renderer, font, menu, placement, rows, Layout.ShowPartyTp);
            var memberIds = groups.InGroup ? groups.Own.Take(count).Select(m => m.ServerId).ToList() : new List<uint> { session.LocalPlayer.ServerId };
            DrawRowSelector(renderer, library, session, menu, placement, memberIds);
            // The pet beside the window's bottom row (#904), unless a blood pact list shows it in its info window (image-46).
            // It is drawn after the log, which it clears (#867).
            if (session.Pet.Current is { } pet && !ShowsPetInInfo(session.ActionService.Menus)
                && StockUiPartyWindow.PetRowPlace(menu, placement, count) is { } petPlace)
            {
                string petName = string.IsNullOrEmpty(pet.Name) && session.World.TryGetByServerId(pet.ServerId, out var petEntity) && petEntity != null ? petEntity.Name : pet.Name;
                result = result with { Pet = new PetRow(petName, pet.Hpp, petPlace.X, petPlace.Y, placement.Scale) };
            }
            if (session.Treasure.Count > 0) StockUiTreasureWindow.DrawChest(renderer, font, placement);
            if (RollTexts(session, groups.InGroup ? groups.Own.Take(count).Select(m => m.ServerId) : new[] { session.LocalPlayer.ServerId }) is { } rolls)
            {
                _rollColumns.Add(new RollColumn(menu, placement, rolls, Label: true));
            }
            if (Layout.ShowPartyStatusIcons && _statusIcons is { } icons)
            {
                StockUiPartyWindow.DrawStatusIcons(renderer, icons, menu, placement, rows, Layout.PartyStatusIconSide);
            }
            return result;
        }

        /// <summary>
        /// The alliance's other parties, in the "raid1" (upper) and "raid2" (lower) windows: authored above the target
        /// window's slot, so they stay put whether or not something is targeted (as in retail captures).
        /// </summary>
        private void DrawAllianceWindows(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, PartyGroups groups, uint width, uint height)
        {
            var font = _font;
            int windows = Drag.Unlocked ? 2 : Math.Min(groups.Others.Count, 2);
            for (int i = 0; i < windows; i++)
            {
                if (!library.TryGetMenu($"raid{i + 1}", out var menu)) continue;
                string id = i == 0 ? StockUiWindowIds.Alliance1 : StockUiWindowIds.Alliance2;
                var placement = ResolveWindow(id, menu.Frame, width, height, out _);
                if (placement.Hidden) continue;
                if (i >= groups.Others.Count)
                {
                    DrawPlaceholder(renderer, id, menu, placement);
                    continue;
                }
                renderer.DrawMenu(menu, placement, includeButtons: false, opaqueBody: true);
                Drag.Register(id, menu.Frame, placement);
                if (font == null) continue;

                var rows = new List<PartyRowVitals>(6);
                foreach (var m in groups.Others[i].Take(6)) rows.Add(ToRow(m, session.World.CurrentZoneId, _resources));
                StockUiPartyWindow.DrawAllianceRows(renderer, font, menu, placement, rows);
                DrawRowSelector(renderer, library, session, menu, placement, groups.Others[i].Take(6).Select(m => m.ServerId).ToList());
                if (RollTexts(session, groups.Others[i].Take(6).Select(m => m.ServerId)) is { } rolls)
                {
                    _rollColumns.Add(new RollColumn(menu, placement, rolls, Label: false));
                }
            }
        }

        /// <summary>
        /// The sub-target cursor's selector beside its member's row in the party or an alliance window (retail image-26,
        /// 2026-10-12): the half-size menu cursor, its tip at the row's left edge, level with the name (6 px down). The current
        /// target gets the same one on its row, however it was picked (#675; <c>PlayerActionService.PartyListCursorId</c>).
        /// </summary>
        private static void DrawRowSelector(StockUiRenderer renderer, UiResourceLibrary library, CharacterSession session, UiMenuDefinition menu,
            StockUiPlacement placement, IReadOnlyList<uint> memberIds)
        {
            uint cursorId = session.ActionService.PartyListCursorId;
            if (cursorId == 0) return;
            int index = -1;
            for (int i = 0; i < memberIds.Count && i < menu.Buttons.Count; i++)
            {
                if (memberIds[i] == cursorId) index = i;
            }
            if (index < 0) return;
            var button = menu.Buttons[index];
            float s = placement.Scale;
            var tip = new Vector2(placement.X + (button.X - 1) * s, placement.Y + (button.Y + RowSelectorDrop) * s);
            StockUiTargetWindow.DrawRowSelector(renderer, library, tip, s, Stopwatch.GetTimestamp());
        }

        private const float RowSelectorDrop = 6;

        /// <summary>Whether an open blood pact list draws the pet in its info window (then the floating pet row is left out).</summary>
        private static bool ShowsPetInInfo(StockUiMenuController menus) =>
            !menus.Suspended && menus.OpenMenus.LastOrDefault(m => m.IsActionList) is { ActionList: StockUiActionList.PetAbilities, ActionCategory: 6 or 10 };

        /// <summary>
        /// The "roll" column's texts for some members while the Treasure Pool list is open: each one's lot or pass on the
        /// selected item (#143); null when the list is not open.
        /// </summary>
        private static List<string>? RollTexts(CharacterSession session, IEnumerable<uint> memberIds)
        {
            StockUiOpenMenu? list = null;
            foreach (var menu in session.ActionService.Menus.OpenMenus)
            {
                if (menu.IsTreasureList) list = menu;
            }
            if (list?.SelectedTreasureRow is not { } row) return null;
            uint localId = session.LocalPlayer.ServerId;
            var texts = new List<string>(6);
            foreach (uint id in memberIds) texts.Add(StockUiTreasurePool.RollText(session.Treasure.GetMemberEntry(row.Slot, id, localId)));
            return texts;
        }

        private static List<PartyRowVitals> GetPartyRows(CharacterSession session, PartyGroups groups, int count, ResourceManager? resources)
        {
            var rows = new List<PartyRowVitals>(count);
            var local = session.LocalPlayer;
            if (!groups.InGroup)
            {
                rows.Add(new PartyRowVitals(session.CharacterName, local.CurrentHp, Percent(local.CurrentHp, local.MaxHp),
                    local.CurrentMp, Percent(local.CurrentMp, local.MaxMp), local.CurrentTp, IsLeader: false,
                    StatusIds: local.GetStatusEffectIds()));
                return rows;
            }

            for (int i = 0; i < count && i < groups.Own.Count; i++)
            {
                var m = groups.Own[i];
                if (m.ServerId != 0 && m.ServerId == local.ServerId)
                {
                    // Our own row reads the local player's live vitals and status (always current; the party copy
                    // only updates when the server relays 0x0DF/0x0DD for us, and 0x076 never lists us).
                    string ownName = m.Name.Length > 0 ? m.Name : session.CharacterName;
                    rows.Add(new PartyRowVitals(ownName, local.CurrentHp, Percent(local.CurrentHp, local.MaxHp),
                        local.CurrentMp, Percent(local.CurrentMp, local.MaxMp), local.CurrentTp, m.IsLeader, m.IsAllianceLeader,
                        local.GetStatusEffectIds()));
                    continue;
                }
                rows.Add(ToRow(m, session.World.CurrentZoneId, resources));
            }
            // The balls at the right (#489): the member the party is synced to (red), the quartermaster (green).
            for (int i = 0; i < rows.Count; i++)
            {
                var m = groups.Own[i];
                var mark = (m.IsLevelSynced ? PartyRowMark.LevelSyncTarget : PartyRowMark.None) | (m.IsQuartermaster ? PartyRowMark.Quartermaster : PartyRowMark.None);
                if (mark != PartyRowMark.None) rows[i] = rows[i] with { Mark = mark };
            }
            return rows;
        }

        private static PartyRowVitals ToRow(PartyMember m, ushort currentZoneId, ResourceManager? resources) =>
            new(m.Name, (int)m.Hp, m.Hpp, (int)m.Mp, m.Mpp, (int)m.Tp, m.IsLeader, m.IsAllianceLeader, m.StatusEffectIds,
                m.IsInOtherZone(currentZoneId) ? ZoneRowName(m.ZoneId, resources) : null);

        /// <summary>The parenthesised zone text for a member in zone <paramref name="zoneId"/>: the compact name from ROM/165/85.</summary>
        internal static string ZoneRowName(ushort zoneId, ResourceManager? resources)
        {
            if (resources != null && resources.TryGetString(DMsgCategory.ZoneNamesCompact, zoneId, out var name))
            {
                return StockUiPartyWindow.ZoneRowText(name);
            }
            return StockUiPartyWindow.ZoneRowText("Zone " + zoneId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static int Percent(int value, int max) => max > 0 ? Math.Clamp(value * 100 / max, 0, 100) : 100;
    }
}

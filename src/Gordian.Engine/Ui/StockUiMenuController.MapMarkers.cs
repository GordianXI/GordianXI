// src/Gordian.Engine/Ui/StockUiMenuController.MapMarkers.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    /// <summary>A Markers slot being named (Change Name, or right after placing): the zone, the slot (0-19) and the shared text field.</summary>
    public sealed record StockUiMarkerNameEdit(int Zone, int Slot, StockUiTextField Field);

    /// <summary>A marker being placed: its slot (0-19), the map it goes on and where it is now, in map pixels.</summary>
    public sealed class StockUiMarkerPlacing
    {
        public StockUiMarkerPlacing(int slot, int map, float u, float v)
        {
            Slot = slot;
            Map = map;
            U = u;
            V = v;
        }

        public int Slot { get; }
        public int Map { get; }
        public float U { get; internal set; }
        public float V { get; internal set; }
    }

    public sealed partial class StockUiOpenMenu
    {
        /// <summary>The Markers list (<see cref="StockUiMapMarkers.ListMenu"/>).</summary>
        public bool IsMarkerList { get; init; }

        /// <summary>A slot's options (<see cref="StockUiMapMarkers.SlotMenu"/>).</summary>
        public bool IsMarkerOptions { get; init; }

        /// <summary>The list's page: 0 shows slots 1-10, 1 slots 11-20.</summary>
        public int MarkerPage { get; internal set; }

        /// <summary>The slot (0-19) under the list's cursor.</summary>
        public int MarkerSlot => MarkerPage * StockUiMapMarkers.SlotsPerPage + SelectedButtonId - 1;

        /// <summary>The slot (0-19) a slot's options are for.</summary>
        public int MarkerSlotNumber { get; init; }

        /// <summary>The zone whose markers the list shows.</summary>
        public int MarkerZone { get; init; }

        /// <summary>A slot (0-19) of the list's zone as it is now.</summary>
        public StockUiMapMarker MarkerAt(int slot) => ItemOwner?.MapMarkers.Get(MarkerZone, slot) ?? StockUiMapMarker.Empty;

        /// <summary>The slot being named, when it is one of this list's zone; null otherwise.</summary>
        public StockUiMarkerNameEdit? MarkerNameEdit => ItemOwner?.MarkerNameEdit is { } edit && edit.Zone == MarkerZone ? edit : null;

        /// <summary>The marker being placed on this Map window, or null.</summary>
        public StockUiMarkerPlacing? MarkerPlacing { get; internal set; }

        /// <summary>
        /// A map point (map pixels) the drawer puts where the character stands on opening (<see cref="StockUiMap.AnchorX"/>) the
        /// next time it draws: a marker's Check. Cleared once done.
        /// </summary>
        public (float U, float V)? MapFocus { get; set; }
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>Every zone's Markers this session (#1029: retail keeps them until logout).</summary>
        public StockUiMapMarkerBook MapMarkers { get; } = new();

        /// <summary>
        /// The character's map point (map pixels) on a zone's map, or null when it is not on that map or the map has no known
        /// scale; set by the HUD, which knows where each map's image sits.
        /// </summary>
        public Func<int, int, (float U, float V)?>? PlayerMapPoint { get; set; }

        /// <summary>The Markers list's page and the zone it was turned in: retail keeps the page while the zone stays (2026-12-10).</summary>
        private (int Zone, int Page) _markerPage;

        private volatile StockUiMarkerNameEdit? _markerNameEdit;

        /// <summary>The Markers slot being named, or null.</summary>
        public StockUiMarkerNameEdit? MarkerNameEdit => _markerNameEdit;

        /// <summary>The open Markers list, if any.</summary>
        public StockUiOpenMenu? MarkerList
        {
            get
            {
                var open = _open;
                for (int i = open.Length - 1; i >= 0; i--)
                {
                    if (open[i].IsMarkerList) return open[i];
                }
                return null;
            }
        }

        /// <summary>Markers on the Map window: the list of the zone's 20 slots over the Map list, on the page last shown in the zone.</summary>
        private void OpenMarkers(StockUiOpenMenu map)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiMapMarkers.ListMenu, out var definition))
            {
                NoticePosted?.Invoke("Markers: this window is not available in this session.");
                return;
            }
            lock (_sync)
            {
                var list = new StockUiOpenMenu(definition, map, Array.Empty<string>(), null)
                {
                    IsMarkerList = true,
                    ItemOwner = this,
                    MarkerZone = map.MapZone,
                    MarkerPage = _markerPage.Zone == map.MapZone ? _markerPage.Page : 0,
                };
                list.SelectedButtonId = 1;
                PushOpen(list);
            }
            Changed?.Invoke();
        }

        /// <summary>Left / right on the Markers list: the other page (they wrap); the cursor keeps its row.</summary>
        private bool TurnMarkerPage(StockUiOpenMenu list, bool forward)
        {
            int pages = StockUiMapMarkers.PageCount;
            list.MarkerPage = (list.MarkerPage + (forward ? 1 : -1) + pages) % pages;
            _markerPage = (list.MarkerZone, list.MarkerPage);
            return true;
        }

        /// <summary>Confirm in the Markers windows; false when the top menu is neither of them.</summary>
        private bool TryActivateMarkers(StockUiOpenMenu top, UiMenuButton button)
        {
            if (top.IsMarkerList)
            {
                if (button.ButtonId is >= 1 and <= StockUiMapMarkers.SlotsPerPage) OpenMarkerOptions(top);
                return true;
            }
            if (!top.IsMarkerOptions) return false;
            ActivateMarkerOption(top, button.ButtonId);
            return true;
        }

        /// <summary>
        /// A slot's options (<c>mapv2</c>) left of the list, level with the slot (retail, slot 1): Mark (greyed), Markers and
        /// Change Name for an empty slot; Check, Delete and Change Name for a placed one. The cursor keeps the row last chosen.
        /// </summary>
        private void OpenMarkerOptions(StockUiOpenMenu list)
        {
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiMapMarkers.SlotMenu, out var template)) return;
            int slot = list.MarkerSlot;
            bool placed = MapMarkers.Get(list.MarkerZone, slot).Placed;
            var listFrame = list.Menu.Frame;
            int y = listFrame.Y + (list.SelectedButton?.Y ?? 0);
            y = Math.Clamp(y, 0, UiResourceLibrary.LayoutHeight - template.Frame.Height);
            var options = new StockUiOpenMenu(Placed(template, listFrame.X - template.Frame.Width, y, UiAnchor.TopRight), list, Array.Empty<string>(), null)
            {
                IsMarkerOptions = true,
                ItemOwner = this,
                MarkerZone = list.MarkerZone,
                MarkerSlotNumber = slot,
            };
            options.SetGreyed(placed ? null : new HashSet<int> { StockUiMapMarkers.CheckButton });
            options.LabelImages = placed
                ? new Dictionary<int, UiShapeReference> { [StockUiMapMarkers.PlaceButton] = new(0, StockUiMapMarkers.DeleteLabelImage, StockUiMapMarkers.LabelGroup) }
                : StockUiOpenMenu.NoLabelImages;
            options.SelectedButtonId = _markerOption;
            lock (_sync) PushOpen(options);
            Changed?.Invoke();
        }

        /// <summary>The row of the slot options last chosen (retail reopens them there).</summary>
        private int _markerOption = StockUiMapMarkers.CheckButton;

        private void ActivateMarkerOption(StockUiOpenMenu options, int buttonId)
        {
            if (options.IsGreyed(buttonId)) return;
            int zone = options.MarkerZone, slot = options.MarkerSlotNumber;
            var marker = MapMarkers.Get(zone, slot);
            _markerOption = buttonId;
            CloseMenu(options);
            switch (buttonId)
            {
                case StockUiMapMarkers.CheckButton when marker.Placed:
                    CheckMarker(marker);
                    break;
                case StockUiMapMarkers.PlaceButton when marker.Placed:
                    MapMarkers.Set(zone, slot, marker with { Placed = false });
                    break;
                case StockUiMapMarkers.PlaceButton:
                    BeginMarkerPlacing(slot);
                    break;
                case StockUiMapMarkers.ChangeNameButton:
                    BeginMarkerName(zone, slot);
                    break;
            }
            Changed?.Invoke();
        }

        /// <summary>Check: the map scrolls (to the marker's map first) so the marker stands where the character does on opening.</summary>
        private void CheckMarker(StockUiMapMarker marker)
        {
            lock (_sync)
            {
                if (MapWindow is not { } map) return;
                int index = IndexOfMap(map, marker.Map);
                if (index >= 0 && index != map.MapIndex) map.MapIndex = index;
                map.MapFocus = (marker.U, marker.V);
            }
        }

        private static int IndexOfMap(StockUiOpenMenu map, int mapNumber)
        {
            for (int i = 0; i < map.MapNumbers.Count; i++)
            {
                if (map.MapNumbers[i] == mapNumber) return i;
            }
            return -1;
        }

        /// <summary>
        /// Markers on an empty slot: a ball on the character (on the map shown; the view's centre when the character is not on
        /// it or the map has no known scale) that the movement input moves (<see cref="MoveMapView"/>) until Confirm places it.
        /// </summary>
        private void BeginMarkerPlacing(int slot)
        {
            lock (_sync)
            {
                if (MapWindow is not { } map) return;
                var at = PlayerMapPoint?.Invoke(map.MapZone, map.MapNumber)
                    ?? (map.MapCenterX * StockUiMap.MapImageSize, map.MapCenterY * StockUiMap.MapImageSize);
                map.MarkerPlacing = new StockUiMarkerPlacing(slot, map.MapNumber, at.U, at.V);
            }
        }

        /// <summary>
        /// While a marker is being placed: Confirm places it and its name is typed at once (retail), Cancel drops it. The
        /// movement input moves it (<see cref="MoveMapView"/>); the menu directions do nothing (retail). True while placing.
        /// </summary>
        private bool ProcessMarkerPlacing(InputState input)
        {
            StockUiMarkerPlacing? placing;
            int zone;
            bool confirm = input.WasActionTriggered(InputAction.Confirm), cancel = !confirm && input.WasActionTriggered(InputAction.Cancel);
            lock (_sync)
            {
                if (MapWindow is not { MarkerPlacing: { } p } map) return false;
                if (MarkerList is not { } list)
                {
                    // The list went (the menus closed): the marker is not placed.
                    map.MarkerPlacing = null;
                    return false;
                }
                if (!confirm && !cancel) return true;
                map.MarkerPlacing = null;
                placing = confirm ? p : null;
                zone = list.MarkerZone;
            }
            if (placing != null)
            {
                MapMarkers.Set(zone, placing.Slot, MapMarkers.Get(zone, placing.Slot) with { Placed = true, Map = placing.Map, U = placing.U, V = placing.V });
                SoundCue?.Invoke(StockUiSoundCue.Select);
                BeginMarkerName(zone, placing.Slot);
            }
            else
            {
                SoundCue?.Invoke(StockUiSoundCue.MenuCancel);
            }
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Change Name: the slot itself becomes the shared text field (#400), starting with its name; Enter keeps the text,
        /// Escape leaves the name as it was, Up / Down do nothing. As the equipment sets' Change Name.
        /// </summary>
        private void BeginMarkerName(int zone, int slot)
        {
            if (MacroField.IsOpen) MacroField.Commit(); // before the new edit: the old field's close handler runs now
            _markerNameEdit = new StockUiMarkerNameEdit(zone, slot, MacroField);
            OpenNameField(MapMarkers.Get(zone, slot).Name, StockUiMapMarkers.MaxNameLength,
                typed => MapMarkers.Set(zone, slot, MapMarkers.Get(zone, slot) with { Name = typed }),
                () => _markerNameEdit = null);
        }
    }
}

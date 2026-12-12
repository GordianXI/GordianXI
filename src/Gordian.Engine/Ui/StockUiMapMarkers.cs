// src/Gordian.Engine/Ui/StockUiMapMarkers.cs
using System;
using System.Collections.Generic;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// One Markers slot: its name (kept when the marker is deleted) and, once placed, where it stands on which of the zone's
    /// maps, in map pixels (0-512 across and down the zone map image, as <c>ZoneMapProjection.ToMap</c> gives them), so a
    /// marker works on maps without a known scale too.
    /// </summary>
    public readonly record struct StockUiMapMarker(string Name, bool Placed, int Map, float U, float V)
    {
        public static readonly StockUiMapMarker Empty = new(string.Empty, false, 0, 0, 0);
    }

    /// <summary>
    /// The Map window's Markers (#1029). Retail on local LSB, 2026-12-10, Southern San d'Oria and West Ronfaure, 1920 x 1080
    /// at UI 1:1 (issue #1029's captures and the 2026-12-10 checks): Map > Markers swaps the Map list for <c>mapv3</c> ("Markers", 10
    /// slots of 88 x 16 at 16,6 down, 16 px apart, with page arrows 11 and 12 outside the frame); Left / Right turn between two
    /// pages of 10 and wrap, so 20 markers. Each slot starts with a ball, <c>keytops3</c> #151 (dark purple) on page 1 and
    /// #153 (green) on page 2 while empty, #150 (pale lilac) and #152 (pale green) once placed, then the slot's name in the
    /// italic menu font. Confirm opens <c>mapv2</c> left of the list: an empty slot reads Mark (greyed, its kind-4 image
    /// #332), Markers, Change Name; a placed one Check (#5), Delete (#35), Change Name. Markers puts the slot's ball on the
    /// character and the movement input moves it (about one grid square, 32 map px, a second at the opening zoom); Confirm
    /// places it and the slot's name is typed at once. Check scrolls the map so the marker stands where the character does when
    /// the map opens (<see cref="StockUiMap.AnchorX"/>). Delete takes the marker off the map and keeps its name, the ball dark
    /// again. Only the shown page's markers are drawn, and only while the list is open. The markers are the zone's: another
    /// zone has its own 20; they stay through zone changes and are gone after logging out (the same character logged out and
    /// back in had none), so they live in this session only.
    /// </summary>
    public static class StockUiMapMarkers
    {
        public const string ListMenu = "mapv3", SlotMenu = "mapv2";

        /// <summary>The list's slot buttons are 1-10; 11 and 12 are its page arrows.</summary>
        public const int SlotsPerPage = 10, PageCount = 2, SlotCount = SlotsPerPage * PageCount;

        public const int PreviousPageButton = 11, NextPageButton = 12;

        /// <summary><c>mapv2</c>'s buttons: Check / Mark, Markers / Delete, Change Name.</summary>
        public const int CheckButton = 1, PlaceButton = 2, ChangeNameButton = 3;

        /// <summary>The element group of the labels and balls (<c>keytops3</c>), as a menu shape names it.</summary>
        public const string LabelGroup = "menu    keytops3";

        /// <summary><c>keytops3</c> images: the "Delete" label for a placed slot's second button.</summary>
        public const int DeleteLabelImage = 35;

        /// <summary><c>keytops3</c> balls (the <c>marker</c> texture's 16 x 16 cells drawn 12 x 12 from 2,2): placed, then empty, per page.</summary>
        public const int PlacedBallPage1 = 150, EmptyBallPage1 = 151, PlacedBallPage2 = 152, EmptyBallPage2 = 153;

        /// <summary>The help bar's title over the list and the slot's options (the DAT's title 79).</summary>
        public const string Title = "Markers";

        /// <summary>
        /// The longest name a slot takes. PROVISIONAL: retail's limit was not reached in the 2026-12-10 check; 15 is what the
        /// equipment sets' names take and fits the 88 px slot.
        /// </summary>
        public const int MaxNameLength = Gordian.Core.World.EquipmentSet.MaxNameLength;

        /// <summary>How far a held movement input moves the marker being placed, in map pixels a second (retail: about one 32 px grid square a second).</summary>
        public const float PlaceSpeed = 32f;

        /// <summary>The ball image of a slot (0-19) as it is now.</summary>
        public static int BallImage(int slot, bool placed) => slot < SlotsPerPage
            ? placed ? PlacedBallPage1 : EmptyBallPage1
            : placed ? PlacedBallPage2 : EmptyBallPage2;
    }

    /// <summary>The Markers of every zone visited this session (<see cref="StockUiMapMarkers"/>): 20 slots a zone.</summary>
    public sealed class StockUiMapMarkerBook
    {
        private readonly object _sync = new();
        private readonly Dictionary<int, StockUiMapMarker[]> _zones = new();

        /// <summary>A slot (0-19) of a zone's markers.</summary>
        public StockUiMapMarker Get(int zone, int slot)
        {
            if ((uint)slot >= StockUiMapMarkers.SlotCount) return StockUiMapMarker.Empty;
            lock (_sync) return _zones.TryGetValue(zone, out var slots) ? slots[slot] : StockUiMapMarker.Empty;
        }

        /// <summary>Replaces a slot (0-19) of a zone's markers.</summary>
        public void Set(int zone, int slot, StockUiMapMarker marker)
        {
            if ((uint)slot >= StockUiMapMarkers.SlotCount) return;
            lock (_sync)
            {
                if (!_zones.TryGetValue(zone, out var slots))
                {
                    slots = new StockUiMapMarker[StockUiMapMarkers.SlotCount];
                    Array.Fill(slots, StockUiMapMarker.Empty);
                    _zones[zone] = slots;
                }
                slots[slot] = marker;
            }
        }
    }
}

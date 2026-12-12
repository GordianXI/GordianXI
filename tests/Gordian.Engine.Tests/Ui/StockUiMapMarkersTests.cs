// tests/Gordian.Engine.Tests/Ui/StockUiMapMarkersTests.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The Map window's Markers (#1029): two wrapping pages of 10 slots per zone; an empty slot's options grey Mark, a placed
    /// one's read Check and Delete; Markers places a ball that the movement input moves and Confirm drops, then the name is
    /// typed; Check scrolls the map to the marker; Delete keeps the name; another zone has its own markers.
    /// </summary>
    public class StockUiMapMarkersTests
    {
        private static UiMenuButton Button(int id, int x, int y, int up = -1, int down = -1) => new()
        {
            ButtonId = (short)id, X = (short)x, Y = (short)y, Width = 88, Height = 16,
            NavUp = (sbyte)(up < 0 ? id : up), NavDown = (sbyte)(down < 0 ? id : down), NavLeft = (sbyte)id, NavRight = (sbyte)id,
        };

        private static UiMenuDefinition Column(string name, int count, int extraHeight = 0)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= count; i++)
            {
                buttons.Add(Button(i, 16, 6 + 16 * (i - 1), i == 1 ? count : i - 1, i == count ? 1 : i + 1));
            }
            if (name == StockUiMapMarkers.ListMenu)
            {
                buttons.Add(Button(StockUiMapMarkers.PreviousPageButton, -16, 7));
                buttons.Add(Button(StockUiMapMarkers.NextPageButton, 113, 7));
            }
            return new UiMenuDefinition
            {
                Name = name,
                Frame = new UiMenuFrame { X = 384, Y = 48, Width = 112, Height = (short)(10 + 16 * count + extraHeight), Anchor = UiAnchor.TopRight },
                Buttons = buttons,
            };
        }

        private sealed class Harness
        {
            public int Zone = 230;
            public readonly List<string> Notices = new();
            public readonly StockUiMenuController Menus;

            public Harness()
            {
                Menus = new StockUiMenuController
                {
                    Library = UiResourceLibrary.FromDefinitions(new[]
                    {
                        Column(StockUiMenuEntries.MainMenu, 12), Column(StockUiMap.MenuName, 3),
                        Column(StockUiMapMarkers.ListMenu, StockUiMapMarkers.SlotsPerPage), Column(StockUiMapMarkers.SlotMenu, 3),
                    }),
                    CurrentZone = () => Zone,
                    PlayerMapPoint = (zone, map) => zone == Zone ? (100f, 200f) : null,
                };
                Menus.NoticePosted += Notices.Add;
            }

            public StockUiOpenMenu OpenList()
            {
                Menus.CloseAll();
                Assert.True(Menus.OpenMainMenu());
                Menus.Top!.SelectedButtonId = 12; // Map
                Menus.Activate();
                Assert.NotNull(Menus.MapWindow);
                Menus.Top!.SelectedButtonId = StockUiMap.MarkersButton;
                Menus.Activate();
                var list = Menus.Top!;
                Assert.True(list.IsMarkerList);
                return list;
            }

            public StockUiOpenMenu Options(StockUiOpenMenu list, int row)
            {
                list.SelectedButtonId = row;
                Menus.Activate();
                var options = Menus.Top!;
                Assert.True(options.IsMarkerOptions);
                return options;
            }

            public void Choose(StockUiOpenMenu options, int button)
            {
                options.SelectedButtonId = button;
                Menus.Activate();
            }

            public void Press(GordianKey key)
            {
                var input = new InputState { MenuContext = true };
                var profile = InputProfile.CreateCompact();
                input.SetKeyDown(key);
                input.Update(profile, TimeSpan.FromMilliseconds(16));
                Menus.ProcessInput(input, TimeSpan.FromMilliseconds(16));
            }
        }

        [Fact]
        public void Markers_ListsTwoWrappingPages_OnTheMapsWindow()
        {
            var h = new Harness();
            var list = h.OpenList();
            Assert.Equal(0, list.MarkerPage);
            Assert.Equal(230, list.MarkerZone);
            Assert.Equal(0, list.MarkerSlot);
            h.Menus.Move(InputAction.MenuRight);
            Assert.Equal(1, list.MarkerPage);
            Assert.Equal(10, list.MarkerSlot); // slot 11, the cursor on the same row
            h.Menus.Move(InputAction.MenuRight);
            Assert.Equal(0, list.MarkerPage); // wraps
            h.Menus.Move(InputAction.MenuLeft);
            Assert.Equal(1, list.MarkerPage);
            // The page stays while the zone does (retail), and starts on page 1 in another zone.
            Assert.Equal(1, h.OpenList().MarkerPage);
            h.Zone = 100;
            Assert.Equal(0, h.OpenList().MarkerPage);
            Assert.Empty(h.Notices);
        }

        [Fact]
        public void Markers_PlaceMoveNameCheckAndDelete()
        {
            var h = new Harness();
            var list = h.OpenList();
            var map = h.Menus.MapWindow!;

            // An empty slot: Mark greyed, the cursor on it (retail), no Delete label.
            var options = h.Options(list, 3);
            Assert.True(options.IsGreyed(StockUiMapMarkers.CheckButton));
            Assert.Equal(StockUiMapMarkers.CheckButton, options.SelectedButtonId);
            Assert.Empty(options.LabelImages);
            h.Menus.Activate(); // the greyed Mark does nothing
            Assert.Same(options, h.Menus.Top);

            // Markers: a ball on the character; the movement input moves it, the menu directions do not.
            h.Choose(options, StockUiMapMarkers.PlaceButton);
            Assert.Same(list, h.Menus.Top);
            var placing = map.MarkerPlacing!;
            Assert.Equal(2, placing.Slot);
            Assert.Equal((100f, 200f), (placing.U, placing.V));
            h.Menus.MoveMapView(1f, -0.5f, 0, 0); // one second right, half a second up
            Assert.Equal(100f + StockUiMapMarkers.PlaceSpeed, placing.U);
            Assert.Equal(200f - StockUiMapMarkers.PlaceSpeed / 2, placing.V);
            h.Press(GordianKey.Down);
            Assert.Same(placing, map.MarkerPlacing);
            Assert.Equal(3, list.SelectedButtonId); // the list's cursor stays too

            // Confirm places it and the slot's name is typed at once.
            h.Press(GordianKey.Enter);
            Assert.Null(map.MarkerPlacing);
            var marker = list.MarkerAt(2);
            Assert.True(marker.Placed);
            Assert.Equal(map.MapNumber, marker.Map);
            Assert.Equal(2, list.MarkerNameEdit!.Slot);
            h.Menus.MacroField.InsertText("Camp");
            h.Menus.MacroField.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.Null(list.MarkerNameEdit);
            Assert.Equal("Camp", list.MarkerAt(2).Name);

            // A placed slot: Check and Delete, the cursor where it was left.
            options = h.Options(list, 3);
            Assert.False(options.IsGreyed(StockUiMapMarkers.CheckButton));
            Assert.Equal(StockUiMapMarkers.DeleteLabelImage, options.LabelImages[StockUiMapMarkers.PlaceButton].ImageIndex);
            Assert.Equal(StockUiMapMarkers.PlaceButton, options.SelectedButtonId);
            h.Choose(options, StockUiMapMarkers.CheckButton);
            Assert.Same(list, h.Menus.Top);
            Assert.Equal((marker.U, marker.V), map.MapFocus);

            // Delete takes it off the map and keeps its name.
            options = h.Options(list, 3);
            h.Choose(options, StockUiMapMarkers.PlaceButton);
            Assert.False(list.MarkerAt(2).Placed);
            Assert.Equal("Camp", list.MarkerAt(2).Name);

            // Change Name on an empty slot names it; Escape leaves the name as it was.
            options = h.Options(list, 3);
            h.Choose(options, StockUiMapMarkers.ChangeNameButton);
            h.Menus.MacroField.InsertText("x");
            h.Menus.MacroField.HandleKey(GordianKey.Escape, InputModifiers.None);
            Assert.Equal("Camp", list.MarkerAt(2).Name);

            // Another zone has its own markers.
            h.Zone = 100;
            Assert.False(h.OpenList().MarkerAt(2).Placed);
            Assert.Equal(string.Empty, h.Menus.MarkerList!.MarkerAt(2).Name);
        }

        [Fact]
        public void Markers_CancelWhilePlacing_PlacesNothing()
        {
            var h = new Harness();
            var list = h.OpenList();
            h.Choose(h.Options(list, 1), StockUiMapMarkers.PlaceButton);
            Assert.NotNull(h.Menus.MapWindow!.MarkerPlacing);
            h.Press(GordianKey.Escape);
            Assert.Null(h.Menus.MapWindow!.MarkerPlacing);
            Assert.False(list.MarkerAt(0).Placed);
            Assert.Same(list, h.Menus.Top);
            Assert.False(h.Menus.MacroField.IsOpen);
        }

        [Fact]
        public void Markers_MenusClosingWhilePlacingOrNaming_DropTheMarkerAndTheField()
        {
            var h = new Harness();
            var list = h.OpenList();
            h.Choose(h.Options(list, 1), StockUiMapMarkers.PlaceButton);
            Assert.NotNull(h.Menus.MapWindow!.MarkerPlacing);
            h.Menus.CloseAll();
            h.Press(GordianKey.Enter);
            Assert.False(h.Menus.MapMarkers.Get(230, 0).Placed);

            // A name being typed goes with its list, so the keyboard is not left with a field nobody sees.
            list = h.OpenList();
            h.Choose(h.Options(list, 2), StockUiMapMarkers.ChangeNameButton);
            Assert.True(h.Menus.MacroField.IsOpen);
            h.Menus.CloseAll();
            h.Press(GordianKey.A);
            Assert.False(h.Menus.MacroField.IsOpen);
            Assert.Null(h.Menus.MarkerNameEdit);
        }

        /// <summary>Check on a marker of another of the zone's maps shows that map first (Castle Zvahl Keep's floors 1-4).</summary>
        [Fact]
        public void Markers_CheckOnAnotherFloor_ShowsTheMarkersMap()
        {
            var h = new Harness { Zone = 162 };
            h.Menus.MapMarkers.Set(162, 0, new StockUiMapMarker("Stairs", true, 4, 120, 340));
            var list = h.OpenList();
            var map = h.Menus.MapWindow!;
            Assert.Equal(1, map.MapNumber);
            h.Choose(h.Options(list, 1), StockUiMapMarkers.CheckButton);
            Assert.Equal(4, map.MapNumber);
            Assert.Equal((120f, 340f), map.MapFocus);
        }

        /// <summary>While a marker is placed the movement input moves the ball, not the map, and the ball stays on the map image.</summary>
        [Fact]
        public void Markers_PlacingMovesTheBallNotTheMap_AndKeepsItOnTheMap()
        {
            var h = new Harness();
            var list = h.OpenList();
            var map = h.Menus.MapWindow!;
            h.Choose(h.Options(list, 1), StockUiMapMarkers.PlaceButton);
            var centre = (map.MapCenterX, map.MapCenterY);
            h.Menus.MoveMapView(1, 1, 0, 0);
            Assert.Equal(centre, (map.MapCenterX, map.MapCenterY));
            h.Menus.MoveMapView(-100, 100, 0, 0);
            Assert.Equal((0f, StockUiMap.MapImageSize), (map.MarkerPlacing!.U, map.MarkerPlacing.V));
        }
    }
}

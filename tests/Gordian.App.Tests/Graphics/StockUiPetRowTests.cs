// tests/Gordian.App.Tests/Graphics/StockUiPetRowTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The pet row sits beside the party window's bottom row (#904) and clears the log (#867): retail lifts it above a log
    /// window that covers its place and moves it with the window's top edge.
    /// </summary>
    public class StockUiPetRowTests
    {
        private static readonly IReadOnlyList<(float X, float Y, float Width, float Height)> NoLog =
            Array.Empty<(float X, float Y, float Width, float Height)>();

        [Theory]
        [InlineData(1)]
        [InlineData(3)]
        [InlineData(6)]
        public void SitsBesideTheWindowsBottomRow(int rows)
        {
            // Retail beside the bottom row solo, with two Trusts and with five (#904, 2026-12-08), whoever's row it is.
            var menu = new UiMenuDefinition
            {
                Buttons = Enumerable.Range(0, 6).Select(i => new UiMenuButton { X = 6, Y = (short)(10 + 20 * i) }).ToList(),
            };
            var place = StockUiPartyWindow.PetRowPlace(menu, new StockUiPlacement(1790, 900, 2, false), rows);
            Assert.Equal((1790 + (6 + StockUiPartyWindow.PetRowOffsetX) * 2, 900 + (10 + 20 * (rows - 1) + StockUiPartyWindow.PetRowOffsetY) * 2), place);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(7)]
        public void HasNoPlaceForARowTheWindowLacks(int rows)
        {
            var menu = new UiMenuDefinition { Buttons = Enumerable.Range(0, 6).Select(_ => new UiMenuButton()).ToList() };
            Assert.Null(StockUiPartyWindow.PetRowPlace(menu, new StockUiPlacement(0, 0, 1, false), rows));
        }

        [Fact]
        public void StaysBesideThePartyRowWithTheLogClosed()
        {
            Assert.Equal(1036, StockUiPartyWindow.PetRowTop(1684, 1036, 1, NoLog, fullLogOpen: false));
        }

        [Theory]
        [InlineData(900f)]
        [InlineData(980f)]
        [InlineData(1044f)]
        public void SitsAboveTheTopOfALogThatCoversIt(float logTop)
        {
            var log = new[] { (16f, logTop, 1772f, 1064f - logTop) };

            Assert.Equal(logTop - StockUiPartyWindow.PetRowAboveLog, StockUiPartyWindow.PetRowTop(1684, 1036, 1, log, fullLogOpen: false));
        }

        [Fact]
        public void ScalesTheGapWithTheUi()
        {
            var log = new[] { (32f, 1800f, 3544f, 328f) };

            Assert.Equal(1800 - StockUiPartyWindow.PetRowAboveLog * 2, StockUiPartyWindow.PetRowTop(3368, 2072, 2, log, fullLogOpen: false));
        }

        [Fact]
        public void StaysPutWhenTheLogIsBelowItsGap()
        {
            // A log window whose top is further below the row than the gap leaves it where it is.
            var log = new[] { (16f, 1036f + StockUiPartyWindow.PetRowAboveLog + 1, 1772f, 4f) };

            Assert.Equal(1036, StockUiPartyWindow.PetRowTop(1684, 1036, 1, log, fullLogOpen: false));
        }

        [Fact]
        public void IgnoresALogMovedAwayFromIt()
        {
            var leftOfRow = new[] { (16f, 900f, 600f, 164f) };
            var aboveRow = new[] { (16f, 200f, 1772f, 164f) };

            Assert.Equal(1036, StockUiPartyWindow.PetRowTop(1684, 1036, 1, leftOfRow, fullLogOpen: false));
            Assert.Equal(1036, StockUiPartyWindow.PetRowTop(1684, 1036, 1, aboveRow, fullLogOpen: false));
        }

        [Fact]
        public void IsHiddenWhileTheFullScreenLogIsOpen()
        {
            // Retail draws no pet row over or under the full-screen log (2026-12-07), wherever the log windows were.
            Assert.Null(StockUiPartyWindow.PetRowTop(1684, 1036, 1, NoLog, fullLogOpen: true));
            Assert.Null(StockUiPartyWindow.PetRowTop(1684, 1036, 1, new[] { (16f, 900f, 1772f, 164f) }, fullLogOpen: true));
        }

        [Fact]
        public void ClearsWindowTwoStackedAboveWindowOne()
        {
            // Window 1, then Window 2 above it with retail's 2-px gap: the row lifted above Window 1 would land on Window 2.
            var log = new[] { (16f, 980f, 1772f, 84f), (16f, 908f, 1772f, 70f) };

            Assert.Equal(908 - StockUiPartyWindow.PetRowAboveLog, StockUiPartyWindow.PetRowTop(1684, 1036, 1, log, fullLogOpen: false));
        }

        [Fact]
        public void ClearsWindowTwoBesideWindowOneWhenItCoversTheRow()
        {
            // Horizontal split: Window 2 is the right half, over the row; Window 1 (the left half) is not.
            var log = new[] { (16f, 1000f, 885f, 64f), (903f, 940f, 885f, 124f) };

            Assert.Equal(940 - StockUiPartyWindow.PetRowAboveLog, StockUiPartyWindow.PetRowTop(1684, 1036, 1, log, fullLogOpen: false));
        }
    }
}

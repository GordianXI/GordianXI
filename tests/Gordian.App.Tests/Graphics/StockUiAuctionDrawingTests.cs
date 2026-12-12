// tests/Gordian.App.Tests/Graphics/StockUiAuctionDrawingTests.cs
using System;
using Gordian.App.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The Auction House drawing against retail's 1:1 captures (#948; local LSB, 2026-12-08 and 2026-12-10, Bastok Markets): the
    /// Price Set field's separators and cursor, the history's cut names, the help bar's
    /// title room and the item info window's job list. These run without a GPU; the retail-data ones need the install.
    /// </summary>
    public class StockUiAuctionDrawingTests
    {
        private static UiMenuDefinition Menu(string name) => new()
        {
            Name = name,
            Frame = new UiMenuFrame { X = 16, Y = 48, Width = 366, Height = 190, Anchor = UiAnchor.TopLeft },
            Buttons = new[] { new UiMenuButton { ButtonId = 1, X = 0, Y = 5, Width = 356, Height = 16, NavUp = 1, NavDown = 1, NavLeft = 1, NavRight = 1 } },
        };

        [Theory]
        [InlineData("1080", 1, "1,080", 3)]      // retail's "1,080" with the cursor on the 8
        [InlineData("2000", 3, "2,000", 0)]      // "2,000" with the cursor on the 2
        [InlineData("0000", 3, "0,000", 0)]      // a cleared price padded to the cursor's digit
        [InlineData("0", 0, "0", 0)]
        [InlineData("999", 2, "999", 0)]
        [InlineData("1234567", 3, "1,234,567", 4)]
        [InlineData("1234567", 6, "1,234,567", 0)]
        [InlineData("1234567", 0, "1,234,567", 8)]
        [InlineData("1234567", 9, "1,234,567", 0)] // past the top digit: the top digit
        [InlineData("999999999", 0, "999,999,999", 10)]
        [InlineData("999999999", 2, "999,999,999", 8)]
        [InlineData("999999999", 3, "999,999,999", 6)]
        [InlineData("999999999", 5, "999,999,999", 4)]
        [InlineData("999999999", 6, "999,999,999", 2)]
        [InlineData("999999999", 8, "999,999,999", 0)]
        public void PriceField_SeparatesThousands_AndTheCursorStaysOnItsDigit(string digits, int cursorDigit, string text, int cursor)
        {
            var field = StockUiAuctionWindow.PriceFieldText(digits, cursorDigit);
            Assert.Equal((text, cursor), field);
            Assert.NotEqual(',', field.Text[field.Cursor]);
        }

        [Theory]
        [InlineData("Mogbroker", "Mogbrok...")]
        [InlineData("Astrolabe", "Astrola...")]
        [InlineData("Bevel", "Bevel")]
        [InlineData("Gordian", "Gordian")]
        public void HistoryNames_LongerThanSevenCharacters_AreCutWithDots(string name, string shown) =>
            Assert.Equal(shown, StockUiAuctionWindow.HistoryName(name));

        /// <summary>
        /// A sale's Price History header row (retail's "Crystals :   Fire Crystal   12   [83]", 2026-12-10, #948): the name and a
        /// stack's size, no category or listings; the first sale one row down. A bid's history has no header.
        /// </summary>
        [Fact]
        public void SaleHistory_HasAHeaderRow_AndItsSalesStartARowDown()
        {
            var stack = new StockUiAuctionRow(4096, "Fire Crystal", true, 12, 83);
            Assert.Equal(("Fire Crystal", (string?)"12"), StockUiAuctionWindow.SaleHeader(stack));
            var single = new StockUiAuctionRow(16535, "Bronze Sword", false, 1, 0);
            Assert.Equal(("Bronze Sword", (string?)null), StockUiAuctionWindow.SaleHeader(single));

            var list = new StockUiOpenMenu(Menu(StockUiAuction.ListMenu), null, Array.Empty<string>(), null) { AuctionView = StockUiAuctionView.List };
            var bidHistory = new StockUiOpenMenu(Menu(StockUiAuction.HistoryMenu), list, Array.Empty<string>(), null) { AuctionView = StockUiAuctionView.History };
            var saleHistory = new StockUiOpenMenu(Menu(StockUiAuction.HistoryMenu), null, Array.Empty<string>(), null)
            {
                AuctionView = StockUiAuctionView.History,
                AuctionForSale = true,
                AuctionItem = stack,
            };
            Assert.Equal(0, StockUiAuctionWindow.HistoryFirstSaleRow(bidHistory));
            Assert.Equal(1, StockUiAuctionWindow.HistoryFirstSaleRow(saleHistory));
        }

        /// <summary>Retail keeps the sell list drawn under a sale's fee and "Place ... ?" questions (2026-12-10).</summary>
        [Fact]
        public void SellList_StaysDrawnUnderASalesQuestion()
        {
            var sellList = new StockUiOpenMenu(Menu(StockUiItems.ListMenu), null, Array.Empty<string>(), null) { ItemListKind = StockUiItemListKind.AuctionSell };
            var question = Question(sellList);
            Assert.True(question.OverlapsAuthored(sellList));
            sellList.AuctionSaleConfirm = true;
            Assert.False(question.OverlapsAuthored(sellList));
        }

        private static StockUiOpenMenu Question(StockUiOpenMenu? parent) =>
            new(Menu(StockUiMenuEntries.MessageYesNoMenu), parent, Array.Empty<string>(), "Make a bid of 1,080 gil\nfor the fire crystals?");

        /// <summary>The help bar's title box (112 px): "Price History" fits as retail's does; "Communication" still scrolls (#490).</summary>
        [Fact]
        public void HelpBarTitle_PriceHistoryFits_CommunicationScrolls()
        {
            var (font, logFont) = Fonts();
            float room = StockUiHelpBar.TitleRoom(112);
            Assert.True(StockUiTextBoxes.MeasureLine(font, logFont, StockUiAuction.HistoryTitle) <= room);
            Assert.True(StockUiTextBoxes.MeasureLine(font, logFont, "Communication") > room);
        }

        /// <summary>
        /// The item info window's job list in the log font (#948): retail breaks the Bronze Sword after "RNG/" and the
        /// Misericorde after "DRK/" and "SCH/" (image-11).
        /// </summary>
        [Fact]
        public void ItemInfo_JobListsBreakAsRetails()
        {
            var (font, logFont) = Fonts();
            var resources = Resources();
            var measure = StockUiTextBoxes.Measure(font, logFont);
            Assert.True(resources.TryGetItem(16535, out var bronzeSword));
            Assert.Equal("Lv.1 WAR/RDM/THF/PLD/DRK/BRD/RNG/", StockUiItemDescription.LevelLines(bronzeSword!, measure)[0]);
            // The Misericorde's fifteen jobs at level 71, as round 1's image-11 shows them.
            uint jobs = 0;
            foreach (int job in new[] { 1, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 20, 21 }) jobs |= 1u << job;
            var misericorde = new ItemRecord { ItemId = 16753, Name = "Misericorde", Level = 71, JobsMask = jobs, RacesMask = 0x1FE, ItemType = 4 };
            Assert.Equal(new[] { "Lv.71 WAR/BLM/RDM/THF/PLD/DRK/", "BST/BRD/RNG/SAM/NIN/DRG/SMN/SCH/", "GEO" },
                StockUiItemDescription.LevelLines(misericorde, measure));
        }

        private static ResourceManager? s_resources;

        private static ResourceManager Resources()
        {
            RetailData.SkipIfMissing();
            if (s_resources == null)
            {
                var rm = new ResourceManager(RetailData.GameDirectory!);
                rm.InitializeFileTable();
                s_resources = rm;
            }
            return s_resources;
        }

        private static (UiFont Font, StockUiLogFont LogFont) Fonts()
        {
            var library = UiResourceLibrary.Load(Resources());
            Assert.NotNull(library);
            return (UiFont.FromLibrary(library!)!, StockUiLogFont.FromLibrary(library!)!);
        }
    }
}

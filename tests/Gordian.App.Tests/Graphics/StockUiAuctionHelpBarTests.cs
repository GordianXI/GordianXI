// tests/Gordian.App.Tests/Graphics/StockUiAuctionHelpBarTests.cs
using System;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>The Auction House help bar's title and line (#90): a category menu's own title (#948) and "Placing bid . . ." (#947).</summary>
    public class StockUiAuctionHelpBarTests
    {
        private static UiMenuDefinition Menu(string name, int title) => new()
        {
            Name = name,
            Frame = new UiMenuFrame { X = 384, Y = 48, Width = 112, Height = 26, Anchor = UiAnchor.TopRight, TitleTextId = title },
            Buttons = new[] { new UiMenuButton { ButtonId = 1, X = 16, Y = 6, Width = 88, Height = 16, NavUp = 1, NavDown = 1, NavLeft = 1, NavRight = 1, HelpTextId = 575 } },
        };

        private static string? Titles(int id) => id switch { 18 => "Auction", 125 => "Weapons", _ => null };

        private static string? Help(int id) => id switch { 575 => "Daggers, knives, etc.", 3 => "Select an item.", _ => null };

        [Fact]
        public void CategoryMenu_ShowsItsFramesTitle()
        {
            // Retail on local LSB, 2026-12-08: "Weapons" over aucweapo, where GordianXI read "Auction".
            var weapons = new StockUiOpenMenu(Menu("aucweapo", 125), null, Array.Empty<string>(), null) { SelectedButtonId = 1 };
            Assert.Equal(("Weapons", "Daggers, knives, etc."), StockUiAuctionWindow.HelpBar(weapons, Help, Titles));
            Assert.Equal(("Auction", "Daggers, knives, etc."), StockUiAuctionWindow.HelpBar(weapons, Help));
        }

        [Fact]
        public void ABidInFlight_ReadsPlacingBid()
        {
            var list = new StockUiOpenMenu(Menu(StockUiAuction.ListMenu, 121), null, Array.Empty<string>(), null)
            {
                AuctionView = StockUiAuctionView.List,
                AuctionTitle = "Crystals",
            };
            list.AuctionHelpId = StockUiAuction.HelpSelectItem;
            Assert.Equal(("Crystals", "Select an item."), StockUiAuctionWindow.HelpBar(list, Help, Titles));
            list.AuctionBidPending = true;
            Assert.Equal(("Crystals", "Placing bid . . ."), StockUiAuctionWindow.HelpBar(list, Help, Titles));
        }
    }
}

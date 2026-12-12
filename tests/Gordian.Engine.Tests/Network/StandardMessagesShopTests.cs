// tests/Gordian.Engine.Tests/Network/StandardMessagesShopTests.cs
using System;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Network
{
    public class StandardMessagesShopTests
    {
        [Fact]
        public void SellMessage_NamesTheItemAndCount()
        {
            // LandSandBoat's 0x009 after a vendor sale (0x085): MsgStd::Sell with "Para0 <item> Para1 <count>";
            // retail prints "You sell 12 Ronfaure chestnuts to the shop." (capture, 2026-09-28).
            var previous = StandardMessages.ItemLookup;
            try
            {
                StandardMessages.ItemLookup = id => id == 639
                    ? new Gordian.Core.Resources.Models.ItemRecord { ItemId = 639, Name = "Chestnut", LogName = "Ronfaure chestnut", LogPlural = "Ronfaure chestnuts" }
                    : null;
                var one = new SystemMessage(0, 0, StandardMessages.ShopSellMessage, 0, "Para0 639 Para1 1", DateTime.UtcNow);
                Assert.Equal("You sell a Ronfaure chestnut to the shop.", StandardMessages.FormatMessage(one));
                var many = new SystemMessage(0, 0, StandardMessages.ShopSellToShopMessage, 0, "Para0 639 Para1 12", DateTime.UtcNow);
                Assert.Equal("You sell 12 Ronfaure chestnuts to the shop.", StandardMessages.FormatMessage(many));
                var unknown = new SystemMessage(0, 0, StandardMessages.ShopSellMessage, 0, "Para0 65535 Para1 1", DateTime.UtcNow);
                Assert.Equal("You sell a Gil to the shop.", StandardMessages.FormatMessage(unknown)); // no record: the item DAT name

                // The log line names the item in the item colour (#1016); other messages are not sales.
                Assert.True(StandardMessages.TryFormatShopSale(many, out var line));
                Assert.Equal(("Ronfaure chestnuts", ChatLogRunCategory.Item), (line.Text.Substring(line.Runs[0].Start, line.Runs[0].Length), line.Runs[0].Category));
                Assert.False(StandardMessages.TryFormatShopSale(new SystemMessage(0, 0, 117, 0, string.Empty, DateTime.UtcNow), out _));
            }
            finally
            {
                StandardMessages.ItemLookup = previous;
            }
        }

        [Fact]
        public void TryGetNumbers_ReadsTwoParameters()
        {
            Assert.True(StandardMessages.TryGetNumbers("Para0 639 Para1 12", out uint a, out uint b));
            Assert.Equal((639u, 12u), (a, b));
            Assert.False(StandardMessages.TryGetNumbers("Para0 639", out _, out _));
            Assert.False(StandardMessages.TryGetNumbers(string.Empty, out _, out _));
        }
    }
}

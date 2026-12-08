// tests/Gordian.Engine.Tests/Ui/StockUiItemRacesTests.cs
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The races part of the item info window's slot line (#893), against what the retail client wrote for the same items
    /// on local LSB (Ashita, 2026-12-07): every race mask that equipment carries.
    /// </summary>
    public class StockUiItemRacesTests
    {
        [Theory]
        [InlineData(0x1FE, "All Races")]
        [InlineData(0x12A, "All ♂")]   // Otoko yukata (14532)
        [InlineData(0x0D4, "All ♀")]   // Onago yukata (14533)
        [InlineData(0x002, "H♂")]      // Marine gilet (10256)
        [InlineData(0x004, "H♀")]      // Marine top (10257)
        [InlineData(0x006, "H")]       // Wave gages (11898)
        [InlineData(0x008, "E♂")]      // Woodsy gilet (10258)
        [InlineData(0x010, "E♀")]      // Woodsy top (10259)
        [InlineData(0x018, "E")]       // Weald gages (11899)
        [InlineData(0x020, "T♂")]      // Creek maillot (10260)
        [InlineData(0x040, "T♀")]      // Creek top (10261)
        [InlineData(0x060, "T")]       // Tarutaru kaftan (12635)
        [InlineData(0x080, "M")]       // River top (10262)
        [InlineData(0x100, "G")]       // Galkan surcoat (12637)
        public void Races_AreRetailsShorthand(int mask, string expected)
        {
            Assert.Equal(expected, StockUiItemDescription.Races((ushort)mask));
        }

        [Fact]
        public void Races_IgnoreTheBitsOutsideTheRaces()
        {
            // Bit 0 and the bits above Galka are no race: a mask with them still reads as its races.
            Assert.Equal("All Races", StockUiItemDescription.Races(0xFFFF));
            Assert.Equal("All ♂", StockUiItemDescription.Races(0x12A | 0x001));
            Assert.Equal("H♀", StockUiItemDescription.Races(0x004 | 0x200));
        }

        /// <summary>PROVISIONAL: no equipment fits several races short of a whole sex, so the joining space is our choice.</summary>
        [Fact]
        public void Races_SeveralRacesShortOfASex_AreJoinedByASpace()
        {
            Assert.Equal("H♂ E", StockUiItemDescription.Races(0x002 | 0x018));
            Assert.Equal("H E♂ T♂ G", StockUiItemDescription.Races(0x12A | 0x004));
        }

        [Fact]
        public void SlotLine_PutsTheShorthandAfterTheSlot()
        {
            var yukata = new ItemRecord { ItemId = 14532, Name = "Otoko Yukata", EquipSlotsMask = 1 << (int)EquipSlotId.Body, RacesMask = 0x12A };
            Assert.Equal("[Body]All ♂", StockUiItemDescription.SlotLine(yukata));
            var gilet = new ItemRecord { ItemId = 10256, Name = "Marine Gilet", EquipSlotsMask = 1 << (int)EquipSlotId.Body, RacesMask = 0x002 };
            Assert.Equal("[Body]H♂", StockUiItemDescription.SlotLine(gilet));
        }
    }
}

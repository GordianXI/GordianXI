// tests/Gordian.Engine.Tests/Ui/StockUiItemMarksTests.cs
using System.Linq;
using Gordian.Core.Resources.Models;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The item info window's Alt / Aug / Rare / Ex / Tmp marks (#657), against the retail client on local LSB (2026-12-03):
    /// each item's DAT flags, the marks retail drew for it, and where it drew them.
    /// </summary>
    public class StockUiItemMarksTests
    {
        private const StockUiItemMarks Alt = StockUiItemMarks.Alt, Aug = StockUiItemMarks.Augmented, Rare = StockUiItemMarks.Rare,
            Ex = StockUiItemMarks.Exclusive, Tmp = StockUiItemMarks.Temporary, None = StockUiItemMarks.None;

        private static ItemRecord Armor(uint flags) => new() { ItemId = 1, Name = "Armor", Flags = flags, EquipSlotsMask = 1 << (int)EquipSlotId.Head };

        private static ItemRecord General(uint flags) => new() { ItemId = 2, Name = "General", Flags = flags };

        [Theory]
        [InlineData(0x7850u, Alt | Ex)]          // Hume M Boots, Fighter's Torque
        [InlineData(0x1804u, None)]              // Onion Dagger
        [InlineData(0xF850u, Alt | Rare | Ex)]   // Bastokan Ring, Animator, Matre Bell
        [InlineData(0xFC58u, Alt | Rare | Ex)]   // Moogle Suit
        [InlineData(0xF844u, Rare | Ex)]         // Duelist's +1
        [InlineData(0xF840u, Rare | Ex)]         // Excalibur, Mandau
        [InlineData(0x8804u, Rare)]              // Rebel Earring
        public void Equipment_MarksFollowTheFlags(uint flags, StockUiItemMarks expected)
        {
            Assert.Equal(expected, StockUiItemDescription.Marks(Armor(flags)));
        }

        [Theory]
        [InlineData(0x76C8u, Ex)]                // Scroll of Dia (4606)
        [InlineData(0x868Cu, Rare)]              // Corsair Die
        [InlineData(0x9004u, Rare)]              // Adventurer Coupon
        [InlineData(0xF040u, Rare | Ex)]         // Timepiece
        public void OtherItems_MarksFollowTheFlags(uint flags, StockUiItemMarks expected)
        {
            Assert.Equal(expected, StockUiItemDescription.Marks(General(flags)));
        }

        [Fact]
        public void TemporaryItem_AddsTmp()
        {
            // Barbarian's Drink (0xF640) in the Temporary Items bag: Rare, Ex, Tmp.
            Assert.Equal(Rare | Ex | Tmp, StockUiItemDescription.Marks(General(0xF640), temporary: true));
        }

        [Theory]
        [InlineData((byte)2)]
        [InlineData((byte)3)]
        public void AugmentedEquipment_AddsAugAndEx(byte kind)
        {
            // Bronze Knife (0x0824) with one augment (extra data 02 03 01 18 ...): Aug, Ex. Giant's Earring (0x8804): Aug, Rare, Ex.
            Assert.Equal(Aug | Ex, StockUiItemDescription.Marks(Armor(0x0824), kind));
            Assert.Equal(Aug | Rare | Ex, StockUiItemDescription.Marks(Armor(0x8804), kind));
        }

        [Fact]
        public void AnotherPlayersAugmentedItem_ShowsAugWithoutTheAddedEx()
        {
            // Retail checking a player who wears an augmented Giant's Earring (0x8804): Aug, Rare.
            Assert.Equal(Aug | Rare, StockUiItemDescription.Marks(Armor(0x8804), 2, own: false));
            Assert.Equal(Aug | Rare | Ex, StockUiItemDescription.Marks(Armor(0xC804), 2, own: false)); // a flag-Ex item keeps it
        }

        [Fact]
        public void AugmentKind_MarksOnlyEquipment()
        {
            Assert.Equal(None, StockUiItemDescription.Marks(General(0x0000), augmentKind: 2));
            Assert.Equal(None, StockUiItemDescription.Marks(Armor(0x0000), augmentKind: 1));
            Assert.True(StockUiItems.IsAugmentKind(ItemExtDataBuilder.OneAugment()[0]));
            Assert.False(StockUiItems.IsAugmentKind(0));
            // A serial number (kind 2, sub-kind 0x10) is no augment: retail's Lu Shang's fishing rod +1 shows Rare, Ex (#800).
            Assert.Equal(2, StockUiItems.AugmentKindOf(ItemExtDataBuilder.OneAugment()));
            Assert.Equal(0, StockUiItems.AugmentKindOf(new byte[] { 2, 0x10, 0, 0, 5, 0, 0xF4, 0x01 }));
            Assert.Equal(3, StockUiItems.AugmentKindOf(new byte[] { 3, 0x83 }));
        }

        /// <summary>Every mark's left edge in the window, as the 1:1 retail captures place them (template-matched to the pixel).</summary>
        [Theory]
        [InlineData(Alt | Ex, new[] { 298f, 314f })]
        [InlineData(Ex, new[] { 314f })]
        [InlineData(Rare, new[] { 314f })]
        [InlineData(Rare | Ex, new[] { 314f, 330f })]
        [InlineData(Alt | Rare | Ex, new[] { 298f, 314f, 330f })]
        [InlineData(Rare | Ex | Tmp, new[] { 314f, 330f, 346f })]
        [InlineData(Aug | Ex, new[] { 314f, 330f })]
        [InlineData(Aug | Rare | Ex, new[] { 314f, 330f, 346f })]
        public void MarkX_MatchesRetail(StockUiItemMarks marks, float[] expected)
        {
            var order = new[] { Alt, Aug, Rare, Ex, Tmp };
            var xs = order.Where(m => (marks & m) != 0).Select(m => StockUiItemDescription.MarkX(marks, m));
            Assert.Equal(expected, xs);
        }
    }
}

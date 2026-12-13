// tests/Gordian.Engine.Tests/Ui/StockUiItemInfoRetailTests.cs
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The item info window's slot line, level line, page length and footer colour against the retail client on local LSB
    /// (Ashita, 2026-12-07 and 2026-12-10; #823, #892).
    /// </summary>
    public class StockUiItemInfoRetailTests
    {
        private static ItemRecord Weapon(int slot, byte skill, ushort shield = 0) => new()
        {
            ItemId = 1, Name = "Test", Level = 1, JobsMask = 0x7FFFFE, RacesMask = 0x1FE, EquipSlotsMask = (ushort)(1 << slot),
            ItemType = StockUiItems.ItemTypeWeapon, Skill = skill, ShieldSize = (byte)shield,
        };

        [Theory]
        [InlineData((int)EquipSlotId.Ranged, 48, "(Fishing Tackle)All Races")]   // Mithran fishing rod (17380)
        [InlineData((int)EquipSlotId.Ammo, 48, "(Fishing Tackle)All Races")]    // Little worm (17396)
        [InlineData((int)EquipSlotId.Ranged, 41, "(String Instr.)All Races")]    // Maple harp (17353)
        [InlineData((int)EquipSlotId.Ranged, 42, "(Wind Instr.)All Races")]      // Flute (17345)
        [InlineData((int)EquipSlotId.Ammo, 27, "(Throwing)All Races")]          // Shuriken (17301)
        [InlineData((int)EquipSlotId.Ammo, 25, "(Archery)All Races")]           // Bone arrow (17319)
        [InlineData((int)EquipSlotId.Sub, 0, "All Races")]                      // Pole grip (19025)
        [InlineData((int)EquipSlotId.Ammo, 0, "All Races")]                     // Fire bomblet (18707), Happy egg (18166)
        public void SlotLine_IsRetails(int slot, int skill, string expected)
        {
            Assert.Equal(expected, StockUiItemDescription.SlotLine(Weapon(slot, (byte)skill)));
        }

        [Fact]
        public void SlotLine_OfAShield_NamesNoSlot()
        {
            // Joiner's aspis (26423), Brewer's escutcheon (26457): "All Races".
            Assert.Equal("All Races", StockUiItemDescription.SlotLine(Weapon((int)EquipSlotId.Sub, 0, shield: 2)));
        }

        [Fact]
        public void LevelLine_IsLeftOffFishingTackleOnly()
        {
            Assert.Empty(StockUiItemDescription.LevelLines(Weapon((int)EquipSlotId.Ranged, 48)));
            Assert.Empty(StockUiItemDescription.LevelLines(Weapon((int)EquipSlotId.Ammo, 48)));
            Assert.Equal(new[] { "Lv.1 All Jobs" }, StockUiItemDescription.LevelLines(Weapon((int)EquipSlotId.Ammo, 0)));
            Assert.Equal(new[] { "Lv.1 All Jobs" }, StockUiItemDescription.LevelLines(Weapon((int)EquipSlotId.Main, 11)));
        }

        [Fact]
        public void Equipment_WithNoDescription_KeepsABlankLineForIt()
        {
            // Maple harp (17353): "Maple harp" / "(String Instr.)All Races" / "" / "Lv.1 BRD".
            var harp = Weapon((int)EquipSlotId.Ranged, 41);
            harp.LogName = "maple harp";
            harp.JobsMask = 1u << 10;
            Assert.Equal(new[] { "Maple harp", "(String Instr.)All Races", "", "Lv.1 BRD" }, StockUiItemDescription.Pages(harp)[0].Lines);
        }

        [Fact]
        public void FirstPage_WithAWrappedJobList_StaysWithinTheTallestWindow()
        {
            // Eight description lines and a job list on two lines: the first page gives the second job line a description line.
            var record = Weapon((int)EquipSlotId.Main, 2);
            record.JobsMask = 0x7FFFFE & ~(1u << 3);
            record.Description = string.Join('\n', Enumerable.Range(1, 9).Select(i => $"Line {i}"));
            float perChar = StockUiItemDescription.TextWidth / 60f;
            var pages = StockUiItemDescription.Pages(record, t => t.Length * perChar);
            Assert.Equal(2, StockUiItemDescription.LevelLines(record, t => t.Length * perChar).Count);
            Assert.True(pages[0].LineCount <= StockUiItemDescription.MaxLines, $"{pages[0].LineCount} lines");
            Assert.Equal(new[] { "Line 1", "Line 7" }, new[] { pages[0].Lines[2], pages[0].Lines[8] });
            Assert.Equal("Line 8", pages[1].Lines[2]);
        }

        [Theory]
        [InlineData(30, StockUiFooterTone.FullCharges)] // Skeleton robe 30/30: pale blue
        [InlineData(29, StockUiFooterTone.Plain)]       // 29/30: white
        [InlineData(0, StockUiFooterTone.NoCharges)]    // 0/30: salmon
        public void UseFooter_IsColouredByTheChargesLeft(int charges, StockUiFooterTone expected)
        {
            var robe = new ItemRecord { ItemId = 1, Name = "Skeleton Robe", MaxCharges = 30 };
            Assert.Equal(expected, StockUiItems.UseFooterTone(robe, charges));
        }

        [Fact]
        public void PageFooter_IsPaleBlueForEnchantedEquipment_AndWhiteForAnItemLevel()
        {
            var pouch = new ItemRecord
            {
                ItemId = 1, Name = "Pouch", ItemType = StockUiItems.ItemTypeArmor, EquipSlotsMask = 1 << (int)EquipSlotId.Waist,
                MaxCharges = 1, ValidTargets = 1, ReuseDelay = 3600, UseDelay = 10,
            };
            Assert.True(StockUiItems.IsUsableEquipment(pouch));
            Assert.Equal(StockUiFooterTone.FullCharges, StockUiItemDescription.Pages(pouch)[0].FooterTone);
            var helm = new ItemRecord { ItemId = 2, Name = "Helm", ItemType = StockUiItems.ItemTypeArmor, EquipSlotsMask = 1 << (int)EquipSlotId.Head, ItemLevel = 119 };
            var page = StockUiItemDescription.Pages(helm)[0];
            Assert.Equal("<Item Level:119>", page.Footer);
            Assert.Equal(StockUiFooterTone.Plain, page.FooterTone);
        }

        /// <summary>
        /// #1150: a furnishing's last line is its element's icon and its Storage slots, "&lt;[earth] STG:1&gt;" on the Oak table
        /// (retail on local LSB, 2026-12-12); other items get no such line.
        /// </summary>
        [Fact]
        public void Furnishing_EndsWithItsElementAndStorage()
        {
            var table = new ItemRecord
            {
                ItemId = 24, Name = "Oak Table", LogName = "oak table", Description = "Furnishing:\nA sturdy table made of white oak.",
                ItemType = MogHouseFurniture.FurnishingItemType, Level = 3, EquipSlotsMask = 1,
            };
            var page = Assert.Single(StockUiItemDescription.Pages(table));
            Assert.Equal($"<{ElementGlyphs.IconChar(3)} STG:1>", page.Footer);
            Assert.Equal(new[] { "Oak table", "Furnishing:", "A sturdy table made of white oak." }, page.Lines);
            Assert.Equal(4, page.LineCount);

            Assert.Equal(string.Empty, StockUiItemDescription.FurnitureFooter(new ItemRecord { ItemId = 4096, Name = "Fire Crystal", ItemType = 1, Level = 3, EquipSlotsMask = 1 }));
            table.Level = 8; // no element in range
            Assert.Equal(string.Empty, StockUiItemDescription.FurnitureFooter(table));
        }

        /// <summary>
        /// The retail item DAT keeps a furnishing's element where equipment keeps its level, in element order: LandSandBoat's
        /// <c>item_furnishing</c> gives the Oak table element 4 (Earth), the Falsiam vase 5 (Lightning), the Simple bed 6
        /// (Water) and the mannequins 7 (Light), one more than the DAT, and the storage 1, 6, 1 and 28.
        /// </summary>
        [Theory]
        [InlineData(24u, 3, 1)]   // Oak table: Earth
        [InlineData(126u, 4, 6)]  // Falsiam vase: Lightning
        [InlineData(2u, 5, 1)]    // Simple bed: Water
        [InlineData(217u, 3, 1)]  // Brass flowerpot: Earth
        [InlineData(256u, 6, 28)] // Hume male mannequin: Light
        public void RetailFurnishings_ReadTheirElementAndStorage(uint itemId, int element, int storage)
        {
            string gameDirectory = RetailData.SkipIfMissing();
            var resources = new ResourceManager(gameDirectory);
            Assert.True(resources.TryGetItem(itemId, out var item));
            Assert.Equal($"<{ElementGlyphs.IconChar(element)} STG:{storage}>", StockUiItemDescription.FurnitureFooter(item!));
        }
    }
}

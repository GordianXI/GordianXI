// tests/Gordian.Engine.Tests/Ui/StockUiAugmentsTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The augment text of every augment system (#800), with the strings written as <c>ROM/220/58</c> holds them, against
    /// the lines the retail client printed on LandSandBoat (Ashita, 2026-12-04).
    /// </summary>
    public class StockUiAugmentsTests
    {
        private static readonly Dictionary<int, string> Rows = new()
        {
            [1] = "{FIR}%+d ", [2] = "{ICE}%+d ", [3] = "{WND}%+d ", [4] = "{ERT}%+d ", [5] = "{LTG}%+d ", [6] = "{WTR}%+d ", [7] = "{LIT}%+d ", [8] = "{DKN}%+d ", [9] = "HP%+d ", [10] = "MP%+d ", [11] = "STR%+d ", [12] = "DEX%+d ",
            [13] = "VIT%+d ", [14] = "AGI%+d ", [15] = "INT%+d ", [16] = "MND%+d ", [17] = "CHR%+d ", [18] = "Accuracy%+d ", [19] = "Attack%+d ", [20] = "Rng. Acc.%+d ",
            [21] = "Rng. Atk.%+d ", [22] = "Evasion%+d ", [24] = "Mag. Acc.%+d ", [26] = "Critical hit rate %+d%% ",
            [27] = "Enemy crit. hit rate %+d ", [29] = "Enmity%+d", [30] = "DMG:%+d ", [41] = "Damage taken %+d%%",
            [46] = "Delay:%+d ", [47] = "DMG:%+d%%", [55] = "Damage taken -%d%% ", [128] = "Pet: ", [133] = "\"Mag. Atk. Bns.\"%+d ",
            [135] = "Avatar:", [142] = "\"Store TP\"%+d ", [145] = "\"Counter\"%+d ", [255] = "256", [320] = "\"Blood Pact\" ability delay -%d",
            [453] = "Add.eff.:{LTG} Dmg.%+d ", [457] = "Add.eff.:Disease%+d ", [515] = "Sword enhancement spell damage %+d%%",
            [601] = "{ICE} Affinity: Magic Accuracy+%d ", [602] = "{WND} Affinity: Magic Accuracy+%d ",
            [625] = "{ICE} Affinity: Recast time -%d%% ", [626] = "{WND} Affinity: Recast time -%d%% ", [697] = "\"Final Heaven\":",
            [1035] = "Vs. dragons:", [1280] = "Exp. Point %+d%% ", [1281] = "Cap. Point %+d%% ", [1312] = "Main hand:",
            [1949] = "For craftsmanship upgrade:", [1951] = "Craft between 6:00 and 17:59", [1998] = "Synthesis success rate %+d",
            [1999] = "/", [2000] = "%+d", [2002] = "STR", [2003] = "DEX", [2044] = "Wyvern:", [2009] = "All Attr.", [2047] = "[Trial %d]", [1023] = "----------------",
        };

        private static string? Row(int row) => Rows.TryGetValue(row, out var text) ? text : null;

        private static readonly ItemRecord BronzeKnife = new()
        {
            ItemId = 16465, Name = "Bronze Knife", LogName = "bronze knife", Level = 1, JobsMask = 0x7FFFFE, Skill = 2,
            EquipSlotsMask = 1 << (int)EquipSlotId.Main, RacesMask = 0x1FE, Description = "DMG:4 Delay:195",
        };

        private static readonly ItemRecord Evolith = new() { ItemId = StockUiAugments.EvolithItemId, Name = "Evolith", LogName = "evolith", Description = "An ordinary stone." };

        private static StockUiAugmentText Describe(byte[] ext, ItemRecord? record = null, AugmentBundleTable? bundles = null) =>
            StockUiAugments.Describe(record ?? BronzeKnife, ext, StockUiItemDescription.DefaultMeasure, Row, bundles);

        private static string[] Lines(StockUiAugmentText text) => text.Lines.Select(l => l.Text).ToArray();

        private static byte[] Standard(byte sub, params (int Id, int V)[] augments)
        {
            var ext = new byte[24];
            ext[0] = 2;
            ext[1] = sub;
            for (int i = 0; i < augments.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(2 + i * 2), (ushort)(augments[i].Id | augments[i].V << 11));
            return ext;
        }

        [Fact]
        public void Standard_OneAugment_PrintsItsValue()
        {
            // !additem 16465 1 1 3: "HP+4".
            var text = Describe(ItemExtDataBuilder.OneAugment());
            Assert.Equal(new[] { "HP+4" }, Lines(text));
            Assert.True(text.Lines[0].Augment);
            Assert.Equal(string.Empty, text.Footer);
        }

        [Fact]
        public void Standard_JoinsTheBasicStats_FirstAndInOrder_TheRestOneALine()
        {
            // Slots Accuracy, Store TP, Attack, MP: "MP+2 Accuracy+2 Attack+2" / "\"Store TP\"+2".
            Assert.Equal(new[] { "MP+2 Accuracy+2 Attack+2", "\"Store TP\"+2" }, Lines(Describe(Standard(3, (23, 1), (142, 1), (25, 1), (9, 1)))));
        }

        [Fact]
        public void Standard_AddsUpAStat_AndLeavesOutOneThatComesToZero()
        {
            // HP 1 v1 + HP 1 v2 + HP+MP 17 v1 + Acc+Atk 68 v1: "HP+7 MP+2 Accuracy+2 Attack+2".
            Assert.Equal(new[] { "HP+7 MP+2 Accuracy+2 Attack+2" }, Lines(Describe(Standard(3, (1, 1), (1, 2), (17, 1), (68, 1)))));
            // Fire+ (768), Fire+ Water- (784) and Water+ (773): water adds up to 0 and is left out; resists print as icons.
            var resists = Lines(Describe(Standard(3, (768, 1), (784, 1), (773, 1))));
            Assert.Single(resists);
            Assert.Equal(ElementGlyphs.IconChar(0) + "+4", resists[0]);
        }

        [Fact]
        public void Standard_JoinedStatsWrapBetweenStats()
        {
            // Accuracy, Attack, Rng. Acc., Rng. Atk. at +2: retail breaks before "Rng. Atk.+2" (the font's measure; here
            // a measure as wide as that font puts the break at the same place).
            static float Wide(string s) => s.Length * 9.4f;
            var text = StockUiAugments.Describe(BronzeKnife, Standard(3, (23, 1), (25, 1), (27, 1), (29, 1)), Wide, Row);
            Assert.Equal(new[] { "Accuracy+2 Attack+2 Rng. Acc.+2", "Rng. Atk.+2" }, Lines(text));
        }

        [Fact]
        public void Trial_OpenShowsItsNumberPlain_CompletedShowsNone()
        {
            var open = Standard(0x43, (23, 1), (142, 1), (1, 1), (320, 1));
            BinaryPrimitives.WriteUInt16LittleEndian(open.AsSpan(10), 200);
            var text = Describe(open);
            Assert.Equal(new[] { "HP+2 Accuracy+2", "\"Store TP\"+2", "\"Blood Pact\" ability delay -2", "[Trial 200]" }, Lines(text));
            Assert.False(text.Lines[^1].Augment);

            var done = Standard(0x43, (23, 1));
            BinaryPrimitives.WriteUInt16LittleEndian(done.AsSpan(10), 100 | 0x8000);
            Assert.Equal(new[] { "Accuracy+2" }, Lines(Describe(done)));
        }

        [Fact]
        public void Standard_OnePetAugment_SharesItsHeadingsLine()
        {
            // One pet augment shares the heading's line.
            Assert.Equal(new[] { "Critical hit rate +2%", "Pet: Accuracy+2 Rng. Acc.+2" }, Lines(Describe(Standard(3, (96, 1), (41, 1)))));
        }

        [Fact]
        public void Standard_SummedStats_GoByAugmentIdWhateverTheSlot_AndAddUp()
        {
            // Retail probes (2026-12-05): slots Counter, Store TP print "Store TP" first; Store TP comes before Enmity in either slot.
            Assert.Equal(new[] { "\"Store TP\"+2", "\"Counter\"+2" }, Lines(Describe(Standard(3, (145, 1), (142, 1)))));
            Assert.Equal(new[] { "\"Store TP\"+2", "Enmity+2" }, Lines(Describe(Standard(3, (39, 1), (142, 1)))));
            Assert.Equal(new[] { "\"Store TP\"+5" }, Lines(Describe(Standard(3, (142, 1), (142, 2)))));
        }

        [Fact]
        public void Standard_LineStats_KeepTheirSlotOrder()
        {
            Assert.Equal(new[] { "Critical hit rate +2%", "Enmity+2" }, Lines(Describe(Standard(3, (41, 1), (39, 1)))));
        }

        [Fact]
        public void Standard_APetAugmentsTwoLines_KeepTheirOrderUnderTheHeading()
        {
            // 108 and 98: Evasion, Mag. Acc., "Mag. Atk. Bns.".
            Assert.Equal(new[] { "Pet:", "Evasion+2", "Mag. Acc.+2", "\"Mag. Atk. Bns.\"+2" }, Lines(Describe(Standard(3, (108, 1), (98, 1)))));
        }

        [Fact]
        public void Standard_LineStatsAreNotAddedUp()
        {
            Assert.Equal(new[] { "Enmity+2", "Enmity-2" }, Lines(Describe(Standard(3, (39, 1), (40, 1)))));
        }

        [Fact]
        public void Standard_PrintsTheOtherEffectsInSlotOrder_EachAugmentsLinesTogether()
        {
            // Retail sweep knife 240 (961-964 at 1): each affinity's two lines together, not sorted by string.
            Assert.Equal(new[]
            {
                Icon(1) + " Affinity: Magic Accuracy+1", Icon(1) + " Affinity: Recast time -4%",
                Icon(2) + " Affinity: Magic Accuracy+1", Icon(2) + " Affinity: Recast time -4%",
            }, Lines(Describe(Standard(3, (961, 1), (962, 1)))));
            // Knife 63: 255 and 256 both print the placeholder "256"; a fixed string is never added into another.
            Assert.Equal(new[] { "256", "256" }, Lines(Describe(Standard(3, (255, 1), (256, 1)))));
            // Knives 208-209: only the last additional effect shows.
            Assert.Equal(new[] { "Add.eff.:Disease+2" }, Lines(Describe(Standard(3, (836, 1), (840, 1)))));
        }

        [Fact]
        public void Standard_AnAugmentCanPutAJoinedStatOnALineOfItsOwn_OrJoinAnother()
        {
            // Knife 17 (69-72 at 1): 69's ranged stats and 70's are a line each, in slot order.
            Assert.Equal(new[] { "Rng. Acc.+2", "Rng. Atk.+2", "Mag. Acc.+2", "\"Mag. Atk. Bns.\"+2", "Damage taken -2%", "Exp. Point +2%" },
                Lines(Describe(Standard(3, (69, 1), (70, 1), (71, 1), (72, 1)))));
            // Knife 18 (73-76 at 1): 73's "Exp. Point" joins DMG; the Cap. Points add up on the next line.
            static float Wide(string s) => s.Length * 9.4f;
            var text = StockUiAugments.Describe(BronzeKnife, Standard(3, (73, 1), (74, 1), (75, 1), (76, 1)), Wide, Row);
            Assert.Equal(new[] { "DMG:+34 Exp. Point +34%", "Cap. Point +36%" }, Lines(text));
        }

        [Fact]
        public void Standard_RangedDmgAndDelay_AddUpApartAfterTheMeleeOnes()
        {
            // Knife 186 (745-748 at 1): melee DMG-34, ranged DMG+2+34+66.
            Assert.Equal(new[] { "DMG:-34 DMG:+102" }, Lines(Describe(Standard(3, (745, 1), (746, 1), (747, 1), (748, 1)))));
            // Knife 191 (765-768 at 1): ranged Delay before the resistances.
            Assert.Equal(new[] { "Delay:-198 " + Icon(0) + "+2" }, Lines(Describe(Standard(3, (765, 1), (766, 1), (767, 1), (768, 1)))));
        }

        [Fact]
        public void Standard_PetLinesSortByString_BaseStatsJoin_AndAnEmptyAugmentShowsTheHeading()
        {
            // Knife 25 (101-104 at 1): "Mag. Atk. Bns." (101) after Enmity (104).
            Assert.Equal(new[] { "Pet:", "Critical hit rate +2%", "Enemy crit. hit rate -2", "Enmity+2", "\"Mag. Atk. Bns.\"+2" },
                Lines(Describe(Standard(3, (101, 1), (102, 1), (103, 1), (104, 1)))));
            // Knife 449 (1797-1800 at 1): the pet's base stats on one line, in the joined order.
            Assert.Equal(new[] { "Pet: STR-2 DEX-2 MND+2 CHR+2" }, Lines(Describe(Standard(3, (1797, 1), (1798, 1), (1799, 1), (1800, 1)))));
            // Knife 452 (1809-1812 at 1): "Pet:" alone.
            Assert.Equal(new[] { "Pet:" }, Lines(Describe(Standard(3, (1809, 1)))));
        }

        private static string Icon(int element) => ElementGlyphs.IconChar(element).ToString();

        [Fact]
        public void Mezzotint_NumbersTheSlots_AndShowsTheRankInTheFooter()
        {
            // Path B, rank 10, 500 points, MP_II 3 and Accuracy 7: "[1]MP+260" "[2]Accuracy+8", "<Type:B/Rank:10/RP:60>".
            var text = Describe(Mezzotint(5, 3, 12, 7), bundles: AugmentBundleTable.Parse(new AugmentBundleDatBuilder().Build()));
            Assert.Equal(new[] { "[1]MP+260", "[2]Accuracy+8" }, Lines(text));
            Assert.Equal("<Type:B/Rank:10/RP:60>", text.Footer);
        }

        [Fact]
        public void Mezzotint_PetEntriesCarryTheirHeading_AllStatsPrintsTheSeven_AnUnknownIndexIsCounted()
        {
            // Retail: "[1]Pet: Accuracy+6", "[1]STR+4 DEX+4 VIT+4 AGI+4 INT+4" / "MND+4 CHR+4".
            static float Wide(string s) => s.Length * 9.4f;
            var text = StockUiAugments.Describe(BronzeKnife, Mezzotint(130, 5, 206, 3, 30, 1), Wide, Row);
            Assert.Equal(new[] { "[1]Pet: Attack+6", "[2]STR+4 DEX+4 VIT+4 AGI+4 INT+4", "MND+4 CHR+4" }, Lines(text));
            Assert.Equal(1, text.Unknown);
        }

        /// <summary>A mezzotint item's extra data: path B, rank 10, 500 points and up to three (index, value) slots.</summary>
        private static byte[] Mezzotint(params byte[] slots)
        {
            var ext = new byte[24];
            ext[0] = 2;
            ext[1] = StockUiAugments.SubMezzotint;
            ext[2] = (10 << 2) | 1;
            BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(4), 500);
            slots.CopyTo(ext.AsSpan(6));
            return ext;
        }

        /// <summary>
        /// A bundle table: 63 (Main hand: sword enhancement, pet damage taken, Final Heaven, STR/DEX), 64 (All Attr.) and 65
        /// (Accuracy / Rng. Acc. / Mag. Acc., every attribute, the wyvern's HP, the avatar's All Attr.).
        /// </summary>
        private static AugmentBundleTable BundleTable()
        {
            var dat = new AugmentBundleDatBuilder();
            dat.Bundle(63, mainHand: true, dat.Effect(515, perRank: 20), dat.Effect(2064, parameter: 41, perRank: -1),
                dat.Effect(2076, parameter: 697, perRank: 1), dat.Effect(2050, parameter: 0x03, perRank: 1));
            dat.Bundle(64, mainHand: false, dat.Effect(4096, perRank: 1));
            dat.Bundle(65, mainHand: false, dat.Effect(2052, parameter: 0x07, perRank: 1), dat.Effect(2050, parameter: 0x7F, perRank: 1),
                dat.Effect(2065, parameter: 9, perRank: 10), dat.Effect(2066, parameter: 4096, perRank: 1));
            return AugmentBundleTable.Parse(dat.Build())!;
        }

        [Fact]
        public void Bundled_NumbersTheEffectsUnderMainHand_AtTheItemsRank()
        {
            var text = Describe(Bundle(index: 63, rank: 18, points: 350, tier: 2, curve: 1), bundles: BundleTable());
            Assert.Equal(new[] { "Main hand:", "[1]Sword enhancement spell damage +360%", "[2]Pet: Damage taken -18%",
                "[3]\"Final Heaven\": DMG:+18%", "[4]STR/DEX+18" }, Lines(text));
            Assert.Equal("<Type:C/Rank:18[25]/NextRP:23850>", text.Footer);
            Assert.False(text.FooterHighlighted);
        }

        [Fact]
        public void Bundled_AnEffectTheRankHasNotReached_PrintsTheDashes()
        {
            // The Nyame helm's third effect at rank 10.
            Assert.Equal("[1]----------------", Lines(Describe(Bundle(index: 63, rank: 0, points: 0, tier: 2, curve: 1), bundles: BundleTable()))[1]);
        }

        [Fact]
        public void Bundled_AtTheTopRank_TheFooterIsHighlighted()
        {
            var text = Describe(Bundle(index: 64, rank: 15, points: 0, tier: 0, curve: 0, type: 0), bundles: BundleTable());
            Assert.Equal(new[] { "[1]All Attr.+15" }, Lines(text));
            Assert.Equal("<Type:A/Rank:15[15]/NextRP:0>", text.Footer);
            Assert.True(text.FooterHighlighted);
        }

        [Fact]
        public void Bundled_StatMasksAndPetHeadings()
        {
            // Retail: "Accuracy+20 Rng. Acc.+20 Mag. Acc.+20", "Avatar: All Attr.+15".
            static float Wide(string s) => s.Length * 7f;
            var text = StockUiAugments.Describe(BronzeKnife, Bundle(index: 65, rank: 15, points: 0, tier: 0, curve: 0), Wide, Row, BundleTable());
            Assert.Equal(new[] { "[1]Accuracy+15 Rng. Acc.+15 Mag. Acc.+15", "[2]All Attr.+15", "[3]Wyvern: HP+150", "[4]Avatar: All Attr.+15" }, Lines(text));
        }

        [Fact]
        public void Bundled_AnIndexTheTableLeavesEmpty_IsCounted()
        {
            Assert.Equal(1, Describe(Bundle(index: 900, rank: 1, points: 0, tier: 0, curve: 0), bundles: BundleTable()).Unknown);
        }

        private static byte[] Bundle(uint index, int rank, int points, int tier, int curve, int type = 2)
        {
            var ext = new byte[24];
            ext[0] = 3;
            ext[1] = 0x83;
            BinaryPrimitives.WriteUInt32LittleEndian(ext.AsSpan(4), (uint)(type | points << 2 | rank << 18 | tier << 23 | curve << 26));
            BinaryPrimitives.WriteUInt32LittleEndian(ext.AsSpan(8), index);
            return ext;
        }

        [Fact]
        public void Serialized_ShowsOnlyAFooter()
        {
            var ext = new byte[24];
            ext[0] = 2; ext[1] = StockUiAugments.SubSerialized; ext[4] = 5;
            BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(6), 500);
            var text = Describe(ext);
            Assert.Empty(text.Lines);
            Assert.Equal("<5 No. 00500>", text.Footer);
        }

        [Theory]
        [InlineData(1, 2500, 0, "Synthesis success rate -5", "83.33")]
        [InlineData(1, 1400, 0, "Synthesis success rate -16", "46.66")]  // cut, not rounded
        [InlineData(1, 3000, 0, "For craftsmanship upgrade:", "100.00")]
        [InlineData(2, 400, 0, "Synthesis success rate -1", "8.00")]
        [InlineData(2, 5000, 0, "Synthesis success rate -15", "100.00")]
        [InlineData(3, 5000, 50, "Synthesis success rate -26", "50.00")]
        [InlineData(3, 5000, 140, "For craftsmanship upgrade:", "50.00")]
        [InlineData(4, 15000, 0, "For craftsmanship upgrade:", "50.00")]
        public void CraftingShield_TheRateByStage_AndTheCraftsmanshipShare(int stage, int craftsmanship, int penalty, string firstLine, string share)
        {
            var ext = new byte[24];
            ext[0] = 2; ext[1] = StockUiAugments.SubCraftingShield | 3; ext[4] = 1; ext[5] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(6), (ushort)craftsmanship);
            BinaryPrimitives.WriteUInt32LittleEndian(ext.AsSpan(8), (uint)(stage | penalty << 4));
            var text = Describe(ext);
            // The rate's line when below 0, then the bonus objective under its heading.
            Assert.Equal(firstLine, Lines(text)[0]);
            Assert.Equal("Craft between 6:00 and 17:59", Lines(text)[^1]);
            Assert.Equal($"<Craftsmanship: {share}%>", text.Footer);
        }

        [Fact]
        public void CraftingShield_WithoutCraftsmanship_ShowsNothing()
        {
            var ext = new byte[24];
            ext[0] = 2; ext[1] = StockUiAugments.SubCraftingShield | 3; ext[4] = 0;
            Assert.Same(StockUiAugmentText.None, Describe(ext));
        }

        [Fact]
        public void Evolith_PrintsItsAugment_AndTheElementShapeAndTierInTheFooter()
        {
            // Augment 120 (Vs. dragons: Rng. Acc.), shape 1, fire, bonus 3: "Vs. dragons: Rng. Acc.+5", "<[fire]▼4>".
            var ext = new byte[24];
            BinaryPrimitives.WriteUInt32LittleEndian(ext, 120 | 1 << 10 | 0 << 14 | 3 << 17);
            var text = Describe(ext, Evolith);
            Assert.Equal(new[] { "Vs. dragons: Rng. Acc.+5" }, Lines(text));
            Assert.True(text.Lines[0].Augment);
            Assert.Equal("<" + ElementGlyphs.IconChar(0) + "▼4>", text.Footer);
        }

        [Fact]
        public void MissingRows_OrNotEquipment_PrintNothing()
        {
            Assert.Empty(StockUiAugments.Describe(BronzeKnife, ItemExtDataBuilder.OneAugment(), null, _ => null).Lines);
            var potion = new ItemRecord { ItemId = 4112, Name = "Potion", LogName = "potion" };
            Assert.Same(StockUiAugmentText.None, Describe(ItemExtDataBuilder.OneAugment(), potion));
        }

        [Fact]
        public void Resistances_WrapWithEachIconMeasuredWider()
        {
            // All eight at +2 (796 at 1): measured as drawn, seven would share a line; with each icon counted
            // IconWrapExtraPx wider the line breaks after the fifth, as retail's does.
            static float Measure(string s) => s.Length * 10.5f;
            var lines = StockUiAugments.Describe(BronzeKnife, Standard(3, (796, 1)), Measure, Row).Lines;
            Assert.Equal(2, lines.Count);
            Assert.Equal(5, lines[0].Text.Count(c => ElementGlyphs.ElementOf(c) >= 0));
        }

        [Fact]
        public void Pages_PutTheAugmentsOnTheirOwnPage_WithTheArrowOnEveryPage()
        {
            var augments = Describe(ItemExtDataBuilder.OneAugment());
            var pages = StockUiItemDescription.Pages(BronzeKnife, StockUiItemDescription.DefaultMeasure, augments);
            Assert.Equal(2, pages.Count);
            Assert.All(pages, p => Assert.True(p.HasMore));
            Assert.Equal(new[] { "Bronze knife", "(Dagger)All Races", "HP+4" }, pages[1].Lines);
            Assert.Equal(new[] { false, false, true }, pages[1].AugmentLines);
            Assert.Null(pages[0].AugmentLines);
            Assert.Equal(string.Empty, pages[1].Footer);
        }

        [Fact]
        public void Pages_MoreAugmentLinesThanAPageHolds_ContinueOnANextAugmentPage()
        {
            var lines = Enumerable.Range(1, 11).Select(i => new StockUiDescriptionLine($"Line {i}", true)).ToArray();
            var pages = StockUiItemDescription.Pages(BronzeKnife, StockUiItemDescription.DefaultMeasure, new StockUiAugmentText(lines, string.Empty));
            Assert.Equal(3, pages.Count);
            Assert.Equal(new[] { "Bronze knife", "(Dagger)All Races" }, pages[1].Lines.Take(2));
            Assert.Equal(StockUiItemDescription.NextPageBodyLines, pages[1].Lines.Count - 2);
            Assert.Equal(new[] { "Bronze knife", "(Dagger)All Races", "Line 10", "Line 11" }, pages[2].Lines);
            Assert.All(pages, p => Assert.True(p.HasMore));
        }

        [Fact]
        public void Pages_TheAugmentFooterTakesThePlaceOfTheItemsOwn()
        {
            var ext = new byte[24];
            ext[0] = 2; ext[1] = StockUiAugments.SubSerialized; ext[4] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(6), 7);
            var pages = StockUiItemDescription.Pages(BronzeKnife, StockUiItemDescription.DefaultMeasure, Describe(ext));
            Assert.Single(pages);
            Assert.Equal("<1 No. 00007>", pages[0].AugmentFooter);
            Assert.Equal(string.Empty, pages[0].Footer);
            Assert.Equal(pages[0].Lines.Count + 1, pages[0].LineCount);
            Assert.False(pages[0].HasMore);
        }

        [Fact]
        public void Pages_BesideTheItemLevel_TheAugmentFooterTakesALineOfItsOwn_OnTheFirstPage()
        {
            // Retail's Nyame helm (i119, Odyssey): page 1 has seven description lines, the bundle's footer and "<Item Level:119>".
            var helm = new ItemRecord
            {
                ItemId = 23761, Name = "Nyame Helm", LogName = "Nyame helm", ItemLevel = 119, Level = 99, JobsMask = 0x7FFFFE,
                EquipSlotsMask = 1 << (int)EquipSlotId.Head, RacesMask = 0x1FE,
                Description = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"Line {i}")),
            };
            var text = new StockUiAugmentText(new[] { new StockUiDescriptionLine("[1]HP+100", true) }, "<Type:B/Rank:10[15]/NextRP:11200>");
            var pages = StockUiItemDescription.Pages(helm, StockUiItemDescription.DefaultMeasure, text);
            Assert.Equal(3, pages.Count);
            Assert.Equal("<Type:B/Rank:10[15]/NextRP:11200>", pages[0].AugmentFooter);
            Assert.Equal("<Item Level:119>", pages[0].Footer);
            Assert.True(pages[0].AugmentFooterOwnLine);
            Assert.Equal(StockUiItemDescription.FirstPageBodyLines - 1, pages[0].Lines.Count(l => l.StartsWith("Line ")));
            Assert.Equal(string.Empty, pages[1].AugmentFooter);
            Assert.Equal("<Item Level:119>", pages[1].Footer);
            Assert.Equal("<Item Level:119>", pages[2].Footer); // the augment page keeps the item level
        }
    }
}

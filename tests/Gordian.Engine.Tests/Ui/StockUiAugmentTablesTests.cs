// tests/Gordian.Engine.Tests/Ui/StockUiAugmentTablesTests.cs
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The augment tables (#800): standard augments against the values the retail client printed on local LSB
    /// (Astrolabe, 2026-12-04, and the 2026-12-04/05 sweep of every id, four a knife, at 1 and 31), and the evolith and
    /// mezzotint tables against LandSandBoat's data.
    /// </summary>
    public class StockUiAugmentTablesTests
    {
        [Theory]
        [InlineData(1, 3, 9, 4)]        // HP+4
        [InlineData(23, 4, 18, 5)]      // Accuracy+5
        [InlineData(25, 5, 19, 6)]      // Attack+6
        [InlineData(142, 2, 142, 3)]    // "Store TP"+3
        [InlineData(320, 3, 320, 4)]    // "Blood Pact" ability delay -4: the string writes the minus
        [InlineData(768, 1, 1, 2)]      // {FIR}+2
        [InlineData(59, 31, 48, 320)]   // Latent effect: "Regain"+320 (knife 14)
        [InlineData(353, 1, 353, 100)]  // TP Bonus +100 (knife 88)
        [InlineData(257, 1, 256, 2)]    // Hand-to-Hand skill +2: 256-319 print the row before (knife 64)
        [InlineData(928, 1, 592, 1)]    // {FIR} Affinity +1: v (knife 231)
        public void Standard_MatchesRetail(ushort id, int v, ushort text, int value)
        {
            var effects = StockUiAugmentTable.EffectsOf(id);

            Assert.Equal(1, effects.Length);
            Assert.Equal(text, effects[0].Text);
            Assert.Equal(value, effects[0].ValueAt(v));
            Assert.Equal(StockUiAugmentTarget.Self, effects[0].Target);
        }

        [Fact]
        public void Standard_HpAndMp_PrintsBoth()
        {
            // Augment 17 at 1: HP+2 MP+2 in retail.
            var effects = StockUiAugmentTable.EffectsOf(17);

            Assert.Equal(2, effects.Length);
            Assert.Equal((ushort)9, effects[0].Text);
            Assert.Equal(2, effects[0].ValueAt(1));
            Assert.Equal((ushort)10, effects[1].Text);
            Assert.Equal(2, effects[1].ValueAt(1));
        }

        [Fact]
        public void Standard_PetAugment_TargetsThePet()
        {
            // Augment 110: Pet: "Regen"+1.
            var effects = StockUiAugmentTable.EffectsOf(110);

            Assert.Equal(1, effects.Length);
            Assert.Equal((ushort)137, effects[0].Text);
            Assert.Equal(StockUiAugmentTarget.Pet, effects[0].Target);
            Assert.Equal(3, effects[0].ValueAt(2));
        }

        [Fact]
        public void Standard_WeaponSkillDamage_PrefixesTheWeaponSkill()
        {
            // Augment 1024: Backhand Blow: DMG:+5%, 5 more per point.
            var effects = StockUiAugmentTable.EffectsOf(1024);

            Assert.Equal((ushort)640, effects[0].Prefix);
            Assert.Equal((ushort)47, effects[0].Text);
            Assert.Equal(15, effects[0].ValueAt(2));
        }

        [Fact]
        public void Standard_RetailCorrections()
        {
            // 149 prints its row's placeholder "150" (knife 37).
            var placeholder = StockUiAugmentTable.EffectsOf(149);
            Assert.Equal((ushort)149, placeholder[0].Text);
            Assert.Equal(0, placeholder[0].ValueAt(31));
            // 526 at 31: STR+32 DEX-16 VIT-16 (knife 131); LSB lowers the two by as much as it raises the one.
            var combo = StockUiAugmentTable.EffectsOf(526);
            Assert.Equal(new[] { 32, -16, -16 }, new[] { combo[0].ValueAt(31), combo[1].ValueAt(31), combo[2].ValueAt(31) });
            Assert.Equal(-1, combo[1].ValueAt(1));
            // 117-120 print under "Avatar:" (knife 29); 1588 is Hot Shot (row 692) as 1076 is (knife 396).
            Assert.Equal(StockUiAugmentTarget.Avatar, StockUiAugmentTable.EffectsOf(117)[0].Target);
            Assert.Equal((ushort)692, StockUiAugmentTable.EffectsOf(1588)[0].Prefix);
            Assert.Equal(StockUiAugmentTable.EffectsOf(1076)[0].Prefix, StockUiAugmentTable.EffectsOf(1588)[0].Prefix);
        }

        [Fact]
        public void Standard_UnknownId_IsEmpty()
        {
            Assert.True(StockUiAugmentTable.EffectsOf(0).IsEmpty);
            // 384 and 77 print nothing in retail (knives 95 and 19).
            Assert.True(StockUiAugmentTable.EffectsOf(384).IsEmpty);
            Assert.True(StockUiAugmentTable.EffectsOf(77).IsEmpty);
        }

        [Fact]
        public void Evolith_VsDragonsRangedAccuracy()
        {
            // Augment 120: "Vs. dragons: Rng. Acc.+" with tiers 2, 3, 4, 5, 7, ... LSB's example in augments.lua calls
            // bonus 3 "the 4th tier" and gives 7, which is its own table's 5th value; tier = bonus, as retail prints it (2026-12-04).
            Assert.True(StockUiEvolithTable.TryGet(120, out var entry));

            Assert.Equal((ushort)1035, entry.Prefix);
            Assert.Equal((ushort)20, entry.Suffix);
            Assert.Equal(2, entry.ValueAt(0));
            Assert.Equal(5, entry.ValueAt(3));
            Assert.Equal(7, entry.ValueAt(4));
        }

        [Fact]
        public void Evolith_NoPrefixEntryAndUnknownIds()
        {
            Assert.True(StockUiEvolithTable.TryGet(309, out var hp));
            Assert.Equal((ushort)0, hp.Prefix);
            Assert.Equal((ushort)9, hp.Suffix);

            Assert.False(StockUiEvolithTable.TryGet(0, out _));
            Assert.False(StockUiEvolithTable.TryGet(326, out _));
        }

        [Fact]
        public void Mezzotint_AccuracyAndItsUpperRange()
        {
            var accuracy = StockUiMezzotintTable.EffectsOf(12);
            var accuracyII = StockUiMezzotintTable.EffectsOf(13);

            Assert.Equal((ushort)18, accuracy[0].Text);
            Assert.Equal(8, accuracy[0].ValueAt(7));
            Assert.Equal((ushort)18, accuracyII[0].Text);
            Assert.Equal(260, accuracyII[0].ValueAt(3));
        }

        [Fact]
        public void Mezzotint_PetAndLoweringStats()
        {
            var petAttack = StockUiMezzotintTable.EffectsOf(130);
            Assert.Equal((ushort)19, petAttack[0].Text);
            Assert.Equal(StockUiAugmentTarget.Pet, petAttack[0].Target);

            var enmityDown = StockUiMezzotintTable.EffectsOf(121);
            Assert.Equal((ushort)29, enmityDown[0].Text);
            Assert.Equal(-5, enmityDown[0].ValueAt(4));

            Assert.True(StockUiMezzotintTable.EffectsOf(0).IsEmpty);
        }
    }
}

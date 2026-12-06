// src/Gordian.Engine/Ui/StockUiMezzotintTable.cs
// Authored from LandSandBoat's data (#800, docs/ui/stock-ui.md, "Augments").
using System;
using System.Collections.Generic;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The mezzotint augments (Delve, Geas Fete: three slots of a client lookup-table index and an 8-bit value) by
    /// index: the <c>ROM/220/58</c> strings each prints. Indices and names from LandSandBoat's
    /// <c>xi.mezzotint.augment</c> (scripts/enum/mezzotint.lua, https://github.com/LandSandBoat/server), which also
    /// documents the client entry's bits: a pet / automaton heading, a negate bit, and an expand bit whose 7-bit mask
    /// picks pooled base stats (STR..CHR; "All Stats" prints all seven). LSB names only some indices; the rest are
    /// unknown here and print nothing. The value: a slot value v prints v + 1, or v + 257 for a "_II" entry (Base 1
    /// or 257, Step 1; negated for a lowering stat on a signed string). Retail on LSB (Ashita, 2026-12-04): MP_II 3
    /// prints "MP+260", Accuracy 7 "Accuracy+8", Pet: Accuracy 5 "Pet: Accuracy+6", All Stats 3 "STR+4 ... CHR+4".
    /// </summary>
    public static class StockUiMezzotintTable
    {
        /// <summary>The effects of mezzotint index <paramref name="index"/>, empty for an index the table does not know.</summary>
        public static ReadOnlySpan<StockUiAugmentEffect> EffectsOf(byte index) =>
            Entries.TryGetValue(index, out var effects) ? effects : ReadOnlySpan<StockUiAugmentEffect>.Empty;

        /// <summary>The known indices.</summary>
        private static readonly Dictionary<byte, StockUiAugmentEffect[]> Entries = new()
        {
            [2] = new[] { new StockUiAugmentEffect(9, 1) }, // HP: HP+1
            [3] = new[] { new StockUiAugmentEffect(9, 257) }, // HP_II: HP+257
            [4] = new[] { new StockUiAugmentEffect(10, 1) }, // MP: MP+1
            [5] = new[] { new StockUiAugmentEffect(10, 257) }, // MP_II: MP+257
            [8] = new[] { new StockUiAugmentEffect(19, 1) }, // ATTACK: Attack+1
            [9] = new[] { new StockUiAugmentEffect(19, 257) }, // ATTACK_II: Attack+257
            [10] = new[] { new StockUiAugmentEffect(21, 1) }, // RANGED_ATTACK: Rng. Atk.+1
            [11] = new[] { new StockUiAugmentEffect(21, 257) }, // RANGED_ATTACK_II: Rng. Atk.+257
            [12] = new[] { new StockUiAugmentEffect(18, 1) }, // ACCURACY: Accuracy+1
            [13] = new[] { new StockUiAugmentEffect(18, 257) }, // ACCURACY_II: Accuracy+257
            [14] = new[] { new StockUiAugmentEffect(20, 1) }, // RANGED_ACCURACY: Rng. Acc.+1
            [15] = new[] { new StockUiAugmentEffect(20, 257) }, // RANGED_ACCURACY_II: Rng. Acc.+257
            [16] = new[] { new StockUiAugmentEffect(23, 1) }, // DEF: DEF+1
            [17] = new[] { new StockUiAugmentEffect(23, 257) }, // DEF_II: DEF+257
            [18] = new[] { new StockUiAugmentEffect(22, 1) }, // EVASION: Evasion+1
            [19] = new[] { new StockUiAugmentEffect(22, 257) }, // EVASION_II: Evasion+257
            [20] = new[] { new StockUiAugmentEffect(133, 1) }, // MAGIC_ATTACK_BONUS: "Mag. Atk. Bns."+1
            [21] = new[] { new StockUiAugmentEffect(133, 257) }, // MAGIC_ATTACK_BONUS_II: "Mag. Atk. Bns."+257
            [22] = new[] { new StockUiAugmentEffect(134, 1) }, // MAGIC_DEFENSE_BONUS: "Mag. Def. Bns."+1
            [23] = new[] { new StockUiAugmentEffect(134, 257) }, // MAGIC_DEFENSE_BONUS_II: "Mag. Def. Bns."+257
            [24] = new[] { new StockUiAugmentEffect(24, 1) }, // MAGIC_ACCURACY: Mag. Acc.+1
            [25] = new[] { new StockUiAugmentEffect(24, 257) }, // MAGIC_ACCURACY_II: Mag. Acc.+257
            [26] = new[] { new StockUiAugmentEffect(25, 1) }, // MAGIC_EVASION: Mag. Evasion+1
            [27] = new[] { new StockUiAugmentEffect(25, 257) }, // MAGIC_EVASION_II: Mag. Evasion+257
            [28] = new[] { new StockUiAugmentEffect(30, 1) }, // DMG: DMG:+1
            [29] = new[] { new StockUiAugmentEffect(30, 257) }, // DMG_II: DMG:+257
            [114] = new[] { new StockUiAugmentEffect(327, 1) }, // WEAPON_SKILL_DAMAGE: Weapon skill damage +1%
            [115] = new[] { new StockUiAugmentEffect(362, 1) }, // MAGIC_DAMAGE: Magic Damage+1
            [116] = new[] { new StockUiAugmentEffect(369, 1) }, // BLOOD_PACT_DAMAGE: "Blood Pact" damage +1
            [117] = new[] { new StockUiAugmentEffect(321, 1) }, // AVATAR_PERPETUATION_COST: "Avatar perpetuation cost" -1
            [118] = new[] { new StockUiAugmentEffect(320, 1) }, // BLOOD_PACT_ABILITY_DELAY: "Blood Pact" ability delay -1
            [119] = new[] { new StockUiAugmentEffect(32, 1) }, // HASTE: Haste+1%
            [120] = new[] { new StockUiAugmentEffect(29, 1) }, // ENMITY_UP: Enmity+1
            [121] = new[] { new StockUiAugmentEffect(29, -1, -1) }, // ENMITY_DOWN: Enmity-1
            [122] = new[] { new StockUiAugmentEffect(26, 1) }, // CRITICAL_HIT_RATE: Critical hit rate +1%
            [123] = new[] { new StockUiAugmentEffect(323, 1) }, // CURE_SPELLCASTING_TIME: "Cure" spellcasting time -1%
            [124] = new[] { new StockUiAugmentEffect(329, 1) }, // CURE_POTENCY: "Cure" potency +1%
            [125] = new[] { new StockUiAugmentEffect(138, 1) }, // REFRESH: "Refresh"+1
            [126] = new[] { new StockUiAugmentEffect(36, 1) }, // SPELL_INTERRUPTION_RATE_DOWN: Spell interruption rate down 1%
            [127] = new[] { new StockUiAugmentEffect(356, 1) }, // CURE_EFFECT_RECEIVED: Pot. of "Cure" effect rec. +1%
            [128] = new[] { new StockUiAugmentEffect(133, 1, Target: StockUiAugmentTarget.Pet) }, // PET_MAGIC_ATTACK_BONUS: Pet: "Mag. Atk. Bns."+1
            [129] = new[] { new StockUiAugmentEffect(24, 1, Target: StockUiAugmentTarget.Pet) }, // PET_MAGIC_ACCURACY: Pet: Mag. Acc.+1
            [130] = new[] { new StockUiAugmentEffect(19, 1, Target: StockUiAugmentTarget.Pet) }, // PET_ATTACK: Pet: Attack+1
            [131] = new[] { new StockUiAugmentEffect(18, 1, Target: StockUiAugmentTarget.Pet) }, // PET_ACCURACY: Pet: Accuracy+1
            [132] = new[] { new StockUiAugmentEffect(29, 1, Target: StockUiAugmentTarget.Pet) }, // PET_ENMITY_UP: Pet: Enmity+1
            [133] = new[] { new StockUiAugmentEffect(29, 1, Target: StockUiAugmentTarget.Pet) }, // PET_ENMITY_UP_2: Pet: Enmity+1
            [134] = new[] { new StockUiAugmentEffect(9, 1, Target: StockUiAugmentTarget.Pet) }, // PET_HP: Pet: HP+1
            [135] = new[] { new StockUiAugmentEffect(10, 1, Target: StockUiAugmentTarget.Pet) }, // PET_MP: Pet: MP+1
            [136] = new[] { new StockUiAugmentEffect(11, 1, Target: StockUiAugmentTarget.Pet) }, // PET_STR: Pet: STR+1
            [137] = new[] { new StockUiAugmentEffect(12, 1, Target: StockUiAugmentTarget.Pet) }, // PET_DEX: Pet: DEX+1
            [138] = new[] { new StockUiAugmentEffect(13, 1, Target: StockUiAugmentTarget.Pet) }, // PET_VIT: Pet: VIT+1
            [139] = new[] { new StockUiAugmentEffect(14, 1, Target: StockUiAugmentTarget.Pet) }, // PET_AGI: Pet: AGI+1
            [140] = new[] { new StockUiAugmentEffect(15, 1, Target: StockUiAugmentTarget.Pet) }, // PET_INT: Pet: INT+1
            [141] = new[] { new StockUiAugmentEffect(16, 1, Target: StockUiAugmentTarget.Pet) }, // PET_MND: Pet: MND+1
            [142] = new[] { new StockUiAugmentEffect(17, 1, Target: StockUiAugmentTarget.Pet) }, // PET_CHR: Pet: CHR+1
            [152] = new[] { new StockUiAugmentEffect(143, 1, Target: StockUiAugmentTarget.Pet) }, // PET_DOUBLE_ATTACK: Pet: "Double Attack"+1%
            [153] = new[] { new StockUiAugmentEffect(55, 1, Target: StockUiAugmentTarget.Pet) }, // PET_DAMAGE_TAKEN_DOWN: Pet: Damage taken -1%
            [154] = new[] { new StockUiAugmentEffect(137, 1, Target: StockUiAugmentTarget.Pet) }, // PET_REGEN: Pet: "Regen"+1
            [155] = new[] { new StockUiAugmentEffect(32, 1, Target: StockUiAugmentTarget.Pet) }, // PET_HASTE: Pet: Haste+1%
            [156] = new[] { new StockUiAugmentEffect(329, 1, Target: StockUiAugmentTarget.Automaton) }, // AUTOMATON_CURE_POTENCY: Automaton: "Cure" potency +1%
            [157] = new[] { new StockUiAugmentEffect(140, 1, Target: StockUiAugmentTarget.Automaton) }, // AUTOMATON_FAST_CAST: Automaton: "Fast Cast"+1%
            [171] = new[] { new StockUiAugmentEffect(146, 1) }, // DUAL_WIELD: "Dual Wield"+1
            [172] = new[] { new StockUiAugmentEffect(55, 1) }, // DAMAGE_TAKEN_DOWN: Damage taken -1%
            [173] = new[] { new StockUiAugmentEffect(51, 1) }, // ALL_SONGS: All songs +1
            [177] = new[] { new StockUiAugmentEffect(141, 1) }, // CONSERVE_MP: "Conserve MP"+1
            [178] = new[] { new StockUiAugmentEffect(145, 1) }, // COUNTER: "Counter"+1
            [179] = new[] { new StockUiAugmentEffect(144, 1) }, // TRIPLE_ATTACK: "Triple Attack"+1%
            [180] = new[] { new StockUiAugmentEffect(140, 1) }, // FAST_CAST: "Fast Cast"+1%
            [181] = new[] { new StockUiAugmentEffect(233, 1) }, // BLOOD_BOON: "Blood Boon"+1
            [182] = new[] { new StockUiAugmentEffect(195, 1) }, // SUBTLE_BLOW: "Subtle Blow"+1
            [183] = new[] { new StockUiAugmentEffect(139, 1) }, // RAPID_SHOT: "Rapid Shot"+1
            [184] = new[] { new StockUiAugmentEffect(212, 1) }, // RECYCLE: "Recycle"+1
            [185] = new[] { new StockUiAugmentEffect(142, 1) }, // STORE_TP: "Store TP"+1
            [186] = new[] { new StockUiAugmentEffect(143, 1) }, // DOUBLE_ATTACK: "Double Attack"+1%
            [187] = new[] { new StockUiAugmentEffect(211, 1) }, // SNAPSHOT: "Snapshot"+1
            [188] = new[] { new StockUiAugmentEffect(37, -1, -1) }, // PHYSICAL_DAMAGE_TAKEN_DOWN: Phys. dmg. taken -1%
            [189] = new[] { new StockUiAugmentEffect(38, -1, -1) }, // MAGIC_DAMAGE_TAKEN_DOWN: Magic dmg. taken -1%
            [190] = new[] { new StockUiAugmentEffect(39, -1, -1) }, // BREATH_DAMAGE_TAKEN_DOWN: Breath dmg. taken -1%
            [191] = new[] { new StockUiAugmentEffect(11, 1) }, // STR: STR+1
            [192] = new[] { new StockUiAugmentEffect(12, 1) }, // DEX: DEX+1
            [193] = new[] { new StockUiAugmentEffect(13, 1) }, // VIT: VIT+1
            [194] = new[] { new StockUiAugmentEffect(14, 1) }, // AGI: AGI+1
            [195] = new[] { new StockUiAugmentEffect(15, 1) }, // INT: INT+1
            [196] = new[] { new StockUiAugmentEffect(16, 1) }, // MND: MND+1
            [197] = new[] { new StockUiAugmentEffect(17, 1) }, // CHR: CHR+1
            [206] = new[] { new StockUiAugmentEffect(11, 1), new StockUiAugmentEffect(12, 1), new StockUiAugmentEffect(13, 1), new StockUiAugmentEffect(14, 1), new StockUiAugmentEffect(15, 1), new StockUiAugmentEffect(16, 1), new StockUiAugmentEffect(17, 1) }, // ALL_STATS: STR+1 DEX+1 VIT+1 AGI+1 INT+1 MND+1 CHR+1
            [208] = new[] { new StockUiAugmentEffect(256, 1) }, // HAND_TO_HAND_SKILL: Hand-to-Hand skill +1
            [209] = new[] { new StockUiAugmentEffect(257, 1) }, // DAGGER_SKILL: Dagger skill +1
            [210] = new[] { new StockUiAugmentEffect(258, 1) }, // SWORD_SKILL: Sword skill +1
            [211] = new[] { new StockUiAugmentEffect(259, 1) }, // GREAT_SWORD_SKILL: Great Sword skill +1
            [212] = new[] { new StockUiAugmentEffect(260, 1) }, // AXE_SKILL: Axe skill +1
            [213] = new[] { new StockUiAugmentEffect(261, 1) }, // GREAT_AXE_SKILL: Great Axe skill +1
            [214] = new[] { new StockUiAugmentEffect(262, 1) }, // SCYTHE_SKILL: Scythe skill +1
            [215] = new[] { new StockUiAugmentEffect(263, 1) }, // POLEARM_SKILL: Polearm skill +1
            [216] = new[] { new StockUiAugmentEffect(264, 1) }, // KATANA_SKILL: Katana skill +1
            [217] = new[] { new StockUiAugmentEffect(265, 1) }, // GREAT_KATANA_SKILL: Great Katana skill +1
            [218] = new[] { new StockUiAugmentEffect(266, 1) }, // CLUB_SKILL: Club skill +1
            [219] = new[] { new StockUiAugmentEffect(267, 1) }, // STAFF_SKILL: Staff skill +1
            [229] = new[] { new StockUiAugmentEffect(277, 1) }, // MELEE_SKILL: Melee skill +1
            [230] = new[] { new StockUiAugmentEffect(278, 1) }, // RANGED_SKILL: Ranged skill +1
            [231] = new[] { new StockUiAugmentEffect(279, 1) }, // MAGIC_SKILL: Magic skill +1
            [232] = new[] { new StockUiAugmentEffect(280, 1) }, // ARCHERY_SKILL: Archery skill +1
            [233] = new[] { new StockUiAugmentEffect(281, 1) }, // MARKSMANSHIP_SKILL: Marksmanship skill +1
            [234] = new[] { new StockUiAugmentEffect(282, 1) }, // THROWING_SKILL: Throwing skill +1
            [237] = new[] { new StockUiAugmentEffect(285, 1) }, // SHIELD_SKILL: Shield skill +1
            [238] = new[] { new StockUiAugmentEffect(286, 1) }, // PARRYING_SKILL: Parrying skill +1
            [239] = new[] { new StockUiAugmentEffect(287, 1) }, // DIVINE_MAGIC_SKILL: Divine magic skill +1
            [240] = new[] { new StockUiAugmentEffect(288, 1) }, // HEALING_MAGIC_SKILL: Healing magic skill +1
            [241] = new[] { new StockUiAugmentEffect(289, 1) }, // ENHANCING_MAGIC_SKILL: Enha. mag. skill +1
            [242] = new[] { new StockUiAugmentEffect(290, 1) }, // ENFEEBLING_MAGIC_SKILL: Enfb. mag. skill +1
            [243] = new[] { new StockUiAugmentEffect(291, 1) }, // ELEMENTAL_MAGIC_SKILL: Elem. magic skill +1
            [244] = new[] { new StockUiAugmentEffect(292, 1) }, // DARK_MAGIC_SKILL: Dark magic skill +1
            [245] = new[] { new StockUiAugmentEffect(293, 1) }, // SUMMONING_MAGIC_SKILL: Summoning magic skill +1
            [246] = new[] { new StockUiAugmentEffect(294, 1) }, // NINJUTSU_SKILL: Ninjutsu skill +1
            [247] = new[] { new StockUiAugmentEffect(295, 1) }, // SINGING_SKILL: Singing skill +1
            [248] = new[] { new StockUiAugmentEffect(296, 1) }, // STRING_INSTRUMENT_SKILL: String instrument skill +1
            [249] = new[] { new StockUiAugmentEffect(297, 1) }, // WIND_INSTRUMENT_SKILL: Wind instrument skill +1
            [250] = new[] { new StockUiAugmentEffect(298, 1) }, // BLUE_MAGIC_SKILL: Blue magic skill +1
            [251] = new[] { new StockUiAugmentEffect(299, 1) }, // GEOMANCY_SKILL: Geomancy skill +1
            [252] = new[] { new StockUiAugmentEffect(300, 1) }, // HANDBELL_SKILL: Handbell skill +1
        };
    }
}

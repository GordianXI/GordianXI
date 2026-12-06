// src/Gordian.Engine/Ui/StockUiEvolithTable.cs
// Authored from LandSandBoat's data (#800, docs/ui/stock-ui.md, "Augments").
using System;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// One evolith augment: a heading string and a stat string of the augment string table (<c>ROM/220/58</c>, e.g.
    /// 1035 "Vs. dragons:" and 20 "Rng. Acc.%+d"), and the stat's value at each of the 16 bonus tiers (evoliths use
    /// tiers 0-7). <see cref="Prefix"/> is 0 for an augment with no heading.
    /// </summary>
    public readonly record struct StockUiEvolithAugment(ushort Prefix, ushort Suffix, byte[] Tiers)
    {
        /// <summary>The value at bonus tier <paramref name="bonus"/> (clamped to the table).</summary>
        public int ValueAt(int bonus) => Tiers[Math.Clamp(bonus, 0, Tiers.Length - 1)];
    }

    /// <summary>
    /// The evolith augments (ids 1-325) by id, from LandSandBoat's <c>xi.data.augments.evolith</c>
    /// (scripts/data/augments.lua, https://github.com/LandSandBoat/server), itself documentation of the client's
    /// lookup table. LSB's prefix / suffix enum values (scripts/enum/evolith.lua) are <c>ROM/220/58</c> rows as they
    /// stand: every enum comment matches the row's text. LSB's example in augments.lua ("prefix 1036 = Vs. dragons",
    /// from <c>ROM/119/57</c>) is one more than the <c>ROM/220/58</c> row (1035); its suffix (20) is not offset. LSB's
    /// "no prefix" value 1022 is an empty row and is stored here as 0. The tier is the evolith's 4-bit bonus as it
    /// stands: retail prints augment 120 at bonus 3 as "Vs. dragons: Rng. Acc.+5", the row's fourth value (LSB,
    /// Ashita retail client, 2026-12-04; LSB's worked example, "the 4th tier is 7", is off by one).
    /// </summary>
    public static class StockUiEvolithTable
    {
        /// <summary>The evolith augment <paramref name="augment"/>, false for an id the table does not know.</summary>
        public static bool TryGet(ushort augment, out StockUiEvolithAugment entry)
        {
            if (augment < Entries.Length && Entries[augment].Tiers != null)
            {
                entry = Entries[augment];
                return true;
            }

            entry = default;
            return false;
        }

        /// <summary>The augments by id; id 0 is unused.</summary>
        private static readonly StockUiEvolithAugment[] Entries =
        {
            default, // 0: unused
            new(1024, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 1: Vs. beasts: Attack+#
            new(1024, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 2: Vs. beasts: DEF+#
            new(1024, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 3: Vs. beasts: Accuracy+#
            new(1024, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 4: Vs. beasts: Evasion+#
            new(1024, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 5: Vs. beasts: "Mag. Atk. Bns."+#
            new(1024, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 6: Vs. beasts: "Mag. Def. Bns."+#
            new(1024, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 7: Vs. beasts: Mag. Acc.+#
            new(1024, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 8: Vs. beasts: Mag. Evasion+#
            new(1024, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 9: Vs. beasts: Rng. Atk.+#
            new(1024, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 10: Vs. beasts: Rng. Acc.+#
            new(1025, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 11: Vs. plantoids: Attack+#
            new(1025, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 12: Vs. plantoids: DEF+#
            new(1025, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 13: Vs. plantoids: Accuracy+#
            new(1025, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 14: Vs. plantoids: Evasion+#
            new(1025, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 15: Vs. plantoids: "Mag. Atk. Bns."+#
            new(1025, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 16: Vs. plantoids: "Mag. Def. Bns."+#
            new(1025, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 17: Vs. plantoids: Mag. Acc.+#
            new(1025, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 18: Vs. plantoids: Mag. Evasion+#
            new(1025, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 19: Vs. plantoids: Rng. Atk.+#
            new(1025, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 20: Vs. plantoids: Rng. Acc.+#
            new(1026, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 21: Vs. vermin: Attack+#
            new(1026, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 22: Vs. vermin: DEF+#
            new(1026, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 23: Vs. vermin: Accuracy+#
            new(1026, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 24: Vs. vermin: Evasion+#
            new(1026, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 25: Vs. vermin: "Mag. Atk. Bns."+#
            new(1026, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 26: Vs. vermin: "Mag. Def. Bns."+#
            new(1026, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 27: Vs. vermin: Mag. Acc.+#
            new(1026, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 28: Vs. vermin: Mag. Evasion+#
            new(1026, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 29: Vs. vermin: Rng. Atk.+#
            new(1026, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 30: Vs. vermin: Rng. Acc.+#
            new(1027, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 31: Vs. lizards: Attack+#
            new(1027, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 32: Vs. lizards: DEF+#
            new(1027, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 33: Vs. lizards: Accuracy+#
            new(1027, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 34: Vs. lizards: Evasion+#
            new(1027, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 35: Vs. lizards: "Mag. Atk. Bns."+#
            new(1027, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 36: Vs. lizards: "Mag. Def. Bns."+#
            new(1027, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 37: Vs. lizards: Mag. Acc.+#
            new(1027, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 38: Vs. lizards: Mag. Evasion+#
            new(1027, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 39: Vs. lizards: Rng. Atk.+#
            new(1027, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 40: Vs. lizards: Rng. Acc.+#
            new(1028, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 41: Vs. birds: Attack+#
            new(1028, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 42: Vs. birds: DEF+#
            new(1028, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 43: Vs. birds: Accuracy+#
            new(1028, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 44: Vs. birds: Evasion+#
            new(1028, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 45: Vs. birds: "Mag. Atk. Bns."+#
            new(1028, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 46: Vs. birds: "Mag. Def. Bns."+#
            new(1028, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 47: Vs. birds: Mag. Acc.+#
            new(1028, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 48: Vs. birds: Mag. Evasion+#
            new(1028, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 49: Vs. birds: Rng. Atk.+#
            new(1028, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 50: Vs. birds: Rng. Acc.+#
            new(1029, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 51: Vs. amorphs: Attack+#
            new(1029, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 52: Vs. amorphs: DEF+#
            new(1029, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 53: Vs. amorphs: Accuracy+#
            new(1029, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 54: Vs. amorphs: Evasion+#
            new(1029, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 55: Vs. amorphs: "Mag. Atk. Bns."+#
            new(1029, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 56: Vs. amorphs: "Mag. Def. Bns."+#
            new(1029, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 57: Vs. amorphs: Mag. Acc.+#
            new(1029, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 58: Vs. amorphs: Mag. Evasion+#
            new(1029, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 59: Vs. amorphs: Rng. Atk.+#
            new(1029, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 60: Vs. amorphs: Rng. Acc.+#
            new(1030, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 61: Vs. aquans: Attack+#
            new(1030, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 62: Vs. aquans: DEF+#
            new(1030, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 63: Vs. aquans: Accuracy+#
            new(1030, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 64: Vs. aquans: Evasion+#
            new(1030, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 65: Vs. aquans: "Mag. Atk. Bns."+#
            new(1030, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 66: Vs. aquans: "Mag. Def. Bns."+#
            new(1030, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 67: Vs. aquans: Mag. Acc.+#
            new(1030, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 68: Vs. aquans: Mag. Evasion+#
            new(1030, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 69: Vs. aquans: Rng. Atk.+#
            new(1030, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 70: Vs. aquans: Rng. Acc.+#
            new(1031, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 71: Vs. undead: Attack+#
            new(1031, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 72: Vs. undead: DEF+#
            new(1031, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 73: Vs. undead: Accuracy+#
            new(1031, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 74: Vs. undead: Evasion+#
            new(1031, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 75: Vs. undead: "Mag. Atk. Bns."+#
            new(1031, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 76: Vs. undead: "Mag. Def. Bns."+#
            new(1031, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 77: Vs. undead: Mag. Acc.+#
            new(1031, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 78: Vs. undead: Mag. Evasion+#
            new(1031, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 79: Vs. undead: Rng. Atk.+#
            new(1031, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 80: Vs. undead: Rng. Acc.+#
            new(1032, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 81: Vs. elementals: Attack+#
            new(1032, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 82: Vs. elementals: DEF+#
            new(1032, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 83: Vs. elementals: Accuracy+#
            new(1032, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 84: Vs. elementals: Evasion+#
            new(1032, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 85: Vs. elementals: "Mag. Atk. Bns."+#
            new(1032, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 86: Vs. elementals: "Mag. Def. Bns."+#
            new(1032, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 87: Vs. elementals: Mag. Acc.+#
            new(1032, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 88: Vs. elementals: Mag. Evasion+#
            new(1032, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 89: Vs. elementals: Rng. Atk.+#
            new(1032, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 90: Vs. elementals: Rng. Acc.+#
            new(1033, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 91: Vs. arcana: Attack+#
            new(1033, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 92: Vs. arcana: DEF+#
            new(1033, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 93: Vs. arcana: Accuracy+#
            new(1033, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 94: Vs. arcana: Evasion+#
            new(1033, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 95: Vs. arcana: "Mag. Atk. Bns."+#
            new(1033, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 96: Vs. arcana: "Mag. Def. Bns."+#
            new(1033, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 97: Vs. arcana: Mag. Acc.+#
            new(1033, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 98: Vs. arcana: Mag. Evasion+#
            new(1033, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 99: Vs. arcana: Rng. Atk.+#
            new(1033, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 100: Vs. arcana: Rng. Acc.+#
            new(1034, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 101: Vs. Demons: Attack+#
            new(1034, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 102: Vs. Demons: DEF+#
            new(1034, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 103: Vs. Demons: Accuracy+#
            new(1034, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 104: Vs. Demons: Evasion+#
            new(1034, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 105: Vs. Demons: "Mag. Atk. Bns."+#
            new(1034, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 106: Vs. Demons: "Mag. Def. Bns."+#
            new(1034, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 107: Vs. Demons: Mag. Acc.+#
            new(1034, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 108: Vs. Demons: Mag. Evasion+#
            new(1034, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 109: Vs. Demons: Rng. Atk.+#
            new(1034, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 110: Vs. Demons: Rng. Acc.+#
            new(1035, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 111: Vs. dragons: Attack+#
            new(1035, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 112: Vs. dragons: DEF+#
            new(1035, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 113: Vs. dragons: Accuracy+#
            new(1035, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 114: Vs. dragons: Evasion+#
            new(1035, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 115: Vs. dragons: "Mag. Atk. Bns."+#
            new(1035, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 116: Vs. dragons: "Mag. Def. Bns."+#
            new(1035, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 117: Vs. dragons: Mag. Acc.+#
            new(1035, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 118: Vs. dragons: Mag. Evasion+#
            new(1035, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 119: Vs. dragons: Rng. Atk.+#
            new(1035, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 120: Vs. dragons: Rng. Acc.+#
            new(1036, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 121: Vs. Empty: Attack+#
            new(1036, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 122: Vs. Empty: DEF+#
            new(1036, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 123: Vs. Empty: Accuracy+#
            new(1036, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 124: Vs. Empty: Evasion+#
            new(1036, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 125: Vs. Empty: "Mag. Atk. Bns."+#
            new(1036, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 126: Vs. Empty: "Mag. Def. Bns."+#
            new(1036, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 127: Vs. Empty: Mag. Acc.+#
            new(1036, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 128: Vs. Empty: Mag. Evasion+#
            new(1036, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 129: Vs. Empty: Rng. Atk.+#
            new(1036, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 130: Vs. Empty: Rng. Acc.+#
            new(1037, 19, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 131: Vs. Luminians: Attack+#
            new(1037, 23, new byte[] { 2, 4, 6, 8, 10, 12, 15, 18, 18, 18, 18, 18, 18, 18, 18, 18 }), // 132: Vs. Luminians: DEF+#
            new(1037, 18, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 133: Vs. Luminians: Accuracy+#
            new(1037, 22, new byte[] { 3, 4, 5, 6, 8, 10, 13, 16, 16, 16, 16, 16, 16, 16, 16, 16 }), // 134: Vs. Luminians: Evasion+#
            new(1037, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 135: Vs. Luminians: "Mag. Atk. Bns."+#
            new(1037, 134, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 136: Vs. Luminians: "Mag. Def. Bns."+#
            new(1037, 24, new byte[] { 2, 2, 3, 4, 5, 6, 7, 9, 9, 9, 9, 9, 9, 9, 9, 9 }), // 137: Vs. Luminians: Mag. Acc.+#
            new(1037, 25, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 138: Vs. Luminians: Mag. Evasion+#
            new(1037, 21, new byte[] { 4, 5, 6, 7, 8, 9, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 139: Vs. Luminians: Rng. Atk.+#
            new(1037, 20, new byte[] { 2, 3, 4, 5, 7, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 140: Vs. Luminians: Rng. Acc.+#
            new(1038, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 141: Mighty Strikes: Ability delay -#
            new(1039, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 142: Hundred Fists: Ability delay -#
            new(1040, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 143: Benediction: Ability delay -#
            new(1041, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 144: Manafont: Ability delay -#
            new(1042, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 145: Chainspell: Ability delay -#
            new(1043, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 146: Perfect Dodge: Ability delay -#
            new(1044, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 147: Invincible: Ability delay -#
            new(1045, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 148: Blood Weapon: Ability delay -#
            new(1046, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 149: Familiar: Ability delay -#
            new(1047, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 150: Soul Voice: Ability delay -#
            new(1048, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 151: Eagle Eye Shot: Ability delay -#
            new(1049, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 152: Meikyo Shisui: Ability delay -#
            new(1050, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 153: Mijin Gakure: Ability delay -#
            new(1051, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 154: Spirit Surge: Ability delay -#
            new(1052, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 155: Astral Flow: Ability delay -#
            new(1053, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 156: Azure Lore: Ability delay -#
            new(1054, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 157: Wild Card: Ability delay -#
            new(1055, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 158: Overdrive: Ability delay -#
            new(1056, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 159: Trance: Ability delay -#
            new(1057, 1124, new byte[] { 1, 1, 1, 2, 2, 3, 3, 4, 4, 4, 4, 4, 4, 4, 4, 4 }), // 160: Tabula Rasa: Ability delay -#
            new(1058, 29, new byte[] { 255, 255, 254, 253, 252, 251, 250, 248, 248, 248, 248, 248, 248, 248, 248, 248 }), // 161: Hand. wpnskl.: Enmity+#
            new(1058, 1126, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 162: Hand. wpnskl.: TP Bns. +#%
            new(1059, 19, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 163: Dagger wpnskl.: Attack+#
            new(1059, 144, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 164: Dagger wpnskl.: "Triple Attack"+#%
            new(1060, 19, new byte[] { 2, 4, 6, 8, 11, 14, 17, 20, 20, 20, 20, 20, 20, 20, 20, 20 }), // 165: Sword wpnskl.: Attack+#
            new(1060, 26, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 166: Sword wpnskl.: Critical hit rate +#%
            new(1061, 18, new byte[] { 1, 2, 4, 6, 8, 10, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 167: Grtswrd. wpnskl.: Accuracy+#
            new(1061, 143, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 168: Grtswrd. wpnskl.: "Double Attack"+#%
            new(1062, 19, new byte[] { 2, 4, 6, 8, 11, 14, 17, 20, 20, 20, 20, 20, 20, 20, 20, 20 }), // 169: Axe wpnskl.: Attack+#
            new(1062, 143, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 170: Axe wpnskl.: "Double Attack"+#%
            new(1063, 18, new byte[] { 1, 2, 4, 6, 8, 10, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 171: Grtaxe. wpnskl.: Accuracy+#
            new(1063, 1126, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 172: Grtaxe. wpnskl.: TP Bns. +#%
            new(1064, 29, new byte[] { 255, 254, 253, 252, 251, 250, 248, 246, 246, 246, 246, 246, 246, 246, 246, 246 }), // 173: Scythe wpnskl.: Enmity+#
            new(1064, 332, new byte[] { 1, 2, 3, 4, 5, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 174: Scythe wpnskl.: Skillchain dmg. +#%
            new(1065, 18, new byte[] { 1, 2, 4, 6, 8, 10, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 175: Polearm wpnskl.: Accuracy+#
            new(1065, 26, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 176: Polearm wpnskl.: Critical hit rate +#%
            new(1066, 29, new byte[] { 1, 2, 3, 4, 5, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 177: Katana wpnskl.: Enmity+#
            new(1066, 26, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 178: Katana wpnskl.: Critical hit rate +#%
            new(1067, 18, new byte[] { 1, 2, 4, 6, 8, 10, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 179: Grt.ktn. wpnskl.: Accuracy+#
            new(1067, 332, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 180: Grt.ktn. wpnskl.: Skillchain dmg. +#%
            new(1068, 19, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 181: Club wpnskl.: Attack+#
            new(1068, 143, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 182: Club wpnskl.: "Double Attack"+#%
            new(1069, 29, new byte[] { 255, 254, 253, 252, 251, 250, 248, 246, 246, 246, 246, 246, 246, 246, 246, 246 }), // 183: Staff wpnskl.: Enmity+#
            new(1069, 1126, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 184: Staff wpnskl.: TP Bns. +#%
            new(1070, 20, new byte[] { 1, 2, 4, 6, 8, 10, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 185: Arch. wpnskl.: Rng. Acc.+#
            new(1070, 1126, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 186: Arch. wpnskl.: TP Bns. +#%
            new(1071, 21, new byte[] { 1, 2, 4, 6, 8, 10, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 187: Mark. wpnskl.: Rng. Atk.+#
            new(1071, 332, new byte[] { 1, 2, 3, 4, 5, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 188: Mark. wpnskl.: Skillchain dmg. +#%
            new(1072, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 189: Div. mag. {LIT}: Mag. Acc.+#
            new(1072, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 190: Div. mag. {LIT}: Recast delay -#%
            new(1073, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 191: Heal. mag. {LIT}: Enmity+#
            new(1073, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 192: Heal. mag. {LIT}: Cast. time -#%
            new(1074, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 193: Enha.mag. {FIR}: "Conserve MP"+#
            new(1074, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 194: Enha.mag. {FIR}: Recast delay -#%
            new(1075, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 195: Enha.mag. {ICE}: "Conserve MP"+#
            new(1075, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 196: Enha.mag. {ICE}: Recast delay -#%
            new(1076, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 197: Enha.mag. {WND}: "Conserve MP"+#
            new(1076, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 198: Enha.mag. {WND}: Recast delay -#%
            new(1077, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 199: Enha.mag. {ERT}: "Conserve MP"+#
            new(1077, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 200: Enha.mag. {ERT}: Recast delay -#%
            new(1078, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 201: Enha.mag. {LTG}: "Conserve MP"+#
            new(1078, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 202: Enha.mag. {LTG}: Recast delay -#%
            new(1079, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 203: Enha.mag. {WTR}: "Conserve MP"+#
            new(1079, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 204: Enha.mag. {WTR}: Recast delay -#%
            new(1080, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 205: Enha.mag. {LIT}: "Conserve MP"+#
            new(1080, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 206: Enha.mag. {LIT}: Recast delay -#%
            new(1081, 141, new byte[] { 1, 1, 2, 3, 4, 5, 6, 8, 8, 8, 8, 8, 8, 8, 8, 8 }), // 207: Enha.mag. {DKN}: "Conserve MP"+#
            new(1081, 1125, new byte[] { 2, 2, 2, 3, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 208: Enha.mag. {DKN}: Recast delay -#%
            new(1082, 24, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }), // 209: Enfb.mag. {FIR}: Mag. Acc.+#
            new(1082, 1127, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }), // 210: Enfb.mag. {FIR}: Cast. time -#%
            new(1083, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 211: Enfb.mag. {ICE}: Mag. Acc.+#
            new(1083, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 212: Enfb.mag. {ICE}: Cast. time -#%
            new(1084, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 213: Enfb.mag. {WND}: Mag. Acc.+#
            new(1084, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 214: Enfb.mag. {WND}: Cast. time -#%
            new(1085, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 215: Enfb.mag. {ERT}: Mag. Acc.+#
            new(1085, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 216: Enfb.mag. {ERT}: Cast. time -#%
            new(1085, 0, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }), // 217: Enfb.mag. {ERT}: 
            new(1085, 0, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }), // 218: Enfb.mag. {ERT}: 
            new(1087, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 219: Enfb.mag. {WTR}: Mag. Acc.+#
            new(1087, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 220: Enfb.mag. {WTR}: Cast. time -#%
            new(1088, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 221: Enfb.mag. {LIT}: Mag. Acc.+#
            new(1088, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 222: Enfb.mag. {LIT}: Cast. time -#%
            new(1089, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 223: Enfb.mag. {DKN}: Mag. Acc.+#
            new(1089, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 224: Enfb.mag. {DKN}: Cast. time -#%
            new(1090, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 225: Elem.mag. {FIR}: Enmity+#
            new(1090, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 226: Elem.mag. {FIR}: Magic crit. hit rate +#
            new(1091, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 227: Elem.mag. {ICE}: Enmity+#
            new(1091, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 228: Elem.mag. {ICE}: Magic crit. hit rate +#
            new(1092, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 229: Elem.mag. {WND}: Enmity+#
            new(1092, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 230: Elem.mag. {WND}: Magic crit. hit rate +#
            new(1093, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 231: Elem.mag. {ERT}: Enmity+#
            new(1093, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 232: Elem.mag. {ERT}: Magic crit. hit rate +#
            new(1094, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 233: Elem.mag. {LTG}: Enmity+#
            new(1094, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 234: Elem.mag. {LTG}: Magic crit. hit rate +#
            new(1095, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 235: Elem.mag. {WTR}: Enmity+#
            new(1095, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 236: Elem.mag. {WTR}: Magic crit. hit rate +#
            new(1096, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 237: Elem.mag. {LIT}: Enmity+#
            new(1096, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 238: Elem.mag. {LIT}: Magic crit. hit rate +#
            new(1097, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 239: Elem.mag. {DKN}: Enmity+#
            new(1097, 40, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 240: Elem.mag. {DKN}: Magic crit. hit rate +#
            new(1098, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 241: Dark mag. {DKN}: Mag. Acc.+#
            new(1098, 1125, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 242: Dark mag. {DKN}: Recast delay -#%
            new(1099, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 243: {FIR} Songs: Enmity+#
            new(1099, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 244: {FIR} Songs: Cast. time -#%
            new(1100, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 245: {ICE} Songs: Enmity+#
            new(1100, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 246: {ICE} Songs: Cast. time -#%
            new(1101, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 247: {WND} Songs: Enmity+#
            new(1101, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 248: {WND} Songs: Cast. time -#%
            new(1102, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 249: {ERT} Songs: Enmity+#
            new(1102, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 250: {ERT} Songs: Cast. time -#%
            new(1103, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 251: {LTG} Songs: Enmity+#
            new(1103, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 252: {LTG} Songs: Cast. time -#%
            new(1104, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 253: {WTR} Songs: Enmity+#
            new(1104, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 254: {WTR} Songs: Cast. time -#%
            new(1105, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 255: {LIT} Songs: Enmity+#
            new(1105, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 256: {LIT} Songs: Cast. time -#%
            new(1106, 29, new byte[] { 255, 255, 255, 254, 254, 253, 252, 250, 250, 250, 250, 250, 250, 250, 250, 250 }), // 257: {DKN} Songs: Enmity+#
            new(1106, 1127, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 258: {DKN} Songs: Cast. time -#%
            new(1107, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 259: {FIR} Ninjutsu: Enmity+#
            new(1107, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 260: {FIR} Ninjutsu: Mag. Acc.+#
            new(1108, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 261: {ICE} Ninjutsu: Enmity+#
            new(1108, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 262: {ICE} Ninjutsu: Mag. Acc.+#
            new(1109, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 263: {WND} Ninjutsu: Enmity+#
            new(1109, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 264: {WND} Ninjutsu: Mag. Acc.+#
            new(1110, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 265: {ERT} Ninjutsu: Enmity+#
            new(1110, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 266: {ERT} Ninjutsu: Mag. Acc.+#
            new(1111, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 267: {LTG} Ninjutsu: Enmity+#
            new(1111, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 268: {LTG} Ninjutsu: Mag. Acc.+#
            new(1112, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 269: {WTR} Ninjutsu: Enmity+#
            new(1112, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 270: {WTR} Ninjutsu: Mag. Acc.+#
            new(1113, 29, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }), // 271: {LIT} Ninjutsu: Enmity+#
            new(1113, 24, new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }), // 272: {LIT} Ninjutsu: Mag. Acc.+#
            new(1114, 29, new byte[] { 1, 1, 2, 2, 3, 4, 5, 7, 7, 7, 7, 7, 7, 7, 7, 7 }), // 273: {DKN} Ninjutsu: Enmity+#
            new(1114, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 274: {DKN} Ninjutsu: Mag. Acc.+#
            new(1115, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 275: Blue magic {FIR}: Mag. Acc.+#
            new(1115, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 276: Blue magic {FIR}: "Mag. Atk. Bns."+#
            new(1116, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 277: Blue magic {ICE}: Mag. Acc.+#
            new(1116, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 278: Blue magic {ICE}: "Mag. Atk. Bns."+#
            new(1117, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 279: Blue magic {WND}: Mag. Acc.+#
            new(1117, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 280: Blue magic {WND}: "Mag. Atk. Bns."+#
            new(1118, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 281: Blue magic {ERT}: Mag. Acc.+#
            new(1118, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 282: Blue magic {ERT}: "Mag. Atk. Bns."+#
            new(1119, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 283: Blue magic {LTG}: Mag. Acc.+#
            new(1119, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 284: Blue magic {LTG}: "Mag. Atk. Bns."+#
            new(1120, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 285: Blue magic {WTR}: Mag. Acc.+#
            new(1120, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 286: Blue magic {WTR}: "Mag. Atk. Bns."+#
            new(1121, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 287: Blue magic {LIT}: Mag. Acc.+#
            new(1121, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 288: Blue magic {LIT}: "Mag. Atk. Bns."+#
            new(1122, 24, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 289: Blue magic {DKN}: Mag. Acc.+#
            new(1122, 133, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 290: Blue magic {DKN}: "Mag. Atk. Bns."+#
            new(1123, 19, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 291: Phys. blue magic: Attack+#
            new(1123, 18, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 292: Phys. blue magic: Accuracy+#
            new(1128, 457, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 293: {FIR} Wthr.: Add.eff.:Disease+#
            new(1129, 458, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 294: {ICE} Wthr.: Add.eff.:Paralysis+#
            new(1130, 459, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 295: {WND} Wthr.: Add.eff.:Silence+#
            new(1131, 460, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 296: {ERT} Wthr.: Add.eff.:Slow+#
            new(1132, 461, new byte[] { 1, 1, 1, 2, 2, 3, 4, 5, 5, 5, 5, 5, 5, 5, 5, 5 }), // 297: {LTG} Wthr.: Add.eff.:Stun+#
            new(1133, 462, new byte[] { 1, 1, 1, 2, 2, 3, 4, 5, 5, 5, 5, 5, 5, 5, 5, 5 }), // 298: {WTR} Wthr.: Add.eff.:Poison+#
            new(1134, 465, new byte[] { 3, 4, 5, 6, 7, 8, 10, 12, 12, 12, 12, 12, 12, 12, 12, 12 }), // 299: {LIT} Wthr.: Add.eff.:Weakens def.+#
            new(1135, 466, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 300: {DKN} Wthr.: Add.eff.:Sleep+#
            new(1128, 449, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 301: {FIR} Wthr.: Add.eff.:{FIR} Dmg.+#
            new(1129, 450, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 302: {ICE} Wthr.: Add.eff.:{ICE} Dmg.+#
            new(1130, 451, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 303: {WND} Wthr.: Add.eff.:{WND} Dmg.+#
            new(1131, 452, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 304: {ERT} Wthr.: Add.eff.:{ERT} Dmg.+#
            new(1132, 453, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 305: {LTG} Wthr.: Add.eff.:{LTG} Dmg.+#
            new(1133, 454, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 306: {WTR} Wthr.: Add.eff.:{WTR} Dmg.+#
            new(1134, 455, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 307: {LIT} Wthr.: Add.eff.:{LIT} Dmg.+#
            new(1135, 456, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 308: {DKN} Wthr.: Add.eff.:{DKN} Dmg.+#
            new(0, 9, new byte[] { 2, 4, 6, 9, 12, 16, 20, 25, 25, 25, 25, 25, 25, 25, 25, 25 }), // 309: HP+#
            new(0, 10, new byte[] { 2, 4, 6, 8, 11, 14, 17, 20, 20, 20, 20, 20, 20, 20, 20, 20 }), // 310: MP+#
            new(0, 182, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 311: "Resist Virus"+#
            new(0, 187, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 312: "Resist Slow"+#
            new(0, 180, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 313: "Resist Silence"+#
            new(0, 178, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 314: "Resist Paralyze"+#
            new(0, 186, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 315: "Resist Gravity"+#
            new(0, 181, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 316: "Resist Petrify"+#
            new(0, 176, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 317: "Resist Sleep"+#
            new(0, 177, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 318: "Resist Poison"+#
            new(0, 185, new byte[] { 1, 1, 1, 2, 2, 3, 4, 6, 6, 6, 6, 6, 6, 6, 6, 6 }), // 319: "Resist Bind"+#
            new(1142, 332, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 320: {LIT}-aligned sklchn.: Skillchain dmg. +#%
            new(1143, 332, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 321: {DKN}-aligned sklchn.: Skillchain dmg. +#%
            new(1142, 1144, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 322: {LIT}-aligned sklchn.: Sklchn.acc.+#
            new(1143, 1144, new byte[] { 1, 1, 2, 4, 6, 9, 12, 15, 15, 15, 15, 15, 15, 15, 15, 15 }), // 323: {DKN}-aligned sklchn.: Sklchn.acc.+#
            new(1142, 1145, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 324: {LIT}-aligned sklchn.: M.B. dmg.+#%
            new(1143, 1145, new byte[] { 1, 1, 2, 3, 4, 6, 8, 10, 10, 10, 10, 10, 10, 10, 10, 10 }), // 325: {DKN}-aligned sklchn.: M.B. dmg.+#%
        };
    }
}

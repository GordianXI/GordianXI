// src/Gordian.Engine/Ui/StockUiAugmentTable.cs
using System;
using System.Collections.Generic;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// Whom an augment effect is for: the wearer, or a pet, which the item description lists after its own heading line
    /// (the strings of <c>ROM/220/58</c>: 128 "Pet:", 135 "Avatar:", 2042 "Alter Ego:", 2043 "Luopan:", 2044 "Wyvern:",
    /// 2045 "Automaton:").
    /// </summary>
    public enum StockUiAugmentTarget : byte
    {
        /// <summary>The wearer: no heading.</summary>
        Self,

        /// <summary>Any pet: 128 "Pet:".</summary>
        Pet,

        /// <summary>A summoner's avatar: 135 "Avatar:".</summary>
        Avatar,

        /// <summary>A dragoon's wyvern: 2044 "Wyvern:".</summary>
        Wyvern,

        /// <summary>A puppetmaster's automaton: 2045 "Automaton:".</summary>
        Automaton,

        /// <summary>A geomancer's luopan: 2043 "Luopan:".</summary>
        Luopan,

        /// <summary>An alter ego (Trust): 2042 "Alter Ego:".</summary>
        AlterEgo,
    }

    /// <summary>
    /// How the item description prints a standard augment's effect (#800; <see cref="StockUiAugmentTable.LayoutOf"/>, or the
    /// effect's own <see cref="StockUiAugmentEffect.Layout"/>).
    /// </summary>
    public enum StockUiAugmentLayout : byte
    {
        /// <summary>A line per augment, in slot order, never added up (Enmity, critical hit rate, damage taken).</summary>
        Line,

        /// <summary>A line in slot order, added up with the same stat of a later slot ("Store TP", skills, ability delays).</summary>
        Summed,

        /// <summary>Added up and printed together with the other joined stats, space separated (HP, STR, Accuracy).</summary>
        Joined,
    }

    /// <summary>
    /// One effect of an augment: a string of the augment string table (<c>ROM/220/58</c>, a printf format such as
    /// "Accuracy%+d" or "\"Blood Pact\" ability delay -%d") and how its value follows the augment's 5-bit value
    /// <c>v</c>: <see cref="Base"/> + <c>v</c> x <see cref="Step"/> / <see cref="Divisor"/> (integer division). A string
    /// that writes its own minus ("-%d") takes the value as a positive number. <see cref="Prefix"/>, when not 0, is a
    /// heading string of the same table printed before <see cref="Text"/> on the same line: a weapon skill's name
    /// (640-757, "Backhand Blow:") before 47 "DMG:%+d%%".
    /// <see cref="Layout"/>, when set, is where retail prints this augment's effect whatever its string: augment 69's
    /// "Rng. Acc." on a line of its own, or a pet's STR in the pet's joined line. <see cref="Ranged"/> marks the ranged
    /// weapon's DMG and Delay, which print the melee strings but add up apart and print after them (retail on LandSandBoat,
    /// 2026-12-04/05: augments 745-748 at 1 print "DMG:-34 DMG:+102"). <see cref="TextByValue"/> picks the string by the
    /// value: <see cref="Text"/> + <c>v</c> (augment 913 prints row 561 "562" at 1 and row 591 "592" at 31, so at 2 row
    /// 562 "Movement speed +8%").
    /// </summary>
    public readonly record struct StockUiAugmentEffect(ushort Text, short Base, short Step = 1, byte Divisor = 1, StockUiAugmentTarget Target = StockUiAugmentTarget.Self,
        ushort Prefix = 0, StockUiAugmentLayout? Layout = null, bool Ranged = false, bool TextByValue = false)
    {
        /// <summary>Whether the effect prints its string as it stands, with no number (Base and Step 0: a placeholder, 'Enhances "Mighty Strikes" effect').</summary>
        public bool IsFixed => Base == 0 && Step == 0;

        /// <summary>The effect's value for the augment's 5-bit value <paramref name="v"/>.</summary>
        public int ValueAt(int v) => Base + v * Step / Math.Max((int)Divisor, 1);

        /// <summary>The effect as it prints at the augment's 5-bit value <paramref name="v"/>: its string picked by the value when <see cref="TextByValue"/>.</summary>
        public StockUiAugmentEffect At(int v) => TextByValue ? this with { Text = (ushort)(Text + v), TextByValue = false } : this;
    }

    /// <summary>
    /// The standard augments (augment kind 2: the five 16-bit slots after the kind bytes, an 11-bit augment id and a
    /// 5-bit value; four slots and a trial number on a Magian trial item) by augment id: the effects each prints.
    /// </summary>
    public static partial class StockUiAugmentTable
    {
        /// <summary>The effects of standard augment <paramref name="id"/>, empty for an id the table does not know.</summary>
        public static ReadOnlySpan<StockUiAugmentEffect> EffectsOf(ushort id) =>
            Standard.TryGetValue(id, out var effects) ? effects : ReadOnlySpan<StockUiAugmentEffect>.Empty;

        /// <summary>
        /// How the description prints an effect on the wearer that uses string <paramref name="row"/>, when the effect does
        /// not say (<see cref="StockUiAugmentEffect.Layout"/>): joined for the joined stats
        /// (<see cref="StockUiAugments.JoinedOrder"/>), summed for the strings from 128 on (the traits, skills, ability delays
        /// and the rest), a line per augment below that (retail on LandSandBoat, 2026-12-04/05).
        /// </summary>
        public static StockUiAugmentLayout LayoutOf(ushort row) =>
            Array.IndexOf(StockUiAugments.JoinedOrder, row) >= 0 ? StockUiAugmentLayout.Joined
            : row >= FirstSummedRow ? StockUiAugmentLayout.Summed
            : StockUiAugmentLayout.Line;

        /// <summary>The first string whose stat is summed rather than printed a line per augment.</summary>
        public const ushort FirstSummedRow = 128;

        /// <summary>
        /// The order a pet augment's line takes under its heading, whatever its slot: its string's row
        /// (<paramref name="row"/>, its first effect's), or for an augment of two stats the row of the two-stat string
        /// <see cref="PetOrder"/> gives it. Retail on LandSandBoat (2026-12-04/05 sweep, four augments a knife at 1 and 31):
        /// Evasion 98, DEF 99, Mag. Acc. 100, then Attack and Rng. Atk. 97; Critical hit rate 102 ... Enmity 104, then
        /// "Mag. Atk. Bns." 101; Haste 111, Damage taken 112, then "Double Attack" and Critical hit rate 109, then "Regen"
        /// 110; Magic dmg. taken 127, then 125 (98 "Mag. Acc.%+d/Mag. Dmg.%+d"), then Magic Damage 126.
        /// </summary>
        public static int PetOrderOf(ushort id, ushort row) => PetOrder.TryGetValue(id, out int order) ? order : row;

        /// <summary>
        /// The pet augments of two stats that sort as a two-stat string (129 "Accuracy%+d Ranged Acc.%+d" ... 132
        /// "\"Double Atk.\"%+d%% Crit. hit %+d%%") though they print the two stats' own strings: 96 and 106 as 129, 97 and
        /// 107 as 130, 108 as 131 (after 107, before 109), 109 as 132 (after Damage taken 55, before "Regen" 137).
        /// </summary>
        private static readonly Dictionary<ushort, int> PetOrder = new()
        {
            [96] = 129, [106] = 129, [97] = 130, [107] = 130, [108] = 131, [109] = 132,
        };
    }
}

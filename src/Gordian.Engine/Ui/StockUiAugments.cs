// src/Gordian.Engine/Ui/StockUiAugments.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;

namespace Gordian.Engine.Ui
{
    /// <summary>One line of an item description page: its text and whether it is drawn in the augment colour.</summary>
    public readonly record struct StockUiDescriptionLine(string Text, bool Augment = false);

    /// <summary>
    /// What an item's extra data adds to its description (#800): the lines of its augment page, which follows the
    /// description's own pages, and a footer for the first page (a rank, a craftsmanship, a serial number).
    /// <see cref="FooterHighlighted"/> draws the footer in the highlight colour (a bundle at its top rank);
    /// <see cref="Unknown"/> counts the augment ids, mezzotint indices or bundle indices no table knows (they print nothing).
    /// </summary>
    public sealed record StockUiAugmentText(IReadOnlyList<StockUiDescriptionLine> Lines, string Footer, bool FooterHighlighted = false, int Unknown = 0)
    {
        /// <summary>Nothing to add.</summary>
        public static readonly StockUiAugmentText None = new(Array.Empty<StockUiDescriptionLine>(), string.Empty);
    }

    /// <summary>
    /// Turns an item's 24 bytes of extra data into the augment text retail's item description shows (#800), for every
    /// augment system: standard augments and Magian trials, mezzotint (Delve, Geas Fete), bundled augments (Odyssey,
    /// Dynamis-Divergence necks), serial numbers, crafting shields and evoliths. The extra data layouts are LandSandBoat's
    /// <c>Exdata</c> structs (https://github.com/LandSandBoat/server/tree/base/src/map/items/exdata); the strings are the
    /// augment string table, <c>ROM/220/58</c> (<see cref="Strings"/>); the layout was read off the retail client on
    /// LandSandBoat (Ashita, 2026-12-04; docs/ui/stock-ui.md, "Augments").
    /// </summary>
    public static class StockUiAugments
    {
        /// <summary>The augment string table's rows (<c>ROM/220/58</c>, <see cref="DMsgCategory.AugmentStrings"/>), set by the HUD; null prints no augments.</summary>
        public static Func<int, string?>? Strings { get; set; }

        /// <summary>The bundled augment table (<c>ROM/118/114</c>), set by the HUD; null prints no bundled augments.</summary>
        public static Func<AugmentBundleTable?>? Bundles { get; set; }

        /// <summary>The Evolith item, whose extra data is one evolith augment (LandSandBoat <c>Exdata::Evolith</c>).</summary>
        public const ushort EvolithItemId = 2783;

        /// <summary>Augment kind 2 (byte 0): standard augments and the formats its sub-kind (byte 1) selects.</summary>
        public const byte KindAugments = 2;

        /// <summary>Augment kind 3: one bundle index and a rank.</summary>
        public const byte KindBundled = 3;

        /// <summary>Sub-kind flags (LandSandBoat <c>Exdata::AugmentSubKindFlags</c>).</summary>
        public const byte SubCraftingShield = 0x08, SubSerialized = 0x10, SubMezzotint = 0x20, SubTrial = 0x40;

        /// <summary>Strings of the augment table the layouts use.</summary>
        internal const ushort PetHeading = 128, AvatarHeading = 135, AlterEgoHeading = 2042, LuopanHeading = 2043, WyvernHeading = 2044,
            AutomatonHeading = 2045, MainHandHeading = 1312, DmgPercent = 47, CraftsmanshipHeading = 1949, SuccessRate = 1998,
            Slash = 1999, SignedValue = 2000, FirstAttributeName = 2002, AllAttributes = 2009, TrialNumber = 2047, LockedEffect = 1023;

        /// <summary>
        /// The stats the description adds up across a standard item's augments and prints together, space separated and
        /// wrapped at the window's width, in this order: DMG, Delay, Delay %, HP, MP, STR ... CHR, the eight resistances,
        /// Accuracy, Attack, Rng. Acc., Rng. Atk., Evasion, DEF, Mag. Acc., Mag. Evasion and Haste; a ranged weapon's DMG
        /// and Delay print the same strings after the melee ones (<see cref="StockUiAugmentEffect.Ranged"/>). Retail on
        /// LandSandBoat (2026-12-04/05): HP 1 v1, HP 1 v2 and HP+MP 17 v1 print "HP+7 MP+2"; STR, Fire and Accuracy print
        /// "HP+2 STR+2 [fire]+2 Accuracy+2"; 745-748 at 1 "DMG:-34 DMG:+102", 749-752 "DMG:+62 Delay:+2", 757-760
        /// "Delay:-198 Delay:+2", 765-768 "Delay:-198 [fire]+2"; a stat that adds up to 0 is left out. PROVISIONAL: DMG and
        /// Delay first, as an item's own description starts "DMG:4 Delay:195"; the sweep only puts them before the
        /// resistances and "Exp. Point", and Haste last.
        /// </summary>
        internal static readonly ushort[] JoinedOrder = { 30, 46, 31, 9, 10, 11, 12, 13, 14, 15, 16, 17, 1, 2, 3, 4, 5, 6, 7, 8, 18, 19, 20, 21, 22, 23, 24, 25, 32 };

        /// <summary>The craftsmanship that fills each crafting shield stage (1 Aspis ... 4 Shield; LandSandBoat <c>xi.escutcheon.stage</c>).</summary>
        private static readonly int[] CraftsmanshipCaps = { 0, 3000, 5000, 10000, 30000 };

        /// <summary>The top rank of each bundled rank tier (LandSandBoat <c>Exdata::AugmentBundle.MaxRankTier</c>).</summary>
        private static readonly int[] BundleTopRanks = { 15, 20, 25, 30 };

        /// <summary>
        /// The augment text of <paramref name="record"/> with extra data <paramref name="extData"/>, wrapped to the
        /// description's text width by <paramref name="measure"/>, from <paramref name="strings"/> and
        /// <paramref name="bundles"/> (<see cref="Strings"/> and <see cref="Bundles"/> when not given);
        /// <see cref="StockUiAugmentText.None"/> when it has none or the string table is missing.
        /// </summary>
        public static StockUiAugmentText Describe(ItemRecord record, ReadOnlySpan<byte> extData, Func<string, float>? measure = null,
            Func<int, string?>? strings = null, AugmentBundleTable? bundles = null)
        {
            ArgumentNullException.ThrowIfNull(record);
            strings ??= Strings;
            if (strings == null || extData.Length < 4) return StockUiAugmentText.None;
            measure ??= StockUiItemDescription.FontMeasure ?? StockUiItemDescription.DefaultMeasure;
            var text = new Text(strings, measure, bundles ?? Bundles?.Invoke());
            if (record.ItemId == EvolithItemId) return Evolith(text, extData);
            if (!StockUiItems.IsEquipment(record)) return StockUiAugmentText.None;
            byte sub = extData[1];
            return extData[0] switch
            {
                KindBundled => Bundled(text, extData),
                KindAugments when (sub & SubMezzotint) != 0 => Mezzotint(text, extData),
                KindAugments when (sub & SubSerialized) != 0 => Serialized(extData),
                KindAugments when (sub & SubCraftingShield) != 0 => CraftingShield(text, extData),
                KindAugments => Standard(text, extData, trial: (sub & SubTrial) != 0),
                _ => StockUiAugmentText.None,
            };
        }

        /// <summary>
        /// Standard augments (five slots of an 11-bit id and a 5-bit value from byte 2) or a Magian trial item (four slots
        /// and a 15-bit trial number with a completed bit at byte 10). Retail on LandSandBoat (2026-12-04/05, about 500
        /// items and every augment id swept four a knife at 1 and 31) prints the wearer's effects in two parts: the joined
        /// stats (<see cref="StockUiAugmentTable.LayoutOf"/>), added up across augments and printed together in
        /// <see cref="JoinedOrder"/>; then every other effect, a line each: the augments from id 128 on first, by id, an
        /// augment's lines together (961-964 each print "Affinity: Magic Accuracy" and "Affinity: Recast time" side by side;
        /// "Store TP" (142) comes before "Counter" (145), Hand-to-Hand skill and "Blood Pact" delay whatever the slots, and
        /// before Enmity (39) in either slot), then the ids below 128 in slot order (crit, Enmity in the order of their
        /// slots; 41-44 print crit, enemy crit, "Charm", then 44's "Store TP"). A summed stat (<see cref="StockUiAugmentTable.LayoutOf"/>:
        /// "Store TP", Cap. Point) adds into its first line ("Store TP"+2 and +3 print "Store TP"+5); a line stat (Enmity,
        /// damage taken) is never added up (Enmity+2 and Enmity+3 both show); only the last additional effect shows (retail
        /// sweep and probes, 2026-12-04/05). Then each pet's heading and its lines: its joined stats ("Pet: STR+2 DEX+2 VIT+2 CHR-2" from 1805-1808),
        /// then a line per augment, its effects joined, sorted by <see cref="StockUiAugmentTable.PetOrderOf"/>; the heading
        /// and line together when there is one line ("Pet: Accuracy+2 Rng. Acc.+2"), the heading alone for an augment with
        /// no text (1807-1823). An open trial ends with "[Trial N]" in the plain colour; a completed one shows no trial line.
        /// </summary>
        private static StockUiAugmentText Standard(Text text, ReadOnlySpan<byte> ext, bool trial)
        {
            int slots = trial ? 4 : 5;
            var joined = new List<Summed>();
            var others = new List<Summed>();
            var pets = new List<PetLine>();
            var petJoined = new Dictionary<StockUiAugmentTarget, List<Summed>>();
            var petTargets = new HashSet<StockUiAugmentTarget>();
            int unknown = 0;
            for (int s = 0; s < slots && 3 + s * 2 < ext.Length; s++)
            {
                ushort word = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(2 + s * 2, 2));
                ushort id = (ushort)(word & 0x7FF);
                if (id == 0) continue;
                var effects = StockUiAugmentTable.EffectsOf(id);
                if (effects.IsEmpty)
                {
                    unknown++;
                    continue;
                }
                int order = StockUiAugmentTable.PetOrderOf(id, effects[0].Text);
                var petParts = new List<string>();
                var petTarget = StockUiAugmentTarget.Self;
                foreach (var entry in effects)
                {
                    var effect = entry.At(word >> 11);
                    int value = effect.ValueAt(word >> 11);
                    bool fixedText = effect.IsFixed;
                    if (effect.Target != StockUiAugmentTarget.Self)
                    {
                        petTarget = effect.Target;
                        petTargets.Add(effect.Target);
                        if (effect.Layout == StockUiAugmentLayout.Joined)
                        {
                            if (!petJoined.TryGetValue(effect.Target, out var stats)) petJoined[effect.Target] = stats = new List<Summed>();
                            AddUp(stats, effect, value, fixedText);
                        }
                        else if (!fixedText && value == 0) continue;
                        else if (text.Effect(effect, value, fixedText) is not { Length: > 0 } part) continue;
                        else if (effect.Layout == StockUiAugmentLayout.Line) pets.Add(new PetLine(effect.Target, order, part));
                        else petParts.Add(part);
                        continue;
                    }
                    var layout = effect.Layout ?? StockUiAugmentTable.LayoutOf(effect.Text);
                    if (layout == StockUiAugmentLayout.Joined)
                    {
                        AddUp(joined, effect, value, fixedText);
                        continue;
                    }
                    if (IsAdditionalEffect(effect.Text)) others.RemoveAll(o => IsAdditionalEffect(o.Key.Text));
                    // Augments from id 128 on print first, by id; the ids below 128 after them, in slot order.
                    int place = id >= FirstSortedAugment ? id : FirstSortedAugment * 16 + s;
                    if (layout == StockUiAugmentLayout.Summed) AddUp(others, effect, value, fixedText, place);
                    else others.Add(new Summed(Key(effect), value, fixedText, place));
                }
                if (petParts.Count > 0) pets.Add(new PetLine(petTarget, order, string.Join(' ', petParts)));
            }

            var lines = new List<StockUiDescriptionLine>();
            AddJoined(text, lines, JoinedTexts(text, joined));
            foreach (var other in others.OrderBy(o => o.Order))
            {
                if (other.Shown) AddWrapped(text, lines, text.Effect(other.Key, other.Value, other.Fixed));
            }
            for (var target = StockUiAugmentTarget.Pet; target <= StockUiAugmentTarget.AlterEgo; target++)
            {
                if (!petTargets.Contains(target)) continue;
                var own = new List<string>();
                if (petJoined.TryGetValue(target, out var sums) && JoinedTexts(text, sums) is { Count: > 0 } stats) own.Add(string.Join(' ', stats));
                // A stable sort: an augment's own lines keep their order (108: "Mag. Acc." then "Mag. Atk. Bns.").
                foreach (var pet in pets.Where(p => p.Target == target).OrderBy(p => p.Order)) own.Add(pet.Text);
                if (own.Count == 1)
                {
                    AddWrapped(text, lines, text.Row(HeadingOf(target)) + " " + own[0]);
                    continue;
                }
                lines.Add(new StockUiDescriptionLine(text.Row(HeadingOf(target)), true));
                foreach (string line in own) AddWrapped(text, lines, line);
            }
            if (trial && ext.Length >= 12)
            {
                ushort word = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(10, 2));
                if ((word & 0x8000) == 0 && (word & 0x7FFF) != 0) lines.Add(new StockUiDescriptionLine(text.Format(TrialNumber, word & 0x7FFF)));
            }
            return new StockUiAugmentText(lines, string.Empty, Unknown: unknown);
        }

        /// <summary>
        /// The joined stats' texts in <see cref="JoinedOrder"/>, a ranged stat after the melee one of the same string, then
        /// any joined only by its augment (<see cref="StockUiAugmentEffect.Layout"/>: 73's "Exp. Point", after "DMG:" in
        /// retail) in slot order; a stat that adds up to 0 is left out.
        /// </summary>
        private static List<string> JoinedTexts(Text text, List<Summed> sums)
        {
            var parts = new List<string>();
            foreach (ushort row in JoinedOrder)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    foreach (var sum in sums)
                    {
                        if (sum.Shown && sum.Key.Text == row && sum.Key.Ranged == (pass == 1)) parts.Add(text.Effect(sum.Key, sum.Value, sum.Fixed));
                    }
                }
            }
            foreach (var sum in sums)
            {
                if (sum.Shown && Array.IndexOf(JoinedOrder, sum.Key.Text) < 0) parts.Add(text.Effect(sum.Key, sum.Value, sum.Fixed));
            }
            return parts;
        }

        /// <summary>Adds an effect's value into the stat it shares a key with, or a new stat; a fixed string is never added into another.</summary>
        private static void AddUp(List<Summed> sums, StockUiAugmentEffect effect, int value, bool fixedText, int order = 0)
        {
            var key = Key(effect);
            int at = fixedText ? -1 : sums.FindIndex(e => e.Key == key && !e.Fixed);
            if (at < 0) sums.Add(new Summed(key, value, fixedText, order));
            else sums[at] = sums[at] with { Value = sums[at].Value + value };
        }

        /// <summary>An effect with its value taken out: what two effects of the same stat share.</summary>
        private static StockUiAugmentEffect Key(StockUiAugmentEffect effect) => effect with { Base = 0, Step = 0, Divisor = 1 };

        /// <summary>The first augment id that prints sorted by id rather than in its slot's place.</summary>
        private const int FirstSortedAugment = 128;

        /// <summary>The additional effect strings (449-473, "Add.eff.:Paralysis%+d"), of which an item shows one.</summary>
        private static bool IsAdditionalEffect(ushort row) => row is >= 449 and <= 473;

        /// <summary>A stat's total over the item's augments; a fixed string (no number) always shows, a stat adding up to 0 does not.</summary>
        private readonly record struct Summed(StockUiAugmentEffect Key, int Value, bool Fixed, int Order = 0)
        {
            public bool Shown => Fixed || Value != 0;
        }

        /// <summary>A line under a pet's heading and the order it takes there.</summary>
        private readonly record struct PetLine(StockUiAugmentTarget Target, int Order, string Text);

        /// <summary>
        /// Mezzotint (sub-kind 0x20): a byte of path (bits 0-1, A-D) and rank (bits 2-6), u16 reinforcement points at 4,
        /// three slots of a lookup-table index and a value from 6. Each slot prints "[n]" and its effects; the footer is
        /// "&lt;Type:B/Rank:10/RP:60&gt;", the points left to the next rank (retail, 2026-12-04: rank 10 with 500 points).
        /// </summary>
        private static StockUiAugmentText Mezzotint(Text text, ReadOnlySpan<byte> ext)
        {
            if (ext.Length < 12) return StockUiAugmentText.None;
            int type = ext[2] & 0x03, rank = (ext[2] >> 2) & 0x1F, points = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(4, 2));
            var lines = new List<StockUiDescriptionLine>();
            int unknown = 0;
            for (int s = 0; s < 3; s++)
            {
                byte index = ext[6 + s * 2];
                int v = ext[7 + s * 2];
                var effects = StockUiMezzotintTable.EffectsOf(index);
                if (index == 0) continue;
                if (effects.IsEmpty)
                {
                    unknown++;
                    continue;
                }
                var parts = new List<string>(effects.Length);
                foreach (var effect in effects) parts.Add(text.Scoped(effect, effect.ValueAt(v)));
                AddWrapped(text, lines, Number(s + 1) + string.Join(' ', parts));
            }
            // Mezzotint ranks follow curve A (LandSandBoat's rpCurves.MEZZOTINT is a copy of it; retail: rank 10 at 500 shows RP:60).
            var curve = text.Bundles?.CurveA;
            int next = curve is { Count: > 0 } ? Math.Max(0, curve[Math.Clamp(rank, 0, curve.Count - 1)] - points) : 0;
            return new StockUiAugmentText(lines, Invariant($"<Type:{(char)('A' + type)}/Rank:{rank}/RP:{next}>"), Unknown: unknown);
        }

        /// <summary>
        /// Bundled augments (kind 3): at 4 a u32 of path (bits 0-1), accumulated points (2-17), rank (18-22), top rank
        /// tier (23-24) and curve (26-27), and at 8 the bundle index (<see cref="AugmentBundleTable"/>). The effects print
        /// numbered at the item's rank, under "Main hand:" when the bundle says so; the footer is
        /// "&lt;Type:C/Rank:18[25]/NextRP:23850&gt;", highlighted once the rank reaches the top (retail, 2026-12-04).
        /// </summary>
        private static StockUiAugmentText Bundled(Text text, ReadOnlySpan<byte> ext)
        {
            if (ext.Length < 12 || text.Bundles is not { } table) return StockUiAugmentText.None;
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(ext.Slice(4, 4));
            int type = (int)(bits & 0x3), points = (int)((bits >> 2) & 0xFFFF), rank = (int)((bits >> 18) & 0x1F);
            int top = BundleTopRanks[(bits >> 23) & 0x3];
            var curve = ((bits >> 26) & 0x3) == 1 ? table.CurveB : table.CurveA;
            var lines = new List<StockUiDescriptionLine>();
            var bundle = table.Bundle(BinaryPrimitives.ReadUInt32LittleEndian(ext.Slice(8, 4)));
            if (bundle != null)
            {
                if (bundle.MainHand) lines.Add(new StockUiDescriptionLine(text.Row(MainHandHeading), true));
                for (int i = 0; i < bundle.Effects.Count; i++) AddWrapped(text, lines, Number(i + 1) + BundleEffect(text, bundle.Effects[i], rank));
            }
            int next = rank >= top || curve.Count == 0 ? 0 : Math.Max(0, curve[Math.Clamp(rank, 0, curve.Count - 1)] - points);
            return new StockUiAugmentText(lines, Invariant($"<Type:{(char)('A' + type)}/Rank:{rank}[{top}]/NextRP:{next}>"), rank >= top, bundle == null ? 1 : 0);
        }

        /// <summary>
        /// One bundled effect at <paramref name="rank"/>: a string of the table, or a code (LandSandBoat
        /// <c>xi.augment.parametric</c>) that takes the record's parameter: 2049-2056 a mask of stats from a group, all
        /// given the value; 2064-2069 a pet's heading before the string the parameter names; 2076 the weapon skill name
        /// the parameter names (640-757) and "DMG:+n%"; 4096 "All Attr.+n". Retail (2026-12-04): "Accuracy+20 Rng. Acc.+20 Mag. Acc.+20",
        /// "STR/DEX+10", "Pet: Damage taken -10%", "Avatar: All Attr.+15", "\"Final Heaven\": DMG:+20%".
        /// </summary>
        private static string BundleEffect(Text text, AugmentBundleEffect effect, int rank)
        {
            int value = effect.ValueAt(rank);
            // An effect the item's rank has not reached yet (worth 0) prints the table's dashes: the Nyame helm at rank 10
            // shows "[3]----------------" for an Accuracy / Mag. Acc. effect that starts at rank 11 (retail, 2026-12-05).
            return value == 0 ? text.Row(LockedEffect) : Parametric(text, effect.Text, effect.Parameter, value);
        }

        /// <summary>
        /// The text of bundled string <paramref name="code"/> with <paramref name="parameter"/> at <paramref name="value"/>:
        /// a row of the table as it stands, or one of the parametric codes (<see cref="BundleEffect"/>).
        /// </summary>
        private static string Parametric(Text text, ushort code, ushort parameter, int value)
        {
            if (code == AllAttributesCode) return text.Row(AllAttributes) + text.Format(SignedValue, value);
            if (code < AugmentBundleTable.FirstParametric) return text.Format(code, value);
            if (code == StatComboCode)
            {
                if ((parameter & 0x7F) == 0x7F) return text.Row(AllAttributes) + text.Format(SignedValue, value);
                var names = new List<string>();
                for (int bit = 0; bit < 7; bit++) if ((parameter & (1 << bit)) != 0) names.Add(text.Row(FirstAttributeName + bit));
                return string.Join(text.Row(Slash), names) + text.Format(SignedValue, value);
            }
            if (code >= BaseStatsCode && code <= MagicCode)
            {
                var rows = MaskGroups[code - BaseStatsCode];
                var parts = new List<string>();
                for (int bit = 0; bit < rows.Length; bit++) if ((parameter & (1 << bit)) != 0) parts.Add(text.Format(rows[bit], value));
                return string.Join(' ', parts);
            }
            if (code >= PetCode && code <= AlterEgoCode)
            {
                return text.Row(HeadingOf(ParametricTargets[code - PetCode])) + " " + Parametric(text, parameter, 0, value);
            }
            if (code == WeaponSkillCode) return text.Row(parameter) + " " + text.Format(DmgPercent, value);
            return string.Empty;
        }

        private const ushort BaseStatsCode = 2049, StatComboCode = 2050, MagicCode = 2056, PetCode = 2064, AlterEgoCode = 2069, WeaponSkillCode = 2076, AllAttributesCode = 4096;

        /// <summary>Whom the pet codes 2064-2069 scope: Pet, Wyvern, Avatar, Automaton, Luopan, Alter Ego.</summary>
        private static readonly StockUiAugmentTarget[] ParametricTargets =
        {
            StockUiAugmentTarget.Pet, StockUiAugmentTarget.Wyvern, StockUiAugmentTarget.Avatar, StockUiAugmentTarget.Automaton,
            StockUiAugmentTarget.Luopan, StockUiAugmentTarget.AlterEgo,
        };

        /// <summary>
        /// The strings of the mask codes 2049-2056 by bit (LandSandBoat <c>xi.augment.parametric</c> names the stats; the
        /// rows are the augment table's): base stats HP, MP, STR ... CHR; 2050 is the slash form (<see cref="Parametric"/>);
        /// elements; Accuracy, Rng. Acc., Mag. Acc.; Attack, Rng. Atk., Mag. Atk. Bns., Magic Damage; DEF, Mag. Def. Bns.,
        /// Evasion, Mag. Evasion; Accuracy, Rng. Acc., Attack, Mag. Atk. Bns., DEF; Mag. Acc., Mag. Atk. Bns., Magic Damage,
        /// Mag. Def. Bns., Mag. Evasion.
        /// </summary>
        private static readonly ushort[][] MaskGroups =
        {
            new ushort[] { 9, 10, 11, 12, 13, 14, 15, 16, 17 },
            new ushort[] { 11, 12, 13, 14, 15, 16, 17 },
            new ushort[] { 1, 2, 3, 4, 5, 6, 7, 8 },
            new ushort[] { 18, 20, 24 },
            new ushort[] { 19, 21, 133, 362 },
            new ushort[] { 23, 134, 22, 25 },
            new ushort[] { 18, 20, 19, 133, 23 },
            new ushort[] { 24, 133, 362, 134, 25 },
        };

        /// <summary>
        /// Serial numbers (sub-kind 0x10; Lu Shang's and Ebisu's +1 rods): a server index at 4 and a u16 number at 6. No
        /// augment page; the footer is "&lt;5 No. 00500&gt;" (retail, 2026-12-04, server 5 number 500).
        /// </summary>
        private static StockUiAugmentText Serialized(ReadOnlySpan<byte> ext) =>
            ext.Length < 8 ? StockUiAugmentText.None
            : new StockUiAugmentText(Array.Empty<StockUiDescriptionLine>(), Invariant($"<{ext[4]} No. {BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(6, 2)):D5}>"));

        /// <summary>
        /// Crafting shields (sub-kind 0x08): status at 4 (0: no craftsmanship yet, nothing shown), the bonus objective at 5,
        /// u16 craftsmanship at 6, and at 8 a u32 of stage (bits 0-3, 1 Aspis ... 4 Shield) and the Scutum's success rate
        /// penalty (bits 4-19). The footer is "&lt;Craftsmanship: 46.66%&gt;", the share of the stage's cap cut (not rounded) to
        /// two places; the page shows the success rate when it is below 0 (<see cref="SuccessRate"/>), then the bonus
        /// objective under "For craftsmanship upgrade:" (retail, 2026-12-04).
        /// </summary>
        private static StockUiAugmentText CraftingShield(Text text, ReadOnlySpan<byte> ext)
        {
            if (ext.Length < 12 || ext[4] == 0) return StockUiAugmentText.None;
            int craftsmanship = BinaryPrimitives.ReadUInt16LittleEndian(ext.Slice(6, 2));
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(ext.Slice(8, 4));
            int stage = (int)(bits & 0xF), penalty = (int)((bits >> 4) & 0xFFFF);
            var lines = new List<StockUiDescriptionLine>();
            int rate = ShieldSuccessRate(stage, craftsmanship, penalty);
            if (rate < 0) lines.Add(new StockUiDescriptionLine(text.Format(SuccessRate, rate), true));
            if (ext[5] != 0)
            {
                lines.Add(new StockUiDescriptionLine(text.Row(CraftsmanshipHeading), true));
                lines.Add(new StockUiDescriptionLine(text.Row(CraftsmanshipHeading + ext[5]), true));
            }
            int cap = stage > 0 && stage < CraftsmanshipCaps.Length ? CraftsmanshipCaps[stage] : 0;
            if (cap == 0) return new StockUiAugmentText(lines, string.Empty);
            long hundredths = (long)craftsmanship * 10000 / cap;
            return new StockUiAugmentText(lines, Invariant($"<Craftsmanship: {hundredths / 100}.{hundredths % 100:D2}%>"));
        }

        /// <summary>
        /// The success rate a crafting shield's page shows (retail on LandSandBoat, 2026-12-04, 30 samples): an Aspis starts
        /// at -30 and gains 1 per 100 craftsmanship (0: -30, 300: -27, 1000: -20, 2000: -10, 2500: -5, 3000: none); an Ecu
        /// starts at 0 and loses 1 per 300, down to -15 (250: none, 400: -1, 1000: -3, 3000: -10, 4500 and 5000: -15); a
        /// Scutum's is its penalty field, (penalty - 128) / 3, down to -30 (0: -30, 50: -26, 128 and 140: none); a Shield
        /// has none.
        /// </summary>
        internal static int ShieldSuccessRate(int stage, int craftsmanship, int penalty) => stage switch
        {
            1 => Math.Min(0, -30 + craftsmanship / 100),
            2 => -Math.Min(15, craftsmanship / 300),
            3 => Math.Max(-30, (penalty - 128) / 3),
            _ => 0,
        };

        /// <summary>
        /// An Evolith (item 2783): a u32 of augment (bits 0-9, <see cref="StockUiEvolithTable"/>), shape (10-13), element
        /// (14-16) and bonus tier (17-20). The page prints the heading and the stat at the tier in the augment colour ("Vs.
        /// dragons: Rng. Acc.+5", text cores (255, 255, 214));
        /// the footer the element's icon, the shape and the tier plus one ("&lt;[fire][shape]4&gt;"; retail, 2026-12-04).
        /// </summary>
        private static StockUiAugmentText Evolith(Text text, ReadOnlySpan<byte> ext)
        {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(ext);
            ushort augment = (ushort)(bits & 0x3FF);
            int shape = (int)((bits >> 10) & 0xF), element = (int)((bits >> 14) & 0x7), bonus = (int)((bits >> 17) & 0xF);
            // Shape 0 is an evolith with nothing on it: retail shows no page and no footer (augment 1, shape 0, bonus 0).
            if (shape == 0 || augment == 0 || !StockUiEvolithTable.TryGet(augment, out var entry)) return StockUiAugmentText.None;
            string stat = text.Format(entry.Suffix, entry.ValueAt(bonus));
            string line = entry.Prefix != 0 ? text.Row(entry.Prefix) + " " + stat : stat;
            var lines = new List<StockUiDescriptionLine>();
            AddWrapped(text, lines, line);
            string footer = "<" + ElementGlyphs.IconChar(element) + EvolithShape(shape) + Number(bonus + 1, bracket: false) + ">";
            return new StockUiAugmentText(lines, footer);
        }

        /// <summary>
        /// The evolith shapes (LandSandBoat <c>xi.evolith.shape</c>), which the Evolith's footer writes as the font's symbols:
        /// 1 ▼, 2 ◆, 3 ★, 4 △, 5 □, 6 ○, 7 ▽, 8 ◇, 9 ☆, 10 ▲, 11 ■, 12 ●, 13 ◎ (retail, 2026-12-04: shape 1 "▼", 5 "□").
        /// </summary>
        private const string EvolithShapes = "\0▼◆★△□○▽◇☆▲■●◎";

        /// <summary>The symbol of evolith shape <paramref name="shape"/>, empty for a shape the client has none for.</summary>
        private static string EvolithShape(int shape) => shape > 0 && shape < EvolithShapes.Length ? EvolithShapes[shape].ToString() : string.Empty;

        private static ushort HeadingOf(StockUiAugmentTarget target) => target switch
        {
            StockUiAugmentTarget.Avatar => AvatarHeading,
            StockUiAugmentTarget.Wyvern => WyvernHeading,
            StockUiAugmentTarget.Automaton => AutomatonHeading,
            StockUiAugmentTarget.Luopan => LuopanHeading,
            StockUiAugmentTarget.AlterEgo => AlterEgoHeading,
            _ => PetHeading,
        };

        /// <summary>
        /// The joined stats, wrapped between stats (retail breaks "Accuracy+2 Attack+2 Rng. Acc.+2" before "Rng. Atk.+2"),
        /// measured as retail measures them (<see cref="WrapWidth"/>).
        /// </summary>
        private static void AddJoined(Text text, List<StockUiDescriptionLine> lines, List<string> parts)
        {
            string line = string.Empty;
            foreach (string part in parts)
            {
                string candidate = line.Length == 0 ? part : line + " " + part;
                if (line.Length > 0 && WrapWidth(text.Measure, candidate) > StockUiItemDescription.TextWidth)
                {
                    lines.Add(new StockUiDescriptionLine(line, true));
                    line = part;
                }
                else
                {
                    line = candidate;
                }
            }
            if (line.Length > 0) lines.Add(new StockUiDescriptionLine(line, true));
        }

        /// <summary>One effect's text, wrapped between words when it is wider than the window ("[1]Sword enhancement spell damage", "+360%").</summary>
        private static void AddWrapped(Text text, List<StockUiDescriptionLine> lines, string line)
        {
            var measure = text.Measure;
            foreach (string part in StockUiTextLayout.Wrap(line, s => WrapWidth(measure, s), StockUiItemDescription.TextWidth)) lines.Add(new StockUiDescriptionLine(part, true));
        }

        private static string Number(int n, bool bracket = true) => bracket ? Invariant($"[{n}]") : n.ToString(CultureInfo.InvariantCulture);

        private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

        /// <summary>The string table and the font measure one description is laid out with.</summary>
        private readonly struct Text
        {
            private readonly Func<int, string?> _rows;

            public Text(Func<int, string?> rows, Func<string, float> measure, AugmentBundleTable? bundles)
            {
                _rows = rows;
                Measure = measure;
                Bundles = bundles;
            }

            public Func<string, float> Measure { get; }

            /// <summary>The bundled augment table (its curves also give mezzotint's points), null without it.</summary>
            public AugmentBundleTable? Bundles { get; }

            /// <summary>Row <paramref name="row"/> as it prints: element tokens as icons, the trailing space trimmed.</summary>
            public string Row(int row) => Icons(_rows(row) ?? string.Empty).TrimEnd();

            /// <summary>Row <paramref name="row"/> with every <c>%d</c> / <c>%+d</c> filled in with <paramref name="value"/>.</summary>
            public string Format(int row, int value) => Fill(Row(row), value);

            /// <summary>A standard effect: its prefix (a weapon skill's name) before it, then its string with the value.</summary>
            public string Effect(StockUiAugmentEffect effect, int value, bool fixedText = false)
            {
                string body = fixedText ? Fill(Row(effect.Text), 0) : Format(effect.Text, value);
                return effect.Prefix != 0 ? Row(effect.Prefix) + " " + body : body;
            }

            /// <summary>An effect with its pet's heading in front, as mezzotint and bundled augments print it ("Pet: Accuracy+6").</summary>
            public string Scoped(StockUiAugmentEffect effect, int value) =>
                (effect.Target == StockUiAugmentTarget.Self ? string.Empty : Row(HeadingOf(effect.Target)) + " ") + Effect(effect, value, effect.IsFixed);
        }

        /// <summary>Replaces the table's element tokens (<c>{FIR}</c> ... <c>{DKN}</c>) with the element icon characters the text renderer draws.</summary>
        internal static string Icons(string row)
        {
            if (row.IndexOf('{') < 0) return row;
            var sb = new StringBuilder(row);
            for (int e = 0; e < ElementTokens.Length; e++) sb.Replace(ElementTokens[e], ElementGlyphs.IconChar(e).ToString());
            return sb.ToString();
        }

        /// <summary>
        /// How much wider than drawn retail measures an element icon when it wraps a line (layout px). Retail on
        /// LandSandBoat (2026-12-05) breaks 793-796 and 797-800 after the fifth resistance at both 1 and 31 ("[fire]+2
        /// [ice]+4 [wind]+2 [earth]+4 [lightning]+2" / "[water]+4 [light]+2 [dark]+4"; "[fire]-32 ... [lightning]-32" /
        /// "[water]-32 ..."), which neither the icon's drawn width (seven fit) nor the <c>{FIR}</c> token as text (four
        /// fit) gives. With the log font's retail advances and the 313-px text width (#823), "[fire]-2 ... [water]-2" must not
        /// fit (more than 13.33 px extra) and "[fire]+32 [ice]+64 [wind]+32 [earth]+64 [lightning]+32" must (at most 14.00):
        /// the middle of that window, 13.67 more than the 16 it is drawn. Until #823 it was 13, between 12.8 and 13.4 with the
        /// ink-rule advances and the 310-px width. PROVISIONAL: a pixel off in the font's measure or the width moves the window.
        /// </summary>
        internal const float IconWrapExtraPx = 13.67f;

        /// <summary>A line's width as retail measures it for wrapping: the font's measure, each element icon <see cref="IconWrapExtraPx"/> wider.</summary>
        private static float WrapWidth(Func<string, float> measure, string line)
        {
            float width = measure(line);
            foreach (char c in line)
            {
                if (ElementGlyphs.ElementOf(c) >= 0) width += IconWrapExtraPx;
            }
            return width;
        }

        private static readonly string[] ElementTokens = { "{FIR}", "{ICE}", "{WND}", "{ERT}", "{LTG}", "{WTR}", "{LIT}", "{DKN}" };

        /// <summary>Fills a printf format's <c>%+d</c> (signed), <c>%d</c> and <c>%%</c>.</summary>
        internal static string Fill(string format, int value)
        {
            if (format.IndexOf('%') < 0) return format;
            var sb = new StringBuilder(format.Length + 4);
            for (int i = 0; i < format.Length; i++)
            {
                char c = format[i];
                if (c != '%' || i + 1 >= format.Length)
                {
                    sb.Append(c);
                    continue;
                }
                if (format[i + 1] == '%') { sb.Append('%'); i++; }
                else if (format[i + 1] == 'd') { sb.Append(value.ToString(CultureInfo.InvariantCulture)); i++; }
                else if (format[i + 1] == '+' && i + 2 < format.Length && format[i + 2] == 'd') { sb.Append(value.ToString("+0;-0;+0", CultureInfo.InvariantCulture)); i += 2; }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}

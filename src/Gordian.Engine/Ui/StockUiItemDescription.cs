// src/Gordian.Engine/Ui/StockUiItemDescription.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// One page of an equipment description: its lines (name first) and the footer at the bottom right. On an augment page
    /// (#800) <see cref="AugmentLines"/> marks, line for line, the lines drawn in the augment colour. The first page of an
    /// item with augments carries their footer (<see cref="AugmentFooter"/>: a rank, a craftsmanship, a serial number) at
    /// the bottom right, on a line of its own above the item's own footer when it has one ("&lt;Item Level:119&gt;");
    /// <see cref="AugmentFooterHighlighted"/> draws it in the highlight colour (a bundle at its top rank). <see cref="FooterTone"/>
    /// is the item's own footer's colour (#892: enchanted equipment's, full, pale blue).
    /// </summary>
    public sealed record StockUiItemDescriptionPage(IReadOnlyList<string> Lines, string Footer, bool HasMore, IReadOnlyList<bool>? AugmentLines = null,
        string AugmentFooter = "", bool AugmentFooterHighlighted = false, StockUiFooterTone FooterTone = StockUiFooterTone.Plain)
    {
        /// <summary>Whether this is an augment page (the page after the description's that lists the augments).</summary>
        public bool IsAugmentPage => AugmentLines != null;


        /// <summary>Whether the augment footer takes a line of its own (above the item's own footer).</summary>
        public bool AugmentFooterOwnLine => TakesOwnLine(AugmentFooter, Footer);

        /// <summary>Whether an augment footer beside the item's own footer takes a line of its own: when both are there.</summary>
        internal static bool TakesOwnLine(string augmentFooter, string footer) => augmentFooter.Length > 0 && footer.Length > 0;

        /// <summary>
        /// The lines the window holds: the text lines, the footer's line when there is a footer or a next page, and the
        /// augment footer's own line.
        /// </summary>
        public int LineCount => Lines.Count + (Footer.Length > 0 || AugmentFooter.Length > 0 || HasMore ? 1 : 0) + (AugmentFooterOwnLine ? 1 : 0);
    }

    /// <summary>
    /// The marks retail draws at the top right of the item info window (#657), each a 16 x 16 orb with its label: "Alt",
    /// "Aug", "Rare", "Ex" and "Tmp" (<see cref="StockUiItemDescription.Marks"/> says which an item gets).
    /// </summary>
    [Flags]
    public enum StockUiItemMarks
    {
        None = 0,

        /// <summary>"Alt": the item can be sent to the account's other characters (item flag 0x0010).</summary>
        Alt = 1,

        /// <summary>"Aug": augmented equipment.</summary>
        Augmented = 2,

        /// <summary>"Rare": one to a character (item flag 0x8000).</summary>
        Rare = 4,

        /// <summary>"Ex": cannot be traded (item flag 0x4000, and our own augmented items).</summary>
        Exclusive = 8,

        /// <summary>"Tmp": a temporary item (the Temporary Items bag).</summary>
        Temporary = 16,
    }

    /// <summary>
    /// The equipment description retail shows in the item info window (the maintainer's retail screenshots of a check,
    /// 2026-10-07: "Bihu roundlet +3" / "[Head]All Races" / the description's lines / "Lv.99 BRD" / "&lt;Item
    /// Level:119&gt;" and a page arrow at the bottom right). The window grows with the lines up to twelve
    /// (<c>item4inf</c> ... <c>item9inf</c>, <c>item10in</c> ... <c>item12in</c> in the English menu DAT: 8 + 16 n px tall,
    /// 366 wide; three lines or fewer use <c>iteminfo</c>), and a longer description continues on further pages, which the
    /// gamepad's X turns. The first page carries the name, the slot and races, up to eight description lines, the level
    /// and jobs, and the footer; the next pages repeat the name and slot line and carry up to nine more description lines
    /// (the screenshots' Bihu roundlet +3: eight lines then two).
    /// <para>
    /// The weapon line ("(Dagger)All Races") and the job list's slashes and wrapping are confirmed by the Auction House's
    /// Misericorde (round 1 of the 2026-10-24 test, image-11), the race shorthand ("All ♂", "H♀") by retail on local
    /// LandSandBoat (2026-12-07, #893, <see cref="Races"/>).
    /// </para>
    /// <para>
    /// Every line is wrapped to the window's text width (<see cref="TextWidth"/>) by the font's own measure through
    /// <see cref="StockUiTextLayout.Wrap"/>, and the job list after a slash (<see cref="LevelLines"/>); until round 4 (2026-10-19) the lines were cut at 42
    /// characters, and wide capitals (the Leather Bandana's fifteen jobs) ran past the window.
    /// </para>
    /// </summary>
    public static class StockUiItemDescription
    {
        /// <summary>The tallest item info window's line count (<c>item12in</c>).</summary>
        public const int MaxLines = 12;

        /// <summary>Description lines on the first page (it also holds the level line) and on the pages after it.</summary>
        public const int FirstPageBodyLines = 8, NextPageBodyLines = 9;

        /// <summary>
        /// The text's left edge in the item info windows, in layout px from the window's left: the pen of every line. Retail on
        /// local LSB (2026-12-07 and 2026-12-10, #823; both windows at x 16, UI at 1x) starts its text's ink at x 68 where
        /// GordianXI's 48 started it at 65, the glyphs being the same.
        /// </summary>
        public const float TextX = 51;

        /// <summary>
        /// The text width of the item info windows (366 wide, the text from <see cref="TextX"/> to 2 px before the right edge),
        /// in layout px: every line is wrapped to it. Measured with retail's spacing (<c>StockUiLogFont</c>'s retail advances),
        /// retail keeps a line of 313 px on one line (the Bronze knife's "Lv.1 WAR/THF/PLD/DRK/BRD/RNG/SAM/", its ink to x 378
        /// of a window at 16-381; the Brewer's escutcheon's 311, the scroll of Dia's and Ferreous's diary's 309) and breaks one
        /// of 314 (the augment "[2]Elemental weapon skill damage +65%", #800) or 315 (the diary's "war hammer became coated with
        /// a thick"); local LSB, 2026-12-05 and 2026-12-07, #823. Until #823 the text ran from x 48 to 8 px before the edge, 310 px.
        /// </summary>
        public const float TextWidth = 366 - TextX - 2;

        /// <summary>The measure used without a font (tests, the Core alone): about 42 characters to a line, the log font's ~7.4 px each.</summary>
        public static readonly Func<string, float> DefaultMeasure = StockUiTextLayout.FixedAdvance(TextWidth / 42f);

        /// <summary>
        /// The measure of the font the item info windows draw with (the log font), set by the HUD once it is loaded; every
        /// window's description pages wrap with it (<see cref="DefaultMeasure"/> until then).
        /// </summary>
        public static Func<string, float>? FontMeasure { get; set; }

        /// <summary>The item info window for a line count: <c>iteminfo</c> up to three lines, then <c>item4inf</c> ... <c>item12in</c>.</summary>
        public static string FrameFor(int lines)
        {
            int n = Math.Clamp(lines, 3, MaxLines);
            if (n <= 3) return "iteminfo";
            return n <= 9 ? $"item{n}inf" : $"item{n}in";
        }

        /// <summary>
        /// The item's display name as retail writes it in the info window: the log name with its first letter capitalized
        /// ("Bihu roundlet +3", where the short name is "Bihu Roundlet +3" and abbreviations like "Behem. Cesti +1" occur).
        /// </summary>
        public static string DisplayName(ItemRecord record)
        {
            string name = string.IsNullOrWhiteSpace(record.LogName) ? record.Name : record.LogName;
            return name.Length > 0 && char.IsLower(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : name;
        }

        private static readonly string[] SlotNames =
        {
            "Main", "Sub", "Range", "Ammo", "Head", "Body", "Hands", "Legs", "Feet", "Neck", "Waist", "Ear", "Ear", "Ring", "Ring", "Back",
        };

        /// <summary>
        /// The weapon line's skill names by skill id (LandSandBoat <c>SKILLTYPE</c>). Retail shortens the instruments ("(String
        /// Instr.)", "(Wind Instr.)": the Maple harp and the Flute) and calls the fishing skill's rods and bait "(Fishing
        /// Tackle)" (the Mithran fishing rod, the Little worm; local LSB, 2026-12-10, #823).
        /// </summary>
        private static readonly Dictionary<byte, string> SkillNames = new()
        {
            [1] = "Hand-to-Hand", [2] = "Dagger", [3] = "Sword", [4] = "Great Sword", [5] = "Axe", [6] = "Great Axe",
            [7] = "Scythe", [8] = "Polearm", [9] = "Katana", [10] = "Great Katana", [11] = "Club", [12] = "Staff",
            [25] = "Archery", [26] = "Marksmanship", [27] = "Throwing", [41] = "String Instr.", [42] = "Wind Instr.",
            [45] = "Handbell", [FishingSkill] = "Fishing Tackle",
        };

        /// <summary>The fishing skill (LandSandBoat <c>SKILLTYPE</c> 48): rods and bait.</summary>
        private const byte FishingSkill = 48;

        /// <summary>The first armour slot (Head): the main, sub, range and ammo slots before it are the weapon slots.</summary>
        private const int FirstArmourSlot = 4;

        /// <summary>
        /// The slot and races line: "[Head]All Races"; a weapon names its skill in parentheses ("(Dagger)All Races"). An item
        /// for a weapon slot without a skill names no slot: retail writes a shield, a grip and ammunition with no skill
        /// ("Joiner's aspis", "Pole grip", "Fire bomblet", "Happy egg") as "All Races" alone (local LSB, 2026-12-07 and
        /// 2026-12-10, #823).
        /// </summary>
        public static string SlotLine(ItemRecord record)
        {
            string slot;
            if (record.Skill != 0 && SkillNames.TryGetValue(record.Skill, out var skill)) slot = $"({skill})";
            else
            {
                slot = string.Empty;
                for (int i = FirstArmourSlot; i < SlotNames.Length; i++)
                {
                    if (record.CanEquipSlot(i))
                    {
                        slot = $"[{SlotNames[i]}]";
                        break;
                    }
                }
            }
            return slot + Races(record.RacesMask);
        }

        /// <summary>Every race (the race mask's bits 1-8: Hume ♂ ♀, Elvaan ♂ ♀, Tarutaru ♂ ♀, Mithra, Galka).</summary>
        private const ushort AllRacesMask = 0x1FE;

        /// <summary>Every male race (Hume, Elvaan and Tarutaru males, Galka): the Otoko yukata's mask.</summary>
        private const ushort AllMalesMask = 0x12A;

        /// <summary>Every female race (Hume, Elvaan and Tarutaru females, Mithra): the Onago yukata's mask.</summary>
        private const ushort AllFemalesMask = 0x0D4;

        /// <summary>
        /// The races the item fits, in retail's shorthand (#893): "All Races"; "All ♂" or "All ♀" for every race of one sex;
        /// otherwise each race's initial, with ♂ or ♀ after it when only one sex fits ("H♂", "E♀", "T"; Mithra "M" and Galka
        /// "G", one sex each). Retail on local LandSandBoat (Ashita, 2026-12-07, every race mask equipment carries: 0x1FE,
        /// 0x12A, 0x0D4 and the nine one-race masks, a scan of every item DAT record with an equip slot) writes "All ♂" with a
        /// space before the sign and "H♂" with none.
        /// <para>
        /// PROVISIONAL: no equipment fits two or more races short of every race of one sex, so how retail writes such a mask
        /// is not seen; the initials are joined by a space ("H♂ E").
        /// </para>
        /// </summary>
        public static string Races(ushort mask)
        {
            if ((mask & AllRacesMask) == AllRacesMask) return "All Races";
            if ((mask & AllRacesMask) == AllMalesMask) return "All ♂";
            if ((mask & AllRacesMask) == AllFemalesMask) return "All ♀";
            var parts = new List<string>(5);
            void Pair(int male, int female, char race)
            {
                bool m = (mask & (1 << male)) != 0, f = (mask & (1 << female)) != 0;
                if (m && f) parts.Add(race.ToString());
                else if (m) parts.Add(race + "♂");
                else if (f) parts.Add(race + "♀");
            }
            Pair(1, 2, 'H');
            Pair(3, 4, 'E');
            Pair(5, 6, 'T');
            if ((mask & (1 << 7)) != 0) parts.Add("M");
            if ((mask & (1 << 8)) != 0) parts.Add("G");
            return string.Join(' ', parts);
        }

        /// <summary>
        /// The level and jobs line(s): "Lv.71 WAR/PLD/DRK", "All Jobs" when every job may equip it; wrapped to the text
        /// width by <paramref name="measure"/> (<see cref="DefaultMeasure"/> without one). Retail separates the jobs with
        /// "/" and breaks a long list after a slash, which stays at the end of the line ("Lv.71 WAR/BLM/RDM/THF/PLD/DRK/",
        /// then "BST/BRD/...", round 1 of the 2026-10-24 test, image-11, #448). Fishing tackle has none: retail leaves "Lv.1
        /// All Jobs" off the rods and bait (the Lu Shang's and Ebisu fishing rods, the Slice of bluetail, the Little worm) and
        /// only those, keeping it on other level-1, every-job equipment (local LSB, 2026-12-07, #823).
        /// </summary>
        public static List<string> LevelLines(ItemRecord record, Func<string, float>? measure = null)
        {
            if (record.Level == 0 || record.Level == ushort.MaxValue || record.JobsMask == 0 || record.Skill == FishingSkill) return new List<string>();
            measure ??= FontMeasure ?? DefaultMeasure;
            const uint allJobs = 0x7FFFFE; // jobs 1-22
            string level = string.Create(CultureInfo.InvariantCulture, $"Lv.{record.Level}");
            var jobs = new List<string>();
            if ((record.JobsMask & allJobs) == allJobs)
            {
                jobs.Add("All Jobs");
            }
            else
            {
                for (int job = 1; job <= 22; job++)
                {
                    if (record.CanEquipJob(job)) jobs.Add(StockUiCheck.JobAbbreviation((byte)job));
                }
            }

            var lines = new List<string>();
            string line = level + " " + jobs[0];
            for (int i = 1; i < jobs.Count; i++)
            {
                string candidate = line + "/" + jobs[i];
                // A line that breaks here keeps its slash, so the next job must leave room for one after it.
                bool last = i == jobs.Count - 1;
                if (measure(candidate) <= TextWidth && (last || measure(candidate + "/") <= TextWidth))
                {
                    line = candidate;
                    continue;
                }
                lines.Add(line + "/");
                line = jobs[i];
            }
            lines.Add(line);
            return lines;
        }

        /// <summary>
        /// The footer: enchanted equipment's charges and delays (<see cref="StockUiItems.UseFooter"/>, full and not worn, so the
        /// countdown shows the use delay after equipping; the
        /// item info window draws the live one, <c>StockUiOpenMenu.DescribedUseFooter</c>), "&lt;Item Level:119&gt;" for an
        /// item with an item level, a furnishing's storage line (<see cref="FurnitureFooter"/>), else empty.
        /// </summary>
        public static string Footer(ItemRecord record) =>
            StockUiItems.IsUsableEquipment(record) ? StockUiItems.UseFooter(record, record.MaxCharges, null, default, worn: false)
            : record.ItemLevel > 0 ? string.Create(CultureInfo.InvariantCulture, $"<Item Level:{record.ItemLevel}>")
            : FurnitureFooter(record);

        /// <summary>
        /// A furnishing's footer (#1150): its element's icon and the Storage slots it gives while placed, "&lt;[earth] STG:1&gt;"
        /// for the Oak table, as retail draws it right-aligned on the last line of the item box (local LSB, 2026-12-12, Bastok
        /// Mog House, the moogle's Storage and Layout's Mog Safe list). Furnishings, flowerpots and mannequins (item types 10,
        /// 12, 14) keep the element in the field equipment uses for its level (<see cref="ItemRecord.FurnitureElement"/>: the
        /// Oak table 3, the Oak bed 2, the Falsiam vase 4, the Simple bed 5, each LandSandBoat's <c>item_furnishing.element</c>
        /// less one, so in <see cref="ElementGlyphs"/> order) and the slots in the one equipment uses for its slots
        /// (<see cref="ItemRecord.FurnitureStorage"/>). Empty for any other item, or one with no element in range.
        /// </summary>
        public static string FurnitureFooter(ItemRecord record)
        {
            if (record.ItemType is not (MogHouseFurniture.FurnishingItemType or MogHouseFurniture.FlowerpotItemType or MogHouseFurniture.MannequinItemType)
                || record.FurnitureElement >= ElementGlyphs.Names.Length) return string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"<{ElementGlyphs.IconChar(record.FurnitureElement)} STG:{record.FurnitureStorage}>");
        }

        /// <summary>
        /// The description's pages (at least one), every line wrapped to <see cref="TextWidth"/> by <paramref name="measure"/>
        /// (the font the window draws with: <see cref="FontMeasure"/>, else <see cref="DefaultMeasure"/>). An item with
        /// <paramref name="augments"/> (#800, <see cref="StockUiAugments.Describe"/>) gets them on pages of their own after
        /// the description's, under the name and slot line, and their footer on the first page. Retail
        /// (2026-12-04): an augmented Bronze Knife shows its description, then "Bronze knife" / "(Dagger)All Races" /
        /// "HP+4", with the page arrow on both pages, as the pages turn round.
        /// </summary>
        public static List<StockUiItemDescriptionPage> Pages(ItemRecord record, Func<string, float>? measure = null, StockUiAugmentText? augments = null)
        {
            measure ??= FontMeasure ?? DefaultMeasure;
            augments ??= StockUiAugmentText.None;
            string name = DisplayName(record);
            // Items that are not equipment (the Items window, #351) have no slot and races line nor level line (a Potion's DAT
            // record carries a level and job bits that are not an equip requirement). The description keeps the DAT's line
            // breaks and wraps a line too wide for the window (retail captures show it broken at spaces).
            bool equipment = StockUiItems.IsEquipment(record);
            string slotLine = equipment ? SlotLine(record) : string.Empty;
            var body = StockUiTextLayout.Wrap(record.Description, measure, TextWidth);
            // Equipment with no description keeps an empty line for it: retail draws the Maple harp and the Flute (both with an
            // empty description) as the name, the slot line, a blank line and "Lv.1 BRD" (local LSB, 2026-12-10, #823).
            if (equipment && body.Count == 0) body.Add(string.Empty);
            var level = equipment ? LevelLines(record, measure) : new List<string>();
            string footer = Footer(record);
            var tone = StockUiItems.IsUsableEquipment(record) ? StockUiFooterTone.FullCharges : StockUiFooterTone.Plain;
            // The augment footer goes on the first page; beside the item's own footer it takes a line, and the page a line less
            // of the description (retail's Nyame helm: seven lines, "<Type:B/Rank:10[15]/NextRP:11200>", "<Item Level:119>").
            bool augmentLine = StockUiItemDescriptionPage.TakesOwnLine(augments.Footer, footer);
            // A job list that wraps takes its further lines from the first page's description, so the page stays within the
            // tallest window (PROVISIONAL: retail not seen with a full first page and a wrapped job list).
            int firstPageBody = FirstPageBodyLines - (augmentLine ? 1 : 0) - Math.Max(0, level.Count - 1);

            var pages = new List<StockUiItemDescriptionPage>();
            int at = 0;
            bool first = true;
            do
            {
                int take = Math.Min(body.Count - at, first ? firstPageBody : NextPageBodyLines);
                var lines = new List<string>(MaxLines) { name };
                if (slotLine.Length > 0) lines.Add(slotLine);
                lines.AddRange(body.GetRange(at, take));
                at += take;
                if (first) lines.AddRange(level);
                pages.Add(new StockUiItemDescriptionPage(lines, footer, at < body.Count,
                    AugmentFooter: first ? augments.Footer : string.Empty, AugmentFooterHighlighted: first && augments.FooterHighlighted, FooterTone: tone));
                first = false;
            }
            while (at < body.Count);

            for (int from = 0; from < augments.Lines.Count; from += NextPageBodyLines)
            {
                var lines = new List<string>(MaxLines) { name };
                var tints = new List<bool>(MaxLines) { false };
                if (slotLine.Length > 0)
                {
                    lines.Add(slotLine);
                    tints.Add(false);
                }
                for (int i = from; i < augments.Lines.Count && i < from + NextPageBodyLines; i++)
                {
                    lines.Add(augments.Lines[i].Text);
                    tints.Add(augments.Lines[i].Augment);
                }
                // The augment page keeps the item's own footer (retail's Nyame helm: "<Item Level:119>" under its augments).
                pages.Add(new StockUiItemDescriptionPage(lines, footer, false, tints, FooterTone: tone));
            }
            // With an augment page the pages turn round, and retail draws the arrow on every page.
            if (augments.Lines.Count > 0)
            {
                for (int i = 0; i < pages.Count; i++) pages[i] = pages[i] with { HasMore = true };
            }
            return pages;
        }

        /// <summary>
        /// The marks drawn left to right after the Alt mark (<see cref="MarkX"/>), in retail's order: an augmented Rare
        /// item shows Aug, Rare, Ex, a temporary Rare one Rare, Ex, Tmp.
        /// </summary>
        public static readonly StockUiItemMarks[] RowOrder =
        {
            StockUiItemMarks.Augmented, StockUiItemMarks.Rare, StockUiItemMarks.Exclusive, StockUiItemMarks.Temporary,
        };

        /// <summary>The marks' top, in layout px from the window's top (the text's top, <c>TextY</c>).</summary>
        public const float MarkY = 4;

        /// <summary>The Alt mark's left edge and the left edge of the row after it, in layout px from the window's left.</summary>
        public const float AltMarkX = 298, MarkRowX = 314;

        /// <summary>The marks' size and the distance from one to the next: they touch.</summary>
        public const float MarkSize = 16;

        /// <summary>
        /// The marks an item's description shows (#657). Laid out after the retail client on local LSB (2026-12-03, 25 items
        /// checked against their item DAT flags): Alt for flag 0x0010, Rare for 0x8000, Ex for 0x4000, Tmp for an item in
        /// the Temporary Items bag (<paramref name="temporary"/>), and Aug for equipment whose extra data says it carries
        /// augments (<see cref="StockUiItems.IsAugmentKind"/> on <paramref name="augmentKind"/>, the extra data's first byte). An
        /// augmented item of our own (<paramref name="own"/>) also shows Ex, whatever its flags (a Bronze Knife, flags 0x0824,
        /// augmented: Aug, Ex); another player's does not (checking a player who wears an augmented Giant's Earring shows Aug,
        /// Rare, where the same earring in our own bag shows Aug, Rare, Ex).
        /// </summary>
        public static StockUiItemMarks Marks(ItemRecord record, byte augmentKind = 0, bool temporary = false, bool own = true)
        {
            ArgumentNullException.ThrowIfNull(record);
            var marks = StockUiItemMarks.None;
            if ((record.Flags & StockUiItems.AltFlag) != 0) marks |= StockUiItemMarks.Alt;
            if ((record.Flags & StockUiItems.RareFlag) != 0) marks |= StockUiItemMarks.Rare;
            if ((record.Flags & StockUiItems.ExclusiveFlag) != 0) marks |= StockUiItemMarks.Exclusive;
            if (StockUiItems.IsEquipment(record) && StockUiItems.IsAugmentKind(augmentKind))
            {
                marks |= StockUiItemMarks.Augmented;
                if (own) marks |= StockUiItemMarks.Exclusive;
            }
            if (temporary) marks |= StockUiItemMarks.Temporary;
            return marks;
        }

        /// <summary>
        /// The left edge of <paramref name="mark"/> among <paramref name="marks"/>, in layout px from the window's left:
        /// Alt at <see cref="AltMarkX"/>, the others from <see cref="MarkRowX"/> on in <see cref="RowOrder"/>, 16 px apart.
        /// Measured on the retail captures (2026-12-03): Alt, Ex at 298 and 314; Ex alone, Rare alone at 314; Alt, Rare, Ex at
        /// 298, 314, 330; Rare, Ex, Tmp at 314, 330, 346; Aug, Rare, Ex at 314, 330, 346.
        /// </summary>
        public static float MarkX(StockUiItemMarks marks, StockUiItemMarks mark)
        {
            if (mark == StockUiItemMarks.Alt) return AltMarkX;
            float x = MarkRowX;
            foreach (var before in RowOrder)
            {
                if (before == mark) break;
                if ((marks & before) != 0) x += MarkSize;
            }
            return x;
        }
    }
}

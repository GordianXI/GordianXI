// src/Gordian.Engine/Ui/StockUiActionMenu.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using Gordian.Engine.Actions;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>Which client-drawn action list a window shows.</summary>
    public enum StockUiActionList
    {
        None = 0,
        /// <summary>Spells of one kind (<see cref="StockUiOpenMenu.ActionCategory"/>), or of every kind but Trust (category 0).</summary>
        Spells,
        JobAbilities,
        WeaponSkills,
        JobTraits,
        PetCommands,
        Mounts,
        /// <summary>
        /// A pet command's own list (retail image-41 / -42, 2026-10-12): Blood Pact: Rage (command type 6), Blood Pact:
        /// Ward (10) or Ready (18); <see cref="StockUiOpenMenu.ActionCategory"/> is the command type.
        /// </summary>
        PetAbilities,
        /// <summary>
        /// A job ability's own list (#1340: Quick Draw's shots); <see cref="StockUiOpenMenu.ActionCategory"/> is the command
        /// type it lists (<see cref="StockUiActionMenu.AbilityListCommands"/>).
        /// </summary>
        AbilityGroup,
    }

    /// <summary>What a Magic or Abilities entry asks the action service to do.</summary>
    public enum StockUiActionType
    {
        Spell,
        JobAbility,
        WeaponSkill,
        RangedAttack,
        /// <summary>A job trait: listed only, nothing to use.</summary>
        Trait,
        /// <summary>A pet command that opens a list of its own (Blood Pact: Rage / Ward, Ready): Confirm opens it.</summary>
        PetList,
        /// <summary>A job ability that opens a list of its own (Quick Draw, #1340): Confirm opens it.</summary>
        AbilityList,
        /// <summary>A mount of the mount list (#87): Confirm calls it forth (C2S 0x01A Mount with the mount id).</summary>
        Mount,
    }

    /// <summary>
    /// An action chosen in the Magic or Abilities windows: what, which id, its name, its target bits, and the target of
    /// the command menu it was opened from (null from the main menu).
    /// </summary>
    public readonly record struct StockUiActionRequest(StockUiActionType Type, ushort Id, string Name, ActionTargetFlags TargetFlags,
        StockUiTargetContext? Target);

    /// <summary>
    /// One row of a spell or ability list: the action, its name, its picture (<c>StockUiActionMenu.PictureImage</c>, -1 for
    /// none) and the small icon to fall back on, the MP it costs (spells; -1 otherwise), its recast's end
    /// (<see cref="System.Diagnostics.Stopwatch"/> ticks, 0 when ready), why it is greyed (null when usable), whether a
    /// running recast greys it (job abilities, retail D2 note 2026-10-12), its help line, and for a command that opens
    /// a list, that list's command type, and for a spell its magic type (the spell kind, 1-8; 0 when not given), which the
    /// spell order groups by (<see cref="StockUiActionOrder"/>), and its menu index (the spell table's +0x3E, 0 when not
    /// given), which Auto sorts a type by (#1174), for a charged recast its charge times (#365), and a dance's TP cost (-1 for an ability that has none).
    /// </summary>
    public readonly record struct StockUiActionRow(StockUiActionType Type, ushort Id, string Name, ActionTargetFlags TargetFlags,
        int Icon, int MpCost, long RecastEndsAt, string? GreyedReason, int SmallIcon = -1, bool GreyedInRecast = false,
        string? Help = null, int OpensListType = 0, int SpellKind = 0, int MenuIndex = 0, AbilityChargeTimes Charges = default,
        int TpCost = -1)
    {
        /// <summary>Whether the row is greyed by a reason (level, MP, TP, out of combat).</summary>
        public bool IsGreyed => GreyedReason != null;

        /// <summary>Whether the row is greyed at <paramref name="now"/>: by a reason, or by a running recast where that greys it.</summary>
        public bool IsGreyedAt(long now) => GreyedReason != null || (GreyedInRecast && InRecastAt(now));

        /// <summary>
        /// Whether the row's recast holds it back at <paramref name="now"/>: running, and for a charged recast (Quick Draw,
        /// Stratagems) with no charge left (#365).
        /// </summary>
        public bool InRecastAt(long now) => RecastEndsAt > now && (!Charges.HasCharges || Charges.Charges(RecastLeft(now)) == 0);

        /// <summary>The time left on the row's recast at <paramref name="now"/>.</summary>
        public TimeSpan RecastLeft(long now) => RecastEndsAt > now
            ? TimeSpan.FromSeconds((RecastEndsAt - now) / (double)System.Diagnostics.Stopwatch.Frequency)
            : TimeSpan.Zero;
    }
    /// <summary>The character state the action lists are composed from (the action service fills it).</summary>
    public sealed class StockUiActionState
    {
        public Func<ushort, bool> HasSpell { get; init; } = _ => false;
        public Func<ushort, bool> HasJobAbility { get; init; } = _ => false;
        public Func<ushort, bool> HasWeaponSkill { get; init; } = _ => false;
        public Func<ushort, bool> HasTrait { get; init; } = _ => false;
        public Func<ushort, bool> HasPetAbility { get; init; } = _ => false;

        /// <summary>Whether a blue spell is set in the Blue Mage slots (S2C 0x044); only set blue spells can be cast (#686).</summary>
        public Func<ushort, bool> IsBlueSpellSet { get; init; } = _ => false;

        /// <summary>Whether a status effect is on the character (the Unbridled spells need Unbridled Learning or Wisdom).</summary>
        public Func<ushort, bool> HasStatusEffect { get; init; } = _ => false;

        public JobId MainJob { get; init; }
        public int MainJobLevel { get; init; }
        public JobId SubJob { get; init; }
        public int SubJobLevel { get; init; }
        public int CurrentMp { get; init; }
        public int CurrentTp { get; init; }

        /// <summary>Whether the character is engaged (weapon skills are greyed otherwise).</summary>
        public bool Engaged { get; init; }

        /// <summary>The time left on a spell's recast (S2C 0x028 category 4).</summary>
        public Func<ushort, TimeSpan> SpellRecast { get; init; } = _ => TimeSpan.Zero;

        /// <summary>The time left on a recast id (S2C 0x119).</summary>
        public Func<int, TimeSpan> AbilityRecast { get; init; } = _ => TimeSpan.Zero;

        /// <summary>The <c>Calc1</c> / signed <c>Calc2</c> S2C 0x119 sent with a recast id (a charged recast's cut, #365).</summary>
        public Func<int, (byte Calc1, short Calc2)> AbilityRecastCalc { get; init; } = _ => default;

        /// <summary>The clock rows' recast ends are stamped with (<see cref="System.Diagnostics.Stopwatch"/> ticks).</summary>
        public long Now { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// The stock Magic and Abilities windows (#240, #353), from the English menu DAT (ROM/119/51) and the maintainer's
    /// retail captures of 2026-10-11 (2560 x 1440, UI 1:1; image-13 ... image-23 and a 30 fps video):
    /// <list type="bullet">
    /// <item><c>mgcmenu</c> (top right, "Magic Spells"): White Magic, Black Magic, Songs, Ninjutsu, Summoning, Blue Magic,
    /// Geomancy, Trust, opened by the main menu's Magic. Each lists every spell of that kind you have learned, the ones
    /// your jobs and levels cannot cast greyed (Foe Requiem VIII on a Bard below its level), in spell id order.</item>
    /// <item>The target command menu's Magic: Confirm lists all the magic you can cast (every kind but Trust); right
    /// opens <c>magselec</c> (beside the menu, the categories without Trust), whose entries list the castable spells of
    /// that kind. Its Trust lists the trusts.</item>
    /// <item><c>abimenu</c> (top right, "Abilities"): Job Traits, Job Abil., Weapon Skl., Ranged Atk. (a ranged attack),
    /// Mount, Pet Command; <c>abiselec</c> is the command menu's version without Job Traits.</item>
    /// <item><c>magic</c> / <c>ability</c> (182 x 200, twelve 16 px rows): each row a 16 x 16 icon at the row's origin and
    /// the name in the log font 19 px in; no value column. An empty list shows "No abilities available." / "No mounts
    /// available." in the window. The MP cost, the recast ("Next") or your TP show in the small window
    /// (<c>subwindo</c>) above the target window.</item>
    /// </list>
    /// </summary>
    public static class StockUiActionMenu
    {
        public const string MagicCategoryMenu = "mgcmenu";
        public const string CommandMagicCategoryMenu = "magselec";
        public const string AbilityMenu = "abimenu";
        public const string CommandAbilityMenu = "abiselec";
        public const string SpellListMenu = "magic";
        public const string AbilityListMenu = "ability";

        /// <summary>
        /// The mount list window (#87): the DAT's own <c>mount</c> menu, laid out as <c>ability</c> (182 x 200, twelve 132 x 16
        /// rows from (16, 4), each with the <c>keytops3</c> #49 icon), as the retail capture shows it (Mounts.mp4, 30 s).
        /// </summary>
        public const string MountListMenu = "mount";

        /// <summary>The main-menu spell lists' Options window (+ / Y): "+ : Sort", Auto, Manual; Blue Magic's adds a greyed "Set Spells".</summary>
        public const string OptionsMenu = "mgcsort", BlueOptionsMenu = "mgcsortw";
        public const int OptionsAutoButton = 1, OptionsManualButton = 2;

        /// <summary>
        /// The Options window of Job Abil., Weapon Skl. and Mount (+ / Y, #1071): "+ : Sort" and Manual alone (button 1, title
        /// 64 "Manual Sort", help 508 "Manually rearrange abilities."), in place of the Abilities window. Mount's Manual reads
        /// help 997 "Rearrange your mounts." instead (<see cref="MountOptionsHelp"/>); the window is the same, pixel for pixel.
        /// Job Traits and Pet Command have none. Retail on local LSB, 2026-12-12, MNK/WAR.
        /// </summary>
        public const string AbilityOptionsMenu = "abisortw";
        public const int AbilityOptionsManualButton = 1, MountOptionsHelp = 997;

        /// <summary>
        /// The help bar's line in a list's Manual sort (menu help, ROM/165/75), before the first pick and after it: a spell list's
        /// 8 "Select a spell or song to move." / 9 "Select a spell or song to switch places with.", Job Abil.'s and Weapon Skl.'s
        /// 10 / 11 "Select an ability to ...", Mount's 998 "Select a mount to move." / 999 "Select a mount to switch with the
        /// first." The title stays the list's ("Magic List", "Abilities"). Retail on local LSB, 2026-12-12 (#1071).
        /// </summary>
        public static int ManualSortHelp(StockUiActionList list, bool picked) => list switch
        {
            StockUiActionList.Spells => picked ? 9 : 8,
            StockUiActionList.Mounts => picked ? 999 : 998,
            _ => picked ? 11 : 10,
        };

        /// <summary>Whether <paramref name="list"/> has an Options window with Manual sort (Job Traits, Pet Command and the pet lists have none).</summary>
        /// <remarks>A job ability's own list has it too (retail, 2026-12-15, #1340) and sorts in the Job Abil. order.</remarks>
        public static bool HasOptions(StockUiActionList list) => StockUiActionOrder.Files.ContainsKey(StockUiActionOrder.KeptIn(list));

        /// <summary>The small window over the target window that shows the MP cost, the recast or your TP (112 x 42).</summary>
        public const string InfoMenu = "subwindo";

        /// <summary>The element group the list icons come from (ROM/280/15, file id 39551: 677 images over 32 x 32 textures).</summary>
        public const string IconGroup = "magiconw";

        /// <summary>
        /// The element group pictures <see cref="SecondIconBase"/> and up come from (ROM/324/95, file id 39560, 89 images):
        /// picture p is its image p - 1000. Images 0-62 are the trusts' pictures (textures <c>fa_1_1</c> ... <c>fa_7_9</c>),
        /// 64-85 the job point abilities' (<c>sp2_01_w</c> Brazen Rush ... <c>sp2_22_r</c> Odyllic Subterfuge, in job order),
        /// 86 / 87 the mount icons (<c>mnt_chco</c>, <c>mnt_mons</c>).
        /// <b>Beyond xi-tools:</b> found by a scan of the install for 0x31 groups (2026-10-29, #361); every picture past
        /// <c>magiconw</c> in the retail tables is 1000-1085 (the 122 trust spells, kind 8, and the 22 job point
        /// abilities), and each lands on its own texture (Inner Strength 1065 on <c>sp2_02_m</c>, Clarion Call 1073 on
        /// <c>sp2_10_b</c>).
        /// </summary>
        public const string SecondIconGroup = "magico2w";

        /// <summary>The first picture number <see cref="SecondIconGroup"/> holds.</summary>
        public const int SecondIconBase = 1000;

        /// <summary>The mount list's paws: <see cref="SecondIconGroup"/> images 86 (<c>mnt_chco</c>) and 87 (<c>mnt_mons</c>).</summary>
        public const int ChocoboMountPicture = SecondIconBase + 86, MountPicture = SecondIconBase + 87;

        /// <summary>
        /// The image a spell or command picture number names: <see cref="IconGroup"/> image p below
        /// <see cref="SecondIconBase"/>, <see cref="SecondIconGroup"/> image p - 1000 from there; null when it has none.
        /// </summary>
        public static UiImage? PictureImage(UiResourceLibrary library, int picture)
        {
            if (picture < 0) return null;
            string group = picture >= SecondIconBase ? SecondIconGroup : IconGroup;
            int index = picture >= SecondIconBase ? picture - SecondIconBase : picture;
            return library.TryGetGroup(group, out var icons) && index < icons.Images.Count ? icons.Images[index] : null;
        }

        /// <summary>A row's icon: its picture, else its small icon (traits' "Ab" tiles, songs' notes); null for neither.</summary>
        public static UiImage? RowImage(UiResourceLibrary library, int picture, int smallIcon) =>
            PictureImage(library, picture) ?? PictureImage(library, smallIcon);

        /// <summary>Rows the list windows show at once (their twelve row buttons).</summary>
        public const int VisibleRows = 12;

        /// <summary>The TP a weapon skill takes.</summary>
        public const int WeaponSkillTp = 1000;

        /// <summary>
        /// Retail's line for Confirm on a spell still recasting (ROM/165/70 #89), in the Standard battle messages yellow (#1068: retail on
        /// local LSB, 2026-12-11; glyph cores (255, 255, 92-99), which less retail's additive backdrop (37, 36, 62), #849, is that row's
        /// (255, 255, 32), not the Basic system row's (255, 255, 160)).
        /// </summary>
        public const string SpellRecastMessage = "You must wait longer to use that spell.";

        /// <summary>Retail's line for Confirm on a job ability or pet command still recasting (ROM/165/70 #92), as <see cref="SpellRecastMessage"/>.</summary>
        public const string AbilityRecastMessage = "You must wait longer to use that ability.";

        /// <summary>
        /// Retail's line for Confirm on a mount while the mount recast (S2C 0x119) runs (ROM/165/70 #76), in the client error colour;
        /// retail sends nothing (the maintainer's retail capture on local LSB, 2026-12-11).
        /// </summary>
        public const string MountRecastMessage = "You must wait a little while before calling forth your mount.";

        /// <summary>
        /// Retail's line for Confirm on a weapon skill while not engaged (ROM/165/70 #82), in the client error colour (#1072: retail on
        /// local LSB, 2026-12-11, Fast Blade out of combat).
        /// </summary>
        public const string BattleOnlyMessage = "You can only use that command during battle.";

        /// <summary>Command table bases: pet commands (blood pacts, Ready) at 1024 + the S2C 0x0AC pet bit, job traits at 1536 + trait id.</summary>
        public const int PetCommandBase = 1024, TraitBase = 1536;

        /// <summary>Spell kinds (<see cref="SpellRecord.Kind"/>) by the category list's button: the DAT's order differs from the kinds'.</summary>
        public static readonly IReadOnlyDictionary<int, int> CategoryKinds = new Dictionary<int, int>
        {
            [1] = 1, // White Magic
            [2] = 2, // Black Magic
            [3] = 5, // Songs
            [4] = 4, // Ninjutsu
            [5] = 3, // Summoning
            [6] = 6, // Blue Magic
            [7] = 7, // Geomancy
            [8] = 8, // Trust (mgcmenu only)
        };

        public const int TrustKind = 8, BlueMagicKind = 6;

        /// <summary>Why an unset blue spell is greyed in the main menu's Blue Magic list (#686: retail on local LandSandBoat, 2026-12-05).</summary>
        public const string BlueSpellNotSetText = "You cannot cast blue magic spells that have not been set.";

        /// <summary>
        /// The Unbridled spells, Thunderbolt (736) to Tearing Gust (753): blue spells no slot takes, cast only while
        /// Unbridled Learning (<see cref="UnbridledLearningEffect"/>) or Unbridled Wisdom (<see cref="UnbridledWisdomEffect"/>)
        /// is on. LandSandBoat marks 736-743 with <c>spell_list.requirements</c> 16 and names the two effects in
        /// <c>scripts/enum/effect.lua</c>; retail on local LandSandBoat (#686, 2026-12-05, Blue Mage 99 with nothing set) greys
        /// 736-743 in the main menu with <see cref="UnbridledInactiveText"/>, and under Unbridled Learning lists them in the
        /// command menu and in white. The command menu's lists (its list of all magic and its Blue Magic) show them greyed
        /// without the effect, and Set Spells never offers them (#837, #852: retail on local LandSandBoat, 2026-12-06, Blue
        /// Mage 99; the maintainer's retail video on PR #860, 2026-12-07, for the list of all magic). The spell table puts them at Blue Mage 95-99, so Blue Mage as the support job never lists them.
        /// PROVISIONAL: 744-753, which LandSandBoat has no rows for.
        /// </summary>
        public const int FirstUnbridledSpell = 736, LastUnbridledSpell = 753;

        /// <summary>Whether a spell is one of the Unbridled spells (<see cref="FirstUnbridledSpell"/> to <see cref="LastUnbridledSpell"/>).</summary>
        public static bool IsUnbridled(int id) => id is >= FirstUnbridledSpell and <= LastUnbridledSpell;

        /// <summary>The status effects that let the Unbridled spells be cast (LandSandBoat <c>scripts/enum/effect.lua</c>).</summary>
        public const ushort UnbridledLearningEffect = 485, UnbridledWisdomEffect = 505;

        /// <summary>Why an Unbridled spell is greyed without the effect (#686: retail on local LandSandBoat, 2026-12-05).</summary>
        public const string UnbridledInactiveText = "Incorrect job, job level too low, or required ability not activated.";

        /// <summary>
        /// Why a blue spell the jobs can cast is still not castable: an Unbridled spell without Unbridled Learning or Wisdom,
        /// any other spell while it is not set (#686); null when it can be cast.
        /// </summary>
        private static string? BlueSpellBlock(int id, StockUiActionState state)
            => IsUnbridled(id)
                ? state.HasStatusEffect(UnbridledLearningEffect) || state.HasStatusEffect(UnbridledWisdomEffect) ? null : UnbridledInactiveText
                : state.IsBlueSpellSet((ushort)id) ? null : BlueSpellNotSetText;

        /// <summary>The category names, by spell kind, for notices.</summary>
        public static string CategoryName(int kind) => kind switch
        {
            1 => "White Magic",
            2 => "Black Magic",
            3 => "Summoning",
            4 => "Ninjutsu",
            5 => "Songs",
            6 => "Blue Magic",
            7 => "Geomancy",
            8 => "Trust",
            _ => "Magic",
        };

        /// <summary>
        /// The mount list (#87): the unlocked mounts of S2C 0x0AE in mount id order, named by the mount name table
        /// (ROM/351/84, row = mount id) and skipping ids it has no name for (id 63, the reserved slots), with the help line
        /// of ROM/351/85 for the help bar. Never greyed (retail capture Mounts.mp4: a GM with every mount, all white); one
        /// recast for all (S2C 0x119 <c>MountRecast</c>), shown as the info window's "Next". Each row's icon is a paw from
        /// <see cref="SecondIconGroup"/>: the chocobo's yellow one (<see cref="ChocoboMountPicture"/>), the other mounts' beige
        /// one (<see cref="MountPicture"/>); PROVISIONAL which mount takes which, from the texture names.
        /// </summary>
        public static List<StockUiActionRow> MountRows(IReadOnlyList<int> unlocked, Func<int, string?> name, Func<int, string?> help,
            TimeSpan recast, long now)
        {
            long ends = recast > TimeSpan.Zero ? now + (long)(recast.TotalSeconds * System.Diagnostics.Stopwatch.Frequency) : 0;
            var rows = new List<StockUiActionRow>(unlocked.Count);
            foreach (int id in unlocked)
            {
                if (id is < 0 or > ushort.MaxValue || name(id) is not { Length: > 0 } mountName) continue;
                rows.Add(new StockUiActionRow(StockUiActionType.Mount, (ushort)id, mountName, ActionTargetFlags.Self,
                    id == 0 ? ChocoboMountPicture : MountPicture, -1, ends, null,
                    Help: help(id)));
            }
            return rows;
        }

        /// <summary>
        /// What an empty list shows in its window: retail's "No mounts available." and "No abilities available." (Pet
        /// Command) from the captures; the others are guesses in the same wording.
        /// </summary>
        public static string EmptyText(StockUiActionList list) => list switch
        {
            StockUiActionList.Mounts => "No mounts available.",
            StockUiActionList.Spells => "No magic available.",
            StockUiActionList.WeaponSkills => "No weapon skills available.",
            StockUiActionList.JobTraits => "No job traits available.",
            _ => "No abilities available.",
        };

        /// <summary>
        /// Whether the main or support job can cast a spell at its level (a Trust spell always can). The Magic window greys
        /// the others, and a typed <c>/ma</c> for one is retail's command error (#1015). A job point gift counts as castable
        /// on a main job at 99: the spell table gives those a level above 99 (the job points to spend: 100, 550, 1200; Fire V
        /// is RDM 100, Reraise IV WHM 100), which the client does not track, so the server decides (#1069: retail casts
        /// Reraise IV from the list).
        /// </summary>
        public static bool IsCastable(SpellRecord spell, int mainJob, int mainJobLevel, int subJob, int subJobLevel)
        {
            ArgumentNullException.ThrowIfNull(spell);
            if (spell.Kind == TrustKind) return true;
            return (spell.LevelFor(mainJob) is { } main && (main <= mainJobLevel || (main > MaxJobLevel && mainJobLevel >= MaxJobLevel)))
                || (spell.LevelFor(subJob) is { } sub && sub <= subJobLevel);
        }

        /// <summary>The highest job level; a spell table level above it is a job point gift (<see cref="IsCastable"/>).</summary>
        public const int MaxJobLevel = 99;

        /// <summary>
        /// The spells of a kind (0: every kind but Trust). From the main menu (<paramref name="usableOnly"/> false) every
        /// learned spell, greyed when neither job can cast it at its level or, for blue magic, when it is not set (an Unbridled
        /// spell: without Unbridled Learning or Wisdom); from the command menu every spell your jobs can cast, whatever its
        /// target can take (retail note C5, 2026-10-12: the cursor then picks a valid target), so only the set blue spells
        /// and the Unbridled ones your level reaches: castable under the effect (#686: retail on local LandSandBoat,
        /// 2026-12-05), greyed without it (#852). The rows come in spell id order; the list shows them in the character's spell order
        /// (<see cref="StockUiActionOrder"/>: by id until Auto sorts by menu index, #1174). The icon is the
        /// spell's picture (+0x42) when it has one (retail image-39, the Cures), else its small icon (+0x40: the songs' notes,
        /// image-14).
        /// </summary>
        public static List<StockUiActionRow> SpellRows(ActionCatalog catalog, StockUiActionState state, int kind, StockUiTargetContext? target,
            bool usableOnly = false)
        {
            var rows = new List<StockUiActionRow>();
            var spells = catalog.Tables.Spells;
            for (int id = 0; id < spells.Count; id++)
            {
                var spell = spells[id];
                if (spell == null || !state.HasSpell((ushort)id) || catalog.SpellName(id) is not { } name) continue;
                if (kind == 0 ? spell.Kind == TrustKind : spell.Kind != kind) continue;
                bool castable = IsCastable(spell, (int)state.MainJob, state.MainJobLevel, (int)state.SubJob, state.SubJobLevel);
                string? blocked = spell.Kind == BlueMagicKind ? BlueSpellBlock(id, state) : null;
                if (usableOnly && (!castable || (blocked != null && !IsUnbridled(id)))) continue;
                string? reason = !castable ? $"You cannot cast {name} on your current job and level." : blocked;
                if (reason == null && spell.MpCost > state.CurrentMp) reason = $"You do not have enough MP to cast {name}.";
                var flags = TableTargetFlags.From(spell.TargetFlags);
                long ends = EndsAt(state, state.SpellRecast((ushort)id));
                int icon = spell.Icon2 != 0xFFFF ? spell.Icon2 : spell.Icon;
                rows.Add(new StockUiActionRow(StockUiActionType.Spell, (ushort)id, name, flags, icon, spell.MpCost, ends, reason,
                    SmallIcon: spell.Icon, GreyedInRecast: true, Help: catalog.SpellHelp(id), SpellKind: spell.Kind,
                    MenuIndex: spell.MenuIndex));
            }
            return rows;
        }

        /// <summary>
        /// The job abilities S2C 0x0AC lists, in id order (pet commands, type 2, are under Pet Command, and what an ability's own
        /// list holds is under that ability, <see cref="AbilityListCommands"/>); greyed while in
        /// recast or short of TP, never by the target (retail note D2, 2026-10-12: Chi Blast stays usable with yourself
        /// targeted; the cursor then picks a monster).
        /// </summary>
        public static List<StockUiActionRow> JobAbilityRows(ActionCatalog catalog, StockUiActionState state, StockUiTargetContext? target)
        {
            var rows = new List<StockUiActionRow>();
            for (int id = 0; id < CommandRecord.JobAbilityBase; id++)
            {
                if (!state.HasJobAbility((ushort)id) || catalog.GetJobAbility(id) is not { } record || catalog.JobAbilityName(id) is not { } name) continue;
                if (record.Type is CommandRecord.TraitType or CommandRecord.WeaponSkillType or 2 or 6 or 10) continue;
                if (InOpenableList(state, record.Type)) continue;
                var row = AbilityRow(catalog, state, record, (ushort)id, name);
                if (AbilityListCommands.TryGetValue(id, out int listType))
                {
                    row = row with { Type = StockUiActionType.AbilityList, OpensListType = listType };
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// The job abilities that open lists of their own, by ability id, and the command type each lists (#1340). Retail on local
        /// LandSandBoat, 2026-12-15 (COR99/SCH49 and DNC99/RUN49): each row of Job Abil. below opens an <c>ability</c> window in the
        /// list's place holding these, none of which Job Abil. itself shows.
        /// A list with nothing in it (Stratagems without Light or Dark Arts, Phantom Roll with no roll learned) opens with "No
        /// abilities available.".
        /// </summary>
        public static readonly IReadOnlyDictionary<int, int> AbilityListCommands = new Dictionary<int, int>
        {
            [97] = 8,    // Phantom Roll
            [124] = 9,   // Quick Draw: Fire Shot to Dark Shot, 125-132
            [182] = 11,  // Sambas
            [183] = 12,  // Waltzes
            [198] = 16,  // Jigs
            [199] = 13,  // Steps
            [200] = 14,  // Flourishes I
            [213] = 17,  // Flourishes II
            [223] = StratagemCommandType, // Stratagems
            [263] = 19,  // Flourishes III
            [357] = 21,  // Rune Enchantment
            [379] = 22,  // Ward
            [380] = 23,  // Effusion
        };

        /// <summary>The command type of the Stratagems, whose empty list still shows "Charge 0" (retail, 2026-12-15).</summary>
        public const int StratagemCommandType = 15;

        /// <summary>Whether the abilities of a command type are in the list of an ability the character has, rather than in Job Abil.</summary>
        private static bool InOpenableList(StockUiActionState state, int commandType)
        {
            foreach (var (opener, type) in AbilityListCommands)
            {
                if (type == commandType) return state.HasJobAbility((ushort)opener);
            }
            return false;
        }

        /// <summary>
        /// A job ability's own list (<see cref="AbilityListCommands"/>): the abilities of <paramref name="commandType"/> S2C 0x0AC
        /// lists, in id order.
        /// </summary>
        public static List<StockUiActionRow> AbilityGroupRows(ActionCatalog catalog, StockUiActionState state, int commandType)
        {
            var rows = new List<StockUiActionRow>();
            for (int id = 0; id < CommandRecord.JobAbilityBase; id++)
            {
                if (!state.HasJobAbility((ushort)id) || catalog.GetJobAbility(id) is not { } record || record.Type != commandType
                    || catalog.JobAbilityName(id) is not { } name) continue;
                rows.Add(AbilityRow(catalog, state, record, (ushort)id, name));
            }
            return rows;
        }

        /// <summary>The LandSandBoat ability ids of the pet commands that open lists of their own, and the command type each lists.</summary>
        public static readonly IReadOnlyDictionary<int, int> PetListCommands = new Dictionary<int, int>
        {
            [91] = 6,   // Blood Pact: Rage (retail image-41)
            [172] = 10, // Blood Pact: Ward (image-42)
            [251] = 18, // Ready (BST; PROVISIONAL, by analogy)
        };

        /// <summary>
        /// Pet Command (retail image-40: Assault, Retreat, Release, Blood Pact: Rage, Blood Pact: Ward, Avatar's Favor): the
        /// job abilities of type 2 S2C 0x0AC lists, in id order. Blood Pact: Rage / Ward and Ready open their lists.
        /// </summary>
        public static List<StockUiActionRow> PetCommandRows(ActionCatalog catalog, StockUiActionState state, StockUiTargetContext? target)
        {
            var rows = new List<StockUiActionRow>();
            for (int id = 0; id < CommandRecord.JobAbilityBase; id++)
            {
                if (!state.HasJobAbility((ushort)id) || catalog.GetJobAbility(id) is not { Type: 2 } record || catalog.JobAbilityName(id) is not { } name) continue;
                var row = AbilityRow(catalog, state, record, (ushort)id, name);
                if (PetListCommands.TryGetValue(id, out int listType)) row = row with { Type = StockUiActionType.PetList, OpensListType = listType };
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// A pet command's list: the pet abilities S2C 0x0AC's pet bits name (command 1024 + bit, used as job ability 512 +
        /// bit, LandSandBoat <c>charutils::BuildingCharPetAbilityTable</c>) of one command type: 6 Blood Pact: Rage, 10
        /// Blood Pact: Ward, 18 Ready.
        /// </summary>
        public static List<StockUiActionRow> PetAbilityRows(ActionCatalog catalog, StockUiActionState state, int commandType)
        {
            var rows = new List<StockUiActionRow>();
            for (int bit = 0; bit < TraitBase - PetCommandBase; bit++)
            {
                int command = PetCommandBase + bit;
                if (!state.HasPetAbility((ushort)bit) || catalog.Tables.GetCommand(command) is not { } record || record.Type != commandType
                    || catalog.JobAbilityName(command - CommandRecord.JobAbilityBase) is not { } name) continue;
                var row = AbilityRow(catalog, state, record, (ushort)(command - CommandRecord.JobAbilityBase), name);
                if (commandType == ReadyCommandType)
                {
                    // Ready moves take charges (+0x06), not the whole recast: greyed only without enough charges.
                    // The moves share Ready's recast (102); without a table row for the jobs, Ready's unmerited 3 x 30 s.
                    var charges = row.Charges.HasCharges ? row.Charges
                        : ChargesFor(state, AbilityCharges.ReadyRecastId) is { HasCharges: true } ready ? ready : AbilityCharges.ReadyBase;
                    int left = charges.Charges(row.RecastLeft(state.Now));
                    row = row with { GreyedInRecast = false, Charges = charges };
                    if (row.GreyedReason == null && left < Math.Max(1, record.Charges)) row = row with { GreyedReason = $"{name} needs {Math.Max(1, record.Charges)} charge(s)." };
                }
                if (commandType is 6 or 10)
                {
                    // A blood pact's MP cost is the record's +0x06 (retail image-46: "MP Cost"); greyed without the MP (PROVISIONAL).
                    row = row with { MpCost = record.Charges };
                    if (row.GreyedReason == null && record.Charges > state.CurrentMp) row = row with { GreyedReason = $"You do not have enough MP to use {name}." };
                }
                rows.Add(row);
            }
            return rows;
        }

        /// <summary>
        /// A recast's charge times for the character's jobs and levels and the cut S2C 0x119 sent with it (#365): Ready's
        /// "Charge 3" (retail image-47), the Quick Draw shots and Stratagems. <c>default</c> for a recast without charges.
        /// </summary>
        public static AbilityChargeTimes ChargesFor(StockUiActionState state, int recastId)
        {
            if (!AbilityCharges.IsCharged(recastId)) return default;
            var (calc1, calc2) = state.AbilityRecastCalc(recastId);
            return AbilityCharges.For(recastId, state.MainJob, state.MainJobLevel, state.SubJob, state.SubJobLevel, calc1, calc2);
        }

        public const int ReadyCommandType = 18;

        /// <summary>
        /// One ability's row. Only a command that takes charges (+0x06, <see cref="CommandRecord.Charges"/>) gets charge times:
        /// Sic shares Ready's recast (102) but takes none, so its whole recast holds it back (as LandSandBoat's
        /// <c>char_entity.cpp</c>), and Quick Draw itself (124) is on recast 199, its shots (125-132) on the charged 195.
        /// </summary>
        private static StockUiActionRow AbilityRow(ActionCatalog catalog, StockUiActionState state, CommandRecord record, ushort id, string name)
        {
            var flags = TableTargetFlags.From(record.TargetFlags);
            string? reason = record.TpCost > 0 && state.CurrentTp < record.TpCost ? $"You do not have enough TP to use {name}." : null;
            return new StockUiActionRow(StockUiActionType.JobAbility, id, name, flags, CommandIcon(record), -1,
                EndsAt(state, state.AbilityRecast(record.RecastId)), reason, SmallIcon: record.Icon, GreyedInRecast: true,
                Help: catalog.CommandHelp(record.Id), Charges: record.Charges > 0 ? ChargesFor(state, record.RecastId) : default,
                TpCost: record.TpCost);
        }

        /// <summary>
        /// The weapon skills S2C 0x0AC lists, in id order, greyed while not engaged or under 1000 TP (the capture shows every
        /// weapon skill greyed at 3000 TP out of combat). Not engaged, Confirm prints retail's <see cref="BattleOnlyMessage"/>.
        /// </summary>
        public static List<StockUiActionRow> WeaponSkillRows(ActionCatalog catalog, StockUiActionState state, StockUiTargetContext? target)
        {
            var rows = new List<StockUiActionRow>();
            for (int id = 0; id < 256; id++)
            {
                if (!state.HasWeaponSkill((ushort)id) || catalog.GetWeaponSkill(id) is not { } record || catalog.WeaponSkillName(id) is not { } name) continue;
                var flags = TableTargetFlags.From(record.TargetFlags);
                string? reason = !state.Engaged ? BattleOnlyMessage
                    : state.CurrentTp < WeaponSkillTp ? $"You do not have enough TP to use {name}." : null;
                rows.Add(new StockUiActionRow(StockUiActionType.WeaponSkill, (ushort)id, name, flags, CommandIcon(record), -1, 0, reason,
                    SmallIcon: record.Icon, Help: catalog.CommandHelp(record.Id)));
            }
            return rows;
        }

        /// <summary>The job traits S2C 0x0AC lists (command 1536 + trait id), in id order; never greyed (image-19), help in the bar (image-27).</summary>
        public static List<StockUiActionRow> TraitRows(ActionCatalog catalog, StockUiActionState state)
        {
            var rows = new List<StockUiActionRow>();
            for (int id = 0; id < 256; id++)
            {
                int command = TraitBase + id;
                if (!state.HasTrait((ushort)id) || catalog.Tables.GetCommand(command) is not { } record
                    || catalog.JobAbilityName(command - CommandRecord.JobAbilityBase) is not { } name) continue;
                rows.Add(new StockUiActionRow(StockUiActionType.Trait, (ushort)id, name, ActionTargetFlags.None, CommandIcon(record), -1, 0, null,
                    SmallIcon: record.Icon, Help: catalog.CommandHelp(command)));
            }
            return rows;
        }

        /// <summary>
        /// A command's list icon: its picture (+0x04, Soul Voice 75) when it has one, else its small icon (+0x03, the "Ab"
        /// tiles traits show). Pictures 1000 and up (Inner Strength 1065, Clarion Call 1073) are <see cref="SecondIconGroup"/>'s
        /// (<see cref="PictureImage"/>).
        /// </summary>
        public static int CommandIcon(CommandRecord record) => record.Icon2 >= 0 ? record.Icon2 : record.Icon;

        private static long EndsAt(StockUiActionState state, TimeSpan left) =>
            left > TimeSpan.Zero ? state.Now + (long)(left.TotalSeconds * System.Diagnostics.Stopwatch.Frequency) : 0;

        /// <summary>
        /// Whether an action's target bits allow a command-menu target of this kind. A player may be in your party or
        /// alliance or neither, and a trust yours or another player's, so any of those bits will do; a pet is an outsider
        /// whoever owns it (retail, #811).
        /// </summary>
        public static bool Accepts(ActionTargetFlags flags, StockUiTargetKind kind) => kind switch
        {
            StockUiTargetKind.Self => (flags & ActionTargetFlags.Self) != 0,
            StockUiTargetKind.Player => (flags & (ActionTargetFlags.Party | ActionTargetFlags.Alliance | ActionTargetFlags.Outsider)) != 0,
            StockUiTargetKind.Pet => (flags & (ActionTargetFlags.Pet | ActionTargetFlags.Outsider)) != 0,
            StockUiTargetKind.Trust => (flags & ActionTargetFlags.NoTrust) == 0 && (flags & (ActionTargetFlags.Party | ActionTargetFlags.Outsider)) != 0,
            StockUiTargetKind.Monster => (flags & ActionTargetFlags.Enemy) != 0,
            _ => false,
        };

        /// <summary>A recast as the "Next" line shows it: "m:ss" rounded up ("0:00" when ready), "h:mm:ss" past an hour.</summary>
        public static string FormatRecast(TimeSpan left)
        {
            int seconds = left <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(left.TotalSeconds);
            return seconds >= 3600
                ? string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}")
                : string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
    }
}

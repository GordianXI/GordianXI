// src/Gordian.Engine/Ui/CombatLogFormatter.cs
// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server)
// and Atom0s XiPackets research (https://github.com/atom0s/XiPackets).

using System;
using System.Collections.Generic;
using Gordian.Engine.Actions;
using Gordian.Engine.Events;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// Formatter mapping low-level FFXI combat action packets (0x028) and battle message notifications (0x029/0x02D)
    /// into human-readable in-game combat log entries.
    /// Operates zero-allocation on common paths and adheres to authentic FFXI client message phrasing.
    /// </summary>
    /// <summary>Which part of an action result a log line reports.</summary>
    public enum CombatLogLinePart : byte
    {
        Primary,
        AddedEffect,
        Reaction,
    }

    /// <summary>
    /// One formatted combat line with what it is about: who acts, who takes the result (the target, or the actor of a
    /// reaction such as spikes), the message id and the action's category and resolution.
    /// </summary>
    public readonly record struct CombatLogLine(string Text, uint ActorId, uint TargetId, ushort MessageId, ActionCategory Category,
        ActionResolution Resolution, CombatLogLinePart Part, IReadOnlyList<ChatLogRun>? Runs = null);

    public static class CombatLogFormatter
    {
        /// <summary>
        /// The catalog the action names come from: <paramref name="catalog"/>, else the app's
        /// <see cref="ActionCatalog.Provider"/> (null in tests and without an install, when names fall back to "Spell #N").
        /// </summary>
        private static ActionCatalog? CatalogOrDefault(ActionCatalog? catalog) => catalog ?? ActionCatalog.Provider?.Invoke();

        /// <summary>
        /// A spell's name by id: <paramref name="customResolver"/>, else the client's spell name table (ROM/181/73, row =
        /// spell id) through <see cref="ActionCatalog"/>, else "Spell #N".
        /// </summary>
        public static string ResolveSpellName(ushort spellId, Func<ushort, string?>? customResolver = null, ActionCatalog? catalog = null)
        {
            if (customResolver != null && customResolver(spellId) is { } resolved && !string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
            return CatalogOrDefault(catalog)?.SpellName(spellId) ?? $"Spell #{spellId}";
        }

        /// <summary>
        /// A weapon skill's or monster ability's name by id: <paramref name="customResolver"/>, else through
        /// <see cref="ActionCatalog.CombatSkillName"/> (below 256 the client's command name table, ROM/181/72, row = weapon skill
        /// id; from 256 the monster ability names, file 7035, entry = id - 256), else "Weapon Skill #N".
        /// </summary>
        public static string ResolveWeaponSkillName(ushort wsId, Func<ushort, string?>? customResolver = null, ActionCatalog? catalog = null)
        {
            if (customResolver != null && customResolver(wsId) is { } resolved && !string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
            return CatalogOrDefault(catalog)?.CombatSkillName(wsId) ?? $"Weapon Skill #{wsId}";
        }

        /// <summary>
        /// A job ability's name by id (the id S2C 0x028 and 0x029 carry, LandSandBoat's ability id): <paramref name="customResolver"/>,
        /// else the client's command name table (ROM/181/72, row = 512 + id) through <see cref="ActionCatalog"/>, else "Ability #N".
        /// </summary>
        public static string ResolveAbilityName(ushort abilityId, Func<ushort, string?>? customResolver = null, ActionCatalog? catalog = null)
        {
            if (customResolver != null && customResolver(abilityId) is { } resolved && !string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
            return CatalogOrDefault(catalog)?.JobAbilityName(abilityId) ?? $"Ability #{abilityId}";
        }

        /// <summary>
        /// Formats an inbound S2C 0x029 / 0x02D BattleMessage record into user-facing combat text.
        /// </summary>
        /// <summary>
        /// Retail's difficulty abbreviations by check value - 64 (LandSandBoat's EMobDifficulty: Too Weak, Incredibly
        /// Easy Prey, Easy Prey, Decent Challenge, Even Match, Tough, Very Tough, Incredibly Tough).
        /// </summary>
        private static readonly string[] CheckDifficulty = { "TW", "IEP", "EP", "DC", "EM", "T", "VT", "IT" };

        /// <summary>
        /// A monster check (0x029 message 170-178): "The X seems to be level N (TW)." then, unless both are even,
        /// its defense and evasion. LandSandBoat sends message 174 offset by -1/+1 for high/low defense and -3/+3
        /// for high/low evasion, with the level as the parameter and 64 + difficulty as the value
        /// (<c>packets/c2s/0x0dd_equip_inspect.cpp</c>); the first line is the retail client's rendering of message
        /// 178 on a level-35 Too Weak monster (the maintainer's capture, 2026-09-28), the second lines are retail's
        /// wording. Lines are joined with '\n'.
        /// </summary>
        private static string FormatCheck(string target, ushort messageId, int level, int value)
        {
            int k = messageId - 174;
            int evasion = k >= 2 ? 1 : k <= -2 ? -1 : 0; // +1 low evasion, -1 high evasion
            int defense = k - 3 * evasion;              // +1 low defense, -1 high defense
            int difficulty = value - 64;
            string rating = difficulty >= 0 && difficulty < CheckDifficulty.Length ? $" ({CheckDifficulty[difficulty]})" : string.Empty;
            string first = $"The {target} seems to be level {level}{rating}.";
            if (evasion == 0 && defense == 0) return first;
            string eva = evasion > 0 ? "low" : "high", def = defense > 0 ? "low" : "high";
            string second = evasion != 0 && defense != 0
                ? (evasion == defense ? $"It seems to have {eva} evasion and defense." : $"It seems to have {eva} evasion but {def} defense.")
                : evasion != 0 ? $"It seems to have {eva} evasion." : $"It seems to have {def} defense.";
            return first + "\n" + second;
        }

        /// <summary>
        /// A skill id (LandSandBoat's <c>SkillType</c>: 1 hand-to-hand ... 12 staff, 25-45 ranged, defense and magic skills,
        /// 48 fishing, 49-56 the eight crafts, 57 synergy) as retail words it in "Gemini's bonecraft skill rises 0.1 points."
        /// (lower case, a retail capture 2026-10-07). An unknown id prints as "#N".
        /// </summary>
        public static string SkillName(uint skillId) => skillId switch
        {
            1 => "hand-to-hand", 2 => "dagger", 3 => "sword", 4 => "great sword", 5 => "axe", 6 => "great axe", 7 => "scythe",
            8 => "polearm", 9 => "katana", 10 => "great katana", 11 => "club", 12 => "staff",
            25 => "archery", 26 => "marksmanship", 27 => "throwing", 28 => "guarding", 29 => "evasion", 30 => "shield", 31 => "parrying",
            32 => "divine magic", 33 => "healing magic", 34 => "enhancing magic", 35 => "enfeebling magic", 36 => "elemental magic",
            37 => "dark magic", 38 => "summoning magic", 39 => "ninjutsu", 40 => "singing", 41 => "string instrument", 42 => "wind instrument",
            43 => "blue magic", 44 => "geomancy", 45 => "handbell",
            48 => "fishing", 49 => "woodworking", 50 => "smithing", 51 => "goldsmithing", 52 => "clothcraft", 53 => "leathercraft",
            54 => "bonecraft", 55 => "alchemy", 56 => "cooking", 57 => "synergy", 58 => "riding", 59 => "digging",
            _ => $"#{skillId}",
        };

        /// <summary>A skill gain in tenths as retail prints it: 1 is "0.1", 25 is "2.5".</summary>
        public static string FormatSkillTenths(uint tenths) =>
            $"{tenths / 10}.{tenths % 10}";

        /// <summary>
        /// The basic-message table the S2C 0x029 lines are worded from (message id to decoded message, null when the DAT
        /// or the message is missing): the client's file 7027 (<see cref="ClientMessageTables.BattleMessages"/>), set by
        /// the app. Null (tests, no install): the hand-written text below.
        /// </summary>
        public static Func<int, EventMessage?>? BattleMessages { get; set; }

        /// <summary>
        /// Formats an S2C 0x029 battle message. The text comes from the basic-message table (<paramref name="battleMessages"/>,
        /// else <see cref="BattleMessages"/>) with the packet's Data / Data2 as number parameters 0 / 1 and its caster /
        /// target as message entities 0 / 1; the hand-written text is the fallback when the table or the message is missing,
        /// for the monster check (170-178, worded from a retail capture by <see cref="FormatCheck"/>), and for messages
        /// that read a number the packet does not carry (index 2 and up). Lines are joined with '\n'.
        /// </summary>
        /// <param name="entityTakesArticle">Whether an entity's name takes "the" (a monster's); picks the "[The /]" of the table's lines.</param>
        public static string FormatBattleMessage(
            CombatMessageRecord record,
            Func<uint, string?> resolveEntityName,
            Func<ushort, string?>? resolveSpellName = null,
            Func<ushort, string?>? resolveAbilityName = null,
            Func<uint, bool>? entityTakesArticle = null,
            Func<int, EventMessage?>? battleMessages = null,
            ActionCatalog? catalog = null,
            Func<uint, bool?>? entityIsFemale = null)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(resolveEntityName);
            catalog = CatalogOrDefault(catalog);

            string caster = resolveEntityName(record.CasterId) ?? $"Entity_{record.CasterId:X}";
            string target = resolveEntityName(record.TargetId) ?? $"Entity_{record.TargetId:X}";

            if (record.MessageId is < 170 or > 178
                && (battleMessages ?? BattleMessages)?.Invoke(record.MessageId) is { } message
                && FormatFromTable(message, record, caster, target, resolveSpellName, resolveAbilityName, entityTakesArticle, catalog, entityIsFemale) is { } fromTable)
            {
                return JoinLines(fromTable);
            }

            return record.MessageId switch
            {
                1 => $"{caster} hits {target} for {record.Param} points of damage.",
                2 => $"{caster} casts {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)}.\n{target} takes {record.Value} points of damage.",
                3 => $"{caster} starts casting {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)}.",
                4 => $"{target} is out of range.",
                5 => $"Unable to see {target}.",
                6 => $"{caster} defeats {target}.",
                7 => $"{caster} casts {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)}.\n{target} recovers {record.Value} HP.",
                8 => $"{caster} gains {record.Param} experience points.",
                9 => $"{caster} attains level {record.Param}!",
                11 => $"{caster} falls to level {record.Param}.",
                12 => "Cannot attack. Your target is already claimed.",
                14 => $"{caster}'s attack is countered by {target}. A shadow absorbs the damage.",
                15 => $"{caster} misses {target}.",
                16 => $"{caster}'s casting is interrupted.",
                18 => "Unable to cast spells at this time.",
                19 => $"{caster} calls for help!",
                20 => $"The {target} falls to the ground.",
                22 => "You cannot call for help at this time.",
                24 => $"{target} recovers {record.Param} HP.",
                28 => $"{caster} uses item.",
                29 => $"{caster} is paralyzed.",
                30 => $"{target} anticipates the attack.",
                31 => $"A shadow absorbs the damage and disappears.",
                32 => $"{target} dodges the attack.",
                33 => $"{caster}'s attack is countered by {target}. {caster} takes {record.Param} points of damage.",
                34 => $"{caster} does not have enough MP to cast.",
                36 => $"You lose sight of {target}.",
                37 => "You are too far from the battle to gain experience.",
                38 => $"{target}'s {SkillName(record.Param)} skill rises {FormatSkillTenths(record.Value)} points.",
                43 => $"{caster} readies {ResolveWeaponSkillName((ushort)record.Param, resolveAbilityName, catalog)}.",
                44 => $"{target}'s spikes deal {record.Param} damage to {caster}.",
                47 => $"{caster} cannot cast spells.",
                50 => $"{caster} earns a merit point! (Total: {record.Param})",
                53 => $"{target}'s {SkillName(record.Param)} skill reaches level {record.Value}.",
                67 => $"{caster} scores a critical hit!\n{target} takes {record.Param} points of damage.",
                70 => $"{target} parries {caster}'s attack.",
                75 => $"{caster}'s spell has no effect on {target}.",
                78 => $"{target} is too far away.",
                84 => $"{target} is paralyzed.",
                85 => $"{caster} casts {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)}.\n{target} resists the spell.",
                87 or 88 => "Unable to use job ability.",
                89 => "Unable to use weaponskill.",
                94 => "You must wait longer to perform that action.",
                97 => $"{caster} was defeated by {target}.",
                100 or 101 => $"{caster} uses {ResolveAbilityName((ushort)record.Param, resolveAbilityName, catalog)}.",
                102 or 103 => $"{caster} uses {ResolveAbilityName((ushort)record.Param, resolveAbilityName, catalog)}.\n{target} recovers {record.Value} HP.",
                110 => $"{caster} uses {ResolveAbilityName((ushort)record.Param, resolveAbilityName, catalog)}.\n{target} takes {record.Value} points of damage.",
                114 => $"{caster} casts {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)} on {target}, but the spell fails to take effect.",
                158 => $"{caster} uses ability, but misses.",
                161 => $"Additional effect: {record.Param} HP drained from {target}.",
                162 => $"Additional effect: {record.Param} MP drained from {target}.",
                163 => $"Additional effect: {record.Param} points of damage.",
                >= 170 and <= 178 => FormatCheck(target, record.MessageId, (int)record.Param, (int)record.Value),
                249 => $"The {target}'s strength is impossible to gauge!",
                185 => $"{caster} uses {ResolveWeaponSkillName((ushort)record.Param, resolveAbilityName, catalog)}.\n{target} takes {record.Value} points of damage.",
                186 => $"{caster} uses {ResolveWeaponSkillName((ushort)record.Param, resolveAbilityName, catalog)}. {target} gains effect.",
                187 => $"{caster} uses {ResolveWeaponSkillName((ushort)record.Param, resolveAbilityName, catalog)}.\n{record.Value} HP drained from {target}.",
                188 => $"{caster} uses {ResolveWeaponSkillName((ushort)record.Param, resolveAbilityName, catalog)}, but misses {target}.",
                189 => $"{caster} uses {ResolveWeaponSkillName((ushort)record.Param, resolveAbilityName, catalog)}. No effect on {target}.",
                191 => "The player is unable to use weapon skills.",
                192 => "Not enough TP.",
                224 => $"{caster} uses ability. {target} recovers {record.Param} MP.",
                227 => $"{caster} casts {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)}.\n{record.Value} HP drained from {target}.",
                229 => $"Additional effect: {target} takes {record.Param} additional points of damage.",
                252 => $"{caster} casts {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)}.\nMagic Burst! {target} takes {record.Value} points of damage.",
                253 => $"EXP chain #{record.Value}! {caster} gains {record.Param} experience points.",
                264 => $"{target} takes {record.Param} points of damage.",
                282 => $"{target} evades.",
                317 => $"{caster} uses ability. {target} takes {record.Param} points of damage.",
                324 => $"{caster} uses ability, but misses {target}.",
                327 => $"{caster} starts casting {ResolveSpellName((ushort)record.Param, resolveSpellName, catalog)} on {target}.",
                343 => $"{target}'s effect disappears!",
                352 => $"{caster} ranged attack hits {target} for {record.Param} points of damage.",
                353 => $"{caster} ranged attack scores a critical hit!\n{target} takes {record.Param} points of damage.",
                354 => $"{caster} ranged attack misses {target}.",
                371 => $"{caster} gains {record.Param} limit points.",
                372 => $"Limit chain #{record.Value}! {caster} gains {record.Param} limit points.",
                565 => $"{target} obtains {record.Param} gil.",
                576 => $"{caster} ranged attack hits {target} squarely for {record.Param} points of damage.",
                577 => $"{caster} ranged attack strikes true, pummeling {target} for {record.Param} points of damage!",
                _ => record.Param != 0
                    ? $"{caster} -> {target}: Msg#{record.MessageId} (Param={record.Param}, Val={record.Value})"
                    : $"{caster} -> {target}: Msg#{record.MessageId}"
            };
        }

        /// <summary>
        /// <see cref="FormatBattleMessage"/> as log lines with their styled runs (the table's colour codes and substitutions,
        /// #633); the hand-written fallback text has none.
        /// </summary>
        public static List<ChatLogText> FormatBattleMessageLines(
            CombatMessageRecord record,
            Func<uint, string?> resolveEntityName,
            Func<ushort, string?>? resolveSpellName = null,
            Func<ushort, string?>? resolveAbilityName = null,
            Func<uint, bool>? entityTakesArticle = null,
            Func<int, EventMessage?>? battleMessages = null,
            ActionCatalog? catalog = null,
            Func<uint, bool?>? entityIsFemale = null)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(resolveEntityName);
            if (record.MessageId is < 170 or > 178 && (battleMessages ?? BattleMessages)?.Invoke(record.MessageId) is { } message)
            {
                string caster = resolveEntityName(record.CasterId) ?? $"Entity_{record.CasterId:X}";
                string target = resolveEntityName(record.TargetId) ?? $"Entity_{record.TargetId:X}";
                if (FormatFromTable(message, record, caster, target, resolveSpellName, resolveAbilityName, entityTakesArticle,
                        CatalogOrDefault(catalog), entityIsFemale) is { } fromTable)
                {
                    return fromTable;
                }
            }
            var lines = new List<ChatLogText>();
            foreach (string line in FormatBattleMessage(record, resolveEntityName, resolveSpellName, resolveAbilityName, entityTakesArticle,
                         battleMessages, catalog, entityIsFemale).Split('\n'))
            {
                lines.Add(ChatLogText.Plain(line));
            }
            return lines;
        }

        private static string JoinLines(List<ChatLogText> lines)
        {
            var texts = new string[lines.Count];
            for (int i = 0; i < texts.Length; i++) texts[i] = lines[i].Text;
            return string.Join('\n', texts);
        }

        /// <summary>
        /// A basic-message table line with the packet's values: null when the message is empty or reads a number parameter
        /// the packet does not carry (S2C 0x029 has two, Data and Data2), so the caller falls back to its own text.
        /// </summary>
        private static List<ChatLogText>? FormatFromTable(EventMessage message, CombatMessageRecord record, string caster, string target,
            Func<ushort, string?>? resolveSpellName, Func<ushort, string?>? resolveAbilityName, Func<uint, bool>? entityTakesArticle,
            ActionCatalog? catalog, Func<uint, bool?>? entityIsFemale) =>
            FormatFromTable(message, new[] { unchecked((int)record.Param), unchecked((int)record.Value) }, record.CasterId, caster,
                record.TargetId, target, resolveSpellName, resolveAbilityName, entityTakesArticle, ActionResultFlags.None, catalog, entityIsFemale);

        /// <summary>
        /// A basic-message table message with the given number parameters (none above the last one may be read) and the
        /// actor / target as message entities 0 / 1; <paramref name="flags"/> fill the 0x7F 0x84 modifier code. Null when
        /// the message is empty or reads a number it is not given.
        /// <para>
        /// The "[his/her]" of an entity (0x7F 0x90 / 0x91: block 69, parry 70) is picked by its sex (<paramref name="entityIsFemale"/>,
        /// from its race look); an entity whose sex is not known takes the first word, "his" (#556). Retail does the same: the
        /// maintainer's retail Windower chat logs print "Evisakar parries the Glassy Thinker's attack with her weapon." for a
        /// female player, "The Fomor Ninja parries Tarudrake's attack with her weapon." for a female race-look monster, and
        /// "with his weapon" for every fixed-model monster ("The Vanguard Defender parries ...", "The Satellite Scythes ...").
        /// </para>
        /// </summary>
        private static List<ChatLogText>? FormatFromTable(EventMessage message, int[] numbers, uint casterId, string caster, uint targetId, string target,
            Func<ushort, string?>? resolveSpellName, Func<ushort, string?>? resolveAbilityName, Func<uint, bool>? entityTakesArticle,
            ActionResultFlags flags, ActionCatalog? catalog, Func<uint, bool?>? entityIsFemale)
        {
            if (message.Segments.Count == 0 || ReadsNumberAbove(message, numbers.Length - 1)) return null;
            var context = new SimpleMessageContext(numbers, string.Empty, string.Empty, EventDialogController.NameResolver)
            {
                Entities = new MessageEntity?[]
                {
                    new MessageEntity(caster, entityIsFemale?.Invoke(casterId) ?? false, entityTakesArticle?.Invoke(casterId) ?? false),
                    new MessageEntity(target, entityIsFemale?.Invoke(targetId) ?? false, entityTakesArticle?.Invoke(targetId) ?? false),
                },
                ModifierText = ModifierText(flags),
                ActionNames = (code, id) => code switch
                {
                    0x05 => SkillName(unchecked((uint)id)),
                    0x10 => ResolveSpellName(unchecked((ushort)id), resolveSpellName, catalog),
                    0x16 => ResolveWeaponSkillName(unchecked((ushort)id), resolveAbilityName, catalog),
                    0x8F => ResolveAbilityName(unchecked((ushort)id), resolveAbilityName, catalog),
                    _ => null,
                },
            };
            var lines = EventMessageFormatter.FormatRichLines(message, context);
            foreach (var line in lines)
            {
                if (line.Text.Length > 0) return lines;
            }
            return null;
        }

        /// <summary>
        /// The text of the 0x7F 0x84 code (xi-tools ABILITY_MODIFIERS) for an action result's <c>bit</c> flags: the flag
        /// names XiPackets 0x0028 gives ("Cover!", "Resist!", "Magic Burst!", "Immunobreak!", "Critical Hit!"), each
        /// followed by a space, before the second line of the message ("{7F 84 00}The Wild Rabbit takes ..."). PROVISIONAL:
        /// the spacing and order are not checked against a retail screen.
        /// </summary>
        public static string ModifierText(ActionResultFlags flags)
        {
            if (flags == ActionResultFlags.None) return string.Empty;
            var text = new System.Text.StringBuilder();
            if ((flags & ActionResultFlags.Cover) != 0) text.Append("Cover! ");
            if ((flags & ActionResultFlags.Resist) != 0) text.Append("Resist! ");
            if ((flags & ActionResultFlags.MagicBurst) != 0) text.Append("Magic Burst! ");
            if ((flags & ActionResultFlags.Immunobreak) != 0) text.Append("Immunobreak! ");
            if ((flags & ActionResultFlags.CriticalHit) != 0) text.Append("Critical Hit! ");
            return text.ToString();
        }

        /// <summary>
        /// One part of an S2C 0x028 result from the basic-message table: number parameters 0 the action id (spell, ability,
        /// weapon skill), 1 the result value, 2 the added effect's value, 3 the reaction's value; the actor and target as
        /// message entities 0 / 1. Each line break of the message is its own log line. Null when there is no table, the
        /// message id is 0, or the message is missing, so the caller writes its own text.
        /// </summary>
        private static List<ChatLogText>? ActionLinesFromTable(Func<int, EventMessage?>? table, ushort messageId, CombatActionRecord record,
            in CombatActionResult result, uint targetId, string actor, string target, Func<ushort, string?>? resolveSpellName,
            Func<ushort, string?>? resolveAbilityName, Func<uint, bool>? entityTakesArticle, ActionResultFlags flags, ActionCatalog? catalog,
            Func<uint, bool?>? entityIsFemale)
        {
            if (table == null || messageId == 0 || table(messageId) is not { } message) return null;
            int[] numbers = { unchecked((int)record.ActionId), result.Param, result.ProcParam, result.ReactionParam };
            return FormatFromTable(message, numbers, record.ActorId, actor, targetId, target, resolveSpellName, resolveAbilityName,
                entityTakesArticle, flags, catalog, entityIsFemale);
        }

        /// <summary>Whether any code of <paramref name="message"/> reads a number parameter above <paramref name="highest"/>.</summary>
        private static bool ReadsNumberAbove(EventMessage message, int highest)
        {
            foreach (var segment in message.Segments)
            {
                switch (segment.Kind)
                {
                    case EventMessageSegmentKind.Number:
                    case EventMessageSegmentKind.ActionName:
                    case EventMessageSegmentKind.DateField:
                    case EventMessageSegmentKind.Selector when segment.Code is 0x0C or 0x86 or 0x92:
                        if (segment.Argument > highest) return true;
                        break;
                    case EventMessageSegmentKind.Name when segment.Values is { } values:
                        foreach (int value in values)
                        {
                            if (value > highest) return true;
                        }
                        break;
                }
            }
            return false;
        }

        /// <summary>
        /// Formats an inbound S2C 0x028 CombatAction record into one or more user-facing combat log lines.
        /// </summary>
        public static List<string> FormatAction(
            CombatActionRecord record,
            Func<uint, string?> resolveEntityName,
            Func<ushort, string?>? resolveSpellName = null,
            Func<ushort, string?>? resolveAbilityName = null,
            Func<uint, bool>? entityTakesArticle = null,
            Func<int, EventMessage?>? battleMessages = null,
            ActionCatalog? catalog = null,
            Func<uint, bool?>? entityIsFemale = null)
        {
            var detailed = FormatActionLines(record, resolveEntityName, resolveSpellName, resolveAbilityName, entityTakesArticle, battleMessages, catalog, entityIsFemale);
            var lines = new List<string>(detailed.Count);
            foreach (var line in detailed) lines.Add(line.Text);
            return lines;
        }

        /// <summary>
        /// The lines of <see cref="FormatAction"/> with what each one is about (the entity that takes the result, its
        /// message id and resolution, and whether it is the primary result, an added effect or a reaction), so the log
        /// can pick the line's Font Colors row and window.
        /// <para>
        /// Each part's text comes from the basic-message table (<paramref name="battleMessages"/>, else
        /// <see cref="BattleMessages"/>; XiPackets 0x0028 names file 7027 as the source of the result, proc and reaction
        /// messages) with the action id, result value, proc value and reaction value as number parameters 0-3, and every line
        /// break of a message is its own log line (a critical hit, message 67: "Gemini scores a critical hit!" then "The Wild
        /// Rabbit takes 25 points of damage."). <b>Beyond XiPackets:</b> the parameter numbering, read from the table's
        /// messages (1 "for {12 01} points", 2 "casts {10 00}", 163 "Additional effect: {12 02} points", 44 spikes
        /// "{12 03} points"). Without the table, or for a message id 0, the hand-written text below.
        /// </para>
        /// <para>
        /// A raise being accepted (<see cref="CombatActionRecord.IsRaiseAccept"/>, #812) prints nothing: LandSandBoat sends
        /// it with message 0, and the retail client logs no line for it, neither for the raised character nor for others
        /// (retail client on LandSandBoat, 2026-12-05).
        /// </para>
        /// </summary>
        public static List<CombatLogLine> FormatActionLines(
            CombatActionRecord record,
            Func<uint, string?> resolveEntityName,
            Func<ushort, string?>? resolveSpellName = null,
            Func<ushort, string?>? resolveAbilityName = null,
            Func<uint, bool>? entityTakesArticle = null,
            Func<int, EventMessage?>? battleMessages = null,
            ActionCatalog? catalog = null,
            Func<uint, bool?>? entityIsFemale = null)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentNullException.ThrowIfNull(resolveEntityName);
            if (record.IsRaiseAccept) return new List<CombatLogLine>();
            catalog = CatalogOrDefault(catalog);

            var table = battleMessages ?? BattleMessages;
            var lines = new List<CombatLogLine>(record.Targets.Count);
            string actor = resolveEntityName(record.ActorId) ?? $"Entity_{record.ActorId:X}";

            void AddAll(IEnumerable<ChatLogText> texts, uint about, uint takes, ushort messageId, ActionResolution resolution, CombatLogLinePart part)
            {
                foreach (var text in texts)
                {
                    if (!string.IsNullOrEmpty(text.Text))
                        lines.Add(new CombatLogLine(text.Text, about, takes, messageId, record.Category, resolution, part, text.Runs.Count > 0 ? text.Runs : null));
                }
            }

            static IEnumerable<ChatLogText> Plain(IEnumerable<string> texts)
            {
                foreach (string text in texts) yield return ChatLogText.Plain(text);
            }

            for (int t = 0; t < record.Targets.Count; t++)
            {
                var targetRecord = record.Targets[t];
                uint targetId = targetRecord.TargetId;
                string target = resolveEntityName(targetId) ?? $"Entity_{targetId:X}";

                for (int r = 0; r < targetRecord.Results.Count; r++)
                {
                    var result = targetRecord.Results[r];

                    // A start category's result with no message (an interrupted cast, item or ranged attack: LSB sends the
                    // interrupt FourCC, "spwh", "spit", "splg", with message 0) prints nothing; the interruption's own line
                    // comes as a battle message. Before #633 these fell back to "X acts on X (MagicStart): 0 points."
                    if (result.MessageId == 0 && IsStartCategory(record.Category) && !result.HasProc && !result.HasReaction) continue;

                    // Primary action resolution line(s)
                    var primary = ActionLinesFromTable(table, result.MessageId, record, result, targetId, actor, target,
                            resolveSpellName, resolveAbilityName, entityTakesArticle, result.Flags, catalog, entityIsFemale)
                        ?? Plain(FormatActionResult(record, actor, target, result, resolveSpellName, resolveAbilityName, catalog).Split('\n'));
                    AddAll(primary, record.ActorId, targetId, result.MessageId, result.Resolution, CombatLogLinePart.Primary);

                    // Additional effect proc
                    if (result.HasProc)
                    {
                        // On a weapon skill the proc kind is the skillchain, not an additional effect.
                        var proc = ActionLinesFromTable(table, result.ProcMessageId, record, result, targetId, actor, target,
                                resolveSpellName, resolveAbilityName, entityTakesArticle, ActionResultFlags.None, catalog, entityIsFemale)
                            ?? Plain(new[]
                            {
                                record.Category == ActionCategory.SkillFinish
                                    ? FormatSkillchain(target, result)
                                    : result.ProcParam > 0
                                        ? $"Additional effect: {target} takes {result.ProcParam} points of {result.ProcKind} damage."
                                        : $"Additional effect: {result.ProcKind}.",
                            });
                        AddAll(proc, record.ActorId, targetId, result.ProcMessageId, ActionResolution.Hit, CombatLogLinePart.AddedEffect);
                    }

                    // Spikes / Reaction: the actor takes the damage.
                    if (result.HasReaction)
                    {
                        var react = ActionLinesFromTable(table, result.ReactionMessageId, record, result, targetId, actor, target,
                                resolveSpellName, resolveAbilityName, entityTakesArticle, ActionResultFlags.None, catalog, entityIsFemale)
                            ?? Plain(new[]
                            {
                                result.ReactionKind == ActionReactKind.Counter
                                    ? $"{target} counters {actor}'s attack for {result.ReactionParam} points of damage."
                                    : $"{target}'s {result.ReactionKind} deals {result.ReactionParam} damage to {actor}.",
                            });
                        AddAll(react, targetId, record.ActorId, result.ReactionMessageId, ActionResolution.Hit, CombatLogLinePart.Reaction);
                    }
                }
            }

            return lines;
        }

        /// <summary>The categories that start an action (7 weapon skill / TP move, 8 magic, 9 item, 10 ability, 12 ranged).</summary>
        public static bool IsStartCategory(ActionCategory category) => category is ActionCategory.SkillStart or ActionCategory.MagicStart
            or ActionCategory.ItemStart or ActionCategory.AbilityStart or ActionCategory.RangedStart;

        /// <summary>
        /// The skillchain line of a weapon skill result: LandSandBoat sets the proc kind to the skillchain id, the proc param to
        /// its damage and the proc message to 287 + id (the damage form, "Skillchain: Light. X takes N points of damage") or
        /// 384 + id when the chain heals the target.
        /// </summary>
        public static string FormatSkillchain(string target, in CombatActionResult result) =>
            result.ProcMessageId >= 385
                ? $"Skillchain: {result.Skillchain}. {target} recovers {result.ProcParam} HP."
                : $"Skillchain: {result.Skillchain}. {target} takes {result.ProcParam} points of damage.";

        private static string FormatActionResult(
            CombatActionRecord record,
            string actor,
            string target,
            in CombatActionResult result,
            Func<ushort, string?>? resolveSpellName,
            Func<ushort, string?>? resolveAbilityName,
            ActionCatalog? catalog)
        {
            return record.Category switch
            {
                ActionCategory.BasicAttack => result.Resolution switch
                {
                    ActionResolution.Hit => result.MessageId == 67
                        ? $"{actor} scores a critical hit!\n{target} takes {result.Param} points of damage."
                        : $"{actor} hits {target} for {result.Param} points of damage.",
                    ActionResolution.Miss => $"{actor} misses {target}.",
                    ActionResolution.Parry => $"{target} parries {actor}'s attack.",
                    ActionResolution.Guard => $"{actor} hits {target} for {result.Param} points of damage (guarded).",
                    ActionResolution.Block => $"{actor} hits {target} for {result.Param} points of damage (blocked).",
                    _ => $"{actor} hits {target} for {result.Param} points of damage."
                },

                ActionCategory.RangedFinish => result.Resolution switch
                {
                    ActionResolution.Hit => result.MessageId == 353
                        ? $"{actor} ranged attack scores a critical hit!\n{target} takes {result.Param} points of damage."
                        : $"{actor} ranged attack hits {target} for {result.Param} points of damage.",
                    _ => $"{actor} ranged attack misses {target}."
                },

                ActionCategory.MagicFinish => FormatMagicFinish(actor, target, record.ActionId, result.Param, result.MessageId, resolveSpellName, catalog),

                ActionCategory.SkillFinish => result.Resolution == ActionResolution.Miss || result.MessageId == 188
                    ? $"{actor} uses {ResolveWeaponSkillName((ushort)record.ActionId, resolveAbilityName, catalog)}, but misses {target}."
                    : $"{actor} uses {ResolveWeaponSkillName((ushort)record.ActionId, resolveAbilityName, catalog)}.\n{target} takes {result.Param} points of damage.",

                ActionCategory.AbilityFinish => result.Param > 0
                    ? $"{actor} uses {ResolveAbilityName((ushort)record.ActionId, resolveAbilityName, catalog)}.\n{target} takes {result.Param} points of damage."
                    : $"{actor} uses {ResolveAbilityName((ushort)record.ActionId, resolveAbilityName, catalog)} on {target}.",

                ActionCategory.ItemFinish => $"{actor} uses item on {target}.",

                _ => $"{actor} acts on {target} ({record.Category}): {result.Param} points."
            };
        }

        private static string FormatMagicFinish(
            string actor,
            string target,
            uint spellId,
            int param,
            ushort messageId,
            Func<ushort, string?>? resolveSpellName,
            ActionCatalog? catalog)
        {
            string spell = ResolveSpellName((ushort)spellId, resolveSpellName, catalog);

            // Healing spells (Cure, Curaga, etc.)
            if (messageId == 7 || messageId == 24 || (spellId >= 1 && spellId <= 11))
            {
                return $"{actor} casts {spell}.\n{target} recovers {param} HP.";
            }

            // Resisted / No effect
            if (messageId == 85)
            {
                return $"{actor} casts {spell}.\n{target} resists the spell.";
            }
            if (messageId == 75)
            {
                return $"{actor}'s {spell} has no effect on {target}.";
            }

            // Damage
            return $"{actor} casts {spell}.\n{target} takes {param} points of damage.";
        }
    }
}

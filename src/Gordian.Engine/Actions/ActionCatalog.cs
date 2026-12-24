// src/Gordian.Engine/Actions/ActionCatalog.cs
using System;
using System.Collections.Generic;
using System.Text;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources;

namespace Gordian.Engine.Actions
{
    /// <summary>
    /// The client's target bits on a spell (<see cref="SpellRecord.TargetFlags"/>) or command
    /// (<see cref="CommandRecord.TargetFlags"/>): who the menu's sub-target cursor may land on. In the retail table
    /// (2026-12-07): Cure, Full Cure and Curing Waltz 0x3F, Protect, Shell, Haste, the -na spells and Embrava 0x1D,
    /// Raise, Arise and Tractor 0x9D, Curaga and Regen 0x05, every pet command and Ready move 0x03, Martyr and Devotion
    /// 0x04, Fire / Provoke / every weapon skill 0x20, Escape and every Trust 0x01. No action has 0x40.
    /// What each bit offers was read in retail on local LandSandBoat (#811, 2026-12-06 and -07: Cure, Protect, Raise,
    /// Curaga and Regen from the Magic menu beside players in and out of the party and alliance, their pets, trusts,
    /// monsters and NPCs). <b>Differs from Windower's resources</b>, which call 0x02 "Player" and 0x10 "NPC": no spell
    /// offers a talkable NPC, Cure included. <b>Differs from LandSandBoat:</b> its <c>TARGETTYPE</c> numbers the kinds
    /// differently (enemy 0x04, player 0x10). A typed <c>&lt;st&gt;</c> does not follow these bits at all
    /// (<c>PlayerActionService</c>).
    /// </summary>
    [Flags]
    public enum ActionTargetFlags : ushort
    {
        None = 0,
        Self = 0x01,

        /// <summary>
        /// Your own pet. PROVISIONAL: read from the table (every BST and DRG pet command, Sic, Reward, Spirit Bond and the
        /// Ready moves, has 0x03); in retail your pet is offered by 0x10 as well (Protect, #811).
        /// </summary>
        Pet = 0x02,

        /// <summary>Your party's players and your own trusts; not their pets (retail: Curaga and Regen never offer a pet, #811).</summary>
        Party = 0x04,

        /// <summary>The alliance's other parties' players. PROVISIONAL: retail can't tell it from 0x10 yet, as every spell with it has both (#811).</summary>
        Alliance = 0x08,

        /// <summary>
        /// Everyone else who is on your side: players outside your party and alliance, every pet, your own and those of
        /// party and alliance members included, and other players' trusts (retail, #811: Protect and Raise offer them,
        /// Curaga does not).
        /// </summary>
        Outsider = 0x10,

        Enemy = 0x20,

        /// <summary>
        /// Never a trust, yours or another player's (retail: Raise, which has it, is the only one of these spells that offers
        /// no trust, #811). It does not limit the cursor to KO'd targets.
        /// </summary>
        NoTrust = 0x80,

        /// <summary>
        /// NPCs and doors. GordianXI's own bit, never in the table: no spell offers an NPC (retail, #811). Item use (an item's
        /// NPC bit), Trade and <c>&lt;stnpc&gt;</c> take them.
        /// </summary>
        Npc = 0x100,
    }

    /// <summary>Reads the target bits of the spell and command tables.</summary>
    public static class TableTargetFlags
    {
        /// <summary>The bits GordianXI reads from a table record: 0x01-0x20 and 0x80 (<see cref="ActionTargetFlags.NoTrust"/>).</summary>
        public static ActionTargetFlags From(int tableFlags) => (ActionTargetFlags)(tableFlags & 0xBF);
    }

    /// <summary>Maps target bits between the item DAT's layout and the spell / command tables' (<see cref="ActionTargetFlags"/>).</summary>
    public static class ItemTargetFlags
    {
        /// <summary>
        /// An item record's ValidTargets (the item DAT; the layout of LandSandBoat's <c>TARGETTYPE</c>, src/map/entities/battle_entity.h: 0x01 self,
        /// 0x02 party, 0x04 enemy, 0x08 alliance, 0x10 player, 0x40 NPC) as <see cref="ActionTargetFlags"/>; other bits are dropped. The
        /// player bit takes any other player, party and alliance members included, and with them every pet and trust.
        /// </summary>
        public static ActionTargetFlags ToActionTargets(int validTargets)
        {
            var flags = ActionTargetFlags.None;
            if ((validTargets & 0x01) != 0) flags |= ActionTargetFlags.Self;
            if ((validTargets & 0x02) != 0) flags |= ActionTargetFlags.Party;
            if ((validTargets & 0x04) != 0) flags |= ActionTargetFlags.Enemy;
            if ((validTargets & 0x08) != 0) flags |= ActionTargetFlags.Alliance;
            if ((validTargets & 0x10) != 0) flags |= ActionTargetFlags.Party | ActionTargetFlags.Alliance | ActionTargetFlags.Outsider;
            if ((validTargets & 0x40) != 0) flags |= ActionTargetFlags.Npc;
            return flags;
        }
    }

    /// <summary>What a typed or menu action is: a spell (<c>/ma</c>), a job ability (<c>/ja</c>) or a weapon skill (<c>/ws</c>).</summary>
    public enum ActionKind
    {
        Spell,
        JobAbility,
        WeaponSkill,
        /// <summary>An item used on a target (C2S 0x037), through the sub-target cursor.</summary>
        Item,
        /// <summary>
        /// A monster to fight, picked with the engaged command menu's Switch Target (#770) or <c>/attack &lt;st&gt;</c> (#1648;
        /// its cursor lands on anyone): no area guide, and the cursor is coloured by <c>SubTargetRange.AttackRangeYalms</c>
        /// rather than a table range (PROVISIONAL for <c>/attack &lt;st&gt;</c>: not read on retail).
        /// </summary>
        Attack,
    }

    /// <summary>
    /// The client's spells, job abilities and weapon skills by id and by name: the records of
    /// <see cref="SpellCommandTables"/> (file id 81, ROM/118/114) and their names from the d_msg tables ROM/181/73
    /// (spells, row = spell id) and ROM/181/72 (commands, row = command id: weapon skills at their id, job abilities at
    /// 512 + id), as xi-tools documents them (https://github.com/vekien/xi-tools, <c>docs/dat_index.md</c>). Names are
    /// matched as retail's <c>/ma</c>, <c>/ja</c> and <c>/ws</c> take them: case-insensitive, extra spaces ignored.
    /// </summary>
    public sealed class ActionCatalog
    {
        private readonly Func<int, string?> _spellName;
        private readonly Func<int, string?> _commandName;
        private readonly object _sync = new();
        private Dictionary<string, int>? _spellsByName, _abilitiesByName, _weaponSkillsByName;

        private readonly Func<int, string?>? _spellHelp, _commandHelp;

        public ActionCatalog(SpellCommandTables tables, Func<int, string?> spellName, Func<int, string?> commandName,
            Func<int, string?>? spellHelp = null, Func<int, string?>? commandHelp = null)
        {
            _spellHelp = spellHelp;
            _commandHelp = commandHelp;
            Tables = tables ?? throw new ArgumentNullException(nameof(tables));
            _spellName = spellName ?? throw new ArgumentNullException(nameof(spellName));
            _commandName = commandName ?? throw new ArgumentNullException(nameof(commandName));
        }

        /// <summary>Reads the tables and names from the game's resources; null when the table is missing.</summary>
        public static ActionCatalog? Load(ResourceManager resources)
        {
            ArgumentNullException.ThrowIfNull(resources);
            var bytes = resources.LoadDatBytesByFileId(SpellCommandTables.FileId);
            var tables = bytes != null ? SpellCommandTables.Parse(bytes) : null;
            if (tables == null) return null;
            var monsterNames = new Lazy<ZoneDialogTable?>(() =>
                resources.LoadDatBytesByFileId(ClientMessageTables.MonsterAbilityNamesFileId) is { } file ? ZoneDialogTable.Parse(file) : null);
            return new ActionCatalog(tables,
                id => resources.TryGetString(DMsgCategory.Spells, id, out var name) ? name : null,
                id => resources.TryGetString(DMsgCategory.Abilities, id, out var name) ? name : null,
                id => resources.TryGetString(DMsgCategory.SpellHelp, id, out var help) ? help : null,
                id => resources.TryGetString(DMsgCategory.AbilityHelp, id, out var help) ? help : null)
            {
                MonsterAbilityNames = entry => monsterNames.Value is { } table && entry >= 0 && entry < table.Count ? table.GetPlainText(entry) : null,
            };
        }

        /// <summary>
        /// The session-independent catalog the app provides once the game's resources are known (built on first use);
        /// null in tests and without an install, when only numeric ids are understood.
        /// </summary>
        public static Func<ActionCatalog?>? Provider { get; set; }

        public SpellCommandTables Tables { get; }

        /// <summary>
        /// Command ids from here up are mounts, not job abilities: retail's <c>/ja</c> resolves only ids below 0x700
        /// (xi-tools, <c>docs/dats/ROM_118_114.md</c>).
        /// </summary>
        public const int JobAbilityLimit = 0x700;

        public SpellRecord? GetSpell(int id) => Tables.GetSpell(id);

        /// <summary>A job ability's record (command 512 + <paramref name="abilityId"/>).</summary>
        public CommandRecord? GetJobAbility(int abilityId) => abilityId >= 0 ? Tables.GetCommand(CommandRecord.JobAbilityBase + abilityId) : null;

        /// <summary>A weapon skill's record (command <paramref name="weaponSkillId"/>), when it is one.</summary>
        public CommandRecord? GetWeaponSkill(int weaponSkillId) =>
            weaponSkillId is >= 0 and < CommandRecord.JobAbilityBase && Tables.GetCommand(weaponSkillId) is { Type: CommandRecord.WeaponSkillType } ws ? ws : null;

        public string? SpellName(int id) => Clean(_spellName(id));

        /// <summary>A spell's help line (ROM/181/75, row = spell id), shown in the help bar.</summary>
        public string? SpellHelp(int id) => Clean(_spellHelp?.Invoke(id));

        /// <summary>A command's help line (ROM/181/74, row = command id: traits and abilities alike), shown in the help bar.</summary>
        public string? CommandHelp(int commandId) => Clean(_commandHelp?.Invoke(commandId));

        public string? JobAbilityName(int abilityId) => Clean(_commandName(CommandRecord.JobAbilityBase + abilityId));

        public string? WeaponSkillName(int weaponSkillId) => Clean(_commandName(weaponSkillId));

        /// <summary>
        /// Skill ids from here up are monster abilities (LandSandBoat's mob skill ids), named by the monster ability name
        /// file (<see cref="ClientMessageTables.MonsterAbilityNamesFileId"/>, entry = id - 256); weapon skills stay below.
        /// </summary>
        public const int MonsterAbilityBase = 256;

        /// <summary>The monster ability names by entry (file 7035), or null without them (tests).</summary>
        public Func<int, string?>? MonsterAbilityNames { get; init; }

        /// <summary>A monster ability's name by its LandSandBoat mob skill id (256 and up), or null.</summary>
        public string? MonsterAbilityName(int mobSkillId) =>
            mobSkillId >= MonsterAbilityBase ? Clean(MonsterAbilityNames?.Invoke(mobSkillId - MonsterAbilityBase)) : null;

        /// <summary>
        /// The name the battle messages' 0x7F 0x16 code reads ("{7F 88 00}[The /]{01 01 10} uses {7F 16 00}.", messages 43,
        /// 101, 185-194 of file 7027): a weapon skill below <see cref="MonsterAbilityBase"/>, a monster ability from it up
        /// (#556: "Fafnir uses Diffusion." read the command table's row 688 for a mob skill).
        /// </summary>
        public string? CombatSkillName(int id) => id < MonsterAbilityBase ? WeaponSkillName(id) : MonsterAbilityName(id);

        /// <summary>The name of an action of a kind by its id, or null.</summary>
        public string? Name(ActionKind kind, int id) => kind switch
        {
            ActionKind.Spell => SpellName(id),
            ActionKind.JobAbility => JobAbilityName(id),
            _ => WeaponSkillName(id),
        };

        /// <summary>Finds a spell by name (case-insensitive).</summary>
        public bool TryFindSpell(string name, out SpellRecord spell)
        {
            spell = null!;
            EnsureIndexes();
            if (!_spellsByName!.TryGetValue(Normalize(name), out int id) || Tables.GetSpell(id) is not { } found) return false;
            spell = found;
            return true;
        }

        /// <summary>Finds a job ability by name; <paramref name="abilityId"/> is the id C2S 0x01A and S2C 0x0AC use (command id - 512).</summary>
        public bool TryFindJobAbility(string name, out ushort abilityId, out CommandRecord record)
        {
            abilityId = 0;
            record = null!;
            EnsureIndexes();
            if (!_abilitiesByName!.TryGetValue(Normalize(name), out int command) || Tables.GetCommand(command) is not { } found) return false;
            abilityId = (ushort)(command - CommandRecord.JobAbilityBase);
            record = found;
            return true;
        }

        /// <summary>Finds a weapon skill by name.</summary>
        public bool TryFindWeaponSkill(string name, out ushort weaponSkillId, out CommandRecord record)
        {
            weaponSkillId = 0;
            record = null!;
            EnsureIndexes();
            if (!_weaponSkillsByName!.TryGetValue(Normalize(name), out int command) || Tables.GetCommand(command) is not { } found) return false;
            weaponSkillId = (ushort)command;
            record = found;
            return true;
        }

        /// <summary>Finds an action of a kind by name, or by its number ("/ma 1" stays numeric); the id, or null.</summary>
        public int? Find(ActionKind kind, string name)
        {
            switch (kind)
            {
                case ActionKind.Spell:
                    return TryFindSpell(name, out var spell) ? spell.Id : null;
                case ActionKind.JobAbility:
                    return TryFindJobAbility(name, out ushort ability, out _) ? ability : null;
                default:
                    return TryFindWeaponSkill(name, out ushort ws, out _) ? ws : null;
            }
        }

        /// <summary>A name as the lookups compare it: trimmed, inner runs of spaces collapsed, quotes dropped.</summary>
        public static string Normalize(string name)
        {
            var text = new StringBuilder(name.Length);
            bool space = false;
            foreach (char c in name.Trim().Trim('"'))
            {
                if (char.IsWhiteSpace(c))
                {
                    space = true;
                    continue;
                }
                if (space && text.Length > 0) text.Append(' ');
                space = false;
                text.Append(c);
            }
            return text.ToString();
        }

        private static string? Clean(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            // Unused rows are named "." in retail's tables (xi-tools, docs/menu/records.md).
            return name == "." ? null : name;
        }

        private void EnsureIndexes()
        {
            if (_spellsByName != null) return;
            lock (_sync)
            {
                if (_spellsByName != null) return;
                var spells = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int id = 0; id < Tables.Spells.Count; id++)
                {
                    if (Tables.Spells[id] == null || SpellName(id) is not { } name) continue;
                    spells.TryAdd(Normalize(name), id); // the first record of a name wins
                }

                var abilities = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var weaponSkills = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int id = 0; id < Tables.Commands.Count; id++)
                {
                    var command = Tables.Commands[id];
                    if (command == null || Clean(_commandName(id)) is not { } name) continue;
                    if (id < CommandRecord.JobAbilityBase)
                    {
                        if (command.Type == CommandRecord.WeaponSkillType) weaponSkills.TryAdd(Normalize(name), id);
                    }
                    else if (id < JobAbilityLimit && command.Type is not (CommandRecord.WeaponSkillType or CommandRecord.TraitType))
                    {
                        abilities.TryAdd(Normalize(name), id);
                    }
                }
                _abilitiesByName = abilities;
                _weaponSkillsByName = weaponSkills;
                _spellsByName = spells;
            }
        }
    }
}

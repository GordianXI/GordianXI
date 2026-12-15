// src/Gordian.Core/Resources/Tables/SpellCommandTables.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Containers;

namespace Gordian.Core.Resources.Tables
{
    /// <summary>
    /// The area an action's effect covers: spell record +0x47, command record +0x12 (xi-tools names the command byte "AoE
    /// type"). <b>Beyond xi-tools:</b> the values named from the retail table (2026-11-12): every -ga spell, Curaga, the
    /// Protectra / Shellra line, Advancing March and the other party songs, Horde Lullaby, the Corsair's Rolls, Circle Blade
    /// and Cyclone are <see cref="AroundTarget"/>; the breath and conal monster moves (Poison Breath, Radiant Breath, Sonic
    /// Thrust, Foxfire) are <see cref="Cone"/>; Self-Destruct, Cold Wave, Mysterious Light and the monster self-centred
    /// moves are <see cref="AroundCaster"/>. A few self-only spells (Occultation, Harden Shell) carry radius 15 with shape 0.
    /// </summary>
    public enum AreaOfEffectShape
    {
        /// <summary>Single target.</summary>
        None = 0,

        /// <summary>A circle around the chosen target.</summary>
        AroundTarget = 1,

        /// <summary>A cone in front of the user (breaths, conal moves).</summary>
        Cone = 2,

        /// <summary>A circle around the user.</summary>
        AroundCaster = 3,
    }

    /// <summary>
    /// One spell of the client's spell table (section 0x49 <c>mgc_</c>), decoded. Ids index the d_msg spell names
    /// (ROM/181/73) and the server's spell ids.
    /// </summary>
    /// <param name="Kind">1 white, 2 black, 3 summoning, 4 ninjutsu, 5 song, 6 blue, 7 geomancy, 8 trust.</param>
    /// <param name="Element">0 fire ... 7 dark, 15 none.</param>
    /// <param name="Skill">The skill id (33 healing magic, 36 elemental magic ...).</param>
    /// <param name="CastQuarters">Cast time in quarter seconds (Cure: 8 = 2 s).</param>
    /// <param name="RecastQuarters">Recast in quarter seconds (Cure: 20 = 5 s).</param>
    /// <param name="JobLevels">Level per job in job order (0 none, 1 WAR ... 22 RUN, 23 MON); <see cref="SpellRecord.CannotLearn"/> when the job cannot learn it.</param>
    /// <param name="MenuIndex">
    /// +0x3E (u16): an index that keeps each kind in one block (white 1-196, black 197-389, ninjutsu 390-432, geomancy
    /// 433-492, blue 512-708, summoning 709-730, songs 731-843, trust 844-972): the key retail's Auto sorts a spell list by,
    /// as xi-tools says (#1174: Gemini's <c>mix.dat</c> after Auto on Black and White Magic, local LandSandBoat, 2026-12-13).
    /// A list never Auto-sorted keeps spell id order (#836: retail on local LandSandBoat, 2026-12-06).
    /// </param>
    /// <param name="Range">
    /// +0x45 (u8), the casting range index (Cure 12, Horde Lullaby 11, self-only spells 15). <b>Beyond xi-tools</b>, which
    /// lists +0x44 onward as flags: the byte is the spell twin of the command record's range at +0x10. The index maps to
    /// yalms through a table (12 = 20 yalms; <c>SubTargetRange.RangeYalms</c> in the engine), paired with LandSandBoat's
    /// <c>spell_list.spell_range</c> and <c>abilities.range</c> for every record (2026-11-15).
    /// </param>
    /// <param name="AoeRadius">
    /// +0x46 (u8), the area-of-effect radius index (0 single target): Curaga, Diaga, Protectra and Advancing March 8, Horde
    /// Lullaby 3, the -ga spells of the Paralyga line 11. <b>Beyond xi-tools</b>; the twin of the command record's +0x11.
    /// </param>
    /// <param name="AoeShape">+0x47 (u8): see <see cref="AreaOfEffectShape"/>. <b>Beyond xi-tools</b>; the twin of the command record's +0x12.</param>
    public sealed record SpellRecord(int Id, int Kind, int Element, int TargetFlags, int Skill, int MpCost, int CastQuarters,
        int RecastQuarters, IReadOnlyList<int> JobLevels, int MenuIndex, int Icon, int Icon2 = 0xFFFF,
        int Range = 0, int AoeRadius = 0, AreaOfEffectShape AoeShape = AreaOfEffectShape.None)
    {
        /// <summary>The <see cref="JobLevels"/> value of a job that cannot learn the spell.</summary>
        public const int CannotLearn = 0xFFFF;

        /// <summary>The level at which <paramref name="job"/> learns the spell, or null when it cannot.</summary>
        public int? LevelFor(int job) => job >= 0 && job < JobLevels.Count && JobLevels[job] != CannotLearn ? JobLevels[job] : null;
    }

    /// <summary>
    /// One record of the client's command table (section 0x53 <c>comm</c>): weapon skills at their id, job abilities at
    /// 512 + id. Only the fields checked against the retail data are named.
    /// </summary>
    /// <param name="Type">1 job ability, 2 pet ability, 3 weapon skill, 4 job trait, 6 Blood Pact: Rage, 8 Corsair's Roll, ... (xi-tools).</param>
    /// <param name="RecastId">
    /// The recast timer the ability shares (+0x08, u16): the <c>TimerId</c> S2C 0x119 reports its recast under.
    /// <b>Beyond xi-tools:</b> xi-tools leaves +0x08 unnamed; on the retail table (2026-10-11) it equals LandSandBoat's
    /// <c>abilities.recastId</c> for every ability checked (Mighty Strikes 0, Berserk 1, Warcry 2, Defender 3, Provoke 5,
    /// Chakra 15, Boost 16, Steal 60, Flee 62, Hide 63; the waltzes 217). Weapon skills carry an unrelated value there.
    /// </param>
    /// <param name="Charges">
    /// +0x06 (i16), which xi-tools names the charges required: for a Ready move the charges it takes, and for a blood pact
    /// its MP cost. <b>Beyond xi-tools:</b> checked 2026-10-12 against the blood pacts' MP costs (Healing Ruby 6, Poison Nails
    /// 11, Shining Ruby 44, Healing Ruby II 124; retail image-46 shows a pact's "MP Cost" from it); the astral flow pacts read 0.
    /// </param>
    /// <param name="TpCost">TP the command costs (+0x0C, i16; -1 for none: weapon skills read -1 and take 1000 TP by rule).</param>
    /// <param name="AoeRadius">
    /// +0x11 (u8), the area-of-effect radius index, as xi-tools names it (0 single target): the Corsair's Rolls 7, Cyclone
    /// and Holy Circle 8, Circle Blade 3, Warcry and Benediction 10. Same index as <see cref="SpellRecord.AoeRadius"/>.
    /// </param>
    /// <param name="AoeShape">+0x12 (u8), xi-tools' "AoE type": see <see cref="AreaOfEffectShape"/>.</param>
    public sealed record CommandRecord(int Id, int Type, int Icon, int TargetFlags, int Range, int RecastId = 0, int TpCost = -1, int Icon2 = -1, int Charges = 0,
        int AoeRadius = 0, AreaOfEffectShape AoeShape = AreaOfEffectShape.None)
    {
        /// <summary>The <see cref="Type"/> of a weapon skill.</summary>
        public const int WeaponSkillType = 3;

        /// <summary>The <see cref="Type"/> of a job trait (listed, not used).</summary>
        public const int TraitType = 4;

        /// <summary>Command ids from here up are job abilities (512 + the ability id the server knows).</summary>
        public const int JobAbilityBase = 512;
    }

    /// <summary>
    /// The client's spell and command tables: file id 81 (<c>ROM/118/114</c>, a "menu" container) holds section 0x49
    /// <c>mgc_</c> (1024 spell records of 0x64 bytes) and section 0x53 <c>comm</c> (2816 command records of 0x30 bytes),
    /// beside three 0x04 tables (<c>mnc2</c>, <c>mon_</c>, <c>levc</c>, not read).
    /// <para>
    /// Every record is scrambled on its own: bytes 0x02, 0x0B and 0x0C are stored plain, and the other bytes are rotated
    /// right by an amount the three plain bytes pick, so decoding rotates them left by
    /// <c>{1, 7, 2, 6, 3}[|popcount(b02) + popcount(b0C) - popcount(b0B)| mod 5]</c>. The scheme, the record sizes and
    /// the field offsets are referenced from xi-tools (https://github.com/vekien/xi-tools, <c>docs/dats/ROM_118_114.md</c>);
    /// the spell fields were checked against the retail table on 2026-10-10 (Cure: white, light, healing magic, 8 MP,
    /// cast 2 s, recast 5 s, WHM 1 / RDM 3 / PLD 5; Fire: black, fire, elemental, 7 MP, BLM 13 / RDM 19; Sleep (253):
    /// enfeebling, dark, 19 MP, BLM 20 / RDM 25). Of the command fields, id, type, icon, targets, range, the recast id
    /// (+0x08, see <see cref="CommandRecord.RecastId"/>), the TP cost (+0x0C, Curing Waltz 200) and the area of effect
    /// (+0x11 / +0x12, and the spell's +0x45-+0x47; #356) were checked; the rest
    /// are not exposed (the level byte xi-tools names at +0x0F is set only on the Monstrosity moves, records 1792 and
    /// up; see docs/world/dat-files.md). ROM/118/116 is an older copy of both tables with the names inside, not read.
    /// </para>
    /// </summary>
    public sealed class SpellCommandTables
    {
        /// <summary>The English file id (resolves to ROM/118/114).</summary>
        public const int FileId = 81;

        public const int SpellRecordSize = 0x64;
        public const int CommandRecordSize = 0x30;

        private static readonly int[] Rotations = { 1, 7, 2, 6, 3 };

        private SpellCommandTables(IReadOnlyList<SpellRecord?> spells, IReadOnlyList<CommandRecord?> commands)
        {
            Spells = spells;
            Commands = commands;
        }

        /// <summary>Spell records by spell id; null for an empty (all-zero) record.</summary>
        public IReadOnlyList<SpellRecord?> Spells { get; }

        /// <summary>Command records by command id; null for an empty record.</summary>
        public IReadOnlyList<CommandRecord?> Commands { get; }

        /// <summary>The spell with this id, or null.</summary>
        public SpellRecord? GetSpell(int id) => id >= 0 && id < Spells.Count ? Spells[id] : null;

        /// <summary>The command with this id, or null.</summary>
        public CommandRecord? GetCommand(int id) => id >= 0 && id < Commands.Count ? Commands[id] : null;

        /// <summary>Decodes the tables; null when the buffer has neither section.</summary>
        public static SpellCommandTables? Parse(ReadOnlySpan<byte> file)
        {
            var spells = new List<SpellRecord?>();
            var commands = new List<CommandRecord?>();
            bool found = false;
            Span<byte> record = stackalloc byte[SpellRecordSize];
            foreach (var header in DatSectionWalker.ReadHeaders(file))
            {
                if (header.DataOffset + header.DataSizeBytes > file.Length) continue;
                var payload = file.Slice(header.DataOffset, header.DataSizeBytes);
                if (header.TypeCode == DatSectionType.SpellList)
                {
                    found = true;
                    for (int at = 0; at + SpellRecordSize <= payload.Length; at += SpellRecordSize)
                    {
                        var r = record.Slice(0, SpellRecordSize);
                        payload.Slice(at, SpellRecordSize).CopyTo(r);
                        spells.Add(IsEmpty(r) ? null : ReadSpell(Unscramble(r)));
                    }
                }
                else if (header.TypeCode == DatSectionType.AbilityList)
                {
                    found = true;
                    for (int at = 0; at + CommandRecordSize <= payload.Length; at += CommandRecordSize)
                    {
                        var r = record.Slice(0, CommandRecordSize);
                        payload.Slice(at, CommandRecordSize).CopyTo(r);
                        commands.Add(IsEmpty(r) ? null : ReadCommand(Unscramble(r)));
                    }
                }
            }
            return found ? new SpellCommandTables(spells, commands) : null;
        }

        /// <summary>Undoes a record's rotation in place (the bytes at 0x02, 0x0B and 0x0C stay as they are) and returns it.</summary>
        public static Span<byte> Unscramble(Span<byte> record)
        {
            if (record.Length <= 0x0C) return record;
            int shift = Rotations[Math.Abs(BitOperations.PopCount(record[0x02]) + BitOperations.PopCount(record[0x0C])
                - BitOperations.PopCount(record[0x0B])) % Rotations.Length];
            for (int i = 0; i < record.Length; i++)
            {
                if (i is 0x02 or 0x0B or 0x0C) continue;
                byte b = record[i];
                record[i] = (byte)((b << shift) | (b >> (8 - shift)));
            }
            return record;
        }

        /// <summary>Scrambles a decoded record in place (the inverse of <see cref="Unscramble"/>), for tests.</summary>
        public static Span<byte> Scramble(Span<byte> record)
        {
            if (record.Length <= 0x0C) return record;
            int shift = Rotations[Math.Abs(BitOperations.PopCount(record[0x02]) + BitOperations.PopCount(record[0x0C])
                - BitOperations.PopCount(record[0x0B])) % Rotations.Length];
            for (int i = 0; i < record.Length; i++)
            {
                if (i is 0x02 or 0x0B or 0x0C) continue;
                byte b = record[i];
                record[i] = (byte)((b >> shift) | (b << (8 - shift)));
            }
            return record;
        }

        private static bool IsEmpty(ReadOnlySpan<byte> record) => record.IndexOfAnyExcept((byte)0) < 0;

        private static SpellRecord ReadSpell(ReadOnlySpan<byte> r)
        {
            var levels = new int[24];
            for (int j = 0; j < levels.Length; j++) levels[j] = BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x0E + j * 2));
            return new SpellRecord(
                Id: BinaryPrimitives.ReadUInt16LittleEndian(r),
                Kind: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x02)),
                Element: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x04)),
                TargetFlags: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x06)),
                Skill: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x08)),
                MpCost: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x0A)),
                CastQuarters: r[0x0C],
                RecastQuarters: r[0x0D],
                JobLevels: levels,
                MenuIndex: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x3E)),
                Icon: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x40)),
                Icon2: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x42)),
                Range: r[0x45],
                AoeRadius: r[0x46],
                AoeShape: (AreaOfEffectShape)r[0x47]);
        }

        private static CommandRecord ReadCommand(ReadOnlySpan<byte> r) => new(
            Id: BinaryPrimitives.ReadUInt16LittleEndian(r),
            Type: r[0x02],
            Icon: r[0x03],
            TargetFlags: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x0A)),
            Range: r[0x10],
            RecastId: BinaryPrimitives.ReadUInt16LittleEndian(r.Slice(0x08)),
            TpCost: BinaryPrimitives.ReadInt16LittleEndian(r.Slice(0x0C)),
            Icon2: BinaryPrimitives.ReadInt16LittleEndian(r.Slice(0x04)),
            Charges: BinaryPrimitives.ReadInt16LittleEndian(r.Slice(0x06)),
            AoeRadius: r[0x11],
            AoeShape: (AreaOfEffectShape)r[0x12]);
    }
}

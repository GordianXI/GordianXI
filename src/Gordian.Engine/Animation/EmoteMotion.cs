// src/Gordian.Engine/Animation/EmoteMotion.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;

namespace Gordian.Engine.Animation
{
    /// <summary>
    /// The emote motions of the player races (<c>/clap</c>, <c>/bow</c>...), as an event plays them on an entity with opcode
    /// 0x6E (XiEvents OpCodes/0x006E, SetEntityEmoteAnimation). Each race keeps them in six motion DATs from its emote file
    /// number on (Hume male 32040 = ROM/32/40), eight routines <c>em00</c>-<c>em07</c> each playing one clip as its body
    /// parts (<c>clp?</c>): parts 0 and 1 in that file, the waist part 2 in the file six numbers on. Emote slot n is file
    /// n / 8, routine n % 8. File numbers referenced from xi-tools (src/xi/entity/anim/xi_export.py, _EMOTE_MOTION_FILE,
    /// from the FFXI model viewer's LoadMotion tables); the routines and clips were read from the retail DATs (2026-10-01).
    /// </summary>
    public static class EmoteMotion
    {
        /// <summary>The routine name an emote bank gives its one routine (the DATs' own <c>em0n</c> repeat in every file).</summary>
        public static string RoutineName(int emote) => $"emote{emote}";

        /// <summary>
        /// The emote slot an emote id plays (the ids of C2S 0x05D and LandSandBoat's <c>Emote</c> enum: 0 point, 1 bow,
        /// 2 salute, 3 kneel ... 13 clap). Read from the clips each slot plays (slot 0 <c>bow</c>, 1 <c>poi</c>, 2-4 the
        /// three salutes <c>sl1</c>-<c>sl3</c>, 5 <c>kne</c>, 6 <c>lau</c>, ... 15 <c>clp</c>): from kneel on, slot = id + 2.
        /// The salute variant is taken from <paramref name="variant"/> (presumably the nation; not verified). -1 when none.
        /// </summary>
        public static int Slot(int emote, int variant) => emote switch
        {
            0 => 1,
            1 => 0,
            2 => 2 + Math.Clamp(variant, 0, 2),
            >= 3 and <= 45 => emote + 2,
            _ => -1,
        };

        /// <summary>The emote motion file number (folder * 1000 + file) of a race, 0 for none.</summary>
        public static int FileNumber(CharacterRace race) => CharacterEquipmentResolver.GetRetailRaceIndex(race) switch
        {
            0 => 32040,
            1 => 37013,
            2 => 41114,
            3 => 46075,
            4 => 51037,
            5 => 51071,
            6 => 56041,
            7 => 61008,
            _ => 0,
        };

        /// <summary>
        /// Loads one emote of a race as an event motion bank with the single routine <see cref="RoutineName"/>, its clips
        /// joined from the part files. Null when the race has no emote files or the slot plays nothing (face-only emotes
        /// such as <c>/smile</c>).
        /// </summary>
        public static EventMotionBank? LoadBank(CharacterRace race, int emote, int variant, Func<string, byte[]?> loadPath)
        {
            ArgumentNullException.ThrowIfNull(loadPath);
            int fileNumber = FileNumber(race);
            int slot = Slot(emote, variant);
            if (fileNumber == 0 || slot < 0) return null;
            int file = fileNumber + slot / 8;
            if (loadPath(CharacterEquipmentResolver.MotFileNoToPath(file)) is not { } main) return null;
            return Bank(file, main, loadPath(CharacterEquipmentResolver.MotFileNoToPath(file + 6)), slot % 8, RoutineName(emote));
        }

        /// <summary>
        /// Routine <c>em0</c><paramref name="routine"/> of an emote file as a bank's one routine named <paramref name="name"/>,
        /// with the file's clips and its waist part's (<paramref name="waist"/>); null when the routine plays nothing.
        /// </summary>
        private static EventMotionBank? Bank(int file, byte[] main, byte[]? waist, int routine, string name)
        {
            var container = EntityModelLoader.ParseDatContainer(main, $"Emote_{file}");
            string own = $"em{routine:D2}";
            RawMotionRoutine? found = null;
            foreach (var r in container.Routines)
            {
                if (r.Name == own) found = r;
            }
            if (found == null || found.Commands.Count == 0) return null;
            var clips = new List<AnimationClip>(container.Animations);
            if (waist != null) clips.AddRange(EntityModelLoader.ParseDatContainer(waist, $"Emote_{file}_waist").Animations);
            return new EventMotionBank(file, clips, new[] { found with { Name = name } });
        }

        #region Player emotes (S2C 0x05A)

        /// <summary>
        /// The first file id of a race's emote motion block in the client's file table (FTABLE): file index <c>i</c> of the
        /// block is <c>block + i</c>, its waist part <c>block + 64 + i</c> (<see cref="WaistBlockOffset"/>) and the robe-body
        /// waist part <c>block + 128 + i</c>. Indices: 0-5 the first emote set (<see cref="FileNumber"/>'s six files), 6-8 the
        /// seated emotes, 9 <c>/hurray</c>, 10 an event crouch, 11 <c>/toss</c>, 12 the dances, 13 <c>/bell</c>, 14-16 more bell
        /// files, 17 the WAR / MNK job emotes, 18-26 the job pairs WHM / BLM to DNC / SCH, 27 GEO / RUN, 29 the chair set.
        /// Read from the retail FTABLE (Hume male: 10056 = ROM/32/40, 10065 = ROM/136/119, 10068 = ROM/198/3, 10074 =
        /// ROM/259/111, 10083 = ROM/338/97; Elvaan female's dances 19596 = ROM/197/88), 2026-12-10 (#1018).
        /// <b>Beyond xi-tools</b>, which lists the first set's files only.
        /// </summary>
        public static int EmoteBlockFileId(CharacterRace race) => CharacterEquipmentResolver.GetRetailRaceIndex(race) switch
        {
            0 => 10056,
            1 => 13232,
            2 => 16408,
            3 => 19584,
            4 => 22760,
            5 => 22984,
            6 => 26160,
            7 => 29336,
            _ => 0,
        };

        /// <summary>The distance from a file of the emote block to its waist part (see <see cref="EmoteBlockFileId"/>).</summary>
        public const int WaistBlockOffset = 64;

        /// <summary>The block indices (<see cref="EmoteBlockFileId"/>) of <c>/hurray</c>, <c>/toss</c>, the dances, the bell and the job emote files.</summary>
        public const int HurrayFile = 9, TossFile = 11, DanceFile = 12, BellFile = 13, WarriorMonkFile = 17, JobPairFile = 18, GeomancerRuneFencerFile = 27;

        /// <summary>The last job emote id: job <c>j</c> echoes as <see cref="EmoteId.Job"/> + <c>j</c> - 1 (RUN, 22: 95).</summary>
        public const int LastJobEmote = (int)EmoteId.Job + 21;

        /// <summary>
        /// Where a player emote (S2C 0x05A's <c>MesNum</c>) plays from: file <paramref name="FileIndex"/> of the race's emote
        /// block, routine <c>em0</c><paramref name="Routine"/>.
        /// </summary>
        public readonly record struct PlayerEmoteMotion(int FileIndex, int Routine)
        {
            /// <summary>The slot in the block's numbering (8 routines a file).</summary>
            public int Slot => FileIndex * 8 + Routine;

            /// <summary>True for the job emotes, whose routine starts a package of its own (motions, particles, sounds).</summary>
            public bool IsPackage => FileIndex >= WarriorMonkFile && FileIndex <= GeomancerRuneFencerFile;
        }

        /// <summary>
        /// The motion of player emote <paramref name="emote"/> with the echo's <paramref name="param"/> (the nation for
        /// <c>/salute</c>, the bell's note) and, for <c>/hurray</c>, the main weapon's skill (<paramref name="weaponSkill"/>,
        /// 0 unarmed). Null when retail plays no motion. Mostly the event slot (<see cref="Slot"/>), except where the retail
        /// client plays another one for the command (recorded beside each other on LSB, Elvaan female, 2026-12-10, #1017):
        /// <c>/huh</c> plays <c>/amazed</c>'s shrug (slot 24, <c>why</c>; the event slot 39 is a crouch events use),
        /// <c>/doubt</c> the short <c>pok</c> routine of slot 19 (110 ticks), <c>/sulk</c> <c>/sigh</c>'s turn (slot 21), and
        /// <c>/slap</c> nothing. <b>Beyond XiPackets / LandSandBoat</b>, which name the commands only.
        /// </summary>
        public static PlayerEmoteMotion? PlayerMotion(int emote, int param, int weaponSkill = 0)
        {
            int slot = emote switch
            {
                (int)EmoteId.Slap => -1,
                (int)EmoteId.Doubt => 19,
                (int)EmoteId.Sulk => 21,
                (int)EmoteId.Huh => 24,
                (int)EmoteId.Hurray => HurrayFile * 8 + HurrayVariant(param == 0 ? 0 : weaponSkill),
                (int)EmoteId.Toss => TossFile * 8,
                >= (int)EmoteId.Dance1 and <= (int)EmoteId.Dance4 => DanceFile * 8 + emote - (int)EmoteId.Dance1,
                (int)EmoteId.Bell => BellFile * 8 + (param is >= 0 and < 8 ? param : 0),
                >= (int)EmoteId.Job and <= LastJobEmote => JobSlot(emote - (int)EmoteId.Job + 1),
                _ => Slot(emote, param),
            };
            return slot < 0 ? null : new PlayerEmoteMotion(slot / 8, slot % 8);
        }

        /// <summary>
        /// The slot of job <paramref name="job"/>'s emote (WAR 1 ... RUN 22): WAR and MNK in file 17, then two jobs a file in job
        /// order from WHM / BLM (file 18) to DNC / SCH (file 26), the first job <c>em00</c> and the second <c>em01</c> (BST / BRD
        /// file 21: <c>em00</c> links <c>bst0</c>, <c>em01</c> <c>brd0</c>), GEO / RUN in file 27. Read from the retail DATs'
        /// routine links, 2026-12-10 (#1018).
        /// </summary>
        public static int JobSlot(int job) => job switch
        {
            1 or 2 => WarriorMonkFile * 8 + job - 1,
            >= 3 and <= 20 => (JobPairFile + (job - 3) / 2) * 8 + (job - 3) % 2,
            21 or 22 => GeomancerRuneFencerFile * 8 + job - 21,
            _ => -1,
        };

        /// <summary>
        /// The <c>/hurray</c> routine (<c>em00</c>-<c>em06</c>, clips <c>ye0</c>-<c>ye6</c>) for the main weapon's skill (item
        /// table skill: 1 hand-to-hand, 2 dagger, 3 sword, 4 great sword, 5 axe, 6 great axe, 7 scythe, 8 polearm, 9 katana,
        /// 10 great katana, 11 club, 12 staff; 0 unarmed). Each routine draws the weapon from where it hangs: matched by
        /// comparing the seven clips with each weapon's own draw clip (<c>in?1</c>) on the Elvaan female and Hume male
        /// skeletons (the draw of the sword pack is <c>ye0</c>'s opening within 7°, the axe's <c>ye1</c>'s, the great sword's
        /// <c>ye4</c>'s, the polearm's and great axe's <c>ye5</c>'s, hand-to-hand <c>ye3</c>'s), and against retail recordings
        /// of each weapon on LSB, 2026-12-10 (#1017). Katana (<c>ye2</c>), great katana (<c>ye0</c>: drawn from the hip as
        /// the sword is, checked beside retail) and unarmed (<c>ye6</c>) match no draw clip; they follow the recordings. <b>Beyond XiPackets</b>, which says only that a non-zero <c>Param</c>
        /// plays the armed motion.
        /// </summary>
        public static int HurrayVariant(int weaponSkill) => weaponSkill switch
        {
            0 => 6,
            1 => 3,
            2 or 3 or 10 or 11 => 0,
            5 => 1,
            4 => 4,
            6 or 7 or 8 or 12 => 5,
            9 => 2,
            _ => 0,
        };

        /// <summary>The routine name a player emote bank gives its one routine (unique per file and routine).</summary>
        public static string PlayerRoutineName(PlayerEmoteMotion motion) => $"pemote{motion.Slot}";

        /// <summary>
        /// Loads a body-only player emote of a race (not a <see cref="PlayerEmoteMotion.IsPackage"/>) as an event motion bank
        /// with the single routine <see cref="PlayerRoutineName"/>, its clips joined with the waist part. Null when the race
        /// has no block or the routine plays nothing.
        /// </summary>
        public static EventMotionBank? LoadPlayerBank(CharacterRace race, PlayerEmoteMotion motion, Func<int, byte[]?> loadFile)
        {
            ArgumentNullException.ThrowIfNull(loadFile);
            int block = EmoteBlockFileId(race);
            if (block == 0) return null;
            int file = block + motion.FileIndex;
            if (loadFile(file) is not { } main)
            {
                GordianLog.Warn(LogCategories.Emote, $"Emote slot {motion.Slot} of {race}: file {file} could not be read.");
                return null;
            }
            return Bank(file, main, loadFile(file + WaistBlockOffset), motion.Routine, PlayerRoutineName(motion));
        }

        #endregion
    }
}

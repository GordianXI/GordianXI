// src/Gordian.Core/Resources/Tables/CharacterEquipmentResolver.cs
using System;
using System.IO;
using Gordian.Core.Resources.Containers;

namespace Gordian.Core.Resources.Tables
{
    /// <summary>
    /// Playable character races matching FFXI protocol look specifications.
    /// </summary>
    public enum CharacterRace : byte
    {
        Unknown = 0,
        HumeMale = 1,
        HumeFemale = 2,
        ElvaanMale = 3,
        ElvaanFemale = 4,
        TaruMale = 5,
        TaruFemale = 6,
        Mithra = 7,
        Galka = 8,

        /// <summary>NPC-only child race: Mithra kitten.</summary>
        MithraChild = 29,

        /// <summary>NPC-only child race: girl (Hume and Elvaan variants).</summary>
        GirlChild = 30,

        /// <summary>NPC-only child race: boy (Hume and Elvaan variants).</summary>
        BoyChild = 31
    }

    /// <summary>
    /// Visual equipment and model appearance slots.
    /// </summary>
    public enum CharacterSlot : byte
    {
        Face = 0,
        Head = 1,
        Body = 2,
        Hands = 3,
        Legs = 4,
        Feet = 5,
        Main = 6,
        Sub = 7,
        Ranged = 8
    }

    /// <summary>
    /// Resolves character equipment slots (Race, Slot, ModelId) and monster/NPC models
    /// to FFXI master file IDs.
    /// Protocol tables referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
    /// </summary>
    public static class CharacterEquipmentResolver
    {
        private readonly record struct GearGroup(int BaseFileId, int Count);

        // Retail FFXI gear tables mapping (Race, Slot) -> list of [base_file_id, count] groups.
        private static readonly (int Base, int Count)[][] HumeMaleGear =
        {
            new[] { (7080, 32) }, // Face
            new[] { (7112, 256), (63323, 48), (63371, 16), (71247, 256), (98787, 32), (102961, 64) }, // Head
            new[] { (7368, 256), (63387, 48), (63435, 16), (71503, 256), (98819, 32), (103025, 64) }, // Body
            new[] { (7624, 256), (63451, 48), (63499, 16), (71759, 256), (98851, 32), (103089, 64) }, // Hands
            new[] { (7880, 256), (63515, 48), (63563, 16), (72015, 256), (98883, 32), (103153, 64) }, // Legs
            new[] { (8136, 256), (63579, 48), (63627, 16), (72271, 256), (98915, 32), (103217, 64) }, // Feet
            new[] { (8392, 512), (63643, 128), (72527, 256), (107301, 300), (0, 64) }, // Main
            new[] { (41199, 512), (66459, 128), (81999, 256), (105201, 300), (0, 64) }, // Sub
            new[] { (9416, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] HumeFemaleGear =
        {
            new[] { (10256, 32) }, // Face
            new[] { (10288, 256), (63771, 48), (63819, 16), (72783, 256), (98947, 32), (103281, 64) }, // Head
            new[] { (10544, 256), (63835, 48), (63883, 16), (73039, 256), (98979, 32), (103345, 64) }, // Body
            new[] { (10800, 256), (63899, 48), (63947, 16), (73295, 256), (99011, 32), (103409, 64) }, // Hands
            new[] { (11056, 256), (63963, 48), (64011, 16), (73551, 256), (99043, 32), (103473, 64) }, // Legs
            new[] { (11312, 256), (64027, 48), (64075, 16), (73807, 256), (99075, 32), (103537, 64) }, // Feet
            new[] { (11568, 512), (64091, 128), (74063, 256), (107601, 300), (0, 64) }, // Main
            new[] { (42479, 512), (66587, 128), (82255, 256), (105501, 300), (0, 64) }, // Sub
            new[] { (12592, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] ElvaanMaleGear =
        {
            new[] { (13432, 32) }, // Face
            new[] { (13464, 256), (64219, 48), (64267, 16), (74319, 256), (99107, 32), (103601, 64) }, // Head
            new[] { (13720, 256), (64283, 48), (64331, 16), (74575, 256), (99139, 32), (103665, 64) }, // Body
            new[] { (13976, 256), (64347, 48), (64395, 16), (74831, 256), (99171, 32), (103729, 64) }, // Hands
            new[] { (14232, 256), (64411, 48), (64459, 16), (75087, 256), (99203, 32), (103793, 64) }, // Legs
            new[] { (14488, 256), (64475, 48), (64523, 16), (75343, 256), (99235, 32), (103857, 64) }, // Feet
            new[] { (14744, 512), (64539, 128), (75599, 256), (107901, 300), (0, 64) }, // Main
            new[] { (43759, 512), (66715, 128), (82511, 256), (105801, 300), (0, 64) }, // Sub
            new[] { (15768, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] ElvaanFemaleGear =
        {
            new[] { (16608, 32) }, // Face
            new[] { (16640, 256), (64667, 48), (64715, 16), (75855, 256), (99267, 32), (103921, 64) }, // Head
            new[] { (16896, 256), (64731, 48), (64779, 16), (76111, 256), (99299, 32), (103985, 64) }, // Body
            new[] { (17152, 256), (64795, 48), (64843, 16), (76367, 256), (99331, 32), (104049, 64) }, // Hands
            new[] { (17408, 256), (64859, 48), (64907, 16), (76623, 256), (99363, 32), (104113, 64) }, // Legs
            new[] { (17664, 256), (64923, 48), (64971, 16), (76879, 256), (99395, 32), (104177, 64) }, // Feet
            new[] { (17920, 512), (64987, 128), (77135, 256), (108201, 300), (0, 64) }, // Main
            new[] { (45039, 512), (66843, 128), (82767, 256), (106101, 300), (0, 64) }, // Sub
            new[] { (18944, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] TaruMaleGear =
        {
            new[] { (19784, 32) }, // Face
            new[] { (19816, 256), (65115, 48), (65163, 16), (77391, 256), (99427, 32), (104241, 64) }, // Head
            new[] { (20072, 256), (65179, 48), (65227, 16), (77647, 256), (99459, 32), (104305, 64) }, // Body
            new[] { (20328, 256), (65243, 48), (65291, 16), (77903, 256), (99491, 32), (104369, 64) }, // Hands
            new[] { (20584, 256), (65307, 48), (65355, 16), (78159, 256), (99523, 32), (104433, 64) }, // Legs
            new[] { (20840, 256), (65371, 48), (65419, 16), (78415, 256), (99555, 32), (104497, 64) }, // Feet
            new[] { (21096, 512), (65435, 128), (78671, 256), (108501, 300), (0, 64) }, // Main
            new[] { (46319, 512), (66971, 128), (83023, 256), (106401, 300), (0, 64) }, // Sub
            new[] { (22120, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] TaruFemaleGear =
        {
            new[] { (22952, 32) }, // Face
            new[] { (19816, 256), (65115, 48), (65171, 16), (77391, 256), (99443, 32), (104241, 64) }, // Head
            new[] { (20072, 256), (65179, 48), (65235, 16), (77647, 256), (99475, 32), (104305, 64) }, // Body
            new[] { (20328, 256), (65243, 48), (65299, 16), (77903, 256), (99507, 32), (104369, 64) }, // Hands
            new[] { (20584, 256), (65307, 48), (65363, 16), (78159, 256), (99539, 32), (104433, 64) }, // Legs
            new[] { (20840, 256), (65371, 48), (65427, 16), (78415, 256), (99571, 32), (104497, 64) }, // Feet
            new[] { (21096, 512), (65435, 128), (78671, 256), (108501, 300), (0, 64) }, // Main
            new[] { (46319, 512), (66971, 128), (83023, 256), (106401, 300), (0, 64) }, // Sub
            new[] { (22120, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] MithraGear =
        {
            new[] { (23184, 32) }, // Face
            new[] { (23216, 256), (65563, 48), (65611, 16), (78927, 256), (99587, 32), (104561, 64) }, // Head
            new[] { (23472, 256), (65627, 48), (65675, 16), (79183, 256), (99619, 32), (104625, 64) }, // Body
            new[] { (23728, 256), (65691, 48), (65739, 16), (79439, 256), (99651, 32), (104689, 64) }, // Hands
            new[] { (23984, 256), (65755, 48), (65803, 16), (79695, 256), (99683, 32), (104753, 64) }, // Legs
            new[] { (24240, 256), (65819, 48), (65867, 16), (79951, 256), (99715, 32), (104817, 64) }, // Feet
            new[] { (24496, 512), (65883, 128), (80207, 256), (108801, 300), (0, 64) }, // Main
            new[] { (47599, 512), (67099, 128), (83279, 256), (106701, 300), (0, 64) }, // Sub
            new[] { (25520, 256) } // Ranged
        };

        private static readonly (int Base, int Count)[][] GalkaGear =
        {
            new[] { (26360, 32) }, // Face
            new[] { (26392, 256), (66011, 48), (66059, 16), (80463, 256), (99747, 32), (104881, 64) }, // Head
            new[] { (26648, 256), (66075, 48), (66123, 16), (80719, 256), (99779, 32), (104945, 64) }, // Body
            new[] { (26904, 256), (66139, 48), (66187, 16), (80975, 256), (99811, 32), (105009, 64) }, // Hands
            new[] { (27160, 256), (66203, 48), (66251, 16), (81231, 256), (99843, 32), (105073, 64) }, // Legs
            new[] { (27416, 256), (66267, 48), (66315, 16), (81487, 256), (99875, 32), (105137, 64) }, // Feet
            new[] { (27672, 512), (66331, 128), (81743, 256), (109101, 300), (0, 64) }, // Main
            new[] { (48879, 512), (67227, 128), (83535, 256), (107001, 300), (0, 64) }, // Sub
            new[] { (28696, 256) } // Ranged
        };

        /// <summary>
        /// First file ID of each child-race outfit slot (Face, Head, Body, Hands, Legs, Feet): each slot spans 64 model
        /// ids (0-19 Hume variants, 20+ Elvaan variants) and a slot's file is base + model id; children carry no weapons.
        /// File ids referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/public/lists/characters.json LilMithra / LilGirl / LilBoy) and checked against the looks of every child
        /// NPC in the AirSkyBoat npc_list.
        /// </summary>
        private static int[]? ChildGearBases(CharacterRace race) => race switch
        {
            CharacterRace.GirlChild => new[] { 29592, 29784, 29528, 29720, 29848, 29656 },
            CharacterRace.BoyChild => new[] { 29984, 30176, 29920, 30112, 30240, 30048 },
            CharacterRace.MithraChild => new[] { 30376, 30568, 30312, 30504, 30632, 30440 },
            _ => null
        };

        /// <summary>
        /// True for the NPC-only child races, which share no motion packs or weapons with the playable races.
        /// </summary>
        public static bool IsChildRace(CharacterRace race) =>
            race is CharacterRace.MithraChild or CharacterRace.GirlChild or CharacterRace.BoyChild;

        /// <summary>
        /// Attempts to resolve a numeric FFXI file ID for a specific character race, equipment slot, and model ID.
        /// </summary>
        public static bool TryResolveGearFileId(CharacterRace race, CharacterSlot slot, ushort modelId, out int fileId)
        {
            if (ChildGearBases(race) is { } childBases)
            {
                fileId = 0;
                if ((int)slot >= childBases.Length || modelId >= 64) return false;
                fileId = childBases[(int)slot] + modelId;
                return true;
            }

            var table = race switch
            {
                CharacterRace.HumeMale => HumeMaleGear,
                CharacterRace.HumeFemale => HumeFemaleGear,
                CharacterRace.ElvaanMale => ElvaanMaleGear,
                CharacterRace.ElvaanFemale => ElvaanFemaleGear,
                CharacterRace.TaruMale => TaruMaleGear,
                CharacterRace.TaruFemale => TaruFemaleGear,
                CharacterRace.Mithra => MithraGear,
                CharacterRace.Galka => GalkaGear,
                _ => null
            };

            if (table == null || (int)slot >= table.Length)
            {
                fileId = 0;
                return false;
            }

            var groups = table[(int)slot];
            int cursor = modelId;

            for (int i = 0; i < groups.Length; i++)
            {
                var (baseId, count) = groups[i];
                if (cursor < count)
                {
                    if (baseId == 0)
                    {
                        // Reserved empty entry
                        fileId = 0;
                        return false;
                    }

                    fileId = baseId + cursor;
                    return true;
                }

                cursor -= count;
            }

            fileId = 0;
            return false;
        }

        // (Folder, File) of each race's base skeleton DAT - the same numbers behind GetBaseSkeletonPath,
        // kept separately so locomotion-pack offsets below can do folder-carry arithmetic on them.
        private static (int Folder, int File)? GetBaseSkeletonLocation(CharacterRace race) => race switch
        {
            CharacterRace.HumeMale => (27, 82),
            CharacterRace.HumeFemale => (32, 58),
            CharacterRace.ElvaanMale => (37, 31),
            CharacterRace.ElvaanFemale => (42, 4),
            CharacterRace.TaruMale or CharacterRace.TaruFemale => (46, 93),
            CharacterRace.Mithra => (51, 89),
            CharacterRace.Galka => (56, 59),
            CharacterRace.GirlChild => (61, 58),
            CharacterRace.BoyChild => (61, 85),
            CharacterRace.MithraChild => (61, 110),
            _ => null
        };

        /// <summary>
        /// Returns the base skeleton DAT relative path for a given playable character race.
        /// </summary>
        public static string GetBaseSkeletonPath(CharacterRace race)
        {
            var loc = GetBaseSkeletonLocation(race);
            return loc.HasValue ? Path.Combine("ROM", loc.Value.Folder.ToString(), $"{loc.Value.File}.DAT") : string.Empty;
        }

        /// <summary>
        /// The face model of a Mog House mannequin, the same index in every race's face table: Hume male file 7110 (ROM/143/7), a
        /// carved head with no blink or talk routines. Its body, hands, legs and feet are the race's model 0, the outfit retail's
        /// empty mannequin wears (render against <c>Mog_House_Mannequin_Equip_Window.png</c>, 2026-11-07). Face list referenced from
        /// xi-tools (src/xi/entity/xi_pc_faces.py, "Hume Male Mannequin" ... "Galka Mannequin", index 30 of each table).
        /// <b>Differs from LandSandBoat:</b> its note in <c>0x026_item_subcontainer.cpp</c> gives 31, which is the face after it
        /// (Hume male F8B, ROM/27/102).
        /// </summary>
        public const byte MannequinFace = 30;

        /// <summary>
        /// The race's mannequin pose file: routines <c>em00</c>-<c>em07</c> holding the one-frame poses <c>mq0</c>-<c>mq4</c> as body
        /// parts 0 (legs) and 1 (upper body); part 2 (the waist) is in the next file. Hume male ROM/143/9 and 143/10, each race five
        /// files on from the last (Tarutaru female 143/34). Files referenced from xi-tools (mv/lists/characters.json, the race
        /// actions labelled "Mannequin"); the routines and clips were read from the retail DATs (2026-11-07). Empty when none.
        /// </summary>
        public static (string Parts, string Waist) GetMannequinPosePaths(CharacterRace race)
        {
            int file = race switch
            {
                CharacterRace.HumeMale => 9,
                CharacterRace.HumeFemale => 14,
                CharacterRace.ElvaanMale => 19,
                CharacterRace.ElvaanFemale => 24,
                CharacterRace.TaruMale => 30,
                CharacterRace.TaruFemale => 34,
                CharacterRace.Mithra => 39,
                CharacterRace.Galka => 44,
                _ => 0,
            };
            return file == 0 ? (string.Empty, string.Empty)
                : (Path.Combine("ROM", "143", $"{file}.DAT"), Path.Combine("ROM", "143", $"{file + 1}.DAT"));
        }

        /// <summary>
        /// The file ids of the race's <c>/sitchair</c> motion pack (#379) and of its waist parts: 38607 + 96 per race in the
        /// retail race order with the Tarutaru sharing one (Hume male, Hume female, Elvaan male, Elvaan female, Tarutaru,
        /// Mithra, Galka), the waist 32 files on. Found by scanning the retail file table for the routines <c>chi0</c>-<c>chi2</c>
        /// and clips <c>ci0?</c>-<c>ci2?</c> (2026-11-13); each pack keys joints up to its race skeleton's last (Hume male 93,
        /// Hume female 96, Elvaan 98, Tarutaru 92, Mithra 107, Galka 106). The file 64 on is a copy of the waist file. (-1, -1)
        /// for a race without one. <b>Beyond xi-tools / XiPackets</b>, which do not name these files.
        /// </summary>
        public static (int Pack, int Waist) GetChairPackFileIds(CharacterRace race)
        {
            int index = race switch
            {
                CharacterRace.HumeMale => 0,
                CharacterRace.HumeFemale => 1,
                CharacterRace.ElvaanMale => 2,
                CharacterRace.ElvaanFemale => 3,
                CharacterRace.TaruMale or CharacterRace.TaruFemale => 4,
                CharacterRace.Mithra => 5,
                CharacterRace.Galka => 6,
                _ => -1,
            };
            if (index < 0) return (-1, -1);
            int pack = ChairPackBaseFileId + 96 * index;
            return (pack, pack + 32);
        }

        /// <summary>The Hume male's <c>/sitchair</c> pack, the first of <see cref="GetChairPackFileIds"/>.</summary>
        public const int ChairPackBaseFileId = 38607;

        /// <summary>
        /// The file ids of the race's NPC motion set (#967) and of its waist parts: the idle, walk and run a race-model NPC
        /// sent with sub-animation 1 plays in place of the race's own. The set is 32616 + the race's slot in the retail race
        /// order (<see cref="GetRetailRaceIndex"/>, the Tarutaru with one each), holding <c>idl0</c> / <c>idl1</c>,
        /// <c>wlk0</c> / <c>wlk1</c>, <c>run0</c> / <c>run1</c> and an unused <c>id10</c> / <c>id11</c>; its waist parts
        /// (<c>idl2</c>, <c>wlk2</c>, <c>run2</c>, <c>id12</c>) are 32648 + the slot, or 32680 + the slot for the second waist
        /// set (<paramref name="secondWaistSet"/>), as the race's locomotion waist pack is +3 or +4. Found by scanning the
        /// retail file table (2026-12-09) for the 93.3-tick <c>idl0</c> the retail client reports for Gondebaud (Southern
        /// San d'Oria, Elvaan male, LandSandBoat <c>animation_sub: 1</c>): file 32618, 15 frames at 9 fps, its legs and upper
        /// body keyed to the Elvaan male skeleton, against the race's 128-tick <c>idl0</c> (<c>ROM/37/31</c>). The parts key
        /// the race's joint counts (legs 16 on Elvaan, 14 on Tarutaru, 24 on Mithra, 18 on Galka). (-1, -1) for a race
        /// without one. <b>Beyond xi-tools / XiPackets</b>, which do not name these files.
        /// </summary>
        public static (int Parts, int Waist) GetNpcMotionSetFileIds(CharacterRace race, bool secondWaistSet = false)
        {
            int index = GetRetailRaceIndex(race);
            if (index < 0) return (-1, -1);
            return (NpcMotionSetBaseFileId + index, (secondWaistSet ? NpcMotionSetSecondWaistBaseFileId : NpcMotionSetWaistBaseFileId) + index);
        }

        /// <summary>The Hume male's NPC motion set, the first of <see cref="GetNpcMotionSetFileIds"/>.</summary>
        public const int NpcMotionSetBaseFileId = 32616;

        /// <summary>The Hume male's NPC motion set waist parts, first waist set (<see cref="GetNpcMotionSetFileIds"/>).</summary>
        public const int NpcMotionSetWaistBaseFileId = 32648;

        /// <summary>The Hume male's NPC motion set waist parts, second waist set (<see cref="GetNpcMotionSetFileIds"/>).</summary>
        public const int NpcMotionSetSecondWaistBaseFileId = 32680;

        /// <summary>
        /// Returns the race's zero-indexed slot in the retail PC race ordering
        /// (HumeM, HumeF, ElvaanM, ElvaanF, Taru, TaruF, Mithra, Galka), used to index
        /// race-ordered motion tables such as <see cref="MotionBattleBaseFileId"/>.
        /// Referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) ui/js/pclists.js PC_RACE_IDX.
        /// </summary>
        public static int GetRetailRaceIndex(CharacterRace race) => race switch
        {
            CharacterRace.HumeMale => 0,
            CharacterRace.HumeFemale => 1,
            CharacterRace.ElvaanMale => 2,
            CharacterRace.ElvaanFemale => 3,
            CharacterRace.TaruMale => 4,
            CharacterRace.TaruFemale => 5,
            CharacterRace.Mithra => 6,
            CharacterRace.Galka => 7,
            _ => -1
        };

        /// <summary>
        /// Per-race battle-motion pack (Folder, File) locations indexed by retail weaponAnimationType (0..15),
        /// ordered per <see cref="GetRetailRaceIndex"/>.
        /// Clean-room specification referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) ui/public/lists/characters.json battleByType.
        /// Includes expansion packs in ROM/98 and ROM/99 (e.g. Katana, Great Katana, etc.).
        /// </summary>
        private static readonly (int Folder, int File)[][] BattleByTypeLocations =
        {
            // 0: HumeMale
            new[] { (32, 13), (32, 14), (32, 15), (32, 16), (32, 17), (32, 18), (32, 19), (98, 55), (32, 20), (32, 13), (32, 21), (32, 13), (32, 13), (32, 13), (32, 13), (32, 13) },
            // 1: HumeFemale
            new[] { (36, 117), (36, 118), (36, 119), (36, 120), (36, 121), (36, 122), (98, 86), (36, 123), (36, 117), (36, 117), (36, 124), (36, 117), (36, 117), (36, 117), (36, 117), (36, 117) },
            // 2: ElvaanMale
            new[] { (41, 84), (41, 85), (41, 86), (98, 117), (41, 87), (41, 88), (41, 89), (41, 90), (41, 91), (41, 92), (41, 93), (41, 84), (41, 84), (41, 84), (41, 84), (41, 84) },
            // 3: ElvaanFemale
            new[] { (46, 57), (46, 58), (46, 59), (46, 60), (46, 57), (99, 20), (46, 61), (99, 21), (46, 57), (46, 57), (46, 62), (46, 57), (46, 57), (46, 57), (46, 57), (46, 57) },
            // 4: TaruMale
            new[] { (51, 19), (51, 20), (51, 21), (99, 55), (51, 22), (51, 23), (51, 19), (51, 19), (51, 19), (51, 19), (51, 24), (51, 19), (51, 19), (51, 19), (51, 19), (51, 19) },
            // 5: TaruFemale
            new[] { (51, 19), (51, 20), (51, 21), (99, 55), (51, 22), (51, 23), (51, 19), (51, 19), (51, 19), (51, 19), (51, 24), (51, 19), (51, 19), (51, 19), (51, 19), (51, 19) },
            // 6: Mithra
            new[] { (56, 14), (56, 15), (56, 16), (99, 86), (56, 17), (56, 18), (56, 19), (56, 20), (56, 21), (56, 14), (56, 22), (56, 14), (56, 14), (56, 14), (56, 14), (56, 14) },
            // 7: Galka
            new[] { (60, 112), (60, 113), (60, 114), (60, 115), (99, 117), (60, 116), (60, 117), (60, 118), (99, 118), (60, 112), (60, 119), (60, 112), (60, 112), (60, 112), (60, 112), (60, 112) },
        };

        /// <summary>
        /// Resolves the locomotion motion-pack DAT relative paths for a race: the base skeleton DAT
        /// itself (lower body: idl0/wlk0/run0/...), plus the upper-body (base+1) and waist/skirt
        /// overlay (base+3) DATs that layer on top of it to form full-body animation.
        /// Referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) ui/js/pclists.js,
        /// which documents this base(+0)/upper(+1)/waist(+3) layering convention.
        /// <para>
        /// <paramref name="secondWaistSet"/> (the body gear's waist set, <see cref="UsesSecondWaistSet"/>) takes the waist
        /// pack at +4 instead: the same clips, differing only on the skirt joints (Hume male <c>ROM/27/85</c> / <c>27/86</c>).
        /// </para>
        /// </summary>
        public static (string Lower, string Upper, string Waist) GetLocomotionPackPaths(CharacterRace race, bool secondWaistSet = false)
        {
            var loc = GetBaseSkeletonLocation(race);
            if (!loc.HasValue) return (string.Empty, string.Empty, string.Empty);
            // Child skeletons carry their own idle / walk / run clips; the neighboring files are outfit parts.
            if (IsChildRace(race)) return (GetBaseSkeletonPath(race), string.Empty, string.Empty);

            return (
                GetBaseSkeletonPath(race),
                OffsetDatPath(loc.Value, 1),
                OffsetDatPath(loc.Value, secondWaistSet ? 4 : 3));
        }

        /// <summary>
        /// Whether a body gear DAT pairs with the second waist set of every waist pack family: its Info section (0x45) byte 9
        /// is 2 (the field is xi-model-viewer's <c>waistVariant</c>, ui/js/dat.js, and its rule in ui/js/pclists.js
        /// <c>baseMotionCompanions</c> / <c>battleSkirtPath</c>: 2 takes the locomotion waist pack at +4 and the battle waist
        /// packs at twice the run). Read from the retail Hume male bodies (2026-11-13, <c>BattleWaistPackRealDataTests</c>):
        /// 331 carry 1 and 329 carry 2, the naked body 0. The bodies with 2 are the long skirts and robes, skinned to the outer
        /// skirt joints (41, 45-47) that the bodies with 1 leave out; the second set moves joints 38 and 40 more and holds 42 and
        /// 43 still, which those skirts do not use (the first set swings them for the short tabards skinned to 43).
        /// </summary>
        public static bool UsesSecondWaistSet(ReadOnlySpan<byte> bodyDat)
        {
            foreach (var head in DatSectionWalker.ReadHeaders(bodyDat))
            {
                if (head.TypeCode != DatSectionType.Info) continue;
                return head.DataOffset + 9 < bodyDat.Length && bodyDat[head.DataOffset + 9] == 2;
            }
            return false;
        }

        /// <summary>
        /// The weapon animation type (main weapon Info byte 3) of a race's hand-to-hand weapons, which an unarmed character
        /// fights with too. The numbering is per race: the hand-to-hand weapons (model ids 1, 117-121) carry 2 on Hume male,
        /// 3 on Hume female, 0 on Elvaan male, Tarutaru and Galka, 1 on Elvaan female and Mithra (read from the retail weapon
        /// DATs, 2026-10-07), and in each race's table that index is the one pack with the off-hand and kick swings
        /// (<c>bti0</c> / <c>bti1</c> / <c>cti0</c> / <c>dti0</c>: Hume male <c>ROM/32/15</c>). Kicks also come unarmed (XiPackets
        /// world/server/0x0028 <c>sub_kind</c> 2 / 3: "using hand-to-hand weapons, or no weapon equipped"), so unarmed uses that
        /// pack, not index 0 (Hume male's index 0, <c>ROM/32/13</c>, is the club and staff pack, #138).
        /// </summary>
        public static int GetUnarmedWeaponType(CharacterRace race) => race switch
        {
            CharacterRace.HumeMale => 2,
            CharacterRace.HumeFemale => 3,
            CharacterRace.ElvaanFemale or CharacterRace.Mithra => 1,
            _ => 0
        };

        /// <summary>
        /// Resolves the battle-stance motion-pack relative DAT path (e.g. ROM/32/14.DAT for Dagger on Hume Male)
        /// for a race and retail weaponAnimationType index (0 = H2H, 1 = Dagger, 2 = 1H Sword, etc.).
        /// Format referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) ui/public/lists/characters.json.
        /// </summary>
        public static string GetBattlePackPath(CharacterRace race, int weaponTypeIndex = 0)
        {
            int raceIdx = GetRetailRaceIndex(race);
            if (raceIdx < 0 || raceIdx >= BattleByTypeLocations.Length) return string.Empty;

            var table = BattleByTypeLocations[raceIdx];
            int clampedIndex = Math.Clamp(weaponTypeIndex, 0, table.Length - 1);
            var loc = table[clampedIndex];
            return Path.Combine("ROM", loc.Folder.ToString(), $"{loc.File}.DAT");
        }

        /// <summary>
        /// The battle waist pack of a weapon's battle pack (#546 round 6): the whole-body reaction poses <c>gdi6</c> (guard and
        /// block, pose 0 of op 0x5A) and <c>pyi6</c> (parry, pose 1), with <c>dfi6</c> / <c>dbi6</c> and the waist parts
        /// (joints 38-47 on Hume male) of the pack's stance, swings and draws (<c>btl2</c>, <c>at02</c>, <c>ina2</c>...).
        /// Each race's battle packs come in runs of consecutive files, and each run is followed by its waist packs in the same
        /// order, then a second copy: Hume male packs <c>ROM/32/13</c>-<c>21</c> have their waist packs at <c>ROM/32/22</c>-<c>30</c>
        /// (the sword pack <c>32/14</c> at <c>32/23</c>: each pack's draws <c>in?1</c> / <c>ot?1</c> match its waist pack's
        /// <c>in?2</c> / <c>ot?2</c>) and again at <c>32/31</c>-<c>39</c>; the Kunai pack <c>ROM/98/55</c> at <c>98/56</c>. So the
        /// waist pack is the battle pack plus the length of its run. The Tarutaru packs carry the poses themselves. Found by
        /// scanning the retail install for <c>pyi6</c> / <c>gdi6</c> (2026-11-13, <c>BattleWaistPackRealDataTests</c>).
        /// The second copy is the waist set of the long skirts and robes (<paramref name="secondWaistSet"/>,
        /// <see cref="UsesSecondWaistSet"/>): the same clips, differing only on the skirt joints. xi-model-viewer
        /// (ui/js/pclists.js <c>battleSkirtPath</c>) has the same two blocks from a fixed per-race pack count.
        /// <b>Beyond xi-tools</b>, which lists the battle packs only.
        /// </summary>
        public static string GetBattleWaistPackPath(CharacterRace race, int weaponTypeIndex = 0, bool secondWaistSet = false)
        {
            int raceIdx = GetRetailRaceIndex(race);
            if (raceIdx < 0 || raceIdx >= BattleByTypeLocations.Length) return string.Empty;
            var table = BattleByTypeLocations[raceIdx];
            var loc = table[Math.Clamp(weaponTypeIndex, 0, table.Length - 1)];
            var files = new HashSet<(int, int)>(table);
            int first = loc.File, last = loc.File;
            while (files.Contains((loc.Folder, first - 1))) first--;
            while (files.Contains((loc.Folder, last + 1))) last++;
            return OffsetDatPath(loc, (last - first + 1) * (secondWaistSet ? 2 : 1));
        }

        /// <summary>
        /// The waist pack of a dual-wield main-hand pack (see <see cref="GetBattleWaistPackPath"/>): the main-hand packs of a
        /// race are one run, followed by their waist packs (Hume male <c>ROM/108/112</c>-<c>115</c>, waist <c>108/116</c>-<c>119</c>).
        /// The second waist set (<paramref name="secondWaistSet"/>) follows them (<c>108/120</c>-<c>123</c>). Empty when the
        /// type has no dual-wield pack.
        /// </summary>
        public static string GetDualWieldWaistPackPath(CharacterRace race, int mainType, bool secondWaistSet = false)
        {
            int raceIdx = GetRetailRaceIndex(race);
            if (raceIdx < 0 || raceIdx >= DualWieldPacks.Length) return string.Empty;
            var (types, main, _) = DualWieldPacks[raceIdx];
            int rank = Array.IndexOf(types, mainType);
            return rank < 0 ? string.Empty : OffsetDatPath(main, rank + types.Length * (secondWaistSet ? 2 : 1));
        }

        /// <summary>
        /// Per race, the dual-wield motion packs (#308): the weapon types of that race that can be dual wielded, in
        /// ascending order, and the first body pack of each hand. A weapon's pack is the first one plus the rank of its
        /// type in the list, for each hand (the main weapon in the main-hand window, the sub weapon in the off-hand one).
        /// <para>
        /// The windows are from xi-tools (mv/lists/characters.json "Dual Wield (Main)" / "Dual Wield (Sub)", the
        /// client's <c>dwMain</c> / <c>dwOff</c> motion categories in src/xi/entity/anim/xi_motion_tables.py); xi-tools
        /// lists them without an index rule. The rule and the type lists were read from the retail data (2026-10-18,
        /// <c>DualWieldPackRealDataTests</c>): every race's dual-wieldable sub weapons fall into as many types as it has
        /// packs per hand, and each pack's draw carries exactly the mounts (weapon Info byte 6) of the weapons of its type
        /// (Hume male: club 0 at 0x72 / 0x7A, sword 1 at 0x71 / 0x79, dagger 3 at 0x74 / 0x7B, katana 7 at 0x75 / 0x7C).
        /// The main-hand pack holds <c>ati*</c>, the moving and counter swings, the engaged stance and the per-hand
        /// draw / sheathe <c>in1N</c> / <c>ot1N</c>; the off-hand pack holds <c>bti*</c>, <c>btf0</c> / <c>btb0</c> /
        /// <c>btl0</c> / <c>btr0</c> and <c>in2N</c> / <c>ot2N</c>, N the weapon's sub-type (Info byte 4). Each pack is
        /// followed by its waist parts (<see cref="GetDualWieldWaistPackPath"/>). <b>Differs from xi-tools:</b> its
        /// Mithra labels are swapped (<c>ROM/115/61</c>-<c>64</c> hold <c>bti*</c>, <c>ROM/115/73</c>-<c>76</c> <c>ati*</c>).
        /// </para>
        /// </summary>
        private static readonly (int[] Types, (int Folder, int File) Main, (int Folder, int File) Sub)[] DualWieldPacks =
        {
            ([0, 1, 3, 7], (108, 112), (108, 100)), // HumeMale
            ([0, 1, 2, 6], (110, 31), (110, 19)),   // HumeFemale
            ([1, 2, 3, 9], (111, 78), (111, 66)),   // ElvaanMale
            ([0, 5], (112, 119), (112, 113)),       // ElvaanFemale
            ([1, 3, 4], (114, 29), (114, 20)),      // TaruMale
            ([1, 3, 4], (114, 29), (114, 20)),      // TaruFemale (shares the Tarutaru tables)
            ([0, 2, 3, 8], (115, 73), (115, 61)),   // Mithra
            ([1, 2, 4], (116, 117), (116, 108)),    // Galka
        };

        /// <summary>
        /// The dual-wield motion packs for a main and a sub weapon of the given animation types (Info byte 3), or false
        /// when either type has no dual-wield pack on this race (the single-weapon battle pack applies). See
        /// <see cref="DualWieldPacks"/>.
        /// </summary>
        public static bool TryGetDualWieldPackPaths(CharacterRace race, int mainType, int subType, out string mainPath, out string subPath)
        {
            mainPath = subPath = string.Empty;
            int raceIdx = GetRetailRaceIndex(race);
            if (raceIdx < 0 || raceIdx >= DualWieldPacks.Length) return false;
            var (types, main, sub) = DualWieldPacks[raceIdx];
            int mainRank = Array.IndexOf(types, mainType), subRank = Array.IndexOf(types, subType);
            if (mainRank < 0 || subRank < 0) return false;
            mainPath = OffsetDatPath(main, mainRank);
            subPath = OffsetDatPath(sub, subRank);
            return true;
        }

        /// <summary>
        /// Converts an FFXI legacy motion FileNumber (folder * 1000 + file, e.g. 32013 -> ROM/32/13.DAT)
        /// to its relative ROM path, applying the 128-files-per-folder carry rule.
        /// Referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer) ui/js/pclists.js motFileNoToPath.
        /// </summary>
        public static string MotFileNoToPath(int fileNo)
        {
            if (fileNo <= 0) return string.Empty;
            int folder = fileNo / 1000;
            int file = fileNo % 1000;
            if (file > 127)
            {
                folder += file / 128;
                file %= 128;
            }
            return Path.Combine("ROM", folder.ToString(), $"{file}.DAT");
        }

        /// <summary>
        /// Applies an FFXI ROM directory offset (128 files per folder, carrying into the next
        /// folder past index 127) to a base (Folder, File) location and returns the resulting path.
        /// </summary>
        private static string OffsetDatPath((int Folder, int File) baseLocation, int offset)
        {
            int folder = baseLocation.Folder;
            int file = baseLocation.File + offset;
            if (file > 127)
            {
                folder += file / 128;
                file %= 128;
            }

            return Path.Combine("ROM", folder.ToString(), $"{file}.DAT");
        }

        /// <summary>
        /// Calculates the canonical FFXI ROM File ID for an NPC, Monster, or Trust entity model
        /// using a piecewise model-to-file mapping.
        /// Protocol specification referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// <para>
        /// <b>Differs from xi-model-viewer:</b> model ids 3193-3499 are unregistered in retail (a costumed player is
        /// invisible; capture 2026-10-17, issue #83), and the run of real files starts at 3500 with model + 98239
        /// (xi-tools numbering). Returns <see cref="NoModelFileId"/> for the unregistered range.
        /// </para>
        /// </summary>
        public static int GetMonsterFileId(uint modelId)
        {
            if (modelId >= FileModelIdBase)
            {
                return (int)Math.Min(modelId - FileModelIdBase, int.MaxValue);
            }
            if (modelId < 1500)
            {
                return (int)modelId + 1300;
            }
            if (modelId < 3000)
            {
                return (int)modelId + 50295;
            }
            if (modelId < 3193)
            {
                return (int)modelId + 96907;
            }
            if (modelId < 3500)
            {
                return NoModelFileId;
            }
            return (int)modelId + 98239;
        }

        /// <summary>Returned by <see cref="GetMonsterFileId"/> for an unregistered model id (nothing is drawn).</summary>
        public const int NoModelFileId = -1;

        /// <summary>
        /// The first model id that names a DAT file rather than a model table entry (#509): <see cref="FileModelId"/> gives a
        /// client-side entity a model loaded straight from its file, as a Mog House statue's actor file (51183 + item id) is
        /// drawn. The server's model ids are 16-bit (S2C 0x00E / 0x00D), so it never sends one this high.
        /// </summary>
        public const uint FileModelIdBase = 0x0100_0000;

        /// <summary>The model id that loads <paramref name="fileId"/> as a monster-style model (skeleton, meshes, clips, routines).</summary>
        public static uint FileModelId(int fileId) => FileModelIdBase + (uint)fileId;
    }
}

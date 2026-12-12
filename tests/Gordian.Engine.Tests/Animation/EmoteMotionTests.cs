// tests/Gordian.Engine.Tests/Animation/EmoteMotionTests.cs
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Animation;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    /// <summary>
    /// The race emote motions an event plays with 0x6E (#176). The data tests are skipped without the game install.
    /// </summary>
    public class EmoteMotionTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        [Theory]
        [InlineData(0, 0, 1)]   // point
        [InlineData(1, 0, 0)]   // bow
        [InlineData(2, 2, 4)]   // salute, third variant
        [InlineData(3, 0, 5)]   // kneel
        [InlineData(13, 0, 15)] // clap
        [InlineData(200, 0, -1)]
        public void Slot_FollowsTheClipsOfTheEmoteFiles(int emote, int variant, int slot) =>
            Assert.Equal(slot, EmoteMotion.Slot(emote, variant));

        /// <summary>
        /// Rahal (Elvaan male, look 1) claps in the Southern San d'Oria intro: emote 13 is slot 15, routine em07 of
        /// ROM/41/115 playing <c>clp?</c> for 180 frames, its waist part from ROM/41/121.
        /// </summary>
        [Fact]
        public void ElvaanClap_JoinsTheThreeBodyParts()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var bank = EmoteMotion.LoadBank(CharacterRace.ElvaanMale, 13, 0, rm.LoadDatBytes);
            Assert.NotNull(bank);
            var routine = Assert.Single(bank!.Routines).Value;
            Assert.Equal(EmoteMotion.RoutineName(13), routine.Name);
            Assert.Equal("clp", Assert.Single(routine.Segments).ClipName);
            Assert.True(bank.GetRoutineFrames(routine.Name) >= 150);
            Assert.True(bank.Clips.ContainsKey("clp2")); // the waist part from the +6 file
            Assert.True(bank.Clips["clp"].Tracks.Count > bank.Clips["clp1"].Tracks.Count);
        }

        // ---- player emotes (S2C 0x05A, #1017 / #1018) ----

        [Theory]
        [InlineData(1, 0, 0, 0, 0)]     // bow: the event slot
        [InlineData(15, 0, 0, 2, 1)]    // smile: a slot whose routine plays nothing (FaceOnlyEmote_HasNoBank)
        [InlineData(2, 1, 0, 0, 3)]     // salute, Bastok
        [InlineData(37, 0, 0, 3, 0)]    // huh: amazed's shrug, slot 24
        [InlineData(34, 0, 0, 2, 3)]    // doubt: slot 19
        [InlineData(35, 0, 0, 2, 5)]    // sulk: sigh, slot 21
        [InlineData(43, 0, 0, 9, 6)]    // hurray unarmed
        [InlineData(43, 16583, 4, 9, 4)] // hurray, a great sword
        [InlineData(44, 0, 0, 11, 0)]   // toss
        [InlineData(65, 2, 0, 12, 0)]   // dance1
        [InlineData(68, 5, 0, 12, 3)]   // dance4
        [InlineData(73, 7, 0, 13, 7)]   // bell, c5
        [InlineData(73, 13, 0, 13, 0)]  // bell, c3
        [InlineData(74, 0, 0, 17, 0)]   // jobemote war
        [InlineData(83, 9, 0, 21, 1)]   // jobemote brd: the BST / BRD file's second routine
        [InlineData(92, 18, 0, 26, 0)]  // jobemote dnc
        [InlineData(93, 19, 0, 26, 1)]  // jobemote sch
        [InlineData(95, 21, 0, 27, 1)]  // jobemote run
        public void PlayerMotion_IsTheFileAndRoutineRetailPlays(int emote, int param, int skill, int file, int routine) =>
            Assert.Equal(new EmoteMotion.PlayerEmoteMotion(file, routine), EmoteMotion.PlayerMotion(emote, param, skill));

        /// <summary>Retail plays no motion for <c>/slap</c>, only its line (LSB, 2026-12-10, #1017).</summary>
        [Fact]
        public void PlayerMotion_SlapHasNone() => Assert.Null(EmoteMotion.PlayerMotion(17, 0));

        /// <summary>
        /// Each weapon skill's <c>/hurray</c> draw, checked beside retail on LSB (2026-12-10, #1017): great katana is drawn from
        /// the hip like a sword (<c>ye0</c>), katana over the shoulder (<c>ye2</c>).
        /// </summary>
        [Theory]
        [InlineData(0, 6)]  // unarmed
        [InlineData(1, 3)]  // hand-to-hand
        [InlineData(2, 0)]  // dagger
        [InlineData(3, 0)]  // sword
        [InlineData(4, 4)]  // great sword
        [InlineData(5, 1)]  // axe
        [InlineData(6, 5)]  // great axe
        [InlineData(7, 5)]  // scythe
        [InlineData(8, 5)]  // polearm
        [InlineData(9, 2)]  // katana
        [InlineData(10, 0)] // great katana
        [InlineData(11, 0)] // club
        [InlineData(12, 5)] // staff
        public void HurrayVariant_IsTheDrawOfEachWeaponSkill(int skill, int routine) =>
            Assert.Equal(routine, EmoteMotion.HurrayVariant(skill));

        [Fact]
        public void JobSlot_CoversEveryJobOnce()
        {
            var slots = Enumerable.Range(1, 22).Select(EmoteMotion.JobSlot).ToList();
            Assert.Equal(22, slots.Distinct().Count());
            Assert.All(slots, s => Assert.InRange(s / 8, EmoteMotion.WarriorMonkFile, EmoteMotion.GeomancerRuneFencerFile));
        }

        /// <summary>
        /// The FTABLE emote blocks hold the race's files in the same order (2026-12-10): Elvaan female's dances are
        /// ROM/197/88 (the file out of the ROM/198 run, its idle pose the Elvaan female skeleton's), Hume male's second set
        /// ROM/136/119, its BST / BRD job emote ROM/259/114 and its waist part ROM/259/123.
        /// </summary>
        [Theory]
        [InlineData(CharacterRace.ElvaanFemale, EmoteMotion.DanceFile, "ROM/197/88.DAT")]
        [InlineData(CharacterRace.ElvaanMale, EmoteMotion.DanceFile, "ROM/198/9.DAT")]
        [InlineData(CharacterRace.HumeMale, EmoteMotion.HurrayFile, "ROM/136/119.DAT")]
        [InlineData(CharacterRace.HumeMale, 21, "ROM/259/114.DAT")]
        [InlineData(CharacterRace.HumeMale, 21 + EmoteMotion.WaistBlockOffset, "ROM/259/123.DAT")]
        [InlineData(CharacterRace.Mithra, 25, "ROM/261/0.DAT")]
        [InlineData(CharacterRace.Mithra, 26, "ROM/261/1.DAT")]
        [InlineData(CharacterRace.Galka, EmoteMotion.GeomancerRuneFencerFile, "ROM/338/118.DAT")]
        [InlineData(CharacterRace.ElvaanFemale, EmoteMotion.BellFile, "ROM/220/42.DAT")]
        public void EmoteBlock_ResolvesToTheRaceFiles(CharacterRace race, int index, string path)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(rm.FileTable.TryResolve(EmoteMotion.EmoteBlockFileId(race) + index, out var resolved));
            Assert.Equal(path.Replace('/', Path.DirectorySeparatorChar), resolved);
        }

        /// <summary>
        /// Every race's job emote routine links a directory of its own, and the generators come from that directory: the two
        /// jobs of a file reuse generator names with different contents (Hume male WHM / BLM <c>8040</c>, THF <c>pp01</c>),
        /// so the whole file's by-name generators would give the second job the first one's (#1018).
        /// </summary>
        [Theory]
        [InlineData(CharacterRace.HumeMale)]
        [InlineData(CharacterRace.HumeFemale)]
        [InlineData(CharacterRace.ElvaanMale)]
        [InlineData(CharacterRace.ElvaanFemale)]
        [InlineData(CharacterRace.TaruMale)]
        [InlineData(CharacterRace.TaruFemale)]
        [InlineData(CharacterRace.Mithra)]
        [InlineData(CharacterRace.Galka)]
        public void JobEmotes_PlayTheirOwnDirectory(CharacterRace race)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var directories = new HashSet<string>();
            for (int job = 1; job <= 22; job++)
            {
                var motion = EmoteMotion.PlayerMotion((int)EmoteId.Job + job - 1, job - 1)!.Value;
                Assert.True(motion.IsPackage);
                int file = EmoteMotion.EmoteBlockFileId(race) + motion.FileIndex;
                var asset = library.ResolveEmotePackage(file, $"em{motion.Routine:D2}", file + EmoteMotion.WaistBlockOffset);
                Assert.True(asset?.Effects != null && asset.Motion != null, $"{race} job {job}: no package in file {file}");
                Assert.NotNull(asset!.EffectsDirectory);
                Assert.True(directories.Add($"{file}/{asset.EffectsDirectory}"), $"{race} job {job}: directory {asset.EffectsDirectory} twice");
                Assert.True(rm.GetSceneEffects(file, asset.EffectsDirectory) != null, $"{race} job {job}: no generators in {asset.EffectsDirectory}");
            }
        }

        /// <summary>
        /// The BST / BRD file (Hume male ROM/259/114) has a <c>cst0</c> in each job's directory (BRD 252 frames, BST 624): the
        /// bard's package plays its own.
        /// </summary>
        [Fact]
        public void BardPackage_PlaysTheBardsRoutines()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            int file = EmoteMotion.EmoteBlockFileId(CharacterRace.HumeMale) + 21;
            var asset = new ActionMotionLibrary(rm.LoadDatBytesByFileId).ResolveEmotePackage(file, "em01", file + EmoteMotion.WaistBlockOffset);
            Assert.NotNull(asset);
            Assert.True(asset!.Effects!.TryGetRoutine("cst0", out var cast));
            Assert.Equal(252, cast.TotalFrames);
            Assert.True(asset.Effects.TryGetRoutine(ActionAsset.MainRoutine, out _));
            Assert.True(asset.Motion!.Routines.ContainsKey(ActionAsset.MainRoutine));
            Assert.False(asset.Effects.TryGetRoutine("bst0", out _));
        }

        [Fact]
        public void FaceOnlyEmote_HasNoBank()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.Null(EmoteMotion.LoadBank(CharacterRace.HumeMale, 15, 0, rm.LoadDatBytes)); // smile
        }
    }
}

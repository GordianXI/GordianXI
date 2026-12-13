// tests/Gordian.Core.Tests/Audio/RoutineSoundCollectorTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Core.Tests.Audio
{
    /// <summary>The sounds motion routines carry (#41: combat and action sounds).</summary>
    public class RoutineSoundCollectorTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private readonly ITestOutputHelper _output;

        public RoutineSoundCollectorTests(ITestOutputHelper output) => _output = output;

        /// <summary>A command: op, size in dwords, delay, a 4-char reference, zero padding.</summary>
        private static byte[] Cmd(byte op, int dwords, int delay = 0, string reference = "")
        {
            var c = new byte[dwords * 4];
            c[0] = op;
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(1), (ushort)dwords);
            BinaryPrimitives.WriteUInt16LittleEndian(c.AsSpan(4), (ushort)delay);
            if (reference.Length > 0)
            {
                Encoding.ASCII.GetBytes(reference).CopyTo(c, 8);
            }

            return c;
        }

        private static RawMotionRoutine Routine(string name, params byte[][] commands)
        {
            var body = commands.SelectMany(c => c).Concat(new byte[8]).ToArray();
            var payload = new byte[0x20 + body.Length];
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0x14), 0x20 + 16);
            body.CopyTo(payload, 0x20);
            return MotionRoutineDecoder.Decode(payload, name)!;
        }

        private static RawMotionRoutine Resolve(RawMotionRoutine routine, params (string Name, int Id)[] pointers) =>
            RoutineSoundCollector.ResolveSoundIds(routine, pointers.ToDictionary(p => p.Name, p => p.Id));

        /// <summary>
        /// The target-sound variants 0x0B / 0x4A / 0x53 of one pointer at one tick each play (#875): retail plays Cure's
        /// <c>main</c> (0x53 and 0x0B on <c>0303</c> at tick 2) twice over, 6.7 dB above a single voice of the release beside
        /// it (2026-12-08). A command's delay comes after it.
        /// </summary>
        [Fact]
        public void TargetSoundVariants_AtOneTick_EachPlay()
        {
            var main = Resolve(Routine("main", Cmd(0x01, 2, delay: 2), Cmd(0x53, 8, reference: "0303"), Cmd(0x0B, 8, reference: "0303"),
                Cmd(0x0A, 8, delay: 5, reference: "0303"), Cmd(0x0B, 8, reference: "0303")), ("0303", 3037));
            var cues = RoutineSoundCollector.Collect(new Dictionary<string, RawMotionRoutine> { ["main"] = main }, "main");
            Assert.Equal(new[] { (2, (byte)0x53), (2, (byte)0x0B), (2, (byte)0x0A), (7, (byte)0x0B) }, cues.Select(c => (c.Tick, c.Op)).ToArray());
        }

        /// <summary>
        /// A sound command's range is the f32 at +0x14 (#1160: the synthesis effects' 0x0A carry 10, most spells' 60): the
        /// cue keeps it, alone or as a random choice; a short command, or one whose field is not a distance, has none.
        /// </summary>
        [Fact]
        public void SoundCommandRange_IsReadFromItsCommand()
        {
            static byte[] Ranged(byte op, string reference, float range)
            {
                var c = Cmd(op, 8, reference: reference);
                BinaryPrimitives.WriteSingleLittleEndian(c.AsSpan(0x14), range);
                return c;
            }

            var main = Resolve(Routine("main", Ranged(0x0A, "1060", 10f), Cmd(0x3D, 2), Ranged(0x0B, "1061", 60f), Cmd(0x50, 2), Cmd(0x3E, 2),
                Cmd(0x0A, 3, reference: "1062"), Ranged(0x0A, "1063", float.NaN)), ("1060", 11060), ("1061", 11061), ("1062", 11062), ("1063", 11063));
            var cues = RoutineSoundCollector.Collect(new Dictionary<string, RawMotionRoutine> { ["main"] = main }, "main");
            Assert.Equal(new[] { (11060, 10f), (11061, 60f), (11062, 0f), (11063, 0f) },
                cues.Select(c => (c.Choices[0], c.Range)).OrderBy(c => c.Item1).ToArray());
        }

        /// <summary>
        /// Resolving a routine's sounds keeps the rest of it (#710 round 5): the casket's glow <c>ef00</c> plays its chime
        /// and starts generators, and the copy with the chime resolved had lost the generators, so the glow never showed.
        /// </summary>
        [Fact]
        public void ResolvingSounds_KeepsTheGeneratorStartsAndStance()
        {
            var glow = Routine("ef00", Cmd(0x0A, 8, reference: "6037"), Cmd(0x02, 4, delay: 10, reference: "hik1"), Cmd(0x8C, 3));
            var resolved = Resolve(glow, ("6037", 6037));
            Assert.NotSame(glow, resolved);
            Assert.Equal(6037, resolved.SoundCommands[0].SoundId);
            Assert.True(resolved.StartsGenerators);
            Assert.Equal(glow.Stance, resolved.Stance);
        }

        [Fact]
        public void SoundCommand_ResolvesByNameAndKeepsItsTick()
        {
            var swing = Resolve(Routine("ati0", Cmd(0x01, 2), Cmd(0x20, 3, delay: 4), Cmd(0x0A, 8, reference: "skaz")), ("skaz", 6062));
            var cues = RoutineSoundCollector.Collect(new Dictionary<string, RawMotionRoutine> { ["ati0"] = swing }, "ati0");
            var cue = Assert.Single(cues);
            Assert.Equal(4, cue.Tick);
            Assert.Equal(new[] { 6062 }, cue.Choices);
            Assert.DoesNotContain(swing.Commands, c => c.Op == 0x0A); // playback commands are unchanged
        }

        [Fact]
        public void Links_AreFollowedAndBlockingLinksShiftTheRest()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["atk0"] = Routine("atk0", Cmd(0x3B, 4, delay: 2, reference: "wind"), Cmd(0x0A, 8, reference: "post")),
                ["wind"] = Resolve(Routine("wind", Cmd(0x0A, 8, delay: 10, reference: "whsh")), ("whsh", 7)),
            };
            routines["atk0"] = Resolve(routines["atk0"], ("post", 8));
            var cues = RoutineSoundCollector.Collect(routines, "atk0");
            Assert.Equal(new[] { (0, 7), (12, 8) }, cues.Select(c => (c.Tick, c.Choices[0])).ToArray());
        }

        [Fact]
        public void RandomChoice_KeepsSilentMembers()
        {
            var voice = Resolve(Routine("vatk",
                Cmd(0x01, 2), Cmd(0x3D, 2, delay: 1), Cmd(0x50, 2), Cmd(0x50, 2),
                Cmd(0x0A, 8, reference: "atk1"), Cmd(0x0A, 8, delay: 1, reference: "atk2"), Cmd(0x3E, 2)),
                ("atk1", 101), ("atk2", 102));
            var cue = Assert.Single(RoutineSoundCollector.Collect(new Dictionary<string, RawMotionRoutine> { ["vatk"] = voice }, "vatk"));
            Assert.Equal(1, cue.Tick);
            Assert.Equal(new[] { 0, 0, 101, 102 }, cue.Choices);
        }

        [Fact]
        public void TargetLink_IsACueForTheOtherActor()
        {
            var damg = Routine("damg", Cmd(0x09, 4, reference: "chit"), Cmd(0x57, 4, reference: "sdam"));
            var cues = RoutineSoundCollector.Collect(new Dictionary<string, RawMotionRoutine> { ["damg"] = damg }, "damg");
            var cue = Assert.Single(cues);
            Assert.True(cue.IsTargetLink);
            Assert.Equal("chit", cue.TargetRoutine);
        }

        [Fact]
        public void UnknownRoutine_HasNoSounds() =>
            Assert.Empty(RoutineSoundCollector.Collect(new Dictionary<string, RawMotionRoutine>(), "ati0"));

        private static Dictionary<string, RawMotionRoutine> RoutinesOf(params byte[][] dats)
        {
            var routines = new Dictionary<string, RawMotionRoutine>(StringComparer.Ordinal);
            foreach (byte[] dat in dats)
            {
                foreach (RawMotionRoutine r in EntityModelLoader.ParseDatContainer(dat).Routines)
                {
                    routines[r.Name] = r;
                }
            }

            return routines;
        }

        [Fact]
        public void Retail_MonsterSwingCryHitAndDeath()
        {
            RetailData.SkipIfMissing();

            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            // Monster model 10: swing whoosh skaz, cries vatk / vdam / vded, hit sound shit (through chit).
            var routines = RoutinesOf(rm.LoadDatBytesByFileId(CharacterEquipmentResolver.GetMonsterFileId(10))!);
            var ati0 = RoutineSoundCollector.Collect(routines, "ati0");
            Assert.Contains(ati0, c => c.Choices.SequenceEqual(new[] { 6062 }));
            var atk0 = RoutineSoundCollector.Collect(routines, "atk0");
            var cry = Assert.Single(atk0);
            Assert.Equal(10, cry.Choices.Count);
            Assert.Equal(6, cry.Choices.Count(id => id == 0));
            var damg = RoutineSoundCollector.Collect(routines, "damg");
            Assert.Contains(damg, c => c.IsTargetLink && c.TargetRoutine == "chit");
            Assert.Contains(RoutineSoundCollector.Collect(routines, "chit"), c => c.Choices.Contains(6063)); // shit
            Assert.NotEmpty(RoutineSoundCollector.Collect(routines, "dead"));
            _output.WriteLine($"ati0 {ati0.Count}, damg {damg.Count}");
        }

        [Fact]
        public void Retail_MandragoraAttackCry_IsFourCriesInSeven()
        {
            RetailData.SkipIfMissing();

            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            // Pinetorum Mandragora (LandSandBoat yahse_hunting_grounds mobs.yaml: model 301); retail cries on about 60-70 %
            // of its attack rounds (maintainer, 2026-10-07).
            var routines = RoutinesOf(rm.LoadDatBytesByFileId(CharacterEquipmentResolver.GetMonsterFileId(301))!);
            var cry = Assert.Single(RoutineSoundCollector.Collect(routines, "atk0"));
            Assert.Equal(new[] { 0, 0, 0, 220006, 220005, 220004, 220003 }, cry.Choices);
            Assert.Contains(RoutineSoundCollector.Collect(routines, "damg"), c => c.Choices.Count(id => id > 0) == 4);
        }

        [Fact]
        public void Retail_DualWield_EachHandKeepsItsWeaponsSounds()
        {
            RetailData.SkipIfMissing();

            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(CharacterEquipmentResolver.TryResolveGearFileId(CharacterRace.HumeMale, CharacterSlot.Main, 1, out int main));
            // Sub weapon 64 names its routines for the left hand (skal / sehl), so it does not replace the main's.
            Assert.True(CharacterEquipmentResolver.TryResolveGearFileId(CharacterRace.HumeMale, CharacterSlot.Sub, 64, out int sub));
            var routines = RoutinesOf(
                rm.LoadDatBytes(Path.Combine("ROM", "27", "82.DAT"))!,
                rm.LoadDatBytes(Path.Combine("ROM", "32", "13.DAT"))!,
                rm.LoadDatBytesByFileId(main)!,
                rm.LoadDatBytesByFileId(sub)!);
            Assert.Contains(RoutineSoundCollector.Collect(routines, "chit"), c => c.Choices.Contains(6031));
            Assert.Contains(RoutineSoundCollector.Collect(routines, "chit", offHand: true), c => c.Choices.Contains(6061));
            Assert.Contains(RoutineSoundCollector.Collect(routines, "ati0"), c => c.Choices.Contains(6030));
            Assert.Contains(RoutineSoundCollector.Collect(routines, "ati0", offHand: true), c => c.Choices.Contains(6060));
        }

        [Fact]
        public void Retail_CharacterChitPlaysItsWeaponsHitSound_AndTheSwingItsWhoosh()
        {
            RetailData.SkipIfMissing();

            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(CharacterEquipmentResolver.TryResolveGearFileId(CharacterRace.HumeMale, CharacterSlot.Main, 1, out int weapon));
            // Hume male base motion (chit -> se h), battle pack (ati0 -> skaz at 34), main weapon 1 (se h / skaz sounds).
            var routines = RoutinesOf(
                rm.LoadDatBytes(Path.Combine("ROM", "27", "82.DAT"))!,
                rm.LoadDatBytes(Path.Combine("ROM", "32", "13.DAT"))!,
                rm.LoadDatBytesByFileId(weapon)!);
            Assert.Contains(RoutineSoundCollector.Collect(routines, "chit"), c => c.Choices.Contains(6031));
            var swing = RoutineSoundCollector.Collect(routines, "ati0");
            Assert.Contains(swing, c => c.Tick == 34 && c.Choices.Contains(6030));
        }
    }
}

// tests/Gordian.Core.Tests/Animation/NpcMotionSetRealDataTests.cs
using System;
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// The race NPC motion sets on the retail DATs (#967, <see cref="CharacterEquipmentResolver.GetNpcMotionSetFileIds"/>):
    /// every race's model carries its set's idle, walk and run, joined from the legs, upper body and waist, and a
    /// race-model NPC sent with sub-animation 1 idles on it. Skipped without the game install.
    /// </summary>
    public class NpcMotionSetRealDataTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static ResourceManager Retail()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm;
        }

        private static EntityModel Character(ResourceManager rm, CharacterRace race) =>
            EntityModelLoader.AssembleCharacter(race, 1, new ushort[9], rm.LoadDatBytes, rm.LoadDatBytesByFileId)!;

        /// <summary>
        /// Each race's set is its own: its idle, walk and run key only that race's joints, move every joint the race's own
        /// clips move (legs, upper body and waist), and differ from the race's clips.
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
        public void EveryRace_CarriesItsNpcMotionSet(CharacterRace race)
        {
            var rm = Retail();
            var model = Character(rm, race);
            int joints = model.Skeleton!.Count;
            foreach (var (key, name) in new[] { (NpcStanceResolver.NpcIdleClip, "idl"), (NpcStanceResolver.NpcWalkClip, "wlk"), (NpcStanceResolver.NpcRunClip, "run") })
            {
                Assert.True(model.Animations.TryGetValue(key, out var clip), $"{race}: no {key}");
                Assert.Equal(name, clip!.Name);
                Assert.NotSame(model.Animations[name], clip);
                Assert.All(clip.Tracks.Keys, j => Assert.InRange(j, 0, joints - 1));
                var missing = model.Animations[name].Tracks.Keys.Where(j => !clip.Tracks.ContainsKey(j)).Order().ToList();
                Assert.True(missing.Count == 0, $"{race} {name}: the race's clip keys {string.Join(",", missing)}, the NPC set's does not");
            }
        }

        /// <summary>
        /// Gondebaud's set (Elvaan male, file 32618 with waist 32650): the idle the retail client reports for him with
        /// sub-animation 1, <c>idl0</c> looping every 93.3 ticks, against the race's 128-tick <c>idl0</c>.
        /// </summary>
        [Fact]
        public void ElvaanMale_NpcIdle_Loops93Ticks()
        {
            Assert.Equal((32618, 32650), CharacterEquipmentResolver.GetNpcMotionSetFileIds(CharacterRace.ElvaanMale));
            Assert.Equal((32618, 32682), CharacterEquipmentResolver.GetNpcMotionSetFileIds(CharacterRace.ElvaanMale, secondWaistSet: true));
            var model = Character(Retail(), CharacterRace.ElvaanMale);
            Assert.Equal(93.3, model.Animations[NpcStanceResolver.NpcIdleClip].DurationSeconds * 60, 1);
            Assert.Equal(128.0, model.Animations["idl"].DurationSeconds * 60, 1);
        }

        /// <summary>
        /// The waist files pair with the race's locomotion waist sets: each NPC idle waist part keys only joints the race's
        /// locomotion waist idle of the same set keys (Elvaan male's keys 7 of its 10; its upper body part keys the other 3).
        /// </summary>
        [Theory]
        [InlineData(CharacterRace.HumeMale)]
        [InlineData(CharacterRace.ElvaanMale)]
        [InlineData(CharacterRace.ElvaanFemale)]
        [InlineData(CharacterRace.Mithra)]
        [InlineData(CharacterRace.Galka)]
        public void NpcWaistSets_KeyTheJointsOfTheRacesWaistSets(CharacterRace race)
        {
            var rm = Retail();
            foreach (bool second in new[] { false, true })
            {
                var (_, _, waistPath) = CharacterEquipmentResolver.GetLocomotionPackPaths(race, second);
                var raceWaist = EntityModelLoader.ParseDatContainer(rm.LoadDatBytes(waistPath)!, waistPath).Animations.First(a => a.Name == "idl2");
                int waistId = CharacterEquipmentResolver.GetNpcMotionSetFileIds(race, second).Waist;
                var npcWaist = EntityModelLoader.ParseDatContainer(rm.LoadDatBytesByFileId(waistId)!, "").Animations.First(a => a.Name == "idl2");
                Assert.True(npcWaist.Tracks.Keys.All(raceWaist.Tracks.ContainsKey),
                    $"{race} set {(second ? 2 : 1)}: race {string.Join(",", raceWaist.Tracks.Keys.Order())} vs NPC {string.Join(",", npcWaist.Tracks.Keys.Order())}");
            }
        }

        /// <summary>
        /// An NPC sent with sub-animation 5 (1 with the spawn bit, as LandSandBoat sends Gondebaud) idles on the NPC set and
        /// walks on its walk; sent 0, on the race's own idle.
        /// </summary>
        [Fact]
        public void NpcOnSubAnimation1_IdlesAndWalksOnTheNpcSet()
        {
            var model = Character(Retail(), CharacterRace.ElvaanMale);
            var npc = new EntityAnimationState();
            npc.Advance(0.1f, AnimationCategory.Idle, 5, model);
            Assert.Same(model.Animations[NpcStanceResolver.NpcIdleClip], npc.CurrentClip);
            npc.Advance(0.5f, AnimationCategory.Walk, 5, model);
            Assert.Same(model.Animations[NpcStanceResolver.NpcWalkClip], npc.CurrentClip);

            var plain = new EntityAnimationState();
            plain.Advance(0.1f, AnimationCategory.Idle, 0, model);
            Assert.Same(model.Animations["idl"], plain.CurrentClip);
        }
    }
}

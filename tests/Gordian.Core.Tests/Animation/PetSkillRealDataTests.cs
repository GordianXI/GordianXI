// tests/Gordian.Core.Tests/Animation/PetSkillRealDataTests.cs
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Tables;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// A player pet's moves (<c>cmd_no</c> 13, #916) on the retail DATs: each avatar's block of the pet move run
    /// (49391 + animation, LandSandBoat's <c>pet_skills.pet_anim_id</c>) holds clips keyed on that avatar's own skeleton.
    /// Skipped without the game install.
    /// </summary>
    public class PetSkillRealDataTests
    {
        private static ResourceManager? Retail()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory ?? string.Empty);
            rm.InitializeFileTable();
            return rm;
        }

        /// <summary>
        /// Carbuncle (model 16) Healing Ruby ... Pacifying Ruby, Ifrit (18) Punch ... Conflag Strike, Garuda (21) Claw ...
        /// Hastega II, Shiva (22) Axe Kick ... Crystal Blessing: every file in the block with clips keys the avatar's own
        /// skeleton, up to its last joint.
        /// </summary>
        [Theory]
        [InlineData(16u, 0, 9)]
        [InlineData(18u, 32, 42)]
        [InlineData(21u, 80, 90)]
        [InlineData(22u, 96, 106)]
        public void AvatarBlock_KeysTheAvatarsSkeleton(uint model, int first, int last)
        {
            var rm = Retail();
            if (rm == null) return;
            var avatar = EntityModelLoader.LoadMonsterModel(model, rm.LoadDatBytesByFileId);
            Assert.NotNull(avatar?.Skeleton);
            int joints = avatar!.Skeleton!.Count;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            int withClips = 0;
            for (int animation = first; animation <= last; animation++)
            {
                var asset = library.Resolve(ActionCategory.PetSkillFinish, animation, CharacterRace.Unknown);
                Assert.NotNull(asset);
                Assert.Equal((ActionAssetKind.PetSkill, ActionMotionLibrary.PetSkillFileBase + animation), (asset!.Kind, asset.FileId));
                var container = EntityModelLoader.ParseDatContainer(rm.LoadDatBytesByFileId(asset.FileId)!, "pet");
                if (container.Animations.Count == 0) continue;
                withClips++;
                Assert.Equal(joints - 1, container.Animations.SelectMany(a => a.Tracks.Keys).Max());
            }
            Assert.True(withClips >= 5);
        }

        /// <summary>
        /// Garuda's Predator Claws (pet move 86, file 49477) plays Garuda's own clip; the monster move of the same number (file
        /// 3986, a spell-like effect with no clips) is what GordianXI played before #916.
        /// </summary>
        [Fact]
        public void PredatorClaws_IsGarudasOwnFile()
        {
            var rm = Retail();
            if (rm == null) return;
            var library = new ActionMotionLibrary(rm.LoadDatBytesByFileId);
            var asset = library.Resolve(ActionCategory.PetSkillFinish, 86, CharacterRace.Unknown)!;
            Assert.Equal(49477, asset.FileId);
            Assert.Contains("wz00", EntityModelLoader.ParseDatContainer(rm.LoadDatBytesByFileId(49477)!, "pc").Animations.Select(a => a.Name));
            var monster = library.Resolve(ActionCategory.MobSkillFinish, 86, CharacterRace.Unknown)!;
            Assert.Equal((ActionAssetKind.MonsterSkill, 3986), (monster.Kind, monster.FileId));
            Assert.Empty(EntityModelLoader.ParseDatContainer(rm.LoadDatBytesByFileId(3986)!, "m").Animations);
        }
    }
}

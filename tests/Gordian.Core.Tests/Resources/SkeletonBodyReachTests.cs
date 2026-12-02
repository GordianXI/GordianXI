// tests/Gordian.Core.Tests/Resources/SkeletonBodyReachTests.cs
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// A model's body reach: how far skeleton reference 44 lies from its origin across the ground in bind pose, the length
    /// the bump between characters scales (#470, retail measurement 2026-11-28).
    /// </summary>
    public class SkeletonBodyReachTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        [Theory]
        [InlineData(-4f, 0f, 4.0f)]        // Fafnir 783
        [InlineData(-5f, -1.028f, 6.028f)] // Behemoth 404
        [InlineData(-5f, 0.8f, 4.2f)]      // Adamantoise 400
        [InlineData(0f, 0f, 0f)]           // Ultima 1075
        public void Reach_IsReference44OnJoint0_WithJoint0sTranslation(float offsetZ, float rootZ, float expected)
        {
            Assert.Equal(expected, EntityModelTestData.BodySkeleton(offsetZ, rootZ).BodyReach!.Value, 3);
        }

        [Fact]
        public void Reach_OnAnotherJoint_IsThatJointsBindPosition_AcrossTheGroundOnly()
        {
            // Elvaan male's reference 44 is on joint 52 with no offset: only the joint's place counts, and its height not at all.
            var joints = new List<SkeletonJoint>
            {
                new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero),
                new SkeletonJoint(0, Quaternion.Identity, new Vector3(0.3f, -1.5f, 0.4f)),
            };
            var skeleton = new Skeleton(joints, EntityModelTestData.References(new JointReference(1, Vector3.Zero)));
            Assert.Equal(0.5f, skeleton.BodyReach!.Value, 3);
        }

        [Fact]
        public void Reach_IsNull_WithoutReference44()
        {
            var joints = new List<SkeletonJoint> { new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero) };
            Assert.Null(new Skeleton(joints, new List<JointReference> { new JointReference(0, new Vector3(0, 0, -1)) }).BodyReach);
        }

        [Fact]
        public void Reach_IsNull_WithoutJoints()
        {
            Assert.Null(new Skeleton(new List<SkeletonJoint>(), EntityModelTestData.References(new JointReference(0, Vector3.Zero))).BodyReach);
        }

        /// <summary>The reaches #470 measured against, read from the retail monster DATs (2026-11-28).</summary>
        [Theory]
        [InlineData(783u, 4.0f)]   // Fafnir
        [InlineData(608u, 4.0f)]   // Tiamat
        [InlineData(404u, 6.028f)] // Behemoth: joint 0 at z -1.028
        [InlineData(400u, 4.2f)]   // Adamantoise: joint 0 at z +0.8
        [InlineData(1077u, 1.7f)]  // Omega
        [InlineData(1075u, 0f)]    // Ultima
        [InlineData(612u, 1.0f)]   // Orc
        [InlineData(270u, 0.4f)]   // Rabbit
        [InlineData(300u, 0.2f)]   // Mandragora
        public void RetailMonsters_CarryTheMeasuredReach(uint modelId, float expected)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var dat = rm.LoadDatBytesByFileId(CharacterEquipmentResolver.GetMonsterFileId(modelId))!;
            Assert.Equal(expected, EntityModelLoader.ParseDatContainer(dat).Skeleton!.BodyReach!.Value, 3);
        }

        /// <summary>The race skeletons' reaches (#470): Elvaan male's reference 44 is on joint 52, 0.399 from the origin.</summary>
        [Theory]
        [InlineData(CharacterRace.HumeMale, 0.4f)]
        [InlineData(CharacterRace.HumeFemale, 0.4f)]
        [InlineData(CharacterRace.ElvaanMale, 0.399f)]
        [InlineData(CharacterRace.ElvaanFemale, 0.4f)]
        [InlineData(CharacterRace.TaruMale, 0.3f)]
        [InlineData(CharacterRace.Mithra, 0.4f)]
        [InlineData(CharacterRace.Galka, 0.8f)]
        public void RetailRaces_CarryTheMeasuredReach(CharacterRace race, float expected)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var dat = rm.LoadDatBytes(CharacterEquipmentResolver.GetBaseSkeletonPath(race))!;
            Assert.Equal(expected, EntityModelLoader.ParseDatContainer(dat).Skeleton!.BodyReach!.Value, 3);
        }
    }
}

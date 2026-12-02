// tests/Gordian.Core.Tests/Resources/ModelBodyCacheTests.cs
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// The bodies the bump reads (#713): each model's reference 44 reach and <c>info</c> scales, straight from its DATs, picked
    /// as the renderer picks the model, and never waited for.
    /// </summary>
    public class ModelBodyCacheTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static WorldEntity Monster(uint modelId) =>
            new WorldEntity(100, 100, EntityType.Monster) { Appearance = { ModelId = modelId } };

        [Fact]
        public void MonsterModel_HasItsReachAndScales()
        {
            var dats = new TestModelDats().Monster(404, EntityModelTestData.MonsterDat(6.028f, new byte[] { 80, 100, 120, 140 }));
            var behemoth = Monster(404);
            dats.ReadBodiesOf(behemoth);

            Assert.True(dats.Bodies.TryGet(behemoth, out var body));
            Assert.Equal(6.028f, body.Reach!.Value, 3);
            Assert.False(body.IsCharacter);
            Assert.Equal(new[] { 0.8f, 1.0f, 1.2f, 1.4f }, body.SizeScales);
        }

        [Fact]
        public void RaceModel_HasItsRacesReach_AndNoScales()
        {
            var dats = new TestModelDats().Race(CharacterRace.TaruFemale, 0.3f);
            var taru = new WorldEntity(5, 5, EntityType.Npc) { Appearance = { GrapIdTable = EntityModelTestData.Look(CharacterRace.TaruFemale) } };
            dats.ReadBodiesOf(taru);

            Assert.True(dats.Bodies.TryGet(taru, out var body));
            Assert.Equal(0.3f, body.Reach!.Value, 3);
            Assert.True(body.IsCharacter);
            Assert.Null(body.SizeScales);
        }

        [Fact]
        public void PartModel_TakesTheBaseItNames()
        {
            // Molaal Ja's 1626 is built on the Mamool Ja pack 1625 (#608): the skeleton and the scales are the base's.
            var dats = new TestModelDats()
                .Monster(1626, EntityModelTestData.PartDat(1625))
                .Monster(1625, EntityModelTestData.MonsterDat(0.9f, new byte[] { 90, 100, 110, 120 }));
            var molaal = Monster(1626);
            dats.ReadBodiesOf(molaal);

            Assert.True(dats.Bodies.TryGet(molaal, out var body));
            Assert.Equal(0.9f, body.Reach!.Value, 3);
            Assert.Equal(1.1f, body.SizeScaleFor(2), 3);
        }

        [Fact]
        public void UnregisteredModelId_HasNoBody_AndReadsNothing()
        {
            // 3193-3499 draw nothing (#83), a costumed player included, so they have no body either.
            var dats = new TestModelDats().Race(CharacterRace.HumeMale, 0.4f);
            var costumed = new PlayerEntity(1, 1) { Appearance = { ModelId = 3200, GrapIdTable = EntityModelTestData.Look(CharacterRace.HumeMale) } };
            dats.ReadBodiesOf(costumed);

            Assert.False(dats.Bodies.TryGet(costumed, out _));
            Assert.Equal(0, dats.Reads);
        }

        [Fact]
        public void MissingMonsterFile_FallsBackToTheRaceLook()
        {
            // As the renderer does: a monster whose file is missing is drawn from its look.
            var dats = new TestModelDats().Race(CharacterRace.Mithra, 0.4f);
            var npc = new WorldEntity(5, 5, EntityType.Npc) { Appearance = { ModelId = 999, GrapIdTable = EntityModelTestData.Look(CharacterRace.Mithra) } };
            dats.ReadBodiesOf(npc);

            Assert.True(dats.Bodies.TryGet(npc, out var body));
            Assert.True(body.IsCharacter);
            Assert.Equal(0.4f, body.Reach!.Value, 3);
        }

        [Fact]
        public void NoModelAndNoLook_HasNoBody()
        {
            var dats = new TestModelDats();
            var npc = new WorldEntity(5, 5, EntityType.Npc);
            dats.ReadBodiesOf(npc);
            Assert.False(dats.Bodies.TryGet(npc, out _));
        }

        [Fact]
        public void ACharacterAnEventDresses_HasTheEventLooksBody()
        {
            // A stand-in an event dresses as a Galka (0xB6, #704) is sized by the Galka skeleton, and by its own look again after.
            var dats = new TestModelDats().Race(CharacterRace.HumeMale, 0.4f).Race(CharacterRace.Galka, 0.8f);
            var standIn = new WorldEntity(5, 5, EntityType.Npc) { Appearance = { GrapIdTable = EntityModelTestData.Look(CharacterRace.HumeMale) } };
            standIn.EventAppearance = new EntityAppearance { GrapIdTable = EntityModelTestData.Look(CharacterRace.Galka) };
            dats.ReadBodiesOf(standIn);
            Assert.True(dats.Bodies.TryGet(standIn, out var dressed));
            Assert.Equal(0.8f, dressed.Reach!.Value, 3);

            standIn.EventAppearance = null;
            dats.ReadBodiesOf(standIn);
            Assert.True(dats.Bodies.TryGet(standIn, out var own));
            Assert.Equal(0.4f, own.Reach!.Value, 3);
        }

        [Fact]
        public void EachModel_IsReadOnce_HoweverManyCharactersUseIt()
        {
            var dats = new TestModelDats().Monster(270, EntityModelTestData.MonsterDat(0.4f));
            var rabbits = new[] { Monster(270), Monster(270), Monster(270) };
            dats.ReadBodiesOf(rabbits);
            dats.ReadBodiesOf(rabbits);

            Assert.Equal(1, dats.Reads);
        }

        [Fact]
        public void Clear_ReadsTheDatsAgain()
        {
            var dats = new TestModelDats().Monster(270, EntityModelTestData.MonsterDat(0.4f));
            var rabbit = Monster(270);
            dats.ReadBodiesOf(rabbit);

            dats.Bodies.Clear();
            Assert.False(dats.Bodies.TryGet(rabbit, out _));
            dats.ReadBodiesOf(rabbit);
            Assert.True(dats.Bodies.TryGet(rabbit, out _));
            Assert.Equal(2, dats.Reads);
        }

        [Fact]
        public async Task ADatThatFailsToRead_HasNoBody()
        {
            var bodies = new ModelBodyCache(_ => throw new IOException("bad sector"), _ => null);
            var orc = Monster(612);
            bodies.TryGet(orc, out _);
            await bodies.WhenReadsDone();
            Assert.False(bodies.TryGet(orc, out _));
        }

        /// <summary>
        /// The body read without building the model is the built model's (#713): the same skeleton and the same scales, for a
        /// plain model, a part model on its base (#608), a skeleton without reference 44, and a DAT whose first skeleton
        /// section does not decode.
        /// </summary>
        [Theory]
        [InlineData(783u)]
        [InlineData(1626u)]
        [InlineData(300u)]
        [InlineData(612u)]
        public void ReadBody_IsTheBuiltModelsBody(uint modelId)
        {
            var noReference = new Skeleton(new[] { new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero) });
            var dats = new TestModelDats()
                .Monster(783, EntityModelTestData.MonsterDat(4.0f))
                .Monster(1626, EntityModelTestData.PartDat(1625))
                .Monster(1625, EntityModelTestData.MonsterDat(0.9f, new byte[] { 90, 100, 110, 120 }))
                .Monster(300, EntityModelTestData.Concat(EntityModelTestData.SkeletonSection(noReference), EntityModelTestData.InfoSection(EntityModelTestData.MonsterScales)))
                .Monster(612, EntityModelTestData.Concat(
                    EntityModelTestData.Section("skel", DatSectionType.Skeleton, new byte[] { 0, 0, 9, 0 }), // nine joints, no data
                    EntityModelTestData.MonsterDat(1.0f)));

            var built = ModelBody.Of(EntityModelLoader.LoadMonsterModel(modelId, dats.ReadFile)!);
            var read = EntityModelLoader.ReadMonsterBody(modelId, dats.ReadFile)!.Value;

            Assert.Equal(built.Reach, read.Reach);
            Assert.Equal(built.SizeScales, read.SizeScales);
        }

        /// <summary>
        /// The retail models read without building them carry the same body as the built model (#713): plain monsters, part
        /// models (#608: Molaal Ja 1626, Golaal Ja 1603, the automaton 1977) and ones without reference 44.
        /// </summary>
        [Theory]
        [InlineData(783u)]
        [InlineData(404u)]
        [InlineData(1075u)]
        [InlineData(1626u)]
        [InlineData(1603u)]
        [InlineData(1977u)]
        public void RetailMonsters_ReadAsTheBuiltModel(uint modelId)
        {
            RetailData.SkipIfMissing();
            using var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var built = ModelBody.Of(EntityModelLoader.LoadMonsterModel(modelId, rm.LoadDatBytesByFileId)!);
            var read = EntityModelLoader.ReadMonsterBody(modelId, rm.LoadDatBytesByFileId)!.Value;
            Assert.Equal(built.Reach, read.Reach);
            Assert.Equal(built.SizeScales, read.SizeScales);
        }

        /// <summary>The race skeletons' reaches (#470), read without building a character.</summary>
        [Theory]
        [InlineData(CharacterRace.HumeMale, 0.4f)]
        [InlineData(CharacterRace.ElvaanMale, 0.399f)]
        [InlineData(CharacterRace.TaruMale, 0.3f)]
        [InlineData(CharacterRace.Galka, 0.8f)]
        public void RetailRaces_ReadTheMeasuredReach(CharacterRace race, float expected)
        {
            RetailData.SkipIfMissing();
            using var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.Equal(expected, EntityModelLoader.ReadRaceBody(race, rm.LoadDatBytes)!.Value.Reach!.Value, 3);
        }
    }
}

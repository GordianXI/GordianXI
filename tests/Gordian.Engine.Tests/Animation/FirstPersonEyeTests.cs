// tests/Gordian.Engine.Tests/Animation/FirstPersonEyeTests.cs
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Animation;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    /// <summary>The first-person eye height (#305, #933) of player race models and other models.</summary>
    public class FirstPersonEyeTests
    {
        /// <summary>A player race model takes its race's retail eye height, whatever its skeleton.</summary>
        [Theory]
        [InlineData(CharacterRace.HumeMale, 1.649f)]
        [InlineData(CharacterRace.TaruFemale, 0.913f)]
        [InlineData(CharacterRace.Galka, 2.095f)]
        public void RaceModel_TakesItsRacesHeight(CharacterRace race, float expected)
        {
            var model = new EntityModel { Race = race, IsCharacter = true };
            Assert.Equal(expected, FirstPersonEye.HeightOf(model));
        }

        /// <summary>A race with no measured height (an NPC child race) or a fixed model reads its skeleton, and has none without one.</summary>
        [Theory]
        [InlineData(CharacterRace.Unknown)]
        [InlineData(CharacterRace.MithraChild)]
        public void OtherModel_WithoutASkeleton_HasNoEyeHeight(CharacterRace race)
        {
            Assert.Null(FirstPersonEye.RaceHeightOf(race));
            Assert.Null(FirstPersonEye.HeightOf(new EntityModel { Race = race }));
        }
    }
}

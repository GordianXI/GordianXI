// tests/Gordian.Core.Tests/Animation/PresentationWaitTests.cs
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Tests.Resources;
using Xunit;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>
    /// A spell's <c>main</c> waits (0x3C) on the caster's release, 1 tick and then the shared <c>wash</c>'s 60, before its
    /// target stages (#772); with several targets the whole presentation, wait included, runs on a faster clock
    /// (<see cref="TargetPasses.SeveralTargetsTimeScale"/>, #773). Synthetic spell DATs, no game data.
    /// </summary>
    public class PresentationWaitTests
    {
        /// <summary>
        /// A synthetic Cure (spell 1, file 2801): <see cref="PresentationDatBuilder.SpellMain"/> plus the audio generator
        /// <c>gs00</c> (its linked data the pointer <c>gsnd</c>, sound 3032) spawned with the target stage, and the pointers.
        /// </summary>
        private static ActionAsset Spell()
        {
            byte[] dat = PresentationDatBuilder.Dat(
                PresentationDatBuilder.SpellMain(MotionRoutineBuilder.Command(0x02, 4, 0, 30, "gs00")),
                PresentationDatBuilder.Section("gs00", DatSectionType.ParticleGenerator, ParticleGeneratorDecoderTests.BuildSyntheticGeneratorPayload(
                    autoRun: false, linkedMeshId: "gsnd", linkedDataType: ParticleLinkedDataType.Audio)),
                PresentationDatBuilder.SoundPointer("gsnd", 3032),
                PresentationDatBuilder.SoundPointer("0303", 3037));
            return new ActionMotionLibrary(id => id == 2801 ? dat : null).Resolve(ActionCategory.MagicFinish, 1, CharacterRace.Unknown)!;
        }

        private static int TickOf(System.Collections.Generic.IReadOnlyList<RoutineSoundCue> cues, int sound) =>
            Assert.Single(cues, c => c.Choices.Contains(sound)).Tick;

        [Fact]
        public void Sounds_AfterTheReleaseWaitItOut_ForOneTarget()
        {
            var spell = Spell();
            var caster = PresentationDatBuilder.Caster();

            var sounds = spell.GetSoundsOnModel(caster);

            Assert.Equal(65, TickOf(sounds, 3037)); // the sound command
            Assert.Equal(65, TickOf(sounds, 3032)); // the audio generator
            Assert.Equal(4, TickOf(spell.GeneratorSounds, 3032)); // with no actor there is nothing to wait on
        }

        [Fact]
        public void Sounds_WaitOnTheReleaseOnTheFasterClock_ForSeveralTargets()
        {
            var spell = Spell();
            var caster = PresentationDatBuilder.Caster();

            var sounds = spell.GetSoundsOnModel(caster, targets: 2);

            Assert.Equal(47, TickOf(sounds, 3037)); // 65 x 0.72
            Assert.Equal(47, TickOf(sounds, 3032));
            Assert.Same(sounds, spell.GetSoundsOnModel(caster, targets: 2));
            Assert.NotSame(sounds, spell.GetSoundsOnModel(caster));
        }

        /// <summary>The release's own stop <c>stwh</c> starts with it either way; the spell's <c>eis9</c> after the release, sooner for several targets.</summary>
        [Fact]
        public void EffectCues_AfterTheReleaseWaitItOut_OnTheFasterClockForSeveralTargets()
        {
            var bank = Spell().Motion!;
            var caster = PresentationDatBuilder.Caster();

            var one = bank.GetEffectsOnModel(caster, ActionAsset.MainRoutine);
            var several = bank.GetEffectsOnModel(caster, ActionAsset.MainRoutine, severalTargets: true);

            Assert.Equal(new[] { new RoutineEffectCue(0, "stwh"), new RoutineEffectCue(65, "eis9") }, one.Where(c => c.Routine != "wash"));
            Assert.Equal(new[] { new RoutineEffectCue(0, "stwh"), new RoutineEffectCue(47, "eis9") }, several.Where(c => c.Routine != "wash"));
        }

        [Fact]
        public void ActorWait_IsTheReleasesLength()
        {
            var bank = Spell().Motion!;
            var caster = PresentationDatBuilder.Caster();

            Assert.Equal(61, bank.ActorWaitOnModel(caster)("shwh"));
            Assert.Equal(0, bank.ActorWaitOnModel(caster)("none"));
        }
    }
}

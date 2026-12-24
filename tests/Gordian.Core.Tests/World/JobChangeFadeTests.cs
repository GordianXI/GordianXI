// tests/Gordian.Core.Tests/World/JobChangeFadeTests.cs
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.World
{
    /// <summary>The job change effect's state (#1481): its colour fades, and the look held until the effect lets go of it.</summary>
    public class JobChangeFadeTests
    {
        private const uint Me = 0x01000001;

        private static SceneRoutine Routine() =>
            SceneRoutine.Decode(EffectRoutineBuilder.BuildPayload(313, EffectRoutineBuilder.JobChangeCommands()), "main")!;

        [Fact]
        public void AFadeAfterTheHold_StillPlays_AndOnlyThenIsTheColourDropped()
        {
            var track = new ActorColorTrack();
            track.Schedule(Routine(), 0.0);

            Assert.Equal(1f, track.Sample(144 / 60.0).W, 3);
            Assert.Equal(0.5f, track.Sample(177.5 / 60.0).W, 2);
            Assert.Equal(0f, track.Sample(211 / 60.0).W, 3);
            Assert.Equal(0f, track.Sample(251 / 60.0).W, 3); // past the hold: still out
            Assert.Equal(0f, track.Sample(286 / 60.0).W, 3);
            Assert.Equal(0.5f, track.Sample(300 / 60.0).W, 2);
            Assert.Equal(ActorColorTrack.AsDrawn, track.Sample(314 / 60.0));
            Assert.False(track.IsActive);
        }

        /// <summary>A second change 4 s after the first (retail on local LSB, 2026-12-24): the first still brings the body back, then the second takes it out.</summary>
        [Fact]
        public void ASecondChangeWhileHidden_PlaysBothFades()
        {
            var track = new ActorColorTrack();
            track.Schedule(Routine(), 0.0);
            track.Schedule(Routine(), 4.0);

            Assert.Equal(0f, track.Sample(4.5).W, 3);
            Assert.Equal(1f, track.Sample(5.3).W, 3);
            Assert.Equal(0f, track.Sample(8.0).W, 3);
            Assert.Equal(1f, track.Sample(9.3).W, 3);
        }

        [Fact]
        public void TheOldLook_IsDrawnUntilTheEffectLetsGoOfIt()
        {
            var entity = new PlayerEntity(Me, 5);
            entity.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1040 });
            var old = entity.Appearance.Copy();
            entity.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1000 });
            Assert.Equal(0x1000, entity.DrawnAppearance.Head);
            Assert.False(entity.IsChangingJob);

            double now = SceneClock.Seconds;
            entity.JobChange = new JobChangeFade(old, now + 1000, now + 2000);
            Assert.Equal((0x1040, true), (entity.DrawnAppearance.Head, entity.IsChangingJob));

            entity.JobChange = new JobChangeFade(old, now - 1, now + 1000); // let go: the new look comes back
            Assert.Equal((0x1000, true), (entity.DrawnAppearance.Head, entity.IsChangingJob));

            entity.JobChange = new JobChangeFade(old, now - 2, now - 1); // over, with nothing to end it
            Assert.Equal((0x1000, false), (entity.DrawnAppearance.Head, entity.IsChangingJob));
        }

        [Fact]
        public void AnEventsLook_WinsOverTheHeldOne()
        {
            var entity = new PlayerEntity(Me, 5) { EventAppearance = new EntityAppearance { ModelId = 7 } };
            entity.JobChange = new JobChangeFade(new EntityAppearance(), SceneClock.Seconds + 1000, SceneClock.Seconds + 2000);
            Assert.Equal(7u, entity.DrawnAppearance.ModelId);
        }
    }
}

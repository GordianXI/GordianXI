// tests/Gordian.Core.Tests/World/SceneClockTests.cs
using System.Diagnostics;
using Gordian.Core.Animation;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.World
{
    /// <summary>The scene clock's override is process-wide: its tests run alone.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class SceneClockCollection
    {
        public const string Name = "SceneClock";
    }

    /// <summary>
    /// The scene clock (the event camera and fades, actor effects, the animation's frame claim): the wall clock, or the game
    /// clock the App sets (#964), stepped once per frame in capture mode.
    /// </summary>
    [Collection(SceneClockCollection.Name)]
    public class SceneClockTests
    {
        private const float Step = 2f / 60f;

        [Fact]
        public void FollowsTheOverride_ElseTheWallClock()
        {
            var previous = SceneClock.Override;
            try
            {
                double game = 1000.0;
                SceneClock.Override = () => game;
                Assert.Equal(1000.0, SceneClock.Seconds);
                Assert.Equal(ActorColorTrack.Now, SceneClock.Seconds);
                game += 4 / 60.0; // a step of four 60 Hz frames, whatever the wall clock did meanwhile
                Assert.Equal(1000.0 + 4 / 60.0, SceneClock.Seconds);

                SceneClock.Override = null;
                double wall = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                Assert.InRange(SceneClock.Seconds, wall, wall + 1.0);
            }
            finally
            {
                SceneClock.Override = previous;
            }
        }

        [Fact]
        public void FrameClaim_OnTheGameClock_GivesEachFrameExactlyItsStep()
        {
            var previous = SceneClock.Override;
            try
            {
                double game = 5000.0;
                SceneClock.Override = () => game;
                SceneClock.StepsPerFrame = true;
                var state = new EntityAnimationState();
                Assert.Equal(Step, state.ClaimFrameTime(Step)); // first claim: the frame's own step

                game += 2 / 60.0;
                Assert.Equal(Step, state.ClaimFrameTime(Step)); // one step later: all of it
                Assert.Equal(0f, state.ClaimFrameTime(Step)); // a second viewport drawing the same frame: nothing

                game += 2 / 60.0 - 0.000005; // 5 µs short of a step (rounding between clocks): still the whole step
                Assert.Equal(Step, state.ClaimFrameTime(Step));

                // Another viewport, drawing at its own wall interval, draws the body first after a step: it takes the
                // whole step, and the capturing viewport nothing.
                game += 2 / 60.0;
                Assert.Equal(Step, state.ClaimFrameTime(0.016f), 4);
                Assert.Equal(0f, state.ClaimFrameTime(Step));
            }
            finally
            {
                SceneClock.Override = previous;
                SceneClock.StepsPerFrame = false;
            }
        }

        [Fact]
        public void FrameClaim_InNormalPlay_CatchesUpAtMostMaxFrameClaim()
        {
            // Normal play (#964): the game clock carried on between steps, each viewport drawing by its change. A claim is
            // the scene time since the last one (#885), so a body drawn again after a gap catches up at most
            // MaxFrameClaimSeconds (or the frame's delta, when longer), not the whole gap.
            var previous = SceneClock.Override;
            try
            {
                double game = 7000.0;
                SceneClock.Override = () => game;
                var state = new EntityAnimationState();
                const float Frame = 1f / 120f;
                Assert.Equal(Frame, state.ClaimFrameTime(Frame));
                game += Frame;
                Assert.Equal(Frame, state.ClaimFrameTime(Frame));
                Assert.Equal(0f, state.ClaimFrameTime(Frame)); // a second viewport on the same frame

                game += 60.0; // not drawn for a minute
                Assert.Equal(EntityAnimationState.MaxFrameClaimSeconds, state.ClaimFrameTime(Frame));
            }
            finally
            {
                SceneClock.Override = previous;
            }
        }
    }
}

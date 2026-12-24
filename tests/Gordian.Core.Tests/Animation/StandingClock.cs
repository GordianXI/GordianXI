// tests/Gordian.Core.Tests/Animation/StandingClock.cs
using System.Diagnostics;
using Gordian.Core.Animation;

namespace Gordian.Core.Tests.Animation
{
    /// <summary>Animation states for tests that count exact frames, which real time can't move (#1616, #1650).</summary>
    internal static class StandingClock
    {
        /// <summary>
        /// A state whose clock stands still: an action stamped with its <see cref="EntityAnimationState.Now"/> has never waited,
        /// however long a loaded machine takes to reach the next frame, so it starts at its first tick.
        /// </summary>
        public static EntityAnimationState NewState()
        {
            long start = Stopwatch.GetTimestamp();
            return new EntityAnimationState { Clock = () => start };
        }
    }
}

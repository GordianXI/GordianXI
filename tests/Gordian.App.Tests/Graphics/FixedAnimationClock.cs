// tests/Gordian.App.Tests/Graphics/FixedAnimationClock.cs
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Gordian.Core.World;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// An animation clock for offscreen render tests: the entities attached to it move by exactly the step the test renders
    /// with, whatever the machine's load. A body's frame claim (<c>EntityAnimationState.ClaimFrameTime</c>) otherwise takes
    /// the wall-clock time since its last frame (#964), so a test rendering at <c>dt &gt; 0</c> posed its bodies differently
    /// from run to run, and further apart under a full test run (#855). Advance it by the render's <c>dt</c> before each
    /// <c>Render</c>. Each test owns its clock: the process-wide <c>SceneClock.Override</c> would reach tests running in
    /// parallel.
    /// </summary>
    internal sealed class FixedAnimationClock
    {
        private long _ticks;

        /// <summary>Puts an entity's animation on this clock and returns it.</summary>
        public T Attach<T>(T entity) where T : WorldEntity
        {
            entity.Animation.Clock = () => Interlocked.Read(ref _ticks);
            return entity;
        }

        /// <summary>Puts every entity's animation on this clock.</summary>
        public void AttachAll(IEnumerable<WorldEntity> entities)
        {
            foreach (var entity in entities) Attach(entity);
        }

        /// <summary>Moves the clock on by one render step of <paramref name="seconds"/>.</summary>
        public void Advance(float seconds) => Interlocked.Add(ref _ticks, (long)System.Math.Round(seconds * (double)Stopwatch.Frequency));
    }
}

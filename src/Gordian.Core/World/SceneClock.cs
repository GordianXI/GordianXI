// src/Gordian.Core/World/SceneClock.cs
using System;
using System.Diagnostics;

namespace Gordian.Core.World
{
    /// <summary>
    /// The clock the scene's timings run on, in seconds on the wall clock's scale: the event camera and fades
    /// (<c>EventPresentation</c>), actor colour fades and actor effects (<see cref="ActorColorTrack.Now"/>), the animation's
    /// frame-time claim (<see cref="Animation.EntityAnimationState.ClaimFrameTime"/>), door leaves and the zone loading fade.
    /// The App sets the game clock here (#964, <c>docs/events/vm.md</c>, "The game clock"), so all of them keep step with the
    /// event VM: in normal play carried on between the 30 Hz steps, in capture mode stepped once per presented frame
    /// (<c>docs/events/capture-mode.md</c>). Until then, and in tests, it is the wall clock.
    /// </summary>
    public static class SceneClock
    {
        /// <summary>A clock that replaces the wall clock for the whole process, in seconds on its scale, or null.</summary>
        public static Func<double>? Override { get; set; }

        /// <summary>
        /// Whether the clock moves once per presented frame (capture mode): a body's frame claim then takes the whole game
        /// time since its last claim, whichever viewport draws it first (<see cref="Animation.EntityAnimationState.ClaimFrameTime"/>).
        /// </summary>
        public static bool StepsPerFrame { get; set; }

        /// <summary>The clock now, in seconds.</summary>
        public static double Seconds => Override?.Invoke() ?? Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        /// <summary>The clock now in <see cref="Stopwatch"/> ticks (an override rounded up to a whole tick).</summary>
        public static long Timestamp => Override is { } clock ? (long)Math.Ceiling(clock() * Stopwatch.Frequency) : Stopwatch.GetTimestamp();
    }
}

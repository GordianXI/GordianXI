// src/Gordian.Core/World/ActorColorTrack.cs
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Gordian.Core.World
{
    /// <summary>
    /// The colour an entity's routines draw it with (#206, #311): the routine command 0x29 moves it toward a B, G, R, A
    /// colour over a duration (<see cref="Resources.Events.SceneCommandKind.ActorColor"/>), 0x2E holds the routine's changes for a
    /// while and then drops them (<see cref="Resources.Events.SceneCommandKind.ActorHold"/>), once its last fade is over. Values are
    /// multipliers, 1 = as drawn (the routines' half-scale 0x80). Thread-safe: the network thread and the event schedule,
    /// the renderer samples.
    /// <para>
    /// A fade starts from the colour on the entity when it starts and goes linearly to its target; a later fade takes over
    /// from wherever the earlier one had got to (the easing is not known; *inference*, as for the scene fades).
    /// </para>
    /// </summary>
    public sealed class ActorColorTrack
    {
        /// <summary>A fade; <see cref="Group"/> is the <see cref="Schedule"/> or <see cref="Hide"/> call that added it.</summary>
        private readonly record struct Fade(double Start, double Duration, Vector4 Target, int Group);

        private readonly object _gate = new();
        private readonly List<Fade> _fades = new();
        private readonly List<(int Group, double Until)> _holds = new();
        private int _lastGroup;

        /// <summary>The colour of an entity drawn as is.</summary>
        public static readonly Vector4 AsDrawn = Vector4.One;

        /// <summary>Whether anything is scheduled (the renderer skips the sample otherwise).</summary>
        public bool IsActive { get { lock (_gate) return _fades.Count > 0; } }

        /// <summary>The multiplier of a routine colour <c>B G R A</c> from the low byte (0x80 = 1).</summary>
        public static Vector4 ColorOf(uint bgra) =>
            new(((bgra >> 16) & 0xFF) / 128f, ((bgra >> 8) & 0xFF) / 128f, (bgra & 0xFF) / 128f, ((bgra >> 24) & 0xFF) / 128f);

        private void Add(Fade fade)
        {
            lock (_gate)
            {
                int at = _fades.Count;
                while (at > 0 && _fades[at - 1].Start > fade.Start) at--;
                _fades.Insert(at, fade);
            }
        }

        /// <summary>
        /// Hides the entity from <paramref name="from"/> until <paramref name="until"/> (seconds), then draws it as the rest of
        /// the track says: a summoned pet waiting for its appearance to start (#889).
        /// </summary>
        public void Hide(double from, double until)
        {
            int group;
            lock (_gate) group = ++_lastGroup;
            Add(new Fade(from, 0.0, AsDrawn with { W = 0f }, group));
            HoldUntil(group, until);
        }

        /// <summary>
        /// Holds the colour changes of schedule <paramref name="group"/> until <paramref name="until"/> (seconds): then they are
        /// dropped. A later hold of the same schedule extends it.
        /// </summary>
        private void HoldUntil(int group, double until)
        {
            lock (_gate)
            {
                int at = _holds.Count - 1;
                while (at >= 0 && _holds[at].Group != group) at--;
                if (at < 0) _holds.Add((group, until));
                else if (until > _holds[at].Until) _holds[at] = (group, until);
            }
        }

        /// <summary>
        /// Schedules a routine's colour commands from <paramref name="startSeconds"/>: each 0x29 a fade, each 0x2E a hold
        /// to its end, or to the end of the schedule's last fade when that is later (the job change's body comes back over ticks
        /// 287-313, past its 250-tick 0x2E, #1481), and, with <paramref name="resolve"/>, those of the routines it starts with 0x03 at their start (Upper
        /// Jeuno 10221's <c>kie0</c> starts <c>eff0</c>, whose 0x29 dims Iroha, #237). A hold drops the changes of this
        /// schedule alone: an avatar's departure (<c>sdep</c>'s 0x2E, 256 ticks) ends after the server's <c>kesu</c> (no 0x2E)
        /// has faded it out, and that fade stays, so the avatar stays out until its despawn (#889).
        /// <paramref name="from"/>, when given, is the colour the routine starts from (an event's 0x6C alpha), dropped with it.
        /// Returns whether there were any changes.
        /// </summary>
        public bool Schedule(Resources.Events.SceneRoutine routine, double startSeconds, Func<string, Resources.Events.SceneRoutine?>? resolve = null,
            Vector4? from = null)
        {
            ArgumentNullException.ThrowIfNull(routine);
            int group;
            lock (_gate) group = ++_lastGroup;
            if (from is { } start) Add(new Fade(startSeconds, 0.0, start, group));
            bool any = Schedule(routine, startSeconds, resolve, 0, group) || from != null;
            lock (_gate)
            {
                double lastFadeEnd = double.NegativeInfinity;
                for (int f = 0; f < _fades.Count; f++)
                {
                    if (_fades[f].Group == group) lastFadeEnd = Math.Max(lastFadeEnd, _fades[f].Start + _fades[f].Duration);
                }
                for (int h = _holds.Count - 1; h >= 0; h--)
                {
                    if (_holds[h].Group != group) continue;
                    // A hold with no change of its own holds nothing; kept, it would stay until a sample that may never come.
                    if (double.IsNegativeInfinity(lastFadeEnd)) _holds.RemoveAt(h);
                    else if (lastFadeEnd > _holds[h].Until) _holds[h] = (group, lastFadeEnd);
                }
            }
            return any;
        }

        private bool Schedule(Resources.Events.SceneRoutine routine, double startSeconds, Func<string, Resources.Events.SceneRoutine?>? resolve, int depth, int group)
        {
            bool any = false;
            foreach (var command in routine.Commands)
            {
                double start = startSeconds + command.StartFrame / FramesPerSecond;
                switch (command.Kind)
                {
                    case Resources.Events.SceneCommandKind.ActorColor:
                        Add(new Fade(start, Math.Max(0.0, command.Duration / FramesPerSecond), ColorOf(command.Color), group));
                        any = true;
                        break;
                    case Resources.Events.SceneCommandKind.ActorHold:
                        HoldUntil(group, start + command.Duration / FramesPerSecond);
                        any = true;
                        break;
                    case Resources.Events.SceneCommandKind.StartRoutine when resolve != null && depth < MaxNesting && command.Reference != routine.Name:
                        if (resolve(command.Reference) is { } started) any |= Schedule(started, start, resolve, depth + 1, group);
                        break;
                }
            }
            return any;
        }

        /// <summary>How deep <see cref="Schedule"/> follows routines that start routines.</summary>
        private const int MaxNesting = 4;

        /// <summary>Routine frames per second.</summary>
        public const double FramesPerSecond = 60.0;

        /// <summary>The clock the tracks are scheduled and sampled on, in seconds (<see cref="SceneClock"/>).</summary>
        public static double Now => SceneClock.Seconds;

        /// <summary>Drops every change (a new spawn, the end of an event).</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _fades.Clear();
                _holds.Clear();
            }
        }

        /// <summary>Drops schedule <paramref name="group"/>'s fades (under <see cref="_gate"/>).</summary>
        private void RemoveGroup(int group)
        {
            for (int f = _fades.Count - 1; f >= 0; f--)
            {
                if (_fades[f].Group == group) _fades.RemoveAt(f);
            }
        }

        /// <summary>The colour multiplier (R, G, B, A) at <paramref name="now"/> seconds.</summary>
        public Vector4 Sample(double now)
        {
            lock (_gate)
            {
                // Indexed, without lambdas: the renderer samples every frame.
                for (int h = _holds.Count - 1; h >= 0; h--)
                {
                    if (now < _holds[h].Until) continue;
                    RemoveGroup(_holds[h].Group);
                    _holds.RemoveAt(h);
                }
                var color = AsDrawn;
                for (int i = 0; i < _fades.Count; i++)
                {
                    var fade = _fades[i];
                    if (fade.Start > now) break;
                    // The fade runs until the next one starts (or now).
                    double end = i + 1 < _fades.Count && _fades[i + 1].Start <= now ? _fades[i + 1].Start : now;
                    float t = fade.Duration <= 0 ? 1f : (float)Math.Clamp((end - fade.Start) / fade.Duration, 0.0, 1.0);
                    color = Vector4.Lerp(color, fade.Target, t);
                }
                return color;
            }
        }
    }
}

// src/Gordian.Core/Animation/TargetPasses.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Animation
{
    /// <summary>
    /// An action presentation's per-target passes (#773): what its <c>main</c> starts from inside its per-target block
    /// (ops 0x31 / 0x32, <see cref="Resources.Graphics.MotionRoutineDecoder.TargetSteps"/>) plays once for each target of the
    /// action, in the S2C 0x028's target order, each pass the block's length after the one before. The flattened sounds
    /// carry that length (<see cref="RoutineSoundCue.TargetStepTicks"/>) for the first target only; these add the other
    /// targets' passes. The effects' passes are the effect players' (<c>SceneEffectPlayer</c>), and the results' the request's
    /// (<see cref="MotionRoutine.HitTargetStepTicks"/>).
    /// <para>
    /// An action on several targets also plays its presentation faster (<see cref="SeveralTargetsTimeScale"/>): the
    /// flattened cues and results of one are on its scaled clock already (<see cref="Scaled(IReadOnlyList{RoutineSoundCue})"/>).
    /// </para>
    /// </summary>
    public static class TargetPasses
    {
        /// <summary>
        /// How long an action presentation's ticks last, as a fraction of their authored length, when the action shows
        /// results on several targets: its <c>main</c> runs that much faster, the wait on the actor's release included,
        /// while the actor's own body motion keeps its speed. Measured against retail (LSB, West Sarutabaruta, 2026-12-04 / 05,
        /// #773, the camera rig with the zone music off, each sound found by cross-correlating its decoded <c>.spw</c> with
        /// the recordings): a white mage's Protectra I-V and Shellra I-V on two and three party members spaced their
        /// per-target sounds 0.705-0.74 of the block length apart (a 120-tick block 86-91 ticks) and their main sounds 0.70-0.73
        /// of the authored gap; a dummy's Sandspin and Sheep Song on two and three players 0.70-0.75; the same casts on one
        /// target 1.00-1.02. Retail's first sound of a three-target Protectra IV came 0.84-0.95 s after the finish packet,
        /// where the scaled release wait puts it at 0.86 (no wait: 0.13, solo: 1.16). The same at 30 and 60 frames a second;
        /// the caster's release motion was as long as solo. Retail moves between sessions, not within one: Protectra IV's step
        /// on three targets came at 0.71-0.74 of the block in three rig sessions, 0.72-0.78 in one and 0.75-0.88 in three
        /// others (2026-12-04 / 05), for no reason found. PROVISIONAL: the value of most sessions, one for every kind of presentation, from spells
        /// and monster moves; weapon skills and job abilities were not measured (their sounds were not heard on the rig).
        /// </summary>
        public const float SeveralTargetsTimeScale = 0.72f;

        /// <summary><paramref name="ticks"/> on a several-target presentation's clock (<see cref="SeveralTargetsTimeScale"/>), rounded.</summary>
        public static int ScaleTicks(int ticks) => (int)MathF.Round(ticks * SeveralTargetsTimeScale);

        /// <summary>
        /// A clip step of the presentation's own on a several-target presentation's clock (#888): its start, length and
        /// blends at <see cref="SeveralTargetsTimeScale"/> of their ticks and its clip played that much faster. Healing Ruby
        /// II on two targets (Carbuncle's leap, file 49396: <c>wr00</c> from tick 0, six loops of <c>wr10</c> from 68,
        /// <c>wr20</c> from 188) was filmed on LandSandBoat against retail (West Sarutabaruta, 2026-12-11, the camera rig):
        /// retail's Carbuncle leaves the ground 0.25 s after the finish packet and lands at 2.65, GordianXI's on the authored
        /// clock at 0.35 and 3.6; 0.72 of each is 0.25 and 2.6. The actor's own clips (a spell's release) start on the faster
        /// clock but keep their length and speed.
        /// </summary>
        public static MotionSegment ScaleSegment(MotionSegment segment) => segment with
        {
            StartTick = ScaleTicks(segment.StartTick),
            DurationTicks = ScaleTicks(segment.DurationTicks),
            BlendInTicks = ScaleTicks(segment.BlendInTicks),
            BlendOutTicks = ScaleTicks(segment.BlendOutTicks),
            Speed = segment.Speed / SeveralTargetsTimeScale,
        };

        /// <summary>
        /// <paramref name="cues"/> on a several-target presentation's clock: each tick and per-target step scaled
        /// (<see cref="ScaleTicks"/>); the same list when it is empty.
        /// </summary>
        public static IReadOnlyList<RoutineSoundCue> Scaled(IReadOnlyList<RoutineSoundCue> cues) =>
            Scale(cues, c => c with { Tick = ScaleTicks(c.Tick), TargetStepTicks = ScaleTicks(c.TargetStepTicks) });

        /// <summary>As <see cref="Scaled(IReadOnlyList{RoutineSoundCue})"/>, for the effects a routine starts (their ticks).</summary>
        public static IReadOnlyList<RoutineEffectCue> Scaled(IReadOnlyList<RoutineEffectCue> cues) =>
            Scale(cues, c => c with { Tick = ScaleTicks(c.Tick) });

        /// <summary>
        /// <paramref name="cues"/> with a copy of each cue that has a per-target step for every further target, pass k at its
        /// tick plus k steps; by tick, stable. <paramref name="cues"/> itself for one target or when no cue has a step.
        /// </summary>
        public static IReadOnlyList<RoutineSoundCue> Of(IReadOnlyList<RoutineSoundCue> cues, int targets)
        {
            ArgumentNullException.ThrowIfNull(cues);
            if (targets <= 1 || !cues.Any(c => c.TargetStepTicks > 0)) return cues;
            var all = new List<RoutineSoundCue>(cues);
            foreach (var cue in cues)
            {
                if (cue.TargetStepTicks <= 0) continue;
                for (int k = 1; k < targets; k++) all.Add(cue with { Tick = cue.Tick + k * cue.TargetStepTicks, Pass = k });
            }
            return all.OrderBy(c => c.Tick).ToArray();
        }

        private static IReadOnlyList<T> Scale<T>(IReadOnlyList<T> cues, Func<T, T> scale)
        {
            ArgumentNullException.ThrowIfNull(cues);
            return cues.Count == 0 ? cues : cues.Select(scale).ToArray();
        }
    }
}

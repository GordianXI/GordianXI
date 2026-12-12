// src/Gordian.Core/Animation/EntityAnimationState.Trace.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Animation
{
    /// <summary>What happened on an entity's body (<see cref="MotionTrace"/>).</summary>
    public enum MotionTraceKind : byte
    {
        /// <summary>It started.</summary>
        Started,

        /// <summary>It ended.</summary>
        Ended,

        /// <summary>A looping clip finished a cycle.</summary>
        Looped,
    }

    /// <summary>Which side of a motion a trace is about (the cutscene capture spec's <c>routine</c> and <c>clip</c> kinds).</summary>
    public enum MotionTracePart : byte
    {
        /// <summary>
        /// A motion routine the script or server asked for (<c>tlk0</c>, <c>oro1</c>, <c>kesu</c>): from the body starting it
        /// until it finishes. A routine that plays once ends when the body returns to its stance; one whose last clip loops
        /// until replaced (<c>tlk0</c>) or for a chant's length ends when its one pass is over, its clip looping on.
        /// </summary>
        Routine,

        /// <summary>A body animation from the DATs (<c>idl0</c>, <c>or20</c>): a routine's step, or the stance by itself.</summary>
        Clip,
    }

    /// <summary>Why a routine or clip ended.</summary>
    public enum MotionEndReason : byte
    {
        /// <summary>It played to its end.</summary>
        Finished,

        /// <summary>Another routine or clip took the body.</summary>
        Replaced,

        /// <summary>It was stopped: a stop request, an interrupt, a move, a death or a new model.</summary>
        Stopped,
    }

    /// <summary>
    /// One change on an entity's body, as the cutscene capture's timeline records it (the Engine's <c>CaptureTimeline</c>).
    /// Times are 60 Hz ticks on the body's own clock.
    /// </summary>
    /// <param name="Kind">Start, end or a finished loop.</param>
    /// <param name="Part">A routine or a clip.</param>
    /// <param name="Name">
    /// The four-character name: a routine's as the DAT spells it, a clip's by its part-0 DAT name. GordianXI joins a clip's
    /// body-region parts (<c>idl0</c>, <c>idl1</c>, <c>idl2</c>; <c>or20</c>-<c>or22</c>) into one clip named by the stem
    /// (<c>idl</c>, <c>or2</c>); such a joined clip is reported as the stem plus <c>0</c>, the DAT's part 0 (see
    /// <c>docs/events/capture-mode.md</c>).
    /// </param>
    /// <param name="Parent">For a clip a routine plays, that routine's name; null for the stance by itself.</param>
    /// <param name="Loops">For a clip, whether it loops (until replaced, or a set number of times); false for a routine.</param>
    /// <param name="LengthTicks">
    /// A routine's whole length (<see cref="EntityAnimationState.OnePassTicks"/>); a routine's clip, its step's duration (one
    /// cycle for a looping step); a clip no routine started (the idle), its cycle. 0 when unknown.
    /// </param>
    /// <param name="LoopEndTicks">
    /// For a clip on <see cref="MotionTraceKind.Looped"/>, the clip's clock at the loop's end, from the clip's start; on the
    /// snapshot, that of the last loop already completed (0: none).
    /// </param>
    /// <param name="Count">On <see cref="MotionTraceKind.Looped"/> (and the snapshot), the cycles completed since the clip started.</param>
    /// <param name="Why">On <see cref="MotionTraceKind.Ended"/>, why it ended.</param>
    /// <param name="BlendInTicks">
    /// On a clip's <see cref="MotionTraceKind.Started"/>, its blend-in as the DAT gives it (60 Hz ticks): a routine step's
    /// blend-in, or for the stance returning after a routine, that routine's last step's blend-out; null when the DAT gives
    /// none (the engine's own blend between stance clips).
    /// </param>
    public readonly record struct MotionTrace(
        MotionTraceKind Kind,
        MotionTracePart Part,
        string Name,
        string? Parent,
        bool Loops,
        int LengthTicks,
        int LoopEndTicks,
        int Count,
        MotionEndReason Why,
        int? BlendInTicks = null);

    /// <summary>
    /// The motion trace (cutscene capture, see <c>docs/events/capture-mode.md</c>): while a sink is attached, every start and
    /// end of the body's routines and clips, and every finished loop of a looping clip, is reported as it happens, on the
    /// thread that advances the animation (the renderer's). Routines report from <see cref="StartAction"/> and
    /// <c>EndAction</c>, a routine's clips from <c>EnterSegment</c>, so several in one frame are all seen; a step reaching
    /// its duration, a loop, a routine's one pass and the stance clip are checked after each advance. Nothing runs while no
    /// sink is attached.
    /// <para>
    /// When a clip starts and ends follows the cutscene capture spec ("Clip", 2026-12-09): a clip starts on the frame its
    /// blend-in begins (a routine's step at the step's start, the stance at the blend from the routine before it), and
    /// ends <c>finished</c> on the frame its step's duration is reached, even when the next step takes over on that same
    /// frame; <c>replaced</c> when something takes over before that.
    /// </para>
    /// </summary>
    public sealed partial class EntityAnimationState
    {
        /// <summary>The sink the trace reports to, or null (no tracing).</summary>
        internal Action<MotionTrace>? Trace { get; private set; }

        /// <summary>The routine the trace reported started and not yet ended.</summary>
        private MotionRoutine? _traceRoutine;

        /// <summary>The clip the trace reported started and not yet ended (it may have finished and hold its last pose).</summary>
        private AnimationClip? _traceClip;

        /// <summary>The routine that plays <see cref="_traceClip"/>, or null for the stance.</summary>
        private string? _traceClipParent;

        /// <summary>Whether the traced clip loops, its speed (for the cycle in ticks), and whether it already finished.</summary>
        private bool _traceClipLoops;
        private float _traceClipSpeed = 1f;
        private bool _traceClipFinished;

        /// <summary>The traced clip's elapsed time after the last advance (a drop means it restarted).</summary>
        private float _traceClipElapsed;

        /// <summary>Loops the traced clip has completed so far.</summary>
        private int _traceLoopCount;

        /// <summary>The traced clip's blend-in as the DAT gives it, or null.</summary>
        private int? _traceClipBlendIn;

        /// <summary>
        /// The traced clip's length as reported (spec "Timeline", <c>length</c>): a routine step's duration, one cycle for a
        /// looping step or a clip no routine started; null to use the clip's cycle.
        /// </summary>
        private int? _traceClipLength;

        /// <summary>
        /// For a routine's step with an end, the routine that plays it and the routine tick its duration is reached at (the
        /// step's start plus its duration); null / NaN for the stance or a step that loops until replaced (loop count 0).
        /// </summary>
        private MotionRoutine? _traceStepRoutine;
        private float _traceStepEnd = float.NaN;

        /// <summary>The blend-out of the routine that just ended, for the stance clip its end brings back on the same advance.</summary>
        private int? _pendingStanceBlend;

        /// <summary>
        /// A script's event gesture (<see cref="ActionRequest.IsScriptGesture"/>) that played to its end, reported ended on the
        /// next advance (#966): retail counts a routine as
        /// playing until the frame after its last clip ends (event 3504: <c>or20</c> finished at c814, <c>oro1</c> ended at
        /// c816). <see cref="_traceEndFresh"/> is set on the advance it finished, which does not report it yet.
        /// </summary>
        private MotionRoutine? _traceEndNext;
        private bool _traceEndFresh;

        /// <summary>
        /// Starts tracing into <paramref name="sink"/> and returns what the body plays now: the running routine and the clip,
        /// as <see cref="MotionTraceKind.Started"/> records, a looping clip's with the loops it has completed. Call on the thread that advances the animation, or while it waits. A second viewport advancing the body
        /// meanwhile can leave the snapshot inconsistent, or make it throw; the caller then tries again.
        /// </summary>
        internal IReadOnlyList<MotionTrace> AttachTrace(Action<MotionTrace> sink)
        {
            ArgumentNullException.ThrowIfNull(sink);
            _traceRoutine = null;
            _traceClip = null;
            _traceEndNext = null;
            var now = new List<MotionTrace>(2);
            if (ActiveRoutine is { } routine && !RoutinePassOver(routine))
            {
                _traceRoutine = routine;
                now.Add(RoutineRecord(MotionTraceKind.Started, routine));
            }
            if (CurrentClip is { } clip)
            {
                bool inAction = ActiveRoutine != null && _segmentIndex >= 0;
                float speed = inAction ? ActiveRoutine!.Segments[_segmentIndex].Speed : 1f;
                BeginClip(clip, inAction ? ActiveRoutine!.Name : null, LoopsCurrentClip, speed);
                if (inAction) BeginStep(ActiveRoutine!, ActiveRoutine!.Segments[_segmentIndex], clip);
                _traceClipElapsed = ElapsedSeconds;
                _traceClipFinished = !_traceClipLoops && (inAction ? StepReached() : ClipPlayedThrough(clip, ElapsedSeconds));
                _traceLoopCount = _traceClipLoops ? CompletedLoops(clip, ElapsedSeconds) : 0;
                if (!_traceClipFinished)
                {
                    int cycle = CycleTicks(clip, speed);
                    now.Add(ClipRecord(MotionTraceKind.Started) with
                    {
                        Count = _traceLoopCount,
                        LoopEndTicks = _traceLoopCount * cycle,
                    });
                }
            }
            // Published last: an advance on another thread traces only once the state above is set.
            Trace = sink;
            return now;
        }

        /// <summary>Stops tracing.</summary>
        internal void DetachTrace()
        {
            // Only the sink: another viewport may be advancing (and tracing) this body right now, and AttachTrace starts over.
            Trace = null;
        }

        /// <summary>
        /// The routine of an event gesture asked for but not started yet (queued behind the body, or not yet taken in), or
        /// null. An event gesture on an entity the renderer does not advance (off screen) waits here until it is drawn again.
        /// </summary>
        internal string? PendingEventMotion
        {
            get
            {
                if (_queuedEventMotion is { } queued) return queued;
                foreach (var incoming in _incomingActions)
                {
                    if (incoming.Motion == ActionMotion.EventMotion) return incoming.Routine;
                }
                return null;
            }
        }

        /// <summary>
        /// The queue's event gesture as of the last advance: the queue belongs to the thread that advances the body, which may
        /// not be the one asking.
        /// </summary>
        private volatile string? _queuedEventMotion;

        private string? QueuedEventMotion()
        {
            foreach (var queued in _queuedActions)
            {
                if (queued.Motion == ActionMotion.EventMotion) return queued.Routine;
            }
            return null;
        }

        /// <summary><paramref name="routine"/> is about to start on the body (<see cref="StartAction"/>): its clips follow.</summary>
        private void TraceActionStarting(MotionRoutine routine)
        {
            if (Trace is not { } sink) return;
            FlushRoutineEnd(sink);
            // A step of the routine before (kept as the pose this one blends from) that reached its duration finished.
            FinishStepIfReached(sink);
            if (_traceRoutine != null) TraceActionEnded(MotionEndReason.Replaced);
            _traceRoutine = routine;
            sink(RoutineRecord(MotionTraceKind.Started, routine));
        }

        /// <summary>
        /// The routine left the body for <paramref name="why"/> (<c>EndAction</c>, or a work schedule starting over). With
        /// <paramref name="keepPose"/> the body stays on the routine's clip (the next gesture blends in from it, a state
        /// routine rests on its last pose, or a stopped turn routine's idle step carries on as the stance): that clip carries
        /// on as it is, no stance starts, and a stop does not end it.
        /// </summary>
        /// <param name="cutShort">
        /// A turn routine cut by TurnCancel: reported as finished on this tick, as retail does (Gondebaud's @tl0, event 3504,
        /// #969), not a frame later like a gesture that played to its end.
        /// </param>
        private void TraceActionEnded(MotionEndReason why, bool keepPose = false, bool cutShort = false)
        {
            if (Trace is not { } sink) return;
            // The routine's clip goes with it: finished when its step's duration was reached on this same advance, else the
            // next routine's clip or the stance replaces it, or the stop ends it.
            FinishStepIfReached(sink);
            if (_traceClipParent != null && why == MotionEndReason.Stopped && !keepPose) EndClip(MotionEndReason.Stopped);
            if (keepPose) _traceClipParent = null;
            if (cutShort)
            {
                // The turn routine's idle step carries on as a looping idle: traced as looping from here, its loops reported.
                _traceClipLoops = true;
                _traceStepRoutine = null;
                _traceClipLength = null;
            }
            // The stance this end brings back blends in over the routine's last step's blend-out.
            else if (!keepPose && ActiveRoutine is { Segments.Count: > 0 } ending) _pendingStanceBlend = ending.Segments[^1].BlendOutTicks;
            if (_traceRoutine is not { } routine) return;
            _traceRoutine = null;
            if (cutShort) sink(RoutineRecord(MotionTraceKind.Ended, routine) with { Why = MotionEndReason.Finished });
            else ReportRoutineEnded(sink, routine, why);
        }

        /// <summary>
        /// Reports <paramref name="routine"/> ended, or for an event gesture that finished, keeps it for the next advance
        /// (<see cref="_traceEndNext"/>).
        /// </summary>
        private void ReportRoutineEnded(Action<MotionTrace> sink, MotionRoutine routine, MotionEndReason why)
        {
            if (why == MotionEndReason.Finished && _actionRequest is { IsScriptGesture: true })
            {
                FlushRoutineEnd(sink);
                _traceEndNext = routine;
                _traceEndFresh = true;
                return;
            }
            sink(RoutineRecord(MotionTraceKind.Ended, routine) with { Why = why });
        }

        /// <summary>Reports the event gesture kept from an earlier advance as ended (before anything else starts or ends).</summary>
        private void FlushRoutineEnd(Action<MotionTrace> sink)
        {
            if (_traceEndNext is not { } routine) return;
            _traceEndNext = null;
            sink(RoutineRecord(MotionTraceKind.Ended, routine) with { Why = MotionEndReason.Finished });
        }

        /// <summary>A routine's step started its clip (<c>EnterSegment</c>).</summary>
        private void TraceClipEntered(AnimationClip clip, MotionSegment segment)
        {
            if (Trace is not { } sink) return;
            // The step before finished if its duration was reached: the step taking over on the same advance does not replace it.
            FinishStepIfReached(sink);
            EndClip(MotionEndReason.Replaced);
            BeginClip(clip, ActiveRoutine?.Name, segment.Loops != 1, segment.Speed);
            _traceClipBlendIn = segment.BlendInTicks;
            if (ActiveRoutine is { } routine) BeginStep(routine, segment, clip);
            _traceClipElapsed = 0f;
            sink(ClipRecord(MotionTraceKind.Started));
        }

        /// <summary>
        /// After an advance: a clip that played to its end, a finished loop, a routine whose one pass is over, and a stance clip
        /// that changed or restarted.
        /// </summary>
        private void TraceAfterAdvance()
        {
            if (Trace is not { } sink) return;
            if (!_traceEndFresh) FlushRoutineEnd(sink);
            TraceAfterAdvance(sink);
            _traceEndFresh = false;
        }

        private void TraceAfterAdvance(Action<MotionTrace> sink)
        {
            if (_traceRoutine is { } routine && ReferenceEquals(routine, ActiveRoutine) && RoutinePassOver(routine))
            {
                // A routine whose last clip loops on (tlk0) or a chant: its one pass is over, the clip carries on.
                _traceRoutine = null;
                ReportRoutineEnded(sink, routine, MotionEndReason.Finished);
            }

            var clip = CurrentClip;
            if (ActiveRoutine == null)
            {
                // The stance (or a transition) by itself: a new clip, or the same one started again.
                bool restarted = clip != null && ReferenceEquals(clip, _traceClip) && ElapsedSeconds + 0.0001f < _traceClipElapsed;
                if (!ReferenceEquals(clip, _traceClip) || restarted || (_traceClipParent != null && clip != null))
                {
                    EndClip(MotionEndReason.Replaced);
                    if (clip != null)
                    {
                        BeginClip(clip, null, LoopsCurrentClip, 1f);
                        _traceClipBlendIn = _pendingStanceBlend;
                        sink(ClipRecord(MotionTraceKind.Started));
                    }
                }
            }
            _pendingStanceBlend = null;
            if (_traceClip is not { } traced || !ReferenceEquals(traced, clip)) return;
            _traceClipElapsed = ElapsedSeconds;
            if (!_traceClipLoops)
            {
                bool reached = _traceStepRoutine != null ? ReferenceEquals(_traceStepRoutine, ActiveRoutine) && StepReached()
                    : ClipPlayedThrough(traced, ElapsedSeconds);
                if (_traceClipFinished || !reached) return;
                // Played through: it holds its last pose until something replaces it, which is no longer this clip playing.
                _traceClipFinished = true;
                sink(ClipRecord(MotionTraceKind.Ended) with { Why = MotionEndReason.Finished });
                return;
            }
            int done = CompletedLoops(traced, ElapsedSeconds);
            if (done <= _traceLoopCount) return;
            _traceLoopCount = done;
            sink(ClipRecord(MotionTraceKind.Looped) with { Count = done, LoopEndTicks = done * CycleTicks(traced, _traceClipSpeed) });
        }

        private void BeginClip(AnimationClip clip, string? parent, bool loops, float speed)
        {
            _traceClip = clip;
            _traceClipParent = parent;
            _traceClipLoops = loops;
            _traceClipSpeed = speed > 0f ? speed : 1f;
            _traceClipFinished = false;
            _traceLoopCount = 0;
            _traceClipBlendIn = null;
            _traceClipLength = null;
            _traceStepRoutine = null;
            _traceStepEnd = float.NaN;
        }

        /// <summary>
        /// The traced clip is <paramref name="routine"/>'s <paramref name="segment"/>: it finishes at the step's start plus its
        /// duration (for one that plays once, the clip's own length when the DAT gives the step none). A step that loops a set
        /// number of times ends with its duration too; one that loops until replaced (loop count 0) has no end of its own.
        /// </summary>
        private void BeginStep(MotionRoutine routine, MotionSegment segment, AnimationClip clip)
        {
            bool once = segment.Loops == 1;
            if (segment.Loops == 0 || (!once && segment.DurationTicks <= 0)) return;
            if (once && segment.DurationTicks > 0) _traceClipLength = segment.DurationTicks;
            _traceStepRoutine = routine;
            // A step's own duration counts from its start, as retail's step ends were measured (or00, or20, dis0, ta00); one
            // with no duration ends with its clip, which counts from the clip origin (#983).
            _traceStepEnd = segment.DurationTicks > 0 ? segment.StartTick + segment.DurationTicks : _segmentClipOrigin + CycleTicks(clip, segment.Speed);
        }

        /// <summary>Whether the routine clock has reached the traced step's duration.</summary>
        private bool StepReached() => !float.IsNaN(_traceStepEnd) && _actionTicks >= _traceStepEnd - 0.001f;

        /// <summary>
        /// Ends the traced step <c>finished</c> when the playing routine's clock has reached its duration (called before a
        /// step, routine or stance takes over on the same advance).
        /// </summary>
        private void FinishStepIfReached(Action<MotionTrace> sink)
        {
            if (_traceClip == null || _traceClipFinished || _traceStepRoutine == null || !ReferenceEquals(_traceStepRoutine, ActiveRoutine)
                || !StepReached()) return;
            _traceClipFinished = true;
            sink(ClipRecord(MotionTraceKind.Ended) with { Why = MotionEndReason.Finished });
        }

        /// <summary>The traced clip ended for <paramref name="why"/>, unless it already finished.</summary>
        private void EndClip(MotionEndReason why)
        {
            if (Trace is not { } sink || _traceClip == null) return;
            if (!_traceClipFinished) sink(ClipRecord(MotionTraceKind.Ended) with { Why = why });
            _traceClip = null;
            _traceClipParent = null;
        }

        /// <summary>Whether a routine that holds or loops its last clip has played its one pass (it ends there; the clip goes on).</summary>
        private bool RoutinePassOver(MotionRoutine routine) =>
            (routine.HoldsLastClip || routine.IsSustained) && _actionTicks >= OnePassTicks(routine);

        private MotionTrace RoutineRecord(MotionTraceKind kind, MotionRoutine routine) =>
            new(kind, MotionTracePart.Routine, routine.Name, null, false, OnePassTicks(routine), 0, 0, default);

        private MotionTrace ClipRecord(MotionTraceKind kind) =>
            new(kind, MotionTracePart.Clip, TraceName(_traceClip!.Name), _traceClipParent, _traceClipLoops,
                _traceClipLength ?? CycleTicks(_traceClip, _traceClipSpeed), 0, 0, default, kind == MotionTraceKind.Started ? _traceClipBlendIn : null);

        private static bool ClipPlayedThrough(AnimationClip clip, float elapsedSeconds) =>
            clip.DurationSeconds > 0.0001f && elapsedSeconds >= clip.DurationSeconds - 0.0001f;

        private static int CompletedLoops(AnimationClip clip, float elapsedSeconds) =>
            clip.DurationSeconds > 0.0001f ? (int)MathF.Floor(elapsedSeconds / clip.DurationSeconds + 0.0001f) : 0;

        /// <summary>One pass of a clip in 60 Hz ticks at <paramref name="speed"/>.</summary>
        private static int CycleTicks(AnimationClip clip, float speed) =>
            (int)MathF.Round(clip.DurationSeconds * RoutineTicksPerSecond / (speed > 0f ? speed : 1f));

        /// <summary>A joined clip's stem (<c>idl</c>, <c>or2</c>) as the DAT's part 0 (<c>idl0</c>, <c>or20</c>); other names as they are.</summary>
        internal static string TraceName(string name) => name.Length == 3 ? name + "0" : name;
    }
}

// src/Gordian.Core/Animation/EntityAnimationState.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Animation
{
    /// <summary>
    /// Per-entity animation playback state: multi-channel cross-fading, stance transitions,
    /// and continuous clip advancement. Lives on WorldEntity so its lifetime matches the entity's own.
    /// On top of the continuous (stance / locomotion) channel it plays one-shot actions from S2C 0x028 (swings, chants,
    /// releases) and the weapon draw / sheathe through the model's motion routines, then blends back to the stance, plus a
    /// pose overlay for hit reactions (the flinch toward the damage pose, the guard / parry pose flash). Event gestures
    /// (<see cref="ActionMotion.EventMotion"/>) play the same way, from the event motion banks an event loaded onto the
    /// entity (<see cref="AddEventMotionBank"/>) or its model.
    /// Clean-room implementation referencing FFXI animation blending specifications in xi-model-viewer (https://github.com/vekien/xi-model-viewer)
    /// and the motion routine rules in xi-tools (docs/ability/mixer.md).
    /// </summary>
    public sealed partial class EntityAnimationState
    {
        public const float DefaultBlendDuration = 0.18f; // 180ms blend window

        /// <summary>Motion routines run on a 60 Hz tick.</summary>
        public const float RoutineTicksPerSecond = 60f;

        /// <summary>Requests that waited longer than this (the actor was off screen) are skipped; their hits are shown at once.</summary>
        public const float StaleActionSeconds = 2.0f;

        /// <summary>Reactions that waited longer than this (the target was off screen) are dropped.</summary>
        public const float StaleReactionSeconds = 1.0f;

        /// <summary>At most this many actions wait behind the playing one; older ones are skipped.</summary>
        public const int MaxQueuedActions = 3;

        /// <summary>
        /// At most this many actions or reactions wait for the actor's next <c>Advance</c>; the oldest are dropped. Only the
        /// renderer advances an actor, so one off screen or in a character not on screen never takes its queue, and without a
        /// cap it grew for the life of the session (#572). Dropped actions still show their hits: the playback queue
        /// delivers overdue hits itself. By the time the actor is drawn again the dropped entries are stale anyway.
        /// </summary>
        public const int MaxIncoming = 16;

        /// <summary>A sustained action (a chant) ends by itself after this long if nothing replaces it.</summary>
        public const float MaxSustainedSeconds = 30f;

        /// <summary>Flinch length when the model has no <c>damg</c> routine to say (the retail routines use 24 ticks).</summary>
        public const int DefaultFlinchTicks = 24;

        /// <summary>Pose flash length when the model's guard routine does not say (the retail PC routines use 16 ticks).</summary>
        public const int DefaultPoseFlashTicks = 16;

        /// <summary>
        /// How fast a character's melee swing routine plays (#307): twice its authored speed (routine ticks per 60 Hz tick),
        /// one swing after another. Measured on the maintainer's side-by-side capture of one base-speed fight in retail and
        /// GordianXI (2026-10-20, Elvaan male MNK, Godhands): the round's two contacts land 0.70-0.73 s apart, where its
        /// swings <c>ati2</c> (hit tick 36 of 90) and <c>bti0</c> (hit 32) put 86 ticks between them (1.43 s at authored
        /// speed: 1.96x); the full-haste capture of round 1 fits the same speed (two-hit rounds 1.6-2.0 s apart, hits
        /// 0.63-1.03 s apart: haste shortens the wait between rounds, not the strikes). See docs/reference/calibrations.md.
        /// </summary>
        public const float CharacterSwingSpeed = 2f;

        /// <summary>A swing never plays faster than this (routine ticks per 60 Hz tick).</summary>
        public const float MaxSwingSpeed = 4f;

        /// <summary>Rounds further apart than this are not one fight's cadence (the actor stopped attacking in between).</summary>
        public const float MaxRoundGapSeconds = 8f;

        /// <summary>
        /// The clock this state reads (<see cref="Stopwatch"/> timestamps): the wall clock unless a test sets a simulated one
        /// that advances with the frames it steps (#611), so stale-action and stale-reaction checks follow the simulated time
        /// rather than how slowly a loaded machine ran the frames. <c>EventDialogController</c> stamps the event gestures it
        /// queues with <see cref="Now"/>, so their catch-up follows the same clock (#1183).
        /// </summary>
        internal Func<long>? Clock { get; set; }

        /// <summary>The current timestamp on <see cref="Clock"/> (the wall clock by default).</summary>
        internal long Now => Clock?.Invoke() ?? Stopwatch.GetTimestamp();

        /// <summary>How close to a frame's whole step a claim counts as the whole step (rounding between clocks).</summary>
        private const float ClaimToleranceSeconds = 0.00001f;

        public AnimationCategory Current { get; private set; } = AnimationCategory.Idle;
        /// <summary>The sub-animation the last <c>Advance</c> was given: the server's state, whose changes start state routines (#710).</summary>
        public byte SubAnimation { get; private set; }
        public byte CurrentStance { get; private set; }

        public float ElapsedSeconds { get; private set; }
        public AnimationClip? CurrentClip { get; private set; }

        public AnimationClip? PreviousClip
        {
            get => _previousClip;
            private set
            {
                _previousClip = value;
                if (value == null) _underPrevious = null;
            }
        }

        private AnimationClip? _previousClip;

        /// <summary>
        /// The clip <see cref="PreviousClip"/> was still blending in from when the current clip started, with its time and how
        /// far that blend had come (frozen there): the pose blended out of is the one on screen then, not
        /// <see cref="PreviousClip"/> at full weight (#969: the turn routine's 15-tick walk step, blended in over 30 ticks,
        /// hands over to its idle step half blended in). Null when the blend out started from a settled clip; it chains when a
        /// change comes inside a blend that already had one.
        /// </summary>
        private SkeletonPoseEvaluator.UnderClip? _underPrevious;

        /// <summary>How many blends deep the faded-out pose is kept; a deeper one's last share is dropped.</summary>
        private const int MaxUnderDepth = 4;

        public float PreviousElapsedSeconds { get; private set; }
        public float BlendWeight { get; private set; } = 1.0f;

        /// <summary>
        /// Whether <see cref="PreviousClip"/> loops while it fades out: a stance clip does, a finished one-shot (an action
        /// clip, a stance transition) holds its last frame.
        /// </summary>
        public bool PreviousClipLoops { get; private set; } = true;
        public float BlendDuration { get; set; } = DefaultBlendDuration;

        public bool IsBlending => PreviousClip != null && BlendWeight < 1.0f;

        public bool IsPlayingTransition { get; private set; }
        public AnimationClip? TransitionClip { get; private set; }

        /// <summary>The motion routine of the action playing now, or null.</summary>
        public MotionRoutine? ActiveRoutine { get; private set; }

        /// <summary>Whether a one-shot action (swing, chant, release, draw) owns the body.</summary>
        public bool IsPlayingAction => ActiveRoutine != null;

        /// <summary>Routine ticks (60 Hz) since <see cref="ActiveRoutine"/> started (the sounds follow this clock, #41).</summary>
        public float ActionTicks => _actionTicks;

        /// <summary>
        /// How fast the routine clock of the playing action runs (routine ticks per 60 Hz tick): 1, or more for a melee
        /// swing fitted to its actor's attack pace (#307). Clips, hits, sounds and weapon changes all follow the clock.
        /// </summary>
        public float ActionSpeed => _actionSpeed;

        /// <summary>
        /// The time per hit the actor's last two melee rounds left (round interval / hits of the earlier round), or 0 when
        /// not known (#307).
        /// </summary>
        public float SwingBudgetSeconds => _swingBudgetSeconds;

        /// <summary>Counts every new <see cref="ActiveRoutine"/> start, so a routine restarted by name can be told apart (#41).</summary>
        public int ActionSerial { get; private set; }

        /// <summary>The request of the action playing now (its motion and hand, #41), or null.</summary>
        public ActionRequest? ActiveRequest => _actionRequest;

        /// <summary>
        /// Whether the playing action is an off-hand melee hit (S2C 0x028 <c>sub_kind</c> 1 on a swing or counter): its hit
        /// sound and spark come from the sub weapon's left-hand routines (#41, #699).
        /// </summary>
        public bool IsOffHandAttack => _actionRequest is { Motion: ActionMotion.Swing or ActionMotion.Counter, SubKind: 1 };

        /// <summary>
        /// Whether an event gesture (opcode 0x5B and its kin) is playing or waiting to start. Read by the renderer thread, which
        /// owns the queue; the incoming queue is a snapshot-safe concurrent queue. An event actor under MotStopFlag still plays
        /// its event gestures (<c>WorldEntity.IsMotionFrozen</c>, #583).
        /// </summary>
        public bool HasEventGesture
        {
            get
            {
                if (_actionRequest?.Motion == ActionMotion.EventMotion) return true;
                foreach (var queued in _queuedActions)
                {
                    if (queued.Motion == ActionMotion.EventMotion) return true;
                }
                foreach (var incoming in _incomingActions)
                {
                    if (incoming.Motion == ActionMotion.EventMotion) return true;
                }
                return false;
            }
        }

        /// <summary>The model the state last advanced with, or null.</summary>
        public EntityModel? Model => _lastModel;

        /// <summary>Counts the hit reactions applied (#41: the reaction's sounds play when it changes).</summary>
        public int ReactionSerial { get; private set; }

        /// <summary>The last hit reaction applied.</summary>
        public HitReaction LastReaction { get; private set; }

        /// <summary>Actions waiting behind the playing one.</summary>
        public int QueuedActionCount => _queuedActions.Count;

        /// <summary>
        /// Whether the renderer should loop <see cref="CurrentClip"/>: stance and locomotion clips loop, stance transitions and
        /// one-shot action clips play once and hold, a looping action step (a chant) loops, and the held end of a state routine
        /// (a worm underground, #710) holds. A routine's clip the body was left on (<c>EndAction</c> with <c>keepPose</c>) keeps
        /// its step's looping until another clip replaces it.
        /// </summary>
        public bool LoopsCurrentClip
        {
            get
            {
                if (IsPlayingTransition) return false;
                if (ActiveRoutine != null) return _segmentIndex >= 0 && ActiveRoutine.Segments[_segmentIndex].Loops != 1;
                if (_statePhase == StateRoutinePhase.Resting) return _restLoops;
                if (_keptClip != null && ReferenceEquals(_keptClip, CurrentClip)) return _keptClipLoops;
                return Current != AnimationCategory.Death;
            }
        }

        /// <summary>
        /// The routine clip <c>EndAction</c> left the body on (<c>keepPose</c>) and whether its step looped, so the next action
        /// blends from it as it was playing (#968: a looping talk clip read as playing once jumped to its last frame). Cleared
        /// when another clip takes over.
        /// </summary>
        private AnimationClip? _keptClip;
        private bool _keptClipLoops;

        /// <summary>
        /// The idle step a turn routine left playing when 0x70 cancelled it (#969): an unnamed event-motion stop (the event's
        /// end, 0x5E / 0x6B) returns it to the stance, as it would the routine. Cleared when another clip takes over.
        /// </summary>
        private AnimationClip? _carriedTurnIdle;

        /// <summary>
        /// Weapon placement the current action asks for: true in the hands, false where the clip puts it, null to follow
        /// the engaged state. The draw and sheathe clips carry the weapons themselves (every battle pack's <c>in 0</c> /
        /// <c>out0</c> keys the weapon joints, moving the grip between its rest mount and the hand), so no grip is
        /// re-parented while they play (#136).
        /// </summary>
        public bool? WeaponGripOverride => ActiveRoutine == null || _weaponMotion == WeaponMotion.None ? null : false;

        /// <summary>
        /// Bit mask of the weapon slots not drawn this frame (bit n = the <c>wepN</c> meshes, <see cref="AnimatedMeshGroup.WeaponSlot"/>):
        /// the playing routine's show / hide changes so far (a ranged attack shows the ranged weapon and hides the melee ones,
        /// a cast hides the melee ones), else the model's default (a PC's ranged weapon hidden).
        /// </summary>
        public int HiddenWeaponSlots => ActiveRoutine != null ? _actionHiddenWeapons : _lastModel?.DefaultHiddenWeaponSlots ?? 0;

        /// <summary>
        /// The first reaction pose blended over the clips this frame (hit flinch or guard / parry flash), or null; a PC guard,
        /// block or parry plays two at once (<see cref="OverlayLayers"/>).
        /// </summary>
        public SkeletonPoseEvaluator.PoseOverlay? Overlay => OverlayLayers is { Length: > 0 } layers ? layers[0] : null;

        /// <summary>
        /// The reaction poses blended over the clips this frame, in order, each with its own joint mask, weight and mode:
        /// one for a hit flinch or a monster's guard; for a PC guard, block or parry the whole-body pose and the upper-body
        /// pose over it (#546 round 6). Filled into a buffer the state keeps (no allocation per frame).
        /// </summary>
        public ReadOnlySpan<SkeletonPoseEvaluator.PoseOverlay> OverlayLayers
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _layerCount; i++)
                {
                    ref var layer = ref _layers[i];
                    float w = layer.Weight;
                    if (w > 0.001f) _layerBuffer[count++] = new SkeletonPoseEvaluator.PoseOverlay(layer.Clip!, w, layer.Mask, layer.Reference, layer.Translations);
                }
                return new ReadOnlySpan<SkeletonPoseEvaluator.PoseOverlay>(_layerBuffer, 0, count);
            }
        }

        /// <summary>One reaction pose: its clip, the neutral twin it is measured from (null: absolute), the joints it moves, its peak and life.</summary>
        private struct ReactionLayer
        {
            public AnimationClip? Clip;
            public AnimationClip? Reference;
            public bool[]? Mask;
            public float Peak;
            public float Elapsed;
            public float Duration;
            public bool Held;
            public bool Translations;

            public readonly float Weight => Clip == null || Duration <= 0f ? 0f
                : Peak * (Held ? HeldEnvelope(Elapsed, Duration) : OverlayEnvelope(Elapsed / Duration));
        }

        private const int MaxReactionLayers = 2;

        /// <summary>The last cast chant routine the actor played (<c>cabk</c>, <c>cawh</c>...), which names its release.</summary>
        public string LastChantRoutine { get; private set; } = string.Empty;

        /// <summary>Picks among equal candidates (the swing variants); replaceable for tests.</summary>
        public Func<int, int> RandomIndex { get; set; } = Random.Shared.Next;

        private enum WeaponMotion : byte { None, Draw, Sheathe }

        private readonly ConcurrentQueue<ActionRequest> _incomingActions = new();
        private readonly ConcurrentQueue<HitReaction> _incomingReactions = new();
        private readonly List<ActionRequest> _queuedActions = new();

        private EntityModel? _lastModel;
        private float _activeBlendDuration = DefaultBlendDuration;

        private ActionRequest? _actionRequest;
        private float _actionTicks;
        private float _actionSpeed = 1f;
        private long _roundTimestamp;
        private int _roundHits;
        private float _swingBudgetSeconds;
        private int _segmentIndex = -1;

        /// <summary>
        /// The routine tick the playing step's clip clock counts from (#983). For a script's event gesture, a step that starts
        /// after tick 0 counts from the retail frame before the one that reaches its start: retail runs the routine on 2-tick frames
        /// from its start frame (tick 0 there, #966), and the frame that reaches a step's start plays wholly on the new clip,
        /// which so starts up to 2 ticks before the step's start (event 3504: <c>or10</c>, step start 72, completes its
        /// 112-tick loops at <c>oro0</c> ticks 182 and 294, not 184 and 296; Valdemar's <c>ta20</c>, step start 53, 253.3
        /// ticks, at step start + 252). Measured on event gestures only, so other routines count from the step's start.
        /// </summary>
        private float _segmentClipOrigin;

        /// <summary>The rate the current step's clip plays at: the step's own, or a raise's get-up fitted to its step (<see cref="GetUpSpeed"/>).</summary>
        private float _segmentSpeed = 1f;

        /// <summary>One frame of the retail client's game clock (30 updates a second), in 60 Hz ticks.</summary>
        private const float RetailFrameTicks = 2f;

        private bool _actionAllowsLocomotion;
        private int _actionHitTick = -1;
        private WeaponMotion _weaponMotion;
        private int _actionHiddenWeapons;
        private int _weaponChangeIndex;

        /// <summary>The event motion banks loaded onto the entity, most recent last (replaced as a whole: other threads add them).</summary>
        private volatile EventMotionBank[] _eventBanks = Array.Empty<EventMotionBank>();

        /// <summary>The bank the playing action's routine comes from (its clips are looked up there first), or null.</summary>
        private EventMotionBank? _actionBank;

        /// <summary>Whether the playing action is an action presentation's <c>main</c> (#132): it gives the body back at its last clip.</summary>
        private bool _isPresentation;

        /// <summary>
        /// Whether the playing action is an event gesture whose last clip loops until replaced (<see cref="MotionRoutine.HoldsLastClip"/>):
        /// it does not end with its routine but keeps the pose until the next motion, a stop or reset, a move or the event's end (#193).
        /// </summary>
        private bool _holdsLastClip;

        /// <summary>Whether the playing action is the model's work schedule (<see cref="WorkScheduleRoutine"/>), which loops.</summary>
        private bool _isWorkSchedule;

        /// <summary>Where the body is with a state routine (#710).</summary>
        private enum StateRoutinePhase : byte
        {
            /// <summary>No state routine plays or holds.</summary>
            None,

            /// <summary>
            /// A state routine plays. It keeps the body while the entity moves: a worm shown again where it stopped under the
            /// ground reads as walking while its drawn position catches up, and came up in 0.3 s through the walk instead of
            /// its <c>init</c> (round 1).
            /// </summary>
            Playing,

            /// <summary>
            /// A state routine for a state with no stance of its own plays (<c>ini1</c> of a worm): it ends on its last pose
            /// instead of returning to the stance.
            /// </summary>
            PlayingToHold,

            /// <summary>The body rests on the held end of a state routine (a worm under the ground), until something else plays.</summary>
            Resting,
        }

        private StateRoutinePhase _statePhase;

        /// <summary>
        /// Whether the clip the body rests on loops: the routine loops its last clip (282's <c>ini3</c> into <c>3tl</c>), where
        /// the worm's sink plays once and holds (#710 round 4: a looping rest froze on one frame).
        /// </summary>
        private bool _restLoops;

        /// <summary>
        /// Whether the entity already came back up (<c>init</c>) when it was shown again, so its return to state 0 plays
        /// nothing more (#710: a worm is shown again on 1 and gets 0 about 2.1 s later).
        /// </summary>
        private bool _resurfaced;

        /// <summary>When the entity was last shown again after being hidden (<see cref="NoteShownAgain"/>, on <see cref="Clock"/>), or 0.</summary>
        private long _shownAgainAt;

        /// <summary>
        /// When the server first changed the sub-animation since the last <c>Advance</c> (<see cref="NoteStateChanged"/>, on
        /// <see cref="Clock"/>), or 0.
        /// </summary>
        private long _stateChangedAt;

        /// <summary>
        /// The routine an idle fixed-model NPC loops while the server sends it <see cref="WorkScheduleSubAnimation"/> (#455): the
        /// guild crafters at work (Orechiniel, model 202, and Tek Lengyon, 217, in Southern San d'Oria's Leathercraft guild).
        /// 60 retail models carry it (scan of model ids 1-3192, 2026-11-02); it chains the work loop <c>l000</c> one, three
        /// and five times (<c>m000</c>-<c>m002</c>) and the other work motions (<c>m100</c>...), which play here in that order
        /// (<see cref="MotionRoutineDecoder.WaitTicks"/>). LandSandBoat sends sub-animation 3 for 86 fixed-model NPCs, 85 of
        /// them on a model with the routine; 38 NPCs on such models with another value stand idle. *Inference* from the data:
        /// no reference names the routine or the value.
        /// </summary>
        public const string WorkScheduleRoutine = "@scd";

        /// <summary>
        /// The 0x00E sub-animation that has an NPC play its <see cref="WorkScheduleRoutine"/>, read from the low two bits of
        /// MonStat: XiPackets says the client treats it as 2 or 3 bits depending on the entity, and LandSandBoat's spawn packet
        /// sets bit 2 under any non-zero value (entity_update.cpp, packet 0x2A), so a working NPC arrives as 7, and as 3 only
        /// in a later update, which a standing NPC never gets (#455 round 1).
        /// </summary>
        public const byte WorkScheduleSubAnimation = 3;

        private readonly ReactionLayer[] _layers = new ReactionLayer[MaxReactionLayers];
        private readonly SkeletonPoseEvaluator.PoseOverlay[] _layerBuffer = new SkeletonPoseEvaluator.PoseOverlay[MaxReactionLayers];
        private int _layerCount;

        private readonly object _controlLockSync = new();
        private readonly List<(long Start, long Until, ActionFreezeSource Source)> _controlLocks = new();

        /// <summary>
        /// The sources of the control locks (routine op 0x2E, <see cref="MotionRoutine.ControlLocks"/>) holding the entity at
        /// <paramref name="now"/> (a <see cref="Stopwatch"/> timestamp), or <see cref="ActionFreezeSource.None"/> (#511). Each
        /// routine's locks run on their own timers from the moment the routine starts, so overlapping locks hold until the last
        /// of them ends, and a lock outlives a routine another action replaces. Thread-safe: the locomotion controller reads it.
        /// </summary>
        public ActionFreezeSource ControlLocksAt(long now)
        {
            var sources = ActionFreezeSource.None;
            lock (_controlLockSync)
            {
                foreach (var (start, until, source) in _controlLocks)
                {
                    if (start <= now && now < until) sources |= source;
                }
            }
            return sources;
        }

        /// <summary>Ends every control lock at once (a zone change, a death).</summary>
        public void ClearControlLocks()
        {
            lock (_controlLockSync) _controlLocks.Clear();
        }

        private void AddControlLocks(MotionRoutine routine, ActionRequest? request, ActionFreezeSource source, long now)
        {
            int heldTicks = request?.ControlLockTicks ?? 0;
            if (routine.ControlLocks.Count == 0 && heldTicks <= 0) return;
            double stopwatchPerTick = Stopwatch.Frequency / RoutineTicksPerSecond / Math.Max(_actionSpeed, 0.01f);
            lock (_controlLockSync)
            {
                _controlLocks.RemoveAll(l => l.Until <= now);
                foreach (var controlLock in routine.ControlLocks)
                {
                    if (controlLock.Ticks <= 0) continue;
                    _controlLocks.Add((now + (long)(controlLock.StartTick * stopwatchPerTick), now + (long)(controlLock.EndTick * stopwatchPerTick), source));
                }
                if (heldTicks > 0) _controlLocks.Add((now, now + (long)(heldTicks * stopwatchPerTick), ActionFreezeSource.Held));
            }
        }

        /// <summary>Queues an action for the actor (thread-safe; it plays from the next <c>Advance</c> with a model).</summary>
        public void EnqueueAction(ActionRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            _incomingActions.Enqueue(request);
            while (_incomingActions.Count > MaxIncoming && _incomingActions.TryDequeue(out _)) { }
        }

        /// <summary>
        /// Notes that the entity is shown again after being hidden (its HideFlag cleared; called from any thread). An entity
        /// resting on the held end of a state routine (a worm that burrowed) comes back up with its <c>init</c> on the next
        /// <c>Advance</c>, as retail does when a worm is shown again (#710). A note older than <see cref="StaleActionSeconds"/>
        /// by then (the entity was off screen) is dropped.
        /// </summary>
        public void NoteShownAgain() => Interlocked.Exchange(ref _shownAgainAt, Now);

        /// <summary>Whether the entity was shown again since the last call, recently enough to come up now.</summary>
        private bool TakeShownAgain(long now)
        {
            long at = Interlocked.Exchange(ref _shownAgainAt, 0);
            return at != 0 && Seconds(at, now) <= StaleActionSeconds;
        }

        /// <summary>
        /// Notes that the server changed the sub-animation (called from any thread; the first change since the last
        /// <c>Advance</c> counts). The renderer advances only the entities it draws, so a change the next <c>Advance</c> sees
        /// more than <see cref="StaleActionSeconds"/> later happened off screen: it is followed without its state routine, as
        /// on first sight. A casket opened behind the camera is open when the player turns to it, without playing its
        /// opening, chime and glow then, and a worm that burrowed out of view is under (#710 round 6).
        /// </summary>
        public void NoteStateChanged() => Interlocked.CompareExchange(ref _stateChangedAt, Now, 0);

        /// <summary>Whether a change of state noted since the last call is too old to play its routine now.</summary>
        private bool TakeStaleStateChange(long now)
        {
            long at = Interlocked.Exchange(ref _stateChangedAt, 0);
            return at != 0 && Seconds(at, now) > StaleActionSeconds;
        }

        /// <summary>Actions waiting for the next <c>Advance</c> (at most <see cref="MaxIncoming"/>).</summary>
        internal int IncomingActionCount => _incomingActions.Count;

        /// <summary>Reactions waiting for the next <c>Advance</c> (at most <see cref="MaxIncoming"/>).</summary>
        internal int IncomingReactionCount => _incomingReactions.Count;

        /// <summary>Whether an action is queued and not yet taken by <c>Advance</c>.</summary>
        internal bool HasQueuedActions => !_incomingActions.IsEmpty;

        /// <summary>The routine of the oldest action waiting to be taken up, or null (tests).</summary>
        internal string? PeekQueuedRoutine() => _incomingActions.TryPeek(out var request) ? request.Routine : null;

        /// <summary>The oldest action waiting to be taken up, or null (tests).</summary>
        internal ActionRequest? PeekQueuedRequest() => _incomingActions.TryPeek(out var request) ? request : null;

        /// <summary>
        /// Loads an event motion bank onto the entity (opcode 0x5B; thread-safe): its routines play for event gestures
        /// before the model's own, those of the bank loaded last first. A bank loaded again becomes the last: 0x5B names the bank
        /// its routine is in, and two banks can have one of that name (Upper Jeuno event 10221 gives Tenzen <c>odo0</c> from
        /// file 32531 after loading 49797, which has another, #456). Returns whether the bank was new to the entity.
        /// </summary>
        public bool AddEventMotionBank(EventMotionBank bank)
        {
            ArgumentNullException.ThrowIfNull(bank);
            var banks = _eventBanks;
            int index = Array.IndexOf(banks, bank);
            if (index >= 0 && index == banks.Length - 1) return false;
            var next = new EventMotionBank[index < 0 ? banks.Length + 1 : banks.Length];
            int count = 0;
            foreach (var loaded in banks)
            {
                if (!ReferenceEquals(loaded, bank)) next[count++] = loaded;
            }
            next[count] = bank;
            _eventBanks = next;
            return index < 0;
        }

        /// <summary>Drops the event motion banks (the event ended; thread-safe).</summary>
        public void ClearEventMotionBanks() => _eventBanks = Array.Empty<EventMotionBank>();

        /// <summary>The event motion banks loaded onto the entity.</summary>
        public IReadOnlyList<EventMotionBank> EventMotionBanks => _eventBanks;

        /// <summary>
        /// How many 60 Hz frames the routine <paramref name="name"/> plays on this entity (one pass of a looping one), from
        /// its event motion banks, else its model once it has been drawn; 0 when it is not known.
        /// </summary>
        public int GetRoutineFrames(string name)
        {
            var banks = _eventBanks;
            for (int i = banks.Length - 1; i >= 0; i--)
            {
                if (banks[i].Routines.TryGetValue(name, out var routine)) return OnePassTicks(routine);
            }
            var model = _lastModel;
            return model != null && model.MotionRoutines.TryGetValue(name, out var own) ? OnePassTicks(own) : 0;
        }

        /// <summary>A routine's length in ticks, counting a looping (sustained) last clip once.</summary>
        public static int OnePassTicks(MotionRoutine routine)
        {
            if (routine.Segments.Count == 0) return routine.TotalTicks;
            var last = routine.Segments[^1];
            int onePass = last.StartTick + Math.Max(last.DurationTicks, 1);
            return routine.IsSustained ? onePass : Math.Max(routine.TotalTicks, onePass);
        }

        /// <summary>
        /// Takes the hit reactions that arrived while the entity's motion is stopped (the server's MotStopFlag: the renderer
        /// does not advance it, so its pose stays frozen): each still counts as the last reaction, so its sounds play
        /// (#328, round 4 test D29: the Macro Test dummies are frozen, and every hit on them played only the swing's whoosh).
        /// No flinch or counter starts; the pose is frozen.
        /// </summary>
        public void TakeReactionsWhileStopped()
        {
            long now = Now;
            while (_incomingReactions.TryDequeue(out var reaction))
            {
                if (Seconds(reaction.Timestamp, now) > StaleReactionSeconds) continue;
                LastReaction = reaction;
                ReactionSerial++;
            }
        }

        /// <summary>Queues a hit reaction for the target (thread-safe).</summary>
        public void EnqueueReaction(HitReaction reaction)
        {
            _incomingReactions.Enqueue(reaction);
            while (_incomingReactions.Count > MaxIncoming && _incomingReactions.TryDequeue(out _)) { }
        }

        private long _lastFrameClaim;

        /// <summary>
        /// The longest a claim gives when the entity was last claimed long ago (it was not drawn or stepped): as one effect
        /// frame may be (<c>ZoneTerrainRenderer.UpdateActionEffects</c> clamps its delta to the same), unless the frame
        /// itself was longer.
        /// </summary>
        public const float MaxFrameClaimSeconds = 0.25f;

        /// <summary>
        /// The scene time this entity has not been advanced by yet (#307, round 2 test D11; the game clock since #964,
        /// <see cref="Gordian.Core.World.SceneClock"/>): every viewport that draws the entity advances it, so two viewports on
        /// one world (the main window and a pop-out viewport) played every motion twice as fast. It returns the scene time
        /// since the last claim, so the second viewport drawing the same frame gets about 0, at most <paramref name="dt"/> or
        /// <see cref="MaxFrameClaimSeconds"/>, whichever is longer. A claim capped at <paramref name="dt"/>, taken at another
        /// point of the frame, loses the excess of every long frame, and the routine clock falls behind the effects, which
        /// advance on the frame's own delta (#885, #786). While the clock steps once per presented frame (capture mode,
        /// <see cref="Gordian.Core.World.SceneClock.StepsPerFrame"/>) it returns the whole game time since the last claim
        /// instead, whatever <paramref name="dt"/> the viewport drew with (<c>docs/events/capture-mode.md</c>). Renderers call
        /// it before <see cref="Advance(float, AnimationCategory, byte, EntityModel?)"/>; tests drive <c>Advance</c> directly.
        /// </summary>
        public float ClaimFrameTime(float dt)
        {
            // The scene clock, not Now: the game clock (#964), so every body moves by the game's time, and in capture mode each
            // frame gives it exactly the game's step. Only the claim reads it; the stale-action and catch-up checks compare
            // against wall-clock request times.
            long now = Clock?.Invoke() ?? Gordian.Core.World.SceneClock.Timestamp;
            long last = Interlocked.Exchange(ref _lastFrameClaim, now);
            if (last == 0 || dt <= 0f) return Math.Max(dt, 0f);
            float since = Seconds(last, now);
            if (Math.Abs(since - dt) <= ClaimToleranceSeconds) return dt;
            // In capture mode the claim is the whole unclaimed step, whichever viewport draws the body first.
            if (Clock == null && Gordian.Core.World.SceneClock.StepsPerFrame) return Math.Max(since, 0f);
            return Math.Clamp(since, 0f, Math.Max(dt, MaxFrameClaimSeconds));
        }

        /// <summary>
        /// Advances playback time by dt using generalized stance resolution and dual-channel blending.
        /// Priority: Death > Locomotion (Walk/Run) > Stance Transitions > Actions > Combat/Idle.
        /// </summary>
        public void Advance(float dt, AnimationCategory newCategory, byte subAnimation, EntityModel? model)
        {
            AdvanceCore(dt, newCategory, subAnimation, model);
            _standingUp = IsPlayingTransition && _transitionIsStandUp;
            if (Trace != null) TraceAfterAdvance();
            _queuedEventMotion = QueuedEventMotion();
        }

        /// <summary>
        /// Whether the entity is standing up out of /heal or /sit (#343): from the moment its category leaves the seated
        /// posture until the stand-up clip ends. The player stays rooted meanwhile (<c>SeatedMovementHold</c>),
        /// read from the input thread.
        /// </summary>
        public bool IsStandingUp => _standingUp;

        private volatile bool _standingUp;
        private bool _transitionIsStandUp;

        private void AdvanceCore(float dt, AnimationCategory newCategory, byte subAnimation, EntityModel? model)
        {
            if (model == null)
            {
                _lastModel = null;
                DropPendingWork();
                AdvanceLegacy(dt, newCategory, subAnimation);
                return;
            }

            long now = Now;
            AcceptIncoming(now);

            // A state-driven prop (casket, door, furnace) has one resting clip per state and no combat or locomotion clips: under
            // any other category the stance lists fall back to idl, which drew an opened casket closed again (#582 round 1).
            // It rests by its state whatever the classifier makes of it (a claim, a status, a move by 0x05B).
            if (newCategory != AnimationCategory.Death && NpcStanceResolver.IsStateDriven(model)) newCategory = AnimationCategory.Idle;

            byte targetStance = NpcStanceResolver.ResolveEffectiveStance(model, subAnimation);
            bool modelChanged = !ReferenceEquals(model, _lastModel);
            bool categoryChanged = newCategory != Current;
            bool stanceChanged = targetStance != CurrentStance;

            // 1. Check if an interrupt should cancel an in-flight stance transition immediately
            // Locomotion (Walk/Run/Strafe) and Death always interrupt a transition clip
            bool isLocomotion = IsLocomotion(newCategory);
            bool isLocomotionOrDeath = isLocomotion || newCategory == AnimationCategory.Death;
            if (IsPlayingTransition && isLocomotionOrDeath)
            {
                IsPlayingTransition = false;
                TransitionClip = null;
            }

            // A change of state plays its state routine (#710), which replaces the playing action.
            byte previousSub = SubAnimation;
            SubAnimation = subAnimation;
            bool shownAgain = TakeShownAgain(now);
            bool staleChange = TakeStaleStateChange(now);
            if (!modelChanged && newCategory != AnimationCategory.Death)
            {
                FollowStateChange(model, newCategory, previousSub, subAnimation, targetStance, stanceChanged, shownAgain, staleChange, now);
            }

            AdvanceReactions(dt, model, now);

            // An action keeps the body until it ends. Death (but for a raise being accepted, #812) and a new model end it at
            // once; moving ends a standing swing, chant or gesture, and stopping ends a moving swing once its hit has landed
            // (so it does not slide in place).
            // Weapon draws and sheathes, presentations and finish routines keep the body while the entity moves: it slides
            // across the ground in the action's motion, as retail shows an action used while moving (#511 round 1).
            if (ActiveRoutine != null)
            {
                bool movingSwingStopped = !isLocomotion && _actionAllowsLocomotion && (_actionHitTick < 0 || _actionTicks >= _actionHitTick);
                bool scheduleLeft = _isWorkSchedule && !PlaysWorkSchedule(newCategory, subAnimation);
                bool movedOff = isLocomotion && !_actionAllowsLocomotion && !SlidesWhileMoving;
                // A raise being accepted plays on the dead body, until the character has come alive: a second KO then ends it.
                // A released avatar's departure plays on its body under status 3 the same way (#889).
                bool diedUnder = newCategory == AnimationCategory.Death
                    && !(_actionRequest?.PlaysWhileDead == true && Current == AnimationCategory.Death);
                if (modelChanged || diedUnder || movedOff || movingSwingStopped || scheduleLeft)
                {
                    if (modelChanged) _lastModel = model;
                    EndAction(model, blend: !modelChanged, keepPose: false, MotionEndReason.Stopped);
                }
                else
                {
                    // The stance the action returns to follows the entity meanwhile.
                    Current = newCategory;
                    CurrentStance = targetStance;
                    AdvanceUnderlay(dt, model);
                    AdvanceAction(dt, model);
                    return;
                }
            }

            // 2. Handle model, state or stance shifts
            bool combatFlipped = !modelChanged && categoryChanged && IsCombat(Current) != IsCombat(newCategory);
            if (modelChanged)
            {
                _lastModel = model;
                Current = newCategory;
                CurrentStance = targetStance;
                AnimationClip? targetClip = NpcStanceResolver.ResolveTargetClip(model, newCategory, targetStance);
                CurrentClip = targetClip;
                PreviousClip = null;
                BlendWeight = 1.0f;
                ElapsedSeconds = 0f;
                IsPlayingTransition = false;
                TransitionClip = null;
                _statePhase = StateRoutinePhase.None;
                _resurfaced = false;
                // First sight: the entity rests in the state it was sent, without its routine. This is the only place the spawn
                // bit (NpcStanceResolver.StateWithoutTransitionBit) holds: a casket that comes into range open on 5 rests open,
                // a worm on 5 rests under (#707, #710).
                if (newCategory != AnimationCategory.Death && RestingStateRoutine(model, subAnimation) is { } under)
                {
                    // First seen in a state with no stance of its own: shown again just now, it comes up; else it is under.
                    if (shownAgain && TryComeUp(model, now))
                    {
                        AdvanceAction(dt, model);
                        return;
                    }
                    RestOnStateRoutineEnd(model, under);
                }
            }
            else if (stanceChanged && !categoryChanged && _statePhase == StateRoutinePhase.Resting && RestingStateRoutine(model, subAnimation) != null)
            {
                // Still under the ground: the spawn bit alone changes the stance the Uragnite rule reads off the worms' guard
                // pose gud0 (5 is stance 1, 1 is 0), which played the sink or rise clip as a transition and stood the worm up
                // (#710 round 4).
                CurrentStance = targetStance;
            }
            else if (categoryChanged || stanceChanged)
            {
                byte fromStance = CurrentStance;
                AnimationCategory fromCategory = Current;
                bool standingUp = RestPosture.IsSeated(fromCategory) && !RestPosture.IsSeated(newCategory) && !isLocomotionOrDeath;
                // Said before the category changes, so a reader on another thread never sees neither seated nor standing up.
                if (standingUp) _standingUp = true;
                Current = newCategory;
                CurrentStance = targetStance;

                // Check for dedicated stance transition clip if not interrupted by locomotion/death
                AnimationClip? transClip = null;
                if (stanceChanged && !isLocomotionOrDeath && !NpcStanceResolver.IsStateDriven(model))
                {
                    transClip = NpcStanceResolver.ResolveTransitionClip(model, fromStance, targetStance);
                }

                // Sitting down into /heal or /sit, or standing up out of it (#343), plays once, then the new stance.
                bool restTransition = false;
                if (transClip == null && categoryChanged && !isLocomotionOrDeath)
                {
                    transClip = RestPosture.ResolveTransition(model, fromCategory, newCategory);
                    restTransition = transClip != null;
                }

                if (transClip != null)
                {
                    // Start one-shot transition clip
                    StartTransition(transClip);
                    _transitionIsStandUp = standingUp && restTransition;
                }
                else if (combatFlipped && newCategory != AnimationCategory.Death && TryStartWeaponMotion(model, IsCombat(newCategory), now))
                {
                    // The weapon draw / sheathe plays (sliding, if the entity moves), then blends into the new stance.
                    AdvanceAction(dt, model);
                    return;
                }
                else
                {
                    // Continuous clip switch
                    AnimationClip? targetClip = NpcStanceResolver.ResolveTargetClip(model, newCategory, targetStance);
                    SwitchToClip(targetClip, BlendDuration, previousLoops: true);
                }
            }
            else if (CurrentClip == null)
            {
                // First evaluation initialization
                AnimationClip? targetClip = NpcStanceResolver.ResolveTargetClip(model, Current, CurrentStance);
                if (targetClip != null)
                {
                    CurrentClip = targetClip;
                    ElapsedSeconds = 0f;
                    PreviousClip = null;
                    BlendWeight = 1.0f;
                }
            }

            // 3. Start the next action once the body is free (not changing stance; while dead, only a raise being accepted).
            if (!IsPlayingTransition && TryStartNextAction(model, isLocomotion, now, dead: newCategory == AnimationCategory.Death))
            {
                // A script's event gesture shows its tick 0 on the frame it starts and plays from the next one (#966: retail's
                // frame +k matches GordianXI's +k-1 when it advanced here). The clip it blends from plays on through that
                // frame, as retail's does (event 3504: or10 under oro1's first frame moves as on the frame before). One that
                // caught up has already been advanced.
                if (_actionRequest is { IsScriptGesture: true } && _actionTicks == 0f)
                {
                    AdvanceAction(0f, model);
                    if (IsBlending) PreviousElapsedSeconds += dt;
                }
                else AdvanceAction(dt, model);
                return;
            }

            // 3b. An idle NPC at work loops its work schedule (#455).
            if (!IsPlayingTransition && PlaysWorkSchedule(newCategory, subAnimation) && TryStartWorkSchedule(model, now))
            {
                AdvanceAction(dt, model);
                return;
            }

            // 4. Advance active playback
            ElapsedSeconds += dt;
            AdvanceBlend(dt);

            // Advance transition clip completion
            if (IsPlayingTransition && TransitionClip != null)
            {
                float transDuration = TransitionClip.DurationSeconds;
                if (transDuration > 0.001f && ElapsedSeconds >= transDuration)
                {
                    // Transition completed: smoothly cross-fade to target continuous stance clip
                    IsPlayingTransition = false;
                    TransitionClip = null;
                    AnimationClip? targetClip = NpcStanceResolver.ResolveTargetClip(model, Current, CurrentStance);
                    SwitchToClip(targetClip, BlendDuration, previousLoops: false);
                }
            }
        }

        /// <summary>
        /// Legacy advance overload for headless execution or model-less tests.
        /// </summary>
        public void Advance(float dt, AnimationCategory newCategory, byte subAnimation = 0)
        {
            Advance(dt, newCategory, subAnimation, null);
        }

        private void AdvanceLegacy(float dt, AnimationCategory newCategory, byte subAnimation)
        {
            if (newCategory != Current || subAnimation != SubAnimation)
            {
                Current = newCategory;
                SubAnimation = subAnimation;
                CurrentStance = subAnimation;
                ElapsedSeconds = 0f;
                PreviousClip = null;
                BlendWeight = 1.0f;
                IsPlayingTransition = false;
                TransitionClip = null;
                return;
            }

            ElapsedSeconds += dt;
        }

        #region Actions

        private static bool IsLocomotion(AnimationCategory category) => category is AnimationCategory.Walk or AnimationCategory.Run
            or AnimationCategory.CombatWalk or AnimationCategory.CombatRun
            or AnimationCategory.MoveBackward or AnimationCategory.MoveLeft or AnimationCategory.MoveRight
            or AnimationCategory.CombatMoveBackward or AnimationCategory.CombatMoveLeft or AnimationCategory.CombatMoveRight;

        private static bool IsCombat(AnimationCategory category) => category is AnimationCategory.Combat
            or AnimationCategory.CombatWalk or AnimationCategory.CombatRun
            or AnimationCategory.CombatMoveBackward or AnimationCategory.CombatMoveLeft or AnimationCategory.CombatMoveRight;

        private static float Seconds(long fromTimestamp, long toTimestamp) => (float)(toTimestamp - fromTimestamp) / Stopwatch.Frequency;

        private void DropPendingWork()
        {
            // Without a model nothing can play; the queue's fallback shows the hits.
            while (_incomingActions.TryDequeue(out _)) { }
            while (_incomingReactions.TryDequeue(out _)) { }
            _queuedActions.Clear();
            ActiveRoutine = null;
            _actionRequest = null;
            _actionBank = null;
            _isPresentation = false;
            _holdsLastClip = false;
            _isWorkSchedule = false;
            _statePhase = StateRoutinePhase.None;
            _weaponMotion = WeaponMotion.None;
            _actionSpeed = 1f;
            ClearLayers();
        }

        /// <summary>
        /// Drops the queued event gestures named <paramref name="routine"/> (null: every one). A loop, not a lambda: a lambda
        /// capturing the dequeued request made <see cref="AcceptIncoming"/> allocate a closure every frame (#724).
        /// </summary>
        private void RemoveQueuedEventMotions(string? routine)
        {
            for (int i = _queuedActions.Count - 1; i >= 0; i--)
            {
                var queued = _queuedActions[i];
                if (queued.Motion == ActionMotion.EventMotion && (routine == null || queued.Routine == routine)) _queuedActions.RemoveAt(i);
            }
        }

        private void AcceptIncoming(long now)
        {
            while (_incomingActions.TryDequeue(out var request))
            {
                request.MarkAccepted(now);
                if (request.Motion == ActionMotion.Interrupt)
                {
                    // An interrupted chant or item use stops; queued work stays.
                    if (ActiveRoutine is { IsSustained: true } && _lastModel != null) EndAction(_lastModel, blend: true, keepPose: false, MotionEndReason.Stopped);
                    request.DeliverHits();
                    continue;
                }

                if (request.Motion == ActionMotion.EventMotionStop)
                {
                    // An empty name stops any event gesture (0x5E / 0x6B, the return to idle).
                    bool any = request.Routine.Length == 0;
                    if (any && ActiveRoutine == null && _carriedTurnIdle != null && ReferenceEquals(_carriedTurnIdle, CurrentClip)
                        && _lastModel != null)
                    {
                        // The idle a turn routine left playing (TurnCancel) goes back to the stance too: the event's end, 0x5E.
                        SwitchToClip(NpcStanceResolver.ResolveTargetClip(_lastModel, Current, CurrentStance), BlendDuration,
                            previousLoops: true, restart: true);
                    }
                    if (_lastModel != null && (any ? _actionRequest?.Motion == ActionMotion.EventMotion : ActiveRoutine?.Name == request.Routine))
                    {
                        // A named stop of an event turn routine is 0x70's TurnCancel (#969): its idle step carries on.
                        EndAction(_lastModel, blend: true, keepPose: false, MotionEndReason.Stopped,
                            turnCancel: !any && request.Routine is "@tl0" or "@tr0");
                    }
                    RemoveQueuedEventMotions(any ? null : request.Routine);
                    continue;
                }

                if (request.Motion == ActionMotion.EventMotion)
                {
                    // An event gesture kills the last action (XiEvents OpCodes/0x005B, KillLastAction) and starts at once. One
                    // that follows another blends in from the pose the body is in, not through the idle stance (#614): Lower
                    // Delkfutt's Tower's event 38 holds Wolfgang's knockback (bk00 ends in a held loop) until bk01 gets him up,
                    // and event 39 chains sha0 / sir0 / sir1 / sha1; each handover flashed the standing idle for a moment.
                    if (ActiveRoutine != null && _lastModel != null)
                    {
                        bool next = _actionRequest?.Motion == ActionMotion.EventMotion && ResolveEventMotion(_lastModel, request.Routine, out _) != null;
                        EndAction(_lastModel, blend: true, keepPose: next);
                    }
                    _queuedActions.RemoveAll(q => q.Motion == ActionMotion.EventMotion);
                    _queuedActions.Insert(0, request);
                    continue;
                }

                if (IsBasicAttackSwing(request))
                {
                    CountRoundHit(request.ReceivedTimestamp);
                    if (HasActionOtherThanSwings())
                    {
                        // A melee round that comes while another action plays or waits draws no swing: its result shows at once (#877).
                        GordianLog.Debug(LogCategories.Anim, $"Swing on {request.ActorId:X8} not drawn: {_actionRequest?.Category.ToString() ?? "an action"} holds the body; its hit shows now (#877).");
                        request.DeliverHits(now);
                        continue;
                    }
                }
                else if (TakesOverFromSwings(request))
                {
                    CutSwings(request, now);
                }

                // A sustained action (a chant) or a held event pose gives way at once to whatever comes next (its release, a swing).
                if ((ActiveRoutine is { IsSustained: true } || _holdsLastClip) && _queuedActions.Count == 0 && _lastModel != null)
                {
                    EndAction(_lastModel, blend: true);
                }

                _queuedActions.Add(request);
                while (_queuedActions.Count > MaxQueuedActions)
                {
                    _queuedActions[0].DeliverHits();
                    _queuedActions.RemoveAt(0);
                }
            }
        }

        private static bool IsBasicAttackSwing(ActionRequest request) =>
            request.Motion == ActionMotion.Swing && request.Category == ActionCategory.BasicAttack;

        /// <summary>
        /// Whether an action takes the body from melee swings (#877): every S2C 0x028 action but a melee round (a weapon skill,
        /// job ability, spell, item, ranged attack, monster move and their start packets). A counter and an event gesture do not.
        /// </summary>
        private static bool TakesOverFromSwings(ActionRequest request) =>
            !IsBasicAttackSwing(request) && request.Motion is not (ActionMotion.Counter or ActionMotion.EventMotion or ActionMotion.EventMotionStop
                or ActionMotion.Interrupt or ActionMotion.None);

        /// <summary>
        /// Whether an action that takes the body from swings is playing or waiting to (#877). A chant playing does not count:
        /// it gives way to the swing as before, so one whose release never comes does not hide the swings until its 30 s end.
        /// </summary>
        private bool HasActionOtherThanSwings()
        {
            if (ActiveRoutine is { IsSustained: false } && _actionRequest is { } playing && TakesOverFromSwings(playing)) return true;
            foreach (var queued in _queuedActions)
            {
                if (TakesOverFromSwings(queued)) return true;
            }
            return false;
        }

        /// <summary>
        /// Starts <paramref name="request"/> ahead of the melee swings (#877): the swing playing ends and those waiting are
        /// dropped, their results shown now. Retail starts a weapon skill's <c>main</c> about 0.1 s after its finish packet even
        /// with a swing under way (Upheaval, LSB, 2026-12-09: the ready pillars and the whoosh on time), where waiting for the
        /// swing made the whole weapon skill 0.5-0.75 s late.
        /// </summary>
        private void CutSwings(ActionRequest request, long now)
        {
            int dropped = 0;
            for (int i = _queuedActions.Count - 1; i >= 0; i--)
            {
                if (!IsBasicAttackSwing(_queuedActions[i])) continue;
                _queuedActions[i].DeliverHits(now);
                _queuedActions.RemoveAt(i);
                dropped++;
            }
            bool cut = ActiveRoutine != null && _actionRequest is { } playing && IsBasicAttackSwing(playing) && _lastModel != null;
            // Ending it shows its result.
            if (cut) EndAction(_lastModel!, blend: true);
            if (cut || dropped > 0)
            {
                GordianLog.Debug(LogCategories.Anim, $"{request.Category} on {request.ActorId:X8} cuts the swings ({(cut ? "the one playing ended, " : "")}{dropped} waiting dropped), their hits shown now (#877).");
            }
        }

        /// <summary>
        /// Counts a melee hit into its round: the hits of one S2C 0x028 basic attack share their arrival timestamp. A new
        /// round sets the time per hit the last one left (its interval / its hits), which the next swings fit into (#307).
        /// </summary>
        private void CountRoundHit(long timestamp)
        {
            if (timestamp != _roundTimestamp)
            {
                if (_roundTimestamp != 0 && _roundHits > 0)
                {
                    float interval = Seconds(_roundTimestamp, timestamp);
                    _swingBudgetSeconds = interval is > 0f and <= MaxRoundGapSeconds ? interval / _roundHits : 0f;
                }
                _roundTimestamp = timestamp;
                _roundHits = 0;
            }
            _roundHits++;
        }

        /// <summary>
        /// The routine clock speed of a melee swing (#307). Retail plays every strike whole (guard, strike, back to guard),
        /// one after another: a character's at <see cref="CharacterSwingSpeed"/>, a fixed model's at its authored speed, and
        /// either faster only when its rounds come closer than its swings (the time per hit they leave,
        /// <see cref="SwingBudgetSeconds"/>, is shorter than the swing), at most <see cref="MaxSwingSpeed"/>. Other actions
        /// play at 1.
        /// </summary>
        internal float SwingSpeed(EntityModel model, ActionRequest? request, MotionRoutine routine)
        {
            if (request == null) return 1f;
            bool basicAttack = IsBasicAttackSwing(request);
            if (!basicAttack && request.Motion != ActionMotion.Counter) return 1f;
            float speed = model.IsCharacter ? CharacterSwingSpeed : 1f;
            if (basicAttack && _swingBudgetSeconds > 0f)
            {
                speed = Math.Max(speed, RoutineEndTick(routine) / RoutineTicksPerSecond / _swingBudgetSeconds);
            }
            return Math.Clamp(speed, 1f, MaxSwingSpeed);
        }

        /// <summary>
        /// Starts the oldest queued action that is not stale. While the entity is <paramref name="dead"/>, only one that
        /// <see cref="ActionRequest.PlaysWhileDead"/> starts (a Raise accepted, #812; a released avatar's departure, #889); any
        /// other waits at the head.
        /// </summary>
        private bool TryStartNextAction(EntityModel model, bool isMoving, long now, bool dead)
        {
            while (_queuedActions.Count > 0)
            {
                var request = _queuedActions[0];
                _queuedActions.RemoveAt(0);

                // An event gesture is never stale: the renderer advances only the entities it steps, and a gesture given while
                // its entity was not stepped (Joachim's kneel during Port Jeuno 324's blink, #193) still shows when it comes back.
                bool isEventMotion = request.Motion == ActionMotion.EventMotion;
                float waited = Seconds(request.ReceivedTimestamp, now);
                if (!isEventMotion && waited > StaleActionSeconds)
                {
                    request.DeliverHits();
                    continue;
                }
                if (dead && !request.PlaysWhileDead)
                {
                    _queuedActions.Insert(0, request);
                    return false;
                }

                EventMotionBank? bank = null;
                MotionRoutine? routine;
                bool allowsLocomotion = false;
                if (isEventMotion)
                {
                    routine = ResolveEventMotion(model, request.Routine, out bank);
                    if (routine == null && waited < EventMotionBankWaitSeconds)
                    {
                        // Not in a bank loaded yet: the script may load it right after (see EventMotionBankWaitSeconds).
                        _queuedActions.Insert(0, request);
                        return false;
                    }
                }
                else if (ResolvePresentation(model, request) is { } presentation)
                {
                    // The weapon skill, monster move, job ability or spell's own main routine (#132).
                    routine = presentation;
                    bank = request.Asset!.Motion;
                }
                else
                {
                    (routine, allowsLocomotion) = ResolveRoutine(model, request, isMoving);
                }
                if (routine == null || routine.Segments.Count == 0)
                {
                    // Nothing to show on the body: the result still lands.
                    request.MarkStarted(now, 0);
                    request.DeliverHits();
                    continue;
                }

                StartAction(model, request, routine, allowsLocomotion, WeaponMotion.None, now, bank);
                if (isEventMotion && waited > CatchUpSeconds)
                {
                    // It plays from where it would be by now: a kneel given off screen is already held, a short gesture over.
                    AdvanceAction(waited, model);
                    if (ActiveRoutine == null) continue;
                }
                return true;
            }
            return false;
        }

        /// <summary>
        /// Whether the playing action keeps the body while the entity moves (#511 round 1): a weapon draw or sheathe, an
        /// action presentation's <c>main</c>, a finish routine (a release, an item use's finish, a job ability stand-in), or an
        /// action that asks for it (<see cref="ActionRequest.KeepsBodyWhileMoving"/>, the chocobo dig), or a state routine (#710: a worm
        /// coming up). Swings (which pick their moving variants), start routines and chants (moving interrupts them, server-side),
        /// sustained routines and event gestures give way to the walk or run.
        /// </summary>
        private bool SlidesWhileMoving
        {
            get
            {
                if (_weaponMotion != WeaponMotion.None || _isPresentation || _statePhase is StateRoutinePhase.Playing or StateRoutinePhase.PlayingToHold) return true;
                if (_actionRequest is not { } request || ActiveRoutine is not { } routine) return false;
                if (request.KeepsBodyWhileMoving) return true;
                if (request.Motion is ActionMotion.Swing or ActionMotion.EventMotion or ActionMotion.None) return false;
                if (request.Category is ActionCategory.SkillStart or ActionCategory.MagicStart or ActionCategory.ItemStart
                    or ActionCategory.AbilityStart or ActionCategory.RangedStart) return false;
                return !routine.IsSustained && !routine.HoldsLastClip;
            }
        }

        /// <summary>A chant with an action waiting behind it plays at least this long (60 Hz ticks) before giving way.</summary>
        public const float MinSustainedTicks = 6f;

        /// <summary>An event gesture that waited longer than this to start (its entity was off screen) starts partway through.</summary>
        private const float CatchUpSeconds = 0.1f;

        /// <summary>
        /// How long an event gesture whose routine is in no motion bank loaded on the entity (nor its model) waits for one
        /// (#459 round 3). A script can name a routine before the bank holding it: Jade Sepulcher's event 4 plays the Wivre's
        /// (0x0104311A) <c>hil2</c> through bank 57383 and only then loads 57384, the bank that has it, 12 frames later, the
        /// banks loading one per frame. Retail loads motion files asynchronously and the Wivre lies aside (<c>hsg</c>) until
        /// about 3:53 of <c>Zone67_CS4.mp4</c>; dropping the gesture left it standing in the arena. The length is GordianXI's
        /// choice, well past the dozen frames that scene needs.
        /// </summary>
        internal const float EventMotionBankWaitSeconds = 1.0f;

        private bool TryStartWeaponMotion(EntityModel model, bool drawing, long now)
        {
            if (_queuedActions.Count > 0) return false; // a queued swing takes the weapon out itself
            // "in" goes into battle, "out" out of it: every pack's in 0 starts at the idle stance and ends at the battle stance
            // (the weapon from its mount to the hand), out0 the reverse (checked on the retail packs of every race, #136).
            string name = drawing ? "in 0" : "out0";
            if (!model.MotionRoutines.TryGetValue(name, out var routine) || routine.Segments.Count == 0) return false;
            StartAction(model, null, routine, allowsLocomotion: false, drawing ? WeaponMotion.Draw : WeaponMotion.Sheathe, now);
            return true;
        }

        private static bool PlaysWorkSchedule(AnimationCategory category, byte subAnimation) =>
            category == AnimationCategory.Idle && (subAnimation & 3) == WorkScheduleSubAnimation;

        private bool TryStartWorkSchedule(EntityModel model, long now)
        {
            if (!model.MotionRoutines.TryGetValue(WorkScheduleRoutine, out var schedule) || schedule.Segments.Count == 0) return false;
            StartAction(model, null, schedule, allowsLocomotion: false, WeaponMotion.None, now);
            _isWorkSchedule = true;
            return true;
        }

        private void StartAction(EntityModel model, ActionRequest? request, MotionRoutine routine, bool allowsLocomotion, WeaponMotion weaponMotion, long now,
            EventMotionBank? bank = null)
        {
            // The clip the body is on now, read before this action replaces the routine it may belong to (#968).
            bool previousLoops = LoopsCurrentClip;
            _isWorkSchedule = false;
            _statePhase = StateRoutinePhase.None;
            _blendingOutOfUnderlay = false;
            _actionBank = bank;
            _isPresentation = request?.Asset?.Motion is { } motion && ReferenceEquals(motion, bank);
            _holdsLastClip = request?.Motion == ActionMotion.EventMotion && routine.HoldsLastClip;
            IsPlayingTransition = false;
            TransitionClip = null;
            TraceActionStarting(routine);
            ActiveRoutine = routine;
            ActionSerial++;
            _actionRequest = request;
            _actionTicks = 0f;
            _actionSpeed = SwingSpeed(model, request, routine);

            _segmentIndex = -1;
            _actionAllowsLocomotion = allowsLocomotion;
            _weaponMotion = weaponMotion;
            _actionHitTick = routine.HitTicks.Count > 0 ? routine.HitTicks[0] : DefaultHitTick(request, routine);
            if (routine.IsSustained && routine.Name.StartsWith("ca", StringComparison.Ordinal)) LastChantRoutine = routine.Name;
            _actionHiddenWeapons = model.DefaultHiddenWeaponSlots;
            _weaponChangeIndex = 0;
            ApplyWeaponChanges(routine);
            AddControlLocks(routine, request, weaponMotion == WeaponMotion.None ? ActionFreezeSource.Actions : ActionFreezeSource.Engage, now);
            request?.MarkStarted(now, _actionHitTick, routine.HitTicks.Count > 0 ? routine.HitTargetStepTicks : 0);
            if (request != null && request.Motion != ActionMotion.EventMotion)
            {
                // When each action's body starts against its packet: what a late weapon skill or a queued swing is timed by (#877).
                GordianLog.Debug(LogCategories.Anim, $"Action {routine.Name} ({request.Category}) starts on {request.ActorId:X8} " +
                    $"{Seconds(request.ReceivedTimestamp, now) * 1000f:F0} ms after its packet, hit at tick {_actionHitTick}, {_queuedActions.Count} queued behind.");
            }
            EnterSegment(model, 0, previousLoops);
        }

        /// <summary>Applies the routine's weapon show / hide changes the routine clock has reached.</summary>
        private void ApplyWeaponChanges(MotionRoutine routine)
        {
            var changes = routine.WeaponChanges;
            while (_weaponChangeIndex < changes.Count && changes[_weaponChangeIndex].Tick <= _actionTicks)
            {
                var change = changes[_weaponChangeIndex++];
                if (change.Slot is < 0 or >= 32) continue;
                if (change.Hide) _actionHiddenWeapons |= 1 << change.Slot;
                else _actionHiddenWeapons &= ~(1 << change.Slot);
            }
        }

        /// <summary>
        /// When a routine names no hit (a release, an item use), its result shows partway through: where its second clip step
        /// starts (the release burst after the wind-up), else 36 ticks in.
        /// </summary>
        private static int DefaultHitTick(ActionRequest? request, MotionRoutine routine)
        {
            if (request == null || request.Hits.Count == 0) return -1;
            if (routine.Segments.Count > 1) return routine.Segments[1].StartTick;
            return Math.Min(routine.TotalTicks, 36);
        }

        private void EnterSegment(EntityModel model, int index) => EnterSegment(model, index, LoopsCurrentClip);

        /// <param name="previousLoops">Whether the clip the step blends from loops (it keeps playing through the blend).</param>
        private void EnterSegment(EntityModel model, int index, bool previousLoops)
        {
            _segmentIndex = index;
            var segment = ActiveRoutine!.Segments[index];
            _segmentSpeed = segment.Speed;
            _segmentClipOrigin = segment.StartTick > 0 && _actionRequest is { IsScriptGesture: true }
                ? MathF.Ceiling(segment.StartTick / RetailFrameTicks) * RetailFrameTicks - RetailFrameTicks
                : segment.StartTick;
            AnimationClip? clip = null;
            if (_actionBank != null && _actionBank.Clips.TryGetValue(segment.ClipName, out var bankClip)) clip = bankClip;
            else if (!model.Animations.TryGetValue(segment.ClipName, out clip)) return;
            if (_actionRequest is { IsRaiseAccept: true }) segment = segment with { Speed = GetUpSpeed(segment, clip) };
            _segmentSpeed = segment.Speed;
            if (_actionAllowsLocomotion)
            {
                // A moving swing plays on the upper body; the walk or run already playing keeps the lower body, on its own
                // clock (#511 rounds 2-4, LocomotionLayering).
                if (_underlayClip == null && LocomotionUnder(model) is { } locomotion)
                {
                    _underlayClip = locomotion;
                    _underlayElapsed = ReferenceEquals(CurrentClip, locomotion) ? ElapsedSeconds : 0f;
                }
            }
            else
            {
                _underlayClip = null;
            }
            SwitchToClip(clip, segment.BlendInTicks / RoutineTicksPerSecond / _actionSpeed, previousLoops, restart: true);
            if (Trace != null) TraceClipEntered(clip, segment);
        }

        /// <summary>
        /// The rate a raised character's get-up plays at (#1243): a clip shorter than its step plays slower, so it lasts the
        /// step. <c>stnd</c> gives <c>std?</c> 200 ticks and every race's clip is about that long but the Elvaan male's (51
        /// frames at 30 fps where the others have 15: 100 ticks), which retail plays at half speed. Retail client on
        /// LandSandBoat, 2026-12-24, West Sarutabaruta: against the clip's own rate it runs at 0.48 for the Elvaan male and
        /// 0.96-1.0 for the Hume male, Tarutaru male and Galka. Only this clip: a job ability's short clip is not stretched
        /// (<see cref="LastClipEndTick"/>, #885), and the KO fall <c>ded?</c> plays at its own rate on retail too.
        /// </summary>
        private static float GetUpSpeed(MotionSegment segment, AnimationClip clip)
        {
            if (segment.Loops != 1 || segment.DurationTicks <= 0 || clip.DurationSeconds <= 0f) return segment.Speed;
            return Math.Min(segment.Speed, clip.DurationSeconds * RoutineTicksPerSecond / segment.DurationTicks);
        }

        private AnimationClip? _underlayClip;
        private float _underlayElapsed;
        private bool _blendingOutOfUnderlay;

        /// <summary>
        /// The locomotion clip playing on the lower body under a moving swing (#511 rounds 2-4), or null: the renderer
        /// evaluates it at <see cref="LowerBodyElapsedSeconds"/> and joins the action's upper body onto it
        /// (<see cref="LocomotionLayering.Combine"/>). It is the walk or run that was playing when the swing started, on its own
        /// clock, and follows the entity's locomotion while the swing plays (a strafe, a back step, walk or run); stopping
        /// gives the legs back to the swing. While the body blends back out of such a swing, it is the stance clip itself.
        /// </summary>
        public AnimationClip? LowerBodyClip => _underlayClip ?? (_blendingOutOfUnderlay && IsBlending ? CurrentClip : null);

        /// <summary>
        /// The pose the entity is drawn in this frame, in model space: the playing clip (cross-faded from the previous one) with
        /// the hit flinch or guard flash over it, and under a moving swing the walk or run on the lower body
        /// (<see cref="LocomotionLayering.Combine"/>). The renderer draws exactly this, so tests can check what is shown.
        /// </summary>
        /// <param name="buffers">
        /// Caller-owned arrays to evaluate into (#724; the renderer keeps one set per character): the returned pose wraps them
        /// and is overwritten by the next evaluation into the same set. Null allocates a new pose.
        /// </param>
        public SkeletonPoseEvaluator.EvaluatedPose EvaluatePose(Skeleton skeleton, IReadOnlyDictionary<int, int>? parentOverrides = null,
            AnimationPoseBuffers? buffers = null)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            var layers = OverlayLayers;
            var pose = IsBlending && PreviousClip != null
                ? SkeletonPoseEvaluator.EvaluateBlendedPose(skeleton, PreviousClip, PreviousElapsedSeconds, PreviousClipLoops,
                    CurrentClip, ElapsedSeconds, LoopsCurrentClip, BlendWeight, parentOverrides, layers: layers, into: buffers?.Main,
                    underA: _underPrevious)
                : SkeletonPoseEvaluator.EvaluatePose(skeleton, CurrentClip, ElapsedSeconds, LoopsCurrentClip, parentOverrides, layers: layers,
                    into: buffers?.Main);
            if (LowerBodyClip is { } lowerBody)
            {
                var lowerPose = SkeletonPoseEvaluator.EvaluatePose(skeleton, lowerBody, LowerBodyElapsedSeconds, true, parentOverrides,
                    into: buffers?.LowerBody);
                pose = LocomotionLayering.Combine(skeleton, pose, lowerPose, parentOverrides, buffers?.Combined);
            }
            return pose;
        }

        /// <summary>The time in <see cref="LowerBodyClip"/>, in seconds.</summary>
        public float LowerBodyElapsedSeconds => _underlayClip != null ? _underlayElapsed : ElapsedSeconds;

        /// <summary>The clip the entity would show for its current category without the swing (null when not moving).</summary>
        private AnimationClip? LocomotionUnder(EntityModel model) =>
            IsLocomotion(Current) ? NpcStanceResolver.ResolveTargetClip(model, Current, CurrentStance) : null;

        /// <summary>
        /// Keeps the lower body under a moving swing on the locomotion the entity shows now and advances its clock (#511
        /// rounds 3-4). A change of locomotion clip keeps the cycle's phase. Called every frame the action plays, after the
        /// category is taken.
        /// </summary>
        private void AdvanceUnderlay(float dt, EntityModel model)
        {
            if (!_actionAllowsLocomotion) return;
            var locomotion = LocomotionUnder(model);
            if (locomotion == null)
            {
                _underlayClip = null; // stopped: the swing's own legs
                return;
            }
            if (!ReferenceEquals(locomotion, _underlayClip))
            {
                float phase = _underlayClip is { DurationSeconds: > 0.0001f } previous ? _underlayElapsed / previous.DurationSeconds : 0f;
                _underlayClip = locomotion;
                _underlayElapsed = phase * locomotion.DurationSeconds;
            }
            _underlayElapsed += dt;
        }

        private void AdvanceAction(float dt, EntityModel model)
        {
            var routine = ActiveRoutine!;

            _actionTicks += dt * RoutineTicksPerSecond * _actionSpeed;

            // A chant (or a held event pose) with something already waiting behind it gives way at once: a cast's start and
            // finish can arrive in one datagram (an instant cast, #132 round 1), and the chant would otherwise hold the body
            // for its 30 s until the finish went stale, skipping the release and its effects.
            if ((routine.IsSustained || _holdsLastClip || _isWorkSchedule) && _queuedActions.Count > 0 && _actionTicks >= MinSustainedTicks)
            {
                EndAction(model, blend: true);
                return;
            }

            // Step to the segment the routine clock has reached.
            int next = _segmentIndex + 1;
            while (next < routine.Segments.Count && routine.Segments[next].StartTick <= _actionTicks)
            {
                EnterSegment(model, next);
                next++;
            }

            ApplyWeaponChanges(routine);

            if (_actionRequest is { HitsDelivered: false } && _actionHitTick >= 0 && _actionTicks >= _actionHitTick)
            {
                _actionRequest.DeliverHits();
            }

            var segment = routine.Segments[Math.Max(0, _segmentIndex)];
            float clipSeconds = (_actionTicks - _segmentClipOrigin) / RoutineTicksPerSecond * _segmentSpeed;
            if (segment.Loops == 1 && CurrentClip != null)
            {
                clipSeconds = Math.Min(clipSeconds, CurrentClip.DurationSeconds); // play once, hold the last frame
            }
            ElapsedSeconds = Math.Max(0f, clipSeconds);
            AdvanceBlend(dt);

            float endTick = !_isPresentation ? RoutineEndTick(routine)
                : _actionRequest?.Asset is { HoldsBodyToEnd: true } ? Math.Max(routine.TotalTicks, BodyEndTick(routine))
                : _actionRequest?.Asset is { Kind: ActionAssetKind.JobAbility } ? Math.Min(BodyEndTick(routine), LastClipEndTick(routine))
                : BodyEndTick(routine);
            if (!_holdsLastClip && _actionTicks >= endTick)
            {
                // The work schedule starts over at once, without a pass through the idle stance.
                if (_isWorkSchedule)
                {
                    TraceActionEnded(MotionEndReason.Finished);
                    TryStartWorkSchedule(model, Now);
                }
                else if (_statePhase == StateRoutinePhase.PlayingToHold)
                {
                    // A state with no stance of its own rests on the routine's last pose (a worm stays under, #710).
                    _restLoops = routine.Segments[^1].Loops != 1;
                    EndAction(model, blend: true, keepPose: true, MotionEndReason.Finished);
                    _statePhase = StateRoutinePhase.Resting;
                }
                else EndAction(model, blend: true, keepPose: false, MotionEndReason.Finished);
            }
        }

        /// <summary>
        /// Once a job ability's presentation is in its last clip step, the tick that step's clip has played its loops by, or infinity before
        /// then (or for a step that loops until replaced). Retail gives the body back there even when the step's duration runs
        /// on (#885): Yonin's <c>mot0</c> (file 4630) plays Mithra's <c>mn2?</c>, 40 ticks, in a 99-tick step from tick 60,
        /// and retail's character is back at idle by 2.0 s where GordianXI held the last frame to tick 159 (LSB, rig,
        /// 2026-12-09). PROVISIONAL: from Yonin and Innin, so job abilities only; spells, weapon skills and monster moves keep the step's length (not compared).
        /// </summary>
        private float LastClipEndTick(MotionRoutine routine)
        {
            var last = routine.Segments[^1];
            if (_segmentIndex != routine.Segments.Count - 1 || last.Loops <= 0 || CurrentClip == null || last.Speed <= 0f) return float.PositiveInfinity;
            return last.StartTick + (last.Loops * CurrentClip.DurationSeconds * RoutineTicksPerSecond / last.Speed);
        }

        /// <summary>The tick an action ends at: its routine's length, or never (until replaced) for a sustained chant.</summary>
        private static float RoutineEndTick(MotionRoutine routine)
        {
            if (routine.IsSustained) return MaxSustainedSeconds * RoutineTicksPerSecond;
            var last = routine.Segments[^1];
            return Math.Max(routine.TotalTicks, last.StartTick + Math.Max(last.DurationTicks, 1));
        }

        private void EndAction(EntityModel model, bool blend) => EndAction(model, blend, keepPose: false);

        /// <summary>
        /// Ends the playing action. With <paramref name="keepPose"/> the body stays on the action's clip where it is, for the
        /// next action to blend in from (an event gesture replacing another, #614), instead of returning to the stance.
        /// </summary>
        /// <param name="turnCancel">
        /// The stop is 0x70's TurnCancel of an event turn routine: on its idle step, that clip keeps playing, looping, until
        /// something replaces it, with no return to the stance (#969: retail carries Gondebaud's idl0 on from @tl0's end to his
        /// tlk0 with no restart, though his stance is another idle). Any other stop, and a turn routine that played its idle
        /// step to the end (retail restarts the idle after the player's @tr0), returns to the stance.
        /// </param>
        private void EndAction(EntityModel model, bool blend, bool keepPose, MotionEndReason why = MotionEndReason.Replaced,
            bool turnCancel = false)
        {
            bool carryOn = turnCancel && !keepPose && _segmentIndex > 0 && CurrentClip != null;
            TraceActionEnded(why, keepPose || carryOn, cutShort: carryOn);
            var routine = ActiveRoutine;
            var request = _actionRequest;
            bool actionClipLoops = LoopsCurrentClip;
            bool hitStillAhead = _isPresentation && _actionHitTick > _actionTicks;
            ActiveRoutine = null;
            var underlay = _underlayClip;
            float underlayElapsed = _underlayElapsed;
            _underlayClip = null;
            _actionRequest = null;
            _actionBank = null;
            _isPresentation = false;
            _holdsLastClip = false;
            _isWorkSchedule = false;
            _statePhase = StateRoutinePhase.None;
            _segmentIndex = -1;
            _weaponMotion = WeaponMotion.None;
            if (request != null && hitStillAhead && request.Sink != null && !request.HitsDelivered)
            {
                // A presentation's result shows at its own tick (a spell's mdam long after the release): the queue's timer
                // shows it then, while the body already returns to its stance.
                request.DetachHits();
            }
            else
            {
                request?.DeliverHits();
            }

            float blendOut = routine != null && routine.Segments.Count > 0
                ? Math.Max(routine.Segments[^1].BlendOutTicks / RoutineTicksPerSecond / _actionSpeed, 0.05f)
                : BlendDuration;
            _actionSpeed = 1f;
            _blendingOutOfUnderlay = false;
            if (keepPose)
            {
                _keptClip = CurrentClip;
                _keptClipLoops = actionClipLoops;
                return;
            }
            if (carryOn)
            {
                _keptClip = CurrentClip;
                _keptClipLoops = true;
                _carriedTurnIdle = CurrentClip;
                return;
            }
            AnimationClip? stanceClip = NpcStanceResolver.ResolveTargetClip(model, Current, CurrentStance);
            if (blend)
            {
                SwitchToClip(stanceClip, blendOut, actionClipLoops, restart: true);
                if (underlay != null && ReferenceEquals(stanceClip, underlay))
                {
                    // The legs carry on in the walk or run they were in under the swing: no restart, no blend.
                    ElapsedSeconds = underlayElapsed;
                    _blendingOutOfUnderlay = true;
                }
            }
            else if (stanceClip != null)
            {
                CurrentClip = stanceClip;
                ElapsedSeconds = 0f;
                PreviousClip = null;
                BlendWeight = 1.0f;
            }
        }

        /// <summary>
        /// Picks the routine an action plays on this model, and whether it may keep playing while the actor moves (the moving
        /// swings are authored for it).
        /// </summary>
        internal (MotionRoutine? Routine, bool AllowsLocomotion) ResolveRoutine(EntityModel model, ActionRequest request, bool isMoving)
        {
            var routines = model.MotionRoutines;
            switch (request.Motion)
            {
                case ActionMotion.Swing:
                    string prefix = SwingPrefix(model, request.SubKind);
                    // The dual-wield off-hand pack has its own moving swings (#308); the hand-to-hand packs' bti* do not.
                    return prefix == "bti" && routines.ContainsKey("btf0")
                        ? ResolveSwing(model, prefix, "btf0", "btb0", "btl0", "btr0", isMoving)
                        : ResolveSwing(model, prefix, "atf0", "atb0", "atl0", "atr0", isMoving, request);

                case ActionMotion.Counter:
                    var counter = ResolveSwing(model, "cni", "cnf0", "cnb0", "cnl0", "cnr0", isMoving);
                    return counter.Routine != null ? counter : ResolveSwing(model, "ati", "atf0", "atb0", "atl0", "atr0", isMoving);

                case ActionMotion.Routine:
                    if (routines.TryGetValue(request.Routine, out var named)) return (named, false);
                    // A monster without the specific chant uses its generic one. A character's weapon skill start (cate) is not a
                    // chant: no character model has it, and retail does not move the body for it (#877, LSB rig, 2026-12-09; the
                    // chant stood in and raised the weapon about 0.25 s before retail's weapon skill began). A monster readying a
                    // TP move keeps the chant: not compared with retail.
                    if (request.Routine.StartsWith("ca", StringComparison.Ordinal) && !(model.IsCharacter && request.Routine == SchedulerKeys.SkillUse)
                        && routines.TryGetValue("cast", out var cast)) return (cast, false);
                    return (null, false);

                case ActionMotion.CastRelease:
                    string suffix = LastChantRoutine.Length == 4 ? LastChantRoutine[2..] : "bk";
                    if (routines.TryGetValue("sh" + suffix, out var release)) return (release, false);
                    if (routines.TryGetValue("shot", out var shot)) return (shot, false);
                    return (routines.TryGetValue("shbk", out var fallback) ? fallback : null, false);

                case ActionMotion.Ability:
                    return (SingleClipRoutine(model, "cm0", "cm0"), false);

                default:
                    return (null, false);
            }
        }

        /// <summary>
        /// The action presentation's <c>main</c> routine on this model (#132), when it moves the body: the weapon skill's
        /// clips, the monster move's, the job ability's <c>cm0?</c> / <c>cm1?</c> from the actor's pool, the spell's link to the
        /// caster's release. Null when the request has none or it plays no clip on this model (a monster without the release
        /// a spell links): the stand-in plays instead.
        /// </summary>
        internal static MotionRoutine? ResolvePresentation(EntityModel model, ActionRequest request)
        {
            var routine = request.PresentationOn(model);
            return routine != null && routine.Segments.Count > 0 ? routine : null;
        }

        /// <summary>
        /// When a presentation gives the body back: at the end of its last clip step (its routine runs on for the effects
        /// and the result, e.g. Cure's <c>main</c> for 200 ticks after a release of about 60).
        /// </summary>
        internal static float BodyEndTick(MotionRoutine routine)
        {
            int end = 0;
            foreach (var segment in routine.Segments) end = Math.Max(end, segment.StartTick + Math.Max(segment.DurationTicks, 1));
            return end;
        }

        /// <summary>An event gesture's routine: from the most recent event motion bank that has it, else the model.</summary>
        private MotionRoutine? ResolveEventMotion(EntityModel model, string name, out EventMotionBank? bank)
        {
            var banks = _eventBanks;
            for (int i = banks.Length - 1; i >= 0; i--)
            {
                bool found = banks[i].Routines.TryGetValue(name, out var routine);
                if (found && routine!.Segments.Count > 0)
                {
                    bank = banks[i];
                    return routine;
                }
                // A scene file's routine plays the actor's own clips (op 0x05 ri0?, #238): built on the model instead.
                if (banks[i].PlaysClip(name))
                {
                    bank = banks[i];
                    return bank.BuildClipsOnModel(model, name);
                }
                if (found)
                {
                    bank = banks[i];
                    return routine;
                }
            }
            bank = null;
            return model.MotionRoutines.TryGetValue(name, out var own) ? own : null;
        }

        /// <summary>
        /// The standing swing routines a basic attack result picks from, by its <c>sub_kind</c> (XiPackets world/server/0x0028:
        /// 0 main hand, 1 off hand, 2 right foot, 3 left foot, 4 throw): <c>ati*</c>, <c>bti*</c>, <c>cti*</c>, <c>dti*</c>,
        /// the letter counting up from <c>a</c>. Only the hand-to-hand packs carry the others (Hume male <c>ROM/32/15</c>:
        /// <c>bti0</c> / <c>bti1</c> play <c>at2?</c> / <c>at4?</c>, led by the left hand; <c>cti0</c> plays <c>wa4?</c>, a right
        /// kick; <c>dti0</c> <c>wa5?</c>, a left kick; measured 2026-10-07, #138), and a dual-wielding character's off-hand
        /// pack carries <c>bti*</c> (#308); every other pack and sub_kind falls back to <c>ati*</c>.
        /// </summary>
        internal static string SwingPrefix(EntityModel model, ushort subKind)
        {
            if (subKind is >= 1 and <= 3)
            {
                string prefix = (char)('a' + subKind) + "ti";
                // Any variant: a pack need not start at 0 (the Hume male dual-wield dagger packs carry bti1-bti3, ati0 / ati2 / ati3).
                for (int i = 0; i < 10; i++)
                {
                    if (model.MotionRoutines.TryGetValue(prefix + (char)('0' + i), out var routine) && routine.Segments.Count > 0) return prefix;
                }
            }
            return "ati";
        }

        /// <summary>
        /// The direction swings a model may carry, by the target's bearing from its facing in eighths of a turn clockwise:
        /// compass points with the model facing north (<c>nn</c> in front, <c>ee</c> on its right, <c>ss</c> behind, <c>ww</c>
        /// on its left). A scan of the retail DATs (2026-12-07) finds the eight together in 78 files. Retail plays the one for the target's bearing (#637: Fafnir, model 783, fought from each of the eight
        /// centres under LandSandBoat <c>NO_TURN</c>, 58 rounds, every one matching).
        /// </summary>
        internal static readonly string[] DirectionSwings = { "atnn", "atne", "atee", "ates", "atss", "atsw", "atww", "atwn" };

        /// <summary>
        /// The direction swing for a target at <paramref name="bearingRadians"/> clockwise from the actor's facing: the
        /// eighth of a turn centred on it (#637). PROVISIONAL: only the eight centres were checked against retail, so the
        /// boundaries halfway between them are the simplest fit, not a measured one.
        /// </summary>
        internal static string DirectionSwingFor(float bearingRadians) =>
            DirectionSwings[(int)MathF.Round(bearingRadians / (MathF.Tau / DirectionSwings.Length)) & (DirectionSwings.Length - 1)];

        private (MotionRoutine? Routine, bool AllowsLocomotion) ResolveSwing(EntityModel model, string standingPrefix,
            string forward, string back, string left, string right, bool isMoving, ActionRequest? request = null)
        {
            var routines = model.MotionRoutines;
            if (isMoving)
            {
                string name = Current switch
                {
                    AnimationCategory.MoveBackward or AnimationCategory.CombatMoveBackward => back,
                    AnimationCategory.MoveLeft or AnimationCategory.CombatMoveLeft => left,
                    AnimationCategory.MoveRight or AnimationCategory.CombatMoveRight => right,
                    _ => forward
                };
                // No moving swing on this model: nothing plays (a standing swing would slide), the hit still lands.
                return routines.TryGetValue(name, out var moving) && moving.Segments.Count > 0 ? (moving, true) : (null, true);
            }

            // A model with the direction swings (Fafnir's front lunge, side swings, tail sweeps) swings at where its target
            // stands, not at random (#637).
            if (standingPrefix == "ati" && request?.TargetBearingRadians is { } bearing &&
                routines.TryGetValue(DirectionSwingFor(bearing), out var directed) && directed.Segments.Count > 0)
            {
                GordianLog.Debug(LogCategories.Anim, $"Swing {directed.Name} on {request.ActorId:X8}: target at {bearing * (180f / MathF.PI):F0} degrees from its facing (#637).");
                return (directed, false);
            }

            Span<int> found = stackalloc int[10];
            int count = 0;
            for (int i = 0; i < 10; i++)
            {
                if (routines.TryGetValue(standingPrefix + (char)('0' + i), out var r) && r.Segments.Count > 0) found[count++] = i;
            }
            if (count > 0)
            {
                // Every weapon carries several standing swings; retail shows them in no fixed order.
                int pick = found[Math.Clamp(RandomIndex(count), 0, count - 1)];
                return (routines[standingPrefix + (char)('0' + pick)], false);
            }

            // Models without swing routines: their raw swing clips, if any.
            for (int i = 0; i < 3; i++)
            {
                if (model.Animations.ContainsKey("at" + i)) return (SingleClipRoutine(model, standingPrefix + i, "at" + i), false);
            }
            return (null, false);
        }

        private static MotionRoutine? SingleClipRoutine(EntityModel model, string name, string clipName)
        {
            if (!model.Animations.TryGetValue(clipName, out var clip)) return null;
            int ticks = Math.Max(1, (int)MathF.Round(clip.DurationSeconds * RoutineTicksPerSecond));
            return new MotionRoutine
            {
                Name = name,
                TotalTicks = ticks,
                Segments = [new MotionSegment(clipName, 0, ticks, 10, 20, 1, 1f)]
            };
        }

        #endregion

        #region Reactions

        private void AdvanceReactions(float dt, EntityModel model, long now)
        {
            while (_incomingReactions.TryDequeue(out var reaction))
            {
                if (Seconds(reaction.Timestamp, now) > StaleReactionSeconds) continue;
                ApplyReaction(model, reaction, now);
            }

            if (_layerCount > 0)
            {
                bool live = false;
                for (int i = 0; i < _layerCount; i++)
                {
                    ref var layer = ref _layers[i];
                    layer.Elapsed += dt;
                    live |= layer.Clip != null && layer.Elapsed < layer.Duration;
                }
                if (!live) ClearLayers();
            }

        }

        private void ApplyReaction(EntityModel model, HitReaction reaction, long now)
        {
            LastReaction = reaction;
            ReactionSerial++;

            if (reaction.ReactKind == ActionReactKind.Counter)
            {
                // The target strikes back.
                _queuedActions.Add(new ActionRequest { Motion = ActionMotion.Counter, ReceivedTimestamp = now });
            }

            switch (reaction.Resolution)
            {
                case ActionResolution.Hit when reaction.Distortion > 0f:
                    int flinchTicks = model.MotionRoutines.TryGetValue("damg", out var damg) && damg.FlinchTicks > 0 ? damg.FlinchTicks : DefaultFlinchTicks;
                    StartOverlay(model, reaction.FromFront ? "dfm" : "dbm", reaction.Distortion, flinchTicks);
                    break;

                case ActionResolution.Guard:
                    StartPoseRoutine(model, "gurd", "gurd");
                    break;

                case ActionResolution.Parry:
                    StartPoseRoutine(model, "pary", "gurd");
                    break;

                case ActionResolution.Block:
                    StartPoseRoutine(model, "gur1", "gurd");
                    break;
            }
        }

        /// <summary>
        /// Plays a guard / parry / block routine as a pose flash. The PC routines (<c>gurd</c> guard, <c>gur1</c> block,
        /// <c>pary</c> parry) carry op 0x5A, pose 0 or 1, for 16 ticks, and play no clip. Pose 0 is the weapon's whole-body
        /// pose <c>gdi6</c>, pose 1 <c>pyi6</c>, from its battle waist pack (#546 round 6): CPU-skinned
        /// side-on, the sword's (Hume male, battle waist pack <c>ROM/32/23</c>) are the two stills of the maintainer's retail
        /// recording <c>Shield_Block_Retail.mp4</c>: the block a deep braced lunge, the front knee bent and the back leg
        /// stretched, the shield held upright at arm's length in front of the left shoulder and the right fist in at the
        /// chest; the parry a wide crouch with the sword raised and the shield dropped to the hip (the sword pack's blade points
        /// up where retail's points down toward the attacker; the katana pack's points down). The upper-body <c>gdm</c> drawn
        /// over <c>gdi6</c> lifts the sword over the head, which the still does not show, so the pose is the whole-body one alone,
        /// absolute over the whole body, weapon arm and legs included, joint translations too (the lunge's crouch), when the
        /// actor is engaged and standing. Not engaged and standing, a block is the same pose on every joint but the weapon arm
        /// and the sheathed weapon, which stay on the idle stance (in-game round 8: the shield arm alone looked odd). Moving,
        /// or sitting, a block moves the shield arm alone to
        /// <c>gdi6</c>'s over whatever is playing (in-game round 7: <c>gdm</c> on the move brought both hands together, and the
        /// whole body over the idle stance moved the sheathed sword; the race's only block routine is the base pack's
        /// <c>gur1</c>, so there is no idle block of its own), and a parry plays the upper-body <c>pym</c> (upper-body clips
        /// only, joints 3-93 on Hume male) over it, the weapon grips left alone. The routine's 16 ticks are held, coming in over 2
        /// ticks and going out over 4 (<see cref="HeldEnvelope"/>; *inference* from the recording at 30 fps: the block held
        /// 8-9 frames from 51.40 s, the parry at 1:09 about 10). A model without the whole-body pose (the dual-wield packs
        /// of some races) plays the upper-body pose alone as an offset from its twin, as before; the monster routines play
        /// a two-tick guard pose clip that blends out over its blend-out time.
        /// </summary>
        private void StartPoseRoutine(EntityModel model, string name, string fallbackName)
        {
            if (!model.MotionRoutines.TryGetValue(name, out var routine) && !model.MotionRoutines.TryGetValue(fallbackName, out routine)) return;

            if (routine.PoseFlashIndex >= 0)
            {
                bool parry = routine.PoseFlashIndex == 1;
                string pose = parry ? "pym" : "gdm";
                int ticks = routine.PoseFlashTicks > 0 ? routine.PoseFlashTicks : DefaultPoseFlashTicks;
                int total = ticks + FlashInTicks + FlashOutTicks;
                bool hasBody = model.Animations.TryGetValue(parry ? "pyi6" : "gdi6", out var body);
                if (hasBody && Current == AnimationCategory.Combat)
                {
                    // Engaged and standing: the whole body.
                    ClearLayers();
                    AddLayer(body!, null, null, 1f, total, held: true, translations: true);
                }
                else if (hasBody && !parry && Current == AnimationCategory.Idle && model.Skeleton is { } idleSkeleton
                    && ArmMask(idleSkeleton, model.ParentOverrides, RightHandReference, LeftHandReference) is { } weaponArm)
                {
                    // Not engaged and standing (in-game round 8): the engaged block's whole body, the weapon arm and the
                    // sheathed weapon left on the idle stance.
                    var mask = new bool[idleSkeleton.Count];
                    for (int j = 0; j < mask.Length; j++) mask[j] = !weaponArm[j];
                    ClearLayers();
                    AddLayer(body!, null, WithoutGrips(model, mask), 1f, total, held: true, translations: true);
                }
                else if (hasBody && !parry && model.Skeleton is { } skeleton && ArmMask(skeleton, model.ParentOverrides, LeftHandReference, RightHandReference) is { } arm)
                {
                    // Moving, or not engaged (the weapon sheathed): the block pose's shield arm alone over what is playing.
                    ClearLayers();
                    AddLayer(body!, null, arm, 1f, total, held: true);
                }
                else if (hasBody && model.Animations.TryGetValue(pose, out var upper))
                {
                    // A parry on the move: the upper-body pose over the walk or run, the legs keep going; it never moves the
                    // weapon grip, so a sheathed weapon stays sheathed.
                    ClearLayers();
                    AddLayer(upper, null, WithoutGrips(model, OverlayMask(model, upper) ?? AllJoints(upper)), 1f, total, held: true);
                }
                else
                {
                    StartOverlay(model, pose, 1f, ticks);
                }
            }
            else if (routine.Segments.Count == 1)
            {
                var segment = routine.Segments[0];
                StartOverlay(model, segment.ClipName, 1f, Math.Max(segment.BlendOutTicks + segment.DurationTicks, 8));
            }
        }

        /// <summary>Replaces the reaction poses with one, over the whole body (the joints its clip really drives).</summary>
        private void StartOverlay(EntityModel model, string clipName, float peak, int ticks)
        {
            if (!model.Animations.TryGetValue(clipName, out var clip) || ticks <= 0) return;
            ClearLayers();
            AddLayer(clip, ReferencePose(model, clipName), OverlayMask(model, clip), peak, ticks, held: false);
        }

        private const int LeftHandReference = 126, RightHandReference = 127;

        /// <summary>
        /// An arm: the first joint above the hand reference <paramref name="hand"/> that is not above the other hand's
        /// <paramref name="otherHand"/>, and every joint below it in the skeleton, the weapon grips the loader re-parents into a
        /// hand left out (the shield arm: 126 against 127; the weapon arm: 127 against 126). Null for a skeleton without the
        /// hand references.
        /// </summary>
        private static bool[]? ArmMask(Skeleton skeleton, IReadOnlyDictionary<int, int>? overrides, int hand, int otherHand)
        {
            if (skeleton.References.Count <= Math.Max(hand, otherHand)) return null;
            int own = skeleton.References[hand].Index, other = skeleton.References[otherHand].Index, n = skeleton.Count;
            if (own >= n || other >= n) return null;
            int Parent(int j) => skeleton.Joints[j].Parent is int p && p >= 0 && p < n && p != j ? p : -1;
            var aboveOther = new HashSet<int>();
            for (int j = other, g = 0; j >= 0 && g <= n; j = Parent(j), g++) aboveOther.Add(j);
            int pivot = -1;
            for (int j = own, g = 0; j >= 0 && g <= n; j = Parent(j), g++)
            {
                if (aboveOther.Contains(j)) break;
                pivot = j;
            }
            if (pivot < 0) return null;
            var mask = new bool[n];
            for (int j = 0; j < n; j++)
            {
                if (overrides != null && overrides.ContainsKey(j)) continue;
                for (int k = j, g = 0; k >= 0 && g <= n; k = Parent(k), g++)
                {
                    if (k == pivot) { mask[j] = true; break; }
                }
            }
            return mask;
        }

        /// <summary>The mask with the weapon grips (the joints the loader re-parents into a hand) and the joints below them cleared.</summary>
        private static bool[] WithoutGrips(EntityModel model, bool[] mask)
        {
            if (model.ParentOverrides is not { Count: > 0 } overrides || model.Skeleton is not { } skeleton) return mask;
            int n = skeleton.Count;
            for (int j = 0; j < mask.Length && j < n; j++)
            {
                for (int k = j, g = 0; k >= 0 && k < n && g <= n; g++)
                {
                    if (overrides.ContainsKey(k)) { mask[j] = false; break; }
                    int p = skeleton.Joints[k].Parent;
                    k = p == k ? -1 : p;
                }
            }
            return mask;
        }

        private static bool[] AllJoints(AnimationClip clip)
        {
            int max = 0;
            foreach (var joint in clip.Tracks.Keys) max = Math.Max(max, joint + 1);
            var mask = new bool[max];
            foreach (var joint in clip.Tracks.Keys) mask[joint] = true;
            return mask;
        }

        private int AddLayer(AnimationClip clip, AnimationClip? reference, bool[]? mask, float peak, int ticks, bool held, bool translations = false)
        {
            if (_layerCount >= MaxReactionLayers || ticks <= 0) return -1;
            _layers[_layerCount] = new ReactionLayer
            {
                Clip = clip,
                Reference = reference,
                Mask = mask,
                Peak = Math.Clamp(peak, 0f, 1f),
                Elapsed = 0f,
                Duration = ticks / RoutineTicksPerSecond,
                Held = held,
                Translations = translations,
            };
            return _layerCount++;
        }

        private void ClearLayers()
        {
            for (int i = 0; i < _layerCount; i++) _layers[i] = default;
            _layerCount = 0;
        }

        /// <summary>
        /// The neutral pose a reaction pose is authored against: the damage poses <c>dfm</c> / <c>dbm</c> and the guard pose
        /// <c>gdm</c> each have an <c>i</c> twin (<c>dfi</c>, <c>dbi</c>, <c>gdi</c>; <c>dfi6</c> etc. on the PC motion
        /// packs) that differs from them only on the joints the reaction bends, so the reaction is that difference added
        /// on top of whatever the actor is doing. A pose without one (a monster's guard clip) is blended absolutely, as the
        /// routine that plays it as a clip would. Checked by CPU-skinning Hume and monster 1600 poses (2026-09-29). The PC
        /// guard / parry / block flash draws the whole-body twin itself instead (<see cref="StartPoseRoutine"/>, #546 round 6).
        /// </summary>
        private static AnimationClip? ReferencePose(EntityModel model, string poseName)
        {
            if (poseName.Length != 3 || poseName[2] != 'm') return null;
            string stem = poseName[..2];
            // Only the pose's own twin: another pose's neutral (dfi6 under the parry pose pym) folds the body over.
            foreach (var name in (ReadOnlySpan<string>)[stem + "i", stem + "i6", stem + "i0"])
            {
                if (model.Animations.TryGetValue(name, out var reference)) return reference;
            }
            return null;
        }

        /// <summary>
        /// The joints a pose may move: every joint its clip keys, except those the loader grafted in from the idle clip (a PC
        /// battle-pack pose carries the idle's tracks for the joints it does not drive).
        /// </summary>
        private static bool[]? OverlayMask(EntityModel model, AnimationClip clip)
        {
            if (!model.Animations.TryGetValue("idl", out var idle) || ReferenceEquals(idle, clip)) return null;
            int max = 0;
            foreach (var joint in clip.Tracks.Keys) max = Math.Max(max, joint + 1);
            var mask = new bool[max];
            foreach (var (joint, track) in clip.Tracks)
            {
                mask[joint] = !(idle.Tracks.TryGetValue(joint, out var idleTrack) && ReferenceEquals(idleTrack, track));
            }
            return mask;
        }

        /// <summary>Ticks a PC guard / parry / block pose takes to come in, before the routine's held ticks.</summary>
        internal const int FlashInTicks = 2;

        /// <summary>Ticks a PC guard / parry / block pose takes to go out, after the routine's held ticks.</summary>
        internal const int FlashOutTicks = 4;

        /// <summary>
        /// A held pose's weight (0-1) at <paramref name="elapsed"/> of <paramref name="duration"/> seconds: in over
        /// <see cref="FlashInTicks"/>, held, out over the last <see cref="FlashOutTicks"/> (smoothstep at both ends).
        /// </summary>
        internal static float HeldEnvelope(float elapsed, float duration)
        {
            if (elapsed <= 0f || elapsed >= duration) return 0f;
            float rise = FlashInTicks / RoutineTicksPerSecond, fall = FlashOutTicks / RoutineTicksPerSecond;
            float x = Math.Min(1f, Math.Min(elapsed / rise, (duration - elapsed) / fall));
            return x * x * (3f - (2f * x));
        }

        /// <summary>The overlay weight over its life (0-1): it rises over the first quarter and eases back over the rest.</summary>
        internal static float OverlayEnvelope(float t)
        {
            if (t <= 0f || t >= 1f) return 0f;
            float x = t < 0.25f ? t / 0.25f : 1f - ((t - 0.25f) / 0.75f);
            return x * x * (3f - (2f * x)); // smoothstep
        }

        #endregion

        /// <summary>
        /// Follows a change of the server's state (#710) on a model seen before. A state-driven model (caskets, furnaces) plays
        /// its <c>sp&lt;from&gt;&lt;to&gt;</c> as its stance changes. Any other model plays <c>ini&lt;n&gt;</c> as its state (the
        /// low two bits) becomes n and <c>init</c> as it returns to 0; in a state with no stance of its own (a worm on 1) it
        /// rests on the routine's last pose. Shown again in such a state (<paramref name="shownAgain"/>), it comes up with
        /// <c>init</c> at once, and its later return to 0 plays nothing. A change that happened off screen
        /// (<paramref name="staleChange"/>, <see cref="NoteStateChanged"/>) plays no routine: the entity is in its new state.
        /// <para>
        /// <see cref="NpcStanceResolver.StateWithoutTransitionBit"/> is not read here: it is honoured only on first sight, where
        /// the new-model path rests in the state without a routine. On an entity already in view it says nothing, so a change
        /// of state with it still plays its routine (#707: a casket in view sent 4, then 5 as it is opened, played no opening
        /// and no sound). A change of the bit alone is no change of state.
        /// </para>
        /// </summary>
        private void FollowStateChange(EntityModel model, AnimationCategory newCategory, byte previousSub, byte subAnimation, byte targetStance,
            bool stanceChanged, bool shownAgain, bool staleChange, long now)
        {
            if (NpcStanceResolver.IsStateDriven(model))
            {
                if (stanceChanged && !staleChange && NpcStanceResolver.ResolveStateTransitionRoutine(model, CurrentStance, targetStance) is { } transition)
                {
                    StartStateRoutine(model, transition, holdsEnd: false, now);
                }
                return;
            }

            int state = subAnimation & 0x03;
            if (!shownAgain && (previousSub & 0x03) == state) return;
            var restingEntry = RestingStateRoutine(model, subAnimation);
            if (shownAgain && restingEntry != null)
            {
                TryComeUp(model, now);
                return;
            }
            if ((previousSub & 0x03) == state) return;

            bool resurfaced = _resurfaced;
            _resurfaced = false;
            var routine = staleChange || (state == 0 && resurfaced) ? null : NpcStanceResolver.ResolveStateEntryRoutine(model, state);
            if (routine != null)
            {
                StartStateRoutine(model, routine, holdsEnd: restingEntry != null, now);
                return;
            }

            // No routine to play. Into a state with no stance it is there at once; back in a state with a stance, the body
            // returns to it, also when the last state's routine is still playing.
            if (ActiveRoutine != null)
            {
                if (restingEntry == null && _statePhase == StateRoutinePhase.PlayingToHold) _statePhase = StateRoutinePhase.Playing;
            }
            else if (restingEntry != null)
            {
                RestOnStateRoutineEnd(model, restingEntry);
            }
            else if (_statePhase == StateRoutinePhase.Resting)
            {
                SwitchToClip(NpcStanceResolver.ResolveTargetClip(model, newCategory, targetStance), BlendDuration, previousLoops: false);
            }
        }

        /// <summary>
        /// The routine whose last pose a model that is not state-driven rests on in a state with no stance of its own (a worm
        /// on 1, under the ground; #710), or null. The state's stance is judged without
        /// <see cref="NpcStanceResolver.StateWithoutTransitionBit"/>: the worms' guard pose <c>gud0</c> makes the Uragnite
        /// rule read 5 as a stance, and a worm first seen on 5 stood in it where retail draws it under (round 3).
        /// A model whose routines remap its states (<see cref="NpcStanceResolver.RemapsItsStates"/>) has a stance for each.
        /// </summary>
        private static MotionRoutine? RestingStateRoutine(EntityModel model, byte subAnimation)
        {
            byte state = (byte)(subAnimation & 0x03);
            if (state == 0 || NpcStanceResolver.IsStateDriven(model) || NpcStanceResolver.RemapsItsStates(model)
                || NpcStanceResolver.ResolveEffectiveStance(model, state) != 0) return null;
            return NpcStanceResolver.ResolveStateEntryRoutine(model, state);
        }

        /// <summary>Brings the entity up with its <c>init</c> (#710: a worm shown again); false when the model has none.</summary>
        private bool TryComeUp(EntityModel model, long now)
        {
            if (NpcStanceResolver.ResolveStateEntryRoutine(model, 0) is not { } comingUp) return false;
            _resurfaced = true;
            StartStateRoutine(model, comingUp, holdsEnd: false, now);
            return true;
        }

        /// <summary>Starts a state routine (#710), ending the playing action where its pose is.</summary>
        private void StartStateRoutine(EntityModel model, MotionRoutine routine, bool holdsEnd, long now)
        {
            if (ActiveRoutine != null) EndAction(model, blend: true, keepPose: true);
            StartAction(model, null, routine, allowsLocomotion: false, WeaponMotion.None, now);
            _statePhase = holdsEnd ? StateRoutinePhase.PlayingToHold : StateRoutinePhase.Playing;
        }

        /// <summary>
        /// Puts the body on the last clip of <paramref name="routine"/>: its last pose held (a worm already under, #710), or
        /// looping from the start when the routine loops it.
        /// </summary>
        private void RestOnStateRoutineEnd(EntityModel model, MotionRoutine routine)
        {
            var last = routine.Segments[^1];
            if (!model.Animations.TryGetValue(last.ClipName, out var clip)) return;
            IsPlayingTransition = false;
            TransitionClip = null;
            PreviousClip = null;
            BlendWeight = 1.0f;
            CurrentClip = clip;
            _restLoops = last.Loops != 1;
            ElapsedSeconds = _restLoops ? 0f : clip.DurationSeconds;
            _statePhase = StateRoutinePhase.Resting;
        }

        private void StartTransition(AnimationClip transClip)
        {
            if (_statePhase == StateRoutinePhase.Resting) _statePhase = StateRoutinePhase.None;
            IsPlayingTransition = true;
            TransitionClip = transClip;
            _transitionIsStandUp = false;
            _activeBlendDuration = BlendDuration;

            // Initiate smooth blend into transition clip from whatever clip was previously playing
            if (CurrentClip != null && CurrentClip != transClip)
            {
                BeginBlendOut(previousLoops: true);
            }
            else
            {
                PreviousClip = null;
                BlendWeight = 1.0f;
            }

            CurrentClip = transClip;
            ElapsedSeconds = 0f;
        }

        private void SwitchToClip(AnimationClip? targetClip, float blendSeconds, bool previousLoops, bool restart = false)
        {
            if (targetClip == null) return;
            if (_statePhase == StateRoutinePhase.Resting) _statePhase = StateRoutinePhase.None;
            _keptClip = null;
            _carriedTurnIdle = null;

            if (CurrentClip != null && (CurrentClip != targetClip || restart) && blendSeconds > 0.001f)
            {
                BeginBlendOut(previousLoops);
                _activeBlendDuration = blendSeconds;
            }
            else if (blendSeconds <= 0.001f)
            {
                PreviousClip = null;
                BlendWeight = 1.0f;
            }

            CurrentClip = targetClip;
            ElapsedSeconds = 0f;
        }

        /// <summary>
        /// The current clip starts fading out (a new one takes over). If it was itself still blending in, the blend so far is
        /// kept as what fades out (<see cref="_underPrevious"/>, a chain up to <see cref="MaxUnderDepth"/> blends deep), so the
        /// body does not jump to the current clip at full weight.
        /// </summary>
        private void BeginBlendOut(bool previousLoops)
        {
            SkeletonPoseEvaluator.UnderClip? under = null;
            if (IsBlending && PreviousClip is { } still && BlendWeight > 0f)
            {
                under = new SkeletonPoseEvaluator.UnderClip(still, PreviousElapsedSeconds, PreviousClipLoops, BlendWeight, _underPrevious);
                if (under.Depth > MaxUnderDepth)
                {
                    var last = under;
                    while (last.Under?.Under != null) last = last.Under;
                    last.Under = null;
                }
            }
            PreviousClipLoops = previousLoops;
            PreviousClip = CurrentClip;
            _underPrevious = under;
            PreviousElapsedSeconds = ElapsedSeconds;
            BlendWeight = 0f;
        }

        private void AdvanceBlend(float dt)
        {
            if (!IsBlending) return;
            PreviousElapsedSeconds += dt;
            for (var under = _underPrevious; under != null; under = under.Under) under.Time += dt;
            float duration = _activeBlendDuration > 0.001f ? _activeBlendDuration : DefaultBlendDuration;
            BlendWeight = Math.Clamp(BlendWeight + (dt / duration), 0f, 1f);
            if (BlendWeight >= 1.0f)
            {
                PreviousClip = null;
            }
        }
    }
}

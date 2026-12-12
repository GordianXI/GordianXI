// src/Gordian.Engine/Events/EventScene.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Animation;

namespace Gordian.Engine.Events
{
    /// <summary>
    /// One running event: the <see cref="EventVm"/> of every entity taking part, and the state retail keeps once for
    /// the whole event rather than per entity (the end and cancel flags, the open message, the zone's work values).
    /// <para>
    /// Model referenced from XiEvents (https://github.com/atom0s/XiEvents, "Event VM Functions.md": EventStartWait,
    /// InitEvent2, XiEvent::EventIdle; OpCodes 0x0021, 0x0023, 0x0025): at an event's start every entity whose actor
    /// block carries the event id (or the 0xFFFE catch-all) gets its own event object, and every frame each object
    /// runs its most urgent request stack. 0x21 sets the global end flag (<c>EventExecEnd</c>) that stops them all; a
    /// cancelled query sets it too, with the cancel flag. The message window is one for the event: 0x23 on any entity
    /// waits while it is open.
    /// </para>
    /// <para>
    /// The scene also keeps the event's scheduler state (#165): the main scheduler's tasks (0x45 starts one, 0x52 ends
    /// it, 0x55 waits for it) and the action each entity plays for the event (0x2C / 0x5B / 0x66 start one, 0x50 ends
    /// it, 0x53 waits for it), each running for the frames its resource says and the tick after (#966, #984). A task whose resource is missing lasts
    /// no frames, so no wait on it can hold the scene.
    /// </para>
    /// <para>
    /// When the event is over: on the end flag, or once every entity that carries the event id itself has run out of
    /// requests (catch-all blocks alone do not hold the event open). Retail's own rule for an event that never runs
    /// 0x21 is not documented; every talk and intro scene checked ends its owner's part with 0x21 or 0x00.
    /// </para>
    /// </summary>
    public sealed class EventScene
    {
        private readonly List<EventVm> _actors = new();
        private double _messageOpenSeconds;
        private float _messageClosingFrames;

        /// <summary>
        /// How long (60 Hz ticks) a message that closes by itself (0x7F 0x34, the narration of an intro) still holds 0x23 after
        /// its window closes. *Calibrated (#984)* on the Bastok Markets intro (zone 235, event 0) at 30 fps: after each of the
        /// seven narration lines 7417-7423 closes, the script's next step comes 4 ticks later in retail than in GordianXI
        /// (7417 closes at c1174, the 60-tick wait after its 0x23 prints 7418 at c1238), while the lines stay open equally long
        /// (420 ticks for 7417) and a line the player confirms releases 0x23 on the same tick in both clients.
        /// **Beyond XiEvents:** the hold.
        /// </summary>
        internal const float TimedMessageCloseTicks = 4f;

        public EventScene(EventWorkZone zone)
        {
            Zone = zone ?? throw new ArgumentNullException(nameof(zone));
        }

        /// <summary>The zone's shared work values the event reads and writes.</summary>
        public EventWorkZone Zone { get; }

        /// <summary>The local player's server id, so actor code 0x7FFFFFF0 finds the player's event object.</summary>
        public uint PlayerServerId { get; set; }

        /// <summary>Whether the event holds the camera (0x46 01 until 0x46 00).</summary>
        public bool IsCameraHeld { get; internal set; }

        /// <summary>
        /// The low word of retail's <c>CliEventModeLocal</c> as 0x38 set it (operand | 0x2000; 0 before), the mask of what the
        /// event takes from the player: the Southern San d'Oria intro sets 0x13 for its aerial shots and 0x03 when the
        /// player walks in, Bastok Markets 0x12, Ailevia's tour 0x03 (XiEvents OpCodes/0x0038 gives 0x2003). The dialog
        /// controller reads its NO_PCS (0x02) and NO_NPCS (0x10) bits to hide the entities outside the event (#704); the other
        /// bits are not read (#176).
        /// </summary>
        public int EventModeLocal { get; internal set; }

        /// <summary>The event objects, one per entity, in start order.</summary>
        public IReadOnlyList<EventVm> Actors => _actors;

        /// <summary>Whether 0x21 (or a cancelled query) ended the event.</summary>
        public bool IsEnded { get; private set; }

        /// <summary>Whether the player cancelled a query, which ends the event with <see cref="EventVm.CancelledEndParameter"/>.</summary>
        public bool IsCancelled { get; private set; }

        /// <summary>Whether the event is over (see the class notes).</summary>
        public bool IsFinished
        {
            get
            {
                if (IsEnded) return true;
                bool anyCarrier = false;
                foreach (var actor in _actors)
                {
                    if (actor.CarriesEvent) anyCarrier = true;
                }
                foreach (var actor in _actors)
                {
                    if ((actor.CarriesEvent || !anyCarrier) && actor.HasRequests) return false;
                }
                return true;
            }
        }

        /// <summary>Whether a printed message is still open (the player's confirm closes it early).</summary>
        public bool IsWaitingForConfirm => _messageOpenSeconds > 0;

        /// <summary>
        /// Whether 0x23 still waits on the message: while it is open, and for <see cref="TimedMessageCloseTicks"/> after a
        /// message that closes by itself has closed.
        /// </summary>
        internal bool IsMessageHeld => IsWaitingForConfirm || _messageClosingFrames > 0.001f;

        /// <summary>The value the end packet reports.</summary>
        public uint EndParameter => IsCancelled ? EventVm.CancelledEndParameter : unchecked((uint)Zone.EndParameter);

        /// <summary>The player confirmed the open message: the event goes on at its next tick.</summary>
        public void Confirm() => _messageOpenSeconds = 0;

        /// <summary>
        /// Whether Cancel on an open message may cut the event short (#413): retail's <c>CliEventCancelFlag</c>, which
        /// opcode 0x2E sets and 0x42 clears (XiEvents OpCodes/0x002E, 0x0042). On at the event's start: 16,097 retail
        /// events with messages never touch it (plain NPC talk), and 8,510 clear it before their first message (the
        /// cutscenes on the player's block). *Inferred from the corpus; the start value is not in XiEvents.*
        /// </summary>
        public bool MessageCancelAllowed { get; internal set; } = true;

        /// <summary>
        /// Whether the player cancelled the open message (retail's <c>CliEventMessOpenFlag</c> 2): the next 0x23 ends the
        /// event as cancelled, as a cancelled query does (XiEvents OpCodes/0x0023). Cleared when a message opens.
        /// </summary>
        public bool IsMessageCancelled { get; private set; }

        /// <summary>
        /// The player pressed Cancel on the open message: when the event allows it (<see cref="MessageCancelAllowed"/>)
        /// and is not a cutscene holding the camera (<see cref="IsCameraHeld"/>), the message closes and the event ends at
        /// its 0x23; otherwise nothing happens. True when the cancel was taken.
        /// </summary>
        /// <remarks>
        /// The camera rule is the maintainer's (round 1 of #413: Cancel on every event that is not a cutscene). It only adds
        /// to 0x42: of the retail events that take the camera before their first message, all but 11 clear the flag first
        /// (corpus scan 2026-10-25; Upper Jeuno 244 event 10038 and Port Jeuno 246 event 428 are two that do not).
        /// </remarks>
        public bool CancelMessage()
        {
            if (!IsWaitingForConfirm || !MessageCancelAllowed || IsCameraHeld) return false;
            _messageOpenSeconds = 0;
            IsMessageCancelled = true;
            return true;
        }

        /// <summary>
        /// The event clock (cutscene capture, <c>docs/events/capture-mode.md</c>): the 60 Hz frames since the event began,
        /// which reads 0 until the first <see cref="Tick"/> (the event begins on the frame before it, tick 0). Each tick
        /// adds its frame delay, so the clock is what the script's waits count, not a number derived from frames presented.
        /// </summary>
        public double ClockFrames { get; private set; }

        /// <summary>Whether the script has run its first tick.</summary>
        private bool _scriptStarted;

        /// <summary>Whether the script's first tick is running (the event's actors run their first opcodes).</summary>
        internal bool IsFirstTick { get; private set; }

        /// <summary>
        /// Reports the main scheduler's tasks as they start and end (0x45 / 0x52, zone schedulers, a task running out), for
        /// the cutscene capture's timeline; null when nobody listens.
        /// </summary>
        internal Action<SceneTaskTrace>? TaskTrace { get; set; }

        /// <summary>
        /// Runs one frame: each entity's most urgent request, in start order, until the event ends. The event begins on the
        /// frame before the first tick, which runs nothing (<c>EventDialogController</c> ticks the scene from the next frame
        /// on), and the script counts no time on its first tick.
        /// </summary>
        /// <remarks>
        /// Measured for #989 on the Bastok Markets intro (zone 235, events 0 and 7) against retail at 30 fps (2026-12-09,
        /// three retail recordings): what the script starts on its first tick (<c>s000</c>, <c>fdi2</c>, <c>fdo2</c>) shows
        /// 2 ticks after the event begins, gestures behind the 6-tick motion read at 8, and line 7416, behind a 0x1C 10 on
        /// that first tick and a 0x1C 120, at 134 (GordianXI: 0, 6 and 130 before this). XiEvents (Event VM Functions,
        /// EventStartWait) sets an event up over several frames before XiEvent::EventIdle first runs it. **Beyond
        /// XiEvents:** the frame and the zero delay are measured, not read from the client.
        /// </remarks>
        public void Tick(TimeSpan elapsed)
        {
            // Retail's frame delay: the 60 Hz frames since the last tick, the same for every opcode of the tick.
            float frameDelay = (float)(elapsed.TotalSeconds * 60.0);
            if (_messageClosingFrames > 0) _messageClosingFrames -= frameDelay;
            if (_messageOpenSeconds > 0)
            {
                _messageOpenSeconds = Math.Max(0, _messageOpenSeconds - elapsed.TotalSeconds);
                // Only a message that closes by itself runs out; a prompt stays open until confirmed.
                if (_messageOpenSeconds <= 0) _messageClosingFrames = TimedMessageCloseTicks;
            }
            ClockFrames += frameDelay;
            IsFirstTick = !_scriptStarted;
            if (!_scriptStarted)
            {
                _scriptStarted = true;
                frameDelay = 0;
            }
            AdvanceTasks(frameDelay);
            for (int i = 0; i < _actors.Count && !IsEnded; i++) _actors[i].Run(frameDelay);
            IsFirstTick = false;
        }

        #region Scheduler tasks

        /// <summary>
        /// A task of the main scheduler (0x45 and its bands) or a zone routine (0x2D / 0x60): a routine on two actors,
        /// identified as retail's KillScheduler / IsMovingScheduler find it, by resource file, routine and actors. Like a gesture
        /// it runs until the tick after its length (#984): Bastok Markets intro (zone 235, events 0 and 7), every scene task
        /// on the player ends 2 ticks after its length in retail (<c>s001</c> 802 of 800, <c>s005</c> 422 of 420, <c>fdi2</c> /
        /// <c>fdo2</c> 122 of 120, <c>ovl1</c> 62 of 60), and the 0x55 on <c>s000</c> lets the next line show 2 ticks later. The
        /// zone routines were not measured and follow the same rule (the maintainer's call, 2026-12-09).
        /// </summary>
        private sealed class SchedulerTask
        {
            public int Id;
            public int FileId;
            public uint Tag;
            public uint Caster;
            public uint Target;
            public float RemainingFrames;
        }

        /// <summary>
        /// An action an entity plays for the event (0x2C / 0x5B / 0x66, 0x6E), until its routine's length has passed. A gesture
        /// (<see cref="HoldsTickAfterEnd"/>) plays until the tick after: retail counts a routine as playing until the frame after
        /// its last clip ends (#966; event 3504 answer 1, where 0x53 on <c>tlb1</c> lets <c>pas0</c> start 88 ticks after
        /// <c>tlb1</c>, 80 long, against GordianXI's 84 before). An emote is not measured and keeps its length.
        /// </summary>
        private struct EntityAction
        {
            public uint Tag;
            public float RemainingFrames;
            public bool HoldsTickAfterEnd;
        }

        private readonly List<SchedulerTask> _tasks = new();
        private readonly Dictionary<uint, EntityAction> _entityActions = new();
        /// <summary>
        /// An entity's event turn: it waits <see cref="StartTicks"/> before it starts (the drawn heading and the turn routine),
        /// then is turning for <see cref="DoneTicks"/> more (what 0x70 / 0x76 wait for).
        /// </summary>
        private struct EventTurn
        {
            public float Elapsed;
            public float StartTicks;
            public float DoneTicks;
            public bool Started;
            public Action? OnStart;
        }

        private readonly Dictionary<uint, EventTurn> _turns = new();

        /// <summary>The turn routine (<c>@tl0</c> / <c>@tr0</c>) a turn started on each entity, until 0x70 cancels it.</summary>
        private readonly Dictionary<uint, string> _turnRoutines = new();

        private const float TurnTickTolerance = 1e-3f;
        private int _nextTaskId;

        private void AdvanceTasks(float frames)
        {
            for (int i = _tasks.Count - 1; i >= 0; i--)
            {
                // A task whose length ran out on the tick before ends now (see SchedulerTask).
                if (_tasks[i].RemainingFrames > 0)
                {
                    _tasks[i].RemainingFrames -= frames;
                    continue;
                }
                TaskTrace?.Invoke(SceneTaskTrace.Ended(_tasks[i].FileId, _tasks[i].Tag, _tasks[i].Caster, _tasks[i].Target, MotionEndReason.Finished));
                _tasks.RemoveAt(i);
            }
            if (_entityActions.Count > 0)
            {
                foreach (uint id in new List<uint>(_entityActions.Keys))
                {
                    var action = _entityActions[id];
                    if (action.RemainingFrames <= 0)
                    {
                        _entityActions.Remove(id); // a gesture whose length ran out on the tick before
                        continue;
                    }
                    action.RemainingFrames -= frames;
                    if (action.RemainingFrames <= 0 && !action.HoldsTickAfterEnd) _entityActions.Remove(id);
                    else _entityActions[id] = action;
                }
            }
            if (_turns.Count > 0)
            {
                foreach (uint id in new List<uint>(_turns.Keys))
                {
                    var turn = _turns[id];
                    turn.Elapsed += frames;
                    // The tolerance absorbs the rounding of the frame delay (1/60 s read back as 0.99999 of a frame).
                    if (!turn.Started && turn.Elapsed >= turn.StartTicks - TurnTickTolerance)
                    {
                        turn.Started = true;
                        turn.OnStart?.Invoke();
                    }
                    if (turn.Started && turn.Elapsed >= turn.StartTicks + turn.DoneTicks - TurnTickTolerance) _turns.Remove(id);
                    else _turns[id] = turn;
                }
            }
        }

        /// <summary>
        /// An entity turns toward a new event heading: it starts <paramref name="startTicks"/> (60 Hz) later, running
        /// <paramref name="onStart"/> then (at once for a start of 0), and is turning for <paramref name="doneTicks"/> after
        /// that. It replaces a turn still running; <paramref name="doneTicks"/> of 0 or less only ends that one.
        /// </summary>
        internal void StartTurn(uint serverId, float startTicks, float doneTicks, Action? onStart = null)
        {
            _turns.Remove(serverId);
            if (doneTicks <= 0) return;
            bool now = startTicks <= 0;
            _turns[serverId] = new EventTurn { StartTicks = startTicks, DoneTicks = doneTicks, OnStart = onStart, Started = now };
            if (now) onStart?.Invoke();
        }

        /// <summary>Records the turn routine a turn started on an entity (<see cref="CancelTurnRoutine"/> ends it).</summary>
        internal void SetTurnRoutine(uint serverId, string routine) => _turnRoutines[serverId] = routine;

        /// <summary>
        /// Retail's TurnCancel when 0x70 lets the script go: the turn routine the entity's last turn started, if any, to stop;
        /// null when there is none. Without it the routine plays its length unless a walk or gesture replaces it.
        /// </summary>
        internal string? CancelTurnRoutine(uint serverId) => _turnRoutines.Remove(serverId, out var routine) ? routine : null;

        /// <summary>Whether an entity is still turning (0x76 / 0x70 wait on it), its start delay included.</summary>
        internal bool IsTurning(uint serverId) => _turns.ContainsKey(serverId);

        /// <summary>Whether an entity's turn has been asked for but not started yet: it is still drawn at its old heading.</summary>
        internal bool IsTurnPending(uint serverId) => _turns.TryGetValue(serverId, out var turn) && !turn.Started;

        private int FindTask(int fileId, uint tag, uint caster, uint target) =>
            _tasks.FindIndex(t => t.FileId == fileId && t.Tag == tag && t.Caster == caster && t.Target == target);

        /// <summary>A new task id, for the host to play a task under before <see cref="AddTask"/> registers it.</summary>
        internal int NewTaskId() => ++_nextTaskId;

        /// <summary>
        /// Registers a started task that lasts <paramref name="frames"/> (none: it is over at once); the same task
        /// started again replaces the old one, whose id is returned (-1 when there was none).
        /// </summary>
        internal int AddTask(int id, int fileId, uint tag, uint caster, uint target, float frames)
        {
            int existing = FindTask(fileId, tag, caster, target);
            int replaced = existing >= 0 ? _tasks[existing].Id : -1;
            if (existing >= 0)
            {
                _tasks.RemoveAt(existing);
                TaskTrace?.Invoke(SceneTaskTrace.Ended(fileId, tag, caster, target, MotionEndReason.Replaced));
            }
            TaskTrace?.Invoke(new SceneTaskTrace(true, fileId, tag, caster, target, frames, MotionEndReason.Finished));
            if (frames > 0) _tasks.Add(new SchedulerTask { Id = id, FileId = fileId, Tag = tag, Caster = caster, Target = target, RemainingFrames = frames });
            // A task of no length is over at once.
            else TaskTrace?.Invoke(SceneTaskTrace.Ended(fileId, tag, caster, target, MotionEndReason.Finished));
            return replaced;
        }

        /// <summary>Removes a task (0x52); the id it ran under, or -1 when it was not running.</summary>
        internal int RemoveTask(int fileId, uint tag, uint caster, uint target)
        {
            int index = FindTask(fileId, tag, caster, target);
            if (index < 0) return -1;
            int id = _tasks[index].Id;
            _tasks.RemoveAt(index);
            TaskTrace?.Invoke(SceneTaskTrace.Ended(fileId, tag, caster, target, MotionEndReason.Stopped));
            return id;
        }

        /// <summary>Whether a task is still running (0x55 waits on it).</summary>
        internal bool IsTaskRunning(int fileId, uint tag, uint caster, uint target) => FindTask(fileId, tag, caster, target) >= 0;

        /// <summary>
        /// An entity's event action started (it replaces the one it was playing); a <paramref name="gesture"/> plays until the
        /// tick after its length.
        /// </summary>
        internal void SetEntityAction(uint serverId, uint tag, float frames, bool gesture = false)
        {
            if (frames > 0) _entityActions[serverId] = new EntityAction { Tag = tag, RemainingFrames = frames, HoldsTickAfterEnd = gesture };
            else _entityActions.Remove(serverId);
        }

        /// <summary>Ends an entity's event action if it is <paramref name="tag"/> (0x50).</summary>
        internal void EndEntityAction(uint serverId, uint tag)
        {
            if (_entityActions.TryGetValue(serverId, out var action) && action.Tag == tag) _entityActions.Remove(serverId);
        }

        /// <summary>Ends whatever event action an entity plays (0x5E / 0x6B return it to idle).</summary>
        internal void EndEntityActions(uint serverId) => _entityActions.Remove(serverId);

        /// <summary>Whether an entity still plays the event action <paramref name="tag"/> (0x53 waits on it).</summary>
        internal bool IsEntityActionPlaying(uint serverId, uint tag) =>
            _entityActions.TryGetValue(serverId, out var action) && action.Tag == tag;

        /// <summary>Whether an entity plays any event action (retail <c>AnimationPlay</c>: 0x6E waits for it, 0x99 yields on it).</summary>
        internal bool IsEntityActing(uint serverId) => _entityActions.ContainsKey(serverId);

        #endregion

        /// <summary>Ends the event (0x21, a cancelled query, a server cancel), closing any open query.</summary>
        public void End(bool cancelled)
        {
            if (cancelled) IsCancelled = true;
            if (IsEnded) return;
            IsEnded = true;
            foreach (var actor in _actors) actor.CloseQuery();
        }

        /// <summary>The event object of an entity (server id 0 = the local player), or null when it takes no part.</summary>
        public EventVm? FindActor(uint serverId)
        {
            if (serverId == 0) serverId = PlayerServerId;
            foreach (var actor in _actors)
            {
                if (actor.EntityServerId == serverId) return actor;
            }
            return null;
        }

        internal void Add(EventVm vm) => _actors.Add(vm);

        internal void OpenMessage(double seconds)
        {
            _messageOpenSeconds = Math.Max(0, seconds);
            _messageClosingFrames = 0;
            IsMessageCancelled = false;
        }
    }

    /// <summary>
    /// A task of the event's main scheduler starting (<paramref name="Started"/>) or ending, for the cutscene capture's
    /// timeline: its resource file (<see cref="EventVm.ZoneSchedulerFileId"/> for a zone scheduler), routine tag, caster,
    /// target and, on a start, its length in 60 Hz frames (0: unknown, over at once). The same routine from one caster on
    /// two targets is two tasks.
    /// </summary>
    public readonly record struct SceneTaskTrace(bool Started, int FileId, uint Tag, uint Caster, uint Target, float Frames, MotionEndReason Why)
    {
        /// <summary>The routine's four-character name.</summary>
        public string Routine => EventVm.FourCc(Tag);

        internal static SceneTaskTrace Ended(int fileId, uint tag, uint caster, uint target, MotionEndReason why) => new(false, fileId, tag, caster, target, 0, why);
    }
}

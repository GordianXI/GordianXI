// src/Gordian.Engine/Capture/CaptureTimeline.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Engine.Input;
using Gordian.Engine.Sessions;

namespace Gordian.Engine.Capture
{
    /// <summary>
    /// What one frame of the capture produced: the timeline row and, while the stamp is on, the stamp text the App draws
    /// as the frame's last pass.
    /// </summary>
    public readonly record struct CaptureFrameResult(CaptureRow Row, string? Stamp);

    /// <summary>
    /// The cutscene capture's per-frame collector for one character (<c>docs/events/capture-mode.md</c>): it watches the
    /// running event, its actors' motions, the scheduler tasks and actor effects, the event camera, scripted moves, fades
    /// and the dialog, runs the advance gate, presses for the player through the session's input, and builds one timeline
    /// row per presented frame.
    /// <para>
    /// The App calls it in the frame's order, which capture mode locks 1:1 with the game update: <see cref="BeforeTick"/>
    /// and <see cref="AfterTick"/> around the session's update (game tick thread), then <see cref="EndFrame"/> after the
    /// scene pass, when this frame's motion starts have happened (render thread, while the game tick waits for the next
    /// frame). Packets and actor effects from the network thread are queued and land in the next frame's row.
    /// </para>
    /// </summary>
    public sealed class CaptureTimeline : IDisposable
    {
        /// <summary>The event packets the timeline lists: 0x032-0x034 in (event starts), 0x05B / 0x05C out (ends and updates).</summary>
        public static bool IsEventPacket(bool inbound, ushort id) => inbound ? id is 0x032 or 0x033 or 0x034 : id is 0x05B or 0x05C;

        /// <summary>The motion one event actor's body plays, as the trace reported it.</summary>
        internal sealed class ActorMotion
        {
            /// <summary>The routine running on the body, or null.</summary>
            public string? Routine;

            /// <summary>The clip playing (and not finished), or null; whether it loops, its cycle, its last loop's end.</summary>
            public string? Clip;
            public bool Loops;
            public int CycleTicks;
            public int LastLoopEndTicks;

            /// <summary>The routine whose step <see cref="Clip"/> is, or null for the stance.</summary>
            public string? ClipParent;

            /// <summary>A routine step's clip that ended with nothing started since (the stance may carry it on).</summary>
            public string? EndedStepClip;

            /// <summary>
            /// The stance clip carries on the routine step that just ended on the same clip (the turn routines' idl? step, then
            /// the idle): it holds the gate no more than the step did. Retail's gate opens 20 ticks after the player's @tr0
            /// ends into its idle (event 3504, #969).
            /// </summary>
            public bool CarriesOn;
        }

        /// <summary>A scheduler task (a routine) or an actor effect started during the event; for an effect, how long it has run (60 Hz ticks).</summary>
        private sealed class RunningItem
        {
            public uint Entity;
            public string Routine = string.Empty;
            public double AgeTicks;
        }

        private readonly CaptureSettings _settings;
        private readonly EventDialogController _events;
        private readonly WorldState _world;
        private readonly LocalPlayerState _player;
        private readonly InputState _input;
        private readonly Func<InputProfile> _profile;
        private Action? _unhook;
        private readonly CaptureGate _gate = new();
        private readonly object _pendingLock = new();

        // Filled from other threads, drained by the frame (under _pendingLock).
        private readonly List<CapturePacket> _pendingPackets = new();
        private readonly List<(uint Entity, MotionTrace Trace)> _pendingTraces = new();
        private readonly List<ActorEffectRequest> _pendingEffects = new();

        // Filled on the game tick, drained by the frame (the frame runs while the tick waits).
        private readonly List<SceneTaskTrace> _taskTraces = new();
        private readonly List<CapturePacket> _framePackets = new();
        private int? _beganId;
        private (int Id, EventEndReason Why)? _ended;

        private readonly Dictionary<uint, WorldEntity> _actors = new();
        private readonly Dictionary<uint, ActorMotion> _motions = new();
        private readonly Dictionary<(int File, uint Tag, uint Caster, uint Target), RunningItem> _tasks = new();
        private readonly List<RunningItem> _effects = new();
        private readonly List<WorldEntity> _actorScratch = new();
        private EventScene? _tracedScene;

        // The press: the key the next frame's tick holds, and what it means.
        private GordianKey _plannedKey;
        private CapturePress? _plannedPress;
        private CapturePress? _pressThisFrame;
        private GordianKey _heldKey;
        private int _choiceTarget = -1;
        private int _choiceValue;

        /// <summary>
        /// A timeline over one character's parts: its event dialog, world and player, the input the presses go through and the
        /// input profile that names the keys.
        /// </summary>
        public CaptureTimeline(EventDialogController events, WorldState world, LocalPlayerState player, InputState input,
            Func<InputProfile> profile, CaptureSettings settings)
        {
            _events = events ?? throw new ArgumentNullException(nameof(events));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _player = player ?? throw new ArgumentNullException(nameof(player));
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            world.ActorEffectPosted += OnActorEffect;
            _events.EventBegan += OnEventBegan;
            _events.EventEnded += OnEventEnded;
        }

        /// <summary>A timeline for <paramref name="session"/>, its event packets included.</summary>
        public static CaptureTimeline For(CharacterSession session, CaptureSettings settings)
        {
            ArgumentNullException.ThrowIfNull(session);
            var timeline = new CaptureTimeline(session.Events, session.World, session.LocalPlayer, session.InputState,
                () => session.Locomotion.Profile, settings) { Session = session };
            session.NetworkManager.PacketInspected += timeline.OnPacket;
            timeline._unhook = () => session.NetworkManager.PacketInspected -= timeline.OnPacket;
            return timeline;
        }

        /// <summary>The session this timeline watches (<see cref="For"/>), or null.</summary>
        public CharacterSession? Session { get; private init; }

        /// <summary>The 60 Hz frames this frame's update advanced the game by (set by the App before the tick).</summary>
        public int StepFrames { get; set; } = GameFrameClock.MinStepFrames;

        #region Sources (other threads)

        /// <summary>
        /// A packet seen on the session (network thread): an event packet goes in the next frame's row. An outbound packet is
        /// logged more than once: by its module when it is queued (the payload alone, when the module logs on routing) and
        /// with every datagram that carries it, which repeats it until the server acknowledges it. A copy of one already
        /// listed (the same payload) is the same packet, not a new one.
        /// </summary>
        public void OnPacket(object? sender, PacketLogEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            bool inbound = entry.Direction == PacketDirection.Inbound;
            if (!IsEventPacket(inbound, entry.PacketId)) return;
            lock (_pendingLock)
            {
                if (!inbound)
                {
                    string payload = OutboundPayload(entry.RawBytes);
                    if (_recentOutbound.Contains(payload)) return;
                    _recentOutbound.Enqueue(payload);
                    if (_recentOutbound.Count > RecentOutboundKept) _recentOutbound.Dequeue();
                }
                _pendingPackets.Add(new CapturePacket(inbound, entry.PacketId));
            }
        }

        /// <summary>Outbound event packets remembered to recognise a resent copy.</summary>
        private const int RecentOutboundKept = 8;

        private readonly Queue<string> _recentOutbound = new();

        /// <summary>
        /// A logged outbound packet's payload, as text: a whole sub-packet (its header's size byte matching its length) loses
        /// its 4-byte header, which holds the sequence number each datagram rewrites; a payload logged alone stays as it is.
        /// </summary>
        internal static string OutboundPayload(byte[] raw)
        {
            ArgumentNullException.ThrowIfNull(raw);
            bool whole = raw.Length >= 4 && (raw[1] & 0xFE) * 2 == raw.Length;
            return whole ? Convert.ToHexString(raw, 4, raw.Length - 4) : Convert.ToHexString(raw);
        }

        private void OnActorEffect(ActorEffectRequest request)
        {
            lock (_pendingLock) _pendingEffects.Add(request);
        }

        private void OnEventBegan(EventScene scene, CutsceneEventInfo info)
        {
            _beganId = info.EventPara;
            if (_tracedScene != null) _tracedScene.TaskTrace = null;
            _tracedScene = scene;
            _tasks.Clear();
            _effects.Clear();
            scene.TaskTrace = trace => _taskTraces.Add(trace);
        }

        private void OnEventEnded(CutsceneEventInfo info, EventEndReason why)
        {
            _ended = (info.EventPara, why);
            if (_tracedScene != null) _tracedScene.TaskTrace = null;
            _tracedScene = null;
        }

        #endregion

        #region Frame

        /// <summary>
        /// Before the frame's game update: the press planned for this frame puts its key down on the session's input, the
        /// path a key the player presses in the viewport takes.
        /// </summary>
        public void BeforeTick()
        {
            _pressThisFrame = null;
            if (_plannedKey == GordianKey.None) return;
            _input.SetKeyDown(_plannedKey);
            _heldKey = _plannedKey;
            _pressThisFrame = _plannedPress;
            _plannedKey = GordianKey.None;
            _plannedPress = null;
        }

        /// <summary>
        /// After the frame's game update: the pressed key goes up (held for exactly one update), the frame's packets are
        /// taken, and the event's actors are brought under the motion trace (before the scene pass starts their motions).
        /// </summary>
        public void AfterTick()
        {
            if (_heldKey != GordianKey.None)
            {
                _input.SetKeyUp(_heldKey);
                _heldKey = GordianKey.None;
            }
            lock (_pendingLock)
            {
                _framePackets.AddRange(_pendingPackets);
                _pendingPackets.Clear();
            }
            SyncActors();
        }

        /// <summary>
        /// After the frame's scene pass: builds the row for frame <paramref name="frame"/> (counted from arming), runs the
        /// gate and plans the next frame's press. <paramref name="stamped"/> says whether the stamp is drawn on this frame.
        /// </summary>
        public CaptureFrameResult EndFrame(long frame, bool stamped)
        {
            int step = StepFrames;
            var starts = new List<CaptureStart>();
            var ends = new List<CaptureEnd>();
            var loops = new List<CaptureLoop>();
            DrainTraces(starts, ends, loops);
            DrainTasks(starts, ends);
            DrainEffects(starts, step);

            var scene = _events.RunningScene;
            var info = _events.RunningEvent;
            var presentation = _events.Presentation;
            double now = presentation.Clock();
            var moving = new List<uint>();
            foreach (var actor in _actors.Values)
            {
                if (_events.IsEventMoving(actor)) moving.Add(actor.ServerId);
            }
            bool cameraMoving = scene != null && presentation.IsCameraMovingAt(now);
            var fade = presentation.FadeAt(now);
            var dialog = _events.CaptureDialog;

            // A query being answered: from taking its answer (the cursor moving to it, its Confirm) until the menu closes, it
            // does not wait for an answer, whatever is left in the queue.
            if (dialog.State != CaptureDialogState.Choice)
            {
                _answering = false;
                _choiceTarget = -1;
                _pressWaiting = false;
            }

            // The gate, on the state this frame shows.
            var holds = scene != null ? CollectHolds(cameraMoving, moving, fade) : (IReadOnlyList<string>)Array.Empty<string>();
            var gate = _gate.Update(dialog.State, dialog.Message, holds, _settings.Mode, _settings.HoldFrames, _settings.ModeHoldFrames,
                _settings.HasChoice || _answering);
            // The press row keeps the gate it was pressed under, even when the press closed the prompt in this same frame.
            var rowGate = gate.Checked ? new CaptureGateRow(gate.State, gate.HeldBy) : _pressThisFrame != null ? _pressGate : null;

            var flags = CaptureStampFlags.None;
            if (rowGate is { State: CaptureGateState.Open }) flags |= CaptureStampFlags.Gate;
            if (gate.Pause) flags |= CaptureStampFlags.Choice;
            if (_pressThisFrame is { } pressed)
            {
                flags |= CaptureStampFlags.Advance;
                if (pressed.Forced) flags |= CaptureStampFlags.Forced;
                GordianLog.Info(LogCategories.Capture, $"Capture: pressed {(pressed.Kind == CapturePressKind.Choice ? "choice" : "advance")}{(pressed.Value is { } v ? $" {v}" : string.Empty)}{(pressed.Forced ? " (forced)" : string.Empty)} on frame {frame}.");
                // If the same prompt is still there a while later, the gate presses again.
                _gate.PressSent();
            }
            PlanPress(gate, dialog);

            long? clock = scene != null ? (long)Math.Round(scene.ClockFrames) : null;
            int? eventId = info?.EventPara;
            string? stamp = stamped ? CaptureStamp.Format(frame, eventId, clock, flags, starts) : null;
            var row = new CaptureRow
            {
                Frame = frame,
                StepFrames = step,
                Zone = _world.CurrentZoneId,
                Event = info != null && scene != null ? (info.EventPara, info.UniqueNo, clock ?? 0) : null,
                EventBegin = _beganId,
                EventEnd = _ended,
                Packets = _framePackets.Count > 0 ? _framePackets.ToArray() : Array.Empty<CapturePacket>(),
                Starts = starts,
                Ends = ends,
                Loops = loops,
                CameraMoving = scene != null ? cameraMoving : null,
                Moving = moving,
                Fade = fade,
                Dialog = scene != null ? (dialog.State, dialog.Message, dialog.Options) : null,
                Gate = rowGate,
                Press = _pressThisFrame,
                Pause = gate.Pause,
                Stamp = stamp,
            };
            if (gate.OpenedNow) GordianLog.Debug(LogCategories.Capture, $"Capture: gate open on frame {frame}.");
            _framePackets.Clear();
            _beganId = null;
            _ended = null;
            return new CaptureFrameResult(row, stamp);
        }

        #endregion

        #region Motions

        /// <summary>Puts the running event's actors under the motion trace and takes off those no longer in it.</summary>
        private void SyncActors()
        {
            _actorScratch.Clear();
            _events.CollectEventActors(_actorScratch);
            foreach (var entity in _actorScratch)
            {
                if (_actors.ContainsKey(entity.ServerId)) continue;
                uint id = entity.ServerId;
                IReadOnlyList<MotionTrace> snapshot;
                try
                {
                    snapshot = entity.Animation.AttachTrace(trace =>
                    {
                        lock (_pendingLock) _pendingTraces.Add((id, trace));
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or NullReferenceException)
                {
                    // Another viewport advanced the body mid-snapshot: try again on the next tick.
                    entity.Animation.DetachTrace();
                    GordianLog.Debug(LogCategories.Capture, $"Capture: tracing 0x{id:X8} waits a tick ({ex.GetType().Name}).");
                    continue;
                }
                _actors[id] = entity;
                var motion = new ActorMotion();
                foreach (var now in snapshot) Apply(motion, now);
                _motions[id] = motion;
            }
            if (_actors.Count == _actorScratch.Count) return;
            var gone = new List<uint>();
            foreach (var (id, entity) in _actors)
            {
                if (!_actorScratch.Contains(entity)) gone.Add(id);
            }
            foreach (uint id in gone)
            {
                _actors[id].Animation.DetachTrace();
                _actors.Remove(id);
                _motions.Remove(id);
            }
        }

        private void DrainTraces(List<CaptureStart> starts, List<CaptureEnd> ends, List<CaptureLoop> loops)
        {
            List<(uint Entity, MotionTrace Trace)> traces;
            lock (_pendingLock)
            {
                if (_pendingTraces.Count == 0) return;
                traces = new List<(uint, MotionTrace)>(_pendingTraces);
                _pendingTraces.Clear();
            }
            foreach (var (id, trace) in traces)
            {
                if (!_motions.TryGetValue(id, out var motion)) continue;
                Apply(motion, trace);
                var kind = trace.Part == MotionTracePart.Routine ? CaptureItemKind.Routine : CaptureItemKind.Clip;
                switch (trace.Kind)
                {
                    case MotionTraceKind.Started:
                        starts.Add(new CaptureStart(id, NameOf(id), kind, trace.Name, trace.Parent, trace.Loops, trace.LengthTicks, trace.BlendInTicks));
                        break;
                    case MotionTraceKind.Ended:
                        ends.Add(new CaptureEnd(id, kind, trace.Name, trace.Why));
                        break;
                    case MotionTraceKind.Looped:
                        loops.Add(new CaptureLoop(id, trace.Name, trace.Count));
                        break;
                }
            }
        }

        /// <summary>
        /// Whether the clip an actor plays holds the gate: one that plays once until it ends, a looping one under the loop
        /// rule, not a stance carrying on a routine's step on the same clip (<see cref="ActorMotion.CarriesOn"/>).
        /// </summary>
        internal static bool HoldsClip(ActorMotion motion) =>
            motion.Clip != null && !motion.CarriesOn
            && (!motion.Loops || !CaptureGate.IsLoopSettled(motion.CycleTicks, motion.LastLoopEndTicks));

        /// <summary>What an actor's body plays after <paramref name="trace"/> (a start of the snapshot included).</summary>
        internal static void Apply(ActorMotion motion, MotionTrace trace)
        {
            if (trace.Part == MotionTracePart.Routine)
            {
                if (trace.Kind == MotionTraceKind.Started) motion.Routine = trace.Name;
                else if (trace.Kind == MotionTraceKind.Ended && motion.Routine == trace.Name) motion.Routine = null;
                return;
            }
            switch (trace.Kind)
            {
                case MotionTraceKind.Started:
                    motion.CarriesOn = trace.Parent == null && motion.EndedStepClip == trace.Name;
                    motion.EndedStepClip = null;
                    motion.Clip = trace.Name;
                    motion.ClipParent = trace.Parent;
                    motion.Loops = trace.Loops;
                    motion.CycleTicks = trace.LengthTicks;
                    motion.LastLoopEndTicks = trace.LoopEndTicks;
                    break;
                case MotionTraceKind.Ended when motion.Clip == trace.Name:
                    motion.EndedStepClip = motion.ClipParent != null ? trace.Name : null;
                    motion.Clip = null;
                    break;
                case MotionTraceKind.Looped:
                    motion.LastLoopEndTicks = trace.LoopEndTicks;
                    break;
            }
        }

        #endregion

        #region Schedulers and effects

        private void DrainTasks(List<CaptureStart> starts, List<CaptureEnd> ends)
        {
            foreach (var trace in _taskTraces)
            {
                uint caster = trace.Caster != 0 ? trace.Caster : _player.ServerId;
                var key = (trace.FileId, trace.Tag, trace.Caster, trace.Target);
                if (trace.Started)
                {
                    _tasks[key] = new RunningItem { Entity = caster, Routine = trace.Routine };
                    starts.Add(new CaptureStart(caster, NameOf(caster), CaptureItemKind.Routine, trace.Routine, Length: (int)Math.Round(trace.Frames)));
                }
                else
                {
                    _tasks.Remove(key);
                    ends.Add(new CaptureEnd(caster, CaptureItemKind.Routine, trace.Routine, trace.Why));
                }
            }
            _taskTraces.Clear();
        }

        private void DrainEffects(List<CaptureStart> starts, int step)
        {
            for (int i = _effects.Count - 1; i >= 0; i--)
            {
                _effects[i].AgeTicks += step;
                // No end is known for an actor effect: it holds the gate for its first 2 s, then is forgotten.
                if (CaptureGate.IsEffectSettled(false, _effects[i].AgeTicks)) _effects.RemoveAt(i);
            }
            List<ActorEffectRequest> effects;
            lock (_pendingLock)
            {
                if (_pendingEffects.Count == 0) return;
                effects = new List<ActorEffectRequest>(_pendingEffects);
                _pendingEffects.Clear();
            }
            foreach (var effect in effects)
            {
                if (!_actors.ContainsKey(effect.ActorServerId) || string.IsNullOrEmpty(effect.Routine)) continue;
                _effects.Add(new RunningItem { Entity = effect.ActorServerId, Routine = effect.Routine });
                starts.Add(new CaptureStart(effect.ActorServerId, NameOf(effect.ActorServerId), CaptureItemKind.Effect, effect.Routine));
            }
        }

        #endregion

        #region Gate and press

        /// <summary>
        /// What holds the gate on this frame, in the spec's order: routines (asked for and not started, or running: the body's
        /// and the scheduler tasks), clips (one that plays once until it ends, a looping one under the loop rule), effects,
        /// then camera, moves and fades.
        /// </summary>
        private List<string> CollectHolds(bool cameraMoving, List<uint> moving, ScreenFade fade)
        {
            var holds = new List<string>();
            foreach (var (id, motion) in _motions)
            {
                if (_actors.TryGetValue(id, out var actor) && actor.Animation.PendingEventMotion is { } pending)
                    holds.Add($"routine pending {CaptureRow.Hex(id)} {pending}");
                if (motion.Routine != null) holds.Add($"routine {CaptureRow.Hex(id)} {motion.Routine}");
            }
            foreach (var task in _tasks.Values) holds.Add($"routine {CaptureRow.Hex(task.Entity)} {task.Routine}");
            foreach (var (id, motion) in _motions)
            {
                if (HoldsClip(motion)) holds.Add($"clip {CaptureRow.Hex(id)} {motion.Clip}");
            }
            foreach (var effect in _effects) holds.Add($"effect {CaptureRow.Hex(effect.Entity)} {effect.Routine}");
            if (cameraMoving) holds.Add("camera");
            foreach (uint id in moving) holds.Add($"moving {CaptureRow.Hex(id)}");
            if (fade != ScreenFade.None) holds.Add("fade");
            return holds;
        }

        /// <summary>
        /// Plans the next frame's key, one a frame: Confirm on a line when the gate asks for the press; on a query, the next
        /// answer is taken once the gate opens (on the prompt in <c>hold N</c> mode) and the cursor moves to its row during the
        /// hold, one key a frame; the press confirms once the cursor is on that row, waiting for it if it is not there yet.
        /// </summary>
        private void PlanPress(CaptureGateFrame gate, CaptureDialog dialog)
        {
            if (dialog.State == CaptureDialogState.Prompt)
            {
                if (gate.PressNext) PlanConfirm(gate, new CapturePress(CapturePressKind.Advance, null, gate.ForcedNext));
                return;
            }
            if (dialog.State != CaptureDialogState.Choice) return;
            var mode = _settings.Mode;
            if (!_answering && mode != CaptureAdvanceMode.Manual && (mode == CaptureAdvanceMode.Hold || gate.State == CaptureGateState.Open)
                && _settings.TakeChoice() is { } answer)
            {
                int rows = dialog.Options.Count;
                if (answer > rows)
                {
                    GordianLog.Warn(LogCategories.Capture, $"Capture: choice {answer} asked for, the query shows {rows} rows; row {rows} is taken.");
                    answer = rows;
                }
                _choiceTarget = answer - 1;
                _choiceValue = answer;
                _answering = true;
            }
            if (!_answering) return;
            if (gate.PressNext)
            {
                _pressWaiting = true;
                _pressWaitingForced = gate.ForcedNext;
            }
            if (dialog.CursorRow == _choiceTarget)
            {
                if (!_pressWaiting) return;
                _pressWaiting = false;
                PlanConfirm(gate, new CapturePress(CapturePressKind.Choice, _choiceValue, _pressWaitingForced));
                return;
            }
            if (dialog.CursorRow < _choiceTarget) Plan(InputAction.MenuDown, GordianKey.Down, null);
            else Plan(InputAction.MenuUp, GordianKey.Up, null);
        }

        /// <summary>The next frame presses Confirm for <paramref name="press"/>, under this frame's gate (which its row keeps).</summary>
        private void PlanConfirm(CaptureGateFrame gate, CapturePress press)
        {
            Plan(InputAction.Confirm, GordianKey.Enter, press);
            _pressGate = gate.Checked ? new CaptureGateRow(gate.State, gate.HeldBy) : null;
        }

        /// <summary>The gate the planned press is made under, for its row.</summary>
        private CaptureGateRow? _pressGate;

        /// <summary>Whether the gate asked for the press while the cursor was still moving to the answer, and if it was forced.</summary>
        private bool _pressWaiting;
        private bool _pressWaitingForced;

        /// <summary>Whether the open query's answer has been taken from the queue (until the menu closes).</summary>
        private bool _answering;

        /// <summary>The actions already warned about having no plain key.</summary>
        private readonly HashSet<InputAction> _warnedUnbound = new();

        /// <summary>The next frame holds the key the input profile binds to <paramref name="action"/> (its first plain key chord).</summary>
        private void Plan(InputAction action, GordianKey fallback, CapturePress? press)
        {
            var key = GordianKey.None;
            foreach (var chord in _profile().GetChords(action))
            {
                if (chord.Key != GordianKey.None && chord.Modifiers == InputModifiers.None)
                {
                    key = chord.Key;
                    break;
                }
            }
            if (key == GordianKey.None)
            {
                key = fallback;
                if (_warnedUnbound.Add(action))
                    GordianLog.Warn(LogCategories.Capture, $"Capture: no plain key is bound to {action}; pressing {fallback}, which the profile may not read as {action}.");
            }
            _plannedKey = key;
            _plannedPress = press;
        }

        #endregion

        private string NameOf(uint serverId) =>
            _actors.TryGetValue(serverId, out var actor) ? actor.Name
            : _world.TryGetByServerId(serverId, out var entity) ? entity.Name : string.Empty;

        /// <summary>Takes the trace off every actor and unhooks from the session.</summary>
        public void Dispose()
        {
            foreach (var actor in _actors.Values) actor.Animation.DetachTrace();
            _actors.Clear();
            _motions.Clear();
            if (_tracedScene != null) _tracedScene.TaskTrace = null;
            _unhook?.Invoke();
            _world.ActorEffectPosted -= OnActorEffect;
            _events.EventBegan -= OnEventBegan;
            _events.EventEnded -= OnEventEnded;
            if (_heldKey != GordianKey.None) _input.SetKeyUp(_heldKey);
        }
    }
}

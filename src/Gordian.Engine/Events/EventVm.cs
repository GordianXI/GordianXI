// src/Gordian.Engine/Events/EventVm.cs
using System;
using System.Buffers.Binary;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Engine.Events
{
    /// <summary>
    /// The talk subset of the retail event VM: runs one event of an <see cref="EventBlock"/> far enough to print
    /// its dialog, show its choice menus and answer the server (Tier 2 chunk 6). Control flow, the work-value
    /// arithmetic and bit opcodes, message and query opcodes, waits, the event update / end handshake and the
    /// control lock are interpreted, and so are the cutscene staging opcodes (#86) and the schedulers that carry the
    /// camera, fades and gestures (#165: 0x45 / 0x52 / 0x55, 0x2C / 0x5B / 0x66 / 0x50 / 0x53, 0x46); the other
    /// opcodes are stepped over by their documented length (<see cref="EventOpcodeTable"/>).
    /// <para>
    /// Opcode semantics referenced from XiEvents (https://github.com/atom0s/XiEvents, "Event VM Functions.md",
    /// "Event VM Structures.md" and "OpCodes/"): operands are 16-bit work references resolved by
    /// <c>getworkofs</c> (bit 15: the block's immediate data; 0-79: the event's locals; 4096+: the zone's shared
    /// work values; 0x7F00+: entity facts), jumps keep an 8-deep return stack, waits count 60 Hz frames, a message
    /// opcode holds the following 0x23 while its text is shown (a prompt message stays open for a time that grows with
    /// its length, or until the player confirms; retail auto-advances NPC talk this way), 0x24/0x25 open a query and store the
    /// choice in the zone's work value 0, 0x43 sends the update (0x05B mode 1) with work value 1 and waits for the
    /// server, 0x47 sends the position update (0x05C mode 1, a same-zone warp) the same way, 0xD4 opens a query with the
    /// zone map behind it (the map itself is not drawn yet), 0x9D reads the scripts' tables, and 0x00 / 0x21 end the event, after which the client sends 0x05B mode 0 with work value 1
    /// (0x40000000 when the player cancelled a query).
    /// </para>
    /// <para>
    /// Each entity taking part in an event has its own VM, and all of an event's VMs share one <see cref="EventScene"/>
    /// (#85). A VM holds 16 request stacks (XiEvents "Event VM Structures.md", <c>reqstack_t</c>): each is a program
    /// position with a priority (lower runs first, 255 = free), its own wait timer and the slot (<c>TagNum</c>) of
    /// the event it runs. The event's own stack starts at priority 16; every frame the VM runs its most urgent stack
    /// until it yields (XiEvent::EventIdle). 0x00 (and 0x1B with nothing to return to) frees the running stack; 0x21
    /// ends the whole event. The companion opcodes 0x27-0x29 queue a request on another entity's VM (XiEvent::ReqSet):
    /// that entity runs the event at <em>slot</em> n of its own offset table, not event id n (xi-tools
    /// <c>docs/events/retail-events.md</c>, "The one rule"); 0x28 then waits until the entity has started it, 0x29
    /// until it has finished it, and 0x2A waits until the entity has nothing queued at or above a priority.
    /// </para>
    /// </summary>
    public sealed partial class EventVm
    {
        /// <summary>The 0x05B end parameter of an event the player cancelled.</summary>
        public const uint CancelledEndParameter = 0x40000000;

        /// <summary>The priority of the event's own request stack at its start (XiEvent::XiEventInit).</summary>
        public const int StartPriority = 16;

        /// <summary>The priority of a free request stack.</summary>
        public const int FreePriority = 255;

        /// <summary>The number of request stacks of a VM.</summary>
        public const int RequestStackCount = 16;

        /// <summary>
        /// Runaway guard only: the home point script walks its zone tables in nested loops of tens of thousands of
        /// opcodes within one tick (retail runs them without a limit).
        /// </summary>
        private const int MaxStepsPerTick = 2_000_000;

        /// <summary>One request stack (XiEvents <c>reqstack_t</c>).</summary>
        private struct RequestStack
        {
            public int Priority;
            public int Pc;
            /// <summary>The goal of the stack's walk (0x1F / 0x5A), internal axes.</summary>
            public Vector3 MovePosition;
            /// <summary>Frames (1/60 s) left of a timed walk (0x31).</summary>
            public float MoveTime;
            public float WaitTime;
            /// <summary>
            /// The event clock (<see cref="EventScene.ClockFrames"/>) a 0x5B / 0x66 waiting for its motion resource may start
            /// at (0: none). A clock, not a countdown on the stack: the read goes on while a more urgent request runs.
            /// </summary>
            public double MotionReadDone;
            public int Slot;
            public byte RequestFlag;
            public uint Who;
        }

        private readonly byte[] _code;
        private readonly int[] _references;
        private readonly IReadOnlyList<ushort> _offsets;
        private readonly int[] _local = new int[80];
        private readonly int[] _jumpStack = new int[8];
        private readonly RequestStack[] _stacks = new RequestStack[RequestStackCount];
        private readonly EventWorkZone _zone;
        private readonly IEventVmHost _host;
        private int _jumpDepth;
        private int _runPos;
        private int _pc;
        private bool _retFlag;
        private float _frameDelay;
        private bool _queryOpen;
        private float _eventX, _eventY, _eventZ, _eventDir;
        /// <summary>Walk speed of 0x1F / 0x5A in yalms per second (retail <c>MainSpeed</c>; opcode 0x32 sets it).</summary>
        private float _mainSpeed = DefaultWalkSpeed;
        /// <summary>The script placed or turned the entity since the last publish (<see cref="PublishPose"/>).</summary>
        private bool _poseDirty;
        /// <summary>The script has placed the entity at least once: from then on the event owns its pose.</summary>
        private bool _posed;
        private bool _walkedThisRun;
        /// <summary>Whether the event position is a real place (the entity's, or one the script set), not the origin.</summary>
        private bool _positionKnown;
        private float _publishedSpeed;

        /// <summary>The walk speed when neither the entity nor the script gives one (yalms per second).</summary>
        public const float DefaultWalkSpeed = 4.0f;

        /// <summary>A VM that is its event's only entity (its own <see cref="EventScene"/> on the given work zone).</summary>
        public EventVm(EventBlock block, ushort eventId, EventWorkZone zone, IEventVmHost host, uint entityServerId, ushort entityIndex)
            : this(block, eventId, new EventScene(zone), host, entityServerId, entityIndex)
        {
        }

        /// <summary>The VM of one entity of an event; it joins <paramref name="scene"/>.</summary>
        public EventVm(EventBlock block, ushort eventId, EventScene scene, IEventVmHost host, uint entityServerId, ushort entityIndex)
        {
            ArgumentNullException.ThrowIfNull(block);
            Scene = scene ?? throw new ArgumentNullException(nameof(scene));
            _zone = scene.Zone;
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _code = block.Code;
            _offsets = block.Offsets;
            _references = new int[block.References.Count];
            for (int i = 0; i < _references.Length; i++) _references[i] = unchecked((int)block.References[i]);
            EntityServerId = entityServerId;
            EntityIndex = entityIndex;
            EventId = eventId;
            for (int i = 0; i < _stacks.Length; i++) FreeStack(i);
            // The event id, else the block's catch-all (XiEvent::XiEventInit). Only the start is used: an event's code
            // may jump or call past the next event's offset (actor blocks share code), so execution is bounded by the
            // block's code and the end opcodes, not by that offset.
            int slot = block.IndexOf(eventId);
            CarriesEvent = slot >= 0;
            if (slot < 0) slot = block.IndexOf(EventBlock.AnyEventId);
            if (slot >= 0)
            {
                _stacks[0] = new RequestStack { Priority = StartPriority, Pc = _offsets[slot], WaitTime = -1f, Slot = slot, Who = entityServerId };
                _pc = _offsets[slot];
            }
            // The event position starts where the entity stands (XiEvent::XiEventInit copies it from the entity).
            if (host.TryGetEntityPose(entityServerId, out var position, out float heading, out float speed))
            {
                (_eventX, _eventY, _eventZ, _eventDir) = (position.X, position.Y, position.Z, heading);
                _shownDir = heading;
                _positionKnown = true;
                if (speed > 0) _mainSpeed = speed;
            }
            scene.Add(this);
        }

        /// <summary>The event position (internal axes, Y = height) and heading (wire-convention radians) of this entity.</summary>
        public (Vector3 Position, float Heading) EventPosition => (new Vector3(_eventX, _eventY, _eventZ), _eventDir);

        /// <summary>Whether the script has placed or turned the entity (the event then owns its pose until it ends).</summary>
        public bool IsPosed => _posed;

        /// <summary>Moves the event position (a staging opcode of this or another entity's script).</summary>
        private void SetEventPosition(float x, float y, float z)
        {
            (_eventX, _eventY, _eventZ) = (x, y, z);
            _positionKnown = true;
            _poseDirty = true;
        }

        /// <summary>
        /// Which opcode turns the entity: the turns differ by opcode in retail (#969).
        /// </summary>
        private enum TurnOpcode
        {
            /// <summary>0x39 / 0x4B set a heading: not measured, timed as before #969.</summary>
            Heading,

            /// <summary>0x1E: the entity turns to face an actor itself.</summary>
            Face,

            /// <summary>0x4A: another actor's script turns the entity toward an actor.</summary>
            Toward,
        }

        /// <summary>
        /// The event turn, from retail captures on LandSandBoat (2026-12-09, #969): Southern San d'Oria event 3504 (Gondebaud
        /// turning to the player with 0x1E at nine angles, the player turned with 0x4A) and the Bastok Markets intro, event 7
        /// (0x1E and 0x4A on six NPCs and the player). Measured cases only:
        /// <list type="bullet">
        /// <item>A 0x1E or 0x4A turn starts one 30 fps frame (<see cref="TurnStartTicks"/>) after the opcode (Gondebaud on the
        /// script's first tick, the director, Gwill, the player in Bastok event 7), except the player's on the script's first
        /// tick, which starts on that tick (its @tr0 at c2 in event 3504, the script running a frame after the event begins:
        /// likely retail turning the player to the NPC talked to as the event begins). The drawn heading eases toward the new
        /// one (exponential, <see cref="TurnEaseRate"/> per second: the viewport's <c>EventPoseSmoother</c>).</item>
        /// <item>A 0x1E turn of more than <see cref="TurnRoutineRadians"/> plays the turner's turn routine, <c>@tl0</c> (heading
        /// decreasing) or <c>@tr0</c>: 45.0 degrees played none, 47.5 played it. Not on an NPC playing a gesture (Gwill's
        /// 149-degree 0x1E during <c>thk2</c>). A 0x4A turn plays it on the player only: Gwill, turned five times by 0x4A
        /// (61 to 101 degrees), played none; the player, turned by 0x4A in both events, did.</item>
        /// <item>The routine plays its length (the director's 138 ticks, Arawn's 258) unless 0x70 lets the script go
        /// (TurnCancel: Gondebaud's ends then) or a walk or gesture replaces it (Emrys's, 30 ticks, by his walk).</item>
        /// <item>After a 0x1E the entity is turning (Render.Flags3 bit 1, what 0x70 / 0x76 wait for) until the eased remaining
        /// angle is under <see cref="TurnDoneRadians"/>, and at least <see cref="TurnMinTicks"/> after the start: fitted to
        /// Gondebaud's nine turns, eight on the retail frame and the 47.5-degree one a frame late; the minimum rests on the
        /// 7-degree turn alone.</item>
        /// <item>Not measured, so timed as before #969: how long a 0x4A, 0x39 or 0x4B turn counts as turning
        /// (<see cref="OldTurnDoneRadians"/>, from the opcode), and 0x39 / 0x4B, which start at once and play no routine.</item>
        /// </list>
        /// </summary>
        private const float TurnEaseRate = 8f, TurnDoneRadians = 0.025f, TurnMinTicks = 16f;

        /// <summary>The remaining angle a turn not measured on retail counts as done at (the rule before #969).</summary>
        private const float OldTurnDoneRadians = 0.05f;

        /// <summary>Ticks from a 0x1E / 0x4A to the turn's start: one 30 fps frame (the player's on the script's first tick: none).</summary>
        private const float TurnStartTicks = 2f;

        /// <summary>The ticks one drawn frame of the turn covers at 30 fps: the ease has moved once on the start frame.</summary>
        private const float TurnFirstFrameTicks = 2f;

        /// <summary>The smallest turn that plays the turn routine <c>@tl0</c> / <c>@tr0</c> (45 degrees).</summary>
        private const float TurnRoutineRadians = MathF.PI / 4f;

        /// <summary>
        /// The body turn speed 0x59 sub 0 / 1 set for this entity (retail <c>TurnSpeed</c>), or 0 for the turn ease. Read as
        /// 4096ths of a turn per 60 Hz frame (provisional, #197): the scripts set 5 to 900, mostly 50 to 100, which at this
        /// unit turn a quarter turn in 10 to 20 frames, about what the ease takes.
        /// </summary>
        private int _turnSpeed;

        /// <summary>The heading last handed to the host (drawn until a pending turn starts).</summary>
        private float _shownDir;

        /// <summary>The heading of the turn asked for last (<see cref="SetEventHeading"/>).</summary>
        private float _turnDir;

        /// <summary>
        /// Turns the entity's event heading. A turn (<paramref name="turn"/> set; a placement passes null) keeps the entity
        /// turning for a while, which 0x76 / 0x70 wait for (retail's <c>Render.Flags3</c> bit 1); see
        /// <see cref="TurnEaseRate"/> for how each opcode times it. A turn speed 0x59 set times it at that speed, as before.
        /// </summary>
        private void SetEventHeading(float heading, TurnOpcode? turn)
        {
            if (turn is { } opcode && _positionKnown)
            {
                float delta = MathF.IEEERemainder(heading - _eventDir, 2f * MathF.PI);
                float size = MathF.Abs(delta);
                uint id = EntityServerId;
                bool player = id == 0 || id == Scene.PlayerServerId;
                if (_turnSpeed > 0 || opcode == TurnOpcode.Heading)
                {
                    // Not measured on retail: at once, with no routine, as before #969.
                    float old = _turnSpeed > 0
                        ? size / (_turnSpeed * (2f * MathF.PI / 4096f))
                        : size > OldTurnDoneRadians ? MathF.Log(size / OldTurnDoneRadians) / TurnEaseRate * 60f : 0f;
                    Scene.StartTurn(id, 0f, old);
                }
                else
                {
                    float start = player && Scene.IsFirstTick ? 0f : TurnStartTicks;
                    float ticks = opcode == TurnOpcode.Face
                        ? size > TurnDoneRadians ? MathF.Max(TurnMinTicks, MathF.Log(size / TurnDoneRadians) / TurnEaseRate * 60f - TurnFirstFrameTicks) : 0f
                        : size > OldTurnDoneRadians ? MathF.Max(0f, MathF.Log(size / OldTurnDoneRadians) / TurnEaseRate * 60f - start) : 0f;
                    bool routine = ticks > 0 && size > TurnRoutineRadians && (opcode == TurnOpcode.Face || player);
                    string name = delta < 0 ? "@tl0" : "@tr0";
                    // An entity playing an event gesture keeps it: no turn routine (Gwill's 0x1E during thk2).
                    // A turn of no angle is none; a delayed one too small to count as turning still waits for its start.
                    if (size < 1e-4f) Scene.StartTurn(id, 0f, 0f);
                    else Scene.StartTurn(id, start, MathF.Max(ticks, TurnTickFloor), !routine ? null : () =>
                    {
                        if (Scene.IsEntityActing(id)) return;
                        if (_host.PlayEntityMotion(id, EventMotionSource.Turn, 0, name, 0) > 0) Scene.SetTurnRoutine(id, name);
                    });
                }
                _turnDir = heading;
            }
            _eventDir = heading;
            _poseDirty = true;
        }

        /// <summary>The least turning time of a delayed turn, so it lasts until its start and its heading is drawn then.</summary>
        private const float TurnTickFloor = 0.01f;

        /// <summary>
        /// Radians per step of the angles 0x16 / 0x17 read: retail's 0.0015339355 is 6.283 / 4096 (the same rounded 2π as
        /// 0x47's heading), not 2π / 4096.
        /// </summary>
        private const double ScriptAngleRadians = 6.283 / 4096.0;

        /// <summary>A script heading (4096 steps per turn) in wire-convention radians, within [0, 2π).</summary>
        private static float ScriptHeading(int value)
        {
            float radians = (value & 0xFFF) * (2f * MathF.PI / 4096f);
            return radians < 0f ? radians + 2f * MathF.PI : radians;
        }

        /// <summary>Where the named actor stands: its event position when it takes part in the event, else the world's.</summary>
        private bool TryGetActorPosition(int lookup, out Vector3 position) => TryGetActorPose(lookup, out position, out _);

        /// <summary>Where the named actor stands and which way it faces: its event pose when it takes part in the event, else the world's.</summary>
        private bool TryGetActorPose(int lookup, out Vector3 position, out float heading)
        {
            var (serverId, _) = ResolveActor(lookup);
            position = default;
            heading = 0f;
            if (serverId == uint.MaxValue) return false;
            if (Scene.FindActor(serverId) is { } actor)
            {
                (position, heading) = actor.EventPosition;
                return true;
            }
            return _host.TryGetEntityPose(serverId == 0 ? Scene.PlayerServerId : serverId, out position, out heading, out _);
        }

        /// <summary>
        /// 0xAB, XiEvents OpCodes/0x00AB: sub-cases that set or clear one render flag of the event's own entity (0x1B / 0x1C
        /// of the actor at +2), kept on the entity without a known effect. Sub 4 first waits while the entity plays an event
        /// action (retail yields while <c>AnimationPlay</c> is set unless the entity is in an event status, which GordianXI
        /// does not model). The client-wide subs (0x09 / 0x0A, 0x0F / 0x10, the respawn value
        /// 0x11, the per-entity helpers 0x14-0x18) are stepped over; an unknown sub-case ends the request, as retail stalls
        /// on it.
        /// </summary>
        private void ExecRenderFlags()
        {
            byte sub = Code8(1);
            if (sub == 0x04 && Scene.IsEntityActing(EntityServerId))
            {
                _retFlag = true;
                return;
            }
            (EventRenderFlags Flag, bool Set) change = sub switch
            {
                0x01 or 0x02 => (EventRenderFlags.Flags0Bit1, sub == 0x01),
                0x03 or 0x04 => (EventRenderFlags.Flags0Bit2, sub == 0x03),
                0x05 or 0x06 => (EventRenderFlags.Flags0Bit3, sub == 0x05),
                0x07 or 0x08 => (EventRenderFlags.Flags2Bit1, sub == 0x08),
                0x0B or 0x0C => (EventRenderFlags.Flags0Bit6, sub == 0x0B),
                0x0D or 0x0E => (EventRenderFlags.Flags4Bit1, sub == 0x0D),
                0x12 or 0x13 => (EventRenderFlags.Flags2Bit24, sub == 0x12),
                0x19 or 0x1A or 0x1B or 0x1C => (EventRenderFlags.Flags7Bit19, sub is 0x19 or 0x1B),
                _ => (EventRenderFlags.None, false),
            };
            if (change.Flag != EventRenderFlags.None)
            {
                uint target = sub is 0x1B or 0x1C ? TaskActor(Code32(2)) : EntityServerId;
                if (target != uint.MaxValue) _host.SetEntityRenderFlag(target, change.Flag, change.Set);
            }
            else if (sub is not (0x00 or 0x09 or 0x0A or 0x0F or 0x10 or 0x11 or (>= 0x14 and <= 0x18)))
            {
                _host.OnSkippedOpcode(0xAB, _pc);
            }
            int length = EventOpcodeTable.GetLength(_code, _pc);
            if (length <= 0)
            {
                EndRequest();
                return;
            }
            _pc += length;
        }

        /// <summary>
        /// 0x7E <c>CodeCHOCOBO</c>: seats the actor at +2 on a mount for the event or takes it off (XiEvents OpCodes/0x007E,
        /// #1034). Sub 1 seats it on a chocobo (retail <c>StatusEvent</c> 5), sub 7 on the mount whose client id is the work
        /// value at +6 (<c>StatusEvent</c> 85, <c>MountId</c> = id + 1); subs 0, 5 and 8 clear the event's status, which
        /// gives the actor back the server's mount, or none. Sub 2 waits until the mount is attached; GordianXI loads it when
        /// it is drawn, so it passes. Subs 3 and 6 seat it on a chocobo of a colour and parts from work values whose order
        /// is not known and are stepped over; sub 4 does nothing in retail either. With the actor in the zone, every sub
        /// yields a frame; an actor that is not is passed over.
        /// </summary>
        private void ExecChocobo()
        {
            int length = EventOpcodeTable.GetLength(_code, _pc);
            if (length <= 0)
            {
                // Retail gives an unknown sub no length and would run it forever; end it now.
                _host.OnSkippedOpcode(0x7E, _pc);
                EndRequest();
                return;
            }
            byte sub = Code8(1);
            uint actor = TaskActor(Code32(2));
            if (actor != uint.MaxValue)
            {
                switch (sub)
                {
                    case 0 or 5 or 8:
                        _host.SetEntityMount(actor, null);
                        break;
                    case 1:
                        _host.SetEntityMount(actor, new MountAppearance(MountKind.Chocobo, 0));
                        break;
                    case 7:
                        _host.SetEntityMount(actor, MountAppearance.FromWire(MountAppearance.StatusMount, (byte)(GetWork(6) + 1)));
                        break;
                    case 3 or 6:
                        _host.OnSkippedOpcode(0x7E, _pc);
                        break;
                }
                _retFlag = true;
            }
            _pc += length;
        }

        /// <summary>
        /// 0xB6: changes the look of the event's own entity for the event (XiEvents OpCodes/0x00B6, #704). Sub 0x01 sets
        /// its race, 0x00 and 0x02-0x0A one look field (0x00 and 0x02 both the hair, then head to ranged), 0x0B the race
        /// and the fields hair to sub from nine work values, 0x0F its model size (the value / 100), 0x0D / 0x0E a chocobo's
        /// look (<see cref="ChocoboLookChange"/>, #716). Every case yields once. The other subs are stepped over: 0x0C (entity
        /// type 7 and an unknown look field), 0x10 (waits on a flag of the player's), 0x11 (an unknown actor call), 0x12-0x15
        /// (<c>Render.Flags2</c> bit 4).
        /// </summary>
        private void ExecLook()
        {
            byte sub = Code8(1);
            switch (sub)
            {
                case 0x00:
                    _host.SetEntityAppearance(EntityServerId, new EventAppearanceChange(null, 0, new[] { GetWork(2) }));
                    break;
                case 0x01:
                    _host.SetEntityAppearance(EntityServerId, new EventAppearanceChange(GetWork(2), 0, Array.Empty<int>()));
                    break;
                case >= 0x02 and <= 0x0A:
                    _host.SetEntityAppearance(EntityServerId, new EventAppearanceChange(null, sub - 2, new[] { GetWork(2) }));
                    break;
                case 0x0B:
                {
                    var fields = new int[EventAppearanceChange.SlotCount - 1];
                    for (int i = 0; i < fields.Length; i++) fields[i] = GetWork(4 + 2 * i);
                    _host.SetEntityAppearance(EntityServerId, new EventAppearanceChange(GetWork(2), 0, fields));
                    break;
                }
                case 0x0D:
                case 0x0E:
                    _host.SetEntityAppearance(EntityServerId, ChocoboLookChange(withLegs: sub == 0x0E));
                    break;
                case 0x0F:
                    _host.SetEntityModelSize(EntityServerId, GetWork(2));
                    break;
                default:
                    _host.OnSkippedOpcode(0xB6, _pc);
                    break;
            }
            int length = EventOpcodeTable.GetLength(_code, _pc);
            if (length <= 0)
            {
                EndRequest();
                return;
            }
            _pc += length;
            _retFlag = true;
        }

        /// <summary>
        /// 0xB6 sub 0x0D / 0x0E (#716): <c>B6 0D flag:work colour:work body:work head:work feet:work hands:work</c>, and
        /// 0x0E with <c>legs:work</c> after them. The race becomes colour + 32 (a chocobo, <see cref="MountModels.ChocoboRaceFirst"/>),
        /// the five look fields take their values, and hair (the face), legs (on 0x0D), main, sub and ranged are cleared. On
        /// a chocobo, hands is its tail and legs its armour (<see cref="MountModels.ChocoboLook"/>). The flag operand sets
        /// <c>Render.Flags0</c> bit 30 when it is 3, 4 or 8 and clears bits 30 and 31 otherwise; what the bit does is not
        /// known, so it is not kept (Southern San d'Oria 0x010E6122 passes 8, 0x010E616F 0). Event VM opcode referenced from XiEvents
        /// (https://github.com/atom0s/XiEvents, OpCodes/0x00B6).
        /// </summary>
        private EventAppearanceChange ChocoboLookChange(bool withLegs)
        {
            int race = GetWork(4) + MountModels.ChocoboRaceFirst;
            // Retail's look fields from hair: hair, head, body, hands, legs, feet, main, sub, ranged.
            var fields = new int[EventAppearanceChange.SlotCount];
            fields[2] = GetWork(6);
            fields[1] = GetWork(8);
            fields[5] = GetWork(10);
            fields[3] = GetWork(12);
            if (withLegs) fields[4] = GetWork(14);
            return new EventAppearanceChange(race, 0, fields);
        }

        /// <summary>0x59 sub 0 / 1: an entity's body turn speed, for its event turns here and for its drawing.</summary>
        private void SetTurnSpeed(uint serverId, int speed)
        {
            if (Scene.FindActor(serverId) is { } actor) actor._turnSpeed = speed;
            _host.SetEntityTurnSpeed(serverId, speed);
        }

        // The fade of 0x6C, kept per VM as retail keeps it in the VM's ExtData (FadeFlag, NowAlpha, EndAlpha, OfsAlpha,
        // AlphaTime).
        private bool _fading;
        private float _fadeAlpha, _fadeStep, _fadeFrames;
        private int _fadeEnd;

        /// <summary>
        /// 0x6C (CodeTRANSPAR), XiEvents OpCodes/0x006C: <c>6C actor:u32 alpha:work frames:work</c> fades the actor's colour
        /// alpha (0x80 = opaque) to <c>alpha</c> over <c>frames</c> 60 Hz frames (0 taken as 1). The first call takes the
        /// actor's alpha and runs the opcode again at once; each later call takes the frame delay off the time left, steps the
        /// alpha and yields, and once the time is below zero sets the target and goes on. An actor that is missing or has no
        /// model goes on at once. The decompiled pseudo code writes the target alpha on every step and leaves the stepped value
        /// unused; read here as the stepped value, so the fade is gradual.
        /// </summary>
        private void ExecTransparency()
        {
            uint actor = TaskActor(Code32(1));
            if (actor == uint.MaxValue || !_host.TryGetEntityAlpha(actor, out int alpha))
            {
                _fading = false;
                _pc += 9;
                return;
            }
            if (!_fading)
            {
                _fadeEnd = GetWork(5);
                _fadeFrames = GetWork(7);
                if (_fadeFrames == 0f) _fadeFrames = 1f;
                _fadeAlpha = alpha;
                _fadeStep = (_fadeEnd - _fadeAlpha) / _fadeFrames;
                _fading = true;
                return;
            }
            _fadeFrames -= _frameDelay;
            if (_fadeFrames < 0f)
            {
                _host.SetEntityAlpha(actor, _fadeEnd);
                _fading = false;
                _pc += 9;
                return;
            }
            _fadeAlpha += _frameDelay * _fadeStep;
            _host.SetEntityAlpha(actor, (int)MathF.Round(_fadeAlpha));
            _retFlag = true;
        }

        /// <summary>
        /// 0x1F (CodeMOVE) and 0x5A (CodeMOVE2), XiEvents OpCodes/0x001F and 0x005A. Sub-case 0 stores the goal (x, y,
        /// height operands) in the running stack; sub-case 1 walks the event position toward it at the walk speed, turning
        /// the entity to face its way, yielding each frame until it arrives. 0x1F walks on the ground (the height moves toward the
        /// goal's with the walk and is drawn on the floor below), 0x5A moves in all three axes.
        /// </summary>
        private void ExecMove(bool freeFlight)
        {
            byte mode = Code8(1);
            ref var stack = ref _stacks[_runPos];
            if (mode == 0)
            {
                stack.MovePosition = new Vector3(GetWork(2) * 0.001f, GetWork(6) * 0.001f, GetWork(4) * 0.001f);
                _pc += 8;
                return;
            }
            if (mode != 1)
            {
                _host.OnSkippedOpcode(_code[_pc], _pc);
                _pc += 2;
                return;
            }
            var goal = stack.MovePosition;
            if (!_positionKnown)
            {
                // Nowhere to walk from (the entity never arrived and the script did not place it): be at the goal.
                SetEventPosition(goal.X, goal.Y, goal.Z);
                _pc += 2;
                _retFlag = true;
                return;
            }
            float dx = goal.X - _eventX, dy = goal.Y - _eventY, dz = goal.Z - _eventZ;
            float distance = freeFlight ? MathF.Sqrt(dx * dx + dy * dy + dz * dz) : MathF.Sqrt(dx * dx + dz * dz);
            float step = _mainSpeed * _frameDelay / 60f;
            if (dx * dx + dz * dz > 1e-8f) _eventDir = WorldEntity.HeadingOf(dx, dz);
            // A tick that counts no time (the script's first, #989) walks no distance; only a speed of 0 or less arrives at once.
            if (_mainSpeed > 0f && distance > step)
            {
                // The height moves with the walk (a ground walk's goal height is often not the floor's: the Southern
                // San d'Oria knights walk from height -2 to a goal at 0; taken at once it sank them into the floor).
                _eventX += dx / distance * step;
                _eventZ += dz / distance * step;
                _eventY += dy / distance * step;
                _walkedThisRun = true;
            }
            else
            {
                (_eventX, _eventY, _eventZ) = (goal.X, goal.Y, goal.Z);
                _pc += 2;
            }
            _poseDirty = true;
            _retFlag = true;
        }

        /// <summary>
        /// Hands the entity's event pose to the host when the script changed it, or when a walk started or stopped
        /// (retail draws an event entity at its <c>EventPos</c>, XiAtelBuff::CopyAllPosEvent).
        /// </summary>
        private void PublishPose()
        {
            float speed = _walkedThisRun ? _mainSpeed : 0f;
            _walkedThisRun = false;
            if (!_poseDirty && (!_posed || speed == _publishedSpeed)) return;
            // A turn not started yet keeps the old heading drawn, and the pose is handed over again once it starts.
            bool pending = _eventDir == _turnDir && Scene.IsTurnPending(EntityServerId);
            _poseDirty = pending;
            _posed = true;
            _publishedSpeed = speed;
            if (!pending) _shownDir = _eventDir;
            _host.SetEntityPose(EntityServerId, new Vector3(_eventX, _eventY, _eventZ), _shownDir, speed);
        }

        /// <summary>The event this VM takes part in.</summary>
        public EventScene Scene { get; }

        public ushort EventId { get; }

        /// <summary>The entity the event belongs to (the NPC talked to, or the player for zone events).</summary>
        public uint EntityServerId { get; }
        public ushort EntityIndex { get; }

        /// <summary>Whether the block carries the event id itself, not only the catch-all.</summary>
        public bool CarriesEvent { get; }

        /// <summary>Whether any request stack of this VM still has work.</summary>
        public bool HasRequests
        {
            get
            {
                foreach (var stack in _stacks)
                {
                    if (stack.Priority != FreePriority) return true;
                }
                return false;
            }
        }

        /// <summary>Whether this VM has nothing left to run, or the event ended; the client then sends 0x05B mode 0.</summary>
        public bool IsFinished => Scene.IsEnded || !HasRequests;

        /// <summary>Whether the player cancelled a query, which ends the event with <see cref="CancelledEndParameter"/>.</summary>
        public bool IsCancelled => Scene.IsCancelled;

        /// <summary>Whether a printed message is still open (the player's confirm closes it early).</summary>
        public bool IsWaitingForConfirm => Scene.IsWaitingForConfirm;

        /// <summary>The value the end packet reports.</summary>
        public uint EndParameter => Scene.EndParameter;

        /// <summary>Current byte-code position, for diagnostics.</summary>
        public int ProgramCounter => _pc;

        /// <summary>Called before every opcode with its position and code (tests and tracing); null when unused.</summary>
        public Action<int, byte>? Trace { get; set; }

        /// <summary>The event's local work values (diagnostics).</summary>
        public IReadOnlyList<int> Locals => _local;

        /// <summary>The player confirmed the open message: the event goes on at its next tick.</summary>
        public void Confirm() => Scene.Confirm();

        /// <summary>Stops the event where it is (a server cancel, or a zone change).</summary>
        public void Abort(bool cancelled) => Scene.End(cancelled);

        /// <summary>
        /// Runs one frame of this VM's event (its <see cref="Scene"/>, which ticks every entity of the event): until
        /// each yields (a wait, a prompt, a query, a server round trip) or ends.
        /// </summary>
        public void Tick(TimeSpan elapsed) => Scene.Tick(elapsed);

        /// <summary>
        /// Runs this VM's most urgent request stack until it yields (XiEvent::EventIdle); called by the scene once a
        /// frame with the frames since the last one.
        /// </summary>
        internal void Run(float frameDelay)
        {
            if (Scene.IsEnded) return;
            int priority = FreePriority;
            for (int i = 0; i < _stacks.Length; i++)
            {
                if (_stacks[i].Priority <= priority)
                {
                    priority = _stacks[i].Priority;
                    _runPos = i;
                }
            }
            if (priority == FreePriority)
            {
                PublishPose(); // another entity's script may have placed this one
                return;
            }
            _frameDelay = frameDelay;
            _pc = _stacks[_runPos].Pc;
            _retFlag = false;
            int steps = 0;
            while (!_retFlag)
            {
                if (++steps > MaxStepsPerTick)
                {
                    _host.OnSkippedOpcode(0xFF, _pc);
                    EndRequest();
                    break;
                }
                if (_pc < 0 || _pc >= _code.Length)
                {
                    EndRequest();
                    break;
                }
                Step();
            }
            if (_stacks[_runPos].Priority != FreePriority) _stacks[_runPos].Pc = _pc;
            PublishPose();
        }

        /// <summary>Frees the running request stack (opcode 0x00; 0x1B with an empty return stack).</summary>
        private void EndRequest()
        {
            FreeStack(_runPos);
            _retFlag = true;
            if (!HasRequests) CloseQuery();
        }

        private void FreeStack(int index) =>
            _stacks[index] = new RequestStack { Priority = FreePriority, Pc = 0, WaitTime = -1f, Slot = 0, Who = 0 };

        /// <summary>Ends the whole event (0x21, a cancelled query).</summary>
        private void EndEvent(bool cancelled)
        {
            Scene.End(cancelled);
            _retFlag = true;
        }

        /// <summary>Closes this VM's query if one is open (the event or its last request ended).</summary>
        internal void CloseQuery()
        {
            if (!_queryOpen) return;
            _queryOpen = false;
            _host.CloseQuery();
        }

        #region Requests

        /// <summary>
        /// Queues the event at <paramref name="slot"/> of this VM's offset table at <paramref name="priority"/>
        /// (XiEvent::ReqSet): 0 when that slot is already queued or running, 1 when queued, 2 when no stack is free,
        /// -1 for a slot the block does not have.
        /// </summary>
        private int RequestSet(int slot, int priority, uint who)
        {
            if (slot < 0 || slot >= _offsets.Count) return -1;
            int free = -1;
            for (int i = 0; i < _stacks.Length; i++)
            {
                if (_stacks[i].Priority == FreePriority) free = i;
                else if (_stacks[i].Slot == slot) return 0;
            }
            if (free < 0) return 2;
            _stacks[free] = new RequestStack { Priority = priority, Pc = _offsets[slot], WaitTime = -1f, Slot = slot, Who = who };
            return 1;
        }

        /// <summary>
        /// Where the event at <paramref name="slot"/> stands on this VM (XiEvent::GetReqStatus): 0 while it is the
        /// running stack, 1 while it waits in another stack, -1 once no stack holds it.
        /// </summary>
        private int RequestStatus(int slot)
        {
            if (_stacks[_runPos].Priority != FreePriority && _stacks[_runPos].Slot == slot) return 0;
            foreach (var stack in _stacks)
            {
                if (stack.Priority != FreePriority && stack.Slot == slot) return 1;
            }
            return -1;
        }

        /// <summary>Whether every stack of this VM is less urgent than <paramref name="priority"/> (XiEvent::GetReqLevel).</summary>
        private bool IsFreeAt(int priority)
        {
            foreach (var stack in _stacks)
            {
                if (stack.Priority <= priority) return false;
            }
            return true;
        }

        /// <summary>The VM of the entity an actor operand names, when it takes part in the event.</summary>
        private EventVm? RequestTarget(int lookup)
        {
            var (serverId, _) = ResolveActor(lookup);
            return Scene.FindActor(serverId);
        }

        /// <summary>
        /// 0x27 (CodeREQ), 0x28 (CodeREQSW) and 0x29 (CodeREQEW): <c>op priority actor:u32 slot</c>. Queue the event at
        /// <c>slot</c> on the actor; 0x27 goes on at once (retrying while the actor has no free stack), 0x28 waits
        /// until the actor has started it and 0x29 until the actor has finished it. The waits are kept in the running
        /// stack's request flag (1 = queued, 2 = started). Referenced from XiEvents OpCodes 0x0027-0x0029; the
        /// decompiled status tests read inverted against the opcodes' names (start wait / end wait) and would never
        /// release an end wait, so the waits here follow the names. What the decompile does show is kept: 0x29 leaves the
        /// queued state only by setting the started flag and yielding, so it goes on one frame after the request is gone, never
        /// on the frame it first sees it gone (#970: event 3504 starts each gesture after a line, and shows each line after a
        /// gesture, 2 ticks later in retail than GordianXI did).
        /// </summary>
        private void ExecRequest(byte op)
        {
            int priority = Code8(1);
            int slot = Code8(6);
            var target = RequestTarget(Code32(2));
            ref var stack = ref _stacks[_runPos];
            if (op == 0x27 || stack.RequestFlag == 0)
            {
                int result = target?.RequestSet(slot, priority, EntityServerId) ?? -1;
                if (result == 2)
                {
                    _retFlag = true; // no free stack yet: ask again next frame
                    return;
                }
                if (op != 0x27 && result == 1)
                {
                    stack.RequestFlag = 1;
                    _retFlag = true;
                    return;
                }
                stack.RequestFlag = 0;
                _pc += 7;
                return;
            }
            int status = target?.RequestStatus(slot) ?? -1;
            if (stack.RequestFlag == 1)
            {
                if (status == 1)
                {
                    _retFlag = true; // still queued behind the actor's more urgent work
                    return;
                }
                if (op == 0x29)
                {
                    // Running or already gone: started, and this frame yields either way.
                    stack.RequestFlag = 2;
                    _retFlag = true;
                    return;
                }
            }
            else if (status != -1)
            {
                _retFlag = true; // 0x29: the actor is still running it
                return;
            }
            stack.RequestFlag = 0;
            _pc += 7;
        }

        /// <summary>
        /// 0x2A: <c>op priority actor:u32</c>, waits until the actor has no request at or above the priority
        /// (XiEvents OpCodes/0x002A, XiEvent::GetReqLevel); an actor outside the event does not hold it.
        /// </summary>
        private void ExecRequestLevelWait()
        {
            var target = RequestTarget(Code32(2));
            if (target != null && !target.IsFreeAt(Code8(1)))
            {
                _retFlag = true;
                return;
            }
            _pc += 6;
        }

        #endregion

        private ushort Code16(int offset) =>
            _pc + offset + 1 < _code.Length ? BinaryPrimitives.ReadUInt16LittleEndian(_code.AsSpan(_pc + offset, 2)) : (ushort)0;

        private int Code32(int offset) =>
            _pc + offset + 3 < _code.Length ? BinaryPrimitives.ReadInt32LittleEndian(_code.AsSpan(_pc + offset, 4)) : 0;

        private byte Code8(int offset) => _pc + offset < _code.Length ? _code[_pc + offset] : (byte)0;

        /// <summary>Resolves a work reference read at <paramref name="offset"/> (XiEvents' <c>getworkofs</c>).</summary>
        private int GetWork(int offset, int shift = 0) => ResolveKey(Code16(offset) + shift, _references);

        /// <summary>A 16-bit work reference read at an absolute position of a block's code (a table entry).</summary>
        private static int KeyAt(byte[] code, int position) =>
            position >= 0 && position + 1 < code.Length ? BinaryPrimitives.ReadUInt16LittleEndian(code.AsSpan(position, 2)) : 0;

        /// <summary>The value a work reference key names, with the given immediate data for bit-15 keys.</summary>
        private int ResolveKey(int key, int[] references)
        {
            if ((key & 0x8000) != 0)
            {
                int index = key & 0x7FFF;
                return index < references.Length ? references[index] : 0;
            }
            if (key < 2048) return key < _local.Length ? _local[key] : 0;
            // 2048-4095 name nothing (XiEvents getworkofs): 0, as retail reads it.
            if (key < 4352) return key >= 4096 && key - 4096 < _zone.Zone.Length ? _zone.Zone[key - 4096] : 0;
            if (key < 4608) return key - 4352 < _zone.Memorize.Length ? _zone.Memorize[key - 4352] : 0;
            if (key < 6144) return key - 5888 >= 0 && key - 5888 < _zone.Zone1700.Length ? _zone.Zone1700[key - 5888] : 0;
            if (key < 0x7F80)
            {
                return key switch
                {
                    0x7F00 => (int)(_eventX * 1000f),
                    0x7F01 => (int)(_eventY * 1000f),
                    0x7F02 => (int)(_eventZ * 1000f),
                    0x7F03 => (int)(_eventDir * 4096f / (2f * MathF.PI)),
                    >= 0x7F06 and <= 0x7F0B => _host.GetEntityValue(EntityServerId, key - 0x7F00),
                    _ => 0,
                };
            }
            if (key >= 0x7FFF) return 0;
            return _host.GetEntityValue(0, key - 0x7F80);
        }

        /// <summary>The event VM's party slots: 0 the player, 1-5 the rest of the party, 6-17 the alliance's other parties.</summary>
        internal const int PartySlots = 18;

        /// <summary>
        /// 0xC2, the party's Mog Houses (#509; XiEvents OpCodes/0x00C2, which reads the party state for "valid party members
        /// that can be visited"). <c>C2 01 dest</c> stores a mask with bit n set for each party slot n (1-17) whose member has
        /// opened their Mog House (S2C 0x0DD <c>MoghouseFlg</c>); the visit NPCs' scripts XOR it with 0xFFFFFFFE to show
        /// "Visit the Mog House of a party member." and those members' names under "Whose Mog House will you visit?".
        /// <c>C2 02 slot dest</c> stores the member's character id when their house is open, else 0: the script ends the event
        /// with it, and LandSandBoat's <c>visitNpcOnEventFinish</c> takes the option as the host's character id. Any other sub
        /// steps 2.
        /// </summary>
        private void ExecPartyMogHouses()
        {
            switch (Code8(1))
            {
                case 1:
                {
                    int mask = 0;
                    for (int slot = 1; slot < PartySlots; slot++)
                    {
                        if (OpenMogHouseOf(slot) != 0) mask |= 1 << slot;
                    }
                    SetWork(2, mask);
                    _pc += 4;
                    return;
                }
                case 2:
                    SetWork(4, unchecked((int)OpenMogHouseOf(GetWork(2))));
                    _pc += 6;
                    return;
                default:
                    _host.OnSkippedOpcode(0xC2, _pc);
                    _pc += 2;
                    return;
            }
        }

        /// <summary>The character id of the party slot's member when their Mog House is open, else 0.</summary>
        private uint OpenMogHouseOf(int slot)
        {
            if (slot <= 0 || slot >= PartySlots) return 0;
            if (!_host.TryGetPartyMember(slot / 6, slot % 6, out uint serverId, out _) || serverId == 0) return 0;
            return _host.IsPartyMemberMogHouseOpen(serverId) ? serverId : 0;
        }

        /// <summary>Writes a work reference read at <paramref name="offset"/> (XiEvents' <c>setworkofs</c>).</summary>
        private void SetWork(int offset, int value, int shift = 0) => StoreKey(Code16(offset) + shift, value);

        private void StoreKey(int key, int value)
        {
            if ((key & 0x8000) != 0) return;
            if (key < 2048)
            {
                if (key < _local.Length) _local[key] = value;
            }
            else if (key < 4352)
            {
                if (key >= 4096 && key - 4096 < _zone.Zone.Length) _zone.Zone[key - 4096] = value;
            }
            else if (key < 4608)
            {
                if (key - 4352 < _zone.Memorize.Length) _zone.Memorize[key - 4352] = value;
            }
            else if (key < 6144)
            {
                if (key - 5888 >= 0 && key - 5888 < _zone.Zone1700.Length) _zone.Zone1700[key - 5888] = value;
            }
            else if (key >= 0x7F00 && key <= 0x7F03)
            {
                switch (key)
                {
                    case 0x7F00: _eventX = value * 0.001f; break;
                    case 0x7F01: _eventY = value * 0.001f; break;
                    case 0x7F02: _eventZ = value * 0.001f; break;
                    default: _eventDir = value * 6.283f * 0.00024414062f; break;
                }
            }
        }

        /// <summary>
        /// The entity an actor operand names (XiEvents' <c>GetActorIndex</c>): the player's hard-coded numbers, the
        /// party and alliance members by slot, the event's own entity (0x7FFFFFF8 and any value without a zone prefix),
        /// or an NPC server id.
        /// </summary>
        private (uint ServerId, ushort Index) ResolveActor(int lookup)
        {
            uint value = unchecked((uint)lookup);
            switch (value)
            {
                case 0x7FFFFFC0:
                case 0x7FFFFFF0:
                case 0x7FFFFFF9:
                    return (0, 0); // the local player (server id 0 = "the player" for the host)
                case 0x7FFFFFF8:
                    return (EntityServerId, EntityIndex);
            }
            if (TryGetPartySlot(value, out int party, out int slot))
            {
                return _host.TryGetPartyMember(party, slot, out uint serverId, out ushort index) ? (serverId, index) : (uint.MaxValue, (ushort)0);
            }
            if ((value & 0xFF000000) != 0) return (value, (ushort)(value & 0xFFF));
            return (EntityServerId, EntityIndex);
        }

        /// <summary>
        /// The party slot an actor code names (XiEvents "Event VM Functions.md", GetActorNum / GetActorIndex):
        /// 0x7FFFFFC1-C5 and 0x7FFFFFF1-F5 are the other members of the player's party (slots 1-5), 0x7FFFFFC6-CB
        /// and 0x7FFFFFCC-D1 the members of alliance parties 1 and 2 (slots 0-5).
        /// </summary>
        public static bool TryGetPartySlot(uint code, out int party, out int slot)
        {
            (party, slot) = code switch
            {
                >= 0x7FFFFFC1 and <= 0x7FFFFFC5 => (0, (int)(code - 0x7FFFFFC0)),
                >= 0x7FFFFFC6 and <= 0x7FFFFFCB => (1, (int)(code - 0x7FFFFFC6)),
                >= 0x7FFFFFCC and <= 0x7FFFFFD1 => (2, (int)(code - 0x7FFFFFCC)),
                >= 0x7FFFFFF1 and <= 0x7FFFFFF5 => (0, (int)(code - 0x7FFFFFF0)),
                _ => (-1, -1),
            };
            return party >= 0;
        }

        private static int BitMask(int from, int to)
        {
            int mask = 0;
            for (int x = 0; x < 32; x++)
            {
                mask = (int)((uint)mask >> 1);
                if (from <= x && to >= x) mask |= unchecked((int)0x80000000);
            }
            return mask;
        }

        private void Step()
        {
            byte op = _code[_pc];
            Trace?.Invoke(_pc, op);
            switch (op)
            {
                case 0x00:
                    EndRequest();
                    return;
                case 0x01:
                    _pc = Code16(1);
                    return;
                case 0x02:
                    ExecIf();
                    return;
                case 0x03: SetWork(1, GetWork(3)); _pc += 5; return;
                case 0x04: _pc += 3; return;
                case 0x05: SetWork(1, 1); _pc += 3; return;
                case 0x06: SetWork(1, 0); _pc += 3; return;
                case 0x07: SetWork(1, GetWork(1) + GetWork(3)); _pc += 5; return;
                case 0x08: SetWork(1, GetWork(1) - GetWork(3)); _pc += 5; return;
                case 0x09: SetWork(1, GetWork(1) | (1 << (GetWork(3) & 31))); _pc += 5; return;
                case 0x0A: SetWork(1, GetWork(1) & ~(1 << (GetWork(3) & 31))); _pc += 5; return;
                case 0x0B: SetWork(1, GetWork(1) + 1); _pc += 3; return;
                case 0x0C: SetWork(1, GetWork(1) - 1); _pc += 3; return;
                case 0x0D: SetWork(1, GetWork(1) & GetWork(3)); _pc += 5; return;
                case 0x0E: SetWork(1, GetWork(1) | GetWork(3)); _pc += 5; return;
                case 0x0F: SetWork(1, GetWork(1) ^ GetWork(3)); _pc += 5; return;
                case 0x10: SetWork(1, GetWork(1) << (GetWork(3) & 31)); _pc += 5; return;
                case 0x11: SetWork(1, GetWork(1) >> (GetWork(3) & 31)); _pc += 5; return;
                case 0x12: SetWork(1, Random.Shared.Next()); _pc += 3; return;
                case 0x13:
                {
                    int bound = GetWork(3) + 1;
                    SetWork(1, bound > 0 ? Random.Shared.Next(bound) : bound);
                    _pc += 5;
                    return;
                }
                case 0x14: SetWork(1, GetWork(1) * GetWork(3)); _pc += 5; return;
                case 0x15:
                {
                    int a = GetWork(1), b = GetWork(3);
                    SetWork(1, a != 0 && b != 0 ? a / b : 0);
                    _pc += 5;
                    return;
                }
                case 0x16:
                    // -r sin(angle) and r cos(angle), the angle in 4096 steps to a turn (XiEvents OpCodes/0x0016, 0x0017):
                    // the scripts' offset of a radius along a heading. The result is cut toward zero into the work value.
                    SetWork(1, (int)(-GetWork(5) * Math.Sin(GetWork(3) * ScriptAngleRadians)));
                    _pc += 7;
                    return;
                case 0x17:
                    SetWork(1, (int)(GetWork(5) * Math.Cos(GetWork(3) * ScriptAngleRadians)));
                    _pc += 7;
                    return;
                case 0x18:
                    // atan2(-a, b) scaled by 4096 / pi (XiEvents OpCodes/0x0018): 8192 steps to a turn, not the 4096 of
                    // 0x16 / 0x17, kept as written; no retail script runs it (every corpus hit is table data).
                    SetWork(1, (int)(Math.Atan2(-GetWork(3), GetWork(5)) * 4096.0 / Math.PI));
                    _pc += 7;
                    return;
                case 0x19:
                {
                    int a = GetWork(1), b = GetWork(3);
                    SetWork(1, b);
                    SetWork(3, a);
                    _pc += 5;
                    return;
                }
                case 0x1A:
                    if (_jumpDepth >= _jumpStack.Length)
                    {
                        _retFlag = true;
                        return;
                    }
                    _jumpStack[_jumpDepth++] = _pc + 3;
                    _pc = Code16(1);
                    return;
                case 0x1B:
                    if (_jumpDepth > 0) _pc = _jumpStack[--_jumpDepth];
                    else EndRequest();
                    return;
                case 0x1C:
                {
                    ref float wait = ref _stacks[_runPos].WaitTime;
                    if (wait < 0f) wait = GetWork(1);
                    wait -= _frameDelay;
                    _retFlag = true;
                    if (wait < 0f) _pc += 3;
                    return;
                }
                case 0x1D:
                    PrintMessage(GetWork(1), EventSpeaker.Entity, EntityServerId, EntityIndex);
                    _pc += 3;
                    return;
                case 0x20:
                    _host.SetControlLock(Code8(1) != 0);
                    _pc += 2;
                    return;
                case 0x21:
                    EndEvent(false);
                    return;
                case 0x23:
                    // A message the player cancelled where the event allows it ends the event as cancelled (#413).
                    if (Scene.IsMessageCancelled) EndEvent(true);
                    else if (Scene.IsMessageHeld) _retFlag = true;
                    else _pc++;
                    return;
                case 0x2E:
                case 0x42:
                    // Allows (0x2E) or forbids (0x42) cutting the event short with Cancel on a message (#413).
                    Scene.MessageCancelAllowed = op == 0x2E;
                    _pc++;
                    return;
                case 0x24:
                    OpenQuery(1);
                    _pc += 7;
                    return;
                case 0xD4:
                    // The map opcode (XiEvents OpCodes/0x00D4): sub-cases 0 (the zone's map behind the list) and 2 open a
                    // query like 0x24 with the operands one byte on; 1, 3, 4 and 5 give an option of the next query its
                    // place on the map (#168).
                    switch (Code8(1))
                    {
                        case 0:
                        case 2:
                            if (!_queryOpen && Code8(1) == 0) _host.OpenQueryMap();
                            OpenQuery(2);
                            _pc += 8;
                            return;
                        case 1:
                            _host.SetQueryMapEntry(GetWork(2), new EventQueryMapEntry(1, (ushort)GetWork(4), (ushort)GetWork(6), 0, 0, 0));
                            _pc += 8;
                            return;
                        case 3:
                            _host.SetQueryMapEntry(GetWork(2), new EventQueryMapEntry(3, (ushort)GetWork(4), 0, 0, 0, 0));
                            _pc += 6;
                            return;
                        case 4:
                        case 5:
                            _host.SetQueryMapEntry(GetWork(2), new EventQueryMapEntry(Code8(1), (ushort)GetWork(4), 0, GetWork(6), GetWork(8), GetWork(10)));
                            _pc += 12;
                            return;
                        default:
                            _host.OnSkippedOpcode(op, _pc);
                            EndRequest();
                            return;
                    }
                case 0x25:
                case 0x7F:
                    ExecQueryWait(op == 0x25);
                    return;
                case 0x26:
                    EndRequest(); // yields forever in retail; nothing more of the dialog would show
                    return;
                case 0x27:
                case 0x28:
                case 0x29:
                    ExecRequest(op);
                    return;
                case 0x2A:
                    ExecRequestLevelWait();
                    return;
                case 0x2B:
                {
                    var (id, index) = ResolveActor(Code32(1));
                    PrintMessage(GetWork(5), EventSpeaker.Entity, id, index);
                    _pc += 7;
                    return;
                }
                case 0x3C:
                case 0x3D:
                {
                    int bit = GetWork(3);
                    if ((bit >> 5) < GetWork(5))
                    {
                        int word = GetWork(1, bit >> 5);
                        int flag = 1 << (bit & 0x1F);
                        SetWork(1, op == 0x3C ? word | flag : word & ~flag, bit >> 5);
                    }
                    _pc += 7;
                    return;
                }
                case 0x3E:
                {
                    int bit = GetWork(3);
                    if ((GetWork(1, bit >> 5) & (1 << (bit & 0x1F))) != 0) _pc += 7;
                    else _pc = Code16(5);
                    return;
                }
                case 0x3F:
                {
                    int a = GetWork(3), b = GetWork(5);
                    SetWork(1, a != 0 && b != 0 ? a % b : 0);
                    _pc += 7;
                    return;
                }
                case 0x40:
                {
                    int from = GetWork(1), to = GetWork(3);
                    int mask = BitMask(from, to);
                    int cleared = ~mask & GetWork(5);
                    int value = GetWork(7);
                    SetWork(5, cleared | (mask & (value << (from & 31))));
                    _pc += 9;
                    return;
                }
                case 0x41:
                {
                    int from = GetWork(1), to = GetWork(3);
                    int mask = BitMask(from, to);
                    SetWork(7, (int)((uint)(mask & GetWork(5)) >> (from & 31)));
                    _pc += 9;
                    return;
                }
                case 0x43:
                    if (Code8(1) == 1)
                    {
                        // Wait for the server's answer to the update (0x052 mode 1).
                        if (!_host.ReceivePending) _pc += 2;
                        _retFlag = true;
                        return;
                    }
                    if (Code8(1) != 0)
                    {
                        // Sub-cases 0x80/0x81 appear in the home point scripts; XiEvents' notes do not describe them.
                        _host.OnSkippedOpcode(op, _pc);
                        _pc += 2;
                        return;
                    }
                    _host.SendEventUpdate(unchecked((uint)_zone.EndParameter));
                    _pc += 2;
                    return;
                case 0x47:
                    if (Code8(1) == 1)
                    {
                        if (!_host.ReceivePending) _pc += 2;
                        _retFlag = true;
                        return;
                    }
                    if (Code8(1) != 0)
                    {
                        _host.OnSkippedOpcode(op, _pc);
                        _pc += 2;
                        return;
                    }
                    // The operands are x, z, y (the scripts' position order, as 0x36) and the heading.
                    _host.SendEventUpdateXzy(unchecked((uint)_zone.EndParameter), GetWork(2) * 0.001f, GetWork(6) * 0.001f, GetWork(4) * 0.001f,
                        GetWork(8) * 6.283f * 0.00024414062f);
                    _pc += 10;
                    return;
                case 0x36:
                    // Operands x, y, height (the scripts' order); internal Y is the height.
                    SetEventPosition(GetWork(1) * 0.001f, GetWork(5) * 0.001f, GetWork(3) * 0.001f);
                    _pc += 7;
                    return;
                case 0x37:
                    SetEventPosition(GetWork(1) * 0.001f, GetWork(5) * 0.001f, GetWork(3) * 0.001f);
                    SetEventHeading(ScriptHeading(GetWork(7)), turn: null);
                    _pc += 9;
                    return;
                case 0xBA:
                {
                    // Another entity's event position and heading: actor, x, y, height, heading (XiEvents OpCodes/0x00BA).
                    var target = RequestTarget(Code32(1));
                    if (target != null)
                    {
                        target.SetEventPosition(GetWork(5) * 0.001f, GetWork(9) * 0.001f, GetWork(7) * 0.001f);
                        target.SetEventHeading(ScriptHeading(GetWork(11)), turn: null);
                    }
                    _pc += 13;
                    return;
                }
                case 0x1F:
                case 0x5A:
                    ExecMove(op == 0x5A);
                    return;
                case 0x31 when Code8(1) <= 1:
                    // CodeSMOVE (XiEvents OpCodes/0x0031): sub 0 stores the goal (x, y, height, as 0x1F) and a move time,
                    // sub 1 walks there at the main speed in three axes, facing the goal, kept on the floor (VCalibrate;
                    // the renderer grounds event actors). Lower Delkfutt's Tower's event 38 walks Wolfgang out of the shot
                    // with it after "Sir, yes sir!" before placing him (0x37) off screen (#459 round 4); stepped over, he
                    // vanished there. The move time bounds the walk: Wolfgang's is 120 and his goal 7.3 m away at 1.3 m/s,
                    // but retail (Zone184_CS36-39.mp4, 2:51-2:53) shows him walk for about 2 s before the cut, then walk
                    // into the hallway (his next 0x37 / 0x1F) in the next shot. So the time counts frames (1/60 s, the
                    // frame delay's unit) and, run out, ends the walk where it stands and goes on (*inferred*: XiEvents'
                    // reading scales it by 0.001 and leaves the opcode waiting; walked to the goal, he was still walking
                    // into the hallway when the next shot placed him and walked him in again, #459 round 5).
                    if (Code8(1) == 0)
                    {
                        _stacks[_runPos].MovePosition = new Vector3(GetWork(2) * 0.001f, GetWork(6) * 0.001f, GetWork(4) * 0.001f);
                        _stacks[_runPos].MoveTime = GetWork(8);
                        _pc += 10;
                        return;
                    }
                    if (_stacks[_runPos].MoveTime <= 0f)
                    {
                        _pc += 2;
                        _poseDirty = true;
                        _retFlag = true;
                        return;
                    }
                    _stacks[_runPos].MoveTime -= _frameDelay;
                    ExecMove(freeFlight: true);
                    return;
                case 0x32:
                    _mainSpeed = GetWork(1) * 0.1f;
                    _pc += 3;
                    return;
                case 0x3A:
                {
                    // The actor's heading in 4096 steps to a turn, as the 0x7F03 fact (XiEvents OpCodes/0x003A); 0 for an
                    // actor that is not in the zone, unchanged for a code that names nobody.
                    if (ResolveActor(Code32(1)).ServerId != uint.MaxValue)
                    {
                        SetWork(5, TryGetActorPose(Code32(1), out _, out float heading) ? (int)(heading * 4096f / (2f * MathF.PI)) : 0);
                    }
                    _pc += 7;
                    return;
                }
                case 0x3B:
                {
                    // The actor's position in thousandths of a yalm, the scripts' order x, y, height (XiEvents
                    // OpCodes/0x003B): the event position of an actor in the event, else its world position; the scripts
                    // add 0x16 / 0x17 offsets to it to stand actors around one another (Lower Jeuno event 70).
                    if (ResolveActor(Code32(1)).ServerId != uint.MaxValue)
                    {
                        TryGetActorPose(Code32(1), out var at, out _);
                        SetWork(5, (int)(at.X * 1000f));
                        SetWork(7, (int)(at.Z * 1000f));
                        SetWork(9, (int)(at.Y * 1000f));
                    }
                    _pc += 11;
                    return;
                }
                case 0x39:
                    SetEventHeading(ScriptHeading(GetWork(1)), TurnOpcode.Heading);
                    _pc += 3;
                    return;
                case 0x1E:
                {
                    // Face the named actor and look at it (XiEvents OpCodes/0x001E: lookatone with speech frame 6).
                    if (TryGetActorPosition(Code32(1), out var at))
                    {
                        SetEventHeading(WorldEntity.HeadingOf(at.X - _eventX, at.Z - _eventZ), TurnOpcode.Face);
                        LookAt(EntityServerId, TaskActor(Code32(1)), 6);
                    }
                    _pc += 5;
                    return;
                }
                case 0x4A:
                {
                    // The first actor turns to face the second (XiEvents OpCodes/0x004A, CodeDTURA).
                    var turner = RequestTarget(Code32(1));
                    if (turner != null && TryGetActorPosition(Code32(5), out var at))
                    {
                        var (from, _) = turner.EventPosition;
                        turner.SetEventHeading(WorldEntity.HeadingOf(at.X - from.X, at.Z - from.Z), TurnOpcode.Toward);
                        LookAt(TaskActor(Code32(1)), TaskActor(Code32(5)), 6);
                    }
                    _pc += 9;
                    return;
                }
                case 0x4B:
                {
                    // An actor's heading (only actors in the event: retail turns others directly, not done here).
                    RequestTarget(Code32(1))?.SetEventHeading(ScriptHeading(GetWork(5)), TurnOpcode.Heading);
                    _pc += 7;
                    return;
                }
                case 0x22:
                    _host.SetEntityHidden(EntityServerId, (Code8(1) & 1) != 0);
                    _pc += 2;
                    return;
                case 0x67:
                    // The event message mode and no compass (XiEvents OpCodes/0x0067, PresetEventMessageMode with two
                    // work values): the HUD steps aside and the event's lines show on the screen, not in the log.
                    _host.SetEventMessageMode(true, GetWork(1), GetWork(3));
                    _pc += 5;
                    return;
                case 0x68:
                    _host.SetEventMessageMode(false, 0, 0);
                    _pc++;
                    return;
                case 0x77:
                {
                    // Stop the clock at an hour and / or set the weather; 255 leaves either as it is (OpCodes/0x0077).
                    int hour = GetWork(1), weather = GetWork(3);
                    _host.LockEnvironment(hour == 255 ? -1 : hour, weather == 255 ? -1 : weather);
                    _pc += 5;
                    return;
                }
                case 0x78:
                    _host.UnlockEnvironment();
                    _pc++;
                    return;
                case 0x75:
                    ExecLoadRoom();
                    return;
                case 0xA6:
                    ExecSubMapNumber();
                    return;
                case 0x8C:
                    ExecRecipe();
                    return;
                case 0x71:
                    ExecInputWindow();
                    return;
                case 0xB4 when Code8(1) is 0x06 or 0x0A or 0x0B or 0x0C:
                    ExecEventTimer();
                    return;
                case 0xB4 when Code8(1) is 0x00 or 0x01 or 0x13:
                    ExecWorkStringCopy();
                    return;
                case 0xC3:
                    ExecNameSlot();
                    return;
                case 0x93:
                    // 0x93 (XiEvents OpCodes/0x0093, 93 item:work): opens the item window on the item, closes it for 0 (#1033).
                    _host.ShowItemInfo(unchecked((ushort)GetWork(1)));
                    _pc += 3;
                    return;
                case 0x5C:
                case 0x5D:
                case 0x69:
                case 0x6A:
                case 0x9A:
                    ExecSound(op);
                    return;
                case 0x72:
                    ExecWeatherForecast();
                    return;
                case 0x34:
                case 0x35:
                    ExecOpenZone(op == 0x34);
                    return;
                case 0x4E:
                {
                    var (serverId, _) = ResolveActor(Code32(2));
                    if (serverId != uint.MaxValue) _host.SetEntityHidden(serverId == 0 ? Scene.PlayerServerId : serverId, (Code8(1) & 1) != 0);
                    _pc += 6;
                    return;
                }
                case 0x44:
                    if (_host.EntityExists(unchecked((uint)GetWork(1)))) _pc += 5;
                    else _pc = Code16(3);
                    return;
                case 0x46:
                    // The event camera (XiEvents OpCodes/0x0046, CodeDEFCAMERA): 1 takes the camera from the player, 0
                    // gives it back (ending every camera task), 2 reads whether the player has it.
                    switch (Code8(1))
                    {
                        case 0:
                            Scene.IsCameraHeld = false;
                            _host.SetEventCamera(false);
                            break;
                        case 1:
                            Scene.IsCameraHeld = true;
                            _host.SetEventCamera(true);
                            break;
                        case 2:
                            SetWork(2, Scene.IsCameraHeld ? 0 : 1);
                            _pc += 4;
                            return;
                    }
                    _pc += 2;
                    return;
                case 0x45:
                    ExecStartTask(EventSceneResource.GetFileId(GetWork(1)));
                    return;
                case 0x52:
                case 0xA1:
                    // 0xA1 sits in the 0x62 family's stop place but calls 0x52's helper with 0x52's base 30704 (XiEvents
                    // OpCodes/0x00A1), so it stops a main scene task, remapped like 0x52. No retail script uses it.
                    ExecEndTask(EventSceneResource.GetFileId(GetWork(1)));
                    return;
                case 0x55:
                    ExecWaitTask(EventSceneResource.GetFileId(GetWork(1)));
                    return;
                case 0x2D:
                    ExecZoneScheduler(ZoneSchedulerAction.Start);
                    return;
                case 0x51:
                    ExecZoneScheduler(ZoneSchedulerAction.Stop);
                    return;
                case 0x54:
                    ExecZoneScheduler(ZoneSchedulerAction.Wait);
                    return;
                case 0x60 when Code8(1) == 2:
                {
                    // A zone routine with no actors (XiEvents OpCodes/0x0060: XiZone::SetAction with null actors), e.g.
                    // the i0on-i3on lamps of six zones; its length is kept under actors 0 / 0 for a 0x54 that names none.
                    uint tag = unchecked((uint)Code32(2));
                    int frames = _host.StartZoneScheduler(FourCc(tag), 0, 0);
                    Scene.AddTask(Scene.NewTaskId(), ZoneSchedulerFileId, tag, 0, 0, frames);
                    _pc += 6;
                    return;
                }
                case 0x9F or 0x62 or 0xBB or 0xC5 or 0xCD or 0xD0 or 0xD5:
                    // The same scheduler on the other scene ranges, file base + the work value without 0x45's remapping
                    // (XiEvents OpCodes/0x009F, 0x0062, 0x00BB, 0x00C5, 0x00CD, 0x00D0, 0x00D5): the effect and screen
                    // routines, such as Port Jeuno 324's flash and blink (0x9F) and its sparkles on the player (0xCD).
                    ExecStartTask(EventSceneResource.GetBandFileId(op, GetWork(1)));
                    return;
                case 0x7D:
                    // A scene task on the local player from the rank-up range (XiEvents OpCodes/0x007D: file 5112 + p, tag
                    // main, the player as both actors): the "RANK 8" banner after a nation's rank-up line (#1032).
                    StartTask(EventSceneResource.GetBandFileId(op, GetWork(1)), MainTag, Scene.PlayerServerId, Scene.PlayerServerId);
                    _pc += 3;
                    return;
                case 0x73:
                    ExecMagicTask();
                    return;
                case 0xAD:
                    ExecItemTask();
                    return;
                case 0xA3 or 0xBD or 0xC7 or 0xCF or 0xD2 or 0xD7:
                    ExecEndTask(EventSceneResource.GetBandFileId(op, GetWork(1)));
                    return;
                case 0xA2 or 0xA0 or 0xBC or 0xC6 or 0xCE or 0xD1 or 0xD6:
                    ExecWaitTask(EventSceneResource.GetBandFileId(op, GetWork(1)));
                    return;
                case 0x2C:
                    ExecEntityMotion(EventMotionSource.Own, 0, 1);
                    _pc += 13;
                    return;
                case 0x5B:
                case 0x66:
                {
                    var source = op == 0x5B ? EventMotionSource.Bank : EventMotionSource.Package;
                    int resource = op == 0x5B ? EventMotionBank.MotionBankFileId(GetWork(1)) : GetWork(1);
                    // Both yield a frame after starting the motion (RetFlag = 1), and every frame before it while the motion
                    // resource is still being read.
                    _retFlag = true;
                    if (!MotionResourceRead(source, resource, 3)) return;
                    ExecEntityMotion(source, resource, 3);
                    _pc += 15;
                    return;
                }
                case 0x5F:
                    ExecMotionDispatch();
                    return;
                case 0x50:
                    if (TryTaskActors(Code32(1), Code32(5), out uint stopped, out _))
                    {
                        uint tag = unchecked((uint)Code32(9));
                        Scene.EndEntityAction(stopped, tag);
                        _host.StopEntityMotion(stopped, FourCc(tag));
                    }
                    _pc += 13;
                    return;
                case 0x53:
                    if (TryTaskActors(Code32(1), Code32(5), out uint waited, out _) && Scene.IsEntityActionPlaying(waited, unchecked((uint)Code32(9))))
                    {
                        _retFlag = true;
                        return;
                    }
                    _pc += 13;
                    return;
                case 0x59 when Code8(1) == 0:
                    // The body turn speed of the event's own entity from the work value at +2 (XiEvents OpCodes/0x0059,
                    // TurnSpeed); sub 1 is the same for the actor at +2 from the work value at +6.
                    SetTurnSpeed(EntityServerId, GetWork(2));
                    _pc += 4;
                    return;
                case 0x59 when Code8(1) == 1:
                    if (TaskActor(Code32(2)) is var bodyTurner && bodyTurner != uint.MaxValue) SetTurnSpeed(bodyTurner, GetWork(6));
                    _pc += 8;
                    return;
                case 0x59 when Code8(1) == 4:
                    // The walk speed of this VM's own walks (0x1F / 0x5A), the work value at +6 in tenths of a yalm per
                    // second, as 0x32 (XiEvents OpCodes/0x0059: retail sets the running VM's MainSpeed and only checks that
                    // the actor at +2 has a model). The scripts agree: each sub 4 is followed by a walk of the VM's own
                    // entity, also when it names another actor (Wajaom Woodlands actor 0x01033243 names three in turn).
                    if (TaskActor(Code32(2)) != uint.MaxValue) _mainSpeed = GetWork(6) * 0.1f;
                    _pc += 8;
                    return;
                case 0x59 when Code8(1) == 6:
                    // Waits while the actor at +2 plays an emote (XiEvents OpCodes/0x0059: IsMovingAction on its emote).
                    if (TaskActor(Code32(2)) is var emoter && emoter != uint.MaxValue && Scene.IsEntityActionPlaying(emoter, EmoteTag))
                    {
                        _retFlag = true;
                        return;
                    }
                    _pc += 6;
                    return;
                case 0x6C:
                    ExecTransparency();
                    return;
                case 0x59 when Code8(1) is 2 or 3:
                    // The head turn speed (XiEvents OpCodes/0x0059: sub 2 sets TurnSpeedHead of the event's own entity from
                    // the work value at +2, sub 3 of the actor at +2 from the work value at +6). Sub 5 is below; subs 7 / 8
                    // (a movement flag) are stepped over.
                    if (Code8(1) == 2) _host.SetEntityHeadTurnSpeed(EntityServerId, GetWork(2));
                    else if (TaskActor(Code32(2)) is var turner && turner != uint.MaxValue) _host.SetEntityHeadTurnSpeed(turner, GetWork(6));
                    _pc += Code8(1) == 2 ? 4 : 8;
                    return;
                case 0x59 when Code8(1) == 5:
                    // Render.Flags0 bit 21 of the actor at +2 from the literal byte at +6 (XiEvents OpCodes/0x0059): the
                    // event keeps the height it places the actor at (Port Jeuno 324's marker in the sky).
                    if (TaskActor(Code32(2)) is var floating && floating != uint.MaxValue) _host.SetEntityKeepsHeight(floating, (Code8(6) & 1) != 0);
                    _pc += 7;
                    return;
                case 0x33:
                    // The same bit of the event's own entity from the byte at +1 (XiEvents OpCodes/0x0033).
                    _host.SetEntityKeepsHeight(EntityServerId, (Code8(1) & 1) != 0);
                    _pc += 2;
                    return;
                case 0x92:
                    // Render.Flags3 bit 16 of the actor at +2 from the byte at +1 (XiEvents OpCodes/0x0092): no name plate.
                    // Port Jeuno 324 sets it on every NPC it places and on Joachim, not on the player, and retail draws only
                    // the player's plate there (#191).
                    if (TaskActor(Code32(2)) is var nameless && nameless != uint.MaxValue) _host.SetEntityHidesName(nameless, (Code8(1) & 1) != 0);
                    _pc += 6;
                    return;
                case 0x94:
                    // Render.Flags3 bit 17 of the actor at +2 from the byte at +1 (XiEvents OpCodes/0x0094). Kept, effect unknown:
                    // Port Jeuno 324 sets it on the player too, whose name plate stays.
                    if (TaskActor(Code32(2)) is var flagged && flagged != uint.MaxValue) _host.SetEntityRenderFlag(flagged, EventRenderFlags.Flags3Bit17, (Code8(1) & 1) != 0);
                    _pc += 6;
                    return;
                case 0xC0:
                    // Render.Flags3 bit 12 of the event's own entity from a work value's low bit (XiEvents OpCodes/0x00C0). Kept,
                    // effect unknown.
                    _host.SetEntityRenderFlag(EntityServerId, EventRenderFlags.Flags3Bit12, (GetWork(1) & 1) != 0);
                    _pc += 3;
                    return;
                case 0x81:
                    // The blink switch of the actor at +2: any non-zero byte at +1 turns it on, zero off (XiEvents OpCodes/0x0081).
                    if (TaskActor(Code32(2)) is var blinker && blinker != uint.MaxValue) _host.SetEntityRenderFlag(blinker, EventRenderFlags.NoBlink, Code8(1) == 0);
                    _pc += 6;
                    return;
                case 0x90:
                    // Sets the event hide flag of the event's own entity, and Render.Flags1 bit 12, which makes retail ask the
                    // server for the entity again when the next event starts (XiEvents OpCodes/0x0090; not needed here, the
                    // controller asks for missing participants itself).
                    _host.SetEntityHidden(EntityServerId, true);
                    _pc++;
                    return;
                case 0xAB:
                    ExecRenderFlags();
                    return;
                case 0xB6:
                    ExecLook();
                    return;
                case 0x7E:
                    ExecChocobo();
                    return;
                case 0x4C:
                case 0x4D:
                    // Open (8) or close (9) the event's own entity as a door, unless its Render.Flags0 bit 2 (0xAB sub 3)
                    // is set (XiEvents OpCodes/0x004C, 0x004D: StatusEvent).
                    if (_host.TryGetEntityRenderFlags(EntityServerId, out var doorFlags) && (doorFlags & EventRenderFlags.Flags0Bit2) == 0)
                        _host.SetEntityEventStatus(EntityServerId, op == 0x4C ? (byte)8 : (byte)9);
                    _pc++;
                    return;
                case 0x5E:
                    // Stop the event entity's action and return it to idle (XiEvents OpCodes/0x005E: KillLastAction, then the
                    // idle motion named by the operand); the idle name is not used, the entity's own idle plays.
                    ResetMotion(EntityServerId);
                    _pc += 5;
                    return;
                case 0x6B:
                    // The same for the actor at +5 (OpCodes/0x006B: operands motion:u32 actor:u32).
                    if (TaskActor(Code32(5)) is var resetActor && resetActor != uint.MaxValue) ResetMotion(resetActor);
                    _pc += 9;
                    return;
                case 0x76:
                {
                    // Wait while the actor turns (OpCodes/0x0076: Render.Flags3 bit 1 set by a turn, yields).
                    uint turning = TaskActor(Code32(1));
                    if (turning != uint.MaxValue && Scene.IsTurning(turning))
                    {
                        _retFlag = true;
                        return;
                    }
                    _pc += 5;
                    return;
                }
                case 0x70:
                    if (Scene.IsTurning(EntityServerId))
                    {
                        _retFlag = true;
                        return;
                    }
                    // TurnCancel (XiEvents OpCodes/0x0070): the turn routine ends here (Gondebaud's @tl0 in event 3504, #969).
                    if (Scene.CancelTurnRoutine(EntityServerId) is { } turnRoutine) _host.StopEntityMotion(EntityServerId, turnRoutine);
                    _pc++;
                    return;
                case 0x38:
                    // Sets the low word of CliEventModeLocal (XiEvents OpCodes/0x0038: the operand's low byte with 0x20 in
                    // the high byte). The controller hides the entities outside the event by its NO_PCS / NO_NPCS bits (#704).
                    Scene.EventModeLocal = (GetWork(1) & 0xFF) | 0x2000;
                    _pc += 3;
                    return;
                case 0x6E:
                {
                    // An entity plays an emote (XiEvents OpCodes/0x006E, CodeEMOT): the work value at +5 holds the emote id
                    // (low byte) and a variant (high byte). While the entity still plays an action the opcode waits.
                    uint emoting = TaskActor(Code32(1));
                    if (emoting == uint.MaxValue)
                    {
                        _pc += 7;
                        return;
                    }
                    if (Scene.IsEntityActing(emoting))
                    {
                        _retFlag = true;
                        return;
                    }
                    int emote = GetWork(5);
                    Scene.SetEntityAction(emoting, EmoteTag, _host.PlayEntityEmote(emoting, emote & 0xFF, (emote >> 8) & 0xFF));
                    _pc += 7;
                    return;
                }
                case 0x99:
                {
                    // Yields a frame while the entity plays an action, then goes on either way (OpCodes/0x0099 steps past
                    // itself before yielding, so it does not wait for the end).
                    uint acting = TaskActor(Code32(1));
                    if (acting != uint.MaxValue && Scene.IsEntityActing(acting)) _retFlag = true;
                    _pc += 5;
                    return;
                }
                case 0x80:
                    // Waits for the actor's action resources to load (OpCodes/0x0080, CodeLOADWAIT); they load when asked here.
                    _pc += 5;
                    return;
                case 0x79:
                    // Look at another actor (XiEvents OpCodes/0x0079): sub 0 lookatone(actor, target, 6), sub 1 with the
                    // speech frame from a work value; sub 2 holds the head on a look axis (two work values).
                    switch (Code8(1))
                    {
                        case 0:
                            LookAt(TaskActor(Code32(2)), TaskActor(Code32(6)), 6);
                            break;
                        case 1:
                            LookAt(TaskActor(Code32(2)), TaskActor(Code32(6)), GetWork(10));
                            break;
                        case 2:
                            if (TaskActor(Code32(2)) is var looker && looker != uint.MaxValue) _host.SetEntityLookAxis(looker, GetWork(6), GetWork(8));
                            break;
                        default:
                            // Retail does not advance on an unknown sub and would spin until the step guard; end it now.
                            _host.OnSkippedOpcode(0x79, _pc);
                            EndRequest();
                            return;
                    }
                    _pc += EventOpcodeTable.GetLength(_code, _pc);
                    return;
                case 0x7B:
                    // The actor stops looking and talking (OpCodes/0x007B: look mode cleared, NpcSpeechFrame -1).
                    if (TaskActor(Code32(1)) is var quiet && quiet != uint.MaxValue) _host.SetEntityLook(quiet, uint.MaxValue, -1);
                    _pc += 5;
                    return;
                case 0x2F:
                case 0x7C:
                    // Opcodes with no effect on a client that draws no render-flag variants. The
                    // scripts' use of 0x2F (Render.Flags0 bit 19) always sits next to the 0x22 / 0x4E hide that does the work.
                    _pc += EventOpcodeTable.GetLength(_code, _pc);
                    return;
                case 0x48:
                    PrintMessage(GetWork(1), EventSpeaker.None, 0, 0);
                    _pc += 3;
                    return;
                case 0x49:
                {
                    var (id, index) = ResolveActor(Code32(1));
                    PrintMessage(GetWork(5), EventSpeaker.None, id, index);
                    _pc += 7;
                    return;
                }
                case 0x57:
                    SetWork(1, GetWork(1) + (int)MathF.Round(_frameDelay));
                    _pc += 3;
                    return;
                case 0x58:
                    _pc++;
                    _retFlag = true;
                    return;
                case 0x6F:
                {
                    ref float wait = ref _stacks[_runPos].WaitTime;
                    if (wait < 0f) wait = 16f; // a wait already running (0x1C) keeps its time
                    wait -= _frameDelay;
                    _retFlag = true;
                    if (wait < 0f) _pc++;
                    return;
                }
                case 0x82:
                    _pc = Code16(5); // the position rectangle test: not inside (no cutscene staging here)
                    return;
                case 0x83:
                    SetWork(1, _host.GameTime);
                    _pc += 3;
                    return;
                case 0x9C:
                    SetWork(1, 2); // English client
                    _pc += 3;
                    return;
                case 0x89:
                    // Opens a zone's map for the event, on its default map (XiEvents OpCodes/0x0089, OpenMap2 mode 1).
                    _host.OpenEventMap(GetWork(1), -1);
                    _pc += 3;
                    return;
                case 0xC8:
                    // Opens a zone's map on one of its maps (XiEvents OpCodes/0x00C8; the intro map tutorial, #168).
                    _host.OpenEventMap(GetWork(1), GetWork(3));
                    _pc += 7;
                    return;
                case 0x8B:
                    // CodeSETEVENTMARK (XiEvents OpCodes/0x008B): map, marker index, world x and z in thousandths, then a
                    // 16-byte name with '_' for spaces.
                    _host.SetEventMapMarker(GetWork(1), GetWork(3), GetWork(5) * 0.001f, GetWork(7) * 0.001f, MarkerName(9));
                    _pc += 25;
                    return;
                case 0x8A:
                    _host.CloseEventMap();
                    _pc++;
                    return;
                case 0xB0:
                {
                    var (id, index) = ResolveActor(Code32(2));
                    PrintMessage(GetWork(10), EventSpeaker.Entity, id, index);
                    _pc += 12;
                    return;
                }
                case 0x9D:
                    ExecTable();
                    return;
                case 0xC2:
                    ExecPartyMogHouses();
                    return;
                case 0xBE:
                    SetWork(1, unchecked((int)_stacks[_runPos].Who)); // who asked for the running request
                    _pc += 3;
                    return;
                default:
                {
                    int length = EventOpcodeTable.GetLength(_code, _pc);
                    _host.OnSkippedOpcode(op, _pc);
                    if (length <= 0)
                    {
                        EndRequest();
                        return;
                    }
                    _pc += length;
                    return;
                }
            }
        }

        #region Schedulers

        /// <summary>
        /// The two actors of a scheduler opcode as server ids (the local player as <see cref="EventScene.PlayerServerId"/>,
        /// or 0 before it is known). False when either names nobody in the zone: retail then steps over the opcode.
        /// </summary>
        private bool TryTaskActors(int first, int second, out uint actor, out uint target)
        {
            actor = TaskActor(first);
            target = TaskActor(second);
            return actor != uint.MaxValue && target != uint.MaxValue;
        }

        private uint TaskActor(int lookup)
        {
            var (serverId, _) = ResolveActor(lookup);
            if (serverId == uint.MaxValue) return uint.MaxValue;
            if (serverId == 0) return Scene.PlayerServerId;
            if (serverId == Scene.PlayerServerId || Scene.FindActor(serverId) != null || _host.EntityExists(serverId)) return serverId;
            return uint.MaxValue;
        }

        /// <summary>lookatone: one actor (server id) looks at another, when both are known.</summary>
        private void LookAt(uint looker, uint target, int speechFrame)
        {
            if (looker == uint.MaxValue || target == uint.MaxValue) return;
            _host.SetEntityLook(looker, target, speechFrame);
        }

        /// <summary>The scene's action tag of an emote (0x6E), which no motion opcode names.</summary>
        private const uint EmoteTag = 0x746F6D65; // "emot"

        /// <summary>
        /// 0x34 / 0x35 (XiEvents OpCodes/0x0034, 0x0035): retail deletes every actor and yields, yields again while the map
        /// load flag is up, then opens the zone the work value at +1 names (XiZone::Open) and goes on; 0x34 may close the
        /// event zone first. The Windurst intros open Windurst Walls (239) with 0x34 for their first scene and their own
        /// zone with 0x35 after it. Here the host draws the zone in place of the session's own and the opcode waits while
        /// it loads, at most <see cref="ZoneOpenTimeoutFrames"/>.
        /// </summary>
        /// <summary>
        /// 0x75 (XiEvents OpCodes/0x0075, <c>CodeLOADROOM</c>). Every sub yields while the zone still reads room data
        /// (<see cref="IEventVmHost.IsReadingRoomData"/>). Sub 0 (<c>75 00 room:work</c>) opens the indoor room without
        /// telling the server and goes on by 4; sub 1 (<c>75 01</c>) goes on by 2; sub 2 (<c>75 02</c>) sends the room as
        /// the player's sub-map (C2S 0x0F2, state 2) and goes on by 2 once it is queued, else yields and tries again.
        /// <b>Beyond XiEvents:</b> sub 2 reads the room operand of the <c>75 00</c> six bytes before it (XiEvents moves the
        /// program position back 6 and forward 8); all 33 retail <c>75 02</c> sites follow <c>75 00 room 75 01</c>.
        /// </summary>
        private void ExecLoadRoom()
        {
            if (_host.IsReadingRoomData)
            {
                _retFlag = true;
                return;
            }
            switch (Code8(1))
            {
                case 0:
                    _host.OpenIndoorRoom(GetWork(2));
                    _pc += 4;
                    return;
                case 1:
                    _pc += 2;
                    return;
                case 2:
                {
                    // The operand of the 75 00 six bytes back: work offset 2 from pc - 6, i.e. pc - 4.
                    int room = _pc >= 6 ? GetWork(-4) : 0;
                    if (_host.SendSubMapChange(room)) _pc += 2;
                    else _retFlag = true;
                    return;
                }
                default:
                    // Retail does nothing and does not move on for another sub; step over it instead of hanging.
                    _host.OnSkippedOpcode(0x75, _pc);
                    _pc += 2;
                    return;
            }
        }

        /// <summary>
        /// 0x8C (XiEvents OpCodes/0x008C), the crafting guild NPCs' recipe requests (#405). Subs 0 and 2-5 send C2S 0x058
        /// (XiPackets world/client/0x0058) with the work values they name and go on by their length; sub 1 holds until S2C
        /// 0x031 has answered, whose values the client has written into the work zone by then (<c>RecvRecipe</c>). The
        /// operands, as 16-bit work values: sub 0 <c>skill level param0</c> (mode 1); sub 2 <c>skill level rank first last</c>
        /// (mode 2: <c>Param4</c> the rank, <c>Param1</c> / <c>Param2</c> the page's first and last index); subs 3 / 4
        /// <c>skill level rank index</c> (modes 3 / 4: <c>Param4</c>, <c>Param3</c>); sub 5 <c>param1 skill level param4
        /// param3 param0</c> (mode 5). A request that cannot be queued is tried again next frame. Every sub yields a
        /// frame (RetFlag); another sub stays on the opcode in retail and is stepped over here.
        /// </summary>
        private void ExecRecipe()
        {
            _retFlag = true;
            ushort W(int offset) => unchecked((ushort)GetWork(offset));
            switch (Code8(1))
            {
                case 0:
                    if (_host.SendRecipeRequest(1, W(2), W(4), W(6), 0, 0, 0, 0)) _pc += 8;
                    return;
                case 1:
                    if (!_host.RecipePending) _pc += 2;
                    return;
                case 2:
                    if (_host.SendRecipeRequest(2, W(2), W(4), 0, W(8), W(10), 0, W(6))) _pc += 12;
                    return;
                case 3:
                case 4:
                    if (_host.SendRecipeRequest(Code8(1), W(2), W(4), 0, 0, 0, W(8), W(6))) _pc += 10;
                    return;
                case 5:
                    if (_host.SendRecipeRequest(5, W(4), W(6), W(12), W(2), 0, W(10), W(8))) _pc += 14;
                    return;
                default:
                    _host.OnSkippedOpcode(0x8C, _pc);
                    _pc += 2;
                    return;
            }
        }

        /// <summary>
        /// 0x71 (XiEvents OpCodes/0x0071, <c>CodeOPENPASSWIN</c>), the password and number input subs. Sub 0x00 (<c>71 00</c>)
        /// opens the password window for 16 characters, sub 0x01 yields while it is open, then sends the text (C2S 0x060), and
        /// sub 0x02 yields until the server has answered (S2C 0x052 mode 3): Castle Oztroja's Brass Statue (#1321). Sub 0x10 (<c>71 10 digits:work</c>)
        /// opens the number input window for up to eight digits; sub 0x12 (<c>71 12 size:work digits:work</c>) for up to the
        /// second value's digits (a treasure casket's combination: 2). Subs 0x11 and 0x13 (<c>71 1x dest:work</c>) yield
        /// while the window is open, then store the number (0 when cancelled) and go on by 4. Every sub yields a frame
        /// (RetFlag). The other text, linkshell concierge and unknown subs are stepped over.
        /// </summary>
        private void ExecInputWindow()
        {
            _retFlag = true;
            switch (Code8(1))
            {
                case 0x00:
                    _host.OpenPasswordInput(Gordian.Core.Network.Packets.ProgressionPacketBuilder.PasswordLength);
                    _pc += 2;
                    return;
                case 0x01:
                    if (_host.PasswordInputPending) return;
                    _host.SendPassword();
                    _pc += 2;
                    return;
                case 0x02:
                    if (!_host.PasswordAnswerPending) _pc += 2;
                    return;
                case 0x10:
                    _host.OpenNumberInput(8);
                    _pc += 4;
                    return;
                case 0x12:
                    _host.OpenNumberInput(GetWork(4));
                    _pc += 6;
                    return;
                case 0x11:
                case 0x13:
                    if (_host.NumberInputPending) return;
                    SetWork(2, _host.NumberInputResult);
                    _pc += 4;
                    return;
                default:
                    _host.OnSkippedOpcode(0x71, _pc);
                    _pc += Math.Max(2, EventOpcodeTable.GetLength(_code, _pc));
                    return;
            }
        }

        /// <summary>
        /// 0xB4's event timer and query subs (XiEvents OpCodes/0x00B4, #1035): sub 0x0A (<c>B4 0A count:work</c>) opens the event
        /// timer window counting down from the count (frames, 60 a second) unless it is open; sub 0x0B (<c>B4 0B</c>) closes it;
        /// sub 0x0C (<c>B4 0C dest:work</c>) stores the frames left (0 with no timer); sub 0x06 (<c>B4 06 flag</c>, an immediate
        /// byte) with flag 0 answers the open query as if Confirm were pressed on its cursor's option, the way a timed question
        /// ends (flags 1 and 2 set the query window's flag without answering). Every sub yields a frame (RetFlag). The cast bar,
        /// text and chocobo race subs are stepped over.
        /// </summary>
        private void ExecEventTimer()
        {
            _retFlag = true;
            switch (Code8(1))
            {
                case 0x06:
                    if (Code8(2) == 0) _host.PressQuery();
                    _pc += 3;
                    return;
                case 0x0A:
                    _host.OpenEventTimer(GetWork(2));
                    _pc += 4;
                    return;
                case 0x0B:
                    _host.CloseEventTimer();
                    _pc += 2;
                    return;
                default:
                    SetWork(2, _host.EventTimerFrames);
                    _pc += 4;
                    return;
            }
        }

        /// <summary>The bytes of a work string: 15 characters and the NUL the client puts after them.</summary>
        private const int WorkStringBytes = 16;

        /// <summary>
        /// 0xB4's string subs (XiEvents OpCodes/0x00B4, #1042): sub 0x00 (<c>B4 00 dest:work text:16</c>) copies the
        /// opcode's own 16 bytes into the work string at <c>dest</c>, sub 0x13 the same with every <c>@</c> made a space; sub
        /// 0x01 (<c>B4 01 dest:work index:work</c>) copies event string <c>index</c> (0-3, any other reads 0: the S2C
        /// 0x033 / 0x05D strings) there. The copy keeps 15 characters and a NUL. Each yields a frame (RetFlag).
        /// </summary>
        private void ExecWorkStringCopy()
        {
            _retFlag = true;
            Span<byte> text = stackalloc byte[WorkStringBytes];
            text.Clear();
            byte sub = Code8(1);
            if (sub == 0x01)
            {
                int index = GetWork(4);
                if (index is < 0 or >= 4) index = 0;
                byte[] bytes = EventMessageDecoder.EncodeText(_host.GetEventString(index) ?? string.Empty);
                bytes.AsSpan(0, Math.Min(bytes.Length, WorkStringBytes - 1)).CopyTo(text);
                SetWorkString(2, text);
                _pc += 6;
                return;
            }
            for (int i = 0; i < WorkStringBytes - 1; i++)
            {
                byte b = Code8(4 + i);
                text[i] = sub == 0x13 && b == (byte)'@' ? (byte)' ' : b;
            }
            SetWorkString(2, text);
            _pc += 20;
        }

        /// <summary>
        /// 0xC3 (XiEvents OpCodes/0x00C3, <c>C3 slot:work text:work value:work</c>, #1042): fills name slot <c>slot</c>
        /// (0-7, <see cref="EventWorkZone.NameSlots"/>) with the work string at <c>text</c> and the value at <c>value</c>.
        /// A slot outside 0-7 is left alone. The chocobo trainers' condition report (Bastok Mines' Zopago, event 509, pc
        /// 0x0672: <c>C3 01 80 3F 10 43 10</c>) puts the chocobo's name and its sex there, which the line "Your chocobo
        /// seems to be a [male/female]!" reads (0x01 kind 0x85).
        /// XiEvents' pseudo code moves on only for a slot in range; here a slot out of range moves on too, rather than
        /// stall the event.
        /// </summary>
        private void ExecNameSlot()
        {
            int slot = GetWork(1);
            if (slot is >= 0 and < EventWorkZone.NameSlotCount)
            {
                Span<byte> text = stackalloc byte[WorkStringBytes];
                GetWorkString(3, text);
                _zone.NameSlots[slot] = new EventNameSlot(EventMessageDecoder.DecodeText(text), GetWork(5));
            }
            _pc += 7;
        }

        /// <summary>
        /// The work values a work string at <paramref name="key"/> covers: four 32-bit values, the string's bytes in order
        /// (XiEvents' <c>getworkstrofs</c> / <c>setworkstrofs</c>, which copy 16 bytes from or to the work value). The
        /// limits are retail's: a string can be read from locals 0-79, zone values 0-95, memorized values 0-63 and 1700
        /// values 0-31, and written from locals 0-63, zone values 0-79, memorized values 0-47 and 1700 values 0-15, so a
        /// written string always fits. Empty for immediate data and the entity keys.
        /// </summary>
        private Span<int> WorkStringValues(int key, bool write)
        {
            if ((key & 0x8000) != 0) return Span<int>.Empty;
            if (key < 2048) return Window(_local, key, write ? 64 : 80);
            if (key < 4352) return Window(_zone.Zone, key - 4096, write ? 80 : 96);
            if (key < 4608) return Window(_zone.Memorize, key - 4352, write ? 48 : 64);
            if (key < 6144) return Window(_zone.Zone1700, key - 5888, write ? 16 : 32);
            return Span<int>.Empty;

            static Span<int> Window(int[] values, int index, int limit) =>
                index >= 0 && index < limit && index < values.Length ? values.AsSpan(index, Math.Min(4, values.Length - index)) : Span<int>.Empty;
        }

        /// <summary>Reads the work string named at <paramref name="offset"/> into <paramref name="text"/> (16 bytes, the last a NUL).</summary>
        private void GetWorkString(int offset, Span<byte> text)
        {
            text.Clear();
            var values = WorkStringValues(Code16(offset), write: false);
            for (int i = 0; i < values.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(text.Slice(4 * i, 4), values[i]);
            text[WorkStringBytes - 1] = 0;
        }

        /// <summary>Writes <paramref name="text"/> (16 bytes) to the work string named at <paramref name="offset"/>.</summary>
        private void SetWorkString(int offset, ReadOnlySpan<byte> text)
        {
            var values = WorkStringValues(Code16(offset), write: true);
            for (int i = 0; i < values.Length; i++) values[i] = BinaryPrimitives.ReadInt32LittleEndian(text.Slice(4 * i, 4));
        }

        /// <summary>
        /// 0xA6 (XiEvents OpCodes/0x00A6), the event sub-map number. Sub 0 (<c>A6 00</c>) sends C2S 0x0EB, marks the answer
        /// pending and goes on by 2 (retrying next frame when it cannot be queued); sub 1 (<c>A6 01</c>) yields until S2C
        /// 0x10E has answered, then goes on by 2; sub 2 (<c>A6 02 dest:work</c>) stores the player's sub-map number and goes
        /// on by 4. Every sub yields a frame (RetFlag). Retail stalls on any other sub; it is stepped over here.
        /// </summary>
        private void ExecSubMapNumber()
        {
            _retFlag = true;
            switch (Code8(1))
            {
                case 0:
                    if (_host.RequestSubMapNumber()) _pc += 2;
                    return;
                case 1:
                    if (!_host.SubMapNumberPending) _pc += 2;
                    return;
                case 2:
                    SetWork(2, _host.SubMapNumber);
                    _pc += 4;
                    return;
                default:
                    _host.OnSkippedOpcode(0xA6, _pc);
                    _pc += 2;
                    return;
            }
        }

        private void ExecOpenZone(bool removesActors)
        {
            if (_zoneOpenFrames < 0f)
            {
                _host.OpenEventZone(GetWork(1), removesActors);
                _zoneOpenFrames = 0f;
                _retFlag = true;
                return;
            }
            _zoneOpenFrames += _frameDelay;
            if (_host.IsEventZoneLoading && _zoneOpenFrames < ZoneOpenTimeoutFrames)
            {
                _retFlag = true;
                return;
            }
            _zoneOpenFrames = -1f;
            _pc += 3;
        }

        /// <summary>
        /// 0x72 (XiEvents OpCodes/0x0072, <c>CodeGETWEATER</c>), the weather forecast. Sub 0 (<c>72 00 zone</c>) reads the
        /// forecast file of the zone the work value names (7033 below zone 100, else 7037) and goes on by 4; when the file
        /// cannot be read, or holds no forecast for that zone, it goes on by 10, past the <c>72 01</c> that always follows.
        /// Sub 1 (<c>72 01 zone day</c>) writes the zone's forecast for the day (modulo 2,160) into zone work values 2-4:
        /// normal, common and rare weather ids, 255 for an empty slot (the weather reporters compare them with 255), then
        /// goes on by 6. Both yield, as retail's do. Retail reads the file asynchronously and sub 1 waits for it; here the
        /// read is done by sub 0, so sub 1 never waits. Sub 1 without a file read for that zone writes nothing (retail would
        /// read stale memory). Format: <see cref="WeatherForecastFile"/>.
        /// </summary>
        private void ExecWeatherForecast()
        {
            switch (Code8(1))
            {
                case 0:
                {
                    int zoneId = GetWork(2);
                    int fileId = WeatherForecastFile.GetFileId(zoneId);
                    var file = WeatherForecastFile.Parse(fileId, _host.LoadDat(fileId));
                    bool readable = file != null && file.TryGetForecast(zoneId, 0, out _);
                    _weatherFile = readable ? file : null;
                    _pc += readable ? 4 : 10;
                    _retFlag = true;
                    return;
                }
                case 1:
                {
                    if (_weatherFile != null && _weatherFile.TryGetForecast(GetWork(2), GetWork(4), out var forecast))
                    {
                        _zone.Zone[2] = forecast.Normal;
                        _zone.Zone[3] = forecast.Common;
                        _zone.Zone[4] = forecast.Rare;
                    }
                    _weatherFile = null; // retail frees the file here
                    _pc += 6;
                    _retFlag = true;
                    return;
                }
                default:
                {
                    // No other sub-case is known (the retail corpus has only 0 and 1); step over it by the table.
                    int length = EventOpcodeTable.GetLength(_code, _pc);
                    _host.OnSkippedOpcode(0x72, _pc);
                    if (length <= 0)
                    {
                        EndRequest();
                        return;
                    }
                    _pc += length;
                    return;
                }
            }
        }

        /// <summary>The forecast file 0x72 sub 0 read, until sub 1 takes its forecast.</summary>
        private WeatherForecastFile? _weatherFile;

        /// <summary>How long 0x34 / 0x35 wait for the zone to load before going on without it (15 s).</summary>
        private const float ZoneOpenTimeoutFrames = 900f;

        /// <summary>Frames 0x34 / 0x35 have waited for their zone, -1 while none is opening.</summary>
        private float _zoneOpenFrames = -1f;

        /// <summary>0x5E / 0x6B: the entity's event action ends and it returns to idle.</summary>
        /// <summary>
        /// 0x5F (XiEvents OpCodes/0x005F), the non-yielding forms of the motion opcodes, one byte on (#237): sub 2 is 0xC1's
        /// body (the actor at +2 ends its last action, 6 bytes); subs 3 / 4 are 0x5B's / 0x66's body (resource at +2, actor
        /// +4, target +8, routine +12; 16 bytes) and subs 5 / 6 the same with a work value at +16 that retail hands the actor
        /// (an unknown call, not used here; 18 bytes); sub 7 is 0x53's wait (actor +2, target +6, routine +10; 14 bytes),
        /// holding while the motion plays. None yields once done, where 0x5B / 0x66 do. Subs 0 / 1 set or clear
        /// <c>Render.Flags1</c> bit 29 of the event's own entity, whose effect is not known: stepped. Retail stays on the
        /// opcode for another sub; here the request ends.
        /// </summary>
        private void ExecMotionDispatch()
        {
            switch (Code8(1))
            {
                case 0:
                case 1:
                    _pc += 2;
                    return;
                case 2:
                    if (TaskActor(Code32(2)) is var killed && killed != uint.MaxValue) ResetMotion(killed);
                    _pc += 6;
                    return;
                case 3:
                case 5:
                    ExecEntityMotion(EventMotionSource.Bank, EventMotionBank.MotionBankFileId(GetWork(2)), 4);
                    _pc += Code8(1) == 3 ? 16 : 18;
                    return;
                case 4:
                case 6:
                    ExecEntityMotion(EventMotionSource.Package, GetWork(2), 4);
                    _pc += Code8(1) == 4 ? 16 : 18;
                    return;
                case 7:
                    if (TryTaskActors(Code32(2), Code32(6), out uint waited, out _) && Scene.IsEntityActionPlaying(waited, unchecked((uint)Code32(10))))
                    {
                        _retFlag = true;
                        return;
                    }
                    _pc += 14;
                    return;
                default:
                    // No retail sub (table data walked as code): no length, so the request ends as for any such opcode.
                    _host.OnSkippedOpcode(0x5F, _pc);
                    EndRequest();
                    return;
            }
        }

        private void ResetMotion(uint serverId)
        {
            Scene.EndEntityActions(serverId);
            _host.StopEntityMotion(serverId, string.Empty);
        }

        /// <summary>0x8B's 16-byte marker name at <paramref name="offset"/>: up to the first NUL, '_' read as a space.</summary>
        private string MarkerName(int offset)
        {
            Span<char> chars = stackalloc char[16];
            int length = 0;
            for (int i = 0; i < 16; i++)
            {
                byte b = Code8(offset + i);
                if (b == 0) break;
                chars[length++] = b == (byte)'_' ? ' ' : (char)b;
            }
            return new string(chars[..length]);
        }

        /// <summary>A little-endian FourCC operand as text (trailing NULs dropped).</summary>
        internal static string FourCc(uint value)
        {
            Span<char> chars = stackalloc char[4];
            int length = 0;
            for (int i = 0; i < 4; i++)
            {
                char c = (char)((value >> (8 * i)) & 0xFF);
                if (c == (char)0) break;
                chars[length++] = c;
            }
            return new string(chars[..length]);
        }

        /// <summary>
        /// 0x45 (CodeLOADSCHEDULER): <c>op p:u16 actor:u32 target:u32 routine:u32 value:u16</c>. Plays routine
        /// <c>routine</c> of scene resource <c>p</c> (<see cref="EventSceneResource.GetFileId"/>) on the two actors as a
        /// task of the main scheduler: its camera shots and fades. The trailing value (0 in every intro) is not used.
        /// </summary>
        private void ExecStartTask(int fileId)
        {
            if (TryTaskActors(Code32(3), Code32(7), out uint caster, out uint target)) StartTask(fileId, unchecked((uint)Code32(11)), caster, target);
            _pc += 17;
        }

        /// <summary>The routine tag 0x7D plays: <c>main</c> (0x6E69616D).</summary>
        private const uint MainTag = 0x6E69616D;

        /// <summary>Starts routine <paramref name="tag"/> of scene file <paramref name="fileId"/> as a task on the two actors, replacing the same task.</summary>
        private void StartTask(int fileId, uint tag, uint caster, uint target)
        {
            int id = Scene.NewTaskId();
            int frames = _host.StartSceneTask(id, fileId, FourCc(tag), caster, target);
            int replaced = Scene.AddTask(id, fileId, tag, caster, target, frames);
            if (replaced >= 0) _host.StopSceneTask(replaced);
        }

        /// <summary>
        /// 0x73 (CodeMAGICSCHEDULOR): <c>73 animation:work actor:u32 target:u32</c> (11). The first actor casts spell
        /// animation <c>animation</c> (the presentation file 2800 + n an S2C 0x028 spell finish plays) on the second, through
        /// <see cref="IEventVmHost.StartMagicTask"/>; skipped when either actor is not in the zone (XiEvents OpCodes/0x0073,
        /// kind 1 of its helper). The field manuals' and grounds tomes' event (West Ronfaure 61) casts Reraise (137),
        /// Regen (108), Refresh (109), Protect (43), Shell (48) and Repatriation (Teleport-Holla's 122) from the book on the
        /// buyer (#953); LandSandBoat's <c>spell_list.animation</c> gives the same numbers.
        /// **Beyond XiEvents:** it names the call only as a virtual of the actor; the number being the spell animation is
        /// read from those events against LandSandBoat.
        /// </summary>
        private void ExecMagicTask()
        {
            if (TryTaskActors(Code32(3), Code32(7), out uint caster, out uint target)) _host.StartMagicTask(GetWork(1), caster, target);
            _pc += 11;
        }

        /// <summary>
        /// 0xAD: <c>AD sub:u8 resource:work actor:u32 target:u32</c> (12). XiEvents OpCodes/0x00AD hands the resource, both
        /// actors and the tag <c>main</c> to an actor call picked by the sub's low nibble (0-9), and does nothing when the high
        /// nibble is set. Sub 0 plays item use effect <c>resource</c> (file 4912 + n, the run an S2C 0x028 item finish plays,
        /// #1088) from the first actor on the second, through <see cref="IEventVmHost.StartItemTask"/>; skipped when either
        /// actor is not in the zone. The field manuals' and grounds tomes' food (resource 25, 27, 29) and Circumspection (76)
        /// play it from the book on the buyer (#953). The other subs call other effects whose files are not known: stepped.
        /// **Beyond XiEvents:** it does not name sub 0's call; the resource being the item animation is read from those
        /// events against LandSandBoat's <c>item_usable.animation</c>.
        /// </summary>
        private void ExecItemTask()
        {
            byte sub = Code8(1);
            if (sub != 0)
            {
                if ((sub & 0xF0) == 0) _host.OnSkippedOpcode(0xAD, _pc);
                _pc += 12;
                return;
            }
            if (TryTaskActors(Code32(4), Code32(8), out uint caster, out uint target)) _host.StartItemTask(GetWork(2), caster, target);
            _pc += 12;
        }

        /// <summary>0x52 (CodeENDLOADSCHEDULER): the same operands without the value; stops that task.</summary>
        private void ExecEndTask(int fileId)
        {
            if (TryTaskActors(Code32(3), Code32(7), out uint caster, out uint target))
            {
                int id = Scene.RemoveTask(fileId, unchecked((uint)Code32(11)), caster, target);
                if (id >= 0) _host.StopSceneTask(id);
            }
            _pc += 15;
        }

        /// <summary>0x55 (CodeWAITLOADSCHEDULER): the same operands; waits while that task runs.</summary>
        private void ExecWaitTask(int fileId)
        {
            if (TryTaskActors(Code32(3), Code32(7), out uint caster, out uint target)
                && Scene.IsTaskRunning(fileId, unchecked((uint)Code32(11)), caster, target))
            {
                _retFlag = true;
                return;
            }
            _pc += 15;
        }

        private enum ZoneSchedulerAction { Start, Stop, Wait }

        /// <summary>The task file key under which <see cref="EventScene"/> keeps the zone routines an event started (no scene file).</summary>
        internal const int ZoneSchedulerFileId = -1;

        /// <summary>
        /// 0x2D (CodeMAPSCHEDULOR), 0x51 (CodeENDMAPSCHEDULOR) and 0x54 (CodeWAITMAPSCHEDULOR): <c>op actor:u32
        /// target:u32 routine:u32</c> (13 bytes). The zone's own routine <c>routine</c> (a Section 0x07 of the zone DAT,
        /// what an S2C 0x039 map scheduler names: Alzadaal's portal activation <c>1pa2</c>, Lower Jeuno's <c>sc00</c>)
        /// starts on the two actors through the host, like a scene task; 0x51 ends it and 0x54 waits while it runs
        /// (XiEvents OpCodes/0x002D, 0x0051, 0x0054: XiZone::SetAction / KillAction / IsMovingAction, when both actors'
        /// models are loaded; here when both are in the zone). The routine's length comes from the zone DAT
        /// (<see cref="IEventVmHost.StartZoneScheduler"/>); a routine the zone lacks, or one of 0 frames, is over at once.
        /// </summary>
        private void ExecZoneScheduler(ZoneSchedulerAction action)
        {
            if (TryTaskActors(Code32(1), Code32(5), out uint caster, out uint target))
            {
                uint tag = unchecked((uint)Code32(9));
                switch (action)
                {
                    case ZoneSchedulerAction.Start:
                    {
                        int frames = _host.StartZoneScheduler(FourCc(tag), caster, target);
                        Scene.AddTask(Scene.NewTaskId(), ZoneSchedulerFileId, tag, caster, target, frames);
                        break;
                    }
                    case ZoneSchedulerAction.Stop:
                        Scene.RemoveTask(ZoneSchedulerFileId, tag, caster, target);
                        _host.StopZoneScheduler(FourCc(tag), caster, target);
                        break;
                    case ZoneSchedulerAction.Wait:
                        if (Scene.IsTaskRunning(ZoneSchedulerFileId, tag, caster, target))
                        {
                            _retFlag = true;
                            return;
                        }
                        break;
                }
            }
            _pc += 13;
        }

        /// <summary>
        /// How long 0x5B / 0x66 wait for a motion resource read onto the actor for the first time in the event (60 Hz ticks):
        /// retail reads it, then yields each frame until the read is complete (XiEvents OpCodes/0x005B,
        /// <c>IsReadCompleteResList</c>) and only then starts the motion. *Calibrated (#970)* on Southern San d'Oria event
        /// 3504 at 30 fps: the first gesture of each package (<c>oro0</c>, <c>tlb0</c>, <c>dis0</c>) starts 6 ticks after
        /// GordianXI's, once REQEW's frame is counted, in every retail run (a second run in the same zone too: the event's
        /// banks are dropped when it ends). A package already on the actor waits for nothing (<c>oro1</c>, <c>tlb1</c>,
        /// <c>pas0</c>, the second <c>tlk0</c>).
        /// **Beyond XiEvents:** the read's length.
        /// </summary>
        internal const float MotionResourceReadTicks = 6f;

        /// <summary>
        /// Whether the 0x5B / 0x66 at the program counter may start its motion: false while the actor still reads the
        /// motion resource (<see cref="MotionResourceReadTicks"/> from when the op first runs, if the resource is new to the
        /// actor in this event).
        /// </summary>
        private bool MotionResourceRead(EventMotionSource source, int resource, int actorOffset)
        {
            ref double done = ref _stacks[_runPos].MotionReadDone;
            if (done <= 0)
            {
                if (!TryTaskActors(Code32(actorOffset), Code32(actorOffset + 4), out uint actor, out _)) return true;
                if (!_host.LoadEntityMotion(actor, source, resource)) return true;
                done = Scene.ClockFrames + MotionResourceReadTicks;
                return false;
            }
            if (Scene.ClockFrames < done - 0.001) return false;
            done = 0;
            return true;
        }

        /// <summary>
        /// 0x2C (CodeSCHEDULOR: <c>op actor:u32 target:u32 routine:u32</c>), 0x5B and 0x66 (CodeLOADEXTSCHEDULER:
        /// <c>op resource:u16 actor:u32 target:u32 routine:u32</c>): the actor plays a motion routine toward the target,
        /// from its own motions, from an event motion DAT loaded onto it first (0x5B) or from its player-model motion
        /// package (0x66). Routine 0 and <c>xxxx</c> start nothing (XiEvents OpCodes/0x005B).
        /// </summary>
        private void ExecEntityMotion(EventMotionSource source, int resource, int actorOffset)
        {
            if (!TryTaskActors(Code32(actorOffset), Code32(actorOffset + 4), out uint actor, out uint target)) return;
            uint tag = unchecked((uint)Code32(actorOffset + 8));
            if (tag == 0 || tag == 0x78787878) return;
            int frames = _host.PlayEntityMotion(actor, source, resource, FourCc(tag), target);
            Scene.SetEntityAction(actor, tag, frames, gesture: true);
        }

        #endregion

        /// <summary>
        /// Opcode 0x9D: the scripts' tables. A table is a run of 16-bit work references inside the byte code (mostly
        /// immediate-data keys); the sub-cases read an entry into a work value (0x00, 0x0A with a bound), write a
        /// work value through an entry (0x05, 0x0F), share a table through one of 64 zone-wide pointer slots (0x02,
        /// 0x0C) and read through a slot (0x03, 0x0D), or jump through a table (0x07). The string cases (0x01, 0x04,
        /// 0x06, 0x08, 0x09, 0x0B, 0x0E, 0x10) are stepped over. Semantics referenced from XiEvents (OpCodes/0x009D.md).
        /// </summary>
        private void ExecTable()
        {
            byte sub = Code8(1);
            switch (sub)
            {
                case 0x00:
                case 0x0A:
                {
                    int table = Code16(2);
                    int index = GetWork(6);
                    if (sub == 0x0A)
                    {
                        int bound = GetWork(8);
                        if (bound != 0 && bound <= index) index = 0;
                    }
                    SetWork(4, ResolveKey(KeyAt(_code, table + 2 * index), _references));
                    _pc += sub == 0x00 ? 8 : 10;
                    return;
                }
                case 0x05:
                case 0x0F:
                {
                    int table = Code16(2);
                    int index = GetWork(6);
                    if (sub == 0x0F)
                    {
                        int bound = GetWork(8);
                        if (bound != 0 && bound <= index) index = 0;
                    }
                    StoreKey(KeyAt(_code, table + 2 * index), GetWork(4));
                    _pc += sub == 0x05 ? 8 : 10;
                    return;
                }
                case 0x02:
                case 0x0C:
                {
                    int slot = GetWork(4);
                    if (sub == 0x0C)
                    {
                        int bound = GetWork(6);
                        if (bound != 0 && bound <= slot) slot = 0;
                    }
                    if (slot >= 0 && slot < _zone.Tables.Length) _zone.Tables[slot] = (_code, _references, Code16(2));
                    _pc += sub == 0x02 ? 6 : 8;
                    return;
                }
                case 0x03:
                case 0x0D:
                {
                    int slot = GetWork(2);
                    int index = GetWork(6);
                    if (sub == 0x0D)
                    {
                        int bound = GetWork(8);
                        if (bound != 0 && bound <= index) index = 0;
                    }
                    if (slot >= 0 && slot < _zone.Tables.Length && _zone.Tables[slot] is { } shared)
                    {
                        SetWork(4, ResolveKey(KeyAt(shared.Code, shared.Offset + 2 * index), shared.References));
                    }
                    _pc += sub == 0x03 ? 8 : 10;
                    return;
                }
                case 0x07:
                {
                    int table = Code16(2);
                    int index = GetWork(4);
                    int target = KeyAt(_code, table + 2 * index);
                    if (_jumpDepth >= _jumpStack.Length)
                    {
                        _retFlag = true;
                        return;
                    }
                    _jumpStack[_jumpDepth++] = _pc + 6;
                    _pc = target;
                    return;
                }
                case 0x01:
                case 0x04:
                case 0x06:
                    _host.OnSkippedOpcode(0x9D, _pc);
                    _pc += 8;
                    return;
                case 0x08:
                    _host.OnSkippedOpcode(0x9D, _pc);
                    _pc += 23;
                    return;
                case 0x09:
                    _host.OnSkippedOpcode(0x9D, _pc);
                    _pc += 9;
                    return;
                case 0x0B:
                case 0x0E:
                case 0x10:
                    _host.OnSkippedOpcode(0x9D, _pc);
                    _pc += 10;
                    return;
                default:
                    _host.OnSkippedOpcode(0x9D, _pc);
                    EndRequest();
                    return;
            }
        }

        private void ExecIf()
        {
            int kind = Code8(5) & 0x0F;
            int a = GetWork(1), b = GetWork(3);
            bool jump = kind switch
            {
                0 => a != b,
                1 or 7 => a == b,
                2 => a <= b,
                3 => a >= b,
                4 => a < b,
                5 => a > b,
                6 or 9 => (a & b) == 0,
                8 => (a | b) == 0,
                10 => (~a & b) == 0,
                _ => true,
            };
            if (jump) _pc = Code16(6);
            else _pc += 8;
        }

        /// <summary>Opens the query whose message, default option and hidden mask operands start at <paramref name="offset"/>.</summary>
        private void OpenQuery(int offset)
        {
            if (_queryOpen) return;
            _queryOpen = true;
            _host.OpenQuery(GetWork(offset), GetWork(offset + 2), unchecked((uint)GetWork(offset + 4)));
        }

        private void ExecQueryWait(bool endOnCancel)
        {
            if (!_queryOpen)
            {
                _pc++;
                _retFlag = true;
                return;
            }
            int result = _host.QueryResult;
            if (result == 0)
            {
                _retFlag = true;
                return;
            }
            _pc++;
            _queryOpen = false;
            _host.CloseQuery();
            if (result == 255)
            {
                _zone.Selection = endOnCancel ? 254 : 255;
                if (endOnCancel)
                {
                    EndEvent(true);
                    return;
                }
            }
            else
            {
                _zone.Selection = result - 1;
            }
            _retFlag = true;
        }

        /// <summary>
        /// Prints a message (0x1D, 0x2B, 0x48, 0x49, 0xB0) and yields: the opcode after it runs on the next frame.
        /// *Measured (#984)* on the Bastok Markets intro (zone 235) at 30 fps: a 0x1C wait right after a print ends 2 ticks
        /// later in retail than in GordianXI, after 0x48 (event 0: 7417 at c754, its 30-tick wait starts <c>ovl1</c> at c786)
        /// and after 0x2B (event 7: 7468 to 7469 takes 92 ticks against 90), while the same waits after other opcodes match.
        /// A print followed by 0x23 shows no difference. **Beyond XiEvents:** the yield.
        /// </summary>
        private void PrintMessage(int messageId, EventSpeaker speaker, uint speakerServerId, ushort speakerIndex)
        {
            Scene.OpenMessage(_host.PrintMessage(messageId, speaker, speakerServerId, speakerIndex));
            _retFlag = true;
        }
    }
}

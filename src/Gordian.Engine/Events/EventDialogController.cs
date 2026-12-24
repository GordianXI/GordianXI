// src/Gordian.Engine/Events/EventDialogController.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Animation;
using Gordian.Engine.Input;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Events
{
    /// <summary>
    /// Dialog text for a session (Tier 2 chunk 6): runs the server's events (S2C 0x032/0x033/0x034) through the
    /// <see cref="EventVm"/> with the zone's scripts and dialog table, prints the lines to the chat log with the
    /// speaker's name, opens the query window for choices, answers the server (0x05B) and prints the direct zone
    /// messages (S2C 0x036 / 0x02A / 0x027 / 0x043 / 0x03B). S2C 0x05C / 0x05D replace the running event's numbers and
    /// strings.
    /// <para>
    /// Packet handlers arrive on the network thread and only queue work; the event runs on the game tick
    /// (<see cref="Tick"/>, from the locomotion update), where the input is read too. While an event runs the
    /// character is held still, as in retail; Confirm (or Cancel) dismisses a line that waits for the player.
    /// </para>
    /// </summary>
    public sealed partial class EventDialogController : IEventVmHost
    {
        /// <summary>Reads a DAT by file id (the app's resource manager, <see cref="ZoneDatLoader"/>); without it events end at once.</summary>
        public static Func<int, byte[]?>? DatLoader
        {
            get => ZoneDatLoader.Load;
            set => ZoneDatLoader.Load = value;
        }

        /// <summary>Reads a DAT by its path under the game directory (<c>ROM/32/40.DAT</c>): the race emote motions of 0x6E.</summary>
        public static Func<string, byte[]?>? DatPathLoader { get; set; }

        /// <summary>Names an item / key item / zone by id for the 0x01 codes of the text; null names show as &lt;#id&gt;.</summary>
        public static Func<byte, int, string?>? NameResolver { get; set; }

        /// <summary>
        /// The routines of the shared effects DAT <c>ROM/0/0</c> (the app's resource manager reads them once), whose colour
        /// commands an event 0x2C of the same name puts on its actor (#750); null while they are not loaded.
        /// </summary>
        public static Func<EventSceneResource?>? SharedRoutines { get; set; }

        private readonly Func<int, byte[]?>? _datLoader;
        private readonly Func<EventSceneResource?>? _sharedRoutines;
        private readonly Func<Gordian.Engine.Actions.ActionCatalog?>? _actionCatalog;

        /// <summary>A controller that reads its DATs through the static <see cref="DatLoader"/> (the app's).</summary>
        public EventDialogController()
        {
        }

        /// <summary>
        /// A controller that reads its DATs by file id through <paramref name="datLoader"/>, the shared routines through
        /// <paramref name="sharedRoutines"/> and the spell names through <paramref name="actionCatalog"/> instead of the
        /// static <see cref="DatLoader"/>, <see cref="SharedRoutines"/> and <see cref="Gordian.Engine.Actions.ActionCatalog.Provider"/>,
        /// so tests running in parallel do not share (and race on) one global loader.
        /// </summary>
        public EventDialogController(Func<int, byte[]?> datLoader, Func<EventSceneResource?>? sharedRoutines = null,
            Func<Gordian.Engine.Actions.ActionCatalog?>? actionCatalog = null)
        {
            _datLoader = datLoader;
            _sharedRoutines = sharedRoutines;
            _actionCatalog = actionCatalog;
        }

        /// <summary>This controller's DAT loader: its own when one was given, else the static <see cref="DatLoader"/>.</summary>
        private Func<int, byte[]?>? Loader => _datLoader ?? DatLoader;

        private readonly object _sync = new();
        private readonly EventWorkZone _zone = new();

        /// <summary>The zone's shared event work values (tests read the server parameters the event sees).</summary>
        internal EventWorkZone WorkZone => _zone;

        /// <summary>The running (or last started) event's information, string parameters included; tests only.</summary>
        internal CutsceneEventInfo? CurrentEventInfo => _info;
        private ProgressionState? _progression;
        private ProgressionPacketModule? _module;
        private WorldState? _world;
        private LocalPlayerState? _player;
        private StockUiChat? _chat;
        private int? _mapOptionShown;
        private StockUiMenuController? _menus;
        private Func<string> _playerName = () => string.Empty;

        private int _scriptZone = -1;
        /// <summary><see cref="ZoneDatLoader.Generation"/> the zone data and the Unity messages were read under (#374).</summary>
        private int _dataGeneration = ZoneDatLoader.Generation;
        private ZoneEventScript? _script;
        private ZoneDialogTable? _dialog;
        private PartyState? _party;
        private Action<ushort>? _requestEntity;
        private CutsceneEventInfo? _pendingStart;
        private CutsceneEventInfo? _info;
        /// <summary>
        /// The running event: one VM per entity taking part, sharing the work zone (<see cref="StartEvent"/>). Null
        /// when no event runs. Replaced as a whole, so other threads can read it.
        /// </summary>
        private volatile EventScene? _scene;
        /// <summary>An event whose start waits for the entities it names to arrive (<see cref="BeginStart"/>).</summary>
        private CutsceneEventInfo? _waitingStart;
        /// <summary>The world entities taking part in the running event (game tick thread only), released when it ends.</summary>
        private readonly List<WorldEntity> _participants = new();
        /// <summary>The entities the running event placed or hid (game tick thread only), reset when it ends.</summary>
        private readonly HashSet<uint> _staged = new();
        private volatile bool _cutsceneHud;
        private bool _clockLocked;
        /// <summary>The zone's weather number before the event set its own (0x77), or -1.</summary>
        private int _savedWeather = -1;

        /// <summary>
        /// Whether the running event is in its event message mode (opcode 0x67 until 0x68 or the end): the HUD is hidden
        /// (log and party windows, name plates, target, status icons: XiEvents OpCodes/0x0067 hides "the entire HUD") and
        /// the event's lines show on the screen (<see cref="EventText"/>) instead of the log.
        /// </summary>
        public bool IsCutsceneHud => _cutsceneHud;

        private volatile bool _hidesStatusIcons;

        /// <summary>
        /// Whether the running event hides the status icons (#1490): from the moment its script sets NO_PCS (0x02) in the 0x38
        /// mode mask until the event ends, even when a later 0x38 drops the bit. Plain talk never sets the mask and keeps them.
        /// Retail on local LSB, 2026-12-20: masks 0x01 (zone 244 event 11) and 0x08 (234 events 19, 21) keep the icons, 0x02
        /// (234 event 598) hides them, they stay hidden after 0x13 then 0x01 (246 event 432) and 0x1B then 0x00 (234 event 602),
        /// and the server's own NO_PCS flag (S2C 0x032) hides nothing.
        /// </summary>
        public bool HidesStatusIcons => _hidesStatusIcons;

        /// <summary>
        /// Whether the event message mode hides the log windows now: in that mode the log, and the chat input line over it,
        /// is drawn only while a line waits for Confirm (#369) or a chat line is open on it, so the line never takes the keys
        /// unseen; no chat key opens the line while the log is hidden (#780).
        /// </summary>
        public bool HidesLog => _cutsceneHud && !IsWaitingForConfirm && !(_chat?.Input.IsOpen ?? false);

        /// <summary>
        /// The line the event shows on the screen in its event message mode while it is open, or null. Read by the
        /// renderer (replaced as a whole).
        /// </summary>
        public EventScreenText? EventText
        {
            get
            {
                var text = _eventText;
                var scene = _scene;
                return text != null && _cutsceneHud && scene != null && scene.IsWaitingForConfirm ? text : null;
            }
        }

        private volatile EventScreenText? _eventText;
        private int _eventTextX;
        private int _eventTextY;
        private volatile bool _receivePending;
        private volatile bool _cancelRequested;
        private volatile bool _zoneChanged;
        private volatile int _queryResult;
        private StockUiOpenMenu? _queryMenu;
        private StockUiChatInput? _numberInput;
        private volatile bool _numberPending;
        private int _numberResult;

        // The password window (opcode 0x71 subs 0x00-0x02): the line typed in, what was typed, and whether the server has
        // yet to answer (retail's PassBuffRecFlag and RecPassWdWindowFlag).
        private StockUiChatInput? _passwordInput;
        private volatile bool _passwordPending;
        private volatile bool _passwordAnswerPending;
        private string _passwordText = string.Empty;
        private int _queryStart;
        private volatile EventMapState _eventMap = EventMapState.Closed;

        /// <summary>The event map's state (#168): the map an event opened and the map behind its query.</summary>
        public EventMapState EventMap => _eventMap;

        /// <summary>
        /// What the event map shows now (#168), or null: the query's map at the option under the cursor, or the map the
        /// event opened. Read by the HUD each frame.
        /// </summary>
        public EventMapFocus? EventMapFocus => _eventMap.Focus(SelectedQueryOption);

        /// <summary>The 0-based option (the script's numbering) under the open query's cursor, or null.</summary>
        private int? SelectedQueryOption
        {
            get
            {
                if (_queryMenu is not { QueryOptions: { Count: > 0 } options } menu) return null;
                int index = menu.FirstRow + menu.SelectedButtonId - 1;
                return index >= 0 && index < options.Count ? options[index].Number - 1 : null;
            }
        }

        /// <summary>The target index of the NPC a waiting start asked for last (C2S 0x016); 0 before the first.</summary>
        private ushort _waitingRequested;

        /// <summary>Seconds since <see cref="_waitingRequested"/> was asked for.</summary>
        private double _waitingRequestSeconds;

        /// <summary>
        /// How long a waiting start waits for the NPC it asked for before asking again. Retail asks for the same NPC about
        /// every 2 s of frame time while it is still missing, never moves on to the next and never gives up (#1037: the
        /// Bastok Markets intro's event 7 with one NPC's 0x00E dropped on the client asked for it 156 times over 5.4 min,
        /// 155 gaps of mean 2.04 s, most of them 5 of its 0.408 s datagrams; the gaps followed frame hitches, not a datagram
        /// count).
        /// </summary>
        public const double EntityRequestRepeatSeconds = 2.0;

        /// <summary>
        /// Poses and hide flags the running event gave entities that were not in the zone yet (game tick thread only);
        /// applied when they arrive.
        /// </summary>
        private readonly Dictionary<uint, EventPose> _pendingPoses = new();

        /// <summary>
        /// The event zone (<c>WorldState.EventZoneId</c>, 0 = the player's own zone) the player's event pose was set in
        /// (#459). A pose set while a stage zone is open is in that zone's coordinates, so it is dropped when the scene
        /// leaves that zone and never kept as the player's own position: Pso'Xja's event 2 last places the player at
        /// (-348.5, -19.1, -396.0) in stage zone 541, outside zone 9's geometry, where retail leaves the player at its start
        /// (459-psoxja-cs2.mp4, 2026-11-08: -29.956, -0.002, 212.521 before and after).
        /// </summary>
        private ushort _playerPoseZone;

        /// <summary>
        /// Whether the event's first pose of the player put it more than <see cref="PlayerStagingDistance"/> from where it
        /// stands (#459 round 5): a scene staging the player elsewhere, whose placement is not kept at the end
        /// (<see cref="KeepPlayerEventPlacement"/>).
        /// </summary>
        private bool _playerStagedAway;

        /// <summary>
        /// How far (yalms) the event's first placement of the player may be from where it stands for the event's walk to be
        /// kept at the end. *Inferred* (#459 round 5): the Port Jeuno customs door (event 54) places the player at the door
        /// it is talking to, then walks it 2.5-6 yalms through; event 324 (the Abyssea intro, also played by <c>!cs 324</c>
        /// anywhere in the zone) stages it at (-56.4, 0, 0.2), and retail leaves the player where it stood.
        /// </summary>
        public const float PlayerStagingDistance = 10f;

        /// <summary>
        /// Whether the controller hid the player for a stage zone the scene opened without placing the player in it (#459
        /// round 3). Retail shows no player in Lower Delkfutt's Tower's event 37 (stage zone 542: Zone184_CS36-39.mp4), which
        /// never places the player there: the player's position belongs to zone 184 and means nothing on the stage. The
        /// player's scene tasks are anchored at the stage's origin instead (<see cref="SceneTaskOrigin"/>).
        /// </summary>
        private bool _playerStageHidden;

        /// <summary>Whether a stage zone (500-699) is open for the scene and the scene has not placed the player in it.</summary>
        private bool InUnplacedStage =>
            _world is { } world && IsStageZone(world.EventZoneId) && _playerPoseZone != world.EventZoneId;

        private static bool IsStageZone(int zoneId) =>
            zoneId >= Gordian.Core.Resources.ZoneDataLoader.EventStageZoneFirst && zoneId <= Gordian.Core.Resources.ZoneDataLoader.EventStageZoneLast;

        /// <summary>Shows or hides the player for a stage zone it was not placed in (<see cref="_playerStageHidden"/>).</summary>
        private void UpdatePlayerStageVisibility()
        {
            if (_world == null || _player == null || !_world.TryGetByServerId(_player.ServerId, out var self)) return;
            if (InUnplacedStage)
            {
                if (_playerStageHidden || self.IsEventHidden) return;
                self.IsEventHidden = true;
                _staged.Add(self.ServerId);
                _playerStageHidden = true;
                GordianLog.Debug(LogCategories.Event, $"Player hidden: stage zone {_world.EventZoneId} opened without placing it.");
            }
            else if (_playerStageHidden)
            {
                self.IsEventHidden = false;
                _playerStageHidden = false;
            }
        }

        private readonly Dictionary<uint, bool> _pendingHidden = new();
        private readonly Dictionary<uint, bool> _pendingKeepHeight = new();
        private readonly Dictionary<uint, bool> _pendingHidesName = new();
        private readonly Dictionary<uint, (EventRenderFlags Set, EventRenderFlags Clear)> _pendingRenderFlags = new();

        /// <summary>The 0xB6 look changes of participants not in the zone yet, in order, applied when each arrives (#704).</summary>
        private readonly Dictionary<uint, List<EventAppearanceChange>> _pendingAppearance = new();

        /// <summary>The 0xB6 sub 0x0F model sizes (hundredths) of participants not in the zone yet.</summary>
        private readonly Dictionary<uint, int> _pendingModelSize = new();

        /// <summary>The speaker of the line the player has not closed yet (retail's <c>MouthIndex</c>), or null.</summary>
        private WorldEntity? _talker;

        /// <summary>
        /// How far (yalms) an event may have placed an entity from its server position and still turn it back smoothly at
        /// the event's end; farther, it is put back at once (a staged actor returning from across the scene).
        /// </summary>
        public const float EventReturnSnapDistance = 1.5f;

        /// <summary>The running event's cutscene flags, for entities that arrive after its start.</summary>
        private CutsceneFlags _flags;

        /// <summary>The hide bits (NO_PCS / NO_NPCS) of the mode mask the running event's script last set with 0x38 (#704).</summary>
        private CutsceneFlags _modeFlags;

        /// <summary>
        /// Which entities outside the event are hidden: those the server's flags hide, and those the script's 0x38 mask
        /// hides. A later 0x38 replaces only the script's part (#704; how retail combines the two is not known).
        /// </summary>
        private CutsceneFlags HidingFlags => _flags | _modeFlags;

        /// <summary>The entities the running event has already sorted (taking part, or hidden by its flags).</summary>
        private readonly HashSet<uint> _sorted = new();

        /// <summary>The entities outside the event that its flags hid, which a 0x38 dropping the bit shows again.</summary>
        private readonly HashSet<uint> _flagHidden = new();

        /// <summary>
        /// The entities the script itself hid or showed (0x22 / 0x4E / 0x90): a later 0x38 leaves them as the script set
        /// them.
        /// </summary>
        private readonly HashSet<uint> _scriptHides = new();

        /// <summary>
        /// The running event's camera shots and screen fades (#165), which the viewport follows; reset when the event
        /// ends.
        /// </summary>
        public EventPresentation Presentation { get; } = new();

        /// <summary>Scene resource DATs by file id (null: missing), read once per zone.</summary>
        private readonly Dictionary<int, EventSceneResource?> _sceneResources = new();

        /// <summary>Event motion DATs by file id (null: missing), read once per zone.</summary>
        private readonly Dictionary<int, EventMotionBank?> _motionBanks = new();

        /// <summary>Emote motion banks by race and emote (null: none), read once per zone.</summary>
        private readonly Dictionary<(CharacterRace Race, int Emote, int Variant), EventMotionBank?> _emoteBanks = new();

        /// <summary>
        /// The entities the running event gave gestures (game tick thread only): when it ends their motion banks are dropped
        /// and a gesture still holding its pose (<c>sha0</c>, <c>corp</c>, #193) is stopped.
        /// </summary>
        private readonly List<WorldEntity> _banked = new();

        /// <summary>Scene routines' motions waiting for their first clip's tick (<see cref="PlaySceneMotion"/>; game tick thread only).</summary>
        private readonly List<(double Seconds, WorldEntity Entity, string Routine)> _sceneMotions = new();

        /// <summary>Entities whose colour a scene routine changed (0x29 / 0x2E, #206): drawn as is again when the event ends.</summary>
        private readonly List<WorldEntity> _colored = new();


        /// <summary>Whether an event is running (the character is held and Confirm belongs to the dialog).</summary>
        public bool IsActive => _scene != null;

        /// <summary>Whether the running event shows a line the player must confirm.</summary>
        public bool IsWaitingForConfirm => _scene?.IsWaitingForConfirm ?? false;

        /// <summary>Raised when the dialog state changed (an event started or ended, a line waits).</summary>
        public event Action? Changed;

        /// <summary>
        /// Subscribes to a session's event and message sources. <paramref name="party"/> resolves the scripts' party
        /// actor codes and <paramref name="requestEntity"/> asks the server for an entity by target index (C2S 0x016).
        /// </summary>
        public void Attach(ProgressionState progression, ProgressionPacketModule module, WorldState world, LocalPlayerState player,
            StockUiChat chat, StockUiMenuController menus, Func<string> playerName, PartyState? party = null, Action<ushort>? requestEntity = null)
        {
            _party = party;
            _requestEntity = requestEntity;
            _progression = progression;
            _module = module;
            _world = world;
            _player = player;
            _chat = chat;
            _menus = menus;
            _playerName = playerName;
            progression.EventStarted += info =>
            {
                lock (_sync) _pendingStart = info;
            };
            progression.EventUpdateAcknowledged += () => _receivePending = false;
            progression.EventInputCancelled += () => _passwordAnswerPending = false;
            progression.EventCancelledByServer += () => _cancelRequested = true;
            progression.DialogMessageReceived += OnDialogMessage;
            progression.EventNumbersUpdated += numbers =>
            {
                lock (_sync) _pendingNumbers = numbers;
            };
            progression.EventStringsUpdated += strings =>
            {
                lock (_sync) _pendingStrings = strings;
            };
            world.ZoneChanged += _ => _zoneChanged = true;
            chat.FormattedMessageResolver = ResolveFormattedChat;
        }

        /// <summary>
        /// UnityMess (S2C 0x017 <c>Attr</c> 0x08 table 10): the English client's file 7039 (ROM/337/68), a dialog-format
        /// table. Found by its text: message 495 is the Unity report a retail capture (2025-02-10) referenced.
        /// </summary>
        public const int UnityMessageFileId = 7039;

        private ZoneDialogTable? _unityMessages;
        private bool _unityMessagesLoaded;

        /// <summary>
        /// The log lines of an S2C 0x017 DAT message reference (<c>Attr</c> 0x08), or null when its table is not read
        /// here. Tables read: 1 (EventMess, the current zone's dialog table) and 10 (UnityMess). Others are dropped.
        /// </summary>
        public IReadOnlyList<string>? ResolveFormattedChat(ChatMessage message)
        {
            if (message.Formatted is not { } reference) return null;
            ZoneDialogTable? table = reference.Table switch
            {
                ChatFormattedTable.EventMess => Dialog(_world?.CurrentZoneId ?? 0),
                ChatFormattedTable.UnityMess => UnityMessages(),
                _ => null,
            };
            var decoded = table?.GetMessage(reference.MessageId);
            if (decoded == null) return null;
            return FormatChatReference(decoded, reference, message.Type, message.Sender, _playerName(), ResolveName,
                PartyMemberName, EntityNameById);
        }

        /// <summary>
        /// Formats a referenced DAT message with the packet's five parameters, in the chat kind's line format. A
        /// leading Unity-leader tag (0x89) is the speaker: retail prints <c>{Yoran-Oran} Our field researchers...</c>
        /// for Unity message 495 (Windower log of the 2025-02-10 capture), the name in the Unity braces.
        /// </summary>
        public static IReadOnlyList<string> FormatChatReference(EventMessage decoded, ChatFormattedMessage reference,
            ChatMessageType type, string sender, string playerName, Func<byte, int, string?>? resolveName,
            Func<int, string?>? partyMemberName = null, Func<uint, string?>? entityNameById = null)
        {
            int[] numbers = reference.ToParamArray();
            string speaker = sender;
            Func<byte, int, string?>? resolve = resolveName;
            var segments = decoded.Segments;
            if (segments.Count > 0 && segments[0] is { Kind: EventMessageSegmentKind.Name, Code: EventMessageFormatter.UnityLeaderKind } lead)
            {
                int index = lead.Values is { Count: > 0 } values ? values[0] : 0;
                int leader = index >= 0 && index < numbers.Length ? numbers[index] : 0;
                speaker = resolveName?.Invoke(EventMessageFormatter.UnityLeaderKind, leader) ?? string.Empty;
                resolve = (kind, id) => kind == EventMessageFormatter.UnityLeaderKind ? string.Empty : resolveName?.Invoke(kind, id);
            }

            var context = new SimpleMessageContext(numbers, playerName, speaker, resolve, partyMemberName, entityNameById);
            var lines = EventMessageFormatter.FormatLines(decoded, context);
            var result = new List<string>(lines.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                result.Add(i == 0 ? StockUiChat.FormatIncoming(type, speaker, lines[i]) : lines[i]);
            }
            return result;
        }

        private ZoneDialogTable? UnityMessages()
        {
            lock (_sync)
            {
                DropStaleData();
                if (_unityMessagesLoaded) return _unityMessages;
                _unityMessagesLoaded = true;
                try
                {
                    var bytes = Loader?.Invoke(UnityMessageFileId);
                    if (bytes != null) _unityMessages = ZoneDialogTable.Parse(bytes);
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Event, $"Failed to load the Unity messages (file {UnityMessageFileId}): {ex.Message}");
                }
                return _unityMessages;
            }
        }

        /// <summary>The running event's new numbers (S2C 0x05C) and strings (0x05D), queued for the game tick.</summary>
        private int[]? _pendingNumbers;
        private string[]? _pendingStrings;

        /// <summary>
        /// Applies the event numbers and strings the server sent while the event waited (S2C 0x05C / 0x05D, sent before the
        /// 0x052 that lets the script go on): the numbers go to the work zone from index 2, as 0x034's did (XiPackets 0x005C:
        /// the client copies them into <c>PTR_Work_Zone</c> from index 2), the strings replace the event's 0x033 strings
        /// that the 0x1C n codes read. The work zone takes the numbers even when no event runs, as retail's copy does.
        /// </summary>
        private void ApplyPendingParameters()
        {
            int[]? numbers;
            string[]? strings;
            lock (_sync)
            {
                numbers = _pendingNumbers;
                strings = _pendingStrings;
                _pendingNumbers = null;
                _pendingStrings = null;
            }
            if (numbers != null) _zone.SetParameters(numbers);
            if (strings != null && _info != null) _info = _info with { StringParams = strings };
            ApplyPendingRecipe();
        }

        /// <summary>Advances the running event; starts a queued one.</summary>
        public void Tick(TimeSpan elapsed)
        {
            // The event timer counts before the script reads it this frame (0xB4 sub 0x0C, #1035).
            TickEventTimer(elapsed);
            // A line in the chat log, each time the cursor comes to it (round 2 of the 2026-11-03 test).
            if (_eventMap.CameToNoMap(SelectedQueryOption, ref _mapOptionShown)) _chat?.Log.Add(ChatLogChannel.Error, EventMapFocus.NoMapText);
            var running = _scene;
            CutsceneEventInfo? start;
            lock (_sync)
            {
                start = _pendingStart;
                _pendingStart = null;
            }
            if (_zoneChanged)
            {
                _zoneChanged = false;
                ReleaseWaitingStart();
                DropEvent();
                _script = null;
                _dialog = null;
                _scriptZone = -1;
                _zone.Clear();
                _sceneResources.Clear();
                _motionBanks.Clear();
                _emoteBanks.Clear();
            }
            if (_cancelRequested)
            {
                _cancelRequested = false;
                if (_waitingStart != null) EventNotPlayed?.Invoke();
                ReleaseWaitingStart();
                if (_scene != null)
                {
                    GordianLog.Info(LogCategories.Event, $"Event {_info?.EventPara} cancelled by the server.");
                    DropEvent();
                }
            }
            if (start != null) BeginStart(start);
            else if (_waitingStart != null)
            {
                _waitingRequestSeconds += elapsed.TotalSeconds;
                if (MissingEntities(_waitingStart) == 0)
                {
                    var waiting = _waitingStart;
                    _waitingStart = null;
                    StartEvent(waiting);
                }
                else RequestMissing(_waitingStart);
            }
            // After a start (whose 0x034 numbers a later 0x05C replaces) and before the script runs on.
            ApplyPendingParameters();
            var scene = _scene;
            if (scene == null) return;
            SortArrivals(scene);
            bool wasWaiting = scene.IsWaitingForConfirm;
            // An event begins on the frame it starts (tick 0) and runs its script from the next (#989, EventScene.Tick).
            if (!scene.IsFinished && scene == running) scene.Tick(elapsed);
            ApplyEventMode(scene);
            StartDueSceneMotions(elapsed.TotalSeconds);
            if (wasWaiting && !scene.IsWaitingForConfirm) StopTalker();
            if (scene.IsFinished) FinishEvent(scene);
            else if (wasWaiting != scene.IsWaitingForConfirm) Changed?.Invoke();
        }

        /// <summary>
        /// Reads the dialog's input: Confirm dismisses a waiting line; Cancel cuts the event short where the event allows
        /// it (<see cref="CancelLine"/>). Returns true while an event runs and no menu is open, so the action keys stay with
        /// the dialog.
        /// </summary>
        public bool ProcessInput(InputState input)
        {
            var scene = _scene;
            if (scene == null) return false;
            if (input.WasActionTriggered(InputAction.Confirm)) Confirm();
            else if (input.WasActionTriggered(InputAction.Cancel)) CancelLine();
            return true;
        }

        /// <summary>
        /// Cancel on the line the running event waits on (#413): where the event allows it (opcode 0x2E / 0x42,
        /// <see cref="EventScene.MessageCancelAllowed"/>) the line closes and the event ends as cancelled at its next 0x23;
        /// otherwise (cutscenes clear it) nothing happens.
        /// </summary>
        public void CancelLine()
        {
            var scene = _scene;
            if (scene == null || !scene.CancelMessage()) return;
            GordianLog.Info(LogCategories.Event, "The player cancelled the event's message.");
            Changed?.Invoke();
        }

        /// <summary>
        /// Dismisses the line the running event waits on (Confirm on it, or a click), with the page sound: retail plays se15
        /// for each page dismissed, the last one included (#706, 2026-12-06). A page closed by Cancel (<see cref="CancelLine"/>)
        /// or by its own timer plays nothing (retail not checked for Cancel).
        /// </summary>
        public void Confirm()
        {
            var scene = _scene;
            if (scene == null || !scene.IsWaitingForConfirm) return;
            scene.Confirm();
            _menus?.RaiseSoundCue(StockUiSoundCue.MessageDismiss);
            Changed?.Invoke();
        }

        /// <summary>
        /// Starts an event, or holds it until the NPCs whose blocks carry it are in the zone: retail asks the server
        /// for the first one missing (C2S 0x016), one at a time, and starts once all are there (XiEvents InitEvent2).
        /// It waits for every one however long it takes, and holds the character meanwhile (#1037: retail, one NPC
        /// withheld for 5.4 min, never started without it and refused <c>/ja</c> the whole time). A zone change or the
        /// server's cancel ends the wait.
        /// </summary>
        private void BeginStart(CutsceneEventInfo info)
        {
            ReleaseWaitingStart();
            EnsureZoneData(_world?.CurrentZoneId ?? 0);
            int missing = MissingEntities(info);
            if (missing == 0)
            {
                StartEvent(info);
                return;
            }
            GordianLog.Info(LogCategories.Event, $"Event {info.EventPara} waits for {missing} entities it names{(info.FromZoneIn ? " (zone-in)" : string.Empty)}.");
            _waitingStart = info;
            _waitingRequested = 0;
            if (_player != null) _player.IsMovementLocked = true;
            RequestMissing(info);
        }

        /// <summary>Drops a waiting start, if any, and lets the character move again unless an event still runs.</summary>
        private void ReleaseWaitingStart()
        {
            if (_waitingStart == null) return;
            _waitingStart = null;
            if (_scene == null && _player != null) _player.IsMovementLocked = false;
        }

        /// <summary>Counts the NPCs whose blocks carry the event but that are not in the zone.</summary>
        private int MissingEntities(CutsceneEventInfo info)
        {
            int missing = 0;
            foreach (ushort _ in MissingEntityIndices(info)) missing++;
            return missing;
        }

        /// <summary>
        /// Asks the server for the first missing NPC of the event (C2S 0x016, by target index), in its block order, again
        /// every <see cref="EntityRequestRepeatSeconds"/> until it comes, and then for the next: retail's InitEvent2 stops
        /// at the first entity that is not there and asks for it (XiEvents, Event VM Functions), and the request goes in
        /// the client's next outgoing datagram, so the NPCs come one per datagram (#986: the Bastok Markets intro's event 7
        /// asked for its four NPCs one after another, 0.41 s apart, and started on the frame the last arrived, 44-49 frames
        /// after its 0x032 at 30 fps; event 0's zone-in start asked for 14 the same way).
        /// </summary>
        private void RequestMissing(CutsceneEventInfo info)
        {
            foreach (ushort index in MissingEntityIndices(info))
            {
                if (index == _waitingRequested && _waitingRequestSeconds < EntityRequestRepeatSeconds) return;
                GordianLog.Debug(LogCategories.Event, $"Event {info.EventPara} asks for NPC index 0x{index:X3} (C2S 0x016{(index == _waitingRequested ? ", again" : string.Empty)}).");
                _requestEntity?.Invoke(index);
                _waitingRequested = index;
                _waitingRequestSeconds = 0;
                return;
            }
        }

        /// <summary>The target indices of the NPCs whose blocks carry the event but that are not in the zone, in block order.</summary>
        private IEnumerable<ushort> MissingEntityIndices(CutsceneEventInfo info)
        {
            var script = _script;
            var world = _world;
            if (script == null || world == null) yield break;
            foreach (var block in script.Blocks)
            {
                if ((block.ActorId & 0xFF000000) == 0 || block.ActorId >= 0x7F000000 || block.IndexOf(info.EventPara) < 0) continue;
                if (world.TryGetByServerId(block.ActorId, out _)) continue;
                yield return (ushort)(block.ActorId & 0xFFF);
            }
        }

        private void StartEvent(CutsceneEventInfo info)
        {
            if (_scene != null)
            {
                GordianLog.Warn(LogCategories.Event, $"Event {info.EventPara} started while event {_info?.EventPara} runs; the running one is dropped.");
                DropEvent();
            }
            int zoneId = _world?.CurrentZoneId ?? 0;
            EnsureZoneData(zoneId);
            _info = info;
            // 0x034 carries the numbers in NumericParams; 0x033 (string events) carries them in DataParams.
            bool numeric = Array.Exists(info.NumericParams, v => v != 0) || !Array.Exists(info.DataParams, v => v != 0);
            _zone.SetParameters(numeric ? info.NumericParams : Array.ConvertAll(info.DataParams, v => unchecked((int)v)));
            _zone.Selection = 0;
            _zone.EndParameter = 0;

            var scene = CreateScene(info);
            if (scene == null)
            {
                GordianLog.Warn(LogCategories.Event, $"No script for event {info.EventPara} of actor 0x{info.UniqueNo:X8} in zone {zoneId}; ending it.");
                EventNotPlayed?.Invoke();
                SendEnd(info, 0);
                return;
            }
            var blocks = new List<string>(scene.Actors.Count);
            foreach (var v in scene.Actors) blocks.Add(v.CarriesEvent ? $"0x{v.EntityServerId:X8}" : $"0x{v.EntityServerId:X8} (catch-all)");
            GordianLog.Info(LogCategories.Event, $"Running event {info.EventPara} of actor 0x{info.UniqueNo:X8} on {scene.Actors.Count} entities: {string.Join(", ", blocks)}.");
            _receivePending = false;
            _passwordAnswerPending = false;
            _recipePending = false;
            _scene = scene;
            _dialogMessageId = null;
            MarkParticipants(scene);
            ApplyCutsceneFlags(scene, (CutsceneFlags)info.Mode);
            if (_player != null) _player.IsMovementLocked = true;
            // Retail stops sending C2S 0x015 once the script runs (#991).
            _progression?.MarkEventRunning(info);
            EventBegan?.Invoke(scene, info);
            Changed?.Invoke();
        }

        /// <summary>
        /// NO_PCS / NO_NPCS: the other players, or the NPCs and monsters, that take no part in the event are not drawn
        /// while it runs (those that arrive later are sorted as they come, <see cref="SortArrivals"/>). The script's own
        /// mode mask (0x38) can hide more, <see cref="ApplyEventMode"/>.
        /// </summary>
        private void ApplyCutsceneFlags(EventScene scene, CutsceneFlags flags)
        {
            _flags = flags;
            int hidden = SortArrivals(scene);
            GordianLog.Info(LogCategories.Event, $"Cutscene flags 0x{(uint)flags:X}: {hidden} entities outside the event hidden.");
        }

        /// <summary>
        /// Sorts the entities not seen yet since the event started: one taking part is marked as such and gets the pose,
        /// hide flag, look and size its script gave it before it arrived (a zone-in intro's NPCs arrive seconds after its
        /// start); any other is hidden when the server's cutscene flags or the script's 0x38 mask say so (NO_PCS /
        /// NO_NPCS, <see cref="HidingFlags"/>). Returns how many it hid.
        /// </summary>
        private int SortArrivals(EventScene scene)
        {
            var world = _world;
            if (world == null) return 0;
            uint self = _player?.ServerId ?? 0;
            int hidden = 0;
            foreach (var entity in world.GetAllEntities())
            {
                if (!_sorted.Add(entity.ServerId) || entity.ServerId == self) continue;
                if (scene.FindActor(entity.ServerId) != null)
                {
                    JoinEvent(entity);
                    if (_pendingPoses.Remove(entity.ServerId, out var pose))
                    {
                        entity.EventPose = pose;
                        _staged.Add(entity.ServerId);
                    }
                    if (_pendingHidden.Remove(entity.ServerId, out bool isHidden))
                    {
                        entity.IsEventHidden = isHidden;
                        _staged.Add(entity.ServerId);
                    }
                    if (_pendingKeepHeight.Remove(entity.ServerId, out bool keepsHeight))
                    {
                        entity.KeepsEventHeight = keepsHeight;
                        _staged.Add(entity.ServerId);
                    }
                    if (_pendingHidesName.Remove(entity.ServerId, out bool hidesName))
                    {
                        entity.HidesEventName = hidesName;
                        _staged.Add(entity.ServerId);
                    }
                    if (_pendingRenderFlags.Remove(entity.ServerId, out var renderFlags))
                    {
                        entity.EventRenderFlags = (entity.EventRenderFlags | renderFlags.Set) & ~renderFlags.Clear;
                        _staged.Add(entity.ServerId);
                    }
                    if (_pendingAppearance.Remove(entity.ServerId, out var changes))
                    {
                        foreach (var change in changes) Dress(entity, change);
                    }
                    if (_pendingModelSize.Remove(entity.ServerId, out int size)) Resize(entity, size);
                    continue;
                }
                if (!IsHiddenBy(entity, HidingFlags)) continue;
                HideOutsider(entity);
                hidden++;
            }
            return hidden;
        }

        /// <summary>Whether the flags hide an entity outside the event: NO_PCS another player, NO_NPCS anything else.</summary>
        private static bool IsHiddenBy(WorldEntity entity, CutsceneFlags flags) =>
            (flags & (entity.Type == EntityType.Player ? CutsceneFlags.NoPcs : CutsceneFlags.NoNpcs)) != 0;

        private void HideOutsider(WorldEntity entity)
        {
            entity.IsEventHidden = true;
            _staged.Add(entity.ServerId);
            _flagHidden.Add(entity.ServerId);
        }

        /// <summary>
        /// Follows the mode mask the script set with 0x38 (<see cref="EventScene.EventModeLocal"/>): when its NO_PCS /
        /// NO_NPCS bits change, the entities outside the event that the flags now hide are hidden, and the ones they hid
        /// and no longer hide are shown again (the Southern San d'Oria intro sets 0x13 for its aerial shots and 0x03 when
        /// the player walks in). Rabao event 155 sets 0x13 and so hides the in-zone Jourdenaux, who has no part in it,
        /// while his stand-in plays the scene; the maintainer's retail check shows one Jourdenaux (2026-11-29, #704).
        /// The bits are LandSandBoat's <c>cutscene_flag</c> ones, as the server's start flags.
        /// </summary>
        private void ApplyEventMode(EventScene scene)
        {
            if (((CutsceneFlags)scene.EventModeLocal & CutsceneFlags.NoPcs) != 0) _hidesStatusIcons = true;
            var mode = (CutsceneFlags)scene.EventModeLocal & (CutsceneFlags.NoPcs | CutsceneFlags.NoNpcs);
            if (mode == _modeFlags) return;
            _modeFlags = mode;
            var world = _world;
            if (world == null) return;
            uint self = _player?.ServerId ?? 0;
            var flags = HidingFlags;
            int hidden = 0, shown = 0;
            foreach (var entity in world.GetAllEntities())
            {
                if (entity.ServerId == self || scene.FindActor(entity.ServerId) != null || _scriptHides.Contains(entity.ServerId)) continue;
                _sorted.Add(entity.ServerId);
                bool hides = IsHiddenBy(entity, flags);
                if (hides && !_flagHidden.Contains(entity.ServerId))
                {
                    HideOutsider(entity);
                    hidden++;
                }
                else if (!hides && _flagHidden.Remove(entity.ServerId))
                {
                    entity.IsEventHidden = false;
                    shown++;
                }
            }
            GordianLog.Info(LogCategories.Event, $"Event mode 0x{scene.EventModeLocal:X4} (flags 0x{(uint)flags:X}): {hidden} entities outside the event hidden, {shown} shown.");
        }

        /// <summary>Gives an entity the 0xB6 sub 0x0F model size for the event, in hundredths (<see cref="WorldEntity.EventModelScale"/>).</summary>
        private void Resize(WorldEntity entity, int percent)
        {
            entity.EventModelScale = percent * 0.01f;
            _staged.Add(entity.ServerId);
            GordianLog.Debug(LogCategories.Event, $"Event size of 0x{entity.ServerId:X8} ({entity.Name}): {percent}%.");
        }

        /// <summary>Puts a 0xB6 look change on an entity for the event (<see cref="WorldEntity.EventAppearance"/>).</summary>
        private void Dress(WorldEntity entity, EventAppearanceChange change)
        {
            var look = change.ApplyTo(entity.DrawnAppearance);
            entity.EventAppearance = look;
            _staged.Add(entity.ServerId);
            GordianLog.Debug(LogCategories.Event, $"Event look of 0x{entity.ServerId:X8} ({entity.Name}): " +
                (look.ModelId > 0 ? $"model {look.ModelId}" : $"race look 0x{look.FaceModel:X4}, gear {string.Join(" ", Array.ConvertAll(look.GrapIdTable, g => g.ToString("X4")), 1, look.GrapIdTable.Length - 1)}") + ".");
        }

        /// <summary>
        /// Gives every entity the event placed or hid back to the world (retail's ~XiEvent resets the event state), ends
        /// the HUD's cutscene mode and lets the clock and weather go if the script did not.
        /// </summary>
        private void ClearStaging()
        {
            _playerPoseZone = 0;
            _playerStagedAway = false;
            _playerStageHidden = false;
            _cutsceneHud = false;
            _hidesStatusIcons = false;
            _eventText = null;
            _pendingPoses.Clear();
            _pendingHidden.Clear();
            _pendingKeepHeight.Clear();
            _pendingHidesName.Clear();
            _pendingRenderFlags.Clear();
            _pendingAppearance.Clear();
            _pendingModelSize.Clear();
            _sorted.Clear();
            _flagHidden.Clear();
            _scriptHides.Clear();
            _flags = 0;
            _modeFlags = 0;
            UnlockEnvironment();
            if (_world != null)
            {
                _world.EventZoneId = 0;
                _world.EventActorsRemade = false;
                // A room the event opened (0x75 sub 0) closes with it; one the player walked into stays by its position.
                _world.SubMap.CloseIndoorRoom();
            }
            Presentation.Reset();
            foreach (var entity in _banked)
            {
                entity.Animation.ClearEventMotionBanks();
                entity.Animation.EnqueueAction(new ActionRequest
                {
                    ActorId = entity.ServerId,
                    Motion = ActionMotion.EventMotionStop,
                    Routine = string.Empty,
                    ReceivedTimestamp = entity.Animation.Now,
                });
            }
            _banked.Clear();
            _sceneMotions.Clear();
            foreach (var entity in _colored) entity.ActorColor.Reset();
            _colored.Clear();
            var world = _world;
            if (world != null)
            {
                foreach (uint id in _staged)
                {
                    if (!world.TryGetByServerId(id, out var entity)) continue;
                    if (entity.EventPose is { } pose && id != (_player?.ServerId ?? 0)
                        && Vector2.Distance(new Vector2(pose.Position.X, pose.Position.Z), new Vector2(entity.TargetPosition.X, entity.TargetPosition.Z)) > EventReturnSnapDistance)
                    {
                        // Back where the server has it at once, not walked there from the event's spot. An actor the event
                        // only turned (Deraquien facing the player) turns back smoothly instead (EntityRenderer), as in retail.
                        entity.SnapToTargetPending = true;
                        entity.RenderHeadingRadians = entity.HeadingRadians;
                    }
                    entity.EventPose = null;
                    entity.EventLook = null;
                    entity.EventHeadTurnSpeed = 0;
                    entity.EventTurnSpeed = 0;
                    entity.EventAlpha = WorldEntity.OpaqueEventAlpha;
                    entity.ActorColor.Reset();
                    entity.IsEventHidden = false;
                    entity.KeepsEventHeight = false;
                    entity.HidesEventName = false;
                    entity.EventRenderFlags = EventRenderFlags.None;
                    entity.EventStatus = 0;
                    entity.EventMount = null;
                    entity.EventAppearance = null;
                    entity.EventModelScale = 0;
                }
            }
            _staged.Clear();
        }

        /// <summary>
        /// The entities an event runs on (XiEvents "Event VM Functions.md", InitEvent2 and XiEventInit): every actor
        /// block that carries the event id, or the 0xFFFE catch-all, gets its own VM on its entity, all in one scene on
        /// the shared work zone. The player's block (0x7FFFFFF0) runs on the local player, the party codes on the party
        /// member in that slot (skipped when the slot is empty), any other block on the NPC with its server id. An NPC's
        /// event usually lives in its own block; a zone-in cutscene often puts a few bytes in the player's block and the
        /// scene in an NPC's (Bastok Mines event 1: 8 bytes in the player's block, 1,837 in NPC 0x010EA001's and short
        /// staging parts in 20 others; Northern San d'Oria event 878: Anilla's block directs, seven others toggle render
        /// flags). In the retail intro zones only the player's block has a catch-all, a bare 0x00. The zone's block
        /// (0x7FFFFFFF) runs the event, as its owner, only when no entity carries it. Null when nothing runs it.
        /// </summary>
        private EventScene? CreateScene(CutsceneEventInfo info)
        {
            var script = _script;
            if (script == null) return null;
            var scene = new EventScene(_zone) { PlayerServerId = _player?.ServerId ?? 0 };
            bool carried = false;
            foreach (var block in script.Blocks)
            {
                if (block.ActorId == EventBlock.ZoneActor) continue;
                bool carries = block.IndexOf(info.EventPara) >= 0;
                if (!carries && block.IndexOf(EventBlock.AnyEventId) < 0) continue;
                if (!TryResolveBlockActor(block.ActorId, info, out uint serverId, out ushort index)) continue;
                if (scene.FindActor(serverId) != null) continue; // one event object per entity
                _ = new EventVm(block, info.EventPara, scene, this, serverId, index);
                carried |= carries;
            }
            if (!carried && script.TryGetBlock(EventBlock.ZoneActor, out var zone) &&
                (zone.IndexOf(info.EventPara) >= 0 || zone.IndexOf(EventBlock.AnyEventId) >= 0))
            {
                _ = new EventVm(zone, info.EventPara, scene, this, info.UniqueNo, info.ActIndex);
                carried = zone.IndexOf(info.EventPara) >= 0;
            }
            if (!carried) GordianLog.Warn(LogCategories.Event, $"No block carries event {info.EventPara}; only catch-all events run.");
            return scene.Actors.Count > 0 ? scene : null;
        }

        /// <summary>The local player's target index, from its world entity (0 before it is known).</summary>
        private ushort PlayerIndex()
        {
            uint id = _player?.ServerId ?? 0;
            return id != 0 && _world != null && _world.TryGetByServerId(id, out var entity) ? entity.TargetIndex : (ushort)0;
        }

        /// <summary>The entity an actor block runs on (XiEvents GetActorNum); false for an empty party slot.</summary>
        private bool TryResolveBlockActor(uint actor, CutsceneEventInfo info, out uint serverId, out ushort index)
        {
            var player = _player;
            if (actor is EventBlock.PlayerActor or 0x7FFFFFC0)
            {
                // The local player; before the session knows its id, the event's owner (who is the player then).
                bool known = player != null && player.ServerId != 0;
                serverId = known ? player!.ServerId : info.UniqueNo;
                index = known ? PlayerIndex() : info.ActIndex;
                return true;
            }
            if (EventVm.TryGetPartySlot(actor, out int party, out int slot))
            {
                return TryGetPartyMember(party, slot, out serverId, out index);
            }
            serverId = actor;
            index = (ushort)(actor & 0xFFF);
            return true;
        }

        /// <summary>Loads the zone's scripts and dialog table once per zone (called from the game tick and the network thread).</summary>
        private void EnsureZoneData(int zoneId)
        {
            lock (_sync)
            {
                DropStaleData();
                if (_scriptZone == zoneId) return;
                _scriptZone = zoneId;
                _script = null;
                _dialog = null;
                var loader = Loader;
                if (loader == null)
                {
                    GordianLog.Warn(LogCategories.Event, "No DAT loader is set; events cannot run.");
                    return;
                }
                try
                {
                    var scriptBytes = loader(ZoneEventScript.GetFileId(zoneId));
                    if (scriptBytes != null) _script = ZoneEventScript.Parse(scriptBytes);
                    var dialogBytes = loader(ZoneDialogTable.GetFileId(zoneId));
                    if (dialogBytes != null) _dialog = ZoneDialogTable.Parse(dialogBytes);
                    GordianLog.Info(LogCategories.Event, $"Zone {zoneId}: {_script?.Blocks.Count ?? 0} event blocks, {_dialog?.Count ?? 0} dialog messages.");
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Event, $"Failed to load the event data of zone {zoneId}: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// After a resource cache clear (a VFS reload or <c>/reloaddats</c>, #374) the zone's scripts, its dialog and the
        /// Unity messages are read again on next use. Call under the lock.
        /// </summary>
        private void DropStaleData()
        {
            int generation = ZoneDatLoader.Generation;
            if (generation == _dataGeneration) return;
            _dataGeneration = generation;
            _scriptZone = -1;
            _script = null;
            _dialog = null;
            _unityMessages = null;
            _unityMessagesLoaded = false;
        }

        /// <summary>The zone's dialog table (loaded on demand), for the direct messages.</summary>
        private ZoneDialogTable? Dialog(int zoneId)
        {
            EnsureZoneData(zoneId);
            return _dialog;
        }

        private void FinishEvent(EventScene scene)
        {
            var info = _info;
            if (info != null) EventEnded?.Invoke(info, scene.IsCancelled ? EventEndReason.Player : EventEndReason.Finished);
            _scene = null;
            _info = null;
            CloseQueryMenu();
            CloseEventWindows();
            _eventMap = EventMapState.Closed;
            ReleaseParticipants();
            KeepPlayerEventPlacement();
            ClearStaging();
            EndEventSound();
            // A start that waits for its NPCs keeps the character held (#1037).
            if (_waitingStart == null && _player != null) _player.IsMovementLocked = false;
            // The end value is the shared work zone's, unless a query was cancelled.
            if (info != null) SendEnd(info, scene.EndParameter);
            Changed?.Invoke();
        }

        /// <summary>
        /// The player stays where the event left it (#338): a script that walks the player (opcode 0x1F, Port Jeuno's
        /// "Door:Arrivals Entrance" event 54 walking the player through the customs door) or turns it moves the player's own
        /// position, which the locomotion loop then reports to the server (C2S 0x015), as retail does. Settled onto the floor
        /// there, since an event's heights are drawn on the floor below them. Not for an event dropped by a zone change, nor
        /// for a pose set in a stage zone (#459).
        /// </summary>
        private void KeepPlayerEventPlacement()
        {
            var player = _player;
            if (player == null || _world == null || !_world.TryGetByServerId(player.ServerId, out var self)) return;
            // Not a pose from a stage zone (#459: Pso'Xja's event 2); retail leaves the player where it stood.
            if (_playerPoseZone != 0) return;
            // Not a scene that stages the player away from where it stands (#459 round 5): Port Jeuno's event 324 puts
            // the player at (-56.4, 0, 0.2) and walks it there; retail leaves the player where it stood. The customs door
            // (event 54) places the player at the door it stands at (0x37) and walks it a few metres through, and keeps that.
            if (_playerStagedAway) return;
            KeepEventPlacement(player, self);
        }

        /// <summary>Queues the player's move to its event pose, if it has one (<see cref="KeepPlayerEventPlacement"/>).</summary>
        internal static void KeepEventPlacement(LocalPlayerState player, WorldEntity self)
        {
            if (self.EventPose is not { } pose) return;

            byte direction = DirectionOf(pose.Heading);
            bool moved = Vector3.DistanceSquared(pose.Position, self.Position) > 0.0001f;
            if (!moved && direction == self.Direction) return;
            player.RequestPositionCorrection(moved ? pose.Position : null, direction);
            if (moved) player.RequestGroundSettle();
            GordianLog.Info(LogCategories.Event, $"Player kept at the event's placement ({pose.Position.X:F2}, {pose.Position.Y:F2}, {pose.Position.Z:F2}), direction {direction}.");
        }

        /// <summary>The wire direction (256 steps, 0 = East) of a heading in radians.</summary>
        internal static byte DirectionOf(float heading)
        {
            int steps = (int)MathF.Round(heading / MathF.Tau * 256.0f);
            return (byte)(((steps % 256) + 256) % 256);
        }

        private void DropEvent()
        {
            if (_scene != null && _info is { } dropped) EventEnded?.Invoke(dropped, EventEndReason.Server);
            _scene = null;
            _info = null;
            CloseQueryMenu();
            CloseEventWindows();
            _eventMap = EventMapState.Closed;
            ReleaseParticipants();
            ClearStaging();
            EndEventSound();
            if (_player != null) _player.IsMovementLocked = false;
            Changed?.Invoke();
        }

        /// <summary>
        /// Marks the entities of the event as taking part (<see cref="WorldEntity.IsInEvent"/>), so the renderer draws
        /// them even when the server hides them: the cutscene-only NPCs of an intro.
        /// </summary>
        private void MarkParticipants(EventScene scene)
        {
            var world = _world;
            if (world == null) return;
            foreach (var actor in scene.Actors)
            {
                if (world.TryGetByServerId(actor.EntityServerId, out var entity)) JoinEvent(entity);
            }
        }

        /// <summary>
        /// Marks an entity as taking part in the event. One the server hides (a cutscene-only NPC) starts the event with
        /// its event hide flag set, so it stays out of sight until the script shows it (0x4E 00 / 0x22 00): the Southern
        /// San d'Oria intro places the returning knights at its start and shows them only for their scene (the
        /// maintainer's retail recording: absent at 1:21, walking in at 1:50), with no script hiding them before; the
        /// Windurst Woods intro shows the hidden Nanaa Mihgo the same way. Retail's mapping from the server's hide state to
        /// Render.Flags0 bit 17 is inferred from these scripts.
        /// </summary>
        private void JoinEvent(WorldEntity entity)
        {
            if (entity.IsInEvent) return;
            entity.IsInEvent = true;
            _participants.Add(entity);
            // #583: what each actor is as the event starts (look, motion flags), so a retail log shows how an actor that does
            // not move differs from LandSandBoat's. One line per actor and event.
            var look = entity.Appearance;
            GordianLog.Info(LogCategories.Event, $"Event actor 0x{entity.ServerId:X8} ({entity.Name}): " +
                (look.ModelId > 0 ? $"fixed model {look.ModelId}" : $"race look 0x{look.FaceModel:X4}") +
                $", MotStopFlag {(entity.IsMotionStopped ? "set" : "clear")}, status {entity.AnimationState}, sub {entity.AnimationSub}" +
                $"{(entity.IsHidden ? ", hidden" : string.Empty)}.");
            if (entity.IsHidden && !entity.IsShownToPlayer && entity.ServerId != (_player?.ServerId ?? 0))
            {
                entity.IsEventHidden = true;
                _staged.Add(entity.ServerId);
                GordianLog.Debug(LogCategories.Event, $"Event actor 0x{entity.ServerId:X8} ({entity.Name}) is hidden by the server: hidden until the event shows it.");
            }
        }

        /// <summary>
        /// The event is over: its entities follow the server's state again, so the cutscene-only NPCs, which the server
        /// keeps hidden, disappear (retail restores an entity's own state when its event object is destroyed).
        /// </summary>
        private void ReleaseParticipants()
        {
            foreach (var entity in _participants) entity.IsInEvent = false;
            _participants.Clear();
        }

        private void SendEnd(CutsceneEventInfo info, uint endParameter)
        {
            GordianLog.Info(LogCategories.Event, $"Event {info.EventPara} ended with 0x{endParameter:X}.");
            _ = _module?.SendEventEndAsync(info.UniqueNo, endParameter, info.ActIndex, 0, info.EventNum, info.EventPara);
        }

        #region Messages

        private string EntityName(uint serverId, ushort index)
        {
            if (serverId == 0 || (_player != null && serverId == _player.ServerId)) return _playerName();
            if (_world != null)
            {
                if (_world.TryGetByServerId(serverId, out var entity) && !string.IsNullOrEmpty(entity.Name)) return entity.Name;
                if (index != 0 && _world.TryGetByTargetIndex(index, out entity) && !string.IsNullOrEmpty(entity.Name)) return entity.Name;
            }
            return "???";
        }

        /// <summary>
        /// The name of the entity with this server id (a 0x18 n dialog code: "The synergy furnace is currently in use by
        /// {18 01}."), from the player, the zone's entities or the party list; null when not known.
        /// </summary>
        private string? EntityNameById(uint serverId)
        {
            if (serverId == 0) return null;
            if (_player != null && serverId == _player.ServerId) return _playerName();
            if (_world != null && _world.TryGetByServerId(serverId, out var entity) && !string.IsNullOrEmpty(entity.Name)) return entity.Name;
            if (_party != null)
            {
                foreach (var member in _party.Members)
                {
                    if (member.ServerId == serverId && !string.IsNullOrEmpty(member.Name)) return member.Name;
                }
            }
            return null;
        }

        /// <summary>
        /// Party / alliance member n of a 0x19 n dialog code ("Whose Mog House will you visit?" lists {19 01}-{19 11}):
        /// the event VM's 18 party slots (XiEvents InitEvent2 / GetActorNum, <see cref="TryGetPartyMember"/>), 0 the
        /// player, 1-5 the rest of the player's party, 6-11 and 12-17 the alliance's other parties. Null for an empty slot.
        /// </summary>
        private string? PartyMemberName(int n)
        {
            if (n < 0 || n >= EventVm.PartySlots) return null;
            if (n == 0) return _playerName();
            if (!TryGetPartyMember(n / 6, n % 6, out uint serverId, out _)) return null;
            return EntityNameById(serverId);
        }

        /// <summary>The entity a line is spoken by (0 = the player), resolved as <see cref="EntityName"/> does, or null.</summary>
        private WorldEntity? SpeakingEntity(uint serverId, ushort index)
        {
            if (_world == null) return null;
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (serverId != 0 && _world.TryGetByServerId(serverId, out var entity)) return entity;
            return index != 0 && _world.TryGetByTargetIndex(index, out entity) ? entity : null;
        }

        private IEventMessageContext EventContext(string npcName) =>
            new WorkZoneContext(this, _zone, _playerName(), npcName, PlayerIsFemale(), _info?.StringParams);

        /// <summary>
        /// The player's sex from its look's race byte (1/2 Hume, 3/4 Elvaan, 5/6 Tarutaru male/female, 7 Mithra, 8 Galka),
        /// or null before the look is known.
        /// </summary>
        private bool? PlayerIsFemale()
        {
            uint id = _player?.ServerId ?? 0;
            if (id == 0 || _world == null || !_world.TryGetByServerId(id, out var entity)) return null;
            return ((entity.Appearance.FaceModel >> 8) & 0xFF) switch
            {
                1 or 3 or 5 or 8 => false,
                2 or 4 or 6 or 7 => true,
                _ => null,
            };
        }

        private static string? ResolveName(byte kind, int id) => NameResolver?.Invoke(kind, id);

        /// <summary>The code of a spell's name from a number parameter in the zone dialog tables (xi-tools EVENT_SPELL_NAME).</summary>
        internal const byte EventSpellNameCode = 0x11;

        /// <summary>
        /// Names the action-name codes of the zone dialog lines: <see cref="EventSpellNameCode"/> n, the spell whose id is
        /// number n, from the client's spell name table (<see cref="Gordian.Engine.Actions.ActionCatalog.SpellName"/>).
        /// LandSandBoat's trust NPCs send the trust's spell id as number 1 of YOU_LEARNED_TRUST, "You learned Trust:
        /// {11 01}!", which retail prints as "You learned Trust: Valaineral!" (#757; retail on local LSB, 2026-12-03).
        /// Null for other codes, or when the name is not known.
        /// </summary>
        internal static string? DialogActionName(byte code, int id, Gordian.Engine.Actions.ActionCatalog? catalog) =>
            code == EventSpellNameCode ? catalog?.SpellName(id) : null;

        /// <summary><see cref="DialogActionName(byte, int, Gordian.Engine.Actions.ActionCatalog?)"/> with this controller's catalog.</summary>
        private string? DialogActionName(byte code, int id) =>
            DialogActionName(code, id, (_actionCatalog ?? Gordian.Engine.Actions.ActionCatalog.Provider)?.Invoke());

        /// <summary>
        /// How many lines each log window had received (<see cref="StockUiChatLog.AddedCount"/>) before the event line now waiting
        /// for Confirm was printed: the lines after it are that dialog, which the log never shrinks below (#369). Only the event's
        /// own lines move it; a zone message printed while the line waits (S2C 0x036 / 0x02A) does not (#1360).
        /// </summary>
        public (long Window1, long Window2) DialogLogMark => (Volatile.Read(ref _dialogMark1), Volatile.Read(ref _dialogMark2));

        /// <summary>
        /// How many lines each log window had received once the event line now waiting for Confirm was printed: the lines after
        /// this are the ones printed below it, and the newest line before it carries the page-wait arrow (#1360). Equal to
        /// <see cref="DialogLogMark"/> in a window the line did not go to.
        /// </summary>
        public (long Window1, long Window2) DialogLogEnd => (Volatile.Read(ref _dialogEnd1), Volatile.Read(ref _dialogEnd2));

        private long _dialogMark1, _dialogMark2, _dialogEnd1, _dialogEnd2;

        /// <summary>
        /// Prints the event's own line, marking where it starts and ends in each log window (<see cref="DialogLogMark"/>,
        /// <see cref="DialogLogEnd"/>); with no lines (the event message mode shows the line on the screen) both marks
        /// close on the log's newest line.
        /// </summary>
        private void PrintEventLines(IReadOnlyList<ChatLogText> lines, string? speaker)
        {
            var chat = _chat;
            if (chat == null) return;
            Volatile.Write(ref _dialogMark1, chat.Log.AddedCount(1));
            Volatile.Write(ref _dialogMark2, chat.Log.AddedCount(2));
            PrintLines(lines, speaker, ChatLogChannel.Dialog);
            Volatile.Write(ref _dialogEnd1, chat.Log.AddedCount(1));
            Volatile.Write(ref _dialogEnd2, chat.Log.AddedCount(2));
        }

        /// <summary>
        /// Where a message breaks, retail starts each following line two spaces in: under a named speaker (#1014: Olwyn and
        /// Visala in Bastok Markets, Pulloie in #519, local LSB) and in a message with no name shown too (#1489: "Come back
        /// after sorting your inventory." under "You cannot obtain the rabbit mantle.", and the mission line ending
        /// "Dismissed.", Bastok Mines and Port Bastok, local LSB, 2026-12-20). Zone messages of some
        /// types stay at the edge (<see cref="IndentsFollowingLines"/>).
        /// </summary>
        public const string SpeechContinuationIndent = StockUiChatLog.ContinuationIndent;

        /// <summary>
        /// The chat mode the client prints a zone message (S2C 0x036 / 0x02A / 0x027 / 0x043) of this <paramref name="type"/> in;
        /// 0 for 8 and up, which are not in its table. Packet structure referenced from XiPackets
        /// (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0036 and 0x002A).
        /// </summary>
        public static byte ChatModeOf(byte type) => type switch
        {
            0 => 0x8E,
            1 or 5 => 0xA1,
            2 => 0x90,
            3 => 0x91,
            4 => 0x92,
            6 => 0x94,
            7 => 0x95,
            _ => 0,
        };

        /// <summary>
        /// Whether a zone message of this <paramref name="type"/> starts its following lines <see cref="SpeechContinuationIndent"/>
        /// in, by its chat mode (<see cref="ChatModeOf"/>): 0x8E, 0x90 and 0x91 (types 0, 2 and 3) do, the others stay at the
        /// edge, with a speaker's name or without. "Global balance of power:" / "1st: San d'Oria" sent with every type 0-8 on
        /// retail (Port Bastok, local LSB, 2026-12-24, #1523).
        /// </summary>
        public static bool IndentsFollowingLines(byte type) => ChatModeOf(type) is 0x8E or 0x90 or 0x91;

        /// <summary>
        /// Prints the lines of a message; the first carries the speaker's name when there is one, the rest are indented unless
        /// <paramref name="indent"/> is false. <paramref name="tint"/> and <paramref name="type"/>, when set, are
        /// used instead of the channel's colour and Log page type.
        /// </summary>
        private void PrintLines(IReadOnlyList<ChatLogText> lines, string? speaker, ChatLogChannel channel, bool indent = true, UiColor? tint = null,
            ChatLogType? type = null)
        {
            var chat = _chat;
            if (chat == null) return;
            bool named = !string.IsNullOrEmpty(speaker);
            for (int i = 0; i < lines.Count; i++)
            {
                var line = i > 0 ? (indent ? lines[i].Prefixed(SpeechContinuationIndent) : lines[i])
                    : named ? lines[i].Prefixed($"{speaker} : ") : lines[i];
                chat.Log.Add(new ChatLogLine(channel, line, DateTime.Now, type: type) { Tint = tint });
            }
        }

        private void OnDialogMessage(DialogMessageInfo message)
        {
            var dialog = Dialog(_world?.CurrentZoneId ?? 0);
            var decoded = dialog?.GetMessage(message.MessageId);
            if (decoded == null)
            {
                GordianLog.Warn(LogCategories.Dialog, $"Zone message {message.MessageId} is not in the dialog table.");
                return;
            }
            string speaker = message.HideName ? string.Empty
                : !string.IsNullOrEmpty(message.Name) ? message.Name
                : EntityName(message.UniqueNo, message.ActIndex);
            var context = new SimpleMessageContext(message.Numbers, _playerName(), speaker, ResolveName, PartyMemberName, EntityNameById)
            {
                Strings = message.Strings,
                ActionNames = DialogActionName,
            };
            var lines = EventMessageFormatter.FormatRichLines(decoded, context);
            // With the name hidden too: the NPC conversations row ("Obtained key item:" is white, #1347), unless the type's chat
            // mode has no row: always Window 1, in the mode's fixed colour (0xA1, the conquest tally's grey) if it has one (#1523).
            // PROVISIONAL: mode 0 (types 8 and up) is white on retail, taken to be the NPC conversations row's.
            byte mode = ChatModeOf(message.Type);
            bool hasRow = StockUiTextColors.FontColorForCode(mode) != null;
            PrintLines(lines, speaker, ChatLogChannel.Dialog, IndentsFollowingLines(message.Type),
                hasRow ? null : StockUiTextColors.ForCode(mode), hasRow ? null : ChatLogType.Unlisted);
        }

        #endregion

        #region IEventVmHost

        /// <summary>
        /// A prompt message stays open until the player confirms it: retail holds the character and shows a "waiting"
        /// arrow by the line (the maintainer's second recording, 2026-09-28, without the Enternity addon that had
        /// auto-confirmed the first one).
        /// </summary>
        public const double PromptOpenSeconds = double.PositiveInfinity;

        double IEventVmHost.PrintMessage(int messageId, EventSpeaker speaker, uint speakerServerId, ushort speakerIndex)
        {
            var decoded = _dialog?.GetMessage(messageId);
            if (decoded == null)
            {
                GordianLog.Warn(LogCategories.Dialog, $"Event message {messageId} is not in the dialog table.");
                return 0;
            }
            string name = speaker == EventSpeaker.Entity ? EntityName(speakerServerId, speakerIndex) : string.Empty;
            var rich = EventMessageFormatter.FormatRichLines(decoded, EventContext(name));
            var lines = rich.ConvertAll(l => l.Text);
            _talker = null;
            if (speaker == EventSpeaker.Entity && SpeakingEntity(speakerServerId, speakerIndex) is { } talker)
            {
                // The mouth flaps by the line's length (retail EventMessDecodePutMoute, XiEvents OpCodes/0x001D).
                int shownCharacters = 0;
                foreach (string line in lines) shownCharacters += line.Length;
                talker.Speak(FaceMotion.FlapsFor(shownCharacters));
                _talker = talker;
            }
            if (_cutsceneHud)
            {
                // The event message mode shows the line on the screen, not in the log.
                var shown = new List<string>(lines.Count);
                for (int i = 0; i < lines.Count; i++) shown.Add(i == 0 && name.Length > 0 ? $"{name} : {lines[i]}" : lines[i]);
                // The line's own position (0x02 code), else the mode's values.
                var (x, y) = decoded.Position ?? (_eventTextX, _eventTextY);
                _eventText = new EventScreenText(shown, x, y);
                // Nothing goes to the log: the marks close on its newest line, so no older line keeps the log's floor.
                PrintEventLines(Array.Empty<ChatLogText>(), null);
            }
            else
            {
                PrintEventLines(rich, speaker == EventSpeaker.Entity ? name : null);
            }
            int length = 0;
            foreach (string line in lines) length += line.Length;
            _dialogMessageId = messageId;
            _dialogPrompt = decoded.AutoCloseSeconds == null && decoded.HasPrompt;
            GordianLog.Debug(LogCategories.Dialog, $"Event message {messageId} ({length} chars, prompt={decoded.HasPrompt}, closes after {decoded.AutoCloseSeconds?.ToString() ?? "-"} s): {(lines.Count > 0 ? lines[0] : string.Empty)}");
            // A timed message (0x7F 0x34 n) closes by itself; a prompt waits for Confirm.
            if (decoded.AutoCloseSeconds is int seconds) return seconds;
            return decoded.HasPrompt ? PromptOpenSeconds : 0;
        }

        void IEventVmHost.OpenQuery(int messageId, int defaultIndex, uint hiddenMask)
        {
            _queryResult = 0;
            var decoded = _dialog?.GetMessage(messageId);
            var menus = _menus;
            if (decoded == null || menus == null)
            {
                GordianLog.Warn(LogCategories.Dialog, $"Query message {messageId} is not available; the query is cancelled.");
                _queryResult = 255;
                return;
            }
            var (richComments, choices) = EventMessageFormatter.FormatQueryOptions(decoded, EventContext(string.Empty));
            var comments = new List<string>(richComments.Count);
            foreach (var comment in richComments) comments.Add(comment.Text);
            var options = new List<StockUiQueryOption>();
            int cursor = 0;
            for (int i = 0; i < choices.Count; i++)
            {
                if (((hiddenMask >> i) & 1) != 0) continue;
                if (i == defaultIndex) cursor = options.Count;
                var (text, itemId) = choices[i];
                // An item's name keeps its colour (green) and the option its item, for the item info window (#1033).
                options.Add(new StockUiQueryOption(i + 1, text.Text, Runs: text.Runs, ItemId: itemId));
            }
            if (options.Count == 0)
            {
                _queryResult = 255;
                return;
            }
            _queryStart = Environment.TickCount;
            _dialogMessageId = messageId;
            // An event that forbids cancelling its lines (0x42) forbids backing out of its questions too (#1076).
            bool refusesCancel = _scene is { MessageCancelAllowed: false };
            _queryMenu = menus.OpenQuery(comments, options, cursor, result => _queryResult = result, refusesCancel: refusesCancel);
            if (_queryMenu == null) _queryResult = 255;
        }

        int IEventVmHost.QueryResult => _queryResult;

        void IEventVmHost.PressQuery()
        {
            if (_queryMenu is { } query && _menus?.PressQuery(query) == true)
            {
                GordianLog.Info(LogCategories.Dialog, $"Query {_dialogMessageId} answered by the event ({_queryResult}).");
            }
            else
            {
                // No open query, or its cursor on no option or a greyed one: the query stays open (as Confirm would leave it).
                GordianLog.Debug(LogCategories.Dialog, $"Event's query press refused: query {_dialogMessageId}, open {_queryMenu != null}.");
            }
        }

        void IEventVmHost.ShowItemInfo(ushort itemId) => _menus?.ShowEventItem(itemId);

        /// <summary>Whether the event timer window is open (opcode 0xB4 sub 0x0A, #1035).</summary>
        private volatile bool _timerOpen;

        /// <summary>The frames the timer started from (event thread).</summary>
        private int _timerStartFrames;

        /// <summary>The seconds since the timer opened (event thread).</summary>
        private double _timerSeconds;

        /// <summary>The timer's frames left, published for the HUD.</summary>
        private volatile int _timerFramesLeft;

        /// <summary>
        /// The event timer's frames left (60 a second) while its window is open, else null (#1035: the Rune Fencer quiz's ten
        /// seconds). Read by the HUD each frame.
        /// </summary>
        public int? EventTimerFrames => _timerOpen ? _timerFramesLeft : null;

        void IEventVmHost.OpenEventTimer(int frames)
        {
            if (_timerOpen) return;
            _timerStartFrames = Math.Max(0, frames);
            _timerSeconds = 0;
            _timerFramesLeft = _timerStartFrames;
            _timerOpen = true;
            GordianLog.Info(LogCategories.Dialog, $"Event timer opened: {_timerStartFrames} frames.");
        }

        void IEventVmHost.CloseEventTimer() => CloseEventTimer();

        int IEventVmHost.EventTimerFrames => EventTimerFrames ?? 0;

        string? IEventVmHost.GetEventString(int index) =>
            _info?.StringParams is { } strings && index >= 0 && index < strings.Length ? strings[index] : null;

        private void CloseEventTimer()
        {
            if (!_timerOpen) return;
            _timerOpen = false;
            _timerFramesLeft = 0;
            GordianLog.Info(LogCategories.Dialog, "Event timer closed.");
        }

        /// <summary>Counts the open event timer down by <paramref name="elapsed"/>, never below 0.</summary>
        private void TickEventTimer(TimeSpan elapsed)
        {
            if (!_timerOpen) return;
            _timerSeconds += elapsed.TotalSeconds;
            _timerFramesLeft = Math.Max(0, _timerStartFrames - (int)Math.Floor(_timerSeconds * StockUiEventTimer.FramesPerSecond));
        }

        /// <summary>Closes the windows an event opened that outlive its queries: the item window (0x93) and the timer (0xB4).</summary>
        private void CloseEventWindows()
        {
            _menus?.ShowEventItem(0);
            CloseEventTimer();
        }

        void IEventVmHost.CloseQuery() => CloseQueryMenu();

        private void CloseQueryMenu()
        {
            var menu = _queryMenu;
            _queryMenu = null;
            _eventMap = _eventMap.WithoutQuery();
            if (menu != null) _menus?.CloseQuery(menu);
            var number = _numberInput;
            _numberInput = null;
            _numberPending = false;
            if (number != null && number.IsNumberEntry) number.Close();
            var password = _passwordInput;
            _passwordInput = null;
            _passwordPending = false;
            if (password != null && password.IsPasswordEntry) password.Close();
        }

        void IEventVmHost.OpenNumberInput(int maxDigits)
        {
            _numberResult = 0;
            _numberPending = false;
            var chat = _chat;
            if (chat == null)
            {
                GordianLog.Warn(LogCategories.Dialog, "The chat input line is not available; the number input is cancelled.");
                return;
            }
            // Retail takes the number in the chat input line (a casket's "Enter a combination", #582 round 3).
            _numberPending = true;
            _numberInput = chat.Input;
            chat.Input.OpenNumber(maxDigits, value =>
            {
                _numberResult = Math.Max(0, value);
                _numberPending = false;
                _numberInput = null;
                GordianLog.Info(LogCategories.Dialog, value < 0 ? "Number input cancelled." : $"Number input: {value}.");
            });
        }

        bool IEventVmHost.NumberInputPending => _numberPending;

        int IEventVmHost.NumberInputResult => _numberResult;

        void IEventVmHost.OpenPasswordInput(int maxLength)
        {
            _passwordText = string.Empty;
            _passwordPending = false;
            _passwordAnswerPending = _module != null;
            var chat = _chat;
            if (chat == null)
            {
                GordianLog.Warn(LogCategories.Dialog, "The chat input line is not available; the password input is cancelled.");
                return;
            }
            _passwordPending = true;
            _passwordInput = chat.Input;
            chat.Input.OpenPassword(maxLength, text =>
            {
                _passwordText = text;
                _passwordPending = false;
                _passwordInput = null;
                GordianLog.Info(LogCategories.Dialog, $"Password input: '{text}'.");
            });
        }

        bool IEventVmHost.PasswordInputPending => _passwordPending;

        void IEventVmHost.SendPassword()
        {
            var info = _info;
            if (info == null || _module == null)
            {
                _passwordAnswerPending = false;
                return;
            }
            _ = _module.SendPasswordAsync(info.UniqueNo, info.ActIndex, _passwordText);
        }

        /// <summary>The answer's numbers (S2C 0x05C) come before its 0x052, so the script waits until the next tick has them in the work zone.</summary>
        bool IEventVmHost.PasswordAnswerPending
        {
            get
            {
                if (_passwordAnswerPending) return true;
                lock (_sync) return _pendingNumbers != null;
            }
        }

        void IEventVmHost.SendEventUpdate(uint endParameter)
        {
            var info = _info;
            if (info == null || _module == null) return;
            _receivePending = true;
            GordianLog.Info(LogCategories.Event, $"Event {info.EventPara} update 0x{endParameter:X}.");
            _ = _module.SendEventUpdateAsync(info.UniqueNo, endParameter, info.ActIndex, info.EventNum, info.EventPara);
        }

        void IEventVmHost.SendEventUpdateXzy(uint endParameter, float x, float y, float z, float heading)
        {
            var info = _info;
            if (info == null || _module == null) return;
            _receivePending = true;
            // The wire heading is a byte of 256 steps per turn.
            sbyte dir = unchecked((sbyte)(byte)Math.Round(heading / (2 * Math.PI) * 256) );
            GordianLog.Info(LogCategories.Event, $"Event {info.EventPara} position update 0x{endParameter:X} to ({x:F2}, {y:F2}, {z:F2}).");
            _ = _module.SendEventUpdateXzyAsync(new System.Numerics.Vector3(x, y, z), info.UniqueNo, endParameter, info.EventNum, info.EventPara, info.ActIndex, dir);
        }

        bool IEventVmHost.ReceivePending => _receivePending;

        void IEventVmHost.SetControlLock(bool locked)
        {
            // The character is held for the whole event (see the class notes); the opcode's release is honoured.
            if (!locked && _waitingStart == null && _player != null) _player.IsMovementLocked = false;
        }

        bool IEventVmHost.EntityExists(uint serverId) => serverId != 0 && (_world?.TryGetByServerId(serverId, out _) ?? false);

        int IEventVmHost.GetEntityValue(uint serverId, int key)
        {
            var player = _player;
            bool isPlayer = serverId == 0 || (player != null && serverId == player.ServerId);
            switch (key)
            {
                case 0x06: return isPlayer && player != null ? (int)player.MainJob : 0;
                case 0x08: return isPlayer && player != null ? player.MainJobLevel : 1;
                case 0x0A: return unchecked((int)(isPlayer ? player?.ServerId ?? 0 : serverId));
                case 0x07:
                    if (_world != null && _world.TryGetByServerId(isPlayer ? player?.ServerId ?? 0 : serverId, out var entity))
                        return (entity.DrawnAppearance.FaceModel >> 8) & 0xFF; // the look's race byte (an event's 0xB6 look included) rides above the face model
                    return 0;
                default: return 0;
            }
        }

        int IEventVmHost.GameTime => (int)(DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;

        bool IEventVmHost.TryGetPartyMember(int party, int slot, out uint serverId, out ushort index) =>
            TryGetPartyMember(party, slot, out serverId, out index);

        bool IEventVmHost.IsPartyMemberMogHouseOpen(uint serverId)
        {
            if (_party == null) return false;
            foreach (var member in _party.Members)
            {
                if (member.ServerId == serverId) return member.IsMogHouseOpen;
            }
            return false;
        }

        bool IEventVmHost.TryGetEntityPose(uint serverId, out System.Numerics.Vector3 position, out float heading, out float speed)
        {
            position = default;
            heading = 0;
            speed = 0;
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (serverId == 0 || _world == null || !_world.TryGetByServerId(serverId, out var entity)) return false;
            if (entity.EventPose is { } pose)
            {
                (position, heading) = (pose.Position, pose.Heading);
            }
            else
            {
                position = entity.Position;
                heading = entity.RenderHeadingRadians != 0f ? entity.RenderHeadingRadians : entity.HeadingRadians;
            }
            // Speed bytes are tenths of a yalm per second (50 = the 5.0 yalms/s base run).
            byte baseSpeed = entity.SpeedBase != 0 ? entity.SpeedBase : entity.Speed;
            speed = baseSpeed / 10f;
            return true;
        }

        void IEventVmHost.SetEntityPose(uint serverId, System.Numerics.Vector3 position, float heading, float speed)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            var pose = new EventPose(position, heading, speed);
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                _pendingPoses[serverId] = pose; // applied when the entity arrives (SortArrivals)
                return;
            }
            if (serverId == (_player?.ServerId ?? 0) && entity.EventPose == null && _world.EventZoneId == 0
                && Vector2.Distance(new Vector2(position.X, position.Z), new Vector2(entity.Position.X, entity.Position.Z)) > PlayerStagingDistance)
            {
                _playerStagedAway = true;
            }
            entity.EventPose = pose;
            _staged.Add(serverId);
            if (serverId == (_player?.ServerId ?? 0))
            {
                _playerPoseZone = _world.EventZoneId;
                UpdatePlayerStageVisibility();
            }
        }

        void IEventVmHost.SetEventMessageMode(bool on, int x, int y)
        {
            _cutsceneHud = on;
            (_eventTextX, _eventTextY) = (x, y);
            if (!on) _eventText = null;
        }

        /// <summary>
        /// Opcode 0x9A asks whether the music has its track loaded; the audio engine answers (null: always ready, so a
        /// scene never waits on a client without sound).
        /// </summary>
        public static Func<bool>? MusicReady { get; set; }

        void IEventVmHost.SetMusicSlot(int slot, int musicNum) =>
            _world?.Music.SetEventSlot(slot, (ushort)Math.Clamp(musicNum, 0, ushort.MaxValue));

        void IEventVmHost.SetMusicVolume(int volume, int time) => _world?.Music.SetEventVolume(time, volume);

        void IEventVmHost.SetSoundVolume(int mask, float volume, int time) =>
            _world?.EventSoundVolumes.Set((EventSoundCategory)mask, volume, time);

        bool IEventVmHost.IsMusicReady => MusicReady?.Invoke() ?? true;

        /// <summary>The event's music and sound volumes end with it; the zone's music comes back (#167).</summary>
        private void EndEventSound()
        {
            _world?.Music.EndEvent();
            _world?.EventSoundVolumes.Reset();
        }

        void IEventVmHost.LockEnvironment(int hour, int weather)
        {
            if (hour >= 0)
            {
                _world?.LockTimeOfDay(hour);
                _clockLocked = true;
            }
            if (weather >= 0 && _world != null)
            {
                if (_savedWeather < 0) _savedWeather = _world.WeatherNumber;
                _world.UpdateWeather((ushort)weather);
            }
            GordianLog.Info(LogCategories.Event, $"Event environment: hour {hour}, weather {weather}.");
        }

        void IEventVmHost.UnlockEnvironment() => UnlockEnvironment();

        /// <summary>
        /// The zone module that sends the sub-map packets (C2S 0x0EB for event opcode 0xA6, C2S 0x0F2 for 0x75 sub 2);
        /// null in tests, where both opcodes go on without sending.
        /// </summary>
        public LifecyclePacketModule? Lifecycle { get; set; }

        /// <summary>
        /// Plays a magic scheduler on its actors (the session's <c>SchedulerPlayback.PlayMagic</c>, which plays the server's
        /// S2C 0x03A), for event opcodes 0x73 and 0xAD sub 0; null in tests, where the opcode goes on without playing anything.
        /// </summary>
        public Action<MagicSchedulerRequest>? PlayMagic { get; set; }

        void IEventVmHost.StartMagicTask(int animation, uint casterServerId, uint targetServerId) =>
            StartScheduler(MagicSchedulerType.CastSpell, animation, casterServerId, targetServerId);

        void IEventVmHost.StartItemTask(int animation, uint casterServerId, uint targetServerId) =>
            StartScheduler(MagicSchedulerType.UseItem, animation, casterServerId, targetServerId);

        /// <summary>Plays an event's spell (0x73) or item effect (0xAD sub 0) as an S2C 0x03A of <paramref name="type"/>.</summary>
        private void StartScheduler(MagicSchedulerType type, int animation, uint casterServerId, uint targetServerId)
        {
            uint player = _player?.ServerId ?? 0;
            if (casterServerId == 0) casterServerId = player;
            if (targetServerId == 0) targetServerId = player;
            GordianLog.Debug(LogCategories.Event, $"Event plays {(type == MagicSchedulerType.UseItem ? "item" : "spell")} animation {animation} from {casterServerId:X8} on {targetServerId:X8}.");
            if (animation is <= 0 or > ushort.MaxValue) return;
            PlayMagic?.Invoke(new MagicSchedulerRequest(_world?.CurrentZoneId ?? 0, (ushort)animation, (byte)type,
                casterServerId, targetServerId, 0, 0));
        }

        void IEventVmHost.OpenIndoorRoom(int room)
        {
            GordianLog.Info(LogCategories.Event, $"Event opens indoor room {room}.");
            _world?.SubMap.OpenIndoorRoom(room);
        }

        bool IEventVmHost.SendSubMapChange(int subMapNumber)
        {
            var lifecycle = Lifecycle;
            if (lifecycle != null) _ = lifecycle.SendSubMapChangeAsync(SubMapChangeState.Event, unchecked((ushort)subMapNumber));
            else _world?.SubMap.SetSubMapNumber(subMapNumber);
            return true;
        }

        bool IEventVmHost.RequestSubMapNumber()
        {
            var lifecycle = Lifecycle;
            if (lifecycle == null) return true; // nothing to wait for
            _ = lifecycle.RequestSubMapNumberAsync();
            return true;
        }

        bool IEventVmHost.SubMapNumberPending => _world?.SubMap.RequestPending ?? false;

        int IEventVmHost.SubMapNumber => _world?.SubMap.SubMapNumber ?? 0;

        /// <summary>
        /// The zone module that sends C2S 0x058 for event opcode 0x8C (#405); null in tests, where the opcode goes on
        /// without waiting. Setting it listens for the S2C 0x031 answers on its <see cref="CraftingPacketModule.State"/>.
        /// </summary>
        public CraftingPacketModule? Crafting
        {
            get => _crafting;
            set
            {
                if (_crafting != null)
                {
                    _crafting.State.RecipeReceived -= OnRecipeReceived;
                    _crafting.State.RecipeListReceived -= OnRecipeListReceived;
                }
                _crafting = value;
                if (value != null)
                {
                    value.State.RecipeReceived += OnRecipeReceived;
                    value.State.RecipeListReceived += OnRecipeListReceived;
                }
            }
        }

        private CraftingPacketModule? _crafting;

        /// <summary>
        /// How long opcode 0x8C sub 1 waits for S2C 0x031 before going on with an empty answer. Retail waits for ever;
        /// a server that refuses the request (LandSandBoat drops skill 0, the Fishermen's Guild's) would hold the event
        /// and the player for good.
        /// </summary>
        internal static readonly TimeSpan RecipeAnswerTimeout = TimeSpan.FromSeconds(5);

        private volatile bool _recipePending;
        private ushort _recipeMode;
        private long _recipeRequestedAt;
        private object? _recipeAnswer;

        private void OnRecipeReceived(RecipeDetail recipe)
        {
            lock (_sync) _recipeAnswer = recipe;
        }

        private void OnRecipeListReceived(RecipeListPage page)
        {
            lock (_sync) _recipeAnswer = page;
        }

        /// <summary>
        /// Writes the S2C 0x031 answer into the work zone where the guild scripts read it, as retail's <c>RecvRecipe</c>
        /// does, and ends opcode 0x8C sub 1's wait. Runs on the event thread before the scene ticks.
        /// </summary>
        private void ApplyPendingRecipe()
        {
            object? answer;
            lock (_sync)
            {
                answer = _recipeAnswer;
                _recipeAnswer = null;
            }
            if (answer == null && _recipePending
                && System.Diagnostics.Stopwatch.GetElapsedTime(_recipeRequestedAt) > RecipeAnswerTimeout)
            {
                GordianLog.Warn(LogCategories.Event, $"No recipe answer (S2C 0x031) to the mode {_recipeMode} request; the event goes on with none.");
                answer = _recipeMode == (ushort)RecipeRequestMode.RecipeList ? new RecipeListPage([], 0) : (object)new RecipeDetail(RecipeKind.Detail2, 0, [], 0, 0, [], []);
            }
            switch (answer)
            {
                case RecipeDetail recipe:
                    _zone.ApplyRecipe(recipe.ProductItem, recipe.SubCraftSkills, recipe.CrystalItem, recipe.KeyItem, recipe.IngredientItems, recipe.IngredientCounts);
                    _recipePending = false;
                    break;
                case RecipeListPage page:
                    _zone.ApplyRecipeList(page.ItemIds, page.NextPageItem);
                    _recipePending = false;
                    break;
            }
        }

        bool IEventVmHost.SendRecipeRequest(ushort mode, ushort skill, ushort level, ushort param0, ushort param1, ushort param2, ushort param3, ushort param4)
        {
            var crafting = _crafting;
            if (crafting == null) return true; // nothing to wait for
            lock (_sync) _recipeAnswer = null;
            // Mode 5 (a Campaign Ops list completed) does not wait for an answer (XiEvents OpCodes/0x008C).
            if (mode != (ushort)RecipeRequestMode.CampaignComplete)
            {
                _recipeMode = mode;
                _recipeRequestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                _recipePending = true;
            }
            GordianLog.Info(LogCategories.Event, $"Event recipe request: mode {mode}, skill {skill}, level {level}, params {param0}/{param1}/{param2}/{param3}/{param4}.");
            _ = crafting.RequestRecipeAsync(skill, level, (RecipeRequestMode)mode, param0, param1, param2, param3, param4);
            return true;
        }

        bool IEventVmHost.RecipePending => _recipePending;

        byte[]? IEventVmHost.LoadDat(int fileId)
        {
            try
            {
                return Loader?.Invoke(fileId);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Event, $"Event DAT {fileId} could not be read: {ex.Message}");
                return null;
            }
        }

        void IEventVmHost.OpenEventMap(int mapId, int mapNumber)
        {
            _eventMap = _eventMap.Open(mapId, mapNumber);
            GordianLog.Info(LogCategories.Event, $"Event map: zone {mapId} map {mapNumber} opened.");
            Changed?.Invoke();
        }

        void IEventVmHost.SetEventMapMarker(int mapId, int index, float x, float z, string name)
        {
            // Retail only registers the marker when no event map is open (OpenMap2 mode 4, no ShowMark); nothing shows.
            if (!_eventMap.IsOpen)
            {
                GordianLog.Debug(LogCategories.Event, $"Event map marker {index} '{name}' on zone {mapId} with no map open: not shown.");
                return;
            }
            _eventMap = _eventMap.Mark(new EventMapMarker(index, x, z, name));
            GordianLog.Info(LogCategories.Event, $"Event map marker {index} '{name}' at ({x:F2}, {z:F2}) on zone {mapId}.");
            Changed?.Invoke();
        }

        void IEventVmHost.CloseEventMap()
        {
            _eventMap = _eventMap.Close();
            Changed?.Invoke();
        }

        void IEventVmHost.OpenQueryMap()
        {
            _eventMap = _eventMap.WithQueryMap();
            GordianLog.Info(LogCategories.Event, $"Query map: {string.Join(", ", _eventMap.QueryEntries.OrderBy(e => e.Key).Select(e => $"option {e.Key} = {e.Value}"))}.");
        }

        void IEventVmHost.SetQueryMapEntry(int option, EventQueryMapEntry entry) => _eventMap = _eventMap.WithQueryEntry(option, entry);

        /// <summary>
        /// The zone key an event's 0x34 / 0x35 operand loads under. The room numbers above 0xFF (0x100-0x102, 0x120-0x124)
        /// are rooms, file 100 + the number (<c>MogHouseRooms</c>), not the zones of those ids (#233): Windurst Waters' event
        /// 976 opens 288 (0x120, file 388) for its bedroom scene, where the zone id 288 drew Escha - Zi'Tah. The interior
        /// ids form one series with these numbers (259-640, file 100 + the id below 625), and 288-292 belong to no zone's
        /// interiors. The event predates zone 288, so the id cannot mean it; *inference* that the client opens it as a room.
        /// The rooms from 0x200 (the second floors 615-618, the Ronfaure front 745) are left as zones: those ids are also cutscene
        /// stage zones (#233), and no event is known to open them as rooms.
        /// </summary>
        internal static int EventZoneKey(int zoneId) =>
            zoneId is >= 0x100 and < 0x200 && Gordian.Core.World.MogHouseRooms.IsKnownRoom(zoneId) ? Gordian.Core.World.MogHouseRooms.ZoneKey(zoneId) : zoneId;

        void IEventVmHost.OpenEventZone(int zoneId) => ((IEventVmHost)this).OpenEventZone(zoneId, removesActors: false);

        void IEventVmHost.OpenEventZone(int zoneId, bool removesActors)
        {
            var world = _world;
            if (world == null) return;
            // 0x34 remakes the scene's actors even in the session's own zone (event 38 of zone 184): their plates go (#614).
            world.EventActorsRemade = removesActors;
            world.EventZoneId = zoneId <= 0 || zoneId == world.CurrentZoneId ? (ushort)0 : (ushort)EventZoneKey(zoneId);
            // A pose the player was given in a stage zone does not carry over (#459): back in its own zone the player
            // stands where it is.
            if (_player is { } player && world.EventZoneId != _playerPoseZone && _playerPoseZone != 0
                && world.TryGetByServerId(player.ServerId, out var self) && self.EventPose != null)
            {
                self.EventPose = null;
                _playerPoseZone = 0;
            }
            UpdatePlayerStageVisibility();
            GordianLog.Info(LogCategories.Event, world.EventZoneId == 0 ? $"Event zone: back to zone {world.CurrentZoneId}." : $"Event zone: zone {zoneId} opened for the scene.");
        }

        // No viewport has drawn this session yet (0): nothing to wait for.
        bool IEventVmHost.IsEventZoneLoading =>
            _world is { } world && world.DisplayedZoneId != 0 && world.DisplayedZoneId != world.SceneZoneId;

        private void UnlockEnvironment()
        {
            if (_clockLocked)
            {
                _world?.UnlockTimeOfDay();
                _clockLocked = false;
            }
            if (_savedWeather >= 0)
            {
                _world?.UpdateWeather((ushort)_savedWeather);
                _savedWeather = -1;
            }
        }

        void IEventVmHost.SetEntityLook(uint serverId, uint targetServerId, int speechFrame)
        {
            uint own = _player?.ServerId ?? 0;
            if (serverId == 0) serverId = own;
            if (targetServerId == 0) targetServerId = own;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return;
            // An entity may look at itself: at a point on its own skeleton, such as its hand (speech frame 10, #555).
            entity.EventLook = targetServerId == uint.MaxValue ? null : new EventLook(targetServerId, speechFrame);
            _staged.Add(serverId);
            if (entity.EventLook != null)
            {
                var at = _world.TryGetByServerId(targetServerId, out var target) ? (target.EventPose?.Position ?? target.Position).ToString() : "not in the zone";
                GordianLog.Debug(LogCategories.Event, $"Look: 0x{serverId:X8} at 0x{targetServerId:X8} (speech frame {speechFrame}) {at}.");
            }
        }

        void IEventVmHost.SetEntityLookAxis(uint serverId, int axisX, int axisY)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return;
            entity.EventLook = EventLook.Fixed(axisX, axisY);
            _staged.Add(serverId);
            GordianLog.Debug(LogCategories.Event, $"Look axis: 0x{serverId:X8} ({axisX}, {axisY}).");
        }

        void IEventVmHost.SetEntityHeadTurnSpeed(uint serverId, int speed)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return;
            entity.EventHeadTurnSpeed = speed;
            _staged.Add(serverId);
        }

        void IEventVmHost.SetEntityTurnSpeed(uint serverId, int speed)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return;
            entity.EventTurnSpeed = speed;
            _staged.Add(serverId);
        }

        bool IEventVmHost.TryGetEntityAlpha(uint serverId, out int alpha)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            alpha = WorldEntity.OpaqueEventAlpha;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return false;
            alpha = entity.EventAlpha;
            return true;
        }

        void IEventVmHost.SetEntityAlpha(uint serverId, int alpha)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return;
            entity.EventAlpha = Math.Clamp(alpha, 0, 255);
            _staged.Add(serverId);
        }

        void IEventVmHost.SetEntityKeepsHeight(uint serverId, bool keep)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                _pendingKeepHeight[serverId] = keep; // the marker of Port Jeuno 324 arrives after the script sets it
                return;
            }
            entity.KeepsEventHeight = keep;
            _staged.Add(serverId);
        }

        void IEventVmHost.SetEntityHidesName(uint serverId, bool hide)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                _pendingHidesName[serverId] = hide;
                return;
            }
            entity.HidesEventName = hide;
            _staged.Add(serverId);
        }

        /// <summary>The player closed the open line: its speaker's mouth stops (retail 0x23, SpeakStop).</summary>
        private void StopTalker()
        {
            _talker?.StopSpeaking();
            _talker = null;
        }

        void IEventVmHost.SetEntityRenderFlag(uint serverId, EventRenderFlags flag, bool set)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                _pendingRenderFlags.TryGetValue(serverId, out var pending);
                _pendingRenderFlags[serverId] = set ? (pending.Set | flag, pending.Clear & ~flag) : (pending.Set & ~flag, pending.Clear | flag);
                return;
            }
            entity.EventRenderFlags = set ? entity.EventRenderFlags | flag : entity.EventRenderFlags & ~flag;
            _staged.Add(serverId);
        }

        bool IEventVmHost.TryGetEntityRenderFlags(uint serverId, out EventRenderFlags flags)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            flags = EventRenderFlags.None;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return false;
            flags = entity.EventRenderFlags;
            return true;
        }

        void IEventVmHost.SetEntityEventStatus(uint serverId, byte status)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return; // retail skips a missing entity too
            entity.EventStatus = status;
            _staged.Add(serverId);
        }

        void IEventVmHost.SetEntityMount(uint serverId, MountAppearance? mount)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return; // retail skips a missing entity too
            entity.EventMount = mount;
            _staged.Add(serverId);
            GordianLog.Debug(LogCategories.Event, $"Event mount 0x{serverId:X8}: {(mount is { } m ? $"{m.Kind} {m.MountId}" : "the server's")}.");
        }

        void IEventVmHost.SetEntityAppearance(uint serverId, EventAppearanceChange change)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                if (!_pendingAppearance.TryGetValue(serverId, out var changes)) _pendingAppearance[serverId] = changes = new List<EventAppearanceChange>();
                changes.Add(change);
                return;
            }
            Dress(entity, change);
        }

        void IEventVmHost.SetEntityModelSize(uint serverId, int percent)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                _pendingModelSize[serverId] = percent;
                return;
            }
            Resize(entity, percent);
        }

        void IEventVmHost.SetEntityHidden(uint serverId, bool hidden)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity))
            {
                _pendingHidden[serverId] = hidden;
                return;
            }
            entity.IsEventHidden = hidden;
            // The script's word, not the flags', from here.
            _flagHidden.Remove(serverId);
            _scriptHides.Add(serverId);
            _staged.Add(serverId);
            if (serverId == (_player?.ServerId ?? 0)) _playerStageHidden = false; // the script decides from here
            GordianLog.Debug(LogCategories.Event, $"Event {(hidden ? "hides" : "shows")} 0x{serverId:X8} ({entity.Name}).");
        }

        /// <summary>
        /// A party slot's member: in the player's own party slot 0 is the player and slots 1-5 the other members in
        /// slot order; the alliance's other parties count from 0.
        /// </summary>
        private bool TryGetPartyMember(int party, int slot, out uint serverId, out ushort index)
        {
            serverId = 0;
            index = 0;
            var state = _party;
            var player = _player;
            if (party < 0 || party > 2 || slot < 0) return false;
            uint self = player?.ServerId ?? 0;
            if (party == 0 && slot == 0)
            {
                serverId = self;
                index = PlayerIndex();
                return self != 0;
            }
            if (state == null) return false;
            var members = state.GetPartyMembers((byte)party);
            int n = party == 0 ? 0 : -1;
            foreach (var member in members)
            {
                if (party == 0 && member.ServerId == self) continue;
                if (++n == slot)
                {
                    serverId = member.ServerId;
                    index = member.TargetIndex;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Where the player's scene tasks are anchored while a stage zone the scene did not place the player in is open: the
        /// stage's origin, facing heading 0 (#459 round 3), else null. Lower Delkfutt's Tower's event 37 plays file 51252's
        /// <c>main</c> on the player in stage zone 542: its cameras are absolute, and its wave fronts, light pillars,
        /// whirlpool and stars sit around (0, 0, 0) only when anchored there (offscreen render against Zone184_CS36-39.mp4);
        /// anchored at the player's zone-184 position they fell out of every shot. *Inferred from that scene.*
        /// </summary>
        private Vector3? SceneTaskOrigin() => InUnplacedStage ? Vector3.Zero : null;

        int IEventVmHost.StartSceneTask(int taskId, int fileId, string routine, uint casterServerId, uint targetServerId)
        {
            var resource = LoadSceneResource(fileId);
            if (resource == null || !resource.TryGetRoutine(routine, out var scene))
            {
                GordianLog.Debug(LogCategories.Event, $"Scene task {routine} of file {fileId}: {(resource == null ? "no such file" : "no such routine")}; it ends at once.");
                return 0;
            }
            // Actor-relative camera routes are placed at the first actor, where the event shows it.
            // Effects follow the actor where it is drawn; the pose here stands in for an actor that is not drawn.
            var origin = System.Numerics.Vector3.Zero;
            float heading = 0f;
            if (_scene?.FindActor(casterServerId) is { } actor) (origin, heading) = actor.EventPosition;
            else if (((IEventVmHost)this).TryGetEntityPose(casterServerId, out var position, out var poseHeading, out _)) (origin, heading) = (position, poseHeading);
            if (casterServerId == 0) casterServerId = _player?.ServerId ?? 0;
            if (casterServerId == (_player?.ServerId ?? 0) && SceneTaskOrigin() is { } stage) (origin, heading) = (stage, 0f);
            Presentation.Play(taskId, resource, scene, origin, fileId, casterServerId, targetServerId, heading);
            PlaySceneMotion(fileId, routine, casterServerId);
            // The routine's colour commands (0x29 fades, 0x2E holds: the battlefield warps wp00 / wp01) fade its actor (#206),
            // with those of the routines it starts (Iroha's kie0 / eff0, #237).
            if (_world != null && _world.TryGetByServerId(casterServerId, out var colored))
            {
                ScheduleActorColor(colored, scene, name => resource.TryGetRoutine(name, out var started) ? started : null);
            }
            return scene.TotalFrames;
        }

        /// <summary>
        /// Puts the colour commands of <paramref name="routine"/> and the routines it starts (0x29 fades, 0x2E holds) on
        /// <paramref name="entity"/> until the event ends; nothing when it has none. Returns whether it had any.
        /// </summary>
        private bool ScheduleActorColor(WorldEntity entity, SceneRoutine routine, Func<string, SceneRoutine?> resolve)
        {
            if (!HasActorColor(routine, resolve, 0)) return false;
            // Retail's 0x6C (CodeTRANSPAR) and a routine's 0x29 write the same actor colour alpha (#238): Northern San
            // d'Oria 898 makes the Trust Mumor invisible with 0x6C and brings her in only with 70612's main. The routine
            // takes the alpha over from where 0x6C left it. *Inferred from that scene.*
            // The routine's own hold (0x2E) drops that starting alpha with the routine's changes.
            Vector4? from = null;
            if (entity.EventAlpha < WorldEntity.OpaqueEventAlpha)
            {
                from = ActorColorTrack.AsDrawn with { W = Math.Max(0, entity.EventAlpha) / (float)WorldEntity.OpaqueEventAlpha };
                entity.EventAlpha = WorldEntity.OpaqueEventAlpha;
            }
            entity.ActorColor.Schedule(routine, ActorColorTrack.Now, resolve, from);
            if (!_colored.Contains(entity)) _colored.Add(entity);
            return true;
        }

        /// <summary>
        /// Plays the motion clips of a scene task's routine on its actor (op 0x05, in the routine or one it starts with 0x03):
        /// the scene file is loaded onto the actor as an event motion bank and the routine plays as an event gesture, its
        /// clips (<c>ri0?</c>) resolved on the actor's model. Northern San d'Oria 898's <c>star</c> kneels the player into the
        /// crafting pose (<c>mot0</c>, <c>ri0?</c> held) and <c>stop</c> stands them up at tick 271 (<c>mot1</c>, <c>rx2?</c>) (#238,
        /// round 1: the player did not kneel). Clip reference and fields per xi-tools docs/anim/schedule.md (op 0x05).
        /// </summary>
        private void PlaySceneMotion(int fileId, string routine, uint casterServerId)
        {
            if (_world == null || !_world.TryGetByServerId(casterServerId, out var entity)) return;
            if (LoadMotionBank(fileId) is not { } bank) return;
            int first = bank.FirstClipTick(routine);
            if (first < 0) return;
            entity.Animation.AddEventMotionBank(bank);
            if (!_banked.Contains(entity)) _banked.Add(entity);
            _sceneMotions.Add((first / 60.0, entity, routine));
            GordianLog.Debug(LogCategories.Event, $"Scene task {routine} of file {fileId} plays its motion on {casterServerId:X8} at tick {first}.");
        }

        /// <summary>Starts the scene routines' motions whose first clip is due (the gesture's clips start at its tick 0).</summary>
        private void StartDueSceneMotions(double elapsedSeconds)
        {
            for (int i = 0; i < _sceneMotions.Count; i++)
            {
                var (seconds, entity, routine) = _sceneMotions[i];
                seconds -= elapsedSeconds;
                if (seconds > 0)
                {
                    _sceneMotions[i] = (seconds, entity, routine);
                    continue;
                }
                _sceneMotions.RemoveAt(i--);
                entity.Animation.EnqueueAction(new ActionRequest
                {
                    ActorId = entity.ServerId,
                    Motion = ActionMotion.EventMotion,
                    Routine = routine,
                    ReceivedTimestamp = entity.Animation.Now,
                });
            }
        }

        /// <summary>Whether a routine, or one it starts (0x03), fades or holds its actor's colour (0x29 / 0x2E).</summary>
        private static bool HasActorColor(SceneRoutine routine, Func<string, SceneRoutine?> resolve, int depth)
        {
            foreach (var command in routine.Commands)
            {
                if (command.Kind is SceneCommandKind.ActorColor or SceneCommandKind.ActorHold) return true;
                if (command.Kind == SceneCommandKind.StartRoutine && depth < 4 && command.Reference != routine.Name
                    && resolve(command.Reference) is { } started && HasActorColor(started, resolve, depth + 1)) return true;
            }
            return false;
        }

        void IEventVmHost.StopSceneTask(int taskId) => Presentation.Stop(taskId);

        /// <summary>
        /// How many 60 Hz frames a zone's routine runs (the longest of that name in the zone DAT's on-demand routines), for
        /// 0x2D's 0x54 wait; set by the app from the resource manager's loaded zones. Null, or 0, when it is not known.
        /// </summary>
        public static Func<ushort, string, int>? ZoneRoutineFrames { get; set; }

        /// <summary>
        /// How many 60 Hz frames a door's own routine runs (<c>open</c> / <c>clos</c>: its leaves' move and its effect
        /// routines), for a 0x54 that waits on a 0x2D naming a door (#233); arguments zone, door id (the entity's 0x00E door
        /// FourCC) and routine. Set by the app; null or 0 when not known.
        /// </summary>
        public static Func<ushort, string, string, int>? DoorRoutineFrames { get; set; }

        int IEventVmHost.StartZoneScheduler(string routine, uint casterServerId, uint targetServerId)
        {
            if (_world == null || string.IsNullOrEmpty(routine)) return 0;
            _world.PostMapScheduler(routine, casterServerId, targetServerId, stop: false, sceneZone: true);
            // A door's open / clos is the door's own routine, not one of the zone's by name (#233).
            int frames = Gordian.Engine.Graphics.DoorEffectTrigger.IsDoorRoutine(routine) && _world.TryGetByServerId(casterServerId, out var door) &&
                         door.Type == EntityType.Door && door.TransportId.Length > 0
                ? DoorRoutineFrames?.Invoke(_world.SceneZoneId, door.TransportId, routine) ?? 0
                : ZoneRoutineFrames?.Invoke(_world.SceneZoneId, routine) ?? 0;
            GordianLog.Debug(LogCategories.Event, $"Zone scheduler '{routine}' on {casterServerId:X8} / {targetServerId:X8} in zone {_world.SceneZoneId}: {frames} frames.");
            return frames;
        }

        void IEventVmHost.StopZoneScheduler(string routine, uint casterServerId, uint targetServerId)
        {
            if (_world == null) return;
            _world.PostMapScheduler(routine, casterServerId, targetServerId, stop: true, sceneZone: true);
            GordianLog.Debug(LogCategories.Event, $"Zone scheduler '{routine}' on {casterServerId:X8} / {targetServerId:X8} ended by the event.");
        }

        void IEventVmHost.SetEventCamera(bool held) => Presentation.SetCameraHeld(held);

        bool IEventVmHost.LoadEntityMotion(uint serverId, EventMotionSource source, int resource)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            return _world != null && _world.TryGetByServerId(serverId, out var entity) && LoadEntityMotion(entity, source, resource);
        }

        /// <summary>Puts the motion resource of a 0x5B / 0x66 on the entity; true when it was not there yet in this event.</summary>
        private bool LoadEntityMotion(WorldEntity entity, EventMotionSource source, int resource)
        {
            var bank = source switch
            {
                EventMotionSource.Bank => LoadMotionBank(resource),
                EventMotionSource.Package => LoadMotionPackage(resource),
                _ => null,
            };
            bool added = bank != null && entity.Animation.AddEventMotionBank(bank);
            if (!_banked.Contains(entity)) _banked.Add(entity);
            return added;
        }

        int IEventVmHost.PlayEntityMotion(uint serverId, EventMotionSource source, int resource, string routine, uint targetServerId)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return 0;
            // A turn routine only where the model has one (the race bases; not a monster's or fixed NPC's model): a request
            // it can't resolve would still end the action playing and wait in the queue (#969).
            if (source == EventMotionSource.Turn && entity.Animation.GetRoutineFrames(routine) <= 0) return 0;
            LoadEntityMotion(entity, source, resource);
            // A name of no letters (0xFEFEFE00 in Jade Sepulcher's event 4) only loads the bank onto the actor: it starts no
            // gesture, so it neither stops the one playing nor drops one still waiting for this bank (#459 round 3, the Wivre's
            // hil2). *Inferred from that scene.*
            if (routine.Length == 0) return 0;
            if (entity.IsMotionStopped)
            {
                GordianLog.Info(LogCategories.Event, $"Event gesture {routine} on 0x{serverId:X8} ({entity.Name}) plays through its MotStopFlag (#583).");
            }
            entity.Animation.EnqueueAction(new ActionRequest
            {
                ActorId = serverId,
                Motion = ActionMotion.EventMotion,
                Routine = routine,
                IsScriptGesture = true,
                // Where the model's generators the motion brings play their target side (ActionEffectTracker), as 0x038's.
                TargetId = targetServerId,
                ReceivedTimestamp = entity.Animation.Now,
            });
            if (source == EventMotionSource.Own) PlayRoutineEffects(_world, entity, targetServerId, routine);
            return entity.Animation.GetRoutineFrames(routine);
        }

        /// <summary>
        /// The effects of 0x2C's routine, as an S2C 0x038's (#750, <see cref="SchedulerPlayback.PlayActor"/>): the viewport
        /// plays the model's own generators of that routine toward the target (the Home Point crystal's <c>bind</c>: a flash
        /// on the crystal, then a ring on the player) and the shared <c>ROM/0/0</c> routine of that name. Its colour commands
        /// (<c>kesu</c> fades the actor out, <c>deru</c> in) start here rather than in the viewport, so that the end of the
        /// event takes them off however soon it comes.
        /// </summary>
        private void PlayRoutineEffects(WorldState world, WorldEntity entity, uint targetServerId, string routine)
        {
            bool coloured = (_sharedRoutines ?? SharedRoutines)?.Invoke() is { } shared && shared.TryGetRoutine(routine, out var scene)
                && ScheduleActorColor(entity, scene, name => shared.TryGetRoutine(name, out var started) ? started : null);
            world.PostActorEffect(new ActorEffectRequest(entity.ServerId, targetServerId, routine)
            {
                PlaysAsMotion = SchedulerPlayback.BodyPlaysModelRoutine(entity.Animation, routine),
                FromEvent = true,
            });
            GordianLog.Debug(LogCategories.Event, $"Event routine '{routine}' on 0x{entity.ServerId:X8} toward 0x{targetServerId:X8}: effects posted, actor colour {(coloured ? "scheduled" : "none")}.");
        }

        int IEventVmHost.PlayEntityEmote(uint serverId, int emote, int variant)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return 0;
            // Emotes are the player races' motions: an entity with a race look plays its race's (fixed models have none).
            var appearance = entity.DrawnAppearance;
            var race = (CharacterRace)((appearance.FaceModel >> 8) & 0xFF);
            if (appearance.ModelId > 0 || race == CharacterRace.Unknown) return 0;
            if (!_emoteBanks.TryGetValue((race, emote, variant), out var bank))
            {
                try
                {
                    bank = DatPathLoader == null ? null : EmoteMotion.LoadBank(race, emote, variant, DatPathLoader);
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Event, $"Emote {emote} of {race} could not be read: {ex.Message}");
                }
                _emoteBanks[(race, emote, variant)] = bank;
                if (bank == null) GordianLog.Debug(LogCategories.Event, $"Emote {emote} (variant {variant}) has no motion for {race}.");
            }
            if (bank == null) return 0;
            entity.Animation.AddEventMotionBank(bank);
            if (!_banked.Contains(entity)) _banked.Add(entity);
            string routine = EmoteMotion.RoutineName(emote);
            entity.Animation.EnqueueAction(new ActionRequest
            {
                ActorId = serverId,
                Motion = ActionMotion.EventMotion,
                Routine = routine,
                ReceivedTimestamp = entity.Animation.Now,
            });
            return bank.GetRoutineFrames(routine);
        }

        void IEventVmHost.StopEntityMotion(uint serverId, string routine)
        {
            if (serverId == 0) serverId = _player?.ServerId ?? 0;
            if (_world == null || !_world.TryGetByServerId(serverId, out var entity)) return;
            entity.Animation.EnqueueAction(new ActionRequest
            {
                ActorId = serverId,
                Motion = ActionMotion.EventMotionStop,
                Routine = routine,
                ReceivedTimestamp = entity.Animation.Now,
            });
        }

        private EventSceneResource? LoadSceneResource(int fileId)
        {
            if (_sceneResources.TryGetValue(fileId, out var cached)) return cached;
            EventSceneResource? resource = null;
            try
            {
                if (Loader?.Invoke(fileId) is { } bytes) resource = EventSceneResource.Parse(bytes);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Event, $"Scene resource {fileId} could not be read: {ex.Message}");
            }
            _sceneResources[fileId] = resource;
            return resource;
        }

        private EventMotionBank? LoadMotionBank(int fileId)
        {
            if (_motionBanks.TryGetValue(fileId, out var cached)) return cached;
            EventMotionBank? bank = null;
            try
            {
                if (Loader?.Invoke(fileId) is { } bytes) bank = EventMotionBank.Parse(bytes, fileId);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Event, $"Event motion DAT {fileId} could not be read: {ex.Message}");
            }
            _motionBanks[fileId] = bank;
            return bank;
        }

        /// <summary>
        /// A 0x66 motion package: the first of its DATs that has routines (<see cref="EventMotionBank.PackageFiles"/>: with
        /// the waist part, else without it, for 0-69; the three race sets tables for 70-279; the 0x5B bank file from 280).
        /// </summary>
        private EventMotionBank? LoadMotionPackage(int package)
        {
            var files = EventMotionBank.PackageFiles(package);
            foreach (int fileId in files)
            {
                if (LoadMotionBank(fileId) is { } bank) return bank;
            }
            GordianLog.Debug(LogCategories.Event, files.Length == 0
                ? $"Motion package {package} is not located."
                : $"Motion package {package} has no routines in files {string.Join(" / ", files)}.");
            return null;
        }

        void IEventVmHost.OnSkippedOpcode(byte opcode, int pc)
        {
            if (opcode == 0xFF) GordianLog.Warn(LogCategories.Event, $"Event step limit hit at {pc}; the event is ended.");
            else GordianLog.Debug(LogCategories.Event, $"Skipped opcode 0x{opcode:X2} at {pc}.");
        }

        #endregion

        /// <summary>
        /// Message numbers of an event (<see cref="EventWorkZone.GetMessageParameter"/>): the server parameter slots,
        /// then the 1700 block. Checked on the home point script against the maintainer's recording and capture
        /// (2026-09-28): the script clears the slots, writes the zone list it offers into them through its table of
        /// work references, the region list's parameter 1 reads 0 there ("San d'Oria", as retail), and the zone name
        /// of the home point list is parameter 33.
        /// </summary>
        private sealed class WorkZoneContext : IEventMessageContext
        {
            private readonly EventDialogController _owner;
            private readonly EventWorkZone _zone;
            private readonly string[]? _strings;

            public WorkZoneContext(EventDialogController owner, EventWorkZone zone, string playerName, string npcName,
                bool? playerIsFemale = null, string[]? strings = null)
            {
                _owner = owner;
                _zone = zone;
                PlayerName = playerName;
                NpcName = npcName;
                PlayerIsFemale = playerIsFemale;
                _strings = strings;
            }

            public string PlayerName { get; }
            public string NpcName { get; }
            public bool? PlayerIsFemale { get; }

            public int GetNumber(int index) => _zone.GetMessageParameter(index);

            public string? GetEntityName(int index) => _owner.PartyMemberName(index);

            public string? GetEntityNameById(uint serverId) => _owner.EntityNameById(serverId);

            /// <summary>
            /// The event's string parameter n (S2C 0x033: LandSandBoat's Tateeya sends the automaton's name in all four for
            /// "If you would like to customize {1C 00}, ..."), or null.
            /// </summary>
            public string? GetEventString(int index) =>
                _strings != null && index >= 0 && index < _strings.Length && !string.IsNullOrEmpty(_strings[index]) ? _strings[index] : null;

            public string? ResolveName(byte kind, int id) => EventDialogController.ResolveName(kind, id);

            public string? ResolveActionName(byte code, int id) => _owner.DialogActionName(code, id);

            /// <summary>Name slot n of the work zone (opcode 0xC3, #1042), or null outside 0-7 or when no 0xC3 has filled it.</summary>
            public EventNameSlot? GetNameSlot(int index) =>
                index >= 0 && index < _zone.NameSlots.Length && _zone.NameSlots[index].IsFilled ? _zone.NameSlots[index] : null;
        }
    }
}

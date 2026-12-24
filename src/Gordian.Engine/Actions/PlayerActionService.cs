// src/Gordian.Engine/Actions/PlayerActionService.cs
// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Animation;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Network.Search;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Actions
{
    public enum PlayerActionResultKind
    {
        Success,
        Notice,
        Warning,
        Error,

        /// <summary>
        /// A command the retail client refuses itself (#1015): the log echoes the typed line as "&gt;&gt; /check" and then
        /// prints <see cref="PlayerActionResult.CommandErrorText"/>, both white, and nothing is sent.
        /// </summary>
        CommandError,

        /// <summary>
        /// A line the retail client prints itself for a command it carried out, in the Basic system messages row:
        /// "Equipment removed." after <c>/equip &lt;slot&gt;</c>, "Job mastery display (★) is enabled." (#1063, #1358).
        /// </summary>
        System
    }

    /// <summary>
    /// Encapsulates the outcome and user-facing feedback of a player command or action.
    /// </summary>
    public sealed class PlayerActionResult
    {
        public bool Success { get; init; }
        public PlayerActionResultKind Kind { get; init; }
        public string Message { get; init; } = string.Empty;
        public ChatCommandResultKind CommandKind { get; init; }

        /// <summary>
        /// A line retail prints before the echo of a command it refuses (<see cref="PlayerActionResultKind.CommandError"/>), white
        /// as the echo: "Spelling of name is incorrect." for a party command with no name (<see cref="NameMisspeltText"/>; retail on
        /// local LSB, 2026-12-11, #1064). Empty for none.
        /// </summary>
        public string Preface { get; init; } = string.Empty;

        public static PlayerActionResult Ok(string message, ChatCommandResultKind cmdKind = ChatCommandResultKind.LocalNotice)
            => new PlayerActionResult { Success = true, Kind = PlayerActionResultKind.Success, Message = message, CommandKind = cmdKind };

        public static PlayerActionResult Warn(string message, ChatCommandResultKind cmdKind = ChatCommandResultKind.LocalNotice)
            => new PlayerActionResult { Success = false, Kind = PlayerActionResultKind.Warning, Message = message, CommandKind = cmdKind };

        public static PlayerActionResult Fail(string message, ChatCommandResultKind cmdKind = ChatCommandResultKind.LocalNotice)
            => new PlayerActionResult { Success = false, Kind = PlayerActionResultKind.Error, Message = message, CommandKind = cmdKind };

        public static PlayerActionResult Info(string message, ChatCommandResultKind cmdKind = ChatCommandResultKind.LocalNotice)
            => new PlayerActionResult { Success = true, Kind = PlayerActionResultKind.Notice, Message = message, CommandKind = cmdKind };

        /// <summary>A line retail's client prints itself after a command (<see cref="PlayerActionResultKind.System"/>).</summary>
        public static PlayerActionResult SystemLine(string message, ChatCommandResultKind cmdKind)
            => new PlayerActionResult { Success = true, Kind = PlayerActionResultKind.System, Message = message, CommandKind = cmdKind };

        /// <summary>
        /// Retail's line for a command it refuses itself: <c>/check</c> with nothing targeted, a spell neither job can cast,
        /// a job ability the character does not have (retail client on local LSB, 2026-12-10, #1015 and #627).
        /// </summary>
        public const string CommandErrorText = "...A command error occurred.";

        /// <summary>A command refused by the client, as retail refuses it (<see cref="PlayerActionResultKind.CommandError"/>), after <paramref name="preface"/> when retail prints one (<see cref="Preface"/>).</summary>
        public static PlayerActionResult CommandError(ChatCommandResultKind cmdKind = ChatCommandResultKind.CommandError, string preface = "")
            => new PlayerActionResult { Success = false, Kind = PlayerActionResultKind.CommandError, Message = CommandErrorText, CommandKind = cmdKind, Preface = preface };

        /// <summary>
        /// The log lines of a refused command, as retail prints them, all white: <paramref name="preface"/> when there is one,
        /// the typed line as <see cref="PlayerActionService.ExpandRefusedLine"/> echoes it after "&gt;&gt; ", then <see cref="CommandErrorText"/> (#1015, #1064).
        /// </summary>
        public static IEnumerable<string> CommandErrorLines(string preface, string echoedLine)
        {
            if (preface.Length > 0) yield return preface;
            yield return $">> {echoedLine}";
            yield return CommandErrorText;
        }

        /// <summary>Retail's line before the command error of a party command that names nobody (<see cref="ChatCommandRouter.NameMisspeltText"/>, <see cref="Preface"/>).</summary>
        public const string NameMisspeltText = ChatCommandRouter.NameMisspeltText;
    }

    /// <summary>
    /// Centralized action coordinator and intent pipeline for character actions,
    /// combat initiation, spell casting, abilities, locomotion, and command execution.
    /// Enforces <see cref="FeatureRestrictions"/> and acts as the unified bridge
    /// for UI input, CLI commands, and automated gambit execution.
    /// </summary>
    public sealed partial class PlayerActionService
    {
        private readonly SessionProfile _profile;
        private readonly WorldState _world;
        private readonly LocalPlayerState _localPlayer;
        private readonly CombatPacketModule _combatModule;
        private readonly ChatPacketModule _chatModule;
        private readonly PartyPacketModule _partyModule;
        private readonly EntityPacketModule _entityModule;
        private readonly LifecyclePacketModule _lifecycleModule;
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;

        public WorldEntity? CurrentTarget { get; private set; }

        /// <summary>
        /// <see cref="System.Diagnostics.Stopwatch"/> timestamp of the last change to a new target (0 before any), which
        /// starts the target's selection flash; changing target again restarts it on the new one.
        /// </summary>
        public long TargetSelectedTimestamp { get; private set; }
        public bool IsLockedOn { get; private set; }

        /// <summary>
        /// Whether the target is held unseen: a knockout closes the Target window, its lock frame and the cursor over the
        /// target and lets the lock-on go, but the target stays (#1540). Retail on local LSB, 2026-12-22, a party member and
        /// a monster being fought: C2S 0x015 kept naming the target and its party row kept the arrow, KO'd and after the
        /// Raise; Confirm then opened the command menu on it, still with no Target window, and Cancel dropped it. Taking a
        /// target, the same one too (<c>/attack</c> does), shows the window again. So does a sub-target cursor
        /// that starts on or moves to another entity, or ends; until then neither has a window or cursor on screen
        /// (<see cref="VisibleSubTargeting"/>). A typed self-only action's starts unseen too, and a typed
        /// <c>&lt;stpt&gt;</c> or <c>&lt;stal&gt;</c> leaves the target unseen to its end and after.
        /// </summary>
        public bool IsTargetUnseen { get; private set; }

        public CombatState? Combat => _combatModule?.State;
        public event Action<WorldEntity?>? TargetChanged;
        public event Action<bool>? LockOnChanged;
        public event Action<Vector3, byte>? LocalPlayerMoved;

        /// <summary>
        /// The lock-on keys. They do nothing while KO'd; after the Raise they lock on to a target kept unseen, which stays
        /// without its window (retail on local LSB, 2026-12-22, #1540).
        /// </summary>
        public void ToggleLockOn()
        {
            if (_localPlayer.IsDead)
            {
                GordianLog.Info(LogCategories.LockOn, "Lock-on ignored while KO'd.");
                return;
            }
            if (CurrentTarget == null && Combat is { IsEngaged: true, TargetServerId: not 0 } engaged
                && _world.TryGetByServerId(engaged.TargetServerId, out var engagedTarget) && engagedTarget != null)
            {
                SetTarget(engagedTarget); // engaged by the server with nothing selected: lock on to the fight
            }

            if (CurrentTarget != null)
            {
                SetLockOn(!IsLockedOn);
            }
            else
            {
                SetLockOn(false);
            }
        }

        public void SetLockOn(bool locked)
        {
            if (IsLockedOn != locked)
            {
                IsLockedOn = locked;
                if (Combat != null)
                {
                    Combat.IsLockedOn = locked;
                }
                LockOnChanged?.Invoke(IsLockedOn);
            }
        }

        public WorldState World => _world;
        public LocalPlayerState LocalPlayer => _localPlayer;
        public SessionProfile Profile => _profile;

        /// <summary>
        /// The session's collision toggles (<c>/collision</c>), read by the locomotion controller.
        /// </summary>
        public CollisionSettings Collision { get; } = new();

        /// <summary>
        /// The session's knockback option (<c>/anchor</c>), read when a knockback lands on the player.
        /// </summary>
        public KnockbackSettings Knockback { get; } = new();

        /// <summary>
        /// The session's action freeze option (<c>/actionfreeze</c>, #511), read by the locomotion controller.
        /// </summary>
        public ActionFreezeSettings ActionFreeze { get; } = new();

        /// <summary>
        /// The character's stock UI layout, edited by <c>/uilayout</c> and read by the HUD.
        /// </summary>
        public StockUiLayout UiLayout { get; set; } = new();

        /// <summary>
        /// The opt-in unlocked stock UI: window regions the HUD registers each frame and the mouse drag that moves
        /// them (<c>/uilayout unlock</c>); locked at every launch.
        /// </summary>
        public StockUiDragController UiDrag { get; } = new();

        /// <summary>The mouse pointer over the viewport (the stock UI draws its hover pointer there over menu entries).</summary>
        public StockUiPointer UiPointer { get; } = new();

        /// <summary>
        /// The stock menu system (main menu, sub-menus, yes/no prompts), fed by the locomotion controller's input
        /// tick and drawn by the HUD.
        /// </summary>
        public StockUiMenuController Menus { get; }

        /// <summary>The dead character's home point window and its Raise / Tractor prompts (#103).</summary>
        public StockUiDeathMenu DeathMenu { get; }

        /// <summary>
        /// Handles the debug audio commands <c>/playsound</c> (false) and <c>/playmusic</c> (true) with their arguments and
        /// returns the reply; set by the client's audio engine (null: no audio).
        /// </summary>
        public Func<bool, string, string>? DebugAudioCommand { get; set; }

        /// <summary>
        /// <c>/reloaddats</c> (#374): re-indexes the VFS packs (<c>resources/dats</c>, <c>resources/assets</c>, <c>vfs.json</c>)
        /// and drops every cache built from the DATs, so the zone, models, textures, stock UI and tables are read again;
        /// returns the reply. Set by the app (null without the game's resources).
        /// </summary>
        public static Func<string>? DatReloader { get; set; }

        private StockUiSettings _uiSettings = new();
        private ConfigPacketModule? _configModule;

        /// <summary>
        /// The character's stock config-menu settings (<see cref="StockUiSettings"/>), shown and edited by the config
        /// pages. Server-scoped settings (auto-target, character information, chat filters) are mirrored from the
        /// server's 0x0B4 and sent back through <see cref="ConfigModule"/> when changed.
        /// </summary>
        public StockUiSettings UiSettings
        {
            get => _uiSettings;
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                if (ReferenceEquals(_uiSettings, value)) return;
                _uiSettings.Changed -= OnUiSettingChanged;
                _uiSettings.ChatFiltersChanged -= OnChatFiltersChanged;
                _uiSettings = value;
                _uiSettings.Changed += OnUiSettingChanged;
                _uiSettings.ChatFiltersChanged += OnChatFiltersChanged;
                Menus.Settings = value;
                SyncUiSettingsFromServer();
            }
        }

        /// <summary>The inventory packet module (equipment, style lock, Auction House); null in sessions without one.</summary>
        public InventoryPacketModule? InventoryModule { get; set; }

        /// <summary>The progression packet module (events, key items, Mog House, Unity); null in sessions without one.</summary>
        public ProgressionPacketModule? ProgressionModule { get; set; }
        public TreasurePacketModule? TreasureModule { get; set; }
        public CraftingPacketModule? CraftingModule { get; set; }

        /// <summary>The social packet module (<c>/itemsearch</c>, <c>/blacklist</c>, delivery box, linkshell items); null in sessions without one.</summary>
        public SocialPacketModule? SocialModule { get; set; }

        /// <summary>The search (cache) server service (<c>/sea</c>); null in sessions without one.</summary>
        public Gordian.Core.Network.Search.SearchService? SearchService { get; set; }

        /// <summary>The everyday command packet module (<c>/heal</c>, <c>/sit</c>, <c>/random</c>, votes, wide scan); null in sessions without one.</summary>
        public PlayerCommandPacketModule? CommandModule { get; set; }

        /// <summary>The login-time data module (<c>/jobmasterdisp</c>, Blue Mage and automaton changes); null in sessions without one.</summary>
        public LoginDataPacketModule? LoginDataModule { get; set; }

        /// <summary>The configuration packet module (S2C 0x0B4, C2S 0x0DB / 0x0DC); null in sessions without one.</summary>
        public ConfigPacketModule? ConfigModule
        {
            get => _configModule;
            set
            {
                if (ReferenceEquals(_configModule, value)) return;
                if (_configModule != null) _configModule.State.Changed -= SyncUiSettingsFromServer;
                _configModule = value;
                if (value != null)
                {
                    value.State.Changed += SyncUiSettingsFromServer;
                    SyncUiSettingsFromServer();
                }
            }
        }

        private void SyncUiSettingsFromServer()
        {
            var state = _configModule?.State;
            if (state is not { Received: true }) return;
            _uiSettings.ApplyServer(
                state.IsSet(PlayerConfigFlags.AutoTargetOff),
                state.IsSet(PlayerConfigFlags.Anonymity),
                state.SystemMessageFilterLevel,
                state.MessageFilter1,
                state.MessageFilter2);
        }

        private void OnUiSettingChanged(StockUiSettingKey key, int value)
        {
            switch (key)
            {
                case StockUiSettingKey.AutoTarget:
                    _ = SendConfigFlagAsync(PlayerConfigFlags.AutoTargetOff, value == 0);
                    break;
                case StockUiSettingKey.CharacterInfoHidden:
                    _ = SendConfigFlagAsync(PlayerConfigFlags.Anonymity, value != 0);
                    break;
                case StockUiSettingKey.SystemMessageFilterLevel:
                    _ = SendSystemMessageFilterLevelAsync(value);
                    break;
                case StockUiSettingKey.StyleLock:
                    _ = SendStyleLockSettingAsync(value != 0);
                    break;
            }
        }

        /// <summary>
        /// Config > Misc. 3 > Style Lock changed by the player: Static sends C2S 0x053 Enable and Normal sends Disable, and
        /// <see cref="StyleLock"/> follows (XiPackets world/client/0x0053). Loading the saved setting never raises the change.
        /// </summary>
        private async Task SendStyleLockSettingAsync(bool locked)
        {
            var module = InventoryModule;
            if (module == null) return;
            var mode = locked ? LockstyleMode.Enable : LockstyleMode.Disable;
            try
            {
                await module.SetLockstyleAsync(mode).ConfigureAwait(false);
                NoteStyleLockSent(mode);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"Style lock {mode} could not be sent: {ex.Message}");
            }
        }

        private void OnChatFiltersChanged(uint messageFilter1, uint messageFilter2) => _ = SendChatFiltersAsync(messageFilter1, messageFilter2);

        private async Task SendConfigFlagAsync(PlayerConfigFlags flag, bool on)
        {
            var module = _configModule;
            if (module == null) return;
            try
            {
                await module.SetFlagAsync(flag, on).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"Config flag {flag} could not be sent: {ex.Message}");
            }
        }

        private async Task SendSystemMessageFilterLevelAsync(int level)
        {
            var module = _configModule;
            if (module == null) return;
            try
            {
                await module.SetSystemMessageFilterLevelAsync(level).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"System message filter level could not be sent: {ex.Message}");
            }
        }

        private async Task SendChatFiltersAsync(uint messageFilter1, uint messageFilter2)
        {
            var module = _configModule;
            if (module == null) return;
            try
            {
                await module.SetChatFiltersAsync(messageFilter1, messageFilter2).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"Chat filters could not be sent: {ex.Message}");
            }
        }

        public PlayerActionService(
            SessionProfile profile,
            WorldState world,
            LocalPlayerState localPlayer,
            CombatPacketModule combatModule,
            ChatPacketModule chatModule,
            PartyPacketModule partyModule,
            EntityPacketModule entityModule,
            LifecyclePacketModule lifecycleModule,
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback)
        {
            _profile = profile ?? throw new ArgumentNullException(nameof(profile));
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _localPlayer = localPlayer ?? throw new ArgumentNullException(nameof(localPlayer));
            _combatModule = combatModule ?? throw new ArgumentNullException(nameof(combatModule));
            _chatModule = chatModule ?? throw new ArgumentNullException(nameof(chatModule));
            _partyModule = partyModule ?? throw new ArgumentNullException(nameof(partyModule));
            _entityModule = entityModule ?? throw new ArgumentNullException(nameof(entityModule));
            _lifecycleModule = lifecycleModule ?? throw new ArgumentNullException(nameof(lifecycleModule));
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));

            Menus = new StockUiMenuController
            {
                LogoutRequested = shutdown => _lifecycleModule.RequestLogoutAsync(
                    shutdown ? ReqLogoutMode.ShutdownOn : ReqLogoutMode.LogoutOn,
                    shutdown ? ReqLogoutKind.Shutdown : ReqLogoutKind.Logout),
                IsUnconscious = () => _localPlayer.IsDead,
                IsInEvent = () => this.IsInEvent,
                CurrentWindowSkin = () => UiLayout.WindowSkin,
                WindowSkinSelected = skin => UiLayout.SetWindowSkin(skin),
                CurrentPartyIcons = () => UiLayout.ShowPartyStatusIcons,
                PartyIconsSelected = on => UiLayout.SetShowPartyStatusIcons(on),
                ShowMeritCategoryTotals = () => UiLayout.ShowMeritCategoryTotals,
                TargetCommand = RunMenuTargetCommandAsync,
                Clock = _world.Clock,
            };
            // The Items and Equipment windows (#351, #352): whom an item is used on, and the job and level gear is checked against.
            Menus.ItemUseTarget = ResolveItemUseTarget;
            // Items go through the sub-target cursor (#353), and the list they came from comes back afterwards. Its help bar
            // reads "Items" over the list's line (retail on local LSB, 2026-12-11, #1090).
            Menus.ItemSubTarget = (row, validTargets, help) => BeginItemSubTarget(row.Container, row.Slot, row.ItemId, validTargets,
                onFinished: () => Menus.ResumeItemWindow(), helpTitle: StockUiItems.TitleItems, help: help);
            Menus.EquipCharacter = () => new StockUiEquipCharacter((byte)_localPlayer.MainJob, _localPlayer.MainJobLevel);
            Menus.Settings = _uiSettings;
            DeathMenu = new StockUiDeathMenu(Menus, _localPlayer, HomePointAsync, AnswerDeathOfferAsync) { EventHolds = () => IsInEvent };
            WireActionMenus();
            _uiSettings.Changed += OnUiSettingChanged;
            _uiSettings.ChatFiltersChanged += OnChatFiltersChanged;

            _localPlayer.ServerStatusChanged += OnLocalServerStatusChanged;
            _world.EntityUpdated += OnEntityUpdated;
            _world.EntityDespawned += OnEntityDespawned;
            _world.WorldCleared += OnWorldCleared;
            _combatModule.State.EngagementChanged += OnEngagementChanged;
            _combatModule.State.AssistTargetReceived += OnAssistTargetReceived;
            _combatModule.State.ActionExecuted += OnActionExecuted;
        }

        /// <summary>
        /// The action service for the session <paramref name="parser"/> decodes: its outgoing packets go through the
        /// parser's packet modules and send callback (#433: the engine builds it on top of the protocol session).
        /// </summary>
        public static PlayerActionService ForParser(PacketParser parser)
        {
            ArgumentNullException.ThrowIfNull(parser);
            return new PlayerActionService(
                parser.Profile,
                parser.World,
                parser.LocalPlayer,
                parser.CombatModule,
                parser.ChatModule,
                parser.PartyModule,
                parser.EntityModule,
                parser.LifecycleModule,
                parser.SendChunk)
            {
                ConfigModule = parser.ConfigModule,
                InventoryModule = parser.InventoryModule,
                ProgressionModule = parser.ProgressionModule,
                TreasureModule = parser.TreasureModule,
                CraftingModule = parser.CraftingModule,
                SocialModule = parser.SocialModule,
                SearchService = parser.Search,
                CommandModule = parser.CommandModule,
                LoginDataModule = parser.LoginDataModule,
            };
        }

        /// <summary>
        /// An action aimed at the character arrived (S2C 0x028, network thread) while it holds no target: whoever acted becomes
        /// its target, with "Target Selection" (se9), as retail does. Your own action on yourself therefore targets you (#886)
        /// and one on someone else leaves you with no target (#1466). Retail on local LSB, 2026-12-20, nothing targeted: another
        /// player's Cure (its start, and its finish when the target is cleared in between), Devotion and Catholicon, in a party
        /// or not, and a Forest Hare's hits, misses, Foot Kick and Dust Cloud each target the one acting; your own Cure,
        /// Devotion and Catholicon on a party member take nothing, and neither does being reached by an action whose first
        /// target is someone else (Protectra V, Sacrosanctity). A target held stays. An interrupted cast
        /// names its caster as its target, so your own targets you, whoever it was for (retail, 3 of 3 the same day).
        /// PROVISIONAL: the kinds not tried (ranged, pets') are taken to do the same.
        /// se9 comes 0.042-0.069 s after the packet (2026-12-12 and 2026-12-20, cross-correlation), and no S2C 0x058 comes with it.
        /// A zone-in clears the target, so retail plays it at the first ability on yourself after each zone-in. A target picked
        /// with the sub-target cursor is taken by its Confirm (<see cref="ConfirmSubTargetAsync"/>).
        /// <para>
        /// This is looser than the targeting keys (<see cref="TargetCycling.IsTargetable"/>). Retail on local LSB, 2026-12-21,
        /// flags read from the packets: a monster with TargetOff or InvisFlag that attacks you is targeted, and so are another
        /// player under Invisible and yourself under a GM <c>!hide</c>; a monster with HideFlag or SleepFlag is not. A despawned or dead
        /// actor is left out too (not tried), as is an auto-target only one: XiPackets says retail takes it once it attacks
        /// you, but no monster in LandSandBoat's data carries that flag, and GordianXI does not draw it.
        /// </para>
        /// </summary>
        private void OnActionExecuted(CombatActionRecord record)
        {
            if (CurrentTarget != null || record.Targets.Count == 0 || record.Targets[0].TargetId != _localPlayer.ServerId) return;
            if (!_world.TryGetByServerId(record.ActorId, out var actor) || actor == null) return;
            if (!actor.IsSpawned || actor.IsHiddenByServer || actor.IsSleeping || actor.IsDeadBattleEntity) return;
            GordianLog.Debug(LogCategories.Action, $"{record.Category} on you by 0x{actor.ServerId:X8} targets it.");
            SetTarget(actor, StockUiSoundCue.TargetSelect);
            _targetTakenWhileOff = CurrentTarget == actor && actor.IsTargetOff;
        }

        /// <summary>
        /// The target was already TargetOff when its action on you took it (<see cref="OnActionExecuted"/>), so an update that
        /// repeats the flag does not let it go: retail kept such a monster targeted through one (local LSB, 2026-12-21, #1466).
        /// </summary>
        private bool _targetTakenWhileOff;

        /// <summary>
        /// The server picked the character's target (S2C 0x058: the <c>/assist</c> answer, or a new battle target): the
        /// cursor moves to it, as XiPackets describes the client's handler. An id of 0 (no target) or an entity not in the
        /// zone changes nothing.
        /// An unasked-for 0x058 while the character is in battle (engaged locally, or the server's S2C 0x037 status still
        /// "engaged" after the old target died) is an auto-target swap (#439, maintainer's retail note in the #433 round 1):
        /// the engagement follows the new target, a lock-on the old target's death let go comes back on it, and the engaged
        /// command menu opens on it (moving the cursor closed the old target's menu). Another open menu (the main menu, a
        /// list) is left alone. The answer to our own <c>/assist</c> only moves the cursor: assisting never changes the
        /// battle target (LandSandBoat sends 0x058 for it without touching the attack state).
        /// Round 1 log (2026-10-25): LandSandBoat follows the new target's 0x058 with a second one for target 0 in the same
        /// datagram (<c>CAttackState::UpdateTarget</c> hands <c>OnChangeTarget</c> the pointer it resolved before the
        /// auto-target search), and the old target's death update comes first; the 0 is ignored.
        /// </summary>
        private void OnAssistTargetReceived(uint serverId)
        {
            bool answersAssist = _assistRequestedAt != 0
                && System.Diagnostics.Stopwatch.GetElapsedTime(_assistRequestedAt) < ServerAnswerWindow;
            if (serverId == 0 || serverId == _localPlayer.ServerId) return;
            if (!_world.TryGetByServerId(serverId, out var entity) || entity == null) return;
            _assistRequestedAt = 0;
            SetTarget(entity);
            var combat = Combat;
            if (answersAssist || combat == null) return;
            if (!combat.IsEngaged && _localPlayer.ServerStatus != StatusEngaged) return;
            if (combat.IsEngaged && combat.TargetServerId == serverId) return; // the engage's own 0x058
            GordianLog.Info(LogCategories.Action, $"Server moved the engagement to 0x{serverId:X8} (S2C 0x058).");
            combat.Engage(serverId, entity.TargetIndex);
            if (_relockAfterTargetDied != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_relockAfterTargetDied) < ServerAnswerWindow)
                SetLockOn(true);
            _relockAfterTargetDied = 0;
            if (Menus.OpenMenus.Count == 0) OpenTargetCommandMenu();
        }

        /// <summary>
        /// How long after our <c>/assist</c> (or the engaged target's death) a 0x058 counts as its answer (or swap), and after
        /// our Attack an engaged status does (#739; retail on LandSandBoat was answered in 0.44 s, 2026-12-02), so a refused
        /// attack's request is not taken for an engagement the server starts later on its own.
        /// </summary>
        private static readonly TimeSpan ServerAnswerWindow = TimeSpan.FromSeconds(5);

        /// <summary>When we last sent <c>/assist</c> (a Stopwatch timestamp), 0 once answered.</summary>
        private long _assistRequestedAt;

        /// <summary>When the locked-on engaged target died (a Stopwatch timestamp), so an auto-target swap locks on again; 0 for none.</summary>
        private long _relockAfterTargetDied;

        /// <summary>
        /// Engaging locks on when the player enabled <see cref="StockUiSettingKey.AutoLockOnEngage"/> (#137). PROVISIONAL:
        /// retail has no confirmed auto-lock option; the turn toward the target is gradual (never on the engage frame).
        /// </summary>
        private void OnEngagementChanged()
        {
            var combat = Combat;
            if (combat is not { IsEngaged: true } || !_uiSettings.IsOn(StockUiSettingKey.AutoLockOnEngage)) return;
            if (CurrentTarget == null && _world.TryGetByServerId(combat.TargetServerId, out var fought) && fought != null) SetTarget(fought);
            if (CurrentTarget != null) SetLockOn(true);
        }

        #region Engagement Start

        /// <summary>The text retail prints, in the error colour, for an attack it refuses itself (LandSandBoat, Ashita, 2026-12-02).</summary>
        public const string CannotAttackTarget = "Cannot attack target.";

        /// <summary>An Attack sent and not yet answered: its target's server id and when it was sent (a Stopwatch timestamp).</summary>
        private sealed record AttackRequest(uint ServerId, long RequestedAt);

        /// <summary>The last Attack sent (<see cref="AttackAsync"/>), until the server confirms an engagement; null for none.</summary>
        private AttackRequest? _attackRequest;

        /// <summary>Whether <paramref name="entity"/> is the character's own pet (S2C 0x068), which is a monster on the wire.</summary>
        private bool IsOwnPet(WorldEntity entity) => PetSnapshot?.Invoke() is { } pet && pet.ServerId == entity.ServerId;

        /// <summary>
        /// Whether <c>/attack</c> may ask the server to engage <paramref name="target"/>: a monster or a pet entity, not your
        /// own pet. The retail client refuses another player, itself, an NPC and its own Trust with "Cannot attack target."
        /// and sends no 0x01A (LandSandBoat, Ashita packet log, 2026-12-02, #739); doors and your own pet are refused the same
        /// way as an *Inference*. Another player's pet goes to the server, which refuses it. Ballista and other
        /// player-versus-player fights are not handled.
        /// </summary>
        private bool CanBeAttacked(WorldEntity target) => target.Type is EntityType.Monster or EntityType.Pet && !IsOwnPet(target);

        /// <summary>
        /// The server took an attack (the character's S2C 0x037 status turned engaged): the engagement starts on the target
        /// of the last Attack sent, or else the target the server last named (S2C 0x058, which LandSandBoat sends just
        /// before the status), and the engaged command menu opens if no menu is up, as retail does after <c>/attack</c>
        /// (2026-12-02). Until then the client is not engaged (#739): a refused attack (a monster another party claimed, one
        /// out of reach, LandSandBoat's silent refusals while resting or crafting) leaves nothing to undo, and the next
        /// <c>/attack</c> is a fresh Attack rather than a switch the server ignores. Retail on LandSandBoat drew no weapon
        /// for an attack refused as already claimed (30 fps recording, 2026-12-02; round trip 33 ms).
        /// </summary>
        private void ConfirmEngagement()
        {
            var combat = Combat;
            if (combat == null || combat.IsEngaged) return;
            var request = Interlocked.Exchange(ref _attackRequest, null);
            if (request != null && System.Diagnostics.Stopwatch.GetElapsedTime(request.RequestedAt) >= ServerAnswerWindow) request = null;
            uint serverId = request?.ServerId ?? combat.AssistTargetServerId;
            if (serverId == 0 || !_world.TryGetByServerId(serverId, out var target) || target == null)
            {
                GordianLog.Warn(LogCategories.Action, $"Server status turned engaged, but its target 0x{serverId:X8} is not known; not engaging.");
                return;
            }
            GordianLog.Info(LogCategories.Action, $"Server confirmed the engagement on 0x{serverId:X8} ({(request != null ? "our attack" : "the server's target")}).");
            combat.Engage(target.ServerId, target.TargetIndex);
            if (request != null && Menus.OpenMenus.Count == 0) OpenTargetCommandMenu();
        }

        #endregion

        #region Engagement End

        // LandSandBoat xi.animation status values (data/enums/animation.yaml).
        private const byte StatusEngaged = 1;
        private const byte StatusDespawning = 2;
        private const byte StatusDead = 3;

        /// <summary>
        /// The character's S2C 0x037 status turned engaged: the server took the attack, and the engagement starts
        /// (<see cref="ConfirmEngagement"/>). It left "engaged" (e.g. after the target died): the weapon goes away (the
        /// renderer plays the sheathe) and the engaged target is dropped, as the legacy client does. A knockout keeps the
        /// target, unseen (<see cref="IsTargetUnseen"/>).
        /// </summary>
        private void OnLocalServerStatusChanged(byte previous, byte current)
        {
            if (_localPlayer.IsDead && !LocalPlayerState.IsDeathStatus(previous))
            {
                OnKnockedOut();
                return;
            }
            if (current == StatusEngaged && previous != StatusEngaged) ConfirmEngagement();
            else if (previous == StatusEngaged && current != StatusEngaged) EndEngagement();
        }

        /// <summary>
        /// The character was knocked out: the engagement, the lock-on and a sub-target being picked end, and the target is
        /// kept unseen (<see cref="IsTargetUnseen"/>, #1540).
        /// </summary>
        private void OnKnockedOut()
        {
            if (_subTarget != null) CancelSubTarget();
            if (Combat is { IsEngaged: true } combat) combat.Disengage();
            _relockAfterTargetDied = 0;
            SetLockOn(false);
            IsTargetUnseen = CurrentTarget != null;
            if (CurrentTarget is { } kept) GordianLog.Info(LogCategories.Action, $"Knocked out: target 0x{kept.ServerId:X8} kept without its window.");
        }

        /// <summary>
        /// The engaged target died: end the engagement and drop it as the target. A selected target that died is dropped too
        /// (#327). A selected or engaged target the server no longer lets be targeted (TargetOff, HideFlag, SleepFlag,
        /// auto-target only; #334) is let go (#710, <see cref="LetGoOfUntargetableTarget"/>), except one that was TargetOff
        /// already when its action took it (<see cref="_targetTakenWhileOff"/>), and a sub-target cursor on it is
        /// cancelled as on a despawn, so the target window goes back to the main target (#710 round 5: a Thunder cursor on a
        /// burrowing Tunnel Worm stayed open). One taking part in the running event is kept.
        /// </summary>
        private void OnEntityUpdated(WorldEntity entity)
        {
            if (entity.Type == EntityType.Player && entity.ServerId == _localPlayer.ServerId) return;
            bool engagedOnIt = Combat is { IsEngaged: true } engaged && engaged.TargetServerId == entity.ServerId;
            bool engagedDied = engagedOnIt && (entity.Hpp == 0 || entity.AnimationState is StatusDead or StatusDespawning);
            // A sub-target cursor on a monster that dies goes at once, as the target does (#770, the maintainer's retail check on
            // local LSB, 2026-12-04): before, it stayed on the corpse until the despawn, and Confirm sent an Attack on it.
            if ((engagedDied || entity.IsDeadBattleEntity) && _subTarget is { } onCorpse && onCorpse.Current.ServerId == entity.ServerId)
            {
                GordianLog.Info(LogCategories.Action, $"Sub-target 0x{entity.ServerId:X8} died, cancelling the {onCorpse.Name} cursor.");
                CancelSubTarget();
            }
            if (engagedDied)
            {
                EndEngagement();
                return;
            }
            if (entity.IsInEvent) return;
            bool selected = CurrentTarget?.ServerId == entity.ServerId;
            if (selected && !entity.IsTargetOff) _targetTakenWhileOff = false;
            // WorldEntity.IsServerTargetable's flags without InvisFlag: a party member under the Invisible spell can still be
            // targeted (for a cure), and retail keeps such a target (the maintainer's check, 2026-12-01).
            bool untargetable = (entity.IsTargetOff && !(selected && _targetTakenWhileOff)) || entity.IsHiddenByServer || entity.IsSleeping;
            if (entity.IsDeadBattleEntity)
            {
                if (selected) ClearTarget();
            }
            else if (untargetable && (engagedOnIt || selected))
            {
                LetGoOfUntargetableTarget(entity, engagedOnIt);
            }
            // After the let-go, so the lock-on the cursor set aside does not come back on a target just dropped.
            if (untargetable && _subTarget is { } picking && picking.Current.ServerId == entity.ServerId)
            {
                GordianLog.Info(LogCategories.Action, $"Sub-target 0x{entity.ServerId:X8} can no longer be targeted, cancelling the {picking.Name} cursor.");
                CancelSubTarget();
            }
        }

        /// <summary>
        /// The selected or engaged target can no longer be targeted (a worm burrowing turns TargetOff, then hidden; #710): the
        /// target is dropped, and C2S 0x01A attack-off is sent only where retail was seen to need it, when engaged on the target
        /// or when it is a monster. Retail on LandSandBoat (West Ronfaure, 2026-12-01, Ashita's packet log): 0.37 s after the
        /// TargetOff update of a worm it was engaged on from range, the client sent attack-off (action 4) naming itself,
        /// sheathed and dropped the target; it sent the same attack-off for a worm it only had selected. The server answered
        /// with an empty S2C 0x058. Without it the client stayed engaged on a target the server never fought, and every new
        /// target became a target switch the server ignored.
        /// <para>
        /// A selected NPC or player is only dropped, without a packet (round 5: the attack-off went out for a Treasure Casket
        /// turning TargetOff while selected). The maintainer's retail check with a second character (2026-12-01): under the
        /// Invisible spell the target stays (InvisFlag is not read), under a GM <c>!hide</c> it goes away. While fighting
        /// another monster a selected monster is only dropped too: an attack-off would end that fight (no retail capture of
        /// this case). Only TargetOff was captured; that HideFlag, SleepFlag and auto-target only do the same is an
        /// *Inference* from their taking the entity out of targeting too (#334).
        /// </para>
        /// </summary>
        private void LetGoOfUntargetableTarget(WorldEntity entity, bool engagedOnIt)
        {
            bool sendsAttackOff = engagedOnIt || (entity.Type == EntityType.Monster && Combat is not { IsEngaged: true });
            GordianLog.Info(LogCategories.Action, $"Target 0x{entity.ServerId:X8} can no longer be targeted (targetOff={entity.IsTargetOff} hidden={entity.IsHidden} sleeping={entity.IsSleeping} autoTargetOnly={entity.IsAutoTargetOnly}){(sendsAttackOff ? ", sending C2S 0x01A attack-off." : ", dropping it.")}");
            if (CurrentTarget?.ServerId == entity.ServerId) ClearTarget();
            if (sendsAttackOff) _ = SendAttackOffAsync();
        }

        /// <summary>Sends C2S 0x01A attack-off naming the local player, as retail does when it lets go of a target (#710).</summary>
        private async Task SendAttackOffAsync()
        {
            try
            {
                // Ends the engagement too (RequestAttackOffAsync), before its first await.
                await _combatModule.RequestAttackOffAsync(_localPlayer.ServerId, SelfIndex).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Attack-off after losing the target failed: {ex.Message}", ex);
            }
        }

        /// <summary>The engaged or selected target despawned: end the engagement and drop the target.</summary>
        private void OnEntityDespawned(WorldEntity entity)
        {
            if (_subTarget is { } picking && picking.Current.ServerId == entity.ServerId) CancelSubTarget();
            if (Combat is { IsEngaged: true } combat && combat.TargetServerId == entity.ServerId)
            {
                EndEngagement();
            }
            else if (CurrentTarget != null && CurrentTarget.ServerId == entity.ServerId)
            {
                ClearTarget();
            }
        }

        /// <summary>
        /// The world was emptied (a zone change, including into the same zone, or the session ending): its entities are gone, so the
        /// target and a sub-target being picked go with them, and with them the target window, cursor and name plate (#517: the
        /// Adoulin Waypoint's tag stayed up after zoning). <see cref="WorldState.Clear"/> raises no despawn per entity.
        /// </summary>
        private void OnWorldCleared()
        {
            if (_subTarget != null) CancelSubTarget();
            if (CurrentTarget != null) ClearTarget();
        }

        /// <summary>
        /// Ends the engagement locally (the server has already ended it, so no disengage request is sent) and clears the
        /// target if it is the one the character was fighting. After the player's own disengage the engagement is already
        /// over here, and the target stays, as retail keeps it (retail on local LSB with a packet log, 2026-12-14, #1306:
        /// <c>/attack on</c> and <c>/a &lt;t&gt;</c> after <c>/attack off</c> attacked the same monster).
        /// </summary>
        private void EndEngagement()
        {
            var combat = Combat;
            if (combat == null) return;
            // Our own disengage has already ended it here (CombatState.Disengage keeps the target's id).
            if (!combat.IsEngaged) return;
            uint engagedTarget = combat.TargetServerId;
            _relockAfterTargetDied = IsLockedOn ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            combat.Disengage();
            if (CurrentTarget != null && (engagedTarget == 0 || CurrentTarget.ServerId == engagedTarget)) ClearTarget();
        }

        #endregion

        #region Targeting Subsystem

        /// <summary>
        /// Selects an entity as the active target. A new target plays "Target Switch" (se10), the first one too, as retail plays
        /// se10 for the first Tab and each Tab after it (#705, 2026-12-06); clearing the target or keeping the same one plays
        /// nothing.
        /// </summary>
        public void SetTarget(WorldEntity? target) => SetTarget(target, StockUiSoundCue.TargetSwitch);

        /// <summary>Selects an entity as the active target; a new one plays <paramref name="cue"/>.</summary>
        private void SetTarget(WorldEntity? target, StockUiSoundCue cue)
        {
            // Retail cannot target anything else while a check window is open (in-game check 2026-10-07); clearing
            // the target (it went away) still goes through.
            if (CurrentTarget != target && target != null && Menus.IsCheckOpen) return;
            IsTargetUnseen = false;
            if (CurrentTarget != target)
            {
                // The command menu is about the target it was opened on; it closes with it. A Switch Target cursor over it stays
                // up (#770, retail on local LSB 2026-12-03: the engaged monster died, the menu closed, the cursor on another
                // monster stayed; one on the monster that died goes with it, OnEntityUpdated).
                if (Menus.CommandMenuTarget is { } open && open.TargetServerId != target?.ServerId) Menus.CloseCommandMenu();
                CurrentTarget = target;
                _targetTakenWhileOff = false;
                _localPlayer.MainTargetIndex = target?.TargetIndex ?? 0; // C2S 0x015 facetarget (#723)
                // The player's own head turns toward its target as the server turns it for other clients (#1020).
                if (LocalEntity() is { } self) self.FaceTargetIndex = _localPlayer.MainTargetIndex;
                if (target == null)
                {
                    SetLockOn(false);
                }
                else
                {
                    TargetSelectedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                    Menus.RaiseSoundCue(cue);
                }
                TargetChanged?.Invoke(CurrentTarget);
            }
        }

        /// <summary>
        /// Attempts to target an entity by server ID.
        /// </summary>
        public bool SetTargetByServerId(uint serverId)
        {
            if (serverId == 0)
            {
                ClearTarget();
                return true;
            }

            if (_world.TryGetByServerId(serverId, out var entity) && entity != null)
            {
                SetTarget(entity);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Attempts to target an entity by zone target/actor index.
        /// </summary>
        public bool SetTargetByIndex(ushort targetIndex)
        {
            if (_world.TryGetByTargetIndex(targetIndex, out var entity) && entity != null)
            {
                SetTarget(entity);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Attempts to target an entity by name.
        /// </summary>
        public bool SetTargetByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                ClearTarget();
                return true;
            }

            if (_world.TryGetByName(name, out var entity) && entity != null)
            {
                SetTarget(entity);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Targets the member in <paramref name="slot"/> (1-5) of your own party, counting the other members in party
        /// window order (F2-F6 in retail; F1, yourself, is slot 0). Returns false when the slot is empty or the member
        /// is not in the zone.
        /// </summary>
        public bool SetTargetByPartySlot(int slot)
        {
            var others = PartyWindowOrder.OwnParty(_partyModule.State.Members, _localPlayer.ServerId)
                .Where(m => m.ServerId != _localPlayer.ServerId).ToList();
            if (slot < 1 || slot > others.Count) return false;
            if (!_world.TryGetByServerId(others[slot - 1].ServerId, out var entity) || entity == null) return false;
            SetTarget(entity);
            return true;
        }

        /// <summary>
        /// D-pad Up / Down (#668, #674): steps through your own party in window order, then on into the alliance's other
        /// parties (the upper alliance window's, then the lower's, each in window order), and wraps; only members present in
        /// this zone, yourself included. With no party or alliance member selected, starts on self. Unlike F2-F6 this is
        /// relative, not a fixed slot. The sub-target cursor's D-pad steps go the same way (<see cref="StepAllianceSubTarget"/>).
        /// </summary>
        public void CyclePartyTarget(int step)
        {
            var order = new List<uint>();
            foreach (var member in AllianceMembersInWindowOrder())
            {
                if (member.ServerId != 0 && _world.TryGetByServerId(member.ServerId, out var entity)
                    && entity != null && entity.IsSpawned && !order.Contains(member.ServerId)) order.Add(member.ServerId);
            }
            // A solo character need not have received a party-list packet.
            if (!order.Contains(_localPlayer.ServerId)) order.Insert(0, _localPlayer.ServerId);
            int index = order.IndexOf(CurrentTarget?.ServerId ?? 0);
            uint pick = index < 0 ? _localPlayer.ServerId
                : order[(index + (step < 0 ? -1 : 1) + order.Count) % order.Count];
            SetTargetByServerId(pick);
        }

        /// <summary>
        /// The entity the party and alliance lists draw their cursor arrow beside, when it has a row there: the sub-target
        /// cursor's (<c>&lt;st&gt;</c>, #240) while it is up, else the current target, however it was picked (#675, round 2:
        /// D-pad, F1-F6, Tab or a click alike); 0 for none.
        /// </summary>
        public uint PartyListCursorId =>
            SubTargeting is { } picking ? picking.Current.ServerId : CurrentTarget?.ServerId ?? 0;

        /// <summary>
        /// Your party's members, then the alliance's other parties' (by party number: the upper alliance window, then the
        /// lower), each in the party window's order.
        /// </summary>
        private IEnumerable<PartyMember> AllianceMembersInWindowOrder() =>
            PartyWindowOrder.All(_partyModule.State.Members, _localPlayer.ServerId);

        /// <summary>
        /// Clears the current target.
        /// </summary>
        public void ClearTarget()
        {
            SetLockOn(false);
            SetTarget(null);
        }

        /// <summary>
        /// The target an action goes to: the id given (its index from the world when none was given), else the entity
        /// named, else the current target, else none (id 0). The name is the entity's whenever it is in the world, so an
        /// id and index from a placeholder or the sub-target cursor name it too (#818); <paramref name="targetName"/> is
        /// used only for an id the world does not know.
        /// </summary>
        private (uint serverId, ushort targetIndex, string name) ResolveTarget(uint targetId, ushort targetIndex, string targetName)
        {
            // 1. Explicit target ID provided
            if (targetId != 0)
            {
                if (_world.TryGetByServerId(targetId, out var ent) && ent != null)
                {
                    return (targetId, targetIndex == 0 ? ent.TargetIndex : targetIndex, ent.Name);
                }
                return (targetId, targetIndex, targetName);
            }

            // 2. Named target resolution
            if (!string.IsNullOrWhiteSpace(targetName) && targetName != "<t>" && targetName != "t")
            {
                if (_world.TryGetByName(targetName, out var namedEnt) && namedEnt != null)
                {
                    return (namedEnt.ServerId, namedEnt.TargetIndex, namedEnt.Name);
                }
            }

            // 3. Fallback to active CurrentTarget
            if (CurrentTarget != null)
            {
                return (CurrentTarget.ServerId, CurrentTarget.TargetIndex, CurrentTarget.Name);
            }

            return (0, 0, string.Empty);
        }

        #endregion

        #region Combat & Action Pipeline

        /// <summary>
        /// Asks to engage (or switch to) a target: <c>/attack</c>, the target menu's Attack, macros. Refused while mounted
        /// (#437 round 1): the retail client offers no attack from a mount, and LandSandBoat would knock the rider off for it
        /// (its C2S 0x01A Attack removes the mount), which only the client can prevent. Anything but a monster or a pet
        /// entity, and your own pet, is refused without a packet (<see cref="CanBeAttacked"/>). The engagement starts when the server confirms it
        /// (<see cref="ConfirmEngagement"/>, #739), so a send prints nothing: a server refusal is the server's message. The
        /// client's own refusal is an <see cref="PlayerActionResultKind.Error"/> result.
        /// </summary>
        public async Task<PlayerActionResult> AttackAsync(uint targetId = 0, ushort targetIndex = 0)
        {
            if (_localPlayer.IsMounted)
            {
                return PlayerActionResult.Warn("You cannot attack while mounted.", ChatCommandResultKind.CombatAttack);
            }
            var (resolvedId, resolvedIdx, _) = ResolveTarget(targetId, targetIndex, string.Empty);
            // Nothing targeted: retail prints nothing (#1015).
            if (resolvedId == 0) return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.CombatAttack);
            if (!_world.TryGetByServerId(resolvedId, out var target) || target == null || !CanBeAttacked(target))
            {
                string why = target == null ? "not in the world" : IsOwnPet(target) ? "your own pet" : target.Type.ToString();
                GordianLog.Info(LogCategories.Action, $"Not attacking 0x{resolvedId:X8} ({why}): only monsters and pet entities other than your own pet can be attacked.");
                return PlayerActionResult.Fail(CannotAttackTarget, ChatCommandResultKind.CombatAttack);
            }

            // Retail: attacking another monster while engaged switches the engaged target (0x01A ChangeTarget) rather than
            // engaging anew.
            if (Combat is { IsEngaged: true } combat && combat.TargetServerId != resolvedId) return await ChangeTargetAsync(target).ConfigureAwait(false);
            try
            {
                // Before the send, so a quick confirmation finds it.
                _attackRequest = new AttackRequest(resolvedId, System.Diagnostics.Stopwatch.GetTimestamp());
                await _combatModule.RequestAttackAsync(resolvedId, resolvedIdx).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Action, $"Sent C2S 0x01A attack on 0x{resolvedId:X8}; engaged when the server confirms (S2C 0x037).");
                SetTarget(target);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatAttack);
            }
            catch (Exception ex)
            {
                // An Attack that never went out answers no engaged status.
                _attackRequest = null;
                GordianLog.Error(LogCategories.Action, $"Attack failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Attack failed: {ex.Message}", ChatCommandResultKind.CombatAttack);
            }
        }

        /// <summary>
        /// Sends C2S 0x01A change-target (action 0x0F) on <paramref name="target"/> while engaged: <c>/attack</c> on another
        /// monster, and the engaged command menu's Switch Target (#770). The engagement moves when the server names the new
        /// target (S2C 0x058, <see cref="OnAssistTargetReceived"/>), so a switch the server refuses keeps the old one (#739);
        /// the target cursor moves at once (retail on local LSB, 2026-12-03: the 0x058 came 0.44 s after the send).
        /// </summary>
        private async Task<PlayerActionResult> ChangeTargetAsync(WorldEntity target)
        {
            try
            {
                // The 0x058 that answers the switch is not an unanswered /assist's answer, which would only move the cursor.
                _assistRequestedAt = 0;
                await _combatModule.RequestActionAsync(CliActionId.ChangeTarget, target.ServerId, target.TargetIndex).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Action, $"Sent C2S 0x01A change-target on 0x{target.ServerId:X8}; the engagement moves when the server names it (S2C 0x058).");
                SetTarget(target);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatAttack);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Switching target failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Switching target failed: {ex.Message}", ChatCommandResultKind.CombatAttack);
            }
        }

        /// <summary>
        /// The engaged command menu's Switch Target (#770): the sub-target cursor over monsters, starting on the one being
        /// fought, with the command menu left on screen (<see cref="SubTargetMenus.Stay"/>). Confirm switches the engagement to
        /// the monster under the cursor (<see cref="SwitchEngagedTargetAsync"/>); Cancel goes back to the menu and sends nothing.
        /// Retail on local LSB (2026-12-03, Ashita, two level-1 dummies in West Ronfaure): the cursor starts on the engaged
        /// monster and steps between the monsters only, never onto yourself or a guard NPC on screen; the menu stays drawn
        /// with its cursor on Switch Target and its own help bar ("Select a target to auto-attack."), and Esc leaves it as it
        /// was. The cursor takes monsters only (<see cref="ActionTargetFlags.Enemy"/>; a player's pet is
        /// <see cref="EntityType.Pet"/>, #906): retail passed over another character, its Carbuncle and a guard NPC. It is violet up to 25 yalms and red beyond
        /// (<see cref="SubTargetRange.AttackRangeYalms"/>).
        /// </summary>
        public PlayerActionResult BeginSwitchTarget()
        {
            WorldEntity? engaged = null;
            if (Combat is { IsEngaged: true } combat) _world.TryGetByServerId(combat.TargetServerId, out engaged);
            return StartSubTarget(StockUiCommandMenu.SwitchTarget.Text, ActionTargetFlags.Enemy, SwitchEngagedTargetAsync, engaged,
                SubTargetMenus.Stay, ActionKind.Attack, 0, default, 0);
        }

        /// <summary>
        /// Confirm on the Switch Target cursor: change-target on the picked monster (<see cref="ChangeTargetAsync"/>), the one
        /// already fought included (retail sent it for that too; LandSandBoat answered no 0x058), and the command menu stays up
        /// with its cursor on Switch Target, now about the new target (retail). When the engagement ended while the cursor was
        /// up, Confirm engages the pick afresh with an Attack (retail on local LSB, 2026-12-03: the engaged monster died, the
        /// menu closed and the weapon was put away, the cursor on another monster stayed; Confirm sent C2S 0x01A Attack, and
        /// the engaged menu came back once the server took it). A cursor on the monster that died is cancelled with it
        /// (<see cref="OnEntityUpdated"/>).
        /// </summary>
        private async Task<PlayerActionResult> SwitchEngagedTargetAsync(WorldEntity target)
        {
            if (Combat is not { IsEngaged: true }) return await AttackAsync(target.ServerId, target.TargetIndex).ConfigureAwait(false);
            var result = await ChangeTargetAsync(target).ConfigureAwait(false);
            // Moving the target closed the menu about the old one: it opens again on the new one, its cursor on the top row
            // (Switch Target), so it reads as retail's menu staying up.
            OpenTargetCommandMenu();
            return result;
        }

        /// <summary>
        /// Whether Confirm on the current target talks to it: NPCs and doors (retail talks to those; on players and
        /// monsters it opens the command menu instead, which is not built yet).
        /// </summary>
        public bool CanTalkToTarget => CurrentTarget is { Type: EntityType.Npc or EntityType.Door };

        /// <summary>
        /// The server id of the NPC (or door) last talked to: the entity whose window the server opens in reply, e.g. the
        /// Auction Counter or an auction NPC (Port Jeuno), which the Auction House measures its walk-away distance from.
        /// </summary>
        public uint LastTalkedToId { get; private set; }

        /// <summary>Raised when Confirm is pressed on the Mog House room's door (<see cref="MogHouseRooms.ExitDoorServerId"/>).</summary>
        public event Action? MogHouseExitRequested;

        /// <summary>
        /// Set by the viewport showing this character: takes a <c>/screenshot</c>, false if it can't start one now.
        /// </summary>
        public Func<ScreenshotRequest, bool>? ScreenshotHandler { get; set; }

        /// <summary>
        /// The farthest an NPC or door can be talked to from, in yalms centre to centre (3D, as the NPC trade's
        /// <see cref="StockUiTrade.Range"/>). Retail on local LSB (2026-12-10, #955, the West Ronfaure Field Manual on flat
        /// ground, the character moved with <c>setPos</c> along one axis at eight headings): talks at 6.0, "Target out of
        /// range." at 6.125, at every heading where the book stayed on screen. Doors the same: Sea Serpent Grotto's door
        /// <c>_4w0</c>, its centre 1.3 yalms below the floor, opened from 5.63 yalms (3D) and was refused from 6.14.
        /// </summary>
        public const float TalkRangeYalms = 6.0f;

        /// <summary>"You cannot use that command while invisible." in the client's system messages (ROM/27/76, file 7031; #954).</summary>
        public const int InvisibleRefusalMessage = 172;

        /// <summary>The line of <see cref="InvisibleRefusalMessage"/>, for when the table is not loaded.</summary>
        public const string InvisibleRefusal = "You cannot use that command while invisible.";

        /// <summary>
        /// The system message retail prints instead of talking to <paramref name="target"/>, or null when it talks. Retail on
        /// local LSB (2026-12-10) refuses, in this order: while invisible (#954; a door too, Sea Serpent Grotto's <c>_4w0</c>;
        /// checked first: 7 yalms away and invisible prints the invisible line); further than <see cref="TalkRangeYalms"/> (#955); and off screen
        /// (<see cref="Input.TargetCycling.InView"/> with <paramref name="camera"/>), with the same "Target out of range." (#955: at 3.75-5.5 yalms with the book out of
        /// the picture, between the camera and the character, retail refused, and talked from the same spot and heading once the camera was swung round to it).
        /// </summary>
        private int? TalkRefusal(WorldEntity target, Graphics.ViewportCamera? camera)
        {
            if (LocalEntity() is not { } self) return null;
            if (self.IsInvisible) return InvisibleRefusalMessage;
            if (Vector3.Distance(self.Position, target.Position) > TalkRangeYalms) return StockUiTrade.OutOfRange;
            if (camera != null && !Input.TargetCycling.InView(camera, self.Position, target.Position, Input.TargetCycling.TalkViewMarginYalms)) return StockUiTrade.OutOfRange;
            return null;
        }

        /// <summary>
        /// Talks to the current target (Confirm on a targeted NPC or door): sends the 0x01A interaction, after which
        /// the server starts the NPC's event or prints its line. Refused with retail's line and no packet
        /// (<see cref="TalkRefusal"/>); <paramref name="camera"/> is the character's view, null to skip the in-view check. Retail prints the refusals in the
        /// echo colour, pale yellow (glyph cores (255, 255, 242); retail on local LSB, 2026-12-10, #955), not the error pink.
        /// </summary>
        public async Task<PlayerActionResult> TalkToTargetAsync(Graphics.ViewportCamera? camera = null)
        {
            var target = CurrentTarget;
            // Nothing to talk to: Confirm targets the closest thing or opens the command menu instead, and retail prints nothing (#1262).
            if (target == null || !CanTalkToTarget) return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.Talk);
            // The Mog House door is the client's own: Confirm on it asks before leaving, the server is told only on Yes (#354).
            if (MogHouseRooms.IsExitDoor(target))
            {
                MogHouseExitRequested?.Invoke();
                return PlayerActionResult.Ok(MogHouseRooms.ExitQuestion, ChatCommandResultKind.Talk);
            }
            if (TalkRefusal(target, camera) is { } refusal)
            {
                string text = Menus.SystemMessageText?.Invoke(refusal, string.Empty)
                    ?? (refusal == InvisibleRefusalMessage ? InvisibleRefusal : StockUiTrade.FallbackText(refusal));
                GordianLog.Info(LogCategories.Action, $"Not talking to {target.Name} (0x{target.ServerId:X8}): {text}");
                Menus.PostEcho(text);
                return PlayerActionResult.Fail(text, ChatCommandResultKind.Talk);
            }
            LastTalkedToId = target.ServerId;
            try
            {
                await _combatModule.RequestTalkAsync(target.ServerId, target.TargetIndex).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.Talk); // the server's event or line answers it (#1262)
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Talk failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Talk failed: {ex.Message}", ChatCommandResultKind.Talk);
            }
        }

        /// <summary>
        /// Opens the target command menu for the current target (Confirm on yourself, another player, a monster, a
        /// pet or a trust; NPCs and doors are talked to instead): the menu's entries depend on the target's kind,
        /// whether you are engaged (with it) and whether you may invite. False when nothing is targeted, the
        /// target's kind has no menu, or a menu is already open.
        /// </summary>
        public bool OpenTargetCommandMenu()
        {
            var target = CurrentTarget;
            // A hidden stock menu layer (#29) opens nothing: Confirm is left for whatever replaces the menus.
            if (target == null || UiVisibility.IsHidden(StockUiElement.Menus)) return false;
            var kind = target.Type switch
            {
                EntityType.Player => target.ServerId == _localPlayer.ServerId ? StockUiTargetKind.Self : StockUiTargetKind.Player,
                EntityType.Monster => StockUiTargetKind.Monster,
                // Any player's pet, yours or another's (an avatar, a jug or charmed pet, a wyvern, a luopan): retail gives all
                // of them the pet list (local LandSandBoat, 2026-12-07: another player's Carbuncle, #906).
                EntityType.Pet => StockUiTargetKind.Pet,
                EntityType.Trust => StockUiTargetKind.Trust,
                _ => StockUiTargetKind.None,
            };
            if (kind == StockUiTargetKind.None) return false;
            var combat = Combat;
            bool engaged = combat?.IsEngaged == true;
            var party = _partyModule.State;
            bool canInvite = !party.IsInParty || party.IsLeaderOf(_localPlayer.ServerId);
            if (canInvite)
            {
                foreach (var member in party.Members)
                {
                    if (member.ServerId == target.ServerId) canInvite = false;
                }
            }
            var context = new StockUiTargetContext(kind, target.ServerId, target.Name, engaged,
                EngagedWithTarget: engaged && combat!.TargetServerId == target.ServerId, CanInvite: canInvite,
                HasTreasure: TreasureModule?.Pool.Count > 0, Mounted: _localPlayer.IsMounted, CanDig: _localPlayer.Mount.CanDig,
                OwnTrust: kind == StockUiTargetKind.Trust && SummonedByYou(target));
            return Menus.OpenCommandMenu(context);
        }

        /// <summary>
        /// Opens the command menu with nothing targeted (a left click over the world, #1375): Chat, Magic, Abilities, Trust,
        /// Items. False with a target, while engaged (the fight's own list belongs to its target) or when a menu is open or held.
        /// </summary>
        public bool OpenUntargetedCommandMenu()
        {
            if (CurrentTarget != null || Combat is { IsEngaged: true } || Menus.MenusHeld || UiVisibility.IsHidden(StockUiElement.Menus)) return false;
            return Menus.OpenCommandMenu(new StockUiTargetContext(StockUiTargetKind.None, 0, string.Empty,
                HasTreasure: TreasureModule?.Pool.Count > 0, Mounted: _localPlayer.IsMounted, CanDig: _localPlayer.Mount.CanDig));
        }

        /// <summary>
        /// Names of the player characters within <paramref name="radius"/> yalms, nearest first (yourself included):
        /// the chat-mode list's tell candidates.
        /// </summary>
        public IReadOnlyList<string> NearbyPlayerNames(float radius = 50f)
        {
            if (!_world.TryGetByServerId(_localPlayer.ServerId, out var local) || local == null) return Array.Empty<string>();
            var players = new List<(float Distance, string Name)>();
            foreach (var entity in _world.GetEntitiesInRadius(local.Position, radius))
            {
                if (entity.Type != EntityType.Player || !entity.IsSpawned || string.IsNullOrEmpty(entity.Name)) continue;
                players.Add((Vector3.DistanceSquared(local.Position, entity.Position), entity.Name));
            }
            players.Sort((a, b) =>
            {
                int byDistance = a.Distance.CompareTo(b.Distance);
                return byDistance != 0 ? byDistance : string.Compare(a.Name, b.Name, StringComparison.Ordinal);
            });
            var names = new List<string>(players.Count);
            foreach (var player in players) names.Add(player.Name);
            return names;
        }

        /// <summary>Runs a command menu entry on the target it was opened for (the controller's delegate).</summary>
        private async Task<PlayerActionResult> RunMenuTargetCommandAsync(StockUiMenuCommand command, StockUiTargetContext target)
        {
            // With nothing targeted only Dig and Dismount come here, and those are your own.
            uint id = target.TargetServerId != 0 ? target.TargetServerId : _localPlayer.ServerId;
            if (!_world.TryGetByServerId(id, out var entity) || entity == null)
            {
                return PlayerActionResult.Warn($"{target.TargetName} is no longer here.");
            }
            switch (command)
            {
                case StockUiMenuCommand.Attack:
                    // The engaged list opens when the server confirms the engagement (ConfirmEngagement).
                    return await AttackAsync(entity.ServerId, entity.TargetIndex).ConfigureAwait(false);
                case StockUiMenuCommand.SwitchTarget:
                    return BeginSwitchTarget();
                case StockUiMenuCommand.Disengage:
                    return await DisengageAsync().ConfigureAwait(false);
                case StockUiMenuCommand.CallForHelp:
                    var help = await CallForHelpAsync().ConfigureAwait(false);
                    // The engaged command menu stays up after an entry, as after Attack (maintainer round 1, C6).
                    if (Combat is { IsEngaged: true }) OpenTargetCommandMenu();
                    return help;
                case StockUiMenuCommand.Invite:
                    await _partyModule.SendInviteAsync(entity.ServerId, entity.TargetIndex).ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.PartyInvite);
                case StockUiMenuCommand.Check:
                    return await CheckAsync(entity.ServerId, entity.TargetIndex).ConfigureAwait(false);
                case StockUiMenuCommand.ReleaseTrust:
                {
                    // The command error is for a typed /refa; the menu names what it can't release (#1064).
                    var release = await ReleaseTrustAsync(entity.Name).ConfigureAwait(false);
                    return release.Kind == PlayerActionResultKind.CommandError
                        ? PlayerActionResult.Warn($"No Trust named '{entity.Name}' in your party.", ChatCommandResultKind.ReleaseTrust)
                        : release;
                }
                case StockUiMenuCommand.ChocoboDig:
                    return await ChocoboDigAsync().ConfigureAwait(false);
                case StockUiMenuCommand.Dismount:
                    return await DismountAsync().ConfigureAwait(false);
                default:
                    return PlayerActionResult.Warn($"{command} is not available yet.");
            }
        }

        /// <summary>
        /// Examines a target (<c>/check</c>, the command menu's Check): sends 0x0DD, after which the server prints
        /// the check message (a monster's difficulty; a player's equipment comes in 0x0C9 and opens the check window, #64).
        /// With no target given, the current target. A send prints nothing of its own and nothing targeted is retail's
        /// command error (#1015).
        /// </summary>
        public async Task<PlayerActionResult> CheckAsync(uint targetId = 0, ushort targetIndex = 0)
        {
            var (resolvedId, resolvedIdx, _) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0) return PlayerActionResult.CommandError(ChatCommandResultKind.Check);
            try
            {
                await _combatModule.RequestCheckAsync(resolvedId, resolvedIdx).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.Check);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Check failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Check failed: {ex.Message}", ChatCommandResultKind.Check);
            }
        }

        /// <summary>
        /// Stops attacking (<c>/attackoff</c>, <c>/attack off</c>, a bare <c>/attack</c> while engaged, the command menu's
        /// Disengage); retail prints nothing for it (#1015). C2S 0x01A attack-off names the local player, as retail's does
        /// (retail on local LSB with a packet log, 2026-12-14, #1306), engaged or not. The engaged command menu closes and
        /// the target stays, as retail does (the maintainer's check on local LSB, PR #1334).
        /// </summary>
        public async Task<PlayerActionResult> DisengageAsync()
        {
            try
            {
                await _combatModule.RequestAttackOffAsync(_localPlayer.ServerId, SelfIndex).ConfigureAwait(false);
                SetLockOn(false);
                // The engaged command menu (Switch Target ... Disengage) goes; the target stays (retail on local LSB, #1306).
                if (Menus.CommandMenuTarget is { Engaged: true }) Menus.CloseCommandMenu();
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatAttackOff);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Disengage failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Disengage failed: {ex.Message}", ChatCommandResultKind.CombatAttackOff);
            }
        }

        /// <summary>
        /// Casts a spell (C2S 0x01A CastMagic) on the target given, else the current target, else yourself. A send prints
        /// nothing: retail shows no client line for a cast, only the server's "starts casting" (#818, retail check
        /// 2026-12-06), so the result is an empty <see cref="PlayerActionResult.Ok"/> and the send goes to the log.
        /// </summary>
        public async Task<PlayerActionResult> CastMagicAsync(ushort spellId, uint targetId = 0, ushort targetIndex = 0, Vector3 targetOffset = default)
        {
            var (resolvedId, resolvedIdx, resolvedName) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0)
            {
                // Casting on yourself: LandSandBoat finds the target by its ActIndex, so the character's own index goes too.
                (resolvedId, resolvedIdx) = SelfTarget();
                resolvedName = "self";
            }
            if (RefusedLocally(ActionKind.Spell, spellId, resolvedId)) return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.CombatCast);

            try
            {
                await _combatModule.RequestCastMagicAsync(resolvedId, resolvedIdx, spellId, targetOffset).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Action, $"Sent C2S 0x01A cast of {Catalog?.SpellName(spellId) ?? $"spell #{spellId}"} on {resolvedName} (0x{resolvedId:X8}).");
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatCast);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"CastMagic failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"CastMagic failed: {ex.Message}", ChatCommandResultKind.CombatCast);
            }
        }

        /// <summary>
        /// Uses a weapon skill (C2S 0x01A Weaponskill) on the target given, else the current target; with neither it warns.
        /// A send prints nothing, as for <see cref="CastMagicAsync"/> (#818): the server's lines report it.
        /// </summary>
        public async Task<PlayerActionResult> WeaponskillAsync(ushort wsId, uint targetId = 0, ushort targetIndex = 0)
        {
            var (resolvedId, resolvedIdx, resolvedName) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0)
            {
                return PlayerActionResult.Warn("Cannot execute Weaponskill: No target selected.", ChatCommandResultKind.CombatWeaponskill);
            }
            if (RefusedLocally(ActionKind.WeaponSkill, wsId, resolvedId)) return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.CombatWeaponskill);

            try
            {
                await _combatModule.RequestWeaponskillAsync(resolvedId, resolvedIdx, wsId).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Action, $"Sent C2S 0x01A weapon skill {Catalog?.WeaponSkillName(wsId) ?? $"#{wsId}"} on {resolvedName} (0x{resolvedId:X8}).");
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatWeaponskill);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Weaponskill failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Weaponskill failed: {ex.Message}", ChatCommandResultKind.CombatWeaponskill);
            }
        }

        /// <summary>
        /// Uses a job ability or pet command (C2S 0x01A JobAbility) on the target given, else the current target, else
        /// yourself. A send prints nothing, as for <see cref="CastMagicAsync"/>: retail shows only the server's "uses"
        /// line (#818, retail check 2026-12-06).
        /// </summary>
        public async Task<PlayerActionResult> JobAbilityAsync(ushort abilityId, uint targetId = 0, ushort targetIndex = 0)
        {
            var (resolvedId, resolvedIdx, resolvedName) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0)
            {
                (resolvedId, resolvedIdx) = SelfTarget();
                resolvedName = "self";
            }
            if (RefusedLocally(ActionKind.JobAbility, abilityId, resolvedId)) return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.CombatJobAbility);

            try
            {
                await _combatModule.RequestJobAbilityAsync(resolvedId, resolvedIdx, abilityId).ConfigureAwait(false);
                GordianLog.Info(LogCategories.Action, $"Sent C2S 0x01A job ability {Catalog?.JobAbilityName(abilityId) ?? $"#{abilityId}"} on {resolvedName} (0x{resolvedId:X8}).");
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatJobAbility);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"JobAbility failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"JobAbility failed: {ex.Message}", ChatCommandResultKind.CombatJobAbility);
            }
        }

        /// <summary>The character's own server id and target index (the index is 0 until the character's entity is known).</summary>
        private (uint ServerId, ushort TargetIndex) SelfTarget() =>
            _world.TryGetByServerId(_localPlayer.ServerId, out var self) && self != null ? (self.ServerId, self.TargetIndex) : (_localPlayer.ServerId, (ushort)0);

        public async Task<PlayerActionResult> ShootAsync(uint targetId = 0, ushort targetIndex = 0)
        {
            var (resolvedId, resolvedIdx, _) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0)
            {
                return PlayerActionResult.CommandError(ChatCommandResultKind.CombatRanged); // retail: /ra with nothing targeted (local LSB, 2026-12-14, #1262)
            }

            try
            {
                await _combatModule.RequestShootAsync(resolvedId, resolvedIdx).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatRanged); // only the server's lines print (#1262)
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Shoot failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Shoot failed: {ex.Message}", ChatCommandResultKind.CombatRanged);
            }
        }

        /// <summary>
        /// Asks for the target of the one given, else of the current target (<c>/assist</c>, C2S 0x01A Assist; the server answers
        /// with S2C 0x058). Prints nothing (#1063). While engaged retail sends nothing (local LSB with a packet log, 2026-12-24, #1648).
        /// </summary>
        public async Task<PlayerActionResult> AssistAsync(uint targetId = 0, ushort targetIndex = 0)
        {
            var (resolvedId, resolvedIdx, _) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0)
            {
                return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.CombatAssist); // retail prints nothing (#1063)
            }
            if (Combat is { IsEngaged: true })
            {
                GordianLog.Info(LogCategories.Action, $"Not sending Assist on 0x{resolvedId:X8} while engaged (as retail).");
                return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.CombatAssist);
            }

            try
            {
                _assistRequestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                await _combatModule.RequestAssistAsync(resolvedId, resolvedIdx).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatAssist);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Assist failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Assist failed: {ex.Message}", ChatCommandResultKind.CombatAssist);
            }
        }

        /// <summary>
        /// Sends a C2S 0x01A action that targets the player itself (fish, sprint, chocobo dig, blockaid): the
        /// local player's id and index, with ActionBuf[0] = <paramref name="param"/>.
        /// </summary>
        private async Task<PlayerActionResult> SelfActionAsync(CliActionId action, uint param, string done, ChatCommandResultKind kind)
        {
            uint selfId = _localPlayer.ServerId;
            ushort selfIndex = _world.TryGetByServerId(selfId, out var self) && self != null ? self.TargetIndex : (ushort)0;
            try
            {
                await _combatModule.RequestActionAsync(action, selfId, selfIndex, param).ConfigureAwait(false);
                return PlayerActionResult.Ok(done, kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"{action} failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"{action} failed: {ex.Message}", kind);
            }
        }

        #region Death Menus (#103)

        /// <summary>The local player's target index, for the actions about itself (0 when its entity is not known).</summary>
        private ushort SelfIndex => _world.TryGetByServerId(_localPlayer.ServerId, out var self) && self != null ? self.TargetIndex : (ushort)0;

        /// <summary>
        /// Returns the dead character to its home point: C2S 0x01A HomepointMenu with ActionBuf[0] = 0 (the dead
        /// window's "Back to Home Point", and <c>/homepoint</c>). LandSandBoat ignores it unless the character is dead,
        /// then warps it to its home point (zone change).
        /// </summary>
        public async Task<PlayerActionResult> HomePointAsync()
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.HomePoint;
            if (!_localPlayer.IsDead) return PlayerActionResult.Warn("You can only return to your home point while unconscious.", Kind);
            try
            {
                await _combatModule.RequestDeathMenuAsync(CliActionId.HomepointMenu, (uint)HomepointMenuChoice.ReturnToHomePoint, SelfIndex).ConfigureAwait(false);
                return PlayerActionResult.Ok("Returning to your home point.", Kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Home point failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Home point failed: {ex.Message}", Kind);
            }
        }

        /// <summary>
        /// Answers the Raise (<see cref="DeathMenuType.Raise"/>) or Tractor offer of S2C 0x0F9: C2S 0x01A RaiseMenu or
        /// TractorMenu with ActionBuf[0] = 0 to accept, 1 to decline. The offer is cleared once answered. Sent only
        /// while dead (LandSandBoat rejects it otherwise); without a recorded offer it is still sent, since the server
        /// keeps its own (for testing a missed 0x0F9).
        /// </summary>
        public async Task<PlayerActionResult> AnswerDeathOfferAsync(DeathMenuType offer, bool accept)
        {
            var kind = offer == DeathMenuType.Tractor ? ChatCommandResultKind.TractorAnswer : ChatCommandResultKind.RaiseAnswer;
            string name = offer == DeathMenuType.Tractor ? "Tractor" : "Raise";
            if (offer == DeathMenuType.HomePoint) return PlayerActionResult.Warn("Nothing to answer.", kind);
            if (!_localPlayer.IsDead) return PlayerActionResult.Warn($"You can only answer a {name} while unconscious.", kind);
            var action = offer == DeathMenuType.Tractor ? CliActionId.TractorMenu : CliActionId.RaiseMenu;
            var answer = accept ? ReviveMenuAnswer.Accept : ReviveMenuAnswer.Decline;
            try
            {
                bool offered = _localPlayer.DeathMenu == offer;
                await _combatModule.RequestDeathMenuAsync(action, (uint)answer, SelfIndex).ConfigureAwait(false);
                if (offered) _localPlayer.ApplyDeathMenu(DeathMenuType.HomePoint);
                string done = accept ? $"{name} accepted." : $"{name} declined.";
                return offered ? PlayerActionResult.Ok(done, kind) : PlayerActionResult.Info($"{done} (no {name} was offered; the server decides)", kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"{name} answer failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"{name} answer failed: {ex.Message}", kind);
            }
        }

        #endregion

        /// <summary><c>/fish</c>: casts a line (0x01A Fish); the server starts the fishing mini-game (0x115).</summary>
        public Task<PlayerActionResult> FishAsync()
            => SelfActionAsync(CliActionId.Fish, 0, "Cast a line.", ChatCommandResultKind.Fish);

        /// <summary><c>/sprint</c> (0x01A Sprint). LandSandBoat accepts it but does nothing yet.</summary>
        public Task<PlayerActionResult> SprintAsync()
            => SelfActionAsync(CliActionId.Sprint, 0, "Sprint.", ChatCommandResultKind.Sprint);

        /// <summary>
        /// <c>/dig</c>: digs with the chocobo being ridden (0x01A ChocoboDig), spending a Gysahl Greens. The server
        /// answers with 0x02F, which <see cref="CombatPacketModule"/> acknowledges with C2S 0x063.
        /// </summary>
        public Task<PlayerActionResult> ChocoboDigAsync()
            => SelfActionAsync(CliActionId.ChocoboDig, 0, string.Empty, ChatCommandResultKind.ChocoboDig); // only the server's line prints (#1249)

        /// <summary>
        /// Calls forth mount <paramref name="mountId"/> (the client's mount id: 0 Chocobo, 1 Raptor ...; the mount list and
        /// <c>/mount</c>, #87): C2S 0x01A Mount with the id. LandSandBoat checks the mount's key item (3072 + id), the level
        /// (20), the zone and the shared 60 s recast, and answers a refusal with a battle message.
        /// </summary>
        public Task<PlayerActionResult> MountAsync(int mountId)
        {
            if (_localPlayer.IsMounted) return Task.FromResult(PlayerActionResult.Warn(MountedRefusalMessage, ChatCommandResultKind.Mount));
            return SelfActionAsync(CliActionId.Mount, (uint)mountId, string.Empty, ChatCommandResultKind.Mount); // retail prints nothing (#1249)
        }

        /// <summary>
        /// Retail's own line, in the error pink, for <c>/mount</c> while mounted; nothing is sent (local LSB with a packet log,
        /// 2026-12-14, #1249).
        /// </summary>
        public const string MountedRefusalMessage = "You cannot use that command while mounted.";

        /// <summary>
        /// <c>/mount &lt;name&gt;</c>: the owned mount of that name (S2C 0x0AE), matched without case. The name is the first word
        /// or a quoted text, and anything after it is ignored, so a two-word mount needs its quotes. Retail on local LSB with a
        /// packet log, 2026-12-20, typed (#1493): <c>"Raptor"</c>, <c>'Raptor'</c>, <c>"Raptor" foo</c>, <c>Raptor foo</c> and
        /// <c>"red raptor"</c> call the mount; <c>Red Raptor</c>, <c>" Raptor "</c>, <c>Raptor"</c>, <c>"Raptor</c> and
        /// <c>""</c> are its command error.
        /// </summary>
        public Task<PlayerActionResult> MountAsync(string name)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.Mount;
            // Mounted, retail refuses any name with its mounted line, one it doesn't own too (the maintainer's review of #1249),
            // and no name at all (#1493).
            if (_localPlayer.IsMounted) return Task.FromResult(PlayerActionResult.Warn(MountedRefusalMessage, Kind));
            name = name.Trim();
            if (ChatCommandRouter.TryReadQuoted(name, out string quoted, out _)) name = quoted;
            else if (name.IndexOf(' ') is > 0 and var space) name = name[..space];
            if (name.Length == 0) return Task.FromResult(PlayerActionResult.CommandError(Kind)); // retail: /mount alone (#1064)
            var names = MountName;
            foreach (int id in UnlockedMounts)
            {
                if (string.Equals(names?.Invoke(id), name, StringComparison.OrdinalIgnoreCase)) return MountAsync(id);
            }
            return Task.FromResult(PlayerActionResult.CommandError(Kind)); // retail: /mount Foo (local LSB, 2026-12-14, #1249)
        }

        /// <summary>The mounts S2C 0x0AE unlocked (client mount ids, lowest first); empty before it arrives.</summary>
        public IReadOnlyList<int> UnlockedMounts => ProgressionModule?.State.GetUnlockedMounts() ?? (IReadOnlyList<int>)Array.Empty<int>();

        /// <summary>The command menu's Dismount and <c>/dismount</c> (#87): C2S 0x01A Dismount.</summary>
        public Task<PlayerActionResult> DismountAsync()
        {
            if (!_localPlayer.IsMounted) return Task.FromResult(PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.Dismount)); // retail prints nothing (#1249)
            // Asked for: the mount leaves with coff, not cdam (#437).
            Gordian.Engine.Animation.MountTransitions.NoteDismountRequest(_localPlayer.ServerId);
            return SelfActionAsync(CliActionId.Dismount, 0, string.Empty, ChatCommandResultKind.Dismount); // retail prints nothing (#1249)
        }

        /// <summary>
        /// A mount's name by client mount id (the mount name table, ROM/351/84), set by the app; null in tests and without
        /// the game's tables.
        /// </summary>
        public Func<int, string?>? MountName { get; set; }

        /// <summary>
        /// A zone's name by zone id (the zone name table, ROM/165/84), for the Mog House exit's area list (#354); set by
        /// the app, null in tests and without the game's tables.
        /// </summary>
        public Func<int, string?>? ZoneName
        {
            get => _zoneName;
            set
            {
                _zoneName = value;
                if (value != null) ZoneNamesAttached?.Invoke();
            }
        }

        private Func<int, string?>? _zoneName;

        /// <summary>Raised when the app sets <see cref="ZoneName"/> (the zone name table is now readable).</summary>
        public event Action? ZoneNamesAttached;

        /// <summary>A mount's help line by client mount id (ROM/351/85), for the mount list's help bar; set by the app.</summary>
        public Func<int, string?>? MountHelp { get; set; }

        /// <summary><c>/blockaid [on|off]</c> (0x01A Blockaid): refuses or accepts aid from outside the party; bare toggles.</summary>
        public Task<PlayerActionResult> BlockaidAsync(BlockaidMode mode)
            => SelfActionAsync(CliActionId.Blockaid, (uint)mode, $"Blockaid: {mode}.", ChatCommandResultKind.Blockaid);

        /// <summary>
        /// <c>/callforhelp</c>: calls for help against the engaged monster (0x01A Help), after which outsiders can
        /// join the fight but it yields no experience. The server answers with a battle message either way.
        /// </summary>
        public async Task<PlayerActionResult> CallForHelpAsync()
        {
            uint targetId = 0;
            ushort targetIndex = 0;
            if (Combat is { IsEngaged: true } combat)
            {
                targetId = combat.TargetServerId;
                targetIndex = combat.TargetIndex;
            }
            else if (CurrentTarget != null)
            {
                targetId = CurrentTarget.ServerId;
                targetIndex = CurrentTarget.TargetIndex;
            }

            try
            {
                await _combatModule.RequestActionAsync(CliActionId.Help, targetId, targetIndex).ConfigureAwait(false);
                // The server's "X calls for help!" (or "You cannot call for help at this time.") is the only line (#1064).
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CallForHelp);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Call for help failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Call for help failed: {ex.Message}", ChatCommandResultKind.CallForHelp);
            }
        }

        /// <summary>
        /// <c>/monsterskill &lt;id&gt; [target]</c> (Monstrosity, 0x01A MonsterSkill): ActionBuf[0] is the skill id as
        /// the retail client sends it (the ability id less 1536).
        /// </summary>
        public async Task<PlayerActionResult> MonsterSkillAsync(ushort skillId, uint targetId = 0, ushort targetIndex = 0)
        {
            var (resolvedId, resolvedIdx, _) = ResolveTarget(targetId, targetIndex, string.Empty);
            if (resolvedId == 0)
            {
                resolvedId = _localPlayer.ServerId;
                resolvedIdx = _world.TryGetByServerId(resolvedId, out var self) && self != null ? self.TargetIndex : (ushort)0;
            }

            try
            {
                await _combatModule.RequestActionAsync(CliActionId.MonsterSkill, resolvedId, resolvedIdx, skillId).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.MonsterSkill); // the server's lines answer it (#1262)
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"MonsterSkill failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"MonsterSkill failed: {ex.Message}", ChatCommandResultKind.MonsterSkill);
            }
        }

        /// <summary>
        /// Whether you summoned a Trust, so its command menu offers Release (#1067): its summoner (S2C 0x067's owner index)
        /// is you, or, when no summoner was reported, it is in your party and you lead it (only the leader calls Trusts).
        /// Unlike the cursor's <c>IsOwnTrust</c>, a party member's Trust is not yours to release (LandSandBoat releases only
        /// the sender's own).
        /// </summary>
        private bool SummonedByYou(WorldEntity trust)
        {
            if (trust.OwnerTargetIndex != 0)
                return LocalEntity() is { } self && trust.OwnerTargetIndex == self.TargetIndex;
            return _partyModule.State.IsLeaderOf(_localPlayer.ServerId) && GetOwnTrusts().Exists(t => t.ServerId == trust.ServerId);
        }

        /// <summary>The Trusts in the player's party that are spawned here, in party order.</summary>
        private List<WorldEntity> GetOwnTrusts()
        {
            var trusts = new List<WorldEntity>();
            foreach (var member in _partyModule.State.Members)
            {
                if (_world.TryGetByServerId(member.ServerId, out var ent) && ent is { Type: EntityType.Trust })
                {
                    trusts.Add(ent);
                }
            }
            return trusts;
        }

        /// <summary>
        /// <c>/refa &lt;name|all&gt;</c> (<c>/returnfaith</c>): releases one of the player's Trusts, or all of them, with a
        /// C2S 0x01A Talk on each. ActionBuf[0] is 1 for a single Trust; for <c>all</c> it counts up from 0, one Talk per
        /// Trust. Without an argument the current target is released if it is one of the player's Trusts.
        /// Packet usage referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x001A)
        /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x01a_action.cpp),
        /// which releases any of the player's Trusts it is sent a Talk for and ignores ActionBuf.
        /// </summary>
        public async Task<PlayerActionResult> ReleaseTrustAsync(string args)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.ReleaseTrust;
            // Mounted, retail answers /refa, /refa all and /refa foo with its mounted line (the maintainer's review of #1262).
            if (_localPlayer.IsMounted) return PlayerActionResult.Warn(MountedRefusalMessage, kind);
            var trusts = GetOwnTrusts();
            if (trusts.Count == 0)
            {
                // Retail with no Trust: /refa all prints nothing, /refa and /refa foo are its command error (local LSB, 2026-12-11,
                // #1064; 2026-12-14, #1262).
                return (args ?? string.Empty).Trim().Equals("all", StringComparison.OrdinalIgnoreCase)
                    ? PlayerActionResult.Warn(string.Empty, kind)
                    : PlayerActionResult.CommandError(kind);
            }

            string arg = (args ?? string.Empty).Trim();
            try
            {
                if (arg.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    for (int i = 0; i < trusts.Count; i++)
                    {
                        await _combatModule.RequestActionAsync(CliActionId.Talk, trusts[i].ServerId, trusts[i].TargetIndex, (uint)i).ConfigureAwait(false);
                    }
                    return PlayerActionResult.Ok(string.Empty, kind); // the server's release lines answer it (#1262)
                }

                WorldEntity? trust = arg.Length == 0 || arg is "<t>" or "t"
                    ? trusts.Find(t => t.ServerId == CurrentTarget?.ServerId)
                    : trusts.Find(t => t.Name.Equals(arg, StringComparison.OrdinalIgnoreCase))
                      ?? trusts.Find(t => t.Name.StartsWith(arg, StringComparison.OrdinalIgnoreCase));
                if (trust == null) return PlayerActionResult.CommandError(kind); // retail: /refa foo (#1064)

                await _combatModule.RequestActionAsync(CliActionId.Talk, trust.ServerId, trust.TargetIndex, 1).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Release Trust failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Release Trust failed: {ex.Message}", kind);
            }
        }

        public async Task<PlayerActionResult> CancelBuffAsync(ushort buffId)
        {
            try
            {
                await _combatModule.RequestBuffCancelAsync(buffId).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.CombatBuffCancel); // the server's "effect wears off" answers it (#1262)
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"CancelBuff failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"CancelBuff failed: {ex.Message}", ChatCommandResultKind.CombatBuffCancel);
            }
        }

        public async Task<PlayerActionResult> EmoteAsync(EmoteId emote, uint targetId = 0, ushort targetIndex = 0, ushort param = 0, EmoteMode mode = EmoteMode.All)
        {
            var (resolvedId, resolvedIdx, _) = ResolveTarget(targetId, targetIndex, string.Empty);
            try
            {
                await _combatModule.RequestEmoteAsync(resolvedId, resolvedIdx, emote, mode: (byte)mode, param: param).ConfigureAwait(false);
                // No line of our own: the server's echo (S2C 0x05A) prints "X waves." and plays the motion, as in retail.
                return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.Emote);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Emote failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Emote failed: {ex.Message}", ChatCommandResultKind.Emote);
            }
        }

        public async Task<PlayerActionResult> JumpAsync()
        {
            try
            {
                // The server checks the index against the character's own (c2s/0x11d_jump.cpp).
                ushort selfIndex = _world.TryGetByServerId(_localPlayer.ServerId, out var self) && self != null ? self.TargetIndex : (ushort)0;
                await _combatModule.RequestJumpAsync(selfIndex).ConfigureAwait(false);
                return PlayerActionResult.Ok("Jumped.", ChatCommandResultKind.CombatJump);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Jump failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Jump failed: {ex.Message}", ChatCommandResultKind.CombatJump);
            }
        }

        #endregion

        #region Locomotion & Inspection Subsystem

        /// <summary>
        /// Formats an internal position (Y = height) in the server's order, as <c>!pos</c> and <c>/moveto</c> take it (#496):
        /// X, height, Y (north/south).
        /// </summary>
        private static string FormatDisplayPosition(Vector3 pos, string format) =>
            $"X={pos.X.ToString(format)}, Height={pos.Y.ToString(format)}, Y={pos.Z.ToString(format)}";

        /// <summary>
        /// Moves towards target coordinates (internal axes, Y = height; a NaN Y keeps the current height).
        /// Gated by <see cref="FeatureRestrictions"/>.
        /// </summary>
        public async Task<PlayerActionResult> MoveToAsync(Vector3 targetPos)
        {
            if (_profile.IsRestricted(FeatureRestrictions.Movement))
            {
                return PlayerActionResult.Fail(
                    "Synthetic movement (/moveto) is blocked by server feature restrictions (Movement).",
                    ChatCommandResultKind.SyntheticMoveTo);
            }

            byte dir = 0;
            float dist = 0f;

            // Update local entity coordinates in WorldState if present
            bool hasLocal = _world.TryGetByServerId(_localPlayer.ServerId, out var localEnt) && localEnt != null;
            if (float.IsNaN(targetPos.Y))
            {
                // No height given: land on the floor there nearest the current height, else keep the current height.
                float currentHeight = hasLocal ? localEnt!.Position.Y : 0f;
                var collision = _world.Collision;
                targetPos = targetPos with
                {
                    Y = collision != null && collision.TryGetNearestGround(targetPos.X, targetPos.Z, currentHeight, out var ground)
                        ? ground.Height
                        : currentHeight
                };
            }

            if (hasLocal && localEnt != null)
            {
                dist = Vector3.Distance(localEnt.Position, targetPos);
                localEnt.Position = targetPos;
                dir = localEnt.Direction;
                byte activeSpeed = localEnt.Speed > 0 ? localEnt.Speed : (_localPlayer.Speed > 0 ? (byte)Math.Min((ushort)255, _localPlayer.Speed) : (byte)50);
                localEnt.Speed = dist > 0.05f ? activeSpeed : (byte)0;
            }
            else if (_localPlayer.ServerId != 0)
            {
                byte initialSpeed = _localPlayer.Speed > 0 ? (byte)Math.Min((ushort)255, _localPlayer.Speed) : (byte)50;
                localEnt = new PlayerEntity(_localPlayer.ServerId, 0)
                {
                    Position = targetPos,
                    IsSpawned = true,
                    Speed = initialSpeed,
                    Hpp = _localPlayer.EntitySeedHpp,
                };
                _world.UpsertEntity(localEnt);
            }

            LocalPlayerMoved?.Invoke(targetPos, dir);

            ushort slideFrames = dist > 0.05f ? SessionNetworkManager.InitialRunCount : SessionNetworkManager.StationaryRunCount;

            try
            {
                byte[] posPacket = LifecycleOutboundPackets.BuildPos(sequenceId: 0, targetPos.X, targetPos.Y, targetPos.Z, dir, slideFrames, _localPlayer);

                await _sendChunkCallback(posPacket, false).ConfigureAwait(false);
                return PlayerActionResult.Ok(
                    $"Locomotion updated: {FormatDisplayPosition(targetPos, "F2")}",
                    ChatCommandResultKind.SyntheticMoveTo);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"MoveTo failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"MoveTo failed: {ex.Message}", ChatCommandResultKind.SyntheticMoveTo);
            }
        }

        /// <summary>
        /// Returns a formatted summary of current player position, heading, and zone.
        /// </summary>
        public string GetPositionSummary()
        {
            Vector3 pos = Vector3.Zero;
            byte dir = 0;
            float headingDeg = 0;

            if (_world.TryGetByServerId(_localPlayer.ServerId, out var localEnt) && localEnt != null)
            {
                pos = localEnt.Position;
                dir = localEnt.Direction;
                headingDeg = (dir / 256.0f) * 360.0f;
            }

            return $"[Position] {FormatDisplayPosition(pos, "F2")} | Dir={dir} ({headingDeg:F0}°) | ServerID=0x{_localPlayer.ServerId:X8}";
        }

        /// <summary>
        /// Returns a formatted summary of character vitals and jobs.
        /// </summary>
        public string GetVitalsSummary()
        {
            return $"[Vitals] HP: {_localPlayer.CurrentHp}/{_localPlayer.MaxHp} ({_localPlayer.Hpp}%) | MP: {_localPlayer.CurrentMp}/{_localPlayer.MaxMp} | TP: {_localPlayer.CurrentTp} | Job: {_localPlayer.MainJob} {_localPlayer.MainJobLevel} / {_localPlayer.SubJob} {_localPlayer.SubJobLevel}";
        }

        /// <summary>
        /// Returns a list of nearby entities formatted for console inspection.
        /// </summary>
        public string GetNearbySummary(float radius = 50.0f)
        {
            Vector3 center = Vector3.Zero;
            if (_world.TryGetByServerId(_localPlayer.ServerId, out var localEnt) && localEnt != null)
            {
                center = localEnt.Position;
            }

            var entities = _world.GetEntitiesInRadius(center, radius);
            if (entities.Count == 0)
            {
                return $"No entities found within {radius:F0} yalms.";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"--- Nearby Entities within {radius:F0} yalms ({entities.Count} found) ---");
            foreach (var ent in entities)
            {
                float dist = Vector3.Distance(center, ent.Position);
                string name = string.IsNullOrWhiteSpace(ent.Name) ? "<Unknown>" : ent.Name;
                sb.AppendLine($" - [{ent.Type}] {name} (ID: 0x{ent.ServerId:X8}, Idx: {ent.TargetIndex}) Dist: {dist:F1}y HP: {ent.Hpp}% Pos: ({ent.Position.X:F1}, {ent.Position.Y:F1}, {ent.Position.Z:F1})");
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Returns a formatted summary of the currently selected target.
        /// </summary>
        public string GetTargetInfoSummary()
        {
            if (CurrentTarget == null)
            {
                return "No entity currently targeted.";
            }

            var t = CurrentTarget;
            string name = string.IsNullOrWhiteSpace(t.Name) ? "<Unknown>" : t.Name;
            Vector3 myPos = Vector3.Zero;
            if (_world.TryGetByServerId(_localPlayer.ServerId, out var localEnt) && localEnt != null)
            {
                myPos = localEnt.Position;
            }

            float dist = Vector3.Distance(myPos, t.Position);
            return $"[Target] {name} | Type: {t.Type} | ID: 0x{t.ServerId:X8} | Index: {t.TargetIndex} | HP: {t.Hpp}% | Dist: {dist:F1}y | Pos: ({t.Position.X:F2}, {t.Position.Y:F2}, {t.Position.Z:F2})";
        }

        /// <summary>
        /// Checks whether the local active player holds Game Master (GM) administrative permissions.
        /// </summary>
        public bool IsLocalPlayerGm()
        {
            if (_localPlayer.IsGm) return true;
            if (_world.TryGetByServerId(_localPlayer.ServerId, out var ent) && ent is PlayerEntity pe && pe.GmLevel > 0)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Returns a formatted list of available client commands, dynamically filtered by <see cref="FeatureRestrictions"/>.
        /// </summary>
        public string GetStandardCommandsSummary(string? filter = null)
        {
            var restrictions = _profile.FeatureRestrictions;
            var sb = new StringBuilder();

            if (!string.IsNullOrWhiteSpace(filter))
            {
                string norm = filter.Trim().TrimStart('/').ToLowerInvariant();
                switch (norm)
                {
                    case "moveto" or "goto":
                        if (_profile.IsRestricted(FeatureRestrictions.Movement))
                            return "Command '/moveto' is blocked by server feature restrictions (Movement).";
                        return "Usage: /moveto <x> <height> <y> | /moveto <x> <y> - Move to coordinates in the server's order (as !pos); without a height (or with _) the current height is kept.";
                    case "playsound":
                        return "Usage: /playsound <id> | stop - Debug: play sound effect <id> on this client (looped files loop until stop).";
                    case "playmusic":
                        return "Usage: /playmusic <n> | stop - Debug: play music track <n> on this client instead of the zone music.";
                    case "reloaddats" or "reloaddat":
                        return "Usage: /reloaddats - Re-read the VFS packs (resources/dats, resources/assets, vfs.json) and every DAT: the zone, models, textures and UI reload. GordianXI command.";
                    case "pos" or "where" or "loc":
                        return "Usage: /pos - Print current player coordinates, heading, and server ID.";
                    case "target" or "ta":
                        return "Usage: /target <name|id> - Target entity by name or server ID.";
                    case "targetinfo" or "ti":
                        return "Usage: /targetinfo - Display detailed stats, HP%, and distance for current target.";
                    case "vitals" or "hp" or "stats":
                        return "Usage: /vitals - Display HP, MP, TP, and job progression.";
                    case "nearby" or "scan" or "entities":
                        return "Usage: /nearby [radius] - Scan nearby entities within given radius (default 50 yalms).";
                    case "attack" or "a":
                        return "Usage: /attack [on|off|target] - Engage targeted or specified entity in melee combat; off disengages, and without an argument it toggles.";
                    case "attackoff" or "disengage" or "aoff":
                        return "Usage: /attackoff - Disengage from combat.";
                    case "check" or "c":
                        return "Usage: /check [target] - Examine the targeted or specified entity.";
                    case "magic" or "ma" or "cast" or "ninjutsu" or "nin" or "song" or "so":
                        return "Usage: /magic <spell_id> [target] - Cast magic spell on target; /ninjutsu and /song cast only ninjutsu and songs.";
                    case "ws" or "weaponskill":
                        return "Usage: /ws <ws_id> [target] - Execute weapon skill on target.";
                    case "ja" or "jobability":
                        return "Usage: /ja <ability_id> [target] - Use job ability on target.";
                    case "range" or "ra" or "shoot" or "throw":
                        return "Usage: /range [target] - Perform ranged attack on target.";
                    case "assist" or "as":
                        return "Usage: /assist [target] - Assist targeted or named player.";
                    case "cancel":
                        return "Usage: /cancel <buff_id> - Cancel active player status effect.";
                    case "jump":
                        return "Usage: /jump - Perform jump action.";
                    case "fish":
                        return "Usage: /fish - Cast a fishing line (a rod and bait must be equipped).";
                    case "sprint":
                        return "Usage: /sprint - Sprint.";
                    case "dig":
                        return "Usage: /dig - Dig with your chocobo (uses one Gysahl Greens).";
                    case "mount":
                        return "Usage: /mount <name> - Call forth a mount you own (e.g. /mount Raptor, /mount \"Red Raptor\").";
                    case "dismount":
                        return "Usage: /dismount - Get off your mount.";
                    case "blockaid":
                        return "Usage: /blockaid [on|off] - Refuse or accept aid from outside your party; toggles without an argument.";
                    case "help" or "h" or "callforhelp" or "cfh":
                        return "Usage: /help - Call for help against the monster you are fighting (/callforhelp).";
                    case "autotarget":
                        return "Usage: /autotarget [on|off] - Turn Auto-target during battle on or off; without an argument, show the setting.";
                    case "clock":
                        return "Usage: /clock - Show the Vana'diel and Earth date and time and the moon phase.";
                    case "monsterskill" or "ms":
                        return "Usage: /monsterskill <skill_id> [target] - Use a Monstrosity monster skill.";
                    case "homepoint":
                        return "Usage: /homepoint - While unconscious, return to your home point (the dead window's Back to Home Point). GordianXI command.";
                    case "acceptraise":
                        return "Usage: /acceptraise [decline] - While unconscious, accept (or decline) the Raise you were offered. GordianXI command.";
                    case "accepttractor":
                        return "Usage: /accepttractor [decline] - While unconscious, accept (or decline) the Tractor you were offered. GordianXI command.";
                    case "refa" or "returnfaith":
                        return "Usage: /refa <name|all> - Release one or all of your Trusts (the current target without an argument).";
                    case "say" or "s":
                        return "Usage: /say <message> - Send message to local Say channel.";
                    case "party" or "p":
                        return "Usage: /party <message> - Send message to Party channel.";
                    case "shout" or "sh":
                        return "Usage: /shout <message> - Send message to zone Shout channel.";
                    case "yell":
                        return "Usage: /yell <message> - Send message to Yell channel.";
                    case "tell" or "t" or "w":
                        return "Usage: /tell <player> <message> - Send private tell.";
                    case "linkshell" or "l":
                        return "Usage: /linkshell <message> - Send message to active Linkshell.";
                    case "echo":
                        return "Usage: /echo <message> - Print local message to console.";
                    case "invite":
                        return "Usage: /invite [on|off] - Seek Party: show others you are looking for a party; without an argument, toggle it. /pcmd add <player> invites.";
                    case "join" or "accept":
                        return "Usage: /accept - Accept party invitation.";
                    case "decline" or "refuse":
                        return "Usage: /decline - Decline party invitation.";
                    case "leave" or "break":
                        return "Usage: /leave - Leave current party.";
                    case "disband" or "breakup":
                        return "Usage: /disband - Disband party (party leader only).";
                    case "kick":
                        return "Usage: /kick <player> - Remove player from party.";
                    case "uilayout" or "uil":
                        return UiLayoutUsage;
                    case "stockui":
                        return StockUiUsage;
                    case "perf":
                        return PerformanceOverlayUsage;
                    case "coords":
                        return PositionOverlayUsage;
                    case "campose":
                        return CameraPoseUsage;
                    case "heal":
                        return "Usage: /heal [on|off] - Rest to recover HP and MP faster; send it again to stand up.";
                    case "sit":
                        return "Usage: /sit [on|off] - Sit down or stand up.";
                    case "logout":
                        return "Usage: /logout [on|off] - Log out to the character select screen after 30 seconds; again (or off) cancels.";
                    case "shutdown":
                        return "Usage: /shutdown [on|off] - Shut down after 30 seconds, closing the session; again (or off) cancels.";
                    case "screenshot":
                        return "Usage: /screenshot [hide] [name] - Save the next frame as a PNG in the screenshots folder; hide leaves out the UI.";
                    case "sitchair":
                        return "Usage: /sitchair [chair 0-20] [on|off] - Sit in a chair (0 is the plain chair; 1-11 need the matching key item).";
                    case "random" or "rand":
                        return "Usage: /random - Roll a number from 0 to 999, shown to you and everyone near.";
                    case "nominate" or "propose":
                        return "Usage: /nominate [say|party|shout|linkshell|linkshell2] \"question\" \"option 1\" \"option 2\" ... - Start a vote (no text cancels yours).";
                    case "vote":
                        return "Usage: /vote <option 1-8> [proposer] - Vote in a proposal (the last one seen without a name).";
                    case "widescan" or "wide":
                        return "Usage: /widescan - List monsters and NPCs around you (Rangers and Beastmasters).";
                    case "track" or "untrack":
                        return "Usage: /track [index|name|off] - Track a Wide Scan target (your target without an argument); /untrack stops.";
                    case "anon":
                        return "Usage: /anon [on|off] - Hide from all searches except name searches; your name shows in blue. No option toggles it.";
                    case "mentor":
                        return "Usage: /mentor [on|off] - Turn the mentor icon by your name on or off (registered mentors only); no option toggles it.";
                    case "jobmasterdisp":
                        return "Usage: /jobmasterdisp [on|off] - Show or hide the job mastery mark next to your name; without an argument, toggle it.";
                    case "lockstyle":
                        return LockstyleUsage;
                    case "lockstyleset":
                        return LockstyleSetUsage;
                    case "equipset":
                        return EquipsetUsage;
                    case "item":
                        return ItemUsage;
                    case "equip" or "eq":
                        return EquipUsage;
                    case "commands" or "cmds":
                        return "Usage: /commands [command] - Show available client commands or detailed help.";
                    case "gmhelp" or "gmcommands":
                        return "Usage: /gmhelp - Show Game Master administrative commands (requires GM status).";
                    default:
                        break;
                }
            }

            sb.AppendLine($"--- Available Client Commands [Restrictions: {restrictions}] ---");
            sb.AppendLine("[Navigation & Telemetry]");
            sb.AppendLine("  /pos                      - Current coordinates, heading, and server ID (/where, /loc)");
            sb.AppendLine("  /target <name|id>         - Target entity by name or server ID (/ta)");
            sb.AppendLine("  /targetinfo               - Detailed stats and distance of target (/ti)");
            sb.AppendLine("  /vitals                   - HP, MP, TP, and job levels (/hp, /stats)");
            sb.AppendLine("  /nearby [radius]          - Scan nearby entities within radius (default 50y)");
            if (!_profile.IsRestricted(FeatureRestrictions.Movement))
            {
                sb.AppendLine("  /moveto <x> <height> <y>  - Move to target coordinates, server order (/goto)");
            }
            sb.AppendLine("  /collision [layer] [on|off] - Toggle ground, walls or entities collision (/col)");
            sb.AppendLine("  /anchor [on|off]          - Ignore knockback (off by default; the server can forbid it)");
            sb.AppendLine("  /precheck [on|off]        - Refuse at once a spell, ability or weapon skill the server is sure to decline (off by default)");
            sb.AppendLine("  /uilayout [window] [...]  - Stock UI scale, move, hide or reset windows; unlock to drag them (/uil)");
            sb.AppendLine("  /stockui [hide|show <el>] - Hide or show stock HUD elements until restart (target, party, chat, all...)");
            sb.AppendLine("  /perf [off|fps|full]      - Viewport performance overlay (Ctrl+F12 cycles)");
            sb.AppendLine("  /coords [on|off]          - Viewport position overlay: position, heading, distance to target (Ctrl+Shift+F10)");
            sb.AppendLine("  /campose look|fov|off|get - Hold the camera at an exact eye, aim and field of view (for retail comparisons)");
            sb.AppendLine("  /lockstyle [on|off]       - Lock your equipment's appearance, or show whether it is locked");
            sb.AppendLine("  /item \"<name>\" <target>   - Use an item on <me>, <t> or a name");
            sb.AppendLine("  /equip <slot> [\"<name>\"]  - Equip an item in a slot, or without a name remove the slot's item (/eq)");
            sb.AppendLine("  /equipset <n>             - Equip an equipment set; /lockstyleset <n> [echo] locks your look to one");
            sb.AppendLine("  /servmes                  - Show the server message (/smes)");
            sb.AppendLine("  /lot [slot], /pass [slot] - Lot or pass on a treasure pool item (all undecided items without a slot)");
            sb.AppendLine("  /synth <crystal slot> <slot> [slot ...] - Synthesize with inventory slots (repeat a slot to use several of a stack)");
            sb.AppendLine("  /guild buylist | selllist | buy <item id> [n] | sell <slot> [n] - Guild shop requests (while a guild shop is open)");
            sb.AppendLine("[Debug: audio, client only]");
            sb.AppendLine("  /playsound <id> | stop    - Play sound effect <id> (seNNNNNN.spw) centred; looped files loop until stop");
            sb.AppendLine("  /playmusic <n> | stop     - Play musicNNN.bgw instead of the zone music; stop returns to it");
            sb.AppendLine("  /reloaddats               - Re-read the VFS packs and every DAT (zone, models, textures, UI)");
            sb.AppendLine("[Combat & Abilities]");
            sb.AppendLine("  /attack [on|off|target]   - Engage target in melee combat; off disengages, none toggles (/a)");
            sb.AppendLine("  /attackoff                - Disengage from combat (/disengage, /aoff)");
            sb.AppendLine("  /check [target]           - Examine a target (the command menu's Check) (/c)");
            sb.AppendLine("  /magic <spell_id> [target]- Cast magic spell (/ma, /cast, /ninjutsu, /nin, /song, /so)");
            sb.AppendLine("  /ws <ws_id> [target]      - Execute weapon skill (/weaponskill)");
            sb.AppendLine("  /ja <ability_id> [target] - Use job ability (/jobability)");
            sb.AppendLine("  /range [target]           - Perform ranged attack (/ra, /shoot, /throw)");
            sb.AppendLine("  /assist [target]          - Assist target (/as)");
            sb.AppendLine("  /cancel <buff_id>         - Cancel active buff");
            sb.AppendLine("  /jump                     - Perform jump action");
            sb.AppendLine("  /help                     - Call for help against your monster (/h, /callforhelp, /cfh)");
            sb.AppendLine("  /autotarget [on|off]      - Auto-target during battle; without an argument, show it");
            sb.AppendLine("  /clock                    - Vana'diel and Earth date and time, and the moon phase");
            sb.AppendLine("  /blockaid [on|off]        - Refuse aid from outside your party");
            sb.AppendLine("  /refa <name|all>          - Release Trusts (/returnfaith)");
            sb.AppendLine("  /monsterskill <id> [target] - Monstrosity monster skill (/ms)");
            sb.AppendLine("  /fish, /dig, /sprint      - Fish, dig with your chocobo, sprint");
            sb.AppendLine("  /homepoint                - While unconscious: return to your home point");
            sb.AppendLine("  /acceptraise [decline]    - While unconscious: answer a Raise (/accepttractor for a Tractor)");
            sb.AppendLine("[Emotes]");
            sb.AppendLine("  /emote <text>             - Free-text emote: \"Name <text>\" (/em)");
            sb.AppendLine("  /cheer, /wave, /bow, ...  - Emotes; [target] [motion|text|both]");
            sb.AppendLine("  /dance1 ... /dance4       - Dances");
            sb.AppendLine("  /jobemote <job>           - Job emote (e.g. /jobemote brd)");
            sb.AppendLine("  /bell [note]              - Ring a bell: c3-b3, c4-c5 (default c4)");
            sb.AppendLine("  /heal [on|off]            - Rest to recover HP and MP; again to stand");
            sb.AppendLine("  /sit [on|off]             - Sit down or stand up");
            sb.AppendLine("  /sitchair [n] [on|off]    - Sit in a chair (0 plain, 1-11 unlocked chairs)");
            sb.AppendLine("  /screenshot [hide] [name] - Save the next frame as a PNG");
            sb.AppendLine("  /random                   - Roll the dice (0-999), shown to everyone near");
            sb.AppendLine("  /nominate [scope] \"question\" \"option\" ... - Start a vote (/propose); /vote <n> [proposer] to answer");
            sb.AppendLine("  /widescan, /track [target|off] - Wide Scan (Ranger, Beastmaster) and tracking");
            sb.AppendLine("  /conquest                 - Conquest points and Imperial Standing (/cq)");
            sb.AppendLine("  /jobmasterdisp [on|off]   - Show or hide the job mastery mark");
            sb.AppendLine("  /anon [on|off]            - Hide from all searches except name searches (blue name)");
            sb.AppendLine("  /mentor [on|off]          - Show or hide the mentor icon by your name (registered mentors)");
            sb.AppendLine("  /logout [on|off]          - Log out to the character select screen (30 seconds)");
            sb.AppendLine("  /shutdown [on|off]        - Shut down and close the session (30 seconds)");
            sb.AppendLine("[Communication]");
            sb.AppendLine("  /say <msg>                - Send chat to Say (/s)");
            sb.AppendLine("  /party <msg>              - Send chat to Party (/p)");
            sb.AppendLine("  /shout <msg>              - Send chat to Shout (/sh)");
            sb.AppendLine("  /yell <msg>               - Send chat to Yell");
            sb.AppendLine("  /tell <player> <msg>      - Send private tell (/t, /w)");
            sb.AppendLine("  /linkshell <msg>          - Send chat to Linkshell (/l, /l1, /l2)");
            sb.AppendLine("  /echo <msg>               - Print local echo message");
            sb.AppendLine("[Party Management]");
            sb.AppendLine("  /pcmd add <player>        - Invite player to party (/partycmd)");
            sb.AppendLine("  /pcmd leader <player>     - Pass party leadership");
            sb.AppendLine("  /pcmd looter <player>     - Make a member the quartermaster, who collects all treasure");
            sb.AppendLine("  /invite [on|off]          - Seek Party (toggles without an argument) (/inv)");
            sb.AppendLine("  /accept                   - Accept party invite (/join)");
            sb.AppendLine("  /decline                  - Decline party invite (/refuse)");
            sb.AppendLine("  /leave                    - Leave party (/break)");
            sb.AppendLine("  /disband                  - Disband party (/breakup)");
            sb.AppendLine("  /kick <player>            - Kick member from party");
            sb.AppendLine("[Discovery]");
            sb.AppendLine("  /commands [command]       - Show available commands (/cmds, /?)");
            sb.AppendLine("  /gmhelp                   - Show Game Master commands (GM only)");

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// The Party menu's Disband: the leader breaks the party up (C2S 0x070, every member returns to Solo play) and a member
        /// leaves it (C2S 0x06F).
        /// </summary>
        public Task DisbandOrLeavePartyAsync(bool leader) => leader ? _partyModule.DisbandPartyAsync() : _partyModule.LeavePartyAsync();

        #region Style Lock & Key Items

        private const string LockstyleUsage = "Usage: /lockstyle [on|off] - Lock your equipment's appearance; without an argument, show whether it is locked.";

        /// <summary>
        /// <c>/lockstyle</c>: C2S 0x053 mode Query without an argument, Enable for <c>on</c>, Disable for <c>off</c>,
        /// the modes retail sends for each form (XiPackets world/client/0x0053). The server replies with the
        /// on/off message or the new appearance.
        /// </summary>
        public async Task<PlayerActionResult> LockstyleAsync(string args)
        {
            // Retail takes any other word as no argument: /lockstyle foo printed the style lock's state (#1064).
            LockstyleMode? mode = args.Trim().ToLowerInvariant() switch
            {
                "on" => LockstyleMode.Enable,
                "off" => LockstyleMode.Disable,
                _ => LockstyleMode.Query,
            };

            var module = InventoryModule;
            if (module == null) return PlayerActionResult.Fail("Style lock is unavailable: no inventory module.", ChatCommandResultKind.Lockstyle);

            if (mode != LockstyleMode.Query && RefuseWhileStyleLockWaits(ChatCommandResultKind.Lockstyle) is { } refused) return refused;
            await module.SetLockstyleAsync(mode.Value).ConfigureAwait(false);
            NoteStyleLockSent(mode.Value);
            return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.Lockstyle); // the server's line answers it (#1063)
        }

        #region Items and equipment (/item, /equip, the Items window's targets; #351, #352)

        private const string ItemUsage = "Usage: /item \"<item name>\" <me>|<t>|name - Use an item from your inventory, temporary items or wardrobes.";
        private const string EquipUsage = "Usage: /equip <main|sub|range|ammo|head|neck|ear1|ear2|body|hands|ring1|ring2|back|waist|legs|feet> [\"<item name>\"] - Equip an item, or without a name remove the slot's item.";

        /// <summary>
        /// <c>/item "&lt;name&gt;" &lt;target&gt;</c>: uses the first item of that name in the containers items are used from
        /// (inventory, temporary items, wardrobes) on the target (C2S 0x037, the count sent as 0 as LandSandBoat requires) and
        /// prints nothing: the server's lines answer it, "Gauge uses a flask of echo drops." or, for an item that cannot be used
        /// or a target it cannot reach, "Unable to use item." / "You cannot attack that target." (#1089). Retail on local LSB,
        /// 2026-12-13: a Pebble or a Maple log <c>&lt;me&gt;</c> and Echo Drops on another player all went out as 0x037. The
        /// client refuses with its command error only what it cannot send: no item of that name, a worn item that cannot be
        /// used (the Bronze cap on your head; off, it went out), no target given (even with one selected), a name no one near
        /// has, or a placeholder that stands for nobody (<c>&lt;t&gt;</c> with nothing targeted, <c>&lt;bt&gt;</c> with nothing claimed
        /// even with something targeted, #1548). <c>&lt;st&gt;</c> and its kin open the sub-target cursor.
        /// </summary>
        public async Task<PlayerActionResult> UseItemCommandAsync(string args)
        {
            var (name, targetText) = StockUiItems.SplitName(args);
            if (name.Length == 0) return PlayerActionResult.CommandError(ChatCommandResultKind.ItemUse); // retail: /item alone (#1064)
            var inventory = Menus.Inventory;
            if (inventory == null || InventoryModule == null) return PlayerActionResult.Fail("/item is unavailable: no inventory.", ChatCommandResultKind.ItemUse);
            var item = StockUiItems.FindItem(inventory, Menus.ItemLookup, name, StockUiItems.UsableContainers);
            if (item == null) return PlayerActionResult.CommandError(ChatCommandResultKind.ItemUse); // retail: /item "Fooxyz" (#1064)
            var record = StockUiShop.Lookup(Menus.ItemLookup, item.ItemId);
            bool worn = StockUiItems.EquippedSlots(inventory).Contains((item.Container, item.Slot));
            if (worn && !StockUiItems.IsUsable(record, worn)) return PlayerActionResult.CommandError(ChatCommandResultKind.ItemUse);
            if (ChatCommandRouter.IsTargetToken(targetText) && !IsSelfWord(targetText))
            {
                return await RunOnPlaceholderAsync(targetText, record?.Name ?? name, ItemTargetFlags.ToActionTargets(record?.ValidTargets ?? 0), ActionKind.Item,
                    item.ItemId, ChatCommandResultKind.ItemUse, entity => SendItemAsync(item.Container, item.Slot, entity.ServerId, entity.TargetIndex), item.Container, item.Slot).ConfigureAwait(false);
            }
            if (ResolveItemTarget(targetText) is not { } t) return PlayerActionResult.CommandError(ChatCommandResultKind.ItemUse);
            return await SendItemAsync(item.Container, item.Slot, t.ServerId, t.TargetIndex).ConfigureAwait(false);
        }

        /// <summary>
        /// Retail's lines after <c>/equip</c> changes a slot, from the menu message table (ROM/165/72), in the Basic system messages row (#1358): row 67
        /// "Equipment changed." when it puts an item on (#1089) and row 68 "Equipment removed." when it takes one off (#1063;
        /// retail on local LSB, 2026-12-11 and 2026-12-13).
        /// </summary>
        private const int EquipmentChangedMessage = 67, EquipmentRemovedMessage = 68;

        /// <summary>
        /// Retail's refusal of <c>/equip</c>, in the error pink, for an item that does not fit the slot or one the job cannot
        /// wear: the client message table (ROM/165/70) #142. Nothing is sent (retail on local LSB, 2026-12-13, #1089: a Maple
        /// log on the head, a Bronze cap on the body, a Bronze sword on a Monk).
        /// </summary>
        public const string EquipRefusedMessage = "You were unable to change your equipped items.";

        /// <summary>
        /// <c>/equip &lt;slot&gt; ["&lt;name&gt;"]</c>: equips the first item of that name that fits the slot and is not worn
        /// (inventory, then the wardrobes), or without a name removes the slot's item (C2S 0x050, index 0). A name with no item
        /// that is not worn (not held, "Fooxyz", or only the piece already on: the Bronze cap on the head, asked for the head or
        /// the body) sends and prints nothing, as retail's (#1089).
        /// </summary>
        public async Task<PlayerActionResult> EquipCommandAsync(string args)
        {
            string trimmed = args.Trim();
            int space = trimmed.IndexOf(' ');
            string slotWord = space < 0 ? trimmed : trimmed[..space];
            string name = space < 0 ? string.Empty : StockUiItems.SplitName(trimmed[(space + 1)..], nameIsRest: true).Name;
            if (!StockUiItems.TryParseSlot(slotWord, out var slot)) return PlayerActionResult.CommandError(ChatCommandResultKind.Equip); // retail: /equip, /equip foo (#1064)
            var inventory = Menus.Inventory;
            var module = InventoryModule;
            if (inventory == null || module == null) return PlayerActionResult.Fail("/equip is unavailable: no inventory.", ChatCommandResultKind.Equip);
            if (Menus.HasWindowOpen) return PlayerActionResult.Warn(CloseWindowFirstMessage, ChatCommandResultKind.Equip);
            try
            {
                if (name.Length == 0)
                {
                    if (StockUiItems.EquippedItem(inventory, slot) == null) return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.Equip); // retail prints nothing (#1063)
                    await module.EquipItemAsync(0, slot, ContainerId.Inventory).ConfigureAwait(false);
                    return PlayerActionResult.SystemLine(Menus.MenuText(EquipmentRemovedMessage, "Equipment removed."), ChatCommandResultKind.Equip);
                }
                // Retail looks only at the items not worn: a name with none of them (not held, or only the piece already
                // worn) prints nothing, one that is held but fits no such slot is refused (#1089).
                var worn = StockUiItems.EquippedSlots(inventory);
                var item = StockUiItems.FindItem(inventory, Menus.ItemLookup, name, StockUiItems.EquippableContainers, (it, record) =>
                    StockUiItems.FitsSlot(record, slot) && !worn.Contains((it.Container, it.Slot)));
                if (item == null)
                {
                    bool held = StockUiItems.FindItem(inventory, Menus.ItemLookup, name, StockUiItems.EquippableContainers,
                        (it, _) => !worn.Contains((it.Container, it.Slot))) != null;
                    return held ? PlayerActionResult.Warn(EquipRefusedMessage, ChatCommandResultKind.Equip) : PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.Equip);
                }
                var found = StockUiShop.Lookup(Menus.ItemLookup, item.ItemId);
                if (StockUiItems.CannotEquipReason(found, new StockUiEquipCharacter((byte)_localPlayer.MainJob, _localPlayer.MainJobLevel)) != null)
                {
                    return PlayerActionResult.Warn(EquipRefusedMessage, ChatCommandResultKind.Equip);
                }
                await module.EquipItemAsync(item.Slot, slot, item.Container).ConfigureAwait(false);
                return PlayerActionResult.SystemLine(Menus.MenuText(EquipmentChangedMessage, "Equipment changed."), ChatCommandResultKind.Equip);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/equip failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/equip failed: {ex.Message}", ChatCommandResultKind.Equip);
            }
        }

        /// <summary>
        /// Whom <c>/item</c> uses an item on when its target is no placeholder but <c>&lt;me&gt;</c>: yourself or a name; null for
        /// none given or no one of that name near. Whether the item can reach the target is the server's to answer, as retail
        /// leaves it (#1089).
        /// </summary>
        private StockUiItemTarget? ResolveItemTarget(string targetText)
        {
            string text = targetText.Trim();
            if (text.Length == 0) return null;
            if (IsSelfWord(text)) return SelfItemTarget();
            return _world.TryGetByName(text, out var entity) && entity != null ? new StockUiItemTarget(entity.ServerId, entity.TargetIndex, entity.Name) : null;
        }

        /// <summary>Whether an <c>/item</c> target is yourself: <c>me</c> or <c>self</c>, with or without brackets.</summary>
        private static bool IsSelfWord(string target) =>
            target.Trim('<', '>', ' ').ToLowerInvariant() is "me" or "self";

        /// <summary>
        /// The Items window's target for an item (the controller's <see cref="StockUiMenuController.ItemUseTarget"/>): the
        /// command menu's target when the window came from it; else yourself for a self-only item, your target when the item
        /// can be used on it, or yourself when it can. PROVISIONAL: retail opens the sub-target cursor for items used on
        /// others; that cursor is not built yet (#353), so the current target stands in.
        /// </summary>
        private (StockUiItemTarget? Target, string? Error) ResolveItemUseTarget(ushort validTargets, StockUiTargetContext? context)
        {
            if (validTargets == 0) return (null, "That item cannot be used.");
            if (context is { TargetServerId: not 0 } c)
            {
                if (c.TargetServerId == _localPlayer.ServerId)
                {
                    return (validTargets & StockUiItems.TargetSelf) != 0 ? (SelfItemTarget(), null) : (null, "You cannot use that item on yourself.");
                }
                if (!_world.TryGetByServerId(c.TargetServerId, out var chosen) || chosen == null) return (null, $"{c.TargetName} is no longer here.");
                return ItemTargetAllowed(validTargets, chosen)
                    ? (new StockUiItemTarget(chosen.ServerId, chosen.TargetIndex, chosen.Name), null)
                    : (null, $"You cannot use that item on {chosen.Name}.");
            }
            bool self = (validTargets & StockUiItems.TargetSelf) != 0;
            if (validTargets != StockUiItems.TargetSelf && CurrentTarget is { } target && ItemTargetAllowed(validTargets, target))
            {
                return (new StockUiItemTarget(target.ServerId, target.TargetIndex, target.Name), null);
            }
            return self ? (SelfItemTarget(), null) : (null, "Target someone to use that item on first.");
        }

        private StockUiItemTarget SelfItemTarget() =>
            _world.TryGetByServerId(_localPlayer.ServerId, out var self) && self != null
                ? new StockUiItemTarget(self.ServerId, self.TargetIndex, self.Name)
                : new StockUiItemTarget(_localPlayer.ServerId, SelfIndex, "yourself");

        /// <summary>Whether an item's valid targets (LandSandBoat <c>TARGETTYPE</c>) include an entity of this kind.</summary>
        private bool ItemTargetAllowed(ushort validTargets, WorldEntity entity) => entity.Type switch
        {
            EntityType.Player when entity.ServerId == _localPlayer.ServerId => (validTargets & StockUiItems.TargetSelf) != 0,
            EntityType.Player or EntityType.Trust => (validTargets & (StockUiItems.TargetParty | StockUiItems.TargetAlliance | StockUiItems.TargetPlayer | StockUiItems.TargetPlayerDead)) != 0,
            EntityType.Monster => (validTargets & StockUiItems.TargetEnemy) != 0,
            EntityType.Pet => (validTargets & (StockUiItems.TargetPet | StockUiItems.TargetParty | StockUiItems.TargetPlayer)) != 0,
            EntityType.Npc => (validTargets & StockUiItems.TargetNpc) != 0,
            _ => false,
        };

        #endregion

        #region Everyday commands (/heal, /sit, /random, votes, wide scan)

        private async Task<PlayerActionResult> SendCommandAsync(ChatCommandResultKind kind, string name, string okMessage, Func<PlayerCommandPacketModule, Task> send)
        {
            var module = CommandModule;
            if (module == null) return PlayerActionResult.Fail($"/{name} is unavailable: no command module.", kind);
            try
            {
                await send(module).ConfigureAwait(false);
                return PlayerActionResult.Ok(okMessage, kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/{name} failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/{name} failed: {ex.Message}", kind);
            }
        }

        /// <summary>
        /// <c>/heal</c> (C2S 0x0E8): rests, or stops resting. The server puts the character in the Healing state (status 33,
        /// the Healing status effect) and refuses while engaged, dead, crafting or in an event.
        /// </summary>
        public Task<PlayerActionResult> HealAsync(RestMode mode = RestMode.Toggle)
            => SendCommandAsync(ChatCommandResultKind.Heal, "heal", string.Empty, m => m.SendHealAsync(mode));

        /// <summary>
        /// <c>/logout</c> and <c>/shutdown</c> (C2S 0x0E7): no argument toggles the request, <c>on</c> starts it, <c>off</c>
        /// cancels it. The server counts down 30 seconds (LandSandBoat's LEAVEGAME effect, with the character resting) and
        /// then sends S2C 0x00B; standing up cancels. Modes from XiPackets (https://github.com/atom0s/XiPackets,
        /// <c>world/client/0x00E7</c>).
        /// </summary>
        public async Task<PlayerActionResult> RequestLogoutAsync(bool shutdown, RestMode mode = RestMode.Toggle)
        {
            var kindResult = shutdown ? ChatCommandResultKind.Shutdown : ChatCommandResultKind.Logout;
            var kind = shutdown ? ReqLogoutKind.Shutdown : ReqLogoutKind.Logout;
            var reqMode = mode switch
            {
                RestMode.On => shutdown ? ReqLogoutMode.ShutdownOn : ReqLogoutMode.LogoutOn,
                RestMode.Off => ReqLogoutMode.Off,
                _ => ReqLogoutMode.Toggle
            };
            string name = shutdown ? "shutdown" : "logout";
            try
            {
                await _lifecycleModule.RequestLogoutAsync(reqMode, kind).ConfigureAwait(false);
                return PlayerActionResult.Ok(string.Empty, kindResult); // only the server's countdown prints (#1063)
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/{name} failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/{name} failed: {ex.Message}", kindResult);
            }
        }

        /// <summary><c>/sit</c> (C2S 0x0EA): sits down or stands up; it also stops resting.</summary>
        public Task<PlayerActionResult> SitAsync(RestMode mode = RestMode.Toggle)
            => SendCommandAsync(ChatCommandResultKind.Sit, "sit", string.Empty, m => m.SendSitAsync(mode));

        /// <summary><c>/sitchair [n]</c> (C2S 0x113): sits in chair <paramref name="chairId"/> (0 is the plain chair).</summary>
        public Task<PlayerActionResult> SitChairAsync(uint chairId, RestMode mode = RestMode.Toggle)
            => SendCommandAsync(ChatCommandResultKind.SitChair, "sitchair", string.Empty, m => m.SendSitChairAsync(chairId, mode));

        /// <summary><c>/random</c> (C2S 0x0A2): the server rolls 0 to 999 and tells everyone near (S2C 0x009 message 88).</summary>
        public Task<PlayerActionResult> RandomAsync(string args = "")
        {
            uint.TryParse(args.Trim(), out uint typed);
            return SendCommandAsync(ChatCommandResultKind.Random, "random", string.Empty, m => m.SendRandomAsync(typed));
        }

        /// <summary><c>/nominate</c> (C2S 0x0A0): proposes <paramref name="text"/> (a question and its options); empty text cancels your live proposal.</summary>
        public Task<PlayerActionResult> ProposeAsync(ProposalKind kind, string text)
            => SendCommandAsync(ChatCommandResultKind.Propose, "nominate",
                string.IsNullOrWhiteSpace(text) ? "Proposal cancel requested." : "Proposal sent.", m => m.SendProposalAsync(kind, text.Trim()));

        /// <summary><c>/vote</c> (C2S 0x0A1): votes for <paramref name="option"/> in <paramref name="proposer"/>'s proposal (the last one seen when empty).</summary>
        public async Task<PlayerActionResult> VoteAsync(byte option, string proposer)
        {
            string name = string.IsNullOrWhiteSpace(proposer) ? CommandModule?.State.Votes.LastProposer ?? string.Empty : proposer.Trim();
            if (name.Length == 0)
            {
                return PlayerActionResult.Warn("There is no proposal to vote on. Usage: /vote <option 1-8> [proposer]", ChatCommandResultKind.Vote);
            }
            return await SendCommandAsync(ChatCommandResultKind.Vote, "vote", $"Voted {option} in {name}'s proposal.", m => m.SendVoteAsync(option, name)).ConfigureAwait(false);
        }

        /// <summary>
        /// <c>/widescan</c> (C2S 0x0F4): asks for the wide scan list. LandSandBoat answers only Rangers and Beastmasters
        /// (or every job when its <c>ALL_JOBS_WIDESCAN</c> setting is on); the list then prints to the message log.
        /// </summary>
        public Task<PlayerActionResult> WideScanAsync()
            => SendCommandAsync(ChatCommandResultKind.WideScan, "widescan", "Wide Scan requested.", m => m.SendWideScanAsync());

        /// <summary>
        /// <c>/track [index|name|off]</c>: tracks a monster or NPC (C2S 0x0F5), the current target without an argument, or
        /// stops (0x0F6) with <c>off</c>. The server must have it within the wide scan range.
        /// </summary>
        public async Task<PlayerActionResult> TrackAsync(string args)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.TrackTarget;
            string arg = args.Trim();
            if (arg.Equals("off", StringComparison.OrdinalIgnoreCase) || arg.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                return await SendCommandAsync(Kind, "track", "Tracking stopped.", m => m.SendTrackingEndAsync()).ConfigureAwait(false);
            }

            WorldEntity? target = null;
            if (arg.Length == 0) target = CurrentTarget;
            else if (ushort.TryParse(arg, out ushort index)) _world.TryGetByTargetIndex(index, out target);
            else _world.TryGetByName(arg, out target);

            if (target == null || target.TargetIndex == 0)
            {
                return PlayerActionResult.Warn(string.Empty, Kind); // retail prints nothing for /track foo (#1064)
            }
            ushort actIndex = target.TargetIndex;
            return await SendCommandAsync(Kind, "track", $"Tracking {(target.Name.Length > 0 ? target.Name : "#" + actIndex)} requested.", m => m.SendTrackingStartAsync(actIndex)).ConfigureAwait(false);
        }

        /// <summary>
        /// Retail's lines after <c>/jobmasterdisp</c>, "Job mastery display (★) is enabled." / "... is disabled." (#1063; retail
        /// on local LSB, 2026-12-11): rows 323 and 324 of the menu message table (ROM/165/72).
        /// </summary>
        private const int JobMasterDisplayOnMessage = 323, JobMasterDisplayOffMessage = 324;

        /// <summary>The job mastery display as last sent this session; null until <c>/jobmasterdisp</c> sends it.</summary>
        private bool? _jobMasterDisplay;

        /// <summary>
        /// <c>/jobmasterdisp [on|off]</c> (C2S 0x11B): shows or hides the job mastery mark (#1063). Retail on local LSB,
        /// 2026-12-11, with a packet log: without an argument the command asks for the opposite of S2C 0x037's JobMasterFlag,
        /// and a setting the client already has is neither sent nor printed. The flag is the setting and a mastered current
        /// job together (LandSandBoat), so on a job that is not mastered the toggle keeps asking for "on" and, once on, does
        /// nothing, as retail's does. PROVISIONAL: that the toggle's direction comes from 0x037's flag is inferred from the
        /// retail client on LSB; a retail packet capture is still to confirm it (#1063). The setting known here is the one last sent, else on when the flag is set; LandSandBoat
        /// saves it and, when it changed, sends S2C 0x037 and 0x067 back. Retail prints its own line for the new setting.
        /// </summary>
        public async Task<PlayerActionResult> JobMasterDisplayAsync(RestMode mode)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.JobMasterDisplay;
            var module = LoginDataModule;
            if (module == null) return PlayerActionResult.Fail("/jobmasterdisp is unavailable: no login data module.", Kind);
            bool flag = (_localPlayer.NamePlate & NamePlateFlags.JobMaster) != 0;
            bool? setting = _jobMasterDisplay ?? (flag ? true : null);
            bool on = mode switch { RestMode.On => true, RestMode.Off => false, _ => !flag };
            if (on == setting) return PlayerActionResult.Ok(string.Empty, Kind);
            try
            {
                await module.SendMasteryDisplayAsync(on).ConfigureAwait(false);
                _jobMasterDisplay = on;
                return on
                    ? PlayerActionResult.SystemLine(Menus.MenuText(JobMasterDisplayOnMessage, "Job mastery display (★) is enabled."), Kind)
                    : PlayerActionResult.SystemLine(Menus.MenuText(JobMasterDisplayOffMessage, "Job mastery display (★) is disabled."), Kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/jobmasterdisp failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/jobmasterdisp failed: {ex.Message}", Kind);
            }
        }

        /// <summary>
        /// <c>/autotarget [on|off]</c> (#1062): turns the Config's "Auto-target during battle" on or off, which sends the same
        /// C2S 0x0DC <c>AutoTargetOffFlg</c> as the Config row, and prints retail's "Auto-target: ON." / "Auto-target: OFF.".
        /// Without an argument it only prints the setting (retail on local LSB, 2026-12-11: <c>/autotarget</c> twice after
        /// <c>/autotarget off</c> printed "Auto-target: OFF." both times).
        /// </summary>
        public PlayerActionResult AutoTargetCommand(RestMode mode)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.AutoTarget;
            if (mode != RestMode.Toggle) _uiSettings.SetValue(StockUiSettingKey.AutoTarget, mode == RestMode.On ? 1 : 0);
            return PlayerActionResult.Info(_uiSettings.IsOn(StockUiSettingKey.AutoTarget) ? "Auto-target: ON." : "Auto-target: OFF.", Kind);
        }

        /// <summary>
        /// <c>/invite [on|off]</c> (#1064): retail's Seek Party flag, the Party menu's Seek Party (C2S 0x0DC <c>InviteFlg</c>);
        /// no mode toggles it. Retail prints nothing (local LSB with a packet log, 2026-12-11).
        /// </summary>
        public Task<PlayerActionResult> SeekPartyAsync(RestMode mode)
            => SetConfigFlagCommandAsync("/invite", ChatCommandResultKind.SeekParty, PlayerConfigFlags.Invite, mode, _ => string.Empty);

        /// <summary>
        /// <c>/mentor [on|off]</c> (#557): sets the mentor flag with C2S 0x0DC and lets the server decide, as retail does: the
        /// retail client sent it for a mentor whose 0x0B4 <c>MentorUnlocked</c> was clear (LandSandBoat keeps the unlock in
        /// <c>chars.mentor</c> and never sets that bit), and LandSandBoat took it, answering with S2C 0x0B4, 0x037 (the player's own
        /// plate) and a General entity update (everyone else's), so the "M" follows the server. Retail prints nothing (#1063).
        /// </summary>
        public Task<PlayerActionResult> MentorAsync(RestMode mode)
            => SetConfigFlagCommandAsync("/mentor", ChatCommandResultKind.Mentor, PlayerConfigFlags.Mentor, mode, _ => string.Empty);

        /// <summary>
        /// <c>/anon [on|off]</c> (#802): sets the anonymity flag with C2S 0x0DC, the same flag as Config > Misc.'s "Character
        /// Information: Hide". The server prints the result: LandSandBoat answers a change with S2C 0x053 (system messages
        /// <c>CharacterInfoHidden</c> / <c>CharacterInfoShown</c>) and prints nothing when the flag already has that value.
        /// </summary>
        public Task<PlayerActionResult> AnonymityAsync(RestMode mode) =>
            SetConfigFlagCommandAsync("/anon", ChatCommandResultKind.Anonymity, PlayerConfigFlags.Anonymity, mode, _ => string.Empty);

        /// <summary>
        /// The <c>on|off|&lt;none = toggle&gt;</c> commands that set one C2S 0x0DC flag (<c>/mentor</c>, <c>/anon</c>, <c>/invite</c>): refused until
        /// the server's 0x0B4 has arrived, since a toggle needs the flag's current value.
        /// </summary>
        private async Task<PlayerActionResult> SetConfigFlagCommandAsync(string command, ChatCommandResultKind kind, PlayerConfigFlags flag, RestMode mode, Func<bool, string> doneMessage)
        {
            var module = _configModule;
            if (module == null || !module.State.Received) return PlayerActionResult.Fail($"{command} is unavailable: the character configuration has not arrived.", kind);
            bool on = mode switch
            {
                RestMode.On => true,
                RestMode.Off => false,
                _ => !module.State.IsSet(flag),
            };
            try
            {
                await module.SetFlagAsync(flag, on).ConfigureAwait(false);
                return PlayerActionResult.Ok(doneMessage(on), kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"{command} failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"{command} failed: {ex.Message}", kind);
            }
        }

        /// <summary>How long <c>/itemsearch</c> and <c>/blacklist list|add|delete</c> wait for the packet that answers them.</summary>
        public TimeSpan SocialReplyTimeout { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// <c>/itemsearch &lt;name&gt;</c> (C2S 0x02C): asks the server which item the name is and reports the containers that
        /// hold it from the S2C 0x049 that answers (the client's own inventory state does the container search).
        /// </summary>
        public async Task<PlayerActionResult> ItemSearchAsync(string itemName)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.ItemSearch;
            var module = SocialModule;
            if (module == null) return PlayerActionResult.Fail("/itemsearch is unavailable: no social module.", Kind);
            if (string.IsNullOrWhiteSpace(itemName)) return PlayerActionResult.CommandError(Kind); // retail: /itemsearch alone (#1064)

            var answered = new TaskCompletionSource<ItemSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnResult(ItemSearchResult r) => answered.TrySetResult(r);
            module.Social.ItemSearchReceived += OnResult;
            try
            {
                await module.SendItemSearchAsync(itemName.Trim()).ConfigureAwait(false);
                var finished = await Task.WhenAny(answered.Task, Task.Delay(SocialReplyTimeout)).ConfigureAwait(false);
                if (finished != answered.Task) return PlayerActionResult.Warn("Item search sent; the server did not answer.", Kind);

                var result = await answered.Task.ConfigureAwait(false);
                if (result.IsAsync) return PlayerActionResult.Info($"Searching for '{result.ItemName}'.", Kind);
                if (result.ItemId == 0) return PlayerActionResult.Info($"'{result.ItemName}' is not an item the server knows.", Kind);
                if (result.Containers.Count == 0) return PlayerActionResult.Info($"You do not have item {result.ItemId} ('{result.ItemName}').", Kind);
                var where = string.Join(", ", result.Containers.Select(c => $"{c.Container} ({c.Count})"));
                return PlayerActionResult.Info($"'{result.ItemName}' is in: {where}.", Kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/itemsearch failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/itemsearch failed: {ex.Message}", Kind);
            }
            finally
            {
                module.Social.ItemSearchReceived -= OnResult;
            }
        }

        /// <summary>
        /// <c>/sea</c>, not case-sensitive (the maintainer's grammar, #495 round 1): searches players on the search server in
        /// the current zone, a named zone, or every zone with <c>all</c>. Filters combine (<see cref="ParseSearchQuery"/>):
        /// <c>/sea all inv brd 24-35</c>. With the stock menus wired (<see cref="StockUiMenuController.Social"/>) the results
        /// open in the Search menu's results window and the log gets <see cref="StockUiPeople.SearchResultLines"/> or an error; without them
        /// the message lists the first names. The full result is in <c>SearchService.State.LastSearch</c>.
        /// </summary>
        public async Task<PlayerActionResult> PlayerSearchAsync(string arguments)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.PlayerSearch;
            var service = SearchService;
            if (service == null || !service.IsConfigured) return PlayerActionResult.Fail("/sea is unavailable: the search server address is not known yet.", Kind);

            bool nobody = !SearchTargetName(ref arguments, out string? targetName);
            var query = ParseSearchQuery(arguments, _world.CurrentZoneId, ZoneName, Menus.ZoneCompactName);
            if (targetName != null) query.Name = targetName;
            if (Menus.Social is { } social)
            {
                try
                {
                    var people = nobody ? new StockUiPeopleResult(Array.Empty<StockUiPerson>()) : await social.SearchAsync(query).ConfigureAwait(false);
                    if (people.Error is { Length: > 0 } error) return PlayerActionResult.Warn(error, Kind);
                    Menus.OpenSearchResults(people);
                    return PlayerActionResult.Info(StockUiPeople.SearchResultLines(query, people), Kind);
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Action, $"/sea failed: {ex.Message}", ex);
                    return PlayerActionResult.Fail($"/sea failed: {ex.Message}", Kind);
                }
            }
            if (nobody) return PlayerActionResult.Info(StockUiPeople.SearchResultLine(query, 0), Kind);
            try
            {
                var result = await service.SearchAsync(query).ConfigureAwait(false);
                if (result.Players.Count == 0)
                {
                    return result.Complete
                        ? PlayerActionResult.Info(StockUiPeople.SearchResultLine(query, 0), Kind)
                        : PlayerActionResult.Warn("The search server did not answer.", Kind);
                }

                const int Shown = 12;
                var names = string.Join(", ", result.Players.Take(Shown).Select(p =>
                    p.IsAnonymous ? p.Name : $"{p.Name} ({(JobId)p.MainJob} {p.MainLevel})"));
                string more = result.Total > Shown ? $" and {result.Total - Shown} more" : string.Empty;
                return PlayerActionResult.Info($"{result.Total} player(s) found: {names}{more}.", Kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/sea failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/sea failed: {ex.Message}", Kind);
            }
        }

        /// <summary>
        /// <c>/sea &lt;t&gt;</c> (#495 round 2): a placeholder is the player's name, as <c>/sea Cybin</c>. It leaves the arguments,
        /// so a name that reads as a zone or a job stays a name. False when it names nobody to search for: retail then opens
        /// the empty window with nothing targeted (2026-11-06). PROVISIONAL: a target that is no player, taken the same way.
        /// </summary>
        private bool SearchTargetName(ref string arguments, out string? name)
        {
            name = null;
            var words = arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!Array.Exists(words, ChatCommandRouter.IsTargetToken)) return true;
            bool found = true;
            var rest = new List<string>(words.Length);
            foreach (string word in words)
            {
                if (!ChatCommandRouter.IsTargetToken(word))
                {
                    rest.Add(word);
                    continue;
                }
                if (ResolveTargetToken(word[1..^1].ToLowerInvariant(), out _) is { Type: EntityType.Player } entity) name = entity.Name;
                else found = false;
            }
            arguments = string.Join(' ', rest);
            return found;
        }

        /// <summary>
        /// Turns the arguments of <c>/sea</c> into a search; words are not case-sensitive and combine (the maintainer's
        /// retail grammar, #495 round 1, 2026-11-04): <c>all</c> every zone; a zone's name, joined or as words (<c>selbina</c>,
        /// <c>port jeuno</c>, through <paramref name="zoneName"/>), or its short name from the Map screen's zone list
        /// (<c>lowjeuno</c>, <c>ssandoria</c>, through <paramref name="compactName"/>; the maintainer, round 3 of 2026-11-07),
        /// else the current zone; a job code; <c>24-35</c>, <c>75</c> or <c>lv75</c> the level; <c>rank 10</c>; a race (the
        /// three letters the search windows show, <c>hum</c>, <c>elv</c>, <c>tar</c>, <c>mit</c>, <c>gal</c> (the maintainer,
        /// round 3), or the whole word; not <c>taru</c>); a nation (<c>sandoria</c>,
        /// <c>bastok</c>, <c>windurst</c>); <c>inv</c> (also <c>party</c>, <c>pt</c>) players seeking a party; <c>friend</c>
        /// friends. Any other word is a name or name prefix. A zone's several words are read first, so <c>bastok markets</c>
        /// is the zone and <c>bastok</c> alone the nation; a zone name's first word, when no other zone's starts with it, is that
        /// zone (<c>valkurm</c>). Retail client on local LSB, 2026-11-07: <c>tar</c>, <c>tarutaru</c>, <c>mit</c>, <c>mithra</c>
        /// and <c>valkurm</c> search as these do; <c>taru</c> finds no Tarutaru. PROVISIONAL: first words in general, and a
        /// one-word zone name beating a player of that name.
        /// </summary>
        public static SearchQuery ParseSearchQuery(string arguments, ushort currentZone, Func<int, string?>? zoneName = null,
            Func<int, string?>? compactName = null)
        {
            var query = new SearchQuery();
            var words = (arguments ?? string.Empty).Split(new[] { ' ', '_' }, StringSplitOptions.RemoveEmptyEntries);
            Dictionary<string, ushort>? zones = null;
            bool TryZone(string text, out ushort zone)
            {
                zone = 0;
                if (zoneName == null && compactName == null) return false;
                zones ??= SearchZones(zoneName, compactName);
                return zones.TryGetValue(SearchKey(text), out zone);
            }

            for (int i = 0; i < words.Length; i++)
            {
                bool named = false;
                for (int count = Math.Min(MaxZoneWords, words.Length - i); count >= 2 && !named; count--)
                {
                    string joined = string.Concat(words.Skip(i).Take(count));
                    if (SearchNation(joined) is { } several)
                    {
                        query.Nation = several;
                        named = true;
                    }
                    else if (TryZone(joined, out ushort zone))
                    {
                        query.Areas.Add(zone);
                        named = true;
                    }
                    if (named) i += count - 1;
                }
                if (named) continue;

                string raw = words[i];
                string token = raw.ToLowerInvariant();
                if (token == "all") { query.AllAreas = true; continue; }
                if (token is "inv" or "party" or "pt") { query.Flags1 = SearchQuery.SeekingPartyFilter; continue; }
                if (token == "friend" || token == "friends") { query.FriendsOnly = true; continue; }
                if (token == "rank" && i + 1 < words.Length && TryParseLevelRange(words[i + 1], out var ranks))
                {
                    query.Rank = ranks;
                    i++;
                    continue;
                }

                string levelText = token.StartsWith("lv", StringComparison.Ordinal) ? token[2..] : token;
                if (TryParseLevelRange(levelText, out var range)) { query.Level = range; continue; }

                if (JobCodes.TryParse(token, out var job)) { query.Job = (byte)job; continue; }
                if (SearchRaces.TryGetValue(token, out byte race)) { query.Race = race; continue; }
                if (SearchNation(token) is { } nation) { query.Nation = nation; continue; }
                if (TryZone(token, out ushort oneWord)) { query.Areas.Add(oneWord); continue; }

                query.Name ??= raw;
            }
            if (query.AllAreas) query.Areas.Clear();
            else if (query.Areas.Count == 0 && currentZone != 0) query.Areas.Add(currentZone);
            return query;
        }

        /// <summary>The most words <c>/sea</c> tries as one zone name.</summary>
        private const int MaxZoneWords = 6;

        /// <summary>A name as <c>/sea</c> compares it: lower case letters and digits only ("Ru'Lude Gardens" = "ruludegardens").</summary>
        private static string SearchKey(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();

        /// <summary>
        /// The zones by their whole names, then by their short names (ROM/165/85: "LowJeuno", "SSandoria"), then by a first
        /// word no other zone's name starts with (<c>valkurm</c>).
        /// </summary>
        private static Dictionary<string, ushort> SearchZones(Func<int, string?>? zoneName, Func<int, string?>? compactName)
        {
            var zones = new Dictionary<string, ushort>();
            var firstWords = new Dictionary<string, ushort?>();
            for (ushort zone = 1; zone < 300; zone++)
            {
                if (zoneName?.Invoke(zone) is { Length: > 0 } full) zones.TryAdd(SearchKey(full), zone);
            }
            for (ushort zone = 1; zone < 300; zone++)
            {
                if (compactName?.Invoke(zone) is { Length: > 0 } compact) zones.TryAdd(SearchKey(compact), zone);
            }
            for (ushort zone = 1; zone < 300; zone++)
            {
                if (zoneName?.Invoke(zone) is not { Length: > 0 } name) continue;
                string first = SearchKey(name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]);
                firstWords[first] = firstWords.TryGetValue(first, out var seen) && seen != zone ? null : zone;
            }
            foreach (var (word, zone) in firstWords)
            {
                if (zone is { } only) zones.TryAdd(word, only);
            }
            return zones;
        }

        /// <summary>A nation's number in the search request (the Search menu's: 0 San d'Oria, 1 Bastok, 2 Windurst), or null.</summary>
        private static byte? SearchNation(string text) => SearchKey(text) switch
        {
            "sandoria" => (byte)0,
            "bastok" => (byte)1,
            "windurst" => (byte)2,
            _ => null,
        };

        /// <summary>A race's number in the search request (the Search menu's, both genders).</summary>
        private static readonly Dictionary<string, byte> SearchRaces = new()
        {
            ["hume"] = 0, ["hum"] = 0, ["elvaan"] = 1, ["elv"] = 1, ["tarutaru"] = 2, ["tar"] = 2,
            ["mithra"] = 3, ["mit"] = 3, ["galka"] = 4, ["gal"] = 4,
        };

        private static bool TryParseLevelRange(string text, out (byte Min, byte Max) range)
        {
            range = default;
            string[] parts = text.Split('-');
            if (parts.Length is < 1 or > 2) return false;
            if (!byte.TryParse(parts[0], out byte min) || min == 0 || min > 99) return false;
            byte max = min;
            if (parts.Length == 2 && (!byte.TryParse(parts[1], out max) || max < min || max > 99)) return false;
            range = (min, max);
            return true;
        }

        /// <summary>
        /// <c>/blacklist add|delete &lt;name&gt;</c> (C2S 0x03D) and <c>/blacklist [list]</c> (C2S 0x03C, then the S2C 0x041
        /// pages): edits or lists the character's blacklist.
        /// </summary>
        public async Task<PlayerActionResult> BlacklistAsync(string arguments)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.Blacklist;
            var module = SocialModule;
            if (module == null) return PlayerActionResult.Fail("/blacklist is unavailable: no social module.", Kind);

            string[] parts = (arguments ?? string.Empty).Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "list";
            string name = parts.Length > 1 ? parts[1] : string.Empty;

            try
            {
                switch (verb)
                {
                    case "add" when name.Length > 0:
                        return await EditBlacklistAsync(module, name, add: true).ConfigureAwait(false);
                    case "delete" or "remove" or "del" when name.Length > 0:
                        return await EditBlacklistAsync(module, name, add: false).ConfigureAwait(false);
                    case "list":
                    {
                        if (!module.Blacklist.IsComplete)
                        {
                            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            void OnChanged() { if (module.Blacklist.IsComplete) answered.TrySetResult(); }
                            module.Blacklist.Changed += OnChanged;
                            try
                            {
                                await module.RequestBlacklistAsync().ConfigureAwait(false);
                                await Task.WhenAny(answered.Task, Task.Delay(SocialReplyTimeout)).ConfigureAwait(false);
                            }
                            finally
                            {
                                module.Blacklist.Changed -= OnChanged;
                            }
                        }
                        var entries = module.Blacklist.Snapshot();
                        return entries.Count == 0
                            ? PlayerActionResult.Info("Your blacklist is empty.", Kind)
                            : PlayerActionResult.Info($"Blacklist ({entries.Count}): {string.Join(", ", entries.Select(e => e.Name))}.", Kind);
                    }
                    default:
                        return PlayerActionResult.Warn(string.Empty, Kind); // retail prints nothing for /blacklist foo (#1064)
                }
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/blacklist failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/blacklist failed: {ex.Message}", Kind);
            }
        }

        /// <summary>Retail's line for a blacklist add the server made (the client's string table ROM/97/37, #1349).</summary>
        public const string BlacklistAddedText = "Added to blacklist.";

        /// <summary>Retail's line for a blacklist add the server refused: no such name, or the name is already on the list (ROM/97/37, #1349).</summary>
        public const string BlacklistAddFailedText = "Failed to add to blacklist.";

        /// <summary>Retail's line for a blacklist delete the server made (ROM/97/37, #1349).</summary>
        public const string BlacklistRemovedText = "Removed from blacklist.";

        /// <summary>Retail's line for a blacklist delete the server refused: no such name, or the name is not on the list (ROM/97/37, #1349).</summary>
        public const string BlacklistRemoveFailedText = "Failed to remove from blacklist.";

        /// <summary>
        /// Sends a blacklist add or delete (C2S 0x03D) and waits for the S2C 0x042 that answers it. Retail prints nothing on
        /// sending and one line in the Basic system row for the answer: "Added to blacklist." / "Removed from blacklist.", or "Failed to add to
        /// blacklist." / "Failed to remove from blacklist." when the server refuses the edit (retail on local LSB, 2026-12-15,
        /// #1349: an unknown name, a name added twice and a name deleted twice are all refused). With no answer within
        /// <see cref="SocialReplyTimeout"/> nothing is printed. Only a 0x042 for this edit (its mode and name) or a refusal
        /// answers it. The list isn't asked first: the server refuses a duplicate add or a missing delete
        /// itself (#1349 review). A refusal names no edit, so with two edits in
        /// flight it answers whichever is waiting.
        /// </summary>
        private async Task<PlayerActionResult> EditBlacklistAsync(SocialPacketModule module, string name, bool add)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.Blacklist;
            var list = module.Blacklist;
            var mode = add ? BlacklistEditMode.Add : BlacklistEditMode.Delete;
            var answered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnEdited(BlacklistEditMode answer, string entry)
            {
                if (answer == BlacklistEditMode.Error) answered.TrySetResult(false);
                else if (answer == mode && entry.Equals(name, StringComparison.OrdinalIgnoreCase)) answered.TrySetResult(true);
            }
            list.Edited += OnEdited;
            try
            {
                await (add ? module.AddToBlacklistAsync(name) : module.RemoveFromBlacklistAsync(name)).ConfigureAwait(false);
                if (await Task.WhenAny(answered.Task, Task.Delay(SocialReplyTimeout)).ConfigureAwait(false) != answered.Task)
                {
                    GordianLog.Info(LogCategories.Blacklist, $"No answer to the blacklist {(add ? "add" : "delete")} of {name}.");
                    return PlayerActionResult.Ok(string.Empty, Kind);
                }
            }
            finally
            {
                list.Edited -= OnEdited;
            }

            if (await answered.Task.ConfigureAwait(false))
            {
                return PlayerActionResult.SystemLine(add ? BlacklistAddedText : BlacklistRemovedText, Kind);
            }
            return new PlayerActionResult
            {
                Success = false,
                Kind = PlayerActionResultKind.System,
                Message = add ? BlacklistAddFailedText : BlacklistRemoveFailedText,
                CommandKind = Kind
            };
        }

        /// <summary>How long <c>/conquest</c> waits for the S2C 0x05E that answers it.</summary>
        public TimeSpan ConquestReplyTimeout { get; set; } = TimeSpan.FromSeconds(3);

        /// <summary>
        /// <c>/conquest</c> (C2S 0x05A): asks for the conquest overview and reports the conquest points and Imperial
        /// Standing from the S2C 0x05E that answers. The conquest window does not exist yet; the full data is in
        /// <see cref="ProgressionState"/>.
        /// </summary>
        public async Task<PlayerActionResult> ConquestAsync()
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.ConquestRequest;
            var module = ProgressionModule;
            if (module == null) return PlayerActionResult.Fail("/conquest is unavailable: no progression module.", Kind);

            var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnConquest() => answered.TrySetResult();
            module.State.ConquestUpdated += OnConquest;
            try
            {
                await module.SendReqConquestAsync().ConfigureAwait(false);
                var finished = await Task.WhenAny(answered.Task, Task.Delay(ConquestReplyTimeout)).ConfigureAwait(false);
                if (finished != answered.Task) return PlayerActionResult.Warn("Conquest status requested; the server did not answer.", Kind);
                return PlayerActionResult.Info($"Conquest points: {module.State.ConquestPoints}, Imperial Standing: {module.State.ImperialStanding}.", Kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"/conquest failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"/conquest failed: {ex.Message}", Kind);
            }
            finally
            {
                module.State.ConquestUpdated -= OnConquest;
            }
        }

        #endregion

        #region Crafting and guild shops

        /// <summary>
        /// Debug: <c>/playroutine &lt;name&gt;</c> plays a motion routine of the character's own model (a four-character
        /// name such as <c>sit0</c> or <c>cabk</c>), on the client only. Used to look for routines, such as the synthesis
        /// motion (#112), that have not been identified.
        /// </summary>
        public PlayerActionResult PlayRoutineCommand(string args)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.DebugPlayRoutine;
            string name = args.Trim();
            if (name.Length is < 1 or > 4) return PlayerActionResult.Warn("Usage: /playroutine <routine name, e.g. sit0>", kind);
            if (!_world.TryGetByServerId(_localPlayer.ServerId, out var self) || self == null) return PlayerActionResult.Warn("There is no character to animate.", kind);
            self.Animation.EnqueueAction(new Gordian.Core.Animation.ActionRequest
            {
                ActorId = self.ServerId,
                Motion = Gordian.Core.Animation.ActionMotion.EventMotion,
                Routine = name,
                ReceivedTimestamp = System.Diagnostics.Stopwatch.GetTimestamp(),
            });
            return PlayerActionResult.Info($"Routine {name} queued.", kind);
        }

        private const string SynthUsage = "Usage: /synth <crystal slot> <ingredient slot> [ingredient slot ...] (inventory slots; repeat a slot to use several of a stack, 8 at most)";
        private const string GuildUsage = "Usage: /guild buylist | selllist | buy <item id> [count] | sell <inventory slot> [count]";

        /// <summary>
        /// <c>/synth</c>: reads the crystal and ingredient items from the inventory slots and sends C2S 0x096. The server
        /// answers with the animation (S2C 0x030) and the result (0x06F, 0x070). A slot repeated takes one more item of its
        /// stack, as retail's synthesis window spreads a stack over the eight entries.
        /// </summary>
        public async Task<PlayerActionResult> SynthesizeCommandAsync(string args)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.Synthesize;
            // Retail refuses commands while the character synthesizes, in its own words, and sends nothing.
            if (CraftingModule?.State.IsSynthesizing == true) return PlayerActionResult.Warn("You cannot use that command during synthesis.", kind);

            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2 || parts.Length > 1 + CraftingPacketBuilders.MaxIngredients) return PlayerActionResult.Warn(SynthUsage, kind);

            var slots = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (!byte.TryParse(parts[i], out slots[i]) || slots[i] == 0) return PlayerActionResult.Warn(SynthUsage, kind);
            }

            var module = CraftingModule;
            var inventory = InventoryModule?.State;
            if (module == null || inventory == null) return PlayerActionResult.Fail("Synthesis is unavailable.", kind);

            if (!inventory.TryGetItem(ContainerId.Inventory, slots[0], out var crystal) || crystal.ItemId == 0) return PlayerActionResult.Warn($"Inventory slot {slots[0]} is empty.", kind);

            var used = new Dictionary<byte, int>();
            var ingredients = new (ushort ItemId, byte Slot)[slots.Length - 1];
            for (int i = 1; i < slots.Length; i++)
            {
                if (!inventory.TryGetItem(ContainerId.Inventory, slots[i], out var item) || item.ItemId == 0) return PlayerActionResult.Warn($"Inventory slot {slots[i]} is empty.", kind);
                used[slots[i]] = used.GetValueOrDefault(slots[i]) + 1;
                if (used[slots[i]] > item.Count) return PlayerActionResult.Warn($"Inventory slot {slots[i]} does not hold {used[slots[i]]} items.", kind);
                ingredients[i - 1] = (item.ItemId, slots[i]);
            }

            try
            {
                await module.SynthesizeAsync(crystal.ItemId, slots[0], ingredients).ConfigureAwait(false);
                // Retail prints nothing for the request; the animation and the result lines follow.
                return PlayerActionResult.Ok(string.Empty, kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Synthesis failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Synthesis failed: {ex.Message}", kind);
            }
        }

        /// <summary>
        /// Asks a crafting guild NPC for recipes (C2S 0x058); the answer arrives in <see cref="CraftingState"/>.
        /// </summary>
        public async Task<PlayerActionResult> RequestRecipeAsync(ushort skill, ushort level, RecipeRequestMode mode,
            ushort param0 = 0, ushort param1 = 0, ushort param2 = 0, ushort param3 = 0, ushort param4 = 0)
        {
            var module = CraftingModule;
            if (module == null) return PlayerActionResult.Fail("Recipes are unavailable.", ChatCommandResultKind.Synthesize);
            await module.RequestRecipeAsync(skill, level, mode, param0, param1, param2, param3, param4).ConfigureAwait(false);
            return PlayerActionResult.Info("Recipe requested.", ChatCommandResultKind.Synthesize);
        }

        /// <summary>
        /// <c>/guild</c>: the guild shop requests, for use while a guild shop is open (S2C 0x086). The answers fill
        /// <see cref="InventoryState"/> (the guild buy and sell lists and the last transaction).
        /// </summary>
        public async Task<PlayerActionResult> GuildShopCommandAsync(string args)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.GuildShop;
            var module = InventoryModule;
            if (module == null) return PlayerActionResult.Fail("The guild shop is unavailable.", kind);

            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return PlayerActionResult.Warn(GuildUsage, kind);

            try
            {
                switch (parts[0].ToLowerInvariant())
                {
                    case "buylist" when parts.Length == 1:
                        await module.RequestGuildBuyListAsync().ConfigureAwait(false);
                        return PlayerActionResult.Info("Guild buy list requested.", kind);

                    case "selllist" when parts.Length == 1:
                        await module.RequestGuildSellListAsync().ConfigureAwait(false);
                        return PlayerActionResult.Info("Guild sell list requested.", kind);

                    case "buy" when parts.Length is 2 or 3:
                    {
                        byte count = 1;
                        if (!ushort.TryParse(parts[1], out ushort itemId) || (parts.Length == 3 && !byte.TryParse(parts[2], out count)) || count is < 1 or > 99)
                        {
                            return PlayerActionResult.Warn(GuildUsage, kind);
                        }
                        await module.BuyGuildItemAsync(itemId, count).ConfigureAwait(false);
                        return PlayerActionResult.Info($"Guild purchase of item {itemId} x{count} requested.", kind);
                    }

                    case "sell" when parts.Length is 2 or 3:
                    {
                        byte count = 1;
                        if (!byte.TryParse(parts[1], out byte slot) || slot == 0 || (parts.Length == 3 && !byte.TryParse(parts[2], out count)) || count is < 1 or > 99)
                        {
                            return PlayerActionResult.Warn(GuildUsage, kind);
                        }
                        if (!module.State.TryGetItem(ContainerId.Inventory, slot, out var item) || item.ItemId == 0)
                        {
                            return PlayerActionResult.Warn($"Inventory slot {slot} is empty.", kind);
                        }
                        await module.SellGuildItemAsync(item.ItemId, slot, count).ConfigureAwait(false);
                        return PlayerActionResult.Info($"Guild sale of slot {slot} x{count} requested.", kind);
                    }

                    default:
                        return PlayerActionResult.Warn(GuildUsage, kind);
                }
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Guild shop request failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Guild shop request failed: {ex.Message}", kind);
            }
        }

        #endregion

        #region Treasure pool

        /// <summary>
        /// <c>/lot [slot]</c> and <c>/pass [slot]</c>: lots or passes on treasure pool item <paramref name="args"/>
        /// (slot 0 to 9 as the pool window numbers them, the first item being 0), or on every item you have not yet
        /// entered when no slot is given. The server answers each with S2C 0x0D3, which prints the lot result.
        /// </summary>
        public async Task<PlayerActionResult> TreasureAsync(string args, bool lot)
        {
            var kind = lot ? ChatCommandResultKind.TreasureLot : ChatCommandResultKind.TreasurePass;
            string verb = lot ? "lot" : "pass";
            var module = TreasureModule;
            if (module == null) return PlayerActionResult.Fail("The treasure pool is unavailable.", kind);

            var pool = module.Pool;
            var slots = new List<byte>();
            if (string.IsNullOrWhiteSpace(args))
            {
                foreach (var slot in pool.Snapshot())
                {
                    if (slot.Entry == TreasureEntryKind.None) slots.Add(slot.Slot);
                }
                if (slots.Count == 0) return PlayerActionResult.Warn("There is nothing in the treasure pool to " + verb + " on.", kind);
            }
            else
            {
                if (!byte.TryParse(args.Trim(), out byte index) || index >= TreasurePoolState.SlotCount)
                {
                    return PlayerActionResult.Warn(string.Empty, kind); // retail prints nothing for /lot 99 (#1064)
                }
                var slot = pool.GetSlot(index);
                if (slot == null) return PlayerActionResult.Warn($"Treasure pool slot {index} is empty.", kind);
                if (slot.Entry != TreasureEntryKind.None)
                {
                    return PlayerActionResult.Warn($"You have already {(slot.Entry == TreasureEntryKind.Lot ? "cast lots" : "passed")} on slot {index}.", kind);
                }
                slots.Add(index);
            }

            try
            {
                foreach (byte s in slots)
                {
                    await (lot ? module.SendLotAsync(s) : module.SendPassAsync(s)).ConfigureAwait(false);
                }
                return PlayerActionResult.Info($"{(lot ? "Lot" : "Pass")} sent for {slots.Count} treasure pool item{(slots.Count == 1 ? "" : "s")}.", kind);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Action, $"Treasure {verb} failed: {ex.Message}", ex);
                return PlayerActionResult.Fail($"Treasure {verb} failed: {ex.Message}", kind);
            }
        }

        #endregion

        /// <summary>
        /// Marks a held key item as read (C2S 0x064), as retail does when an unseen key item is first viewed.
        /// Returns false when the local player's actor index is unknown or the progression module is missing.
        /// </summary>
        public async Task<bool> MarkKeyItemSeenAsync(ushort keyItemId)
        {
            var module = ProgressionModule;
            if (module == null) return false;
            if (!_world.TryGetByServerId(_localPlayer.ServerId, out var self) || self == null) return false;

            await module.MarkKeyItemSeenAsync(keyItemId, self.TargetIndex).ConfigureAwait(false);
            return true;
        }

        #endregion

        /// <summary>
        /// Returns a formatted list of Game Master (GM) commands.
        /// Reports 'You are not a GM.' if the local player does not possess GM privileges.
        /// </summary>
        public string GetGmCommandsSummary(string? filter = null)
        {
            if (!IsLocalPlayerGm())
            {
                return "You are not a GM.";
            }

            var restrictions = _profile.FeatureRestrictions;
            var sb = new StringBuilder();
            sb.AppendLine($"--- Game Master (GM) Commands [Restrictions: {restrictions}] ---");
            sb.AppendLine("[Locomotion & Teleportation]");
            sb.AppendLine("  !pos [x height y [zone]]  - Query or set coordinates (server order)");
            sb.AppendLine("  !goto <player>            - Teleport to player");
            sb.AppendLine("  !bring <player>           - Teleport player to you");
            sb.AppendLine("  !zone <zone_id>           - Teleport to specified zone");
            sb.AppendLine("  !wall                     - Toggle noclip / collision");
            sb.AppendLine("  !speed <val>              - Set movement speed multiplier");
            sb.AppendLine("[Character & State]");
            sb.AppendLine("  !heal [hp] [mp]           - Restore or set vitals");
            sb.AppendLine("  !god                      - Toggle god mode (invulnerable)");
            sb.AppendLine("  !vanish / !hide           - Toggle GM invisibility");
            sb.AppendLine("  !level <1-99>             - Set main job level");
            sb.AppendLine("  !job <job_id>             - Change main job");
            sb.AppendLine("  !sjob <job_id>            - Change sub job");
            sb.AppendLine("  !dispel                   - Clear all buffs and status effects");
            sb.AppendLine("  !costume <id>             - Change model appearance");
            sb.AppendLine("[Inventory & World]");
            sb.AppendLine("  !additem <id> [qty]       - Add item to inventory");
            sb.AppendLine("  !addgil <qty>             - Add gil");
            sb.AppendLine("  !spawn <mob_id>           - Spawn entity/NPC");
            sb.AppendLine("  !kill                     - Kill targeted entity");
            sb.AppendLine("  !weather <id>             - Set zone weather");
            sb.AppendLine("  !time <hh:mm>             - Set world time");
            sb.AppendLine("  !reload                   - Reload server scripts");

            return sb.ToString().TrimEnd();
        }

        #endregion

        /// <summary>
        /// Handles <c>/collision [ground|walls|entities|all] [on|off]</c>: no arguments reports the state, a layer alone
        /// toggles it, and on/off alone applies to every layer. Layers the server protects stay on.
        /// </summary>
        public PlayerActionResult ApplyCollisionCommand(string args)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.CollisionToggle;
            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var layers = CollisionLayers.None;
            bool? turnOn = null;
            foreach (string part in parts)
            {
                string word = part.ToLowerInvariant();
                if (word is "on" or "enable") turnOn = true;
                else if (word is "off" or "disable") turnOn = false;
                else if (CollisionSettings.TryParseLayer(word, out var layer)) layers |= layer;
                else return PlayerActionResult.Warn("Usage: /collision [ground|walls|entities|all] [on|off]", Kind);
            }

            if (parts.Length > 0)
            {
                if (layers == CollisionLayers.None) layers = CollisionLayers.All;
                bool enable = turnOn ?? (Collision.Requested & layers) != layers;
                Collision.Requested = enable ? Collision.Requested | layers : Collision.Requested & ~layers;
            }

            var locked = CollisionSettings.GetLocked(_profile);
            var effective = Collision.GetEffective(_profile);
            string Describe(CollisionLayers layer, string name)
            {
                string state = (effective & layer) != 0 ? "on" : "off";
                return (locked & layer) != 0 && (Collision.Requested & layer) == 0 ? $"{name} {state} (server-enforced)" : $"{name} {state}";
            }

            string summary = $"Collision: {Describe(CollisionLayers.Ground, "ground")}, {Describe(CollisionLayers.Walls, "walls")}, " +
                             $"{Describe(CollisionLayers.Entities, "entities")}.";
            return (Collision.Requested | locked) != Collision.Requested && parts.Length > 0
                ? PlayerActionResult.Warn(summary, Kind)
                : PlayerActionResult.Ok(summary, Kind);
        }

        /// <summary>
        /// Handles <c>/anchor [on|off]</c>: no argument toggles, and the reply says whether knockback is ignored. The server's
        /// <see cref="FeatureRestrictions.KnockbackOverride"/> bit keeps knockback on whatever the player asks.
        /// </summary>
        public PlayerActionResult ApplyAnchorCommand(string args)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.AnchorToggle;
            string word = args.Trim().ToLowerInvariant();
            if (word is "on" or "enable") Knockback.AnchorRequested = true;
            else if (word is "off" or "disable") Knockback.AnchorRequested = false;
            else if (word.Length == 0) Knockback.AnchorRequested = !Knockback.AnchorRequested;
            else return PlayerActionResult.Warn("Usage: /anchor [on|off]", Kind);

            if (Knockback.AnchorRequested && KnockbackSettings.IsAnchorLocked(_profile))
            {
                return PlayerActionResult.Warn("Anchor: off (the server keeps knockback on).", Kind);
            }
            return PlayerActionResult.Ok(Knockback.AnchorRequested ? "Anchor: on (knockback ignored)." : "Anchor: off.", Kind);
        }

        /// <summary>
        /// Handles <c>/actionfreeze [actions|engage|all] [on|off]</c> (#511), parsed as <c>/collision</c> is: the sources first
        /// (none named means both), then an optional state; without one the named sources toggle, and no arguments only reports.
        /// <c>off</c> ignores the action freezes (the control locks of the player's own actions, and of the weapon draw /
        /// sheathe on engage and disengage), <c>on</c> keeps them as retail does. The server's
        /// <see cref="FeatureRestrictions.ActionFreezeOverride"/> bit keeps every freeze on whatever the player asks.
        /// </summary>
        public PlayerActionResult ApplyActionFreezeCommand(string args)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.ActionFreezeToggle;
            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool? keep = null;
            var sources = ActionFreezeSource.None;
            foreach (string part in parts)
            {
                switch (part.ToLowerInvariant())
                {
                    case "on" or "enable": keep = true; break;
                    case "off" or "disable": keep = false; break;
                    case "actions" or "action": sources |= ActionFreezeSource.Actions; break;
                    case "engage" or "draw": sources |= ActionFreezeSource.Engage; break;
                    case "all": sources |= ActionFreezeSource.All; break;
                    default: return PlayerActionResult.Warn("Usage: /actionfreeze [actions|engage|all] [on|off]", Kind);
                }
            }

            if (parts.Length > 0)
            {
                if (sources == ActionFreezeSource.None) sources = ActionFreezeSource.All;
                // Toggle: when every named source is kept, ignore them; otherwise keep them all.
                bool on = keep ?? (ActionFreeze.IgnoreRequested & sources) != ActionFreezeSource.None;
                ActionFreeze.IgnoreRequested = on ? ActionFreeze.IgnoreRequested & ~sources : ActionFreeze.IgnoreRequested | sources;
            }

            var ignored = ActionFreeze.GetIgnored(_profile);
            bool locked = ActionFreezeSettings.IsLocked(_profile);
            string Describe(ActionFreezeSource source, string name)
            {
                string state = (ignored & source) != 0 ? "off" : "on";
                return locked && (ActionFreeze.IgnoreRequested & source) != 0 ? $"{name} {state} (server-enforced)" : $"{name} {state}";
            }

            string summary = $"Action freezes: {Describe(ActionFreezeSource.Actions, "actions")}, {Describe(ActionFreezeSource.Engage, "engage")}.";
            if (parts.Length == 0) return PlayerActionResult.Info(summary, Kind);
            return locked && ActionFreeze.IgnoreRequested != ActionFreezeSource.None
                ? PlayerActionResult.Warn(summary, Kind)
                : PlayerActionResult.Ok(summary, Kind);
        }

        private const string UiLayoutUsage =
            "Usage: /uilayout [unlock | lock | grid <on|off|4-64> | snap <on|off> | snap edges <on|off> | scale <n> | display <auto|off> | skin <1-8> | tp <on|off> | merits <on|off> | buffs <on|off|left|right> | names <n|default> | reset [positions|sizes]] or /uilayout <window> <hide | show | reset | scale <n|default> | move <x> <y> [topleft|topright|bottomleft|bottomright]>. " +
            "Windows: log, log2, chat, party, alliance1, alliance2, target, status, menu, query, command, shop, dead, check; help, iteminfo, prompt, comment and eventtext take scale and reset only. Positions are 512x448 layout pixels, measured from the side of the window's anchor corner. " +
            "While unlocked, drag the outlined windows with the mouse, and their corner handles to resize them.";

        private static readonly string[] UiWindowIds =
        {
            StockUiWindowIds.Log, StockUiWindowIds.ChatInput, StockUiWindowIds.Party, StockUiWindowIds.Alliance1, StockUiWindowIds.Alliance2,
            StockUiWindowIds.Target, StockUiWindowIds.StatusIcons, StockUiWindowIds.MainMenu, StockUiWindowIds.Query, StockUiWindowIds.CommandMenu,
            StockUiWindowIds.Shop, StockUiWindowIds.Death, StockUiWindowIds.Check, StockUiWindowIds.Log2,
            StockUiWindowIds.HelpBar, StockUiWindowIds.ItemInfo, StockUiWindowIds.Prompt, StockUiWindowIds.CheckComment, StockUiWindowIds.EventText,
        };

        /// <summary>
        /// Handles <c>/uilayout</c>: the global stock UI scale and per-window overrides (move, re-anchor, scale, hide,
        /// reset). No arguments reports the current layout. Changes save to the character's layout file at once.
        /// </summary>
        public PlayerActionResult ApplyUiLayoutCommand(string args)
        {
            const ChatCommandResultKind Kind = ChatCommandResultKind.UiLayout;
            var layout = UiLayout;
            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            static bool TryFloat(string text, out float value) =>
                float.TryParse(text.Trim(',', '(', ')'), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

            if (parts.Length == 0) return PlayerActionResult.Info(DescribeUiLayout(layout), Kind);

            string first = parts[0].ToLowerInvariant();
            if (first == "reset" && parts.Length == 1)
            {
                layout.ResetAll();
                return PlayerActionResult.Ok("Stock UI restored to the retail layout.", Kind);
            }
            if (first == "reset" && parts.Length == 2 && parts[1].Equals("positions", StringComparison.OrdinalIgnoreCase))
            {
                layout.ResetPositions();
                return PlayerActionResult.Ok("Every stock window is back at its retail position.", Kind);
            }
            if (first == "reset" && parts.Length == 2 && parts[1].Equals("sizes", StringComparison.OrdinalIgnoreCase))
            {
                // #621: drops every window's own scale (set by its resize handle or /uilayout <window> scale).
                layout.ResetSizes();
                return PlayerActionResult.Ok("Every stock window is back at the global scale.", Kind);
            }
            if (first is "unlock" or "lock" && parts.Length == 1)
            {
                // Opt-in (not in the legacy client): while unlocked the HUD outlines the persistent windows and the
                // mouse drags them. The state is saved with the layout.
                UiDrag.Layout = layout;
                layout.SetUnlocked(first == "unlock");
                return PlayerActionResult.Ok(layout.Unlocked
                    ? "Stock UI unlocked: drag the outlined windows with the mouse, and a window's corner handle to resize it; Default layout resets them; Esc or /uilayout lock when done."
                    : "Stock UI locked.", Kind);
            }
            if (first == "grid" && parts.Length == 2 && (parts[1].ToLowerInvariant() is "on" or "off" || int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
            {
                // Opt-in (#211, not in the legacy client): the unlocked UI's alignment grid; a number sets its cell in UI units.
                if (int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int gridSize))
                {
                    layout.SetGridSize(gridSize);
                    return PlayerActionResult.Ok($"Stock UI grid {layout.GridSize} UI units{(layout.ShowGrid ? string.Empty : " (hidden: /uilayout grid on to show it while unlocked)")}.", Kind);
                }
                layout.SetShowGrid(parts[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                return PlayerActionResult.Ok(layout.ShowGrid
                    ? $"Stock UI grid ({layout.GridSize} UI units) shown while the UI is unlocked."
                    : "Stock UI grid hidden.", Kind);
            }
            if (first == "snap" && parts.Length == 2 && parts[1].ToLowerInvariant() is "on" or "off")
            {
                // Opt-in (#211): dragged windows snap to the grid, shown or not.
                layout.SetSnapToGrid(parts[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                return PlayerActionResult.Ok(layout.SnapToGrid
                    ? $"Dragged windows snap to the {layout.GridSize}-unit grid."
                    : "Dragged windows no longer snap to the grid.", Kind);
            }
            if (first == "snap" && parts.Length == 3 && parts[1].Equals("edges", StringComparison.OrdinalIgnoreCase) && parts[2].ToLowerInvariant() is "on" or "off")
            {
                // Opt-in (#211): dragged windows snap to the screen's and the other windows' edges.
                layout.SetSnapToEdges(parts[2].Equals("on", StringComparison.OrdinalIgnoreCase));
                return PlayerActionResult.Ok(layout.SnapToEdges
                    ? "Dragged windows snap to the screen's and the other windows' edges."
                    : "Dragged windows no longer snap to edges.", Kind);
            }
            if (first == "skin" && parts.Length == 2 && int.TryParse(parts[1], out int skin))
            {
                layout.SetWindowSkin(skin);
                return PlayerActionResult.Ok($"Window skin {layout.WindowSkin} (the config menu's Window Type).", Kind);
            }
            if (first == "tp" && parts.Length == 2 && parts[1].ToLowerInvariant() is "on" or "off")
            {
                layout.SetShowPartyTp(parts[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                return PlayerActionResult.Ok($"Party window TP {(layout.ShowPartyTp ? "shown" : "hidden (retail)")}.", Kind);
            }
            if (first == "merits" && parts.Length == 2 && parts[1].ToLowerInvariant() is "on" or "off")
            {
                // Opt-in (not in the legacy client, #491): each merit category's "upgrades/most" in the categories list.
                layout.SetShowMeritCategoryTotals(parts[1].Equals("on", StringComparison.OrdinalIgnoreCase));
                return PlayerActionResult.Ok($"Merit category totals {(layout.ShowMeritCategoryTotals ? "shown" : "hidden (retail)")}.", Kind);
            }
            if (first == "buffs" && parts.Length == 2 && parts[1].ToLowerInvariant() is "on" or "off" or "left" or "right")
            {
                // "left"/"right" turn the icons on and pick the side of the party window they are drawn on.
                string option = parts[1].ToLowerInvariant();
                PartyStatusIconSide? side = option switch { "left" => PartyStatusIconSide.Left, "right" => PartyStatusIconSide.Right, _ => null };
                layout.SetShowPartyStatusIcons(option != "off", side);
                return PlayerActionResult.Ok(layout.ShowPartyStatusIcons
                    ? $"Party member status icons shown on the {layout.PartyStatusIconSide.ToString().ToLowerInvariant()} of the party window."
                    : "Party member status icons hidden (retail).", Kind);
            }
            if (first == "names" && parts.Length == 2 && (parts[1].Equals("default", StringComparison.OrdinalIgnoreCase) || TryFloat(parts[1], out _)))
            {
                // The in-world name plates' size, as a multiple of the default.
                layout.SetNamePlateScale(TryFloat(parts[1], out float names) ? names : 1.0f);
                return PlayerActionResult.Ok($"Name plate size {layout.NamePlateScale:0.##}x.", Kind);
            }
            if (first == "scale" && parts.Length == 2 && TryFloat(parts[1], out float globalScale))
            {
                layout.SetScale(globalScale);
                return PlayerActionResult.Ok($"Stock UI scale {layout.Scale:0.##}{DescribeDisplayScale(layout)}.", Kind);
            }
            if (first == "display" && parts.Length == 2 && parts[1].ToLowerInvariant() is "auto" or "on" or "off")
            {
                // Whether the UI follows the display's scale (Retina, Windows at 150 %) while the scale is 1 (#696).
                // "on" is the same as "auto": the UI follows the display on every platform.
                layout.SetDisplayScaling(parts[1].Equals("off", StringComparison.OrdinalIgnoreCase) ? StockUiDisplayScaling.Off : StockUiDisplayScaling.Auto);
                string mode = layout.DisplayScaling == StockUiDisplayScaling.Off
                    ? "ignores the display's scale (retail)"
                    : "follows the display's scale (the default)";
                return PlayerActionResult.Ok($"The stock UI {mode}; scale {layout.EffectiveScale:0.##}" +
                    (layout.Scale != 1.0f ? $" (set by /uilayout scale {layout.Scale:0.##}; /uilayout scale 1 to follow the display)." : "."), Kind);
            }

            string? window = Array.Find(UiWindowIds, id => id == first);
            if (window == null || parts.Length < 2) return PlayerActionResult.Warn(UiLayoutUsage, Kind);
            // The windows that follow their parent or the screen have a size of their own but no place (#621 round 2).
            if (StockUiWindowIds.IsScaleOnly(window) && parts[1].ToLowerInvariant() is not ("scale" or "reset"))
            {
                return PlayerActionResult.Warn($"The {window} window goes where its menu or the screen puts it: /uilayout {window} <scale <n|default> | reset>.", Kind);
            }

            // The log and its input line are one chat window to hide or show: "chat" alone used to take only the input line.
            string? chatPartner = window switch
            {
                StockUiWindowIds.Log => StockUiWindowIds.ChatInput,
                StockUiWindowIds.ChatInput => StockUiWindowIds.Log,
                _ => null,
            };
            switch (parts[1].ToLowerInvariant())
            {
                case "hide":
                    layout.SetHidden(window, true);
                    if (chatPartner != null) layout.SetHidden(chatPartner, true);
                    return PlayerActionResult.Ok($"Stock {window} window hidden.", Kind);
                case "show":
                    layout.SetHidden(window, false);
                    if (chatPartner != null) layout.SetHidden(chatPartner, false);
                    return PlayerActionResult.Ok($"Stock {window} window shown.", Kind);
                case "reset":
                    layout.Reset(window);
                    if (chatPartner != null) layout.SetHidden(chatPartner, false);
                    return PlayerActionResult.Ok($"Stock {window} window restored to its retail placement.", Kind);
                case "scale" when parts.Length == 3:
                    if (parts[2].Equals("default", StringComparison.OrdinalIgnoreCase))
                    {
                        layout.SetWindowScale(window, null);
                        return PlayerActionResult.Ok($"Stock {window} window uses the global scale.", Kind);
                    }
                    if (!TryFloat(parts[2], out float windowScale)) break;
                    layout.SetWindowScale(window, windowScale);
                    return PlayerActionResult.Ok($"Stock {window} window scale x{windowScale:0.##}.", Kind);
                case "move" when parts.Length is 4 or 5:
                    if (!TryFloat(parts[2], out float x) || !TryFloat(parts[3], out float y)) break;
                    UiAnchor? anchor = null;
                    if (parts.Length == 5)
                    {
                        if (!Enum.TryParse(parts[4], ignoreCase: true, out UiAnchor parsed) || !Enum.IsDefined(parsed)) break;
                        anchor = parsed;
                    }
                    layout.SetPosition(window, x, y, anchor);
                    string anchored = anchor != null ? $", anchored {anchor}" : string.Empty;
                    return PlayerActionResult.Ok($"Stock {window} window moved to ({x:0.#}, {y:0.#}){anchored}.", Kind);
            }
            return PlayerActionResult.Warn(UiLayoutUsage, Kind);
        }

        /// <summary>" (following the display: 2x)" when the UI is drawn at the display's scale (#696), else nothing.</summary>
        private static string DescribeDisplayScale(StockUiLayout layout) =>
            layout.Scale == 1.0f && layout.FollowsDisplay ? $" (following the display: {layout.EffectiveScale:0.##}x)" : string.Empty;

        private static string DescribeUiLayout(StockUiLayout layout)
        {
            var sb = new StringBuilder($"Stock UI scale {layout.Scale:0.##}{DescribeDisplayScale(layout)}, window skin {layout.WindowSkin}{(layout.ShowPartyTp ? ", party TP shown" : string.Empty)}" +
                (layout.ShowPartyStatusIcons ? $", party status icons on the {layout.PartyStatusIconSide.ToString().ToLowerInvariant()}" : string.Empty) +
                (layout.ShowMeritCategoryTotals ? ", merit category totals shown" : string.Empty) +
                (layout.NamePlateScale != 1.0f ? $", name plates {layout.NamePlateScale:0.##}x" : string.Empty) +
                (layout.ShowGrid ? $", grid shown ({layout.GridSize} units)" : string.Empty) +
                (layout.SnapToGrid ? $", snap to the {layout.GridSize}-unit grid" : string.Empty) +
                (layout.SnapToEdges ? ", snap to edges" : string.Empty));
            var overrides = layout.GetOverrides();
            if (overrides.Count == 0) return sb.Append("; every window at its retail placement.").ToString();
            foreach (var (id, o) in overrides)
            {
                var details = new List<string>();
                if (o.X != null || o.Y != null) details.Add($"at ({o.X:0.#}, {o.Y:0.#})");
                if (o.Anchor != null) details.Add($"anchored {o.Anchor}");
                if (o.Scale != null) details.Add($"scale x{o.Scale:0.##}");
                if (o.Hidden) details.Add("hidden");
                sb.Append($"; {id}: {string.Join(", ", details)}");
            }
            return sb.Append('.').ToString();
        }

        #region Unified Command Router Dispatcher

        /// <summary>The line retail prints, in the error colour, for a command it refuses while the character is unconscious (#843).</summary>
        public const string UnconsciousRefusal = "You cannot use that command while unconscious.";

        /// <summary>
        /// The line retail prints, in the error colour, for a tell to a name on the blacklist, which it doesn't send (retail on
        /// local LSB, 2026-12-19, #1416). A party or alliance invite to one is sent: the server answers it.
        /// </summary>
        public const string BlacklistTellRefusal = "That command cannot be used on players on your blacklist.";

        /// <summary>The line retail prints, in the error colour, for a command it refuses while an event runs (#1043).</summary>
        public const string EventRefusal = "You cannot use that command at this time.";

        /// <summary>Whether the server has an event running for the character (<see cref="ProgressionState.IsInEvent"/>, #1043).</summary>
        public bool IsInEvent => ProgressionModule?.State.IsInEvent == true;

        /// <summary>
        /// Whether an event holds back the character's knockout: the character stands until it ends (#1192). A knockout from
        /// before the event, whose dead window is already up, is not held.
        /// </summary>
        public bool HoldsKnockout => IsInEvent && !DeathMenu.IsOpen;

        /// <summary>
        /// The refusal for a parsed line the character can't use now, or null when it may run: while unconscious, the lines
        /// <see cref="UsableWhileUnconscious"/> refuses (#843); while an event runs, those <see cref="UsableDuringEvent"/>
        /// refuses (#1043); a tell to a blacklisted name (#1416); a sub-target placeholder with a window open
        /// (<see cref="RefusesTypedCursor"/>, #1567). Typed lines, macros and the command console come here through
        /// <see cref="ExecuteCommandAsync"/>; lines with auto-translate phrases through the chat's own check, and the desktop
        /// chat panel, which dispatches on its own, calls it directly.
        /// </summary>
        public PlayerActionResult? Refuse(ChatCommandResult cmd)
        {
            if (RefuseWhileUnconscious(cmd) is { } refused) return refused;
            if (IsInEvent && !UsableDuringEvent(cmd))
            {
                GordianLog.Info(LogCategories.Action, $"Refused {cmd.Kind} during an event.");
                return PlayerActionResult.Fail(EventRefusal, cmd.Kind);
            }
            if (cmd.Kind == ChatCommandResultKind.SendTell && SocialModule?.Blacklist.IsBlacklisted(cmd.Recipient) == true)
                return PlayerActionResult.Fail(BlacklistTellRefusal, cmd.Kind);
            if (RefusesTypedCursor(cmd))
            {
                GordianLog.Info(LogCategories.Action, $"Refused {cmd.Kind} with a sub-target placeholder: a window is open.");
                return PlayerActionResult.Warn(CloseWindowFirstMessage, cmd.Kind);
            }
            return null;
        }

        /// <summary>
        /// Whether a typed action, ranged attack, item, <c>/attack</c> or <c>/assist</c> would open the sub-target cursor
        /// (<c>&lt;st&gt;</c>, <c>&lt;stpc&gt;</c>, <c>&lt;stnpc&gt;</c>, <c>&lt;stpt&gt;</c>, <c>&lt;stal&gt;</c>) while a window that makes retail refuse <c>/check</c> is
        /// open (<see cref="StockUiMenuController.HasWindowOpen"/>). Retail prints <see cref="CloseWindowFirstMessage"/>, opens no
        /// cursor and keeps the window, a trade included, whatever else is wrong with the line (retail on local LSB, 2026-12-23,
        /// #1567, over a trade: <c>/ma "Cure" &lt;stpc&gt;</c>, <c>/ma &lt;stpc&gt;</c>, <c>/ma "Foo" &lt;stpc&gt;</c>,
        /// <c>/item "Potion" &lt;stpc&gt;</c> with none held, <c>/ra &lt;stnpc&gt;</c>, <c>/ws "Hexa Strike" &lt;stnpc&gt;</c> out of
        /// battle, <c>/ja "Divine Seal" &lt;stpc&gt;</c>; 2026-12-24, #1648, over a check window: <c>/attack &lt;st&gt;</c> and
        /// <c>/assist &lt;st&gt;</c>, while <c>/assist &lt;p1&gt;</c> went out).
        /// </summary>
        private bool RefusesTypedCursor(ChatCommandResult cmd)
        {
            string target;
            switch (cmd.Kind)
            {
                case ChatCommandResultKind.CombatCast:
                case ChatCommandResultKind.CombatJobAbility:
                case ChatCommandResultKind.CombatWeaponskill:
                    target = cmd.TargetName.Length > 0 ? cmd.TargetName : cmd.Message; // "/ma <stpc>" has it as the name
                    break;
                case ChatCommandResultKind.ItemUse:
                    var (name, itemTarget) = StockUiItems.SplitName(cmd.Message);
                    target = itemTarget.Length > 0 ? itemTarget : name;
                    break;
                case ChatCommandResultKind.CombatRanged or ChatCommandResultKind.CombatAttack or ChatCommandResultKind.CombatAssist
                    when cmd.TargetServerId == 0: // not a player by that name
                    target = $"<{cmd.TargetName}>"; // the router took the brackets off
                    break;
                default:
                    return false;
            }
            return ChatCommandRouter.IsTargetToken(target) && TypedSubTarget(target[1..^1].Trim().ToLowerInvariant()) != null && Menus.HasWindowOpen;
        }

        private PlayerActionResult? RefuseWhileUnconscious(ChatCommandResult cmd)
        {
            if (!_localPlayer.IsDead || UsableWhileUnconscious(cmd)) return null;
            GordianLog.Info(LogCategories.Action, $"Refused {cmd.Kind} while unconscious.");
            return PlayerActionResult.Fail(UnconsciousRefusal, cmd.Kind);
        }

        /// <summary>
        /// Whether a key that stands for a command (Log Out, Heal, Attack, Check, Ranged Attack, Call For Help) is refused because the character is
        /// unconscious and the command is one <see cref="UsableWhileUnconscious"/> refuses (#843). With
        /// <paramref name="say"/> the refusal prints in the error colour, as retail does for its Heal keys (H, and keypad
        /// <c>*</c> with nothing targeted); retail's Pause (Log Out), Ctrl+A and Ctrl+C print nothing while KO'd (retail
        /// under Ashita on LandSandBoat after <c>!hp 0</c>, 2026-12-07), nor do its Ranged Attack and Call For Help keys
        /// (2026-12-20, #1484).
        /// </summary>
        public bool RefuseKeyWhileUnconscious(ChatCommandResultKind kind, bool say)
        {
            if (RefuseWhileUnconscious(new ChatCommandResult { Kind = kind }) is not { } refused) return false;
            if (say) Menus.PostError(refused.Message);
            return true;
        }

        /// <summary>
        /// Whether a line still works while the character is unconscious (#843). Retail refuses every command it
        /// knows but a few chat channels and settings, with <see cref="UnconsciousRefusal"/> (retail client under Ashita on LandSandBoat after <c>!hp 0</c>, 2026-12-06):
        /// <list type="bullet">
        /// <item>Taken: <c>/p</c>, <c>/l</c>, <c>/l2</c>, <c>/unity</c>, <c>/assistj</c>, <c>/assiste</c> and a plain line in those
        /// modes, <c>/t</c>, <c>/blockaid</c>, <c>/lockstyle</c>, <c>/lockstyleset</c>, <c>/itemsearch</c>,
        /// <c>/servmes</c>, <c>/chatmode</c> and <c>/ignorepet</c>.</item>
        /// <item>Refused: GM <c>!</c> commands, <c>/say</c>, <c>/sh</c>, <c>/yell</c> and a plain line in those modes,
        /// emotes, <c>/echo</c>, <c>/help</c>, <c>/target</c>, <c>/lockon</c>, <c>/check</c>, <c>/attack</c>,
        /// <c>/attackoff</c>, <c>/ma</c>, <c>/ja</c>, <c>/ws</c>, <c>/pet</c>, <c>/ra</c>, <c>/assist</c>,
        /// <c>/item</c>, <c>/equip</c>, <c>/equipset</c>, <c>/heal</c>, <c>/sit</c>, <c>/sitchair</c>, <c>/logout</c>,
        /// <c>/random</c>, <c>/nominate</c>, <c>/vote</c>, <c>/sea</c>, <c>/blist</c>, <c>/pcmd</c>, <c>/acmd</c>,
        /// <c>/invite</c>, <c>/join</c>, <c>/decline</c>, <c>/macro</c>, <c>/recast</c>, <c>/targetnpc</c>,
        /// <c>/targetbnpc</c>, <c>/lastsynth</c>, <c>/fish</c>, <c>/sprint</c>, <c>/dig</c>, <c>/mount</c>,
        /// <c>/dismount</c>, <c>/refa</c>, <c>/jump</c>, <c>/monsterskill</c>, <c>/mentor</c>, <c>/anon</c> and
        /// <c>/jobmasterdisp</c>.</item>
        /// </list>
        /// GordianXI's other names for a retail command go with it (<c>/leave</c>, <c>/breakup</c> and <c>/kick</c> are
        /// <c>/pcmd</c>'s, <c>/aoff</c> is <c>/attackoff</c>, <c>/callforhelp</c> is retail's <c>/help</c>), and so do
        /// the other spellings of a refused verb. Commands retail doesn't have stand in for its menus, which stay shut
        /// while KO'd, so the game actions among them are refused (<c>/lot</c>, <c>/pass</c>, <c>/widescan</c>,
        /// <c>/track</c>, <c>/conquest</c>, <c>/moveto</c>, <c>/synth</c>, <c>/guild</c>). <c>/clock</c>,
        /// <c>/autotarget</c> and <c>/invite</c> (Seek Party) are refused with the rest (PROVISIONAL for the first two: not
        /// tried KO'd on retail; #1062). The death-menu commands <c>/homepoint</c>, <c>/acceptraise</c> and
        /// <c>/accepttractor</c> stay usable, as do the lines <see cref="IsAlwaysUsable"/> takes.
        /// </summary>
        public static bool UsableWhileUnconscious(ChatCommandResult cmd) => cmd.Kind switch
        {
            ChatCommandResultKind.SendChat => cmd.SpeechKind is ChatSendKind.Party or ChatSendKind.Linkshell1 or ChatSendKind.Linkshell2
                or ChatSendKind.Unity or ChatSendKind.AssistJ or ChatSendKind.AssistE,
            ChatCommandResultKind.SendTell
                or ChatCommandResultKind.Blockaid or ChatCommandResultKind.Lockstyle or ChatCommandResultKind.LockstyleSet
                or ChatCommandResultKind.ItemSearch or ChatCommandResultKind.ServerMessage
                // The death menus' commands.
                or ChatCommandResultKind.HomePoint or ChatCommandResultKind.RaiseAnswer or ChatCommandResultKind.TractorAnswer => true,
            _ => IsAlwaysUsable(cmd.Kind)
        };

        /// <summary>
        /// Whether a line still works while an event runs (#1043). Retail refuses every command it knows but chat, a few
        /// client commands and <c>/random</c>, with <see cref="EventRefusal"/> (retail client under Ashita on LandSandBoat,
        /// 2026-12-11, with Keturah's question (Bastok Mines event 546) open and on a line of Leonie's talk):
        /// <list type="bullet">
        /// <item>Taken: a plain line, <c>/sh</c>, <c>/p</c>, <c>/l</c>, <c>/t</c>, GM <c>!</c> commands (sent as chat),
        /// <c>/echo</c>, <c>/random</c> (C2S 0x0A2 went out), <c>/macro</c> (<c>/macro set 5</c> changed the palette) and
        /// <c>/chatmode</c>.</item>
        /// <item>Refused: emotes, <c>/check</c>, <c>/target</c>, <c>/lockon</c>, <c>/attack</c>, <c>/attackoff</c>,
        /// <c>/ma</c>, <c>/ja</c>, <c>/item</c>, <c>/equip</c>, <c>/equipset</c>, <c>/lockstyle</c>, <c>/lockstyleset</c>,
        /// <c>/heal</c>, <c>/sit</c>, <c>/recast</c>, <c>/sea</c>, <c>/itemsearch</c>, <c>/servmes</c>, <c>/blockaid</c>,
        /// <c>/pcmd</c>, <c>/invite</c>, <c>/help</c>, <c>/clock</c>, <c>/autotarget</c> and <c>/ignorepet</c>.</item>
        /// </list>
        /// The other chat channels go with the ones tried (PROVISIONAL: <c>/yell</c>, <c>/unity</c>, <c>/l2</c>), and the
        /// commands not tried with the refused ones, as while unconscious. GordianXI's own client commands stay usable
        /// (<see cref="IsAlwaysUsable"/>).
        /// </summary>
        public static bool UsableDuringEvent(ChatCommandResult cmd) => cmd.Kind switch
        {
            ChatCommandResultKind.SendChat or ChatCommandResultKind.SendTell or ChatCommandResultKind.ServerCommand
                or ChatCommandResultKind.LocalEcho or ChatCommandResultKind.Random or ChatCommandResultKind.Macro => true,
            _ => IsAlwaysUsable(cmd.Kind)
        };

        /// <summary>
        /// The lines neither unconsciousness nor an event refuses: GordianXI's client commands, which send nothing
        /// (readouts, overlays, layout, camera, debug), <c>/cancel</c>, <c>/screenshot</c> and <c>/wait</c> (not retail
        /// commands), a malformed line's command error and a line retail does nothing with (PROVISIONAL: whether retail
        /// checks the arguments or the state first is not known; #1064).
        /// </summary>
        private static bool IsAlwaysUsable(ChatCommandResultKind kind) => kind
            is ChatCommandResultKind.CombatBuffCancel or ChatCommandResultKind.Screenshot or ChatCommandResultKind.Wait
            or ChatCommandResultKind.InspectPos or ChatCommandResultKind.InspectTargetInfo or ChatCommandResultKind.InspectNearby
            or ChatCommandResultKind.InspectVitals
            // GordianXI's command lists (#1064: no longer retail's /help).
            or ChatCommandResultKind.DiscoverCommands or ChatCommandResultKind.DiscoverGmCommands
            or ChatCommandResultKind.CollisionToggle or ChatCommandResultKind.AnchorToggle or ChatCommandResultKind.ActionFreezeToggle
            or ChatCommandResultKind.ActionPreCheckToggle
            or ChatCommandResultKind.UiLayout or ChatCommandResultKind.StockUiVisibility or ChatCommandResultKind.PerformanceOverlay
            or ChatCommandResultKind.PositionOverlay or ChatCommandResultKind.CameraPose or ChatCommandResultKind.CaptureControl
            or ChatCommandResultKind.DebugPlaySound or ChatCommandResultKind.DebugPlayMusic or ChatCommandResultKind.DebugPlayRoutine
            or ChatCommandResultKind.ReloadDats or ChatCommandResultKind.LocalNotice or ChatCommandResultKind.Unrecognized
            or ChatCommandResultKind.CommandError or ChatCommandResultKind.Ignored;

        /// <summary>
        /// Parses and executes a raw slash command, server !command, or speech line.
        /// </summary>
        public async Task<PlayerActionResult> ExecuteCommandAsync(string rawInput, ChatSendKind defaultSpeechKind = ChatSendKind.Say)
        {
            if (string.IsNullOrWhiteSpace(rawInput))
            {
                return PlayerActionResult.Warn("Input is empty.");
            }

            var cmd = ChatCommandRouter.Parse(rawInput, defaultSpeechKind, _world);
            if (Refuse(cmd) is { } refused) return refused;

            switch (cmd.Kind)
            {
                // Inspection & Telemetry
                case ChatCommandResultKind.InspectPos:
                    return PlayerActionResult.Info(GetPositionSummary(), cmd.Kind);

                case ChatCommandResultKind.InspectVitals:
                    return PlayerActionResult.Info(GetVitalsSummary(), cmd.Kind);

                case ChatCommandResultKind.InspectTargetInfo:
                    return PlayerActionResult.Info(GetTargetInfoSummary(), cmd.Kind);

                case ChatCommandResultKind.InspectNearby:
                    return PlayerActionResult.Info(GetNearbySummary(cmd.ParamFloat), cmd.Kind);

                // Command Discovery
                case ChatCommandResultKind.DiscoverCommands:
                    return PlayerActionResult.Info(GetStandardCommandsSummary(cmd.Message), cmd.Kind);

                case ChatCommandResultKind.DiscoverGmCommands:
                {
                    if (!IsLocalPlayerGm())
                    {
                        return PlayerActionResult.Warn("You are not a GM.", cmd.Kind);
                    }
                    return PlayerActionResult.Info(GetGmCommandsSummary(cmd.Message), cmd.Kind);
                }

                // Targeting
                case ChatCommandResultKind.SetTarget:
                {
                    // Retail prints nothing for /target: not when it targets, and a bare /target leaves the target as it is
                    // (retail on local LSB, 2026-12-15, #1339).
                    if (string.IsNullOrWhiteSpace(cmd.TargetName) && cmd.TargetServerId == 0)
                    {
                        return PlayerActionResult.Ok(string.Empty, cmd.Kind);
                    }

                    if ((cmd.TargetServerId != 0 && SetTargetByServerId(cmd.TargetServerId)) || SetTargetByName(cmd.TargetName))
                    {
                        return PlayerActionResult.Ok(string.Empty, cmd.Kind);
                    }

                    return PlayerActionResult.Warn(string.Empty, cmd.Kind); // retail prints nothing for /target Nobody (#1064)
                }

                // Targeting & Lock-On
                case ChatCommandResultKind.ToggleLockOn:
                    {
                        string lockArgs = (cmd.Message ?? string.Empty).Trim();
                        if (lockArgs.StartsWith("auto", StringComparison.OrdinalIgnoreCase))
                        {
                            string mode = lockArgs[4..].Trim();
                            bool on = mode.Length == 0 ? !_uiSettings.IsOn(StockUiSettingKey.AutoLockOnEngage) : mode.Equals("on", StringComparison.OrdinalIgnoreCase);
                            if (mode.Length != 0 && !on && !mode.Equals("off", StringComparison.OrdinalIgnoreCase))
                                return PlayerActionResult.Warn("Usage: /lockon [auto [on|off]]", ChatCommandResultKind.ToggleLockOn);
                            _uiSettings.SetValue(StockUiSettingKey.AutoLockOnEngage, on ? 1 : 0);
                            return PlayerActionResult.Ok(on ? "Auto lock-on when engaging: on." : "Auto lock-on when engaging: off.", ChatCommandResultKind.ToggleLockOn);
                        }
                    }
                    // Retail prints nothing for /lockon, on, off or with nothing targeted (#1015).
                    if (CurrentTarget == null) return PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.ToggleLockOn);
                    ToggleLockOn();
                    return PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.ToggleLockOn);

                case ChatCommandResultKind.CollisionToggle:
                    return ApplyCollisionCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.AnchorToggle:
                    return ApplyAnchorCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.ActionFreezeToggle:
                    return ApplyActionFreezeCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.ActionPreCheckToggle:
                    return ApplyPreCheckCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.UiLayout:
                    return ApplyUiLayoutCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.StockUiVisibility:
                    return ApplyStockUiCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.PerformanceOverlay:
                    return PerformanceOverlayCommandResult(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.PositionOverlay:
                    return PositionOverlayCommandResult(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.CaptureControl:
                    return CaptureCommandResult(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.CameraPose:
                    return ApplyCameraPoseCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.TreasureLot:
                    return await TreasureAsync(cmd.Message ?? string.Empty, lot: true).ConfigureAwait(false);

                case ChatCommandResultKind.TreasurePass:
                    return await TreasureAsync(cmd.Message ?? string.Empty, lot: false).ConfigureAwait(false);

                case ChatCommandResultKind.Synthesize:
                    return await SynthesizeCommandAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.GuildShop:
                    return await GuildShopCommandAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Heal:
                    return await HealAsync(cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Sit:
                    return await SitAsync(cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Logout:
                    return await RequestLogoutAsync(shutdown: false, cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Shutdown:
                    return await RequestLogoutAsync(shutdown: true, cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Screenshot:
                    // The viewport reports the saved file; a line printed here would land in the frame being saved.
                    return ScreenshotHandler?.Invoke(new ScreenshotRequest(cmd.ActionParam == 1, cmd.Message.Length == 0 ? null : cmd.Message)) == true
                        ? PlayerActionResult.Info(string.Empty, cmd.Kind)
                        : PlayerActionResult.Warn("A screenshot can't be taken right now.", cmd.Kind);

                case ChatCommandResultKind.SitChair:
                    return await SitChairAsync(cmd.ActionParam, cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Random:
                    return await RandomAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Propose:
                    return await ProposeAsync((ProposalKind)cmd.ActionParam, cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Vote:
                    return await VoteAsync((byte)cmd.ActionParam, cmd.TargetName).ConfigureAwait(false);

                case ChatCommandResultKind.WideScan:
                    return await WideScanAsync().ConfigureAwait(false);

                case ChatCommandResultKind.TrackTarget:
                    return await TrackAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.ConquestRequest:
                    return await ConquestAsync().ConfigureAwait(false);

                case ChatCommandResultKind.PlayerSearch:
                    return await PlayerSearchAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.ItemSearch:
                    return await ItemSearchAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Blacklist:
                    return await BlacklistAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.JobMasterDisplay:
                    return await JobMasterDisplayAsync(cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Mentor:
                    return await MentorAsync(cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Anonymity:
                    return await AnonymityAsync(cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.Lockstyle:
                    return await LockstyleAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.DebugPlaySound:
                case ChatCommandResultKind.DebugPlayMusic:
                {
                    // Debug audio commands: handled by the client's audio engine, never sent to the server.
                    bool music = cmd.Kind == ChatCommandResultKind.DebugPlayMusic;
                    var handler = DebugAudioCommand;
                    return handler is null
                        ? PlayerActionResult.Warn("Audio is not available.", cmd.Kind)
                        : PlayerActionResult.Info(handler(music, cmd.Message ?? string.Empty), cmd.Kind);
                }

                case ChatCommandResultKind.LockstyleSet:
                    return await LockstyleSetAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Equipset:
                    return await EquipsetAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.ItemUse:
                    return await UseItemCommandAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Equip:
                    return await EquipCommandAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.ServerMessage:
                    // The answer (S2C 0x04D) prints the message; nothing to say here.
                    await _chatModule.RequestServerMessageAsync().ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);

                case ChatCommandResultKind.DebugPlayRoutine:
                    return PlayRoutineCommand(cmd.Message ?? string.Empty);

                case ChatCommandResultKind.ReloadDats:
                {
                    // Client only, never sent to the server.
                    var reload = DatReloader;
                    return reload is null
                        ? PlayerActionResult.Warn("The game's resources are not loaded; nothing to reload.", cmd.Kind)
                        : PlayerActionResult.Info(reload(), cmd.Kind);
                }

                // Synthetic Locomotion
                case ChatCommandResultKind.SyntheticMoveTo:
                    return await MoveToAsync(new Vector3(cmd.MoveX, cmd.MoveY, cmd.MoveZ)).ConfigureAwait(false);

                // Combat Actions
                case ChatCommandResultKind.CombatAttack:
                    // A bare /attack toggles: engaged, it disengages, as retail does (#1306).
                    if (cmd.Rest == RestMode.Toggle && Combat is { IsEngaged: true }) return await DisengageAsync().ConfigureAwait(false);
                    return await RunOnPlaceholderOrTargetAsync(cmd, "Attack", ActionKind.Attack, AttackAsync).ConfigureAwait(false);

                case ChatCommandResultKind.Check:
                    if (Menus.HasWindowOpen) return PlayerActionResult.Warn(CloseWindowFirstMessage, cmd.Kind); // retail, #1567
                    return await RunOnPlaceholderOrTargetAsync(cmd, "Check", ActionKind.Spell, CheckAsync).ConfigureAwait(false);

                case ChatCommandResultKind.CombatAttackOff:
                    return await DisengageAsync().ConfigureAwait(false);

                case ChatCommandResultKind.CombatCast:
                    return await RunTypedActionAsync(ActionKind.Spell, cmd).ConfigureAwait(false);

                case ChatCommandResultKind.CombatWeaponskill:
                    return await RunTypedActionAsync(ActionKind.WeaponSkill, cmd).ConfigureAwait(false);

                case ChatCommandResultKind.CombatJobAbility:
                    return await RunTypedActionAsync(ActionKind.JobAbility, cmd).ConfigureAwait(false);

                case ChatCommandResultKind.CombatRanged:
                    // A placeholder that stands for nobody is the command error even with something targeted (#1548).
                    if (cmd.TargetServerId == 0 && cmd.TargetName is { Length: > 0 } rangedTarget)
                    {
                        return await RunOnPlaceholderAsync($"<{rangedTarget}>", "Ranged Attack", ActionTargetFlags.Enemy, ActionKind.WeaponSkill, 0,
                            cmd.Kind, entity => ShootAsync(entity.ServerId, entity.TargetIndex)).ConfigureAwait(false);
                    }
                    return await ShootAsync(cmd.TargetServerId, cmd.TargetIndex).ConfigureAwait(false);

                case ChatCommandResultKind.CombatAssist:
                    return await RunOnPlaceholderOrTargetAsync(cmd, "Assist", ActionKind.Spell, AssistAsync).ConfigureAwait(false);

                case ChatCommandResultKind.CombatBuffCancel:
                    return await CancelBuffAsync(cmd.ActionParam).ConfigureAwait(false);

                case ChatCommandResultKind.CombatJump:
                    return await JumpAsync().ConfigureAwait(false);

                case ChatCommandResultKind.Fish:
                    return await FishAsync().ConfigureAwait(false);

                case ChatCommandResultKind.Sprint:
                    return await SprintAsync().ConfigureAwait(false);

                case ChatCommandResultKind.ChocoboDig:
                    return await ChocoboDigAsync().ConfigureAwait(false);
                case ChatCommandResultKind.Mount:
                    return await MountAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);
                case ChatCommandResultKind.Dismount:
                    return await DismountAsync().ConfigureAwait(false);

                case ChatCommandResultKind.Blockaid:
                    return await BlockaidAsync((BlockaidMode)cmd.ActionParam).ConfigureAwait(false);

                case ChatCommandResultKind.CallForHelp:
                    return await CallForHelpAsync().ConfigureAwait(false);

                case ChatCommandResultKind.MonsterSkill:
                    return await MonsterSkillAsync(cmd.ActionParam, cmd.TargetServerId, cmd.TargetIndex).ConfigureAwait(false);

                case ChatCommandResultKind.HomePoint:
                    return await HomePointAsync().ConfigureAwait(false);

                case ChatCommandResultKind.RaiseAnswer:
                case ChatCommandResultKind.TractorAnswer:
                    return await AnswerDeathOfferAsync(cmd.Kind == ChatCommandResultKind.TractorAnswer ? DeathMenuType.Tractor : DeathMenuType.Raise,
                        (ReviveMenuAnswer)cmd.ActionParam == ReviveMenuAnswer.Accept).ConfigureAwait(false);

                case ChatCommandResultKind.ReleaseTrust:
                    return await ReleaseTrustAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);

                case ChatCommandResultKind.Emote:
                    return await EmoteAsync(cmd.Emote, cmd.TargetServerId, cmd.TargetIndex, cmd.ActionParam, cmd.Mode).ConfigureAwait(false);

                // Chat & Communication
                case ChatCommandResultKind.SendChat:
                    await _chatModule.SendChatAsync(cmd.SpeechKind, cmd.Message).ConfigureAwait(false);
                    return PlayerActionResult.Ok($"[{cmd.SpeechKind}] {cmd.Message}", cmd.Kind);

                case ChatCommandResultKind.SendTell:
                    await _chatModule.SendTellAsync(cmd.Recipient, cmd.Message).ConfigureAwait(false);
                    return PlayerActionResult.Ok($">> {cmd.Recipient}: {cmd.Message}", cmd.Kind);

                // Party Management
                case ChatCommandResultKind.PartyAccept:
                    await _partyModule.AcceptInviteAsync().ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);

                case ChatCommandResultKind.PartyDecline:
                    await _partyModule.DeclineInviteAsync().ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);

                case ChatCommandResultKind.PartyInvite:
                    return await InviteAsync(cmd.TargetName, PartyKind.Party, cmd.Kind).ConfigureAwait(false);

                case ChatCommandResultKind.PartyLeave:
                    await _partyModule.LeavePartyAsync().ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);

                case ChatCommandResultKind.PartyDisband:
                    await _partyModule.DisbandPartyAsync().ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);

                case ChatCommandResultKind.PartyKick:
                    // By name, so a member in another zone goes too; retail prints nothing (#1425).
                    if (NameOrTokenName(cmd.TargetName) is not { } kicked) return NobodyNamed(cmd.Kind);
                    await _partyModule.KickMemberAsync(kicked).ConfigureAwait(false);
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);

                // Server Command Passthrough (!pos, !zone, etc.)
                case ChatCommandResultKind.ServerCommand:
                    await _chatModule.SendChatAsync(ChatSendKind.Say, cmd.Message).ConfigureAwait(false);
                    return PlayerActionResult.Ok($"Sent server command: {cmd.Message}", cmd.Kind);

                case ChatCommandResultKind.Macro:
                case ChatCommandResultKind.Wait:
                case ChatCommandResultKind.Recast:
                case ChatCommandResultKind.TargetNpc:
                case ChatCommandResultKind.TargetBattleNpc:
                case ChatCommandResultKind.LastSynth:
                case ChatCommandResultKind.AllianceCommand:
                case ChatCommandResultKind.PartyLeader:
                case ChatCommandResultKind.PartyLooter:
                    return await ExecuteMacroCommandAsync(cmd).ConfigureAwait(false);

                case ChatCommandResultKind.LocalEcho:
                    return PlayerActionResult.Info(cmd.Message, cmd.Kind);

                case ChatCommandResultKind.LocalNotice:
                    return PlayerActionResult.Info(cmd.Message, cmd.Kind);

                case ChatCommandResultKind.CommandError:
                    return PlayerActionResult.CommandError(preface: cmd.Message);

                case ChatCommandResultKind.SeekParty:
                    return await SeekPartyAsync(cmd.Rest).ConfigureAwait(false);

                case ChatCommandResultKind.AutoTarget:
                    return AutoTargetCommand(cmd.Rest);

                case ChatCommandResultKind.Clock:
                    return PlayerActionResult.Info(ClockCommand.Text(DateTime.UtcNow, _world.Clock, DateTime.Now), cmd.Kind);

                // Retail prints nothing for a command it does not know, or one it takes and does nothing with (#1064).
                case ChatCommandResultKind.Ignored:
                case ChatCommandResultKind.Unrecognized:
                default:
                    return PlayerActionResult.Warn(string.Empty, cmd.Kind);
            }
        }

        #endregion
    }
}

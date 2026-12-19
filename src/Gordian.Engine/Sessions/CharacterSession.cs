// src/Gordian.Engine/Sessions/CharacterSession.cs
using System;
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Network.Search;
using Gordian.Core.Network;
using Gordian.Core.World;

namespace Gordian.Engine.Sessions
{
    /// <summary>
    /// Represents an active, in-memory character session connection, encapsulating
    /// character identity, connection state, and the dedicated network pipeline.
    /// </summary>
    public sealed partial class CharacterSession : IDisposable
    {
        public Guid SessionId { get; } = Guid.NewGuid();
        public string CharacterName { get; }
        public uint CharacterId { get; }
        public string AccountUsername { get; }

        /// <summary>
        /// Gets or sets the name of the launch profile that started this session (empty for sessions that did not come
        /// from a profile, such as the retail handoff). Online status keys on this, not on the account, so the other
        /// profiles of an account do not show Online when one of its characters is.
        /// </summary>
        public string ProfileName { get; set; } = string.Empty;

        /// <summary>
        /// The hidden id (<c>AccountProfile.Id</c>, #638) of the launch profile that started this session, or empty for a
        /// session that did not come from a profile. Online status matches on it, since two profiles in different
        /// launch-list folders may share <see cref="ProfileName"/>.
        /// </summary>
        public string ProfileId { get; set; } = string.Empty;

        /// <summary>
        /// The character's server, world and name (#565, #639): its config folder
        /// (<c>CharConfig/&lt;server&gt;/&lt;world&gt;/&lt;character&gt;/</c>) and chat log folder. The server is the
        /// launching profile's <c>ServerFolderName</c>; an empty part becomes <c>Unknown</c>.
        /// </summary>
        public CharacterFolderKey Folder { get; }

        private readonly Ui.ChatLogFileWriter _chatLogFile;

        public SessionNetworkManager NetworkManager { get; }

        /// <summary>
        /// The character's log tag. The network loops log under it; per-frame work for this character outside them wraps
        /// itself in <c>using (GordianLog.BeginScope(session.LogScope))</c>.
        /// </summary>
        public LogScope LogScope => NetworkManager.LogScope;

        public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.UtcNow;

        /// <summary>
        /// Gets or sets whether this character session is the primary active client rendering 3D graphics.
        /// In native single-process multi-boxing, only the primary rendering client accepts direct gamepad inputs;
        /// background headless sessions do not receive broadcast gamepad polling.
        /// </summary>
        public bool IsRendering3D { get; set; } = true;

        /// <summary>
        /// Gets the current operational lifecycle state of this character session.
        /// </summary>
        public SessionState State => NetworkManager.CurrentState;

        /// <summary>
        /// Gets real-time datagram throughput, packet rates, and memory telemetry tracker for this session.
        /// </summary>
        public SessionPerformanceTracker Performance => NetworkManager.Performance;

        /// <summary>
        /// Gets the thread-safe active game world state.
        /// </summary>
        public WorldState World => NetworkManager.World;

        /// <summary>
        /// Gets the active character statistics and vitals state.
        /// </summary>
        public LocalPlayerState LocalPlayer => NetworkManager.LocalPlayer;

        /// <summary>
        /// Gets the entity packet handling module.
        /// </summary>
        public EntityPacketModule EntityModule => NetworkManager.EntityModule;

        /// <summary>
        /// Gets the communication and chat packet handling module.
        /// </summary>
        public ChatPacketModule ChatModule => NetworkManager.ChatModule;

        /// <summary>
        /// Gets the active party and alliance state model.
        /// </summary>
        public PartyState Party => NetworkManager.Party;

        /// <summary>
        /// Gets the party packet handling module.
        /// </summary>
        public PartyPacketModule PartyModule => NetworkManager.PartyModule;

        /// <summary>
        /// Gets the active story progression, quest, merit, and minigame state model.
        /// </summary>
        public ProgressionState Progression => NetworkManager.Progression;

        /// <summary>
        /// Gets the progression, quest, cutscene, and mog house packet handling module.
        /// </summary>
        public ProgressionPacketModule ProgressionModule => NetworkManager.ProgressionModule;

        /// <summary>
        /// Gets the active multi-container inventory, currency, and trade state model.
        /// </summary>
        public InventoryState Inventory => NetworkManager.Inventory;

        /// <summary>
        /// Gets the inventory, trade, shop, and bazaar packet handling module.
        /// </summary>
        public InventoryPacketModule InventoryModule => NetworkManager.InventoryModule;

        /// <summary>
        /// Gets the treasure pool: the 10 slots and the lots on them.
        /// </summary>
        public TreasurePoolState Treasure => NetworkManager.Treasure;

        /// <summary>
        /// Gets the treasure pool packet handling module (lot and pass).
        /// </summary>
        public TreasurePacketModule TreasureModule => NetworkManager.TreasureModule;

        /// <summary>Gets the crafting state (S2C 0x06F, 0x070, 0x031).</summary>
        public CraftingState Crafting => NetworkManager.Crafting;

        /// <summary>Gets the crafting packet handling module (synthesis and recipe requests).</summary>
        public CraftingPacketModule CraftingModule => NetworkManager.CraftingModule;

        /// <summary>Gets the actor and magic schedulers the server asked to play (S2C 0x038, 0x03A); decode only.</summary>
        public SchedulerState Scheduler => NetworkManager.Scheduler;

        /// <summary>Gets the delivery box state (S2C 0x04B).</summary>
        public DeliveryBoxState Delivery => NetworkManager.Delivery;

        /// <summary>Gets the character's blacklist (S2C 0x041 / 0x042).</summary>
        public BlacklistState Blacklist => NetworkManager.Blacklist;

        /// <summary>Gets the world pass, item search, party group id, party map position and concierge state.</summary>
        public SocialState Social => NetworkManager.Social;

        /// <summary>Gets the social packet module (delivery box, blacklist, item search, linkshell items, party id and map positions).</summary>
        public SocialPacketModule SocialModule => NetworkManager.SocialModule;

        /// <summary>Gets the search (cache) server service: Auction House lists and histories, <c>/sea</c>, party and linkshell member lists.</summary>
        public SearchService Search => NetworkManager.Search;

        /// <summary>Gets the state behind the everyday commands: the emote list, wide scan and proposals.</summary>
        public PlayerCommandState Commands => NetworkManager.Commands;

        /// <summary>Gets the everyday command packet module (<c>/heal</c>, <c>/sit</c>, <c>/random</c>, wide scan, votes).</summary>
        public PlayerCommandPacketModule CommandModule => NetworkManager.CommandModule;

        /// <summary>Gets the local player's personal pet (S2C 0x068).</summary>
        public LocalPetState Pet => NetworkManager.Pet;

        /// <summary>Gets the login-time data module (mounts, Maze Mongers, Alter Ego points, extended job data).</summary>
        public LoginDataPacketModule LoginDataModule => NetworkManager.LoginDataModule;

        /// <summary>
        /// Gets the active session combat, targeting, recast, and action history state model.
        /// </summary>
        public CombatState Combat => NetworkManager.Combat;

        /// <summary>
        /// Gets the combat, spell casting, ability, and emote packet handling module.
        /// </summary>
        public CombatPacketModule CombatModule => NetworkManager.CombatModule;

        /// <summary>Bridge from S2C 0x028 actions to entity animation (swings, casts, hit reactions).</summary>
        public Animation.ActionPlaybackQueue ActionPlayback { get; }

        /// <summary>Plays S2C 0x038 / 0x03A on their actors as they arrive (#311).</summary>
        public Animation.SchedulerPlayback SchedulerPlayback { get; }

        /// <summary>
        /// Gets the unified player action coordinator service.
        /// </summary>
        public Actions.PlayerActionService ActionService { get; }

        /// <summary>
        /// Gets the instance-level input state tracking active keys, mouse buttons, and actions.
        /// </summary>
        public Input.InputState InputState { get; } = new Input.InputState();

        /// <summary>
        /// Gets the real-time player locomotion and camera controller.
        /// </summary>
        public Input.PlayerLocomotionController Locomotion { get; }

        /// <summary>
        /// The session's tick, run by the App's input loop for every session, displayed or not: the remote characters' motion
        /// and the world's spatial grid first (<see cref="WorldState.AdvanceRemoteMotion"/>, #713), so the local player then
        /// moves among them where they are, with or without a viewport and whatever rate a viewport draws it at.
        /// </summary>
        public void Update(TimeSpan elapsed)
        {
            World.AdvanceRemoteMotion(LocalPlayer.ServerId, WorldEntity.ClockSeconds);
            Locomotion.Update(elapsed);
        }

        /// <summary>
        /// One game step (#964): the App's game loop runs it for every session 30 times a second with whole 60 Hz frames
        /// (<see cref="Timing.GameFrameClock"/>), as retail updates its game; capture mode once per presented frame, before
        /// that frame's <see cref="Update"/>. The event dialog and its VM advance here, not on the 16 ms input tick.
        /// </summary>
        public void StepGame(TimeSpan step) => Events.Tick(step);

        /// <summary>The character's macros, palettes and macro runner (#339), kept per character (<see cref="Gordian.Engine.Macros.MacroStore"/>).</summary>
        public Gordian.Engine.Macros.MacroController Macros { get; }

        private int _serverMessageRequested;

        /// <summary>Points locomotion at the inversion this character's Mouse/Cam. rows select (#672).</summary>
        private void ApplyCameraInversion() => Locomotion.CameraInversion = Input.CameraInversion.FromSettings(ActionService.UiSettings);

        /// <summary>Points locomotion at what this character's other Mouse/Cam. rows select (#1285).</summary>
        private void ApplyMouseCameraOptions() => Locomotion.MouseCamera = Input.MouseCameraOptions.FromSettings(ActionService.UiSettings);

        /// <summary>
        /// When the input profile holds the keys a build before #672 saved, seeds the character's unchosen Mouse/Cam.
        /// rows once with what that build applied (<see cref="Input.CameraInversion.FromLegacyProfile"/>), so the camera
        /// turns as it did, inversion set on Controls &amp; Input included. Every unchosen row is written, Normal too, and
        /// writing saves it, so a character is seeded at most once and a row chosen later is never mistaken for an old
        /// one. A row the player chose is left alone. A profile this build created (no old keys) seeds nothing.
        /// </summary>
        private void SeedCameraRowsFromLegacyProfile()
        {
            var settings = ActionService.UiSettings;
            if (Input.CameraInversion.FromLegacyProfile(Locomotion.Profile, settings) is not { } legacy) return;
            var seeded = new System.Collections.Generic.List<string>();
            foreach (var row in Input.CameraInversion.Rows)
            {
                if (settings.HasValue(row)) continue;
                int value = legacy.IsInverted(row) ? 1 : 0;
                settings.SetValue(row, value);
                seeded.Add($"{row}={value}");
            }
            if (seeded.Count > 0)
                GordianLog.Info(LogCategories.Input, $"'{CharacterName}': Mouse/Cam. rows seeded from the pre-#672 input profile: {string.Join(" ", seeded)}.");
        }

        /// <summary>
        /// Puts the character's saved camera zoom back before the first frame (#550, #680) and saves each settled zoom in
        /// the character's <c>ui_settings.json</c>. A character with no zoom of its own yet is seeded once from
        /// <paramref name="seed"/>, the zoom older builds saved on the launching profile, so nobody loses theirs.
        /// </summary>
        private void RestoreCameraZoom(Gordian.Core.Profiles.CameraZoom? seed)
        {
            var settings = ActionService.UiSettings;
            if (settings.CameraZoom == null && seed != null)
            {
                settings.SetCameraZoom(seed);
                GordianLog.Info(LogCategories.Storage, $"'{CharacterName}': camera zoom seeded from the launching profile ({seed.Distance:0.##} yalms{(seed.FirstPerson ? ", first person" : string.Empty)}).");
            }
            Locomotion.RestoreZoom(settings.CameraZoom);
            Locomotion.ZoomSettled += SaveCameraZoom;
        }

        /// <summary>
        /// Saves <paramref name="zoom"/> as the character's camera zoom when it differs from the saved one (the default
        /// zoom counts as saved, so a character that never zooms writes nothing).
        /// </summary>
        private void SaveCameraZoom(Gordian.Core.Profiles.CameraZoom zoom)
        {
            var settings = ActionService.UiSettings;
            var saved = settings.CameraZoom ?? new Gordian.Core.Profiles.CameraZoom { Distance = Input.PlayerLocomotionController.DefaultCameraDistance };
            if (zoom == saved) return;
            settings.SetCameraZoom(zoom);
        }

        /// <summary>The shared input profile this session copies (#314).</summary>
        private readonly Input.InputProfileHub _inputProfiles;

        /// <summary>The user's input profile changed: take a fresh copy, and seed the camera rows if it is an old profile.</summary>
        private void OnSharedInputProfileChanged(object? source)
        {
            InputState.BlockHeldKeysUntilRelease();
            Locomotion.Profile = _inputProfiles.CreateSessionCopy();
            SeedCameraRowsFromLegacyProfile();
            ActionService.Menus.OnInputProfileChanged();
        }

        public CharacterSession(
            string characterName,
            uint characterId,
            string accountUsername,
            SessionNetworkManager networkManager,
            Input.InputProfileHub? inputProfiles = null,
            string? serverName = null,
            string? worldName = null,
            Gordian.Core.Profiles.CameraZoom? seedCameraZoom = null)
        {
            _inputProfiles = inputProfiles ?? Input.InputProfileHub.Default;
            CharacterName = characterName ?? throw new ArgumentNullException(nameof(characterName));
            CharacterId = characterId;
            AccountUsername = accountUsername ?? string.Empty;
            Folder = new CharacterFolderKey(serverName, worldName, CharacterName);
            if (string.IsNullOrWhiteSpace(serverName) || string.IsNullOrWhiteSpace(worldName))
                GordianLog.Warn(LogCategories.Storage, $"'{CharacterName}' has no server or world name: its config and chat logs go under '{Folder.RelativePath}'.");
            else
                GordianLog.Info(LogCategories.Storage, $"'{CharacterName}' keeps its config and chat logs under '{Folder.RelativePath}'.");
            NetworkManager = networkManager ?? throw new ArgumentNullException(nameof(networkManager));
            // The engine side of the session, built before anything else subscribes so its handlers run first, as they
            // did when the parser built them (#433).
            ActionPlayback = new Animation.ActionPlaybackQueue(Combat, World, ActionMotionLibrary.Shared);
            SchedulerPlayback = new Animation.SchedulerPlayback(Scheduler, World, ActionMotionLibrary.Shared);
            ActionService = Actions.PlayerActionService.ForParser(NetworkManager.Parser);
            ActionService.LocalPlayerMoved += (pos, dir) => NetworkManager.SetLocalPosition(pos, dir);
            ActionService.UiLayout = Ui.StockUiLayoutStore.GetForCharacter(Folder);
            ActionService.UiSettings = Ui.StockUiSettingsStore.GetForCharacter(Folder);
            // One spell order per character, kept across relogs (#897), and one each for Job Abil., Weapon Skl. and Mount (#1071).
            foreach (var (list, file) in Ui.StockUiActionOrder.Files) ActionService.Menus.SetOrder(list, Ui.StockUiActionOrderStore.GetForCharacter(Folder, file));
            Macros = new Gordian.Engine.Macros.MacroController(Gordian.Engine.Macros.MacroStore.GetForCharacter(Folder));
            // Every character runs on its own copy of the user's input profile (#314); see InputProfileHub.
            Locomotion = new Input.PlayerLocomotionController(
                InputState,
                _inputProfiles.CreateSessionCopy(),
                World,
                LocalPlayer,
                ActionService
            );
            // The config menu's Mouse/Cam. axis rows set this character's camera inversion for mouse and pad alike (#672).
            ActionService.UiSettings.Changed += (key, _) =>
            {
                if (Input.CameraInversion.Rows.Contains(key)) ApplyCameraInversion();
                if (Input.MouseCameraOptions.Rows.Contains(key)) ApplyMouseCameraOptions();
            };
            OnSharedInputProfileChanged(null);
            ApplyCameraInversion();
            ApplyMouseCameraOptions();
            RestoreCameraZoom(seedCameraZoom);
            NetworkManager.StateChanged += (_, state) =>
            {
                // Logging out within ZoomSaveDelaySeconds of a zoom still keeps it.
                if (state == SessionState.Disconnected) SaveCameraZoom(Locomotion.CurrentZoom);
            };
            _inputProfiles.Changed += OnSharedInputProfileChanged;
            // A knockback in an action result slides the player (the server trusts the position it then reports), unless
            // Anchor is on and the server allows it.
            ActionPlayback.HitLanded += (target, reaction) =>
            {
                if (reaction.KnockbackLevel == 0 || target.ServerId != LocalPlayer.ServerId) return;
                if (ActionService.Knockback.IsAnchored(ActionService.Profile)) return;
                Locomotion.ApplyKnockback(new System.Numerics.Vector2(reaction.PushDirectionX, reaction.PushDirectionZ), reaction.KnockbackLevel);
            };
            Locomotion.LocomotionUpdated += (pos, dir, speed) =>
            {
                NetworkManager.NotifyLocomotionChanged(pos, dir, speed);
            };

            Chat.CharacterName = () => CharacterName;
            Chat.LocalPlayerId = () => LocalPlayer.ServerId;
            // Yells name the sender's area (#1418); "You do not have a linkshell item equipped." for /l and /l2 on an empty slot.
            Chat.CurrentZoneId = () => World.CurrentZoneId;
            Chat.ZoneCompactName = zone => ActionService.Menus.ZoneCompactName?.Invoke(zone);
            Chat.HasLinkshell = Party.HasLinkshell;
            Chat.StatusIds = () => LocalPlayer.GetStatusEffectIds();
            Chat.CharacterId = () => CharacterId;
            Chat.Settings = () => ActionService.UiSettings;
            Chat.BattleSideOf = BattleSideOf;
            Chat.CancelStatus = id => _ = ActionService.CancelBuffAsync(id);
            Chat.Log.Window1Types = () => (uint)ActionService.UiSettings.GetValue(Ui.StockUiSettingKey.LogWindow1Types);
            Chat.Log.Window2Types = () => (uint)ActionService.UiSettings.GetValue(Ui.StockUiSettingKey.LogWindow2Types);
            Chat.PageSize = window => ActionService.UiSettings.GetValue(
                window == 2 ? Ui.StockUiSettingKey.Window2MaxLines : Ui.StockUiSettingKey.Window1MaxLines);
            Chat.Execute = (line, kind) => ActionService.ExecuteCommandAsync(line, kind);
            Chat.Refuse = ActionService.Refuse;
            Chat.ExecuteRich = async (parsed, text) =>
            {
                if (parsed.Kind == ChatCommandResultKind.SendTell) await ChatModule.SendTellAsync(parsed.Recipient, text).ConfigureAwait(false);
                // A server !command goes out as say text, as ExecuteCommandAsync sends a plain one (#779).
                else if (parsed.Kind is ChatCommandResultKind.SendChat or ChatCommandResultKind.ServerCommand)
                    await ChatModule.SendChatAsync(parsed.SpeechKind, text).ConfigureAwait(false);
                else return Actions.PlayerActionResult.Warn("Unsupported phrase command.");
                return Actions.PlayerActionResult.Ok("", parsed.Kind);
            };
            // Battle messages (file 7027) put "the" before a monster's name: "The Wild Rabbit hits Gemini ...". Named monsters (NamedFlag, #334) take none.
            Chat.Attach(ChatModule, Party, Combat, ActionService.Menus, ResolveEntityName,
                id => World.TryGetByServerId(id, out var e) && e is { TakesArticle: true },
                id => World.TryGetByServerId(id, out var e) ? Gordian.Engine.Events.MessageEntity.SexOf(e) : null);
            // The action pre-check's refusals print as the server's lines would (#627).
            ActionService.LocalBattleMessage += Chat.AddBattleMessage;
            // Every log line also goes to the character's chat log file (#565), after older builds' files for the
            // character are moved into its world folder (#639).
            GordianLog.MoveLegacyChatLogs(Folder);
            _chatLogFile = new Ui.ChatLogFileWriter(Chat.Log, Folder);
            // The server message (S2C 0x04D, #117): asked for once, when the first zone-in after login completes; /servmes
            // asks again.
            NetworkManager.Parser.HandshakeCompleted += () =>
            {
                if (System.Threading.Interlocked.Exchange(ref _serverMessageRequested, 1) == 0) _ = ChatModule.RequestServerMessageAsync();
            };
            // The command menu's chat-mode list (Tier 2 chunk 6b): picks the default chat mode, shows the last tell
            // partner, and greys the linkshell modes until the server has shown a linkshell in that slot.
            ActionService.Menus.ChatModeSelected = mode => Chat.OpenInputInMode(mode);
            ActionService.Menus.TellTarget = () => Chat.Input.TellTarget;
            ActionService.Menus.TellCandidates = () =>
            {
                // The last tell partner first, then the players around you (yourself included), nearest first.
                var names = new System.Collections.Generic.List<string>();
                string last = Chat.Input.TellTarget;
                if (last.Length > 0) names.Add(last);
                foreach (string name in ActionService.NearbyPlayerNames())
                {
                    if (!names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) names.Add(name);
                }
                return names;
            };
            ActionService.Menus.TellTargetSelected = name => Chat.Input.TellTarget = name;
            ActionService.Menus.TellOpened = name => Chat.OpenTell(name);
            ActionService.Menus.HasLinkshell = slot => Party.HasLinkshell(slot);
            // The main menu's Party entry (#397): the list that fits the party state, and Disband / leaving.
            ActionService.Menus.PartyContext = () =>
            {
                var members = Party.Members;
                uint self = LocalPlayer.ServerId;
                return new Gordian.Engine.Ui.StockUiPartyContext(members.Count > 0, Party.IsLeaderOf(self), members.Count(m => m.ServerId != self), members.Any(m => m.PartyNumber != 0),
                    ActionService.ConfigModule?.State.IsSet(PlayerConfigFlags.Invite) == true, members.Any(m => m.ServerId == self && m.IsAllianceLeader));
            };
            ActionService.Menus.PartyDisbandRequested = leader => ActionService.DisbandOrLeavePartyAsync(leader);
            // The rest of the Party menu, Search, Linkshell and Communication (#489, #490).
            ActionService.Menus.Social = new Gordian.Engine.Ui.StockUiSocialActions(ActionService, Party, PartyModule, ChatModule,
                () => LocalPlayer.ServerId, () => CharacterName, () => World.CurrentZoneId, () => LocalPlayer.MainJobLevel,
                Progression.HasVisitedZone);
            // Unity membership (#65): the Unity leader (1-11) in S2C 0x061's unity_info; 0 = not in a Unity.
            ActionService.Menus.UnityLeader = () => LocalPlayer.UnityFaction;
            ChatModule.LinkshellMessageReceived += msg =>
            {
                if (!string.IsNullOrEmpty(msg.LinkshellName)) Party.SetLinkshellEquipped(msg.Slot == LinkshellSlot.LS1 ? 1 : 2, true);
            };
            // The shell's message, asked for when a linkshell item goes on (at login and on equipping one), as retail does (#1417).
            Party.LinkshellItemEquipped += slot => _ = ChatModule.RequestLinkshellMessageAsync(slot == 1 ? LinkshellSlot.LS1 : LinkshellSlot.LS2);
            Locomotion.Chat = Chat;
            // /campose (#766): the command sets the character's camera override; its reports print to the chat log too.
            ActionService.CameraOverride = Locomotion.CameraOverride;
            Locomotion.CameraOverride.Reported += line => Chat.Log.Add(Ui.ChatLogChannel.Notice, line);
            // Macros (#339, #362): the character's own books, run through the chat's submit so each line acts as typed.
            ActionService.Macros = Macros.Library;
            ActionService.Menus.Macros = Macros.Library;
            ActionService.PetSnapshot = () => Pet.Current;
            Macros.Runner.SubmitLine = line => Chat.SubmitAsync(line, Chat.Input.Mode);
            // A line with auto-translate phrases goes through the chat's rich submit, as the same line typed (#388).
            Macros.Runner.SubmitRichLine = line => Chat.SubmitAsync(line, Chat.Input.Mode);
            ActionService.Menus.AutoTranslate = () => Chat.Input.Catalog;
            Macros.Runner.IsSubTargeting = () => ActionService.SubTargeting != null;
            Locomotion.Macros = Macros;
            Chat.ExpandTokens = ActionService.ExpandChatTokens;
            Chat.Macros = () => Macros.Library;
            Events.Attach(NetworkManager.Progression, ProgressionModule, World, LocalPlayer, Chat, ActionService.Menus, () => CharacterName,
                Party, index => _ = EntityModule.RequestEntityInfoAsync(index, sendNow: false));
            Locomotion.Events = Events;
            // Event opcodes 0xA6 / 0x75 send the sub-map packets (C2S 0x0EB / 0x0F2) through the zone module.
            Events.Lifecycle = NetworkManager.Parser.LifecycleModule;
            // Event opcode 0x73 casts a spell between two actors (the field manuals' support spells, #953) as S2C 0x03A does.
            Events.PlayMagic = SchedulerPlayback.PlayMagic;
            // Event opcode 0x8C asks guild NPCs for recipes (C2S 0x058) and reads the S2C 0x031 answers (#405).
            Events.Crafting = NetworkManager.Parser.CraftingModule;
            // System messages (S2C 0x053) and everyone's emotes (S2C 0x05A, ours included): text from the client's own
            // message tables, the emote motion on the caster.
            Messages.Attach(Commands, World, LocalPlayer, Chat, () => CharacterName);
            Messages.ItemLookup = id => ActionService.Menus.ItemLookup?.Invoke(id);
            // The NPC shop (Tier 2 chunk 6c): S2C 0x03E / 0x03C / 0x03D drive the shop windows through the inventory
            // state; the windows send 0x083 (buy) and 0x084 + 0x085 (appraise, sell). A zone change ends the shop.
            // The gamepad key-assignment list edits the user's shared profile, so every character gets the change (#21, #314).
            ActionService.Menus.GamepadProfile = () => _inputProfiles.Profile;
            ActionService.Menus.GamepadProfileEdited = edit => _inputProfiles.Edit(edit, ActionService.Menus);
            // The windows' "+ : Sort" style hints name the key or button in use (#360).
            ActionService.Menus.HintLabel = () => Ui.StockUiButtonHints.Hint(Locomotion.Profile, Ui.StockUiButtonHints.OptionsAction,
                InputState.UsingGamepad, Ui.StockUiButtonHints.IsPlayStation(InputState.CurrentGamepad.DeviceName));
            ActionService.Menus.Inventory = Inventory;
            ActionService.Menus.ShopBuy = (count, shopNo, index) => InventoryModule.BuyShopItemAsync(count, shopNo, index, 0);
            ActionService.Menus.ShopAppraise = (count, itemId, slot) => InventoryModule.AppraiseShopItemAsync(count, itemId, slot);
            ActionService.Menus.ShopSellConfirm = () => InventoryModule.ConfirmShopSaleAsync();
            Inventory.ShopChanged += ActionService.Menus.OnShopChanged;
            // Walking away from the merchant closes the shop and the guild shop (#1011), as the Auction House's distance check does.
            ActionService.Menus.MerchantPosition = TalkedToAnchor;
            Locomotion.LocomotionUpdated += (position, _, _) => ActionService.Menus.CheckShopDistance(position);
            ActionService.LocalPlayerMoved += (position, _) => ActionService.Menus.CheckShopDistance(position);
            Inventory.ShopPurchased += (index, count) =>
            {
                // Retail prints the purchase itself on 0x03F ("You buy 12 Ronfaure chestnuts from the shop."), pale yellow (#1016).
                foreach (var item in Inventory.SnapshotShopItems())
                {
                    if (item.ShopIndex != index) continue;
                    Chat.Log.Add(new Ui.ChatLogLine(Ui.ChatLogChannel.Echo,
                        Ui.StockUiShop.BuyLine(Ui.StockUiShop.Lookup(ActionService.Menus.ItemLookup, item.ItemId), count), DateTime.Now));
                    return;
                }
            };
            Inventory.ItemChanged += (_, _, _) => ActionService.Menus.OnInventoryChanged();
            // The Items and Equipment windows (#351, #352): use (0x037; LandSandBoat requires the count 0), drop (0x028),
            // equip (0x050), auto-sort (0x03A). Equipment and container sizes refresh the open lists.
            ActionService.Menus.ItemUse = (id, index, container, slot) => InventoryModule.UseItemAsync(id, index, 0, slot, container);
            ActionService.Menus.ItemDrop = (container, slot, count) => InventoryModule.DropItemAsync(container, slot, count);
            ActionService.Menus.ItemEquip = (slot, equipSlot, container) => InventoryModule.EquipItemAsync(slot, equipSlot, container);
            ActionService.Menus.ItemSort = container => InventoryModule.SortContainerAsync(container);
            ActionService.Menus.ItemMove = (count, from, fromSlot, to, toSlot) => InventoryModule.MoveItemAsync(from, fromSlot, to, toSlot, count);
            ActionService.Menus.CharacterStats = CharacterStats;
            ActionService.Menus.StatusInfo = StatusInfo;
            // The Status window's own windows (#487): Currencies ask for S2C 0x113 / 0x118 (C2S 0x10F / 0x115), Job Points for
            // 0x08D (C2S 0x0C0), Mode Switch sends C2S 0x0BE; the open lists follow the packets.
            ActionService.Menus.StatusPoints = StatusPoints;
            ActionService.Menus.CurrenciesRequested = second => _ = second ? InventoryModule.RequestCurrencies2Async() : InventoryModule.RequestCurrencies1Async();
            ActionService.Menus.JobPointsRequested = () => _ = ProgressionModule.SendJobPointsReqAsync();
            ActionService.Menus.ClientStatusRequested = () => _ = EntityModule.RequestClientStatusAsync();
            ActionService.Menus.MeritModeChanged = mode => ProgressionModule.SendMeritsAsync(MeritCommandKind.ChangeMode, mode, 0);
            Inventory.CurrenciesChanged += ActionService.Menus.OnStatusPointsChanged;
            Progression.MeritsUpdated += ActionService.Menus.OnStatusPointsChanged;
            Progression.JobPointsUpdated += ActionService.Menus.OnStatusPointsChanged;
            Progression.AlterEgoPointsUpdated += ActionService.Menus.OnStatusPointsChanged;
            // Alter Ego Points' items: S2C 0x08E's costs, spent with C2S 0x0C1 (retail client, 2026-11-07).
            ActionService.Menus.AlterEgoNextCost = category => Progression.GetAlterEgoNextCost(category);
            ActionService.Menus.AlterEgoSpent = category => LoginDataModule.SendAlterEgoUpgradeAsync(category);
            // Merit Points' Categories, spending job points, the Unity windows (#491, #94) and Records of Eminence (#493): C2S
            // 0x0BE kind 3, 0x0BF, 0x116-0x118, 0x10C / 0x10D; the open lists follow S2C 0x08C / 0x08D / 0x063 / 0x111 / 0x112.
            ActionService.Menus.Merits = Merits;
            ActionService.Menus.JobPointLevel = (job, k) => new Ui.StockUiJobPointCategory(Progression.GetJobPointLevel(job, k),
                Progression.GetJobPointNextCost(job, k));
            ActionService.Menus.MeritChanged = (id, raise) => ProgressionModule.SendMeritsAsync(MeritCommandKind.EditMode, raise ? (byte)1 : (byte)0, (ushort)(id >> 1));
            ActionService.Menus.JobPointSpent = index => ProgressionModule.SendJobPointsSpendAsync(index);
            ActionService.Menus.UnityMenuOpened = () => _ = ProgressionModule.SendUnityMenuAsync();
            ActionService.Menus.UnityQuestRequested = () => _ = ProgressionModule.SendUnityQuestAsync();
            ActionService.Menus.UnityChatChanged = active => ProgressionModule.SendUnityToggleAsync(active);
            ActionService.Menus.UnityInfo = UnityInfo;
            ActionService.Menus.RoeState = RoeState;
            ActionService.Menus.RoeTotals = RoeTotals;
            ActionService.Menus.RoeStarted = id => ProgressionModule.SendRoeStartAsync((ushort)(id & 0xFFF));
            ActionService.Menus.RoeRemoved = id => ProgressionModule.SendRoeRemoveAsync((ushort)(id & 0xFFF));
            Progression.UnityUpdated += ActionService.Menus.OnStatusPointsChanged;
            Progression.RecordsOfEminenceUpdated += ActionService.Menus.OnStatusPointsChanged;
            // The Map window (#23): the zone's map, and Wide Scan as /widescan.
            ActionService.Menus.CurrentZone = () => World.CurrentZoneId;
            // A living character the server sends away fades out rather than dying.
            LocalPlayer.ServerStatusChanged += (_, _) => FadeOutIfVanishing();
            // ...on the floor the character stands on (#481).
            ActionService.Menus.CurrentMapFloor = () =>
                World.TryGetByServerId(LocalPlayer.ServerId, out var self) && self != null ? Ui.StockUiMap.FloorOf(World, self.Position) : -1;
            ActionService.Menus.WideScanRequested = () => ActionService.WideScanAsync();
            // View House (#23): the Mog Safes, Storage and Mog Locker give up their items only in the Mog House (S2C 0x00A).
            ActionService.Menus.InMogHouse = () => World.ZoneLoginInfo?.InMogHouse == true;
            Inventory.EquipChanged += (_, _, _) => ActionService.Menus.OnItemsChanged();
            Inventory.ContainerSizesChanged += (_, _, _) => ActionService.Menus.OnItemsChanged();
            // A style lock that could not use some items (S2C 0x11C) prints one error line per item.
            InventoryModule.LockstyleFailed += items =>
            {
                foreach (string line in Ui.LockstyleLog.FormatErrors(items, id => ActionService.Menus.ItemLookup?.Invoke(id))) Chat.Log.Add(Ui.ChatLogChannel.Error, line);
            };
            // A check of another player prints "<name>'s title: <title>" when its 0x0CA comes (#1177).
            Commands.Inspect.Received += info =>
            {
                if (Ui.StockUiCheck.TitleLine(info, ActionService.Menus.MenuNoticeText, ActionService.Menus.TitleName) is { } line) Chat.Log.Add(Ui.ChatLogChannel.System, line);
            };
            // A player check (#64): S2C 0x0C9's general block, sent last, opens the check window.
            Commands.Equipment.Completed += info =>
            {
                string name = ResolveEntityName(info.ServerId) is { Length: > 0 } known ? known : info.Message?.Name ?? string.Empty;
                // Items for sale: the entity update's BazaarFlag (0x00D), not 0x0CA's, which LandSandBoat always sets.
                bool bazaar = World.TryGetByServerId(info.ServerId, out var entity) && entity is PlayerEntity { HasBazaar: true };
                ActionService.Menus.OpenCheck(new Ui.StockUiCheckData(name, info, bazaar));
            };
            // Treasure pool events print to the message log as the retail client does; a zone change empties the pool
            // (the server sends it again for a party that is still in it).
            // The Treasure Pool window (#143): the command menus' Treasure opens it; Cast Lot / Pass send 0x041 / 0x042.
            ActionService.Menus.TreasurePool = Treasure;
            ActionService.Menus.TreasureLot = slot => TreasureModule.SendLotAsync(slot);
            ActionService.Menus.TreasurePass = slot => TreasureModule.SendPassAsync(slot);
            Treasure.Changed += ActionService.Menus.OnTreasureChanged;
            var treasureLog = new Ui.StockUiTreasure(id => ActionService.Menus.ItemLookup?.Invoke(id), ResolveEntityName, () => LocalPlayer.ServerId);
            Treasure.Found += found =>
            {
                foreach (var line in treasureLog.FormatFoundRich(found)) Chat.Log.Add(new Ui.ChatLogLine(Ui.ChatLogChannel.System, line, DateTime.Now));
            };
            Treasure.Solved += solution =>
            {
                foreach (var line in treasureLog.FormatSolutionRich(solution)) Chat.Log.Add(new Ui.ChatLogLine(Ui.ChatLogChannel.System, line, DateTime.Now));
            };
            // Synthesis results print to the message log as the retail client does, once the datagram that brought them has
            // been read: after the skill-up the server sends behind the result (#1255).
            var synthesisLines = new Ui.SynthesisResultLines(line => Chat.Log.Add(new Ui.ChatLogLine(Ui.ChatLogChannel.System, line, DateTime.Now)));
            Crafting.SynthesisCompleted += outcome =>
                synthesisLines.Add(Ui.CraftingLog.FormatOwnRich(outcome, id => ActionService.Menus.ItemLookup?.Invoke(id), Messages));
            NetworkManager.Parser.DatagramDispatched += synthesisLines.Flush;
            Crafting.OtherSynthesisCompleted += outcome =>
            {
                foreach (var line in Ui.CraftingLog.FormatOtherRich(outcome, id => ActionService.Menus.ItemLookup?.Invoke(id), Messages)) Chat.Log.Add(new Ui.ChatLogLine(Ui.ChatLogChannel.System, line, DateTime.Now));
            };
            // The synthesis animation (S2C 0x030) plays on the crafters. The guild shop's purchases and sales print to the log;
            // its lists and the open status print only for /guild while the guild shop window (#330) is not up.
            SynthesisAnimation.Attach(Combat, Crafting, World, LocalPlayer);
            // Retail tells the server when its own synthesis effect has ended (C2S 0x059, #1158).
            SynthesisAnimation.EffectEnded = () => CommandModule.SendEffectEndAsync();
            // A level up or down (S2C 0x02D message 9 / 11) plays its effect file, with its sound, on the character (#581).
            LevelChangeEffects.Attach(Combat, World);
            // A chocobo dig (S2C 0x02F) plays the riding routine chor on the rider and the chocobo (#437).
            Combat.DigReceived += (serverId, targetIndex) =>
            {
                if ((World.TryGetByServerId(serverId, out var digger) || World.TryGetByTargetIndex(targetIndex, out digger)) && digger != null)
                {
                    Animation.MountTransitions.PlayDig(digger);
                }
            };
            Inventory.GuildTransactionReceived += t =>
            {
                foreach (var line in Ui.GuildShopLog.TransactionLines(t, id => ActionService.Menus.ItemLookup?.Invoke(id), Messages, DateTime.Now)) Chat.Log.Add(line);
            };
            Inventory.GuildListCompleted += (sells, items) =>
            {
                if (ActionService.Menus.IsGuildShopOpen) return;
                foreach (string line in Ui.GuildShopLog.FormatList(sells, items, id => ActionService.Menus.ItemLookup?.Invoke(id))) Chat.Log.Add(Ui.ChatLogChannel.System, line);
            };
            Inventory.GuildStatusReceived += (status, hours) =>
            {
                if (status != ShopOpenStatus.Open) Chat.Log.Add(Ui.ChatLogChannel.System, Ui.GuildShopLog.FormatStatus(status, hours));
            };
            // Confirm on the Mog House door asks "Heading outside, kupo?" before the exit is sent (#354): Yes / No (No under
            // the cursor), or the city's areas when the server unlocked its exits (S2C 0x00A MyRoomExitBit).
            ActionService.MogHouseExitRequested += () =>
            {
                var exitBit = (MogHouseExitBit)(World.ZoneLoginInfo?.MyRoomExitBit ?? 0);
                if (Ui.MogHouseExitMenu.HasMenu(exitBit) && OpenMogHouseExitMenu(exitBit, Ui.MogHouseExitMenu.Stay - 1)) return;
                ActionService.Menus.OpenYesNo(MogHouseRooms.ExitQuestion, defaultYes: false, answer =>
                {
                    if (answer != true || World.MogHouseRoom == 0) return;
                    _ = NetworkManager.RequestMogHouseExitAsync(MogHouseExitBit.Default, MogHouseExitMode.AreaEnteredFrom);
                });
            };
            World.ZoneChanged += _ =>
            {
                if (Inventory.IsShopOpen) Inventory.CloseShop();
                // LandSandBoat empties the recycle bin whenever the character is loaded, i.e. at every zone-in
                // (charutils::EmptyRecycleBin), without telling the client; retail's help text says the same (#351).
                Inventory.ClearContainer(ContainerId.RecycleBin);
                Treasure.Clear();
                // The pet, the wide scan list and the tracked entity do not survive a zone change; the server sends the
                // pet again (S2C 0x068) when it comes along.
                Pet.Clear();
                Commands.OnZoneChanged();
                // A macro still running (waiting out a /wait) stops at a zone change, as retail's does (#1111 review).
                Macros.Runner.Stop();
            };
            // Every zone-in prints the zone's name, as retail does (#579); held until the app attaches the zone name table.
            ZoneArrival = new Ui.ZoneArrivalLog(line => Chat.Log.Add(Ui.ChatLogChannel.System, line));
            // In a Mog House room the zone stays the city's: the room's floor picks the Mog House line instead (#509).
            World.ZoneEntered += zone => ZoneArrival.OnZoneEntered(zone, ActionService.ZoneName, World.MogHouseRoom, ActionService.Menus.MenuMessageText);
            ActionService.ZoneNamesAttached += () => ZoneArrival.OnZoneNamesAttached(ActionService.ZoneName, ActionService.Menus.MenuMessageText);
            // Wide scan lists and proposals print to the message log; no window for them exists yet.
            Commands.WideScan.ListCompleted += entries =>
            {
                foreach (string line in Ui.StockUiPlayerCommands.FormatWideScan(entries, ResolveEntityNameByIndex)) Chat.Log.Add(Ui.ChatLogChannel.System, line);
            };
            Commands.WideScan.ListFailed += state =>
                Chat.Log.Add(Ui.ChatLogChannel.System, state == TrackingListState.Error ? "Wide Scan is not available." : "Wide Scan ended.");
            Commands.Votes.Changed += proposal =>
            {
                var lines = proposal.Closed ? Ui.StockUiPlayerCommands.FormatProposalResult(proposal)
                    : proposal.Votes.All(v => v == 0) ? Ui.StockUiPlayerCommands.FormatProposalStart(proposal)
                    : Enumerable.Empty<string>();
                foreach (string line in lines) Chat.Log.Add(Ui.ChatLogChannel.System, line);
            };
            // The character stops while the input line has the keyboard (keys held when it opened are released).
            Chat.Input.OpenChanged += open =>
            {
                if (open) InputState.Reset();
            };
            AttachKeyItemsAndEquipmentSets();
            AttachSynthesisAndGuildShop();
            AttachTrade();
            AttachAuctionHouse();
            AttachBlueMagic();
            AttachQuestLog();
            AttachMogHouse();
            AttachJobsAndDelivery();
        }

        /// <summary>
        /// The stock chat: log windows and the chat input line (Tier 2 chunk 5).
        /// </summary>
        public Ui.StockUiChat Chat { get; } = new();

        /// <summary>Event dialog: NPC talk, choice menus and zone messages (Tier 2 chunk 6).</summary>
        public Events.EventDialogController Events { get; } = new();

        /// <summary>System messages and emotes from the client's own message tables (S2C 0x053, 0x05A).</summary>
        public Events.ClientMessageController Messages { get; } = new();

        /// <summary>Plays the synthesis animation on the crafters (S2C 0x030).</summary>
        public Animation.SynthesisAnimationController SynthesisAnimation { get; } = new();

        /// <summary>Prints the zone-name line on every zone-in (#579).</summary>
        public Ui.ZoneArrivalLog ZoneArrival { get; private set; } = null!;

        /// <summary>Plays the level up and level down effects on the character (S2C 0x02D message 9 / 11, #581).</summary>
        public Animation.LevelChangeEffectController LevelChangeEffects { get; } = new();

        private string? ResolveEntityName(uint id)
        {
            if (id == LocalPlayer.ServerId || id == CharacterId) return CharacterName;
            return World.TryGetByServerId(id, out var entity) && !string.IsNullOrEmpty(entity?.Name) ? entity.Name : null;
        }

        /// <summary>
        /// Who an entity is to the player for the Chat Filters' battle rows (<see cref="Ui.StockUiBattleFilter"/>): the party
        /// list first, so a Trust is the party's, then a pet's owner, then a monster's claim. Read on the retail client
        /// (local LSB, 2026-12-15/16, #1195): a pet is on its owner's side (you, party, alliance), but a stranger's pet is an
        /// NPC; only your own claim makes a monster a foe, one claimed by your party or anyone else is an NPC too.
        /// </summary>
        internal Ui.BattleFilterSide BattleSideOf(uint id)
        {
            uint me = LocalPlayer.ServerId;
            if (id == me || id == CharacterId) return Ui.BattleFilterSide.You;
            var members = Party.Members;
            foreach (var member in members)
            {
                if (member.ServerId != id) continue;
                return member.PartyNumber == Ui.PartyWindowOrder.OwnPartyNumber(members, me) ? Ui.BattleFilterSide.Party : Ui.BattleFilterSide.Alliance;
            }
            if (!World.TryGetByServerId(id, out var entity) || entity == null) return Ui.BattleFilterSide.Npc;
            if (entity.Type == EntityType.Player) return Ui.BattleFilterSide.Other;
            if (entity.OwnerTargetIndex != 0 && World.TryGetByTargetIndex(entity.OwnerTargetIndex, out var owner)
                && owner is { Type: EntityType.Player } && owner.ServerId != id)
            {
                var side = BattleSideOf(owner.ServerId);
                return side == Ui.BattleFilterSide.Other ? Ui.BattleFilterSide.Npc : side;
            }
            return entity.Type == EntityType.Monster && entity.ClaimServerId == me && me != 0 ? Ui.BattleFilterSide.Foe : Ui.BattleFilterSide.Npc;
        }

        /// <summary>
        /// The Equipment window's stats side (#352), as the maintainer's retail capture (2026-10-11) lays it out: the name,
        /// "Lv99 Bard", "Lv49 White Mage", "ILv 119/Su 0", HP and MP current / max, TP, the base stats with their equipment
        /// bonus, Attack, Defense and the elemental resistances (S2C 0x061 / 0x01B, as <see cref="LocalPlayerState"/> keeps them).
        /// </summary>
        private Ui.StockUiCharacterStats CharacterStats()
        {
            var p = LocalPlayer;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string main = p.MainJob == JobId.None ? string.Empty : string.Create(inv, $"Lv{p.MainJobLevel} {Ui.StockUiCheck.JobName((byte)p.MainJob)}");
            string sub = p.SubJob == JobId.None ? string.Empty : string.Create(inv, $"Lv{p.SubJobLevel} {Ui.StockUiCheck.JobName((byte)p.SubJob)}");
            int? computed = Ui.StockUiStatus.ItemLevel(Inventory, ActionService.Menus.ItemLookup, p.MainJobLevel);
            string itemLevel = string.Create(inv, $"ILv {(computed is { } level ? level.ToString(inv) : "---")}/Su {p.SuperiorLevel}");
            var bases = new int[7];
            var bonuses = new int[7];
            for (int i = 0; i < 7; i++)
            {
                bases[i] = p.BaseStats[i];
                bonuses[i] = p.StatModifiers[i];
            }
            var resistances = new int[8];
            for (int i = 0; i < 8; i++) resistances[i] = p.ElementalResistances[i];
            return new Ui.StockUiCharacterStats(CharacterName, main, sub, itemLevel, p.CurrentHp, p.MaxHp, p.CurrentMp, p.MaxMp, p.CurrentTp,
                bases, bonuses, p.Attack, p.Defense, resistances, Progression.XpCappedOrMeritMode);
        }

        /// <summary>
        /// The Status window (#23): the stats side, the level box (main job level, EXP and the EXP to the next level, S2C
        /// 0x061), the profile (title, nation, race, home point, rank, from 0x061 and the character's appearance), every job's
        /// level (0x01B) and the skills (0x062). Names come from the client's tables through the menu controller's resolvers.
        /// </summary>
        private Ui.StockUiStatusInfo StatusInfo()
        {
            var p = LocalPlayer;
            var menus = ActionService.Menus;
            int race = World.TryGetByServerId(p.ServerId, out var self) && self != null ? (self.Appearance.FaceModel >> 8) & 0xFF : 0;
            var skills = p.SkillBase;
            return new Ui.StockUiStatusInfo(CharacterStats(), p.MainJobLevel, p.ExpNow, p.ExpNext,
                menus.TitleName?.Invoke(p.TitleId) ?? string.Empty, Ui.StockUiStatus.NationName(p.Nation), Ui.StockUiStatus.RaceName(race),
                p.HomePointZone != 0 ? menus.ZoneCompactName?.Invoke(p.HomePointZone) ?? string.Empty : string.Empty,
                p.Rank, p.RankPoints, Ui.StockUiStatus.MasteryRankShown(p.MasteryRank), (byte[])p.JobLevels.Clone(), (byte)p.MainJob,
                Ui.StockUiStatus.SkillLines(Ui.StockUiStatus.CombatSkills, skills), Ui.StockUiStatus.SkillLines(Ui.StockUiStatus.MagicSkills, skills),
                Ui.StockUiStatus.CraftLines(skills), (byte)p.SubJob, p.Nation <= 2 ? p.Nation : -1, p.MentorRank,
                Ui.StockUiStatus.GladiatorRankName(Progression.GladiatorRank), Progression.Prestige,
                (byte[])p.MasterLevels.Clone(), p.JobMasteryFlags);
        }

        /// <summary>The Status window's merits, job points, alter ego points, currencies and play time (#487).</summary>
        private Ui.StockUiStatusPoints StatusPoints()
        {
            var g = Progression;
            var jobs = new Ui.StockUiJobPointTotals[S2C_0x063_MiscData.JobPointJobCount];
            for (int job = 1; job < jobs.Length; job++)
            {
                var (capacity, points, spent) = g.GetJobPointTotals(job);
                jobs[job] = new Ui.StockUiJobPointTotals(capacity, points, spent);
            }
            var categories = Ui.StockUiStatusPages.AlterEgoCategories;
            var upgrades = new int[categories.Count];
            for (int i = 0; i < upgrades.Length; i++) upgrades[i] = g.GetAlterEgoUpgrade(categories[i].Category);
            return new Ui.StockUiStatusPoints(g.LimitPoints, g.MeritPoints, g.MaxMeritPoints, g.CanUseMeritMode, g.MeritModeEnabled,
                jobs, g.AlterEgoPoints, upgrades, Inventory.GetCurrency, Inventory.GetCurrency, World.PlayTimeSecondsNow, (byte)LocalPlayer.MainJob);
        }

        /// <summary>The merits S2C 0x08C listed (#491).</summary>
        private IReadOnlyList<Ui.StockUiMerit> Merits()
        {
            var merits = Progression.GetMerits();
            var list = new Ui.StockUiMerit[merits.Count];
            for (int i = 0; i < list.Length; i++) list[i] = new Ui.StockUiMerit(merits[i].Id, merits[i].Next, merits[i].Count);
            return list;
        }

        /// <summary>The Unity windows' figures (#491, #94): S2C 0x061's Unity and evaluations, S2C 0x063 type 0x07's weeks.</summary>
        private Ui.StockUiUnityInfo UnityInfo()
        {
            var weeks = Progression.UnityWeeks;
            return new Ui.StockUiUnityInfo(LocalPlayer.UnityFaction, LocalPlayer.UnityPoints1, LocalPlayer.UnityPoints2,
                (uint[])weeks[0].Points.Clone(), (uint[])weeks[1].Points.Clone());
        }

        /// <summary>The Records of Eminence log (#493): S2C 0x111's slots and S2C 0x112's completed bits.</summary>
        private Ui.StockUiRoeTotals RoeTotals() => new(Ui.StockUiRecordsOfEminence.ActiveCount(RoeState()), Progression.UnitySparks,
            ActionService.Menus.StatusPoints?.Invoke()?.Currency1(Gordian.Core.Network.Packets.Currency1Kind.UnityAccolades) ?? 0,
            Progression.UnityDeeds, Progression.UnityPlaudits, Progression.CountRoeObjectivesCompleted());

        private Ui.StockUiRoeState RoeState()
        {
            var slots = Progression.GetRoeSlots();
            var list = new Ui.StockUiRoeSlot[slots.Count];
            for (int i = 0; i < list.Length; i++) list[i] = new Ui.StockUiRoeSlot(slots[i].Slot, slots[i].ObjectiveId, (int)slots[i].Progress);
            return new Ui.StockUiRoeState(list, id => id is >= 0 and < 4096 && Progression.IsRoeObjectiveCompleted((ushort)id))
            {
                ZoneVisited = Progression.HasVisitedZone,
                UnityLeader = UnityInfo()?.Leader ?? 0,
                UnitySharedRotation = Progression.UnityReceived ? Progression.RoEUnityShared : -1,
                UnityLeaderRotation = Progression.UnityReceived ? Progression.RoEUnityLeader : -1,
            };
        }

        private string? ResolveEntityNameByIndex(ushort targetIndex)
            => World.TryGetByTargetIndex(targetIndex, out var entity) && !string.IsNullOrEmpty(entity?.Name) ? entity.Name : null;

        /// <summary>
        /// Retail's Mog House exit menu with a city exit unlocked (#354, <see cref="Ui.MogHouseExitMenu"/>): Stay closes it,
        /// "Area you entered from." and "Change floors." send C2S 0x05E <c>zmrq</c>, "Select an area to exit to." opens the
        /// area list. False when the UI is not loaded.
        /// </summary>
        private bool OpenMogHouseExitMenu(MogHouseExitBit exitBit, int cursorIndex)
        {
            var menus = ActionService.Menus;
            var login = World.ZoneLoginInfo;
            bool canChangeFloors = MogHouseRooms.CanChangeFloors(login?.MyroomSubMapNumber ?? 0, LocalPlayer.CharSync.MogExpansionUnlocked);
            var options = Ui.MogHouseExitMenu.MainOptions(menus.MenuMessageText, canChangeFloors);
            return menus.OpenQuery(new[] { Ui.MogHouseExitMenu.Question(menus.MenuMessageText) }, options, cursorIndex, answer =>
            {
                if (World.MogHouseRoom == 0) return;
                switch (answer)
                {
                    case Ui.MogHouseExitMenu.AreaEnteredFrom:
                        _ = NetworkManager.RequestMogHouseExitAsync(exitBit, MogHouseExitMode.AreaEnteredFrom);
                        break;
                    case Ui.MogHouseExitMenu.ChangeFloors:
                        _ = NetworkManager.RequestMogHouseExitAsync(exitBit, MogHouseRooms.FloorChangeMode(World.MogHouseRoom));
                        break;
                    case Ui.MogHouseExitMenu.SelectArea:
                        OpenMogHouseAreaList(exitBit);
                        break;
                }
            }, Ui.MogHouseExitMenu.VisibleRows) != null;
        }

        /// <summary>The exit menu's area list: the chosen area is sent as its exit mode; Cancel goes back to the exit menu.</summary>
        private void OpenMogHouseAreaList(MogHouseExitBit exitBit)
        {
            var menus = ActionService.Menus;
            bool mogGarden = MogHouseRooms.OffersMogGarden(exitBit, Progression, LocalPlayer.Rank);
            var options = Ui.MogHouseExitMenu.AreaOptions(exitBit, World.CurrentZoneId, ActionService.ZoneName, mogGarden, out int cursor);
            int areaCount = MogHouseRooms.ExitAreas(exitBit).Count;
            menus.OpenQuery(new[] { Ui.MogHouseExitMenu.Question(menus.MenuMessageText) }, options, cursor, answer =>
            {
                if (World.MogHouseRoom == 0) return;
                if (Ui.MogHouseExitMenu.AreaModeOf(answer, areaCount) is { } mode) _ = NetworkManager.RequestMogHouseExitAsync(exitBit, mode);
                else OpenMogHouseExitMenu(exitBit, Ui.MogHouseExitMenu.SelectArea - 1);
            }, Ui.MogHouseExitMenu.VisibleRows);
        }

        public void Disconnect()
        {
            NetworkManager.Disconnect();
        }

        public void Dispose()
        {
            // A waiting macro must not send its later lines after a logout or a character switch.
            Macros.Runner.Stop();
            _inputProfiles.Changed -= OnSharedInputProfileChanged;
            _chatLogFile.Dispose();
            NetworkManager.Dispose();
        }

        public override string ToString()
        {
            return $"{CharacterName} (ID: {CharacterId}, State: {State})";
        }
    }
}

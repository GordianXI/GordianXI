// src/Gordian.Core/Network/ChatCommandRouter.cs
using System;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Core.Network
{
    public enum ChatCommandResultKind
    {
        SendChat,
        SendTell,
        PartyInvite,
        PartyAccept,
        PartyDecline,
        PartyLeave,
        PartyDisband,
        PartyKick,
        /// <summary><c>/pcmd leader &lt;name&gt;</c>: passes party leadership (C2S 0x077 kind 0, change kind 0 SetPartyLeader); <see cref="ChatCommandResult.TargetName"/> is the name.</summary>
        PartyLeader,
        CombatAttack,
        CombatAttackOff,
        CombatCast,
        CombatWeaponskill,
        CombatJobAbility,
        CombatRanged,
        CombatAssist,
        CombatBuffCancel,
        CombatJump,
        /// <summary><c>/fish</c>: casts a line (C2S 0x01A Fish).</summary>
        Fish,
        /// <summary><c>/sprint</c> (C2S 0x01A Sprint).</summary>
        Sprint,
        /// <summary><c>/dig</c>: chocobo digging (C2S 0x01A ChocoboDig).</summary>
        ChocoboDig,
        /// <summary><c>/mount &lt;name&gt;</c>: calls forth a mount (C2S 0x01A Mount, #87); the message is the mount's name.</summary>
        Mount,
        /// <summary><c>/dismount</c>: gets off the mount (C2S 0x01A Dismount, #87).</summary>
        Dismount,
        /// <summary><c>/blockaid [on|off]</c> (C2S 0x01A Blockaid); <see cref="ChatCommandResult.ActionParam"/> is the <see cref="BlockaidMode"/>.</summary>
        Blockaid,
        /// <summary><c>/callforhelp</c> (C2S 0x01A Help).</summary>
        CallForHelp,
        /// <summary><c>/monsterskill &lt;id&gt; [target]</c> (Monstrosity, C2S 0x01A MonsterSkill).</summary>
        MonsterSkill,
        /// <summary><c>/refa &lt;name|all&gt;</c>: releases Trusts (C2S 0x01A Talk on each).</summary>
        ReleaseTrust,
        /// <summary><c>/homepoint</c>: a dead character returns to its home point (C2S 0x01A HomepointMenu 0). Not a retail command.</summary>
        HomePoint,
        /// <summary><c>/acceptraise [decline]</c>: answers a Raise offer (C2S 0x01A RaiseMenu); <see cref="ChatCommandResult.ActionParam"/> is the <see cref="ReviveMenuAnswer"/>. Not a retail command.</summary>
        RaiseAnswer,
        /// <summary><c>/accepttractor [decline]</c>: answers a Tractor offer (C2S 0x01A TractorMenu); <see cref="ChatCommandResult.ActionParam"/> is the <see cref="ReviveMenuAnswer"/>. Not a retail command.</summary>
        TractorAnswer,
        Emote,
        InspectPos,
        InspectTargetInfo,
        InspectNearby,
        InspectVitals,
        SetTarget,
        ToggleLockOn,
        /// <summary>Talking to the targeted NPC (Confirm on it).</summary>
        Talk,
        /// <summary>Examining a target (<c>/check</c>, the command menu's Check): C2S 0x0DD.</summary>
        Check,
        SyntheticMoveTo,
        CollisionToggle,
        /// <summary><c>/anchor [on|off]</c>: ignore knockback, unless the server forbids it.</summary>
        AnchorToggle,
        /// <summary><c>/actionfreeze [actions|engage|all] [on|off]</c>: keep, ignore or toggle the action freezes (#511), unless the server forbids ignoring them.</summary>
        ActionFreezeToggle,
        UiLayout,
        /// <summary><c>/stockui [hide|show &lt;element&gt;...] | reset</c>: hides stock HUD elements at run time (#29); client only.</summary>
        StockUiVisibility,
        /// <summary><c>/perf [off|fps|full|next]</c>: the viewport's performance overlay (#30); client only.</summary>
        PerformanceOverlay,
        /// <summary><c>/lockstyle [on|off]</c>: queries, enables or disables the style lock (C2S 0x053).</summary>
        Lockstyle,
        /// <summary><c>/lockstyleset [n [echo]]</c>: without a set number enables the style lock, with one locks it to that equipment set (C2S 0x053, #92).</summary>
        LockstyleSet,
        /// <summary><c>/equipset &lt;n&gt;</c>: equips an equipment set (C2S 0x051, #92).</summary>
        Equipset,
        /// <summary><c>/item "&lt;name&gt;" &lt;target&gt;</c>: uses an item (C2S 0x037, #351).</summary>
        ItemUse,
        /// <summary><c>/equip &lt;slot&gt; ["&lt;name&gt;"]</c>: equips an item, or without a name removes the slot's (C2S 0x050, #352).</summary>
        Equip,
        /// <summary><c>/servmes</c>: shows the server message again (C2S 0x04B, answered with S2C 0x04D).</summary>
        ServerMessage,

        /// <summary>Debug: <c>/playsound &lt;id&gt; | stop</c> plays a sound effect by id on the client (not sent to the server).</summary>
        DebugPlaySound,

        /// <summary>Debug: <c>/playmusic &lt;n&gt; | stop</c> plays a music track on the client (not sent to the server).</summary>
        DebugPlayMusic,

        /// <summary>Debug: <c>/playroutine &lt;name&gt;</c> plays a motion routine of the character's model on the client (not sent to the server).</summary>
        DebugPlayRoutine,
        /// <summary><c>/reloaddats</c>: re-indexes the VFS packs and reads every DAT again (client only, #374).</summary>
        ReloadDats,
        /// <summary><c>/lot [slot]</c>: lots on a treasure pool item (C2S 0x041); without a slot, on every item not yet entered.</summary>
        TreasureLot,
        /// <summary><c>/pass [slot]</c>: passes on a treasure pool item (C2S 0x042); without a slot, on every item not yet entered.</summary>
        TreasurePass,
        /// <summary><c>/synth &lt;crystal slot&gt; &lt;slot&gt; [slot...]</c>: synthesizes with inventory slots (C2S 0x096). A GordianXI extension until the synthesis menu exists.</summary>
        Synthesize,
        /// <summary><c>/guild buylist|selllist|buy &lt;item id&gt; [n]|sell &lt;slot&gt; [n]</c>: guild shop requests (C2S 0x0AA-0x0AD). A GordianXI extension until the guild shop window exists.</summary>
        GuildShop,
        /// <summary><c>/heal [on|off]</c>: rests (C2S 0x0E8); <see cref="ChatCommandResult.Rest"/> is the mode.</summary>
        Heal,
        /// <summary><c>/sit [on|off]</c>: sits down or stands up (C2S 0x0EA); <see cref="ChatCommandResult.Rest"/> is the mode.</summary>
        Sit,
        /// <summary><c>/sitchair [n] [on|off]</c>: sits in chair <see cref="ChatCommandResult.ActionParam"/> (C2S 0x113).</summary>
        SitChair,
        /// <summary><c>/random</c>: rolls the dice (C2S 0x0A2).</summary>
        Random,
        /// <summary><c>/nominate</c> / <c>/propose</c>: makes a proposal (C2S 0x0A0); <see cref="ChatCommandResult.Message"/> is the text and <see cref="ChatCommandResult.ActionParam"/> the <see cref="ProposalKind"/>.</summary>
        Propose,
        /// <summary><c>/vote &lt;n&gt; [proposer]</c>: votes in a proposal (C2S 0x0A1); <see cref="ChatCommandResult.ActionParam"/> is the option.</summary>
        Vote,
        /// <summary><c>/widescan</c>: asks for the wide scan list (C2S 0x0F4).</summary>
        WideScan,
        /// <summary><c>/track [target|off]</c>: tracks an entity of the wide scan (C2S 0x0F5) or stops (0x0F6).</summary>
        TrackTarget,
        /// <summary><c>/conquest</c> (<c>/cq</c>): requests the conquest overview (C2S 0x05A, answered by S2C 0x05E).</summary>
        ConquestRequest,
        /// <summary><c>/sea [all] [name] [job] [level] [party]</c>: searches players on the search server; <see cref="ChatCommandResult.Message"/> is the arguments (including a leading <c>all</c>).</summary>
        PlayerSearch,
        /// <summary><c>/itemsearch &lt;name&gt;</c>: asks the server which containers hold an item (C2S 0x02C); <see cref="ChatCommandResult.Message"/> is the item name.</summary>
        ItemSearch,
        /// <summary><c>/blacklist [add|delete|list] [name]</c> (C2S 0x03C / 0x03D); <see cref="ChatCommandResult.Message"/> is the arguments.</summary>
        Blacklist,
        /// <summary><c>/jobmasterdisp on|off</c>: shows or hides the job mastery mark (C2S 0x11B); <see cref="ChatCommandResult.Rest"/> is the mode.</summary>
        JobMasterDisplay,
        /// <summary>
        /// <c>/mentor [on|off]</c>: turns the mentor icon on or off (C2S 0x0DC <c>MentorFlg</c>); no mode toggles it.
        /// <see cref="ChatCommandResult.Rest"/> is the mode. The command and its subcommands are the retail client's own
        /// (its help text in <c>ROM/119/65.DAT</c>); the flag from XiPackets world/client/0x00DC.
        /// </summary>
        Mentor,
        /// <summary><c>/logout [on|off]</c>: asks to log out to the character select screen (C2S 0x0E7 kind 1); <see cref="ChatCommandResult.Rest"/> is the mode.</summary>
        Logout,
        /// <summary><c>/shutdown [on|off]</c>: asks to shut down (C2S 0x0E7 kind 3); <see cref="ChatCommandResult.Rest"/> is the mode.</summary>
        Shutdown,
        /// <summary><c>/screenshot [hide] [name]</c>: saves the next frame to a PNG; <see cref="ChatCommandResult.ActionParam"/> is 1 to hide the UI, <see cref="ChatCommandResult.Message"/> holds the name.</summary>
        Screenshot,
        /// <summary><c>/macro book &lt;1-40&gt;</c> / <c>/macro set &lt;1-10&gt;</c>: changes the current macro book or set (#339, #362); <see cref="ChatCommandResult.Message"/> is the arguments.</summary>
        Macro,
        /// <summary><c>/wait [n]</c>: a macro's pause (the macro runner takes it); typed, it does nothing.</summary>
        Wait,
        /// <summary><c>/recast "&lt;name&gt;"</c>: shows a spell's or ability's recast (#362); <see cref="ChatCommandResult.Message"/> is the name.</summary>
        Recast,
        /// <summary><c>/targetnpc</c>: targets the closest NPC (#362).</summary>
        TargetNpc,
        /// <summary><c>/targetbnpc</c>: targets the closest enemy (#362).</summary>
        TargetBattleNpc,
        /// <summary><c>/lastsynth</c>: repeats the last synthesis with the same items (#362).</summary>
        LastSynth,
        /// <summary><c>/acmd &lt;add|leave|breakup|kick|leader&gt; [name]</c>: alliance commands (#362); <see cref="ChatCommandResult.Message"/> is the arguments.</summary>
        AllianceCommand,
        DiscoverCommands,
        DiscoverGmCommands,
        LocalEcho,
        LocalNotice,
        ServerCommand,
        Unrecognized,
        /// <summary><c>/coords [on|off]</c>: the viewport's position overlay (your X, height, Y and the distance to your target); client only.</summary>
        PositionOverlay,
        /// <summary>
        /// <c>/capture ...</c>: the cutscene capture mode's controls (docs/events/capture-mode.md); client only, and only while
        /// the client runs with <c>--capture</c> (otherwise not recognized). <see cref="ChatCommandResult.Message"/> is the arguments.
        /// </summary>
        CaptureControl,
        /// <summary><c>/campose look|fov|off|get ...</c>: holds the viewport camera at an exact eye, aim and field of view (#766); client only, <see cref="ChatCommandResult.Message"/> is the arguments.</summary>
        CameraPose,
        /// <summary>
        /// <c>/anon [on|off]</c>: hides the player from all searches except name searches and shows their name in blue (C2S
        /// 0x0DC <c>AnonymityFlg</c>, #802); no mode toggles it. <see cref="ChatCommandResult.Rest"/> is the mode. The command and its subcommands are the
        /// retail client's own (its help text in <c>ROM/119/65.DAT</c>); the flag from XiPackets world/client/0x00DC.
        /// </summary>
        Anonymity,
        /// <summary>
        /// A line the retail client refuses itself (#1064, #1045): a missing or wrong argument. The log echoes the typed line as
        /// "&gt;&gt; /tell" and prints "...A command error occurred.", both white, and nothing is sent (<c>PlayerActionResult.CommandError</c>).
        /// <see cref="ChatCommandResult.Message"/>, when set, is a line retail prints before the echo.
        /// </summary>
        CommandError,
        /// <summary>
        /// A line of a command the retail client knows that it takes and does nothing with, printing nothing (#1064): <c>/kick</c>
        /// with no name, <c>/pcmd foo</c>. Handled as <see cref="Unrecognized"/> is; kept apart so a known verb is not reported unknown.
        /// </summary>
        Ignored,
        /// <summary><c>/autotarget [on|off]</c>: the Config's "Auto-target during battle" (#1062); <see cref="ChatCommandResult.Rest"/> is the mode, <see cref="RestMode.Toggle"/> for none, which shows the setting.</summary>
        AutoTarget,
        /// <summary>
        /// <c>/invite [on|off]</c>: retail's Seek Party flag (C2S 0x0DC <c>InviteFlg</c>), no mode toggling it, and nothing printed;
        /// any other word does nothing (retail on local LSB with a packet log, 2026-12-11, #1064). A party invite is
        /// <c>/pcmd add &lt;name&gt;</c>. <see cref="ChatCommandResult.Rest"/> is the mode.
        /// </summary>
        SeekParty,
        /// <summary><c>/clock</c>: prints the Vana'diel and Earth date and time and the moon phase (#1062); any argument is ignored.</summary>
        Clock
    }

    public sealed class ChatCommandResult
    {
        public ChatCommandResultKind Kind { get; init; }
        public ChatSendKind SpeechKind { get; init; }
        public string Recipient { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public uint TargetServerId { get; init; }
        public ushort TargetIndex { get; init; }
        public string TargetName { get; init; } = string.Empty;
        public ushort ActionParam { get; init; }
        /// <summary>The mode of <c>/heal</c>, <c>/sit</c> and <c>/sitchair</c>: toggle, on or off.</summary>
        public RestMode Rest { get; init; }
        public EmoteId Emote { get; init; }
        /// <summary>How an emote command plays: its trailing <c>motion</c>, <c>text</c> or <c>both</c> word (default both).</summary>
        public EmoteMode Mode { get; init; }
        public float MoveX { get; init; }
        public float MoveY { get; init; }
        public float MoveZ { get; init; }
        public float ParamFloat { get; init; }
    }

    /// <summary>
    /// Evaluates and parses chat input strings, routing client slash commands,
    /// party commands, speech channel switches, local echoes, and server !commands.
    /// </summary>
    public static class ChatCommandRouter
    {
        /// <summary>
        /// Parses the raw user input text and determines the appropriate action.
        /// </summary>
        /// <param name="input">The raw text entered by the user.</param>
        /// <param name="defaultSpeechKind">The default speech channel if no slash command is used.</param>
        /// <param name="world">Active WorldState to look up entities for targeted commands (e.g. /pcmd add, /check).</param>
        public static ChatCommandResult Parse(string input, ChatSendKind defaultSpeechKind = ChatSendKind.Say, WorldState? world = null)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return new ChatCommandResult { Kind = ChatCommandResultKind.LocalNotice, Message = "Message is empty." };
            }

            string trimmed = input.Trim();

            // 1. Check for server !commands (e.g. !pos, !zone, !heal)
            if (trimmed.StartsWith('!'))
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.ServerCommand,
                    SpeechKind = ChatSendKind.Say,
                    // Sent as typed: !pos takes the server's order (x, height, y), as the readouts print it (#496).
                    Message = trimmed
                };
            }

            // 2. Check for slash /commands
            if (trimmed.StartsWith('/'))
            {
                int firstSpace = trimmed.IndexOf(' ');
                string verb = (firstSpace >= 0 ? trimmed.Substring(1, firstSpace - 1) : trimmed.Substring(1)).ToLowerInvariant();
                string args = firstSpace >= 0 ? trimmed.Substring(firstSpace + 1).Trim() : string.Empty;

                return verb switch
                {
                    // Speech / Chat channels
                    "t" or "tell" or "w" => ParseTell(args),
                    "s" or "say" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Say, Message = args },
                    "p" or "party" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Party, Message = args },
                    "sh" or "shout" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Shout, Message = args },
                    "y" or "yell" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Yell, Message = args },
                    "l" or "l1" or "linkshell" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Linkshell1, Message = args },
                    "l2" or "linkshell2" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Linkshell2, Message = args },
                    "u" or "unity" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Unity, Message = args },
                    "assistj" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.AssistJ, Message = args },
                    "assiste" => new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.AssistE, Message = args },
                    "echo" => new ChatCommandResult { Kind = ChatCommandResultKind.LocalEcho, Message = args },

                    // Party commands
                    "join" or "accept" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyAccept },
                    "decline" or "refuse" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyDecline },
                    "leave" or "break" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyLeave },
                    "disband" or "breakup" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyDisband },
                    "invite" => TryParseRestMode(args.Trim(), out var seekMode)
                        ? new ChatCommandResult { Kind = ChatCommandResultKind.SeekParty, Rest = seekMode }
                        : Ignored(), // retail's /invite Name sends nothing and prints nothing (#1064)
                    "kick" => ParseKick(args, world),
                    "pcmd" => ParsePartyCmd(args, world),

                    // Combat & Action commands
                    "a" or "attack" => ParseCombatTargetCommand(ChatCommandResultKind.CombatAttack, args, world),
                    "aoff" or "attackoff" or "disengage" => new ChatCommandResult { Kind = ChatCommandResultKind.CombatAttackOff },
                    "check" => ParseCombatTargetCommand(ChatCommandResultKind.Check, args, world),
                    "lockon" => new ChatCommandResult { Kind = ChatCommandResultKind.ToggleLockOn, Message = args },
                    "ma" or "magic" or "cast" => ParseCombatActionCommand(ChatCommandResultKind.CombatCast, args, world),
                    "ws" or "weaponskill" => ParseCombatActionCommand(ChatCommandResultKind.CombatWeaponskill, args, world),
                    "ja" or "jobability" => ParseCombatActionCommand(ChatCommandResultKind.CombatJobAbility, args, world),
                    // Pet commands, blood pacts and Ready moves are job abilities to the server (C2S 0x01A kind 9).
                    "pet" => ParseCombatActionCommand(ChatCommandResultKind.CombatJobAbility, args, world),
                    "ra" or "shoot" => ParseCombatTargetCommand(ChatCommandResultKind.CombatRanged, args, world),
                    "as" or "assist" => ParseCombatTargetCommand(ChatCommandResultKind.CombatAssist, args, world),
                    "cancel" => ParseBuffCancel(args),
                    "jump" => new ChatCommandResult { Kind = ChatCommandResultKind.CombatJump },
                    "fish" => new ChatCommandResult { Kind = ChatCommandResultKind.Fish },
                    "sprint" => new ChatCommandResult { Kind = ChatCommandResultKind.Sprint },
                    "dig" => new ChatCommandResult { Kind = ChatCommandResultKind.ChocoboDig },
                    "mount" => new ChatCommandResult { Kind = ChatCommandResultKind.Mount, Message = args.Trim() },
                    "dismount" => new ChatCommandResult { Kind = ChatCommandResultKind.Dismount },
                    "blockaid" => ParseBlockaid(args),
                    // Retail's /help calls for help, whatever follows it (retail on local LSB, 2026-12-11, #1064).
                    "help" or "callforhelp" or "cfh" => new ChatCommandResult { Kind = ChatCommandResultKind.CallForHelp },
                    "monsterskill" or "ms" => ParseMonsterSkill(args, world),
                    "homepoint" => new ChatCommandResult { Kind = ChatCommandResultKind.HomePoint },
                    "acceptraise" => ParseReviveAnswer(ChatCommandResultKind.RaiseAnswer, "acceptraise", args),
                    "accepttractor" => ParseReviveAnswer(ChatCommandResultKind.TractorAnswer, "accepttractor", args),
                    "refa" or "returnfaith" or "retr" or "returntrust" => new ChatCommandResult { Kind = ChatCommandResultKind.ReleaseTrust, Message = args },
                    "emote" or "em" => ParseEmote(args),
                    "jobemote" => ParseJobEmote(args, world),
                    "bell" => ParseBell(args, world),

                    // Standard Emotes
                    _ when TryGetEmote(verb, out EmoteId emote, out ushort emoteParam) => ParseEmoteDirect(emote, emoteParam, args, world),

                    // Inspection & Telemetry
                    "pos" or "where" or "loc" => new ChatCommandResult { Kind = ChatCommandResultKind.InspectPos },
                    "targetinfo" or "ti" => new ChatCommandResult { Kind = ChatCommandResultKind.InspectTargetInfo },
                    "nearby" or "scan" or "entities" => ParseNearbyCommand(args),
                    "vitals" or "hp" or "stats" => new ChatCommandResult { Kind = ChatCommandResultKind.InspectVitals },

                    // Targeting
                    "ta" or "target" => ParseTargetCommand(args, world),

                    // Synthetic Locomotion (Policy-Gated)
                    "moveto" or "goto" => ParseMoveToCommand(args),
                    "collision" or "col" or "noclip" => new ChatCommandResult { Kind = ChatCommandResultKind.CollisionToggle, Message = args },
                    "anchor" => new ChatCommandResult { Kind = ChatCommandResultKind.AnchorToggle, Message = args },
                    "actionfreeze" or "freeze" => new ChatCommandResult { Kind = ChatCommandResultKind.ActionFreezeToggle, Message = args },

                    // Resting, sitting, dice, votes and wide scan
                    "heal" => ParseRest(ChatCommandResultKind.Heal, args),
                    "sit" => ParseRest(ChatCommandResultKind.Sit, args),
                    "sitchair" => ParseSitChair(args),
                    "logout" => ParseRest(ChatCommandResultKind.Logout, args),
                    "shutdown" => ParseRest(ChatCommandResultKind.Shutdown, args),
                    "screenshot" => ParseScreenshot(args),
                    "random" or "rand" => new ChatCommandResult { Kind = ChatCommandResultKind.Random, Message = args },
                    "nominate" or "propose" => ParsePropose(args, defaultSpeechKind),
                    "vote" => ParseVote(args),
                    "widescan" or "wide" => new ChatCommandResult { Kind = ChatCommandResultKind.WideScan },
                    "track" => new ChatCommandResult { Kind = ChatCommandResultKind.TrackTarget, Message = args },
                    "conquest" or "cq" => new ChatCommandResult { Kind = ChatCommandResultKind.ConquestRequest },
                    "sea" or "search" => new ChatCommandResult { Kind = ChatCommandResultKind.PlayerSearch, Message = args },
                    "itemsearch" => new ChatCommandResult { Kind = ChatCommandResultKind.ItemSearch, Message = args },
                    "blacklist" => new ChatCommandResult { Kind = ChatCommandResultKind.Blacklist, Message = args },
                    "untrack" => new ChatCommandResult { Kind = ChatCommandResultKind.TrackTarget, Message = "off" },
                    "jobmasterdisp" => ParseJobMasterDisplay(args),
                    "mentor" => TryParseRestMode(args.Trim(), out var mentorMode)
                        ? new ChatCommandResult { Kind = ChatCommandResultKind.Mentor, Rest = mentorMode }
                        : Ignored(), // retail prints nothing for /mentor foo (#1064)
                    "anon" => TryParseRestMode(args.Trim(), out var anonMode)
                        ? new ChatCommandResult { Kind = ChatCommandResultKind.Anonymity, Rest = anonMode }
                        : Ignored(), // retail prints nothing for /anon foo (#1064)
                    "autotarget" => TryParseRestMode(args.Trim(), out var autoTargetMode)
                        ? new ChatCommandResult { Kind = ChatCommandResultKind.AutoTarget, Rest = autoTargetMode }
                        : CommandError(),
                    "clock" => new ChatCommandResult { Kind = ChatCommandResultKind.Clock },

                    // Macros and their commands (#339, #362)
                    "macro" => new ChatCommandResult { Kind = ChatCommandResultKind.Macro, Message = args },
                    "wait" => new ChatCommandResult { Kind = ChatCommandResultKind.Wait, Message = args },
                    "recast" => new ChatCommandResult { Kind = ChatCommandResultKind.Recast, Message = args.Trim().Trim('"').Trim() },
                    "targetnpc" => new ChatCommandResult { Kind = ChatCommandResultKind.TargetNpc },
                    "targetbnpc" => new ChatCommandResult { Kind = ChatCommandResultKind.TargetBattleNpc },
                    "lastsynth" => new ChatCommandResult { Kind = ChatCommandResultKind.LastSynth },
                    "acmd" => new ChatCommandResult { Kind = ChatCommandResultKind.AllianceCommand, Message = args },

                    // Treasure pool
                    "lot" => new ChatCommandResult { Kind = ChatCommandResultKind.TreasureLot, Message = args },
                    "pass" => new ChatCommandResult { Kind = ChatCommandResultKind.TreasurePass, Message = args },

                    // Crafting and guild shops
                    "synth" or "synthesize" => new ChatCommandResult { Kind = ChatCommandResultKind.Synthesize, Message = args },
                    "guild" => new ChatCommandResult { Kind = ChatCommandResultKind.GuildShop, Message = args },

                    // Stock UI layout
                    "uilayout" or "uil" => new ChatCommandResult { Kind = ChatCommandResultKind.UiLayout, Message = args },
                    "stockui" => new ChatCommandResult { Kind = ChatCommandResultKind.StockUiVisibility, Message = args },
                    "perf" => new ChatCommandResult { Kind = ChatCommandResultKind.PerformanceOverlay, Message = args },
                    "coords" => new ChatCommandResult { Kind = ChatCommandResultKind.PositionOverlay, Message = args },
                    "capture" => new ChatCommandResult { Kind = ChatCommandResultKind.CaptureControl, Message = args },
                    "campose" => new ChatCommandResult { Kind = ChatCommandResultKind.CameraPose, Message = args },

                    // Equipment appearance
                    "lockstyle" => new ChatCommandResult { Kind = ChatCommandResultKind.Lockstyle, Message = args },
                    "lockstyleset" => new ChatCommandResult { Kind = ChatCommandResultKind.LockstyleSet, Message = args },
                    "equipset" => new ChatCommandResult { Kind = ChatCommandResultKind.Equipset, Message = args },

                    // Items and equipment (#351, #352)
                    "item" => new ChatCommandResult { Kind = ChatCommandResultKind.ItemUse, Message = args },
                    "equip" or "eq" => new ChatCommandResult { Kind = ChatCommandResultKind.Equip, Message = args },

                    // Server message
                    "servmes" => new ChatCommandResult { Kind = ChatCommandResultKind.ServerMessage, Message = args },

                    // Debug audio (client only)
                    "playsound" => new ChatCommandResult { Kind = ChatCommandResultKind.DebugPlaySound, Message = args },
                    "playmusic" => new ChatCommandResult { Kind = ChatCommandResultKind.DebugPlayMusic, Message = args },
                    "playroutine" => new ChatCommandResult { Kind = ChatCommandResultKind.DebugPlayRoutine, Message = args },

                    // Resources (client only)
                    "reloaddats" or "reloaddat" => new ChatCommandResult { Kind = ChatCommandResultKind.ReloadDats, Message = args },

                    // Command Discovery & Help
                    "commands" or "cmds" or "?" => args.Equals("gm", StringComparison.OrdinalIgnoreCase)
                        ? new ChatCommandResult { Kind = ChatCommandResultKind.DiscoverGmCommands, Message = string.Empty }
                        : new ChatCommandResult { Kind = ChatCommandResultKind.DiscoverCommands, Message = args },
                    "gmhelp" or "gmcommands" or "gmcmds" => new ChatCommandResult { Kind = ChatCommandResultKind.DiscoverGmCommands, Message = args },

                    // Retail prints nothing for a command it does not know (#1064).
                    _ => new ChatCommandResult { Kind = ChatCommandResultKind.Unrecognized }
                };
            }

            // 3. Standard speech (no command prefix)
            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.SendChat,
                SpeechKind = defaultSpeechKind,
                Message = trimmed
            };
        }

        private static bool TryParseRestMode(string word, out RestMode mode)
        {
            switch (word.ToLowerInvariant())
            {
                case "": mode = RestMode.Toggle; return true;
                case "on": mode = RestMode.On; return true;
                case "off": mode = RestMode.Off; return true;
                default: mode = RestMode.Toggle; return false;
            }
        }

        /// <summary>
        /// <c>/heal</c>, <c>/sit</c>, <c>/logout</c> and <c>/shutdown</c>: no argument toggles, <c>on</c> and <c>off</c> force the
        /// state. Retail ignores any other word after <c>/heal</c> and <c>/sit</c> and toggles (on local LSB, 2026-12-11, #1064);
        /// after <c>/logout</c> and <c>/shutdown</c> it is a command error here (PROVISIONAL: not tried on retail).
        /// </summary>
        private static ChatCommandResult ParseRest(ChatCommandResultKind kind, string args)
        {
            if (!TryParseRestMode(args.Trim(), out var mode) && kind is ChatCommandResultKind.Logout or ChatCommandResultKind.Shutdown)
            {
                return CommandError();
            }
            return new ChatCommandResult { Kind = kind, Rest = mode };
        }

        /// <summary>
        /// <c>/screenshot [hide] [name]</c>: the name may use letters, digits, <c>-</c>, <c>_</c> and <c>.</c> only, so it
        /// can't leave the screenshots folder; a trailing <c>.png</c> is dropped.
        /// </summary>
        private static ChatCommandResult ParseScreenshot(string args)
        {
            var usage = new ChatCommandResult { Kind = ChatCommandResultKind.LocalNotice, Message = "Usage: /screenshot [hide] [name]" };
            bool hide = false;
            string name = string.Empty;
            foreach (string part in args.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Equals("hide", StringComparison.OrdinalIgnoreCase) && !hide) hide = true;
                else if (name.Length == 0) name = part;
                else return usage;
            }
            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.StartsWith('.')) return usage;
            foreach (char c in name)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')) return usage;
            }
            return new ChatCommandResult { Kind = ChatCommandResultKind.Screenshot, ActionParam = (ushort)(hide ? 1 : 0), Message = name };
        }

        /// <summary><c>/jobmasterdisp [on|off]</c>: without a mode it toggles, as retail's does (#1063).</summary>
        private static ChatCommandResult ParseJobMasterDisplay(string args)
        {
            if (!TryParseRestMode(args.Trim(), out var mode))
            {
                return new ChatCommandResult { Kind = ChatCommandResultKind.LocalNotice, Message = "Usage: /jobmasterdisp [on|off]" };
            }
            return new ChatCommandResult { Kind = ChatCommandResultKind.JobMasterDisplay, Rest = mode };
        }

        /// <summary><c>/sitchair [n] [on|off]</c>: chair 0 (the default) is the plain chair, 1 to 20 the unlockable ones.</summary>
        private static ChatCommandResult ParseSitChair(string args)
        {
            ushort chair = 0;
            var mode = RestMode.Toggle;
            foreach (string part in args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (ushort.TryParse(part, out ushort number) && number <= 20) chair = number;
                else if (TryParseRestMode(part, out var parsed) && parsed != RestMode.Toggle) mode = parsed;
                // Retail ignores any other word: /sitchair foo and /sitchair 99 sat in the plain chair, printing nothing (#1064).
            }
            return new ChatCommandResult { Kind = ChatCommandResultKind.SitChair, ActionParam = chair, Rest = mode };
        }

        /// <summary>
        /// <c>/nominate [say|party|shout|linkshell|linkshell2] "question" "option 1" "option 2" ...</c>: a leading scope word
        /// picks the channel; without one the current chat mode is used. No text cancels your own live proposal.
        /// </summary>
        private static ChatCommandResult ParsePropose(string args, ChatSendKind defaultSpeechKind)
        {
            var kind = defaultSpeechKind switch
            {
                ChatSendKind.Party => ProposalKind.Party,
                ChatSendKind.Shout or ChatSendKind.Yell => ProposalKind.Shout,
                ChatSendKind.Linkshell1 => ProposalKind.Linkshell1,
                ChatSendKind.Linkshell2 => ProposalKind.Linkshell2,
                _ => ProposalKind.Say
            };

            string text = args;
            int space = args.IndexOf(' ');
            string first = (space >= 0 ? args[..space] : args).ToLowerInvariant();
            ProposalKind? scope = first switch
            {
                "say" or "s" => ProposalKind.Say,
                "party" or "p" => ProposalKind.Party,
                "shout" or "sh" => ProposalKind.Shout,
                "linkshell" or "l" or "l1" or "ls" or "ls1" => ProposalKind.Linkshell1,
                "linkshell2" or "l2" or "ls2" => ProposalKind.Linkshell2,
                _ => null
            };
            if (scope.HasValue)
            {
                kind = scope.Value;
                text = space >= 0 ? args[(space + 1)..].Trim() : string.Empty;
            }

            return new ChatCommandResult { Kind = ChatCommandResultKind.Propose, ActionParam = (ushort)kind, Message = text };
        }

        /// <summary><c>/vote &lt;option 1-8&gt; [proposer]</c>; without a proposer the last one seen is used.</summary>
        private static ChatCommandResult ParseVote(string args)
        {
            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || !byte.TryParse(parts[0], out byte option) || option is < 1 or > 8)
            {
                return CommandError(); // retail: /vote 9 (#1064)
            }
            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.Vote,
                ActionParam = option,
                TargetName = parts.Length > 1 ? parts[1] : string.Empty
            };
        }

        /// <summary><c>/tell &lt;player&gt; &lt;message&gt;</c>; without a name or a message, retail's command error (#1064).</summary>
        private static ChatCommandResult ParseTell(string args)
        {
            int spaceIdx = args.IndexOf(' ');
            if (spaceIdx < 0) return CommandError();

            string recipient = args.Substring(0, spaceIdx).Trim();
            string message = args.Substring(spaceIdx + 1).Trim();
            if (string.IsNullOrWhiteSpace(recipient) || string.IsNullOrWhiteSpace(message)) return CommandError();

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.SendTell,
                Recipient = recipient,
                Message = message
            };
        }

        private static ChatCommandResult ParseInvite(string name, WorldState? world)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Ignored(); // PROVISIONAL: /pcmd add alone not tried on retail; nothing, as /kick alone (#1064)
            }

            string targetName = name.Trim();
            if (world != null && world.TryGetByName(targetName, out var entity) && entity != null)
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.PartyInvite,
                    TargetServerId = entity.ServerId,
                    TargetIndex = entity.TargetIndex,
                    TargetName = entity.Name
                };
            }

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.PartyInvite,
                TargetServerId = 0,
                TargetIndex = 0,
                TargetName = targetName
            };
        }

        private static ChatCommandResult ParseKick(string name, WorldState? world)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return Ignored(); // retail prints nothing for /kick alone (#1064)
            }

            string targetName = name.Trim();
            if (world != null && world.TryGetByName(targetName, out var entity) && entity != null)
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.PartyKick,
                    TargetServerId = entity.ServerId,
                    TargetIndex = entity.TargetIndex,
                    TargetName = entity.Name
                };
            }

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.PartyKick,
                TargetServerId = 0,
                TargetIndex = 0,
                TargetName = targetName
            };
        }

        private static ChatCommandResult ParsePartyCmd(string args, WorldState? world)
        {
            if (string.IsNullOrWhiteSpace(args))
            {
                return Ignored(); // retail prints nothing for /pcmd alone (#1064)
            }

            int spaceIdx = args.IndexOf(' ');
            string subVerb = (spaceIdx >= 0 ? args.Substring(0, spaceIdx) : args).ToLowerInvariant();
            string subArgs = spaceIdx >= 0 ? args.Substring(spaceIdx + 1).Trim() : string.Empty;

            return subVerb switch
            {
                "add" or "invite" => ParseInvite(subArgs, world),
                "accept" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyAccept },
                "decline" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyDecline },
                "leave" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyLeave },
                "breakup" or "disband" => new ChatCommandResult { Kind = ChatCommandResultKind.PartyDisband },
                "kick" => ParseKick(subArgs, world),
                "leader" => subArgs.Length == 0
                    // Retail: "Spelling of name is incorrect.", then the command error (local LSB, 2026-12-11, #1064).
                    ? new ChatCommandResult { Kind = ChatCommandResultKind.CommandError, Message = NameMisspeltText }
                    : new ChatCommandResult { Kind = ChatCommandResultKind.PartyLeader, TargetName = subArgs.Trim('"') },
                _ => Ignored() // retail prints nothing for /pcmd foo (#1064)
            };
        }

        /// <summary>
        /// A command that takes a target: a placeholder or a name, looked up here. A name nobody here has is retail's command
        /// error for <c>/check</c>, and nothing at all for <c>/attack</c> and <c>/assist</c> (retail on local LSB, 2026-12-11, #1064).
        /// </summary>
        private static ChatCommandResult ParseCombatTargetCommand(ChatCommandResultKind kind, string args, WorldState? world)
        {
            string targetName = args.Trim();
            bool placeholder = targetName.StartsWith('<') && targetName.EndsWith('>');
            if (placeholder)
            {
                targetName = targetName.Substring(1, targetName.Length - 2).Trim();
            }

            if (!string.IsNullOrWhiteSpace(targetName) && targetName != "t" && world != null)
            {
                if (world.TryGetByName(targetName, out var entity) && entity != null)
                {
                    return new ChatCommandResult
                    {
                        Kind = kind,
                        TargetServerId = entity.ServerId,
                        TargetIndex = entity.TargetIndex,
                        TargetName = entity.Name
                    };
                }
                if (!placeholder)
                {
                    if (kind == ChatCommandResultKind.Check) return CommandError();
                    if (kind is ChatCommandResultKind.CombatAttack or ChatCommandResultKind.CombatAssist) return Ignored();
                }
            }

            return new ChatCommandResult
            {
                Kind = kind,
                TargetName = targetName
            };
        }

        private static ChatCommandResult ParseCombatActionCommand(ChatCommandResultKind kind, string args, WorldState? world)
        {
            // Nothing to use: retail's command error, which the action service gives (a weapon skill out of battle has its own
            // line there; #1064).
            if (string.IsNullOrWhiteSpace(args)) return new ChatCommandResult { Kind = kind };

            var (actionName, targetPart) = SplitActionArguments(args);

            ushort actionId = 0;
            _ = ushort.TryParse(actionName, out actionId);

            uint targetId = 0;
            ushort targetIndex = 0;
            string targetName = targetPart;

            // A target placeholder (<t>, <me>, <st>, <p1>, <bt> ...) is kept as typed, brackets and all, for the action
            // service to resolve; a plain name is looked up here.
            if (!string.IsNullOrWhiteSpace(targetName) && !IsTargetToken(targetName) && world != null)
            {
                if (world.TryGetByName(targetName, out var entity) && entity != null)
                {
                    targetId = entity.ServerId;
                    targetIndex = entity.TargetIndex;
                    targetName = entity.Name;
                }
            }

            return new ChatCommandResult
            {
                Kind = kind,
                Message = actionName,
                ActionParam = actionId,
                TargetServerId = targetId,
                TargetIndex = targetIndex,
                TargetName = targetName
            };
        }

        /// <summary>Whether a target argument is a placeholder in angle brackets (<c>&lt;t&gt;</c>, <c>&lt;me&gt;</c>, <c>&lt;st&gt;</c> ...).</summary>
        public static bool IsTargetToken(string target) =>
            target.Length > 2 && target[0] == '<' && target[^1] == '>';

        /// <summary>
        /// Splits the arguments of <c>/ma</c>, <c>/ja</c> and <c>/ws</c> into the action's name and its target, as retail
        /// takes them: a quoted name (<c>"Cure IV" &lt;t&gt;</c>), an unquoted name followed by a placeholder
        /// (<c>Cure IV &lt;t&gt;</c>), a numeric id followed by anything (<c>1 Goblin</c>), or an unquoted name alone, which
        /// keeps every word (<c>Cure IV</c>; the action service splits a trailing target name off when the whole text is
        /// not a known name, as in <c>Cure Goblin</c>).
        /// </summary>
        public static (string Name, string Target) SplitActionArguments(string args)
        {
            string trimmed = args.Trim();
            if (trimmed.StartsWith('"'))
            {
                int closingQuote = trimmed.IndexOf('"', 1);
                return closingQuote > 1
                    ? (trimmed.Substring(1, closingQuote - 1).Trim(), trimmed.Substring(closingQuote + 1).Trim())
                    : (trimmed.Trim('"').Trim(), string.Empty);
            }
            int lastSpace = trimmed.LastIndexOf(' ');
            if (lastSpace > 0 && IsTargetToken(trimmed[(lastSpace + 1)..]))
            {
                return (trimmed[..lastSpace].Trim(), trimmed[(lastSpace + 1)..]);
            }
            int firstSpace = trimmed.IndexOf(' ');
            if (firstSpace > 0 && ushort.TryParse(trimmed[..firstSpace], out _))
            {
                return (trimmed[..firstSpace], trimmed[(firstSpace + 1)..].Trim());
            }
            return (trimmed, string.Empty);
        }

        /// <summary><c>/acceptraise</c> and <c>/accepttractor</c>: bare (or yes/accept) accepts; no/decline declines.</summary>
        private static ChatCommandResult ParseReviveAnswer(ChatCommandResultKind kind, string verb, string args)
        {
            ReviveMenuAnswer? answer = args.Trim().ToLowerInvariant() switch
            {
                "" or "yes" or "y" or "accept" => ReviveMenuAnswer.Accept,
                "no" or "n" or "decline" => ReviveMenuAnswer.Decline,
                _ => null
            };
            return answer is { } a
                ? new ChatCommandResult { Kind = kind, ActionParam = (ushort)a }
                : new ChatCommandResult { Kind = ChatCommandResultKind.LocalNotice, Message = $"Usage: /{verb} [decline]" };
        }

        private static ChatCommandResult ParseBlockaid(string args)
        {
            BlockaidMode? mode = args.Trim().ToLowerInvariant() switch
            {
                "" or "toggle" => BlockaidMode.Toggle,
                "on" => BlockaidMode.Enable,
                "off" => BlockaidMode.Disable,
                _ => null
            };
            return mode is { } m
                ? new ChatCommandResult { Kind = ChatCommandResultKind.Blockaid, ActionParam = (ushort)m }
                : new ChatCommandResult { Kind = ChatCommandResultKind.Blockaid, ActionParam = (ushort)BlockaidMode.Toggle }; // retail takes /blockaid foo as /blockaid (#1064)
        }

        private static ChatCommandResult ParseMonsterSkill(string args, WorldState? world)
        {
            string trimmed = args.Trim();
            int space = trimmed.IndexOf(' ');
            string idPart = space >= 0 ? trimmed.Substring(0, space) : trimmed;
            if (!ushort.TryParse(idPart, out ushort skillId))
            {
                return CommandError();
            }

            var target = ParseCombatTargetCommand(ChatCommandResultKind.MonsterSkill, space >= 0 ? trimmed.Substring(space + 1) : string.Empty, world);
            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.MonsterSkill,
                ActionParam = skillId,
                TargetServerId = target.TargetServerId,
                TargetIndex = target.TargetIndex,
                TargetName = target.TargetName
            };
        }

        private static ChatCommandResult ParseBuffCancel(string args)
        {
            // Retail prints nothing for /cancel alone or with a word it does not take (#1064).
            if (string.IsNullOrWhiteSpace(args) || !ushort.TryParse(args.Trim(), out ushort buffId)) return Ignored();

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.CombatBuffCancel,
                ActionParam = buffId
            };
        }

        /// <summary>
        /// <c>/em &lt;text&gt;</c> and <c>/emote &lt;text&gt;</c>: a free-text emote, C2S 0x0B5 kind <see cref="ChatSendKind.Emote"/>.
        /// The text is sent as typed even when it names an emote: retail's <c>/emote wave</c> printed "Metronome wave"
        /// (retail packet log, 2026-12-10, #1019).
        /// </summary>
        private static ChatCommandResult ParseEmote(string args)
        {
            if (string.IsNullOrWhiteSpace(args)) return CommandError(); // retail: /emote alone (#1064)

            return new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = ChatSendKind.Emote, Message = args };
        }

        /// <summary>
        /// A line retail refuses with its command error (<see cref="ChatCommandResultKind.CommandError"/>): a missing or wrong
        /// argument, as <c>/tell</c> alone, <c>/emote</c> alone or <c>/vote 9</c> (retail on local LSB, 2026-12-11, #1064).
        /// **Beyond XiPackets:** retail printed "...A command error occurred." for <c>/jobemote</c> with no or an unknown job
        /// and for <c>/bell</c> with an unknown note (retail packet log, 2026-12-10).
        /// </summary>
        private static ChatCommandResult CommandError() => new ChatCommandResult { Kind = ChatCommandResultKind.CommandError };

        /// <summary>Retail's line before the command error of <c>/pcmd leader</c> and <c>/acmd leader</c> with no name (retail on local LSB, 2026-12-11, #1064).</summary>
        public const string NameMisspeltText = "Spelling of name is incorrect.";

        /// <summary>A line retail takes and does nothing with (<see cref="ChatCommandResultKind.Ignored"/>).</summary>
        private static ChatCommandResult Ignored() => new ChatCommandResult { Kind = ChatCommandResultKind.Ignored };

        /// <summary>
        /// Takes an emote command's trailing mode word (<c>motion</c>, <c>text</c> or <c>both</c>, any case) off its
        /// arguments; what is left is the note or job and the target. Retail sent <c>/wave motion</c> as emote 8 with mode
        /// byte 2 (retail packet log, 2026-12-10, #1019).
        /// </summary>
        private static string TakeEmoteMode(string args, out EmoteMode mode)
        {
            mode = EmoteMode.All;
            string trimmed = args.Trim();
            int lastSpace = trimmed.LastIndexOf(' ');
            string last = lastSpace >= 0 ? trimmed.Substring(lastSpace + 1) : trimmed;
            EmoteMode? found = last.ToLowerInvariant() switch
            {
                "motion" => EmoteMode.Motion,
                "text" => EmoteMode.Text,
                "both" => EmoteMode.All,
                _ => null
            };
            if (found == null) return trimmed;
            mode = found.Value;
            return lastSpace >= 0 ? trimmed.Substring(0, lastSpace).TrimEnd() : string.Empty;
        }

        /// <summary>Splits the first word (a note or a job) off an emote command's arguments.</summary>
        private static string TakeFirstWord(string args, out string rest)
        {
            int space = args.IndexOf(' ');
            rest = space >= 0 ? args.Substring(space + 1).Trim() : string.Empty;
            return space >= 0 ? args.Substring(0, space) : args;
        }

        /// <summary>
        /// <c>/jobemote &lt;job&gt; [target] [mode]</c>: emote <see cref="EmoteId.Job"/> with <c>Param</c> the job id + 30
        /// (<c>brd</c> → 40). Param values referenced from XiPackets
        /// (https://github.com/atom0s/XiPackets/tree/main/world/client/0x005D).
        /// </summary>
        private static ChatCommandResult ParseJobEmote(string args, WorldState? world)
        {
            string rest = TakeEmoteMode(args, out EmoteMode mode);
            string job = TakeFirstWord(rest, out string targetStr).ToLowerInvariant();
            if (!JobCodes.TryParse(job, out JobId jobId)) return CommandError();
            return ParseEmoteTarget(EmoteId.Job, (ushort)((int)jobId + 30), targetStr, mode, world);
        }

        /// <summary>
        /// <c>/bell [note] [target] [mode]</c>: emote <see cref="EmoteId.Bell"/> with <c>Param</c> the note, c4 (6) when none
        /// is given. Referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x005D), which
        /// gives c4 = 6. **Beyond XiPackets:** the rest of the table, c4-c5 = 6-13 and c3-b3 = 19-25, and that sharps and
        /// other octaves are a command error (retail packet log, 2026-12-10).
        /// </summary>
        private static ChatCommandResult ParseBell(string args, WorldState? world)
        {
            string rest = TakeEmoteMode(args, out EmoteMode mode);
            string note = TakeFirstWord(rest, out string targetStr).ToLowerInvariant();
            ushort? param = note switch
            {
                "" or "c4" => 6,
                "d4" => 7,
                "e4" => 8,
                "f4" => 9,
                "g4" => 10,
                "a4" => 11,
                "b4" => 12,
                "c5" => 13,
                "c3" => 19,
                "d3" => 20,
                "e3" => 21,
                "f3" => 22,
                "g3" => 23,
                "a3" => 24,
                "b3" => 25,
                _ => null
            };
            if (param == null) return CommandError();
            return ParseEmoteTarget(EmoteId.Bell, param.Value, targetStr, mode, world);
        }

        /// <summary>A standard emote command (<c>/wave [target] [mode]</c>).</summary>
        private static ChatCommandResult ParseEmoteDirect(EmoteId emote, ushort emoteParam, string args, WorldState? world)
        {
            string targetStr = TakeEmoteMode(args, out EmoteMode mode);
            return ParseEmoteTarget(emote, emoteParam, targetStr, mode, world);
        }

        private static ChatCommandResult ParseEmoteTarget(EmoteId emote, ushort emoteParam, string targetStr, EmoteMode mode, WorldState? world)
        {
            uint targetId = 0;
            ushort targetIndex = 0;
            string targetName = targetStr;

            if (targetName.StartsWith('<') && targetName.EndsWith('>'))
            {
                targetName = targetName.Substring(1, targetName.Length - 2).Trim();
            }

            if (!string.IsNullOrWhiteSpace(targetName) && targetName != "t" && world != null)
            {
                if (world.TryGetByName(targetName, out var entity) && entity != null)
                {
                    targetId = entity.ServerId;
                    targetIndex = entity.TargetIndex;
                    targetName = entity.Name;
                }
            }

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.Emote,
                Emote = emote,
                ActionParam = emoteParam,
                Mode = mode,
                TargetServerId = targetId,
                TargetIndex = targetIndex,
                TargetName = targetName
            };
        }

        /// <summary>
        /// The emote a command name plays (<c>/clap</c> → <see cref="EmoteId.Clap"/>) and the C2S 0x05D <c>Param</c> it is
        /// sent with: the emotes every character has and <c>/dance1</c>-<c>/dance4</c> (Param 2-5). <c>/bell</c> and
        /// <c>/jobemote</c> take a note or job and are parsed on their own; <c>/aim</c> is not routed yet. Param values
        /// referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x005D).
        /// </summary>
        private static bool TryGetEmote(string name, out EmoteId emote, out ushort param)
        {
            param = 0;
            EmoteId? found = name switch
            {
                "point" => EmoteId.Point,
                "bow" => EmoteId.Bow,
                "salute" => EmoteId.Salute,
                "kneel" => EmoteId.Kneel,
                "laugh" => EmoteId.Laugh,
                "cry" => EmoteId.Cry,
                "no" => EmoteId.No,
                "yes" => EmoteId.Yes,
                "wave" => EmoteId.Wave,
                "goodbye" or "farewell" => EmoteId.Goodbye,
                "welcome" => EmoteId.Welcome,
                "joy" => EmoteId.Joy,
                "cheer" => EmoteId.Cheer,
                "clap" => EmoteId.Clap,
                "praise" => EmoteId.Praise,
                "smile" => EmoteId.Smile,
                "poke" => EmoteId.Poke,
                "slap" => EmoteId.Slap,
                "stagger" => EmoteId.Stagger,
                "sigh" => EmoteId.Sigh,
                "comfort" => EmoteId.Comfort,
                "surprised" => EmoteId.Surprised,
                "amazed" => EmoteId.Amazed,
                "stare" => EmoteId.Stare,
                "blush" => EmoteId.Blush,
                "angry" => EmoteId.Angry,
                "disgusted" => EmoteId.Disgusted,
                "muted" => EmoteId.Muted,
                "doze" => EmoteId.Doze,
                "panic" => EmoteId.Panic,
                "grin" => EmoteId.Grin,
                "dance" => EmoteId.Dance,
                "think" => EmoteId.Think,
                "fume" => EmoteId.Fume,
                "doubt" => EmoteId.Doubt,
                "sulk" => EmoteId.Sulk,
                "psych" => EmoteId.Psych,
                "huh" => EmoteId.Huh,
                "shocked" => EmoteId.Shocked,
                "hurray" => EmoteId.Hurray,
                "toss" => EmoteId.Toss,
                "dance1" => EmoteId.Dance1,
                "dance2" => EmoteId.Dance2,
                "dance3" => EmoteId.Dance3,
                "dance4" => EmoteId.Dance4,
                _ => null
            };
            emote = found.GetValueOrDefault();
            if (emote == EmoteId.Hurray) param = 1;
            else if (emote is >= EmoteId.Dance1 and <= EmoteId.Dance4) param = (ushort)(emote - EmoteId.Dance1 + 2);
            return found.HasValue;
        }

        private static ChatCommandResult ParseTargetCommand(string args, WorldState? world)
        {
            if (string.IsNullOrWhiteSpace(args))
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.SetTarget,
                    TargetName = string.Empty
                };
            }

            string targetName = args.Trim();
            if (targetName.StartsWith('<') && targetName.EndsWith('>'))
            {
                targetName = targetName.Substring(1, targetName.Length - 2).Trim();
            }

            if (targetName.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                uint.TryParse(targetName.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out uint srvId))
            {
                if (world != null && world.TryGetByServerId(srvId, out var hexEntity) && hexEntity != null)
                {
                    return new ChatCommandResult
                    {
                        Kind = ChatCommandResultKind.SetTarget,
                        TargetServerId = hexEntity.ServerId,
                        TargetIndex = hexEntity.TargetIndex,
                        TargetName = hexEntity.Name
                    };
                }
            }

            if (ushort.TryParse(targetName, out ushort targetIndex))
            {
                if (world != null && world.TryGetByTargetIndex(targetIndex, out var entity) && entity != null)
                {
                    return new ChatCommandResult
                    {
                        Kind = ChatCommandResultKind.SetTarget,
                        TargetServerId = entity.ServerId,
                        TargetIndex = entity.TargetIndex,
                        TargetName = entity.Name
                    };
                }
            }

            if (world != null && world.TryGetByName(targetName, out var targetEntity) && targetEntity != null)
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.SetTarget,
                    TargetServerId = targetEntity.ServerId,
                    TargetIndex = targetEntity.TargetIndex,
                    TargetName = targetEntity.Name
                };
            }

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.SetTarget,
                TargetName = targetName
            };
        }

        private static ChatCommandResult ParseNearbyCommand(string args)
        {
            float radius = 50.0f;
            if (!string.IsNullOrWhiteSpace(args) && float.TryParse(args.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r))
            {
                radius = Math.Max(1.0f, r);
            }

            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.InspectNearby,
                ParamFloat = radius
            };
        }

        private static ChatCommandResult ParseMoveToCommand(string args)
        {
            if (string.IsNullOrWhiteSpace(args))
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.LocalNotice,
                    Message = "Usage: /moveto <x> <height> <y> | /moveto <x> <y>"
                };
            }

            // Sanitize coordinates copied from /nearby or /pos (#496: the server's order, x, height, y):
            // "12.3 45.6 78.9", "12.3, 45.6, 78.9", "(12.3, 45.6, 78.9)", "Pos: (12.3, 45.6, 78.9)", "X=12.3, Height=45.6, Y=78.9".
            string sanitized = args;
            if (sanitized.StartsWith("Pos:", StringComparison.OrdinalIgnoreCase))
            {
                sanitized = sanitized.Substring(4);
            }

            sanitized = sanitized
                .Replace("(", " ")
                .Replace(")", " ")
                .Replace("[", " ")
                .Replace("]", " ")
                .Replace("Height=", " ", StringComparison.OrdinalIgnoreCase)
                .Replace("X=", " ", StringComparison.OrdinalIgnoreCase)
                .Replace("Y=", " ", StringComparison.OrdinalIgnoreCase)
                .Replace("Z=", " ", StringComparison.OrdinalIgnoreCase)
                .Replace(",", " ");

            var parts = sanitized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.LocalNotice,
                    Message = "Usage: /moveto <x> <height> <y> | /moveto <x> <y>"
                };
            }

            // Three numbers are x, height, y (the server's and !pos's order); two are x, y and keep the current height, as
            // does "_" in the height's place ("/moveto 10 _ 20"). NaN keeps the player's current height.
            static bool TryParse(string text, out float value) =>
                float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
            float x = 0, height = float.NaN, y = 0;
            bool valid = parts.Length >= 3
                ? TryParse(parts[0], out x) && (parts[1] == "_" || TryParse(parts[1], out height)) && TryParse(parts[2], out y)
                : TryParse(parts[0], out x) && TryParse(parts[1], out y);
            if (!valid)
            {
                return new ChatCommandResult
                {
                    Kind = ChatCommandResultKind.LocalNotice,
                    Message = "Invalid coordinates. Usage: /moveto <x> <height> <y> | /moveto <x> <y>"
                };
            }

            // Internally Y is the height and Z the north-south axis.
            return new ChatCommandResult
            {
                Kind = ChatCommandResultKind.SyntheticMoveTo,
                MoveX = x,
                MoveY = height,
                MoveZ = y
            };
        }
    }
}

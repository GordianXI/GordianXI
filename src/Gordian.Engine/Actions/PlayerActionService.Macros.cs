// src/Gordian.Engine/Actions/PlayerActionService.Macros.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Search;
using Gordian.Engine.Input;
using Gordian.Engine.Macros;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.Engine.Actions
{
    /// <summary>
    /// The macro commands (#339, #362; BG-Wiki "Macro"): <c>/macro</c>, <c>/wait</c>, <c>/recast</c>, <c>/targetnpc</c>,
    /// <c>/targetbnpc</c>, <c>/lastsynth</c>, <c>/acmd</c>, and the chat text placeholders (<see cref="ChatTextTokens"/>).
    /// </summary>
    public sealed partial class PlayerActionService
    {
        /// <summary>The character's macros (<c>/macro book</c> and <c>/macro set</c> change the current set).</summary>
        public MacroLibrary? Macros { get; set; }

        /// <summary>The local player's pet, for <c>&lt;pethpp&gt;</c>, <c>&lt;petmpp&gt;</c> and <c>&lt;pettp&gt;</c>.</summary>
        public Func<LocalPet?>? PetSnapshot { get; set; }

        /// <summary>The character's map grid square ("F-8"), or null off a calibrated map (the <c>&lt;pos&gt;</c> placeholder, #387); set by the HUD.</summary>
        public Func<string?>? MapSquare { get; set; }

        private async Task<PlayerActionResult> ExecuteMacroCommandAsync(ChatCommandResult cmd)
        {
            switch (cmd.Kind)
            {
                case ChatCommandResultKind.Macro:
                    return MacroCommand(cmd.Message ?? string.Empty);
                case ChatCommandResultKind.Wait:
                    // Outside a macro a pause has nothing to hold (the macro runner takes /wait lines itself).
                    return PlayerActionResult.Ok(string.Empty, cmd.Kind);
                case ChatCommandResultKind.Recast:
                    return RecastCommand(cmd.Message ?? string.Empty);
                case ChatCommandResultKind.TargetNpc:
                case ChatCommandResultKind.TargetBattleNpc:
                    return TargetClosest(cmd.Kind == ChatCommandResultKind.TargetBattleNpc);
                case ChatCommandResultKind.LastSynth:
                    return await LastSynthAsync().ConfigureAwait(false);
                case ChatCommandResultKind.AllianceCommand:
                    return await AllianceCommandAsync(cmd.Message ?? string.Empty).ConfigureAwait(false);
                case ChatCommandResultKind.PartyLeader:
                    return await PartyLeaderAsync(cmd.TargetName).ConfigureAwait(false);
                default:
                    return PlayerActionResult.Warn(cmd.Message ?? string.Empty, cmd.Kind);
            }
        }

        /// <summary>
        /// <c>/macro book n</c> (1-40) and <c>/macro set n</c> (1-10) change the current book or set (BG-Wiki). Anything else
        /// is retail's command error, and a number out of range does nothing (retail on local LSB, 2026-12-11: <c>/macro foo</c>,
        /// <c>/macro book 99</c>; #1064).
        /// </summary>
        public PlayerActionResult MacroCommand(string args)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.Macro;
            var library = Macros;
            if (library == null) return PlayerActionResult.Warn("Macros are not available.", kind);
            var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
            {
                return PlayerActionResult.CommandError(kind);
            }
            switch (parts[0].ToLowerInvariant())
            {
                case "book":
                    if (number is < 1 or > MacroLibrary.BookCount) return PlayerActionResult.Warn(string.Empty, kind);
                    library.SelectBook(number - 1);
                    return PlayerActionResult.Ok(string.Empty, kind);
                case "set":
                    if (number is < 1 or > MacroLibrary.SetsPerBook) return PlayerActionResult.Warn(string.Empty, kind);
                    library.SelectSet(library.CurrentBook, number - 1);
                    return PlayerActionResult.Ok(string.Empty, kind);
                default:
                    return PlayerActionResult.CommandError(kind);
            }
        }

        /// <summary>
        /// <c>/recast "name"</c>: a spell's or job ability's time to ready (BG-Wiki). With no name or one that is neither,
        /// retail's command error (retail on local LSB, 2026-12-11, #1064).
        /// </summary>
        public PlayerActionResult RecastCommand(string name)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.Recast;
            if (FindRecast(name) is not { } found) return PlayerActionResult.CommandError(kind);
            // Retail: "[Provoke] 0:00" (maintainer retail capture 2026-10-13).
            return PlayerActionResult.Info($"[{found.Name}] {ChatTextTokens.Recast(found.Left)}", kind);
        }

        /// <summary>A spell's or job ability's recast by name (spells first), or null when the name is neither.</summary>
        public (string Name, TimeSpan Left)? FindRecast(string name)
        {
            var catalog = Catalog;
            var combat = Combat;
            if (catalog == null || combat == null) return null;
            if (catalog.Find(ActionKind.Spell, name) is { } spell)
            {
                return (catalog.Name(ActionKind.Spell, spell) ?? name, combat.GetSpellRecastRemaining((ushort)spell));
            }
            if (catalog.Find(ActionKind.JobAbility, name) is { } ability && catalog.GetJobAbility(ability) is { } record)
            {
                return (catalog.Name(ActionKind.JobAbility, ability) ?? name, combat.GetAbilityRecastRemaining(record.RecastId));
            }
            return null;
        }

        /// <summary>
        /// <c>/targetnpc</c> (the closest NPC) and <c>/targetbnpc</c> (the closest enemy) (BG-Wiki), among the entities the
        /// targeting keys could pick, within <see cref="TargetCycling.Range"/> yalms.
        /// </summary>
        public PlayerActionResult TargetClosest(bool enemy)
        {
            var kind = enemy ? ChatCommandResultKind.TargetBattleNpc : ChatCommandResultKind.TargetNpc;
            var self = LocalEntity();
            if (self == null) return PlayerActionResult.Warn("Your character is not in the zone yet.", kind);
            WorldEntity? best = null;
            float bestDistance = float.MaxValue;
            foreach (var entity in _world.GetEntitiesInRadius(self.Position, TargetCycling.Range))
            {
                if (!TargetCycling.IsTargetable(entity)) continue;
                bool matches = enemy ? entity.Type == EntityType.Monster && !entity.IsDeadBattleEntity : entity.Type is EntityType.Npc or EntityType.Door;
                if (!matches) continue;
                float distance = System.Numerics.Vector3.DistanceSquared(entity.Position, self.Position);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = entity;
                }
            }
            if (best == null) return PlayerActionResult.Warn(enemy ? "There is no enemy nearby." : "There is no one nearby.", kind);
            SetTargetByServerId(best.ServerId);
            return PlayerActionResult.Ok(string.Empty, kind);
        }

        /// <summary>F8/F9: closest non-player/player character (Square Enix March 27 2012 controls).
        /// Unlike /targetnpc, F8 includes monsters and pets; unlike Tab this never cycles.
        /// Uses the existing targetability and range guards. Does not select self for F9.</summary>
        public bool TargetClosestCharacter(bool player)
        {
            var self = LocalEntity();
            if (self == null) return false;
            var best = _world.GetEntitiesInRadius(self.Position, TargetCycling.Range)
                .Where(e => e.ServerId != self.ServerId && TargetCycling.IsTargetable(e)
                    && (player ? e.Type == EntityType.Player : e.Type != EntityType.Player))
                .OrderBy(e => System.Numerics.Vector3.DistanceSquared(e.Position, self.Position))
                .ThenBy(e => e.ServerId).FirstOrDefault();
            return best != null && SetTargetByServerId(best.ServerId);
        }

        /// <summary>
        /// Retail's refusal of <c>/lastsynth</c> while the synthesis grid is open; the main menu, the Synthesis menu, Crystal
        /// Synthesis's list and the Items window let it through (retail on local LSB, 2026-12-12, #1157). <c>/equip</c> gives it
        /// too, in the error pink, while any window past the main menu or the target command menu is open
        /// (<see cref="StockUiMenuController.HasWindowOpen"/>; the client message table ROM/165/70 #69; <c>/item</c> is not
        /// refused so, #1089).
        /// </summary>
        public const string CloseWindowFirstMessage = "You must close the currently open window to use that command.";

        /// <summary>
        /// <c>/lastsynth</c>: the last synthesis sent (<see cref="CraftingState.LastRequest"/>, from <c>/synth</c>, the Synthesis
        /// window or its History, #1157) again with the same items (BG-Wiki), found anew in the inventory: the crystal and each
        /// ingredient from the first slots that hold enough. With the synthesis grid open retail refuses it and sends nothing (#1157).
        /// </summary>
        public async Task<PlayerActionResult> LastSynthAsync()
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.LastSynth;
            if (CraftingModule?.State.IsSynthesizing == true) return PlayerActionResult.Warn("You cannot use that command during synthesis.", kind);
            if (Menus.OpenMenus.Any(m => m.IsSynthesisGrid)) return PlayerActionResult.Warn(CloseWindowFirstMessage, kind);
            if (CraftingModule?.State.LastRequest is not { } last) return PlayerActionResult.Warn("You have not synthesized anything yet.", kind);
            var inventory = InventoryModule?.State;
            if (inventory == null || CraftingModule == null) return PlayerActionResult.Fail("Synthesis is unavailable.", kind);

            var items = inventory.SnapshotItems(ContainerId.Inventory);
            var used = new Dictionary<byte, uint>();
            byte? Find(ushort itemId)
            {
                InventoryItem? pick = null;
                foreach (var item in items)
                {
                    if (item.ItemId != itemId || item.Slot == 0 || item.Count <= used.GetValueOrDefault(item.Slot)) continue;
                    if (pick == null || item.Slot < pick.Slot) pick = item;
                }
                if (pick == null) return null;
                used[pick.Slot] = used.GetValueOrDefault(pick.Slot) + 1;
                return pick.Slot;
            }

            if (Find(last.CrystalItemId) is not { } crystalSlot) return PlayerActionResult.Warn("You do not have the crystal for your last synthesis.", kind);
            var slots = new List<string> { crystalSlot.ToString(CultureInfo.InvariantCulture) };
            foreach (ushort ingredient in last.IngredientItemIds)
            {
                if (Find(ingredient) is not { } slot) return PlayerActionResult.Warn("You do not have the materials for your last synthesis.", kind);
                slots.Add(slot.ToString(CultureInfo.InvariantCulture));
            }
            var result = await SynthesizeCommandAsync(string.Join(' ', slots)).ConfigureAwait(false);
            return result.Success ? PlayerActionResult.Ok(string.Empty, kind) : result;
        }

        /// <summary>
        /// <c>/pcmd leader name</c>: passes party leadership (C2S 0x077 kind 0 Party, change kind 0 SetPartyLeader; LandSandBoat
        /// <c>packets/c2s/0x077_group_change2.h</c>, https://github.com/LandSandBoat/server). A placeholder (<c>&lt;t&gt;</c>) names its entity.
        /// </summary>
        public async Task<PlayerActionResult> PartyLeaderAsync(string name)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.PartyLeader;
            if (ChatCommandRouter.IsTargetToken(name) && ResolveTargetToken(name[1..^1].ToLowerInvariant(), out _) is { } entity) name = entity.Name;
            else if (_world.TryGetByName(name, out var found) && found != null) name = found.Name;
            if (name.Length == 0) return PlayerActionResult.CommandError(kind, PlayerActionResult.NameMisspeltText);
            await _partyModule.SendGroupChange2Async(name, 0, 0).ConfigureAwait(false);
            return PlayerActionResult.Ok($"Passed party leadership to {name}.", kind);
        }

        /// <summary>
        /// Invites a player who is not in this zone (<c>/pcmd add</c>, <c>/acmd add</c>). C2S 0x06E carries no
        /// name, only the invitee's character id (<c>UniqueNo</c>) and, in the same zone only, their target index; with the
        /// index 0 the server finds the character by id, in its own zone or through the message server on another map server
        /// (XiPackets <c>world/client/0x006E</c>: "ActIndex ... is only set if the target player is within the same zone";
        /// LandSandBoat <c>packets/c2s/0x06e_group_solicit_req.cpp</c>: <c>zoneutils::GetChar</c>, else <c>ipc::PartyInvite</c>;
        /// https://github.com/atom0s/XiPackets, https://github.com/LandSandBoat/server). The id comes from the search server: a
        /// name search across every area (the same query as <c>/sea all name</c>), whose entries carry the character id.
        /// </summary>
        public async Task<PlayerActionResult> InviteOutOfZoneAsync(string name, PartyKind partyKind, ChatCommandResultKind kind)
        {
            name = name.Trim().Trim('"');
            if (name.Length == 0) return PlayerActionResult.Warn("Usage: /pcmd add <player>", kind);
            var service = SearchService;
            if (service == null || !service.IsConfigured) return PlayerActionResult.Warn($"{name} is not in this area, and the search server is not known yet to find them.", kind);
            try
            {
                var query = new SearchQuery { AllAreas = true, Name = name };
                var result = await service.SearchAsync(query).ConfigureAwait(false);
                var match = result.Players.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (match == null || match.CharacterId == 0)
                {
                    return PlayerActionResult.Warn(result.Complete ? $"{name} is not online." : "The search server did not answer.", kind);
                }
                await _partyModule.SendInviteAsync(match.CharacterId, 0, partyKind).ConfigureAwait(false);
                return PlayerActionResult.Ok(partyKind == PartyKind.Alliance ? $"Invited {match.Name}'s party to the alliance." : string.Empty, kind);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                GordianLog.Warn(LogCategories.Party, $"Out-of-zone invite of {name} failed: {ex.Message}");
                return PlayerActionResult.Fail($"Could not invite {name}: {ex.Message}", kind);
            }
        }

        /// <summary>
        /// <c>/acmd</c> (BG-Wiki): <c>add name</c> invites a party leader's party into the alliance (C2S 0x06E kind 5),
        /// <c>leave</c> (0x06F kind 5), <c>breakup</c> (0x070 kind 5), <c>kick name</c> (0x071 kind 5) and <c>leader name</c>
        /// (0x077 kind 5, change kind 1 SetAllianceLeader). Kinds from LandSandBoat <c>packets/c2s/0x071_group_strike.h</c> and
        /// <c>0x077_group_change2.h</c> (https://github.com/LandSandBoat/server). Retail prints nothing for <c>/acmd</c> alone or
        /// <c>/acmd foo</c>, and "Spelling of name is incorrect." and its command error for <c>/acmd leader</c> alone (retail on
        /// local LSB, 2026-12-11, #1064); a missing name after <c>add</c> or <c>kick</c> is nothing, as <c>/kick</c> alone is
        /// (PROVISIONAL: not tried with <c>/acmd</c>).
        /// </summary>
        public async Task<PlayerActionResult> AllianceCommandAsync(string args)
        {
            const ChatCommandResultKind kind = ChatCommandResultKind.AllianceCommand;
            const byte AllianceKind = (byte)PartyKind.Alliance, SetAllianceLeader = 1;
            var parts = args.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0) return PlayerActionResult.Warn(string.Empty, kind);
            string name = parts.Length > 1 ? parts[1].Trim('"') : string.Empty;
            WorldEntity? named = null;
            if (name.Length > 0 && ChatCommandRouter.IsTargetToken(name)) named = ResolveTargetToken(name[1..^1].ToLowerInvariant(), out _);
            else if (name.Length > 0 && _world.TryGetByName(name, out var found)) named = found;
            if (named != null) name = named.Name;

            switch (parts[0].ToLowerInvariant())
            {
                case "add" or "invite":
                    if (name.Length == 0) return PlayerActionResult.Warn(string.Empty, kind);
                    if (named == null) return await InviteOutOfZoneAsync(name, PartyKind.Alliance, kind).ConfigureAwait(false);
                    await _partyModule.SendInviteAsync(named.ServerId, named.TargetIndex, PartyKind.Alliance).ConfigureAwait(false);
                    return PlayerActionResult.Ok($"Invited {name}'s party to the alliance.", kind);
                case "leave":
                    await _partyModule.LeavePartyAsync(PartyKind.Alliance).ConfigureAwait(false);
                    return PlayerActionResult.Ok("Left the alliance.", kind);
                case "breakup" or "disband":
                    await _partyModule.DisbandPartyAsync(PartyKind.Alliance).ConfigureAwait(false);
                    return PlayerActionResult.Ok("Disbanded the alliance.", kind);
                case "kick":
                    if (name.Length == 0) return PlayerActionResult.Warn(string.Empty, kind);
                    await _partyModule.KickMemberAsync(named?.ServerId ?? 0, named?.TargetIndex ?? 0, name, AllianceKind).ConfigureAwait(false);
                    return PlayerActionResult.Ok($"Removed {name}'s party from the alliance.", kind);
                case "leader":
                    if (name.Length == 0) return PlayerActionResult.CommandError(kind, PlayerActionResult.NameMisspeltText);
                    await _partyModule.SendGroupChange2Async(name, AllianceKind, SetAllianceLeader).ConfigureAwait(false);
                    return PlayerActionResult.Ok($"Passed alliance leadership to {name}.", kind);
                default:
                    return PlayerActionResult.Warn(string.Empty, kind);
            }
        }

        /// <summary>
        /// Fills the chat text placeholders (<see cref="ChatTextTokens"/>) from the character's state: vitals, jobs, the pet,
        /// recasts and target names. Placeholders it cannot fill stay as typed.
        /// </summary>
        public string ExpandChatTokens(string text) => ChatTextTokens.Expand(text, ResolveChatToken);

        private string? ResolveChatToken(string word)
        {
            var player = _localPlayer;
            switch (word)
            {
                case "hp": return ChatTextTokens.CurrentOfMax(player.CurrentHp, player.MaxHp);
                case "mp": return ChatTextTokens.CurrentOfMax(player.CurrentMp, player.MaxMp);
                case "hpp": return ChatTextTokens.Percent(player.Hpp);
                case "mpp": return ChatTextTokens.Percent(player.Mpp);
                case "tp": return player.CurrentTp.ToString(CultureInfo.InvariantCulture);
                case "job":
                    return ChatTextTokens.Jobs(JobText(player.MainJob), player.MainJobLevel, JobText(player.SubJob), player.SubJobLevel) is { Length: > 0 } jobs ? jobs : null;
                case "mjob":
                    return ChatTextTokens.JobLevel(JobText(player.MainJob), player.MainJobLevel) is { Length: > 0 } main ? main : null;
                case "sjob":
                    return ChatTextTokens.JobLevel(JobText(player.SubJob), player.SubJobLevel) is { Length: > 0 } sub ? sub : null;
                case "pethpp": return PetSnapshot?.Invoke() is { } p1 ? ChatTextTokens.Percent(p1.Hpp) : null;
                case "petmpp": return PetSnapshot?.Invoke() is { } p2 ? ChatTextTokens.Percent(p2.Mpp) : null;
                case "pettp": return PetSnapshot?.Invoke() is { } p3 ? p3.Tp.ToString(CultureInfo.InvariantCulture) : null;
                // The map grid square in brackets, as the compass writes it ("(F-8)", #387); as typed off a calibrated map.
                case "pos": return MapSquare?.Invoke() is { } square ? ChatTextTokens.MapPosition(square) : null;
            }
            if (word.StartsWith("recast=", StringComparison.Ordinal))
            {
                // Retail writes the name in brackets before the time, as /recast does ("[Provoke] 0:00"; the maintainer's
                // /echo <recast=Provoke> in the 2026-10-24 test, round 1 image-9).
                return FindRecast(word["recast=".Length..]) is { } recast ? $"[{recast.Name}] {ChatTextTokens.Recast(recast.Left)}" : null;
            }
            // Target placeholders become the entity's name; the sub-target cursor ones (<st> ...) stay as typed.
            if (TypedSubTarget(word) != null) return null;
            return ResolveTargetToken(word, out _)?.Name is { Length: > 0 } name ? name : null;
        }

        private static string? JobText(JobId job) => job == JobId.None ? null : StockUiCheck.JobAbbreviation((byte)job);
    }
}

// src/Gordian.Engine/Ui/StockUiSocialActions.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Network.Search;
using Gordian.Core.World;
using Gordian.Engine.Actions;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The session's side of the Party, Search, Linkshell and Communication windows (#489, #490): reads the party state, the
    /// server's config copy (S2C 0x0B4) and the search server, and runs the windows' commands through the same chat commands
    /// the player can type (<c>/pcmd</c>, <c>/acmd</c>, <c>/blacklist</c>) or, where no command exists, the packet modules.
    /// </summary>
    /// <remarks>
    /// Packets: C2S 0x0DC (config flags InviteFlg, AutoPartyFlg, RecruitFlg; XiPackets <c>world/client/0x00DC</c>), C2S 0x0DB
    /// kind 1 (party languages; XiPackets <c>world/client/0x00DB</c>), C2S 0x077 GROUP_CHANGE2 kind 0 with change kinds 4
    /// SetQuartermaster, 5 SetLottery, 6 SetLevelSync and 7 DisableLevelSync (LandSandBoat
    /// <c>packets/c2s/0x077_group_change2.h</c> and <c>CParty::AssignPartyRole</c>) and C2S 0x11C PARTY_REQUEST (XiPackets
    /// <c>world/client/0x011C</c>; LandSandBoat's handler only logs it). The Linkshell window: C2S 0x0C4 (wear / unwear, and name a New Linkshell),
    /// 0x0C3 (make a linkpearl), 0x077 with the worn slot as its kind and change kinds 2 PearlToSack / 3 SackToPearl, and
    /// 0x071 with the slot as its kind to remove a member (LandSandBoat <c>0x077_group_change2.h</c>,
    /// <c>0x071_group_strike.cpp</c>). https://github.com/atom0s/XiPackets, https://github.com/LandSandBoat/server.
    /// </remarks>
    public sealed class StockUiSocialActions : IStockUiSocial
    {
        private const byte PartyKindParty = 0, SetQuartermaster = 4, SetLottery = 5, SetLevelSync = 6, DisableLevelSync = 7;
        private const byte RequestAdd = 0, RequestRemove = 1;
        private const byte PearlToSack = 2, SackToPearl = 3;

        private readonly PlayerActionService _actions;
        private readonly PartyState _party;
        private readonly PartyPacketModule _partyModule;
        private readonly ChatPacketModule _chatModule;
        private readonly Func<uint> _selfId;
        private readonly Func<string> _selfName;
        private readonly Func<ushort> _zone;
        private readonly Func<byte> _mainLevel;
        private readonly Func<int, bool> _visited;

        public StockUiSocialActions(PlayerActionService actions, PartyState party, PartyPacketModule partyModule, ChatPacketModule chatModule,
            Func<uint> selfId, Func<string> selfName, Func<ushort> zone, Func<byte>? mainLevel = null, Func<int, bool>? visited = null)
        {
            _mainLevel = mainLevel ?? (() => 0);
            _visited = visited ?? (_ => true);
            _chatModule = chatModule ?? throw new ArgumentNullException(nameof(chatModule));
            _actions = actions ?? throw new ArgumentNullException(nameof(actions));
            _party = party ?? throw new ArgumentNullException(nameof(party));
            _partyModule = partyModule ?? throw new ArgumentNullException(nameof(partyModule));
            _selfId = selfId;
            _selfName = selfName;
            _zone = zone;
        }

        private SearchService? Search => _actions.SearchService;

        private Func<byte, string?>? JobName => _actions.Menus.JobName;

        /// <summary>
        /// The people rows' area: the compact zone name (ROM/165/85, "LowJeuno"), as retail's lists show it (round 3 image-76)
        /// and the Map screen's zone list shows it in parentheses.
        /// </summary>
        private Func<int, string?>? ZoneName => _actions.Menus.ZoneCompactName;

        public ushort CurrentZone => _zone();

        public byte MainLevel => _mainLevel();

        public bool HasVisitedZone(int zone) => _visited(zone);

        public string CharacterName => _selfName();

        public StockUiSocialState State
        {
            get
            {
                var config = _actions.ConfigModule?.State;
                var members = _party.Members;
                string? quartermaster = members.FirstOrDefault(m => m.IsQuartermaster)?.Name;
                return new StockUiSocialState(
                    config?.IsSet(PlayerConfigFlags.Invite) == true,
                    config?.IsSet(PlayerConfigFlags.AutoParty) == true,
                    config?.IsSet(PlayerConfigFlags.Recruit) == true,
                    (int)(config?.PartyLanguages ?? PartyLanguages.None),
                    string.IsNullOrEmpty(quartermaster) ? null : quartermaster,
                    members.Any(m => m.IsLevelSynced));
            }
        }

        public IReadOnlyList<StockUiPerson> PartyMembers(bool includeSelf)
        {
            uint self = _selfId();
            var people = new List<StockUiPerson>();
            // Your own party's members only (alliance parties are not yours to lead), in slot order.
            foreach (var member in _party.Members.Where(m => m.PartyNumber == 0).OrderBy(m => m.MemberNumber))
            {
                if (!includeSelf && member.ServerId == self) continue;
                bool elsewhere = member.IsInOtherZone(_zone());
                people.Add(new StockUiPerson(member.Name, member.ServerId, elsewhere ? (ushort)0 : member.TargetIndex)
                {
                    // The party state has no race or rank: the search server's party list has them (MemberListAsync).
                    Jobs = member.MainJob == 0 ? null : StockUiPeople.JobsColumn((byte)member.MainJob, member.MainJobLevel, (byte)member.SubJob, member.SubJobLevel, 0, JobName),
                    Area = elsewhere ? ZoneName?.Invoke(member.ZoneId) : null,
                    Standing = member.IsLeader ? StockUiPersonStanding.PartyLeader : StockUiPersonStanding.PartyMember,
                });
            }
            return people;
        }

        /// <summary>A search server row, with your party's leader and members coloured as retail colours them.</summary>
        private StockUiPerson Row(SearchEntity entity, uint linkshellId = 0)
        {
            var person = StockUiPeople.FromSearch(entity, JobName, ZoneName, _zone(), linkshellId);
            var member = _party.Members.FirstOrDefault(m => m.PartyNumber == 0 && string.Equals(m.Name, entity.Name, StringComparison.OrdinalIgnoreCase));
            if (member == null) return person;
            return person with
            {
                ServerId = member.ServerId,
                Standing = member.IsLeader ? StockUiPersonStanding.PartyLeader : StockUiPersonStanding.PartyMember,
            };
        }

        public IReadOnlyList<StockUiPerson> JoinRequests() =>
            _party.SnapshotJoinRequests().Select(r => new StockUiPerson(r.Name, r.ServerId, r.TargetIndex)).ToList();

        public async Task<StockUiPeopleResult> MemberListAsync()
        {
            var search = Search;
            if (search is { IsConfigured: true })
            {
                try
                {
                    if (await search.RefreshPartyListAsync().ConfigureAwait(false) is { Players.Count: > 0 } list)
                        return new StockUiPeopleResult(list.Players.Select(p => Row(p)).ToList());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Gordian.Core.Diagnostics.GordianLog.Warn(Gordian.Core.Diagnostics.LogCategories.Ui, $"Member List: the search server failed ({ex.Message}); listing the party state.");
                }
            }
            // No search server answer: the members the world server told us about.
            return new StockUiPeopleResult(PartyMembers(includeSelf: true));
        }

        public async Task<StockUiPeopleResult> SearchAsync(SearchQuery query)
        {
            var search = Search;
            if (search is not { IsConfigured: true }) return StockUiPeopleResult.Failed("Search is unavailable: the search server address is not known yet.");
            var result = await search.SearchAsync(query).ConfigureAwait(false);
            if (result.Players.Count == 0 && !result.Complete) return StockUiPeopleResult.Failed("The search server did not answer.");
            // The server's count of every match, which can be more than it listed (#643).
            return new StockUiPeopleResult(result.Players.Select(p => Row(p)).ToList()) { Total = Math.Max(result.Total, result.Players.Count) };
        }

        public async Task<StockUiPeopleResult> LinkshellMembersAsync(int slot)
        {
            var search = Search;
            if (search is not { IsConfigured: true }) return StockUiPeopleResult.Failed("Linkshell: the search server address is not known yet.");
            var result = await search.RefreshLinkshellListAsync(slot).ConfigureAwait(false);
            if (result == null) return StockUiPeopleResult.Failed("Linkshell: no linkshell is equipped there.");
            if (result.Players.Count == 0 && !result.Complete) return StockUiPeopleResult.Failed("The search server did not answer.");
            uint shell = StockUiPeople.SharedLinkshellId(result.Players);
            LogLinkshellRanks(shell, result.Players);
            return new StockUiPeopleResult(result.Players.Select(p => Row(p, shell)).ToList());
        }

        public async Task<StockUiPeopleResult> LinkshellMembersByIdAsync(uint groupId)
        {
            var search = Search;
            if (search is not { IsConfigured: true }) return StockUiPeopleResult.Failed("Linkshell: the search server address is not known yet.");
            if (groupId == 0) return StockUiPeopleResult.Failed("Linkshell: this linkshell's id is not known.");
            var result = await search.RefreshLinkshellListByIdAsync(groupId).ConfigureAwait(false);
            if (result.Players.Count == 0 && !result.Complete) return StockUiPeopleResult.Failed("The search server did not answer.");
            LogLinkshellRanks(groupId, result.Players);
            return new StockUiPeopleResult(result.Players.Select(p => Row(p, groupId)).ToList());
        }

        /// <summary>The search server's linkshell ids and rank bytes for each member (#490 round 3: the holder's icon was missing).</summary>
        private static void LogLinkshellRanks(uint shell, IReadOnlyList<SearchEntity> players)
        {
            foreach (var p in players)
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Ui, $"Linkshell 0x{shell:X} member {p.Name}: ls1 0x{p.LinkshellId1:X} rank {p.LinkshellRank1}, ls2 0x{p.LinkshellId2:X} rank {p.LinkshellRank2}.");
        }

        /// <summary>The containers a linkshell item can be worn from: the inventory and the wardrobes.</summary>
        private static readonly ContainerId[] LinkshellContainers =
        {
            ContainerId.Inventory, ContainerId.Wardrobe, ContainerId.Wardrobe2, ContainerId.Wardrobe3, ContainerId.Wardrobe4,
            ContainerId.Wardrobe5, ContainerId.Wardrobe6, ContainerId.Wardrobe7, ContainerId.Wardrobe8,
        };

        /// <summary>
        /// The new linkshells, linkshells, pearlsacks and linkpearls held, in item id order as retail lists them (local LSB,
        /// 2026-12-18, #1164: New Linkshell, two unworn Linkshells, then a worn and an unworn Pearlsack; within one kind the two
        /// Pearlsacks swapped places between two openings, so worn ones stay first there). The extra data is LandSandBoat's <c>Exdata::Linkshell</c>
        /// (<c>src/map/items/exdata/linkshell.h</c>, https://github.com/LandSandBoat/server): the group id (u32) at 0, the key
        /// (u16) at 4, the colour (u16: 4 bits each of R, G, B, A from the low end) at 6, the flag at 8, and the 6-bit packed
        /// name (15 bytes) at 9.
        /// </summary>
        public IReadOnlyList<StockUiLinkshellItem> LinkshellItems()
        {
            var inventory = _actions.InventoryModule?.State;
            if (inventory == null) return Array.Empty<StockUiLinkshellItem>();
            var worn = new[] { _party.GetLinkshellItem(1), _party.GetLinkshellItem(2) };
            var items = new List<StockUiLinkshellItem>();
            foreach (var container in LinkshellContainers)
            {
                foreach (var item in inventory.SnapshotItems(container))
                {
                    int slot = 0;
                    for (int i = 0; i < worn.Length; i++)
                    {
                        if (worn[i] is { } at && at.Container == container && at.ItemIndex == item.Slot) slot = i + 1;
                    }
                    if (Describe(item, slot) is { } shell) items.Add(shell);
                }
            }
            return items.OrderBy(i => i.Kind).ThenBy(i => i.WornSlot == 0 ? 3 : i.WornSlot).ToList();
        }

        /// <summary>
        /// The linkshell item worn in slot 1 or 2: the one S2C 0x0E0 placed there, read on its own (the chat input line asks
        /// every frame its tab is a linkshell's, #1267).
        /// </summary>
        public StockUiLinkshellItem? WornLinkshell(int slot)
        {
            if (slot is not (1 or 2) || _party.GetLinkshellItem(slot) is not { } at || _actions.InventoryModule?.State is not { } inventory
                || !inventory.TryGetItem(at.Container, at.ItemIndex, out var item)) return null;
            // The inventory replaces an item's record when it changes, so the same record decodes to the same shell.
            if (_worn[slot - 1] is { } cached && ReferenceEquals(cached.Item, item)) return cached.Shell;
            var shell = Describe(item, slot);
            _worn[slot - 1] = new WornShell(item, shell);
            return shell;
        }

        /// <summary>The last item read for a worn slot and what it decoded to (one reference, so another thread never sees half of it).</summary>
        private sealed record WornShell(InventoryItem Item, StockUiLinkshellItem? Shell);

        private readonly WornShell?[] _worn = new WornShell?[2];

        /// <summary>A held item as a linkshell item (worn in <paramref name="wornSlot"/>, 0 when not), or null for any other item.</summary>
        private static StockUiLinkshellItem? Describe(InventoryItem item, int wornSlot)
        {
            if (item.ItemId is < (ushort)StockUiLinkshellKind.NewLinkshell or > (ushort)StockUiLinkshellKind.Linkpearl || item.Slot == 0) return null;
            byte[]? ext = item.ExtData;
            uint groupId = ext is { Length: >= 4 } ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ext) : 0;
            string name = ext is { Length: >= 24 } ? LinkshellNameCodec.Decode(ext.AsSpan(9, 15)) : string.Empty;
            return new StockUiLinkshellItem(name, (StockUiLinkshellKind)item.ItemId, (byte)item.Container, item.Slot, groupId, wornSlot,
                StockUiItems.LinkshellColorOf(item.ItemId, ext));
        }

        /// <summary>
        /// Wears a linkshell item in a slot or unequips a worn one (C2S 0x0C4), or makes a linkpearl from a worn linkshell or
        /// pearlsack (C2S 0x0C3).
        /// </summary>
        public async Task<string?> LinkshellAsync(StockUiLinkshellItem item, StockUiSearchAction action, int slot = 0)
        {
            var module = _actions.SocialModule;
            if (module == null) return "Linkshell is unavailable in this session.";
            switch (action)
            {
                case StockUiSearchAction.ItemEquip when item.WornSlot != 0:
                    await module.SetLinkshellEquippedAsync(false, (byte)item.WornSlot, item.Index, (ContainerId)item.Container).ConfigureAwait(false);
                    return null;
                case StockUiSearchAction.ItemSetSlot when slot is 1 or 2:
                    // Set as No. 1 / No. 2 (image-31): the server swaps out a shell already worn there.
                    await module.SetLinkshellEquippedAsync(true, (byte)slot, item.Index, (ContainerId)item.Container).ConfigureAwait(false);
                    return null;
                case StockUiSearchAction.ItemMakePearl:
                    if (item.WornSlot == 0) return "Equip the linkshell first.";
                    await module.MakeLinkpearlAsync((byte)item.WornSlot).ConfigureAwait(false);
                    return null;
                default:
                    return null;
            }
        }

        public async Task<string?> NameLinkshellAsync(StockUiLinkshellItem item, string name, byte red, byte green, byte blue)
        {
            if (_actions.SocialModule is not { } module) return "Linkshell is unavailable in this session.";
            // Retail names slot 1 here whatever is worn (capture on local LSB, 2026-12-18). The server answers with the item's
            // new record, or S2C 0x009 message 112 when the name is taken.
            await module.CreateLinkshellAsync(name, red, green, blue, 1, item.Index, (ContainerId)item.Container).ConfigureAwait(false);
            return null;
        }

        public async Task<string?> RunAsync(StockUiSocialCommand command, StockUiPerson person = default, int argument = 0)
        {
            switch (command)
            {
                // Retail prints nothing for these: the entry's label and the name plate icon change, and that's all
                // (local LSB, 2026-12-13, #1233).
                case StockUiSocialCommand.SetSeekParty:
                    return await SetFlagAsync(PlayerConfigFlags.Invite, argument != 0).ConfigureAwait(false);
                case StockUiSocialCommand.SetAutogroup:
                    return await SetFlagAsync(PlayerConfigFlags.AutoParty, argument != 0).ConfigureAwait(false);
                case StockUiSocialCommand.SetRecruit:
                    return await SetFlagAsync(PlayerConfigFlags.Recruit, argument != 0).ConfigureAwait(false);
                case StockUiSocialCommand.SetPartyLanguages:
                    if (_actions.ConfigModule is not { } config) return "Languages are unavailable in this session.";
                    await config.SetPartyLanguagesAsync((PartyLanguages)argument).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.PassLeader:
                    return await CommandAsync($"/pcmd leader {person.Name}").ConfigureAwait(false);
                case StockUiSocialCommand.Kick:
                    return await CommandAsync($"/pcmd kick {person.Name}").ConfigureAwait(false);
                case StockUiSocialCommand.Invite:
                    return await CommandAsync($"/pcmd add {person.Name}").ConfigureAwait(false);
                case StockUiSocialCommand.AllianceInviteTarget:
                    if (_actions.CurrentTarget is not { } target || target.ServerId == _selfId()) return "Target the leader of the party to invite to the alliance.";
                    return await CommandAsync("/acmd add <t>").ConfigureAwait(false);
                case StockUiSocialCommand.AllianceDissolve:
                    return await CommandAsync("/acmd breakup").ConfigureAwait(false);
                case StockUiSocialCommand.LevelSync:
                    await _partyModule.SendGroupChange2Async(person.Name, PartyKindParty, SetLevelSync).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.DisableLevelSync:
                    await _partyModule.SendGroupChange2Async(_selfName(), PartyKindParty, DisableLevelSync).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.SetLottery:
                    await _partyModule.SendGroupChange2Async(_selfName(), PartyKindParty, SetLottery).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.SetQuartermaster:
                    await _partyModule.SendGroupChange2Async(person.Name, PartyKindParty, SetQuartermaster).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.RequestJoin or StockUiSocialCommand.CancelRequest:
                    uint id = person.ServerId != 0 ? person.ServerId : person.CharacterId;
                    if (id == 0) return "That player cannot be found.";
                    await _partyModule.SendPartyRequestAsync(id, person.TargetIndex, command == StockUiSocialCommand.RequestJoin ? RequestAdd : RequestRemove).ConfigureAwait(false);
                    return command == StockUiSocialCommand.RequestJoin ? $"You request to join {person.Name}'s party." : $"You withdraw your request to join {person.Name}'s party.";
                case StockUiSocialCommand.Target:
                    return await CommandAsync($"/target {person.Name}").ConfigureAwait(false);
                case StockUiSocialCommand.Focus:
                    return Focus(person);
                case StockUiSocialCommand.LinkshellToSack or StockUiSocialCommand.LinkshellToPearl when argument is 1 or 2:
                    await _partyModule.SendGroupChange2Async(person.Name, (byte)argument,
                        command == StockUiSocialCommand.LinkshellToSack ? PearlToSack : SackToPearl).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.LinkshellKick when argument is 1 or 2:
                    await _partyModule.KickMemberAsync(0, 0, person.Name, (byte)argument).ConfigureAwait(false);
                    return null;
                case StockUiSocialCommand.Emote:
                    return await CommandAsync(person.Name).ConfigureAwait(false);
                default:
                    return null;
            }
        }

        public async Task<string?> SetSearchCommentAsync(string text, uint commentType)
        {
            await _chatModule.SetSearchMessageAsync(text, (SearchMessageType)commentType).ConfigureAwait(false);
            return null;
        }

        public string? PickPartyMember(string title, StockUiSocialCommand command, bool includeSelf)
        {
            var allowed = ActionTargetFlags.Party | (includeSelf ? ActionTargetFlags.Self : ActionTargetFlags.None);
            var result = _actions.BeginSubTarget(title, allowed, async entity =>
            {
                // Chg. Leader and Rmv. Member on yourself do nothing (round 2).
                if (entity.ServerId == _actions.LocalPlayer.ServerId && command is StockUiSocialCommand.PassLeader or StockUiSocialCommand.Kick)
                    return PlayerActionResult.Ok(string.Empty);
                var person = new StockUiPerson(entity.Name, entity.ServerId, entity.TargetIndex);
                if (await RunAsync(command, person).ConfigureAwait(false) is { Length: > 0 } notice) _actions.Menus.PostNotice(notice);
                return PlayerActionResult.Ok(string.Empty);
            }, menus: SubTargetMenus.StepAside, walksYou: true);
            return result.Kind is PlayerActionResultKind.Warning or PlayerActionResultKind.Error ? result.Message : null;
        }

        public async Task<string?> SearchCommentAsync(StockUiPerson person)
        {
            if (Search is not { IsConfigured: true } search || person.CharacterId == 0) return null;
            return await search.GetCommentAsync(person.CharacterId).ConfigureAwait(false);
        }

        /// <summary>The party member focus targeting is on (round 1: Party &gt; Focus); 0 when off.</summary>
        public uint FocusTargetId { get; private set; }

        /// <summary>
        /// Focus on a member turns focus targeting on for them, and on the same member again off; the log lines are retail's
        /// (round 1 image-29). <b>Provisional:</b> what focus targeting does beyond the message is not captured, so it is
        /// only kept (<see cref="FocusTargetId"/>).
        /// </summary>
        private string Focus(StockUiPerson person)
        {
            if (FocusTargetId == person.ServerId)
            {
                FocusTargetId = 0;
                return "Focus targeting is disabled.";
            }
            FocusTargetId = person.ServerId;
            return $"Focus targeting is enabled. ({person.Name})";
        }

        private async Task<string?> SetFlagAsync(PlayerConfigFlags flag, bool on)
        {
            if (_actions.ConfigModule is not { } config) return "That is unavailable in this session.";
            await config.SetFlagAsync(flag, on).ConfigureAwait(false);
            return null;
        }

        /// <summary>Runs a chat command as typed, and returns what it printed.</summary>
        private async Task<string?> CommandAsync(string line)
        {
            var result = await _actions.ExecuteCommandAsync(line).ConfigureAwait(false);
            return result.Message is { Length: > 0 } message ? message : null;
        }
    }
}

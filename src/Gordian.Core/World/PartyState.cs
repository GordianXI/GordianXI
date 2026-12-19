// src/Gordian.Core/World/PartyState.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Network.Packets;

namespace Gordian.Core.World
{
    /// <summary>
    /// Details of an incoming pending Party or Alliance invite.
    /// </summary>
    public sealed record PartyInvite(
        uint InviterId,
        ushort InviterTargetIndex,
        string InviterName,
        PartyKind Kind,
        DateTime Timestamp
    );

    /// <summary>A player asking to join the local player's party through the party request system (S2C 0x11D).</summary>
    public sealed record PartyJoinRequest(uint ServerId, ushort TargetIndex, string Name, ushort Race, DateTime Timestamp);

    /// <summary>Where an equipped linkshell item is held (S2C 0x0E0): its container and index in it.</summary>
    public sealed record LinkshellItemLocation(byte ItemIndex, ContainerId Container);

    /// <summary>
    /// Represents an active Party Member in the player's current party or alliance.
    /// </summary>
    public sealed class PartyMember
    {
        public uint ServerId { get; set; }
        public ushort TargetIndex { get; set; }
        public string Name { get; set; } = string.Empty;
        public uint Hp { get; set; }
        public uint Mp { get; set; }
        public uint Tp { get; set; }
        public byte Hpp { get; set; }
        public byte Mpp { get; set; }

        /// <summary>
        /// The member's zone as the server last reported it: S2C 0x0DD / 0x0E2 carry it only for a member in a different
        /// zone from yours (0 = same zone, the vitals are valid), S2C 0x0C8 carries it for every member.
        /// </summary>
        public ushort ZoneId { get; set; }

        /// <summary>
        /// Whether the member is in a zone other than <paramref name="currentZoneId"/> (the local player's): a reported
        /// zone that differs from yours (#146). Their vitals are not sent, so the party window shows the zone instead.
        /// </summary>
        public bool IsInOtherZone(ushort currentZoneId) => ZoneId != 0 && ZoneId != currentZoneId;

        /// <summary>
        /// Player characters have server ids below 0x01000000; a Trust is a dynamic entity of the zone (id
        /// <c>0x01000000 | zone &lt;&lt; 12 | (targid + 0x100)</c>), the only kind of non-player party member.
        /// Id layout referenced from LandSandBoat (https://github.com/LandSandBoat/server,
        /// src/map/zone_entities.cpp AssignDynamicTargIDandLongID, used by InsertTRUST).
        /// </summary>
        public const uint FirstNonPlayerId = 0x01000000;

        /// <summary>Whether the member is a Trust rather than a player (#373; see <see cref="FirstNonPlayerId"/>).</summary>
        public bool IsTrust => ServerId >= FirstNonPlayerId;

        public JobId MainJob { get; set; } = JobId.None;
        public byte MainJobLevel { get; set; }
        public JobId SubJob { get; set; } = JobId.None;
        public byte SubJobLevel { get; set; }
        public bool IsLeader { get; set; }

        /// <summary>The member's slot within its own party (0-5).</summary>
        public byte MemberNumber { get; set; }

        /// <summary>Which party of an alliance the member is in (PartyNo, 0-2); 0 outside an alliance.</summary>
        public byte PartyNumber { get; set; }

        /// <summary>The alliance leader (always also the leader of their own party).</summary>
        public bool IsAllianceLeader { get; set; }

        /// <summary>The party's quartermaster (PartyRFlg of S2C 0x0C8 / 0x0DD / 0x0E2): the member who distributes the treasure pool.</summary>
        public bool IsQuartermaster { get; set; }

        /// <summary>The alliance's quartermaster (AllianceRFlg).</summary>
        public bool IsAllianceQuartermaster { get; set; }

        /// <summary>The member is under level sync (LevelSyncFlg, GAttr bit 8 of S2C 0x0DD / 0x0E2).</summary>
        public bool IsLevelSynced { get; set; }

        /// <summary>
        /// The member's Mog House is open to visitors (S2C 0x0DD / 0x0E2 <c>MoghouseFlg</c>, #509; LandSandBoat sets it from the
        /// member's <c>PARTY_MOGHOUSE</c> flag). Event opcode 0xC2 lists such members at the visit NPCs.
        /// Field referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x00DD).
        /// </summary>
        public bool IsMogHouseOpen { get; set; }

        /// <summary>The member's master level (S2C 0x0DD / 0x0E2); 0 when not a master.</summary>
        public byte MasterJobLevel { get; set; }

        /// <summary>The member's master job flags (S2C 0x0DD / 0x0E2).</summary>
        public byte MasterJobFlags { get; set; }

        /// <summary>
        /// The member's status effect ids in icon order (S2C 0x076, sent for the other members of your own party only).
        /// </summary>
        public IReadOnlyList<ushort> StatusEffectIds { get; set; } = Array.Empty<ushort>();

        public PartyMember Clone()
        {
            return new PartyMember
            {
                ServerId = ServerId,
                TargetIndex = TargetIndex,
                Name = Name,
                Hp = Hp,
                Mp = Mp,
                Tp = Tp,
                Hpp = Hpp,
                Mpp = Mpp,
                ZoneId = ZoneId,
                MainJob = MainJob,
                MainJobLevel = MainJobLevel,
                SubJob = SubJob,
                SubJobLevel = SubJobLevel,
                IsLeader = IsLeader,
                MemberNumber = MemberNumber,
                PartyNumber = PartyNumber,
                IsAllianceLeader = IsAllianceLeader,
                IsQuartermaster = IsQuartermaster,
                IsAllianceQuartermaster = IsAllianceQuartermaster,
                IsLevelSynced = IsLevelSynced,
                MasterJobLevel = MasterJobLevel,
                MasterJobFlags = MasterJobFlags,
                IsMogHouseOpen = IsMogHouseOpen,
                StatusEffectIds = StatusEffectIds
            };
        }
    }

    /// <summary>
    /// Thread-safe model maintaining active party composition, pending invites, and member vitals.
    /// </summary>
    public sealed class PartyState
    {
        private readonly object _lock = new object();
        private readonly List<PartyMember> _members = new List<PartyMember>();
        private PartyInvite? _pendingInvite;

        public PartyInvite? PendingInvite
        {
            get
            {
                lock (_lock) return _pendingInvite;
            }
            private set
            {
                lock (_lock) _pendingInvite = value;
            }
        }

        public bool HasPendingInvite => PendingInvite != null;

        /// <summary>
        /// Whether the server says the character is in a party. A party of one counts: when the leader of two leaves,
        /// LandSandBoat passes leadership to the remaining member, who stays in the party alone (#397). A character in no party
        /// has no members here (the server sends none, and an empty S2C 0x0C8 clears them).
        /// </summary>
        public bool IsInParty
        {
            get
            {
                lock (_lock) return _members.Count > 0;
            }
        }

        /// <summary>
        /// Whether the member with this server id leads their party: the leader flag the server sets on that member (GAttr bit 2
        /// of S2C 0x0DD / 0x0E2, bit 2 of an S2C 0x0C8 entry's flags). The leader is not always slot 0: leadership passes to
        /// whoever the leader names or to the next member when the leader leaves (#397).
        /// </summary>
        public bool IsLeaderOf(uint serverId)
        {
            lock (_lock) return serverId != 0 && _members.Any(m => m.ServerId == serverId && m.IsLeader);
        }

        /// <summary>
        /// Whether the character with this server id is in the local player's party or alliance (any of its parties), a
        /// Trust included. Reads the members in place, without the copies <see cref="Members"/> makes, for per-frame use
        /// (the compass, #925).
        /// </summary>
        public bool HasMember(uint serverId)
        {
            lock (_lock)
            {
                if (serverId == 0) return false;
                foreach (var m in _members)
                    if (m.ServerId == serverId) return true;
                return false;
            }
        }

        public IReadOnlyList<PartyMember> Members
        {
            get
            {
                lock (_lock)
                {
                    return _members.Select(m => m.Clone()).ToList();
                }
            }
        }

        private readonly bool?[] _linkshellEquipped = new bool?[2];
        private readonly LinkshellItemLocation?[] _linkshellItems = new LinkshellItemLocation?[2];

        /// <summary>
        /// Records whether linkshell slot 1 or 2 holds a linkshell: S2C 0x0E0 (Group Comlink) on equip and unequip,
        /// and a 0x0CC linkshell message naming one (the answer to C2S 0x0E1 after login or an equip, or a changed message).
        /// </summary>
        public void SetLinkshellEquipped(int slot, bool equipped)
        {
            if (slot is not (1 or 2)) return;
            lock (_lock) _linkshellEquipped[slot - 1] = equipped;
        }

        /// <summary>
        /// S2C 0x0E0 (Group Comlink): where the linkshell item in slot 1 or 2 is held. An item index of 0 means the
        /// slot was unequipped, which clears the location.
        /// </summary>
        public void SetLinkshellItem(int slot, byte itemIndex, ContainerId container)
        {
            if (slot is not (1 or 2)) return;
            bool newlyWorn;
            lock (_lock)
            {
                var item = itemIndex != 0 ? new LinkshellItemLocation(itemIndex, container) : null;
                newlyWorn = item != null && item != _linkshellItems[slot - 1];
                _linkshellEquipped[slot - 1] = item != null;
                _linkshellItems[slot - 1] = item;
            }

            if (newlyWorn) LinkshellItemEquipped?.Invoke(slot);
        }

        /// <summary>
        /// Raised with the slot (1 or 2) when S2C 0x0E0 puts a linkshell item there that the slot did not already hold: the
        /// first 0x0E0 after login and an equip, not the same item sent again at a later zone-in. The retail client asks for
        /// the shell's message (C2S 0x0E1) at exactly these times (local LSB, 2026-12-19, #1417).
        /// </summary>
        public event Action<int>? LinkshellItemEquipped;

        /// <summary>The container and index of the linkshell item in slot 1 or 2, or null when unknown or unequipped.</summary>
        public LinkshellItemLocation? GetLinkshellItem(int slot)
        {
            if (slot is not (1 or 2)) return null;
            lock (_lock) return _linkshellItems[slot - 1];
        }

        private readonly Dictionary<uint, PartyJoinRequest> _joinRequests = new Dictionary<uint, PartyJoinRequest>();

        /// <summary>Raised when a player asks to join the party or withdraws the request (S2C 0x11D).</summary>
        public event Action? JoinRequestsChanged;

        /// <summary>
        /// S2C 0x11D (Party Request): a player asked to join the local player's party (<paramref name="requesting"/>
        /// true) or stopped asking.
        /// </summary>
        public void SetJoinRequest(PartyJoinRequest request, bool requesting)
        {
            lock (_lock)
            {
                if (requesting) _joinRequests[request.ServerId] = request;
                else _joinRequests.Remove(request.ServerId);
            }

            JoinRequestsChanged?.Invoke();
        }

        /// <summary>The players currently asking to join the party, oldest first, copied under the state lock.</summary>
        public PartyJoinRequest[] SnapshotJoinRequests()
        {
            lock (_lock) return _joinRequests.Values.OrderBy(r => r.Timestamp).ToArray();
        }

        /// <summary>Whether a linkshell is known to be equipped in slot 1 or 2 (false until the server has said so).</summary>
        public bool HasLinkshell(int slot)
        {
            if (slot is not (1 or 2)) return false;
            lock (_lock) return _linkshellEquipped[slot - 1] == true;
        }

        public event Action<PartyInvite>? InviteReceived;
        public event Action? InviteCleared;
        public event Action<PartyMember>? MemberJoined;
        public event Action<PartyMember>? MemberUpdated;
        public event Action<uint>? MemberLeft;
        public event Action? PartyDisbanded;

        public void SetPendingInvite(PartyInvite invite)
        {
            ArgumentNullException.ThrowIfNull(invite);
            PendingInvite = invite;
            InviteReceived?.Invoke(invite);
        }

        public void ClearPendingInvite()
        {
            bool hadInvite;
            lock (_lock)
            {
                hadInvite = _pendingInvite != null;
                _pendingInvite = null;
            }

            if (hadInvite)
            {
                InviteCleared?.Invoke();
            }
        }

        /// <summary>
        /// Adds a member or updates it (matched by server id, else name). <paramref name="includeVitals"/> false keeps
        /// the stored HP/MP/TP: roster packets (S2C 0x0C8) carry no vitals and must not zero them.
        /// </summary>
        public void UpsertMember(PartyMember member, bool includeVitals = true)
        {
            ArgumentNullException.ThrowIfNull(member);
            bool isNew = false;
            PartyMember? notifyMember = null;

            lock (_lock)
            {
                var existing = _members.FirstOrDefault(m => m.ServerId == member.ServerId || (m.Name.Equals(member.Name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(member.Name)));
                if (existing != null)
                {
                    existing.ServerId = member.ServerId != 0 ? member.ServerId : existing.ServerId;
                    existing.TargetIndex = member.TargetIndex != 0 ? member.TargetIndex : existing.TargetIndex;
                    if (!string.IsNullOrEmpty(member.Name)) existing.Name = member.Name;
                    // A member list packet (0x0DD / 0x0E2) names the zone only for a member elsewhere and leaves HP, MP,
                    // TP and percentages zeroed then: keep the last real vitals, and a zone of 0 means they are back in
                    // our zone. A roster table (0x0C8, no vitals) lists everyone's zone, kept when non-zero.
                    bool elsewhere = includeVitals && member.ZoneId != 0;
                    if (includeVitals) existing.ZoneId = member.ZoneId;
                    else if (member.ZoneId != 0) existing.ZoneId = member.ZoneId;
                    if (includeVitals && !elsewhere)
                    {
                        existing.Hp = member.Hp;
                        existing.Mp = member.Mp;
                        existing.Tp = member.Tp;
                        existing.Hpp = member.Hpp;
                        existing.Mpp = member.Mpp;
                    }
                    if (member.MainJob != JobId.None) existing.MainJob = member.MainJob;
                    if (member.MainJobLevel > 0) existing.MainJobLevel = member.MainJobLevel;
                    if (member.SubJob != JobId.None) existing.SubJob = member.SubJob;
                    if (member.SubJobLevel > 0) existing.SubJobLevel = member.SubJobLevel;
                    existing.IsLeader = member.IsLeader;
                    existing.MemberNumber = member.MemberNumber;
                    existing.PartyNumber = member.PartyNumber;
                    existing.IsAllianceLeader = member.IsAllianceLeader;
                    existing.IsQuartermaster = member.IsQuartermaster;
                    existing.IsAllianceQuartermaster = member.IsAllianceQuartermaster;
                    // The roster table (0x0C8) has no level sync or master fields: keep the last ones from a member list.
                    if (includeVitals)
                    {
                        existing.IsLevelSynced = member.IsLevelSynced;
                        existing.MasterJobLevel = member.MasterJobLevel;
                        existing.MasterJobFlags = member.MasterJobFlags;
                        existing.IsMogHouseOpen = member.IsMogHouseOpen;
                    }
                    notifyMember = existing.Clone();
                }
                else
                {
                    var clone = member.Clone();
                    _members.Add(clone);
                    isNew = true;
                    notifyMember = clone;
                }
            }

            if (member.IsLeader)
            {
                // The leader flag moved to this member: a member list packet for the old leader may not follow.
                lock (_lock)
                {
                    foreach (var other in _members)
                    {
                        if (other.ServerId != member.ServerId && other.PartyNumber == member.PartyNumber) other.IsLeader = false;
                    }
                }
            }

            if (isNew && notifyMember != null)
            {
                MemberJoined?.Invoke(notifyMember);
            }
            else if (notifyMember != null)
            {
                MemberUpdated?.Invoke(notifyMember);
            }
        }

        /// <summary>
        /// Updates a known member's vitals (S2C 0x0DF, sent to the party whenever a member's HP/MP/TP change).
        /// Returns false when the id is not a party member.
        /// </summary>
        public bool UpdateVitals(uint serverId, uint hp, uint mp, uint tp, byte hpp, byte mpp)
        {
            PartyMember? updated = null;
            lock (_lock)
            {
                var existing = _members.FirstOrDefault(m => m.ServerId == serverId);
                if (existing != null)
                {
                    existing.Hp = hp;
                    existing.Mp = mp;
                    existing.Tp = tp;
                    existing.Hpp = hpp;
                    existing.Mpp = mpp;
                    updated = existing.Clone();
                }
            }
            if (updated == null) return false;
            MemberUpdated?.Invoke(updated);
            return true;
        }

        /// <summary>
        /// Replaces a party member's status effect ids (S2C 0x076). Returns false when the id is not a party member.
        /// </summary>
        public bool UpdateStatusEffects(uint serverId, IReadOnlyList<ushort> statusIds)
        {
            ArgumentNullException.ThrowIfNull(statusIds);
            PartyMember? updated = null;
            lock (_lock)
            {
                var existing = _members.FirstOrDefault(m => m.ServerId == serverId);
                if (existing != null)
                {
                    existing.StatusEffectIds = statusIds;
                    updated = existing.Clone();
                }
            }
            if (updated == null) return false;
            MemberUpdated?.Invoke(updated);
            return true;
        }

        /// <summary>
        /// Removes every member whose server id is not listed: the group table (S2C 0x0C8) always lists the whole
        /// party or alliance, so anyone missing from it has left.
        /// </summary>
        public void RetainMembers(IReadOnlyCollection<uint> serverIds)
        {
            ArgumentNullException.ThrowIfNull(serverIds);
            List<uint> removed;
            bool disbanded;
            lock (_lock)
            {
                removed = _members.Where(m => !serverIds.Contains(m.ServerId)).Select(m => m.ServerId).ToList();
                _members.RemoveAll(m => !serverIds.Contains(m.ServerId));
                disbanded = DisbandTrustOnlyParty(removed);
            }
            foreach (uint id in removed) MemberLeft?.Invoke(id);
            if (disbanded) PartyDisbanded?.Invoke();
        }

        /// <summary>
        /// A Trust left (released, or dismissed) and no other player is left with the character: the party the Trusts formed is
        /// gone, so the character is Solo again rather than in a party of one (#397). Call under the lock; adds the last
        /// member to <paramref name="removed"/> and returns whether it cleared the party.
        /// </summary>
        private bool DisbandTrustOnlyParty(List<uint> removed)
        {
            if (_members.Count > 1 || !removed.Exists(id => id >= PartyMember.FirstNonPlayerId)) return false;
            removed.AddRange(_members.Select(m => m.ServerId));
            _members.Clear();
            return true;
        }

        /// <summary>
        /// Drops every Trust from the party (#373), raising <see cref="MemberLeft"/> for each; returns how many left.
        /// Trusts never survive a zone change: LandSandBoat dismisses them as the character leaves the zone (C2S 0x05E
        /// <c>ClearTrusts</c>, <c>CZoneEntities::DecreaseZoneCounter</c>) and only flags a party reload, which runs while the
        /// character is already zoning, so the updated group table never reaches the client; a party the Trusts formed is
        /// disbanded there too (<c>charutils::ReloadParty</c>: <c>IsFormedByTrusts</c> with no Trusts left), and on the new
        /// zone's GAMEOK the server sends a group table only when the character is still in a player party. The client
        /// therefore drops the Trusts itself at zone-in; a remaining player party is then rebuilt from the server's packets.
        /// Behaviour referenced from LandSandBoat (https://github.com/LandSandBoat/server, src/map/entities/char_entity.cpp,
        /// src/map/zone_entities.cpp, src/map/utils/charutils.cpp, src/map/packets/c2s/0x00c_gameok.cpp).
        /// </summary>
        public int RemoveTrusts()
        {
            List<uint> removed;
            int trusts;
            bool disbanded = false;
            lock (_lock)
            {
                removed = _members.Where(m => m.IsTrust).Select(m => m.ServerId).ToList();
                if (removed.Count == 0) return 0;
                _members.RemoveAll(m => m.IsTrust);
                trusts = removed.Count;
                // A party the Trusts formed is disbanded by the server (above), and a party of one now counts as a party
                // (<see cref="IsInParty"/>), so the character left alone with no other player is back to Solo.
                if (_members.Count <= 1)
                {
                    removed.AddRange(_members.Select(m => m.ServerId));
                    _members.Clear();
                    disbanded = true;
                }
            }
            foreach (uint id in removed) MemberLeft?.Invoke(id);
            if (disbanded) PartyDisbanded?.Invoke();
            return trusts;
        }

        /// <summary>
        /// The members of one party of the alliance (<see cref="PartyMember.PartyNumber"/>), in slot order.
        /// </summary>
        public IReadOnlyList<PartyMember> GetPartyMembers(byte partyNumber)
        {
            lock (_lock)
            {
                return _members.Where(m => m.PartyNumber == partyNumber).OrderBy(m => m.MemberNumber).Select(m => m.Clone()).ToList();
            }
        }

        public void RemoveMember(uint serverId)
        {
            bool removed = false, disbanded = false;
            var left = new List<uint>();
            lock (_lock)
            {
                int index = _members.FindIndex(m => m.ServerId == serverId);
                if (index >= 0)
                {
                    _members.RemoveAt(index);
                    removed = true;
                    left.Add(serverId);
                    disbanded = DisbandTrustOnlyParty(left);
                }
            }

            if (removed)
            {
                foreach (uint id in left) MemberLeft?.Invoke(id);
                if (disbanded) PartyDisbanded?.Invoke();
            }
        }

        public void ClearParty()
        {
            bool hadMembers;
            lock (_lock)
            {
                hadMembers = _members.Count > 0;
                _members.Clear();
            }

            if (hadMembers)
            {
                PartyDisbanded?.Invoke();
            }
        }
    }
}

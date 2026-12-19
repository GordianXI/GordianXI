// src/Gordian.Core/World/SocialState.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.Core.Network.Packets;

namespace Gordian.Core.World
{
    /// <summary>
    /// One slot of the delivery box (S2C 0x04B <c>GP_POST_BOX_STATE</c>): the item, the other party and the slot's state.
    /// </summary>
    /// <param name="Box">The box the slot is in.</param>
    /// <param name="Slot">The slot, 0-7.</param>
    /// <param name="Stat">The slot's state.</param>
    /// <param name="Name">The sender of an incoming item or the recipient of an outgoing one.</param>
    /// <param name="ItemId">The item.</param>
    /// <param name="Quantity">The quantity.</param>
    /// <param name="Kind">The item kind word.</param>
    /// <param name="RequestId">The request id of the box state.</param>
    /// <param name="RequestTime">The request time of the box state.</param>
    /// <param name="ExtData">The item's 28 bytes of extra data.</param>
    public sealed record DeliverySlot(DeliveryBox Box, int Slot, DeliveryItemStat Stat, string Name, ushort ItemId, uint Quantity,
        int Kind, uint RequestId, uint RequestTime, byte[] ExtData)
    {
        /// <summary>The retail client disables Return for items from the Auction House, whose sender starts with "AH".</summary>
        public bool CanReturn => !Name.StartsWith("AH", StringComparison.Ordinal);

        /// <summary>
        /// The box state's last word. On gil the Auction House pays out it holds the item sold (low 16 bits) and, for a stack,
        /// how many (the next 8; LandSandBoat <c>s2c/0x04b_pbx_result.cpp</c>); retail's "The money the buyer paid for the fire
        /// crystal you put on auction" line reads it (local LSB, 2026-12-15, #1153: 0x00001000 = item 4096).
        /// </summary>
        public int StateWord { get; init; }

        /// <summary>The item the Auction House sold for this gil, 0 for anything else.</summary>
        public ushort SoldItemId => ItemId == InventoryState.GilItemId && !CanReturn ? (ushort)(StateWord & 0xFFFF) : (ushort)0;

        /// <summary>How many of <see cref="SoldItemId"/> were sold, 0 or 1 for a single one.</summary>
        public int SoldCount => (StateWord >> 16) & 0xFF;
    }

    /// <summary>The last answer of the delivery box (S2C 0x04B), with its raw codes.</summary>
    public sealed record DeliveryResponse(DeliveryCommand Command, DeliveryBox Box, int Slot, int ItemWorkNo, DeliveryResultCode Result,
        int ResParam1, int ResParam2, int ResParam3)
    {
        public bool Succeeded => Result == DeliveryResultCode.Success;

        /// <summary>The item the answer names, 0 for none. A finished Get, Clear or Reject still names it, with the slot's state emptied.</summary>
        public ushort ItemId { get; init; }

        /// <summary>How many of <see cref="ItemId"/> (the amount, for gil).</summary>
        public uint Quantity { get; init; }
    }

    /// <summary>
    /// The delivery box: eight slots of the incoming box and eight of the outgoing box as the server last described them
    /// (S2C 0x04B), the item counts of a check, the last answer, and whether a recipient name was found. LandSandBoat
    /// answers every command, so the state follows the answers, not the requests.
    /// </summary>
    public sealed class DeliveryBoxState
    {
        public const int SlotsPerBox = SocialPacketBuilder.DeliverySlotCount;

        private readonly object _lock = new();
        private readonly DeliverySlot?[] _incoming = new DeliverySlot?[SlotsPerBox];
        private readonly DeliverySlot?[] _outgoing = new DeliverySlot?[SlotsPerBox];

        /// <summary>Raised whenever an answer changed the state.</summary>
        public event Action? Changed;

        /// <summary>
        /// Raised with every answer, in the order the server sent them and after the state took it. The delivery box windows
        /// send one command at a time and wait here for its answer.
        /// </summary>
        public event Action<DeliveryResponse>? Answered;

        /// <summary>The last answer of the server, or null.</summary>
        public DeliveryResponse? LastResponse { get; private set; }

        /// <summary>The number of items in the incoming box from the last check (-1 before one).</summary>
        public int IncomingCount { get; private set; } = -1;

        /// <summary>The number of items in the outgoing box from the last check (-1 before one).</summary>
        public int OutgoingCount { get; private set; } = -1;

        /// <summary>
        /// The mode the server confirmed: the outgoing box after DeliOpen, the incoming box after PostOpen, None after
        /// PostalClose or before any.
        /// </summary>
        public DeliveryBox OpenBox { get; private set; } = DeliveryBox.None;

        /// <summary>The last recipient name the server confirmed with a query, or null.</summary>
        public string? LastQueriedName { get; private set; }

        /// <summary>The result of the last recipient query: true when the name exists. Null before a query.</summary>
        public bool? LastQueryFound { get; private set; }

        /// <summary>The slot of a box (0-7), or null when it is empty or unknown.</summary>
        public DeliverySlot? GetSlot(DeliveryBox box, int slot)
        {
            if (slot < 0 || slot >= SlotsPerBox) return null;
            lock (_lock) return BoxSlots(box)?[slot];
        }

        /// <summary>A copy of the filled slots of a box.</summary>
        public IReadOnlyList<DeliverySlot> SnapshotSlots(DeliveryBox box)
        {
            lock (_lock) return BoxSlots(box)?.Where(s => s != null).Select(s => s!).ToArray() ?? System.Array.Empty<DeliverySlot>();
        }

        private DeliverySlot?[]? BoxSlots(DeliveryBox box) => box switch
        {
            DeliveryBox.Incoming => _incoming,
            DeliveryBox.Outgoing => _outgoing,
            _ => null
        };

        /// <summary>Applies an S2C 0x04B answer.</summary>
        public void Apply(in S2C_0x04B_PbxResult result)
        {
            if (!result.IsValid) return;
            var box = (DeliveryBox)result.BoxNo;
            var code = result.ResultCode;
            bool ok = code is DeliveryResultCode.Success or DeliveryResultCode.Interim;

            DeliveryResponse response;
            lock (_lock)
            {
                LastResponse = response = new DeliveryResponse(result.Command, box, result.PostWorkNo, result.ItemWorkNo, code,
                    result.ResParam1, result.ResParam2, result.ResParam3)
                {
                    ItemId = result.ItemId,
                    Quantity = result.Quantity,
                };

                switch (result.Command)
                {
                    case DeliveryCommand.Check when ok:
                        if (box == DeliveryBox.Incoming) IncomingCount = result.ResParam2;
                        else if (box == DeliveryBox.Outgoing) OutgoingCount = result.ResParam3;
                        break;
                    case DeliveryCommand.DeliOpen when ok:
                        OpenBox = DeliveryBox.Outgoing;
                        System.Array.Clear(_outgoing); // what it holds follows with the next COM_WORK
                        break;
                    case DeliveryCommand.PostOpen when ok:
                        OpenBox = DeliveryBox.Incoming;
                        System.Array.Clear(_incoming);
                        break;
                    case DeliveryCommand.Confirm when code == DeliveryResultCode.Success && result.PostWorkNo >= 0 && result.PostWorkNo < SlotsPerBox:
                        // A delivered item leaves the outgoing box; the answer names the slot but no box.
                        _outgoing[result.PostWorkNo] = null;
                        break;
                    case DeliveryCommand.PostalClose when ok:
                        OpenBox = DeliveryBox.None;
                        break;
                    case DeliveryCommand.Query:
                        LastQueryFound = code == DeliveryResultCode.Success;
                        break;
                }

                var slots = BoxSlots(box);
                if (slots != null && result.PostWorkNo >= 0 && result.PostWorkNo < SlotsPerBox && result.HasItemState && ok)
                {
                    // An empty state is an empty slot, also after a finished Get / Clear / Reject: the server resends the item
                    // with the state cleared.
                    var stat = result.Stat;
                    slots[result.PostWorkNo] = stat == DeliveryItemStat.None
                        ? null
                        : new DeliverySlot(box, result.PostWorkNo, stat, result.GetName(), result.ItemId, result.Quantity, result.Kind,
                            result.RequestId, result.RequestTime, result.ExtData.ToArray()) { StateWord = result.StateWord };
                }
            }

            Changed?.Invoke();
            Answered?.Invoke(response);
        }

        /// <summary>Records the name of a recipient query (the packet that answers carries no name).</summary>
        public void NoteQuery(string name)
        {
            lock (_lock)
            {
                LastQueriedName = name;
                LastQueryFound = null;
            }
        }

        /// <summary>Forgets everything (zone change or logout).</summary>
        public void Clear()
        {
            lock (_lock)
            {
                System.Array.Clear(_incoming);
                System.Array.Clear(_outgoing);
                IncomingCount = -1;
                OutgoingCount = -1;
                OpenBox = DeliveryBox.None;
                LastResponse = null;
                LastQueriedName = null;
                LastQueryFound = null;
            }
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// The character's blacklist (S2C 0x041 pages and 0x042 edits). LandSandBoat sends the list at every login; retail
    /// drops everything a listed player says or does in the log: their messages (S2C 0x009 with <c>Attr</c> 0x10), chat
    /// (0x017) and emotes (0x05A), and refuses a tell to them (#1416).
    /// </summary>
    /// <remarks>
    /// Entries are keyed by name: LandSandBoat's 0x041 pages carry the character id but its 0x042 answers the account
    /// id, so an id never ties an edit to a page's entry (#1359). The character id is kept only from a page; a name added
    /// by an edit has none until the next list, and <c>PacketParser</c> matches a 0x009 sender by its entity's name.
    /// </remarks>
    public sealed class BlacklistState
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, uint> _entries = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Raised when the list changed.</summary>
        public event Action? Changed;

        /// <summary>
        /// Raised for every S2C 0x042 after it is applied: the mode and the entry's name, or
        /// <see cref="BlacklistEditMode.Error"/> and an empty name when the server refused an edit (it names no edit).
        /// </summary>
        public event Action<BlacklistEditMode, string>? Edited;

        /// <summary>True once the last page of the list arrived.</summary>
        public bool IsComplete { get; private set; }

        /// <summary>The number of names on the list.</summary>
        public int Count
        {
            get { lock (_lock) return _entries.Count; }
        }

        /// <summary>Whether the character with this id is on the list as a 0x041 page gave it.</summary>
        public bool IsBlacklisted(uint characterId)
        {
            if (characterId == 0) return false;
            lock (_lock) return _entries.ContainsValue(characterId);
        }

        /// <summary>Whether a character of this name (case-insensitive) is blacklisted.</summary>
        public bool IsBlacklisted(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            lock (_lock) return _entries.ContainsKey(name);
        }

        /// <summary>A copy of the entries, sorted by name; the id is 0 for a name added since the last list.</summary>
        public IReadOnlyList<(uint Id, string Name)> Snapshot()
        {
            lock (_lock) return _entries.Select(e => (e.Value, e.Key)).OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        }

        /// <summary>Applies an S2C 0x041 page.</summary>
        public void Apply(in S2C_0x041_BlackList page)
        {
            if (!page.IsValid) return;
            lock (_lock)
            {
                if (page.ResetsList)
                {
                    _entries.Clear();
                    IsComplete = false;
                }
                for (int i = 0; i < page.Count; i++)
                {
                    uint id = page.GetId(i);
                    string name = page.GetName(i);
                    if (id == 0 || name.Length == 0) continue;
                    // The page's spelling wins over a name typed in another case: the dictionary ignores case and keeps
                    // an old key on a plain set, and LandSandBoat's list of 1 to 11 names doesn't reset the list (#1410).
                    _entries.Remove(name);
                    _entries[name] = id;
                }
                if (page.IsLastPage) IsComplete = true;
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// Applies an S2C 0x042 edit by its name: an add lists the name once (keeping a page's character id), a delete
        /// removes it. The edit's id is not used (LandSandBoat sends the account id there).
        /// </summary>
        public void Apply(in S2C_0x042_BlackEdit edit)
        {
            if (!edit.IsValid) return;
            if (edit.Mode == BlacklistEditMode.Error)
            {
                Edited?.Invoke(edit.Mode, string.Empty);
                return;
            }

            string name = edit.GetName();
            if (name.Length > 0)
            {
                lock (_lock)
                {
                    if (edit.Mode == BlacklistEditMode.Add) _entries.TryAdd(name, 0);
                    else _entries.Remove(name);
                }
            }
            Changed?.Invoke();
            Edited?.Invoke(edit.Mode, name);
        }

        /// <summary>Forgets the list (logout).</summary>
        public void Clear()
        {
            lock (_lock)
            {
                _entries.Clear();
                IsComplete = false;
            }
            Changed?.Invoke();
        }
    }

    /// <summary>The last world pass answer (S2C 0x059).</summary>
    public sealed record FriendPassInfo(int UsesLeft, int HoursLeft, int Price, string Pass, byte Type);

    /// <summary>The last <c>/itemsearch</c> answer (S2C 0x049) and where the client found the item.</summary>
    /// <param name="ItemId">The item the server found, 0 for none (ignored when <paramref name="IsAsync"/>).</param>
    /// <param name="ItemName">The echoed search text.</param>
    /// <param name="IsAsync">The server asked for the search by name over several frames.</param>
    /// <param name="Containers">The containers that hold <paramref name="ItemId"/>, with the counts, from <see cref="InventoryState"/>.</param>
    public sealed record ItemSearchResult(ushort ItemId, string ItemName, bool IsAsync, IReadOnlyList<(ContainerId Container, uint Count)> Containers);

    /// <summary>A party or alliance member's position on the map (S2C 0x0A0).</summary>
    public sealed record MapGroupPosition(uint ServerId, short ZoneId, Vector3 Position, DateTime ReceivedUtc);

    /// <summary>
    /// The state the social packets fill that is not the delivery box or the blacklist: the world pass vendor, the last
    /// <c>/itemsearch</c>, the party's server-side group id (S2C 0x0E1) and the party map positions (S2C 0x0A0), and the
    /// linkshell concierge (S2C 0x048).
    /// </summary>
    public sealed class SocialState
    {
        private readonly object _lock = new();
        private readonly Dictionary<uint, MapGroupPosition> _mapGroup = new();
        private readonly ConciergeLinkshell?[] _concierge = new ConciergeLinkshell?[16];

        public event Action<FriendPassInfo>? FriendPassReceived;
        public event Action<ItemSearchResult>? ItemSearchReceived;
        public event Action<uint>? GroupIdReceived;
        public event Action<MapGroupPosition>? MapGroupReceived;
        public event Action? ConciergeChanged;

        /// <summary>The last world pass answer, or null.</summary>
        public FriendPassInfo? LastFriendPass { get; private set; }

        /// <summary>The last <c>/itemsearch</c> answer, or null.</summary>
        public ItemSearchResult? LastItemSearch { get; private set; }

        /// <summary>The party's server-side group id from the last S2C 0x0E1 (0 outside a party); null before an answer.</summary>
        public uint? GroupId { get; private set; }

        /// <summary>The concierge slot of the character's own listing (S2C 0x048 header), or -1.</summary>
        public int ConciergeOwnSlot { get; private set; } = -1;

        /// <summary>Days since the character's listing was posted (S2C 0x048 header).</summary>
        public int ConciergePostedDays { get; private set; }

        public void SetFriendPass(FriendPassInfo info)
        {
            lock (_lock) LastFriendPass = info;
            FriendPassReceived?.Invoke(info);
        }

        public void SetItemSearch(ItemSearchResult result)
        {
            lock (_lock) LastItemSearch = result;
            ItemSearchReceived?.Invoke(result);
        }

        public void SetGroupId(uint groupId)
        {
            lock (_lock) GroupId = groupId;
            GroupIdReceived?.Invoke(groupId);
        }

        public void SetMapGroup(MapGroupPosition position)
        {
            lock (_lock) _mapGroup[position.ServerId] = position;
            MapGroupReceived?.Invoke(position);
        }

        /// <summary>The map positions of the party and alliance members the server last sent.</summary>
        public IReadOnlyList<MapGroupPosition> SnapshotMapGroup()
        {
            lock (_lock) return _mapGroup.Values.ToArray();
        }

        /// <summary>Forgets the party map positions (a new zone; the server sends them again on request).</summary>
        public void ClearMapGroup()
        {
            lock (_lock) _mapGroup.Clear();
        }

        /// <summary>The concierge listing in slot <paramref name="slot"/> (0-15), or null.</summary>
        public ConciergeLinkshell? GetConciergeLinkshell(int slot)
        {
            if (slot < 0 || slot >= _concierge.Length) return null;
            lock (_lock) return _concierge[slot];
        }

        /// <summary>Applies an S2C 0x048 packet of either form.</summary>
        public void ApplyConcierge(in S2C_0x048_LinkConcierge packet)
        {
            if (!packet.IsValid) return;
            lock (_lock)
            {
                if (packet.IsHeader)
                {
                    ConciergeOwnSlot = packet.Registered ? packet.SlotIndex : -1;
                    ConciergePostedDays = packet.PostedDays;
                }
                else
                {
                    for (int i = 0; i < S2C_0x048_LinkConcierge.RecordSlots; i++)
                    {
                        if (packet.TryGetLinkshell(i, out var linkshell) && linkshell.SlotIndex < _concierge.Length)
                        {
                            _concierge[linkshell.SlotIndex] = linkshell;
                        }
                    }
                }
            }
            ConciergeChanged?.Invoke();
        }
    }
}

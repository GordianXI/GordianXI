// src/Gordian.Core/World/ProgressionState.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Network.Packets;

namespace Gordian.Core.World
{
    /// <summary>
    /// Snapshot data structure for an active cutscene or NPC dialogue event.
    /// </summary>
    public sealed record CutsceneEventInfo(
        uint UniqueNo,
        ushort ActIndex,
        ushort EventNum,
        ushort EventPara,
        ushort Mode,
        int[] NumericParams,
        string[] StringParams,
        uint[] DataParams,
        bool FromZoneIn = false,
        ushort EventNum2 = 0,
        ushort EventPara2 = 0,
        bool HasEventNum2 = false
    )
    {
        /// <summary>
        /// The number the event DAT is loaded by. S2C 0x032 / 0x034 carry a second event number (<c>EventNum2</c>); the
        /// retail client loads the event data from <c>EventNum2 + 1000</c> when the zone's sub number is 1000-1299 (an
        /// instance) or when the two numbers differ, and from <c>EventNum</c> otherwise (XiPackets 0x0032).
        /// LandSandBoat sets <c>EventNum2</c> to the zone, or to the event's text table on 0x034.
        /// </summary>
        public ushort GetEventFileNumber(ushort zoneSubNo)
        {
            if (!HasEventNum2) return EventNum;
            bool offset = (zoneSubNo >= 1000 && zoneSubNo <= 1299) || EventNum != EventNum2;
            return offset ? (ushort)(EventNum2 + 1000) : EventNum;
        }
    }

    /// <summary>
    /// A zone dialog message the server asked the client to print (S2C 0x036 / 0x02A / 0x027 / 0x043 / 0x03B): the
    /// message id into the zone's dialog table, the entity it is about, the numbers the text substitutes, and how to show
    /// it. <see cref="Strings"/> holds the strings the text's 0x1C n codes read (0x027's String1 / String2, 0x043's name),
    /// null for the packets without any.
    /// </summary>
    public sealed record DialogMessageInfo(
        ushort MessageId,
        uint UniqueNo,
        ushort ActIndex,
        bool HideName,
        byte Type,
        int[] Numbers,
        string Name,
        string[]? Strings = null
    );

    /// <summary>
    /// A Mog House furniture or plant operation result (S2C 0x0FA): the furnishing's item id, what happened, and
    /// where the item is held.
    /// </summary>
    public sealed record MyRoomOperationInfo(ushort ItemId, MyRoomOperationResult Result, byte ItemIndex, ContainerId Container);

    /// <summary>
    /// Thread-safe active state container for character story progression, key items,
    /// missions, merits, job points, Records of Eminence, mog house, conquest, and minigames.
    /// </summary>
    public sealed partial class ProgressionState
    {
        private readonly object _lock = new object();

        #region Cutscene & Dialog Event State

        public CutsceneEventInfo? ActiveEvent { get; private set; }
        public bool IsInEvent => ActiveEvent != null;

        private bool _eventRunning;

        /// <summary>
        /// Whether the active event's script runs: the event VM started it (<see cref="MarkEventRunning"/>) once the NPCs
        /// it names were in the zone, and it has not ended. False while the start still waits for them. Retail sends no
        /// C2S 0x015 while it holds (#991).
        /// </summary>
        public bool IsEventRunning
        {
            get { lock (_lock) return _eventRunning && ActiveEvent != null; }
        }

        /// <summary>
        /// Called by the event VM (<c>EventDialogController</c>) when it starts running <paramref name="info"/>; ignored
        /// when that is no longer the active event. <see cref="EndEvent()"/> and the client's end of that event
        /// (<see cref="EndEvent(uint, ushort)"/>) clear it.
        /// </summary>
        public void MarkEventRunning(CutsceneEventInfo info)
        {
            lock (_lock)
            {
                // A 0x05C / 0x05D replaces ActiveEvent with a copy, so the event is matched by its actor and number.
                if (ActiveEvent is { } active && active.UniqueNo == info.UniqueNo && active.EventNum == info.EventNum && active.EventPara == info.EventPara)
                {
                    _eventRunning = true;
                }
            }
        }

        #endregion

        #region Key Items (Scenario Items)

        // 64 DWORDs per table = 2048 key items per table
        private readonly Dictionary<ushort, uint[]> _acquiredKeyItems = new Dictionary<ushort, uint[]>();
        private readonly Dictionary<ushort, uint[]> _seenKeyItems = new Dictionary<ushort, uint[]>();

        #endregion

        #region Story & Missions

        public uint NationId { get; private set; }
        public uint NationMissionId { get; private set; }
        public uint ExpansionRotZ { get; private set; }
        public uint ExpansionCoP { get; private set; }
        public uint ExpansionCoP2 { get; private set; }
        public ushort ExpansionAddons { get; private set; }
        public ushort TalesBeginning { get; private set; }
        public uint ExpansionSoA { get; private set; }
        public uint ExpansionRoV { get; private set; }

        /// <summary>The Voracious Resurgence mission (S2C 0x056 port 0xFFFE); bit 31 means missions were completed with none active.</summary>
        public uint ExpansionTvr { get; private set; }

        // The quest log bit tables (S2C 0x056 ports 0x30-0x108), 8 words per packet.
        private readonly uint[] _questOffer = new uint[MissionPorts.QuestOfferWords];
        private readonly uint[] _questComplete = new uint[MissionPorts.QuestCompleteWords];
        private readonly uint[] _missionComplete = new uint[MissionPorts.MissionCompleteWords];
        private uint _missionReceivedBits;

        /// <summary>True once every port of the quest log arrived (the retail client's <c>RecBitFlag</c> reaches 0x83FFFFFF).</summary>
        public bool QuestLogComplete
        {
            get { lock (_lock) return _missionReceivedBits == MissionPorts.AllReceived; }
        }

        /// <summary>Bits of the ports received so far; see <see cref="MissionPorts.ReceivedBit"/>.</summary>
        public uint MissionReceivedBits
        {
            get { lock (_lock) return _missionReceivedBits; }
        }

        /// <summary>Whether the quest is currently offered/active (bit <paramref name="questId"/> of the area's QuestOffer block).</summary>
        public bool IsQuestActive(QuestLogArea area, int questId) => TestBit(_questOffer, area, questId);

        /// <summary>Whether the quest is complete (bit <paramref name="questId"/> of the area's QuestComplete block).</summary>
        public bool IsQuestComplete(QuestLogArea area, int questId) => TestBit(_questComplete, area, questId);

        /// <summary>
        /// Whether bit <paramref name="bit"/> of the MissionComplete table is set. Words 0-15 hold the nation, treasure and
        /// Wings of the Goddess mission bits (ports 0xD0 and 0xD8, 8 words each) and words 16-31 the campaign bits.
        /// </summary>
        public bool IsMissionComplete(int bit)
        {
            if (bit < 0 || bit >= MissionPorts.MissionCompleteWords * 32) return false;
            lock (_lock) return (_missionComplete[bit >> 5] & (1u << (bit & 31))) != 0;
        }

        /// <summary>Copies a block of a quest log table (the QuestOffer, QuestComplete or MissionComplete words) into <paramref name="destination"/>.</summary>
        public int CopyMissionTable(MissionTable table, Span<uint> destination)
        {
            lock (_lock)
            {
                uint[]? src = table switch
                {
                    MissionTable.QuestOffer => _questOffer,
                    MissionTable.QuestComplete => _questComplete,
                    MissionTable.MissionComplete => _missionComplete,
                    _ => null
                };
                if (src == null) return 0;
                int n = Math.Min(src.Length, destination.Length);
                src.AsSpan(0, n).CopyTo(destination);
                return n;
            }
        }

        private bool TestBit(uint[] table, QuestLogArea area, int questId)
        {
            if (questId < 0 || questId >= 256) return false;
            int word = ((int)area * 8) + (questId >> 5);
            lock (_lock) return word < table.Length && (table[word] & (1u << (questId & 31))) != 0;
        }

        #endregion

        #region Merits & Job Points

        private readonly Dictionary<ushort, (byte Next, byte Count)> _merits = new Dictionary<ushort, (byte, byte)>();
        private readonly Dictionary<(int JobNo, int Index), (int Next, int Level)> _jobPoints = new Dictionary<(int, int), (int, int)>();

        #endregion

        #region Records of Eminence (RoE)

        private readonly Dictionary<ushort, uint> _activeRoeObjectives = new Dictionary<ushort, uint>();
        private readonly (ushort Id, uint Progress)[] _roeSlots = new (ushort, uint)[S2C_0x111_RoeActiveLog.MaxEntries];
        private readonly byte[] _completedRoeBits = new byte[S2C_0x112_RoeLog.ChunkSize * S2C_0x112_RoeLog.ChunkCount]; // 4096 records

        #endregion

        #region Mog House

        public bool IsInMogHouse { get; internal set; }
        public bool MogMenuPending { get; internal set; }
        public byte LastMyRoomResult { get; private set; }

        /// <summary>The last furniture or plant operation result in the Mog House (S2C 0x0FA), or null.</summary>
        public MyRoomOperationInfo? LastMyRoomOperation { get; private set; }

        #endregion

        #region Conquest & Besieged

        public byte ConquestBalance { get; private set; }
        public byte ConquestAlliance { get; private set; }
        public uint ConquestPoints { get; private set; }
        public uint ImperialStanding { get; private set; }
        public byte ConquestNextTally { get; private set; }

        /// <summary>
        /// The region the character is in (S2C 0x05E bytes 130-135 and 144): San d'Oria's, Bastok's, Windurst's and the
        /// beastmen's share of all four influences, and the three nations' shares among themselves, in percent. All zero
        /// outside a conquest region.
        /// </summary>
        public ConquestInfluence ConquestCurrentRegion { get; private set; }
        public byte AstralCandescence { get; private set; }
        public byte AlZahbiOrders { get; private set; }
        public BesiegedStronghold MamookStronghold { get; private set; }
        public BesiegedStronghold HalvungStronghold { get; private set; }
        public BesiegedStronghold ArrapagoStronghold { get; private set; }
        private readonly ConquestRegion[] _regions = new ConquestRegion[S2C_0x05E_Conquest.RegionCount];

        #endregion

        #region Fishing Mini-Game

        public bool IsFishingActive { get; private set; }
        public ushort FishStamina { get; private set; }
        public ushort FishTimeRemaining { get; private set; }
        public ushort FishRegen { get; private set; }
        public ushort FishArrowDamage { get; private set; }
        public byte FishAnglerSense { get; private set; }
        public uint FishIntuition { get; private set; }

        #endregion

        #region Chocobo Racing

        /// <summary>Quinella pairs on a toteboard: 8 entrants choose 2.</summary>
        public const int ToteboardPairCount = 28;

        /// <summary>The last toteboard's slot index (usually mirrors the C2S 0x09B param).</summary>
        public uint ToteboardSlotIndex { get; private set; }

        /// <summary>The last toteboard's race ident: <c>(grade &lt;&lt; 18) | raceNumber</c>.</summary>
        public uint ToteboardIdent { get; private set; }

        private readonly ushort[] _toteboardOdds = new ushort[ToteboardPairCount];

        #endregion

        #region Unity Concord

        /// <summary>Whether S2C 0x110 has arrived, so the RoE Unity rotation below is known.</summary>
        public bool UnityReceived { get; private set; }

        public uint UnitySparks { get; private set; }
        public ushort UnityDeeds { get; private set; }
        public ushort UnityPlaudits { get; private set; }
        public byte RoEUnityShared { get; private set; }
        public byte RoEUnityLeader { get; private set; }

        /// <summary>Unity rankings for the previous (index 0) and current (index 1) week from S2C 0x063 type 0x07.</summary>
        public UnityWeekInfo[] UnityWeeks { get; } = { new UnityWeekInfo(), new UnityWeekInfo() };

        #endregion

        #region Misc Data (S2C 0x063)

        public ushort LimitPoints { get; private set; }
        public int MeritPoints { get; private set; }
        public byte MaxMeritPoints { get; private set; }
        public int BluSpellPointBonus { get; private set; }
        public bool CanUseMeritMode { get; private set; }
        public bool XpCappedOrMeritMode { get; private set; }
        public bool MeritModeEnabled { get; private set; }

        /// <summary>Whether job points are unlocked (S2C 0x063 type 0x05).</summary>
        public bool JobPointsUnlocked { get; private set; }

        private readonly (ushort Capacity, ushort Points, ushort Spent)[] _jobPointTotals =
            new (ushort, ushort, ushort)[S2C_0x063_MiscData.JobPointJobCount];

        private readonly uint[] _teleportMasks = new uint[S2C_0x063_MiscData.TeleportMaskWordCount];

        #endregion

        #region Events

        public event Action<CutsceneEventInfo>? EventStarted;
        public event Action? EventEnded;

        /// <summary>A zone dialog message to print (S2C 0x036 / 0x02A).</summary>
        public event Action<DialogMessageInfo>? DialogMessageReceived;

        /// <summary>The server answered a pending event update (S2C 0x052 mode 1): the event script may go on.</summary>
        public event Action? EventUpdateAcknowledged;

        /// <summary>
        /// New numbers for the running event (S2C 0x05C): the eight values the client copies into the event work zone from
        /// index 2, where the event scripts read their parameters.
        /// </summary>
        public event Action<int[]>? EventNumbersUpdated;

        /// <summary>New strings for the running event (S2C 0x05D): the four strings the 0x1C n dialog codes read.</summary>
        public event Action<string[]>? EventStringsUpdated;

        /// <summary>The server cancelled the running event (S2C 0x052 mode 2).</summary>
        public event Action? EventCancelledByServer;
        public event Action? KeyItemsUpdated;
        public event Action? MissionsUpdated;
        public event Action? MeritsUpdated;
        public event Action? JobPointsUpdated;
        public event Action? RecordsOfEminenceUpdated;
        public event Action? MogHouseUpdated;

        /// <summary>The server asked for the moogle's menu (S2C 0x02E, sent when the moogle is talked to).</summary>
        public event Action? MogMenuOpened;

        /// <summary>A furniture or plant operation result arrived (S2C 0x0FA): the layout menus follow it.</summary>
        public event Action<MyRoomOperationInfo>? MyRoomOperationReceived;
        public event Action? ConquestUpdated;
        public event Action? FishingUpdated;
        public event Action? ToteboardUpdated;
        public event Action? UnityUpdated;
        public event Action? TeleportMasksUpdated;

        /// <summary>The unlocked mounts changed (S2C 0x0AE).</summary>
        public event Action? MountsUpdated;

        /// <summary>The Moblin Maze Mongers vouchers or runes changed (S2C 0x0AD).</summary>
        public event Action? MazeUnlocksUpdated;

        /// <summary>The Alter Ego (Trust) points or upgrades changed (S2C 0x08E).</summary>
        public event Action? AlterEgoPointsUpdated;

        #endregion

        #region Mounts, Moblin Maze Mongers, Alter Ego points (S2C 0x0AE / 0x0AD / 0x08E)

        private readonly byte[] _mountTable = new byte[S2C_0x0AE_MountData.TableLength];
        private readonly byte[] _mazeVouchers = new byte[S2C_0x0AD_Dungeon.VoucherBytes];
        private readonly byte[] _mazeRunes = new byte[S2C_0x0AD_Dungeon.RuneBytes];
        private readonly byte[] _alterEgoUpgrades = new byte[S2C_0x08E_AlterEgoPoints.CategorySlots];
        private readonly ushort[] _alterEgoCosts = new ushort[S2C_0x08E_AlterEgoPoints.CategorySlots];

        /// <summary>True once an S2C 0x0AE arrived.</summary>
        public bool HasMountData { get; private set; }

        /// <summary>The character's Alter Ego (Trust) points (S2C 0x08E).</summary>
        public ushort AlterEgoPoints { get; private set; }

        /// <summary>Stores the unlocked mount table of S2C 0x0AE.</summary>
        public void UpdateMounts(in S2C_0x0AE_MountData mounts)
        {
            if (!mounts.IsValid) return;
            lock (_lock)
            {
                mounts.MountTable.CopyTo(_mountTable);
                HasMountData = true;
            }
            MountsUpdated?.Invoke();
        }

        /// <summary>True when mount <paramref name="mountIndex"/> (0 = Chocobo, the mount names DAT order) is unlocked.</summary>
        public bool HasMount(int mountIndex)
        {
            lock (_lock) return LoginDataBits.Test(_mountTable, mountIndex);
        }

        /// <summary>The unlocked mount indices, lowest first.</summary>
        public IReadOnlyList<int> GetUnlockedMounts() => CollectBits(_mountTable);

        /// <summary>Stores the Moblin Maze Mongers vouchers and runes of S2C 0x0AD.</summary>
        public void UpdateMazeUnlocks(in S2C_0x0AD_Dungeon dungeon)
        {
            if (!dungeon.IsValid) return;
            lock (_lock)
            {
                dungeon.Vouchers.CopyTo(_mazeVouchers);
                dungeon.Runes.CopyTo(_mazeRunes);
            }
            MazeUnlocksUpdated?.Invoke();
        }

        /// <summary>True when Maze Voucher <paramref name="index"/> (item 28736 + index) is unlocked.</summary>
        public bool HasMazeVoucher(int index)
        {
            lock (_lock) return LoginDataBits.Test(_mazeVouchers, index);
        }

        /// <summary>True when Maze Rune <paramref name="index"/> (item 28800 + index) is unlocked.</summary>
        public bool HasMazeRune(int index)
        {
            lock (_lock) return LoginDataBits.Test(_mazeRunes, index);
        }

        /// <summary>The unlocked Maze Voucher item ids.</summary>
        public IReadOnlyList<ushort> GetMazeVoucherItemIds() => ToItemIds(CollectBits(_mazeVouchers), S2C_0x0AD_Dungeon.FirstVoucherItemId);

        /// <summary>The unlocked Maze Rune item ids.</summary>
        public IReadOnlyList<ushort> GetMazeRuneItemIds() => ToItemIds(CollectBits(_mazeRunes), S2C_0x0AD_Dungeon.FirstRuneItemId);

        /// <summary>Stores the Alter Ego points and per-category upgrades of S2C 0x08E.</summary>
        public void UpdateAlterEgoPoints(in S2C_0x08E_AlterEgoPoints points)
        {
            if (!points.IsValid) return;
            lock (_lock)
            {
                AlterEgoPoints = points.Points;
                for (int i = 0; i < S2C_0x08E_AlterEgoPoints.CategorySlots; i++)
                {
                    _alterEgoUpgrades[i] = points.GetUpgrade(i);
                    _alterEgoCosts[i] = points.GetNextCost(i);
                }
            }
            AlterEgoPointsUpdated?.Invoke();
        }

        /// <summary>The upgrade level of an Alter Ego category.</summary>
        public byte GetAlterEgoUpgrade(AlterEgoCategory category)
        {
            int i = (int)category;
            lock (_lock) return (uint)i < (uint)_alterEgoUpgrades.Length ? _alterEgoUpgrades[i] : (byte)0;
        }

        /// <summary>The points needed for the next upgrade of an Alter Ego category.</summary>
        public ushort GetAlterEgoNextCost(AlterEgoCategory category)
        {
            int i = (int)category;
            lock (_lock) return (uint)i < (uint)_alterEgoCosts.Length ? _alterEgoCosts[i] : (ushort)0;
        }

        private List<int> CollectBits(byte[] table)
        {
            var result = new List<int>();
            lock (_lock)
            {
                for (int i = 0; i < table.Length * 8; i++)
                {
                    if (LoginDataBits.Test(table, i)) result.Add(i);
                }
            }
            return result;
        }

        private static List<ushort> ToItemIds(List<int> bits, ushort firstItemId)
        {
            var ids = new List<ushort>(bits.Count);
            foreach (int bit in bits) ids.Add((ushort)(firstItemId + bit));
            return ids;
        }

        #endregion

        #region State Mutators

        public void StartEvent(uint uniqueNo, ushort actIndex, ushort eventNum, ushort eventPara, ushort mode,
            int[]? numericParams = null, string[]? stringParams = null, uint[]? dataParams = null, bool fromZoneIn = false,
            ushort? eventNum2 = null, ushort eventPara2 = 0)
        {
            CutsceneEventInfo info;
            lock (_lock)
            {
                info = new CutsceneEventInfo(
                    uniqueNo,
                    actIndex,
                    eventNum,
                    eventPara,
                    mode,
                    numericParams ?? new int[8],
                    stringParams ?? new string[4],
                    dataParams ?? new uint[8],
                    fromZoneIn,
                    eventNum2 ?? 0,
                    eventPara2,
                    eventNum2.HasValue
                );
                ActiveEvent = info;
                _eventRunning = false;
            }

            EventStarted?.Invoke(info);
        }

        /// <summary>The last zone dialog message the server sent (S2C 0x036 / 0x02A), or null.</summary>
        public DialogMessageInfo? LastDialogMessage { get; private set; }

        public void PostDialogMessage(DialogMessageInfo message)
        {
            lock (_lock) LastDialogMessage = message;
            DialogMessageReceived?.Invoke(message);
        }

        public void AcknowledgeEventUpdate() => EventUpdateAcknowledged?.Invoke();

        /// <summary>
        /// Replaces the running event's numbers (S2C 0x05C) in <see cref="ActiveEvent"/> and raises
        /// <see cref="EventNumbersUpdated"/>. Raised also when no event runs: the client copies them into the work zone
        /// regardless (XiPackets 0x005C).
        /// </summary>
        public void UpdateEventNumbers(ReadOnlySpan<int> numbers)
        {
            var copy = numbers.ToArray();
            lock (_lock)
            {
                if (ActiveEvent != null) ActiveEvent = ActiveEvent with { NumericParams = (int[])copy.Clone() };
            }
            EventNumbersUpdated?.Invoke(copy);
        }

        /// <summary>Replaces the running event's strings (S2C 0x05D) in <see cref="ActiveEvent"/> and raises <see cref="EventStringsUpdated"/>.</summary>
        public void UpdateEventStrings(string[] strings)
        {
            ArgumentNullException.ThrowIfNull(strings);
            var copy = (string[])strings.Clone();
            lock (_lock)
            {
                if (ActiveEvent != null) ActiveEvent = ActiveEvent with { StringParams = (string[])copy.Clone() };
            }
            EventStringsUpdated?.Invoke(copy);
        }

        public void CancelEventByServer() => EventCancelledByServer?.Invoke();

        /// <summary>Raised by S2C 0x052 mode 0: the server released the character's control after an event.</summary>
        public event Action? EventControlReleased;

        /// <summary>Raised by S2C 0x052 mode 3: the server closed the event's number or password input.</summary>
        public event Action? EventInputCancelled;

        /// <summary>Handles S2C 0x052 mode 0 (release control after a cutscene).</summary>
        public void ReleaseEventControl() => EventControlReleased?.Invoke();

        /// <summary>Handles S2C 0x052 mode 3 (cancel the number or password input of the running event).</summary>
        public void CancelEventInput() => EventInputCancelled?.Invoke();

        public void EndEvent()
        {
            bool wasActive;
            lock (_lock)
            {
                wasActive = ActiveEvent != null;
                ActiveEvent = null;
                _eventRunning = false;
            }

            if (wasActive)
            {
                EventEnded?.Invoke();
            }
        }

        /// <summary>
        /// Ends the event the client sent its end for (C2S 0x05B / 0x05C), only if it is still <see cref="ActiveEvent"/>:
        /// a newer event the server started meanwhile (its 0x032 replaced it while the client's start waits for the
        /// event's NPCs, #1037) stays active, so commands stay refused and the server's cancel still finds it.
        /// </summary>
        public void EndEvent(uint uniqueNo, ushort eventPara)
        {
            bool wasActive;
            lock (_lock)
            {
                wasActive = ActiveEvent is { } active && active.UniqueNo == uniqueNo && active.EventPara == eventPara;
                if (wasActive)
                {
                    ActiveEvent = null;
                    _eventRunning = false;
                }
            }

            if (wasActive)
            {
                EventEnded?.Invoke();
            }
        }

        public void UpdateKeyItems(ushort tableIndex, ReadOnlySpan<uint> acquiredFlags, ReadOnlySpan<uint> seenFlags)
        {
            lock (_lock)
            {
                if (!_acquiredKeyItems.TryGetValue(tableIndex, out var acq))
                {
                    acq = new uint[16];
                    _acquiredKeyItems[tableIndex] = acq;
                }
                if (!_seenKeyItems.TryGetValue(tableIndex, out var seen))
                {
                    seen = new uint[16];
                    _seenKeyItems[tableIndex] = seen;
                }

                int len = Math.Min(16, acquiredFlags.Length);
                for (int i = 0; i < len; i++)
                {
                    acq[i] = acquiredFlags[i];
                }

                int seenLen = Math.Min(16, seenFlags.Length);
                for (int i = 0; i < seenLen; i++)
                {
                    seen[i] = seenFlags[i];
                }
            }

            KeyItemsUpdated?.Invoke();
        }

        public bool HasKeyItem(ushort keyItemId)
        {
            ushort tableIndex = (ushort)(keyItemId / 512);
            int bitIndex = keyItemId % 512;
            int dwordIndex = bitIndex / 32;
            int bit = bitIndex % 32;

            lock (_lock)
            {
                if (_acquiredKeyItems.TryGetValue(tableIndex, out var acq))
                {
                    if (dwordIndex < acq.Length)
                    {
                        return (acq[dwordIndex] & (1u << bit)) != 0;
                    }
                }
                return false;
            }
        }

        public bool IsKeyItemSeen(ushort keyItemId)
        {
            ushort tableIndex = (ushort)(keyItemId / 512);
            int bitIndex = keyItemId % 512;
            int dwordIndex = bitIndex / 32;
            int bit = bitIndex % 32;

            lock (_lock)
            {
                if (_seenKeyItems.TryGetValue(tableIndex, out var seen))
                {
                    if (dwordIndex < seen.Length)
                    {
                        return (seen[dwordIndex] & (1u << bit)) != 0;
                    }
                }
                return false;
            }
        }

        /// <summary>
        /// Marks a held key item as seen and copies its 512-item table's seen flags into
        /// <paramref name="tableSeenFlags"/> (16 words), ready for C2S 0x064. Returns false when the key item
        /// is not held or was already seen, in which case the client sends nothing.
        /// </summary>
        public bool TryMarkKeyItemSeen(ushort keyItemId, Span<uint> tableSeenFlags, out ushort tableIndex)
        {
            tableIndex = (ushort)(keyItemId / 512);
            int bitIndex = keyItemId % 512;
            int dwordIndex = bitIndex / 32;
            uint mask = 1u << (bitIndex % 32);

            lock (_lock)
            {
                if (!_acquiredKeyItems.TryGetValue(tableIndex, out var acq) || (acq[dwordIndex] & mask) == 0)
                {
                    return false;
                }
                if (!_seenKeyItems.TryGetValue(tableIndex, out var seen))
                {
                    seen = new uint[16];
                    _seenKeyItems[tableIndex] = seen;
                }
                if ((seen[dwordIndex] & mask) != 0)
                {
                    return false;
                }

                seen[dwordIndex] |= mask;
                seen.AsSpan(0, Math.Min(seen.Length, tableSeenFlags.Length)).CopyTo(tableSeenFlags);
            }

            KeyItemsUpdated?.Invoke();
            return true;
        }

        public void UpdateMissions(in S2C_0x056_Mission mission)
        {
            lock (_lock)
            {
                _missionReceivedBits |= MissionPorts.ReceivedBit(mission.Port);
                if (mission.IsTvrPort)
                {
                    ExpansionTvr = mission.GetOtherData(0);
                }
                else if (MissionPorts.TryResolve(mission.Port, out MissionTable table, out int offset))
                {
                    uint[] dest = table switch
                    {
                        MissionTable.QuestOffer => _questOffer,
                        MissionTable.QuestComplete => _questComplete,
                        _ => _missionComplete
                    };
                    for (int i = 0; i < 8 && offset + i < dest.Length; i++)
                    {
                        dest[offset + i] = mission.GetOtherData(i);
                    }
                }
                else if (mission.IsMainPort)
                {
                    NationId = mission.Nation;
                    NationMissionId = mission.NationMission;
                    ExpansionRotZ = mission.ExpansionRotZ;
                    ExpansionCoP = mission.ExpansionCoP;
                    ExpansionCoP2 = mission.ExpansionCoP2;
                    ExpansionAddons = mission.ExpansionAddons;
                    TalesBeginning = mission.TalesBeginning;
                    ExpansionSoA = mission.ExpansionSoA;
                    ExpansionRoV = mission.ExpansionRoV;
                }
            }

            MissionsUpdated?.Invoke();
        }

        public void UpdateMerits(in S2C_0x08C_Merit merit)
        {
            lock (_lock)
            {
                for (int i = 0; i < merit.EntryCount; i++)
                {
                    var entry = merit.GetMeritEntry(i);
                    if (S2C_0x08C_Merit.IsRemoval(entry.Index))
                    {
                        // Lowered back to 0 (XiPackets: the index + 1). Retail drops it from its cache; GordianXI keeps it at 0 so
                        // the Merit Points list still offers it (it lists what 0x08C sent, and LandSandBoat sends every merit).
                        _merits[(ushort)(entry.Index - 1)] = (entry.Next, 0);
                    }
                    else
                    {
                        _merits[entry.Index] = (entry.Next, entry.Count);
                    }
                }
            }

            MeritsUpdated?.Invoke();
        }

        /// <summary>
        /// Every merit S2C 0x08C has listed, by merit id (the category id, 64 n, plus 2 k): its upgrades and the merit points
        /// the next upgrade costs (LandSandBoat sends the cost 0 outside the Mog House, where merits cannot be changed). The
        /// Merit Points Categories window lists them (#491).
        /// </summary>
        public IReadOnlyList<(ushort Id, byte Next, byte Count)> GetMerits()
        {
            var list = new List<(ushort, byte, byte)>();
            lock (_lock)
            {
                foreach (var (id, value) in _merits)
                {
                    if (id >= 0x40) list.Add((id, value.Next, value.Count));
                }
            }
            list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return list;
        }

        /// <summary>The job points a job point category's next level costs (S2C 0x08D <c>next</c>), or 0 when not known.</summary>
        public int GetJobPointNextCost(int jobNo, int index)
        {
            lock (_lock)
            {
                return _jobPoints.TryGetValue((jobNo, index), out var val) ? val.Next : 0;
            }
        }

        public byte GetMeritLevel(ushort meritIndex)
        {
            lock (_lock)
            {
                return _merits.TryGetValue(meritIndex, out var val) ? val.Count : (byte)0;
            }
        }

        public void UpdateJobPoints(in S2C_0x08D_JobPoints jp)
        {
            lock (_lock)
            {
                for (int i = 0; i < S2C_0x08D_JobPoints.MaxEntries; i++)
                {
                    var entry = jp.GetJobPoint(i);
                    if (entry.JobNo != 0 || entry.Level > 0)
                    {
                        _jobPoints[(entry.JobNo, entry.Index)] = (entry.Next, entry.Level);
                    }
                }
            }

            JobPointsUpdated?.Invoke();
        }

        public int GetJobPointLevel(int jobNo, int index)
        {
            lock (_lock)
            {
                return _jobPoints.TryGetValue((jobNo, index), out var val) ? val.Level : 0;
            }
        }

        public void UpdateRoeActiveLog(in S2C_0x111_RoeActiveLog roe)
        {
            lock (_lock)
            {
                _activeRoeObjectives.Clear();
                for (int i = 0; i < S2C_0x111_RoeActiveLog.MaxEntries; i++)
                {
                    var obj = roe.GetActiveObjective(i);
                    _roeSlots[i] = obj;
                    if (obj.ObjectiveId != 0)
                    {
                        _activeRoeObjectives[obj.ObjectiveId] = obj.Progress;
                    }
                }
            }

            RecordsOfEminenceUpdated?.Invoke();
        }

        public void UpdateRoeLogChunk(in S2C_0x112_RoeLog logChunk)
        {
            lock (_lock)
            {
                int offset = logChunk.ByteOffset;
                var data = logChunk.GetData();
                if (offset + data.Length <= _completedRoeBits.Length)
                {
                    data.CopyTo(_completedRoeBits.AsSpan(offset, data.Length));
                }
            }

            RecordsOfEminenceUpdated?.Invoke();
        }

        /// <summary>The zones visited (S2C 0x008), null before the first; one bit a zone.</summary>
        private byte[]? _zonesVisited;

        /// <summary>Takes S2C 0x008's table of the zones visited.</summary>
        public void UpdateZonesVisited(byte[] table)
        {
            lock (_lock) _zonesVisited = table;
        }

        /// <summary>Whether the character has visited <paramref name="zoneId"/>; true before S2C 0x008 has told us.</summary>
        public bool HasVisitedZone(int zoneId)
        {
            lock (_lock)
            {
                if (_zonesVisited == null) return true;
                int index = zoneId >> 3;
                return index >= 0 && index < _zonesVisited.Length && (_zonesVisited[index] & (1 << (zoneId & 7))) != 0;
            }
        }

        /// <summary>How many Records of Eminence objectives S2C 0x112 lists as completed.</summary>
        public int CountRoeObjectivesCompleted()
        {
            int count = 0;
            lock (_lock)
            {
                foreach (byte b in _completedRoeBits) count += System.Numerics.BitOperations.PopCount(b);
            }
            return count;
        }

        public bool IsRoeObjectiveCompleted(ushort objectiveId)
        {
            int byteIndex = objectiveId / 8;
            int bit = objectiveId % 8;

            lock (_lock)
            {
                if (byteIndex < _completedRoeBits.Length)
                {
                    return (_completedRoeBits[byteIndex] & (1 << bit)) != 0;
                }
                return false;
            }
        }

        public uint GetRoeObjectiveProgress(ushort objectiveId)
        {
            lock (_lock)
            {
                return _activeRoeObjectives.TryGetValue(objectiveId, out uint prog) ? prog : 0;
            }
        }

        /// <summary>
        /// The objectives S2C 0x111 lists, in its slot order (the order the Records of Eminence Current list shows them; LSB
        /// shifts the later ones up when one is removed): slots 0-29 the objectives taken, slot 63 the time-limited one LSB
        /// sends (#493). Empty slots are left out.
        /// </summary>
        public IReadOnlyList<(int Slot, ushort ObjectiveId, uint Progress)> GetRoeSlots()
        {
            var list = new List<(int, ushort, uint)>();
            lock (_lock)
            {
                for (int i = 0; i < _roeSlots.Length; i++)
                {
                    if (_roeSlots[i].Id != 0) list.Add((i, _roeSlots[i].Id, _roeSlots[i].Progress));
                }
            }
            return list;
        }

        public IReadOnlyDictionary<ushort, uint> GetActiveRoeObjectives()
        {
            lock (_lock)
            {
                return new Dictionary<ushort, uint>(_activeRoeObjectives);
            }
        }

        public void UpdateConquest(in S2C_0x05E_Conquest conquest)
        {
            lock (_lock)
            {
                ConquestBalance = conquest.Balance;
                ConquestAlliance = conquest.Alliance;
                ConquestPoints = conquest.ConquestPoints;
                ImperialStanding = conquest.ImperialStanding;
                ConquestNextTally = conquest.NextTally;
                ConquestCurrentRegion = new ConquestInfluence(conquest.CurrentRegionSandoria, conquest.CurrentRegionBastok,
                    conquest.CurrentRegionWindurst, conquest.CurrentRegionBeastmen, conquest.CurrentRegionSandoriaPct,
                    conquest.CurrentRegionBastokPct, conquest.CurrentRegionWindurstPct);
                AstralCandescence = conquest.AstralCandescence;
                AlZahbiOrders = conquest.AlZahbiOrders;
                MamookStronghold = conquest.Mamook;
                HalvungStronghold = conquest.Halvung;
                ArrapagoStronghold = conquest.Arrapago;

                for (int i = 0; i < _regions.Length; i++)
                {
                    _regions[i] = conquest.GetRegion(i);
                }
            }

            ConquestUpdated?.Invoke();
        }

        public ConquestRegion GetRegionConquest(int regionIndex)
        {
            lock (_lock)
            {
                if (regionIndex >= 0 && regionIndex < _regions.Length)
                {
                    return _regions[regionIndex];
                }
                return default;
            }
        }

        public void UpdateFishing(in S2C_0x115_Fish fish)
        {
            lock (_lock)
            {
                IsFishingActive = true;
                FishStamina = fish.Stamina;
                FishTimeRemaining = fish.Time;
                FishRegen = fish.Regen;
                FishArrowDamage = fish.ArrowDamage;
                FishAnglerSense = fish.AnglerSense;
                FishIntuition = fish.Intuition;
            }

            FishingUpdated?.Invoke();
        }

        public void ClearFishing()
        {
            lock (_lock)
            {
                IsFishingActive = false;
                FishStamina = 0;
                FishTimeRemaining = 0;
            }

            FishingUpdated?.Invoke();
        }

        public void UpdateToteboard(in S2C_0x073_ChocoboToteboard toteboard)
        {
            lock (_lock)
            {
                ToteboardSlotIndex = toteboard.SlotIndex;
                ToteboardIdent = toteboard.Ident;
                for (int i = 0; i < ToteboardPairCount; i++)
                    _toteboardOdds[i] = toteboard.GetOdds(i);
            }

            ToteboardUpdated?.Invoke();
        }

        /// <summary>The odds for quinella pair <paramref name="pairIndex"/> (0-27) from the last toteboard, or 0.</summary>
        public ushort GetToteboardOdds(int pairIndex)
        {
            if (pairIndex < 0 || pairIndex >= ToteboardPairCount) return 0;
            lock (_lock)
            {
                return _toteboardOdds[pairIndex];
            }
        }

        public void UpdateUnity(in S2C_0x110_Unity unity)
        {
            lock (_lock)
            {
                UnityReceived = true;
                UnitySparks = unity.Sparks;
                UnityDeeds = unity.Deeds;
                UnityPlaudits = unity.Plaudits;
                RoEUnityShared = unity.RoEUnityShared;
                RoEUnityLeader = unity.RoEUnityLeader;
            }

            UnityUpdated?.Invoke();
        }

        /// <summary>Applies S2C 0x063 type 0x02: limit points, merit points and the merit mode flags.</summary>
        public void UpdateMiscMerits(in S2C_0x063_MiscData misc)
        {
            lock (_lock)
            {
                LimitPoints = misc.LimitPoints;
                MeritPoints = misc.MeritPoints;
                MaxMeritPoints = misc.MaxMeritPoints;
                BluSpellPointBonus = misc.BluBonus;
                CanUseMeritMode = misc.CanUseMeritMode;
                XpCappedOrMeritMode = misc.XpCappedOrMeritMode;
                MeritModeEnabled = misc.MeritModeEnabled;
            }

            MeritsUpdated?.Invoke();
        }

        /// <summary>Applies S2C 0x063 type 0x05: per-job capacity points, job points and points spent.</summary>
        public void UpdateMiscJobPoints(in S2C_0x063_MiscData misc)
        {
            lock (_lock)
            {
                JobPointsUnlocked = misc.JobPointsUnlocked;
                for (int job = 0; job < _jobPointTotals.Length; job++)
                {
                    _jobPointTotals[job] = misc.GetJobPointsEntry(job);
                }
            }

            JobPointsUpdated?.Invoke();
        }

        /// <summary>Capacity points, unspent job points and points spent for a job id (1-23).</summary>
        public (ushort Capacity, ushort Points, ushort Spent) GetJobPointTotals(int jobNo)
        {
            if ((uint)jobNo >= _jobPointTotals.Length) return default;
            lock (_lock) return _jobPointTotals[jobNo];
        }

        /// <summary>Applies S2C 0x063 type 0x06: the home point, survival guide, waypoint and other unlock masks.</summary>
        public void UpdateTeleportMasks(in S2C_0x063_MiscData misc)
        {
            lock (_lock)
            {
                for (int i = 0; i < _teleportMasks.Length; i++) _teleportMasks[i] = misc.GetTeleportMaskWord(i);
            }

            TeleportMasksUpdated?.Invoke();
        }

        /// <summary>Whether a home point is unlocked (bit index across mask words 0-3).</summary>
        public bool HasHomePoint(int bit) => HasTeleportBit(0, 4, bit);

        /// <summary>Whether a survival guide is unlocked (words 4-7).</summary>
        public bool HasSurvivalGuide(int bit) => HasTeleportBit(4, 4, bit);

        /// <summary>Whether a waypoint is unlocked (words 8-11).</summary>
        public bool HasWaypoint(int bit) => HasTeleportBit(8, 4, bit);

        /// <summary>Whether a telepoint is unlocked (word 12).</summary>
        public bool HasTelepoint(int bit) => HasTeleportBit(12, 1, bit);

        /// <summary>Whether an atmacite teleport is unlocked (word 13).</summary>
        public bool HasAtmos(int bit) => HasTeleportBit(13, 1, bit);

        /// <summary>Whether an eschan portal is unlocked (word 14).</summary>
        public bool HasEschanPortal(int bit) => HasTeleportBit(14, 1, bit);

        private bool HasTeleportBit(int firstWord, int wordCount, int bit)
        {
            if (bit < 0 || bit >= wordCount * 32) return false;
            lock (_lock) return (_teleportMasks[firstWord + bit / 32] & (1u << (bit % 32))) != 0;
        }

        /// <summary>Applies one S2C 0x063 type 0x07 Unity block (base, members, points or personal) to its week.</summary>
        public void UpdateMiscUnity(in S2C_0x063_MiscData misc)
        {
            var week = UnityWeeks[misc.UnityCurrentWeek ? 1 : 0];
            lock (_lock)
            {
                switch (misc.UnityDataType)
                {
                    case 0x00:
                        week.FinalizedTimestamp = misc.UnityBaseTimestamp;
                        break;
                    case 0x01:
                        for (int i = 0; i < S2C_0x063_MiscData.UnityCount; i++) week.Members[i] = misc.GetUnityValue(i);
                        break;
                    case 0x02:
                        for (int i = 0; i < S2C_0x063_MiscData.UnityCount; i++) week.Points[i] = misc.GetUnityValue(i);
                        break;
                    case 0x14:
                        week.PersonalRankingPoints = misc.UnityPersonalPoints;
                        break;
                }
            }

            UnityUpdated?.Invoke();
        }

        /// <summary>The Gladiator rank (0 Gla, 1 CG, 2 HCG) from S2C 0x063 type 0x03; the Status window's Profile shows it.</summary>
        public int GladiatorRank { get; private set; }

        /// <summary>The Monstrosity prestige from S2C 0x063 type 0x03; the Status window's Profile shows it.</summary>
        public int Prestige { get; private set; }

        /// <summary>Applies S2C 0x063 type 0x03 (Monstrosity data 1): the Gladiator rank and prestige.</summary>
        public void UpdateMonstrosity(in S2C_0x063_MiscData misc)
        {
            lock (_lock)
            {
                GladiatorRank = misc.GladiatorRank;
                Prestige = misc.Prestige;
            }
        }

        public void SetMyRoomOperation(MyRoomOperationInfo operation)
        {
            lock (_lock) LastMyRoomOperation = operation;
            MogHouseUpdated?.Invoke();
            MyRoomOperationReceived?.Invoke(operation);
        }

        /// <summary>Marks the moogle's menu requested (S2C 0x02E) and raises <see cref="MogMenuOpened"/>.</summary>
        internal void OpenMogMenu()
        {
            IsInMogHouse = true;
            MogMenuPending = true;
            MogMenuOpened?.Invoke();
        }

        public void SetMyRoomResult(byte result)
        {
            lock (_lock)
            {
                LastMyRoomResult = result;
            }

            MogHouseUpdated?.Invoke();
        }

        #endregion
    }

    /// <summary>One week of Unity rankings (S2C 0x063 type 0x07). The arrays are indexed by Unity 0-10.</summary>
    public sealed class UnityWeekInfo
    {
        /// <summary>Earth seconds since the Vana'diel epoch when the rankings were finalized; 0 for the running week.</summary>
        public uint FinalizedTimestamp { get; internal set; }
        public uint[] Members { get; } = new uint[S2C_0x063_MiscData.UnityCount];
        public uint[] Points { get; } = new uint[S2C_0x063_MiscData.UnityCount];
        public ushort PersonalRankingPoints { get; internal set; }
    }
}

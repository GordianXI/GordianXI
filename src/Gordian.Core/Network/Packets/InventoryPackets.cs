// src/Gordian.Core/Network/Packets/InventoryPackets.cs
using System;
using System.Buffers.Binary;
using System.Text;

namespace Gordian.Core.Network.Packets
{
    #region Protocol Enums

    /// <summary>
    /// Inventory container identifiers in Final Fantasy XI.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/item_container.h).
    /// </summary>
    public enum ContainerId : byte
    {
        Inventory   = 0,
        MogSafe     = 1,
        Storage     = 2,
        TempItems   = 3,
        MogLocker   = 4,
        MogSatchel  = 5,
        MogSack     = 6,
        MogCase     = 7,
        Wardrobe    = 8,
        MogSafe2    = 9,
        Wardrobe2   = 10,
        Wardrobe3   = 11,
        Wardrobe4   = 12,
        Wardrobe5   = 13,
        Wardrobe6   = 14,
        Wardrobe7   = 15,
        Wardrobe8   = 16,
        RecycleBin  = 17,
        Count       = 18
    }

    /// <summary>
    /// Equipment slot types in Final Fantasy XI.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/entities/battle_entity.h).
    /// </summary>
    public enum EquipSlotId : byte
    {
        Main    = 0x00,
        Sub     = 0x01,
        Ranged  = 0x02,
        Ammo    = 0x03,
        Head    = 0x04,
        Body    = 0x05,
        Hands   = 0x06,
        Legs    = 0x07,
        Feet    = 0x08,
        Neck    = 0x09,
        Waist   = 0x0A,
        Ear1    = 0x0B,
        Ear2    = 0x0C,
        Ring1   = 0x0D,
        Ring2   = 0x0E,
        Back    = 0x0F,
        Link1   = 0x10,
        Link2   = 0x11,
        Count   = 18
    }

    /// <summary>
    /// Item lock flags controlling item security and transferability.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/enums/item_lockflg.h).
    /// </summary>
    public enum ItemLockFlag : byte
    {
        Normal    = 0x00,
        NoDrop    = 0x05,
        NoSelect  = 0x0F,
        Linkshell = 0x13,
        Unknown0  = 0x19,
        Mannequin = 0x1B
    }

    /// <summary>
    /// Container sync state for S2C 0x01D.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x01d_item_same.h).
    /// </summary>
    public enum ItemSameState : byte
    {
        StillLoading = 0,
        AllLoaded    = 1
    }

    /// <summary>
    /// S2C 0x022 Trade result kinds.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x022_item_trade_res.h).
    /// </summary>
    public enum TradeResultKind : uint
    {
        Start          = 0,
        Cancel         = 1,
        Make           = 2,
        MakeCancel     = 3,
        ErrEtc         = 4,
        ErrNoSearchYou = 5,
        ErrNowReq      = 6,
        ErrYouTrade    = 7,
        ErrLogout      = 8,
        End            = 9
    }

    /// <summary>
    /// C2S 0x033 Trade response kinds.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x033_trade_res.h).
    /// </summary>
    public enum TradeClientKind : uint
    {
        Start       = 0,
        Cancel      = 1,
        Make        = 2,
        MakeCancel  = 3
    }

    /// <summary>
    /// Guild or NPC shop operational status.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x086_guild_open.h).
    /// </summary>
    public enum ShopOpenStatus : byte
    {
        Open    = 0,
        Close   = 1,
        Holiday = 2
    }

    /// <summary>
    /// Bazaar purchase state for S2C 0x106.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x106_bazaar_buy.h).
    /// </summary>
    public enum BazaarBuyState : uint
    {
        Ok  = 0,
        Err = 1,
        End = 2
    }

    /// <summary>
    /// Bazaar visitor state for S2C 0x108.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x108_bazaar_shopping.h).
    /// </summary>
    public enum BazaarShoppingState : uint
    {
        Enter = 0,
        Exit  = 1,
        End   = 2
    }

    /// <summary>
    /// Auction House commands for S2C 0x04C and C2S 0x04E.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x04e_auc.h).
    /// </summary>
    public enum AuctionCommand : byte
    {
        /// <summary>BARE_TRANSFER (XiPackets 0x004C); LandSandBoat never sends it.</summary>
        BareTransfer = 0x01,
        /// <summary>MOPEN: the server opens the Auction House window (LandSandBoat's <c>sendMenu(AUCTION)</c>); not a client command.</summary>
        Open      = 0x02,
        /// <summary>MCLOSE: the market closed.</summary>
        Close     = 0x03,
        AskCommit = 0x04,
        Info      = 0x05,
        WorkCheck = 0x0A,
        LotIn     = 0x0B,
        LotCancel = 0x0C,
        LotCheck  = 0x0D,
        Bid       = 0x0E,
        /// <summary>GET: take a sold or returned parcel from the delivery slot.</summary>
        Get       = 0x0F,
        /// <summary>CLEAR: clear a finished sale slot.</summary>
        Clear     = 0x10
    }

    /// <summary>
    /// The status of an Auction House sale slot (<c>Stat</c> of the S2C 0x04C parcel).
    /// Values referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x004C</c>.
    /// </summary>
    public enum AuctionParcelStat : byte
    {
        None = 0x00,
        LotSet = 0x01,
        LotInGoing = 0x02,
        LotInDone = 0x03,
        CancelGoing = 0x04,
        CancelDone = 0x05,
        BidSet = 0x06,
        BidGoing = 0x07,
        BidSuccess = 0x08,
        BidFail = 0x09,
        SoldOut = 0x0A,
        SendBack = 0x0B,
        SoldPost = 0x0C,
        BackPost = 0x0D,
        SendBackPend = 0x0E,
        SoldOutPend = 0x0F,
        LotInCheck = 0x10,
        BackPendCheck = 0x11,
        SoldPendCheck = 0x12,
        BackPostCheck = 0x13,
        SoldPostCheck = 0x14,
        SoldPostChecked = 0x15,
        BackPostChecked = 0x16,
        Null = 0x18
    }

    /// <summary>
    /// The <c>Result</c> byte of S2C 0x04C: 0 fail, 1 success, 2 interim, and the error codes 0xC5-0xFF. Which of them
    /// print a chat line depends on the command (see the registry in docs/network/packets.md).
    /// Values referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x004C</c>.
    /// </summary>
    public enum AuctionResultCode : byte
    {
        Fail = 0x00,
        Success = 0x01,
        Interim = 0x02,
        CanNotBuy = 0xC5,
        AlreadyGone = 0xDA,
        AlreadyHaveLore = 0xE4,
        ProbInventoryFull = 0xE5,
        NoItemInWork = 0xEE,
        NotForAuction = 0xEF,
        NotForPost = 0xF0,
        NotEnoughStack = 0xF1,
        ItemWorkLocked = 0xF2,
        LastSlot = 0xF3,
        ServiceUnavailable = 0xF5,
        Limit = 0xF6,
        RefusedThisTime = 0xF7,
        RefusedTooMany = 0xF8,
        WrongPlace = 0xF9,
        IllegalItemNo = 0xFA,
        SlotNotSuite = 0xFB,
        NotHaveGil = 0xFC,
        BadSlotNo = 0xFD,
        InItemSys = 0xFE,
        OnAuction = 0xFF
    }

    /// <summary>
    /// The <c>ResultStatus</c> byte of S2C 0x04C: where the item stands in the market.
    /// Values referenced from XiPackets (https://github.com/atom0s/XiPackets), <c>world/server/0x004C</c>.
    /// </summary>
    public enum AuctionResultStatus : byte
    {
        NotFound = 0,
        InPool = 1,
        InOutLot = 2,
        InTimeout = 3,
        InCancel = 4,
        InSoldOut = 5,
        InSendBack = 6,
        InIncome = 7,
        WrongM = 8
    }

    /// <summary>
    /// Lockstyle command modes for C2S 0x053.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x053_lockstyle.h).
    /// </summary>
    public enum LockstyleMode : byte
    {
        Disable  = 0,
        Continue = 1,
        Query    = 2,
        Set      = 3,
        Enable   = 4
    }

    /// <summary>
    /// One entry of C2S 0x052 (the changed slot, or an already-set slot of the equipment set).
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets), world/client 0x0052.
    /// </summary>
    /// <param name="HasItem">The slot has an item equipped into it.</param>
    /// <param name="Remove">The slot is marked "Remove piece" (retail shows a red X).</param>
    /// <param name="Container">The container that holds the item.</param>
    /// <param name="ItemIndex">The item's index within <paramref name="Container"/>.</param>
    /// <param name="ItemNo">The item id.</param>
    public readonly record struct EquipsetRequestItem(bool HasItem, bool Remove, ContainerId Container, byte ItemIndex, ushort ItemNo);

    /// <summary>
    /// Subcontainer (mannequin) interaction mode for C2S 0x03B.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x03b_subcontainer.h).
    /// </summary>
    public enum SubcontainerKind : uint
    {
        Equip      = 1,
        Unequip    = 2,
        UnequipAll = 5
    }

    /// <summary>
    /// Subcontainer slot index for C2S 0x03B.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x03b_subcontainer.h).
    /// </summary>
    public enum SubcontainerSlotIndex : byte
    {
        MainWeapon   = 0,
        SubWeapon    = 1,
        RangedWeapon = 2,
        Head         = 3,
        Body         = 4,
        Hands        = 5,
        Legs         = 6,
        Feet         = 7
    }

    #endregion

    #region Inbound S2C Decoders

    /// <summary>
    /// S2C 0x01C: Container sizes and usable capacity.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x01c_item_max.h)
    /// and XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x001C): a usable size (<c>ItemNum2</c>) of 0
    /// locks the Mog Locker (no lease, or none here), which LandSandBoat sends from <c>charutils::hasMogLockerAccess</c>.
    /// </summary>
    public readonly ref struct S2C_0x01C_ItemMax
    {
        public const ushort PacketId = 0x01C;
        public const int ContainerCount = 18;

        public ReadOnlySpan<byte> MaxSizes { get; }
        public ReadOnlySpan<byte> UsableSizesPayload { get; }
        public bool IsValid { get; }

        public S2C_0x01C_ItemMax(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 68)
            {
                MaxSizes = ReadOnlySpan<byte>.Empty;
                UsableSizesPayload = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            MaxSizes = payload.Slice(0, ContainerCount);
            UsableSizesPayload = payload.Slice(32, ContainerCount * 2);
            IsValid = true;
        }

        public byte GetMaxSize(ContainerId container)
        {
            int index = (int)container;
            if (index < 0 || index >= ContainerCount || !IsValid) return 0;
            byte val = MaxSizes[index];
            return val > 0 ? (byte)(val - 1) : (byte)0;
        }

        public ushort GetUsableSize(ContainerId container)
        {
            int index = (int)container;
            if (index < 0 || index >= ContainerCount || !IsValid) return 0;
            ushort val = BinaryPrimitives.ReadUInt16LittleEndian(UsableSizesPayload.Slice(index * 2, 2));
            return val > 0 ? (ushort)(val - 1) : (ushort)0;
        }

        /// <summary>
        /// Whether the server sent a usable size of 0, before the slot-0 adjustment: no access (XiPackets: the client reads it
        /// only for the Mog Locker). A locker with access but no slots sends 1, so <see cref="GetUsableSize"/> alone can't tell them apart.
        /// </summary>
        public bool IsLocked(ContainerId container)
        {
            int index = (int)container;
            if (index < 0 || index >= ContainerCount || !IsValid) return false;
            return BinaryPrimitives.ReadUInt16LittleEndian(UsableSizesPayload.Slice(index * 2, 2)) == 0;
        }
    }

    /// <summary>
    /// S2C 0x01D: Container loading sync state.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x01d_item_same.h).
    /// </summary>
    public readonly ref struct S2C_0x01D_ItemSame
    {
        public const ushort PacketId = 0x01D;

        public ItemSameState State { get; }
        public uint Flags { get; }
        public bool IsValid { get; }

        public S2C_0x01D_ItemSame(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                State = ItemSameState.StillLoading;
                Flags = 0;
                IsValid = false;
                return;
            }

            State = (ItemSameState)payload[0];
            Flags = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x01E: Single item count/lock update in a container slot.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x01e_item_num.h).
    /// </summary>
    public readonly ref struct S2C_0x01E_ItemNum
    {
        public const ushort PacketId = 0x01E;

        public uint Count { get; }
        public ContainerId Container { get; }
        public byte Slot { get; }
        public ItemLockFlag LockFlag { get; }
        public bool IsValid { get; }

        public S2C_0x01E_ItemNum(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                Count = 0;
                Container = ContainerId.Inventory;
                Slot = 0;
                LockFlag = ItemLockFlag.Normal;
                IsValid = false;
                return;
            }

            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Container = (ContainerId)payload[4];
            Slot = payload[5];
            LockFlag = (ItemLockFlag)payload[6];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x01F: Item entry definition within a container.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x01f_item_list.h).
    /// </summary>
    public readonly ref struct S2C_0x01F_ItemList
    {
        public const ushort PacketId = 0x01F;

        public uint Count { get; }
        public ushort ItemId { get; }
        public ContainerId Container { get; }
        public byte Slot { get; }
        public ItemLockFlag LockFlag { get; }
        public bool IsValid { get; }

        public S2C_0x01F_ItemList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 12)
            {
                Count = 0;
                ItemId = 0;
                Container = ContainerId.Inventory;
                Slot = 0;
                LockFlag = ItemLockFlag.Normal;
                IsValid = false;
                return;
            }

            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            Container = (ContainerId)payload[6];
            Slot = payload[7];
            LockFlag = (ItemLockFlag)payload[8];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x020: Full item details including bazaar price and 24-byte extdata/augments.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x020_item_attr.h).
    /// </summary>
    public readonly ref struct S2C_0x020_ItemAttr
    {
        public const ushort PacketId = 0x020;

        public uint Count { get; }
        public uint Price { get; }
        public ushort ItemId { get; }
        public ContainerId Container { get; }
        public byte Slot { get; }
        public ItemLockFlag LockFlag { get; }
        public ReadOnlySpan<byte> ExtData { get; }
        public bool IsValid { get; }

        public S2C_0x020_ItemAttr(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 36)
            {
                Count = 0;
                Price = 0;
                ItemId = 0;
                Container = ContainerId.Inventory;
                Slot = 0;
                LockFlag = ItemLockFlag.Normal;
                ExtData = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Price = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            Container = (ContainerId)payload[10];
            Slot = payload[11];
            LockFlag = (ItemLockFlag)payload[12];
            int extLen = Math.Min(24, Math.Max(0, payload.Length - 13));
            ExtData = payload.Slice(13, extLen);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x021: Trade request from another player.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x021_item_trade_req.h).
    /// </summary>
    public readonly ref struct S2C_0x021_ItemTradeReq
    {
        public const ushort PacketId = 0x021;

        public uint UniqueNo { get; }
        public ushort ActIndex { get; }
        public bool IsValid { get; }

        public S2C_0x021_ItemTradeReq(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                UniqueNo = 0;
                ActIndex = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x022: Trade response or lifecycle event.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x022_item_trade_res.h).
    /// </summary>
    public readonly ref struct S2C_0x022_ItemTradeRes
    {
        public const ushort PacketId = 0x022;

        public uint UniqueNo { get; }
        public TradeResultKind Kind { get; }
        public ushort ActIndex { get; }
        public bool IsValid { get; }

        public S2C_0x022_ItemTradeRes(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 10)
            {
                UniqueNo = 0;
                Kind = TradeResultKind.End;
                ActIndex = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Kind = (TradeResultKind)BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x023: Trade item offered by the other party.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x023_item_trade_list.h).
    /// </summary>
    public readonly ref struct S2C_0x023_ItemTradeList
    {
        public const ushort PacketId = 0x023;

        public uint Count { get; }
        public ushort TradeCounter { get; }
        public ushort ItemId { get; }
        public byte ItemFreeSpaceNum { get; }
        public byte TradeIndex { get; }
        public ReadOnlySpan<byte> ExtData { get; }
        public bool IsValid { get; }

        public S2C_0x023_ItemTradeList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 34)
            {
                Count = 0;
                TradeCounter = 0;
                ItemId = 0;
                ItemFreeSpaceNum = 0;
                TradeIndex = 0;
                ExtData = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            TradeCounter = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            ItemFreeSpaceNum = payload[8];
            TradeIndex = payload[9];
            ExtData = payload.Slice(10, 24);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x025: Trade item update for local player's offer.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x025_item_trade_mylist.h).
    /// </summary>
    public readonly ref struct S2C_0x025_ItemTradeMyList
    {
        public const ushort PacketId = 0x025;

        public uint Count { get; }
        public ushort ItemId { get; }
        public byte TradeIndex { get; }
        public byte Slot { get; }
        public bool IsValid { get; }

        public S2C_0x025_ItemTradeMyList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                Count = 0;
                ItemId = 0;
                TradeIndex = 0;
                Slot = 0;
                IsValid = false;
                return;
            }

            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            TradeIndex = payload[6];
            Slot = payload[7];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x026: Subcontainer and mannequin equipment display info.
    /// Payload layout: is_used (0), container (1), index (2), two unknown fields (3-5), then the mannequin's
    /// model ids: race/hair (6), head (8), body (10), hands (12), legs (14), feet (16), main (18), sub (20),
    /// range (22). XiPackets' data block ends there (24 bytes); LSB appends race (24) and pose (25), so those
    /// are read only when present.
    /// Protocol specification referenced from XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0026)
    /// and LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x026_item_subcontainer.h).
    /// </summary>
    public readonly ref struct S2C_0x026_ItemSubcontainer
    {
        public const ushort PacketId = 0x026;
        private const int ModelBlockLength = 24;
        private const int RacePoseLength = 26;

        public bool IsUsed { get; }
        public ContainerId Container { get; }
        public byte Slot { get; }
        public ushort ModelIdRaceHair { get; }
        public ushort ModelIdHead { get; }
        public ushort ModelIdBody { get; }
        public ushort ModelIdHands { get; }
        public ushort ModelIdLegs { get; }
        public ushort ModelIdFeet { get; }
        public ushort ModelIdMain { get; }
        public ushort ModelIdSub { get; }
        public ushort ModelIdRange { get; }

        /// <summary>LSB only (payload 24); 0 when the packet ends after the model ids.</summary>
        public byte Race { get; }

        /// <summary>LSB only (payload 25); 0 when the packet ends after the model ids.</summary>
        public byte Pose { get; }
        public bool IsValid { get; }

        public S2C_0x026_ItemSubcontainer(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < ModelBlockLength)
            {
                IsUsed = false;
                Container = ContainerId.Inventory;
                Slot = 0;
                ModelIdRaceHair = 0;
                ModelIdHead = 0;
                ModelIdBody = 0;
                ModelIdHands = 0;
                ModelIdLegs = 0;
                ModelIdFeet = 0;
                ModelIdMain = 0;
                ModelIdSub = 0;
                ModelIdRange = 0;
                Race = 0;
                Pose = 0;
                IsValid = false;
                return;
            }

            IsUsed = payload[0] != 0;
            Container = (ContainerId)payload[1];
            Slot = payload[2];
            ModelIdRaceHair = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(6, 2));
            ModelIdHead = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            ModelIdBody = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            ModelIdHands = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(12, 2));
            ModelIdLegs = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(14, 2));
            ModelIdFeet = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(16, 2));
            ModelIdMain = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(18, 2));
            ModelIdSub = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(20, 2));
            ModelIdRange = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(22, 2));
            bool hasRacePose = payload.Length >= RacePoseLength;
            Race = hasRacePose ? payload[24] : (byte)0;
            Pose = hasRacePose ? payload[25] : (byte)0;
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x03C: Shop item list.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x03c_shop_list.h).
    /// </summary>
    public readonly ref struct S2C_0x03C_ShopList
    {
        public const ushort PacketId = 0x03C;

        public ushort ShopItemOffsetIndex { get; }
        public byte Flags { get; }
        public int ItemCount { get; }
        public ReadOnlySpan<byte> ItemsPayload { get; }
        public bool IsValid { get; }

        public S2C_0x03C_ShopList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 4)
            {
                ShopItemOffsetIndex = 0;
                Flags = 0;
                ItemCount = 0;
                ItemsPayload = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            ShopItemOffsetIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            Flags = payload[2];
            ItemsPayload = payload.Slice(4);
            ItemCount = Math.Min(ItemsPayload.Length / 12, 19);
            IsValid = true;
        }

        public (uint Price, ushort ItemId, byte ShopIndex, ushort Skill, ushort GuildInfo) GetItem(int index)
        {
            if (index < 0 || index >= ItemCount) return (0, 0, 0, 0, 0);
            var slice = ItemsPayload.Slice(index * 12, 12);
            uint price = BinaryPrimitives.ReadUInt32LittleEndian(slice.Slice(0, 4));
            ushort itemId = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(4, 2));
            byte shopIndex = slice[6];
            ushort skill = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(8, 2));
            ushort guildInfo = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(10, 2));
            return (price, itemId, shopIndex, skill, guildInfo);
        }
    }

    /// <summary>
    /// S2C 0x03D: Shop item appraisal price or completed sale result.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x03d_shop_sell.h).
    /// </summary>
    public readonly ref struct S2C_0x03D_ShopSell
    {
        public const ushort PacketId = 0x03D;

        public uint Price { get; }
        public byte Slot { get; }
        public byte Type { get; }
        public uint Count { get; }
        public bool IsValid { get; }

        public S2C_0x03D_ShopSell(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 12)
            {
                Price = 0;
                Slot = 0;
                Type = 0;
                Count = 0;
                IsValid = false;
                return;
            }

            Price = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Slot = payload[4];
            Type = payload[5];
            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x03E: Open shop window notice.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x03e_shop_open.h).
    /// </summary>
    public readonly ref struct S2C_0x03E_ShopOpen
    {
        public const ushort PacketId = 0x03E;

        public ushort ShopListNum { get; }
        public bool IsValid { get; }

        public S2C_0x03E_ShopOpen(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 2)
            {
                ShopListNum = 0;
                IsValid = false;
                return;
            }

            ShopListNum = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x03F: Shop purchase confirmation.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x03f_shop_buy.h).
    /// </summary>
    public readonly ref struct S2C_0x03F_ShopBuy
    {
        public const ushort PacketId = 0x03F;

        public ushort ShopItemIndex { get; }
        public byte BuyState { get; }
        public uint Count { get; }
        public bool IsValid { get; }

        public S2C_0x03F_ShopBuy(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                ShopItemIndex = 0;
                BuyState = 0;
                Count = 0;
                IsValid = false;
                return;
            }

            ShopItemIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            BuyState = payload[2];
            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x04C: Auction house message and search results.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x04c_auc.h).
    /// </summary>
    public readonly ref struct S2C_0x04C_Auc
    {
        public const ushort PacketId = 0x04C;

        public AuctionCommand Command { get; }
        public sbyte AucWorkIndex { get; }
        public sbyte Result { get; }
        public sbyte ResultStatus { get; }
        /// <summary>The parcel's (sale slot's) status byte.</summary>
        public byte ParcelStat { get; }
        /// <summary>The inventory index of the item the parcel refers to.</summary>
        public byte ParcelItemIndex { get; }
        public ushort ItemId { get; }
        public uint Price { get; }
        public uint Count { get; }
        public string SellerName { get; }
        public bool IsValid { get; }

        /// <summary>The parcel's item category (<c>ItemCategory</c>); 0 when the packet carries no parcel.</summary>
        public byte ParcelCategory { get; }

        /// <summary>The parcel's market number (<c>MarketNo</c>; LandSandBoat sends 4, the Jeuno linked market).</summary>
        public uint ParcelMarketNo { get; }

        /// <summary>The parcel's lot number (<c>LotNo</c>).</summary>
        public uint ParcelLotNo { get; }

        /// <summary>
        /// The parcel's raw <c>TimeStamp</c>. XiPackets gives no unit and LandSandBoat never fills it, so it is kept raw.
        /// </summary>
        public uint ParcelTimeStamp { get; }

        /// <summary>The parcel's status as a named value.</summary>
        public AuctionParcelStat Stat => (AuctionParcelStat)ParcelStat;

        /// <summary><c>Result</c> as the byte the client switches on (see <see cref="AuctionResultCode"/>).</summary>
        public byte ResultCode => (byte)Result;

        /// <summary><c>ResultStatus</c> as a named value.</summary>
        public AuctionResultStatus Status => (AuctionResultStatus)(byte)ResultStatus;

        /// <summary>
        /// The command-dependent <c>Param</c> union (payload 4-15), as its three words: the first is a price for AskCommit
        /// (<c>Commission</c>), Bid (<c>BidPrice</c>) and LotIn (<c>LimitPrice</c>), or <c>Kind</c> / <c>Range</c> for
        /// Summary / History.
        /// </summary>
        public uint ParamWord0 { get; }

        /// <summary>Param bytes 4-7: <c>ItemWorkIndex</c> + <c>ItemNo</c> (AskCommit), <c>ItemNo</c> + padding (Bid, Summary, History) or <c>ItemWorkIndex</c> + padding (LotIn).</summary>
        public uint ParamWord1 { get; }

        /// <summary>Param bytes 8-11: <c>ItemStacks</c> (AskCommit, Bid, LotIn).</summary>
        public uint ParamWord2 { get; }

        /// <summary>
        /// The price in <c>Param</c>: the listing fee of an AskCommit reply, the bid of a Bid reply, the asking price of a
        /// LotIn; 0 for the other commands.
        /// </summary>
        public uint ParamPrice => Command is AuctionCommand.AskCommit or AuctionCommand.Bid or AuctionCommand.LotIn ? ParamWord0 : 0u;

        /// <summary>The item id in <c>Param</c>: AskCommit's <c>ItemNo</c> (high word of word 1), Bid's, Summary's and History's (low word); 0 otherwise.</summary>
        public ushort ParamItemId => Command switch
        {
            AuctionCommand.AskCommit => (ushort)(ParamWord1 >> 16),
            AuctionCommand.Bid or AuctionCommand.Info or AuctionCommand.LotCheck => (ushort)(ParamWord1 & 0xFFFF),
            _ => (ushort)0
        };

        /// <summary>The inventory slot in <c>Param</c> (<c>ItemWorkIndex</c>) of an AskCommit or LotIn reply; 0 otherwise.</summary>
        public ushort ParamWorkIndex => Command is AuctionCommand.AskCommit or AuctionCommand.LotIn ? (ushort)(ParamWord1 & 0xFFFF) : (ushort)0;

        /// <summary>The <c>ItemStacks</c> in <c>Param</c> of an AskCommit, Bid or LotIn reply (0 stack, 1 single in the client's request); 0 otherwise.</summary>
        public uint ParamStacks => Command is AuctionCommand.AskCommit or AuctionCommand.Bid or AuctionCommand.LotIn ? ParamWord2 : 0u;

        public S2C_0x04C_Auc(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 20)
            {
                Command = AuctionCommand.Open;
                AucWorkIndex = 0;
                Result = 0;
                ResultStatus = 0;
                ParcelStat = 0;
                ParcelItemIndex = 0;
                ItemId = 0;
                Price = 0;
                Count = 0;
                SellerName = string.Empty;
                ParcelCategory = 0;
                ParcelMarketNo = 0;
                ParcelLotNo = 0;
                ParcelTimeStamp = 0;
                ParamWord0 = 0;
                ParamWord1 = 0;
                ParamWord2 = 0;
                IsValid = false;
                return;
            }

            Command = (AuctionCommand)payload[0];
            AucWorkIndex = (sbyte)payload[1];
            Result = (sbyte)payload[2];
            ResultStatus = (sbyte)payload[3];
            ParamWord0 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            ParamWord1 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(8, 4));
            ParamWord2 = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(12, 4));

            if (payload.Length >= 48)
            {
                var parcel = payload.Slice(16);
                ParcelStat = parcel[0];
                ParcelItemIndex = parcel[2];
                var nameBytes = parcel.Slice(4, 16);
                int nullIdx = nameBytes.IndexOf((byte)0);
                SellerName = nullIdx >= 0 ? Encoding.ASCII.GetString(nameBytes.Slice(0, nullIdx)) : Encoding.ASCII.GetString(nameBytes);
                ItemId = BinaryPrimitives.ReadUInt16LittleEndian(parcel.Slice(20, 2));
                Count = parcel[22];
                ParcelCategory = parcel[23];
                Price = BinaryPrimitives.ReadUInt32LittleEndian(parcel.Slice(24, 4));
                ParcelMarketNo = parcel.Length >= 32 ? BinaryPrimitives.ReadUInt32LittleEndian(parcel.Slice(28, 4)) : 0u;
                ParcelLotNo = parcel.Length >= 36 ? BinaryPrimitives.ReadUInt32LittleEndian(parcel.Slice(32, 4)) : 0u;
                ParcelTimeStamp = parcel.Length >= 40 ? BinaryPrimitives.ReadUInt32LittleEndian(parcel.Slice(36, 4)) : 0u;
            }
            else
            {
                ParcelStat = 0;
                ParcelItemIndex = 0;
                SellerName = string.Empty;
                ItemId = 0;
                Count = 0;
                Price = 0;
                ParcelCategory = 0;
                ParcelMarketNo = 0;
                ParcelLotNo = 0;
                ParcelTimeStamp = 0;
            }

            // The listing-fee and bid replies carry the item and price in Param, not in the parcel.
            if (ItemId == 0) ItemId = ParamItemId;
            if (Price == 0) Price = ParamPrice;

            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x04F (GP_SERV_COMMAND_EQUIP_CLEAR): clears every equipment slot. The server follows it with a 0x050 for
    /// each slot still equipped, so any slot not resent is empty. LSB sends it at login and when it resyncs equipment
    /// after an item transaction. The payload is 4 bytes of padding.
    /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x004F, and the send
    /// points from LandSandBoat (https://github.com/LandSandBoat/server) packets/c2s/0x00a_login.cpp and
    /// entities/char_entity.cpp resyncEquipment.
    /// </summary>
    public readonly ref struct S2C_0x04F_EquipClear
    {
        public const ushort PacketId = 0x04F;
        public bool IsValid => true;

        public S2C_0x04F_EquipClear(ReadOnlySpan<byte> payload)
        {
        }
    }

    /// <summary>
    /// S2C 0x050: Equipped gear slot change update.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x050_equip_list.h).
    /// </summary>
    public readonly ref struct S2C_0x050_EquipList
    {
        public const ushort PacketId = 0x050;

        public byte Slot { get; }
        public EquipSlotId EquipSlot { get; }
        public ContainerId Container { get; }
        public bool IsValid { get; }

        public S2C_0x050_EquipList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 3)
            {
                Slot = 0;
                EquipSlot = EquipSlotId.Main;
                Container = ContainerId.Inventory;
                IsValid = false;
                return;
            }

            Slot = payload[0];
            EquipSlot = (EquipSlotId)payload[1];
            Container = (ContainerId)payload[2];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x082: Guild shop purchase confirmation.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x082_guild_buy.h).
    /// </summary>
    public readonly ref struct S2C_0x082_GuildBuy
    {
        public const ushort PacketId = 0x082;

        public ushort ItemId { get; }
        public byte Count { get; }
        public sbyte Trade { get; }
        public bool IsValid { get; }

        public S2C_0x082_GuildBuy(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 4)
            {
                ItemId = 0;
                Count = 0;
                Trade = 0;
                IsValid = false;
                return;
            }

            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            Count = payload[2];
            Trade = (sbyte)payload[3];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x083: Guild shop items available for purchase.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x083_guild_buylist.h).
    /// </summary>
    public readonly ref struct S2C_0x083_GuildBuyList
    {
        public const ushort PacketId = 0x083;

        public byte Count { get; }
        public byte Stat { get; }
        public ReadOnlySpan<byte> ItemsPayload { get; }
        public bool IsValid { get; }

        public S2C_0x083_GuildBuyList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 242)
            {
                Count = 0;
                Stat = 0;
                ItemsPayload = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            ItemsPayload = payload.Slice(0, 240);
            Count = payload[240];
            Stat = payload[241];
            IsValid = true;
        }

        public (ushort ItemId, byte Stock, byte Max, int Price) GetItem(int index)
        {
            if (index < 0 || index >= Count || index >= 30) return (0, 0, 0, 0);
            var slice = ItemsPayload.Slice(index * 8, 8);
            ushort itemId = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(0, 2));
            byte stock = slice[2];
            byte max = slice[3];
            int price = BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(4, 4));
            return (itemId, stock, max, price);
        }
    }

    /// <summary>
    /// S2C 0x084: Guild shop sale confirmation.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x084_guild_sell.h).
    /// </summary>
    public readonly ref struct S2C_0x084_GuildSell
    {
        public const ushort PacketId = 0x084;

        public ushort ItemId { get; }
        public byte Count { get; }
        public sbyte Trade { get; }
        public bool IsValid { get; }

        public S2C_0x084_GuildSell(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 4)
            {
                ItemId = 0;
                Count = 0;
                Trade = 0;
                IsValid = false;
                return;
            }

            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(0, 2));
            Count = payload[2];
            Trade = (sbyte)payload[3];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x085: Guild shop items accepted for sale.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x085_guild_selllist.h).
    /// </summary>
    public readonly ref struct S2C_0x085_GuildSellList
    {
        public const ushort PacketId = 0x085;

        public byte Count { get; }
        public byte Stat { get; }
        public ReadOnlySpan<byte> ItemsPayload { get; }
        public bool IsValid { get; }

        public S2C_0x085_GuildSellList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 242)
            {
                Count = 0;
                Stat = 0;
                ItemsPayload = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            ItemsPayload = payload.Slice(0, 240);
            Count = payload[240];
            Stat = payload[241];
            IsValid = true;
        }

        public (ushort ItemId, byte Stock, byte Max, int Price) GetItem(int index)
        {
            if (index < 0 || index >= Count || index >= 30) return (0, 0, 0, 0);
            var slice = ItemsPayload.Slice(index * 8, 8);
            ushort itemId = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(0, 2));
            byte stock = slice[2];
            byte max = slice[3];
            int price = BinaryPrimitives.ReadInt32LittleEndian(slice.Slice(4, 4));
            return (itemId, stock, max, price);
        }
    }

    /// <summary>
    /// S2C 0x086: Guild operating status and closing time.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x086_guild_open.h).
    /// </summary>
    public readonly ref struct S2C_0x086_GuildOpen
    {
        public const ushort PacketId = 0x086;

        public ShopOpenStatus Status { get; }

        /// <summary>
        /// The raw <c>Time</c>; its meaning depends on <see cref="Status"/>: unused when open, an hour bitmask when closed
        /// after hours (<see cref="OpenHour"/>, <see cref="CloseHour"/>), the weekly holiday's day number when closed for the
        /// holiday (<see cref="HolidayDay"/>). Bit 31 is a flag, see <see cref="SuppressesMessage"/>.
        /// </summary>
        public uint Time { get; }
        public bool IsValid { get; }

        /// <summary>
        /// Bit 31 of <c>Time</c>: for an after-hours close, the client drops the packet when the guild window is not open;
        /// for the holiday close it prints the message only when the bit is clear (XiPackets 0x0086).
        /// </summary>
        public bool SuppressesMessage => (Time & 0x80000000u) != 0;

        /// <summary>
        /// For <see cref="ShopOpenStatus.Close"/>: the opening hour, the number of low bits of <c>Time</c> before the first set bit
        /// (<c>0x1E0</c> opens at 5). -1 when there is no set bit.
        /// </summary>
        public int OpenHour => Status == ShopOpenStatus.Close ? ReadHours(Time).Open : -1;

        /// <summary>
        /// For <see cref="ShopOpenStatus.Close"/>: the closing hour, the position of the first clear bit after the set run
        /// (<c>0x1E0</c> closes at 9). -1 when there is no set bit.
        /// </summary>
        public int CloseHour => Status == ShopOpenStatus.Close ? ReadHours(Time).Close : -1;

        /// <summary>
        /// For <see cref="ShopOpenStatus.Holiday"/>: the day-of-week number (<c>Time</c> without bit 31, under 8) the client looks up
        /// in its day-name table; -1 when it is out of range or the status is another.
        /// </summary>
        public int HolidayDay => Status == ShopOpenStatus.Holiday && (Time & 0x7FFFFFFFu) < 8 ? (int)(Time & 0x7FFFFFFFu) : -1;

        private static (int Open, int Close) ReadHours(uint time)
        {
            uint bits = time & 0x7FFFFFFFu;
            if (bits == 0) return (-1, -1);
            int open = 0;
            while ((bits & (1u << open)) == 0) open++;
            int close = open;
            while (close < 31 && (bits & (1u << close)) != 0) close++;
            return (open, close);
        }

        public S2C_0x086_GuildOpen(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 8)
            {
                Status = ShopOpenStatus.Close;
                Time = 0;
                IsValid = false;
                return;
            }

            Status = (ShopOpenStatus)payload[0];
            Time = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x105: Target player's bazaar item listing.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x105_bazaar_list.h).
    /// </summary>
    public readonly ref struct S2C_0x105_BazaarList
    {
        public const ushort PacketId = 0x105;

        public uint Price { get; }
        public uint Count { get; }
        public ushort TaxRate { get; }
        public ushort ItemId { get; }
        public byte ItemIndex { get; }
        public ReadOnlySpan<byte> ExtData { get; }
        public bool IsValid { get; }

        public S2C_0x105_BazaarList(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 38)
            {
                Price = 0;
                Count = 0;
                TaxRate = 0;
                ItemId = 0;
                ItemIndex = 0;
                ExtData = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            Price = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            TaxRate = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            ItemIndex = payload[12];
            ExtData = payload.Slice(13, 24);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x106: Bazaar purchase status.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x106_bazaar_buy.h).
    /// </summary>
    public readonly ref struct S2C_0x106_BazaarBuy
    {
        public const ushort PacketId = 0x106;

        public BazaarBuyState State { get; }
        public string TargetName { get; }
        public bool IsValid { get; }

        public S2C_0x106_BazaarBuy(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 20)
            {
                State = BazaarBuyState.Err;
                TargetName = string.Empty;
                IsValid = false;
                return;
            }

            State = (BazaarBuyState)BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            var nameSlice = payload.Slice(4, 16);
            int nullIdx = nameSlice.IndexOf((byte)0);
            TargetName = nullIdx >= 0 ? Encoding.ASCII.GetString(nameSlice.Slice(0, nullIdx)) : Encoding.ASCII.GetString(nameSlice);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x107: Bazaar closed while viewing.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x107_bazaar_close.h).
    /// </summary>
    public readonly ref struct S2C_0x107_BazaarClose
    {
        public const ushort PacketId = 0x107;

        public string SellerName { get; }
        public bool IsValid { get; }

        public S2C_0x107_BazaarClose(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 16)
            {
                SellerName = string.Empty;
                IsValid = false;
                return;
            }

            var nameSlice = payload.Slice(0, 16);
            int nullIdx = nameSlice.IndexOf((byte)0);
            SellerName = nullIdx >= 0 ? Encoding.ASCII.GetString(nameSlice.Slice(0, nullIdx)) : Encoding.ASCII.GetString(nameSlice);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x108: Player entered or left local client's bazaar.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x108_bazaar_shopping.h).
    /// </summary>
    public readonly ref struct S2C_0x108_BazaarShopping
    {
        public const ushort PacketId = 0x108;

        public uint UniqueNo { get; }
        public BazaarShoppingState State { get; }
        public byte HideLevel { get; }
        public ushort ActIndex { get; }
        public string BuyerName { get; }
        public bool IsValid { get; }

        public S2C_0x108_BazaarShopping(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 28)
            {
                UniqueNo = 0;
                State = BazaarShoppingState.End;
                HideLevel = 0;
                ActIndex = 0;
                BuyerName = string.Empty;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            State = (BazaarShoppingState)BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            HideLevel = payload[8];
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            var nameSlice = payload.Slice(12, 16);
            int nullIdx = nameSlice.IndexOf((byte)0);
            BuyerName = nullIdx >= 0 ? Encoding.ASCII.GetString(nameSlice.Slice(0, nullIdx)) : Encoding.ASCII.GetString(nameSlice);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x109: Another player purchased an item from local bazaar.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x109_bazaar_sell.h).
    /// </summary>
    public readonly ref struct S2C_0x109_BazaarSell
    {
        public const ushort PacketId = 0x109;

        public uint UniqueNo { get; }
        public uint Count { get; }
        public ushort ActIndex { get; }
        public ushort BazaarActIndex { get; }
        public string BuyerName { get; }
        public byte Slot { get; }
        public bool IsValid { get; }

        public S2C_0x109_BazaarSell(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 32)
            {
                UniqueNo = 0;
                Count = 0;
                ActIndex = 0;
                BazaarActIndex = 0;
                BuyerName = string.Empty;
                Slot = 0;
                IsValid = false;
                return;
            }

            UniqueNo = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(4, 4));
            ActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(8, 2));
            BazaarActIndex = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(10, 2));
            var nameSlice = payload.Slice(12, 16);
            int nullIdx = nameSlice.IndexOf((byte)0);
            BuyerName = nullIdx >= 0 ? Encoding.ASCII.GetString(nameSlice.Slice(0, nullIdx)) : Encoding.ASCII.GetString(nameSlice);
            Slot = payload[28];
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x10A: Item successfully sold from personal bazaar notification.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x10a_bazaar_sale.h).
    /// </summary>
    public readonly ref struct S2C_0x10A_BazaarSale
    {
        public const ushort PacketId = 0x10A;

        public uint Count { get; }
        public ushort ItemId { get; }
        public string BuyerName { get; }
        public bool IsValid { get; }

        public S2C_0x10A_BazaarSale(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 24)
            {
                Count = 0;
                ItemId = 0;
                BuyerName = string.Empty;
                IsValid = false;
                return;
            }

            Count = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(0, 4));
            ItemId = BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2));
            var nameSlice = payload.Slice(6, 16);
            int nullIdx = nameSlice.IndexOf((byte)0);
            BuyerName = nullIdx >= 0 ? Encoding.ASCII.GetString(nameSlice.Slice(0, nullIdx)) : Encoding.ASCII.GetString(nameSlice);
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x113: Player currency update 1 (Sparks, Accolades, Beastcoins, Fewell, Guild Points, Seals, etc.).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x113_currencies_1.h).
    /// </summary>
    public readonly ref struct S2C_0x113_Currencies1
    {
        public const ushort PacketId = 0x113;

        public int ConquestSandoria { get; }
        public int ConquestBastok { get; }
        public int ConquestWindurst { get; }
        public ushort BeastmansSeals { get; }
        public ushort KindredsSeals { get; }
        public ushort KindredsCrests { get; }
        public ushort HighKindredsCrests { get; }
        public ushort SacredKindredsCrests { get; }
        public ushort AncientBeastcoins { get; }
        public ushort ValorPoints { get; }
        public ushort Scylds { get; }
        public int SparksOfEminence { get; }
        public int ImperialStanding { get; }
        public int AlliedNotes { get; }
        public ushort LoginPoints { get; }
        public int Cruor { get; }
        public int UnityAccolades { get; }
        public ushort Deeds { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        /// <summary>
        /// Any currency of the packet by name (guild points, cinders, zeni, tokens, assault points, crystals stored and the
        /// rest; see <see cref="Currency1Kind"/>). 0 when the packet is too short for the field.
        /// </summary>
        public int GetCurrency(Currency1Kind kind) => IsValid ? CurrencyLayout.Read(_payload, kind) : 0;

        public S2C_0x113_Currencies1(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 28)
            {
                ConquestSandoria = 0;
                ConquestBastok = 0;
                ConquestWindurst = 0;
                BeastmansSeals = 0;
                KindredsSeals = 0;
                KindredsCrests = 0;
                HighKindredsCrests = 0;
                SacredKindredsCrests = 0;
                AncientBeastcoins = 0;
                ValorPoints = 0;
                Scylds = 0;
                SparksOfEminence = 0;
                ImperialStanding = 0;
                AlliedNotes = 0;
                LoginPoints = 0;
                Cruor = 0;
                UnityAccolades = 0;
                Deeds = 0;
                IsValid = false;
                return;
            }

            ConquestSandoria = payload.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0, 4)) : 0;
            ConquestBastok = payload.Length >= 8 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(4, 4)) : 0;
            ConquestWindurst = payload.Length >= 12 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(8, 4)) : 0;
            BeastmansSeals = payload.Length >= 14 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(12, 2)) : (ushort)0;
            KindredsSeals = payload.Length >= 16 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(14, 2)) : (ushort)0;
            KindredsCrests = payload.Length >= 18 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(16, 2)) : (ushort)0;
            HighKindredsCrests = payload.Length >= 20 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(18, 2)) : (ushort)0;
            SacredKindredsCrests = payload.Length >= 22 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(20, 2)) : (ushort)0;
            AncientBeastcoins = payload.Length >= 24 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(22, 2)) : (ushort)0;
            ValorPoints = payload.Length >= 26 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(24, 2)) : (ushort)0;
            Scylds = payload.Length >= 28 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(26, 2)) : (ushort)0;
            SparksOfEminence = payload.Length >= 116 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(112, 4)) : 0;
            ImperialStanding = payload.Length >= 124 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(120, 4)) : 0;
            AlliedNotes = payload.Length >= 164 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(160, 4)) : 0;
            LoginPoints = payload.Length >= 168 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(166, 2)) : (ushort)0;
            Cruor = payload.Length >= 172 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(168, 4)) : 0;
            UnityAccolades = payload.Length >= 228 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(224, 4)) : 0;
            Deeds = payload.Length >= 246 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(244, 2)) : (ushort)0;
            IsValid = true;
        }
    }

    /// <summary>
    /// S2C 0x116: Equipment set item validation confirmation.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x116_equipset_valid.h).
    /// </summary>
    public readonly ref struct S2C_0x116_EquipsetValid
    {
        public const ushort PacketId = 0x116;

        public ReadOnlySpan<byte> ItemsPayload { get; }
        public bool IsValid { get; }

        public S2C_0x116_EquipsetValid(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < 68)
            {
                ItemsPayload = ReadOnlySpan<byte>.Empty;
                IsValid = false;
                return;
            }

            ItemsPayload = payload.Slice(0, 68);
            IsValid = true;
        }

        public (bool HasItem, bool RemoveItem, ContainerId Container, byte ItemIndex, ushort ItemId) GetItem(int index)
        {
            if (index < 0 || index >= 17 || !IsValid) return (false, false, ContainerId.Inventory, 0, 0);
            var slice = ItemsPayload.Slice(index * 4, 4);
            byte flags = slice[0];
            bool hasItem = (flags & 0x01) != 0;
            bool removeItem = (flags & 0x02) != 0;
            ContainerId container = (ContainerId)((flags >> 2) & 0x3F);
            byte itemIndex = slice[1];
            ushort itemId = BinaryPrimitives.ReadUInt16LittleEndian(slice.Slice(2, 2));
            return (hasItem, removeItem, container, itemIndex, itemId);
        }
    }

    /// <summary>
    /// S2C 0x117: Equipment set change result. <see cref="GetItemChanged"/> lists the pieces the set tried to equip
    /// and <see cref="GetItemEquipped"/> the pieces now worn; a slot where the two differ failed to equip.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x117_equipset_res.h)
    /// and XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/server/0x0117).
    /// </summary>
    public readonly ref struct S2C_0x117_EquipsetRes
    {
        public const ushort PacketId = 0x117;
        public const int SlotCount = 16;
        private const int ChangedOffset = 4;
        private const int EquippedOffset = ChangedOffset + SlotCount * 4;

        public byte Count { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        public S2C_0x117_EquipsetRes(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 4)
            {
                Count = 0;
                IsValid = false;
                return;
            }

            Count = payload[0];
            IsValid = true;
        }

        /// <summary>Entry <paramref name="index"/> (0 to <see cref="Count"/> - 1) of the items the set changed.</summary>
        public (byte ItemIndex, EquipSlotId EquipSlot, ContainerId Container) GetItemChanged(int index) =>
            index < Count ? ReadEntry(ChangedOffset, index) : default;

        /// <summary>What is worn in equipment slot entry <paramref name="index"/> (0-15) after the change.</summary>
        public (byte ItemIndex, EquipSlotId EquipSlot, ContainerId Container) GetItemEquipped(int index) =>
            ReadEntry(EquippedOffset, index);

        private (byte, EquipSlotId, ContainerId) ReadEntry(int offset, int index)
        {
            int at = offset + index * 4;
            if (!IsValid || index < 0 || index >= SlotCount || _payload.Length < at + 4) return default;
            return (_payload[at], (EquipSlotId)_payload[at + 1], (ContainerId)_payload[at + 2]);
        }
    }

    /// <summary>
    /// S2C 0x118: Player currency update 2 (Bayld, Kinetic units, Silt, Beads, Hallmarks, Stones, etc.).
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/s2c/0x118_currencies_2.h).
    /// </summary>
    public readonly ref struct S2C_0x118_Currencies2
    {
        public const ushort PacketId = 0x118;

        public int Bayld { get; }
        public ushort KineticUnits { get; }
        public byte CoalitionImprimaturs { get; }
        public int ObsidianFragments { get; }
        public int MweyaPlasm { get; }
        public ushort EschaBeads { get; }
        public int EschaSilt { get; }
        public int Potpourri { get; }
        public int Hallmarks { get; }
        public int TotalHallmarks { get; }
        public int BadgesOfGallantry { get; }
        public int DomainPoints { get; }
        public int MogSegments { get; }
        public int Gallimaufry { get; }
        public bool IsValid { get; }

        private readonly ReadOnlySpan<byte> _payload;

        /// <summary>
        /// Any currency of the packet by name (the Salvage and Nyzul stones, Mystical Canteens, Aman vouchers, crafter points
        /// and the rest; see <see cref="Currency2Kind"/>). 0 when the packet is too short for the field.
        /// </summary>
        public int GetCurrency(Currency2Kind kind) => IsValid ? CurrencyLayout.Read(_payload, kind) : 0;

        public S2C_0x118_Currencies2(ReadOnlySpan<byte> payload)
        {
            _payload = payload;
            if (payload.Length < 20)
            {
                Bayld = 0;
                KineticUnits = 0;
                CoalitionImprimaturs = 0;
                ObsidianFragments = 0;
                MweyaPlasm = 0;
                EschaBeads = 0;
                EschaSilt = 0;
                Potpourri = 0;
                Hallmarks = 0;
                TotalHallmarks = 0;
                BadgesOfGallantry = 0;
                DomainPoints = 0;
                MogSegments = 0;
                Gallimaufry = 0;
                IsValid = false;
                return;
            }

            Bayld = payload.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(0, 4)) : 0;
            KineticUnits = payload.Length >= 6 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(4, 2)) : (ushort)0;
            CoalitionImprimaturs = payload.Length >= 7 ? payload[6] : (byte)0;
            ObsidianFragments = payload.Length >= 12 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(8, 4)) : 0;
            MweyaPlasm = payload.Length >= 20 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(16, 4)) : 0;
            EschaBeads = payload.Length >= 72 ? BinaryPrimitives.ReadUInt16LittleEndian(payload.Slice(70, 2)) : (ushort)0;
            EschaSilt = payload.Length >= 76 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(72, 4)) : 0;
            Potpourri = payload.Length >= 80 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(76, 4)) : 0;
            Hallmarks = payload.Length >= 84 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(80, 4)) : 0;
            TotalHallmarks = payload.Length >= 88 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(84, 4)) : 0;
            BadgesOfGallantry = payload.Length >= 92 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(88, 4)) : 0;
            DomainPoints = payload.Length >= 132 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(128, 4)) : 0;
            MogSegments = payload.Length >= 140 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(136, 4)) : 0;
            Gallimaufry = payload.Length >= 144 ? BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(140, 4)) : 0;
            IsValid = true;
        }
    }

    #endregion

    #region Outbound C2S Builders

    /// <summary>
    /// Outbound C2S builder methods for Inventory & Economy actions.
    /// Operates completely zero-allocation directly into caller-provided spans.
    /// </summary>
    public static class InventoryPacketBuilders
    {
        /// <summary>
        /// C2S 0x028: Drops an item from inventory.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x028_item_dump.h).
        /// </summary>
        public static int BuildItemDump(Span<byte> destination, ushort sequenceId, uint count, ContainerId container, byte slot)
        {
            PacketHeader.Write(destination, 0x028, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), count);
            payload[4] = (byte)container;
            payload[5] = slot;
            return 12;
        }

        /// <summary>
        /// C2S 0x029: Moves an item between containers/slots.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x029_item_move.h).
        /// </summary>
        public static int BuildItemMove(Span<byte> destination, ushort sequenceId, uint count, ContainerId srcCont, byte srcSlot, ContainerId dstCont, byte dstSlot)
        {
            PacketHeader.Write(destination, 0x029, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), count);
            payload[4] = (byte)srcCont;
            payload[5] = (byte)dstCont;
            payload[6] = srcSlot;
            payload[7] = dstSlot;
            return 12;
        }

        /// <summary>
        /// C2S 0x032: Initiates a trade request with a target entity.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x032_trade_req.h).
        /// </summary>
        public static int BuildTradeReq(Span<byte> destination, ushort sequenceId, uint targetServerId, ushort targetIndex)
        {
            PacketHeader.Write(destination, 0x032, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), targetServerId);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(4, 2), targetIndex);
            return 12;
        }

        /// <summary>
        /// C2S 0x033: Responds to a trade request or alters trade progress.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x033_trade_res.h).
        /// </summary>
        public static int BuildTradeRes(Span<byte> destination, ushort sequenceId, TradeClientKind kind, ushort tradeCounter)
        {
            PacketHeader.Write(destination, 0x033, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), (uint)kind);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(4, 2), tradeCounter);
            return 12;
        }

        /// <summary>
        /// C2S 0x034: Sets an item into the trade window.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x034_trade_list.h).
        /// </summary>
        public static int BuildTradeList(Span<byte> destination, ushort sequenceId, uint count, ushort itemId, byte slot, byte tradeIndex)
        {
            PacketHeader.Write(destination, 0x034, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), count);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(4, 2), itemId);
            payload[6] = slot;
            payload[7] = tradeIndex;
            return 12;
        }

        /// <summary>
        /// C2S 0x036: Completes a trade with an NPC (e.g. quest or delivery).
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x036_item_transfer.h).
        /// </summary>
        public static int BuildItemTransfer(Span<byte> destination, ushort sequenceId, uint targetServerId, ushort targetIndex, ReadOnlySpan<(byte Slot, uint Count)> items)
        {
            PacketHeader.Write(destination, 0x036, 16, sequenceId);
            var payload = destination.Slice(4, 60);
            payload.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), targetServerId);
            int count = Math.Min(items.Length, 10);
            for (int i = 0; i < count; i++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4 + (i * 4), 4), items[i].Count);
                payload[44 + i] = items[i].Slot;
            }

            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(54, 2), targetIndex);
            payload[56] = (byte)count;
            return 64;
        }

        /// <summary>
        /// C2S 0x037: Uses an item.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x037_item_use.h).
        /// </summary>
        public static int BuildItemUse(Span<byte> destination, ushort sequenceId, uint targetServerId, ushort targetIndex, uint count, byte slot, ContainerId container)
        {
            PacketHeader.Write(destination, 0x037, 5, sequenceId);
            var payload = destination.Slice(4, 16);
            payload.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), targetServerId);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), count);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(8, 2), targetIndex);
            payload[10] = slot;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(12, 4), (uint)container);
            return 20;
        }

        /// <summary>
        /// C2S 0x03A: Requests sorting / auto-stacking of a container.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x03a_item_stack.h).
        /// </summary>
        public static int BuildItemStack(Span<byte> destination, ushort sequenceId, ContainerId container)
        {
            PacketHeader.Write(destination, 0x03A, 2, sequenceId);
            var payload = destination.Slice(4, 4);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), (uint)container);
            return 8;
        }

        /// <summary>
        /// C2S 0x03B: Interacts with a subcontainer item (e.g. mannequin).
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x03b_subcontainer.h).
        /// </summary>
        public static int BuildSubcontainer(
            Span<byte> destination,
            ushort sequenceId,
            SubcontainerKind kind,
            ContainerId mannequinCont,
            byte mannequinSlot,
            SubcontainerSlotIndex slotIndex,
            ContainerId equipCont,
            byte equipSlot)
        {
            PacketHeader.Write(destination, 0x03B, 8, sequenceId);
            var payload = destination.Slice(4, 28);
            payload.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), (uint)kind);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), (uint)mannequinCont);
            payload[8] = mannequinSlot;
            payload[9] = (byte)slotIndex;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(12, 4), (uint)equipCont);
            payload[16] = equipSlot;
            return 32;
        }

        /// <summary>
        /// C2S 0x04E: Interacts with the Auction House. 60 bytes: command, work index, two result bytes, a 12-byte
        /// parameter union and the 40-byte parcel the client leaves zeroed. The union by command:
        /// AskCommit (0x04) <c>Commission</c> u32 (the asking price) at +4, <c>ItemWorkIndex</c> u16 (inventory slot) at +8,
        /// <c>ItemNo</c> u16 at +10, <c>ItemStacks</c> u32 at +12; LotIn (0x0B) <c>LimitPrice</c> u32 at +4,
        /// <c>ItemWorkIndex</c> u16 at +8, <c>ItemStacks</c> u32 at +12; Bid (0x0E) <c>BidPrice</c> u32 at +4, <c>ItemNo</c>
        /// u16 at +8, <c>ItemStacks</c> u32 at +12. <c>ItemStacks</c> is 0 for a stack and 1 for a single item; Info, WorkCheck,
        /// LotCancel and LotCheck carry no parameter. <paramref name="stacks"/> is that raw value.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x04e_auc.h)
        /// and XiPackets (https://github.com/atom0s/XiPackets/tree/main/world/client/0x004E), which gives the size as 0x3C.
        /// </summary>
        public static int BuildAuctionRequest(
            Span<byte> destination,
            ushort sequenceId,
            AuctionCommand command,
            sbyte aucWorkIndex,
            ushort itemId = 0,
            uint price = 0,
            uint stacks = 0,
            ushort itemWorkIndex = 0)
        {
            PacketHeader.Write(destination, 0x04E, 15, sequenceId);
            var payload = destination.Slice(4, 56);
            payload.Clear();

            payload[0] = (byte)command;
            payload[1] = (byte)aucWorkIndex;

            switch (command)
            {
                case AuctionCommand.Bid:
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), price);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(8, 2), itemId);
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(12, 4), stacks);
                    break;
                case AuctionCommand.AskCommit:
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), price);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(8, 2), itemWorkIndex);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(10, 2), itemId);
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(12, 4), stacks);
                    break;
                case AuctionCommand.LotIn:
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), price);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(8, 2), itemWorkIndex);
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(12, 4), stacks);
                    break;
            }
            return 60;
        }

        /// <summary>
        /// C2S 0x050: Equips a single item into an equipment slot.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x050_equip_set.h).
        /// </summary>
        public static int BuildEquipSet(Span<byte> destination, ushort sequenceId, byte slot, EquipSlotId equipSlot, ContainerId container)
        {
            PacketHeader.Write(destination, 0x050, 2, sequenceId);
            var payload = destination.Slice(4, 4);
            payload.Clear();
            payload[0] = slot;
            payload[1] = (byte)equipSlot;
            payload[2] = (byte)container;
            return 8;
        }

        /// <summary>
        /// C2S 0x051: Equips an entire equipment set.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x051_equipset_set.h).
        /// </summary>
        public static int BuildEquipsetSet(Span<byte> destination, ushort sequenceId, ReadOnlySpan<(byte Slot, EquipSlotId EquipSlot, ContainerId Container)> items)
        {
            PacketHeader.Write(destination, 0x051, 18, sequenceId);
            var payload = destination.Slice(4, 68);
            payload.Clear();

            int count = Math.Min(items.Length, 16);
            payload[0] = (byte)count;
            for (int i = 0; i < count; i++)
            {
                int offset = 4 + (i * 4);
                payload[offset] = items[i].Slot;
                payload[offset + 1] = (byte)items[i].EquipSlot;
                payload[offset + 2] = (byte)items[i].Container;
            }
            return 72;
        }

        /// <summary>
        /// C2S 0x052: Validates changes to an equipment set.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x052_equipset_check.h).
        /// Packet structure referenced from XiPackets (https://github.com/atom0s/XiPackets), world/client 0x0052:
        /// <c>ItemChange</c> holds the changed slot and <c>Equipment[16]</c> the rest of the set, with the entry
        /// for the replaced slot left all zero.
        /// </summary>
        /// <param name="change">The item change being applied to <paramref name="equipSlot"/>.</param>
        /// <param name="equipment">The other items already in the set, indexed by equipment slot (at most 16;
        /// missing entries stay zero).</param>
        public static int BuildEquipsetCheck(Span<byte> destination, ushort sequenceId, EquipSlotId equipSlot, EquipsetRequestItem change, ReadOnlySpan<EquipsetRequestItem> equipment = default)
        {
            PacketHeader.Write(destination, 0x052, 19, sequenceId);
            var payload = destination.Slice(4, 72);
            payload.Clear();

            payload[0] = (byte)equipSlot;
            WriteEquipsetRequestItem(payload.Slice(4, 4), change);
            int count = Math.Min(equipment.Length, 16);
            for (int i = 0; i < count; i++)
            {
                WriteEquipsetRequestItem(payload.Slice(8 + (i * 4), 4), equipment[i]);
            }
            return 76;
        }

        /// <summary>
        /// C2S 0x052 for a plain item placement: <paramref name="slot"/> in <paramref name="container"/> is put into
        /// <paramref name="equipSlot"/> and no other set items are sent.
        /// </summary>
        public static int BuildEquipsetCheck(Span<byte> destination, ushort sequenceId, EquipSlotId equipSlot, byte slot, ContainerId container, ushort itemId)
            => BuildEquipsetCheck(destination, sequenceId, equipSlot, new EquipsetRequestItem(true, false, container, slot, itemId));

        private static void WriteEquipsetRequestItem(Span<byte> destination, EquipsetRequestItem item)
        {
            destination[0] = (byte)(((byte)item.Container & 0x3F) << 2 | (item.Remove ? 0x02 : 0) | (item.HasItem ? 0x01 : 0));
            destination[1] = item.ItemIndex;
            BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(2, 2), item.ItemNo);
        }

        /// <summary>
        /// C2S 0x053: Configures lockstyle appearance.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x053_lockstyle.h).
        /// Flags referenced from XiPackets (https://github.com/atom0s/XiPackets), world/client 0x0053.
        /// </summary>
        /// <param name="echo">Sets Flags bit 0, the <c>/lockstyleset</c> "echo" sub-command.</param>
        public static int BuildLockstyle(Span<byte> destination, ushort sequenceId, LockstyleMode mode, ReadOnlySpan<(byte Slot, EquipSlotId EquipSlot, ContainerId Container, ushort ItemId)> items, bool echo = false)
        {
            PacketHeader.Write(destination, 0x053, 34, sequenceId);
            var payload = destination.Slice(4, 132);
            payload.Clear();

            int count = Math.Min(items.Length, 16);
            payload[0] = (byte)count;
            payload[1] = (byte)mode;
            payload[2] = (byte)(echo ? 0x01 : 0x00);

            for (int i = 0; i < count; i++)
            {
                int offset = 4 + (i * 8);
                payload[offset] = items[i].Slot;
                payload[offset + 1] = (byte)items[i].EquipSlot;
                payload[offset + 2] = (byte)items[i].Container;
                BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(offset + 4, 2), items[i].ItemId);
            }
            return 136;
        }

        /// <summary>
        /// C2S 0x083: Purchases items from an NPC shop.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x083_shop_buy.h).
        /// </summary>
        public static int BuildShopBuy(Span<byte> destination, ushort sequenceId, uint count, ushort shopNo, ushort shopItemIndex, byte propertyItemIndex)
        {
            PacketHeader.Write(destination, 0x083, 4, sequenceId);
            var payload = destination.Slice(4, 12);
            payload.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), count);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(4, 2), shopNo);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(6, 2), shopItemIndex);
            payload[8] = propertyItemIndex;
            return 16;
        }

        /// <summary>
        /// C2S 0x084: Requests an appraisal to sell an item to a shop.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x084_shop_sell_req.h).
        /// </summary>
        public static int BuildShopSellReq(Span<byte> destination, ushort sequenceId, uint count, ushort itemId, byte slot)
        {
            PacketHeader.Write(destination, 0x084, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();

            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), count);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(4, 2), itemId);
            payload[6] = slot;
            return 12;
        }

        /// <summary>
        /// C2S 0x085: Confirms selling an appraised item to a shop.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x085_shop_sell_set.h).
        /// </summary>
        public static int BuildShopSellSet(Span<byte> destination, ushort sequenceId, ushort sellFlag = 1)
        {
            PacketHeader.Write(destination, 0x085, 2, sequenceId);
            var payload = destination.Slice(4, 4);
            payload.Clear();
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(0, 2), sellFlag);
            return 8;
        }

        /// <summary>
        /// C2S 0x104: Exits browsing a player's bazaar.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x104_bazaar_exit.h).
        /// </summary>
        public static int BuildBazaarExit(Span<byte> destination, ushort sequenceId)
        {
            PacketHeader.Write(destination, 0x104, 1, sequenceId);
            return 4;
        }

        /// <summary>
        /// C2S 0x105: Requests to view another player's bazaar.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x105_bazaar_list.h).
        /// </summary>
        public static int BuildBazaarList(Span<byte> destination, ushort sequenceId, uint targetServerId, ushort targetIndex)
        {
            PacketHeader.Write(destination, 0x105, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), targetServerId);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.Slice(4, 2), targetIndex);
            return 12;
        }

        /// <summary>
        /// C2S 0x106: Purchases an item from another player's bazaar.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x106_bazaar_buy.h).
        /// </summary>
        public static int BuildBazaarBuy(Span<byte> destination, ushort sequenceId, byte bazaarItemIndex, uint count)
        {
            PacketHeader.Write(destination, 0x106, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            payload[0] = bazaarItemIndex;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), count);
            return 12;
        }

        /// <summary>
        /// C2S 0x109: Opens local player's bazaar.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x109_bazaar_open.h).
        /// </summary>
        public static int BuildBazaarOpen(Span<byte> destination, ushort sequenceId)
        {
            PacketHeader.Write(destination, 0x109, 1, sequenceId);
            return 4;
        }

        /// <summary>
        /// C2S 0x10A: Sets price on an item in local player's personal bazaar.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x10a_bazaar_itemset.h).
        /// </summary>
        public static int BuildBazaarItemSet(Span<byte> destination, ushort sequenceId, byte slot, uint price)
        {
            PacketHeader.Write(destination, 0x10A, 3, sequenceId);
            var payload = destination.Slice(4, 8);
            payload.Clear();
            payload[0] = slot;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(4, 4), price);
            return 12;
        }

        /// <summary>
        /// C2S 0x10B: Closes local bazaar or clears listing.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x10b_bazaar_close.h).
        /// </summary>
        public static int BuildBazaarClose(Span<byte> destination, ushort sequenceId, uint allListClearFlag = 0)
        {
            PacketHeader.Write(destination, 0x10B, 2, sequenceId);
            var payload = destination.Slice(4, 4);
            payload.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(payload.Slice(0, 4), allListClearFlag);
            return 8;
        }

        /// <summary>
        /// C2S 0x10F: Requests Currencies 1 update.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x10f_currencies_1.h).
        /// </summary>
        public static int BuildCurrencies1Request(Span<byte> destination, ushort sequenceId)
        {
            PacketHeader.Write(destination, 0x10F, 1, sequenceId);
            return 4;
        }

        /// <summary>
        /// C2S 0x115: Requests Currencies 2 update.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/packets/c2s/0x115_currencies_2.h).
        /// </summary>
        public static int BuildCurrencies2Request(Span<byte> destination, ushort sequenceId)
        {
            PacketHeader.Write(destination, 0x115, 1, sequenceId);
            return 4;
        }
    }

    #endregion
}

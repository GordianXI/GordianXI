// src/Gordian.Core/Network/Packets/InventoryPacketModule.cs
using System;
using System.Buffers;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.World;

namespace Gordian.Core.Network.Packets
{
    /// <summary>
    /// Domain module managing multi-container inventory, currencies, equipment sets,
    /// player/NPC trade sessions, NPC/guild shops, player bazaars, and the Auction House.
    /// Operates zero-allocation on inbound packet parsing.
    /// </summary>
    public sealed class InventoryPacketModule
    {
        private readonly InventoryState _inventoryState;
        private readonly LocalPlayerState _localPlayerState;
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;
        private readonly Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? _logPacketCallback;
        private ushort _sequenceNumber;

        public InventoryState State => _inventoryState;
        public bool LogOutboundOnRoute { get; set; } = true;

        /// <summary>S2C 0x11C: the item ids a style lock (C2S 0x053 Set) could not use, one error line each.</summary>
        public event Action<ushort[]>? LockstyleFailed;

        public InventoryPacketModule(
            InventoryState inventoryState,
            LocalPlayerState localPlayerState,
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback,
            Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? logPacketCallback = null)
        {
            _inventoryState = inventoryState ?? throw new ArgumentNullException(nameof(inventoryState));
            _localPlayerState = localPlayerState ?? throw new ArgumentNullException(nameof(localPlayerState));
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));
            _logPacketCallback = logPacketCallback;
        }

        public void Register(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);

            dispatcher.Register(S2C_0x01C_ItemMax.PacketId, HandleItemMax);
            dispatcher.Register(S2C_0x01D_ItemSame.PacketId, HandleItemSame);
            dispatcher.Register(S2C_0x01E_ItemNum.PacketId, HandleItemNum);
            dispatcher.Register(S2C_0x01F_ItemList.PacketId, HandleItemList);
            dispatcher.Register(S2C_0x020_ItemAttr.PacketId, HandleItemAttr);
            dispatcher.Register(S2C_0x021_ItemTradeReq.PacketId, HandleItemTradeReq);
            dispatcher.Register(S2C_0x022_ItemTradeRes.PacketId, HandleItemTradeRes);
            dispatcher.Register(S2C_0x023_ItemTradeList.PacketId, HandleItemTradeList);
            dispatcher.Register(S2C_0x025_ItemTradeMyList.PacketId, HandleItemTradeMyList);
            dispatcher.Register(S2C_0x026_ItemSubcontainer.PacketId, HandleItemSubcontainer);
            dispatcher.Register(S2C_0x03C_ShopList.PacketId, HandleShopList);
            dispatcher.Register(S2C_0x03D_ShopSell.PacketId, HandleShopSell);
            dispatcher.Register(S2C_0x03E_ShopOpen.PacketId, HandleShopOpen);
            dispatcher.Register(S2C_0x03F_ShopBuy.PacketId, HandleShopBuy);
            dispatcher.Register(S2C_0x04C_Auc.PacketId, HandleAuc);
            dispatcher.Register(S2C_0x04F_EquipClear.PacketId, HandleEquipClear);
            dispatcher.Register(S2C_0x050_EquipList.PacketId, HandleEquipList);
            dispatcher.Register(S2C_0x082_GuildBuy.PacketId, HandleGuildBuy);
            dispatcher.Register(S2C_0x083_GuildBuyList.PacketId, HandleGuildBuyList);
            dispatcher.Register(S2C_0x084_GuildSell.PacketId, HandleGuildSell);
            dispatcher.Register(S2C_0x085_GuildSellList.PacketId, HandleGuildSellList);
            dispatcher.Register(S2C_0x086_GuildOpen.PacketId, HandleGuildOpen);
            dispatcher.Register(S2C_0x105_BazaarList.PacketId, HandleBazaarList);
            dispatcher.Register(S2C_0x106_BazaarBuy.PacketId, HandleBazaarBuy);
            dispatcher.Register(S2C_0x107_BazaarClose.PacketId, HandleBazaarClose);
            dispatcher.Register(S2C_0x108_BazaarShopping.PacketId, HandleBazaarShopping);
            dispatcher.Register(S2C_0x109_BazaarSell.PacketId, HandleBazaarSell);
            dispatcher.Register(S2C_0x10A_BazaarSale.PacketId, HandleBazaarSale);
            dispatcher.Register(S2C_0x113_Currencies1.PacketId, HandleCurrencies1);
            dispatcher.Register(S2C_0x116_EquipsetValid.PacketId, HandleEquipsetValid);
            dispatcher.Register(S2C_0x117_EquipsetRes.PacketId, HandleEquipsetRes);
            dispatcher.Register(S2C_0x118_Currencies2.PacketId, HandleCurrencies2);
            dispatcher.Register(S2C_0x11C_LockstyleError.PacketId, HandleLockstyleError);
        }

        public void Unregister(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);

            dispatcher.Unregister(S2C_0x01C_ItemMax.PacketId);
            dispatcher.Unregister(S2C_0x01D_ItemSame.PacketId);
            dispatcher.Unregister(S2C_0x01E_ItemNum.PacketId);
            dispatcher.Unregister(S2C_0x01F_ItemList.PacketId);
            dispatcher.Unregister(S2C_0x020_ItemAttr.PacketId);
            dispatcher.Unregister(S2C_0x021_ItemTradeReq.PacketId);
            dispatcher.Unregister(S2C_0x022_ItemTradeRes.PacketId);
            dispatcher.Unregister(S2C_0x023_ItemTradeList.PacketId);
            dispatcher.Unregister(S2C_0x025_ItemTradeMyList.PacketId);
            dispatcher.Unregister(S2C_0x026_ItemSubcontainer.PacketId);
            dispatcher.Unregister(S2C_0x03C_ShopList.PacketId);
            dispatcher.Unregister(S2C_0x03D_ShopSell.PacketId);
            dispatcher.Unregister(S2C_0x03E_ShopOpen.PacketId);
            dispatcher.Unregister(S2C_0x03F_ShopBuy.PacketId);
            dispatcher.Unregister(S2C_0x04C_Auc.PacketId);
            dispatcher.Unregister(S2C_0x04F_EquipClear.PacketId);
            dispatcher.Unregister(S2C_0x050_EquipList.PacketId);
            dispatcher.Unregister(S2C_0x082_GuildBuy.PacketId);
            dispatcher.Unregister(S2C_0x083_GuildBuyList.PacketId);
            dispatcher.Unregister(S2C_0x084_GuildSell.PacketId);
            dispatcher.Unregister(S2C_0x085_GuildSellList.PacketId);
            dispatcher.Unregister(S2C_0x086_GuildOpen.PacketId);
            dispatcher.Unregister(S2C_0x105_BazaarList.PacketId);
            dispatcher.Unregister(S2C_0x106_BazaarBuy.PacketId);
            dispatcher.Unregister(S2C_0x107_BazaarClose.PacketId);
            dispatcher.Unregister(S2C_0x108_BazaarShopping.PacketId);
            dispatcher.Unregister(S2C_0x109_BazaarSell.PacketId);
            dispatcher.Unregister(S2C_0x10A_BazaarSale.PacketId);
            dispatcher.Unregister(S2C_0x113_Currencies1.PacketId);
            dispatcher.Unregister(S2C_0x116_EquipsetValid.PacketId);
            dispatcher.Unregister(S2C_0x117_EquipsetRes.PacketId);
            dispatcher.Unregister(S2C_0x118_Currencies2.PacketId);
            dispatcher.Unregister(S2C_0x11C_LockstyleError.PacketId);
        }

        #region Inbound Handlers

        private void HandleItemMax(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x01C_ItemMax(payload);
            if (!p.IsValid) return;

            for (int i = 0; i < S2C_0x01C_ItemMax.ContainerCount; i++)
            {
                var cid = (ContainerId)i;
                _inventoryState.SetContainerSizes(cid, p.GetMaxSize(cid), p.GetUsableSize(cid), p.IsLocked(cid));
            }
        }

        private void HandleItemSame(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x01D_ItemSame(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Inventory, $"Container update sync: State={p.State}, Flags=0x{p.Flags:X8}");
        }

        private void HandleItemNum(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x01E_ItemNum(payload);
            if (!p.IsValid) return;

            _inventoryState.UpdateItemCount(p.Container, p.Slot, p.Count, p.LockFlag);
        }

        private void HandleItemList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x01F_ItemList(payload);
            if (!p.IsValid) return;

            _inventoryState.SetItem(p.Container, p.Slot, p.ItemId, p.Count, p.LockFlag);
        }

        private void HandleItemAttr(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x020_ItemAttr(payload);
            if (!p.IsValid) return;

            _inventoryState.SetItemAttributes(p.Container, p.Slot, p.ItemId, p.Count, p.Price, p.LockFlag, p.ExtData);
        }

        private void HandleItemTradeReq(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x021_ItemTradeReq(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Trade, $"Trade request received from Entity ServerId={p.UniqueNo}, ActIndex={p.ActIndex}");
            _inventoryState.ReceiveTradeRequest(p.UniqueNo, p.ActIndex);
        }

        private void HandleItemTradeRes(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x022_ItemTradeRes(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Trade, $"Trade status result: Kind={p.Kind}");
            _inventoryState.SetTradeStatus(p.Kind, p.UniqueNo, p.ActIndex);
        }

        private void HandleItemTradeList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x023_ItemTradeList(payload);
            if (!p.IsValid) return;

            _inventoryState.SetPartnerTradeItem(p.TradeIndex, p.ItemId, p.Count, p.ExtData, p.TradeCounter);
        }

        private void HandleItemTradeMyList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x025_ItemTradeMyList(payload);
            if (!p.IsValid) return;

            _inventoryState.SetMyTradeItem(p.TradeIndex, p.ItemId, p.Count, p.Slot);
        }

        private void HandleItemSubcontainer(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x026_ItemSubcontainer(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Inventory, $"Subcontainer item in {p.Container} slot {p.Slot}: Head={p.ModelIdHead}, Body={p.ModelIdBody}");
            _inventoryState.SetMannequinLook(p.Container, p.Slot, new MannequinLook(p.ModelIdHead, p.ModelIdBody, p.ModelIdHands, p.ModelIdLegs, p.ModelIdFeet,
                p.ModelIdMain, p.ModelIdSub, p.ModelIdRange, p.Race, p.Pose));
        }

        private void HandleShopList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x03C_ShopList(payload);
            if (!p.IsValid) return;

            var items = new ShopItemEntry[p.ItemCount];
            for (int i = 0; i < p.ItemCount; i++)
            {
                var item = p.GetItem(i);
                items[i] = new ShopItemEntry(item.Price, item.ItemId, item.ShopIndex, item.Skill, item.GuildInfo);
            }
            _inventoryState.AddShopItems(items);
        }

        private void HandleShopSell(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x03D_ShopSell(payload);
            if (!p.IsValid) return;

            _inventoryState.SetAppraisal(p.Slot, p.Price);
        }

        private void HandleShopOpen(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x03E_ShopOpen(payload);
            if (!p.IsValid) return;

            _inventoryState.OpenShop(p.ShopListNum);
        }

        private void HandleShopBuy(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x03F_ShopBuy(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Shop, $"Purchased shop item {p.ShopItemIndex} x{p.Count}, Result={p.BuyState}");
            _inventoryState.NotifyPurchase(p.ShopItemIndex, p.Count);
        }

        private void HandleAuc(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x04C_Auc(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Auction, $"Auction response: Command={p.Command}, Result={p.Result} ({p.ResultCode}), Status={p.Status}, Slot={p.AucWorkIndex}, Item={p.ItemId}, Price={p.Price}, Count={p.Count}, ParamPrice={p.ParamPrice}, ParamStacks={p.ParamStacks}, Parcel={p.Stat}, Seller='{p.SellerName}'");
            _inventoryState.SetAuctionResponse(new AuctionResponse(p.Command, p.AucWorkIndex, p.Result, p.ResultStatus,
                p.ParcelStat, p.ParcelItemIndex, p.ItemId, p.Count, p.Price, p.SellerName,
                p.ParcelCategory, p.ParcelMarketNo, p.ParcelLotNo, p.ParcelTimeStamp, p.ParamStacks, p.ParamWorkIndex));
        }

        private void HandleEquipClear(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            // The 0x050s that follow re-equip what is still worn.
            _inventoryState.ClearEquipment();
        }

        private void HandleEquipList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x050_EquipList(payload);
            if (!p.IsValid) return;

            _inventoryState.SetEquip(p.EquipSlot, p.Container, p.Slot);
        }

        private void HandleGuildBuy(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x082_GuildBuy(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Guild, $"Guild buy confirmation: Item={p.ItemId}, Count={p.Count}");
            _inventoryState.SetGuildTransaction(new GuildTransaction(true, p.ItemId, p.Count, p.Trade));
        }

        private void HandleGuildBuyList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x083_GuildBuyList(payload);
            if (!p.IsValid) return;

            var items = new ShopItemEntry[p.Count];
            for (int i = 0; i < p.Count; i++)
            {
                var item = p.GetItem(i);
                items[i] = new ShopItemEntry((uint)Math.Max(0, item.Price), item.ItemId, (byte)i, 0, 0);
            }
            _inventoryState.AddShopItems(items);

            // The guild's own list, with stock and maximum, for the guild shop log and window (Stat as in S2C 0x085).
            int count = Math.Min((int)p.Count, 30);
            var guildItems = new GuildItemEntry[count];
            for (int i = 0; i < count; i++)
            {
                var item = p.GetItem(i);
                guildItems[i] = new GuildItemEntry(item.ItemId, item.Stock, item.Max, item.Price);
            }
            _inventoryState.AddGuildBuyItems(p.Stat & 0x3F, guildItems);
            if (IsLastGuildPacket(p.Stat)) _inventoryState.CompleteGuildList(sells: true);
        }

        /// <summary>
        /// Whether a guild list packet ends its list: Stat's 0x80 bit marks the last of several, and a list that fits in one
        /// packet carries neither 0x40 (first of several) nor 0x80.
        /// </summary>
        private static bool IsLastGuildPacket(byte stat) => (stat & 0x80) != 0 || (stat & 0x40) == 0;

        private void HandleGuildSell(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x084_GuildSell(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Guild, $"Guild sell confirmation: Item={p.ItemId}, Count={p.Count}");
            _inventoryState.SetGuildTransaction(new GuildTransaction(false, p.ItemId, p.Count, p.Trade));
        }

        private void HandleGuildSellList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x085_GuildSellList(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Guild, $"Guild accepted sales list populated with {p.Count} entries.");
            int count = Math.Min((int)p.Count, 30);
            var items = new GuildItemEntry[count];
            for (int i = 0; i < count; i++)
            {
                var item = p.GetItem(i);
                items[i] = new GuildItemEntry(item.ItemId, item.Stock, item.Max, item.Price);
            }
            // Stat: the packet's place in the list in the low six bits (0x40 marks the first of several, 0x80 the last).
            _inventoryState.AddGuildSellItems(p.Stat & 0x3F, items);
            if (IsLastGuildPacket(p.Stat)) _inventoryState.CompleteGuildList(sells: false);
        }

        private void HandleGuildOpen(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x086_GuildOpen(payload);
            if (!p.IsValid) return;

            var hours = new GuildHoursInfo(p.OpenHour, p.CloseHour, p.HolidayDay);
            _inventoryState.SetGuildOpenStatus(p.Status, hours);
            _inventoryState.NotifyGuildStatus(p.Status, p.Status == ShopOpenStatus.Open ? null : hours);
        }

        private void HandleBazaarList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x105_BazaarList(payload);
            if (!p.IsValid) return;

            _inventoryState.AddBazaarItem(new BazaarItemEntry(
                p.Price,
                p.Count,
                p.TaxRate,
                p.ItemId,
                p.ItemIndex,
                p.ExtData.ToArray()
            ));
        }

        private void HandleBazaarBuy(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x106_BazaarBuy(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Bazaar, $"Bazaar purchase: State={p.State}, Seller={p.TargetName}");
            _inventoryState.SetBazaarPurchaseResult(new BazaarPurchaseResult(p.State, p.TargetName));
        }

        private void HandleBazaarClose(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x107_BazaarClose(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Bazaar, $"Bazaar closed by seller {p.SellerName}");
            _inventoryState.StopViewingBazaar();
        }

        private void HandleBazaarShopping(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x108_BazaarShopping(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Bazaar, $"Visitor {p.BuyerName} {p.State} local bazaar.");
            _inventoryState.SetBazaarVisitor(new BazaarVisitor(p.UniqueNo, p.ActIndex, p.BuyerName), p.State == BazaarShoppingState.Enter);
        }

        private void HandleBazaarSell(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x109_BazaarSell(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Bazaar, $"{p.BuyerName} bought item in slot {p.Slot} x{p.Count} from personal bazaar.");
            _inventoryState.RecordBazaarSlotSold(new BazaarSlotSold(p.UniqueNo, p.ActIndex, p.BuyerName, p.Slot, p.Count));
        }

        private void HandleBazaarSale(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x10A_BazaarSale(payload);
            if (!p.IsValid) return;

            GordianLog.Info(LogCategories.Bazaar, $"Sold Item {p.ItemId} x{p.Count} to {p.BuyerName}.");
            _inventoryState.RecordBazaarSale(new BazaarSale(p.ItemId, p.Count, p.BuyerName));
        }

        private void HandleCurrencies1(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x113_Currencies1(payload);
            if (!p.IsValid) return;

            _inventoryState.UpdateCurrencies1(in p);
        }

        private void HandleEquipsetValid(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x116_EquipsetValid(payload);
            if (!p.IsValid) return;

            Span<EquipsetSlotEntry> entries = stackalloc EquipsetSlotEntry[17];
            for (int i = 0; i < entries.Length; i++)
            {
                var item = p.GetItem(i);
                entries[i] = new EquipsetSlotEntry(item.HasItem, item.RemoveItem, item.Container, item.ItemIndex, item.ItemId);
            }

            GordianLog.Info(LogCategories.Equipset, $"Equipset validation: changed piece item {entries[0].ItemId}.");
            _inventoryState.SetEquipsetValidation(entries);
        }

        private void HandleEquipsetRes(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x117_EquipsetRes(payload);
            if (!p.IsValid) return;

            int changedCount = Math.Min((int)p.Count, S2C_0x117_EquipsetRes.SlotCount);
            var changed = new EquipsetItemEntry[changedCount];
            for (int i = 0; i < changedCount; i++)
            {
                var item = p.GetItemChanged(i);
                changed[i] = new EquipsetItemEntry(item.ItemIndex, item.EquipSlot, item.Container);
            }

            var equipped = new EquipsetItemEntry[S2C_0x117_EquipsetRes.SlotCount];
            for (int i = 0; i < equipped.Length; i++)
            {
                var item = p.GetItemEquipped(i);
                equipped[i] = new EquipsetItemEntry(item.ItemIndex, item.EquipSlot, item.Container);
            }

            var result = new EquipsetResult(changed, equipped);
            GordianLog.Info(LogCategories.Equipset, $"Equipset applied with {p.Count} items, {result.FailedItems.Count()} failed.");
            _inventoryState.SetEquipsetResult(result);
        }

        private void HandleLockstyleError(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x11C_LockstyleError(payload);
            if (!p.IsValid) return;

            var items = new ushort[p.ItemCount];
            for (int i = 0; i < items.Length; i++) items[i] = p.GetItemId(i);
            GordianLog.Info(LogCategories.Lockstyle, $"Style lock could not use {items.Length} item(s): {string.Join(", ", items)}.");
            LockstyleFailed?.Invoke(items);
        }

        private void HandleCurrencies2(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var p = new S2C_0x118_Currencies2(payload);
            if (!p.IsValid) return;

            _inventoryState.UpdateCurrencies2(in p);
        }

        #endregion

        #region Outbound Action Methods

        public async Task DropItemAsync(ContainerId container, byte slot, uint count)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildItemDump(buf, ++_sequenceNumber, count, container, slot);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x028, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task MoveItemAsync(ContainerId srcCont, byte srcSlot, ContainerId dstCont, byte dstSlot, uint count)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildItemMove(buf, ++_sequenceNumber, count, srcCont, srcSlot, dstCont, dstSlot);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x029, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task EquipItemAsync(byte slot, EquipSlotId equipSlot, ContainerId container)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(8);
            try
            {
                int len = InventoryPacketBuilders.BuildEquipSet(buf, ++_sequenceNumber, slot, equipSlot, container);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x050, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task EquipSetAsync(params (byte Slot, EquipSlotId EquipSlot, ContainerId Container)[] items)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(72);
            try
            {
                int len = InventoryPacketBuilders.BuildEquipsetSet(buf, ++_sequenceNumber, items);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x051, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        /// <summary>
        /// Sends C2S 0x03B: equips an item onto a mannequin slot, or unequips one slot or the whole mannequin.
        /// The equip container and slot are only read for <see cref="SubcontainerKind.Equip"/>.
        /// </summary>
        public async Task UseSubcontainerAsync(
            SubcontainerKind kind,
            ContainerId mannequinContainer,
            byte mannequinSlot,
            SubcontainerSlotIndex slotIndex,
            ContainerId equipContainer = ContainerId.Inventory,
            byte equipSlot = 0)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(32);
            try
            {
                int len = InventoryPacketBuilders.BuildSubcontainer(buf, ++_sequenceNumber, kind, mannequinContainer, mannequinSlot, slotIndex, equipContainer, equipSlot);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x03B, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        /// <summary>
        /// Sends C2S 0x04E command Bid: buys an item from the Auction House at <paramref name="price"/> gil,
        /// as a single or a full stack. The server answers with S2C 0x04C. <paramref name="aucWorkIndex"/> is the next free
        /// sale slot (XiPackets; LandSandBoat takes 0-6 and does not use it).
        /// </summary>
        public Task BidAuctionAsync(ushort itemId, uint price, bool stack, sbyte aucWorkIndex = 0)
            => SendAuctionAsync(AuctionCommand.Bid, aucWorkIndex, itemId, price, StacksFlag(stack));

        /// <summary>
        /// Sends C2S 0x04E WorkCheck (work index -1), what the client sends when the Auction House window opens. LandSandBoat
        /// answers with a sale-slot reply (command 0x0C) for each item it has listed for the character since the last Sales Status.
        /// </summary>
        public Task OpenAuctionAsync() => SendAuctionAsync(AuctionCommand.WorkCheck, -1);

        /// <summary>
        /// Sends C2S 0x04E Info, what the client sends when the Sales Status window opens. The server answers with an Info reply
        /// (result 1; 0xF6 "Please try again in a little while." within 5 s of the last one on LandSandBoat), then a sale-slot
        /// reply for each listing.
        /// </summary>
        public Task RequestAuctionSalesAsync() => SendAuctionAsync(AuctionCommand.Info, 0);

        /// <summary>Sends C2S 0x04E LotCheck: asks for the status of sale slot <paramref name="aucWorkIndex"/> (0-6).</summary>
        public Task CheckAuctionSaleAsync(sbyte aucWorkIndex) => SendAuctionAsync(AuctionCommand.LotCheck, aucWorkIndex);

        /// <summary>Sends C2S 0x04E LotCancel: takes the item in sale slot <paramref name="aucWorkIndex"/> (0-6) off the auction.</summary>
        public Task CancelAuctionSaleAsync(sbyte aucWorkIndex) => SendAuctionAsync(AuctionCommand.LotCancel, aucWorkIndex);

        /// <summary>
        /// Sends C2S 0x04E AskCommit: asks the listing fee of selling the item in inventory slot <paramref name="inventorySlot"/>
        /// at <paramref name="price"/> gil, as a single or its full stack. The server answers with an AskCommit reply carrying
        /// the fee (result 1), before anything is listed.
        /// </summary>
        public Task AskAuctionCommitAsync(byte inventorySlot, ushort itemId, uint price, bool stack)
            => SendAuctionAsync(AuctionCommand.AskCommit, 0, itemId, price, StacksFlag(stack), inventorySlot);

        /// <summary>
        /// Sends C2S 0x04E LotIn: lists the item in inventory slot <paramref name="inventorySlot"/> at <paramref name="price"/>
        /// gil in sale slot <paramref name="aucWorkIndex"/> (the next free one), paying the fee AskCommit quoted. The server
        /// answers with a LotIn reply (1 placed, else failed) and a sale-slot reply for the new listing.
        /// </summary>
        public Task ListAuctionItemAsync(sbyte aucWorkIndex, byte inventorySlot, uint price, bool stack)
            => SendAuctionAsync(AuctionCommand.LotIn, aucWorkIndex, 0, price, StacksFlag(stack), inventorySlot);

        /// <summary>The <c>ItemStacks</c> value of C2S 0x04E: 0 for a stack, 1 for a single item (XiPackets world/client/0x004E).</summary>
        public static uint StacksFlag(bool stack) => stack ? 0u : 1u;

        private async Task SendAuctionAsync(AuctionCommand command, sbyte aucWorkIndex, ushort itemId = 0, uint price = 0, uint stacks = 0,
            ushort itemWorkIndex = 0)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(60);
            try
            {
                int len = InventoryPacketBuilders.BuildAuctionRequest(buf, ++_sequenceNumber, command, aucWorkIndex, itemId, price, stacks, itemWorkIndex);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x04E, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        /// <summary>
        /// Sends C2S 0x052: asks the server to validate an item placed in an equipment set slot.
        /// The server answers with S2C 0x116.
        /// </summary>
        public Task CheckEquipsetAsync(EquipSlotId equipSlot, byte slot, ContainerId container, ushort itemId)
            => CheckEquipsetAsync(equipSlot, new EquipsetRequestItem(true, false, container, slot, itemId), null);

        /// <summary>
        /// Sends C2S 0x052 with the changed slot (<paramref name="change"/>, which can be a "Remove piece" entry)
        /// and the rest of the set in <paramref name="equipment"/>, indexed by equipment slot.
        /// </summary>
        public async Task CheckEquipsetAsync(EquipSlotId equipSlot, EquipsetRequestItem change, EquipsetRequestItem[]? equipment)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(76);
            try
            {
                int len = InventoryPacketBuilders.BuildEquipsetCheck(buf, ++_sequenceNumber, equipSlot, change, equipment);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x052, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        /// <summary>
        /// Sends C2S 0x053: queries, enables or disables the style lock, or sets it to <paramref name="items"/>
        /// (<see cref="LockstyleMode.Set"/>, what <c>/lockstyleset #</c> sends).
        /// </summary>
        public Task SetLockstyleAsync(LockstyleMode mode, params (byte Slot, EquipSlotId EquipSlot, ContainerId Container, ushort ItemId)[] items)
            => SetLockstyleAsync(mode, echo: false, items);

        /// <summary>
        /// Sends C2S 0x053 like the overload above; <paramref name="echo"/> sets the <c>/lockstyleset</c> echo flag.
        /// </summary>
        public async Task SetLockstyleAsync(LockstyleMode mode, bool echo, (byte Slot, EquipSlotId EquipSlot, ContainerId Container, ushort ItemId)[] items)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(136);
            try
            {
                int len = InventoryPacketBuilders.BuildLockstyle(buf, ++_sequenceNumber, mode, items, echo);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x053, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task SortContainerAsync(ContainerId container)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(8);
            try
            {
                int len = InventoryPacketBuilders.BuildItemStack(buf, ++_sequenceNumber, container);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x03A, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task UseItemAsync(uint targetServerId, ushort targetIndex, uint count, byte slot, ContainerId container)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(20);
            try
            {
                int len = InventoryPacketBuilders.BuildItemUse(buf, ++_sequenceNumber, targetServerId, targetIndex, count, slot, container);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x037, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task RequestTradeAsync(uint targetServerId, ushort targetIndex)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildTradeReq(buf, ++_sequenceNumber, targetServerId, targetIndex);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x032, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task RespondTradeAsync(TradeClientKind kind, ushort tradeCounter)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildTradeRes(buf, ++_sequenceNumber, kind, tradeCounter);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x033, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task SetTradeItemAsync(uint count, ushort itemId, byte slot, byte tradeIndex)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildTradeList(buf, ++_sequenceNumber, count, itemId, slot, tradeIndex);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x034, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task TransferNpcTradeAsync(uint targetServerId, ushort targetIndex, params (byte Slot, uint Count)[] items)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(64);
            try
            {
                int len = InventoryPacketBuilders.BuildItemTransfer(buf, ++_sequenceNumber, targetServerId, targetIndex, items);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x036, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task BuyShopItemAsync(uint count, ushort shopNo, ushort shopItemIndex, byte propertyItemIndex)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(16);
            try
            {
                int len = InventoryPacketBuilders.BuildShopBuy(buf, ++_sequenceNumber, count, shopNo, shopItemIndex, propertyItemIndex);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x083, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task AppraiseShopItemAsync(uint count, ushort itemId, byte slot)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildShopSellReq(buf, ++_sequenceNumber, count, itemId, slot);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x084, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task ConfirmShopSaleAsync(ushort sellFlag = 1)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(8);
            try
            {
                int len = InventoryPacketBuilders.BuildShopSellSet(buf, ++_sequenceNumber, sellFlag);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x085, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        private async Task SendGuildAsync(ushort packetId, int capacity, Func<byte[], ushort, int> build)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(capacity);
            try
            {
                int len = build(buf, ++_sequenceNumber);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, packetId, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        /// <summary>Sends C2S 0x0AA: buys <paramref name="count"/> of <paramref name="itemId"/> from the open guild shop. The answer is S2C 0x082.</summary>
        public Task BuyGuildItemAsync(ushort itemId, byte count) =>
            SendGuildAsync(0x0AA, 8, (b, seq) => GuildShopPacketBuilders.BuildGuildBuy(b, seq, itemId, count));

        /// <summary>Sends C2S 0x0AB: asks for the guild shop's stock (the Buy window). The answer is S2C 0x083.</summary>
        public Task RequestGuildBuyListAsync() =>
            SendGuildAsync(0x0AB, 4, (b, seq) => GuildShopPacketBuilders.BuildGuildBuyList(b, seq));

        /// <summary>Sends C2S 0x0AC: sells <paramref name="count"/> of the item in inventory slot <paramref name="slot"/> to the guild shop. The answer is S2C 0x084.</summary>
        public Task SellGuildItemAsync(ushort itemId, byte slot, byte count) =>
            SendGuildAsync(0x0AC, 8, (b, seq) => GuildShopPacketBuilders.BuildGuildSell(b, seq, itemId, slot, count));

        /// <summary>Sends C2S 0x0AD: asks for the items the guild shop accepts (the Sell window). The answer is S2C 0x085.</summary>
        public Task RequestGuildSellListAsync() =>
            SendGuildAsync(0x0AD, 4, (b, seq) => GuildShopPacketBuilders.BuildGuildSellList(b, seq));

        public async Task BrowseBazaarAsync(uint targetServerId, ushort targetIndex)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildBazaarList(buf, ++_sequenceNumber, targetServerId, targetIndex);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x105, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task BuyBazaarItemAsync(byte bazaarItemIndex, uint count)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildBazaarBuy(buf, ++_sequenceNumber, bazaarItemIndex, count);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x106, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task OpenBazaarAsync()
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(4);
            try
            {
                int len = InventoryPacketBuilders.BuildBazaarOpen(buf, ++_sequenceNumber);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x109, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task SetBazaarItemPriceAsync(byte slot, uint price)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(12);
            try
            {
                int len = InventoryPacketBuilders.BuildBazaarItemSet(buf, ++_sequenceNumber, slot, price);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x10A, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task CloseBazaarAsync(uint allListClearFlag = 0)
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(8);
            try
            {
                int len = InventoryPacketBuilders.BuildBazaarClose(buf, ++_sequenceNumber, allListClearFlag);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x10B, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task ExitBazaarAsync()
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(4);
            try
            {
                int len = InventoryPacketBuilders.BuildBazaarExit(buf, ++_sequenceNumber);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x104, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task RequestCurrencies1Async()
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(4);
            try
            {
                int len = InventoryPacketBuilders.BuildCurrencies1Request(buf, ++_sequenceNumber);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x10F, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        public async Task RequestCurrencies2Async()
        {
            byte[] buf = ArrayPool<byte>.Shared.Rent(4);
            try
            {
                int len = InventoryPacketBuilders.BuildCurrencies2Request(buf, ++_sequenceNumber);
                if (LogOutboundOnRoute) _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x115, _sequenceNumber, buf.AsSpan(0, len));
                await _sendChunkCallback(buf.AsMemory(0, len), false).ConfigureAwait(false);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        #endregion
    }
}

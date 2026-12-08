// src/Gordian.Engine/Sessions/CharacterSession.Trade.cs
using System;
using System.Threading.Tasks;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;

namespace Gordian.Engine.Sessions
{
    public sealed partial class CharacterSession
    {
        /// <summary>The Trade cursor's bits: players wherever they are, and NPCs (#756); its filter leaves out the pets and trusts these also take.</summary>
        private const ActionTargetFlags TradeTargets = ActionTargetFlags.Party | ActionTargetFlags.Alliance | ActionTargetFlags.Outsider | ActionTargetFlags.Npc;

        /// <summary>
        /// The trade windows (#486): the main menu's and command menu's Trade resolve the target through the world, a player
        /// trade goes out as C2S 0x032 / 0x033 / 0x034 and an NPC hand-over as C2S 0x036 through the inventory module; the
        /// server's S2C 0x021 / 0x022 / 0x023 / 0x025, decoded into <see cref="InventoryState"/>, drive the windows; a zone
        /// change closes them.
        /// </summary>
        private void AttachTrade()
        {
            var menus = ActionService.Menus;
            menus.TradeTargetOf = serverId =>
            {
                WorldEntity? entity = null;
                if (serverId is { } id) World.TryGetByServerId(id, out entity);
                else entity = ActionService.CurrentTarget;
                if (entity == null) return serverId is { } unknown ? new StockUiTradeTarget(unknown, 0, string.Empty, StockUiTradeTargetKind.Player) : null;
                var kind = entity.Type switch
                {
                    EntityType.Player => entity.ServerId == LocalPlayer.ServerId ? StockUiTradeTargetKind.Self : StockUiTradeTargetKind.Player,
                    EntityType.Npc => StockUiTradeTargetKind.Npc,
                    _ => StockUiTradeTargetKind.Other,
                };
                return new StockUiTradeTarget(entity.ServerId, entity.TargetIndex, entity.Name, kind);
            };
            // Trade with yourself or nothing targeted picks whom to trade with on screen (#756): players and NPCs, the menus
            // set aside and back after; the cursor starts on yourself when you are the target, as retail's does.
            // The flags also take pets, trusts and doors, which cannot trade: the filter keeps the cursor to players and NPCs.
            menus.TradeSubTarget = (startServerId, help, onConfirm) =>
            {
                WorldEntity? start = startServerId != 0 && World.TryGetByServerId(startServerId, out var entity) ? entity : null;
                var result = ActionService.BeginSubTarget(StockUiTrade.Title, TradeTargets, picked =>
                {
                    onConfirm(picked.ServerId);
                    return Task.FromResult(PlayerActionResult.Ok(string.Empty));
                }, start, SubTargetMenus.StepAside, startOnPreferred: start != null, help: help,
                    filter: candidate => candidate.Type is EntityType.Player or EntityType.Npc);
                return result.Success;
            };
            menus.TradeOwnName = () => CharacterName;
            menus.TradeRequest = (serverId, index) => InventoryModule.RequestTradeAsync(serverId, index);
            menus.TradeRespond = (kind, counter) => InventoryModule.RespondTradeAsync(kind, counter);
            menus.TradeOffer = (count, itemId, slot, tradeIndex) => InventoryModule.SetTradeItemAsync(count, itemId, slot, tradeIndex);
            menus.NpcTrade = (serverId, index, items) => InventoryModule.TransferNpcTradeAsync(serverId, index, items);
            menus.SystemMessageText = (id, name) =>
            {
                var lines = Messages.FormatTableMessage(id, Array.Empty<int>(), new[] { name });
                return lines == null ? null : string.Join(" ", lines).Trim();
            };
            Inventory.TradeRequested += menus.OnTradeRequested;
            Inventory.TradeResultReceived += menus.OnTradeResult;
            Inventory.TradeChanged += menus.OnTradeChanged;
            World.ZoneChanged += _ => menus.CloseTrade();
            // Either side walking past StockUiTrade.Range cancels the trade (the client's check, round 3): our walking
            // reports through the locomotion controller, /moveto through LocalPlayerMoved, the partner through the world.
            menus.TradeEntityPresent = serverId => World.TryGetByServerId(serverId, out var entity) && entity is { IsSpawned: true };
            menus.TradeDistanceTo = serverId =>
                World.TryGetByServerId(serverId, out var other) && World.TryGetByServerId(LocalPlayer.ServerId, out var self)
                    ? System.Numerics.Vector3.Distance(self.Position, other.Position) : null;
            Locomotion.LocomotionUpdated += (_, _, _) => menus.CheckTradeRange();
            ActionService.LocalPlayerMoved += (_, _) => menus.CheckTradeRange();
            World.EntityUpdated += entity =>
            {
                if (menus.TradeWindow is { IsNpcTrade: false } window && entity.ServerId == window.TradePartner.ServerId) menus.CheckTradeRange();
            };
        }
    }
}

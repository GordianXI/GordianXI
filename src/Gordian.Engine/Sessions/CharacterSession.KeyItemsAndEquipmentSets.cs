// src/Gordian.Engine/Sessions/CharacterSession.KeyItemsAndEquipmentSets.cs
using System;
using Gordian.Core.World;

namespace Gordian.Engine.Sessions
{
    public sealed partial class CharacterSession
    {
        /// <summary>
        /// The Key Items window (#91) and the equipment sets with the style lock (#92): the key item tables (S2C 0x055)
        /// feed the window, a new key item viewed there is marked read (C2S 0x064); the character's sets are loaded, the
        /// Equipment Sets windows equip (0x051), lock (0x053 Set) and check (0x052 / S2C 0x116) them; the style lock's state
        /// follows the server's messages and goes out again on zone-in (0x053 Continue / Disable) and job change (Disable).
        /// </summary>
        private void AttachKeyItemsAndEquipmentSets()
        {
            var menus = ActionService.Menus;

            // Key items.
            menus.KeyItemHeld = id => Progression.HasKeyItem(id);
            menus.KeyItemSeen = id => Progression.IsKeyItemSeen(id);
            menus.KeyItemViewed = id => _ = ActionService.MarkKeyItemSeenAsync(id);
            Progression.KeyItemsUpdated += menus.RefreshKeyItems;

            // Equipment sets.
            var book = EquipmentSetStore.GetForCharacter(Folder);
            ActionService.EquipmentSets = book;
            menus.EquipSets = () => ActionService.EquipmentSets;
            menus.EquipSetEquip = number => ActionService.EquipsetAsync(number);
            menus.EquipSetStyleLock = number => ActionService.LockstyleSetAsync(number);
            menus.EquipSetCheck = (slot, change, rest) => InventoryModule.CheckEquipsetAsync(slot, change, rest);
            menus.EquipSetValidation = Inventory.SnapshotEquipsetValidation;
            Inventory.EquipsetChanged += () => menus.OnEquipSetValidated(Inventory.SnapshotEquipsetValidation());
            Chat.ImportEquipmentSets = folder => Ui.RetailEquipSets.Import(folder, ActionService.EquipmentSets);
            // The spell order of a retail USER folder (mix.dat, #24).
            Chat.ImportSpellOrder = retail =>
            {
                if (ActionService.Catalog?.Tables.Spells is not { } spells) return 0;
                int count = menus.OrderOf(Ui.StockUiActionList.Spells)!.ImportRetail(retail,
                    id => id < spells.Count && spells[id] is { } spell ? (spell.Kind, spell.MenuIndex) : null);
                menus.RefreshActionLists();
                return count;
            };

            // S2C 0x009 messages print from the system message table (MsgStd ids) with their numbers and names, in the
            // colour the message's code gives: the style lock's "Style lock mode enabled." (round 1: "Msg#267"), "Bevel
            // examines you." (#1070), "Dice roll! Gauge rolls 347!" (#1065).
            Gordian.Engine.Ui.StandardMessages.Table = (id, parameters) => Messages.FormatSystemTableMessage(id, parameters);

            // The style lock: the server's on / off messages, zone-ins and job changes.
            ChatModule.SystemMessageReceived += message => ActionService.NoteSystemMessage(message.MessageId);
            NetworkManager.Parser.HandshakeCompleted += () => _ = ActionService.OnZoneInAsync();
            LocalPlayer.StatsUpdated += () => _ = ActionService.OnJobsReportedAsync(LocalPlayer.MainJob, LocalPlayer.SubJob);
        }
    }
}

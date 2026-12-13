// src/Gordian.Core/Resources/Models/ItemRecord.cs
using System;
using System.Collections.Generic;

namespace Gordian.Core.Resources.Models
{
    /// <summary>
    /// Strongly-typed FFXI item definition decoded from ROM item record DATs.
    /// Derived from community research in xi-model-viewer (https://github.com/vekien/xi-model-viewer)
    /// and LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    public sealed class ItemRecord
    {
        #region Common Item Fields
        public uint ItemId { get; set; }
        public uint Flags { get; set; }
        public ushort StackSize { get; set; } = 1;
        public ushort ItemType { get; set; }
        public ushort ResourceId { get; set; }
        public ushort ValidTargets { get; set; }
        #endregion

        #region Equipment Fields
        public ushort Level { get; set; }
        public ushort EquipSlotsMask { get; set; }
        public ushort RacesMask { get; set; }
        public uint JobsMask { get; set; }
        public byte SuperiorLevel { get; set; }
        public byte ItemLevel { get; set; }
        #endregion

        #region Armor & Usable Fields
        public byte ShieldSize { get; set; }
        /// <summary>An enchanted equipment piece's charges (0: no Use); see <c>ItemTableDecoder.ReadEquipmentUse</c>.</summary>
        public byte MaxCharges { get; set; }
        /// <summary>Equipment: the Use's activation time in quarter seconds.</summary>
        public ushort CastTime { get; set; }
        /// <summary>Equipment: the seconds after equipping before the Use is ready.</summary>
        public ushort UseDelay { get; set; }
        /// <summary>Equipment: the seconds after a Use before the next one.</summary>
        public uint ReuseDelay { get; set; }
        #endregion

        #region Weapon Fields
        public ushort Damage { get; set; }
        public short Delay { get; set; }
        public ushort Dps { get; set; }
        public byte Skill { get; set; }
        public byte JugSize { get; set; }
        #endregion

        #region Strings & Description
        public string Name { get; set; } = string.Empty;
        /// <summary>The English DAT's second string (between the name and the log name); kept as read, its meaning unconfirmed.</summary>
        public string Article { get; set; } = string.Empty;
        public string LogName { get; set; } = string.Empty;
        public string LogPlural { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public Dictionary<string, int> ExtractedStats { get; } = new(StringComparer.OrdinalIgnoreCase);
        #endregion

        #region Embedded 32x32 Icon
        /// <summary>
        /// Decoded 32x32 RGBA32 raw pixel data (4096 bytes) if available.
        /// </summary>
        public byte[]? IconRgbaPixels { get; set; }
        #endregion

        /// <summary>A furnishing's Storage slots while placed on the first floor: the field equipment uses for its slots (retail item DAT +0x12; Jeunoan Armoire 30, as LandSandBoat's table).</summary>
        public int FurnitureStorage => EquipSlotsMask;

        /// <summary>
        /// A furnishing's element (0 Fire ... 7 Dark, the order of <c>ElementGlyphs</c>): the field equipment uses for its level
        /// (retail item DAT +0x10; the Oak table 3, Earth, where LandSandBoat's <c>item_furnishing.element</c> is 4; #1150).
        /// </summary>
        public int FurnitureElement => Level;

        public bool CanEquipSlot(int slotIndex) => (EquipSlotsMask & (1 << slotIndex)) != 0;
        public bool CanEquipJob(int jobIndex) => (JobsMask & (1 << jobIndex)) != 0;
        public bool CanEquipRace(int raceIndex) => (RacesMask & (1 << raceIndex)) != 0;

        public override string ToString() => $"[Item {ItemId}] {Name} (Lv.{Level})";
    }
}

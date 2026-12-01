// src/Gordian.Engine/Events/EventAppearanceChange.cs
using System;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Engine.Events
{
    /// <summary>
    /// One look change of opcode 0xB6 on the event's own entity: its race, and retail's look fields from
    /// <see cref="FirstSlot"/> on, in retail's order (0 hair, 1 head, 2 body, 3 hands, 4 legs, 5 feet, 6 main, 7 sub,
    /// 8 ranged). Sub 0x0B gives the race and fields 0-7, subs 0x00 and 0x02-0x0A one field, sub 0x01 the race alone.
    /// Event VM opcode referenced from XiEvents (https://github.com/atom0s/XiEvents, OpCodes/0x00B6).
    /// </summary>
    /// <param name="Race">The race to give the entity, or null to keep its own.</param>
    /// <param name="FirstSlot">The look field the first of <paramref name="Values"/> goes to.</param>
    /// <param name="Values">The new values, one per field from <paramref name="FirstSlot"/> on: the face (or model id) and bare gear model ids.</param>
    public readonly record struct EventAppearanceChange(int? Race, int FirstSlot, int[] Values)
    {
        /// <summary>The look fields of retail's <c>Look</c> that 0xB6 writes: hair, then the eight gear slots.</summary>
        public const int SlotCount = 9;

        /// <summary>
        /// The look <paramref name="look"/> takes with this change, as a new appearance (the given one is left as it is).
        /// GordianXI's grap table holds the race and face in entry 0, <c>(race &lt;&lt; 8) | face</c>, and each gear slot
        /// with its slot number in the top nibble, as S2C 0x00D / 0x00E carry them; the script gives bare model ids (Rabao
        /// event 155 dresses Jourdenaux's stand-in in hands 8, feet 8 and ranged 14, LandSandBoat's 0x3008 / 0x5008 / 0x800E
        /// for Jourdenaux himself, #704). Retail's hair field is the model id of an entity drawn from a fixed model (the
        /// 0x00E look holds the model id where a race look holds face and race; Mine Shaft #2716 event 12 turns Ruby Quadav,
        /// LandSandBoat model 670, into 3655 with sub 0x00, and the retail client draws 3655), so on such an entity it sets
        /// <see cref="EntityAppearance.ModelId"/>, and on a race look the face. A change that gives a race (sub 0x01, 0x0B) makes the entity a race look, so a fixed model is
        /// dropped and the hair field is its face (*inference*: XiEvents shows retail writing the race and look fields and
        /// leaving the entity's type, and no retail capture shows a fixed-model entity given one). Race 0 is drawn as the
        /// Hume male, as a gear look with race 0 is (<see cref="S2C_0x00E_CharNpc.GearLookDefaultRace"/>, #426; inferred
        /// for 0xB6).
        /// </summary>
        public EntityAppearance ApplyTo(EntityAppearance look)
        {
            ArgumentNullException.ThrowIfNull(look);
            var next = look.Copy();
            var grap = next.GrapIdTable;
            if (Race is int race)
            {
                int drawn = race == 0 ? S2C_0x00E_CharNpc.GearLookDefaultRace : race & 0xFF;
                grap[0] = (ushort)((drawn << 8) | (grap[0] & 0xFF));
                next.ModelId = 0;
            }
            for (int i = 0; i < Values.Length; i++)
            {
                int slot = FirstSlot + i;
                int value = Values[i];
                if (slot == 0)
                {
                    if (next.ModelId != 0) next.ModelId = (uint)(value & 0xFFFF);
                    else grap[0] = (ushort)((grap[0] & 0xFF00) | (value & 0xFF));
                }
                else if (slot < SlotCount)
                {
                    grap[slot] = (ushort)((slot << 12) | (value & 0x0FFF));
                }
            }
            return next;
        }
    }
}

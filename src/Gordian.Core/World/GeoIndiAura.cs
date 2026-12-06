// src/Gordian.Core/World/GeoIndiAura.cs
namespace Gordian.Core.World
{
    /// <summary>
    /// A geomancer's Indi- spell aura on a player as the server reports it (#813): whether one is up, its element and its
    /// size. The same byte carries it in S2C 0x00D (<c>Flags5</c>, payload 0x3E, another player) and in S2C 0x037
    /// (<c>Flags4</c>, payload 0x54, the local player): bits 0-3 the element, bits 4-5 the size, bit 6 the aura is up (bit 7
    /// is 0x037's JobMasterFlag). LandSandBoat (<c>char_update.cpp</c>, <c>char_status.cpp</c>) sends the
    /// <c>COLURE_ACTIVE</c> effect's power as the element, size 1, or 2 under Widened Compass, and its
    /// <c>geomancer.lua</c> numbers the elements fire, ice, wind, earth, thunder, water, light, dark for the spells that
    /// help allies (0-7) and again for those that harm enemies (8-15).
    /// Layout referenced from XiPackets (https://github.com/atom0s/XiPackets) world/server/0x000D <c>flags5_t</c> and
    /// world/server/0x0037, and LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    /// <param name="IsUp">Whether an aura is up.</param>
    /// <param name="Element">The aura's element, 0-15 (see the type's remarks).</param>
    /// <param name="Size">The aura's size: 1 normally, 2 under Widened Compass on LandSandBoat.</param>
    public readonly record struct GeoIndiAura(bool IsUp, byte Element, byte Size)
    {
        /// <summary>No aura.</summary>
        public static readonly GeoIndiAura None = default;

        /// <summary>Decodes the aura from the wire byte (0x00D <c>Flags5</c>, 0x037 <c>Flags4</c>); <see cref="None"/> when bit 6 is clear.</summary>
        public static GeoIndiAura FromWire(byte flags) =>
            (flags & 0x40) == 0 ? None : new GeoIndiAura(true, (byte)(flags & 0x0F), (byte)((flags >> 4) & 0x03));
    }
}

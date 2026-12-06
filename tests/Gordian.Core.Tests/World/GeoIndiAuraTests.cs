// tests/Gordian.Core.Tests/World/GeoIndiAuraTests.cs
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.World
{
    /// <summary>
    /// A geomancer's Indi- aura as the server sends it, and the models that draw the bubbles (#813). Layout from XiPackets
    /// world/server/0x000D <c>flags5_t</c> and LandSandBoat <c>char_status.cpp</c> <c>flags4_t</c>; model ids from the
    /// retail DATs and LandSandBoat <c>geomancer.lua</c>.
    /// </summary>
    public class GeoIndiAuraTests
    {
        [Theory]
        [InlineData(0x56, 6, 1)]  // Indi-Regen: light, for allies, size 1
        [InlineData(0x6D, 13, 2)] // Indi-Poison under Widened Compass: water, for enemies, size 2
        [InlineData(0xC0, 0, 0)]  // fire, for allies; bit 7 (0x037's JobMasterFlag) is not the aura's
        [InlineData(0x7F, 15, 3)]
        public void FromWire_ReadsTheElementAndSize_WhenTheAuraIsUp(byte flags, byte element, byte size)
        {
            Assert.Equal(new GeoIndiAura(true, element, size), GeoIndiAura.FromWire(flags));
        }

        [Theory]
        [InlineData(0x00)]
        [InlineData(0x16)] // LandSandBoat's resting value: size 1, no aura
        [InlineData(0xBF)] // every bit but the aura's
        public void FromWire_WithoutBit6_IsNone(byte flags)
        {
            Assert.Equal(GeoIndiAura.None, GeoIndiAura.FromWire(flags));
            Assert.False(GeoIndiAura.FromWire(flags).IsUp);
        }

        [Theory]
        [InlineData(1915u, false)]
        [InlineData(1916u, true)]
        [InlineData(1931u, true)]
        [InlineData(1932u, false)]
        [InlineData(2849u, false)]
        [InlineData(2850u, true)]
        [InlineData(2856u, true)]  // LandSandBoat's Geo-Regen luopan
        [InlineData(2865u, true)]
        [InlineData(2866u, false)]
        [InlineData(0u, false)]
        public void IsBubbleModel_KnowsBothSetsOfSixteen(uint modelId, bool expected)
        {
            Assert.Equal(expected, GeomancyModels.IsBubbleModel(modelId));
        }

        [Theory]
        [InlineData(0, 1916u)]  // fire, for allies (file 52211, gfar)
        [InlineData(6, 1922u)]  // light, for allies (file 52217, glig): Indi-Regen
        [InlineData(13, 1929u)] // water, for enemies (file 52224, gjwa): Indi-Poison
        [InlineData(15, 1931u)]
        public void IndiAuraModelId_IsTheOlderSetsModelOfTheElement(byte element, uint expected)
        {
            Assert.Equal(expected, GeomancyModels.IndiAuraModelId(element));
            Assert.True(GeomancyModels.IsBubbleModel(GeomancyModels.IndiAuraModelId(element)));
        }
    }
}

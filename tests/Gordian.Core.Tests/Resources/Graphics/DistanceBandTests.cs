using System;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Xunit;

namespace Gordian.Core.Tests.Resources.Graphics
{
    public sealed class DistanceBandTests
    {
        [Fact]
        public void Weight_RisesHoldsAndFallsAcrossTheBand()
        {
            // Beadeaux's door glows (d_be/effe/door): drawn from 15 to 120 yalms, full from 20 to 110.
            var band = new DistanceBand(15, 20, 110, 120);
            Assert.Equal(0.0f, band.Weight(10));
            Assert.Equal(0.5f, band.Weight(17.5f), 3);
            Assert.Equal(1.0f, band.Weight(60));
            Assert.Equal(0.5f, band.Weight(115), 3);
            Assert.Equal(0.0f, band.Weight(130));
        }

        [Fact]
        public void Weight_AFarRangeBelowTheNearEnd_OnlyRises()
        {
            // #636: Bastok Mines' Auction House plane grid carries 20, 100, 50, 40. Nothing within 20 yalms (retail shows no
            // sheet across the arches up close), a rise to 100, then nothing.
            var grid = new DistanceBand(20, 100, 50, 40);
            Assert.Equal(0.0f, grid.Weight(5));
            Assert.Equal(0.375f, grid.Weight(50), 3);
            Assert.Equal(0.0f, grid.Weight(101));
        }

        [Fact]
        public void BastokMines_AuctionHousePlane_CarriesItsBand()
        {
            string gameDir = RetailData.SkipIfMissing();
            var rm = new ResourceManager(gameDir);
            rm.InitializeFileTable();
            Assert.True(rm.TryLoadZone(234, out var zone, out _));
            var grid = zone!.EffectLayers.Single(l => l.Name == "grid" && l.GeneratorPath == "t_ba/effe/ligh");
            Assert.Equal(new DistanceBand(20, 100, 50, 40), grid.DistanceBand);
            // Its siblings fade by 0x2E alone.
            Assert.Null(zone.EffectLayers.First(l => l.Name == "auc1").DistanceBand);
        }
    }
}

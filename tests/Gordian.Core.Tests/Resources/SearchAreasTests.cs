// tests/Gordian.Core.Tests/Resources/SearchAreasTests.cs
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>The Search &gt; Area list's regions and zones, as the retail client lists them (#1260).</summary>
    public class SearchAreasTests
    {
        [Fact]
        public void Regions_FollowTheCitiesWithAhtUrhganAndAdoulin()
        {
            Assert.Equal(new[] { 0, 1, 2, 3, 29, 50, 4, 5 }, SearchAreas.Regions.Take(8));
            Assert.Equal(new[] { 47, 48, 51, 52, 53, 54 }, SearchAreas.Regions.TakeLast(6));
            Assert.Equal(49, SearchAreas.Regions.Count);
            Assert.DoesNotContain(28, SearchAreas.Regions); // Empire of Aht Urhgan
            Assert.DoesNotContain(49, SearchAreas.Regions); // The Sacred City of Adoulin
        }

        [Fact]
        public void Zones_SitWhereRetailListsThem()
        {
            Assert.Equal(new[] { 256, 257, 258, 259, 280, 284, 283 }, SearchAreas.ZonesIn(50));
            Assert.Equal(50, SearchAreas.RegionOf(257)); // Eastern Adoulin
            Assert.Equal(29, SearchAreas.RegionOf(50)); // Aht Urhgan Whitegate
            Assert.Equal(new[] { 100, 101, 140, 141, 142, 190, 167 }, SearchAreas.ZonesIn(4)); // retail's order, not the ids'
            Assert.Equal(-1, SearchAreas.RegionOf(220)); // a ship
            Assert.Empty(SearchAreas.ZonesIn(49));
        }

        [Fact]
        public void Counts_MatchRetailsList()
        {
            // The counts retail shows with every zone visited (local LSB, 2026-12-14), region by region in the list's order.
            int[] counts = [4, 4, 5, 4, 4, 7, 7, 6, 7, 6, 5, 6, 7, 6, 4, 4, 5, 5, 4, 4, 4, 4, 3, 14, 2, 1, 6, 4, 3, 2, 3, 2, 4, 6,
                2, 5, 4, 5, 4, 4, 1, 3, 9, 3, 4, 15, 5, 2, 2];
            Assert.Equal(counts, SearchAreas.Regions.Select(r => SearchAreas.ZonesIn(r).Count));
            Assert.Equal(counts.Sum(), SearchAreas.Regions.SelectMany(SearchAreas.ZonesIn).Distinct().Count());
        }

        [Fact]
        public void RetailNames_MatchTheList()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory!);
            string Region(int id) => rm.TryGetString(DMsgCategory.RegionNames, id, out var name) ? name : "?";
            string Zone(int id) => rm.TryGetString(DMsgCategory.ZoneNames, id, out var name) ? name : "?";
            Assert.Equal(new[] { "San d'Oria", "Bastok", "Windurst", "Jeuno", "West Aht Urhgan", "The Adoulin Islands", "Ronfaure" },
                SearchAreas.Regions.Take(7).Select(Region));
            Assert.Equal("Far East", Region(SearchAreas.Regions[^1]));
            Assert.Equal(new[] { "Western Adoulin", "Eastern Adoulin", "Rala Waterways", "Rala Waterways [U]", "Mog Garden",
                "Celennia Memorial Library", "Silver Knife" }, SearchAreas.ZonesIn(50).Select(Zone));
            Assert.Equal(new[] { "Al Zahbi", "Aht Urhgan Whitegate", "Bhaflau Thickets", "The Colosseum" }, SearchAreas.ZonesIn(29).Select(Zone));
            Assert.Equal(new[] { "Reisenjima", "Reisenjima Henge" }, SearchAreas.ZonesIn(54).Select(Zone));
        }
    }
}

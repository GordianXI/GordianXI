// tests/Gordian.App.Tests/Graphics/FurnitureLightingTests.cs
using System;
using Gordian.App.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// #950: Mog House furniture is lit by the room's lamps, the point lights the room's own placements reference, where it
    /// was drawn with none and stood dark grey beside the lamp-lit walls.
    /// </summary>
    public class FurnitureLightingTests
    {
        [Fact]
        public void Furniture_TakesTheLightsTheRoomsPlacementsUse_MostUsedFirst_AtMostFour()
        {
            var room = new ZoneGeometry();
            foreach (int[] slots in new[] { new[] { 2 }, new[] { 2, 5 }, Array.Empty<int>(), new[] { 5, 1 }, new[] { 2, 7, 9, 3 } })
            {
                room.MeshGroups.Add(new MeshGroup { PointLightSlots = slots });
            }

            Assert.Equal(new[] { 2, 5, 1, 3 }, ZoneTerrainRenderer.FurnitureLightSlots(room));
            Assert.Empty(ZoneTerrainRenderer.FurnitureLightSlots(new ZoneGeometry()));
            Assert.Empty(ZoneTerrainRenderer.FurnitureLightSlots(null));
        }

        /// <summary>Every room that shows furniture has one lamp, <c>l_01</c> in slot 0, and the furniture takes it.</summary>
        [Theory]
        [InlineData(0x121)]
        [InlineData(0x122)]
        [InlineData(0x123)]
        [InlineData(0x267)]
        [InlineData(0x26A)]
        public void FurnitureRooms_LightTheirFurnitureWithTheRoomLamp(int number)
        {
            RetailData.SkipIfMissing();
            var resources = new ResourceManager(RetailData.GameDirectory!);
            resources.InitializeFileTable();
            Assert.True(resources.TryLoadZone(MogHouseRooms.ZoneKey(number), out var room, out _));

            Assert.Equal("l_01", room!.PointLightIds[0]);
            Assert.Equal(new[] { 0 }, ZoneTerrainRenderer.FurnitureLightSlots(room));
        }
    }
}

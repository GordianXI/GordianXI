// tests/Gordian.Core.Tests/Resources/EventAppearanceModelTests.cs
using System;
using System.IO;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    /// <summary>
    /// The model cache keys an entity's model on the look it is drawn with (<see cref="WorldEntity.DrawnAppearance"/>), so a
    /// running event's 0xB6 look asks for its own model and the server's comes back when the event ends (#704).
    /// </summary>
    public class EventAppearanceModelTests
    {
        [Fact]
        public void RequestEntityModel_FollowsTheEventLook_AndReturnsToTheServersModel()
        {
            using var rm = new ResourceManager(Path.Combine(Path.GetTempPath(), "gordian-no-game-" + Guid.NewGuid().ToString("N")));
            var npc = new WorldEntity(0x010F7060, 0x60, EntityType.Npc);
            npc.Appearance.CopyFrom(new ushort[] { 0x0100, 0x1000, 0x2000, 0x3000, 0x4000, 0x5000, 0x6000, 0x7000, 0x8000 });
            var serverModel = new EntityModel();
            npc.ModelBinding = new EntityModelBinding(rm, rm.CacheGeneration, 0, ResourceManager.CharacterLookKey.Of(npc.Appearance),
                new ResourceManager.CachedEntityModel(serverModel));

            Assert.Equal(EntityModelRequest.Ready, rm.RequestEntityModel(npc, out var drawn));
            Assert.Same(serverModel, drawn);

            var dressed = npc.Appearance.Copy();
            dressed.GrapIdTable[0] = 0x030F;
            npc.EventAppearance = dressed;
            Assert.NotEqual(EntityModelRequest.Ready, rm.RequestEntityModel(npc, out _));

            npc.EventAppearance = null;
            Assert.Equal(EntityModelRequest.Ready, rm.RequestEntityModel(npc, out drawn));
            Assert.Same(serverModel, drawn);
        }
    }
}

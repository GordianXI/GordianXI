// tests/Gordian.Engine.Tests/Network/ShownEntityListTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Xunit;

namespace Gordian.Engine.Tests.Network
{
    /// <summary>
    /// S2C 0x077 (#1287): the entities the server hides from everyone but shows to this player. The NPCs use the values of
    /// LandSandBoat's zone data (<c>data/zones/norg/npcs.yaml</c>): status normal with bit 7 of packet byte 0x27
    /// (AutoPartyFlag) set, so it is that flag, not HideFlag, which keeps them out of sight.
    /// </summary>
    public class ShownEntityListTests
    {
        private const uint Beam = 17809553;  // "blank", model 2478, entity_flags 2051 (TargetOff)
        private const uint Book = 17809554;  // Tales' Beginning, model 2433
        private const ushort BeamIndex = 0x111;
        private const ushort BookIndex = 0x112;
        private const byte Hidden = 2;       // LandSandBoat status Disappear: HideFlag

        private readonly WorldState _world = new() { CurrentZoneId = 252 };
        private readonly PacketDispatcher _dispatcher = new();
        private readonly List<WorldEntity> _updated = new();

        public ShownEntityListTests()
        {
            new EntityPacketModule(_world, new LocalPlayerState(), (_, _) => Task.CompletedTask).Register(_dispatcher);
            _world.EntityUpdated += _updated.Add;
        }

        private WorldEntity SendBook(byte status = 0) => SendNpc(Book, BookIndex, status, 0, 130);
        private WorldEntity SendBeam() => SendNpc(Beam, BeamIndex, 0, 2051, 130);

        private WorldEntity SendNpc(uint id, ushort index, byte status, uint entityFlags, byte namePrefix)
        {
            byte[] payload = new byte[0x48];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), index);
            payload[6] = (byte)(EntityUpdateFlags.Position | EntityUpdateFlags.General);
            payload[26] = 100;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(28, 4), (entityFlags << 8) | status);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(32, 4), (uint)namePrefix << 24);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36, 4), 112u << 24); // name_vis
            _dispatcher.Dispatch(new PacketHeader(S2C_0x00E_CharNpc.PacketId, (ushort)(payload.Length + 4), 1), payload);
            Assert.True(_world.TryGetByServerId(id, out var entity));
            return entity;
        }

        private void SendDespawn(uint id, ushort index)
        {
            byte[] payload = new byte[0x48];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), index);
            payload[6] = 0x30;
            _dispatcher.Dispatch(new PacketHeader(S2C_0x00E_CharNpc.PacketId, (ushort)(payload.Length + 4), 1), payload);
            Assert.False(_world.TryGetByServerId(id, out _));
        }

        private void SendList(params uint[] ids) => SendList(S2C_0x077_EntityVis.UniqueNoListFlag, ids);

        private void SendList(byte flags, uint[] ids)
        {
            byte[] payload = new byte[4 + 128];
            payload[0] = flags;
            for (int i = 0; i < ids.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4 + i * 4, 4), ids[i]);
            _dispatcher.Dispatch(new PacketHeader(S2C_0x077_EntityVis.PacketId, (ushort)(payload.Length + 4), 1), payload);
        }

        private static void AssertShown(WorldEntity entity)
        {
            Assert.True(entity.IsDrawn);
            Assert.True(entity.IsDrawnToOthers);
        }

        private static void AssertHidden(WorldEntity entity)
        {
            Assert.False(entity.IsDrawn);
            Assert.False(TargetCycling.IsTargetable(entity));
        }

        [Fact]
        public void WithoutAList_TheNpcsAreHidden_ByAutoPartyFlagNotHideFlag()
        {
            var book = SendBook();
            Assert.False(book.IsHidden);
            Assert.True(book.IsAutoTargetOnly);
            AssertHidden(book);
            AssertHidden(SendBeam());
        }

        [Fact]
        public void ListAfterTheEntities_ShowsThem_AndTheBookIsTargetable()
        {
            var book = SendBook();
            var beam = SendBeam();
            _updated.Clear();

            SendList(Book, Beam);

            AssertShown(book);
            AssertShown(beam);
            Assert.True(TargetCycling.IsTargetable(book));
            Assert.False(TargetCycling.IsTargetable(beam)); // TargetOff still applies
            Assert.Equal(2, _updated.Count);
        }

        [Fact]
        public void ListBeforeTheEntities_ShowsThemFromTheirSpawnEvent()
        {
            SendList(Book, Beam);
            bool? drawnAtSpawn = null;
            _world.EntitySpawned += e => drawnAtSpawn = e.IsDrawn;

            var book = SendBook();

            Assert.True(drawnAtSpawn);
            AssertShown(book);
            Assert.True(TargetCycling.IsTargetable(book));
            SendBook(); // a later update carries the flag again
            AssertShown(book);
        }

        [Fact]
        public void ReplacedList_HidesWhatItNoLongerNames_AndZerosAreBlankEntries()
        {
            var book = SendBook();
            var beam = SendBeam();
            SendList(Book, Beam);

            SendList(0, Beam);

            AssertHidden(book);
            AssertShown(beam);
        }

        [Fact]
        public void RepeatedList_RaisesNoUpdate()
        {
            SendBook();
            SendList(Book);
            _updated.Clear();
            SendList(Book);
            Assert.Empty(_updated);
        }

        /// <summary>The 0x077 log line is written only when this says the list changed, not for each 3-second repeat.</summary>
        [Fact]
        public void SetShownEntities_ReportsOnlyAChangedList()
        {
            Assert.False(_world.SetShownEntities([]));
            Assert.True(_world.SetShownEntities([Book, Beam]));
            Assert.False(_world.SetShownEntities([Beam, 0, Book]));
            Assert.True(_world.SetShownEntities([Book]));
            Assert.True(_world.SetShownEntities([]));
            Assert.False(_world.SetShownEntities([0]));
        }

        [Fact]
        public void EmptyList_HidesThemAll()
        {
            var book = SendBook();
            SendList(Book);
            SendList();
            AssertHidden(book);
        }

        [Fact]
        public void OtherFlagValue_LeavesTheListAsItWas()
        {
            var book = SendBook();
            SendList(Book);
            SendList(2, [Beam]);
            AssertShown(book);
        }

        /// <summary>XiPackets: listed entities may be seen "even if the entity is marked as hidden".</summary>
        [Fact]
        public void ListedEntityWithHideFlag_IsShown()
        {
            var book = SendBook(Hidden);
            Assert.True(book.IsHidden);
            AssertHidden(book);
            SendList(Book);
            AssertShown(book);
            Assert.True(TargetCycling.IsTargetable(book));
        }

        [Fact]
        public void EntityBackFromADespawn_FollowsTheListOfThatMoment()
        {
            SendBook();
            SendList(Book);
            SendDespawn(Book, BookIndex);
            AssertShown(SendBook());

            SendDespawn(Book, BookIndex);
            SendList();
            AssertHidden(SendBook());
        }

        /// <summary>Full Speed Ahead! zones from Batallia Downs to Batallia Downs: the zone id does not change, only the world is cleared.</summary>
        [Theory]
        [InlineData(252)]
        [InlineData(184)]
        public void ZoneChange_ForgetsTheList(ushort zoneId)
        {
            SendBook();
            SendList(Book);
            _world.Clear();
            _world.CurrentZoneId = zoneId;
            AssertHidden(SendBook());
        }
    }
}

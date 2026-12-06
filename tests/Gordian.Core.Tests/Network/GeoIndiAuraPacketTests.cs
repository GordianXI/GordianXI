// tests/Gordian.Core.Tests/Network/GeoIndiAuraPacketTests.cs
using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// The Indi- aura reaching the entity the renderer draws it on (#813): another player's from S2C 0x00D <c>Flags5</c>
    /// (payload 0x3E, General updates only), the local player's from S2C 0x037 <c>Flags4</c> (payload 0x54), since
    /// LandSandBoat sends no 0x00D of the player's own. Byte positions from LandSandBoat <c>char_update.cpp</c> and
    /// <c>char_status.cpp</c>.
    /// </summary>
    public class GeoIndiAuraPacketTests
    {
        private const uint Me = 0x00010001;
        private const uint Other = 0x00010002;
        private const EntityUpdateFlags PositionAndGeneral = EntityUpdateFlags.Position | EntityUpdateFlags.General;

        private readonly WorldState _world = new();
        private readonly LocalPlayerState _local = new() { ServerId = Me };
        private readonly PacketDispatcher _dispatcher = new();

        public GeoIndiAuraPacketTests() => new EntityPacketModule(_world, _local, (c, e) => Task.CompletedTask).Register(_dispatcher);

        private void SendPc(EntityUpdateFlags flags, byte flags5, int length = 0x70)
        {
            byte[] payload = new byte[length];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), Other);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 1025);
            payload[6] = (byte)flags;
            if (length > 0x3E) payload[0x3E] = flags5;
            _dispatcher.Dispatch(new PacketHeader(S2C_0x00D_CharPc.PacketId, (ushort)(payload.Length + 4), 1), payload);
        }

        private static byte[] StatusPayload(byte flags4)
        {
            byte[] payload = new byte[0x60];
            payload[38] = 100; // HP percent
            payload[0x54] = flags4;
            return payload;
        }

        [Fact]
        public void S2C_0x00D_DecodesTheAura_OnlyFromAPacketLongEnough()
        {
            byte[] payload = new byte[0x70];
            payload[0x3E] = 0x56;
            var pc = new S2C_0x00D_CharPc(payload);
            Assert.True(pc.HasFlags5);
            Assert.Equal(new GeoIndiAura(true, 6, 1), pc.GeoIndiAura);

            Assert.False(new S2C_0x00D_CharPc(new byte[0x3E]).HasFlags5);
        }

        [Fact]
        public void S2C_0x037_DecodesTheOwnAura_BesideTheJobMasterFlag()
        {
            var status = new S2C_0x037_CharStatus(StatusPayload(0x80 | 0x56));
            Assert.Equal(new GeoIndiAura(true, 6, 1), status.GeoIndiAura);
            Assert.Equal(GeoIndiAura.None, new S2C_0x037_CharStatus(StatusPayload(0x96)).GeoIndiAura);
        }

        private WorldEntity OtherWithRegen()
        {
            SendPc(PositionAndGeneral, 0x56);
            Assert.True(_world.TryGetByServerId(Other, out var other));
            return other!;
        }

        /// <summary>A General update sets another player's aura, changes it with another spell and clears it when it wears off.</summary>
        [Fact]
        public void CharPc_GeneralUpdates_SetChangeAndClearAnotherPlayersAura()
        {
            var other = OtherWithRegen();
            Assert.Equal(new GeoIndiAura(true, 6, 1), other.GeoIndiAura);

            SendPc(PositionAndGeneral, 0x6D); // another Indi- spell
            Assert.Equal(new GeoIndiAura(true, 13, 2), other.GeoIndiAura);
            SendPc(PositionAndGeneral, 0x16); // it wore off
            Assert.Equal(GeoIndiAura.None, other.GeoIndiAura);
        }

        /// <summary>A position-only update carries no Flags5, and leaves the aura as it was.</summary>
        [Fact]
        public void CharPc_PositionOnlyUpdate_KeepsTheAura()
        {
            var other = OtherWithRegen();
            SendPc(EntityUpdateFlags.Position, 0);
            Assert.True(other.GeoIndiAura.IsUp);
        }

        /// <summary>A General update too short to carry Flags5 (shorter than LandSandBoat sends) leaves the aura as it was.</summary>
        [Fact]
        public void CharPc_ShortGeneralUpdate_KeepsTheAura()
        {
            var other = OtherWithRegen();
            SendPc(PositionAndGeneral, 0, length: 0x3A);
            Assert.True(other.GeoIndiAura.IsUp);
        }

        [Fact]
        public void CharStatus_SetsAndClearsTheLocalPlayersAura()
        {
            var self = new PlayerEntity(Me, 1024) { IsSpawned = true };
            _world.UpsertEntity(self);

            _dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, 0x64, 1), StatusPayload(0x50));
            Assert.Equal(new GeoIndiAura(true, 0, 1), self.GeoIndiAura);

            _dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, 0x64, 1), StatusPayload(0x10));
            Assert.Equal(GeoIndiAura.None, self.GeoIndiAura);
        }
    }
}

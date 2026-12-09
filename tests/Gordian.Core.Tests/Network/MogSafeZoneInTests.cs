// tests/Gordian.Core.Tests/Network/MogSafeZoneInTests.cs
using System;
using System.Buffers.Binary;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// A zone-in's S2C 0x00A empties the Mog Safes before the server resends every container (#509): a visit swaps the safes for
    /// the host's placed pieces, so a slot the server does not resend must not keep the last zone's piece.
    /// </summary>
    public sealed class MogSafeZoneInTests
    {
        [Fact]
        public void ZoneLogin_EmptiesTheMogSafes_NotTheInventory()
        {
            using var mgr = new SessionNetworkManager("127.0.0.1", 54230) { CharacterId = 1001, CharacterName = "Cybin" };
            mgr.LocalPlayer.ServerId = 1001;
            mgr.Inventory.SetItemAttributes(ContainerId.MogSafe, 3, 2, 1, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);
            mgr.Inventory.SetItemAttributes(ContainerId.Inventory, 1, 639, 5, 0, ItemLockFlag.Normal, ReadOnlySpan<byte>.Empty);

            // S2C 0x00A for Southern San d'Oria (zone at payload +44).
            byte[] login = new byte[0x100];
            BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), 1001);
            BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(44, 2), 230);
            Assert.True(mgr.Parser.Dispatcher.Dispatch(new PacketHeader(0x00A, 0x104, 1), login));
            Assert.Equal(230, mgr.World.CurrentZoneId);

            Assert.Empty(mgr.Inventory.SnapshotItems(ContainerId.MogSafe));
            Assert.Single(mgr.Inventory.SnapshotItems(ContainerId.Inventory));
        }
    }
}

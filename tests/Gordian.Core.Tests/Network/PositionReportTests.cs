// tests/Gordian.Core.Tests/Network/PositionReportTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// #723: C2S 0x015 sends the player's main target as <c>facetarget</c> (not the player's own index) and reflects the
    /// server's TargetMode / RunMode bits from S2C 0x00D. XiPackets world/client/0x0015 and world/server/0x000D.
    /// </summary>
    public sealed class PositionReportTests
    {
        private const uint LocalId = 0x00010001;
        private const uint OtherId = 0x00010002;

        private static void SendPc(IPacketDispatcher dispatcher, uint id, EntityUpdateFlags flags, uint flags0)
        {
            byte[] payload = new byte[0x70];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 1025);
            payload[6] = (byte)flags;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(20, 4), flags0);
            dispatcher.Dispatch(new PacketHeader(S2C_0x00D_CharPc.PacketId, (ushort)(payload.Length + 4), 1), payload);
        }

        private static (LocalPlayerState Local, PacketDispatcher Dispatcher) Harness()
        {
            var local = new LocalPlayerState { ServerId = LocalId };
            var dispatcher = new PacketDispatcher();
            new EntityPacketModule(new WorldState(), local, (c, e) => Task.CompletedTask).Register(dispatcher);
            return (local, dispatcher);
        }

        [Fact]
        public void CharPc_DecodesRunModeAndTargetMode()
        {
            byte[] payload = new byte[0x70];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(20, 4), 1u << 13);
            Assert.True(new S2C_0x00D_CharPc(payload).RunMode);
            Assert.False(new S2C_0x00D_CharPc(payload).TargetMode);

            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(20, 4), 1u << 14);
            Assert.False(new S2C_0x00D_CharPc(payload).RunMode);
            Assert.True(new S2C_0x00D_CharPc(payload).TargetMode);
        }

        [Fact]
        public void OwnPositionUpdate_SetsTheModesToReflect_AndALaterOneClearsThem()
        {
            var (local, dispatcher) = Harness();

            SendPc(dispatcher, LocalId, EntityUpdateFlags.Position, (1u << 13) | (1u << 14));
            Assert.True(local.ServerRunMode);
            Assert.True(local.ServerTargetMode);

            SendPc(dispatcher, LocalId, EntityUpdateFlags.Position, 0);
            Assert.False(local.ServerRunMode);
            Assert.False(local.ServerTargetMode);
        }

        [Fact]
        public void AnotherPlayersUpdate_LeavesTheModesAlone()
        {
            var (local, dispatcher) = Harness();

            SendPc(dispatcher, OtherId, EntityUpdateFlags.Position, (1u << 13) | (1u << 14));

            Assert.False(local.ServerRunMode);
            Assert.False(local.ServerTargetMode);
        }

        [Fact]
        public void OwnUpdateWithoutPosition_LeavesTheModesAlone()
        {
            var (local, dispatcher) = Harness();
            SendPc(dispatcher, LocalId, EntityUpdateFlags.Position, 1u << 13);

            // Flags0 is written only with the position; a General-only update carries zeros there.
            SendPc(dispatcher, LocalId, EntityUpdateFlags.General, 0);

            Assert.True(local.ServerRunMode);
        }

        /// <summary>
        /// Polls until the network loop (250 ms tick) has produced the expected output; the assertion that follows reports a
        /// timeout.
        /// </summary>
        private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!condition())
            {
                if (clock.ElapsedMilliseconds >= timeoutMs) return false;
                await Task.Delay(25, TestContext.Current.CancellationToken);
            }
            return true;
        }

        private static int FaceTargetOf(PacketLogEntry e) => BinaryPrimitives.ReadUInt16LittleEndian(e.RawBytes.AsSpan(22, 2));

        /// <summary>A session whose outbound C2S 0x015 packets are collected in <paramref name="sent"/>.</summary>
        private static SessionNetworkManager PosSession(int port, List<PacketLogEntry> sent)
        {
            var mgr = new SessionNetworkManager("127.0.0.1", port);
            mgr.PacketInspected += (s, e) =>
            {
                if (e.Direction != PacketDirection.Outbound || e.PacketId != 0x015) return;
                lock (sent) sent.Add(e);
            };
            return mgr;
        }

        private static bool LastMatches(List<PacketLogEntry> sent, Func<PacketLogEntry, bool> match)
        {
            lock (sent) return sent.Count > 0 && match(sent[^1]);
        }

        /// <summary>
        /// The heartbeat sends the main target's index, not the player's own (the bug: LandSandBoat's <c>getCursorTarget()</c>
        /// returned the player), and 0 once the target is gone.
        /// </summary>
        [Fact]
        public async Task Heartbeat_SendsTheMainTargetIndex_NotThePlayersOwn()
        {
            var sent = new List<PacketLogEntry>();
            using var mgr = PosSession(59995, sent);
            mgr.LocalActorIndex = 0x400;
            mgr.Parser.LocalPlayer.MainTargetIndex = 113;

            await mgr.ConnectAsync();
            try
            {
                mgr.CurrentState = SessionState.ActiveInWorld;
                Assert.True(await WaitUntilAsync(() => LastMatches(sent, e => FaceTargetOf(e) == 113)));

                mgr.Parser.LocalPlayer.MainTargetIndex = 0;
                Assert.True(await WaitUntilAsync(() => LastMatches(sent, e => FaceTargetOf(e) == 0)));
            }
            finally
            {
                mgr.Disconnect();
            }

            lock (sent)
            {
                Assert.DoesNotContain(sent, e => FaceTargetOf(e) == 0x400);
                Assert.All(sent, e => Assert.Equal(0, e.RawBytes[21]));
            }
        }

        /// <summary>
        /// The server's TargetMode bit in the player's own S2C 0x00D comes back in the heartbeat's byte 21 bit 0 (RunMode,
        /// bit 1, stays clear), going in through the session's parser and out through its send loop.
        /// </summary>
        [Fact]
        public async Task Heartbeat_ReflectsTheModeBitsOfTheOwnCharPc()
        {
            var sent = new List<PacketLogEntry>();
            using var mgr = PosSession(59994, sent);
            mgr.Parser.LocalPlayer.ServerId = LocalId;

            SendPc(mgr.Parser.Dispatcher, LocalId, EntityUpdateFlags.Position, 1u << 14); // Flags0 bit 14, TargetMode
            Assert.True(mgr.Parser.LocalPlayer.ServerTargetMode);

            await mgr.ConnectAsync();
            try
            {
                mgr.CurrentState = SessionState.ActiveInWorld;
                Assert.True(await WaitUntilAsync(() => LastMatches(sent, e => e.RawBytes[21] == 0x01)));
            }
            finally
            {
                mgr.Disconnect();
            }
        }

        /// <summary>The session's answer to a server PosPing (S2C 0x015) carries the main target too, under the ping's sequence.</summary>
        [Fact]
        public void PosPingReply_SendsTheMainTargetIndex_NotThePlayersOwn()
        {
            using var mgr = new SessionNetworkManager("127.0.0.1", 59993);
            mgr.LocalActorIndex = 0x400;
            mgr.Parser.LocalPlayer.MainTargetIndex = 113;

            byte[] reply = mgr.Parser.LifecycleModule.PosReplyBuilder!(7);

            Assert.Equal(7, BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(2, 2)));
            Assert.Equal(113, BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(22, 2)));
        }
    }
}

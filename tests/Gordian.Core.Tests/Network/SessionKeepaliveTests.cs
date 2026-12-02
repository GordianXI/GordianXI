// tests/Gordian.Core.Tests/Network/SessionKeepaliveTests.cs
using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Compression;
using Gordian.Core.Network.Crypto;
using Gordian.Core.Network.Packets;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    public sealed class SessionKeepaliveTests
    {
        /// <summary>
        /// Polls until the network loop (250 ms tick) has produced the expected output. A fixed delay
        /// was too short on slower CI runners; the assertions that follow report the real failure.
        /// </summary>
        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && clock.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(25);
            }
        }

        [Fact]
        public void PacketParser_ExtractsPlayerPositionFromLogin0x00A()
        {
            var profile = new SessionProfile();
            byte[]? sentChunk = null;
            var parser = new PacketParser(
                profile,
                (chunk, highPriority) =>
                {
                    sentChunk = chunk.ToArray();
                    return Task.CompletedTask;
                }
            );

            float capturedX = 0f;
            float capturedY = 0f;
            float capturedZ = 0f;
            byte capturedDir = 0;
            ushort capturedActIndex = 0;
            bool eventFired = false;

            parser.PlayerPositionUpdated += (x, y, z, dir, actIndex) =>
            {
                capturedX = x;
                capturedY = y;
                capturedZ = z;
                capturedDir = dir;
                capturedActIndex = actIndex;
                eventFired = true;
            };

            // Build simulated 0x00A uncompressed subpacket
            // Header: ID = 0x00A, Size = 13 (52 bytes)
            byte[] subPacket = new byte[52];
            ushort headerWord = (ushort)(0x00A | (13 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(subPacket.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(subPacket.AsSpan(2, 2), 0); // Seq 0

            // PosHead in payload (starts at subPacket[4]):
            // UniqueNo at 0 (subPacket[4]) = 12345
            BinaryPrimitives.WriteUInt32LittleEndian(subPacket.AsSpan(4, 4), 12345);
            // ActIndex at 4 (subPacket[8]) = 42
            BinaryPrimitives.WriteUInt16LittleEndian(subPacket.AsSpan(8, 2), 42);
            // dir at 7 (subPacket[11]) = 192
            subPacket[11] = 192;
            // x at 8 (subPacket[12]) = 100.5f
            BinaryPrimitives.WriteSingleLittleEndian(subPacket.AsSpan(12, 4), 100.5f);
            // z at 12 (subPacket[16]) = -25.25f
            BinaryPrimitives.WriteSingleLittleEndian(subPacket.AsSpan(16, 4), -25.25f);
            // y at 16 (subPacket[20]) = 300.75f
            BinaryPrimitives.WriteSingleLittleEndian(subPacket.AsSpan(20, 4), 300.75f);

            // Compress payload
            byte[] compressed = new byte[256];
            int compressedBytes = FfxiCodec.Default.Compress(subPacket, compressed);

            // Build raw datagram envelope (unencrypted, 28-byte header + compressed + 16-byte MD5)
            byte[] datagram = new byte[28 + compressedBytes + 16];
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(0, 2), 1); // ServerSeq = 1
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(2, 2), 1); // ClientSeqAck = 1
            compressed.AsSpan(0, compressedBytes).CopyTo(datagram.AsSpan(28));

            bool success = parser.ProcessIncomingChunk(datagram);

            Assert.True(success);
            Assert.True(eventFired);
            Assert.Equal(100.5f, capturedX);
            Assert.Equal(-25.25f, capturedY);
            Assert.Equal(300.75f, capturedZ);
            Assert.Equal(192, capturedDir);
            Assert.Equal(42, capturedActIndex);

            // Should also have queued GP_CLI_GAMEOK (0x00C)
            Assert.NotNull(sentChunk);
            ushort sentId = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(sentChunk.AsSpan(0, 2)) & 0x1FF);
            Assert.Equal(0x00C, sentId);
        }

        [Fact]
        public void SessionNetworkManager_InitialPositionCachesCorrectly()
        {
            using var mgr = new SessionNetworkManager("127.0.0.1", 54230);
            Assert.Equal(0f, mgr.PositionX);
            Assert.Equal(0f, mgr.PositionY);
            Assert.Equal(0f, mgr.PositionZ);
            Assert.Equal(0, mgr.Direction);
            Assert.Equal(0, mgr.LocalActorIndex);

            // Simulate 0x00A incoming packet to manager's parser
            byte[] subPacket = new byte[52];
            ushort headerWord = (ushort)(0x00A | (13 << 9));
            BinaryPrimitives.WriteUInt16LittleEndian(subPacket.AsSpan(0, 2), headerWord);
            BinaryPrimitives.WriteUInt16LittleEndian(subPacket.AsSpan(8, 2), 101); // ActIndex
            subPacket[11] = 64; // Dir
            BinaryPrimitives.WriteSingleLittleEndian(subPacket.AsSpan(12, 4), 12.34f); // X
            BinaryPrimitives.WriteSingleLittleEndian(subPacket.AsSpan(16, 4), 56.78f); // Z
            BinaryPrimitives.WriteSingleLittleEndian(subPacket.AsSpan(20, 4), 90.12f); // Y

            byte[] compressed = new byte[256];
            int compressedBytes = FfxiCodec.Default.Compress(subPacket, compressed);

            byte[] datagram = new byte[28 + compressedBytes + 16];
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(0, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(datagram.AsSpan(2, 2), 1);
            compressed.AsSpan(0, compressedBytes).CopyTo(datagram.AsSpan(28));

            mgr.Parser.ProcessIncomingChunk(datagram);

            Assert.Equal(12.34f, mgr.PositionX);
            Assert.Equal(56.78f, mgr.PositionY);
            Assert.Equal(90.12f, mgr.PositionZ);
            Assert.Equal(64, mgr.Direction);
            Assert.Equal(101, mgr.LocalActorIndex);
        }

        [Fact]
        public async Task SessionNetworkManager_OutboundFlush_FiresPacketInspectedWithClientSeq()
        {
            var inspected = new System.Collections.Generic.List<PacketLogEntry>();
            using var mgr = new SessionNetworkManager("127.0.0.1", 59999);
            mgr.PacketInspected += (s, e) =>
            {
                if (e.Direction == PacketDirection.Outbound)
                {
                    lock (inspected)
                    {
                        inspected.Add(e);
                    }
                }
            };

            await mgr.ConnectAsync();
            try
            {
                mgr.CurrentState = SessionState.ActiveInWorld;

                byte[] gameOkChunk = LifecycleOutboundPackets.BuildGameOk(sequenceId: 0);
                await mgr.QueueChunkAsync(gameOkChunk, isHighPriority: true);

                lock (inspected)
                {
                    Assert.NotEmpty(inspected);
                    var entry = inspected.Find(p => p.PacketId == 0x00C);
                    Assert.NotNull(entry);
                    Assert.Equal(PacketDirection.Outbound, entry.Direction);
                    Assert.Equal("GP_CLI_GAMEOK", entry.PacketName);
                    Assert.True(entry.SequenceId >= 1);
                }
            }
            finally
            {
                mgr.Disconnect();
            }
        }

        [Fact]
        public async Task SessionNetworkManager_OutboundFlush_BundlesRunCountWhenMovingAndOneWhenStationary()
        {
            var inspected = new System.Collections.Generic.List<PacketLogEntry>();
            using var mgr = new SessionNetworkManager("127.0.0.1", 59998);
            mgr.PacketInspected += (s, e) =>
            {
                if (e.Direction == PacketDirection.Outbound)
                {
                    lock (inspected)
                    {
                        inspected.Add(e);
                    }
                }
            };

            await mgr.ConnectAsync();
            try
            {
                mgr.CurrentState = SessionState.ActiveInWorld;

                // Setup local player entity in world
                uint serverId = 1001;
                mgr.LocalPlayer.ServerId = serverId;
                var localEnt = new Gordian.Core.World.PlayerEntity(serverId, 123)
                {
                    Position = new System.Numerics.Vector3(10f, 2f, -30f),
                    Direction = 40, // Asymmetric under negation, so a stray 256 - d conversion would be caught

                    Speed = 50, // Running
                    IsSpawned = true
                };
                mgr.World.UpsertEntity(localEnt);

                // Wait for a network tick flush carrying the running position
                await WaitUntilAsync(() =>
                {
                    lock (inspected)
                    {
                        return inspected.Exists(p => p.PacketId == 0x015
                            && BinaryPrimitives.ReadUInt16LittleEndian(p.RawBytes.AsSpan(18, 2)) >= SessionNetworkManager.InitialRunCount);
                    }
                });

                lock (inspected)
                {
                    var posPackets = inspected.FindAll(p => p.PacketId == 0x015);
                    Assert.NotEmpty(posPackets);
                    var lastPos = posPackets[^1];
                    float posX = BinaryPrimitives.ReadSingleLittleEndian(lastPos.RawBytes.AsSpan(4, 4));
                    float wireElev = BinaryPrimitives.ReadSingleLittleEndian(lastPos.RawBytes.AsSpan(8, 4));
                    float wireNorth = BinaryPrimitives.ReadSingleLittleEndian(lastPos.RawBytes.AsSpan(12, 4));
                    Assert.Equal(10f, posX);
                    Assert.Equal(2f, wireElev);  // Wire offset 8 is Elevation (3D Y)
                    Assert.Equal(-30f, wireNorth); // Wire offset 12 is North/South (3D Z)
                    Assert.Equal(40, lastPos.RawBytes[20]); // Heading goes out exactly as held on the entity
                    ushort movTime = BinaryPrimitives.ReadUInt16LittleEndian(lastPos.RawBytes.AsSpan(16, 2));
                    Assert.Equal(0, movTime); // MovTime is always 0 on retail FFXI protocol
                    ushort moveFrame = BinaryPrimitives.ReadUInt16LittleEndian(lastPos.RawBytes.AsSpan(18, 2));
                    Assert.True(moveFrame >= SessionNetworkManager.InitialRunCount);
                    Assert.True(mgr.MoveFrame >= SessionNetworkManager.InitialRunCount);
                }

                // Stop character
                localEnt.Speed = 0;
                await WaitUntilAsync(() =>
                {
                    lock (inspected)
                    {
                        var last = inspected.FindLast(p => p.PacketId == 0x015);
                        return last != null
                            && BinaryPrimitives.ReadUInt16LittleEndian(last.RawBytes.AsSpan(18, 2)) == SessionNetworkManager.StationaryRunCount;
                    }
                });

                lock (inspected)
                {
                    var posPackets = inspected.FindAll(p => p.PacketId == 0x015);
                    var lastPos = posPackets[^1];
                    ushort movTime = BinaryPrimitives.ReadUInt16LittleEndian(lastPos.RawBytes.AsSpan(16, 2));
                    Assert.Equal(0, movTime);
                    ushort moveFrame = BinaryPrimitives.ReadUInt16LittleEndian(lastPos.RawBytes.AsSpan(18, 2));
                    Assert.Equal(SessionNetworkManager.StationaryRunCount, moveFrame);
                    Assert.Equal(SessionNetworkManager.StationaryRunCount, mgr.MoveFrame);
                }
            }
            finally
            {
                mgr.Disconnect();
            }
        }

        [Fact]
        public async Task SessionNetworkManager_OutboundFlush_BundlesPosPacketEvenWhenOtherPacketsAreQueued()
        {
            var inspected = new System.Collections.Generic.List<PacketLogEntry>();
            using var mgr = new SessionNetworkManager("127.0.0.1", 59997);
            mgr.PacketInspected += (s, e) =>
            {
                if (e.Direction == PacketDirection.Outbound)
                {
                    lock (inspected)
                    {
                        inspected.Add(e);
                    }
                }
            };

            await mgr.ConnectAsync();
            try
            {
                mgr.CurrentState = SessionState.ActiveInWorld;

                // Queue another sub-packet (e.g., GP_CLI_GAMEOK 0x00C) without flushing
                byte[] gameOkChunk = LifecycleOutboundPackets.BuildGameOk(sequenceId: 0);
                await mgr.QueueChunkAsync(gameOkChunk, isHighPriority: false);

                // Wait for network tick flush
                await WaitUntilAsync(() =>
                {
                    lock (inspected)
                    {
                        return inspected.Exists(p => p.PacketId == 0x00C) && inspected.Exists(p => p.PacketId == 0x015);
                    }
                });

                lock (inspected)
                {
                    // Verify both the queued packet (0x00C) AND the 0x015 pos heartbeat are present in outbound logs
                    Assert.Contains(inspected, p => p.PacketId == 0x00C);
                    Assert.Contains(inspected, p => p.PacketId == 0x015);
                }
            }
            finally
            {
                mgr.Disconnect();
            }
        }

        [Fact]
        public async Task NotifyLocomotionChanged_AccumulatesRunCountWhileMovingAndResetsToStationary()
        {
            using var mgr = new SessionNetworkManager("127.0.0.1", 59996);

            // Initially stationary
            Assert.Equal(SessionNetworkManager.StationaryRunCount, mgr.MoveFrame);

            // Movement begins
            mgr.NotifyLocomotionChanged(new System.Numerics.Vector3(1f, 2f, 3f), direction: 64, speed: 50);
            Assert.Equal(SessionNetworkManager.InitialRunCount, mgr.MoveFrame);

            // Time elapses while continuing movement (~100ms => ~6 frames)
            await Task.Delay(100, TestContext.Current.CancellationToken);
            mgr.NotifyLocomotionChanged(new System.Numerics.Vector3(1.5f, 2f, 3.5f), direction: 64, speed: 50);
            Assert.True(mgr.MoveFrame > SessionNetworkManager.InitialRunCount);

            // Movement stops -> resets to StationaryRunCount (1)
            mgr.NotifyLocomotionChanged(new System.Numerics.Vector3(1.5f, 2f, 3.5f), direction: 64, speed: 0);
            Assert.Equal(SessionNetworkManager.StationaryRunCount, mgr.MoveFrame);
        }
    }
}

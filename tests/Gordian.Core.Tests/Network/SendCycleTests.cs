// tests/Gordian.Core.Tests/Network/SendCycleTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Compression;
using Gordian.Core.Network.Crypto;
using Gordian.Core.Network.Packets;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// #991: the session sends on retail's 0.4 s cycle by default, with PacketFlow's 250 ms as a per-profile opt-in. At
    /// retail's cycle only the 0x011 that answers S2C 0x00A leaves between cycles, a zone-in holds the next datagrams for
    /// 4, 3 and 2 cycles, and a running event sends no C2S 0x015. Measurements: the issue's 2026-12-12 comment (retail
    /// under Ashita on LSB).
    /// </summary>
    public sealed class SendCycleTests
    {
        // ---- The 0x00A answer (parser only) ----

        private static (PacketParser Parser, List<(ushort Id, bool Now)> Sent) Parser(SendCycle cycle)
        {
            var sent = new List<(ushort, bool)>();
            var suite = new LegacyBlowfishCryptoSuite();
            suite.InitializeKey(Encoding.ASCII.GetBytes("TestSessionKey16"));
            var profile = new SessionProfile { SendCycle = cycle };
            var parser = new PacketParser(profile, (mem, now) =>
            {
                lock (sent) sent.Add(((ushort)(BinaryPrimitives.ReadUInt16LittleEndian(mem.Span) & 0x1FF), now));
                return Task.CompletedTask;
            }, suite);
            return (parser, sent);
        }

        private static void Deliver(PacketParser parser, ushort packetId, int payloadBytes, ushort sync)
        {
            byte[] sub = new byte[4 + payloadBytes];
            BinaryPrimitives.WriteUInt16LittleEndian(sub, (ushort)(packetId | ((sub.Length / 4) << 9)));
            BinaryPrimitives.WriteUInt16LittleEndian(sub.AsSpan(2), sync);
            byte[] compressed = new byte[sub.Length * 2 + 16];
            int compBytes = FfxiCodec.Default.Compress(sub, compressed);
            byte[] datagram = new byte[28 + compBytes + 32];
            compressed.AsSpan(0, compBytes).CopyTo(datagram.AsSpan(28));
            parser.ProcessIncomingChunk(datagram.AsSpan(0, parser.CryptoSuite.EncryptAndSign(datagram, 28, compBytes)));
        }

        [Fact]
        public void RetailCycle_OnLsb_AnswersTheLoginWith0x011Now_And0x00CWithTheNextCycle()
        {
            var (parser, sent) = Parser(SendCycle.Retail);

            Deliver(parser, 0x00A, 4, sync: 1);
            Deliver(parser, 0x00A, 4, sync: 2); // a resend is not answered again

            lock (sent) Assert.Equal(new[] { ((ushort)0x011, true), ((ushort)0x00C, false) }, sent);

            Deliver(parser, 0x008, 48, sync: 3);
            lock (sent) Assert.DoesNotContain(sent.Skip(2), p => p.Id == 0x011);
        }

        [Fact]
        public void PacketFlowCycle_OnLsb_KeepsLandSandBoatsOrder()
        {
            var (parser, sent) = Parser(SendCycle.PacketFlow);

            Deliver(parser, 0x00A, 4, sync: 1);
            lock (sent) Assert.Equal(new[] { ((ushort)0x00C, true) }, sent);

            Deliver(parser, 0x008, 48, sync: 2);
            lock (sent) Assert.Contains(sent.Skip(1), p => p == (0x011, true));
        }

        // ---- The send loop (a session talking to a local socket) ----

        /// <summary>
        /// A clock that only the test moves (#1363), so a test of the schedule does not depend on how busy the machine is.
        /// The send loop is the one thing in a session that waits on it: <see cref="StepAsync"/> jumps to the end of that
        /// wait and returns once the loop waits again, with everything the cycle sent on its way.
        /// </summary>
        private sealed class SteppedClock : TimeProvider
        {
            private readonly object _gate = new();
            private readonly List<Timer> _pending = new();
            private long _ticks = 1_000_000;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            public override long GetTimestamp() => Interlocked.Read(ref _ticks);
            public double Seconds => GetTimestamp() / (double)TimeSpan.TicksPerSecond;

            private sealed class Timer(SteppedClock clock, TimerCallback callback, object? state) : ITimer
            {
                public long Due;
                public void Fire() => callback(state);
                public bool Change(TimeSpan dueTime, TimeSpan period)
                {
                    lock (clock._gate)
                    {
                        clock._pending.Remove(this);
                        if (dueTime < TimeSpan.Zero) return true;
                        Due = clock._ticks + dueTime.Ticks;
                        clock._pending.Add(this);
                    }
                    return true;
                }
                public void Dispose() { lock (clock._gate) clock._pending.Remove(this); }
                public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            }

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                var timer = new Timer(this, callback, state);
                timer.Change(dueTime, period);
                return timer;
            }

            /// <summary>Waits (in real time, however long the machine takes) until the loop waits on this clock.</summary>
            public async Task WaitUntilWaitingAsync()
            {
                var wait = Stopwatch.StartNew();
                while (true)
                {
                    lock (_gate) if (_pending.Count > 0) return;
                    Assert.True(wait.Elapsed < TimeSpan.FromSeconds(60), "the send loop does not wait for its next cycle");
                    await Task.Delay(1, TestContext.Current.CancellationToken);
                }
            }

            /// <summary>Moves the clock without ending a wait (by less than is left of it).</summary>
            public void Advance(TimeSpan by)
            {
                lock (_gate)
                {
                    Assert.All(_pending, t => Assert.True(t.Due > _ticks + by.Ticks));
                    _ticks += by.Ticks;
                }
            }

            public async Task StepAsync()
            {
                await WaitUntilWaitingAsync();
                Timer next;
                lock (_gate)
                {
                    next = _pending.MinBy(t => t.Due)!;
                    _pending.Remove(next);
                    _ticks = Math.Max(_ticks, next.Due);
                }
                next.Fire();
                await WaitUntilWaitingAsync();
            }
        }

        /// <summary>
        /// Puts a session in the world on a stepped clock, zones it in (C2S 0x011) partway into a cycle and runs
        /// <paramref name="datagrams"/> more datagrams: the seconds from the 0x011 to each, and the harness.
        /// </summary>
        private static async Task<double[]> DatagramsAfterTheZoneInAsync(Harness h, SteppedClock clock, int datagrams)
        {
            var sentAt = new Dictionary<ushort, double>(); // by datagram sequence; the clock stands still while one is sent
            h.Session.PacketInspected += (_, e) =>
            {
                if (e.Direction == PacketDirection.Outbound) lock (sentAt) sentAt.TryAdd(e.SequenceId, clock.Seconds);
            };
            await h.StartAsync();
            await clock.StepAsync();
            await clock.StepAsync();
            clock.Advance(TimeSpan.FromSeconds(0.13));

            await h.Session.QueueChunkAsync(LifecycleOutboundPackets.BuildZoneTransition(), isHighPriority: true);
            await h.Session.QueueChunkAsync(LifecycleOutboundPackets.BuildGameOk(), isHighPriority: false);
            ushort zoneInSeq = h.SentPackets().Single(e => e.PacketId == 0x011).SequenceId;
            for (int cycle = 0; cycle < 20; cycle++)
            {
                lock (sentAt) if (sentAt.Keys.Count(s => s > zoneInSeq) >= datagrams) break;
                await clock.StepAsync();
            }
            lock (sentAt) return sentAt.Where(s => s.Key > zoneInSeq).OrderBy(s => s.Key).Select(s => s.Value - sentAt[zoneInSeq]).ToArray();
        }

        /// <summary>The loop asks for whole milliseconds, rounded up: each datagram is at most one late, and never early.</summary>
        private static void AssertSchedule(double[] expected, double[] since)
        {
            string times = "since the 0x011: " + string.Join(", ", since.Select(g => $"{g:F4}"));
            Assert.True(expected.Length == since.Length, times);
            for (int i = 0; i < expected.Length; i++) Assert.True(since[i] >= expected[i] - 0.0001 && since[i] <= expected[i] + 0.0011, times);
        }

        /// <summary>A session in the world whose datagrams arrive at a local socket, with their arrival times.</summary>
        private sealed class Harness : IAsyncDisposable
        {
            private readonly UdpClient _server = new(new IPEndPoint(IPAddress.Loopback, 0));
            private readonly CancellationTokenSource _cts = new();
            private readonly Task _receive;
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            public readonly List<(double At, int Length)> Datagrams = new();
            public readonly List<PacketLogEntry> Outbound = new();
            public SessionNetworkManager Session { get; }

            public Harness(SendCycle cycle, TimeProvider? clock = null)
            {
                Session = new SessionNetworkManager("127.0.0.1", ((IPEndPoint)_server.Client.LocalEndPoint!).Port, timeProvider: clock);
                Session.Profile.SendCycle = cycle;
                Session.PacketInspected += (_, e) =>
                {
                    if (e.Direction == PacketDirection.Outbound) lock (Outbound) Outbound.Add(e);
                };
                _receive = Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            var r = await _server.ReceiveAsync(_cts.Token);
                            lock (Datagrams) Datagrams.Add((Now, r.Buffer.Length));
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (ObjectDisposedException) { }
                });
            }

            public double Now => _clock.Elapsed.TotalSeconds;

            public async Task StartAsync()
            {
                await Session.ConnectAsync();
                Session.CurrentState = SessionState.ActiveInWorld;
            }

            public (double At, int Length)[] Snapshot()
            {
                lock (Datagrams) return Datagrams.ToArray();
            }

            public PacketLogEntry[] SentPackets()
            {
                lock (Outbound) return Outbound.ToArray();
            }

            public async Task WaitForDatagramsAsync(int count, int timeoutMs = 8000)
            {
                var wait = Stopwatch.StartNew();
                while (Snapshot().Length < count && wait.ElapsedMilliseconds < timeoutMs) await Task.Delay(10);
            }

            public async ValueTask DisposeAsync()
            {
                Session.Dispose();
                _cts.Cancel();
                _server.Dispose();
                await _receive;
            }
        }

        private static double MedianGap((double At, int Length)[] datagrams)
        {
            var gaps = datagrams.Zip(datagrams.Skip(1), (a, b) => b.At - a.At).OrderBy(g => g).ToArray();
            return gaps[gaps.Length / 2];
        }

        [Theory]
        [InlineData(SendCycle.Retail, 0.4)]
        [InlineData(SendCycle.PacketFlow, 0.25)]
        public async Task AtRest_ADatagramGoesEveryCycle(SendCycle cycle, double seconds)
        {
            await using var h = new Harness(cycle);
            await h.StartAsync();
            await h.WaitForDatagramsAsync(9);

            var datagrams = h.Snapshot();
            Assert.True(datagrams.Length >= 9, $"only {datagrams.Length} datagrams");
            Assert.InRange(MedianGap(datagrams), seconds - 0.03, seconds + 0.03);
        }

        /// <summary>
        /// An action request (asked to go at once) rides the next 0x015 datagram at retail's cycle (retail: 10 of 10 job
        /// abilities with the next 0x015), and leaves on its own at PacketFlow's.
        /// </summary>
        [Theory]
        [InlineData(SendCycle.Retail, true)]
        [InlineData(SendCycle.PacketFlow, false)]
        public async Task AnActionRequest_RidesTheCycleOnlyAtRetailsRate(SendCycle cycle, bool ridesWith0x015)
        {
            await using var h = new Harness(cycle);
            await h.StartAsync();
            await h.WaitForDatagramsAsync(2);
            await Task.Delay(100, TestContext.Current.CancellationToken);

            await h.Session.QueueChunkAsync(EntityOutboundPackets.BuildCharReq(0x123), isHighPriority: true);
            await h.WaitForDatagramsAsync(h.Snapshot().Length + 2);

            var sent = h.SentPackets();
            ushort seq = sent.Single(e => e.PacketId == 0x016).SequenceId;
            Assert.Equal(ridesWith0x015, sent.Any(e => e.PacketId == 0x015 && e.SequenceId == seq));
        }

        /// <summary>
        /// Retail's zone-in hold: after the 0x011 the datagrams come 4, 3, 2 and then 1 cycle apart (measured 1.611, 1.225,
        /// 0.818 and 0.408 s), and nothing else leaves between cycles meanwhile. Counted from the 0x011, not from the cycle
        /// it interrupted.
        /// </summary>
        [Fact]
        public async Task RetailCycle_HoldsTheDatagramsAfterTheZoneIn0x011()
        {
            var clock = new SteppedClock();
            await using var h = new Harness(SendCycle.Retail, clock);
            double[] since = await DatagramsAfterTheZoneInAsync(h, clock, datagrams: 5);
            AssertSchedule([1.6, 2.8, 3.6, 4.0, 4.4], since);

            // The 0x00C went in the first datagram after the hold.
            var sent = h.SentPackets();
            Assert.Equal(sent.Single(e => e.PacketId == 0x011).SequenceId + 1, sent.Single(e => e.PacketId == 0x00C).SequenceId);
        }

        /// <summary>PacketFlow's cycle runs on over the zone-in: no hold, and the 0x011 does not restart it.</summary>
        [Fact]
        public async Task PacketFlowCycle_DoesNotHoldAfterTheZoneIn()
        {
            var clock = new SteppedClock();
            await using var h = new Harness(SendCycle.PacketFlow, clock);
            double[] since = await DatagramsAfterTheZoneInAsync(h, clock, datagrams: 3);
            AssertSchedule([0.12, 0.37, 0.62], since);
        }

        /// <summary>
        /// While an event's script runs, retail's datagrams keep the cycle but carry no 0x015 after the first one (which still
        /// does); they come back once the event ends. At PacketFlow's cycle the 0x015 keeps going.
        /// </summary>
        [Theory]
        [InlineData(SendCycle.Retail, false)]
        [InlineData(SendCycle.PacketFlow, true)]
        public async Task ARunningEvent_StopsThe0x015OnlyAtRetailsRate(SendCycle cycle, bool sendsPosition)
        {
            await using var h = new Harness(cycle);
            await h.StartAsync();
            await h.WaitForDatagramsAsync(2);

            var progression = h.Session.Progression;
            progression.StartEvent(0x01000001, 1, 100, 7, 0);
            // A start still waiting for its NPCs keeps the 0x015.
            Assert.False(progression.IsEventRunning);
            int datagramsBefore = h.Snapshot().Length;
            int positionsBefore = h.SentPackets().Count(e => e.PacketId == 0x015);
            progression.MarkEventRunning(progression.ActiveEvent!);
            Assert.True(progression.IsEventRunning);

            await h.WaitForDatagramsAsync(datagramsBefore + 5);
            Assert.True(h.Snapshot().Length >= datagramsBefore + 5, "the cycle stopped during the event");
            int positions = h.SentPackets().Count(e => e.PacketId == 0x015) - positionsBefore;
            if (sendsPosition) Assert.True(positions >= 4, $"{positions} 0x015");
            else
            {
                // Retail: one more 0x015 in the first datagram after the start (two when a datagram was already on its way
                // as the event started), then none.
                Assert.InRange(positions, 1, 2);
                // The rest of the cycle's datagrams went out empty.
                Assert.True(h.Snapshot().Length - datagramsBefore >= positions + 3, "the cycle stopped during the event");
            }

            progression.EndEvent();
            Assert.False(progression.IsEventRunning);
            int positionsAtEnd = h.SentPackets().Count(e => e.PacketId == 0x015);
            await h.WaitForDatagramsAsync(h.Snapshot().Length + 2);
            Assert.True(h.SentPackets().Count(e => e.PacketId == 0x015) > positionsAtEnd);
        }

        [Fact]
        public void MarkEventRunning_IgnoresAnEventThatIsNoLongerActive()
        {
            var progression = new Gordian.Core.World.ProgressionState();
            progression.StartEvent(0x01000001, 1, 100, 7, 0);
            var first = progression.ActiveEvent!;
            progression.StartEvent(0x01000002, 2, 100, 8, 0);

            progression.MarkEventRunning(first);
            Assert.False(progression.IsEventRunning);

            // A 0x05C replaces the active event with a copy; the event the VM started still matches it.
            var started = progression.ActiveEvent!;
            progression.UpdateEventNumbers(new int[8]);
            Assert.NotSame(started, progression.ActiveEvent);
            progression.MarkEventRunning(started);
            Assert.True(progression.IsEventRunning);
        }
    }
}

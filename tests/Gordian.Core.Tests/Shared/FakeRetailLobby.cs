// tests/Gordian.Core.Tests/Shared/FakeRetailLobby.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Lobby;
using Gordian.Core.Network.Retail;

namespace Gordian.Tests.Shared
{
    /// <summary>
    /// A loopback retail lobby, as spec v2.1.19 section 4.5 and the idle lobby captures describe it
    /// (docs/network/retail-login.md): it checks each packet's MD5 and session hash, records it and answers it, gives every
    /// connection its own key modifier, and closes a connection 300 s after its last reply. Its clock only moves with
    /// <see cref="Advance"/>. One connection at a time.
    /// </summary>
    internal sealed class FakeRetailLobby : IAsyncDisposable
    {
        public const uint Seed = 0x590DF1FA;

        /// <summary>The measured idle close (retail captures, 2026-12-18 and 2026-12-19).</summary>
        public static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(300);

        public static readonly byte[] LobbyKey = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();

        public static readonly RetailLobbyLogin Login = new(0x6AF35D54, Convert.FromHexString("B96C1B71F21C375A"),
            Convert.FromHexString("50C30A0200C0"), "30261102_0", 0x74F0058F);

        /// <summary>A content id and who is on it; an empty name is a free one.</summary>
        public sealed record Character(uint ContentId, uint Id, string Name, bool Rename = false);

        /// <summary>What the lobby does with a request it would otherwise answer.</summary>
        public enum Fault
        {
            /// <summary>Closes without acting on it: it had closed just before the request came.</summary>
            CloseBeforeActing,

            /// <summary>Acts on it and closes instead of answering: the reply is lost.</summary>
            CloseAfterActing,

            /// <summary>Says nothing and stays open.</summary>
            Silence,
        }

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;
        private readonly object _sync = new();
        private readonly List<List<byte[]>> _connections = new();
        private readonly Dictionary<byte, Fault> _faults = new();
        private TimeSpan _now, _lastReply;
        private TcpClient? _open;
        private string _checkedName = string.Empty;
        private Exception? _fault;

        public FakeRetailLobby()
        {
            _listener.Start();
            _serve = Task.Run(ServeAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public int RefuseLogin { get; set; }
        public int RefuseFirstSelect { get; set; }

        /// <summary>Closes every connection as soon as it is made (an unreachable lobby).</summary>
        public bool Unreachable { get; set; }

        public List<Character> Characters { get; } = new()
        {
            new Character(0x016B6984, 0x000A915E, "Testchar"),
            new Character(0x016B6985, 0, string.Empty),
        };

        /// <summary>The packets of each connection, in order.</summary>
        public byte[][][] Connections { get { lock (_sync) return _connections.Select(c => c.ToArray()).ToArray(); } }

        /// <summary>Every packet received.</summary>
        public byte[][] Received => Connections.SelectMany(c => c).ToArray();

        /// <summary>The commands of one connection.</summary>
        public byte[] Commands(int connection) => Connections[connection].Select(p => p[8]).ToArray();

        public int Count(byte command) => Received.Count(p => p[8] == command);

        /// <summary>The key modifier connection <paramref name="connection"/> was seeded with (0x05).</summary>
        public static uint SeedOf(int connection) => Seed + 0x1000u * (uint)connection;

        /// <summary>The next request of this kind meets <paramref name="fault"/>, once.</summary>
        public void FailNext(byte command, Fault fault) { lock (_sync) _faults[command] = fault; }

        /// <summary>Lets time pass; a connection idle for <see cref="IdleClose"/> is closed from this side, as retail does.</summary>
        public void Advance(TimeSpan time)
        {
            lock (_sync)
            {
                _now += time;
                if (_open == null || _now - _lastReply < IdleClose) return;
                try { _open.Client.Shutdown(SocketShutdown.Send); } catch (SocketException) { }
                _open = null;
            }
        }

        /// <summary>A lobby session on this lobby with the pol.exe side.</summary>
        public Task<LobbySession> ConnectAsync(Action? keyRequested = null, TimeSpan? timeout = null) =>
            LobbySession.ConnectAsync("127.0.0.1", Port, new PolLobbyHandoff(Login, _ =>
            {
                keyRequested?.Invoke();
                return Task.FromResult((byte[])LobbyKey.Clone());
            }), timeout: timeout ?? TimeSpan.FromSeconds(10));

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    if (Unreachable) continue;
                    await ServeConnectionAsync(client);
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException) { }
                catch (Exception ex) { _fault ??= ex; }
                finally { lock (_sync) _open = null; }
            }
        }

        private async Task ServeConnectionAsync(TcpClient client)
        {
            var stream = client.GetStream();
            var packets = new List<byte[]>();
            uint modifier;
            lock (_sync)
            {
                _connections.Add(packets);
                modifier = SeedOf(_connections.Count - 1);
                _open = client;
                _lastReply = _now;
            }
            uint seed = modifier;
            modifier++;
            while (true)
            {
                byte[] header = new byte[4];
                await stream.ReadExactlyAsync(header, _stop.Token);
                byte[] packet = new byte[BinaryPrimitives.ReadUInt32LittleEndian(header)];
                header.CopyTo(packet, 0);
                await stream.ReadExactlyAsync(packet.AsMemory(4), _stop.Token);
                if (!LobbyClientPackets.Verify(packet)) throw new InvalidOperationException($"0x{packet[8]:X2} failed its MD5 check.");
                byte command = packet[8];
                int hashAt = command switch { 0x1F or 0x24 => 0x1C, 0x21 => 0x20, 0x14 => 0x24, 0x22 => 0x30, 0x07 or 0x28 => 0x34, _ => 0 };
                if (hashAt != 0)
                {
                    if (!packet.AsSpan(hashAt, 16).SequenceEqual(PolHashes.LobbySessionHash(LobbyKey, modifier)))
                        throw new InvalidOperationException($"0x{command:X2} did not use modifier {modifier:X8}.");
                    modifier += 2;
                }

                Fault? fault = null;
                lock (_sync)
                {
                    packets.Add(packet);
                    if (_faults.Remove(command, out var planned)) fault = planned;
                }
                if (fault == Fault.CloseBeforeActing) return;
                if (fault == Fault.Silence) continue;

                byte[] reply;
                lock (_sync) reply = Answer(command, packet, seed);
                if (fault == Fault.CloseAfterActing) return;
                await stream.WriteAsync(reply, _stop.Token);
                lock (_sync) _lastReply = _now;
                if (reply[8] == 0x0B) return; // the server closes after the handoff
            }
        }

        private byte[] Answer(byte command, byte[] packet, uint seed)
        {
            uint contentId = packet.Length >= 0x20 ? BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(0x1C)) : 0;
            int at = Characters.FindIndex(c => c.ContentId == contentId);
            switch (command)
            {
                case 0x26: return RefuseLogin != 0 ? Error(RefuseLogin) : Reply(0x05, 0x28, p => { Put(p, 0x1C, seed); Put(p, 0x20, 1); Put(p, 0x24, 2); });
                case 0x1F: return CharacterList();
                case 0x24: return Reply(0x23, 0x34, p => { Put(p, 0x1C, 1); Put(p, 0x20, 0x65); Ascii(p, 0x24, "Shiva"); });
                case 0x22: _checkedName = LobbyPackets.ReadAscii(packet.AsSpan(0x20, 16)); return Ok();
                case 0x21:
                    if (at < 0 || Characters[at].Name.Length > 0) return Error(321);
                    Characters[at] = Characters[at] with { Id = 0x000B0001, Name = _checkedName };
                    return Ok();
                case 0x14:
                    if (at < 0 || Characters[at].Name.Length == 0) return Error(332);
                    Characters[at] = Characters[at] with { Id = 0, Name = string.Empty };
                    return Ok();
                case 0x28:
                    if (at < 0 || !Characters[at].Rename) return Error(332);
                    Characters[at] = Characters[at] with { Name = LobbyPackets.ReadAscii(packet.AsSpan(0x24, 16)), Rename = false };
                    return Ok();
                case 0x07 when RefuseFirstSelect != 0:
                    int code = RefuseFirstSelect;
                    RefuseFirstSelect = 0;
                    return Error(code);
                case 0x07:
                    if (at < 0 || Characters[at].Name.Length == 0) return Error(332);
                    var chosen = Characters[at];
                    return Reply(0x0B, 0x48, p =>
                    {
                        Put(p, 0x1C, chosen.ContentId);
                        Put(p, 0x20, chosen.Id);
                        Ascii(p, 0x24, chosen.Name);
                        new byte[] { 127, 0, 0, 1 }.CopyTo(p, 0x38);
                        Put(p, 0x3C, 54240);
                        new byte[] { 127, 0, 0, 2 }.CopyTo(p, 0x40);
                        Put(p, 0x44, 54002);
                    });
                default: throw new InvalidOperationException($"Unexpected request 0x{command:X2}.");
            }
        }

        private byte[] CharacterList() => Reply(0x20, 0x20 + Characters.Count * 0x8C, p =>
        {
            Put(p, 0x1C, (uint)Characters.Count);
            int at = 0x20;
            foreach (var character in Characters)
            {
                bool free = character.Name.Length == 0;
                Put(p, at, character.ContentId);
                BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(at + 4), (ushort)character.Id);
                BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(at + 6), 0x65);
                p[at + 8] = 1;
                p[at + 10] = (byte)(character.Rename ? 1 : 0);
                p[at + 11] = (byte)(character.Id >> 16);
                Ascii(p, at + 12, free ? " " : character.Name);
                Ascii(p, at + 28, free ? " " : "Shiva");
                at += 0x8C;
            }
        });

        private static byte[] Ok() => Reply(0x03, 0x20, p => Put(p, 0x1C, 0x0C));
        private static byte[] Error(int code) => Reply(0x04, 0x24, p => Put(p, 0x20, (uint)code));

        private static byte[] Reply(byte command, int size, Action<byte[]> fill)
        {
            byte[] packet = new byte[size];
            LobbyClientPackets.WriteHeader(packet, command);
            fill(packet);
            LobbyClientPackets.Seal(packet);
            return packet;
        }

        private static void Put(byte[] packet, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(at), value);
        private static void Ascii(byte[] packet, int at, string text) => Encoding.ASCII.GetBytes(text).CopyTo(packet, at);

        /// <summary>Stops the lobby; a request it could not accept (a wrong hash or MD5) fails the test here.</summary>
        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _serve; } catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
            _stop.Dispose();
            if (_fault != null) throw new InvalidOperationException($"The fake retail lobby failed: {_fault.Message}", _fault);
        }
    }
}

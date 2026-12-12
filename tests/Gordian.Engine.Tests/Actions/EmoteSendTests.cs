// tests/Gordian.Engine.Tests/Actions/EmoteSendTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    /// <summary>
    /// Emote commands as the action service sends them (#1018, #1019): the mode word reaches C2S 0x05D's mode byte, and
    /// <c>/em</c> text goes out as C2S 0x0B5 chat kind 8. Retail packet log on LSB, 2026-12-10.
    /// </summary>
    public class EmoteSendTests
    {
        private const uint PlayerId = 0x01020304;
        private const ushort PlayerIndex = 10;

        private sealed class Harness
        {
            public readonly LocalPlayerState Player = new() { ServerId = PlayerId };
            public readonly WorldState World = new();
            public readonly List<byte[]> Sent = new();
            public readonly PlayerActionService Actions;

            public Harness()
            {
                var profile = new SessionProfile();
                Task Capture(ReadOnlyMemory<byte> chunk, bool urgent)
                {
                    lock (Sent) Sent.Add(chunk.ToArray());
                    return Task.CompletedTask;
                }
                Actions = new PlayerActionService(profile, World, Player,
                    new CombatPacketModule(new CombatState(), Player, Capture),
                    new ChatPacketModule(Capture),
                    new PartyPacketModule(new PartyState(), Capture),
                    new EntityPacketModule(World, Player, Capture),
                    new LifecyclePacketModule(profile, Capture),
                    Capture);
                World.UpsertEntity(new WorldEntity(PlayerId, PlayerIndex, EntityType.Player) { Name = "Metronome", Position = Vector3.Zero });
            }

            public byte[] Last(int opcode)
            {
                lock (Sent) return Sent.Last(p => (p[0] | ((p[1] & 1) << 8)) == opcode);
            }
        }

        [Theory]
        [InlineData("/wave motion", 8, 2, 0)]
        [InlineData("/wave text", 8, 1, 0)]
        [InlineData("/wave", 8, 0, 0)]
        [InlineData("/dance2", 66, 0, 3)]
        [InlineData("/jobemote brd", 74, 0, 40)]
        public async Task EmoteCommand_SendsItsNumberModeAndParam(string line, byte number, byte mode, ushort param)
        {
            var h = new Harness();
            await h.Actions.ExecuteCommandAsync(line);
            var packet = h.Last(0x05D);
            Assert.Equal(number, packet[10]);
            Assert.Equal(mode, packet[11]);
            Assert.Equal(param, BitConverter.ToUInt16(packet, 12));
        }

        [Fact]
        public async Task Em_SendsFreeTextAsChatKind8()
        {
            var h = new Harness();
            await h.Actions.ExecuteCommandAsync("/em looks around");
            var packet = h.Last(0x0B5);
            Assert.Equal((byte)ChatSendKind.Emote, packet[4]);
            Assert.StartsWith("looks around", Encoding.ASCII.GetString(packet, 6, packet.Length - 6));
        }
    }
}

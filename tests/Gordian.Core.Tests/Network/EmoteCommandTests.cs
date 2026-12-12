// tests/Gordian.Core.Tests/Network/EmoteCommandTests.cs
using System;
using System.Buffers.Binary;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// The emote commands as retail sends them (retail packet log on LSB, 2026-12-10, #1018, #1019): free-text
    /// <c>/em</c>, the trailing mode word, dances, <c>/jobemote</c> and <c>/bell</c>.
    /// </summary>
    public class EmoteCommandTests
    {
        [Theory]
        [InlineData("/em looks around", "looks around")]
        [InlineData("/emote wave", "wave")]
        [InlineData("/em clap", "clap")]
        public void Em_SendsTheTextAsAFreeTextEmote(string input, string text)
        {
            var res = ChatCommandRouter.Parse(input);
            Assert.Equal(ChatCommandResultKind.SendChat, res.Kind);
            Assert.Equal(ChatSendKind.Emote, res.SpeechKind);
            Assert.Equal(text, res.Message);
        }

        [Fact]
        public void Em_WithoutText_IsACommandError()
        {
            Assert.Equal(ChatCommandResultKind.CommandError, ChatCommandRouter.Parse("/em").Kind); // retail: /emote alone (#1064)
        }

        [Theory]
        [InlineData("/wave", EmoteMode.All, "")]
        [InlineData("/wave motion", EmoteMode.Motion, "")]
        [InlineData("/wave TEXT", EmoteMode.Text, "")]
        [InlineData("/wave both", EmoteMode.All, "")]
        [InlineData("/wave Bevel motion", EmoteMode.Motion, "Bevel")]
        [InlineData("/wave <t> motion", EmoteMode.Motion, "t")]
        [InlineData("/wave Bevel", EmoteMode.All, "Bevel")]
        public void Emote_TakesTheTrailingModeWord(string input, EmoteMode mode, string target)
        {
            var res = ChatCommandRouter.Parse(input);
            Assert.Equal(ChatCommandResultKind.Emote, res.Kind);
            Assert.Equal(EmoteId.Wave, res.Emote);
            Assert.Equal(mode, res.Mode);
            Assert.Equal(target, res.TargetName);
        }

        [Theory]
        [InlineData("/dance1", EmoteId.Dance1, 2)]
        [InlineData("/dance2", EmoteId.Dance2, 3)]
        [InlineData("/dance3", EmoteId.Dance3, 4)]
        [InlineData("/dance4 motion", EmoteId.Dance4, 5)]
        [InlineData("/jobemote brd", EmoteId.Job, 40)]
        [InlineData("/jobemote WAR", EmoteId.Job, 31)]
        [InlineData("/jobemote run", EmoteId.Job, 52)]
        [InlineData("/bell", EmoteId.Bell, 6)]
        [InlineData("/bell c4", EmoteId.Bell, 6)]
        [InlineData("/bell c5", EmoteId.Bell, 13)]
        [InlineData("/bell c3", EmoteId.Bell, 19)]
        [InlineData("/bell b3", EmoteId.Bell, 25)]
        public void UnlockedEmotes_SendTheirParam(string input, EmoteId emote, ushort param)
        {
            var res = ChatCommandRouter.Parse(input);
            Assert.Equal(ChatCommandResultKind.Emote, res.Kind);
            Assert.Equal(emote, res.Emote);
            Assert.Equal(param, res.ActionParam);
        }

        [Fact]
        public void JobEmoteAndBell_TakeATargetAndMode()
        {
            var job = ChatCommandRouter.Parse("/jobemote brd Bevel motion");
            Assert.Equal(40, job.ActionParam);
            Assert.Equal("Bevel", job.TargetName);
            Assert.Equal(EmoteMode.Motion, job.Mode);

            var bell = ChatCommandRouter.Parse("/bell e4 text");
            Assert.Equal(8, bell.ActionParam);
            Assert.Equal(EmoteMode.Text, bell.Mode);
        }

        [Theory]
        [InlineData("/jobemote")]
        [InlineData("/jobemote xyz")]
        [InlineData("/bell c#4")]
        [InlineData("/bell c6")]
        [InlineData("/bell d5")]
        [InlineData("/bell x")]
        public void JobEmoteAndBell_WithABadArgument_AreACommandError(string input)
        {
            Assert.Equal(ChatCommandResultKind.CommandError, ChatCommandRouter.Parse(input).Kind);
        }

        [Fact]
        public void WaveMotion_SendsModeByte2()
        {
            var res = ChatCommandRouter.Parse("/wave motion");
            byte[] buffer = new byte[16];
            CombatPacketBuilder.BuildEmoteRequest(buffer, 1, 0, 0, res.Emote, mode: (byte)res.Mode, param: res.ActionParam);
            Assert.Equal(8, buffer[10]);                                                    // Number
            Assert.Equal(2, buffer[11]);                                                    // Mode
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(12, 2))); // Param
        }
    }
}

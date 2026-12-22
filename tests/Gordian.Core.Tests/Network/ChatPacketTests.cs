// tests/Gordian.Core.Tests/Network/ChatPacketTests.cs
using System;
using System.Buffers.Binary;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    public class ChatPacketTests
    {
        [Fact]
        public void S2C_0x017_ChatStd_DecodesSayMessage()
        {
            byte[] payload = new byte[40];
            payload[0] = (byte)ChatMessageType.Say;
            payload[1] = 0x00; // Normal player (not GM)
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 240); // Zone 240 (Port Jeuno)

            byte[] nameBytes = Encoding.ASCII.GetBytes("PlayerOne");
            nameBytes.CopyTo(payload.AsSpan(4));

            byte[] msgBytes = Encoding.ASCII.GetBytes("Hello Vana'diel!");
            msgBytes.CopyTo(payload.AsSpan(19));

            var chat = new S2C_0x017_ChatStd(payload);

            Assert.True(chat.IsValid);
            Assert.Equal(ChatMessageType.Say, chat.Kind);
            Assert.False(chat.IsGm);
            Assert.Equal(240, chat.Data);
            Assert.Equal(0, chat.ZoneId); // only Yell carries the zone (XiPackets)
            Assert.Equal("PlayerOne", chat.GetSenderName());
            Assert.Equal("Hello Vana'diel!", chat.GetMessage());
            Assert.False(chat.HasAutoTranslate());
        }

        [Fact]
        public void S2C_0x017_ChatStd_DecodesGmShoutMessage()
        {
            byte[] payload = new byte[64];
            payload[0] = (byte)ChatMessageType.Shout;
            payload[1] = 0x01; // GM flag set
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 100);

            byte[] nameBytes = Encoding.ASCII.GetBytes("GM_Guide");
            nameBytes.CopyTo(payload.AsSpan(4));

            byte[] msgBytes = Encoding.ASCII.GetBytes("Server maintenance in 15 minutes.");
            msgBytes.CopyTo(payload.AsSpan(19));

            var chat = new S2C_0x017_ChatStd(payload);

            Assert.True(chat.IsValid);
            Assert.Equal(ChatMessageType.Shout, chat.Kind);
            Assert.True(chat.IsGm);
            Assert.Equal(0, chat.ZoneId);
            Assert.Equal("GM_Guide", chat.GetSenderName());
            Assert.Equal("Server maintenance in 15 minutes.", chat.GetMessage());
        }

        [Fact]
        public void S2C_0x017_ChatStd_DecodesAssistMessageRanks()
        {
            byte[] payload = new byte[35];
            payload[0] = (byte)ChatMessageType.NaAssist;
            payload[1] = 0x00;
            // Data field holds: low byte = mastery rank (15), high byte = mentor rank (2)
            ushort assistData = (ushort)(15 | (2 << 8));
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), assistData);

            byte[] nameBytes = Encoding.ASCII.GetBytes("MentorSam");
            nameBytes.CopyTo(payload.AsSpan(4));

            byte[] msgBytes = Encoding.ASCII.GetBytes("Need help?");
            msgBytes.CopyTo(payload.AsSpan(19));

            var chat = new S2C_0x017_ChatStd(payload);

            Assert.True(chat.IsValid);
            Assert.Equal(ChatMessageType.NaAssist, chat.Kind);
            Assert.Equal(15, chat.MasteryRank);
            Assert.Equal(2, chat.MentorRank);
            Assert.Equal("MentorSam", chat.GetSenderName());
            Assert.Equal("Need help?", chat.GetMessage());
        }

        [Fact]
        public void S2C_0x017_ChatStd_DetectsAutoTranslateMarker()
        {
            byte[] payload = new byte[30];
            payload[0] = (byte)ChatMessageType.Party;
            payload[1] = 0x00;
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 101);

            Encoding.ASCII.GetBytes("Member").CopyTo(payload.AsSpan(4));

            // Auto-translate string: 0xFD 0x02 0x02 0x01 0x05 0xFD
            byte[] autoTransBytes = new byte[] { 0xFD, 0x02, 0x02, 0x01, 0x05, 0xFD, 0x00 };
            autoTransBytes.CopyTo(payload.AsSpan(19));

            var chat = new S2C_0x017_ChatStd(payload);

            Assert.True(chat.IsValid);
            Assert.True(chat.HasAutoTranslate());
        }

        [Fact]
        public void S2C_0x017_ChatStd_HandlesInvalidShortPayload()
        {
            byte[] shortPayload = new byte[10];
            var chat = new S2C_0x017_ChatStd(shortPayload);

            Assert.False(chat.IsValid);
            Assert.Equal(string.Empty, chat.GetSenderName());
            Assert.Equal(string.Empty, chat.GetMessage());
            Assert.False(chat.HasAutoTranslate());
        }

        [Fact]
        public void S2C_0x017_ChatStd_ReadsDataAsZoneOnlyForYellAndRanksOnlyForAssist()
        {
            byte[] payload = new byte[24];
            payload[0] = (byte)ChatMessageType.Yell;
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 0x0F02);
            var yell = new S2C_0x017_ChatStd(payload);
            Assert.Equal(0x0F02, yell.ZoneId);
            Assert.Equal(0, yell.MasteryRank);
            Assert.Equal(0, yell.MentorRank);

            payload[0] = (byte)ChatMessageType.JpAssist;
            var assist = new S2C_0x017_ChatStd(payload);
            Assert.Equal(0, assist.ZoneId);
            Assert.Equal(0x02, assist.MasteryRank);
            Assert.Equal(0x0F, assist.MentorRank);

            payload[0] = (byte)ChatMessageType.System1; // LSB fills Data with the zone for every kind
            var system = new S2C_0x017_ChatStd(payload);
            Assert.Equal(0, system.ZoneId);
            Assert.Equal(0, system.MasteryRank);
        }

        [Theory]
        [InlineData(0x11, ChatMessageType.StandardMessage17)]
        [InlineData(0x17, ChatMessageType.StandardMessage23)]
        [InlineData(0x18, ChatMessageType.SayCopy24)]
        [InlineData(0x19, ChatMessageType.SayCopy25)]
        [InlineData(0x20, ChatMessageType.StandardMessage32)]
        public void ChatMessageType_NamesTheXiPacketsKinds(byte kind, ChatMessageType expected)
        {
            Assert.Equal(expected, (ChatMessageType)kind);
            Assert.True(Enum.IsDefined(expected));
        }

        [Fact]
        public void S2C_0x017_ChatStd_ClampsTheMessageTo150BytesWithoutANullTerminator()
        {
            byte[] payload = new byte[19 + 200];
            payload[0] = (byte)ChatMessageType.Say;
            payload.AsSpan(19).Fill((byte)'a');
            var chat = new S2C_0x017_ChatStd(payload);
            Assert.Equal(150, chat.RawMessageSpan.Length);
            Assert.Equal(new string('a', 150), chat.GetMessage());
        }

        /// <summary>
        /// A retail S2C 0x017 (Windower packetviewer capture, 2025-02-10 22:11:09, Takagai): Unity kind 0x21 with
        /// Attr 0x08, no sender, the body naming UnityMess message 0x1EF. Retail printed it as
        /// "{Yoran-Oran} Our field researchers have sent a report-ethy from ?-? in Reisenjima. ...".
        /// </summary>
        [Fact]
        public void S2C_0x017_ChatStd_ReadsTheAttr08DatReferenceOfARetailCapture()
        {
            byte[] packet = Convert.FromHexString(
                "172643FD210800000000000000000000" +
                "0000000000000030612C303165662C30" +
                "303030303030612C3030303030303264" +
                "2C30303030303132332C303030303030" +
                "30322C30303030303030322C");
            Assert.Equal(76, packet.Length); // header size 0x13 words
            var chat = new S2C_0x017_ChatStd(packet.AsSpan(4));

            Assert.True(chat.IsValid);
            Assert.Equal(ChatMessageType.Unity, chat.Kind);
            Assert.True(chat.IsFormatted);
            Assert.False(chat.IsGm);
            Assert.Equal(string.Empty, chat.GetSenderName());
            Assert.True(chat.TryGetFormattedMessage(out var reference));
            Assert.Equal(ChatFormattedTable.UnityMess, reference.Table);
            Assert.Equal(0x1EF, reference.MessageId);
            Assert.Equal(new[] { 10, 0x2D, 291, 2, 2 }, reference.ToParamArray());
        }

        [Theory]
        [InlineData("01,1A2B,", ChatFormattedTable.EventMess, 0x1A2B, 0)]
        [InlineData("6,10,ff,", ChatFormattedTable.SystemMess, 0x10, 0xFF)]
        [InlineData("0a,01ef,00000003", ChatFormattedTable.UnityMess, 0x1EF, 3)]
        public void ChatFormattedMessage_ParsesTheHexValueList(string body, ChatFormattedTable table, int messageId, int param0)
        {
            Assert.True(ChatFormattedMessage.TryParse(Encoding.ASCII.GetBytes(body), out var reference));
            Assert.Equal(table, reference.Table);
            Assert.Equal(messageId, reference.MessageId);
            Assert.Equal(param0, reference.Param0);
            Assert.Equal(0, reference.Param4);
        }

        [Theory]
        [InlineData("")]
        [InlineData("hello")]
        [InlineData("01,")]
        [InlineData("01,zz,")]
        public void ChatFormattedMessage_RejectsBodiesWithoutATableAndMessage(string body)
        {
            Assert.False(ChatFormattedMessage.TryParse(Encoding.ASCII.GetBytes(body), out _));
        }

        [Fact]
        public void S2C_0x017_ChatStd_PlainTextIsNotAReference()
        {
            byte[] payload = new byte[40];
            payload[0] = (byte)ChatMessageType.System1;
            Encoding.ASCII.GetBytes("0a,01ef,").CopyTo(payload.AsSpan(19));
            var chat = new S2C_0x017_ChatStd(payload);
            Assert.False(chat.IsFormatted);
            Assert.False(chat.TryGetFormattedMessage(out _));
        }

        [Fact]
        public void ChatPacketModule_PassesTheAttr08ReferenceOn()
        {
            var dispatcher = new PacketDispatcher();
            var module = new ChatPacketModule((data, reliable) => Task.CompletedTask);
            module.Register(dispatcher);
            ChatMessage? received = null;
            module.ChatMessageReceived += msg => received = msg;

            byte[] payload = new byte[40];
            payload[0] = (byte)ChatMessageType.Unity;
            payload[1] = S2C_0x017_ChatStd.AttrFormatted;
            Encoding.ASCII.GetBytes("0a,01ef,0a,").CopyTo(payload.AsSpan(19));
            dispatcher.Dispatch(new PacketHeader(0x017, payload.Length + 4, 1), payload);

            Assert.NotNull(received);
            Assert.Equal(S2C_0x017_ChatStd.AttrFormatted, received.Attr);
            Assert.Equal(new ChatFormattedMessage(ChatFormattedTable.UnityMess, 0x1EF, 10, 0, 0, 0, 0), received.Formatted);
        }

        [Fact]
        public void S2C_0x009_SysMessage_DecodesValidPayload()
        {
            byte[] payload = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 0x01020304);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 42);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), 501);
            payload[8] = 0x10;

            byte[] paramBytes = Encoding.ASCII.GetBytes("Para0 100 Para1 200");
            paramBytes.CopyTo(payload.AsSpan(9));

            var sysMsg = new S2C_0x009_SysMessage(payload);

            Assert.True(sysMsg.IsValid);
            Assert.Equal(0x01020304u, sysMsg.UniqueNo);
            Assert.Equal(42, sysMsg.ActorIndex);
            Assert.Equal(501, sysMsg.MessageId);
            Assert.Equal(0x10, sysMsg.Attr);
            Assert.Equal("Para0 100 Para1 200", sysMsg.GetData());
        }

        [Fact]
        public void S2C_0x009_SysMessage_HandlesShortPayload()
        {
            byte[] shortPayload = new byte[5];
            var sysMsg = new S2C_0x009_SysMessage(shortPayload);

            Assert.False(sysMsg.IsValid);
            Assert.Equal(string.Empty, sysMsg.GetData());
        }

        [Fact]
        public void S2C_0x047_Translate_DecodesTranslation()
        {
            byte[] payload = new byte[132];
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), 777);
            payload[2] = (byte)TranslateLanguage.Japanese;
            payload[3] = (byte)TranslateLanguage.English;

            Encoding.ASCII.GetBytes("Arigatou").CopyTo(payload.AsSpan(4));
            Encoding.ASCII.GetBytes("Thank you").CopyTo(payload.AsSpan(68));

            var tr = new S2C_0x047_Translate(payload);

            Assert.True(tr.IsValid);
            Assert.Equal(777, tr.ItemNo);
            Assert.Equal(TranslateLanguage.Japanese, tr.FromIndex);
            Assert.Equal(TranslateLanguage.English, tr.ToIndex);
            Assert.Equal("Arigatou", tr.GetFromString());
            Assert.Equal("Thank you", tr.GetToString());
        }

        [Fact]
        public void S2C_0x0CC_LinkshellMessage_DecodesMotdAndPermissions()
        {
            byte[] payload = new byte[172];
            // Stat: 3, Attr: 2
            payload[0] = (byte)(3 | (2 << 4));

            // ReadLevel: 0, WriteLevel: 1, PubEditLevel: 2, Slot: LS2 (1)
            // bits 0..1 = 0, bits 2..3 = 1, bits 4..5 = 2, bits 6..7 = 1
            payload[1] = (byte)((0 & 0x03) | ((1 & 0x03) << 2) | ((2 & 0x03) << 4) | ((1 & 0x03) << 6));

            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 99); // SeqId

            Encoding.ASCII.GetBytes("Event tonight at 8 PM EST").CopyTo(payload.AsSpan(4));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(132, 4), 1700000000); // UpdateTime
            Encoding.ASCII.GetBytes("GuildMaster").CopyTo(payload.AsSpan(136));
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(152, 2), 1); // OpType (Post)
            Assert.True(LinkshellNameCodec.TryEncode("Dragonslayer", payload.AsSpan(156, 16)));

            var ls = new S2C_0x0CC_LinkshellMessage(payload);

            Assert.True(ls.IsValid);
            Assert.Equal(3, ls.Stat);
            Assert.Equal(2, ls.Attr);
            Assert.Equal(0, ls.ReadLevel);
            Assert.Equal(1, ls.WriteLevel);
            Assert.Equal(2, ls.PubEditLevel);
            Assert.Equal(LinkshellSlot.LS2, ls.Slot);
            Assert.Equal(99, ls.SequenceId);
            Assert.Equal("Event tonight at 8 PM EST", ls.GetMessage());
            Assert.Equal(1700000000u, ls.UpdateTime);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), ls.UpdateDateTime);
            Assert.Equal("GuildMaster", ls.GetModifier());
            Assert.Equal(1, ls.OpType);
            Assert.Equal("Dragonslayer", ls.GetLinkshellName());
        }

        [Fact]
        public void S2C_0x0CC_LinkshellMessage_DecodesRetailCapture()
        {
            // Retail /lsmes response captured with Windower (2026-09-28 23:05:04, UTC-7). The client printed
            // "[1]< GordianXI: Tarudrake > Hello (2026, Sep. 28 23:04:46)". Payload = packet minus the 4-byte header.
            byte[] packet = Convert.FromHexString(
                "CC58C200700600004865" + "6C6C6F" + new string('0', 2 * (0x88 - 13)) +
                "FE54BB6A546172756472616B650000000000000002000000" +
                "84F4842413B28FF00000000000000000");
            Assert.Equal(0xB0, packet.Length);

            var ls = new S2C_0x0CC_LinkshellMessage(packet.AsSpan(4));

            Assert.True(ls.IsValid);
            Assert.Equal(LinkshellSlot.LS1, ls.Slot);
            Assert.Equal("Hello", ls.GetMessage());
            Assert.Equal("Tarudrake", ls.GetModifier());
            Assert.Equal(2, ls.OpType);
            Assert.Equal(new DateTimeOffset(2026, 9, 29, 6, 4, 46, TimeSpan.Zero), ls.UpdateDateTime);
            Assert.Equal("GordianXI", ls.GetLinkshellName());
        }

        [Fact]
        public void LinkshellNameCodec_ReadsMsbFirstSixBitCharacters()
        {
            // "Kupo": K = 37, u = 21, p = 16, o = 15, then the all-ones terminator:
            // 100101 010101 010000 001111 111111 00
            byte[] encoded = { 0x95, 0x54, 0x0F, 0xFC };
            Assert.Equal("Kupo", LinkshellNameCodec.Decode(encoded));

            Span<byte> packed = stackalloc byte[4];
            Assert.True(LinkshellNameCodec.TryEncode("Kupo", packed));
            Assert.Equal(encoded, packed.ToArray());

            // 20 characters fill 120 of the 128 bits; digits and both cases survive.
            byte[] full = new byte[16];
            Assert.True(LinkshellNameCodec.TryEncode("Abcdefghij0123456789", full));
            Assert.Equal("Abcdefghij0123456789", LinkshellNameCodec.Decode(full));
            Assert.False(LinkshellNameCodec.TryEncode("Abcdefghij0123456789X", full));
        }

        [Theory]
        [InlineData("Gordbtest", "84F48409415353")] // the retail client's C2S 0x0C4 (local LSB, 2026-12-18, #1164)
        [InlineData("Ab", "6C2F")]
        public void LinkshellNameCodec_PadsToTheByteBoundary_AsRetail(string name, string packed)
        {
            byte[] field = new byte[15];
            Convert.FromHexString(packed).CopyTo(field, 0);
            Assert.Equal(name, LinkshellNameCodec.Decode(field));
            byte[] ours = new byte[15];
            Assert.True(LinkshellNameCodec.TryEncode(name, ours));
            Assert.Equal(field, ours);
        }

        [Fact]
        public void LinkshellNameCodec_RoundTripsEveryLength()
        {
            byte[] field = new byte[15];
            foreach (char last in "aV7Z9")
            {
                for (int length = 1; length <= LinkshellNameCodec.MaxLength; length++)
                {
                    string name = new string('V', length - 1) + last;
                    Assert.True(LinkshellNameCodec.TryEncode(name, field));
                    Assert.Equal(name, LinkshellNameCodec.Decode(field));
                }
            }
        }

        [Fact]
        public void C2S_0x0B5_ChatStd_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildChatStd(ChatSendKind.Party, "Ready to pull!", 1234);

            Assert.True(packet.Length >= 8);
            Assert.Equal(0, packet.Length % 4);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            ushort packetId = (ushort)(headerWord & 0x1FF);
            int words = headerWord >> 9;
            Assert.Equal(0x0B5, packetId);
            Assert.Equal(packet.Length / 4, words);

            ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2));
            Assert.Equal(1234, seq);

            Assert.Equal((byte)ChatSendKind.Party, packet[4]);
            Assert.Equal(0x00, packet[5]);

            string msg = Encoding.ASCII.GetString(packet.AsSpan(6, 14));
            Assert.Equal("Ready to pull!", msg);
        }

        [Fact]
        public void C2S_0x0B6_ChatTell_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildChatTell("Recipient", "Private whisper", 5678);

            Assert.True(packet.Length >= 24);
            Assert.Equal(0, packet.Length % 4);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            ushort packetId = (ushort)(headerWord & 0x1FF);
            Assert.Equal(0x0B6, packetId);

            ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2));
            Assert.Equal(5678, seq);

            Assert.Equal(0x03, packet[4]); // Mandatory 0x03 marker
            Assert.Equal(0x00, packet[5]);

            string name = Encoding.ASCII.GetString(packet.AsSpan(6, 9));
            Assert.Equal("Recipient", name);

            string msg = Encoding.ASCII.GetString(packet.AsSpan(21, 15));
            Assert.Equal("Private whisper", msg);
        }

        [Fact]
        public void C2S_0x0B7_AssistChannel_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildAssistChannel(AssistActionKind.GiveThumbsUp, "HelpfulPlayer", 42);

            Assert.Equal(24, packet.Length);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x0B7, headerWord & 0x1FF);
            Assert.Equal(6, headerWord >> 9); // 24 / 4 = 6 words

            Assert.Equal(42, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));
            Assert.Equal((byte)AssistActionKind.GiveThumbsUp, packet[4]);
            Assert.Equal(0x00, packet[5]);

            string name = Encoding.ASCII.GetString(packet.AsSpan(6, 13));
            Assert.Equal("HelpfulPlayer", name);

            Assert.Equal((byte)' ', packet[21]); // Single space per protocol
        }

        [Fact]
        public void C2S_0x02B_TranslateRequest_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildTranslateRequest(
                TranslateLanguage.English,
                TranslateLanguage.Japanese,
                "Good evening",
                77);

            Assert.True(packet.Length >= 12);
            Assert.Equal(0, packet.Length % 4);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x02B, headerWord & 0x1FF);
            Assert.Equal(packet.Length / 4, headerWord >> 9);

            Assert.Equal(77, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));
            Assert.Equal((byte)TranslateLanguage.English, packet[4]);
            Assert.Equal((byte)TranslateLanguage.Japanese, packet[5]);

            string term = Encoding.ASCII.GetString(packet.AsSpan(8, 12));
            Assert.Equal("Good evening", term);
        }

        [Fact]
        public void C2S_0x0E0_SetUserMsg_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildSetUserMsg(
                new SearchComment(new ChatText("Need EXP party, Level 75 WAR/NIN"), new ChatText(string.Empty), new ChatText("third")),
                SearchMessageType.EXPPartySeekParty,
                installTime: 123456,
                srvExCode: 1,
                cliExCode: 2,
                sequenceId: 101);

            Assert.Equal(152, packet.Length);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x0E0, headerWord & 0x1FF);
            Assert.Equal(38, headerWord >> 9); // 152 / 4 = 38 words

            Assert.Equal(101, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));

            // Each line padded with spaces to 40, three spaces after the last, then zeros (retail packet log, #1494).
            string msg = Encoding.ASCII.GetString(packet.AsSpan(4, 128));
            Assert.Equal("Need EXP party, Level 75 WAR/NIN".PadRight(80) + "third".PadRight(43) + "\0\0\0\0\0", msg);

            Assert.Equal(123456u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(132, 4)));
            Assert.Equal((byte)'W', packet[136]);
            Assert.Equal((byte)'I', packet[137]);
            Assert.Equal((byte)'N', packet[138]);
            Assert.Equal(8, packet[139]);
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(140, 4)));
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(144, 4)));
            Assert.Equal((uint)SearchMessageType.EXPPartySeekParty, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(148, 4)));
        }

        [Fact]
        public void C2S_0x0E1_GetLsMsg_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildGetLsMsg(LinkshellSlot.LS2, 202);

            Assert.Equal(144, packet.Length);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x0E1, headerWord & 0x1FF);
            Assert.Equal(36, headerWord >> 9); // 144 / 4 = 36 words

            Assert.Equal(202, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));
            Assert.Equal((byte)(1 << 6), packet[5]); // LS2 in bits 6..7
        }

        [Fact]
        public void C2S_0x0E2_SetLsMsg_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildSetLsMsg(LinkshellSlot.LS1, "New linkshell rule: be kind", 303);

            Assert.Equal(144, packet.Length);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x0E2, headerWord & 0x1FF);
            Assert.Equal(36, headerWord >> 9);

            Assert.Equal(303, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));
            Assert.Equal(0x40, packet[4]); // change-message flag
            Assert.Equal(0x00, packet[5]);

            string msg = Encoding.ASCII.GetString(packet.AsSpan(16, 27));
            Assert.Equal("New linkshell rule: be kind", msg);
        }

        [Fact]
        public void C2S_0x0E2_SetLsWriteLevel_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildSetLsWriteLevel(LinkshellSlot.LS1, LinkshellWriteLevel.Pearlsack, 304);

            Assert.Equal(144, packet.Length);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x0E2, headerWord & 0x1FF);
            Assert.Equal(36, headerWord >> 9);

            Assert.Equal(0x20, packet[4]); // change-access-level flag
            // LS1 (0 << 6) | Pearlsack (1 << 2) = 0x04
            Assert.Equal(0x04, packet[5]);
            Assert.All(packet.AsSpan(16).ToArray(), b => Assert.Equal(0, b));
        }

        [Fact]
        public void C2S_0x0E4_GetLsPriv_BuildsValidWirePacket()
        {
            byte[] packet = ChatOutboundPackets.BuildGetLsPriv(LinkshellSlot.LS1, 404);

            Assert.Equal(144, packet.Length);

            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x0E4, headerWord & 0x1FF);
            Assert.Equal(36, headerWord >> 9);

            Assert.Equal(404, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));
            Assert.Equal(0x00, packet[5]); // LS1 in bits 6..7
        }

        [Fact]
        public void ChatPacketModule_RegistersAndDispatchesInboundEvents()
        {
            var dispatcher = new PacketDispatcher();
            var module = new ChatPacketModule((data, reliable) => Task.CompletedTask);
            module.Register(dispatcher);

            ChatMessage? receivedChat = null;
            SystemMessage? receivedSys = null;
            TranslateMessage? receivedTrans = null;
            LinkshellMessage? receivedLs = null;

            module.ChatMessageReceived += (msg) => receivedChat = msg;
            module.SystemMessageReceived += (msg) => receivedSys = msg;
            module.TranslateReceived += (msg) => receivedTrans = msg;
            module.LinkshellMessageReceived += (msg) => receivedLs = msg;

            // 1. Dispatch 0x017
            byte[] chatPayload = new byte[35];
            chatPayload[0] = (byte)ChatMessageType.Tell;
            chatPayload[1] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(chatPayload.AsSpan(2, 2), 241);
            Encoding.ASCII.GetBytes("Sender").CopyTo(chatPayload.AsSpan(4));
            Encoding.ASCII.GetBytes("Testing!").CopyTo(chatPayload.AsSpan(19));

            dispatcher.Dispatch(new PacketHeader(0x017, chatPayload.Length + 4, 1), chatPayload);

            Assert.NotNull(receivedChat);
            Assert.Equal(ChatMessageType.Tell, receivedChat.Type);
            Assert.Equal("Sender", receivedChat.Sender);
            Assert.Equal("Testing!", receivedChat.Message);
            Assert.Equal(0, receivedChat.ZoneId); // Data is the zone only for Yell

            // 2. Dispatch 0x009
            byte[] sysPayload = new byte[25];
            BinaryPrimitives.WriteUInt32LittleEndian(sysPayload.AsSpan(0, 4), 9999);
            BinaryPrimitives.WriteUInt16LittleEndian(sysPayload.AsSpan(4, 2), 11);
            BinaryPrimitives.WriteUInt16LittleEndian(sysPayload.AsSpan(6, 2), 404);
            sysPayload[8] = 1;
            Encoding.ASCII.GetBytes("StringData").CopyTo(sysPayload.AsSpan(9));

            dispatcher.Dispatch(new PacketHeader(0x009, sysPayload.Length + 4, 2), sysPayload);

            Assert.NotNull(receivedSys);
            Assert.Equal(9999u, receivedSys.UniqueNo);
            Assert.Equal(11, receivedSys.ActorIndex);
            Assert.Equal(404, receivedSys.MessageId);
            Assert.Equal("StringData", receivedSys.Parameters);

            // 3. Dispatch 0x047
            byte[] trPayload = new byte[132];
            BinaryPrimitives.WriteUInt16LittleEndian(trPayload.AsSpan(0, 2), 55);
            trPayload[2] = (byte)TranslateLanguage.Japanese;
            trPayload[3] = (byte)TranslateLanguage.English;
            Encoding.ASCII.GetBytes("Hai").CopyTo(trPayload.AsSpan(4));
            Encoding.ASCII.GetBytes("Yes").CopyTo(trPayload.AsSpan(68));

            dispatcher.Dispatch(new PacketHeader(0x047, trPayload.Length + 4, 3), trPayload);

            Assert.NotNull(receivedTrans);
            Assert.Equal(55, receivedTrans.ItemNo);
            Assert.Equal("Hai", receivedTrans.SourcePhrase);
            Assert.Equal("Yes", receivedTrans.TranslatedPhrase);

            // 4. Dispatch 0x0CC
            byte[] lsPayload = new byte[172];
            lsPayload[0] = 0x11;
            lsPayload[1] = 0; // Slot LS1
            BinaryPrimitives.WriteUInt16LittleEndian(lsPayload.AsSpan(2, 2), 10);
            Encoding.ASCII.GetBytes("Welcome!").CopyTo(lsPayload.AsSpan(4));
            BinaryPrimitives.WriteUInt32LittleEndian(lsPayload.AsSpan(132, 4), 1600000000);
            Encoding.ASCII.GetBytes("Admin").CopyTo(lsPayload.AsSpan(136));
            Assert.True(LinkshellNameCodec.TryEncode("LSGroup", lsPayload.AsSpan(156, 16)));

            dispatcher.Dispatch(new PacketHeader(0x0CC, lsPayload.Length + 4, 4), lsPayload);

            Assert.NotNull(receivedLs);
            Assert.Equal(LinkshellSlot.LS1, receivedLs.Slot);
            Assert.Equal("Welcome!", receivedLs.Message);
            Assert.Equal("Admin", receivedLs.Modifier);
            Assert.Equal("LSGroup", receivedLs.LinkshellName);
        }

        [Fact]
        public async Task ChatPacketModule_TransmitsOutboundPacketsCorrectly()
        {
            ReadOnlyMemory<byte> lastSent = default;
            int sendCount = 0;

            var module = new ChatPacketModule((data, reliable) =>
            {
                lastSent = data;
                sendCount++;
                return Task.CompletedTask;
            });

            // 1. SendChatAsync
            await module.SendChatAsync(ChatSendKind.Shout, "Looking for tank!");
            Assert.Equal(1, sendCount);
            Assert.Equal(0x0B5, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 2. SendTellAsync
            await module.SendTellAsync("TargetGuy", "Can you tank?");
            Assert.Equal(2, sendCount);
            Assert.Equal(0x0B6, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 3. SendAssistActionAsync
            await module.SendAssistActionAsync(AssistActionKind.IssueWarning, "BadActor");
            Assert.Equal(3, sendCount);
            Assert.Equal(0x0B7, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 4. RequestTranslateAsync
            await module.RequestTranslateAsync(TranslateLanguage.English, TranslateLanguage.Japanese, "Help");
            Assert.Equal(4, sendCount);
            Assert.Equal(0x02B, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 5. SetSearchMessageAsync
            await module.SetSearchMessageAsync(new SearchComment(new ChatText("LFG")), SearchMessageType.EXPPartySeekParty);
            Assert.Equal(5, sendCount);
            Assert.Equal(0x0E0, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 6. RequestLinkshellMessageAsync
            await module.RequestLinkshellMessageAsync(LinkshellSlot.LS2);
            Assert.Equal(6, sendCount);
            Assert.Equal(0x0E1, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 7. SetLinkshellMessageAsync
            await module.SetLinkshellMessageAsync(LinkshellSlot.LS1, "Updated MOTD");
            Assert.Equal(7, sendCount);
            Assert.Equal(0x0E2, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);

            // 8. RequestLinkshellPrivilegesAsync
            await module.RequestLinkshellPrivilegesAsync(LinkshellSlot.LS1);
            Assert.Equal(8, sendCount);
            Assert.Equal(0x0E4, BinaryPrimitives.ReadUInt16LittleEndian(lastSent.Span.Slice(0, 2)) & 0x1FF);
        }

        [Fact]
        public void PacketParser_ExposesChatModuleAndDispatchesChatEvents()
        {
            var profile = new Gordian.Core.Config.SessionProfile();
            var parser = new PacketParser(profile, (data, prio) => Task.CompletedTask);

            Assert.NotNull(parser.ChatModule);

            ChatMessage? receivedChat = null;
            parser.ChatModule.ChatMessageReceived += (msg) => receivedChat = msg;

            // Direct-dispatch a 0x017 packet into parser's dispatcher
            byte[] chatPayload = new byte[35];
            chatPayload[0] = (byte)ChatMessageType.Linkshell;
            chatPayload[1] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(chatPayload.AsSpan(2, 2), 245);
            Encoding.ASCII.GetBytes("Linkmate").CopyTo(chatPayload.AsSpan(4));
            Encoding.ASCII.GetBytes("Good morning!").CopyTo(chatPayload.AsSpan(19));

            parser.Dispatcher.Dispatch(new PacketHeader(0x017, chatPayload.Length + 4, 1), chatPayload);

            Assert.NotNull(receivedChat);
            Assert.Equal(ChatMessageType.Linkshell, receivedChat.Type);
            Assert.Equal("Linkmate", receivedChat.Sender);
            Assert.Equal("Good morning!", receivedChat.Message);
            Assert.Equal(0, receivedChat.ZoneId);
        }
    }
}

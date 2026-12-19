// tests/Gordian.Engine.Tests/Ui/StockUiChatTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class StockUiChatTests
    {
        /// <summary>A font whose printable glyphs are all <paramref name="advance"/> pixels wide.</summary>
        private static UiFont FixedFont(short advance = 6)
        {
            var images = new List<UiImage>();
            for (int c = 0x20; c < 0x7F; c++)
            {
                images.Add(new UiImage
                {
                    Parts = new[]
                    {
                        new UiSpritePart
                        {
                            TopLeft = new UiPoint(0, 0), TopRight = new UiPoint(advance, 0),
                            BottomLeft = new UiPoint(0, 12), BottomRight = new UiPoint(advance, 12),
                        },
                    },
                });
            }
            return new UiFont(new UiElementGroup { Name = "fontshp", Images = images });
        }

        private static List<string> Texts(StockUiChatLog log, int window, int max = 100)
        {
            var lines = new List<ChatLogLine>();
            log.CopyVisible(window, max, lines);
            return lines.Select(l => l.Text).ToList();
        }

        [Fact]
        public void Log_ShowsNewestLinesAndScrollsBack()
        {
            var log = new StockUiChatLog();
            for (int i = 1; i <= 10; i++) log.Add(ChatLogChannel.Say, $"line {i}");

            Assert.Equal(new[] { "line 8", "line 9", "line 10" }, Texts(log, 1, 3));

            log.Scroll(1, 2);
            Assert.Equal(new[] { "line 6", "line 7", "line 8" }, Texts(log, 1, 3));

            // A scrolled-back window keeps its lines in view while new ones arrive.
            log.Add(ChatLogChannel.Say, "line 11");
            Assert.Equal(new[] { "line 6", "line 7", "line 8" }, Texts(log, 1, 3));

            log.Scroll(1, -100);
            Assert.Equal(0, log.ScrollOffset(1));
            Assert.Equal(new[] { "line 9", "line 10", "line 11" }, Texts(log, 1, 3));

            log.Scroll(1, 1000);
            Assert.Equal(new[] { "line 1" }, Texts(log, 1, 3));
        }

        [Fact]
        public void Log_SplitsChatIntoWindow2OnlyWithMultiWindow()
        {
            var log = new StockUiChatLog();
            log.Add(new ChatLogLine(ChatLogChannel.Say, "hello", new DateTime(2026, 9, 26, 12, 0, 0)));
            log.Add(new ChatLogLine(ChatLogChannel.Combat, "hit", new DateTime(2026, 9, 26, 12, 0, 1)));
            log.Add(new ChatLogLine(ChatLogChannel.Party, "party", new DateTime(2026, 9, 26, 12, 0, 2)));

            // One window: everything in arrival order, Window 2 empty.
            Assert.Equal(new[] { "hello", "hit", "party" }, Texts(log, 1));
            Assert.Empty(Texts(log, 2));

            // Split: a fresh character's chat goes to Window 2, everything else to Window 1 (retail, #1146).
            log.MultiWindow = true;
            Assert.Equal(new[] { "hit" }, Texts(log, 1));
            Assert.Equal(new[] { "hello", "party" }, Texts(log, 2));
        }

        [Fact]
        public void Log_KeepsItsCapacity()
        {
            var log = new StockUiChatLog();
            for (int i = 0; i < StockUiChatLog.Capacity + 50; i++) log.Add(ChatLogChannel.Say, i.ToString());
            Assert.Equal(StockUiChatLog.Capacity, log.Count(1));
            Assert.Equal("50", Texts(log, 1, StockUiChatLog.Capacity)[0]);
        }

        [Fact]
        public void Wrap_BreaksAtSpacesAndSplitsLongWords()
        {
            var font = FixedFont(6);
            // 10 characters fit in 60 px.
            Assert.Equal(new[] { "hello", "world" }, StockUiChatLog.Wrap(c => font.GetAdvance(c), "hello world", 60));
            Assert.Equal(new[] { "abcdefghij", "klm" }, StockUiChatLog.Wrap(c => font.GetAdvance(c), "abcdefghijklm", 60));
            Assert.Equal(new[] { "short" }, StockUiChatLog.Wrap(c => font.GetAdvance(c), "short", 60));
            Assert.Equal(new[] { "a b c d e", "f" }, StockUiChatLog.Wrap(c => font.GetAdvance(c), "a b c d e f", 60));
        }

        [Fact]
        public void Timestamps_FollowTheConfigOption()
        {
            var line = new ChatLogLine(ChatLogChannel.Say, "hi", new DateTime(2026, 9, 26, 7, 5, 9));
            Assert.Equal("hi", StockUiChatLog.WithTimestamp(line, 0));
            Assert.Equal("[07:05] hi", StockUiChatLog.WithTimestamp(line, 1));
            Assert.Equal("[07:05:09] hi", StockUiChatLog.WithTimestamp(line, 2));
        }

        [Fact]
        public void Input_TypesEditsAndSubmits()
        {
            var input = new StockUiChatInput();
            var sent = new List<(string, ChatInputMode)>();
            input.Submitted += (line, mode) => sent.Add((line, mode));

            input.InsertText("ignored while closed");
            Assert.False(input.HandleKey(GordianKey.A, InputModifiers.None));

            input.Open();
            input.InsertText("helo");
            input.HandleKey(GordianKey.Left, InputModifiers.None);
            input.InsertText("l");
            Assert.Equal("hello", input.Text);
            input.HandleKey(GordianKey.End, InputModifiers.None);
            input.HandleKey(GordianKey.Backspace, InputModifiers.None);
            input.HandleKey(GordianKey.Home, InputModifiers.None);
            input.HandleKey(GordianKey.Delete, InputModifiers.None);
            Assert.Equal("ell", input.Text);

            // Characters the stock font has no glyph for are dropped.
            input.InsertText("あ!");
            Assert.Equal("!ell", input.Text);

            Assert.True(input.HandleKey(GordianKey.Enter, InputModifiers.None));
            Assert.False(input.IsOpen);
            Assert.Equal(new[] { ("!ell", ChatInputMode.Say) }, sent);
        }

        /// <summary>
        /// #582 round 3: an event's number (a casket's combination) is typed into the chat line, digits only, and answers
        /// the event instead of being sent as chat or kept in the history.
        /// </summary>
        [Fact]
        public void Input_TakesAnEventNumber()
        {
            var input = new StockUiChatInput();
            var sent = new List<string>();
            input.Submitted += (line, _) => sent.Add(line);
            var answers = new List<int>();

            input.OpenNumber(2, answers.Add);
            Assert.True(input.IsOpen);
            Assert.True(input.IsNumberEntry);
            input.InsertText("4a2 7");
            Assert.Equal("42", input.Text);
            input.HandleKey(GordianKey.Up, InputModifiers.None); // no history recall
            Assert.Equal("42", input.Text);
            input.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.False(input.IsOpen);
            Assert.False(input.IsNumberEntry);
            Assert.Equal(new[] { 42 }, answers);
            Assert.Empty(sent);

            input.OpenNumber(2, answers.Add);
            input.HandleKey(GordianKey.Escape, InputModifiers.None);
            input.OpenNumber(2, answers.Add);
            input.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.Equal(new[] { 42, -1, 0 }, answers);

            // The next line is chat again, and the number never reached the history.
            input.Open();
            input.HandleKey(GordianKey.Up, InputModifiers.None);
            Assert.Equal(string.Empty, input.Text);
            input.InsertText("hi");
            input.HandleKey(GordianKey.Enter, InputModifiers.None);
            Assert.Equal(new[] { "hi" }, sent);
            Assert.Equal(3, answers.Count);
        }

        [Fact]
        public void Input_SwallowsTheOpeningSpaceAndLimitsLength()
        {
            var input = new StockUiChatInput();
            input.Open(" ");
            input.InsertText(" ");
            Assert.Equal(string.Empty, input.Text);
            input.InsertText(new string('x', StockUiChatInput.MaxLength + 10));
            Assert.Equal(StockUiChatInput.MaxLength, input.Text.Length);

            // Escape drops the line without sending it.
            bool sent = false;
            input.Submitted += (_, _) => sent = true;
            input.HandleKey(GordianKey.Escape, InputModifiers.None);
            Assert.False(input.IsOpen);
            Assert.False(sent);
        }

        [Fact]
        public void Input_RecallsHistory()
        {
            var input = new StockUiChatInput();
            foreach (var line in new[] { "one", "two" })
            {
                input.Open();
                input.InsertText(line);
                input.HandleKey(GordianKey.Enter, InputModifiers.None);
            }

            input.Open();
            input.HandleKey(GordianKey.Up, InputModifiers.None);
            Assert.Equal("two", input.Text);
            input.HandleKey(GordianKey.Up, InputModifiers.None);
            Assert.Equal("one", input.Text);
            input.HandleKey(GordianKey.Up, InputModifiers.None);
            Assert.Equal("one", input.Text);
            input.HandleKey(GordianKey.Down, InputModifiers.None);
            input.HandleKey(GordianKey.Down, InputModifiers.None);
            Assert.Equal(string.Empty, input.Text);
        }

        [Fact]
        public void Input_TypesKeySymbolsOnceWhateverThePlatformSends()
        {
            var input = new StockUiChatInput();
            input.Open();
            // Key symbol only (the handled key press suppressed the text input) ...
            input.InsertKeySymbol("h");
            input.InsertKeySymbol("i");
            // ... or key symbol followed by the platform's text input for the same key.
            input.InsertKeySymbol("!");
            input.InsertText("!");
            input.InsertKeySymbol("!");
            Assert.Equal("hi!!", input.Text);
        }

        [Fact]
        public void Chat_TheSlashKeyStartsTheLineWithASlash()
        {
            var chat = new StockUiChat();
            Assert.True(chat.TryOpen(GordianKey.OemSlash, InputModifiers.None, InputProfile.CreateCompact(), keySymbol: "/"));
            chat.Input.InsertText("/"); // the platform's text input, if it follows, is not typed twice
            chat.Input.InsertKeySymbol("p");
            Assert.Equal("/p", chat.Input.Text);
        }

        [Fact]
        public void Chat_OpensOnSpaceAndTheChatKeyButNeverOnEnter()
        {
            var chat = new StockUiChat();
            var profile = InputProfile.CreateCompact();

            Assert.False(chat.TryOpen(GordianKey.W, InputModifiers.None, profile));
            Assert.True(chat.TryOpen(GordianKey.OemSlash, InputModifiers.None, profile));
            Assert.True(chat.Input.IsOpen);
            chat.Input.Close();

            // Enter is Confirm in every layout (#673): it targets the closest thing, it does not open the line.
            Assert.False(chat.TryOpen(GordianKey.Enter, InputModifiers.None, profile));
            Assert.False(chat.TryOpen(GordianKey.NumPadEnter, InputModifiers.None, profile));
            Assert.False(chat.Input.IsOpen);
            Assert.True(chat.TryOpen(GordianKey.Space, InputModifiers.None, profile));
            chat.Input.Close();

            // Full layout: Space opens the line and is not typed into it.
            Assert.True(chat.TryOpen(GordianKey.Space, InputModifiers.None, InputProfile.CreateFullNumpad()));
            chat.Input.InsertText(" ");
            Assert.Equal(string.Empty, chat.Input.Text);
        }

        [Theory]
        [InlineData(ChatMessageType.Say, "Cybin : hello")]
        [InlineData(ChatMessageType.Shout, "Cybin : hello")]
        [InlineData(ChatMessageType.Tell, "Cybin>> hello")]
        [InlineData(ChatMessageType.Party, "(Cybin) hello")]
        [InlineData(ChatMessageType.Linkshell, "[1]<Cybin> hello")]
        [InlineData(ChatMessageType.Linkshell2, "[2]<Cybin> hello")]
        [InlineData(ChatMessageType.Unity, "{Cybin} hello")]
        [InlineData(ChatMessageType.Emotion, "Cybin hello")]
        public void FormatsIncomingLinesLikeRetail(ChatMessageType type, string expected)
        {
            Assert.Equal(expected, StockUiChat.FormatIncoming(type, "Cybin", "hello"));
        }

        /// <summary>#1418: a yell names the sender's area by its compact zone name, as retail's "Astrolabe[LowJeuno]: text".</summary>
        [Fact]
        public void FormatsYellWithTheArea()
        {
            Assert.Equal("Cybin[LowJeuno]: hello", StockUiChat.FormatIncoming(ChatMessageType.Yell, "Cybin", "hello", "LowJeuno"));
            Assert.Equal("Cybin : hello", StockUiChat.FormatIncoming(ChatMessageType.Yell, "Cybin", "hello"));
            Assert.Equal("Cybin[UpJeuno]: hi", StockUiChat.FormatOutgoing(ChatSendKind.Yell, "Cybin", "hi", "UpJeuno"));
            Assert.Equal("[1]<Cybin> hi", StockUiChat.FormatOutgoing(ChatSendKind.Linkshell1, "Cybin", "hi"));
        }

        /// <summary>#1418: an incoming yell takes the area from its zone id; your own from the zone you are in.</summary>
        [Fact]
        public async Task Chat_YellLinesNameTheArea()
        {
            var chat = new StockUiChat
            {
                CharacterName = () => "Gordian",
                CurrentZoneId = () => 235,
                ZoneCompactName = zone => zone switch { 245 => "LowJeuno", 235 => "BastokMark", _ => null },
                Execute = (_, _) => Task.FromResult(PlayerActionResult.Ok("sent")),
            };

            chat.OnChatMessage(new ChatMessage(ChatMessageType.Yell, "Cybin", "over here", 245, false, 0, 0, DateTime.UtcNow, false));
            await chat.SubmitAsync("/yell coming", ChatInputMode.Say);

            Assert.Equal(new[] { "Cybin[LowJeuno]: over here", "Gordian[BastokMark]: coming" }, Texts(chat.Log, 1));
        }

        /// <summary>
        /// #1418: <c>/l</c> or <c>/l2</c> with nothing in that slot echoes the line, then prints retail's refusal in the error
        /// colour, and sends nothing.
        /// </summary>
        [Theory]
        [InlineData("/l2 anyone?", ChatInputMode.Say, "[2]<Gordian> anyone?", ChatLogChannel.Linkshell2)]
        [InlineData("anyone?", ChatInputMode.Linkshell, "[1]<Gordian> anyone?", ChatLogChannel.Linkshell)]
        public async Task Chat_LinkshellLineWithNoShell_IsRefusedAfterTheEcho(string line, ChatInputMode mode, string echo, ChatLogChannel channel)
        {
            int sent = 0;
            var chat = new StockUiChat
            {
                CharacterName = () => "Gordian",
                HasLinkshell = slot => slot == 1 && mode != ChatInputMode.Linkshell,
                Execute = (_, _) => { sent++; return Task.FromResult(PlayerActionResult.Ok("sent")); },
            };

            await chat.SubmitAsync(line, mode);

            Assert.Equal(0, sent);
            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 100, lines);
            Assert.Equal(new[] { echo, StockUiChat.NoLinkshellText }, lines.Select(l => l.Text));
            Assert.Equal(channel, lines[0].Channel);
            Assert.Equal(ChatLogChannel.Error, lines[1].Channel);
        }

        /// <summary>#1418: the tell echo writes the name as retail does, however it was typed.</summary>
        [Theory]
        [InlineData("/t fathom hi")]
        [InlineData("/t FATHOM hi")]
        [InlineData("/tell fAtHoM hi")]
        public async Task Chat_TellEcho_CapitalisesTheName(string line)
        {
            var chat = new StockUiChat { Execute = (_, _) => Task.FromResult(PlayerActionResult.Ok("sent")) };

            await chat.SubmitAsync(line, ChatInputMode.Say);

            Assert.Equal(new[] { ">>Fathom : hi" }, Texts(chat.Log, 1));
            Assert.Equal("Fathom", chat.Input.TellTarget);
        }

        /// <summary>
        /// #1417: a linkshell message prints as retail's two lines, the shell and its poster, then the message indented two
        /// spaces with its posting time in local time.
        /// </summary>
        [Fact]
        public void LinkshellMessage_PrintsTheShellPosterAndTime()
        {
            var posted = new DateTimeOffset(new DateTime(2026, 12, 19, 12, 39, 22, DateTimeKind.Local));
            var msg = new LinkshellMessage(LinkshellSlot.LS1, "Survey message one", "Caliper", "Chatmodes", posted, 2, 0, 0, 2, DateTime.UtcNow);

            Assert.Equal(new[] { "[1]< Chatmodes: Caliper >", "  Survey message one (2026, Dec. 19 12:39:22)" },
                StockUiChat.LinkshellMessageLines(msg));
            Assert.Equal("[2]< Chatmodes: Caliper >", StockUiChat.LinkshellMessageLines(msg with { Slot = LinkshellSlot.LS2 })[0]);
            Assert.Empty(StockUiChat.LinkshellMessageLines(msg with { Message = "" }));
        }

        /// <summary>Your own <c>/em</c> line names you, as retail prints it ("Metronome looks around", 2026-12-10, #1019).</summary>
        [Fact]
        public void FormatsOwnEmoteLineWithTheName()
        {
            Assert.Equal("Cybin looks around", StockUiChat.FormatOutgoing(ChatSendKind.Emote, "Cybin", "looks around"));
        }

        private static ChatMessage Incoming(ChatMessageType type, string sender, string text, byte attr = 0,
            ChatFormattedMessage? formatted = null) =>
            new(type, sender, text, 0, false, 0, 0, DateTime.UtcNow, false, attr, formatted);

        /// <summary>
        /// Retail heads every kind 6 / 7 system message with a banner line (retail Windower log, Gemini 2026-10-03
        /// 17:09:09: "----== SystemMessage ==----" then "Key item 3 was given to Gemini."), the sender not shown.
        /// </summary>
        [Theory]
        [InlineData(ChatMessageType.System1)]
        [InlineData(ChatMessageType.System2)]
        public void Chat_HeadsSystemMessagesWithTheRetailBanner(ChatMessageType type)
        {
            var chat = new StockUiChat();
            chat.OnChatMessage(Incoming(type, "Gemini", "Key item 3 was given to Gemini."));
            chat.OnChatMessage(Incoming(type, "Gemini", "God Mode enabled."));
            Assert.Equal(new[]
            {
                "----== SystemMessage ==----", "Key item 3 was given to Gemini.",
                "----== SystemMessage ==----", "God Mode enabled.",
            }, Texts(chat.Log, 1));
        }

        /// <summary>Kind 29 ("Basic system messages": "Cybin now has learned 25 of 835 spells.") has no banner in retail.</summary>
        [Theory]
        [InlineData(ChatMessageType.System3)]
        [InlineData(ChatMessageType.StandardMessage17)]
        [InlineData(ChatMessageType.StandardMessage32)]
        [InlineData(ChatMessageType.Say)]
        public void Chat_PrintsOtherKindsWithoutTheBanner(ChatMessageType type)
        {
            var chat = new StockUiChat();
            chat.OnChatMessage(Incoming(type, string.Empty, "Cybin now has learned 25 of 835 spells."));
            Assert.Equal(new[] { "Cybin now has learned 25 of 835 spells." }, Texts(chat.Log, 1));
        }

        /// <summary>
        /// A GM command's reply (kind 29, <c>!pos</c>) takes the Basic system messages row; a kind 6 notice and its banner keep
        /// the server message violet (retail on local LSB, 2026-12-11, #1098).
        /// </summary>
        [Fact]
        public void Chat_DrawsKind29InTheBasicSystemRow_AndKind6InTheServerViolet()
        {
            var chat = new StockUiChat();
            chat.OnChatMessage(Incoming(ChatMessageType.System3, "Gemini", "Gemini: X -100.0000  Y 1.0000  Z -40.0000"));
            chat.OnChatMessage(Incoming(ChatMessageType.System1, "Gemini", "Key item 3 was given to Gemini."));
            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 100, lines);
            Assert.Equal(StockUiFontColorId.BasicSystem, lines[0].FontColor);
            Assert.Equal(new StockUiFontColorId?[] { null, null }, new[] { lines[1].FontColor, lines[2].FontColor });
            Assert.All(lines, l => Assert.Equal(ChatLogChannel.ServerMessage, l.Channel));
        }

        [Theory]
        [InlineData(ChatMessageType.SayCopy24)]
        [InlineData(ChatMessageType.SayCopy25)]
        public void Chat_PrintsTheSayCopiesAsSay(ChatMessageType type)
        {
            Assert.Equal(ChatLogChannel.Say, StockUiChat.ChannelOf(type));
            Assert.Equal("Cybin : hello", StockUiChat.FormatIncoming(type, "Cybin", "hello"));
        }

        [Fact]
        public void Chat_PrintsADatReferenceThroughTheResolver()
        {
            var reference = new ChatFormattedMessage(ChatFormattedTable.UnityMess, 0x1EF, 10, 0, 0, 0, 0);
            ChatMessage? asked = null;
            var chat = new StockUiChat
            {
                FormattedMessageResolver = msg =>
                {
                    asked = msg;
                    return new[] { "{Yoran-Oran} Our field researchers..." };
                },
            };
            chat.OnChatMessage(Incoming(ChatMessageType.Unity, string.Empty, "0a,01ef,0000000a,", S2C_0x017_ChatStd.AttrFormatted, reference));
            Assert.Equal(reference, asked?.Formatted);
            Assert.Equal(new[] { "{Yoran-Oran} Our field researchers..." }, Texts(chat.Log, 1));
        }

        /// <summary>A reference whose table is not read, or that cannot be parsed, is dropped: retail never prints the value list.</summary>
        [Fact]
        public void Chat_DropsADatReferenceItCannotFormat()
        {
            var chat = new StockUiChat { FormattedMessageResolver = _ => null };
            var reference = new ChatFormattedMessage(ChatFormattedTable.TrustMess, 5, 0, 0, 0, 0, 0);
            chat.OnChatMessage(Incoming(ChatMessageType.System1, string.Empty, "09,0005,", S2C_0x017_ChatStd.AttrFormatted, reference));
            chat.OnChatMessage(Incoming(ChatMessageType.Say, "Cybin", "garbage", S2C_0x017_ChatStd.AttrFormatted));
            Assert.Empty(Texts(chat.Log, 1));
        }

        [Fact]
        public void Chat_ShowsPartyAndTells_WhateverTheirFilterRows()
        {
            // Retail's Party and Tell rows cycle OFF / Hold, never ON (#24): nothing on the client hides them.
            var chat = new StockUiChat();
            chat.OnChatMessage(new ChatMessage(ChatMessageType.Party, "Cybin", "party", 0, false, 0, 0, DateTime.UtcNow, false));
            chat.OnChatMessage(new ChatMessage(ChatMessageType.Tell, "Cybin", "shown", 0, false, 0, 0, DateTime.UtcNow, false));
            Assert.Equal(2, Texts(chat.Log, 1).Count());
            Assert.Equal("Cybin>> shown", Texts(chat.Log, 1).Last());
            // A tell makes its sender the Tell mode's recipient.
            Assert.Equal("Cybin", chat.Input.TellTarget);
        }

        [Fact]
        public void Chat_HidesOthersLinesOnAnOnRow_ButNotYourOwn()
        {
            // ON means the filter is active: other people's lines on that channel are hidden; your own still print
            // (retail, Say ON, local LSB 2026-12-12). Rows that are OFF show everything.
            var settings = new StockUiSettings();
            settings.ApplyServer(false, false, 0,
                (uint)(ChatFilter1.Say | ChatFilter1.Shout | ChatFilter1.Emotes), (uint)(ChatFilter2.Yell | ChatFilter2.AssistE));
            var chat = new StockUiChat { CharacterName = () => "Gordian", Settings = () => settings };
            ChatMessage From(ChatMessageType type, string sender, string text) =>
                new(type, sender, text, 0, false, 0, 0, DateTime.UtcNow, false);

            chat.OnChatMessage(From(ChatMessageType.Say, "Cybin", "hidden say"));
            chat.OnChatMessage(From(ChatMessageType.Shout, "Cybin", "hidden shout"));
            chat.OnChatMessage(From(ChatMessageType.Yell, "Cybin", "hidden yell"));
            chat.OnChatMessage(From(ChatMessageType.Emotion, "Cybin", "hidden emote"));
            chat.OnChatMessage(From(ChatMessageType.NaAssist, "Cybin", "hidden assist"));
            chat.OnChatMessage(From(ChatMessageType.JpAssist, "Cybin", "assist j"));
            chat.OnChatMessage(From(ChatMessageType.Say, "gordian", "own say"));
            chat.OnChatMessage(From(ChatMessageType.Party, "Cybin", "party"));

            var texts = Texts(chat.Log, 1).ToList();
            Assert.DoesNotContain(texts, t => t.Contains("hidden"));
            Assert.Contains(texts, t => t.Contains("assist j"));
            Assert.Contains(texts, t => t.Contains("own say"));
            Assert.Contains(texts, t => t.Contains("party"));
        }

        [Theory]
        [InlineData(ChatLogChannel.Say, (uint)ChatFilter1.Say, 0u, true)]
        [InlineData(ChatLogChannel.Shout, (uint)ChatFilter1.Shout, 0u, true)]
        [InlineData(ChatLogChannel.Emote, (uint)ChatFilter1.Emotes, 0u, true)]
        [InlineData(ChatLogChannel.Yell, 0u, (uint)ChatFilter2.Yell, true)]
        [InlineData(ChatLogChannel.AssistJ, 0u, (uint)ChatFilter2.AssistJ, true)]
        [InlineData(ChatLogChannel.AssistE, 0u, (uint)ChatFilter2.AssistE, true)]
        [InlineData(ChatLogChannel.Say, 0u, 0u, false)]
        [InlineData(ChatLogChannel.Tell, 0xFFFFFFFFu, 0xFFFFFFFFu, false)]
        [InlineData(ChatLogChannel.Party, 0xFFFFFFFFu, 0xFFFFFFFFu, false)]
        [InlineData(ChatLogChannel.Linkshell, 0xFFFFFFFFu, 0xFFFFFFFFu, false)]
        public void HidesOthers_FollowsTheRowsServerBit(ChatLogChannel channel, uint filter1, uint filter2, bool hidden) =>
            Assert.Equal(hidden, StockUiConfigPages.HidesOthers(channel, filter1, filter2));

        [Fact]
        public async Task Chat_SendsThroughTheDispatcherAndEchoes()
        {
            var calls = new List<(string Line, ChatSendKind Kind)>();
            var chat = new StockUiChat
            {
                CharacterName = () => "Gordian",
                Execute = (line, kind) =>
                {
                    calls.Add((line, kind));
                    return Task.FromResult(line.StartsWith("/pos")
                        ? PlayerActionResult.Info("Position: 1, 2, 3")
                        : line.StartsWith("/bogus") ? PlayerActionResult.Warn("Unknown command.") : PlayerActionResult.Ok("sent"));
                },
            };

            await chat.SubmitAsync("hello", ChatInputMode.Party);
            await chat.SubmitAsync("/l hi all", ChatInputMode.Say);
            await chat.SubmitAsync("/t Cybin psst", ChatInputMode.Say);
            await chat.SubmitAsync("/pos", ChatInputMode.Say);
            await chat.SubmitAsync("/bogus", ChatInputMode.Say);
            await chat.SubmitAsync("again", ChatInputMode.Tell);
            await chat.SubmitAsync("/p", ChatInputMode.Say); // a channel command with no text sends nothing

            Assert.Equal(("hello", ChatSendKind.Party), calls[0]);
            Assert.Equal(("/tell Cybin again", ChatSendKind.Say), calls[5]);
            Assert.Equal(6, calls.Count);

            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 100, lines);
            Assert.Equal(new[]
            {
                "(Gordian) hello", "[1]<Gordian> hi all", ">>Cybin : psst", "Position: 1, 2, 3", "Unknown command.", ">>Cybin : again",
            }, lines.Select(l => l.Text));
            Assert.Equal(ChatLogChannel.Party, lines[0].Channel);
            Assert.Equal(ChatLogChannel.Notice, lines[3].Channel);
            Assert.Equal(ChatLogChannel.Error, lines[4].Channel);
        }

        /// <summary>#1349: the blacklist edit answers take the Basic system messages row (retail's pale yellow); the list keeps white.</summary>
        [Fact]
        public async Task Chat_BlacklistAnswers_TakeTheBasicSystemRow()
        {
            var chat = new StockUiChat
            {
                Execute = (line, _) => Task.FromResult(line.Contains("add")
                    ? PlayerActionResult.SystemLine(PlayerActionService.BlacklistAddedText, ChatCommandResultKind.Blacklist)
                    : PlayerActionResult.Info("Your blacklist is empty.", ChatCommandResultKind.Blacklist)),
            };

            await chat.SubmitAsync("/blacklist add Zed", ChatInputMode.Say);
            await chat.SubmitAsync("/blacklist list", ChatInputMode.Say);

            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 100, lines);
            Assert.Equal(new[] { PlayerActionService.BlacklistAddedText, "Your blacklist is empty." }, lines.Select(l => l.Text));
            Assert.Equal(StockUiFontColorId.BasicSystem, lines[0].FontColor);
            Assert.Null(lines[1].FontColor);
        }

        /// <summary>
        /// #1358: "Equipment changed.", the /jobmasterdisp line and /sea's result take the Basic system messages row, as retail
        /// draws them; /itemsearch and /autotarget replies keep white.
        /// </summary>
        [Fact]
        public async Task Chat_EquipJobMasterAndSearchLines_TakeTheBasicSystemRow()
        {
            var chat = new StockUiChat
            {
                Execute = (line, _) => Task.FromResult(line switch
                {
                    _ when line.StartsWith("/equip") => PlayerActionResult.SystemLine("Equipment changed.", ChatCommandResultKind.Equip),
                    _ when line.StartsWith("/jobmasterdisp") => PlayerActionResult.SystemLine("Job mastery display (★) is disabled.", ChatCommandResultKind.JobMasterDisplay),
                    _ when line.StartsWith("/sea") => PlayerActionResult.Info("Search result: 4 people found in all known areas.", ChatCommandResultKind.PlayerSearch),
                    _ => PlayerActionResult.Info("'Bronze Cap' is in: Inventory (1).", ChatCommandResultKind.ItemSearch),
                }),
            };

            await chat.SubmitAsync("/equip head \"Bronze Cap\"", ChatInputMode.Say);
            await chat.SubmitAsync("/jobmasterdisp", ChatInputMode.Say);
            await chat.SubmitAsync("/sea all", ChatInputMode.Say);
            await chat.SubmitAsync("/itemsearch Bronze Cap", ChatInputMode.Say);

            var lines = new List<ChatLogLine>();
            chat.Log.CopyVisible(1, 100, lines);
            Assert.Equal(4, lines.Count);
            Assert.All(lines, l => Assert.Equal(ChatLogChannel.System, l.Channel));
            Assert.Equal(new StockUiFontColorId?[] { StockUiFontColorId.BasicSystem, StockUiFontColorId.BasicSystem, StockUiFontColorId.BasicSystem, null },
                lines.Select(l => l.FontColor));
        }

        /// <summary>
        /// #1015: a command the client refuses itself echoes the line as typed, then retail's "...A command error occurred.",
        /// both in white system text; a command that prints nothing adds no line.
        /// </summary>
        [Fact]
        public async Task Chat_CommandError_EchoesTheLineAndTheError()
        {
            var chat = new StockUiChat
            {
                Execute = (line, _) => Task.FromResult(line.StartsWith("/check")
                    ? PlayerActionResult.CommandError(ChatCommandResultKind.Check)
                    : PlayerActionResult.Ok(string.Empty, ChatCommandResultKind.ToggleLockOn)),
            };

            await chat.SubmitAsync("/lockon", ChatInputMode.Say);
            await chat.SubmitAsync("/check", ChatInputMode.Say);

            var lines = GetLines(chat.Log);
            Assert.Equal(new[] { ">> /check", "...A command error occurred." }, lines.Select(l => l.Text));
            Assert.All(lines, l => Assert.Equal(ChatLogChannel.System, l.Channel));
        }

        /// <summary>
        /// #1064: the echo carries the line's placeholders filled in, as retail's <c>&gt;&gt; /t Needle</c> for <c>/t &lt;r&gt;</c>,
        /// and a line retail does nothing with (an unknown command) prints nothing.
        /// </summary>
        [Fact]
        public async Task Chat_CommandError_EchoesTheLineWithItsPlaceholdersFilledIn()
        {
            var chat = new StockUiChat
            {
                ExpandTokens = line => line.Replace("<r>", "Needle", StringComparison.Ordinal),
                Execute = (line, _) => Task.FromResult(line.StartsWith("/t ")
                    ? PlayerActionResult.CommandError()
                    : PlayerActionResult.Warn(string.Empty, ChatCommandResultKind.Unrecognized)),
            };

            await chat.SubmitAsync("/foo", ChatInputMode.Say);
            await chat.SubmitAsync("/t <r>", ChatInputMode.Say);

            Assert.Equal(new[] { ">> /t Needle", "...A command error occurred." }, GetLines(chat.Log).Select(l => l.Text));
        }

        /// <summary>#1064: retail's "Spelling of name is incorrect." comes before the echo of <c>/pcmd leader</c> with no name.</summary>
        [Fact]
        public async Task Chat_CommandError_PrintsItsPrefaceFirst()
        {
            var chat = new StockUiChat
            {
                Execute = (_, _) => Task.FromResult(PlayerActionResult.CommandError(preface: PlayerActionResult.NameMisspeltText)),
            };

            await chat.SubmitAsync("/pcmd leader", ChatInputMode.Say);

            var lines = GetLines(chat.Log);
            Assert.Equal(new[] { "Spelling of name is incorrect.", ">> /pcmd leader", "...A command error occurred." }, lines.Select(l => l.Text));
            Assert.All(lines, l => Assert.Equal(ChatLogChannel.System, l.Channel));
        }

        /// <summary>
        /// #1063: a line retail's client prints after a command (<c>PlayerActionResult.SystemLine</c>) is system text in the
        /// Basic system messages row (#1358), not GordianXI's notice colour.
        /// </summary>
        [Fact]
        public async Task Chat_RetailsOwnCommandLine_IsSystemText()
        {
            var chat = new StockUiChat
            {
                Execute = (_, _) => Task.FromResult(PlayerActionResult.SystemLine("Equipment removed.", ChatCommandResultKind.Equip)),
            };

            await chat.SubmitAsync("/equip head", ChatInputMode.Say);

            var line = Assert.Single(GetLines(chat.Log));
            Assert.Equal("Equipment removed.", line.Text);
            Assert.Equal(ChatLogChannel.System, line.Channel);
            Assert.Equal(StockUiFontColorId.BasicSystem, line.FontColor);
        }

        /// <summary>#1173: <c>/clock</c>'s three lines print in the echo yellow, as retail's do (local LSB, 2026-12-13).</summary>
        [Fact]
        public async Task Chat_Clock_PrintsInTheEchoColour()
        {
            var chat = new StockUiChat
            {
                Execute = (_, _) => Task.FromResult(PlayerActionResult.Info("Vana'diel: a\n  moon\nEarth: b", ChatCommandResultKind.Clock)),
            };

            await chat.SubmitAsync("/clock", ChatInputMode.Say);

            var lines = GetLines(chat.Log);
            Assert.Equal(3, lines.Count);
            Assert.All(lines, l => Assert.Equal(ChatLogChannel.Echo, l.Channel));
        }

        /// <summary>#1077: the invitee's line is retail's, with no /join hint.</summary>
        [Fact]
        public void InviteLine_IsRetailsWithoutAHint()
            => Assert.Equal("Gauge invites you to join a party.", StockUiChat.InviteLine("Gauge"));

        [Fact]
        public async Task Chat_TellModeNeedsARecipient()
        {
            int calls = 0;
            var chat = new StockUiChat { Execute = (_, _) => { calls++; return Task.FromResult(PlayerActionResult.Ok("sent")); } };
            await chat.SubmitAsync("hello?", ChatInputMode.Tell);
            Assert.Equal(0, calls);
            Assert.Equal(ChatLogChannel.Error, Assert.Single(GetLines(chat.Log)).Channel);
        }

        [Fact]
        public void Chat_PageKeysScrollTheLogWhileTyping()
        {
            var chat = new StockUiChat { PageSize = _ => 4 };
            for (int i = 0; i < 20; i++) chat.Log.Add(ChatLogChannel.Say, i.ToString());
            chat.Input.Open();
            chat.Input.HandleKey(GordianKey.PageUp, InputModifiers.None);
            Assert.Equal(3, chat.Log.ScrollOffset(1));
            chat.Input.HandleKey(GordianKey.PageDown, InputModifiers.None);
            Assert.Equal(0, chat.Log.ScrollOffset(1));

            // Closing the line returns the log to the newest lines.
            chat.Input.HandleKey(GordianKey.PageUp, InputModifiers.None);
            chat.Input.HandleKey(GordianKey.Escape, InputModifiers.None);
            Assert.Equal(0, chat.Log.ScrollOffset(1));
        }

        [Fact]
        public async Task Chat_ChatModeCommandSetsTheDefaultMode()
        {
            var calls = new List<(string Line, ChatSendKind Kind)>();
            var chat = new StockUiChat
            {
                CharacterName = () => "Gordian",
                Execute = (line, kind) => { calls.Add((line, kind)); return Task.FromResult(PlayerActionResult.Ok("sent")); },
            };

            await chat.SubmitAsync("/chatmode party", ChatInputMode.Say);
            Assert.Equal(ChatInputMode.Party, chat.Input.Mode);
            await chat.SubmitAsync("/cm tell Cybin", ChatInputMode.Party);
            Assert.Equal(ChatInputMode.Tell, chat.Input.Mode);
            Assert.Equal("Cybin", chat.Input.TellTarget);
            await chat.SubmitAsync("/cm", ChatInputMode.Tell);
            Assert.Equal("Current chat mode: Tell (Cybin).", GetLines(chat.Log)[^1].Text);
            Assert.Empty(calls); // handled by the chat itself

            // Shout lasts one line.
            await chat.SubmitAsync("/cm shout", chat.Input.Mode);
            await chat.SubmitAsync("anyone?", chat.Input.Mode);
            Assert.Equal(("anyone?", ChatSendKind.Shout), calls[0]);
            Assert.Equal(ChatInputMode.Say, chat.Input.Mode);
        }

        [Fact]
        public void Chat_KeypadPlusSelectsTheLogThenTheStatusIcons()
        {
            var ids = new List<ushort>();
            var chat = new StockUiChat { StatusIds = () => ids };
            for (int i = 0; i < 20; i++) chat.Log.Add(ChatLogChannel.Say, i.ToString());

            // Retail: the first press selects the log (both windows), the next ends it without status effects.
            chat.SetMultiWindow(true);
            chat.CycleLogWindow();
            Assert.True(chat.IsLogSelected);
            Assert.Equal(1, chat.SelectedLogWindow);
            chat.CycleLogWindow();
            Assert.False(chat.IsSelecting);

            // Releasing the log returns it to the newest lines.
            chat.CycleLogWindow();
            chat.Log.Scroll(1, 5);
            chat.ReleaseLogWindow();
            Assert.False(chat.IsLogSelected);
            Assert.Equal(0, chat.Log.ScrollOffset(1));
        }

        [Fact]
        public void Chat_KeypadPlusThenSelectsTheStatusIcons_AndConfirmCancelsOne()
        {
            var ids = new List<ushort> { 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50 };
            var cancelled = new List<ushort>();
            var chat = new StockUiChat { StatusIds = () => ids, CancelStatus = cancelled.Add };

            chat.CycleLogWindow();                     // the log
            Assert.True(chat.IsLogSelected);
            Assert.Equal(-1, chat.SelectedStatusIcon);
            chat.CycleLogWindow();                     // second press: the status icons
            Assert.False(chat.IsLogSelected);
            Assert.Equal(0, chat.SelectedStatusIcon);
            Assert.True(chat.IsSelecting);

            chat.MoveStatusSelection(-1, 0);           // left from the first wraps to the last
            Assert.Equal(10, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(1, 0);
            Assert.Equal(0, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(0, 1);            // down a row of nine
            Assert.Equal(9, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(0, 1);            // no third row: wraps to the top
            Assert.Equal(0, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(0, -1);           // and up from the top to the bottom row
            Assert.Equal(9, chat.SelectedStatusIcon);

            Assert.Equal((ushort)49, chat.ConfirmStatusSelection());
            Assert.Equal(new ushort[] { 49 }, cancelled);
            ids.RemoveAt(9);
            ids.RemoveAt(9);                           // the selected icon and the last wore off: the cursor takes the new last
            Assert.Equal(8, chat.SelectedStatusIcon);
            ids.Add(51);                               // and stays there when another icon comes
            Assert.Equal(8, chat.SelectedStatusIcon);

            chat.CycleLogWindow();                     // after the icons: none
            Assert.False(chat.IsSelecting);

            chat.CycleLogWindow();
            chat.CycleLogWindow();                     // retail opens on the slot it left, not the first icon
            Assert.Equal(8, chat.SelectedStatusIcon);
            chat.ReleaseLogWindow();                   // Cancel ends the selection
            Assert.False(chat.IsSelecting);
        }

        /// <summary>
        /// Retail's keys over two rows (#952, the maintainer's check 2026-12-08, 15 icons): Right runs on from the end of row 1
        /// into row 2 and wraps from the last icon to the first; Down from a column past the end of the short row goes to its
        /// last icon.
        /// </summary>
        [Fact]
        public void StatusSelection_DownPastTheShortRow_GoesToItsLastIcon()
        {
            var ids = new List<ushort>();
            for (ushort id = 32; id < 47; id++) ids.Add(id);   // 15 icons: nine, then six
            var chat = new StockUiChat { StatusIds = () => ids };
            chat.CycleLogWindow();
            chat.CycleLogWindow();

            for (int i = 0; i < 8; i++) chat.MoveStatusSelection(1, 0);
            Assert.Equal(8, chat.SelectedStatusIcon);  // the end of row 1
            chat.MoveStatusSelection(1, 0);
            Assert.Equal(9, chat.SelectedStatusIcon);  // runs on into row 2
            chat.MoveStatusSelection(-1, 0);
            chat.MoveStatusSelection(0, 1);            // column 8, past row 2's six: its last icon
            Assert.Equal(14, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(0, 1);            // wraps to the top row, same column
            Assert.Equal(5, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(0, -1);           // up from the top row: the bottom one
            Assert.Equal(14, chat.SelectedStatusIcon);
            chat.MoveStatusSelection(1, 0);            // the last icon wraps to the first
            Assert.Equal(0, chat.SelectedStatusIcon);
        }

        /// <summary>
        /// Confirm cancels only what the status data marks as cancellable (#952: Shell went at once, Slow did nothing), and the
        /// help bar shows the selected icon's name, capitalised as retail's ("Weight"), and its effect line.
        /// </summary>
        [Fact]
        public void StatusSelection_ConfirmCancelsOnlyCancellableEffects_AndShowsTheirHelp()
        {
            var ids = new List<ushort> { 41, 12 };
            var cancelled = new List<ushort>();
            var chat = new StockUiChat
            {
                StatusIds = () => ids,
                CancelStatus = cancelled.Add,
                StatusName = id => id == 41 ? "Shell" : "weight",
                StatusInfo = id => id == 41
                    ? new StatusInfo("Magic defense is enhanced.", true)
                    : new StatusInfo("Increased gravity is slowing down your movement.", false),
            };
            Assert.Null(chat.SelectedStatusHelp);
            chat.CycleLogWindow();
            chat.CycleLogWindow();

            var info = chat.StatusInfo;
            chat.StatusInfo = null;                         // no status data yet: the name alone
            Assert.Equal(new StockUiStatusHelp("Shell", ""), chat.SelectedStatusHelp);
            chat.StatusInfo = info;                         // the data arriving replaces it
            Assert.Equal(new StockUiStatusHelp("Shell", "Magic defense is enhanced."), chat.SelectedStatusHelp);
            chat.MoveStatusSelection(1, 0);
            Assert.Equal(new StockUiStatusHelp("Weight", "Increased gravity is slowing down your movement."), chat.SelectedStatusHelp);
            Assert.Null(chat.ConfirmStatusSelection());   // detrimental: nothing
            Assert.Empty(cancelled);
            chat.MoveStatusSelection(1, 0);
            Assert.Equal((ushort)41, chat.ConfirmStatusSelection());
            Assert.Equal(new ushort[] { 41 }, cancelled);
            Assert.Equal(0, chat.SelectedStatusIcon);       // the cursor keeps its slot: the next icon once Shell is gone
            ids.RemoveAt(0);
            Assert.Equal(new StockUiStatusHelp("Weight", "Increased gravity is slowing down your movement."), chat.SelectedStatusHelp);
        }

        /// <summary>
        /// The mouse inside the selection (#952, retail with either Mouse Control type): hover moves the cursor, a left click on
        /// an icon confirms it and a right click ends the selection; outside it the icons take nothing.
        /// </summary>
        [Fact]
        public void StatusSelection_MouseHoversConfirmsAndCancels_OnlyWhileSelected()
        {
            var ids = new List<ushort> { 33, 40, 41, 42 };
            var cancelled = new List<ushort>();
            var chat = new StockUiChat
            {
                StatusIds = () => ids,
                CancelStatus = cancelled.Add,
                StatusInfo = _ => new StatusInfo("Buff.", true),
                StatusIconAt = (x, _) => x >= 0 && x < 104 ? (int)(x / 26) : -1,
            };

            chat.OnStatusMouseMove(60, 0);               // not selected: nothing
            Assert.False(chat.OnStatusMouseDown(MouseButton.Left, 60, 0));
            Assert.False(chat.OnStatusMouseDown(MouseButton.Right, 60, 0));
            Assert.Empty(cancelled);

            chat.CycleLogWindow();
            chat.CycleLogWindow();
            chat.OnStatusMouseMove(60, 0);               // hover the third icon
            Assert.Equal(2, chat.SelectedStatusIcon);
            chat.OnStatusMouseMove(500, 0);              // off the icons: the cursor stays
            Assert.Equal(2, chat.SelectedStatusIcon);
            Assert.False(chat.OnStatusMouseDown(MouseButton.Left, 500, 0));  // a left click off the icons goes to the game

            Assert.True(chat.OnStatusMouseDown(MouseButton.Left, 60, 0));    // left click: confirm (Shell goes)
            Assert.Equal(new ushort[] { 41 }, cancelled);
            Assert.True(chat.OnStatusMouseUp(MouseButton.Left));
            Assert.False(chat.OnStatusMouseUp(MouseButton.Left));

            Assert.True(chat.OnStatusMouseDown(MouseButton.Right, 500, 0));  // right click: the selection ends
            Assert.False(chat.IsSelecting);
            Assert.True(chat.OnStatusMouseUp(MouseButton.Right));
        }

        [Fact]
        public void Chat_ConfirmOnTheSelectedLogOpensTheFullLog_WithTabsPerChatType()
        {
            var chat = new StockUiChat();
            chat.Log.Add(ChatLogChannel.Say, "say 1");
            chat.Log.Add(ChatLogChannel.Tell, "tell 1");
            chat.Log.Add(new ChatLogLine(ChatLogChannel.Combat, "hit", DateTime.Now));
            chat.Log.Add(ChatLogChannel.Yell, "yell 1");
            for (int i = 0; i < 30; i++) chat.Log.Add(ChatLogChannel.Say, $"say {i + 2}");

            chat.OpenFullLog();                        // only from the selected log
            Assert.False(chat.FullLogOpen);
            chat.CycleLogWindow();
            chat.OpenFullLog();
            Assert.True(chat.FullLogOpen);
            Assert.Equal(StockUiLogTab.Window1, chat.FullLogTab);
            var lines = new List<ChatLogLine>();
            Assert.Equal(34, chat.Log.CopyTab(StockUiLogTab.Window1, 0, 100, lines)); // one window: everything

            chat.CycleLogWindow();                     // keypad + / Y: the next tab; no Window 2 with one window (#1083)
            Assert.Equal(StockUiLogTab.Say, chat.FullLogTab);
            Assert.Equal(31, chat.Log.CopyTab(StockUiLogTab.Say, 0, 100, lines));
            Assert.All(lines, l => Assert.Equal(ChatLogChannel.Say, l.Channel));
            chat.ScrollFullLog(5);
            Assert.Equal(5, chat.FullLogScroll);
            chat.Log.CopyTab(StockUiLogTab.Say, chat.FullLogScroll, 3, lines);
            Assert.Equal(new[] { "say 24", "say 25", "say 26" }, lines.Select(l => l.Text));
            chat.ScrollFullLog(1000);
            Assert.Equal(30, chat.FullLogScroll);      // clamped to the tab's history
            chat.ScrollFullLog(-1000);
            Assert.Equal(0, chat.FullLogScroll);

            Assert.Equal(1, chat.Log.CopyTab(StockUiLogTab.Tell, 0, 100, lines));
            Assert.Equal(1, chat.Log.CopyTab(StockUiLogTab.Shout, 0, 100, lines));   // Shout keeps Yell
            for (int i = 0; i < 9; i++) chat.CycleLogWindow();
            Assert.Equal(StockUiLogTab.Window1, chat.FullLogTab);                     // the tabs wrap

            chat.SetMultiWindow(true);                 // split: Window 2 is the second tab
            chat.CycleLogWindow();
            Assert.Equal(StockUiLogTab.Window2, chat.FullLogTab);
            chat.SetMultiWindow(false);                // unsplit on Window 2: back to Window 1
            Assert.Equal(StockUiLogTab.Window1, chat.FullLogTab);

            chat.CloseFullLog();                       // Cancel: back to the selected log
            Assert.False(chat.FullLogOpen);
            Assert.True(chat.IsLogSelected);
        }

        [Fact]
        public void FullLog_TheChatLinesPageKeysScrollIt()
        {
            // Space opens the chat line over the full-screen log (#780): Page Up / Page Down in the line scroll the full
            // log a page, not the log windows hidden under it.
            var chat = new StockUiChat { FullLogPageLines = 11 };
            for (int i = 0; i < 40; i++) chat.Log.Add(ChatLogChannel.Say, $"say {i}");
            chat.CycleLogWindow();
            chat.OpenFullLog();
            chat.Input.Open();

            chat.Input.HandleKey(GordianKey.PageUp, InputModifiers.None);
            Assert.Equal(10, chat.FullLogScroll);
            chat.Input.HandleKey(GordianKey.PageDown, InputModifiers.None);
            Assert.Equal(0, chat.FullLogScroll);
            Assert.True(chat.Input.IsOpen);

            // Without the full log the same keys scroll Window 1, as before.
            chat.Input.Close();
            chat.CloseFullLog();
            chat.ReleaseLogWindow();
            chat.Input.Open();
            chat.Input.HandleKey(GordianKey.PageUp, InputModifiers.None);
            Assert.Equal(0, chat.FullLogScroll);
            Assert.True(chat.Log.ScrollOffset(1) > 0);
        }

        [Fact]
        public void Log_KeepsALongBoundedHistoryPerChatTab()
        {
            var log = new StockUiChatLog();
            for (int i = 0; i < StockUiChatLog.HistoryCapacity + 10; i++) log.Add(ChatLogChannel.Party, i.ToString());
            var lines = new List<ChatLogLine>();
            Assert.Equal(StockUiChatLog.HistoryCapacity, log.CopyTab(StockUiLogTab.Party, 0, 1, lines));
            Assert.Equal((StockUiChatLog.HistoryCapacity + 9).ToString(), lines[0].Text);
            Assert.Equal(StockUiChatLog.Capacity, log.Count(1));
        }

        [Fact]
        public void SavedProfilesMoveTheDPadToTheTargetCursor()
        {
            var old = InputProfile.CreateCompact();
            old.Bindings.Remove(InputAction.TargetCursorLeft);
            old.Bindings.Remove(InputAction.TargetCursorRight);
            old.Bind(InputAction.TargetPrevious, new InputChord(GamepadButton.DPadLeft));
            old.Bind(InputAction.TargetNearest, new InputChord(GamepadButton.DPadRight));

            var loaded = InputProfile.FromJson(old.SaveToJson());
            Assert.True(loaded.TryGetAction(new InputChord(GamepadButton.DPadLeft), out var left));
            Assert.Equal(InputAction.TargetCursorLeft, left);
            Assert.True(loaded.TryGetAction(new InputChord(GamepadButton.DPadRight), out var right));
            Assert.Equal(InputAction.TargetCursorRight, right);
            Assert.True(loaded.TryGetAction(new InputChord(GordianKey.Tab), out var tab));
            Assert.Equal(InputAction.TargetNearest, tab);
        }

        [Fact]
        public void SavedProfilesKeepKeyboardKeys_WhileControllerCompatibilityRemains()
        {
            var old = InputProfile.CreateFullNumpad();
            old.Bindings.Remove(InputAction.CycleLogWindow);
            old.Bind(InputAction.TargetNearest, new InputChord(GordianKey.NumPadAdd));
            old.Bind(InputAction.ToggleAutorun, new InputChord(GamepadButton.Y));

            var loaded = InputProfile.FromJson(old.SaveToJson());
            Assert.True(loaded.TryGetAction(new InputChord(GordianKey.NumPadAdd), out var key));
            Assert.Equal(InputAction.TargetNearest, key);
            Assert.True(loaded.TryGetAction(new InputChord(GamepadButton.Y), out var pad));
            Assert.Equal(InputAction.CycleLogWindow, pad);
        }

        [Fact]
        public void Router_ParsesUnityAndAssistChannels()
        {
            Assert.Equal(ChatSendKind.Unity, ChatCommandRouter.Parse("/u hi").SpeechKind);
            Assert.Equal(ChatSendKind.AssistJ, ChatCommandRouter.Parse("/assistj hi").SpeechKind);
            Assert.Equal(ChatSendKind.AssistE, ChatCommandRouter.Parse("/assiste hi").SpeechKind);
        }

        private static List<ChatLogLine> GetLines(StockUiChatLog log)
        {
            var lines = new List<ChatLogLine>();
            log.CopyVisible(1, 100, lines);
            return lines;
        }
        /// <summary>
        /// #1115: a chat mode picked in the list opens an empty line in it; Shout too, which lasts until a line is sent, not
        /// past Escape (retail on local LSB, 2026-12-13).
        /// </summary>
        [Fact]
        public async Task OpenInputInMode_OpensAnEmptyLineInThatMode_ShoutUntilALineIsSent()
        {
            var chat = new StockUiChat { Execute = (_, _) => Task.FromResult(PlayerActionResult.Ok("sent")) };
            chat.Input.TellTarget = "Cybin";
            chat.OpenInputInMode(ChatInputMode.Tell);
            Assert.True(chat.Input.IsOpen);
            Assert.Equal(ChatInputMode.Tell, chat.Input.Mode);
            Assert.Equal(string.Empty, chat.Input.Text);
            chat.Input.Cancel();

            chat.OpenInputInMode(ChatInputMode.Say);
            Assert.Equal(ChatInputMode.Say, chat.Input.Mode);
            chat.Input.Cancel();

            chat.OpenInputInMode(ChatInputMode.Shout);
            Assert.True(chat.Input.IsOpen);
            Assert.Equal(string.Empty, chat.Input.Text);
            Assert.Equal(ChatInputMode.Shout, chat.Input.TabMode);
            chat.Input.Cancel();
            Assert.Equal(ChatInputMode.Shout, chat.Input.Mode);

            await chat.SubmitAsync("hello", ChatInputMode.Shout);
            Assert.Equal(ChatInputMode.Say, chat.Input.Mode);
        }

        /// <summary>
        /// #1066 and #1115: the command menu's Chat types "/tell name ", which shows a Tell tab as a typed "/tell " does; the
        /// default chat mode stays, and erasing back past "/tell " drops the tab (the maintainer's retail recording, 2026-12-14).
        /// </summary>
        [Fact]
        public void OpenTell_TypesTheTellUnderATellTab()
        {
            var chat = new StockUiChat();
            chat.Input.SetMode(ChatInputMode.Party);
            chat.OpenTell("Bevel");
            Assert.True(chat.Input.IsOpen);
            Assert.Equal("/tell Bevel ", chat.Input.Text);
            Assert.Equal(ChatInputMode.Party, chat.Input.Mode);
            Assert.Equal(ChatInputMode.Tell, chat.Input.TabMode);

            for (int i = 0; i < 7; i++) chat.Input.HandleKey(GordianKey.Backspace, InputModifiers.None);
            Assert.Equal("/tell", chat.Input.Text);
            Assert.Null(chat.Input.TabMode);
            for (int i = 0; i < 5; i++) chat.Input.HandleKey(GordianKey.Backspace, InputModifiers.None);
            Assert.Equal(ChatInputMode.Party, chat.Input.TabMode);
            chat.Input.Cancel();

            chat.Input.Open();
            Assert.Equal(ChatInputMode.Party, chat.Input.TabMode);
        }

        /// <summary>
        /// #1115: an empty or plain-text line shows the default mode's tab; a slash line shows one only while it starts with
        /// a chat-mode command and its space (the maintainer's retail recording on local LSB, 2026-12-14).
        /// </summary>
        [Theory]
        [InlineData("", ChatInputMode.Say)]
        [InlineData("hello", ChatInputMode.Say)]
        [InlineData(" /p test", ChatInputMode.Say)]
        [InlineData("/s ", ChatInputMode.Say)]
        [InlineData("/p test", ChatInputMode.Party)]
        [InlineData("/P test", ChatInputMode.Party)]
        [InlineData("/sh ", ChatInputMode.Shout)]
        [InlineData("/tell Bevel hi", ChatInputMode.Tell)]
        [InlineData("/t Bevel hi", ChatInputMode.Tell)]
        [InlineData("/l2 hi", ChatInputMode.Linkshell2)]
        [InlineData("/l ", ChatInputMode.Linkshell)]
        [InlineData("/linkshell ", ChatInputMode.Linkshell)]
        [InlineData("/linkshell2 ", ChatInputMode.Linkshell2)]
        [InlineData("/u ", ChatInputMode.Unity)]
        [InlineData("/unity ", ChatInputMode.Unity)]
        [InlineData("/assistj ", ChatInputMode.AssistJ)]
        [InlineData("/assiste ", ChatInputMode.AssistE)]
        [InlineData("/l1 ", null)]
        [InlineData("/linkshell1 ", null)]
        [InlineData("/l", null)]
        [InlineData("/u", null)]
        [InlineData("/t", null)]
        [InlineData("/assistj", null)]
        [InlineData("/", null)]
        [InlineData("/s", null)]
        [InlineData("/tell", null)]
        [InlineData("/echo hi", null)]
        [InlineData("/clock", null)]
        public void TypedLine_TabFollowsItsChatModeCommand(string text, ChatInputMode? expected)
        {
            var chat = new StockUiChat();
            chat.Input.Open();
            chat.Input.InsertText(text);
            Assert.Equal(expected, chat.Input.TabMode);
        }

        /// <summary>#1115: "/sh " then its space erased shows no tab again (retail).</summary>
        [Fact]
        public void ErasingTheCommandsSpace_DropsTheTab()
        {
            var chat = new StockUiChat();
            chat.Input.Open();
            chat.Input.InsertText("/sh ");
            Assert.Equal(ChatInputMode.Shout, chat.Input.TabMode);
            chat.Input.HandleKey(GordianKey.Backspace, InputModifiers.None);
            Assert.Null(chat.Input.TabMode);
        }
    }
}

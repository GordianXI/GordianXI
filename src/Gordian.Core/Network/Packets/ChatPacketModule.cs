// src/Gordian.Core/Network/Packets/ChatPacketModule.cs
// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server)
// and Atom0s XiPackets research (https://github.com/atom0s/XiPackets).

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;

namespace Gordian.Core.Network.Packets
{
    #region Chat Models

    /// <summary>
    /// Represents an immutable decoded in-game chat message. <see cref="ZoneId"/> is set only for Yell and the ranks
    /// only for the assist channels. <see cref="Formatted"/> is set when the packet's <c>Attr</c> 0x08 makes the
    /// message a DAT message reference (<see cref="Message"/> then holds the raw value list, which retail never shows).
    /// <see cref="Phrases"/> are the auto-translate phrases of <see cref="Message"/> (each span covers "{label}" with its
    /// braces, with the phrase's key), so the log can tell them from typed braces (#650); null when there are none.
    /// </summary>
    public sealed record ChatMessage(
        ChatMessageType Type,
        string Sender,
        string Message,
        ushort ZoneId,
        bool IsGm,
        byte MasteryRank,
        byte MentorRank,
        DateTime Timestamp,
        bool HasAutoTranslate,
        byte Attr = 0,
        ChatFormattedMessage? Formatted = null,
        IReadOnlyList<ChatPhraseSpan>? Phrases = null);

    /// <summary>
    /// Represents an immutable decoded general-purpose system message.
    /// </summary>
    public sealed record SystemMessage(
        uint UniqueNo,
        ushort ActorIndex,
        ushort MessageId,
        byte Attr,
        string Parameters,
        DateTime Timestamp)
    {
        /// <summary>The <see cref="Parameters"/> parsed into their keyed values, as the retail client reads them.</summary>
        public SystemMessageParameters ParsedParameters => SystemMessageParameters.Parse(Parameters);

        /// <summary>True for a player's message (<c>Attr</c> 0x10), which the blacklist can filter.</summary>
        public bool IsBlacklistable => (Attr & S2C_0x009_SysMessage.AttrBlacklistable) != 0;
    }

    /// <summary>
    /// Represents an immutable decoded auto-translate response.
    /// </summary>
    public sealed record TranslateMessage(
        ushort ItemNo,
        TranslateLanguage FromLanguage,
        TranslateLanguage ToLanguage,
        string SourcePhrase,
        string TranslatedPhrase,
        DateTime Timestamp);

    /// <summary>
    /// Represents an immutable decoded linkshell message or status update.
    /// </summary>
    public sealed record LinkshellMessage(
        LinkshellSlot Slot,
        string Message,
        string Modifier,
        string LinkshellName,
        DateTimeOffset UpdateDateTime,
        byte ReadLevel,
        byte WriteLevel,
        byte PubEditLevel,
        ushort OpType,
        DateTime Timestamp);

    #endregion

    /// <summary>
    /// Coordinates communication and chat packets:
    /// Inbound decoders (0x017, 0x009, 0x047, 0x0CC) and
    /// outbound builders (0x0B5, 0x0B6, 0x0B7, 0x02B, 0x0E0, 0x0E1, 0x0E2, 0x0E4).
    /// </summary>
    public sealed class ChatPacketModule
    {
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;
        private readonly Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? _logPacketCallback;
        private ushort _sequenceNumber;

        public Gordian.Core.Resources.AutoTranslateCatalog AutoTranslate { get; set; } = Gordian.Core.Resources.AutoTranslateCatalog.Empty;

        public bool LogOutboundOnRoute { get; set; } = true;

        /// <summary>
        /// Tells whether a player (by server id) is on the blacklist. S2C 0x009 messages flagged <c>Attr</c> 0x10 from a
        /// blacklisted sender are dropped, as the retail client does (XiPackets 0x0009).
        /// </summary>
        public Func<uint, bool>? IsBlacklisted { get; set; }

        /// <summary>
        /// Tells whether a player of this name is on the blacklist. S2C 0x017 chat from a blacklisted sender is dropped,
        /// every kind (say, shout, yell, tell, party, linkshell, emote text), as the retail client does (retail on local
        /// LSB, 2026-12-18, #1416).
        /// </summary>
        public Func<string, bool>? IsSenderBlacklisted { get; set; }

        public event Action<ChatMessage>? ChatMessageReceived;
        public event Action<SystemMessage>? SystemMessageReceived;
        public event Action<TranslateMessage>? TranslateReceived;
        public event Action<LinkshellMessage>? LinkshellMessageReceived;

        /// <summary>
        /// The server message, rebuilt from its S2C 0x04D fragments (asked for with <see cref="RequestServerMessageAsync"/>
        /// at login and by <c>/servmes</c>). Not raised for an empty message.
        /// </summary>
        public event Action<string>? ServerMessageReceived;

        private readonly ServerMessageAssembler _serverMessage = new();

        public ChatPacketModule(
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback,
            Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? logPacketCallback = null)
        {
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));
            _logPacketCallback = logPacketCallback;
        }

        public void Register(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);
            dispatcher.Register(S2C_0x017_ChatStd.PacketId, HandleChatStd);
            dispatcher.Register(S2C_0x009_SysMessage.PacketId, HandleSysMessage);
            dispatcher.Register(S2C_0x047_Translate.PacketId, HandleTranslate);
            dispatcher.Register(S2C_0x0CC_LinkshellMessage.PacketId, HandleLinkshellMessage);
            dispatcher.Register(S2C_0x04D_Fragments.PacketId, HandleFragments);
        }

        private void HandleFragments(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var fragment = new S2C_0x04D_Fragments(payload);
            if (!fragment.IsValid) return;

            if (fragment.Kind != FragmentsKind.ServerMessage)
            {
                // Ranking boards (event opcode 0xB3) are not run by the event VM yet: decoded and logged only.
                GordianLog.Debug(LogCategories.Chat, $"[FRAGMENTS] Kind={fragment.Kind}, Command=0x{fragment.Command:X2}, Result={fragment.Result}, Board={fragment.Value2}, Offset={fragment.Offset}, Size={fragment.DataSize}/{fragment.SizeTotal}");
                return;
            }

            switch (_serverMessage.Add(in fragment, out string? message))
            {
                case ServerMessageFragmentResult.Complete:
                    GordianLog.Info(LogCategories.Chat, $"[SERVMES] Server message ({message?.Length ?? 0} characters).");
                    if (!string.IsNullOrEmpty(message)) ServerMessageReceived?.Invoke(message);
                    break;
                case ServerMessageFragmentResult.NeedMore:
                    // Ask for the next fragment where this one ended.
                    _ = SendFragmentsRequestAsync(_serverMessage.NextOffset, _serverMessage.Timestamp, _serverMessage.SizeTotal);
                    break;
            }
        }

        /// <summary>
        /// Asks the server for its server message (C2S 0x04B kind 1, English): what retail does at login and for
        /// <c>/servmes</c>. The answer arrives as <see cref="ServerMessageReceived"/>.
        /// </summary>
        public Task RequestServerMessageAsync()
        {
            _serverMessage.Reset();
            return SendFragmentsRequestAsync(0, 0, 0);
        }

        private async Task SendFragmentsRequestAsync(int offset, int timestamp, int sizeTotal)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = FragmentsOutboundPackets.BuildServerMessageRequest(offset, timestamp, sizeTotal, sequenceId: seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x04B, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        private void HandleChatStd(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var chat = new S2C_0x017_ChatStd(payload);
            if (!chat.IsValid) return;

            string sender = chat.GetSenderName();
            if (sender.Length > 0 && IsSenderBlacklisted?.Invoke(sender) == true)
            {
                GordianLog.Debug(LogCategories.Chat, $"[{chat.Kind}] Dropped a line from blacklisted {sender}");
                return;
            }

            ChatFormattedMessage? formatted = null;
            if (chat.IsFormatted)
            {
                if (chat.TryGetFormattedMessage(out var reference)) formatted = reference;
                else GordianLog.Warn(LogCategories.Chat, $"[{chat.Kind}] Attr 0x08 message with an unreadable body: '{chat.GetMessage()}'");
            }

            List<ChatPhraseSpan>? phrases = chat.IsFormatted ? null : new List<ChatPhraseSpan>();
            var model = new ChatMessage(
                Type: chat.Kind,
                Sender: sender,
                Message: chat.IsFormatted ? chat.GetMessage() : ChatText.Decode(chat.RawMessageSpan, AutoTranslate, phrases),
                ZoneId: chat.ZoneId,
                IsGm: chat.IsGm,
                MasteryRank: chat.MasteryRank,
                MentorRank: chat.MentorRank,
                Timestamp: DateTime.UtcNow,
                HasAutoTranslate: chat.HasAutoTranslate(),
                Attr: chat.Attr,
                Formatted: formatted,
                Phrases: phrases is { Count: > 0 } ? phrases : null
            );

            GordianLog.Debug(LogCategories.Chat, formatted is { } f
                ? $"[{model.Type}] {model.Sender}: DAT message {f.Table} #{f.MessageId} ({f.Param0}, {f.Param1}, {f.Param2}, {f.Param3}, {f.Param4})"
                : $"[{model.Type}] {model.Sender}: {model.Message}");
            ChatMessageReceived?.Invoke(model);
        }

        private void HandleSysMessage(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var msg = new S2C_0x009_SysMessage(payload);
            if (!msg.IsValid) return;

            if (msg.IsBlacklistable && IsBlacklisted?.Invoke(msg.UniqueNo) == true)
            {
                GordianLog.Debug(LogCategories.Chat, $"[SYS_MSG] Dropped message {msg.MessageId} from blacklisted 0x{msg.UniqueNo:X8}");
                return;
            }

            var model = new SystemMessage(
                UniqueNo: msg.UniqueNo,
                ActorIndex: msg.ActorIndex,
                MessageId: msg.MessageId,
                Attr: msg.Attr,
                Parameters: msg.GetData(),
                Timestamp: DateTime.UtcNow
            );

            GordianLog.Debug(LogCategories.Chat, $"[SYS_MSG] Id={model.MessageId}, Target=0x{model.UniqueNo:X8}, Params='{model.Parameters}'");
            SystemMessageReceived?.Invoke(model);
        }

        private void HandleTranslate(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var tr = new S2C_0x047_Translate(payload);
            if (!tr.IsValid) return;

            var model = new TranslateMessage(
                ItemNo: tr.ItemNo,
                FromLanguage: tr.FromIndex,
                ToLanguage: tr.ToIndex,
                SourcePhrase: tr.GetFromString(),
                TranslatedPhrase: tr.GetToString(),
                Timestamp: DateTime.UtcNow
            );

            GordianLog.Debug(LogCategories.Chat, $"[TRANSLATE] {model.SourcePhrase} -> {model.TranslatedPhrase} (Item={model.ItemNo})");
            TranslateReceived?.Invoke(model);
        }

        private void HandleLinkshellMessage(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var ls = new S2C_0x0CC_LinkshellMessage(payload);
            if (!ls.IsValid) return;

            var model = new LinkshellMessage(
                Slot: ls.Slot,
                Message: ls.GetMessage(),
                Modifier: ls.GetModifier(),
                LinkshellName: ls.GetLinkshellName(),
                UpdateDateTime: ls.UpdateDateTime,
                ReadLevel: ls.ReadLevel,
                WriteLevel: ls.WriteLevel,
                PubEditLevel: ls.PubEditLevel,
                OpType: ls.OpType,
                Timestamp: DateTime.UtcNow
            );

            GordianLog.Debug(LogCategories.Chat, $"[LS_MSG] Slot={model.Slot}, Name={model.LinkshellName}, Modifier={model.Modifier}: {model.Message}");
            LinkshellMessageReceived?.Invoke(model);
        }

        public Task SendChatAsync(ChatSendKind kind, string message) => SendChatAsync(kind, new ChatText(message));

        public async Task SendChatAsync(ChatSendKind kind, ChatText message)
        {
            ArgumentNullException.ThrowIfNull(message);
            ushort seq = ++_sequenceNumber;
            Span<byte> buffer = stackalloc byte[256];
            int size = ChatOutboundPackets.BuildChatStd(buffer, kind, message, seq);
            byte[] packet = buffer[..size].ToArray();

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0B5, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public Task SendTellAsync(string recipient, string message) => SendTellAsync(recipient, new ChatText(message));

        public async Task SendTellAsync(string recipient, ChatText message)
        {
            ArgumentNullException.ThrowIfNull(recipient);
            ArgumentNullException.ThrowIfNull(message);
            ushort seq = ++_sequenceNumber;
            Span<byte> buffer = stackalloc byte[256];
            int size = ChatOutboundPackets.BuildChatTell(buffer, recipient, message, seq);
            byte[] packet = buffer[..size].ToArray();

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0B6, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task SendAssistActionAsync(AssistActionKind kind, string targetPlayer)
        {
            ArgumentNullException.ThrowIfNull(targetPlayer);
            ushort seq = ++_sequenceNumber;
            byte[] packet = ChatOutboundPackets.BuildAssistChannel(kind, targetPlayer, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0B7, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task RequestTranslateAsync(TranslateLanguage fromLang, TranslateLanguage toLang, string term)
        {
            ArgumentNullException.ThrowIfNull(term);
            ushort seq = ++_sequenceNumber;
            byte[] packet = ChatOutboundPackets.BuildTranslateRequest(fromLang, toLang, term, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x02B, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        /// <summary>The search comment set this session, whichever type it was set under (one comment for all, as retail); empty after a login.</summary>
        public SearchComment SearchComment { get; private set; } = SearchComment.Empty;

        /// <summary>The type <see cref="SearchComment"/> was last set under.</summary>
        private SearchMessageType _searchCommentType = SearchMessageType.Default;

        /// <summary>The game install's time (Unix seconds) that C2S 0x0E0 reports: <see cref="Gordian.Core.Config.ClientInstallTime"/>, set at launch.</summary>
        public uint InstallTime { get; set; }

        /// <summary>The account's expansions as the lobby reported them (S2C 0x05), which C2S 0x0E0 repeats; set at launch.</summary>
        public uint ServerExpansions { get; set; }

        /// <summary>Sets the search comment and sends it (C2S 0x0E0).</summary>
        public Task SetSearchMessageAsync(SearchComment comment, SearchMessageType type)
        {
            ArgumentNullException.ThrowIfNull(comment);
            SearchComment = comment;
            _searchCommentType = type;
            return SendSearchMessageAsync();
        }

        /// <summary>
        /// Sends the session's search comment (C2S 0x0E0). Retail sends it on every zone-in too, zeros and type 0 when none was
        /// set (retail client on local LSB, 2026-12-21, #1494).
        /// </summary>
        public async Task SendSearchMessageAsync()
        {
            ushort seq = ++_sequenceNumber;
            GordianLog.Info(LogCategories.Chat, $"Sent C2S 0x0E0 search comment: type=0x{(byte)_searchCommentType:X2} empty={SearchComment.IsEmpty}.");
            byte[] packet = ChatOutboundPackets.BuildSetUserMsg(SearchComment, _searchCommentType, InstallTime, ServerExpansions,
                Lobby.LobbyClientPackets.ExpansionMask, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0E0, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task RequestLinkshellMessageAsync(LinkshellSlot slot)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = ChatOutboundPackets.BuildGetLsMsg(slot, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0E1, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task SetLinkshellMessageAsync(LinkshellSlot slot, string message)
        {
            ArgumentNullException.ThrowIfNull(message);
            ushort seq = ++_sequenceNumber;
            byte[] packet = ChatOutboundPackets.BuildSetLsMsg(slot, message, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0E2, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task SetLinkshellWriteLevelAsync(LinkshellSlot slot, LinkshellWriteLevel writeLevel)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = ChatOutboundPackets.BuildSetLsWriteLevel(slot, writeLevel, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0E2, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }

        public async Task RequestLinkshellPrivilegesAsync(LinkshellSlot slot)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = ChatOutboundPackets.BuildGetLsPriv(slot, seq);

            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x0E4, seq, packet);
            }

            await _sendChunkCallback(packet, true).ConfigureAwait(false);
        }
    }
}

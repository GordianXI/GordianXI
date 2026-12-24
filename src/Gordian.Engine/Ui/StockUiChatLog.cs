// src/Gordian.Engine/Ui/StockUiChatLog.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// What a log line is, which picks its colour and the log window it goes to.
    /// </summary>
    public enum ChatLogChannel : byte
    {
        Say,
        Shout,
        Yell,
        Tell,
        Party,
        Linkshell,
        Linkshell2,
        Unity,
        AssistJ,
        AssistE,
        Emote,
        /// <summary>Standard system messages (message ids resolved by <c>StandardMessages</c>).</summary>
        System,

        /// <summary>System text the server sends as chat (0x017 system types: welcome and server notices).</summary>
        ServerMessage,

        Combat,

        /// <summary>Client messages: command results, menu notices.</summary>
        Notice,

        /// <summary>Client errors and warnings (unknown command, no tell recipient...).</summary>
        Error,

        /// <summary>
        /// Event and NPC dialog lines: the zone dialog table's text (retail chat modes 150/151), with the speaker's name or
        /// without it (0x036 / 0x02A with the no-name flag: "Home point set!", "Obtained key item: ...").
        /// </summary>
        Dialog,

        /// <summary>
        /// Retail's pale yellow client lines, the timestamps' colour: <c>/echo</c> and <c>/recast</c> replies (maintainer
        /// retail capture 2026-10-13, #362), and NPC shop and guild purchases and sales (#1016).
        /// </summary>
        Echo,
    }

    /// <summary>
    /// The tabs of the full-screen log (opened with Confirm while the log is selected; retail capture 2026-10-04), in
    /// retail's order. Keypad + / gamepad Y cycles them.
    /// </summary>
    public enum StockUiLogTab
    {
        Window1,
        Window2,
        Say,
        Tell,
        Party,
        Linkshell,
        Linkshell2,
        AssistE,
        AssistJ,
        Unity,
        Shout,
    }

    /// <summary>
    /// The message types of the config menu's Log page (each window's list turns each on or off when the log is
    /// split), named after their rows in the config row table (ROM/165/74): the chat rows 36-47 and 196, For Self
    /// 48-53, For Others 54-59 and System 60-62. Values are bit positions of <see cref="StockUiSettingKey.LogWindow1Types"/>
    /// and <see cref="StockUiSettingKey.LogWindow2Types"/>, except <see cref="Unlisted"/>.
    /// </summary>
    public enum ChatLogType : byte
    {
        Say,
        Shout,
        Yell,
        Tell,
        Party,
        Linkshell,
        Linkshell2,
        AssistJ,
        AssistE,
        Unity,
        Emote,
        /// <summary>Messages ("Message").</summary>
        Message,
        NpcConversation,

        /// <summary>HP/MP you recover.</summary>
        SelfRecover,
        /// <summary>HP/MP you lose.</summary>
        SelfLose,
        SelfBeneficial,
        SelfDetrimental,
        /// <summary>Effects you resist.</summary>
        SelfResist,
        /// <summary>Actions you evade.</summary>
        SelfEvade,

        OthersRecover,
        OthersLose,
        OthersBeneficial,
        OthersDetrimental,
        OthersResist,
        OthersEvade,

        StandardBattle,
        CallsForHelp,
        BasicSystem,

        /// <summary>
        /// No row on the Log page, so no bit in the two lists: Window 1 always shows it. Retail's zone messages in chat modes
        /// 0xA1 and 0 (Port Bastok, local LSB, 2026-12-24, #1523: they stayed there with every Window 1 row off).
        /// </summary>
        Unlisted,
    }

    /// <summary>What a run of a log line draws (#633, #650).</summary>
    public enum ChatLogRunKind : byte
    {
        /// <summary>Text in the run's colour (the line's when it has none).</summary>
        Text,

        /// <summary>
        /// An auto-translate phrase's opening marker: one placeholder character ('{') in the text, drawn as the green
        /// gaiji 0xEF 0x27 (<c>usgaiji</c> image 8: the left half of <c>markgree</c>).
        /// </summary>
        AutoTranslateOpen,

        /// <summary>The closing marker: one placeholder ('}'), drawn as the red gaiji 0xEF 0x28 (<c>usgaiji</c> image 9, the right half of <c>markred</c>).</summary>
        AutoTranslateClose,
    }

    /// <summary>
    /// What a run's text is, which picks its colour (<see cref="StockUiTextColors"/>): retail colours a line's parts by
    /// category (#633). <see cref="Code"/> is the colour of an in-line code: the message tables' <c>1F c</c> and <c>1E n</c>.
    /// </summary>
    public enum ChatLogRunCategory : byte
    {
        /// <summary>Nothing of its own: the line's colour.</summary>
        None,
        /// <summary>A <c>1F c</c> text colour code from a message table (<see cref="ChatLogRun.Code"/> = c).</summary>
        Code,
        /// <summary>A <c>1E n</c> highlight from a message table (n 2-5 on, 1 off; <see cref="ChatLogRun.Code"/> = n).</summary>
        Highlight,
        /// <summary>An item's name (0x01 kinds 0x23-0x2A).</summary>
        Item,
        /// <summary>A key item's name (0x01 kinds 0x33, 0x35, 0x36).</summary>
        KeyItem,
        /// <summary>A Records of Eminence objective's name (0x01 kinds 0x40, 0x41).</summary>
        Objective,
        /// <summary>A spell's name (0x10).</summary>
        Spell,
        /// <summary>A job ability, weapon skill or monster ability (0x16, 0x8F).</summary>
        Ability,
        /// <summary>An entity's name: the player, an NPC, a party member, a message entity.</summary>
        Name,
        /// <summary>A number substituted into the message.</summary>
        Number,
        /// <summary>The phrase of an auto-translate entry (drawn in the line's colour between its markers, #650).</summary>
        AutoTranslate,
    }

    /// <summary>
    /// A styled part of a log line's text: <paramref name="Start"/> and <paramref name="Length"/> index
    /// <see cref="ChatLogLine.Text"/>. <paramref name="Color"/> (half scale) is drawn instead of the line's colour; null keeps
    /// the line's. <paramref name="FontColor"/>, when set, is the Font Colors row the run takes instead (a <c>1F c</c> code
    /// of a chat mode with a row, #814): drawn as the player has set that row, <paramref name="Color"/> being its retail
    /// default. Runs are sorted and do not overlap; text outside every run is drawn in the line's colour.
    /// </summary>
    public readonly record struct ChatLogRun(int Start, int Length, ChatLogRunKind Kind = ChatLogRunKind.Text, UiColor? Color = null,
        ChatLogRunCategory Category = ChatLogRunCategory.None, byte Code = 0, StockUiFontColorId? FontColor = null)
    {
        public int End => Start + Length;
    }

    /// <summary>A log line's text with its runs (the formatters' rich output, #633).</summary>
    public sealed record ChatLogText(string Text, IReadOnlyList<ChatLogRun> Runs)
    {
        public static ChatLogText Plain(string text) => new(text ?? string.Empty, Array.Empty<ChatLogRun>());

        /// <summary>
        /// A chat line whose auto-translate phrases are given as spans of <paramref name="text"/> that include their two
        /// braces (<see cref="Gordian.Core.Network.ChatPhraseSpan"/>, decoded from the 0xFD codes or the input's phrase
        /// identities): each becomes a green opening marker, the phrase in the line's colour and a red closing marker.
        /// Spans that do not sit on a '{' ... '}' pair, overlap or leave the text are left as plain text, so typed braces
        /// never turn into markers (#650).
        /// </summary>
        public static ChatLogText WithPhrases(string text, IEnumerable<(int Start, int Length)>? phrases)
        {
            text ??= string.Empty;
            if (phrases == null) return Plain(text);
            var runs = new List<ChatLogRun>();
            int end = 0;
            foreach (var (start, length) in phrases)
            {
                if (start < end || length < 2 || start < 0 || start + length > text.Length) continue;
                if (text[start] != '{' || text[start + length - 1] != '}') continue;
                runs.Add(new ChatLogRun(start, 1, ChatLogRunKind.AutoTranslateOpen, Category: ChatLogRunCategory.AutoTranslate));
                if (length > 2) runs.Add(new ChatLogRun(start + 1, length - 2, Category: ChatLogRunCategory.AutoTranslate));
                runs.Add(new ChatLogRun(start + length - 1, 1, ChatLogRunKind.AutoTranslateClose, Category: ChatLogRunCategory.AutoTranslate));
                end = start + length;
            }
            return new ChatLogText(text, runs);
        }

        /// <summary>
        /// This text cut with "..." when it is wider than <paramref name="width"/>, a marker counting
        /// <see cref="StockUiChatLog.MarkerAdvance"/>. A phrase the cut falls in keeps its opening marker and loses its closing one
        /// (retail's search comment on local LSB, 2026-12-21, #1494).
        /// </summary>
        public ChatLogText CutTo(float width, Func<string, float> measure)
        {
            ArgumentNullException.ThrowIfNull(measure);
            int kept = StockUiTextLayout.LongestStart(Text.Length, width, WidthOf);
            if (kept == Text.Length) return this;
            var runs = Runs.Where(r => r.Start < kept).Select(r => r with { Length = Math.Min(r.Length, kept - r.Start) });
            return new ChatLogText(Text[..kept] + "...", runs.ToArray());

            float WidthOf(int length)
            {
                float total = 0;
                int pos = 0;
                foreach (var marker in Runs)
                {
                    if (marker.Kind == ChatLogRunKind.Text || marker.Start >= length) continue;
                    total += measure(Text[pos..marker.Start]) + StockUiChatLog.MarkerAdvance;
                    pos = marker.End;
                }
                return total + measure(Text[pos..length]);
            }
        }

        /// <summary>This text after <paramref name="prefix"/>: the runs move with it.</summary>
        public ChatLogText Prefixed(string prefix)
        {
            if (string.IsNullOrEmpty(prefix)) return this;
            var runs = new ChatLogRun[Runs.Count];
            for (int i = 0; i < runs.Length; i++) runs[i] = Runs[i] with { Start = Runs[i].Start + prefix.Length };
            return new ChatLogText(prefix + Text, runs);
        }

        public override string ToString() => Text;
    }

    /// <summary>
    /// One wrapped row of a log line: <paramref name="Start"/> and <paramref name="Length"/> index the line's displayed text
    /// (timestamp included); <paramref name="Indent"/> is how far right of the line's edge the row starts (layout px), set on
    /// the rows a line wraps onto (<see cref="StockUiChatLog.ContinuationIndent"/>).
    /// </summary>
    public readonly record struct ChatLogRow(int Start, int Length, float Indent = 0);

    /// <summary>
    /// One logical log line. The renderer wraps it to the window width and caches the result on the line
    /// (render thread only).
    /// </summary>
    public sealed class ChatLogLine
    {
        public ChatLogLine(ChatLogChannel channel, string text, DateTime timestamp, StockUiFontColorId? fontColor = null, ChatLogType? type = null)
            : this(channel, ChatLogText.Plain(text), timestamp, fontColor, type)
        {
        }

        /// <summary>A line with styled runs (<see cref="ChatLogText"/>); runs that overlap or leave the text are dropped.</summary>
        public ChatLogLine(ChatLogChannel channel, ChatLogText text, DateTime timestamp, StockUiFontColorId? fontColor = null, ChatLogType? type = null)
        {
            Channel = channel;
            Text = text?.Text ?? string.Empty;
            Runs = ValidRuns(Text, text?.Runs);
            Timestamp = timestamp;
            FontColor = fontColor ?? StockUiFontColors.ForChannel(channel);
            Type = type ?? TypeOf(channel);
        }

        public ChatLogChannel Channel { get; }
        public string Text { get; }

        /// <summary>The line's styled runs over <see cref="Text"/>, sorted and not overlapping (empty for a one-colour line).</summary>
        public IReadOnlyList<ChatLogRun> Runs { get; }

        private static IReadOnlyList<ChatLogRun> ValidRuns(string text, IReadOnlyList<ChatLogRun>? runs)
        {
            if (runs == null || runs.Count == 0) return Array.Empty<ChatLogRun>();
            var valid = new List<ChatLogRun>(runs.Count);
            int end = 0;
            foreach (var run in runs)
            {
                if (run.Length <= 0 || run.Start < end || run.End > text.Length) continue;
                if (run.Kind != ChatLogRunKind.Text && run.Length != 1) continue;
                valid.Add(run);
                end = run.End;
            }
            return valid.Count == 0 ? Array.Empty<ChatLogRun>() : valid;
        }

        /// <summary>The run that holds character <paramref name="index"/> of <see cref="Text"/>, or null.</summary>
        public ChatLogRun? RunAt(int index)
        {
            foreach (var run in Runs)
            {
                if (index < run.Start) return null;
                if (index < run.End) return run;
            }
            return null;
        }

        /// <summary>The Font Colors row the line is drawn with; null for lines with a fixed colour (system text, notices).</summary>
        public StockUiFontColorId? FontColor { get; }

        /// <summary>The Log page's message type, which picks the window the line goes to when the log is split.</summary>
        public ChatLogType Type { get; }

        /// <summary>A colour of the line's own (half scale) drawn instead of its channel's or Font Colors row's: a search comment's green (#490, #1494), a system table line's fixed code colour, a defeat's (#1467).</summary>
        public UiColor? Tint { get; init; }

        /// <summary>The Log page type of a channel's lines (combat lines are classified per line, see <see cref="StockUiCombatLog"/>).</summary>
        public static ChatLogType TypeOf(ChatLogChannel channel) => channel switch
        {
            ChatLogChannel.Say => ChatLogType.Say,
            ChatLogChannel.Shout => ChatLogType.Shout,
            ChatLogChannel.Yell => ChatLogType.Yell,
            ChatLogChannel.Tell => ChatLogType.Tell,
            ChatLogChannel.Party => ChatLogType.Party,
            ChatLogChannel.Linkshell => ChatLogType.Linkshell,
            ChatLogChannel.Linkshell2 => ChatLogType.Linkshell2,
            ChatLogChannel.Unity => ChatLogType.Unity,
            ChatLogChannel.AssistJ => ChatLogType.AssistJ,
            ChatLogChannel.AssistE => ChatLogType.AssistE,
            ChatLogChannel.Emote => ChatLogType.Emote,
            ChatLogChannel.Dialog => ChatLogType.NpcConversation,
            ChatLogChannel.Combat => ChatLogType.StandardBattle,
            _ => ChatLogType.BasicSystem,
        };

        /// <summary>Local time the line was logged (shown by the config menu's Timestamp option).</summary>
        public DateTime Timestamp { get; }

        /// <summary>Wrap cache: the key (width and timestamp mode) the rows were wrapped for.</summary>
        internal (float Width, int TimestampMode) WrapKey;
        internal IReadOnlyList<ChatLogRow>? WrappedRows;
        internal string? WrappedText;
    }

    /// <summary>
    /// The stock log windows' contents: a bounded scrollback of <see cref="ChatLogLine"/>s for each of the two log
    /// windows, and each window's scroll position. Lines arrive from the network thread and are read by the
    /// render thread, so every access takes the log's lock.
    /// <para>
    /// With the config menu's "Log Window Multi-window" OFF Window 1 shows everything; otherwise each window shows the
    /// lines whose <see cref="ChatLogLine.Type"/> its Log page list has on (<see cref="Window1Types"/>,
    /// <see cref="Window2Types"/>). The two lists are independent, as retail's are: a type can show in both windows or
    /// in neither. A fresh character has chat in Window 2 and everything else in Window 1 (#1146).
    /// <see cref="ChatLogType.Unlisted"/> lines are on neither list and always go to Window 1 (#1523).
    /// </para>
    /// </summary>
    public sealed class StockUiChatLog
    {
        /// <summary>Lines kept per window.</summary>
        public const int Capacity = 1000;

        /// <summary>Every Log page type's bit.</summary>
        public const uint AllTypes = (1u << ((int)ChatLogType.BasicSystem + 1)) - 1;

        /// <summary>
        /// The types a fresh character's log shows in Window 2: the chat types only (retail client with no cnf.dat,
        /// local LSB 2026-12-12, #1146; a fresh cnf.dat's Window 2 words are ffffffff / 00000000).
        /// </summary>
        public const uint DefaultWindow2Types = (1u << ((int)ChatLogType.NpcConversation + 1)) - 1;

        /// <summary>The types a fresh character's log shows in Window 1: everything but chat, basic system messages included.</summary>
        public const uint DefaultWindow1Types = AllTypes & ~DefaultWindow2Types;

        /// <summary>The bit of a type in <see cref="Window1Types"/> and <see cref="Window2Types"/>.</summary>
        public static uint Bit(ChatLogType type) => 1u << (int)type;

        private readonly object _sync = new();
        private readonly List<ChatLogLine>[] _windows = { new(), new() };
        private readonly List<ChatLogLine> _all = new();
        private readonly int[] _scroll = new int[2];

        /// <summary>The Log page's Window 1 list: the types Window 1 shows while split (<see cref="StockUiSettingKey.LogWindow1Types"/>).</summary>
        public Func<uint> Window1Types { get; set; } = () => DefaultWindow1Types;

        /// <summary>The Log page's Window 2 list: the types Window 2 shows while split (<see cref="StockUiSettingKey.LogWindow2Types"/>).</summary>
        public Func<uint> Window2Types { get; set; } = () => DefaultWindow2Types;

        /// <summary>Whether a window (1 or 2) shows a line while the log is split.</summary>
        public bool Shows(int window, ChatLogLine line) => line.Type == ChatLogType.Unlisted ? window == 1 :
            ((window == 2 ? Window2Types() : Window1Types()) & Bit(line.Type)) != 0;

        /// <summary>True when the log is split into two windows (config "Log Window Multi-window" not OFF).</summary>
        public bool MultiWindow { get; set; }

        /// <summary>Raised after a line was added (on the thread that added it).</summary>
        public event Action<ChatLogLine>? LineAdded;

        public void Add(ChatLogChannel channel, string text) => Add(new ChatLogLine(channel, text, DateTime.Now));

        public void Add(ChatLogLine line)
        {
            ArgumentNullException.ThrowIfNull(line);
            bool inWindow1 = Shows(1, line), inWindow2 = Shows(2, line);
            lock (_sync)
            {
                Append(_all, line);
                _addedAll++;
                if (inWindow1)
                {
                    Append(_windows[0], line);
                    _added[0]++;
                }
                if (inWindow2)
                {
                    Append(_windows[1], line);
                    _added[1]++;
                }
                // A window scrolled back keeps showing the same lines while new ones arrive below.
                if (_scroll[0] > 0 && (inWindow1 || !MultiWindow)) _scroll[0] = Math.Min(_scroll[0] + 1, TotalCount(0) - 1);
                if (_scroll[1] > 0 && inWindow2) _scroll[1] = Math.Min(_scroll[1] + 1, _windows[1].Count - 1);
                if (TabOf(line.Channel) is { } tab)
                {
                    var history = _tabs[(int)tab];
                    history.Add(line);
                    if (history.Count > HistoryCapacity) history.RemoveRange(0, history.Count - HistoryCapacity);
                }
            }
            LineAdded?.Invoke(line);
        }

        private static void Append(List<ChatLogLine> lines, ChatLogLine line)
        {
            lines.Add(line);
            if (lines.Count > Capacity) lines.RemoveRange(0, lines.Count - Capacity);
        }

        public void Clear()
        {
            lock (_sync)
            {
                _all.Clear();
                for (int i = 0; i < _windows.Length; i++)
                {
                    _windows[i].Clear();
                    _scroll[i] = 0;
                }
                foreach (var tab in _tabs) tab?.Clear();
            }
        }

        /// <summary>
        /// Lines kept per chat tab of the full-screen log (Say, Tell, Party, Linkshell, Linkshell 2, Assist E / J,
        /// Unity, Shout): the long history retail keeps of each chat type. The Window 1 / Window 2 tabs show the
        /// windows' own <see cref="Capacity"/> lines. GordianXI's cap (not retail's, which is not known).
        /// </summary>
        public const int HistoryCapacity = 2000;

        private readonly List<ChatLogLine>[] _tabs = CreateTabs();

        private static List<ChatLogLine>[] CreateTabs()
        {
            var tabs = new List<ChatLogLine>[Enum.GetValues<StockUiLogTab>().Length];
            for (int i = 0; i < tabs.Length; i++) tabs[i] = new List<ChatLogLine>();
            return tabs;
        }

        /// <summary>The chat tab a channel's lines are kept in (Shout keeps Yell too), or null for the window-only lines.</summary>
        public static StockUiLogTab? TabOf(ChatLogChannel channel) => channel switch
        {
            ChatLogChannel.Say => StockUiLogTab.Say,
            ChatLogChannel.Tell => StockUiLogTab.Tell,
            ChatLogChannel.Party => StockUiLogTab.Party,
            ChatLogChannel.Linkshell => StockUiLogTab.Linkshell,
            ChatLogChannel.Linkshell2 => StockUiLogTab.Linkshell2,
            ChatLogChannel.AssistE => StockUiLogTab.AssistE,
            ChatLogChannel.AssistJ => StockUiLogTab.AssistJ,
            ChatLogChannel.Unity => StockUiLogTab.Unity,
            ChatLogChannel.Shout or ChatLogChannel.Yell => StockUiLogTab.Shout,
            _ => null,
        };

        /// <summary>
        /// Copies a full-log tab's lines, oldest first: up to <paramref name="maxLines"/> ending
        /// <paramref name="skip"/> lines before its newest. Window 1 without multi-window shows every line.
        /// Returns how many lines the tab holds.
        /// </summary>
        public int CopyTab(StockUiLogTab tab, int skip, int maxLines, List<ChatLogLine> destination)
        {
            destination.Clear();
            lock (_sync)
            {
                List<ChatLogLine> source;
                if (tab == StockUiLogTab.Window1 && !MultiWindow) source = _all;
                else if (tab == StockUiLogTab.Window1) source = _windows[0];
                else if (tab == StockUiLogTab.Window2) source = MultiWindow ? _windows[1] : new List<ChatLogLine>();
                else source = _tabs[(int)tab];
                int end = Math.Max(0, source.Count - Math.Max(0, skip));
                int start = Math.Max(0, end - maxLines);
                for (int k = start; k < end; k++) destination.Add(source[k]);
                return source.Count;
            }
        }

        private readonly long[] _added = new long[2];
        private long _addedAll;

        /// <summary>
        /// How many lines have arrived for a window (1 or 2) since the log was created, never decreasing (Window 1
        /// counts every line without multi-window): the reactive sizing grows a window by the difference.
        /// </summary>
        public long AddedCount(int window)
        {
            lock (_sync)
            {
                int i = WindowIndex(window);
                return !MultiWindow && i == 0 ? _addedAll : MultiWindow ? _added[i] : 0;
            }
        }

        /// <summary>Lines a window (1 or 2) holds: without multi-window, Window 1 holds every line and Window 2 its own list.</summary>
        public int Count(int window)
        {
            lock (_sync) return TotalCount(WindowIndex(window));
        }

        /// <summary>How many lines a window is scrolled back from the newest (0 = following new lines).</summary>
        public int ScrollOffset(int window)
        {
            lock (_sync) return _scroll[WindowIndex(window)];
        }

        /// <summary>Scrolls a window back (positive) or forward (negative) by whole lines.</summary>
        public void Scroll(int window, int lines)
        {
            int i = WindowIndex(window);
            lock (_sync)
            {
                int max = Math.Max(0, TotalCount(i) - 1);
                _scroll[i] = Math.Clamp(_scroll[i] + lines, 0, max);
            }
        }

        public void ScrollToNewest()
        {
            lock (_sync)
            {
                _scroll[0] = 0;
                _scroll[1] = 0;
            }
        }

        /// <summary>
        /// Copies the lines a window shows, oldest first, into <paramref name="destination"/>: up to
        /// <paramref name="maxLines"/> lines ending <see cref="ScrollOffset"/> lines before the newest. Without
        /// multi-window, Window 1 shows every line.
        /// </summary>
        public void CopyVisible(int window, int maxLines, List<ChatLogLine> destination)
        {
            destination.Clear();
            int i = WindowIndex(window);
            lock (_sync)
            {
                if (!MultiWindow && i == 1) return;
                int skip = _scroll[i];
                var lines = MultiWindow ? _windows[i] : _all;
                int end = lines.Count - skip;
                int start = Math.Max(0, end - maxLines);
                for (int k = start; k < end; k++) destination.Add(lines[k]);
            }
        }

        private int TotalCount(int index) => !MultiWindow && index == 0 ? _all.Count : _windows[index].Count;

        private static int WindowIndex(int window) => window == 2 ? 1 : 0;

        /// <summary>
        /// Wraps a line to <paramref name="maxWidth"/> layout pixels, measuring each character with
        /// <paramref name="advance"/> (the log font's pen advance): breaks at the last space that fits (the break's spaces are dropped), or mid-word
        /// for a word wider than the line.
        /// </summary>
        public static List<string> Wrap(Func<char, float> advance, string text, float maxWidth)
        {
            var rows = new List<string>();
            foreach (var row in WrapRows(i => advance(text[i]), text, maxWidth)) rows.Add(text.Substring(row.Start, row.Length));
            return rows;
        }

        /// <summary>
        /// <see cref="Wrap"/> as offsets into <paramref name="text"/>, with each character's advance by its index
        /// (<paramref name="advanceAt"/>), so a run drawn as an image (an auto-translate marker) is measured as itself. The rows
        /// after the first start <paramref name="continuationIndent"/> in and are that much narrower.
        /// </summary>
        public static List<ChatLogRow> WrapRows(Func<int, float> advanceAt, string text, float maxWidth, float continuationIndent = 0)
        {
            var rows = new List<ChatLogRow>();
            if (string.IsNullOrEmpty(text))
            {
                rows.Add(new ChatLogRow(0, 0));
                return rows;
            }

            int start = 0;
            float indent = 0;
            while (start < text.Length)
            {
                float width = indent;
                int lastSpace = -1;
                int i = start;
                for (; i < text.Length; i++)
                {
                    float step = advanceAt(i);
                    if (width + step > maxWidth && i > start) break;
                    if (text[i] == ' ') lastSpace = i;
                    width += step;
                }
                if (i >= text.Length)
                {
                    rows.Add(new ChatLogRow(start, text.Length - start, indent));
                    break;
                }

                int end = lastSpace > start ? lastSpace : i;
                int rowEnd = end;
                while (rowEnd > start && char.IsWhiteSpace(text[rowEnd - 1])) rowEnd--;
                rows.Add(new ChatLogRow(start, rowEnd - start, indent));
                start = end;
                while (start < text.Length && text[start] == ' ') start++;
                indent = continuationIndent;
            }
            return rows;
        }

        /// <summary>
        /// Where a log line goes on past its first row, retail starts the next row two spaces in, as it does the following
        /// lines of a message that breaks (#1489: Powhatan's "...Can you do / it?", Port Bastok, local LSB, 2026-12-20; #1014).
        /// </summary>
        public const string ContinuationIndent = "  ";

        /// <summary>
        /// The pen advance of an auto-translate marker (layout px): the gaiji's 8-px cell (<c>usgaiji</c> images 8 / 9: an
        /// 8 x 8 transparent part sets the cell, the visible half-ball is 4 x 16 from x 2).
        /// </summary>
        public const float MarkerAdvance = 8;

        /// <summary>Characters of the timestamp prefix for a mode (retail draws it white whatever the line's colour).</summary>
        public static int TimestampLength(int timestampMode) => timestampMode switch { 1 => 8, 2 => 11, _ => 0 };

        /// <summary>The line's text with the config menu's timestamp prefix (1 = "[HH:mm] ", 2 = "[HH:mm:ss] ").</summary>
        public static string WithTimestamp(ChatLogLine line, int timestampMode) => timestampMode switch
        {
            1 => $"[{line.Timestamp:HH:mm}] {line.Text}",
            2 => $"[{line.Timestamp:HH:mm:ss}] {line.Text}",
            _ => line.Text,
        };

        /// <summary>
        /// The line's wrapped rows for a width and timestamp mode, cached on the line (call from one thread only:
        /// the renderer's). Each row indexes <see cref="DisplayText"/>; auto-translate markers measure
        /// <see cref="MarkerAdvance"/>; the rows after the first are indented by <see cref="ContinuationIndent"/>.
        /// </summary>
        public static IReadOnlyList<ChatLogRow> GetWrappedRows(ChatLogLine line, Func<char, float> advance, float maxWidth, int timestampMode)
        {
            if (line.WrappedRows != null && line.WrapKey == (maxWidth, timestampMode)) return line.WrappedRows;
            string text = WithTimestamp(line, timestampMode);
            int stamp = text.Length - line.Text.Length;
            float indent = 0;
            foreach (char c in ContinuationIndent) indent += advance(c);
            var rows = WrapRows(i => i >= stamp && line.RunAt(i - stamp) is { Kind: not ChatLogRunKind.Text } ? MarkerAdvance : advance(text[i]),
                text, maxWidth, indent);
            line.WrappedRows = rows;
            line.WrappedText = text;
            line.WrapKey = (maxWidth, timestampMode);
            return rows;
        }

        /// <summary>The text the wrapped rows of <see cref="GetWrappedRows"/> index (the line with its timestamp).</summary>
        public static string DisplayText(ChatLogLine line, int timestampMode) =>
            line.WrappedText != null && line.WrapKey.TimestampMode == timestampMode ? line.WrappedText : WithTimestamp(line, timestampMode);

        /// <summary>A piece of a row drawn in one style: <paramref name="Start"/> / <paramref name="Length"/> index the displayed text.</summary>
        public readonly record struct Piece(int Start, int Length, ChatLogRun? Run, bool Timestamp);

        /// <summary>
        /// Splits a wrapped row into the pieces drawn in one style each: the timestamp (first row only), then the text by
        /// its runs (null run = the line's colour). <paramref name="stamp"/> is the timestamp's length in the displayed text.
        /// </summary>
        public static void Pieces(ChatLogLine line, ChatLogRow row, int stamp, List<Piece> destination) =>
            Pieces(line.Runs, row.Start, row.Start + row.Length, stamp, destination);

        /// <summary>
        /// Splits <paramref name="start"/>..<paramref name="end"/> of a displayed text whose first <paramref name="stamp"/>
        /// characters are a timestamp into pieces by <paramref name="runs"/> (indexed after the timestamp): the one run walk
        /// the log rows and the event query's rows (#1033) share.
        /// </summary>
        public static void Pieces(IReadOnlyList<ChatLogRun> runs, int start, int end, int stamp, List<Piece> destination)
        {
            destination.Clear();
            int pos = start;
            if (pos < stamp)
            {
                int stampEnd = Math.Min(stamp, end);
                destination.Add(new Piece(pos, stampEnd - pos, null, true));
                pos = stampEnd;
            }
            int r = 0;
            while (pos < end)
            {
                int index = pos - stamp;
                while (r < runs.Count && runs[r].End <= index) r++;
                if (r < runs.Count && runs[r].Start <= index)
                {
                    int pieceEnd = Math.Min(end, runs[r].End + stamp);
                    destination.Add(new Piece(pos, pieceEnd - pos, runs[r], false));
                    pos = pieceEnd;
                }
                else
                {
                    int pieceEnd = r < runs.Count ? Math.Min(end, runs[r].Start + stamp) : end;
                    destination.Add(new Piece(pos, pieceEnd - pos, null, false));
                    pos = pieceEnd;
                }
            }
        }
    }
}

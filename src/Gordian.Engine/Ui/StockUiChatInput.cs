// src/Gordian.Engine/Ui/StockUiChatInput.cs
using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The default chat modes: what a line typed without a slash command is sent as. Values are the <c>fep</c>
    /// element group's grey label images (the input line's mode tab); <see cref="Window1"/> and
    /// <see cref="Window2"/> are only labels (the log windows' titles are laid out from them).
    /// </summary>
    public enum ChatInputMode : byte
    {
        Say = 10,
        Shout = 11,
        Tell = 12,
        Party = 13,
        Linkshell = 14,
        Linkshell2 = 16,
        Unity = 17,
        Window1 = 18,
        Window2 = 19,
        AssistJ = 29,
        AssistE = 30,
    }

    /// <summary>
    /// The stock chat input line (<c>inline</c>): opened from gameplay, it takes the keyboard until the line is sent
    /// (Enter) or dropped (Escape, or B on a gamepad), so typing never moves the character. Holds the text and caret,
    /// the sent-line history (Up/Down) and the default chat mode (set by <c>/chatmode</c>). Accessed from the UI
    /// thread (keys, text) and the render thread (drawing), so state changes take a lock.
    /// </summary>
    public sealed class StockUiChatInput
    {
        /// <summary>
        /// Longest line accepted, in characters: C2S 0x0B5 carries at most 128 bytes of text, and retail's input
        /// line stops at about this length.
        /// </summary>
        public const int MaxLength = 120;

        /// <summary>Sent lines kept for Up/Down recall.</summary>
        public const int HistoryCapacity = 100;


        private readonly object _sync = new();
        private readonly StockUiPhraseLine _line = new() { MaxLength = MaxLength };
        private readonly List<ChatText> _history = new();
        public AutoTranslateCatalog Catalog { get { lock (_sync) return _line.Catalog; } set { lock (_sync) _line.Catalog = value; } }
        public ChatText RichText { get { lock (_sync) return _line.ToChatText(); } }
        public event Action<ChatText, ChatInputMode>? RichSubmitted;
        public CompletionView Completion { get { lock (_sync) return _line.Completion; } }

        /// <summary>A menu row: a phrase (its identity in <see cref="Key"/>) or a category (key 0, its title as the label).</summary>
        public sealed record CompletionRow(string Label, uint Key);
        public sealed record CompletionView(bool IsOpen, IReadOnlyList<CompletionRow> Rows, int Selected, string? Notice = null);

        /// <summary>Rows a page of the auto-translate menu shows; PageUp / PageDown move by a page.</summary>
        public const int CompletionPage = 7;

        /// <summary>
        /// The line as it is drawn: the text with the menu's highlighted row standing in for the word being completed
        /// (<see cref="PreviewStart"/>, <see cref="PreviewLength"/>; length 0 with the menu closed), the chosen phrases'
        /// spans in that text, the caret and the menu. The preview starts where the completed word does (the menu's anchor),
        /// also while nothing is previewed.
        /// </summary>
        public sealed record LineView(string Text, IReadOnlyList<ChatPhraseSpan> Phrases, int Caret, CompletionView Completion,
            int PreviewStart, int PreviewLength);

        /// <summary>A consistent snapshot of the line for drawing (<see cref="LineView"/>).</summary>
        public LineView View
        {
            get { lock (_sync) return _line.View; }
        }
        private int _historyIndex;
        private string _swallowText = string.Empty;
        private Action<int>? _numberEntered;
        private int _numberMaxDigits;
        private Action<string>? _passwordEntered;
        private int _passwordMaxLength;

        /// <summary>True while the input line is open (it owns the keyboard).</summary>
        public bool IsOpen { get; private set; }

        /// <summary>
        /// True while the line takes an event's number (<see cref="OpenNumber"/>) instead of a chat line.
        /// </summary>
        public bool IsNumberEntry
        {
            get { lock (_sync) return _numberEntered != null; }
        }

        /// <summary>
        /// True while the line takes an event's password (<see cref="OpenPassword"/>): it is drawn as retail's password window
        /// (<c>passinpu</c>) and not as the chat line.
        /// </summary>
        public bool IsPasswordEntry
        {
            get { lock (_sync) return _passwordEntered != null; }
        }

        /// <summary>An event's number or password is typed: no chat history, auto-translate or chat mode. Call under the lock.</summary>
        private bool IsEventEntry => _numberEntered != null || _passwordEntered != null;


        public ChatInputMode Mode { get; private set; } = ChatInputMode.Say;

        /// <summary>
        /// The mode the line's tab shows (<c>fep</c>), or null for no tab (<see cref="TabModeFor"/>).
        /// </summary>
        public ChatInputMode? TabMode
        {
            get { lock (_sync) return TabModeFor(_line.Text, Mode); }
        }

        /// <summary>
        /// The tab for a line reading <paramref name="text"/> in default mode <paramref name="mode"/>: an empty or plain-text
        /// line shows the default mode; a slash line shows a tab only while it starts with a chat-mode command and its space
        /// ("/s " Say, "/p " Party, "/sh " Shout, "/tell " Tell), and none otherwise ("/", "/s" or "/tell" before the space,
        /// "/sh" again once its space is erased, "/echo hi"). The maintainer's recording of retail on local LSB, 2026-12-14
        /// (#1115). A line starting with a space is plain text, so it keeps the default mode's tab. The other chat-mode
        /// commands follow the same rule ("/l ", "/linkshell ", "/l2 ", "/linkshell2 ", "/u ", "/unity ", "/t ", "/assistj ",
        /// "/assiste "), except "/l1 " and "/linkshell1 ", which show no tab (retail side by side on local LSB, 2026-12-14).
        /// </summary>
        public static ChatInputMode? TabModeFor(ReadOnlySpan<char> text, ChatInputMode mode)
        {
            if (text.Length == 0 || text[0] != '/') return mode;
            int space = text.IndexOf(' ');
            if (space <= 1) return null;
            var word = text[1..space];
            // Retail shows no tab for "/l1 " and "/linkshell1 " (retail on local LSB, 2026-12-14), though both name a mode.
            return word.Equals("l1", StringComparison.OrdinalIgnoreCase) || word.Equals("linkshell1", StringComparison.OrdinalIgnoreCase)
                ? null
                : CommandMode(word);
        }

        /// <summary>
        /// The chat mode a command word names, without its slash ("p", "party", "l2"...), or null: the speech commands
        /// with a mode of their own, also the words <c>/chatmode</c> takes. Case is ignored; nothing is allocated (the tab
        /// reads it every frame).
        /// </summary>
        public static ChatInputMode? CommandMode(ReadOnlySpan<char> word)
        {
            foreach (var (name, mode) in CommandModes)
            {
                if (word.Equals(name, StringComparison.OrdinalIgnoreCase)) return mode;
            }
            return null;
        }

        private static readonly (string Name, ChatInputMode Mode)[] CommandModes =
        [
            ("say", ChatInputMode.Say), ("s", ChatInputMode.Say),
            ("shout", ChatInputMode.Shout), ("sh", ChatInputMode.Shout),
            ("tell", ChatInputMode.Tell), ("t", ChatInputMode.Tell),
            ("party", ChatInputMode.Party), ("p", ChatInputMode.Party),
            ("linkshell", ChatInputMode.Linkshell), ("linkshell1", ChatInputMode.Linkshell), ("l", ChatInputMode.Linkshell), ("l1", ChatInputMode.Linkshell),
            ("linkshell2", ChatInputMode.Linkshell2), ("l2", ChatInputMode.Linkshell2),
            ("unity", ChatInputMode.Unity), ("u", ChatInputMode.Unity),
            ("assistj", ChatInputMode.AssistJ),
            ("assiste", ChatInputMode.AssistE),
        ];


        /// <summary>Last tell partner (who you told or who told you): Tell mode sends to them.</summary>
        public string TellTarget { get; set; } = string.Empty;

        /// <summary>Caret position (characters before it).</summary>
        public int Caret
        {
            get { lock (_sync) return _line.Caret; }
        }

        public string Text
        {
            get { lock (_sync) return _line.Text; }
        }

        /// <summary>Raised with the line when it is sent (Enter on a non-empty line); the line closes first.</summary>
        public event Action<string, ChatInputMode>? Submitted;

        /// <summary>Raised when the line opens or closes.</summary>
        public event Action<bool>? OpenChanged;

        /// <summary>
        /// Scroll requests while the line is open: the window (1 or 2), the amount (positive = back through history)
        /// and whether it counts pages (true) or lines.
        /// </summary>
        public event Action<int, int, bool>? ScrollRequested;

        /// <summary>
        /// Opens the line. <paramref name="swallowText"/> is the text the opening key is about to type (Space), which
        /// is dropped when it arrives next rather than starting the line with it. <paramref name="text"/> starts the line
        /// typed (the command menu's Chat opens "/tell name ", under a Tell tab by <see cref="TabModeFor"/>).
        /// </summary>
        public void Open(string swallowText = "", string text = "")
        {
            lock (_sync)
            {
                if (IsOpen) return;
                IsOpen = true;
                _line.Clear();
                _historyIndex = _history.Count;
                _swallowText = swallowText ?? string.Empty;
                if (!string.IsNullOrEmpty(text)) InsertUnlocked(text);
            }
            OpenChanged?.Invoke(true);
        }

        /// <summary>
        /// Opens the line for an event's number (opcode 0x71 subs 0x10 / 0x12, XiEvents OpCodes/0x0071): a treasure casket's
        /// "Enter a combination" is typed into the chat input line in retail (the maintainer's retail check, #582 round 3),
        /// not picked in a window. Only digits are typed, at most <paramref name="maxDigits"/>; Enter answers with the number
        /// (0 for an empty line, as the client's <c>atoi</c> reads it), and Escape or anything else that closes the line
        /// answers -1. The line is not sent as chat and is kept out of the history. A chat line being typed is dropped.
        /// </summary>
        public void OpenNumber(int maxDigits, Action<int> completed)
        {
            ArgumentNullException.ThrowIfNull(completed);
            Close();
            lock (_sync)
            {
                _numberEntered = completed;
                _numberMaxDigits = Math.Clamp(maxDigits, 1, 9);
            }
            Open();
        }

        /// <summary>
        /// Opens the line for an event's password (opcode 0x71 sub 0x00, XiEvents OpCodes/0x0071: Castle Oztroja's last Brass
        /// Statue), at most <paramref name="maxLength"/> characters, spaces and digits included. Enter answers with what was typed
        /// (an empty line too), and so does Escape or anything else that closes the line: retail sends the typed text either
        /// way (retail on local LSB, 2026-12-18, #1321). The text is not sent as chat and is kept out of the history. A chat
        /// line being typed is dropped.
        /// </summary>
        public void OpenPassword(int maxLength, Action<string> completed)
        {
            ArgumentNullException.ThrowIfNull(completed);
            Close();
            lock (_sync)
            {
                _passwordEntered = completed;
                _passwordMaxLength = Math.Clamp(maxLength, 1, MaxLength);
            }
            Open();
        }

        public void Close()
        {
            Action<int>? numberEntered;
            Action<string>? passwordEntered;
            string password;
            lock (_sync)
            {
                numberEntered = _numberEntered;
                _numberEntered = null;
                passwordEntered = _passwordEntered;
                _passwordEntered = null;
                password = _line.Text;
                if (!IsOpen) return;
                IsOpen = false;
                _line.Clear();
                _swallowText = string.Empty;
            }
            OpenChanged?.Invoke(false);
            numberEntered?.Invoke(-1);
            passwordEntered?.Invoke(password);
        }


        /// <summary>Drops the line (Escape, or the gamepad's cancel button).</summary>
        public void Cancel() => Close();

        public void SetMode(ChatInputMode mode)
        {
            lock (_sync) Mode = mode;
        }

        /// <summary>
        /// Types text at the caret (from the platform's text input, so shifted and layout-specific characters come
        /// through). Characters the log font cannot draw (control characters, anything past ASCII) are dropped.
        /// </summary>
        public void InsertText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_sync)
            {
                if (!IsOpen) return;
                if (_swallowText.Length > 0)
                {
                    bool swallow = text == _swallowText;
                    _swallowText = string.Empty;
                    if (swallow) return;
                }
                if (_line.IsCompleting)
                {
                    // Retail takes no typing (or paste) while the menu is open; Space moves to the next row as Tab does.
                    _line.InsertText(text);
                    return;
                }
                InsertUnlocked(text);
            }
        }

        /// <summary>
        /// Types the character a key press produces (its layout-aware key symbol). Used because a handled key press
        /// may or may not be followed by the platform's text input for it; if that text does arrive next it is
        /// dropped, so the character is typed once either way.
        /// </summary>
        public void InsertKeySymbol(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return;
            lock (_sync)
            {
                if (!IsOpen) return;
                InsertUnlocked(symbol);
                _swallowText = symbol;
            }
        }

        /// <summary>True for a key symbol that types into the line (one printable ASCII character).</summary>
        public static bool IsTypedSymbol(string? symbol) => symbol is { Length: 1 } && symbol[0] >= 0x20 && symbol[0] <= 0x7E;

        private void InsertUnlocked(string text)
        {
            foreach (char c in text)
            {
                if (_numberEntered != null && (c < '0' || c > '9' || _line.Text.Length >= _numberMaxDigits)) continue;
                if (_passwordEntered != null && _line.Text.Length >= _passwordMaxLength) continue;
                _line.Insert(c);
            }
        }

        /// <summary>
        /// Handles a key while the line is open (returns false when closed, so the key goes to gameplay).
        /// Every key is consumed while open: the character does not move while you type.
        /// </summary>
        public bool HandleKey(GordianKey key, InputModifiers modifiers)
        {
            string? submitted = null;
            ChatText? richSubmitted = null;
            Action<int>? numberEntered = null;
            int number = 0;
            ChatInputMode submittedMode;
            bool close = false, cancel = false;
            int scrollWindow = 0, scrollAmount = 0;
            bool scrollPages = false;
            lock (_sync)
            {
                if (!IsOpen) return false;
                _swallowText = string.Empty;
                submittedMode = Mode;
                bool ctrl = (modifiers & InputModifiers.Control) != 0;

                if (!IsEventEntry && !ctrl && _line.HandleCompletionKey(key, modifiers)) return true;
                switch (key)
                {
                    case GordianKey.Enter or GordianKey.NumPadEnter when _numberEntered != null:
                        numberEntered = _numberEntered;
                        _numberEntered = null;
                        number = int.TryParse(_line.Text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int typed) ? typed : 0;
                        close = true;
                        break;
                    case GordianKey.Enter or GordianKey.NumPadEnter when _passwordEntered != null:
                        close = true; // Close answers with the text
                        break;
                    case GordianKey.Enter or GordianKey.NumPadEnter:
                        string full = _line.Text;
                        string line = full.Trim();
                        if (line.Length > 0)
                        {
                            submitted = line;
                            int trimStart = full.Length - full.TrimStart().Length;
                            richSubmitted = _line.ToChatText().Slice(trimStart, line.Length);
                            if (_history.Count == 0 || _history[^1].Text != line || !_history[^1].Phrases.SequenceEqual(richSubmitted.Phrases))
                            {
                                _history.Add(richSubmitted);
                                if (_history.Count > HistoryCapacity) _history.RemoveAt(0);
                            }
                        }
                        close = true;
                        break;
                    case GordianKey.Escape:
                        cancel = true;
                        break;
                    case GordianKey.Backspace or GordianKey.Delete or GordianKey.Left or GordianKey.Right or GordianKey.Home or GordianKey.End:
                        _line.HandleEditKey(key);
                        break;
                    case GordianKey.Up when !IsEventEntry:
                        RecallHistory(-1);
                        break;
                    case GordianKey.Down when !IsEventEntry:
                        RecallHistory(1);
                        break;
                    case GordianKey.PageUp:
                        (scrollWindow, scrollAmount, scrollPages) = (ctrl ? 2 : 1, 1, true);
                        break;
                    case GordianKey.PageDown:
                        (scrollWindow, scrollAmount, scrollPages) = (ctrl ? 2 : 1, -1, true);
                        break;
                }
            }

            if (scrollAmount != 0) ScrollRequested?.Invoke(scrollWindow, scrollAmount, scrollPages);
            if (cancel) Cancel();
            if (close)
            {
                Close();
                if (richSubmitted != null) RichSubmitted?.Invoke(richSubmitted, submittedMode);
                if (submitted != null) Submitted?.Invoke(submitted, submittedMode);
                numberEntered?.Invoke(number);
            }
            return true;
        }


        private void RecallHistory(int delta)
        {
            if (_history.Count == 0) return;
            _historyIndex = Math.Clamp(_historyIndex + delta, 0, _history.Count);
            _line.Reset(_historyIndex < _history.Count ? _history[_historyIndex] : null);
        }

        /// <summary>
        /// Order of a match list and of a category's phrases: alphabetical, ignoring case (retail lists Greetings from
        /// "All right!" and "you" as "You can have this.", "You're welcome.": a space sorts before an apostrophe).
        /// </summary>
        public static int ComparePhrases(string a, string b)
        {
            int order = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            return order != 0 ? order : string.CompareOrdinal(a, b);
        }

        /// <summary>An entry's label text, as its <c>fep</c> sprite reads.</summary>
        public static string Label(ChatInputMode mode) => mode switch
        {
            ChatInputMode.Say => "Say",
            ChatInputMode.Shout => "Shout",
            ChatInputMode.Tell => "Tell",
            ChatInputMode.Party => "Party",
            ChatInputMode.Linkshell => "Linkshell",
            ChatInputMode.Linkshell2 => "Linkshell 2",
            ChatInputMode.Unity => "Unity",
            ChatInputMode.Window1 => "Window 1",
            ChatInputMode.Window2 => "Window 2",
            ChatInputMode.AssistJ => "Assist J",
            ChatInputMode.AssistE => "Assist E",
            _ => mode.ToString(),
        };
    }
}

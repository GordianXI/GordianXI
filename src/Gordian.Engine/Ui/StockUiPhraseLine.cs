using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// A line being typed that can hold auto-translate phrases, with the Tab completion menu (#670, #845): the text, the chosen
    /// phrases' spans (their identity, <see cref="ChatPhraseSpan.Key"/>), the caret and the menu. The chat input line
    /// (<see cref="StockUiChatInput"/>) and the macro editor's lines (<see cref="StockUiTextField"/>, #388) share it. Not
    /// thread-safe: its owner locks around every call.
    /// <para>Tab opens the menu on the word before the caret (a single match is chosen at once) or on the category list;
    /// Tab, Shift+Tab, Space, Up and Down move one row (wrapping), PageUp / PageDown a page; Enter picks a row (a category
    /// opens its phrases, Backspace goes back to the categories); Escape closes the menu and puts the typed word back; any
    /// other key closes it. Editing any part of a phrase makes it plain text (official PlayOnline dictionary guide).</para>
    /// </summary>
    public sealed class StockUiPhraseLine
    {
        private readonly StringBuilder _text = new();
        private readonly List<ChatPhraseSpan> _phrases = new();
        private StockUiChatInput.CompletionView? _completion;
        // The text the menu's highlighted row stands in for: the word being completed, or an empty range at the caret.
        private int _completionStart, _completionEnd;
        // The category whose phrases are listed, when they were opened from the category list (Backspace goes back to it).
        private string? _completionCategory;
        private AutoTranslateCatalog _catalog = AutoTranslateCatalog.Empty;
        private int _caret;

        /// <summary>The longest line, counted as <see cref="Length"/> does.</summary>
        public int MaxLength { get; set; } = int.MaxValue;

        /// <summary>
        /// The longest line that starts with a slash (a command) and holds no phrase, when it differs from
        /// <see cref="MaxLength"/>: the chat line holds more for such a command than for plain text or a line with a
        /// phrase. Typing or deleting the slash changes which one applies; a line already past the new cap keeps its
        /// text and only stops taking more, and a phrase that would take it past <see cref="MaxLength"/> is not added.
        /// </summary>
        public int? CommandMaxLength { get; set; }

        /// <summary>
        /// What a phrase counts towards <see cref="MaxLength"/>: 0 for its label's characters (the chat line), else this many
        /// (the macro editor: a phrase's 6 bytes, as the retail file stores it).
        /// </summary>
        public int PhraseLength { get; set; }

        /// <summary>The dictionary Tab completes from.</summary>
        public AutoTranslateCatalog Catalog
        {
            get => _catalog;
            set
            {
                _catalog = value ?? AutoTranslateCatalog.Empty;
                _completion = null;
            }
        }

        public string Text => _text.ToString();

        public int Caret => _caret;

        public IReadOnlyList<ChatPhraseSpan> Phrases => _phrases;

        /// <summary>The line's length as <see cref="MaxLength"/> counts it.</summary>
        public int Length => LengthAfter(0, 0);

        /// <summary>True while the completion menu is open.</summary>
        public bool IsCompleting => _completion != null;

        public StockUiChatInput.CompletionView Completion => _completion ?? new(false, [], 0);

        public ChatText ToChatText() => new(_text.ToString(), _phrases);

        /// <summary>
        /// The line as it is drawn: the text with the menu's highlighted row standing in for the word being completed, the
        /// chosen phrases' spans in that text, the caret and the menu (<see cref="StockUiChatInput.LineView"/>).
        /// </summary>
        public StockUiChatInput.LineView View
        {
            get
            {
                string text = _text.ToString();
                if (_completion is not { } view) return new(text, _phrases.ToArray(), _caret, new(false, [], 0), _caret, 0);
                if (view.Rows.Count == 0) return new(text, _phrases.ToArray(), _caret, view, _completionStart, 0);
                string label = view.Rows[view.Selected].Label;
                int removed = _completionEnd - _completionStart, shift = label.Length - removed;
                string shown = string.Concat(text.AsSpan(0, _completionStart), label, text.AsSpan(_completionEnd));
                var phrases = _phrases.Select(p => p.Start >= _completionEnd ? p with { Start = p.Start + shift } : p).ToArray();
                int caret = _caret >= _completionEnd ? _caret + shift : _caret;
                return new(shown, phrases, caret, view, _completionStart, label.Length);
            }
        }

        /// <summary>Replaces the line (the caret at its end, the menu closed).</summary>
        public void Reset(ChatText? line)
        {
            _text.Clear();
            _phrases.Clear();
            _completion = null;
            if (line != null)
            {
                _text.Append(line.Text);
                _phrases.AddRange(line.Phrases);
            }
            _caret = _text.Length;
        }

        public void Clear() => Reset(null);

        /// <summary>Types one character at the caret, unless it is not printable ASCII or the line is full; returns whether it did.</summary>
        public bool Insert(char c)
        {
            if (c < 0x20 || c > 0x7E || LengthAfter(1, 0) > MaxLengthFor(_caret == 0 ? c : _text[0])) return false;
            EditSpans(_caret, 0, 1);
            _text.Insert(_caret++, c);
            return true;
        }

        /// <summary>
        /// Typed text: while the menu is open it takes no typing (retail), but Space moves to the next row as Tab does;
        /// otherwise each character is typed (<see cref="Insert"/>).
        /// </summary>
        public void InsertText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_completion != null)
            {
                if (text == " ") MoveCompletion(1);
                return;
            }
            foreach (char c in text) Insert(c);
        }

        /// <summary>
        /// The completion keys (see the class): returns true when the key was the menu's. Any other key closes the menu and
        /// returns false, for the owner to handle.
        /// </summary>
        public bool HandleCompletionKey(GordianKey key, InputModifiers modifiers)
        {
            if ((modifiers & InputModifiers.Control) != 0) return false;
            if (key == GordianKey.Tab)
            {
                if (_completion == null) OpenCompletion();
                else MoveCompletion((modifiers & InputModifiers.Shift) != 0 ? -1 : 1);
                return true;
            }
            if (_completion == null) return false;
            // Escape puts the typed word back: the line never held the preview.
            if (key == GordianKey.Escape) { _completion = null; return true; }
            if (key is GordianKey.Up or GordianKey.Down) { MoveCompletion(key == GordianKey.Up ? -1 : 1); return true; }
            if (key is GordianKey.PageUp or GordianKey.PageDown) { PageCompletion(key == GordianKey.PageUp ? -1 : 1); return true; }
            if (key is GordianKey.Enter or GordianKey.NumPadEnter) { SelectCompletion(); return true; }
            if (key == GordianKey.Backspace && _completionCategory != null) { OpenCategories(_completionCategory); return true; }
            _completion = null;
            return false;
        }

        /// <summary>The editing keys: Backspace, Delete, Left, Right, Home, End. Returns whether the key was one.</summary>
        public bool HandleEditKey(GordianKey key)
        {
            switch (key)
            {
                case GordianKey.Backspace:
                    if (_caret > 0) { EditSpans(_caret - 1, 1, 0); _text.Remove(--_caret, 1); }
                    return true;
                case GordianKey.Delete:
                    if (_caret < _text.Length) { EditSpans(_caret, 1, 0); _text.Remove(_caret, 1); }
                    return true;
                case GordianKey.Left:
                    if (_caret > 0) _caret--;
                    return true;
                case GordianKey.Right:
                    if (_caret < _text.Length) _caret++;
                    return true;
                case GordianKey.Home:
                    _caret = 0;
                    return true;
                case GordianKey.End:
                    _caret = _text.Length;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The cap for a line with no phrase whose first character is <paramref name="first"/>.</summary>
        private int MaxLengthFor(char first) =>
            first == '/' && _phrases.Count == 0 && CommandMaxLength is { } command ? command : MaxLength;

        // The line's length with `addedChars` more characters and `addedLabel` more characters of a new phrase's label (0: none).
        private int LengthAfter(int addedChars, int addedPhraseLabel, int removedRange = 0)
        {
            int length = _text.Length + addedChars - removedRange;
            if (PhraseLength > 0)
            {
                foreach (var p in _phrases) length += PhraseLength - p.Length;
                if (addedPhraseLabel > 0) length += PhraseLength;
            }
            else length += addedPhraseLabel;
            return length;
        }

        // Editing any part of a phrase makes it plain text (official PlayOnline dictionary guide).
        private void EditSpans(int start, int removed, int added)
        {
            _completion = null;
            for (int i = _phrases.Count - 1; i >= 0; i--)
            {
                var p = _phrases[i];
                bool overlaps = removed > 0 ? start < p.Start + p.Length && start + removed > p.Start
                    : start > p.Start && start < p.Start + p.Length;
                if (overlaps) _phrases.RemoveAt(i);
                else if (p.Start >= start + removed) _phrases[i] = p with { Start = p.Start + added - removed };
            }
        }

        private IEnumerable<AutoTranslatePhrase> UsablePhrases => _catalog.Phrases.Where(p => p.Label.All(c => c >= 32 && c <= 126));

        private static StockUiChatInput.CompletionRow[] Sorted(IEnumerable<AutoTranslatePhrase> phrases)
        {
            var rows = phrases.Select(p => new StockUiChatInput.CompletionRow(p.Label, p.Key)).ToArray();
            Array.Sort(rows, (a, b) => StockUiChatInput.ComparePhrases(a.Label, b.Label));
            return rows;
        }

        private void OpenCompletion()
        {
            string text = _text.ToString();
            _completionStart = _completionEnd = _caret;
            _completionCategory = null;
            var usable = UsablePhrases.ToArray();
            // Longest word-boundary suffix with matches, including multi-word prefixes (a GordianXI choice: retail
            // completes only the last word).
            if (_caret > 0 && !char.IsWhiteSpace(text[_caret - 1]))
            {
                for (int start = 0; start < _caret; start++)
                {
                    if (!IsWordStart(text, start)) continue;
                    if (_phrases.Any(p => start < p.Start + p.Length && _caret > p.Start)) continue;
                    string prefix = text[start.._caret];
                    var rows = Sorted(usable.Where(p => p.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
                    if (rows.Length == 0) continue;
                    _completionStart = start;
                    _completion = new(true, Array.AsReadOnly(rows), 0);
                    // Only a unique prefix result is immediate; category browsing still needs confirmation.
                    if (rows.Length == 1) SelectCompletion();
                    return;
                }
                // No match: the category list stands in for the last word (retail), which Escape puts back.
                _completionStart = LastWordStart(text);
            }
            OpenCategories(null);
        }

        private static bool IsWordStart(string text, int start) => start == 0 || char.IsWhiteSpace(text[start - 1]) || text[start - 1] == '"';

        // The last word before the caret, not reaching back into a chosen phrase.
        private int LastWordStart(string text)
        {
            int start = _caret;
            while (start > 0 && !IsWordStart(text, start)) start--;
            foreach (var p in _phrases)
                if (p.Start < _caret && p.Start + p.Length > start) start = Math.Min(_caret, p.Start + p.Length);
            return start;
        }

        // The category list, in the dictionary's order, with `selected` highlighted.
        private void OpenCategories(string? selected)
        {
            var titles = UsablePhrases.Select(p => p.Category).Distinct().ToArray();
            var rows = titles.Select(c => new StockUiChatInput.CompletionRow(c, 0)).ToArray();
            _completionCategory = null;
            // An empty list is a missing dictionary; its notice is the menu's only row. Unresolved references are logged
            // when the dictionary loads (ResourceManager.AutoTranslate).
            _completion = new(true, Array.AsReadOnly(rows), Math.Max(0, Array.IndexOf(titles, selected)),
                rows.Length == 0 ? "Dictionary unavailable (English ROM/168/25)" : null);
        }

        // Tab, Space, Up and Down: one row, wrapping at both ends (retail).
        private void MoveCompletion(int delta)
        {
            if (_completion is not { Rows.Count: > 0 } view) return;
            _completion = view with { Selected = (view.Selected + delta + view.Rows.Count) % view.Rows.Count };
        }

        // PageUp and PageDown: a page of rows, stopping at the ends.
        private void PageCompletion(int pages)
        {
            if (_completion is not { Rows.Count: > 0 } view) return;
            _completion = view with { Selected = Math.Clamp(view.Selected + pages * StockUiChatInput.CompletionPage, 0, view.Rows.Count - 1) };
        }

        private void SelectCompletion()
        {
            if (_completion is not { Rows.Count: > 0 } view) return;
            var row = view.Rows[view.Selected];
            if (row.Key == 0)
            {
                var rows = Sorted(UsablePhrases.Where(p => p.Category == row.Label));
                _completion = new(true, Array.AsReadOnly(rows), 0);
                _completionCategory = row.Label;
                return;
            }
            int removed = _completionEnd - _completionStart;
            if (LengthAfter(0, row.Label.Length, removed) > MaxLength) return;
            int at = _completionStart;
            EditSpans(at, removed, row.Label.Length);
            _text.Remove(at, removed).Insert(at, row.Label);
            _phrases.Add(new(at, row.Label.Length, row.Key));
            _phrases.Sort((a, b) => a.Start.CompareTo(b.Start));
            _caret = at + row.Label.Length;
        }
    }
}

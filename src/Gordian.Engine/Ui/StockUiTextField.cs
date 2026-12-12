// src/Gordian.Engine/Ui/StockUiTextField.cs
using System;
using System.Text;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// A one-line text field a stock window edits in place (the macro editor's title and lines, a macro book's name; #339;
    /// an equipment set's Change Name, #400). While open it owns the keyboard as the chat input line does (the viewport
    /// feeds it keys and text): Enter keeps the text, and in the macro editor goes on typing in the field below
    /// (<see cref="EnterStep"/>); Escape keeps it too for a macro line (retail keeps a line on Escape:
    /// maintainer's retail check 2026-10-13) but drops it for Change Name (<see cref="EscapeKeepsText"/>, in-game B33);
    /// Up / Down keep the text and ask to move to the field above / below (<see cref="VerticalMoves"/>); a field that passes the
    /// game's keys on (<see cref="PassesGameKeys"/>, the Auction House's Price Set) leaves the arrows to the game input and lets
    /// "/" open the chat line. Printable ASCII only, cut at
    /// <see cref="MaxLength"/>. Accessed from the UI thread (keys, text) and the render thread (drawing), so state changes
    /// take a lock.
    /// </summary>
    public sealed class StockUiTextField
    {
        private readonly object _sync = new();
        private readonly StringBuilder _text = new();
        private int _caret;
        private Action<string, int>? _commit;

        /// <summary>True while the field is being edited.</summary>
        public bool IsOpen { get; private set; }

        /// <summary>What Escape (and the gamepad's cancel) does: keep the typed text (a macro line) or drop it and keep the old text (Change Name).</summary>
        public bool EscapeKeepsText { get; private set; } = true;

        /// <summary>Whether Up / Down keep the text and ask to move to the neighbouring field (the macro editor); off, they do nothing.</summary>
        public bool VerticalMoves { get; private set; } = true;

        /// <summary>
        /// Whether the game's keys are not the field's (Price Set, #944): <see cref="HandleKey"/> leaves the arrow keys (returns
        /// false) so the viewport hands them to the game input, where the window under the field steps its price (retail's Left x3,
        /// Up gives 1,000), and a typed "/" opens the chat line (<see cref="OpensChatWith"/>; retail opens it from Price Set, so
        /// "/logout" works there). Digits are still typed into the field, by the maintainer's choice (2026-12-10): retail's Price
        /// Set takes no typed digits.
        /// </summary>
        public bool PassesGameKeys { get; private set; }

        /// <summary>Whether a key whose symbol is <paramref name="keySymbol"/> opens the chat line instead of typing into the field (<see cref="PassesGameKeys"/>).</summary>
        public bool OpensChatWith(string? keySymbol) => IsOpen && PassesGameKeys && keySymbol == "/";

        /// <summary>
        /// Whether the open field takes the keyboard's keys and text: a field that passes the game's keys
        /// (<see cref="PassesGameKeys"/>) gives way to a chat line opened over it (<paramref name="chatOpen"/>); any other field
        /// keeps the keyboard.
        /// </summary>
        public bool OwnsKeyboard(bool chatOpen) => IsOpen && !(PassesGameKeys && chatOpen);

        /// <summary>
        /// The step Enter (and the gamepad's confirm, <see cref="Confirm"/>) passes on: 0 stays on the field; +1 asks to go on
        /// typing in the field below, as the macro editor's title and lines do (#1081, retail on local LSB 2026-12-11).
        /// </summary>
        public int EnterStep { get; private set; }

        /// <summary>Longest text the field takes.</summary>
        public int MaxLength { get; private set; }

        public string Text
        {
            get { lock (_sync) return _text.ToString(); }
        }

        public int Caret
        {
            get { lock (_sync) return _caret; }
        }

        /// <summary>Raised when the field opens or closes.</summary>
        public event Action<bool>? OpenChanged;

        /// <summary>
        /// Starts editing <paramref name="text"/> with the caret at its end. <paramref name="commit"/> gets the kept text and
        /// a step: <paramref name="enterStep"/> for Enter (0 for Escape), -1 / +1 for Up / Down. <paramref name="passGameKeys"/>
        /// leaves the arrow keys and "/" to the game (<see cref="PassesGameKeys"/>).
        /// </summary>
        public void Open(string text, int maxLength, Action<string, int> commit, bool escapeKeepsText = true, bool verticalMoves = true,
            bool passGameKeys = false, int enterStep = 0)
        {
            ArgumentNullException.ThrowIfNull(commit);
            lock (_sync)
            {
                EnterStep = enterStep;
                EscapeKeepsText = escapeKeepsText;
                VerticalMoves = verticalMoves;
                PassesGameKeys = passGameKeys;
                MaxLength = Math.Max(1, maxLength);
                _text.Clear();
                foreach (char c in text ?? string.Empty)
                {
                    if (_text.Length >= MaxLength) break;
                    if (c is >= ' ' and < (char)0x7F) _text.Append(c);
                }
                _caret = _text.Length;
                _commit = commit;
                IsOpen = true;
            }
            OpenChanged?.Invoke(true);
        }

        /// <summary>Escape / the gamepad's cancel: keeps or drops the text as <see cref="EscapeKeepsText"/> says.</summary>
        public void Escape()
        {
            if (EscapeKeepsText) Commit();
            else Cancel();
        }

        /// <summary>Drops the edit.</summary>
        public void Cancel()
        {
            lock (_sync)
            {
                if (!IsOpen) return;
                IsOpen = false;
                _commit = null;
            }
            OpenChanged?.Invoke(false);
        }

        /// <summary>Enter, or the gamepad's confirm: keeps the edit with the field's <see cref="EnterStep"/>.</summary>
        public void Confirm() => Commit(EnterStep);

        /// <summary>Keeps the edit, passing <paramref name="step"/> on.</summary>
        public void Commit(int step = 0)
        {
            Action<string, int>? commit;
            string text;
            lock (_sync)
            {
                if (!IsOpen) return;
                IsOpen = false;
                commit = _commit;
                _commit = null;
                text = _text.ToString();
            }
            OpenChanged?.Invoke(false);
            commit?.Invoke(text, step);
        }

        /// <summary>Types text at the caret (the platform's text input); characters past ASCII are dropped.</summary>
        public void InsertText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_sync)
            {
                if (!IsOpen) return;
                foreach (char c in text)
                {
                    if (c < 0x20 || c > 0x7E || _text.Length >= MaxLength) continue;
                    _text.Insert(_caret++, c);
                }
            }
        }

        /// <summary>
        /// Handles an editing key while open; returns false when closed, or for an arrow key of a field that passes the game's
        /// keys on (<see cref="PassesGameKeys"/>): the key then goes elsewhere.
        /// </summary>
        public bool HandleKey(GordianKey key, InputModifiers modifiers)
        {
            int commitStep = int.MinValue;
            bool escape = false;
            lock (_sync)
            {
                if (!IsOpen) return false;
                if (PassesGameKeys && key is GordianKey.Up or GordianKey.Down or GordianKey.Left or GordianKey.Right) return false;
                switch (key)
                {
                    case GordianKey.Enter or GordianKey.NumPadEnter: commitStep = EnterStep; break;
                    case GordianKey.Up when VerticalMoves: commitStep = -1; break;
                    case GordianKey.Down when VerticalMoves: commitStep = 1; break;
                    case GordianKey.Escape: escape = true; break;
                    case GordianKey.Backspace:
                        if (_caret > 0) _text.Remove(--_caret, 1);
                        break;
                    case GordianKey.Delete:
                        if (_caret < _text.Length) _text.Remove(_caret, 1);
                        break;
                    case GordianKey.Left:
                        if (_caret > 0) _caret--;
                        break;
                    case GordianKey.Right:
                        if (_caret < _text.Length) _caret++;
                        break;
                    case GordianKey.Home:
                        _caret = 0;
                        break;
                    case GordianKey.End:
                        _caret = _text.Length;
                        break;
                }
            }
            if (escape) Escape();
            else if (commitStep != int.MinValue) Commit(commitStep);
            return true;
        }
    }
}

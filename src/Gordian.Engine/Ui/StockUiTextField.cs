// src/Gordian.Engine/Ui/StockUiTextField.cs
using System;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Engine.Input;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// A one-line text field a stock window edits in place (the macro editor's title and lines, a macro book's name; #339;
    /// an equipment set's Change Name, #400). While open it owns the keyboard as the chat input line does (the viewport
    /// feeds it keys and text): Enter keeps the text; Escape keeps it too for a macro line (retail keeps a line on Escape:
    /// maintainer's retail check 2026-10-13) but drops it for Change Name (<see cref="EscapeKeepsText"/>, in-game B33);
    /// Up / Down keep the text and ask to move to the field above / below (<see cref="VerticalMoves"/>). Printable ASCII only, cut at
    /// <see cref="MaxLength"/>. A macro line (<see cref="OpenRich"/>, #388) also holds auto-translate phrases, chosen with Tab
    /// as in the chat input line (<see cref="StockUiPhraseLine"/>). Accessed from the UI thread (keys, text) and the render
    /// thread (drawing), so state changes take a lock.
    /// </summary>
    public sealed class StockUiTextField
    {
        private readonly object _sync = new();
        private readonly StockUiPhraseLine _line = new();
        private Action<ChatText, int>? _commit;
        private bool _rich;

        /// <summary>True while the field is being edited.</summary>
        public bool IsOpen { get; private set; }

        /// <summary>What Escape (and the gamepad's cancel) does: keep the typed text (a macro line) or drop it and keep the old text (Change Name).</summary>
        public bool EscapeKeepsText { get; private set; } = true;

        /// <summary>Whether Up / Down keep the text and ask to move to the neighbouring field (the macro editor); off, they do nothing.</summary>
        public bool VerticalMoves { get; private set; } = true;

        /// <summary>Longest text the field takes.</summary>
        public int MaxLength { get; private set; }

        public string Text
        {
            get { lock (_sync) return _line.Text; }
        }

        public int Caret
        {
            get { lock (_sync) return _line.Caret; }
        }

        /// <summary>The text with its auto-translate phrases (none unless opened with <see cref="OpenRich"/>).</summary>
        public ChatText RichText
        {
            get { lock (_sync) return _line.ToChatText(); }
        }

        /// <summary>True when the field takes auto-translate phrases (a macro line, <see cref="OpenRich"/>).</summary>
        public bool IsRich
        {
            get { lock (_sync) return _rich; }
        }

        /// <summary>A consistent snapshot for drawing: the text, phrases, caret and the completion menu.</summary>
        public StockUiChatInput.LineView View
        {
            get { lock (_sync) return _line.View; }
        }

        /// <summary>Raised when the field opens or closes.</summary>
        public event Action<bool>? OpenChanged;

        /// <summary>
        /// Starts editing <paramref name="text"/> with the caret at its end. <paramref name="commit"/> gets the kept text and
        /// a step: 0 for Enter, -1 / +1 for Up / Down.
        /// </summary>
        public void Open(string text, int maxLength, Action<string, int> commit, bool escapeKeepsText = true, bool verticalMoves = true)
        {
            ArgumentNullException.ThrowIfNull(commit);
            OpenCore(new ChatText(string.Empty), text ?? string.Empty, maxLength, 0, AutoTranslateCatalog.Empty, false,
                (line, step) => commit(line.Text, step), escapeKeepsText, verticalMoves);
        }

        /// <summary>
        /// Starts editing a line that holds auto-translate phrases (a macro line, #388), with the caret at its end: Tab completes
        /// from <paramref name="catalog"/> as the chat input line does, and a phrase counts <paramref name="phraseLength"/>
        /// towards <paramref name="maxLength"/>. <paramref name="commit"/> gets the kept line and a step (as <see cref="Open"/>).
        /// </summary>
        public void OpenRich(ChatText line, int maxLength, int phraseLength, AutoTranslateCatalog? catalog, Action<ChatText, int> commit,
            bool escapeKeepsText = true, bool verticalMoves = true)
        {
            ArgumentNullException.ThrowIfNull(line);
            ArgumentNullException.ThrowIfNull(commit);
            OpenCore(line, null, maxLength, phraseLength, catalog ?? AutoTranslateCatalog.Empty, true, commit, escapeKeepsText, verticalMoves);
        }

        private void OpenCore(ChatText line, string? plain, int maxLength, int phraseLength, AutoTranslateCatalog catalog, bool rich,
            Action<ChatText, int> commit, bool escapeKeepsText, bool verticalMoves)
        {
            lock (_sync)
            {
                EscapeKeepsText = escapeKeepsText;
                VerticalMoves = verticalMoves;
                MaxLength = Math.Max(1, maxLength);
                _rich = rich;
                _line.MaxLength = MaxLength;
                _line.PhraseLength = phraseLength;
                _line.Catalog = catalog;
                _line.Reset(line);
                if (plain != null) foreach (char c in plain) _line.Insert(c);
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

        /// <summary>Keeps the edit (Enter, or the gamepad's confirm).</summary>
        public void Commit(int step = 0)
        {
            Action<ChatText, int>? commit;
            ChatText text;
            lock (_sync)
            {
                if (!IsOpen) return;
                IsOpen = false;
                commit = _commit;
                _commit = null;
                text = _line.ToChatText();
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
                _line.InsertText(text);
            }
        }

        /// <summary>Handles an editing key while open; returns false when closed (the key goes elsewhere).</summary>
        public bool HandleKey(GordianKey key, InputModifiers modifiers)
        {
            int commitStep = int.MinValue;
            bool escape = false;
            lock (_sync)
            {
                if (!IsOpen) return false;
                // A macro line's auto-translate menu takes Tab, and its own keys while open (#388).
                if (_rich && _line.HandleCompletionKey(key, modifiers)) return true;
                switch (key)
                {
                    case GordianKey.Enter or GordianKey.NumPadEnter: commitStep = 0; break;
                    case GordianKey.Up when VerticalMoves: commitStep = -1; break;
                    case GordianKey.Down when VerticalMoves: commitStep = 1; break;
                    case GordianKey.Escape: escape = true; break;
                    default:
                        _line.HandleEditKey(key);
                        break;
                }
            }
            if (escape) Escape();
            else if (commitStep != int.MinValue) Commit(commitStep);
            return true;
        }
    }
}

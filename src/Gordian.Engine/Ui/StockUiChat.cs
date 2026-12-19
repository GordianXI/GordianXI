// src/Gordian.Engine/Ui/StockUiChat.cs
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The stock chat for one session: fills the log windows (<see cref="Log"/>) from incoming chat, system, combat
    /// and client messages in the retail line formats, and sends what is typed on the input line
    /// (<see cref="Input"/>) through the session's command dispatcher
    /// (<see cref="PlayerActionService.ExecuteCommandAsync"/>), echoing your own chat to the log as the server does
    /// not send it back.
    /// </summary>
    public sealed class StockUiChat
    {
        public StockUiChat()
        {
            Input.RichSubmitted += (line, mode) => _ = SubmitAsync(line, mode);
            // Over the full-screen log the line's Page Up / Page Down scroll it a page, not the hidden windows (#780).
            Input.ScrollRequested += (window, amount, pages) =>
            {
                if (FullLogOpen) ScrollFullLog(pages ? amount * Math.Max(1, FullLogPageLines - 1) : amount);
                else Log.Scroll(window, pages ? amount * Math.Max(1, PageSize(window) - 1) : amount);
            };
            Input.OpenChanged += open =>
            {
                if (!open) Log.ScrollToNewest();
            };
        }

        public StockUiChatLog Log { get; } = new();
        public StockUiChatInput Input { get; } = new();

        // Separate from TellTarget: outgoing tells and chatmode must not redirect Reply.
        private string _lastReceivedTell = string.Empty;

        /// <summary>Your character's name, for the echo of your own lines.</summary>
        public Func<string> CharacterName { get; set; } = () => string.Empty;

        /// <summary>Your character's server id: combat lines about it take the Font Colors "For Self" rows.</summary>
        public Func<uint> LocalPlayerId { get; set; } = () => 0;

        /// <summary>The zone you are in, for the area of your own yells.</summary>
        public Func<int> CurrentZoneId { get; set; } = () => 0;

        /// <summary>A zone's compact name (ROM/165/85: "LowJeuno", "BastokMark"), the area a yell line names; null when not known.</summary>
        public Func<int, string?>? ZoneCompactName { get; set; }

        /// <summary>
        /// Whether linkshell slot 1 or 2 holds a linkshell item. When it says no, <c>/l</c> or <c>/l2</c> is echoed, then
        /// refused with <see cref="NoLinkshellText"/> and nothing is sent (#1418). Null: no check.
        /// </summary>
        public Func<int, bool>? HasLinkshell { get; set; }

        /// <summary>
        /// What retail prints, in the error colour after echoing the line, for <c>/l</c> or <c>/l2</c> with nothing in that
        /// slot; the client sends nothing (local LSB, 2026-12-18 and 2026-12-19, #1418).
        /// </summary>
        public const string NoLinkshellText = "You do not have a linkshell item equipped.";

        /// <summary>Lines a log window shows (1 or 2), which is how far a page scroll moves.</summary>
        public Func<int, int> PageSize { get; set; } = _ => 8;

        /// <summary>Runs a typed line: the session's command dispatcher, with the chat mode's channel as the default.</summary>
        public Func<string, ChatSendKind, Task<PlayerActionResult>>? Execute { get; set; }

        public Func<ChatCommandResult, ChatText, Task<PlayerActionResult>>? ExecuteRich { get; set; }

        /// <summary>
        /// The refusal for a line the character can't use now, or null (<see cref="PlayerActionService.Refuse"/>,
        /// #843, #1043). A line with phrases is checked here, since it skips <see cref="Execute"/>, which checks its own.
        /// </summary>
        public Func<ChatCommandResult, PlayerActionResult?>? Refuse { get; set; }

        /// <summary>
        /// Sends a line holding auto-translate phrases. Resolves a canonical leading command phrase; preserves all
        /// chat-body identities. Chat, tells, <c>/echo</c> and server <c>!</c> commands carry phrases; any other
        /// command with a phrase is refused.
        /// </summary>
        public async Task SubmitAsync(ChatText line, ChatInputMode mode)
        {
            if (line.Phrases.Count == 0) { await SubmitAsync(line.Text, mode).ConfigureAwait(false); return; }
            string trimmed = line.Text.Trim();
            int start = line.Text.Length - line.Text.TrimStart().Length;
            var rich = line.Slice(start, trimmed.Length);
            // Only a complete leading verb whose identity resolves to this exact local dictionary
            // label is syntax. Never strip braces/Unicode or flatten body/recipient/action arguments.
            if (rich.Phrases.Count > 0 && rich.Phrases[0] is { Start: 0 } first
                && Input.Catalog.Resolve(first.Key) is { } canonical
                && canonical.Length == first.Length && canonical.StartsWith('/')
                && !System.Linq.Enumerable.Any(canonical, char.IsWhiteSpace)
                && rich.Text.StartsWith(canonical, StringComparison.Ordinal)
                && (rich.Text.Length == first.Length || char.IsWhiteSpace(rich.Text[first.Length])))
            {
                await SubmitAsync(new ChatText(rich.Text, System.Linq.Enumerable.Skip(rich.Phrases, 1)), mode).ConfigureAwait(false);
                return;
            }
            bool command = (trimmed.StartsWith('/') || trimmed.StartsWith('!'))
                && !System.Linq.Enumerable.Any(rich.Phrases, p => p.Start == 0);
            bool defaultTell = !command && mode == ChatInputMode.Tell;
            if (defaultTell)
            {
                if (string.IsNullOrEmpty(Input.TellTarget)) { Log.Add(ChatLogChannel.Error, "No one to send a tell to."); return; }
                string prefix = $"/tell {Input.TellTarget} ";
                rich = new ChatText(prefix + rich.Text, System.Linq.Enumerable.Select(rich.Phrases, p => p with { Start = p.Start + prefix.Length }));
            }
            var parsed = command || defaultTell ? ChatCommandRouter.Parse(rich.Text, SendKindOf(mode))
                : new ChatCommandResult { Kind = ChatCommandResultKind.SendChat, SpeechKind = SendKindOf(mode), Message = rich.Text };
            if (Refuse?.Invoke(parsed) is { } refused) { Log.Add(ChatLogChannel.Error, refused.Message); return; }
            // A spell, ability, item or mount named by a phrase (/ma {Stone} <t>, #388): the command takes the phrase's name.
            if (command && NamesAnAction(parsed.Kind))
            {
                string? flat = NamePhrases(rich, out string? error);
                if (flat == null || ChatCommandRouter.Parse(flat, SendKindOf(mode)).Kind != parsed.Kind)
                { Log.Add(ChatLogChannel.Error, error ?? "Auto-translate phrases are supported in chat message bodies only."); return; }
                await SubmitAsync(flat, mode).ConfigureAwait(false);
                return;
            }
            // A server !command keeps the phrases in its arguments: LSB's !zone reads a zone name phrase's marker bytes (#779).
            bool serverCommand = parsed.Kind == ChatCommandResultKind.ServerCommand;
            if (parsed.Kind is not (ChatCommandResultKind.SendChat or ChatCommandResultKind.SendTell or ChatCommandResultKind.LocalEcho)
                    && !serverCommand
                || !rich.Text.EndsWith(parsed.Message, StringComparison.Ordinal))
            { Log.Add(ChatLogChannel.Error, "Auto-translate phrases are supported in chat message bodies only."); return; }
            var body = rich.Slice(rich.Text.Length - parsed.Message.Length, parsed.Message.Length);
            if (body.Phrases.Count != line.Phrases.Count)
            { Log.Add(ChatLogChannel.Error, "A phrase cannot be used as a command or recipient."); return; }
            try
            {
                // A !command goes out as typed, as on the plain-text path.
                if (ExpandTokens is { } expand && !serverCommand) body = body.TransformPlain(expand);
                // Check after expansion, before any send; no marker or multibyte text is truncated.
                body.Encode(new byte[128]);
                if (parsed.Kind == ChatCommandResultKind.LocalEcho) { AddPhraseLine(ChatLogChannel.Echo, body.Display, body); return; }
                if (LacksLinkshell(parsed))
                {
                    AddPhraseLine(ChannelOf(parsed.SpeechKind), FormatOutgoing(parsed.SpeechKind, CharacterName(), body.Display), body);
                    Log.Add(ChatLogChannel.Error, NoLinkshellText);
                    return;
                }
                if (ExecuteRich == null) { Log.Add(ChatLogChannel.Error, "Auto-translate sending is unavailable."); return; }
                var result = await ExecuteRich(parsed, body).ConfigureAwait(false);
                if (!result.Success) { Log.Add(ChatLogChannel.Error, result.Message); return; }
                if (parsed.Kind == ChatCommandResultKind.SendTell)
                {
                    string recipient = PlayerName(parsed.Recipient);
                    Input.TellTarget = recipient;
                    AddPhraseLine(ChatLogChannel.Tell, $">>{recipient} : {body.Display}", body);
                }
                else AddPhraseLine(ChannelOf(parsed.SpeechKind), FormatOutgoing(parsed.SpeechKind, CharacterName(), body.Display, OwnArea(parsed.SpeechKind)), body);
                if (!command && mode == ChatInputMode.Shout) Input.SetMode(ChatInputMode.Say);
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.EncoderFallbackException)
            { Log.Add(ChatLogChannel.Error, "Chat cannot be encoded within the 127-byte content limit."); }
            catch (Exception ex)
            { GordianLog.Error(LogCategories.ChatUi, "Auto-translate send failed.", ex); Log.Add(ChatLogChannel.Error, "Could not send chat."); }
        }

        /// <summary>
        /// The commands whose arguments name a spell, ability, weapon skill, item or mount, which an auto-translate phrase can
        /// stand for (#388): retail's macros write <c>/ma {Stone} &lt;t&gt;</c> (the maintainer's retail capture, 2026-12-09).
        /// </summary>
        public static bool NamesAnAction(ChatCommandResultKind kind) => kind is ChatCommandResultKind.CombatCast
            or ChatCommandResultKind.CombatWeaponskill or ChatCommandResultKind.CombatJobAbility or ChatCommandResultKind.ItemUse
            or ChatCommandResultKind.Equip or ChatCommandResultKind.Mount or ChatCommandResultKind.Recast;

        /// <summary>
        /// A command line with each phrase replaced by the name the dictionary gives its code, in quotes when the name has a
        /// space and the phrase is not already quoted (<c>/ma {Cure II} &lt;t&gt;</c> is <c>/ma "Cure II" &lt;t&gt;</c>). Null, with
        /// <paramref name="error"/>, when a phrase's label is not the dictionary's name for its code (an identity the
        /// dictionary does not vouch for gains no command authority) or a name holds command syntax (quotes, angle brackets, or
        /// a leading <c>/</c> or <c>!</c>: a command phrase is never a spell's name).
        /// </summary>
        public string? NamePhrases(ChatText line, out string? error)
        {
            ArgumentNullException.ThrowIfNull(line);
            error = null;
            var text = new System.Text.StringBuilder(line.Text.Length + 2 * line.Phrases.Count);
            int pos = 0;
            foreach (var phrase in line.Phrases)
            {
                string? name = Input.Catalog.Resolve(phrase.Key);
                if (name == null || !line.Text.AsSpan(phrase.Start, phrase.Length).SequenceEqual(name)
                    || name.IndexOfAny(['"', '<', '>']) >= 0 || name.StartsWith('/') || name.StartsWith('!'))
                {
                    error = "This auto-translate phrase cannot name a command's target.";
                    return null;
                }
                text.Append(line.Text, pos, phrase.Start - pos);
                bool quoted = phrase.Start > 0 && line.Text[phrase.Start - 1] == '"';
                bool quote = !quoted && System.Linq.Enumerable.Any(name, char.IsWhiteSpace);
                if (quote) text.Append('"').Append(name).Append('"');
                else text.Append(name);
                pos = phrase.Start + phrase.Length;
            }
            text.Append(line.Text, pos, line.Text.Length - pos);
            return text.ToString();
        }

        /// <summary>
        /// Opens the input line for a key pressed in gameplay, returning true when it did (the key is then the
        /// line's, not the character's): Space in every layout, or a key the profile binds to
        /// <see cref="InputAction.OpenChat"/> (the slash key, and Space in the Full layout). The character the chat
        /// key types (<paramref name="keySymbol"/>, the slash) starts the new line; Space's is not typed.
        /// Space opens the line whatever else is up: a target, the engaged command menu or any other menu, the
        /// sub-target cursor, an event dialog, a selected log or the full-screen log all stay as they were under it
        /// (retail Compact layout on LSB, 2026-12-03, #780). The Compact layouts' Space Confirm is reached only while the
        /// stock chat is hidden or an event's message mode hides the log (the caller does not ask then). Enter never opens
        /// the line: in every layout it is Confirm, which targets the closest thing when nothing is targeted (retail,
        /// #673).
        /// A layout that overrides <see cref="InputAction.OpenChat"/>, or the action the pressed key carries, turns the
        /// built-in Space off (a migrated legacy profile keeps exactly its own chat keys, #669).
        /// </summary>
        public bool TryOpen(GordianKey key, InputModifiers modifiers, InputProfile? profile, string? keySymbol = null)
        {
            if (Input.IsOpen) return false;
            if (profile != null && profile.TryGetAction(new InputChord(key, modifiers), out var shortcut)
                && shortcut is InputAction.OpenPartyChat or InputAction.OpenSayChat or InputAction.OpenLinkshellChat or InputAction.OpenTellChat or InputAction.ReplyToTell)
            {
                Input.SetMode(shortcut switch
                {
                    InputAction.OpenPartyChat => ChatInputMode.Party,
                    InputAction.OpenLinkshellChat => ChatInputMode.Linkshell,
                    InputAction.OpenTellChat or InputAction.ReplyToTell => ChatInputMode.Tell,
                    _ => ChatInputMode.Say,
                });
                Input.Open();
                if (shortcut == InputAction.OpenTellChat) Input.InsertText("/tell ");
                if (shortcut == InputAction.ReplyToTell)
                    Input.InsertText(_lastReceivedTell.Length == 0 ? "/tell " : $"/tell {_lastReceivedTell} ");
                return true;
            }
            bool explicitChat = profile?.KeyboardLayout is { Supported: true } keyboard
                && (keyboard.Overrides.ContainsKey(nameof(InputAction.OpenChat))
                    || (profile.TryGetAction(new InputChord(key, modifiers), out var custom)
                        && keyboard.Overrides.ContainsKey(custom.ToString())));
            bool open = !explicitChat && modifiers == InputModifiers.None && key == GordianKey.Space;
            if (!open && profile != null)
            {
                var chord = new InputChord(key, modifiers);
                foreach (var bound in profile.GetChords(InputAction.OpenChat))
                {
                    if (bound.Equals(chord)) open = true;
                }
            }
            if (!open) return false;
            if (key == GordianKey.Space)
            {
                Input.Open(" ");
                return true;
            }
            Input.Open();
            if (StockUiChatInput.IsTypedSymbol(keySymbol))
            {
                Input.InsertKeySymbol(keySymbol!);
            }
            return true;
        }

        /// <summary>
        /// Opens Full-size chat for an ordinary typing key, without synthesizing its character. The caller must
        /// leave the press unhandled for platform TextInput (layout, Shift and Caps Lock) and keep it out of gameplay.
        /// Uses the shared profile's layout, never the obsolete per-character Keyboard Size value.
        /// A legacy factory profile without provenance retains its named layout for direct callers.
        /// </summary>
        public bool TryOpenForTyping(GordianKey key, InputModifiers modifiers, InputProfile? profile)
        {
            if (Input.IsOpen || (modifiers & ~InputModifiers.Shift) != 0) return false;
            // Full-size reserves the numeric keypad, navigation, function keys and modifier shortcuts for gameplay.
            if (key is not (>= GordianKey.A and <= GordianKey.Z or >= GordianKey.D0 and <= GordianKey.D9
                or >= GordianKey.OemTilde and <= GordianKey.OemSlash)) return false;
            bool full = profile?.KeyboardLayout is { Supported: true } keyboard
                ? keyboard.Mode == KeyboardMode.Full
                : profile?.KeyboardLayout == null && profile?.Name.StartsWith("Full", StringComparison.OrdinalIgnoreCase) == true;
            if (!full) return false;
            if (profile?.KeyboardLayout is { Supported: true } layout
                && profile.TryGetAction(new InputChord(key, modifiers), out var action)
                && layout.Overrides.ContainsKey(action.ToString())) return false;
            Input.Open();
            return true;
        }

        /// <summary>
        /// Splits the log into two windows (config "Log Window Multi-window" not OFF), which also offers Window 2 in
        /// the chat-mode list.
        /// </summary>
        public void SetMultiWindow(bool multiWindow)
        {
            Log.MultiWindow = multiWindow;
            if (SelectedLogWindow > 1) SelectedLogWindow = 1;
            if (!HasFullLogTab(FullLogTab)) (FullLogTab, FullLogScroll) = (StockUiLogTab.Window1, 0);
        }

        /// <summary>
        /// Whether the full-screen log shows <paramref name="tab"/>: every tab but Window 2, which shows only while the log is
        /// split (retail with Multi-window off, 2026-12-11, #1083).
        /// </summary>
        public bool HasFullLogTab(StockUiLogTab tab) => tab != StockUiLogTab.Window2 || Log.MultiWindow;

        /// <summary>
        /// 1 while the log is selected, 0 otherwise. Retail's selection cycle (keypad +, gamepad Y; the maintainer's
        /// comparison 2026-10-04): the first press selects the log, both windows at once (they open to their maximum
        /// lines and are drawn opaque), the second the status icons (to cancel a status), the third ends it. While
        /// the log is selected Up/Down scroll Window 1 a line and Confirm opens the full-screen log.
        /// </summary>
        public int SelectedLogWindow { get; set; }

        /// <summary>Whether the log (both windows) is selected.</summary>
        public bool IsLogSelected => SelectedLogWindow != 0;

        /// <summary>Icons per row of the status icon grid ("buff": nine per row, 26 px apart).</summary>
        public const int StatusIconsPerRow = 9;

        /// <summary>Your character's status ids in icon order (the "buff" grid's), for the status-icon step of the cycle.</summary>
        public Func<IReadOnlyList<ushort>> StatusIds { get; set; } = () => Array.Empty<ushort>();

        /// <summary>Asks the server to cancel a status (C2S 0x0F1, <see cref="PlayerActionService.CancelBuffAsync"/>).</summary>
        public Action<ushort>? CancelStatus { get; set; }

        private Func<ushort, string?>? _statusName;
        private Func<ushort, StatusInfo?>? _statusInfo;

        /// <summary>A status's name as the log words it (d_msg ROM/180/102: "weight", "Protect"), or null; set by the HUD.</summary>
        public Func<ushort, string?>? StatusName
        {
            get => _statusName;
            set
            {
                _statusName = value;
                _statusHelp = null;
            }
        }

        /// <summary>A status's help line and whether it can be cancelled (<see cref="StatusInfoTable"/>), or null; set by the HUD.</summary>
        public Func<ushort, StatusInfo?>? StatusInfo
        {
            get => _statusInfo;
            set
            {
                _statusInfo = value;
                _statusHelp = null;
            }
        }

        /// <summary>
        /// The status icon under a screen point (the index into <see cref="StatusIds"/>), or -1: the icons as the HUD last drew
        /// them, for the mouse (#952).
        /// </summary>
        public Func<float, float, int>? StatusIconAt { get; set; }

        /// <summary>Whether the status icons are the selection (the second step of the keypad + cycle).</summary>
        private bool _statusSelected;

        /// <summary>
        /// The cursor's slot on the status icons, kept when the selection ends: retail opens the next selection on the same
        /// index, not on the first icon (#952, the maintainer's retail check 2026-12-08).
        /// </summary>
        private int _statusSlot;

        /// <summary>The index of the status icon under the selection cursor, -1 when none is selected.</summary>
        public int SelectedStatusIcon
        {
            get
            {
                if (!_statusSelected) return -1;
                int count = StatusIds().Count;
                if (count == 0)
                {
                    // The last icon went away: the selection ends. Left pending, it came back with the next icon (often one
                    // gained in combat) and silently took the arrows / d-pad and blocked the macro palettes (#339 round 2).
                    _statusSelected = false;
                    return -1;
                }
                // The selected icon wore off from the end of the row: the cursor moves to the new last icon and stays there
                // when another icon comes (retail, #952).
                if (_statusSlot >= count) _statusSlot = count - 1;
                return _statusSlot;
            }
        }

        /// <summary>
        /// Whether the status icons are selected and the selection has the keys (#952): no menu but the engaged command menu,
        /// no sub-target cursor (<paramref name="subTargeting"/>) and no input line over it
        /// (<see cref="StockUiMenuController.LeaveSelectionTheKeys"/>). The help bar, the pointer and the mouse follow it.
        /// </summary>
        public bool StatusSelectionHasKeys(StockUiMenuController? menus, bool subTargeting) =>
            SelectedStatusIcon >= 0 && !Input.IsOpen && StockUiMenuController.LeaveSelectionTheKeys(menus, subTargeting);

        /// <summary>The last help built (<see cref="SelectedStatusHelp"/>, read every frame) and the status it is for.</summary>
        private (ushort Id, StockUiStatusHelp Help)? _statusHelp;

        /// <summary>
        /// The help bar for the selected status icon (#952): its name, capitalised as retail's bar shows it ("Weight" for the
        /// log's "weight"), and its one-line effect from the status resource DAT; null with no icon selected. Retail shows no
        /// timer here: the time left stays under the icon.
        /// </summary>
        public StockUiStatusHelp? SelectedStatusHelp
        {
            get
            {
                int index = SelectedStatusIcon;
                var ids = StatusIds();
                if (index < 0 || index >= ids.Count) return null;
                ushort id = ids[index];
                if (_statusHelp is { } cached && cached.Id == id) return cached.Help;
                var help = new StockUiStatusHelp(StockUiStatusHelp.HelpName(StatusName?.Invoke(id)), StatusInfo?.Invoke(id)?.Description ?? string.Empty);
                _statusHelp = (id, help);
                return help;
            }
        }

        /// <summary>Whether the log, a status icon or the full-screen log is selected (the menu keys are then the selection's).</summary>
        public bool IsSelecting => SelectedLogWindow != 0 || SelectedStatusIcon >= 0 || FullLogOpen;

        /// <summary>
        /// True while an exclusive view covers the screen (the full-screen log): the open menus (the target command menu,
        /// which stays up while engaged, being the only one that can be) are not drawn and take no input until it closes, then
        /// come back as they were (#339 round 5). The full log only opens with no menu or that command menu open; the input
        /// tick gives it the keys before the menus.
        /// </summary>
        public bool HidesMenus => FullLogOpen;

        /// <summary>
        /// The full-screen log (the <c>fulllog</c> window with <c>fep</c> tabs; retail capture 2026-10-04): opened
        /// with Confirm while the log is selected, its tabs cycled with keypad + / gamepad Y, closed with Cancel.
        /// </summary>
        public bool FullLogOpen { get; private set; }

        /// <summary>The full-screen log's tab (Window 1, Window 2 when split, then the chat types in retail's order).</summary>
        public StockUiLogTab FullLogTab { get; private set; }

        /// <summary>How many lines the full-screen log is scrolled back from the tab's newest.</summary>
        public int FullLogScroll { get; private set; }

        /// <summary>Lines the full-screen log shows at once (set by the HUD), which is how far a page moves.</summary>
        public int FullLogPageLines { get; set; } = 20;

        /// <summary>
        /// The next step of the selection cycle: the log, the status icons when there are any, then none; with the
        /// full-screen log open, its next tab (wrapping, and passing over Window 2 while the log is not split).
        /// </summary>
        public void CycleLogWindow()
        {
            if (FullLogOpen)
            {
                int count = Enum.GetValues<StockUiLogTab>().Length;
                do FullLogTab = (StockUiLogTab)(((int)FullLogTab + 1) % count);
                while (!HasFullLogTab(FullLogTab));
                FullLogScroll = 0;
                return;
            }
            if (_statusSelected)
            {
                _statusSelected = false;
                return;
            }
            if (SelectedLogWindow == 0)
            {
                SelectedLogWindow = 1;
                return;
            }
            SelectedLogWindow = 0;
            Log.ScrollToNewest();
            _statusSelected = StatusIds().Count > 0;
        }

        /// <summary>Confirm while the log is selected: opens the full-screen log on its first tab (Window 1).</summary>
        public void OpenFullLog()
        {
            if (!IsLogSelected) return;
            FullLogOpen = true;
            FullLogTab = StockUiLogTab.Window1;
            FullLogScroll = 0;
        }

        /// <summary>Cancel in the full-screen log: closes it, back to the selected log.</summary>
        public void CloseFullLog()
        {
            FullLogOpen = false;
            FullLogScroll = 0;
        }

        /// <summary>Scrolls the full-screen log back (positive) or forward (negative) by lines, within the tab's history.</summary>
        public void ScrollFullLog(int lines)
        {
            if (!FullLogOpen) return;
            int total = Log.CopyTab(FullLogTab, 0, 0, _scratch);
            FullLogScroll = Math.Clamp(FullLogScroll + lines, 0, Math.Max(0, total - 1));
        }

        private readonly List<ChatLogLine> _scratch = new();

        /// <summary>Releases the selection (log window or status icon); a log window returns to the newest lines.</summary>
        /// <summary>
        /// How many times the player has asked the log windows to give back a line at once (Cancel with nothing targeted
        /// and no menu open; maintainer report, 2026-10-19). <see cref="StockUiLogSizing"/> acts on each new request.
        /// </summary>
        public long LogShrinkRequests { get; private set; }

        /// <summary>Asks reactive log windows to drop one line now.</summary>
        public void RequestLogShrink() => LogShrinkRequests++;

        public void ReleaseLogWindow()
        {
            SelectedLogWindow = 0;
            _statusSelected = false;
            FullLogOpen = false;
            FullLogScroll = 0;
            Log.ScrollToNewest();
        }

        /// <summary>
        /// Moves the status cursor (retail, #952): left / right an icon, running on from the end of a row into the next and
        /// wrapping from the last icon to the first and back; up / down the same column of the other rows of the nine-wide
        /// grid, wrapping from the bottom row to the top, onto the last icon when the column is past the end of a short row.
        /// </summary>
        public void MoveStatusSelection(int dx, int dy)
        {
            int index = SelectedStatusIcon;
            if (index < 0) return;
            int count = StatusIds().Count;
            if (dx != 0)
            {
                _statusSlot = ((index + dx) % count + count) % count;
                return;
            }
            if (dy == 0) return;
            int rows = (count + StatusIconsPerRow - 1) / StatusIconsPerRow;
            int row = ((index / StatusIconsPerRow + dy) % rows + rows) % rows;
            _statusSlot = Math.Min(row * StatusIconsPerRow + index % StatusIconsPerRow, count - 1);
        }

        /// <summary>
        /// Confirm on a selected status icon: asks the server to cancel that status at once, with no prompt, when it is one the
        /// player can cancel (retail: Shell wears off, Slow does nothing; #952). The cursor keeps its slot, so it lands on the
        /// next icon once the effect is gone. Returns the status id asked for, or null.
        /// </summary>
        public ushort? ConfirmStatusSelection()
        {
            int index = SelectedStatusIcon;
            var ids = StatusIds();
            if (index < 0 || index >= ids.Count) return null;
            ushort id = ids[index];
            // With no status data (no install), the server decides.
            if (StatusInfo?.Invoke(id) is { CanCancel: false }) return null;
            CancelStatus?.Invoke(id);
            return id;
        }

        private Action<CombatMessageRecord>? _battleMessage;

        /// <summary>
        /// Prints a battle message as the server's S2C 0x029 is printed: the server's, and the action pre-check's refusals,
        /// which repeat the server's lines (<c>PlayerActionService.LocalBattleMessage</c>, #627). Nothing before
        /// <see cref="Attach"/>.
        /// </summary>
        public void AddBattleMessage(CombatMessageRecord record) => _battleMessage?.Invoke(record);

        /// <summary>The mouse buttons whose press the status selection took, so their release is not game input either.</summary>
        private bool _statusLeftPressed, _statusRightPressed;

        /// <summary>
        /// The pointer moved while the status icons are selected: over an icon, the cursor jumps to it and the help bar follows
        /// (#952, retail with either Mouse Control type). Outside the selection the icons do nothing of their own.
        /// </summary>
        public void OnStatusMouseMove(float x, float y)
        {
            if (SelectedStatusIcon < 0 || StatusIconAt?.Invoke(x, y) is not { } index) return;
            if (index >= 0 && index < StatusIds().Count) _statusSlot = index;
        }

        /// <summary>
        /// A mouse press while the status icons are selected (#952): a left press on an icon selects it and confirms it, as
        /// Confirm does; a right press anywhere ends the selection, as Cancel does. Returns true when it took the press. A left
        /// press off the icons, and every press outside the selection, is left to the game.
        /// </summary>
        public bool OnStatusMouseDown(MouseButton button, float x, float y)
        {
            if (SelectedStatusIcon < 0) return false;
            if (button == MouseButton.Right)
            {
                ReleaseLogWindow();
                _statusRightPressed = true;
                return true;
            }
            if (button != MouseButton.Left || StatusIconAt?.Invoke(x, y) is not { } index || index < 0 || index >= StatusIds().Count) return false;
            _statusSlot = index;
            ConfirmStatusSelection();
            _statusLeftPressed = true;
            return true;
        }

        /// <summary>A mouse release: true when its press was the status selection's (<see cref="OnStatusMouseDown"/>).</summary>
        public bool OnStatusMouseUp(MouseButton button)
        {
            bool taken;
            if (button == MouseButton.Left)
            {
                taken = _statusLeftPressed;
                _statusLeftPressed = false;
            }
            else if (button == MouseButton.Right)
            {
                taken = _statusRightPressed;
                _statusRightPressed = false;
            }
            else taken = false;
            return taken;
        }

        /// <summary>Subscribes the log to a session's message sources.</summary>
        /// <param name="entityTakesArticle">Whether an entity's name takes "the" in battle messages (a monster's or a player's pet's without NamedFlag), or null.</param>
        /// <param name="entityIsFemale">An entity's sex for the "[his/her]" of battle messages (null when not known: "his"), or null.</param>
        public void Attach(ChatPacketModule chat, PartyState party, CombatState combat, StockUiMenuController menus,
            Func<uint, string?> resolveEntityName, Func<uint, bool>? entityTakesArticle = null, Func<uint, bool?>? entityIsFemale = null)
        {
            chat.ChatMessageReceived += OnChatMessage;
            // Each line in the colour retail gives it (StandardMessages.FormatLines).
            chat.SystemMessageReceived += msg =>
            {
                if (HidesSystemMessage(msg.MessageId)) return;
                foreach (var line in StandardMessages.FormatLines(msg, DateTime.Now)) Log.Add(line);
            };
            chat.LinkshellMessageReceived += msg =>
            {
                var channel = msg.Slot == LinkshellSlot.LS1 ? ChatLogChannel.Linkshell : ChatLogChannel.Linkshell2;
                foreach (string line in LinkshellMessageLines(msg)) Log.Add(channel, line);
            };
            // The server message (S2C 0x04D fragments, asked for at login and by /servmes), one log line per text line.
            chat.ServerMessageReceived += message =>
            {
                foreach (string line in SplitServerMessage(message)) Log.Add(ChatLogChannel.ServerMessage, line);
            };
            party.InviteReceived += invite =>
                Log.Add(ChatLogChannel.System, InviteLine(invite.InviterName));
            combat.ActionExecuted += record =>
            {
                // Each line takes its Font Colors row and Log page type from what it reports and whom (StockUiCombatLog).
                uint me = LocalPlayerId();
                foreach (var line in CombatLogFormatter.FormatActionLines(record, resolveEntityName, entityTakesArticle: entityTakesArticle, entityIsFemale: entityIsFemale))
                {
                    // A reaction's line is about the target; the filter takes the action's own actor and target.
                    bool reaction = line.Part == CombatLogLinePart.Reaction;
                    if (HidesBattleLine(line.MessageId, reaction ? line.TargetId : line.ActorId, reaction ? line.ActorId : line.TargetId)) continue;
                    Log.Add(StockUiCombatLog.LineFor(line, me, DateTime.Now));
                }
            };
            _battleMessage = record =>
            {
                if (HidesBattleLine(record.MessageId, record.CasterId, record.TargetId)) return;
                // A message may span lines (a monster check prints its level, then its defense and evasion).
                uint me = LocalPlayerId();
                foreach (var line in CombatLogFormatter.FormatBattleMessageLines(record, resolveEntityName, entityTakesArticle: entityTakesArticle, entityIsFemale: entityIsFemale))
                {
                    if (line.Text.Length > 0) Log.Add(StockUiCombatLog.LineFor(line, record.MessageId, record.CasterId, record.TargetId, me, DateTime.Now));
                }
            };
            combat.BattleMessageReceived += AddBattleMessage;
            menus.NoticePosted += message => Log.Add(ChatLogChannel.Notice, message);
            menus.EchoPosted += message => Log.Add(ChatLogChannel.Echo, message);
            menus.TintedNoticePosted += (message, tint) => Log.Add(new ChatLogLine(ChatLogChannel.Notice, message, DateTime.Now) { Tint = tint });
            menus.ErrorPosted += message => Log.Add(ChatLogChannel.Error, message);
            menus.ReplyPosted += message => Log.Add(new ChatLogLine(ChatLogChannel.System, message, DateTime.Now, StockUiFontColorId.BasicSystem));
            menus.TableLinePosted += (code, message) => Log.Add(StandardMessages.TableLine(code, ChatLogText.Plain(message), DateTime.Now));
            menus.SystemPosted += message => Log.Add(new ChatLogLine(ChatLogChannel.System, message, DateTime.Now, StockUiFontColorId.StandardBattle, ChatLogType.StandardBattle));
        }

        /// <summary>
        /// The log lines of a server message: split at line breaks (LandSandBoat's setting may hold <c>\n</c>, <c>\r\n</c>
        /// or the FFXI line break 0x07), trailing blank lines dropped. PROVISIONAL: retail's exact presentation (banner,
        /// colour row) is not checked; the lines use the server message colour (<see cref="ChatLogChannel.ServerMessage"/>).
        /// </summary>
        public static IReadOnlyList<string> SplitServerMessage(string message)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(message)) return lines;
            foreach (string raw in message.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\a', '\n').Split('\n'))
            {
                lines.Add(raw.TrimEnd());
            }
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines;
        }

        /// <summary>
        /// The line retail prints above every system message of kinds 6 and 7 (one banner per packet, same channel).
        /// Seen in the maintainer's retail Windower chat logs: LSB GM command replies (kind 6, e.g. "Key item 3 was
        /// given to ...", Gemini 2026-10-03 17:09:09) and retail maintenance notices; kind 29 lines ("... now has
        /// learned 25 of 835 spells.") have none.
        /// </summary>
        public const string SystemMessageBanner = "----== SystemMessage ==----";

        /// <summary>
        /// Formats an <c>Attr</c> 0x08 message (a DAT message reference) into its log lines, or null when its table
        /// cannot be read. Set by the event dialog controller, which owns the message tables and formatter.
        /// </summary>
        public Func<ChatMessage, IReadOnlyList<string>?>? FormattedMessageResolver { get; set; }

        /// <summary>
        /// Whether the character's Chat Filters hide another player's line on <paramref name="channel"/> (the row is ON;
        /// <see cref="StockUiConfigPages.HidesOthers"/>). Your own chat is never hidden; your own emote lines are, as on retail.
        /// </summary>
        public bool HidesOthers(ChatLogChannel channel) =>
            Settings() is { } settings && StockUiConfigPages.HidesOthers(channel, settings.MessageFilter1, settings.MessageFilter2);

        /// <summary>Who an entity is to the player, for the Chat Filters' battle rows (<see cref="StockUiBattleFilter"/>).</summary>
        public Func<uint, BattleFilterSide>? BattleSideOf { get; set; }

        /// <summary>
        /// Whether the Chat Filters hide a battle message between these two. Only the log line goes: the action still plays,
        /// sounds and changes state, as those follow the packet's own events.
        /// </summary>
        private bool HidesBattleLine(ushort messageId, uint actorId, uint targetId)
        {
            if (Settings() is not { } settings) return false;
            // A Trust speaking has its own row, whoever called it.
            if (messageId == StockUiCombatLog.TrustPartyMessageId) return (settings.MessageFilter2 & (uint)ChatFilter2.MessagesFromAlterEgos) != 0;
            return BattleSideOf is { } sideOf
                && StockUiBattleFilter.Hides(messageId, sideOf(actorId), sideOf(targetId), settings.MessageFilter1, settings.MessageFilter2);
        }

        /// <summary>
        /// Whether the System Lv. rows hide a system message (S2C 0x009): each level hides its own lines and those
        /// of the levels under it (<see cref="StockUiConfigPages.SystemLevelHiding"/>).
        /// </summary>
        public bool HidesSystemMessage(ushort messageId) =>
            StockUiConfigPages.SystemLevelHiding(messageId) is > 0 and var level
            && Settings() is { } settings && settings.GetValue(StockUiSettingKey.SystemMessageFilterLevel) >= level;

        /// <summary>True for the kinds retail heads with <see cref="SystemMessageBanner"/>.</summary>
        public static bool HasSystemBanner(ChatMessageType type) => type is ChatMessageType.System1 or ChatMessageType.System2;

        /// <summary>
        /// Logs an incoming chat line unless the Chat Filters hide its channel (<see cref="HidesOthers"/>). System kinds 6 and 7 get
        /// the retail banner line first; a DAT message reference (<c>Attr</c> 0x08) is formatted from its table, and
        /// dropped (never shown as its raw value list) when the table is not available.
        /// </summary>
        public void OnChatMessage(ChatMessage msg)
        {
            var channel = ChannelOf(msg.Type);
            if (!string.Equals(msg.Sender, CharacterName(), StringComparison.OrdinalIgnoreCase) && HidesOthers(channel))
                return;
            if (channel == ChatLogChannel.Tell && !string.IsNullOrEmpty(msg.Sender))
                Input.TellTarget = _lastReceivedTell = msg.Sender;

            IReadOnlyList<string>? lines = null;
            if (msg.Formatted is { } reference)
            {
                lines = FormattedMessageResolver?.Invoke(msg);
                if (lines == null || lines.Count == 0)
                {
                    GordianLog.Debug(LogCategories.ChatUi, $"[{msg.Type}] DAT message {reference.Table} #{reference.MessageId} not shown: its table is not read.");
                    return;
                }
            }
            else if ((msg.Attr & S2C_0x017_ChatStd.AttrFormatted) != 0)
            {
                return; // an unreadable reference: retail prints no value list either
            }

            var fontColor = FontColorOf(msg.Type);
            if (HasSystemBanner(msg.Type)) Log.Add(channel, SystemMessageBanner);
            if (lines == null)
            {
                string? area = msg.Type == ChatMessageType.Yell ? ZoneCompactName?.Invoke(msg.ZoneId) : null;
                Log.Add(new ChatLogLine(channel, PhraseText(FormatIncoming(msg.Type, msg.Sender, msg.Message, area), msg.Message, msg.Phrases), DateTime.Now, fontColor));
                return;
            }
            foreach (string line in lines) Log.Add(new ChatLogLine(channel, line, DateTime.Now, fontColor));
        }

        /// <summary>
        /// Sends a typed line. Plain text goes out on the chat mode's channel (Tell mode to the last tell partner);
        /// slash commands go to the dispatcher as typed. Your own chat is echoed in the retail format; any other
        /// result is logged as a client notice (warnings and errors in the error colour).
        /// </summary>
        public async Task SubmitAsync(string line, ChatInputMode mode)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            string raw = line.Trim();
            if (TryChatModeCommand(raw)) return;
            if (TryImportRetailCommand(raw)) return;
            bool command = raw.StartsWith('/') || raw.StartsWith('!');
            if (!command && mode == ChatInputMode.Tell)
            {
                if (string.IsNullOrEmpty(Input.TellTarget))
                {
                    Log.Add(ChatLogChannel.Error, "No one to send a tell to. Use /tell <name> <message>.");
                    return;
                }
                raw = $"/tell {Input.TellTarget} {raw}";
            }

            var kind = SendKindOf(mode);
            var parsed = ChatCommandRouter.Parse(raw, kind);
            if (ExpandTokens is { } expand && parsed.Kind is ChatCommandResultKind.SendChat or ChatCommandResultKind.SendTell or ChatCommandResultKind.LocalEcho)
            {
                // Chat text carries its placeholders filled in (<hp>, <t> ...; #362), as retail sends and shows it.
                string expanded = expand(raw);
                if (!string.Equals(expanded, raw, StringComparison.Ordinal))
                {
                    raw = expanded;
                    parsed = ChatCommandRouter.Parse(raw, kind);
                }
            }
            if (parsed.Kind == ChatCommandResultKind.SendChat && string.IsNullOrWhiteSpace(parsed.Message)) return;
            if (LacksLinkshell(parsed))
            {
                Log.Add(ChannelOf(parsed.SpeechKind), FormatOutgoing(parsed.SpeechKind, CharacterName(), parsed.Message));
                Log.Add(ChatLogChannel.Error, NoLinkshellText);
                return;
            }

            var execute = Execute;
            if (execute == null) return;
            PlayerActionResult result;
            try
            {
                result = await execute(raw, kind).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.ChatUi, $"Chat line failed: {ex.Message}", ex);
                Log.Add(ChatLogChannel.Error, $"Could not send: {ex.Message}");
                return;
            }

            string me = CharacterName();
            // Shout as the default mode lasts one line (retail /chatmode: "[Shout] will be reset after using once").
            if (!command && mode == ChatInputMode.Shout) Input.SetMode(ChatInputMode.Say);
            if (result.Success && parsed.Kind == ChatCommandResultKind.SendChat)
            {
                Log.Add(ChannelOf(parsed.SpeechKind), FormatOutgoing(parsed.SpeechKind, me, parsed.Message, OwnArea(parsed.SpeechKind)));
                return;
            }
            if (result.Success && parsed.Kind == ChatCommandResultKind.SendTell)
            {
                string recipient = PlayerName(parsed.Recipient);
                Input.TellTarget = recipient;
                Log.Add(ChatLogChannel.Tell, $">>{recipient} : {parsed.Message}");
                return;
            }
            if (result.Success && parsed.Kind == ChatCommandResultKind.ServerCommand)
            {
                Log.Add(ChatLogChannel.Say, FormatOutgoing(ChatSendKind.Say, me, parsed.Message));
                return;
            }

            if (command && (result.Kind == PlayerActionResultKind.CommandError || (result.Kind == PlayerActionResultKind.Warning && string.IsNullOrEmpty(result.Message))))
            {
                // Retail prints nothing or only its command error for these (#1064); the log keeps why, with the verb only so a
                // mistyped tell's text stays out of it.
                int space = raw.IndexOf(' ');
                GordianLog.Info(LogCategories.ChatUi, $"Typed command not run: {(space < 0 ? raw : raw[..space])} ({result.CommandKind}, {result.Kind}).");
            }
            if (result.Kind == PlayerActionResultKind.CommandError)
            {
                // Retail echoes the line it refused with its placeholders filled in ("/t <r>" as "/t Needle") (#1015, #1064).
                foreach (string row in PlayerActionResult.CommandErrorLines(result.Preface, ExpandTokens is { } fill ? fill(raw) : raw))
                {
                    Log.Add(ChatLogChannel.System, row);
                }
                return;
            }
            if (string.IsNullOrEmpty(result.Message)) return;
            // Item search and the blacklist list are logged as plain white system text, /sea's result in the Basic system row
            // (below); /echo, /recast and /clock print in the echo yellow ("/clock"'s three lines peak (255, 255, 213-247) in
            // retail, as /echo's do, local LSB 2026-12-13, #1173); other client results keep GordianXI's notice colour.
            var channel = result.Kind is PlayerActionResultKind.Warning or PlayerActionResultKind.Error
                ? ChatLogChannel.Error
                : result.Kind == PlayerActionResultKind.System || IsSystemReply(parsed.Kind) ? ChatLogChannel.System
                : parsed.Kind is ChatCommandResultKind.LocalEcho or ChatCommandResultKind.Recast or ChatCommandResultKind.Clock ? ChatLogChannel.Echo
                : ChatLogChannel.Notice;
            // The client's own lines after a command (SystemLine: the blacklist edit answers, "Equipment changed." / "removed.",
            // the /jobmasterdisp line) and /sea's "Search result: ..." take the Basic system messages row: retail's measure
            // 1 : 1 : 0.42 at the glyph edges, the row's (192, 192, 80) (local LSB, 2026-12-15, #1349; the /equip, /jobmasterdisp
            // and /sea lines peak (255, 255, 230-247) on both clients side by side, 2026-12-18, #1358).
            StockUiFontColorId? fontColor = result.Kind == PlayerActionResultKind.System
                || (channel == ChatLogChannel.System && parsed.Kind == ChatCommandResultKind.PlayerSearch)
                ? StockUiFontColorId.BasicSystem
                : null;
            foreach (var row in result.Message.Split('\n'))
            {
                string text = row.TrimEnd('\r');
                if (text.Length > 0) Log.Add(new ChatLogLine(channel, text, DateTime.Now, fontColor));
            }
        }

        /// <summary>
        /// Opens the input line with "/tell &lt;name&gt; " typed, which shows a Tell tab as any typed "/tell " does
        /// (<see cref="StockUiChatInput.TabModeFor"/>), the default chat mode unchanged: the command menu's Chat on yourself or another player (retail on local LSB, 2026-12-11, #1066; the
        /// tab 2026-12-13, #1115).
        /// </summary>
        public void OpenTell(string name)
        {
            if (Input.IsOpen) return;
            Input.Open(text: $"/tell {name} ");
        }

        /// <summary>
        /// A chat mode picked in the command menu's chat-mode list: the default mode changes and the input line opens at
        /// once, empty, in it (Tell to the partner just chosen). Shout too: it lasts one sent line, as <c>/chatmode shout</c>
        /// (<see cref="SubmitAsync"/>), and a line dropped with Escape keeps it (retail on local LSB, 2026-12-13, #1115).
        /// <b>Differs from</b> the in-game check of 2026-09-28, which saw Shout open the line with <c>/sh </c> typed.
        /// </summary>
        public void OpenInputInMode(ChatInputMode mode)
        {
            Input.SetMode(mode);
            Input.Open();
        }

        /// <summary>
        /// Retail's <c>/chatmode [mode]</c> (alias <c>/cm</c>): sets the default chat mode (<c>tell</c> takes a name;
        /// shout lasts one line), or with no mode shows the current one. Returns false for any other line.
        /// </summary>
        public bool TryChatModeCommand(string raw)
        {
            if (!raw.StartsWith('/')) return false;
            string[] words = raw[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return false;
            string verb = words[0].ToLowerInvariant();
            if (verb is not ("chatmode" or "cm")) return false;

            if (words.Length == 1)
            {
                string current = Input.Mode == ChatInputMode.Tell && Input.TellTarget.Length > 0
                    ? $"Tell ({Input.TellTarget})"
                    : StockUiChatInput.Label(Input.Mode);
                Log.Add(ChatLogChannel.Notice, $"Current chat mode: {current}.");
                return true;
            }

            ChatInputMode? mode = StockUiChatInput.CommandMode(words[1]);
            if (mode == null)
            {
                Log.Add(ChatLogChannel.Error, $"Unknown chat mode \"{words[1]}\".");
                return true;
            }
            if (mode == ChatInputMode.Tell)
            {
                if (words.Length < 3)
                {
                    Log.Add(ChatLogChannel.Error, "Specify who to send tells to: /chatmode tell <name>.");
                    return true;
                }
                Input.TellTarget = words[2];
            }
            Input.SetMode(mode.Value);
            return true;
        }

        /// <summary>Fills chat text placeholders (<c>&lt;hp&gt;</c>, <c>&lt;t&gt;</c> ...) before a line is sent (#362); null leaves them.</summary>
        public Func<string, string>? ExpandTokens { get; set; }

        /// <summary>The character's macros, which <c>/importretail &lt;folder&gt; macros</c> replaces (#339).</summary>
        public Func<Gordian.Engine.Macros.MacroLibrary?> Macros { get; set; } = () => null;

        /// <summary>The retail install folder (for <c>/importretail</c>); null when unknown.</summary>
        public Func<string?> GameDirectory { get; set; } = () => null;

        /// <summary>The character's id, whose hex form is the likely name of its retail USER folder.</summary>
        public Func<uint> CharacterId { get; set; } = () => 0;

        /// <summary>Imports a USER folder's equipment sets for <c>/importretail</c> (#92); returns what was imported.</summary>
        public Func<string, IReadOnlyList<string>>? ImportEquipmentSets { get; set; }

        /// <summary>Replaces the character's spell order with a retail one for <c>/importretail</c> (#24); returns the spells taken.</summary>
        public Func<Gordian.Core.Resources.RetailSpellOrderFile, int>? ImportSpellOrder { get; set; }

        /// <summary>The character's stock UI settings, which <c>/importretail</c> overwrites.</summary>
        public Func<StockUiSettings?> Settings { get; set; } = () => null;

        /// <summary>
        /// <c>/importretail [folder]</c> (#51): with no folder, lists the retail USER folders (newest first, the one
        /// named after this character marked); with one, imports its cnf.dat (the Font Colors and the Log page's
        /// routing, which it overwrites), equipment sets (#92) and spell order (<c>mix.dat</c>, #24); <c>macros</c> or
        /// <c>spells</c> after the folder imports only those. The game folder is only read. Returns false for any other line.
        /// </summary>
        public bool TryImportRetailCommand(string raw)
        {
            if (!raw.StartsWith('/')) return false;
            string[] words = raw[1..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || !words[0].Equals("importretail", StringComparison.OrdinalIgnoreCase)) return false;

            string? game = GameDirectory();
            if (string.IsNullOrEmpty(game))
            {
                Log.Add(ChatLogChannel.Error, "Import retail settings: the FINAL FANTASY XI folder was not found.");
                return true;
            }
            var folders = RetailUserSettings.ListFolders(game);
            string guess = RetailUserSettings.FolderNameFor(CharacterId());
            if (words.Length == 1)
            {
                if (folders.Count == 0)
                {
                    Log.Add(ChatLogChannel.Error, "Import retail settings: there are no character folders in the retail USER folder.");
                    return true;
                }
                Log.Add(ChatLogChannel.Notice, "Retail character settings (USER folders, newest first). Import one with /importretail <folder>:");
                foreach (var folder in folders)
                {
                    string mark = folder.Name.Equals(guess, StringComparison.Ordinal) ? "  <- this character?" : string.Empty;
                    string config = folder.HasConfig ? string.Empty : " (no cnf.dat)";
                    string macros = Gordian.Engine.Macros.RetailMacroFiles.HasMacroFiles(folder.Path) ? " (macros)" : string.Empty;
                    string spells = Gordian.Core.Resources.RetailSpellOrderFile.TryRead(folder.Path) is { Order.Count: > 0 } ? " (spell order)" : string.Empty;
                    Log.Add(ChatLogChannel.Notice, $"  {folder.Name}  {folder.LastModifiedUtc.ToLocalTime():yyyy-MM-dd HH:mm}{config}{macros}{spells}{mark}");
                }
                Log.Add(ChatLogChannel.Notice, "Import a folder's macros (replacing this character's) with /importretail <folder> macros.");
                Log.Add(ChatLogChannel.Notice, "Import only a folder's spell order with /importretail <folder> spells.");
                return true;
            }

            string name = words[1];
            RetailUserFolder? chosen = null;
            foreach (var folder in folders)
            {
                if (folder.Name.Equals(name, StringComparison.Ordinal)) chosen = folder;
            }
            if (chosen == null)
            {
                Log.Add(ChatLogChannel.Error, $"Import retail settings: there is no USER folder \"{name}\". Type /importretail to list them.");
                return true;
            }
            if (words.Length > 2 && words[2].Equals("macros", StringComparison.OrdinalIgnoreCase))
            {
                ImportRetailMacros(chosen);
                return true;
            }
            if (words.Length > 2 && words[2].Equals("spells", StringComparison.OrdinalIgnoreCase))
            {
                int taken = ImportRetailSpellOrder(chosen, out string refusal);
                if (taken > 0) Log.Add(ChatLogChannel.Notice, $"Imported the spell order ({taken} spells) from USER/{chosen.Name}.");
                else Log.Add(ChatLogChannel.Error, refusal);
                return true;
            }
            var settings = Settings();
            var cnf = RetailUserSettings.ReadConfig(chosen.Path);
            if (settings == null || cnf == null)
            {
                Log.Add(ChatLogChannel.Error, $"Import retail settings: USER/{chosen.Name} has no readable cnf.dat.");
                return true;
            }
            var applied = new List<string>(RetailUserSettings.Apply(cnf, settings));
            // The folder's equipment set files (es<n>.dat, #92), when the session takes them.
            if (ImportEquipmentSets?.Invoke(chosen.Path) is { } sets) applied.AddRange(sets);
            int spellCount = ImportRetailSpellOrder(chosen, out string spellProblem);
            if (spellCount > 0) applied.Add($"the spell order ({spellCount} spells)");
            else Log.Add(ChatLogChannel.Notice, spellProblem);
            Log.Add(ChatLogChannel.Notice, applied.Count == 0
                ? $"Imported nothing from USER/{chosen.Name}."
                : $"Imported {string.Join(" and ", applied)} from USER/{chosen.Name}.");
            return true;
        }

        /// <summary>
        /// Replaces the character's spell order with the folder's <c>mix.dat</c> (only read; #24) and returns the spells taken;
        /// 0 when there is none to take, with <paramref name="problem"/> saying why (the order is then left as it was).
        /// </summary>
        private int ImportRetailSpellOrder(RetailUserFolder folder, out string problem)
        {
            problem = string.Empty;
            var retail = Gordian.Core.Resources.RetailSpellOrderFile.TryRead(folder.Path);
            int count = retail is { Order.Count: > 0 } ? ImportSpellOrder?.Invoke(retail) ?? 0 : 0;
            if (count > 0) return count;
            string path = System.IO.Path.Combine(folder.Path, Gordian.Core.Resources.RetailSpellOrderFile.FileName);
            string reason = retail switch
            {
                null when !System.IO.File.Exists(path) => $"USER/{folder.Name} has no mix.dat",
                null => $"USER/{folder.Name}'s mix.dat could not be read",
                { Order.Count: 0 } => $"USER/{folder.Name}'s mix.dat holds no spell order",
                _ => "the spell table is not available",
            };
            problem = $"Spell order not imported: {reason}.";
            return 0;
        }

        /// <summary>Replaces the character's macros with a retail USER folder's (the folder is only read; #339).</summary>
        private void ImportRetailMacros(RetailUserFolder folder)
        {
            var library = Macros();
            if (library == null)
            {
                Log.Add(ChatLogChannel.Error, "Import retail macros: macros are not available.");
                return;
            }
            if (!Gordian.Engine.Macros.RetailMacroFiles.HasMacroFiles(folder.Path))
            {
                Log.Add(ChatLogChannel.Error, $"Import retail macros: USER/{folder.Name} has no macro files.");
                return;
            }
            var imported = Gordian.Engine.Macros.RetailMacroFiles.Import(folder.Path, library, Input.Catalog);
            string dropped = imported.DroppedPhrases > 0 ? $" ({imported.DroppedPhrases} auto-translate phrases left out)" : string.Empty;
            Log.Add(ChatLogChannel.Notice, $"Imported {imported.Macros} macros in {imported.Sets} sets and {imported.BookTitles} book titles from USER/{folder.Name}{dropped}.");
        }

        /// <summary>
        /// The invitee's line when a party invite arrives, retail's only line for it: "Gauge invites you to join a party."
        /// with no hint (#1077; retail on local LSB, 2026-12-11). The client's notice table holds it as ROM/165/73 row 4.
        /// </summary>
        public static string InviteLine(string inviterName) => $"{inviterName} invites you to join a party.";

        /// <summary>
        /// The commands whose replies are the server's answers (<c>/sea</c>, <c>/itemsearch</c>, <c>/blacklist</c>) or the
        /// retail client's own lines (<c>/autotarget</c>), logged as system text (<c>/sea</c>'s result in the Basic system
        /// messages row, #1358). <c>/clock</c>'s are the echo yellow (#1173).
        /// </summary>
        public static bool IsSystemReply(ChatCommandResultKind kind) =>
            kind is ChatCommandResultKind.PlayerSearch or ChatCommandResultKind.ItemSearch or ChatCommandResultKind.Blacklist
                // The retail client's own lines for /autotarget, white as its system lines (#1062).
                or ChatCommandResultKind.AutoTarget;

        public static ChatSendKind SendKindOf(ChatInputMode mode) => mode switch
        {
            ChatInputMode.Shout => ChatSendKind.Shout,
            ChatInputMode.Party => ChatSendKind.Party,
            ChatInputMode.Linkshell => ChatSendKind.Linkshell1,
            ChatInputMode.Linkshell2 => ChatSendKind.Linkshell2,
            ChatInputMode.Unity => ChatSendKind.Unity,
            ChatInputMode.AssistJ => ChatSendKind.AssistJ,
            ChatInputMode.AssistE => ChatSendKind.AssistE,
            _ => ChatSendKind.Say,
        };

        /// <summary>
        /// The Font Colors row of a server text kind drawn otherwise than its channel: kind 29 (LSB's GM command replies such as
        /// <c>!pos</c>) takes the Basic system messages row. Retail draws a <c>!pos</c> reply (255, 255, 214-243) over a log
        /// backdrop of B 54-82, the row's (255, 255, 160) plus the backdrop (#849), while kind 6 (<c>!addkeyitem</c>'s "Key item
        /// 3 was given to ...", its banner too) stays the server message violet (local LSB 2026-12-11, #1098, kinds from the packet log).
        /// </summary>
        public static StockUiFontColorId? FontColorOf(ChatMessageType type) =>
            type == ChatMessageType.System3 ? StockUiFontColorId.BasicSystem : null;

        public static ChatLogChannel ChannelOf(ChatMessageType type) => type switch
        {
            ChatMessageType.Say or ChatMessageType.NoSpeakerSay or ChatMessageType.SayCopy24
                or ChatMessageType.SayCopy25 => ChatLogChannel.Say,
            ChatMessageType.Shout or ChatMessageType.NoSpeakerShout => ChatLogChannel.Shout,
            ChatMessageType.Yell => ChatLogChannel.Yell,
            ChatMessageType.Tell => ChatLogChannel.Tell,
            ChatMessageType.Party or ChatMessageType.NoSpeakerParty => ChatLogChannel.Party,
            ChatMessageType.Linkshell or ChatMessageType.NoSpeakerLinkshell or ChatMessageType.Linkshell3
                or ChatMessageType.NoSpeakerLinkshell3 => ChatLogChannel.Linkshell,
            ChatMessageType.Linkshell2 or ChatMessageType.NoSpeakerLinkshell2 => ChatLogChannel.Linkshell2,
            ChatMessageType.Unity => ChatLogChannel.Unity,
            ChatMessageType.JpAssist => ChatLogChannel.AssistJ,
            ChatMessageType.NaAssist => ChatLogChannel.AssistE,
            ChatMessageType.Emotion => ChatLogChannel.Emote,
            _ => ChatLogChannel.ServerMessage,
        };

        public static ChatLogChannel ChannelOf(ChatSendKind kind) => kind switch
        {
            ChatSendKind.Shout => ChatLogChannel.Shout,
            ChatSendKind.Yell => ChatLogChannel.Yell,
            ChatSendKind.Party => ChatLogChannel.Party,
            ChatSendKind.Linkshell1 or ChatSendKind.LinkshellPvp => ChatLogChannel.Linkshell,
            ChatSendKind.Linkshell2 => ChatLogChannel.Linkshell2,
            ChatSendKind.Unity => ChatLogChannel.Unity,
            ChatSendKind.AssistJ => ChatLogChannel.AssistJ,
            ChatSendKind.AssistE => ChatLogChannel.AssistE,
            ChatSendKind.Emote => ChatLogChannel.Emote,
            _ => ChatLogChannel.Say,
        };

        /// <summary>
        /// An incoming line in the retail log format: <c>Name : text</c> (say, shout, assist), <c>Name[Area]: text</c>
        /// (yell, with the sender's area, <paramref name="area"/>: "Astrolabe[LowJeuno]: text"; <c>Name : text</c> when it
        /// is not known), <c>Name&gt;&gt; text</c> (tell), <c>(Name) text</c> (party), <c>[1]&lt;Name&gt; text</c> and
        /// <c>[2]&lt;Name&gt; text</c> (linkshell 1 and 2; retail shows the <c>[1]</c> with or without a second pearl, local
        /// LSB, 2026-12-18, #1418), <c>{Name} text</c> (Unity), <c>Name text</c> (a free-text emote: retail printed
        /// someone's <c>/em looks around</c> as "Metronome looks around", 2026-12-10, #1019); system text as sent, as are
        /// the speakerless variants.
        /// </summary>
        public static string FormatIncoming(ChatMessageType type, string sender, string message, string? area = null)
        {
            if (string.IsNullOrEmpty(sender)) return message;
            return type switch
            {
                ChatMessageType.Tell => $"{sender}>> {message}",
                ChatMessageType.Party => $"({sender}) {message}",
                ChatMessageType.Yell when !string.IsNullOrEmpty(area) => $"{sender}[{area}]: {message}",
                ChatMessageType.Linkshell => $"[1]<{sender}> {message}",
                ChatMessageType.Linkshell3 => $"<{sender}> {message}",
                ChatMessageType.Linkshell2 => $"[2]<{sender}> {message}",
                ChatMessageType.Unity => $"{{{sender}}} {message}",
                ChatMessageType.Say or ChatMessageType.SayCopy24 or ChatMessageType.SayCopy25 or ChatMessageType.Shout
                    or ChatMessageType.Yell or ChatMessageType.JpAssist or ChatMessageType.NaAssist => $"{sender} : {message}",
                ChatMessageType.Emotion => $"{sender} {message}",
                _ => message,
            };
        }

        /// <summary>
        /// A chat line whose message part (<paramref name="message"/>, at the line's end after the sender prefix) holds
        /// auto-translate phrases at <paramref name="phrases"/> (spans of the message covering "{label}" with its braces):
        /// the line with a green opening and a red closing marker around each phrase and the phrase in the line's colour.
        /// Without phrases, or when the line does not end with the message, the plain line: typed braces stay text (#650).
        /// </summary>
        public static ChatLogText PhraseText(string line, string message, IReadOnlyList<ChatPhraseSpan>? phrases)
        {
            if (phrases is not { Count: > 0 } || string.IsNullOrEmpty(message) || !line.EndsWith(message, StringComparison.Ordinal))
                return ChatLogText.Plain(line);
            int offset = line.Length - message.Length;
            var spans = new List<(int, int)>(phrases.Count);
            foreach (var phrase in phrases) spans.Add((phrase.Start + offset, phrase.Length));
            return ChatLogText.WithPhrases(line, spans);
        }

        /// <summary>Logs your own chat line with the phrases of <paramref name="body"/> (its <see cref="ChatText.Display"/> ends the line).</summary>
        private void AddPhraseLine(ChatLogChannel channel, string line, ChatText body) =>
            Log.Add(new ChatLogLine(channel, PhraseText(line, body.Display, body.DisplayPhrases), DateTime.Now));

        /// <summary>Your own line as the log shows it (the incoming format with your name; a yell with your <paramref name="area"/>).</summary>
        public static string FormatOutgoing(ChatSendKind kind, string name, string message, string? area = null) => kind switch
        {
            ChatSendKind.Party => $"({name}) {message}",
            ChatSendKind.Yell when !string.IsNullOrEmpty(area) => $"{name}[{area}]: {message}",
            ChatSendKind.Linkshell1 => $"[1]<{name}> {message}",
            ChatSendKind.LinkshellPvp => $"<{name}> {message}",
            ChatSendKind.Linkshell2 => $"[2]<{name}> {message}",
            ChatSendKind.Unity => $"{{{name}}} {message}",
            ChatSendKind.Emote => $"{name} {message}",
            _ => $"{name} : {message}",
        };

        /// <summary>The area your own line names: your zone's compact name for a yell, null for anything else.</summary>
        private string? OwnArea(ChatSendKind kind) => kind == ChatSendKind.Yell ? ZoneCompactName?.Invoke(CurrentZoneId()) : null;

        /// <summary>A <c>/l</c> or <c>/l2</c> line (or a plain line in those modes) whose slot holds no linkshell item.</summary>
        private bool LacksLinkshell(ChatCommandResult parsed) =>
            parsed.Kind == ChatCommandResultKind.SendChat && HasLinkshell is { } has
            && parsed.SpeechKind switch
            {
                ChatSendKind.Linkshell1 => !has(1),
                ChatSendKind.Linkshell2 => !has(2),
                _ => false,
            };

        /// <summary>
        /// A player's name as retail writes it in your tell's echo: the first letter capital, the rest small, however it was
        /// typed (<c>/t fathom</c>, <c>/t FATHOM</c> and <c>/t fAtHoM</c> all echo <c>&gt;&gt;Fathom : ...</c>, local LSB,
        /// 2026-12-19, #1418).
        /// </summary>
        public static string PlayerName(string typed) =>
            typed.Length == 0 ? typed
                : char.ToUpperInvariant(typed[0]) + typed[1..].ToLowerInvariant();

        /// <summary>
        /// The log lines of a linkshell message (S2C 0x0CC), as retail prints it at login, on equipping the shell and when
        /// the message changes: the shell and who posted it, then the message indented two spaces with its posting time in
        /// local time (local LSB, 2026-12-19, #1417):
        /// <code>
        /// [1]&lt; Chatmodes: Caliper &gt;
        ///   Survey message one (2026, Dec. 19 12:39:22)
        /// </code>
        /// <c>[2]</c> for the second slot. None for an empty message (the server's answers to a denied or level change).
        /// </summary>
        public static IReadOnlyList<string> LinkshellMessageLines(LinkshellMessage msg)
        {
            if (string.IsNullOrEmpty(msg.Message)) return [];
            int slot = msg.Slot == LinkshellSlot.LS1 ? 1 : 2;
            string posted = ClockCommand.EarthTime(msg.UpdateDateTime.ToLocalTime().DateTime);
            return [$"[{slot}]< {msg.LinkshellName}: {msg.Modifier} >", $"  {msg.Message} ({posted})"];
        }
    }
}

// src/Gordian.Engine/Ui/CraftingLog.cs
using System;
using System.Collections.Generic;
using Gordian.Engine.Events;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The message log lines for synthesis results (S2C 0x06F and 0x070), in the client's own wording.
    /// <list type="bullet">
    /// <item>The "synthesized" and "lost" lines come from the system message table, <c>ROM/27/76.DAT</c> (file id 7031):
    /// 160-163 "You synthesized ..." by grade, 164 "... was lost", and for others 200-203 "&lt;name&gt; synthesized ...",
    /// 204 "&lt;name&gt; lost ...", 205 "&lt;name&gt; obtained ..." (message ids from XiPackets world/server/0x006F and 0x0070;
    /// the items are the message's own item codes). Without the table (tests, a broken install) the same texts are built here.</item>
    /// <item>The result lines ("Synthesis failed. You lost the crystal you were using.") are the client's string table
    /// <c>ROM/0/49.DAT</c> (file id 49); the texts here were checked against that file and a retail capture
    /// (2026-10-07).</item>
    /// <item>Skill-ups are not printed here: the server sends them as S2C 0x029 messages 38 and 53, which
    /// <see cref="CombatLogFormatter"/> words ("Gemini's bonecraft skill rises 0.1 points."). Printing the 0x06F
    /// <c>UpKind</c> / <c>UpLevel</c> as well would show them twice.</item>
    /// </list>
    /// </summary>
    public static class CraftingLog
    {
        /// <summary>Mangled Mess, the item the server names when a synthesis fails and loses items.</summary>
        public const ushort MangledMessItemId = 29695;

        /// <summary>System message ids (ROM/27/76): own "synthesized" 160 + grade, own "lost" 164, others' 200 + grade, 204, 205.</summary>
        public const int OwnSynthesizedMessage = 160, OwnLostMessage = 164, OtherSynthesizedMessage = 200, OtherLostMessage = 204, OtherObtainedMessage = 205;

        /// <summary>The system line for a result id that has its own text; null on success.</summary>
        public static string? ResultText(SynthesisAnswer result, byte resultId) => result switch
        {
            SynthesisAnswer.Success or SynthesisAnswer.SuccessDesynth => null,
            SynthesisAnswer.Failed => "Synthesis failed. You lost the crystal you were using.",
            SynthesisAnswer.Interrupted or SynthesisAnswer.InterruptedCritical => "Synthesis interrupted. You lost the crystal and materials you were using.",
            SynthesisAnswer.CancelBadRecipe => "Synthesis canceled. That combination of materials cannot be synthesized.",
            SynthesisAnswer.Cancel => "Synthesis canceled.",
            SynthesisAnswer.CancelSkillTooLow => "Synthesis canceled. That formula is beyond your current craft skill level.",
            SynthesisAnswer.CancelRareItem => "Synthesis canceled. You cannot hold more than one item of that type.",
            SynthesisAnswer.MustWaitLonger => "You must wait longer before repeating that action.",
            // Retail treats every other id as a failure that lost the crystal.
            _ => "Synthesis failed. You lost the crystal you were using.",
        };

        /// <summary>The grade as a table offset: 0 to 3 (an out-of-range grade, such as the failure's -1, prints as 0).</summary>
        private static int GradeOffset(sbyte grade) => grade is >= 0 and <= 3 ? grade : 0;

        /// <summary>Lines for the character's own synthesis.</summary>
        public static IEnumerable<string> FormatOwn(SynthesisOutcome outcome, Func<ushort, ItemRecord?>? itemLookup, ClientMessageController? messages = null) =>
            ChatLogItemText.Texts(FormatOwnRich(outcome, itemLookup, messages));

        /// <summary><see cref="FormatOwn"/> with the item's name as an item run (#633).</summary>
        public static IEnumerable<ChatLogText> FormatOwnRich(SynthesisOutcome outcome, Func<ushort, ItemRecord?>? itemLookup, ClientMessageController? messages = null)
        {
            ArgumentNullException.ThrowIfNull(outcome);
            if (outcome.IsSuccess)
            {
                if (outcome.ItemId == 0) yield break;
                byte count = Math.Max(outcome.Count, (byte)1);
                var lines = messages?.FormatTableMessageRich(OwnSynthesizedMessage + GradeOffset(outcome.Grade), new[] { (int)outcome.ItemId, count });
                if (lines is { Count: > 0 })
                {
                    foreach (var line in lines) yield return line;
                }
                else
                {
                    yield return ChatLogItemText.Describe("You synthesized ", StockUiShop.Lookup(itemLookup, outcome.ItemId), count, ".");
                }
                yield break;
            }

            string? text = ResultText(outcome.Result, outcome.ResultId);
            if (text != null) yield return ChatLogText.Plain(text);
            foreach (ushort lost in outcome.LostItemIds)
            {
                if (lost == 0) continue;
                var lines = messages?.FormatTableMessageRich(OwnLostMessage, new[] { (int)lost });
                if (lines is { Count: > 0 })
                {
                    foreach (var line in lines) yield return line;
                }
                else
                {
                    yield return ChatLogItemText.Describe(string.Empty, StockUiShop.Lookup(itemLookup, lost), 1, " was lost.", capitalize: true);
                }
            }
        }

        /// <summary>Lines for another character's synthesis.</summary>
        public static IEnumerable<string> FormatOther(OtherSynthesisOutcome outcome, Func<ushort, ItemRecord?>? itemLookup, ClientMessageController? messages = null) =>
            ChatLogItemText.Texts(FormatOtherRich(outcome, itemLookup, messages));

        /// <summary><see cref="FormatOther"/> with the item's name as an item run (#633).</summary>
        public static IEnumerable<ChatLogText> FormatOtherRich(OtherSynthesisOutcome outcome, Func<ushort, ItemRecord?>? itemLookup, ClientMessageController? messages = null)
        {
            ArgumentNullException.ThrowIfNull(outcome);
            var strings = new[] { string.Empty, string.Empty, outcome.Name };
            if (outcome.IsSuccess)
            {
                if (outcome.ItemId == 0) yield break;
                byte count = Math.Max(outcome.Count, (byte)1);
                // Result 0x0C shows the "obtained" line, any other success the grade's "synthesized" line.
                int id = outcome.Result == SynthesisAnswer.SuccessDesynth ? OtherObtainedMessage : OtherSynthesizedMessage + GradeOffset(outcome.Grade);
                var lines = messages?.FormatTableMessageRich(id, new[] { (int)outcome.ItemId, count }, strings);
                if (lines is { Count: > 0 })
                {
                    foreach (var line in lines) yield return line;
                }
                else
                {
                    string verb = outcome.Result == SynthesisAnswer.SuccessDesynth ? "obtained" : "synthesized";
                    yield return ChatLogItemText.Describe($"{outcome.Name} {verb} ", StockUiShop.Lookup(itemLookup, outcome.ItemId), count, ".");
                }
                yield break;
            }

            foreach (ushort lost in outcome.LostItemIds)
            {
                if (lost == 0) continue;
                var lines = messages?.FormatTableMessageRich(OtherLostMessage, new[] { (int)lost }, strings);
                if (lines is { Count: > 0 })
                {
                    foreach (var line in lines) yield return line;
                }
                else
                {
                    yield return ChatLogItemText.Describe($"{outcome.Name} lost ", StockUiShop.Lookup(itemLookup, lost), 1, ".");
                }
            }
        }
    }

    /// <summary>
    /// The character's own synthesis result lines, held until the datagram that brought them has been read. LandSandBoat
    /// sends the result (S2C 0x06F) ahead of the skill-up message (S2C 0x029) in one datagram, and retail prints the skill-up
    /// first: "Bevel's cooking skill rises 0.2 points." then "You synthesized an ear of roasted corn." (packet log and chat
    /// log of the retail client on local LSB, 2026-12-14, #1255).
    /// </summary>
    public sealed class SynthesisResultLines
    {
        private readonly object _gate = new();
        private readonly List<ChatLogText> _pending = new();
        private readonly Action<ChatLogText> _print;

        public SynthesisResultLines(Action<ChatLogText> print)
        {
            _print = print ?? throw new ArgumentNullException(nameof(print));
        }

        /// <summary>Holds a result's lines.</summary>
        public void Add(IEnumerable<ChatLogText> lines)
        {
            lock (_gate) _pending.AddRange(lines);
        }

        /// <summary>The datagram has been read: prints the lines held, in order.</summary>
        public void Flush()
        {
            ChatLogText[] lines;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                lines = _pending.ToArray();
                _pending.Clear();
            }
            foreach (var line in lines) _print(line);
        }
    }
}

// src/Gordian.Engine/Ui/StandardMessages.cs
using System.Collections.Generic;
using Gordian.Core.Network.Packets;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// Formatter and dictionary mapping standard FFXI system message IDs (MsgStd) to human-readable text.
    /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server/blob/base/src/map/enums/msg_std.h).
    /// </summary>
    public static class StandardMessages
    {
        private static readonly Dictionary<ushort, string> KnownMessages = new()
        {
            [2] = "You could not enter the next area.",
            [5] = "You could not enter your room.",
            [11] = "Your invitation was declined.",
            [12] = "That person is a party member.",
            [13] = "You cannot perform that job emote.",
            [14] = "That request cannot be processed.",
            [20] = "Your call has been placed in the queue.",
            [21] = "You are not the party leader.",
            [22] = "Caution: All unclaimed treasure will be lost if you join a party.",
            [23] = "You cannot invite that person at this time.",
            [32] = "Unable to perform action in Mog House.",
            [33] = "That person is currently away and cannot respond.",
            [36] = "There are no party members.",
            [37] = "You do not have a linkshell item equipped.",
            [38] = "You must wait longer to perform that action.",
            [107] = "Trade canceled.",
            [108] = "Equip a linkshell, pearlsack, or linkpearl before using that command.",
            [109] = "You have been kicked out of the linkshell group.",
            [110] = "That linkshell group no longer exists.",
            [117] = "Event skipped.",
            [125] = "Your tell was not received. The recipient is either offline or changing areas.",
            [142] = "You cannot use that command at the moment. Please try again later.",
            [181] = "Your tell was not received. The recipient is currently away.",
            [182] = "That person is already in an alliance.",
            [183] = "Unable to process request.",
            [221] = "Blockaid activated.",
            [222] = "Blockaid canceled.",
            [225] = "Target is currently blocking outside magical assistance, trades, and party invites.",
            [226] = "Interaction from a non-party character was blocked by /blockaid.",
            [235] = "Warning! This is a Level Sync party.",
            [236] = "You cannot invite that person at this time. This player is either undergoing Level Sync or unable to sync.",
            [237] = "You cannot join this party. You are either undergoing Level Sync or unable to sync.",
            [238] = "The party's level has been restricted.",
            [256] = "You cannot use that command in this area.",
            [265] = "You are unable to join a party whose leader currently has an alter ego present.",
            [266] = "You are unable to join an alliance whose leader currently has an alter ego present.",
            [296] = "You cannot use Trust magic while seeking a party.",
            [297] = "While inviting a party member, you must wait a while before using Trust magic.",
            [298] = "You have called forth your maximum number of alter egos.",
            [308] = "An error has occurred."
        };

        /// <summary>MsgStd::Sell and MsgStd::SellToShop: sent after a vendor sale with the item id and count.</summary>
        public const ushort ShopSellMessage = 232, ShopSellToShopMessage = 233;

        /// <summary>MsgStd::DiceRoll (LandSandBoat <c>msg_std.h</c>): the <c>/random</c> result, data <c>string2 NAME string3 N</c>.</summary>
        public const ushort DiceRollMessage = 88;

        /// <summary>Item records for the messages that name items (their log names and plurals); set once the item DATs are available.</summary>
        public static System.Func<ushort, Gordian.Core.Resources.Models.ItemRecord?>? ItemLookup { get; set; }

        /// <summary>
        /// A message of the client's system message table (ROM/27/76, file id 7031, whose ids are LandSandBoat's
        /// <c>MsgStd</c>) with the message's parameters: its log lines and the colour code it opens with (<c>1F c</c>).
        /// </summary>
        public readonly record struct TableMessage(IReadOnlyList<ChatLogText> Lines, byte? ColourCode);

        /// <summary>
        /// The client's own line for a system message, from its system message table with the message's parameters, or
        /// null when the table or the message is not available; set by the session. Every S2C 0x009 message prints
        /// through it first, so its text is retail's (the style lock's "Style lock mode enabled." #92, "Bevel examines you."
        /// #1070, "Dice roll! Gauge rolls 347!" #1065); the dictionary above is the fallback with no DAT.
        /// </summary>
        public static System.Func<ushort, SystemMessageParameters, TableMessage?>? Table { get; set; }

        /// <summary>
        /// A system table line in the colour its message opens with (<c>1F c</c>), as retail draws them (local LSB,
        /// 2026-12-11, glyph cores): 121 retail's pale yellow client lines ("Target out of range." #1001, "You sell ... to
        /// the shop." #1016, "Dice roll! ..."), 123 the error pink ("Your tell was not received. ..." #FF86B6, #1065),
        /// 208 lavender ("Bevel examines you." #F3DAFF, #1070), every other code white until retail shows its colour.
        /// </summary>
        public static ChatLogLine TableLine(byte? colourCode, ChatLogText text, System.DateTime timestamp) =>
            new(ChannelFor(colourCode), text, timestamp) { Tint = colourCode == LavenderCode ? Lavender : null };

        /// <summary>The log channel of a system table line opening with <paramref name="colourCode"/> (see <see cref="TableLine"/>).</summary>
        public static ChatLogChannel ChannelFor(byte? colourCode) => colourCode switch
        {
            PaleYellowCode => ChatLogChannel.Echo,
            ErrorPinkCode => ChatLogChannel.Error,
            _ => ChatLogChannel.System,
        };

        /// <summary>The system table's opening colour codes whose retail colour is known (see <see cref="TableLine"/>).</summary>
        public const byte PaleYellowCode = 121, ErrorPinkCode = 123, LavenderCode = 208;

        /// <summary>
        /// Code 208's lavender, half scale. The log adds its text to the backdrop (#849): retail's "Caliper examines you." glyph
        /// cores are (240, 207, 255) over a log backdrop of (47, 46, 85), so (193, 161, 255) of its own (local LSB, 2026-12-12;
        /// the first sample, "Bevel examines you." at (243, 218, 255), has no backdrop recorded).
        /// </summary>
        public static readonly Gordian.Core.Resources.Ui.UiColor Lavender = new(0x60, 0x50, 0x80, 0x80);

        /// <summary>Reads the first two numbers of a "Para0 n Para1 m" parameter string.</summary>
        public static bool TryGetNumbers(string parameters, out uint first, out uint second)
        {
            first = second = 0;
            if (string.IsNullOrEmpty(parameters)) return false;
            var parts = parameters.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            int found = 0;
            for (int i = 0; i + 1 < parts.Length && found < 2; i++)
            {
                if (!parts[i].StartsWith("Para", System.StringComparison.Ordinal) || !uint.TryParse(parts[i + 1], out uint value)) continue;
                if (found == 0) first = value; else second = value;
                found++;
                i++;
            }
            return found == 2;
        }

        /// <summary>
        /// Attempts to get the localized/standard English string for a standard message ID.
        /// </summary>
        public static bool TryGetMessage(ushort messageId, out string message)
        {
            return KnownMessages.TryGetValue(messageId, out message!);
        }

        /// <summary>
        /// The line of a vendor sale: LandSandBoat sends 232 with "Para0 &lt;id&gt; Para1 &lt;count&gt;" after a completed
        /// sale (0x085), and the retail client prints it as "You sell 12 Ronfaure chestnuts to the shop." (capture,
        /// 2026-09-28) with the item's name in the item colour (#1016). False for any other message.
        /// </summary>
        public static bool TryFormatShopSale(SystemMessage msg, out ChatLogText line)
        {
            line = ChatLogText.Plain(string.Empty);
            if (msg.MessageId is not (ShopSellMessage or ShopSellToShopMessage) || !TryGetNumbers(msg.Parameters, out uint itemId, out uint count)) return false;
            line = StockUiShop.SellLine(StockUiShop.Lookup(ItemLookup, (ushort)itemId), count);
            return true;
        }

        /// <summary>
        /// The log lines of an S2C 0x009 message: a shop sale's line, else the client's system message table
        /// (<see cref="Table"/>) in the colour its code gives (<see cref="TableLine"/>), else the dictionary's text (or "Msg#id") in white.
        /// </summary>
        public static IReadOnlyList<ChatLogLine> FormatLines(SystemMessage msg, System.DateTime timestamp)
        {
            if (TryFormatShopSale(msg, out var sale)) return new[] { new ChatLogLine(ChatLogChannel.Echo, sale, timestamp) };
            if (Table?.Invoke(msg.MessageId, msg.ParsedParameters) is { } table)
            {
                var lines = new List<ChatLogLine>(table.Lines.Count);
                foreach (var line in table.Lines)
                {
                    if (line.Text.Length > 0) lines.Add(TableLine(table.ColourCode, line, timestamp));
                }
                if (lines.Count > 0) return lines;
            }
            return new[] { new ChatLogLine(ChatLogChannel.System, FallbackText(msg), timestamp) };
        }

        /// <summary>The text of an S2C 0x009 message (<see cref="FormatLines"/>, its lines joined with a space).</summary>
        public static string FormatMessage(SystemMessage msg)
        {
            var lines = FormatLines(msg, System.DateTime.MinValue);
            return lines.Count == 1 ? lines[0].Text : string.Join(" ", System.Linq.Enumerable.Select(lines, l => l.Text));
        }

        /// <summary>The text with no system message table (tests, a broken install).</summary>
        private static string FallbackText(SystemMessage msg)
        {
            if (msg.MessageId == DiceRollMessage && StockUiPlayerCommands.FormatDiceRoll(msg.Parameters) is { } roll) return roll;
            if (TryGetMessage(msg.MessageId, out string knownText))
            {
                return !string.IsNullOrEmpty(msg.Parameters) ? $"{knownText} ({msg.Parameters})" : knownText;
            }
            return !string.IsNullOrEmpty(msg.Parameters) ? $"Msg#{msg.MessageId}: {msg.Parameters}" : $"Msg#{msg.MessageId}";
        }
    }
}

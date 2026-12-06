// src/Gordian.Engine/Ui/ChatLogItemText.cs
using System.Collections.Generic;
using Gordian.Core.Resources.Models;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The client's own log lines that name an item ("You find a fire crystal on the Goblin.", "Ayame obtains a fire
    /// crystal.", "You synthesized a ...", "You buy ... from the guild."), with the item's name as an item run, so they
    /// draw it in retail's item colour as the message-table lines do (#633 round 2: the maintainer's retail check of the
    /// treasure pool's find and obtain lines, 2026-12-05).
    /// </summary>
    public static class ChatLogItemText
    {
        /// <summary>
        /// <paramref name="before"/> + <see cref="StockUiShop.DescribeCount"/> + <paramref name="after"/>: the article or
        /// count stays in the line's colour, the name is an item run. <paramref name="capitalize"/> raises the first letter
        /// of the line ("A flask of ... was lost.").
        /// </summary>
        public static ChatLogText Describe(string before, ItemRecord record, uint count, string after, bool capitalize = false)
        {
            string name = count != 1 ? StockUiShop.PluralName(record) : StockUiShop.LongName(record);
            string article = count != 1 ? StockUiShop.FormatGil(count) + " "
                : (name.Length > 0 && "aeiouAEIOU".IndexOf(name[0]) >= 0 ? "an " : "a ");
            return Build(before + article, name, after, capitalize);
        }

        /// <summary><paramref name="before"/> + the item's name (an item run) + <paramref name="after"/>.</summary>
        public static ChatLogText Build(string before, string name, string after, bool capitalize = false)
        {
            string text = before + name + after;
            if (capitalize && text.Length > 0) text = char.ToUpperInvariant(text[0]) + text.Substring(1);
            if (name.Length == 0) return ChatLogText.Plain(text);
            return new ChatLogText(text, new[]
            {
                new ChatLogRun(before.Length, name.Length, Color: StockUiTextColors.ForCategory(ChatLogRunCategory.Item), Category: ChatLogRunCategory.Item),
            });
        }

        /// <summary>The texts of rich lines (for the callers and tests that read the words only).</summary>
        public static IEnumerable<string> Texts(IEnumerable<ChatLogText> lines)
        {
            foreach (var line in lines) yield return line.Text;
        }
    }
}

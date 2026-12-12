// src/Gordian.Engine/Ui/StockUiEventTimer.cs
using System.Globalization;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The event timer window (#1035): the <c>eventtim</c> window an event opens with opcode 0xB4 sub 0x0A (XiEvents
    /// OpCodes/0x00B4) over a timed question, such as the Rune Fencer quiz in Port Windurst (Ohruru, event 889: ten seconds,
    /// 600 frames). It shows the whole seconds left as "m:ss": retail on local LSB (2026-12-10, a 2 fps read of the recording)
    /// shows 0:09 half a second after the window opens, steps down once a second, and shows 0:00 for the last second, the
    /// script closing the window when the count reaches 0.
    /// </summary>
    public static class StockUiEventTimer
    {
        /// <summary>The window in the English menu DAT (ROM/119/51): 128 x 24 at (16, 94), anchored top left.</summary>
        public const string MenuName = "eventtim";

        /// <summary>The event frames a second the count runs at.</summary>
        public const int FramesPerSecond = 60;

        /// <summary>
        /// The text for <paramref name="frames"/> left: the whole seconds below the count ("0:09" from 600 down to 541, "0:00"
        /// for the last 60), as minutes and two-digit seconds.
        /// </summary>
        public static string Text(int frames)
        {
            int seconds = frames > 0 ? (frames - 1) / FramesPerSecond : 0;
            return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
        }
    }
}

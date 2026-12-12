// src/Gordian.Engine/Capture/CaptureStamp.cs
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Gordian.Engine.Capture
{
    /// <summary>The stamp's flags, drawn in this order when set (spec "The stamp").</summary>
    [Flags]
    public enum CaptureStampFlags : byte
    {
        None = 0,

        /// <summary>The gate is open.</summary>
        Gate = 1,

        /// <summary>The capture pressed on this frame.</summary>
        Advance = 2,

        /// <summary>A query waits for an outside answer.</summary>
        Choice = 4,

        /// <summary>The press was forced by the timeout.</summary>
        Forced = 8,
    }

    /// <summary>
    /// The stamp's text line (cutscene capture spec, "The stamp"):
    /// <c>F000344 E0615 c00132 | GATE | tlk0&gt;Nonterene kesu&gt;Akaden +2</c>. <c>F</c> is the frame number (six digits,
    /// wider past them), <c>E</c> the event id (four digits) and <c>c</c> the event clock (five digits), both <c>----</c>
    /// outside an event; then the flags in their order, and up to three of the frame's starts as <c>name&gt;entity name</c>,
    /// routines first, then clips no routine started (an idle restarting), with <c>+N</c> for the rest (a routine's clips,
    /// effects, the starts past three). A section with nothing in it is left out.
    /// </summary>
    public static class CaptureStamp
    {
        /// <summary>Starts named on the stamp before the rest are counted as <c>+N</c>.</summary>
        public const int MaxStartsShown = 3;

        /// <summary>The stamp text for one frame.</summary>
        public static string Format(long frame, int? eventId, long? clock, CaptureStampFlags flags, IReadOnlyList<CaptureStart> starts)
        {
            ArgumentNullException.ThrowIfNull(starts);
            var text = new StringBuilder(96);
            var inv = CultureInfo.InvariantCulture;
            text.Append('F').Append(frame.ToString("D6", inv));
            text.Append(" E").Append(eventId is { } id ? id.ToString("D4", inv) : "----");
            text.Append(" c").Append(eventId != null && clock is { } c ? c.ToString("D5", inv) : "----");
            if (flags != CaptureStampFlags.None)
            {
                text.Append(" |");
                if ((flags & CaptureStampFlags.Gate) != 0) text.Append(" GATE");
                if ((flags & CaptureStampFlags.Advance) != 0) text.Append(" ADV");
                if ((flags & CaptureStampFlags.Choice) != 0) text.Append(" CHOICE");
                if ((flags & CaptureStampFlags.Forced) != 0) text.Append(" FORCED");
            }
            if (starts.Count > 0)
            {
                text.Append(" |");
                int shown = 0;
                for (int pass = 0; pass < 2; pass++)
                {
                    foreach (var start in starts)
                    {
                        if (shown == MaxStartsShown) break;
                        bool named = pass == 0 ? start.Kind == CaptureItemKind.Routine : start.Kind == CaptureItemKind.Clip && start.Routine == null;
                        if (!named) continue;
                        text.Append(' ').Append(start.Name).Append('>').Append(start.EntityName.Length > 0 ? start.EntityName : CaptureRow.Hex(start.Entity));
                        shown++;
                    }
                }
                if (starts.Count > shown) text.Append(" +").Append((starts.Count - shown).ToString(inv));
            }
            return text.ToString();
        }
    }
}

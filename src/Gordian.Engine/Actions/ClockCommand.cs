// src/Gordian.Engine/Actions/ClockCommand.cs
using System;
using Gordian.Core.World;

namespace Gordian.Engine.Actions
{
    /// <summary>
    /// The lines retail's <c>/clock</c> prints (#1062; retail on local LSB, 2026-12-11, at Earth 21:20:49 local time):
    /// <code>
    /// Vana'diel: 1518/9/28, Windsday, 20:40
    ///               Last Quarter Moon (60%)
    /// Earth: 2026, Dec. 11 21:20:49
    /// </code>
    /// The moon line is indented by 14 spaces (98 px in the log, where a space is 7 px). Hours are not zero-padded ("8:19",
    /// "2:36:47" in the issue's capture). The Earth time is the computer's local time.
    /// </summary>
    public static class ClockCommand
    {
        /// <summary>PROVISIONAL: only "Dec." was seen on retail; the others follow it.</summary>
        private static readonly string[] Months = { "Jan.", "Feb.", "Mar.", "Apr.", "May", "Jun.", "Jul.", "Aug.", "Sep.", "Oct.", "Nov.", "Dec." };

        /// <summary>The indent of the moon line, in spaces.</summary>
        private const int MoonIndentSpaces = 14;

        /// <summary>The three lines, joined by <c>\n</c>, for Vana'diel time <paramref name="utcNow"/> on <paramref name="clock"/> and Earth time <paramref name="earthLocal"/>.</summary>
        public static string Text(DateTime utcNow, VanaClock clock, DateTime earthLocal)
        {
            return Text(clock.GetVanadielSeconds(utcNow), clock.GetMoonPhase(utcNow), clock.GetMoonDirection(utcNow), earthLocal);
        }

        /// <summary>The three lines for <paramref name="vanadielSeconds"/> since the epoch, a moon at <paramref name="moonPercent"/> going <paramref name="moonDirection"/> (<see cref="VanaTime.GetMoonDirection(DateTime)"/>).</summary>
        public static string Text(long vanadielSeconds, int moonPercent, int moonDirection, DateTime earthLocal)
        {
            var (year, month, dayOfMonth, weekday, hour, minute) = VanaTime.GetDate(vanadielSeconds);
            string vana = $"Vana'diel: {year}/{month}/{dayOfMonth}, {VanaTime.WeekdayNames[weekday]}, {hour}:{minute:00}";
            string moon = $"{new string(' ', MoonIndentSpaces)}{MoonPhaseName(moonPercent, moonDirection)} ({moonPercent}%)";
            string earth = $"Earth: {EarthTime(earthLocal)}";
            return $"{vana}\n{moon}\n{earth}";
        }

        /// <summary>
        /// A local Earth time as retail writes it: "2026, Dec. 11 21:20:49" (hours not zero-padded). <c>/clock</c> and the
        /// linkshell message's posting time ("Survey message one (2026, Dec. 19 12:39:22)", local LSB, 2026-12-19, #1417) use it.
        /// </summary>
        public static string EarthTime(DateTime local) =>
            $"{local.Year}, {Months[local.Month - 1]} {local.Day} {local.Hour}:{local.Minute:00}:{local.Second:00}";

        /// <summary>
        /// The moon phase's name for its percent and direction (1 waning, 2 waxing). Retail called 60% waning "Last Quarter
        /// Moon" (2026-12-11, day 17 of LandSandBoat's 84-day cycle) and 10% waxing "Waxing Crescent" (2026-12-13, #1173).
        /// PROVISIONAL, the rest: the community ranges (New 10% waning to 7% waxing, Waxing Crescent 10-38%, First Quarter
        /// 40-55%, Waxing Gibbous 57-88%, Full 90-100%, Waning Gibbous 88-62%, Last Quarter 60-45%, Waning Crescent 43-12%),
        /// which agree with both captures.
        /// </summary>
        public static string MoonPhaseName(int percent, int direction)
        {
            if (percent >= 90) return "Full Moon";
            if (percent < 10 || (percent == 10 && direction != 2)) return "New Moon";
            if (direction == 1) return percent >= 61 ? "Waning Gibbous" : percent >= 44 ? "Last Quarter Moon" : "Waning Crescent";
            return percent >= 56 ? "Waxing Gibbous" : percent >= 39 ? "First Quarter Moon" : "Waxing Crescent";
        }
    }
}

// src/Gordian.Core/World/VanaTime.cs
using System;
using System.Numerics;

namespace Gordian.Core.World
{
    /// <summary>
    /// Vana'diel calendar and time utilities for Final Fantasy XI.
    /// Time runs 25 times faster than Earth time (1 Earth second = 25 Vana'diel seconds).
    /// These helpers are pure: the single-argument forms use the local clock (offset 0, for the lobby and previews),
    /// and each session's server clock offset lives on its own <see cref="VanaClock"/> (<see cref="WorldState.Clock"/>).
    /// Protocol specifications and epoch reference from LandSandBoat (https://github.com/LandSandBoat/server).
    /// </summary>
    public static class VanaTime
    {
        /// <summary>
        /// Unix timestamp in seconds corresponding to the Vana'diel epoch
        /// (2002-01-01 00:00:00 JST / 2001-12-31 15:00:00 UTC).
        /// </summary>
        public const long VanadielEpochUnixSeconds = 1009810800L;

        /// <summary>
        /// Multiplier for Vana'diel time relative to Earth time (25x).
        /// </summary>
        public const int TimeMultiplier = 25;

        /// <summary>
        /// Total Vana'diel seconds in one 24-hour Vana'diel day (86,400 seconds).
        /// </summary>
        public const int SecondsPerVanadielDay = 86400;

        /// <summary>
        /// The server clock offset (Earth seconds) that S2C 0x00A's game time implies when it arrives at
        /// <paramref name="utcNow"/>: server game time minus the local clock's Earth seconds since the epoch.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server)
        /// and XiPackets (https://github.com/atom0s/XiPackets).
        /// </summary>
        /// <param name="serverGameTime">The server's Earth seconds since the Vana'diel epoch (1009810800).</param>
        /// <param name="utcNow">The local time the game time was received.</param>
        public static long ComputeServerClockOffset(uint serverGameTime, DateTime utcNow)
        {
            long clientDeltaEarthSeconds = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeSeconds() - VanadielEpochUnixSeconds;
            return (long)serverGameTime - clientDeltaEarthSeconds;
        }

        /// <summary>
        /// Earth seconds (fractional) since the Vana'diel epoch on the local clock (no server offset). A session uses
        /// its own <see cref="VanaClock"/> (<see cref="WorldState.Clock"/>) instead.
        /// </summary>
        public static double GetEarthSecondsSinceEpoch(DateTime utcTime) => GetEarthSecondsSinceEpoch(utcTime, 0);

        /// <summary>
        /// Earth seconds (fractional) since the Vana'diel epoch on a server's clock: the timebase of transport legs
        /// (elevators, ships) in entity updates.
        /// </summary>
        /// <param name="utcTime">Local Earth time.</param>
        /// <param name="serverClockOffsetSeconds">The server clock offset, see <see cref="ComputeServerClockOffset"/>.</param>
        public static double GetEarthSecondsSinceEpoch(DateTime utcTime, long serverClockOffsetSeconds)
        {
            double unixSeconds = new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)).ToUnixTimeMilliseconds() / 1000.0;
            return (unixSeconds - VanadielEpochUnixSeconds) + serverClockOffsetSeconds;
        }

        /// <summary>
        /// Canonical weather directory and chunk names matching retail FFXI DAT conventions and server weather numbers.
        /// Mappings correspond to weather numbers 0 through 19.
        /// </summary>
        public static readonly string[] WeatherNames = new[]
        {
            "fine", // 0: None / Clear
            "suny", // 1: Sunshine
            "clod", // 2: Clouds / Overcast
            "mist", // 3: Fog
            "dryw", // 4: Hot spell
            "heat", // 5: Heat wave
            "rain", // 6: Rain
            "squl", // 7: Squall
            "dust", // 8: Dust storm
            "sand", // 9: Sand storm
            "wind", // 10: Wind
            "stom", // 11: Gales
            "snow", // 12: Snow
            "bliz", // 13: Blizzards
            "thdr", // 14: Thunder
            "bolt", // 15: Thunderstorms
            "aura", // 16: Auroras
            "ligt", // 17: Stellar glare
            "fogd", // 18: Gloom
            "dark"  // 19: Darkness
        };

        /// <summary>
        /// Converts an Earth UTC date/time into total accumulated Vana'diel seconds since the epoch on the local clock
        /// (no server offset).
        /// </summary>
        public static long GetVanadielSeconds(DateTime utcTime) => GetVanadielSeconds(utcTime, 0);

        /// <summary>
        /// Converts an Earth UTC date/time into total accumulated Vana'diel seconds since the epoch on a server's clock.
        /// </summary>
        public static long GetVanadielSeconds(DateTime utcTime, long serverClockOffsetSeconds)
        {
            long earthUnixSeconds = new DateTimeOffset(DateTime.SpecifyKind(utcTime, DateTimeKind.Utc)).ToUnixTimeSeconds();
            long deltaEarthSeconds = (earthUnixSeconds - VanadielEpochUnixSeconds) + serverClockOffsetSeconds;
            return deltaEarthSeconds * TimeMultiplier;
        }

        /// <summary>
        /// Computes the Vana'diel time of day on the local clock (no server offset) as fractional hours in the range
        /// [0.0f .. 24.0f) (e.g. 12.0 = 12:00 PM noon, 14.5 = 2:30 PM).
        /// </summary>
        public static float GetTimeOfDayHours(DateTime utcTime) => GetTimeOfDayHours(utcTime, 0);

        /// <summary>Computes the Vana'diel time of day in hours [0, 24) on a server's clock.</summary>
        public static float GetTimeOfDayHours(DateTime utcTime, long serverClockOffsetSeconds)
        {
            long vanaSeconds = GetVanadielSeconds(utcTime, serverClockOffsetSeconds);
            long daySecond = ((vanaSeconds % SecondsPerVanadielDay) + SecondsPerVanadielDay) % SecondsPerVanadielDay;
            return (float)daySecond / 3600.0f;
        }

        /// <summary>
        /// Resolves a server numeric weather code (0..19) into its canonical 4-character DAT folder/key name.
        /// Defaults to "fine" if the weather number is unrecognized.
        /// </summary>
        public static string GetWeatherId(ushort weatherNumber)
        {
            if (weatherNumber < WeatherNames.Length)
            {
                return WeatherNames[weatherNumber];
            }
            return "fine";
        }

        /// <summary>
        /// Computes the authentic Vana'diel moon phase percentage (0% to 100%) for a given Earth UTC date/time.
        /// Protocol specification and 84-day lunar calendar referenced from LandSandBoat (https://github.com/LandSandBoat/server).
        /// </summary>
        public static int GetMoonPhase(DateTime utcTime) => GetMoonPhase(utcTime, 0);

        /// <summary>As <see cref="GetMoonPhase(DateTime)"/>, on a server's clock.</summary>
        public static int GetMoonPhase(DateTime utcTime, long serverClockOffsetSeconds)
        {
            long totalDays = (GetVanadielSeconds(utcTime, serverClockOffsetSeconds) / SecondsPerVanadielDay) + (886L * 360L);
            long daysMod = ((totalDays + 26L) % 84L + 84L) % 84L;

            if (daysMod >= 42L)
            {
                return (int)(100.0 * ((daysMod - 42L) / 42.0) + 0.5);
            }
            else
            {
                return (int)(100.0 * (1.0 - (daysMod / 42.0)) + 0.5);
            }
        }

        /// <summary>
        /// Computes the moon direction (0 = neither, 1 = waning, 2 = waxing).
        /// Referenced from LandSandBoat (https://github.com/LandSandBoat/server).
        /// </summary>
        public static int GetMoonDirection(DateTime utcTime) => GetMoonDirection(utcTime, 0);

        /// <summary>As <see cref="GetMoonDirection(DateTime)"/>, on a server's clock.</summary>
        public static int GetMoonDirection(DateTime utcTime, long serverClockOffsetSeconds)
        {
            long totalDays = (GetVanadielSeconds(utcTime, serverClockOffsetSeconds) / SecondsPerVanadielDay) + (886L * 360L);
            long daysMod = ((totalDays + 26L) % 84L + 84L) % 84L;

            if (daysMod == 42L || daysMod == 0L) return 0;
            return daysMod < 42L ? 1 : 2;
        }

        /// <summary>The weekday names in <see cref="GetDayOfWeekIndex(DateTime)"/> order.</summary>
        public static readonly string[] WeekdayNames = { "Firesday", "Earthsday", "Watersday", "Windsday", "Iceday", "Lightningday", "Lightsday", "Darksday" };

        /// <summary>
        /// The calendar date and time of <paramref name="vanadielSeconds"/> since the epoch: 360-day years from C.E. 886 (the
        /// epoch, 2002-01-01 Earth), 30-day months, eight weekdays (<see cref="WeekdayNames"/>).
        /// Calendar referenced from LandSandBoat (https://github.com/LandSandBoat/server).
        /// </summary>
        public static (long Year, int Month, int Day, int Weekday, int Hour, int Minute) GetDate(long vanadielSeconds)
        {
            long day = vanadielSeconds / SecondsPerVanadielDay;
            return (day / 360 + 886, (int)(day % 360 / 30) + 1, (int)(day % 30) + 1, (int)(day % 8),
                (int)(vanadielSeconds % SecondsPerVanadielDay / 3600), (int)(vanadielSeconds % 3600 / 60));
        }

        /// <summary>
        /// Computes the Vana'diel day of the week (0 = Firesday, 1 = Earthsday, 2 = Watersday, 3 = Windsday,
        /// 4 = Iceday, 5 = Lightningday, 6 = Lightsday, 7 = Darksday) as whole days since the epoch modulo 8.
        /// Weekday ordering and derivation referenced from LandSandBoat (https://github.com/LandSandBoat/server).
        /// </summary>
        public static int GetDayOfWeekIndex(DateTime utcTime) => GetDayOfWeekIndex(utcTime, 0);

        /// <summary>As <see cref="GetDayOfWeekIndex(DateTime)"/>, on a server's clock.</summary>
        public static int GetDayOfWeekIndex(DateTime utcTime, long serverClockOffsetSeconds)
        {
            long totalDays = Math.DivRem(GetVanadielSeconds(utcTime, serverClockOffsetSeconds), SecondsPerVanadielDay, out long rem);
            if (rem < 0) totalDays--;
            return (int)(((totalDays % 8L) + 8L) % 8L);
        }

        /// <summary>
        /// Computes the 12-step moon phase index (0 to 11) for sprite-sheet animations and celestial shaders:
        /// 0: New Moon, 6: Full Moon.
        /// Derived from xi-model-viewer (https://github.com/vekien/xi-model-viewer).
        /// </summary>
        public static int GetMoonPhaseIndex(DateTime utcTime) => GetMoonPhaseIndex(utcTime, 0);

        /// <summary>As <see cref="GetMoonPhaseIndex(DateTime)"/>, on a server's clock.</summary>
        public static int GetMoonPhaseIndex(DateTime utcTime, long serverClockOffsetSeconds)
        {
            long totalDays = (GetVanadielSeconds(utcTime, serverClockOffsetSeconds) / SecondsPerVanadielDay) + (886L * 360L);
            long daysMod = ((totalDays + 26L) % 84L + 84L) % 84L;

            // 84 days per lunar cycle / 12 phases = 7 days per phase.
            // Center New Moon (phase 0) at daysMod 42 and Full Moon (phase 6) at daysMod 0/84.
            int phase = (int)MathF.Floor((((daysMod + 3.5f) % 84f) / 7.0f));
            return Math.Clamp((phase + 6) % 12, 0, 11);
        }

        /// <summary>
        /// Computes the celestial sun direction in display space (-x, -y, z; +Y up, -X east, +X west) for a Vana'diel
        /// hour (0.0 to 24.0). The client orbits the sun in the raw DAT X/Y plane as (sin a, cos a, 0) with
        /// a = hour * pi / 12, so it rises in the east at 06:00, peaks at noon, and sets in the west at 18:00; the moon
        /// is directly opposite.
        /// Orbit referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer, ui/js/environment.js
        /// sunDirDisplay, after xim EnvironmentManager).
        /// </summary>
        public static Vector3 GetSunDirection(float vanaHour)
        {
            float angle = vanaHour * (MathF.PI / 12f);
            return new Vector3(-MathF.Sin(angle), -MathF.Cos(angle), 0.0f);
        }
    }
}


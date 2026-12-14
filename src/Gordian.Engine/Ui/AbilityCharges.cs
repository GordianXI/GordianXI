using System;
using Gordian.Core.Network.Packets;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// A charged recast's times: <see cref="MaxCharges"/> charges that come back one at a time over <see cref="FullSeconds"/>
    /// (the time to regain every charge, after the server's cut). S2C 0x119 sends the seconds left until every charge is
    /// back; the client works the count out (XiPackets <c>world/server/0x0119</c>, the client's <c>GetAbilityCharges</c> /
    /// <c>GetAbilityRecastTime</c>, https://github.com/atom0s/XiPackets). <c>default</c> is an uncharged recast.
    /// </summary>
    public readonly record struct AbilityChargeTimes(int MaxCharges, int FullSeconds)
    {
        /// <summary>Whether the recast holds charges.</summary>
        public bool HasCharges => MaxCharges > 0 && FullSeconds > 0;

        /// <summary>The seconds one charge takes to come back (<c>full / charges</c>, integer division as the client does).</summary>
        public int ChargeSeconds => HasCharges ? Math.Max(1, FullSeconds / MaxCharges) : 0;

        /// <summary>
        /// The charges left with <paramref name="recastLeft"/> on the recast: <c>(full - ceil(left)) / (full / charges)</c>,
        /// integer division, clamped to 0 ... <see cref="MaxCharges"/>.
        /// </summary>
        public int Charges(TimeSpan recastLeft)
        {
            if (!HasCharges) return 0;
            int left = (int)Math.Ceiling(Math.Max(0, recastLeft.TotalSeconds));
            return Math.Clamp((FullSeconds - left) / ChargeSeconds, 0, MaxCharges);
        }

        /// <summary>The time until the next charge comes back: zero with every charge in hand.</summary>
        public TimeSpan NextCharge(TimeSpan recastLeft)
        {
            int charges = Charges(recastLeft);
            if (!HasCharges || charges >= MaxCharges) return TimeSpan.Zero;
            var next = recastLeft - TimeSpan.FromSeconds((MaxCharges - charges - 1) * ChargeSeconds);
            return next > TimeSpan.Zero ? next : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// The recasts that hold charges, with each one's base charge count and charge time, and the client's formula for the
    /// full time from S2C 0x119's <c>Calc1</c> / <c>Calc2</c> (#365). The base values are the client's own data; these come
    /// from LandSandBoat <c>sql/abilities_charges.sql</c> (https://github.com/LandSandBoat/server), the charges a job
    /// gets from the level its row names (main or support job, the highest row the level reaches, as LandSandBoat's
    /// <c>ability::GetCharge</c>). Ready's 3 x 30 s matches BG Wiki (Ready, Sic).
    /// </summary>
    public static class AbilityCharges
    {
        /// <summary>Ready (BST) and Sic's recast id.</summary>
        public const int ReadyRecastId = 102;

        /// <summary>Ready's unmerited charge times: 3 charges of 30 s.</summary>
        public static readonly AbilityChargeTimes ReadyBase = new(3, 90);

        /// <summary>Quick Draw's recast id (COR).</summary>
        public const int QuickDrawRecastId = 195;

        /// <summary>Stratagems' recast id (SCH).</summary>
        public const int StratagemRecastId = 231;

        private static readonly (int RecastId, JobId Job, int Level, int MaxCharges, int ChargeSeconds)[] Table =
        {
            (ReadyRecastId, JobId.Beastmaster, 25, 3, 30),
            (QuickDrawRecastId, JobId.Corsair, 40, 2, 60),
            (StratagemRecastId, JobId.Scholar, 10, 1, 240),
            (StratagemRecastId, JobId.Scholar, 30, 2, 120),
            (StratagemRecastId, JobId.Scholar, 50, 3, 80),
            (StratagemRecastId, JobId.Scholar, 70, 4, 60),
            (StratagemRecastId, JobId.Scholar, 90, 5, 48),
        };

        /// <summary>Whether a recast id holds charges at some level.</summary>
        public static bool IsCharged(int recastId)
        {
            foreach (var row in Table)
            {
                if (row.RecastId == recastId) return true;
            }
            return false;
        }

        /// <summary>
        /// A recast's base charges and the full base time (charges x charge time) for the jobs and levels, or <c>default</c>
        /// when the recast holds no charges for them.
        /// </summary>
        public static (int MaxCharges, int BaseSeconds) Base(int recastId, JobId mainJob, int mainLevel, JobId subJob, int subLevel)
        {
            (int, int) found = default;
            foreach (var row in Table)
            {
                if (row.RecastId != recastId) continue;
                int level = row.Job == mainJob ? mainLevel : row.Job == subJob ? subLevel : 0;
                if (level >= row.Level) found = (row.MaxCharges, row.MaxCharges * row.ChargeSeconds);
            }
            return found;
        }

        /// <summary>
        /// The full time from the base and S2C 0x119's values: <c>base + (short)Calc2 - (Calc1 &amp; 0x3F) * base / 60</c>
        /// (XiPackets <c>world/server/0x0119</c>). LandSandBoat leaves <c>Calc1</c> at 0 and sends a cut in <c>Calc2</c>.
        /// </summary>
        public static int FullSeconds(int baseSeconds, byte calc1, short calc2) =>
            Math.Max(0, baseSeconds + calc2 - (calc1 & 0x3F) * baseSeconds / 60);

        /// <summary>A recast's charge times for the jobs and levels and S2C 0x119's values; <c>default</c> when uncharged.</summary>
        public static AbilityChargeTimes For(int recastId, JobId mainJob, int mainLevel, JobId subJob, int subLevel, byte calc1, short calc2)
        {
            var (max, baseSeconds) = Base(recastId, mainJob, mainLevel, subJob, subLevel);
            return max == 0 ? default : new AbilityChargeTimes(max, FullSeconds(baseSeconds, calc1, calc2));
        }
    }
}

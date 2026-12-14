using System;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// #365: charged recasts (Ready, Quick Draw, Stratagems) take their charge count from S2C 0x119 with the client's formula
    /// (XiPackets <c>world/server/0x0119</c>) and the base values of LandSandBoat's <c>sql/abilities_charges.sql</c>.
    /// </summary>
    public class AbilityChargesTests
    {
        private static readonly long Second = System.Diagnostics.Stopwatch.Frequency;

        [Fact]
        public void Ready_Unmerited_IsThreeChargesOfThirtySeconds_AsBefore()
        {
            var ready = AbilityCharges.For(AbilityCharges.ReadyRecastId, JobId.Beastmaster, 99, JobId.Warrior, 49, 0, 0);
            Assert.Equal(AbilityCharges.ReadyBase, ready);
            Assert.Equal(30, ready.ChargeSeconds);
            // The old rule, 3 - ceil(left / 30), for every whole and half second of the recast.
            for (double left = 0; left <= 90; left += 0.5)
            {
                int old = Math.Clamp(3 - (int)Math.Ceiling(left / 30), 0, 3);
                Assert.Equal(old, ready.Charges(TimeSpan.FromSeconds(left)));
            }
        }

        [Fact]
        public void Ready_FiveMerits_Calc2FFE2_IsTwentySecondsACharge()
        {
            var ready = AbilityCharges.For(AbilityCharges.ReadyRecastId, JobId.Beastmaster, 99, JobId.None, 0, 0, unchecked((short)0xFFE2));
            Assert.Equal((3, 60, 20), (ready.MaxCharges, ready.FullSeconds, ready.ChargeSeconds));
            Assert.Equal(3, ready.Charges(TimeSpan.Zero));
            Assert.Equal(2, ready.Charges(TimeSpan.FromSeconds(20)));
            Assert.Equal(1, ready.Charges(TimeSpan.FromSeconds(21)));
            Assert.Equal(0, ready.Charges(TimeSpan.FromSeconds(60)));
            // "Next": the time to the next charge, not to all three.
            Assert.Equal(TimeSpan.FromSeconds(15), ready.NextCharge(TimeSpan.FromSeconds(55)));
            Assert.Equal(TimeSpan.FromSeconds(5), ready.NextCharge(TimeSpan.FromSeconds(25)));
            Assert.Equal(TimeSpan.Zero, ready.NextCharge(TimeSpan.Zero));
        }

        [Fact]
        public void Calc1_CutsTheFullTimeBySixtiethsOfTheBase()
        {
            Assert.Equal(90, AbilityCharges.FullSeconds(90, 0, 0));
            Assert.Equal(75, AbilityCharges.FullSeconds(90, 10, 0)); // 90 - 10 * 90 / 60
            Assert.Equal(75, AbilityCharges.FullSeconds(90, 0x40 | 10, 0)); // only the low 6 bits count
            Assert.Equal(60, AbilityCharges.FullSeconds(90, 0, -30));
        }

        [Fact]
        public void QuickDrawAndStratagems_FollowTheJobAndLevel()
        {
            Assert.Equal(new AbilityChargeTimes(2, 120), AbilityCharges.For(AbilityCharges.QuickDrawRecastId, JobId.Corsair, 99, JobId.None, 0, 0, 0));
            Assert.Equal(new AbilityChargeTimes(2, 120), AbilityCharges.For(AbilityCharges.QuickDrawRecastId, JobId.Warrior, 99, JobId.Corsair, 49, 0, 0));
            Assert.Equal(default, AbilityCharges.For(AbilityCharges.QuickDrawRecastId, JobId.Warrior, 99, JobId.Corsair, 39, 0, 0));

            // Stratagems: 240 s for every charge count, the count by the Scholar level (main or support job).
            Assert.Equal(new AbilityChargeTimes(5, 240), AbilityCharges.For(AbilityCharges.StratagemRecastId, JobId.Scholar, 99, JobId.None, 0, 0, 0));
            Assert.Equal(new AbilityChargeTimes(2, 240), AbilityCharges.For(AbilityCharges.StratagemRecastId, JobId.WhiteMage, 99, JobId.Scholar, 49, 0, 0));
            Assert.Equal(new AbilityChargeTimes(1, 240), AbilityCharges.For(AbilityCharges.StratagemRecastId, JobId.Scholar, 10, JobId.None, 0, 0, 0));
            Assert.Equal(default, AbilityCharges.For(AbilityCharges.StratagemRecastId, JobId.Scholar, 9, JobId.None, 0, 0, 0));
            Assert.Equal(48, AbilityCharges.For(AbilityCharges.StratagemRecastId, JobId.Scholar, 90, JobId.None, 0, 0, 0).ChargeSeconds);

            Assert.False(AbilityCharges.IsCharged(1));
            Assert.Equal(default, AbilityCharges.For(1, JobId.Warrior, 99, JobId.None, 0, 0, 0));
        }

        [Fact]
        public void ChargedRow_IsUsableWhileAChargeIsLeft()
        {
            var qd = new AbilityChargeTimes(2, 120);
            var row = new StockUiActionRow(StockUiActionType.JobAbility, 0, "Quick Draw", default, 0, -1, 100 * Second, null,
                GreyedInRecast: true, Charges: qd);
            Assert.False(row.IsGreyedAt(100 * Second - 60 * Second)); // 60 s left: one charge
            Assert.True(row.IsGreyedAt(100 * Second - 61 * Second)); // 61 s left: none
            Assert.False(row.IsGreyedAt(100 * Second));

            var uncharged = row with { Charges = default };
            Assert.True(uncharged.IsGreyedAt(100 * Second - 60 * Second));
        }
    }
}

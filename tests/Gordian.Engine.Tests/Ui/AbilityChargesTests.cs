using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Actions;
using Gordian.Engine.Tests.Actions;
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

        /// <summary>
        /// The rows as the retail command table has them: the shots (recast 195) and Stratagems (231) take a charge; Quick
        /// Draw itself is on recast 199 and Sic takes no charge though it shares Ready's recast, so neither shows charges.
        /// </summary>
        [Fact]
        public void Rows_HoldChargesOnlyForTheCommandsThatTakeThem()
        {
            const int QuickDraw = 124, FireShot = 125, Penury = 215, Sic = 72;
            var names = new Dictionary<int, string> { [QuickDraw] = "Quick Draw", [FireShot] = "Fire Shot", [Penury] = "Penury", [Sic] = "Sic" };
            var commands = new byte[SpellCommandTables.CommandRecordSize * 2816];
            TestCatalog.Command(commands, 512 + QuickDraw, type: 1, flags: 0x01, recastId: 199, tp: -1);
            TestCatalog.Command(commands, 512 + FireShot, type: 9, flags: 0x20, recastId: 195, tp: -1, charges: 1);
            TestCatalog.Command(commands, 512 + Penury, type: 15, flags: 0x01, recastId: 231, tp: -1, charges: 1);
            TestCatalog.Command(commands, 512 + Sic, type: 2, flags: 0x03, recastId: 102, tp: -1);
            var file = TestCatalog.Section("mgc_", DatSectionType.SpellList, new byte[SpellCommandTables.SpellRecordSize * 1024])
                .Concat(TestCatalog.Section("comm", DatSectionType.AbilityList, commands)).ToArray();
            var catalog = new ActionCatalog(SpellCommandTables.Parse(file)!, _ => null, id => names.GetValueOrDefault(id - 512));

            long now = 1000 * Second;
            StockUiActionState State(JobId main, JobId sub, int recast, int left) => new()
            {
                HasJobAbility = id => names.ContainsKey(id),
                MainJob = main, MainJobLevel = 99, SubJob = sub, SubJobLevel = 49,
                AbilityRecast = id => id == recast ? TimeSpan.FromSeconds(left) : TimeSpan.Zero,
                Now = now,
            };

            var cor = StockUiActionMenu.JobAbilityRows(catalog, State(JobId.Corsair, JobId.Scholar, 195, 100), null);
            // The shots are in Quick Draw's own list (#1340).
            var shot = Assert.Single(StockUiActionMenu.AbilityGroupRows(catalog, State(JobId.Corsair, JobId.Scholar, 195, 100), 9));
            Assert.Equal((0, TimeSpan.FromSeconds(40)), (shot.Charges.Charges(shot.RecastLeft(now)), shot.Charges.NextCharge(shot.RecastLeft(now))));
            Assert.True(shot.IsGreyedAt(now));
            Assert.False(cor.Single(r => r.Id == QuickDraw).Charges.HasCharges);
            Assert.Equal(2, cor.Single(r => r.Id == Penury).Charges.MaxCharges); // a level 49 Scholar support job

            var sch = StockUiActionMenu.JobAbilityRows(catalog, State(JobId.Scholar, JobId.None, 231, 90), null).Single(r => r.Id == Penury);
            Assert.Equal((3, TimeSpan.FromSeconds(42)), (sch.Charges.Charges(sch.RecastLeft(now)), sch.Charges.NextCharge(sch.RecastLeft(now))));

            var sic = Assert.Single(StockUiActionMenu.PetCommandRows(catalog, State(JobId.Beastmaster, JobId.None, 102, 30), null));
            Assert.False(sic.Charges.HasCharges);
            Assert.True(sic.IsGreyedAt(now)); // the whole recast holds Sic back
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

using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;
using Gordian.Engine.Tests.Actions;
using Gordian.Tests.Shared;
using Xunit;
using static Gordian.Engine.Tests.Ui.StockUiPartyActionsTests;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The job abilities that open a list of their own (#1340): Quick Draw's shots, Phantom Roll, Stratagems, the Dancer's and
    /// the Rune Fencer's, as retail lists them (local LandSandBoat, 2026-12-15).
    /// </summary>
    public class StockUiAbilityListsTests
    {
        private const ushort Shadowbind = 41, QuickDraw = 124, FireShot = 125, IceShot = 126, DarkShot = 132, Stratagems = 223;

        private static ActionCatalog Catalog()
        {
            var commands = new byte[SpellCommandTables.CommandRecordSize * 2816];
            void Add(int id, int type, int flags, int recast, int charges = 0) =>
                TestCatalog.Command(commands, 512 + id, type, flags, recast, tp: -1, charges: charges);
            Add(Shadowbind, 1, 0x20, 57);
            Add(QuickDraw, 1, 0x01, 199);
            foreach (int shot in new int[] { FireShot, IceShot, DarkShot }) Add(shot, 9, 0x20, 195, charges: 1);
            Add(Stratagems, 1, 0x01, 233);
            var file = TestCatalog.Section("mgc_", DatSectionType.SpellList, new byte[SpellCommandTables.SpellRecordSize * 1024])
                .Concat(TestCatalog.Section("comm", DatSectionType.AbilityList, commands)).ToArray();
            var names = new Dictionary<int, string>
            {
                [512 + Shadowbind] = "Shadowbind", [512 + QuickDraw] = "Quick Draw", [512 + FireShot] = "Fire Shot", [512 + IceShot] = "Ice Shot",
                [512 + DarkShot] = "Dark Shot", [512 + Stratagems] = "Stratagems",
            };
            return new ActionCatalog(SpellCommandTables.Parse(file)!, _ => null, id => names.GetValueOrDefault(id));
        }

        private static StockUiActionState State(TimeSpan shotRecast = default, params ushort[] known) => new()
        {
            HasJobAbility = id => known.Contains(id),
            MainJob = JobId.Corsair,
            MainJobLevel = 99,
            AbilityRecast = id => id == 195 ? shotRecast : TimeSpan.Zero,
        };

        private static readonly ushort[] Corsair = { Shadowbind, QuickDraw, FireShot, IceShot, DarkShot, Stratagems };

        [Fact]
        public void JobAbilities_HoldTheOpener_NotWhatItOpens()
        {
            var rows = StockUiActionMenu.JobAbilityRows(Catalog(), State(default, Corsair), null);
            Assert.Equal(new[] { "Shadowbind", "Quick Draw", "Stratagems" }, rows.Select(r => r.Name));
            Assert.Equal((StockUiActionType.AbilityList, 9), (rows[1].Type, rows[1].OpensListType));
            Assert.Equal(StockUiActionType.JobAbility, rows[0].Type);

            // Without the ability that opens it (a server that lists only the shots) the shots stay reachable.
            Assert.Equal(new[] { "Fire Shot" }, StockUiActionMenu.JobAbilityRows(Catalog(), State(default, FireShot), null).Select(r => r.Name));
        }

        [Fact]
        public void QuickDrawsList_IsTheShotsInOrder_OnTheirCharges()
        {
            var state = State(TimeSpan.FromSeconds(50), Corsair);
            var rows = StockUiActionMenu.AbilityGroupRows(Catalog(), state, 9);
            Assert.Equal(new[] { "Fire Shot", "Ice Shot", "Dark Shot" }, rows.Select(r => r.Name));
            Assert.All(rows, r => Assert.Equal((StockUiActionType.JobAbility, true, 1), (r.Type, r.Charges.HasCharges, r.Charges.Charges(r.RecastLeft(state.Now)))));
            Assert.All(rows, r => Assert.False(r.IsGreyedAt(state.Now)));

            // No charge left greys every shot, not Quick Draw.
            state = State(TimeSpan.FromSeconds(110), Corsair);
            Assert.All(StockUiActionMenu.AbilityGroupRows(Catalog(), state, 9), r => Assert.True(r.IsGreyedAt(state.Now)));
            Assert.False(StockUiActionMenu.JobAbilityRows(Catalog(), state, null).Single(r => r.Id == QuickDraw).IsGreyedAt(state.Now));
        }

        [Fact]
        public void Confirm_OpensTheList_AndUsesTheChosenShot()
        {
            var requests = new List<StockUiActionRequest>();
            var menus = Controller(requests);
            menus.OpenActionList(StockUiActionList.JobAbilities, 0, null);
            menus.Move(Gordian.Engine.Input.InputAction.MenuDown);
            menus.Activate();
            Assert.Empty(requests);
            Assert.Equal((StockUiActionList.AbilityGroup, 9), (menus.Top!.ActionList, menus.Top.ActionCategory));
            Assert.Equal(3, menus.Top.ActionRows.Count);

            menus.Move(Gordian.Engine.Input.InputAction.MenuDown);
            menus.Activate();
            var used = Assert.Single(requests);
            Assert.Equal((StockUiActionType.JobAbility, IceShot, ActionTargetFlags.Enemy), (used.Type, used.Id, used.TargetFlags));
        }

        [Fact]
        public void EmptyList_SaysSo()
        {
            var menus = Controller(new());
            var list = menus.OpenActionList(StockUiActionList.AbilityGroup, StockUiActionMenu.StratagemCommandType, null)!;
            Assert.Empty(list.ActionRows);
            Assert.Equal("No abilities available.", list.EmptyText);
        }

        /// <summary>Retail's "+ : Sort" / Manual shows over these lists too and sorts them.</summary>
        [Fact]
        public void ManualSort_WorksInTheList_AndLeavesJobAbilAlone()
        {
            var menus = Controller(new());
            var list = menus.OpenActionList(StockUiActionList.AbilityGroup, 9, null)!;
            Assert.True(list.ShowsActionOptions);
            Assert.True(menus.ToggleActionOptions());
            menus.Activate(); // Manual
            menus.Activate(); // pick Fire Shot
            menus.Move(Gordian.Engine.Input.InputAction.MenuDown);
            menus.Activate(); // Ice Shot's place
            Assert.Equal(new[] { "Ice Shot", "Fire Shot", "Dark Shot" }, menus.OpenActionList(StockUiActionList.AbilityGroup, 9, null)!.ActionRows.Select(r => r.Name));
            Assert.Equal(new[] { "Shadowbind", "Quick Draw", "Stratagems" }, menus.OpenActionList(StockUiActionList.JobAbilities, 0, null)!.ActionRows.Select(r => r.Name));
        }

        /// <summary>Every opener and what its type holds, against the retail command table.</summary>
        [Fact]
        public void RetailTable_NamesEveryList()
        {
            var resources = new ResourceManager(RetailData.SkipIfMissing());
            resources.InitializeFileTable();
            var catalog = ActionCatalog.Load(resources)!;
            var all = new StockUiActionState { HasJobAbility = _ => true, MainJob = JobId.Dancer, MainJobLevel = 99, CurrentTp = 3000 };
            var expected = new Dictionary<string, (string First, int Count, int TpCost)>
            {
                ["Phantom Roll"] = ("Fighter's Roll", 31, -1), ["Quick Draw"] = ("Fire Shot", 8, -1), ["Sambas"] = ("Drain Samba", 6, 100),
                ["Waltzes"] = ("Curing Waltz", 8, 200), ["Jigs"] = ("Spectral Jig", 3, 0), ["Steps"] = ("Quickstep", 4, 100),
                ["Flourishes I"] = ("Animated Flourish", 3, -1), ["Flourishes II"] = ("Reverse Flourish", 3, -1), ["Stratagems"] = ("Penury", 16, -1),
                ["Flourishes III"] = ("Climactic Flourish", 3, -1), ["Rune Enchantment"] = ("Ignis", 8, -1), ["Ward"] = ("Vallation", 5, -1),
                ["Effusion"] = ("Swipe", 4, -1),
            };
            var openers = StockUiActionMenu.JobAbilityRows(catalog, all, null).Where(r => r.Type == StockUiActionType.AbilityList).ToList();
            Assert.Equal(expected.Keys, openers.Select(r => r.Name));
            foreach (var opener in openers)
            {
                var rows = StockUiActionMenu.AbilityGroupRows(catalog, all, opener.OpensListType);
                Assert.Equal((opener.Name, expected[opener.Name]), (opener.Name, (rows[0].Name, rows.Count, rows[0].TpCost)));
            }
        }

        private static StockUiMenuController Controller(List<StockUiActionRequest> requests)
        {
            var catalog = Catalog();
            return new StockUiMenuController
            {
                Library = UiResourceLibrary.FromDefinitions(new[]
                {
                    List(StockUiActionMenu.AbilityListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                    List(StockUiActionMenu.AbilityOptionsMenu, 1),
                }),
                ActionRowsProvider = (list, category, target) => list == StockUiActionList.JobAbilities
                    ? StockUiActionMenu.JobAbilityRows(catalog, State(default, Corsair), target)
                    : StockUiActionMenu.AbilityGroupRows(catalog, State(default, Corsair), category),
                ActionRequested = request =>
                {
                    requests.Add(request);
                    return System.Threading.Tasks.Task.FromResult(PlayerActionResult.Ok(string.Empty));
                },
            };
        }
    }
}

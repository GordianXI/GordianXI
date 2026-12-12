// tests/Gordian.Engine.Tests/Ui/StockUiAbilityManualSortTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;
using static Gordian.Engine.Tests.Ui.StockUiPartyActionsTests;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// Job Abil., Weapon Skl. and Mount's Options window (<c>abisortw</c>: Manual alone) and their Manual sort (#1071): + puts
    /// the cursor on Manual, each list keeps its own order, Cancel after a pick drops only the pick, and the help bar's lines.
    /// </summary>
    public class StockUiAbilityManualSortTests
    {
        private static StockUiActionRow Row(StockUiActionType type, ushort id, string name) =>
            new(type, id, name, ActionTargetFlags.Self, 0, 0, 0, null);

        private static List<StockUiActionRow> JobAbilities() => new()
        {
            Row(StockUiActionType.JobAbility, 15, "Boost"), Row(StockUiActionType.JobAbility, 16, "Dodge"),
            Row(StockUiActionType.JobAbility, 17, "Focus"), Row(StockUiActionType.JobAbility, 18, "Chakra"),
        };

        /// <summary>Weapon skills whose ids overlap the job abilities', so the two orders must not mix.</summary>
        private static List<StockUiActionRow> WeaponSkills() => new()
        {
            Row(StockUiActionType.WeaponSkill, 15, "Combo"), Row(StockUiActionType.WeaponSkill, 16, "Shoulder Tackle"),
            Row(StockUiActionType.WeaponSkill, 17, "One Inch Punch"),
        };

        private static List<StockUiActionRow> Mounts() => new()
        {
            Row(StockUiActionType.Mount, 0, "Chocobo"), Row(StockUiActionType.Mount, 1, "Raptor"), Row(StockUiActionType.Mount, 2, "Tiger"),
        };

        private static StockUiMenuController Controller(Dictionary<StockUiActionList, List<StockUiActionRow>> rows)
        {
            var library = UiResourceLibrary.FromDefinitions(new[]
            {
                List(StockUiActionMenu.AbilityListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                List(StockUiActionMenu.MountListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                List(StockUiActionMenu.SpellListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                List(StockUiActionMenu.AbilityOptionsMenu, 1),
                List(StockUiActionMenu.OptionsMenu, 1, 2),
            });
            return new StockUiMenuController
            {
                Library = library,
                ActionRowsProvider = (list, _, _) => rows.TryGetValue(list, out var r) ? r : new List<StockUiActionRow>(),
            };
        }

        private static StockUiMenuController Controller() => Controller(new()
        {
            [StockUiActionList.JobAbilities] = JobAbilities(),
            [StockUiActionList.WeaponSkills] = WeaponSkills(),
            [StockUiActionList.Mounts] = Mounts(),
            [StockUiActionList.JobTraits] = new() { Row(StockUiActionType.Trait, 1, "Attack Bonus") },
            [StockUiActionList.PetCommands] = new() { Row(StockUiActionType.JobAbility, 60, "Fight") },
        });

        private static string[] Names(StockUiOpenMenu list) => list.ActionRows.Select(r => r.Name).ToArray();

        private static void To(StockUiMenuController menus, StockUiOpenMenu list, int row)
        {
            list.SelectedButtonId = row + 1;
            menus.Activate();
        }

        /// <summary>Opens <paramref name="kind"/>, presses + (the cursor lands on Manual) and confirms Manual.</summary>
        private static StockUiOpenMenu ManualList(StockUiMenuController menus, StockUiActionList kind)
        {
            menus.CloseAll();
            var list = menus.OpenActionList(kind, 0, null)!;
            Assert.True(list.ShowsActionOptions);
            Assert.True(menus.ToggleActionOptions());
            Assert.Equal(StockUiActionMenu.AbilityOptionsMenu, menus.Top!.Name);
            Assert.Equal(StockUiActionMenu.AbilityOptionsManualButton, menus.Top.SelectedButtonId);
            menus.Activate();
            Assert.Same(list, menus.Top);
            Assert.True(list.IsManualSort);
            return list;
        }

        private static string[] Open(StockUiMenuController menus, StockUiActionList kind)
        {
            menus.CloseAll();
            return Names(menus.OpenActionList(kind, 0, null)!);
        }

        [Fact]
        public void JobAbil_PlusPutsTheCursorOnManual_AndPlusAgainReturnsToTheList()
        {
            var menus = Controller();
            var list = menus.OpenActionList(StockUiActionList.JobAbilities, 0, null)!;
            Assert.True(menus.ToggleActionOptions());
            Assert.True(menus.Top!.IsActionOptions);
            Assert.Equal(StockUiActionMenu.AbilityOptionsMenu, menus.Top.Name);
            Assert.True(menus.ToggleActionOptions());
            Assert.Same(list, menus.Top);
        }

        [Theory]
        [InlineData(StockUiActionList.JobTraits)]
        [InlineData(StockUiActionList.PetCommands)]
        public void JobTraitsAndPetCommand_HaveNoOptions(StockUiActionList kind)
        {
            var menus = Controller();
            var list = menus.OpenActionList(kind, 0, null)!;
            Assert.False(list.ShowsActionOptions);
            Assert.False(menus.ToggleActionOptions());
            Assert.Same(list, menus.Top);
        }

        [Theory]
        [InlineData(StockUiActionList.Spells, true)]
        [InlineData(StockUiActionList.JobAbilities, true)]
        [InlineData(StockUiActionList.WeaponSkills, true)]
        [InlineData(StockUiActionList.Mounts, true)]
        [InlineData(StockUiActionList.PetCommands, true)]
        [InlineData(StockUiActionList.PetAbilities, true)]
        [InlineData(StockUiActionList.JobTraits, false)]
        public void TheCategoryWindowStepsAside_ButForJobTraits(StockUiActionList kind, bool hides)
        {
            var list = new StockUiOpenMenu(List(StockUiActionMenu.AbilityListMenu, 1), null, Array.Empty<string>(), null) { ActionList = kind };
            Assert.Equal(hides, list.HidesActionCategories);
        }

        [Fact]
        public void Manual_TheFirstPickTakesTheSecondsPlace_AndTheOrderOutlivesTheList()
        {
            var menus = Controller();
            var list = ManualList(menus, StockUiActionList.JobAbilities);
            To(menus, list, 0);
            To(menus, list, 3);
            Assert.Equal(new[] { "Dodge", "Focus", "Chakra", "Boost" }, Names(list));
            Assert.True(menus.OrderOf(StockUiActionList.JobAbilities)!.IsManual);
            Assert.Equal(new[] { "Dodge", "Focus", "Chakra", "Boost" }, Open(menus, StockUiActionList.JobAbilities));
        }

        [Fact]
        public void EachListKeepsItsOwnOrder()
        {
            var menus = Controller();
            var abilities = ManualList(menus, StockUiActionList.JobAbilities);
            To(menus, abilities, 2);
            To(menus, abilities, 0);
            var skills = ManualList(menus, StockUiActionList.WeaponSkills);
            To(menus, skills, 0);
            To(menus, skills, 1);
            var mounts = ManualList(menus, StockUiActionList.Mounts);
            To(menus, mounts, 2);
            To(menus, mounts, 0);

            Assert.Equal(new[] { "Focus", "Boost", "Dodge", "Chakra" }, Open(menus, StockUiActionList.JobAbilities));
            Assert.Equal(new[] { "Shoulder Tackle", "Combo", "One Inch Punch" }, Open(menus, StockUiActionList.WeaponSkills));
            Assert.Equal(new[] { "Tiger", "Chocobo", "Raptor" }, Open(menus, StockUiActionList.Mounts));
            Assert.False(menus.OrderOf(StockUiActionList.Spells)!.IsManual);
        }

        [Fact]
        public void ANewlyLearnedAbilityGoesRightAfterTheOneWithTheNextLowerId()
        {
            var rows = new Dictionary<StockUiActionList, List<StockUiActionRow>> { [StockUiActionList.JobAbilities] = JobAbilities() };
            var menus = Controller(rows);
            var list = ManualList(menus, StockUiActionList.JobAbilities);
            To(menus, list, 3);
            To(menus, list, 0);  // Chakra, Boost, Dodge, Focus
            rows[StockUiActionList.JobAbilities].Add(Row(StockUiActionType.JobAbility, 160, "Counterstance"));
            Assert.Equal(new[] { "Chakra", "Counterstance", "Boost", "Dodge", "Focus" }, Open(menus, StockUiActionList.JobAbilities));
        }

        [Fact]
        public void CancelAfterAPick_DropsOnlyThePick_ThenLeavesForTheOptionsOnManual()
        {
            var menus = Controller();
            var list = ManualList(menus, StockUiActionList.WeaponSkills);
            To(menus, list, 1);
            Assert.Equal(1, list.ManualSortFrom);

            menus.CloseTop();
            Assert.Same(list, menus.Top);
            Assert.True(list.IsManualSort);
            Assert.Null(list.ManualSortFrom);

            menus.CloseTop();
            Assert.False(list.IsManualSort);
            Assert.True(menus.Top!.IsActionOptions);
            Assert.Equal(StockUiActionMenu.AbilityOptionsManualButton, menus.Top.SelectedButtonId);
            menus.CloseTop();
            Assert.Same(list, menus.Top);
        }

        [Fact]
        public void TheSpellListsCancelAfterAPickTheSameWay()
        {
            var menus = Controller(new() { [StockUiActionList.Spells] = new() { Row(StockUiActionType.Spell, 1, "Cure"), Row(StockUiActionType.Spell, 2, "Cure II") } });
            var list = menus.OpenActionList(StockUiActionList.Spells, 1, null)!;
            Assert.True(menus.ToggleActionOptions());
            menus.Top!.SelectedButtonId = StockUiActionMenu.OptionsManualButton;
            menus.Activate();
            To(menus, list, 0);
            menus.CloseTop();
            Assert.True(list.IsManualSort);
            Assert.Null(list.ManualSortFrom);
            menus.CloseTop();
            Assert.Equal(StockUiActionMenu.OptionsManualButton, menus.Top!.SelectedButtonId);
        }

        [Fact]
        public void TheOptionsHelpBar_IsManualSorts_AndMountsReadsRearrangeYourMounts()
        {
            var titles = new Dictionary<int, string> { [64] = "Manual Sort" };
            var helps = new Dictionary<int, string> { [508] = "Manually rearrange abilities.", [997] = "Rearrange your mounts." };
            var library = UiResourceLibrary.FromDefinitions(new[]
            {
                List(StockUiActionMenu.AbilityListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                List(StockUiActionMenu.MountListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                new UiMenuDefinition
                {
                    Name = StockUiActionMenu.AbilityOptionsMenu,
                    Frame = new UiMenuFrame { X = 384, Y = 48, Width = 112, Height = 42, Anchor = UiAnchor.TopRight },
                    Buttons = new[] { new UiMenuButton { ButtonId = 1, X = 16, Y = 22, Width = 88, Height = 16, HelpTextId = 508, TitleTextId = 64 } },
                },
            });
            var menus = new StockUiMenuController
            {
                Library = library,
                ActionRowsProvider = (list, _, _) => list == StockUiActionList.Mounts ? Mounts() : JobAbilities(),
            };
            foreach (var (kind, help) in new[] { (StockUiActionList.JobAbilities, "Manually rearrange abilities."), (StockUiActionList.Mounts, "Rearrange your mounts.") })
            {
                menus.CloseAll();
                menus.OpenActionList(kind, 0, null);
                Assert.True(menus.ToggleActionOptions());
                Assert.Equal(("Manual Sort", help), StockUiMenuHelpBar.Of(menus.Top!, i => titles.GetValueOrDefault(i), i => helps.GetValueOrDefault(i)));
            }
        }

        [Fact]
        public void ManualSortHelp_IsEachListsOwnLine()
        {
            Assert.Equal((8, 9), (StockUiActionMenu.ManualSortHelp(StockUiActionList.Spells, false), StockUiActionMenu.ManualSortHelp(StockUiActionList.Spells, true)));
            Assert.Equal((10, 11), (StockUiActionMenu.ManualSortHelp(StockUiActionList.JobAbilities, false), StockUiActionMenu.ManualSortHelp(StockUiActionList.JobAbilities, true)));
            Assert.Equal((10, 11), (StockUiActionMenu.ManualSortHelp(StockUiActionList.WeaponSkills, false), StockUiActionMenu.ManualSortHelp(StockUiActionList.WeaponSkills, true)));
            Assert.Equal((998, 999), (StockUiActionMenu.ManualSortHelp(StockUiActionList.Mounts, false), StockUiActionMenu.ManualSortHelp(StockUiActionList.Mounts, true)));
        }

        /// <summary>The retail window and texts (ROM/119/51 and ROM/165/75-76). Skipped without the game install.</summary>
        [Fact]
        public void Retail_TheAbilityOptionsWindowAndTheHelpLines()
        {
            string gameDirectory = RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(gameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            Assert.NotNull(library);
            Assert.True(library!.TryGetMenu(StockUiActionMenu.AbilityOptionsMenu, out var options));
            var manual = Assert.Single(options.Buttons, StockUiMenuController.IsSelectable);
            Assert.Equal((StockUiActionMenu.AbilityOptionsManualButton, 508, 64), (manual.ButtonId, manual.HelpTextId, manual.TitleTextId));

            var help = Gordian.Core.Resources.Tables.DMsgStringTable.Parse(File.ReadAllBytes(Path.Combine(gameDirectory, "ROM", "165", "75.DAT")))!;
            string Help(int id) => help.Records[id].PrimaryText;
            Assert.Equal("Manually rearrange abilities.", Help(508));
            Assert.Equal("Rearrange your mounts.", Help(StockUiActionMenu.MountOptionsHelp));
            Assert.Equal("Select a spell or song to move.", Help(StockUiActionMenu.ManualSortHelp(StockUiActionList.Spells, false)));
            Assert.Equal("Select a spell or song to switch places with.", Help(StockUiActionMenu.ManualSortHelp(StockUiActionList.Spells, true)));
            Assert.Equal("Select an ability to move.", Help(StockUiActionMenu.ManualSortHelp(StockUiActionList.JobAbilities, false)));
            Assert.Equal("Select an ability to switch places with.", Help(StockUiActionMenu.ManualSortHelp(StockUiActionList.JobAbilities, true)));
            Assert.Equal("Select a mount to move.", Help(StockUiActionMenu.ManualSortHelp(StockUiActionList.Mounts, false)));
            Assert.Equal("Select a mount to switch with the first.", Help(StockUiActionMenu.ManualSortHelp(StockUiActionList.Mounts, true)));
        }
    }
}

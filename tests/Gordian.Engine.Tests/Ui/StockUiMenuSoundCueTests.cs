// tests/Gordian.Engine.Tests/Ui/StockUiMenuSoundCueTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The menus' system sounds against retail (local LSB, 2026-12-11, music off, sounds found by cross-correlation): the action
    /// lists' refusals buzz with retail's own lines (#1072, #1068), the main menu's page turns chime se14 (#1074), and the mouse
    /// sounds like the keys (#1075).
    /// </summary>
    public class StockUiMenuSoundCueTests
    {
        private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(20);

        private sealed class Harness
        {
            public readonly StockUiMenuController Menus;
            public readonly List<StockUiSoundCue> Cues = new();
            public readonly List<(string Channel, string Text)> Lines = new();
            public readonly List<StockUiActionRequest> Requests = new();

            public Harness(List<StockUiActionRow>? rows = null)
            {
                var library = UiResourceLibrary.FromDefinitions(new[]
                {
                    WithPageArrow(StockUiMenuControllerTests.List(StockUiMenuEntries.MainMenu, 384, 48, UiAnchor.TopRight, 1, 2, 3)),
                    WithPageArrow(StockUiMenuControllerTests.List(StockUiMenuEntries.MainMenuPage2, 384, 48, UiAnchor.TopRight, 1, 2, 7, 12)),
                    StockUiMenuControllerTests.List(StockUiActionMenu.AbilityListMenu, 16, 48, UiAnchor.TopLeft, 1, 2, 3, 4),
                    StockUiMenuControllerTests.List(StockUiActionMenu.SpellListMenu, 16, 48, UiAnchor.TopLeft, 1, 2, 3, 4),
                    StockUiMenuControllerTests.List(StockUiActionMenu.MountListMenu, 16, 48, UiAnchor.TopLeft, 1, 2, 3, 4),
                });
                Menus = new StockUiMenuController { Library = library, ActionRowsProvider = (_, _, _) => rows ?? new List<StockUiActionRow>() };
                Menus.SoundCue += Cues.Add;
                Menus.NoticePosted += m => Lines.Add(("notice", m));
                Menus.ErrorPosted += m => Lines.Add(("error", m));
                Menus.SystemPosted += m => Lines.Add(("system", m));
                Menus.ActionRequested = request =>
                {
                    Requests.Add(request);
                    return Task.FromResult(PlayerActionResult.Ok("", default));
                };
            }

            public void Press(GordianKey key)
            {
                var input = new InputState();
                input.SetKeyDown(key);
                input.MenuContext = Menus.IsOpen;
                input.Update(InputProfile.CreateCompact(), Tick);
                Menus.ProcessInput(input, Tick);
            }
        }

        /// <summary>A paged menu's left page arrow, drawn outside its frame as the DAT authors buttons 13 / 14.</summary>
        private static UiMenuDefinition WithPageArrow(UiMenuDefinition menu) => new()
        {
            Name = menu.Name,
            Frame = menu.Frame,
            Buttons = new List<UiMenuButton>(menu.Buttons)
            {
                new() { ButtonId = 13, X = -12, Y = 6, Width = 10, Height = 16, NavUp = -1, NavDown = -1, NavLeft = -1, NavRight = -1 },
            },
        };

        private static long InOneMinute => Stopwatch.GetTimestamp() + Stopwatch.Frequency * 60;

        private static StockUiActionRow Ability(string name, long recastEndsAt = 0, string? greyed = null) =>
            new(StockUiActionType.JobAbility, 1, name, ActionTargetFlags.Self, 0, -1, recastEndsAt, greyed, GreyedInRecast: true);

        [Fact]
        public void Confirm_OnAnAbilityStillRecasting_Buzzes_AndPrintsRetailsLine()
        {
            var h = new Harness(new() { Ability("Sentinel", InOneMinute) });
            h.Menus.OpenActionList(StockUiActionList.JobAbilities, 1, null);
            h.Press(GordianKey.Enter);
            h.Press(GordianKey.Enter);

            Assert.Equal(new[] { StockUiSoundCue.Unavailable, StockUiSoundCue.Unavailable }, h.Cues);
            Assert.Equal(new[] { ("system", StockUiActionMenu.AbilityRecastMessage), ("system", StockUiActionMenu.AbilityRecastMessage) }, h.Lines);
            Assert.Empty(h.Requests);
        }

        [Fact]
        public void Confirm_OnASpellStillRecasting_PrintsTheSpellLine()
        {
            var spell = new StockUiActionRow(StockUiActionType.Spell, 1, "Cure", ActionTargetFlags.Self, 0, 8, InOneMinute, null, GreyedInRecast: true);
            var h = new Harness(new() { spell });
            h.Menus.OpenActionList(StockUiActionList.Spells, 1, null);
            h.Press(GordianKey.Enter);

            Assert.Equal(StockUiSoundCue.Unavailable, Assert.Single(h.Cues));
            Assert.Equal(("system", "You must wait longer to use that spell."), Assert.Single(h.Lines));
        }

        [Fact]
        public void Confirm_OnAWeaponSkillOutOfCombat_Buzzes_AndPrintsRetailsErrorLine()
        {
            var skill = new StockUiActionRow(StockUiActionType.WeaponSkill, 32, "Fast Blade", ActionTargetFlags.Enemy, 0, -1, 0,
                StockUiActionMenu.BattleOnlyMessage);
            var h = new Harness(new() { skill });
            h.Menus.OpenActionList(StockUiActionList.WeaponSkills, 1, null);
            h.Press(GordianKey.Enter);

            Assert.Equal(StockUiSoundCue.Unavailable, Assert.Single(h.Cues));
            Assert.Equal(("error", "You can only use that command during battle."), Assert.Single(h.Lines));
            Assert.Empty(h.Requests);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Confirm_OnAMount_IsRefusedWhileTheMountRecastRuns(bool recasting)
        {
            // Retail on local LSB, 2026-12-11 (#1097 review): se4 and its own red line, and nothing goes to the server.
            var mount = new StockUiActionRow(StockUiActionType.Mount, 0, "Chocobo", ActionTargetFlags.Self, 0, -1,
                recasting ? InOneMinute : 0, null);
            var h = new Harness(new() { mount });
            h.Menus.OpenActionList(StockUiActionList.Mounts, 0, null);
            h.Press(GordianKey.Enter);

            Assert.Equal(recasting ? StockUiSoundCue.Unavailable : StockUiSoundCue.Select, Assert.Single(h.Cues));
            if (recasting)
            {
                Assert.Equal(("error", "You must wait a little while before calling forth your mount."), Assert.Single(h.Lines));
                Assert.Empty(h.Requests);
            }
            else
            {
                Assert.Equal("Chocobo", Assert.Single(h.Requests).Name);
            }
        }

        [Fact]
        public void Confirm_OnAUsableAbility_PlaysTheSelection_AndRequestsIt()
        {
            var h = new Harness(new() { Ability("Sentinel") });
            h.Menus.OpenActionList(StockUiActionList.JobAbilities, 1, null);
            h.Press(GordianKey.Enter);

            Assert.Equal(StockUiSoundCue.Select, Assert.Single(h.Cues));
            Assert.Empty(h.Lines);
            Assert.Equal("Sentinel", Assert.Single(h.Requests).Name);
        }

        [Fact]
        public void Confirm_OnAReadyMoveWithChargesLeft_GoesAheadWhileTheRecastRuns()
        {
            // Ready spends charges: a running recast does not refuse it while a charge is left.
            var move = Ability("Sheep Charge", InOneMinute) with { GreyedInRecast = false };
            var h = new Harness(new() { move });
            h.Menus.OpenActionList(StockUiActionList.PetAbilities, StockUiActionMenu.ReadyCommandType, null);
            h.Press(GordianKey.Enter);

            Assert.Equal(StockUiSoundCue.Select, Assert.Single(h.Cues));
            Assert.Single(h.Requests);
        }

        /// <summary>The refusal lines are the client's own (ROM/165/70 rows 76, 82, 89 and 92), word for word.</summary>
        [Fact]
        public void RefusalLines_AreTheClientsMessageTableRows()
        {
            string game = RetailData.SkipIfMissing();
            var table = DMsgStringTable.Parse(System.IO.File.ReadAllBytes(System.IO.Path.Combine(game, "ROM", "165", "70.DAT")))!;
            Assert.Equal(StockUiActionMenu.BattleOnlyMessage, table.Records[82].PrimaryText);
            Assert.Equal(StockUiActionMenu.SpellRecastMessage, table.Records[89].PrimaryText);
            Assert.Equal(StockUiActionMenu.AbilityRecastMessage, table.Records[92].PrimaryText);
            Assert.Equal(StockUiActionMenu.MountRecastMessage, table.Records[76].PrimaryText);
        }

        [Fact]
        public void MainMenu_RightAndLeftTurningThePage_ChimeTheMenuOpenSound()
        {
            var h = new Harness();
            h.Press(GordianKey.OemMinus);
            h.Press(GordianKey.Down);
            h.Press(GordianKey.Right);
            Assert.Equal(StockUiMenuEntries.MainMenuPage2, h.Menus.Top!.Name);
            h.Press(GordianKey.Left);
            Assert.Equal(StockUiMenuEntries.MainMenu, h.Menus.Top!.Name);

            Assert.Equal(new[] { StockUiSoundCue.MainMenuOpen, StockUiSoundCue.CursorMove, StockUiSoundCue.MainMenuOpen, StockUiSoundCue.MainMenuOpen }, h.Cues);
        }

        [Fact]
        public void Mouse_ClickOnThePageArrow_ChimesTheMenuOpenSound()
        {
            var h = new Harness();
            Assert.True(h.Menus.OpenMainMenu());
            h.Menus.SetScreenPlacements(new[] { new StockUiMenuPlacement(h.Menus.Top!, 100, 0, 1) });

            Assert.True(h.Menus.OnMouseDown(MouseButton.Left, 92, 10));

            Assert.Equal(StockUiMenuEntries.MainMenuPage2, h.Menus.Top!.Name);
            Assert.Equal(StockUiSoundCue.MainMenuOpen, Assert.Single(h.Cues));
        }

        [Fact]
        public void Mouse_HoverTicks_ClickSelects_RightClickCancels()
        {
            var h = new Harness(new() { Ability("Sentinel"), Ability("Provoke") });
            var list = h.Menus.OpenActionList(StockUiActionList.JobAbilities, 1, null)!;
            h.Menus.SetScreenPlacements(new[] { new StockUiMenuPlacement(list, 0, 0, 1) });

            // Rows are 16 px tall from y 6, 88 wide from x 16.
            Assert.True(h.Menus.OnMouseMove(30, 10)); // row 1: already selected
            Assert.Empty(h.Cues);
            h.Menus.OnMouseMove(30, 26); // row 2
            h.Menus.OnMouseMove(32, 27); // still row 2
            Assert.Equal(new[] { StockUiSoundCue.CursorMove }, h.Cues);

            Assert.True(h.Menus.OnMouseDown(MouseButton.Left, 30, 26));
            Assert.Equal(new[] { StockUiSoundCue.CursorMove, StockUiSoundCue.Select }, h.Cues);
            Assert.Equal("Provoke", Assert.Single(h.Requests).Name);

            Assert.True(h.Menus.OnMouseDown(MouseButton.Right, 30, 26));
            Assert.Equal(StockUiSoundCue.MenuCancel, h.Cues[^1]);
            Assert.False(h.Menus.IsOpen);
        }

        [Fact]
        public void Mouse_ClickOnARefusedRow_OnlyBuzzes()
        {
            var h = new Harness(new() { Ability("Sentinel", InOneMinute) });
            var list = h.Menus.OpenActionList(StockUiActionList.JobAbilities, 1, null)!;
            h.Menus.SetScreenPlacements(new[] { new StockUiMenuPlacement(list, 0, 0, 1) });

            h.Menus.OnMouseDown(MouseButton.Left, 30, 10);
            Assert.Equal(StockUiSoundCue.Unavailable, Assert.Single(h.Cues));
            Assert.Equal(("system", StockUiActionMenu.AbilityRecastMessage), Assert.Single(h.Lines));
        }
    }
}

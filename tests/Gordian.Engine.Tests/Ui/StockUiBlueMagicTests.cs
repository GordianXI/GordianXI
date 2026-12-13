// tests/Gordian.Engine.Tests/Ui/StockUiBlueMagicTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Actions;
using Gordian.Engine.Tests.Actions;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>Blue Magic's Set Spells window (#363): slots, points, the learned list, setting, removing and Remove All.</summary>
    public class StockUiBlueMagicTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const int Blu = (int)JobId.BlueMage;
        private const ushort VenomShell = 513, Maelstrom = 515, MetallicBody = 517, Sandspin = 524, Pollen = 549, Thunderbolt = 736;

        private static readonly Dictionary<int, string> Names = new()
        {
            [VenomShell] = "Venom Shell", [Maelstrom] = "Maelstrom", [MetallicBody] = "Metallic Body", [Sandspin] = "Sandspin", [Pollen] = "Pollen",
            [Thunderbolt] = "Thunderbolt",
        };

        /// <summary>
        /// Five blue spells with their retail levels (mgc_), and the Unbridled Thunderbolt (Blue Mage 95). The menu indices run
        /// against the ids, as the retail table's do, so a list sorted by them shows up (#836: retail sorts by id).
        /// </summary>
        internal static ActionCatalog Catalog()
        {
            var spells = new byte[SpellCommandTables.SpellRecordSize * 1024];
            TestCatalog.Spell(spells, Pollen, kind: 6, flags: 0x3F, mp: 8, menu: 1, (Blu, 1));
            TestCatalog.Spell(spells, Sandspin, kind: 6, flags: 0x20, mp: 10, menu: 2, (Blu, 1));
            TestCatalog.Spell(spells, MetallicBody, kind: 6, flags: 0x01, mp: 19, menu: 3, (Blu, 8));
            TestCatalog.Spell(spells, VenomShell, kind: 6, flags: 0x20, mp: 86, menu: 4, (Blu, 42));
            TestCatalog.Spell(spells, Maelstrom, kind: 6, flags: 0x20, mp: 162, menu: 5, (Blu, 61));
            TestCatalog.Spell(spells, Thunderbolt, kind: 6, flags: 0x20, mp: 138, menu: 6, (Blu, 95));
            var tables = SpellCommandTables.Parse(TestCatalog.Section("mgc_", DatSectionType.SpellList, spells))!;
            return new ActionCatalog(tables, id => Names.GetValueOrDefault(id), _ => null, id => id == Pollen ? "Restores HP." : null);
        }

        private static UiMenuDefinition List(string name, short x, short help, int rows)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= rows; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 3, Y = (short)(6 + 18 * (i - 1)), Width = 132, Height = 16,
                    NavUp = (sbyte)(i == 1 ? 1 : i - 1), NavDown = (sbyte)(i == rows ? i : i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = x, Y = 48, Width = 182, Height = 190, HelpTextId = help }, Buttons = buttons };
        }

        private static UiResourceLibrary Library() => UiResourceLibrary.FromDefinitions(new[]
        {
            List(StockUiBlueMagic.SlotsMenu, 130, StockUiBlueMagic.HelpSetSpells, 10),
            List(StockUiBlueMagic.LearnedMenu, 314, StockUiBlueMagic.HelpLearned, 10),
            List(StockUiBlueMagic.OptionsMenu, 384, -1, 3),
            List(StockUiMenuEntries.MessageYesNoMenu, 130, -1, 2),
            List(StockUiBlueMagic.TypeMenu, 384, StockUiBlueMagic.HelpType, 18),
        });

        private sealed class Harness
        {
            public readonly StockUiMenuController Menus = new() { Library = Library() };
            public readonly byte[] Slots = new byte[20];
            public readonly HashSet<ushort> Learned = new() { Pollen, Sandspin, MetallicBody, VenomShell, Maelstrom, Thunderbolt };
            public readonly List<string> Sent = new();
            public readonly List<string> Notices = new();
            public int Level = 40;
            public int Bonus;
            public bool SubJob;

            public Harness()
            {
                var catalog = Catalog();
                Menus.BlueMagicCatalog = () => catalog;
                Menus.BlueMagicState = () => new StockUiBlueMagicState(Level, SubJob, Slots, Bonus, id => Learned.Contains(id));
                Menus.NoticePosted += Notices.Add;
                Menus.BlueSpellSet = (slot, spell, sub) => Record($"set {slot} {spell} {sub}");
                Menus.BlueSpellRemove = (slot, spell, sub) => Record($"remove {slot} {spell} {sub}");
            }

            private Task Record(string what)
            {
                lock (Sent) Sent.Add(what);
                return Task.CompletedTask;
            }

            public bool HasSent(string what)
            {
                lock (Sent) return Sent.Contains(what);
            }

            /// <summary>The server's S2C 0x044 answer to a set: the slot takes the spell and the windows refresh.</summary>
            public void Server(int slot, ushort spell)
            {
                Slots[slot] = spell == 0 ? (byte)0 : (byte)(spell - 512);
                Menus.RefreshBlueMagic();
            }
        }

        private static void SpinUntil(Func<bool> condition) =>
            Assert.True(System.Threading.SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)));

        [Theory]
        [InlineData(1, 6, 10)]
        [InlineData(11, 8, 15)]
        [InlineData(40, 12, 25)]
        [InlineData(75, 20, 45)]
        [InlineData(99, 20, 55)]
        public void SlotsAndPoints_FollowTheServerRules(int level, int slots, int points)
        {
            Assert.Equal(slots, StockUiBlueMagic.SlotsAt(level));
            Assert.Equal(points, StockUiBlueMagic.BasePointsAt(level));
        }

        [Fact]
        public void UnlockLevels_MatchTheSlotCounts()
        {
            for (int slot = 1; slot <= 20; slot++)
            {
                int level = StockUiBlueMagic.UnlockLevel(slot);
                Assert.True(StockUiBlueMagic.SlotsAt(level) >= slot, $"slot {slot} at {level}");
                if (level > 1) Assert.True(StockUiBlueMagic.SlotsAt(level - 1) < slot, $"slot {slot} before {level}");
            }
        }

        [Fact]
        public void PointsTable_HasTheServerValues()
        {
            Assert.Equal(3, StockUiBlueMagic.PointsOf(VenomShell));
            Assert.Equal(5, StockUiBlueMagic.PointsOf(Maelstrom));
            Assert.Equal(1, StockUiBlueMagic.PointsOf(MetallicBody));
            Assert.Equal(2, StockUiBlueMagic.PointsOf(Sandspin));
            Assert.Equal(1, StockUiBlueMagic.PointsOf(Pollen));
            Assert.Equal(0, StockUiBlueMagic.PointsOf(512));
            Assert.Equal(0, StockUiBlueMagic.PointsOf(1000));
        }

        [Fact]
        public void OptionsWindow_IsBlusortwOnlyForABlueMage()
        {
            var h = new Harness();
            Assert.Equal(StockUiBlueMagic.OptionsMenu, h.Menus.OptionsMenuFor(StockUiActionList.Spells, StockUiActionMenu.BlueMagicKind));
            Assert.Equal(StockUiActionMenu.OptionsMenu, h.Menus.OptionsMenuFor(StockUiActionList.Spells, 1));
            h.Menus.BlueMagicState = () => null;
            Assert.Equal(StockUiActionMenu.BlueOptionsMenu, h.Menus.OptionsMenuFor(StockUiActionList.Spells, StockUiActionMenu.BlueMagicKind));
        }

        [Fact]
        public void SetSpells_ListsTheSlots_ThePoints_AndTheLearnedSpellsGreyedByLevel()
        {
            var h = new Harness();
            h.Slots[0] = (byte)(Sandspin - 512);
            var slots = h.Menus.OpenSetSpells(null)!;
            Assert.Equal(StockUiBlueMagicView.Slots, slots.BlueMagicView);
            Assert.Equal(20, slots.BlueSlots.Count);
            Assert.Equal((Sandspin, "Sandspin"), (slots.BlueSlots[0].SpellId, slots.BlueSlots[0].Name));
            Assert.False(slots.BlueSlots[11].Locked); // 12 slots at 40
            Assert.True(slots.BlueSlots[12].Locked);
            Assert.Equal((2, 25), slots.BluePoints);

            var learned = slots.BlueSpells;
            Assert.True(learned[0].TypeHeader);
            Assert.True(learned[1].RemoveAll);
            // Spell id order, and no Unbridled Thunderbolt: no slot takes it (#836, #837: retail on local LandSandBoat, 2026-12-06).
            Assert.Equal(new[] { VenomShell, Maelstrom, MetallicBody, Sandspin, Pollen }, learned.Skip(2).Select(r => r.SpellId));
            Assert.Equal("You cannot set Venom Shell at your current level.", learned[2].GreyedReason); // level 42
            Assert.Equal("You cannot set Maelstrom at your current level.", learned[3].GreyedReason);
            Assert.Null(learned[4].GreyedReason); // Metallic Body, level 8
            Assert.True(learned[5].IsSet);
            Assert.Equal(Sandspin, slots.BlueDescribedSpell);
        }

        [Fact]
        public void ConfirmOnAnEmptySlot_PicksASpell_AndSendsTheSet()
        {
            var h = new Harness();
            h.Level = 50;
            var slots = h.Menus.OpenSetSpells(null)!;
            slots.SelectedButtonId = 1;
            h.Menus.Activate();
            var learned = h.Menus.Top!;
            Assert.Equal(StockUiBlueMagicView.Learned, learned.BlueMagicView);
            Assert.True(slots.BlueLearnedOpen);
            Assert.Equal(VenomShell, learned.BlueDescribedSpell); // past "Type" and "(Remove All)"

            learned.SelectedButtonId = 3; // Venom Shell
            h.Menus.Activate();
            SpinUntil(() => h.HasSent($"set 0 {VenomShell - 512} False"));
            Assert.Same(slots, h.Menus.Top);
            Assert.False(slots.BlueLearnedOpen);
            Assert.Equal(2, slots.SelectedButtonId); // the next empty slot

            h.Server(0, VenomShell);
            Assert.Equal(VenomShell, slots.BlueSlots[0].SpellId);
            Assert.Equal((3, 30), slots.BluePoints);
        }

        [Fact]
        public void ASpellThatDoesNotFit_IsGreyed_AndSaysWhy()
        {
            var h = new Harness();
            h.Level = 1; // 10 points, 6 slots
            for (int i = 0; i < 5; i++) h.Slots[i] = (byte)(Sandspin - 512);
            var slots = h.Menus.OpenSetSpells(null)!;
            Assert.Equal((10, 10), slots.BluePoints);
            slots.SelectedButtonId = 6;
            h.Menus.Activate();
            var learned = h.Menus.Top!;
            Assert.Equal("You do not have enough Blue Magic Points to set Pollen.", learned.BlueSpells[6].GreyedReason);
            learned.SelectedButtonId = 7;
            h.Menus.Activate();
            Assert.Contains("You do not have enough Blue Magic Points to set Pollen.", h.Notices);

            // The merit and job point bonus the server reports raises the cap.
            h.Bonus = 5;
            h.Menus.RefreshBlueMagic();
            Assert.Null(learned.BlueSpells[6].GreyedReason);
        }

        [Fact]
        public void ConfirmOnASetSlot_OffersTheList_ThePickedSpellAgainRemovesIt()
        {
            var h = new Harness();
            h.SubJob = true;
            h.Level = 20;
            h.Slots[1] = (byte)(Pollen - 512);
            var slots = h.Menus.OpenSetSpells(null)!;
            slots.SelectedButtonId = 2;
            h.Menus.Activate();
            var learned = h.Menus.Top!;
            Assert.Equal(StockUiBlueMagicView.Learned, learned.BlueMagicView);
            Assert.Equal(Pollen, learned.BlueDescribedSpell); // the cursor on the set spell, drawn green
            Assert.Empty(h.Sent);
            h.Menus.Activate();
            SpinUntil(() => h.HasSent($"remove 1 {Pollen - 512} True"));
            Assert.Same(slots, h.Menus.Top);

            slots.SelectedButtonId = 10; // 8 slots at level 20
            h.Menus.Activate();
            Assert.Contains("Set 10 opens at Blue Mage level 21.", h.Notices);
        }

        [Fact]
        public void ConfirmOnASetSlot_ThenAnotherSpell_SwapsItIn()
        {
            var h = new Harness();
            h.Level = 50;
            h.Slots[0] = (byte)(Pollen - 512);
            h.Slots[1] = (byte)(Sandspin - 512);
            var slots = h.Menus.OpenSetSpells(null)!;
            slots.SelectedButtonId = 1;
            h.Menus.Activate();
            var learned = h.Menus.Top!;
            learned.SelectedButtonId = 6; // Sandspin, set in slot 2
            h.Menus.Activate();
            Assert.Contains("Sandspin is already set.", h.Notices);
            learned.SelectedButtonId = 5; // Metallic Body
            h.Menus.Activate();
            SpinUntil(() => h.HasSent($"set 0 {MetallicBody - 512} False"));
        }

        [Fact]
        public void TypeHeader_NarrowsTheListByFamily_AndAgainClearsIt()
        {
            var h = new Harness();
            h.Level = 75;
            var slots = h.Menus.OpenSetSpells(null)!;
            h.Menus.Activate();
            var learned = h.Menus.Top!;
            learned.FirstRow = 0;
            learned.SelectedButtonId = 1; // Type
            h.Menus.Activate();
            var type = h.Menus.Top!;
            Assert.Equal(StockUiBlueMagic.TypeMenu, type.Name);
            type.SelectedButtonId = 1; // Aquans
            h.Menus.Activate();
            Assert.Same(learned, h.Menus.Top);
            Assert.Equal(1, h.Menus.BlueFamily);
            Assert.Equal(new[] { VenomShell, Maelstrom, MetallicBody }.OrderBy(i => i), learned.BlueSpells.Skip(2).Select(r => r.SpellId).OrderBy(i => i));
            Assert.Equal(5, learned.BlueAllSpells.Count - 2);

            learned.SelectedButtonId = 1;
            h.Menus.Activate();
            Assert.Equal(0, h.Menus.BlueFamily);
            Assert.Equal(5, learned.BlueSpells.Count - 2);
        }

        [Fact]
        public void SpellFacts_NameTheFamily_TheBonus_AndTheTrait()
        {
            var venom = StockUiBlueSpellFacts.Of(VenomShell)!.Value;
            Assert.Equal("Aquans", StockUiBlueSpellFacts.FamilyName(venom.Family));
            Assert.Equal(("Magical", "MND+2", "Clear Mind", 4), (venom.Type, venom.Bonus, venom.Trait, venom.TraitPoints));
            Assert.Equal(18, StockUiBlueSpellFacts.Families.Count);
            Assert.Null(StockUiBlueSpellFacts.Of(1));
        }

        [Fact]
        public void RemoveAll_AsksFirst_ThenRemovesEverySetSpell()
        {
            var h = new Harness();
            h.Level = 60;
            h.Slots[0] = (byte)(Pollen - 512);
            h.Slots[3] = (byte)(VenomShell - 512);
            var slots = h.Menus.OpenSetSpells(null)!;
            slots.SelectedButtonId = 2;
            h.Menus.Activate();
            var learned = h.Menus.Top!;
            learned.FirstRow = 0;
            learned.SelectedButtonId = 2; // (Remove All)
            h.Menus.Activate();
            Assert.Equal(StockUiMenuEntries.MessageYesNoMenu, h.Menus.Top!.Name);
            h.Menus.Top.SelectedButtonId = 1;
            h.Menus.Activate();
            SpinUntil(() => h.HasSent($"remove 0 {Pollen - 512} False") && h.HasSent($"remove 3 {VenomShell - 512} False"));
        }

        [Fact]
        public void RemoveAllYes_ThenOneEscapeClosesTheLearnedList()
        {
            // #945: after a stock Yes / No is answered, the next Escape acts on the window under it (no Escape is lost).
            var h = new Harness();
            var keys = new MenuKeyboard(h.Menus);
            h.Level = 60;
            h.Slots[0] = (byte)(Pollen - 512);
            var slots = h.Menus.OpenSetSpells(null)!;
            slots.SelectedButtonId = 2;
            keys.Press(GordianKey.Enter);
            var learned = h.Menus.Top!;
            learned.FirstRow = 0;
            learned.SelectedButtonId = 2; // (Remove All)
            keys.Press(GordianKey.Enter);
            Assert.Equal(StockUiMenuEntries.MessageYesNoMenu, h.Menus.Top!.Name);
            h.Menus.Top.SelectedButtonId = 2;
            keys.Press(GordianKey.Up, GordianKey.Enter); // Yes
            SpinUntil(() => h.HasSent($"remove 0 {Pollen - 512} False"));
            var under = h.Menus.Top!;
            Assert.False(under.IsPrompt);
            keys.Press(GordianKey.Escape);
            Assert.DoesNotContain(under, h.Menus.OpenMenus);
            Assert.Same(under.Parent, h.Menus.Top);
        }

        [Fact]
        public void CancelOnTheLearnedList_GivesTheListBackToTheSlots()
        {
            var h = new Harness();
            var slots = h.Menus.OpenSetSpells(null)!;
            h.Menus.Activate();
            Assert.True(slots.BlueLearnedOpen);
            h.Menus.CloseTop();
            Assert.Same(slots, h.Menus.Top);
            Assert.False(slots.BlueLearnedOpen);
        }

        [Fact]
        public void NotABlueMage_CannotOpenSetSpells()
        {
            var h = new Harness();
            h.Level = 0;
            Assert.Null(h.Menus.OpenSetSpells(null));
            Assert.Contains("You cannot set blue magic spells on your current job.", h.Notices);
        }

        [Fact]
        public void BlueMagicList_MainMenuGreysTheUnsetSpells_CommandMenuListsOnlyTheSetOnes()
        {
            // Retail on local LandSandBoat (#686, 2026-12-05): Blue Mage 75 with Venom Shell and Sandspin set.
            var catalog = Catalog();
            var learned = new HashSet<ushort> { Pollen, Sandspin, MetallicBody, VenomShell, Maelstrom };
            var set = new HashSet<ushort> { VenomShell, Sandspin };
            StockUiActionState State(JobId main) => new()
            {
                HasSpell = learned.Contains,
                IsBlueSpellSet = set.Contains,
                MainJob = main,
                MainJobLevel = 75,
                SubJob = JobId.Warrior,
                SubJobLevel = 37,
                CurrentMp = 999,
            };
            var target = new StockUiTargetContext(StockUiTargetKind.Monster, 0x01020304, "Goblin");

            // Main menu > Magic > Blue Magic: every learned spell; the unset ones greyed, and Confirm says why.
            var rows = StockUiActionMenu.SpellRows(catalog, State(JobId.BlueMage), StockUiActionMenu.BlueMagicKind, null);
            Assert.Equal(new[] { "Venom Shell", "Maelstrom", "Metallic Body", "Sandspin", "Pollen" }, rows.Select(r => r.Name)); // id order (#836)
            Assert.Equal(new[] { "Venom Shell", "Sandspin" }, rows.Where(r => !r.IsGreyed).Select(r => r.Name));
            Assert.Equal(StockUiActionMenu.BlueSpellNotSetText, rows.Single(r => r.Name == "Pollen").GreyedReason);

            // The command menu's Magic list and its Blue Magic category: only the set spells.
            Assert.Equal(new[] { "Venom Shell", "Sandspin" },
                StockUiActionMenu.SpellRows(catalog, State(JobId.BlueMage), 0, target, usableOnly: true).Select(r => r.Name));
            Assert.Equal(new[] { "Venom Shell", "Sandspin" },
                StockUiActionMenu.SpellRows(catalog, State(JobId.BlueMage), StockUiActionMenu.BlueMagicKind, target, usableOnly: true).Select(r => r.Name));

            // Off Blue Mage the job and level reason comes first, as for any other spell.
            var warrior = StockUiActionMenu.SpellRows(catalog, State(JobId.Warrior), StockUiActionMenu.BlueMagicKind, null);
            Assert.All(warrior, r => Assert.Contains("current job and level", r.GreyedReason));
        }

        [Fact]
        public void BlueMagicList_UnbridledSpellsNeedUnbridledLearningOrWisdom_NotASlot()
        {
            // Retail on local LandSandBoat (#686, 2026-12-05): Blue Mage 99 with nothing set; Thunderbolt is greyed with
            // "Incorrect job, ..." until Unbridled Learning is used, then listed in the command menu and in white. The command
            // menu's lists show it greyed before that (#852, 2026-12-06; the maintainer's retail video on PR #860 for the
            // list of all magic).
            var catalog = Catalog();
            var learned = new HashSet<ushort> { Pollen, Thunderbolt };
            StockUiActionState State(params ushort[] effects) => new()
            {
                HasSpell = learned.Contains,
                HasStatusEffect = effects.Contains,
                MainJob = JobId.BlueMage,
                MainJobLevel = 99,
                CurrentMp = 999,
            };
            var target = new StockUiTargetContext(StockUiTargetKind.Monster, 0x01020304, "Goblin");

            var rows = StockUiActionMenu.SpellRows(catalog, State(), StockUiActionMenu.BlueMagicKind, null);
            Assert.Equal(StockUiActionMenu.UnbridledInactiveText, rows.Single(r => r.Name == "Thunderbolt").GreyedReason);
            foreach (int kind in new[] { 0, StockUiActionMenu.BlueMagicKind })
            {
                var command = Assert.Single(StockUiActionMenu.SpellRows(catalog, State(), kind, target, usableOnly: true));
                Assert.Equal(("Thunderbolt", StockUiActionMenu.UnbridledInactiveText), (command.Name, command.GreyedReason));
            }

            foreach (ushort effect in new[] { StockUiActionMenu.UnbridledLearningEffect, StockUiActionMenu.UnbridledWisdomEffect })
            {
                rows = StockUiActionMenu.SpellRows(catalog, State(effect), StockUiActionMenu.BlueMagicKind, null);
                Assert.Null(rows.Single(r => r.Name == "Thunderbolt").GreyedReason);
                Assert.Equal(StockUiActionMenu.BlueSpellNotSetText, rows.Single(r => r.Name == "Pollen").GreyedReason);
                foreach (int kind in new[] { 0, StockUiActionMenu.BlueMagicKind })
                {
                    var command = Assert.Single(StockUiActionMenu.SpellRows(catalog, State(effect), kind, target, usableOnly: true));
                    Assert.Equal(("Thunderbolt", (string?)null), (command.Name, command.GreyedReason));
                }
            }

            // Below its level (Blue Mage 95), and with Blue Mage the support job (retail NIN99/BLU49, 2026-12-06), the
            // command menu does not list it, as any spell the jobs cannot cast.
            var low = new StockUiActionState { HasSpell = learned.Contains, MainJob = JobId.BlueMage, MainJobLevel = 94, CurrentMp = 999 };
            Assert.Empty(StockUiActionMenu.SpellRows(catalog, low, StockUiActionMenu.BlueMagicKind, target, usableOnly: true));
            var support = new StockUiActionState
            {
                HasSpell = learned.Contains, MainJob = JobId.Ninja, MainJobLevel = 99, SubJob = JobId.BlueMage, SubJobLevel = 49, CurrentMp = 999,
            };
            Assert.Empty(StockUiActionMenu.SpellRows(catalog, support, StockUiActionMenu.BlueMagicKind, target, usableOnly: true));
        }

        /// <summary>The retail Set Spells windows and texts (skipped without the install).</summary>
        [Fact]
        public void RetailMenus_SetSpellsWindowsResolve()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            if (library == null) return;
            var help = rm.GetDMsgTable(DMsgCategory.MenuHelp)!;
            var messages = rm.GetDMsgTable(DMsgCategory.MenuMessages)!;

            Assert.True(library.TryGetMenu(StockUiBlueMagic.OptionsMenu, out var options));
            var setSpells = options.FindButton(StockUiBlueMagic.OptionsSetSpellsButton)!;
            Assert.Equal("Set blue magic spells.", help.Records[setSpells.HelpTextId].PrimaryText);
            Assert.True(library.TryGetMenu(StockUiBlueMagic.SlotsMenu, out var slots));
            Assert.Equal((130, 48, 10), (slots.Frame.X, slots.Frame.Y, slots.Buttons.Count(StockUiMenuController.IsSelectable)));
            Assert.Equal(StockUiBlueMagic.HelpSetSpells, slots.Frame.HelpTextId);
            Assert.True(library.TryGetMenu(StockUiBlueMagic.LearnedMenu, out var learned));
            Assert.Equal(StockUiBlueMagic.HelpLearned, learned.Frame.HelpTextId);
            Assert.True(library.TryGetMenu(StockUiBlueMagic.PointsMenu, out _));
            Assert.True(library.TryGetMenu(StockUiBlueMagic.DetailMenu, out _));
            Assert.Equal("(Remove All)", messages.Records[StockUiBlueMagic.MessageRemoveAllLabel].PrimaryText);
            Assert.Equal("Remove all set blue magic spells?", messages.Records[StockUiBlueMagic.MessageRemoveAllPrompt].PrimaryText);

            // The retail spell table: the levels this window greys by.
            var catalog = ActionCatalog.Load(rm)!;
            Assert.Equal(42, catalog.GetSpell(VenomShell)!.LevelFor(Blu));
            Assert.Equal(1, catalog.GetSpell(Pollen)!.LevelFor(Blu));
        }
    }
}

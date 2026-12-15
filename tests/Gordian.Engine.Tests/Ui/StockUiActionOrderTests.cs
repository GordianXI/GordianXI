// tests/Gordian.Engine.Tests/Ui/StockUiActionOrderTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;
using Xunit;
using static Gordian.Engine.Tests.Ui.StockUiPartyActionsTests;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The one spell order (#897): every spell list, the main menu's and the command menu's (each type's and the list of all
    /// magic), is a view of it; Manual in a list moves only that list's spells within their places; Auto sorts the list's type
    /// (all magic: every type); newly learned spells take their place in their type's order; the order survives a relog.
    /// </summary>
    public class StockUiActionOrderTests
    {
        private const int White = 1, Black = 2, Ninjutsu = 4;

        private static StockUiActionRow Spell(ushort id, string name, int kind, int menuIndex = 0) =>
            new(StockUiActionType.Spell, id, name, ActionTargetFlags.Self, 0, 0, 0, null, SpellKind: kind, MenuIndex: menuIndex);

        /// <summary>
        /// A WHM's white magic with the spell table's menu indices (ROM/118/114 +0x3E, read 2026-12-13): Cura (93) and Cura II
        /// (474) come right after Curaga (7), and Raise (12) after them, though their ids are higher or lower.
        /// </summary>
        private static List<StockUiActionRow> WhiteByMenu() => new()
        {
            Spell(1, "Cure", White, 1), Spell(7, "Curaga", White, 7), Spell(12, "Raise", White, 14),
            Spell(93, "Cura", White, 12), Spell(474, "Cura II", White, 13), Spell(135, "Reraise", White, 17),
            Spell(244, "Unlisted", White, 0),
        };

        /// <summary>A WHM/NIN's learned spells, in the provider's spell id order (Refresh II's id is past the black magic's).</summary>
        private static List<StockUiActionRow> Learned() => new()
        {
            Spell(1, "Cure", White), Spell(2, "Cure II", White), Spell(4, "Cure IV", White), Spell(144, "Fire", Black),
            Spell(145, "Fire II", Black), Spell(338, "Utsusemi: Ichi", Ninjutsu), Spell(339, "Utsusemi: Ni", Ninjutsu),
            Spell(473, "Refresh II", White),
        };

        /// <summary>
        /// A controller whose provider lists <paramref name="learned"/> by category (0: all), and from the "command menu"
        /// (<paramref name="usable"/> set) only the spells it names, as the command menu lists only what you can cast.
        /// </summary>
        private static StockUiMenuController Controller(List<StockUiActionRow> learned, HashSet<ushort>? usable = null, StockUiActionOrder? order = null)
        {
            var library = UiResourceLibrary.FromDefinitions(new[]
            {
                List(StockUiActionMenu.SpellListMenu, 16, 96, UiAnchor.BottomLeft, Enumerable.Range(1, StockUiActionMenu.VisibleRows).ToArray()),
                List(StockUiActionMenu.OptionsMenu, 1, 2),
            });
            var menus = new StockUiMenuController
            {
                Library = library,
                ActionRowsProvider = (_, category, _) => learned
                    .Where(r => (category == 0 || r.SpellKind == category) && (usable == null || usable.Contains(r.Id))).ToList(),
            };
            if (order != null) menus.SetOrder(StockUiActionList.Spells, order);
            return menus;
        }

        private static string[] Open(StockUiMenuController menus, int category)
        {
            menus.CloseAll();
            return Names(menus.OpenActionList(StockUiActionList.Spells, category, null)!);
        }

        private static string[] Names(StockUiOpenMenu list) => list.ActionRows.Select(r => r.Name).ToArray();

        private static void Options(StockUiMenuController menus, int button)
        {
            Assert.True(menus.ToggleActionOptions());
            menus.Top!.SelectedButtonId = button;
            menus.Activate();
        }

        /// <summary>Opens a list, picks Manual, and moves the row at <paramref name="from"/> to <paramref name="to"/>.</summary>
        private static string[] Move(StockUiMenuController menus, int category, int from, int to)
        {
            menus.CloseAll();
            var list = menus.OpenActionList(StockUiActionList.Spells, category, null)!;
            Options(menus, StockUiActionMenu.OptionsManualButton);
            Assert.True(list.IsManualSort);
            list.SelectedButtonId = from + 1;
            menus.Activate();
            list.SelectedButtonId = to + 1;
            menus.Activate();
            return Names(list);
        }

        [Fact]
        public void Default_GroupsByTypeThenId_EvenWhereIdsInterleave()
        {
            var menus = Controller(Learned());
            Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Refresh II", "Fire", "Fire II", "Utsusemi: Ichi", "Utsusemi: Ni" }, Open(menus, 0));
            Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Refresh II" }, Open(menus, White));
        }

        [Fact]
        public void ManualInATypesList_ShowsInEveryList_TheCommandMenusAndAllMagicToo()
        {
            var learned = Learned();
            var usable = new HashSet<ushort>(learned.Select(r => r.Id));
            var menus = Controller(learned, usable);
            Assert.Equal(new[] { "Cure II", "Cure", "Cure IV", "Refresh II" }, Move(menus, White, 1, 0));

            // The command menu's White Magic list without Cure IV (say, a level the sub job cannot reach) keeps the order.
            usable.Remove(4);
            Assert.Equal(new[] { "Cure II", "Cure", "Refresh II" }, Open(menus, White));
            // The list of all magic: the same order, the other types in their Auto places.
            Assert.Equal(new[] { "Cure II", "Cure", "Refresh II", "Fire", "Fire II", "Utsusemi: Ichi", "Utsusemi: Ni" }, Open(menus, 0));
        }

        /// <summary>
        /// Retail on local LSB (#24, 2026-12-13, <c>24-white-magic-manual-cure-moved-to-row-3.png</c>): Cure picked and dropped
        /// on Cure III's row read Cure II, Cure III, Cure. A move, the rows between shifting up, not a swap; <c>mix.dat</c>'s
        /// order went 1, 2, 3 to 2, 3, 1.
        /// </summary>
        [Fact]
        public void ManualMovingDown_ShiftsTheRowsBetweenUp_AsRetailDoes()
        {
            var menus = Controller(Learned());
            Assert.Equal(new[] { "Cure II", "Cure IV", "Cure", "Refresh II" }, Move(menus, White, 0, 2));
        }

        [Fact]
        public void ManualInAFilteredList_KeepsTheHiddenSpellsInTheirPlaces()
        {
            var learned = Learned();
            var usable = new HashSet<ushort>(learned.Select(r => r.Id));
            var menus = Controller(learned, usable);
            Assert.Equal(new[] { "Cure II", "Cure", "Cure IV", "Refresh II" }, Move(menus, White, 1, 0)); // the main menu

            // Refresh II to the top of the command menu's White Magic list, which lacks Cure IV.
            usable.Remove(4);
            Assert.Equal(new[] { "Refresh II", "Cure II", "Cure" }, Move(menus, White, 2, 0));

            // The main menu's list: Cure IV keeps its place (the third), not pushed to the end.
            usable.Add(4);
            Assert.Equal(new[] { "Refresh II", "Cure II", "Cure IV", "Cure" }, Open(menus, White));
        }

        [Fact]
        public void ManualInAllMagic_InterleavesTypes_AndEachTypesListIsAFilteredView()
        {
            var menus = Controller(Learned());
            // Utsusemi: Ni (row 7) next to Cure IV (row 2).
            Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Utsusemi: Ni", "Refresh II", "Fire", "Fire II", "Utsusemi: Ichi" }, Move(menus, 0, 7, 3));
            Assert.Equal(new[] { "Utsusemi: Ni", "Utsusemi: Ichi" }, Open(menus, Ninjutsu));
            Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Refresh II" }, Open(menus, White));

            // Manual in the Ninjutsu list swaps the two within the places they hold.
            Assert.Equal(new[] { "Utsusemi: Ichi", "Utsusemi: Ni" }, Move(menus, Ninjutsu, 1, 0));
            Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Utsusemi: Ichi", "Refresh II", "Fire", "Fire II", "Utsusemi: Ni" }, Open(menus, 0));
        }

        [Fact]
        public void AutoInATypesList_ResetsOnlyThatType_AutoInAllMagicResetsEverything()
        {
            var menus = Controller(Learned());
            Move(menus, White, 3, 0);  // Refresh II first
            Move(menus, Black, 1, 0);  // Fire II above Fire
            Move(menus, 0, 7, 0);      // Utsusemi: Ni to the very top
            Assert.Equal(new[] { "Utsusemi: Ni", "Refresh II", "Cure", "Cure II", "Cure IV", "Fire II", "Fire", "Utsusemi: Ichi" }, Open(menus, 0));

            menus.CloseAll();
            menus.OpenActionList(StockUiActionList.Spells, Ninjutsu, null);
            Options(menus, StockUiActionMenu.OptionsAutoButton);
            Assert.Equal(new[] { "Refresh II", "Cure", "Cure II", "Cure IV", "Fire II", "Fire", "Utsusemi: Ichi", "Utsusemi: Ni" }, Open(menus, 0));

            menus.CloseAll();
            menus.OpenActionList(StockUiActionList.Spells, White, null);
            Options(menus, StockUiActionMenu.OptionsAutoButton);
            Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Refresh II" }, Open(menus, White));
            Assert.Equal(new[] { "Fire II", "Fire" }, Open(menus, Black));

            menus.CloseAll();
            menus.OpenActionList(StockUiActionList.Spells, 0, null);
            Options(menus, StockUiActionMenu.OptionsAutoButton);
            Assert.False(menus.OrderOf(StockUiActionList.Spells)!.IsManual);
            Assert.Equal(new[] { "Fire", "Fire II" }, Open(menus, Black));
        }

        [Fact]
        public void ANewlyLearnedSpellTakesItsPlaceById()
        {
            var learned = Learned();
            var menus = Controller(learned);
            Move(menus, White, 0, 2); // Cure under Cure IV: Cure II, Cure IV, Cure, Refresh II
            learned.Add(Spell(3, "Cure III", White));
            learned.Add(Spell(146, "Fire III", Black));
            learned.Add(Spell(503, "Impact", Black));
            Assert.Equal(new[] { "Cure II", "Cure III", "Cure IV", "Cure", "Refresh II" }, Open(menus, White));
            Assert.Equal(new[] { "Fire", "Fire II", "Fire III", "Impact" }, Open(menus, Black));
            // A type the order has never held goes after the lower types.
            learned.Add(Spell(260, "Foe Requiem", 3));
            Assert.Equal("Foe Requiem", Open(menus, 0)[^3]);
        }

        [Fact]
        public void TheOrderIsSavedPerCharacter_AndOutlivesARelog()
        {
            string dir = Path.Combine(Path.GetTempPath(), "spell-order-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "spell_order.json");
            try
            {
                var order = StockUiActionOrder.LoadOrDefault(path);
                Assert.False(order.IsManual);
                order.Changed += () => order.SaveToFile(path);
                var menus = Controller(Learned(), order: order);
                Move(menus, 0, 7, 3);
                Assert.True(File.Exists(path));

                // A relog: a new session, its order read from the file.
                var relogged = Controller(Learned(), order: StockUiActionOrder.LoadOrDefault(path));
                Assert.Equal(new[] { "Cure", "Cure II", "Cure IV", "Utsusemi: Ni", "Refresh II", "Fire", "Fire II", "Utsusemi: Ichi" }, Open(relogged, 0));

                // An unreadable file falls back to the default and is kept aside.
                File.WriteAllText(path, "{ not json");
                Assert.False(StockUiActionOrder.LoadOrDefault(path).IsManual);
                Assert.True(File.Exists(path + ".bad"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        private static void Auto(StockUiMenuController menus, int category)
        {
            menus.CloseAll();
            menus.OpenActionList(StockUiActionList.Spells, category, null);
            Options(menus, StockUiActionMenu.OptionsAutoButton);
        }

        private static readonly string[] WhiteInIdOrder = { "Cure", "Curaga", "Raise", "Cura", "Reraise", "Unlisted", "Cura II" };
        private static readonly string[] WhiteInAutoOrder = { "Cure", "Curaga", "Cura", "Cura II", "Raise", "Reraise", "Unlisted" };

        /// <summary><see cref="WhiteByMenu"/> with three black spells whose menu indices put Fire VI (849) before Blizzard (149).</summary>
        private static List<StockUiActionRow> WhiteAndBlackByMenu()
        {
            var learned = WhiteByMenu();
            learned.AddRange(new[] { Spell(148, "Fire V", Black, 201), Spell(149, "Blizzard", Black, 203), Spell(849, "Fire VI", Black, 202) });
            return learned;
        }

        /// <summary>
        /// A list never sorted is in spell id order, as retail's (#836, and an untouched mix.dat, #24). Auto sorts a type by the
        /// spell table's menu index (#1174; Gemini's Black and White Magic on local LSB, 2026-12-13, read from mix.dat): Cura
        /// and Cura II after Curaga, then Raise and Reraise; a spell without a menu index last.
        /// </summary>
        [Fact]
        public void DefaultIsIdOrder_AutoSortsTheTypeByMenuIndex_AsRetailDoes()
        {
            var menus = Controller(WhiteAndBlackByMenu());
            Assert.Equal(WhiteInIdOrder, Open(menus, White));
            Auto(menus, White);
            Assert.Equal(WhiteInAutoOrder, Open(menus, White));
            Assert.Equal(new[] { "Fire V", "Blizzard", "Fire VI" }, Open(menus, Black)); // still unsorted
            Auto(menus, 0);
            Assert.Equal(new[] { "Fire V", "Fire VI", "Blizzard" }, Open(menus, Black));
        }

        [Fact]
        public void AManualMove_LeavesTheOtherTypesInTheirOwnOrder()
        {
            var menus = Controller(WhiteAndBlackByMenu());
            Move(menus, Black, 1, 0);
            Assert.Equal(WhiteInIdOrder, Open(menus, White));
            Auto(menus, White);
            Assert.Equal(WhiteInAutoOrder, Open(menus, White));
            Assert.Equal(new[] { "Blizzard", "Fire V", "Fire VI" }, Open(menus, Black));
        }

        [Fact]
        public void AutoOutlivesARelog_AndANewSpellTakesItsMenuIndexPlace()
        {
            string dir = Path.Combine(Path.GetTempPath(), "spell-order-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "spell_order.json");
            try
            {
                var order = new StockUiActionOrder();
                order.Changed += () => order.SaveToFile(path);
                var learned = WhiteByMenu();
                learned.RemoveAll(r => r.Id == 93);
                var menus = Controller(learned, order: order);
                Auto(menus, White);
                Assert.Equal(new[] { "Cure", "Curaga", "Cura II", "Raise", "Reraise", "Unlisted" },
                    Open(Controller(learned, order: StockUiActionOrder.LoadOrDefault(path)), White));

                Move(menus, White, 4, 0); // Reraise to the top
                learned.Add(Spell(93, "Cura", White, 12));
                // Cura goes right after Curaga, the spell before it in menu index order, not by its id (after Raise, 12).
                Assert.Equal(new[] { "Reraise", "Cure", "Curaga", "Cura", "Cura II", "Raise", "Unlisted" },
                    Open(Controller(learned, order: StockUiActionOrder.LoadOrDefault(path)), White));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        [Fact]
        public void ImportRetail_ReplacesTheOrder_AndPlacesMissingSpellsByTheOrderTheTypeWasIn()
        {
            static Gordian.Core.Resources.RetailSpellOrderFile MixDat(params ushort[] ids) =>
                Gordian.Core.Resources.RetailSpellOrderFile.Parse(RetailSpellOrderBytes.Build(ids))!;
            var table = WhiteByMenu().ToDictionary(r => r.Id, r => (r.SpellKind, r.MenuIndex));
            (int, int)? SpellOf(ushort id) => table.TryGetValue(id, out var spell) ? spell : null;
            var order = new StockUiActionOrder();
            var menus = Controller(WhiteByMenu(), order: order);
            Move(menus, White, 5, 0);
            int saves = 0;
            order.Changed += () => saves++;

            // An Auto-sorted file without Cura, and with a spell the table lacks.
            Assert.Equal(6, order.ImportRetail(MixDat(1, 7, 474, 12, 135, 244, 999), SpellOf));
            Assert.Equal(1, saves);
            Assert.Equal(WhiteInAutoOrder, Open(menus, White));

            // A file in id order without Cura: Cura goes by its id, after Raise.
            Assert.Equal(6, order.ImportRetail(MixDat(1, 7, 12, 135, 244, 474), SpellOf));
            Assert.Equal(WhiteInIdOrder, Open(menus, White));

            // A file with no order changes nothing.
            Assert.Equal(0, order.ImportRetail(MixDat(), SpellOf));
            Assert.Equal(2, saves);
            Assert.Equal(WhiteInIdOrder, Open(menus, White));
        }
    }
}

// tests/Gordian.App.Tests/Graphics/StockUiActionListWindowTests.cs
using System.Collections.Generic;
using System.Diagnostics;
using Gordian.App.Graphics;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The spell list and its info window (#240) rendered from the retail <c>magic</c>, <c>subwindo</c> and <c>magiconw</c>
    /// resources on D3D11, laid out as the maintainer's retail captures of 2026-10-11 (GORDIAN_UI_DUMP writes the frame).
    /// </summary>
    public class StockUiActionListWindowTests
    {
        [Fact]
        public void RendersSpellListWithIconsGreyedRowsScrollbarAndInfoWindow()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;

            long recastEnds = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 30;
            // Songs with their element notes (icons 32-39), as the capture's Bard list.
            var rows = new List<StockUiActionRow>
            {
                new(StockUiActionType.Spell, 405, "Fowl Aubade", ActionTargetFlags.Self, 38, 0, 0, null),
                new(StockUiActionType.Spell, 406, "Herb Pastoral", ActionTargetFlags.Self, 36, 0, recastEnds, null),
                new(StockUiActionType.Spell, 375, "Foe Requiem VIII", ActionTargetFlags.Enemy, 38, 0, 0, "You cannot cast Foe Requiem VIII on your current job and level."),
            };
            for (int i = 0; i < 12; i++) rows.Add(new(StockUiActionType.Spell, (ushort)(410 + i), $"Song {i}", ActionTargetFlags.Self, 32 + i % 8, 0, 0, null));
            var menus = new StockUiMenuController
            {
                Library = screen.Library,
                ActionRowsProvider = (_, _, _) => rows,
            };
            var list = menus.OpenActionList(StockUiActionList.Spells, 5, null)!;
            Assert.True(list.CanScroll);
            var frame = list.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var anchor = (screen.Width - 128f, screen.Height - 100f);
            var shot = screen.Render(r =>
            {
                StockUiMenuWindow.Draw(r, screen.Library, screen.Font, list, at, Stopwatch.GetTimestamp(), logFont: screen.LogFont);
                StockUiMenuWindow.DrawActionInfo(r, screen.Library, screen.Font, list, anchor, 1, Stopwatch.GetTimestamp(), 1000);
            }, "gpu_magic_list.png");

            int px = (int)at.X, py = (int)at.Y;
            // Names 35 px in (19 past the row button at 16), on the fourth row (y 4 + 48; the first is selected, pink).
            Assert.True(screen.HasLightPixel(shot, px + 35, px + 120, py + 52 + 8), "no spell name on the fourth row");
            // The note icon in the row's first 16 px: coloured pixels.
            bool icon = false;
            for (int x = px + 16; x < px + 32 && !icon; x++)
            {
                for (int y = py + 52; y < py + 68 && !icon; y++)
                {
                    var p = screen.Pixel(shot, x, y);
                    icon = System.Math.Max(p.R, System.Math.Max(p.G, p.B)) - System.Math.Min(p.R, System.Math.Min(p.G, p.B)) > 50;
                }
            }
            Assert.True(icon, "no icon on the fourth row");
            // The info window above the anchor: "MP Cost" and "Next" lines with light glyphs.
            int infoTop = (int)anchor.Item2 - 44;
            Assert.True(screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 12), "no MP Cost label");
            Assert.True(screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 30), "no Next label");
        }

        /// <summary>
        /// Pictures 1000 and up come from <c>magico2w</c> (ROM/324/95, #361): Inner Strength (1065, <c>sp2_02_m</c>), Clarion
        /// Call (1073) and a trust (1000, <c>fa_1_1</c>) draw their own picture with no small icon to fall back on.
        /// </summary>
        [Fact]
        public void RendersPicturesFromTheSecondIconGroup()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var rows = new List<StockUiActionRow>
            {
                new(StockUiActionType.JobAbility, 836, "Inner Strength", ActionTargetFlags.Self, 1065, -1, 0, null),
                new(StockUiActionType.JobAbility, 844, "Clarion Call", ActionTargetFlags.Self, 1073, -1, 0, null),
                new(StockUiActionType.Spell, 896, "Shantotto", ActionTargetFlags.Self, 1000, 0, 0, null),
            };
            var menus = new StockUiMenuController { Library = screen.Library, ActionRowsProvider = (_, _, _) => rows };
            var list = menus.OpenActionList(StockUiActionList.JobAbilities, 0, null)!;
            var frame = list.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var shot = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, list, at, 0, logFont: screen.LogFont), "gpu_second_icon_group.png");
            int px = (int)at.X, py = (int)at.Y;
            for (int row = 0; row < rows.Count; row++)
            {
                bool icon = false;
                int top = py + 4 + row * 16;
                for (int x = px + 16; x < px + 32 && !icon; x++)
                {
                    for (int y = top; y < top + 16 && !icon; y++)
                    {
                        var p = screen.Pixel(shot, x, y);
                        icon = System.Math.Max(p.R, System.Math.Max(p.G, p.B)) - System.Math.Min(p.R, System.Math.Min(p.G, p.B)) > 50;
                    }
                }
                Assert.True(icon, $"no picture on row {row} ({rows[row].Name})");
            }
        }

        /// <summary>#365: a shot or Stratagem shows "Charge" over "Next" in the info window; an uncharged ability only "Next".</summary>
        [Fact]
        public void RendersChargeLineForAChargedAbility()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            long now = Stopwatch.GetTimestamp();
            var anchor = (screen.Width - 128f, screen.Height - 100f);
            bool ChargeLine(AbilityChargeTimes charges, string dump)
            {
                var rows = new List<StockUiActionRow>
                {
                    new(StockUiActionType.JobAbility, 125, "Fire Shot", ActionTargetFlags.Enemy, 48, -1, now + Stopwatch.Frequency * 45, null, GreyedInRecast: true, Charges: charges),
                };
                var menus = new StockUiMenuController { Library = screen.Library, ActionRowsProvider = (_, _, _) => rows };
                var list = menus.OpenActionList(StockUiActionList.JobAbilities, 0, null)!;
                var shot = screen.Render(r => StockUiMenuWindow.DrawActionInfo(r, screen.Library, screen.Font, list, anchor, 1, now, 0), dump);
                int infoTop = (int)anchor.Item2 - 44;
                Assert.True(screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 30), "no Next label");
                return screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 12);
            }
            Assert.True(ChargeLine(new AbilityChargeTimes(2, 120), "gpu_charge_info.png"), "no Charge label");
            Assert.False(ChargeLine(default, "gpu_uncharged_info.png"), "a Charge label without charges");
        }

        /// <summary>
        /// #1340: the first line of a job ability's own list, as retail shows it (local LSB, 2026-12-15): a dance's "TP Cost",
        /// "Charge" over the empty Stratagems list, nothing over an ability with neither.
        /// </summary>
        [Theory]
        [InlineData(11, 100, true, true)]
        [InlineData(16, 0, true, true)]
        [InlineData(14, -1, true, false)]
        [InlineData(StockUiActionMenu.StratagemCommandType, -1, false, true)]
        [InlineData(8, -1, false, false)]
        public void RendersTheInfoWindowOfAnAbilityList(int commandType, int tpCost, bool hasRow, bool firstLine)
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var anchor = (screen.Width - 128f, screen.Height - 100f);
            var rows = new List<StockUiActionRow>();
            if (hasRow) rows.Add(new(StockUiActionType.JobAbility, 184, "Drain Samba", ActionTargetFlags.Self, 46, -1, 0, null, TpCost: tpCost));
            var menus = new StockUiMenuController { Library = screen.Library, ActionRowsProvider = (_, _, _) => rows };
            var list = menus.OpenActionList(StockUiActionList.AbilityGroup, commandType, null)!;
            var shot = screen.Render(r => StockUiMenuWindow.DrawActionInfo(r, screen.Library, screen.Font, list, anchor, 1, Stopwatch.GetTimestamp(), 0), $"gpu_ability_list_info_{commandType}.png");
            int infoTop = (int)anchor.Item2 - 44;
            Assert.True(screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 30), "no Next label");
            Assert.Equal(firstLine, screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 12));
        }

        [Fact]
        public void RendersPetRowAndBloodPactInfoWindow()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var rows = new List<StockUiActionRow>
            {
                new(StockUiActionType.JobAbility, 513, "Poison Nails", ActionTargetFlags.Enemy, 22, 11, 0, null),
            };
            var menus = new StockUiMenuController { Library = screen.Library, ActionRowsProvider = (_, _, _) => rows };
            var list = menus.OpenActionList(StockUiActionList.PetAbilities, 6, null)!;
            var anchor = (screen.Width - 128f, screen.Height - 100f);
            var shot = screen.Render(r =>
            {
                StockUiPartyWindow.DrawPetRow(r, screen.Font, "Garuda", 100, 300, 400, 1);
                StockUiMenuWindow.DrawActionInfo(r, screen.Library, screen.Font, list, anchor, 1, Stopwatch.GetTimestamp(), 0, ("Garuda", (byte)100));
            }, "gpu_pet_row.png");
            Assert.True(screen.HasLightPixel(shot, 300, 340, 405, 150), "no pet name");
            int infoTop = (int)anchor.Item2 - 44;
            Assert.True(screen.HasLightPixel(shot, (int)anchor.Item1 + 6, (int)anchor.Item1 + 50, infoTop + 8, 150), "no pet name in the info window");
            Assert.True(screen.HasLightPixel(shot, (int)anchor.Item1 + 7, (int)anchor.Item1 + 60, infoTop + 30), "no MP Cost label");
        }

        [Fact]
        public void RendersEmptyMountListText()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = new StockUiMenuController { Library = screen.Library };
            var list = menus.OpenActionList(StockUiActionList.Mounts, 0, null)!;
            Assert.Equal("No mounts available.", list.EmptyText);
            var frame = list.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var shot = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, list, at, 0, logFont: screen.LogFont), "gpu_mount_list.png");
            Assert.True(screen.HasLightPixel(shot, (int)at.X + 11, (int)at.X + 120, (int)at.Y + 20 + 8), "no empty-list text");
        }

        /// <summary>
        /// The mount list (#87) in the DAT's <c>mount</c> window, as the retail capture (Mounts.mp4, 30 s): every owned mount's
        /// name in the log font 35 px in, its paw, and the scrollbar past twelve rows.
        /// </summary>
        [Fact]
        public void RendersMountList()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            string[] names = { "Chocobo", "Raptor", "Tiger", "Crab", "Red Crab", "Bomb", "Sheep", "Morbol", "Crawler", "Fenrir", "Beetle", "Moogle", "Magic Pot" };
            var unlocked = new List<int>();
            for (int i = 0; i < names.Length; i++) unlocked.Add(i);
            var rows = StockUiActionMenu.MountRows(unlocked, id => names[id], _ => null, System.TimeSpan.Zero, 0);
            var menus = new StockUiMenuController { Library = screen.Library, ActionRowsProvider = (_, _, _) => rows };
            var list = menus.OpenActionList(StockUiActionList.Mounts, 0, null)!;
            Assert.Equal(StockUiActionMenu.MountListMenu, list.Menu.Name);
            Assert.True(list.CanScroll);
            var frame = list.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var shot = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, list, at, 0, logFont: screen.LogFont), "gpu_mount_list_rows.png");
            int px = (int)at.X, py = (int)at.Y;
            Assert.True(screen.HasLightPixel(shot, px + 35, px + 120, py + 20 + 8), "no mount name on the second row");
            // The paw before each mount (magico2w 86 / 87, #361): coloured pixels in the first row's 16 px.
            bool paw = false;
            for (int x = px + 16; x < px + 32 && !paw; x++)
            {
                for (int y = py + 4; y < py + 20 && !paw; y++)
                {
                    var p = screen.Pixel(shot, x, y);
                    paw = System.Math.Max(p.R, System.Math.Max(p.G, p.B)) - System.Math.Min(p.R, System.Math.Min(p.G, p.B)) > 50;
                }
            }
            Assert.True(paw, "no paw on the first row");
        }
    }
}

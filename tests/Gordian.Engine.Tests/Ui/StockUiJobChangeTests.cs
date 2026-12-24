// tests/Gordian.Engine.Tests/Ui/StockUiJobChangeTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The moogle's Change Jobs (#1284, C2S 0x100): the windows, what may be picked and what is sent.</summary>
    public class StockUiJobChangeTests
    {
        private const int Warrior = 1, Monk = 2, WhiteMage = 3, RedMage = 5, Paladin = 7, Corsair = 17;

        internal static UiMenuDefinition Menu(string name, int x, int y, int width, int height, int count, int columns = 1) => new()
        {
            Name = name,
            Frame = new UiMenuFrame { X = (short)x, Y = (short)y, Width = (short)width, Height = (short)height },
            Buttons = Enumerable.Range(1, count).Select(i => new UiMenuButton
            {
                ButtonId = (short)i, X = (short)(16 + 126 * ((i - 1) % columns)), Y = (short)(6 + 16 * ((i - 1) / columns)), Width = 88, Height = 16,
                NavUp = (sbyte)Math.Max(1, i - columns), NavDown = (sbyte)Math.Min(count, i + columns), NavLeft = (sbyte)i, NavRight = (sbyte)i,
            }).ToList(),
        };

        private sealed class Harness
        {
            public StockUiJobs Jobs = new(Corsair, RedMage, 0x7FFFFF & ~(1u << Paladin), Levels());
            public readonly List<(JobId Main, JobId Support)> Sent = new();
            public readonly List<string> Notices = new();
            public readonly StockUiMenuController Menus;
            public bool InHouse = true;

            private static byte[] Levels()
            {
                var levels = new byte[24];
                levels[Warrior] = 20;
                levels[WhiteMage] = 99;
                levels[RedMage] = 49;
                levels[Corsair] = 99;
                levels[Monk] = 3;
                return levels;
            }

            public Harness()
            {
                Menus = new StockUiMenuController
                {
                    Library = UiResourceLibrary.FromDefinitions(new[]
                    {
                        Menu(StockUiMogHouse.MoogleMenu, 16, 208, 112, 120, 7), Menu(StockUiMogHouse.AwayMoogleMenu, 16, 272, 112, 56, 3),
                        Menu(StockUiJobChange.Menu, 16, 256, 112, 40, 2), Menu(StockUiJobChange.ListMenu, 16, 48, 268, 186, 22, columns: 2),
                    }),
                    InMogHouse = () => InHouse,
                    Jobs = () => Jobs,
                    JobChangeRequested = (main, support) =>
                    {
                        Sent.Add((main, support));
                        return Task.CompletedTask;
                    },
                };
                Menus.NoticePosted += Notices.Add;
            }

            public void Press(int button)
            {
                Menus.Top!.SelectedButtonId = button;
                Menus.Activate();
            }

            public StockUiOpenMenu OpenList(int which)
            {
                Assert.True(Menus.OpenMoogleMenu());
                Press(3);
                Press(which);
                Assert.Equal(StockUiJobChange.ListMenu, Menus.Top!.Name);
                return Menus.Top;
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ChangeJobs_OpensFromBothMoogles_WithTheMooglesLine(bool inHouse)
        {
            var h = new Harness { InHouse = inHouse };
            int opened = 0;
            h.Menus.HomeJobChangeOpened += () => opened++;
            Assert.True(h.Menus.OpenMoogleMenu());
            Assert.Equal(0, opened);
            h.Press(3);
            Assert.Equal(StockUiJobChange.Menu, h.Menus.Top!.Name);
            Assert.Equal(inHouse ? 1 : 0, opened); // only the Mog House moogle spins (#1481)
            Assert.Equal("Moogle : Chaaange...job! Kupopopooo!", Assert.Single(h.Notices));
        }

        [Fact]
        public void TheMooglesLine_TakesTheTablesTextAndColour()
        {
            var h = new Harness();
            var lines = new List<(byte, string)>();
            h.Menus.SystemMessageText = (id, _) => id == StockUiJobChange.MoogleMessage ? "From the table" : null;
            h.Menus.SystemMessageColourCode = _ => 0x8D;
            h.Menus.TableLinePosted += (code, text) => lines.Add((code, text));
            h.Menus.OpenMoogleMenu();
            h.Press(3);
            Assert.Equal((0x8D, "Moogle : From the table"), Assert.Single(lines));
        }

        [Theory]
        [InlineData(StockUiJobChange.MainButton, JobId.WhiteMage, JobId.None)]
        [InlineData(StockUiJobChange.SupportButton, JobId.None, JobId.WhiteMage)]
        public void PickingAJob_SendsIt_AndGoesBack(int which, JobId main, JobId support)
        {
            var h = new Harness();
            h.OpenList(which);
            h.Press(WhiteMage);
            Assert.Equal((main, support), Assert.Single(h.Sent));
            Assert.Equal(StockUiJobChange.Menu, h.Menus.Top!.Name);
            Assert.Equal(which, h.Menus.Top.SelectedButtonId);
        }

        [Theory]
        [InlineData(StockUiJobChange.MainButton, Corsair)]
        [InlineData(StockUiJobChange.MainButton, RedMage)]
        [InlineData(StockUiJobChange.SupportButton, Corsair)]
        [InlineData(StockUiJobChange.SupportButton, RedMage)]
        [InlineData(StockUiJobChange.MainButton, Paladin)] // not unlocked
        [InlineData(StockUiJobChange.SupportButton, Paladin)]
        public void CurrentAndLockedJobs_DoNothing(int which, int job)
        {
            var h = new Harness();
            var list = h.OpenList(which);
            h.Notices.Clear();
            h.Press(job);
            Assert.Empty(h.Sent);
            Assert.Same(list, h.Menus.Top);
            Assert.Empty(h.Notices);
        }

        [Fact]
        public void TheList_ShowsLevels_AndMarksMainSupportAndLocked()
        {
            var h = new Harness();
            var list = h.OpenList(StockUiJobChange.MainButton);
            Assert.Equal(("L.99", StockUiJobChange.MainLevelTint), (list.SideTexts[Corsair].Text, list.SideTexts[Corsair].Tint!.Value));
            Assert.Equal(("L.49", StockUiJobChange.SupportLevelTint), (list.SideTexts[RedMage].Text, list.SideTexts[RedMage].Tint!.Value));
            Assert.Equal("L.20", list.SideTexts[Warrior].Text);
            Assert.Null(list.SideTexts[Warrior].Tint);
            Assert.True(list.IsGreyed(Paladin));
            Assert.False(list.SideTexts.ContainsKey(Paladin));
            // One digit ends where two do.
            Assert.Equal(126 + 8.5f, list.SideTexts[Monk].X - list.SideTexts[Warrior].X, 3);
            // Retail stands the list where Main Job / Support Job were.
            Assert.Equal((StockUiJobChange.ListBottom, UiAnchor.BottomLeft), (list.Menu.Frame.Y + list.Menu.Frame.Height, list.Menu.Frame.Anchor));
        }

        [Fact]
        public void AnOpenList_FollowsTheServersJobs()
        {
            var h = new Harness();
            var list = h.OpenList(StockUiJobChange.MainButton);
            h.Jobs = h.Jobs with { Main = WhiteMage };
            h.Menus.OnJobsChanged();
            Assert.Equal(StockUiJobChange.MainLevelTint, list.SideTexts[WhiteMage].Tint);
            Assert.Null(list.SideTexts[Corsair].Tint);
        }

        [Fact]
        public void BothLists_ShareOneRememberedCursor()
        {
            var h = new Harness();
            h.OpenList(StockUiJobChange.MainButton);
            h.Press(WhiteMage);
            h.Press(StockUiJobChange.SupportButton);
            Assert.Equal(WhiteMage, h.Menus.Top!.SelectedButtonId);
        }

        [Fact]
        public void WithoutASupportJob_ItsRowIsGreyed_AndOnlyBuzzes()
        {
            var h = new Harness();
            var cues = new List<StockUiSoundCue>();
            h.Menus.SoundCue += cues.Add;
            h.Jobs = new StockUiJobs(Warrior, 0, 0x7E, h.Jobs.Levels);
            h.Menus.OpenMoogleMenu();
            h.Press(3);
            var menu = h.Menus.Top!;
            Assert.True(menu.IsGreyed(StockUiJobChange.SupportButton));
            Assert.False(menu.IsGreyed(StockUiJobChange.MainButton));
            h.Notices.Clear();
            cues.Clear();

            // The cursor still goes to the row, and Confirm there only buzzes.
            var keys = new MenuKeyboard(h.Menus);
            keys.Press(GordianKey.Down);
            Assert.Equal(StockUiJobChange.SupportButton, menu.SelectedButtonId);
            cues.Clear();
            keys.Press(GordianKey.Enter);
            Assert.Same(menu, h.Menus.Top);
            Assert.Equal(StockUiSoundCue.Unavailable, Assert.Single(cues));
            Assert.Empty(h.Notices);

            // The server unlocks it while the window is open.
            h.Jobs = h.Jobs with { Unlocked = 0x7F };
            h.Menus.OnJobsChanged();
            Assert.False(menu.IsGreyed(StockUiJobChange.SupportButton));
            h.Press(StockUiJobChange.SupportButton);
            Assert.Equal(StockUiJobChange.ListMenu, h.Menus.Top!.Name);
        }

        [Fact]
        public void JobInfo_KeepsTheUnlockedJobs()
        {
            var payload = new byte[124];
            payload[4] = Corsair;
            payload[7] = RedMage;
            BitConverter.TryWriteBytes(payload.AsSpan(8), 0x0002007Fu);
            var player = new LocalPlayerState();
            player.UpdateFromJobInfo(new S2C_0x01B_JobInfo(payload));
            Assert.Equal(0x0002007Fu, player.UnlockedJobs);
            Assert.True(player.IsJobUnlocked(Corsair));
            Assert.False(player.IsJobUnlocked(Paladin));
            Assert.False(player.IsJobUnlocked(0)); // bit 0 is the support job, not a job
        }
    }
}

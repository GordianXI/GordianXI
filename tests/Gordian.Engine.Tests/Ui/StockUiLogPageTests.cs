// tests/Gordian.Engine.Tests/Ui/StockUiLogPageTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Engine.Input;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class StockUiLogPageTests
    {
        private static UiMenuButton Button(int id, short x, short y, short w, short h, int up, int down, int left, int right) => new()
        {
            ButtonId = (short)id, X = x, Y = y, Width = w, Height = h,
            NavUp = (sbyte)up, NavDown = (sbyte)down, NavLeft = (sbyte)left, NavRight = (sbyte)right,
        };

        private static UiMenuDefinition Menu(string name, short x, short y, UiAnchor anchor, short width, short height, IEnumerable<UiMenuButton> buttons) => new()
        {
            Name = name,
            Frame = new UiMenuFrame { X = x, Y = y, Width = width, Height = height, Anchor = anchor },
            Buttons = buttons.ToList(),
        };

        private static IEnumerable<UiMenuButton> Ring(int count, short x, short y0, short pitch, short width) =>
            Enumerable.Range(1, count).Select(i => Button(i, x, (short)(y0 + pitch * (i - 1)), width, 16, i == 1 ? count : i - 1, i == count ? 1 : i + 1, i, i));

        /// <summary>The Log and Effects windows as the English menu DAT authors them (ROM/119/51).</summary>
        private static StockUiMenuController Controller() => new()
        {
            Library = UiResourceLibrary.FromDefinitions(new[]
            {
                Menu(StockUiConfigPages.LogWindowMenu, 384, 48, UiAnchor.TopRight, 112, 58,
                    Ring(3, 16, 6, 16, 88).Append(Button(4, 0, 0, 112, 8, -1, -1, -1, -1))),
                Menu(StockUiConfigPages.LogCategoryMenu, 384, 48, UiAnchor.TopRight, 112, 74,
                    Ring(4, 16, 6, 16, 88).Append(Button(5, 0, 0, 112, 8, -1, -1, -1, -1))),
                Menu(StockUiConfigPages.LogListMenu, 16, 48, UiAnchor.TopLeft, 366, 248, Ring(14, 34, 21, 16, 256)),
                Menu(StockUiConfigPages.EffectsPage, 16, 48, UiAnchor.TopLeft, 366, 248,
                    Enumerable.Range(1, 14).Select(i => Button(i, 34, (short)(21 + 16 * (i - 1)), 256, 16, i == 1 ? 16 : i - 1, i == 14 ? 26 : i + 1, i == 1 ? 16 : i - 1, i == 14 ? 26 : i + 1))),
                Menu(StockUiMenuEntries.YesNoMenu, 16, 256, UiAnchor.BottomLeft, 112, 42, Ring(2, 16, 6, 16, 88)),
            }),
        };

        /// <summary>A fresh character's lists (retail with no cnf.dat, #1146): chat in Window 2 only, everything else in Window 1 only.</summary>
        [Fact]
        public void DefaultRouting_PutsChatInWindow2_AndTheRestInWindow1()
        {
            uint window1 = StockUiChatLog.DefaultWindow1Types, window2 = StockUiChatLog.DefaultWindow2Types;
            foreach (var type in Enum.GetValues<ChatLogType>())
            {
                if (type == ChatLogType.Unlisted) continue; // on no list: always Window 1 (#1523)
                bool chat = type <= ChatLogType.NpcConversation;
                Assert.Equal(chat, (window2 & StockUiChatLog.Bit(type)) != 0);
                Assert.Equal(!chat, (window1 & StockUiChatLog.Bit(type)) != 0);
            }
            Assert.NotEqual(0u, window1 & StockUiChatLog.Bit(ChatLogType.BasicSystem));
            Assert.Equal(0u, StockUiChatLog.AllTypes & StockUiChatLog.Bit(ChatLogType.Unlisted));
            var settings = new StockUiSettings();
            Assert.Equal((int)window1, settings.GetValue(StockUiSettingKey.LogWindow1Types));
            Assert.Equal((int)window2, settings.GetValue(StockUiSettingKey.LogWindow2Types));
        }

        [Fact]
        public void Log_ShowsALineInEveryWindowWhoseListHasItsType()
        {
            uint window1 = StockUiChatLog.Bit(ChatLogType.Say) | StockUiChatLog.Bit(ChatLogType.OthersLose);
            uint window2 = StockUiChatLog.Bit(ChatLogType.Say) | StockUiChatLog.Bit(ChatLogType.Party) | StockUiChatLog.Bit(ChatLogType.SelfLose);
            var log = new StockUiChatLog { MultiWindow = true, Window1Types = () => window1, Window2Types = () => window2 };
            var t = new DateTime(2026, 10, 4, 12, 0, 0);
            log.Add(new ChatLogLine(ChatLogChannel.Say, "say", t));
            log.Add(new ChatLogLine(ChatLogChannel.Party, "party", t.AddSeconds(1)));
            log.Add(new ChatLogLine(ChatLogChannel.Combat, "you take 5", t.AddSeconds(2), StockUiFontColorId.SelfDamage, ChatLogType.SelfLose));
            log.Add(new ChatLogLine(ChatLogChannel.Combat, "it takes 5", t.AddSeconds(3), StockUiFontColorId.OthersDamage, ChatLogType.OthersLose));
            log.Add(new ChatLogLine(ChatLogChannel.Linkshell, "in neither", t.AddSeconds(4)));

            var lines = new List<ChatLogLine>();
            log.CopyVisible(1, 10, lines);
            Assert.Equal(new[] { "say", "it takes 5" }, lines.Select(l => l.Text));
            log.CopyVisible(2, 10, lines);
            Assert.Equal(new[] { "say", "party", "you take 5" }, lines.Select(l => l.Text));
            Assert.Equal(2, log.AddedCount(1));
            Assert.Equal(3, log.AddedCount(2));

            // Without multi-window, Window 1 shows every line once, in order, the one neither list has included.
            log.MultiWindow = false;
            log.CopyVisible(1, 10, lines);
            Assert.Equal(new[] { "say", "party", "you take 5", "it takes 5", "in neither" }, lines.Select(l => l.Text));
            Assert.Equal(5, log.AddedCount(1));
            lines.Clear();
            Assert.Equal(5, log.CopyTab(StockUiLogTab.Window1, 0, 10, lines));
        }

        /// <summary>Opens Window 1's Chat list on a fresh controller.</summary>
        private static (StockUiMenuController Menus, StockUiOpenMenu List) OpenChatList()
        {
            var menus = Controller();
            Assert.True(menus.Open(StockUiConfigPages.LogWindowMenu));
            menus.Activate();                                   // Window 1
            Assert.Equal(StockUiConfigPages.LogCategoryMenu, menus.Top!.Name);
            Assert.Equal(1, menus.Top.LogWindow);
            menus.Activate();                                   // Chat
            Assert.Equal(StockUiListKind.LogRouting, menus.Top!.ListKind);
            return (menus, menus.Top);
        }

        [Fact]
        public void LogPage_ChatList_HasRetailsRowsAndTitle_AndIsOffInWindow1()
        {
            var (_, list) = OpenChatList();
            Assert.Equal("Log Settings (Window 1)", list.ClientTitle);
            Assert.Equal(13, list.Rows.Count);
            Assert.Equal("Immediate vicinity (\"Say\")", list.Rows[0].Text);
            Assert.All(list.Rows, r => Assert.False(r.Marked)); // chat is in Window 2 only by default
        }

        [Fact]
        public void LogPage_ListStopsAtItsEnds()
        {
            var (menus, list) = OpenChatList();
            menus.Move(InputAction.MenuUp);
            Assert.Equal(1, list.SelectedButtonId);
            for (int i = 0; i < 12; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(13, list.SelectedButtonId);
            menus.Move(InputAction.MenuDown);                   // thirteen rows in fourteen: stays
            Assert.Equal(13, list.SelectedButtonId);
        }

        [Fact]
        public void LogPage_ARowSwitchesItsTypeInThatWindowOnly()
        {
            var (menus, list) = OpenChatList();
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown);                   // Party (retail order: Say, Tell, Party ...)
            Assert.Equal(ChatLogType.Party, list.LogRows[list.EntryIndex(list.SelectedButtonId)].Type);
            menus.Activate();                                   // ON in Window 1; Window 2 keeps it too
            Assert.True(list.Rows[2].Marked);
            Assert.NotEqual(0, menus.Settings.GetValue(StockUiSettingKey.LogWindow1Types) & (int)StockUiChatLog.Bit(ChatLogType.Party));
            Assert.NotEqual(0, menus.Settings.GetValue(StockUiSettingKey.LogWindow2Types) & (int)StockUiChatLog.Bit(ChatLogType.Party));

            menus.CloseTop();
            menus.CloseTop();
            menus.Move(InputAction.MenuDown);                   // Window 2
            menus.Activate();
            menus.Activate();                                   // Chat
            var list2 = menus.Top!;
            Assert.All(list2.Rows, r => Assert.True(r.Marked));
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown);
            menus.Activate();                                   // Party OFF in Window 2 only
            Assert.Equal(0, menus.Settings.GetValue(StockUiSettingKey.LogWindow2Types) & (int)StockUiChatLog.Bit(ChatLogType.Party));
            Assert.NotEqual(0, menus.Settings.GetValue(StockUiSettingKey.LogWindow1Types) & (int)StockUiChatLog.Bit(ChatLogType.Party));
        }

        [Fact]
        public void LogPage_LeftAndRightSwitchWindows_AndTheCategoryMenuFollows()
        {
            var (menus, list) = OpenChatList();
            menus.Move(InputAction.MenuRight);
            Assert.Equal(2, list.LogWindow);
            Assert.Equal("Log Settings (Window 2)", list.ClientTitle);
            Assert.All(list.Rows, r => Assert.True(r.Marked));
            menus.Move(InputAction.MenuLeft);
            Assert.Equal(1, list.LogWindow);
            Assert.All(list.Rows, r => Assert.False(r.Marked));

            menus.Move(InputAction.MenuRight);
            menus.CloseTop();
            Assert.Equal(2, menus.Top!.LogWindow);
            menus.Move(InputAction.MenuDown);                   // For Self, Window 2: OFF by default
            menus.Activate();
            Assert.Equal(6, menus.Top!.Rows.Count);
            Assert.All(menus.Top.Rows, r => Assert.False(r.Marked));
        }

        /// <summary>
        /// A settings file from before #1146 that never saved the Log page keeps those builds' split (battle in Window 2, the
        /// rest in Window 1) through later saves, so an existing character's windows don't swap; a new character's file
        /// takes retail's.
        /// </summary>
        [Fact]
        public void OlderSettingsFile_WithoutLogLists_KeepsTheOldSplitAcrossSaves()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gordian-log-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                uint battle = 0;
                for (var type = ChatLogType.SelfRecover; type <= ChatLogType.CallsForHelp; type++) battle |= StockUiChatLog.Bit(type);
                System.IO.File.WriteAllText(path, "{\"Values\": {\"LogMultiWindow\": 1}}");
                var settings = StockUiSettings.LoadOrDefault(path);
                Assert.Equal((int)battle, settings.GetValue(StockUiSettingKey.LogWindow2Types));
                Assert.Equal((int)(StockUiChatLog.AllTypes & ~battle), settings.GetValue(StockUiSettingKey.LogWindow1Types));
                settings.SetValue(StockUiSettingKey.LogMultiWindow, 2);
                settings.SaveToFile(path);
                Assert.Equal((int)battle, StockUiSettings.LoadOrDefault(path).GetValue(StockUiSettingKey.LogWindow2Types));

                new StockUiSettings().SaveToFile(path);
                Assert.Equal((int)StockUiChatLog.DefaultWindow2Types, StockUiSettings.LoadOrDefault(path).GetValue(StockUiSettingKey.LogWindow2Types));
            }
            finally { System.IO.File.Delete(path); }
        }

        /// <summary>A settings file from before #1146 saved only Window 2's types; Window 1 gets the rest, the split those builds had.</summary>
        [Fact]
        public void OlderSettingsFile_GivesWindow1TheTypesWindow2DoesNotHave()
        {
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "gordian-log-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                int window2 = (int)(StockUiChatLog.Bit(ChatLogType.SelfLose) | StockUiChatLog.Bit(ChatLogType.Party));
                System.IO.File.WriteAllText(path, "{\"Values\": {\"LogWindow2Types\": " + window2 + "}}");
                var settings = StockUiSettings.LoadOrDefault(path);
                Assert.Equal(window2, settings.GetValue(StockUiSettingKey.LogWindow2Types));
                Assert.Equal((int)(StockUiChatLog.AllTypes & ~(uint)window2), settings.GetValue(StockUiSettingKey.LogWindow1Types));
            }
            finally { System.IO.File.Delete(path); }
        }

        [Fact]
        public async Task LogPage_DefaultAsksThenRestoresTheRouting()
        {
            var menus = Controller();
            menus.Settings.SetValue(StockUiSettingKey.LogWindow1Types, 0);
            menus.Settings.SetValue(StockUiSettingKey.LogWindow2Types, 0);
            Assert.True(menus.Open(StockUiConfigPages.LogWindowMenu));
            menus.Move(InputAction.MenuUp);                     // Default
            Assert.Equal(StockUiConfigPages.LogDefaultButton, menus.Top!.SelectedButtonId);
            menus.Activate();
            Assert.Equal(StockUiMenuEntries.YesNoMenu, menus.Top!.Name);
            menus.Move(InputAction.MenuUp);                     // Yes
            menus.Activate();
            // The answer arrives on a pool thread, which can be slow under load (#1182).
            for (int i = 0; i < 500 && (menus.Settings.GetValue(StockUiSettingKey.LogWindow1Types) == 0
                                        || menus.Settings.GetValue(StockUiSettingKey.LogWindow2Types) == 0); i++)
                await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal((int)StockUiChatLog.DefaultWindow1Types, menus.Settings.GetValue(StockUiSettingKey.LogWindow1Types));
            Assert.Equal((int)StockUiChatLog.DefaultWindow2Types, menus.Settings.GetValue(StockUiSettingKey.LogWindow2Types));
        }

        [Fact]
        public void EffectsPage_RowsToggleTheirFilterBits_AndTheListScrolls()
        {
            var menus = Controller();
            Assert.True(menus.Open(StockUiConfigPages.EffectsPage));
            var list = menus.Top!;
            Assert.Equal(StockUiListKind.Effects, list.ListKind);
            Assert.Equal(18, list.Rows.Count);
            Assert.True(list.CanScroll);
            Assert.All(list.Rows, r => Assert.False(r.Marked));
            menus.Activate();
            Assert.Equal(1, menus.Settings.GetValue(StockUiSettingKey.EffectFilters));
            Assert.True(list.Rows[0].Marked);
            for (int i = 0; i < 17; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(4, list.FirstRow);
            Assert.Equal("Screen shaking", list.Rows[list.EntryIndex(list.SelectedButtonId)].Text);
            Assert.Equal("You → monster", list.Rows[2].Text);
            // Down on the last row and Up on the first stay put (retail, #1145).
            menus.Move(InputAction.MenuDown);
            Assert.Equal(4, list.FirstRow);
            Assert.Equal(14, list.SelectedButtonId);
            for (int i = 0; i < 20; i++) menus.Move(InputAction.MenuUp);
            Assert.Equal(0, list.FirstRow);
            Assert.Equal(1, list.SelectedButtonId);
            for (int i = 0; i < 17; i++) menus.Move(InputAction.MenuDown);
            menus.Activate();
            Assert.Equal(1 | (1 << 17), menus.Settings.GetValue(StockUiSettingKey.EffectFilters));
        }
    }
}

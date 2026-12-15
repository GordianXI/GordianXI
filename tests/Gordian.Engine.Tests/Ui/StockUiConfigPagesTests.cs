// tests/Gordian.Engine.Tests/Ui/StockUiConfigPagesTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class StockUiConfigPagesTests
    {
        /// <summary>A page whose buttons link up/down in a ring and left/right to themselves (as the DAT option rows do).</summary>
        private static UiMenuDefinition Page(string name, params int[] buttonIds)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 0; i < buttonIds.Length; i++)
            {
                int id = buttonIds[i];
                int up = buttonIds[(i - 1 + buttonIds.Length) % buttonIds.Length];
                int down = buttonIds[(i + 1) % buttonIds.Length];
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)id, X = 78, Y = (short)(62 + 32 * i), Width = 88, Height = 16,
                    NavUp = (sbyte)up, NavDown = (sbyte)down, NavLeft = (sbyte)id, NavRight = (sbyte)id,
                });
            }
            return new UiMenuDefinition
            {
                Name = name,
                Frame = new UiMenuFrame { X = 16, Y = 48, Width = 366, Height = 248, Anchor = UiAnchor.TopLeft },
                Buttons = buttons,
            };
        }

        /// <summary>The Chat Filters list as the DAT links it: 14 rows, the first linking up to 16 and the last down to 26.</summary>
        private static UiMenuDefinition FilterList()
        {
            var buttons = new List<UiMenuButton>();
            for (int row = 1; row <= 14; row++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)row, X = 34, Y = (short)(21 + 16 * (row - 1)), Width = 256, Height = 16,
                    NavUp = (sbyte)(row == 1 ? 16 : row - 1), NavDown = (sbyte)(row == 14 ? 26 : row + 1),
                    NavLeft = (sbyte)(row == 1 ? 16 : row - 1), NavRight = (sbyte)(row == 14 ? 26 : row + 1),
                });
            }
            return new UiMenuDefinition
            {
                Name = StockUiConfigPages.ChatFiltersPage,
                Frame = new UiMenuFrame { X = 16, Y = 48, Width = 366, Height = 248, Anchor = UiAnchor.TopLeft },
                Buttons = buttons,
            };
        }

        private static StockUiMenuController Controller() => new()
        {
            Library = UiResourceLibrary.FromDefinitions(new[]
            {
                Page(StockUiConfigPages.GameplayPage, 1, 2, 3, 4),
                Page(StockUiConfigPages.GlobalPage, 1, 2, 3, 9),
                Page(StockUiConfigPages.Misc2Page, 7),
                Page(StockUiConfigPages.Misc4Page, 1, 2, 3, 4, 5, 6),
                FilterList(),
            }),
        };

        [Fact]
        public void EveryPageRowMapsToADefinedSetting_AndChoicesAreDistinct()
        {
            foreach (var page in StockUiConfigPages.All)
            {
                var buttons = new HashSet<int>();
                foreach (var row in page.Rows)
                {
                    Assert.True(StockUiSettings.Definitions.ContainsKey(row.Key), $"{page.Menu} {row.Label}");
                    switch (row)
                    {
                        case StockUiOptionRow option:
                            var values = new HashSet<int>();
                            foreach (var choice in option.Choices)
                            {
                                Assert.True(buttons.Add(choice.ButtonId), $"{page.Menu} button {choice.ButtonId} used twice");
                                Assert.True(values.Add(choice.Value), $"{page.Menu} {row.Label} value {choice.Value} twice");
                                Assert.InRange(choice.Value, row.Definition.Min, row.Definition.Max);
                            }
                            Assert.NotEqual(0, option.ButtonFor(row.Definition.Default));
                            break;
                        case StockUiSliderRow slider:
                            Assert.True(buttons.Add(slider.ButtonId), $"{page.Menu} button {slider.ButtonId} used twice");
                            break;
                    }
                }
            }
            Assert.Equal(StockUiConfigPages.ChatFilters.Count, StockUiConfigPages.ChatFilters.Select(f => (f.Word, f.Bit, f.HoldBit)).Distinct().Count());
            Assert.Equal(55, StockUiConfigPages.ChatFilters.Count); // retail's list, four captured screens
        }

        [Fact]
        public void OptionRow_ConfirmSelectsTheChoice_MarksIt_AndRaisesChanged()
        {
            var menus = Controller();
            var changes = new List<(StockUiSettingKey Key, int Value)>();
            menus.Settings.Changed += (k, v) => changes.Add((k, v));
            Assert.True(menus.Open(StockUiConfigPages.GameplayPage));

            var page = menus.Top!;
            Assert.True(page.IsMarked(1));             // Auto-target ON is the default
            Assert.False(page.IsMarked(2));
            menus.Move(InputAction.MenuDown);          // 2 = OFF
            menus.Activate();
            Assert.Equal(0, menus.Settings.GetValue(StockUiSettingKey.AutoTarget));
            Assert.True(page.IsMarked(2));
            Assert.False(page.IsMarked(1));
            Assert.Equal((StockUiSettingKey.AutoTarget, 0), Assert.Single(changes));

            // The Global page's auto-disconnect row carries values, not indices: button 4 is 20, a fresh character's (#1146).
            Assert.True(menus.Open(StockUiConfigPages.GlobalPage));
            Assert.True(menus.Top!.IsMarked(4));
            Assert.True(menus.Top.IsMarked(1));        // Chat Language Filter ON
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown);          // 3 = 10 minutes
            menus.Activate();
            Assert.Equal(10, menus.Settings.GetValue(StockUiSettingKey.AutoDisconnectMinutes));
            Assert.True(menus.Top.IsMarked(3));
        }

        /// <summary>A fresh character's rows that #1146 found different, as the retail client shows them with no cnf.dat.</summary>
        [Fact]
        public void FreshDefaults_MatchARetailCharacterWithNoSettings()
        {
            var settings = new StockUiSettings();
            Assert.Equal(2, settings.GetValue(StockUiSettingKey.TermFilter));                 // Off
            Assert.Equal(0, settings.GetValue(StockUiSettingKey.ScreenEdgePanning));          // OFF
            Assert.Equal(1, settings.GetValue(StockUiSettingKey.ThirdPersonInvertY));         // Inverted
            Assert.Equal(1, settings.GetValue(StockUiSettingKey.ThirdPersonInvertX));
            Assert.Equal(0, settings.GetValue(StockUiSettingKey.FirstPersonInvertY));         // Normal
            Assert.Equal(0, settings.GetValue(StockUiSettingKey.FirstPersonInvertX));
            Assert.Equal(1, settings.GetValue(StockUiSettingKey.ChatLanguageFilter));         // ON
            Assert.Equal(20, settings.GetValue(StockUiSettingKey.AutoDisconnectMinutes));
            Assert.Equal(StockUiSettings.BackgroundAspectRatioDefault, settings.GetValue(StockUiSettingKey.BackgroundAspectRatio));
            Assert.Equal(1, StockUiSettings.Definitions[StockUiSettingKey.PartyIconDisplay].Default);
            Assert.True(new StockUiLayout().ShowPartyStatusIcons);                             // Party Icon Display ON
            // Keyboard Size Compact 2, as a new input profile starts (retail's).
            Assert.Equal(2, settings.GetValue(StockUiSettingKey.KeyboardSize));
            Assert.Equal(KeyboardMode.Compact2, InputProfile.CreateDefault().KeyboardLayout!.Mode);
        }

        /// <summary>Software Keyboard's Compact is greyed and cannot be chosen; Background Aspect Ratio shows "(16:9)" under its bar (#1146).</summary>
        [Fact]
        public void Misc4_CompactIsGreyed_AndMisc2_ShowsTheAspectRatioCaption()
        {
            var menus = Controller();
            Assert.True(menus.Open(StockUiConfigPages.Misc4Page));
            var page = menus.Top!;
            Assert.True(page.IsGreyed(3));
            Assert.False(page.IsGreyed(2));
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown);          // 3 = Compact
            menus.Activate();
            Assert.Equal(0, menus.Settings.GetValue(StockUiSettingKey.SoftwareKeyboard));
            Assert.False(menus.Settings.HasValue(StockUiSettingKey.SoftwareKeyboard));
            Assert.True(page.IsMarked(6));             // Term Filter Off

            Assert.True(menus.Open(StockUiConfigPages.Misc2Page));
            Assert.Equal("(16:9)", menus.Top!.SideTexts[7].Text);
            Assert.Equal(0.6f, menus.Top.SliderFractions[7], 3);
        }

        [Fact]
        public void SliderRow_LeftRightMoveByTheStep_ClampToTheRange_AndFillFollows()
        {
            var menus = Controller();
            Assert.True(menus.Open(StockUiConfigPages.GameplayPage));
            var page = menus.Top!;
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown);          // 3 = Sound Effects Volume (default 100)
            Assert.Equal(3, page.SelectedButtonId);
            Assert.Equal(1f, page.SliderFractions[3]);

            menus.Move(InputAction.MenuLeft);
            Assert.Equal(95, menus.Settings.GetValue(StockUiSettingKey.SoundEffectsVolume));
            Assert.Equal(0.95f, page.SliderFractions[3], 3);
            Assert.Equal(3, page.SelectedButtonId);    // the cursor stays on the bar

            for (int i = 0; i < 30; i++) menus.Move(InputAction.MenuLeft);
            Assert.Equal(0, menus.Settings.GetValue(StockUiSettingKey.SoundEffectsVolume));
            Assert.Equal(0f, page.SliderFractions[3]);
            menus.Move(InputAction.MenuRight);
            Assert.Equal(5, menus.Settings.GetValue(StockUiSettingKey.SoundEffectsVolume));

            menus.Activate();                          // confirm does nothing on a slider
            Assert.Equal(StockUiConfigPages.GameplayPage, menus.Top!.Name);
            Assert.Equal(5, menus.Settings.GetValue(StockUiSettingKey.SoundEffectsVolume));
        }

        [Fact]
        public void ChatFilters_RowsToggleBits_ScrollPastTheEdges_AndTheWordsAreSent()
        {
            var menus = Controller();
            var sent = new List<(uint, uint)>();
            menus.Settings.ChatFiltersChanged += (a, b) => sent.Add((a, b));
            Assert.True(menus.Open(StockUiConfigPages.ChatFiltersPage));
            var list = menus.Top!;
            int total = StockUiConfigPages.ChatFilters.Count;
            Assert.Equal(total, list.Rows.Count);
            Assert.Equal(14, list.VisibleRows);
            Assert.True(list.CanScroll);
            Assert.Equal("Say", list.Rows[0].Text);
            Assert.False(list.Rows[0].Marked);

            menus.Activate();                          // filter Say
            Assert.Equal((uint)ChatFilter1.Say, menus.Settings.MessageFilter1);
            Assert.True(list.Rows[0].Marked);
            Assert.Equal(StockUiChatFilterState.On, list.Rows[0].FilterState);
            Assert.Equal(((uint)ChatFilter1.Say, 0u), Assert.Single(sent));
            // Retail's Say goes on to Hold (the server bit cleared and sent), then back to OFF (#24, 2026-12-09).
            menus.Activate();
            Assert.Equal(StockUiChatFilterState.Hold, list.Rows[0].FilterState);
            Assert.False(list.Rows[0].Marked);
            Assert.Equal(0u, menus.Settings.MessageFilter1);
            Assert.Equal(2, sent.Count);
            menus.Activate();
            Assert.Equal(StockUiChatFilterState.Off, list.Rows[0].FilterState);
            Assert.Equal(0, menus.Settings.GetValue(StockUiSettingKey.ClientChatFilters));
            Assert.Equal(2, sent.Count);
            sent.Clear();
            menus.Activate();                          // ON again for the rest of the test
            Assert.Single(sent);

            // Tell has no server bit: OFF + note, Hold + note, OFF, Hold, OFF + note; persisted, nothing sent.
            menus.Move(InputAction.MenuDown);
            Assert.Equal("Tell", list.Rows[1].Text);
            Assert.Equal((StockUiChatFilterState.Off, true), (list.Rows[1].FilterState, list.Rows[1].FilterNote));
            var cycle = new List<(StockUiChatFilterState, bool)>();
            for (int i = 0; i < 4; i++)
            {
                menus.Activate();
                cycle.Add((list.Rows[1].FilterState, list.Rows[1].FilterNote));
                Assert.False(list.Rows[1].Marked);
            }
            Assert.Equal(new[] { (StockUiChatFilterState.Hold, true), (StockUiChatFilterState.Off, false), (StockUiChatFilterState.Hold, false),
                (StockUiChatFilterState.Off, true) }, cycle);
            Assert.Equal(0, menus.Settings.GetValue(StockUiSettingKey.ClientChatFilters));
            Assert.Single(sent);

            // Party: OFF, Hold.
            menus.Move(InputAction.MenuDown);
            menus.Activate();
            Assert.Equal((StockUiChatFilterState.Hold, false), (list.Rows[2].FilterState, list.Rows[2].FilterNote));
            Assert.Equal((int)StockUiConfigPages.ClientChatHoldParty, menus.Settings.GetValue(StockUiSettingKey.ClientChatFilters));
            menus.Activate();
            Assert.Equal(StockUiChatFilterState.Off, list.Rows[2].FilterState);
            menus.Move(InputAction.MenuUp);
            menus.Move(InputAction.MenuUp);

            for (int i = 0; i < 13; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(14, list.SelectedButtonId);
            Assert.Equal(0, list.FirstRow);
            menus.Move(InputAction.MenuDown);          // past the last visible row: the list scrolls one entry, the cursor stays on row 14
            Assert.Equal(1, list.FirstRow);
            Assert.Equal(0f, list.ScrollFrom);         // animated from the previous position
            Assert.Equal(14, list.SelectedButtonId);
            Assert.Equal(StockUiConfigPages.ChatFilters[14].Label, list.Rows[list.EntryIndex(14)].Text);
            for (int i = 0; i < 13; i++) menus.Move(InputAction.MenuUp);
            Assert.Equal(1, list.SelectedButtonId);
            Assert.Equal(1, list.FirstRow);
            menus.Move(InputAction.MenuUp);            // scrolls back up
            Assert.Equal(0, list.FirstRow);
            Assert.Equal(1, list.SelectedButtonId);
            menus.Move(InputAction.MenuUp);            // nothing above: the cursor stays (retail, #1145)
            Assert.Equal(0, list.FirstRow);
            Assert.Equal(1, list.SelectedButtonId);
            for (int i = 0; i < total; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(total - 14, list.FirstRow);
            Assert.Equal(14, list.SelectedButtonId);
            Assert.Equal(total - 1, list.EntryIndex(14));
            menus.Move(InputAction.MenuDown);          // nothing below: it stays there too
            Assert.Equal(total - 14, list.FirstRow);
            Assert.Equal(14, list.SelectedButtonId);

            // The three "System Lv." rows stack on the server's 2-bit level, sent in the flag word.
            Assert.Equal("System Lv. 3 (Countdowns)", list.Rows[list.EntryIndex(14)].Text);
            menus.Activate();
            Assert.Equal(3, menus.Settings.GetValue(StockUiSettingKey.SystemMessageFilterLevel));
            Assert.True(list.Rows[total - 1].Marked);
            Assert.True(list.Rows[total - 2].Marked);
            Assert.True(list.Rows[total - 3].Marked);
            menus.Move(InputAction.MenuUp);            // Lv. 2
            menus.Activate();                          // off: the level drops to 1
            Assert.Equal(1, menus.Settings.GetValue(StockUiSettingKey.SystemMessageFilterLevel));
            Assert.False(list.Rows[total - 1].Marked);
            Assert.False(list.Rows[total - 2].Marked);
            Assert.True(list.Rows[total - 3].Marked);
            Assert.Single(sent);

            menus.CloseTop();
            Assert.True(menus.Open(StockUiConfigPages.ChatFiltersPage)); // the scroll position and row are remembered
            Assert.Equal(total - 14, menus.Top!.FirstRow);
            Assert.Equal(13, menus.Top.SelectedButtonId);
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown);          // no wrap: the last row stays
            Assert.Equal(14, menus.Top.SelectedButtonId);
            for (int i = 0; i < total; i++) menus.Move(InputAction.MenuUp);
            Assert.Equal(0, menus.Top.FirstRow);
            Assert.Equal(1, menus.Top.SelectedButtonId);
            menus.Activate();                          // un-filter Say
            Assert.Equal(0u, menus.Settings.MessageFilter1);
            Assert.False(menus.Top.Rows[0].Marked);
        }

        [Fact]
        public void ServerValues_RefreshTheMarkers_WithoutBeingEchoed()
        {
            var menus = Controller();
            var changes = new List<StockUiSettingKey>();
            menus.Settings.Changed += (k, _) => changes.Add(k);
            Assert.True(menus.Open(StockUiConfigPages.GameplayPage));
            Assert.True(menus.Top!.IsMarked(1));

            menus.Settings.ApplyServer(autoTargetOff: true, anonymous: true, systemMessageFilterLevel: 0, messageFilter1: (uint)ChatFilter1.Shout, messageFilter2: 0);
            Assert.True(menus.Top.IsMarked(2));
            Assert.Equal(1, menus.Settings.GetValue(StockUiSettingKey.CharacterInfoHidden));
            Assert.Equal((uint)ChatFilter1.Shout, menus.Settings.MessageFilter1);
            Assert.Empty(changes);

            // Swapping in another settings object (the character's, once known) re-reads the markers from it.
            var other = new StockUiSettings();
            menus.Settings = other;
            Assert.True(menus.Top.IsMarked(1));
        }

        [Fact]
        public void LayoutBackedRows_GoThroughTheDelegates()
        {
            bool icons = false;
            var menus = new StockUiMenuController
            {
                Library = UiResourceLibrary.FromDefinitions(new[] { Page(StockUiConfigPages.Misc3Page, 9, 10) }),
                CurrentPartyIcons = () => icons,
                PartyIconsSelected = on => icons = on,
            };
            Assert.True(menus.Open(StockUiConfigPages.Misc3Page));
            Assert.True(menus.Top!.IsMarked(10));      // OFF
            menus.Activate();                          // 9 = ON
            Assert.True(icons);
            Assert.True(menus.Top.IsMarked(9));
            Assert.False(menus.Settings.HasValue(StockUiSettingKey.PartyIconDisplay));
        }

        [Fact]
        public void Settings_PersistClientValuesOnly_ClampAndIgnoreUnknownKeys()
        {
            string path = Path.Combine(Path.GetTempPath(), "gordian_ui_settings_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var settings = new StockUiSettings();
                settings.SetValue(StockUiSettingKey.MusicVolume, 40);
                settings.SetValue(StockUiSettingKey.Window1MaxLines, 99);      // clamped to 20
                settings.SetValue(StockUiSettingKey.AutoTarget, 0);            // server-scoped: not saved
                settings.SaveToFile(path);

                string json = File.ReadAllText(path);
                Assert.Contains("MusicVolume", json);
                Assert.DoesNotContain("AutoTarget", json);
                File.WriteAllText(path, json.Replace("\"MusicVolume\": 40", "\"MusicVolume\": 40, \"NotASetting\": 3, \"GammaRed\": 900"));

                var loaded = StockUiSettings.LoadOrDefault(path);
                Assert.Equal(40, loaded.GetValue(StockUiSettingKey.MusicVolume));
                Assert.Equal(20, loaded.GetValue(StockUiSettingKey.Window1MaxLines));
                Assert.Equal(100, loaded.GetValue(StockUiSettingKey.GammaRed));
                Assert.True(loaded.HasValue(StockUiSettingKey.GammaRed));
                Assert.False(loaded.HasValue(StockUiSettingKey.SoundEffectsVolume));
                Assert.Equal(1, loaded.GetValue(StockUiSettingKey.AutoTarget));

                Assert.Equal(new StockUiSettings().GetValue(StockUiSettingKey.Shadows), StockUiSettings.LoadOrDefault(path + ".missing").GetValue(StockUiSettingKey.Shadows));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task ActionService_SendsServerSettingsThroughTheConfigModule()
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            var sent = new List<byte[]>();
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) { sent.Add(chunk.ToArray()); return Task.CompletedTask; }
            var service = new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send);
            var state = new PlayerConfigState();
            service.ConfigModule = new ConfigPacketModule(state, Send);

            // The server's 0x0B4 lands in the settings: auto-target off, anonymous, Shout filtered.
            var payload = new byte[20];
            BitConverter.GetBytes((uint)(PlayerConfigFlags.AutoTargetOff | PlayerConfigFlags.Anonymity | (PlayerConfigFlags)(3u << 3))).CopyTo(payload, 0);
            BitConverter.GetBytes((uint)ChatFilter1.Shout).CopyTo(payload, 4);
            state.Apply(new S2C_0x0B4_Config(payload));
            Assert.Equal(0, service.UiSettings.GetValue(StockUiSettingKey.AutoTarget));
            Assert.Equal(1, service.UiSettings.GetValue(StockUiSettingKey.CharacterInfoHidden));
            Assert.Equal((uint)ChatFilter1.Shout, service.UiSettings.MessageFilter1);

            // Turning auto-target on clears the AutoTargetOff flag with 0x0DC.
            service.UiSettings.SetValue(StockUiSettingKey.AutoTarget, 1);
            await Task.Delay(10, TestContext.Current.CancellationToken);
            var flagPacket = Assert.Single(sent);
            Assert.Equal(0x0DC, BitConverter.ToUInt16(flagPacket, 0) & 0x1FF);
            Assert.Equal((uint)PlayerConfigFlags.AutoTargetOff, BitConverter.ToUInt32(flagPacket, 4));
            Assert.Equal(2, flagPacket[16]);           // off
            Assert.False(state.IsSet(PlayerConfigFlags.AutoTargetOff));

            // A chat-filter change sends both words and echoes the server's flag word (with AutoTargetOff now clear).
            service.UiSettings.SetChatFilters((uint)ChatFilter1.Shout | (uint)ChatFilter1.Say, (uint)ChatFilter2.Yell);
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(2, sent.Count);
            var filterPacket = sent[1];
            Assert.Equal(0x0DB, BitConverter.ToUInt16(filterPacket, 0) & 0x1FF);
            Assert.Equal(0, filterPacket[6]);
            Assert.Equal((uint)(PlayerConfigFlags.Anonymity | (PlayerConfigFlags)(3u << 3)), BitConverter.ToUInt32(filterPacket, 8));
            Assert.Equal((uint)ChatFilter1.Shout | (uint)ChatFilter1.Say, BitConverter.ToUInt32(filterPacket, 12));
            Assert.Equal((uint)ChatFilter2.Yell, BitConverter.ToUInt32(filterPacket, 16));

            // Client settings never reach the server.
            service.UiSettings.SetValue(StockUiSettingKey.MusicVolume, 10);
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(2, sent.Count);
        }

        /// <summary>A service with a config module whose 0x0B4 has arrived (auto-target on, flags clear).</summary>
        private static (PlayerActionService Service, List<byte[]> Sent) ConfigService()
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            var sent = new List<byte[]>();
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) { sent.Add(chunk.ToArray()); return Task.CompletedTask; }
            var service = new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send);
            var state = new PlayerConfigState();
            service.ConfigModule = new ConfigPacketModule(state, Send);
            state.Apply(new S2C_0x0B4_Config(new byte[20])); // auto-target on
            return (service, sent);
        }

        /// <summary>#1062: <c>/autotarget on|off</c> flips the Config's auto-target row, which sends 0x0DC AutoTargetOff, and prints retail's line.</summary>
        [Fact]
        public async Task AutoTarget_SetsTheConfigRow_AndPrintsRetailsLine()
        {
            var (service, sent) = ConfigService();

            var off = await service.ExecuteCommandAsync("/autotarget off");
            Assert.Equal("Auto-target: OFF.", off.Message);
            Assert.Equal(0, service.UiSettings.GetValue(StockUiSettingKey.AutoTarget));
            await Task.Delay(10, TestContext.Current.CancellationToken);
            var flagPacket = Assert.Single(sent);
            Assert.Equal(0x0DC, BitConverter.ToUInt16(flagPacket, 0) & 0x1FF);
            Assert.Equal((uint)PlayerConfigFlags.AutoTargetOff, BitConverter.ToUInt32(flagPacket, 4));

            Assert.Equal("Auto-target: ON.", (await service.ExecuteCommandAsync("/autotarget on")).Message);
            Assert.Equal(1, service.UiSettings.GetValue(StockUiSettingKey.AutoTarget));
        }

        /// <summary>#1062: <c>/autotarget</c> alone only prints the setting; retail's printed "Auto-target: OFF." twice after <c>off</c>.</summary>
        [Fact]
        public async Task AutoTarget_NoArgument_OnlyShowsTheSetting()
        {
            var (service, sent) = ConfigService();
            Assert.Equal("Auto-target: ON.", (await service.ExecuteCommandAsync("/autotarget")).Message);
            Assert.Equal("Auto-target: ON.", (await service.ExecuteCommandAsync("/autotarget")).Message);
            Assert.Equal(1, service.UiSettings.GetValue(StockUiSettingKey.AutoTarget));
            Assert.Empty(sent);
        }

        /// <summary>
        /// #1064: retail's <c>/invite [on|off]</c> is the Seek Party flag (0x0DC InviteFlg, bit 0), toggled with no argument,
        /// printing nothing. The flag starts on (the server's 0x0B4).
        /// </summary>
        [Theory]
        [InlineData("/invite on", 1)]
        [InlineData("/invite off", 2)]
        [InlineData("/invite", 2)]
        public async Task Invite_SetsTheSeekPartyFlag(string line, byte mode)
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            var sent = new List<byte[]>();
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) { sent.Add(chunk.ToArray()); return Task.CompletedTask; }
            var service = new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send);
            var state = new PlayerConfigState();
            service.ConfigModule = new ConfigPacketModule(state, Send);
            var payload = new byte[20];
            BitConverter.GetBytes((uint)PlayerConfigFlags.Invite).CopyTo(payload, 0);
            state.Apply(new S2C_0x0B4_Config(payload));

            var seek = await service.ExecuteCommandAsync(line);

            Assert.Equal(string.Empty, seek.Message);
            var packet = Assert.Single(sent);
            Assert.Equal(0x0DC, BitConverter.ToUInt16(packet, 0) & 0x1FF);
            Assert.Equal((uint)PlayerConfigFlags.Invite, BitConverter.ToUInt32(packet, 4));
            Assert.Equal(mode, packet[16]); // 1 on, 2 off
        }

        /// <summary>
        /// #1233: the Party menu's Seek Party, Autogroup and Request send their 0x0DC flag and print nothing, on or off, as
        /// in retail (the label and the name plate icon change, nothing goes to the log).
        /// </summary>
        [Theory]
        [InlineData(StockUiSocialCommand.SetSeekParty, PlayerConfigFlags.Invite, 1)]
        [InlineData(StockUiSocialCommand.SetSeekParty, PlayerConfigFlags.Invite, 0)]
        [InlineData(StockUiSocialCommand.SetAutogroup, PlayerConfigFlags.AutoParty, 1)]
        [InlineData(StockUiSocialCommand.SetAutogroup, PlayerConfigFlags.AutoParty, 0)]
        [InlineData(StockUiSocialCommand.SetRecruit, PlayerConfigFlags.Recruit, 1)]
        [InlineData(StockUiSocialCommand.SetRecruit, PlayerConfigFlags.Recruit, 0)]
        public async Task PartyMenuToggles_SendTheFlag_AndPrintNothing(StockUiSocialCommand command, PlayerConfigFlags flag, int on)
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            var sent = new List<byte[]>();
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) { sent.Add(chunk.ToArray()); return Task.CompletedTask; }
            var partyModule = new PartyPacketModule(new PartyState(), Send);
            var chatModule = new ChatPacketModule(Send);
            var service = new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), chatModule, partyModule,
                new EntityPacketModule(world, localPlayer, Send), new LifecyclePacketModule(profile, Send), Send);
            service.ConfigModule = new ConfigPacketModule(new PlayerConfigState(), Send);
            var social = new StockUiSocialActions(service, partyModule.State, partyModule, chatModule, () => localPlayer.ServerId, () => "Cybin", () => 235);

            Assert.Null(await social.RunAsync(command, default, on));

            var packet = Assert.Single(sent);
            Assert.Equal(0x0DC, BitConverter.ToUInt16(packet, 0) & 0x1FF);
            Assert.Equal((uint)flag, BitConverter.ToUInt32(packet, 4));
        }

        /// <summary>
        /// #557: <c>/mentor [on|off]</c> sets 0x0DC MentorFlg (bit 25), toggling without a mode, and leaves it to the server:
        /// sent with 0x0B4's <c>MentorUnlocked</c> clear too (LandSandBoat never sets it; the retail client sent the 0x0DC and
        /// LandSandBoat took it), printing nothing (#1063).
        /// </summary>
        [Fact]
        public async Task Mentor_SetsTheMentorFlag_AndLetsTheServerDecide()
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            var sent = new List<byte[]>();
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) { sent.Add(chunk.ToArray()); return Task.CompletedTask; }
            var service = new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send);
            var state = new PlayerConfigState();
            service.ConfigModule = new ConfigPacketModule(state, Send);

            Assert.Equal(ChatCommandResultKind.Mentor, ChatCommandRouter.Parse("/mentor").Kind);
            Assert.Equal(RestMode.Off, ChatCommandRouter.Parse("/mentor off").Rest);
            Assert.Equal(ChatCommandResultKind.Ignored, ChatCommandRouter.Parse("/mentor maybe").Kind); // retail prints nothing (#1064)

            var payload = new byte[20];
            state.Apply(new S2C_0x0B4_Config(payload));
            var result = await service.ExecuteCommandAsync("/mentor");
            Assert.True(result.Success);
            Assert.Equal(string.Empty, result.Message); // retail prints nothing (#1063)
            var packet = Assert.Single(sent);
            Assert.Equal(0x0DC, BitConverter.ToUInt16(packet, 0) & 0x1FF);
            Assert.Equal((uint)PlayerConfigFlags.Mentor, BitConverter.ToUInt32(packet, 4));
            Assert.Equal(1, packet[16]); // on
        }

        /// <summary>
        /// #802: <c>/anon [on|off]</c> sets 0x0DC AnonymityFlg (bit 2), toggling without a mode; it prints nothing itself (the
        /// server's 0x053 does) and sends nothing before the character configuration has arrived.
        /// </summary>
        [Fact]
        public async Task Anon_SetsTheAnonymityFlag()
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            var sent = new List<byte[]>();
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) { sent.Add(chunk.ToArray()); return Task.CompletedTask; }
            var service = new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send);
            var state = new PlayerConfigState();
            service.ConfigModule = new ConfigPacketModule(state, Send);

            Assert.Equal(ChatCommandResultKind.Anonymity, ChatCommandRouter.Parse("/anon").Kind);
            Assert.Equal(RestMode.On, ChatCommandRouter.Parse("/ANON On").Rest);
            Assert.Equal(RestMode.Off, ChatCommandRouter.Parse("/anon off").Rest);
            Assert.Equal(ChatCommandResultKind.Ignored, ChatCommandRouter.Parse("/anon maybe").Kind); // retail prints nothing (#1064)

            Assert.False((await service.ExecuteCommandAsync("/anon")).Success);
            Assert.Empty(sent);

            state.Apply(new S2C_0x0B4_Config(new byte[20]));
            var result = await service.ExecuteCommandAsync("/anon");
            Assert.True(result.Success);
            Assert.Equal(string.Empty, result.Message);
            var packet = Assert.Single(sent);
            Assert.Equal(0x0DC, BitConverter.ToUInt16(packet, 0) & 0x1FF);
            Assert.Equal((uint)PlayerConfigFlags.Anonymity, BitConverter.ToUInt32(packet, 4));
            Assert.Equal(1, packet[16]); // on

            Assert.True((await service.ExecuteCommandAsync("/anon")).Success);
            Assert.Equal(2, sent[^1][16]); // toggled back off
            Assert.True((await service.ExecuteCommandAsync("/anon off")).Success);
            Assert.Equal(2, sent[^1][16]); // off

            Assert.Contains("/anon [on|off]", service.GetStandardCommandsSummary());
            Assert.Contains("Usage: /anon", service.GetStandardCommandsSummary("anon"));
        }
    }
}

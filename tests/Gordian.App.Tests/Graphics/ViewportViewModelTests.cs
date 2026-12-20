// tests/Gordian.App.Tests/Graphics/ViewportViewModelTests.cs
using System;
using System.ComponentModel;
using System.IO;
using Gordian.App.Graphics;
using Gordian.App.ViewModels;
using Gordian.Engine.Sessions;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    // Both this class and ViewportWindowManagerTests set the shared SessionRegistry's primary rendering session; run them
    // one after the other (they raced under parallel classes).
    [Collection("SessionRegistry")]
    public class ViewportViewModelTests
    {
        private static (ViewportViewModel vm, string tempFile) CreateIsolatedViewModel()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"gordian_viewport_test_{Guid.NewGuid():N}.json");
            var vm = new ViewportViewModel(tempFile);
            return (vm, tempFile);
        }

        /// <summary>The Reload DATs button (#374) runs the reload and shows its report.</summary>
        [Fact]
        public void ReloadDatsButton_RunsTheReloadAndShowsItsReport()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                int runs = 0;
                vm.DatReloader = () => $"reloaded {++runs}";
                Assert.Equal(string.Empty, vm.DatReloadStatus);
                vm.ReloadDatsCommand.Execute(null);
                Assert.Equal(1, runs);
                Assert.Equal("reloaded 1", vm.DatReloadStatus);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void DefaultState_HasAutoBackendAndTelemetryDefaults()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                Assert.Equal(GraphicsBackendPreference.Auto, vm.SelectedBackend);
                Assert.True(vm.IsVsyncEnabled);
                Assert.Contains(GraphicsBackendPreference.Direct3D11, vm.AvailableBackends);
                Assert.Contains(GraphicsBackendPreference.Vulkan, vm.AvailableBackends);
                Assert.DoesNotContain(GraphicsBackendPreference.Metal, vm.AvailableBackends);
                Assert.DoesNotContain(GraphicsBackendPreference.OpenGL, vm.AvailableBackends); // not implemented (#390)
                Assert.Contains("no viewport", vm.BackendStatus);
                vm.ActiveBackend = "Direct3D11";
                Assert.Equal("Running: Direct3D11.", vm.BackendStatus);
                vm.SelectedBackend = GraphicsBackendPreference.Vulkan;
                Assert.Contains("running Direct3D11 instead", vm.BackendStatus);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void PropertyChanges_EmitPropertyChangedNotifications()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                string? changedProp = null;
                int statusChanges = 0;
                // The backend status line (#390) follows SelectedBackend and ActiveBackend.
                vm.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(vm.BackendStatus)) statusChanges++;
                    else changedProp = e.PropertyName;
                };

                vm.SelectedBackend = GraphicsBackendPreference.Direct3D11;
                Assert.Equal(nameof(vm.SelectedBackend), changedProp);

                vm.Fps = 60.0;
                Assert.Equal(nameof(vm.Fps), changedProp);

                vm.FrameTimeMs = 1.25;
                Assert.Equal(nameof(vm.FrameTimeMs), changedProp);

                vm.ActiveBackend = "Direct3D 11";
                Assert.Equal(nameof(vm.ActiveBackend), changedProp);
                Assert.Equal(2, statusChanges);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void DefaultState_HasBorderlessDisplayModeAndAvailableModes()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                Assert.Equal(ViewportDisplayMode.BorderlessWindow, vm.SelectedDisplayMode);
                Assert.True(vm.AutoLaunchOnConnect);
                Assert.Contains(ViewportDisplayMode.BorderlessWindow, vm.AvailableDisplayModes);
                Assert.Contains(ViewportDisplayMode.Windowed, vm.AvailableDisplayModes);
                Assert.Contains(ViewportDisplayMode.Fullscreen, vm.AvailableDisplayModes);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void DisplayModeChanged_RaisesEventAndPropertyNotification()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                ViewportDisplayMode? notifiedMode = null;
                vm.DisplayModeChanged += (_, mode) => notifiedMode = mode;

                vm.SelectedDisplayMode = ViewportDisplayMode.Windowed;

                Assert.Equal(ViewportDisplayMode.Windowed, vm.SelectedDisplayMode);
                Assert.Equal(ViewportDisplayMode.Windowed, notifiedMode);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void PropertyChanges_AutoSavesAndPersistsAcrossInstances()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"gordian_viewport_test_{Guid.NewGuid():N}.json");
            try
            {
                var vm1 = new ViewportViewModel(tempFile);
                vm1.SelectedBackend = GraphicsBackendPreference.Vulkan;
                vm1.SelectedDisplayMode = ViewportDisplayMode.Fullscreen;
                vm1.SelectedTabStyle = ViewportTabStyle.SideRail;
                vm1.AutoLaunchOnConnect = false;
                vm1.IsPipEnabled = true;
                vm1.MaxPipStreams = 3;
                vm1.IsVsyncEnabled = false;

                Assert.True(File.Exists(tempFile));

                // Reinstantiate to simulate application restart
                var vm2 = new ViewportViewModel(tempFile);
                Assert.Equal(GraphicsBackendPreference.Vulkan, vm2.SelectedBackend);
                Assert.Equal(ViewportDisplayMode.Fullscreen, vm2.SelectedDisplayMode);
                Assert.Equal(ViewportTabStyle.SideRail, vm2.SelectedTabStyle);
                Assert.False(vm2.AutoLaunchOnConnect);
                Assert.True(vm2.IsPipEnabled);
                Assert.Equal(3, vm2.MaxPipStreams);
                Assert.False(vm2.IsVsyncEnabled);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void EnableAutoSave_False_DoesNotWriteToDisk()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), $"gordian_viewport_no_autosave_{Guid.NewGuid():N}.json");
            try
            {
                var vm = new ViewportViewModel(tempFile, enableAutoSave: false);
                vm.SelectedBackend = GraphicsBackendPreference.Vulkan;
                vm.AutoLaunchOnConnect = false;
                vm.SelectedDisplayMode = ViewportDisplayMode.Fullscreen;

                Assert.False(File.Exists(tempFile));
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void CharacterTabs_AddAndCycleThroughSessions()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                var netManager1 = new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230);
                var netManager2 = new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230);
                var session1 = new CharacterSession("Cybin", 1, "cybin_user", netManager1);
                var session2 = new CharacterSession("Sylphie", 2, "sylph_user", netManager2);

                var tab1 = vm.AddSession(session1);
                Assert.Single(vm.CharacterTabs);
                Assert.Equal(tab1, vm.ActiveTab);
                Assert.True(tab1.IsActive);

                var tab2 = vm.AddSession(session2);
                Assert.Equal(2, vm.CharacterTabs.Count);
                Assert.Equal(tab1, vm.ActiveTab); // First remains active until switched

                // Cycle to next
                vm.CycleNextCharacter();
                Assert.Equal(tab2, vm.ActiveTab);
                Assert.True(tab2.IsActive);
                Assert.False(tab1.IsActive);

                // Cycle back
                vm.CyclePreviousCharacter();
                Assert.Equal(tab1, vm.ActiveTab);

                // Pop out event trigger
                ViewportCharacterTabViewModel? popped = null;
                vm.TabPoppedOut += (_, t) => popped = t;
                tab2.PopOutCommand.Execute(null);
                Assert.Equal(tab2, popped);

                // Remove session
                vm.RemoveSession(session1);
                Assert.Single(vm.CharacterTabs);
                Assert.Equal(tab2, vm.ActiveTab);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void TabStyle_DefaultsToFloatingPill_AndUpdatesHelperBooleans()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                Assert.Equal(ViewportTabStyle.FloatingPill, vm.SelectedTabStyle);
                Assert.True(vm.IsFloatingPill);
                Assert.False(vm.IsTopRibbon);
                Assert.False(vm.IsSideRail);
                Assert.False(vm.IsHotkeysOnly);

                vm.SelectedTabStyle = ViewportTabStyle.TopRibbon;
                Assert.True(vm.IsTopRibbon);
                Assert.False(vm.IsFloatingPill);

                vm.SelectedTabStyle = ViewportTabStyle.SideRail;
                Assert.True(vm.IsSideRail);

                vm.SelectedTabStyle = ViewportTabStyle.HotkeysOnly;
                Assert.True(vm.IsHotkeysOnly);
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private static CharacterSession NewSession(string name, uint id) =>
            new(name, id, $"user_{name}", new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230));

        /// <summary>
        /// D23 (#307): tearing off the only character opens no second window on its world; the main window switches to
        /// Windowed instead (and stays so when it already is). With another character to move on to, it pops out as before.
        /// </summary>
        [Fact]
        public void PopOut_OfTheOnlyCharacter_SwitchesThisWindowToWindowed()
        {
            var vm = new ViewportViewModel(enableAutoSave: false) { SelectedDisplayMode = ViewportDisplayMode.BorderlessWindow };
            var a = vm.AddSession(NewSession("Gordian", 3));
            ViewportCharacterTabViewModel? popped = null;
            vm.TabPoppedOut += (_, t) => popped = t;

            a.PopOutCommand.Execute(null);
            Assert.Null(popped);
            Assert.Equal(ViewportDisplayMode.Windowed, vm.SelectedDisplayMode);
            Assert.Equal(a, vm.ActiveTab);

            a.PopOutCommand.Execute(null); // already windowed: nothing changes
            Assert.Null(popped);
            Assert.Equal(ViewportDisplayMode.Windowed, vm.SelectedDisplayMode);

            var b = vm.AddSession(NewSession("Knot", 1));
            b.PopOutCommand.Execute(null);
            Assert.Equal(b, popped);
        }

        /// <summary>The last character not popped out stays in the main window too (the others have their own windows).</summary>
        [Fact]
        public void PopOut_OfTheLastCharacterNotPoppedOut_StaysInThisWindow()
        {
            var vm = new ViewportViewModel(enableAutoSave: false) { SelectedDisplayMode = ViewportDisplayMode.Fullscreen };
            var a = vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));
            b.IsPoppedOut = true;
            ViewportCharacterTabViewModel? popped = null;
            vm.TabPoppedOut += (_, t) => popped = t;

            a.PopOutCommand.Execute(null);
            Assert.Null(popped);
            Assert.Equal(ViewportDisplayMode.Windowed, vm.SelectedDisplayMode);
            Assert.Equal(a, vm.ActiveTab);
        }

        [Fact]
        public void CycleCharacter_WrapsBothWays()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));
            var c = vm.AddSession(NewSession("Claude", 4));

            vm.CycleNextCharacter();
            Assert.Same(b, vm.ActiveTab);
            vm.CycleNextCharacter();
            Assert.Same(c, vm.ActiveTab);
            vm.CycleNextCharacter();
            Assert.Same(a, vm.ActiveTab); // wraps
            vm.CyclePreviousCharacter();
            Assert.Same(c, vm.ActiveTab); // wraps back
        }

        /// <summary>
        /// #1401: the character select screens of one launch (#1385), each on its own retail lobby connection: the one on
        /// show, parked behind a character with Ctrl+Tab, and the ones queued behind it. All are left far past the server's
        /// 300 s, and each still logs its character in when the player gets to it.
        /// </summary>
        [Fact]
        public async Task IdleCharacterSelectScreens_ShownParkedAndQueued_StillLogIn()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var servers = new[] { new FakeRetailLobby(), new FakeRetailLobby(), new FakeRetailLobby() };
            var sessions = new List<Gordian.Core.Network.Lobby.LobbySession>();
            var tickets = new System.Collections.Concurrent.ConcurrentQueue<string>();
            try
            {
                for (int i = 0; i < servers.Length; i++)
                {
                    servers[i].Characters[0] = servers[i].Characters[0] with { Name = $"Char{(char)('a' + i)}" };
                    sessions.Add(await servers[i].ConnectAsync());
                    var lobby = new Gordian.Engine.Ui.Lobby.LobbyController(sessions[i], null, null, showLicence: false);
                    lobby.CharacterSelected += ticket => tickets.Enqueue(ticket.CharacterName);
                    vm.AddLobby(lobby);
                }
                var shown = vm.ShownLobby!;
                shown.HandleInput(Gordian.Engine.Ui.Lobby.LobbyInput.Confirm); // left on its character list
                vm.AddSession(NewSession("Gordian", 3));
                vm.CyclePreviousCharacter(); // Ctrl+Shift+Tab: behind a character
                Assert.True(vm.IsLobbyParked);
                Assert.Equal(3, vm.Lobbies.Count);

                foreach (var server in servers) server.Advance(TimeSpan.FromMinutes(30));

                vm.CycleNextCharacter();
                for (int i = 0; i < servers.Length; i++)
                {
                    var lobby = vm.ShownLobby!;
                    if (lobby.Screen == Gordian.Engine.Ui.Lobby.LobbyScreen.MainMenu) lobby.HandleInput(Gordian.Engine.Ui.Lobby.LobbyInput.Confirm);
                    lobby.HandleInput(Gordian.Engine.Ui.Lobby.LobbyInput.Confirm);
                    Assert.True(SpinWait.SpinUntil(() => tickets.Count > i || lobby.Prompt is { HasButtons: true }, TimeSpan.FromSeconds(30)));
                    Assert.Equal(i + 1, tickets.Count);
                    vm.RemoveLobby(lobby); // the next one comes up
                }
                Assert.Equal(new[] { "Chara", "Charb", "Charc" }, tickets.ToArray());
                Assert.All(servers, server => Assert.Equal(2, server.Connections.Length));
            }
            finally
            {
                foreach (var session in sessions) await session.DisposeAsync();
                foreach (var server in servers) await server.DisposeAsync();
            }
        }

        /// <summary>
        /// #553 round 1: from the lobby Ctrl+Tab moves on to the characters, the lobby kept open behind them, and past the last
        /// character (or before the first) it comes back.
        /// </summary>
        [Fact]
        public void CycleCharacter_ThroughAnOpenLobby()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));
            var lobby = new Gordian.Engine.Ui.Lobby.LobbyController(new LobbyRenderTests.FakeBackend(), null, null, showLicence: false);
            vm.AddLobby(lobby);
            Assert.Same(lobby, vm.ShownLobby);
            Assert.False(vm.ShowFloatingPill);

            vm.CycleNextCharacter();
            Assert.True(vm.IsLobbyParked);
            Assert.Null(vm.ShownLobby);
            Assert.Same(lobby, vm.Lobby); // still open
            Assert.Same(a, vm.ActiveTab);
            vm.CycleNextCharacter();
            Assert.Same(b, vm.ActiveTab);
            int activations = 0;
            vm.WindowActivationRequested += (_, _) => activations++;
            vm.CycleNextCharacter(); // past the last character: the lobby
            Assert.Same(lobby, vm.ShownLobby);
            Assert.Equal(1, activations);

            vm.CyclePreviousCharacter(); // backwards from the lobby: the last character
            Assert.Same(b, vm.ActiveTab);
            Assert.Null(vm.ShownLobby);
            vm.CyclePreviousCharacter();
            Assert.Same(a, vm.ActiveTab);
            vm.CyclePreviousCharacter(); // before the first: the lobby again
            Assert.Same(lobby, vm.ShownLobby);

            vm.CycleNextCharacter();
            vm.RemoveLobby(lobby); // the lobby closed (a character entered, or Back): plain cycling again
            Assert.False(vm.IsLobbyParked);
            vm.CycleNextCharacter();
            vm.CycleNextCharacter();
            Assert.Null(vm.ShownLobby);
            Assert.Same(a, vm.ActiveTab);
        }

        private static Gordian.Engine.Ui.Lobby.LobbyController NewLobby() =>
            new(new LobbyRenderTests.FakeBackend(), null, null, showLicence: false);

        /// <summary>
        /// #1385: a second character select screen waits behind the first; choosing a character on the first (it closes)
        /// brings the next one up, and with none left the viewport stays on the character.
        /// </summary>
        [Fact]
        public void SecondLobby_WaitsBehindTheFirst_AndComesUpWhenItCloses()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var first = NewLobby();
            var second = NewLobby();
            vm.AddLobby(first);
            vm.AddLobby(second);
            Assert.Same(first, vm.ShownLobby);
            Assert.Equal([first, second], vm.Lobbies);

            var a = vm.AddSession(NewSession("Gordian", 3)); // the character chosen on the first screen
            vm.RemoveLobby(first);
            Assert.Same(second, vm.ShownLobby);
            Assert.Same(a, vm.ActiveTab);

            vm.RemoveLobby(second);
            Assert.Null(vm.Lobby);
            Assert.Null(vm.ShownLobby);
            Assert.Same(a, vm.ActiveTab);
        }

        /// <summary>#1385: Ctrl+Tab goes through the characters, then each open lobby, then back to the first character.</summary>
        [Fact]
        public void CycleCharacter_ThroughSeveralLobbies()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));
            var first = NewLobby();
            var second = NewLobby();
            vm.AddLobby(first);
            vm.AddLobby(second);

            vm.CycleNextCharacter(); // the second lobby waits: Ctrl+Tab reaches it first
            Assert.Same(second, vm.ShownLobby);
            vm.CycleNextCharacter(); // past the last lobby: the first character, the lobby parked
            Assert.Null(vm.ShownLobby);
            Assert.Same(a, vm.ActiveTab);
            vm.CycleNextCharacter();
            Assert.Same(b, vm.ActiveTab);
            vm.CycleNextCharacter(); // past the last character: the first lobby
            Assert.Same(first, vm.ShownLobby);

            vm.CyclePreviousCharacter(); // backwards from the first lobby: the last character
            Assert.Same(b, vm.ActiveTab);
            Assert.Null(vm.ShownLobby);
            vm.CyclePreviousCharacter();
            vm.CyclePreviousCharacter(); // before the first character: the last lobby
            Assert.Same(second, vm.ShownLobby);
            vm.CyclePreviousCharacter();
            Assert.Same(first, vm.ShownLobby);
        }

        /// <summary>#1385: with no character in game, Ctrl+Tab moves between the open lobbies and wraps round.</summary>
        [Fact]
        public void CycleCharacter_BetweenLobbies_WithNoCharacter()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var first = NewLobby();
            var second = NewLobby();
            vm.AddLobby(first);
            vm.AddLobby(second);

            vm.CycleNextCharacter();
            Assert.Same(second, vm.ShownLobby);
            vm.CycleNextCharacter();
            Assert.Same(first, vm.ShownLobby);
            vm.CyclePreviousCharacter();
            Assert.Same(second, vm.ShownLobby);
        }

        /// <summary>
        /// #1385: a lobby that closes while parked (its connection went) leaves the next one parked: the character on show
        /// stays. A waiting lobby that closes just leaves the queue.
        /// </summary>
        [Fact]
        public void ParkedLobbyCloses_NextStaysParked_WaitingOneJustLeaves()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            var first = NewLobby();
            var second = NewLobby();
            var third = NewLobby();
            vm.AddLobby(first);
            vm.AddLobby(second);
            vm.AddLobby(third);

            vm.RemoveLobby(second);
            Assert.Same(first, vm.ShownLobby);
            Assert.Equal([first, third], vm.Lobbies);

            vm.CyclePreviousCharacter(); // to the character, the lobby parked
            Assert.Same(a, vm.ActiveTab);
            Assert.True(vm.IsLobbyParked);
            vm.RemoveLobby(first);
            Assert.Same(third, vm.Lobby);
            Assert.True(vm.IsLobbyParked);
            Assert.Null(vm.ShownLobby);
            Assert.Same(a, vm.ActiveTab);
        }

        /// <summary>#1385: a Log Out's character select is shown at once, ahead of a waiting one.</summary>
        [Fact]
        public void LogOutLobby_IsShownAtOnce()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var waiting = NewLobby();
            var other = NewLobby();
            vm.AddLobby(waiting);
            vm.AddLobby(other);
            var logOut = NewLobby();
            vm.AddLobby(logOut, showNow: true);
            Assert.Same(logOut, vm.ShownLobby);
            Assert.Equal([logOut, waiting, other], vm.Lobbies);

            vm.RemoveLobby(logOut);
            Assert.Same(waiting, vm.ShownLobby);
        }

        [Fact]
        public void CycleCharacter_IntoAPoppedOutCharacter_FocusesItsWindow()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));
            vm.AddSession(NewSession("Claude", 4));
            b.IsPoppedOut = true; // Knot has its own window
            ViewportCharacterTabViewModel? focused = null;
            vm.TabPoppedOut += (_, t) => focused = t; // the window manager activates the pop-out on this

            vm.CycleNextCharacter();

            Assert.Same(b, focused);
            Assert.Same(a, vm.ActiveTab); // the main window keeps its character
        }

        [Fact]
        public void CycleCharacter_FromAPopOut_FollowsTheMainWindowsTabOrder()
        {
            var main = new ViewportViewModel(enableAutoSave: false);
            var a = main.AddSession(NewSession("Gordian", 3));
            var b = main.AddSession(NewSession("Knot", 1));
            var c = main.AddSession(NewSession("Claude", 4));
            b.IsPoppedOut = true;
            Assert.Same(a, main.ActiveTab);

            var popOut = new ViewportViewModel(enableAutoSave: false) { IsPrimary = false, SwitchTarget = main };
            popOut.AddSession(b.Session);
            int mainActivations = 0;
            main.WindowActivationRequested += (_, _) => mainActivations++;

            popOut.CycleNextCharacter(); // Knot -> Claude, shown in the main window

            Assert.Same(c, main.ActiveTab);
            Assert.Equal(1, mainActivations);
        }

        [Fact]
        public void SwitcherClick_RequestsTheWindowFocus()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));
            int activations = 0;
            vm.WindowActivationRequested += (_, _) => activations++;

            b.SelectTabCommand.Execute(null);

            Assert.Same(b, vm.ActiveTab);
            Assert.Equal(1, activations);
        }

        [Fact]
        public void CycleCharacter_WithOneTab_StaysPut()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            vm.CycleNextCharacter();
            vm.CyclePreviousCharacter();
            Assert.Same(a, vm.ActiveTab);
        }

        [Fact]
        public void SwitchingCharacter_ReleasesTheKeysHeldForThePreviousOne()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            vm.AddSession(NewSession("Knot", 1));

            // Ctrl is down for Ctrl+Tab and W keeps the character running; their key-ups go to the new character.
            a.Session.InputState.SetKeyDown(Gordian.Engine.Input.GordianKey.LeftCtrl);
            a.Session.InputState.SetKeyDown(Gordian.Engine.Input.GordianKey.W);
            vm.CycleNextCharacter();

            Assert.False(a.Session.InputState.IsKeyHeld(Gordian.Engine.Input.GordianKey.W));
            Assert.False(a.Session.InputState.IsKeyHeld(Gordian.Engine.Input.GordianKey.LeftCtrl));
        }

        [Fact]
        public void PopOutWindowViewModel_DoesNotTakeThePrimaryRenderingSession()
        {
            var primary = new ViewportViewModel(enableAutoSave: false);
            var main = primary.AddSession(NewSession("Gordian", 3));
            Assert.Same(main.Session, SessionRegistry.Default.PrimaryRenderingSession);

            var popOut = new ViewportViewModel(enableAutoSave: false) { IsPrimary = false };
            var knot = popOut.AddSession(NewSession("Knot", 1));

            Assert.Same(knot, popOut.ActiveTab);
            Assert.NotSame(knot.Session, SessionRegistry.Default.PrimaryRenderingSession);
        }

        [Fact]
        public void MoveOffPoppedOutTab_ShowsTheNextCharacterLeftInTheWindow()
        {
            var vm = new ViewportViewModel(enableAutoSave: false) { IsPipEnabled = true };
            var a = vm.AddSession(NewSession("Gordian", 3));
            var b = vm.AddSession(NewSession("Knot", 1));

            a.IsPoppedOut = true;
            vm.MoveOffPoppedOutTab();

            Assert.Same(b, vm.ActiveTab);
            Assert.Empty(vm.PipThumbnails); // the popped-out character has its own window, not a thumbnail
            Assert.False(vm.ShowPipDeck);

            b.IsPoppedOut = true; // every character popped out: the window keeps the one it shows
            vm.MoveOffPoppedOutTab();
            Assert.Same(b, vm.ActiveTab);
            Assert.Equal("2 chars", vm.CharacterCountText);
        }

        [Fact]
        public void SwitcherVisibility_FollowsStyleTabsAndLobby()
        {
            var vm = new ViewportViewModel(enableAutoSave: false) { SelectedTabStyle = ViewportTabStyle.FloatingPill };
            Assert.False(vm.ShowFloatingPill); // no character yet

            vm.AddSession(NewSession("Gordian", 3));
            Assert.True(vm.ShowFloatingPill);
            Assert.False(vm.ShowSideRail);
            Assert.False(vm.ShowTopRibbon);

            vm.SelectedTabStyle = ViewportTabStyle.SideRail;
            Assert.False(vm.ShowFloatingPill);
            Assert.True(vm.ShowSideRail);

            vm.SelectedTabStyle = ViewportTabStyle.TopRibbon;
            Assert.True(vm.ShowTopRibbon);
            Assert.False(vm.ShowSideRail);

            vm.SelectedTabStyle = ViewportTabStyle.HotkeysOnly;
            Assert.False(vm.ShowFloatingPill || vm.ShowSideRail || vm.ShowTopRibbon);

            vm.SelectedTabStyle = ViewportTabStyle.FloatingPill;
            vm.IsReturningToLobby = true; // black on the way back to character select
            Assert.False(vm.ShowFloatingPill);
            vm.IsReturningToLobby = false;
            Assert.True(vm.ShowFloatingPill);
        }

        [Fact]
        public void SwitcherVisibility_RaisesPropertyChangedWhenTabsArrive()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var raised = new System.Collections.Generic.List<string?>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            vm.AddSession(NewSession("Gordian", 3));

            Assert.Contains(nameof(ViewportViewModel.ShowFloatingPill), raised);
        }

        [Fact]
        public void CameraModeButton_SwitchesTheActiveCharactersCamera()
        {
            var vm = new ViewportViewModel(enableAutoSave: false);
            var a = vm.AddSession(NewSession("Gordian", 3));
            Assert.Equal(Gordian.Engine.Graphics.CameraMode.ThirdPersonOrbital, a.Session.Locomotion.CameraMode);

            vm.ToggleFreeCamCommand.Execute(null);
            Assert.Equal(Gordian.Engine.Graphics.CameraMode.FreeCam, a.Session.Locomotion.CameraMode);
            Assert.True(vm.IsFreeCamActive);

            // A key press changed it in game: the switcher follows on the next sync.
            a.Session.Locomotion.CameraMode = Gordian.Engine.Graphics.CameraMode.FirstPerson;
            vm.SyncFromActiveSession();
            Assert.Equal(Gordian.Engine.Graphics.CameraMode.FirstPerson, vm.ActiveCameraMode);
            Assert.False(vm.IsFreeCamActive);
        }

        [Fact]
        public void PipStreaming_PopulatesUpToFiveBackgroundCharacters()
        {
            var (vm, tempFile) = CreateIsolatedViewModel();
            try
            {
                var sessions = new CharacterSession[6];
                for (int i = 0; i < 6; i++)
                {
                    var net = new Gordian.Core.Network.SessionNetworkManager("127.0.0.1", 54230);
                    sessions[i] = new CharacterSession($"Char{i}", (uint)(i + 1), $"user{i}", net);
                    vm.AddSession(sessions[i]);
                }

                // Total 6 characters: 1 active (Char0) + 5 PiP thumbnails (Char1..Char5)
                Assert.Equal(6, vm.CharacterTabs.Count);
                Assert.Equal("Char0", vm.ActiveTab?.CharacterName);
                Assert.Equal(5, vm.PipThumbnails.Count);
                Assert.DoesNotContain(vm.PipThumbnails, t => t.CharacterName == "Char0");

                // Swapping active tab to Char1 should update PiP thumbnails
                vm.ActiveTab = vm.CharacterTabs[1];
                Assert.Equal("Char1", vm.ActiveTab.CharacterName);
                Assert.Equal(5, vm.PipThumbnails.Count);
                Assert.DoesNotContain(vm.PipThumbnails, t => t.CharacterName == "Char1");
                Assert.Contains(vm.PipThumbnails, t => t.CharacterName == "Char0");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }
    }
}

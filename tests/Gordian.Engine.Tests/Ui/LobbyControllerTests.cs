// tests/Gordian.Engine.Tests/Ui/LobbyControllerTests.cs
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Lobby;
using Gordian.Engine.Ui.Lobby;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class LobbyControllerTests
    {
        internal sealed class FakeBackend : ILobbyBackend
        {
            public List<LobbyCharacter> List { get; } = new();
            public IReadOnlyList<LobbyCharacter> Characters => List;
            public bool IsConnected { get; set; } = true;
            public Func<LobbyCharacter, Task<MapSessionTicket>>? OnSelect { get; set; }
            public Func<LobbyCharacter, Task>? OnDelete { get; set; }
            public Func<LobbyCharacter, LobbyCharacterCreation, Task>? OnCreate { get; set; }
            public Func<string, Task>? OnCheckName { get; set; }
            public Func<LobbyCharacter, string, Task<MapSessionTicket>>? OnRename { get; set; }
            public List<string> Calls { get; } = new();

            public Task<IReadOnlyList<LobbyCharacter>> RefreshCharactersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LobbyCharacter>>(List);
            public Task<IReadOnlyList<LobbyWorld>> GetWorldsAsync(CancellationToken ct = default)
            {
                Calls.Add("worlds");
                return Task.FromResult<IReadOnlyList<LobbyWorld>>(new[] { new LobbyWorld(0x20, "Gordian") });
            }
            public Task CheckNameAsync(LobbyCharacter freeSlot, string name, string worldName, CancellationToken ct = default)
            {
                Calls.Add($"check {name} {worldName}");
                return OnCheckName?.Invoke(name) ?? Task.CompletedTask;
            }
            public Task CreateCharacterAsync(LobbyCharacter freeSlot, LobbyCharacterCreation creation, CancellationToken ct = default)
            {
                Calls.Add($"create {creation.Name}");
                return OnCreate?.Invoke(freeSlot, creation) ?? Task.CompletedTask;
            }
            public Task DeleteCharacterAsync(LobbyCharacter character, CancellationToken ct = default)
            {
                Calls.Add($"delete {character.Name}");
                return OnDelete?.Invoke(character) ?? Task.CompletedTask;
            }
            public Task<MapSessionTicket> RenameAndSelectAsync(LobbyCharacter character, string newName, CancellationToken ct = default)
            {
                Calls.Add($"rename {character.Name} {newName}");
                return OnRename?.Invoke(character, newName) ?? Task.FromResult(new MapSessionTicket { CharacterName = newName });
            }
            public Task<MapSessionTicket> SelectCharacterAsync(LobbyCharacter character, CancellationToken ct = default)
            {
                Calls.Add($"select {character.Name}");
                return OnSelect?.Invoke(character) ?? Task.FromResult(new MapSessionTicket { CharacterName = character.Name, CharacterId = character.ContentId });
            }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        internal static LobbyCharacter Character(int slot, string name, bool rename = false) =>
            new(slot, (uint)(1000 + slot), (uint)(1000 + slot), 0, 1, rename, false, name, "Gordian", 1, 1, 0, 1, 0, 0, 1, 230, default, default);

        internal static LobbyCharacter Free(int slot) =>
            new(slot, 0, 0, 0, 1, false, false, string.Empty, string.Empty, 0, 0, 0, 0, 0, 0, 0, 0, default, default);

        internal static FakeBackend Backend(params LobbyCharacter[] characters)
        {
            var backend = new FakeBackend();
            backend.List.AddRange(characters);
            return backend;
        }

        /// <summary>
        /// Waits for the controller's background requests to finish: on the request task itself, not a time budget (#609;
        /// a 2-second poll failed in full test runs under load, when the thread pool was slow to start the request). The
        /// one-minute bound only keeps a hung request from hanging the run.
        /// </summary>
        internal static void WaitIdle(LobbyController lobby)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(1);
            while (true)
            {
                Task request = lobby.PendingRequest;
                TimeSpan left = deadline - DateTime.UtcNow;
                Assert.True(left > TimeSpan.Zero && request.Wait(left), "the lobby request did not finish");
                if (!lobby.IsBusy && ReferenceEquals(request, lobby.PendingRequest)) return; // no request started after it
            }
        }

        [Fact]
        public void MainMenu_NavigatesInScreenOrderAndWraps()
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot")), null, null, showLicence: false);
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
            Assert.Equal(LobbyController.SelectButton, lobby.MainMenu!.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(LobbyController.CreateButton, lobby.MainMenu.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(LobbyController.ConfigButton, lobby.MainMenu.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(LobbyController.BackButton, lobby.MainMenu.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(LobbyController.SelectButton, lobby.MainMenu.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Up);
            Assert.Equal(LobbyController.BackButton, lobby.MainMenu.SelectedButtonId);
        }

        [Fact]
        public void Licence_AcceptShowsTheTitleMenu()
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot")), null, null);
            Assert.True(lobby.IsLicencePending);
            Assert.Equal(LobbyController.LicencePromptMenu, lobby.Prompt!.Menu.Name);
            Assert.Equal(LobbyController.PromptFirstButton, lobby.Prompt.Menu.SelectedButtonId); // Accept
            lobby.HandleInput(LobbyInput.Down); // the title menu does not take input yet
            Assert.Equal(LobbyController.SelectButton, lobby.MainMenu!.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.False(lobby.IsLicencePending);
            Assert.Null(lobby.Prompt);
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
        }

        /// <summary>
        /// #1385: the player's Accept raises LicenceAccepted (so waiting screens can accept too); AcceptLicence opens the
        /// title menu without raising it, and does nothing once the page is gone.
        /// </summary>
        [Fact]
        public void Licence_AcceptRaisesTheEvent_AcceptLicenceDoesNot()
        {
            var shown = new LobbyController(Backend(Character(1, "Knot")), null, null);
            var waiting = new LobbyController(Backend(Character(1, "Gordian")), null, null);
            using var raised = new System.Threading.ManualResetEventSlim();
            int waitingRaised = 0;
            shown.LicenceAccepted += raised.Set;
            waiting.LicenceAccepted += () => System.Threading.Interlocked.Increment(ref waitingRaised);

            shown.HandleInput(LobbyInput.Confirm);
            Assert.True(raised.Wait(TimeSpan.FromSeconds(10)));

            waiting.AcceptLicence();
            Assert.False(waiting.IsLicencePending);
            Assert.Null(waiting.Prompt);
            Assert.Equal(LobbyScreen.MainMenu, waiting.Screen);
            waiting.AcceptLicence();
            Assert.Equal(LobbyScreen.MainMenu, waiting.Screen);
            Assert.Equal(0, System.Threading.Volatile.Read(ref waitingRaised));
        }

        [Fact]
        public void Licence_DeclineLeavesTheLobby()
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot")), null, null);
            bool closed = false;
            lobby.Closed += _ => closed = true;
            lobby.HandleInput(LobbyInput.Right); // Decline
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.True(closed);
            Assert.Equal(LobbyScreen.Closed, lobby.Screen);
        }

        [Fact]
        public void Preview_StandsAlive()
        {
            var preview = new LobbyPreview();
            preview.Show(Character(1, "Knot"));
            Assert.Equal(100, preview.Entity!.Hpp);
            Assert.Equal(Gordian.Core.Animation.AnimationCategory.Idle,
                Gordian.Engine.Animation.AnimationStateClassifier.Classify(preview.Entity, false, isLocalPlayer: true));
        }

        [Fact]
        public void Preview_CarriesTheChosenSize()
        {
            var preview = new LobbyPreview();
            preview.Show(new LobbyCharacterCreation("Big", 8, 0, 0, 1, Size: 2, 0));
            Assert.Equal(2, preview.Entity!.GraphSize);
            preview.Show(new LobbyCharacterCreation("Big", 8, 0, 0, 1, Size: 0, 0)); // a size change rebuilds the preview
            Assert.Equal(0, preview.Entity!.GraphSize);
        }

        [Fact]
        public void Back_ClosesTheLobby()
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot")), null, null, showLicence: false);
            string? reason = "unset";
            lobby.Closed += r => reason = r;
            lobby.HandleInput(LobbyInput.Up); // Back
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyScreen.Closed, lobby.Screen);
            Assert.Null(reason);
        }

        [Fact]
        public void List_SkipsFreeSlotsAndPreviewsTheSelection()
        {
            var lobby = new LobbyController(Backend(Free(1), Character(2, "Knot"), Free(3), Character(4, "Blm")), null, null, showLicence: false);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            Assert.Equal(2, lobby.CharacterList!.SelectedButtonId);
            Assert.Equal("Knot", lobby.PreviewCharacter!.Name);
            lobby.HandleInput(LobbyInput.Down);
            Assert.Equal("Blm", lobby.PreviewCharacter!.Name);
            lobby.HandleInput(LobbyInput.Down); // slots 5-8 and the right column are absent: wraps back to slot 2
            Assert.Equal("Knot", lobby.PreviewCharacter!.Name);
            lobby.HandleInput(LobbyInput.Cancel);
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
            Assert.Null(lobby.PreviewCharacter);
        }

        [Fact]
        public void Select_RaisesTheTicket()
        {
            var backend = Backend(Character(1, "Knot"));
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            MapSessionTicket? ticket = null;
            lobby.CharacterSelected += t => ticket = t;
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Equal("Knot", ticket?.CharacterName);
            Assert.Equal(LobbyScreen.Entering, lobby.Screen);
            Assert.Contains("select Knot", backend.Calls);
        }

        [Fact]
        public void Select_RefusedShowsTheErrorAndReturnsToTheList()
        {
            var backend = Backend(Character(1, "Knot"));
            backend.OnSelect = _ => Task.FromException<MapSessionTicket>(LobbyRequestException.FromServer("select", LobbyErrorCode.CharacterAlreadyLoggedIn));
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.NotNull(lobby.Prompt);
            Assert.Contains(lobby.Prompt!.Lines, l => l.Contains("3201"));
            lobby.HandleInput(LobbyInput.Confirm); // OK
            Assert.Null(lobby.Prompt);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
        }

        [Fact]
        public void Select_LostConnectionClosesAfterTheMessage()
        {
            var backend = Backend(Character(1, "Knot"));
            backend.OnSelect = _ =>
            {
                backend.IsConnected = false;
                return Task.FromException<MapSessionTicket>(new LobbyRequestException("select", 0, "connection lost"));
            };
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            string? reason = null;
            lobby.Closed += r => reason = r;
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.NotNull(lobby.Prompt);
            lobby.HandleInput(LobbyInput.Cancel);
            Assert.Equal(LobbyScreen.Closed, lobby.Screen);
            Assert.Equal("connection lost", reason);
        }

        private static LobbyController OpenCreation(FakeBackend backend)
        {
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            lobby.HandleInput(LobbyInput.Down); // Create Character
            lobby.HandleInput(LobbyInput.Confirm);
            return lobby;
        }

        [Fact]
        public void Create_WalksTheStepsWithALivePreviewAndCreatesThenPlays()
        {
            var backend = Backend(Character(1, "Knot"), Free(2), Free(3));
            backend.OnCreate = (slot, creation) =>
            {
                backend.List[slot.Slot - 1] = Character(slot.Slot, creation.Name) with { Race = creation.Race, Face = creation.CombinedFace };
                return Task.CompletedTask;
            };
            var lobby = OpenCreation(backend);
            MapSessionTicket? ticket = null;
            lobby.CharacterSelected += t => ticket = t;

            Assert.Equal(LobbyScreen.Creation, lobby.Screen);
            Assert.Equal(LobbyCreationStep.Race, lobby.CreationStep);
            Assert.Equal(1, lobby.PreviewCreation.Race);
            for (int i = 0; i < 6; i++) lobby.HandleInput(LobbyInput.Down);
            Assert.Equal(7, lobby.PreviewCreation.Race); // Mithra under the cursor shows before it is chosen
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyCreationStep.Face, lobby.CreationStep);
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Confirm); // face 3 (index 2)
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Confirm); // hair B
            lobby.HandleInput(LobbyInput.Left); // back to hair: the page arrow
            Assert.Equal(LobbyCreationStep.Hair, lobby.CreationStep);
            Assert.Equal(2, lobby.CreationMenu!.SelectedButtonId); // keeps the choice
            lobby.HandleInput(LobbyInput.Right); // forward again with it
            lobby.HandleInput(LobbyInput.Confirm); // size medium (the default)
            lobby.HandleInput(LobbyInput.Up);
            lobby.HandleInput(LobbyInput.Confirm); // job: up from Warrior wraps to Thief
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Confirm); // Windurst
            Assert.Equal(LobbyCreationStep.Name, lobby.CreationStep);
            var look = lobby.PreviewCreation;
            Assert.Equal((7, 2, 1, 1, 6, 2), (look.Race, look.Face, look.Hair, look.Size, look.MainJob, look.Nation));

            lobby.HandleText("ab");
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.NotNull(lobby.Prompt); // too short: FFXI-3110
            Assert.Contains(lobby.Prompt!.Lines, l => l.Contains("3110"));
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleText("CDE1f");
            Assert.Equal("Abcdef", lobby.NameText); // letters only, retail case
            lobby.HandleInput(LobbyInput.Backspace);
            Assert.Equal("Abcde", lobby.NameText);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Equal(LobbyCreationStep.World, lobby.CreationStep);
            Assert.Equal("Gordian", Assert.Single(lobby.Worlds).Name);

            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Contains("check Abcde Gordian", backend.Calls);
            Assert.NotNull(lobby.Prompt); // Register "Abcde" and begin play?
            Assert.Equal(LobbyController.PromptFirstButton, lobby.Prompt!.Menu.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Contains("create Abcde", backend.Calls);
            Assert.Contains("select Abcde", backend.Calls);
            Assert.Equal("Abcde", ticket?.CharacterName);
            Assert.Equal(LobbyScreen.Entering, lobby.Screen);
        }

        [Fact]
        public void Create_TakenNameGoesBackToTheNameStep()
        {
            var backend = Backend(Character(1, "Knot"), Free(2));
            backend.OnCheckName = _ => Task.FromException(LobbyRequestException.FromServer("name check", LobbyErrorCode.CharacterNameUnavailable));
            var lobby = OpenCreation(backend);
            for (int i = 0; i < 6; i++) lobby.HandleInput(LobbyInput.Confirm); // race .. nation with the defaults
            lobby.HandleText("knot");
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            lobby.HandleInput(LobbyInput.Confirm); // the world
            WaitIdle(lobby);
            Assert.Contains(lobby.Prompt!.Lines, l => l.Contains("3313"));
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyCreationStep.Name, lobby.CreationStep);
            Assert.DoesNotContain(backend.Calls, c => c.StartsWith("create"));
        }

        [Fact]
        public void Create_WithoutAFreeSlotSaysSo()
        {
            var lobby = OpenCreation(Backend(Character(1, "Knot")));
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
            Assert.NotNull(lobby.Prompt);
        }

        [Fact]
        public void Create_CancelWalksBackToTheTitleMenu()
        {
            var lobby = OpenCreation(Backend(Free(1)));
            lobby.HandleInput(LobbyInput.Confirm); // race -> face
            lobby.HandleInput(LobbyInput.Cancel);
            Assert.Equal(LobbyCreationStep.Race, lobby.CreationStep);
            lobby.HandleInput(LobbyInput.Cancel);
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
        }

        [Fact]
        public void Rename_AsksForANewNameThenPlays()
        {
            var backend = Backend(Character(1, "Badname", rename: true));
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            MapSessionTicket? ticket = null;
            lobby.CharacterSelected += t => ticket = t;
            lobby.HandleInput(LobbyInput.Confirm); // list
            lobby.HandleInput(LobbyInput.Confirm); // the character: rename required
            Assert.NotNull(lobby.Prompt);
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyCreationStep.Name, lobby.CreationStep);
            Assert.True(lobby.IsRenaming);
            lobby.HandleText("goodname");
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Contains("rename Badname Goodname", backend.Calls);
            Assert.Equal("Goodname", ticket?.CharacterName);
        }

        private static LobbyController OpenDeleteList(FakeBackend backend)
        {
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Down); // Delete Character
            lobby.HandleInput(LobbyInput.Confirm);
            return lobby;
        }

        [Fact]
        public void Delete_AsksWithCancelFirstThenDeletesAndRefreshes()
        {
            var backend = Backend(Character(1, "Knot"), Character(2, "Blm"));
            backend.OnDelete = c =>
            {
                backend.List[c.Slot - 1] = Free(c.Slot);
                return Task.CompletedTask;
            };
            var lobby = OpenDeleteList(backend);
            Assert.True(lobby.IsDeleteList);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);

            lobby.HandleInput(LobbyInput.Confirm); // Knot
            Assert.NotNull(lobby.Prompt);
            Assert.Equal(LobbyController.DeletePromptMenu, lobby.Prompt!.Menu.Name);
            Assert.Equal(LobbyController.PromptSecondButton, lobby.Prompt.Menu.SelectedButtonId); // Cancel
            Assert.Contains("Knot", lobby.Prompt.Lines);
            lobby.HandleInput(LobbyInput.Confirm); // Cancel: nothing deleted
            Assert.Null(lobby.Prompt);
            Assert.DoesNotContain(backend.Calls, c => c.StartsWith("delete"));

            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Left); // to Delete
            Assert.Equal(LobbyController.PromptFirstButton, lobby.Prompt!.Menu.SelectedButtonId);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Contains("delete Knot", backend.Calls);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            Assert.Equal(2, lobby.CharacterList!.SelectedButtonId); // the remaining character
            Assert.Null(lobby.CharacterInSlot(1));
        }

        [Fact]
        public void Delete_TheLastCharacterReturnsToTheTitleMenu()
        {
            var backend = Backend(Character(1, "Knot"));
            backend.OnDelete = c =>
            {
                backend.List[0] = Free(1);
                return Task.CompletedTask;
            };
            var lobby = OpenDeleteList(backend);
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Right);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
        }

        [Fact]
        public void Delete_RefusedByTheServerShowsTheError()
        {
            var backend = Backend(Character(1, "Knot"));
            backend.OnDelete = _ => Task.FromException(LobbyRequestException.FromServer("character deletion", LobbyErrorCode.CouldNotConnectToLobbyServer));
            var lobby = OpenDeleteList(backend);
            lobby.HandleInput(LobbyInput.Confirm);
            lobby.HandleInput(LobbyInput.Left);
            lobby.HandleInput(LobbyInput.Confirm);
            WaitIdle(lobby);
            Assert.Contains(lobby.Prompt!.Lines, l => l.Contains("3332"));
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            Assert.NotNull(lobby.CharacterInSlot(1));
        }

        [Fact]
        public void Mouse_HoverMovesTheCursorAndClickActivates()
        {
            var lobby = new LobbyController(Backend(Character(1, "Knot"), Character(2, "Blm")), null, null, showLicence: false);
            var main = lobby.ActiveMenu!;
            lobby.PointAt(main, LobbyController.DeleteButton);
            Assert.Equal(LobbyController.DeleteButton, main.SelectedButtonId);
            lobby.Activate(main, LobbyController.SelectButton);
            Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
            var list = lobby.ActiveMenu!;
            lobby.PointAt(list, 5); // a free slot: ignored
            Assert.Equal(1, list.SelectedButtonId);
            lobby.PointAt(list, 2);
            Assert.Equal("Blm", lobby.PreviewCharacter!.Name);
            lobby.PointAt(main, LobbyController.BackButton); // not the window taking input
            Assert.Equal(LobbyController.SelectButton, main.SelectedButtonId);
        }
    }
}

// tests/Gordian.App.Tests/Graphics/LobbyRenderTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Gordian.App.Graphics;
using Gordian.Core.Network.LandSandBoat;
using Gordian.Core.Network.Lobby;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui.Lobby;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The character lobby drawn offscreen on D3D11 from the retail lobby DAT: the title menu, the character list with
    /// the preview model, and a prompt. Writes lobby_*.png when GORDIAN_UI_DUMP is set. Skipped off Windows or without
    /// the game install.
    /// </summary>
    [Collection(LobbyRenderCollection.Name)]
    public class LobbyRenderTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        /// <summary>
        /// How long a lobby request or the fade may take before a test gives up: far beyond what they need, so only a hang
        /// fails (#484: fixed sleeps and 2-second polls failed under a loaded full run).
        /// </summary>
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

        /// <summary>Waits until <paramref name="condition"/> holds or <see cref="Patience"/> runs out; returns whether it held.</summary>
        internal static bool WaitUntil(Func<bool> condition) => SpinWait.SpinUntil(condition, Patience);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y,
            int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        internal sealed class FakeBackend : ILobbyBackend
        {
            public List<LobbyCharacter> List { get; } = new();
            public IReadOnlyList<LobbyCharacter> Characters => List;
            public bool IsConnected => true;
            public uint? Expansions { get; set; }
            uint? ILobbyBackend.AccountExpansions => Expansions;
            public uint? Features { get; set; }
            uint? ILobbyBackend.AccountFeatures => Features;
            public Task<IReadOnlyList<LobbyCharacter>> RefreshCharactersAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LobbyCharacter>>(List);
            public Task<IReadOnlyList<LobbyWorld>> GetWorldsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<LobbyWorld>>(new[] { new LobbyWorld(0x20, "Gordian") });
            public Task CheckNameAsync(LobbyCharacter freeSlot, string name, string worldName, CancellationToken ct = default) => Task.CompletedTask;
            public Task CreateCharacterAsync(LobbyCharacter freeSlot, LobbyCharacterCreation creation, CancellationToken ct = default) => Task.CompletedTask;
            public Task DeleteCharacterAsync(LobbyCharacter character, CancellationToken ct = default) => Task.CompletedTask;
            public Task<MapSessionTicket> RenameAndSelectAsync(LobbyCharacter character, string newName, CancellationToken ct = default) => Task.FromResult(new MapSessionTicket());
            public Task<MapSessionTicket> SelectCharacterAsync(LobbyCharacter character, CancellationToken ct = default) => new TaskCompletionSource<MapSessionTicket>().Task;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        internal static LobbyCharacter Character(int slot, string name, byte race, byte face, byte job, byte level, ushort body = 0x2000) =>
            new(slot, (uint)(1000 + slot), (uint)(1000 + slot), 0, 1, false, slot == 2, name, "Gordian", race, job, 0, level, face, 0, 1, 230,
                LobbyEquipment.From(new ushort[] { 0x1000, body, 0x3000, 0x4000, 0x5000, 0x6000, 0x7000 }), default);

        internal static LobbyCharacter Free(int slot) =>
            new(slot, 0, 0, 0, 1, false, false, string.Empty, string.Empty, 0, 0, 0, 0, 0, 0, 0, 0, default, default);

        /// <summary>
        /// The licence page at the retail capture's size (image-8, 2559 x 1439): the window at one screen pixel per layout
        /// pixel, its frame origin at (1280, 624) in a 512 x 448 box centred on the window, the backdrop stretched over the
        /// whole window. Writes
        /// lobby_licence_1440.png when GORDIAN_UI_DUMP is set.
        /// </summary>
        [Fact]
        public void RendersLicencePageLikeRetail()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.LoadLobby(rm);
            if (library == null) return;
            var backend = new FakeBackend();
            backend.List.Add(Character(1, "Knot", 2, 5, 4, 75));
            var lobby = new LobbyController(backend, library, LobbyTextTables.Load(rm.LoadDatBytes));
            Assert.True(library.TryGetMenu(LobbyController.LicencePromptMenu, out var licence));
            var placement = StockUiLobby.PlaceWindow(lobby, licence, StockUiLobby.Fit(2559, 1439), 2559, 1439);
            Assert.Equal(1f, placement.Scale);
            Assert.InRange(placement.X, 1278f, 1281f); // the capture: the window's centre at x 1279, its top at y 623
            Assert.InRange(placement.Y, 622f, 625f);

            const uint width = 2559, height = 1439;
            IntPtr hwnd = CreateWindowExW(0, "static", "LobbyLicenceTest", unchecked((int)0x80000000), 0, 0, (int)width, (int)height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devices = new VeldridDeviceManager();
            devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), width, height, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devices.Device;
            if (gd == null) { DestroyWindow(hwnd); return; }
            try
            {
                var format = gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                var color = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, format, NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var depth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                var framebuffer = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(depth, color));
                using var frames = new LobbyFrameRenderer(gd, framebuffer.OutputDescription);
                for (int i = 0; i < 3; i++) frames.Render(lobby, new LobbyPreview(), null, rm, framebuffer, width, height, 1 / 60f);
                var pixels = StockUiRendererTests.ReadBack(gd, color, width, height);
                string? dumpDir = Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP");
                if (!string.IsNullOrEmpty(dumpDir))
                {
                    Directory.CreateDirectory(dumpDir);
                    StockUiRendererTests.SavePng(Path.Combine(dumpDir, "lobby_licence_1440.png"), pixels, (int)width, (int)height);
                }
                framebuffer.Dispose(); depth.Dispose(); color.Dispose();
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>
        /// Character creation offscreen: the race window with the Mithra under the cursor (caption and model follow it),
        /// the nation step with its flag and description, the name field with typed text, the world list and the
        /// register prompt. Writes lobby_create_*.png when GORDIAN_UI_DUMP is set.
        /// </summary>
        [Fact]
        public void RendersCreationSteps()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.LoadLobby(rm);
            if (library == null) return;
            var text = LobbyTextTables.Load(rm.LoadDatBytes);
            var backend = new FakeBackend();
            backend.List.Add(Character(1, "Knot", 2, 5, 4, 75));
            backend.List.Add(Free(2));
            var lobby = new LobbyController(backend, library, text, showLicence: false);

            const uint width = 1280, height = 720;
            IntPtr hwnd = CreateWindowExW(0, "static", "LobbyCreateTest", unchecked((int)0x80000000), 0, 0, (int)width, (int)height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devices = new VeldridDeviceManager();
            devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), width, height, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devices.Device;
            if (gd == null) { DestroyWindow(hwnd); return; }
            try
            {
                var format = gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                var color = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, format, NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var depth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                var framebuffer = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(depth, color));
                using var frames = new LobbyFrameRenderer(gd, framebuffer.OutputDescription);
                var entities = new EntityRenderer(gd);
                var preview = new LobbyPreview();
                string? dumpDir = Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP");
                if (!string.IsNullOrEmpty(dumpDir)) Directory.CreateDirectory(dumpDir);
                void Frame(string name)
                {
                    for (int i = 0; i < 3; i++) frames.Render(lobby, preview, entities, rm, framebuffer, width, height, 1 / 60f);
                    var pixels = StockUiRendererTests.ReadBack(gd, color, width, height);
                    if (!string.IsNullOrEmpty(dumpDir)) StockUiRendererTests.SavePng(Path.Combine(dumpDir, name), pixels, (int)width, (int)height);
                }
                // The lobby's state is read under its lock, as the renderer reads it (#514), and a failure says where the lobby is.
                string State() { lock (lobby.SyncRoot) return $"screen {lobby.Screen}, step {lobby.CreationStep}, busy {lobby.IsBusy}, prompt {(lobby.Prompt == null ? "none" : lobby.Prompt.HasButtons ? "with buttons" : "status")}, worlds {lobby.Worlds.Count}"; }
                void WaitIdle() => Assert.True(WaitUntil(() => { lock (lobby.SyncRoot) return !lobby.IsBusy; }), "the lobby request did not finish: " + State());

                lobby.HandleInput(LobbyInput.Down);
                lobby.HandleInput(LobbyInput.Confirm); // Create Character
                for (int i = 0; i < 6; i++) lobby.HandleInput(LobbyInput.Down);
                Frame("lobby_create_race.png");
                Assert.NotNull(preview.Entity);
                Assert.Equal((ushort)(7 << 8), preview.Entity!.Appearance.GrapIdTable[0]);

                for (int i = 0; i < 3; i++) lobby.HandleInput(LobbyInput.Confirm); // race, face, hair
                lobby.HandleInput(LobbyInput.Down); // Large
                Frame("lobby_create_size_large.png");
                Assert.Equal(2, preview.Entity!.GraphSize);
                lobby.HandleInput(LobbyInput.Up);
                lobby.HandleInput(LobbyInput.Up); // Small
                Frame("lobby_create_size_small.png");
                Assert.Equal(0, preview.Entity!.GraphSize);
                for (int i = 0; i < 2; i++) lobby.HandleInput(LobbyInput.Confirm); // size, job
                lobby.HandleInput(LobbyInput.Down);
                Frame("lobby_create_nation.png");
                lobby.HandleInput(LobbyInput.Confirm);
                lobby.HandleText("Gordian");
                Frame("lobby_create_name.png");
                lobby.HandleInput(LobbyInput.Confirm);
                WaitIdle();
                Assert.True(lobby.CreationStep == LobbyCreationStep.World && lobby.CreationMenu != null && lobby.Prompt == null, "the world list is up: " + State());
                Frame("lobby_create_world.png");
                lobby.HandleInput(LobbyInput.Confirm);
                WaitIdle();
                Assert.True(lobby.Prompt is { HasButtons: true }, "the register question is up: " + State());
                Frame("lobby_create_confirm.png");

                framebuffer.Dispose(); depth.Dispose(); color.Dispose();
                entities.Dispose();
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>A backend whose selection answers at once (the screen then enters the game).</summary>
        private sealed class AnsweringBackend : ILobbyBackend
        {
            private readonly FakeBackend _inner = new();
            public List<LobbyCharacter> List => _inner.List;
            public IReadOnlyList<LobbyCharacter> Characters => _inner.Characters;
            public bool IsConnected => true;
            public Task<IReadOnlyList<LobbyCharacter>> RefreshCharactersAsync(CancellationToken ct = default) => _inner.RefreshCharactersAsync(ct);
            public Task<IReadOnlyList<LobbyWorld>> GetWorldsAsync(CancellationToken ct = default) => _inner.GetWorldsAsync(ct);
            public Task CheckNameAsync(LobbyCharacter freeSlot, string name, string worldName, CancellationToken ct = default) => Task.CompletedTask;
            public Task CreateCharacterAsync(LobbyCharacter freeSlot, LobbyCharacterCreation creation, CancellationToken ct = default) => Task.CompletedTask;
            public Task DeleteCharacterAsync(LobbyCharacter character, CancellationToken ct = default) => Task.CompletedTask;
            public Task<MapSessionTicket> RenameAndSelectAsync(LobbyCharacter character, string newName, CancellationToken ct = default) => Task.FromResult(new MapSessionTicket());
            public Task<MapSessionTicket> SelectCharacterAsync(LobbyCharacter character, CancellationToken ct = default) => Task.FromResult(new MapSessionTicket { CharacterName = character.Name });
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }

        /// <summary>After a character is chosen the lobby fades to black (#36): the frame is black once the fade is over.</summary>
        [Fact]
        public void EnteringFadesTheLobbyToBlack()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.LoadLobby(rm);
            if (library == null) return;
            var backend = new AnsweringBackend();
            backend.List.Add(Character(1, "Knot", 2, 5, 4, 75));
            var lobby = new LobbyController(backend, library, LobbyTextTables.Load(rm.LoadDatBytes), showLicence: false);

            const uint width = 640, height = 480;
            IntPtr hwnd = CreateWindowExW(0, "static", "LobbyFadeTest", unchecked((int)0x80000000), 0, 0, (int)width, (int)height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devices = new VeldridDeviceManager();
            devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), width, height, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devices.Device;
            if (gd == null) { DestroyWindow(hwnd); return; }
            try
            {
                var format = gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                var color = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, format, NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var depth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                var framebuffer = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(depth, color));
                using var frames = new LobbyFrameRenderer(gd, framebuffer.OutputDescription);
                var preview = new LobbyPreview();

                // The lobby drops keys while a request runs: wait for the character list before choosing the character
                // (under a full test run's load the second key used to arrive while the list was still loading).
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.True(WaitUntil(() => !lobby.IsBusy && lobby.Screen == LobbyScreen.CharacterList), "character list");
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.True(WaitUntil(() => lobby.Screen == LobbyScreen.Entering), "entering");
                // The fade runs on the wall clock from EnteredTimestamp: wait until its time is over rather than sleeping a
                // fixed time (#484), then render.
                double fade = Gordian.Engine.Ui.ZoneLoadingScreen.FadeOutSeconds;
                Assert.True(WaitUntil(() => (System.Diagnostics.Stopwatch.GetTimestamp() - lobby.EnteredTimestamp)
                    / (double)System.Diagnostics.Stopwatch.Frequency > fade + 0.05), "fade time");
                frames.Render(lobby, preview, null, rm, framebuffer, width, height, 1 / 60f);
                var pixels = StockUiRendererTests.ReadBack(gd, color, width, height);
                int lit = 0;
                for (int i = 0; i < pixels.Length; i += 4 * 97) if (pixels[i] + pixels[i + 1] + pixels[i + 2] > 12) lit++;
                Assert.Equal(0, lit);

                framebuffer.Dispose(); depth.Dispose(); color.Dispose();
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [Fact]
        public void RendersTitleMenuCharacterListAndPreview()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.LoadLobby(rm);
            if (library == null) return;
            var text = LobbyTextTables.Load(rm.LoadDatBytes);

            var backend = new FakeBackend();
            backend.List.Add(Character(1, "Knot", 2, 5, 4, 75));
            backend.List.Add(Character(2, "Gemini", 7, 2, 1, 30));
            backend.List.Add(Free(3));
            var lobby = new LobbyController(backend, library, text);

            const uint width = 1280, height = 720;
            IntPtr hwnd = CreateWindowExW(0, "static", "LobbyTest", unchecked((int)0x80000000), 0, 0, (int)width, (int)height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devices = new VeldridDeviceManager();
            devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), width, height, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devices.Device;
            if (gd == null) { DestroyWindow(hwnd); return; }
            try
            {
                var format = gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                var color = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, format, NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var depth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(width, height, 1, 1, NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                var framebuffer = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(depth, color));
                using var frames = new LobbyFrameRenderer(gd, framebuffer.OutputDescription);
                var entities = new EntityRenderer(gd);
                var preview = new LobbyPreview();
                string? dumpDir = Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP");
                if (!string.IsNullOrEmpty(dumpDir)) Directory.CreateDirectory(dumpDir);

                byte[] Frame(string name)
                {
                    for (int i = 0; i < 3; i++) frames.Render(lobby, preview, entities, rm, framebuffer, width, height, 1 / 60f);
                    var pixels = StockUiRendererTests.ReadBack(gd, color, width, height);
                    if (!string.IsNullOrEmpty(dumpDir)) StockUiRendererTests.SavePng(Path.Combine(dumpDir, name), pixels, (int)width, (int)height);
                    return pixels;
                }

                // Title: the FINAL FANTASY XI art and the five buttons; Select Character highlighted.
                // The licence page comes first (ptc8lice over the title art), Accept shows the title menu.
                Assert.True(lobby.IsLicencePending);
                Frame("lobby_licence.png");
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.False(lobby.IsLicencePending);

                var title = Frame("lobby_title.png");
                Assert.Equal(LobbyScreen.MainMenu, lobby.Screen);
                Assert.Contains("Select a character", lobby.HelpText);

                lobby.HandleInput(LobbyInput.Confirm);
                Assert.Equal(LobbyScreen.CharacterList, lobby.Screen);
                Assert.Equal("Knot", lobby.PreviewCharacter?.Name);
                var list = Frame("lobby_list.png");
                Assert.NotNull(preview.Entity);

                // The preview model stands in the left part of the 4:3 area: some lit pixels there that the title lacks.
                var rect = StockUiLobby.Fit(width, height);
                var (cx, feetY, topY) = StockUiLobby.PreviewArea(rect);
                int lit = 0;
                for (int y = (int)topY; y < (int)feetY; y += 2)
                {
                    for (int x = (int)(cx - 60); x < (int)(cx + 60); x += 2)
                    {
                        int o = (y * (int)width + x) * 4;
                        if (list[o] + list[o + 1] + list[o + 2] > 150) lit++;
                    }
                }
                Assert.True(lit > 50, $"preview area has {lit} lit pixels");

                lobby.HandleInput(LobbyInput.Down);
                Assert.Equal("Gemini", lobby.PreviewCharacter?.Name);
                lobby.HandleInput(LobbyInput.Down); // slot 3 is free: the cursor wraps to slot 1
                Assert.Equal("Knot", lobby.PreviewCharacter?.Name);
                lobby.HandleInput(LobbyInput.Up);
                Frame("lobby_list_second.png");

                // Delete Character: the same list, then the Delete / Cancel window with the warning sign.
                lobby.HandleInput(LobbyInput.Cancel);
                lobby.HandleInput(LobbyInput.Down);
                lobby.HandleInput(LobbyInput.Down);
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.True(lobby.IsDeleteList);
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.Equal(LobbyController.DeletePromptMenu, lobby.Prompt?.Menu.Name);
                Frame("lobby_delete_confirm.png");
                lobby.HandleInput(LobbyInput.Cancel);
                lobby.HandleInput(LobbyInput.Cancel);
                lobby.HandleInput(LobbyInput.Up);
                lobby.HandleInput(LobbyInput.Up);
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.False(lobby.IsDeleteList);

                lobby.HandleInput(LobbyInput.Confirm); // selecting: the status window stays up (the fake never answers)
                Assert.NotNull(lobby.Prompt);
                Frame("lobby_selecting.png");

                framebuffer.Dispose(); depth.Dispose(); color.Dispose();
                entities.Dispose();
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }
    }
}

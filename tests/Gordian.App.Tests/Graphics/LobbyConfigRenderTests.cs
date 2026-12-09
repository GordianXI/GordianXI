// tests/Gordian.App.Tests/Graphics/LobbyConfigRenderTests.cs
using System;
using System.IO;
using System.Runtime.InteropServices;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Input;
using Gordian.Engine.Ui.Lobby;
using Xunit;
using static Gordian.App.Tests.Graphics.LobbyRenderTests;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The lobby Config window (#554) and the title's Mog Wardrobe icons (#921), placed as the retail captures show them and
    /// drawn offscreen on D3D11 from the retail lobby DAT at the captures' size (2558 x 1440). Writes lobby_config_*.png when
    /// GORDIAN_UI_DUMP is set. The drawing tests are skipped off Windows or without the game install.
    /// </summary>
    [Collection(LobbyRenderCollection.Name)]
    public class LobbyConfigRenderTests
    {
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y,
            int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [Theory]
        // PR #930, retail client under Ashita on LSB (2026-12-08): chests from x 227, 63 apart, tops at y 814, 33 px tall.
        [InlineData(1920u, 1080u, 227f, 63f, 814f, 33f)]
        // The same at 1440 x 1080: from x 170, 47 apart.
        [InlineData(1440u, 1080u, 170f, 47f, 814f, 33f)]
        // The maintainer's capture (Lobby_Title_Select_Create_Delete_Retail.mp4, 2558 x 1440): first chest from x 302, digits 84.4 apart.
        [InlineData(2558u, 1440u, 302f, 84.4f, 1084f, 44f)]
        public void WardrobeIcons_SitWhereRetailDrawsThem(uint width, uint height, float left, float pitch, float top, float tall)
        {
            var (x, y, _, sy, step) = StockUiLobby.WardrobeLayout(width, height);
            Assert.InRange(x, left - 2, left + 2);
            Assert.InRange(step, pitch - 1, pitch + 1);
            Assert.InRange(y, top - 3, top + 3);
            Assert.InRange(16 * sy, tall - 2, tall + 2);
        }

        [Fact]
        public void SliderFractionAt_MapsAClickAlongTheVolumeSlider()
        {
            var backend = new FakeBackend();
            backend.List.Add(Character(1, "Knot", 2, 5, 4, 75));
            var lobby = new LobbyController(backend, null, null, showLicence: false);
            for (int i = 0; i < 3; i++) lobby.HandleInput(LobbyInput.Down);
            lobby.HandleInput(LobbyInput.Confirm);
            var config = lobby.ConfigWindow!;
            float left = 100 + 72; // the slider (button 1, x 72, 192 wide) in the window at (100, 100)
            Assert.Equal(0f, StockUiLobby.SliderFractionAt(lobby, config, LobbyController.ConfigVolumeButton, left));
            Assert.Equal(0.5f, StockUiLobby.SliderFractionAt(lobby, config, LobbyController.ConfigVolumeButton, left + 96));
            Assert.Equal(1f, StockUiLobby.SliderFractionAt(lobby, config, LobbyController.ConfigVolumeButton, left + 500));
            Assert.Null(StockUiLobby.SliderFractionAt(lobby, config, LobbyController.TitleMusicButtons[0], left));
            Assert.Null(StockUiLobby.SliderFractionAt(lobby, lobby.MainMenu!, LobbyController.ConfigVolumeButton, left));
        }

        [Fact]
        public void ConfigWindow_IsPlacedAtItsFrameAtOnePixelPerLayoutPixel()
        {
            var placement = StockUiLobby.ConfigPlacement(null);
            Assert.Equal((100f, 100f, 1f), (placement.X, placement.Y, placement.Scale));
        }

        [Fact]
        public void RendersTheConfigWindowAndTheWardrobeIconsLikeRetail()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(RetailData.GameDirectory ?? string.Empty);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.LoadLobby(rm);
            if (library == null) return;
            var text = LobbyTextTables.Load(rm.LoadDatBytes);
            var backend = new FakeBackend { Features = 0xFC }; // Mog Wardrobes 3-8
            backend.List.Add(Character(1, "Knot", 2, 5, 4, 75));
            var lobby = new LobbyController(backend, library, text, showLicence: false)
            {
                Settings = new LobbySettings { Volume = 30 },
                GamepadProfile = InputProfile.CreateCompact,
            };
            Assert.True(library.TryGetMenu(LobbyController.ConfigMenuName, out var config));
            Assert.Equal((100, 100, 366, 248), ((int)config.Frame.X, (int)config.Frame.Y, (int)config.Frame.Width, (int)config.Frame.Height));

            for (int i = 0; i < 3; i++) lobby.HandleInput(LobbyInput.Down);
            Assert.Equal("Change the game's options.", lobby.HelpText); // ROM/97/36 entry 244
            lobby.HandleInput(LobbyInput.Confirm);
            Assert.NotNull(lobby.ConfigWindow);
            Assert.Contains("most recent version", lobby.HelpText); // entry 251, the orb
            // The DAT's buttons are the ones the controller drives.
            foreach (int id in LobbyController.TitleMusicButtons) Assert.NotNull(config.FindButton(id));

            const uint width = 2558, height = 1440;
            IntPtr hwnd = CreateWindowExW(0, "static", "LobbyConfigTest", unchecked((int)0x80000000), 0, 0, (int)width, (int)height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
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
                string? dumpDir = Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP");
                if (!string.IsNullOrEmpty(dumpDir)) Directory.CreateDirectory(dumpDir);

                byte[] Frame(string name)
                {
                    for (int i = 0; i < 3; i++) frames.Render(lobby, new LobbyPreview(), null, rm, framebuffer, width, height, 1 / 60f);
                    var pixels = StockUiRendererTests.ReadBack(gd, color, width, height);
                    if (!string.IsNullOrEmpty(dumpDir)) StockUiRendererTests.SavePng(Path.Combine(dumpDir, name), pixels, (int)width, (int)height);
                    return pixels;
                }

                var pixels = Frame("lobby_config_1440.png");
                // The window's body is drawn from (100, 100): clearly brighter there than the backdrop just left of it.
                Assert.True(Brightness(pixels, width, 300, 250) > Brightness(pixels, width, 60, 250) + 10, "the Config window's body");
                // The first wardrobe chest (reddish) in its 60 x 45 px box from (302, 1084).
                var (wx, wy, sx, sy, _) = StockUiLobby.WardrobeLayout(width, height);
                int reddish = 0;
                for (int y = (int)wy; y < wy + 16 * sy; y++)
                for (int x = (int)wx; x < wx + 16 * sx; x++)
                {
                    int i = (y * (int)width + x) * 4;
                    if (pixels[i] > 120 && pixels[i] > pixels[i + 2] + 40) reddish++;
                }
                Assert.True(reddish > 100, $"the first wardrobe icon ({reddish} reddish pixels)");

                // The gamepad list takes the window's place.
                lobby.HandleInput(LobbyInput.Up);
                lobby.HandleInput(LobbyInput.Confirm);
                Assert.NotNull(lobby.GamepadList);
                Frame("lobby_config_gamepad_1440.png");
                var hit = StockUiLobby.HitTest(lobby, width, height, 100 + 40, 100 + 8 + 16 * 2 + 4);
                Assert.Same(lobby.GamepadList, hit?.Menu);

                framebuffer.Dispose(); depth.Dispose(); color.Dispose();
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        private static int Brightness(byte[] pixels, uint width, int x, int y)
        {
            int i = (y * (int)width + x) * 4;
            return (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3;
        }
    }
}

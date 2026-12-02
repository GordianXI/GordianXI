// tests/Gordian.App.Tests/Graphics/VulkanParityRenderTests.cs
using System;
using System.IO;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.World;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The zone and entity renderers draw the same frame on Vulkan as on Direct3D 11 (#695): a row of characters, two of
    /// them mounted, each with its own world matrix, palette and shadow, all in one scene pass. Before the per-frame upload
    /// ring every one of those draws updated one shared uniform buffer inside the pass, which on Vulkan ended the pass per
    /// draw and could place one entity's vertices with the next one's matrix. Set GORDIAN_UI_DUMP to a directory to write
    /// <c>parity_d3d11.png</c> and <c>parity_vulkan.png</c>, and GORDIAN_VK_VALIDATION=1 to create the devices in debug mode
    /// (with the Vulkan SDK installed, a validation error then fails the test). Skipped without the game install or a Vulkan
    /// driver.
    /// </summary>
    public class VulkanParityRenderTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const uint Width = 960, Height = 480;
        private readonly ITestOutputHelper _out;
        public VulkanParityRenderTests(ITestOutputHelper o) => _out = o;

        private static PlayerEntity Character(uint id, byte race, MountAppearance mount, float x, float z)
        {
            var player = new PlayerEntity(id, (ushort)(id & 0x3FF)) { Hpp = 100, KeepsEventHeight = true, Mount = mount };
            player.Appearance.GrapIdTable[0] = (ushort)((race << 8) | 1);
            player.EventPose = new EventPose(new Vector3(x, -8.2f, z), 0f, 0f);
            return player;
        }

        private static byte[]? Render(GraphicsBackend backend, Gordian.Core.Resources.ResourceManager rm, WorldEntity[] entities)
        {
            var options = SharedGraphicsDevice.CreateOptions(debug: Environment.GetEnvironmentVariable("GORDIAN_VK_VALIDATION") == "1", vsync: false);
            GraphicsDevice gd;
            try
            {
                if (!GraphicsDevice.IsBackendSupported(backend)) return null;
                gd = backend == GraphicsBackend.Vulkan ? GraphicsDevice.CreateVulkan(options) : GraphicsDevice.CreateD3D11(options);
            }
            catch
            {
                return null;
            }
            try
            {
                if (!rm.TryLoadZone(4, out var zone, out var textures)) return null;
                var factory = gd.ResourceFactory;
                using var color = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
                using var depth = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
                using var framebuffer = factory.CreateFramebuffer(new FramebufferDescription(depth, color));
                var shared = new GpuSharedResources(gd);
                var renderer = new ZoneTerrainRenderer(shared, framebuffer.OutputDescription) { EnableZoneEffects = false, EnableWeatherClouds = false };
                renderer.LoadZone(zone, textures);
                var camera = new Gordian.Engine.Graphics.ViewportCamera { FarClip = 5000f };
                camera.SetEventView(new Vector3(1f, 9.6f, -6f), new Vector3(1f, 9.2f, 9f), 1.0f, 0f, Width / (float)Height);
                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                env.WeatherId = "fine";
                renderer.SkyDomeRenderer?.UpdateDome(env);
                foreach (var e in entities) rm.TryLoadEntityModel(e, out _);
                // Drawn as they are, not fading in as newly seen entities do (#575).
                renderer.EntityRenderer!.ShowWithoutFadeIn();
                // More frames than the ring has slots, so every slot has been used and reused.
                for (int i = 0; i < FrameUploadRing.FramesInFlight + 2; i++)
                    renderer.Render(camera, env, 0f, Width, Height, entities: entities, resourceManager: rm, present: false, targetFramebuffer: framebuffer);
                Assert.True(renderer.EntityRenderer!.VisibleEntities > entities.Length / 2, "the characters are on screen");
                gd.WaitForIdle();
                var pixels = StockUiRendererTests.ReadBack(gd, color, Width, Height);
                renderer.Dispose();
                shared.Dispose();
                return pixels;
            }
            finally
            {
                gd.WaitForIdle();
                gd.Dispose();
            }
        }

        [Fact]
        public void VulkanDrawsTheSameCharactersAsDirect3D11()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var raptor = MountAppearance.FromWire(MountAppearance.StatusMount, 2, 2);
            var chocobo = MountAppearance.FromWire(MountAppearance.StatusChocobo, 0, 1);
            var entities = new WorldEntity[16];
            for (int i = 0; i < entities.Length; i++)
            {
                byte race = (byte)(1 + i % 8);
                var mount = i == 5 ? raptor : i == 10 ? chocobo : MountAppearance.None;
                entities[i] = Character(0x01000001u + (uint)i, race, mount, -11f + i * 1.5f, 9f + (i % 3) * 1.5f);
            }

            var d3d = Render(GraphicsBackend.Direct3D11, rm, entities);
            var vulkan = Render(GraphicsBackend.Vulkan, rm, entities);
            if (d3d == null || vulkan == null) return;
            if (Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP") is { Length: > 0 } dump)
            {
                Directory.CreateDirectory(dump);
                StockUiRendererTests.SavePng(Path.Combine(dump, "parity_d3d11.png"), d3d, (int)Width, (int)Height);
                StockUiRendererTests.SavePng(Path.Combine(dump, "parity_vulkan.png"), vulkan, (int)Width, (int)Height);
            }

            // The backends rasterize and filter a little differently: compare pixels, allowing small differences.
            int differing = 0;
            for (int i = 0; i < d3d.Length; i += 4)
            {
                int diff = Math.Abs(d3d[i] - vulkan[i]) + Math.Abs(d3d[i + 1] - vulkan[i + 1]) + Math.Abs(d3d[i + 2] - vulkan[i + 2]);
                if (diff > 60) differing++;
            }
            double share = differing / (double)(Width * Height);
            _out.WriteLine($"pixels differing between Direct3D 11 and Vulkan: {differing} ({share:P2})");
            Assert.True(share < 0.01, $"{share:P2} of the pixels differ between Direct3D 11 and Vulkan");
        }
    }
}

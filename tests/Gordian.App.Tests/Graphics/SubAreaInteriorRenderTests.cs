// tests/Gordian.App.Tests/Graphics/SubAreaInteriorRenderTests.cs
using System.Numerics;
using System.Runtime.InteropServices;
using Gordian.App.Graphics;
using Gordian.Core.Resources;
using Gordian.Engine.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Building interiors run their own effect generators (#428): Lower Jeuno's Merry Minstrel's Meadhouse (sub-area 462)
    /// glows at each wall lamp with its <c>ltcu</c> halo. Offscreen on D3D11; skipped off Windows or without the retail install.
    /// </summary>
    [Collection("SessionRegistry")] // holds the shared device for seconds; ViewportShellTests expects none open
    public class SubAreaInteriorRenderTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const uint Width = 320, Height = 180;
        // How long a window waits for an interior its worker task reads (a full test run took 2 s and more under load).
        private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(20);

        [Fact]
        public void Meadhouse_RunsItsLampHalos()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(rm.TryLoadZone(245, out var zone, out var textures));

            IntPtr hwnd = CreateWindowExW(0, "static", "Interior", unchecked((int)0x80000000), 0, 0, (int)Width, (int)Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devMgr = new VeldridDeviceManager();
            try
            {
                devMgr.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), Width, Height, GraphicsBackendPreference.Direct3D11, vsync: false);
                var gd = devMgr.Device;
                if (gd == null) return;
                using var renderer = new ZoneTerrainRenderer(gd);
                // As on the app's shared device (#585): the interior's CPU copy goes after its upload.
                renderer.SharedResources.ZoneModels.ReleaseCpuCopies = true;
                var fmt = gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                using var color = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1, fmt, NeoVeldrid.TextureUsage.RenderTarget));
                using var depth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1, NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                using var fb = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(depth, color));
                var env = ZoneEnvironmentSettings.CreateDay();
                env.SetTimeOfDay(20f);
                var camera = new ViewportCamera { FarClip = 5000f, AspectRatio = (float)Width / Height };
                renderer.LoadZone(zone!, textures!);
                renderer.SubAreaOverride = [462];
                // The interior is read on a worker task: wait by time, not frames, so a busy machine (a full test run
                // beside other work) still sees it come in.
                var waited = System.Diagnostics.Stopwatch.StartNew();
                for (int frame = 0; (frame < 300 || waited.Elapsed < LoadTimeout) && renderer.InteriorEffectParticleCount == 0; frame++)
                {
                    camera.SetLookAt(new Vector3(25.6f, 1.7f, -60.2f), new Vector3(23.2f, 2.0f, -65.5f));
                    renderer.Render(camera, env, 0.016f, Width, Height, null, rm, present: false, targetFramebuffer: fb);
                    if (renderer.InteriorsDrawn == 0) Thread.Sleep(20);
                }
                Assert.Equal(1, renderer.InteriorsDrawn);
                Assert.True(renderer.InteriorEffectParticleCount >= 3, "a halo at each of the three wall lamps");

                // #585: one GPU copy, its CPU copy released; a second window draws it on its first frame without an upload.
                var models = renderer.SharedResources.ZoneModels;
                Assert.Equal(1, models.Uploads);
                Assert.True(rm.TryLoadSubAreaInterior(462, out var meadhouse, out _));
                Assert.True(meadhouse.IsRenderDataReleased);
                using (var second = new ZoneTerrainRenderer(renderer.SharedResources, gd.SwapchainFramebuffer.OutputDescription))
                {
                    second.LoadZone(zone!, textures!);
                    second.SubAreaOverride = [462];
                    waited.Restart();
                    while (waited.Elapsed < LoadTimeout && second.InteriorsDrawn == 0)
                    {
                        second.Render(camera, env, 0.016f, Width, Height, null, rm, present: false, targetFramebuffer: fb);
                        if (second.InteriorsDrawn == 0) Thread.Sleep(20);
                    }
                    Assert.Equal(1, second.InteriorsDrawn);
                    Assert.Equal(1, models.Uploads);
                }

                // Purged (the zone left every character): the GPU copy goes once no window holds it, and the next
                // window to show the interior reads it again from its DAT.
                renderer.LoadZone(null);
                Assert.Equal(1, models.Purge([245], [462]));
                renderer.LoadZone(zone!, textures!);
                renderer.SubAreaOverride = [462];
                waited.Restart();
                for (int frame = 0; waited.Elapsed < LoadTimeout && (frame == 0 || renderer.InteriorsDrawn == 0); frame++)
                {
                    renderer.Render(camera, env, 0.016f, Width, Height, null, rm, present: false, targetFramebuffer: fb);
                    if (renderer.InteriorsDrawn == 0) Thread.Sleep(20);
                }
                Assert.Equal(1, renderer.InteriorsDrawn);
                Assert.Equal(2, models.Uploads);
                Assert.True(rm.TryLoadSubAreaInterior(462, out var reread, out _));
                Assert.NotSame(meadhouse, reread);
            }
            finally
            {
                devMgr.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);
    }
}

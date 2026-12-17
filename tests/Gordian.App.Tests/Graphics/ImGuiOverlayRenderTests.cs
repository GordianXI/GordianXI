// tests/Gordian.App.Tests/Graphics/ImGuiOverlayRenderTests.cs
using System;
using System.IO;
using System.Runtime.InteropServices;
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The Tier 3 ImGui layer drawn offscreen on D3D11 (#30): the performance overlay in the top-right corner over a
    /// green clear, and the D3D11 GPU pass timer. Skipped off Windows or without a device; set GORDIAN_UI_DUMP to a
    /// folder to save the frames as PNG.
    /// </summary>
    [Collection("ImGuiOverlayRegistry")]
    public class ImGuiOverlayRenderTests
    {
        internal const uint Width = 800, Height = 600;

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y,
            int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        internal sealed class Target : IDisposable
        {
            private readonly IntPtr _hwnd;
            private readonly VeldridDeviceManager _devices;
            public readonly NeoVeldrid.GraphicsDevice Device;
            public readonly NeoVeldrid.Texture Color;
            private readonly NeoVeldrid.Texture _depth;
            public readonly NeoVeldrid.Framebuffer Framebuffer;
            private readonly NeoVeldrid.CommandList _cl;

            private Target(IntPtr hwnd, VeldridDeviceManager devices, NeoVeldrid.GraphicsDevice gd)
            {
                _hwnd = hwnd;
                _devices = devices;
                Device = gd;
                var format = gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                Color = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1, format,
                    NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                _depth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1,
                    NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                Framebuffer = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(_depth, Color));
                _cl = gd.ResourceFactory.CreateCommandList();
            }

            public static Target? TryCreate()
            {
                if (!OperatingSystem.IsWindows()) return null;
                IntPtr hwnd = CreateWindowExW(0, "static", "ImGuiOverlayTest", unchecked((int)0x80000000), 0, 0, (int)Width, (int)Height,
                    IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                var devices = new VeldridDeviceManager();
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), Width, Height, GraphicsBackendPreference.Direct3D11, vsync: false);
                if (devices.Device is not { } gd)
                {
                    devices.Dispose();
                    DestroyWindow(hwnd);
                    return null;
                }
                return new Target(hwnd, devices, gd);
            }

            public void Clear()
            {
                _cl.Begin();
                _cl.SetFramebuffer(Framebuffer);
                _cl.ClearColorTarget(0, new NeoVeldrid.RgbaFloat(0.16f, 0.24f, 0.16f, 1.0f));
                _cl.ClearDepthStencil(1f);
                _cl.End();
                Device.SubmitCommands(_cl);
            }

            public void Dispose()
            {
                _cl.Dispose();
                Framebuffer.Dispose();
                _depth.Dispose();
                Color.Dispose();
                _devices.Dispose();
                DestroyWindow(_hwnd);
            }
        }

        private static PerformanceOverlayInfo Info(PerformanceOverlayMode mode, ViewportPerformanceStats stats) =>
            new(mode, stats, "Direct3D11", "Test GPU", Width, Height, Vsync: true, Paced: false);

        private static ViewportPerformanceStats SampleStats()
        {
            var stats = new ViewportPerformanceStats { SceneDrawCalls = 1234, VisibleMeshes = 800, CulledMeshes = 300, StockUiDrawCalls = 40, StockUiQuads = 512 };
            for (int i = 0; i < ViewportPerformanceStats.Capacity; i++) stats.RecordFrame(i % 30 == 0 ? 33f : 16.6f);
            stats.RecordCpuPass(ViewportPass.Scene, 3.2f);
            stats.RecordCpuPass(ViewportPass.StockUi, 0.4f);
            stats.RecordCpuPass(ViewportPass.Overlay, 0.2f);
            stats.RecordCpuFrame(4.1f);
            stats.SampleMemory(System.Diagnostics.Stopwatch.GetTimestamp());
            return stats;
        }

        private static bool AnyLight(byte[] rgba, int x0, int y0, int x1, int y1)
        {
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    int o = (int)(y * Width + x) * 4;
                    if (rgba[o] > 200 && rgba[o + 1] > 200 && rgba[o + 2] > 200) return true;
                }
            }
            return false;
        }

        private static void Dump(string name, byte[] rgba)
        {
            string? dir = Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP");
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            StockUiRendererTests.SavePng(Path.Combine(dir, name), rgba, (int)Width, (int)Height);
        }

        [Fact]
        public void PerformanceOverlay_DrawsInTheTopRightCorner()
        {
            using var target = Target.TryCreate();
            if (target == null) return;
            using var layer = new ImGuiOverlayLayer(target.Device, target.Framebuffer.OutputDescription);
            var stats = SampleStats();

            // The first frame builds and uploads the font atlas (the 1.92 texture requests); draw a few like the viewport does.
            byte[] fps = Array.Empty<byte>();
            for (int frame = 0; frame < 3; frame++)
            {
                target.Clear();
                layer.Render(target.Framebuffer, 1 / 60f, Info(PerformanceOverlayMode.Fps, stats), PerformanceOverlay.Draw);
            }
            fps = StockUiRendererTests.ReadBack(target.Device, target.Color, Width, Height);
            Dump("perf_overlay_fps.png", fps);
            Assert.True(layer.LastDrawCalls > 0);
            Assert.True(AnyLight(fps, (int)Width - 200, 0, (int)Width, 40), "the FPS line is drawn top right");
            Assert.False(AnyLight(fps, 0, 0, (int)Width - 220, (int)Height), "nothing elsewhere");

            for (int frame = 0; frame < 3; frame++)
            {
                target.Clear();
                layer.Render(target.Framebuffer, 1 / 60f, Info(PerformanceOverlayMode.Detailed, stats), PerformanceOverlay.Draw);
            }
            var detailed = StockUiRendererTests.ReadBack(target.Device, target.Color, Width, Height);
            Dump("perf_overlay_detailed.png", detailed);
            Assert.True(AnyLight(detailed, (int)Width - 340, 150, (int)Width, 300), "the detailed panel reaches down the right side");
            Assert.False(AnyLight(detailed, 0, 0, 300, (int)Height));

            target.Clear();
            layer.Render(target.Framebuffer, 1 / 60f, Info(PerformanceOverlayMode.Hidden, stats), PerformanceOverlay.Draw);
            var hidden = StockUiRendererTests.ReadBack(target.Device, target.Color, Width, Height);
            Assert.False(AnyLight(hidden, 0, 0, (int)Width, (int)Height), "hidden draws nothing");
        }

        /// <summary>
        /// #696: at the display's scale (2 on Retina) the overlay's text and panel are drawn twice the size, about four times
        /// the pixels, and back at 1 they are the size they were.
        /// </summary>
        [Fact]
        public void PerformanceOverlay_ScalesWithTheDisplay()
        {
            using var target = Target.TryCreate();
            if (target == null) return;
            using var layer = new ImGuiOverlayLayer(target.Device, target.Framebuffer.OutputDescription);
            var stats = SampleStats();

            int LitPixels(float scale)
            {
                layer.UiScale = scale;
                for (int frame = 0; frame < 3; frame++)
                {
                    target.Clear();
                    layer.Render(target.Framebuffer, 1 / 60f, Info(PerformanceOverlayMode.Fps, stats), PerformanceOverlay.Draw);
                }
                var rgba = StockUiRendererTests.ReadBack(target.Device, target.Color, Width, Height);
                Dump($"perf_overlay_fps_x{scale:0.#}.png", rgba);
                int lit = 0;
                for (int i = 0; i < rgba.Length; i += 4)
                {
                    if (rgba[i] > 200 && rgba[i + 1] > 200 && rgba[i + 2] > 200) lit++;
                }
                return lit;
            }

            int one = LitPixels(1f);
            int two = LitPixels(2f);
            int again = LitPixels(1f);
            Assert.True(one > 0);
            Assert.True(two > one * 5 / 2, $"lit pixels at 2x {two}, at 1x {one}");
            Assert.InRange(again, one * 9 / 10, one * 11 / 10);
        }

        [Fact]
        public void D3D11PassTimer_ReportsPassTimes()
        {
            using var target = Target.TryCreate();
            if (target == null) return;
            using var timer = GpuPassTimer.Create(target.Device);
            Assert.True(timer.IsSupported, timer.Description);

            Span<float> passes = stackalloc float[GpuPassTimer.PassCount];
            Assert.False(timer.TryReadLatest(passes));
            bool software = target.Device.DeviceName.Contains("Basic Render", StringComparison.OrdinalIgnoreCase);
            // The stamps are the GPU's clock, so a pass also counts the time the GPU spends on other processes between its
            // marks (2.1 s seen on Vulkan, #1184): no fixed ceiling holds (#1361). WaitForIdle does nothing on D3D11, so a
            // single frame cannot be timed on the CPU either, but every stamp read back was made since this point.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // The timer reads results without waiting, so frames are drawn until one's are in: with other processes keeping
            // the GPU busy that took longer than 100 unpaced frames (#1361). A software adapter (WARP, as on the CI
            // runners) can report every frame as disjoint; it gets 100 frames, then the test has nothing to check.
            bool read = false;
            for (int frame = 0; !read && (software ? frame < 100 : clock.Elapsed < TimeSpan.FromSeconds(60)); frame++)
            {
                timer.BeginFrame();
                target.Clear();
                timer.EndPass(ViewportPass.Scene);
                target.Clear();
                timer.EndPass(ViewportPass.StockUi);
                timer.EndPass(ViewportPass.Overlay);
                timer.EndFrame();
                // The viewport presents after each frame, which flushes the queries to the GPU (they are read without flushing).
                target.Device.SwapBuffers();
                if (frame >= 4) System.Threading.Thread.Sleep(5);
                read = timer.TryReadLatest(passes);
            }
            double elapsedMs = clock.Elapsed.TotalMilliseconds;
            if (!read && software) return;
            Assert.True(read, $"no pass times from '{target.Device.DeviceName}' in {elapsedMs:0} ms");
            float total = 0;
            foreach (float ms in passes)
            {
                Assert.True(ms >= 0, $"a negative pass time: {ms} ms");
                total += ms;
            }
            // 1 ms and 1 % for the two clocks' rounding and drift.
            Assert.True(total <= elapsedMs * 1.01 + 1,
                $"passes {string.Join(" + ", passes.ToArray())} ms add up to more than the {elapsedMs:0.###} ms since the first frame began");
        }
    }
}

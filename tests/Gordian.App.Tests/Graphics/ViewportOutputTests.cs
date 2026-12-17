// tests/Gordian.App.Tests/Graphics/ViewportOutputTests.cs
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Gordian.App.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Events;
using Gordian.Engine.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// A swapchain that comes back in another format (#796: <c>B8G8R8A8_SRGB</c> instead of <c>B8G8R8A8_UNORM</c>, seen once
    /// under gamescope) must not stop the viewport: every renderer keeps drawing with the pipelines it has, and the window
    /// shows the same colours. The window is played by framebuffers of each format, so no game data or window is needed;
    /// <see cref="VulkanSwapchain_RecreatedAsSrgb_StillDrawsAndPresents"/> re-creates a real one. Skipped without the backend.
    /// </summary>
    [Collection("ImGuiOverlayRegistry")] // ImGui has one current context per process: never draw it beside another ImGui test
    public class ViewportOutputTests
    {
        private const uint Width = 320, Height = 200;
        private const PixelFormat Unorm = PixelFormat.B8_G8_R8_A8_UNorm, Srgb = PixelFormat.B8_G8_R8_A8_UNorm_SRgb;

        private readonly ITestOutputHelper _out;
        public ViewportOutputTests(ITestOutputHelper o) => _out = o;

        public static IEnumerable<object[]> Backends() => FrameUploadRingTests.Backends();

        private sealed class Window : IDisposable
        {
            public readonly Texture Color;
            private readonly Texture _depth;
            public readonly Framebuffer Framebuffer;

            public Window(GraphicsDevice gd, PixelFormat format, uint width = Width, uint height = Height)
            {
                Color = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, format, TextureUsage.RenderTarget | TextureUsage.Sampled));
                _depth = gd.ResourceFactory.CreateTexture(TextureDescription.Texture2D(width, height, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
                Framebuffer = gd.ResourceFactory.CreateFramebuffer(new FramebufferDescription(_depth, Color));
            }

            public void Dispose()
            {
                Framebuffer.Dispose();
                _depth.Dispose();
                Color.Dispose();
            }
        }

        /// <summary>The renderers a viewport window draws with, each built once as the viewport builds it.</summary>
        private sealed class Renderers : IDisposable
        {
            private readonly GraphicsDevice _gd;
            private readonly GpuSharedResources _shared;
            private readonly StockUiRenderer _stockUi;
            private readonly ImGuiOverlayLayer _overlay;
            private readonly UiResourceLibrary _library = new();
            private readonly ViewportCamera _camera = new() { FarClip = 5000f };
            private readonly ZoneEnvironmentSettings _env = ZoneEnvironmentSettings.CreateDay();
            private readonly ViewportPerformanceStats _stats = new();
            private readonly EventPresentation _cutscene = new();
            public readonly ZoneTerrainRenderer Scene;

            public Renderers(GraphicsDevice gd, OutputDescription outputs)
            {
                _gd = gd;
                _shared = new GpuSharedResources(gd);
                Scene = new ZoneTerrainRenderer(_shared, outputs) { EnableWeatherClouds = false, EnableZoneEffects = false };
                _stockUi = new StockUiRenderer(gd, outputs);
                _overlay = new ImGuiOverlayLayer(gd, outputs);
                _cutscene.SetCameraHeld(true);
                _camera.Update(new System.Numerics.Vector3(0, 10, 0), 15f, 180f, 6f, (float)Width / Height);
            }

            /// <summary>Scene, stock UI (the lobby frame's renderer too) and ImGui overlay, as one viewport frame.</summary>
            public void Frame(Framebuffer target, bool cutscene = false)
            {
                Scene.EventPresentation = cutscene ? _cutscene : null;
                Scene.Render(_camera, _env, 0f, target.Width, target.Height, present: false, targetFramebuffer: target);
                _stockUi.Begin(_library);
                _stockUi.FillRect(20, 20, 100, 60, new UiColor(0x40, 0x20, 0x60, 0x40)); // half transparent: blending shows too
                _stockUi.End(target, target.Width, target.Height);
                _overlay.Render(target, 1 / 60f, new PerformanceOverlayInfo(PerformanceOverlayMode.Fps, _stats, "Test", "Test", target.Width, target.Height, Vsync: true, Paced: false), PerformanceOverlay.Draw);
            }

            /// <summary>Every renderer drew in the last frame (the overlay's first frame only builds its font).</summary>
            public void AssertAllDrew()
            {
                Assert.True(Scene.DrawCalls > 0, "scene");
                Assert.True(_stockUi.LastDrawCalls > 0, "stock UI");
                Assert.True(_overlay.LastDrawCalls > 0, "overlay");
            }

            public void Dispose()
            {
                _gd.WaitForIdle();
                _overlay.Dispose();
                _stockUi.Dispose();
                Scene.Dispose();
                _shared.Dispose();
            }
        }

        private static void Run(GraphicsBackend backend, Action<GraphicsDevice> test)
        {
            using var gd = FrameUploadRingTests.TryCreateDevice(backend);
            if (gd == null) Assert.Skip($"no {backend} device here");
            try { test(gd); }
            finally { gd.WaitForIdle(); }
        }

        // ReadBack leaves an SRGB texture's BGRA order; both sides go through this, so compare like with like.
        private static byte[] Pixels(GraphicsDevice gd, Texture color)
        {
            var pixels = StockUiRendererTests.ReadBack(gd, color, color.Width, color.Height);
            if (color.Format == Srgb) for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            return pixels;
        }

        private static int LargestDifference(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            int largest = 0;
            for (int i = 0; i < a.Length; i++) if (i % 4 != 3) largest = Math.Max(largest, Math.Abs(a[i] - b[i]));
            return largest;
        }

        private static int Colors(byte[] rgba)
        {
            var colors = new HashSet<int>();
            for (int i = 0; i < rgba.Length; i += 4) colors.Add(rgba[i] | rgba[i + 1] << 8 | rgba[i + 2] << 16);
            return colors.Count;
        }

        /// <summary>The failure itself: pipelines built for UNORM cannot draw into an SRGB framebuffer.</summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void DrawingStraightIntoTheChangedSwapchain_Fails(GraphicsBackend backend) => Run(backend, gd =>
        {
            using var unorm = new Window(gd, Unorm);
            using var srgb = new Window(gd, Srgb);
            using var renderers = new Renderers(gd, unorm.Framebuffer.OutputDescription);
            renderers.Frame(unorm.Framebuffer);
            var error = Assert.ThrowsAny<NeoVeldridException>(() => renderers.Frame(srgb.Framebuffer));
            Assert.Contains("OutputDescription", error.Message);
        });

        /// <summary>
        /// The swapchain goes UNORM, SRGB, SRGB at another size, RGBA and back: every renderer (with the render scale, the
        /// sharpening and a cutscene's post-process too) draws on, and each window shows the picture the UNORM one showed.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void FormatChange_EveryRendererDrawsOn_WithTheSameColours(GraphicsBackend backend) => Run(backend, gd =>
        {
            using var unorm = new Window(gd, Unorm);
            using var srgb = new Window(gd, Srgb);
            using var larger = new Window(gd, Srgb, Width * 2, Height * 2);
            using var rgba = new Window(gd, PixelFormat.R8_G8_B8_A8_UNorm);
            using var output = new ViewportOutput(gd, unorm.Framebuffer);
            using var renderers = new Renderers(gd, output.Outputs);

            byte[] Show(Window window, bool cutscene = false)
            {
                // A few frames: the overlay's font upload, and every slot of the upload ring.
                for (int i = 0; i < FrameUploadRing.FramesInFlight + 2; i++)
                {
                    var target = output.TargetFor(window.Framebuffer);
                    Assert.Same(target, output.TargetFor(window.Framebuffer));
                    Assert.Equal(output.Outputs, target.OutputDescription);
                    renderers.Frame(target, cutscene);
                    output.Resolve(window.Framebuffer);
                }
                renderers.AssertAllDrew();
                return Pixels(gd, window.Color);
            }

            var direct = Show(unorm);
            Assert.False(output.IsIndirect);
            Assert.True(Colors(direct) > 20, "the scene is drawn, not one colour");

            var converted = Show(srgb);
            Assert.True(output.IsIndirect);
            int difference = LargestDifference(direct, converted);
            _out.WriteLine($"{backend}: largest channel difference UNORM / SRGB window {difference}");
            Assert.InRange(difference, 0, 1);

            Show(larger);
            Assert.InRange(LargestDifference(direct, Show(rgba)), 0, 1);

            var back = Show(unorm);
            Assert.False(output.IsIndirect);
            Assert.InRange(LargestDifference(direct, back), 0, 1);

            // The pipelines made later, on first use, are built for the same outputs.
            Show(srgb);
            renderers.Scene.RenderScale = 1.5f;
            renderers.Scene.Sharpness = 0.5f;
            var scaledSrgb = Show(srgb);
            var scaled = Show(unorm);
            Assert.InRange(LargestDifference(scaled, scaledSrgb), 0, 1);
            Show(srgb, cutscene: true);
            Show(unorm, cutscene: true);
        });

        /// <summary>A window that is SRGB from the start draws in UNORM, so its colours are not encoded twice.</summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void SrgbFromTheStart_DrawsInUnorm_AndShowsTheColourDrawn(GraphicsBackend backend) => Run(backend, gd =>
        {
            using var window = new Window(gd, Srgb);
            using var output = new ViewportOutput(gd, window.Framebuffer);
            Assert.Equal(Unorm, output.Outputs.ColorAttachments[0].Format);
            using var cl = gd.ResourceFactory.CreateCommandList();
            foreach (int level in (int[])[0, 1, 5, 10, 11, 64, 128, 200, 254, 255])
            {
                cl.Begin();
                cl.SetFramebuffer(output.TargetFor(window.Framebuffer));
                cl.ClearColorTarget(0, new RgbaFloat(level / 255f, 0.5f, 0f, 1f));
                cl.End();
                gd.SubmitCommands(cl);
                output.Resolve(window.Framebuffer);
                Assert.InRange(Pixels(gd, window.Color)[0], level - 1, level + 1);
            }
        });

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y,
            int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        /// <summary>
        /// A real Vulkan swapchain re-created as SRGB, as NeoVeldrid does when the surface stops offering UNORM (forced by its
        /// private format choice): the frames still draw and present, and the formats the viewport sees do not change.
        /// </summary>
        [Fact]
        public void VulkanSwapchain_RecreatedAsSrgb_StillDrawsAndPresents()
        {
            if (!OperatingSystem.IsWindows()) Assert.Skip("needs a Win32 window");
            using (var probe = FrameUploadRingTests.TryCreateDevice(GraphicsBackend.Vulkan))
                if (probe == null) Assert.Skip("no Vulkan device here");
            IntPtr hwnd = CreateWindowExW(0, "static", "ViewportOutputTest", unchecked((int)0x80000000), 0, 0, (int)Width, (int)Height,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            try
            {
                using var devices = new VeldridDeviceManager();
                devices.Initialize(SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), Width, Height, GraphicsBackendPreference.Vulkan, vsync: false);
                var gd = devices.Device!;
                if (gd.BackendType != GraphicsBackend.Vulkan) Assert.Skip("Vulkan cannot present here");
                var swapchain = devices.Swapchain!;
                var outputs = devices.Framebuffer!.OutputDescription;
                using var renderers = new Renderers(gd, outputs);

                void Frames()
                {
                    for (int i = 0; i < 5; i++)
                    {
                        Assert.Equal(outputs, devices.Framebuffer!.OutputDescription);
                        renderers.Frame(devices.Framebuffer!);
                        devices.Present();
                    }
                    renderers.AssertAllDrew();
                }

                void Recreate(bool srgb)
                {
                    var choice = swapchain.GetType().GetField("_colorSrgb", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.NotNull(choice);
                    choice.SetValue(swapchain, srgb);
                    swapchain.Resize(Width, Height);
                }

                Frames();
                try { Recreate(srgb: true); }
                catch (NeoVeldridException) { Assert.Skip("the surface has no SRGB format"); }
                Assert.NotEqual(outputs, swapchain.Framebuffer.OutputDescription);
                Frames();
                Recreate(srgb: false);
                Assert.Equal(outputs, swapchain.Framebuffer.OutputDescription);
                Frames();
                gd.WaitForIdle();
            }
            finally
            {
                DestroyWindow(hwnd);
            }
        }
    }
}

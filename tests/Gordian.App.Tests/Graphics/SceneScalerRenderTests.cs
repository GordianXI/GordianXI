// tests/Gordian.App.Tests/Graphics/SceneScalerRenderTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Engine.Events;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The Simple render scale (#410) drawn offscreen over Bibiki Bay on Direct3D 11 and Vulkan: each scale shows the same
    /// view as Native (only sharpness and edges differ), leaves the scene's depth in the window's depth buffer for the name
    /// plates, chains with the cutscene post-process, and follows scale changes. Set GORDIAN_SCALE_DUMP to a folder to save
    /// the frames as PNG for comparing the filters by eye. Skipped off Windows or without the game install.
    /// </summary>
    public class SceneScalerRenderTests
    {
        private static string GameDirectory => KonschtatBenchScene.GameDirectory;
        private const int Width = 960, Height = 540;
        private readonly ITestOutputHelper _out;
        public SceneScalerRenderTests(ITestOutputHelper o) => _out = o;

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int X, int Y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        static extern bool DestroyWindow(IntPtr hWnd);

        private sealed class Harness : IDisposable
        {
            private readonly IntPtr _hwnd;
            private readonly VeldridDeviceManager _devMgr;
            private readonly GraphicsDevice _gd;
            private readonly Framebuffer _fb;
            private readonly Texture _color, _depth, _staging, _depthStaging;
            private readonly CommandList _cl;
            private readonly Gordian.Core.Resources.ResourceManager _rm;
            private readonly Gordian.Engine.Graphics.ZoneEnvironmentSettings _env;
            private readonly bool _bgra;
            public readonly ZoneTerrainRenderer Renderer;
            public readonly Gordian.Engine.Graphics.ViewportCamera Camera = new() { FarClip = 5000f };
            public readonly EventPresentation Presentation;
            public GraphicsBackend Backend => _gd.BackendType;
            public double Now;

            public Harness(GraphicsBackendPreference backend, Gordian.Core.Resources.ResourceManager rm, Gordian.Core.Resources.Models.ZoneGeometry zone,
                Dictionary<string, Gordian.Core.Resources.Graphics.DecodedTexture> textures)
            {
                _rm = rm;
                _hwnd = CreateWindowExW(0, "static", "Test", unchecked((int)0x80000000), 0, 0, Width, Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                _devMgr = new VeldridDeviceManager();
                _devMgr.Initialize(SwapchainSource.CreateWin32(_hwnd, IntPtr.Zero), Width, Height, backend, vsync: false);
                _gd = _devMgr.Device!;
                // A still picture: no drifting clouds or rolling surf between the frames compared.
                Renderer = new ZoneTerrainRenderer(_gd) { EnableWeatherClouds = false, EnableZoneEffects = false };
                Renderer.LoadZone(zone, textures);
                _env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                _env.DrawDistanceMultiplier = 2.0f;
                _env.WeatherId = "fine";
                Renderer.SkyDomeRenderer?.UpdateDome(_env);
                var format = _gd.SwapchainFramebuffer.ColorTargets[0].Target.Format;
                _bgra = format == PixelFormat.B8_G8_R8_A8_UNorm;
                var factory = _gd.ResourceFactory;
                _color = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, format, TextureUsage.RenderTarget | TextureUsage.Sampled));
                _depth = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
                _fb = factory.CreateFramebuffer(new FramebufferDescription(_depth, _color));
                _staging = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, format, TextureUsage.Staging));
                _depthStaging = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R32_Float, TextureUsage.Staging));
                _cl = factory.CreateCommandList();
                Presentation = new EventPresentation { Clock = () => Now };
                Renderer.EventPresentation = Presentation;
                Look(180f);
            }

            public void Look(float yaw) => Camera.Update(new Vector3(0, 10, 0), 15.0f, yaw, 6.0f, (float)Width / Height);

            public void Run(int frames)
            {
                for (int i = 0; i < frames; i++)
                {
                    Now += 1 / 60.0;
                    Renderer.Render(Camera, _env, 1 / 60f, Width, Height, entities: Array.Empty<Gordian.Core.World.WorldEntity>(),
                        resourceManager: _rm, present: false, targetFramebuffer: _fb);
                }
            }

            /// <summary>The target's pixels as RGBA.</summary>
            public byte[] Capture()
            {
                _cl.Begin(); _cl.CopyTexture(_color, _staging); _cl.End(); _gd.SubmitCommands(_cl); _gd.WaitForIdle();
                var map = _gd.Map(_staging, MapMode.Read);
                var pixels = new byte[Width * Height * 4];
                for (int y = 0; y < Height; y++) System.Runtime.InteropServices.Marshal.Copy(map.Data + (int)(y * map.RowPitch), pixels, y * Width * 4, Width * 4);
                _gd.Unmap(_staging);
                if (_bgra) for (int i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
                return pixels;
            }

            /// <summary>The target's depth buffer (what the name plates test against).</summary>
            public float[] CaptureDepth()
            {
                _cl.Begin(); _cl.CopyTexture(_depth, _depthStaging); _cl.End(); _gd.SubmitCommands(_cl); _gd.WaitForIdle();
                var map = _gd.Map(_depthStaging, MapMode.Read);
                var depth = new float[Width * Height];
                for (int y = 0; y < Height; y++) System.Runtime.InteropServices.Marshal.Copy(map.Data + (int)(y * map.RowPitch), depth, y * Width, Width);
                _gd.Unmap(_depthStaging);
                return depth;
            }

            /// <summary>Clears the target's colour and depth, so a pass that writes neither cannot pass on the last frame's.</summary>
            public void ClearTarget()
            {
                _cl.Begin(); _cl.SetFramebuffer(_fb); _cl.ClearColorTarget(0, RgbaFloat.Black); _cl.ClearDepthStencil(1f); _cl.End();
                _gd.SubmitCommands(_cl); _gd.WaitForIdle();
            }

            public void Dispose()
            {
                Renderer.Dispose();
                _cl.Dispose(); _fb.Dispose(); _color.Dispose(); _depth.Dispose(); _staging.Dispose(); _depthStaging.Dispose();
                _devMgr.Dispose();
                DestroyWindow(_hwnd);
            }
        }

        public static TheoryData<GraphicsBackendPreference> Backends => new() { GraphicsBackendPreference.Direct3D11, GraphicsBackendPreference.Vulkan };

        private static Harness? Open(GraphicsBackendPreference backend)
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures)) return null;
            var h = new Harness(backend, rm, zone, textures);
            // The device manager falls back to the other backend when the asked one is missing: that is not the one under test.
            bool wanted = backend == GraphicsBackendPreference.Vulkan ? h.Backend == GraphicsBackend.Vulkan : h.Backend == GraphicsBackend.Direct3D11;
            if (wanted) return h;
            h.Dispose();
            return null;
        }

        /// <summary>Mean absolute difference per channel, 0-255.</summary>
        private static double Difference(byte[] a, byte[] b)
        {
            long sum = 0;
            for (int i = 0; i < a.Length; i += 4) sum += Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
            return sum / (a.Length / 4 * 3.0);
        }

        /// <summary>Mean absolute difference between horizontal neighbours: how sharp the picture is.</summary>
        private static double Sharpness(byte[] a)
        {
            long sum = 0;
            for (int y = 0; y < Height; y++)
                for (int x = 1; x < Width; x++)
                {
                    int i = (y * Width + x) * 4;
                    sum += Math.Abs(a[i] - a[i - 4]) + Math.Abs(a[i + 1] - a[i - 3]) + Math.Abs(a[i + 2] - a[i - 2]);
                }
            return sum / ((double)Height * (Width - 1) * 3);
        }

        private void Dump(Harness h, string name, byte[] rgba)
        {
            if (System.Environment.GetEnvironmentVariable("GORDIAN_SCALE_DUMP") is not { Length: > 0 } dir) return;
            Directory.CreateDirectory(dir);
            // Opaque, as the window shows it: Native leaves translucent water's alpha in the target, the offscreen paths 1.0,
            // and a viewer would show the first lighter over its background.
            rgba = (byte[])rgba.Clone();
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            StockUiRendererTests.SavePng(Path.Combine(dir, $"{h.Backend}_{name}.png"), rgba, Width, Height);
        }

        private (byte[] Color, float[] Depth) Frame(Harness h, float scale)
        {
            h.Renderer.RenderScale = scale;
            h.ClearTarget();
            h.Run(3);
            return (h.Capture(), h.CaptureDepth());
        }

        [Theory]
        [MemberData(nameof(Backends))]
        public void EveryScale_ShowsTheNativeView_AndLeavesItsDepthInTheTarget(GraphicsBackendPreference backend)
        {
            using var h = Open(backend);
            if (h == null) return;
            var native = Frame(h, 1.0f);
            Dump(h, "native", native.Color);
            Assert.Equal(new RenderSize(Width, Height, 1.0f), h.Renderer.LastRenderSize);
            int geometry = 0;
            foreach (float d in native.Depth) if (d < 1f) geometry++;
            Assert.True(geometry > 20000, "the view should have geometry");

            foreach (float scale in new[] { 0.5f, 0.75f, 1.25f, 1.5f, 2.0f })
            {
                var (color, depth) = Frame(h, scale);
                Dump(h, $"x{scale:0.00}", color);
                var size = h.Renderer.LastRenderSize;
                Assert.Equal((uint)Math.Round(Width * scale), size.Width);
                Assert.Equal((uint)Math.Round(Height * scale), size.Height);

                // Edges and sharpness change; the picture does not move or tint.
                double diff = Difference(native.Color, color);
                // Depth: the same surfaces at the same depths, except along silhouettes, where the scene's pixel under a
                // window pixel may be the neighbour's.
                int differ = 0, missing = 0;
                for (int i = 0; i < depth.Length; i++)
                {
                    if (MathF.Abs(depth[i] - native.Depth[i]) > 1e-3f) differ++;
                    if (native.Depth[i] < 1f && depth[i] >= 1f && Neighbours(native.Depth, i) == 0) missing++;
                }
                double differShare = differ / (double)depth.Length;
                _out.WriteLine($"{h.Backend} x{scale:0.00} ({size.Width}x{size.Height}): colour difference {diff:F2}, sharpness {Sharpness(color):F2} " +
                               $"(native {Sharpness(native.Color):F2}), depth differs at {differShare:P2}, missing inside surfaces {missing}");
                Assert.True(diff < 4.0, $"x{scale}: the scene should look like Native, mean difference {diff:F2}");
                Assert.True(differShare < 0.03, $"x{scale}: the target's depth should be the scene's, {differShare:P2} differ");
                // Below 1.0 geometry a few window pixels thin can fall between the scene's pixels (8 of 518,400 at 0.5 in
                // Bibiki Bay): the detail a smaller scene gives up, not a hole in the depth copy.
                Assert.True(missing <= depth.Length / 10000, $"x{scale}: {missing} pixels inside surfaces lost their depth");
            }
        }

        /// <summary>How many of a pixel's 8 neighbours have no geometry (depth 1): 0 inside a surface.</summary>
        private static int Neighbours(float[] depth, int i)
        {
            int x = i % Width, y = i / Width, sky = 0;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((dx | dy) == 0 || nx < 0 || ny < 0 || nx >= Width || ny >= Height) continue;
                    if (depth[ny * Width + nx] >= 1f) sky++;
                }
            return sky;
        }

        /// <summary>
        /// The Catmull-Rom upsample keeps most of Native's detail below 1.0. A single bilinear tap, offered until the
        /// 2026-12-01 in-game test, kept 0.43 of Native's 0.72 neighbour contrast at 0.5 (0.6 of it); Catmull-Rom 0.54 (0.75).
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void SharpUpsample_KeepsMostOfNativesDetail(GraphicsBackendPreference backend)
        {
            using var h = Open(backend);
            if (h == null) return;
            var native = Frame(h, 1.0f).Color;
            foreach (float scale in new[] { 0.5f, 0.75f })
            {
                var sharp = Frame(h, scale).Color;
                double ratio = Sharpness(sharp) / Sharpness(native);
                _out.WriteLine($"{h.Backend} x{scale:0.00}: sharpness native {Sharpness(native):F2}, sharp {Sharpness(sharp):F2} ({ratio:F2} of Native); " +
                               $"difference to native {Difference(native, sharp):F2}");
                Assert.True(ratio > 0.68, $"x{scale}: Catmull-Rom should keep more of Native's detail than a bilinear tap, kept {ratio:F2}");
            }
        }

        /// <summary>
        /// The Sharpness slider (#742) at Native, 0.5 and 1.5: CAS raises the scene's neighbour contrast without moving or
        /// tinting it. At Native it takes the scene offscreen (one extra draw); back at 0 the offscreen targets go and the frame
        /// is Native's exactly.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void Sharpening_RaisesNeighbourContrast_AtEveryScale_AndOffIsNative(GraphicsBackendPreference backend)
        {
            using var h = Open(backend);
            if (h == null) return;
            var native = Frame(h, 1.0f).Color;
            int nativeDraws = h.Renderer.DrawCalls;
            Assert.False(h.Renderer.HasSceneScaler);
            foreach (float scale in new[] { 1.0f, 0.5f, 1.5f })
            {
                var plain = Frame(h, scale).Color;
                h.Renderer.Sharpness = 0.5f;
                var sharp = Frame(h, scale).Color;
                Dump(h, $"x{scale:0.00}_cas50", sharp);
                if (scale == 1.0f)
                {
                    Assert.True(h.Renderer.HasSceneScaler, "sharpening at Native draws the scene offscreen");
                    Assert.Equal(nativeDraws + 1, h.Renderer.DrawCalls);
                    Assert.Equal(new RenderSize(Width, Height, 1.0f), h.Renderer.LastRenderSize);
                }
                h.Renderer.Sharpness = 0f;
                double ratio = Sharpness(sharp) / Sharpness(plain);
                double diff = Difference(plain, sharp);
                _out.WriteLine($"{h.Backend} x{scale:0.00}: sharpness {Sharpness(plain):F2} -> {Sharpness(sharp):F2} ({ratio:F2}x, native {Sharpness(native):F2}); difference {diff:F2}");
                Assert.True(ratio > 1.03, $"x{scale}: CAS should raise the neighbour contrast, {ratio:F2}x");
                Assert.True(diff < 3.0, $"x{scale}: sharpening should not move or tint the scene, mean difference {diff:F2}");
            }
            var back = Frame(h, 1.0f).Color;
            Assert.False(h.Renderer.HasSceneScaler, "with the slider at 0 Native has no offscreen target");
            Assert.Equal(nativeDraws, h.Renderer.DrawCalls);
            Assert.True(Difference(native, back) < 0.01, "at 0 the frame is Native's");
        }

        /// <summary>
        /// A cutscene draws through the post-process; scaled, the resample reads its composite (no second copy). With nothing
        /// running the composite is a pass-through, so the frame is the scaled frame without the cutscene.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void Cutscene_ChainsThePostProcessIntoTheResample(GraphicsBackendPreference backend)
        {
            using var h = Open(backend);
            if (h == null) return;
            // 1.0: the post-process alone, as before #410.
            foreach (float scale in new[] { 1.0f, 0.5f, 1.5f })
            {
                var plain = Frame(h, scale);
                h.Presentation.SetCameraHeld(true);
                var held = Frame(h, scale);
                h.Presentation.SetCameraHeld(false);
                double diff = Difference(plain.Color, held.Color);
                int depthDiffer = 0;
                for (int i = 0; i < plain.Depth.Length; i++) if (MathF.Abs(plain.Depth[i] - held.Depth[i]) > 1e-5f) depthDiffer++;
                _out.WriteLine($"{h.Backend} x{scale:0.00}: held camera vs plain {diff:F3}, depth differs at {depthDiffer}");
                Assert.True(diff < 0.5, $"x{scale}: the pass-through should not change the scaled scene, mean difference {diff:F3}");
                Assert.Equal(0, depthDiffer);
            }
        }

        [Theory]
        [MemberData(nameof(Backends))]
        public void ScaleChanges_ApplyOnTheNextFrame_AndNativeDropsTheOffscreenPass(GraphicsBackendPreference backend)
        {
            using var h = Open(backend);
            if (h == null) return;
            var native = Frame(h, 1.0f);
            int nativeDraws = h.Renderer.DrawCalls;
            Frame(h, 2.0f);
            Assert.Equal(new RenderSize(Width * 2, Height * 2, 2.0f), h.Renderer.LastRenderSize);
            Assert.Equal(nativeDraws + 1, h.Renderer.DrawCalls);
            Frame(h, 0.5f);
            Assert.Equal(new RenderSize(Width / 2, Height / 2, 0.5f), h.Renderer.LastRenderSize);
            Assert.True(h.Renderer.HasSceneScaler);
            var back = Frame(h, 1.0f);
            Assert.Equal(nativeDraws, h.Renderer.DrawCalls);
            Assert.False(h.Renderer.HasSceneScaler, "back at Native the offscreen targets are freed");
            Assert.True(Difference(native.Color, back.Color) < 0.01, "back at 1.0 the frame is Native's again");
        }

        /// <summary>
        /// The slider (#410): a different render size every frame, recorded back to back with no wait for the GPU, as the
        /// main viewport does while it is dragged. Each size replaces the scene targets while the frames before still draw
        /// into the old ones; on Vulkan disposing them then freed their memory under the GPU (an NVIDIA Xid 13 and a device
        /// reset in game). They wait for those frames instead, and are all freed once the scale settles.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void DraggingTheSlider_KeepsReplacedTargetsUntilTheGpuIsDone(GraphicsBackendPreference backend)
        {
            using var h = Open(backend);
            if (h == null) return;
            var native = Frame(h, 1.0f);
            for (int i = 0; i < 40; i++)
            {
                h.Renderer.RenderScale = RenderScale.SnapSimple(0.5f + (i % 31) * 0.05f);
                h.Run(1);
            }
            Assert.True(h.Renderer.RetiredGpuResources > 0, "the sizes replaced in the last frames wait for the GPU");
            h.Renderer.RenderScale = 1.0f;
            h.Run(FrameUploadRing.FramesInFlight + 1);
            Assert.False(h.Renderer.HasSceneScaler);
            Assert.Equal(0, h.Renderer.RetiredGpuResources);
            var back = Frame(h, 1.0f);
            Assert.True(Difference(native.Color, back.Color) < 0.01, "the device survives the sweep and draws Native's frame");
        }
    }
}

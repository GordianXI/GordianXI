// tests/Gordian.App.Tests/Graphics/RenderScaleBenchmarkTests.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Frame cost by render scale (#410) on Direct3D 11 and Vulkan: the #618 benchmark frame (Konschtat Highlands, 30
    /// characters) for a 2560 x 1440 and a 3840 x 2160 window at each scale. Two ways per scale: <c>scene</c> draws the scene
    /// straight into a target of the render size (what the scene alone costs at that size: the best a scale can do), and
    /// <c>simple</c> draws through the Simple render scale into a window-size target (the scene, the resample and the depth
    /// copy). Their difference is the resample's cost. Reports the render thread's CPU time per frame, the wall time per frame
    /// with the GPU kept busy, and the GPU time of the whole frame from timestamp queries (on D3D11 it includes the driver's
    /// replay of the deferred command list, docs/rendering/viewport-and-terrain.md). Opt-in: GORDIAN_BENCH_SCALE=1 (Release
    /// build recommended); GORDIAN_BENCH_FRAMES sets the frames per run (default 300), GORDIAN_BENCH_ONLY=Vulkan|Direct3D11
    /// one backend, GORDIAN_BENCH_OUT a CSV file to append the rows to. Skipped without the game install.
    /// <para>
    /// <see cref="SweepSharpening"/> (opt-in: GORDIAN_BENCH_SHARPEN=1) times the Sharpness slider (#742) the same way: per
    /// window and scale (0.5, 1.0, 1.5) the frame into a window-size target with the slider off (<c>off</c>) and at 0.5
    /// (<c>cas</c>); their difference is CAS's cost (at Native the offscreen copy plus CAS).
    /// </para>
    /// </summary>
    public class RenderScaleBenchmarkTests
    {
        private static readonly (uint W, uint H)[] Windows = { (2560, 1440), (3840, 2160) };
        private static readonly float[] Scales = { 0.5f, 0.75f, 1.0f, 1.25f, 1.5f, 2.0f };
        private static readonly int Frames = int.TryParse(System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_FRAMES"), out int f) && f > 0 ? f : 300;
        private readonly ITestOutputHelper _out;
        public RenderScaleBenchmarkTests(ITestOutputHelper o) => _out = o;

        [Fact]
        public void SweepRenderScales()
        {
            if (System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_SCALE") != "1" || !OperatingSystem.IsWindows() || !Directory.Exists(KonschtatBenchScene.GameDirectory)) return;
            var backends = Enum.TryParse<GraphicsBackend>(System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_ONLY"), out var only)
                ? new[] { only } : new[] { GraphicsBackend.Direct3D11, GraphicsBackend.Vulkan };
            string? csv = System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_OUT");
            if (csv != null && !File.Exists(csv)) File.WriteAllText(csv, "backend,gpu,window,mode,scale,render,cpu_ms,wall_ms,gpu_ms,gpu_p95_ms\n");
            foreach (var backend in backends)
            {
                foreach (var row in Run(backend))
                {
                    _out.WriteLine(row.ToString());
                    if (csv != null) File.AppendAllText(csv, row.Csv() + "\n");
                }
            }
        }

        private readonly record struct Row(GraphicsBackend Backend, string Gpu, uint WindowW, uint WindowH, string Mode, float Scale, uint RenderW, uint RenderH,
            double CpuMs, double WallMs, double GpuMs, double GpuP95Ms)
        {
            public override string ToString() =>
                $"{Backend,-10} {WindowW}x{WindowH} {Mode,-6} x{Scale:0.00} -> {RenderW,4}x{RenderH,-4}: CPU {CpuMs,5:F2} ms, wall {WallMs,5:F2} ms ({1000 / WallMs,4:F0} fps), GPU {GpuMs,5:F2} ms (p95 {GpuP95Ms:F2})";

            public string Csv() => string.Join(',', Backend, Gpu.Replace(',', ' '), $"{WindowW}x{WindowH}", Mode, Scale.ToString("0.00", CultureInfo.InvariantCulture),
                $"{RenderW}x{RenderH}", F(CpuMs), F(WallMs), F(GpuMs), F(GpuP95Ms));

            private static string F(double v) => v.ToString("F3", CultureInfo.InvariantCulture);
        }

        [Fact]
        public void SweepSharpening()
        {
            if (System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_SHARPEN") != "1" || !OperatingSystem.IsWindows() || !Directory.Exists(KonschtatBenchScene.GameDirectory)) return;
            var backends = Enum.TryParse<GraphicsBackend>(System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_ONLY"), out var only)
                ? new[] { only } : new[] { GraphicsBackend.Direct3D11, GraphicsBackend.Vulkan };
            string? csv = System.Environment.GetEnvironmentVariable("GORDIAN_BENCH_OUT");
            if (csv != null && !File.Exists(csv)) File.WriteAllText(csv, "backend,gpu,window,mode,scale,render,cpu_ms,wall_ms,gpu_ms,gpu_p95_ms\n");
            foreach (var backend in backends)
            {
                foreach (var row in Run(backend, sharpening: true))
                {
                    _out.WriteLine(row.ToString());
                    if (csv != null) File.AppendAllText(csv, row.Csv() + "\n");
                }
            }
        }

        private List<Row> Run(GraphicsBackend backend, bool sharpening = false)
        {
            var rows = new List<Row>();
            var options = SharedGraphicsDevice.CreateOptions(debug: false, vsync: false);
            GraphicsDevice gd;
            try
            {
                gd = backend == GraphicsBackend.Vulkan ? GraphicsDevice.CreateVulkan(options) : GraphicsDevice.CreateD3D11(options);
            }
            catch
            {
                _out.WriteLine($"{backend}: not available");
                return rows;
            }
            try
            {
                var factory = gd.ResourceFactory;
                var (w0, h0) = Windows[0];
                using var probe = new Target(factory, w0, h0);
                using var scene = KonschtatBenchScene.Create(gd, probe.Framebuffer.OutputDescription, extended: false, (float)w0 / h0);
                if (scene == null) return rows;
                using var timer = GpuPassTimer.Create(gd);
                scene.Renderer.BeforeSubmit = () => timer.BeginPass(ViewportPass.Scene);
                // The first frames upload the zone's textures and entity models: out of every row.
                for (int i = 0; i < 120; i++) Frame(scene, timer, probe.Framebuffer, w0, h0);
                gd.WaitForIdle();

                if (sharpening)
                {
                    foreach (var (w, h) in Windows)
                    {
                        foreach (float scale in new[] { 0.5f, 1.0f, 1.5f })
                        {
                            var size = RenderScale.RenderSize(w, h, scale, RenderScale.DefaultMaxTextureSize);
                            scene.Renderer.RenderScale = scale;
                            using var window = new Target(factory, w, h);
                            foreach (float sharpness in new[] { 0f, 0.5f })
                            {
                                scene.Renderer.Sharpness = sharpness;
                                rows.Add(Measure(gd, scene, timer, backend, window.Framebuffer, w, h, sharpness > 0f ? "cas" : "off", scale, size));
                            }
                            scene.Renderer.Sharpness = 0f;
                            scene.Renderer.RenderScale = 1.0f;
                        }
                    }
                    return rows;
                }

                foreach (var (w, h) in Windows)
                {
                    foreach (float scale in Scales)
                    {
                        var size = RenderScale.RenderSize(w, h, scale, RenderScale.DefaultMaxTextureSize);
                        // The scene alone at the render size: the window's size still decides the camera's aspect and the culling.
                        scene.Renderer.RenderScale = 1.0f;
                        using (var direct = new Target(factory, size.Width, size.Height))
                            rows.Add(Measure(gd, scene, timer, backend, direct.Framebuffer, w, h, "scene", scale, size));
                        if (scale == 1.0f) continue;
                        // Through the Simple render scale into a window-size target: the scene, the resample and the depth copy.
                        scene.Renderer.RenderScale = scale;
                        using (var window = new Target(factory, w, h))
                        {
                            rows.Add(Measure(gd, scene, timer, backend, window.Framebuffer, w, h, "simple", scale, size));
                        }
                        scene.Renderer.RenderScale = 1.0f;
                    }
                }
                return rows;
            }
            finally
            {
                gd.WaitForIdle();
                gd.Dispose();
            }
        }

        private static Row Measure(GraphicsDevice gd, KonschtatBenchScene scene, GpuPassTimer timer, GraphicsBackend backend, Framebuffer target,
            uint w, uint h, string mode, float scale, RenderSize size)
        {
            for (int i = 0; i < 30; i++) Frame(scene, timer, target, w, h);
            gd.WaitForIdle();
            var cpu = new double[Frames];
            var gpu = new List<float>(Frames);
            Span<float> passes = stackalloc float[GpuPassTimer.PassCount];
            var wall = Stopwatch.StartNew();
            for (int i = 0; i < Frames; i++)
            {
                long start = Stopwatch.GetTimestamp();
                Frame(scene, timer, target, w, h);
                cpu[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (timer.TryReadLatest(passes)) gpu.Add(passes[0]);
            }
            gd.WaitForIdle();
            double wallMs = wall.Elapsed.TotalMilliseconds / Frames;
            gpu.Sort();
            return new Row(backend, gd.DeviceName, w, h, mode, scale, size.Width, size.Height, cpu.Average(), wallMs,
                gpu.Count > 0 ? gpu[gpu.Count / 2] : double.NaN, gpu.Count > 0 ? gpu[gpu.Count * 95 / 100] : double.NaN);
        }

        private static void Frame(KonschtatBenchScene scene, GpuPassTimer timer, Framebuffer target, uint w, uint h)
        {
            timer.BeginFrame();
            scene.Render(target, w, h);
            timer.EndPass(ViewportPass.Scene);
            timer.EndPass(ViewportPass.StockUi);
            timer.EndPass(ViewportPass.Overlay);
            timer.EndFrame();
        }

        private sealed class Target : IDisposable
        {
            private readonly Texture _color, _depth;
            public Framebuffer Framebuffer { get; }

            public Target(ResourceFactory factory, uint w, uint h)
            {
                _color = factory.CreateTexture(TextureDescription.Texture2D(w, h, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
                _depth = factory.CreateTexture(TextureDescription.Texture2D(w, h, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
                Framebuffer = factory.CreateFramebuffer(new FramebufferDescription(_depth, _color));
            }

            public void Dispose()
            {
                Framebuffer.Dispose();
                _color.Dispose();
                _depth.Dispose();
            }
        }
    }
}

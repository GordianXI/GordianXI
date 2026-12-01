// tests/Gordian.App.Tests/Graphics/BackendFrameTimeBenchmarkTests.cs
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.World;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Frame time on Direct3D 11 against Vulkan (#618): the same offscreen frame (Konschtat Highlands' valley view, the
    /// #606 benchmark spot, with 30 characters in front of the camera) drawn a few hundred times on each backend. Reports
    /// the CPU time of each frame's recording and submission (the render thread's share), the wall time per frame with the
    /// GPU kept busy (3 frames in flight, the upload ring's limit), and the GPU's scene time from the pass timers. Opt-in:
    /// set GORDIAN_BENCH_BACKENDS=1 (Release build recommended). Skipped without the game install.
    /// </summary>
    public class BackendFrameTimeBenchmarkTests
    {
        private const string GameDirectory = @"G:\Program Files (x86)\PlayOnline\SquareEnix\FINAL FANTASY XI";
        private const uint Width = 2560, Height = 1369;
        // GORDIAN_BENCH_FRAMES overrides the frames per run, and GORDIAN_BENCH_ONLY=Vulkan|Direct3D11 runs one backend (Extended
        // only), for attaching a profiler (dotnet-trace collect --name testhost).
        private static readonly int Frames = int.TryParse(Environment.GetEnvironmentVariable("GORDIAN_BENCH_FRAMES"), out int f) && f > 0 ? f : 400;
        private readonly ITestOutputHelper _out;
        public BackendFrameTimeBenchmarkTests(ITestOutputHelper o) => _out = o;

        [Fact]
        public void CompareBackends()
        {
            if (Environment.GetEnvironmentVariable("GORDIAN_BENCH_BACKENDS") != "1" || !OperatingSystem.IsWindows() || !Directory.Exists(GameDirectory)) return;
            if (Enum.TryParse<GraphicsBackend>(Environment.GetEnvironmentVariable("GORDIAN_BENCH_ONLY"), out var only))
            {
                bool ext = Environment.GetEnvironmentVariable("GORDIAN_BENCH_EXTENDED") != "0";
                _out.WriteLine((ext ? "Extended " : "Default  ") + (Run(only, ext) ?? $"{only}: not available"));
                return;
            }
            foreach (bool extended in new[] { false, true })
            {
                foreach (var backend in new[] { GraphicsBackend.Direct3D11, GraphicsBackend.Vulkan, GraphicsBackend.Direct3D11, GraphicsBackend.Vulkan })
                {
                    _out.WriteLine((extended ? "Extended " : "Default  ") + (Run(backend, extended) ?? $"{backend}: not available"));
                }
            }
        }

        private static string? Run(GraphicsBackend backend, bool extended)
        {
            var options = SharedGraphicsDevice.CreateOptions(debug: false, vsync: false);
            GraphicsDevice gd;
            try
            {
                gd = backend == GraphicsBackend.Vulkan ? GraphicsDevice.CreateVulkan(options) : GraphicsDevice.CreateD3D11(options);
            }
            catch
            {
                return null;
            }
            try
            {
                var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
                rm.InitializeFileTable();
                if (!rm.TryLoadZone(108, out var zone, out var textures)) return null;
                var factory = gd.ResourceFactory;
                using var color = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
                using var depth = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
                using var framebuffer = factory.CreateFramebuffer(new FramebufferDescription(depth, color));
                var shared = new GpuSharedResources(gd);
                var renderer = new ZoneTerrainRenderer(shared, framebuffer.OutputDescription) { World = new WorldState { CurrentZoneId = 108 } };
                renderer.LoadZone(zone, textures);
                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                if (extended) Gordian.Engine.Graphics.ZoneDrawPolicy.Extended.ApplyTo(env);
                if (zone.EnvironmentData?.Interpolate(12.0f, "fine") is { } keyframe) env.ApplyKeyframe(keyframe);
                env.SetTimeOfDay(12.0f);
                env.WeatherId = "fine";
                var camera = new Gordian.Engine.Graphics.ViewportCamera();
                camera.Update(new Vector3(227.63f, -70.98f, 769.83f), 10f, 46f, 6f, (float)Width / Height);
                camera.FarClip = Gordian.Engine.Graphics.ZoneVisibility.GlobalDrawDistance(env.DrawDistance, env.DrawDistanceMultiplier);

                // 30 characters in front of the camera, at the height of what it looks at (display space is (-x, -y, z)).
                var forward = Vector3.Normalize(camera.Forward with { Y = 0f });
                var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
                var entities = new WorldEntity[30];
                for (int i = 0; i < entities.Length; i++)
                {
                    var player = new PlayerEntity(0x01000001u + (uint)i, (ushort)(i + 1)) { Hpp = 100, KeepsEventHeight = true };
                    player.Appearance.GrapIdTable[0] = (ushort)(((1 + i % 8) << 8) | 1);
                    var display = camera.Target + forward * (4f + (i / 6) * 2f) + right * ((i % 6) - 2.5f) * 1.5f;
                    player.EventPose = new EventPose(new Vector3(-display.X, -display.Y, display.Z), 0f, 0f);
                    player.Position = player.EventPose.Position;
                    player.TargetPosition = player.Position;
                    entities[i] = player;
                    rm.TryLoadEntityModel(player, out _);
                }

                using var timer = GpuPassTimer.Create(gd);
                renderer.BeforeSubmit = () => timer.BeginPass(ViewportPass.Scene);
                for (int i = 0; i < 30; i++) renderer.Render(camera, env, 0f, Width, Height, entities: entities, resourceManager: rm, present: false, targetFramebuffer: framebuffer);
                gd.WaitForIdle();

                var cpu = new double[Frames];
                var gpu = new System.Collections.Generic.List<float>();
                Span<float> passes = stackalloc float[GpuPassTimer.PassCount];
                long gcBefore = GC.CollectionCount(0);
                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                var wall = Stopwatch.StartNew();
                for (int i = 0; i < Frames; i++)
                {
                    long start = Stopwatch.GetTimestamp();
                    timer.BeginFrame();
                    renderer.Render(camera, env, 0f, Width, Height, entities: entities, resourceManager: rm, present: false, targetFramebuffer: framebuffer);
                    timer.EndPass(ViewportPass.Scene);
                    timer.EndPass(ViewportPass.StockUi);
                    timer.EndPass(ViewportPass.Overlay);
                    timer.EndFrame();
                    cpu[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (timer.TryReadLatest(passes)) gpu.Add(passes[0]);
                }
                gd.WaitForIdle();
                double wallMs = wall.Elapsed.TotalMilliseconds / Frames;
                long gcs = GC.CollectionCount(0) - gcBefore;
                double allocatedKb = (GC.GetAllocatedBytesForCurrentThread() - allocatedBefore) / 1024.0 / Frames;
                Array.Sort(cpu);
                gpu.Sort();
                string line = $"{backend,-10} draws {renderer.DrawCalls,5}, entities {renderer.EntityRenderer?.VisibleEntities}: " +
                    $"wall {wallMs:F2} ms/frame ({1000 / wallMs:F0} fps); CPU record+submit avg {cpu.Average():F2} p50 {cpu[Frames / 2]:F2} p99 {cpu[Frames * 99 / 100]:F2} max {cpu[^1]:F2} ms; " +
                    (gpu.Count > 0 ? $"GPU scene avg {gpu.Average():F2} p99 {gpu[gpu.Count * 99 / 100]:F2} ms" : $"GPU n/a ({timer.Description})") +
                    $"; gen0 GCs {gcs}, {allocatedKb:F0} KB allocated per frame";
                renderer.Dispose();
                shared.Dispose();
                return line;
            }
            finally
            {
                gd.WaitForIdle();
                gd.Dispose();
            }
        }
    }
}

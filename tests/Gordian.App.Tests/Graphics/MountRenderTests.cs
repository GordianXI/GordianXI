// tests/Gordian.App.Tests/Graphics/MountRenderTests.cs
using System;
using System.IO;
using System.Numerics;
using Gordian.App.Graphics;
using Gordian.Core.World;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Mounted players drawn offscreen on D3D11 against the retail data (#87): the rider sits on the mount's back (one
    /// origin, the riding pack lifting the rider), the mount under them. Set GORDIAN_UI_DUMP to a directory to write
    /// <c>gpu_mounts.png</c>. Skipped without the game install.
    /// </summary>
    public class MountRenderTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const int Width = 960, Height = 480;
        private readonly ITestOutputHelper _out;
        public MountRenderTests(ITestOutputHelper o) => _out = o;

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName, int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        /// <summary>
        /// Every 8-connected blob of <paramref name="changed"/> pixels: its pixel count, its leftmost column and its topmost
        /// and lowest rows.
        /// </summary>
        private static System.Collections.Generic.List<(int Pixels, int Left, int Top, int Bottom)> Blobs(bool[] changed)
        {
            var blobs = new System.Collections.Generic.List<(int Pixels, int Left, int Top, int Bottom)>();
            var seen = new bool[changed.Length];
            var stack = new System.Collections.Generic.Stack<int>();
            for (int start = 0; start < changed.Length; start++)
            {
                if (!changed[start] || seen[start]) continue;
                int count = 0, left = Width, top = Height, bottom = 0;
                seen[start] = true;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int p = stack.Pop();
                    int py = p / Width, px = p % Width;
                    count++;
                    left = Math.Min(left, px);
                    top = Math.Min(top, py);
                    bottom = Math.Max(bottom, py);
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = px + dx, ny = py + dy;
                            if (nx < 0 || nx >= Width || ny < 0 || ny >= Height) continue;
                            int n = ny * Width + nx;
                            if (!changed[n] || seen[n]) continue;
                            seen[n] = true;
                            stack.Push(n);
                        }
                    }
                }
                if (count >= 20) blobs.Add((count, left, top, bottom));
            }
            return blobs;
        }

        private static PlayerEntity Rider(uint id, byte race, MountAppearance mount, float x)
        {
            // Medium builds: a Hume at 1, a Tarutaru at 0.87, a Galka at 0.96 (#717).
            var player = new PlayerEntity(id, (ushort)(id & 0x3FF)) { Hpp = 100, KeepsEventHeight = true, Mount = mount, GraphSize = 1 };
            player.Appearance.GrapIdTable[0] = (ushort)((race << 8) | 1);
            // Facing east (heading 0), seen side-on from the south; internal Y is the height (drawn at display -Y).
            player.EventPose = new EventPose(new Vector3(x, -8.2f, 9f), 0f, 0f);
            return player;
        }

        /// <summary>
        /// From the left: a Hume male standing, on a chocobo, on a raptor (mount 1); a Tarutaru and a Galka on a raptor, all
        /// medium. Each mounted Hume column has more body pixels than the standing one and reaches higher (the rider on its
        /// seat); the Tarutaru's raptor is the Hume's at 0.87 and the Galka's larger than the Hume's (#768).
        /// </summary>
        [Fact]
        public void RidersSitOnTheirMounts()
        {
            RetailData.SkipIfMissing(windowsOnly: true);
            var rm = new Gordian.Core.Resources.ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            if (!rm.TryLoadZone(4, out var zone, out var textures)) return;
            var chocobo = MountAppearance.FromWire(MountAppearance.StatusChocobo, 0, 1);
            var raptor = MountAppearance.FromWire(MountAppearance.StatusMount, 2, 2);
            Assert.Equal((MountKind.Mount, (byte)1), (raptor.Kind, raptor.MountId));
            var entities = new WorldEntity[]
            {
                Rider(0x01000001, 1, MountAppearance.None, -8f),
                Rider(0x01000002, 1, chocobo, -4f),
                Rider(0x01000003, 1, raptor, 0.5f),
                Rider(0x01000004, 5, raptor, 5f),
                Rider(0x01000005, 8, raptor, 9.5f),
            };
            IntPtr hwnd = CreateWindowExW(0, "static", "Test", unchecked((int)0x80000000), 0, 0, Width, Height, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var devMgr = new VeldridDeviceManager();
            devMgr.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), Width, Height, GraphicsBackendPreference.Direct3D11, vsync: false);
            var gd = devMgr.Device!;
            try
            {
                var renderer = new ZoneTerrainRenderer(gd);
                renderer.LoadZone(zone, textures);
                var camera = new Gordian.Engine.Graphics.ViewportCamera { FarClip = 5000f };
                camera.SetEventView(new Vector3(1f, 9.6f, -4f), new Vector3(1f, 9.4f, 9f), 1.0f, 0f, Width / (float)Height);
                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                env.WeatherId = "fine";
                renderer.SkyDomeRenderer?.UpdateDome(env);
                var colorTarget = gd.SwapchainFramebuffer.ColorTargets[0].Target;
                var rtColor = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1, colorTarget.Format, NeoVeldrid.TextureUsage.RenderTarget | NeoVeldrid.TextureUsage.Sampled));
                var rtDepth = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1, NeoVeldrid.PixelFormat.R32_Float, NeoVeldrid.TextureUsage.DepthStencil));
                var fb = gd.ResourceFactory.CreateFramebuffer(new NeoVeldrid.FramebufferDescription(rtDepth, rtColor));
                var staging = gd.ResourceFactory.CreateTexture(NeoVeldrid.TextureDescription.Texture2D(Width, Height, 1, 1, colorTarget.Format, NeoVeldrid.TextureUsage.Staging));
                var cl = gd.ResourceFactory.CreateCommandList();
                var clock = new FixedAnimationClock();
                byte[] Frame(WorldEntity[] drawn)
                {
                    // Other players' models build on a worker in the live renderer (#573); build them here first.
                    foreach (var e in drawn) rm.TryLoadEntityModel(e, out _);
                    // Drawn as they are, not fading in as newly seen entities do (#575).
                    renderer.EntityRenderer!.ShowWithoutFadeIn();
                    // The bodies move by the render's 0.1 s steps, not the wall clock (#855).
                    clock.AttachAll(drawn);
                    for (int i = 0; i < 3; i++)
                    {
                        clock.Advance(0.1f);
                        renderer.Render(camera, env, 0.1f, Width, Height, entities: drawn, resourceManager: rm, present: false, targetFramebuffer: fb);
                    }
                    cl.Begin(); cl.CopyTexture(rtColor, staging); cl.End(); gd.SubmitCommands(cl); gd.WaitForIdle();
                    var map = gd.Map(staging, NeoVeldrid.MapMode.Read);
                    var rgba = new byte[Width * Height * 4];
                    for (int y = 0; y < Height; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(map.Data + (int)(y * map.RowPitch), rgba, y * Width * 4, Width * 4);
                    }
                    gd.Unmap(staging);
                    if (colorTarget.Format == NeoVeldrid.PixelFormat.B8_G8_R8_A8_UNorm)
                    {
                        for (int i = 0; i < rgba.Length; i += 4) (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
                    }
                    return rgba;
                }
                byte[] scene = Frame(entities), empty = Frame(Array.Empty<WorldEntity>());
                if (Environment.GetEnvironmentVariable("GORDIAN_UI_DUMP") is { Length: > 0 } dump)
                {
                    Directory.CreateDirectory(dump);
                    StockUiRendererTests.SavePng(Path.Combine(dump, "gpu_mounts.png"), scene, Width, Height);
                    // The same riders running (an event walk speed over the walk limit): rider and mount both run.
                    foreach (var e in entities) e.EventPose = e.EventPose! with { Speed = 5f };
                    StockUiRendererTests.SavePng(Path.Combine(dump, "gpu_mounts_running.png"), Frame(entities), Width, Height);
                }

                // Body pixels and the topmost and lowest body rows of each pair, left to right: the five largest 8-connected
                // blobs of changed pixels that reach the frame's upper half. The floor's water differs between the two frames in
                // patches below the riders, and the pairs do not fall one to each fifth of the screen (D3D11, 2026-12-10, #768),
                // so neither the patches nor a neighbour's tail counts toward a pair.
                var changed = new bool[Width * Height];
                for (int p = 0; p < changed.Length; p++)
                {
                    int i = p * 4;
                    changed[p] = Math.Abs(scene[i] - empty[i]) + Math.Abs(scene[i + 1] - empty[i + 1]) + Math.Abs(scene[i + 2] - empty[i + 2]) >= 40;
                }
                var blobs = Blobs(changed);
                _out.WriteLine($"blobs (pixels, left, top, bottom): {string.Join("; ", blobs)}");
                blobs.RemoveAll(b => b.Top >= Height / 2);
                blobs.Sort((a, b) => b.Pixels.CompareTo(a.Pixels));
                Assert.True(blobs.Count >= 5, $"five riders drawn ({blobs.Count} blobs)");
                blobs = blobs.GetRange(0, 5);
                blobs.Sort((a, b) => a.Left.CompareTo(b.Left));
                var pixels = blobs.ConvertAll(b => b.Pixels).ToArray();
                var top = blobs.ConvertAll(b => b.Top).ToArray();
                var bottom = blobs.ConvertAll(b => b.Bottom).ToArray();
                _out.WriteLine($"body pixels {string.Join(", ", pixels)}; top rows {string.Join(", ", top)}; bottom rows {string.Join(", ", bottom)}");
                // The Hume riders and the Galka cover more than the standing Hume (#87).
                foreach (int c in new[] { 1, 2, 4 })
                {
                    Assert.True(pixels[c] > pixels[0], $"mounted column {c} should cover more than the standing rider ({pixels[c]} vs {pixels[0]})");
                }
                // Mounts take their info size for the rider's mount size class (#768, retail-checked on the chocobo): the raptor is
                // 0.85 under a Hume or a Tarutaru and 1.00 under a Galka, within the rider's draw scale. So the Tarutaru's pair stands
                // about 0.87 of the Hume's height (the maintainer measured about 0.85 on Windows, #768 review; by area it is 0.55,
                // 1,476 against 2,664 pixels, as area goes with the square; on D3D11 the pairs measure 61 and 76 rows, 0.80), and the
                // Galka's is taller than the Hume's.
                int Tall(int column) => bottom[column] - top[column];
                Assert.True(Tall(3) > Tall(2) * 3 / 4 && Tall(3) < Tall(2) * 19 / 20, $"the Tarutaru on its raptor ({Tall(3)} rows vs the Hume's {Tall(2)})");
                Assert.True(Tall(4) > Tall(2), $"the Galka on its raptor ({Tall(4)} rows vs the Hume's {Tall(2)})");
                // The Hume rider sits higher on the chocobo and the raptor than the standing Hume's head.
                Assert.True(top[1] < top[0] && top[2] < top[0], $"rider tops {top[1]}, {top[2]} vs standing {top[0]}");
                renderer.Dispose();
            }
            finally
            {
                devMgr.Dispose();
                DestroyWindow(hwnd);
            }
        }
    }
}

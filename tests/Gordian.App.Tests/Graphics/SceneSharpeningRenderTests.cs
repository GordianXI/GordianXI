// tests/Gordian.App.Tests/Graphics/SceneSharpeningRenderTests.cs
using System;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The Sharpness slider's CAS (#742) on a synthetic picture, through <see cref="SceneScaler.Resample"/> on Direct3D 11 and
    /// Vulkan: a flat dark band, a hard edge to a flat light band, and fine soft detail. Sharpening raises the detail's
    /// neighbour contrast, leaves flat colour exactly alone, and puts nothing outside the neighbourhood's range at the hard
    /// edge (no halo; plain CAS rings 9 levels either side of it at 0.5). Needs no game install; skipped where the backend is missing.
    /// </summary>
    public class SceneSharpeningRenderTests
    {
        private const uint Width = 256, Height = 128;
        private const int Dark = 64, Light = 192;
        private readonly ITestOutputHelper _out;
        public SceneSharpeningRenderTests(ITestOutputHelper o) => _out = o;

        public static TheoryData<GraphicsBackend> Backends => new() { GraphicsBackend.Direct3D11, GraphicsBackend.Vulkan };

        private static GraphicsDevice? Create(GraphicsBackend backend)
        {
            if (!OperatingSystem.IsWindows() && backend == GraphicsBackend.Direct3D11) return null;
            var options = SharedGraphicsDevice.CreateOptions(debug: false, vsync: false);
            try
            {
                return backend == GraphicsBackend.Vulkan ? GraphicsDevice.CreateVulkan(options) : GraphicsDevice.CreateD3D11(options);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The source grey level at a pixel of a <paramref name="w"/>-wide picture (bands scale with the width).</summary>
        private static byte Source(uint x, uint y, uint w)
        {
            if (x < w / 4) return Dark;
            if (x < w / 2) return Light;
            // Fine detail around mid-grey, where CAS sharpens the most.
            return (byte)Math.Round(128 + 40 * Math.Sin(x * 0.7) * Math.Sin(y * 0.9));
        }

        private static byte[] Picture(uint w, uint h)
        {
            var rgba = new byte[w * h * 4];
            for (uint y = 0; y < h; y++)
                for (uint x = 0; x < w; x++)
                {
                    byte v = Source(x, y, w);
                    uint i = (y * w + x) * 4;
                    rgba[i] = rgba[i + 1] = rgba[i + 2] = v;
                    rgba[i + 3] = 255;
                }
            return rgba;
        }

        /// <summary>The picture at <paramref name="sourceW"/> x <paramref name="sourceH"/> resampled to the target at <paramref name="sharpness"/>: the grey of each target pixel.</summary>
        private static byte[] Resample(GraphicsDevice gd, uint sourceW, uint sourceH, float sharpness)
        {
            var factory = gd.ResourceFactory;
            using var color = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
            using var depth = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
            using var fb = factory.CreateFramebuffer(new FramebufferDescription(depth, color));
            using var staging = factory.CreateTexture(TextureDescription.Texture2D(Width, Height, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Staging));
            using var cl = factory.CreateCommandList();
            using var scaler = new SceneScaler(gd, fb.OutputDescription);
            scaler.Begin(fb, new RenderSize(sourceW, sourceH, sourceW / (float)Width));
            gd.UpdateTexture(scaler.Color!, Picture(sourceW, sourceH), 0, 0, 0, sourceW, sourceH, 1, 0, 0);
            cl.Begin();
            scaler.Resample(cl, scaler.Color!, fb, sharpness);
            cl.CopyTexture(color, staging);
            cl.End();
            gd.SubmitCommands(cl);
            gd.WaitForIdle();
            var map = gd.Map(staging, MapMode.Read);
            var grey = new byte[Width * Height];
            var row = new byte[Width * 4];
            for (uint y = 0; y < Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(map.Data + (int)(y * map.RowPitch), row, 0, row.Length);
                for (uint x = 0; x < Width; x++) grey[y * Width + x] = row[x * 4 + 1];
            }
            gd.Unmap(staging);
            return grey;
        }

        /// <summary>Mean absolute difference between horizontal and vertical neighbours inside the detail band.</summary>
        private static double DetailContrast(byte[] grey)
        {
            long sum = 0;
            int n = 0;
            for (uint y = 1; y < Height; y++)
                for (uint x = Width / 2 + 2; x < Width; x++)
                {
                    uint i = y * Width + x;
                    sum += Math.Abs(grey[i] - grey[i - 1]) + Math.Abs(grey[i] - grey[i - Width]);
                    n += 2;
                }
            return sum / (double)n;
        }

        [Theory]
        [MemberData(nameof(Backends))]
        public void AtNative_RaisesDetailContrast_KeepsFlatColour_AndAddsNoHalo(GraphicsBackend backend)
        {
            using var gd = Create(backend);
            if (gd == null) return;
            var off = Resample(gd, Width, Height, 0f);
            // Off: the copy is exact.
            for (uint y = 0; y < Height; y++)
                for (uint x = 0; x < Width; x++)
                    Assert.Equal(Source(x, y, Width), off[y * Width + x]);

            double previous = DetailContrast(off);
            foreach (float sharpness in new[] { 0.5f, 1.0f })
            {
                var sharp = Resample(gd, Width, Height, sharpness);
                double before = DetailContrast(off), after = DetailContrast(sharp);
                _out.WriteLine($"{gd.BackendType} sharpness {sharpness:0.00}: detail contrast {before:F2} -> {after:F2} ({after / before:F2}x)");
                Assert.True(after > previous * 1.04, $"sharpness {sharpness}: CAS should raise the detail's contrast, {previous:F2} -> {after:F2}");
                previous = after;

                for (uint y = 0; y < Height; y++)
                    for (uint x = 0; x < Width; x++)
                    {
                        int v = sharp[y * Width + x];
                        // Flat colour away from the edges is untouched.
                        if ((x >= 2 && x < Width / 4 - 2) || (x >= Width / 4 + 2 && x < Width / 2 - 2))
                            Assert.Equal(Source(x, y, Width), v);
                        // Nothing leaves its 3 x 3 neighbourhood's range by more than the low-contrast margin, and where the
                        // range is a quarter of full scale or more (the hard edge) not at all: no dark or light ring there.
                        int lo = 255, hi = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                uint nx = (uint)Math.Clamp((int)x + dx, 0, (int)Width - 1), ny = (uint)Math.Clamp((int)y + dy, 0, (int)Height - 1);
                                int s = Source(nx, ny, Width);
                                lo = Math.Min(lo, s);
                                hi = Math.Max(hi, s);
                            }
                        double margin = (hi - lo) * Math.Max(0.0, 1.0 - 4.0 * (hi - lo) / 255.0);
                        Assert.True(v >= lo - margin - 1 && v <= hi + margin + 1, $"sharpness {sharpness}: ({x}, {y}) = {v} outside its neighbourhood's {lo}-{hi} (+-{margin:F1})");
                    }
                // The pixels beside the step stay the bands' own colours.
                for (uint y = 0; y < Height; y++)
                {
                    Assert.Equal(Dark, sharp[y * Width + Width / 4 - 1]);
                    Assert.Equal(Light, sharp[y * Width + Width / 4]);
                }
            }
        }

        /// <summary>
        /// Scaled (#410), CAS folds into the resample: the upsample (0.5) and the area downsample (2.0) gain detail contrast,
        /// flat colour stays, and at the hard edge the result stays within what the resample alone gives (Catmull-Rom's own
        /// clamped overshoot below 1.0): sharpening adds no ringing of its own.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void Scaled_RaisesDetailContrast_KeepsFlatColour_AndAddsNoRinging(GraphicsBackend backend)
        {
            using var gd = Create(backend);
            if (gd == null) return;
            foreach (float scale in new[] { 0.5f, 2.0f })
            {
                uint sw = (uint)(Width * scale), sh = (uint)(Height * scale);
                var off = Resample(gd, sw, sh, 0f);
                var sharp = Resample(gd, sw, sh, 1.0f);
                double before = DetailContrast(off), after = DetailContrast(sharp);
                _out.WriteLine($"{gd.BackendType} x{scale:0.00}: detail contrast {before:F2} -> {after:F2} ({after / before:F2}x)");
                Assert.True(after > before * 1.04, $"x{scale}: CAS should raise the detail's contrast, {before:F2} -> {after:F2}");
                int offLo = 255, offHi = 0, sharpLo = 255, sharpHi = 0;
                for (uint y = 0; y < Height; y++)
                    for (uint x = 0; x < Width / 2 - 4; x++)
                    {
                        uint i = y * Width + x;
                        if ((x >= 4 && x < Width / 4 - 4) || (x >= Width / 4 + 4))
                            Assert.Equal(off[i], sharp[i]);
                        offLo = Math.Min(offLo, off[i]); offHi = Math.Max(offHi, off[i]);
                        sharpLo = Math.Min(sharpLo, sharp[i]); sharpHi = Math.Max(sharpHi, sharp[i]);
                    }
                _out.WriteLine($"  edge band range: off {offLo}-{offHi}, sharpened {sharpLo}-{sharpHi}");
                Assert.True(sharpLo >= offLo - 1 && sharpHi <= offHi + 1, $"x{scale}: sharpening rang past the resample's range at the edge");
            }
        }
    }
}

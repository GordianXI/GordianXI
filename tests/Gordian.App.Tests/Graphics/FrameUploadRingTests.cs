// tests/Gordian.App.Tests/Graphics/FrameUploadRingTests.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Gordian.App.Graphics;
using NeoVeldrid;
using NeoVeldrid.SPIRV;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The per-frame upload ring (#695): every draw's uniform is its own slice, written before the frame is submitted, on
    /// every backend this machine runs (Direct3D 11 on Windows, Vulkan wherever a driver is installed).
    /// </summary>
    public class FrameUploadRingTests
    {
        public static IEnumerable<object[]> Backends()
        {
            if (OperatingSystem.IsWindows()) yield return new object[] { GraphicsBackend.Direct3D11 };
            yield return new object[] { GraphicsBackend.Vulkan };
        }

        /// <summary>A headless device for <paramref name="backend"/>, or null where it is not available.</summary>
        private static GraphicsDevice? TryCreateDevice(GraphicsBackend backend)
        {
            var options = SharedGraphicsDevice.CreateOptions(debug: false, vsync: false);
            try
            {
                if (!GraphicsDevice.IsBackendSupported(backend)) return null;
                return backend switch
                {
                    GraphicsBackend.Direct3D11 => GraphicsDevice.CreateD3D11(options),
                    GraphicsBackend.Vulkan => GraphicsDevice.CreateVulkan(options),
                    _ => null
                };
            }
            catch
            {
                return null; // no driver for it here
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CellUniform
        {
            public Vector4 Rect;  // NDC x0, y0, x1, y1
            public Vector4 Color;
        }

        private const string CellVertexGlsl = @"#version 450
layout(set = 0, binding = 0) uniform Cell { vec4 Rect; vec4 Color; };
layout(location = 0) out vec4 fsin_Color;
void main()
{
    vec2 corners[6] = vec2[](vec2(0, 0), vec2(1, 0), vec2(0, 1), vec2(1, 0), vec2(1, 1), vec2(0, 1));
    vec2 c = corners[gl_VertexIndex];
    gl_Position = vec4(mix(Rect.xy, Rect.zw, c), 0.0, 1.0);
    fsin_Color = Color;
}";

        private const string CellFragmentGlsl = @"#version 450
layout(location = 0) in vec4 fsin_Color;
layout(location = 0) out vec4 fsout_Color;
void main() { fsout_Color = fsin_Color; }";

        private static Vector4 CellColor(int i) => new((i % 8) / 7f, (i / 8) / 7f, ((i * 37) % 64) / 63f, 1f);

        /// <summary>
        /// 64 draws in one pass, each with its own uniform slice from the ring (several uniform buffers' worth: the ring
        /// spills into further chunks), across more frames than the ring has slots: every cell shows its own colour.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void EveryDrawInOnePassReadsItsOwnUniform(GraphicsBackend backend)
        {
            using var gd = TryCreateDevice(backend);
            if (gd == null) return;

            const uint size = 256;
            const int grid = 8;
            var factory = gd.ResourceFactory;
            using var color = factory.CreateTexture(TextureDescription.Texture2D(size, size, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget | TextureUsage.Sampled));
            using var framebuffer = factory.CreateFramebuffer(new FramebufferDescription(null, color));
            using var layout = factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("Cell", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
            var shaders = factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(CellVertexGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(CellFragmentGlsl), "main"));
            using var pipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleOverrideBlend,
                DepthStencilState = DepthStencilStateDescription.Disabled,
                RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, true, false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { layout },
                ShaderSet = new ShaderSetDescription(Array.Empty<VertexLayoutDescription>(), shaders),
                Outputs = framebuffer.OutputDescription
            });
            using var cl = factory.CreateCommandList();
            using var ring = new FrameUploadRing(gd);

            for (int frame = 0; frame < FrameUploadRing.FramesInFlight + 2; frame++)
            {
                ring.BeginFrame();
                cl.Begin();
                cl.SetFramebuffer(framebuffer);
                cl.ClearColorTarget(0, RgbaFloat.Black);
                cl.SetPipeline(pipeline);
                // A 368-byte uniform (the scene uniform's size) spreads the 64 draws over several 64 KB buffers.
                var padded = new byte[368];
                for (int i = 0; i < grid * grid; i++)
                {
                    float x0 = -1f + 2f * (i % grid) / grid, y0 = -1f + 2f * (i / grid) / grid;
                    var cell = new CellUniform { Rect = new Vector4(x0, y0, x0 + 2f / grid, y0 + 2f / grid), Color = CellColor((i + frame) % 64) };
                    MemoryMarshal.Write(padded, in cell);
                    cl.SetGraphicsResourceSet(0, ring.PushUniform(layout, padded));
                    cl.Draw(6);
                }
                cl.End();
                ring.Submit(cl);
            }
            gd.WaitForIdle();

            int lastFrame = FrameUploadRing.FramesInFlight + 1;
            var pixels = StockUiRendererTests.ReadBack(gd, color, size, size);
            for (int i = 0; i < grid * grid; i++)
            {
                float cx = -1f + 2f * (i % grid + 0.5f) / grid, cy = -1f + 2f * (i / grid + 0.5f) / grid;
                int px = (int)((cx + 1f) * 0.5f * size);
                int py = (int)((gd.IsClipSpaceYInverted ? (cy + 1f) * 0.5f : (1f - cy) * 0.5f) * size);
                int o = (py * (int)size + px) * 4;
                var expected = CellColor((i + lastFrame) % 64) * 255f;
                Assert.True(Math.Abs(pixels[o] - expected.X) <= 2 && Math.Abs(pixels[o + 1] - expected.Y) <= 2 && Math.Abs(pixels[o + 2] - expected.Z) <= 2,
                    $"{backend}: cell {i} is ({pixels[o]}, {pixels[o + 1]}, {pixels[o + 2]}), expected ({expected.X:F0}, {expected.Y:F0}, {expected.Z:F0})");
            }

            foreach (var shader in shaders) shader.Dispose();
        }

        [Theory]
        [MemberData(nameof(Backends))]
        public void SlicesAreDistinctInAFrameAndReusedWhenTheSlotComesRound(GraphicsBackend backend)
        {
            using var gd = TryCreateDevice(backend);
            if (gd == null) return;
            var factory = gd.ResourceFactory;
            using var layout = factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("U", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
            using var cl = factory.CreateCommandList();
            using var ring = new FrameUploadRing(gd);

            Assert.Throws<InvalidOperationException>(() => ring.PushUniform(layout, Vector4.One));

            var first = new List<ResourceSet>();
            for (int frame = 0; frame < FrameUploadRing.FramesInFlight + 1; frame++)
            {
                ring.BeginFrame();
                var sets = new HashSet<ResourceSet>();
                for (int i = 0; i < 300; i++) Assert.True(sets.Add(ring.PushUniform(layout, new Vector4(i))), "each slice has its own set");
                Assert.Equal(300, ring.UniformSlices);
                var a = ring.PushGeometry<ushort>(new ushort[] { 1, 2, 3 });
                var b = ring.PushGeometry<ushort>(new ushort[] { 4, 5 });
                Assert.Equal(0u, b.Offset % 16);
                Assert.True(ReferenceEquals(a.Buffer, b.Buffer) && b.Offset > a.Offset);
                first.Add(ring.PushUniform(layout, Vector4.Zero));
                cl.Begin();
                cl.End();
                ring.Submit(cl);
            }
            // The slot used by frame 0 comes round again at frame FramesInFlight: its sets are reused, the others' are not.
            Assert.Same(first[0], first[FrameUploadRing.FramesInFlight]);
            Assert.NotSame(first[0], first[1]);
            int buffers = ring.UniformBuffers;
            ring.BeginFrame();
            for (int i = 0; i < 301; i++) ring.PushUniform(layout, new Vector4(i));
            cl.Begin();
            cl.End();
            ring.Submit(cl);
            Assert.Equal(buffers, ring.UniformBuffers);
        }

        private sealed class Tracked : IDisposable
        {
            public bool Disposed { get; private set; }
            public void Dispose() => Disposed = true;
        }

        /// <summary>
        /// <see cref="FrameUploadRing.DisposeLater"/> (#410): a resource retired while a frame is recorded, or between frames,
        /// is disposed only when its slot comes round again, after the fence of the frame that may still use it.
        /// </summary>
        [Theory]
        [MemberData(nameof(Backends))]
        public void RetiredResourcesWaitForTheFramesThatMayUseThem(GraphicsBackend backend)
        {
            using var gd = TryCreateDevice(backend);
            if (gd == null) return;
            using var cl = gd.ResourceFactory.CreateCommandList();
            var ring = new FrameUploadRing(gd);
            void Frame(Action? during = null)
            {
                ring.BeginFrame();
                during?.Invoke();
                cl.Begin();
                cl.End();
                ring.Submit(cl);
            }

            Frame();
            var duringFrame = new Tracked();
            var betweenFrames = new Tracked();
            Frame(() => ring.DisposeLater(duringFrame));
            ring.DisposeLater(betweenFrames);
            Assert.Equal(2, ring.RetiredCount);
            for (int i = 0; i < FrameUploadRing.FramesInFlight - 1; i++)
            {
                Frame();
                Assert.False(duringFrame.Disposed, $"frame +{i + 1}: the slot has not come round");
            }
            Frame();
            Assert.True(duringFrame.Disposed && betweenFrames.Disposed);
            Assert.Equal(0, ring.RetiredCount);

            var atDispose = new Tracked();
            ring.DisposeLater(atDispose);
            ring.Dispose();
            Assert.True(atDispose.Disposed, "disposing the ring waits for the GPU and frees what is left");
            var afterDispose = new Tracked();
            ring.DisposeLater(afterDispose);
            Assert.True(afterDispose.Disposed);
        }
    }
}

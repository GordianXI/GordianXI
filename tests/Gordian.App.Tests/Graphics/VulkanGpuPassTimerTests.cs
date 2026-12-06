// tests/Gordian.App.Tests/Graphics/VulkanGpuPassTimerTests.cs
using System;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The performance overlay's GPU pass timings on Vulkan (#381): timestamp queries on a headless device, read without
    /// waiting. Skipped without a Vulkan driver.
    /// </summary>
    public class VulkanGpuPassTimerTests
    {
        [Fact]
        public void VulkanPassTimer_ReportsPassTimes()
        {
            GraphicsDevice gd;
            try
            {
                if (!GraphicsDevice.IsBackendSupported(GraphicsBackend.Vulkan)) return;
                gd = GraphicsDeviceFactory.Create(GraphicsBackend.Vulkan, SharedGraphicsDevice.CreateOptions(debug: false, vsync: false));
            }
            catch
            {
                return; // no Vulkan driver here
            }
            try
            {
                var factory = gd.ResourceFactory;
                using var color = factory.CreateTexture(TextureDescription.Texture2D(1024, 1024, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
                using var framebuffer = factory.CreateFramebuffer(new FramebufferDescription(null, color));
                using var cl = factory.CreateCommandList();
                void Pass()
                {
                    cl.Begin();
                    cl.SetFramebuffer(framebuffer);
                    cl.ClearColorTarget(0, RgbaFloat.CornflowerBlue);
                    cl.End();
                    gd.SubmitCommands(cl);
                }

                using var timer = GpuPassTimer.Create(gd);
                Assert.True(timer.IsSupported, timer.Description);
                Assert.Equal("Vulkan timestamp queries", timer.Description);

                Span<float> passes = stackalloc float[GpuPassTimer.PassCount];
                Assert.False(timer.TryReadLatest(passes));
                bool read = false;
                for (int frame = 0; frame < 100 && !read; frame++)
                {
                    timer.BeginFrame();
                    timer.BeginPass(ViewportPass.Scene);
                    Pass();
                    timer.EndPass(ViewportPass.Scene);
                    Pass();
                    timer.EndPass(ViewportPass.StockUi);
                    timer.EndPass(ViewportPass.Overlay);
                    timer.EndFrame();
                    gd.WaitForIdle();
                    read = timer.TryReadLatest(passes);
                }
                Assert.True(read, $"no pass times from '{gd.DeviceName}'");
                foreach (float ms in passes) Assert.InRange(ms, 0f, 1000f);
            }
            finally
            {
                gd.WaitForIdle();
                gd.Dispose();
            }
        }
    }
}

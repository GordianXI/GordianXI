// tests/Gordian.App.Tests/Graphics/FrameRecoveryRenderTests.cs
using System;
using Gordian.App.Graphics;
using NeoVeldrid;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// A frame that throws while it records does not leave the renderer unable to draw again. On a rig camera (2026-12-02)
    /// one draw failed NeoVeldrid's output check ("The OutputDescription of the current graphics Pipeline is not
    /// compatible with the current Framebuffer"), and every frame after it then failed at Begin ("CommandList must be in
    /// its initial state"): the viewport stayed black until the app closed. Here the zone renderer draws into a framebuffer
    /// of another colour format than it was built for, which fails the same check, and then into its own. Skipped without
    /// a Vulkan driver.
    /// </summary>
    public class FrameRecoveryRenderTests
    {
        private const uint Size = 64;

        [Fact]
        public void AListLeftRecordingBeginsAgain()
        {
            var options = SharedGraphicsDevice.CreateOptions(debug: false, vsync: false);
            GraphicsDevice gd;
            try
            {
                if (!GraphicsDevice.IsBackendSupported(GraphicsBackend.Vulkan)) return;
                gd = GraphicsDeviceFactory.Create(GraphicsBackend.Vulkan, options);
            }
            catch
            {
                return;
            }
            try
            {
                var factory = gd.ResourceFactory;
                using var color = factory.CreateTexture(TextureDescription.Texture2D(Size, Size, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget));
                using var target = factory.CreateFramebuffer(new FramebufferDescription(null, color));
                using var commands = factory.CreateCommandList();
                bool recording = false;

                // A frame that throws after it began: its list is left recording, inside a pass.
                FrameRecording.Begin(gd, commands, ref recording);
                commands.SetFramebuffer(target);
                commands.ClearColorTarget(0, RgbaFloat.Black);
                Assert.True(recording);

                FrameRecording.Begin(gd, commands, ref recording);
                commands.SetFramebuffer(target);
                commands.ClearColorTarget(0, RgbaFloat.Red);
                FrameRecording.End(commands, ref recording);
                gd.SubmitCommands(commands);
                Assert.False(recording);
                gd.WaitForIdle();
            }
            finally
            {
                gd.WaitForIdle();
                gd.Dispose();
            }
        }

        [Fact]
        public void ZoneRendererDrawsAgainAfterAFrameThatThrew()
        {
            var options = SharedGraphicsDevice.CreateOptions(debug: false, vsync: false);
            GraphicsDevice gd;
            try
            {
                if (!GraphicsDevice.IsBackendSupported(GraphicsBackend.Vulkan)) return;
                gd = GraphicsDeviceFactory.Create(GraphicsBackend.Vulkan, options);
            }
            catch
            {
                return;
            }
            try
            {
                var factory = gd.ResourceFactory;
                using var depth = factory.CreateTexture(TextureDescription.Texture2D(Size, Size, 1, 1, PixelFormat.R32_Float, TextureUsage.DepthStencil));
                using var own = factory.CreateTexture(TextureDescription.Texture2D(Size, Size, 1, 1, PixelFormat.B8_G8_R8_A8_UNorm, TextureUsage.RenderTarget));
                using var other = factory.CreateTexture(TextureDescription.Texture2D(Size, Size, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.RenderTarget));
                using var ownTarget = factory.CreateFramebuffer(new FramebufferDescription(depth, own));
                using var otherTarget = factory.CreateFramebuffer(new FramebufferDescription(depth, other));
                var shared = new GpuSharedResources(gd);
                var renderer = new ZoneTerrainRenderer(shared, ownTarget.OutputDescription);
                var camera = new Gordian.Engine.Graphics.ViewportCamera { FarClip = 5000f };
                var env = Gordian.Engine.Graphics.ZoneEnvironmentSettings.CreateDay();
                renderer.SkyDomeRenderer?.UpdateDome(env);

                var failed = Record.Exception(() => renderer.Render(camera, env, 0.016f, Size, Size, present: false, targetFramebuffer: otherTarget));
                Assert.Contains("not compatible with the current Framebuffer", failed?.Message);

                // The next frame records from the start: before the fix its Begin threw, and so did every frame after.
                renderer.Render(camera, env, 0.016f, Size, Size, present: false, targetFramebuffer: ownTarget);
                renderer.Render(camera, env, 0.016f, Size, Size, present: false, targetFramebuffer: ownTarget);

                gd.WaitForIdle();
                renderer.Dispose();
                shared.Dispose();
            }
            finally
            {
                gd.WaitForIdle();
                gd.Dispose();
            }
        }
    }
}

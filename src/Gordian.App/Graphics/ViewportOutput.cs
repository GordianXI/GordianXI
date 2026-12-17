// src/Gordian.App/Graphics/ViewportOutput.cs
using System;
using System.Text;
using Gordian.Core.Diagnostics;
using NeoVeldrid;
using NeoVeldrid.SPIRV;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The framebuffer a viewport's renderers draw into, with formats that never change while the viewport lives (#796).
    /// Every renderer builds its pipelines once, for <see cref="Outputs"/>; a pipeline only draws into a framebuffer of the
    /// same formats. A swapchain can come back in another one, though: NeoVeldrid's Vulkan backend picks the surface format
    /// anew each time it re-creates the swapchain, and takes the first the surface offers when <c>B8G8R8A8_UNORM</c> (what
    /// GordianXI asks for, <c>SwapchainDescription.ColorSrgb</c> false) is not in the list. Seen once under gamescope:
    /// <c>B8G8R8A8_SRGB</c>, after which every draw failed and the viewport stayed black.
    /// <para>
    /// While the window's framebuffer has <see cref="Outputs"/>' formats it is drawn into directly and this class does
    /// nothing. Otherwise the frame is drawn into a target of its own and copied to the window just before the present
    /// (<see cref="Resolve"/>). The client's colours are display values: an SRGB framebuffer would take them for linear ones,
    /// encode them a second time and blend in linear light, so the copy decodes them first and the encoding gives them back.
    /// For the same reason a window that starts out SRGB gets UNORM <see cref="Outputs"/>, and the copy, from the start.
    /// </para>
    /// Call under the device lock.
    /// </summary>
    internal sealed class ViewportOutput : IDisposable
    {
        private const string VertexGlsl = @"#version 450
layout(set = 0, binding = 0) uniform CopyParams { vec4 Params; }; // x: flip V, y: decode sRGB
layout(location = 0) out vec2 fsin_Uv;
void main()
{
    // One triangle covering the target.
    vec2 corner = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
    fsin_Uv = vec2(corner.x, Params.x > 0.5 ? 1.0 - corner.y : corner.y);
    gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
}";

        private const string FragmentGlsl = @"#version 450
layout(set = 0, binding = 0) uniform CopyParams { vec4 Params; };
layout(set = 0, binding = 1) uniform texture2D FrameTex;
layout(set = 0, binding = 2) uniform sampler FrameSampler;
layout(location = 0) in vec2 fsin_Uv;
layout(location = 0) out vec4 fsout_Color;
void main()
{
    vec4 color = texture(sampler2D(FrameTex, FrameSampler), fsin_Uv);
    if (Params.y > 0.5)
    {
        vec3 low = color.rgb / 12.92;
        vec3 high = pow((color.rgb + 0.055) / 1.055, vec3(2.4));
        color.rgb = mix(high, low, vec3(lessThanEqual(color.rgb, vec3(0.04045))));
    }
    fsout_Color = color;
}";

        private readonly GraphicsDevice _gd;
        private Texture? _color;
        private Texture? _depth;
        private Framebuffer? _framebuffer;

        // The copy's objects, for the window formats they were built for; made on the first mismatch.
        private OutputDescription? _windowOutputs;
        private ResourceLayout? _layout;
        private Shader[]? _shaders;
        private Pipeline? _pipeline;
        private DeviceBuffer? _params;
        private ResourceSet? _set;
        private CommandList? _commands;
        private bool _recording;

        public ViewportOutput(GraphicsDevice gd, Framebuffer window)
        {
            _gd = gd ?? throw new ArgumentNullException(nameof(gd));
            ArgumentNullException.ThrowIfNull(window);
            Outputs = DrawnOutputs(window.OutputDescription);
        }

        /// <summary>The formats the viewport's pipelines are built for, fixed when the viewport opens.</summary>
        public OutputDescription Outputs { get; }

        /// <summary>Whether the frame is drawn into a target of its own and copied to the window.</summary>
        public bool IsIndirect => _framebuffer != null;

        /// <summary>The formats to draw in for a window of <paramref name="window"/>'s: the same, with sRGB colour as its UNORM twin.</summary>
        internal static OutputDescription DrawnOutputs(OutputDescription window)
        {
            var colors = (OutputAttachmentDescription[])window.ColorAttachments.Clone();
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i].Format = colors[i].Format switch
                {
                    PixelFormat.B8_G8_R8_A8_UNorm_SRgb => PixelFormat.B8_G8_R8_A8_UNorm,
                    PixelFormat.R8_G8_B8_A8_UNorm_SRgb => PixelFormat.R8_G8_B8_A8_UNorm,
                    var format => format
                };
            }
            return new OutputDescription(window.DepthAttachment, colors, window.SampleCount);
        }

        private static bool IsSrgb(PixelFormat format) => format is PixelFormat.B8_G8_R8_A8_UNorm_SRgb or PixelFormat.R8_G8_B8_A8_UNorm_SRgb;

        /// <summary>
        /// The framebuffer to draw this frame into, for the window's current one: that itself, or the target
        /// <see cref="Resolve"/> copies from. The same within a frame, as the swapchain is only re-created between frames.
        /// </summary>
        public Framebuffer TargetFor(Framebuffer window)
        {
            var actual = window.OutputDescription;
            if (actual.Equals(Outputs))
            {
                if (_framebuffer != null)
                {
                    GordianLog.Info(LogCategories.Graphics, $"The viewport swapchain is back in {Describe(actual)}: drawing into it directly again (#796).");
                    DisposeTarget();
                }
                return window;
            }
            if (_framebuffer != null && _framebuffer.Width == window.Width && _framebuffer.Height == window.Height) return _framebuffer;

            if (_framebuffer == null)
                GordianLog.Warn(LogCategories.Graphics, $"The viewport swapchain has the format {Describe(actual)}, the pipelines {Describe(Outputs)}: drawing offscreen and converting (#796).");
            DisposeTarget();
            var factory = _gd.ResourceFactory;
            _color = factory.CreateTexture(TextureDescription.Texture2D(window.Width, window.Height, 1, 1, Outputs.ColorAttachments[0].Format, TextureUsage.RenderTarget | TextureUsage.Sampled));
            if (Outputs.DepthAttachment is { } depth)
                _depth = factory.CreateTexture(TextureDescription.Texture2D(window.Width, window.Height, 1, 1, depth.Format, TextureUsage.DepthStencil));
            _framebuffer = factory.CreateFramebuffer(new FramebufferDescription(_depth, _color));
            return _framebuffer;
        }

        /// <summary>Copies the frame to <paramref name="window"/> when it was drawn into a target of its own. Call before presenting.</summary>
        public void Resolve(Framebuffer window)
        {
            if (_framebuffer == null) return;
            var actual = window.OutputDescription;
            PrepareCopy(actual);
            var p = new System.Numerics.Vector4(
                _gd.IsUvOriginTopLeft != _gd.IsClipSpaceYInverted ? 1f : 0f, // as SceneScaler: the triangle's corner (0, 0) is the bottom left
                IsSrgb(actual.ColorAttachments[0].Format) ? 1f : 0f, 0f, 0f);
            FrameRecording.Begin(_gd, _commands!, ref _recording);
            _commands!.UpdateBuffer(_params!, 0, ref p);
            _commands.SetFramebuffer(window);
            _commands.SetPipeline(_pipeline!);
            _commands.SetGraphicsResourceSet(0, _set!);
            _commands.Draw(3);
            FrameRecording.End(_commands, ref _recording);
            _gd.SubmitCommands(_commands);
        }

        private void PrepareCopy(OutputDescription window)
        {
            var factory = _gd.ResourceFactory;
            _commands ??= factory.CreateCommandList();
            _params ??= factory.CreateBuffer(new BufferDescription(16, BufferUsage.UniformBuffer));
            _layout ??= factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("CopyParams", ResourceKind.UniformBuffer, ShaderStages.Vertex | ShaderStages.Fragment),
                new ResourceLayoutElementDescription("FrameTex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("FrameSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
            _shaders ??= factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(VertexGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(FragmentGlsl), "main"));
            if (_pipeline == null || !_windowOutputs!.Value.Equals(window))
            {
                if (_pipeline != null)
                {
                    _gd.WaitForIdle();
                    _pipeline.Dispose();
                }
                _pipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
                {
                    BlendState = BlendStateDescription.SingleOverrideBlend,
                    DepthStencilState = DepthStencilStateDescription.Disabled,
                    RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
                    PrimitiveTopology = PrimitiveTopology.TriangleList,
                    ResourceLayouts = [_layout],
                    ShaderSet = new ShaderSetDescription([], _shaders),
                    Outputs = window
                });
                _windowOutputs = window;
            }
            _set ??= factory.CreateResourceSet(new ResourceSetDescription(_layout, _params, _color!, _gd.PointSampler));
        }

        private static string Describe(OutputDescription outputs) =>
            $"{outputs.ColorAttachments[0].Format}{(outputs.DepthAttachment is { } depth ? $" + {depth.Format}" : string.Empty)}";

        /// <summary>Frees the frame's own target. Frames still drawing into it are finished first (Vulkan).</summary>
        private void DisposeTarget()
        {
            if (_framebuffer == null) return;
            _gd.WaitForIdle();
            _set?.Dispose();
            _framebuffer.Dispose();
            _color?.Dispose();
            _depth?.Dispose();
            _set = null;
            _framebuffer = null;
            _color = null;
            _depth = null;
        }

        public void Dispose()
        {
            DisposeTarget();
            _pipeline?.Dispose();
            if (_shaders != null) foreach (var shader in _shaders) shader.Dispose();
            _layout?.Dispose();
            _params?.Dispose();
            _commands?.Dispose();
            _pipeline = null;
            _shaders = null;
            _layout = null;
            _params = null;
            _commands = null;
        }
    }
}

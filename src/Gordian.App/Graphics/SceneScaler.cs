// src/Gordian.App/Graphics/SceneScaler.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using NeoVeldrid;
using NeoVeldrid.SPIRV;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The Simple render scale (#410): the 3D scene drawn offscreen at a render size other than the window's, then resampled
    /// to the window in one pass. Below 1.0 the pass upsamples (Catmull-Rom bicubic from nine bilinear taps, or one bilinear
    /// tap); above 1.0 it downsamples with an area filter, each window pixel the coverage-weighted average of every scene
    /// pixel under it (at 2.0 exactly a 2 x 2 box), so fractional scales do not shimmer. The same pass writes the scene's
    /// depth to the window's depth buffer, point-sampled, so what draws afterwards and tests the scene's depth (the name
    /// plates, cut by walls and models in front) sees it at the window's size. The stock UI and ImGui then draw on top at
    /// the window's resolution. With the scale at 1.0 this class is never used and the scene draws into the window as before.
    /// </summary>
    public sealed class SceneScaler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ResampleParams
        {
            public Vector4 SourceSize; // xy: the scene's size in pixels, zw: 1 / size
            public Vector4 Params;     // x: filter (0 bilinear, 1 Catmull-Rom, 2 area); y, z: scene pixels per window pixel; w: 1 = flip V
            public const uint SizeInBytes = 32;
        }

        private const string VertexGlsl = @"#version 450
layout(set = 0, binding = 0) uniform ResampleParams
{
    vec4 SourceSize;
    vec4 Params;
};
layout(location = 0) out vec2 fsin_Uv;
void main()
{
    // One triangle covering the target.
    vec2 corner = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
    fsin_Uv = vec2(corner.x, Params.w > 0.5 ? 1.0 - corner.y : corner.y);
    gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
}";

        // Catmull-Rom from nine bilinear taps: the 4 x 4 cubic weights per axis, the inner two taps merged into one bilinear
        // tap at their weighted position (both inner weights are positive). The result is clamped, since the cubic's negative
        // lobes overshoot at hard edges.
        private const string FragmentGlsl = @"#version 450
layout(set = 0, binding = 0) uniform ResampleParams
{
    vec4 SourceSize;
    vec4 Params;
};
layout(set = 0, binding = 1) uniform texture2D SceneTex;
layout(set = 0, binding = 2) uniform texture2D DepthTex;
layout(set = 0, binding = 3) uniform sampler LinearSampler;
layout(set = 0, binding = 4) uniform sampler PointSampler;
layout(location = 0) in vec2 fsin_Uv;
layout(location = 0) out vec4 fsout_Color;

vec3 Bilinear(vec2 uv) { return texture(sampler2D(SceneTex, LinearSampler), uv).rgb; }

vec3 CatmullRom(vec2 uv)
{
    vec2 pos = uv * SourceSize.xy;
    vec2 p1 = floor(pos - 0.5) + 0.5;
    vec2 f = pos - p1;
    vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    vec2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    vec2 w3 = f * f * (-0.5 + 0.5 * f);
    vec2 w12 = w1 + w2;
    vec2 t0 = (p1 - 1.0) * SourceSize.zw;
    vec2 t12 = (p1 + w2 / w12) * SourceSize.zw;
    vec2 t3 = (p1 + 2.0) * SourceSize.zw;
    vec3 c = vec3(0.0);
    c += Bilinear(vec2(t0.x, t0.y)) * (w0.x * w0.y);
    c += Bilinear(vec2(t12.x, t0.y)) * (w12.x * w0.y);
    c += Bilinear(vec2(t3.x, t0.y)) * (w3.x * w0.y);
    c += Bilinear(vec2(t0.x, t12.y)) * (w0.x * w12.y);
    c += Bilinear(vec2(t12.x, t12.y)) * (w12.x * w12.y);
    c += Bilinear(vec2(t3.x, t12.y)) * (w3.x * w12.y);
    c += Bilinear(vec2(t0.x, t3.y)) * (w0.x * w3.y);
    c += Bilinear(vec2(t12.x, t3.y)) * (w12.x * w3.y);
    c += Bilinear(vec2(t3.x, t3.y)) * (w3.x * w3.y);
    return clamp(c, 0.0, 1.0);
}

// The window pixel's footprint on the scene (Params.yz scene pixels wide, at most 2 for the 2.0 ceiling, so up to 4 scene
// pixels per axis with a fractional offset), every covered scene pixel weighted by the area it covers.
vec3 Area(vec2 uv)
{
    vec2 centre = uv * SourceSize.xy;
    vec2 lo = centre - Params.yz * 0.5;
    vec2 hi = centre + Params.yz * 0.5;
    ivec2 first = ivec2(floor(lo));
    ivec2 last = ivec2(SourceSize.xy) - 1;
    vec3 sum = vec3(0.0);
    float total = 0.0;
    for (int y = 0; y < 4; y++)
    {
        int sy = first.y + y;
        float wy = min(hi.y, float(sy + 1)) - max(lo.y, float(sy));
        if (wy <= 0.0) continue;
        for (int x = 0; x < 4; x++)
        {
            int sx = first.x + x;
            float wx = min(hi.x, float(sx + 1)) - max(lo.x, float(sx));
            if (wx <= 0.0) continue;
            ivec2 texel = clamp(ivec2(sx, sy), ivec2(0), last);
            sum += texelFetch(sampler2D(SceneTex, PointSampler), texel, 0).rgb * (wx * wy);
            total += wx * wy;
        }
    }
    return sum / max(total, 1e-6);
}

void main()
{
    vec3 color = Params.x > 1.5 ? Area(fsin_Uv) : Params.x > 0.5 ? CatmullRom(fsin_Uv) : Bilinear(fsin_Uv);
    fsout_Color = vec4(color, 1.0);
    gl_FragDepth = texture(sampler2D(DepthTex, PointSampler), fsin_Uv).r;
}";

        private readonly GraphicsDevice _gd;
        private readonly ResourceLayout _layout;
        private readonly Pipeline _pipeline;
        private readonly Shader[] _shaders;
        private readonly DeviceBuffer _params;
        private readonly bool _flipV;
        // Disposes a replaced resource once the frames that may still use it are finished (FrameUploadRing.DisposeLater):
        // the slider changes the render size every few frames, while earlier frames still draw into the old targets.
        private readonly Action<IDisposable> _retire;
        // The scene colour sampled last (the scaler's own, or the cutscene post-process's history target): a few sets, kept
        // until a resize replaces the textures.
        private readonly List<(Texture Source, ResourceSet Set)> _sets = new(4);

        private Texture? _color;
        private Texture? _depth;
        private Framebuffer? _framebuffer;

        /// <summary>The largest render target side <paramref name="gd"/> takes (the render size's cap).</summary>
        public static uint MaxTextureSizeOf(GraphicsDevice gd) =>
            gd.GetPixelFormatSupport(PixelFormat.R8_G8_B8_A8_UNorm, TextureType.Texture2D, TextureUsage.RenderTarget, out var properties)
            && properties.MaxWidth > 0 ? Math.Min(properties.MaxWidth, properties.MaxHeight) : RenderScale.DefaultMaxTextureSize;

        /// <summary>
        /// A scaler whose resample pass draws into targets of <paramref name="outputs"/> (the window's). <paramref name="retire"/>
        /// disposes what a size change or <see cref="Dispose"/> replaces once the GPU is done with it (the renderer's
        /// <see cref="FrameUploadRing.DisposeLater"/>); without it they are disposed at once, for callers that wait for the
        /// device between frames.
        /// </summary>
        public SceneScaler(GraphicsDevice gd, OutputDescription outputs, Action<IDisposable>? retire = null)
        {
            _gd = gd;
            _retire = retire ?? (static resource => resource.Dispose());
            var factory = gd.ResourceFactory;
            _layout = factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("ResampleParams", ResourceKind.UniformBuffer, ShaderStages.Vertex | ShaderStages.Fragment),
                new ResourceLayoutElementDescription("SceneTex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("DepthTex", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("LinearSampler", ResourceKind.Sampler, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("PointSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
            // The pipeline keeps using its shaders (D3D11): they live as long as it does.
            _shaders = factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(VertexGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(FragmentGlsl), "main"));
            _pipeline = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleOverrideBlend,
                // Every window pixel takes the scene's depth, whatever was there.
                DepthStencilState = new DepthStencilStateDescription(depthTestEnabled: true, depthWriteEnabled: true, ComparisonKind.Always),
                RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _layout },
                ShaderSet = new ShaderSetDescription(Array.Empty<VertexLayoutDescription>(), _shaders),
                Outputs = outputs
            });
            _params = factory.CreateBuffer(new BufferDescription(ResampleParams.SizeInBytes, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
            // As ScenePostProcess: the triangle's corner (0, 0) is the bottom left in clip space.
            _flipV = gd.IsUvOriginTopLeft != gd.IsClipSpaceYInverted;
        }

        /// <summary>The scene colour target (sampleable and copyable), or null before the first scaled frame.</summary>
        public Texture? Color => _color;

        /// <summary>
        /// The framebuffer to draw this frame's scene into: <paramref name="size"/>, in <paramref name="target"/>'s colour and
        /// depth formats (so the scene's pipelines, built for the window, draw into it), with a depth buffer of its own.
        /// </summary>
        public Framebuffer Begin(Framebuffer target, RenderSize size)
        {
            var colorFormat = target.ColorTargets[0].Target.Format;
            var depthFormat = target.DepthTarget?.Target.Format ?? PixelFormat.R32_Float;
            if (_framebuffer != null && _color!.Width == size.Width && _color.Height == size.Height && _color.Format == colorFormat && _depth!.Format == depthFormat)
                return _framebuffer;
            DisposeTargets();
            var factory = _gd.ResourceFactory;
            _color = factory.CreateTexture(TextureDescription.Texture2D(size.Width, size.Height, 1, 1, colorFormat, TextureUsage.RenderTarget | TextureUsage.Sampled));
            _depth = factory.CreateTexture(TextureDescription.Texture2D(size.Width, size.Height, 1, 1, depthFormat, TextureUsage.DepthStencil | TextureUsage.Sampled));
            _framebuffer = factory.CreateFramebuffer(new FramebufferDescription(_depth, _color));
            return _framebuffer;
        }

        /// <summary>
        /// Records the resample of <paramref name="source"/> (the scene at the render size: <see cref="Color"/>, or the
        /// cutscene post-process's result) and of the scene's depth into <paramref name="target"/>.
        /// </summary>
        public void Resample(CommandList commandList, Texture source, Framebuffer target, RenderScaleUpsampleFilter filter)
        {
            if (_depth == null) throw new InvalidOperationException("Resample before Begin.");
            float ratioX = source.Width / (float)Math.Max(target.Width, 1u);
            float ratioY = source.Height / (float)Math.Max(target.Height, 1u);
            float mode = ratioX > 1.0f || ratioY > 1.0f ? 2f : filter == RenderScaleUpsampleFilter.Sharp ? 1f : 0f;
            var p = new ResampleParams
            {
                SourceSize = new Vector4(source.Width, source.Height, 1f / source.Width, 1f / source.Height),
                Params = new Vector4(mode, ratioX, ratioY, _flipV ? 1f : 0f)
            };
            commandList.UpdateBuffer(_params, 0, ref p);
            commandList.SetFramebuffer(target);
            commandList.SetPipeline(_pipeline);
            commandList.SetGraphicsResourceSet(0, SetFor(source));
            commandList.Draw(3);
        }

        private ResourceSet SetFor(Texture source)
        {
            foreach (var (texture, set) in _sets)
                if (ReferenceEquals(texture, source)) return set;
            if (_sets.Count == _sets.Capacity) ClearSets();
            var created = _gd.ResourceFactory.CreateResourceSet(new ResourceSetDescription(_layout, _params, source, _depth!, _gd.LinearSampler, _gd.PointSampler));
            _sets.Add((source, created));
            return created;
        }

        private void ClearSets()
        {
            foreach (var (_, set) in _sets) _retire(set);
            _sets.Clear();
        }

        private void DisposeTargets()
        {
            ClearSets();
            if (_framebuffer != null) _retire(_framebuffer);
            if (_color != null) _retire(_color);
            if (_depth != null) _retire(_depth);
            _framebuffer = null;
            _color = null;
            _depth = null;
        }

        public void Dispose()
        {
            DisposeTargets();
            _retire(_pipeline);
            foreach (var shader in _shaders) _retire(shader);
            _retire(_layout);
            _retire(_params);
        }
    }
}

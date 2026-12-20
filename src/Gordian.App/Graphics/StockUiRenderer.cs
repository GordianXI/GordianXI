// src/Gordian.App/Graphics/StockUiRenderer.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using NeoVeldrid;
using NeoVeldrid.SPIRV;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Resizes an image around pivot lines (layout pixels): points at or past a pivot move by the extra amount, so
    /// parts spanning the pivot stretch and parts beyond it shift. The default (no extra) leaves images as authored.
    /// </summary>
    public readonly record struct UiStretch(float PivotX, float ExtraX, float PivotY, float ExtraY)
    {
        /// <summary>Resizes an image authored <paramref name="authoredWidth"/> wide to <paramref name="width"/>.</summary>
        public static UiStretch Horizontal(float authoredWidth, float width) => new(authoredWidth * 0.5f, width - authoredWidth, float.MaxValue, 0);
    }

    /// <summary>
    /// Tier 2 renderer for the stock FFXI 2D UI: draws UI element group images (Section 0x31 parts) and text as
    /// batched screen-space quads over the finished 3D scene.
    /// <para>
    /// Colour follows the client's half-scale convention: vertex colour 0x80 is 1.0, so a part's colour doubles
    /// before it modulates the texel (0x7F7F7F7F draws the texel unchanged). Texture alpha is normalized on upload:
    /// the DXT3 UI sheets store alpha at half scale (peak 0x88) while DXT1 sheets are 0/0xFF, and the client treats
    /// both as full opacity. Source rectangles can run past their texture (window backgrounds tile), so sampling
    /// wraps.
    /// </para>
    /// </summary>
    public sealed class StockUiRenderer : IDisposable
    {
        public const string VertexShaderGlsl = @"#version 450

layout(location = 0) in vec2 Position;
layout(location = 1) in vec2 TexCoord;
layout(location = 2) in vec4 Color;
layout(location = 3) in float Depth;

layout(location = 0) out vec2 fsin_TexCoord;
layout(location = 1) out vec4 fsin_Color;

layout(set = 0, binding = 0) uniform StockUiUniforms
{
    vec4 ScreenTransform;
};

void main()
{
    fsin_TexCoord = TexCoord;
    fsin_Color = Color;
    gl_Position = vec4(Position * ScreenTransform.xy + ScreenTransform.zw, Depth, 1.0);
}
";

        public const string FragmentShaderGlsl = @"#version 450

layout(location = 0) in vec2 fsin_TexCoord;
layout(location = 1) in vec4 fsin_Color;

layout(location = 0) out vec4 fsout_Color;

layout(set = 1, binding = 0) uniform texture2D uTexture;
layout(set = 1, binding = 1) uniform sampler uSampler;

void main()
{
    vec4 texel = texture(sampler2D(uTexture, uSampler), fsin_TexCoord);
    fsout_Color = min(texel * fsin_Color * 2.0, vec4(1.0));
}
";

        [StructLayout(LayoutKind.Sequential)]
        private struct UiVertex
        {
            public Vector2 Position;
            public Vector2 TexCoord;
            public uint Color;

            /// <summary>Clip-space depth (z / w); only depth-tested batches compare it.</summary>
            public float Depth;

            public const uint SizeInBytes = 24;
        }

        private readonly record struct Batch(ResourceSet Texture, UiBlendMode Blend, int FirstVertex, int VertexCount, UiClip? Clip, bool DepthTested);

        /// <summary>
        /// While set, quads are drawn at this clip-space depth (z / w of the 3D pass's projection) and tested against
        /// the scene's depth buffer without writing it, so walls and models in front hide them pixel by pixel (in-world
        /// name plates). Null = the ordinary overlay. Has no effect when the framebuffer has no depth attachment.
        /// </summary>
        public float? Depth { get; set; }

        /// <summary>
        /// Multiplies the opacity of every quad drawn while set, 0-1 (an event's interface fade); reset to 1 by
        /// <see cref="Begin"/>.
        /// </summary>
        public float Opacity { get; set; } = 1f;

        private UiClip? _clip;

        /// <summary>Clips every quad drawn until <see cref="ClearClip"/> to a screen rectangle (scrolling lists).</summary>
        public void SetClip(float x, float y, float width, float height)
        {
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            _clip = new UiClip(x0, y0, Math.Max(0, (int)MathF.Ceiling(x + width) - x0), Math.Max(0, (int)MathF.Ceiling(y + height) - y0));
        }

        public void ClearClip() => _clip = null;

        /// <summary>
        /// Texels trimmed from every edge of each source rectangle drawn while set (0 = none). Sprites scaled up with
        /// bilinear filtering sample half a texel past their rectangle, which picks up the neighbouring cell of the
        /// atlas as faint lines along the quad's edges; a half-texel inset keeps the samples inside (name plates).
        /// </summary>
        public float TexelInset { get; set; }

        /// <summary>
        /// Multiplies the width of every image part (<see cref="DrawImage(UiImage, float, float, float, UiColor?, UiStretch, UiBlendMode?)"/>,
        /// <see cref="DrawPart(UiSpritePart, float, float, float, UiColor?, UiStretch, UiBlendMode?)"/>) and every text advance
        /// drawn while set, 1 = none; the height is unchanged. <see cref="DrawTextureRect(string, float, float, float, float, float, float, float, float, UiColor)"/>
        /// takes its width as given and is not affected.
        /// Retail draws the in-world name plates about 1.69 times as wide as tall (#1021); reset to 1 by <see cref="Begin"/>.
        /// </summary>
        public float WidthScale { get; set; } = 1f;

        private readonly GraphicsDevice _gd;
        private readonly Pipeline[] _pipelines;

        /// <summary>The same pipelines with the depth test on (write off), for <see cref="Depth"/>; null without a depth attachment.</summary>
        private readonly Pipeline[]? _depthPipelines;
        private readonly ResourceLayout _uniformLayout;
        private readonly ResourceLayout _textureLayout;
        private readonly DeviceBuffer _uniformBuffer;
        private readonly ResourceSet _uniformSet;
        private readonly Sampler _sampler;
        private readonly CommandList _commandList;
        /// <summary>Whether <c>_commandList</c> is recording: still true after a frame threw before ending it (<see cref="FrameRecording"/>).</summary>
        private bool _recording;
        private readonly Shader[] _shaders;
        private DeviceBuffer _vertexBuffer;
        private uint _vertexCapacity;

        private readonly Dictionary<string, (Texture Texture, TextureView View, ResourceSet Set)?> _textures = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<UiVertex> _vertices = new();
        private readonly List<Batch> _batches = new();
        private UiResourceLibrary? _library;
        private bool _disposed;

        /// <summary>Quads submitted in the last frame.</summary>
        public int LastQuadCount { get; private set; }

        /// <summary>Draw calls (batches) submitted in the last frame, for the performance overlay (#30).</summary>
        public int LastDrawCalls { get; private set; }

        public StockUiRenderer(GraphicsDevice gd, OutputDescription outputs)
        {
            _gd = gd ?? throw new ArgumentNullException(nameof(gd));
            var factory = gd.ResourceFactory;

            _uniformLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("StockUiUniforms", ResourceKind.UniformBuffer, ShaderStages.Vertex)));
            _textureLayout = factory.CreateResourceLayout(new ResourceLayoutDescription(
                new ResourceLayoutElementDescription("uTexture", ResourceKind.TextureReadOnly, ShaderStages.Fragment),
                new ResourceLayoutElementDescription("uSampler", ResourceKind.Sampler, ShaderStages.Fragment)));
            _uniformBuffer = factory.CreateBuffer(new BufferDescription(16, BufferUsage.UniformBuffer | BufferUsage.Dynamic));
            _uniformSet = factory.CreateResourceSet(new ResourceSetDescription(_uniformLayout, _uniformBuffer));

            // Bilinear with wrap addressing: the UI is scaled from its 512 x 448 layout and backgrounds tile.
            _sampler = factory.CreateSampler(new SamplerDescription(
                SamplerAddressMode.Wrap, SamplerAddressMode.Wrap, SamplerAddressMode.Wrap,
                SamplerFilter.MinLinear_MagLinear_MipPoint, null, 0, 0, 0, 0, SamplerBorderColor.TransparentBlack));

            _shaders = factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, System.Text.Encoding.UTF8.GetBytes(VertexShaderGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, System.Text.Encoding.UTF8.GetBytes(FragmentShaderGlsl), "main"));

            var vertexLayout = new VertexLayoutDescription(
                new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
                new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2),
                new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm),
                new VertexElementDescription("Depth", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float1));

            // One pipeline per part blend mode: alpha, additive, and darkening (destination minus source).
            var blends = new[]
            {
                BlendStateDescription.SingleAlphaBlend,
                new BlendStateDescription(RgbaFloat.Black, new BlendAttachmentDescription(true,
                    BlendFactor.SourceAlpha, BlendFactor.One, BlendFunction.Add,
                    BlendFactor.Zero, BlendFactor.One, BlendFunction.Add)),
                new BlendStateDescription(RgbaFloat.Black, new BlendAttachmentDescription(true,
                    BlendFactor.SourceAlpha, BlendFactor.One, BlendFunction.ReverseSubtract,
                    BlendFactor.Zero, BlendFactor.One, BlendFunction.Add)),
            };
            Pipeline[] CreatePipelines(DepthStencilStateDescription depth)
            {
                var pipelines = new Pipeline[blends.Length];
                for (int i = 0; i < blends.Length; i++)
                {
                    pipelines[i] = factory.CreateGraphicsPipeline(new GraphicsPipelineDescription
                    {
                        BlendState = blends[i],
                        DepthStencilState = depth,
                        RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise,
                            depthClipEnabled: false, scissorTestEnabled: true),
                        PrimitiveTopology = PrimitiveTopology.TriangleList,
                        ResourceLayouts = new[] { _uniformLayout, _textureLayout },
                        ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, _shaders),
                        Outputs = outputs,
                    });
                }
                return pipelines;
            }
            _pipelines = CreatePipelines(DepthStencilStateDescription.Disabled);
            if (outputs.DepthAttachment != null)
            {
                // The 3D pass clears depth to 1 and tests LessEqual; the UI tests the same way and never writes it.
                _depthPipelines = CreatePipelines(new DepthStencilStateDescription(depthTestEnabled: true, depthWriteEnabled: false, ComparisonKind.LessEqual));
            }

            _vertexCapacity = 6 * 1024;
            _vertexBuffer = factory.CreateBuffer(new BufferDescription(_vertexCapacity * UiVertex.SizeInBytes, BufferUsage.VertexBuffer | BufferUsage.Dynamic));
            _commandList = factory.CreateCommandList();
        }

        private readonly List<(float X, float Y, float Width, float Height)> _drawnWindows = new();

        /// <summary>
        /// The screen rectangle of every window <see cref="DrawMenu"/> has drawn this frame, in drawing order: the HUD's
        /// compass hides under any window drawn after the log, a menu placement or not (the item info window, #506).
        /// </summary>
        public IReadOnlyList<(float X, float Y, float Width, float Height)> DrawnWindows => _drawnWindows;

        /// <summary>Drops the windows drawn since <see cref="DrawnWindows"/> had <paramref name="count"/> entries: they do not hide the compass.</summary>
        public void ForgetDrawnWindows(int count) => _drawnWindows.RemoveRange(count, _drawnWindows.Count - count);

        /// <summary>The batches no later quad may join: what is drawn from here can be moved under what came before.</summary>
        private int _sealedBatches;

        /// <summary>
        /// Where the frame's first window effect panel starts in the draw order, null while none has been drawn: the compass,
        /// drawn last, goes under the panels (retail covers it with them, PR #1388 review).
        /// </summary>
        public int? EffectPanelsFrom { get; private set; }

        /// <summary>Notes that a window effect panel is drawn next (<see cref="EffectPanelsFrom"/>).</summary>
        public void MarkEffectPanel() => EffectPanelsFrom ??= Mark();

        /// <summary>Ends the current batch and returns the draw-order position after it, for <see cref="MoveUnder"/>.</summary>
        public int Mark() => _sealedBatches = _batches.Count;

        /// <summary>Moves what was drawn since <paramref name="from"/> (a <see cref="Mark"/>) under what was drawn from <paramref name="under"/> on.</summary>
        public void MoveUnder(int from, int under)
        {
            MoveRange(_batches, from, under);
            // The last batch's vertices are no longer the newest, so nothing drawn next may join it.
            Mark();
        }

        /// <summary>Moves the items from <paramref name="from"/> to the end of <paramref name="list"/> to index <paramref name="to"/>, in order.</summary>
        internal static void MoveRange<T>(List<T> list, int from, int to)
        {
            if (to >= from) return;
            var moved = list.GetRange(from, list.Count - from);
            list.RemoveRange(from, moved.Count);
            list.InsertRange(to, moved);
        }

        /// <summary>
        /// How many help bars (<see cref="StockUiHelpBar"/>) were drawn this frame: the HUD draws the generic one for an open
        /// menu only when no window drew its own (#313).
        /// </summary>
        public int HelpBarsDrawn { get; set; }

        /// <summary>
        /// The screen scale (screen px per layout px) of a window with a size of its own but no place of its own (#621 round 2:
        /// <see cref="StockUiWindowIds.HelpBar"/>, <see cref="StockUiWindowIds.ItemInfo"/>, <see cref="StockUiWindowIds.Prompt"/>,
        /// <see cref="StockUiWindowIds.CheckComment"/>, <see cref="StockUiWindowIds.EventText"/>): the global scale times its own,
        /// set by the HUD each frame. Null (no HUD, the tests) leaves each window at its parent's scale.
        /// </summary>
        public Func<string, float>? OwnWindowScale { get; set; }

        /// <summary>A window's own screen scale (<see cref="OwnWindowScale"/>), else <paramref name="parentScale"/>.</summary>
        public float ScaleOf(string windowId, float parentScale) => OwnWindowScale?.Invoke(windowId) ?? parentScale;

        /// <summary>
        /// The windows with a size but no place of their own drawn this frame (#621 round 2), which the HUD registers with the
        /// unlocked UI's drag state so each gets a resize handle: the window id, its frame, where it was drawn, its drawn size
        /// (screen px) and the corner a resize keeps in place.
        /// </summary>
        public List<StockUiResizableWindow> ResizableWindows { get; } = new();

        /// <summary>Records a window drawn this frame for its resize handle (<see cref="ResizableWindows"/>); the first one of an id wins.</summary>
        public void ReportResizable(string windowId, UiMenuFrame frame, StockUiPlacement at, float width, float height, UiAnchor fixedCorner)
        {
            foreach (var w in ResizableWindows) if (w.WindowId == windowId) return;
            ResizableWindows.Add(new StockUiResizableWindow(windowId, frame, at, width, height, fixedCorner));
        }

        /// <summary>
        /// The help bar's bottom edge on screen this frame (screen px) while one shows over the menus at the top left, and its
        /// authored bottom (layout px): the menus there that the player has not moved are drawn below it, so a help bar larger
        /// than they are never covers them (#621 round 2, <see cref="StockUiWindowPlacement.BelowHelpBar"/>). Null otherwise.
        /// </summary>
        public float? HelpBarBottom { get; set; }

        /// <summary>The help bar's authored top and bottom edges (layout px); see <see cref="HelpBarBottom"/>.</summary>
        public float HelpBarAuthoredTop { get; set; }

        public float HelpBarAuthoredBottom { get; set; }

        /// <summary>
        /// Starts a frame's UI. Textures come from the given library (the GPU cache is dropped when it changes).
        /// </summary>
        public void Begin(UiResourceLibrary library)
        {
            if (!ReferenceEquals(library, _library))
            {
                ReleaseTextures();
                _library = library;
            }
            _vertices.Clear();
            _batches.Clear();
            _sealedBatches = 0;
            EffectPanelsFrom = null;
            _drawnWindows.Clear();
            HelpBarsDrawn = 0;
            ResizableWindows.Clear();
            HelpBarBottom = null;
            Depth = null;
            TexelInset = 0;
            WidthScale = 1f;
            Opacity = 1f;
        }

        /// <summary>
        /// Draws every part of an image with its top-left layout origin at (x, y) screen pixels, scaled by
        /// <paramref name="scale"/> screen pixels per layout pixel. <paramref name="tint"/> multiplies each part's
        /// colour (half-scale: 0x80 = unchanged); <paramref name="blend"/>, when given, replaces the parts' own blend mode
        /// (for sprites the client draws its own way, such as the item info window's additive marks).
        /// </summary>
        public void DrawImage(UiImage image, float x, float y, float scale, UiColor? tint = null, UiStretch stretch = default, UiBlendMode? blend = null)
        {
            foreach (var part in image.Parts) DrawPart(part, x, y, scale, tint, stretch, blend);
        }

        public void DrawPart(UiSpritePart part, float x, float y, float scale, UiColor? tint = null, UiStretch stretch = default, UiBlendMode? blend = null)
        {
            if (_library == null || !TryGetTrimmedTextureSet(part.TrimmedTextureName, out var set, out float texWidth, out float texHeight)) return;

            // A part that spans the stretch pivot grows and samples proportionally more of its (wrapping) texture,
            // so tiled backgrounds keep their texel density instead of smearing.
            float srcWidth = part.SourceWidth, srcHeight = part.SourceHeight;
            float quadWidth = part.TopRight.X - part.TopLeft.X, quadHeight = part.BottomLeft.Y - part.TopLeft.Y;
            if (stretch.ExtraX != 0 && part.TopLeft.X < stretch.PivotX && part.TopRight.X >= stretch.PivotX && quadWidth > 0)
                srcWidth += stretch.ExtraX * srcWidth / quadWidth;
            if (stretch.ExtraY != 0 && part.TopLeft.Y < stretch.PivotY && part.BottomLeft.Y >= stretch.PivotY && quadHeight > 0)
                srcHeight += stretch.ExtraY * srcHeight / quadHeight;

            float inset = srcWidth > 2 * TexelInset && srcHeight > 2 * TexelInset ? TexelInset : 0;
            float u0 = (part.SourceX + inset) / texWidth, v0 = (part.SourceY + inset) / texHeight;
            float u1 = (part.SourceX + srcWidth - inset) / texWidth, v1 = (part.SourceY + srcHeight - inset) / texHeight;

            Vector2 pTL = Point(part.TopLeft, x, y, scale, stretch), pTR = Point(part.TopRight, x, y, scale, stretch);
            Vector2 pBL = Point(part.BottomLeft, x, y, scale, stretch), pBR = Point(part.BottomRight, x, y, scale, stretch);
            if (inset == 0) ClampScaledEdges(part, srcWidth, srcHeight, texWidth, texHeight, pTL, pTR, pBL, ref u0, ref v0, ref u1, ref v1);
            ApplyFlips(part, ref u0, ref v0, ref u1, ref v1);
            if (inset > 0)
            {
                // Trim the quad by the same share as the source so the sprite keeps its size per texel.
                float fx = inset / srcWidth, fy = inset / srcHeight;
                Vector2 At(float a, float b) => Vector2.Lerp(Vector2.Lerp(pTL, pTR, a), Vector2.Lerp(pBL, pBR, a), b);
                (pTL, pTR, pBL, pBR) = (At(fx, fy), At(1 - fx, fy), At(fx, 1 - fy), At(1 - fx, 1 - fy));
            }

            var tl = new UiVertex { Position = pTL, TexCoord = new Vector2(u0, v0), Color = Pack(part.ColorTopLeft, tint) };
            var tr = new UiVertex { Position = pTR, TexCoord = new Vector2(u1, v0), Color = Pack(part.ColorTopRight, tint) };
            var bl = new UiVertex { Position = pBL, TexCoord = new Vector2(u0, v1), Color = Pack(part.ColorBottomLeft, tint) };
            var br = new UiVertex { Position = pBR, TexCoord = new Vector2(u1, v1), Color = Pack(part.ColorBottomRight, tint) };

            AddQuad(set, blend ?? part.BlendMode, tl, tr, bl, br);
        }

        /// <summary>
        /// Draws every part of an image with its layout points mapped to screen pixels by <paramref name="transform"/>
        /// (for sprites the client turns or places freely, such as the target cursor).
        /// </summary>
        public void DrawImage(UiImage image, Matrix3x2 transform, UiColor? tint = null)
        {
            foreach (var part in image.Parts) DrawPart(part, transform, tint);
        }

        /// <summary>One part with its corners put through <paramref name="transform"/> (layout to screen pixels).</summary>
        public void DrawPart(UiSpritePart part, Matrix3x2 transform, UiColor? tint = null)
        {
            if (_library == null) return;
            if (!TryGetTrimmedTextureSet(part.TrimmedTextureName, out var set, out float texWidth, out float texHeight)) return;
            float u0 = part.SourceX / texWidth, v0 = part.SourceY / texHeight;
            float u1 = (part.SourceX + part.SourceWidth) / texWidth, v1 = (part.SourceY + part.SourceHeight) / texHeight;
            ApplyFlips(part, ref u0, ref v0, ref u1, ref v1);
            Vector2 P(UiPoint p) => Vector2.Transform(new Vector2(p.X, p.Y), transform);
            AddQuad(set, part.BlendMode,
                new UiVertex { Position = P(part.TopLeft), TexCoord = new Vector2(u0, v0), Color = Pack(part.ColorTopLeft, tint) },
                new UiVertex { Position = P(part.TopRight), TexCoord = new Vector2(u1, v0), Color = Pack(part.ColorTopRight, tint) },
                new UiVertex { Position = P(part.BottomLeft), TexCoord = new Vector2(u0, v1), Color = Pack(part.ColorBottomLeft, tint) },
                new UiVertex { Position = P(part.BottomRight), TexCoord = new Vector2(u1, v1), Color = Pack(part.ColorBottomRight, tint) });
        }

        /// <summary>
        /// A part drawn larger or smaller than its texels (any UI scale but 1) samples half a texel inside its source rectangle
        /// at each edge, the quad keeping its size. Bilinear filtering at a scaled edge otherwise blends in the texel beyond the
        /// rectangle: the neighbouring cell of the atlas, or across the texture through the wrapping sampler. The menus' rows are
        /// two parts side by side (<c>buttonto</c> 16,0 48 x 16 and 0,16 40 x 16, meeting at x 66 of <c>menuwind</c>), so that
        /// blend drew a dark line down the main and command menus at any scale but 1, and a dark edge on each row's left end
        /// (#621 round 2; the DAT's texels are clean: at 1:1 every sample lands on a texel's centre). At 1:1 nothing changes.
        /// </summary>
        private static void ClampScaledEdges(UiSpritePart part, float srcWidth, float srcHeight, float texWidth, float texHeight,
            Vector2 pTL, Vector2 pTR, Vector2 pBL, ref float u0, ref float v0, ref float u1, ref float v1)
        {
            if (srcWidth <= 0 || srcHeight <= 0) return;
            float across = Vector2.Distance(pTL, pTR) / srcWidth, down = Vector2.Distance(pTL, pBL) / srcHeight;
            if (Math.Abs(across - 1) < 0.01f && Math.Abs(down - 1) < 0.01f) return;
            // Before the flips, which swap the edges.
            float du = 0.5f / texWidth, dv = 0.5f / texHeight;
            if (srcWidth >= 1) { u0 += du; u1 -= du; }
            if (srcHeight >= 1) { v0 += dv; v1 -= dv; }
        }

        /// <summary>
        /// A part's flags mirror its texture: bit 0 horizontally, bit 1 vertically. The lock-on overlay (windowps image
        /// 212) draws its four corner brackets from one bracket texel rect with flags 0/1/2/3, and its left arrow as the
        /// right arrow with bit 0.
        /// </summary>
        private static void ApplyFlips(UiSpritePart part, ref float u0, ref float v0, ref float u1, ref float v1)
        {
            if ((part.Flags & 0x01) != 0) (u0, u1) = (u1, u0);
            if ((part.Flags & 0x02) != 0) (v0, v1) = (v1, v0);
        }

        private void AddQuad(ResourceSet set, UiBlendMode blend, UiVertex tl, UiVertex tr, UiVertex bl, UiVertex br)
        {
            int first = _vertices.Count;
            bool depthTested = Depth.HasValue && _depthPipelines != null;
            float depth = depthTested ? Depth!.Value : 0.0f;
            tl.Depth = depth; tr.Depth = depth; bl.Depth = depth; br.Depth = depth;
            _vertices.Add(tl); _vertices.Add(tr); _vertices.Add(bl);
            _vertices.Add(tr); _vertices.Add(br); _vertices.Add(bl);

            if (_batches.Count > _sealedBatches && ReferenceEquals(_batches[^1].Texture, set) && _batches[^1].Blend == blend && _batches[^1].Clip == _clip
                && _batches[^1].DepthTested == depthTested)
            {
                var last = _batches[^1];
                _batches[^1] = last with { VertexCount = last.VertexCount + 6 };
            }
            else
            {
                _batches.Add(new Batch(set, blend, first, 6, _clip, depthTested));
            }
        }

        /// <summary>
        /// Draws a rectangle of a UI texture (texture pixels) into a screen rectangle, modulated by a half-scale colour.
        /// For elements the client composes itself rather than from element groups (gauges, markers).
        /// </summary>
        public void DrawTextureRect(string textureName, float srcX, float srcY, float srcWidth, float srcHeight,
            float x, float y, float width, float height, UiColor color) =>
            DrawTextureRect(textureName, srcX, srcY, srcWidth, srcHeight, x, y, width, height, color, color, UiBlendMode.Alpha);

        /// <summary>
        /// As <see cref="DrawTextureRect(string, float, float, float, float, float, float, float, float, UiColor)"/>,
        /// with the colour graded from the left edge to the right edge.
        /// </summary>
        public void DrawTextureRect(string textureName, float srcX, float srcY, float srcWidth, float srcHeight,
            float x, float y, float width, float height, UiColor left, UiColor right, UiBlendMode blend = UiBlendMode.Alpha)
        {
            if (_library == null || width <= 0 || height <= 0) return;
            if (!TryGetTextureSet(textureName, out var set, out float texWidth, out float texHeight)) return;

            float inset = TexelInset;
            if (inset > 0 && srcWidth > 2 * inset && srcHeight > 2 * inset)
            {
                float dx = width * inset / srcWidth, dy = height * inset / srcHeight;
                x += dx; y += dy; width -= 2 * dx; height -= 2 * dy;
            }
            else
            {
                inset = 0;
            }
            float u0 = (srcX + inset) / texWidth, v0 = (srcY + inset) / texHeight;
            float u1 = (srcX + srcWidth - inset) / texWidth, v1 = (srcY + srcHeight - inset) / texHeight;
            uint cl = Pack(left, null), cr = Pack(right, null);
            AddQuad(set, blend,
                new UiVertex { Position = new Vector2(x, y), TexCoord = new Vector2(u0, v0), Color = cl },
                new UiVertex { Position = new Vector2(x + width, y), TexCoord = new Vector2(u1, v0), Color = cr },
                new UiVertex { Position = new Vector2(x, y + height), TexCoord = new Vector2(u0, v1), Color = cl },
                new UiVertex { Position = new Vector2(x + width, y + height), TexCoord = new Vector2(u1, v1), Color = cr });
        }

        /// <summary>
        /// Draws a rectangle of a UI texture centred on (<paramref name="centerX"/>, <paramref name="centerY"/>) at
        /// <paramref name="size"/> x <paramref name="size"/>, turned <paramref name="degrees"/> clockwise on the screen (a
        /// sprite the DAT stores tilted, such as the home point crystal).
        /// </summary>
        public void DrawTextureRectRotated(string textureName, float srcX, float srcY, float srcWidth, float srcHeight,
            float centerX, float centerY, float size, float degrees, UiColor color)
        {
            if (_library == null || size <= 0) return;
            if (!TryGetTextureSet(textureName, out var set, out float texWidth, out float texHeight)) return;
            // Half a texel in from each edge: the turned quad's edges otherwise filter in the opposite edge's texels (the UI
            // sampler wraps), a stray line beside the home point crystal.
            float u0 = (srcX + 0.5f) / texWidth, v0 = (srcY + 0.5f) / texHeight;
            float u1 = (srcX + srcWidth - 0.5f) / texWidth, v1 = (srcY + srcHeight - 0.5f) / texHeight;
            float angle = degrees * MathF.PI / 180f, cos = MathF.Cos(angle), sin = MathF.Sin(angle), h = size * 0.5f;
            Vector2 Corner(float dx, float dy) => new(centerX + dx * cos - dy * sin, centerY + dx * sin + dy * cos);
            uint c = Pack(color, null);
            AddQuad(set, UiBlendMode.Alpha,
                new UiVertex { Position = Corner(-h, -h), TexCoord = new Vector2(u0, v0), Color = c },
                new UiVertex { Position = Corner(h, -h), TexCoord = new Vector2(u1, v0), Color = c },
                new UiVertex { Position = Corner(-h, h), TexCoord = new Vector2(u0, v1), Color = c },
                new UiVertex { Position = Corner(h, h), TexCoord = new Vector2(u1, v1), Color = c });
        }

        /// <summary>
        /// Draws a rectangle (texture pixels) of a texture that does not come from the UI library (the log font's glyph
        /// atlas), cached under <paramref name="cacheKey"/>, alpha-blended unless <paramref name="blend"/> says otherwise.
        /// </summary>
        public void DrawTextureRegion(string cacheKey, DecodedTexture texture, float srcX, float srcY, float srcWidth, float srcHeight,
            float x, float y, float width, float height, UiColor color, UiBlendMode blend = UiBlendMode.Alpha)
        {
            if (width <= 0 || height <= 0) return;
            if (!_textures.TryGetValue(cacheKey, out var entry))
            {
                entry = Upload(texture);
                _textures[cacheKey] = entry;
            }
            if (entry is not { } e) return;
            float u0 = srcX / texture.Width, v0 = srcY / texture.Height, u1 = (srcX + srcWidth) / texture.Width, v1 = (srcY + srcHeight) / texture.Height;
            uint c = Pack(color, null);
            AddQuad(e.Set, blend,
                new UiVertex { Position = new Vector2(x, y), TexCoord = new Vector2(u0, v0), Color = c },
                new UiVertex { Position = new Vector2(x + width, y), TexCoord = new Vector2(u1, v0), Color = c },
                new UiVertex { Position = new Vector2(x, y + height), TexCoord = new Vector2(u0, v1), Color = c },
                new UiVertex { Position = new Vector2(x + width, y + height), TexCoord = new Vector2(u1, v1), Color = c });
        }

        /// <summary>
        /// Draws a solid rectangle in <paramref name="color"/> (half scale, as every vertex colour here) with
        /// <paramref name="blend"/>: the Treasure Pool's roll boxes, which retail adds onto the scene (#1080). It draws from
        /// a pure white texel, so the colour is exact; the centre of <c>colorbal</c> that other fills sample is not quite
        /// white and opaque (an added box drawn from it came out at about 0.7 of its colour in game).
        /// </summary>
        public void FillRect(float x, float y, float width, float height, UiColor color, UiBlendMode blend = UiBlendMode.Alpha)
        {
            if (width <= 0 || height <= 0) return;
            if (WhiteSet() is not { } white) return;
            uint c = Pack(color, null);
            AddQuad(white, blend,
                new UiVertex { Position = new Vector2(x, y), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(x + width, y), TexCoord = Vector2.UnitX, Color = c },
                new UiVertex { Position = new Vector2(x, y + height), TexCoord = Vector2.UnitY, Color = c },
                new UiVertex { Position = new Vector2(x + width, y + height), TexCoord = Vector2.One, Color = c });
        }

        /// <summary>Draws a solid line between two screen points (the Mog House layout's grid, #93).</summary>
        public void DrawLine(Vector2 from, Vector2 to, float thickness, UiColor color)
        {
            var along = to - from;
            float length = along.Length();
            if (length < 0.001f) return;
            if (WhiteSet() is not { } white) return;
            var side = new Vector2(-along.Y, along.X) * (thickness * 0.5f / length);
            uint c = Pack(color, null);
            AddQuad(white, UiBlendMode.Alpha,
                new UiVertex { Position = from - side, TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = to - side, TexCoord = Vector2.UnitX, Color = c },
                new UiVertex { Position = from + side, TexCoord = Vector2.UnitY, Color = c },
                new UiVertex { Position = to + side, TexCoord = Vector2.One, Color = c });
        }

        /// <summary>
        /// Draws a whole texture that does not come from the UI library (status icons), cached under
        /// <paramref name="cacheKey"/> (prefix it so it cannot collide with library texture names).
        /// </summary>
        public void DrawTexture(string cacheKey, DecodedTexture texture, float x, float y, float width, float height, UiColor color)
        {
            if (width <= 0 || height <= 0) return;
            if (!_textures.TryGetValue(cacheKey, out var entry))
            {
                entry = Upload(texture);
                _textures[cacheKey] = entry;
            }
            if (entry is not { } e) return;
            uint c = Pack(color, null);
            AddQuad(e.Set, UiBlendMode.Alpha,
                new UiVertex { Position = new Vector2(x, y), TexCoord = new Vector2(0, 0), Color = c },
                new UiVertex { Position = new Vector2(x + width, y), TexCoord = new Vector2(1, 0), Color = c },
                new UiVertex { Position = new Vector2(x, y + height), TexCoord = new Vector2(0, 1), Color = c },
                new UiVertex { Position = new Vector2(x + width, y + height), TexCoord = new Vector2(1, 1), Color = c });
        }

        // Window border: the skin's "hfr1" strip (rows 0-2: dark, light, dark) along the frame's top and bottom edges,
        // added onto the background (the bottom line reads lavender, 205/206/246 over a 32/23/72 background) at about
        // 85% and fading out over 16 pixels at each end; measured from Windower captures of the party window. The DAT
        // authors only the background and title, so the client draws this itself.
        private const string BorderTexture = "hfr1";
        private const float BorderFade = 16, BorderThickness = 3;
        private static readonly UiColor BorderColor = new(0x80, 0x80, 0x80, 0x6C);
        private static readonly UiColor BorderClear = new(0x80, 0x80, 0x80, 0x00);

        /// <summary>
        /// Draws the client's window border lines along the top and bottom of a frame (layout width/height).
        /// <paramref name="topGap"/> (layout pixels from the left edge) leaves a break in the top line, where retail
        /// writes a log window's title over it. <paramref name="fadeLength"/> overrides the end fade (layout pixels) and
        /// <paramref name="sourceRow"/> the strip's first row: the lobby DAT's own <c>hfr1</c> (32 x 32) has a transparent
        /// row 0 and its line in rows 1-3 (102 / 205 / 102), where the window skins' strip starts at row 0.
        /// </summary>
        public void DrawWindowBorder(float x, float y, float width, float height, float scale, (float Start, float End)? topGap = null,
            float? fadeLength = null, float sourceRow = 0)
        {
            float fade = Math.Min(fadeLength ?? BorderFade, width / 2);
            float row = sourceRow;
            bool top = true;
            for (int edge = 0; edge < 2; edge++)
            {
                float edgeY = edge == 0 ? y : y + (height - BorderThickness) * scale;
                float h = BorderThickness * scale;
                DrawTextureRect(BorderTexture, 0, row, fade, BorderThickness, x, edgeY, fade * scale, h, BorderClear, BorderColor, UiBlendMode.Add);
                float from = fade, to = width - fade;
                if (top && topGap is { } gap && gap.End > from && gap.Start < to)
                {
                    DrawBorderSpan(x, edgeY, from, Math.Max(from, gap.Start), h, scale, row);
                    DrawBorderSpan(x, edgeY, Math.Min(to, gap.End), to, h, scale, row);
                }
                else
                {
                    DrawBorderSpan(x, edgeY, from, to, h, scale, row);
                }
                DrawTextureRect(BorderTexture, width - fade, row, fade, BorderThickness, x + (width - fade) * scale, edgeY, fade * scale, h, BorderColor, BorderClear, UiBlendMode.Add);
                top = false;
            }
        }

        private void DrawBorderSpan(float x, float edgeY, float from, float to, float h, float scale, float row = 0)
        {
            if (to <= from) return;
            DrawTextureRect(BorderTexture, from, row, to - from, BorderThickness, x + from * scale, edgeY, (to - from) * scale, h, BorderColor, BorderColor, UiBlendMode.Add);
        }

        /// <summary>
        /// Draws a menu window at a placement: the frame's plain images (reference kind 0), then each button's.
        /// Frames are the persistent windows; buttons draw their unselected state. <paramref name="frameWidth"/>
        /// widens or narrows the frame (layout pixels): its right half moves and parts spanning the middle stretch;
        /// <paramref name="frameHeight"/> does the same vertically (its bottom half moves). With
        /// <paramref name="opaqueBody"/> the whole background, title band included, is drawn opaque (every stock window but an
        /// unselected log, the help bar and the engaged vitals block, #454); without it the authored translucent gradient
        /// is kept (those three, #442). <paramref name="topBorderGap"/> breaks the
        /// top border line for a title. <paramref name="border"/> false leaves out the client's border lines (the lobby's
        /// screens and prompts, whose frames carry their own edges). <paramref name="bodyLayers"/> above 0 draws the background
        /// as the full-screen log's: that many times over, its authored gradient kept at the authored height from the top edge
        /// and opaque below when the frame is taller (<see cref="DrawLayeredBody"/>).
        /// </summary>
        public void DrawMenu(UiMenuDefinition menu, StockUiPlacement placement, bool includeButtons = true, float? frameWidth = null,
            Predicate<UiSpritePart>? excludeFramePart = null, bool opaqueBody = false, float? frameHeight = null,
            (float Start, float End)? topBorderGap = null, UiImage? frameImage = null, bool border = true, int bodyLayers = 0)
        {
            if (_library == null || placement.Hidden) return;
            var stretch = frameWidth is { } w ? UiStretch.Horizontal(menu.Frame.Width, w) : default;
            if (frameHeight is { } fh)
            {
                stretch = frameWidth is null
                    ? new UiStretch(float.MaxValue, 0, menu.Frame.ImageHeight * 0.5f, fh - menu.Frame.ImageHeight)
                    : stretch with { PivotY = menu.Frame.ImageHeight * 0.5f, ExtraY = fh - menu.Frame.ImageHeight };
            }
            float borderWidth = frameWidth ?? menu.Frame.Width;
            float borderHeight = frameHeight ?? menu.Frame.Height;
            _drawnWindows.Add((placement.X, placement.Y, borderWidth * placement.Scale, borderHeight * placement.Scale));
            // A client-built frame image (a composed command menu) stands in for the frame's kind-0 references.
            if (frameImage != null)
            {
                DrawFrameImage(frameImage);
            }
            else
            {
                // Index loops: a foreach over the list interfaces boxes an enumerator per window per frame (#724).
                var frameShapes = menu.Frame.Shapes;
                for (int i = 0; i < frameShapes.Count; i++)
                {
                    var shape = frameShapes[i];
                    if (shape.Kind == 0 && _library.TryGetImage(shape, out var image)) DrawFrameImage(image);
                }
            }
            if (!includeButtons) return;
            var buttons = menu.Buttons;
            for (int b = 0; b < buttons.Count; b++)
            {
                var button = buttons[b];
                float bx = placement.X + button.X * placement.Scale, by = placement.Y + button.Y * placement.Scale;
                var shapes = button.Shapes;
                for (int i = 0; i < shapes.Count; i++)
                {
                    var shape = shapes[i];
                    if (shape.Kind == 0 && _library.TryGetImage(shape, out var image)) DrawImage(image, bx, by, placement.Scale);
                }
            }

            void DrawFrameImage(UiImage image)
            {
                // Background ("newtex") parts, then the client's border lines, then the rest (title and its band).
                bool hasBackground = false;
                foreach (var part in image.Parts)
                {
                    if (!IsBackground(part)) continue;
                    if (bodyLayers > 0) DrawLayeredBody(part, placement.X, placement.Y, placement.Scale, stretch, bodyLayers);
                    else DrawPart(part, placement.X, placement.Y, placement.Scale, null, stretch);
                    // A window asked to be opaque (every stock window but an unselected log, the help bar and the engaged
                    // vitals block) is drawn again with full alpha and the authored colour gradient, from its top edge:
                    // retail's menus, party, target and alliance windows are as opaque as its selected log (#454). The DAT
                    // authors the same 0x40 -> 0x7F alpha gradient on every window, so which ones are opaque is the client's
                    // rule, not data. Only the whole background is redrawn: an opaque body under a translucent title band
                    // read as a near-white header row over a bright scene (#442).
                    if (opaqueBody) DrawBodyPlate(part, placement.X, placement.Y, placement.Scale, stretch);
                    hasBackground = true;
                }
                if (hasBackground && border)
                    DrawWindowBorder(placement.X, placement.Y + BorderTop(image) * placement.Scale, borderWidth, borderHeight, placement.Scale, topBorderGap);
                // A baked "+ : ..." hint's key glyph is left out and the key or button in use drawn in its place (#360).
                StockUiHint? hint = HintFont != null && HintLabel?.Invoke() is { Text.Length: > 0 } label && StockUiButtonHints.HasHintGlyph(image) ? label : null;
                foreach (var part in image.Parts)
                {
                    if (IsBackground(part) || excludeFramePart?.Invoke(part) == true) continue;
                    if (hint != null && StockUiButtonHints.IsHintGlyph(part)) continue;
                    DrawPart(part, placement.X, placement.Y, placement.Scale, null, stretch);
                }
                if (hint is { } shown) DrawHint(shown, placement.X, placement.Y, placement.Scale);
            }
        }

        /// <summary>Where the key / button hint text comes from (null leaves the DAT's glyph); set by the HUD each frame (#360).</summary>
        public Func<StockUiHint>? HintLabel { get; set; }

        /// <summary>The font the hint text is drawn with.</summary>
        public UiFont? HintFont { get; set; }

        /// <summary>
        /// Draws the hint text in the key glyph's room (x 4 to 22, y 4 to 20 of the frame), shrunk to fit and centred;
        /// <paramref name="x"/> and <paramref name="y"/> are the frame's origin.
        /// </summary>
        // Nudges (authored pixels) that put the font's letters at the middle of the disc.
        private const float XboxLetterDx = 0.5f, XboxLetterDy = 1.25f;
        // The maintainer's placement of the letter on the disc (2026-10-19), in screen pixels: down 1, right 2 (5, then back 3).
        private const float XboxLetterShiftX = 2, XboxLetterShiftY = 1; // X only for the Y (its glyph's ink sits left of its advance); A, B and X are centred by their width

        private void DrawHint(StockUiHint hint, float x, float y, float scale)
        {
            // The chosen button art (Xbox variant 3 / PS4 variant 2), a little larger than the DAT's 16 px slot.
            if (ButtonGlyphArt.TryGet(hint, ButtonGlyphArt.Size * scale, out var art, out string artKey))
            {
                DrawTexture(artKey, art, x + ButtonGlyphArt.Left * scale, y + ButtonGlyphArt.Top * scale,
                    ButtonGlyphArt.Size * scale, ButtonGlyphArt.Size * scale, UiColor.Neutral);
                return;
            }
            if (hint.HasXboxFace)
            {
                // An Xbox face button: a black round disc (the photo button's white circle, "photobut" (0, 0) 20 x 20, tinted) with its
                // letter in the button's colour in the stock font; the DATs carry no lettered sprite.
                var letterColor = hint.XboxFace switch
                {
                    'A' => new UiColor(0x30, 0xC0, 0x50, 0x80),
                    'B' => new UiColor(0xD0, 0x30, 0x30, 0x80),
                    'X' => new UiColor(0x40, 0x70, 0xD8, 0x80),
                    _ => new UiColor(0xE0, 0xC0, 0x20, 0x80),
                };
                DrawTextureRect("photobut", 0, 0, 20, 20, x + 4 * scale, y + 4 * scale, 16 * scale, 16 * scale, new UiColor(0x10, 0x10, 0x10, 0x80));
                string letter = hint.XboxFace.ToString();
                var letterFont = HintFont!;
                float lw = letterFont.MeasureWidth(letter);
                DrawText(letterFont, letter, x + (12 - lw * 0.5f + XboxLetterDx) * scale + (hint.XboxFace == 'Y' ? XboxLetterShiftX : 0), y + (12 - letterFont.LineHeight * 0.5f + XboxLetterDy) * scale + XboxLetterShiftY, scale, letterColor);
                return;
            }
            if (hint.HasSprite)
            {
                // A face button: its round sprite (as the PS2 Triangle hint), 16 x 16 at (4, 4) of the frame.
                var white = UiColor.Neutral;
                DrawPart(new UiSpritePart
                {
                    TopLeft = new UiPoint(4, 4), TopRight = new UiPoint(20, 4), BottomLeft = new UiPoint(4, 20), BottomRight = new UiPoint(20, 20),
                    SourceX = (ushort)hint.SpriteX, SourceY = (ushort)hint.SpriteY, SourceWidth = 16, SourceHeight = 16,
                    ColorTopLeft = white, ColorTopRight = white, ColorBottomLeft = white, ColorBottomRight = white,
                    TextureName = "menu    marubatu",
                }, x, y, scale);
                return;
            }
            string text = hint.Text;
            var font = HintFont!;
            float width = 0;
            foreach (char c in text) width += font.GetAdvance(c);
            float room = StockUiButtonHints.GlyphRight - StockUiButtonHints.GlyphLeft;
            float fit = width <= room || width <= 0 ? 1f : Math.Max(0.4f, room / width);
            float textScale = scale * fit;
            float left = x + (StockUiButtonHints.GlyphLeft + Math.Max(0, (room - width * fit)) * 0.5f) * scale;
            float top = y + ((StockUiButtonHints.GlyphTop + StockUiButtonHints.GlyphBottom) * 0.5f - font.LineHeight * fit * 0.5f) * scale;
            DrawText(font, text, left, top, textScale);
        }

        /// <summary>
        /// Draws a line of text with the stock font; (x, y) is the line's top-left in screen pixels.
        /// Returns the pen position after the last glyph. <paramref name="tracking"/> font pixels are added to every glyph's
        /// advance, the last one's included; <c>UiFont.MeasureWidth</c> does not count them.
        /// </summary>
        public float DrawText(UiFont font, ReadOnlySpan<char> text, float x, float y, float scale, UiColor? color = null, float tracking = 0,
            UiBlendMode? blend = null)
        {
            // Glyphs carry their own dark outline in the font texture; no extra shadow is drawn. Added (<paramref name="blend"/>
            // Add) the outline only lightens what is behind it a little, so the text shows none.
            float pen = x;
            foreach (char c in text)
            {
                if (font.TryGetGlyph(c, out var glyph)) DrawImage(glyph, pen, y, scale, color, blend: blend);
                pen += (font.GetAdvance(c) + tracking) * scale * WidthScale;
            }
            return pen;
        }

        /// <summary>
        /// Submits the frame's UI to the framebuffer (drawn over whatever it already holds).
        /// </summary>
        /// <summary>Called right before the UI's command list is submitted (the GPU pass timer's start mark, #381).</summary>
        public Action? BeforeSubmit { get; set; }

        public void End(Framebuffer framebuffer, uint width, uint height)
        {
            LastQuadCount = _vertices.Count / 6;
            LastDrawCalls = _vertices.Count == 0 ? 0 : _batches.Count;
            if (_disposed || _vertices.Count == 0 || width == 0 || height == 0) return;

            EnsureVertexCapacity((uint)_vertices.Count);
            _gd.UpdateBuffer(_vertexBuffer, 0, CollectionsMarshal.AsSpan(_vertices));

            // Screen pixels -> NDC; Vulkan clip space has Y pointing down.
            float yScale = _gd.IsClipSpaceYInverted ? 2.0f / height : -2.0f / height;
            float yOffset = _gd.IsClipSpaceYInverted ? -1.0f : 1.0f;
            _gd.UpdateBuffer(_uniformBuffer, 0, new Vector4(2.0f / width, yScale, -1.0f, yOffset));

            FrameRecording.Begin(_gd, _commandList, ref _recording);
            _commandList.SetFramebuffer(framebuffer);
            _commandList.SetFullViewports();
            _commandList.SetFullScissorRects();
            _commandList.SetVertexBuffer(0, _vertexBuffer);
            (UiBlendMode Blend, bool DepthTested)? current = null;
            UiClip? currentClip = null;
            foreach (var batch in _batches)
            {
                if (current != (batch.Blend, batch.DepthTested))
                {
                    var pipelines = batch.DepthTested ? _depthPipelines! : _pipelines;
                    _commandList.SetPipeline(pipelines[(int)batch.Blend]);
                    _commandList.SetGraphicsResourceSet(0, _uniformSet);
                    current = (batch.Blend, batch.DepthTested);
                }
                if (batch.Clip != currentClip)
                {
                    if (batch.Clip is { } clip)
                    {
                        int cx = Math.Clamp(clip.X, 0, (int)width), cy = Math.Clamp(clip.Y, 0, (int)height);
                        int cw = Math.Clamp(clip.X + clip.Width, cx, (int)width) - cx, ch = Math.Clamp(clip.Y + clip.Height, cy, (int)height) - cy;
                        _commandList.SetScissorRect(0, (uint)cx, (uint)cy, (uint)Math.Max(1, cw), (uint)Math.Max(1, ch));
                    }
                    else
                    {
                        _commandList.SetFullScissorRects();
                    }
                    currentClip = batch.Clip;
                }
                _commandList.SetGraphicsResourceSet(1, batch.Texture);
                _commandList.Draw((uint)batch.VertexCount, 1, (uint)batch.FirstVertex, 0);
            }
            FrameRecording.End(_commandList, ref _recording);
            BeforeSubmit?.Invoke();
            _gd.SubmitCommands(_commandList);
        }

        /// <summary>
        /// Where a frame's client border starts, in layout pixels from the frame's top: 0, or the top of a background authored
        /// above it. The Raise window (resynus) starts its art 8 px up, the question written in it, and retail draws the border
        /// there (#1023); the frame's height is the art's. No other retail menu has background above its top.
        /// </summary>
        internal static float BorderTop(UiImage frameImage)
        {
            float top = 0;
            foreach (var part in frameImage.Parts)
            {
                if (IsBackground(part)) top = Math.Min(top, part.TopLeft.Y);
            }
            return top;
        }

        private static bool IsBackground(UiSpritePart part) =>
            part.TrimmedTextureName.Equals("newtex", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Draws a window background part again opaque, keeping the part's authored colour gradient.
        /// </summary>
        private void DrawBodyPlate(UiSpritePart part, float x, float y, float scale, UiStretch stretch)
        {
            if (_library == null || !TryGetTrimmedTextureSet(part.TrimmedTextureName, out var set, out float texWidth, out float texHeight)) return;
            float quadWidth = part.TopRight.X - part.TopLeft.X, quadHeight = part.BottomLeft.Y - part.TopLeft.Y;
            if (quadHeight <= 0 || quadWidth <= 0) return;
            float srcWidth = part.SourceWidth, srcHeight = part.SourceHeight;
            if (stretch.ExtraX != 0 && part.TopLeft.X < stretch.PivotX && part.TopRight.X >= stretch.PivotX)
                srcWidth += stretch.ExtraX * srcWidth / quadWidth;
            if (stretch.ExtraY != 0 && part.TopLeft.Y < stretch.PivotY && part.BottomLeft.Y >= stretch.PivotY)
                srcHeight += stretch.ExtraY * srcHeight / quadHeight;
            float u0 = part.SourceX / texWidth, v0 = part.SourceY / texHeight;
            float u1 = (part.SourceX + srcWidth) / texWidth, v1 = (part.SourceY + srcHeight) / texHeight;
            ApplyFlips(part, ref u0, ref v0, ref u1, ref v1);

            var tl = Point(part.TopLeft, x, y, scale, stretch);
            var tr = Point(part.TopRight, x, y, scale, stretch);
            var bl = Point(part.BottomLeft, x, y, scale, stretch);
            var br = Point(part.BottomRight, x, y, scale, stretch);
            AddQuad(set, part.BlendMode,
                new UiVertex { Position = tl, TexCoord = new Vector2(u0, v0), Color = Pack(Opaque(part.ColorTopLeft), null) },
                new UiVertex { Position = tr, TexCoord = new Vector2(u1, v0), Color = Pack(Opaque(part.ColorTopRight), null) },
                new UiVertex { Position = bl, TexCoord = new Vector2(u0, v1), Color = Pack(Opaque(part.ColorBottomLeft), null) },
                new UiVertex { Position = br, TexCoord = new Vector2(u1, v1), Color = Pack(Opaque(part.ColorBottomRight), null) });
        }

        /// <summary>
        /// A background part drawn as retail draws the full-screen log (2026-12-11, #1083): <paramref name="layers"/> times, so its
        /// alpha gradient compounds, at its authored height when <paramref name="stretch"/> makes it taller (the gradient stays
        /// where it is authored), and the rows below that opaque in its bottom colour, the texture running on. A window no taller
        /// than authored is the layered part squeezed to it. Retail's full log at 1920 x 1080 read 0.77 opaque 12 px under its
        /// top, 0.86 at 132, 0.96 at 252 and 1.0 from about 330 on; the 0x40 -> 0x7F gradient over 384 px drawn twice gives 0.77,
        /// 0.89, 0.97 and 1.0.
        /// </summary>
        private void DrawLayeredBody(UiSpritePart part, float x, float y, float scale, UiStretch stretch, int layers)
        {
            // The parts are built once per window part and height, not every frame the full log is open.
            if (!ReferenceEquals(part, _layeredPart) || stretch != _layeredStretch)
            {
                (_layeredAcross, _layeredBelow) = LayeredBodyParts(part, stretch);
                (_layeredPart, _layeredStretch) = (part, stretch);
            }
            var (across, below) = (_layeredAcross, _layeredBelow);
            for (int i = 0; i < layers; i++) DrawPart(part, x, y, scale, null, across);
            if (below != null) DrawBodyPlate(below, x, y, scale, across);
        }

        private UiSpritePart? _layeredPart, _layeredBelow;
        private UiStretch _layeredStretch, _layeredAcross;

        /// <summary>
        /// <see cref="DrawLayeredBody"/>'s geometry: the stretch the layered part is drawn with (horizontal only when
        /// <paramref name="stretch"/> makes it taller, so it keeps its authored height), and the part for the rows below it,
        /// drawn opaque: from the part's bottom edge down by the extra height, in its bottom colours, its source rows running on
        /// from the part's (the stripes continue). No part below for a frame no taller than authored.
        /// </summary>
        internal static (UiStretch Across, UiSpritePart? Below) LayeredBodyParts(UiSpritePart part, UiStretch stretch)
        {
            float quadHeight = part.BottomLeft.Y - part.TopLeft.Y;
            if (stretch.ExtraY <= 0 || quadHeight <= 0) return (stretch, null);
            var across = stretch with { PivotY = float.MaxValue, ExtraY = 0 };
            float rest = MathF.Ceiling(stretch.ExtraY);
            var below = new UiSpritePart
            {
                TopLeft = part.BottomLeft, TopRight = part.BottomRight,
                BottomLeft = part.BottomLeft with { Y = (short)Math.Min(short.MaxValue, part.BottomLeft.Y + rest) },
                BottomRight = part.BottomRight with { Y = (short)Math.Min(short.MaxValue, part.BottomRight.Y + rest) },
                SourceX = part.SourceX, SourceY = (ushort)(part.SourceY + part.SourceHeight), SourceWidth = part.SourceWidth,
                SourceHeight = (ushort)Math.Min(ushort.MaxValue, MathF.Ceiling(rest * part.SourceHeight / quadHeight)),
                Flags = part.Flags, TextureAttributes = part.TextureAttributes, TextureName = part.TextureName,
                ColorTopLeft = part.ColorBottomLeft, ColorTopRight = part.ColorBottomRight,
                ColorBottomLeft = part.ColorBottomLeft, ColorBottomRight = part.ColorBottomRight,
            };
            return (across, below);
        }

        private static UiColor Opaque(UiColor c) => c with { A = 0x80 };

        private Vector2 Point(UiPoint p, float x, float y, float scale, UiStretch stretch)
        {
            float px = p.X >= stretch.PivotX ? p.X + stretch.ExtraX : p.X;
            float py = p.Y >= stretch.PivotY ? p.Y + stretch.ExtraY : p.Y;
            return new Vector2(x + px * scale * WidthScale, y + py * scale);
        }

        private uint Pack(UiColor c, UiColor? tint)
        {
            int r = c.R, g = c.G, b = c.B, a = c.A;
            if (tint is { } t)
            {
                r = Math.Min(255, r * t.R / 0x80);
                g = Math.Min(255, g * t.G / 0x80);
                b = Math.Min(255, b * t.B / 0x80);
                a = Math.Min(255, a * t.A / 0x80);
            }
            if (Opacity < 1f) a = (int)MathF.Round(a * Math.Max(0f, Opacity));
            return (uint)(r | (g << 8) | (b << 16) | (a << 24));
        }

        /// <summary>A 1 x 1 white texel for solid quads.</summary>
        private static readonly DecodedTexture WhiteTexel = new("gordian:white", 1, 1, new byte[] { 255, 255, 255, 255 });

        /// <summary>The white texel's resource set, uploaded on first use; null if the upload failed.</summary>
        private ResourceSet? WhiteSet()
        {
            if (!_textures.TryGetValue(WhiteTexel.Name, out var entry))
            {
                entry = Upload(WhiteTexel);
                _textures[WhiteTexel.Name] = entry;
            }
            return entry?.Set;
        }

        /// <summary>
        /// Multiplies the whole screen drawn so far by a colour (1 = unchanged, 0 = black), for an event's screen fades:
        /// a black quad whose opacity darkens toward the colour, or a white one added for a colour above 1. A tinted
        /// colour is drawn as its grey average.
        /// </summary>
        public void DrawScreenTint(float width, float height, Vector3 multiplier)
        {
            float level = (multiplier.X + multiplier.Y + multiplier.Z) / 3f;
            if (MathF.Abs(level - 1f) < 0.002f || width <= 0 || height <= 0) return;
            if (WhiteSet() is not { } white) return;
            // The shader doubles the vertex colour: an alpha byte of 127.5 is full opacity.
            float alpha = level < 1f ? 1f - Math.Max(0f, level) : Math.Min(1f, level - 1f);
            byte shade = level < 1f ? (byte)0 : (byte)0x80;
            uint c = (uint)(shade | (shade << 8) | (shade << 16) | ((int)MathF.Round(alpha * 127.5f) << 24));
            AddQuad(white, level < 1f ? UiBlendMode.Alpha : UiBlendMode.Add,
                new UiVertex { Position = new Vector2(0, 0), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(width, 0), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(0, height), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(width, height), TexCoord = Vector2.Zero, Color = c });
        }

        /// <summary>
        /// Adds <paramref name="color"/> (0-1 per channel) over the whole screen: an event's 0x72 flash or white fade
        /// (<see cref="Gordian.Engine.Events.EventPresentation.SceneFlash"/>). Nothing is drawn while it is black.
        /// </summary>
        public void DrawScreenFlash(float width, float height, Vector3 color)
        {
            if (color.X + color.Y + color.Z < 0.004f || width <= 0 || height <= 0) return;
            if (WhiteSet() is not { } white) return;
            // The shader doubles the vertex colour: 127.5 is full scale.
            static uint Channel(float value) => (uint)MathF.Round(Math.Clamp(value, 0f, 1f) * 127.5f);
            uint c = Channel(color.X) | (Channel(color.Y) << 8) | (Channel(color.Z) << 16) | (0x80u << 24);
            AddQuad(white, UiBlendMode.Add,
                new UiVertex { Position = new Vector2(0, 0), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(width, 0), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(0, height), TexCoord = Vector2.Zero, Color = c },
                new UiVertex { Position = new Vector2(width, height), TexCoord = Vector2.Zero, Color = c });
        }

        private bool TryGetTextureSet(string textureName, out ResourceSet set, out float width, out float height) =>
            TryGetTrimmedTextureSet(UiResourceLibrary.TrimResourceName(textureName), out set, out width, out height);

        /// <summary>The texture of an already trimmed name (a part's <see cref="UiSpritePart.TrimmedTextureName"/>, #724).</summary>
        private bool TryGetTrimmedTextureSet(string name, out ResourceSet set, out float width, out float height)
        {
            set = null!;
            width = height = 0;
            if (!_textures.TryGetValue(name, out var entry))
            {
                entry = _library != null && _library.TryGetTexture(name, out var decoded) ? Upload(decoded) : null;
                _textures[name] = entry;
            }
            if (entry is not { } e) return false;
            set = e.Set;
            width = e.Texture.Width;
            height = e.Texture.Height;
            return true;
        }

        private (Texture, TextureView, ResourceSet) Upload(DecodedTexture decoded)
        {
            var pixels = NormalizeAlpha(decoded.RgbaPixels);
            var factory = _gd.ResourceFactory;
            var texture = factory.CreateTexture(TextureDescription.Texture2D((uint)decoded.Width, (uint)decoded.Height, 1, 1,
                PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
            _gd.UpdateTexture(texture, pixels, 0, 0, 0, (uint)decoded.Width, (uint)decoded.Height, 1, 0, 0);
            var view = factory.CreateTextureView(texture);
            var set = factory.CreateResourceSet(new ResourceSetDescription(_textureLayout, view, _sampler));
            return (texture, view, set);
        }

        /// <summary>
        /// Brings a half-scale alpha texture (peak alpha at most 0x88, e.g. the DXT3 font sheets) to full scale; other
        /// textures are returned unchanged.
        /// </summary>
        public static byte[] NormalizeAlpha(byte[] rgba)
        {
            int peak = 0;
            for (int i = 3; i < rgba.Length; i += 4) peak = Math.Max(peak, rgba[i]);
            if (peak == 0 || peak > 0x88) return rgba;

            var copy = (byte[])rgba.Clone();
            for (int i = 3; i < copy.Length; i += 4) copy[i] = (byte)Math.Min(255, copy[i] * 2);
            return copy;
        }

        private void EnsureVertexCapacity(uint count)
        {
            if (count <= _vertexCapacity) return;
            while (_vertexCapacity < count) _vertexCapacity *= 2;
            _vertexBuffer.Dispose();
            _vertexBuffer = _gd.ResourceFactory.CreateBuffer(new BufferDescription(_vertexCapacity * UiVertex.SizeInBytes, BufferUsage.VertexBuffer | BufferUsage.Dynamic));
        }

        private void ReleaseTextures()
        {
            foreach (var entry in _textures.Values)
            {
                if (entry is not { } e) continue;
                e.Set.Dispose();
                e.View.Dispose();
                e.Texture.Dispose();
            }
            _textures.Clear();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseTextures();
            _vertexBuffer.Dispose();
            _commandList.Dispose();
            foreach (var pipeline in _pipelines) pipeline.Dispose();
            if (_depthPipelines != null) foreach (var pipeline in _depthPipelines) pipeline.Dispose();
            foreach (var shader in _shaders) shader.Dispose();
            _uniformSet.Dispose();
            _uniformBuffer.Dispose();
            _sampler.Dispose();
            _textureLayout.Dispose();
            _uniformLayout.Dispose();
            GordianLog.Debug(LogCategories.Ui, "Stock UI renderer disposed.");
        }
    }

    /// <summary>A screen-space scissor rectangle (pixels) for the stock UI renderer's batches.</summary>
    public readonly record struct UiClip(int X, int Y, int Width, int Height);

    /// <summary>A window with a size but no place of its own as drawn this frame (<see cref="StockUiRenderer.ReportResizable"/>).</summary>
    public readonly record struct StockUiResizableWindow(string WindowId, UiMenuFrame Frame, StockUiPlacement At, float Width, float Height, UiAnchor FixedCorner);
}

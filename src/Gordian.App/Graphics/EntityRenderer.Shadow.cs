// src/Gordian.App/Graphics/EntityRenderer.Shadow.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using NeoVeldrid;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World.Collision;
using NeoVeldrid.SPIRV;

namespace Gordian.App.Graphics
{
    /// <summary>Which actor shadows are drawn: the in-game Config &gt; Misc. "Shadows" row (StockUiSettingKey.Shadows).</summary>
    public enum ActorShadowMode
    {
        /// <summary>Every actor casts its silhouette.</summary>
        High = 0,

        /// <summary>
        /// Only the local player (and its mount or chair) casts a shadow; other PCs, NPCs and monsters cast none (#853: retail
        /// on LandSandBoat, 2026-12-06, the ground under them as bright as on Off).
        /// </summary>
        Normal = 1,

        /// <summary>No actor shadows.</summary>
        Off = 2
    }

    /// <summary>
    /// Actor shadows (#7, rounds 1-2). A silhouette shadow is the skinned body flattened onto the plane at the actor's feet
    /// along the light it is lit by (the sun, the moon when the sun is down, or an interior's light); a blob shadow is a
    /// soft disc at the feet, drawn for a static (unskinned) model, which has no body to flatten. Retail draws silhouettes
    /// (the Bibiki Bay captures, 2026-10-17: legs and sword visible; the High setting), where the shadow leaves the floor at
    /// about half its brightness (<see cref="ShadowOpacity"/>; 33 vs 67 in the maintainer's capture <c>image-11.png</c>,
    /// TESTING-2026-10-18 round 2). The circle's darkness (<see cref="ShadowDiscOpacity"/>) comes from the circles of
    /// <c>image-12.png</c> (26 vs 46), which #853's retail capture did not reproduce.
    /// <para>
    /// Drawing: round 1 blended the silhouette directly and wrote depth so overlapping parts darkened once; the coplanar
    /// depths flickered, and ground overlays drawn later (Bibiki Bay's world-effect layers) covered the shadow (round 2
    /// F11, <c>image-14.png</c>). Now, after the water and world-effect passes (<c>ZoneTerrainRenderer</c> calls
    /// <see cref="DrawQueuedShadows"/>), the colour target's alpha is reset to 1, every shadow keeps the smallest "light
    /// left" (1 - opacity) in that alpha without writing depth, and the colour is multiplied by it with the alpha restored
    /// to 1. A pixel covered by several body parts or actors darkens once, by the darkest shadow over it. Until #736 the
    /// reset and the multiply drew every shadow again; they are one full-screen triangle each now.
    /// </para>
    /// <para>
    /// #559: the body is flattened onto the ground's own plane at the feet (<see cref="ShadowGroundNormal"/>, fitted from the
    /// collision heights <see cref="ShadowGroundSampleRadius"/> around them), so it lies along slopes and dunes rather than
    /// sinking into ground rising away from a level plane, and pulled <see cref="ShadowEyePull"/> toward the camera for
    /// the rest (curvature, render mesh vs collision). Pulled toward the camera, the shadow darkens a wall or prop beside
    /// the actor, as a shadow should, but also anything within that depth of the ground: the <c>/sitchair</c> chair, a
    /// mount's legs, the actor's feet. So between the mask and apply passes every skinned caster (actor, chair, mount) is
    /// drawn again as it stands, unflattened and nudged <see cref="ShadowCasterPull"/> toward the eye, setting the light
    /// left back to 1 where its own body is the nearest surface: an object never shades itself. Actors with the server's ShadowFlag (<c>WorldEntity.HidesShadow</c>)
    /// or an event fade cast none, nor does a body that has sunk under the ground (<see cref="IsBodyUnderGround"/>, #738).
    /// </para>
    /// </summary>
    public sealed partial class EntityRenderer
    {
        /// <summary>How much a shadow darkens the ground: the floor under it keeps half its brightness (image-11.png).</summary>
        public const float ShadowOpacity = 0.5f;

        /// <summary>How dark a static model's circle is at its centre (it fades toward the rim).</summary>
        public const float ShadowDiscOpacity = 0.45f;

        /// <summary>A circle's radius as a share of the actor's height (overhead point), clamped to 0.25-2.5 yalms.</summary>
        public const float ShadowDiscRadiusPerHeight = 0.22f;

        /// <summary>The light is never taken lower than this elevation (sine), so shadows stay at most 1.33x the body height (retail Valkurm 16:26, image-6.png: short shadows with the sun at 0.40).</summary>
        public const float ShadowMinElevation = 0.6f;

        /// <summary>
        /// How far (yalms) the flattened shadow is pulled toward the camera, so it shows over ground that bulges up to about
        /// that far above the fitted plane at the feet, and over a wall or prop within that depth in front of the ground.
        /// </summary>
        public const float ShadowEyePull = 0.4f;

        /// <summary>How far (yalms) from the feet the ground's height is sampled, on four sides, to fit the plane a shadow lies on (#559).</summary>
        public const float ShadowGroundSampleRadius = 0.75f;

        /// <summary>The steepest ground plane a shadow is laid on (rise per yalm, about 35 degrees); a sample on a ledge or step beyond it is not a slope.</summary>
        public const float ShadowMaxGroundGradient = 0.7f;

        /// <summary>How fast the ground plane follows the ground under a walking actor (seconds to close about two thirds of the way).</summary>
        public const float ShadowGroundEaseSeconds = 0.2f;

        /// <summary>
        /// How far (yalms) a caster's body is nudged toward the eye in the unmask pass so it passes the depth test against
        /// its own drawn depth (#559). Ground or props closer behind the body than this lose the shadow at its outline.
        /// </summary>
        public const float ShadowCasterPull = 0.02f;

        /// <summary>
        /// How far (yalms) a joint must be above or below the ground plane at the feet to count as out of it or in it, for
        /// telling a body that has sunk under the ground (#738). A Tunnel Worm resting under the ground (model 424 on
        /// <c>sp1</c>'s last frame) has its joints from 0.00 down to -1.31; standing, sinking or rising its highest is at
        /// 0.9-1.07. Retail draws no shadow while it is under.
        /// </summary>
        public const float ShadowMinBodyAboveGround = 0.05f;


        /// <summary>Which shadows are drawn (Config &gt; Misc. "Shadows"; High until the setting is read).</summary>
        public ActorShadowMode ShadowMode { get; set; } = ActorShadowMode.High;

        /// <summary>Draws actor shadows at all (offscreen checks turn it off).</summary>
        public bool EnableActorShadows { get; set; } = true;

        /// <summary>A queued shadow: its uniform, whether it is a circle, and the skinned caster (palette, model, world) its unmask pass redraws (none for a circle).</summary>
        private readonly record struct ShadowDraw(ZoneSceneUniform Uniform, bool Disc, ResourceSet? Palette, GpuEntityModel? Model, int HiddenWeapons, Matrix4x4 CasterWorld);

        /// <summary>A circle's per-instance data (#736): feet and radius, ground plane, opacity and pull toward the eye.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct DiscInstance
        {
            public Vector4 CentreRadius;
            public Vector4 Plane;
            public Vector2 OpacityPull;
        }

        private readonly List<ShadowDraw> _shadowDraws = new();
        private DiscInstance[] _discInstances = new DiscInstance[64];
        private Pipeline? _silhouetteMaskPipeline;
        private Pipeline? _unmaskPipeline;
        private Pipeline? _discMaskPipeline;
        private Pipeline? _fullScreenResetPipeline;
        private Pipeline? _fullScreenApplyPipeline;
        private Shader[]? _silhouetteShaders;
        private Shader[]? _discShaders;
        private Shader[]? _fullScreenShaders;
        private DeviceBuffer? _discVertices;
        private uint _discVertexCount;

        /// <summary>
        /// The direction a shadow is cast along (toward the light, display space, unit length): the sun while it is up,
        /// else the moon (opposite the sun), raised to at least <see cref="ShadowMinElevation"/>.
        /// </summary>
        internal static Vector3 ShadowLightDirection(Vector3 sunDirection)
        {
            var l = sunDirection.LengthSquared() > 1e-8f ? Vector3.Normalize(sunDirection) : Vector3.UnitY;
            if (l.Y < 0.0f) l = -l;
            if (l.Y < ShadowMinElevation)
            {
                var flat = new Vector2(l.X, l.Z);
                float len = flat.Length();
                float horizontal = MathF.Sqrt(1.0f - ShadowMinElevation * ShadowMinElevation);
                l = len > 1e-6f
                    ? new Vector3(l.X / len * horizontal, ShadowMinElevation, l.Z / len * horizontal)
                    : Vector3.UnitY;
            }
            return l;
        }

        /// <summary>Whether an actor casts a shadow under a mode (#853: on Normal only the local player does).</summary>
        internal static bool CastsShadow(ActorShadowMode mode, bool isLocalPlayer) => mode switch
        {
            ActorShadowMode.Off => false,
            ActorShadowMode.Normal => isLocalPlayer,
            _ => true
        };

        /// <summary>
        /// How fast an actor's shadow follows a change of its light (seconds to close about two thirds of the way): walking
        /// into or out of a building swaps the light from the street's sun to the room's, and retail eases the shadow's
        /// length between them (#68 round 1: ours snapped).
        /// </summary>
        public const float ShadowLightEaseSeconds = 0.6f;

        private readonly Dictionary<uint, Vector3> _shadowLights = new();
        private readonly Dictionary<uint, Vector3> _shadowGrounds = new();
        private ZoneCollisionMesh? _shadowCollision;

        /// <summary>
        /// The up-facing normal (display space) of the ground plane a shadow lies on, from the ground heights (display, +Y up)
        /// <see cref="ShadowGroundSampleRadius"/> east (+X), west, north (+Z) and south of the feet; a missing sample counts as
        /// the feet's own height. The slope is capped at <see cref="ShadowMaxGroundGradient"/>.
        /// </summary>
        internal static Vector3 ShadowGroundNormal(float feetHeight, float? east, float? west, float? north, float? south)
        {
            float gx = ((east ?? feetHeight) - (west ?? feetHeight)) / (2f * ShadowGroundSampleRadius);
            float gz = ((north ?? feetHeight) - (south ?? feetHeight)) / (2f * ShadowGroundSampleRadius);
            float g = MathF.Sqrt(gx * gx + gz * gz);
            if (g > ShadowMaxGroundGradient) { gx *= ShadowMaxGroundGradient / g; gz *= ShadowMaxGroundGradient / g; }
            return Vector3.Normalize(new Vector3(-gx, 1f, -gz));
        }

        /// <summary>The ground height (display) under a display-space point, within a yalm above or below it, from the zone's collision.</summary>
        private static float? DisplayGroundAt(ZoneCollisionMesh collision, Vector3 display)
        {
            // Display (x, y, z) is FFXI (-x, -y, z); internal +Y is down.
            return collision.TryGetGround(new Vector3(-display.X, -display.Y, display.Z), 1.0f, 1.0f, out var hit) ? -hit.Height : null;
        }

        /// <summary>The (eased) normal of the ground plane at <paramref name="feet"/> for the shadow keyed <paramref name="key"/>.</summary>
        private Vector3 ShadowGround(Vector3 feet, uint key, float deltaSeconds)
        {
            var normal = Vector3.UnitY;
            if (_shadowCollision is { } collision)
            {
                float r = ShadowGroundSampleRadius;
                normal = ShadowGroundNormal(feet.Y,
                    DisplayGroundAt(collision, feet + new Vector3(r, 0f, 0f)), DisplayGroundAt(collision, feet - new Vector3(r, 0f, 0f)),
                    DisplayGroundAt(collision, feet + new Vector3(0f, 0f, r)), DisplayGroundAt(collision, feet - new Vector3(0f, 0f, r)));
            }
            if (_shadowGrounds.TryGetValue(key, out var previous))
            {
                float t = 1.0f - MathF.Exp(-Math.Max(0.0f, deltaSeconds) / ShadowGroundEaseSeconds);
                var eased = Vector3.Lerp(previous, normal, t);
                if (eased.LengthSquared() > 1e-8f) normal = Vector3.Normalize(eased);
            }
            _shadowGrounds[key] = normal;
            return normal;
        }

        /// <summary>Eases an actor's shadow light toward <paramref name="target"/> (both unit length).</summary>
        internal static Vector3 EaseShadowLight(Vector3 current, Vector3 target, float deltaSeconds)
        {
            float t = 1.0f - MathF.Exp(-Math.Max(0.0f, deltaSeconds) / ShadowLightEaseSeconds);
            var eased = Vector3.Lerp(current, target, t);
            return eased.LengthSquared() > 1e-8f ? Vector3.Normalize(eased) : target;
        }

        /// <summary>
        /// Whether a posed body has sunk under the ground (#738): no joint more than <see cref="ShadowMinBodyAboveGround"/>
        /// above the ground plane and some joint more than that below it (display space: up-facing unit
        /// <paramref name="groundNormal"/>, dot(normal, p) = <paramref name="groundOffset"/> on the plane), the joints placed
        /// by <paramref name="modelToWorld"/>. A body whose joints all sit at the feet has not sunk: the plain
        /// <c>/sitchair</c> chair and most of the 51 fixed models with no joint above the ground while idling keep every
        /// joint at the root while their mesh stands up to 15 yalms tall (scan of models 1-3999, 2026-12-05), so the joints
        /// say nothing about how much of them is above ground.
        /// </summary>
        internal static bool IsBodyUnderGround(ReadOnlySpan<Vector3> joints, in Matrix4x4 modelToWorld, Vector3 groundNormal, float groundOffset)
        {
            bool sunk = false;
            foreach (var joint in joints)
            {
                float height = Vector3.Dot(groundNormal, Vector3.Transform(joint, modelToWorld)) - groundOffset;
                if (height > ShadowMinBodyAboveGround) return false;
                if (height < -ShadowMinBodyAboveGround) sunk = true;
            }
            return sunk;
        }

        /// <summary>
        /// Whether a skeleton's bind pose has a joint more than <see cref="ShadowMinBodyAboveGround"/> above its origin (model
        /// units), so a sunk pose means the body went into the ground (model 424: 1.80), not a model that keeps its joints low
        /// (#738): the plain chair, and models 523 and 2815, which idle with one joint under the root and their mesh above
        /// the ground, have none above it (0.00).
        /// </summary>
        internal static bool StandsAtRest(Skeleton skeleton)
        {
            // Model space is Y-down.
            foreach (var joint in SkeletonPoseEvaluator.ComputeBindPose(skeleton).Translations)
            {
                if (-joint.Y > ShadowMinBodyAboveGround) return true;
            }
            return false;
        }

        private readonly ConditionalWeakTable<Skeleton, StrongBox<bool>> _standsAtRestBySkeleton = new();

        private void QueueShadow(in ZoneSceneUniform uniform, ResourceSet? palette, GpuEntityModel model, int hiddenWeapons,
            Vector3 feet, bool isLocalPlayer, float actorHeight, uint serverId, float deltaSeconds)
        {
            if (!EnableActorShadows) return;
            if (!CastsShadow(ShadowMode, isLocalPlayer)) return;
            var shadow = uniform;
            var l = ShadowLightDirection(new Vector3(uniform.SunDirection.X, uniform.SunDirection.Y, uniform.SunDirection.Z));
            if (_shadowLights.TryGetValue(serverId, out var previous)) l = EaseShadowLight(previous, l, deltaSeconds);
            _shadowLights[serverId] = l;
            shadow.SunDirection = new Vector4(l, feet.Y);
            var ground = ShadowGround(feet, serverId, deltaSeconds);
            float groundOffset = Vector3.Dot(ground, feet);
            // #738: a body that has sunk under the ground (a worm resting under it) casts nothing, in either mode. The pose is
            // the one this frame drew, set on the anchor before the shadow is queued (the actor's, or the mount's or chair's).
            if (palette != null && _actorAnchors.TryGetValue(serverId, out var anchor) && anchor.Skeleton is { } skeleton
                && _standsAtRestBySkeleton.GetValue(skeleton, static s => new StrongBox<bool>(StandsAtRest(s))).Value
                && IsBodyUnderGround(anchor.Pose.Translations, uniform.World, ground, groundOffset)) return;
            shadow.SkyTextureFactor = new Vector4(ground, groundOffset);
            // A skinned caster (with its palette) casts its silhouette; a static model, a circle.
            if (palette != null)
            {
                shadow.WeatherParams = new Vector4(ShadowOpacity, ShadowEyePull, 0.0f, 0.0f);
                _shadowDraws.Add(new ShadowDraw(shadow, false, palette, model, hiddenWeapons, uniform.World));
            }
            else
            {
                float radius = Math.Clamp(actorHeight * ShadowDiscRadiusPerHeight, 0.25f, 2.5f);
                shadow.World = Matrix4x4.CreateTranslation(feet);
                shadow.WeatherParams = new Vector4(ShadowDiscOpacity, ShadowEyePull, 0.0f, radius);
                _shadowDraws.Add(new ShadowDraw(shadow, true, null, null, 0, uniform.World));
            }
        }

        /// <summary>
        /// Draws the shadows queued by the last <see cref="RenderEntities"/> (called after the zone's water and world-effect
        /// passes, so ground overlays do not cover them) and clears the queue. Returns the draw calls made.
        /// <para>
        /// #736: four passes, each grouped by pipeline. 0 (reset): alpha := 1 over the whole target, one triangle; 1 (mask):
        /// alpha := min(alpha, light left), every circle in one instanced draw, then each silhouette; 2 (unmask): alpha := 1
        /// on every skinned caster's own visible body (#559); 3 (apply): colour *= alpha, alpha := 1, one triangle. Where no
        /// shadow fell the alpha is still 1 at the apply pass, so the colour is multiplied by exactly 1: the picture is the
        /// one the per-shadow reset and apply drew. The target's alpha ends at 1 everywhere, where it was 1 only under the
        /// shadows; nothing after reads it (the scaler writes alpha 1; no blend uses the destination alpha).
        /// </para>
        /// </summary>
        public int DrawQueuedShadows(CommandList cl)
        {
            if (_shadowDraws.Count == 0) return 0;
            EnsureShadowPipelines();
            int draws = 0;

            // 0: reset.
            cl.SetPipeline(_fullScreenResetPipeline!);
            cl.Draw(3);
            draws++;

            // 1: mask, the circles first (one draw), then the silhouettes.
            int discs = 0;
            ZoneSceneUniform discUniform = default;
            foreach (var draw in _shadowDraws)
            {
                if (!draw.Disc) continue;
                if (discs == _discInstances.Length) Array.Resize(ref _discInstances, discs * 2);
                var u = draw.Uniform;
                _discInstances[discs++] = new DiscInstance
                {
                    CentreRadius = new Vector4(u.World.Translation, u.WeatherParams.W),
                    Plane = u.SkyTextureFactor,
                    OpacityPull = new Vector2(u.WeatherParams.X, u.WeatherParams.Y)
                };
                discUniform = u;
            }
            if (discs > 0)
            {
                // The camera (view, projection, eye) is the same for every queued shadow; the pass is the mask.
                discUniform.WeatherParams = new Vector4(0.0f, 0.0f, 1.0f, 0.0f);
                var (instances, offset) = _uploads.PushGeometry<DiscInstance>(_discInstances.AsSpan(0, discs));
                cl.SetPipeline(_discMaskPipeline!);
                cl.SetGraphicsResourceSet(0, SceneSet(discUniform));
                cl.SetVertexBuffer(0, _discVertices!);
                cl.SetVertexBuffer(1, instances, offset);
                cl.Draw(_discVertexCount, (uint)discs, 0, 0);
                draws++;
            }
            bool bound = false;
            foreach (var draw in _shadowDraws)
            {
                if (draw.Disc) continue;
                if (!bound) { cl.SetPipeline(_silhouetteMaskPipeline!); bound = true; }
                var uniform = draw.Uniform;
                uniform.WeatherParams.Z = 1.0f;
                cl.SetGraphicsResourceSet(0, SceneSet(uniform));
                cl.SetGraphicsResourceSet(2, draw.Palette!);
                draws += DrawSubmeshes(cl, draw.Model!, draw.HiddenWeapons);
            }

            // 2: unmask every skinned caster's own body, as it stands.
            bound = false;
            foreach (var draw in _shadowDraws)
            {
                if (draw.Model == null || draw.Palette == null) continue;
                if (!bound) { cl.SetPipeline(_unmaskPipeline!); bound = true; }
                var uniform = draw.Uniform;
                uniform.World = draw.CasterWorld;
                uniform.WeatherParams = new Vector4(0.0f, ShadowCasterPull, 2.0f, 0.0f);
                cl.SetGraphicsResourceSet(0, SceneSet(uniform));
                cl.SetGraphicsResourceSet(2, draw.Palette);
                draws += DrawSubmeshes(cl, draw.Model, draw.HiddenWeapons);
            }

            // 3: apply.
            cl.SetPipeline(_fullScreenApplyPipeline!);
            cl.Draw(3);
            draws++;

            _shadowDraws.Clear();
            return draws;
        }

        private static readonly BlendStateDescription[] ShadowStages =
        {
            // Reset: colour untouched, alpha := 1.
            new(RgbaFloat.Black, new BlendAttachmentDescription(true, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add, BlendFactor.One, BlendFactor.Zero, BlendFunction.Add)),
            // Mask: colour untouched, alpha := min(alpha, light left).
            new(RgbaFloat.Black, new BlendAttachmentDescription(true, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add, BlendFactor.One, BlendFactor.One, BlendFunction.Minimum)),
            // Apply: colour *= destination alpha, alpha := 1 (so a second shadow over the same pixel multiplies by 1).
            new(RgbaFloat.Black, new BlendAttachmentDescription(true, BlendFactor.Zero, BlendFactor.DestinationAlpha, BlendFunction.Add, BlendFactor.One, BlendFactor.Zero, BlendFunction.Add)),
        };

        private Pipeline CreateShadowPipeline(ResourceLayout[] layouts, VertexLayoutDescription[] vertexLayouts, Shader[] shaders, BlendStateDescription blend, bool depthTest = true) =>
            _gd.ResourceFactory.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                BlendState = blend,
                DepthStencilState = new DepthStencilStateDescription(depthTestEnabled: depthTest, depthWriteEnabled: false, comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(FaceCullMode.None, PolygonFillMode.Solid, FrontFace.Clockwise, depthClipEnabled: true, scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = layouts,
                ShaderSet = new ShaderSetDescription(vertexLayouts, shaders),
                Outputs = _outputs
            });

        private void EnsureShadowPipelines()
        {
            if (_silhouetteMaskPipeline != null) return;
            var factory = _gd.ResourceFactory;
            _silhouetteShaders = factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(ActorShadowShaders.SkinnedVertexShaderGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(ActorShadowShaders.FragmentShaderGlsl), "main"));
            _discShaders = factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(ActorShadowShaders.DiscVertexShaderGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(ActorShadowShaders.DiscFragmentShaderGlsl), "main"));
            _fullScreenShaders = factory.CreateFromSpirv(
                new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(ActorShadowShaders.FullScreenVertexShaderGlsl), "main"),
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(ActorShadowShaders.FullScreenFragmentShaderGlsl), "main"));

            var skinnedVertexLayout = new VertexLayoutDescription(
                new VertexElementDescription("Position0", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 0),
                new VertexElementDescription("Position1", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 12),
                new VertexElementDescription("Normal0", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 24),
                new VertexElementDescription("Normal1", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 36),
                new VertexElementDescription("Weights", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 48),
                new VertexElementDescription("Joints", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 56),
                new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 64),
                new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm, 72));
            var discVertexLayout = new VertexLayoutDescription(
                new VertexElementDescription("Corner", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 0));
            var discInstanceLayout = new VertexLayoutDescription(40, 1,
                new VertexElementDescription("CentreRadius", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4, 0),
                new VertexElementDescription("Plane", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4, 16),
                new VertexElementDescription("OpacityPull", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 32));

            var skinnedLayouts = new[] { _sceneLayout, _textureLayout, _jointPaletteLayout };
            _silhouetteMaskPipeline = CreateShadowPipeline(skinnedLayouts, new[] { skinnedVertexLayout }, _silhouetteShaders, ShadowStages[1]);
            _unmaskPipeline = CreateShadowPipeline(skinnedLayouts, new[] { skinnedVertexLayout }, _silhouetteShaders, ShadowStages[0]);
            _discMaskPipeline = CreateShadowPipeline(new[] { _sceneLayout }, new[] { discVertexLayout, discInstanceLayout }, _discShaders, ShadowStages[1]);
            _fullScreenResetPipeline = CreateShadowPipeline(Array.Empty<ResourceLayout>(), Array.Empty<VertexLayoutDescription>(), _fullScreenShaders, ShadowStages[0], depthTest: false);
            _fullScreenApplyPipeline = CreateShadowPipeline(Array.Empty<ResourceLayout>(), Array.Empty<VertexLayoutDescription>(), _fullScreenShaders, ShadowStages[2], depthTest: false);

            // A 24-sided disc of unit radius as a triangle list.
            const int segments = 24;
            var corners = new Vector2[segments * 3];
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * MathF.Tau / segments, a1 = (i + 1) * MathF.Tau / segments;
                corners[i * 3] = Vector2.Zero;
                corners[i * 3 + 1] = new Vector2(MathF.Cos(a0), MathF.Sin(a0));
                corners[i * 3 + 2] = new Vector2(MathF.Cos(a1), MathF.Sin(a1));
            }
            _discVertexCount = (uint)corners.Length;
            _discVertices = factory.CreateBuffer(new BufferDescription((uint)(corners.Length * 8), BufferUsage.VertexBuffer));
            _gd.UpdateBuffer(_discVertices, 0, corners);
        }

        private void DisposeShadows()
        {
            _silhouetteMaskPipeline?.Dispose();
            _unmaskPipeline?.Dispose();
            _discMaskPipeline?.Dispose();
            _fullScreenResetPipeline?.Dispose();
            _fullScreenApplyPipeline?.Dispose();
            _silhouetteMaskPipeline = _unmaskPipeline = _discMaskPipeline = _fullScreenResetPipeline = _fullScreenApplyPipeline = null;
            foreach (var shaders in new[] { _silhouetteShaders, _discShaders, _fullScreenShaders })
            {
                if (shaders == null) continue;
                foreach (var shader in shaders) shader.Dispose();
            }
            _silhouetteShaders = null;
            _discShaders = null;
            _fullScreenShaders = null;
            _discVertices?.Dispose();
            _discVertices = null;
        }
    }
}

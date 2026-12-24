// src/Gordian.App/Graphics/EntityRenderer.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Animation;
using Gordian.Engine.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using NeoVeldrid;
using NeoVeldrid.SPIRV;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Where an entity was placed this frame, for effects attached to it.
    /// </summary>
    /// <param name="ModelToWorld">Raw model space (Y down) to display space: the entity's model transform.</param>
    /// <param name="Skeleton">The model's skeleton (null until a skinned model was drawn).</param>
    /// <param name="Pose">The skeleton's last drawn pose, in model space.</param>
    public readonly record struct ActorAnchor(Matrix4x4 ModelToWorld, Skeleton? Skeleton, SkeletonPoseEvaluator.EvaluatedPose Pose)
    {
        /// <summary>
        /// The entity's frame on the ground: <see cref="ModelToWorld"/> before a rider's seat shift, kept current while the body
        /// is off screen (#813: an Indi- aura stands on the ground under a riding geomancer); the default (all zero) for an
        /// anchor that does not set it, such as a mount's own.
        /// </summary>
        public Matrix4x4 GroundToWorld { get; init; }

        /// <summary><see cref="GroundToWorld"/> where it is set, else <see cref="ModelToWorld"/>.</summary>
        public Matrix4x4 Ground => GroundToWorld == default ? ModelToWorld : GroundToWorld;
    }

    /// <summary>An entity's overhead point this frame (display space), where its name plate is centred.</summary>
    public readonly record struct OverheadAnchor(uint ServerId, Vector3 Point);

    /// <summary>
    /// Hardware-accelerated 3D entity renderer for GordianXI.
    /// Renders players, NPCs, monsters, and trusts at live WorldEntity coordinates with GPU
    /// joint-palette skeletal skinning, authentic FFXI orientation, lighting, and distance fog.
    /// Clean-room implementation referencing FFXI entity rendering conventions and xi-model-viewer (https://github.com/vekien/xi-model-viewer).
    /// </summary>
    public sealed partial class EntityRenderer : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly System.Collections.Generic.List<Shader> _ownedShaders = new();
        // Layouts, texture cache and GPU models shared by every window on the device (#300).
        private readonly GpuSharedResources _shared;
        private readonly bool _ownsShared;
        private readonly OutputDescription _outputs;
        // Each draw's scene uniform and each pose's joint palette are slices of the frame's upload ring (#695).
        private readonly FrameUploadRing _uploads;
        private readonly bool _ownsUploads;
        private readonly ResourceLayout _sceneLayout;
        private readonly ResourceLayout _textureLayout;
        private readonly ResourceLayout _jointPaletteLayout;
        private readonly Pipeline _pipeline;
        private readonly Pipeline _skinnedPipeline;
        private readonly Pipeline _depthPipeline;
        private readonly Pipeline _skinnedDepthPipeline;
        private readonly Pipeline _fadePipeline;
        private readonly Pipeline _skinnedFadePipeline;

        /// <summary>This frame's entities, the faded ones last (<see cref="IsFaded"/>).</summary>
        private readonly List<WorldEntity> _drawOrder = new();
        private readonly GpuTextureCache _textureCache;

        // FFXI Entity DAT -> Screen transform: 180-degree turn about X axis: diag(1, -1, -1, 1).
        // Entity geometry is authored Y-down; this maps it to Y-up without reflection or mirroring.
        internal static readonly Matrix4x4 EntityRotMatrix = new(
            1.0f,  0.0f,  0.0f, 0.0f,
            0.0f, -1.0f,  0.0f, 0.0f,
            0.0f,  0.0f, -1.0f, 0.0f,
            0.0f,  0.0f,  0.0f, 1.0f
        );

        private static readonly (AnimationCategory Category, string ClipName)[] CategoryClipNames =
        {
            (AnimationCategory.Idle, "idl"),
            (AnimationCategory.Walk, "wlk"),
            (AnimationCategory.Run, "run"),
            (AnimationCategory.Combat, "btl"),
            (AnimationCategory.Death, "ded"),
        };

        // GPU models live in GpuSharedResources.EntityModels (one copy per device, #300), keyed by the model instance:
        // ResourceManager already caches one EntityModel per race, face and full grap id table. Model names are not
        // unique (every PC of a race and face is "{race}_Face{n}" whatever it wears), so a name key drew every such
        // character in the gear of the first one uploaded (#153). GpuSharedResources.EntityModelGeneration is the
        // ResourceManager.CacheGeneration they were filled under; a change means its models were dropped.
        private ConcurrentDictionary<EntityModel, GpuEntityModel> _gpuModelCache => _shared.EntityModels;
        private readonly ConcurrentDictionary<uint, JointPaletteEntry> _jointPaletteByEntity = new();

        // Per entity: where its floor was last probed and the sub-environment that floor links (null = outdoors).
        private readonly Dictionary<uint, (Vector3 Probe, string? EnvironmentId)> _entityEnvironments = new();
        private GpuEntityModel? _fallbackPlayerProxy;

        /// <summary>
        /// How far the zoning screen covers the view (0 clear, 1 black; #36). While it is not clear, the placeholder models of
        /// entities whose model has not loaded are left out, so the player never shows as the placeholder before its look
        /// arrives. While it is black, entities first drawn with a model are shown without a fade-in (#575): the zone's
        /// entities are there when it lifts. One first drawn while it lifts fades in, as it would on a clear screen.
        /// </summary>
        public float LoadingScreenOpacity { get; set; }

        // Each entity's fade-in when it is first drawn with a model (#575).
        private readonly EntityFadeIn _fadeIn = new();

        /// <summary>
        /// Shows the entities drawn from now on without a fade-in until a frame has every model built (at most
        /// <see cref="EntityFadeIn.HoldSeconds"/>): the view now draws another world, a character switch (#322) or the
        /// return from the lobby, whose surroundings are simply there (#575). Call it on the render thread.
        /// </summary>
        public void ShowWithoutFadeIn() => _fadeIn.HoldOff(ActorColorTrack.Now);

        /// <summary>
        /// Leaves out the local player's body (set in first person, #305: the camera is at its eyes, inside the head). Its
        /// motion still advances, so its effects and anchors follow it.
        /// </summary>
        public bool HideLocalPlayer { get; set; }
        private GpuEntityModel? _fallbackNpcProxy;
        private GpuEntityModel? _fallbackMonsterProxy;
        private bool _loggedPaletteOverflow;
        private bool _disposed;

        public int DrawCalls { get; private set; }
        public int VisibleEntities { get; private set; }
        public int CulledEntities { get; private set; }

        /// <summary>The current target's server id (0 = none): it takes <see cref="TargetFlashAmount"/>.</summary>
        public uint TargetServerId { get; set; }

        /// <summary>Light added to the current target this frame (see <see cref="TargetFlash"/>).</summary>
        public float TargetFlashAmount { get; set; }

        /// <summary>
        /// Display-space point over the current target where retail centres its name, found while drawing it this frame
        /// (null when the target was not drawn); the target cursor's tip is placed there.
        /// </summary>
        public Vector3? TargetAnchor { get; private set; }

        /// <summary>The entity under the sub-target cursor (#240), 0 = none; its overhead point is <see cref="SubTargetAnchor"/>.</summary>
        public uint SubTargetServerId { get; set; }

        /// <summary>
        /// Entities that flash continuously this frame (#356 round 1): the one under the sub-target cursor and the characters
        /// its AoE circle would affect. They take <see cref="SubTargetFlashAmount"/> (the brighter of it and the target flash).
        /// </summary>
        public HashSet<uint> SubTargetFlashServerIds { get; } = new();

        /// <summary>Light added to <see cref="SubTargetFlashServerIds"/> this frame (see <see cref="TargetFlash.Continuous"/>).</summary>
        public float SubTargetFlashAmount { get; set; }

        /// <summary>The sub-target's overhead point this frame, when drawn.</summary>
        public Vector3? SubTargetAnchor { get; private set; }

        /// <summary>
        /// The overhead point (see <see cref="TargetAnchor"/>) of every entity drawn this frame, where its name plate is
        /// centred.
        /// </summary>
        public IReadOnlyList<OverheadAnchor> OverheadAnchors => _overheadAnchors;

        private readonly List<OverheadAnchor> _overheadAnchors = new();

        /// <summary>
        /// Whether the last frame left <paramref name="serverId"/>'s body out because its routine colour had faded it out
        /// (a summoned avatar before its presentation brings it in, a released one after; #889; a character changing jobs,
        /// #1481): its own model's and its weapons' effects are not drawn either.
        /// </summary>
        public bool IsHiddenByRoutine(uint serverId) => _hiddenByRoutine.Contains(serverId);

        private readonly HashSet<uint> _hiddenByRoutine = new();

        /// <summary>
        /// Where each spawned entity was placed this frame: its model-to-display transform and, for a skinned model drawn
        /// this frame or earlier, its last pose. Actor effects attach to it (joint references and the actor's facing).
        /// </summary>
        public IReadOnlyDictionary<uint, ActorAnchor> ActorAnchors => _actorAnchors;

        private readonly Dictionary<uint, ActorAnchor> _actorAnchors = new();

        /// <summary>
        /// The opaque bodies drawn by the last <see cref="RenderEntities"/>, mounts and chairs among them: what can hide a
        /// light's glow (#1575). See-through ones and models without a body are left out.
        /// </summary>
        public IReadOnlyList<DrawnBody> DrawnBodies => _drawnBodies;

        private readonly List<DrawnBody> _drawnBodies = new();

        /// <summary>For a frame that draws no entities (the title and lobby stages): the last one's bodies are not in it.</summary>
        internal void ForgetDrawnBodies() => _drawnBodies.Clear();

        /// <summary>Lists a body just drawn, in the box of its pose: an event's motion can carry it out of its cull box.</summary>
        private void AddDrawnBody(EntityModel model, in SkeletonPoseEvaluator.EvaluatedPose pose, in Matrix4x4 world, int hiddenWeaponSlots)
        {
            if (model.Skeleton is not { Count: > 0 }) return;
            var box = PosedBox(model, IdleMotionOf(model), pose).Transform(world);
            _drawnBodies.Add(new DrawnBody(model, pose, world, hiddenWeaponSlots, box.Min, box.Max));
        }

        /// <summary>The entities handed to <see cref="RenderEntities"/>, copied once per frame (render thread only, #724).</summary>
        private readonly List<WorldEntity> _frameEntities = new();

        /// <summary>Where each event-posed entity is drawn (render thread only; see <see cref="EventPoseSmoother"/>).</summary>
        private readonly Dictionary<uint, EventPoseSmoother> _eventPoses = new();

        /// <summary>Each entity's current head turn and tilt (radians) toward the entity its event has it look at (<see cref="HeadLook"/>).</summary>
        private readonly Dictionary<uint, Vector2> _headTurn = new();

        /// <summary>
        /// The clip each state-driven model (caskets, gates, furnaces) last rested on, to log the changes (#582 round 2: a
        /// casket that closed after a cancelled menu on retail, with nothing in the log to say whether the server or the
        /// client closed it).
        /// </summary>
        private readonly Dictionary<uint, string> _stateDrivenClips = new();

        /// <summary>Each humanoid entity's talking mouth and blink (<see cref="FaceMotion"/>).</summary>
        private readonly Dictionary<uint, FaceMotion> _faces = new();

        /// <summary>The entities of this frame by server id, filled only while some entity has an event look or a face target.</summary>
        private readonly Dictionary<uint, WorldEntity> _lookTargets = new();

        /// <summary>
        /// The entities of this frame by target index, for the server's face target (0x00D / 0x00E <c>facetarget</c>), filled
        /// with <see cref="_lookTargets"/>.
        /// </summary>
        private readonly Dictionary<ushort, WorldEntity> _lookTargetsByIndex = new();

        /// <summary>
        /// The skeleton reference that marks the overhead point: a straight offset up from the root joint, authored per
        /// skeleton (Goblin 1.8, Island Rarab 1.7, Raven 2.8, Marine Dhalmel 6.05; Hume 2.0, Tarutaru 1.3, Galka 2.6
        /// yalms). Retail centres the name there and draws the target cursor above the name (Windower screenshots of
        /// Raven, Marine Dhalmel and Island Rarab, 2026-09-29): on the Dhalmel it is the top of the head, on the small
        /// Rarab well above the body.
        /// </summary>
        private const int OverheadReference = 2;

        /// <summary>Fallback for a skeleton without the overhead reference: yalms above its highest idle joint.</summary>
        private const float TargetAnchorClearance = 0.6f;

        /// <summary>
        /// Height (yalms above the feet) of each model's overhead point, where the target cursor sits: one fixed height per
        /// model, so the cursor stays still while the target animates (following the live pose, a bird's wing beat
        /// bounced it). A model with no mesh follows its pose instead (<see cref="OverheadHeight"/>).
        /// </summary>
        private readonly ConditionalWeakTable<EntityModel, StrongBox<float>> _cursorHeightByModel = new();

        /// <summary>The overhead point of a model drawn without a skeleton (a fallback proxy), in yalms above the feet.</summary>
        private const float ProxyOverheadHeight = 2.2f;

        internal sealed class GpuSubmesh : IDisposable
        {
            public string TextureName { get; init; } = string.Empty;
            public DeviceBuffer VertexBuffer { get; init; } = null!;
            public DeviceBuffer IndexBuffer { get; init; } = null!;
            public uint IndexCount { get; init; }

            /// <summary>The piece's first index in <see cref="IndexBuffer"/>: 0 for buffers of its own (#736).</summary>
            public uint IndexStart { get; init; }

            /// <summary>The piece's first vertex in <see cref="VertexBuffer"/> (the draw's base vertex): 0 for buffers of its own.</summary>
            public int VertexStart { get; init; }

            /// <summary>The pool holding the piece's ranges (<see cref="Slot"/>), or null when the buffers are its own (#736).</summary>
            public EntityMeshPool? Pool { get; init; }

            /// <summary>The piece's ranges in <see cref="Pool"/>.</summary>
            public EntityMeshPool.Slot Slot { get; init; }

            /// <summary>
            /// 16-bit indices, or 32-bit when the piece has more than 65,535 vertices (#573: an HD asset pack's piece would
            /// otherwise draw scrambled; retail pieces all fit in 16 bits).
            /// </summary>
            public IndexFormat IndexFormat { get; init; } = IndexFormat.UInt16;

            /// <summary>The weapon slot of the mesh (<see cref="AnimatedMeshGroup.WeaponSlot"/>), or -1.</summary>
            public int WeaponSlot { get; init; } = -1;

            /// <summary>The mesh piece's ambient multiplier (<see cref="AnimatedMeshGroup.AmbientMultiplier"/>).</summary>
            public float AmbientMultiplier { get; init; } = 1.0f;

            /// <summary>One past the highest palette joint the piece's vertices read (<see cref="JointLimitOf"/>, #754).</summary>
            public int JointLimit { get; init; } = ZoneShaders.MaxPaletteJoints;

            public void Dispose()
            {
                if (Pool != null)
                {
                    Pool.Free(Slot);
                    return;
                }
                VertexBuffer?.Dispose();
                IndexBuffer?.Dispose();
            }
        }

        /// <summary>
        /// The GPU side of an entity model: its pieces' buffers, in draw order. A model built from the resource manager's
        /// pieces refers to the shared per-piece buffers (<see cref="GpuSharedResources.EntityMeshes"/>, #573), so two
        /// characters wearing the same gloves draw the same buffers; only the fallback proxies own theirs.
        /// </summary>
        internal sealed class GpuEntityModel : IDisposable
        {
            public List<GpuSubmesh> Submeshes { get; } = new();

            /// <summary>Whether <see cref="Submeshes"/> are this model's own (the fallback proxies), freed with it.</summary>
            public bool OwnsSubmeshes { get; init; }
            public Vector3 MinBounds { get; init; } = -Vector3.One;
            public Vector3 MaxBounds { get; init; } = Vector3.One;
            public IReadOnlyDictionary<string, DecodedTexture>? Textures { get; init; }
            public bool IsSkinned { get; init; }

            /// <summary>
            /// One past the highest palette joint any of the model's pieces reads (#754): the joints its palette is written
            /// for. A Hume's or Galka's pieces read fewer joints than the skeleton has, and none reads the palette's padding.
            /// </summary>
            public int JointLimit { get; set; }

            /// <summary>When the model was last drawn or worn by a live entity (<see cref="Stopwatch"/> timestamp, #572).</summary>
            public long LastUsed { get; set; } = Stopwatch.GetTimestamp();

            public void Dispose()
            {
                if (OwnsSubmeshes)
                {
                    for (int i = 0; i < Submeshes.Count; i++) Submeshes[i].Dispose();
                }
                Submeshes.Clear();
            }
        }

        /// <summary>
        /// An entity's (or its mount's) joint palette for the frame being drawn: a slice of the frame's upload ring, written by
        /// <see cref="UpdateJointPalette"/> before it is bound.
        /// </summary>
        private sealed class JointPaletteEntry
        {
            public ResourceSet Set { get; set; } = null!;

            /// <summary>The arrays the character is posed into each frame (#724).</summary>
            public AnimationPoseBuffers Poses { get; } = new();
        }

        /// <summary>The palette factory, one delegate for every lookup (#724).</summary>
        private static readonly Func<uint, JointPaletteEntry> NewJointPalette = static _ => new JointPaletteEntry();

        /// <summary>Bytes of a skinned vertex (<see cref="SkinnedGpuVertex"/>), the stride of <see cref="EntityMeshPool"/>'s vertex chunks.</summary>
        internal static readonly uint SkinnedVertexStride = (uint)Marshal.SizeOf<SkinnedGpuVertex>();

        [StructLayout(LayoutKind.Sequential)]
        private struct SkinnedGpuVertex
        {
            public Vector3 Position0;
            public Vector3 Position1;
            public Vector3 Normal0;
            public Vector3 Normal1;
            public float Weight0;
            public float Weight1;
            public float Joint0;
            public float Joint1;
            public Vector2 TexCoord;
            public uint ColorRgba;
        }

        /// <summary>
        /// An entity renderer with GPU resources of its own, drawing into the device's main swapchain format. Its frames go
        /// through its own <see cref="Uploads"/>.
        /// </summary>
        public EntityRenderer(GraphicsDevice gd)
            : this(new GpuSharedResources(gd ?? throw new ArgumentNullException(nameof(gd))), gd.SwapchainFramebuffer.OutputDescription, ownsShared: true, uploads: null)
        {
        }

        /// <summary>
        /// A viewport window's entity renderer on the shared device (#300), with pipelines for <paramref name="outputs"/>. Its
        /// frames go through its own <see cref="Uploads"/>.
        /// </summary>
        public EntityRenderer(GpuSharedResources shared, OutputDescription outputs)
            : this(shared, outputs, ownsShared: false, uploads: null)
        {
        }

        /// <summary>
        /// The zone renderer's entity renderer: its draws record into the zone's command list, so they take their slices from
        /// the zone's upload ring (<paramref name="uploads"/>), which the zone renderer begins and submits.
        /// </summary>
        internal EntityRenderer(GpuSharedResources shared, OutputDescription outputs, FrameUploadRing uploads)
            : this(shared, outputs, ownsShared: false, uploads ?? throw new ArgumentNullException(nameof(uploads)))
        {
        }

        private EntityRenderer(GpuSharedResources shared, OutputDescription outputs, bool ownsShared, FrameUploadRing? uploads)
        {
            _shared = shared ?? throw new ArgumentNullException(nameof(shared));
            _ownsShared = ownsShared;
            _outputs = outputs;
            _gd = shared.Device;
            var factory = _gd.ResourceFactory;

            _ownsUploads = uploads == null;
            _uploads = uploads ?? new FrameUploadRing(_gd);

            _sceneLayout = shared.SceneLayout;
            _textureLayout = shared.TextureLayout;
            _jointPaletteLayout = shared.JointPaletteLayout;

            _textureCache = shared.EntityTextures;

            var vsDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(ZoneShaders.VertexShaderGlsl),
                "main");
            var fsDesc = new ShaderDescription(
                ShaderStages.Fragment,
                Encoding.UTF8.GetBytes(ZoneShaders.FragmentShaderGlsl),
                "main");

            Shader[] shaders = factory.CreateFromSpirv(vsDesc, fsDesc);
            _ownedShaders.AddRange(shaders);

            var vertexLayout = new VertexLayoutDescription(
                new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 0),
                new VertexElementDescription("Normal", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 12),
                new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 24),
                new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm, 32));

            var layouts = new[] { _sceneLayout, _textureLayout };
            _pipeline = CreatePipeline(layouts, vertexLayout, shaders, BlendStateDescription.SingleOverrideBlend, depthWrite: true);
            _depthPipeline = CreatePipeline(layouts, vertexLayout, shaders, DepthOnlyBlend, depthWrite: true);
            _fadePipeline = CreatePipeline(layouts, vertexLayout, shaders, BlendStateDescription.SingleAlphaBlend, depthWrite: false);

            var skinnedVsDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(ZoneShaders.SkinnedVertexShaderGlsl),
                "main");
            Shader[] skinnedShaders = factory.CreateFromSpirv(skinnedVsDesc, fsDesc);
            _ownedShaders.AddRange(skinnedShaders);

            var skinnedVertexLayout = new VertexLayoutDescription(
                new VertexElementDescription("Position0", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 0),
                new VertexElementDescription("Position1", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 12),
                new VertexElementDescription("Normal0", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 24),
                new VertexElementDescription("Normal1", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 36),
                new VertexElementDescription("Weights", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 48),
                new VertexElementDescription("Joints", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 56),
                new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 64),
                new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm, 72));

            var skinnedLayouts = new[] { _sceneLayout, _textureLayout, _jointPaletteLayout };
            _skinnedPipeline = CreatePipeline(skinnedLayouts, skinnedVertexLayout, skinnedShaders, BlendStateDescription.SingleOverrideBlend, depthWrite: true);
            _skinnedDepthPipeline = CreatePipeline(skinnedLayouts, skinnedVertexLayout, skinnedShaders, DepthOnlyBlend, depthWrite: true);
            _skinnedFadePipeline = CreatePipeline(skinnedLayouts, skinnedVertexLayout, skinnedShaders, BlendStateDescription.SingleAlphaBlend, depthWrite: false);

            BuildFallbackProxies();
        }

        /// <summary>Writes no colour: the depth pass of a faded entity (see <see cref="IsFaded"/>).</summary>
        private static readonly BlendStateDescription DepthOnlyBlend = new(RgbaFloat.Black,
            new BlendAttachmentDescription(true, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add));

        private Pipeline CreatePipeline(ResourceLayout[] layouts, VertexLayoutDescription vertexLayout, Shader[] shaders, BlendStateDescription blend, bool depthWrite, OutputDescription? outputs = null) =>
            _gd.ResourceFactory.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                BlendState = blend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: depthWrite,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None,
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = layouts,
                ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, shaders),
                Outputs = outputs ?? _outputs
            });

        /// <summary>
        /// Whether an event has faded the entity (0x6C, <see cref="WorldEntity.EventAlpha"/> under opaque), it is fading in
        /// (#575), or fading out under InvisFlag (#777). A faded entity is drawn after the others, first into depth only and
        /// then blended over what is behind it, so it shows as one see-through body rather than its inner layers.
        /// </summary>
        private bool IsFaded(WorldEntity entity, uint localPlayerServerId, bool fadeIn, double nowSeconds) =>
            entity.EventAlpha < WorldEntity.OpaqueEventAlpha || entity.IsHalfTransparent || DrawsSeeThroughAsSelf(entity, localPlayerServerId)
            || (fadeIn && _fadeIn.IsFading(entity.ServerId, nowSeconds))
            || (FadesInvisibleBody(entity, localPlayerServerId) && entity.InvisibleBodyOpacity(nowSeconds) < 1f);

        /// <summary>
        /// The local player under the server's InvisFlag: retail draws it to itself at half alpha, keeping its shadow
        /// (capture-retail, local LandSandBoat, 2026-11-15; <see cref="WorldEntity.IsDrawnToOthers"/>).
        /// </summary>
        private static bool DrawsSeeThroughAsSelf(WorldEntity entity, uint localPlayerServerId) =>
            entity.IsInvisible && !entity.IsInEvent && localPlayerServerId != 0 && entity.ServerId == localPlayerServerId;

        /// <summary>
        /// Whether the entity's body is drawn with its InvisFlag fade (<see cref="WorldEntity.InvisibleBodyOpacity"/>, #777):
        /// someone else under the flag, not in the running event.
        /// </summary>
        internal static bool FadesInvisibleBody(WorldEntity entity, uint localPlayerServerId) =>
            entity.IsInvisible && !entity.IsInEvent && (localPlayerServerId == 0 || entity.ServerId != localPlayerServerId);

        /// <summary>
        /// Whether this frame fades in the entities it draws for the first time (#575): not for the lobby's preview, while
        /// fade-ins are held off after the view changed worlds (<see cref="ShowWithoutFadeIn"/>), or while the loading
        /// screen is black.
        /// </summary>
        internal static bool FrameFadesIn(bool fadeIn, bool heldOff, float loadingScreenOpacity) =>
            fadeIn && !heldOff && loadingScreenOpacity < 1f;

        /// <summary>
        /// Whether the entity, first drawn this frame, fades in (#575): not for an event's actor, which the script
        /// fades itself (0x6C).
        /// </summary>
        internal static bool FadesIn(bool frameFadesIn, WorldEntity entity) => frameFadesIn && !entity.IsInEvent;

        /// <summary>The local player of the last <see cref="RenderEntities"/> call (0 before one).</summary>
        public uint LocalPlayerServerId { get; private set; }

        /// <summary>
        /// Whether this viewport draws the entity: its own local player by <see cref="WorldEntity.IsDrawn"/> (an invisible
        /// self is drawn see-through), everyone else by <see cref="WorldEntity.IsDrawnToOthers"/> (an invisible character is
        /// not drawn, except the body one turning invisible in view keeps until its fade-out, #777). The effect passes that
        /// follow a body use it too.
        /// </summary>
        public bool Draws(WorldEntity entity) =>
            entity.ServerId == LocalPlayerServerId && LocalPlayerServerId != 0 ? entity.IsDrawn : entity.IsDrawnToOthers;

        /// <summary>
        /// Runs the motion of an actor an event keeps hidden, so a gesture the script starts before showing it is already
        /// under way when it appears (#614). Lower Delkfutt's Tower's event 38 starts the Wolfgang stand-in 0x010B8124's
        /// <c>bk00</c> at 19.28 s and shows it at 19.65 s; with its motion paused while hidden, the gesture only started when
        /// it was shown and its first frames blended out of the idle stance, a flash of the wrong stance on the shot change.
        /// Retail's motion scheduler keeps running for a hidden actor (*inference* from the script: it times the swap with the
        /// gesture already playing).
        /// </summary>
        private static void AdvanceHiddenEventActor(WorldEntity entity, EntityModel? model, float deltaSeconds)
        {
            if (entity.IsMotionFrozen) return;
            AdvanceOffScreen(entity, model, mounted: false, MountFrame.None, null, localPlayerServerId: 0, isLocalPlayerEngaged: false,
                isLocalPlayerKnockoutHeld: false, deltaSeconds);
        }

        /// <summary>
        /// Renders all active, spawned entities in the world into the active command list.
        /// </summary>
        /// <summary>
        /// The sub-environment linked to the floor under an entity (display-space feet position), or null outdoors.
        /// The floor is re-probed only after the entity moves half a yalm.
        /// </summary>
        private string? GetEntityEnvironment(uint serverId, Vector3 feet, ZoneGeometry zone)
        {
            if (_entityEnvironments.TryGetValue(serverId, out var cached) && Vector3.DistanceSquared(cached.Probe, feet) < 0.25f)
            {
                return cached.EnvironmentId;
            }
            var floor = ZoneRaycaster.FindFloor(zone, feet + new Vector3(0.0f, 1.0f, 0.0f), 6.0f);
            string? environmentId = floor != null && !string.IsNullOrEmpty(floor.EnvironmentId) ? floor.EnvironmentId : null;
            _entityEnvironments[serverId] = (feet, environmentId);
            return environmentId;
        }

        /// <summary>Forgets cached per-entity floor probes (call on zone change).</summary>
        public void ResetEnvironmentProbes()
        {
            _entityEnvironments.Clear();
            _actorAnchors.Clear();
            _rideCullBoxes.Clear();
            _shadowLights.Clear();
            _shadowGrounds.Clear();
        }

        /// <summary>Draws the entities this frame, the see-through ones after the others, and queues their shadows.</summary>
        /// <param name="fadeIn">
        /// Whether an entity first drawn with a model fades in (#575). The lobby's character preview passes false: retail's
        /// character select was not measured.
        /// </param>
        /// <param name="isLocalPlayerKnockoutHeld">
        /// An event holds the local player: a knockout keeps the character standing until the event ends (#1192).
        /// </param>
        public void RenderEntities(
            CommandList cl,
            ViewportCamera camera,
            ZoneEnvironmentSettings environment,
            IEnumerable<WorldEntity> entities,
            ResourceManager? resourceManager,
            float deltaSeconds = 0f,
            uint localPlayerServerId = 0,
            bool isLocalPlayerEngaged = false,
            Vector3? localPlayerDisplayPos = null,
            ZoneCollisionMesh? collision = null,
            PlatformHeight[]? platforms = null,
            ZoneGeometry? zone = null,
            IReadOnlyDictionary<string, ActorLighting>? subEnvironments = null,
            string localPlayerRidingPlatformId = "",
            float? localPlayerDisplayHeading = null,
            bool fadeIn = true,
            bool isLocalPlayerKnockoutHeld = false)
        {
            _shadowDraws.Clear(); // drawn later by DrawQueuedShadows; a frame that never drew them must not pile up
            _shadowCollision = collision;
            if (_disposed || cl == null || entities == null) return;
            LocalPlayerServerId = localPlayerServerId;
            // Fade-ins (#575) run on the scene clock (the game clock since #964), so an entity off screen for part of its fade
            // comes back further in.
            double now = ActorColorTrack.Now;
            bool frameFadesIn = FrameFadesIn(fadeIn, _fadeIn.IsHeldOff(now), LoadingScreenOpacity);
            bool modelsPending = false;
            // The lobby's preview leaves the fade-ins alone: it shares this renderer with the zone it covers.
            if (fadeIn) _fadeIn.Retain(entities);

            if (resourceManager != null && resourceManager.CacheGeneration != _shared.EntityModelGeneration)
            {
                // The resource cache was cleared (a VFS reload): its models are rebuilt from the new files, so the
                // GPU copies of the old ones would never be drawn again. Free them rather than keep them to exit.
                _shared.EntityModelGeneration = resourceManager.CacheGeneration;
                _shared.ReloadEntityResources();
            }

            int draws = 0;
            int visible = 0;
            int culled = 0;
            TargetAnchor = null;
            SubTargetAnchor = null;
            _overheadAnchors.Clear();
            _hiddenByRoutine.Clear();
            _drawnBodies.Clear();

            float fogFar = (environment.FogEnabled && environment.FogEnd > environment.FogStart) ? environment.FogEnd : -1.0f;
            float fogRange = Math.Max(0.001f, fogFar - environment.FogStart);
            var frustum = camera.Frustum;
            var outdoorLights = ActorLighting.From(environment);

            // One copy into a reused list, then struct-enumerated loops: a foreach over the interface boxed an enumerator
            // per loop per frame (#724).
            var frameEntities = _frameEntities;
            frameEntities.Clear();
            if (entities is List<WorldEntity> entityList) frameEntities.AddRange(entityList);
            else if (entities is IReadOnlyList<WorldEntity> indexed) { for (int i = 0; i < indexed.Count; i++) frameEntities.Add(indexed[i]); }
            else frameEntities.AddRange(entities);

            _lookTargets.Clear();
            _lookTargetsByIndex.Clear();
            foreach (var entity in frameEntities)
            {
                if (entity.EventLook == null && entity.FaceTargetIndex == 0) continue;
                foreach (var other in frameEntities)
                {
                    _lookTargets[other.ServerId] = other;
                    if (other.IsSpawned && other.TargetIndex != 0) _lookTargetsByIndex[other.TargetIndex] = other;
                }
                break;
            }

            _drawOrder.Clear();
            foreach (var entity in frameEntities)
            {
                if (!IsFaded(entity, localPlayerServerId, fadeIn, now)) _drawOrder.Add(entity);
            }
            foreach (var entity in frameEntities)
            {
                if (IsFaded(entity, localPlayerServerId, fadeIn, now)) _drawOrder.Add(entity);
            }

            foreach (var entity in _drawOrder)
            {
                if (!entity.IsSpawned)
                {
                    _jointPaletteByEntity.TryRemove(entity.ServerId, out _);
                    _jointPaletteByEntity.TryRemove(MountPaletteKey(entity.ServerId), out _);
                    _entityEnvironments.Remove(entity.ServerId);
                    _actorAnchors.Remove(entity.ServerId);
                    _actorAnchors.Remove(MountModels.ActorKey(entity.ServerId));
                    _faces.Remove(entity.ServerId);
                    _rideCullBoxes.Remove(entity.ServerId);
                    continue;
                }

                // Where and facing which way the character is drawn: its own fields, except a remote one between ticks (below).
                Vector3 shownPosition = entity.Position;
                float? shownHeading = null;

                // A running event (cutscene) may place the entity itself (retail CopyAllPosEvent) or hide it.
                // The local player's own position stays the controller's (it is what the client reports to the server).
                var eventPose = entity.EventPose;
                if (eventPose != null)
                {
                    // The script moves the pose on the game tick; the drawing follows it smoothly (walks, turns).
                    if (!_eventPoses.TryGetValue(entity.ServerId, out var smoother))
                    {
                        // From the heading it is drawn with: an NPC turning to face the player as a talk starts eases round.
                        float drawnHeading = (entity.RenderHeadingRadians != 0f || entity.Direction != 0) ? entity.RenderHeadingRadians : entity.HeadingRadians;
                        // From where it was drawn: a remote character's pose this frame (#713), the player its own position.
                        var startPosition = entity.ServerId != localPlayerServerId ? entity.PoseAt(WorldEntity.ClockSeconds).Position : entity.Position;
                        smoother = EventPoseSmoother.Start(startPosition, drawnHeading, eventPose);
                        _eventPoses[entity.ServerId] = smoother;
                    }
                    smoother.Advance(eventPose, deltaSeconds, entity.EventTurnSpeed);
                    eventPose = eventPose with { Position = smoother.Position, Heading = smoother.Heading };
                    if (entity.ServerId != localPlayerServerId) entity.Position = eventPose.Position;
                    entity.RenderHeadingRadians = eventPose.Heading;
                }
                // A remote character is drawn where its playback is at this frame's time (#713): the session's tick plays the
                // motion back and alone writes it; the drawing reads it, smooth at any frame rate.
                else if (entity.ServerId != localPlayerServerId)
                {
                    (shownPosition, float poseHeading) = entity.PoseAt(WorldEntity.ClockSeconds);
                    shownHeading = poseHeading;
                    // After an event that only turned the entity (Deraquien facing the player), it turns back to its server
                    // heading at the event turn's ease, as retail blends it; one the event moved away is put back at once.
                    if (_eventPoses.TryGetValue(entity.ServerId, out var returning))
                    {
                        bool putBack = Vector3.DistanceSquared(returning.Position, shownPosition) > EventPoseSmoother.PlacementDistance * EventPoseSmoother.PlacementDistance;
                        returning.Advance(new EventPose(shownPosition, entity.HeadingRadians, 0f), deltaSeconds);
                        float left = MathF.Abs(MathF.IEEERemainder(entity.HeadingRadians - returning.Heading, MathF.Tau));
                        if (putBack || left < 0.01f) _eventPoses.Remove(entity.ServerId);
                        else shownHeading = returning.Heading;
                    }
                }
                else
                {
                    // The player keeps the event's placement as its own position (#338); the next event starts from there.
                    _eventPoses.Remove(entity.ServerId);
                    // Drawn with the tick-smoothed precise heading that goes with its smoothed position (#547).
                    entity.RenderHeadingRadians = localPlayerDisplayHeading ?? entity.HeadingRadians;
                }
                if (!Draws(entity))
                {
                    // An actor an event keeps hidden has its model built ahead (#459 round 3): Lower Delkfutt's Tower's events
                    // 38 and 39 swap three Wolfgang entities (0x010B8122-24) by hiding one and showing the next, 0.37 s apart,
                    // and one first built when shown was missing for the frames its build took.
                    if (entity.IsEventHidden && entity.ServerId != localPlayerServerId && resourceManager != null)
                    {
                        resourceManager.RequestEntityModel(entity, out var hiddenModel);
                        AdvanceHiddenEventActor(entity, hiddenModel, deltaSeconds);
                    }
                    continue;
                }

                // Server position is in FFXI coordinates: (x, y, z).
                // Mapped to terrain display coordinates: (-x, -y, z).
                // For the local player, use the camera-synchronized position snapshot to eliminate cross-thread motion jitter.
                // Other characters stand on the zone's floor, as in the legacy client, whatever height they report.
                // An event places its actors on the floor below their event position unless it keeps their height (0x33 / 0x59 sub 5).
                Vector3 pos = eventPose != null
                    ? new Vector3(-eventPose.Position.X,
                        entity.KeepsEventHeight ? -eventPose.Position.Y : -EntityGrounding.GetEventDisplayHeight(eventPose.Position, collision,
                            platforms ?? Array.Empty<PlatformHeight>(), entity.ServerId == localPlayerServerId ? localPlayerRidingPlatformId : entity.RidingPlatformId),
                        eventPose.Position.Z)
                    : (entity.ServerId == localPlayerServerId && localPlayerDisplayPos.HasValue)
                    ? localPlayerDisplayPos.Value
                    : new Vector3(-shownPosition.X, -EntityGrounding.GetDisplayHeight(entity, shownPosition, collision, platforms), shownPosition.Z);

                // Heading angle is the wire convention: 0=East(+X), 64=South(-Z), 128=West(-X), 192=North(+Z).
                // In display space (pos = (-x, -y, z)), entity model at rest faces (+1, 0, 0),
                // so rotating by (-headingRad - MathF.PI) aligns the model's front facing vector with the travel vector.
                float headingRad = shownHeading ?? ((entity.RenderHeadingRadians != 0f || entity.Direction != 0)
                    ? entity.RenderHeadingRadians
                    : entity.HeadingRadians);
                var headingRot = Matrix4x4.CreateRotationY(-headingRad - MathF.PI);
                // The mount drawn this frame: the one ridden, or one leaving after a dismount (#437, MountTransitions).
                var mountFrame = entity.Type == EntityType.Player
                    ? MountTransitions.Observe(entity, moving: entity.Animation.Current is not (AnimationCategory.Idle or AnimationCategory.Combat
                        or AnimationCategory.Death or AnimationCategory.Healing or AnimationCategory.Sitting or AnimationCategory.ChairSitting),
                        isLocalPlayer: entity.ServerId == localPlayerServerId)
                    : MountFrame.None;
                bool mounted = mountFrame.Mount.IsMounted;
                // Until the model is known the character is drawn at an event's size or 1 (EntityDrawScale).
                float anchorScale = EntityDrawScale.Of(entity);
                var sizeScale = Matrix4x4.CreateScale(anchorScale);

                // Actor effects follow the entity even while its body is off screen; the pose is the last one drawn.
                _actorAnchors.TryGetValue(entity.ServerId, out var previousAnchor);
                var groundFrame = EntityRotMatrix * sizeScale * headingRot * Matrix4x4.CreateTranslation(pos);
                _actorAnchors[entity.ServerId] = previousAnchor with { ModelToWorld = groundFrame, GroundToWorld = groundFrame };

                // Resolve the model, on screen or off. The local player's model is built here if it has to be; everyone else's
                // is built on a worker (#573), so a newly seen player appears a few frames later instead of stalling the frame.
                // Off screen it still times the fade-in (#575) and binds the model the bump reads (#470, WorldEntity.DrawnModel).
                EntityModel? entityModel = null;
                if (resourceManager != null)
                {
                    if (entity.ServerId == localPlayerServerId) resourceManager.TryLoadEntityModel(entity, out entityModel);
                    // An entity changing gear keeps its old look until the new one is built, then swaps without a fade (the
                    // maintainer's choice on #575: retail blanks it for about 0.8 s, fades the new look in and drops a target
                    // on it). A newly seen one has no model meanwhile and draws nothing.
                    else if (resourceManager.RequestEntityModel(entity, out entityModel) == EntityModelRequest.Pending && entityModel == null)
                    {
                        modelsPending = true;
                        continue;
                    }
                }
                // The scale the character is drawn at (EntityDrawScale) scales the whole model, and the anchor its effects
                // follow on screen or off: a running event's model size (0xB6 sub 0x0F, #704), else its model's info scale
                // (EntityModel.SizeScaleFor): a fixed model's for its size class (#82 round 5: Fenrir at 0.75, Garuda at 0.9),
                // a race model's for the player's build or an NPC's medium (#717: a medium Tarutaru at 0.87). Mounted, the
                // rider and its mount together (#87; retail-measured on the chocobo at three builds, #768), Fenrir excepted
                // (MountModels.MountScale).
                float drawScale = EntityDrawScale.Of(entity, entityModel);
                if (drawScale != anchorScale)
                {
                    sizeScale = Matrix4x4.CreateScale(drawScale);
                    var scaledGround = EntityRotMatrix * sizeScale * headingRot * Matrix4x4.CreateTranslation(pos);
                    _actorAnchors[entity.ServerId] = _actorAnchors[entity.ServerId] with { ModelToWorld = scaledGround, GroundToWorld = scaledGround };
                }
                // An entity drawn with a model for the first time fades in (#575), timed from its first frame on or off
                // screen: turning to an entity that came into range behind the camera shows it as it is by now.
                float fadeInOpacity = entityModel != null && fadeIn
                    ? _fadeIn.Opacity(entity.ServerId, FadesIn(frameFadesIn, entity), now)
                    : 1f;

                // An event's actors are never culled by their placement: a held event motion can carry the body far from it
                // (#459: Lower Delkfutt's Tower event 37's Bahamut ends hou0 22 yalms ahead of his placement, where camera d002
                // looks, with the placement itself behind the camera). A scene has few actors. Anyone else is culled against its
                // model's own box (#752), with its mount while it rides (CullBoxFor).
                bool rides = mounted || mountFrame.Departing;
                ModelBox? ownBox = entityModel != null ? CullBox(entityModel) : null;
                // A ride box belongs to the ride it was drawn with: it goes as soon as the entity is on foot.
                if (!rides) _rideCullBoxes.Remove(entity.ServerId);
                var (cullBox, rideUnboxed) = CullBoxFor(rides, mountFrame.Departing,
                    _rideCullBoxes.TryGetValue(entity.ServerId, out var rideBox) ? rideBox : null, ownBox);
                var (minBox, maxBox) = WorldCullBox(cullBox, _actorAnchors[entity.ServerId].ModelToWorld, pos);
                if (eventPose == null && !rideUnboxed && !frustum.IntersectsBox(minBox, maxBox))
                {
                    culled++;
                    AdvanceOffScreen(entity, entityModel, mounted, mountFrame, resourceManager, localPlayerServerId, isLocalPlayerEngaged,
                        isLocalPlayerKnockoutHeld, deltaSeconds);
                    continue;
                }

                // An event faded it out completely (0x6C to alpha 0): nothing to draw.
                int eventAlpha = entity.EventAlpha;
                // Another character turning invisible: its body fades out once the action that made it so lands (#777).
                if (FadesInvisibleBody(entity, localPlayerServerId))
                {
                    eventAlpha = Math.Min(eventAlpha, (int)MathF.Round(entity.InvisibleBodyOpacity(now) * WorldEntity.OpaqueEventAlpha));
                }
                if (eventAlpha <= 0) continue;
                // A routine's colour fade (0x29: kesu on a despawning entity, the battlefield warps; #206 / #311), and its
                // RGB (level down's darkening to black and back, #590). A summoned pet or Trust faded out by it alone is still
                // there: it animates and keeps its overhead point and name plate, with nothing of it drawn. Retail shows a summoned
                // avatar's name before its presentation brings the body in, and a released one's grey name until its despawn,
                // after kesu has faded the body (#889). So is a character changing jobs, whose name plate stays up
                // (#1481). Any other entity faded out is left out whole, as before (retail not compared for a despawning mob).
                var routineColor = Vector3.One;
                bool routineHidden = false;
                bool changingJob = entity.IsChangingJob;
                bool opaqueButForRoutine = eventAlpha >= WorldEntity.OpaqueEventAlpha;
                if (entity.ActorColor.IsActive)
                {
                    var sampled = entity.ActorColor.Sample(ActorColorTrack.Now);
                    float routineAlpha = Math.Clamp(sampled.W, 0f, 1f);
                    eventAlpha = Math.Min(eventAlpha, (int)MathF.Round(routineAlpha * WorldEntity.OpaqueEventAlpha));
                    // A summoned pet or Trust (spawned with the PetNewFlag, or leaving with the PetKillFlag): an avatar is sent as
                    // a monster, so its type does not tell.
                    routineHidden = eventAlpha <= 0 && (entity.PetSpawnTimestamp != 0 || entity.IsPetDeparting || changingJob);
                    if (eventAlpha <= 0 && !routineHidden) continue;
                    routineColor = new Vector3(sampled.X, sampled.Y, sampled.Z);
                }
                // 0x00E Flags3 bit 31 (LandSandBoat ghost_phase): retail draws the entity at alpha 0.5 (XiPackets 0x000E).
                if (entity.IsHalfTransparent) eventAlpha = Math.Min(eventAlpha, WorldEntity.OpaqueEventAlpha / 2);
                // A see-through body casts no shadow, except the invisible local player's, which keeps it as on retail, and that of
                // a character changing jobs, whose shadow stays whole until the body is gone and comes back whole with its
                // first faded frame (retail on local LSB, 2026-12-24, #1481).
                bool castsShadow = eventAlpha >= WorldEntity.OpaqueEventAlpha || (changingJob && opaqueButForRoutine && eventAlpha > 0);
                if (DrawsSeeThroughAsSelf(entity, localPlayerServerId)) eventAlpha = Math.Min(eventAlpha, WorldEntity.OpaqueEventAlpha / 2);
                bool faded = eventAlpha < WorldEntity.OpaqueEventAlpha;

                // The model's GPU copy.
                GpuEntityModel? gpuModel = entityModel != null ? GetOrUploadGpuModel(entityModel) : null;

                if ((gpuModel == null || gpuModel.Submeshes.Count == 0) && !IsDrawnByEffectsAlone(entity, entityModel, resourceManager))
                {
                    // Doors, elevators and ships carry a door ID that drives zone geometry rather than a model of their own,
                    // and model-less NPCs are invisible event triggers; the legacy client draws nothing for either.
                    // Only entities that reference a model we failed to load get a debug proxy.
                    if (!HasOwnModelReference(entity))
                    {
                        // A door is still a target: retail points the cursor at its middle, where the server places the
                        // door entity (the centre of its doorway's 0x36 box; Metalworks retail screenshot, 2026-10-03).
                        if (entity.Type == EntityType.Door && TargetServerId != 0 && entity.ServerId == TargetServerId) TargetAnchor = pos;
                        if (entity.Type == EntityType.Door && SubTargetServerId != 0 && entity.ServerId == SubTargetServerId) SubTargetAnchor = pos;
                        continue;
                    }

                    // A model that failed to load while the loading screen is fading is drawn as nothing, not the placeholder.
                    if (LoadingScreenOpacity > 0f) continue;
                    gpuModel = entity.Type switch
                    {
                        EntityType.Player => _fallbackPlayerProxy,
                        EntityType.Monster => _fallbackMonsterProxy,
                        _ => _fallbackNpcProxy
                    };
                    entityModel = null;
                    if (gpuModel == null || gpuModel.Submeshes.Count == 0) continue;
                }
                if (gpuModel == null) continue;

                visible++;

                bool isFallback = ReferenceEquals(gpuModel, _fallbackPlayerProxy) ||
                                  ReferenceEquals(gpuModel, _fallbackNpcProxy) ||
                                  ReferenceEquals(gpuModel, _fallbackMonsterProxy);
                var rotMatrix = isFallback ? Matrix4x4.Identity : EntityRotMatrix;
                if (!isFallback && fadeInOpacity < 1f)
                {
                    // Fading in (#575). Its shadow stays as it was: retail's shadow appears with the first faded frame.
                    eventAlpha = Math.Min(eventAlpha, (int)MathF.Ceiling(fadeInOpacity * WorldEntity.OpaqueEventAlpha));
                    faded = eventAlpha < WorldEntity.OpaqueEventAlpha;
                }
                // A rider sits on its mount's seat (#87): the mount is posed first, scaled for the rider's race, and the rider
                // follows its seat (round 2: the bob, idle included). A mount left from the last frame frees its palette.
                bool isLocalEntity = entity.ServerId == localPlayerServerId;
                bool engagedNow = isLocalEntity ? isLocalPlayerEngaged : (entity.ClaimServerId != 0 || entity.AnimationState == 1);
                // Once per frame in wall time, however many viewports draw this world (#307). The rider and its mount advance
                // by the same claim, so a gait of the same length stays in phase (#499).
                float frameSeconds = entity.Animation.ClaimFrameTime(deltaSeconds);
                // A player in a /sitchair status sits on its chair (#379); a mounted one sits in none.
                var chairFrame = entity.Type == EntityType.Player && !mounted && !mountFrame.Departing && !isFallback
                    ? ChairTransitions.Observe(entity)
                    : ChairFrame.None;
                var ride = chairFrame.IsShown
                    ? PrepareChair(cl, entity, chairFrame, resourceManager, frameSeconds)
                    : mounted || _jointPaletteByEntity.ContainsKey(MountPaletteKey(entity.ServerId))
                        ? PrepareMount(cl, entity, mountFrame, isFallback ? null : entityModel, resourceManager, engagedNow, isLocalEntity, frameSeconds, drawScale)
                        : null;
                var seatShift = ride is { } seated && !isFallback ? seated.RiderShift : Matrix4x4.Identity;
                if (ride != null) _actorAnchors[entity.ServerId] = _actorAnchors[entity.ServerId] with { ModelToWorld = seatShift * EntityRotMatrix * sizeScale * headingRot * Matrix4x4.CreateTranslation(pos) };
                else _actorAnchors.Remove(MountModels.ActorKey(entity.ServerId));
                var worldMatrix = seatShift * rotMatrix * (isFallback ? Matrix4x4.Identity : sizeScale) * headingRot * Matrix4x4.CreateTranslation(pos);

                var uniform = new ZoneSceneUniform
                {
                    World = worldMatrix,
                    View = camera.ViewMatrix,
                    Projection = camera.ProjectionMatrix,
                    FogColor = environment.FogColor,
                    FogParams = new Vector4(environment.FogStart, fogFar, 1.0f / fogRange, environment.FogDensity),
                    EyePosition = new Vector4(camera.Position, 1.0f),
                    WeatherParams = Vector4.Zero,
                };
                bool isTarget = TargetServerId != 0 && entity.ServerId == TargetServerId;
                // Z: the target flash; W: how see-through an event made the entity (1 - its alpha, 0x80 = opaque).
                float flash = isTarget ? TargetFlashAmount : 0.0f;
                if (SubTargetFlashServerIds.Contains(entity.ServerId)) flash = MathF.Max(flash, SubTargetFlashAmount);
                uniform.SkyLayerParams = new Vector4(0.0f, 0.0f, flash,
                    faded ? 1.0f - eventAlpha / (float)WorldEntity.OpaqueEventAlpha : 0.0f);

                // Actors take the 0x2F model lights of the environment they stand in: a floor linked to a
                // sub-environment (a cave or interior) uses that environment's, anywhere else the zone's weather.
                // Models with a blur aura (0x5E: the avatars and Prime avatars) keep the zone's lights indoors: in retail
                // they stay bright in Dynamis-Jeuno's dark palace while the goblins beside them darken (image-15.png,
                // TESTING-2026-10-18 round 2; estimated from that one capture, #7).
                var lights = outdoorLights;
                if (entityModel?.BlurAura == null && zone != null && subEnvironments != null && subEnvironments.Count > 0
                    && GetEntityEnvironment(entity.ServerId, pos, zone) is { } environmentId
                    && subEnvironments.TryGetValue(environmentId, out var indoorLights))
                {
                    lights = indoorLights;
                }
                lights.ApplyTo(ref uniform);
                // An aura's rings tint the body it surrounds (#889: Carbuncle pale cyan, not the texture's teal).
                ApplyActorColor(ref uniform, entityModel?.BlurAura is { } bodyAura ? routineColor * AuraBodyTint(bodyAura) : routineColor);

                var entitySet = SceneSet(uniform);

                var skinnedModel = gpuModel.IsSkinned && entityModel?.Skeleton is { Count: > 0 } ? entityModel : null;
                // Mounted, the same meshes play the riding pack (#87).
                if (skinnedModel != null && mounted) skinnedModel = RiderOrSelf(entity, mountFrame, skinnedModel, resourceManager);
                bool isSkinned = skinnedModel != null;
                // The ride's cull box for the next frames: the rider model drawn (its riding pack) on its seat, with its mount.
                ModelBox? rideDrawn = rides && ride is { } boxedRide && skinnedModel != null
                    ? RideCullBox(CullBox(skinnedModel), CullBox(boxedRide.Mount), boxedRide.RiderShift, boxedRide.Scale, boxedRide.ForwardYalms, drawScale)
                    : null;
                if (RideBoxToKeep(rides, rideDrawn, ownBox) is { } keptRide) _rideCullBoxes[entity.ServerId] = keptRide;
                else _rideCullBoxes.Remove(entity.ServerId);

                cl.SetPipeline(faded ? (isSkinned ? _skinnedDepthPipeline : _depthPipeline) : (isSkinned ? _skinnedPipeline : _pipeline));
                ResourceSet? paletteSet = null;
                int hiddenWeapons = 0; // weapon slots the actor's routines hide (a stowed ranged weapon, melee during a cast)
                cl.SetGraphicsResourceSet(0, entitySet);

                if (skinnedModel != null)
                {
                    bool isLocalPlayer = entity.ServerId == localPlayerServerId;
                    bool engaged = isLocalPlayer ? isLocalPlayerEngaged : (entity.ClaimServerId != 0 || entity.AnimationState == 1);
                    var category = AnimationStateClassifier.Classify(entity, engaged, isLocalPlayer, knockoutHeld: isLocalPlayerKnockoutHeld);

                    // A frozen entity's state does not follow its category: logging it would repeat every frame.
                    if (!isLocalPlayer && category != entity.Animation.Current && !entity.IsMotionFrozen)
                    {
                        double elapsedSincePacketMs = entity.LastPositionChangeUtc != DateTime.MinValue
                            ? (DateTime.UtcNow - entity.LastPositionChangeUtc).TotalMilliseconds
                            : -1;
                        float distToTarget = Vector3.Distance(entity.Position, entity.TargetPosition);

                        GordianLog.Info(LogCategories.Locomotion,
                            $"[Entity 0x{entity.ServerId:X8}:{entity.Name}] ANIMATION STATE CHANGED: {entity.Animation.Current} -> {category} " +
                            $"(Speed={entity.Speed}, ElapsedSincePacket={elapsedSincePacketMs:F0}ms, DistRemaining={distToTarget:F2}, MovTime={entity.LastMovTime})");
                    }

                    // The freeze rule (MotStopFlag) is StepMotion's, shared with the entities off screen.
                    if (StepMotion(entity, frameSeconds, category, skinnedModel) && NpcStanceResolver.IsStateDriven(skinnedModel))
                    {
                        LogStateDrivenClip(entity, category);
                    }

                    // Weapons sit in the hands while engaged; the draw and sheathe move them partway through.
                    bool weaponsInHands = entity.Animation.WeaponGripOverride ?? engaged;
                    var palette = _jointPaletteByEntity.GetOrAdd(entity.ServerId, NewJointPalette);
                    var headTurn = HeadTurn(entity, eventPose?.Position ?? shownPosition, headingRad, deltaSeconds);
                    var face = Face(entity, skinnedModel, category, deltaSeconds);
                    palette.Set = UpdateJointPalette(skinnedModel, gpuModel.JointLimit, entity.Animation, weaponsInHands ? skinnedModel.ParentOverrides : null, headTurn, face, palette.Poses, out var pose);
                    _actorAnchors[entity.ServerId] = _actorAnchors[entity.ServerId] with { Skeleton = skinnedModel.Skeleton, Pose = pose };
                    cl.SetGraphicsResourceSet(2, palette.Set);
                    paletteSet = palette.Set;
                    hiddenWeapons = entity.Animation.HiddenWeaponSlots;
                }

                float overheadHeight = isSkinned ? OverheadHeight(entityModel!, _actorAnchors[entity.ServerId].Pose) * drawScale : ProxyOverheadHeight;
                // A rider's name plate (#87, round 2 H12): its own overhead point over the mount's seat, about a yalm over the
                // seated head as in retail (image-9.png), not over the head itself.
                if (ride is { } plated && isSkinned) overheadHeight += plated.PlateLift * drawScale;
                var overhead = pos + new Vector3(0.0f, overheadHeight, 0.0f);
                _overheadAnchors.Add(new OverheadAnchor(entity.ServerId, overhead));
                if (isTarget) TargetAnchor = overhead;
                if (SubTargetServerId != 0 && entity.ServerId == SubTargetServerId) SubTargetAnchor = overhead;

                if (routineHidden) _hiddenByRoutine.Add(entity.ServerId);
                if (routineHidden || (HideLocalPlayer && entity.ServerId == localPlayerServerId)) continue;

                draws += DrawSubmeshes(cl, gpuModel, hiddenWeapons, uniform);
                if (!faded && paletteSet != null && entityModel is { HasNoBody: false })
                {
                    AddDrawnBody(entityModel, _actorAnchors[entity.ServerId].Pose, uniform.World, hiddenWeapons);
                }
                if (!faded && paletteSet != null && skinnedModel?.BlurAura is { } aura) QueueBlurAura(uniform, paletteSet, gpuModel, hiddenWeapons, aura, entity.ServerId, _actorAnchors[entity.ServerId].Pose);
                // A model with no body (a Home Point, an invisible event NPC) casts no shadow (#577 round 2).
                if (castsShadow && !isFallback && !entity.HidesShadow && entityModel?.HasNoBody != true)
                    QueueShadow(uniform, paletteSet, gpuModel, hiddenWeapons, pos, entity.ServerId == localPlayerServerId, overhead.Y - pos.Y, entity.ServerId, deltaSeconds);
                if (faded)
                {
                    // The depth pass above; now the colour, blended, only where the body is nearest.
                    cl.SetPipeline(isSkinned ? _skinnedFadePipeline : _fadePipeline);
                    cl.SetGraphicsResourceSet(0, entitySet);
                    if (paletteSet != null) cl.SetGraphicsResourceSet(2, paletteSet);
                    draws += DrawSubmeshes(cl, gpuModel, hiddenWeapons, uniform);
                }
                if (ride is { } drawnRide && !isFallback) draws += DrawMount(cl, entity, drawnRide, uniform, sizeScale * headingRot, pos, faded, isLocalEntity, deltaSeconds);
            }

            // The hold after a change of world ends once every model is built, or at its time limit.
            if (fadeIn && _fadeIn.EndFrame(modelsPending, now))
            {
                GordianLog.Debug(LogCategories.Graphics, $"Entity fade-ins resume with models still being built, {EntityFadeIn.HoldSeconds} s after the view changed worlds (#575).");
            }

            draws += DrawBlurAuras(cl, deltaSeconds);
            DrawCalls = draws;
            VisibleEntities = visible;
            CulledEntities = culled;
        }

        /// <summary>
        /// Draws every submesh of a model with the bound pipeline, except the weapon slots in <paramref name="hiddenWeapons"/>;
        /// returns the draw calls made.
        /// </summary>
        /// <summary>
        /// How dark a routine colour fade to black leaves an actor, as a share of its brightness as drawn (#590 round 1).
        /// Retail's level down (<c>581-retail-level-down.mp4</c>, measured 2026-11-18) leaves the character dark but not black
        /// at the fade's darkest (17.8-18.0 s): the hair at about 0.28 and an arm at 0.43 of their video brightness, while the
        /// fade's data says black (<c>80000000</c>). Round 1 drew it fully black and the maintainer found it too dark. Keeping
        /// only the ambient light (a fixed-function diffuse colour) was tried and left the body at 0.81 offscreen (Bibiki Bay at
        /// noon), far too bright. Estimated; why retail stops there is not known.
        /// </summary>
        public const float ActorColorDarkFloor = 0.3f;

        /// <summary>
        /// Multiplies an actor's colour by a routine colour fade's RGB (#590, op 0x29, <see cref="ActorColorTrack.ColorOf"/>: 1 =
        /// as drawn): its sun, moon and ambient light are scaled per channel and its light cap by the brightest channel. A
        /// channel under 1 darkens only down to <see cref="ActorColorDarkFloor"/> (0 maps to it). The actor shader's colour is
        /// <c>2 x clamp(light, 0, cap) x texel</c> and actors take no zone point lights, so for a grey fade this multiplies the
        /// colour; a tinted fade differs only where the light reaches the cap. Done through the lights so the shader shared
        /// with the terrain is unchanged. The target flash, added after the clamp, is not darkened.
        /// </summary>
        internal static void ApplyActorColor(ref ZoneSceneUniform uniform, Vector3 color)
        {
            if (color == Vector3.One) return;
            static float Channel(float c) => c >= 1f ? c : ActorColorDarkFloor + (1f - ActorColorDarkFloor) * MathF.Max(c, 0f);
            color = new Vector3(Channel(color.X), Channel(color.Y), Channel(color.Z));
            static Vector4 Tint(Vector4 c, Vector3 m) => new(c.X * m.X, c.Y * m.Y, c.Z * m.Z, c.W);
            uniform.SunColor = Tint(uniform.SunColor, color);
            uniform.MoonColor = Tint(uniform.MoonColor, color);
            uniform.AmbientColor = Tint(uniform.AmbientColor, color);
            float brightest = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
            if (uniform.WeatherParams.Z > 0.0f) uniform.WeatherParams.Z *= brightest;
        }

        /// <summary>An actor's scene uniform with its sun, moon and ambient light and its light cap scaled by a mesh piece's multiplier.</summary>
        internal static ZoneSceneUniform ScaledActorLight(in ZoneSceneUniform uniform, float multiplier)
        {
            var scaled = uniform;
            static Vector4 Scale(Vector4 c, float m) => new(c.X * m, c.Y * m, c.Z * m, c.W);
            scaled.SunColor = Scale(uniform.SunColor, multiplier);
            scaled.MoonColor = Scale(uniform.MoonColor, multiplier);
            scaled.AmbientColor = Scale(uniform.AmbientColor, multiplier);
            if (uniform.WeatherParams.Z > 0.0f) scaled.WeatherParams.Z = uniform.WeatherParams.Z * multiplier;
            return scaled;
        }

        private int DrawSubmeshes(CommandList cl, GpuEntityModel gpuModel, int hiddenWeapons, ZoneSceneUniform? lighting = null)
        {
            int draws = 0;
            float currentAmbient = 1.0f;
            // Pooled pieces share their chunks (#736): bind each buffer once per model, not once per piece (Vulkan rebinds
            // an index buffer bound already; D3D11 skips it).
            DeviceBuffer? boundVertices = null, boundIndices = null;
            for (int m = 0; m < gpuModel.Submeshes.Count; m++)
            {
                var submesh = gpuModel.Submeshes[m];
                if (EntityModel.IsWeaponSlotHidden(hiddenWeapons, submesh.WeaponSlot)) continue;
                // The body's own draw (lighting given): each mesh piece scales its light, and the actor light cap, by its
                // authored multiplier (0x8010 +16; avatars 1.0-2.0, most monsters 1.0), so avatars stand out from a dark
                // interior as in retail (#7 round 2, image-15.png). Whether the client scales only the ambient term is not
                // known; ambient alone left Ifrit at under half retail's brightness in Dynamis-Jeuno's palace.
                if (lighting is { } lit && submesh.AmbientMultiplier != currentAmbient)
                {
                    currentAmbient = submesh.AmbientMultiplier;
                    cl.SetGraphicsResourceSet(0, SceneSet(ScaledActorLight(lit, currentAmbient)));
                }
                // The model's own texture of that name, uploaded by its source (never by name: #163).
                var texSet = _textureCache.GetOrCreateResourceSet(submesh.TextureName, gpuModel.Textures);

                cl.SetGraphicsResourceSet(1, texSet);
                if (submesh.VertexBuffer != boundVertices)
                {
                    cl.SetVertexBuffer(0, submesh.VertexBuffer);
                    boundVertices = submesh.VertexBuffer;
                }
                if (submesh.IndexBuffer != boundIndices)
                {
                    cl.SetIndexBuffer(submesh.IndexBuffer, submesh.IndexFormat);
                    boundIndices = submesh.IndexBuffer;
                }
                cl.DrawIndexed(submesh.IndexCount, 1, submesh.IndexStart, submesh.VertexStart, 0);
                draws++;
            }
            return draws;
        }

        /// <summary>
        /// The upload ring this renderer's draws take their uniform and palette slices from. A renderer made on its own
        /// (the lobby preview) owns it: whoever records its draws calls <see cref="FrameUploadRing.BeginFrame"/> before and
        /// submits the command list with <see cref="FrameUploadRing.Submit"/>.
        /// </summary>
        public FrameUploadRing Uploads => _uploads;

        /// <summary>A draw's scene uniform as a slice of the frame's upload ring (#695): the set to bind at slot 0.</summary>
        private ResourceSet SceneSet(in ZoneSceneUniform uniform) => _uploads.PushUniform(_sceneLayout, uniform);

        /// <summary>
        /// The height (yalms above the feet) of a model's overhead point (<see cref="OverheadReference"/>), cached per
        /// model. A skeleton without it falls back to its highest joint over the idle loop plus a clearance (the bind
        /// pose will not do there: flyers hover in their animations, and a Colibri's bind pose tops out at 0.71 yalms
        /// against 2.11-2.29 while idling).
        /// </summary>
        private float CursorHeight(EntityModel model)
        {
            if (_cursorHeightByModel.TryGetValue(model, out var cached)) return cached.Value;

            if (PosedOverheadHeight(model, SkeletonPoseEvaluator.ComputeBindPose(model.Skeleton!)) is { } height)
            {
                _cursorHeightByModel.AddOrUpdate(model, new StrongBox<float>(height));
                return height;
            }

            float top = MathF.Max(0.0f, -IdleMotionOf(model).IdleMin.Y);
            top += TargetAnchorClearance;
            _cursorHeightByModel.AddOrUpdate(model, new StrongBox<float>(top));
            return top;
        }

        /// <summary>
        /// The height (yalms above the feet, at the authored size) of a model's overhead point while it is drawn in
        /// <paramref name="pose"/>: <see cref="CursorHeight"/>, or the point in that pose for a model with no mesh, whose name
        /// and cursor follow the pose in retail (#1475): a Memory Receptacle's reference 2 hangs from the joint its idle lifts, 1.0
        /// in the bind pose and 4.06 idling, and they rise with the orb when it lifts to send out a Stray (Promyvion - Holla,
        /// side by side, 2026-12-20). A model with a body keeps its fixed height (<see cref="_cursorHeightByModel"/>).
        /// </summary>
        private float OverheadHeight(EntityModel model, in SkeletonPoseEvaluator.EvaluatedPose pose) =>
            (model.AnimatedMeshGroups.Count == 0 ? PosedOverheadHeight(model, pose) : null) ?? CursorHeight(model);

        /// <summary>
        /// The height of a model's overhead point (<see cref="OverheadReference"/>) in <paramref name="pose"/>, or null for a
        /// skeleton without one or with it at the feet.
        /// </summary>
        internal static float? PosedOverheadHeight(EntityModel model, in SkeletonPoseEvaluator.EvaluatedPose pose)
        {
            if (model.Skeleton is not { } skeleton || skeleton.References.Count <= OverheadReference) return null;
            // Model space is Y-down (EntityRotMatrix flips it).
            float height = -Skeleton.ResolveJointReference(skeleton, pose.Translations, pose.Rotations, pose.Scales, OverheadReference).Y;
            return height > 0f ? height : null;
        }

        /// <summary>
        /// The head turn and tilt to draw this frame: eased toward the point its event look aims at on the target (the
        /// skeleton reference the speech frame names, #555; the bearing from its own head and the height against it, both
        /// clamped), moved toward a fixed look axis (0x79 sub 2), or back to straight ahead when it looks at nobody.
        /// </summary>
        private Vector2 HeadTurn(WorldEntity entity, Vector3 position, float heading, float deltaSeconds)
        {
            var target = Vector2.Zero;
            _headTurn.TryGetValue(entity.ServerId, out var current);
            var look = entity.EventLook; // the event thread may replace it: read it once
            // MotStopFlag (petrify, terror): the whole motion is frozen, the head with it.
            if (entity.IsMotionStopped && look == null) return current;
            if (look is { Axis: { } axis })
            {
                // A fixed look axis (0x79 sub 2): the head moves toward it at the event's head turn speed.
                var held = HeadLook.AxisStep(current, HeadLook.AxisAngles(axis), entity.EventHeadTurnSpeed, deltaSeconds);
                _headTurn[entity.ServerId] = held;
                return held;
            }
            WorldEntity? other = null;
            if (look != null) _lookTargets.TryGetValue(look.TargetServerId, out other);
            else if (FaceTargetOf(entity) is { } faced) other = faced;
            if (other != null)
            {
                // Where the target is drawn this frame (#713; PoseAt is its own position for the player or an event's actor).
                var otherPosition = other.EventPose?.Position ?? (other.ServerId == LocalPlayerServerId ? other.Position : other.PoseAt(WorldEntity.ClockSeconds).Position);
                bool self = other.ServerId == entity.ServerId;
                // The point looked at (display space): the target's skeleton reference its speech frame names (#555; the
                // server's face target uses the default), else its root. A self-look at a point on its own head is not
                // followed (HeadLook.LookPoint): the head stays ahead.
                var point = LookPoint(other, look?.SpeechFrame ?? HeadLook.DefaultLookReference, self);
                if (point != null || !self)
                {
                    // A point on its own drawn body takes no airborne lift: both ends are on the same drawn model. A target with
                    // no drawn point (not drawn this frame, so its anchor may be stale) is looked at at its placed height.
                    float height = self ? point!.Value.Y : LookHeight(other, otherPosition, point?.Y);
                    var aim = point is { } p ? p with { Y = height } : new Vector3(-otherPosition.X, height, otherPosition.Z);
                    var ownHead = HeadPoint(entity.ServerId);
                    // A face target within 90 degrees of the body's heading holds the head at the turn limit (#1020), an event
                    // look one within the limit itself (#402); one further round is not followed and the head eases back to
                    // straight ahead. Without its own drawn head yet, the entity turns from its root and does not tilt.
                    float followRange = look != null ? HeadLook.EventFollowRange : HeadLook.FaceTargetFollowRange;
                    if (HeadLook.TryLookAngles(heading, ownHead ?? new Vector3(-position.X, -position.Y, position.Z), aim, followRange, out var angles))
                        target = ownHead != null ? angles : new Vector2(angles.X, 0f);
                }
            }
            var next = new Vector2(HeadLook.Ease(current.X, target.X, deltaSeconds), HeadLook.Ease(current.Y, target.Y, deltaSeconds));
            if (target == Vector2.Zero && MathF.Abs(next.X) < 1e-3f && MathF.Abs(next.Y) < 1e-3f) _headTurn.Remove(entity.ServerId);
            else _headTurn[entity.ServerId] = next;
            return next;
        }

        /// <summary>
        /// The entity the server has this one's head turn toward (0x00D / 0x00E <c>facetarget</c>, XiPackets: "the client uses
        /// this value to turn the entity's head towards the target"), or null: none, itself, not in the zone, or not while the
        /// entity takes part in a running event (the event's own look rules then) or is dead. The local player's is its own
        /// main target (#1020: retail turns its own player's head too). The turn and tilt use the event look's limits and ease
        /// (<see cref="HeadLook"/>), but a face target is followed up to <see cref="HeadLook.FaceTargetFollowRange"/> (90 degrees)
        /// instead of <see cref="HeadLook.EventFollowRange"/>.
        /// </summary>
        private WorldEntity? FaceTargetOf(WorldEntity entity)
        {
            ushort index = entity.FaceTargetIndex;
            if (index == 0 || index == entity.TargetIndex || entity.IsInEvent || entity.IsDeadBattleEntity || entity.IsKnockedOutPlayer) return null;
            if (!_lookTargetsByIndex.TryGetValue(index, out var faced) || !faced.IsSpawned || !faced.IsDrawn) return null;
            return faced;
        }

        /// <summary>
        /// The height to look at on a target (display space, Y up): the drawn point looked at (<paramref name="drawn"/>, its
        /// look reference or head) where the event placed it. Entities are drawn on the floor below their event place, so
        /// the point's height above the drawn root is added to the placed height: Port Jeuno event 324 has the player look
        /// at the marker 0x010F608F (model 52), placed 50 yalms up for the flash in the sky, and looking at its drawn head on
        /// the floor kept the player's head level (in-game test, 2026-10-02). Only a place well above the drawn root counts
        /// (<see cref="AirborneLookLift"/>): the scripts place standing actors at heights that need not be the floor's (0
        /// throughout that scene), and the drawn point is right for them. A target with no drawn point is looked at at its
        /// placed height.
        /// </summary>
        private float LookHeight(WorldEntity target, Vector3 position, float? drawn)
        {
            float placed = -position.Y;
            if (drawn is not float height) return placed;
            if (target.EventPose == null || !_actorAnchors.TryGetValue(target.ServerId, out var anchor)) return height;
            float lift = placed - anchor.ModelToWorld.Translation.Y;
            return lift > AirborneLookLift ? height + lift : height;
        }

        /// <summary>How far above its drawn root a target's event place must be for a look to aim at the place (yalms).</summary>
        private const float AirborneLookLift = 2f;

        /// <summary>
        /// Where an entity's head joint was last drawn (display space, Y up), or null before its first pose or for a skeleton
        /// without a head reference.
        /// </summary>
        private Vector3? HeadPoint(uint serverId)
        {
            if (!_actorAnchors.TryGetValue(serverId, out var anchor) || anchor.Skeleton is not { } skeleton) return null;
            int head = HeadLook.HeadJoint(skeleton);
            if (head < 0 || head >= anchor.Pose.Translations.Length) return null;
            return Vector3.Transform(anchor.Pose.Translations[head], anchor.ModelToWorld);
        }

        /// <summary>
        /// The point (display space) a look with speech frame <paramref name="speechFrame"/> aims at on
        /// <paramref name="target"/>, in its last drawn pose (<see cref="HeadLook.LookPoint"/>, #555); its head joint for a
        /// skeleton with neither that reference nor the default one. Null when the target is not drawn (its anchor may be
        /// stale: an actor the event hid and moved), before its first pose, or for a self-look (<paramref name="self"/>) at
        /// a point on its own head.
        /// </summary>
        private Vector3? LookPoint(WorldEntity target, int speechFrame, bool self)
        {
            if (!Draws(target) || !_actorAnchors.TryGetValue(target.ServerId, out var anchor) || anchor.Skeleton is not { } skeleton) return null;
            if (HeadLook.LookPoint(skeleton, anchor.Pose, speechFrame, self) is { } point) return Vector3.Transform(point, anchor.ModelToWorld);
            int head = HeadLook.HeadJoint(skeleton);
            if (self || head < 0 || head >= anchor.Pose.Translations.Length) return null;
            return Vector3.Transform(anchor.Pose.Translations[head], anchor.ModelToWorld);
        }

        /// <summary>
        /// The entity's face this frame: the mouth moves once for each line it speaks (<see cref="WorldEntity.SpokenLines"/>),
        /// and it blinks unless dead or a running event turned its blink off (0x81). Null for a model without face clips (monsters).
        /// </summary>
        private FaceMotion? Face(WorldEntity entity, EntityModel model, AnimationCategory category, float deltaSeconds)
        {
            if (!model.Animations.ContainsKey(FaceMotion.MouthClip) && !model.Animations.ContainsKey(FaceMotion.BlinkClip)) return null;
            if (!_faces.TryGetValue(entity.ServerId, out var face))
            {
                face = new FaceMotion();
                _faces[entity.ServerId] = face;
            }
            bool canBlink = category != AnimationCategory.Death && (entity.EventRenderFlags & EventRenderFlags.NoBlink) == 0;
            face.Advance(deltaSeconds, entity.SpokenLines, canBlink, model, entity.LineFlaps, entity.SpeechStops);
            return face;
        }

        /// <summary>
        /// Moves an entity's motion on while it is off screen, without posing or drawing it: its routine clock is what its
        /// action sounds and effects follow, so a monster swinging from behind the camera or a caster at the side was silent
        /// until it came into view (#875: retail plays them from every direction, LSB West Sarutabaruta, 2026-12-08). The same
        /// claim of the frame's time, state and freeze rule as the drawn path, which takes over where this leaves off.
        /// </summary>
        internal static void AdvanceOffScreen(WorldEntity entity, EntityModel? entityModel, bool mounted, in MountFrame mountFrame,
            ResourceManager? resourceManager, uint localPlayerServerId, bool isLocalPlayerEngaged, bool isLocalPlayerKnockoutHeld,
            float deltaSeconds)
        {
            if (entityModel?.Skeleton is not { Count: > 0 }) return;
            EntityModel skinnedModel = mounted ? RiderOrSelf(entity, mountFrame, entityModel, resourceManager) : entityModel;
            float frameSeconds = entity.Animation.ClaimFrameTime(deltaSeconds);
            bool isLocalPlayer = entity.ServerId == localPlayerServerId;
            bool engaged = isLocalPlayer ? isLocalPlayerEngaged : (entity.ClaimServerId != 0 || entity.AnimationState == 1);
            StepMotion(entity, frameSeconds, AnimationStateClassifier.Classify(entity, engaged, isLocalPlayer, knockoutHeld: isLocalPlayerKnockoutHeld), skinnedModel);
            // A rider's steps follow its mount's gait (#1250).
            if (mountFrame.Mount.IsMounted && resourceManager != null && resourceManager.TryLoadMountModel(mountFrame.Mount, out var mount) && mount != null)
            {
                StepMountMotion(entity, mountFrame, mount, engaged, isLocalPlayer, frameSeconds);
            }
        }

        /// <summary>
        /// Advances an entity's motion by <paramref name="frameSeconds"/>, on screen or off (<see cref="AdvanceOffScreen"/>).
        /// MotStopFlag (petrify, terror): the motion scheduler is paused, so the pose freezes where it is (XiPackets 0x000D /
        /// 0x000E flags3_t); an entity with nothing playing yet still starts its motion, and an event actor plays its event
        /// gestures through it (#583). Frozen, it still takes its hits, so their sounds play (#328, D29: the Macro Test
        /// dummies). Returns whether the motion advanced.
        /// </summary>
        private static bool StepMotion(WorldEntity entity, float frameSeconds, AnimationCategory category, EntityModel skinnedModel)
        {
            if (!entity.IsMotionFrozen || entity.Animation.CurrentClip == null)
            {
                entity.Animation.Advance(frameSeconds, category, entity.AnimationSub, skinnedModel);
                return true;
            }

            entity.Animation.TakeReactionsWhileStopped();
            return false;
        }

        /// <summary>Logs a state-driven model's clip change at Info, with what drove it (#582 round 2).</summary>
        private void LogStateDrivenClip(WorldEntity entity, AnimationCategory category)
        {
            string clip = entity.Animation.CurrentClip?.Name ?? "-";
            if (_stateDrivenClips.TryGetValue(entity.ServerId, out var last) && last == clip) return;
            _stateDrivenClips[entity.ServerId] = clip;
            GordianLog.Info(LogCategories.Entity, $"State-driven 0x{entity.ServerId:X8} ({entity.Name}) clip {last ?? "-"} -> {clip}: " +
                $"sub {entity.AnimationSub}, stance {entity.Animation.CurrentStance}, category {category}, in event {entity.IsInEvent}, state {entity.AnimationState}.");
        }

        /// <summary>
        /// Poses a skeleton and writes its joint palette (vec4 uRot[N], uTrans[N], uScale[N]) to the frame's upload ring;
        /// returns the set to bind at slot 2.
        /// </summary>
        /// <remarks>
        /// The pose is evaluated into <paramref name="poses"/>, the character's own buffers (#724), so it stays valid (and is
        /// kept in <see cref="ActorAnchors"/>) until the character is posed again next frame. Every reader of an anchor's pose
        /// (head look, look points, actor and weapon effects, foot effects, blur auras) runs on the render thread.
        /// </remarks>
        private ResourceSet UpdateJointPalette(EntityModel model, int jointLimit, EntityAnimationState animState, IReadOnlyDictionary<int, int>? parentOverrides,
            Vector2 headTurn, FaceMotion? face, AnimationPoseBuffers poses, out SkeletonPoseEvaluator.EvaluatedPose pose)
        {
            var skeleton = model.Skeleton!;
            pose = animState.EvaluatePose(skeleton, parentOverrides, poses);
            // The talking mouth and the blink move the face joints, then an event's head look (0x1E / 0x4A / 0x79) turns
            // the head joint and what hangs from it.
            face?.Apply(model, pose);
            HeadLook.Apply(skeleton, pose, HeadLook.HeadJoint(skeleton), headTurn.X, headTurn.Y);

            if (pose.Rotations.Length > ZoneShaders.MaxPaletteJoints && !_loggedPaletteOverflow)
            {
                GordianLog.Warn(LogCategories.Gfx, $"Skeleton has {pose.Rotations.Length} joints, exceeding MaxPaletteJoints ({ZoneShaders.MaxPaletteJoints}); clamping.");
                _loggedPaletteOverflow = true;
            }

            // Posed straight into the frame's slice (#754): no scratch copy, and only the joints the model's pieces read.
            var set = _uploads.ReserveUniform(_jointPaletteLayout, JointPaletteBytes, out var destination);
            WriteJointPalette(MemoryMarshal.Cast<byte, Vector4>(destination), pose, jointLimit);
            return set;
        }

        /// <summary>The joint palette block's size: vec4 uRot[N], uTrans[N], uScale[N] with N = <see cref="ZoneShaders.MaxPaletteJoints"/>.</summary>
        internal const uint JointPaletteBytes = ZoneShaders.MaxPaletteJoints * 3 * 16;

        /// <summary>
        /// Writes a pose into a joint palette block (vec4 uRot[N], uTrans[N], uScale[N]) for joints 0 to
        /// <paramref name="jointLimit"/> - 1, the joints the model's vertices read (<see cref="GpuEntityModel.JointLimit"/>);
        /// a joint the skeleton lacks is the identity. The rest of the block is left as it is (#754): the ring reuses its
        /// memory, so it holds an earlier frame's data, which no vertex of this model reads.
        /// </summary>
        internal static void WriteJointPalette(Span<Vector4> palette, SkeletonPoseEvaluator.EvaluatedPose pose, int jointLimit)
        {
            const int n = ZoneShaders.MaxPaletteJoints;
            var rotations = palette[..n];
            var translations = palette.Slice(n, n);
            var scales = palette.Slice(n * 2, n);
            int limit = Math.Clamp(jointLimit, 0, n);
            int posed = Math.Min(limit, pose.Rotations.Length);
            var poseRotations = pose.Rotations;
            var poseTranslations = pose.Translations;
            var poseScales = pose.Scales;
            for (int i = 0; i < posed; i++)
            {
                var r = poseRotations[i];
                rotations[i] = new Vector4(r.X, r.Y, r.Z, r.W);
                translations[i] = new Vector4(poseTranslations[i], 0f);
                scales[i] = i < poseScales.Length ? new Vector4(poseScales[i], 1f) : Vector4.One;
            }
            for (int i = posed; i < limit; i++)
            {
                rotations[i] = new Vector4(0f, 0f, 0f, 1f);
                translations[i] = Vector4.Zero;
                scales[i] = Vector4.One;
            }
        }

        /// <summary>
        /// Resolves the appropriate animation clip for an entity based on its locomotion/activity category
        /// and optional sub-animation stance via NpcStanceResolver.
        /// Protocol specification referenced from LandSandBoat (https://github.com/LandSandBoat/server) and xi-model-viewer.
        /// </summary>
        internal static AnimationClip? ResolveClip(EntityModel model, AnimationCategory category, byte animationSub = 0)
        {
            byte stance = NpcStanceResolver.ResolveEffectiveStance(model, animationSub);
            return NpcStanceResolver.ResolveTargetClip(model, category, stance);
        }

        private static AnimationClip? TryGetClip(IReadOnlyDictionary<string, AnimationClip> anims, params string[] candidateNames)
        {
            foreach (var name in candidateNames)
            {
                if (anims.TryGetValue(name, out var clip))
                {
                    return clip;
                }
            }
            return null;
        }

        private GpuEntityModel GetOrUploadGpuModel(EntityModel model)
        {
            if (_gpuModelCache.TryGetValue(model, out var cached))
            {
                cached.LastUsed = Stopwatch.GetTimestamp();
                return cached;
            }

            var gpuModel = new GpuEntityModel
            {
                MinBounds = model.MinBounds,
                MaxBounds = model.MaxBounds,
                Textures = model.Textures,
                IsSkinned = true
            };

            for (int i = 0; i < model.AnimatedMeshGroups.Count; i++)
            {
                var mg = model.AnimatedMeshGroups[i];
                if (mg.Vertices.Length == 0 || mg.Indices.Length == 0) continue;
                // One GPU copy per piece, shared by every model that draws it (#573: a gear part worn by many characters,
                // a rider and the character it sits on).
                if (!_shared.EntityMeshes.TryGetValue(mg, out var submesh))
                {
                    submesh = UploadSubmesh(mg);
                    _shared.EntityMeshes[mg] = submesh;
                }
                gpuModel.Submeshes.Add(submesh);
                gpuModel.JointLimit = Math.Max(gpuModel.JointLimit, submesh.JointLimit);
            }

            _gpuModelCache[model] = gpuModel;
            return gpuModel;
        }

        /// <summary>
        /// Uploads one mesh piece: its skinned vertices and its indices, into the shared chunks (<see cref="EntityMeshPool"/>,
        /// #736), or into buffers of its own when it needs 32-bit indices.
        /// </summary>
        private GpuSubmesh UploadSubmesh(AnimatedMeshGroup mg)
        {
            var factory = _gd.ResourceFactory;
            var gpuVerts = new SkinnedGpuVertex[mg.Vertices.Length];
            for (int v = 0; v < mg.Vertices.Length; v++)
            {
                var sv = mg.Vertices[v];
                gpuVerts[v] = new SkinnedGpuVertex
                {
                    Position0 = sv.Position0,
                    Position1 = sv.Position1,
                    Normal0 = sv.Normal0,
                    Normal1 = sv.Normal1,
                    Weight0 = sv.Weight0,
                    Weight1 = sv.Weight1,
                    Joint0 = sv.Joint0,
                    Joint1 = sv.Joint1,
                    TexCoord = sv.TexCoord,
                    ColorRgba = sv.ColorRgba
                };
            }

            if (mg.Vertices.Length <= ushort.MaxValue + 1)
            {
                // 16-bit indices go in the shared chunks (#736), drawn with the piece's first index and base vertex.
                var ushortIndices = new ushort[mg.Indices.Length];
                for (int k = 0; k < mg.Indices.Length; k++) ushortIndices[k] = (ushort)mg.Indices[k];
                var slot = _shared.EntityMeshPool.Add(gpuVerts, ushortIndices);
                return new GpuSubmesh
                {
                    TextureName = mg.TextureName,
                    VertexBuffer = slot.VertexBuffer,
                    IndexBuffer = slot.IndexBuffer,
                    IndexCount = (uint)mg.Indices.Length,
                    IndexStart = slot.IndexStart,
                    VertexStart = slot.VertexStart,
                    Pool = _shared.EntityMeshPool,
                    Slot = slot,
                    IndexFormat = IndexFormat.UInt16,
                    WeaponSlot = mg.WeaponSlot,
                    AmbientMultiplier = mg.AmbientMultiplier
                };
            }

            var vb = factory.CreateBuffer(new BufferDescription(
                (uint)(gpuVerts.Length * Marshal.SizeOf<SkinnedGpuVertex>()),
                BufferUsage.VertexBuffer));
            _gd.UpdateBuffer(vb, 0, gpuVerts);

            var uintIndices = new uint[mg.Indices.Length];
            for (int k = 0; k < mg.Indices.Length; k++) uintIndices[k] = (uint)mg.Indices[k];
            var ib = factory.CreateBuffer(new BufferDescription((uint)(uintIndices.Length * sizeof(uint)), BufferUsage.IndexBuffer));
            _gd.UpdateBuffer(ib, 0, uintIndices);

            return new GpuSubmesh
            {
                TextureName = mg.TextureName,
                VertexBuffer = vb,
                IndexBuffer = ib,
                IndexCount = (uint)mg.Indices.Length,
                IndexFormat = IndexFormat.UInt32,
                WeaponSlot = mg.WeaponSlot,
                AmbientMultiplier = mg.AmbientMultiplier,
                JointLimit = JointLimitOf(mg.Vertices)
            };
        }

        /// <summary>
        /// One past the highest palette joint the skinning shaders read for <paramref name="vertices"/> (#754): each vertex
        /// reads its first joint, and its second when it has one (a negative second joint means none), each clamped to the
        /// palette as the shaders clamp it.
        /// </summary>
        internal static int JointLimitOf(ReadOnlySpan<AnimatedMeshVertex> vertices)
        {
            int highest = -1;
            foreach (ref readonly var v in vertices)
            {
                int j0 = (int)v.Joint0;
                if (j0 > highest) highest = j0;
                int j1 = (int)v.Joint1;
                if (j1 > highest) highest = j1;
            }
            // The shaders clamp to [0, N - 1]: a negative first joint reads joint 0.
            return Math.Clamp(highest + 1, 1, ZoneShaders.MaxPaletteJoints);
        }

        /// <summary>
        /// Whether an entity whose model has no mesh to draw is drawn by its model's effects, if at all, rather than by the
        /// stand-in for a model that failed to load (<see cref="IsMeshlessByDesign"/>).
        /// </summary>
        private static bool IsDrawnByEffectsAlone(WorldEntity entity, EntityModel? model, ResourceManager? resourceManager) =>
            model != null && IsMeshlessByDesign(model, resourceManager?.GetActorEffects(entity.DrawnAppearance.ModelId) != null);

        /// <summary>
        /// Whether a loaded model has no mesh because its data has none (#1475): a fixed model with a skeleton, or with effects
        /// (<paramref name="hasEffects"/>). Promyvion's Memory Receptacles (1102-1105) and Al'Taieu's Quasilumin (1045) are a
        /// skeleton with an empty mesh section and effect generators. Such an entity is posed as any other, so its effects sit
        /// on its joints (the receptacle's orb is on reference 43, above its feet) and it keeps its name plate and cursor. A
        /// character always has a body, and a fixed model with neither a skeleton nor effects could not be read: those are
        /// load failures.
        /// </summary>
        internal static bool IsMeshlessByDesign(EntityModel model, bool hasEffects) =>
            !model.IsCharacter && model.AnimatedMeshGroups.Count == 0 && (model.Skeleton is { Count: > 0 } || hasEffects);

        private static bool HasOwnModelReference(WorldEntity entity)
        {
            if (entity.Type is EntityType.Door or EntityType.Elevator or EntityType.Ship) return false;
            var appearance = entity.DrawnAppearance;
            if (appearance.ModelId != 0)
            {
                // An unregistered model id (3193-3499) draws nothing, not a placeholder.
                return Gordian.Core.Resources.Tables.CharacterEquipmentResolver.GetMonsterFileId(appearance.ModelId)
                    != Gordian.Core.Resources.Tables.CharacterEquipmentResolver.NoModelFileId;
            }
            return appearance.GrapIdTable is { Length: > 0 };
        }

        private void BuildFallbackProxies()
        {
            _fallbackPlayerProxy = CreateStylizedProxy(0xFFE08020);  // Cyan/Blue
            _fallbackNpcProxy = CreateStylizedProxy(0xFF20C0E0);     // Amber/Gold
            _fallbackMonsterProxy = CreateStylizedProxy(0xFF2020E0); // Crimson/Red
        }

        private GpuEntityModel CreateStylizedProxy(uint colorRgba)
        {
            var factory = _gd.ResourceFactory;
            var verts = new List<MeshVertex>();
            var indices = new List<ushort>();

            // Humanoid stylized mannequin marker:
            // 1. Torso/Body (prism from Y=0.0 to Y=1.4)
            // 2. Head (box from Y=1.4 to Y=1.8)
            const float halfW = 0.28f;
            const float halfD = 0.20f;
            const float hBody = 1.40f;
            const float hHead = 1.80f;

            void AddQuad(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 v3, Vector3 norm, uint? quadColor = null)
            {
                uint col = quadColor ?? colorRgba;
                ushort baseIdx = (ushort)verts.Count;
                verts.Add(new MeshVertex(v0, norm, new Vector2(0, 0), col));
                verts.Add(new MeshVertex(v1, norm, new Vector2(1, 0), col));
                verts.Add(new MeshVertex(v2, norm, new Vector2(1, 1), col));
                verts.Add(new MeshVertex(v3, norm, new Vector2(0, 1), col));

                indices.Add(baseIdx);
                indices.Add((ushort)(baseIdx + 1));
                indices.Add((ushort)(baseIdx + 2));

                indices.Add(baseIdx);
                indices.Add((ushort)(baseIdx + 2));
                indices.Add((ushort)(baseIdx + 3));
            }

            // Torso
            var b0 = new Vector3(-halfW, 0, -halfD);
            var b1 = new Vector3(halfW, 0, -halfD);
            var b2 = new Vector3(halfW, 0, halfD);
            var b3 = new Vector3(-halfW, 0, halfD);

            var t0 = new Vector3(-halfW, hBody, -halfD);
            var t1 = new Vector3(halfW, hBody, -halfD);
            var t2 = new Vector3(halfW, hBody, halfD);
            var t3 = new Vector3(-halfW, hBody, halfD);

            AddQuad(t0, t1, b1, b0, -Vector3.UnitZ); // Front
            AddQuad(t1, t2, b2, b1, Vector3.UnitX);  // Right
            AddQuad(t2, t3, b3, b2, Vector3.UnitZ);  // Back
            AddQuad(t3, t0, b0, b3, -Vector3.UnitX); // Left
            AddQuad(t0, t3, t2, t1, Vector3.UnitY);  // Top

            // Head (accent visor)
            const float headW = 0.16f;
            var hB0 = new Vector3(-headW, hBody, -headW);
            var hB1 = new Vector3(headW, hBody, -headW);
            var hB2 = new Vector3(headW, hBody, headW);
            var hB3 = new Vector3(-headW, hBody, headW);

            var hT0 = new Vector3(-headW, hHead, -headW);
            var hT1 = new Vector3(headW, hHead, -headW);
            var hT2 = new Vector3(headW, hHead, headW);
            var hT3 = new Vector3(-headW, hHead, headW);

            uint visorColor = 0xFFFFFFFF; // White visor
            AddQuad(hT0, hT1, hB1, hB0, -Vector3.UnitZ, visorColor); // Face
            AddQuad(hT1, hT2, hB2, hB1, Vector3.UnitX);
            AddQuad(hT2, hT3, hB3, hB2, Vector3.UnitZ);
            AddQuad(hT3, hT0, hB0, hB3, -Vector3.UnitX);
            AddQuad(hT0, hT3, hT2, hT1, Vector3.UnitY);

            var vb = factory.CreateBuffer(new BufferDescription((uint)(verts.Count * 36), BufferUsage.VertexBuffer));
            _gd.UpdateBuffer(vb, 0, verts.ToArray());

            var ib = factory.CreateBuffer(new BufferDescription((uint)(indices.Count * sizeof(ushort)), BufferUsage.IndexBuffer));
            _gd.UpdateBuffer(ib, 0, indices.ToArray());

            var model = new GpuEntityModel
            {
                MinBounds = new Vector3(-halfW, 0, -halfD),
                MaxBounds = new Vector3(halfW, hHead, halfD),
                IsSkinned = false,
                OwnsSubmeshes = true
            };
            model.Submeshes.Add(new GpuSubmesh
            {
                TextureName = string.Empty,
                VertexBuffer = vb,
                IndexBuffer = ib,
                IndexCount = (uint)indices.Count
            });

            return model;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _jointPaletteByEntity.Clear();

            _fallbackPlayerProxy?.Dispose();
            _fallbackNpcProxy?.Dispose();
            _fallbackMonsterProxy?.Dispose();

            if (_ownsUploads) _uploads.Dispose();
            _pipeline?.Dispose();
            foreach (var shader in _ownedShaders) shader.Dispose();
            _ownedShaders.Clear();
            _skinnedPipeline?.Dispose();
            _depthPipeline?.Dispose();
            _skinnedDepthPipeline?.Dispose();
            _fadePipeline?.Dispose();
            _skinnedFadePipeline?.Dispose();
            DisposeBlurAura();
            DisposeShadows();
            // GPU models, textures and layouts are the shared resources'.
            if (_ownsShared) _shared.Dispose();
        }
    }
}

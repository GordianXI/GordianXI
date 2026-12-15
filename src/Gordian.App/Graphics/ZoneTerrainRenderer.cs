// src/Gordian.App/Graphics/ZoneTerrainRenderer.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Core.World.Collision;
using NeoVeldrid;
using NeoVeldrid.SPIRV;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Hardware-accelerated 3D zone terrain and world geometry renderer.
    /// Manages GPU vertex/index buffer streaming, frustum culling, directional sun/moon lighting,
    /// and authentic FFXI distance fog.
    /// Clean-room implementation referencing FFXI rendering pipeline conventions.
    /// </summary>
    public sealed partial class ZoneTerrainRenderer : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly System.Collections.Generic.List<Shader> _ownedShaders = new();
        // Layouts, light table, texture cache and resident zones shared by every window on the device (#300, #322).
        private readonly GpuSharedResources _shared;
        private readonly bool _ownsShared;
        private readonly OutputDescription _outputs;
        // Every per-draw and per-frame uniform, palette and transient vertex / index slice of this window's frames (#695).
        private FrameUploadRing _uploads = null!;
        private ResourceLayout _sceneLayout = null!;
        private ResourceLayout _textureLayout = null!;
        // The zone's scene uniform for the frame being drawn (a slice of _uploads).
        private ResourceSet _frameSceneSet = null!;

        // The resident zone on screen (its GPU buffers are shared, #322) and this renderer's simulation state per resident
        // zone shown (emitters, routines, doors, sub-environment uniforms), kept so a switch back resumes it.
        private ResidentZone? _resident;
        private ZoneRuntime? _runtime;
        private readonly Dictionary<ResidentZone, ZoneRuntime> _runtimes = new(ReferenceEqualityComparer.Instance);

        // Moving platform (elevator) parts, drawn at their platform's live height (the resident zone's list).
        private List<GpuSubmesh> _platformSubmeshes = new();
        private readonly Dictionary<string, ZoneSceneUniform> _subEnvironmentUniforms = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ActorLighting> _subEnvironmentActorLights = new(StringComparer.OrdinalIgnoreCase);
        // Sub-environment of the floor under each lit zone effect, null outdoors (see EffectSceneUniform).
        private readonly Dictionary<WeatherSkyLayer, string?> _effectEnvironments = new();
        private PlatformHeight[] _platformHeights = Array.Empty<PlatformHeight>();

        // Door leaves, drawn at their door's live pose (the resident zone's list).
        private List<GpuSubmesh> _doorSubmeshes = new();
        private List<GpuSubmesh> _vesselSubmeshes = new();

        /// <summary>
        /// A voyage zone's scenery transform this frame (#403, <see cref="VoyageSchedule"/>): the scenery moves past the vessel,
        /// which stays in the passengers' frame. Identity in every other zone.
        /// </summary>
        private Matrix4x4 _sceneryTransform = Matrix4x4.Identity;
        /// <summary>The sky's turn this frame (<see cref="ZoneEnvironmentSettings.SkyTurn"/>, #936).</summary>
        private Matrix4x4 _skyTurn = Matrix4x4.Identity;
        private readonly BoundingFrustum _sceneryFrustum = new();
        private BoundingFrustum? _cameraFrustum;

        /// <summary>
        /// Pins a voyage zone's clock (Earth seconds since the Vana'diel epoch) instead of the session's server clock: offscreen
        /// renders and tests of a given moment of the voyage. Null uses the clock.
        /// </summary>
        public double? VoyageClockOverride { get; set; }

        /// <summary>Pins a voyage zone's Route, progress and direction (offscreen comparisons with retail); null uses the timetable.</summary>
        public (string Route, float Progress, bool Reversed)? VoyagePositionOverride { get; set; }
        private DoorAnimator? _doorAnimator;

        /// <summary>
        /// The displayed session's world, whose elevator entities drive the zone's moving platforms.
        /// </summary>
        public WorldState? World { get; set; }

        /// <summary>The Vana'diel day of the week now on the displayed session's clock (the local clock without one).</summary>
        private int CurrentDayOfWeek()
        {
            DateTime now = DateTime.UtcNow;
            return World?.Clock.GetDayOfWeekIndex(now) ?? VanaTime.GetDayOfWeekIndex(now);
        }

        /// <summary>The 12-step moon phase index now on the displayed session's clock (the local clock without one).</summary>
        private int CurrentMoonPhaseIndex()
        {
            DateTime now = DateTime.UtcNow;
            return World?.Clock.GetMoonPhaseIndex(now) ?? VanaTime.GetMoonPhaseIndex(now);
        }

        /// <summary>The moving platform the displayed session's player is riding (empty when none): an event pose keeps it on it.</summary>
        public string LocalPlayerRidingPlatformId { get; set; } = string.Empty;

        /// <summary>The local player's heading to draw this frame, tick-smoothed with its position (#547); null: its own.</summary>
        public float? LocalPlayerDisplayHeading { get; set; }

        /// <summary>
        /// The running event's presentation (<see cref="Gordian.Engine.Events.EventPresentation"/>), whose scene effect log
        /// the renderer plays: the particle generators of cutscene scene routines (#192). Null without a session.
        /// </summary>
        public Gordian.Engine.Events.EventPresentation? EventPresentation { get; set; }

        // Sub-environment lighting (indoor areas such as Metalworks' ev01/ev02): one scene uniform and set per id.
        private Dictionary<string, SubEnvironmentScene> _subEnvironmentScenes =
            new(StringComparer.OrdinalIgnoreCase);
        private Pipeline _pipeline = null!;
        private Pipeline _terrainBlendPipeline = null!;
        private Pipeline _cutoutPipeline = null!;
        private Pipeline _blendPipeline = null!;

        // Back-face-culled variants of the terrain pipelines, for zone meshes without the double-sided flag.
        private readonly Dictionary<Pipeline, Pipeline> _culledPipelines = new();

        // The swaying variant of each zone mesh pipeline and its culled copy (#606), and the set of those variants.
        private readonly Dictionary<Pipeline, Pipeline> _windPipelines = new();
        private readonly HashSet<Pipeline> _windPipelineSet = new();

        // Zero wind offsets for the still submeshes drawn with the swaying pipelines (#606 round 1): one per vertex a
        // 16-bit index can reach.
        private DeviceBuffer _zeroWindBuffer = null!;
        private const int ZeroWindVertices = 65536;

        /// <summary>
        /// Whether pass 1 draws the visible small still submeshes of a vertex chunk that share a pipeline, texture and light
        /// set in one call (#606 round 2, <see cref="BatchVertexPool"/>). On by default; off draws each on its own, as
        /// before. The picture is the same either way: only opaque and alpha-tested meshes of placements without a blended
        /// decal batch, and they write depth, so their order against the rest of pass 1 does not show.
        /// </summary>
        public bool EnableStaticBatching { get; set; } = true;

        // Pass 1's batches waiting to be drawn (FlushBatches), by state; reused every frame.
        private readonly Dictionary<(Pipeline Pipeline, ResourceSet SceneSet, string Texture, ResourceSet? Lights, DeviceBuffer Chunk), int> _batchIndex = new();
        private readonly List<PendingBatch> _batches = new();
        private int _batchCount;
        private ushort[] _batchIndexScratch = new ushort[1 << 16];

        private sealed class PendingBatch
        {
            public Pipeline Pipeline = null!;
            public ResourceSet SceneSet = null!;
            public readonly List<GpuSubmesh> Members = new();
            public uint IndexCount;
            // The static key the batch was found by (#735), or -1 when found by its state.
            public int StaticKey = -1;
        }

        /// <summary>
        /// Whether zone meshes with wind offsets (trees, grass, webs) sway (#606). On by default, as in retail; off draws
        /// them at their authored pose.
        /// </summary>
        public bool EnableWindSway { get; set; } = true;

        /// <summary>
        /// Winding of a zone triangle's front face on screen. Retail zone meshes (Section 0x2E) wind their triangles so
        /// the stored normal points opposite (b - a) x (c - a) (99.4% of culled triangles in Bibiki Bay and Southern
        /// San d'Oria once mirrored placements are corrected).
        /// </summary>
        public static FrontFace ZoneFrontFace { get; set; } = FrontFace.Clockwise;

        /// <summary>
        /// Draw every zone mesh double-sided (the old behaviour) instead of culling back faces of meshes whose 0x2E
        /// flags lack 0x2000 (double-sided), as the client does. Set each frame from
        /// <see cref="ViewportRenderSettings.ZoneBackFaceCulling"/> (Settings, Ctrl+Shift+F9; #45).
        /// </summary>
        public bool DisableZoneBackFaceCulling { get; set; }
        private Pipeline _waterPipeline = null!;
        private Pipeline _weatherSkyPipeline = null!;
        private Pipeline _weatherSkyAdditivePipeline = null!;
        private Pipeline _weatherSkyReverseSubtractPipeline = null!;
        // World-space zone effects: [straight alpha, additive, reverse subtract] x [no depth write, depth write]
        private readonly Pipeline[,] _effectPipelines = new Pipeline[5, 2];

        /// <summary>
        /// <see cref="_effectPipelines"/> with back faces culled, indexed [blend, depth write, front face]: front face 0 is
        /// <see cref="ZoneFrontFace"/>, 1 the other winding (a mirrored generator).
        /// </summary>
        private readonly Pipeline[,,] _culledEffectPipelines = new Pipeline[5, 2, 2];
        private Pipeline _lensFlarePipeline = null!;

        // Heat haze (#603) and shifted copies (#882): the Distortion quads queued this frame, the pipeline that draws them over
        // a copy of the scene, and whether last frame had any (which draws this frame offscreen, where the scene can be copied).
        private Pipeline _distortionPipeline = null!;
        private readonly List<PendingDistortion> _pendingDistortions = new();
        private Texture? _distortionSceneCopy;
        private ResourceSet? _distortionSceneSet;
        private bool _drewDistortion;
        private uint _renderHeight = 1;

        /// <summary>
        /// A heat-haze quad whose warp, or a shifted copy (#882) whose move, would shift the scene by less than this many
        /// pixels is not drawn (#603 round 1): a waterfall's haze far across the zone changes nothing visible, but drawing it
        /// would take the frame offscreen.
        /// </summary>
        public const float MinHazePixels = 0.5f;

        /// <summary>
        /// The share of a shifted copy's move (#882) along each screen axis: retail moves Utsusemi's images diagonally up
        /// and to the right in every view (from the caster's left, right and behind), whatever the quad's rotation, so the
        /// move is 45 degrees on screen. PROVISIONAL: from the 2026-12-07 captures on #882.
        /// </summary>
        public const float ShiftedCopyAxisShare = 0.70710678f;

        /// <summary>Whether distortions are drawn: heat haze (#603) and shifted copies (#882). On by default, as in retail.</summary>
        public bool EnableDistortions { get; set; } = true;

        /// <summary>Distortion quads drawn last frame: heat haze (#603) and shifted copies (#882).</summary>
        public int DistortionDraws { get; private set; }
        private readonly List<(GpuWeatherSkySubmesh Mesh, ZoneSceneUniform Uniform, ResourceSet Texture)> _pendingLensFlares = new();
        private readonly Dictionary<ParticleAttachType, (Vector3 Eye, Vector3 Direction, bool Visible)> _lightSourceVisibility = new();
        private CommandList _commandList = null!;
        /// <summary>Whether <c>_commandList</c> is recording: still true after a frame threw before ending it (<see cref="FrameRecording"/>).</summary>
        private bool _recording;
        private GpuTextureCache _textureCache = null!;
        private EntityRenderer? _entityRenderer;
        public EntityRenderer? EntityRenderer => _entityRenderer;

        /// <summary>Called right before a frame's command list is submitted (the GPU pass timer's start mark, #381).</summary>
        public Action? BeforeSubmit { get; set; }
        private SkyDomeRenderer? _skyDomeRenderer;
        public SkyDomeRenderer? SkyDomeRenderer => _skyDomeRenderer;
        public ZoneGeometry? LoadedZone { get; private set; }

        /// <summary>The collision characters are drawn on: the loaded zone's, with the interiors near the player.</summary>
        private ZoneCollisionMesh? ActorCollision => World != null ? World.CollisionFor(LoadedZone?.Collision) : LoadedZone?.Collision;

        // The resident zone's GPU submeshes (shared with other windows; never modified here).
        private List<GpuSubmesh> _zoneSubmeshes = new();
        private List<GpuWeatherSkySubmesh> _weatherSkySubmeshes = new();
        private List<GpuWeatherSkySubmesh> _effectSubmeshes = new();
        private readonly List<EffectDraw> _effectDrawList = new();

        // Actor effects (model-embedded generators, e.g. the Home Point crystal): GPU meshes per model effect set, kept
        // across zones, and one running instance per spawned actor, dropped on zone change or despawn.
        private readonly Dictionary<ActorEffectSet, Dictionary<WeatherSkyLayer, List<GpuWeatherSkySubmesh>>> _actorEffectMeshes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<uint, ActorEffectInstance> _actorEffects = new();
        private readonly HashSet<uint> _effectTargets = new();
        private readonly Dictionary<uint, ZoneParticleFrame> _effectTargetFrames = new();
        private readonly HashSet<uint> _liveEffectActors = new();

        /// <summary>
        /// Diagnostic (#474): cull the back faces of every static world effect drawn from a single-sided zone mesh, as
        /// entrance overlays always are, to measure what the rule would change before a retail check settles it per family.
        /// </summary>
        internal bool CullSingleSidedWorldEffects { get; set; }

        /// <summary>A scene file's effects playing on one actor (see <see cref="UpdateSceneEffects"/>).</summary>
        private sealed class SceneEffectSlot
        {
            public required SceneEffectPlayer Player;
            public required ActorEffectSet Effects;
            public uint ActorServerId;
            /// <summary>Where the actor stood when the last task started (display space), for an actor that is not drawn.</summary>
            public Matrix4x4 FallbackModelToWorld;
            public Matrix4x4 ModelToWorld;
            /// <summary>The actor's frame moved across the ground to the camera, for camera-following generators.</summary>
            public Matrix4x4 FollowToWorld;
        }

        private readonly Dictionary<(int FileId, uint Actor), SceneEffectSlot> _sceneEffects = new();
        private readonly Dictionary<int, (int FileId, uint Actor)> _sceneEffectTasks = new();
        private readonly List<Gordian.Engine.Events.SceneEffectEvent> _sceneEffectEvents = new();
        private readonly List<(int FileId, uint Actor)> _idleSceneEffects = new();
        private Gordian.Engine.Events.EventPresentation? _sceneEffectSource;
        private long _sceneEffectSequence;
        private Matrix4x4 _cameraToWorld = Matrix4x4.Identity;
        private float _cameraNearClip = 0.1f;
        private float _cameraFieldOfView = Gordian.Engine.Graphics.ViewportCamera.DefaultFieldOfViewDegrees * MathF.PI / 180f;
        private readonly List<uint> _staleEffectActors = new();

        /// <summary>
        /// One entry of the zone effect pass: a generator mesh with its emitter (null for a static layer) and, for an actor
        /// effect, the transform from the zone-effect display frame to the world (the actor's placement and joint).
        /// <paramref name="OnModel"/> marks an effect a model or worn gear carries (<see cref="AddActorInstanceDraws"/>), whose
        /// generator z offset is drawn as a depth push behind the wearer (<see cref="WeatherSkyLayer.DepthOffset"/>, #8).
        /// <paramref name="Surface"/> marks a zone layer drawn as a static mesh (no emitter): a river or sea surface, a cave
        /// mouth's fog gradient, a lamp's light overlay (<see cref="EffectDrawOrder"/>).
        /// <paramref name="Action"/> marks an action effect, whose negative generator z offset is depth-tested that many
        /// yalms nearer the eye (<see cref="MaxPullDepth"/>), so the actor it plays on does not hide it (#581 round 2), and
        /// whose alpha-blended meshes keep their alpha (<see cref="SnapsOpaque"/>, #731).
        /// <paramref name="SpanLength"/> stretches the particles' positions (not their size) along the generator's +X before the
        /// anchor: the line's length for an action effect generator that spans the two actors
        /// (<see cref="ActionEffectPlayer.SpansToTheOtherActor"/>, #731).
        /// <paramref name="SizeScale"/> multiplies each particle's size before the anchor: what a generator that names an actor
        /// takes on top of its frame (<see cref="ActorScaledSize"/>, #813).
        /// <paramref name="WithParticles"/> marks a surface that sorts with the particles (<see cref="SortsWithParticles"/>, #938).
        /// </summary>
        internal readonly record struct EffectDraw(GpuWeatherSkySubmesh Mesh, float Distance, ZoneParticleEmitter? Emitter, Matrix4x4? Anchor, bool OnModel = false, bool Surface = false, bool Action = false, float SpanLength = 1f, float SizeScale = 1f, bool WithParticles = false);

        /// <summary>
        /// The largest negative generator z offset (op 0x30) drawn as a pull toward the eye, in yalms. The level up text
        /// (<c>ROM/13/35</c> <c>g000</c> -0.3, its streaks -0.5) and level down text (<c>ROM/13/34</c> -0.3 / -0.2) sit at the
        /// character's joint references, inside the body, and retail draws them over it (<c>581-retail-level-up.mp4</c>).
        /// Retail's exact rule is not known: xi-model-viewer (https://github.com/vekien/xi-model-viewer, ui/js/particleDrawer.js)
        /// nudges the projection by offsets within 1 and keeps larger ones as painter weights; GordianXI moves the depth that
        /// many yalms along the view ray instead (*inference*), leaving the drawn position alone.
        /// </summary>
        internal const float MaxPullDepth = 1.0f;

        /// <summary>
        /// The client's opaque snap: an alpha-blended particle mesh at half alpha or more draws fully opaque (xi-model-viewer,
        /// https://github.com/vekien/xi-model-viewer, ui/js/particle/runtime.js, after xim on Bibiki Bay's sea), except a
        /// spell's or ability's, which keeps its alpha (xi-model-viewer's Utsusemi shell, keyframed to half alpha, turned
        /// solid). Spirits Within's ground swirl (<c>g001</c>, mesh <c>0813</c>, a dark blue caustic texture at half alpha)
        /// drew as an opaque dark ring around the attacker where retail shows a faint blue swirl (LSB, West Sarutabaruta,
        /// 2026-12-01, #731, <c>ffxi rig</c>). A shifted copy (#882) keeps its alpha too, in a scene file as in an action:
        /// snapped, it would replace the picture with the copy.
        /// </summary>
        internal static bool SnapsOpaque(WeatherSkyLayer layer, float alpha, bool action) =>
            !action && !layer.IsShiftedCopy && layer.IsParticleMesh && layer.BlendFunc == ParticleBlendFunc.SrcInvSrcAdd && alpha >= 127.0f / 255.0f;

        /// <summary>
        /// Whether a generator layer is drawn with the decal depth bias, so it wins the depth test against the zone surface it
        /// lies on: a world effect that writes no depth (a cave mouth's fog gradient), unless its particles face the camera
        /// (<see cref="FacesTheCamera"/>).
        /// </summary>
        internal static bool TakesDecalBias(WeatherSkyLayer layer) => layer.IsWorldEffect && !layer.DepthWrite && !FacesTheCamera(layer);

        /// <summary>
        /// Whether a layer's positive generator z offset (op 0x30, up to <see cref="WeatherSkyLayer.MaxDepthOffsetDistance"/>)
        /// is depth-tested that many yalms farther along the view ray: always for a model's or worn weapon's effect
        /// (<paramref name="pushDepth"/>, #8), and for a vessel's alpha-blended overlay, which then lies under the sea tiles
        /// (the Selbina ship's col1, +5: retail shows none of its tint, #430). A vessel's additive layer stays where it is:
        /// retail draws sea1's (+10) wave streaks over the near sea by day, and with them our near sea matched retail's colour
        /// (#758, 09:00-09:15 over the rail, (83, 98, 102) against (83, 98, 101)). PROVISIONAL: the blend rule is inferred
        /// from those two layers, which zones 221, 227 and 228 share.
        /// </summary>
        internal static bool PushesDepth(WeatherSkyLayer layer, bool pushDepth) =>
            (pushDepth || layer.OnVessel && layer.BlendFunc == ParticleBlendFunc.SrcInvSrcAdd)
            && layer.DepthOffset > 0 && layer.DepthOffset <= WeatherSkyLayer.MaxDepthOffsetDistance;

        /// <summary>
        /// Whether a layer's particles turn to face the camera (XYZ, XZ and Camera billboards): such a card never lies on a
        /// surface, so it is depth-tested where it is, without the decal bias (#851). The bias is constant in depth-buffer
        /// units, so it pulled the lamp glows about 0.0015 d² yalms toward the eye (0.6 at 20 yalms, 3 at 45). Retail draws
        /// them unbiased: at the West Sarutabaruta outpost tunnel (LSB, 22:20, 2026-12-06) the arch ribs and recess edges cut
        /// the glows (<c>lig2</c>, <c>lt*</c>) off at 4, 8, 20 and 45 yalms, and at West Ronfaure's gate (01:15, 50 yalms) each
        /// lantern's body stands in front of its glow (<c>ligh</c>, <c>kg*</c>), where the bias drew the glow over it. Flat
        /// particles (ripples, wave crests, ramp planes) keep the bias.
        /// </summary>
        internal static bool FacesTheCamera(WeatherSkyLayer layer) =>
            layer.Emitter?.Definition is { } definition &&
            (FacesTheCameraInWorld(definition) || definition.Setup?.BillBoardType == ParticleBillBoardType.Camera);

        /// <summary>
        /// How far toward the eye a static zone overlay is depth-tested when it writes depth and carries a negative generator
        /// z offset (op 0x30), or is a light overlay (<see cref="WeatherSkyLayer.IsLightOverlay"/>) that writes no depth and
        /// carries an offset of 0 or less, in yalms along the view ray
        /// (0 for any other layer). East Ronfaure's gate-interior light overlay
        /// <c>gin1</c> (<c>f_ro/mode/ligh/g_li/san_</c>, zones 101 and 81) copies the gatehouse walls, floor and ceiling,
        /// writes depth and carries -1.5; drawn without a pull it z-fought the walls it copies, as dark blotches with hatched
        /// edges that moved with the camera (#592). The decal bias (0.00015 of clip w) fixed that but is a constant in
        /// depth-buffer units: with the 0.1 near plane it pulls 0.15 yalms at 10 yalms and 1.4 yalms at 30, so the copies of
        /// the ceiling beams' far sides showed through the beams as jagged lit wedges (#592 round 2, image-7 against retail
        /// image-8). A fixed <see cref="StaticOverlayPullDistance"/> along the view ray clears the z-fight on the 32-bit
        /// float depth buffer without reaching through the beams. The authored offset itself (1.5 yalms) is not applied:
        /// pulling the overlay that far would light actors near the walls.
        /// <para>
        /// West Ronfaure's gate-interior overlays <c>gin1</c> / <c>gin2</c> (zone 100, the same kind of additive copy, -1)
        /// write no depth, so they kept the decal bias and showed the same lit slivers along the ceiling beams and pillar
        /// edges (#636). Every light overlay with a negative offset takes the pull: copies of the zone's walls whose vertices
        /// lie on the zone's (the outposts' <c>ghu1</c>, Port Bastok's <c>gtlt</c>, lamp-sized copies). Other world effects
        /// that write no depth (entrance overlays, seas, water) keep the decal bias.
        /// </para>
        /// <para>
        /// A light overlay that writes no depth takes the pull with an offset of 0 as well (#636 round 2): the decal bias
        /// pulled Bastok Mines' Auction House plane <c>grid</c> about 3.7 yalms forward at 50 yalms, in front of the pillars
        /// between the arches it lights from behind, and West Ronfaure's gate light volumes over the stone lintel.
        /// </para>
        /// </summary>
        internal static float StaticOverlayPull(WeatherSkyLayer layer, bool staticSurface) =>
            staticSurface && layer.IsWorldEffect && (layer.DepthWrite
                ? layer.DepthOffset < 0
                : layer.IsLightOverlay && layer.DepthOffset <= 0)
                ? -StaticOverlayPullDistance
                : 0.0f;

        /// <summary>The static overlay pull (#592): 0.05 yalms, about 8 depth-buffer steps at 100 yalms, a tenth of a beam.</summary>
        internal const float StaticOverlayPullDistance = 0.05f;
        /// <summary>
        /// The zone effect pass's order: depth-writing layers first, then the static surface layers, then the particles (zone
        /// emitters and every actor, weapon, scene, action, foot and interior effect), each group back to front. A surface is
        /// one large mesh sorted by its base position, which says nothing about where its pixels lie: Phanauet Channel's
        /// river <c>cors</c> spans about 310 x 360 yalms around the barge, its base at the barge's centre, so a summoned
        /// spirit hovering past the centre sorted before it and the river painted over it, the spirit's particles writing no
        /// depth to stop it (#458). Drawing the surfaces first, like the blended water submeshes of Pass 3, keeps anything
        /// above the water in front of it (*inference*; how the client orders its effect lists is not known).
        /// <para>
        /// A depth-writing surface with a small z offset seen from below (<see cref="SortsWithParticles"/>) is the exception:
        /// it sorts with the particles by <see cref="SurfaceSortDistance"/> (#938).
        /// </para>
        /// </summary>
        internal static int EffectDrawOrder(EffectDraw a, EffectDraw b)
        {
            int groupA = EffectDrawGroup(a), groupB = EffectDrawGroup(b);
            if (groupA != groupB) return groupA.CompareTo(groupB);
            return b.Distance.CompareTo(a.Distance);
        }

        /// <summary>The group of <see cref="EffectDrawOrder"/>: 0 depth writers, 1 surfaces, 2 particles.</summary>
        private static int EffectDrawGroup(EffectDraw draw) =>
            draw.WithParticles ? 2
            : draw.Mesh.Layer.DepthWrite ? 0
            : draw.Surface ? 1
            : 2;

        /// <summary>
        /// Whether a static zone surface sorts with the particles instead of drawing before them: one that writes depth,
        /// carries a positive z offset (op 0x30) of at most <see cref="WeatherSkyLayer.MaxDepthOffsetDistance"/> (larger ones
        /// are painter weights that keep a sea behind everything: Bibiki Bay's <c>umi1</c> +20,001, Selbina's <c>sea1</c> /
        /// <c>sea2</c> / <c>scol</c> +2,800 to +3,000), and lies wholly above the camera. West Sarutabaruta's seas
        /// <c>umi1</c> / <c>umi4</c> carry +0.5 and lie about 5 yalms above the plain west of the Tarutaru outpost, so a
        /// camera there looks up at their underside, and retail draws no spell effect over it: a geomancer's burst stops in
        /// a straight line at the sea's edge and the sea's luma does not move by one level while her aura lasts, whether the
        /// camera looks toward the sea's base or away from it (LSB, (-392, 30, -472), Indi-Regen and Indi-Fury, 2026-12-08
        /// and 2026-12-10, #938, #942). From above a sea retail draws the burst over the water (Bibiki Bay's shallows,
        /// 2026-12-10), so a camera above the surface keeps the old order. PROVISIONAL: fitted to those seas.
        /// </summary>
        internal static bool SortsWithParticles(WeatherSkyLayer layer, Vector3 camera, Vector3 boundsMin) =>
            layer.IsWorldEffect && layer.DepthWrite && !layer.FollowCamera
            && layer.DepthOffset > 0 && layer.DepthOffset <= WeatherSkyLayer.MaxDepthOffsetDistance
            && camera.Y < boundsMin.Y;

        /// <summary>
        /// The painter's distance of a surface that sorts with the particles (<see cref="SortsWithParticles"/>): the camera's
        /// distance to the nearest point of the mesh's bounds, plus its z offset. A sea's base can lie hundreds of yalms off,
        /// while the eye under it is a few yalms from its underside: under West Sarutabaruta's <c>umi4</c> the eye 1.6 yalms
        /// up is 3.5 yalms below it, 4 with the offset, so the sea draws after a geomancer's bubble 6 yalms away and hides it,
        /// as retail does (#938).
        /// </summary>
        internal static float SurfaceSortDistance(Vector3 camera, Vector3 boundsMin, Vector3 boundsMax, WeatherSkyLayer layer) =>
            Vector3.Distance(camera, Vector3.Clamp(camera, boundsMin, boundsMax)) + layer.DepthOffset;

        /// <summary>
        /// A static generator layer's mesh-to-world transform. Generator rotation is authored in raw DAT axes; the (-x, -y, z)
        /// display flip negates X and Y rotations.
        /// </summary>
        private static Matrix4x4 LayerWorld(Vector3 scale, Vector3 rotation, Vector3 center) =>
            Matrix4x4.CreateScale(scale) *
            Matrix4x4.CreateRotationX(-rotation.X) *
            Matrix4x4.CreateRotationY(-rotation.Y) *
            Matrix4x4.CreateRotationZ(rotation.Z) *
            Matrix4x4.CreateTranslation(center);

        /// <summary>A layer's transform at its authored place, scale and turn, before any animation.</summary>
        private static Matrix4x4 LayerPlacement(WeatherSkyLayer layer) => LayerWorld(layer.Scale, layer.Rotation, layer.Position);

        private Dictionary<WeatherSkyLayer, ZoneParticleEmitter> _emitters = new(ReferenceEqualityComparer.Instance);
        private ScenePostProcess? _postProcess;

        /// <summary>
        /// Draw cutscenes through <see cref="ScenePostProcess"/> (the scene routines' motion blur and cross-dissolve, #205);
        /// off, they are skipped and the scene draws straight to the target.
        /// </summary>
        public bool EnablePostProcess { get; set; } = true;

        private SceneScaler? _scaler;
        private uint? _maxTextureSize;

        /// <summary>
        /// The render scale (#410): the scene draws at the target's size times this, offscreen, and is resampled to the
        /// target (<see cref="SceneScaler"/>). 1.0 (default) draws straight into the target with no extra target or pass.
        /// Set by the main viewport from Settings; pop-outs, PiP thumbnails and the offscreen tests leave it at 1.0.
        /// </summary>
        public float RenderScale { get; set; } = 1.0f;

        /// <summary>
        /// The Sharpness slider (#742): AMD CAS on the 3D scene, 0-1, folded into the render scale's resample
        /// (<see cref="SceneScaler"/>). At Native and above 0 the scene draws offscreen at the target's size for it (one extra
        /// pass); 0 (default) keeps Native's pipeline exactly. Set by the main viewport from Settings; pop-outs, PiP
        /// thumbnails and the offscreen tests leave it at 0. The stock UI and ImGui draw after it, never sharpened.
        /// </summary>
        public float Sharpness { get; set; }

        /// <summary>The size the last frame's scene was drawn at, and the scale used after the clamps (the overlay shows it).</summary>
        public RenderSize LastRenderSize { get; private set; }

        /// <summary>Whether the render scale's offscreen targets exist (only while the scene draws at another size).</summary>
        internal bool HasSceneScaler => _scaler != null;

        /// <summary>Replaced GPU resources waiting for the frames that may still use them (tests).</summary>
        internal int RetiredGpuResources => _uploads?.RetiredCount ?? 0;
        private bool _emittersWarm;
        private ResourceLayout _lightLayout = null!;
        private DeviceBuffer _lightTableBuffer = null!;
        private DeviceBuffer _noLightRefsBuffer = null!;
        private ResourceSet _noLightSet = null!;
        private readonly float[] _lightTable = new float[PointLightTableLayout.SizeInBytes / sizeof(float)];
        private List<(WeatherSkyLayer Layer, ZoneParticleEmitter Emitter)> _pointLights = new();
        private string _effectWeather = "fine";

        /// <summary>
        /// Where terrain highlights start to roll off (#7): when a lit terrain colour's brightest channel (after the
        /// modulate-2x) is above this knee, that channel is compressed smoothly toward <see cref="TerrainHighlightCeiling"/>
        /// (excess e becomes e / (1 + e / (ceiling - knee))) and the other channels scale with it, instead of clipping at
        /// white. Retail clips: at noon Valkurm Dunes' sand saturates to pure white across the frame (maintainer capture
        /// <c>Bright_Sand.png</c>, 2026-10-17, about 13:17, clear). Valkurm's noon sand reaches about 1.5 before the clamp and
        /// draws at about 0.89 with the shoulder on. Opt-in since #478 (<see cref="SoftTerrainHighlights"/>): it flattened the
        /// sand's shading and grain, and the maintainer chose plain retail.
        /// *Round 1 of 2026-10-29:* retail's Eastern Altepa sand at 10:41-11:20 (image-14 to -17: none, sunshine, clouds,
        /// hot spell) matches our untoned output within 5% per channel, red 0.78-0.88. The old per-channel shoulder from
        /// 0.65 pulled red down and left green and blue alone, so that sand came out pale yellow instead of orange
        /// (r/g 1.09-1.16 against retail 1.21-1.30). Now the knee is 0.8 and the shoulder keeps the hue.
        /// </summary>
        public float TerrainHighlightKnee { get; set; } = 0.8f;

        /// <summary>The level toned terrain highlights approach (#7); see <see cref="TerrainHighlightKnee"/>.</summary>
        public float TerrainHighlightCeiling { get; set; } = 0.9f;

        /// <summary>
        /// Rolls terrain highlights off (#7). Off by default, for the retail client's plain clamp: bright sand at noon clips
        /// to white (#478; <see cref="ViewportRenderSettings.SoftTerrainHighlights"/>).
        /// </summary>
        public bool SoftTerrainHighlights { get; set; }

        /// <summary>The terrain shaders' highlight shoulder for this frame (zero: plain clamp).</summary>
        internal Vector4 TerrainTone => SoftTerrainHighlights && TerrainHighlightCeiling > TerrainHighlightKnee
            ? new Vector4(TerrainHighlightKnee, TerrainHighlightCeiling, 0.0f, 0.0f)
            : Vector4.Zero;
        private Dictionary<ZoneEmitterTemplate, ZoneParticleEmitter> _emittersByTemplate = new(ReferenceEqualityComparer.Instance);
        private WeatherRoutinePlayer? _weatherRoutines;
        private ZoneRoutinePlayer? _mapRoutines;
        private ushort _mapRoutineZoneId;
        private readonly List<MapSchedulerRequest> _mapSchedulerRequests = new();
        private Vector3 _viewerFloorProbe = new(float.NaN);
        private bool _viewerInSubEnvironment;

        /// <summary>
        /// The frame's floor test published for other threads (<see cref="ViewerFloor"/>): zone id × 2 + 1 when the camera
        /// stands on a sub-environment floor, × 2 when not, -1 before the shown zone's first frame.
        /// </summary>
        private int _publishedViewerFloor = -1;

        /// <summary>
        /// The zone shown and whether the camera stood on a floor linked to a sub-environment in its last frame (#1026: the
        /// indoor ambient loop), or null before that zone's first frame. Read from any thread.
        /// </summary>
        public (int ZoneId, bool InSubEnvironment)? ViewerFloor =>
            System.Threading.Volatile.Read(ref _publishedViewerFloor) is int v and >= 0 ? (v >> 1, (v & 1) != 0) : null;
        private const float EmitterWarmupFrames = 1200.0f;
        private readonly List<GpuSubmesh> _fallbackSubmeshes = new();
        private GpuSubmesh? _groundPlaneSubmesh;
        private GpuSubmesh? _oceanWaterSubmesh;
        private IReadOnlyDictionary<string, DecodedTexture>? _activeDecodedTextures;
        private float _cloudAccumulatedTime;
        private Vector2 _waterScrollVelocity = new(0.012f, -0.016f);

        private bool _disposed;

        /// <summary>
        /// Controls whether the synthetic sea-level ocean water plane is rendered in outdoor zones with sea-level elevation.
        /// Off by default: the legacy client has no such plane and draws only the zone's own water geometry (Ctrl+F9 toggles it).
        /// </summary>
        public bool EnableOceanWaterPlane { get; set; }

        /// <summary>
        /// Indicates whether the ocean water plane GPU geometry is currently allocated.
        /// </summary>
        public bool HasOceanWaterPlane => _oceanWaterSubmesh != null;

        /// <summary>
        /// Controls whether the weather's Section 0x05 cloud-shell generators (e.g. cld_fine, suny, clod) are rendered in Pass 0b.
        /// </summary>
        public bool EnableWeatherClouds { get; set; } = true;

        /// <summary>
        /// Controls whether raw Section 0x05 celestial particle generator shells (sunsphere, star, moonsphere)
        /// and celestial discs are rendered in Pass 0b. Enabled for Chunk 3 (Celestial Night Sky).
        /// </summary>
        public bool EnableWeatherCelestialBodies { get; set; } = true;

        /// <summary>
        /// Controls whether the lunar disc and halo billboards are rendered at night.
        /// Enabled for Chunk 3 (Celestial Night Sky).
        /// </summary>
        public bool EnableCelestialMoon { get; set; } = true;

        /// <summary>
        /// Controls whether the stardust shell (faint background starfield, textured with star_rivstar02) is rendered.
        /// </summary>
        public bool EnableMilkyWay { get; set; } = true;

        /// <summary>
        /// Controls whether the weather's sun generators (daytime glow, sunset disc and corona) and sun lens flares are rendered.
        /// </summary>
        public bool EnableCelestialSun { get; set; } = true;

        /// <summary>
        /// Indicates whether the ocean water plane was rendered during the most recent frame.
        /// </summary>
        public bool IsOceanWaterPlaneActive { get; private set; }

        // Telemetry counters
        public int DrawCalls { get; private set; }
        public int CulledMeshes { get; private set; }
        public int VisibleMeshes { get; private set; }

        /// <summary>
        /// Pipeline changes pass 1 made last frame (#735): the zone's depth-writing submeshes and decals, its batches, and
        /// the platforms, doors, furniture, vessels and interiors drawn with them. On Vulkan each one drops every bound
        /// resource set in NeoVeldrid, so the next draw binds all three again (#618).
        /// </summary>
        public int Pass1PipelineSwitches { get; private set; }

        /// <summary>The part of <see cref="Pass1PipelineSwitches"/> made by placed submeshes (vessels and interiors), platforms, doors and furniture.</summary>
        public int Pass1PlacedPipelineSwitches { get; private set; }

        private int _pass1Switches, _pass1PlacedSwitches;
        public int TotalVertices { get; private set; }
        public int LoadedZoneSubmeshCount => _zoneSubmeshes.Count;
        public int WeatherSkySubmeshCount => _weatherSkySubmeshes.Count;

        /// <summary>
        /// Number of GPU submeshes streamed for world-space zone effects (sea surfaces).
        /// </summary>
        public int EffectSubmeshCount => _effectSubmeshes.Count;

        /// <summary>
        /// Controls whether world-space zone effects driven by Section 0x05 generators (sea surfaces) are rendered.
        /// </summary>
        public bool EnableZoneEffects { get; set; } = true;
        public Vector3 FirstSubmeshMinBounds => _zoneSubmeshes.Count > 0 ? _zoneSubmeshes[0].MinBounds : Vector3.Zero;
        public Vector3 FirstSubmeshMaxBounds => _zoneSubmeshes.Count > 0 ? _zoneSubmeshes[0].MaxBounds : Vector3.Zero;

        internal sealed class GpuSubmesh : IDisposable
        {
            public string Name { get; init; } = string.Empty;
            public string TextureName { get; init; } = string.Empty;
            public DeviceBuffer VertexBuffer { get; init; } = null!;
            public DeviceBuffer IndexBuffer { get; init; } = null!;
            public uint IndexCount { get; init; }

            /// <summary>
            /// First index of this submesh in <see cref="IndexBuffer"/>: 0 for a buffer of its own, its place in the zone's
            /// shared <see cref="IndexPool"/> buffer otherwise (#606 round 4).
            /// </summary>
            public uint IndexStart { get; init; }

            /// <summary>Whether <see cref="IndexBuffer"/> is this submesh's own (disposed with it) rather than an <see cref="IndexPool"/>'s.</summary>
            public bool OwnsIndexBuffer { get; init; } = true;

            public Vector3 MinBounds { get; init; }
            public Vector3 MaxBounds { get; init; }
            public bool IsBlend { get; init; }
            public bool NoCull { get; init; }
            public bool IsFoliage { get; init; }
            public bool IsWater { get; init; }
            public Vector2 UVScroll { get; init; }

            /// <summary>
            /// The per-vertex wind offsets (#606, <see cref="MeshGroup.WindDeltas"/>), vertex stream 1 of the swaying
            /// pipelines, from <see cref="WindOffset"/>; null for a submesh that does not sway. A zone's swaying submeshes
            /// share their <see cref="ZoneVertexPool"/> chunk's wind buffer (<see cref="OwnsWindBuffer"/> false).
            /// </summary>
            public DeviceBuffer? WindBuffer { get; init; }

            /// <summary>Byte offset of this submesh's wind offsets in <see cref="WindBuffer"/>.</summary>
            public uint WindOffset { get; init; }

            /// <summary>Whether <see cref="WindBuffer"/> is this submesh's own (disposed with it) rather than a pool's.</summary>
            public bool OwnsWindBuffer { get; init; } = true;

            /// <summary>
            /// Whether <see cref="VertexBuffer"/> is this submesh's own rather than a chunk shared with other submeshes of its
            /// zone (<see cref="BatchVertexPool"/>, <see cref="ZoneVertexPool"/>); a pooled submesh's indices are rebased into
            /// its chunk.
            /// </summary>
            public bool OwnsVertexBuffer { get; init; } = true;

            /// <summary>
            /// For a pooled submesh (<see cref="OwnsVertexBuffer"/> false), its indices into the chunk, kept on the CPU so a
            /// frame can draw every visible submesh of a chunk with the same state in one call (#606 round 2); null otherwise.
            /// </summary>
            public ushort[]? BatchIndices { get; init; }

            /// <summary>The pass and render state this submesh draws with (#251).</summary>
            public ZoneSubmeshPass Pass => _pass ??= ZoneSubmeshPasses.Classify(IsBlend, IsFoliage, IsWater);

            // Worked out once: the draw loops read it for every submesh every frame (#735).
            private ZoneSubmeshPass? _pass;

            /// <summary>
            /// Which of pass 1's six pipelines this submesh draws with (<see cref="Pass1Group"/>): opaque, cut-out or decal,
            /// each single- or double-sided (#735).
            /// </summary>
            public int Pass1Group => Pass1Groups.Of(Pass, NoCull);

            /// <summary>
            /// Point-light binding (set 2) for a placement lit by zone lights; null uses the renderer's unlit set.
            /// </summary>
            public ResourceSet? LightSet { get; init; }
            public DeviceBuffer? LightRefsBuffer { get; init; }

            /// <summary>
            /// The placement's sub-environment (e.g. <c>ev01</c>); empty for the zone's outdoor environment.
            /// </summary>
            public string EnvironmentId { get; init; } = string.Empty;

            /// <summary>
            /// The moving platform (elevator) this part belongs to; empty for static scenery.
            /// </summary>
            public string PlatformId { get; init; } = string.Empty;

            /// <summary>The door this leaf belongs to; empty for anything else.</summary>
            public string DoorId { get; init; } = string.Empty;

            /// <summary>The building interior this placement is the closed exterior of (#68): hidden while it is shown.</summary>
            public int SubAreaLink { get; init; }

            /// <summary>How its placement is culled by table, distance and detail level (#70).</summary>
            public PlacementVisibility Visibility { get; init; } = PlacementVisibility.Always;

            /// <summary>The leaf's part index in its door's routines.</summary>
            public int DoorPart { get; init; }

            /// <summary>The leaf's placement: its origin is the hinge its door's routines turn it about.</summary>
            public ZonePlacement DoorPlacement { get; init; }

            /// <summary>
            /// False for a copy that draws another submesh's buffers with a light set of its own (<see cref="WithLightSlots"/>):
            /// disposing it frees only that light set.
            /// </summary>
            public bool OwnsBuffers { get; init; } = true;

            /// <summary>
            /// A copy drawing this submesh's vertex and index buffers with its own point-light slots (#585: a shared
            /// interior, whose lights each window moves past its zone's). Dispose it before the submesh it borrows from.
            /// </summary>
            public GpuSubmesh WithLightSlots(GpuSharedResources shared, int[] slots)
            {
                var refs = shared.CreateLightRefsBuffer(slots);
                var set = shared.Device.ResourceFactory.CreateResourceSet(new ResourceSetDescription(shared.LightLayout, shared.LightTableBuffer, refs));
                return new GpuSubmesh
                {
                    OwnsBuffers = false,
                    Name = Name, TextureName = TextureName, VertexBuffer = VertexBuffer, IndexBuffer = IndexBuffer, IndexCount = IndexCount, IndexStart = IndexStart, OwnsIndexBuffer = false,
                    MinBounds = MinBounds, MaxBounds = MaxBounds, IsBlend = IsBlend, NoCull = NoCull, IsFoliage = IsFoliage, IsWater = IsWater,
                    UVScroll = UVScroll, WindBuffer = WindBuffer, WindOffset = WindOffset, OwnsWindBuffer = false, OwnsVertexBuffer = false, BatchIndices = BatchIndices, LightSet = set, LightRefsBuffer = refs, EnvironmentId = EnvironmentId, PlatformId = PlatformId,
                    DoorId = DoorId, SubAreaLink = SubAreaLink, Visibility = Visibility, DoorPart = DoorPart, DoorPlacement = DoorPlacement,
                };
            }

            public void Dispose()
            {
                if (OwnsBuffers)
                {
                    if (OwnsVertexBuffer) VertexBuffer?.Dispose();
                    if (OwnsIndexBuffer) IndexBuffer?.Dispose();
                    if (OwnsWindBuffer) WindBuffer?.Dispose();
                }
                LightSet?.Dispose();
                LightRefsBuffer?.Dispose();
            }
        }

        internal sealed class GpuWeatherSkySubmesh : IDisposable
        {
            public string Name { get; init; } = string.Empty;
            public string LayerName { get; init; } = string.Empty;
            public string? WeatherId { get; init; }
            public bool IsCelestial { get; init; }
            public ParticleAttachType AttachType { get; init; }
            public Vector2 UVScroll { get; init; }
            public Vector3 BasePosition { get; init; }
            public Vector3 Scale { get; init; } = Vector3.One;
            public bool FollowCamera { get; init; }
            public string TextureName { get; init; } = string.Empty;
            public WeatherSkyLayer Layer { get; init; } = null!;
            public int CardIndex { get; init; } = -1;

            /// <summary>
            /// Double-sided (Section 0x2E flag 0x2000, and every Section 0x1F particle mesh); a single-sided entrance overlay
            /// mesh is drawn with back faces culled (<c>DrawSkyGenerator</c>).
            /// </summary>
            public bool NoCull { get; init; } = true;

            /// <summary>
            /// Textures of an actor effect's model DAT; null for zone layers, which sample the zone's textures.
            /// </summary>
            public IReadOnlyDictionary<string, DecodedTexture>? Textures { get; init; }

            /// <summary>
            /// Largest vertex distance from the mesh origin, for culling scaled particle draws.
            /// </summary>
            public float BoundingRadius { get; init; }

            /// <summary>
            /// The mesh's bounds in the world at the layer's authored place, scale and turn (no animation), for a static world
            /// surface's sort (<see cref="SurfaceSortDistance"/>).
            /// </summary>
            public Vector3 WorldMin { get; init; }

            /// <inheritdoc cref="WorldMin"/>
            public Vector3 WorldMax { get; init; }

            /// <summary>
            /// A weighted-mesh layer's morph targets: each particle's draw blends them into <see cref="VertexBuffer"/>
            /// (dynamic) through <see cref="MorphVertices"/>. Null for fixed meshes.
            /// </summary>
            public WeightedMesh? Morph { get; init; }
            public MeshVertex[]? MorphVertices { get; init; }
            public DeviceBuffer VertexBuffer { get; init; } = null!;
            public DeviceBuffer IndexBuffer { get; init; } = null!;
            public DeviceBuffer UniformBuffer { get; init; } = null!;
            public ResourceSet ResourceSet { get; init; } = null!;
            public uint IndexCount { get; init; }

            public void Dispose()
            {
                VertexBuffer?.Dispose();
                IndexBuffer?.Dispose();
                UniformBuffer?.Dispose();
                ResourceSet?.Dispose();
            }
        }

        /// <summary>
        /// A renderer with GPU resources of its own, drawing into the device's main swapchain format (offscreen tests and
        /// single-window use).
        /// </summary>
        public ZoneTerrainRenderer(GraphicsDevice gd)
            : this(new GpuSharedResources(gd ?? throw new ArgumentNullException(nameof(gd))), gd.SwapchainFramebuffer.OutputDescription, ownsShared: true)
        {
        }

        /// <summary>
        /// A viewport window's renderer on the shared device (#300): layouts, textures, entity models and resident zones
        /// come from <paramref name="shared"/>; pipelines are built for <paramref name="outputs"/> (the window's swapchain).
        /// </summary>
        public ZoneTerrainRenderer(GpuSharedResources shared, OutputDescription outputs)
            : this(shared, outputs, ownsShared: false)
        {
        }

        internal ZoneTerrainRenderer(GpuSharedResources shared, OutputDescription outputs, Action pipelineCreated)
            : this(shared, outputs, ownsShared: false, pipelineCreated) { }

        private ZoneTerrainRenderer(GpuSharedResources shared, OutputDescription outputs, bool ownsShared, Action? pipelineCreated = null)
        {
            _shared = shared ?? throw new ArgumentNullException(nameof(shared));
            _ownsShared = ownsShared;
            _gd = shared.Device;
            _outputs = outputs;
            try
            {
                InitializePipeline();
                pipelineCreated?.Invoke();
                _entityRenderer = new EntityRenderer(_shared, _outputs, _uploads);
                BuildFallbackScene();
                BuildOceanWaterPlane();
            }
            catch
            {
                // Construction can submit uploads before it fails. The caller never receives
                // this instance, so it cannot dispose these partially acquired resources.
                _gd.WaitForIdle();
                Dispose();
                throw;
            }
        }

        /// <summary>The GPU resources this renderer draws with (shared with the other windows on the device).</summary>
        public GpuSharedResources SharedResources => _shared;

        private void InitializePipeline()
        {
            var factory = _gd.ResourceFactory;

            // 1. The frame upload ring: the scene, water and every per-draw uniform are slices of it, written before the
            // frame is submitted (#695).
            _uploads = new FrameUploadRing(_gd);

            // 2. Resource layouts, shared by every window (GpuSharedResources): set 0 scene uniforms, set 1 texture and
            // sampler, set 2 zone point lights (the frame's light table and the placement's light slots).
            _sceneLayout = _shared.SceneLayout;
            _textureLayout = _shared.TextureLayout;
            _lightLayout = _shared.LightLayout;
            _lightTableBuffer = _shared.LightTableBuffer;
            _noLightRefsBuffer = _shared.NoLightRefsBuffer;
            _noLightSet = _shared.NoLightSet;

            _textureCache = _shared.ZoneTextures;

            // 3. Shaders (SPIR-V cross-compilation for Opaque, Cutout Foliage, Blended surfaces, and Weather Sky). Zone meshes
            // are lit per vertex like the legacy fixed-function client (TerrainShaders, #7 round 2).
            var vsDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(TerrainShaders.VertexShaderGlsl),
                "main");
            var fsOpaqueDesc = new ShaderDescription(
                ShaderStages.Fragment,
                Encoding.UTF8.GetBytes(TerrainShaders.FragmentShaderOpaqueGlsl),
                "main");
            var fsCutoutDesc = new ShaderDescription(
                ShaderStages.Fragment,
                Encoding.UTF8.GetBytes(TerrainShaders.FragmentShaderCutoutGlsl),
                "main");
            var fsBlendDesc = new ShaderDescription(
                ShaderStages.Fragment,
                Encoding.UTF8.GetBytes(TerrainShaders.FragmentShaderBlendGlsl),
                "main");

            var vsDecalDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(TerrainShaders.VertexShaderDecalGlsl),
                "main");
            var vsWaterDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(TerrainShaders.VertexShaderWaterGlsl),
                "main");
            var vsWeatherSkyDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(ZoneShaders.VertexShaderWeatherSkyGlsl),
                "main");

            var fsWaterDesc = new ShaderDescription(
                ShaderStages.Fragment,
                Encoding.UTF8.GetBytes(TerrainShaders.FragmentShaderBlendGlsl),
                "main");
            var fsWeatherSkyDesc = new ShaderDescription(
                ShaderStages.Fragment,
                Encoding.UTF8.GetBytes(ZoneShaders.FragmentShaderWeatherSkyGlsl),
                "main");

            Shader[] opaqueShaders = factory.CreateFromSpirv(vsDesc, fsOpaqueDesc);
            _ownedShaders.AddRange(opaqueShaders);
            Shader[] decalShaders = factory.CreateFromSpirv(vsDecalDesc, fsBlendDesc);
            _ownedShaders.AddRange(decalShaders);
            Shader[] cutoutShaders = factory.CreateFromSpirv(vsDesc, fsCutoutDesc);
            _ownedShaders.AddRange(cutoutShaders);
            Shader[] blendShaders = factory.CreateFromSpirv(vsDesc, fsBlendDesc);
            _ownedShaders.AddRange(blendShaders);
            Shader[] waterShaders = factory.CreateFromSpirv(vsWaterDesc, fsWaterDesc);
            _ownedShaders.AddRange(waterShaders);
            Shader[] weatherSkyShaders = factory.CreateFromSpirv(vsWeatherSkyDesc, fsWeatherSkyDesc);
            _ownedShaders.AddRange(weatherSkyShaders);
            // The swaying variants (#606): the same stages with the wind offset added in the vertex shader.
            var vsWindDesc = new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(TerrainShaders.WithWind(TerrainShaders.VertexShaderGlsl)), "main");
            var vsWindDecalDesc = new ShaderDescription(ShaderStages.Vertex, Encoding.UTF8.GetBytes(TerrainShaders.WithWind(TerrainShaders.VertexShaderDecalGlsl)), "main");
            Shader[] windOpaqueShaders = factory.CreateFromSpirv(vsWindDesc, fsOpaqueDesc);
            _ownedShaders.AddRange(windOpaqueShaders);
            Shader[] windDecalShaders = factory.CreateFromSpirv(vsWindDecalDesc, fsBlendDesc);
            _ownedShaders.AddRange(windDecalShaders);
            Shader[] windCutoutShaders = factory.CreateFromSpirv(vsWindDesc, fsCutoutDesc);
            _ownedShaders.AddRange(windCutoutShaders);
            Shader[] windBlendShaders = factory.CreateFromSpirv(vsWindDesc, fsBlendDesc);
            _ownedShaders.AddRange(windBlendShaders);
            var vsZoneEffectDesc = new ShaderDescription(
                ShaderStages.Vertex,
                Encoding.UTF8.GetBytes(ZoneShaders.VertexShaderZoneEffectGlsl),
                "main");
            Shader[] zoneEffectShaders = factory.CreateFromSpirv(vsZoneEffectDesc, fsWeatherSkyDesc);
            _ownedShaders.AddRange(zoneEffectShaders);

            // 4. Vertex Layout (36-byte MeshVertex stride: Pos(12) + Norm(12) + UV(8) + Color(4))
            var vertexLayout = new VertexLayoutDescription(
                new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 0),
                new VertexElementDescription("Normal", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 12),
                new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 24),
                new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm, 32));
            // Stream 1 of the swaying pipelines: one wind offset (3 x f32) and the placement's cycle offset (f32) per vertex (#606).
            var windLayout = new VertexLayoutDescription(
                new VertexElementDescription("WindDelta", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float4, 0));

            // Same 36-byte MeshVertex buffers, minus Normal, which the weather-sky vertex shader does not read.
            var weatherSkyVertexLayout = new VertexLayoutDescription(36,
                new VertexElementDescription("Position", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float3, 0),
                new VertexElementDescription("TexCoord", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Float2, 24),
                new VertexElementDescription("Color", VertexElementSemantic.TextureCoordinate, VertexElementFormat.Byte4_Norm, 32));

            // 5. Opaque Graphics Pipeline (no discard; early-Z depth testing for solid ground & mountains)
            var pipelineDesc = new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleOverrideBlend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: true,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None, // FFXI double-sided foliage & terrain
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _sceneLayout, _textureLayout, _lightLayout },
                ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, opaqueShaders),
                Outputs = _outputs
            };
            _pipeline = factory.CreateGraphicsPipeline(pipelineDesc);
            _culledPipelines[_pipeline] = factory.CreateGraphicsPipeline(WithBackFaceCulling(pipelineDesc));
            AddWindVariants(factory, _pipeline, pipelineDesc, new ShaderSetDescription(new[] { vertexLayout, windLayout }, windOpaqueShaders));

            // 6. Blended Terrain Surfaces & Decals Graphics Pipeline (multi-texture sand/grass/cliff transitions)
            // Authored with 0x8000 blend flag in FFXI; rendered using VertexShaderDecalGlsl with a linear
            // W-scaled depth bias (matching D3DRS_ZBIAS / polygonOffset(-5, 1)) so decals win the depth compare
            // against the coincident base terrain without flicker.
            // Following authentic FFXI architecture (xi-model-viewer / xim GLDrawer.drawXim):
            // Decals NEVER write depth (depthWriteEnabled = false). This prevents decals from occluding
            // objects drawn on top of them (dock posts, placed props) or corrupting entity depth (character feet).
            var terrainBlendPipelineDesc = new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleAlphaBlend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: false,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None,
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _sceneLayout, _textureLayout, _lightLayout },
                ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, decalShaders),
                Outputs = _outputs
            };
            _terrainBlendPipeline = factory.CreateGraphicsPipeline(terrainBlendPipelineDesc);
            _culledPipelines[_terrainBlendPipeline] = factory.CreateGraphicsPipeline(WithBackFaceCulling(terrainBlendPipelineDesc));
            AddWindVariants(factory, _terrainBlendPipeline, terrainBlendPipelineDesc, new ShaderSetDescription(new[] { vertexLayout, windLayout }, windDecalShaders));

            // 7. Cutout Foliage Graphics Pipeline (4.0 * vColor.a * tex.a < 0.375 discard; depth writing enabled)
            var cutoutPipelineDesc = new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleOverrideBlend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: true,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None,
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _sceneLayout, _textureLayout, _lightLayout },
                ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, cutoutShaders),
                Outputs = _outputs
            };
            _cutoutPipeline = factory.CreateGraphicsPipeline(cutoutPipelineDesc);
            _culledPipelines[_cutoutPipeline] = factory.CreateGraphicsPipeline(WithBackFaceCulling(cutoutPipelineDesc));
            AddWindVariants(factory, _cutoutPipeline, cutoutPipelineDesc, new ShaderSetDescription(new[] { vertexLayout, windLayout }, windCutoutShaders));

            // 7. Alpha-Blended Graphics Pipeline (for translucent water foam, decals, fog, surf)
            var blendPipelineDesc = new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleAlphaBlend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: false,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None,
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _sceneLayout, _textureLayout, _lightLayout },
                ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, blendShaders),
                Outputs = _outputs
            };
            _blendPipeline = factory.CreateGraphicsPipeline(blendPipelineDesc);
            _culledPipelines[_blendPipeline] = factory.CreateGraphicsPipeline(WithBackFaceCulling(blendPipelineDesc));
            AddWindVariants(factory, _blendPipeline, blendPipelineDesc, new ShaderSetDescription(new[] { vertexLayout, windLayout }, windBlendShaders));
            _zeroWindBuffer = factory.CreateBuffer(new BufferDescription((uint)(ZeroWindVertices * ZoneVertexPool.WindBytesPerVertex), BufferUsage.VertexBuffer));
            _gd.UpdateBuffer(_zeroWindBuffer, 0, new byte[ZeroWindVertices * ZoneVertexPool.WindBytesPerVertex]);
            
            // 8. Alpha-Blended Water Graphics Pipeline (translucent water surfaces with linear W-scaled depth bias)
            // Authored with VertexShaderWaterGlsl (z - 0.00025 * w) to cleanly win depth testing over shallow seabed
            // and eliminate distance z-fighting / dry sand patch holes.
            var waterPipelineDesc = new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleAlphaBlend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: false,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None,
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _sceneLayout, _textureLayout, _lightLayout },
                ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, waterShaders),
                Outputs = _outputs
            };
            _waterPipeline = factory.CreateGraphicsPipeline(waterPipelineDesc);

            // 9. Alpha-Blended Weather Sky & Celestial Discs Graphics Pipeline (dynamic clouds, sun, moon, stars)
            // Rendered at far plane depth (clipPos.w * 0.9998 / 0.9997) with depth write disabled and depth test LessEqual.
            var weatherSkyPipelineDesc = new GraphicsPipelineDescription
            {
                BlendState = BlendStateDescription.SingleAlphaBlend,
                DepthStencilState = new DepthStencilStateDescription(
                    depthTestEnabled: true,
                    depthWriteEnabled: false,
                    comparisonKind: ComparisonKind.LessEqual),
                RasterizerState = new RasterizerStateDescription(
                    cullMode: FaceCullMode.None,
                    fillMode: PolygonFillMode.Solid,
                    frontFace: FrontFace.Clockwise,
                    depthClipEnabled: true,
                    scissorTestEnabled: false),
                PrimitiveTopology = PrimitiveTopology.TriangleList,
                ResourceLayouts = new[] { _sceneLayout, _textureLayout },
                ShaderSet = new ShaderSetDescription(new[] { weatherSkyVertexLayout }, weatherSkyShaders),
                Outputs = _outputs
            };
            _weatherSkyPipeline = factory.CreateGraphicsPipeline(weatherSkyPipelineDesc);

            // 9b. Additive Weather Sky Pipeline (stars, sun, luminous celestial bodies)
            var weatherSkyAdditiveDesc = weatherSkyPipelineDesc;
            weatherSkyAdditiveDesc.BlendState = new BlendStateDescription(
                RgbaFloat.Black,
                new BlendAttachmentDescription(
                    blendEnabled: true,
                    sourceColorFactor: BlendFactor.One,
                    destinationColorFactor: BlendFactor.One,
                    colorFunction: BlendFunction.Add,
                    sourceAlphaFactor: BlendFactor.One,
                    destinationAlphaFactor: BlendFactor.One,
                    alphaFunction: BlendFunction.Add));
            _weatherSkyAdditivePipeline = factory.CreateGraphicsPipeline(weatherSkyAdditiveDesc);

            // 9c. Reverse-subtract Weather Sky Pipeline (Src_One_RevSub: premultiplied source darkens the sky, e.g. sunset cloud bands)
            var weatherSkyReverseSubtractDesc = weatherSkyPipelineDesc;
            weatherSkyReverseSubtractDesc.BlendState = new BlendStateDescription(
                RgbaFloat.Black,
                new BlendAttachmentDescription(
                    blendEnabled: true,
                    sourceColorFactor: BlendFactor.One,
                    destinationColorFactor: BlendFactor.One,
                    colorFunction: BlendFunction.ReverseSubtract,
                    sourceAlphaFactor: BlendFactor.One,
                    destinationAlphaFactor: BlendFactor.One,
                    alphaFunction: BlendFunction.ReverseSubtract));
            _weatherSkyReverseSubtractPipeline = factory.CreateGraphicsPipeline(weatherSkyReverseSubtractDesc);

            // 9e. World-space zone effect pipelines (sea surfaces): the weather-sky blend states with real depth, testing
            // against the scene and writing depth only when the generator's depth mask asks for it.
            var effectBlendStates = new[]
            {
                weatherSkyPipelineDesc.BlendState,
                weatherSkyAdditiveDesc.BlendState,
                weatherSkyReverseSubtractDesc.BlendState,
                // 3: a ground-coloured decal (op 0x8F, the footprint): modulate-2x over the ground, src x dst + dst x src.
                new BlendStateDescription(RgbaFloat.Black, new BlendAttachmentDescription(true,
                    BlendFactor.DestinationColor, BlendFactor.SourceColor, BlendFunction.Add, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add)),
                // 4: ground-coloured additive (op 0x8F, the foot puffs): the ground brightens by its own colour, dst x (1 + src).
                new BlendStateDescription(RgbaFloat.Black, new BlendAttachmentDescription(true,
                    BlendFactor.DestinationColor, BlendFactor.One, BlendFunction.Add, BlendFactor.Zero, BlendFactor.One, BlendFunction.Add))
            };
            for (int blend = 0; blend < effectBlendStates.Length; blend++)
            {
                for (int depthWrite = 0; depthWrite < 2; depthWrite++)
                {
                    var effectDesc = weatherSkyPipelineDesc;
                    effectDesc.BlendState = effectBlendStates[blend];
                    effectDesc.DepthStencilState = new DepthStencilStateDescription(
                        depthTestEnabled: true,
                        depthWriteEnabled: depthWrite == 1,
                        comparisonKind: ComparisonKind.LessEqual);
                    effectDesc.ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, zoneEffectShaders);
                    _effectPipelines[blend, depthWrite] = factory.CreateGraphicsPipeline(effectDesc);
                    for (int front = 0; front < 2; front++)
                    {
                        var culledDesc = effectDesc;
                        var raster = culledDesc.RasterizerState;
                        var frontFace = front == 0 ? ZoneFrontFace : ZoneFrontFace == FrontFace.Clockwise ? FrontFace.CounterClockwise : FrontFace.Clockwise;
                        culledDesc.RasterizerState = new RasterizerStateDescription(FaceCullMode.Back, raster.FillMode, frontFace,
                            raster.DepthClipEnabled, raster.ScissorTestEnabled);
                        _culledEffectPipelines[blend, depthWrite, front] = factory.CreateGraphicsPipeline(culledDesc);
                    }
                }
            }

            // 9f. Distortion Pipeline, heat haze (#603) and shifted copies (#882): quads blended over a copy of the scene, depth-tested, no depth write.
            var distortionDesc = weatherSkyPipelineDesc;
            Shader[] distortionShaders = factory.CreateFromSpirv(vsZoneEffectDesc,
                new ShaderDescription(ShaderStages.Fragment, Encoding.UTF8.GetBytes(ZoneShaders.FragmentShaderDistortionGlsl), "main"));
            _ownedShaders.AddRange(distortionShaders);
            distortionDesc.ShaderSet = new ShaderSetDescription(new[] { vertexLayout }, distortionShaders);
            _distortionPipeline = factory.CreateGraphicsPipeline(distortionDesc);

            // 9d. Lens-flare Pipeline: screen-space additive sprites drawn over the finished scene, no depth test
            var lensFlareDesc = weatherSkyAdditiveDesc;
            lensFlareDesc.DepthStencilState = DepthStencilStateDescription.Disabled;
            _lensFlarePipeline = factory.CreateGraphicsPipeline(lensFlareDesc);
            CreateAoeGuideResources(factory);

            _skyDomeRenderer = new SkyDomeRenderer(_gd, _sceneLayout, _outputs);
            _commandList = factory.CreateCommandList();
        }

        /// <summary>
        /// Shows a zone: its GPU copy is taken from the device's <see cref="ZoneResidencyCache"/> (#322), uploaded first
        /// when no window has it resident, and this renderer's simulation of it (emitters, routines, doors) resumes where it
        /// was or starts. Null shows the fallback scene.
        /// </summary>
        public void LoadZone(ZoneGeometry? zone, IReadOnlyDictionary<string, DecodedTexture>? textures = null)
        {
            ActivateZone(zone == null ? null : _shared.Zones.Acquire(zone, textures));
        }

        /// <summary>The resident zone on screen, or null for the fallback scene.</summary>
        public ResidentZone? ActiveResidentZone => _resident;

        /// <summary>
        /// Shows a resident zone, taking over the reference the caller acquired from <see cref="ZoneResidencyCache"/>
        /// (<see cref="ZoneResidencyCache.Acquire"/> or <see cref="ZoneResidencyCache.TryAcquireResident"/>) and giving
        /// back the previous zone's, so a switch between resident zones uploads nothing. Null shows the fallback scene.
        /// Call under the device lock.
        /// </summary>
        public void ActivateZone(ResidentZone? resident)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (resident is { IsDisposed: true }) throw new ObjectDisposedException(nameof(ResidentZone), $"Zone {resident.ZoneId} left the GPU before it was shown.");
            if (ReferenceEquals(resident, _resident))
            {
                // Already on screen: the caller's reference is not needed.
                _shared.Zones.Release(resident);
                return;
            }

            SaveRuntime();
            var previous = _resident;
            _resident = resident;
            var zone = resident?.Zone;
            LoadedZone = zone;
            _zoneSubmeshes = resident?.ZoneSubmeshes ?? new List<GpuSubmesh>();
            _platformSubmeshes = resident?.PlatformSubmeshes ?? new List<GpuSubmesh>();
            _doorSubmeshes = resident?.DoorSubmeshes ?? new List<GpuSubmesh>();
            _vesselSubmeshes = resident?.VesselSubmeshes ?? new List<GpuSubmesh>();
            DisposeSubAreaInteriors();
            ReleaseFurniture();
            _weatherSkySubmeshes = resident?.WeatherSkySubmeshes ?? new List<GpuWeatherSkySubmesh>();
            _effectSubmeshes = resident?.EffectSubmeshes ?? new List<GpuWeatherSkySubmesh>();
            _activeDecodedTextures = resident?.Textures;
            TotalVertices = resident?.TotalVertices ?? 0;

            bool resumed = false;
            ZoneRuntime runtime;
            if (resident == null)
            {
                runtime = new ZoneRuntime();
            }
            else if (_runtimes.TryGetValue(resident, out var kept))
            {
                runtime = kept;
                resumed = true;
            }
            else
            {
                runtime = CreateRuntime(resident.Zone);
                _runtimes[resident] = runtime;
            }
            ApplyRuntime(runtime);

            _entityRenderer?.ResetEnvironmentProbes();
            _lightSourceVisibility.Clear();
            _actorEffects.Clear();
            ClearWeaponEffects();
            ClearIndiAuras();
            ClearActionEffects();
            ResetFootEffects(zone);
            _subEnvironmentUniforms.Clear();
            _subEnvironmentActorLights.Clear();
            _effectEnvironments.Clear();
            _viewerFloorProbe = new Vector3(float.NaN);
            System.Threading.Volatile.Write(ref _publishedViewerFloor, -1);
            ResetZoneVisibility();
            var envWaterUv = zone?.EnvironmentData?.WaterUVScroll;
            _waterScrollVelocity = (envWaterUv.HasValue && envWaterUv.Value != Vector2.Zero)
                ? envWaterUv.Value
                : new Vector2(0.012f, -0.016f);

            if (previous != null) _shared.Zones.Release(previous);
            PruneRuntimes();

            if (resident != null)
            {
                GordianLog.Info(LogCategories.Graphics, $"Showing Zone {resident.ZoneId}: {_zoneSubmeshes.Count} zone submeshes, {_weatherSkySubmeshes.Count} weather sky submeshes and {_effectSubmeshes.Count} zone effect submeshes ({TotalVertices} vertices) resident on the GPU{(resumed ? ", its effects resumed" : string.Empty)}.");
            }
        }

        /// <summary>This renderer's simulation of one zone: what <see cref="ActivateZone"/> swaps with the zone.</summary>
        private sealed class ZoneRuntime
        {
            public Dictionary<WeatherSkyLayer, ZoneParticleEmitter> Emitters { get; } = new(ReferenceEqualityComparer.Instance);
            public Dictionary<ZoneEmitterTemplate, ZoneParticleEmitter> EmittersByTemplate { get; } = new(ReferenceEqualityComparer.Instance);
            public List<(WeatherSkyLayer Layer, ZoneParticleEmitter Emitter)> PointLights { get; } = new();
            public Dictionary<string, SubEnvironmentScene> SubEnvironmentScenes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
            public WeatherRoutinePlayer? WeatherRoutines { get; set; }
            public ZoneRoutinePlayer? MapRoutines { get; set; }
            public ushort MapRoutineZoneId { get; set; }
            public bool EmittersWarm { get; set; }
            public DoorAnimator? DoorAnimator { get; set; }
            public Dictionary<ZoneParticleEmitter, WeatherSkyLayer> AttachedLayers { get; } = new(ReferenceEqualityComparer.Instance);
            public Dictionary<ZoneParticleEmitter, AttachedBinding> AttachedBindings { get; } = new(ReferenceEqualityComparer.Instance);
            public DoorEffectTrigger? DoorEffects { get; set; }

            public void Dispose() => DisposeSubEnvironmentScenes(SubEnvironmentScenes);
        }

        private ZoneRuntime CreateRuntime(ZoneGeometry zone)
        {
            var runtime = new ZoneRuntime { SubEnvironmentScenes = CreateSubEnvironmentScenes(zone) };
            runtime.DoorAnimator = zone.DoorRoutines.Count > 0 ? new DoorAnimator(zone.DoorRoutines) : null;
            for (int i = 0; i < zone.EffectLayers.Count; i++)
            {
                var effectLayer = zone.EffectLayers[i];
                if (effectLayer.Emitter != null)
                {
                    runtime.Emitters[effectLayer] = new ZoneParticleEmitter(effectLayer.Emitter, seed: i);
                }
            }

            // Parents spawn into their child generators' emitters.
            var emittersByTemplate = runtime.EmittersByTemplate;
            foreach (var emitter in runtime.Emitters.Values) emittersByTemplate[emitter.Template] = emitter;
            foreach (var emitter in runtime.Emitters.Values)
            {
                emitter.ChildResolver = template => emittersByTemplate.TryGetValue(template, out var child) ? child : null;
            }
            runtime.WeatherRoutines = zone.WeatherRoutineGroups.Count > 0 ? new WeatherRoutinePlayer(zone.WeatherRoutineGroups) : null;
            runtime.MapRoutines = zone.MapRoutines.RoutineCount > 0 ? new ZoneRoutinePlayer(zone.MapRoutines) : null;
            if (runtime.MapRoutines != null) runtime.MapRoutines.GeneratorWithoutEmitterStarted += PostRoutineSound;
            runtime.MapRoutineZoneId = (ushort)zone.ZoneId;
            runtime.DoorEffects = zone.DoorDirectories.Count > 0 ? new DoorEffectTrigger(zone.DoorDirectories) : null;
            foreach (var (layer, emitter) in runtime.Emitters)
            {
                if (layer.PointLightSlot >= 0 && layer.PointLightSlot < PointLightTableLayout.Slots) runtime.PointLights.Add((layer, emitter));
                if (layer.IsActorAttached) runtime.AttachedLayers[emitter] = layer;
            }
            LogDoorEffects(zone.DoorDirectories.Count, runtime.AttachedLayers.Count, (ushort)zone.ZoneId);
            runtime.EmittersWarm = false;
            return runtime;
        }

        private void ApplyRuntime(ZoneRuntime runtime)
        {
            _runtime = runtime;
            _emitters = runtime.Emitters;
            _emittersByTemplate = runtime.EmittersByTemplate;
            _pointLights = runtime.PointLights;
            _subEnvironmentScenes = runtime.SubEnvironmentScenes;
            _weatherRoutines = runtime.WeatherRoutines;
            _mapRoutines = runtime.MapRoutines;
            _mapRoutineZoneId = runtime.MapRoutineZoneId;
            _emittersWarm = runtime.EmittersWarm;
            _doorAnimator = runtime.DoorAnimator;
            _attachedLayers = runtime.AttachedLayers;
            _attachedBindings = runtime.AttachedBindings;
            _doorEffects = runtime.DoorEffects;
        }

        /// <summary>Writes the zone's scalar simulation state back into its runtime before another zone is shown.</summary>
        private void SaveRuntime()
        {
            if (_runtime == null) return;
            _runtime.WeatherRoutines = _weatherRoutines;
            _runtime.MapRoutines = _mapRoutines;
            _runtime.MapRoutineZoneId = _mapRoutineZoneId;
            _runtime.EmittersWarm = _emittersWarm;
            _runtime.DoorAnimator = _doorAnimator;
        }

        /// <summary>Drops the runtimes of zones that left the GPU (the zone cache evicted them).</summary>
        private void PruneRuntimes()
        {
            List<ResidentZone>? gone = null;
            foreach (var resident in _runtimes.Keys)
            {
                if (resident.IsDisposed && !ReferenceEquals(resident, _resident)) (gone ??= new()).Add(resident);
            }
            if (gone == null) return;
            foreach (var resident in gone)
            {
                _runtimes[resident].Dispose();
                _runtimes.Remove(resident);
            }
        }

        /// <summary>
        /// A zone's GPU copy, shared by every viewport window on the device and kept by <see cref="ZoneResidencyCache"/>
        /// (#322): vertex and index buffers of its placed submeshes, moving platforms and door leaves, its Section 0x05
        /// generator meshes, and its textures (uploaded with it). Never changed once built; the per-window simulation of
        /// the zone (emitters, routines) lives in each renderer.
        /// </summary>
        public sealed class ResidentZone : IDisposable
        {
            private ResidentZone(ZoneGeometry zone, IReadOnlyDictionary<string, DecodedTexture>? textures, int generation)
            {
                Zone = zone;
                Textures = textures;
                Generation = generation;
            }

            public ZoneGeometry Zone { get; }
            public int ZoneId => Zone.ZoneId;
            public IReadOnlyDictionary<string, DecodedTexture>? Textures { get; }

            /// <summary>The ResourceManager cache generation the zone was read under (a VFS reload makes it stale).</summary>
            public int Generation { get; }
            internal List<GpuSubmesh> ZoneSubmeshes { get; } = new();
            internal List<GpuSubmesh> PlatformSubmeshes { get; } = new();
            internal List<GpuSubmesh> DoorSubmeshes { get; } = new();
            internal List<GpuSubmesh> VesselSubmeshes { get; } = new();
            internal List<GpuWeatherSkySubmesh> WeatherSkySubmeshes { get; } = new();
            internal List<GpuWeatherSkySubmesh> EffectSubmeshes { get; } = new();
            public int TotalVertices { get; private set; }

            /// <summary>The <see cref="ZoneVertexPool"/> chunks the zone's submeshes share (#735).</summary>
            public int SharedVertexChunks => _vertexPool?.ChunkCount ?? 0;

            /// <summary>GPU memory held: buffers and the textures uploaded with the zone.</summary>
            public long Bytes { get; private set; }

            /// <summary>How long the upload took (milliseconds, device lock waits included).</summary>
            public double BuildMilliseconds { get; private set; }
            public bool IsDisposed { get; private set; }

            /// <summary>Submeshes uploaded per hold of the device lock, so other windows draw between chunks.</summary>
            private const int GroupsPerChunk = 256;

            /// <summary>Textures uploaded per hold of the device lock.</summary>
            private const int TexturesPerChunk = 8;

            /// <summary>
            /// Uploads a zone (any thread): the device lock is taken per chunk of submeshes, generator layers and textures.
            /// Every texture of the zone is uploaded here, so the first frame after a switch does not upload them one by one.
            /// </summary>
            internal static ResidentZone Build(GpuSharedResources shared, ZoneGeometry zone, IReadOnlyDictionary<string, DecodedTexture>? textures, int generation)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var resident = new ResidentZone(zone, textures, generation);
                try
                {
                    resident.Upload(shared);
                }
                catch
                {
                    // With the device disposed meanwhile its buffers went with it: freeing them again would fault.
                    lock (shared.GpuLock) if (!shared.IsDisposed) resident.Dispose();
                    throw;
                }
                resident.BuildMilliseconds = watch.Elapsed.TotalMilliseconds;
                GordianLog.Info(LogCategories.Graphics, $"Uploaded Zone {zone.ZoneId} to the GPU in {resident.BuildMilliseconds:F0} ms: {resident.ZoneSubmeshes.Count} zone submeshes, {resident.WeatherSkySubmeshes.Count} weather sky submeshes, {resident.EffectSubmeshes.Count} zone effect submeshes ({resident.TotalVertices} vertices, {resident.SharedVertexChunks} shared vertex chunks), {textures?.Count ?? 0} textures, {resident.Bytes >> 20} MB.");
                return resident;
            }

            private void Upload(GpuSharedResources shared)
            {
                var zone = Zone;
                var gd = shared.Device;
                var factory = gd.ResourceFactory;
                int vertCount = 0;
                long bytes = 0;

                var allGroups = new List<(MeshGroup Group, string PlatformId, string DoorId, DoorLeaf? Leaf, bool Vessel)>(zone.MeshGroups.Count);
                foreach (var group in zone.MeshGroups) allGroups.Add((group, string.Empty, string.Empty, null, false));
                foreach (var (platformId, parts) in zone.MovingPlatformGroups)
                {
                    foreach (var part in parts) allGroups.Add((part, platformId, string.Empty, null, false));
                }
                foreach (var (doorId, leaves) in zone.DoorLeaves)
                {
                    foreach (var leaf in leaves)
                    {
                        foreach (var part in leaf.Submeshes) allGroups.Add((part, string.Empty, doorId, leaf, false));
                    }
                }
                // A voyage zone's vessel, drawn in the passengers' frame while the scenery moves (#403).
                if (zone.Vessel is { IsVoyage: true } vesselData)
                {
                    foreach (var group in vesselData.MeshGroups) allGroups.Add((group, string.Empty, string.Empty, null, true));
                }

                _batchPool = new BatchVertexPool(gd);
                _indexPool = new IndexPool(gd);

                // A placement with a blended decal keeps its own buffers: the decal composites over the placement's other
                // submeshes, which must be drawn just before it, in authored order (#606 round 2).
                var decalRecords = new HashSet<int>();
                foreach (var (group, platformId, doorId, _, vessel) in allGroups)
                {
                    if (!vessel && platformId.Length == 0 && doorId.Length == 0 && group.IsBlend && group.Visibility.Record >= 0
                        && !(group.IsWater || ZoneDefDecoder.IsWaterSurface(group.IsBlend, group.Name, group.TextureName)))
                        decalRecords.Add(group.Visibility.Record);
                }

                // Every submesh the batch pool does not take shares a vertex chunk with its neighbours in authored order
                // (ZoneVertexPool, #735), so a run of draws binds its vertex buffer once: planned first, so each chunk is
                // created at its exact size.
                _vertexPool = new ZoneVertexPool();
                var slots = new ZoneVertexPool.Slot[allGroups.Count];
                for (int i = 0; i < allGroups.Count; i++)
                {
                    var (group, platformId, doorId, _, vessel) = allGroups[i];
                    if (group.Vertices.Length == 0 || group.Indices.Length == 0) continue;
                    if (IsBatchPooled(group, IsBatchable(group, platformId, doorId, vessel, decalRecords))) continue;
                    slots[i] = _vertexPool.Reserve(group.Vertices.Length, HasWind(group));
                }

                for (int start = 0; start < allGroups.Count; start += GroupsPerChunk)
                {
                    lock (shared.GpuLock)
                    {
                        shared.ThrowIfDisposed(); // the last window closed meanwhile: the device is gone
                        int end = Math.Min(allGroups.Count, start + GroupsPerChunk);
                        for (int i = start; i < end; i++)
                        {
                            var (group, platformId, doorId, leaf, vessel) = allGroups[i];
                            if (group.Vertices.Length == 0 || group.Indices.Length == 0) continue;

                            bool batchable = IsBatchable(group, platformId, doorId, vessel, decalRecords);
                            var submesh = UploadSubmesh(shared, group, platformId, doorId, leaf, batchPool: batchable ? _batchPool : null, indexPool: _indexPool,
                                vertexPool: _vertexPool, vertexSlot: slots[i]);
                            (vessel ? VesselSubmeshes : doorId.Length > 0 ? DoorSubmeshes : platformId.Length > 0 ? PlatformSubmeshes : ZoneSubmeshes).Add(submesh);
                            vertCount += group.Vertices.Length;
                            bytes += (submesh.OwnsVertexBuffer ? submesh.VertexBuffer.SizeInBytes : 0) + (submesh.OwnsIndexBuffer ? submesh.IndexBuffer.SizeInBytes : 0);
                        }
                    }
                }

                // Stream Section 0x05 / WeatherSky dynamic cloud layers and celestial discs
                foreach (var layer in zone.WeatherSkyLayers)
                {
                    lock (shared.GpuLock) { shared.ThrowIfDisposed(); vertCount += UploadGeneratorLayer(shared, layer, WeatherSkySubmeshes); }
                }
                if (WeatherSkySubmeshes.Count > 0)
                {
                    // Painter's order: sky generators draw in authored DAT order within their weather (the daytime sun glow
                    // precedes the clouds that veil it); stable, so each layer keeps its submesh order.
                    var authoredOrder = WeatherSkySubmeshes.OrderBy(s => s.Layer.AuthoredOrder).ToList();
                    WeatherSkySubmeshes.Clear();
                    WeatherSkySubmeshes.AddRange(authoredOrder);
                }

                // Stream world-space zone effects (sea surfaces, and the meshes of surf / wave-crest particle emitters)
                foreach (var effectLayer in zone.EffectLayers)
                {
                    lock (shared.GpuLock) { shared.ThrowIfDisposed(); vertCount += UploadGeneratorLayer(shared, effectLayer, EffectSubmeshes); }
                }
                foreach (var mesh in WeatherSkySubmeshes.Concat(EffectSubmeshes))
                {
                    bytes += mesh.VertexBuffer.SizeInBytes + mesh.IndexBuffer.SizeInBytes + mesh.UniformBuffer.SizeInBytes;
                }

                if (Textures != null)
                {
                    var all = Textures.Values.Where(t => t != null).ToList();
                    for (int start = 0; start < all.Count; start += TexturesPerChunk)
                    {
                        lock (shared.GpuLock)
                        {
                            shared.ThrowIfDisposed(); // the last window closed meanwhile: the device is gone
                            for (int i = start; i < Math.Min(all.Count, start + TexturesPerChunk); i++)
                            {
                                shared.ZoneTextures.GetOrCreateResourceSet(all[i]);
                                bytes += GpuTextureCache.UploadBytes(all[i]);
                            }
                        }
                    }
                }

                TotalVertices = vertCount;
                Bytes = bytes + _vertexPool.Bytes + _batchPool.Bytes + _indexPool.Bytes;
            }

            /// <summary>
            /// Whether a submesh may join a static batch: only the scenery (platforms, doors and a voyage's vessel move with
            /// their own transforms), and only placements without a decal.
            /// </summary>
            private static bool IsBatchable(MeshGroup group, string platformId, string doorId, bool vessel, HashSet<int> decalRecords) =>
                !vessel && doorId.Length == 0 && platformId.Length == 0 && group.Visibility.Record >= 0 && !decalRecords.Contains(group.Visibility.Record);

            /// <summary>Frees the buffers (call under the device lock); the textures are the cache's to evict.</summary>
            public void Dispose()
            {
                if (IsDisposed) return;
                IsDisposed = true;
                foreach (var submesh in ZoneSubmeshes) submesh.Dispose();
                foreach (var submesh in PlatformSubmeshes) submesh.Dispose();
                foreach (var submesh in DoorSubmeshes) submesh.Dispose();
                foreach (var submesh in VesselSubmeshes) submesh.Dispose();
                foreach (var mesh in WeatherSkySubmeshes) mesh.Dispose();
                foreach (var mesh in EffectSubmeshes) mesh.Dispose();
                _vertexPool?.Dispose();
                _batchPool?.Dispose();
                _indexPool?.Dispose();
            }

            private ZoneVertexPool? _vertexPool;
            private BatchVertexPool? _batchPool;
            private IndexPool? _indexPool;
        }

        /// <summary>
        /// The vertices of a zone's submeshes that <see cref="BatchVertexPool"/> does not take (#735): the big terrain pieces,
        /// decals, swaying meshes, platforms, doors and a voyage's vessel, in shared chunks of up to
        /// <see cref="BatchVertexPool.ChunkVertices"/> vertices filled in authored order, each submesh's indices rebased into
        /// its chunk. A run of draws then binds one vertex buffer instead of one per submesh: with a buffer each, binding
        /// them was 16 % of the Vulkan render thread and 10 % of D3D11's looking down Konschtat's valley at the Extended
        /// distance (#735 round 2 profile). Swaying meshes fill chunks of their own, each with a parallel wind buffer holding
        /// a vertex's wind offsets at the same vertex index, so the chunk's members bind it at offset 0 too (it replaces
        /// #606 round 1's wind pool: one wind buffer per submesh, 16,114 in La Theine Plateau, had cost about 0.8 ms of CPU
        /// a frame in the D3D11 driver whether or not they were drawn). Chunks are
        /// planned (<see cref="Reserve"/>) before any is created, so each is made at its exact size and the pool holds the
        /// same bytes the per-submesh buffers did.
        /// </summary>
        internal sealed class ZoneVertexPool : IDisposable
        {
            /// <summary>One wind offset (three 32-bit floats) and the placement's cycle offset (one).</summary>
            public const int WindBytesPerVertex = 16;

            /// <summary>Where a submesh's vertices go: its chunk and first vertex; the default is no place (<see cref="Reserved"/> false).</summary>
            public readonly record struct Slot(int Chunk, int FirstVertex, bool Reserved);

            private readonly List<(int Vertices, bool Sway)> _plan = new();
            private readonly List<(DeviceBuffer Vertices, DeviceBuffer? Wind)?> _chunks = new();
            private int _openStill = -1, _openSway = -1;

            /// <summary>Bytes held by the chunks created so far.</summary>
            public long Bytes { get; private set; }

            /// <summary>Chunks planned.</summary>
            public int ChunkCount => _plan.Count;

            /// <summary>
            /// Plans a place for a submesh of <paramref name="vertices"/> vertices, after the last one of its kind (still or
            /// swaying); a new chunk when it does not fit. Call for every submesh before the first <see cref="Write"/>.
            /// </summary>
            public Slot Reserve(int vertices, bool sway)
            {
                ref int open = ref sway ? ref _openSway : ref _openStill;
                if (open < 0 || _plan[open].Vertices + vertices > BatchVertexPool.ChunkVertices)
                {
                    open = _plan.Count;
                    _plan.Add((0, sway));
                    _chunks.Add(null);
                }
                int first = _plan[open].Vertices;
                _plan[open] = (first + vertices, sway);
                return new Slot(open, first, true);
            }

            /// <summary>
            /// Copies a submesh's vertices (and wind offsets, for a swaying chunk) to its planned place: the chunk's vertex
            /// and wind buffers. Call under the device lock.
            /// </summary>
            public (DeviceBuffer Vertices, DeviceBuffer? Wind) Write(GraphicsDevice gd, Slot slot, MeshVertex[] vertices, Vector4[]? wind)
            {
                var chunk = _chunks[slot.Chunk] ??= Create(gd, _plan[slot.Chunk]);
                gd.UpdateBuffer(chunk.Vertices, (uint)(slot.FirstVertex * 36), vertices);
                if (wind != null) gd.UpdateBuffer(chunk.Wind!, (uint)(slot.FirstVertex * WindBytesPerVertex), wind);
                return chunk;
            }

            private (DeviceBuffer, DeviceBuffer?) Create(GraphicsDevice gd, (int Vertices, bool Sway) plan)
            {
                var factory = gd.ResourceFactory;
                var vertices = factory.CreateBuffer(new BufferDescription((uint)(plan.Vertices * 36), BufferUsage.VertexBuffer));
                var wind = plan.Sway ? factory.CreateBuffer(new BufferDescription((uint)(plan.Vertices * WindBytesPerVertex), BufferUsage.VertexBuffer)) : null;
                Bytes += vertices.SizeInBytes + (wind?.SizeInBytes ?? 0);
                return (vertices, wind);
            }

            public void Dispose()
            {
                foreach (var chunk in _chunks)
                {
                    if (chunk is not { } created) continue;
                    created.Vertices.Dispose();
                    created.Wind?.Dispose();
                }
                _chunks.Clear();
            }
        }

        /// <summary>
        /// A zone's 16-bit indices in a few shared index buffers (#606 round 4): consecutive submeshes in authored order
        /// share one, so pass 1 rebinds the index buffer only when it changes, not for every draw (binding each submesh's
        /// own was about 14 % of the render thread looking down Konschtat's valley).
        /// </summary>
        internal sealed class IndexPool : IDisposable
        {
            /// <summary>Indices per buffer: 4 MB.</summary>
            public const int BufferIndices = 2 << 20;

            private readonly GraphicsDevice _gd;
            private readonly List<DeviceBuffer> _buffers = new();
            private DeviceBuffer? _current;
            private int _used;

            public IndexPool(GraphicsDevice gd) => _gd = gd;

            /// <summary>Bytes held by the buffers.</summary>
            public long Bytes { get; private set; }

            /// <summary>Copies a submesh's indices into a buffer: the buffer and the first index. Call under the device lock.</summary>
            public (DeviceBuffer Buffer, uint First) Add(ushort[] indices)
            {
                if (_current == null || _used + indices.Length > _current.SizeInBytes / sizeof(ushort))
                {
                    int size = Math.Max(BufferIndices, indices.Length);
                    _current = _gd.ResourceFactory.CreateBuffer(new BufferDescription((uint)(size * sizeof(ushort)), BufferUsage.IndexBuffer));
                    _buffers.Add(_current);
                    Bytes += _current.SizeInBytes;
                    _used = 0;
                }
                uint first = (uint)_used;
                _gd.UpdateBuffer(_current, first * sizeof(ushort), indices);
                _used += indices.Length;
                return (_current, first);
            }

            public void Dispose()
            {
                foreach (var buffer in _buffers) buffer.Dispose();
                _buffers.Clear();
            }
        }

        /// <summary>
        /// The vertices of a zone's small still submeshes (#606 round 2) in shared vertex buffers of up to
        /// <see cref="ChunkVertices"/> vertices, so a frame can draw all the visible ones of a chunk that share a pipeline,
        /// texture and light set in one call (<see cref="FlushBatches"/>). Konschtat Highlands looking down the valley from
        /// (-227.63, 70.98, 769.83) draws 5,300 submeshes, 2,371 of them two-triangle flower quads (<c>_con_han</c>).
        /// </summary>
        internal sealed class BatchVertexPool : IDisposable
        {
            /// <summary>Vertices per chunk: as many as a 16-bit index reaches (and <see cref="ZeroWindVertices"/> covers).</summary>
            public const int ChunkVertices = 65536;

            /// <summary>
            /// The largest submesh pooled (indices): small props, flowers and grass, not the big terrain pieces, which gain
            /// little from sharing a call. Konschtat's valley view: 4,300 of 5,325 pass 1 draws are at most 3,072 indices.
            /// </summary>
            public const int MaxIndices = 3072;

            private readonly GraphicsDevice _gd;
            private readonly List<DeviceBuffer> _chunks = new();
            private DeviceBuffer? _current;
            private int _used;

            public BatchVertexPool(GraphicsDevice gd) => _gd = gd;

            /// <summary>Bytes held by the chunks.</summary>
            public long Bytes { get; private set; }

            /// <summary>Copies a submesh's vertices into a chunk: the chunk and the first vertex. Call under the device lock.</summary>
            public (DeviceBuffer Chunk, int FirstVertex) Add(MeshVertex[] vertices)
            {
                if (_current == null || _used + vertices.Length > ChunkVertices)
                {
                    _current = _gd.ResourceFactory.CreateBuffer(new BufferDescription((uint)(ChunkVertices * 36), BufferUsage.VertexBuffer));
                    _chunks.Add(_current);
                    Bytes += _current.SizeInBytes;
                    _used = 0;
                }
                int first = _used;
                _gd.UpdateBuffer(_current, (uint)(first * 36), vertices);
                _used += vertices.Length;
                return (_current, first);
            }

            public void Dispose()
            {
                foreach (var chunk in _chunks) chunk.Dispose();
                _chunks.Clear();
            }
        }

        /// <summary>
        /// Uploads one placed zone submesh (vertex and 16-bit index buffers, its point-light references). Call under the
        /// device lock.
        /// </summary>
        internal static GpuSubmesh UploadSubmesh(GpuSharedResources shared, MeshGroup group, string platformId = "", string doorId = "", DoorLeaf? leaf = null,
            int[]? pointLightSlots = null, BatchVertexPool? batchPool = null, IndexPool? indexPool = null,
            ZoneVertexPool? vertexPool = null, ZoneVertexPool.Slot vertexSlot = default)
        {
            pointLightSlots ??= group.PointLightSlots;
            var gd = shared.Device;
            var factory = gd.ResourceFactory;
            bool isFoliage = IsFoliageGroup(group);
            bool isWater = IsWaterGroup(group);
            bool hasWind = HasWind(group);

            // A swaying mesh (#606) carries its wind offsets in a second stream, each vertex's with the placement's point of
            // the gust: every mesh of a placement sways together, placements each at their own point.
            Vector4[]? wind = null;
            if (hasWind)
            {
                var windDeltas = group.WindDeltas!;
                float phase = ZoneWind.PlacementPhase(group.Visibility.IsUnplaced ? (group.MinBounds + group.MaxBounds) * 0.5f : group.Visibility.Origin);
                wind = new Vector4[windDeltas.Length];
                for (int w = 0; w < wind.Length; w++) wind[w] = new Vector4(windDeltas[w], phase);
            }

            // A small still opaque or alpha-tested submesh shares a vertex chunk with others like it, its indices rebased
            // into the chunk, so pass 1 can draw it with them in one call (#606 round 2). The zone's others share chunks
            // of the zone's vertex pool, swaying ones with their wind offsets alongside (#735).
            DeviceBuffer vb;
            DeviceBuffer? windBuffer = null;
            int firstVertex = 0;
            bool pooled = batchPool != null && IsBatchPooled(group, batchable: true);
            bool zonePooled = !pooled && vertexPool != null && vertexSlot.Reserved;
            if (pooled)
            {
                (vb, firstVertex) = batchPool!.Add(group.Vertices);
            }
            else if (zonePooled)
            {
                (vb, windBuffer) = vertexPool!.Write(gd, vertexSlot, group.Vertices, wind);
                firstVertex = vertexSlot.FirstVertex;
            }
            else
            {
                vb = factory.CreateBuffer(new BufferDescription(
                    (uint)(group.Vertices.Length * 36),
                    BufferUsage.VertexBuffer));
                gd.UpdateBuffer(vb, 0, group.Vertices);
            }

            // Convert int[] indices to ushort[]
            var ushortIndices = new ushort[group.Indices.Length];
            for (int idx = 0; idx < group.Indices.Length; idx++)
            {
                ushortIndices[idx] = (ushort)(group.Indices[idx] + firstVertex);
            }

            DeviceBuffer ib;
            uint indexStart = 0;
            if (indexPool != null)
            {
                (ib, indexStart) = indexPool.Add(ushortIndices);
            }
            else
            {
                ib = factory.CreateBuffer(new BufferDescription(
                    (uint)(ushortIndices.Length * sizeof(ushort)),
                    BufferUsage.IndexBuffer));
                gd.UpdateBuffer(ib, 0, ushortIndices);
            }

            // A swaying mesh's bounds grow by its largest wind offset, so frustum culling never drops a leaf leaning out of
            // the authored box. A zone-pooled one reads its chunk's wind buffer at its rebased vertex index (offset 0); a
            // submesh uploaded on its own gets a buffer of its own.
            Vector3 minBounds = group.MinBounds, maxBounds = group.MaxBounds;
            if (wind != null)
            {
                if (!zonePooled)
                {
                    windBuffer = factory.CreateBuffer(new BufferDescription((uint)(wind.Length * ZoneVertexPool.WindBytesPerVertex), BufferUsage.VertexBuffer));
                    gd.UpdateBuffer(windBuffer, 0, wind);
                }
                var reach = Vector3.Zero;
                foreach (var d in group.WindDeltas!) reach = Vector3.Max(reach, Vector3.Abs(d));
                minBounds -= reach;
                maxBounds += reach;
            }

            DeviceBuffer? lightRefs = null;
            ResourceSet? lightSet = null;
            if (pointLightSlots.Length > 0)
            {
                lightRefs = shared.CreateLightRefsBuffer(pointLightSlots);
                lightSet = factory.CreateResourceSet(new ResourceSetDescription(shared.LightLayout, shared.LightTableBuffer, lightRefs));
            }

            return new GpuSubmesh
            {
                PlatformId = platformId,
                DoorId = doorId,
                DoorPart = leaf?.Part ?? 0,
                DoorPlacement = leaf?.Placement ?? default,
                LightRefsBuffer = lightRefs,
                LightSet = lightSet,
                Name = group.Name,
                TextureName = group.TextureName,
                VertexBuffer = vb,
                OwnsVertexBuffer = !pooled && !zonePooled,
                BatchIndices = pooled ? ushortIndices : null,
                IndexBuffer = ib,
                IndexCount = (uint)ushortIndices.Length,
                IndexStart = indexStart,
                OwnsIndexBuffer = indexPool == null,
                MinBounds = minBounds,
                MaxBounds = maxBounds,
                WindBuffer = windBuffer,
                WindOffset = 0,
                OwnsWindBuffer = !zonePooled,
                IsBlend = group.IsBlend,
                NoCull = group.NoCull,
                IsFoliage = isFoliage,
                IsWater = isWater,
                UVScroll = group.UVScroll,
                EnvironmentId = group.EnvironmentId,
                SubAreaLink = group.SubAreaLink,
                Visibility = group.Visibility
            };
        }

        private static bool IsFoliageGroup(MeshGroup group) => group.IsAlphaTested;

        private static bool IsWaterGroup(MeshGroup group) => group.IsWater || ZoneDefDecoder.IsWaterSurface(group.IsBlend, group.Name, group.TextureName);

        /// <summary>Whether a mesh carries wind offsets for every vertex (#606).</summary>
        private static bool HasWind(MeshGroup group) => group.WindDeltas is { } wind && wind.Length == group.Vertices.Length;

        /// <summary>
        /// Whether a submesh goes in <see cref="BatchVertexPool"/>: a small still opaque or alpha-tested one of a placement
        /// that may batch (<paramref name="batchable"/>).
        /// </summary>
        private static bool IsBatchPooled(MeshGroup group, bool batchable) =>
            batchable && !HasWind(group) && group.UVScroll == Vector2.Zero && group.Indices.Length <= BatchVertexPool.MaxIndices
            && group.Vertices.Length <= BatchVertexPool.ChunkVertices
            && ZoneSubmeshPasses.Classify(group.IsBlend, IsFoliageGroup(group), IsWaterGroup(group)) is ZoneSubmeshPass.Opaque or ZoneSubmeshPass.Cutout;

        /// <summary>
        /// Uploads a Section 0x05 generator layer's meshes (sky layer or world effect), one GPU submesh with its own
        /// uniform buffer per mesh group. Returns the number of vertices streamed. Call under the device lock.
        /// </summary>
        private static int UploadGeneratorLayer(GpuSharedResources shared, WeatherSkyLayer layer, List<GpuWeatherSkySubmesh> target, IReadOnlyDictionary<string, DecodedTexture>? textures = null)
        {
            var gd = shared.Device;
            var factory = gd.ResourceFactory;
            int vertCount = 0;
            for (int g = 0; g < layer.MeshGroups.Count; g++)
            {
                var group = layer.MeshGroups[g];
                if (group.Vertices.Length == 0 || group.Indices.Length == 0) continue;

                // A weighted mesh's vertices are rewritten for every particle it draws.
                var morph = layer.WeightedMesh;
                var vb = factory.CreateBuffer(new BufferDescription(
                    (uint)(group.Vertices.Length * 36),
                    morph != null ? BufferUsage.VertexBuffer | BufferUsage.Dynamic : BufferUsage.VertexBuffer));
                gd.UpdateBuffer(vb, 0, group.Vertices);

                var ushortIndices = new ushort[group.Indices.Length];
                for (int idx = 0; idx < group.Indices.Length; idx++)
                {
                    ushortIndices[idx] = (ushort)group.Indices[idx];
                }

                var ib = factory.CreateBuffer(new BufferDescription(
                    (uint)(ushortIndices.Length * sizeof(ushort)),
                    BufferUsage.IndexBuffer));
                gd.UpdateBuffer(ib, 0, ushortIndices);

                var ub = factory.CreateBuffer(new BufferDescription(
                    ZoneSceneUniform.SizeInBytes,
                    BufferUsage.UniformBuffer | BufferUsage.Dynamic));
                var rSet = factory.CreateResourceSet(new ResourceSetDescription(shared.SceneLayout, ub));

                float radiusSquared = 0.0f;
                Matrix4x4 placed = LayerPlacement(layer);
                Vector3 worldMin = new(float.MaxValue), worldMax = new(float.MinValue);
                foreach (var vertex in group.Vertices)
                {
                    radiusSquared = MathF.Max(radiusSquared, vertex.Position.LengthSquared());
                    Vector3 world = Vector3.Transform(vertex.Position, placed);
                    worldMin = Vector3.Min(worldMin, world);
                    worldMax = Vector3.Max(worldMax, world);
                }
                // Morph weights can reach past a target (51328's uw starts at 1.5 / -0.5): cull on twice the farthest one.
                if (morph != null) radiusSquared = MathF.Pow(2.0f * morph.BoundingRadius(), 2.0f);

                target.Add(new GpuWeatherSkySubmesh
                {
                    Name = group.Name,
                    LayerName = layer.Name,
                    WeatherId = layer.WeatherId,
                    IsCelestial = layer.IsCelestial,
                    AttachType = layer.AttachType,
                    UVScroll = layer.UVScroll,
                    BasePosition = layer.Position,
                    Scale = layer.Scale,
                    FollowCamera = layer.FollowCamera,
                    TextureName = group.TextureName,
                    Layer = layer,
                    CardIndex = layer.IsSpriteSheet || layer.IsLensFlare ? g : -1,
                    NoCull = group.NoCull,
                    Textures = textures,
                    BoundingRadius = MathF.Sqrt(radiusSquared),
                    WorldMin = worldMin,
                    WorldMax = worldMax,
                    Morph = morph,
                    MorphVertices = morph != null ? new MeshVertex[group.Vertices.Length] : null,
                    VertexBuffer = vb,
                    IndexBuffer = ib,
                    UniformBuffer = ub,
                    ResourceSet = rSet,
                    IndexCount = (uint)ushortIndices.Length
                });

                vertCount += group.Vertices.Length;
            }
            return vertCount;
        }

        /// <summary>
        /// Renders one frame of the 3D zone terrain with lighting and fog.
        /// </summary>
        public void Render(
            ViewportCamera camera,
            ZoneEnvironmentSettings environment,
            float deltaSeconds,
            uint width,
            uint height,
            IEnumerable<WorldEntity>? entities = null,
            ResourceManager? resourceManager = null,
            uint localPlayerServerId = 0,
            bool isLocalPlayerEngaged = false,
            Vector3? localPlayerDisplayPos = null,
            bool present = true,
            Framebuffer? targetFramebuffer = null,
            bool isLocalPlayerKnockoutHeld = false)
        {
            _renderHeight = Math.Max(height, 1u);
            if (_disposed || _gd == null || (targetFramebuffer == null && _gd.MainSwapchain == null)) return;

            // 1. Update Uniform Buffer
            float aspect = Math.Max(0.1f, (float)width / Math.Max(1, height));
            camera.AspectRatio = aspect;
            _cloudAccumulatedTime += deltaSeconds;

            // A voyage zone moves its scenery past the vessel (#403); everything drawn with the scene uniform's World moves with it.
            _sceneryTransform = LoadedZone?.Vessel is { IsVoyage: true } vesselZone && VoyagePositionOverride is { } pinned &&
                                vesselZone.Routes.Find(r => r.Name == pinned.Route) is { } pinnedRoute
                ? VoyageSchedule.SceneryTransform(new VoyagePosition(pinnedRoute, pinned.Progress, pinned.Reversed))
                : LoadedZone?.Vessel is { IsVoyage: true }
                ? VoyageSchedule.GetSceneryTransform(LoadedZone, VoyageClockOverride ?? World?.Clock.GetEarthSecondsSinceEpoch(DateTime.UtcNow) ?? VanaTime.GetEarthSecondsSinceEpoch(DateTime.UtcNow),
                    VoyageClockOverride == null ? World?.ZoneLoginInfo?.ShipRun : null)
                : Matrix4x4.Identity;
            // The sky, its sun and the sunlight turn with the scenery (#936).
            environment.SetSkyTurn(_sceneryTransform);
            _skyTurn = environment.SkyTurn;

            float fogFar = (environment.FogEnabled && environment.FogEnd > environment.FogStart) ? environment.FogEnd : -1.0f;
            float fogRange = Math.Max(0.001f, fogFar - environment.FogStart);
            var sceneUniform = new ZoneSceneUniform
            {
                World = Matrix4x4.Identity,
                View = camera.ViewMatrix,
                Projection = camera.ProjectionMatrix,
                SunDirection = new Vector4(environment.SunDirection, 0.0f),
                SunColor = new Vector4(environment.SunColor, 1.0f),
                AmbientColor = new Vector4(environment.AmbientColor, 1.0f),
                FogColor = environment.FogColor,
                FogParams = new Vector4(environment.FogStart, fogFar, 1.0f / fogRange, environment.FogDensity),
                EyePosition = new Vector4(camera.Position, 1.0f),
                WeatherParams = Vector4.Zero,
                MoonColor = new Vector4(environment.MoonColor, 1.0f),
                // TerrainTone.z carries the wind clock's phase; each swaying placement adds its own offset (#606).
                TerrainTone = new Vector4(TerrainTone.X, TerrainTone.Y, ZoneWind.CyclePhase(_cloudAccumulatedTime), TerrainTone.W)
            };

            sceneUniform.World = _sceneryTransform;
            ResolveShownInteriors();
            // The lens the frame is drawn with: an event's or a /campose pose's own, not the orbit's (#766).
            UpdateZoneVisibility(camera.Position, environment, camera.ViewFieldOfView, height);

            // 2. Select submesh list (loaded zone or fallback scene)
            // A cutscene stage zone draws only what it places (#459: stage zone 542, Lower Delkfutt's Tower event 37, places
            // nothing; its sea is the scene file's), never the fallback scene, ground plane or ocean.
            bool bareStage = IsStageZone(LoadedZone);
            var activeSubmeshes = _zoneSubmeshes.Count > 0 || bareStage ? _zoneSubmeshes : _fallbackSubmeshes;

            // 3. Record Render Commands
            // A cutscene (the event holds the camera or plays a shot) draws the scene offscreen for its blur and
            // cross-dissolve (#205): both need the frame before.
            var finalTarget = targetFramebuffer ?? _gd.SwapchainFramebuffer;
            // The render scale (#410): a scene of another size than the target draws offscreen and is resampled last.
            var renderSize = RenderScale == 1.0f
                ? new RenderSize(finalTarget.Width, finalTarget.Height, 1.0f)
                : Gordian.App.Graphics.RenderScale.RenderSize(finalTarget.Width, finalTarget.Height, RenderScale,
                    _maxTextureSize ??= SceneScaler.MaxTextureSizeOf(_gd));
            // Sharpening (#742) reads the scene offscreen too, through the same resample: at Native a copy plus CAS.
            float sharpness = SceneScaler.SnapSharpness(Sharpness);
            bool scaled = !renderSize.IsNative || sharpness > 0f;
            LastRenderSize = renderSize;
            if (scaled) _scaler ??= new SceneScaler(_gd, finalTarget.OutputDescription, _uploads.DisposeLater);
            else if (_scaler != null)
            {
                // Back at Native without sharpening nothing of the render scale stays: its targets (up to 265 MB at 2.0 of 4K) are freed once the
                // frames still drawing into them are finished.
                _scaler.Dispose();
                _scaler = null;
            }
            // Screen-space sizes in the scene (the heat haze's offsets) are in the scene's own pixels.
            if (scaled) _renderHeight = renderSize.Height;
            var presentation = EventPresentation;
            var blur = presentation?.Blur ?? default;
            var dissolve = presentation?.CrossDissolve ?? default;
            bool cutscene = presentation != null &&
                            (blur.IsActive || dissolve.Sequence != 0 || presentation.IsCameraHeld || presentation.TryGetCamera(out _));
            // A blur aura on screen (#82) draws offscreen too: its edge blur samples the avatar as drawn. Heat haze or a shifted
            // copy on screen last frame (#603, #882): each samples a copy of the scene, which needs it offscreen. A scaled scene is offscreen
            // already, so only a cutscene's blur and dissolve need the post-process then.
            bool sampledScene = _entityRenderer is { DrewBlurAura: true, EnableAuraSmear: true } || (_drewDistortion && EnableDistortions);
            bool postProcess = EnablePostProcess && (cutscene || (sampledScene && !scaled));
            bool offscreen = postProcess || scaled;
            if (postProcess) _postProcess ??= new ScenePostProcess(_gd, finalTarget.OutputDescription, _uploads.DisposeLater);
            else _postProcess?.Invalidate();

            // Every uniform of the frame is a slice of the upload ring, copied to the GPU in one write per buffer just before
            // the frame is submitted: no buffer is updated inside the scene pass (#695). The point-light table, shared by
            // the windows, is the one update left in the command list, before the pass begins.
            _uploads.BeginFrame();
            FrameRecording.Begin(_gd, _commandList, ref _recording);
            var renderTarget = scaled ? _scaler!.Begin(finalTarget, renderSize) : finalTarget;
            var sceneTarget = postProcess ? _postProcess!.BeginScene(renderTarget) : renderTarget;

            _frameSceneSet = _uploads.PushUniform(_sceneLayout, sceneUniform);
            UpdateSubEnvironmentScenes(sceneUniform, environment);
            _platformHeights = World != null
                ? MovingPlatforms.Evaluate(LoadedZone?.Collision, World, World.Clock.GetEarthSecondsSinceEpoch(DateTime.UtcNow))
                : Array.Empty<PlatformHeight>();

            if (LoadedZone is { } shown)
            {
                System.Threading.Volatile.Write(ref _publishedViewerFloor, shown.ZoneId * 2 + (IsViewerInSubEnvironment(camera.Position) ? 1 : 0));
            }

            // Zone particle emitters (surf, weather, lamp lights) advance before the world draws, so this frame's point
            // lights shine on the terrain.
            if (EnableZoneEffects && _emitters.Count > 0)
            {
                UpdateZoneEmitters(camera, environment, deltaSeconds);
            }
            UploadPointLights();

            _commandList.SetFramebuffer(sceneTarget);

            // Clear to atmospheric clear/horizon color for authentic FFXI horizon blending
            _commandList.ClearColorTarget(0, new RgbaFloat(
                environment.ClearColor.X,
                environment.ClearColor.Y,
                environment.ClearColor.Z,
                1.0f));
            _commandList.ClearDepthStencil(1.0f);

            int draws = 0;
            int culled = 0;
            int visible = 0;

            // Pass 0: Celestial Sky Dome (rendered at camera eye with depth writing disabled)
            if (_skyDomeRenderer != null)
            {
                _skyDomeRenderer.UpdateDome(environment);
                if (_skyDomeRenderer.HasGeometry)
                {
                    _skyDomeRenderer.Render(_commandList, _frameSceneSet);
                    draws++;
                }
            }

            // Pass 0b: Weather Sky Layers & Celestial Discs (dynamic clouds, sun, moon, stars)
            // Rendered with depth testing enabled and depth writing disabled at far-plane projection (clipPos.w * 0.9998 / 0.9997).
            // Terrain geometry drawn in Pass 1 will naturally occlude these elements, while they render in front of the sky dome.
            if ((EnableWeatherClouds || EnableWeatherCelestialBodies) && _weatherSkySubmeshes.Count > 0 && !environment.Indoors)
            {
                Pipeline? currentSkyPipeline = null;
                string activeWeather = environment.WeatherId ?? "fine";
                Vector3 sunDir = Vector3.Normalize(environment.SunDirection);
                Vector3 moonDir = -sunDir;

                int dayOfWeek = CurrentDayOfWeek();
                int moonPhaseIndex = CurrentMoonPhaseIndex();
                float dayFraction = environment.TimeOfDayHours / 24.0f;

                // Sky layers come from the zone's directory for the active weather; a weather the zone authors nothing for
                // shows the clear set (#1024).
                // Celestial bodies are weather-scoped too: e.g. only fine/suny author star and moon, so overcast skies have none.
                string skyWeather = ResolveZoneWeather(activeWeather);
                // During a weather change the outgoing weather's layers fade out as the incoming ones fade in; a layer both
                // weathers author (e.g. fine and suny share the moon and stars) stays at full strength.
                string? fadingSkyWeather = environment.PreviousWeatherId is { } previousWeather
                    ? ResolveZoneWeather(previousWeather)
                    : null;
                if (string.Equals(fadingSkyWeather, skyWeather, StringComparison.OrdinalIgnoreCase)) fadingSkyWeather = null;
                float weatherBlend = Math.Clamp(environment.WeatherBlend, 0.0f, 1.0f);

                for (int i = 0; i < _weatherSkySubmeshes.Count; i++)
                {
                    var skyMesh = _weatherSkySubmeshes[i];
                    bool isCelestial = skyMesh.IsCelestial;
                    bool isStardust = isCelestial && skyMesh.LayerName.Contains("stardust", StringComparison.OrdinalIgnoreCase);
                    bool isMoon = isCelestial && skyMesh.AttachType == ParticleAttachType.Moon;
                    bool isSun = skyMesh.AttachType == ParticleAttachType.Sun;

                    if (isCelestial && !EnableWeatherCelestialBodies) continue;
                    if (!isCelestial && !EnableWeatherClouds) continue;
                    if (isSun && !EnableCelestialSun) continue;
                    if (isMoon && !EnableCelestialMoon) continue;
                    if (isStardust && !EnableMilkyWay) continue;

                    var weatherIds = skyMesh.Layer.WeatherIds;
                    float weatherOpacity = 1.0f;
                    if (weatherIds.Count > 0)
                    {
                        bool incoming = weatherIds.Contains(skyWeather);
                        bool outgoing = fadingSkyWeather != null && weatherIds.Contains(fadingSkyWeather);
                        if (!incoming && !outgoing) continue;
                        if (incoming != outgoing) weatherOpacity = incoming ? weatherBlend : 1.0f - weatherBlend;
                    }

                    if (DrawSkyGenerator(skyMesh, camera, sunDir, sceneUniform, dayOfWeek, moonPhaseIndex, dayFraction, ref currentSkyPipeline, weatherOpacity))
                    {
                        draws++;
                        visible++;
                    }
                }
            }

            _commandList.SetPipeline(_pipeline);
            _commandList.SetGraphicsResourceSet(0, _frameSceneSet);

            // The scenery's bounds are in its own frame: cull them with the frustum carried into it.
            var frustum = camera.Frustum;
            _cameraFrustum = camera.Frustum;
            if (!_sceneryTransform.IsIdentity)
            {
                _sceneryFrustum.Update(_sceneryTransform * camera.ViewMatrix * camera.ProjectionMatrix);
                frustum = _sceneryFrustum;
            }

            // Pass 1: World Geometry in Authored DAT Order (Solid Opaque, Decal Blends, Cutout Foliage)
            // Following authentic FFXI architecture (xi-model-viewer / xim GLDrawer.drawXim):
            // Terrain base, ground decals, placed props (docks, buildings), and cutout foliage are rendered
            // in authored DAT order. Decals composite over the surfaces drawn before them with depth writing
            // DISABLED. Placed structures and props render after decals, writing authoritative depth and
            // permanently preventing decals from creeping over props or corrupting depth buffers at any distance.
            // The depth-writing submeshes of each run between two decals draw sorted by state (#735, ZoneTerrainRenderer.DrawOrder),
            // which gives the same picture: order among them only shows where two meet at exactly the same depth, and those
            // keep their authored order. Blended water and the blended parts of alpha-tested meshes are not in the order:
            // they draw in the translucent pass (Pass 3). A submesh without the 0x8000 blend flag is solid and draws here
            // whatever its name (#251).
            EnsurePass1Order(activeSubmeshes);
            Pipeline? currentBoundPipeline = null;
            ResourceSet? currentSceneSet = null, currentTextureSet = null, currentLightSet = null;
            // The zone's submeshes share a few index buffers (IndexPool): bind one only when it changes (#606 round 4).
            DeviceBuffer? boundIndexBuffer = null;
            ForgetVertexBindings();
            _pass1Switches = 0;
            _pass1PlacedSwitches = 0;
            bool batching = EnableStaticBatching;
            // Batches by their static key (EnsurePass1Order) unless two keys could share a batch this frame: two groups on one
            // pipeline (back-face culling off) or a sub-environment without a scene of its own.
            bool keyedBatches = ResolvePass1Pipelines() & BatchScenesAreDistinct();
            var pass1Order = _pass1Order;
            for (int i = 0; i < pass1Order.Length; i++)
            {
                var submesh = pass1Order[i];
                // Small still submeshes wait to be drawn with the others of their chunk and state at the end of the pass
                // (#606 round 2), queued below in their own order. They write depth and none shares a placement with a
                // blended decal, so drawing them after the decals instead of in authored order gives the same picture.
                if (batching && submesh.BatchIndices != null) continue;
                if (!IsPass1Visible(submesh, frustum, ref culled)) continue;

                var targetPipeline = Pass1Pipeline(submesh);
                var sceneSet = SceneSetFor(submesh);
                if (currentBoundPipeline != targetPipeline)
                {
                    // On Vulkan a pipeline change drops every bound resource set (#618): bind all three again.
                    _commandList.SetPipeline(targetPipeline);
                    _pass1Switches++;
                    currentBoundPipeline = targetPipeline;
                    currentSceneSet = currentTextureSet = currentLightSet = null;
                }
                if (!ReferenceEquals(currentSceneSet, sceneSet))
                {
                    _commandList.SetGraphicsResourceSet(0, sceneSet);
                    currentSceneSet = sceneSet;
                }

                visible++;

                var texSet = _textureCache.GetOrCreateResourceSet(submesh.TextureName, _activeDecodedTextures);
                if (!ReferenceEquals(currentTextureSet, texSet))
                {
                    _commandList.SetGraphicsResourceSet(1, texSet);
                    currentTextureSet = texSet;
                }
                var lightSet = submesh.LightSet ?? _noLightSet;
                if (!ReferenceEquals(currentLightSet, lightSet))
                {
                    _commandList.SetGraphicsResourceSet(2, lightSet);
                    currentLightSet = lightSet;
                }

                BindVertexBuffers(submesh, targetPipeline);
                if (!ReferenceEquals(boundIndexBuffer, submesh.IndexBuffer)) { _commandList.SetIndexBuffer(submesh.IndexBuffer, IndexFormat.UInt16); boundIndexBuffer = submesh.IndexBuffer; }
                _commandList.DrawIndexed(submesh.IndexCount, 1, submesh.IndexStart, 0, 0);
                draws++;
            }
            if (batching)
            {
                // In authored order, as before #735, so the batches (and any tie between their members) come out the same.
                var batchOrder = _pass1BatchOrder;
                var batchKeys = _pass1BatchKeys;
                for (int i = 0; i < batchOrder.Length; i++)
                {
                    var submesh = batchOrder[i];
                    if (!IsPass1Visible(submesh, frustum, ref culled)) continue;
                    QueueBatch(submesh, Pass1Pipeline(submesh), SceneSetFor(submesh), keyedBatches ? batchKeys[i] : -1);
                    visible++;
                }
            }
            FlushBatches(ref draws);
            _placedPipeline = null;

            DrawMovingPlatforms(sceneUniform, frustum, ref draws, ref visible, ref culled);
            DrawDoors(sceneUniform, frustum, ref draws, ref visible, ref culled);
            DrawFurniture(resourceManager, sceneUniform, frustum, ref draws, ref visible, ref culled);
            DrawPlacedSubmeshes(_vesselSubmeshes, Matrix4x4.Identity, _activeDecodedTextures, sceneUniform, camera.Frustum, deferred: false, ref draws, ref visible, ref culled);
            DrawSubAreaInteriors(resourceManager, sceneUniform, environment, frustum, deferred: false, ref draws, ref visible, ref culled);
            DrawTransportVessels(entities, resourceManager, sceneUniform, camera.Frustum, deferred: false, ref draws, ref visible, ref culled);
            Pass1PipelineSwitches = _pass1Switches + _pass1PlacedSwitches;
            Pass1PlacedPipelineSwitches = _pass1PlacedSwitches;
            // The batches and placed submeshes above bound pipelines of their own.
            currentBoundPipeline = null;

            // If no terrain geometry was drawn (e.g. unplaced zone submeshes or out-of-bounds),
            // render the adaptive ground plane centered under the player so character stands on solid ground.
            if ((_zoneSubmeshes.Count == 0 || draws == 0) && _groundPlaneSubmesh != null && !bareStage)
            {
                float groundY = camera.Target.Y - 1.3f;
                var groundWorld = Matrix4x4.CreateTranslation(new Vector3(camera.Target.X, groundY, camera.Target.Z));
                var groundUniform = sceneUniform;
                groundUniform.World = groundWorld;

                if (currentBoundPipeline != _pipeline)
                {
                    _commandList.SetPipeline(_pipeline);
                    currentBoundPipeline = _pipeline;
                }
                _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, groundUniform));

                var texSet = _textureCache.GetOrCreateResourceSet(string.Empty, _activeDecodedTextures);
                _commandList.SetGraphicsResourceSet(1, texSet);
                _commandList.SetGraphicsResourceSet(2, _noLightSet);
                _commandList.SetVertexBuffer(0, _groundPlaneSubmesh.VertexBuffer);
                _commandList.SetIndexBuffer(_groundPlaneSubmesh.IndexBuffer, IndexFormat.UInt16);
                _commandList.DrawIndexed(_groundPlaneSubmesh.IndexCount, 1, _groundPlaneSubmesh.IndexStart, 0, 0);
                draws++;
                visible++;
            }

            // Pass 2: Live 3D entity models & modular equipment (drawn on top of terrain/foliage, behind blended water)
            if (_entityRenderer != null && entities != null)
            {
                _entityRenderer.SceneFramebuffer = offscreen ? sceneTarget : null;
                _entityRenderer.RenderEntities(_commandList, camera, environment, entities, resourceManager, deltaSeconds, localPlayerServerId, isLocalPlayerEngaged, localPlayerDisplayPos, ActorCollision, _platformHeights, LoadedZone, _subEnvironmentActorLights, LocalPlayerRidingPlatformId, LocalPlayerDisplayHeading,
                    isLocalPlayerKnockoutHeld: isLocalPlayerKnockoutHeld);
                draws += _entityRenderer.DrawCalls;
                visible += _entityRenderer.VisibleEntities;
                culled += _entityRenderer.CulledEntities;
            }
            UpdateActorEffects(camera, environment, entities, resourceManager, deltaSeconds);
            UpdateWeaponEffects(camera, environment, entities, resourceManager, deltaSeconds);
            UpdateIndiAuras(camera, environment, entities, resourceManager, deltaSeconds);
            UpdateSceneEffects(camera, environment, entities, resourceManager, deltaSeconds);
            UpdateActionEffects(camera, environment, entities, resourceManager, deltaSeconds);
            UpdateFootEffects(camera, environment, entities, resourceManager, deltaSeconds);

            // Pass 3: Translucent Water and the blended parts of alpha-tested meshes (ZoneSubmeshPass.Water / DeferredBlend: 0x8000 only)
            // Rendered with depth testing enabled and depth writing DISABLED so ocean/rivers composite over seabed and wading entities.
            // Water submeshes use _waterPipeline with linear W-scaled depth bias to eliminate distance z-fighting over shallow seabed.
            // Generator effects advance at 60 frames per second; static water meshes do not scroll.
            float effectFrames = _cloudAccumulatedTime * 60.0f;
            var waterUniform = sceneUniform;
            ResourceSet? waterSet = null;
            Vector2 currentBoundWaterUv = Vector2.Zero;

            Pipeline? currentBoundBlendPipeline = null;
            ResourceSet? currentBlendSceneSet = null;
            DeviceBuffer? boundBlendIndexBuffer = null;
            ForgetVertexBindings();
            // Only the deferred submeshes, in authored order (built with pass 1's order, #735).
            var pass3Order = _pass3Order;
            for (int i = 0; i < pass3Order.Length; i++)
            {
                var submesh = pass3Order[i];
                if (submesh.SubAreaLink != 0 && IsInteriorShown(submesh.SubAreaLink)) continue;
                if (!PassesZoneVisibility(submesh)) continue;

                // Frustum Culling
                if (!frustum.IntersectsBox(submesh.MinBounds, submesh.MaxBounds))
                {
                    culled++;
                    continue;
                }

                bool isWater = submesh.Pass == ZoneSubmeshPass.Water;
                if (isWater)
                {
                    // Section 0x05 UV scroll is authored per effect frame
                    Vector2 targetUv = submesh.UVScroll * effectFrames;
                    if (waterSet == null || targetUv != currentBoundWaterUv)
                    {
                        waterUniform.WeatherParams = new Vector4(targetUv.X, targetUv.Y, _cloudAccumulatedTime, 0.0f);
                        waterSet = _uploads.PushUniform(_sceneLayout, waterUniform);
                        currentBoundWaterUv = targetUv;
                    }
                }
                var targetPipeline = isWater ? _waterPipeline : ForSubmesh(_blendPipeline, submesh);
                var targetSet0 = isWater ? waterSet! : SceneSetFor(submesh);
                if (currentBoundBlendPipeline != targetPipeline)
                {
                    _commandList.SetPipeline(targetPipeline);
                    currentBoundBlendPipeline = targetPipeline;
                    currentBlendSceneSet = null;
                }
                if (!ReferenceEquals(currentBlendSceneSet, targetSet0))
                {
                    _commandList.SetGraphicsResourceSet(0, targetSet0);
                    currentBlendSceneSet = targetSet0;
                }

                visible++;

                // Every surface, water included, samples its own authored texture
                var texSet = _textureCache.GetOrCreateResourceSet(submesh.TextureName, _activeDecodedTextures);
                _commandList.SetGraphicsResourceSet(1, texSet);
                _commandList.SetGraphicsResourceSet(2, submesh.LightSet ?? _noLightSet);

                BindVertexBuffers(submesh, targetPipeline);
                if (!ReferenceEquals(boundBlendIndexBuffer, submesh.IndexBuffer)) { _commandList.SetIndexBuffer(submesh.IndexBuffer, IndexFormat.UInt16); boundBlendIndexBuffer = submesh.IndexBuffer; }
                _commandList.DrawIndexed(submesh.IndexCount, 1, submesh.IndexStart, 0, 0);
                draws++;
            }

            // The blended parts of vessels and interiors, after the entities like the zone's own (#403, #68).
            DrawPlacedSubmeshes(_vesselSubmeshes, Matrix4x4.Identity, _activeDecodedTextures, sceneUniform, camera.Frustum, deferred: true, ref draws, ref visible, ref culled);
            DrawSubAreaInteriors(resourceManager, sceneUniform, environment, frustum, deferred: true, ref draws, ref visible, ref culled);
            DrawTransportVessels(entities, resourceManager, sceneUniform, camera.Frustum, deferred: true, ref draws, ref visible, ref culled);
            currentBoundBlendPipeline = null;

            // Pass 3a: World-space zone effects (sea surfaces, sunset glints on the water) from Section 0x05 generators.
            // Depth-writing surfaces (e.g. Bibiki Bay's open sea) draw first, then the rest back to front.
            if (EnableZoneEffects && (_effectSubmeshes.Count > 0 || _actorEffects.Count > 0 || WeaponEffectCount > 0 || IndiAuraCount > 0 || _sceneEffects.Count > 0 || ActionEffectCount > 0 ||
                                      FootEffectCount > 0 || HasInteriorEffects()))
            {
                string effectWeather = ResolveZoneEffectWeather(environment.WeatherId ?? "fine");
                Vector3 effectSunDir = Vector3.Normalize(environment.SunDirection);
                int effectDayOfWeek = CurrentDayOfWeek();
                int effectMoonPhase = CurrentMoonPhaseIndex();
                float effectDayFraction = environment.TimeOfDayHours / 24.0f;

                _effectDrawList.Clear();
                foreach (var effectMesh in _effectSubmeshes)
                {
                    if (effectMesh.Layer.IsActorAttached) continue;
                    var weatherIds = effectMesh.Layer.WeatherIds;
                    if (weatherIds.Count > 0 && !weatherIds.Contains(effectWeather)) continue;
                    ProbeEffectEnvironment(effectMesh);
                    // Camera-following weather effects sit at their base offset from the eye.
                    float sortDistance = effectMesh.FollowCamera
                        ? effectMesh.BasePosition.Length()
                        : Vector3.Distance(camera.Position, effectMesh.BasePosition);
                    // A voyage zone's scenery emitters (surf on its rocks, spouts) live in the scenery's frame (#403).
                    Matrix4x4? sceneryAnchor = null;
                    if (!_sceneryTransform.IsIdentity && !effectMesh.FollowCamera && !effectMesh.Layer.OnVessel)
                    {
                        sceneryAnchor = _sceneryTransform;
                        sortDistance = Vector3.Distance(camera.Position, Vector3.Transform(effectMesh.BasePosition, _sceneryTransform));
                    }
                    var effectEmitter = _emitters.GetValueOrDefault(effectMesh.Layer);
                    // A depth-writing sea with a small offset, seen from below, sorts with the particles by its nearest point (#938).
                    bool withParticles = effectEmitter == null && sceneryAnchor == null && SortsWithParticles(effectMesh.Layer, camera.Position, effectMesh.WorldMin);
                    if (withParticles) sortDistance = SurfaceSortDistance(camera.Position, effectMesh.WorldMin, effectMesh.WorldMax, effectMesh.Layer);
                    _effectDrawList.Add(new EffectDraw(effectMesh, sortDistance, effectEmitter, effectEmitter != null ? sceneryAnchor : null, Surface: effectEmitter == null, WithParticles: withParticles));
                }
                AddActorEffectDraws(camera);
                AddWeaponEffectDraws(camera);
                AddIndiAuraDraws(camera);
                AddAttachedEffectDraws(camera);
                AddSceneEffectDraws(camera);
                AddActionEffectDraws(camera);
                AddFootEffectDraws(camera);
                AddInteriorEffectDraws(camera);
                _effectDrawList.Sort(EffectDrawOrder);


                Pipeline? currentEffectPipeline = null;
                foreach (var (effectMesh, _, emitter, anchor, onModel, _, action, spanLength, sizeScale, _) in _effectDrawList)
                {
                    var effectUniform = EffectSceneUniform(effectMesh.Layer, sceneUniform);
                    if (emitter != null)
                    {
                        draws += DrawEmitterParticles(effectMesh, emitter, camera, effectUniform, ref currentEffectPipeline, anchor, onModel, action, spanLength, sizeScale);
                        visible++;
                    }
                    else if (DrawSkyGenerator(effectMesh, camera, effectSunDir, effectUniform, effectDayOfWeek, effectMoonPhase, effectDayFraction, ref currentEffectPipeline))
                    {
                        draws++;
                        visible++;
                    }
                }
                currentBoundBlendPipeline = null;
            }

            // Actor shadows, after the water and world-effect layers so ground overlays drawn there (Bibiki Bay's cave
            // floor gradients) do not cover them (#7 round 2, F11).
            if (_entityRenderer != null) draws += _entityRenderer.DrawQueuedShadows(_commandList);

            // The area-of-effect range guide (#356), over the shadows: retail's band lies on top of everything on the ground.
            // Its band's width is in pixels of the target it draws into: the scene's, when scaled (#410).
            int guideDraws = DrawAoeGuide(activeSubmeshes, frustum, deltaSeconds, scaled ? renderSize.Height : height);
            if (guideDraws > 0)
            {
                draws += guideDraws;
                currentBoundBlendPipeline = null;
            }

            // Pass 3b: Optional synthetic sea-level ocean water plane (enhancement, not in the legacy client)
            // Rendered at sea level (Y = 0.0) with depth testing enabled and depth writing DISABLED.
            // Translucent ocean water composites over seabed, reefs, and wading entities while
            // dry land / island beaches (Y > 0) naturally occlude it.
            // Uses _waterPipeline with W-scaled depth bias to stably overlay seabed without distance z-fighting.
            bool shouldRenderOcean = EnableOceanWaterPlane &&
                                     !environment.Indoors &&
                                     _oceanWaterSubmesh != null &&
                                     !bareStage &&
                                     HasSeaLevelGeometry(activeSubmeshes);

            IsOceanWaterPlaneActive = shouldRenderOcean;
            if (shouldRenderOcean && _oceanWaterSubmesh != null)
            {
                Vector2 defaultWaterUv = _waterScrollVelocity * _cloudAccumulatedTime;
                if (waterSet == null || currentBoundWaterUv != defaultWaterUv)
                {
                    waterUniform.WeatherParams = new Vector4(defaultWaterUv.X, defaultWaterUv.Y, _cloudAccumulatedTime, 0.0f);
                    waterSet = _uploads.PushUniform(_sceneLayout, waterUniform);
                    currentBoundWaterUv = defaultWaterUv;
                }

                if (currentBoundBlendPipeline != _waterPipeline)
                {
                    _commandList.SetPipeline(_waterPipeline);
                    currentBoundBlendPipeline = _waterPipeline;
                }
                _commandList.SetGraphicsResourceSet(0, waterSet);

                // Sample native DAT water texture if present, or procedural ocean wave texture
                var waterTexSet = _textureCache.GetOrCreateWaterResourceSet(_activeDecodedTextures);
                _commandList.SetGraphicsResourceSet(1, waterTexSet);
                _commandList.SetGraphicsResourceSet(2, _noLightSet);

                _commandList.SetVertexBuffer(0, _oceanWaterSubmesh.VertexBuffer);
                _commandList.SetIndexBuffer(_oceanWaterSubmesh.IndexBuffer, IndexFormat.UInt16);
                _commandList.DrawIndexed(_oceanWaterSubmesh.IndexCount, 1, _oceanWaterSubmesh.IndexStart, 0, 0);
                draws++;
                visible++;
            }

            // Pass 3b: Heat haze (#603) over everything drawn so far.
            DistortionDraws = DrawDistortions(offscreen ? sceneTarget : null);
            draws += DistortionDraws;

            // Pass 4: Lens flares (sun and moon), screen-space over the finished scene
            if (_pendingLensFlares.Count > 0)
            {
                _commandList.SetPipeline(_lensFlarePipeline);
                foreach (var (flareMesh, flareUniform, flareTexture) in _pendingLensFlares)
                {
                    _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, flareUniform));
                    _commandList.SetGraphicsResourceSet(1, flareTexture);
                    _commandList.SetVertexBuffer(0, flareMesh.VertexBuffer);
                    _commandList.SetIndexBuffer(flareMesh.IndexBuffer, IndexFormat.UInt16);
                    _commandList.DrawIndexed(flareMesh.IndexCount, 1, 0, 0, 0);
                    draws++;
                }
                _pendingLensFlares.Clear();
            }

            if (postProcess)
            {
                // Scaled, the resample reads the composite directly instead of a copy of it.
                _postProcess!.Composite(_commandList, scaled ? null : finalTarget, blur, dissolve, Math.Clamp(deltaSeconds, 0.0f, 0.25f) * 60.0f);
                draws += scaled ? 1 : 2;
            }
            if (scaled)
            {
                _scaler!.Resample(_commandList, (postProcess ? _postProcess!.Result : null) ?? _scaler.Color!, finalTarget, sharpness);
                draws++;
            }

            FrameRecording.End(_commandList, ref _recording);

            // 4. Upload the frame's slices, submit & present
            BeforeSubmit?.Invoke();
            _uploads.Submit(_commandList);
            if (present && _gd.MainSwapchain != null)
            {
                _gd.SwapBuffers();
            }

            DrawCalls = draws;
            CulledMeshes = culled;
            VisibleMeshes = visible;
            VisibilityCulledMeshes = _visibilityCulled;
            SubPixelCulledMeshes = _subPixelCulled;
        }

        // The pipeline the placed draws after pass 1's zone submeshes (platforms, doors, furniture, vessels, interiors) bound
        // last; each of those binds all three resource sets per draw, so only the pipeline needs tracking.
        private Pipeline? _placedPipeline;

        /// <summary>Binds a placed draw's pipeline unless it is bound already (#735), and counts the change.</summary>
        private void SetPlacedPipeline(Pipeline pipeline)
        {
            if (ReferenceEquals(_placedPipeline, pipeline)) return;
            _commandList.SetPipeline(pipeline);
            _placedPipeline = pipeline;
            _pass1PlacedSwitches++;
        }

        /// <summary>
        /// Whether a pass 1 zone submesh draws this frame: its interior is not shown instead, it passes the zone's visibility
        /// rules, and the frustum (<paramref name="culled"/> counts those it leaves out).
        /// </summary>
        private bool IsPass1Visible(GpuSubmesh submesh, BoundingFrustum frustum, ref int culled)
        {
            if (submesh.SubAreaLink != 0 && IsInteriorShown(submesh.SubAreaLink)) return false;
            if (!PassesZoneVisibility(submesh)) return false;
            if (frustum.IntersectsBox(submesh.MinBounds, submesh.MaxBounds)) return true;
            culled++;
            return false;
        }

        /// <summary>The pipeline a pass 1 zone submesh draws with: this frame's choice for its group (<see cref="ResolvePass1Pipelines"/>).</summary>
        private Pipeline Pass1Pipeline(GpuSubmesh submesh) => _pass1Pipelines[submesh.Pass1Group];

        // Pass 1's six pipelines this frame, by Pass1Groups group: the toggles (back-face culling, wind sway) apply to all
        // alike, so they are resolved once a frame instead of looked up per draw (#735).
        private readonly Pipeline[] _pass1Pipelines = new Pipeline[Pass1Groups.Count];

        /// <summary>
        /// Works out <see cref="_pass1Pipelines"/> for this frame (<see cref="ForSubmesh(Pipeline, bool)"/> and the sway
        /// variant), and whether every group has a pipeline of its own.
        /// </summary>
        private bool ResolvePass1Pipelines()
        {
            for (int group = 0; group < Pass1Groups.Count; group++)
            {
                var basePipeline = Pass1Groups.PassOf(group) switch
                {
                    // Blended terrain decals (sand/grass/cliff transitions, path overlays)
                    ZoneSubmeshPass.BlendDecal => _terrainBlendPipeline,
                    // Cutout foliage (palm trees, vines, grates) with alpha-test discard and depth write
                    ZoneSubmeshPass.Cutout => _cutoutPipeline,
                    // Solid opaque terrain, rocks, placed structures, dock posts, palisades
                    _ => _pipeline
                };
                var chosen = ForSubmesh(basePipeline, Pass1Groups.NoCullOf(group));
                _pass1Pipelines[group] = EnableWindSway && _windPipelines.TryGetValue(chosen, out var windy) ? windy : chosen;
            }
            for (int a = 0; a < Pass1Groups.Count; a++)
            {
                for (int b = a + 1; b < Pass1Groups.Count; b++)
                {
                    if (ReferenceEquals(_pass1Pipelines[a], _pass1Pipelines[b])) return false;
                }
            }
            return true;
        }

        private static GraphicsPipelineDescription WithBackFaceCulling(GraphicsPipelineDescription description)
        {
            var raster = description.RasterizerState;
            description.RasterizerState = new RasterizerStateDescription(FaceCullMode.Back, raster.FillMode, ZoneFrontFace,
                raster.DepthClipEnabled, raster.ScissorTestEnabled);
            return description;
        }

        /// <summary>
        /// The pipeline a zone submesh draws with: back faces culled unless the mesh is double-sided (0x2E flag
        /// 0x2000). The client culls single-sided meshes; drawing them double-sided showed a mountain's inner faces
        /// inside Bibiki Bay's entrance cave, hiding the tunnel mesh behind them.
        /// </summary>
        private Pipeline ForSubmesh(Pipeline pipeline, bool noCull) =>
            noCull || DisableZoneBackFaceCulling || !_culledPipelines.TryGetValue(pipeline, out var culled) ? pipeline : culled;

        /// <summary>
        /// The pipeline a zone submesh draws with (<see cref="ForSubmesh(Pipeline, bool)"/>), in its swaying variant when the
        /// submesh has wind offsets (#606) and <see cref="EnableWindSway"/> is on.
        /// </summary>
        private Pipeline ForSubmesh(Pipeline pipeline, GpuSubmesh submesh)
        {
            var chosen = ForSubmesh(pipeline, submesh.NoCull);
            // With the sway on, every zone submesh takes the swaying variant, a still one with the zero wind stream
            // (BindVertexBuffers): swaying and still meshes alternate in authored order (La Theine Plateau: 16,114 of
            // 33,124), and switching pipelines between them cost about 0.35 ms of CPU a frame (#606 round 1).
            if (!EnableWindSway) return chosen;
            return _windPipelines.TryGetValue(chosen, out var windy) ? windy : chosen;
        }

        /// <summary>
        /// Binds a zone submesh's vertex streams for <paramref name="pipeline"/>: on a swaying pipeline, its wind offsets, or
        /// for a submesh without any, <see cref="_zeroWindBuffer"/> (it stays bound across a run of still meshes).
        /// </summary>
        private void BindVertexBuffers(GpuSubmesh submesh, Pipeline pipeline)
        {
            if (!ReferenceEquals(_boundVertices, submesh.VertexBuffer))
            {
                _commandList.SetVertexBuffer(0, submesh.VertexBuffer);
                _boundVertices = submesh.VertexBuffer;
            }
            if (!EnableWindSway || !_windPipelineSet.Contains(pipeline)) return;
            // Past the sway range (the Low and Minimum presets) a swaying mesh holds its authored pose (#606 round 4).
            var (wind, offset) = submesh.WindBuffer != null && WithinSwayRange(submesh) ? (submesh.WindBuffer, submesh.WindOffset) : (_zeroWindBuffer, 0u);
            if (ReferenceEquals(_boundWind, wind) && _boundWindOffset == offset) return;
            _commandList.SetVertexBuffer(1, wind, offset);
            _boundWind = wind;
            _boundWindOffset = offset;
        }

        // The vertex streams BindVertexBuffers last bound (#618): a run of zone draws skips binding them again, which on Vulkan
        // costs a command and NeoVeldrid's resource tracking per call (the zero wind stream was bound for nearly every draw).
        // Forgotten (ForgetVertexBindings) wherever other code may have bound a vertex buffer since.
        private DeviceBuffer? _boundVertices, _boundWind;
        private uint _boundWindOffset;

        /// <summary>Forgets the vertex streams <see cref="BindVertexBuffers"/> bound: call before a run of zone draws.</summary>
        private void ForgetVertexBindings()
        {
            _boundVertices = null;
            _boundWind = null;
        }

        /// <summary>Adds a visible pooled submesh to the batch of its chunk and state (<see cref="EnableStaticBatching"/>).</summary>
        /// <remarks>
        /// <paramref name="staticKey"/> is the submesh's batch key from <see cref="EnsurePass1Order"/> (#735): an array index
        /// instead of hashing five references per submesh. -1 looks the batch up by its state, as before.
        /// </remarks>
        private void QueueBatch(GpuSubmesh submesh, Pipeline pipeline, ResourceSet sceneSet, int staticKey = -1)
        {
            int slot;
            if (staticKey >= 0)
            {
                slot = _batchSlotOfKey[staticKey];
                if (slot < 0) _batchSlotOfKey[staticKey] = slot = NewBatch(pipeline, sceneSet, staticKey);
            }
            else
            {
                var key = (pipeline, sceneSet, submesh.TextureName, submesh.LightSet, submesh.VertexBuffer);
                if (!_batchIndex.TryGetValue(key, out slot))
                {
                    slot = NewBatch(pipeline, sceneSet, -1);
                    _batchIndex[key] = slot;
                }
            }
            var batch = _batches[slot];
            batch.Members.Add(submesh);
            batch.IndexCount += submesh.IndexCount;
        }

        /// <summary>Starts this frame's next batch.</summary>
        private int NewBatch(Pipeline pipeline, ResourceSet sceneSet, int staticKey)
        {
            int slot = _batchCount++;
            if (slot == _batches.Count) _batches.Add(new PendingBatch());
            var fresh = _batches[slot];
            fresh.Pipeline = pipeline;
            fresh.SceneSet = sceneSet;
            fresh.IndexCount = 0;
            fresh.StaticKey = staticKey;
            return slot;
        }

        /// <summary>
        /// Draws pass 1's waiting batches: a batch of one submesh with its own index buffer, a larger one with its members'
        /// indices copied into this frame's part of the shared batch index buffer, in one call.
        /// </summary>
        private void FlushBatches(ref int draws)
        {
            if (_batchCount == 0) return;
            ForgetVertexBindings();

            uint total = 0;
            (DeviceBuffer Buffer, uint Offset) batchIndices = default;
            for (int b = 0; b < _batchCount; b++)
            {
                if (_batches[b].Members.Count > 1) total += _batches[b].IndexCount;
            }
            if (total > 0)
            {
                if (_batchIndexScratch.Length < total) _batchIndexScratch = new ushort[Math.Max(total, (uint)_batchIndexScratch.Length * 2)];
                uint at = 0;
                for (int b = 0; b < _batchCount; b++)
                {
                    var members = _batches[b].Members;
                    if (members.Count < 2) continue;
                    foreach (var member in members)
                    {
                        member.BatchIndices.AsSpan().CopyTo(_batchIndexScratch.AsSpan((int)at));
                        at += member.IndexCount;
                    }
                }
                // This frame's batch indices are a slice of the frame's geometry buffer (#695).
                batchIndices = _uploads.PushGeometry<ushort>(_batchIndexScratch.AsSpan(0, (int)total));
            }

            uint first = 0;
            Pipeline? boundPipeline = null;
            ResourceSet? boundScene = null, boundTexture = null, boundLights = null;
            for (int b = 0; b < _batchCount; b++)
            {
                var batch = _batches[b];
                var lead = batch.Members[0];
                // Bind only what changes (#735), and all three sets after a pipeline change.
                if (!ReferenceEquals(boundPipeline, batch.Pipeline))
                {
                    _commandList.SetPipeline(batch.Pipeline);
                    _pass1Switches++;
                    boundPipeline = batch.Pipeline;
                    boundScene = boundTexture = boundLights = null;
                }
                if (!ReferenceEquals(boundScene, batch.SceneSet)) _commandList.SetGraphicsResourceSet(0, boundScene = batch.SceneSet);
                var texture = _textureCache.GetOrCreateResourceSet(lead.TextureName, _activeDecodedTextures);
                if (!ReferenceEquals(boundTexture, texture)) _commandList.SetGraphicsResourceSet(1, boundTexture = texture);
                var lights = lead.LightSet ?? _noLightSet;
                if (!ReferenceEquals(boundLights, lights)) _commandList.SetGraphicsResourceSet(2, boundLights = lights);
                BindVertexBuffers(lead, batch.Pipeline);
                if (batch.Members.Count == 1)
                {
                    _commandList.SetIndexBuffer(lead.IndexBuffer, IndexFormat.UInt16);
                    _commandList.DrawIndexed(lead.IndexCount, 1, lead.IndexStart, 0, 0);
                }
                else
                {
                    _commandList.SetIndexBuffer(batchIndices.Buffer, IndexFormat.UInt16, batchIndices.Offset);
                    _commandList.DrawIndexed(batch.IndexCount, 1, first, 0, 0);
                    first += batch.IndexCount;
                }
                draws++;
                batch.Members.Clear();
                if (batch.StaticKey >= 0) _batchSlotOfKey[batch.StaticKey] = -1;
            }
            _batchCount = 0;
            if (_batchIndex.Count > 0) _batchIndex.Clear();
        }

        /// <summary>Creates the swaying variants of a zone mesh pipeline and of its back-face-culled copy (#606).</summary>
        private void AddWindVariants(ResourceFactory factory, Pipeline basePipeline, GraphicsPipelineDescription description, ShaderSetDescription windShaders)
        {
            description.ShaderSet = windShaders;
            var windy = factory.CreateGraphicsPipeline(description);
            _windPipelines[basePipeline] = windy;
            _windPipelineSet.Add(windy);
            if (_culledPipelines.TryGetValue(basePipeline, out var culled))
            {
                var windyCulled = factory.CreateGraphicsPipeline(WithBackFaceCulling(description));
                _windPipelines[culled] = windyCulled;
                _windPipelineSet.Add(windyCulled);
            }
        }

        private void BuildFallbackScene()
        {
            var factory = _gd.ResourceFactory;

            // Adaptive ground plane (2000x2000 yalms, tiled UVs, neutral stone/ground tint)
            // Sized to match camera FarClip (1000 yalms) so ground seamlessly meets distance fog
            var planeVerts = new MeshVertex[]
            {
                new(new Vector3(-1000, 0, -1000), Vector3.UnitY, new Vector2(0, 0), 0xFFB0B0B0),
                new(new Vector3( 1000, 0, -1000), Vector3.UnitY, new Vector2(100, 0), 0xFFB0B0B0),
                new(new Vector3( 1000, 0,  1000), Vector3.UnitY, new Vector2(100, 100), 0xFFB0B0B0),
                new(new Vector3(-1000, 0,  1000), Vector3.UnitY, new Vector2(0, 100), 0xFFB0B0B0),
            };

            ushort[] planeIndices = { 0, 1, 2, 0, 2, 3 };

            var planeVb = factory.CreateBuffer(new BufferDescription((uint)(planeVerts.Length * 36), BufferUsage.VertexBuffer));
            _gd.UpdateBuffer(planeVb, 0, planeVerts);

            var planeIb = factory.CreateBuffer(new BufferDescription((uint)(planeIndices.Length * sizeof(ushort)), BufferUsage.IndexBuffer));
            _gd.UpdateBuffer(planeIb, 0, planeIndices);

            _groundPlaneSubmesh = new GpuSubmesh
            {
                TextureName = string.Empty,
                VertexBuffer = planeVb,
                IndexBuffer = planeIb,
                IndexCount = (uint)planeIndices.Length,
                MinBounds = new Vector3(-1000, -500f, -1000),
                MaxBounds = new Vector3(1000, 500f, 1000)
            };
            // Note: _groundPlaneSubmesh is not added to static _fallbackSubmeshes so that
            // it dynamically renders at the player's elevation (groundY) rather than fixed at Y=0.
        }

        private void BuildOceanWaterPlane()
        {
            var factory = _gd.ResourceFactory;

            const int quads = 32;
            const int vertsPerSide = quads + 1; // 33
            const float halfSize = 2000.0f;
            const float totalSize = halfSize * 2.0f; // 4000 yalms
            const float step = totalSize / quads; // 125 yalms per quad
            const float tileUv = 200.0f; // 1 tile every 20 yalms (~20 yalms per wave ripple repeat, matching retail FFXI)

            var vertices = new MeshVertex[vertsPerSide * vertsPerSide];
            // Neutral PS2 modulate2x diffuse (R=128, G=128, B=128) preserving authentic DAT texture colors;
            // Calibrated alpha A=50 yields effective alpha = clamp(4.0 * (50/255) * (127/255)) ~= 0.39 (~39% opacity)
            // ensuring seabed sand, reefs, and wading characters show through with clean definition.
            const uint oceanColorRgba = 128 | (128 << 8) | (128 << 16) | (50 << 24);

            for (int iz = 0; iz < vertsPerSide; iz++)
            {
                float z = -halfSize + iz * step;
                float v = (float)iz / quads * tileUv;

                for (int ix = 0; ix < vertsPerSide; ix++)
                {
                    float x = -halfSize + ix * step;
                    float u = (float)ix / quads * tileUv;

                    int vIdx = iz * vertsPerSide + ix;
                    vertices[vIdx] = new MeshVertex(
                        new Vector3(x, 0.0f, z),
                        Vector3.UnitY,
                        new Vector2(u, v),
                        oceanColorRgba);
                }
            }

            ushort[] indices = new ushort[quads * quads * 6];
            int iIdx = 0;

            for (int iz = 0; iz < quads; iz++)
            {
                for (int ix = 0; ix < quads; ix++)
                {
                    ushort topLeft = (ushort)(iz * vertsPerSide + ix);
                    ushort topRight = (ushort)(topLeft + 1);
                    ushort bottomLeft = (ushort)((iz + 1) * vertsPerSide + ix);
                    ushort bottomRight = (ushort)(bottomLeft + 1);

                    // Clockwise front-facing triangles viewed from +Y
                    indices[iIdx++] = topLeft;
                    indices[iIdx++] = topRight;
                    indices[iIdx++] = bottomRight;

                    indices[iIdx++] = topLeft;
                    indices[iIdx++] = bottomRight;
                    indices[iIdx++] = bottomLeft;
                }
            }

            var vb = factory.CreateBuffer(new BufferDescription(
                (uint)(vertices.Length * 36),
                BufferUsage.VertexBuffer));
            _gd.UpdateBuffer(vb, 0, vertices);

            var ib = factory.CreateBuffer(new BufferDescription(
                (uint)(indices.Length * sizeof(ushort)),
                BufferUsage.IndexBuffer));
            _gd.UpdateBuffer(ib, 0, indices);

            _oceanWaterSubmesh = new GpuSubmesh
            {
                Name = "ocean_water_plane",
                TextureName = "ocean_water",
                VertexBuffer = vb,
                IndexBuffer = ib,
                IndexCount = (uint)indices.Length,
                MinBounds = new Vector3(-halfSize, -10.0f, -halfSize),
                MaxBounds = new Vector3(halfSize, 10.0f, halfSize),
                IsWater = true,
                IsBlend = true
            };
        }

        /// <summary>Whether the zone is a cutscene stage zone (500-699) that event opcode 0x34 opens (#233, #459).</summary>
        internal static bool IsStageZone(ZoneGeometry? zone) =>
            zone != null && zone.ZoneId >= ZoneDataLoader.EventStageZoneFirst && zone.ZoneId <= ZoneDataLoader.EventStageZoneLast;

        private bool HasSeaLevelGeometry(List<GpuSubmesh> submeshes)
        {
            if (submeshes.Count == 0 || _zoneSubmeshes.Count == 0)
            {
                return true; // Fallback scene / empty zone defaults to active ocean
            }

            for (int i = 0; i < submeshes.Count; i++)
            {
                var s = submeshes[i];
                if (s.IsWater) return true;
                if (s.MinBounds.Y <= 1.0f) return true;
            }

            return false;
        }

        /// <summary>
        /// Draws a Section 0x05 sky generator layer (cloud shells, stars, Milky Way, moon disc and halo, pole star,
        /// moon lens flare) with its authored placement, motion, blend function, fog and texture factor.
        /// Returns false if it contributes nothing this frame.
        /// Placement and color rules referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/js/particle/runtime.js and ui/js/particleDrawer.js, after xim Particle / GLDrawer).
        /// </summary>
        private bool DrawSkyGenerator(
            GpuWeatherSkySubmesh skyMesh,
            ViewportCamera camera,
            Vector3 sunDir,
            ZoneSceneUniform sceneUniform,
            int dayOfWeek,
            int moonPhaseIndex,
            float dayFraction,
            ref Pipeline? currentPipeline,
            float weatherOpacity = 1.0f)
        {
            var layer = skyMesh.Layer;
            if (layer.IsSpriteSheet)
            {
                int card = layer.IsMoonPhaseSpriteSheet ? Math.Min(moonPhaseIndex, layer.MeshGroups.Count - 1) : 0;
                if (skyMesh.CardIndex != card) return false;
            }

            Vector4 textureFactor = ComputeSkyTextureFactor(layer, dayOfWeek, moonPhaseIndex, dayFraction);
            textureFactor.W *= weatherOpacity;
            if (textureFactor.W <= 0.001f) return false;

            // Generator effects advance at 60 frames per second; a ship zone's clouds, which ride the viewer (attach type 5,
            // Phanauet Channel's weat/*/cld1, clod...), at half that: round 2 in game saw them scroll about twice as fast as
            // retail at 60 (*inference*: an actor's generators step with the actor, at 30 frames a second).
            float frames = _cloudAccumulatedTime * (skyMesh.AttachType == ParticleAttachType.SourceActorTargetFacing && !layer.IsWorldEffect ? 30.0f : 60.0f);

            // Sun and moon generators ride the celestial orbit 900 yalms out; the moon is opposite the sun.
            Vector3 lightDirection = skyMesh.AttachType == ParticleAttachType.Moon ? -sunDir : sunDir;
            bool attachedToLight = skyMesh.AttachType is ParticleAttachType.Sun or ParticleAttachType.Moon;
            // On a voyage the camera-following sky turns with the scenery about the eye (#936): the sunset band, the pole
            // star and the star fields keep the scenery's bearings. The sun and moon are turned already (SunDirection).
            Matrix4x4 skyTurn = layer.IsWorldEffect || attachedToLight ? Matrix4x4.Identity : _skyTurn;
            Vector3 center = attachedToLight
                ? camera.Position + lightDirection * 900.0f
                : skyMesh.FollowCamera ? camera.Position + Vector3.TransformNormal(skyMesh.BasePosition, skyTurn) : skyMesh.BasePosition;
            center += Vector3.TransformNormal(ToDisplay(EvaluateClockVector(layer.ClockPositionCurves, dayFraction)), skyTurn);
            Vector3 scale = EvaluateClockScale(layer.ClockScaleCurves, skyMesh.Scale, dayFraction);

            if (layer.IsWorldEffect)
            {
                // Distance fade toward the generator, then the client's opaque snap for blended particle meshes.
                if (layer.FadeFar > 0.0f || layer.FadeNear > 0.0f)
                {
                    textureFactor.W *= ZoneParticleEmitter.FallOff(Vector3.Distance(camera.Position, center), layer.FadeNear, layer.FadeFar);
                }
                // The 0x48 band (#636): Bastok Mines' Auction House plane grid (20, 100, 50, 40) is not drawn within 20 yalms,
                // so retail shows no sheet across the arches up close, only the warm openings from the plaza.
                if (layer.DistanceBand is { } band)
                {
                    textureFactor.W *= band.Weight(Vector3.Distance(camera.Position, center) + DistanceBand.ScaleAllowance * MathF.Abs(scale.X));
                }
                if (layer.IsParticleMesh && layer.BlendFunc == ParticleBlendFunc.SrcInvSrcAdd && textureFactor.W >= 127.0f / 255.0f)
                {
                    textureFactor.W = 1.0f;
                }
                if (textureFactor.W <= 0.001f) return false;
            }

            Matrix4x4 world = Matrix4x4.Identity;
            int cullFront = -1;
            Vector2 uvOrFlareCenter = skyMesh.UVScroll * frames;
            float layerType = 3.0f;
            if (layer.IsLensFlare)
            {
                float offset = skyMesh.CardIndex < layer.FlareOffsets.Count ? layer.FlareOffsets[skyMesh.CardIndex] : 0.0f;
                if (!TryComputeFlareCenter(center, camera.ViewMatrix * camera.ProjectionMatrix, offset, out uvOrFlareCenter)) return false;
                if (!IsLightSourceVisible(skyMesh.AttachType, camera.Position, lightDirection)) return false;
                layerType = 4.0f;
            }
            else if (layer.IsSpriteSheet)
            {
                world = CreateCameraFacingCardMatrix(camera, center, scale, skyMesh.AttachType == ParticleAttachType.Moon ? MoonCardTurn : 0.0f);
            }
            else if (attachedToLight)
            {
                world = CreateCelestialDiscMatrix(camera, center, scale);
            }
            else
            {
                // Generator rotation is authored in raw DAT axes; the (-x, -y, z) display flip negates X and Y rotations.
                Vector3 rotation = layer.Rotation + layer.RotationVelocity * frames;
                world = Matrix4x4.CreateScale(scale) *
                        Matrix4x4.CreateRotationX(-rotation.X) *
                        Matrix4x4.CreateRotationY(-rotation.Y) *
                        Matrix4x4.CreateRotationZ(rotation.Z) *
                        skyTurn *
                        Matrix4x4.CreateTranslation(center);
                // A voyage zone's scenery effects (its river) move with the scenery (#403).
                if (layer.IsWorldEffect && !skyMesh.FollowCamera && !layer.OnVessel) world *= _sceneryTransform;
                // An entrance overlay drawn from a single-sided zone mesh culls its back faces as the placement it copies
                // does, flipping the test under a mirroring scale. Lower Jeuno's ent2 copies step01's walls facing the
                // street; drawn double-sided it painted a pale pillar and arch over the wall seen from the stairs, which
                // retail never shows (#414 round 6, retail image-11 / -13 / -15). Other single-sided world effects (light
                // shafts, window glows, sea surfaces) stay double-sided until a retail check says otherwise.
                if (layer.IsWorldEffect && (layer.IsEntranceOverlay || CullSingleSidedWorldEffects) && !skyMesh.NoCull) cullFront = scale.X * scale.Y * scale.Z < 0.0f ? 1 : 0;
            }

            return SubmitGeneratorDraw(skyMesh, world, uvOrFlareCenter, layerType, textureFactor, sceneUniform, ref currentPipeline, cullFront, staticSurface: true);
        }

        /// <summary>
        /// Draws every live particle of a surf / wave-crest emitter with its own transform, texture factor and UV offset.
        /// Returns the number of draw calls issued.
        /// </summary>
        private int DrawEmitterParticles(GpuWeatherSkySubmesh skyMesh, ZoneParticleEmitter emitter, ViewportCamera camera, ZoneSceneUniform sceneUniform, ref Pipeline? currentPipeline, Matrix4x4? anchor = null, bool onModel = false, bool action = false, float spanLength = 1f, float sizeScale = 1f)
        {
            var layer = skyMesh.Layer;
            int drawn = 0;
            var billboard = emitter.Template.Definition.Setup?.BillBoardType ?? ParticleBillBoardType.None;
            var frustum = camera.Frustum;
            // An actor effect's particles live in the actor's frame: the eye is taken into it for Camera billboards, and
            // the frame is applied after each particle's own transform (after only its position for XYZ / XZ billboards,
            // which face the camera in world space).
            Vector3 eye = camera.Position;
            if (anchor is { } toWorld && Matrix4x4.Invert(toWorld, out var fromWorld)) eye = Vector3.Transform(camera.Position, fromWorld);
            bool worldFacing = FacesTheCameraInWorld(emitter.Template.Definition);
            // Particles turned with the actor's frame take its size too; those facing the camera in world space do not.
            float frameSize = anchor is { } sized && !worldFacing ? AnchorScale(sized) : 1f;
            foreach (var particle in emitter.Particles)
            {
                if (particle.IsExpired || particle.IsOcclusionProbe) continue;
                if (skyMesh.CardIndex >= 0 && skyMesh.CardIndex != particle.SpriteIndex) continue;
                Vector4 textureFactor = Vector4.Clamp(particle.TextureFactor, Vector4.Zero, Vector4.One);
                if (SnapsOpaque(layer, textureFactor.W, action)) textureFactor.W = 1.0f;
                if (textureFactor.W <= 0.001f) continue;

                // A spanning action effect's positions, and so its travel, stretch along +X to the other actor (#731).
                Vector3 spanned = particle.WorldPosition with { X = particle.WorldPosition.X * spanLength };
                Vector3 movement = particle.LastMovement with { X = particle.LastMovement.X * spanLength };
                // Particle rotation is in raw DAT axes; the (-x, -y, z) display flip negates X and Y rotations. It applies Z,
                // Y, then X, or X, Y, then Z with setup flag 0x0200 (StandardParticleSetup.RotationOrderZyx, #40).
                Vector3 rotation = particle.NegateRotationY ? particle.Rotation with { Y = -particle.Rotation.Y } : particle.Rotation;
                // A shifted copy's quad stays upright on screen (#882): retail's Utsusemi: Ni images fill a rectangle with
                // level and upright edges, though its ds00 / ds01 are turned 135 and -45 degrees (ops 0x09, 0x3B).
                if (layer.IsShiftedCopy) rotation = Vector3.Zero;
                Matrix4x4 local = Matrix4x4.CreateScale(particle.Scale * sizeScale) *
                                  (emitter.Template.Definition.Setup?.RotationOrderZyx == true
                                      ? Matrix4x4.CreateRotationX(-rotation.X) * Matrix4x4.CreateRotationY(-rotation.Y) * Matrix4x4.CreateRotationZ(rotation.Z)
                                      : Matrix4x4.CreateRotationZ(rotation.Z) * Matrix4x4.CreateRotationY(-rotation.Y) * Matrix4x4.CreateRotationX(-rotation.X));
                // Billboards replace the orientation after the particle's own rotation and scale: XYZ faces the camera,
                // XZ keeps world up and turns only about it (xim applies both to the model-view's upper 3x3).
                Matrix4x4 facing = billboard switch
                {
                    ParticleBillBoardType.XYZ => CreateBillboardBasis(camera.Right, camera.Up, camera.Forward),
                    ParticleBillBoardType.XZ => CreateBillboardBasis(camera.LevelRight, Vector3.UnitY, camera.Forward),
                    _ => Matrix4x4.Identity
                };
                // Movement billboards turn toward the particle's travel (horizontal travel only for MovementHorizontal),
                // Camera billboards toward the eye; batched particles ignore movement orientation.
                Vector3? direction = billboard switch
                {
                    ParticleBillBoardType.Movement when particle.SubOffsets == null => movement,
                    ParticleBillBoardType.MovementHorizontal when particle.SubOffsets == null => movement with { Y = 0.0f },
                    ParticleBillBoardType.Camera => ToDisplay(eye) - spanned,
                    _ => null
                };
                if (direction is { } towards) local *= ToDisplayRotation(ZoneParticleEmitter.CreateDirectionOrientation(towards));

                float radius = sizeScale * frameSize * skyMesh.BoundingRadius * MathF.Max(MathF.Abs(particle.Scale.X), MathF.Max(MathF.Abs(particle.Scale.Y), MathF.Abs(particle.Scale.Z)));
                Matrix4x4 oriented = local * facing;
                (DeviceBuffer Buffer, uint Offset)? blended = null;
                if (skyMesh.Morph is { } morph && skyMesh.MorphVertices is { } morphVertices)
                {
                    // Each particle's blended mesh is its own slice of the frame's vertices (#695).
                    morph.Blend(particle.MeshWeights ?? FirstMorphTarget, morphVertices);
                    blended = _uploads.PushGeometry<MeshVertex>(morphVertices);
                }
                Vector3 position = ToDisplay(spanned);
                var subOffsets = particle.SubOffsets;
                int drawCount = subOffsets?.Length ?? 1;
                for (int i = 0; i < drawCount; i++)
                {
                    // Sub-particle offsets are raw DAT-space world translations.
                    Vector3 center = subOffsets == null ? position : position + ToDisplay(subOffsets[i]);
                    Matrix4x4 world = oriented * Matrix4x4.CreateTranslation(center);
                    if (anchor is { } actorFrame)
                    {
                        center = Vector3.Transform(center, actorFrame);
                        world = worldFacing ? oriented * Matrix4x4.CreateTranslation(center) : world * actorFrame;
                    }
                    if (!frustum.IntersectsSphere(center, radius)) continue;
                    if (SubmitGeneratorDraw(skyMesh, world, particle.TexCoordTranslate, 3.0f, textureFactor, sceneUniform, ref currentPipeline, pushDepth: onModel, pullDepth: action, vertices: blended))
                    {
                        drawn++;
                    }
                }
            }
            return drawn;
        }

        /// <summary>The weights of a weighted-mesh particle no weight updater has set: its first morph target.</summary>
        private static readonly float[] FirstMorphTarget = [1.0f];

        /// <summary>
        /// Converts a raw DAT-space linear transform to display space (the (-x, -y, z) flip on both sides).
        /// </summary>
        private static Matrix4x4 ToDisplayRotation(Matrix4x4 raw)
        {
            var flip = Matrix4x4.CreateScale(-1.0f, -1.0f, 1.0f);
            return flip * raw * flip;
        }

        /// <summary>
        /// Binds the pipeline for a generator layer's blend mode (sky or world effect) and draws one of its meshes with the
        /// given transform, UV offset (or lens-flare centre) and texture factor. Lens flares are deferred to the flare pass.
        /// A world effect with <paramref name="cullFront"/> 0 or 1 culls its back faces (see <see cref="_culledEffectPipelines"/>);
        /// -1 draws both sides. <paramref name="pushDepth"/> depth-tests a positive generator z offset that many yalms farther
        /// along the view ray, as a vessel's alpha-blended overlays are (a model's or worn weapon's effect, #8); <paramref name="pullDepth"/>
        /// depth-tests a negative one nearer the eye (an action effect, <see cref="MaxPullDepth"/>).
        /// </summary>
        private bool SubmitGeneratorDraw(
            GpuWeatherSkySubmesh skyMesh,
            Matrix4x4 world,
            Vector2 uvOrFlareCenter,
            float layerType,
            Vector4 textureFactor,
            ZoneSceneUniform sceneUniform,
            ref Pipeline? currentPipeline,
            int cullFront = -1,
            bool pushDepth = false,
            bool pullDepth = false,
            bool staticSurface = false,
            (DeviceBuffer Buffer, uint Offset)? vertices = null)
        {
            var layer = skyMesh.Layer;
            // Shader blend output: 0 = straight alpha, 1 = premultiplied (additive / reverse subtract), 2 = darken by alpha.
            (Pipeline pipeline, float blendOutput) = layer.BlendFunc switch
            {
                ParticleBlendFunc.SrcInvSrcAdd or ParticleBlendFunc.OneZero => (_weatherSkyPipeline, 0.0f),
                ParticleBlendFunc.ZeroInvSrcAdd => (_weatherSkyPipeline, 2.0f),
                ParticleBlendFunc.SrcOneRevSub => (_weatherSkyReverseSubtractPipeline, 1.0f),
                _ => (_weatherSkyAdditivePipeline, 1.0f)
            };
            if (layer.IsWorldEffect)
            {
                int blendIndex = layer.BlendFunc switch
                {
                    ParticleBlendFunc.SrcInvSrcAdd or ParticleBlendFunc.OneZero or ParticleBlendFunc.ZeroInvSrcAdd => 0,
                    ParticleBlendFunc.SrcOneRevSub => 2,
                    _ => 1
                };
                // Op 0x8F: the particle takes the ground's colour (#40). Blend output 3 = decal, 4 = additive lift.
                if (layer.GroundColored && blendIndex != 2)
                {
                    blendIndex = blendIndex == 0 ? 3 : 4;
                    blendOutput = blendIndex;
                }
                pipeline = cullFront >= 0
                    ? _culledEffectPipelines[blendIndex, layer.DepthWrite ? 1 : 0, cullFront]
                    : _effectPipelines[blendIndex, layer.DepthWrite ? 1 : 0];
            }
            if (currentPipeline != pipeline)
            {
                _commandList.SetPipeline(pipeline);
                currentPipeline = pipeline;
            }

            var decodedTexture = GpuTextureCache.Resolve(skyMesh.TextureName, skyMesh.Textures ?? _activeDecodedTextures);
            var layerUniform = sceneUniform;
            layerUniform.World = world;
            // SunDirection.w (unused by the lighting) carries the texture alpha mode (ParticleTextureAlphaMode).
            layerUniform.SunDirection.W = ParticleTextureAlphaMode(layer.IgnoreTextureAlpha, decodedTexture);
            layerUniform.WeatherParams = new Vector4(uvOrFlareCenter.X, uvOrFlareCenter.Y, blendOutput, layerType);
            layerUniform.SkyTextureFactor = textureFactor;
            // Additive layers fog toward black so distant haze never glows (xim computeLightingParams).
            layerUniform.SkyLayerParams = new Vector4(
                layer.FogEnabled ? 1.0f : 0.0f,
                layer.BlendFunc == ParticleBlendFunc.SrcOneAdd ? 1.0f : 0.0f,
                layer.IsWorldEffect && layer.LightingEnabled ? 1.0f : 0.0f,
                PushesDepth(layer, pushDepth)
                    ? 2.0f + layer.DepthOffset
                    : pullDepth && layer.DepthOffset < 0 && layer.DepthOffset >= -MaxPullDepth
                        ? -1.0f + layer.DepthOffset
                        : StaticOverlayPull(layer, staticSurface) is < 0.0f and var overlayPull
                            ? -1.0f + overlayPull
                            : TakesDecalBias(layer) ? 1.0f : 0.0f);

            ResourceSet texSet = string.IsNullOrWhiteSpace(skyMesh.TextureName)
                ? _textureCache.NeutralResourceSet
                : decodedTexture != null
                    ? _textureCache.GetOrCreateResourceSet(decodedTexture)
                    : _textureCache.GetOrCreateResourceSet(skyMesh.TextureName, skyMesh.Textures ?? _activeDecodedTextures);

            if (layer.IsLensFlare)
            {
                _pendingLensFlares.Add((skyMesh, layerUniform, texSet));
                return true;
            }
            if (layer.IsDistortion)
            {
                if (!EnableDistortions) return false;
                // Yalms at the quad's distance to pixels, through the projection; the unit quad spans 2 x its particle's scale.
                float eyeDistance = Vector3.Distance(world.Translation, new Vector3(sceneUniform.EyePosition.X, sceneUniform.EyePosition.Y, sceneUniform.EyePosition.Z));
                float pixelsPerYalm = sceneUniform.Projection.M22 * 0.5f * _renderHeight / MathF.Max(eyeDistance, 0.1f);
                float scale = MathF.Max(new Vector3(world.M11, world.M12, world.M13).Length(), 1e-4f);
                if (layer.IsShiftedCopy)
                {
                    // An action's or scene's distortion (#882) copies the picture up and to the right. The shader blends the
                    // copy whatever the generator's blend: Meditate's additive g002 / g003 (20 quads each) added up to a white
                    // glare, where retail shows tinted copies over a ground of its own colour.
                    if (ShiftedCopySampleOffset(layer.HazeOffset, scale, pixelsPerYalm) is not { } sample) return false;
                    layerUniform.WeatherParams = new Vector4(sample.X, sample.Y, 0.0f, 0.0f);
                    layerUniform.SkyLayerParams = new Vector4(layer.FogEnabled ? 1.0f : 0.0f, 1.0f, 0.0f, 0.0f);
                    _pendingDistortions.Add(new PendingDistortion(skyMesh, layerUniform, true,
                        QuadScreenBounds(world, sceneUniform.View * sceneUniform.Projection), sample.Y + 2.0f));
                    return true;
                }
                // The warp's size on screen: the haze offset (yalms) at the quad's distance.
                float hazePixels = layer.HazeOffset * pixelsPerYalm;
                if (hazePixels < MinHazePixels) return false;
                // The haze offset (yalms) in the quad's texture units.
                layerUniform.WeatherParams = new Vector4(0.0f, 0.0f, layer.HazeOffset / (2.0f * scale), _cloudAccumulatedTime);
                layerUniform.SkyLayerParams = new Vector4(layer.FogEnabled ? 1.0f : 0.0f, 0.0f, 0.0f, 0.0f);
                _pendingDistortions.Add(new PendingDistortion(skyMesh, layerUniform, false, default, 0.0f));
                return true;
            }

            _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, layerUniform));
            _commandList.SetGraphicsResourceSet(1, texSet);
            if (vertices is { } own) _commandList.SetVertexBuffer(0, own.Buffer, own.Offset);
            else _commandList.SetVertexBuffer(0, skyMesh.VertexBuffer);
            _commandList.SetIndexBuffer(skyMesh.IndexBuffer, IndexFormat.UInt16);
            _commandList.DrawIndexed(skyMesh.IndexCount, 1, 0, 0, 0);
            return true;
        }

        /// <summary>
        /// Draws the distortion quads queued this frame over a copy of the scene drawn so far: the heat hazes (#603) share
        /// one copy, and each shifted copy (#882) takes a fresh one, so it copies the copies drawn before it (Utsusemi: Ni's
        /// two quads show three bodies in retail). Without an offscreen scene (<paramref name="scene"/> null) nothing can be
        /// copied: the quads are dropped and the next frame is drawn offscreen. Returns the draws.
        /// </summary>
        private int DrawDistortions(Framebuffer? scene)
        {
            _drewDistortion = _pendingDistortions.Count > 0;
            if (_pendingDistortions.Count == 0) return 0;
            int drawn = 0;
            if (scene is { ColorTargets.Count: > 0 })
            {
                var color = scene.ColorTargets[0].Target;
                if (_distortionSceneCopy == null || _distortionSceneCopy.Width != color.Width || _distortionSceneCopy.Height != color.Height ||
                    _distortionSceneCopy.Format != color.Format)
                {
                    _distortionSceneSet?.Dispose();
                    _distortionSceneCopy?.Dispose();
                    var factory = _gd.ResourceFactory;
                    _distortionSceneCopy = factory.CreateTexture(TextureDescription.Texture2D(color.Width, color.Height, 1, 1, color.Format, TextureUsage.Sampled));
                    _distortionSceneSet = factory.CreateResourceSet(new ResourceSetDescription(_textureLayout, _distortionSceneCopy, _gd.LinearSampler));
                }
                bool copiedWhole = false;
                foreach (var (mesh, uniform, shiftedCopy, bounds, pad) in _pendingDistortions)
                {
                    if (shiftedCopy)
                    {
                        // Only the screen the quad covers, grown by its shift, is copied: Meditate's two generators keep 40
                        // quads alive, each taking its own copy.
                        var rect = ScreenRect.Pixels(bounds, color.Width, color.Height, pad, _gd.IsClipSpaceYInverted);
                        if (rect.Width == 0) continue;
                        _commandList.CopyTexture(color, rect.X, rect.Y, 0, 0, 0, _distortionSceneCopy, rect.X, rect.Y, 0, 0, 0, rect.Width, rect.Height, 1, 1);
                    }
                    else if (!copiedWhole)
                    {
                        _commandList.CopyTexture(color, _distortionSceneCopy);
                        copiedWhole = true;
                    }
                    _commandList.SetPipeline(_distortionPipeline);
                    _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, uniform));
                    _commandList.SetGraphicsResourceSet(1, _distortionSceneSet!);
                    _commandList.SetVertexBuffer(0, mesh.VertexBuffer);
                    _commandList.SetIndexBuffer(mesh.IndexBuffer, IndexFormat.UInt16);
                    _commandList.DrawIndexed(mesh.IndexCount, 1, 0, 0, 0);
                    drawn++;
                }
            }
            _pendingDistortions.Clear();
            return drawn;
        }

        /// <summary>A distortion quad queued for <see cref="DrawDistortions"/>: a heat haze, or a shifted copy (#882) with the
        /// NDC rectangle its quad covers and the pixels its copy reaches beyond it.</summary>
        private readonly record struct PendingDistortion(GpuWeatherSkySubmesh Mesh, ZoneSceneUniform Uniform, bool ShiftedCopy, Vector4 Bounds,
            float PadPixels);

        /// <summary>
        /// The NDC rectangle (min x, min y, max x, max y) a distortion's unit quad (+-1 in X and Y) covers under
        /// <paramref name="world"/>; the whole screen when a corner is behind the eye.
        /// </summary>
        internal static Vector4 QuadScreenBounds(Matrix4x4 world, Matrix4x4 viewProjection)
        {
            var ndc = ScreenRect.Empty;
            for (int corner = 0; corner < 4; corner++)
            {
                var p = Vector3.Transform(new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, 0f), world);
                if (!ScreenRect.Include(p, viewProjection, ref ndc)) return ScreenRect.FullScreen;
            }
            return ScreenRect.Clamp(ndc);
        }

        /// <summary>
        /// Where a shifted copy (#882) samples the scene copy, in framebuffer pixels from its own (y runs down): its haze
        /// offset in the unit quad's own units, <paramref name="hazeOffset"/> x the quad's half-size <paramref name="scale"/>
        /// yalms, turned into pixels and split evenly between left and down so the copy shows up and to the right
        /// (<see cref="ShiftedCopyAxisShare"/>). Null when the move is under <see cref="MinHazePixels"/>.
        /// </summary>
        internal static Vector2? ShiftedCopySampleOffset(float hazeOffset, float scale, float pixelsPerYalm)
        {
            float shiftPixels = hazeOffset * scale * pixelsPerYalm;
            if (shiftPixels < MinHazePixels) return null;
            float axisPixels = shiftPixels * ShiftedCopyAxisShare;
            return new Vector2(-axisPixels, axisPixels);
        }

        /// <summary>
        /// The particle fragment shader's texture alpha mode (<c>SunDirection.w</c>). The stages expect half-scale texture
        /// alpha (0x80 = opaque), as authored. 1: the generator's ignore-texture-alpha flag, the texel counts as opaque
        /// (0.5), as the client does for e.g. Bibiki Bay's cave-mouth gradients, whose rock atlas alpha would otherwise cut
        /// the gradient into tiles. 2: a paletted texture, whose alpha <see cref="TextureDecoder"/> doubled (0x80 -> 0xFF)
        /// for the terrain and model shaders, halved back; with it doubled, Port Jeuno 324's blink cards (paletted
        /// <c>nb</c>) stayed opaque for most of their fade (#208). 0: the texel alpha as sampled (DXT3, peaking at 0x88).
        /// </summary>
        internal static float ParticleTextureAlphaMode(bool ignoreTextureAlpha, DecodedTexture? texture) =>
            ignoreTextureAlpha ? 1.0f : texture is { AlphaDoubled: true } ? 2.0f : 0.0f;

        private static Vector3 ToDisplay(Vector3 raw) => new(-raw.X, -raw.Y, raw.Z);

        /// <summary>
        /// The zone-effect display frame (-x, -y, z of raw DAT space), in which particle draws are built.
        /// </summary>
        private static readonly Matrix4x4 DisplayFlip = Matrix4x4.CreateScale(-1.0f, -1.0f, 1.0f);

        /// <summary>
        /// Runs the effects every spawned NPC or monster carries in its model DAT (e.g. the Home Point crystal): an
        /// instance per actor, simulated in the actor's model space with the camera taken into it. Actors that despawned
        /// or left the entity list drop their instance.
        /// </summary>
        private void UpdateActorEffects(ViewportCamera camera, ZoneEnvironmentSettings environment, IEnumerable<WorldEntity>? entities, ResourceManager? resourceManager, float deltaSeconds)
        {
            _liveEffectActors.Clear();
            if (EnableZoneEffects && entities != null && resourceManager != null && _entityRenderer != null)
            {
                float frames = Math.Clamp(deltaSeconds, 0.0f, 0.25f) * 60.0f;
                float dayFraction = environment.TimeOfDayHours / 24.0f;
                Vector3 daylight = StrongestLight(environment);
                int dayOfWeek = CurrentDayOfWeek();
                int moonPhase = CurrentMoonPhaseIndex();
                foreach (var entity in entities)
                {
                    uint modelId = entity.DrawnAppearance.ModelId;
                    if (!entity.IsSpawned || !_entityRenderer.Draws(entity) || modelId == 0 || !_entityRenderer.ActorAnchors.TryGetValue(entity.ServerId, out var anchor)) continue;
                    var effects = resourceManager.GetActorEffects(modelId);
                    if (effects == null) continue;

                    if (!_actorEffects.TryGetValue(entity.ServerId, out var instance) || !ReferenceEquals(instance.Effects, effects))
                    {
                        instance = new ActorEffectInstance(effects, unchecked((int)entity.ServerId));
                        StartLuopanBubble(modelId, instance);
                        _actorEffects[entity.ServerId] = instance;
                        UploadActorEffectMeshes(effects);
                    }
                    _liveEffectActors.Add(entity.ServerId);

                    if (!Matrix4x4.Invert(anchor.ModelToWorld, out var worldToModel)) continue;
                    var frame = new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToModel), dayFraction, daylight,
                        Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToModel)), dayOfWeek, moonPhase);
                    // The generators that ride a routine's target run in its model space (#750); with the target out of
                    // view they stay on the actor.
                    _effectTargets.Clear();
                    _effectTargetFrames.Clear();
                    instance.CollectTargets(_effectTargets);
                    foreach (uint targetId in _effectTargets)
                    {
                        if (targetId == entity.ServerId || !_entityRenderer.ActorAnchors.TryGetValue(targetId, out var target)
                            || !Matrix4x4.Invert(target.ModelToWorld, out var worldToTarget)) continue;
                        _effectTargetFrames[targetId] = new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToTarget), dayFraction, daylight,
                            Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToTarget)), dayOfWeek, moonPhase);
                    }
                    instance.Update(frames, frame, _effectTargetFrames.Count > 0 ? _effectTargetFrames : null);
                }
            }

            _staleEffectActors.Clear();
            foreach (uint serverId in _actorEffects.Keys)
            {
                if (!_liveEffectActors.Contains(serverId)) _staleEffectActors.Add(serverId);
            }
            foreach (uint serverId in _staleEffectActors) _actorEffects.Remove(serverId);
        }

        private void UploadActorEffectMeshes(ActorEffectSet effects)
        {
            if (_actorEffectMeshes.ContainsKey(effects)) return;
            var byLayer = new Dictionary<WeatherSkyLayer, List<GpuWeatherSkySubmesh>>(ReferenceEqualityComparer.Instance);
            foreach (var layer in effects.Layers)
            {
                var meshes = new List<GpuWeatherSkySubmesh>();
                UploadGeneratorLayer(_shared, layer, meshes, effects.Textures);
                byLayer[layer] = meshes;
            }
            _actorEffectMeshes[effects] = byLayer;
        }

        /// <summary>
        /// Queues every live actor-effect particle layer for the effect pass, each with its actor's frame: the zone-effect
        /// display frame taken back to model space, moved to the generator's joint reference, then placed by the actor.
        /// </summary>
        private void AddActorEffectDraws(ViewportCamera camera)
        {
            if (_entityRenderer == null) return;
            foreach (var (serverId, instance) in _actorEffects)
            {
                // A body its routine colour hides takes its own glow and sparkles with it, else Carbuncle's show alone at its
                // feet before its appearance starts, where retail shows nothing (#889).
                if (!_entityRenderer.IsHiddenByRoutine(serverId)) AddActorInstanceDraws(camera, serverId, instance);
            }
        }

        /// <summary>
        /// Queues one actor-effect instance's live particle layers, placed on the actor <paramref name="serverId"/>, or on
        /// the target of their routine for those that ride it (<see cref="ActorEffectInstance.TargetOf"/>, #750) while the
        /// target is drawn, there at the joint frame an action effect's target-side generator takes (the hit point toward
        /// the actor for references 49 / 50, <c>ActionJointFrame</c>). On the actor, a generator started toward no target
        /// takes its target reference, 0 included (<see cref="ActorEffectInstance.GetJointReference"/>: a luopan's orb, #825).
        /// </summary>
        /// <param name="camera">The view.</param>
        /// <param name="serverId">The actor the instance rides.</param>
        /// <param name="instance">The instance.</param>
        /// <param name="ownScale">
        /// For effects drawn away from their model (an Indi- aura, #813): the scale they are drawn at in world units, their
        /// joint references resolved on their own model's skeleton (<see cref="ActorEffectSet.OwnJointReference"/>) at the
        /// actor's place on the ground (<see cref="ActorAnchor.Ground"/>: a rider's seat shift left out) instead of on the
        /// actor's; null for the actor's own effects.
        /// </param>
        private void AddActorInstanceDraws(ViewportCamera camera, uint serverId, ActorEffectInstance instance, float? ownScale = null)
        {
            if (_entityRenderer == null || !_entityRenderer.ActorAnchors.TryGetValue(serverId, out var actor) ||
                !_actorEffectMeshes.TryGetValue(instance.Effects, out var byLayer)) return;
            if (ownScale is { } scale) actor = actor with { ModelToWorld = RescaledAnchor(actor.Ground, scale) };
            foreach (var (layer, emitter) in instance.Emitters)
            {
                // An emitter with nothing to draw yet still takes its size scale, which its children are laid out in (#941).
                if ((emitter.Particles.Count == 0 && !ActorEffectScale.NamesAnActor(emitter.Template.Definition)) || !byLayer.TryGetValue(layer, out var meshes)) continue;
                // A child generator rides its parent's attachment, not its own header's (#593).
                var definition = instance.PlacementOf(emitter.Template);
                uint targetId = instance.TargetOf(emitter.Template);
                var anchor = actor;
                Matrix4x4 joint;
                float spanLength = 1f;
                bool onTarget = false;
                if (targetId != 0 && targetId != serverId && _entityRenderer.ActorAnchors.TryGetValue(targetId, out var target))
                {
                    onTarget = true;
                    anchor = target;
                    joint = ActionJointFrame(definition, targetId, target, target.ModelToWorld, serverId, actor.ModelToWorld, out spanLength);
                }
                else
                {
                    // On the actor itself: a generator its routine played toward no target keeps its target reference (#825).
                    int reference = ActorEffectInstance.GetJointReference(definition, towardTarget: targetId != 0);
                    var pose = actor.Pose;
                    joint = Matrix4x4.CreateTranslation(ownScale != null
                        ? instance.Effects.OwnJointReference(reference)
                        : Skeleton.ResolveJointReference(actor.Skeleton, pose.Translations, pose.Rotations, pose.Scales, reference));
                }
                Matrix4x4 frame = DisplayFlip * joint * anchor.ModelToWorld;
                float sizeScale = 1f;
                float childLayout = 1f;
                var own = emitter.Template.Definition;
                if (!onTarget && ActorEffectScale.NamesAnActor(own))
                {
                    // A generator that names an actor scales by the model the effects belong to (#813): the actor's own, or
                    // for effects drawn away from it their own model's skeleton at the scale they are drawn at.
                    float drawn = AnchorScale(anchor.ModelToWorld);
                    var skeleton = ownScale != null ? instance.Effects.Skeleton : actor.Skeleton;
                    float position = ActorEffectScale.Of(own.ScalePositionActor, own.ScalePositionAmount, drawn, skeleton);
                    float size = ActorEffectScale.Of(own.ScaleSizeActor, own.ScaleSizeAmount, drawn, skeleton);
                    frame = ActorScaledFrame(joint, anchor.ModelToWorld, position);
                    sizeScale = ActorScaledSize(own, size, position);
                    childLayout = ChildLayoutScale(size, position);
                }
                // Its children are laid out in its particles' drawn size (#941).
                emitter.SizeScale = childLayout;
                if (emitter.Particles.Count == 0) continue;
                float distance = ModelEffectSortDistance(Vector3.Distance(camera.Position, anchor.ModelToWorld.Translation), own);
                foreach (var mesh in meshes) _effectDrawList.Add(new EffectDraw(mesh, distance, emitter, frame, OnModel: true, SpanLength: spanLength, SizeScale: sizeScale));
            }
        }

        /// <summary>
        /// The painter's distance of a model's own generator: the anchor's distance plus the generator's own z offset
        /// (op 0x30 / 0x72, <see cref="ParticleGeneratorDefinition.ProjectionBias"/>; a child's, not its parent's), so
        /// generators with a more negative offset draw later, over the others. Every generator of a model sits at the same anchor, so without the offset they tied and
        /// drew in an arbitrary order (#826). A geomancy bubble's dark glow <c>gl05</c> (-0.2, alpha-blended near black)
        /// then drew over the additive burst (<c>gl02</c>-<c>gl04</c> -1, <c>fla1</c> -1.3) as a grey disc above the
        /// caster, where retail goes white. xim and xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/js/particleDrawer.js) sort each particle by its view distance plus this offset.
        /// </summary>
        internal static float ModelEffectSortDistance(float anchorDistance, ParticleGeneratorDefinition definition) =>
            anchorDistance + definition.ProjectionBias;

        /// <summary>
        /// The frame of an actor effect generator that names an actor (<see cref="ActorEffectScale"/>): the joint stays on the
        /// drawn body, and the particles' positions scale by <paramref name="positionScale"/> in place of the actor's draw
        /// scale. Particles turned with the frame take their size from it too, so <see cref="ActorScaledSize"/> divides it out.
        /// </summary>
        internal static Matrix4x4 ActorScaledFrame(in Matrix4x4 joint, in Matrix4x4 modelToWorld, float positionScale)
        {
            float drawn = AnchorScale(modelToWorld);
            return drawn <= 1e-6f
                ? DisplayFlip * joint * modelToWorld
                : DisplayFlip * Matrix4x4.CreateScale(positionScale / drawn) * joint * modelToWorld;
        }

        /// <summary>
        /// The size factor a particle of <paramref name="definition"/> takes on top of <see cref="ActorScaledFrame"/> to be
        /// drawn at <paramref name="sizeScale"/>: all of it for particles facing the camera in world space, which take only
        /// their position from the frame, the part beyond the frame's <paramref name="positionScale"/> for the rest.
        /// </summary>
        internal static float ActorScaledSize(ParticleGeneratorDefinition definition, float sizeScale, float positionScale) =>
            FacesTheCameraInWorld(definition) || positionScale <= 1e-6f ? sizeScale : sizeScale / positionScale;

        /// <summary>
        /// The size a parent's particles are drawn at relative to the frame its following children are placed in
        /// (<see cref="ZoneParticleEmitter.SizeScale"/>, #941): the actor's size scale over its position scale, which the
        /// frame already applies to the children's offsets. Unlike <see cref="ActorScaledSize"/> it is the same for a
        /// camera-facing parent, whose own drawn size leaves the frame out.
        /// </summary>
        internal static float ChildLayoutScale(float sizeScale, float positionScale) =>
            positionScale <= 1e-6f ? sizeScale : sizeScale / positionScale;

        /// <summary>The uniform scale of a model-to-world transform (<c>EntityRenderer</c>'s size class scale): a basis row's length.</summary>
        internal static float AnchorScale(in Matrix4x4 modelToWorld) => new Vector3(modelToWorld.M11, modelToWorld.M12, modelToWorld.M13).Length();

        /// <summary>
        /// Whether a generator's particles face the camera in world space (XYZ and XZ billboards): they take only their
        /// position from the actor's frame (<see cref="DrawEmitterParticles"/>).
        /// </summary>
        internal static bool FacesTheCameraInWorld(ParticleGeneratorDefinition definition) =>
            definition.Setup?.BillBoardType is ParticleBillBoardType.XYZ or ParticleBillBoardType.XZ;

        /// <summary>
        /// An actor's model-to-world transform with its own size taken out and <paramref name="scale"/> put in: the model's
        /// size class scale is uniform and stands before its heading and position (<c>EntityRenderer</c>), so it is the
        /// length of a basis row.
        /// </summary>
        internal static Matrix4x4 RescaledAnchor(in Matrix4x4 modelToWorld, float scale)
        {
            float size = AnchorScale(modelToWorld);
            return size <= 1e-6f ? modelToWorld : Matrix4x4.CreateScale(scale / size) * modelToWorld;
        }

        /// <summary>
        /// Plays the particle effects of cutscene scene routines (#192): follows the event presentation's log, keeps one
        /// <see cref="SceneEffectPlayer"/> per scene file and actor (a task's kill reaches what another task of the file
        /// spawned on that actor), and advances them in the actor's model space, or in the camera's space for the
        /// camera-following generators (the black cards of Port Jeuno 324's blink). An actor that is not drawn (the
        /// invisible marker of that scene's sky flash) keeps the place it had when its task started.
        /// </summary>
        private void UpdateSceneEffects(ViewportCamera camera, ZoneEnvironmentSettings environment, IEnumerable<WorldEntity>? entities, ResourceManager? resourceManager, float deltaSeconds)
        {
            var presentation = EventPresentation;
            if (!ReferenceEquals(presentation, _sceneEffectSource))
            {
                ClearSceneEffects();
                _sceneEffectSource = presentation;
                // A new source is replayed from its last event end: a zone-in event's scene can start before this frame.
                _sceneEffectSequence = 0;
            }
            if (presentation == null) return;

            _sceneEffectEvents.Clear();
            _sceneEffectSequence = presentation.CopySceneEffects(_sceneEffectSequence, _sceneEffectEvents);
            foreach (var entry in _sceneEffectEvents)
            {
                switch (entry.Kind)
                {
                    case Gordian.Engine.Events.SceneEffectEventKind.Reset:
                        ClearSceneEffects();
                        break;
                    case Gordian.Engine.Events.SceneEffectEventKind.Stop:
                        if (_sceneEffectTasks.Remove(entry.TaskId, out var stoppedKey) && _sceneEffects.TryGetValue(stoppedKey, out var stopped))
                        {
                            stopped.Player.Stop(entry.TaskId);
                        }
                        break;
                    case Gordian.Engine.Events.SceneEffectEventKind.Start:
                        StartSceneEffect(entry, resourceManager);
                        break;
                }
            }
            if (_sceneEffects.Count == 0) return;

            float frames = Math.Clamp(deltaSeconds, 0.0f, 0.25f) * 60.0f;
            float dayFraction = environment.TimeOfDayHours / 24.0f;
            Vector3 daylight = StrongestLight(environment);
            int dayOfWeek = CurrentDayOfWeek();
            int moonPhase = CurrentMoonPhaseIndex();
            // Camera space in raw DAT axes: the eye at the origin looking down +Z, -Y up. The effect pass hands the frame
            // display-space positions (-x, -y, z), so the camera's basis (the billboard basis) at the eye takes them to the
            // world as they are: raw -Y rises on screen (the 70443 sparkles drift up, #192).
            _cameraToWorld = CreateBillboardBasis(camera.Right, camera.Up, camera.Forward) * Matrix4x4.CreateTranslation(camera.Position);
            _cameraNearClip = camera.NearClip;
            _cameraFieldOfView = camera.ViewFieldOfView;
            var cameraFrame = new ZoneParticleFrame(Vector3.Zero, dayFraction, daylight, Vector3.UnitZ, dayOfWeek, moonPhase);
            _idleSceneEffects.Clear();
            foreach (var (key, slot) in _sceneEffects)
            {
                slot.ModelToWorld = _entityRenderer != null && _entityRenderer.ActorAnchors.TryGetValue(slot.ActorServerId, out var anchor)
                    ? anchor.ModelToWorld
                    : slot.FallbackModelToWorld;
                // A zone-in event's scene can start before its zone is loaded, and the load drops the effect meshes.
                UploadActorEffectMeshes(slot.Effects);
                if (!Matrix4x4.Invert(slot.ModelToWorld, out var worldToModel)) continue;
                var actorFrame = new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToModel), dayFraction, daylight,
                    Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToModel)), dayOfWeek, moonPhase);
                // Camera-following world generators (SceneEffectPlayer.FollowsCameraPosition): the actor's frame, moved across
                // the ground (display x / z) to the camera.
                slot.FollowToWorld = slot.ModelToWorld;
                slot.FollowToWorld.M41 = camera.Position.X;
                slot.FollowToWorld.M43 = camera.Position.Z;
                var followFrame = Matrix4x4.Invert(slot.FollowToWorld, out var worldToFollow)
                    ? new ZoneParticleFrame(Vector3.Transform(camera.Position, worldToFollow), dayFraction, daylight,
                        Vector3.Normalize(Vector3.TransformNormal(camera.Forward, worldToFollow)), dayOfWeek, moonPhase)
                    : actorFrame;
                slot.Player.Update(frames, actorFrame, cameraFrame, followFrame);
                if (slot.Player.IsIdle) _idleSceneEffects.Add(key);
            }
            foreach (var key in _idleSceneEffects)
            {
                if (!_sceneEffectTasks.ContainsValue(key)) _sceneEffects.Remove(key);
            }
        }

        private void StartSceneEffect(Gordian.Engine.Events.SceneEffectEvent entry, ResourceManager? resourceManager)
        {
            if (entry.Resource == null || resourceManager == null) return;
            var key = (entry.FileId, entry.CasterServerId);
            if (!_sceneEffects.TryGetValue(key, out var slot))
            {
                var effects = resourceManager.GetSceneEffects(entry.FileId);
                if (effects == null)
                {
                    GordianLog.Debug(LogCategories.Event, $"Scene effects of file {entry.FileId}: none drawn (no generator this client draws); task {entry.Routine} plays nothing.");
                    return;
                }
                slot = new SceneEffectSlot
                {
                    Player = new SceneEffectPlayer(entry.Resource, effects, unchecked(entry.FileId * 31 + (int)entry.CasterServerId)),
                    Effects = effects,
                    ActorServerId = entry.CasterServerId,
                };
                _sceneEffects[key] = slot;
                UploadActorEffectMeshes(effects);
            }
            // The actor's place as the event shows it, in the entity renderer's model frame (internal axes to display).
            var position = new Vector3(-entry.Origin.X, -entry.Origin.Y, entry.Origin.Z);
            slot.FallbackModelToWorld = EntityModelFrame * Matrix4x4.CreateRotationY(-entry.Heading - MathF.PI) * Matrix4x4.CreateTranslation(position);
            if (slot.Player.Start(entry.TaskId, entry.Routine)) _sceneEffectTasks[entry.TaskId] = key;
        }

        private void ClearSceneEffects()
        {
            _sceneEffects.Clear();
            _sceneEffectTasks.Clear();
        }

        /// <summary>The entity renderer's model-to-display turn (180 degrees about X), for actors placed without it.</summary>
        private static readonly Matrix4x4 EntityModelFrame = Matrix4x4.CreateScale(1.0f, -1.0f, -1.0f);

        /// <summary>
        /// Queues the scene effects' live particles: camera-following generators in the camera's frame, the others in
        /// their actor's frame at the joint reference they attach to (the model origin for unattached ones).
        /// </summary>
        private void AddSceneEffectDraws(ViewportCamera camera)
        {
            foreach (var slot in _sceneEffects.Values)
            {
                if (!_actorEffectMeshes.TryGetValue(slot.Effects, out var byLayer)) continue;
                ActorAnchor? anchor = _entityRenderer != null && _entityRenderer.ActorAnchors.TryGetValue(slot.ActorServerId, out var drawn) ? drawn : null;
                float distance = Vector3.Distance(camera.Position, slot.ModelToWorld.Translation);
                foreach (var (layer, emitter) in slot.Player.Instance.Emitters)
                {
                    if (emitter.Particles.Count == 0 || !byLayer.TryGetValue(layer, out var meshes)) continue;
                    Matrix4x4 frame;
                    float sortDistance = distance;
                    float sizeScale = 1f;
                    // A child generator is placed by its parent's attachment and space, not its own header's (#593).
                    var placement = slot.Player.Instance.PlacementOf(emitter.Template);
                    if (SceneEffectPlayer.FollowsCameraPosition(placement))
                    {
                        frame = DisplayFlip * slot.FollowToWorld;
                    }
                    else if (SceneEffectPlayer.IsCameraSpace(placement))
                    {
                        (frame, sizeScale) = CameraSpaceFrame(emitter.Template.Definition, placement, _cameraToWorld, _cameraNearClip, _cameraFieldOfView);
                        sortDistance = 0.0f;
                    }
                    else
                    {
                        frame = DisplayFlip * JointFrame(placement, anchor) * slot.ModelToWorld;
                    }
                    foreach (var mesh in meshes) _effectDrawList.Add(new EffectDraw(mesh, sortDistance, emitter, frame, SizeScale: sizeScale));
                }
            }
        }

        /// <summary>
        /// How far beyond the near plane a camera-space generator nearer than it is moved (<see cref="CameraSpaceFrame"/>).
        /// </summary>
        internal const float CameraSpaceNearMargin = 1.5f;

        /// <summary>
        /// The vertical lens camera-space generators are drawn with, whatever the camera's: retail draws the rank-up banner
        /// the same size at 40 and 80 degrees (362 and 367 px wide at 1920 x 1080, its lens set with the retail camera
        /// tool, local LSB, 2026-12-11, #1032), and that size is GordianXI's at the default 57.5 (368 px offscreen, 377 in
        /// game with the camera posed at 57.5). *Measured* for the banner only.
        /// </summary>
        internal const float CameraSpaceFieldOfViewDegrees = Gordian.Engine.Graphics.ViewportCamera.DefaultFieldOfViewDegrees;

        /// <summary>
        /// The frame a camera-space generator (setup flag 0x04) is drawn in, and the size scale its particles take on top
        /// of it: <paramref name="cameraToWorld"/>, scaled about the eye.
        /// <list type="bullet">
        /// <item>Across the view (x, y) by the camera's lens over <see cref="CameraSpaceFieldOfViewDegrees"/>, so the
        /// generator covers the same part of the screen whatever the camera's lens (<paramref name="fieldOfView"/>, vertical,
        /// radians), as retail draws it.</item>
        /// <item>As a whole, when the generator's base lies nearer than the near plane, to put it
        /// <see cref="CameraSpaceNearMargin"/> times the near plane away. A uniform scale about the eye leaves the picture
        /// as it was and changes only the clipping. The rank-up banners of op 0x7D (file 5112 + n: <c>g0r0</c> and the other
        /// letters) are authored 0.021 in front of the eye, under GordianXI's 0.1 near plane, so they were clipped whole
        /// (#1032); the blink cards of Port Jeuno 324 (0.3) are not moved.</item>
        /// </list>
        /// Particles that face the camera in world space take only their position from the frame
        /// (<see cref="DrawEmitterParticles"/>), so they get the scale across the view as their size; the others get it
        /// through the frame. The depth is <paramref name="placement"/>'s, the generator that places
        /// <paramref name="generator"/> (its parent, for a child-only generator, #593); the billboard is
        /// <paramref name="generator"/>'s own.
        /// </summary>
        internal static (Matrix4x4 Frame, float SizeScale) CameraSpaceFrame(ParticleGeneratorDefinition generator, ParticleGeneratorDefinition placement,
            Matrix4x4 cameraToWorld, float nearClip, float fieldOfView)
        {
            float depth = placement.Setup?.BasePosition.Z ?? 0f;
            float wanted = nearClip * CameraSpaceNearMargin;
            float near = depth > 0f && depth < wanted ? wanted / depth : 1f;
            float lens = MathF.Tan(fieldOfView * 0.5f) / MathF.Tan(CameraSpaceFieldOfViewDegrees * MathF.PI / 360f);
            float across = near * lens;
            if (near == 1f && MathF.Abs(lens - 1f) < 1e-5f) return (cameraToWorld, 1f);
            return (Matrix4x4.CreateScale(across, across, near) * cameraToWorld, FacesTheCameraInWorld(generator) ? across : 1f);
        }

        /// <summary>
        /// Where an actor's generator sits in its model space: the joint reference it attaches to (the model origin for an
        /// unattached one or an actor not drawn). A generator held in the hand (SourceActorWeapon) also turns with the grip:
        /// Upper Jeuno 10221's sword glow (70831 <c>gwep</c>, its sparks authored half a yalm along the blade from reference 46)
        /// lay off Tenzen's blade while only the grip's position was taken (#237 round 1).
        /// </summary>
        private static Matrix4x4 JointFrame(ParticleGeneratorDefinition definition, ActorAnchor? anchor)
        {
            if (definition.AttachType == ParticleAttachType.None || anchor is not { } posed) return Matrix4x4.Identity;
            int reference = ActorEffectInstance.GetJointReference(definition);
            Vector3 joint = Skeleton.ResolveJointReference(posed.Skeleton, posed.Pose.Translations, posed.Pose.Rotations, posed.Pose.Scales, reference);
            if (definition.AttachType != ParticleAttachType.SourceActorWeapon) return Matrix4x4.CreateTranslation(joint);
            var rotation = Skeleton.ResolveJointReferenceRotation(posed.Skeleton, posed.Pose.Rotations, reference);
            return Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(joint);
        }

        /// <summary>
        /// How long a weather emitter's live particles take to fade out when its weather ends (60 Hz frames): GordianXI's
        /// choice, about the length of a sky blend; retail's is not measured.
        /// </summary>
        internal const float WeatherFadeOutFrames = 120f;

        /// <summary>
        /// Advances every zone emitter on the 60 Hz effect clock; the first frame after a zone load pre-warms them so the
        /// shoreline is not empty while the first waves roll in. Weather emitters run only under their weather.
        /// </summary>
        private void UpdateZoneEmitters(ViewportCamera camera, ZoneEnvironmentSettings environment, float deltaSeconds)
        {
            _effectWeather = ResolveZoneEffectWeather(environment.WeatherId ?? "fine");
            // In a voyage zone the emitters are simulated in the scenery's frame, so they see the eye there (#403).
            Vector3 eye = camera.Position, forward = camera.Forward;
            if (!_sceneryTransform.IsIdentity && Matrix4x4.Invert(_sceneryTransform, out var toScenery))
            {
                eye = Vector3.Transform(eye, toScenery);
                forward = Vector3.TransformNormal(forward, toScenery);
            }
            var frame = new ZoneParticleFrame(ToDisplay(eye), environment.TimeOfDayHours / 24.0f, StrongestLight(environment),
                ToDisplay(forward), CurrentDayOfWeek(), CurrentMoonPhaseIndex(),
                // An indoor zone (a dungeon, #612) keeps camera-attached weather out, as a sub-environment does.
                environment.Indoors || IsViewerInSubEnvironment(camera.Position),
                // Generators' own cull and fade distances scale with the draw-distance preset (authored at Retail, #653).
                EmitDistanceScale: environment.GeneratorDistanceMultiplier);
            // The vessel's own emitters (its wake, lamps, the sea around it) see the eye where it is.
            var vesselFrame = _sceneryTransform.IsIdentity ? frame : frame with { CameraRawPosition = ToDisplay(camera.Position), CameraRawForward = ToDisplay(camera.Forward) };
            float emitterFrames = _emittersWarm ? Math.Clamp(deltaSeconds, 0.0f, 0.25f) * 60.0f : EmitterWarmupFrames;
            // Lightning strikes and other short weather routines start their generators at random.
            _weatherRoutines?.Update(_emittersWarm ? emitterFrames : 0.0f, _effectWeather,
                template => _emittersByTemplate.TryGetValue(template, out var triggered) ? triggered : null);
            // Routines the server names (S2C 0x039 map schedulers: Alzadaal's Runic Portals) or an event starts (0x2D /
            // 0x60 sub 2) and ends (0x51) play on the zone's emitters (#210, #226).
            if (World != null && _emitters.Count > 0)
            {
                _mapSchedulerRequests.Clear();
                World.TakeMapSchedulers(_mapRoutineZoneId, _mapSchedulerRequests);
                foreach (var request in _mapSchedulerRequests)
                {
                    bool known = PlayMapScheduler(request);
                    if (!known) GordianLog.Debug(LogCategories.Graphics, $"Map scheduler '{request.Routine}' names no routine of zone {_mapRoutineZoneId}.");
                    else GordianLog.Debug(LogCategories.Graphics, $"Zone routine '{request.Routine}' {(request.Stop ? "stopped" : "started")} (actors {request.CasterServerId:X8} / {request.TargetServerId:X8}); {_mapRoutines!.RunningCount} running in zone {_mapRoutineZoneId}.");
                }
            }
            // Doors play their own routines as they open and close (#227).
            UpdateDoorEffects();
            _bindAttached ??= BindAttached;
            _mapRoutines?.Update(_emittersWarm ? emitterFrames : 0.0f,
                template => _emittersByTemplate.TryGetValue(template, out var triggered) ? triggered : null, _bindAttached);
            // Generators that ride an actor run in its model space (#232).
            UpdateAttachedEmitters(camera, environment, _emittersWarm ? Math.Clamp(deltaSeconds, 0.0f, 0.25f) * 60.0f : 0.0f);
            foreach (var (emitterLayer, emitter) in _emitters)
            {
                if (emitterLayer.IsActorAttached) continue;
                // Weather emitters run only under their weather. When it ends they stop emitting and their particles fade out
                // (round 2 E1: the birds all vanished in one frame); when it returns they start afresh.
                if (emitterLayer.WeatherIds.Count > 0 && !emitterLayer.WeatherIds.Contains(_effectWeather))
                {
                    if (emitter.Particles.Count > 0)
                    {
                        emitter.Retire(WeatherFadeOutFrames);
                        emitter.Update(emitterFrames, frame);
                    }
                    continue;
                }
                if (emitter.IsRetiring) emitter.Resume();
                emitter.Update(emitterFrames, emitterLayer.OnVessel ? vesselFrame : frame);
            }
            _emittersWarm = true;
            _lastEmitterFrame = frame;
            _lastEmitterFrames = emitterFrames;
        }

        private ZoneParticleFrame? _lastEmitterFrame;
        private float _lastEmitterFrames;

        /// <summary>
        /// Fills the frame's point-light table from the running light generators: each slot takes its generator's live
        /// particle (display-space position, range x range multiplier, colour and power; the rule is at
        /// <see cref="PointLightTableLayout"/>).
        /// </summary>
        private void UploadPointLights()
        {
            Array.Clear(_lightTable);
            if (EnableZoneEffects)
            {
                foreach (var (layer, emitter) in _pointLights)
                {
                    if (layer.WeatherIds.Count > 0 && !layer.WeatherIds.Contains(_effectWeather)) continue;
                    WriteLight(emitter, layer.PointLightSlot, Matrix4x4.Identity);
                }
                WriteInteriorLights();
            }
            _commandList.UpdateBuffer(_lightTableBuffer, 0, _lightTable);
        }

        /// <summary>Writes one light generator's live particle into its slot of the light table (see <see cref="UploadPointLights"/>).</summary>
        private void WriteLight(ZoneParticleEmitter emitter, int slot, Matrix4x4 transform)
        {
            const int colorBase = PointLightTableLayout.Slots * 4;
            if ((uint)slot >= PointLightTableLayout.Slots) return;
            ZoneParticle? light = null;
            foreach (var particle in emitter.Particles)
            {
                if (!particle.IsExpired) { light = particle; break; }
            }
            if (light == null) return;
            float range = light.LightRange * light.LightRangeMultiplier;
            float power = light.LightTheta * light.LightThetaMultiplier * light.ColorMultiplier.W;
            if (range <= 0.0f || power <= 0.0f) return;
            var position = Vector3.Transform(ToDisplay(light.WorldPosition), transform);
            _lightTable[slot * 4] = position.X;
            _lightTable[slot * 4 + 1] = position.Y;
            _lightTable[slot * 4 + 2] = position.Z;
            _lightTable[slot * 4 + 3] = range;
            // Colour bytes are 0x80-neutral, like the vertex colours they multiply.
            _lightTable[colorBase + slot * 4] = 2f * light.Color.X;
            _lightTable[colorBase + slot * 4 + 1] = 2f * light.Color.Y;
            _lightTable[colorBase + slot * 4 + 2] = 2f * light.Color.Z;
            _lightTable[colorBase + slot * 4 + 3] = power;
        }

        /// <summary>
        /// Finds once the sub-environment of the floor under a lit zone effect (see <see cref="EffectSceneUniform"/>).
        /// </summary>
        private void ProbeEffectEnvironment(GpuWeatherSkySubmesh effectMesh)
        {
            var layer = effectMesh.Layer;
            if (LoadedZone == null || !layer.IsWorldEffect || !layer.LightingEnabled || effectMesh.FollowCamera || _effectEnvironments.ContainsKey(layer)) return;
            var floor = ZoneRaycaster.FindFloor(LoadedZone, effectMesh.BasePosition + new Vector3(0.0f, 1.0f, 0.0f), 12.0f);
            _effectEnvironments[layer] = floor != null && !string.IsNullOrEmpty(floor.EnvironmentId) ? floor.EnvironmentId : null;
        }

        /// <summary>
        /// The scene uniform a zone effect is drawn with. A lit effect over a cave's or interior's floor takes that
        /// sub-environment's sun and ambient, as the placements and actors there do; the rest take the zone's.
        /// Bastok Metalworks' entrance overlays (<c>ent_</c>, <c>ent1</c>: translucent copies of the floor and walls) lit by
        /// the outdoor noon sun made the hall about twice as bright as retail (#428 round 1, retail capture image-6).
        /// The floor under the generator is an inference, following the actors' rule.
        /// </summary>
        private ZoneSceneUniform EffectSceneUniform(WeatherSkyLayer layer, ZoneSceneUniform sceneUniform) =>
            _effectEnvironments.TryGetValue(layer, out var id) && id != null && _subEnvironmentUniforms.TryGetValue(id, out var sub)
                ? sub
                : sceneUniform;

        /// <summary>
        /// True while the floor under the camera belongs to a placement linked to a sub-environment (a cave or interior).
        /// The client picks the viewer's environment from the floor under the camera; re-cast only when the eye moves.
        /// The sound takes the zone's indoor ambient loop there too (#1026, <see cref="ViewerFloor"/>).
        /// </summary>
        private bool IsViewerInSubEnvironment(Vector3 eye)
        {
            if (LoadedZone == null) return false;
            if (!(Vector3.DistanceSquared(eye, _viewerFloorProbe) < 0.25f))
            {
                _viewerFloorProbe = eye;
                var floor = ZoneRaycaster.FindFloor(LoadedZone, eye, 500.0f);
                _viewerInSubEnvironment = floor != null && !string.IsNullOrEmpty(floor.EnvironmentId);
            }
            return _viewerInSubEnvironment;
        }

        /// <summary>
        /// The stronger of the model sun and moon light colors, for daylight-tinted particles.
        /// </summary>
        private static Vector3 StrongestLight(ZoneEnvironmentSettings environment)
        {
            var sun = environment.ModelSunColor;
            var moon = environment.ModelMoonColor;
            // Light colours are no longer clamped at conversion; particle tints saturate at 1 like a vertex colour.
            return Vector3.Min(Vector3.One, sun.X + sun.Y + sun.Z >= moon.X + moon.Y + moon.Z ? sun : moon);
        }

        /// <summary>
        /// The weather set whose sky layers draw for the server's weather: the weather itself when the zone authors a sky for
        /// it, otherwise the clear set (<see cref="ZoneEnvironmentData.ResolveWeather"/>, #1024).
        /// </summary>
        private string ResolveZoneWeather(string weather) => LoadedZone?.EnvironmentData?.ResolveWeather(weather) ?? weather;

        /// <summary>The weather whose world effects run (<see cref="ZoneEnvironmentData.ResolveEffectWeather"/>).</summary>
        private string ResolveZoneEffectWeather(string weather) => LoadedZone?.EnvironmentData?.ResolveEffectWeather(weather) ?? weather;

        private static Vector3 EvaluateClockScale(KeyFrameCurve?[]? curves, Vector3 scale, float dayFraction)
        {
            if (curves == null) return scale;
            float t = Math.Clamp(dayFraction, 0.0f, 1.0f);
            return new Vector3(
                curves[0]?.Evaluate(t) ?? scale.X,
                curves[1]?.Evaluate(t) ?? scale.Y,
                curves[2]?.Evaluate(t) ?? scale.Z);
        }

        /// <summary>
        /// All-or-nothing visibility of the sun or moon for its lens flare, standing in for the client's occlusion query:
        /// a ray from the eye toward the light against the zone's opaque geometry, re-cast only when the eye or the light
        /// has moved noticeably.
        /// </summary>
        private bool IsLightSourceVisible(ParticleAttachType source, Vector3 eye, Vector3 direction)
        {
            if (LoadedZone == null) return true;
            if (_lightSourceVisibility.TryGetValue(source, out var cached) &&
                Vector3.DistanceSquared(cached.Eye, eye) < 0.25f &&
                Vector3.Dot(cached.Direction, direction) > 0.99999f)
            {
                return cached.Visible;
            }

            bool visible = !ZoneRaycaster.IsOccluded(LoadedZone, eye, direction, 900.0f);
            _lightSourceVisibility[source] = (eye, direction, visible);
            return visible;
        }

        private static Vector3 EvaluateClockVector(KeyFrameCurve?[]? curves, float dayFraction)
        {
            if (curves == null) return Vector3.Zero;
            float t = Math.Clamp(dayFraction, 0.0f, 1.0f);
            return new Vector3(curves[0]?.Evaluate(t) ?? 0.0f, curves[1]?.Evaluate(t) ?? 0.0f, curves[2]?.Evaluate(t) ?? 0.0f);
        }

        /// <summary>
        /// Generator texture factor: base color (with R/G/B replaced by any time-of-day color curves), modulate-2x by
        /// the weekday and moon-phase tints, alpha scaled by the time-of-day clock curve, clamped to [0, 1].
        /// </summary>
        internal static Vector4 ComputeSkyTextureFactor(WeatherSkyLayer layer, int dayOfWeek, int moonPhaseIndex, float dayFraction)
        {
            Vector4 factor = layer.BaseColor;
            if (layer.ClockColorCurves is { } colorCurves)
            {
                float t = Math.Clamp(dayFraction, 0.0f, 1.0f);
                if (colorCurves[0] != null) factor.X = colorCurves[0]!.Evaluate(t);
                if (colorCurves[1] != null) factor.Y = colorCurves[1]!.Evaluate(t);
                if (colorCurves[2] != null) factor.Z = colorCurves[2]!.Evaluate(t);
            }
            if (layer.DayOfWeekColors is { Length: > 0 } dayColors)
            {
                factor *= dayColors[Math.Clamp(dayOfWeek, 0, dayColors.Length - 1)] * 2.0f;
            }
            if (layer.MoonPhaseColors is { Length: > 0 } phaseColors)
            {
                factor *= phaseColors[Math.Clamp(moonPhaseIndex, 0, phaseColors.Length - 1)] * 2.0f;
            }
            if (layer.ClockAlphaCurve != null)
            {
                factor.W *= layer.ClockAlphaCurve.Evaluate(Math.Clamp(dayFraction, 0.0f, 1.0f));
            }
            // A blend-opcode alpha override replaces the colour's alpha (xi-model-viewer runtime.js getColor).
            if (layer.AlphaOverride is byte alphaOverride)
            {
                factor.W = alphaOverride / 255.0f;
            }
            return Vector4.Clamp(factor, Vector4.Zero, Vector4.One);
        }

        /// <summary>
        /// Screen position (NDC) of one lens-flare sprite: the light source's projected position scaled along the line
        /// through the screen centre (offset 0 on the source, 0.5 at the centre, 1 opposite). Returns false when the
        /// source is behind the camera or well off-screen, where the client draws no flare.
        /// Flare layout referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/js/particleDrawer.js drawLensFlares, after xim).
        /// </summary>
        internal static bool TryComputeFlareCenter(Vector3 sourceWorld, Matrix4x4 viewProjection, float offset, out Vector2 center)
        {
            center = Vector2.Zero;
            Vector4 clip = Vector4.Transform(new Vector4(sourceWorld, 1.0f), viewProjection);
            if (clip.W <= 0.0f) return false;

            var ndc = new Vector2(clip.X / clip.W, clip.Y / clip.W);
            if (MathF.Abs(ndc.X) > 1.6f || MathF.Abs(ndc.Y) > 1.6f) return false;

            center = ndc * (1.0f - 2.0f * offset);
            return true;
        }

        /// <summary>
        /// Orients a Section 0x2E celestial disc (authored facing local -X) toward the camera.
        /// </summary>
        private static Matrix4x4 CreateCelestialDiscMatrix(ViewportCamera camera, Vector3 center, Vector3 scale)
        {
            Vector3 toCamera = Vector3.Normalize(camera.Position - center);
            Vector3 sourceNormal = new Vector3(-1f, 0f, 0f);
            float dot = Vector3.Dot(sourceNormal, toCamera);
            Quaternion rot;
            if (dot > 0.9999f)
            {
                rot = Quaternion.Identity;
            }
            else if (dot < -0.9999f)
            {
                rot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
            }
            else
            {
                Vector3 cross = Vector3.Cross(sourceNormal, toCamera);
                rot = Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1.0f + dot));
            }
            return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(center);
        }

        /// <summary>
        /// Maps display-local particle axes (raw DAT axes with X and Y flipped) onto a camera-facing frame: local X to
        /// camera left, local Y to <paramref name="up"/>, local Z to the view direction.
        /// </summary>
        private static Matrix4x4 CreateBillboardBasis(Vector3 right, Vector3 up, Vector3 forward) => new(
            -right.X, -right.Y, -right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            forward.X, forward.Y, forward.Z, 0f,
            0f, 0f, 0f, 1f);

        /// <summary>
        /// How far the moon's phase card turns clockwise on screen: a fixed quarter turn at every hour. *Inference* from
        /// the maintainer's retail captures (#469): Lower Jeuno at 05:11 (round 1 of 2026-10-27, image-2) and 04:17, and
        /// Valkurm Dunes at moonrise, 20:33 (round 1 of 2026-10-29, image-25 and image-1), all show the waxing half-moon
        /// card the same way round, lit toward the lower right (in <c>moonshap</c> it is lit toward the upper right). The
        /// 04:17 and 20:33 moons correlate 0.94 with each other. Against them, offscreen renders turned 60-120 degrees peak
        /// at 90 (0.76 / 0.80), while a vertical flip scores 0.12-0.47. The generator (<c>weat/*/moon</c>, XYZ billboard)
        /// authors no rotation.
        /// </summary>
        internal const float MoonCardTurn = MathF.PI / 2.0f;

        /// <summary>
        /// XYZ billboard for a sprite-sheet card stored in display axes (-x, -y, z): the card's image-left
        /// (raw -X) maps to screen left and image-top (raw -Y) to screen top, as xim's LOOK_AT_NEG_Z basis does,
        /// turned clockwise on screen by <paramref name="screenRoll"/> radians.
        /// </summary>
        internal static Matrix4x4 CreateCameraFacingCardMatrix(ViewportCamera camera, Vector3 center, Vector3 scale, float screenRoll = 0.0f)
        {
            float cos = MathF.Cos(screenRoll), sin = MathF.Sin(screenRoll);
            Vector3 right = (camera.Right * cos - camera.Up * sin) * -scale.X;
            Vector3 up = (camera.Right * sin + camera.Up * cos) * scale.Y;
            Vector3 forward = camera.Forward * scale.Z;
            return new Matrix4x4(
                right.X, right.Y, right.Z, 0f,
                up.X, up.Y, up.Z, 0f,
                forward.X, forward.Y, forward.Z, 0f,
                center.X, center.Y, center.Z, 1f);
        }

        /// <summary>
        /// A sub-environment's scene uniform for the frame being drawn: a slice of the frame's upload ring (#695), written
        /// each frame by <c>UpdateSubEnvironmentScenes</c>. Null until the first frame writes it.
        /// </summary>
        private sealed class SubEnvironmentScene
        {
            public ResourceSet? Set { get; set; }

            // Reused every frame so lighting a sub-environment allocates nothing (#724).
            public EnvironmentKeyframe Current { get; } = new();
            public EnvironmentKeyframe Previous { get; } = new();
            public EnvironmentKeyframe Blend { get; } = new();
            public ZoneEnvironmentSettings Lighting { get; } = new();

            public static readonly Vector3 DefaultSunDirection = new ZoneEnvironmentSettings().SunDirection;
        }

        /// <summary>One scene entry per sub-environment of the zone (this renderer's, rewritten each frame).</summary>
        private static Dictionary<string, SubEnvironmentScene> CreateSubEnvironmentScenes(ZoneGeometry? zone)
        {
            var scenes = new Dictionary<string, SubEnvironmentScene>(StringComparer.OrdinalIgnoreCase);
            if (zone?.EnvironmentData == null) return scenes;
            foreach (string id in zone.EnvironmentData.SubEnvironmentIds) scenes[id] = new SubEnvironmentScene();
            return scenes;
        }

        /// <summary>Forgets the scene entries (their sets belong to the upload ring).</summary>
        private static void DisposeSubEnvironmentScenes(Dictionary<string, SubEnvironmentScene> scenes) => scenes.Clear();

        /// <summary>
        /// Fills each sub-environment's scene uniform: the frame's camera and fog with that environment's own lights
        /// (indoor sun and ambient, no moon), as the legacy client lights each placement by its linked environment.
        /// </summary>
        private void UpdateSubEnvironmentScenes(ZoneSceneUniform sceneUniform, ZoneEnvironmentSettings environment) =>
            UpdateSubEnvironmentScenes(LoadedZone?.EnvironmentData, _subEnvironmentScenes, _subEnvironmentUniforms, _subEnvironmentActorLights, sceneUniform, environment);

        /// <summary>Fills the scene uniforms of one set of sub-environments (the zone's, or a building interior's, #68).</summary>
        private void UpdateSubEnvironmentScenes(ZoneEnvironmentData? data, Dictionary<string, SubEnvironmentScene> scenes,
            Dictionary<string, ZoneSceneUniform> uniforms, Dictionary<string, ActorLighting>? actorLights, ZoneSceneUniform sceneUniform, ZoneEnvironmentSettings environment)
        {
            if (data == null) return;
            foreach (var (id, scene) in scenes)
            {
                var uniform = sceneUniform;
                var keyframe = data.InterpolateSubEnvironment(id, environment.TimeOfDayHours, environment.WeatherId, scene.Current);
                // Across a weather change the sub-environment's lights fade as the zone's do (WeatherCrossFade).
                if (keyframe != null && environment.PreviousWeatherId is { } previousWeather &&
                    data.InterpolateSubEnvironment(id, environment.TimeOfDayHours, previousWeather, scene.Previous) is { } previous)
                {
                    keyframe = EnvironmentKeyframe.Lerp(previous, keyframe, Math.Clamp(environment.WeatherBlend, 0.0f, 1.0f), keyframe.Hour, scene.Blend);
                }
                if (keyframe != null)
                {
                    var lighting = scene.Lighting;
                    // A keyframe sets the light direction only indoors; outdoors it stays the settings' default, as on the
                    // fresh settings each frame made before the reuse.
                    if (!keyframe.Indoors) lighting.SunDirection = SubEnvironmentScene.DefaultSunDirection;
                    lighting.ApplyKeyframe(keyframe);
                    if (actorLights != null) actorLights[id] = ActorLighting.From(lighting);
                    uniform.SunDirection = new Vector4(lighting.SunDirection, 0.0f);
                    uniform.SunColor = new Vector4(lighting.SunColor, 1.0f);
                    uniform.AmbientColor = new Vector4(lighting.AmbientColor, 1.0f);
                    uniform.MoonColor = new Vector4(lighting.MoonColor, 1.0f);
                }
                scene.Set = _uploads.PushUniform(_sceneLayout, uniform);
                uniforms[id] = uniform;
            }
        }

        /// <summary>
        /// Draws the moving platforms' parts offset by each platform's live height (a per-draw world translation in the
        /// scene uniform of the part's environment, restored afterwards).
        /// </summary>
        private void DrawMovingPlatforms(ZoneSceneUniform sceneUniform, BoundingFrustum frustum, ref int draws, ref int visible, ref int culled)
        {
            if (_platformSubmeshes.Count == 0) return;
            foreach (var submesh in _platformSubmeshes)
            {
                float offset = 0.0f;
                foreach (var platform in _platformHeights)
                {
                    if (platform.Platform.Id == submesh.PlatformId) { offset = platform.Offset; break; }
                }

                // Internal +Y is down; display space is (-X, -Y, Z).
                var shift = new Vector3(0.0f, -offset, 0.0f);
                if (!PassesZoneVisibility(submesh)) continue;
                if (!frustum.IntersectsBox(submesh.MinBounds + shift, submesh.MaxBounds + shift))
                {
                    culled++;
                    continue;
                }

                var moved = SceneUniformFor(submesh, sceneUniform);
                moved.World = Matrix4x4.CreateTranslation(shift) * _sceneryTransform;

                SetPlacedPipeline(ForSubmesh(submesh.IsBlend ? _terrainBlendPipeline : submesh.IsFoliage ? _cutoutPipeline : _pipeline, submesh.NoCull));
                _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, moved));
                _commandList.SetGraphicsResourceSet(1, _textureCache.GetOrCreateResourceSet(submesh.TextureName, _activeDecodedTextures));
                _commandList.SetGraphicsResourceSet(2, submesh.LightSet ?? _noLightSet);
                _commandList.SetVertexBuffer(0, submesh.VertexBuffer);
                _commandList.SetIndexBuffer(submesh.IndexBuffer, IndexFormat.UInt16);
                _commandList.DrawIndexed(submesh.IndexCount, 1, submesh.IndexStart, 0, 0);
                draws++;
                visible++;
            }
        }

        /// <summary>
        /// Draws the door leaves at their door's live pose (<see cref="DoorAnimator"/>, driven by the door entities'
        /// status): a per-draw world transform in the scene uniform of the leaf's environment, restored afterwards.
        /// </summary>
        private void DrawDoors(ZoneSceneUniform sceneUniform, BoundingFrustum frustum, ref int draws, ref int visible, ref int culled)
        {
            if (_doorSubmeshes.Count == 0) return;
            double now = Gordian.Core.World.SceneClock.Seconds;
            if (World != null) _doorAnimator?.Update(World, now);

            foreach (var submesh in _doorSubmeshes)
            {
                var pose = _doorAnimator?.GetPose(submesh.DoorId, submesh.DoorPart, now) ?? DoorLeafPose.Shut;
                // The leaf moves in internal space; its vertices are in display space (-X, -Y, Z), a flip that is its own inverse.
                var world = pose == DoorLeafPose.Shut
                    ? Matrix4x4.Identity
                    : DisplayFlip * DoorAnimator.LeafTransform(submesh.DoorPlacement, pose) * DisplayFlip;
                // A vessel's doors stay in the passengers' frame (#403 round 2); the scenery's move with it.
                bool vesselDoor = LoadedZone?.Vessel?.DoorLeaves.ContainsKey(submesh.DoorId) == true;
                if (!PassesZoneVisibility(submesh, sceneryFrame: !vesselDoor)) continue;
                var (min, max) = BoxBounds.Transform(submesh.MinBounds, submesh.MaxBounds, world);
                if (!(vesselDoor ? _cameraFrustum ?? frustum : frustum).IntersectsBox(min, max))
                {
                    culled++;
                    continue;
                }

                var moved = SceneUniformFor(submesh, sceneUniform);
                moved.World = vesselDoor ? world : world * _sceneryTransform;

                SetPlacedPipeline(ForSubmesh(submesh.IsBlend ? _terrainBlendPipeline : submesh.IsFoliage ? _cutoutPipeline : _pipeline, submesh.NoCull));
                _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, moved));
                _commandList.SetGraphicsResourceSet(1, _textureCache.GetOrCreateResourceSet(submesh.TextureName, _activeDecodedTextures));
                _commandList.SetGraphicsResourceSet(2, submesh.LightSet ?? _noLightSet);
                _commandList.SetVertexBuffer(0, submesh.VertexBuffer);
                _commandList.SetIndexBuffer(submesh.IndexBuffer, IndexFormat.UInt16);
                _commandList.DrawIndexed(submesh.IndexCount, 1, submesh.IndexStart, 0, 0);
                draws++;
                visible++;
            }
        }

        /// <summary>The Mog House's furniture this frame (#93); null or empty outside one.</summary>
        public IReadOnlyList<FurnitureInstance>? Furniture { get; set; }

        // The furnishings this renderer holds a reference to (ZoneModelCache, #585), by model, and models being read again.
        private readonly Dictionary<FurnitureModel, ZoneModelCache.SharedModel> _furnitureMeshes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<ushort, System.Threading.Tasks.Task<FurnitureModel?>> _furnitureLoads = new();

        // The furniture's light references in the room on screen (FurnitureLightSet); released with the furniture.
        private DeviceBuffer? _furnitureLightRefs;
        private ResourceSet? _furnitureLightSet;

        /// <summary>
        /// Draws the furniture as <see cref="DrawDoors"/> draws a leaf: a model's meshes are uploaded once per device, around
        /// their origin, and shared by every window (#585); each piece's place is a per-draw world transform in the scene
        /// uniform. A model whose CPU copy went after an upload that has left the GPU since is read again in the background.
        /// </summary>
        private void DrawFurniture(ResourceManager? resourceManager, ZoneSceneUniform sceneUniform, BoundingFrustum frustum, ref int draws, ref int visible, ref int culled)
        {
            var furniture = Furniture;
            if (furniture == null || furniture.Count == 0) return;
            var lights = FurnitureLightSet();
            foreach (var piece in furniture)
            {
                if (GetFurnitureModel(piece.Model, resourceManager) is not { } model) continue;
                var meshes = model.Submeshes;
                foreach (var submesh in meshes)
                {
                    var (min, max) = BoxBounds.Transform(submesh.MinBounds, submesh.MaxBounds, piece.World);
                    if (!frustum.IntersectsBox(min, max))
                    {
                        culled++;
                        continue;
                    }
                    var moved = sceneUniform;
                    moved.World = piece.World;
                    SetPlacedPipeline(ForSubmesh(submesh.IsBlend ? _terrainBlendPipeline : submesh.IsFoliage ? _cutoutPipeline : _pipeline, submesh.NoCull));
                    _commandList.SetGraphicsResourceSet(0, _uploads.PushUniform(_sceneLayout, moved));
                    _commandList.SetGraphicsResourceSet(1, _textureCache.GetOrCreateResourceSet(submesh.TextureName, model.Textures));
                    _commandList.SetGraphicsResourceSet(2, lights);
                    _commandList.SetVertexBuffer(0, submesh.VertexBuffer);
                    _commandList.SetIndexBuffer(submesh.IndexBuffer, IndexFormat.UInt16);
                    _commandList.DrawIndexed(submesh.IndexCount, 1, submesh.IndexStart, 0, 0);
                    draws++;
                    visible++;
                }
            }
        }

        /// <summary>
        /// The point lights furniture takes (#950): the lights the room's own placements reference, the most referenced first,
        /// at most four. A furniture model carries no light references, and drawn without lights it stood dark grey beside the
        /// lamp-lit walls (a Mog House room's environment has no sun and a low ambient: its lamp carries it, lighting.md).
        /// Every room that shows furniture (0x121-0x123, the second floors 0x267-0x26A) has one light, <c>l_01</c> under the
        /// ceiling, and every lit placement in it references that light, so each piece is lit as the floor and walls round
        /// it are, as retail draws the Oak Bed. *Inference* from the data and the retail look: no reference says how the
        /// retail client binds lights to furniture.
        /// </summary>
        internal static int[] FurnitureLightSlots(ZoneGeometry? room)
        {
            if (room == null) return Array.Empty<int>();
            var counts = new Dictionary<int, int>();
            foreach (var group in room.MeshGroups)
            {
                foreach (int slot in group.PointLightSlots) counts[slot] = counts.GetValueOrDefault(slot) + 1;
            }
            return counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key).Take(4).Select(c => c.Key).ToArray();
        }

        /// <summary>This renderer's light set for the room's furniture (<see cref="FurnitureLightSlots"/>), made on first use in a room.</summary>
        private ResourceSet FurnitureLightSet()
        {
            if (_furnitureLightSet != null) return _furnitureLightSet;
            int[] slots = FurnitureLightSlots(LoadedZone);
            if (slots.Length == 0) return _noLightSet;
            _furnitureLightRefs = _shared.CreateLightRefsBuffer(slots);
            _furnitureLightSet = _shared.Device.ResourceFactory.CreateResourceSet(new ResourceSetDescription(_shared.LightLayout, _shared.LightTableBuffer, _furnitureLightRefs));
            return _furnitureLightSet;
        }

        /// <summary>A furnishing's shared GPU copy with this renderer's reference; null while it is being read again.</summary>
        private ZoneModelCache.SharedModel? GetFurnitureModel(FurnitureModel piece, ResourceManager? resourceManager)
        {
            if (_furnitureMeshes.TryGetValue(piece, out var held)) return held;
            var models = _shared.ZoneModels;
            var key = new ZoneModelCache.ModelKey(ZoneModelCache.ModelKind.Furniture, piece.ItemId, resourceManager?.CacheGeneration ?? 0);
            if (!models.TryAcquire(key, out var model))
            {
                if (piece.IsRenderDataReleased)
                {
                    // Gone from the GPU since its CPU copy was freed: read it again (the room's next frame names the new model).
                    if (resourceManager != null && !_furnitureLoads.ContainsKey(piece.ItemId))
                    {
                        _furnitureLoads[piece.ItemId] = System.Threading.Tasks.Task.Run(() => resourceManager.TryReloadFurnitureModel(piece.ItemId));
                    }
                    return null;
                }
                model = models.Acquire(key, 0, piece.Meshes, piece.Textures, releaseCpu: piece.ReleaseRenderData);
                if (model == null) return null;
            }
            _furnitureLoads.Remove(piece.ItemId);
            _furnitureMeshes[piece] = model!;
            return model;
        }

        /// <summary>Gives back this renderer's furniture references (the models stay on the GPU for other windows) and frees its furniture light set.</summary>
        private void ReleaseFurniture()
        {
            foreach (var model in _furnitureMeshes.Values) _shared.ZoneModels.Release(model);
            _furnitureMeshes.Clear();
            _furnitureLoads.Clear();
            _furnitureLightSet?.Dispose();
            _furnitureLightRefs?.Dispose();
            _furnitureLightSet = null;
            _furnitureLightRefs = null;
        }

        /// <summary>The frame's scene uniform set for a zone submesh: its sub-environment's, else the zone's.</summary>
        private ResourceSet SceneSetFor(GpuSubmesh submesh) =>
            submesh.EnvironmentId.Length > 0 && _subEnvironmentScenes.TryGetValue(submesh.EnvironmentId, out var scene) && scene.Set != null
                ? scene.Set
                : _frameSceneSet;

        /// <summary>The scene uniform a zone submesh is lit by this frame: its sub-environment's, else <paramref name="sceneUniform"/>.</summary>
        private ZoneSceneUniform SceneUniformFor(GpuSubmesh submesh, in ZoneSceneUniform sceneUniform) =>
            submesh.EnvironmentId.Length > 0 && _subEnvironmentScenes.ContainsKey(submesh.EnvironmentId) &&
            _subEnvironmentUniforms.TryGetValue(submesh.EnvironmentId, out var subUniform)
                ? subUniform
                : sceneUniform;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // The zone's GPU copy belongs to the device's zone cache: only the reference is given back.
            var resident = _resident;
            _resident = null;
            if (resident != null) _shared.Zones.Release(resident);
            foreach (var runtime in _runtimes.Values) runtime.Dispose();
            _runtimes.Clear();
            _runtime = null;
            ReleaseFurniture();
            foreach (var meshes in _actorEffectMeshes.Values)
            {
                foreach (var list in meshes.Values)
                {
                    foreach (var mesh in list) mesh.Dispose();
                }
            }
            _actorEffectMeshes.Clear();
            DisposeTransportVessels();
            DisposeSubAreaInteriors();

            for (int i = 0; i < _fallbackSubmeshes.Count; i++)
            {
                _fallbackSubmeshes[i].Dispose();
            }
            _fallbackSubmeshes.Clear();
            _groundPlaneSubmesh?.Dispose();
            _groundPlaneSubmesh = null;
            _oceanWaterSubmesh?.Dispose();
            _oceanWaterSubmesh = null;

            _entityRenderer?.Dispose();
            // Waits for the frames still on the GPU before their buffers go.
            _uploads?.Dispose();
            _skyDomeRenderer?.Dispose();
            _postProcess?.Dispose();
            _scaler?.Dispose();
            _distortionPipeline?.Dispose();
            _distortionSceneSet?.Dispose();
            _distortionSceneCopy?.Dispose();
            _commandList?.Dispose();
            _pipeline?.Dispose();
            foreach (var shader in _ownedShaders) shader.Dispose();
            _ownedShaders.Clear();
            _terrainBlendPipeline?.Dispose();
            _cutoutPipeline?.Dispose();
            _blendPipeline?.Dispose();
            foreach (var culled in _culledPipelines.Values) culled.Dispose();
            _culledPipelines.Clear();
            _zeroWindBuffer?.Dispose();
            foreach (var windy in _windPipelineSet) windy.Dispose();
            _windPipelineSet.Clear();
            _windPipelines.Clear();
            _waterPipeline?.Dispose();
            _weatherSkyPipeline?.Dispose();
            _weatherSkyAdditivePipeline?.Dispose();
            _weatherSkyReverseSubtractPipeline?.Dispose();
            foreach (var effectPipeline in _effectPipelines) effectPipeline?.Dispose();
            foreach (var effectPipeline in _culledEffectPipelines) effectPipeline?.Dispose();
            _lensFlarePipeline?.Dispose();
            DisposeAoeGuideResources();
            // Layouts, the light table and the texture cache are the shared resources'.
            if (_ownsShared) _shared.Dispose();
        }
    }
}

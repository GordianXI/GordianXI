// src/Gordian.Core/Resources/Graphics/WeatherSkyDefinition.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using Gordian.Core.Resources.Models;

namespace Gordian.Core.Resources.Graphics
{
    /// <summary>
    /// Represents an attachment target for a particle generator or celestial body.
    /// Derived from community specifications in xi-model-viewer (https://github.com/vekien/xi-model-viewer)
    /// and xi-tools (xim AttachType).
    /// </summary>
    public enum ParticleAttachType : byte
    {
        None = 0x0,
        SourceActor = 0x1,
        TargetActor = 0x2,
        SourceToTargetBasis = 0x3,
        TargetActorSourceFacing = 0x4,
        SourceActorTargetFacing = 0x5,
        TargetToSourceBasis = 0x6,
        SourceActorWeapon = 0x9,
        ZoneActor0xA = 0xA,
        ZoneActor0xB = 0xB,
        ZoneActor0xC = 0xC,
        Sun = 0xE,
        Moon = 0xF
    }

    /// <summary>What the attach types say about the actors of an action.</summary>
    public static class ParticleAttachTypes
    {
        /// <summary>
        /// Whether a generator with this attach type rides the action's target rather than its actor: its effects are drawn
        /// on the target, and a sound generator's sound plays there (#875).
        /// </summary>
        public static bool RidesTarget(this ParticleAttachType attach) =>
            attach is ParticleAttachType.TargetActor or ParticleAttachType.TargetActorSourceFacing or ParticleAttachType.TargetToSourceBasis;
    }

    /// <summary>
    /// Represents a decoded weather sky layer (cloud shell, drifting weather plane, or celestial body disc).
    /// Used by the 3D viewport renderer to composite dynamic cloud layers and celestial discs over the sky dome.
    /// Protocol specification referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer)
    /// and xi-tools (xim ZoneDrawer / ParticleDrawer).
    /// </summary>
    public sealed class WeatherSkyLayer
    {
        /// <summary>
        /// Mesh or generator identifier name.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// DAT section DatId (4 characters).
        /// </summary>
        public string DatId { get; set; } = string.Empty;

        /// <summary>
        /// Weather ID under which this sky layer was declared (e.g. "fine", "suny", "clod", "mist", "rain"),
        /// or null if this is a weather-agnostic celestial body (Sun, Moon, Stars).
        /// </summary>
        public string? WeatherId { get; set; }

        /// <summary>
        /// Every weather directory this layer is authored under (celestial bodies are duplicated per weather that shows
        /// them, e.g. only `fine`/`suny` carry `star` and `moon`); empty means the layer is not weather-scoped.
        /// </summary>
        public HashSet<string> WeatherIds { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// True if this layer represents a celestial body (Sun, Moon, Stars, celestial sphere)
        /// rather than a cloud layer or weather precipitation plane.
        /// </summary>
        public bool IsCelestial { get; set; }

        /// <summary>
        /// Generator attachment type (e.g. Sun, Moon, or None).
        /// </summary>
        public ParticleAttachType AttachType { get; set; } = ParticleAttachType.None;

        /// <summary>
        /// Continuous horizontal (U) and vertical (V) drift velocity for texture coordinates.
        /// Extracted from Section 0x05 Section 3 TextureCoordinateUpdater opcodes (0x27 / 0x28).
        /// </summary>
        public Vector2 UVScroll { get; set; } = Vector2.Zero;

        /// <summary>
        /// Base position offset or authored world coordinates.
        /// </summary>
        public Vector3 Position { get; set; } = Vector3.Zero;

        /// <summary>
        /// 3D scale vector applied to this sky layer (default 1, 1, 1).
        /// </summary>
        public Vector3 Scale { get; set; } = Vector3.One;

        /// <summary>
        /// Decoded 3D mesh geometry groups for this sky layer (from Section 0x2E ZoneMesh or 0x1F ParticleMesh).
        /// </summary>
        public List<MeshGroup> MeshGroups { get; } = new();

        /// <summary>
        /// Primary texture name associated with this sky layer.
        /// </summary>
        public string TextureName { get; set; } = string.Empty;

        /// <summary>
        /// True if the geometry follows / centers on the camera eye position (standard for sky shells and cloud domes).
        /// </summary>
        public bool FollowCamera { get; set; } = true;

        /// <summary>
        /// True if atmospheric distance fog affects this layer.
        /// Celestial bodies (Sun, Moon, Stars) set this to false so they glow through atmospheric fog.
        /// </summary>
        public bool FogEnabled { get; set; } = true;

        /// <summary>
        /// True if this layer uses alpha blending.
        /// </summary>
        public bool IsBlend { get; set; } = true;

        /// <summary>
        /// True if backface culling should be disabled for this layer.
        /// </summary>
        public bool NoCull { get; set; } = false;

        /// <summary>
        /// DatId of the Section 0x05 generator that draws this layer, if one was matched.
        /// </summary>
        public string? GeneratorId { get; set; }

        /// <summary>
        /// Generator initial rotation in radians, raw DAT axes.
        /// </summary>
        public Vector3 Rotation { get; set; } = Vector3.Zero;

        /// <summary>
        /// Generator base color (Section 2 Opcode 0x16), half-range: 0.5 (0x80) is neutral.
        /// </summary>
        public Vector4 BaseColor { get; set; } = Vector4.One;

        /// <summary>
        /// Generator blend function (Section 2 Opcode 0x1E).
        /// </summary>
        public ParticleBlendFunc BlendFunc { get; set; } = ParticleBlendFunc.SrcOneAdd;

        /// <summary>
        /// Rotation velocity in radians per 60 Hz frame, raw DAT axes.
        /// </summary>
        public Vector3 RotationVelocity { get; set; } = Vector3.Zero;

        /// <summary>
        /// Time-of-day curves that set the color's R, G and B (null entries keep the base color channel), or null.
        /// </summary>
        public KeyFrameCurve?[]? ClockColorCurves { get; set; }

        /// <summary>
        /// Time-of-day curves for the X, Y and Z position offset in raw DAT axes (null entries are zero), or null.
        /// </summary>
        public KeyFrameCurve?[]? ClockPositionCurves { get; set; }

        /// <summary>
        /// Time-of-day curves that replace the X, Y and Z scale in raw DAT axes (null entries keep <see cref="Scale"/>), or null.
        /// </summary>
        public KeyFrameCurve?[]? ClockScaleCurves { get; set; }

        /// <summary>
        /// Painter's order: the drawing generator's position among its weather directory's generators in the DAT.
        /// The client draws sky generators in authored order (e.g. every weather authors its daytime sun glow before
        /// its clouds, so the sun shines through them), not by the generator's projection-bias weight.
        /// </summary>
        public int AuthoredOrder { get; set; } = int.MaxValue;

        /// <summary>
        /// Time-of-day alpha curve (Section 0x19) sampled over the 24-hour Vana'diel clock, or null.
        /// </summary>
        public KeyFrameCurve? ClockAlphaCurve { get; set; }

        /// <summary>
        /// Per-weekday modulate-2x tints (8 entries), or null.
        /// </summary>
        public Vector4[]? DayOfWeekColors { get; set; }

        /// <summary>
        /// Per-moon-phase modulate-2x tints (12 entries), or null.
        /// </summary>
        public Vector4[]? MoonPhaseColors { get; set; }

        /// <summary>
        /// True if this layer is a Section 0x21 sprite sheet whose MeshGroups are camera-facing cards,
        /// of which one is drawn (card 0, or the moon phase when <see cref="IsMoonPhaseSpriteSheet"/>).
        /// </summary>
        public bool IsSpriteSheet { get; set; }

        /// <summary>
        /// A heat-haze distortion (#603): a Section 0x05 generator with linked data type 0x22, drawn as a camera-facing quad
        /// that refracts the scene behind it (West Ronfaure's braziers, <c>f_ro/mode/ligh/s_li/dis1</c>-<c>dis5</c>), or
        /// with <see cref="IsShiftedCopy"/> an action's or scene file's shifted copy of the frame (#882). An actor effect's
        /// heat-haze mesh (setup bit 0x0010) is one too (#731).
        /// </summary>
        public bool IsDistortion { get; set; }

        /// <summary>The distortion's haze offset (init op 0x32's second float; yalms, see <c>ZoneDataLoader.HazeOffsetOf</c>).</summary>
        public float HazeOffset { get; set; }

        /// <summary>
        /// A Distortion generator (linked data type 0x22) of an action presentation or scene effect file, drawn as a
        /// shifted copy of the frame rather than a heat haze (#882): inside its quad the picture drawn so far is copied
        /// up and to the right on screen, by <see cref="HazeOffset"/> in the unit quad's own units (+-1, so that many
        /// half-widths). Utsusemi's images are these (spell files 3138-3140, <c>ds00</c> / <c>ds01</c>).
        /// </summary>
        public bool IsShiftedCopy { get; set; }

        /// <summary>
        /// The Section 0x25 weighted mesh this layer's particles blend (linked data type 0x1D); its MeshGroups then hold
        /// the first morph target, and each particle's draw blends the targets with its own weights.
        /// </summary>
        public WeightedMesh? WeightedMesh { get; set; }

        /// <summary>
        /// True if the drawn sprite-sheet card is selected by the current moon phase.
        /// </summary>
        public bool IsMoonPhaseSpriteSheet { get; set; }

        /// <summary>
        /// True if this layer is a screen-space lens flare: every card is drawn, positioned along the line from the
        /// light source's screen position through the screen centre by <see cref="FlareOffsets"/>.
        /// </summary>
        public bool IsLensFlare { get; set; }

        /// <summary>
        /// Per-card lens-flare offsets (0 = on the source, 0.5 = screen centre, 1 = opposite side).
        /// </summary>
        public IReadOnlyList<float> FlareOffsets { get; set; } = Array.Empty<float>();

        /// <summary>
        /// True if this layer is a world-space zone effect (e.g. a sea surface) rather than a sky layer: it is drawn
        /// with real depth among the zone's translucent geometry instead of at the far plane.
        /// </summary>
        public bool IsWorldEffect { get; set; }

        /// <summary>
        /// Generator lighting flag (Section 2 Opcode 0x01): vertex colors are lit by the zone's ambient, sun and moon.
        /// </summary>
        public bool LightingEnabled { get; set; }

        /// <summary>
        /// The texture's alpha channel is treated as opaque, so only the vertex alpha and the texture factor set the
        /// layer's coverage: generator render-state bit 0x1000 (Section 2 Opcode 0x01), or an alpha override
        /// (Opcode 0x1E) on a zone generator. Bibiki Bay's cave-mouth gradients (<c>ent1</c>-<c>ent4</c>) need it:
        /// their rock atlas carries a blocky alpha mask for decal sub-meshes that would otherwise cut the light-to-dark
        /// gradient into tiles. Referenced from xi-model-viewer (https://github.com/vekien/xi-model-viewer,
        /// ui/js/particle/ops/initializers.js and ui/js/particleDrawer.js, after xim).
        /// </summary>
        public bool IgnoreTextureAlpha { get; set; }

        /// <summary>
        /// The generator takes its colour from the ground behind it (<see cref="ParticleGeneratorDefinition.GroundColored"/>,
        /// Section 2 op 0x8F): its colour multiplies the ground instead of covering it. An alpha-blended one is drawn as a
        /// modulate-2x decal (the footprint <c>fmrk</c>: its dark colour darkens the ground in its own hue, in the shape of
        /// the texture's soft alpha), an additive one brightens the ground by the ground's own colour times the generator's
        /// (the foot puffs of <c>fses/fefs</c>).
        /// </summary>
        public bool GroundColored { get; set; }

        /// <summary>
        /// Fixed texture-factor alpha (0-255) from the generator's blend opcode (Section 2 Opcode 0x1E, bit 0x20),
        /// replacing the authored colour's alpha; null when the generator has none.
        /// </summary>
        public byte? AlphaOverride { get; set; }

        /// <summary>
        /// Generator depth-mask flag (Section 2 Opcode 0x01): the layer writes depth.
        /// </summary>
        public bool DepthWrite { get; set; }

        /// <summary>
        /// True if the geometry is a Section 0x1F particle mesh. Alpha-blended particle meshes whose texture-factor alpha
        /// reaches 127/255 draw fully opaque (the client's behavior on Bibiki Bay's ocean).
        /// </summary>
        public bool IsParticleMesh { get; set; }

        /// <summary>
        /// Camera-distance alpha fade from the generator (Section 3 Opcode 0x2E): 1 within FadeNear, 0 beyond FadeFar.
        /// Both zero when the generator has no fade.
        /// </summary>
        public float FadeNear { get; set; }

        /// <inheritdoc cref="FadeNear"/>
        public float FadeFar { get; set; }

        /// <summary>
        /// Camera-distance band from the generator (Section 3 Opcode 0x48), applied to static layers like
        /// <see cref="FadeNear"/>; null when the generator has none.
        /// </summary>
        public DistanceBand? DistanceBand { get; set; }

        /// <summary>
        /// For a finite-life particle emitter (e.g. shoreline surf), the generator to simulate; its particles supply
        /// position, orientation, scale, color and UV per frame. Null for static layers.
        /// </summary>
        public Gordian.Core.Resources.Graphics.ZoneEmitterTemplate? Emitter { get; set; }

        /// <summary>
        /// For a point-light generator (linked type 0x47): its zero-based slot in the ZoneDef light table, whose placements
        /// it lights. -1 for every other layer.
        /// </summary>
        public int PointLightSlot { get; set; } = -1;

        /// <summary>
        /// A zone emitter whose generator rides an actor (attach types SourceActor, TargetActor, the basis and facing
        /// variants, SourceActorWeapon and ZoneActor 0xA-0xC; #232): it is simulated in that actor's model space and drawn
        /// at the actor, bound by the routine that starts it (the entity a map scheduler or 0x2D names, or the door whose
        /// routine plays). Unbound, it neither emits nor draws. <see cref="AttachType"/> holds the generator's type.
        /// </summary>
        public bool IsActorAttached { get; set; }

        /// <summary>
        /// For a generator declared under a door directory (<c>&lt;zone&gt;/door/&lt;door id&gt;/...</c>), the door id: an
        /// actor-attached one that auto-runs rides that door entity (#227).
        /// </summary>
        public string? OwnerDoorId { get; set; }

        /// <summary>
        /// A ship zone's vessel effect (its generator is under <c>mode/ship</c>, Phanauet Channel's paddle wheel <c>su00</c>):
        /// it rides the vessel, not the scenery moving past it (#403).
        /// </summary>
        public bool OnVessel { get; set; }

        /// <summary>
        /// An entrance overlay: its generator is under a <c>mode/entr</c> directory (Lower Jeuno's <c>ent_</c> / <c>ent2</c>,
        /// Metalworks' <c>ent0</c>-<c>ent3</c>, Bibiki Bay's cave mouths, Castle Zvahl's <c>tt00</c>-<c>tt06</c>). Each is a
        /// translucent copy of the walls and floor at a building's or cave's mouth, single-sided with the winding of the
        /// placement it copies; the renderer culls its back faces as that placement's are (#414 round 6).
        /// </summary>
        public bool IsEntranceOverlay { get; set; }

        /// <summary>
        /// A light overlay: a zone mesh (not a particle mesh) drawn by a generator under a <c>ligh</c> directory. Most are
        /// additive copies of the walls, floor and beams around a lamp-lit spot, their vertex colours carrying the light
        /// pools: West Ronfaure's gate interiors <c>gin1</c> / <c>gin2</c> (<c>f_ro/mode/ligh/g_li</c>), East Ronfaure's
        /// gatehouse <c>gin1</c>, the outposts' <c>ghu1</c> / <c>ghu2</c> (<c>f_sa</c> / <c>f_gu/effe/ligh</c>) and Port
        /// Bastok's <c>gtlt</c>. The renderer depth-tests one with a negative z offset a fixed distance nearer the eye
        /// (#592, #636).
        /// </summary>
        public bool IsLightOverlay { get; set; }

        /// <summary>The directory path of a zone generator's layer (<c>t_ju/mode/entr</c>), empty for other layers.</summary>
        public string GeneratorPath { get; set; } = string.Empty;

        /// <summary>
        /// The generator's z offset (Section 2 opcode 0x30, <c>InitZOffset</c> in the PS2 beta's names, xi-tools
        /// docs/reference/ps2_beta_2001.md): negative pulls it toward the camera (wakes and splashes, -0.01 to -55), sky and
        /// backdrop layers carry painter weights of 10,000 and more. A vessel's alpha-blended overlay with a small positive offset
        /// (the Selbina ship's <c>col1</c> +5) is pushed that far back and so stays under the sea (#430); its additive layer
        /// (<c>sea1</c> +10) is not, and draws its waves over the sea (#758, <c>ZoneTerrainRenderer.PushesDepth</c>).
        /// A model's or worn weapon's effect is pushed back the same way, so its wearer covers it (every Afterglow generator
        /// carries +0.2, #8).
        /// </summary>
        public float DepthOffset { get; set; }

        /// <summary>The largest <see cref="DepthOffset"/> drawn as a distance; larger ones are painter weights.</summary>
        public const float MaxDepthOffsetDistance = 1000f;

        public override string ToString() =>
            $"WeatherSkyLayer [{Name}] Weather: '{WeatherId ?? "Universal"}' Celestial: {IsCelestial} (Attach: {AttachType}, UVScroll: {UVScroll})";
    }
}

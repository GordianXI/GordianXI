// src/Gordian.App/Graphics/ViewportRenderSettings.cs
using System;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The process-wide render settings every viewport window reads each frame (#301, #322), set from
    /// <see cref="ViewportSettings"/> by the view models (load and Settings changes), so a change applies to pop-out
    /// windows at once.
    /// </summary>
    public static class ViewportRenderSettings
    {
        /// <summary>Default frame rate of a viewport window that is not the focused (or last focused) one.</summary>
        public const int DefaultBackgroundFrameRate = 30;

        /// <summary>Default GPU memory budget for resident zones, in megabytes.</summary>
        public const int DefaultZoneCacheBudgetMb = 1536;

        private static volatile int s_backgroundFrameRate = DefaultBackgroundFrameRate;
        /// <summary>Default frame rate of a live PiP thumbnail (#302).</summary>
        public const int DefaultPipThumbnailFrameRate = 5;

        private static volatile int s_pipThumbnailFrameRate = DefaultPipThumbnailFrameRate;
        private static volatile int s_zoneCacheBudgetMb = DefaultZoneCacheBudgetMb;

        /// <summary>Default memory budget for shared entity gear parts, in megabytes (#573).</summary>
        public const int DefaultEntityPartBudgetMb = (int)(Gordian.Core.Resources.ResourceManager.DefaultEntityPartBudgetBytes >> 20);

        private static volatile int s_entityPartBudgetMb = DefaultEntityPartBudgetMb;
        private static volatile bool s_vsync = true;
        private static volatile int s_performanceOverlay = (int)PerformanceOverlayMode.Hidden;
        private static volatile bool s_softTerrainHighlights;
        private static volatile bool s_zoneBackFaceCulling = true;
        private static volatile int s_drawDistancePreset = (int)Gordian.Engine.Graphics.ZoneDrawPreset.Retail;
        private static volatile bool s_drawFullZone;

        /// <summary>
        /// Opt-in (#500): every viewport window draws the full zone within the draw distances, ignoring the culling tables
        /// (<see cref="ZoneTerrainRenderer.EnableCullingTables"/> off). Off by default: retail's culling tables apply.
        /// </summary>
        public static bool DrawFullZone
        {
            get => s_drawFullZone;
            set => s_drawFullZone = value;
        }

        /// <summary>The draw-distance preset every viewport window draws with (#606 round 4); Retail by default.</summary>
        public static Gordian.Engine.Graphics.ZoneDrawPreset DrawDistancePreset
        {
            get => (Gordian.Engine.Graphics.ZoneDrawPreset)s_drawDistancePreset;
            set => s_drawDistancePreset = Enum.IsDefined(value) ? (int)value : (int)Gordian.Engine.Graphics.ZoneDrawPreset.Retail;
        }

        private static volatile int s_renderScaleMode = (int)RenderScaleMode.Native;
        private static volatile float s_simpleRenderScale = 1.0f;

        /// <summary>The main viewport's render scale mode (#410); Native by default. Pop-outs and PiP thumbnails draw at Native.</summary>
        public static RenderScaleMode RenderScaleMode
        {
            get => (RenderScaleMode)s_renderScaleMode;
            set => s_renderScaleMode = Enum.IsDefined(value) ? (int)value : (int)RenderScaleMode.Native;
        }

        /// <summary>The Simple mode's scale (#410), snapped to 0.5-2.0 in 0.05 steps.</summary>
        public static float SimpleRenderScale
        {
            get => s_simpleRenderScale;
            set => s_simpleRenderScale = RenderScale.SnapSimple(value);
        }

        /// <summary>The scale the main viewport draws at this frame: 1.0 for Native, the Simple scale otherwise.</summary>
        public static float EffectiveRenderScale => RenderScale.For(RenderScaleMode, SimpleRenderScale);

        private static volatile float s_sharpness;

        /// <summary>
        /// The main viewport's Sharpness (#742): AMD CAS on the 3D scene, 0 (off, default) to 1, in 0.05 steps, in every render
        /// scale mode. Pop-outs and PiP thumbnails draw without it.
        /// </summary>
        public static float Sharpness
        {
            get => s_sharpness;
            set => s_sharpness = SceneScaler.SnapSharpness(value);
        }

        private static volatile int s_anisotropy = TextureSampling.DefaultAnisotropy;
        private static volatile int s_mipLevels = TextureSampling.DefaultMipLevels;

        /// <summary>The anisotropic filtering level of zone and entity textures (#743): 1, 2, 4 (default), 8 or 16.</summary>
        public static int Anisotropy
        {
            get => s_anisotropy;
            set => s_anisotropy = TextureSampling.SnapAnisotropy(value);
        }

        /// <summary>
        /// Retail's mip mapping level (#743): 0 off, 1-6 as retail's config (registry 0000), or
        /// <see cref="TextureSampling.FullMipChain"/>; the number of levels below the base the sampler may use.
        /// </summary>
        public static int MipLevels
        {
            get => s_mipLevels;
            set => s_mipLevels = TextureSampling.ClampMipLevels(value);
        }

        /// <summary>
        /// The texture sampling every viewport draws with this frame: Settings' levels, and an LOD bias that follows the
        /// main viewport's Simple render scale below 1.0 (#743). The texture caches are shared by every window, so pop-outs
        /// (always Native) take the main viewport's bias too.
        /// </summary>
        public static TextureSampling TextureSampling => new(Anisotropy, MipLevels, TextureSampling.LodBiasFor(EffectiveRenderScale));

        private static long s_mainRenderSize;

        /// <summary>
        /// The main viewport's window size and the scene size it last drew at (#410), for Settings' readout; zero before the
        /// first frame. Written by the main viewport's render thread when it changes, then <see cref="MainRenderSizeChanged"/>.
        /// </summary>
        public static (uint WindowWidth, uint WindowHeight, RenderSize Scene) MainRenderSize { get; private set; }

        /// <summary>Raised on the render thread after <see cref="MainRenderSize"/> changes.</summary>
        public static event Action? MainRenderSizeChanged;

        /// <summary>Records the main viewport's sizes; raises <see cref="MainRenderSizeChanged"/> only on a change.</summary>
        public static void ReportMainRenderSize(uint windowWidth, uint windowHeight, RenderSize scene)
        {
            long key = HashCode.Combine(windowWidth, windowHeight, scene.Width, scene.Height, scene.Scale);
            if (System.Threading.Interlocked.Exchange(ref s_mainRenderSize, key) == key) return;
            MainRenderSize = (windowWidth, windowHeight, scene);
            MainRenderSizeChanged?.Invoke();
        }

        /// <summary>
        /// What the performance overlay shows in every viewport window (#30); hidden by default. Setting a new value raises
        /// <see cref="PerformanceOverlayChanged"/> on the setting thread (the shortcut, <c>/perf</c> or Settings), which
        /// the main window's view model saves.
        /// </summary>
        public static PerformanceOverlayMode PerformanceOverlay
        {
            get => (PerformanceOverlayMode)s_performanceOverlay;
            set
            {
                int mode = Enum.IsDefined(value) ? (int)value : (int)PerformanceOverlayMode.Hidden;
                if (System.Threading.Interlocked.Exchange(ref s_performanceOverlay, mode) != mode) PerformanceOverlayChanged?.Invoke((PerformanceOverlayMode)mode);
            }
        }

        /// <summary>Raised after <see cref="PerformanceOverlay"/> changes.</summary>
        public static event Action<PerformanceOverlayMode>? PerformanceOverlayChanged;

        private static volatile bool s_positionOverlay;

        /// <summary>
        /// Whether every viewport window shows the position overlay (<see cref="Graphics.PositionOverlay"/>, <c>/coords</c>,
        /// Ctrl+Shift+F10): off by default and not saved, a testing aid in place of typing <c>/pos</c>.
        /// </summary>
        public static bool PositionOverlay
        {
            get => s_positionOverlay;
            set => s_positionOverlay = value;
        }

        /// <summary>Frames per second of a background viewport window (clamped to 1-240).</summary>
        public static int BackgroundFrameRate
        {
            get => s_backgroundFrameRate;
            set => s_backgroundFrameRate = ClampFrameRate(value);
        }

        /// <summary>Frames per second of a live PiP thumbnail (#302; clamped to 1-30): a small picture, not a second game window.</summary>
        public static int PipThumbnailFrameRate
        {
            get => s_pipThumbnailFrameRate;
            set => s_pipThumbnailFrameRate = Math.Clamp(value, 1, 30);
        }

        /// <summary>
        /// GPU memory (megabytes) the zones kept resident may use (#322); 0 keeps only the zones on screen.
        /// </summary>
        public static int ZoneCacheBudgetMb
        {
            get => s_zoneCacheBudgetMb;
            set => s_zoneCacheBudgetMb = Math.Clamp(value, 0, 65536);
        }

        /// <summary>
        /// Memory (megabytes) the shared character gear parts may hold (#573, <c>ResourceManager.EntityPartBudgetBytes</c>);
        /// parts worn by live entities are never freed, so a limit set too low costs rebuilds, never missing models.
        /// </summary>
        public static int EntityPartBudgetMb
        {
            get => s_entityPartBudgetMb;
            set => s_entityPartBudgetMb = Math.Clamp(value, 0, 65536);
        }

        /// <summary>
        /// Whether the focused viewport window presents on the vertical blank (background ones never do). On Wayland it is
        /// paced by its frame callbacks instead (#702, <see cref="ViewportRenderPolicy.OnWayland"/>).
        /// </summary>
        public static bool VsyncEnabled
        {
            get => s_vsync;
            set => s_vsync = value;
        }

        /// <summary>
        /// Opt-in: roll terrain highlights off softly (<see cref="ZoneTerrainRenderer.TerrainHighlightKnee"/>). Off by default:
        /// terrain has the retail client's plain clamp, so noon sand clips to white (#7, #478).
        /// </summary>
        public static bool SoftTerrainHighlights
        {
            get => s_softTerrainHighlights;
            set => s_softTerrainHighlights = value;
        }

        /// <summary>
        /// Whether zone meshes without the double-sided flag have their back faces culled (#45; retail's rule, on by
        /// default). Setting a new value raises <see cref="ZoneBackFaceCullingChanged"/> on the setting thread (the
        /// Ctrl+Shift+F9 shortcut or Settings), which the main window's view model saves.
        /// </summary>
        public static bool ZoneBackFaceCulling
        {
            get => s_zoneBackFaceCulling;
            set
            {
                if (s_zoneBackFaceCulling == value) return;
                s_zoneBackFaceCulling = value;
                ZoneBackFaceCullingChanged?.Invoke(value);
            }
        }

        /// <summary>Raised after <see cref="ZoneBackFaceCulling"/> changes.</summary>
        public static event Action<bool>? ZoneBackFaceCullingChanged;

        public static int ClampFrameRate(int value) => Math.Clamp(value, 1, 240);

        /// <summary>Copies a loaded or changed settings file.</summary>
        public static void Apply(ViewportSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            BackgroundFrameRate = settings.BackgroundFrameRate;
            PipThumbnailFrameRate = settings.PipThumbnailFrameRate;
            ZoneCacheBudgetMb = settings.ZoneCacheBudgetMb;
            EntityPartBudgetMb = settings.EntityPartBudgetMb;
            VsyncEnabled = settings.IsVsyncEnabled;
            PerformanceOverlay = settings.PerformanceOverlay;
            SoftTerrainHighlights = settings.SoftTerrainHighlights;
            ZoneBackFaceCulling = settings.ZoneBackFaceCulling;
            DrawDistancePreset = settings.DrawDistancePreset;
            DrawFullZone = settings.DrawFullZone;
            RenderScaleMode = settings.RenderScaleMode;
            SimpleRenderScale = settings.SimpleRenderScale;
            Sharpness = settings.Sharpness;
            Anisotropy = settings.Anisotropy;
            MipLevels = settings.MipLevels;
        }
    }
}

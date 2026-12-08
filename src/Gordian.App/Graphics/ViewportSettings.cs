// src/Gordian.App/Graphics/ViewportSettings.cs
// Manages JSON persistence and defaults for 3D Viewport display and rendering preferences.

using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Persistent configuration for 3D Viewport presentation, graphics backend, and multi-boxing PiP.
    /// </summary>
    public sealed class ViewportSettings
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public GraphicsBackendPreference SelectedBackend { get; set; } = GraphicsBackendPreference.Auto;
        public ViewportDisplayMode SelectedDisplayMode { get; set; } = ViewportDisplayMode.BorderlessWindow;
        public ViewportTabStyle SelectedTabStyle { get; set; } = ViewportTabStyle.FloatingPill;

        /// <summary>The edge the Side Rail switcher docks on (#321): left by default.</summary>
        public SideRailEdge SideRailEdge { get; set; } = SideRailEdge.Left;

        /// <summary>The edge the Top Ribbon switcher docks on (#321): top by default.</summary>
        public TopRibbonEdge TopRibbonEdge { get; set; } = TopRibbonEdge.Top;

        /// <summary>How long (ms) a revealed ribbon or rail stays after the pointer leaves it (#321): 300 by default.</summary>
        public int SwitcherAutoHideDelayMs { get; set; } = ViewportSwitcherDock.DefaultAutoHideDelayMs;

        /// <summary>How close (device-independent pixels) to its edge the pointer reveals the ribbon or rail (#321): 6 by default.</summary>
        public int SwitcherRevealEdgeDip { get; set; } = ViewportSwitcherDock.DefaultRevealEdgeDip;
        public bool AutoLaunchOnConnect { get; set; } = true;
        public bool IsPipEnabled { get; set; } = false;
        public int MaxPipStreams { get; set; } = 5;

        /// <summary>The PiP deck's cards show a live render of each background character (#302); off shows status cards only.</summary>
        public bool LivePipThumbnails { get; set; } = true;

        /// <summary>Frames per second of a live PiP thumbnail (#302).</summary>
        public int PipThumbnailFrameRate { get; set; } = ViewportRenderSettings.DefaultPipThumbnailFrameRate;
        public bool IsVsyncEnabled { get; set; } = true;
        public bool EnableOceanWaterPlane { get; set; }

        /// <summary>Frames per second of viewport windows other than the focused (or last focused) one (#301).</summary>
        public int BackgroundFrameRate { get; set; } = ViewportRenderSettings.DefaultBackgroundFrameRate;

        /// <summary>GPU memory (MB) for zones kept loaded for characters in other zones (#322); 0 keeps only zones on screen.</summary>
        public int ZoneCacheBudgetMb { get; set; } = ViewportRenderSettings.DefaultZoneCacheBudgetMb;

        /// <summary>Memory (MB) the shared character gear parts may hold before unused ones are freed (#573).</summary>
        public int EntityPartBudgetMb { get; set; } = ViewportRenderSettings.DefaultEntityPartBudgetMb;

        /// <summary>What the viewport performance overlay shows (#30): hidden by default, like the retail client.</summary>
        public PerformanceOverlayMode PerformanceOverlay { get; set; } = PerformanceOverlayMode.Hidden;

        /// <summary>
        /// Tone terrain highlights down (see <see cref="ZoneTerrainRenderer.TerrainHighlightKnee"/>). Off by default: terrain
        /// is as bright as the retail client's, whose noon sand clips to white (#7, #478).
        /// </summary>
        public bool SoftTerrainHighlights { get; set; }

        /// <summary>
        /// Cull the back faces of zone meshes that are not flagged double-sided, as the retail client does (#45). On by
        /// default; off draws every zone mesh double-sided, to check whether a face missing in GordianXI is culled.
        /// </summary>
        public bool ZoneBackFaceCulling { get; set; } = true;

        /// <summary>
        /// The draw-distance preset (#606 round 4, #195): Retail (default, vanilla retail's distances), Extended (3x,
        /// GordianXI's look before round 4), Low (older cards) or Minimum (integrated graphics).
        /// </summary>
        public Gordian.Engine.Graphics.ZoneDrawPreset DrawDistancePreset { get; set; } = Gordian.Engine.Graphics.ZoneDrawPreset.Retail;

        /// <summary>
        /// Draw the full zone, ignoring the culling tables (#500): every placement within its draw distance draws, wherever
        /// the camera stands. Off by default, as the retail client, which draws only what the culling table of the floor
        /// under the camera lists.
        /// </summary>
        public bool DrawFullZone { get; set; }

        /// <summary>The main viewport's render scale mode (#410): Native (default) or Simple.</summary>
        public RenderScaleMode RenderScaleMode { get; set; } = RenderScaleMode.Native;

        /// <summary>The Simple mode's scale, 0.5-2.0 in 0.05 steps (#410); 1.0 draws as Native.</summary>
        public float SimpleRenderScale { get; set; } = 1.0f;

        /// <summary>
        /// Sharpness of the main viewport's 3D scene (#742, AMD CAS): 0 (off, default) to 1 in 0.05 steps, in every render
        /// scale mode.
        /// </summary>
        public float Sharpness { get; set; }

        /// <summary>Anisotropic filtering of zone and entity textures (#743): 1, 2, 4 (default), 8 or 16.</summary>
        public int Anisotropy { get; set; } = TextureSampling.DefaultAnisotropy;

        /// <summary>
        /// Mip mapping (#743): 0 off, 1-6 as retail's config tool level, 16 the full chain. On by default (retail parity).
        /// </summary>
        public int MipLevels { get; set; } = TextureSampling.DefaultMipLevels;

        public static string GetDefaultSettingsPath() => Path.Combine(GordianStorage.UserSettingsDirectory, "viewport_settings.json");

        public void SaveToFile(string filePath)
        {
            ArgumentNullException.ThrowIfNull(filePath);
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(filePath, json);
        }

        public static ViewportSettings LoadOrDefault(string filePath)
        {
            ArgumentNullException.ThrowIfNull(filePath);

            if (File.Exists(filePath))
            {
                try
                {
                    string json = File.ReadAllText(filePath);
                    var settings = JsonSerializer.Deserialize<ViewportSettings>(json, JsonOptions);
                    if (settings != null)
                    {
                        return settings;
                    }
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Viewport, $"Failed to load viewport settings from '{filePath}': {ex.Message}. Falling back to defaults.");
                }
            }

            return new ViewportSettings();
        }

        public static ViewportSettings LoadOrCreate(string filePath)
        {
            ArgumentNullException.ThrowIfNull(filePath);

            if (File.Exists(filePath))
            {
                return LoadOrDefault(filePath);
            }

            var defaultSettings = new ViewportSettings();
            try
            {
                defaultSettings.SaveToFile(filePath);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Viewport, $"Could not save default viewport settings to '{filePath}': {ex.Message}");
            }
            return defaultSettings;
        }
    }
}

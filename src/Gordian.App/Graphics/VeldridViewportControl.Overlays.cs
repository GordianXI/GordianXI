// src/Gordian.App/Graphics/VeldridViewportControl.Overlays.cs
using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Gordian.Core.Diagnostics;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Tier 3 of the viewport frame (#30): the ImGui overlay layer and the performance overlay's measurements. While the
    /// overlay is hidden (the default) none of this runs beyond reading the mode once a frame: no ImGui frame, no GPU
    /// queries, no stats recorded.
    /// </summary>
    public partial class VeldridViewportControl
    {
        private readonly ViewportPerformanceStats _perfStats = new();
        private ImGuiOverlayLayer? _overlayLayer;
        private bool _overlayLayerFailed;

        /// <summary>
        /// Input for the interactive ImGui overlays (#380) and ImGui's answer: whether it wants the mouse or keyboard. The
        /// hosting window feeds it every event while an overlay is visible and keeps an event from the game when ImGui
        /// wants it.
        /// </summary>
        public ImGuiInputBridge ImGuiInput { get; } = new();
        private GpuPassTimer? _gpuTimer;
        private Action? _markScenePass, _markStockUiPass, _markOverlayPass;
        private PerformanceOverlayMode _frameOverlayMode;
        // Whether this frame waits for its Wayland frame callback rather than on the swapchain (#702), for the overlay.
        private bool _framePaced;
        private long _perfFrameStart;
        private long _perfLastFrameStart;
        private long _perfPassStart;
        private float _perfFrameSeconds;
        private readonly float[] _gpuPassScratch = new float[GpuPassTimer.PassCount];

        /// <summary>
        /// Starts a drawn frame's measurements: the overlay mode for this frame, whether it is paced by frame callbacks
        /// (<paramref name="mode"/>) and, while the overlay is shown, the interval since the previous drawn frame (the
        /// pacing graph).
        /// </summary>
        private void RecordPerformanceFrame(long frameStart, ViewportRenderMode mode)
        {
            _framePaced = mode == ViewportRenderMode.Paced;
            var before = _frameOverlayMode;
            _frameOverlayMode = IsThumbnail ? PerformanceOverlayMode.Hidden : ViewportRenderSettings.PerformanceOverlay;
            // Shown again: start the graph afresh rather than from frames recorded before it was hidden.
            if (before == PerformanceOverlayMode.Hidden && _frameOverlayMode != PerformanceOverlayMode.Hidden) _perfStats.ResetFrames();
            long previous = _perfLastFrameStart;
            _perfLastFrameStart = frameStart;
            _perfFrameStart = frameStart;
            if (_frameOverlayMode == PerformanceOverlayMode.Hidden || previous == 0) return;
            _perfFrameSeconds = (float)((frameStart - previous) / (double)Stopwatch.Frequency);
            _perfStats.RecordFrame(_perfFrameSeconds * 1000f);
        }

        /// <summary>Before the first pass (under the GPU lock): starts the GPU timer while the detailed overlay is shown.</summary>
        private void BeginPerformancePasses()
        {
            if (_frameOverlayMode == PerformanceOverlayMode.Detailed && _deviceManager.Device is { } gd)
            {
                if (_gpuTimer == null)
                {
                    _gpuTimer = GpuPassTimer.Create(gd);
                    _perfStats.GpuTimerDescription = _gpuTimer.Description;
                }
                _gpuTimer.BeginFrame();
            }
            // Each pass's start mark goes right before its submission (#381), so its GPU time leaves out the CPU's recording.
            var timer = _gpuTimer;
            if (_renderer != null) _renderer.BeforeSubmit = timer != null ? _markScenePass ??= () => _gpuTimer?.BeginPass(ViewportPass.Scene) : null;
            if (_stockUiRenderer != null) _stockUiRenderer.BeforeSubmit = timer != null ? _markStockUiPass ??= () => _gpuTimer?.BeginPass(ViewportPass.StockUi) : null;
            if (_overlayLayer != null) _overlayLayer.BeforeSubmit = timer != null ? _markOverlayPass ??= () => _gpuTimer?.BeginPass(ViewportPass.Overlay) : null;
            else if (_gpuTimer != null)
            {
                // Closing the detailed overlay stops the queries.
                _gpuTimer.Dispose();
                _gpuTimer = null;
                _perfStats.ClearGpuPasses();
            }
            _perfPassStart = _frameOverlayMode == PerformanceOverlayMode.Hidden ? 0 : Stopwatch.GetTimestamp();
        }

        /// <summary>After a pass is submitted: its CPU time and GPU end mark.</summary>
        private void EndPerformancePass(ViewportPass pass)
        {
            if (_perfPassStart == 0) return;
            long now = Stopwatch.GetTimestamp();
            _perfStats.RecordCpuPass(pass, (float)((now - _perfPassStart) * 1000.0 / Stopwatch.Frequency));
            _perfPassStart = now;
            _gpuTimer?.EndPass(pass);
        }

        /// <summary>After the last pass, before present: closes the GPU frame and gathers the counters for the next overlay.</summary>
        private void EndPerformanceFrame()
        {
            if (_frameOverlayMode == PerformanceOverlayMode.Hidden) return;
            long now = Stopwatch.GetTimestamp();
            if (_gpuTimer != null)
            {
                _gpuTimer.EndFrame();
                if (_gpuTimer.TryReadLatest(_gpuPassScratch)) _perfStats.RecordGpuPasses(_gpuPassScratch);
            }
            _perfStats.RecordCpuFrame((float)((now - _perfFrameStart) * 1000.0 / Stopwatch.Frequency));
            if (_frameOverlayMode == PerformanceOverlayMode.Detailed)
            {
                _perfStats.SampleMemory(now);
                if (ResourceManager is { } resources)
                {
                    _perfStats.EntityModels = resources.EntityModelStats;
                    _perfStats.ZoneCache = resources.GetZoneCacheStats();
                }
                if (_renderer != null)
                {
                    _perfStats.GpuEntityPieces = _renderer.SharedResources.EntityMeshes.Count;
                    _perfStats.GpuZones = _renderer.SharedResources.Zones.Count;
                    var models = _renderer.SharedResources.ZoneModels;
                    _perfStats.GpuZoneModels = (models.Count, models.ResidentBytes, models.Uploads);
                }
            }
        }

        /// <summary>
        /// Tier 3: the ImGui overlays (the performance overlay and the registered interactive ones), drawn over the stock
        /// UI. Nothing runs while every overlay is hidden, and a hidden overlay captures no input.
        /// </summary>
        private void RenderTier3_ImGuiOverlays()
        {
            // Capture mode: only the stamp is drawn in this pass, so nothing else appears in the captured frames.
            if (!IsThumbnail && Gordian.App.Capture.CaptureDriver.Current is { } capture && capture.IsDriver(this))
            {
                RenderCaptureStamp(capture.Stamp);
                return;
            }
            bool interactive = ImGuiOverlayRegistry.AnyVisible;
            if (!interactive) ImGuiInput.Reset();
            bool position = !IsThumbnail && ViewportRenderSettings.PositionOverlay;
            if (_frameOverlayMode == PerformanceOverlayMode.Hidden && !position && !interactive) return;
            if (!TryOverlayLayer(out var overlayLayer, out var framebuffer)) return;

            _perfStats.SceneDrawCalls = _renderer?.DrawCalls ?? 0;
            _perfStats.VisibleMeshes = _renderer?.VisibleMeshes ?? 0;
            _perfStats.CulledMeshes = _renderer?.CulledMeshes ?? 0;
            _perfStats.StockUiDrawCalls = _stockUiRenderer?.LastDrawCalls ?? 0;
            _perfStats.StockUiQuads = _stockUiRenderer?.LastQuadCount ?? 0;
            _perfStats.OverlayDrawCalls = overlayLayer.LastDrawCalls;

            var info = new PerformanceOverlayInfo(_frameOverlayMode, _perfStats, _activeBackendName, _gpuDeviceName,
                framebuffer.Width, framebuffer.Height, _swapchainVsync, _framePaced, _renderer?.LastRenderSize ?? default);
            var where = position ? PositionOverlayInfo.From(_activeSession) : default;
            // The overlays follow the display's scale as the stock UI does (#696): the session's layout setting, else the default.
            bool followsDisplay = _activeSession?.ActionService.UiLayout.FollowsDisplay ?? true;
            overlayLayer.UiScale = followsDisplay ? _displayScale : 1.0f;
            overlayLayer.Render(framebuffer, _perfFrameSeconds, (info, where), DrawTier3, interactive ? ImGuiInput : null);
        }

        /// <summary>The window's ImGui layer, created on first use; false (and never tried again) when it cannot be.</summary>
        private bool TryOverlayLayer([NotNullWhen(true)] out ImGuiOverlayLayer? layer, [NotNullWhen(true)] out Framebuffer? framebuffer)
        {
            layer = null;
            framebuffer = _deviceManager.Framebuffer;
            var gd = _deviceManager.Device;
            if (_overlayLayerFailed || gd == null || framebuffer == null) return false;
            try
            {
                layer = _overlayLayer ??= new ImGuiOverlayLayer(gd, framebuffer.OutputDescription);
                return true;
            }
            catch (Exception ex)
            {
                // A missing native cimgui or a shader the backend cannot take: stop trying for this window.
                _overlayLayerFailed = true;
                GordianLog.Warn(LogCategories.Graphics, $"ImGui overlay layer unavailable: {ex.Message}");
                return false;
            }
        }

        /// <summary>Draws the capture stamp as the frame's last pass (nothing when <paramref name="stamp"/> is null).</summary>
        private void RenderCaptureStamp(string? stamp)
        {
            ImGuiInput.Reset();
            if (stamp == null || !TryOverlayLayer(out var overlayLayer, out var framebuffer)) return;
            overlayLayer.UiScale = 1.0f;
            overlayLayer.Render(framebuffer, _perfFrameSeconds, (stamp, (float)framebuffer.Height), static s => CaptureStampOverlay.Draw(s.Item1, s.Item2));
        }

        private static void DrawTier3((PerformanceOverlayInfo Performance, PositionOverlayInfo Position) state)
        {
            if (state.Performance.Mode != PerformanceOverlayMode.Hidden) PerformanceOverlay.Draw(state.Performance);
            if (state.Position.Shown) PositionOverlay.Draw(state.Position);
            ImGuiOverlayRegistry.DrawAll();
        }

        /// <summary>Releases the overlay layer and the GPU timer (call under the GPU lock, before the device goes).</summary>
        private void DisposeOverlays()
        {
            _overlayLayer?.Dispose();
            _overlayLayer = null;
            _gpuTimer?.Dispose();
            _gpuTimer = null;
            _perfStats.ClearGpuPasses();
        }
    }
}

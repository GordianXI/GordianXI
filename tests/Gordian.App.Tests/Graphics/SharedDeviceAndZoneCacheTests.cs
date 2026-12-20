// tests/Gordian.App.Tests/Graphics/SharedDeviceAndZoneCacheTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Gordian.App.Graphics;
using Gordian.App.Services;
using Gordian.Engine.Graphics;
using Gordian.Core.Network;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// The shared graphics device (#300), viewport render throttling (#301) and the GPU zone cache (#322).
    /// </summary>
    public class SharedDeviceAndZoneCacheTests
    {
        private static ZoneResidencyCache.Candidate Zone(long mb, int refs = 0, bool pinned = false, bool stale = false, long lastUse = 0) =>
            new(mb << 20, refs, pinned, stale, lastUse);

        [Fact]
        public void SelectVictims_KeepsEverythingUnderBudget()
        {
            var zones = new[] { Zone(100, lastUse: 1), Zone(100, lastUse: 2) };
            Assert.Empty(ZoneResidencyCache.SelectVictims(zones, 1024L << 20, 12));
        }

        [Fact]
        public void SelectVictims_DropsLeastRecentlyUsedUnpinnedFirst_NeverAZoneOnScreen()
        {
            var zones = new[]
            {
                Zone(400, refs: 1, lastUse: 1),        // on screen: never dropped
                Zone(400, pinned: true, lastUse: 2),   // a character is in it: kept before unpinned zones
                Zone(400, lastUse: 3),                 // older unpinned
                Zone(400, lastUse: 4),                 // newer unpinned
            };
            // 1600 MB resident, 1000 MB budget: dropping the two unpinned zones is enough.
            Assert.Equal(new[] { 2, 3 }, ZoneResidencyCache.SelectVictims(zones, 1000L << 20, 12));
            // 500 MB budget: the pinned zone goes too, the one on screen stays.
            Assert.Equal(new[] { 2, 3, 1 }, ZoneResidencyCache.SelectVictims(zones, 500L << 20, 12));
            // Budget 0 keeps only the zone on screen.
            Assert.Equal(new[] { 2, 3, 1 }, ZoneResidencyCache.SelectVictims(zones, 0, 12));
        }

        [Fact]
        public void SelectVictims_DropsStaleZonesAtOnce_AndHonoursTheZoneCount()
        {
            var zones = new[] { Zone(10, stale: true, lastUse: 5), Zone(10, refs: 1, stale: true, lastUse: 1), Zone(10, lastUse: 2), Zone(10, lastUse: 3) };
            // The unreferenced stale zone goes even under budget; one shown is kept until released.
            Assert.Equal(new[] { 0 }, ZoneResidencyCache.SelectVictims(zones, 1024L << 20, 12));
            // At most two zones: the stale one, then the least recently used unreferenced one.
            Assert.Equal(new[] { 0, 2 }, ZoneResidencyCache.SelectVictims(zones, 1024L << 20, 2));
        }

        [Fact]
        public void SessionZones_AreTheDistinctZonesOfCharactersInTheWorld()
        {
            var zones = ZoneResidencyCache.SessionZones(new (SessionState, int)[]
            {
                (SessionState.ActiveInWorld, 230),
                (SessionState.ActiveInWorld, 245),
                (SessionState.ActiveInWorld, 230),
                (SessionState.LoadingWorldData, 100),
                (SessionState.ActiveInWorld, 0),
            });
            Assert.Equal(new[] { 230, 245 }, zones);
        }

        [Fact]
        public void RenderPolicy_FocusTargetDrawsFull_OthersBackground_MinimisedOrHiddenPaused()
        {
            Assert.Equal(ViewportRenderMode.Full, ViewportRenderPolicy.Resolve(minimized: false, shown: true, isFocusTarget: true, isActive: true, onWayland: false));
            Assert.Equal(ViewportRenderMode.Background, ViewportRenderPolicy.Resolve(minimized: false, shown: true, isFocusTarget: false, isActive: true, onWayland: false));
            Assert.Equal(ViewportRenderMode.Paused, ViewportRenderPolicy.Resolve(minimized: true, shown: true, isFocusTarget: true, isActive: true, onWayland: false));
            Assert.Equal(ViewportRenderMode.Paused, ViewportRenderPolicy.Resolve(minimized: false, shown: false, isFocusTarget: false, isActive: true, onWayland: false));
            Assert.Equal(TimeSpan.FromSeconds(1.0 / 30), ViewportRenderPolicy.FrameInterval(30));
            Assert.Equal(TimeSpan.FromSeconds(1.0), ViewportRenderPolicy.FrameInterval(0)); // clamped to 1 fps
        }

        [Theory]
        [InlineData(true, false, ViewportRenderMode.Full)]
        [InlineData(true, true, ViewportRenderMode.Full)]
        [InlineData(false, false, ViewportRenderMode.Full)]  // X11 / Windows: the control panel took the focus, full rate
        [InlineData(false, true, ViewportRenderMode.Paced)]  // Wayland: paced by frame callbacks, not VSync (#694)
        public void RenderPolicy_InactiveFocusTarget_FullElsewhere_PacedOnWayland(bool isActive, bool onWayland, ViewportRenderMode expected)
        {
            Assert.Equal(expected, ViewportRenderPolicy.Resolve(minimized: false, shown: true, isFocusTarget: true, isActive, onWayland));
            // A window that is not the focus target stays in the background, active or not.
            Assert.Equal(ViewportRenderMode.Background, ViewportRenderPolicy.Resolve(minimized: false, shown: true, isFocusTarget: false, isActive, onWayland));
        }

        [Theory]
        [InlineData(ViewportRenderMode.Full, true, ViewportRenderMode.Full)]
        [InlineData(ViewportRenderMode.Paced, true, ViewportRenderMode.Paced)]
        [InlineData(ViewportRenderMode.Full, false, ViewportRenderMode.Background)]  // callbacks unanswered: not drawn
        [InlineData(ViewportRenderMode.Paced, false, ViewportRenderMode.Background)]
        [InlineData(ViewportRenderMode.Background, false, ViewportRenderMode.Background)]
        [InlineData(ViewportRenderMode.Paused, false, ViewportRenderMode.Paused)]
        public void RenderPolicy_OnWayland_FocusTargetNotDrawn_DrawsInTheBackground(ViewportRenderMode mode, bool shown, ViewportRenderMode expected)
        {
            Assert.Equal(expected, ViewportRenderPolicy.OnWayland(mode, shown, vsync: false));
        }

        [Theory]
        [InlineData(ViewportRenderMode.Full, true, ViewportRenderMode.Paced)]          // VSync paced by frame callbacks (#702)
        [InlineData(ViewportRenderMode.Paced, true, ViewportRenderMode.Paced)]
        [InlineData(ViewportRenderMode.Background, true, ViewportRenderMode.Background)]
        [InlineData(ViewportRenderMode.Paused, true, ViewportRenderMode.Paused)]
        [InlineData(ViewportRenderMode.Full, false, ViewportRenderMode.Background)]    // not drawn: background, as without VSync
        public void RenderPolicy_OnWayland_VsyncPacesFullRateByFrameCallbacks(ViewportRenderMode mode, bool shown, ViewportRenderMode expected)
        {
            Assert.Equal(expected, ViewportRenderPolicy.OnWayland(mode, shown, vsync: true));
        }

        [Theory]
        [InlineData(ViewportRenderMode.Full, true, false, true)]       // X11 / Windows: FIFO for the focused window
        [InlineData(ViewportRenderMode.Full, false, false, false)]
        [InlineData(ViewportRenderMode.Background, true, false, false)]
        [InlineData(ViewportRenderMode.Paced, true, false, false)]
        [InlineData(ViewportRenderMode.Full, true, true, false)]       // Wayland: never FIFO, never rebuilt for VSync (#702)
        [InlineData(ViewportRenderMode.Paced, true, true, false)]
        [InlineData(ViewportRenderMode.Background, true, true, false)]
        public void RenderPolicy_PresentsOnVerticalBlank_OnlyAFullRateWindowWithVsync_NeverOnWayland(ViewportRenderMode mode, bool vsync, bool onWayland, bool expected)
        {
            Assert.Equal(expected, ViewportRenderPolicy.PresentsOnVerticalBlank(mode, vsync, onWayland));
        }

        [Theory]
        [InlineData(true, 10, true)]    // unanswered, within the 33 ms background interval
        [InlineData(true, 34, false)]   // unanswered past it: present again at the background rate
        [InlineData(false, 5, false)]   // answered: draw the next frame
        public void RenderPolicy_PacedFrame_WaitsForItsCallback_AtMostABackgroundInterval(bool awaitsAnswer, int elapsedMs, bool expected)
        {
            Assert.Equal(expected, ViewportRenderPolicy.KeepsWaitingForCallback(awaitsAnswer, TimeSpan.FromMilliseconds(elapsedMs), backgroundFrameRate: 30));
        }

        [Fact]
        public void FocusTarget_IsTheFocusedViewport_OrTheLastFocusedWhileNoneIs()
        {
            var tracker = new WindowFocusTracker();
            object main = new(), popOut = new();
            tracker.SetWindowSession(main, null);
            tracker.SetWindowSession(popOut, null);
            // Before any viewport has had the focus, every window draws at full rate.
            Assert.True(tracker.IsFocusTarget(main));
            Assert.True(tracker.IsFocusTarget(popOut));

            tracker.Activated(main);
            Assert.True(tracker.IsFocusTarget(main));
            Assert.False(tracker.IsFocusTarget(popOut));

            // The control panel or another program takes the focus: the main window stays the target.
            tracker.Deactivated(main);
            Assert.True(tracker.IsFocusTarget(main));
            Assert.False(tracker.IsFocusTarget(popOut));

            tracker.Activated(popOut);
            Assert.False(tracker.IsFocusTarget(main));
            Assert.True(tracker.IsFocusTarget(popOut));
        }

        /// <summary>
        /// A character's camera placed outright (delta 0, as on a switch to a view not updated lately) sits at the
        /// character's height at once; with a frame delta it would ease there from the previous height (the rise / drop
        /// seen on cross-zone Ctrl+Tab before each character kept its own camera, #322 round 2).
        /// </summary>
        [Fact]
        public void Camera_PlacedOutright_HasNoFollowHeightEase()
        {
            var camera = new ViewportCamera();
            camera.Update(new Vector3(0, 0, 0), 15f, 0f, 6f, 1.5f, 1 / 60f);
            camera.Update(new Vector3(0, 5, 0), 15f, 0f, 6f, 1.5f, 1 / 60f);
            float eased = camera.Target.Y;
            camera.Update(new Vector3(0, 5, 0), 15f, 0f, 6f, 1.5f, 0f);
            Assert.True(eased < 5f + camera.EyeOffset.Y - 0.5f, $"a frame delta eases the follow height (was {eased})");
            Assert.Equal(5f + camera.EyeOffset.Y, camera.Target.Y, 3);
        }

        // ---- GPU tests (Windows, Direct3D 11; no game data needed) ----

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll")]
        private static extern bool DestroyWindow(IntPtr hwnd);

        private static IntPtr HiddenWindow() =>
            CreateWindowExW(0, "static", "Test", unchecked((int)0x80000000), 0, 0, 320, 240, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        /// <summary>A one-quad zone with one texture, for residency tests.</summary>
        private static (ZoneGeometry Zone, Dictionary<string, DecodedTexture> Textures) SyntheticZone(int zoneId)
        {
            var zone = new ZoneGeometry { ZoneId = zoneId };
            zone.MeshGroups.Add(new MeshGroup
            {
                Name = "floor",
                TextureName = "tex",
                Vertices = new[]
                {
                    new MeshVertex(new Vector3(-5, 0, -5), Vector3.UnitY, Vector2.Zero, 0xFF808080),
                    new MeshVertex(new Vector3(5, 0, -5), Vector3.UnitY, Vector2.UnitX, 0xFF808080),
                    new MeshVertex(new Vector3(5, 0, 5), Vector3.UnitY, Vector2.One, 0xFF808080),
                    new MeshVertex(new Vector3(-5, 0, 5), Vector3.UnitY, Vector2.UnitY, 0xFF808080),
                },
                Indices = new[] { 0, 1, 2, 0, 2, 3 },
                MinBounds = new Vector3(-5, -1, -5),
                MaxBounds = new Vector3(5, 1, 5),
            });
            var texture = new DecodedTexture("tex", 4, 4, new byte[4 * 4 * 4]) { Source = $"zone{zoneId}@64" };
            return (zone, new Dictionary<string, DecodedTexture> { ["tex"] = texture });
        }

        [Fact]
        public void SharedDevice_TwoWindowsShareOneDevice_EachWithItsOwnSwapchain()
        {
            if (!OperatingSystem.IsWindows() || SharedGraphicsDevice.Current != null) return;
            IntPtr first = HiddenWindow(), second = HiddenWindow();
            var a = new VeldridDeviceManager();
            var b = new VeldridDeviceManager();
            try
            {
                a.InitializeShared(NeoVeldrid.SwapchainSource.CreateWin32(first, IntPtr.Zero), 320, 240, GraphicsBackendPreference.Direct3D11, vsync: false);
                b.InitializeShared(NeoVeldrid.SwapchainSource.CreateWin32(second, IntPtr.Zero), 200, 100, GraphicsBackendPreference.Direct3D11, vsync: false);
                Assert.Same(a.Device, b.Device);
                Assert.Same(a.GpuLock, b.GpuLock);
                Assert.NotSame(a.Swapchain, b.Swapchain);
                Assert.Null(a.Device!.MainSwapchain);

                var shared = a.SharedDevice!;
                var zone = SyntheticZone(9001);
                ZoneTerrainRenderer rendererA, rendererB;
                lock (shared.Lock)
                {
                    rendererA = new ZoneTerrainRenderer(shared.Resources, a.Framebuffer!.OutputDescription);
                    rendererB = new ZoneTerrainRenderer(shared.Resources, b.Framebuffer!.OutputDescription);
                }
                rendererA.LoadZone(zone.Zone, zone.Textures);
                rendererB.LoadZone(zone.Zone, zone.Textures);
                // One upload of the zone for both windows.
                Assert.Same(rendererA.ActiveResidentZone, rendererB.ActiveResidentZone);
                Assert.Equal(1, shared.Resources.Zones.Count);
                Assert.Equal(1, shared.Resources.ZoneTextures.UploadCount);

                var camera = new ViewportCamera();
                camera.Update(Vector3.Zero, 30f, 0f, 10f, 4f / 3f);
                var env = ZoneEnvironmentSettings.CreateDay();
                lock (shared.Lock)
                {
                    rendererA.Render(camera, env, 1 / 60f, 320, 240, present: false, targetFramebuffer: a.Framebuffer);
                    a.Present();
                    rendererB.Render(camera, env, 1 / 60f, 200, 100, present: false, targetFramebuffer: b.Framebuffer);
                    b.Present();
                    // A resize is this window's alone.
                    b.Resize(400, 300);
                    Assert.Equal(400u, b.Swapchain!.Framebuffer.Width);
                    Assert.Equal(320u, a.Swapchain!.Framebuffer.Width);
                    rendererA.Dispose();
                }

                a.Dispose();
                // The other window keeps the device.
                Assert.NotNull(SharedGraphicsDevice.Current);
                lock (shared.Lock)
                {
                    rendererB.Render(camera, env, 1 / 60f, 400, 300, present: false, targetFramebuffer: b.Framebuffer);
                    b.Present();
                    rendererB.Dispose();
                }
            }
            finally
            {
                a.Dispose();
                b.Dispose();
                DestroyWindow(first);
                DestroyWindow(second);
            }
            Assert.Null(SharedGraphicsDevice.Current);
        }

        /// <summary>
        /// #697: closing the device stops uploads before anything is disposed, the last window's release disposes the caches
        /// and then the device, a second release is a no-op, and the exit's wait sees no device left.
        /// </summary>
        [Fact]
        public void SharedDevice_CloseStopsUploadsFirst_AndReleaseIsFinal()
        {
            if (!OperatingSystem.IsWindows() || SharedGraphicsDevice.Current != null) return;
            IntPtr hwnd = HiddenWindow();
            var window = new VeldridDeviceManager();
            try
            {
                window.InitializeShared(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 320, 240, GraphicsBackendPreference.Direct3D11, vsync: false);
                var shared = window.SharedDevice!;
                var resources = shared.Resources;
                var zone = SyntheticZone(9002);
                Assert.False(resources.IsClosing);
                resources.Zones.Release(resources.Zones.Acquire(zone.Zone, zone.Textures, 0));
                Assert.True(resources.WaitForUploads(TimeSpan.FromSeconds(1)));

                window.Dispose();
                Assert.True(SharedGraphicsDevice.WaitForRelease(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5)));
                Assert.Null(SharedGraphicsDevice.Current);
                Assert.True(resources.IsClosing && resources.IsDisposed && resources.Zones.IsDisposed);
                // No upload starts on a closing (here closed) device, and a late release does nothing.
                Assert.Throws<ObjectDisposedException>(() => resources.Zones.Acquire(SyntheticZone(9003).Zone, zone.Textures, 0));
                shared.Release();
            }
            finally
            {
                window.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>
        /// The last window closing while a zone uploads (#697, maintainer's test 2026-11-30): the upload stops at its next
        /// chunk and the close finishes at once, instead of waiting out <see cref="SharedGraphicsDevice.UploadDrainTimeout"/>
        /// (the viewport used to release the device under the GPU lock the upload needed). The upload is held before its
        /// first chunk until the close has begun, so it cannot finish the small zone first (#749); if the close waited for
        /// it under the GPU lock again, the upload could not take its chunk and the close would wait out the drain timeout.
        /// The upload has its own thread: the parallel tests can keep every thread pool thread busy, and then an upload
        /// queued there did not start within the 5 s allowed (#749).
        /// </summary>
        [Fact]
        public void ClosingMidUpload_StopsTheUploadAndFinishesPromptly()
        {
            if (!OperatingSystem.IsWindows() || SharedGraphicsDevice.Current != null) return;
            IntPtr hwnd = HiddenWindow();
            var window = new VeldridDeviceManager();
            try
            {
                window.InitializeShared(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 320, 240, GraphicsBackendPreference.Direct3D11, vsync: false);
                var shared = window.SharedDevice!;
                var resources = shared.Resources;
                var zone = SyntheticZone(9005);
                using var held = new System.Threading.ManualResetEventSlim();
                bool sawClose = false;
                resources.Zones.BeforeUploadForTests = () =>
                {
                    held.Set();
                    var waiting = System.Diagnostics.Stopwatch.StartNew();
                    while (!resources.IsClosing && waiting.Elapsed < TimeSpan.FromSeconds(10)) System.Threading.Thread.Sleep(1);
                    sawClose = resources.IsClosing;
                };
                var upload = System.Threading.Tasks.Task.Factory.StartNew(() => resources.Zones.Acquire(zone.Zone, zone.Textures, 0),
                    System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default);
                Assert.True(held.Wait(TimeSpan.FromSeconds(5)), "the upload never started");
                Assert.False(resources.WaitForUploads(TimeSpan.Zero), "the upload should count as running");

                var close = System.Diagnostics.Stopwatch.StartNew();
                window.Dispose();
                close.Stop();
                Assert.True(close.Elapsed < TimeSpan.FromSeconds(5), $"the close took {close.Elapsed.TotalSeconds:F1} s");
                Assert.Null(SharedGraphicsDevice.Current);
                var failure = Assert.ThrowsAny<Exception>(() => upload.GetAwaiter().GetResult());
                Assert.IsType<ObjectDisposedException>(failure);
                Assert.True(sawClose, "the upload was let go before the close began");
            }
            finally
            {
                window.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>A device that is closing (#697) takes no new zone upload, while its caches are still there.</summary>
        [Fact]
        public void ClosingResources_RefuseNewUploads()
        {
            if (!OperatingSystem.IsWindows()) return;
            IntPtr hwnd = HiddenWindow();
            var devices = new VeldridDeviceManager();
            try
            {
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 320, 240, GraphicsBackendPreference.Direct3D11, vsync: false);
                using var shared = new GpuSharedResources(devices.Device!);
                var zone = SyntheticZone(9004);
                shared.BeginClose();
                Assert.True(shared.IsClosing);
                Assert.False(shared.IsDisposed);
                Assert.Throws<ObjectDisposedException>(() => shared.Zones.Acquire(zone.Zone, zone.Textures, 0));
                Assert.True(shared.WaitForUploads(TimeSpan.FromSeconds(1)));
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [Fact]
        public void ZoneCache_SwitchBackReusesTheResidentZone_AndEvictsUnusedZonesOverBudget()
        {
            if (!OperatingSystem.IsWindows()) return;
            IntPtr hwnd = HiddenWindow();
            var devices = new VeldridDeviceManager();
            try
            {
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 320, 240, GraphicsBackendPreference.Direct3D11, vsync: false);
                var gd = devices.Device!;
                using var shared = new GpuSharedResources(gd);
                var outputs = gd.SwapchainFramebuffer.OutputDescription;
                var first = new ZoneTerrainRenderer(shared, outputs);
                var second = new ZoneTerrainRenderer(shared, outputs);
                var zoneA = SyntheticZone(1);
                var zoneB = SyntheticZone(2);

                first.LoadZone(zoneA.Zone, zoneA.Textures);
                var residentA = first.ActiveResidentZone!;
                first.LoadZone(zoneB.Zone, zoneB.Textures);
                Assert.Equal(2, shared.Zones.Count);
                Assert.Equal(2, shared.ZoneTextures.UploadCount);

                // Back to A: the same GPU copy, nothing uploaded again.
                first.LoadZone(zoneA.Zone, zoneA.Textures);
                Assert.Same(residentA, first.ActiveResidentZone);
                Assert.Equal(2, shared.ZoneTextures.UploadCount);

                // Budget 0 keeps only the zones on screen: B (shown nowhere) goes with its texture.
                shared.Zones.BudgetBytes = 0;
                shared.Zones.Trim();
                Assert.Equal(new[] { 1 }, shared.Zones.ResidentZoneIds);
                Assert.Equal(1, shared.ZoneTextures.UploadCount);

                // A zone shown in another window is not dropped when this one moves on.
                second.LoadZone(zoneA.Zone, zoneA.Textures);
                first.LoadZone(zoneB.Zone, zoneB.Textures);
                Assert.False(residentA.IsDisposed);
                second.LoadZone(null);
                Assert.True(residentA.IsDisposed);
                Assert.Equal(new[] { 2 }, shared.Zones.ResidentZoneIds);

                first.Dispose();
                second.Dispose();
                Assert.Equal(0, shared.Zones.Count);
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>
        /// Round 1 of #665: the last viewport window closed (the lobby, to switch installs) while the title fly-through's
        /// next zone was uploading in the background, and the next upload chunk called into the disposed Vulkan device.
        /// Each chunk now checks the shared caches under the device lock and stops once they are disposed.
        /// </summary>
        [Fact]
        public void ZoneUpload_StopsAtTheNextChunk_OnceTheSharedCachesAreDisposed()
        {
            if (!OperatingSystem.IsWindows()) return;
            IntPtr hwnd = HiddenWindow();
            var devices = new VeldridDeviceManager();
            try
            {
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 320, 240, GraphicsBackendPreference.Direct3D11, vsync: false);
                var shared = new GpuSharedResources(devices.Device!);
                var zone = SyntheticZone(9002);
                Assert.False(shared.IsDisposed);
                shared.Dispose();
                Assert.True(shared.IsDisposed);
                Assert.True(shared.Zones.IsDisposed);

                Assert.Throws<ObjectDisposedException>(() => ZoneTerrainRenderer.ResidentZone.Build(shared, zone.Zone, zone.Textures, 0));
                Assert.Throws<ObjectDisposedException>(() => shared.Zones.Acquire(zone.Zone, zone.Textures));
                shared.Dispose(); // twice is harmless
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        [Fact]
        public void TextureCache_EvictFreesUploads_ExceptSourcesStillInUse()
        {
            if (!OperatingSystem.IsWindows()) return;
            IntPtr hwnd = HiddenWindow();
            var devices = new VeldridDeviceManager();
            try
            {
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 64, 64, GraphicsBackendPreference.Direct3D11, vsync: false);
                using var shared = new GpuSharedResources(devices.Device!);
                var cache = shared.ZoneTextures;
                var kept = new DecodedTexture("a", 2, 2, new byte[16]) { Source = "file1@0" };
                var dropped = new DecodedTexture("b", 2, 2, new byte[16]) { Source = "file1@32" };
                var reread = new DecodedTexture("b", 2, 2, new byte[16]) { Source = "file1@32" };
                var keptSet = cache.GetOrCreateResourceSet(kept);
                var droppedSet = cache.GetOrCreateResourceSet(dropped);
                Assert.Same(droppedSet, cache.GetOrCreateResourceSet(reread));
                Assert.Equal(2, cache.UploadCount);

                Assert.Equal(1, cache.Evict(new[] { kept, dropped }, new[] { kept }));
                Assert.Equal(1, cache.UploadCount);
                Assert.Same(keptSet, cache.GetOrCreateResourceSet(kept));
                // The evicted source uploads again when next drawn (for any decoded instance of it).
                Assert.NotSame(droppedSet, cache.GetOrCreateResourceSet(reread));
                Assert.Equal(2, cache.UploadCount);
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>
        /// #374: after a VFS reload a DAT read again keeps its texture sources, so the reread textures must upload anew
        /// (<see cref="GpuTextureCache.ForgetSources"/>) instead of drawing the old pixels; dropping the stale zone then
        /// frees only the old uploads, and the entity textures are cleared with the entity models.
        /// </summary>
        [Fact]
        public void TextureCache_AfterAReload_RereadTexturesUploadAnew_AndTheOldOnesAreEvicted()
        {
            if (!OperatingSystem.IsWindows()) return;
            IntPtr hwnd = HiddenWindow();
            var devices = new VeldridDeviceManager();
            try
            {
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 64, 64, GraphicsBackendPreference.Direct3D11, vsync: false);
                using var shared = new GpuSharedResources(devices.Device!);
                var cache = shared.ZoneTextures;
                var old = new DecodedTexture("a", 2, 2, new byte[16]) { Source = "file1@0" };
                var oldSet = cache.GetOrCreateResourceSet(old);

                cache.ForgetSources();
                var reread = new DecodedTexture("a", 2, 2, Enumerable.Repeat((byte)0xFF, 16).ToArray()) { Source = "file1@0" };
                var newSet = cache.GetOrCreateResourceSet(reread);
                Assert.NotSame(oldSet, newSet);
                Assert.Same(oldSet, cache.GetOrCreateResourceSet(old)); // still drawn until its zone goes
                Assert.Equal(2, cache.UploadCount);

                // The stale zone leaves while its reread copy stays: only the old upload is freed.
                Assert.Equal(1, cache.Evict(new[] { old }, new[] { reread }));
                Assert.Same(newSet, cache.GetOrCreateResourceSet(reread));
                Assert.Equal(1, cache.UploadCount);

                var entity = new DecodedTexture("b", 2, 2, new byte[16]) { Source = "file2@0" };
                shared.EntityTextures.GetOrCreateResourceSet(entity);
                Assert.Equal(1, shared.EntityTextures.UploadCount);
                shared.ReloadEntityResources();
                Assert.Equal(0, shared.EntityTextures.UploadCount);
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>
        /// #1409: the entity sweep frees the textures of models that left, keeps one a remaining model shares, and a look
        /// dropped and built again (new decoded instances of the same sources) does not add to the cache each time.
        /// </summary>
        [Fact]
        public void EntitySweep_FreesTheTexturesOfModelsThatLeft()
        {
            if (!OperatingSystem.IsWindows()) return;
            IntPtr hwnd = HiddenWindow();
            var devices = new VeldridDeviceManager();
            try
            {
                devices.Initialize(NeoVeldrid.SwapchainSource.CreateWin32(hwnd, IntPtr.Zero), 64, 64, GraphicsBackendPreference.Direct3D11, vsync: false);
                using var shared = new GpuSharedResources(devices.Device!);
                var cache = shared.EntityTextures;

                // Someone stays, wearing gloves that those who come and go also wear.
                var stays = AddDrawnModel(shared, "gloves");
                var glovesSet = cache.GetOrCreateResourceSet(stays.Textures["gloves"]);
                for (int i = 0; i < 5; i++)
                {
                    var passerBy = AddDrawnModel(shared, "gloves", "hat");
                    Assert.Equal(3, cache.TextureCount);
                    Assert.Equal(2, cache.UploadCount);
                    Assert.Same(glovesSet, cache.GetOrCreateResourceSet(passerBy.Textures["gloves"]));

                    shared.EntityModels.TryRemove(passerBy, out _);
                    Assert.Equal(1, shared.FreeUnusedEntityTextures());
                    Assert.Equal(1, cache.TextureCount);
                    Assert.Equal(1, cache.UploadCount);
                    Assert.Equal(1, cache.RetiredCount); // only the last hat: the one before is disposed
                }
                Assert.Same(glovesSet, cache.GetOrCreateResourceSet(stays.Textures["gloves"]));

                // The sweep itself: the last model was dropped by the resource manager, so its textures go with it.
                stays.IsReleased = true;
                shared.SweepEntityModels(null, () => Array.Empty<Gordian.Core.World.WorldEntity>());
                Assert.Empty(shared.EntityModels);
                Assert.Equal(0, cache.TextureCount);
                Assert.Equal(0, cache.UploadCount);
            }
            finally
            {
                devices.Dispose();
                DestroyWindow(hwnd);
            }
        }

        /// <summary>A model with newly decoded textures of these names, on the GPU and drawn once.</summary>
        private static EntityModel AddDrawnModel(GpuSharedResources shared, params string[] textures)
        {
            var model = new EntityModel();
            foreach (string name in textures)
            {
                var texture = new DecodedTexture(name, 2, 2, new byte[16]) { Source = name + "@0" };
                model.Textures[name] = texture;
                shared.EntityTextures.GetOrCreateResourceSet(texture);
            }
            shared.EntityModels[model] = new EntityRenderer.GpuEntityModel { Textures = model.Textures };
            return model;
        }
    }

    /// <summary>
    /// The process-wide viewport render settings (#301, #322), in the collection that runs alone: applying settings also
    /// sets the performance overlay mode other tests assert on (#451).
    /// </summary>
    [Collection(ViewportRenderSettingsCollection.Name)]
    public class ViewportRenderSettingsTests
    {
        [Fact]
        public void RenderSettings_ClampAndApply()
        {
            int rate = ViewportRenderSettings.BackgroundFrameRate;
            int budget = ViewportRenderSettings.ZoneCacheBudgetMb;
            bool vsync = ViewportRenderSettings.VsyncEnabled;
            try
            {
                ViewportRenderSettings.Apply(new ViewportSettings { BackgroundFrameRate = 0, ZoneCacheBudgetMb = -5, IsVsyncEnabled = false });
                Assert.Equal(1, ViewportRenderSettings.BackgroundFrameRate);
                Assert.Equal(0, ViewportRenderSettings.ZoneCacheBudgetMb);
                Assert.False(ViewportRenderSettings.VsyncEnabled);
                Assert.Equal(30, new ViewportSettings().BackgroundFrameRate);
                Assert.Equal(1536, new ViewportSettings().ZoneCacheBudgetMb);
            }
            finally
            {
                ViewportRenderSettings.BackgroundFrameRate = rate;
                ViewportRenderSettings.ZoneCacheBudgetMb = budget;
                ViewportRenderSettings.VsyncEnabled = vsync;
            }
        }
    }
}

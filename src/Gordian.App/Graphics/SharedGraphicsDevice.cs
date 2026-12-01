// src/Gordian.App/Graphics/SharedGraphicsDevice.cs
using System;
using System.Threading;
using Gordian.Core.Diagnostics;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// The one <see cref="GraphicsDevice"/> of the process (#300), shared by every viewport window: each window creates
    /// its own <see cref="Swapchain"/> on it (<see cref="CreateSwapchain"/>) and draws with the shared GPU caches in
    /// <see cref="Resources"/>, so two windows in one zone upload it once. The device is created without a swapchain when
    /// the first window acquires it and disposed when the last one releases it.
    /// <para>
    /// The render loops of the windows run on their own threads; each draws a whole frame (record, submit, present) under
    /// <see cref="Lock"/>, as does every other use of the device's immediate context (zone uploads, swapchain resizes).
    /// Resizes and swapchain failures stay per window.
    /// </para>
    /// </summary>
    public sealed class SharedGraphicsDevice
    {
        private static readonly object s_gate = new();
        private static SharedGraphicsDevice? s_instance;

        // Set while no device is being torn down (#697): Acquire and the app's exit wait on it.
        private static readonly ManualResetEventSlim s_released = new(initialState: true);

        /// <summary>How long a close waits for background zone uploads to stop before it disposes the device anyway.</summary>
        internal static readonly TimeSpan UploadDrainTimeout = TimeSpan.FromSeconds(10);

        private int _references;

        private SharedGraphicsDevice(GraphicsDevice device, GraphicsBackendPreference requested)
        {
            Device = device;
            RequestedPreference = requested;
            Resources = new GpuSharedResources(device, Lock);
            // The app's one device is the only one zones are uploaded to, so a zone's CPU copy can go after its upload (#576).
            Resources.Zones.ReleaseCpuCopies = true;
            Resources.ZoneModels.ReleaseCpuCopies = true;
        }

        public GraphicsDevice Device { get; }

        /// <summary>The backend preference the device was created for (it may have fallen back to another backend).</summary>
        public GraphicsBackendPreference RequestedPreference { get; }

        /// <summary>The lock every frame and every immediate-context use on <see cref="Device"/> is made under.</summary>
        public object Lock { get; } = new();

        /// <summary>The GPU caches and layouts every window shares.</summary>
        public GpuSharedResources Resources { get; }

        /// <summary>The device while one exists (a window holds it), else null.</summary>
        public static SharedGraphicsDevice? Current
        {
            get { lock (s_gate) return s_instance; }
        }

        /// <summary>
        /// The process's device, created on the first call (with <paramref name="preference"/>'s backend and its
        /// fallbacks); later callers share it whatever backend they would prefer. Pair with <see cref="Release"/>.
        /// </summary>
        public static SharedGraphicsDevice Acquire(GraphicsBackendPreference preference, bool debug = false)
        {
            // A device still being torn down finishes first: two Vulkan instances must not overlap a teardown (#697).
            if (!s_released.Wait(UploadDrainTimeout + TimeSpan.FromSeconds(5)))
                GordianLog.Warn(LogCategories.Graphics, "The previous graphics device was still being disposed; creating the new one anyway.");
            lock (s_gate)
            {
                if (s_instance == null)
                {
                    var options = CreateOptions(debug, vsync: true);
                    var device = CreateHeadlessDevice(options, preference);
                    s_instance = new SharedGraphicsDevice(device, preference);
                    GordianLog.Info(LogCategories.Graphics, $"Created the shared Veldrid {device.BackendType} device: '{device.DeviceName}' (one per process, #300).");
                    if (FallbackNote(preference, device.BackendType) is { } note) GordianLog.Warn(LogCategories.Graphics, note);
                }
                else if (preference != GraphicsBackendPreference.Auto && !Matches(preference, s_instance.Device.BackendType))
                {
                    GordianLog.Info(LogCategories.Graphics, $"A viewport preferred {preference}; it shares the open {s_instance.Device.BackendType} device.");
                }
                s_instance._references++;
                return s_instance;
            }
        }

        /// <summary>
        /// Gives back a reference from <see cref="Acquire"/>; the last one disposes the device and its caches, in an order
        /// Vulkan accepts (#697: MoltenVK aborted the process when something was freed after its device):
        /// <list type="number">
        /// <item>No upload starts any more, and background zone uploads stop at their next chunk and free what they made
        /// (<see cref="GpuSharedResources.BeginClose"/>); the close waits for them outside the device lock.</item>
        /// <item>Under the device lock: the GPU finishes its work, the caches (zones, models, textures) are disposed, the
        /// GPU is waited on again so the backend frees what in-flight frames still referenced, then the device goes.</item>
        /// </list>
        /// Windows dispose their own renderers and swapchain before releasing (<see cref="VeldridDeviceManager.Dispose"/>).
        /// A further call is a no-op.
        /// </summary>
        public void Release()
        {
            lock (s_gate)
            {
                if (_references <= 0) return;
                if (--_references > 0) return;
                if (ReferenceEquals(s_instance, this)) s_instance = null;
                _references = -1; // released: later calls are no-ops
                s_released.Reset();
            }

            try
            {
                // Never under the device lock: the uploads being waited on below need it for their next chunk.
                System.Diagnostics.Debug.Assert(!Monitor.IsEntered(Lock), "Release the shared device outside its GPU lock.");
                Resources.BeginClose();
                if (!Resources.WaitForUploads(UploadDrainTimeout))
                    GordianLog.Warn(LogCategories.Graphics, "A background zone upload was still running when the graphics device closed.");

                lock (Lock)
                {
                    try { Device.WaitForIdle(); } catch { /* shutting down */ }
                    Resources.Dispose();
                    try { Device.WaitForIdle(); } catch { /* shutting down */ }
                    Device.Dispose();
                }
                GordianLog.Info(LogCategories.Graphics, "Disposed the shared graphics device (no viewport window left).");
            }
            finally
            {
                s_released.Set();
            }
        }

        /// <summary>
        /// The app's exit (#697): the last window's device is disposed on a background thread after the window closes, and
        /// the process must not end mid-way. Waits up to <paramref name="toStart"/> for an open device to start closing and
        /// up to <paramref name="toFinish"/> for a close in progress to finish. True when no device is left.
        /// </summary>
        public static bool WaitForRelease(TimeSpan toStart, TimeSpan toFinish)
        {
            var startBy = DateTime.UtcNow + toStart;
            while (Current != null && DateTime.UtcNow < startBy) Thread.Sleep(10);
            return s_released.Wait(toFinish) && Current == null;
        }

        /// <summary>A swapchain for one window's surface on the shared device (call under <see cref="Lock"/>).</summary>
        public Swapchain CreateSwapchain(SwapchainSource source, uint width, uint height, bool vsync)
        {
            var description = new SwapchainDescription(source, Math.Max(1, width), Math.Max(1, height), PixelFormat.R32_Float, vsync, false);
            return Device.ResourceFactory.CreateSwapchain(description);
        }

        internal static GraphicsDeviceOptions CreateOptions(bool debug, bool vsync) => new(
            debug: debug,
            swapchainDepthFormat: PixelFormat.R32_Float,
            syncToVerticalBlank: vsync,
            resourceBindingModel: ResourceBindingModel.Improved,
            preferDepthRangeZeroToOne: true,
            preferStandardClipSpaceYDirection: true);

        private static bool Matches(GraphicsBackendPreference preference, GraphicsBackend backend) => preference switch
        {
            GraphicsBackendPreference.Direct3D11 => backend == GraphicsBackend.Direct3D11,
            GraphicsBackendPreference.Vulkan or GraphicsBackendPreference.Metal => backend == GraphicsBackend.Vulkan,
            // Auto, and a legacy OpenGL setting, which means Auto (#390).
            _ => true
        };

        /// <summary>
        /// Whether a viewport has to be reopened for <paramref name="selected"/> to apply (#319): the open device was not
        /// created for it and is not already running it. A preference that fell back (Vulkan asked, Direct3D 11 running)
        /// is not flagged again while it stays selected, and Auto is satisfied by whatever runs.
        /// </summary>
        public static bool ReopenNeeded(GraphicsBackendPreference selected, GraphicsBackendPreference requested, GraphicsBackend running) =>
            Normalize(selected) != Normalize(requested) && !Matches(selected, running);

        // A legacy OpenGL setting means Auto (#390).
        private static GraphicsBackendPreference Normalize(GraphicsBackendPreference p) => p == GraphicsBackendPreference.OpenGL ? GraphicsBackendPreference.Auto : p;

        /// <summary>
        /// Why the running backend is not the preferred one (null when it is, or for Auto): the preferred backend failed
        /// to start, or another window had already opened the shared device with another one.
        /// </summary>
        public static string? FallbackNote(GraphicsBackendPreference preference, GraphicsBackend running)
        {
            if (Matches(preference, running)) return null;
            return $"{preference} is not running (unavailable, or the shared device was already open); running {running} instead.";
        }

        private static GraphicsDevice CreateHeadlessDevice(GraphicsDeviceOptions options, GraphicsBackendPreference preference)
        {
            Exception? lastEx = null;
            foreach (var backend in VeldridDeviceManager.GetBackendCandidates(preference))
            {
                try
                {
                    if (!GraphicsDevice.IsBackendSupported(backend)) continue;
                    return backend switch
                    {
                        GraphicsBackend.Direct3D11 => GraphicsDevice.CreateD3D11(options),
                        GraphicsBackend.Vulkan => GraphicsDevice.CreateVulkan(options),
                        _ => throw new PlatformNotSupportedException($"Backend {backend} is not supported.")
                    };
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    GordianLog.Warn(LogCategories.Graphics, $"Failed to initialize backend {backend}: {ex.Message}. Attempting fallback...");
                }
            }
            throw new InvalidOperationException($"Failed to initialize any 3D graphics backend for preference '{preference}'.", lastEx);
        }
    }
}

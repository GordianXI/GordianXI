// src/Gordian.App/Services/DatReload.cs
using System;
using System.Diagnostics;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources.Vfs;

namespace Gordian.App.Services
{
    /// <summary>
    /// The user-triggered DAT reload (#374): <c>/reloaddats</c>, and the Reload DATs buttons on the Graphics &amp;
    /// Viewport and Mods pages. Re-reads <c>vfs.json</c> and re-indexes the packs under <c>resources/dats</c> and
    /// <c>resources/assets</c> (<see cref="IVirtualFileSystem.Reload"/>); the VFS then raises <c>OnReloaded</c> and the
    /// resource manager drops its caches and bumps <c>CacheGeneration</c>, which the viewports (zone, entity models and
    /// textures), the stock UI, the message tables, the event data and the action catalog follow on their next use. The
    /// same path runs on a hot reload; this one also picks up edits the watcher cannot see (a DAT replaced in the game
    /// install itself, or hot reload switched off in <c>vfs.json</c>), and starts the watcher when <c>hotReload</c> was
    /// switched on by hand (#382). The Mods page's Save goes through <see cref="Save"/> (#382).
    /// </summary>
    public static class DatReload
    {
        private static readonly object Gate = new();

        /// <summary>What the Mods page says while a Save made with hot reload off waits for a reload (#382).</summary>
        internal const string PendingNote =
            "Hot reload is off, so the pack changes take effect when you press Reload DATs (or at the next start).";

        private const string NotLoaded = "The game's resources are not loaded; nothing to reload.";

        /// <summary>Reloads and returns a one-line report for the console or the settings page.</summary>
        public static string Reload()
        {
            var resources = AppResourceManager.Instance;
            return resources == null ? NotLoaded : Reload(resources.Vfs);
        }

        /// <summary>Reloads <paramref name="vfs"/> and returns a one-line report.</summary>
        internal static string Reload(IVirtualFileSystem vfs)
        {
            lock (Gate)
            {
                try
                {
                    var watch = Stopwatch.StartNew();
                    vfs.Reload();
                    string report = $"DATs reloaded in {watch.ElapsedMilliseconds} ms: {Describe(vfs)}";
                    GordianLog.Info(LogCategories.Vfs, report);
                    return report;
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Vfs, $"DAT reload failed: {ex.Message}", ex);
                    return $"DAT reload failed: {ex.Message}";
                }
            }
        }

        /// <summary>
        /// The Mods page's Save (#382): writes the pack switches and order to <c>vfs.json</c>. With hot reload on it
        /// reloads, as Reload DATs does; with it off the pack changes wait for Reload DATs or the next start. Returns a
        /// one-line report.
        /// </summary>
        internal static string Save(IVirtualFileSystem vfs, VfsSettings settings)
        {
            lock (Gate)
            {
                try
                {
                    if (!vfs.SaveSettings(settings))
                    {
                        return "Could not save vfs.json (see the log); nothing was reloaded.";
                    }
                    string report = settings.HotReload
                        ? $"Saved vfs.json and reloaded: {Describe(vfs)}"
                        : vfs.IsReloadPending
                            ? $"Saved vfs.json. {PendingNote}"
                            : "Saved vfs.json. The packs in use already match it.";
                    GordianLog.Info(LogCategories.Vfs, report);
                    return report;
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Vfs, $"Saving the mod settings failed: {ex.Message}", ex);
                    return $"Saving the mod settings failed: {ex.Message}";
                }
            }
        }

        private static string Describe(IVirtualFileSystem vfs) =>
            $"{vfs.ActiveDatPacks.Count} DAT pack(s) and {vfs.ActiveAssetPacks.Count} asset pack(s) active" +
            $"{(vfs.IsEnabled ? string.Empty : " (VFS switched off in vfs.json)")}. " +
            "The zone, models, textures and UI reload on the next frame.";
    }
}

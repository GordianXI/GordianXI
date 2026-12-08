// src/Gordian.Core/Resources/Vfs/IVirtualFileSystem.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Resources.Vfs.Models;

namespace Gordian.Core.Resources.Vfs
{
    /// <summary>
    /// Master interface for the GordianXI Modular Virtual File System.
    /// Provides unified asset resolution across legacy DAT overrides, modern asset packs,
    /// and the genuine base game directory.
    /// </summary>
    public interface IVirtualFileSystem : IDisposable
    {
        string BaseGameDirectory { get; }
        string ResourcesDirectory { get; }
        bool IsEnabled { get; set; }

        IReadOnlyList<DatOverlayPack> ActiveDatPacks { get; }
        IReadOnlyList<ModernAssetPack> ActiveAssetPacks { get; }

        /// <summary>
        /// Initializes the VFS with base game files and local resources root.
        /// </summary>
        void Initialize(string baseGameDirectory, string? resourcesDirectory = null);

        /// <summary>
        /// Reloads configuration and re-indexes all mounted packs.
        /// </summary>
        void Reload();

        /// <summary>
        /// The <c>hotReload</c> switch in <c>vfs.json</c> as last read or saved; every reload and every Mods page Save
        /// applies it (#382).
        /// </summary>
        bool HotReload { get; }

        /// <summary>
        /// The <c>enabled</c> switch as <c>vfs.json</c> holds it. Differs from <see cref="IsEnabled"/> while a Save made
        /// with hot reload off waits for a reload (#382).
        /// </summary>
        bool SavedEnabled { get; }

        /// <summary>
        /// True when a Save made with hot reload off changed the packs or the VFS switch in <c>vfs.json</c> and no reload
        /// has applied them yet (#382): Reload DATs, <c>/reloaddats</c> or the next start does.
        /// </summary>
        bool IsReloadPending { get; }

        /// <summary>
        /// Every pack <c>vfs.json</c> lists, DAT packs then asset packs, each highest priority first, with its file
        /// count, for the Mods settings page (#382). The switches and order are those <c>vfs.json</c> holds (a Save
        /// waiting for a reload included); <see cref="VfsPackInfo.IsMounted"/> is what the last reload mounted.
        /// </summary>
        IReadOnlyList<VfsPackInfo> GetPacks();

        /// <summary>
        /// Writes the Mods settings page's switches and pack order to <c>vfs.json</c> (#382). With the saved
        /// <c>hotReload</c> on it reloads, as a hot reload of that save would; with it off the packs stay as they are
        /// until a reload (<see cref="IsReloadPending"/>), and only the hot reload watcher is stopped. False when there
        /// is no resources folder or the file cannot be written; nothing changes then.
        /// </summary>
        bool SaveSettings(VfsSettings settings);

        /// <summary>
        /// Attempts to resolve a legacy DAT path through modern DAT aliases, active DAT overlays,
        /// and falling back to the genuine base game directory.
        /// </summary>
        bool TryResolveDat(string relativePath, out ResolvedAsset? resolved);

        /// <summary>
        /// Attempts to resolve a modern asset path within active modern asset packs.
        /// </summary>
        bool TryResolveAsset(string relativeAssetPath, out ResolvedAsset? resolved);

        /// <summary>
        /// Attempts to resolve an Item ID model override from active modern asset packs.
        /// </summary>
        bool TryResolveItemModel(uint itemId, out ResolvedAsset? resolved, out string? materialVariant);

        /// <summary>
        /// Attempts to resolve a Zone ID asset (terrain, collision, skybox) from active modern asset packs.
        /// </summary>
        bool TryResolveZoneAsset(ushort zoneId, string assetType, out ResolvedAsset? resolved);

        /// <summary>
        /// Fired whenever packs are reloaded or updated via hot-reload.
        /// </summary>
        event Action? OnReloaded;
    }
}

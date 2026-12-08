// src/Gordian.Core/Resources/Vfs/VfsPackSettings.cs
using System.Collections.Generic;

namespace Gordian.Core.Resources.Vfs
{
    /// <summary>Which of the two pack folders a pack lives in: <c>resources/dats</c> or <c>resources/assets</c>.</summary>
    public enum VfsPackKind
    {
        /// <summary>A DAT overlay pack under <c>resources/dats</c>.</summary>
        Dat,

        /// <summary>A modern asset pack under <c>resources/assets</c>.</summary>
        Asset,
    }

    /// <summary>
    /// One pack as <c>vfs.json</c> lists it, for the Mods settings page (#382).
    /// </summary>
    /// <param name="Kind">The folder the pack lives in.</param>
    /// <param name="Id">The pack's folder name, which is its id in <c>vfs.json</c>.</param>
    /// <param name="Enabled">Whether <c>vfs.json</c> switches it on.</param>
    /// <param name="Priority">Its priority in <c>vfs.json</c>; the higher one wins a file both packs hold.</param>
    /// <param name="FileCount">The files in the pack folder (hidden files and <c>desktop.ini</c> left out).</param>
    /// <param name="IsPresent">False when <c>vfs.json</c> names a pack whose folder is gone.</param>
    /// <param name="IsMounted">True when the pack is mounted now (switched on, its folder present, and the VFS on).</param>
    public sealed record VfsPackInfo(VfsPackKind Kind, string Id, bool Enabled, int Priority, int FileCount, bool IsPresent, bool IsMounted);

    /// <summary>A pack's switch in a <see cref="VfsSettings"/>.</summary>
    /// <param name="Id">The pack's folder name.</param>
    /// <param name="Enabled">Whether the pack is switched on.</param>
    public sealed record VfsPackChoice(string Id, bool Enabled);

    /// <summary>
    /// What the Mods settings page saves to <c>vfs.json</c> (#382): the VFS switch, the hot reload switch, and each
    /// kind's packs in priority order, highest first. <see cref="VfsConfig.ApplySettings"/> turns the order into
    /// priorities.
    /// </summary>
    /// <param name="Enabled">The VFS switch (<c>enabled</c>); off reads the game install only.</param>
    /// <param name="HotReload">The hot reload switch (<c>hotReload</c>).</param>
    /// <param name="Dats">The DAT packs, highest priority first.</param>
    /// <param name="Assets">The asset packs, highest priority first.</param>
    public sealed record VfsSettings(bool Enabled, bool HotReload, IReadOnlyList<VfsPackChoice> Dats, IReadOnlyList<VfsPackChoice> Assets)
    {
        /// <summary>The packs of one kind.</summary>
        public IReadOnlyList<VfsPackChoice> PacksOf(VfsPackKind kind) => kind == VfsPackKind.Dat ? Dats : Assets;
    }
}

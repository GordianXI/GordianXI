// src/Gordian.Core/Config/ServerFolderMigration.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Core.Diagnostics;
using Gordian.Core.Profiles;

namespace Gordian.Core.Config
{
    /// <summary>
    /// Moves a LandSandBoat server's folders to their name with the port (#683). Older builds named a server's
    /// <c>CharConfig/&lt;server&gt;/</c> and <c>logs/chat/&lt;server&gt;/</c> folders by host alone, so two servers on one
    /// host shared them; <see cref="AccountProfile.ServerFolderName"/> now adds a port other than 54231
    /// (<c>127.0.0.1_54331</c>). Before such a profile's character loads, its host's old folders are moved to the new
    /// name, logged under <c>STORAGE</c>.
    /// <para>
    /// The move happens only when the profile's port is the only one any LandSandBoat profile uses with that host: with two
    /// servers on the host there is no telling whose files the shared folder holds, so it stays where it is, as the
    /// default-port server's folder (or, with no default-port profile, untouched). It also never replaces a folder that
    /// already has the new name, so it happens once.
    /// </para>
    /// </summary>
    public static class ServerFolderMigration
    {
        /// <summary>
        /// Moves <paramref name="profile"/>'s old host folders under <see cref="GordianStorage.RootDataDirectory"/> and the
        /// logs folder (see the other overload). Never throws; returns the number of folders moved.
        /// </summary>
        public static int MoveLegacyFolders(AccountProfile profile, IEnumerable<AccountProfile> allProfiles) =>
            MoveLegacyFolders(GordianStorage.RootDataDirectory, GordianLog.LogsDirectory ?? GordianStorage.LogsDirectory, profile, allProfiles);

        /// <summary>
        /// Moves <c>&lt;dataRoot&gt;/CharConfig/&lt;host&gt;</c> and <c>&lt;logsRoot&gt;/chat/&lt;host&gt;</c> to
        /// <see cref="AccountProfile.ServerFolderName"/> when the rules above allow. The old folder is matched ignoring
        /// case, since older builds kept a host's casing in the chat log folder. Returns the number of folders moved.
        /// </summary>
        public static int MoveLegacyFolders(string dataRoot, string? logsRoot, AccountProfile profile, IEnumerable<AccountProfile> allProfiles)
        {
            string? legacy = profile.LegacyServerFolderName;
            if (legacy == null) return 0;
            string target = profile.ServerFolderName;

            var roots = new List<string> { Path.Combine(dataRoot, CharacterConfigStorage.FolderName) };
            if (!string.IsNullOrWhiteSpace(logsRoot)) roots.Add(Path.Combine(logsRoot, GordianLog.ChatFolder));

            var sources = roots.Select(root => (Root: root, Source: FindFolder(root, legacy))).Where(r => r.Source != null).ToList();
            if (sources.Count == 0) return 0;

            string host = profile.EffectiveServerHost.ToLowerInvariant();
            var otherPorts = allProfiles
                .Where(p => p.EffectiveServerType == ProfileServerType.LandSandBoat
                            && string.Equals(p.EffectiveServerHost, host, StringComparison.OrdinalIgnoreCase)
                            && p.EffectiveServerPort != profile.EffectiveServerPort)
                .Select(p => p.EffectiveServerPort)
                .Distinct()
                .OrderBy(port => port)
                .ToList();
            if (otherPorts.Count > 0)
            {
                GordianLog.Info(LogCategories.Storage,
                    $"'{legacy}' was shared by every server on {host}; other profiles use port(s) {string.Join(", ", otherPorts)} there, so it is left where it is and '{profile.ProfileName}' (port {profile.EffectiveServerPort}) uses '{target}'.");
                return 0;
            }

            int moved = 0;
            foreach (var (root, source) in sources)
            {
                string destination = Path.Combine(root, target);
                if (Directory.Exists(destination))
                {
                    GordianLog.Debug(LogCategories.Storage, $"'{destination}' already exists; '{source}' is left where it is.");
                    continue;
                }
                try
                {
                    Directory.Move(source!, destination);
                    moved++;
                    GordianLog.Info(LogCategories.Storage, $"Moved '{source}' to '{destination}': the server folder now names the port (#683).");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    GordianLog.Warn(LogCategories.Storage, $"Could not move '{source}' to '{destination}': {ex.Message}. It is tried again at the next login.");
                }
            }
            return moved;
        }

        /// <summary>The folder in <paramref name="root"/> named <paramref name="name"/>, ignoring case (an exact match first); null when none.</summary>
        private static string? FindFolder(string root, string name)
        {
            try
            {
                if (!Directory.Exists(root)) return null;
                string exact = Path.Combine(root, name);
                if (Directory.Exists(exact) && Directory.GetDirectories(root).Any(d => string.Equals(Path.GetFileName(d), name, StringComparison.Ordinal)))
                    return exact;
                return Directory.GetDirectories(root).FirstOrDefault(d => string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GordianLog.Warn(LogCategories.Storage, $"Could not look through '{root}': {ex.Message}.");
                return null;
            }
        }
    }
}

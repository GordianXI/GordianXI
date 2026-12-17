// src/Gordian.Core/Resources/Vfs/VfsConfig.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gordian.Core.Diagnostics;

namespace Gordian.Core.Resources.Vfs
{
    /// <summary>
    /// Configuration data contract for vfs.json.
    /// Manages user activation toggles and priority stacking for legacy DAT packs and modern asset packs.
    /// </summary>
    public sealed class VfsConfig
    {
        [JsonPropertyName("version")]
        public int Version { get; set; } = 1;

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("hotReload")]
        public bool HotReload { get; set; } = true;

        [JsonPropertyName("dats")]
        public List<VfsPackEntry> Dats { get; set; } = new();

        [JsonPropertyName("assets")]
        public List<VfsPackEntry> Assets { get; set; } = new();

        public static VfsConfig LoadOrCreate(string configPath)
        {
            if (File.Exists(configPath))
            {
                try
                {
                    string json = File.ReadAllText(configPath);
                    var loaded = JsonSerializer.Deserialize<VfsConfig>(json, JsonOptions);
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
                catch (Exception ex)
                {
                    GordianLog.Error(LogCategories.Vfs, $"Failed to parse vfs.json from {configPath}: {ex.Message}");
                }
            }

            return new VfsConfig();
        }

        /// <summary>Writes <c>vfs.json</c>; false (and an error logged) when it cannot be written.</summary>
        /// <param name="configPath">The file to write.</param>
        /// <param name="text">The text written (empty when nothing was), so the caller need not read the file back.</param>
        public bool TrySave(string configPath, out string text)
        {
            text = string.Empty;
            try
            {
                string? dir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string json = JsonSerializer.Serialize(this, JsonOptions);
                File.WriteAllText(configPath, json);
                text = json;
                return true;
            }
            catch (Exception ex)
            {
                GordianLog.Error(LogCategories.Vfs, $"Failed to save vfs.json to {configPath}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Auto-discovers newly added packs on disk and appends them to the configuration as disabled,
        /// preserving user-defined ordering and priorities.
        /// </summary>
        public bool SyncDiscoveredPacks(IEnumerable<string> discoveredDatPackIds, IEnumerable<string> discoveredAssetPackIds)
        {
            bool modified = false;

            var existingDatIds = new HashSet<string>(Dats.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            int nextDatPriority = Dats.Count > 0 ? Math.Max(10, Dats.Min(d => d.Priority) - 10) : 50;

            foreach (var packId in discoveredDatPackIds)
            {
                if (!existingDatIds.Contains(packId))
                {
                    Dats.Add(new VfsPackEntry
                    {
                        Id = packId,
                        Enabled = false,
                        Priority = Math.Max(1, nextDatPriority)
                    });
                    nextDatPriority -= 10;
                    modified = true;
                }
            }

            var existingAssetIds = new HashSet<string>(Assets.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
            int nextAssetPriority = Assets.Count > 0 ? Math.Max(10, Assets.Min(a => a.Priority) - 10) : 50;

            foreach (var packId in discoveredAssetPackIds)
            {
                if (!existingAssetIds.Contains(packId))
                {
                    Assets.Add(new VfsPackEntry
                    {
                        Id = packId,
                        Enabled = false,
                        Priority = Math.Max(1, nextAssetPriority)
                    });
                    nextAssetPriority -= 10;
                    modified = true;
                }
            }

            return modified;
        }

        /// <summary>Gap between neighbouring priorities that <see cref="ApplySettings"/> writes, so a hand edit can slot a pack between two.</summary>
        public const int PriorityStep = 10;

        /// <summary>
        /// Applies what the Mods settings page saves (#382): the VFS and hot reload switches, each pack's switch, and the
        /// order of each kind's packs. The packs are renumbered from that order, highest first, in steps of
        /// <see cref="PriorityStep"/> down to <see cref="PriorityStep"/>. A pack the settings leave out (one discovered
        /// since the page was opened) keeps its switch and goes below the listed ones, in its old order. A listed pack
        /// that <c>vfs.json</c> does not hold is left out: the page lists only what the config holds.
        /// </summary>
        public void ApplySettings(VfsSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Enabled = settings.Enabled;
            HotReload = settings.HotReload;
            Dats = Reorder(Dats, settings.Dats);
            Assets = Reorder(Assets, settings.Assets);
        }

        private static List<VfsPackEntry> Reorder(List<VfsPackEntry> entries, IReadOnlyList<VfsPackChoice> choices)
        {
            var byId = new Dictionary<string, VfsPackEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                byId.TryAdd(entry.Id, entry);
            }

            var ordered = new List<VfsPackEntry>(entries.Count);
            var placed = new HashSet<VfsPackEntry>();
            foreach (var choice in choices)
            {
                if (byId.TryGetValue(choice.Id, out var entry) && placed.Add(entry))
                {
                    entry.Enabled = choice.Enabled;
                    ordered.Add(entry);
                }
            }

            // Packs the settings left out keep their place among themselves, below the listed ones.
            foreach (var entry in entries.OrderByDescending(e => e.Priority))
            {
                if (placed.Add(entry)) ordered.Add(entry);
            }

            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].Priority = (ordered.Count - i) * PriorityStep;
            }
            return ordered;
        }

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
    }

    public sealed class VfsPackEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("priority")]
        public int Priority { get; set; } = 50;
    }
}

// src/Gordian.Engine/Ui/StockUiActionOrder.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// An action in <see cref="StockUiActionOrder"/>: its id and its group, a spell's magic type (the spell kind, 1-8), or
    /// <see cref="StockUiActionOrder.SingleKind"/> in a list with no groups (job abilities, weapon skills, mounts).
    /// </summary>
    public readonly record struct StockUiActionOrderEntry(ushort Id, int Kind)
    {
        /// <summary>Where Auto puts the action: grouped by magic type, then by id.</summary>
        public static int CompareAuto(StockUiActionOrderEntry a, StockUiActionOrderEntry b) =>
            a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Id.CompareTo(b.Id);
    }

    /// <summary>
    /// A character's Manual order of one kind of action list. The spell order (#897) is one for every spell list, the main
    /// menu's and the command menu's alike: each is a view of it, filtered to the list's magic type (or unfiltered, the
    /// command menu's list of all magic). Job Abil., Weapon Skl. and Mount keep one each (#1071), whose entries are all
    /// <see cref="SingleKind"/>: a job's list, or the command menu's list of what you can use now, is a view of it too.
    /// <list type="bullet">
    /// <item><b>Auto</b> (no order kept): grouped by magic type, then by spell id, even where ids interleave across types.</item>
    /// <item><b>Manual</b> in a list (<see cref="Reorder"/>) writes the list's new order into the places its spells held in the
    /// whole order, so a type's list moves only that type's spells, and the list of all magic can interleave types.</item>
    /// <item><b>Auto</b> in a type's list (<see cref="ResetKind"/>) puts only that type back; in the list of all magic, everything.</item>
    /// <item>Job Abil., Weapon Skl. and Mount have no Auto (their Options window, <c>abisortw</c>, holds only Manual), so
    /// their orders are never reset.</item>
    /// <item>An action the order does not hold yet (newly learned, or never shown since the order was made) takes its Auto place:
    /// right after the action of its type with the next lower id, else right before the one with the next higher id, else after
    /// the last action of a lower type.</item>
    /// </list>
    /// Retail keeps its sort orders in the character's <c>USER</c> folder (likely <c>mix.dat</c>, not decoded: #24), so each
    /// order is kept in GordianXI's own per-character file (<see cref="Files"/>); nothing is sent to the server.
    /// </summary>
    public sealed class StockUiActionOrder
    {
        /// <summary>The group of every entry in a list with no groups (job abilities, weapon skills, mounts).</summary>
        public const int SingleKind = 1;

        private readonly object _sync = new();
        private List<StockUiActionOrderEntry> _sequence = new();

        /// <summary>Raised after a Manual move or an Auto reset changed the order (the store saves it).</summary>
        public event Action? Changed;

        /// <summary>Whether a Manual order is kept (false: every list is in Auto order).</summary>
        public bool IsManual
        {
            get { lock (_sync) return _sequence.Count > 0; }
        }

        /// <summary>The kept order (empty in Auto).</summary>
        public IReadOnlyList<StockUiActionOrderEntry> Sequence
        {
            get { lock (_sync) return _sequence.ToArray(); }
        }

        /// <summary>Returns <paramref name="rows"/> in the order: the kept one with the rows it lacks in their Auto places.</summary>
        public List<T> Arrange<T>(IReadOnlyList<T> rows, Func<T, StockUiActionOrderEntry> entry)
        {
            var entries = new List<StockUiActionOrderEntry>(rows.Count);
            foreach (var row in rows) entries.Add(entry(row));
            List<StockUiActionOrderEntry> merged;
            lock (_sync)
            {
                if (_sequence.Count == 0)
                {
                    // Auto: no insertion walk (the lists refresh with every change of MP or recast).
                    merged = entries.ToList();
                    merged.Sort(StockUiActionOrderEntry.CompareAuto);
                }
                else
                {
                    merged = Merge(_sequence, entries);
                }
            }
            var place = new Dictionary<ushort, int>(merged.Count);
            for (int i = 0; i < merged.Count; i++) place[merged[i].Id] = i;
            var indices = Enumerable.Range(0, rows.Count).ToList();
            indices.Sort((a, b) =>
            {
                int c = place[entries[a].Id].CompareTo(place[entries[b].Id]);
                return c != 0 ? c : a.CompareTo(b);
            });
            return indices.ConvertAll(i => rows[i]);
        }

        /// <summary>
        /// Manual: a list now shows <paramref name="shown"/> in this order. Its actions take the places they held in the whole
        /// order, in the new order; every other action keeps its place.
        /// </summary>
        public void Reorder(IReadOnlyList<StockUiActionOrderEntry> shown)
        {
            lock (_sync)
            {
                var merged = Merge(_sequence, shown);
                var ids = new HashSet<ushort>(shown.Select(e => e.Id));
                int next = 0;
                for (int i = 0; i < merged.Count && next < shown.Count; i++)
                {
                    if (ids.Contains(merged[i].Id)) merged[i] = shown[next++];
                }
                _sequence = merged;
            }
            Changed?.Invoke();
        }

        /// <summary>Auto in a list: <paramref name="kind"/>'s spells go back to their Auto places (0: every spell, the order is dropped).</summary>
        public void ResetKind(int kind)
        {
            lock (_sync)
            {
                if (kind == 0) _sequence = new List<StockUiActionOrderEntry>();
                else _sequence = _sequence.Where(e => e.Kind != kind).ToList();
            }
            Changed?.Invoke();
        }

        /// <summary>The kept order with <paramref name="entries"/> it lacks inserted at their Auto places (a new list).</summary>
        internal static List<StockUiActionOrderEntry> Merge(IReadOnlyList<StockUiActionOrderEntry> sequence, IReadOnlyList<StockUiActionOrderEntry> entries)
        {
            var merged = new List<StockUiActionOrderEntry>(sequence.Count + entries.Count);
            var held = new HashSet<ushort>();
            foreach (var e in sequence)
            {
                if (held.Add(e.Id)) merged.Add(e);
            }
            var missing = entries.Where(e => !held.Contains(e.Id)).Distinct().ToList();
            missing.Sort(StockUiActionOrderEntry.CompareAuto);
            foreach (var e in missing)
            {
                if (!held.Add(e.Id)) continue;
                merged.Insert(AutoPlace(merged, e), e);
            }
            return merged;
        }

        private static int AutoPlace(List<StockUiActionOrderEntry> merged, StockUiActionOrderEntry entry)
        {
            int below = -1, above = -1, lastLowerKind = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var e = merged[i];
                if (e.Kind == entry.Kind)
                {
                    if (e.Id < entry.Id && (below < 0 || e.Id > merged[below].Id)) below = i;
                    if (e.Id > entry.Id && (above < 0 || e.Id < merged[above].Id)) above = i;
                }
                else if (e.Kind < entry.Kind)
                {
                    lastLowerKind = i;
                }
            }
            if (below >= 0) return below + 1;
            if (above >= 0) return above;
            return lastLowerKind + 1;
        }

        #region Persistence

        private sealed class Document
        {
            /// <summary>
            /// The kept order, as [id, group] pairs; empty or missing in Auto. Named for the spell order, the first kept
            /// (#897), so its files still load.
            /// </summary>
            public List<int[]>? Spells { get; set; }
        }

        /// <summary>
        /// The lists with a Manual order, each with its file in the character's <see cref="CharacterConfigStorage"/> folder (no
        /// older build kept one): the lists whose Options window has Manual (<see cref="StockUiActionMenu.HasOptions"/>).
        /// </summary>
        public static readonly IReadOnlyDictionary<StockUiActionList, CharacterConfigFile> Files = new Dictionary<StockUiActionList, CharacterConfigFile>
        {
            [StockUiActionList.Spells] = new("spell_order.json", "spell_order"),
            [StockUiActionList.JobAbilities] = new("job_ability_order.json", "job_ability_order"),
            [StockUiActionList.WeaponSkills] = new("weapon_skill_order.json", "weapon_skill_order"),
            [StockUiActionList.Mounts] = new("mount_order.json", "mount_order"),
        };

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

        public void SaveToFile(string path)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var document = new Document { Spells = Sequence.Select(e => new[] { (int)e.Id, e.Kind }).ToList() };
            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }

        /// <summary>Loads the order, or Auto when the file is missing or unreadable (an unreadable file is kept as <c>.bad</c>).</summary>
        public static StockUiActionOrder LoadOrDefault(string path)
        {
            var order = new StockUiActionOrder();
            if (!File.Exists(path)) return order;
            try
            {
                var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), JsonOptions);
                var entries = new List<StockUiActionOrderEntry>();
                foreach (var pair in document?.Spells ?? new List<int[]>())
                {
                    if (pair is [var id, var kind] && id is >= 0 and <= ushort.MaxValue && kind > 0) entries.Add(new StockUiActionOrderEntry((ushort)id, kind));
                }
                order._sequence = Merge(entries, Array.Empty<StockUiActionOrderEntry>()); // drops repeats
            }
            catch (Exception ex)
            {
                string aside = path + ".bad";
                try { File.Copy(path, aside, overwrite: true); }
                catch (Exception copyEx) { GordianLog.Debug(LogCategories.Ui, $"Could not keep '{path}' as '{aside}': {copyEx.Message}"); }
                GordianLog.Warn(LogCategories.Ui, $"Failed to load the sort order '{path}': {ex.Message}. Using Auto.");
            }
            return order;
        }

        #endregion
    }

    /// <summary>One shared <see cref="StockUiActionOrder"/> per character and file, loaded on first use and saved whenever it changes.</summary>
    public static class StockUiActionOrderStore
    {
        private static readonly ConcurrentDictionary<string, StockUiActionOrder> Orders = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The order kept in <paramref name="file"/> (one of <see cref="StockUiActionOrder.Files"/>) of the character <paramref name="key"/> names.</summary>
        public static StockUiActionOrder GetForCharacter(CharacterFolderKey key, CharacterConfigFile file)
        {
            return Orders.GetOrAdd(Path.Combine(CharacterConfigStorage.GetDirectory(key), file.FileName), _ =>
            {
                string path = CharacterConfigStorage.Resolve(file, key);
                var order = StockUiActionOrder.LoadOrDefault(path);
                object saveSync = new();
                order.Changed += () =>
                {
                    try
                    {
                        lock (saveSync) order.SaveToFile(path);
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Warn(LogCategories.Ui, $"Could not save the sort order '{path}': {ex.Message}");
                    }
                };
                return order;
            });
        }
    }
}

// src/Gordian.Engine/Ui/StockUiSpellOrder.cs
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
    /// <summary>A spell in <see cref="StockUiSpellOrder"/>: its id and its magic type (the spell kind, 1-8).</summary>
    public readonly record struct StockUiSpellOrderEntry(ushort Id, int Kind)
    {
        /// <summary>Where Auto puts the spell: grouped by magic type, then by spell id.</summary>
        public static int CompareAuto(StockUiSpellOrderEntry a, StockUiSpellOrderEntry b) =>
            a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Id.CompareTo(b.Id);
    }

    /// <summary>
    /// The character's one spell order (#897): every spell list, the main menu's and the command menu's alike, is a view of
    /// it, filtered to the list's magic type (or unfiltered, the command menu's list of all magic).
    /// <list type="bullet">
    /// <item><b>Auto</b> (no order kept): grouped by magic type, then by spell id, even where ids interleave across types.</item>
    /// <item><b>Manual</b> in a list (<see cref="Reorder"/>) writes the list's new order into the places its spells held in the
    /// whole order, so a type's list moves only that type's spells, and the list of all magic can interleave types.</item>
    /// <item><b>Auto</b> in a type's list (<see cref="ResetKind"/>) puts only that type back; in the list of all magic, everything.</item>
    /// <item>A spell the order does not hold yet (newly learned, or never shown since the order was made) takes its Auto place:
    /// right after the spell of its type with the next lower id, else right before the one with the next higher id, else after
    /// the last spell of a lower type.</item>
    /// </list>
    /// Retail keeps its sort orders in the character's <c>USER</c> folder (likely <c>mix.dat</c>, not decoded: #24), so the
    /// order is kept in GordianXI's own per-character file (<see cref="ConfigFile"/>); nothing is sent to the server.
    /// </summary>
    public sealed class StockUiSpellOrder
    {
        private readonly object _sync = new();
        private List<StockUiSpellOrderEntry> _sequence = new();

        /// <summary>Raised after a Manual move or an Auto reset changed the order (the store saves it).</summary>
        public event Action? Changed;

        /// <summary>Whether a Manual order is kept (false: every list is in Auto order).</summary>
        public bool IsManual
        {
            get { lock (_sync) return _sequence.Count > 0; }
        }

        /// <summary>The kept order (empty in Auto).</summary>
        public IReadOnlyList<StockUiSpellOrderEntry> Sequence
        {
            get { lock (_sync) return _sequence.ToArray(); }
        }

        /// <summary>Returns <paramref name="rows"/> in the order: the kept one with the rows it lacks in their Auto places.</summary>
        public List<T> Arrange<T>(IReadOnlyList<T> rows, Func<T, StockUiSpellOrderEntry> entry)
        {
            var entries = new List<StockUiSpellOrderEntry>(rows.Count);
            foreach (var row in rows) entries.Add(entry(row));
            List<StockUiSpellOrderEntry> merged;
            lock (_sync)
            {
                if (_sequence.Count == 0)
                {
                    // Auto: no insertion walk (the lists refresh with every change of MP or recast).
                    merged = entries.ToList();
                    merged.Sort(StockUiSpellOrderEntry.CompareAuto);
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
        /// Manual: a list now shows <paramref name="shown"/> in this order. Its spells take the places they held in the whole
        /// order, in the new order; every other spell keeps its place.
        /// </summary>
        public void Reorder(IReadOnlyList<StockUiSpellOrderEntry> shown)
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
                if (kind == 0) _sequence = new List<StockUiSpellOrderEntry>();
                else _sequence = _sequence.Where(e => e.Kind != kind).ToList();
            }
            Changed?.Invoke();
        }

        /// <summary>The kept order with <paramref name="entries"/> it lacks inserted at their Auto places (a new list).</summary>
        internal static List<StockUiSpellOrderEntry> Merge(IReadOnlyList<StockUiSpellOrderEntry> sequence, IReadOnlyList<StockUiSpellOrderEntry> entries)
        {
            var merged = new List<StockUiSpellOrderEntry>(sequence.Count + entries.Count);
            var held = new HashSet<ushort>();
            foreach (var e in sequence)
            {
                if (held.Add(e.Id)) merged.Add(e);
            }
            var missing = entries.Where(e => !held.Contains(e.Id)).Distinct().ToList();
            missing.Sort(StockUiSpellOrderEntry.CompareAuto);
            foreach (var e in missing)
            {
                if (!held.Add(e.Id)) continue;
                merged.Insert(AutoPlace(merged, e), e);
            }
            return merged;
        }

        private static int AutoPlace(List<StockUiSpellOrderEntry> merged, StockUiSpellOrderEntry entry)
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
            /// <summary>The kept order, as [spell id, magic type] pairs; empty or missing in Auto.</summary>
            public List<int[]>? Spells { get; set; }
        }

        /// <summary>The file in the character's <see cref="CharacterConfigStorage"/> folder (no older build kept one).</summary>
        public static readonly CharacterConfigFile ConfigFile = new("spell_order.json", "spell_order");

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

        public void SaveToFile(string path)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var document = new Document { Spells = Sequence.Select(e => new[] { (int)e.Id, e.Kind }).ToList() };
            File.WriteAllText(path, JsonSerializer.Serialize(document, JsonOptions));
        }

        /// <summary>Loads the order, or Auto when the file is missing or unreadable (an unreadable file is kept as <c>.bad</c>).</summary>
        public static StockUiSpellOrder LoadOrDefault(string path)
        {
            var order = new StockUiSpellOrder();
            if (!File.Exists(path)) return order;
            try
            {
                var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path), JsonOptions);
                var entries = new List<StockUiSpellOrderEntry>();
                foreach (var pair in document?.Spells ?? new List<int[]>())
                {
                    if (pair is [var id, var kind] && id is >= 0 and <= ushort.MaxValue && kind > 0) entries.Add(new StockUiSpellOrderEntry((ushort)id, kind));
                }
                order._sequence = Merge(entries, Array.Empty<StockUiSpellOrderEntry>()); // drops repeats
            }
            catch (Exception ex)
            {
                string aside = path + ".bad";
                try { File.Copy(path, aside, overwrite: true); }
                catch (Exception copyEx) { GordianLog.Debug(LogCategories.Ui, $"Could not keep '{path}' as '{aside}': {copyEx.Message}"); }
                GordianLog.Warn(LogCategories.Ui, $"Failed to load the spell order '{path}': {ex.Message}. Using Auto.");
            }
            return order;
        }

        #endregion
    }

    /// <summary>One shared <see cref="StockUiSpellOrder"/> per character, loaded on first use and saved whenever it changes.</summary>
    public static class StockUiSpellOrderStore
    {
        private static readonly ConcurrentDictionary<string, StockUiSpellOrder> Orders = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The spell order of the character <paramref name="key"/> names.</summary>
        public static StockUiSpellOrder GetForCharacter(CharacterFolderKey key)
        {
            return Orders.GetOrAdd(CharacterConfigStorage.GetDirectory(key), _ =>
            {
                string path = CharacterConfigStorage.Resolve(StockUiSpellOrder.ConfigFile, key);
                var order = StockUiSpellOrder.LoadOrDefault(path);
                object saveSync = new();
                order.Changed += () =>
                {
                    try
                    {
                        lock (saveSync) order.SaveToFile(path);
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Warn(LogCategories.Ui, $"Could not save the spell order '{path}': {ex.Message}");
                    }
                };
                return order;
            });
        }
    }
}

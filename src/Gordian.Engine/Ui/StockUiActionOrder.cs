// src/Gordian.Engine/Ui/StockUiActionOrder.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Gordian.Core.Config;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// An action in <see cref="StockUiActionOrder"/>: its id and its group, a spell's magic type (the spell kind, 1-8), or
    /// <see cref="StockUiActionOrder.SingleKind"/> in a list with no groups (job abilities, weapon skills, mounts), and a
    /// spell's menu index (the spell table's +0x3E; 0 for the other lists and for spells the table gives none).
    /// </summary>
    public readonly record struct StockUiActionOrderEntry(ushort Id, int Kind, int MenuIndex = 0)
    {
        /// <summary>
        /// Where Auto puts the action: grouped by magic type, then by menu index, then by id (spells without a menu index after
        /// the type's others). Retail's Auto ("Automatically rearrange spells and songs by type.") sorts a type by the spell
        /// table's menu index: Gemini's Black Magic went from spell id order to menu index order (Fire VI, id 849, right
        /// after Fire V) and White Magic back to Cure, Cure II, Cure III after a Manual move (#1174, #24; retail on local
        /// LandSandBoat, 2026-12-13, read from <c>mix.dat</c>). The Cure, Curaga, Cura, Raise, Arise, Reraise run of #1174 is
        /// that order.
        /// </summary>
        public static int CompareAuto(StockUiActionOrderEntry a, StockUiActionOrderEntry b)
        {
            if (a.Kind != b.Kind) return a.Kind.CompareTo(b.Kind);
            int c = AutoKey(a).CompareTo(AutoKey(b));
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        }

        private static int AutoKey(StockUiActionOrderEntry e) => e.MenuIndex > 0 ? e.MenuIndex : int.MaxValue;
    }

    /// <summary>
    /// A character's Manual order of one kind of action list. The spell order (#897) is one for every spell list, the main
    /// menu's and the command menu's alike: each is a view of it, filtered to the list's magic type (or unfiltered, the
    /// command menu's list of all magic). Job Abil., Weapon Skl. and Mount keep one each (#1071), whose entries are all
    /// <see cref="SingleKind"/>: a job's list, or the command menu's list of what you can use now, is a view of it too.
    /// <list type="bullet">
    /// <item><b>Auto</b> (no order kept): grouped by magic type, then by the spell table's menu index (<see cref="StockUiActionOrderEntry.CompareAuto"/>,
    /// #1174), even where ids interleave across types. A retail list never Auto-sorted shows spell id order instead (#836);
    /// GordianXI starts in Auto, or in retail's own order where <c>mix.dat</c> holds one (<see cref="StockUiActionOrderStore.SeedSpellsFromRetail"/>).</item>
    /// <item><b>Manual</b> in a list (<see cref="Reorder"/>) writes the list's new order into the places its spells held in the
    /// whole order, so a type's list moves only that type's spells, and the list of all magic can interleave types.</item>
    /// <item><b>Auto</b> in a type's list (<see cref="ResetKind"/>) puts only that type back; in the list of all magic, everything.</item>
    /// <item>Job Abil., Weapon Skl. and Mount have no Auto (their Options window, <c>abisortw</c>, holds only Manual), so
    /// their orders are never reset.</item>
    /// <item>An action the order does not hold yet (newly learned, or never shown since the order was made) takes its Auto place:
    /// right after the action of its type that comes last before it in Auto order, else right before the first after it, else
    /// after the last action of a lower type.</item>
    /// </list>
    /// Retail keeps the spell order in the character's <c>USER/&lt;id&gt;/mix.dat</c> (<see cref="RetailSpellOrderFile"/>, #24),
    /// which GordianXI reads but never writes (the game install is read only): each order is kept in GordianXI's own
    /// per-character file (<see cref="Files"/>); nothing is sent to the server.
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

        /// <summary>
        /// Starts from <paramref name="sequence"/> (retail's order from <c>mix.dat</c>) when no order is kept yet; false when one
        /// is. Raises no <see cref="Changed"/>, so nothing is saved until the player moves or sorts a list here.
        /// </summary>
        public bool Seed(IReadOnlyList<StockUiActionOrderEntry> sequence)
        {
            ArgumentNullException.ThrowIfNull(sequence);
            lock (_sync)
            {
                if (_sequence.Count > 0 || sequence.Count == 0) return false;
                _sequence = Merge(sequence, Array.Empty<StockUiActionOrderEntry>());
                return true;
            }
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
            // A kept entry takes the list's own entry for its id: the menu index is not saved, and the rows carry it.
            var fresh = new Dictionary<ushort, StockUiActionOrderEntry>();
            foreach (var e in entries) fresh.TryAdd(e.Id, e);
            foreach (var e in sequence)
            {
                if (held.Add(e.Id)) merged.Add(fresh.TryGetValue(e.Id, out var f) ? f : e);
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
                    int c = StockUiActionOrderEntry.CompareAuto(e, entry);
                    if (c < 0 && (below < 0 || StockUiActionOrderEntry.CompareAuto(e, merged[below]) > 0)) below = i;
                    if (c > 0 && (above < 0 || StockUiActionOrderEntry.CompareAuto(e, merged[above]) < 0)) above = i;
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
        /// <summary>
        /// Starts the character's spell order from retail's <c>mix.dat</c> (<paramref name="retail"/>, #24) when the character
        /// has no <c>spell_order.json</c> and no order is kept: the spells <paramref name="spellOf"/> knows, as [id, kind, menu
        /// index], in retail's order. When both exist GordianXI's own order wins, since GordianXI never writes <c>mix.dat</c>
        /// and its file holds the later moves. The seeded order is not saved, so until the player moves or sorts a spell
        /// list here each login starts from <c>mix.dat</c> again. False when nothing was seeded.
        /// </summary>
        public static bool SeedSpellsFromRetail(CharacterFolderKey key, RetailSpellOrderFile? retail, Func<ushort, (int Kind, int MenuIndex)?> spellOf)
        {
            ArgumentNullException.ThrowIfNull(spellOf);
            if (retail == null || retail.Order.Count == 0) return false;
            var file = StockUiActionOrder.Files[StockUiActionList.Spells];
            string path = CharacterConfigStorage.Resolve(file, key);
            if (File.Exists(path))
            {
                GordianLog.Debug(LogCategories.Ui, $"Keeping '{path}' over the retail spell order (mix.dat).");
                return false;
            }
            var entries = new List<StockUiActionOrderEntry>(retail.Order.Count);
            foreach (ushort id in retail.Order)
            {
                if (spellOf(id) is { } spell && spell.Kind > 0) entries.Add(new StockUiActionOrderEntry(id, spell.Kind, spell.MenuIndex));
            }
            bool seeded = GetForCharacter(key, file).Seed(entries);
            if (seeded) GordianLog.Info(LogCategories.Ui, $"Spell order for '{key.RelativePath}' starts from retail's mix.dat ({entries.Count} spells).");
            return seeded;
        }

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

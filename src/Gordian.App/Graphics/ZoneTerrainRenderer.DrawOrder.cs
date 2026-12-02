// src/Gordian.App/Graphics/ZoneTerrainRenderer.DrawOrder.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using NeoVeldrid;

namespace Gordian.App.Graphics
{
    /// <summary>
    /// Pass 1's draw order (#735). Authored DAT order alternates opaque, cut-out and decal submeshes and single- and
    /// double-sided ones, so drawing it as authored changes pipeline at every alternation, and on Vulkan every change makes
    /// the next draw bind all three resource sets again (#618). The submeshes that write depth (opaque and cut-out) give
    /// the same picture in any order among themselves except where two meet at exactly the same depth, where the later one
    /// wins; and not across a blended decal, which goes over what was drawn before it and under what is drawn after it.
    /// So each run of them between two decals is sorted by state, every decal keeps its authored place, and two submeshes
    /// whose bounds touch (the only ones that can share a point, so the only ones that can tie) keep their authored order.
    /// The order is worked out once for a submesh list (when a zone is shown), never per frame; each frame walks it and
    /// culls as before.
    /// </summary>
    public sealed partial class ZoneTerrainRenderer
    {
        /// <summary>
        /// One pass 1 submesh's state for <see cref="BuildPass1Order"/>: whether it is a blended decal, its pipeline group
        /// (pass and sidedness), the ranks, in order of first appearance, of its scene set (sub-environment), texture, light
        /// set and vertex chunk, and its bounds (sway included).
        /// </summary>
        internal readonly record struct Pass1State(bool Decal, int Group, int Scene, int Texture, int Lights, int Chunk, Vector3 Min, Vector3 Max);

        /// <summary>
        /// Bounds closer than this (yalms) count as touching. Two surfaces that close but apart only tie in the depth buffer
        /// where its precision runs out, and those z-fight in either order.
        /// </summary>
        internal const float Pass1TouchMargin = 1.0f / 64.0f;

        /// <summary>
        /// The order to draw <paramref name="states"/> in: each run of depth-writing submeshes between two decals sorted by
        /// group, scene, texture, light set and chunk, except that submeshes whose bounds touch keep their authored order;
        /// each decal in its authored place.
        /// </summary>
        internal static int[] BuildPass1Order(IReadOnlyList<Pass1State> states)
        {
            var order = new int[states.Count];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            int start = 0;
            for (int i = 0; i <= order.Length; i++)
            {
                if (i < order.Length && !states[i].Decal) continue;
                SortRun(states, order, start, i - start);
                start = i + 1;
            }
            return order;
        }

        /// <summary>
        /// Sorts <paramref name="order"/>[<paramref name="start"/>..+<paramref name="count"/>] by state as far as touching
        /// bounds allow: a topological order of the "touches and comes first" relation that stays in one pipeline group as
        /// long as it can, and within it takes the lowest state first.
        /// </summary>
        private static void SortRun(IReadOnlyList<Pass1State> states, int[] order, int start, int count)
        {
            if (count < 2) return;
            var run = order.AsSpan(start, count).ToArray();
            int Compare(int a, int b)
            {
                var x = states[run[a]];
                var y = states[run[b]];
                int c = x.Scene.CompareTo(y.Scene);
                if (c == 0) c = x.Texture.CompareTo(y.Texture);
                if (c == 0) c = x.Lights.CompareTo(y.Lights);
                if (c == 0) c = x.Chunk.CompareTo(y.Chunk);
                return c != 0 ? c : run[a].CompareTo(run[b]);
            }

            // Pairs whose bounds touch, found by sweeping along x: the earlier must stay before the later.
            var byX = new int[count];
            for (int i = 0; i < count; i++) byX[i] = i;
            Array.Sort(byX, (a, b) => states[run[a]].Min.X.CompareTo(states[run[b]].Min.X));
            var after = new List<int>?[count];
            var waiting = new int[count];
            for (int p = 0; p < count; p++)
            {
                var a = states[run[byX[p]]];
                for (int q = p + 1; q < count; q++)
                {
                    var b = states[run[byX[q]]];
                    if (b.Min.X > a.Max.X + Pass1TouchMargin) break;
                    if (b.Min.Y > a.Max.Y + Pass1TouchMargin || a.Min.Y > b.Max.Y + Pass1TouchMargin ||
                        b.Min.Z > a.Max.Z + Pass1TouchMargin || a.Min.Z > b.Max.Z + Pass1TouchMargin) continue;
                    int first = Math.Min(byX[p], byX[q]), second = Math.Max(byX[p], byX[q]);
                    (after[first] ??= new List<int>()).Add(second);
                    waiting[second]++;
                }
            }

            // One queue of ready submeshes per pipeline group; keep taking from the current group while it has any.
            var ready = new Dictionary<int, PriorityQueue<int, int>>();
            var comparer = Comparer<int>.Create(Compare);
            void Ready(int i)
            {
                int group = states[run[i]].Group;
                if (!ready.TryGetValue(group, out var queue)) ready[group] = queue = new PriorityQueue<int, int>(comparer);
                queue.Enqueue(i, i);
            }
            for (int i = 0; i < count; i++) if (waiting[i] == 0) Ready(i);
            int current = int.MinValue;
            for (int placed = 0; placed < count; placed++)
            {
                if (!ready.TryGetValue(current, out var queue) || queue.Count == 0)
                {
                    // Then the group whose next submesh comes earliest in authored order.
                    queue = null;
                    foreach (var (group, candidates) in ready)
                    {
                        if (candidates.Count == 0) continue;
                        if (queue == null || candidates.Peek() < queue.Peek()) { queue = candidates; current = group; }
                    }
                }
                int next = queue!.Dequeue();
                order[start + placed] = run[next];
                if (after[next] is { } successors)
                {
                    foreach (int s in successors) if (--waiting[s] == 0) Ready(s);
                }
            }
        }

        // The submesh list the pass 1 orders below were built for, and its length then.
        private List<GpuSubmesh>? _pass1OrderSource;
        private int _pass1OrderCount;
        // Pass 1's submeshes in draw order (decals in place), and the batchable ones alone in authored order: EnableStaticBatching
        // queues those after the rest of pass 1 as before, so their batches come out exactly as they did (#606 round 2).
        private GpuSubmesh[] _pass1Order = Array.Empty<GpuSubmesh>();
        private GpuSubmesh[] _pass1BatchOrder = Array.Empty<GpuSubmesh>();
        // Each batchable submesh's batch key (by _pass1BatchOrder index): one per group, sub-environment, texture, light set
        // and chunk, the state QueueBatch groups by. _batchSlotOfKey maps a key to this frame's batch, -1 for none yet.
        private int[] _pass1BatchKeys = Array.Empty<int>();
        private int[] _batchSlotOfKey = Array.Empty<int>();
        // The sub-environments of the batchable submeshes, for BatchScenesAreDistinct.
        private string[] _pass1BatchScenes = Array.Empty<string>();
        // The deferred submeshes (Pass 3) in authored order.
        private GpuSubmesh[] _pass3Order = Array.Empty<GpuSubmesh>();

        /// <summary>Builds pass 1's and pass 3's orders for <paramref name="submeshes"/> when they are not built for it yet.</summary>
        private void EnsurePass1Order(List<GpuSubmesh> submeshes)
        {
            if (ReferenceEquals(_pass1OrderSource, submeshes) && _pass1OrderCount == submeshes.Count) return;
            _pass1OrderSource = submeshes;
            _pass1OrderCount = submeshes.Count;

            var members = new List<GpuSubmesh>(submeshes.Count);
            var deferred = new List<GpuSubmesh>();
            var states = new List<Pass1State>(submeshes.Count);
            var scenes = new Dictionary<string, int>(StringComparer.Ordinal);
            var textures = new Dictionary<string, int>(StringComparer.Ordinal);
            var lights = new Dictionary<ResourceSet, int>(ReferenceEqualityComparer.Instance);
            var chunks = new Dictionary<DeviceBuffer, int>(ReferenceEqualityComparer.Instance);
            static int Rank<TKey>(Dictionary<TKey, int> ranks, TKey key) where TKey : notnull
            {
                if (!ranks.TryGetValue(key, out int rank)) ranks[key] = rank = ranks.Count;
                return rank;
            }
            int batchable = 0;
            foreach (var submesh in submeshes)
            {
                var pass = submesh.Pass;
                if (pass.IsDeferred())
                {
                    deferred.Add(submesh);
                    continue;
                }
                members.Add(submesh);
                if (submesh.BatchIndices != null) batchable++;
                states.Add(new Pass1State(pass == ZoneSubmeshPass.BlendDecal, submesh.Pass1Group, Rank(scenes, submesh.EnvironmentId), Rank(textures, submesh.TextureName),
                    submesh.LightSet is { } set ? Rank(lights, set) + 1 : 0, submesh.VertexBuffer is { } chunk ? Rank(chunks, chunk) : -1,
                    submesh.MinBounds, submesh.MaxBounds));
            }
            var order = BuildPass1Order(states);
            _pass1Order = new GpuSubmesh[order.Length];
            for (int i = 0; i < order.Length; i++) _pass1Order[i] = members[order[i]];
            _pass3Order = deferred.ToArray();

            _pass1BatchOrder = new GpuSubmesh[batchable];
            _pass1BatchKeys = new int[batchable];
            var keys = new Dictionary<(int, int, int, int, int), int>();
            var batchScenes = new HashSet<string>(StringComparer.Ordinal);
            int b = 0;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].BatchIndices == null) continue;
                var state = states[i];
                _pass1BatchOrder[b] = members[i];
                _pass1BatchKeys[b++] = Rank(keys, (state.Group, state.Scene, state.Texture, state.Lights, state.Chunk));
                batchScenes.Add(members[i].EnvironmentId);
            }
            _batchSlotOfKey = new int[keys.Count];
            Array.Fill(_batchSlotOfKey, -1);
            _pass1BatchScenes = [.. batchScenes];
        }

        /// <summary>
        /// Whether each sub-environment of a batchable submesh has a scene set of its own this frame, so batch keys that
        /// differ in it never share a set (a sub-environment without a scene draws with the zone's, <see cref="SceneSetFor"/>).
        /// </summary>
        private bool BatchScenesAreDistinct()
        {
            foreach (string id in _pass1BatchScenes)
            {
                if (id.Length > 0 && !(_subEnvironmentScenes.TryGetValue(id, out var scene) && scene.Set != null)) return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Pass 1's six pipeline groups (#735): opaque, cut-out and blended decal, each single-sided (back faces culled when
    /// the toggle allows) or double-sided. A submesh's group is fixed; which pipeline a group draws with is the frame's.
    /// </summary>
    internal static class Pass1Groups
    {
        public const int Count = 6;

        public static int Of(ZoneSubmeshPass pass, bool noCull) =>
            (pass == ZoneSubmeshPass.Cutout ? 2 : pass == ZoneSubmeshPass.BlendDecal ? 4 : 0) + (noCull ? 1 : 0);

        public static ZoneSubmeshPass PassOf(int group) => group switch
        {
            0 or 1 => ZoneSubmeshPass.Opaque,
            2 or 3 => ZoneSubmeshPass.Cutout,
            _ => ZoneSubmeshPass.BlendDecal
        };

        public static bool NoCullOf(int group) => (group & 1) != 0;
    }
}

// tests/Gordian.Core.Tests/World/ShipPathClearanceRealDataTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Core.Tests.World
{
    /// <summary>
    /// Every ship motion (#587) swept against its dock zone's own meshes: the vessel's real model, placed as the renderer
    /// places it, must not pass through rock, bank or trees anywhere along the way (the maintainer's rule, round 3). The
    /// hull counts only above the water; the parts that touch the pier while it lies at the dock are allowed there.
    /// </summary>
    public sealed class ShipPathClearanceRealDataTests
    {
        /// <summary>The grid both the zone and the hull are sampled on, yalms.</summary>
        private const float Cell = 0.5f;

        /// <summary>A surface this far above the water line is above the water: the hull must keep clear of it.</summary>
        private const float AboveWater = 0.2f;

        /// <summary>
        /// The margin kept round the hull, in cells: none by default (the model's own footprint, a cell counting when its
        /// centre is under the model); <c>SHIP_HULL_MARGIN</c> sets another for fitting.
        /// </summary>
        private static readonly int MarginCells = int.TryParse(Environment.GetEnvironmentVariable("SHIP_HULL_MARGIN"), out int margin) ? margin : 0;

        /// <summary>
        /// Where a graze is allowed (server x/z box, and how high above the water the surface may be): the gap at the bend
        /// north of the South Landing is 28 yalms wide, as wide as the barge's ramps, and out of sight of every landing; the
        /// barge brushes the sand and the tip of a bush there (the maintainer allowed a slight clip out of view, 2026-12-12).
        /// </summary>
        private static readonly (float X0, float Z0, float X1, float Z1, float Height)[] Allowed =
        {
            (300f, -425f, 345f, -355f, 1f),
        };

        private static bool IsAllowed(Vector2 displayPoint, float height)
        {
            float x = -displayPoint.X, z = displayPoint.Y;
            foreach (var box in Allowed)
            {
                if (x >= box.X0 && x <= box.X1 && z >= box.Z0 && z <= box.Z1 && height < box.Height) return true;
            }
            return false;
        }

        /// <summary>The dock zone of each ship (the zone its motions are in).</summary>
        private static readonly Dictionary<uint, int[]> DockZones = new()
        {
            [16] = new[] { 2 }, // the barge: Carpenters' Landing
            [17] = new[] { 4 }, // the Manaclipper: Bibiki Bay (the Sunset Docks and Purgonorgo Isle)
        };

        private readonly ITestOutputHelper _output;

        public ShipPathClearanceRealDataTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void EveryMotion_KeepsItsHullClearOfTheZone()
        {
            string game = RetailData.SkipIfMissing();
            var resources = new ResourceManager(game);
            resources.InitializeFileTable();

            var failures = new StringBuilder();
            foreach (var (ship, zones) in DockZones)
            {
                Assert.True(ShipModels.TryGetVesselZone(ship, out int vesselZone));
                Assert.True(resources.TryReadZoneVessel(vesselZone, out var vessel, out _));
                var hull = Hull.Of(vessel.MeshGroups);
                foreach (int zoneId in zones)
                {
                    Assert.True(resources.TryLoadZone(zoneId, out var zone, out _));
                    var field = Terrain.Of(zone);
                    foreach (var motion in ShipPaths.All.Where(m => m.Ship == ship))
                    {
                        string report = Sweep(motion, hull, field);
                        _output.WriteLine($"ship {ship} animation {motion.Animation}: {(report.Length == 0 ? "clear" : report)}");
                        if (report.Length > 0) failures.AppendLine($"ship {ship} animation {motion.Animation}: {report}");
                    }
                }
            }
            Assert.True(failures.Length == 0, failures.ToString());
        }

        [Fact]
        public void LeavingPurgonorgo_ThePlankNeverPassesNoihTahparawh()
        {
            string game = RetailData.SkipIfMissing();
            var resources = new ResourceManager(game);
            resources.InitializeFileTable();
            Assert.True(resources.TryReadZoneVessel(3, out var vessel, out _));
            var hull = Hull.Of(vessel.MeshGroups);
            // The NPC on Purgonorgo Isle's pier (LandSandBoat's npc list, (-392.274, -3, -385.541)).
            var npc = new Vector2(392.274f, -385.541f);
            foreach (byte animation in new byte[] { 20, 21 })
            {
                Assert.True(ShipPaths.TryGet(17, animation, out var motion));
                for (double t = 0; t <= motion.End + 1; t += 0.25)
                {
                    if (!motion.TryPoseAt(t, out var position, out float heading)) continue;
                    // At the berth, pulling in or pushing off, the gangway comes to the pier from the side, bow held west:
                    // that is how it lands beside her. Under way it must keep clear.
                    if (motion.Legs.Last(l => l.Start <= t).Kind == ShipPathKind.Shift) continue;
                    foreach (var (point, _) in hull.Placed(position, heading))
                    {
                        Assert.False(Vector2.Distance(point, npc) < 1f,
                            $"animation {animation} at {t:F2} s: the hull reaches ({-point.X:F1}, {point.Y:F1}), {Vector2.Distance(point, npc):F2} yalms from Noih Tahparawh");
                    }
                }
            }
        }

        /// <summary>
        /// Sweeps <paramref name="motion"/> and describes where its hull meets the zone above the water; empty when it never
        /// does. The cells the hull covers while lying at the dock (pier and gangway) are left out.
        /// </summary>
        internal static string Sweep(ShipMotion motion, Hull hull, Terrain field)
        {
            var hits = Hits(motion, hull, field, 0.25);
            if (hits.Count == 0) return string.Empty;

            // One line per run of seconds, with the highest point met (server coordinates: x is the display x negated).
            var text = new StringBuilder();
            foreach (var run in hits.GroupBy(h => Math.Floor(h.T)).OrderBy(g => g.Key))
            {
                var worst = run.MaxBy(h => h.Height);
                text.Append($"[{run.Key:F0} s: {run.Count()} cells, ({-worst.Point.X:F1}, {worst.Point.Y:F1}) +{worst.Height:F1}] ");
            }
            return text.ToString();
        }

        /// <summary>How many hull cells meet the zone over the motion, sampled every <paramref name="step"/> seconds.</summary>
        internal static double Clips(ShipMotion motion, Hull hull, Terrain field, double step, int stride = 1, bool byHeight = false)
        {
            var dockCells = DockCells(motion, hull, field);
            double count = 0;
            for (double t = 0; t <= motion.End + 0.5; t += step)
            {
                if (!motion.TryPoseAt(t, out var position, out float heading)) continue;
                for (int i = 0; i < hull.Count; i += stride)
                {
                    var point = hull.At(i, position, heading);
                    float low = field.Lowest(point);
                    if (low < hull.Top(i) && (dockCells.Count == 0 || !dockCells.Contains(field.Key(point))) && !IsAllowed(point, low)) count += byHeight ? low * low : 1;
                }
            }
            return count;
        }

        private static HashSet<long> DockCells(ShipMotion motion, Hull hull, Terrain field)
        {
            var dockCells = new HashSet<long>();
            // The pose at the berth: the end of a pull-in or the start of a push-off, or with neither, the dock end of a leg.
            bool shifts = motion.Legs.Any(l => l.Kind == ShipPathKind.Shift);
            foreach (var leg in motion.Legs)
            {
                if (shifts != (leg.Kind == ShipPathKind.Shift)) continue;
                var (dockPosition, dockHeading) = leg.PoseAt(leg.Kind == ShipPathKind.Arrival || (shifts && leg.Start > 0) ? leg.Seconds : 0);
                foreach (var (point, top) in hull.Placed(dockPosition, dockHeading))
                {
                    if (field.Blocks(point, top, out _)) dockCells.Add(field.Key(point));
                }
            }
            return dockCells;
        }

        private static List<(double T, Vector2 Point, float Height)> Hits(ShipMotion motion, Hull hull, Terrain field, double step)
        {
            var dockCells = DockCells(motion, hull, field);

            var hits = new List<(double T, Vector2 Point, float Height)>();
            for (double t = 0; t <= motion.End + 0.5; t += step)
            {
                if (!motion.TryPoseAt(t, out var position, out float heading)) continue;
                foreach (var (point, top) in hull.Placed(position, heading))
                {
                    if (field.Blocks(point, top, out float height) && !dockCells.Contains(field.Key(point)) && !IsAllowed(point, height)) hits.Add((t, point, height));
                }
            }
            return hits;
        }

        /// <summary>The ship's model seen from above: each cell it covers and how high it reaches there (vessel frame).</summary>
        internal sealed class Hull
        {
            private readonly float[] _x, _z, _top;

            private Hull(List<(Vector2 Local, float Top)> cells)
            {
                _x = cells.Select(c => c.Local.X).ToArray();
                _z = cells.Select(c => c.Local.Y).ToArray();
                _top = cells.Select(c => c.Top).ToArray();
            }

            public int Count => _top.Length;

            public static Hull Of(IEnumerable<MeshGroup> groups)
            {
                var top = new Dictionary<(int, int), float>();
                foreach (var group in groups)
                {
                    if (group.IsWater || group.IsBlend) continue;
                    var v = group.Vertices;
                    var idx = group.Indices;
                    for (int i = 0; i + 2 < idx.Length; i += 3)
                    {
                        Rasterize(v[idx[i]].Position, v[idx[i + 1]].Position, v[idx[i + 2]].Position, (x, z, y) =>
                        {
                            if (y < AboveWater) return;
                            if (!top.TryGetValue((x, z), out float t) || y > t) top[(x, z)] = y;
                        });
                    }
                }
                // Grow by the margin: a cell next to the hull counts at the hull's height there.
                var grown = new Dictionary<(int, int), float>(top);
                foreach (var ((x, z), y) in top)
                {
                    for (int dx = -MarginCells; dx <= MarginCells; dx++)
                    for (int dz = -MarginCells; dz <= MarginCells; dz++)
                    {
                        var key = (x + dx, z + dz);
                        if (!grown.TryGetValue(key, out float t) || y > t) grown[key] = y;
                    }
                }
                return new Hull(grown.Select(c => (new Vector2((c.Key.Item1 + 0.5f) * Cell, (c.Key.Item2 + 0.5f) * Cell), c.Value)).ToList());
            }

            /// <summary>
            /// The hull's cells placed at a pose (server position, wire heading in radians), in display x/z, as the renderer's
            /// <c>TransportVesselWorld</c> places the model: rotated about Y by -pi/2 - heading, at (-x, -y, z).
            /// </summary>
            public IEnumerable<(Vector2 Point, float Top)> Placed(Vector3 position, float heading)
            {
                for (int i = 0; i < _top.Length; i++) yield return (At(i, position, heading), _top[i]);
            }

            /// <summary>Cell <paramref name="i"/> placed at a pose (the same as <see cref="Placed"/>).</summary>
            public Vector2 At(int i, Vector3 position, float heading)
            {
                // Matrix4x4.CreateRotationY(a) applied to a row vector: x' = x cos a + z sin a, z' = z cos a - x sin a.
                float a = (-MathF.PI * 0.5f) - heading;
                float c = MathF.Cos(a), s = MathF.Sin(a);
                return new Vector2((_x[i] * c) + (_z[i] * s) - position.X, (_z[i] * c) - (_x[i] * s) + position.Z);
            }

            public float Top(int i) => _top[i];
        }

        /// <summary>The zone from above: per cell, the lowest solid surface above the water (display space, +Y up).</summary>
        internal sealed class Terrain
        {
            private readonly Dictionary<long, float> _lowest = new();

            public static Terrain Of(ZoneGeometry zone)
            {
                var field = new Terrain();
                foreach (var group in zone.MeshGroups)
                {
                    if (group.IsWater || group.IsBlend) continue;
                    if (group.MaxBounds.Y < AboveWater) continue;
                    var v = group.Vertices;
                    var idx = group.Indices;
                    for (int i = 0; i + 2 < idx.Length; i += 3)
                    {
                        Rasterize(v[idx[i]].Position, v[idx[i + 1]].Position, v[idx[i + 2]].Position, (x, z, y) =>
                        {
                            if (y < AboveWater) return;
                            long key = Pack(x, z);
                            if (!field._lowest.TryGetValue(key, out float low) || y < low) field._lowest[key] = y;
                        });
                    }
                }
                field.Densify();
                return field;
            }

            private float[] _grid = Array.Empty<float>();
            private int _gx0, _gz0, _gw, _gh;

            private void Densify()
            {
                int minX = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxZ = int.MinValue;
                foreach (long key in _lowest.Keys)
                {
                    int x = (int)(key >> 32), z = (int)(uint)key;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                }
                _gx0 = minX; _gz0 = minZ; _gw = maxX - minX + 1; _gh = maxZ - minZ + 1;
                _grid = new float[(long)_gw * _gh];
                Array.Fill(_grid, float.PositiveInfinity);
                foreach (var (key, low) in _lowest) _grid[(((int)(uint)key - _gz0) * (long)_gw) + ((int)(key >> 32) - _gx0)] = low;
            }

            /// <summary>The lowest surface above the water at a display x/z, or +infinity where there is none.</summary>
            public float Lowest(Vector2 point)
            {
                int x = (int)MathF.Floor(point.X / Cell) - _gx0, z = (int)MathF.Floor(point.Y / Cell) - _gz0;
                return (uint)x < (uint)_gw && (uint)z < (uint)_gh ? _grid[((long)z * _gw) + x] : float.PositiveInfinity;
            }

            public long Key(Vector2 point) => Pack((int)MathF.Floor(point.X / Cell), (int)MathF.Floor(point.Y / Cell));

            /// <summary>Whether a hull cell reaching <paramref name="top"/> at <paramref name="point"/> meets a surface there.</summary>
            public bool Blocks(Vector2 point, float top, out float height)
            {
                height = Lowest(point);
                return height < top;
            }

            public bool TryGetLowest(Vector2 point, out float height)
            {
                height = Lowest(point);
                return !float.IsPositiveInfinity(height);
            }

            private static long Pack(int x, int z) => ((long)x << 32) | (uint)z;
        }

        /// <summary>Calls <paramref name="visit"/> for every grid cell whose centre lies in the triangle's top view, with its height there.</summary>
        internal static void Rasterize(Vector3 a, Vector3 b, Vector3 c, Action<int, int, float> visit)
        {
            float area = ((b.X - a.X) * (c.Z - a.Z)) - ((c.X - a.X) * (b.Z - a.Z));
            if (MathF.Abs(area) < 1e-6f) return;
            int x0 = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) / Cell);
            int x1 = (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) / Cell);
            int z0 = (int)MathF.Floor(MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) / Cell);
            int z1 = (int)MathF.Floor(MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) / Cell);
            for (int x = x0; x <= x1; x++)
            for (int z = z0; z <= z1; z++)
            {
                float px = (x + 0.5f) * Cell, pz = (z + 0.5f) * Cell;
                float w0 = (((b.X - px) * (c.Z - pz)) - ((c.X - px) * (b.Z - pz))) / area;
                float w1 = (((c.X - px) * (a.Z - pz)) - ((a.X - px) * (c.Z - pz))) / area;
                float w2 = 1f - w0 - w1;
                if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
                visit(x, z, (w0 * a.Y) + (w1 * b.Y) + (w2 * c.Y));
            }
        }
    }
}

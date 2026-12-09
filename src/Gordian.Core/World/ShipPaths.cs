// src/Gordian.Core/World/ShipPaths.cs
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Gordian.Core.World
{
    /// <summary>Whether a ship's path ends at its dock (it arrives) or starts there (it leaves).</summary>
    public enum ShipPathKind : byte
    {
        Arrival,
        Departure,
    }

    /// <summary>
    /// One arrival or departure of a ship at a dock (#587): the way the ship sails, in the dock zone's own coordinates, and how
    /// long it takes. A departure starts at rest at the dock and gathers speed evenly over <see cref="AccelerationSeconds"/>,
    /// then keeps it; an arrival is the same in reverse, so it slows to rest at the dock. The bow points along the way.
    /// </summary>
    /// <param name="Points">The way in server coordinates (x, height, z), the dock first for a departure and last for an
    /// arrival; drawn as a smooth curve through every point.</param>
    /// <param name="DockHeading">The wire heading (0-255) the ship lies at in the dock.</param>
    /// <param name="TurnYalms">How far from the dock the ship keeps <paramref name="DockHeading"/> before its bow follows the way
    /// (it slides off or onto the pier first); the bow turns smoothly over that distance.</param>
    public sealed record ShipPath(uint Ship, byte Animation, ShipPathKind Kind, float Seconds, float AccelerationSeconds, Vector3[] Points,
        byte DockHeading = 0, float TurnYalms = 0f)
    {
        private float[]? _lengths;
        private const int Samples = 256;

        /// <summary>The length of the way in yalms.</summary>
        public float Length => Lengths()[^1];

        /// <summary>
        /// Where the ship is and where its bow points (wire heading, radians) <paramref name="seconds"/> after its animation
        /// started; held at the ends before the start and after <see cref="Seconds"/>.
        /// </summary>
        public (Vector3 Position, float Heading) PoseAt(double seconds)
        {
            float t = (float)Math.Clamp(seconds, 0.0, Seconds);
            float travelled = Kind == ShipPathKind.Departure ? Distance(t) : Length - Distance(Seconds - t);
            float u = ParameterAt(travelled);
            var position = Sample(u);
            // The bow leads: along the way for a departure, and for an arrival too (it comes in bow first).
            var ahead = Sample(Math.Min(1f, u + 0.5f / Samples)) - Sample(Math.Max(0f, u - 0.5f / Samples));
            float heading = WorldEntity.HeadingOf(ahead.X, ahead.Z);
            if (TurnYalms > 0f)
            {
                float fromDock = Kind == ShipPathKind.Departure ? travelled : Length - travelled;
                float x = Math.Clamp(fromDock / TurnYalms, 0f, 1f);
                float blend = x * x * (3f - (2f * x));
                float dock = DockHeading / 256f * MathF.Tau;
                heading = dock + (MathF.IEEERemainder(heading - dock, MathF.Tau) * blend);
                if (heading < 0f) heading += MathF.Tau;
            }
            return (position, heading);
        }

        /// <summary>
        /// How far a departure has gone <paramref name="t"/> seconds in: evenly faster over <see cref="AccelerationSeconds"/>,
        /// then at the speed that covers the way in <see cref="Seconds"/>.
        /// </summary>
        private float Distance(float t)
        {
            float accel = Math.Clamp(AccelerationSeconds, 0f, Seconds);
            float cruise = Length / Math.Max(0.001f, Seconds - (accel * 0.5f));
            if (t <= accel) return accel <= 0f ? cruise * t : cruise * t * t / (2f * accel);
            return cruise * (t - (accel * 0.5f));
        }

        /// <summary>A point of the smooth curve through <see cref="Points"/> (0 = first point, 1 = last).</summary>
        private Vector3 Sample(float u)
        {
            var p = Points;
            if (p.Length == 1) return p[0];
            float scaled = Math.Clamp(u, 0f, 1f) * (p.Length - 1);
            int i = Math.Min((int)scaled, p.Length - 2);
            float f = scaled - i;
            var before = p[Math.Max(0, i - 1)];
            var after = p[Math.Min(p.Length - 1, i + 2)];
            return CatmullRom(before, p[i], p[i + 1], after, f);
        }

        private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * ((2f * p1) + ((p2 - p0) * t) + (((2f * p0) - (5f * p1) + (4f * p2) - p3) * t2) + (((3f * p1) - p0 - (3f * p2) + p3) * t3));
        }

        private float ParameterAt(float distance)
        {
            var lengths = Lengths();
            float want = Math.Clamp(distance, 0f, lengths[^1]);
            int found = Array.BinarySearch(lengths, want);
            if (found >= 0) return found / (float)Samples;
            int above = ~found;
            if (above <= 0) return 0f;
            if (above > Samples) return 1f;
            float span = lengths[above] - lengths[above - 1];
            return (above - 1 + (span > 0f ? (want - lengths[above - 1]) / span : 0f)) / Samples;
        }

        private float[] Lengths()
        {
            if (_lengths != null) return _lengths;
            var lengths = new float[Samples + 1];
            var previous = Sample(0f);
            for (int i = 1; i <= Samples; i++)
            {
                var point = Sample(i / (float)Samples);
                lengths[i] = lengths[i - 1] + Vector2.Distance(new Vector2(point.X, point.Z), new Vector2(previous.X, previous.Z));
                previous = point;
            }
            return _lengths = lengths;
        }
    }

    /// <summary>
    /// The ways ships sail into and out of their docks (#587). A ship entity (S2C 0x00E SubKind 4) carries an animation (18-25,
    /// in pairs: arrive and leave at one dock) and the second its current one started (<see cref="WorldEntity.TransportStartSeconds"/>);
    /// the client plays the motion itself, in the zone's own coordinates, whatever position the server sends meanwhile
    /// (LandSandBoat moves the entity to a hiding place or a staging point part-way through some animations). No file of the
    /// install holds these ways (every container DAT scanned, 2026-12-09), and the event cutscenes that show a departure only
    /// point their cameras at it (scene file 30765), so the client keeps them by ship number and animation. The ways here are
    /// fitted to retail video and to those cameras, which follow the ship, and to a capture of the retail client on local LandSandBoat (see the doc). Animations and their timing from
    /// LandSandBoat (https://github.com/LandSandBoat/server, data/zones/*/zone.yaml <c>transport</c>, transports/ship.cpp).
    /// **Beyond LandSandBoat / XiPackets**, which do not say what the client draws.
    /// </summary>
    public static class ShipPaths
    {
        private static readonly Dictionary<(uint Ship, byte Animation), ShipPath> Paths = new();

        static ShipPaths()
        {
            // The Manaclipper (17) at Bibiki Bay's Sunset Docks (491.728, 0, 687.394), heading 128 (bow west). It leaves bow
            // first to the west, swings south round the bay and out to the east-south-east (retail departure cutscene, event
            // 14, Manaclipper_Retail_c002_Bibiki_to_Purgonorgo.mp4 from 21 s; its camera cp11 follows the ship, cp12 films it
            // from the beach): 20 yalms by 9 s, about 12 yalms a second by 24 s. LandSandBoat hides it 41 s in.
            var bibikiOut = new[]
            {
                new Vector3(491.728f, 0f, 687.394f), new Vector3(471f, 0f, 685f), new Vector3(443f, 0f, 680f), new Vector3(410f, 0f, 664f),
                new Vector3(388f, 0f, 640f), new Vector3(381f, 0f, 616f), new Vector3(386f, 0f, 597f), new Vector3(404f, 0f, 572f),
                new Vector3(450f, 0f, 538f), new Vector3(507f, 0f, 501f), new Vector3(560f, 0f, 466f),
            };
            Add(new ShipPath(17, 19, ShipPathKind.Departure, 41f, 30f, bibikiOut, DockHeading: 128, TurnYalms: 10f));
            // Arriving, it comes nearly straight in from the east along the pier and slows to rest bow west (the retail client
            // on local LandSandBoat seen from the pier, 587-bibiki-manaclipper-arrival-from-pier.mp4: far out east, a little
            // south, 8 s in; still about 160 yalms out at 24 s; at rest at the berth by 40 s: about 12 yalms a second until the last 6 s).
            var bibikiIn = new[]
            {
                new Vector3(940f, 0f, 640f), new Vector3(840f, 0f, 652f), new Vector3(740f, 0f, 663f), new Vector3(640f, 0f, 676f),
                new Vector3(560f, 0f, 686f), new Vector3(510f, 0f, 688f), new Vector3(491.728f, 0f, 687.394f),
            };
            Add(new ShipPath(17, 18, ShipPathKind.Arrival, 40f, 6f, bibikiIn, DockHeading: 128, TurnYalms: 10f));

            // The barge (16) at Carpenters' Landing's South Landing (246.377, 0, -529.793), heading 192 (bow north). It eases out
            // east into the river and runs north up it (retail departure cutscene, event 14,
            // Phanauet_Channel_Retail_c001_South_to_Central.mp4 from 61.5 s; camera cj1a follows the paddle wheel, cj1b films
            // it going up the river; the river's course from the zone's collision floor). LandSandBoat hides it 31 s in.
            var southOut = new[]
            {
                new Vector3(246.377f, 0f, -529.793f), new Vector3(256f, 0f, -520f), new Vector3(271f, 0f, -510f), new Vector3(280f, 0f, -490f),
                new Vector3(283f, 0f, -465f), new Vector3(283f, 0f, -440f),
            };
            Add(new ShipPath(16, 19, ShipPathKind.Departure, 31f, 20f, southOut, DockHeading: 192, TurnYalms: 50f));
        }

        private static void Add(ShipPath path) => Paths[(path.Ship, path.Animation)] = path;

        /// <summary>The way ship <paramref name="ship"/> sails while playing <paramref name="animation"/>; false when none is known.</summary>
        public static bool TryGet(uint ship, byte animation, out ShipPath path) => Paths.TryGetValue((ship, animation), out path!);

        /// <summary>Every known way (tests and docs).</summary>
        public static IEnumerable<ShipPath> All => Paths.Values;

        /// <summary>
        /// Where a ship entity is drawn at <paramref name="earthSecondsSinceEpoch"/> (the transport clock, see
        /// <see cref="Collision.MovingPlatforms.LegStart"/>'s skew): its path's pose when its animation has one, else false.
        /// </summary>
        public static bool TryGetPose(WorldEntity ship, double earthSecondsSinceEpoch, double clockSkewSeconds, out Vector3 position, out float heading)
        {
            position = default;
            heading = 0f;
            if (ship.ShipNumber is not { } number || !TryGet(number, ship.AnimationState, out var path) || ship.TransportStartSeconds == 0) return false;
            double elapsed = earthSecondsSinceEpoch - (ship.TransportStartSeconds + clockSkewSeconds);
            (position, heading) = path.PoseAt(elapsed);
            return true;
        }
    }
}

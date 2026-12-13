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
    /// One leg of a ship's motion at a dock (#587): an arrival or a departure, the way the ship sails in the dock zone's own
    /// coordinates, when it starts after the animation does and how long it takes. A departure starts at rest at the dock and gathers speed evenly over <see cref="AccelerationSeconds"/>,
    /// then keeps it; an arrival is the same in reverse, so it slows to rest at the dock. The bow points along the way.
    /// </summary>
    /// <param name="Points">The way in server coordinates (x, height, z), the dock first for a departure and last for an
    /// arrival; drawn as a smooth curve through every point.</param>
    /// <param name="DockHeading">The wire heading (0-255) the ship lies at in the dock.</param>
    /// <param name="TurnYalms">How far from the dock the ship keeps <paramref name="DockHeading"/> before its bow follows the way
    /// (it slides off or onto the pier first); the bow turns smoothly over that distance.</param>
    /// <param name="Start">When the leg starts, in seconds after the animation did.</param>
    public sealed record ShipPath(ShipPathKind Kind, float Seconds, float AccelerationSeconds, Vector3[] Points,
        byte DockHeading = 0, float TurnYalms = 0f, float Start = 0f)
    {
        private float[]? _lengths;
        private const int Samples = 256;

        /// <summary>The length of the way in yalms.</summary>
        public float Length => Lengths()[^1];

        /// <summary>The second after the animation started at which the leg ends.</summary>
        public float End => Start + Seconds;

        /// <summary>
        /// Where the ship is and where its bow points (wire heading, radians) <paramref name="seconds"/> after the leg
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

        /// <summary>
        /// The time a leg of <paramref name="points"/> takes at <paramref name="speed"/> yalms a second once it has gathered
        /// speed over <paramref name="accelerationSeconds"/>.
        /// </summary>
        public static float SecondsAt(float speed, float accelerationSeconds, Vector3[] points) =>
            (new ShipPath(ShipPathKind.Departure, 1f, 0f, points).Length / speed) + (accelerationSeconds * 0.5f);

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
    /// What a ship does while it plays one animation (#587): its legs in time order. Before a first arrival leg starts the
    /// ship is not drawn (it is still out of sight); between legs it lies at the dock where the last one left it; after an arrival it
    /// stays there; after a departure it is gone (out of sight, until the server sends its next animation).
    /// </summary>
    public sealed record ShipMotion(uint Ship, byte Animation, ShipPath[] Legs)
    {
        /// <summary>The second, after the animation started, at which the last leg ends.</summary>
        public float End => Legs[^1].End;

        /// <summary>
        /// Where the ship is and where its bow points (wire heading, radians) <paramref name="seconds"/> after its animation
        /// started; false while it is out of sight.
        /// </summary>
        public bool TryPoseAt(double seconds, out Vector3 position, out float heading)
        {
            position = default;
            heading = 0f;
            for (int i = Legs.Length - 1; i >= 0; i--)
            {
                var leg = Legs[i];
                if (seconds < leg.Start) continue;
                if (seconds > leg.End && leg.Kind == ShipPathKind.Departure) return false;
                (position, heading) = leg.PoseAt(seconds - leg.Start);
                return true;
            }
            // Before the first leg: a ship about to leave lies at its dock; one coming in is still out of sight.
            if (Legs[0].Kind == ShipPathKind.Arrival) return false;
            (position, heading) = Legs[0].PoseAt(0);
            return true;
        }
    }

    /// <summary>
    /// The ways ships sail into and out of their docks (#587). A ship entity (S2C 0x00E SubKind 4) carries an animation (18-25,
    /// in pairs: arrive and leave at one dock) and the second its current one started (<see cref="WorldEntity.TransportStartSeconds"/>);
    /// the client plays the motion itself, in the zone's own coordinates, whatever position the server sends meanwhile
    /// (LandSandBoat moves the entity to a hiding place or a staging point part-way through some animations). No file of the
    /// install holds these ways (every container DAT scanned, 2026-12-09), so the client keeps them by ship number and
    /// animation. The ways here are fitted to retail video, to the event cutscenes' cameras (scene file 30765), which follow
    /// the ship, to a capture of the retail client on local LandSandBoat, and to the water in the zone (see the doc).
    /// Animations, their timing and the staging points from LandSandBoat (https://github.com/LandSandBoat/server,
    /// data/zones/*/zone.yaml <c>transport</c>, transports/ship.cpp). **Beyond LandSandBoat / XiPackets**, which do not say
    /// what the client draws.
    /// </summary>
    public static class ShipPaths
    {
        private static readonly Dictionary<(uint Ship, byte Animation), ShipMotion> Motions = new();

        /// <summary>The barge's speed on the river once under way, yalms a second (its South Landing departure).</summary>
        private const float BargeSpeed = 5f;

        static ShipPaths()
        {
            // The Manaclipper (17) at Bibiki Bay's Sunset Docks (491.728, 0, 687.394), heading 128 (bow west). It leaves bow
            // first to the west, swings south round the bay and out to the east-south-east (retail departure cutscene, event
            // 14, Manaclipper_Retail_c002_Bibiki_to_Purgonorgo.mp4 from 21 s; its camera cp11 follows the ship, cp12 films it
            // from the beach): 20 yalms by 9 s, about 12 yalms a second by 24 s. LandSandBoat hides it 41 s in.
            Add(17, 19, Leg(ShipPathKind.Departure, 41f, 30f, 128, 10f,
                (491.728f, 687.394f), (471f, 685f), (443f, 680f), (410f, 664f), (388f, 640f), (381f, 616f), (386f, 597f),
                (404f, 572f), (450f, 538f), (507f, 501f), (560f, 466f)));
            // Arriving, it comes in from the east, a little south, passes south of the rocks at the bay's mouth (x 660-770,
            // z 656-724), and slows to rest bow west (the retail client on local LandSandBoat seen from the pier,
            // 587-bibiki-manaclipper-arrival-from-pier.mp4: far out east, a little south, 8 s in; still about 160 yalms out at
            // 24 s; at rest at the berth by 40 s: about 12 yalms a second until the last 6 s).
            Add(17, 18, Leg(ShipPathKind.Arrival, 40f, 6f, 128, 10f,
                (940f, 626f), (840f, 628f), (740f, 630f), (680f, 634f), (640f, 642f), (600f, 660f), (560f, 678f), (520f, 687f), (491.728f, 687.394f)));

            // At Purgonorgo Isle (-391.373, 0, -364.2), heading 128. It leaves west, swings north round the lagoon (camera cp31
            // turns about (-413, -341) as it does) and runs north out of it towards Bibiki (cp32 ends looking at (-424, -284);
            // Manaclipper_Retail_c003_Purgonorgo_to_Bibiki.mp4, 18-66 s). LandSandBoat hides it 49 s in.
            Add(17, 21, Leg(ShipPathKind.Departure, 49f, 30f, 128, 10f,
                (-391.373f, -364.2f), (-403f, -362f), (-413f, -352f), (-420f, -330f), (-424f, -284f), (-418f, -220f),
                (-395f, -150f), (-350f, -90f)));
            // Arriving, it comes down the same water from the north-east and swings west into the berth (the arrival cutscene's
            // camera cp20 follows it from (-362, -338) to the berth; Manaclipper_Retail_c002_Bibiki_to_Purgonorgo.mp4 from
            // 470 s). At about 9 yalms a second it comes into sight 12 s after LandSandBoat's stamp and docks at 51 s, when
            // LandSandBoat opens the gangway.
            var purgonorgoIn = Leg(ShipPathKind.Arrival, 39f, 8f, 128, 10f,
                (-320f, -60f), (-345f, -160f), (-352f, -250f), (-358f, -320f), (-370f, -352f), (-382f, -362f), (-391.373f, -364.2f));
            Add(17, 20, purgonorgoIn with { Start = 12f });

            // The barge (16) at Carpenters' Landing's South Landing (246.377, 0, -529.793), heading 192 (bow north). It eases out
            // east into the river and runs north up it (retail departure cutscene, event 14,
            // Phanauet_Channel_Retail_c001_South_to_Central.mp4 from 61.5 s; camera cj1a follows the paddle wheel, cj1b films
            // it going up the river; about 105 yalms in LandSandBoat's 31 s), then keeps on up the river and round the bend
            // west at z -320, out of sight of the landing (the river's course from the zone's collision floor).
            var southOut = Points((246.377f, -529.793f), (256f, -520f), (271f, -510f), (280f, -490f), (283f, -465f), (283f, -440f),
                (296f, -400f), (318f, -362f), (316f, -330f), (290f, -318f), (240f, -318f), (190f, -320f));
            Add(16, 19, new ShipPath(ShipPathKind.Departure, ShipPath.SecondsAt(BargeSpeed, 20f, southOut), 20f, southOut, 192, 50f));
            // Arriving for boarding it comes up from the pool south of the landing, where it turned round, bow north
            // (LandSandBoat docks it 31 s in).
            Add(16, 18, Leg(ShipPathKind.Arrival, 31f, 10f, 192, 20f,
                (322f, -680f), (310f, -640f), (292f, -600f), (270f, -562f), (254f, -542f), (246.377f, -529.793f)));
            // Out of service (23): it comes down the river from Central Landing bow south and lands its passengers (bg-wiki's
            // arrival at 23:35, 8 game minutes after the stamp; the arrival cutscene's camera cj50 watches it slide south into
            // the berth), then at 52 s leaves south into the pool (LandSandBoat's staging point (275, -560) at 56 s) and on
            // round the bend, out of sight, where it turns round (the maintainer's retail check, 2026-12-12).
            Add(16, 23,
                Leg(ShipPathKind.Arrival, 30f, 10f, 64, 15f,
                    (296f, -400f), (283f, -440f), (283f, -465f), (280f, -490f), (268f, -512f), (255f, -525f), (246.377f, -529.793f)),
                Leg(ShipPathKind.Departure, 32f, 15f, 64, 10f,
                    (246.377f, -529.793f), (255f, -548f), (275f, -575f), (300f, -620f), (322f, -680f)) with { Start = 52f });

            // Central Landing (-125.042, 0, 72.786), heading 160 (bow north-west). Arriving from the South Landing it comes up
            // the eastern channel and in through the gap at z 0-18, north-west to the berth (the arrival cutscene's camera
            // cj20 follows it from (-74, 40)); LandSandBoat docks it 31 s in.
            Add(16, 20, Leg(ShipPathKind.Arrival, 31f, 10f, 160, 20f,
                (30f, 5f), (5f, 20f), (-40f, 32f), (-74f, 42f), (-97f, 62f), (-125.042f, 72.786f)));
            // Leaving, it heads north into the lagoon (the departure cutscene's camera cj31 ends looking at (-112, 124);
            // Phanauet_Channel_Retail_c000_Central_to_South.mp4, 24-60 s), turns round in it and goes out through the same gap
            // and south down the eastern channel, out of sight behind the point.
            var centralOut = Points((-125.042f, 72.786f), (-118f, 90f), (-112f, 124f), (-90f, 150f), (-50f, 140f), (-30f, 100f),
                (-10f, 50f), (10f, 15f), (35f, 0f), (35f, -60f));
            Add(16, 21, new ShipPath(ShipPathKind.Departure, ShipPath.SecondsAt(BargeSpeed, 20f, centralOut), 20f, centralOut, 160, 20f));

            // North Landing (-291.355, 0, 516.868). Out of service (22): it comes up the river from the south-east and in from
            // the east to land its passengers (bg-wiki's arrival at 16:00; the arrival cutscene's camera cj40 follows it west
            // from (-251, 509) to the berth), then at 50 s goes off north-east (LandSandBoat's staging point (-260, 550) at
            // 53 s) up the open water, out of sight, to turn round (the maintainer's retail check, 2026-12-12).
            Add(16, 22,
                Leg(ShipPathKind.Arrival, 24f, 8f, 160, 15f,
                    (-175f, 485f), (-210f, 508f), (-245f, 512f), (-270f, 515f), (-291.355f, 516.868f)),
                Leg(ShipPathKind.Departure, 40f, 15f, 160, 20f,
                    (-291.355f, 516.868f), (-280f, 535f), (-260f, 552f), (-235f, 580f), (-210f, 620f), (-185f, 665f)) with { Start = 50f });
            // For boarding (24) it comes back from the north-east and hooks round west of the berth into it, bow south-east,
            // ready to leave (LandSandBoat docks it 40 s in, heading 32; bg-wiki's boarding at 16:45).
            Add(16, 24, Leg(ShipPathKind.Arrival, 40f, 10f, 32, 10f,
                (-175f, 660f), (-215f, 610f), (-255f, 575f), (-290f, 560f), (-312f, 545f), (-305f, 528f), (-291.355f, 516.868f)));
            // Leaving (25), it goes south-east off the berth and east, then down the river south-east (the departure
            // cutscene's cameras: cj70 looks at (-273, 506) at the start, cj71 ends at (-185, 508)).
            var northOut = Points((-291.355f, 516.868f), (-272f, 505f), (-250f, 505f), (-220f, 512f), (-195f, 508f), (-175f, 490f),
                (-160f, 460f), (-150f, 430f));
            Add(16, 25, new ShipPath(ShipPathKind.Departure, ShipPath.SecondsAt(BargeSpeed, 20f, northOut), 20f, northOut, 32, 10f));
        }

        private static Vector3[] Points(params (float X, float Z)[] points) =>
            Array.ConvertAll(points, p => new Vector3(p.X, 0f, p.Z));

        private static ShipPath Leg(ShipPathKind kind, float seconds, float accelerationSeconds, byte dockHeading, float turnYalms,
            params (float X, float Z)[] points) =>
            new(kind, seconds, accelerationSeconds, Points(points), dockHeading, turnYalms);

        private static void Add(uint ship, byte animation, params ShipPath[] legs) => Motions[(ship, animation)] = new ShipMotion(ship, animation, legs);

        /// <summary>What ship <paramref name="ship"/> does while playing <paramref name="animation"/>; false when nothing is known.</summary>
        public static bool TryGet(uint ship, byte animation, out ShipMotion motion) => Motions.TryGetValue((ship, animation), out motion!);

        /// <summary>Every known motion (tests and docs).</summary>
        public static IEnumerable<ShipMotion> All => Motions.Values;

        /// <summary>
        /// How a ship entity is drawn at <paramref name="earthSecondsSinceEpoch"/> (the transport clock, see
        /// <see cref="Collision.MovingPlatforms.LegStart"/>'s skew). False when its animation has no known motion: it is drawn
        /// where the server puts it. True with <paramref name="hidden"/> while the motion has it out of sight.
        /// </summary>
        public static bool TryGetPose(WorldEntity ship, double earthSecondsSinceEpoch, double clockSkewSeconds, out Vector3 position, out float heading, out bool hidden)
        {
            position = default;
            heading = 0f;
            hidden = false;
            if (ship.ShipNumber is not { } number || !TryGet(number, ship.AnimationState, out var motion) || ship.TransportStartSeconds == 0) return false;
            double elapsed = earthSecondsSinceEpoch - (ship.TransportStartSeconds + clockSkewSeconds);
            hidden = !motion.TryPoseAt(elapsed, out position, out heading);
            return true;
        }
    }
}

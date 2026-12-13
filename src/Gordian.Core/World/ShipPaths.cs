// src/Gordian.Core/World/ShipPaths.cs
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Gordian.Core.World
{
    /// <summary>Whether a ship's path ends at its dock (it arrives) or starts there (it leaves), or moves it sideways.</summary>
    public enum ShipPathKind : byte
    {
        /// <summary>Comes in bow first and slows to rest at the end of the way.</summary>
        Arrival,

        /// <summary>Gathers speed from rest at the start of the way and keeps it; out of sight once it ends.</summary>
        Departure,

        /// <summary>
        /// Pushes off from the pier or pulls in to it: starts and ends at rest, the bow held at
        /// <see cref="ShipPath.DockHeading"/> the whole way (retail's ships line up beside the berth and pull in slowly, and
        /// push off sideways before they get under way; the maintainer's check, 2026-12-12).
        /// </summary>
        Shift,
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
            if (Kind == ShipPathKind.Shift)
            {
                float x = Seconds > 0f ? t / Seconds : 1f;
                return (Sample(ParameterAt(Length * x * x * (3f - (2f * x)))), DockHeading / 256f * MathF.Tau);
            }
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

        /// <summary>The point of the way <paramref name="distance"/> yalms along it from its first point.</summary>
        public Vector3 PointAt(float distance) => Sample(ParameterAt(distance));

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

        /// <summary>The barge's speed on the river once under way leaving a landing, yalms a second (its South Landing departure).</summary>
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
            // 24 s; at rest at the berth by 40 s: about 12 yalms a second until the last 6 s). LandSandBoat opens the gangway
            // 40 s in on the Purgonorgo run and 41 s in on the tour, so it lies at rest a second before that.
            Add(17, 18, Leg(ShipPathKind.Arrival, 39f, 6f, 128, 10f,
                (940f, 626f), (840f, 628f), (740f, 630f), (680f, 631f), (640f, 640f), (600f, 660f), (560f, 678f), (520f, 687f), (491.728f, 687.394f)));

            // Every way below was checked against the dock zone's own meshes with the vessel's real model, swept along it every
            // quarter second (ShipPathClearanceRealDataTests): no hull cell meets rock, bank or trees above the water, except a
            // graze under 1 yalm high at the bend gap north of the South Landing (28 yalms wide, as wide as the barge's
            // ramps), out of sight of every landing. At a berth the ship pulls in sideways from a point beside it and pushes
            // off the same way before it gets under way (ShipPathKind.Shift), as retail's ships do, so the gangway side never
            // sweeps along the pier.

            // Purgonorgo Isle (-391.373, 0, -364.2), heading 128 (bow west), the pier and its gangway to the south. Leaving, it
            // pushes off north, goes west, swings north round the lagoon's west side, up the channel and out west across the
            // north basin, behind the western cliff from the pier (the maintainer's freecam route, 2026-12-12, magenta; the
            // departure cutscene's camera cp31 turns about (-413, -341) as it swings; LandSandBoat hides it 49 s in).
            var purgonorgo = new Vector3(-391.373f, 0f, -364.2f);
            var purgonorgoOff = new Vector3(-391.373f, 0f, -354.2f);
            Add(17, 21, Chain(
                Shift(5f, 128, purgonorgo, purgonorgoOff),
                Leg(ShipPathKind.Departure, 44f, 25f, 128, 10f,
                    (-391.373f, -354.2f), (-404f, -352f), (-418f, -345f), (-426f, -331f), (-425f, -312f), (-410f, -290f),
                    (-391f, -262f), (-385f, -230f), (-387f, -195f), (-392f, -160f), (-412f, -128f), (-440f, -106f),
                    (-480f, -96f), (-530f, -93f), (-590f, -92f))));
            // Arriving, it comes in from the west across the north basin, down the channel's east side (west of the rock at
            // (-329, -178)), along the lagoon's east side and round west to line up north of the berth, then pulls in (the
            // maintainer's yellow route; the arrival cutscene's camera cp20 follows it from (-362, -338)). It comes into sight
            // 6 s after the stamp and lies at the berth at 49 s, two seconds before LandSandBoat opens the gangway (51 s).
            Add(17, 20, Chain(
                Leg(ShipPathKind.Arrival, 37f, 8f, 128, 10f,
                    (-590f, -92f), (-530f, -94f), (-480f, -98f), (-440f, -112f), (-405f, -140f), (-382f, -175f), (-370f, -210f),
                    (-364f, -250f), (-362f, -290f), (-366f, -322f), (-376f, -345f), (-391.373f, -354.2f)) with { Start = 6f },
                Shift(6f, 128, purgonorgoOff, purgonorgo)));

            // The barge (16) at Carpenters' Landing's South Landing (246.377, 0, -529.793), the pier and gangway to the west.
            // Leaving (19) bow north, it eases out east into the river and runs north up it (retail departure cutscene, event
            // 14, Phanauet_Channel_Retail_c001_South_to_Central.mp4 from 61.5 s; camera cj1a follows the paddle wheel, cj1b
            // films it going up the river; about 105 yalms in LandSandBoat's 31 s), through the gap at the bend and west along
            // the channel at z -316, out of sight of the landing.
            var south = new Vector3(246.377f, 0f, -529.793f);
            var southOff = new Vector3(256.377f, 0f, -529.793f);
            var southOut = Points((246.377f, -529.793f), (257.9f, -522.1f), (266.4f, -508.7f), (272.9f, -488.6f), (277f, -462.9f),
                (281.7f, -436.4f), (293.9f, -414f), (317.7f, -400.3f), (325.3f, -380.3f), (326.3f, -362.8f), (325.3f, -350.8f),
                (322.6f, -338f), (314.7f, -322.7f), (289.2f, -316.2f), (252.3f, -315f), (210f, -318f));
            Add(16, 19, new ShipPath(ShipPathKind.Departure, ShipPath.SecondsAt(BargeSpeed, 20f, southOut), 20f, southOut, 192, 50f));
            // Arriving for boarding (18) it comes up bow north from the channel south-east of the pool, where it turned round,
            // lines up east of the berth and pulls in. LandSandBoat opens the gangway 31 s in, so it lies at the berth at 30 s
            // and comes into sight part-way up that channel, where the out-of-service pass (23) went out of sight.
            Add(16, 18, Chain(
                InboundLeg(26f, 192, 15f, (402f, -790f), (397f, -748f), (378.2f, -714.5f), (352f, -686.3f), (324.2f, -657.2f),
                    (300.8f, -623.7f), (282.6f, -589.6f), (268.3f, -558.4f), (256.377f, -529.793f)),
                Shift(4f, 192, southOff, south)));
            // Out of service (23): it comes into sight from behind the plateau in the channel north of the bend, comes down the
            // river bow south and pulls in to land its passengers (the arrival cutscene's camera cj50 watches it slide south
            // into the berth), then pushes off and leaves south through the pool (LandSandBoat's staging point (275, -560) at
            // 56 s) into the channel south-east of it, out of sight, to turn round (the maintainer's retail check, 2026-12-12).
            // It lies at the berth from 30 s to 50 s and is gone at 80 s, before the next run (18, 86 s after it) comes back
            // into sight at the same point of the channel.
            Add(16, 23, Chain(
                InboundLeg(26f, 64, 15f, (262f, -315f), (298.2f, -315f), (317.9f, -319.8f), (323f, -328.9f), (323.6f, -346.6f),
                    (326.3f, -368.3f), (325.3f, -380.8f), (319.5f, -401.5f), (292f, -411f), (281.4f, -429.8f), (275.8f, -457.9f),
                    (271.5f, -484f), (269.2f, -505.9f), (262.6f, -520.9f), (256.377f, -529.793f)),
                Shift(4f, 64, southOff, south),
                Shift(4f, 64, south, southOff) with { Start = 20f },
                OutboundLeg(26f, 64, 15f, (256.377f, -529.793f), (265.6f, -556f), (280f, -586.3f), (300f, -620.7f), (322.8f, -656f),
                    (352f, -683.5f), (377.4f, -711.2f), (394.8f, -745.2f), (402f, -790f))));

            // Central Landing (-125.042, 0, 72.786), heading 160 (bow north-west), the gangway to the south-west. Arriving from
            // the South Landing (20) it comes up the eastern channel and in through the gap at z 0-18, north-west across the
            // lagoon (the arrival cutscene's camera cj20 follows it from (-74, 40)), lines up north-east of the berth and pulls in.
            // LandSandBoat opens the gangway 31 s in, so it lies at the berth at 30 s, coming into sight near the gap.
            var central = new Vector3(-125.042f, 0f, 72.786f);
            var centralOff = new Vector3(-117.971f, 0f, 79.857f);
            Add(16, 20, Chain(
                InboundLeg(26f, 160, 10f, (45f, -80f), (40f, -42f), (32f, -11.5f), (18.1f, 10.4f), (-1.8f, 27.8f), (-30f, 39.3f),
                    (-60f, 46.5f), (-84.9f, 54.5f), (-103f, 66f), (-117.971f, 79.857f)),
                Shift(4f, 160, centralOff, central)));
            // Leaving (21), it pushes off, heads north into the lagoon (the departure cutscene's camera cj31 ends looking at
            // (-112, 124); Phanauet_Channel_Retail_c000_Central_to_South.mp4, 24-60 s), turns round in it and goes out through
            // the same gap and south down the eastern channel, out of sight behind the point.
            var centralOut = Points((-117.971f, 79.857f), (-133.1f, 99.5f), (-130.5f, 118.6f), (-116.1f, 138.4f), (-91.9f, 151.4f),
                (-65.1f, 146.5f), (-46.7f, 125.2f), (-37.4f, 94.7f), (-28f, 62.4f), (-10.7f, 35.4f), (12.2f, 13.2f), (31.8f, -13.6f),
                (40.5f, -49.3f), (45f, -90f));
            Add(16, 21, Chain(
                Shift(6f, 160, central, centralOff),
                new ShipPath(ShipPathKind.Departure, ShipPath.SecondsAt(BargeSpeed, 20f, centralOut), 20f, centralOut, 160, 15f)));

            // North Landing (-291.355, 0, 516.868), the gangway to the south-west; it always pulls in and pushes off to the
            // north-east. Out of service (22): it comes up the river from the south, round the point and in from the east,
            // lines up and pulls in bow north-west to land its passengers (bg-wiki's arrival at 16:00; the arrival cutscene's
            // camera cj40 follows it west from (-251, 509)), then pushes off and goes off north-east up the lake to its far end,
            // out of sight, to turn round (LandSandBoat's staging point (-260, 550) at 53 s; the maintainer's retail check,
            // 2026-12-12). It lies at the berth from 30 s to 48 s and is gone at 87 s, before the next run (24, 90 s after it)
            // comes back into sight at the same point of the lake.
            var north = new Vector3(-291.355f, 0f, 516.868f);
            var northOff = new Vector3(-284.284f, 0f, 523.939f);
            Add(16, 22, Chain(
                InboundLeg(26f, 160, 15f, (-100f, 350f), (-121.2f, 382f), (-131.8f, 430.2f), (-153.2f, 469.7f), (-184.6f, 496.4f),
                    (-218f, 511f), (-247.3f, 516.9f), (-268.5f, 520f), (-284.284f, 523.939f)),
                Shift(4f, 160, northOff, north),
                Shift(4f, 160, north, northOff) with { Start = 18f },
                OutboundLeg(35f, 160, 25f, (-284.284f, 523.939f), (-268f, 553.1f), (-247.7f, 594.7f), (-223.7f, 649.3f), (-200.5f, 710f),
                    (-185.5f, 770.5f), (-184.6f, 825.9f), (-195.8f, 868.2f), (-210f, 900f))));
            // For boarding (24) it comes back down the lake, swings round west of the berth to line up bow south-east and pulls
            // in. LandSandBoat opens the gangway 40 s in (bg-wiki's boarding at 16:45), so it lies at the berth at 39 s, coming
            // into sight part-way down the lake.
            Add(16, 24, Chain(
                InboundLeg(35f, 32, 10f, (-210f, 900f), (-195.8f, 868.2f), (-184.1f, 825.1f), (-185.3f, 769.5f), (-201.6f, 709.6f),
                    (-229.1f, 652.9f), (-260.2f, 607.8f), (-289.8f, 578.2f), (-311.9f, 561.5f), (-317.9f, 550.1f), (-305.4f, 539.4f),
                    (-284.284f, 523.939f)),
                Shift(4f, 32, northOff, north)));
            // Leaving (25), it pushes off, runs east between the point and the island (the departure cutscene's cameras: cj70
            // looks at (-273, 506) at the start, cj71 ends at (-185, 508)) and down the river south, out of sight.
            var northOut = Points((-284.284f, 523.939f), (-263.5f, 519.7f), (-239f, 516.8f), (-211.4f, 509.9f), (-181.9f, 496.9f),
                (-152.7f, 474.8f), (-130.4f, 439.5f), (-123.3f, 386.2f), (-108f, 362f));
            Add(16, 25, Chain(
                Shift(5f, 32, north, northOff),
                new ShipPath(ShipPathKind.Departure, ShipPath.SecondsAt(BargeSpeed, 20f, northOut), 20f, northOut, 32, 15f)));

        }

        /// <summary>
        /// The barge's out-of-service passes (#587): its animation and the second of the Vana'diel day (Earth seconds after
        /// midnight, of <see cref="VanaDaySeconds"/>) the pass starts: the South Landing at 8:47 and 23:27, the North Landing
        /// at 15:52. LandSandBoat never sends these animations after the server starts: each out-of-service run has a single
        /// phase, which <c>ShipHandler::tick</c> enters once, and every run of the zone moves the same barge entity, so the
        /// next boarding run's animation replaces it (transports/ship_handler.cpp, ship.cpp). The client plays them on the
        /// clock instead, while the server's own animation has the barge out of sight. Offsets from LandSandBoat
        /// (data/zones/carpenters_landing/zone.yaml, <c>barge_south_oos_day</c> 1265, <c>barge_north_oos</c> 2285,
        /// <c>barge_south_oos_night</c> 3377). **Differs from LandSandBoat**, which shows no out-of-service pass.
        /// </summary>
        private static readonly (uint Ship, byte Animation, double DaySecond)[] ScheduledPasses =
        {
            (16, 23, 1265.0), (16, 22, 2285.0), (16, 23, 3377.0),
        };

        /// <summary>
        /// The scheduled pass (<see cref="ScheduledPasses"/>) ship <paramref name="ship"/> is making at server time
        /// <paramref name="serverSeconds"/> (Earth seconds since the Vana'diel epoch), and where it is; false when none.
        /// </summary>
        private static bool TryScheduledPass(uint ship, double serverSeconds, out Vector3 position, out float heading)
        {
            position = default;
            heading = 0f;
            foreach (var pass in ScheduledPasses)
            {
                if (pass.Ship != ship || !TryGet(pass.Ship, pass.Animation, out var motion)) continue;
                double into = (serverSeconds - pass.DaySecond) % VanaDaySeconds;
                if (into < 0) into += VanaDaySeconds;
                if (motion.TryPoseAt(into, out position, out heading)) return true;
            }
            return false;
        }

        private static Vector3[] Points(params (float X, float Z)[] points) =>
            Array.ConvertAll(points, p => new Vector3(p.X, 0f, p.Z));

        private static ShipPath Leg(ShipPathKind kind, float seconds, float accelerationSeconds, byte dockHeading, float turnYalms,
            params (float X, float Z)[] points) =>
            new(kind, seconds, accelerationSeconds, Points(points), dockHeading, turnYalms);

        private static void Add(uint ship, byte animation, params ShipPath[] legs) => Motions[(ship, animation)] = new ShipMotion(ship, animation, legs);

        /// <summary>
        /// The barge's speed coming in to a landing, and leaving one out of service, yalms a second (an estimate: a little
        /// faster than it leaves for boarding, so it is at the berth when LandSandBoat opens the gangway).
        /// </summary>
        private const float BargeInboundSpeed = 7f;

        /// <summary>How long the barge takes to slow to rest coming in, or to gather speed leaving out of service, seconds.</summary>
        private const float BargeEaseSeconds = 8f;

        /// <summary>
        /// A barge leg in to a landing that takes <paramref name="seconds"/>: the last part of the way, as far as it comes in
        /// that time at <see cref="BargeInboundSpeed"/>, slowing over its last <see cref="BargeEaseSeconds"/>. It comes into
        /// sight where that part starts.
        /// </summary>
        private static ShipPath InboundLeg(float seconds, byte dockHeading, float turnYalms, params (float X, float Z)[] points)
        {
            var way = Part(Points(points), BargeInboundSpeed * (seconds - (BargeEaseSeconds * 0.5f)), fromEnd: true);
            return new ShipPath(ShipPathKind.Arrival, seconds, BargeEaseSeconds, way, dockHeading, turnYalms);
        }

        /// <summary>
        /// A barge leg away from a landing that takes <paramref name="seconds"/>: the first part of the way, as far as it goes
        /// in that time at <see cref="BargeInboundSpeed"/> after gathering speed over <see cref="BargeEaseSeconds"/>. It goes
        /// out of sight where that part ends.
        /// </summary>
        private static ShipPath OutboundLeg(float seconds, byte dockHeading, float turnYalms, params (float X, float Z)[] points)
        {
            var way = Part(Points(points), BargeInboundSpeed * (seconds - (BargeEaseSeconds * 0.5f)), fromEnd: false);
            return new ShipPath(ShipPathKind.Departure, seconds, BargeEaseSeconds, way, dockHeading, turnYalms);
        }

        /// <summary>
        /// The first (or, <paramref name="fromEnd"/>, the last) <paramref name="yalms"/> of the smooth way through
        /// <paramref name="way"/>, as points every 4 yalms or less along it (close enough that the curve through them keeps to the way); the whole way when it is no longer.
        /// </summary>
        private static Vector3[] Part(Vector3[] way, float yalms, bool fromEnd)
        {
            var curve = new ShipPath(ShipPathKind.Departure, 1f, 0f, way);
            float length = curve.Length;
            if (yalms >= length) return way;
            float from = fromEnd ? length - yalms : 0f;
            int steps = Math.Max(2, (int)MathF.Ceiling(yalms / 4f));
            var points = new Vector3[steps + 1];
            for (int i = 0; i <= steps; i++) points[i] = curve.PointAt(from + (yalms * i / steps));
            if (fromEnd) points[^1] = way[^1];
            else points[0] = way[0];
            return points;
        }

        /// <summary>A sideways move between the berth and the point beside it, the bow held at <paramref name="heading"/>.</summary>
        private static ShipPath Shift(float seconds, byte heading, Vector3 from, Vector3 to) =>
            new(ShipPathKind.Shift, seconds, 0f, new[] { from, to }, heading);

        /// <summary>
        /// Legs one after another: each leg after the first starts its own <see cref="ShipPath.Start"/> seconds after the one
        /// before it ends (the first keeps its start).
        /// </summary>
        private static ShipPath[] Chain(params ShipPath[] legs)
        {
            for (int i = 1; i < legs.Length; i++) legs[i] = legs[i] with { Start = legs[i - 1].End + legs[i].Start };
            return legs;
        }

        /// <summary>One Vana'diel day in Earth seconds (24 game hours of 144 s).</summary>
        private const double VanaDaySeconds = 3456.0;

        /// <summary>What ship <paramref name="ship"/> does while playing <paramref name="animation"/>; false when nothing is known.</summary>
        public static bool TryGet(uint ship, byte animation, out ShipMotion motion) => Motions.TryGetValue((ship, animation), out motion!);

        /// <summary>Every known motion (tests and docs).</summary>
        public static IEnumerable<ShipMotion> All => Motions.Values;

        /// <summary>
        /// How a ship entity is drawn at <paramref name="earthSecondsSinceEpoch"/> (the transport clock, see
        /// <see cref="Collision.MovingPlatforms.LegStart"/>'s skew). False when its animation has no known motion: it is drawn
        /// where the server puts it. True with <paramref name="hidden"/> while the motion has it out of sight and no scheduled
        /// pass the server does not send (<see cref="ScheduledPasses"/>) is under way.
        /// </summary>
        public static bool TryGetPose(WorldEntity ship, double earthSecondsSinceEpoch, double clockSkewSeconds, out Vector3 position, out float heading, out bool hidden)
        {
            position = default;
            heading = 0f;
            hidden = false;
            if (ship.ShipNumber is not { } number || !TryGet(number, ship.AnimationState, out var motion) || ship.TransportStartSeconds == 0) return false;
            double elapsed = earthSecondsSinceEpoch - (ship.TransportStartSeconds + clockSkewSeconds);
            hidden = !motion.TryPoseAt(elapsed, out position, out heading);
            // Out of sight on the server's animation: a pass the server does not send may be under way.
            if (hidden && TryScheduledPass(number, earthSecondsSinceEpoch - clockSkewSeconds, out position, out heading)) hidden = false;
            return true;
        }
    }
}

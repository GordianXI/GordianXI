using System;
using System.Buffers.Binary;
using System.Numerics;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;

namespace Gordian.Core.Tests.World
{
    /// <summary>Ships sailing into and out of their docks (#587).</summary>
    public class ShipPathsTests
    {
        private static readonly Vector3 BibikiDock = new(491.728f, 0f, 687.394f);
        private static readonly Vector3 SouthLanding = new(246.377f, 0f, -529.793f);

        private static byte Wire(float radians) => (byte)Math.Round(radians / MathF.Tau * 256f);

        [Fact]
        public void TheManaclipperLeavesBibikiBay_BowFirstWest_ThenOutToTheEast()
        {
            Assert.True(ShipPaths.TryGet(17, 19, out var motion));
            var path = Assert.Single(motion.Legs);
            Assert.Equal(ShipPathKind.Departure, path.Kind);

            var (start, heading) = path.PoseAt(0);
            Assert.Equal(BibikiDock, start);
            Assert.InRange(Wire(heading), 126, 130); // LandSandBoat's dock heading 128: bow west

            // Retail's departure cutscene: about 20 yalms west by 9 s, the bay's south side by 24 s, the channel by 37 s.
            var (nine, _) = path.PoseAt(9);
            Assert.InRange(Vector2.Distance(new(nine.X, nine.Z), new(BibikiDock.X, BibikiDock.Z)), 15f, 25f);
            Assert.True(nine.X < BibikiDock.X);
            var (late, _) = path.PoseAt(37);
            Assert.InRange(Vector2.Distance(new(late.X, late.Z), new(507f, 501f)), 0f, 25f);

            // A leg holds its ends; the motion lies at the dock before it and is gone after it.
            Assert.Equal(path.PoseAt(path.Seconds).Position, path.PoseAt(path.Seconds + 100).Position);
            Assert.Equal(start, path.PoseAt(-5).Position);
            Assert.True(motion.TryPoseAt(-5, out var before, out _));
            Assert.Equal(start, before);
            Assert.False(motion.TryPoseAt(path.Seconds + 1, out _, out _));
        }

        [Fact]
        public void AnArrival_SlowsToRestAtTheDock_BowWest()
        {
            Assert.True(ShipPaths.TryGet(17, 18, out var motion));
            var path = Assert.Single(motion.Legs);
            Assert.Equal(ShipPathKind.Arrival, path.Kind);
            var (end, heading) = path.PoseAt(path.Seconds);
            Assert.True(Vector3.Distance(BibikiDock, end) < 0.01f, $"{end}");
            Assert.InRange(Wire(heading), 126, 130);
            // Still at the dock long after: a docked ship keeps its arrival animation and stamp (LandSandBoat ship.cpp).
            Assert.True(motion.TryPoseAt(path.Seconds + 300, out var long_after, out _));
            Assert.True(Vector3.Distance(BibikiDock, long_after) < 0.01f);
            // It passes south of the rocks at the bay's mouth (x 660-770, z 656-724; round 2: it went through them).
            for (float t = 0; t <= path.Seconds; t += 0.25f)
            {
                var (p, _) = path.PoseAt(t);
                Assert.False(p.X is > 650f and < 775f && p.Z > 645f, $"{t}: {p}");
            }

            // Slowing down: the last second covers less than a second halfway.
            float last = Vector3.Distance(path.PoseAt(path.Seconds - 1).Position, end);
            float middle = Vector3.Distance(path.PoseAt(path.Seconds / 2).Position, path.PoseAt(path.Seconds / 2 + 1).Position);
            Assert.True(last < middle, $"{last} vs {middle}");
        }

        [Fact]
        public void TheBarge_SlidesOffTheSouthLandingBowNorth_ThenRunsUpTheRiver()
        {
            Assert.True(ShipPaths.TryGet(16, 19, out var motion));
            var path = Assert.Single(motion.Legs);
            var (start, heading) = path.PoseAt(0);
            Assert.Equal(SouthLanding, start);
            Assert.InRange(Wire(heading), 190, 194);
            // Still bow north while it slides north-east off the pier (retail cutscene camera cj1a, 15.5 s).
            var (sliding, slidingHeading) = path.PoseAt(10);
            Assert.True(sliding.X > SouthLanding.X && sliding.Z > SouthLanding.Z);
            Assert.InRange(Wire(slidingHeading), 185, 199);
            // LandSandBoat's 31 s: about 105 yalms up the river.
            var (lsb, _) = path.PoseAt(31);
            Assert.InRange(lsb.Z, -450f, -425f);
            // Then on round the bend and out of sight of the landing (round 2: it stopped a little north of it), and gone.
            var (late, _) = path.PoseAt(path.Seconds);
            Assert.True(late.Z > -330f && late.X < 215f, $"{late}");
            Assert.False(motion.TryPoseAt(path.Seconds + 1, out _, out _));
        }

        [Fact]
        public void EveryMotion_StartsOrEndsAtItsDock_AndKeepsMoving()
        {
            Assert.Equal(12, System.Linq.Enumerable.Count(ShipPaths.All));
            foreach (var motion in ShipPaths.All)
            {
                foreach (var leg in motion.Legs)
                {
                    var dock = leg.Kind == ShipPathKind.Arrival ? leg.Points[^1] : leg.Points[0];
                    var (atDock, heading) = leg.PoseAt(leg.Kind == ShipPathKind.Arrival ? leg.Seconds : 0);
                    Assert.True(Vector3.Distance(dock, atDock) < 0.01f, $"{motion.Ship}/{motion.Animation}: {atDock}");
                    Assert.Equal(leg.DockHeading, Wire(heading) % 256);
                    // No stalls: every second covers ground until the last (an arrival's) or after the first (a departure's).
                    for (float t = 1; t < leg.Seconds - 1; t++)
                        Assert.True(Vector3.Distance(leg.PoseAt(t).Position, leg.PoseAt(t + 1).Position) > 0.2f, $"{motion.Ship}/{motion.Animation} at {t}");
                }
            }
        }

        [Fact]
        public void AnArrival_ThatStartsLate_IsOutOfSightUntilThen()
        {
            // The Manaclipper at Purgonorgo Isle: in sight 6 s after the stamp, at the berth before LandSandBoat's 51 s.
            Assert.True(ShipPaths.TryGet(17, 20, out var motion));
            Assert.False(motion.TryPoseAt(5, out _, out _));
            Assert.True(motion.TryPoseAt(13, out var coming, out _));
            Assert.True(coming.Z > -150f, $"{coming}");
            Assert.InRange(motion.End, 48f, 50f);
            Assert.True(motion.TryPoseAt(motion.End, out var docked, out _));
            Assert.True(Vector2.Distance(new(docked.X, docked.Z), new(-391.373f, -364.2f)) < 0.01f);
        }

        [Fact]
        public void AnOutOfServicePass_Lands_Waits_ThenLeavesOutOfSight()
        {
            // The barge at the South Landing (23): down the river bow south, pulls in, waits, pushes off, leaves south.
            Assert.True(ShipPaths.TryGet(16, 23, out var motion));
            Assert.Equal(new[] { ShipPathKind.Arrival, ShipPathKind.Shift, ShipPathKind.Shift, ShipPathKind.Departure },
                System.Linq.Enumerable.Select(motion.Legs, l => l.Kind));
            Assert.True(motion.TryPoseAt(2, out var coming, out _));
            Assert.True(coming.Z > -420f && coming.X > 300f, $"{coming}"); // in the river at the bend, north of the landing
            float landed = motion.Legs[1].End;
            Assert.True(motion.TryPoseAt(landed + 5, out var atBerth, out float heading));
            Assert.True(Vector3.Distance(SouthLanding, atBerth) < 0.01f);
            Assert.Equal(64, Wire(heading));
            Assert.InRange(motion.Legs[2].Start - landed, 19.9f, 20.1f);
            Assert.True(motion.TryPoseAt(motion.Legs[3].Start + 20, out var leaving, out _));
            Assert.True(leaving.Z < SouthLanding.Z - 20f, $"{leaving}");
            Assert.False(motion.TryPoseAt(motion.End + 1, out _, out _));
        }

        [Fact]
        public void AtABerth_TheShipMovesSideways_BowHeldAtTheDockHeading()
        {
            // Purgonorgo: pushes off 10 yalms north, bow west the whole time, before it gets under way; pulls in the same way.
            Assert.True(ShipPaths.TryGet(17, 21, out var leaving));
            var off = leaving.Legs[0];
            Assert.Equal(ShipPathKind.Shift, off.Kind);
            for (double t = 0; t <= off.Seconds; t += 0.5)
            {
                Assert.True(leaving.TryPoseAt(t, out var position, out float heading));
                Assert.Equal(128, Wire(heading));
                Assert.InRange(position.X, -391.4f, -391.3f);
                Assert.InRange(position.Z, -364.21f, -354.19f);
            }
            Assert.True(leaving.TryPoseAt(off.Seconds * 0.25, out var early, out _));
            Assert.True(leaving.TryPoseAt(off.Seconds * 0.5, out var middle, out _));
            Assert.True(middle.Z - early.Z > early.Z - -364.2f, "eases out of rest");
            Assert.Equal(off.End, leaving.Legs[1].Start);

            Assert.True(ShipPaths.TryGet(17, 20, out var arriving));
            var pull = arriving.Legs[^1];
            Assert.Equal(ShipPathKind.Shift, pull.Kind);
            Assert.Equal(arriving.Legs[0].End, pull.Start);
            Assert.True(arriving.TryPoseAt(arriving.End + 100, out var docked, out float dockedHeading));
            Assert.True(Vector2.Distance(new(docked.X, docked.Z), new(-391.373f, -364.2f)) < 0.01f);
            Assert.Equal(128, Wire(dockedHeading));
        }

        [Fact]
        public void AnOutOfServicePass_PlaysOnTheClock_WhileTheServersAnimationHasTheBargeAway()
        {
            // LandSandBoat never sends 22 / 23 after it starts; the barge entity still holds the Central night departure (21),
            // long over. The passes play at their second of the Vana'diel day.
            double midnight = 3456.0 * 1000;
            var barge = new WorldEntity(0x01004154, 0x154, EntityType.Ship) { ShipNumber = 16, AnimationState = 21, TransportStartSeconds = (uint)(midnight - 3456 + 2864) };
            var south = new Vector3(246.377f, 0f, -529.793f);
            var north = new Vector3(-291.355f, 0f, 516.868f);
            Assert.True(ShipPaths.TryGetPose(barge, midnight + 1000, 0.0, out _, out _, out bool hidden));
            Assert.True(hidden);
            foreach (double start in new[] { 1265.0, 3377.0 })
            {
                Assert.True(ShipPaths.TryGetPose(barge, midnight + start + 40, 0.0, out var docked, out _, out hidden));
                Assert.False(hidden);
                Assert.True(Vector3.Distance(south, docked) < 0.01f, $"{docked}");
                Assert.True(ShipPaths.TryGetPose(barge, midnight + start + 84, 0.0, out _, out _, out hidden));
                Assert.True(hidden);
            }
            Assert.True(ShipPaths.TryGetPose(barge, midnight + 2285 + 40, 0.0, out var atNorth, out _, out hidden));
            Assert.False(hidden);
            Assert.True(Vector3.Distance(north, atNorth) < 0.01f, $"{atNorth}");
            Assert.True(ShipPaths.TryGetPose(barge, midnight + 2285 + 89, 0.0, out _, out _, out hidden));
            Assert.True(hidden);
            // The clock skew moves the schedule as it does the server's stamps.
            Assert.True(ShipPaths.TryGetPose(barge, midnight + 1265 + 40 + 100, 100.0, out var skewed, out _, out hidden));
            Assert.False(hidden);
            Assert.True(Vector3.Distance(south, skewed) < 0.01f);
            // A run the server does send keeps its own animation.
            var arriving = new WorldEntity(0x01004154, 0x154, EntityType.Ship) { ShipNumber = 16, AnimationState = 18, TransportStartSeconds = (uint)(midnight + 1351) };
            Assert.True(ShipPaths.TryGet(16, 18, out var boarding));
            Assert.True(boarding.TryPoseAt(10, out var expected, out _));
            Assert.True(ShipPaths.TryGetPose(arriving, midnight + 1361, 0.0, out var actual, out _, out hidden));
            Assert.False(hidden);
            Assert.Equal(expected, actual);
        }

        [Theory]
        [InlineData(16, 18, 31)]
        [InlineData(16, 20, 31)]
        [InlineData(16, 24, 40)]
        [InlineData(17, 18, 40)]
        [InlineData(17, 20, 51)]
        public void AnArrival_LiesAtTheBerth_BeforeTheGangwayOpens(uint ship, byte animation, float gangwayOpens)
        {
            // When LandSandBoat's arriving phase ends and it opens the door (data/zones/*/zone.yaml).
            Assert.True(ShipPaths.TryGet(ship, animation, out var motion));
            Assert.True(motion.End <= gangwayOpens - 1f, $"{ship}/{animation} berths at {motion.End:F1} s");
            Assert.True(Vector3.Distance(motion.Legs[^1].Points[^1], motion.Legs[^1].PoseAt(motion.Legs[^1].Seconds).Position) < 0.01f);
        }

        [Fact]
        public void APose_FollowsTheEntitysAnimationAndStamp()
        {
            var ship = new WorldEntity(0x01004180, 0x180, EntityType.Ship) { ShipNumber = 17, AnimationState = 19, TransportStartSeconds = 5000 };
            Assert.True(ShipPaths.TryGetPose(ship, 5000.0, 0.0, out var position, out _, out bool hidden));
            Assert.False(hidden);
            Assert.Equal(BibikiDock, position);
            Assert.True(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out var later, out _, out _));
            Assert.True(later.X < BibikiDock.X);
            // The clock skew delays the start as it does for elevators.
            Assert.True(ShipPaths.TryGetPose(ship, 5009.0, 9.0, out var skewed, out _, out _));
            Assert.Equal(BibikiDock, skewed);
            // Gone once it has left.
            Assert.True(ShipPaths.TryGetPose(ship, 5100.0, 0.0, out _, out _, out hidden));
            Assert.True(hidden);

            // Nothing known: drawn where the server puts it.
            ship.AnimationState = 26;
            Assert.False(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out _, out _, out _));
            ship.AnimationState = 19;
            ship.ShipNumber = 6;
            Assert.False(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out _, out _, out _));
            ship.ShipNumber = null;
            Assert.False(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out _, out _, out _));
        }

        [Fact]
        public void S2C_0x00E_Ship_CarriesItsStamp_AndShipZero()
        {
            byte[] payload = new byte[0x40];
            payload[0x2C] = (byte)EntitySubKind.Ship;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x30, 4), 0); // Port Bastok's airship
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x34, 4), 123456);
            var npc = new S2C_0x00E_CharNpc(payload);
            Assert.True(npc.TryGetShipNumber(out uint number));
            Assert.Equal(0u, number);
            Assert.True(npc.TryGetTransport(out string id, out uint stamp, out uint travel));
            Assert.Equal(string.Empty, id);
            Assert.Equal(123456u, stamp);
            Assert.Equal(0u, travel);

            // The barge: ship 16, whose id is not a FourCC.
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x30, 4), 16);
            Assert.True(new S2C_0x00E_CharNpc(payload).TryGetTransport(out _, out stamp, out _));
            Assert.Equal(123456u, stamp);
        }
    }
}

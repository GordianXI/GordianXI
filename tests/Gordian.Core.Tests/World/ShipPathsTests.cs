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
            Assert.True(ShipPaths.TryGet(17, 19, out var path));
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

            // Held at the ends.
            Assert.Equal(path.PoseAt(path.Seconds).Position, path.PoseAt(path.Seconds + 100).Position);
            Assert.Equal(start, path.PoseAt(-5).Position);
        }

        [Fact]
        public void AnArrival_SlowsToRestAtTheDock_BowWest()
        {
            Assert.True(ShipPaths.TryGet(17, 18, out var path));
            Assert.Equal(ShipPathKind.Arrival, path.Kind);
            var (end, heading) = path.PoseAt(path.Seconds);
            Assert.True(Vector3.Distance(BibikiDock, end) < 0.01f, $"{end}");
            Assert.InRange(Wire(heading), 126, 130);
            // Still at the dock long after: a docked ship keeps its arrival animation and stamp (LandSandBoat ship.cpp).
            Assert.True(Vector3.Distance(BibikiDock, path.PoseAt(path.Seconds + 300).Position) < 0.01f);

            // Slowing down: the last second covers less than a second halfway.
            float last = Vector3.Distance(path.PoseAt(path.Seconds - 1).Position, end);
            float middle = Vector3.Distance(path.PoseAt(path.Seconds / 2).Position, path.PoseAt(path.Seconds / 2 + 1).Position);
            Assert.True(last < middle, $"{last} vs {middle}");
        }

        [Fact]
        public void TheBarge_SlidesOffTheSouthLandingBowNorth_ThenRunsUpTheRiver()
        {
            Assert.True(ShipPaths.TryGet(16, 19, out var path));
            var (start, heading) = path.PoseAt(0);
            Assert.Equal(SouthLanding, start);
            Assert.InRange(Wire(heading), 190, 194);
            // Still bow north while it slides north-east off the pier (retail cutscene camera cj1a, 15.5 s).
            var (sliding, slidingHeading) = path.PoseAt(10);
            Assert.True(sliding.X > SouthLanding.X && sliding.Z > SouthLanding.Z);
            Assert.InRange(Wire(slidingHeading), 185, 199);
            var (late, _) = path.PoseAt(path.Seconds);
            Assert.True(late.Z > -450f, $"{late}");
        }

        [Fact]
        public void APose_FollowsTheEntitysAnimationAndStamp()
        {
            var ship = new WorldEntity(0x01004180, 0x180, EntityType.Ship) { ShipNumber = 17, AnimationState = 19, TransportStartSeconds = 5000 };
            Assert.True(ShipPaths.TryGetPose(ship, 5000.0, 0.0, out var position, out _));
            Assert.Equal(BibikiDock, position);
            Assert.True(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out var later, out _));
            Assert.True(later.X < BibikiDock.X);
            // The clock skew delays the start as it does for elevators.
            Assert.True(ShipPaths.TryGetPose(ship, 5009.0, 9.0, out var skewed, out _));
            Assert.Equal(BibikiDock, skewed);

            // No way known: drawn where the server puts it.
            ship.AnimationState = 22;
            Assert.False(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out _, out _));
            ship.AnimationState = 19;
            ship.ShipNumber = 6;
            Assert.False(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out _, out _));
            ship.ShipNumber = null;
            Assert.False(ShipPaths.TryGetPose(ship, 5009.0, 0.0, out _, out _));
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

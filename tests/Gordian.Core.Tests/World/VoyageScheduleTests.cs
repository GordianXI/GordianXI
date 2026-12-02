using System.Numerics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;

namespace Gordian.Core.Tests.World
{
    /// <summary>Ship zones' vessels, their voyages and the ships that call at dock zones (#403).</summary>
    public class VoyageScheduleTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private readonly ITestOutputHelper _output;

        public VoyageScheduleTests(ITestOutputHelper output) => _output = output;

        private static CameraRoute StraightRoute(string name, Vector3 from, Vector3 to) => new()
        {
            Name = name,
            Keys = new[]
            {
                new CameraKey(from, 350, Vector3.Lerp(from, to, 0.5f), 0, 0f),
                new CameraKey(Vector3.Lerp(from, to, 0.5f), 350, to, 0, 0.5f),
                new CameraKey(to, 350, to + (to - from), 0, 1f),
            }
        };

        private static Vector3 Internal(Vector3 display) => new(-display.X, -display.Y, display.Z);

        [Fact]
        public void SceneryTransform_PutsTheVesselsPlaceAtTheOrigin_BowAlongItsHeading()
        {
            // A route heading east (+X) from (100, 0, 50): halfway it is at (150, 0, 50).
            var route = StraightRoute("c000", new Vector3(100, 0, 50), new Vector3(200, 0, 50));
            var transform = VoyageSchedule.SceneryTransform(new VoyagePosition(route, 0.5f, false));

            // Scenery vertices are in display space; the vessel's place lands on the origin.
            var place = Vector3.Transform(Internal(new Vector3(150, 0, 50)), transform);
            Assert.True(place.Length() < 1e-3f, place.ToString());

            // A point 10 yalms further along the route lies 10 yalms off the bow (+Z, the same in both spaces).
            var ahead = Vector3.Transform(Internal(new Vector3(160, 0, 50)), transform);
            Assert.Equal(0f, ahead.X, 3);
            Assert.Equal(10f, ahead.Z, 3);

            // Run backwards, the same place has the route's start ahead of the bow.
            var back = VoyageSchedule.SceneryTransform(new VoyagePosition(route, 0.5f, true));
            var start = Vector3.Transform(Internal(new Vector3(140, 0, 50)), back);
            Assert.Equal(10f, start.Z, 3);
        }

        [Fact]
        public void PhanauetChannel_LegsFollowTheTimetable()
        {
            var zone = new ZoneGeometry { ZoneId = 1, Vessel = new ZoneVessel() };
            foreach (string name in new[] { "c000", "c001", "c002", "c003" })
            {
                zone.Vessel.Routes.Add(StraightRoute(name, Vector3.Zero, new Vector3(100, 0, 0)));
            }

            // Retail's South -> North run: ShipStart 1497 s into the day, 808 s long.
            double day = 3456 * 1000.0;
            Assert.True(VoyageSchedule.TryGetPosition(zone, day + 1497 + 404, out var mid));
            Assert.Equal("c002", mid.Route.Name);
            Assert.Equal(0.5f, mid.Progress, 3);
            Assert.False(mid.Reversed);

            // South -> Central runs c001 forwards, both Central -> South rides c000 backwards.
            Assert.True(VoyageSchedule.TryGetPosition(zone, day + 400, out var emfea));
            Assert.Equal("c001", emfea.Route.Name);
            Assert.False(emfea.Reversed);
            Assert.True(VoyageSchedule.TryGetPosition(zone, day + 800, out var south));
            Assert.Equal("c000", south.Route.Name);
            Assert.True(south.Reversed);
            Assert.True(VoyageSchedule.TryGetPosition(zone, day + 3000, out var night));
            Assert.Equal("c000", night.Route.Name);
            Assert.True(night.Reversed);

            // Between legs the vessel waits at the end of the leg that landed last (North -> Central lands at 2774 s).
            Assert.True(VoyageSchedule.TryGetPosition(zone, day + 2800, out var docked));
            Assert.Equal("c003", docked.Route.Name);
            Assert.Equal(1f, docked.Progress);

            // The Manaclipper's last leg runs past the end of its day.
            var clipper = new ZoneGeometry { ZoneId = 3, Vessel = new ZoneVessel() };
            foreach (string name in new[] { "c000", "c001", "c002", "c003" })
            {
                clipper.Vessel.Routes.Add(StraightRoute(name, Vector3.Zero, new Vector3(100, 0, 0)));
            }
            Assert.True(VoyageSchedule.TryGetPosition(clipper, 3456 * 7.0 + 10, out var wrapped));
            Assert.Equal("c003", wrapped.Route.Name);
            Assert.InRange(wrapped.Progress, 0.9f, 1f);

            // The morning tour (Dhalmel Rock) plays c000, the afternoon tour (Maliyakaleya Reef) c001.
            Assert.True(VoyageSchedule.TryGetPosition(clipper, 3456 * 7.0 + 400, out var morning));
            Assert.Equal("c000", morning.Route.Name);
            Assert.True(VoyageSchedule.TryGetPosition(clipper, 3456 * 7.0 + 2100, out var afternoon));
            Assert.Equal("c001", afternoon.Route.Name);
            Assert.False(afternoon.Reversed);
        }

        [Fact]
        public void ARunTheServerSends_WinsOverTheTimetable()
        {
            var zone = new ZoneGeometry { ZoneId = 1, Vessel = new ZoneVessel() };
            foreach (string name in new[] { "c000", "c001", "c002", "c003" })
            {
                zone.Vessel.Routes.Add(StraightRoute(name, Vector3.Zero, new Vector3(100, 0, 0)));
            }

            // Mid-way through the timetable's South -> North, a server says otherwise.
            double start = 3456 * 1000.0 + 1500;
            var run = new VoyageRun(3, true, start, 200);
            Assert.True(VoyageSchedule.TryGetPosition(zone, start + 50, out var sent, run));
            Assert.Equal("c003", sent.Route.Name);
            Assert.True(sent.Reversed);
            Assert.Equal(0.25f, sent.Progress, 3);

            // Joining late lands part-way; the vessel holds at the ends of the run.
            Assert.True(VoyageSchedule.TryGetPosition(zone, start - 10, out var early, run));
            Assert.Equal(0f, early.Progress);
            Assert.True(VoyageSchedule.TryGetPosition(zone, start + 500, out var late, run));
            Assert.Equal(1f, late.Progress);

            // A voyage zone with no timetable moves when a server sends it a run, and holds halfway when none does.
            var airship = new ZoneGeometry { ZoneId = 223, Vessel = new ZoneVessel() };
            airship.Vessel.Routes.Add(StraightRoute("c000", Vector3.Zero, new Vector3(100, 0, 0)));
            Assert.True(VoyageSchedule.TryGetPosition(airship, 1000, out var held));
            Assert.Equal(0.5f, held.Progress);
            Assert.True(VoyageSchedule.TryGetPosition(airship, 1000, out var moving, new VoyageRun(0, false, 900, 400)));
            Assert.Equal(0.25f, moving.Progress, 3);
        }

        [Fact]
        public void TheVesselMovesAtConstantSpeedAlongItsPath()
        {
            // The second stretch is nine times the first, in the same key time.
            var route = new CameraRoute
            {
                Name = "c000",
                Keys = new[]
                {
                    new CameraKey(Vector3.Zero, 0, Vector3.UnitZ, 0, 0f),
                    new CameraKey(new Vector3(10, 0, 0), 0, new Vector3(10, 0, 1), 0, 0.5f),
                    new CameraKey(new Vector3(100, 0, 0), 0, new Vector3(100, 0, 1), 0, 1f),
                },
            };
            float length = 0;
            var last = route.Evaluate(0).Eye;
            for (int i = 1; i <= 1000; i++) { var eye = route.Evaluate(i / 1000f).Eye; length += (eye - last).Length(); last = eye; }

            foreach (float fraction in new[] { 0.25f, 0.5f, 0.75f })
            {
                float walked = 0;
                var previous = route.Evaluate(0).Eye;
                float progress = route.ProgressAtDistance(fraction);
                for (int i = 1; i <= 1000; i++) { var eye = route.Evaluate(progress * i / 1000f).Eye; walked += (eye - previous).Length(); previous = eye; }
                Assert.InRange(walked / length, fraction - 0.005f, fraction + 0.005f);
            }
            Assert.Equal(0f, route.ProgressAtDistance(0f));
            Assert.Equal(1f, route.ProgressAtDistance(1f));
        }

        [Fact]
        public void ZonesWithoutAVoyage_KeepTheirScenery()
        {
            Assert.True(VoyageSchedule.GetSceneryTransform(new ZoneGeometry { ZoneId = 230 }, 1000).IsIdentity);
            var dock = new ZoneGeometry { ZoneId = 104, Vessel = new ZoneVessel() };
            Assert.False(dock.Vessel.IsVoyage);
            Assert.True(VoyageSchedule.GetSceneryTransform(dock, 1000).IsIdentity);
        }

        [Fact]
        public void S2C_0x00E_CharNpc_ShipCarriesItsShipNumber()
        {
            byte[] payload = new byte[0x40];
            payload[0x2C] = (byte)EntitySubKind.Ship;
            payload[0x30] = 16;
            var npc = new S2C_0x00E_CharNpc(payload);
            Assert.True(npc.TryGetShipNumber(out uint ship));
            Assert.Equal(16u, ship);
            Assert.True(ShipModels.TryGetVesselZone(ship, out int zone));
            Assert.Equal(1, zone);
            Assert.True(ShipModels.TryGetVesselZone(17, out zone));
            Assert.Equal(3, zone);

            payload[0x2C] = (byte)EntitySubKind.Door;
            Assert.False(new S2C_0x00E_CharNpc(payload).TryGetShipNumber(out _));
        }

        [Theory]
        [InlineData(1, 4)]   // Phanauet Channel: the barge
        [InlineData(3, 4)]   // Manaclipper
        [InlineData(220, 1)] // Ship bound for Selbina
        public void ShipZones_LoadTheirVessel_AndWalkItsDeck(int zoneId, int routes)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            Assert.True(rm.TryLoadZone(zoneId, out var zone, out _));
            var vessel = zone!.Vessel;
            Assert.NotNull(vessel);
            Assert.True(vessel!.MeshGroups.Count > 0);
            Assert.Equal(routes, vessel.Routes.Count);
            Assert.True(vessel.IsVoyage);
            Assert.NotNull(vessel.Collision);
            Assert.Same(vessel.Collision, zone.Collision);

            // The deck is under the passengers' spawn (Phanauet Channel: (0, -2, -1), LandSandBoat Zone.lua).
            if (zoneId == 1)
            {
                Assert.True(vessel.Collision!.TryGetGround(new Vector3(0.15f, -2f, -1f), 2f, 2f, out var deck), "no deck under the spawn");
                _output.WriteLine($"barge deck at {deck.Height:F3}");
                Assert.InRange(deck.Height, -2.5f, -1.5f);
            }

            // The headless loader takes the same ZoneDef.
            var headless = new ResourceManager(GameDirectory);
            headless.InitializeFileTable();
            Assert.Equal(vessel.Collision!.TriangleCount, headless.TryLoadZoneCollision(zoneId)!.TriangleCount);
        }

        [Fact]
        public void VoyageZones_KeepTheirVesselsEffectsAndDoorsOnBoard()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            // The Manaclipper's wake (s_pa/effe/nami) is authored at the vessel's origin; the rocks' surf is not.
            Assert.True(rm.TryLoadZone(3, out var clipper, out _));
            Assert.Contains(clipper!.EffectLayers, l => l.Name == "ykf1" && l.OnVessel);
            Assert.Contains(clipper.EffectLayers, l => l.Name == "skb1" && !l.OnVessel);
            // Phanauet Channel's river surface is the barge's own layer (cors, texture rinkawa, about 310 x 360 yalms around
            // it): without it the channel draws as a dark bed (#424).
            Assert.True(rm.TryLoadZone(1, out var channel, out _));
            var river = Assert.Single(channel!.EffectLayers, l => l.DatId == "cors");
            Assert.True(river.OnVessel);
            Assert.Contains("rinkawa", river.TextureName);
            Assert.True(river.Scale.X * 23f > 250f && river.Scale.Z * 23f > 250f, river.Scale.ToString());
            // The Selbina ship's cabin doors swing with their door entities.
            Assert.True(rm.TryLoadZone(220, out var ship, out _));
            foreach (string id in new[] { "_640", "_641", "_642", "_643" })
            {
                Assert.True(ship!.Vessel!.DoorLeaves.ContainsKey(id), id);
                Assert.True(ship.DoorLeaves.ContainsKey(id), id);
            }
            // Its surface overlays carry a small positive z offset that keeps them under the sea (#430); the wakes pull forward.
            Assert.Equal(5f, Assert.Single(ship!.EffectLayers, l => l.DatId == "lowc").DepthOffset);
            Assert.Equal(10f, Assert.Single(ship.EffectLayers, l => l.DatId == "1low").DepthOffset);
            Assert.All(ship.EffectLayers.Where(l => l.GeneratorId is "awa1" or "awa2" or "awa3" or "vstr"), l => Assert.True(l.DepthOffset < 0, l.GeneratorId));
        }

        [Fact]
        public void DockZones_HaveNoVesselOfTheirOwn()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            foreach (int zoneId in new[] { 2, 4 })
            {
                Assert.True(rm.TryLoadZone(zoneId, out var zone, out _));
                Assert.Null(zone!.Vessel);
            }
        }
    }
}

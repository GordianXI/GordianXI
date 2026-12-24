using System.Numerics;
using Gordian.Core.Diagnostics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.World;
using Gordian.Core.World.Collision;

namespace Gordian.Engine.Tests.World.Collision
{
    public class MovingPlatformTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private readonly ITestOutputHelper _output;

        public MovingPlatformTests(ITestOutputHelper output) => _output = output;

        [Fact]
        public void Metalworks_LiftsSpanTheirShafts_FromBothLoaders()
        {
            RetailData.SkipIfMissing();

            // Collision-only (headless sessions) first, then the full load, which shares the cached collision.
            var collisionOnly = new ResourceManager(GameDirectory);
            collisionOnly.InitializeFileTable();
            var headless = collisionOnly.TryLoadZoneCollision(237);
            var full = new ResourceManager(GameDirectory);
            full.InitializeFileTable();
            Assert.True(full.TryLoadZone(237, out var zone, out _));

            foreach (var platforms in new[] { headless!.MovingPlatforms, zone!.Collision!.MovingPlatforms })
            {
                Assert.Equal(2, platforms.Count);
                foreach (var p in platforms) _output.WriteLine($"{p.Id}: {p.Min}..{p.Max} authored={p.AuthoredHeight} upper={p.UpperHeight} lower={p.LowerHeight} record={p.FromRecord}");

                // Windower capture: the @6l0 lift carries riders between 1.962 and -9.983, the record's two stops
                // (3856 / 798 on Y -13.1). Both shafts share the stops and run antiphase.
                var lift = platforms.Single(p => p.Id == "@6l0");
                Assert.True(lift.FromRecord);
                Assert.Equal(1.962f, lift.LowerHeight, 3);
                Assert.Equal(-9.983f, lift.UpperHeight, 3);
                Assert.Equal(8.0f, lift.MoveSeconds, 3);
                Assert.True(lift.Contains(-56.3f, -12.1f));
                var other = platforms.Single(p => p.Id == "@6l1");
                Assert.True(other.Contains(-56.0f, 12.0f));
                Assert.Equal((lift.UpperHeight, lift.LowerHeight), (other.UpperHeight, other.LowerHeight));
            }

            // Its parts are drawn separately from the static scenery.
            Assert.True(zone.MovingPlatformGroups.ContainsKey("@6l0"));
            Assert.DoesNotContain(zone.MeshGroups, g => g.Name.StartsWith("liftall", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Every zone with <c>@</c> records (a scan of all zone DATs, #66): each car takes both stops from its record,
        /// from both loaders. Expected stops are s16 / 256 + record Y; the landings beside each shaft (collision floors)
        /// sit within 0.25 yalms of them.
        /// </summary>
        [Theory]
        [InlineData(141, "@3x0", -52.186f, -28.007f, 400)] // Fort Ghelsba (lever lift)
        [InlineData(143, "@3z0", -32.117f, 1.028f, 480)]   // Palborough Mines (lever lift)
        [InlineData(149, "@450", -9.168f, -1.969f, 200)]   // Davoi (lever lift; the car is authored at -8.19, between its stops)
        [InlineData(9, "@090", -0.334f, 32.147f, 480)]     // Pso'Xja (11 lifts)
        [InlineData(9, "@093", -0.348f, 48.141f, 720)]
        [InlineData(9, "@097", -0.066f, 15.898f, 480)]     // a lift room the landing heuristic sent to 48.0
        public void ZoneLifts_TakeTheirStopsFromTheRecord(int zoneId, string id, float upper, float lower, int moveFrames)
        {
            RetailData.SkipIfMissing();

            var collisionOnly = new ResourceManager(GameDirectory);
            collisionOnly.InitializeFileTable();
            var headless = collisionOnly.TryLoadZoneCollision(zoneId)!;
            var full = new ResourceManager(GameDirectory);
            full.InitializeFileTable();
            Assert.True(full.TryLoadZone(zoneId, out var zone, out _));

            foreach (var platforms in new[] { headless.MovingPlatforms, zone!.Collision!.MovingPlatforms })
            {
                Assert.All(platforms, p => Assert.True(p.FromRecord, $"{p.Id} fell back to the landing heuristic"));
                var lift = platforms.Single(p => p.Id == id);
                _output.WriteLine($"{zoneId} {lift.Id}: authored={lift.AuthoredHeight:F3} upper={lift.UpperHeight:F3} lower={lift.LowerHeight:F3} rest={lift.RestHeight:F3}");
                Assert.Equal(upper, lift.UpperHeight, 2);
                Assert.Equal(lower, lift.LowerHeight, 2);
                Assert.Equal(moveFrames / 60.0f, lift.MoveSeconds, 3); // mv01 / mv10's op 0x1D (#1241)
            }
            if (zoneId == 9) Assert.Equal(11, headless.MovingPlatforms.Count);
        }

        [Fact]
        public void Create_TakesTheStopsFromTheLiftRecord_ElseTheLandings()
        {
            var empty = new ZoneCollisionMesh(Array.Empty<CollisionTriangle>());
            var min = new Vector2(-59, -15);
            var max = new Vector2(-53, -9);
            var record = new ZoneInteraction("@6l0", new Vector3(-56f, -13.1f, -12f), 0f, new Vector3(5.15f, 31.475f, 5.15f), 3856, 798);
            Assert.True(record.TryGetLiftFloors(out float floor0, out float floor1));
            Assert.Equal(1.9625f, floor0, 3);
            Assert.Equal(-9.983f, floor1, 3);

            var lift = MovingPlatforms.Create("@6l0", min, max, -9.98f, empty, record)!;
            Assert.True(lift.FromRecord);
            Assert.Equal(-9.983f, lift.UpperHeight, 3);
            Assert.Equal(1.9625f, lift.LowerHeight, 3);

            // No record, a record with no travel, or a record that is not a lift: the landing heuristic (here no landings).
            Assert.Null(MovingPlatforms.Create("@6l0", min, max, -9.98f, empty));
            Assert.Null(MovingPlatforms.Create("@6l0", min, max, -9.98f, empty, record with { LiftFloor0 = 798 }));
            Assert.Null(MovingPlatforms.Create("@6l0", min, max, -9.98f, empty, record with { Id = "_6l0" }));
            Assert.False((record with { Center = new Vector3(0, float.NaN, 0) }).TryGetLiftFloors(out _, out _));
        }

        [Fact]
        public void RestHeight_IsTheStopNearestTheAuthoredCar()
        {
            // Davoi's car is authored at -8.19, a yalm below its upper stop: with no elevator entity it rests at the stop.
            var davoi = new MovingPlatform("@450", new Vector2(20.9f, -149.5f), new Vector2(27.8f, -142.9f), -8.19f, -9.17f, -1.97f, FromRecord: true);
            Assert.Equal(-9.17f, davoi.RestHeight);
            Assert.Equal(-9.17f, MovingPlatforms.HeightAt(davoi, null, 0.0));
            Assert.Equal(-1.97f, (davoi with { AuthoredHeight = -2.5f }).RestHeight);
            Assert.Equal(-9.17f + 8.19f, new PlatformHeight(davoi, davoi.RestHeight).Offset, 3); // the parts move to the stop
        }

        /// <summary>Until the elevator's first update the car waits at the stop the server's zone-in height stands on (#1629).</summary>
        [Theory]
        [InlineData(179f, -32.12f, -32.117f)] // on the car at the top
        [InlineData(179f, 1.03f, 1.028f)]     // at the bottom
        [InlineData(179f, -34.0f, -32.117f)]  // a landing box's centre, above the top stop
        [InlineData(179f, -31.4f, 1.028f)]    // more than a step below the top: the car can't be up there
        [InlineData(185f, -32.12f, 1.028f)]   // beside the shaft: the authored stop
        public void RestHeightFor_IsTheStopUnderTheArrival(float x, float feet, float expected)
        {
            var palborough = RecordLift("@3z0", new Vector2(176, 59.4f), new Vector2(182, 65), 0.85f, 1.028f, -32.117f);
            var arrival = new Vector3(x, feet, 62f);
            Assert.Equal(expected, palborough.RestHeightFor(arrival), 3);
            Assert.Equal(expected, MovingPlatforms.HeightAt(palborough, null, 1000.0, 0.0, arrival), 3);
        }

        /// <summary>
        /// Logging in on a lift stands the player on it at the server's height; the elevator's first update then takes both to
        /// wherever the car is, as on retail, also when it comes behind the loading screen (#1629).
        /// </summary>
        [Theory]
        [InlineData(-10.0f, -10.0f, MovingPlatforms.AnimationUp, -10.0f, false)]
        [InlineData(2.0f, -10.0f, MovingPlatforms.AnimationDown, 2.0f, false)]
        [InlineData(-10.0f, 2.0f, MovingPlatforms.AnimationUp, -10.0f, false)]
        [InlineData(2.0f, 2.0f, MovingPlatforms.AnimationDown, 2.0f, false)]
        [InlineData(-10.0f, 2.0f, MovingPlatforms.AnimationDown, 2.0f, false)] // the car is at the other stop
        [InlineData(2.0f, 2.0f, MovingPlatforms.AnimationUp, -10.0f, false)]
        [InlineData(-10.0f, 2.0f, MovingPlatforms.AnimationDown, 2.0f, true)]
        [InlineData(2.0f, 2.0f, MovingPlatforms.AnimationUp, -10.0f, true)]
        public void ZoneIn_OnALift_StaysOnIt(float feet, float authored, byte animation, float car, bool held)
        {
            var (world, elevator) = LiftWorld(feet);
            world.Collision!.MovingPlatforms = new[] { Lift with { AuthoredHeight = authored } };
            elevator.IsSpawned = false; // not sent yet
            elevator.AnimationState = animation;
            elevator.TransportStartSeconds = 900;
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var me = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(-56, feet, -12), IsSpawned = true };
            world.UpsertEntity(me);
            var controller = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                Gordian.Engine.Input.InputProfile.CreateCompact(), world, player) { PlatformClock = () => 1000.0, InputBlocked = held };
            player.RequestGroundSettle();

            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.Equal(feet, me.Position.Y, 3);
            Assert.Equal("@6l0", controller.RidingPlatformId);

            elevator.IsSpawned = true;
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            controller.InputBlocked = false;
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.Equal(car, me.Position.Y, 3);
            Assert.Equal("@6l0", controller.RidingPlatformId);
        }

        /// <summary>A first update that finds the car on its way takes the player to it, and the ride goes on to the stop (#1629).</summary>
        [Fact]
        public void ZoneIn_OnALiftOnItsWay_RidesItToTheStop()
        {
            var (world, elevator) = LiftWorld(2.0f);
            elevator.IsSpawned = false;
            elevator.TransportStartSeconds = 1000;
            var rider = new Rider(world, 2.0f, 1003.0);
            rider.Settle();
            for (int tick = 0; tick < 60; tick++) rider.Tick();
            Assert.Equal(2.0f, rider.Entity.Position.Y, 3);

            elevator.IsSpawned = true;
            rider.Tick();
            Assert.InRange(rider.Entity.Position.Y, -4.5f, -3.5f); // 4 s into the 8 s climb
            Assert.Equal(rider.CarHeight, rider.Entity.Position.Y, 3);

            for (int tick = 0; tick < 300; tick++) rider.Tick();
            Assert.Equal(-10.0f, rider.Entity.Position.Y, 3);
        }

        /// <summary>
        /// An elevator that came before the zone's collision: a zone-in goes to its car, but an event's end leaves the player at
        /// the stop the event put it at (#1629).
        /// </summary>
        [Theory]
        [InlineData(2.0f, false, -10.0f)]
        [InlineData(-10.0f, false, -10.0f)]
        [InlineData(2.0f, true, 2.0f)]
        public void ZoneIn_OnALiftAlreadyPlaced_GoesToItsCar(float feet, bool afterEvent, float expected)
        {
            var (world, elevator) = LiftWorld(2.0f);
            elevator.TransportStartSeconds = 900; // long arrived at the top
            var rider = new Rider(world, feet, 1000.0);
            if (afterEvent) world.ArrivalPosition = Vector3.Zero;
            rider.Settle();
            rider.Tick();
            Assert.Equal(expected, rider.Entity.Position.Y, 3);
        }

        private static MovingPlatform RecordLift(string id, Vector2 min, Vector2 max, float authored, float floor0, float floor1) =>
            new(id, min, max, authored, MathF.Min(floor0, floor1), MathF.Max(floor0, floor1), FromRecord: true, Floor0: floor0, Floor1: floor1);

        private static WorldEntity ElevatorEntity(uint id, string fourCc, Vector3 position, byte animation, double legStart) =>
            new(id, (ushort)id, EntityType.Elevator)
            {
                TransportId = fourCc,
                Position = position,
                AnimationState = animation,
                TransportStartSeconds = (uint)legStart,
                TransportTravelSeconds = 8,
                IsSpawned = true,
            };

        [Fact]
        public void LeverLift_Animation11GoesToFloor1_TheTop()
        {
            // Palborough Mines @3z0: floor 0 = 1.028 (bottom), floor 1 = -32.117 (top, internal -Y up). LSB spawns it with
            // animation 11 and, its lever lifts being "reversed", at the top; Davoi's (-1.969 / -9.168) likewise.
            var palborough = RecordLift("@3z0", new Vector2(176, 59.4f), new Vector2(182, 65), 0.85f, 1.028f, -32.117f);
            var arrived = ElevatorEntity(1, "@3z0", new Vector3(179.03f, -19.22f, 62.61f), MovingPlatforms.AnimationDown, 0);
            Assert.Equal(-32.117f, MovingPlatforms.HeightAt(palborough, arrived, 1000.0), 3);
            arrived.AnimationState = MovingPlatforms.AnimationUp; // LSB's "up" on a reversed lift: it descends
            Assert.Equal(1.028f, MovingPlatforms.HeightAt(palborough, arrived, 1000.0), 3);

            var davoi = RecordLift("@450", new Vector2(20.9f, -149.5f), new Vector2(27.8f, -142.9f), -8.19f, -1.969f, -9.168f);
            Assert.Equal(-9.168f, MovingPlatforms.HeightAt(davoi, ElevatorEntity(2, "@450", new Vector3(24.3f, -8.7f, -146.2f), MovingPlatforms.AnimationDown, 0), 1000.0), 3);
        }

        [Fact]
        public void Metalworks_PairedByFourCc_PlaysAsBefore()
        {
            // Both shafts share the stops (floor 0 = 1.962 bottom, floor 1 = -9.983 top); LSB puts entity "@6l0" in the
            // north shaft (z +12, car @6l1) and "@6l1" in the south one (z -12, car @6l0), always on opposite legs.
            var south = RecordLift("@6l0", new Vector2(-59, -15), new Vector2(-53, -9), -9.98f, 1.962f, -9.983f);
            var north = RecordLift("@6l1", new Vector2(-59, 9), new Vector2(-53, 15), 1.97f, 1.962f, -9.983f);
            var world = new WorldState { Collision = new ZoneCollisionMesh(Array.Empty<CollisionTriangle>()) { MovingPlatforms = new[] { south, north } } };
            world.UpsertEntity(ElevatorEntity(0x01000001, "@6l0", new Vector3(-56.0f, -13.1f, 12.0f), MovingPlatforms.AnimationUp, 1000));
            world.UpsertEntity(ElevatorEntity(0x01000002, "@6l1", new Vector3(-56.0f, -13.1f, -12.0f), MovingPlatforms.AnimationDown, 1000));

            // Before: the entity's own shaft went up on 10 (north up, south down). Now: car @6l0 (south) goes to floor 0
            // on 10 and car @6l1 (north) to floor 1 on 11: the same heights.
            var done = MovingPlatforms.Evaluate(world.Collision, world, 1010.0);
            Assert.Equal(1.962f, done.Single(h => h.Platform.Id == "@6l0").Height, 3);
            Assert.Equal(-9.983f, done.Single(h => h.Platform.Id == "@6l1").Height, 3);
            var half = MovingPlatforms.Evaluate(world.Collision, world, 1004.0);
            Assert.Equal(half[0].Height, half[1].Height, 2); // crossing in the middle
        }

        [Fact]
        public void EventPose_OnALift_StandsOnTheLift_NotTheShaftFloor()
        {
            // The lever question while riding Palborough Mines' lift at its bottom stop: the event places the rider on the
            // floor under its event position, which was the pit far below the car (#66, also before #66).
            var pit = new ZoneCollisionMesh(new[]
            {
                new CollisionTriangle(new Vector3(170, 5.0f, 50), new Vector3(190, 5.0f, 50), new Vector3(170, 5.0f, 70), -Vector3.UnitY, false, default, false),
                new CollisionTriangle(new Vector3(190, 5.0f, 50), new Vector3(190, 5.0f, 70), new Vector3(170, 5.0f, 70), -Vector3.UnitY, false, default, false),
            });
            var lift = RecordLift("@3z0", new Vector2(176, 59.4f), new Vector2(182, 65), 0.85f, 1.028f, -32.117f);
            var heights = new[] { new PlatformHeight(lift, 1.028f) };
            var rider = new Vector3(179.6f, 1.028f, 63.6f);

            Assert.Equal(5.0f, EntityGrounding.GetEventDisplayHeight(rider, pit), 3);           // without platforms: the pit
            Assert.Equal(1.028f, EntityGrounding.GetEventDisplayHeight(rider, pit, heights), 3); // on the car
            Assert.Equal(5.0f, EntityGrounding.GetEventDisplayHeight(rider with { X = 185f }, pit, heights), 3); // off the car

            // A rider stays on the car it is riding while the car moves away from the event position's height.
            var moved = new[] { new PlatformHeight(lift, -10.0f) };
            Assert.Equal(-10.0f, EntityGrounding.GetEventDisplayHeight(rider, pit, moved, "@3z0"), 3);
        }

        private static readonly MovingPlatform Lift = new("@6l0",new Vector2(-59, -15), new Vector2(-53, -9), -10.0f, -10.0f, 2.0f);

        [Fact]
        public void HeightAt_FollowsTheElevatorLegAtConstantSpeed()
        {
            var elevator = new WorldEntity(1, 1, EntityType.Elevator)
            {
                TransportId = "@6l0",
                TransportStartSeconds = 1000,
                TransportTravelSeconds = 8,
                AnimationState = MovingPlatforms.AnimationUp,
            };

            // No routines: the server's 8 seconds, at an even speed.
            Assert.Equal(2.0f, MovingPlatforms.HeightAt(Lift, elevator, 990.0), 3);                     // before the leg
            Assert.Equal(2.0f - 4.5f, MovingPlatforms.HeightAt(Lift, elevator, 1003.0), 2);             // 3 s in
            Assert.Equal(-10.0f, MovingPlatforms.HeightAt(Lift, elevator, 1008.0), 3);                  // arrived at 8 s

            elevator.AnimationState = MovingPlatforms.AnimationDown;
            Assert.Equal(-10.0f + 3.0f, MovingPlatforms.HeightAt(Lift, elevator, 1002.0), 2);
            Assert.Equal(-10.0f, MovingPlatforms.HeightAt(Lift, null, 1002.0), 3); // no elevator: authored pose

            // The car's own routine sets the time where there is one: Davoi's 200 frames, not the server's 4 seconds (#1241).
            elevator.TransportTravelSeconds = 4;
            var davoi = Lift with { MoveSeconds = 200 / 60.0f };
            Assert.Equal(-4.0f, MovingPlatforms.HeightAt(davoi, elevator, 1000.0 + (100 / 60.0)), 3);
            Assert.Equal(2.0f, MovingPlatforms.HeightAt(davoi, elevator, 1000.0 + (200 / 60.0)), 3);
        }

        [Fact]
        public void PlatformUnderTheFeet_WinsOverTheShaftFloor()
        {
            var platforms = new[] { new PlatformHeight(Lift, -6.0f) };
            var shaftFloor = new GroundHit(2.0f, new Vector3(0, -1, 0), CollisionTerrain.Stone, 0);

            var ground = shaftFloor;
            Assert.True(MovingPlatforms.TryOverride(platforms, new Vector3(-56, -6.2f, -12), 0.5f, 60f, true, ref ground));
            Assert.Equal(-6.0f, ground.Height, 3);

            ground = shaftFloor; // outside the footprint, or too far above the feet: the static floor stands
            Assert.False(MovingPlatforms.TryOverride(platforms, new Vector3(-50, -6.2f, -12), 0.5f, 60f, true, ref ground));
            Assert.False(MovingPlatforms.TryOverride(platforms, new Vector3(-56, 2.0f, -12), 0.5f, 60f, true, ref ground));
        }

        private static readonly Vector3 FloorUp = new(0.0f, -1.0f, 0.0f);

        private static IEnumerable<CollisionTriangle> Floor(float x0, float z0, float x1, float z1, float y)
        {
            yield return new CollisionTriangle(new(x0, y, z0), new(x1, y, z0), new(x1, y, z1), FloorUp, false, CollisionTerrain.Stone, false);
            yield return new CollisionTriangle(new(x0, y, z0), new(x1, y, z1), new(x0, y, z1), FloorUp, false, CollisionTerrain.Stone, false);
        }

        /// <summary>
        /// A shaft floor at y = 2 under the lift (x -59..-53, z -15..-9) and a floor around it, with the @6l0 lift
        /// travelling 2 -> -10 and its elevator entity currently at <paramref name="height"/> on an upward leg.
        /// </summary>
        internal static (WorldState World, WorldEntity Elevator) LiftWorld(float height)
        {
            var mesh = new ZoneCollisionMesh(Floor(-80, -40, 0, 20, 2.0f).ToList());
            mesh.MovingPlatforms = new[] { Lift with { AuthoredHeight = -10.0f, UpperHeight = -10.0f, LowerHeight = 2.0f } };
            var world = new WorldState { Collision = mesh };
            var elevator = new WorldEntity(0x999, 999, EntityType.Elevator)
            {
                TransportId = "@6l0",
                TransportTravelSeconds = 8,
                AnimationState = MovingPlatforms.AnimationUp,
                IsSpawned = true,
            };
            SetLeg(elevator, height);
            world.UpsertEntity(elevator);
            return (world, elevator);
        }

        /// <summary>
        /// Starts the elevator's upward leg so the platform is at <paramref name="height"/> now.
        /// </summary>
        private static void SetLeg(WorldEntity elevator, float height)
        {
            double now = VanaTime.GetEarthSecondsSinceEpoch(DateTime.UtcNow);
            double progress = (2.0 - height) / 12.0; // 2 -> -10 over the leg
            elevator.TransportStartSeconds = (uint)Math.Round(now - (progress * 8.0));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)] // resting with /heal: rooted, but the floor still carries it (#1448)
        public void Locomotion_StandingOnTheLiftRidesItUp(bool resting)
        {
            var (world, elevator) = LiftWorld(2.0f);
            var player = new LocalPlayerState { ServerId = 0x1001 };
            if (resting)
            {
                var status = new byte[0x60];
                status[44] = Gordian.Core.Animation.RestPosture.StatusHealing;
                player.UpdateFromCharStatus(new Gordian.Core.Network.Packets.S2C_0x037_CharStatus(status));
            }
            var localEnt = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(-56, 2.0f, -12), IsSpawned = true };
            world.UpsertEntity(localEnt);
            var controller = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                Gordian.Engine.Input.InputProfile.CreateCompact(), world, player);

            // Play the 8-second leg at 60 ticks per second from a fixed start, standing still the whole time.
            elevator.TransportStartSeconds = 1000;
            double clock = 999.0;
            controller.PlatformClock = () => clock;
            for (int tick = 0; tick < 600; tick++)
            {
                clock += 1.0 / 60.0;
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
                if (tick == 240) Assert.InRange(localEnt.Position.Y, -2.7f, -2.4f); // 3 s into the climb
            }
            Assert.Equal(-10.0f, localEnt.Position.Y, 2);
        }

        /// <summary>A player standing at <paramref name="feet"/> on the lift of <see cref="LiftWorld"/>, its tick and its clock.</summary>
        internal sealed class Rider
        {
            private readonly Gordian.Engine.Input.PlayerLocomotionController _controller;

            public Rider(WorldState world, float feet, double clock)
            {
                World = world;
                Clock = clock;
                var player = new LocalPlayerState { ServerId = 0x1001 };
                Entity = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(-56, feet, -12), IsSpawned = true };
                world.UpsertEntity(Entity);
                _controller = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                    Gordian.Engine.Input.InputProfile.CreateCompact(), world, player) { PlatformClock = () => Clock };
            }

            public WorldState World { get; }
            public PlayerEntity Entity { get; }
            public double Clock { get; set; }
            public string Riding => _controller.RidingPlatformId;
            public float CarHeight => MovingPlatforms.Evaluate(World.Collision, World, Clock).Single(p => !p.Platform.IsDoor).Height;

            /// <summary>Stands the player on the floor as a zone-in does.</summary>
            public void Settle() => _controller.SettleOnGround(Entity);

            /// <summary>One tick <paramref name="seconds"/> after the last; the App hands the controller at most 100 ms of it.</summary>
            public void Tick(double seconds = 1.0 / 60.0)
            {
                Clock += seconds;
                _controller.Update(TimeSpan.FromSeconds(Math.Min(seconds, 0.1)));
            }
        }

        /// <summary>A tick long enough for the car to move past a step keeps its rider on it, up and down (#1625).</summary>
        [Theory]
        [InlineData(MovingPlatforms.AnimationUp, 2.0f, -10.0f, 0.45)]
        [InlineData(MovingPlatforms.AnimationDown, -10.0f, 2.0f, 0.45)]
        [InlineData(MovingPlatforms.AnimationUp, 2.0f, -10.0f, 2.0)]
        [InlineData(MovingPlatforms.AnimationDown, -10.0f, 2.0f, 2.0)]
        [InlineData(MovingPlatforms.AnimationDown, -10.0f, 2.0f, 20.0)] // the whole leg in one tick
        public void Locomotion_SlowFrame_KeepsTheRider(byte animation, float from, float to, double stall)
        {
            var (world, elevator) = LiftWorld(from);
            world.Collision!.Doors = new[] { new DoorBlocker("_3z4", new Vector3(-56, -4.0f, -12), 0f, new Vector3(5f, 12.06f, 5f)) }; // a shaft door's top at -10.03
            elevator.AnimationState = animation;
            elevator.TransportStartSeconds = 1000;
            var rider = new Rider(world, from, 999.9);
            for (int tick = 0; tick < 60; tick++) rider.Tick();
            Assert.Equal("@6l0", rider.Riding);

            rider.Tick(stall);
            Assert.Equal("@6l0", rider.Riding);
            Assert.Equal(rider.CarHeight, rider.Entity.Position.Y, 3);

            for (int tick = 0; tick < 600; tick++) rider.Tick();
            Assert.Equal(to, rider.Entity.Position.Y, 2);
        }

        /// <summary>A leg that starts during the slow frame takes the rider too: it leaves from the stop the car stood at (#1625).</summary>
        [Fact]
        public void Locomotion_LegStartingDuringASlowFrame_KeepsTheRider()
        {
            var (world, elevator) = LiftWorld(2.0f);
            elevator.AnimationState = MovingPlatforms.AnimationDown;
            elevator.TransportStartSeconds = 1000;
            var rider = new Rider(world, 2.0f, 1010.0);
            rider.Tick();

            elevator.AnimationState = MovingPlatforms.AnimationUp;
            elevator.TransportStartSeconds = 1011;
            rider.Tick(2.0);
            Assert.InRange(rider.Entity.Position.Y, -1.0f, 1.0f);
            Assert.Equal(rider.CarHeight, rider.Entity.Position.Y, 3);
        }

        /// <summary>A car that jumps (a leg from elsewhere, its elevator gone, a corrected clock) leaves its rider (#1625).</summary>
        [Theory]
        [InlineData("leg")]
        [InlineData("elevator")]
        [InlineData("clock")]
        public void Locomotion_PlatformJump_DoesNotThrowTheRider(string cause)
        {
            var (world, elevator) = LiftWorld(2.0f);
            elevator.TransportStartSeconds = 1000;
            var rider = new Rider(world, 2.0f, 999.9);
            for (int tick = 0; tick < 60; tick++) rider.Tick();
            float feet = rider.Entity.Position.Y;

            switch (cause)
            {
                case "leg": elevator.TransportStartSeconds = 994; break;
                case "elevator": elevator.IsSpawned = false; break;
                case "clock":
                    world.Clock.SetServerClockOffset(3);
                    rider.Clock += 3.0;
                    break;
            }
            rider.Tick();
            Assert.True(MathF.Abs(rider.CarHeight - feet) > 1.0f);
            Assert.Equal(feet, rider.Entity.Position.Y, 3);
            Assert.Equal(string.Empty, rider.Riding);
        }

        /// <summary>A player no longer where the car was at the last tick, or out of its footprint, isn't pulled along by a slow frame.</summary>
        [Theory]
        [InlineData(-56f, 1.9f)] // placed on the shaft floor below the car
        [InlineData(-45f, -4.0f)] // beside the shaft
        public void Locomotion_SlowFrame_LeavesAPlayerWhoLeftTheCar(float x, float y)
        {
            var (world, elevator) = LiftWorld(2.0f);
            elevator.TransportStartSeconds = 1000;
            var rider = new Rider(world, 2.0f, 999.9);
            for (int tick = 0; tick < 240; tick++) rider.Tick();
            Assert.Equal("@6l0", rider.Riding);

            rider.Entity.Position = new Vector3(x, y, -12);
            rider.Tick(0.45);
            Assert.Equal(y, rider.Entity.Position.Y, 3);
            Assert.Equal(string.Empty, rider.Riding);
        }

        /// <summary>
        /// A closed shaft door whose top lies over the edge of the car doesn't take its rider off, up or down (Palborough Mines'
        /// <c>_3z4</c> over <c>@3z0</c>, #1463).
        /// </summary>
        [Theory]
        [InlineData(MovingPlatforms.AnimationUp, 2.0f, -10.0f, false)]
        [InlineData(MovingPlatforms.AnimationDown, -10.0f, 2.0f, false)]
        [InlineData(MovingPlatforms.AnimationDown, -10.0f, 2.0f, true)] // walking about under the top
        public void Locomotion_ShaftDoorOverTheCarsEdge_DoesNotStopTheRide(byte animation, float from, float to, bool walking)
        {
            var (world, elevator) = LiftWorld(from);
            world.Collision!.Doors = new[] { new DoorBlocker("_3z4", new Vector3(-56, -4.0f, -12), 0f, new Vector3(5f, 12.06f, 5f)) }; // top -10.03
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var localEnt = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(-56, from, -12), IsSpawned = true };
            world.UpsertEntity(localEnt);
            elevator.AnimationState = animation;
            elevator.TransportStartSeconds = 1000;
            double clock = 999.0;
            var input = new Gordian.Engine.Input.InputState();
            var controller = new Gordian.Engine.Input.PlayerLocomotionController(input,
                Gordian.Engine.Input.InputProfile.CreateCompact(), world, player) { PlatformClock = () => clock };
            if (walking) input.SetKeyDown(Gordian.Engine.Input.GordianKey.W);
            for (int tick = 0; tick < 600; tick++)
            {
                clock += 1.0 / 60.0;
                if (walking && tick % 10 == 0) localEnt.Position = localEnt.Position with { X = -56f, Z = -12f };
                controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
                var car = MovingPlatforms.Evaluate(world.Collision, world, clock).Single(p => !p.Platform.IsDoor);
                Assert.Equal(car.Height, localEnt.Position.Y, 3);
            }
            Assert.Equal(to, localEnt.Position.Y, 2);
        }

        /// <summary>The same for another character first seen on that edge (#1463).</summary>
        [Fact]
        public void RemoteCharacter_UnderAShaftDoorsTop_RidesTheCar()
        {
            var (world, elevator) = LiftWorld(-10.0f);
            var mesh = world.Collision!;
            mesh.Doors = new[] { new DoorBlocker("_3z4", new Vector3(-56, -4.0f, -12), 0f, new Vector3(0.6f, 12.06f, 5f)) }; // top -10.03
            var rider = new PlayerEntity(0x2002, 2) { Position = new Vector3(-56, -10.0f, -12), IsSpawned = true };
            elevator.AnimationState = MovingPlatforms.AnimationDown;
            elevator.TransportStartSeconds = 1000;

            Assert.Equal(-10.0f, EntityGrounding.GetDisplayHeight(rider, mesh, MovingPlatforms.Evaluate(mesh, world, 999.0)), 3);
            Assert.Equal(2.0f, EntityGrounding.GetDisplayHeight(rider, mesh, MovingPlatforms.Evaluate(mesh, world, 1010.0)), 2);
        }

        /// <summary>
        /// Arriving in a zone on a drop floor stands the player on it, though the last tick's platforms were the previous zone's
        /// (#1463). When the server then says it is open, still behind the loading screen, the player falls at the reveal.
        /// </summary>
        [Fact]
        public void ZoneIn_OnAClosedDoorFloor_StandsOnIt()
        {
            var world = new WorldState { Collision = new ZoneCollisionMesh(Floor(-20, -20, 20, 20, 0.0f).ToList()) };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var me = new PlayerEntity(player.ServerId, 1) { Position = Vector3.Zero, IsSpawned = true };
            world.UpsertEntity(me);
            var controller = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                Gordian.Engine.Input.InputProfile.CreateCompact(), world, player);
            controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));

            world.Collision = new ZoneCollisionMesh(Floor(-20, -20, 20, 20, 20.0f).ToList()) { Doors = new[] { new DoorBlocker("_0b3", new Vector3(0, 12.0f, 0), 0f, new Vector3(6f, 0.4f, 6f)) } };
            me.Position = new Vector3(0, 11.5f, 0);
            controller.InputBlocked = true;
            world.NotifyZoneEntered(11);
            player.RequestGroundSettle();
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.Equal(11.8f, me.Position.Y, 3);

            world.UpsertEntity(new WorldEntity(0x100B0D1, 0x100, EntityType.Door) { TransportId = "_0b3", AnimationState = ZoneDoors.StatusOpen, IsSpawned = true });
            for (int i = 0; i < 10; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.True(controller.ArrivalHeld);
            Assert.Equal(11.8f, me.Position.Y, 3);
            controller.InputBlocked = false;
            for (int i = 0; i < 120; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0));
            Assert.Equal(20.0f, me.Position.Y, 3);
        }

        /// <summary>
        /// A plate sinking beside a ledge (Garlaige Citadel's: 0.51 up, then 0.16, the ledge at 0.75) takes the player down with
        /// it: treads are measured from the plate, not from feet still above it (#1463).
        /// </summary>
        [Fact]
        public void SinkingPlate_DoesNotLeaveTheFeetOnTheLedge()
        {
            var raised = new DoorBlocker("_5k1", new Vector3(0, -0.25f, 0), 0f, new Vector3(1.5f, 0.52f, 3f));
            var pressed = new DoorBlocker("_nk4", new Vector3(0, 0.1f, 0), 0f, new Vector3(1.5f, 0.52f, 3f));
            var ledge = Floor(0.75f, -2, 5, 2, -0.75f); // its edge 0.75 from the plate's centre
            var world = new WorldState { Collision = new ZoneCollisionMesh(Floor(-20, -20, 20, 20, 0.0f).Concat(ledge).ToList()) { Doors = new[] { raised, pressed } } };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var me = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(0, -0.51f, 0), IsSpawned = true };
            world.UpsertEntity(me);
            var door = new WorldEntity(0x10C8000, 0x100, EntityType.Door) { TransportId = "_5k1", AnimationState = ZoneDoors.StatusClosed, IsSpawned = true };
            world.UpsertEntity(door);
            var controller = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                Gordian.Engine.Input.InputProfile.CreateCompact(), world, player);
            void Run() { for (int i = 0; i < 30; i++) controller.Update(TimeSpan.FromSeconds(1.0 / 60.0)); }

            Run();
            Assert.Equal(-0.51f, me.Position.Y, 3);
            door.AnimationState = ZoneDoors.StatusOpen;
            Run();
            Assert.Equal(-0.16f, me.Position.Y, 3);
        }

        /// <summary>
        /// A door floor a step above the feet lifts them onto itself only: a ledge a step above that floor is out of reach from
        /// where they stand, so one probe must not climb both (#1505 review).
        /// </summary>
        [Fact]
        public void PlatformAboveTheFeet_DoesNotReachTheLedgeAStepAboveIt()
        {
            var plate = new DoorBlocker("_5k1", new Vector3(0, -0.25f, 0), 0f, new Vector3(1.5f, 0.5f, 3f)); // its top 0.5 up
            var ledge = Floor(0.75f, -2, 5, 2, -1.0f); // 1.0 above the feet, 0.5 above the plate
            var world = new WorldState { Collision = new ZoneCollisionMesh(Floor(-20, -20, 20, 20, 0.0f).Concat(ledge).ToList()) { Doors = new[] { plate } } };
            var player = new LocalPlayerState { ServerId = 0x1001 };
            var me = new PlayerEntity(player.ServerId, 1) { Position = new Vector3(0.4f, 0, 0), IsSpawned = true };
            world.UpsertEntity(me);
            var controller = new Gordian.Engine.Input.PlayerLocomotionController(new Gordian.Engine.Input.InputState(),
                Gordian.Engine.Input.InputProfile.CreateCompact(), world, player);

            controller.SettleOnGround(me);
            Assert.Equal(-0.5f, me.Position.Y, 3);
        }

        [Fact]
        public void RemoteCharacterOnTheLift_IsDrawnRidingIt()
        {
            var (world, elevator) = LiftWorld(2.0f);
            // Its client never moves it: the reported height stays at the bottom the whole ride.
            var rider = new PlayerEntity(0x2002, 2) { Position = new Vector3(-56, 2.0f, -12), IsSpawned = true };
            var mesh = world.Collision!;
            elevator.TransportStartSeconds = 1000;

            Assert.Equal(2.0f, EntityGrounding.GetDisplayHeight(rider, mesh, MovingPlatforms.Evaluate(mesh, world, 999.0)), 2);
            Assert.Equal(2.0f - 4.5f, EntityGrounding.GetDisplayHeight(rider, mesh, MovingPlatforms.Evaluate(mesh, world, 1003.0)), 2);
            Assert.Equal(-10.0f, EntityGrounding.GetDisplayHeight(rider, mesh, MovingPlatforms.Evaluate(mesh, world, 1010.0)), 2);

            // Stepping off the footprint ends the ride.
            rider.Position = new Vector3(-40, 2.0f, -12);
            Assert.Equal(2.0f, EntityGrounding.GetDisplayHeight(rider, mesh, MovingPlatforms.Evaluate(mesh, world, 1010.0)), 2);
            Assert.Equal(string.Empty, rider.RidingPlatformId);
        }

        [Fact]
        public void ElevatorEntity_DrivesTheLiftBesideIt_NotTheOneItsIdNames()
        {
            // Metalworks: LSB's "@6l0" elevator stands at z = +12, beside the lift whose BlockID is @6l1.
            var north = Lift with { Id = "@6l1", Min = new Vector2(-59, 9), Max = new Vector2(-53, 15) };
            var south = Lift;
            var elevator = new WorldEntity(1, 1, EntityType.Elevator) { TransportId = "@6l0", Position = new Vector3(-56.0f, -13.1f, 12.0f) };
            Assert.Same(north, MovingPlatforms.PlatformOf(new[] { south, north }, elevator));

            // Far from every lift (no position yet): the id decides.
            elevator.Position = Vector3.Zero;
            Assert.Same(south, MovingPlatforms.PlatformOf(new[] { south, north }, elevator));
        }

        [Fact]
        public void FreshLeg_StartsFromItsArrival_WithoutAJump()
        {
            var elevator = new WorldEntity(1, 1, EntityType.Elevator)
            {
                TransportStartSeconds = 1000,
                TransportTravelSeconds = 8,
                AnimationState = MovingPlatforms.AnimationUp,
                TransportObservedSeconds = 1000.9, // the update arrived 0.9 s after the whole-second stamp
            };
            Assert.Equal(2.0f, MovingPlatforms.HeightAt(Lift, elevator, 1000.9), 3);   // no opening jump
            Assert.Equal(-10.0f, MovingPlatforms.HeightAt(Lift, elevator, 1008.9), 3); // the full climb from arrival
            Assert.True(MovingPlatforms.HeightAt(Lift, elevator, 1008.6) > -10.0f);

            // A leg seen arriving plays from its arrival however late the stamp says it is (a capture: 1.5-2.9 s).
            elevator.TransportObservedSeconds = 1002.9;
            Assert.Equal(2.0f, MovingPlatforms.HeightAt(Lift, elevator, 1002.9), 3);

            // Zoning in mid-leg (no arrival seen): the stamp, shifted by the learned clock gap.
            elevator.TransportObservedSeconds = 0.0;
            double skew = MovingPlatforms.RefineClockSkew(0.0, 1002.5, 1000);
            Assert.Equal(2.5, skew, 6);
            Assert.Equal(1002.5, MovingPlatforms.LegStart(elevator, skew), 6);
            Assert.Equal(skew, MovingPlatforms.RefineClockSkew(skew, 1030.0, 1000), 6); // a delayed update is ignored
        }

        [Fact]
        public void EnteringAShaft_NeedsThePlatformAtYourLevel()
        {
            var atTop = new[] { new PlatformHeight(Lift, -10.0f) };
            var outside = new Vector3(-50, 2.0f, -12);
            var inside = new Vector3(-56, 2.0f, -12);

            Assert.True(MovingPlatforms.EntersEmptyShaft(atTop, outside, inside, 0.5f));  // platform is up top
            var atBottom = new[] { new PlatformHeight(Lift, 1.962f) };
            Assert.False(MovingPlatforms.EntersEmptyShaft(atBottom, outside, inside, 0.5f)); // platform is here
            Assert.False(MovingPlatforms.EntersEmptyShaft(atTop, inside, inside + new Vector3(0.2f, 0, 0), 0.5f)); // already on it
        }
    }

    /// <summary>The log's "Platform ... jumped" line is for jumps, not for a leg seen over a slow frame (#1625).</summary>
    [Collection("ChatLogFileTests")] // they set up the process's log too
    public sealed class MovingPlatformLogTests : IDisposable
    {
        private readonly string _logs = Directory.CreateTempSubdirectory("gordian_liftlog_").FullName;

        public void Dispose()
        {
            GordianLog.Shutdown();
            try { Directory.Delete(_logs, recursive: true); } catch (IOException) { }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PlatformJumped_IsLoggedForAJumpOnly(bool jump)
        {
            GordianLog.Initialize(new LogOptions { LogsDirectory = _logs, Settings = new LoggingSettings() });
            var (world, elevator) = MovingPlatformTests.LiftWorld(2.0f);
            elevator.TransportStartSeconds = 1000;
            var rider = new MovingPlatformTests.Rider(world, 2.0f, 999.9);
            for (int tick = 0; tick < 60; tick++) rider.Tick();

            if (jump) elevator.TransportStartSeconds = 994;
            rider.Tick(jump ? 1.0 / 60.0 : 0.45);

            string log = ReadLog();
            Assert.Contains("Riding @6l0", log);
            Assert.Equal(jump, log.Contains("Platform @6l0 jumped"));
        }

        /// <summary>The first update that takes a player who zoned in on the car to its real stop is logged, but not as a jump (#1629).</summary>
        [Fact]
        public void FirstUpdateOfAWaitingCar_IsLogged()
        {
            GordianLog.Initialize(new LogOptions { LogsDirectory = _logs, Settings = new LoggingSettings() });
            var (world, elevator) = MovingPlatformTests.LiftWorld(2.0f);
            elevator.IsSpawned = false;
            elevator.TransportStartSeconds = 900;
            var rider = new MovingPlatformTests.Rider(world, 2.0f, 1000.0);
            rider.Settle();
            rider.Tick();
            elevator.IsSpawned = true;
            rider.Tick();

            string log = ReadLog();
            Assert.Contains("Platform @6l0 placed by its first update 2.000 -> -10.000", log);
            Assert.DoesNotContain("jumped", log);
        }

        private string ReadLog()
        {
            Assert.True(GordianLog.Flush(TimeSpan.FromSeconds(5)));
            using var stream = new FileStream(Assert.Single(Directory.GetFiles(Path.Combine(_logs, GordianLog.SystemFolder), "*.log")), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }
}

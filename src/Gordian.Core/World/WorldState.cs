using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;

namespace Gordian.Core.World
{
    /// <summary>
    /// Thread-safe active game world container maintaining tracked entities,
    /// dual ServerId / TargetIndex indexing, 3D spatial partitioning, and dead-reckoning extrapolation.
    /// </summary>
    public sealed class WorldState
    {
        private readonly object _syncRoot = new object();
        private readonly Dictionary<uint, WorldEntity> _byServerId = new Dictionary<uint, WorldEntity>();
        private readonly Dictionary<ushort, WorldEntity> _byTargetIndex = new Dictionary<ushort, WorldEntity>();
        private readonly HashSet<uint> _shownToPlayer = new HashSet<uint>();
        private readonly WorldPerformanceTracker _performance = new WorldPerformanceTracker();
        private readonly SpatialPartitionGrid _grid;

        /// <summary>
        /// Gets the real-time spatial query and dead-reckoning cycle performance telemetry tracker.
        /// </summary>
        public WorldPerformanceTracker Performance => _performance;

        public SpatialPartitionGrid Grid => _grid;

        public WorldState()
        {
            _grid = new SpatialPartitionGrid(performance: _performance.Spatial);
            SubAreas = new SubAreaTracker(this);
        }
        public int Count
        {
            get
            {
                lock (_syncRoot) return _byServerId.Count;
            }
        }

        public event Action<WorldEntity>? EntitySpawned;
        public event Action<WorldEntity>? EntityUpdated;
        public event Action<WorldEntity>? EntityDespawned;
        public event Action? WorldCleared;
        public event Action<ushort>? ZoneChanged;
        public event Action<string>? WeatherChanged;

        /// <summary>The zone's music slots and server music volume (S2C 0x00A / 0x05F / 0x060), read by the audio engine.</summary>
        public ZoneMusicState Music { get; } = new();

        /// <summary>Sound category volumes a running event sets (event opcodes 0x69 / 0x6A).</summary>
        public EventSoundVolumes EventSoundVolumes { get; } = new();

        private ushort _currentZoneId;
        private volatile Collision.ZoneCollisionMesh? _collision;
        private volatile Collision.ZoneCollisionMesh? _subAreaCollision;
        private volatile Collision.ZoneCollisionMesh? _furnishedCollision;
        private IReadOnlyList<Collision.CollisionTriangle> _furnitureTriangles = Array.Empty<Collision.CollisionTriangle>();
        private readonly object _collisionSync = new();

        /// <summary>
        /// The current zone's player-collision mesh, set once the zone's geometry is loaded and cleared on zone change;
        /// null while unavailable, in which case movement is not collision-checked. While building interiors are near the
        /// player it reads the zone's mesh with their collision added (<see cref="SubAreas"/>, #68); setting it sets the
        /// zone's own mesh and drops the interiors. In a Mog House room it reads the room's mesh with the placed furniture added
        /// (<see cref="SetMogHouseFurnitureCollision"/>, #509).
        /// </summary>
        public Collision.ZoneCollisionMesh? Collision
        {
            get => _subAreaCollision ?? _furnishedCollision ?? _collision;
            set
            {
                lock (_collisionSync)
                {
                    _collision = value;
                    _furnishedCollision = Furnish(value);
                }
                _subAreaCollision = null;
                SubAreas.Reset();
                // A Mog House room's door is the client's own entity (#354): it comes with the room's collision.
                if (value != null && MogHouseRoom != 0 && MogHouseRooms.CreateExitDoor(value) is { } door) UpsertEntity(door);
            }
        }

        /// <summary>
        /// Where the bump between characters (<see cref="Collision.EntityBumpCollision"/>) finds the body of each character's
        /// model (#713): the install's <see cref="Resources.ModelBodyCache"/>, set by the App for every session, displayed or
        /// not. Null without game resources, in which case every character takes the bump's fallback radius.
        /// </summary>
        public Resources.ModelBodyCache? ModelBodies { get; set; }

        /// <summary>The zone's own collision mesh, without building interiors.</summary>
        public Collision.ZoneCollisionMesh? ZoneCollision => _collision;

        /// <summary>
        /// The mesh characters drawn in the zone of <paramref name="zone"/> stand on: <see cref="Collision"/>, with the interiors
        /// near the player, when that is this world's zone, else <paramref name="zone"/> itself (a viewport still showing the
        /// last zone). The closed building in the zone's own mesh can be flat where the room is not: Northern San d'Oria's
        /// Carpenters' Guild (interior 349) has a platform at 11 over its main floor at 12, and the zone's mesh only the 12,
        /// so Andreas, on the platform, was drawn a yalm into it.
        /// </summary>
        public Collision.ZoneCollisionMesh? CollisionFor(Collision.ZoneCollisionMesh? zone) =>
            ReferenceEquals(zone, _collision) ? _subAreaCollision ?? _furnishedCollision ?? zone : zone;

        /// <summary>
        /// The closed doors' floors <see cref="Collision.MovingPlatforms.Evaluate"/> last returned for this session, reused while
        /// they are the same.
        /// </summary>
        internal Collision.PlatformHeight[] LastDoorFloors { get; set; } = Array.Empty<Collision.PlatformHeight>();

        /// <summary>
        /// The Mog House furniture's collision (#509, <see cref="MogHouseFurniture.CollisionTriangles"/>), added to the room's
        /// mesh now and to whichever mesh <see cref="Collision"/> is set to next, until it is replaced; empty for none. The
        /// session sets it whenever the furniture or the room changes, so it holds only the room shown's pieces.
        /// </summary>
        internal void SetMogHouseFurnitureCollision(IReadOnlyList<Collision.CollisionTriangle> triangles)
        {
            ArgumentNullException.ThrowIfNull(triangles);
            lock (_collisionSync)
            {
                // The furniture is read again on every Mog Safe slot and char sync; the room's mesh is rebuilt only for a change.
                if (SameTriangles(_furnitureTriangles, triangles)) return;
                _furnitureTriangles = triangles;
                _furnishedCollision = Furnish(_collision);
            }
            GordianLog.Debug(LogCategories.Moghouse, $"Furniture collision: {triangles.Count} triangle(s).");
        }

        private static bool SameTriangles(IReadOnlyList<Collision.CollisionTriangle> a, IReadOnlyList<Collision.CollisionTriangle> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i])) return false;
            }
            return true;
        }

        /// <summary>The room's mesh with the furniture's triangles added, keeping its doors and volumes; null with no furniture.</summary>
        private Collision.ZoneCollisionMesh? Furnish(Collision.ZoneCollisionMesh? room)
        {
            var furniture = _furnitureTriangles;
            if (room == null || furniture.Count == 0) return null;
            var triangles = new List<Collision.CollisionTriangle>(room.TriangleCount + furniture.Count);
            foreach (var triangle in room.Triangles) triangles.Add(triangle);
            triangles.AddRange(furniture);
            return new Collision.ZoneCollisionMesh(triangles)
            {
                MovingPlatforms = room.MovingPlatforms,
                Doors = room.Doors,
                ZoneLineVolumes = room.ZoneLineVolumes,
                SubAreaVolumes = room.SubAreaVolumes,
            };
        }

        /// <summary>
        /// Puts the zone's mesh with interiors added in front of it (<see cref="SubAreaTracker"/>); ignored when the zone's
        /// mesh has changed since the merge started, null to drop it.
        /// </summary>
        internal void SetSubAreaCollision(Collision.ZoneCollisionMesh? zone, Collision.ZoneCollisionMesh? merged)
        {
            lock (_collisionSync)
            {
                if (ReferenceEquals(zone, _collision)) _subAreaCollision = merged;
            }
        }

        /// <summary>The building interior the local player is in and those near them (#68).</summary>
        public SubAreaTracker SubAreas { get; }

        /// <summary>
        /// Learned gap (seconds) between a transport leg's stamp and when its update arrives on this session's clock
        /// (see <see cref="Collision.MovingPlatforms.RefineClockSkew"/>).
        /// </summary>
        public double TransportClockSkewSeconds { get; set; }

        private Vector3? _arrivalPosition;

        /// <summary>
        /// Where the player was before it was last settled onto the floor (the server's zone-in position, or where an event left
        /// it); null from a zone-in (S2C 0x00A) until then. A lift under it waits at that height's stop until its elevator's first update
        /// (<see cref="Collision.MovingPlatform.RestHeightFor"/>, #1629).
        /// </summary>
        public Vector3? ArrivalPosition
        {
            get
            {
                lock (_syncRoot) return _arrivalPosition;
            }
            internal set
            {
                lock (_syncRoot) _arrivalPosition = value;
            }
        }

        public ushort CurrentZoneId
        {
            get
            {
                lock (_syncRoot) return _currentZoneId;
            }
            set
            {
                bool changed = false;
                lock (_syncRoot)
                {
                    if (_currentZoneId != value)
                    {
                        _currentZoneId = value;
                        lock (_collisionSync)
                        {
                            _collision = null;
                            _furnishedCollision = null;
                            _subAreaCollision = null; // else an arrival settles on the last zone's floor near an interior (#1521)
                        }
                        _eventZoneId = 0;
                        _eventActorsRemade = false;
                        _mapSchedulers.Clear();
                        _actorEffects.Clear();
                        _zoneSounds.Clear();
                        _lastZoneSounds.Clear();
                        _shownToPlayer.Clear();
                        foreach (var entity in _byServerId.Values) entity.IsShownToPlayer = false;
                        changed = true;
                    }
                }
                if (changed)
                {
                    ZoneChanged?.Invoke(value);
                    RefreshMapZone();
                }
            }
        }

        private ushort _weatherNumber;
        private string _weatherId = "fine";

        public ushort WeatherNumber
        {
            get
            {
                lock (_syncRoot) return _weatherNumber;
            }
        }

        public string WeatherId
        {
            get
            {
                lock (_syncRoot) return _weatherId;
            }
            set
            {
                bool changed = false;
                lock (_syncRoot)
                {
                    if (_weatherId != value)
                    {
                        _weatherId = value;
                        changed = true;
                    }
                }
                if (changed)
                {
                    WeatherChanged?.Invoke(value);
                }
            }
        }

        private double _lockedHours = double.NaN;

        /// <summary>Whether an event has stopped this session's clock (<see cref="LockTimeOfDay"/>).</summary>
        public bool IsTimeOfDayLocked => !double.IsNaN(_lockedHours);

        /// <summary>
        /// Stops the clock at an hour, as an event does (opcode 0x77, XiDateTime::DisableGameTimer): the time of day
        /// reads that hour (minute 0) until <see cref="UnlockTimeOfDay"/>.
        /// </summary>
        public void LockTimeOfDay(int hour) => _lockedHours = Math.Clamp(hour, 0, 23);

        /// <summary>Lets the clock run again (opcode 0x78, or the event's end).</summary>
        public void UnlockTimeOfDay() => _lockedHours = double.NaN;

        private volatile int _eventZoneId;
        private volatile int _displayedZoneId;

        /// <summary>
        /// Another zone an event shows instead of the session's own (opcodes 0x34 / 0x35: the Windurst intros open Windurst
        /// Walls for their first scene), or 0. While set the viewport draws that zone's terrain and no entities (retail
        /// deletes every actor before it opens the zone). Cleared by the event's end and by a zone change.
        /// </summary>
        public ushort EventZoneId
        {
            get => (ushort)_eventZoneId;
            set => _eventZoneId = value;
        }

        private volatile bool _eventActorsRemade;

        /// <summary>
        /// Whether the running event has deleted and remade its actors with opcode 0x34 (XiEvents OpCodes/0x0034), whatever
        /// zone it opened, the session's own included, until 0x35 takes the scene back or the event ends (#614). While set,
        /// NPCs draw no name plate, as in a stage zone (<see cref="EventZoneId"/>): Lower Delkfutt's Tower's event 38 runs
        /// <c>34 184</c> in zone 184 and retail draws no plate over Auchefort, Crooked Arrow, Wolfgang or Neraf-Najiruf
        /// (Zone184_CS36-39.mp4). Cleared by a zone change.
        /// </summary>
        public bool EventActorsRemade
        {
            get => _eventActorsRemade;
            set => _eventActorsRemade = value;
        }

        /// <summary>The zone the viewport should draw for this session: the event's zone, else the map zone.</summary>
        public ushort SceneZoneId => EventZoneId != 0 ? EventZoneId : MapZoneId;

        private int _mogHouseRoom;
        private int _lastMapZoneId;

        /// <summary>
        /// The zone whose geometry is drawn and walked (#354): <see cref="CurrentZoneId"/>, or in the Mog House the room's
        /// key (<see cref="MogHouseRooms.ZoneKey"/>), since the server keeps the city as the zone there.
        /// </summary>
        public ushort MapZoneId
        {
            get
            {
                int room = Volatile.Read(ref _mogHouseRoom);
                return room != 0 ? MogHouseRooms.ZoneKey(room) : CurrentZoneId;
            }
        }

        /// <summary>The Mog House room number shown (<see cref="ZoneLoginInfo"/>'s <c>MyroomMapNumber</c>), 0 outside it.</summary>
        public int MogHouseRoom => Volatile.Read(ref _mogHouseRoom);

        /// <summary>Raised with the new <see cref="MapZoneId"/> when it changes (a zone change, or going into or out of the Mog House).</summary>
        public event Action<ushort>? MapZoneChanged;

        /// <summary>
        /// Raised with the zone id on every zone-in (each S2C 0x00A login, after <see cref="ZoneChanged"/> and
        /// <see cref="MapZoneChanged"/>): the first login, a zone change, a zone back into the same zone, into or out of the
        /// Mog House. Unlike <see cref="ZoneChanged"/> it is raised even when the zone id stays the same (#579: retail prints its
        /// <c>=== Area: ... ===</c> line for a <c>!zone</c> into the zone the character is in).
        /// </summary>
        public event Action<ushort>? ZoneEntered;

        /// <summary>Raises <see cref="ZoneEntered"/>; the network thread calls it once per S2C 0x00A.</summary>
        internal void NotifyZoneEntered(ushort zoneId) => ZoneEntered?.Invoke(zoneId);

        /// <summary>
        /// Raises <see cref="MapZoneChanged"/> when <see cref="MapZoneId"/> differs from the last one raised; a change into or
        /// out of the Mog House within one zone drops the collision as a zone change does. The network thread calls it after
        /// S2C 0x00A's login info and zone are both in.
        /// </summary>
        public void RefreshMapZone()
        {
            ushort map = MapZoneId;
            int previous = Interlocked.Exchange(ref _lastMapZoneId, map);
            if (previous == map) return;
            if (MogHouseRooms.TryGetRoomOfKey(map, out _) || MogHouseRooms.TryGetRoomOfKey(previous, out _)) Collision = null;
            MapZoneChanged?.Invoke(map);
        }

        /// <summary>The zone whose terrain a viewport last finished loading for this session (0 while none has).</summary>
        public ushort DisplayedZoneId
        {
            get => (ushort)_displayedZoneId;
            set => _displayedZoneId = value;
        }

        private readonly List<MapSchedulerRequest> _mapSchedulers = new();
        private readonly List<ActorEffectRequest> _actorEffects = new();
        private readonly List<ZoneSoundRequest> _zoneSounds = new();
        /// <summary>The last request for each generator and pair of actors in this zone, oldest first.</summary>
        private readonly List<ZoneSoundRequest> _lastZoneSounds = new();

        /// <summary>
        /// Queues a sound generator a zone routine started (round 4 E2) or stopped (#1476) for the audio side of the current zone. Bounded like
        /// the map schedulers; a zone change drops them.
        /// </summary>
        public void PostZoneSound(ZoneSoundRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            lock (_syncRoot)
            {
                if (_zoneSounds.Count >= MaxPendingMapSchedulers) _zoneSounds.RemoveAt(0);
                request = request with { ZoneId = _currentZoneId };
                _zoneSounds.Add(request);
                _lastZoneSounds.RemoveAll(last => last with { Stop = request.Stop } == request);
                _lastZoneSounds.Add(request);
            }
        }

        /// <summary>
        /// Asks for a stop of every sound a door started and has not stopped: the doors are about to start over, and ask
        /// again for what still sounds. <c>intc</c> need not stop what <c>open</c> started (doors in Pso'Xja and Oldton
        /// Movalpolos, #1476). With <paramref name="doorServerId"/>, only that door's (0 for all): its entity is back in
        /// range (#1577).
        /// </summary>
        public void StopDoorSounds(uint doorServerId = 0)
        {
            lock (_syncRoot)
            {
                foreach (var request in _lastZoneSounds.ToArray())
                {
                    if (doorServerId != 0 && request.CasterServerId != doorServerId) continue;
                    if (!request.Stop && _byServerId.TryGetValue(request.CasterServerId, out var caster) && caster.Type == EntityType.Door)
                        PostZoneSound(request with { Stop = true });
                }
            }
        }

        /// <summary>
        /// The last request, start or stop, for each generator and pair of actors since the zone was entered, oldest first,
        /// in place of what is queued. The audio side starts from these when it turns to this world or has just loaded the
        /// zone's sounds: a looped one started before then (the hum of an open Promyvion stream) still plays (#1476).
        /// </summary>
        public void TakeLastZoneSounds(ushort zoneId, List<ZoneSoundRequest> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            lock (_syncRoot)
            {
                foreach (var request in _lastZoneSounds)
                {
                    if (request.ZoneId == zoneId) into.Add(request);
                }
                _zoneSounds.Clear();
            }
        }

        /// <summary>Moves the queued zone sounds of <paramref name="zoneId"/> into <paramref name="into"/> and drops the rest.</summary>
        public void TakeZoneSounds(ushort zoneId, List<ZoneSoundRequest> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            lock (_syncRoot)
            {
                foreach (var request in _zoneSounds)
                {
                    if (request.ZoneId == zoneId) into.Add(request);
                }
                _zoneSounds.Clear();
            }
        }

        /// <summary>
        /// Queues an effect for the viewport to play on an actor (S2C 0x038 / 0x03A, #311): a routine's model and shared
        /// <c>ROM/0/0</c> effects, or a presentation file's. Bounded like the map schedulers; a zone change drops them.
        /// </summary>
        public void PostActorEffect(ActorEffectRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            lock (_syncRoot)
            {
                if (_actorEffects.Count >= MaxPendingMapSchedulers) _actorEffects.RemoveAt(0);
                _actorEffects.Add(request with { ZoneId = _currentZoneId, PostedAt = ActorColorTrack.Now });
            }
            ActorEffectPosted?.Invoke(request);
        }

        /// <summary>
        /// Raised after an actor effect is queued (<see cref="PostActorEffect"/>), on the thread that queued it (the network
        /// thread for S2C 0x038 / 0x03A, the game tick for an event's 0x2C): the cutscene capture's timeline lists it.
        /// </summary>
        public event Action<ActorEffectRequest>? ActorEffectPosted;

        /// <summary>
        /// How long a queued actor effect waits for a viewport before it is dropped, in seconds: as long as a queued body
        /// action (<see cref="Animation.EntityAnimationState.StaleActionSeconds"/>). A session that is not shown has no
        /// viewport taking its effects, so without this they piled up and all played at once when it was switched to: a
        /// level up and a level down minutes old together (#581 round 2).
        /// </summary>
        public const double MaxActorEffectAgeSeconds = Animation.EntityAnimationState.StaleActionSeconds;

        /// <summary>
        /// Moves the queued actor effects of <paramref name="zoneId"/> into <paramref name="into"/> and drops those of other
        /// zones and those older than <see cref="MaxActorEffectAgeSeconds"/>.
        /// </summary>
        public void TakeActorEffects(ushort zoneId, List<ActorEffectRequest> into) => TakeActorEffects(zoneId, into, ActorColorTrack.Now);

        /// <summary>As <see cref="TakeActorEffects(ushort, List{ActorEffectRequest})"/> at <paramref name="now"/> (<see cref="ActorColorTrack.Now"/> seconds).</summary>
        internal void TakeActorEffects(ushort zoneId, List<ActorEffectRequest> into, double now)
        {
            ArgumentNullException.ThrowIfNull(into);
            lock (_syncRoot)
            {
                if (_actorEffects.Count == 0) return;
                foreach (var request in _actorEffects)
                {
                    if (request.ZoneId == zoneId && now - request.PostedAt <= MaxActorEffectAgeSeconds) into.Add(request);
                }
                _actorEffects.Clear();
            }
        }

        /// <summary>Most map schedulers kept for a zone the viewport has not loaded yet.</summary>
        public const int MaxPendingMapSchedulers = 64;

        /// <summary>
        /// Queues a zone routine the server asked to play (S2C 0x039) for the viewport that draws the current zone.
        /// Requests stay queued until that zone is loaded (the server sends them right after the zone-in), and a zone
        /// change drops them.
        /// </summary>
        public void PostMapScheduler(string routine, uint casterServerId, uint targetServerId) => PostMapScheduler(routine, casterServerId, targetServerId, stop: false);

        /// <summary>
        /// Queues a zone routine start, or with <paramref name="stop"/> its end (an event's 0x51, CodeENDMAPSCHEDULOR), for
        /// the viewport that draws the current zone (<see cref="PostMapScheduler(string, uint, uint)"/>).
        /// </summary>
        public void PostMapScheduler(string routine, uint casterServerId, uint targetServerId, bool stop) =>
            PostMapScheduler(routine, casterServerId, targetServerId, stop, sceneZone: false);

        /// <summary>
        /// Queues a zone routine start or end; with <paramref name="sceneZone"/> (an event's 0x2D / 0x51) for the zone the
        /// scene shows: the event zone while one is open (#233: a cutscene stage's own routines), else the current zone.
        /// </summary>
        public void PostMapScheduler(string routine, uint casterServerId, uint targetServerId, bool stop, bool sceneZone)
        {
            if (string.IsNullOrEmpty(routine)) return;
            lock (_syncRoot)
            {
                if (_mapSchedulers.Count >= MaxPendingMapSchedulers) _mapSchedulers.RemoveAt(0);
                ushort zone = sceneZone && _eventZoneId != 0 ? (ushort)_eventZoneId : _currentZoneId;
                _mapSchedulers.Add(new MapSchedulerRequest(zone, routine, casterServerId, targetServerId, stop));
            }
        }

        /// <summary>
        /// Moves the queued map schedulers of <paramref name="zoneId"/> into <paramref name="into"/>, in arrival order, and
        /// drops those of any other zone than the current one.
        /// </summary>
        public void TakeMapSchedulers(ushort zoneId, List<MapSchedulerRequest> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            lock (_syncRoot)
            {
                if (_mapSchedulers.Count == 0) return;
                for (int i = 0; i < _mapSchedulers.Count; i++)
                {
                    if (_mapSchedulers[i].ZoneId == zoneId) into.Add(_mapSchedulers[i]);
                }
                ushort current = _currentZoneId;
                int scene = _eventZoneId;
                _mapSchedulers.RemoveAll(r => r.ZoneId == zoneId || (r.ZoneId != current && r.ZoneId != scene));
            }
        }

        /// <summary>
        /// This session's Vana'diel clock, synchronized from its S2C 0x00A login ack. Every Vana'diel time reading for
        /// what this session shows (time of day, day of week, moon, weather timing, transport legs) goes through it, so
        /// sessions on different servers in one process each keep their own server clock.
        /// </summary>
        public VanaClock Clock { get; } = new VanaClock();

        /// <summary>The time of day in hours [0, 24): the event's stopped clock, else this session's Vana'diel time now.</summary>
        public float GetTimeOfDayHours(DateTime utcNow)
        {
            double locked = _lockedHours;
            return double.IsNaN(locked) ? Clock.GetTimeOfDayHours(utcNow) : (float)locked;
        }

        /// <summary>
        /// The player's sub-map (sub-region) and the indoor room an event opened (S2C 0x00A / 0x10E, C2S 0x0EB / 0x0F2,
        /// event opcodes 0x75 / 0xA6), for a renderer of building interiors (#68).
        /// </summary>
        public SubMapState SubMap { get; } = new SubMapState();

        /// <summary>
        /// The packet send rate value the server last set with S2C 0x005 (the retail client resets it to 400 at every
        /// zone-in). GordianXI's send queue does not use it yet.
        /// </summary>
        public uint PacketControlCount { get; set; } = S2C_0x005_PacketControl.DefaultPacketCount;

        private WeatherTiming _weatherTiming;
        private ZoneLoginInfo _zoneLoginInfo;
        private bool _hasZoneLoginInfo;
        private long _zoneLoginReceivedAt;

        /// <summary>
        /// The schedule of the current weather: when it started and its offset (S2C 0x057, and S2C 0x00A at login), so
        /// a transition can be timed. Default until the server sends one.
        /// </summary>
        public WeatherTiming WeatherTiming
        {
            get { lock (_syncRoot) return _weatherTiming; }
        }

        /// <summary>Records the weather schedule from S2C 0x057 or S2C 0x00A.</summary>
        public void UpdateWeatherTiming(WeatherTiming timing)
        {
            lock (_syncRoot) _weatherTiming = timing;
        }

        /// <summary>
        /// The zone set-up fields of the last S2C 0x00A (music, sub map, instance, Mog House state, job block), or
        /// <c>null</c> before the first login packet.
        /// </summary>
        public ZoneLoginInfo? ZoneLoginInfo
        {
            get { lock (_syncRoot) return _hasZoneLoginInfo ? _zoneLoginInfo : null; }
        }

        /// <summary>
        /// The seconds played now: S2C 0x00A's <c>PlayTime</c> (the total at zone-in) plus the time since it arrived; null before
        /// the first login packet. The Status window's Play Time reads it.
        /// </summary>
        public long? PlayTimeSecondsNow
        {
            get
            {
                lock (_syncRoot)
                {
                    if (!_hasZoneLoginInfo) return null;
                    return _zoneLoginInfo.PlayTime + (long)Stopwatch.GetElapsedTime(_zoneLoginReceivedAt).TotalSeconds;
                }
            }
        }

        /// <summary>Records the zone set-up fields from S2C 0x00A.</summary>
        public void UpdateZoneLoginInfo(ZoneLoginInfo info)
        {
            lock (_syncRoot)
            {
                _zoneLoginInfo = info;
                _hasZoneLoginInfo = true;
                _zoneLoginReceivedAt = Stopwatch.GetTimestamp();
            }
            // The Mog House room to draw (#354); a model number this client cannot draw leaves the city's terrain.
            int room = info.InMogHouse && MogHouseRooms.IsKnownRoom(info.MyroomMapNumber) ? info.MyroomMapNumber : 0;
            if (info.InMogHouse && room == 0) GordianLog.Warn(LogCategories.World, $"Mog House room 0x{info.MyroomMapNumber:X3} has no known room DAT; drawing the zone instead.");
            Volatile.Write(ref _mogHouseRoom, room);
        }

        public void UpdateWeather(ushort weatherNumber)
        {
            bool changed = false;
            string weatherId = VanaTime.GetWeatherId(weatherNumber);
            lock (_syncRoot)
            {
                if (_weatherNumber != weatherNumber || _weatherId != weatherId)
                {
                    _weatherNumber = weatherNumber;
                    _weatherId = weatherId;
                    changed = true;
                }
            }
            if (changed)
            {
                GordianLog.Info(LogCategories.World, $"Weather updated to #{weatherNumber} ('{weatherId}')");
                WeatherChanged?.Invoke(weatherId);
            }
        }

        /// <summary>
        /// Inserts a newly discovered entity or updates an existing one in thread-safe fashion.
        /// </summary>
        public void UpsertEntity(WorldEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            bool isNew = false;

            lock (_syncRoot)
            {
                // Before the spawn event, so an entity that arrives after the list naming it is shown from the start.
                entity.IsShownToPlayer = _shownToPlayer.Contains(entity.ServerId);
                if (_byServerId.TryGetValue(entity.ServerId, out var existing))
                {
                    // Update indices in case TargetIndex shifted
                    if (existing.TargetIndex != entity.TargetIndex)
                    {
                        _byTargetIndex.Remove(existing.TargetIndex);
                        existing.TargetIndex = entity.TargetIndex;
                    }
                    _byTargetIndex[entity.TargetIndex] = existing;
                }
                else
                {
                    _byServerId[entity.ServerId] = entity;
                    _byTargetIndex[entity.TargetIndex] = entity;
                    isNew = true;
                }

                _grid.InsertOrUpdate(entity);
            }

            if (isNew)
            {
                EntitySpawned?.Invoke(entity);
            }
            else
            {
                EntityUpdated?.Invoke(entity);
            }
        }

        /// <summary>
        /// Replaces the list of entities this client may see although their flags hide them (S2C 0x077; XiPackets
        /// world/server/0x0077, #1287): an entity no longer listed is hidden again, an empty list hides them all. The list
        /// outlives the entities it names, so one that arrives or comes back later is shown too, until the zone changes.
        /// Raises <see cref="EntityUpdated"/> for each known entity whose state changed, so a target that is hidden again is
        /// let go; a repeated list (LandSandBoat sends Full Speed Ahead!'s every 3 s) raises nothing. Zeros are blanked entries.
        /// </summary>
        /// <returns>True when the list differs from the one before.</returns>
        public bool SetShownEntities(ReadOnlySpan<uint> serverIds)
        {
            List<WorldEntity>? changed = null;
            lock (_syncRoot)
            {
                var listed = new HashSet<uint>();
                foreach (uint id in serverIds)
                {
                    if (id != 0) listed.Add(id);
                }
                // Every entity's flag follows the list, so a repeated one changes none.
                if (_shownToPlayer.SetEquals(listed)) return false;
                _shownToPlayer.Clear();
                _shownToPlayer.UnionWith(listed);
                foreach (var entity in _byServerId.Values)
                {
                    bool shown = _shownToPlayer.Contains(entity.ServerId);
                    if (entity.IsShownToPlayer == shown) continue;
                    entity.IsShownToPlayer = shown;
                    (changed ??= new List<WorldEntity>()).Add(entity);
                }
            }
            if (changed != null)
            {
                foreach (var entity in changed) EntityUpdated?.Invoke(entity);
            }
            return true;
        }

        /// <summary>The doors that were open when their entity was removed (<see cref="IsDoorLeftOpen"/>); under <c>_syncRoot</c>.</summary>
        private readonly HashSet<string> _doorsLeftOpen = new(StringComparer.Ordinal);

        /// <summary>
        /// Whether the zone door of an id was open when its entity was last removed: with no entity it stays open until the next
        /// zone change, as on retail (#1504).
        /// </summary>
        internal bool IsDoorLeftOpen(string doorId)
        {
            lock (_syncRoot) return _doorsLeftOpen.Contains(doorId);
        }

        /// <summary>
        /// Removes an entity by Server ID (e.g. on despawn or zone transition).
        /// </summary>
        public bool RemoveEntity(uint serverId)
        {
            WorldEntity? removed = null;
            lock (_syncRoot)
            {
                if (_byServerId.Remove(serverId, out removed))
                {
                    _byTargetIndex.Remove(removed.TargetIndex);
                    _grid.Remove(removed);
                    if (removed.Type == EntityType.Door && removed.TransportId.Length > 0)
                    {
                        if (Gordian.Core.World.Collision.ZoneDoors.StatusOf(removed) == Gordian.Core.World.Collision.ZoneDoors.StatusOpen) _doorsLeftOpen.Add(removed.TransportId);
                        else _doorsLeftOpen.Remove(removed.TransportId);
                    }
                }
            }

            if (removed != null)
            {
                removed.IsSpawned = false;
                EntityDespawned?.Invoke(removed);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Removes an entity by zone Target Index (Actor Index).
        /// </summary>
        public bool RemoveEntityByTargetIndex(ushort targetIndex)
        {
            uint serverId = 0;
            lock (_syncRoot)
            {
                if (_byTargetIndex.TryGetValue(targetIndex, out var entity))
                {
                    serverId = entity.ServerId;
                }
            }

            return serverId != 0 && RemoveEntity(serverId);
        }

        /// <summary>
        /// Attempts to retrieve an entity by Server ID.
        /// </summary>
        public bool TryGetByServerId(uint serverId, [NotNullWhen(true)] out WorldEntity? entity)
        {
            lock (_syncRoot)
            {
                return _byServerId.TryGetValue(serverId, out entity);
            }
        }

        /// <summary>
        /// Attempts to retrieve an entity by zone Target Index (Actor Index).
        /// </summary>
        public bool TryGetByTargetIndex(ushort targetIndex, [NotNullWhen(true)] out WorldEntity? entity)
        {
            lock (_syncRoot)
            {
                return _byTargetIndex.TryGetValue(targetIndex, out entity);
            }
        }

        /// <summary>
        /// Attempts to retrieve an entity by character name (case-insensitive).
        /// </summary>
        public bool TryGetByName(string name, out WorldEntity? entity)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                entity = null;
                return false;
            }

            lock (_syncRoot)
            {
                foreach (var e in _byServerId.Values)
                {
                    if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        entity = e;
                        return true;
                    }
                }
            }

            entity = null;
            return false;
        }

        /// <summary>
        /// Retrieves a snapshot array of all active entities.
        /// </summary>
        public WorldEntity[] GetAllEntities()
        {
            lock (_syncRoot)
            {
                var array = new WorldEntity[_byServerId.Count];
                _byServerId.Values.CopyTo(array, 0);
                return array;
            }
        }

        /// <summary>
        /// Copies every active entity into <paramref name="into"/> (cleared first): the snapshot of <see cref="GetAllEntities()"/>
        /// in a caller-owned list, for callers that take it every frame or tick (#724).
        /// </summary>
        public void GetAllEntities(List<WorldEntity> into)
        {
            ArgumentNullException.ThrowIfNull(into);
            into.Clear();
            lock (_syncRoot)
            {
                foreach (var entity in _byServerId.Values) into.Add(entity);
            }
        }

        /// <summary>
        /// Gets an enumerable sequence of all active entities.
        /// </summary>
        public IEnumerable<WorldEntity> Entities => GetAllEntities();

        // The characters AdvanceRemoteMotion plays back, copied under the lock each tick; only the session tick uses it.
        private readonly List<WorldEntity> _motionSnapshot = new();

        /// <summary>
        /// The session tick's part in remote motion (#713): plays every spawned remote character's motion back to
        /// <paramref name="now"/> (<see cref="WorldEntity.AdvanceMotionTo"/>), except the local player (the session moves it)
        /// and characters a running event places, whether or not a viewport draws them. Then it puts every character still in
        /// the world in the spatial grid cell of the position it is at, which the playback moves without telling the grid, so
        /// <see cref="GetEntitiesInRadius"/> and the bump between characters find a character the server warps (LandSandBoat
        /// <c>setPos</c>, 2026-11-29) where it now is. The grid pass holds the world's lock, as <see cref="UpsertEntity"/> and
        /// <see cref="RemoveEntity"/> do, so a character the network thread removes meanwhile is not put back.
        /// </summary>
        public void AdvanceRemoteMotion(uint localPlayerServerId, double now)
        {
            _motionSnapshot.Clear();
            lock (_syncRoot) _motionSnapshot.AddRange(_byServerId.Values);
            foreach (var entity in _motionSnapshot)
            {
                if (entity.IsSpawned && entity.ServerId != localPlayerServerId && entity.EventPose == null) entity.AdvanceMotionTo(now);
            }
            _motionSnapshot.Clear();
            lock (_syncRoot)
            {
                foreach (var entity in _byServerId.Values) _grid.InsertOrUpdate(entity);
            }
        }

        /// <summary>
        /// Retrieves all entities within a 3D radius.
        /// </summary>
        public List<WorldEntity> GetEntitiesInRadius(Vector3 center, float radius)
        {
            return _grid.GetEntitiesInRadius(center, radius);
        }

        /// <summary>
        /// Retrieves the closest entity to the specified position.
        /// </summary>
        public WorldEntity? GetNearestEntity(Vector3 center, EntityType? filter = null, float maxSearchRadius = 100.0f)
        {
            return _grid.GetNearestEntity(center, filter, maxSearchRadius);
        }

        /// <summary>
        /// Clears all entities in the zone (e.g. upon zone transition).
        /// </summary>
        public void Clear()
        {
            lock (_syncRoot)
            {
                _byServerId.Clear();
                _byTargetIndex.Clear();
                _shownToPlayer.Clear();
                _doorsLeftOpen.Clear();
                _grid.Clear();
            }
            WorldCleared?.Invoke();
        }

        /// <summary>
        /// Calculates dead-reckoning projected coordinates given elapsed time and entity velocity.
        /// Standard FFXI player run speed (Speed = 50) corresponds to 5.0 yalms/sec (0.1 yalm/s per unit).
        /// </summary>
        public static Vector3 ProjectPosition(WorldEntity entity, TimeSpan elapsed)
        {
            ArgumentNullException.ThrowIfNull(entity);
            if (entity.Speed == 0 || elapsed <= TimeSpan.Zero)
            {
                return entity.Position;
            }

            // Units: Speed * 0.1 yalms/sec
            float speedYalmsPerSec = entity.Speed * 0.1f;
            float distance = speedYalmsPerSec * (float)elapsed.TotalSeconds;

            var fwd = WorldEntity.ForwardOf(entity.HeadingRadians);
            return new Vector3(entity.Position.X + (fwd.X * distance), entity.Position.Y, entity.Position.Z + (fwd.Y * distance));
        }

        /// <summary>
        /// Executes a dead-reckoning extrapolation cycle across all active entities in the world,
        /// updating their positions according to their velocity, heading, and the elapsed time interval.
        /// Records cycle duration telemetry to the Performance tracker.
        /// </summary>
        /// <param name="elapsed">The elapsed simulation time since the last update tick.</param>
        /// <param name="updateSpatialGrid">Whether to update spatial hash grid cell positions for moved entities.</param>
        /// <returns>The number of active entities evaluated during the cycle.</returns>
        public int ExtrapolateAll(TimeSpan elapsed, bool updateSpatialGrid = false)
        {
            long startTicks = Stopwatch.GetTimestamp();
            int evaluatedCount = 0;
            try
            {
                WorldEntity[] entities = GetAllEntities();
                evaluatedCount = entities.Length;

                for (int i = 0; i < entities.Length; i++)
                {
                    var entity = entities[i];
                    if (entity.Speed > 0 && elapsed > TimeSpan.Zero)
                    {
                        var newPos = ProjectPosition(entity, elapsed);
                        entity.Position = newPos;

                        if (updateSpatialGrid)
                        {
                            _grid.InsertOrUpdate(entity);
                        }
                    }
                }

                return evaluatedCount;
            }
            finally
            {
                long elapsedTicks = Stopwatch.GetTimestamp() - startTicks;
                _performance.DeadReckoning.RecordCycle(evaluatedCount, elapsedTicks);
            }
        }

        /// <summary>
        /// Benchmarks dead-reckoning cycle performance across a specified number of simulation iterations.
        /// </summary>
        public DeadReckoningBenchmarkResult BenchmarkDeadReckoning(int iterations, TimeSpan elapsed, bool updateSpatialGrid = false)
        {
            if (iterations <= 0) throw new ArgumentOutOfRangeException(nameof(iterations), "Iterations must be positive.");

            WorldEntity[] entities = GetAllEntities();
            int entityCount = entities.Length;
            double[] cycleMicroseconds = new double[iterations];

            long totalStartTicks = Stopwatch.GetTimestamp();

            for (int i = 0; i < iterations; i++)
            {
                long cycleStartTicks = Stopwatch.GetTimestamp();

                for (int j = 0; j < entities.Length; j++)
                {
                    var entity = entities[j];
                    if (entity.Speed > 0 && elapsed > TimeSpan.Zero)
                    {
                        var newPos = ProjectPosition(entity, elapsed);
                        entity.Position = newPos;

                        if (updateSpatialGrid)
                        {
                            _grid.InsertOrUpdate(entity);
                            // Execute localized radius query to benchmark spatial lookup pipeline
                            _grid.GetEntitiesInRadius(newPos, 15.0f);
                        }
                    }
                }

                long cycleElapsedTicks = Stopwatch.GetTimestamp() - cycleStartTicks;
                double cycleUs = (double)cycleElapsedTicks * 1_000_000.0 / Stopwatch.Frequency;
                cycleMicroseconds[i] = cycleUs;
                _performance.DeadReckoning.RecordCycle(entityCount, cycleElapsedTicks);
            }

            long totalElapsedTicks = Stopwatch.GetTimestamp() - totalStartTicks;
            double totalElapsedMs = (double)totalElapsedTicks * 1000.0 / Stopwatch.Frequency;

            Array.Sort(cycleMicroseconds);
            double minUs = cycleMicroseconds[0];
            double maxUs = cycleMicroseconds[^1];

            double sumUs = 0;
            for (int i = 0; i < cycleMicroseconds.Length; i++) sumUs += cycleMicroseconds[i];
            double avgUs = sumUs / iterations;

            int p95Idx = Math.Min(iterations - 1, (int)Math.Floor(iterations * 0.95));
            int p99Idx = Math.Min(iterations - 1, (int)Math.Floor(iterations * 0.99));
            double p95Us = cycleMicroseconds[p95Idx];
            double p99Us = cycleMicroseconds[p99Idx];

            double totalSeconds = totalElapsedMs / 1000.0;
            double throughput = totalSeconds > 0 ? (entityCount * (double)iterations) / totalSeconds : 0;

            return new DeadReckoningBenchmarkResult(
                Iterations: iterations,
                EntityCount: entityCount,
                TotalElapsedMilliseconds: totalElapsedMs,
                MinCycleMicroseconds: minUs,
                MaxCycleMicroseconds: maxUs,
                AvgCycleMicroseconds: avgUs,
                P95CycleMicroseconds: p95Us,
                P99CycleMicroseconds: p99Us,
                ThroughputEntitiesPerSecond: throughput
            );
        }

        /// <summary>
        /// Populates this world state with synthetic entities for simulation testing and benchmarks.
        /// </summary>
        public void PopulateSyntheticEntities(int entityCount)
        {
            var rand = new Random(42);

            for (uint i = 1; i <= (uint)entityCount; i++)
            {
                var type = (i % 3) switch
                {
                    0 => EntityType.Player,
                    1 => EntityType.Monster,
                    _ => EntityType.Npc
                };

                var entity = new WorldEntity(i, (ushort)i, type)
                {
                    Name = $"Synthetic_{i}",
                    Position = new Vector3(
                        (float)(rand.NextDouble() * 500.0 - 250.0),
                        0f,
                        (float)(rand.NextDouble() * 500.0 - 250.0)
                    ),
                    Direction = (byte)rand.Next(0, 256),
                    Speed = (byte)(i % 5 == 0 ? 0 : 50) // 80% moving at speed 50
                };
                UpsertEntity(entity);
            }
        }

        /// <summary>
        /// Executes a synthetic load benchmark by populating the world with the specified number of entities
        /// and running multiple dead-reckoning cycle iterations.
        /// </summary>
        public static DeadReckoningBenchmarkResult BenchmarkSyntheticEntities(int entityCount, int iterations, TimeSpan elapsed)
        {
            var testWorld = new WorldState();
            testWorld.PopulateSyntheticEntities(entityCount);
            return testWorld.BenchmarkDeadReckoning(iterations, elapsed, updateSpatialGrid: true);
        }
    }

    /// <summary>
    /// A zone routine the server asked to play (S2C 0x039 map scheduler): the routine's FourCC, the zone it was sent in,
    /// and the caster and target server ids (0 when the server names no entity, as LandSandBoat's zone-in schedulers do).
    /// </summary>
    /// <summary>
    /// A zone routine the server (S2C 0x039) or an event (0x2D / 0x60 sub 2; 0x51 with <paramref name="Stop"/>) asked the
    /// viewport to play or end, with the two actors it names (0 = none / the player).
    /// </summary>
    public readonly record struct MapSchedulerRequest(ushort ZoneId, string Routine, uint CasterServerId, uint TargetServerId, bool Stop = false);

    /// <summary>
    /// A sound generator <paramref name="Generator"/> that a zone routine of <paramref name="Directory"/> started on
    /// <paramref name="CasterServerId"/> / <paramref name="TargetServerId"/> (0 = none), for the audio side; with
    /// <paramref name="Stop"/>, one that a routine killed or stopped (#1476).
    /// </summary>
    public sealed record ZoneSoundRequest(string Directory, string Generator, uint CasterServerId, uint TargetServerId, bool Stop = false)
    {
        /// <summary>The zone the request was queued in (set by <see cref="WorldState.PostZoneSound"/>).</summary>
        public ushort ZoneId { get; init; }
    }

    /// <summary>
    /// An effect the viewport plays on actor <paramref name="ActorServerId"/> toward <paramref name="TargetServerId"/>
    /// (#311): the effects of the actor's routine <paramref name="Routine"/> (an S2C 0x038 actor scheduler or an event's
    /// 0x2C, #750: the model's own generators, target-side ones on the target, and the shared <c>ROM/0/0</c> routine of
    /// that name), or of the presentation file <paramref name="Asset"/> (an S2C 0x03A magic scheduler).
    /// </summary>
    public sealed record ActorEffectRequest(uint ActorServerId, uint TargetServerId, string Routine, Animation.ActionAsset? Asset = null)
    {
        /// <summary>The zone the request was queued in (set by <see cref="WorldState.PostActorEffect"/>).</summary>
        public ushort ZoneId { get; init; }

        /// <summary>When it was queued (<see cref="ActorColorTrack.Now"/> seconds, set by <see cref="WorldState.PostActorEffect"/>).</summary>
        public double PostedAt { get; init; }

        /// <summary>
        /// Whether the actor plays its model's own <see cref="Routine"/> as a motion as well (not an event motion bank's of
        /// that name): its model's own generators then come with the motion, on the routine's clock and with those of the
        /// routines it links (<c>ActionEffectTracker</c>, #710 round 5), so the viewport plays only the shared <c>ROM/0/0</c>
        /// routine of that name. Started twice, a one-burst generator would emit twice.
        /// </summary>
        public bool PlaysAsMotion { get; init; }

        /// <summary>
        /// Whether an event's 0x2C asked for it (#750) rather than the server. The event has already put the shared
        /// routine's colour commands on the actor (<c>kesu</c> fades it out), so that the end of the event can take them off
        /// again, and of the model's own generators only those that end by themselves start: no kill routine runs on an
        /// actor's effects, so one that emits until killed (an <c>efon</c> an <c>efof</c> would stop) would never stop.
        /// </summary>
        public bool FromEvent { get; init; }
    }
}

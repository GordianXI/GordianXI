// src/Gordian.App/Audio/GameAudioService.cs
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Gordian.App.Services;
using Gordian.Engine.Audio;
using Gordian.Core.Animation;
using Gordian.Core.Diagnostics;
using Gordian.Engine.Ui.Lobby;
using Gordian.Engine.Graphics;
using Gordian.Core.Network;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Models;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Gordian.Core.World;

namespace Gordian.App.Audio
{
    /// <summary>
    /// The application's sound: one audio device and mixer shared by every viewport, following the session of the
    /// viewport that last claimed it (<see cref="Claim"/>; with multi-boxing only the focused character is heard). Each
    /// frame the owning viewport calls <see cref="Update"/>, which picks the music, the zone's ambient loop and the
    /// listener; the sound effect entry points (<see cref="PlayEffect"/>) can be called from any thread.
    /// </summary>
    public sealed class GameAudioService : IDisposable
    {
        /// <summary>Crossfade between ambient loops (provisional).</summary>
        public const float AmbientFadeSeconds = 2f;

        private static readonly Lazy<GameAudioService> _instance = new(() => new GameAudioService(), LazyThreadSafetyMode.ExecutionAndPublication);
        private static volatile bool _created;

        private readonly AudioEngine _engine;

        /// <summary>The engine every sound plays through (the cutscene capture taps its mix).</summary>
        public AudioEngine Engine => _engine;
        // Replaced together when the app switches FFXI installs (#665, UseResources); read once per use.
        private volatile SoundLibrary? _library;
        private volatile ResourceManager? _resources;
        private readonly MusicVoicePool _musicPool;
        private readonly MusicDirector _idleMusic;
        private readonly Dictionary<CharacterSession, MusicDirector> _directors = new();
        private readonly List<CharacterSession> _musicSessions = new();
        private readonly List<CharacterSession> _goneSessions = new();
        private readonly ZoneEmitterAudio _emitters;
        private volatile IReadOnlyList<ZoneSoundEmitter>? _pendingEmitters;
        private object? _owner;
        private CharacterSession? _session;
        private ushort _zoneId;
        private volatile ZoneSoundTable _zoneSounds = ZoneSoundTable.Empty;
        private int _zoneLoadToken;
        private int _ambientSound;
        private int _ambientHandle;
        private int _ambientToken;
        private readonly FootstepTracker _footsteps = new();
        private readonly System.Collections.Generic.List<FootstepEvent> _steps = new();
        private Vector3 _listenerPosition;
        private int _appliedMusicVolume = -1;
        private int _eventVolumeVersion = -1;
        private int _appliedEffectsVolume = -1;
        private int _controlVersion = -1;
        private volatile bool _heardIsPreferred;
        private readonly Dictionary<CharacterSession, Action<Gordian.Core.Network.Packets.ChatMessage>> _tellHandlers = new();

        private GameAudioService()
        {
            _resources = AppResourceManager.Instance;
            _engine = new AudioEngine();
            _library = BuildLibrary(_resources);

            _musicPool = new MusicVoicePool(_engine.Mixer, id => _library?.OpenMusic(id));
            _idleMusic = new MusicDirector(_engine.Mixer, _musicPool) { Heard = false };
            _emitters = new ZoneEmitterAudio(_engine.Mixer, id => _library?.GetEffectAsync(id) ?? Task.FromResult<PcmClip?>(null));
            Gordian.Engine.Events.EventDialogController.MusicReady = () => !_engine.IsAvailable || Music.IsSettled;

            // Tell cues come from every session (#265: the cue of a character not heard can be let through).
            SessionRegistry.Default.SessionRegistered += (_, s) => WatchTells(s);
            SessionRegistry.Default.SessionUnregistered += (_, s) => UnwatchTells(s);
            foreach (CharacterSession s in SessionRegistry.Default.ActiveSessions)
            {
                WatchTells(s);
            }

            _created = true;
        }

        private static SoundLibrary? BuildLibrary(ResourceManager? resources)
        {
            if (resources is null) return null;
            VfsSoundResolver resolver = new(resources);
            var library = new SoundLibrary(new FfxiSoundLocator(resources.GameDirectory, resolver.Resolve));
            if (!library.Locator.HasRoots)
            {
                GordianLog.Warn(LogCategories.Audio, $"No sound folders under '{resources.GameDirectory}'.");
            }
            return library;
        }

        /// <summary>
        /// The app switched FFXI installs (#665): sounds come from <paramref name="resources"/> from now on. Does nothing
        /// when the service was never created (it reads the new install when it is). A switch happens only with every
        /// viewport closed, so nothing is playing: each closed viewport released the sound.
        /// </summary>
        public static void UseResourcesIfCreated(ResourceManager? resources)
        {
            if (_created) _instance.Value.UseResources(resources);
        }

        private void UseResources(ResourceManager? resources)
        {
            _resources = resources;
            _library = BuildLibrary(resources);
            Interlocked.Increment(ref _zoneLoadToken);
            _zoneSounds = ZoneSoundTable.Empty;
            _zoneId = 0;
            GordianLog.Info(LogCategories.Audio, $"Sounds now come from '{resources?.GameDirectory ?? "(no install)"}'.");
        }

        /// <summary>The shared service, created on first use.</summary>
        public static GameAudioService Instance => _instance.Value;

        /// <summary>Disposes the service if it was ever created (app exit).</summary>
        public static void Shutdown()
        {
            if (_created)
            {
                _instance.Value.Dispose();
            }
        }

        /// <summary>Releases <paramref name="owner"/> without creating the service.</summary>
        public static void ReleaseIfCreated(object owner)
        {
            if (_created)
            {
                _instance.Value.Release(owner);
            }
        }

        /// <summary>The mixer.</summary>
        public AudioMixer Mixer => _engine.Mixer;

        /// <summary>
        /// The heard character's music director (the debug override goes through it); an idle one while no character is
        /// heard. Every logged-in character has its own (<see cref="UpdateMusic"/>).
        /// </summary>
        public MusicDirector Music
        {
            get
            {
                CharacterSession? heard = Session;
                lock (_directors)
                {
                    return heard is not null && _directors.TryGetValue(heard, out MusicDirector? director) ? director : _idleMusic;
                }
            }
        }

        /// <summary>The current zone's sound pointers (empty until loaded).</summary>
        public ZoneSoundTable ZoneSounds => _zoneSounds;

        /// <summary>The session being heard.</summary>
        public CharacterSession? Session => Volatile.Read(ref _session);

        /// <summary>
        /// Makes <paramref name="owner"/> (a viewport whose window was activated) the one whose session is heard, unless
        /// the multi-box policy (#265) prefers the character heard now: then focus does not take the sound away from it.
        /// </summary>
        public void Claim(object owner)
        {
            if (_heardIsPreferred && SoundControls.Current.MultiBoxPolicy != MultiBoxSoundPolicy.FocusedWindow)
            {
                return;
            }

            Volatile.Write(ref _owner, owner);
        }

        /// <summary>Whether <paramref name="owner"/> is heard; the first caller claims an unowned service.</summary>
        public bool IsOwner(object owner)
        {
            object? current = Volatile.Read(ref _owner);
            if (current is null)
            {
                Interlocked.CompareExchange(ref _owner, owner, null);
                current = Volatile.Read(ref _owner);
            }

            return ReferenceEquals(current, owner);
        }

        /// <summary>Releases ownership when a viewport closes, silencing its session.</summary>
        public void Release(object owner)
        {
            if (Interlocked.CompareExchange(ref _owner, null, owner) == owner)
            {
                _heardIsPreferred = false;
                DetachSession(_session);
                Volatile.Write(ref _session, null);
                SilenceMusic(1f);
                StopAmbient(1f);
                _emitters.StopAll(1f);
                _zoneId = 0;
            }
        }

        /// <summary>
        /// Per-frame update from the owning viewport's render loop: the listener (camera), the zone, music and ambience.
        /// <paramref name="listenerIndoors"/>: the floor under the camera links a sub-environment (a cave, a tunnel, a house),
        /// where the zone's indoor ambient loop plays (#1026); null while that is not known yet (the zone not shown), which
        /// holds the ambient loop back.
        /// </summary>
        public void Update(object owner, CharacterSession? session, ViewportCamera camera, double deltaSeconds, bool? listenerIndoors) =>
            Update(owner, session, camera, deltaSeconds, titleMusic: false, listenerIndoors);

        private void Update(object owner, CharacterSession? session, ViewportCamera camera, double deltaSeconds, bool titleMusic, bool? listenerIndoors = null)
        {
            // The multi-box policy (#265): a viewport showing the preferred character takes the sound.
            SoundControlSettings controls = SoundControls.Current;
            bool preferred = session is not null && SoundControls.IsPreferred(controls,
                ReferenceEquals(session, SessionRegistry.Default.PrimaryRenderingSession));
            if (preferred && !_heardIsPreferred)
            {
                Volatile.Write(ref _owner, owner);
            }

            if (!IsOwner(owner))
            {
                return;
            }

            _heardIsPreferred = preferred;
            _titleWanted = titleMusic && session is null;
            ApplyControls(controls);

            if (!ReferenceEquals(session, _session))
            {
                SwitchSession(session);
            }

            UpdateMusic(session, deltaSeconds);
            if (session is null)
            {
                // The lobby (or the black screen on the way to it): its own volume, from the lobby Config window (#554).
                if (titleMusic) ApplyVolumes(LobbyVolume, LobbyVolume);
                return;
            }

            WorldState world = session.World;
            ApplyVolumes(session.ActionService.UiSettings);
            ApplyEventVolumes(world.EventSoundVolumes);
            UpdateListener(camera);
            ushort zone = world.MapZoneId;
            if (zone != _zoneId)
            {
                _zoneId = zone;
                LoadZoneSounds(zone);
                StopAmbient(0.5f);
                _emitters.SetEmitters(Array.Empty<ZoneSoundEmitter>());
                _zoneSoundSources = Array.Empty<ZoneSoundEmitter>();
                _doorStatuses.Clear();
                // A new zone is a new set of actors (#579), as a session switch is (#377): nothing carries over from the last one.
                _actionSounds.Clear();
                StopAllHeldSounds();
                _footsteps.Clear();
            }

            float hour = world.GetTimeOfDayHours(DateTime.UtcNow);
            if (listenerIndoors is { } indoors) UpdateAmbient(world.WeatherId, hour, indoors);
            UpdateFootsteps(world, session.LocalPlayer.ServerId);
            UpdateActionSounds(world);
            PlaySceneSounds(session.Events.Presentation);
            if (Interlocked.Exchange(ref _pendingEmitters, null) is { } loaded)
            {
                _emitters.SetEmitters(loaded);
                _zoneSoundSources = loaded;
            }
            PlayZoneRoutineSounds(world, zone);
            PlayDoorSounds(world);

            _emitters.Update(_listenerPosition, hour / 24f, _zoneSounds.GeneratorWeather(world.WeatherId));
        }

        /// <summary>
        /// Per-frame update from a viewport that shows no world: the character lobby, or the black screen between a Log Out
        /// and the lobby (#368). The zone's music, ambience, zone sounds and the last character's sound effects fade out.
        /// With <paramref name="titleMusic"/> (the lobby's screens, #378) the title music plays (<see cref="TitleMusicChoice"/>),
        /// creating the service on a first launch; without it (the black screen, a character entering the world) the title
        /// music fades out and nothing is created. Does nothing while another viewport is heard.
        /// </summary>
        public static void UpdateWithoutWorld(object owner, ViewportCamera camera, double deltaSeconds, bool titleMusic)
        {
            if (titleMusic || _created)
            {
                _instance.Value.Update(owner, null, camera, deltaSeconds, titleMusic);
            }
        }

        /// <summary>
        /// The lobby's Title Music choice (#378), set from the client-wide lobby settings (LobbySettingsStore) by the lobby Config window
        /// (#554). A change while the title music plays switches to the new song at once (the same track keeps playing).
        /// </summary>
        public static LobbyTitleMusic TitleMusicChoice { get; set; } = LobbyTitleMusic.Latest;

        /// <summary>
        /// The lobby Config window's "Title Music and Sound Effects Volume" (0-100, #554): while the lobby is up (no
        /// character heard) the music and sound effect buses play at it, as a character's config-page volumes drive them in
        /// game. The next character heard puts its own volumes back.
        /// </summary>
        public static int LobbyVolume
        {
            get => Volatile.Read(ref _lobbyVolume);
            set => Volatile.Write(ref _lobbyVolume, Math.Clamp(value, 0, VolumeMix.SliderMax));
        }

        private static int _lobbyVolume = VolumeMix.SliderMax;

        /// <summary>The title music fades in over this when the lobby opens (provisional).</summary>
        public const float TitleFadeInSeconds = 1f;

        /// <summary>The title music fades out over this when a character enters the world or the lobby closes (provisional).</summary>
        public const float TitleFadeOutSeconds = 1.5f;

        private readonly object _titleOwner = new();
        private readonly Random _titleRandom = new();
        private bool _titleWanted;
        private int _titleTrack;
        private LobbyTitleMusic _titleChoice;

        /// <summary>
        /// Holds the title track while the lobby wants it (the pool plays it as the heard track while no character is),
        /// and lets it go, fading, when the lobby stops wanting it. A Random choice is drawn once per lobby visit.
        /// </summary>
        private void UpdateTitleMusic(bool wanted)
        {
            if (wanted && _titleTrack != 0 && _titleChoice != TitleMusicChoice)
            {
                // The Config window chose another song (#554): it plays from the moment it is confirmed, as retail's does
                // (PR #930); a choice on the same track (Latest and song 6 are both 34) keeps it playing.
                _titleChoice = TitleMusicChoice;
                int track = TitleMusic.Track(_titleChoice, _titleRandom);
                if (track != _titleTrack)
                {
                    _musicPool.Release(_titleOwner, _titleTrack, TitleFadeOutSeconds);
                    _titleTrack = track;
                    _musicPool.Acquire(_titleOwner, _titleTrack);
                    GordianLog.Info(LogCategories.Audio, $"Title music: track {_titleTrack} ({_titleChoice}).");
                }
            }
            if (wanted && _titleTrack == 0)
            {
                _titleChoice = TitleMusicChoice;
                _titleTrack = TitleMusic.Track(_titleChoice, _titleRandom);
                _musicPool.Acquire(_titleOwner, _titleTrack);
                GordianLog.Info(LogCategories.Audio, $"Title music: track {_titleTrack} ({TitleMusicChoice}).");
            }
            else if (!wanted && _titleTrack != 0)
            {
                _musicPool.Release(_titleOwner, _titleTrack, TitleFadeOutSeconds);
                _titleTrack = 0;
            }
        }

        /// <summary>
        /// Moves the sound to another session (or to none: <see cref="UpdateWithoutWorld"/>). Everything the last
        /// one was playing fades: ambience, zone sounds, scene sounds and sound effects. The music is not stopped: each
        /// character's director keeps its track playing, and <see cref="UpdateMusic"/> crossfades to the new one's (or keeps
        /// playing when both are on the same track).
        /// The trackers forget their actors and the new session's pending scene sounds are dropped, so a switch plays only
        /// what happens after it (#377): each session has its own world, whose actors would otherwise all look new.
        /// </summary>
        private void SwitchSession(CharacterSession? session)
        {
            DetachSession(_session);
            Volatile.Write(ref _session, session);
            AttachSession(session);
            StopAmbient(1f);
            _emitters.StopAll(1f);
            StopSceneLoops(1f);
            _engine.Mixer.StopCategory(AudioCategory.Effects, 0.5f);
            _actionSounds.Clear();
            StopAllHeldSounds();
            _footsteps.Clear();
            _zoneId = 0;
            if (session is not null)
            {
                var presentation = session.Events.Presentation;
                _sceneSoundResets = presentation.SoundResets;
                _sceneSounds.Clear();
                presentation.TakeDueSounds(_sceneSounds);
                _sceneSounds.Clear();
            }
        }

        /// <summary>
        /// Music for every logged-in character (round 2 of #368 / #377): each has its own <see cref="MusicDirector"/>, updated
        /// every frame from its own situation whether it is heard or not, and holding its track in the shared
        /// <see cref="MusicVoicePool"/>. Only <paramref name="heard"/>'s director is audible; the others play silently, so a
        /// switch resumes a character's music where it is (characters on the same track share one voice and the music simply
        /// continues; otherwise a short crossfade). With no character heard (the lobby) every track fades to silence, and a
        /// character that logs out lets its track go.
        /// </summary>
        private void UpdateMusic(CharacterSession? heard, double deltaSeconds)
        {
            _musicSessions.Clear();
            _musicSessions.AddRange(SessionRegistry.Default.ActiveSessions);
            if (heard is not null && !_musicSessions.Contains(heard))
            {
                _musicSessions.Add(heard);
            }

            lock (_directors)
            {
                _goneSessions.Clear();
                foreach (CharacterSession known in _directors.Keys)
                {
                    if (!_musicSessions.Contains(known))
                    {
                        _goneSessions.Add(known);
                    }
                }

                foreach (CharacterSession gone in _goneSessions)
                {
                    _directors[gone].StopAll(1f);
                    _directors.Remove(gone);
                }

                foreach (CharacterSession s in _musicSessions)
                {
                    if (!_directors.TryGetValue(s, out MusicDirector? director))
                    {
                        director = new MusicDirector(_engine.Mixer, _musicPool) { Heard = false };
                        _directors[s] = director;
                    }

                    director.Heard = ReferenceEquals(s, heard);
                }
            }

            UpdateTitleMusic(heard is null && _titleWanted);
            if (heard is null)
            {
                _musicPool.SetAudible(_titleTrack, 1f, TitleFadeInSeconds);
            }

            DateTime now = DateTime.UtcNow;
            foreach (CharacterSession s in _musicSessions)
            {
                MusicDirector? director;
                lock (_directors)
                {
                    _directors.TryGetValue(s, out director);
                }

                if (director is null)
                {
                    continue;
                }

                WorldState world = s.World;
                var context = new MusicContext(MusicStatus(s.LocalPlayer.ServerStatus, s.LocalPlayer.IsDead, s.Combat.IsEngaged), s.Party.Members.Count > 1,
                    world.GetTimeOfDayHours(now));
                director.Update(world.Music, context, deltaSeconds);
            }
        }

        /// <summary>Makes every character's music silent (no viewport heard); their tracks keep their places.</summary>
        private void SilenceMusic(float fadeSeconds)
        {
            lock (_directors)
            {
                foreach (MusicDirector director in _directors.Values)
                {
                    director.Heard = false;
                }
            }

            _musicPool.SetAudible(0, fadeSeconds, 0f);
        }

        /// <summary>Near / far range of footsteps (provisional).</summary>
        public static readonly (float Near, float Far) FootstepRange = (4f, FootstepTracker.HearingRange);

        /// <summary>
        /// The footstep digits of an actor: a character's feet item, else a creature's own model DAT (xi-tools
        /// <c>docs/sounds/footsteps.md</c> §3), shared with the footprints (<see cref="FootwearCache"/>).
        /// </summary>
        private FootwearInfo FootwearOf(WorldEntity entity) => FootwearCache.Shared.Of(entity, _resources);

        /// <summary>Range of a cutscene sound command played at its actor (provisional; generators carry their own range).</summary>
        public static readonly (float Near, float Far) SceneSoundRange = (15f, 60f);

        private readonly List<Gordian.Engine.Events.EventPresentation.SceneSound> _sceneSounds = new();
        private readonly SoundHandles<(int FileId, string Generator)> _sceneLoops = new();
        private int _sceneSoundResets;

        /// <summary>
        /// Plays the cutscene's routine sounds as they come due. Sound commands: global ones (0x60, 0x4A, 0x53) centred,
        /// 0x0A / 0x0B at the task's actor. Sound generators: at the task's actor with their own 0x4C range (the lightning of
        /// Port Jeuno 324 is authored with far = 3000, so it is heard from anywhere: with a fixed 60-yalm range it was
        /// silent, in-game round 3). A generator whose file loops keeps playing until the generator is killed (0x1E / 0x3F),
        /// its spawn duration runs out, or the event ends.
        /// </summary>
        private readonly Dictionary<uint, bool> _doorStatuses = new();
        /// <summary>Refilled by <c>ZoneDoors.DoorEntities</c> on each update (#724).</summary>
        private readonly Dictionary<string, WorldEntity> _doorScratch = new(StringComparer.Ordinal);

        /// <summary>
        /// Plays a door's own open / close sound when its entity's status turns to open (8) or leaves it, at the door, as
        /// its <c>open</c> / <c>clos</c> routine does (<see cref="ZoneSoundTable.DoorRoutineSounds"/>; round 5 E2: no door made a
        /// sound). A door first seen plays nothing.
        /// </summary>
        private void PlayDoorSounds(WorldState world)
        {
            var sounds = _zoneSounds.DoorRoutineSounds;
            if (sounds.Count == 0) return;
            foreach (var (doorId, door) in Gordian.Core.World.Collision.ZoneDoors.DoorEntities(world, _doorScratch))
            {
                bool open = Gordian.Core.World.Collision.ZoneDoors.StatusOf(door) == Gordian.Core.World.Collision.ZoneDoors.StatusOpen;
                bool seen = _doorStatuses.TryGetValue(door.ServerId, out bool wasOpen);
                _doorStatuses[door.ServerId] = open;
                if (!seen || wasOpen == open || !sounds.TryGetValue(doorId, out var doorSounds)) continue;
                int soundId = open ? doorSounds.OpenSound : doorSounds.CloseSound;
                if (soundId == 0) continue;
                float far = doorSounds.Far > 0f ? doorSounds.Far : 30f;
                PlayEffect(soundId, AudioCategory.Zone, 1f, new AudioEmitter(door.Position, doorSounds.Near, far));
            }
        }

        private IReadOnlyList<ZoneSoundEmitter> _zoneSoundSources = Array.Empty<ZoneSoundEmitter>();
        private readonly List<ZoneSoundRequest> _zoneSoundRequests = new();

        /// <summary>
        /// Plays the sound generators zone routines started (round 4 E2: a door's <c>stat</c> starts <c>se01</c>; before, the
        /// sounds a routine starts were never played, only the zone's auto-running ones): once, at the generator's place, or,
        /// for one that rides an actor (Alzadaal's door sounds are ZoneActor0xA), at the routine's entity plus the
        /// generator's offset.
        /// </summary>
        private void PlayZoneRoutineSounds(WorldState world, ushort zone)
        {
            _zoneSoundRequests.Clear();
            world.TakeZoneSounds(zone, _zoneSoundRequests);
            foreach (var request in _zoneSoundRequests)
            {
                ZoneSoundEmitter? source = null;
                foreach (var candidate in _zoneSoundSources)
                {
                    if (!string.Equals(candidate.Name, request.Generator, StringComparison.OrdinalIgnoreCase) || !candidate.IsReachedFrom(request.Directory)) continue;
                    // The nearest directory wins (the routine's own before its parents').
                    if (source == null || candidate.Directory.Length > source.Directory.Length) source = candidate;
                }
                if (source == null) continue;
                Vector3 position = source.Position;
                uint actor = new Gordian.Engine.Graphics.ZoneRoutineActors(request.CasterServerId, request.TargetServerId).ActorFor(source.AttachType);
                if (actor != 0)
                {
                    if (!world.TryGetByServerId(actor, out var entity)) continue;
                    position = entity.Position + source.Position;
                }
                PlayEffect(source.SoundId, AudioCategory.Zone, 1f, new AudioEmitter(position, source.Near, source.Far));
            }
        }

        private void PlaySceneSounds(Gordian.Engine.Events.EventPresentation presentation)
        {
            int resets = presentation.SoundResets;
            if (resets != _sceneSoundResets)
            {
                _sceneSoundResets = resets;
                StopSceneLoops(0.5f);
            }

            _sceneSounds.Clear();
            presentation.TakeDueSounds(_sceneSounds);
            foreach (var sound in _sceneSounds)
            {
                var key = (sound.FileId, sound.Generator);
                if (sound.Opcode == 0x1E)
                {
                    StopHandles(_sceneLoops.Stop(key), 0.3f);
                    continue;
                }

                AudioEmitter? emitter;
                if (sound.Opcode is 0x60 or 0x4A or 0x53)
                {
                    emitter = null;
                }
                else if (sound.Opcode == 0x02 && sound.Far > 0f)
                {
                    emitter = new AudioEmitter(sound.Origin, Math.Clamp(sound.Near, 0f, sound.Far), sound.Far);
                }
                else
                {
                    emitter = new AudioEmitter(sound.Origin, SceneSoundRange.Near, SceneSoundRange.Far);
                }

                if (sound.Opcode != 0x02)
                {
                    PlayEffect(sound.SoundId, AudioCategory.Effects, 1f, emitter);
                    continue;
                }

                _ = PlaySceneGenerator(key, sound.SoundId, emitter, sound.Duration);
            }
        }

        private async Task PlaySceneGenerator((int FileId, string Generator) key, int soundId, AudioEmitter? emitter, double seconds)
        {
            var ticket = _sceneLoops.Begin(key);
            // loop: null keeps the file's own looping: a looped file loops, a one-shot plays once.
            int handle = await PlayEffectAsync(soundId, AudioCategory.Effects, 1f, emitter, loop: null).ConfigureAwait(false);
            if (handle == 0)
            {
                return;
            }

            // The generator started again replaces its last sound; one killed while this decoded stops it.
            StopHandles(_sceneLoops.Add(ticket, handle, replace: true), 0.3f);
            if (seconds > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
                _sceneLoops.Forget(key, handle);
                _engine.Mixer.Stop(handle, 0.3f);
            }
        }

        private void StopSceneLoops(float fadeSeconds) => StopHandles(_sceneLoops.StopAll(), fadeSeconds);

        private void StopHandles(IReadOnlyList<int> handles, float fadeSeconds)
        {
            foreach (int handle in handles)
            {
                _engine.Mixer.Stop(handle, fadeSeconds);
            }
        }
        /// <summary>
        /// Near / far range of combat and action sounds (#875): no full-volume zone, a linear fade from the listener to
        /// silence at 28.2 yalms (distance from the camera to the actor's feet). Fitted with <see cref="ActionSoundGain"/>
        /// to the retail client under Wine on local LSB (West Sarutabaruta, 2026-12-08: a caster straight ahead of a
        /// first-person listener at 1.5-25 yalms, chant 5032 and release 5017 matched per ear against their files): within
        /// 0.6 dB from 2.5 to 25 yalms; nothing at 30. Before, full volume within 5 yalms and silent at 30. Those sounds'
        /// generators carry no range (0); a sound command with a shorter one of its own falls off sooner
        /// (<see cref="ActionSoundRangeFor"/>, #1160).
        /// </summary>
        public static readonly (float Near, float Far) ActionSoundRange = (0f, 28.2f);

        /// <summary>
        /// A sound command whose own range (<see cref="RoutineSoundCue.Range"/>) is under this many yalms falls off over that
        /// range (<see cref="ActionSoundRangeFor"/>); a range of 0 or of this and more takes <see cref="ActionSoundRange"/>,
        /// which is <see cref="ShortRangeFarFactor"/> of it.
        /// </summary>
        public const float ShortRangeLimit = 30f;

        /// <summary>The share of a short range (<see cref="ShortRangeLimit"/>) a sound keeps its full level to (#1160).</summary>
        public const float ShortRangeNearFactor = 0.22f;

        /// <summary>The share of a short range (<see cref="ShortRangeLimit"/>) at which a sound is silent (#1160).</summary>
        public const float ShortRangeFarFactor = 0.94f;

        /// <summary>
        /// The near / far range of an action sound with sound-command range <paramref name="range"/> (#1160): under
        /// <see cref="ShortRangeLimit"/>, full level (<see cref="ActionSoundGain"/>) to 0.22 of it and silent at 0.94 of it;
        /// otherwise <see cref="ActionSoundRange"/>. Measured on the synthesis effects' sound commands (range 10: Ice, file
        /// 4933, sounds 11060-11062) on the retail client under Wine on local LSB (Bastok Markets, 2026-12-12): another
        /// crafter straight ahead of a first-person listener at 2.6 / 4.6 / 6.6 / 8.5 yalms (eye to feet) played them at
        /// -3.8 / -6.6 / -11.2 / -21.6 dB per ear against the file, silent from 11; the own crafter at 1.0 yalms -3.0; a
        /// third-person camera posed at 2.0 / 6.0 yalms -3.2 / -9.8. The fit is a straight line in level, 0.897 of the file
        /// at the listener to silence at 9.41, held at <see cref="ActionSoundGain"/> inside 2.2 (within 0.3 dB). A range of
        /// 30 falls silent at 28.2 by the #875 fit, the same 0.94 of it; the near share is measured at 10 only (PROVISIONAL
        /// for the 15 and 20 some files carry). On <see cref="ActionSoundRange"/> GordianXI played the synthesis 8-12 dB above
        /// retail at a third-person camera's distance.
        /// </summary>
        public static (float Near, float Far) ActionSoundRangeFor(float range) =>
            range is > 0f and < ShortRangeLimit ? (ShortRangeNearFactor * range, ShortRangeFarFactor * range) : ActionSoundRange;

        /// <summary>
        /// The volume of every combat and action sound (#875): 0.685 (-3.3 dB) of the file's own level straight ahead at
        /// the listener, on the curve of <see cref="ActionSoundRange"/> (same evidence). GordianXI played them at 1, which
        /// at a third-person camera's distance put them 4-7 dB above retail and clipped a crowded fight (#685).
        /// </summary>
        public const float ActionSoundGain = 0.685f;

        /// <summary>
        /// How far a sound falls over its generator's particle life once the action kills the generator (#876, op 0x1E and
        /// the outgoing generator of 0x3F), in dB: it dies away in a straight line in dB, <see cref="KilledSoundDecayRate"/>.
        /// Retail under Wine on local LSB (2026-12-08): Yonin's first tone (42018, generator <c>2018</c>, life 160 frames,
        /// killed 2 ticks after it starts) falls 18.5 and 19.3 dB a second in two takes (the file's gain per 50 ms window), 50 dB
        /// over 2.67 s. The other kills of the #876 survey (2026-12-06 recordings) fit a fast fade over a short life: Sudden
        /// Lunge's <c>2157</c> / <c>2139</c> (life 20) and the dip at +2.75 s, Magic Hammer's <c>3074</c> (10), Dread Spikes'
        /// <c>se47</c> (20) and its 0.1 s notch, Upheaval's <c>2043</c> (1: a cut). The lives in the install run from 1 to 200
        /// frames on the 589 action sound generators their own files kill; 161 of the 178 never killed have the default 60.
        /// </summary>
        public const float KilledSoundFadeDecibels = 50f;

        /// <summary>The fall of a killed generator's sound when its life is unknown (0): Yonin's, 19 dB a second.</summary>
        public const float KilledSoundDefaultDecibelsPerSecond = 19f;

        /// <summary>
        /// The dB per second a killed generator's sound falls: <see cref="KilledSoundFadeDecibels"/> over its life
        /// (<paramref name="lifeFrames"/>, 60 a second), or <see cref="KilledSoundDefaultDecibelsPerSecond"/> without one.
        /// </summary>
        public static float KilledSoundDecayRate(int lifeFrames) =>
            lifeFrames > 0 ? KilledSoundFadeDecibels * 60f / lifeFrames : KilledSoundDefaultDecibelsPerSecond;

        private ActionSoundTracker? _actionSoundTracker;

        /// <summary>
        /// The combat sound tracker, with the shared hit routines (#328) and the shared routines' sounds (#804: chants and
        /// releases) read from the game's <c>ROM/0/0</c>.
        /// </summary>
        private ActionSoundTracker _actionSounds => _actionSoundTracker ??= new ActionSoundTracker(
            sharedHitSounds: reaction =>
                _resources?.GetSharedHitRoutines()?.HitSounds(reaction.Category, reaction.Result, reaction.AttackerId) ?? Array.Empty<int>(),
            sharedSounds: routine => _resources?.GetSharedRoutineSounds()?.Of(routine) ?? Array.Empty<RoutineSoundCue>(),
            sharedPointer: name => _resources?.GetSharedRoutineSounds()?.Pointer(name) ?? 0,
            effectRoutineSounds: ActionMotionLibrary.Shared.GetEffectRoutineSounds);

        private readonly System.Collections.Concurrent.ConcurrentQueue<(Vector3 Position, IReadOnlyList<RoutineSoundCue> Cues, double Start)> _departed = new();

        /// <summary>
        /// A Trust is leaving (network thread, <see cref="Gordian.Engine.Animation.SchedulerPlayback.TrustDepartureStarted"/>): its
        /// departure sounds play from now where it stands, from the next audio update. They are read here, off the render
        /// thread: the first departure loads its spell effect file (922).
        /// </summary>
        private void OnTrustDepartureStarted(WorldEntity trust, EntityModel model)
        {
            var cues = ActionMotionLibrary.Shared.GetEffectRoutineSounds(model, ActionEffectTracker.DepartedRoutine);
            if (cues.Count > 0) _departed.Enqueue((trust.Position, cues, ActorColorTrack.Now));
        }

        /// <summary>
        /// How long a held sound fades out when the action holding it ends (#804: a chant's, as the release starts).
        /// Estimated from the rig (LSB, West Sarutabaruta, 2026-12-04, Carbuncle and Utsusemi casts): retail's chant sound is
        /// gone within about 0.1 s of the release flash's onset (0.1 s chunks matched against the chant file).
        /// </summary>
        public const float HeldSoundFadeSeconds = 0.1f;

        private readonly SoundHandles<(uint Actor, string Generator)> _heldSounds = new();

        /// <summary>The sounds of sound generators an action spawned and has not killed yet (#876), by actor and generator.</summary>
        private readonly SoundHandles<(uint Actor, string Generator)> _generatorSounds = new();

        /// <summary>
        /// Plays a sound an actor's action holds (#804: a chant's 25-second sound) and keeps its handle, so the end of the
        /// action stops it (<see cref="StopHeldSounds"/>). One whose action ended while it was being decoded stops at once.
        /// </summary>
        private async Task PlayHeldAsync((uint Actor, string Generator) key, int soundId, AudioEmitter emitter)
        {
            var ticket = _heldSounds.Begin(key);
            int handle = await PlayEffectAsync(soundId, AudioCategory.Effects, ActionSoundGain, emitter, loop: false).ConfigureAwait(false);
            if (handle != 0)
            {
                StopHandles(_heldSounds.Add(ticket, handle, replace: false), HeldSoundFadeSeconds);
            }
        }

        /// <summary>
        /// Plays a sound generator's sound (#876) and keeps its handle, so the action's kill of that generator lets it die
        /// away (<see cref="KillGeneratorSounds"/>). One killed while it was being decoded dies away from its start.
        /// </summary>
        private async Task PlayGeneratorSoundAsync((uint Actor, string Generator) key, int soundId, AudioEmitter emitter, int lifeFrames)
        {
            var ticket = _generatorSounds.Begin(key);
            int handle = await PlayEffectAsync(soundId, AudioCategory.Effects, ActionSoundGain, emitter, loop: false).ConfigureAwait(false);
            if (handle != 0)
            {
                // Sounds whose kill never came (the action cut short, the actor out of hearing) are let go once they end.
                _generatorSounds.ForgetEnded(_engine.Mixer.IsPlaying);
                DecayHandles(_generatorSounds.Add(ticket, handle, replace: false), lifeFrames);
            }
        }

        /// <summary>The action killed a sound generator (op 0x1E): its sounds die away over its life (#876).</summary>
        private void KillGeneratorSounds((uint Actor, string Generator) key, int lifeFrames) => DecayHandles(_generatorSounds.Stop(key), lifeFrames);

        private void DecayHandles(IReadOnlyList<int> handles, int lifeFrames)
        {
            float rate = KilledSoundDecayRate(lifeFrames);
            foreach (int handle in handles) _engine.Mixer.Decay(handle, rate);
        }

        /// <summary>Stops a held sound: its generator was killed, or the action holding it is over.</summary>
        private void StopHeldSounds((uint Actor, string Generator) key) => StopHandles(_heldSounds.Stop(key), HeldSoundFadeSeconds);

        /// <summary>
        /// Stops every held sound (a zone change or session switch: a new set of actors) and forgets the generator sounds
        /// waiting for a kill, which play on to their end.
        /// </summary>
        private void StopAllHeldSounds()
        {
            StopHandles(_heldSounds.StopAll(), HeldSoundFadeSeconds);
            _generatorSounds.StopAll();
        }

        private readonly List<ActionSoundEvent> _actionEvents = new();

        private readonly System.Collections.Concurrent.ConcurrentQueue<(uint Actor, IReadOnlyList<RoutineSoundCue> Cues, double Start)> _startedEffects = new();

        /// <summary>
        /// A level up or level down effect started on an actor (#581, network thread): its sounds (the file's sound commands
        /// through the actor's routines, and its audio generators) play from its start, apart from the body's routine.
        /// </summary>
        private void OnEffectStarted(WorldEntity entity, ActionAsset asset, double start)
        {
            IReadOnlyList<RoutineSoundCue> cues = entity.Animation.Model is { } model ? asset.GetSoundsOnModel(model) : asset.GeneratorSounds;
            _startedEffects.Enqueue((entity.ServerId, cues, start));
        }

        /// <summary>Combat and action sounds of the actors near the listener (#41), on the Effects bus.</summary>
        private void UpdateActionSounds(WorldState world)
        {
            _actionEvents.Clear();
            while (_startedEffects.TryDequeue(out var started))
            {
                _actionSounds.StartDetached(started.Actor, started.Cues, started.Start);
            }

            while (_departed.TryDequeue(out var departed))
            {
                _actionSounds.StartDetachedAt(departed.Position, departed.Cues, departed.Start, _listenerPosition);
            }

            _actionSounds.Update(world.Entities, _listenerPosition,
                id => world.TryGetByServerId(id, out WorldEntity? e) ? ActionSoundTracker.Snapshot(e) : null, _actionEvents);
            foreach (ActionSoundEvent sound in _actionEvents)
            {
                if (!sound.Stop) GordianLog.Debug(LogCategories.Audio, $"Action sound {sound.SoundId} plays (actor {sound.Actor:X8}, held by {sound.HeldBy:X8}).");
                var (near, far) = ActionSoundRangeFor(sound.Range);
                var emitter = new AudioEmitter(sound.Position, near, far);
                if (sound.Stop && sound.HeldBy != 0)
                {
                    StopHeldSounds((sound.HeldBy, sound.Generator));
                }
                else if (sound.Stop)
                {
                    KillGeneratorSounds((sound.Actor, sound.Generator), sound.FadeTicks);
                }
                else if (sound.HeldBy != 0)
                {
                    _ = PlayHeldAsync((sound.HeldBy, sound.Generator), sound.SoundId, emitter);
                }
                else if (sound.Actor != 0 && sound.Generator.Length > 0)
                {
                    _ = PlayGeneratorSoundAsync((sound.Actor, sound.Generator), sound.SoundId, emitter, sound.FadeTicks);
                }
                else
                {
                    PlayEffect(sound.SoundId, AudioCategory.Effects, ActionSoundGain, emitter);
                }
            }
        }

        private void UpdateFootsteps(WorldState world, uint localPlayerId)
        {
            ZoneSoundTable sounds = _zoneSounds;
            if (sounds.DrySteps.Count == 0)
            {
                return;
            }

            _steps.Clear();
            _footsteps.Update(world.Entities, localPlayerId, _listenerPosition, world.Collision, sounds, _steps, FootwearOf,
                wet: ZoneSoundTable.IsWetWeather(world.WeatherId));
            foreach (FootstepEvent step in _steps)
            {
                PlayEffect(step.SoundId, AudioCategory.Effects, 1f, new AudioEmitter(step.Position, FootstepRange.Near, FootstepRange.Far));
            }
        }

        /// <summary>
        /// The local player's status for the music choice. It comes from S2C 0x037 (<c>LocalPlayerState.ServerStatus</c>):
        /// the server does not send the player's own 0x00D, so the player's <c>WorldEntity.AnimationState</c> stays 0 and
        /// battle music never started (in-game round 1). While the client has engaged a target before the server's status
        /// arrives, it counts as engaged too. A dead status counts only when the character is <paramref name="dead"/>
        /// (<c>LocalPlayerState.IsDead</c>, no HP left): LandSandBoat also sends status 3 at full HP to a character an event
        /// moves to another zone (<c>IsVanishing</c>), and keeps it for about 2 s after a raise has given HP back. Those hear
        /// the zone music, not the death track (#708): in the retail client on LandSandBoat the death music stops as the
        /// raise is accepted (2026-12-05).
        /// </summary>
        public static byte MusicStatus(byte serverStatus, bool dead, bool clientEngaged)
        {
            byte status = LocalPlayerState.IsDeathStatus(serverStatus) && !dead ? (byte)0 : serverStatus;
            if (status == 0 && clientEngaged)
            {
                status = 1;
            }

            return status;
        }

        /// <summary>
        /// Plays a sound effect once (asynchronously: the first play of an id decodes it on a worker).
        /// </summary>
        /// <param name="soundId">The <c>.spw</c> id.</param>
        /// <param name="category">The bus.</param>
        /// <param name="volume">Linear gain.</param>
        /// <param name="emitter">Where it plays, or null for a centred (2D) sound.</param>
        public void PlayEffect(int soundId, AudioCategory category, float volume = 1f, AudioEmitter? emitter = null) =>
            _ = PlayEffectAsync(soundId, category, volume, emitter, loop: false);

        /// <summary>Plays a sound effect and returns its mixer handle (0 when it cannot play).</summary>
        public async Task<int> PlayEffectAsync(int soundId, AudioCategory category, float volume = 1f, AudioEmitter? emitter = null,
            bool? loop = null, float fadeInSeconds = 0f)
        {
            SoundLibrary? library = _library;
            if (library is null || soundId <= 0 || !_engine.IsAvailable)
            {
                return 0;
            }

            PcmClip? clip = await library.GetEffectAsync(soundId).ConfigureAwait(false);
            return clip is null ? 0 : _engine.Mixer.Play(clip.Open(loop), category, volume, emitter, fadeInSeconds);
        }

        /// <summary>Plays a stock UI system sound (centred, System bus).</summary>
        public void PlayCue(StockUiSoundCue cue) => PlayEffect((int)cue, AudioCategory.System);

        private void AttachSession(CharacterSession? session)
        {
            if (session is null)
            {
                return;
            }

            session.ActionService.Menus.SoundCue += PlayCue;
            session.ActionService.DebugAudioCommand = HandleDebugCommand;
            session.LevelChangeEffects.EffectStarted += OnEffectStarted;
            session.SchedulerPlayback.TrustDepartureStarted += OnTrustDepartureStarted;
        }

        private void DetachSession(CharacterSession? session)
        {
            if (session is null)
            {
                return;
            }

            session.ActionService.Menus.SoundCue -= PlayCue;
            session.ActionService.DebugAudioCommand = null;
            session.LevelChangeEffects.EffectStarted -= OnEffectStarted;
            session.SchedulerPlayback.TrustDepartureStarted -= OnTrustDepartureStarted;
            _departed.Clear();
            _startedEffects.Clear();
        }

        private void WatchTells(CharacterSession session)
        {
            void Handler(Gordian.Core.Network.Packets.ChatMessage message) => OnChatMessage(session, message);
            lock (_tellHandlers)
            {
                if (!_tellHandlers.TryAdd(session, Handler))
                {
                    return;
                }
            }

            session.ChatModule.ChatMessageReceived += Handler;
        }

        private void UnwatchTells(CharacterSession session)
        {
            Action<Gordian.Core.Network.Packets.ChatMessage>? handler;
            lock (_tellHandlers)
            {
                _tellHandlers.Remove(session, out handler);
            }

            if (handler is not null)
            {
                session.ChatModule.ChatMessageReceived -= handler;
            }
        }

        /// <summary>
        /// Applies the GordianXI sound controls (#265) as the buses' control gains when the settings or the focus change.
        /// With the defaults every gain stays 1, the retail mix.
        /// </summary>
        private void ApplyControls(SoundControlSettings controls)
        {
            int version = SoundControls.Version;
            if (version == _controlVersion)
            {
                return;
            }

            bool first = _controlVersion < 0;
            _controlVersion = version;
            bool active = SoundControls.IsActive(controls, SoundControls.AnyWindowActive, SoundControls.ViewportWindowActive);
            float seconds = first ? 0f : Math.Max(0f, controls.FadeSeconds);
            var muted = new List<string>();
            for (int c = 0; c < AudioMixer.CategoryCount; c++)
            {
                var category = (AudioCategory)c;
                float gain = SoundControls.CategoryGain(controls, category, active);
                _engine.Mixer.FadeControl(category, gain, seconds);
                if (gain <= 0f)
                {
                    muted.Add(category.ToString());
                }
            }

            // A bus the Sound tab mutes is easy to forget (#309: Music left off after testing read as "no zone music").
            string summary = muted.Count == 0 ? "none" : string.Join(", ", muted);
            if (summary != _loggedMuted)
            {
                _loggedMuted = summary;
                GordianLog.Info(LogCategories.Audio, $"Sound controls: muted buses: {summary}{(active ? string.Empty : " (GordianXI inactive)")}.");
            }
        }

        private string _loggedMuted = "none";

        private readonly List<int> _debugSounds = new();

        /// <summary>
        /// Debug commands (client only, never sent to the server): <c>/playsound &lt;id&gt;</c> plays sound effect
        /// <c>seNNNNNN.spw</c> centred on the Effects bus, a looped file looping until <c>/playsound stop</c>;
        /// <c>/playmusic &lt;n&gt;</c> plays <c>musicNNN.bgw</c> in place of the zone's music until <c>/playmusic stop</c>.
        /// </summary>
        public string HandleDebugCommand(bool music, string args)
        {
            string arg = args.Trim();
            if (music)
            {
                if (arg.Equals("stop", StringComparison.OrdinalIgnoreCase))
                {
                    Music.ClearOverride();
                    return "Debug: back to the zone music.";
                }

                if (!int.TryParse(arg, out int track) || track < 0)
                {
                    return "Usage: /playmusic <n> | stop";
                }

                Music.SetOverride(track);
                return $"Debug: playing music {track} ({Describe(_library?.Locator.FindMusic(track))}).";
            }

            if (arg.Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                lock (_debugSounds)
                {
                    foreach (int handle in _debugSounds)
                    {
                        _engine.Mixer.Stop(handle, 0.2f);
                    }

                    _debugSounds.Clear();
                }

                return "Debug: sound effects stopped.";
            }

            if (!int.TryParse(arg, out int id) || id <= 0)
            {
                return "Usage: /playsound <id> | stop";
            }

            string? path = _library?.Locator.FindEffect(id);
            if (path is null)
            {
                return $"Debug: sound effect {id} not found.";
            }

            _ = PlayEffectAsync(id, AudioCategory.Effects, 1f, null, loop: null).ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion && t.Result != 0)
                {
                    lock (_debugSounds)
                    {
                        _debugSounds.Add(t.Result);
                    }
                }
            }, TaskScheduler.Default);
            return $"Debug: playing sound effect {id} ({Describe(path)}).";
        }

        private static string Describe(string? path)
        {
            if (path is null)
            {
                return "not found";
            }

            try
            {
                var head = new byte[FfxiSoundHeader.DataOffset];
                using (var fs = System.IO.File.OpenRead(path))
                {
                    fs.ReadExactly(head);
                }

                return FfxiSoundHeader.TryParse(head, out FfxiSoundHeader h)
                    ? $"{h.Format}, {h.Channels} ch, {h.SampleRate} Hz, {(h.IsLooped ? "looped" : "one-shot")}"
                    : "unknown header";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>
        /// An incoming tell plays the tell sound (<see cref="StockUiSoundCue.TellArrival"/>) on the Notification bus: the heard character's always, another
        /// character's only when the sound controls let it through (#265), and none while the receiver's Chat Filters Tell row has
        /// no music note (#24).
        /// </summary>
        private void OnChatMessage(CharacterSession receiver, Gordian.Core.Network.Packets.ChatMessage message)
        {
            if (message.Type != Gordian.Core.Network.Packets.ChatMessageType.Tell)
            {
                return;
            }

            if (string.Equals(message.Sender, receiver.CharacterName, StringComparison.OrdinalIgnoreCase))
            {
                // A tell to yourself: no chime (whether retail chimes here is not checked).
                GordianLog.Debug(LogCategories.Audio, $"[{receiver.CharacterName}] Tell from yourself: no chime.");
                return;
            }

            // The Chat Filters' Tell row without its music note silences the chime (#24: retail's note "will give a chime
            // when receiving a message, for example with /tell").
            if (!StockUiConfigPages.PlaysTellSound((uint)receiver.ActionService.UiSettings.GetValue(StockUiSettingKey.ClientChatFilters)))
            {
                GordianLog.Debug(LogCategories.Audio, $"[{receiver.CharacterName}] Tell from {message.Sender}: no chime (the Chat Filters' Tell row has no music note).");
                return;
            }

            if (SoundControls.PlaysTellCue(SoundControls.Current, ReferenceEquals(receiver, Session)))
            {
                GordianLog.Debug(LogCategories.Audio, $"[{receiver.CharacterName}] Tell from {message.Sender}: chime (sound {(int)StockUiSoundCue.TellArrival}).");
                PlayEffect((int)StockUiSoundCue.TellArrival, AudioCategory.Notification);
            }
            else
            {
                GordianLog.Debug(LogCategories.Audio, $"[{receiver.CharacterName}] Tell from {message.Sender}: no chime (not the character heard, and Notifications from all characters is off).");
            }
        }

        /// <summary>
        /// Applies the character's config-page volumes (0-100, linear: provisional): the music slider drives the Music
        /// bus, the sound effect slider the Effects, System and Zone buses, as the retail config page has only these two.
        /// </summary>
        private void ApplyVolumes(StockUiSettings settings) =>
            ApplyVolumes(settings.GetValue(StockUiSettingKey.MusicVolume), settings.GetValue(StockUiSettingKey.SoundEffectsVolume));

        /// <summary>Sets the buses for a music and a sound effect slider value (0-100); nothing when they are already applied.</summary>
        private void ApplyVolumes(int music, int effects)
        {
            if (music == _appliedMusicVolume && effects == _appliedEffectsVolume)
            {
                return;
            }

            _appliedMusicVolume = music;
            _appliedEffectsVolume = effects;
            foreach ((AudioCategory category, float gain) in VolumeMix.CategoryGains(music, effects))
            {
                _engine.Mixer.SetCategoryVolume(category, gain);
            }
        }

        /// <summary>
        /// Applies an event's category volumes (opcodes 0x69 / 0x6A) as script fades on the buses: effect → Effects,
        /// system → System, zone → Zone, master → those three (time in 1/60 s frames, provisional). The master is the sound
        /// elements' master (XiEvents <c>YmSoundElem_SetMasterVolume</c>), not the music: Lufaise Meadows <c>!cs 117</c> mutes
        /// mask 0x1F for the whole scene while it plays track 900, and applying it to the music silenced the scene (round 3).
        /// </summary>
        private void ApplyEventVolumes(EventSoundVolumes volumes)
        {
            int version = volumes.Version;
            if (version == _eventVolumeVersion)
            {
                return;
            }

            _eventVolumeVersion = version;
            float seconds = volumes.FadeTime / 60f;
            float master = volumes.Get(EventSoundCategory.Master);
            _engine.Mixer.FadeCategory(AudioCategory.Effects, master * volumes.Get(EventSoundCategory.Effect), seconds);
            _engine.Mixer.FadeCategory(AudioCategory.System, master * volumes.Get(EventSoundCategory.System), seconds);
            _engine.Mixer.FadeCategory(AudioCategory.Notification, master * volumes.Get(EventSoundCategory.System), seconds);
            _engine.Mixer.FadeCategory(AudioCategory.Zone, master * volumes.Get(EventSoundCategory.Zone), seconds);
        }

        private void UpdateListener(ViewportCamera camera)
        {
            // The camera lives in display space, (-x, -y, z) of the internal (Y = height) space; emitters are given in
            // internal space, so the listener is converted back. The view matrix's first column is the screen-right axis.
            Vector3 eye = camera.Position;
            Matrix4x4 view = camera.ViewMatrix;
            var right = new Vector3(view.M11, view.M21, view.M31);
            Vector3 forward = camera.Forward;
            _listenerPosition = new Vector3(-eye.X, -eye.Y, eye.Z);
            _engine.Mixer.SetListener(_listenerPosition, new Vector3(-right.X, -right.Y, right.Z), new Vector3(-forward.X, -forward.Y, forward.Z));
        }

        private void LoadZoneSounds(ushort zone)
        {
            int token = Interlocked.Increment(ref _zoneLoadToken);
            _zoneSounds = ZoneSoundTable.Empty;
            ResourceManager? resources = _resources;
            if (resources is null || zone == 0)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    byte[]? dat = resources.LoadDatBytesByFileId(ZoneDataLoader.GetZoneModelFileId(zone));
                    if (dat is null || Volatile.Read(ref _zoneLoadToken) != token)
                    {
                        return;
                    }

                    DatDirectoryNode tree = DatDirectoryTree.Build(dat);
                    var generatorSounds = new HashSet<DatResourceEntry>();
                    List<ZoneSoundEmitter> emitters = ZoneSoundEmitterDecoder.Read(tree, generatorSounds);
                    ZoneSoundTable table = ZoneSoundTable.Read(tree, generatorSounds);
                    if (Volatile.Read(ref _zoneLoadToken) == token)
                    {
                        _zoneSounds = table;
                        _pendingEmitters = emitters;
                        GordianLog.Info(LogCategories.Audio, $"Zone {zone} sounds: {table.AmbientWeathers.Count} ambient weathers, {table.DrySteps.Count} footsteps ({table.WetSteps.Count} in the rain), {table.Doors.Count} doors, {emitters.Count} sound generators.");
                    }
                }
                catch (Exception ex)
                {
                    GordianLog.Warn(LogCategories.Audio, $"Zone {zone} sound pointers failed to load: {ex.Message}");
                }
            });
        }

        private void UpdateAmbient(string weather, float hour, bool indoors)
        {
            int minute = (int)(hour * 60f) % 1440;
            int wanted = _zoneSounds.AmbientSound(weather, minute, indoors);
            if (wanted == _ambientSound)
            {
                return;
            }

            GordianLog.Info(LogCategories.Audio, $"Ambient loop: weather {weather}{(indoors ? ", indoors" : "")}, {minute / 60:00}:{minute % 60:00} → sound {wanted} (was {_ambientSound}).");
            _ambientSound = wanted;
            StopAmbient(AmbientFadeSeconds);
            if (wanted == 0)
            {
                return;
            }

            int token = Interlocked.Increment(ref _ambientToken);
            _ = PlayEffectAsync(wanted, AudioCategory.Zone, 1f, null, loop: true, fadeInSeconds: AmbientFadeSeconds).ContinueWith(t =>
            {
                int handle = t.Result;
                if (Volatile.Read(ref _ambientToken) != token)
                {
                    _engine.Mixer.Stop(handle);
                    return;
                }

                Volatile.Write(ref _ambientHandle, handle);
            }, TaskScheduler.Default);
        }

        private void StopAmbient(float fadeSeconds)
        {
            Interlocked.Increment(ref _ambientToken);
            int handle = Interlocked.Exchange(ref _ambientHandle, 0);
            if (handle != 0)
            {
                _engine.Mixer.Stop(handle, fadeSeconds);
            }

            if (fadeSeconds < AmbientFadeSeconds)
            {
                _ambientSound = 0;
            }
        }

        /// <inheritdoc />
        public void Dispose() => _engine.Dispose();

        /// <summary>Resolves install-relative sound paths through the VFS (overlay packs first).</summary>
        private sealed class VfsSoundResolver
        {
            private readonly ResourceManager _resources;

            public VfsSoundResolver(ResourceManager resources) => _resources = resources;

            public string? Resolve(string relative) =>
                _resources.Vfs.TryResolveDat(relative, out var resolved) && resolved is not null ? resolved.PhysicalPath : null;
        }
    }
}

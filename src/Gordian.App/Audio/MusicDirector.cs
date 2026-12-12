// src/Gordian.App/Audio/MusicDirector.cs
using System;
using Gordian.Engine.Audio;
using Gordian.Core.World;

namespace Gordian.App.Audio
{
    /// <summary>What the music depends on, sampled once a frame from the local player.</summary>
    /// <param name="Status">The player's server animation status (<c>WorldEntity.AnimationState</c>: 1 engaged, 3 dead (2 too on retail: <c>LocalPlayerState.StatusDeadUnengaged</c>), 5 chocobo, 6 / 38-62 fishing, 85 mount).</param>
    /// <param name="InParty">Whether the player is in a party (picks the party battle slot).</param>
    /// <param name="VanaHour">Vana'diel time of day in hours, 0-24.</param>
    /// <param name="InMogHouse">Whether the player is in the Mog House.</param>
    public readonly record struct MusicContext(byte Status, bool InParty, float VanaHour, bool InMogHouse = false);

    /// <summary>
    /// Picks the music slot for the player's situation and plays its track: zone day / night, solo or party battle while
    /// engaged, mount, dead, Mog House, fishing. A slot the server left at 0 falls back to the zone music; an empty dead
    /// slot plays the client's own death track instead (<see cref="DefaultDeathTrack"/>, #708). A track change fades the old
    /// track out and then starts the new one from the top; the same track in the new slot keeps playing. Engaging or
    /// disengaging cuts the old track short and starts the next <see cref="BattleStartDelaySeconds"/> after the status
    /// change (#1027).
    /// An event can override the zone's choice (<see cref="SetOverride"/>, opcodes 0x5C / 0x5D). Every logged-in character
    /// has one; they play through a shared <see cref="MusicVoicePool"/>, where only the <see cref="Heard"/> one is audible.
    /// </summary>
    /// <remarks>
    /// Slot meanings referenced from XiPackets <c>world/server/0x005F</c> (https://github.com/atom0s/XiPackets).
    /// The 18:00 switch and its 1.5 s fade, and the battle timings, were compared with the retail client on LandSandBoat
    /// (#1027, 2026-12-10). Provisional: the 06:00 switch, battle music only while the local player is engaged, and the
    /// 0x060 time unit (1/60 s).
    /// </remarks>
    public sealed class MusicDirector
    {
        /// <summary>Night starts at this Vana'diel hour (provisional).</summary>
        public const float NightStartHour = 18f;

        /// <summary>Day starts at this Vana'diel hour (provisional).</summary>
        public const float DayStartHour = 6f;

        /// <summary>
        /// Fade-out before a different track starts. Retail at 18:00 in East Ronfaure (night slot set to 112): 109 fades out
        /// over about 1.2-1.5 s and 112 starts as it ends, as here (#1027, 2026-12-10).
        /// </summary>
        public const float TrackFadeSeconds = 1.5f;

        /// <summary>
        /// Fade-out of the old track when the player engages or disengages. Retail on LandSandBoat (East Ronfaure, zone track
        /// 109, battle 101; 2026-12-10): on the engage S2C 0x037 the zone track falls about 10 dB within 0.3 s, and on the
        /// disengage the battle track is gone within 0.3 s (#1027).
        /// </summary>
        public const float BattleFadeSeconds = 0.3f;

        /// <summary>
        /// When the next track starts after the player engages or disengages, whether or not a track was playing. Retail on
        /// LandSandBoat: 1.35 s after the engage 0x037 and 1.3 s after the disengage in East Ronfaure (2026-12-10); 1.25-1.3 s
        /// after the engage in Pashhow Marshlands, which has no zone music (#1027).
        /// </summary>
        public const float BattleStartDelaySeconds = 1.3f;

        /// <summary>
        /// The track the client plays for a KO'd player when the server left the dead slot (5) at 0 (#708). LandSandBoat
        /// never fills slot 5, and the retail client on it plays track 111 after a KO in West Ronfaure (its recording matched
        /// <c>music111.bgw</c>, normalised correlation 0.94, every other track 0.11 or less; the zone's 109 before the KO, 0.92),
        /// but plays the server's track when the slot holds one (<c>!setmusic 5 101</c>: 101, 0.96). Retail client on
        /// LandSandBoat, 2026-12-05.
        /// </summary>
        public const int DefaultDeathTrack = 111;

        private readonly AudioMixer _mixer;
        private readonly MusicVoicePool _pool;
        private int _currentTrack;
        private bool? _currentIsBattle;
        private float _fadeOutSeconds = TrackFadeSeconds;
        private int _loggedTrack = -1;
        private int _pendingTrack;
        private double _pendingDelay;
        private int _overrideTrack = -1;
        private int _volumeVersion = -1;
        private bool _heard = true;
        private bool _becameHeard = true;

        /// <summary>A director with a voice pool of its own (one character; tests).</summary>
        /// <param name="mixer">The mixer.</param>
        /// <param name="openMusic">Opens a track; it reads a multi-megabyte file, so it runs through <paramref name="runInBackground"/>.</param>
        /// <param name="runInBackground">Runs the open off the frame thread; null uses the thread pool.</param>
        public MusicDirector(AudioMixer mixer, Func<int, IPcmSource?> openMusic, Action<Action>? runInBackground = null)
            : this(mixer, new MusicVoicePool(mixer, openMusic, runInBackground))
        {
        }

        /// <summary>One character's director, its tracks played through the voices every character shares.</summary>
        public MusicDirector(AudioMixer mixer, MusicVoicePool pool)
        {
            _mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
        }

        /// <summary>The voices this director plays through.</summary>
        public MusicVoicePool Pool => _pool;

        /// <summary>
        /// Whether this character's music is the one heard. A director not heard still follows its character's situation
        /// and holds its track, silent, so it is where it should be when the character is shown again; only the heard one
        /// sets the music bus volume and picks the audible track.
        /// </summary>
        public bool Heard
        {
            get => _heard;
            set
            {
                if (value && !_heard)
                {
                    _becameHeard = true;
                    _volumeVersion = -1;
                }

                _heard = value;
            }
        }

        /// <summary>The track that should be heard now: none while the last track fades out before the next starts.</summary>
        public int AudibleTrack => _pendingDelay > 0 ? 0 : _currentTrack;

        /// <summary>The track playing (or about to), 0 for silence.</summary>
        public int CurrentTrack => _pendingDelay > 0 ? _pendingTrack : _currentTrack;

        /// <summary>An event's master volume (opcodes 0x69 / 0x6A, mask 0x08), applied to the music bus with the music volume.</summary>
        public float ScriptMaster { get; private set; } = 1f;

        /// <summary>
        /// Whether the music has settled on its track: no fade-out pending and the track loaded (or silence). Event opcode
        /// 0x9A waits for this.
        /// </summary>
        public bool IsSettled => _pendingDelay <= 0 && !_pool.IsLoading(_currentTrack);

        /// <summary>Sets the event master volume; the music bus is re-levelled on the next <see cref="Update"/>.</summary>
        public void SetScriptMaster(float gain)
        {
            ScriptMaster = Math.Clamp(gain, 0f, 1f);
            _volumeVersion = -1;
        }

        /// <summary>The slot the last <see cref="Update"/> chose.</summary>
        public MusicSlot CurrentSlot { get; private set; }

        /// <summary>
        /// Plays <paramref name="musicNum"/> instead of the zone's choice until <see cref="ClearOverride"/>; 0 is silence.
        /// </summary>
        public void SetOverride(int musicNum) => _overrideTrack = Math.Max(0, musicNum);

        /// <summary>Returns to the zone's music.</summary>
        public void ClearOverride() => _overrideTrack = -1;

        /// <summary>Whether an event override is active.</summary>
        public bool HasOverride => _overrideTrack >= 0;

        /// <summary>The slot the retail situation calls for, before the empty-slot fallback.</summary>
        public static MusicSlot ChooseSlot(in MusicContext context)
        {
            byte s = context.Status;
            if (LocalPlayerState.IsDeathStatus(s))
            {
                return MusicSlot.Dead;
            }

            if (s == 1)
            {
                return context.InParty ? MusicSlot.BattleParty : MusicSlot.BattleSolo;
            }

            if (s == 5 || s == 85)
            {
                return MusicSlot.Mount;
            }

            if (s == 6 || (s >= 38 && s <= 62))
            {
                return MusicSlot.Fishing;
            }

            if (context.InMogHouse)
            {
                return MusicSlot.MogHouse;
            }

            return IsNight(context.VanaHour) ? MusicSlot.ZoneNight : MusicSlot.ZoneDay;
        }

        /// <summary>Whether a Vana'diel hour plays the night music.</summary>
        public static bool IsNight(float hour) => hour >= NightStartHour || hour < DayStartHour;

        /// <summary>
        /// The track for the situation: the chosen slot's; for an empty dead slot the client's <see cref="DefaultDeathTrack"/>;
        /// else the zone's day / night track.
        /// </summary>
        public static int ChooseTrack(ZoneMusicState music, in MusicContext context, out MusicSlot slot)
        {
            slot = ChooseSlot(context);
            int track = music.Get(slot);
            if (track == 0 && slot == MusicSlot.Dead) return DefaultDeathTrack;
            if (track == 0 && slot is not (MusicSlot.ZoneDay or MusicSlot.ZoneNight))
            {
                slot = IsNight(context.VanaHour) ? MusicSlot.ZoneNight : MusicSlot.ZoneDay;
                track = music.Get(slot);
            }

            if (track == 0 && slot == MusicSlot.ZoneNight)
            {
                track = music.Get(MusicSlot.ZoneDay);
            }

            return track;
        }

        /// <summary>Advances fades and switches tracks; call once a frame (for every character, heard or not).</summary>
        public void Update(ZoneMusicState music, in MusicContext context, double deltaSeconds)
        {
            int volumeVersion = music.Version;
            if (_heard && volumeVersion != _volumeVersion)
            {
                _volumeVersion = volumeVersion;
                _mixer.FadeCategory(AudioCategory.Music, ScriptMaster * music.Volume / ZoneMusicState.MaxVolume, music.VolumeFadeTime / 60f);
            }

            // A battle slot (true) or the zone's day / night (false); null for the rest (dead, mount, fishing, Mog House, an
            // event's override), whose changes keep the ordinary fade: only engaging and disengaging were measured (#1027).
            int wanted;
            bool? battle = null;
            if (_overrideTrack >= 0)
            {
                wanted = _overrideTrack;
            }
            else
            {
                wanted = ChooseTrack(music, context, out MusicSlot slot);
                CurrentSlot = slot;
                battle = slot switch
                {
                    MusicSlot.BattleSolo or MusicSlot.BattleParty => true,
                    MusicSlot.ZoneDay or MusicSlot.ZoneNight => false,
                    _ => null,
                };
            }

            Advance(music, wanted, battle, deltaSeconds);
            if (_heard)
            {
                // A switch to this character crossfades from the last one's track; its own track change fades the old one
                // out first (the pending delay) and then starts or joins the next.
                float fadeOut = _becameHeard ? MusicVoicePool.CrossfadeSeconds : _fadeOutSeconds;
                _pool.SetAudible(AudibleTrack, fadeOut, MusicVoicePool.CrossfadeSeconds);
                _becameHeard = false;
            }
        }

        private void Advance(ZoneMusicState music, int wanted, bool? battle, double deltaSeconds)
        {
            if (_pendingDelay > 0)
            {
                _pendingTrack = wanted;
                _currentIsBattle = battle;
                _pendingDelay -= deltaSeconds;
                if (_pendingDelay <= 0)
                {
                    Start(music, _pendingTrack);
                }

                return;
            }

            bool battleChange = battle is { } now && _currentIsBattle is { } before && now != before;
            _currentIsBattle = battle;
            if (wanted == _currentTrack)
            {
                return;
            }

            if (_heard && wanted != _loggedTrack)
            {
                _loggedTrack = wanted;
                Gordian.Core.Diagnostics.GordianLog.Info(Gordian.Core.Diagnostics.LogCategories.Audio, $"Music: slot {(_overrideTrack >= 0 ? "override" : CurrentSlot.ToString())} → track {wanted} (was {_currentTrack}).");
            }

            // Engaging or disengaging cuts the old track short and starts the next one after a fixed delay, even from silence
            // (#1027); any other change fades the old track out, then starts the new one from the top (or joins another
            // character's).
            _fadeOutSeconds = battleChange ? BattleFadeSeconds : TrackFadeSeconds;
            float delay = battleChange ? BattleStartDelaySeconds : _currentTrack > 0 ? TrackFadeSeconds : 0f;
            if (_currentTrack > 0)
            {
                _pool.Release(this, _currentTrack, _fadeOutSeconds);
                _currentTrack = 0;
            }

            if (delay > 0f)
            {
                _pendingTrack = wanted;
                _pendingDelay = delay;
                return;
            }

            Start(music, wanted);
        }

        /// <summary>Stops this character's music (the character left, the service closes): its track is let go.</summary>
        public void StopAll(float fadeSeconds = 0f)
        {
            if (_currentTrack > 0) _pool.Release(this, _currentTrack, fadeSeconds);
            _currentTrack = 0;
            _pendingDelay = 0;
        }

        private void Start(ZoneMusicState music, int track)
        {
            _pendingDelay = 0;
            _currentTrack = track;
            if (track <= 0)
            {
                return;
            }

            // Only a track that starts from the top is a start for the server music volume (ZoneMusicState.TrackStarted).
            if (_pool.Acquire(this, track)) music.TrackStarted();
        }
    }
}

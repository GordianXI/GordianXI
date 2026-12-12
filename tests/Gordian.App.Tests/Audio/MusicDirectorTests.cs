// tests/Gordian.App.Tests/Audio/MusicDirectorTests.cs
using System.Collections.Generic;
using System.Linq;
using Gordian.App.Audio;
using Gordian.Engine.Audio;
using Gordian.Core.World;
using Xunit;

namespace Gordian.App.Tests.Audio
{
    /// <summary>Music slot choice and track switching (#42, #114).</summary>
    public class MusicDirectorTests
    {
        private static ZoneMusicState Zone(params ushort[] slots)
        {
            var music = new ZoneMusicState();
            for (int i = 0; i < slots.Length; i++)
            {
                music.SetSlot(i, slots[i]);
            }

            return music;
        }

        private static (MusicDirector Director, List<int> Opened, AudioMixer Mixer) Make()
        {
            var mixer = new AudioMixer(1000);
            var opened = new List<int>();
            var director = new MusicDirector(mixer, id =>
            {
                opened.Add(id);
                return new PcmClip(Enumerable.Repeat((short)1000, 100).ToArray(), 1, 1000, 0, id).Open();
            }, work => work());
            return (director, opened, mixer);
        }

        [Theory]
        [InlineData(0, false, 12f, MusicSlot.ZoneDay)]
        [InlineData(0, false, 19f, MusicSlot.ZoneNight)]
        [InlineData(0, false, 5.5f, MusicSlot.ZoneNight)]
        [InlineData(1, false, 12f, MusicSlot.BattleSolo)]
        [InlineData(1, true, 12f, MusicSlot.BattleParty)]
        [InlineData(3, true, 12f, MusicSlot.Dead)]
        [InlineData(2, false, 12f, MusicSlot.Dead)]
        [InlineData(5, false, 12f, MusicSlot.Mount)]
        [InlineData(85, false, 12f, MusicSlot.Mount)]
        [InlineData(6, false, 12f, MusicSlot.Fishing)]
        [InlineData(50, false, 12f, MusicSlot.Fishing)]
        public void ChooseSlot_FollowsThePlayersSituation(byte status, bool party, float hour, MusicSlot expected) =>
            Assert.Equal(expected, MusicDirector.ChooseSlot(new MusicContext(status, party, hour)));

        [Theory]
        [InlineData(0, false, false, 0)]
        [InlineData(1, false, false, 1)]  // S2C 0x037 says engaged
        [InlineData(0, false, true, 1)]   // engaged locally before the server's status arrives
        [InlineData(3, true, true, 3)]    // dead wins
        [InlineData(2, true, false, 2)]   // retail's death out of battle
        [InlineData(3, false, false, 0)]  // status 3 with HP: an event's zone change, or raised before the status (#708)
        [InlineData(3, false, true, 1)]   // the same while engaged locally
        public void MusicStatus_ComesFromTheLocalPlayersServerStatus(byte server, bool dead, bool engaged, byte expected) =>
            Assert.Equal(expected, GameAudioService.MusicStatus(server, dead, engaged));

        [Fact]
        public void EmptySlot_FallsBackToTheZoneMusic()
        {
            ZoneMusicState music = Zone(107, 108, 101, 0, 0);
            Assert.Equal(107, MusicDirector.ChooseTrack(music, new MusicContext(1, true, 12f), out MusicSlot slot));
            Assert.Equal(MusicSlot.ZoneDay, slot);
            Assert.Equal(101, MusicDirector.ChooseTrack(music, new MusicContext(1, false, 12f), out _));
            Assert.Equal(107, MusicDirector.ChooseTrack(Zone(107, 0), new MusicContext(0, false, 22f), out _));
        }

        [Theory]
        [InlineData(3)]
        [InlineData(2)]
        public void EmptyDeadSlot_PlaysTheClientsDeathTrack(byte status)
        {
            // West Ronfaure as LandSandBoat fills it: slots 0-4 only (#708).
            ZoneMusicState music = Zone(109, 109, 101, 103, 0);
            Assert.Equal(111, MusicDirector.ChooseTrack(music, new MusicContext(status, false, 12f), out MusicSlot slot));
            Assert.Equal(MusicSlot.Dead, slot);
        }

        [Fact]
        public void FilledDeadSlot_PlaysTheServersTrack()
        {
            // !setmusic 5 101 on the retail client: 101, not 111.
            ZoneMusicState music = Zone(109, 109, 101, 103, 0, 101);
            Assert.Equal(101, MusicDirector.ChooseTrack(music, new MusicContext(3, false, 12f), out MusicSlot slot));
            Assert.Equal(MusicSlot.Dead, slot);
        }

        [Fact]
        public void KnockedOut_FadesTheZoneTrackThenStartsTheDeathTrack()
        {
            var (director, opened, _) = Make();
            ZoneMusicState music = Zone(109, 109, 101, 103, 0);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            Assert.Equal(new[] { 109 }, opened);

            director.Update(music, new MusicContext(3, false, 12f), 0.016);
            director.Update(music, new MusicContext(3, false, 12f), MusicDirector.TrackFadeSeconds + 0.1);
            Assert.Equal(new[] { 109, 111 }, opened);
            Assert.Equal(MusicSlot.Dead, director.CurrentSlot);
        }

        /// <summary>
        /// #1027: engaging cuts the zone track within <see cref="MusicDirector.BattleFadeSeconds"/> and starts the battle track
        /// <see cref="MusicDirector.BattleStartDelaySeconds"/> after the status change (retail, East Ronfaure: 109 down within
        /// 0.3 s, 101 at +1.35 s).
        /// </summary>
        [Fact]
        public void Engaging_CutsTheZoneTrackThenStartsBattleAfterTheDelay()
        {
            var (director, opened, mixer) = Make();
            ZoneMusicState music = Zone(107, 108, 101, 103);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            Assert.Equal(new[] { 107 }, opened);
            mixer.Mix(new short[64]);

            director.Update(music, new MusicContext(1, false, 12f), 0.016);
            mixer.Mix(new short[2 * (int)(1000 * (MusicDirector.BattleFadeSeconds + 0.02f))]);
            Assert.Equal(0, mixer.ActiveVoices); // the zone track is gone
            director.Update(music, new MusicContext(1, false, 12f), MusicDirector.BattleStartDelaySeconds - 0.1);
            Assert.Equal(new[] { 107 }, opened); // not yet
            director.Update(music, new MusicContext(1, false, 12f), 0.15);
            Assert.Equal(new[] { 107, 101 }, opened);
        }

        /// <summary>#1027: with no zone music (Pashhow Marshlands on LandSandBoat) the battle track still waits the delay.</summary>
        [Fact]
        public void Engaging_WithNoZoneMusic_StillWaitsTheDelay()
        {
            var (director, opened, _) = Make();
            ZoneMusicState music = Zone(0, 0, 101, 103);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            director.Update(music, new MusicContext(1, false, 12f), 0.016);
            director.Update(music, new MusicContext(1, false, 12f), MusicDirector.BattleStartDelaySeconds - 0.1);
            Assert.Empty(opened);
            director.Update(music, new MusicContext(1, false, 12f), 0.15);
            Assert.Equal(new[] { 101 }, opened);
        }

        /// <summary>#1027: disengaging cuts the battle track and brings the zone track back after the same delay.</summary>
        [Fact]
        public void Disengaging_CutsBattleThenBringsTheZoneTrackBack()
        {
            var (director, opened, mixer) = Make();
            ZoneMusicState music = Zone(107, 108, 101, 103);
            director.Update(music, new MusicContext(1, false, 12f), 0.016);
            director.Update(music, new MusicContext(1, false, 12f), MusicDirector.BattleStartDelaySeconds + 0.1);
            Assert.Equal(new[] { 101 }, opened);
            mixer.Mix(new short[64]);

            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            mixer.Mix(new short[2 * (int)(1000 * (MusicDirector.BattleFadeSeconds + 0.02f))]);
            Assert.Equal(0, mixer.ActiveVoices);
            director.Update(music, new MusicContext(0, false, 12f), MusicDirector.BattleStartDelaySeconds - 0.1);
            Assert.Equal(new[] { 101 }, opened);
            director.Update(music, new MusicContext(0, false, 12f), 0.15);
            Assert.Equal(new[] { 101, 107 }, opened);
        }

        /// <summary>
        /// #1027: only engaging and disengaging take the battle timing; a KO while engaged keeps the ordinary 1.5 s fade (not
        /// measured in retail), as an event override would.
        /// </summary>
        [Fact]
        public void KnockedOutWhileEngaged_KeepsTheOrdinaryFade()
        {
            var (director, opened, _) = Make();
            ZoneMusicState music = Zone(109, 109, 101, 103, 0);
            director.Update(music, new MusicContext(1, false, 12f), 0.016);
            director.Update(music, new MusicContext(1, false, 12f), MusicDirector.BattleStartDelaySeconds + 0.1);
            Assert.Equal(new[] { 101 }, opened);

            director.Update(music, new MusicContext(3, false, 12f), 0.016);
            director.Update(music, new MusicContext(3, false, 12f), MusicDirector.TrackFadeSeconds - 0.1);
            Assert.Equal(new[] { 101 }, opened);
            director.Update(music, new MusicContext(3, false, 12f), 0.15);
            Assert.Equal(new[] { 101, 111 }, opened);
        }

        /// <summary>#1027: the 18:00 change keeps the 1.5 s fade before the night track, which matched retail.</summary>
        [Fact]
        public void Nightfall_FadesTheDayTrackOutBeforeTheNightTrack()
        {
            var (director, opened, mixer) = Make();
            ZoneMusicState music = Zone(109, 112, 101, 103);
            director.Update(music, new MusicContext(0, false, 17.9f), 0.016);
            mixer.Mix(new short[64]);
            director.Update(music, new MusicContext(0, false, 18f), 0.016);
            mixer.Mix(new short[2 * (int)(1000 * (MusicDirector.BattleFadeSeconds + 0.02f))]);
            Assert.Equal(1, mixer.ActiveVoices); // still fading
            director.Update(music, new MusicContext(0, false, 18f), MusicDirector.TrackFadeSeconds - 0.1);
            Assert.Equal(new[] { 109 }, opened);
            director.Update(music, new MusicContext(0, false, 18f), 0.15);
            Assert.Equal(new[] { 109, 112 }, opened);
        }

        [Fact]
        public void SameTrackInTheNewSlot_KeepsPlaying()
        {
            var (director, opened, _) = Make();
            ZoneMusicState music = Zone(229, 229);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            director.Update(music, new MusicContext(0, false, 20f), 0.016);
            Assert.Equal(new[] { 229 }, opened);
        }

        [Fact]
        public void EventSlotWrite_SameTrackKeepsPlaying()
        {
            // Retail (maintainer's check, round 2): a cutscene that sets the track already playing does not restart it.
            var (director, opened, mixer) = Make();
            ZoneMusicState music = Zone(151, 151);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            mixer.Mix(new short[64]);
            music.SetEventSlot(0, 151);
            music.SetEventSlot(1, 151);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            director.Update(music, new MusicContext(0, false, 12f), 2);
            Assert.Equal(new[] { 151 }, opened);
        }

        [Fact]
        public void PortJeuno324_ZoneMusicComesBackAtFullVolumeMidEvent()
        {
            // The script's order (traced): slots = 110 (zone), slots = 51, music volume 0 over 120, ..., slots = 110.
            var (director, opened, mixer) = Make();
            ZoneMusicState music = Zone(110, 110);
            var day = new MusicContext(0, false, 12f);
            director.Update(music, day, 0.016);
            music.SetEventSlot(0, 110);
            director.Update(music, day, 0.016);
            music.SetEventSlot(0, 51);
            mixer.Mix(new short[64]);
            director.Update(music, day, 0.016);
            director.Update(music, day, 2);
            Assert.Equal(new[] { 110, 51 }, opened);
            music.SetEventVolume(120, 0);
            director.Update(music, day, 0.016);
            Assert.Equal(0, music.Volume);

            music.SetEventSlot(0, 110);
            mixer.Mix(new short[64]);
            director.Update(music, day, 0.016);
            director.Update(music, day, 2);
            Assert.Equal(new[] { 110, 51, 110 }, opened);
            Assert.Equal(ZoneMusicState.MaxVolume, music.Volume); // the new track starts at its start volume

            music.EndEvent(); // the same track: it simply continues
            mixer.Mix(new short[64]);
            director.Update(music, day, 0.016);
            Assert.Equal(new[] { 110, 51, 110 }, opened);
            Assert.Equal(ZoneMusicState.MaxVolume, music.Volume);
        }

        [Fact]
        public void Override_ReplacesAndRestoresTheZoneMusic()
        {
            var (director, opened, mixer) = Make();
            ZoneMusicState music = Zone(107, 108);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            director.SetOverride(1);
            mixer.Mix(new short[64]);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            director.Update(music, new MusicContext(0, false, 12f), 2);
            director.ClearOverride();
            mixer.Mix(new short[64]);
            director.Update(music, new MusicContext(0, false, 12f), 0.016);
            director.Update(music, new MusicContext(0, false, 12f), 2);
            Assert.Equal(new[] { 107, 1, 107 }, opened);
        }
    }
}

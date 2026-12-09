// tests/Gordian.App.Tests/Audio/SoundHandlesTests.cs
using Gordian.App.Audio;
using Xunit;

namespace Gordian.App.Tests.Audio
{
    /// <summary>The handles of sounds stopped later by key: held chant sounds (#804) and cutscene generators.</summary>
    public class SoundHandlesTests
    {
        [Fact]
        public void HeldSounds_StopTogether_WhenTheirKeyStops()
        {
            var handles = new SoundHandles<uint>();
            Assert.Empty(handles.Add(handles.Begin(1), 10, replace: false));
            Assert.Empty(handles.Add(handles.Begin(1), 11, replace: false));
            Assert.Empty(handles.Add(handles.Begin(2), 20, replace: false));
            Assert.Equal(new[] { 10, 11 }, handles.Stop(1));
            Assert.Empty(handles.Stop(1));
            Assert.Equal(new[] { 20 }, handles.StopAll());
        }

        /// <summary>A cast whose release arrives while its chant sound decodes: the late handle comes back to be stopped.</summary>
        [Fact]
        public void SoundStillDecoding_WhenItsKeyStops_ComesBackToStop()
        {
            var handles = new SoundHandles<uint>();
            var ticket = handles.Begin(1);
            handles.Stop(1);
            Assert.Equal(new[] { 10 }, handles.Add(ticket, 10, replace: false));
            // The next action's sound is kept.
            Assert.Empty(handles.Add(handles.Begin(1), 11, replace: false));
            Assert.Equal(new[] { 11 }, handles.Stop(1));
        }

        /// <summary>A zone change or a new scene stops what was still decoding too.</summary>
        [Fact]
        public void SoundStillDecoding_WhenAllStop_ComesBackToStop()
        {
            var handles = new SoundHandles<(int, string)>();
            var ticket = handles.Begin((1, "gn2s"));
            handles.StopAll();
            Assert.Equal(new[] { 10 }, handles.Add(ticket, 10, replace: true));
        }

        /// <summary>A cutscene generator started again replaces its sound; one whose time ran out is forgotten.</summary>
        [Fact]
        public void Replace_GivesBackTheEarlierSound_AndForgetDropsAnEndedOne()
        {
            var handles = new SoundHandles<(int, string)>();
            var key = (51327, "se01");
            Assert.Empty(handles.Add(handles.Begin(key), 10, replace: true));
            Assert.Equal(new[] { 10 }, handles.Add(handles.Begin(key), 11, replace: true));
            handles.Forget(key, 11);
            Assert.Empty(handles.Stop(key));
        }

        /// <summary>#876: a generator sound whose kill never came is let go once it has ended; one still playing is kept.</summary>
        [Fact]
        public void ForgetEnded_DropsEndedSounds_AndKeepsPlayingOnes()
        {
            var handles = new SoundHandles<(uint, string)>();
            handles.Add(handles.Begin((1u, "2018")), 10, replace: false);
            handles.Add(handles.Begin((1u, "2018")), 11, replace: false);
            handles.Add(handles.Begin((2u, "gs00")), 12, replace: false);
            handles.ForgetEnded(h => h == 11);
            Assert.Equal(new[] { 11 }, handles.Stop((1u, "2018")));
            Assert.Empty(handles.Stop((2u, "gs00")));
        }
    }
}

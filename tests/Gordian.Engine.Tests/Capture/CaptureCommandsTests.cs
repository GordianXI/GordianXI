// tests/Gordian.Engine.Tests/Capture/CaptureCommandsTests.cs
using System;
using Gordian.Engine.Capture;
using Xunit;

namespace Gordian.Engine.Tests.Capture
{
    /// <summary><c>/capture</c>: the capture mode's runtime controls.</summary>
    public class CaptureCommandsTests
    {
        private static string Run(CaptureSettings settings, string args) => CaptureCommands.Apply(settings, args, () => "STATUS");

        [Theory]
        [InlineData("")]
        [InlineData("status")]
        [InlineData("STATUS")]
        public void NoArguments_OrStatus_GivesTheStatus(string args) => Assert.Equal("STATUS", Run(new CaptureSettings(), args));

        [Theory]
        [InlineData("disarm", true, "Capture: disarmed.", false)]
        [InlineData("arm", false, "Capture: armed.", true)]
        public void ArmAndDisarm_SetArmed(string args, bool before, string reply, bool after)
        {
            var settings = new CaptureSettings { Armed = before };
            Assert.Equal(reply, Run(settings, args));
            Assert.Equal(after, settings.Armed);
        }

        /// <summary>Each setter's command, its reply, and the setting it changes with that setting's new value.</summary>
        public static TheoryData<string, string, Func<CaptureSettings, object>, object> SetterCases => new()
        {
            { "hold 30", "Capture: gate hold 30 frames.", s => s.HoldFrames, 30 },
            { "choices 2,1", "Capture: choices 2,1.", s => s.ChoicesText, "2,1" },
            { "stamp off", "Capture: stamp off.", s => s.Stamp, false },
            { "lossless on", "Capture: video lossless (FFV1) from the next run.", s => s.Lossless, true },
            { "pre 3.5", "Capture: pre 3.5 s.", s => s.PreSeconds, 3.5 },
            { "post 1", "Capture: post 1 s.", s => s.PostSeconds, 1.0 },
            { "grace 12", "Capture: grace 12 s.", s => s.GraceSeconds, 12.0 },
        };

        [Theory]
        [MemberData(nameof(SetterCases))]
        public void Setters_ReplyAndChangeTheirSetting(string args, string reply, Func<CaptureSettings, object> setting, object value)
        {
            var settings = new CaptureSettings();
            Assert.NotEqual(value, setting(settings)); // the default differs, so the change is seen
            Assert.Equal(reply, Run(settings, args));
            Assert.Equal(value, setting(settings));
        }

        [Fact]
        public void Mode_SetsHoldManualAndGated_InAnyCase()
        {
            var settings = new CaptureSettings();
            Assert.Equal("Capture: mode hold 20.", Run(settings, "mode hold 20"));
            Assert.Equal((CaptureAdvanceMode.Hold, 20), (settings.Mode, settings.ModeHoldFrames));
            Assert.Equal("Capture: mode manual.", Run(settings, "mode manual"));
            Assert.Equal(CaptureAdvanceMode.Manual, settings.Mode);
            Assert.Equal("Capture: mode gated.", Run(settings, "Mode Gated"));
            Assert.Equal(CaptureAdvanceMode.Gated, settings.Mode);
        }

        [Fact]
        public void Choose_AddsAnAnswerAfterTheQueuedOnes_TakenInOrder()
        {
            var settings = new CaptureSettings();
            Run(settings, "choices 2,1");
            Assert.Equal("Capture: choice 3 queued.", Run(settings, "choose 3"));
            Assert.Equal("2,1,3", settings.ChoicesText);
            Assert.Equal(2, settings.TakeChoice());
            Assert.Equal("1,3", settings.ChoicesText);
        }

        [Theory]
        [InlineData("mode fast")]
        [InlineData("hold -1")]
        [InlineData("choices 2,x")]
        [InlineData("choices 0")]
        [InlineData("choose")]
        [InlineData("stamp maybe")]
        [InlineData("pre -2")]
        [InlineData("arm now")]
        [InlineData("lossless")]
        public void BadArguments_GiveTheUsage_AndChangeNothing(string args)
        {
            var settings = new CaptureSettings();
            Assert.Equal(CaptureCommands.Usage, Run(settings, args));
            Assert.Equal((CaptureAdvanceMode.Gated, 15, true, true, 2.0), (settings.Mode, settings.HoldFrames, settings.Armed, settings.Stamp, settings.PreSeconds));
            Assert.False(settings.HasChoice);
        }
    }
}

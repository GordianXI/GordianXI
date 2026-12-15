// tests/Gordian.Engine.Tests/Actions/ClockCommandTests.cs
using System;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    public class ClockCommandTests
    {
        /// <summary>
        /// #1062: retail's <c>/clock</c> on local LSB at Earth 2026-12-11 21:20:49 local time printed
        /// "Vana'diel: 1518/9/28, Windsday, 20:40", the indented "Last Quarter Moon (60%)" and "Earth: 2026, Dec. 11 21:20:49".
        /// </summary>
        [Fact]
        public void Text_MatchesRetailsThreeLines()
        {
            var earthLocal = new DateTime(2026, 12, 11, 21, 20, 49, DateTimeKind.Local);
            var utcNow = DateTimeOffset.FromUnixTimeSeconds(1797045649).UtcDateTime; // 2026-12-12 03:20:49 UTC, the capture's moment in CST

            string text = ClockCommand.Text(utcNow, new VanaClock(), earthLocal); // LSB's clock matched the local one

            Assert.Equal(new[]
            {
                "Vana'diel: 1518/9/28, Windsday, 20:40",
                "              Last Quarter Moon (60%)",
                "Earth: 2026, Dec. 11 21:20:49",
            }, text.Split('\n'));
        }

        [Fact]
        public void Text_DoesNotPadTheHours()
        {
            string text = ClockCommand.Text(8 * 3600 + 19 * 60, 95, 2, new DateTime(2026, 12, 11, 2, 36, 47));
            Assert.Equal("Vana'diel: 886/1/1, Firesday, 8:19", text.Split('\n')[0]);
            Assert.Equal("Earth: 2026, Dec. 11 2:36:47", text.Split('\n')[2]);
        }

        /// <summary>The phase names by percent and direction (1 waning, 2 waxing); 60% waning is retail's capture, the rest PROVISIONAL.</summary>
        [Theory]
        [InlineData(100, 0, "Full Moon")]
        [InlineData(90, 1, "Full Moon")]
        [InlineData(89, 1, "Waning Gibbous")]
        [InlineData(88, 1, "Waning Gibbous")]
        [InlineData(61, 1, "Waning Gibbous")]
        [InlineData(62, 1, "Waning Gibbous")]
        [InlineData(60, 1, "Last Quarter Moon")]
        [InlineData(45, 1, "Last Quarter Moon")]
        [InlineData(44, 1, "Last Quarter Moon")]
        [InlineData(43, 1, "Waning Crescent")]
        [InlineData(12, 1, "Waning Crescent")]
        [InlineData(11, 1, "Waning Crescent")]
        [InlineData(10, 1, "New Moon")]
        [InlineData(0, 0, "New Moon")]
        [InlineData(7, 2, "New Moon")]
        [InlineData(10, 2, "Waxing Crescent")] // retail, 2026-12-13 (#1173)
        [InlineData(12, 2, "Waxing Crescent")]
        [InlineData(38, 2, "Waxing Crescent")]
        [InlineData(39, 2, "First Quarter Moon")]
        [InlineData(40, 2, "First Quarter Moon")]
        [InlineData(55, 2, "First Quarter Moon")]
        [InlineData(56, 2, "Waxing Gibbous")]
        [InlineData(57, 2, "Waxing Gibbous")]
        [InlineData(88, 2, "Waxing Gibbous")]
        [InlineData(89, 2, "Waxing Gibbous")]
        [InlineData(90, 2, "Full Moon")]
        public void MoonPhaseName_ByPercentAndDirection(int percent, int direction, string name)
        {
            Assert.Equal(name, ClockCommand.MoonPhaseName(percent, direction));
        }
    }
}

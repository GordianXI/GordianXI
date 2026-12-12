// tests/Gordian.Engine.Tests/Capture/CaptureStampTests.cs
using System;
using Gordian.Engine.Capture;
using Xunit;

namespace Gordian.Engine.Tests.Capture
{
    /// <summary>The stamp's text line, as the cutscene capture spec writes it ("The stamp").</summary>
    public class CaptureStampTests
    {
        private static CaptureStart Start(string routine, string name) =>
            new(0x010E7001, name, CaptureItemKind.Routine, routine, Length: 40);

        private static CaptureStart Clip(string clip, string name, string? routine) =>
            new(0x010E7001, name, CaptureItemKind.Clip, clip, routine, Loops: routine == null);

        [Fact]
        public void SpecExample_FormatsAsTheSpecShowsIt()
        {
            string text = CaptureStamp.Format(344, 615, 132, CaptureStampFlags.Gate,
                new[] { Start("tlk0", "Nonterene"), Start("kesu", "Akaden"), Clip("idl0", "A", null), Clip("idl0", "B", null), Clip("idl0", "C", null) });
            Assert.Equal("F000344 E0615 c00132 | GATE | tlk0>Nonterene kesu>Akaden idl0>A +2", text);
        }

        [Fact]
        public void RoutinesFirst_ThenClipsNoRoutineStarted_TheRestCounted()
        {
            // A routine's clip and an effect are counted, not named; an idle restarting by itself is named after the routines.
            var starts = new[]
            {
                Clip("or20", "Gondebaud", "oro1"),
                new CaptureStart(0x010E62B1, "Gondebaud", CaptureItemKind.Effect, "bind"),
                Clip("idl0", "Akaden", null),
                Start("oro1", "Gondebaud"),
            };
            Assert.Equal("F000001 E3504 c00002 | oro1>Gondebaud idl0>Akaden +2", CaptureStamp.Format(1, 3504, 2, CaptureStampFlags.None, starts));
        }

        [Fact]
        public void OutsideAnEvent_ShowsDashes_AndLeavesEmptySectionsOut() =>
            Assert.Equal("F000007 E---- c----", CaptureStamp.Format(7, null, null, CaptureStampFlags.None, Array.Empty<CaptureStart>()));

        [Fact]
        public void Flags_InTheSpecsOrder() =>
            Assert.Equal("F000900 E0001 c01800 | GATE ADV CHOICE FORCED",
                CaptureStamp.Format(900, 1, 1800, CaptureStampFlags.Forced | CaptureStampFlags.Choice | CaptureStampFlags.Advance | CaptureStampFlags.Gate,
                    Array.Empty<CaptureStart>()));

        [Fact]
        public void LongRuns_WidenTheFrameNumber() =>
            Assert.Equal("F1234567 E3504 c00000 | oro1>Gondebaud",
                CaptureStamp.Format(1234567, 3504, 0, CaptureStampFlags.None, new[] { Start("oro1", "Gondebaud") }));

        [Fact]
        public void UnnamedEntity_ShowsItsServerId() =>
            Assert.Equal("F000001 E0002 c00004 | kesu>0x010E7001",
                CaptureStamp.Format(1, 2, 4, CaptureStampFlags.None, new[] { Start("kesu", string.Empty) }));
    }
}

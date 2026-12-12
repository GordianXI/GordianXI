// tests/Gordian.Core.Tests/Resources/MotionRoutineDecoderTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Xunit;

namespace Gordian.Core.Tests.Resources
{
    public class MotionRoutineDecoderTests
    {
        [Fact]
        public void Decode_ReadsClipBlendLoopsAndTiming()
        {
            // The PC swing ati0 shape (ROM/32/13): a lock, the clip at0? held for the routine, the hit link at 40.
            var payload = MotionRoutineBuilder.Routine(98,
                MotionRoutineBuilder.Command(0x01, 2, 0, 0),
                MotionRoutineBuilder.PlayClip("at0?", 34, 98, 12, 20, 1),
                MotionRoutineBuilder.Link(0x57, "skaz", 6),
                MotionRoutineBuilder.Link(0x03, "dada", 58));

            var raw = MotionRoutineDecoder.Decode(payload, "ati0");

            Assert.NotNull(raw);
            Assert.Equal(98, raw!.TotalTicks);
            var clip = raw.Commands[0];
            Assert.Equal(0x05, clip.Op);
            Assert.Equal("at0?", clip.Reference);
            Assert.Equal(0, clip.StartTick);
            Assert.Equal(98, clip.Duration);
            Assert.Equal(12, clip.BlendInTicks);
            Assert.Equal(20, clip.BlendOutTicks);
            Assert.Equal(1, clip.Loops);
            Assert.Equal("dada", raw.Commands[2].Reference);
            Assert.Equal(40, raw.Commands[2].StartTick);
        }

        /// <summary>
        /// #969: the race bases' turn routines (<c>@tl0</c> in <c>ROM/37/31</c>: <c>01 02</c>, then <c>05 0a</c> with delay
        /// 15, duration 48, <c>wlk?</c>, blend-in 30, and <c>01 10</c> at +0x1E) step <c>wlk?</c> once for 15 ticks: +0x1F is
        /// the turn flag (0x10 left, 0x20 right), not the loop count's high byte.
        /// </summary>
        [Theory]
        [InlineData(0x1001)]
        [InlineData(0x2001)]
        public void Decode_TurnStepLastsItsDelayAndLoopsOnce(int loopsField)
        {
            var payload = MotionRoutineBuilder.Routine(255,
                MotionRoutineBuilder.Command(0x01, 2, 0, 0),
                MotionRoutineBuilder.PlayClip("wlk?", 15, 48, 30, 0, loopsField));

            var raw = MotionRoutineDecoder.Decode(payload, "@tl0")!;
            var clip = raw.Commands[0];

            Assert.Equal(255, raw.TotalTicks);
            Assert.Equal("wlk?", clip.Reference);
            Assert.Equal(0, clip.StartTick);
            Assert.Equal(15, clip.Duration);
            Assert.Equal(30, clip.BlendInTicks);
            Assert.Equal(1, clip.Loops);
        }

        [Fact]
        public void Build_StripsWildcardAndFindsHitTick()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["ati0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(98, MotionRoutineBuilder.PlayClip("at0?", 34, 98, 12, 20, 1), MotionRoutineBuilder.Link(0x03, "dada", 58)), "ati0")!
            };

            var built = MotionRoutineDecoder.Build(routines, "ati0", clip => clip == "at0");

            Assert.NotNull(built);
            var segment = Assert.Single(built!.Segments);
            Assert.Equal("at0", segment.ClipName);
            Assert.Equal(new[] { 34 }, built.HitTicks);
            Assert.False(built.IsSustained);
        }

        [Fact]
        public void Build_FollowsLinksAndOffsetsTheChildsClips()
        {
            // The monster cast release shwh links shot, which plays ma1? then ma2? (ROM model 1600).
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["shwh"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(1, MotionRoutineBuilder.Link(0x03, "stwh", 0), MotionRoutineBuilder.Link(0x03, "shot", 1), MotionRoutineBuilder.Link(0x3B, "wash", 0)), "shwh")!,
                ["shot"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(180, MotionRoutineBuilder.PlayClip("ma1?", 0, 28, 20, 20, 1), MotionRoutineBuilder.Link(0x03, "mloc", 28), MotionRoutineBuilder.PlayClip("ma2?", 152, 48, 10, 20, 4)), "shot")!
            };

            var built = MotionRoutineDecoder.Build(routines, "shwh", clip => clip is "ma1" or "ma2");

            Assert.NotNull(built);
            Assert.Collection(built!.Segments,
                s => { Assert.Equal("ma1", s.ClipName); Assert.Equal(0, s.StartTick); },
                s => { Assert.Equal("ma2", s.ClipName); Assert.Equal(28, s.StartTick); Assert.Equal(4, s.Loops); });
            Assert.Equal(180, built.TotalTicks);
        }

        [Fact]
        public void Build_LongLoopIsSustained()
        {
            // The PC black magic chant cabk: mb0? looping 63 times.
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["cabk"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(33, MotionRoutineBuilder.PlayClip("mb0?", 0, 33, 16, 10, 63), MotionRoutineBuilder.Link(0x03, "ner1", 33)), "cabk")!
            };

            var built = MotionRoutineDecoder.Build(routines, "cabk", _ => true);

            Assert.True(built!.IsSustained);
        }

        [Fact]
        public void Build_ReadsFlinchAndPoseFlash()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["damg"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(2, MotionRoutineBuilder.Link(0x57, "sdam", 0), MotionRoutineBuilder.Flinch(24)), "damg")!,
                ["pary"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.PoseFlash(1, 16)), "pary")!
            };

            var all = MotionRoutineDecoder.BuildAll(routines, _ => true);

            Assert.Equal(24, all["damg"].FlinchTicks);
            Assert.Equal(1, all["pary"].PoseFlashIndex);
            Assert.Equal(16, all["pary"].PoseFlashTicks);
        }

        [Fact]
        public void Build_SkipsClipsTheModelLacksAndRoutinesWithNothingToPlay()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["init"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(0, MotionRoutineBuilder.Link(0x03, "hwpc", 0)), "init")!,
                ["ati0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(98, MotionRoutineBuilder.PlayClip("at0?", 0, 98, 12, 20, 1)), "ati0")!
            };

            var all = MotionRoutineDecoder.BuildAll(routines, _ => false);

            Assert.Empty(all);
        }

        private static RawMotionRoutine Raw(string name, int totalTicks, params byte[][] commands) =>
            MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(totalTicks, commands), name)!;

        /// <summary>
        /// #772: a spell's <c>main</c> waits (0x3C) on the caster's release <c>shwh</c>, which says 1 tick and then waits
        /// (0x3B) on the shared <c>wash</c> (60). The release lasts 61 ticks, so the result after it lands at 4 + 61, not 4 + 1.
        /// </summary>
        [Fact]
        public void WaitTicks_ARoutineLastsUntilTheSharedReleaseItWaitsOnEnds()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["main"] = Raw("main", 200, MotionRoutineBuilder.Link(0x3C, "shwh", 4), MotionRoutineBuilder.Link(0x03, "mdam", 0)),
                ["shwh"] = Raw("shwh", 1, MotionRoutineBuilder.Link(0x03, "stwh", 1), MotionRoutineBuilder.Link(0x3B, "wash", 0)),
            };

            Assert.Equal(61, MotionRoutineDecoder.WaitTicks(routines["shwh"], routines));
            Assert.Equal(new[] { 65 }, MotionRoutineDecoder.Build(routines, "main", _ => true)!.HitTicks);
        }

        /// <summary>
        /// A shared wait holds the routine's end, not its later commands: monster 1365's <c>shso</c> waits on <c>waso</c> at
        /// tick 1 and plays <c>ma3?</c> at 77 of its 148, so a link waiting on it waits 148.
        /// </summary>
        [Fact]
        public void WaitTicks_ASharedWaitDoesNotPushTheRoutinesLaterCommands()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["shso"] = Raw("shso", 148, MotionRoutineBuilder.PlayClip("ma2?", 1, 77, 15, 5, 2),
                    MotionRoutineBuilder.Link(0x3B, "waso", 76), MotionRoutineBuilder.PlayClip("ma3?", 71, 71, 10, 24, 1)),
            };

            Assert.Equal(148, MotionRoutineDecoder.WaitTicks(routines["shso"], routines));
            var built = MotionRoutineDecoder.Build(routines, "shso", _ => true)!;
            Assert.Equal(new[] { 0, 77 }, new[] { built.Segments[0].StartTick, built.Segments[1].StartTick });
        }

        /// <summary>A child's own waiting links add to its length, as <see cref="MotionRoutineDecoder.Build"/> lays the child out.</summary>
        [Fact]
        public void WaitTicks_AddsTheChildsOwnWaitingLinks()
        {
            var routines = new Dictionary<string, RawMotionRoutine>
            {
                ["outr"] = Raw("outr", 100, MotionRoutineBuilder.Link(0x3B, "innr", 10)),
                ["innr"] = Raw("innr", 50, MotionRoutineBuilder.PlayClip("aa0?", 50, 50, 0, 0, 1)),
                ["main"] = Raw("main", 0, MotionRoutineBuilder.Link(0x3B, "outr", 0), MotionRoutineBuilder.Link(0x03, "dada", 0)),
            };

            Assert.Equal(150, MotionRoutineDecoder.WaitTicks(routines["outr"], routines));
            Assert.Equal(150, MotionRoutineDecoder.Build(routines, "outr", _ => true)!.TotalTicks);
            Assert.Equal(new[] { 150 }, MotionRoutineDecoder.Build(routines, "main", _ => true)!.HitTicks);
        }

        [Fact]
        public void Decode_RejectsShortPayloadAndBadOffset()
        {
            Assert.Null(MotionRoutineDecoder.Decode(new byte[8], "x"));
            var payload = new byte[0x20];
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(0x14), 0x4000);
            Assert.Null(MotionRoutineDecoder.Decode(payload, "x"));
        }
    }
}

// tests/Gordian.Engine.Tests/Events/EventSchedulerTests.cs
using System;
using System.Collections.Generic;
using Gordian.Core.Animation;
using System.Linq;
using Gordian.Engine.Events;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// The scheduler opcodes of the event VM (#165): 0x45 / 0x52 / 0x55 run the main scheduler's scene tasks (camera
    /// shots and fades), 0x2C / 0x5B / 0x66 / 0x50 / 0x53 the entities' gestures, 0x46 holds the camera.
    /// </summary>
    public class EventSchedulerTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint Npc = 0x010E6001;

        private static EventVm Make(byte[] code, RecordingHost host, uint[] references)
        {
            var block = new EventBlock(Npc, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 100 }, references, code);
            return new EventVm(block, 100, new EventWorkZone(), host, Npc, 1);
        }

        private static IEnumerable<byte> U32(uint v) => BitConverter.GetBytes(v);
        private static IEnumerable<byte> Tag(string fourCc) => System.Text.Encoding.ASCII.GetBytes(fourCc);
        private static IEnumerable<byte> Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        /// <summary>0x45 p actor actor routine value (17 bytes).</summary>
        private static IEnumerable<byte> Start(int refIndex, string routine) =>
            new byte[] { 0x45 }.Concat(Ref(refIndex)).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag(routine)).Concat(new byte[] { 0, 0 });

        /// <summary>0x55 / 0x52 p actor actor routine (15 bytes).</summary>
        private static IEnumerable<byte> TaskOp(byte op, int refIndex, string routine) =>
            new[] { op }.Concat(Ref(refIndex)).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag(routine));

        private static IEnumerable<byte> Print(int refIndex) => new byte[] { 0x48 }.Concat(Ref(refIndex));

        private static int TicksUntilPrinted(EventVm vm, RecordingHost host, int count)
        {
            int ticks = 0;
            while (host.Printed.Count < count && ticks < 10_000)
            {
                vm.Tick(Frame);
                ticks++;
            }
            return ticks;
        }

        /// <summary>0x2D / 0x51 / 0x54 actor actor routine (13 bytes), on the event's own entity.</summary>
        private static IEnumerable<byte> ZoneOp(byte op, string routine, uint actor = 0x7FFFFFF8) =>
            new[] { op }.Concat(U32(actor)).Concat(U32(actor)).Concat(Tag(routine));

        [Fact]
        public void ZoneScheduler_PlaysTheZoneRoutineOnItsActors_WaitsForItsLength_AndEndsIt()
        {
            // Lower Jeuno 196: 2D sc00 ; 54 wait sc00 ; 48 print ; 51 end sc00 ; 00 (#226)
            var code = ZoneOp(0x2D, "sc00").Concat(ZoneOp(0x54, "sc00")).Concat(Print(0)).Concat(ZoneOp(0x51, "sc00")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.ZoneRoutineFrames["sc00"] = 80;
            var vm = Make(code, host, new uint[] { 9 });

            int ticks = TicksUntilPrinted(vm, host, 1);
            vm.Tick(Frame); // the print yields a frame (#984)
            vm.Tick(Frame);

            Assert.Equal(("sc00", Npc, Npc), Assert.Single(host.ZoneSchedulers));
            Assert.InRange(ticks, 81, 83); // the wait held for the routine's 80 frames and the tick after (#984)
            Assert.Equal(("sc00", Npc, Npc), Assert.Single(host.StoppedZoneSchedulers));
            Assert.Empty(host.Skipped);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void ZoneScheduler_UnknownRoutineOrMissingActor_DoesNotHoldTheScene()
        {
            // A routine the zone lacks lasts no frames; an actor not in the zone steps the opcodes over (retail).
            var code = ZoneOp(0x2D, "none").Concat(ZoneOp(0x54, "none")).Concat(ZoneOp(0x2D, "sc00", 0x010E6999)).Concat(ZoneOp(0x54, "sc00", 0x010E6999))
                .Concat(Print(0)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.ZoneRoutineFrames["sc00"] = 500;
            var vm = Make(code, host, new uint[] { 9 });

            int ticks = TicksUntilPrinted(vm, host, 1);

            Assert.InRange(ticks, 1, 3);
            Assert.Equal(("none", Npc, Npc), Assert.Single(host.ZoneSchedulers));
        }

        [Fact]
        public void ZoneScheduler_Sub2Of0x60_PlaysTheRoutineWithNoActors()
        {
            // 60 02 i0on ; 48 print ; 00 (the lamps of six zones; XiEvents OpCodes/0x0060 SetAction with null actors)
            var code = new byte[] { 0x60, 0x02 }.Concat(Tag("i0on")).Concat(Print(0)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 9 });

            TicksUntilPrinted(vm, host, 1);

            Assert.Equal(("i0on", 0u, 0u), Assert.Single(host.ZoneSchedulers));
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void StartTask_LoadsTheSceneResourceOfItsNumber_AndTheWaitHoldsForTheRoutine()
        {
            // 45 s001 on p = ref0 ; 55 wait s001 ; 48 print ref1 ; 00
            var code = Start(0, "s001").Concat(TaskOp(0x55, 0, "s001")).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["s001"] = 30;
            var vm = Make(code, host, new uint[] { 136, 9 });

            int ticks = TicksUntilPrinted(vm, host, 1);

            var task = Assert.Single(host.SceneTasks);
            Assert.Equal(30840, task.FileId); // 30704 + 136: the Port Bastok intro's shots
            Assert.Equal("s001", task.Routine);
            Assert.Equal(Npc, task.Caster);
            Assert.InRange(ticks, 31, 33); // the wait held for the routine's 30 frames and the tick after (#984)
        }

        [Fact]
        public void SecondRangeTask_LoadsFile51183PlusItsNumber_AndItsWaitAndStopMatch()
        {
            // 9F bl00 on p = ref0 ; A2 wait bl00 ; 48 print ref1 ; 9F clos ; A3 stop clos ; 00 (#192: Port Jeuno 324's blink)
            var code = new byte[] { 0x9F }.Concat(Start(0, "bl00").Skip(1)).Concat(TaskOp(0xA2, 0, "bl00")).Concat(Print(1))
                .Concat(new byte[] { 0x9F }).Concat(Start(0, "clos").Skip(1)).Concat(TaskOp(0xA3, 0, "clos"))
                .Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["bl00"] = 20;
            host.RoutineFrames["clos"] = 300;
            var vm = Make(code, host, new uint[] { 219, 9 });

            int ticks = TicksUntilPrinted(vm, host, 1);
            vm.Tick(Frame); // the print yields a frame (#984)
            vm.Tick(Frame);

            Assert.Equal(new[] { 51402, 51402 }, host.SceneTasks.Select(t => t.FileId)); // 51183 + 219, no remapping
            Assert.InRange(ticks, 21, 23); // 20 frames and the tick after (#984)
            Assert.Equal(host.SceneTasks[1].Id, Assert.Single(host.StoppedTasks));
            Assert.True(vm.IsFinished);
        }

        [Theory]
        [InlineData(0x62, 0xA0, null, 5012)]
        [InlineData(0xBB, 0xBC, 0xBD, 56685)]
        [InlineData(0xC5, 0xC6, 0xC7, 67355)]
        [InlineData(0xCD, 0xCE, 0xCF, 70435)]
        [InlineData(0xD0, 0xD1, 0xD2, 70691)]
        [InlineData(0xD5, 0xD6, 0xD7, 102449)]
        public void OtherSceneBands_LoadTheirBasePlusTheNumber_WaitAndStop(int start, int wait, int? stop, int baseFileId)
        {
            // start s002 on p = ref0 ; wait ; print ref1 ; start kil2 ; stop kil2 ; 00
            // (#192 / #199: Port Jeuno 324's 0xCD s002 is file 70443)
            var startOp = new[] { (byte)start };
            var code = startOp.Concat(Start(0, "s002").Skip(1)).Concat(TaskOp((byte)wait, 0, "s002")).Concat(Print(1))
                .Concat(startOp).Concat(Start(0, "kil2").Skip(1))
                .Concat(stop is int stopOp ? TaskOp((byte)stopOp, 0, "kil2") : Enumerable.Empty<byte>()).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["s002"] = 12;
            host.RoutineFrames["kil2"] = 300;
            var vm = Make(code, host, new uint[] { 8, 9 });

            int ticks = TicksUntilPrinted(vm, host, 1);
            vm.Tick(Frame); // the print yields a frame (#984)
            vm.Tick(Frame);

            Assert.All(host.SceneTasks, t => Assert.Equal(baseFileId + 8, t.FileId));
            Assert.Equal(baseFileId + 8, EventSceneResource.GetBandFileId((byte)start, 8));
            Assert.InRange(ticks, 13, 15); // 12 frames and the tick after (#984)
            if (stop != null) Assert.Equal(host.SceneTasks[1].Id, Assert.Single(host.StoppedTasks));
            else Assert.Empty(host.StoppedTasks); // the 0x62 band has no stop of its own (0xA1 stops 0x45 tasks)
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void RankUp_0x7D_StartsMainOfTheRankFileOnThePlayer()
        {
            // 7D p = ref0 ; print ref1 ; 00 (#1032: Southern San d'Oria 1044's "You are now rank 8!" then 7D 38, file 5150)
            var code = new byte[] { 0x7D }.Concat(Ref(0)).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["main"] = 240;
            var vm = Make(code, host, new uint[] { 38, 9 });

            TicksUntilPrinted(vm, host, 1);

            var task = Assert.Single(host.SceneTasks);
            Assert.Equal(5150, task.FileId);
            Assert.Equal("main", task.Routine);
            Assert.Equal(task.Caster, task.Target); // the local player on both sides
            Assert.Equal(vm.Scene.PlayerServerId, task.Caster);
            Assert.Empty(host.Skipped);
        }

        /// <summary>0x73 animation actor target (11 bytes).</summary>
        private static IEnumerable<byte> Magic(int refIndex, uint actor, uint target) =>
            new byte[] { 0x73 }.Concat(Ref(refIndex)).Concat(U32(actor)).Concat(U32(target));

        [Fact]
        public void MagicScheduler_0x73_CastsTheSpellAnimationFromTheEntityOnThePlayer_AndSkipsAMissingActor()
        {
            // 73 137 entity -> player (West Ronfaure 61's Reraise from the field manual, #953) ; 73 108 unknown -> player ;
            // print ; 00
            var code = Magic(0, 0x7FFFFFF8, 0x7FFFFFF0).Concat(Magic(1, 0x01999999, 0x7FFFFFF0)).Concat(Print(2))
                .Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 137, 108, 9 });

            TicksUntilPrinted(vm, host, 1);

            var cast = Assert.Single(host.MagicTasks);
            Assert.Equal(137, cast.Animation);
            Assert.Equal(Npc, cast.Caster);
            Assert.Equal(vm.Scene.PlayerServerId, cast.Target);
            Assert.Empty(host.SceneTasks);
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void A1_StopsAMainSceneTaskLike0x52_NotThe0x62BandsTask()
        {
            // 62 main on p = ref0 ; 45 main on p = ref0 ; A1 stop main ; 00
            // (#199: XiEvents OpCodes/0x00A1 calls 0x52's helper with base 30704, so p 350 is remapped to 56991)
            var code = new byte[] { 0x62 }.Concat(Start(0, "main").Skip(1)).Concat(Start(0, "main"))
                .Concat(TaskOp(0xA1, 0, "main")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["main"] = 300;
            var vm = Make(code, host, new uint[] { 350 });

            for (int i = 0; i < 5 && !vm.IsFinished; i++) vm.Tick(Frame);

            Assert.Equal(new[] { 5362, 56991 }, host.SceneTasks.Select(t => t.FileId));
            Assert.Equal(host.SceneTasks[1].Id, Assert.Single(host.StoppedTasks));
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void KeepHeight_0x59Sub5ForAnActor_And0x33ForTheOwnEntity()
        {
            // 59 05 actor 01 (Port Jeuno 324 holds its marker in the sky) ; 33 00 ; 00
            const uint marker = 0x010E608F;
            var code = new byte[] { 0x59, 0x05 }.Concat(U32(marker)).Concat(new byte[] { 0x01, 0x33, 0x00, 0x00 }).ToArray();
            var host = new RecordingHost();
            host.Entities[marker] = (default, 0f, 0f);
            var vm = Make(code, host, Array.Empty<uint>());
            for (int i = 0; i < 5 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.Equal(new[] { (marker, true), (Npc, false) }, host.KeepsHeight);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void HideName_0x92ForAnActorAndItself()
        {
            // 92 01 actor (Port Jeuno 324 hides Joachim's name) ; 92 01 self (each NPC it places) ; 92 00 actor ; 00 (#191)
            const uint joachim = 0x010F6093;
            var code = new byte[] { 0x92, 0x01 }.Concat(U32(joachim))
                .Concat(new byte[] { 0x92, 0x01 }).Concat(U32(0x7FFFFFF8))
                .Concat(new byte[] { 0x92, 0x00 }).Concat(U32(joachim))
                .Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.Entities[joachim] = (default, 0f, 0f);
            var vm = Make(code, host, Array.Empty<uint>());
            for (int i = 0; i < 5 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.Equal(new[] { (joachim, true), (Npc, true), (joachim, false) }, host.HidesName);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void RenderFlags_0x94_0xC0_0x81ForActorsAndItself()
        {
            // 94 01 player ; 94 00 actor ; C0 ref0 (= 1) ; 81 00 actor (blink off) ; 81 01 actor (any non-zero: on) ; 00 (#198)
            const uint actor = 0x010F3038;
            var code = new byte[] { 0x94, 0x01 }.Concat(U32(0x7FFFFFF0))
                .Concat(new byte[] { 0x94, 0x00 }).Concat(U32(actor))
                .Concat(new byte[] { 0xC0 }).Concat(Ref(0))
                .Concat(new byte[] { 0x81, 0x00 }).Concat(U32(actor))
                .Concat(new byte[] { 0x81, 0x11 }).Concat(U32(actor))
                .Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.Entities[actor] = (default, 0f, 0f);
            var vm = Make(code, host, new uint[] { 1 });
            for (int i = 0; i < 5 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.Equal(new[]
            {
                (0u, EventRenderFlags.Flags3Bit17, true),
                (actor, EventRenderFlags.Flags3Bit17, false),
                (Npc, EventRenderFlags.Flags3Bit12, true),
                (actor, EventRenderFlags.NoBlink, true),
                (actor, EventRenderFlags.NoBlink, false),
            }, host.RenderFlags);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void Hide_0x90HidesItself()
        {
            // 90 ; 00: the event hide flag of the event's own entity, as 0x22 01 (#198)
            var host = new RecordingHost();
            var vm = Make(new byte[] { 0x90, 0x00 }, host, Array.Empty<uint>());
            vm.Tick(Frame);
            Assert.True(host.Hidden[Npc]);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void RenderFlags_0xABSubCases()
        {
            // AB 03 ; AB 08 ; AB 11 ref0 ; AB 1B actor ; AB 0A ; AB 04 ; AB 1A ; 00 (#198)
            const uint actor = 0x010F3038;
            var code = new byte[] { 0xAB, 0x03, 0xAB, 0x08, 0xAB, 0x11, 0x00, 0x80, 0xAB, 0x1B }.Concat(U32(actor))
                .Concat(new byte[] { 0xAB, 0x0A, 0xAB, 0x04, 0xAB, 0x1A, 0x00 }).ToArray();
            var host = new RecordingHost();
            host.Entities[actor] = (default, 0f, 0f);
            var vm = Make(code, host, Array.Empty<uint>());
            for (int i = 0; i < 5 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.Equal(new[]
            {
                (Npc, EventRenderFlags.Flags0Bit2, true),
                (Npc, EventRenderFlags.Flags2Bit1, true),
                (actor, EventRenderFlags.Flags7Bit19, true),
                (Npc, EventRenderFlags.Flags0Bit2, false),
                (Npc, EventRenderFlags.Flags7Bit19, false),
            }, host.RenderFlags);
            Assert.Empty(host.Skipped);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void MissingRoutine_EndsAtOnce_SoTheWaitDoesNotHold()
        {
            var code = Start(0, "zzzz").Concat(TaskOp(0x55, 0, "zzzz")).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 136, 9 });
            vm.Tick(Frame);
            Assert.Single(host.Printed);
        }

        [Fact]
        public void EndTask_StopsTheRoutine_AndReleasesTheWait()
        {
            // 45 s002 ; 52 end s002 ; 55 wait s002 (over) ; 48 ; 00
            var code = Start(0, "s002").Concat(TaskOp(0x52, 0, "s002")).Concat(TaskOp(0x55, 0, "s002")).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["s002"] = 600;
            var vm = Make(code, host, new uint[] { 136, 9 });
            vm.Tick(Frame);
            Assert.Equal(host.SceneTasks[0].Id, Assert.Single(host.StoppedTasks));
            Assert.Single(host.Printed);
        }

        [Fact]
        public void SameTaskStartedAgain_StopsTheOldOne()
        {
            var code = Start(0, "ovl1").Concat(Start(0, "ovl1")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["ovl1"] = 60;
            var vm = Make(code, host, new uint[] { 200 });
            vm.Tick(Frame);
            Assert.Equal(2, host.SceneTasks.Count);
            Assert.Equal(30904, host.SceneTasks[0].FileId);
            Assert.Equal(host.SceneTasks[0].Id, Assert.Single(host.StoppedTasks));
        }

        [Fact]
        public void BankGesture_LoadsTheMotionDat_YieldsAFrame_AndTheEntityWaitHoldsForIt()
        {
            // 5B ref0 self self tlk0 ; 53 self self tlk0 ; 48 ref1 ; 00
            var code = new byte[] { 0x5B }.Concat(Ref(0)).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag("tlk0"))
                .Concat(new byte[] { 0x53 }).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag("tlk0"))
                .Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.MotionFrames["tlk0"] = 20;
            var vm = Make(code, host, new uint[] { 70, 9 });

            vm.Tick(Frame);
            var motion = Assert.Single(host.Motions);
            Assert.Equal((Npc, EventMotionSource.Bank, 32104 + 70, "tlk0"), motion);
            Assert.Empty(host.Printed); // 0x5B yields a frame

            int ticks = TicksUntilPrinted(vm, host, 1);
            Assert.InRange(ticks, 20, 22); // its 20 frames, held to the tick after its end (#966)
        }

        /// <summary>
        /// 0x66 waits while its motion package is read onto the actor for the first time in the event (#970: retail starts
        /// those gestures 6 ticks later, XiEvents OpCodes/0x005B IsReadCompleteResList); a package already on it starts at once.
        /// </summary>
        [Fact]
        public void PackageGesture_FirstUse_WaitsForTheRead_ThenNotAgain()
        {
            static IEnumerable<byte> Gesture(string routine) =>
                new byte[] { 0x66 }.Concat(Ref(0)).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag(routine));
            // 66 pkg self self oro0 ; 66 pkg self self oro1 ; 00
            var code = Gesture("oro0").Concat(Gesture("oro1")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost { ReadsMotionResources = true };
            var vm = Make(code, host, new uint[] { 26 });

            int ticks = 0;
            while (host.Motions.Count == 0 && ticks < 100)
            {
                vm.Tick(Frame);
                ticks++;
            }
            Assert.Equal(1 + (int)EventVm.MotionResourceReadTicks, ticks); // the read starts on tick 1, the gesture 6 ticks on
            Assert.Equal((Npc, EventMotionSource.Package, 26, "oro0"), host.Motions[0]);

            vm.Tick(Frame); // 0x66 yields a frame after starting its motion; the next one, from the same package, starts at once
            Assert.Equal("oro1", host.Motions[^1].Routine);
        }

        /// <summary>0x6E actor emote (7 bytes).</summary>
        private static IEnumerable<byte> Emote(int refIndex) => new byte[] { 0x6E }.Concat(U32(0x7FFFFFF8)).Concat(Ref(refIndex));

        [Fact]
        public void Emote_PlaysTheIdAndVariant_AndTheNextEmoteWaitsForTheFirst()
        {
            // 6E self ref0 ; 6E self ref1 ; 48 ref2 ; 00 (#176: Rahal claps, emote 13, in the Southern San d'Oria intro)
            var code = Emote(0).Concat(Emote(1)).Concat(Print(2)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost { EmoteFrames = 30 };
            var vm = Make(code, host, new uint[] { 13, 0x0102, 9 });

            vm.Tick(Frame);
            Assert.Equal((Npc, 13, 0), Assert.Single(host.Emotes));
            int ticks = TicksUntilPrinted(vm, host, 1);
            Assert.Equal((Npc, 2, 1), host.Emotes[1]);
            Assert.InRange(ticks, 29, 32);
        }

        [Fact]
        public void AnimationWait_YieldsOneFrame_WithoutWaitingForTheEnd()
        {
            // 6E self ref0 ; 99 self ; 48 ref1 ; 00: retail's 0x99 steps past itself before it yields.
            var code = Emote(0).Concat(new byte[] { 0x99 }).Concat(U32(0x7FFFFFF8)).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost { EmoteFrames = 100 };
            var vm = Make(code, host, new uint[] { 6, 9 });
            vm.Tick(Frame);
            Assert.Empty(host.Printed);
            vm.Tick(Frame);
            Assert.Single(host.Printed);
        }

        [Fact]
        public void RenderFlags_0xABSub4_WaitsForTheAction()
        {
            // 6E self ref0 ; AB 04 ; 48 ref1 ; 00: sub 4 clears its flag only once the entity's action has ended (#198).
            var code = Emote(0).Concat(new byte[] { 0xAB, 0x04 }).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost { EmoteFrames = 3 };
            var vm = Make(code, host, new uint[] { 6, 9 });
            vm.Tick(Frame);
            Assert.Empty(host.RenderFlags);
            for (int i = 0; i < 10 && host.Printed.Count == 0; i++) vm.Tick(Frame);
            Assert.Equal((Npc, EventRenderFlags.Flags0Bit2, false), Assert.Single(host.RenderFlags));
            Assert.Single(host.Printed);
        }

        [Fact]
        public void DoorOpcodes_SetTheEventStatus_UnlessFlags0Bit2IsSet()
        {
            // 4C ; 4D ; AB 03 (Render.Flags0 bit 2) ; 4C (ignored) ; AB 04 ; 4D ; 48 ref0 ; 00 (#200)
            var code = new byte[] { 0x4C, 0x4D, 0xAB, 0x03, 0x4C, 0xAB, 0x04, 0x4D }.Concat(Print(0)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 9 });
            vm.Tick(Frame);
            Assert.Single(host.Printed);
            Assert.Equal(new[] { (Npc, (byte)8), (Npc, (byte)9), (Npc, (byte)9) }, host.EventStatuses.ToArray());
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void LookOpcodes_SetAndClearTheLook()
        {
            const uint Other = 0x010E6064;
            // 79 00 self other ; 79 01 other self ref0 ; 79 02 self ref2 ref3 (look axis, #188) ; 7B self ; 00
            var code = new byte[] { 0x79, 0x00 }.Concat(U32(0x7FFFFFF8)).Concat(U32(Other))
                .Concat(new byte[] { 0x79, 0x01 }).Concat(U32(Other)).Concat(U32(0x7FFFFFF8)).Concat(Ref(0))
                .Concat(new byte[] { 0x79, 0x02 }).Concat(U32(0x7FFFFFF8)).Concat(Ref(2)).Concat(Ref(3))
                .Concat(new byte[] { 0x7B }).Concat(U32(0x7FFFFFF8))
                .Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.Entities[Other] = (System.Numerics.Vector3.Zero, 0f, 0f);
            var vm = Make(code, host, new uint[] { 3, 9, 0, 1024 });
            vm.Tick(Frame);
            Assert.Single(host.Printed); // every length right
            Assert.Equal(new[] { (Npc, Other, 6), (Other, Npc, 3), (Npc, uint.MaxValue, -1) }, host.Looks.ToArray());
            Assert.Equal((Npc, 0, 1024), Assert.Single(host.LookAxes));
        }

        [Fact]
        public void HeadTurnSpeed_Sub2SetsTheOwnEntity_Sub3TheActor()
        {
            const uint Other = 0x010E6064;
            // 59 02 ref0 ; 59 03 other ref1 ; 59 00 ref0 (body turn speed: stepped over) ; 48 ref2 ; 00
            var code = new byte[] { 0x59, 0x02 }.Concat(Ref(0))
                .Concat(new byte[] { 0x59, 0x03 }).Concat(U32(Other)).Concat(Ref(1))
                .Concat(new byte[] { 0x59, 0x00 }).Concat(Ref(0))
                .Concat(Print(2)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.Entities[Other] = (System.Numerics.Vector3.Zero, 0f, 0f);
            var vm = Make(code, host, new uint[] { 200, 50, 9 });
            vm.Tick(Frame);
            Assert.Single(host.Printed);
            Assert.Equal(new[] { (Npc, 200), (Other, 50) }, host.HeadTurnSpeeds.ToArray());
        }

        [Theory]
        [InlineData(0x34)]
        [InlineData(0x35)]
        public void OpenZone_OpensTheWorkValuesZone_AndWaitsWhileItLoads(byte op)
        {
            // 34 ref0 ; 48 ref1 ; 00 (#175: the Windurst intros open Windurst Walls, 239, for their first scene)
            var code = new[] { op }.Concat(Ref(0)).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 239, 9 });

            vm.Tick(Frame);
            Assert.Equal(239, Assert.Single(host.OpenedZones));
            Assert.Empty(host.Printed); // yields after opening
            host.IsEventZoneLoading = true;
            for (int i = 0; i < 100; i++) vm.Tick(Frame);
            Assert.Empty(host.Printed);
            host.IsEventZoneLoading = false;
            vm.Tick(Frame);
            Assert.Single(host.Printed);
            Assert.Single(host.OpenedZones);
        }

        [Fact]
        public void OpenZone_GoesOnWithoutTheZoneAfterTheTimeout()
        {
            var code = new byte[] { 0x35 }.Concat(Ref(0)).Concat(Print(1)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost { IsEventZoneLoading = true };
            var vm = Make(code, host, new uint[] { 240, 9 });
            int ticks = TicksUntilPrinted(vm, host, 1);
            Assert.InRange(ticks, 900, 905);
        }

        [Theory]
        [InlineData(70, 32174)]
        [InlineData(600, 49735)]
        [InlineData(1500, 57845)]
        [InlineData(2100, 61839)]
        [InlineData(3100, 69439)]
        public void MotionBankFileIds_FollowTheClientBands(int resource, int fileId) =>
            Assert.Equal(fileId, Gordian.Core.Animation.EventMotionBank.MotionBankFileId(resource));

        [Fact]
        public void OwnMotion_And_Stop()
        {
            // 2C self self pas0 ; 50 self self pas0 ; 53 self self pas0 (over) ; 48 ; 00
            var code = new byte[] { 0x2C }.Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag("pas0"))
                .Concat(new byte[] { 0x50 }).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag("pas0"))
                .Concat(new byte[] { 0x53 }).Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF8)).Concat(Tag("pas0"))
                .Concat(Print(0)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.MotionFrames["pas0"] = 100;
            var vm = Make(code, host, new uint[] { 9 });
            vm.Tick(Frame);
            Assert.Equal(EventMotionSource.Own, Assert.Single(host.Motions).Source);
            Assert.Equal((Npc, "pas0"), Assert.Single(host.StoppedMotions));
            Assert.Single(host.Printed);
        }

        [Fact]
        public void CameraOpcode_HoldsAndReleases_AndReportsWhoHasTheCamera()
        {
            // 46 01 ; 46 02 local0 ; 46 00 ; 46 02 local1 ; 00
            var code = new byte[] { 0x46, 0x01, 0x46, 0x02, 0x00, 0x00, 0x46, 0x00, 0x46, 0x02, 0x01, 0x00, 0x00 };
            var host = new RecordingHost();
            var vm = Make(code, host, Array.Empty<uint>());
            vm.Tick(Frame);
            Assert.Equal(new[] { true, false }, host.CameraHolds);
            Assert.Equal(0, vm.Locals[0]); // the event held the camera
            Assert.Equal(1, vm.Locals[1]); // the player has it back
        }

        [Fact]
        public void TaskOnAnActorOutsideTheZone_IsSteppedOver()
        {
            // 45 on actor 0x010E6099 (not in the zone) ; 00
            var code = new byte[] { 0x45 }.Concat(Ref(0)).Concat(U32(0x010E6099)).Concat(U32(0x010E6099)).Concat(Tag("s001")).Concat(new byte[] { 0, 0, 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 136 });
            vm.Tick(Frame);
            Assert.Empty(host.SceneTasks);
            Assert.True(vm.IsFinished);
        }

        /// <summary>A quarter of a second: exactly 15 of the VM's 60 Hz frames, so a task's length runs out on a known tick.</summary>
        private static readonly TimeSpan QuarterSecond = TimeSpan.FromSeconds(0.25);

        /// <summary>Listens to the scene's task trace (as the cutscene capture does) and returns what it reports.</summary>
        private static List<(bool Started, int FileId, string Routine, uint Caster, float Frames, MotionEndReason Why)> TraceTasks(EventVm vm)
        {
            var traces = new List<(bool, int, string, uint, float, MotionEndReason)>();
            vm.Scene.TaskTrace = t => traces.Add((t.Started, t.FileId, t.Routine, t.Caster, t.Frames, t.Why));
            return traces;
        }

        [Fact]
        public void TaskTrace_ATaskStarts_ThenFinishesOnTheTickAfterItsLengthRunsOut()
        {
            // 45 s001 on p = 136 (file 30840) ; 55 wait s001 ; 00. The routine lasts 30 frames: two ticks of 15 after its start.
            var code = Start(0, "s001").Concat(TaskOp(0x55, 0, "s001")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["s001"] = 30;
            var vm = Make(code, host, new uint[] { 136 });
            var traces = TraceTasks(vm);

            vm.Tick(QuarterSecond);
            Assert.Equal(new[] { (true, 30840, "s001", Npc, 30f, MotionEndReason.Finished) }, traces);
            vm.Tick(QuarterSecond);
            Assert.Single(traces); // 15 frames left
            vm.Tick(QuarterSecond);
            Assert.Single(traces); // its length has run out: it still runs on this tick (#984)
            Assert.False(vm.IsFinished);
            vm.Tick(QuarterSecond);
            Assert.Equal((false, 30840, "s001", Npc, 0f, MotionEndReason.Finished), traces[1]);
            Assert.Equal(2, traces.Count);
            Assert.True(vm.IsFinished); // and 0x55 lets go on the tick it ends
        }

        /// <summary>A zone routine, too, runs until the tick after its length (#984, the maintainer's call).</summary>
        [Fact]
        public void ZoneScheduler_RunsUntilTheTickAfterItsLength()
        {
            // 2D sc00 ; 54 wait sc00 ; 48 print ; 00. The routine lasts 30 frames: two ticks of 15 after its start.
            var code = ZoneOp(0x2D, "sc00").Concat(ZoneOp(0x54, "sc00")).Concat(Print(0)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.ZoneRoutineFrames["sc00"] = 30;
            var vm = Make(code, host, new uint[] { 9 });

            for (int i = 0; i < 3; i++) vm.Tick(QuarterSecond);
            Assert.Empty(host.Printed);
            vm.Tick(QuarterSecond);
            Assert.Single(host.Printed);
        }

        [Fact]
        public void TaskTrace_TheSameTaskStartedAgain_EndsTheOldOneAsReplaced()
        {
            var code = Start(0, "ovl1").Concat(Start(0, "ovl1")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["ovl1"] = 60;
            var vm = Make(code, host, new uint[] { 200 });
            var traces = TraceTasks(vm);
            vm.Tick(Frame);
            Assert.Equal(new[]
            {
                (true, 30904, "ovl1", Npc, 60f, MotionEndReason.Finished),
                (false, 30904, "ovl1", Npc, 0f, MotionEndReason.Replaced),
                (true, 30904, "ovl1", Npc, 60f, MotionEndReason.Finished),
            }, traces);
        }

        [Fact]
        public void TaskTrace_0x52_EndsTheTaskAsStopped()
        {
            // 45 s002 ; 52 end s002 ; 00. The routine would run 600 frames.
            var code = Start(0, "s002").Concat(TaskOp(0x52, 0, "s002")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.RoutineFrames["s002"] = 600;
            var vm = Make(code, host, new uint[] { 136 });
            var traces = TraceTasks(vm);
            vm.Tick(Frame);
            Assert.Equal(new[]
            {
                (true, 30840, "s002", Npc, 600f, MotionEndReason.Finished),
                (false, 30840, "s002", Npc, 0f, MotionEndReason.Stopped),
            }, traces);
        }

        [Fact]
        public void TaskTrace_0x52OnATaskNotRunning_ReportsNothing()
        {
            var code = TaskOp(0x52, 0, "s003").Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 136 });
            var traces = TraceTasks(vm);
            vm.Tick(Frame);
            Assert.Empty(traces);
        }

        [Fact]
        public void TaskTrace_ATaskOfNoLength_StartsAndFinishesOnTheSameTick()
        {
            // The resource has no routine "zzzz": the task lasts no frames.
            var code = Start(0, "zzzz").Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 136 });
            var traces = TraceTasks(vm);
            vm.Tick(Frame);
            Assert.Equal(new[]
            {
                (true, 30840, "zzzz", Npc, 0f, MotionEndReason.Finished),
                (false, 30840, "zzzz", Npc, 0f, MotionEndReason.Finished),
            }, traces);
        }

        [Fact]
        public void TaskTrace_AZoneSchedulerStoppedBy0x51_IsReportedUnderTheZoneSchedulerFile()
        {
            // 2D sc00 ; 51 end sc00 ; 00 (the routine would run 80 frames)
            var code = ZoneOp(0x2D, "sc00").Concat(ZoneOp(0x51, "sc00")).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            host.ZoneRoutineFrames["sc00"] = 80;
            var vm = Make(code, host, new uint[] { 9 });
            var traces = TraceTasks(vm);
            vm.Tick(Frame);
            Assert.Equal(new[]
            {
                (true, EventVm.ZoneSchedulerFileId, "sc00", Npc, 80f, MotionEndReason.Finished),
                (false, EventVm.ZoneSchedulerFileId, "sc00", Npc, 0f, MotionEndReason.Stopped),
            }, traces);
        }
    }
}

// tests/Gordian.Engine.Tests/Timing/GameStepEventTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Engine.Input;
using Gordian.Engine.Tests.Resources;
using Gordian.Engine.Timing;
using Xunit;

namespace Gordian.Engine.Tests.Timing
{
    /// <summary>
    /// The event VM in normal play (#964): it advances on the game step, whole 60 Hz frames of the game clock 30 times a
    /// second as retail's does, not on the 16 ms input tick with fractional real time.
    /// </summary>
    public class GameStepEventTests
    {
        private const uint Actor = 0x010F0061;

        private static byte[] Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        /// <summary>An event on <see cref="Actor"/> that waits <paramref name="frames"/> 60 Hz frames (0x1C) and ends (0x21).</summary>
        private static (EventDialogController Events, PlayerLocomotionController Locomotion) Start(uint frames)
        {
            var code = new byte[] { 0x1C }.Concat(Ref(0)).Concat(new byte[] { 0x21 }).ToArray();
            var script = EventDatBuilder.Build((Actor, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { frames }, code));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var events = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            events.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden");
            parser.World.UpsertEntity(new WorldEntity(Actor, (ushort)(Actor & 0x3FF), EntityType.Npc));
            var locomotion = new PlayerLocomotionController(new InputState(), InputProfile.CreateCompact(), parser.World, parser.LocalPlayer)
            {
                Events = events,
            };
            parser.Progression.StartEvent(Actor, 0x60, 0, 155, 0);
            return (events, locomotion);
        }

        [Fact]
        public void TheInputTick_LeavesTheEventToTheGameStep()
        {
            var (events, locomotion) = Start(4);
            for (int i = 0; i < 60; i++) locomotion.Update(TimeSpan.FromMilliseconds(16));
            Assert.False(events.IsActive); // never started: starting is the game step's too
            events.Tick(GameFrameClock.StepTime(2));
            Assert.True(events.IsActive);
            for (int i = 0; i < 60; i++) locomotion.Update(TimeSpan.FromMilliseconds(16));
            Assert.True(events.IsActive);
            Assert.Equal(0, events.RunningScene!.ClockFrames);
        }

        [Theory]
        // The event begins on the first step and the script starts the wait on the second, counting no time (#989); then
        // 2 + 2 frames run out a 4-frame wait on the fourth step and the end runs on the fifth.
        [InlineData(4u, 5)]
        [InlineData(5u, 6)] // an odd wait runs out on the step after: retail's steps are whole pairs of frames
        [InlineData(6u, 6)]
        public void AWait_RunsOutOnAWholeStep(uint frames, int expectedSteps)
        {
            var (events, _) = Start(frames);
            var clocks = new List<double>();
            int steps = 0;
            do
            {
                events.Tick(GameFrameClock.StepTime(2));
                steps++;
                if (events.RunningScene is { } scene) clocks.Add(scene.ClockFrames);
            }
            while (events.IsActive && steps < 20);
            Assert.Equal(expectedSteps, steps);
            // The event clock counts whole frames, two a step at 30 updates a second (the step time rounds up by under 100 ns).
            Assert.All(clocks.Select((c, i) => (c, i)), x => Assert.Equal(2.0 * x.i, x.c, 3));
        }

        [Fact]
        public void ALateUpdate_StepsTheWaitByTheFramesItMissed()
        {
            // 30 updates a second, then one 200 ms hitch: the next four steps are 4 frames each (GameFrameClock), so a
            // 12-frame wait started on time runs out in fewer, larger steps, as on retail.
            var clock = new GameFrameClock(0);
            long t = System.Diagnostics.Stopwatch.Frequency;
            long slot = System.Diagnostics.Stopwatch.Frequency / 30;
            var (events, _) = Start(12);
            var steps = new List<int>();
            long[] gaps = { slot, slot, slot, slot, System.Diagnostics.Stopwatch.Frequency / 5, slot, slot, slot, slot, slot };
            foreach (long gap in gaps)
            {
                t += gap;
                int frames = clock.Advance(t);
                if (!events.IsActive && steps.Count > 0) break;
                events.Tick(GameFrameClock.StepTime(frames));
                steps.Add(frames);
            }
            // The event begins on the first update and the script starts the wait on the second, counting no time (#989);
            // then 2 + 2 (4), then the hitch's 4s: 8, 12 -> runs out, and the end runs on the next step.
            Assert.Equal(new[] { 2, 2, 2, 2, 4, 4, 4 }, steps.ToArray());
            Assert.False(events.IsActive);
        }
    }
}

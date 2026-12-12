// tests/Gordian.Engine.Tests/Capture/CaptureTimelineTests.cs
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Gordian.Core.Animation;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Capture;
using Gordian.Engine.Events;
using Gordian.Engine.Input;
using Gordian.Engine.Tests.Resources;
using Gordian.Engine.Timing;
using Gordian.Engine.Ui;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Capture
{
    /// <summary>
    /// The capture timeline on a scripted event, frame by frame at 30 fps: the event's begin and clock, its packets, the
    /// effect its 0x2C starts, the gate held by that effect for 2 s, the self-press through the session's input (the
    /// locomotion update reads it as it reads a key the player presses), and the event's end.
    /// </summary>
    public class CaptureTimelineTests
    {
        private const uint Crystal = 0x010E6089;
        private const uint Player = 0x01000001;

        private static byte[] Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        private static IEnumerable<byte> U32(uint value) => BitConverter.GetBytes(value);

        /// <summary>
        /// Event 155 on the crystal: <c>2C</c> it plays its own <c>bind</c> toward the player, <c>1D</c> shows message 0 (a
        /// prompt), <c>23</c> waits for it, <c>1C</c> waits 10 frames (immediate 1), <c>21</c> ends.
        /// </summary>
        private static byte[] Script()
        {
            var code = new byte[] { 0x2C }.Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF0)).Concat(Encoding.ASCII.GetBytes("bind"))
                .Concat(new byte[] { 0x1D }).Concat(Ref(0)).Concat(new byte[] { 0x23, 0x1C }).Concat(Ref(1)).Concat(new byte[] { 0x21 }).ToArray();
            return EventDatBuilder.Build((Crystal, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 0, 10 }, code));
        }

        /// <summary>Event 155 showing message 0 twice: <c>1D</c> 0, <c>23</c>, <c>1D</c> 0, <c>23</c>, <c>21</c>.</summary>
        private static byte[] SameLineTwiceScript()
        {
            var code = new byte[] { 0x1D }.Concat(Ref(0)).Concat(new byte[] { 0x23, 0x1D }).Concat(Ref(0)).Concat(new byte[] { 0x23, 0x21 }).ToArray();
            return EventDatBuilder.Build((Crystal, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 0 }, code));
        }

        /// <summary>One presented frame at 30 fps: two 60 Hz ticks.</summary>
        private const float FrameSeconds = 2f / 60f;

        private sealed class Rig
        {
            public required PacketParser Parser;
            public required EventDialogController Events;
            public required PlayerLocomotionController Locomotion;
            public required CaptureTimeline Timeline;
            public required CaptureSettings Settings;
            public EntityModel? CrystalModel;
            public readonly List<CaptureRow> Rows = new();

            /// <summary>One presented frame: the update with the press around it, the renderer's advance, then the row.</summary>
            public CaptureRow Frame()
            {
                Timeline.StepFrames = 2;
                Timeline.BeforeTick();
                // The game step, then the input tick, as the capturing viewport runs them.
                Events.Tick(GameFrameClock.StepTime(2));
                Locomotion.Update(GameFrameClock.StepTime(2));
                Timeline.AfterTick();
                // The renderer's advance: with no model (the crystal's is CrystalModel, if any), a queued gesture is dropped as a
                // model-less entity's is.
                foreach (var entity in Parser.World.GetAllEntities())
                    entity.Animation.Advance(FrameSeconds, AnimationCategory.Idle, 0, entity.ServerId == Crystal ? CrystalModel : null);
                var row = Timeline.EndFrame(Rows.Count, stamped: Settings.Stamp).Row;
                Rows.Add(row);
                return row;
            }
        }

        /// <summary>
        /// Event 155 on the crystal asking a query: <c>24</c> message 0 (default row 0, none hidden), <c>25</c> waits for the
        /// answer, <c>21</c> ends.
        /// </summary>
        private static byte[] QueryScript() =>
            EventDatBuilder.Build((Crystal, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 0, 0, 0 },
                new byte[] { 0x24 }.Concat(Ref(0)).Concat(Ref(1)).Concat(Ref(2)).Concat(new byte[] { 0x25, 0x21 }).ToArray()));

        /// <summary>A query message: a comment line, then (0x0B) its rows, one per line (0x07).</summary>
        private static byte[] QueryMessage() =>
            Encoding.ASCII.GetBytes("Participate in the experiment?").Concat(new byte[] { 0x0B })
                .Concat(Encoding.ASCII.GetBytes("I'd love to.")).Concat(new byte[] { 0x07 })
                .Concat(Encoding.ASCII.GetBytes("I'm not sure it's for me.")).ToArray();

        /// <summary>The retail "query" window's frame and rows, so the menus can open the query (StockUiQueryMenuTests).</summary>
        private static UiResourceLibrary QueryLibrary() =>
            UiResourceLibrary.FromDefinitions(new[]
            {
                new UiMenuDefinition
                {
                    Name = StockUiMenuController.QueryMenu,
                    Frame = new UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88 },
                    Buttons = new List<UiMenuButton>
                    {
                        new() { ButtonId = 1, X = 28, Y = 28, Width = 132, Height = 16, NavUp = 1, NavDown = 2, NavLeft = 1, NavRight = 1 },
                        new() { ButtonId = 2, X = 28, Y = 48, Width = 132, Height = 16, NavUp = 1, NavDown = 3, NavLeft = 2, NavRight = 2 },
                        new() { ButtonId = 3, X = 28, Y = 68, Width = 132, Height = 16, NavUp = 2, NavDown = 3, NavLeft = 3, NavRight = 3 },
                    },
                },
            });

        /// <summary>
        /// The rig: the event controller on a packet parser, the player and the crystal, and the locomotion update reading
        /// the input. With <paramref name="query"/>, the query event and an action service whose menus take the menu keys.
        /// <paramref name="message"/> replaces the scripted event's message 0 (a prompt by default). With
        /// <paramref name="crystalModel"/>, the renderer's pass advances the crystal with it, and the crystal has stood idle
        /// for 70 frames before the event (two loops of a 1 s idle done).
        /// </summary>
        private static Rig Start(bool query = false, byte[]? message = null, EntityModel? crystalModel = null, byte[]? eventScript = null)
        {
            byte[] script = eventScript ?? (query ? QueryScript() : Script());
            var dialog = ZoneDialogTableTests.BuildDialogDat(query ? QueryMessage()
                : message ?? Encoding.ASCII.GetBytes("Set this as your home point?").Concat(new byte[] { 0x7F, 0x31, 0x00 }).ToArray());
            var parser = new PacketParser(new SessionProfile(), (_, _) => Task.CompletedTask);
            var events = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : id == ZoneDialogTable.GetFileId(0) ? dialog : null);
            PlayerActionService? service = null;
            if (query)
            {
                var profileState = new SessionProfile();
                Task Send(ReadOnlyMemory<byte> chunk, bool urgent) => Task.CompletedTask;
                service = new PlayerActionService(profileState, parser.World, parser.LocalPlayer,
                    new CombatPacketModule(new CombatState(), parser.LocalPlayer, Send), new ChatPacketModule(Send),
                    new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(parser.World, parser.LocalPlayer, Send),
                    new LifecyclePacketModule(profileState, Send), Send);
                service.Menus.Library = QueryLibrary();
            }
            events.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new StockUiChat(),
                service?.Menus ?? new StockUiMenuController(), () => "Akaden");
            parser.LocalPlayer.ServerId = Player;
            parser.World.UpsertEntity(new WorldEntity(Player, 1, EntityType.Player) { Name = "Akaden" });
            var crystal = new WorldEntity(Crystal, 0x89, EntityType.Npc) { Name = "Home Point #1" };
            parser.World.UpsertEntity(crystal);
            if (crystalModel != null)
            {
                for (int f = 0; f < 70; f++) crystal.Animation.Advance(FrameSeconds, AnimationCategory.Idle, 0, crystalModel);
            }
            var input = new InputState();
            var profile = KeyboardLayout.Catalog(KeyboardMode.Full); // Confirm on Enter, as the keyboard layouts bind it
            var locomotion = new PlayerLocomotionController(input, profile, parser.World, parser.LocalPlayer, service) { Events = events };
            var settings = new CaptureSettings();
            var timeline = new CaptureTimeline(events, parser.World, parser.LocalPlayer, input, () => profile, settings);
            return new Rig { Parser = parser, Events = events, Locomotion = locomotion, Timeline = timeline, Settings = settings, CrystalModel = crystalModel };
        }

        private static string Json(CaptureRow row)
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer)) row.WriteJson(json, row.Frame * 33333);
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        /// <summary>Starts event 155 and runs frames until it ends (at most 200).</summary>
        private static Rig RunScriptedEvent()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            do rig.Frame(); while (rig.Rows.Count < 200 && rig.Rows[^1].EventEnd == null);
            return rig;
        }

        /// <summary>
        /// The event begins on frame 0 (tick 0, clock 0) and its script runs from the next frame (#989): the effect its 0x2C
        /// starts and the prompt behind it show on frame 1, at clock 2.
        /// </summary>
        [Fact]
        public void ScriptedEvent_FirstFrame_IsTickZero_WithTheEffectAndThePromptOnTheNext()
        {
            var rows = RunScriptedEvent().Rows;
            var first = rows[0];
            Assert.Equal(155, first.EventBegin);
            Assert.Equal((155, Crystal, 0L), first.Event);
            Assert.Empty(first.Starts);

            var second = rows[1];
            Assert.Null(second.EventBegin);
            Assert.Equal((155, Crystal, 2L), second.Event);
            var effect = Assert.Single(second.Starts);
            Assert.Equal((Crystal, "Home Point #1", CaptureItemKind.Effect, "bind"), (effect.Entity, effect.EntityName, effect.Kind, effect.Name));
            Assert.Equal(CaptureDialogState.Prompt, second.Dialog!.Value.State);
            Assert.Equal(0, second.Dialog.Value.Message);
            Assert.Equal(CaptureGateState.Closed, second.Gate!.Value.State);
            Assert.Equal(new[] { $"effect 0x{Crystal:X8} bind" }, second.Gate.Value.HeldBy);
            Assert.Equal(false, second.CameraMoving);
            Assert.Equal("F000001 E0155 c00002 | +1", second.Stamp); // the stamp names routines and lone clips, and counts effects
        }

        /// <summary>
        /// The controller does not tick the scene on the frame the event starts (tick 0): the script's 0x2C and prompt are not
        /// run and the scene's clock reads 0; the next controller frame runs the script's first tick and the clock reads that
        /// frame's delay (#989).
        /// </summary>
        [Fact]
        public void EventStart_TheScriptRunsOnTheControllersNextFrame_AndTheClockCountsFromIt()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);

            rig.Events.Tick(GameFrameClock.StepTime(2));
            var scene = rig.Events.RunningScene;
            Assert.NotNull(scene);
            Assert.True(rig.Events.IsActive);
            Assert.Equal(0d, scene.ClockFrames);
            Assert.False(rig.Events.IsWaitingForConfirm); // the 0x1D prompt is not up yet

            rig.Events.Tick(GameFrameClock.StepTime(2));
            Assert.Same(scene, rig.Events.RunningScene);
            Assert.Equal(2d, scene.ClockFrames, 4);
            Assert.True(rig.Events.IsWaitingForConfirm);
        }

        [Fact]
        public void EventPackets_AreListed_OthersAreNot()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Timeline.OnPacket(null, new PacketLogEntry { Direction = PacketDirection.Inbound, PacketId = 0x034 });
            rig.Timeline.OnPacket(null, new PacketLogEntry { Direction = PacketDirection.Inbound, PacketId = 0x00D }); // not an event packet
            Assert.Equal(new[] { new CapturePacket(true, 0x034) }, rig.Frame().Packets);
        }

        [Fact]
        public void EventClock_CountsTheVmsFrameDelays_TwoAFrame()
        {
            var rows = RunScriptedEvent().Rows;
            for (int f = 0; f < rows.Count - 1; f++) Assert.Equal(2L * f, rows[f].Event!.Value.Clock);
        }

        [Fact]
        public void ScriptedEvent_TheGateHoldsForTheEffect_AndThePressAdvancesIt()
        {
            var rows = RunScriptedEvent().Rows;
            // The effect, started on frame 1 (#989), holds the gate for 2 s (120 ticks: 60 frames), then the hold of 15
            // frames, then the press.
            int open = rows.FindIndex(r => r.Gate is { State: CaptureGateState.Open });
            Assert.Equal(61, open);
            Assert.StartsWith("F000061 E0155 c00122 | GATE", rows[open].Stamp);
            int press = rows.FindIndex(r => r.Press != null);
            Assert.Equal(76, press);
            Assert.Equal(new CapturePress(CapturePressKind.Advance, null, false), rows[press].Press);
            Assert.StartsWith("F000076 E0155 c00152 | GATE ADV", rows[press].Stamp);
            // The press went through the input: the prompt closed on that frame, and the script went on to its end. The press
            // row keeps the gate it was pressed under.
            Assert.Equal(CaptureDialogState.None, rows[press].Dialog!.Value.State);
            Assert.Equal(CaptureGateState.Open, rows[press].Gate!.Value.State);
            var end = rows[^1];
            Assert.Equal((155, EventEndReason.Finished), end.EventEnd);
            Assert.Null(end.Event);
            Assert.InRange(end.Frame, press + 5, press + 8); // the 10-frame wait, at 2 a frame
        }

        [Fact]
        public void JsonRow_LeavesEmptyFieldsOut()
        {
            string json = Json(RunScriptedEvent().Rows[2]); // the frame after the script's first (#989)
            Assert.DoesNotContain("\"starts\"", json);
            Assert.DoesNotContain("\"press\"", json);
            Assert.Contains("\"gate\":{\"state\":\"closed\",\"held_by\":[\"effect 0x010E6089 bind\"]}", json);
            Assert.Contains("\"event\":{\"id\":155,\"actor\":\"0x010E6089\",\"clock\":4}", json);
        }

        [Fact]
        public void OutboundPacket_LoggedAgainOrResent_IsListedOnce()
        {
            var rig = Start();
            // 0x05B, 20 bytes: the module logs the payload, each datagram the whole sub-packet with its own sequence.
            byte[] payload = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
            byte[] Whole(ushort sequence) => new byte[] { 0x5B, 0x0A, (byte)sequence, (byte)(sequence >> 8) }.Concat(payload).ToArray();
            rig.Timeline.OnPacket(null, new PacketLogEntry { Direction = PacketDirection.Outbound, PacketId = 0x05B, RawBytes = payload });
            rig.Timeline.OnPacket(null, new PacketLogEntry { Direction = PacketDirection.Outbound, PacketId = 0x05B, RawBytes = Whole(7) });
            rig.Timeline.OnPacket(null, new PacketLogEntry { Direction = PacketDirection.Outbound, PacketId = 0x05B, RawBytes = Whole(8) });
            Assert.Equal(new[] { new CapturePacket(false, 0x05B) }, rig.Frame().Packets);
        }

        [Fact]
        public void QueryAnswer_PressFrameAndTheFramesUntilTheMenuCloses_NeitherWaitNorPause()
        {
            var rig = Start(query: true);
            rig.Settings.SetChoices(new[] { 2 });
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            do rig.Frame(); while (rig.Rows.Count < 200 && rig.Rows[^1].EventEnd == null);

            // The query opens on frame 1, the script's first (#989).
            var first = rig.Rows[1];
            Assert.Equal((CaptureDialogState.Choice, (int?)0), (first.Dialog!.Value.State, first.Dialog.Value.Message));
            Assert.Equal(new[] { "I'd love to.", "I'm not sure it's for me." }, first.Dialog.Value.Options);
            // Nothing holds the gate: open on frame 1, where the answer is taken; the cursor moves down a row on frame 2, during
            // the hold, and the confirm comes on frame 16, the hold's end.
            Assert.Equal(CaptureGateState.Open, first.Gate!.Value.State);
            int press = rig.Rows.FindIndex(r => r.Press != null);
            Assert.Equal(16, press);
            var pressed = rig.Rows[press];
            Assert.Equal(new CapturePress(CapturePressKind.Choice, 2, false), pressed.Press);
            Assert.Equal("F000016 E0155 c00032 | GATE ADV", pressed.Stamp);
            // The press frame and the frames until the menu closes: the gate is open (and stamped), nothing waits or pauses.
            for (int f = press; f < rig.Rows.Count && rig.Rows[f].Dialog is { State: CaptureDialogState.Choice }; f++)
            {
                Assert.Equal(CaptureGateState.Open, rig.Rows[f].Gate!.Value.State);
                Assert.False(rig.Rows[f].Pause);
                Assert.DoesNotContain("CHOICE", rig.Rows[f].Stamp);
                Assert.Contains("GATE", rig.Rows[f].Stamp);
            }
            Assert.DoesNotContain(rig.Rows, r => r.Pause || r.Gate is { State: CaptureGateState.Waiting });
            Assert.Equal((155, EventEndReason.Finished), rig.Rows[^1].EventEnd);
            Assert.Equal(1, rig.Events.WorkZone.Selection); // the second row, 0-based
        }

        [Fact]
        public void QueryConfirm_WaitsUntilTheCursorIsOnTheRow()
        {
            // A one-frame hold: the query opens on frame 1 (#989) and the gate asks for the press on frame 2, but the cursor
            // reaches row 2 only on frame 2, so the confirm waits a frame for it.
            var rig = Start(query: true);
            rig.Settings.SetChoices(new[] { 2 });
            rig.Settings.HoldFrames = 1;
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            do rig.Frame(); while (rig.Rows.Count < 60 && rig.Rows[^1].EventEnd == null);
            int press = rig.Rows.FindIndex(r => r.Press != null);
            Assert.Equal(3, press);
            Assert.Equal(new CapturePress(CapturePressKind.Choice, 2, false), rig.Rows[press].Press);
            Assert.Equal(1, rig.Events.WorkZone.Selection);
        }

        [Fact]
        public void QueryWithNoAnswer_WaitsAndPauses_UntilChooseAddsOne()
        {
            var rig = Start(query: true);
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            for (int f = 0; f < 30; f++) rig.Frame();
            // From frame 1, where the script asks the query (#989).
            Assert.All(rig.Rows.Skip(1), r => Assert.Equal((CaptureGateState.Waiting, true), (r.Gate!.Value.State, r.Pause)));
            Assert.EndsWith("| CHOICE", rig.Rows[^1].Stamp);

            rig.Settings.AddChoice(1);
            while (rig.Rows.Count < 200 && rig.Rows[^1].EventEnd == null) rig.Frame();
            int press = rig.Rows.FindIndex(r => r.Press != null);
            // The hold passed long ago: frame 30 sees the answer, frame 31 confirms it (row 1 is already under the cursor).
            Assert.Equal(31, press);
            Assert.Equal(new CapturePress(CapturePressKind.Choice, 1, false), rig.Rows[press].Press);
            Assert.False(rig.Rows[press].Pause);
            Assert.Equal(0, rig.Events.WorkZone.Selection);
        }

        [Fact]
        public void ClipStart_WritesItsRoutineLoopsAndBlendIn_ARoutineStartNoneOfThem()
        {
            var row = new CaptureRow
            {
                Frame = 7,
                Starts = new[]
                {
                    new CaptureStart(0x010E62B1, "Gondebaud", CaptureItemKind.Routine, "tlk0", Length: 239),
                    new CaptureStart(0x010E62B1, "Gondebaud", CaptureItemKind.Clip, "ta00", "tlk0", false, 53, BlendIn: 4),
                    new CaptureStart(0x010E62B1, "Gondebaud", CaptureItemKind.Clip, "idl0", null, true, 128),
                },
            };
            string json = Json(row);
            Assert.Contains("{\"entity\":\"0x010E62B1\",\"entity_name\":\"Gondebaud\",\"kind\":\"routine\",\"name\":\"tlk0\",\"length\":239}", json);
            Assert.Contains("{\"entity\":\"0x010E62B1\",\"entity_name\":\"Gondebaud\",\"kind\":\"clip\",\"name\":\"ta00\",\"routine\":\"tlk0\",\"loops\":false,\"blend_in\":4,\"length\":53}", json);
            Assert.Contains("{\"entity\":\"0x010E62B1\",\"entity_name\":\"Gondebaud\",\"kind\":\"clip\",\"name\":\"idl0\",\"loops\":true,\"length\":128}", json);
        }

        [Fact]
        public void ManualMode_NeverPresses()
        {
            var rig = Start();
            rig.Settings.SetMode(CaptureAdvanceMode.Manual);
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            for (int f = 0; f < 120; f++) rig.Frame();
            Assert.DoesNotContain(rig.Rows, r => r.Press != null);
            Assert.Equal(CaptureGateState.Open, rig.Rows[^1].Gate!.Value.State);
            Assert.True(rig.Events.IsWaitingForConfirm);
        }

        [Fact]
        public void StampOff_ChangesNothingElse()
        {
            var on = Start();
            var off = Start();
            off.Settings.Stamp = false;
            on.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            off.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            for (int f = 0; f < 90; f++)
            {
                on.Frame();
                off.Frame();
            }
            for (int f = 0; f < 90; f++)
            {
                Assert.Null(off.Rows[f].Stamp);
                string withStamp = Json(on.Rows[f]);
                string withoutStamp = Json(off.Rows[f]);
                Assert.Equal(withStamp.Substring(0, withStamp.IndexOf(",\"stamp\"", StringComparison.Ordinal)) + "}", withoutStamp);
            }
        }

        /// <summary>
        /// The frame's steps without the renderer's pass, as for an actor the renderer does not draw: a gesture the script
        /// queued on it is not taken in.
        /// </summary>
        [Fact]
        public void GestureQueuedOnAnActorNotDrawn_HoldsTheGateAsPending()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            CaptureRow row = null!;
            for (int f = 0; f < 2; f++) // the start frame, then the script's first (#989)
            {
                rig.Timeline.StepFrames = 2;
                rig.Timeline.BeforeTick();
                rig.Events.Tick(GameFrameClock.StepTime(2));
                rig.Locomotion.Update(GameFrameClock.StepTime(2));
                rig.Timeline.AfterTick();
                row = rig.Timeline.EndFrame(f, stamped: false).Row;
            }
            // The script's 0x2C bind is both a gesture on the crystal's body and an effect; the routine comes first.
            Assert.Equal(new[] { $"routine pending 0x{Crystal:X8} bind", $"effect 0x{Crystal:X8} bind" }, row.Gate!.Value.HeldBy);
            Assert.Equal(CaptureGateState.Closed, row.Gate.Value.State);
        }

        [Fact]
        public void GestureDroppedByTheRenderersPass_NoLongerHoldsTheGate()
        {
            // The rig's renderer pass advances the crystal with no model, which drops the queued gesture.
            var first = RunScriptedEvent().Rows[1]; // the script's first frame (#989)
            Assert.DoesNotContain(first.Gate!.Value.HeldBy, h => h.StartsWith("routine pending", StringComparison.Ordinal));
        }

        /// <summary>
        /// A task of the main scheduler on the crystal holds the gate as a routine from the frame it starts until the update
        /// after its length runs out (#984): 10 frames, at 2 a frame, end on the sixth update after it starts.
        /// </summary>
        [Fact]
        public void SchedulerTask_HoldsTheGateAsARoutine_UntilItRunsOut()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            rig.Frame(); // the script's first frame, which counts no time (#989)
            var scene = rig.Events.RunningScene!;
            scene.AddTask(scene.NewTaskId(), 30840, BitConverter.ToUInt32(Encoding.ASCII.GetBytes("s001")), Crystal, Crystal, 10);
            for (int f = 0; f < 7; f++) rig.Frame();

            string hold = $"routine 0x{Crystal:X8} s001";
            var started = rig.Rows[2];
            Assert.Equal(new[] { hold, $"effect 0x{Crystal:X8} bind" }, started.Gate!.Value.HeldBy);
            Assert.Contains(started.Starts, s => (s.Entity, s.Kind, s.Name, s.Length) == (Crystal, CaptureItemKind.Routine, "s001", 10));
            for (int f = 3; f <= 6; f++) Assert.Contains(hold, rig.Rows[f].Gate!.Value.HeldBy);
            var ended = rig.Rows[7];
            Assert.DoesNotContain(hold, ended.Gate!.Value.HeldBy);
            Assert.Contains(ended.Ends, e => (e.Entity, e.Kind, e.Name, e.Why) == (Crystal, CaptureItemKind.Routine, "s001", MotionEndReason.Finished));
        }

        /// <summary>
        /// Two tasks with the same file, routine and caster but different targets are two tasks: when the shorter one runs
        /// out (4 frames, ending on the third update), the longer one (10 frames) still holds the gate until its own end.
        /// </summary>
        [Fact]
        public void SchedulerTasks_OnDifferentTargets_HoldTheGateUntilTheLastEnds()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            rig.Frame(); // the script's first frame, which counts no time (#989)
            var scene = rig.Events.RunningScene!;
            uint tag = BitConverter.ToUInt32(Encoding.ASCII.GetBytes("s001"));
            scene.AddTask(scene.NewTaskId(), 30840, tag, Crystal, Crystal, 4);
            scene.AddTask(scene.NewTaskId(), 30840, tag, Crystal, Player, 10);
            for (int f = 0; f < 7; f++) rig.Frame();

            string hold = $"routine 0x{Crystal:X8} s001";
            Assert.Equal(2, rig.Rows[2].Gate!.Value.HeldBy.Count(h => h == hold));
            Assert.Equal(2, rig.Rows[3].Gate!.Value.HeldBy.Count(h => h == hold));
            var firstEnded = rig.Rows[4];
            Assert.Single(firstEnded.Ends, e => (e.Entity, e.Kind, e.Name, e.Why) == (Crystal, CaptureItemKind.Routine, "s001", MotionEndReason.Finished));
            for (int f = 4; f <= 6; f++) Assert.Single(rig.Rows[f].Gate!.Value.HeldBy, h => h == hold);
            Assert.DoesNotContain(hold, rig.Rows[7].Gate!.Value.HeldBy);
        }

        /// <summary>
        /// #969: a clip first traced as a play-once step that then reports loops (a turn routine's idle step carried on after
        /// 0x70's TurnCancel) counts as looping on its own cycle: it settles at its first loop at least max(one cycle, 120)
        /// ticks in, not at the step's length.
        /// </summary>
        [Fact]
        public void AStepThatReportsLoops_SettlesOnItsCycle()
        {
            var motion = new CaptureTimeline.ActorMotion();
            CaptureTimeline.Apply(motion, new MotionTrace(MotionTraceKind.Started, MotionTracePart.Clip, "idl0", "@tl0", Loops: false,
                LengthTicks: 240, LoopEndTicks: 0, Count: 0, MotionEndReason.Replaced));
            CaptureTimeline.Apply(motion, new MotionTrace(MotionTraceKind.Looped, MotionTracePart.Clip, "idl0", null, Loops: true,
                LengthTicks: 128, LoopEndTicks: 128, Count: 1, MotionEndReason.Replaced));

            Assert.True(motion.Loops);
            Assert.Equal(128, motion.CycleTicks);
            Assert.True(CaptureGate.IsLoopSettled(motion.CycleTicks, motion.LastLoopEndTicks));
        }

        /// <summary>A line that closes by itself (0x7F 0x34 n, then the prompt code) shows as <c>showing</c>, not a prompt.</summary>
        [Fact]
        public void TimedLine_IsShowing()
        {
            var rig = Start(message: Encoding.ASCII.GetBytes("The crystal hums.").Concat(new byte[] { 0x7F, 0x34, 0x02, 0x7F, 0x31, 0x00 }).ToArray());
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            var shown = rig.Frame(); // the script's first frame (#989)
            Assert.Equal((CaptureDialogState.Showing, (int?)0), (shown.Dialog!.Value.State, shown.Dialog.Value.Message));
        }

        /// <summary>
        /// An event the server cancels (S2C 0x052) or a new event drops ends as <c>server</c>, on the frame it is dropped.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EventDroppedByTheServer_EndsAsServer(bool newEvent)
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            if (newEvent) rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            else rig.Parser.Progression.CancelEventByServer();
            Assert.Equal((155, EventEndReason.Server), rig.Frame().EventEnd);
        }

        /// <summary>Cancel on the prompt, where the event allows it, ends the event as <c>player</c> at its 0x23.</summary>
        [Fact]
        public void PlayerCancelOnTheLine_EndsAsPlayer()
        {
            var rig = Start();
            rig.Settings.SetMode(CaptureAdvanceMode.Manual);
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            rig.Frame(); // the line shows on the script's first frame (#989)
            rig.Events.CancelLine();
            do rig.Frame(); while (rig.Rows.Count < 60 && rig.Rows[^1].EventEnd == null);
            Assert.Equal((155, EventEndReason.Player), rig.Rows[^1].EventEnd);
        }

        /// <summary>
        /// An actor the event walks (an event pose with a walking speed) is listed in <c>moving</c> and holds the gate as
        /// <c>moving 0xID</c>, after its effect, until it stops.
        /// </summary>
        [Fact]
        public void ActorWalkedByTheEvent_IsMoving_AndHoldsTheGate()
        {
            var rig = Start();
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            Assert.True(rig.Parser.World.TryGetByServerId(Crystal, out var crystal));
            crystal.EventPose = new EventPose(Vector3.Zero, 0, 2.5f);
            var walking = rig.Frame();
            Assert.Equal(new[] { Crystal }, walking.Moving);
            Assert.Equal(new[] { $"effect 0x{Crystal:X8} bind", $"moving 0x{Crystal:X8}" }, walking.Gate!.Value.HeldBy);

            crystal.EventPose = crystal.EventPose with { Speed = 0 };
            var stopped = rig.Frame();
            Assert.Empty(stopped.Moving);
            Assert.DoesNotContain($"moving 0x{Crystal:X8}", stopped.Gate!.Value.HeldBy);
        }

        /// <summary>
        /// The crystal's model (as <c>MotionTraceTests</c> builds one): a 1 s idle <c>idl</c>, and the script's <c>bind</c> as a
        /// one-shot 40-tick gesture playing clip <c>kn0</c> (as long, 8-tick blend-out).
        /// </summary>
        private static EntityModel CrystalModel()
        {
            static AnimationClip Clip(string name, float seconds) => new()
            {
                Name = name,
                KeyFrameDuration = 1f,
                NumFrames = (int)MathF.Round(seconds * 30f) + 1,
            };
            var model = new EntityModel { Name = "Crystal" };
            model.Animations["idl"] = Clip("idl", 1f);
            model.Animations["kn0"] = Clip("kn0", 40 / 60f);
            model.RawMotionRoutines["bind"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(40,
                MotionRoutineBuilder.PlayClip("kn0?", 0, 40, 0, 8, 1)), "bind")!;
            model.RebuildMotionRoutines();
            return model;
        }

        /// <summary>Event 155 with the crystal drawn with <see cref="CrystalModel"/>, run for <paramref name="frames"/> frames.</summary>
        private static List<CaptureRow> RunWithCrystalModel(int frames)
        {
            var rig = Start(crystalModel: CrystalModel());
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            for (int f = 0; f < frames; f++) rig.Frame();
            return rig.Rows;
        }

        /// <summary>
        /// The script's <c>bind</c>, played on the crystal's body, holds the gate as its routine and its clip from the frame it
        /// starts (frame 1, the script's first, #989) until it ends: its 40 ticks, tick 0 shown on frame 1, are over
        /// on frame 21, where the clip ends; the routine ends on the frame after (#966).
        /// </summary>
        [Fact]
        public void GestureOnTheBody_HoldsTheGateAsItsRoutineAndClip_UntilItEnds()
        {
            var rows = RunWithCrystalModel(23);
            string routine = $"routine 0x{Crystal:X8} bind", clip = $"clip 0x{Crystal:X8} kn00";
            Assert.Equal(new[] { routine, clip, $"effect 0x{Crystal:X8} bind" }, rows[1].Gate!.Value.HeldBy);
            for (int f = 2; f <= 20; f++)
            {
                Assert.Contains(routine, rows[f].Gate!.Value.HeldBy);
                Assert.Contains(clip, rows[f].Gate!.Value.HeldBy);
            }
            Assert.Contains(routine, rows[21].Gate!.Value.HeldBy);
            Assert.DoesNotContain(clip, rows[21].Gate!.Value.HeldBy);
            Assert.DoesNotContain(routine, rows[22].Gate!.Value.HeldBy);
        }

        /// <summary>
        /// The row lists the body's motion on the frame it happens: on frame 1 (the script's first, #989) the idle is replaced
        /// and <c>bind</c> and its clip start; on frame 21 the clip finishes and the idle starts again, and on frame 22 the
        /// routine ends (#966).
        /// </summary>
        [Fact]
        public void GestureOnTheBody_RowsListItsStartsAndEnds_OnTheirFrames()
        {
            var rows = RunWithCrystalModel(23);
            Assert.Empty(rows[0].Starts);
            Assert.Empty(rows[0].Ends);

            var first = rows[1];
            Assert.Contains(first.Starts, s => (s.Entity, s.EntityName, s.Kind, s.Name, s.Length) == (Crystal, "Home Point #1", CaptureItemKind.Routine, "bind", 40));
            Assert.Contains(first.Starts, s => (s.Entity, s.Kind, s.Name, s.Routine, s.Loops, s.Length) == (Crystal, CaptureItemKind.Clip, "kn00", "bind", false, 40));
            Assert.Equal(new[] { new CaptureEnd(Crystal, CaptureItemKind.Clip, "idl0", MotionEndReason.Replaced) }, first.Ends);

            var ended = rows[21];
            Assert.Equal(new[] { new CaptureEnd(Crystal, CaptureItemKind.Clip, "kn00", MotionEndReason.Finished) }, ended.Ends);
            Assert.Contains(ended.Starts, s => (s.Entity, s.Kind, s.Name, s.Routine, s.Loops) == (Crystal, CaptureItemKind.Clip, "idl0", null, true));
            Assert.Equal(new[] { new CaptureEnd(Crystal, CaptureItemKind.Routine, "bind", MotionEndReason.Finished) }, rows[22].Ends);

            // Nothing of the gesture in between.
            for (int f = 2; f <= 20; f++)
            {
                Assert.Empty(rows[f].Ends);
                Assert.DoesNotContain(rows[f].Starts, s => s.Kind != CaptureItemKind.Effect);
            }
        }

        /// <summary>
        /// The idle coming back after the gesture is a looping clip: it holds the gate from the frame it starts until its last
        /// completed loop ends at least 120 ticks (two 60-tick cycles) into it, frame 81. Each completed cycle is a <c>loops</c>
        /// entry.
        /// </summary>
        [Fact]
        public void IdleAfterTheGesture_HoldsTheGateUntilItsLoopsSettle()
        {
            var rows = RunWithCrystalModel(90);
            string idle = $"clip 0x{Crystal:X8} idl0";

            var loops = rows.Where(r => r.Loops.Count > 0).Select(r => (r.Frame, Assert.Single(r.Loops))).ToList();
            Assert.Equal(2, loops.Count);
            var (firstFrame, firstLoop) = loops[0];
            var (secondFrame, secondLoop) = loops[1];
            Assert.Equal((new CaptureLoop(Crystal, "idl0", 1), new CaptureLoop(Crystal, "idl0", 2)), (firstLoop, secondLoop));
            // The idle starts on frame 21, whose two ticks finished the gesture (started on frame 1, #989): its cycles end 30
            // and 60 frames later.
            Assert.Equal((51L, 81L), (firstFrame, secondFrame));

            for (int f = 21; f < secondFrame; f++) Assert.Contains(idle, rows[f].Gate!.Value.HeldBy);
            Assert.DoesNotContain(idle, rows[(int)secondFrame].Gate!.Value.HeldBy);
        }

        /// <summary>A scene file: <c>c001</c>, a two-key route; <c>move</c> plays it over 60 frames; <c>fdo1</c> fades the scene to black over 60.</summary>
        private static EventSceneResource CaptureScene()
        {
            var route = new byte[CameraRoute.HeaderSize + 2 * CameraRoute.KeySize];
            BitConverter.GetBytes((ushort)2).CopyTo(route, 0x10);
            for (int k = 0; k < 2; k++)
            {
                int at = CameraRoute.HeaderSize + k * CameraRoute.KeySize;
                BitConverter.GetBytes(k * 10f).CopyTo(route, at); // eye X
                BitConverter.GetBytes(350f).CopyTo(route, at + 12); // focal length
                BitConverter.GetBytes((float)k).CopyTo(route, at + 32); // time
            }
            // fdo1's op 0x0F: fade to black (0x80 in the high byte of its third dword).
            var fade = MotionRoutineBuilder.Command(0x0F, 3, 0, 60);
            fade[11] = 0x80;
            var file = PresentationDatBuilder.Dat(
                PresentationDatBuilder.Section("evte", DatSectionType.Directory, new byte[16]),
                PresentationDatBuilder.Section("c001", DatSectionType.Route, route),
                PresentationDatBuilder.Routine("move", 60, MotionRoutineBuilder.Command(0x04, 6, 0, 60, "c001")),
                PresentationDatBuilder.Routine("fdo1", 60, fade),
                PresentationDatBuilder.Section("end ", DatSectionType.End, Array.Empty<byte>()));
            return EventSceneResource.Parse(file);
        }

        /// <summary>
        /// The event camera moving and a scene fade running hold the gate (<c>camera</c>, <c>fade</c>) after the actors'
        /// items, and let it go once they end.
        /// </summary>
        [Theory]
        [InlineData("move", "camera")]
        [InlineData("fdo1", "fade")]
        public void CameraMoveAndFade_HoldTheGate_UntilTheyEnd(string routine, string hold)
        {
            var rig = Start();
            double now = 0;
            rig.Events.Presentation.Clock = () => now;
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            rig.Frame();
            var resource = CaptureScene();
            rig.Events.Presentation.Play(1, resource, resource.Routines[routine], Vector3.Zero);
            now += 0.5;
            var during = rig.Frame();
            Assert.Equal(new[] { $"effect 0x{Crystal:X8} bind", hold }, during.Gate!.Value.HeldBy);
            now += 0.5; // the 60 frames are over
            Assert.DoesNotContain(hold, rig.Frame().Gate!.Value.HeldBy);
        }

        [Fact]
        public void SameMessageShownAgain_IsANewLine_WithItsOwnHold()
        {
            // The press closes the first line on its frame and the second opens on the next: same message, a new line whose
            // hold starts over, so it is pressed a hold after it opens, not on the 60-frame retry of a press that did not take.
            var rig = Start(eventScript: SameLineTwiceScript());
            rig.Parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            do rig.Frame(); while (rig.Rows.Count < 200 && rig.Rows[^1].EventEnd == null);
            var presses = rig.Rows.FindAll(r => r.Press != null).ConvertAll(r => (int)r.Frame);
            Assert.Equal(2, presses.Count);
            Assert.InRange(presses[1] - presses[0], CaptureSettings.DefaultHoldFrames, CaptureSettings.DefaultHoldFrames + 2);
            Assert.Equal((155, EventEndReason.Finished), rig.Rows[^1].EventEnd);
        }
    }
}

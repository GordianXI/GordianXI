// tests/Gordian.Engine.Tests/Events/EventRoutineEffectTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Animation;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Engine.Tests.Resources;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// The effects of an event's 0x2C (#750): the actor's own routine plays its effects toward the target as an S2C 0x038's
    /// do (the Home Point crystal's <c>bind</c> after "Set this as your home point"), and a shared <c>ROM/0/0</c> routine's
    /// colour (<c>kesu</c>) lasts until the event ends.
    /// </summary>
    public class EventRoutineEffectTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint Crystal = 0x010E6089;
        private const uint Player = 0x01000001;

        private static IEnumerable<byte> Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        private static IEnumerable<byte> U32(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            return bytes;
        }

        /// <summary>
        /// Event 155 on the crystal, opcode by opcode: <c>2C</c> the event's entity (0x7FFFFFF8) plays <paramref name="routine"/>
        /// toward the player (0x7FFFFFF0), <c>1C</c> waits 5 frames, <c>00</c> ends.
        /// </summary>
        private static byte[] Script(string routine)
        {
            var code = new byte[] { 0x2C }.Concat(U32(0x7FFFFFF8)).Concat(U32(0x7FFFFFF0)).Concat(System.Text.Encoding.ASCII.GetBytes(routine))
                .Concat(new byte[] { 0x1C }).Concat(Ref(0)).Concat(new byte[] { 0x00 }).ToArray();
            return EventDatBuilder.Build((Crystal, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 5 }, code));
        }

        /// <summary>A shared effects DAT (<c>ROM/0/0</c>) whose <c>kesu</c> fades its actor out over 90 frames (op 0x29).</summary>
        private static byte[] SharedEffects()
        {
            var fade = EffectRoutineBuilder.ColorCommand(0x29, 0, 90, 0x00808080);
            return ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine, EffectRoutineBuilder.BuildPayload(90, new List<byte[]> { fade }), "kesu");
        }

        private static (EventDialogController Controller, Gordian.Core.Network.PacketParser Parser, WorldEntity Crystal) Attached(string routine)
        {
            byte[] script = Script(routine);
            var shared = EventSceneResource.Parse(SharedEffects());
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null, () => shared);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden");
            parser.LocalPlayer.ServerId = Player;
            parser.World.UpsertEntity(new WorldEntity(Player, 1, EntityType.Player));
            parser.World.UpsertEntity(new WorldEntity(Crystal, 0x89, EntityType.Npc));
            Assert.True(parser.World.TryGetByServerId(Crystal, out var crystal));
            return (controller, parser, crystal);
        }

        private static List<ActorEffectRequest> Taken(WorldState world)
        {
            var taken = new List<ActorEffectRequest>();
            world.TakeActorEffects(world.CurrentZoneId, taken);
            return taken;
        }

        [Fact]
        public void OwnRoutine_PostsTheModelsEffectsTowardThePlayer()
        {
            var (controller, parser, _) = Attached("bind");

            parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            for (int i = 0; i < 3; i++) controller.Tick(Frame);

            var effect = Assert.Single(Taken(parser.World));
            Assert.Equal((Crystal, Player, "bind"), (effect.ActorServerId, effect.TargetServerId, effect.Routine));
            Assert.True(effect.FromEvent);
            Assert.False(effect.PlaysAsMotion); // the crystal has no motion called bind: the viewport starts its generators
        }

        [Fact]
        public void SharedRoutineColour_FadesTheActor_UntilTheEventEnds()
        {
            var (controller, parser, crystal) = Attached("kesu");

            parser.Progression.StartEvent(Crystal, 0x89, 0, 155, 0);
            for (int i = 0; i < 3; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.True(crystal.ActorColor.IsActive);
            Assert.True(Assert.Single(Taken(parser.World)).FromEvent); // so the viewport does not schedule the fade again

            for (int i = 0; i < 60 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.False(crystal.ActorColor.IsActive);
        }

        /// <summary>
        /// A 0x2C routine the body plays (the model's own <c>open</c>) carries its target on the gesture, where the motion's
        /// own generators play their target side, and tells the viewport not to start them a second time.
        /// </summary>
        [Fact]
        public void OwnRoutineTheBodyPlays_CarriesTheTarget_AndLeavesTheModelsEffectsToTheMotion()
        {
            var (controller, parser, crystal) = Attached("open");
            var model = new EntityModel { Name = "Crate" };
            model.Animations["op0"] = new AnimationClip { Name = "op0", KeyFrameDuration = 1f, NumFrames = 47 };
            model.RawMotionRoutines["open"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(93, MotionRoutineBuilder.PlayClip("op0?", 0, 93, 0, 0, 1)), "open")!;
            model.RebuildMotionRoutines();
            crystal.Animation.Advance(0f, AnimationCategory.Idle, 0, model);

            ((IEventVmHost)controller).PlayEntityMotion(Crystal, EventMotionSource.Own, 0, "open", Player);

            Assert.True(Assert.Single(Taken(parser.World)).PlaysAsMotion);
            crystal.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, model);
            Assert.Equal(("open", Player), (crystal.Animation.ActiveRequest?.Routine, crystal.Animation.ActiveRequest?.TargetId ?? 0));
        }

        /// <summary>A routine with no target posts its effects with none, so its target-side generators stay on the actor.</summary>
        [Fact]
        public void HostMotion_WithoutATarget_PostsNoTarget()
        {
            var (controller, parser, _) = Attached("bind");

            ((IEventVmHost)controller).PlayEntityMotion(Crystal, EventMotionSource.Own, 0, "bind", 0);

            var effect = Assert.Single(Taken(parser.World));
            Assert.Equal((Crystal, 0u), (effect.ActorServerId, effect.TargetServerId));
        }

        /// <summary>
        /// #969: an event turn's routine plays on a model that has it, as a body motion with none of a scheduler routine's
        /// effects; a model without it gets nothing queued, so the action it plays is not ended.
        /// </summary>
        [Fact]
        public void TurnRoutine_PlaysOnlyWhereTheModelHasIt_AndPostsNoEffects()
        {
            var (controller, parser, crystal) = Attached("bind");
            var model = new EntityModel { Name = "Walker" };
            model.Animations["wlk"] = new AnimationClip { Name = "wlk", KeyFrameDuration = 1f / 15f, NumFrames = 20 };
            model.RawMotionRoutines["@tl0"] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(255, MotionRoutineBuilder.PlayClip("wlk?", 15, 48, 30, 0, 0x1001)), "@tl0")!;
            model.RebuildMotionRoutines();
            crystal.Animation.Advance(0f, AnimationCategory.Idle, 0, model);

            Assert.Equal(0, ((IEventVmHost)controller).PlayEntityMotion(Crystal, EventMotionSource.Turn, 0, "@tr0", 0));
            crystal.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, model);
            Assert.Null(crystal.Animation.ActiveRequest);

            Assert.True(((IEventVmHost)controller).PlayEntityMotion(Crystal, EventMotionSource.Turn, 0, "@tl0", 0) > 0);
            crystal.Animation.Advance(1f / 60f, AnimationCategory.Idle, 0, model);
            Assert.Equal("@tl0", crystal.Animation.ActiveRequest?.Routine);
            Assert.Empty(Taken(parser.World));
        }

        /// <summary>A gesture from an event motion bank (0x5B) plays the bank's routine and posts none of the model's effects.</summary>
        [Fact]
        public void HostMotion_FromAMotionBank_PostsNoEffects()
        {
            var (controller, parser, _) = Attached("bind");

            ((IEventVmHost)controller).PlayEntityMotion(Crystal, EventMotionSource.Bank, 70, "tlk0", Player);

            Assert.Empty(Taken(parser.World));
        }
    }
}

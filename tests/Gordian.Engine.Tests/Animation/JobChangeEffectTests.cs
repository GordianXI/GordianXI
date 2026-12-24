// tests/Gordian.Engine.Tests/Animation/JobChangeEffectTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.Core.Animation;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Animation;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Gordian.Engine.Tests.Ui;
using Gordian.Engine.Tests.Resources;
using Xunit;

namespace Gordian.Engine.Tests.Animation
{
    /// <summary>The job change effect (#1481): the old look until the effect lets go of it, and the moogle's spin.</summary>
    public class JobChangeEffectTests
    {
        private const uint Me = 0x01000001, MoogleId = 0x010EA05A;

        /// <summary>File 5038 with its colour commands alone.</summary>
        private static ActionMotionLibrary Library() => new(id => id == LevelChangeEffectController.JobChangeFileId
            ? PresentationDatBuilder.Section("main", DatSectionType.EffectRoutine, EffectRoutineBuilder.BuildPayload(313, EffectRoutineBuilder.JobChangeCommands())) : null);

        [Fact]
        public void AMissingEffectFile_HoldsNoLook()
        {
            var (world, me) = World();
            var controller = new LevelChangeEffectController { Library = new ActionMotionLibrary(_ => null) };
            controller.Attach(new CombatState(), world);
            controller.PlayJobChange(me);
            Assert.Null(me.JobChange);
        }

        /// <summary>
        /// The effect holds the look the character has as it starts, to the end of the file's 0x2E. A second change before that
        /// carries the same look on, so the body comes back between the two in the gear from before both (retail on local LSB,
        /// 2026-12-24); one after it holds the first change's.
        /// </summary>
        [Fact]
        public void PlayJobChange_HoldsTheLook_AndASecondOneInTimeCarriesItOn()
        {
            var (world, me) = World();
            me.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1040 });
            var controller = new LevelChangeEffectController { Library = Library() };
            controller.Attach(new CombatState(), world);

            controller.PlayJobChange(me);
            me.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1000 }); // S2C 0x051, after the 0x01B
            Assert.Equal((0x1040, true), (me.DrawnAppearance.Head, me.ActorColor.IsActive));
            Assert.Equal((313 - 250) / 60.0, me.JobChange!.EndsAt - me.JobChange.LookUntil, 3);

            controller.PlayJobChange(me);
            me.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1001 });
            Assert.Equal(0x1040, me.JobChange!.OldLook.Head);

            me.JobChange = me.JobChange with { LookUntil = SceneClock.Seconds - 1 };
            controller.PlayJobChange(me);
            Assert.Equal(0x1001, me.JobChange!.OldLook.Head);
        }

        /// <summary>A session with the character in the world and the effect file.</summary>
        private static CharacterSession Session()
        {
            var session = new CharacterSession("JobChange" + Guid.NewGuid().ToString("N")[..6], 1001, "fixture", new SessionNetworkManager("127.0.0.1", 54230));
            session.LocalPlayer.ServerId = Me;
            session.World.UpsertEntity(new PlayerEntity(Me, 5) { Name = "Me" });
            session.LevelChangeEffects.Library = Library();
            return session;
        }

        private static List<ActorEffectRequest> TakeEffects(CharacterSession session)
        {
            var effects = new List<ActorEffectRequest>();
            session.World.TakeActorEffects(session.World.CurrentZoneId, effects);
            return effects;
        }

        /// <summary>Change Jobs opening in the Mog House starts the spin of the moogle there, and plays nothing without one.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Session_OpeningChangeJobs_SpinsTheMoogle(bool moogleThere)
        {
            using var session = Session();
            var npc = Add(session.World, MoogleId, 90, new Vector3(0, 0, 1.5f), moogleThere ? "job0" : "tlk0");
            var menus = session.ActionService.Menus;
            menus.Library = UiResourceLibrary.FromDefinitions(new[]
            {
                StockUiJobChangeTests.Menu(StockUiMogHouse.MoogleMenu, 16, 208, 112, 120, 7), StockUiJobChangeTests.Menu(StockUiJobChange.Menu, 16, 256, 112, 40, 2),
            });
            menus.InMogHouse = () => true;
            Assert.True(menus.OpenMoogleMenu());
            menus.Top!.SelectedButtonId = 3;
            menus.Activate();
            Assert.Equal(StockUiJobChange.Menu, menus.Top!.Name);
            Assert.Equal(moogleThere ? "job0" : null, npc.Animation.PeekQueuedRoutine());
            Assert.Equal(moogleThere ? 1 : 0, TakeEffects(session).Count);
        }

        /// <summary>S2C 0x01B plays the effect toward the moogle for jobs asked for, and not for others (a login's).</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Session_NewJobs_PlayTheEffectTowardTheMoogle_OnlyWhenAskedFor(bool asked)
        {
            using var session = Session();
            Add(session.World, MoogleId, 90, new Vector3(0, 0, 1.5f), "job0");
            if (asked) _ = session.ActionService.Menus.JobChangeRequested!(JobId.Warrior, JobId.None);
            var job = new byte[92];
            job[4] = (byte)JobId.Warrior;
            session.LocalPlayer.UpdateFromJobInfo(new S2C_0x01B_JobInfo(job));

            var posted = TakeEffects(session).Select(e => (e.ActorServerId, e.TargetServerId, e.Asset!.FileId));
            Assert.Equal(asked ? new[] { (Me, MoogleId, LevelChangeEffectController.JobChangeFileId) } : [], posted);
        }

        /// <summary>The nearest entity whose model has the spin, whatever else stands closer; none out of range.</summary>
        [Fact]
        public void FindMoogle_TakesTheNearestModelWithTheSpin()
        {
            var (world, me) = World();
            var controller = new LevelChangeEffectController();
            controller.Attach(new CombatState(), world);
            Add(world, 0x010EA001, 1, new Vector3(0.5f, 0, 0), "tlk0");
            Assert.Null(controller.FindMoogle(me));
            Add(world, 0x010EA002, 2, new Vector3(LevelChangeEffectController.MoogleRange + 1, 0, 0), "job0");
            Assert.Null(controller.FindMoogle(me));
            Add(world, 0x010EA003, 3, new Vector3(6, 0, 0), "job0");
            var moogle = Add(world, MoogleId, 90, new Vector3(0, 0, 1.5f), "job0");
            Assert.Same(moogle, controller.FindMoogle(me));
        }

        /// <summary>
        /// The retail file: the character is the effect's actor and the moogle its target (the green swirl and sparkles spawn
        /// there), and the held look follows the file's own fade. Skipped without the game install.
        /// </summary>
        [Fact]
        public void RetailEffect_PlaysTowardTheMoogle_AndHoldsTheLookToItsFadesEnd()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(RetailData.GameDirectory ?? string.Empty);
            rm.InitializeFileTable();
            var (world, me) = World();
            me.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1040 });
            var moogle = Add(world, MoogleId, 90, new Vector3(0, 0, 1.5f), "job0");
            var controller = new LevelChangeEffectController { Library = new ActionMotionLibrary(rm.LoadDatBytesByFileId) };
            controller.Attach(new CombatState(), world);

            controller.PlayJobChange(me, moogle);
            me.Appearance.CopyFrom(new ushort[] { 0x0101, 0x1000 }); // S2C 0x051, after the 0x01B

            var effects = new List<ActorEffectRequest>();
            world.TakeActorEffects(world.CurrentZoneId, effects);
            var posted = Assert.Single(effects);
            Assert.Equal((Me, MoogleId, LevelChangeEffectController.JobChangeFileId), (posted.ActorServerId, posted.TargetServerId, posted.Asset!.FileId));
            Assert.True(me.ActorColor.IsActive);
            Assert.False(moogle.ActorColor.IsActive);
            Assert.NotNull(me.JobChange);
            Assert.Equal(0x1040, me.JobChange.OldLook.Head);
            Assert.Equal((313 - 250) / 60.0, me.JobChange.EndsAt - me.JobChange.LookUntil, 3);

            var targets = rm.GetSceneEffects(LevelChangeEffectController.JobChangeFileId)!.Layers
                .Where(l => l.Emitter?.Definition.AttachType == ParticleAttachType.TargetActor).Select(l => l.Name).Order();
            Assert.Equal(new[] { "g000", "g001", "g002", "g003" }, targets);
        }

        private static (WorldState World, WorldEntity Me) World()
        {
            var world = new WorldState();
            var me = new PlayerEntity(Me, 5) { Name = "Me" };
            world.UpsertEntity(me);
            return (world, me);
        }

        /// <summary>An NPC whose drawn model has the one routine.</summary>
        private static WorldEntity Add(WorldState world, uint id, ushort index, Vector3 position, string routine)
        {
            var model = new EntityModel { Name = "Npc" };
            model.Animations["jo0"] = new AnimationClip { Name = "jo0", KeyFrameDuration = 1f, NumFrames = 66 };
            model.RawMotionRoutines[routine] = MotionRoutineDecoder.Decode(MotionRoutineBuilder.Routine(216, MotionRoutineBuilder.PlayClip("jo0?", 0, 216, 0, 0, 1)), routine)!;
            model.RebuildMotionRoutines();
            var entity = new WorldEntity(id, index, EntityType.Npc) { Position = position };
            entity.Animation.Advance(0f, AnimationCategory.Idle, 0, model);
            world.UpsertEntity(entity);
            return entity;
        }
    }
}

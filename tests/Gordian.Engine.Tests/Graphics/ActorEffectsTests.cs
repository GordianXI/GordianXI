// tests/Gordian.Engine.Tests/Graphics/ActorEffectsTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.Engine.Graphics;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Graphics;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Tests.Shared;
using Gordian.Engine.Tests.Resources;
using Xunit;

namespace Gordian.Engine.Tests.Graphics
{
    public class ActorEffectsTests
    {
        /// <summary>
        /// A model DAT like the Home Point's: an auto-running actor-attached generator (idle) and one started only by the
        /// routine <c>bind</c>, both drawing particle mesh <c>umi1</c>.
        /// </summary>
        private static byte[] BuildModelDat() => ZoneWaterGeneratorTests.Concat(
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh, ParticleMeshBuilder.BuildParticleMeshPayload("effect  umi1", 0x40), "umi1"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("idl0", "umi1", new Vector3(0f, -1f, 0f), Vector2.Zero,
                    maxLifeSpan: 120, autoRun: true, attach: ParticleAttachType.SourceActor), "idl0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("act0", "umi1", Vector3.Zero, Vector2.Zero,
                    maxLifeSpan: 30, attach: ParticleAttachType.TargetActor), "act0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine,
                EffectRoutineBuilder.BuildRoutinePayload(40, ("act0", 10, 5)), "bind"));

        [Fact]
        public void Load_KeepsActorAttachedGeneratorsAndRoutines()
        {
            var effects = ActorEffectLoader.Load(BuildModelDat());

            Assert.NotNull(effects);
            Assert.Equal(new[] { "act0", "idl0" }, effects!.Layers.Select(l => l.Name).OrderBy(n => n).ToArray());
            var bind = Assert.Contains("bind", effects.Routines);
            Assert.Equal("act0", Assert.Single(bind.Spawns).Template.Definition.DatId);
        }

        /// <summary>
        /// A model or scene DAT's particle mesh colours are used as authored (0x40 alpha stays 0x40); only zone DATs double
        /// them (#208: Port Jeuno 324's blink cards measured about 2 x their colour alpha in retail).
        /// </summary>
        [Fact]
        public void Load_KeepsAuthoredMeshColours()
        {
            var effects = ActorEffectLoader.Load(BuildModelDat())!;

            var vertex = effects.Layers.SelectMany(l => l.MeshGroups).First(g => g.TextureName.Length > 0).Vertices[0];
            Assert.Equal(0x40u, vertex.ColorRgba >> 24);
            Assert.Equal(0x30u, vertex.ColorRgba & 0xFF);
        }

        [Fact]
        public void ZoneParse_KeepsRoutineStartedActorGenerators_AsAttachedEmitters()
        {
            // Read as a zone DAT (#232): act0 (TargetActor), which the routine BIND starts, waits as an actor-attached
            // emitter for the entity a trigger names; idl0 auto-runs on an actor no zone routine names, so it is skipped.
            var zone = ZoneDataLoader.ParseZoneContainer(BuildModelDat(), zoneId: 4);

            var layer = Assert.Single(zone.EffectLayers);
            Assert.Equal("act0", layer.Name);
            Assert.True(layer.IsActorAttached);
            Assert.Equal(ParticleAttachType.TargetActor, layer.AttachType);
            Assert.Empty(zone.ActorRoutines);
        }

        [Fact]
        public void Load_ReturnsNullWithoutGenerators()
        {
            byte[] meshOnly = ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh,
                ParticleMeshBuilder.BuildParticleMeshPayload("effect  umi1", 0x40), "umi1");

            Assert.Null(ActorEffectLoader.Load(meshOnly));
        }

        [Fact]
        public void Instance_RunsIdleGeneratorsAndPlaysRoutinesOnDemand()
        {
            var instance = new ActorEffectInstance(ActorEffectLoader.Load(BuildModelDat())!);
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            var idle = instance.Emitters.Single(e => e.Layer.Name == "idl0").Emitter;
            var action = instance.Emitters.Single(e => e.Layer.Name == "act0").Emitter;

            instance.Update(2f, frame);
            Assert.NotEmpty(idle.Particles);
            Assert.Empty(action.Particles);

            // A routine command's delay is the wait after it, so bind starts act0 at once.
            Assert.True(instance.Play("BIND"));
            instance.Update(2f, frame);
            Assert.NotEmpty(action.Particles);

            Assert.False(instance.Play("aper"));
        }

        /// <summary>
        /// A model DAT whose routine <c>bind</c> starts, all drawing <c>umi1</c>: the source-side <c>src0</c>, and two target-side
        /// generators, <c>idl0</c>, auto-running (idle, as model 1916's <c>yr01</c>, which its <c>eff0</c> also starts), and
        /// <c>act0</c>, which emits only with the camera within 10 of it and whose particles spawn the child-only <c>kid1</c>
        /// (no attach).
        /// </summary>
        private static ActorEffectSet TargetSideModel()
        {
            var effects = ActorEffectLoader.Load(ZoneWaterGeneratorTests.Concat(
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh, ParticleMeshBuilder.BuildParticleMeshPayload("effect  umi1", 0x40), "umi1"),
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                    ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("idl0", "umi1", Vector3.Zero, Vector2.Zero,
                        maxLifeSpan: 120, autoRun: true, attach: ParticleAttachType.TargetActor), "idl0"),
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                    ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("act0", "umi1", Vector3.Zero, Vector2.Zero,
                        maxLifeSpan: 30, onceChildId: "kid1", attach: ParticleAttachType.TargetActor), "act0"),
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                    ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("kid1", "umi1", Vector3.Zero, Vector2.Zero, maxLifeSpan: 20), "kid1"),
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                    ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("src0", "umi1", Vector3.Zero, Vector2.Zero,
                        maxLifeSpan: 30, attach: ParticleAttachType.SourceActor), "src0"),
                ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine,
                    EffectRoutineBuilder.BuildRoutinePayload(40, ("act0", 0, 5), ("idl0", 0, 5), ("src0", 0, 5)), "bind")))!;
            effects.Layers.Single(l => l.Name == "act0").Emitter!.Definition.MaxEmitDistance = 10f;
            return effects;
        }

        /// <summary>
        /// #750: the target-side generators a routine starts toward a target ride it; a source-side one, and an idle one the
        /// routine starts too, stay on the actor.
        /// </summary>
        [Fact]
        public void TargetOf_IsTheTargetOfTheRoutineThatStartedTheGenerator()
        {
            var instance = new ActorEffectInstance(TargetSideModel());
            var idle = instance.Emitters.Single(e => e.Layer.Name == "idl0").Emitter.Template;
            var action = instance.Emitters.Single(e => e.Layer.Name == "act0").Emitter.Template;
            Assert.Equal(0u, instance.TargetOf(action));

            Assert.True(instance.Play("bind", 0x01000001));
            Assert.Equal(0x01000001u, instance.TargetOf(action));
            Assert.Equal(0u, instance.TargetOf(idle));
            Assert.Equal(0u, instance.TargetOf(instance.Emitters.Single(e => e.Layer.Name == "src0").Emitter.Template));
        }

        /// <summary>#750: an actor routine request (an event's 0x2C, a 0x038) plays toward the request's target.</summary>
        [Fact]
        public void PlayRequest_PlaysTowardItsTarget()
        {
            var instance = new ActorEffectInstance(TargetSideModel());
            var action = instance.Emitters.Single(e => e.Layer.Name == "act0").Emitter.Template;

            Assert.True(instance.Play(new ActorEffectRequest(0x01000010, 0x01000001, "bind") { FromEvent = true }, "bind"));
            Assert.Equal(0x01000001u, instance.TargetOf(action));

            Assert.True(instance.Play(new ActorEffectRequest(0x01000010, 0x01000002, "bind"), "bind"));
            Assert.Equal(0x01000002u, instance.TargetOf(action));
        }

        /// <summary>#750: a later start of the routine moves the generator to its own target, or back onto the actor without one.</summary>
        [Fact]
        public void TargetOf_FollowsTheLatestStart()
        {
            var instance = new ActorEffectInstance(TargetSideModel());
            var action = instance.Emitters.Single(e => e.Layer.Name == "act0").Emitter.Template;

            Assert.True(instance.Play("bind", 0x01000001));
            Assert.True(instance.PlayEnding("bind", 0x01000002));
            Assert.Equal(0x01000002u, instance.TargetOf(action));

            Assert.True(instance.Play("bind"));
            Assert.Equal(0u, instance.TargetOf(action));
        }

        /// <summary>#750: a child-only generator rides the target its parent was started toward, as it takes its placement (#593).</summary>
        [Fact]
        public void TargetOf_OfAChildOnlyGenerator_IsItsParents()
        {
            var instance = new ActorEffectInstance(TargetSideModel());
            var child = instance.Emitters.Single(e => e.Layer.Name == "kid1" && e.Emitter.Template.ChildOnly).Emitter;

            Assert.True(instance.Play("bind", 0x01000001));
            Assert.Equal(0x01000001u, instance.TargetOf(child.Template));
        }

        /// <summary>#750: the renderer asks for the frames of the actors the target-side generators ride, each once.</summary>
        [Fact]
        public void CollectTargets_NamesTheActorsRidden()
        {
            var instance = new ActorEffectInstance(TargetSideModel());
            var targets = new HashSet<uint>();
            instance.CollectTargets(targets);
            Assert.Empty(targets);

            Assert.True(instance.Play("bind", 0x01000001));
            instance.CollectTargets(targets);
            Assert.Equal(new[] { 0x01000001u }, targets.ToArray());
        }

        /// <summary>
        /// #750: a generator riding a target is advanced in the target's frame. With the camera far from the actor and near
        /// the target, <c>act0</c> emits when <c>bind</c> plays toward the target and not when it plays toward none.
        /// </summary>
        [Fact]
        public void Update_AdvancesTheGeneratorsRidingATargetInItsFrame()
        {
            var far = new ZoneParticleFrame(new Vector3(0f, -1f, 50f), 0.5f, Vector3.One);
            var near = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            var frames = new Dictionary<uint, ZoneParticleFrame> { [0x01000001] = near };
            ZoneParticleEmitter Action(ActorEffectInstance instance) => instance.Emitters.Single(e => e.Layer.Name == "act0").Emitter;

            var toward = new ActorEffectInstance(TargetSideModel());
            Assert.True(toward.Play("bind", 0x01000001));
            toward.Update(2f, far, frames);
            Assert.NotEmpty(Action(toward).Particles);

            var alone = new ActorEffectInstance(TargetSideModel());
            Assert.True(alone.Play("bind"));
            alone.Update(2f, far, frames);
            Assert.Empty(Action(alone).Particles);
        }

        /// <summary>
        /// #750: an actor routine request starts the routine toward its target; an event's (0x2C) only the generators that
        /// end by themselves, as no kill routine runs on actors.
        /// </summary>
        [Fact]
        public void PlayRequest_FromAnEvent_StartsOnlyTheGeneratorsThatEndByThemselves()
        {
            var effects = ActorEffectLoader.Load(BuildStateModelDat())!;
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            ZoneParticleEmitter Emitter(ActorEffectInstance instance, string name) => instance.Emitters.Single(e => e.Layer.Name == name).Emitter;

            var fromEvent = new ActorEffectInstance(effects);
            Assert.True(fromEvent.Play(new ActorEffectRequest(0x01000010, 0x01000001, "ef00") { FromEvent = true }, "ef00"));
            fromEvent.Update(2f, frame);
            Assert.NotEmpty(Emitter(fromEvent, "end0").Particles);
            Assert.Empty(Emitter(fromEvent, "lop0").Particles);

            var fromServer = new ActorEffectInstance(effects);
            Assert.True(fromServer.Play(new ActorEffectRequest(0x01000010, 0x01000001, "ef00"), "ef00"));
            fromServer.Update(2f, frame);
            Assert.NotEmpty(Emitter(fromServer, "lop0").Particles);
            Assert.False(fromServer.Play(new ActorEffectRequest(0x01000010, 0, "aper"), "aper"));
        }

        /// <summary>
        /// A state-driven model DAT (it has <c>ids0</c>) whose routine <c>ef00</c> starts three generators: <c>end0</c>, which
        /// ends by itself; <c>lop0</c>, auto-running and so one of its state generators, which emits until killed; and
        /// <c>fix0</c>, whose particles never expire (life span 0).
        /// </summary>
        private static byte[] BuildStateModelDat() => ZoneWaterGeneratorTests.Concat(
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh, ParticleMeshBuilder.BuildParticleMeshPayload("effect  umi1", 0x40), "umi1"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("end0", "umi1", Vector3.Zero, Vector2.Zero,
                    maxLifeSpan: 30, attach: ParticleAttachType.SourceActor), "end0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("lop0", "umi1", Vector3.Zero, Vector2.Zero,
                    maxLifeSpan: 30, autoRun: true, attach: ParticleAttachType.SourceActor), "lop0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("fix0", "umi1", Vector3.Zero, Vector2.Zero,
                    maxLifeSpan: 0, attach: ParticleAttachType.SourceActor), "fix0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine,
                EffectRoutineBuilder.BuildRoutinePayload(40, ("end0", 0, 5), ("lop0", 0, 0), ("fix0", 0, 5)), "ef00"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine, EffectRoutineBuilder.BuildRoutinePayload(2), "ids0"));

        /// <summary>
        /// #710 round 6: a routine a motion reaches starts only the generators that end by themselves. No kill routine is
        /// played on actors, so a state generator would emit for good and a never-expiring particle would stay
        /// (model 1796's <c>rlop</c>, model 1056's <c>pstr</c>); <see cref="ActorEffectInstance.Play"/> still starts them all.
        /// </summary>
        [Fact]
        public void PlayEnding_StartsOnlyTheGeneratorsThatEndByThemselves()
        {
            var effects = ActorEffectLoader.Load(BuildStateModelDat())!;
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            ZoneParticleEmitter Emitter(ActorEffectInstance instance, string name) => instance.Emitters.Single(e => e.Layer.Name == name).Emitter;

            var ending = new ActorEffectInstance(effects);
            Assert.True(ending.PlayEnding("ef00"));
            ending.Update(2f, frame);
            Assert.NotEmpty(Emitter(ending, "end0").Particles);
            Assert.Empty(Emitter(ending, "lop0").Particles);
            Assert.Empty(Emitter(ending, "fix0").Particles);
            Assert.False(ending.PlayEnding("aper"));

            var all = new ActorEffectInstance(effects);
            Assert.True(all.Play("ef00"));
            all.Update(2f, frame);
            Assert.NotEmpty(Emitter(all, "lop0").Particles);
            Assert.NotEmpty(Emitter(all, "fix0").Particles);
        }

        [Theory]
        [InlineData(ParticleAttachType.SourceActor, 5)]
        [InlineData(ParticleAttachType.SourceActorWeapon, 5)]
        [InlineData(ParticleAttachType.None, 5)]
        [InlineData(ParticleAttachType.TargetActor, 9)]
        [InlineData(ParticleAttachType.TargetActorSourceFacing, 9)]
        [InlineData(ParticleAttachType.TargetToSourceBasis, 9)]
        public void GetJointReference_PicksTheSideOfTheAttachType(ParticleAttachType attach, int expected)
        {
            var generator = new ParticleGeneratorDefinition { AttachType = attach, AttachedJoint0 = 5, AttachedJoint1 = 9 };

            Assert.Equal(expected, ActorEffectInstance.GetJointReference(generator));
        }

        /// <summary>
        /// #750: a target-side generator with no target reference takes its source one (the Home Point's <c>pou0</c>, 21
        /// in bits 4-9, at the player's chest in retail). Source-side ones: <see cref="GetJointReference_PicksTheSideOfTheAttachType"/>.
        /// </summary>
        [Theory]
        [InlineData(ParticleAttachType.TargetActor)]
        [InlineData(ParticleAttachType.TargetActorSourceFacing)]
        [InlineData(ParticleAttachType.TargetToSourceBasis)]
        public void GetJointReference_OfATargetSideGeneratorWithNoTargetReference_TakesTheSourceOne(ParticleAttachType attach)
        {
            var generator = new ParticleGeneratorDefinition { AttachType = attach, AttachedJoint0 = 21, AttachedJoint1 = 0 };
            const int expected = 21;

            Assert.Equal(expected, ActorEffectInstance.GetJointReference(generator));
        }

        /// <summary>
        /// #827: source reference 43 never stands in for a missing target reference. The Indi- and Geo- cast effect's arcs
        /// (file 3661) sit on the caster's reference 0 in retail.
        /// </summary>
        [Theory]
        [InlineData(ParticleAttachType.TargetActor)]
        [InlineData(ParticleAttachType.TargetActorSourceFacing)]
        [InlineData(ParticleAttachType.TargetToSourceBasis)]
        public void GetJointReference_OfATargetSideGeneratorWithSourceReference43_KeepsReference0(ParticleAttachType attach)
        {
            var generator = new ParticleGeneratorDefinition { AttachType = attach, AttachedJoint0 = 43, AttachedJoint1 = 0 };

            Assert.Equal(0, ActorEffectInstance.GetJointReference(generator));
        }

        /// <summary>
        /// #825: a model's own generator played toward no target keeps its target reference, 0 included (a luopan's orb,
        /// <c>TargetActor</c> with 43 in bits 4-9, sits on reference 0 in retail); source-side ones keep their source reference.
        /// </summary>
        [Theory]
        [InlineData(ParticleAttachType.TargetActor, 0, 0)]
        [InlineData(ParticleAttachType.TargetActorSourceFacing, 0, 0)]
        [InlineData(ParticleAttachType.TargetToSourceBasis, 0, 0)]
        [InlineData(ParticleAttachType.TargetActor, 9, 9)]
        [InlineData(ParticleAttachType.SourceActor, 9, 43)]
        [InlineData(ParticleAttachType.None, 0, 43)]
        public void GetJointReference_TowardNoTarget_KeepsTheTargetReference(ParticleAttachType attach, int targetReference, int expected)
        {
            var generator = new ParticleGeneratorDefinition { AttachType = attach, AttachedJoint0 = 43, AttachedJoint1 = targetReference };

            Assert.Equal(expected, ActorEffectInstance.GetJointReference(generator, towardTarget: false));
        }

        [Fact]
        public void ResolveJointReference_OffsetsTheJointByItsPose()
        {
            var skeleton = new Skeleton(
                new[] { new SkeletonJoint(-1, Quaternion.Identity, Vector3.Zero), new SkeletonJoint(0, Quaternion.Identity, Vector3.Zero) },
                new[] { new JointReference(0, Vector3.Zero), new JointReference(1, new Vector3(1f, 0f, 0f)) });
            var translations = new[] { Vector3.Zero, new Vector3(0f, -2f, 0f) };
            var rotations = new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f) };
            var scales = new[] { Vector3.One, new Vector3(2f) };

            Vector3 point = Skeleton.ResolveJointReference(skeleton, translations, rotations, scales, 1);

            // Offset (1, 0, 0) scaled by 2 and turned 90 degrees about Y lands at (0, 0, -2), from the joint at (0, -2, 0).
            Assert.Equal(0f, point.X, 4);
            Assert.Equal(-2f, point.Y, 4);
            Assert.Equal(-2f, point.Z, 4);
            Assert.Equal(Vector3.Zero, Skeleton.ResolveJointReference(skeleton, translations, rotations, scales, 7));
            Assert.Equal(Vector3.Zero, Skeleton.ResolveJointReference(null, translations, rotations, scales, 1));
        }
            // ── retail model DATs (#257) ─────────────────────────────────────────────

        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private static ActorEffectSet? RetailEffects(int fileId)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm.LoadDatBytesByFileId(fileId) is { } bytes ? ActorEffectLoader.Load(bytes) : null;
        }

        private static readonly ZoneParticleFrame RetailFrame = new(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);

        /// <summary>Synthesis Focuser II (model 2335): idle shows no orbs; its blue state routine starts the blue ones only.</summary>
        [Fact]
        public void SynthesisFocuser_IsDarkWhenIdle_AndItsStateRoutineLightsOneColour()
        {
            if (RetailEffects(52630) is not { } effects) return;
            var orbs = effects.Layers.Where(l => l.Name.Length == 4 && "byr".Contains(l.Name[0]) && l.Name[1] is 'g' or 'f' or 'c').ToList();
            Assert.Equal(15, orbs.Count);
            Assert.All(orbs, l => Assert.Contains(l.Emitter!, effects.StateTriggered));

            var instance = new ActorEffectInstance(effects);
            for (int i = 0; i < 120; i++) instance.Update(1f, RetailFrame);
            Assert.All(instance.Emitters.Where(e => orbs.Contains(e.Layer)), e => Assert.Empty(e.Emitter.Particles));

            Assert.True(instance.Play("bslp"));
            for (int i = 0; i < 30; i++) instance.Update(1f, RetailFrame);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "bgp0" && e.Emitter.Particles.Count > 0);
            Assert.All(instance.Emitters.Where(e => e.Layer.Name[0] is 'y' or 'r' && orbs.Contains(e.Layer)), e => Assert.Empty(e.Emitter.Particles));
        }

        /// <summary>The Synergy Furnace (model 2348) shows no synthesis effect at rest, as in retail (Whitegate, 2026-10-17).</summary>
        [Fact]
        public void SynergyFurnace_ShowsNothingAtRest()
        {
            if (RetailEffects(52643) is not { } effects) return;
            Assert.NotEmpty(effects.StateTriggered);
            var instance = new ActorEffectInstance(effects);
            for (int i = 0; i < 120; i++) instance.Update(1f, RetailFrame);
            Assert.All(instance.Emitters, e => Assert.Empty(e.Emitter.Particles));
        }

        /// <summary>
        /// The Yahse Hunting Grounds campfire (model 2411, #425) burns at rest: its idle state routine ids0 links s000 / s001,
        /// which start the flames. Before, its state-driven generators waited for a routine nothing played, and the campfire
        /// was not drawn at all (its skin mesh is a placeholder).
        /// </summary>
        [Fact]
        public void Campfire_BurnsAtRest()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            // As the game loads it: the flames hon0 sample the shared fire sprite hi12.
            var effects = rm.GetActorEffects(2411)!;
            Assert.Equal(new[] { "s000", "s001" }, effects.IdleStateLinks);
            var instance = new ActorEffectInstance(effects);
            for (int i = 0; i < 60; i++) instance.Update(1f, RetailFrame);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "hon0" && e.Emitter.Particles.Count > 0);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "kag0" && e.Emitter.Particles.Count > 0); // the log pile
        }

        [Fact]
        public void ReadRoutineLinks_ListsSameDatLinksInOrder()
        {
            byte[] payload = new byte[0x20 + 0x10 + 0x10 + 8];
            BitConverter.GetBytes(0x20 + 16).CopyTo(payload, 0x14);
            void Link(int at, string id)
            {
                payload[at] = 0x03;
                payload[at + 1] = 4;
                System.Text.Encoding.ASCII.GetBytes(id).CopyTo(payload, at + 8);
            }
            Link(0x20, "s000");
            Link(0x30, "s1");
            var links = new System.Collections.Generic.List<string>();
            ActorEffectLoader.ReadRoutineLinks(payload, links);
            Assert.Equal(new[] { "s000", "s1" }, links);
        }

        /// <summary>The Home Point crystal (model 51) has no state routines: its idle layers still emit from spawn.</summary>
        [Fact]
        public void HomePoint_KeepsItsIdleLayers()
        {
            if (RetailEffects(1351) is not { } effects) return;
            Assert.Empty(effects.StateTriggered);
            var instance = new ActorEffectInstance(effects);
            for (int i = 0; i < 30; i++) instance.Update(1f, RetailFrame);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "bnd0" && e.Emitter.Particles.Count > 0);
        }

        /// <summary>
        /// #750: the Home Point's <c>bind</c> (58 frames), which event 8702 plays toward the player who sets the home point,
        /// flashes <c>pou1</c> on the crystal at once and, 24 frames on, <c>tub0</c>, <c>pou0</c> and <c>sil2</c> on the
        /// player. It starts none of the idle layers (<c>aper</c> does).
        /// </summary>
        [Fact]
        public void HomePoint_Bind_FlashesTheCrystal_ThenThePlayer()
        {
            if (RetailEffects(1351) is not { } effects) return;
            var bind = effects.Routines["bind"];
            Assert.Equal(58, bind.TotalFrames);
            Assert.Equal(new[] { ("pou1", 0), ("tub0", 24), ("pou0", 24), ("sil2", 24) },
                bind.Spawns.Select(s => (s.Template.Definition.DatId, s.StartFrame)).ToArray());
            Assert.DoesNotContain(bind.Spawns, s => s.Template.Definition.AutoRun);

            var instance = new ActorEffectInstance(effects);
            Assert.True(instance.PlayEnding("bind", 0x01000001));
            var riders = instance.Emitters.Where(e => instance.TargetOf(e.Emitter.Template) != 0).Select(e => e.Layer.Name).OrderBy(n => n);
            Assert.Equal(new[] { "pou0", "sil2", "tub0" }, riders.ToArray());
            for (int i = 0; i < 30; i++) instance.Update(1f, RetailFrame);
            Assert.All(new[] { "pou1", "tub0", "pou0", "sil2" },
                name => Assert.Contains(instance.Emitters, e => e.Layer.Name == name && e.Emitter.Particles.Count > 0));
        }
    
        /// <summary>
        /// A weapon DAT shaped like the Afterglow weapons' (#8): <c>!in1</c> starts <c>auon</c>, which repeats <c>lop0</c>
        /// (56 frames: <c>gp00</c> for 50, particles living 30).
        /// </summary>
        private static byte[] BuildAfterglowDat() => ZoneWaterGeneratorTests.Concat(
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh, ParticleMeshBuilder.BuildParticleMeshPayload("effect  pi1 ", 0x40), "pi1"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("gp00", "pi1", Vector3.Zero, Vector2.Zero,
                    maxLifeSpan: 30, attach: ParticleAttachType.SourceActor), "gp00"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine, EffectRoutineBuilder.BuildRoutinePayload(56, ("gp00", 0, 50)), "lop0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine,
                EffectRoutineBuilder.BuildPayload(0, new() { EffectRoutineBuilder.Command(0x73, 0, 0, "lop0") }), "auon"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine,
                EffectRoutineBuilder.BuildPayload(0, new() { EffectRoutineBuilder.Command(0x03, 0, 0, "auon") }), "!in1"));

        [Fact]
        public void WeaponEquipRoutine_LeadsToItsRepeatingLoop()
        {
            var effects = ActorEffectLoader.Load(BuildAfterglowDat())!;

            var loop = Assert.Single(effects.EquippedRoutines);
            Assert.Equal(("lop0", true), (loop.RoutineId, loop.Repeats));
            Assert.Empty(ActorEffectLoader.Load(BuildModelDat())!.EquippedRoutines);
        }

        /// <summary>
        /// The equipped loop keeps the glow alive past its first 50-frame window (one play alone would leave nothing after
        /// frame 80), and <see cref="ActorEffectInstance.Stop"/> lets the last particles finish their lives.
        /// </summary>
        [Fact]
        public void WeaponEquipLoop_KeepsEmittingUntilStopped()
        {
            var instance = new ActorEffectInstance(ActorEffectLoader.Load(BuildAfterglowDat())!);
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            for (int i = 0; i < 300; i++) instance.Update(1f, frame);
            Assert.True(instance.HasParticles);

            instance.Stop();
            Assert.True(instance.IsStopping);
            for (int i = 0; i < 40; i++) instance.Update(1f, frame);
            Assert.False(instance.HasParticles);
        }

        /// <summary>
        /// The retail Afterglow weapons (#8): Ragnarok's 119 Afterglow model for the Hume male (main model 546, file 63677)
        /// carries <c>gp00</c> / <c>fr00</c> and loops <c>lop0</c> while equipped; the plain Ragnarok (319) carries none.
        /// </summary>
        [Fact]
        public void RetailAfterglowWeapons_LoopTheirGlowWhileEquipped()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var effects = rm.GetGearEffects(CharacterRace.HumeMale, CharacterSlot.Main, 546);
            Assert.NotNull(effects);
            Assert.Equal(("lop0", true), (effects!.EquippedRoutines[0].RoutineId, effects.EquippedRoutines[0].Repeats));
            Assert.Equal(new[] { "fr00", "gp00" }, effects.Layers.Select(l => l.Name).OrderBy(n => n).ToArray());
            Assert.Null(rm.GetGearEffects(CharacterRace.HumeMale, CharacterSlot.Main, 319));
            // Sub and ranged Afterglow models name their routines !in3 / !in2.
            Assert.Equal("lop1", rm.GetGearEffects(CharacterRace.HumeMale, CharacterSlot.Sub, 556)!.EquippedRoutines[0].RoutineId);
            Assert.Equal("lop2", rm.GetGearEffects(CharacterRace.HumeMale, CharacterSlot.Ranged, 103)!.EquippedRoutines[0].RoutineId);

            var instance = new ActorEffectInstance(effects);
            for (int i = 0; i < 240; i++) instance.Update(1f, RetailFrame);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "gp00" && e.Emitter.Particles.Count > 0);
        }

        // ── geomancy bubbles (#813) ──────────────────────────────────────────────

        /// <summary>
        /// A model DAT shaped like a geomancy model's (models 1916-1931 / 2850-2865): <c>star</c> starts <c>kill</c> (nothing
        /// to spawn) and, 10 frames on, <c>eff0</c>, which spawns the one-off burst <c>brst</c> and, 5 frames later, the
        /// auto-running <c>keep</c> (as the real <c>eff0</c> starts <c>sen8</c>, <c>pk01</c>...); <c>idle</c> auto-runs and no
        /// routine starts it (as model 1920's <c>tb01</c>).
        /// </summary>
        private static byte[] BuildBubbleDat() => ZoneWaterGeneratorTests.Concat(
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleMesh, ParticleMeshBuilder.BuildParticleMeshPayload("effect  umi1", 0x40), "umi1"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("brst", "umi1", new Vector3(0f, -1f, 0f), Vector2.Zero,
                    maxLifeSpan: 20, attach: ParticleAttachType.TargetActor), "brst"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("keep", "umi1", new Vector3(0f, -1f, 0f), Vector2.Zero,
                    maxLifeSpan: 20, autoRun: true, attach: ParticleAttachType.TargetActor), "keep"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.ParticleGenerator,
                ZoneWaterGeneratorTests.BuildSyntheticWaterGeneratorPayload("idle", "umi1", new Vector3(0f, -1f, 0f), Vector2.Zero,
                    maxLifeSpan: 20, autoRun: true, attach: ParticleAttachType.TargetActor), "idle"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine, EffectRoutineBuilder.BuildRoutinePayload(60, ("brst", 5, 0), ("keep", 0, 0)), "eff0"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine, EffectRoutineBuilder.BuildPayload(0, new() { EffectRoutineBuilder.Command(0x1E, 0, 0, "brst") }), "kill"),
            ZoneWaterGeneratorTests.BuildChunk(DatSectionType.EffectRoutine,
                EffectRoutineBuilder.BuildPayload(0, new() { EffectRoutineBuilder.Command(0x03, 10, 0, "kill"), EffectRoutineBuilder.Command(0x03, 0, 0, "eff0") }), "star"));

        [Fact]
        public void RoutineChain_FollowsTheLinksToTheRoutinesThatSpawn()
        {
            var effects = ActorEffectLoader.Load(BuildBubbleDat())!;

            var start = Assert.Single(effects.RoutineChain(GeomancyModels.BubbleRoutine));
            Assert.Equal(("eff0", 10, false), (start.RoutineId, start.StartFrame, start.Repeats));
            Assert.Equal(("eff0", 0), (effects.RoutineChain("eff0")[0].RoutineId, effects.RoutineChain("eff0")[0].StartFrame));
            Assert.Empty(effects.RoutineChain("kill"));
            Assert.Empty(effects.RoutineChain("none"));
        }

        /// <summary>
        /// The bubble's auto-running generator waits for <c>eff0</c> to start it instead of emitting from spawn (retail draws
        /// nothing of an Indi- aura before its burst, #813), then emits until the bubble is stopped; the burst plays once.
        /// </summary>
        [Fact]
        public void PlayChain_HoldsTheAutoRunGeneratorsUntilTheChainStartsThem_ThenKeepsThemUntilStopped()
        {
            var instance = new ActorEffectInstance(ActorEffectLoader.Load(BuildBubbleDat())!);
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            var burst = instance.Emitters.Single(e => e.Layer.Name == "brst").Emitter;
            var keep = instance.Emitters.Single(e => e.Layer.Name == "keep").Emitter;

            Assert.True(instance.PlayChain(GeomancyModels.BubbleRoutine));
            for (int i = 0; i < 8; i++) instance.Update(1f, frame);
            Assert.Empty(keep.Particles);
            Assert.Empty(burst.Particles);

            for (int i = 0; i < 10; i++) instance.Update(1f, frame);
            Assert.NotEmpty(keep.Particles);
            Assert.NotEmpty(burst.Particles);

            // Long after the burst has died out, the lasting part is still up.
            for (int i = 0; i < 300; i++) instance.Update(1f, frame);
            Assert.Empty(burst.Particles);
            Assert.NotEmpty(keep.Particles);

            instance.Stop();
            for (int i = 0; i < 30; i++) instance.Update(1f, frame);
            Assert.Empty(keep.Particles);
        }

        /// <summary>
        /// A stopped instance empties, an idle generator that no routine starts included (#813: model 1920's <c>tb01</c> kept
        /// emitting, so an ended aura never went).
        /// </summary>
        [Fact]
        public void Stop_EndsIdleGeneratorsThatNoRoutineStarted()
        {
            var instance = new ActorEffectInstance(ActorEffectLoader.Load(BuildBubbleDat())!);
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            for (int i = 0; i < 10; i++) instance.Update(1f, frame);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "idle" && e.Emitter.Particles.Count > 0);

            instance.Stop();
            for (int i = 0; i < 30; i++) instance.Update(1f, frame);
            Assert.False(instance.HasParticles);
        }

        /// <summary>
        /// #939: an Indi- aura's bubble starts some frames after the aura appears, as retail's does; the whole chain, burst and
        /// lasting part, waits that long.
        /// </summary>
        [Fact]
        public void PlayChain_WithADelay_HoldsTheWholeChainBack()
        {
            var instance = new ActorEffectInstance(ActorEffectLoader.Load(BuildBubbleDat())!);
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            var burst = instance.Emitters.Single(e => e.Layer.Name == "brst").Emitter;
            var keep = instance.Emitters.Single(e => e.Layer.Name == "keep").Emitter;

            Assert.True(instance.PlayChain(GeomancyModels.BubbleRoutine, GeomancyModels.IndiAuraStartDelayFrames));
            for (int i = 0; i < 18 + GeomancyModels.IndiAuraStartDelayFrames - 10; i++) instance.Update(1f, frame);
            Assert.Empty(keep.Particles);
            Assert.Empty(burst.Particles);

            for (int i = 0; i < 10; i++) instance.Update(1f, frame);
            Assert.NotEmpty(keep.Particles);
            Assert.NotEmpty(burst.Particles);
        }

        [Fact]
        public void PlayChain_WithoutTheRoutine_ReturnsFalse()
        {
            Assert.False(new ActorEffectInstance(ActorEffectLoader.Load(BuildModelDat())!).PlayChain(GeomancyModels.BubbleRoutine));
        }

        /// <summary>
        /// A DAT with no skeleton or <c>info</c> section: its own joint references are the origin and its size scale is 1.
        /// </summary>
        [Fact]
        public void OwnJointReferenceAndSizeScale_WithoutASkeletonOrInfo_AreTheOriginAndOne()
        {
            var effects = ActorEffectLoader.Load(BuildBubbleDat())!;

            Assert.Null(effects.Skeleton);
            Assert.Null(effects.SizeScales);
            Assert.Equal(Vector3.Zero, effects.OwnJointReference(0));
            Assert.Equal(Vector3.Zero, effects.OwnJointReference(43));
            Assert.Equal(Vector3.Zero, effects.OwnJointReference(-1));
            Assert.Equal(1f, effects.SizeScaleFor(1));
        }

        /// <summary>
        /// The retail geomancy models (#813): the Indi- aura of light (model 1922, file 52217, <c>glig</c>) and LandSandBoat's
        /// Geo-Regen luopan (model 2856, file 53151, <c>gsli</c>). <c>star</c> starts <c>eff0</c> at 70 (and the luopan's
        /// <c>mh00</c> at 120); the luopan skeleton puts reference 0 at its origin and 43 1.8 up; the medium size class is
        /// 0.75 of the DAT's size.
        /// </summary>
        [Fact]
        public void RetailGeomancyModels_ChainTheirBubble_OnTheLuopanSkeleton()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();

            var aura = rm.GetActorEffects(GeomancyModels.IndiAuraModelId(6))!;
            Assert.Equal(new[] { ("eff0", 70) }, aura.RoutineChain(GeomancyModels.BubbleRoutine).Select(s => (s.RoutineId, s.StartFrame)).ToArray());
            Assert.Equal(Vector3.Zero, aura.OwnJointReference(0));
            Assert.Equal(-1.8f, aura.OwnJointReference(43).Y, 3);
            Assert.Equal(0.75f, aura.SizeScaleFor(1), 3);
            Assert.Equal(1.12f, aura.SizeScaleFor(2), 3);

            var luopan = rm.GetActorEffects(2856)!;
            Assert.Equal(new[] { ("eff0", 70), ("mh00", 120) }, luopan.RoutineChain(GeomancyModels.BubbleRoutine).Select(s => (s.RoutineId, s.StartFrame)).ToArray());

            // #825: the orb and rings (mh0x) name reference 43 on the source side only; played toward no target they sit
            // on reference 0, the luopan's origin, at their 1-yalm base, where retail draws them.
            var orb = luopan.Layers.Where(l => l.Emitter != null && l.Name.StartsWith("mh", StringComparison.Ordinal)).Select(l => l.Emitter!.Definition).ToList();
            Assert.Equal(5, orb.Count);
            Assert.All(orb, d =>
            {
                Assert.Equal(43, d.AttachedJoint0);
                Assert.Equal(0, d.AttachedJoint1);
                Assert.Equal(0, ActorEffectInstance.GetJointReference(d));
                Assert.Equal(Vector3.Zero, luopan.OwnJointReference(ActorEffectInstance.GetJointReference(d, towardTarget: false)));
                Assert.Equal(-1f, d.Setup!.BasePosition.Y, 3);
            });

            // eff0 starts the aura's six auto-running generators; before it nothing of them shows.
            var instance = new ActorEffectInstance(aura);
            Assert.True(instance.PlayChain(GeomancyModels.BubbleRoutine));
            for (int i = 0; i < 60; i++) instance.Update(1f, RetailFrame);
            Assert.False(instance.HasParticles);
            for (int i = 0; i < 120; i++) instance.Update(1f, RetailFrame);
            Assert.Contains(instance.Emitters, e => e.Layer.Name == "sen8" && e.Emitter.Particles.Count > 0);
        }

        /// <summary>
        /// #827: the Indi- and Geo- cast effect (file 3661, Indi-Regen and Geo-Regen) places every generator on the caster's
        /// reference 0, the crossing arcs <c>rrg1</c> / <c>rrg3</c> (source reference 43) included, as retail does.
        /// </summary>
        [Fact]
        public void RetailGeomancyCastEffect_SitsOnTheCastersReference0()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();

            var generators = rm.GetSceneEffects(3661)!.Layers.Where(l => l.Emitter != null).ToList();
            var arc = generators.First(l => l.Name == "rrg1").Emitter!.Definition;

            Assert.Equal(43, arc.AttachedJoint0);
            Assert.Equal(0, arc.AttachedJoint1);
            Assert.All(generators, l => Assert.Equal(0, ActorEffectInstance.GetJointReference(l.Emitter!.Definition)));
        }

        public static TheoryData<byte> IndiElements()
        {
            var elements = new TheoryData<byte>();
            for (byte element = 0; element < GeomancyModels.SetSize; element++) elements.Add(element);
            return elements;
        }

        /// <summary>Every retail Indi- aura keeps up while it lasts and empties once stopped, model 1920's idle <c>tb01</c> included (#813).</summary>
        [Theory]
        [MemberData(nameof(IndiElements))]
        public void RetailIndiAura_LastsUntilStopped_ThenEmpties(byte element)
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var instance = new ActorEffectInstance(rm.GetActorEffects(GeomancyModels.IndiAuraModelId(element))!);

            instance.PlayChain(GeomancyModels.BubbleRoutine);
            for (int i = 0; i < 600; i++) instance.Update(1f, RetailFrame);
            Assert.True(instance.HasParticles);
            instance.Stop();
            for (int i = 0; i < 600; i++) instance.Update(1f, RetailFrame);
            Assert.False(instance.HasParticles);
        }

        // ── keyed actor effects (#8, #813) ───────────────────────────────────────

        [Fact]
        public void KeyedActorEffects_KeepAnInstancePerKey_AndReplaceItWhenTheEffectsChange()
        {
            var a = ActorEffectLoader.Load(BuildBubbleDat())!;
            var b = ActorEffectLoader.Load(BuildBubbleDat())!;
            var attached = new KeyedActorEffects<uint>();

            Assert.Null(attached.Show(7, a));
            var first = attached.Attach(7, 7, new ActorEffectInstance(a));
            attached.EndFrame(_ => true);
            Assert.Same(first, attached.Show(7, a));
            attached.EndFrame(_ => true);

            // Another element's model: the old aura stops (it has nothing live yet, so nothing is left to finish).
            Assert.Null(attached.Show(7, b));
            Assert.True(first.Instance.IsStopping);
            attached.Attach(7, 7, new ActorEffectInstance(b));
            Assert.Single(attached.Live);
            Assert.Equal(1, attached.Count);
        }

        private static (KeyedActorEffects<uint> Effects, KeyedActorEffects<uint>.Attached OnDrawn, KeyedActorEffects<uint>.Attached OnGone) TwoKeysWithParticles()
        {
            var bubble = ActorEffectLoader.Load(BuildBubbleDat())!;
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            var effects = new KeyedActorEffects<uint>();
            var onDrawn = effects.Attach(1, 1, new ActorEffectInstance(bubble));
            var onGone = effects.Attach(2, 2, new ActorEffectInstance(bubble));
            for (int i = 0; i < 10; i++)
            {
                onDrawn.Instance.Update(1f, frame);
                onGone.Instance.Update(1f, frame);
            }
            effects.EndFrame(serverId => serverId == 1); // both shown this frame
            return (effects, onDrawn, onGone);
        }

        /// <summary>
        /// A key not shown in a frame stops; on an actor still drawn its particles finish there, on an actor no longer drawn
        /// it goes at once.
        /// </summary>
        [Fact]
        public void KeyedActorEffects_StopAKeyNotShown_AndKeepItOnlyOnADrawnActor()
        {
            var (effects, onDrawn, onGone) = TwoKeysWithParticles();
            Assert.Equal(2, effects.Live.Count);

            effects.EndFrame(serverId => serverId == 1); // neither shown since
            Assert.Empty(effects.Live);
            Assert.Same(onDrawn, Assert.Single(effects.Stopping));
            Assert.True(onDrawn.Instance.IsStopping);
            Assert.DoesNotContain(onGone, effects.Stopping);
        }

        /// <summary>A stopping instance is dropped once its particles are gone.</summary>
        [Fact]
        public void KeyedActorEffects_DropAStoppingInstanceOnceItsParticlesAreGone()
        {
            var (effects, onDrawn, _) = TwoKeysWithParticles();
            var frame = new ZoneParticleFrame(new Vector3(0f, -1f, 5f), 0.5f, Vector3.One);
            effects.EndFrame(serverId => serverId == 1);

            for (int i = 0; i < 30; i++) onDrawn.Instance.Update(1f, frame);
            effects.EndFrame(serverId => serverId == 1);
            Assert.Empty(effects.Stopping);
            Assert.Equal(0, effects.Count);
        }

        [Fact]
        public void KeyedActorEffects_Clear_ForgetsEverything()
        {
            var (effects, _, _) = TwoKeysWithParticles();
            effects.EndFrame(serverId => serverId == 1);
            effects.Clear();
            Assert.Equal(0, effects.Count);
        }
}
}

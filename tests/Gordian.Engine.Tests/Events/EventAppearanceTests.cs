// tests/Gordian.Engine.Tests/Events/EventAppearanceTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Gordian.Engine.Events;
using Gordian.Tests.Shared;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Opcode 0xB6, the event's own look change, and the hide bits of 0x38's mode mask (#704): Rabao event 155 dresses
    /// Jourdenaux's stand-in in his look and hides the in-zone Jourdenaux, who has no part in the scene.
    /// </summary>
    public class EventAppearanceTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private const uint StandIn = 0x010F7060;
        private const uint Jourdenaux = 0x010F705E;
        private const uint OtherPc = 0x00054321;

        private static IEnumerable<byte> Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        /// <summary>Rabao event 155's stand-in at pc 0x0005 and 0x0019: <c>B6 0B</c> from nine references, <c>B6 0A</c>.</summary>
        private static byte[] StandInDress() =>
            new byte[] { 0xB6, 0x0B }.Concat(new[] { 0, 1, 2, 2, 3, 2, 3, 2, 2 }.SelectMany(Ref))
                .Concat(new byte[] { 0xB6, 0x0A }).Concat(Ref(4)).ToArray();

        /// <summary>The stand-in block's references those operands name: race 3, face 15, 0, hands / feet 8, ranged 14.</summary>
        private static readonly uint[] StandInReferences = { 3, 15, 0, 8, 14 };

        private static EventVm Make(byte[] code, RecordingHost host, uint[] references)
        {
            var block = new EventBlock(StandIn, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 155 }, references, code);
            return new EventVm(block, 155, new EventWorkZone(), host, StandIn, 0x60);
        }

        [Fact]
        public void FullLookAndRanged_DressTheEventEntity_OneChangePerFrame()
        {
            var host = new RecordingHost();
            var vm = Make(StandInDress().Concat(new byte[] { 0x00 }).ToArray(), host, StandInReferences);

            vm.Tick(Frame);
            var (id, full) = Assert.Single(host.Appearances);
            Assert.Equal(StandIn, id);
            Assert.Equal(3, full.Race);
            Assert.Equal(0, full.FirstSlot);
            Assert.Equal(new[] { 15, 0, 0, 8, 0, 8, 0, 0 }, full.Values);

            vm.Tick(Frame);
            var ranged = host.Appearances[1].Change;
            Assert.Null(ranged.Race);
            Assert.Equal(8, ranged.FirstSlot);
            Assert.Equal(new[] { 14 }, ranged.Values);

            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Empty(host.Skipped);
        }

        [Fact]
        public void HairRaceSlotAndSize_EachWriteTheirField()
        {
            // B6 00 hair ; B6 01 race ; B6 05 hands ; B6 0F size ; 00
            var code = new byte[] { 0xB6, 0x00 }.Concat(Ref(0)).Concat(new byte[] { 0xB6, 0x01 }).Concat(Ref(1))
                .Concat(new byte[] { 0xB6, 0x05 }).Concat(Ref(2)).Concat(new byte[] { 0xB6, 0x0F }).Concat(Ref(3)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 2959, 7, 40, 95 });
            for (int i = 0; i < 10 && !vm.IsFinished; i++) vm.Tick(Frame);

            Assert.Equal(new (int?, int, int[])[] { (null, 0, new[] { 2959 }), (7, 0, Array.Empty<int>()), (null, 3, new[] { 40 }) },
                host.Appearances.Select(a => (a.Change.Race, a.Change.FirstSlot, a.Change.Values)).ToArray(), new ChangeComparer());
            Assert.Equal(new[] { (StandIn, 95) }, host.ModelSizes);
            Assert.True(vm.IsFinished);
        }

        /// <summary><c>B6 0D</c> as Southern San d'Oria 0x010E6122 lays it out (#716): flag, colour, then body, head, feet and hands, each part a different value.</summary>
        [Fact]
        public void ChocoboLook_0x0D_GivesRacePlus32_EachOperandItsField_AndClearsTheRest()
        {
            // B6 0D flag colour body head feet hands ; 00. References: 8, 2 (blue), then 1-4, one per part.
            var code = new byte[] { 0xB6, 0x0D }.Concat(new[] { 0, 1, 2, 3, 4, 5 }.SelectMany(Ref)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 8, 2, 1, 2, 3, 4 });
            for (int i = 0; i < 10 && !vm.IsFinished; i++) vm.Tick(Frame);

            Assert.True(vm.IsFinished);
            Assert.Empty(host.Skipped);
            var change = Assert.Single(host.Appearances).Change;
            Assert.Equal(34, change.Race);
            Assert.Equal(0, change.FirstSlot);
            // hair, head, body, hands, legs, feet, main, sub, ranged: hair, legs and the weapons cleared.
            Assert.Equal(new[] { 0, 2, 1, 4, 0, 3, 0, 0, 0 }, change.Values);
        }

        /// <summary>0x0E takes legs (the chocobo's armour) after the four parts of 0x0D.</summary>
        [Fact]
        public void ChocoboLook_0x0E_AlsoGivesLegs()
        {
            var code = new byte[] { 0xB6, 0x0E }.Concat(new[] { 0, 1, 2, 3, 4, 5, 6 }.SelectMany(Ref)).Concat(new byte[] { 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 0, 4, 1, 2, 3, 4, 5 });
            for (int i = 0; i < 10 && !vm.IsFinished; i++) vm.Tick(Frame);

            Assert.True(vm.IsFinished);
            var change = Assert.Single(host.Appearances).Change;
            Assert.Equal(36, change.Race);
            Assert.Equal(new[] { 0, 2, 1, 4, 5, 3, 0, 0, 0 }, change.Values);
        }

        [Fact]
        public void ApplyTo_ChocoboLook_ClearsTheFaceAndWeapons_AndKeysAChocobo()
        {
            var look = new EntityAppearance();
            look.CopyFrom(new ushort[] { 0x0108, 0x1010, 0x2020, 0x3030, 0x4040, 0x5050, 0x6060, 0x7070, 0x8080 });
            // head 1, body 0, hands 2, legs 1, feet 3
            var chocobo = new EventAppearanceChange(33, 0, new[] { 0, 1, 0, 2, 1, 3, 0, 0, 0 }).ApplyTo(look);

            Assert.Equal(new ushort[] { 0x2100, 0x1001, 0x2000, 0x3002, 0x4001, 0x5003, 0x6000, 0x7000, 0x8000 }, chocobo.GrapIdTable);
            var key = Assert.NotNull(ResourceManager.CharacterLookKey.Of(chocobo));
            Assert.True(MountModels.ChocoboLook.TryOf(key, out var parts));
            Assert.Equal(new MountModels.ChocoboLook(MountModels.ChocoboColor.Black,
                Body: 0, Feet: 3, Head: 1, Tail: 2, Armour: 1), parts);
        }

        [Fact]
        public void OtherSubs_AreSteppedByTheirLength()
        {
            // B6 0C (4 bytes) ; B6 12 (2 bytes) ; 00
            var code = new byte[] { 0xB6, 0x0C }.Concat(Ref(0)).Concat(new byte[] { 0xB6, 0x12, 0x00 }).ToArray();
            var host = new RecordingHost();
            var vm = Make(code, host, new uint[] { 1 });
            for (int i = 0; i < 10 && !vm.IsFinished; i++) vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Equal(new byte[] { 0xB6, 0xB6 }, host.Skipped);
            Assert.Empty(host.Appearances);
        }

        private sealed class ChangeComparer : IEqualityComparer<(int?, int, int[])>
        {
            public bool Equals((int?, int, int[]) a, (int?, int, int[]) b) => a.Item1 == b.Item1 && a.Item2 == b.Item2 && a.Item3.SequenceEqual(b.Item3);
            public int GetHashCode((int?, int, int[]) v) => HashCode.Combine(v.Item1, v.Item2);
        }

        // ---- the look an event change gives ----

        /// <summary>LandSandBoat sends the stand-in as a gear look with race 0 and no gear: drawn as a Hume male, face 0.</summary>
        private static EntityAppearance StandInServerLook()
        {
            var look = new EntityAppearance();
            look.CopyFrom(new ushort[] { 0x0100, 0x1000, 0x2000, 0x3000, 0x4000, 0x5000, 0x6000, 0x7000, 0x8000 });
            return look;
        }

        [Fact]
        public void ApplyTo_GivesJourdenauxsLook_WithTheSlotNibbles_AndLeavesTheServersLook()
        {
            var server = StandInServerLook();
            var dressed = new EventAppearanceChange(3, 0, new[] { 15, 0, 0, 8, 0, 8, 0, 0 }).ApplyTo(server);
            dressed = new EventAppearanceChange(null, 8, new[] { 14 }).ApplyTo(dressed);

            // Jourdenaux in LandSandBoat: Elvaan male, face 15, hands 0x3008, feet 0x5008, ranged 0x800E.
            Assert.Equal(new ushort[] { 0x030F, 0x1000, 0x2000, 0x3008, 0x4000, 0x5008, 0x6000, 0x7000, 0x800E }, dressed.GrapIdTable);
            Assert.Equal(0x0100, server.FaceModel);
            Assert.Equal(0x3000, server.Hands);
        }

        [Fact]
        public void ApplyTo_HairOfAFixedModelIsItsModel_AndRaceZeroIsTheHumeMale()
        {
            var monster = new EntityAppearance { ModelId = 326 };
            Assert.Equal(2959u, new EventAppearanceChange(null, 0, new[] { 2959 }).ApplyTo(monster).ModelId);
            Assert.Equal(326u, monster.ModelId);

            var look = new EventAppearanceChange(0, 0, new[] { 4 }).ApplyTo(new EntityAppearance());
            Assert.Equal(0x0104, look.FaceModel);
        }

        [Fact]
        public void ApplyTo_ARaceMakesAFixedModelARaceLook()
        {
            var dressed = new EventAppearanceChange(3, 0, new[] { 15, 0, 0, 8, 0, 8, 0, 0 }).ApplyTo(new EntityAppearance { ModelId = 326 });
            Assert.Equal(0u, dressed.ModelId);
            Assert.Equal(0x030F, dressed.FaceModel);
            Assert.Equal(0x3008, dressed.Hands);
        }

        // ---- the dialog controller ----

        /// <summary>An event DAT of blocks that each carry event 155 at offset 0.</summary>
        private static byte[] Script(params (uint Actor, uint[] References, byte[] Code)[] blocks) =>
            EventDatBuilder.Build(blocks.Select(b => (b.Actor, new ushort[] { 155 }, new ushort[] { 0 }, b.References, b.Code)).ToArray());

        private static (EventDialogController Controller, Gordian.Core.Network.PacketParser Parser) Attached(byte[] script)
        {
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden");
            return (controller, parser);
        }

        private static WorldEntity Add(Gordian.Core.Network.PacketParser parser, uint id, EntityType type)
        {
            var entity = new WorldEntity(id, (ushort)(id & 0x3FF), type);
            parser.World.UpsertEntity(entity);
            Assert.True(parser.World.TryGetByServerId(id, out var added));
            return added;
        }

        [Fact]
        public void Controller_DrawsTheEventLook_ThenTheServersLookItSentMeanwhile()
        {
            // The stand-in dresses itself, waits 5 frames, ends.
            var code = StandInDress().Concat(new byte[] { 0x1C }).Concat(Ref(5)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, StandInReferences.Append(5u).ToArray(), code)));
            var standIn = Add(parser, StandIn, EntityType.Npc);
            standIn.Appearance.CopyFrom(StandInServerLook().GrapIdTable);

            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, 0);
            for (int i = 0; i < 3; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.Equal(0x030F, standIn.DrawnAppearance.FaceModel);
            Assert.Equal(0x800E, standIn.DrawnAppearance.RangedWeapon);

            // A look the server sends while the event runs is the one drawn after it.
            standIn.Appearance.GrapIdTable = new ushort[] { 0x0105, 0x1000, 0x2010, 0x3000, 0x4000, 0x5000, 0x6000, 0x7000, 0x8000 };
            controller.Tick(Frame);
            Assert.Equal(0x030F, standIn.DrawnAppearance.FaceModel);

            for (int i = 0; i < 60 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.Null(standIn.EventAppearance);
            Assert.Same(standIn.Appearance, standIn.DrawnAppearance);
            Assert.Equal(0x2010, standIn.DrawnAppearance.Body);
        }

        [Fact]
        public void Controller_ModelSize_ScalesTheEntityForTheEvent()
        {
            var code = new byte[] { 0xB6, 0x0F }.Concat(Ref(0)).Concat(new byte[] { 0x1C }).Concat(Ref(1)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, new uint[] { 87, 5 }, code)));
            var standIn = Add(parser, StandIn, EntityType.Npc);

            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, 0);
            for (int i = 0; i < 2; i++) controller.Tick(Frame);
            Assert.Equal(0.87f, EntityDrawScale.Of(standIn), 3);

            for (int i = 0; i < 60 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.Equal(1f, EntityDrawScale.Of(standIn));
        }

        [Fact]
        public void Controller_ModeMask_HidesOutsidersByItsBits_AndShowsThemWhenADropFollows()
        {
            // The stand-in's script: 38 0x13 ; wait 5 ; 38 0x03 ; wait 5 ; 00. Jourdenaux and another player take no part.
            var code = new byte[] { 0x38 }.Concat(Ref(0)).Concat(new byte[] { 0x1C }).Concat(Ref(2))
                .Concat(new byte[] { 0x38 }).Concat(Ref(1)).Concat(new byte[] { 0x1C }).Concat(Ref(2)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, new uint[] { 0x13, 0x03, 5 }, code)));
            var standIn = Add(parser, StandIn, EntityType.Npc);
            var jourdenaux = Add(parser, Jourdenaux, EntityType.Npc);
            var pc = Add(parser, OtherPc, EntityType.Player);

            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, 0);
            controller.Tick(Frame);
            controller.Tick(Frame);
            Assert.True(jourdenaux.IsEventHidden);
            Assert.True(pc.IsEventHidden);
            Assert.False(standIn.IsEventHidden);

            // The script runs from the frame after the start, and its first tick counts no time (#989): 0x03 runs on the ninth.
            for (int i = 0; i < 7; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.False(jourdenaux.IsEventHidden); // 0x03 drops NO_NPCS
            Assert.True(pc.IsEventHidden);          // and keeps NO_PCS

            for (int i = 0; i < 60 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.False(pc.IsEventHidden);
        }

        [Fact]
        public void Controller_ModeMask_DoesNotShowWhatTheServersFlagsHide()
        {
            // Server: NO_NPCS. Script: 38 0x13 ; wait 5 ; 38 0x03 (drops NO_NPCS) ; wait 5 ; 00.
            var code = new byte[] { 0x38 }.Concat(Ref(0)).Concat(new byte[] { 0x1C }).Concat(Ref(2))
                .Concat(new byte[] { 0x38 }).Concat(Ref(1)).Concat(new byte[] { 0x1C }).Concat(Ref(2)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, new uint[] { 0x13, 0x03, 5 }, code)));
            Add(parser, StandIn, EntityType.Npc);
            var jourdenaux = Add(parser, Jourdenaux, EntityType.Npc);
            var pc = Add(parser, OtherPc, EntityType.Player);

            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, (ushort)CutsceneFlags.NoNpcs);
            for (int i = 0; i < 8; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.True(pc.IsEventHidden);          // the script's NO_PCS, kept by 0x03
            Assert.True(jourdenaux.IsEventHidden);  // 0x03 drops the script's NO_NPCS, not the server's
        }

        [Fact]
        public void Controller_LookAndSizeOfALateParticipant_AreAppliedInOrderWhenItArrives()
        {
            // B6 0B ; B6 0A ; B6 0F ; wait 30 ; 00: the stand-in arrives after its script has run the three.
            var code = StandInDress().Concat(new byte[] { 0xB6, 0x0F }).Concat(Ref(5)).Concat(new byte[] { 0x1C }).Concat(Ref(6))
                .Concat(new byte[] { 0x00 }).ToArray();
            // The start waits for every NPC whose block carries the event (#1037), so a late participant is one whose block
            // runs it as the 0xFFFE catch-all; Jourdenaux carries it and holds it open for 60 frames.
            var script = EventDatBuilder.Build(
                (Jourdenaux, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 60 }, new byte[] { 0x1C, 0x00, 0x80, 0x00 }),
                (StandIn, new ushort[] { 0xFFFE }, new ushort[] { 0 }, StandInReferences.Concat(new uint[] { 87, 30 }).ToArray(), code));
            var (controller, parser) = Attached(script);
            Add(parser, Jourdenaux, EntityType.Npc);
            parser.Progression.StartEvent(Jourdenaux, 0x5E, 0, 155, 0);
            for (int i = 0; i < 5; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);

            var standIn = Add(parser, StandIn, EntityType.Npc);
            standIn.Appearance.CopyFrom(StandInServerLook().GrapIdTable);
            controller.Tick(Frame);
            Assert.Equal(0x030F, standIn.DrawnAppearance.FaceModel);
            Assert.Equal(0x800E, standIn.DrawnAppearance.RangedWeapon); // the ranged change after the full look
            Assert.Equal(0.87f, standIn.EventModelScale, 3);
        }

        [Fact]
        public void Controller_ModeMask_HidesAnOutsiderThatArrivesLater()
        {
            // 38 0x13 ; wait 30 ; 00. Jourdenaux arrives after the mask is set; the server's flags hide nothing.
            var code = new byte[] { 0x38 }.Concat(Ref(0)).Concat(new byte[] { 0x1C }).Concat(Ref(1)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, new uint[] { 0x13, 30 }, code)));
            Add(parser, StandIn, EntityType.Npc);
            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, 0);
            for (int i = 0; i < 3; i++) controller.Tick(Frame);

            var jourdenaux = Add(parser, Jourdenaux, EntityType.Npc);
            controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.True(jourdenaux.IsEventHidden);
        }

        [Fact]
        public void Controller_ModeMaskDrop_LeavesAnOutsiderTheScriptHidItself()
        {
            // 38 0x13 ; wait 5 ; 4E 01 Jourdenaux (the script hides him itself) ; 38 0x03 ; wait 5 ; 00
            var code = new byte[] { 0x38 }.Concat(Ref(0)).Concat(new byte[] { 0x1C }).Concat(Ref(2))
                .Concat(new byte[] { 0x4E, 0x01 }).Concat(BitConverter.GetBytes(Jourdenaux))
                .Concat(new byte[] { 0x38 }).Concat(Ref(1)).Concat(new byte[] { 0x1C }).Concat(Ref(2)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, new uint[] { 0x13, 0x03, 5 }, code)));
            Add(parser, StandIn, EntityType.Npc);
            var jourdenaux = Add(parser, Jourdenaux, EntityType.Npc);

            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, 0);
            for (int i = 0; i < 10; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.True(jourdenaux.IsEventHidden); // 0x03 drops NO_NPCS, but the script's own hide stands
        }

        [Fact]
        public void Controller_ModeMaskChange_LeavesAnOutsiderTheScriptShowed()
        {
            // 38 0x13 ; wait 5 ; 4E 00 Jourdenaux (the script shows him) ; 38 0x10 (drops NO_PCS, keeps NO_NPCS) ; wait 5 ; 00
            var code = new byte[] { 0x38 }.Concat(Ref(0)).Concat(new byte[] { 0x1C }).Concat(Ref(2))
                .Concat(new byte[] { 0x4E, 0x00 }).Concat(BitConverter.GetBytes(Jourdenaux))
                .Concat(new byte[] { 0x38 }).Concat(Ref(1)).Concat(new byte[] { 0x1C }).Concat(Ref(2)).Concat(new byte[] { 0x00 }).ToArray();
            var (controller, parser) = Attached(Script((StandIn, new uint[] { 0x13, 0x10, 5 }, code)));
            Add(parser, StandIn, EntityType.Npc);
            var jourdenaux = Add(parser, Jourdenaux, EntityType.Npc);

            parser.Progression.StartEvent(StandIn, 0x60, 0, 155, 0);
            controller.Tick(Frame);
            controller.Tick(Frame); // the script runs from the frame after the start (#989)
            Assert.True(jourdenaux.IsEventHidden);
            for (int i = 0; i < 9; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.False(jourdenaux.IsEventHidden);
        }
    }
}

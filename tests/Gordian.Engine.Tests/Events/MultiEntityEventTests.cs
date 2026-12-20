// tests/Gordian.Engine.Tests/Events/MultiEntityEventTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Engine.Events;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Events;
using Gordian.Core.Resources.Tables;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>
    /// Events that several entities play (#85): the new-character intro cutscenes (#86) and NPC talks where a second
    /// NPC answers, run from the installed game's event DATs the way the dialog
    /// controller runs an event: one VM per entity whose block carries the event id (or the catch-all), all in one
    /// <see cref="EventScene"/>. Event ids from LandSandBoat <c>scripts/quests/hiddenQuests/New_Character_Cutscenes.lua</c>.
    /// Skipped without the game install.
    /// </summary>
    public class MultiEntityEventTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;
        private const uint PlayerId = 0x00012345;
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);
        private readonly ITestOutputHelper _output;

        public MultiEntityEventTests(ITestOutputHelper output) => _output = output;

        private static ResourceManager? OpenGame()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            return rm;
        }

        private sealed class Run
        {
            public required EventScene Scene { get; init; }
            public required RecordingHost Host { get; init; }
            public required ZoneDialogTable Dialog { get; init; }
            public Dictionary<uint, Dictionary<byte, int>> Opcodes { get; } = new();
            public int Ticks { get; set; }
        }

        /// <summary>Runs an event to its end on every carrying entity, confirming each line and answering queries with option 1.</summary>
        private Run RunScene(ResourceManager rm, int zoneId, ushort eventId, Action<RecordingHost>? setup = null)
        {
            var script = ZoneEventScript.Parse(rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(zoneId))!)!;
            var dialog = ZoneDialogTable.Parse(rm.LoadDatBytesByFileId(ZoneDialogTable.GetFileId(zoneId))!)!;
            var host = new RecordingHost();
            setup?.Invoke(host);
            // The schedulers run for the lengths the retail scene and motion DATs give (#165).
            var scenes = new Dictionary<int, EventSceneResource?>();
            var banks = new Dictionary<int, Gordian.Core.Animation.EventMotionBank?>();
            host.RoutineSource = (fileId, routine) =>
            {
                if (!scenes.TryGetValue(fileId, out var resource))
                {
                    var bytes = rm.LoadDatBytesByFileId(fileId);
                    scenes[fileId] = resource = bytes == null ? null : EventSceneResource.Parse(bytes);
                }
                return resource != null && resource.TryGetRoutine(routine, out var r) ? r.TotalFrames : 0;
            };
            host.MotionSource = (source, resource, routine) =>
            {
                if (source != EventMotionSource.Bank) return 0;
                if (!banks.TryGetValue(resource, out var bank))
                {
                    var bytes = rm.LoadDatBytesByFileId(resource);
                    banks[resource] = bank = bytes == null ? null : Gordian.Core.Animation.EventMotionBank.Parse(bytes, resource);
                }
                return bank?.GetRoutineFrames(routine) ?? 0;
            };
            var zone = new EventWorkZone();
            host.WorkZone = zone;
            var scene = new EventScene(zone) { PlayerServerId = PlayerId };
            var run = new Run { Scene = scene, Host = host, Dialog = dialog };
            foreach (var block in script.Blocks)
            {
                if (block.ActorId == EventBlock.ZoneActor) continue;
                if (block.IndexOf(eventId) < 0 && block.IndexOf(EventBlock.AnyEventId) < 0) continue;
                uint id = block.ActorId == EventBlock.PlayerActor ? PlayerId : block.ActorId;
                var vm = new EventVm(block, eventId, scene, host, id, (ushort)(id & 0x3FF));
                var counts = run.Opcodes[id] = new Dictionary<byte, int>();
                vm.Trace = (_, op) => counts[op] = counts.GetValueOrDefault(op) + 1;
            }
            for (; run.Ticks < 200_000 && !scene.IsFinished; run.Ticks++)
            {
                scene.Tick(Frame);
                if (scene.IsWaitingForConfirm) scene.Confirm();
                host.ReceivePending = false;
                if (host.Queries.Count > 0 && host.QueryResult == 0) host.QueryResult = 1;
            }
            _output.WriteLine($"zone {zoneId} event {eventId}: {scene.Actors.Count} entities, {run.Ticks} ticks ({run.Ticks / 60.0:F1} s), ended={scene.IsEnded} end=0x{scene.EndParameter:X}, updates {string.Join(",", host.Updates)}");
            foreach (var vm in scene.Actors)
            {
                var ops = run.Opcodes[vm.EntityServerId];
                int requests = new byte[] { 0x27, 0x28, 0x29, 0x2A }.Sum(o => ops.GetValueOrDefault(o));
                int lines = host.Printed.Count(p => p.Id == vm.EntityServerId);
                _output.WriteLine($"  0x{vm.EntityServerId:X8}{(vm.CarriesEvent ? "" : " (catch-all)")}: {ops.Values.Sum()} ops, {requests} request ops, finished={vm.IsFinished}");
            }
            foreach (var p in host.Printed) _output.WriteLine($"    0x{p.Id:X8} msg {p.Message}: {dialog.GetPlainText(p.Message)}");
            int found = host.SceneTasks.Count(t => host.RoutineSource!(t.FileId, t.Routine) > 0);
            int gestures = host.Motions.Count(m => host.MotionSource!(m.Source, m.Resource, m.Routine) > 0);
            _output.WriteLine($"  scene tasks {host.SceneTasks.Count} ({found} found, files {string.Join(",", host.SceneTasks.Select(t => t.FileId).Distinct())}), " +
                $"motions {host.Motions.Count} ({gestures} from banks), camera holds {string.Join(",", host.CameraHolds)}");
            Assert.True(scene.IsFinished);
            return run;
        }

        /// <summary>
        /// Valkurm Dunes (115), event 1002 of a treasure casket (actor 0x01073201): the locked casket's menu, "Enter a
        /// combination" then the two-digit number window (opcode 0x71 subs 0x12 / 0x13, XiEvents OpCodes/0x0071). The event
        /// ends with the number in the top 16 bits, which LandSandBoat <c>scripts/globals/caskets.lua</c> reads as
        /// <c>option &gt;&gt; 16</c>. Before #582 round 2 the VM stepped over 0x71, so the casket got 9999 (0x270F0101, the
        /// maintainer's retail log 2026-11-15) and answered "You were unable to enter a combination". A cancelled window
        /// reads as 0, which the script turns into 9999 itself.
        /// </summary>
        [Theory]
        [InlineData(42, 0x002A0101u)]
        [InlineData(0, 0x270F0101u)]
        public void TreasureCasketCombination_SendsTheNumberEntered(int entered, uint endParameter)
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 115, 1002, host =>
            {
                host.NumberAnswer = entered;
                host.QueryAnswers.Enqueue(2);
                host.QueryAnswers.Enqueue(2);
            });
            Assert.Equal(new[] { 2 }, run.Host.NumberInputs);
            Assert.Equal(endParameter, run.Scene.EndParameter);
        }

        /// <summary>
        /// Castle Oztroja (151), event 13: the last Brass Statue (LandSandBoat <c>Brass_Statue.lua</c>, #1321) asks for three
        /// words, sending each and waiting for the server's answer, whose first number (1, 2, 3) says it was right.
        /// </summary>
        [Fact]
        public void CastleOztrojaStatue_SendsThreePasswords()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 151, 13, host =>
            {
                host.PasswordSent = () => host.WorkZone?.SetParameters(new[] { host.PasswordsSent, 0, 0, 0, 0, 0, 0, 0 });
            });
            Assert.Equal(new[] { 16, 16, 16 }, run.Host.PasswordInputs);
            Assert.Equal(3, run.Host.PasswordsSent);
            Assert.DoesNotContain((byte)0x71, run.Host.Skipped);
        }

        /// <summary>
        /// Port Jeuno (246), event 324 (Abyssea "A Journey Begins", LandSandBoat <c>A_Journey_Begins.lua</c>, on zoning in):
        /// the director 0x010F6090 holds the player's head on the look axis (0, 1024) with 0x79 sub 2 and clears it with 0x7B
        /// 121 frames later, the shot from behind the player before the pink flash in the maintainer's retail recording
        /// (2026-10-02, #188); the scene sets no head turn speed.
        /// </summary>
        [Fact]
        public void PortJeunoAbysseaIntro_HoldsThePlayersHeadOnALookAxis()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 246, 324);
            Assert.Equal((PlayerId, 0, 1024), Assert.Single(run.Host.LookAxes));
            Assert.Empty(run.Host.HeadTurnSpeeds);
            Assert.Contains(run.Host.Looks, l => l.Id == PlayerId && l.Target == uint.MaxValue);
        }

        /// <summary>
        /// Port Jeuno 324 (#209): the director ends the player's look at the flash marker 0x010F608F with 0x7B, and the
        /// player's own script then plays <c>atp0</c> from the race package skeleton slot · 10 + 70 (Tarutaru: race 5,
        /// slot 4, package 110), which is in the race sets table (file 61281), not the first two. It is the stand looking
        /// up that retail holds through the front shot under the flash (about 1:17-1:21 in the maintainer's recording,
        /// 2026-10-02).
        /// </summary>
        [Fact]
        public void PortJeunoAbysseaIntro_ThePlayerLooksUpFromItsRacePackage()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 246, 324, host => host.EntityValues[7] = 5);
            var looks = run.Host.Looks.Where(l => l.Id == PlayerId).Select(l => l.Target).ToList();
            int marker = looks.IndexOf(0x010F608F);
            Assert.True(marker >= 0);
            Assert.Equal(uint.MaxValue, looks[marker + 1]);
            var atp = Assert.Single(run.Host.Motions, m => m.Id == PlayerId && m.Routine == "atp0");
            Assert.Equal((EventMotionSource.Package, 110), (atp.Source, atp.Resource));
            Assert.Equal(new[] { 61281 }, Gordian.Core.Animation.EventMotionBank.PackageFiles(110));
        }

        /// <summary>
        /// Upper Jeuno 10221 (Rhapsodies 2-4 "Numbering Days", LandSandBoat <c>2_04_Numbering_Days.lua</c>) plays
        /// <c>orz0</c> on the player from the second race sets table (#228): package 140 + 10 · skeleton slot, chosen by a
        /// branch per race with a literal package (Tarutaru: race 5, slot 4, package 180 = file 87865). Before #228 the
        /// package was not located and the gesture fell back to the player's own motions, which have no <c>orz0</c>.
        /// </summary>
        [Fact]
        public void UpperJeunoNumberingDays_ThePlayerDespairsFromItsRacePackage()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 244, 10221, host => host.EntityValues[7] = 5);
            var orz = Assert.Single(run.Host.Motions, m => m.Id == PlayerId && m.Routine == "orz0");
            Assert.Equal((EventMotionSource.Package, 180), (orz.Source, orz.Resource));
            Assert.Equal(new[] { 87865 }, Gordian.Core.Animation.EventMotionBank.PackageFiles(180));
            var bank = Gordian.Core.Animation.EventMotionBank.Parse(rm.LoadDatBytesByFileId(87865)!, 87865);
            Assert.True(bank!.GetRoutineFrames("orz0") > 0);
        }

        /// <summary>
        /// Upper Jeuno 10221 (#237): Iroha's poses come from opcode 0x5F sub 3 (0x5B's motion without its yield), which
        /// was stepped over: she kneels (<c>hiz0</c>, bank 70204), writhes (<c>kru0</c>, 70209) and gets up (<c>hiz1</c>),
        /// and her vanishing is the scene routine <c>kie1</c> of file 70795, whose 0x29 takes her to alpha 0.
        /// </summary>
        [Fact]
        public void UpperJeunoNumberingDays_IrohaKneelsAndVanishes()
        {
            var rm = OpenGame();
            if (rm == null) return;
            const uint Iroha = 0x010F40FF;
            var run = RunScene(rm, 244, 10221, host => host.EntityValues[7] = 5);
            Assert.Equal(new[] { "hiz0", "kru0", "hiz1" }, run.Host.Motions.Where(m => m.Id == Iroha).Select(m => m.Routine));
            Assert.All(run.Host.Motions.Where(m => m.Id == Iroha), m => Assert.True(run.Host.MotionSource!(m.Source, m.Resource, m.Routine) > 0));
            Assert.DoesNotContain((byte)0x5F, run.Host.Skipped);
            Assert.Contains(run.Host.SceneTasks, t => t.Caster == Iroha && t.FileId == 70795 && t.Routine == "kie1");

            var scene = EventSceneResource.Parse(rm.LoadDatBytesByFileId(70795)!);
            Gordian.Core.Resources.Events.SceneRoutine? Find(string name) => scene.TryGetRoutine(name, out var r) ? r : null;
            var track = new Gordian.Core.World.ActorColorTrack();
            Assert.True(track.Schedule(Find("kie1")!, 0, Find));
            Assert.Equal(1f, track.Sample(170 / 60.0).W, 3);
            Assert.Equal(0f, track.Sample(200 / 60.0).W, 3);
            // kie0 dims her through eff0 (started at 183, 0x29 to alpha 0x6C at 109-199 of it).
            var dim = new Gordian.Core.World.ActorColorTrack();
            Assert.False(dim.Schedule(Find("kie0")!, 0));
            Assert.True(dim.Schedule(Find("kie0")!, 0, Find));
            Assert.Equal(0x6C / 128f, dim.Sample(400 / 60.0).W, 3);
        }

        /// <summary>
        /// Northern San d'Oria 898 (#238, Sunbreeze Festival): the Moogle directs the scene and shows itself (<c>22 00</c>,
        /// after the server's Disappear status hid it), the shots are its tasks of file 70987, the player summons with
        /// <c>star</c> / <c>stop</c> of file 70609, and the second Mumor (the Trust) appears with <c>main</c> of 70612,
        /// which fades her in from alpha 0.
        /// </summary>
        [Fact]
        public void NorthernSandoriaSunbreeze_TheMoogleShowsItself_AndTheTrustMumorFadesIn()
        {
            var rm = OpenGame();
            if (rm == null) return;
            const uint Moogle = 0x010E7169, TrustMumor = 0x010E7178;
            var run = RunScene(rm, 231, 898);
            Assert.False(run.Host.Hidden[Moogle]);
            Assert.Contains(run.Host.SceneTasks, t => t.Caster == Moogle && t.FileId == 70987);
            Assert.Equal(new[] { "star", "stop" }, run.Host.SceneTasks.Where(t => t.FileId == 70609).Select(t => t.Routine));
            Assert.Contains(run.Host.SceneTasks, t => t.Caster == TrustMumor && t.FileId == 70612 && t.Routine == "main");
            Assert.False(run.Host.Hidden.GetValueOrDefault(TrustMumor));
        }

        /// <summary>
        /// Northern San d'Oria 898 (#238 round 1): the player kneels into the crafting pose while summoning. 70609's scene
        /// routines play the actor's own clips with op 0x05: <c>star</c> starts <c>mot0</c> at once, whose <c>ri0?</c> is held
        /// until replaced, and <c>stop</c> starts <c>mot1</c> at tick 271, whose <c>rx2?</c> plays once (the rise).
        /// </summary>
        [Fact]
        public void NorthernSandoriaSunbreeze_ThePlayerKneelsWhileSummoning()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var bank = Gordian.Core.Animation.EventMotionBank.Parse(rm.LoadDatBytesByFileId(70609)!, 70609)!;
            Assert.Equal(0, bank.FirstClipTick("star"));
            Assert.Equal(271, bank.FirstClipTick("stop"));
            Assert.False(bank.PlaysClip("kill"));
            Assert.False(bank.PlaysClip("sesp"));
        }

        /// <summary>
        /// Northern San d'Oria 898 through the dialog controller (#238): the Moogle, hidden by the server, is drawn once
        /// its script shows it; the Trust Mumor, made invisible by 0x6C at the start, is visible again once 70612's
        /// <c>main</c> has faded her in (0x6C and the routine's 0x29 share one alpha, so the routine takes it over).
        /// </summary>
        [Fact]
        public void NorthernSandoriaSunbreeze_TheTrustMumorAppearsWhenSummoned()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Cybin", requestEntity: index => ServeNpc(parser, 231, index));
            const uint Moogle = 0x010E7169, Mumor = 0x010E7177, TrustMumor = 0x010E7178, Blank = 0x010E7179;
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 231);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            foreach (uint id in new[] { Moogle, Mumor, TrustMumor, Blank })
            {
                parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(id, (ushort)(id & 0x3FF), Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            }
            parser.Progression.StartEvent(PlayerId, 0x400, 231, 898, 0);
            bool moogleDrawn = false, trustHidden = false, trustBack = false;
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                if (!controller.IsActive) continue;
                parser.World.TryGetByServerId(Moogle, out var moogle);
                parser.World.TryGetByServerId(TrustMumor, out var trust);
                moogleDrawn |= moogle!.IsDrawn;
                float alpha = trust!.EventAlpha / (float)Gordian.Core.World.WorldEntity.OpaqueEventAlpha;
                if (trust.ActorColor.IsActive) alpha = Math.Min(alpha, trust.ActorColor.Sample(Gordian.Core.World.ActorColorTrack.Now + 2.0).W);
                if (alpha <= 0) trustHidden = true;
                else if (trustHidden && alpha >= 1) trustBack = true;
            }
            Assert.True(moogleDrawn);
            Assert.True(trustHidden);
            Assert.True(trustBack);
        }

        /// <summary>
        /// Pso'Xja (9) event 2, the mothercrystal (CoP, #459): the scene walks the player through a zone 9 corridor at
        /// (-380, 48, 332), opens stage zone 541 (0x34), places the player there last at (-348.5, -19.1, -396.0) and comes
        /// back (0x35). Retail leaves the player where it stood (459-psoxja-cs2.mp4, 2026-11-08: the start position,
        /// unchanged before and after); #338's keep-the-placement rule moved it to the stage-zone spot, outside zone 9's
        /// geometry.
        /// </summary>
        [Fact]
        public void PsoXjaMothercrystal_LeavesThePlayerWhereItStood()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            var query = new Gordian.Core.Resources.Ui.UiMenuDefinition
            {
                Name = Gordian.Engine.Ui.StockUiMenuController.QueryMenu,
                Frame = new Gordian.Core.Resources.Ui.UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88, Anchor = Gordian.Core.Resources.Ui.UiAnchor.BottomLeft },
                Buttons = new List<Gordian.Core.Resources.Ui.UiMenuButton>
                {
                    new() { ButtonId = 1, X = 28, Y = 28, Width = 132, Height = 16, NavUp = 1, NavDown = 2, NavLeft = 1, NavRight = 1 },
                    new() { ButtonId = 2, X = 28, Y = 48, Width = 132, Height = 16, NavUp = 1, NavDown = 2, NavLeft = 2, NavRight = 2 },
                },
            };
            var menus = new Gordian.Engine.Ui.StockUiMenuController { Library = Gordian.Core.Resources.Ui.UiResourceLibrary.FromDefinitions(new[] { query }) };
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(), menus, () => "Cybin");
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 9);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            parser.LocalPlayer.ServerId = PlayerId;
            var start = new System.Numerics.Vector3(-29.956f, -0.002f, 212.521f);
            var self = new Gordian.Core.World.PlayerEntity(PlayerId, 0x400) { Position = start, IsSpawned = true };
            parser.World.UpsertEntity(self);
            var script = ZoneEventScript.Parse(rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(9))!)!;
            foreach (var block in script.Blocks)
            {
                if (block.ActorId is EventBlock.ZoneActor or EventBlock.PlayerActor || block.ActorId >= 0x7F000000) continue;
                if (block.IndexOf(2) < 0 && block.IndexOf(EventBlock.AnyEventId) < 0) continue;
                parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(block.ActorId, (ushort)(block.ActorId & 0x3FF), Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            }
            parser.Progression.StartEvent(PlayerId, 0x400, 9, 2, 0);
            bool walked = false, openedStage = false;
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                if (menus.Top is { IsQuery: true } top)
                {
                    while (top.SelectedButtonId != 1) menus.Move(Gordian.Engine.Input.InputAction.MenuUp);
                    menus.Activate(); // "Proceed onward?" Yes
                }
                parser.World.TryGetByServerId(PlayerId, out var me);
                walked |= me!.EventPose is { } pose && pose.Position.X < -370;
                openedStage |= parser.World.EventZoneId == 541;
            }
            Assert.False(controller.IsActive);
            Assert.True(walked);
            Assert.True(openedStage);
            Assert.Null(self.EventPose);
            Assert.False(parser.LocalPlayer.TryTakePositionCorrection(out _, out _));
        }

        /// <summary>
        /// Port Jeuno (246) event 324, the Abyssea intro (#459 round 5): the director places the player at (-56.4, 0, 0.2)
        /// (0xBA) and walks it about. Played away from there (<c>!cs 324</c> in the middle of the zone), retail leaves the
        /// player where it stood; #338's keep-the-placement rule left it at the cutscene's spot. Played next to that spot,
        /// the scene's last walk is kept as for the customs doors.
        /// </summary>
        [Theory]
        [InlineData(-10f, 40f, false)]
        [InlineData(-58f, 2f, true)]
        public void PortJeunoAbysseaIntro_KeepsThePlayerOnlyWhenStagedWhereItStood(float x, float z, bool kept)
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            var query = new Gordian.Core.Resources.Ui.UiMenuDefinition
            {
                Name = Gordian.Engine.Ui.StockUiMenuController.QueryMenu,
                Frame = new Gordian.Core.Resources.Ui.UiMenuFrame { X = 16, Y = 208, Width = 366, Height = 88, Anchor = Gordian.Core.Resources.Ui.UiAnchor.BottomLeft },
                Buttons = new List<Gordian.Core.Resources.Ui.UiMenuButton>
                {
                    new() { ButtonId = 1, X = 28, Y = 28, Width = 132, Height = 16, NavUp = 1, NavDown = 2, NavLeft = 1, NavRight = 1 },
                    new() { ButtonId = 2, X = 28, Y = 48, Width = 132, Height = 16, NavUp = 1, NavDown = 2, NavLeft = 2, NavRight = 2 },
                },
            };
            var menus = new Gordian.Engine.Ui.StockUiMenuController { Library = Gordian.Core.Resources.Ui.UiResourceLibrary.FromDefinitions(new[] { query }) };
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(), menus, () => "Cybin");
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 246);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            parser.LocalPlayer.ServerId = PlayerId;
            var self = new Gordian.Core.World.PlayerEntity(PlayerId, 0x400) { Position = new System.Numerics.Vector3(x, 0f, z), IsSpawned = true };
            parser.World.UpsertEntity(self);
            var script = ZoneEventScript.Parse(rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(246))!)!;
            foreach (var block in script.Blocks)
            {
                if (block.ActorId is EventBlock.ZoneActor or EventBlock.PlayerActor || block.ActorId >= 0x7F000000) continue;
                if (block.IndexOf(324) < 0 && block.IndexOf(EventBlock.AnyEventId) < 0) continue;
                parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(block.ActorId, (ushort)(block.ActorId & 0x3FF), Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            }
            parser.Progression.StartEvent(PlayerId, 0x400, 246, 324, 0);
            bool staged = false;
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                staged |= self.EventPose is { } pose && MathF.Abs(pose.Position.X + 56.4f) < 0.1f;
                if (menus.Top is { IsQuery: true } top)
                {
                    while (top.SelectedButtonId != 1) menus.Move(Gordian.Engine.Input.InputAction.MenuUp);
                    menus.Activate();
                }
            }
            Assert.False(controller.IsActive);
            Assert.True(staged);
            Assert.Null(self.EventPose);
            Assert.Equal(kept, parser.LocalPlayer.TryTakePositionCorrection(out _, out _));
        }

        /// <summary>
        /// Lower Delkfutt's Tower (184) event 37, Bahamut over the sea (#459 round 3): the scene opens stage zone 542 and
        /// never places the player there. Retail shows no player (Zone184_CS36-39.mp4), and file 51252's <c>main</c>, played
        /// on the player, anchors its effects at the stage's origin; the player is shown again back in zone 184.
        /// </summary>
        [Fact]
        public void LowerDelkfuttBahamut_HidesThePlayerAndAnchorsAtTheStageOrigin()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(), new Gordian.Engine.Ui.StockUiMenuController(), () => "Cybin");
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 184);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            parser.LocalPlayer.ServerId = PlayerId;
            var self = new Gordian.Core.World.PlayerEntity(PlayerId, 0x400) { Position = new System.Numerics.Vector3(340f, 0f, 20f), IsSpawned = true };
            parser.World.UpsertEntity(self);
            var script = ZoneEventScript.Parse(rm.LoadDatBytesByFileId(ZoneEventScript.GetFileId(184))!)!;
            foreach (var block in script.Blocks)
            {
                if (block.ActorId is EventBlock.ZoneActor or EventBlock.PlayerActor || block.ActorId >= 0x7F000000) continue;
                if (block.IndexOf(37) < 0 && block.IndexOf(EventBlock.AnyEventId) < 0) continue;
                parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(block.ActorId, (ushort)(block.ActorId & 0x3FF), Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            }
            parser.Progression.StartEvent(PlayerId, 0x400, 184, 37, 0);
            bool hiddenOnStage = false, shownOnStage = false;
            var effects = new List<SceneEffectEvent>();
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                if (parser.World.EventZoneId == 542)
                {
                    hiddenOnStage |= self.IsEventHidden;
                    shownOnStage |= !self.IsEventHidden;
                }
            }
            controller.Presentation.CopySceneEffects(0, effects);
            Assert.False(controller.IsActive);
            Assert.True(hiddenOnStage);
            Assert.False(shownOnStage);
            Assert.False(self.IsEventHidden);
            var main = Assert.Single(effects, e => e.FileId == 51252 && e.Routine == "main");
            Assert.Equal(System.Numerics.Vector3.Zero, main.Origin);
        }

        /// <summary>
        /// Windurst Waters' event 976 opens 288 for its bedroom scene (#233): a room number (0x120, file 388), not the zone
        /// of that id (Escha - Zi'Tah). Stage zones and ordinary zone ids pass through.
        /// </summary>
        [Fact]
        public void EventZoneKey_ReadsRoomNumbersAsRooms()
        {
            int key = EventDialogController.EventZoneKey(288);
            Assert.True(Gordian.Core.World.MogHouseRooms.TryGetRoomOfKey(key, out int room));
            Assert.Equal(288, room);
            Assert.Equal(388, Gordian.Core.Resources.ZoneDataLoader.GetZoneModelFileId(key));
            Assert.Equal(540, EventDialogController.EventZoneKey(540));
            // The rooms from 0x200 are also stage zone ids and stay zones for events (#509).
            Assert.Equal(615, EventDialogController.EventZoneKey(615));
            Assert.Equal(745, EventDialogController.EventZoneKey(745));
            Assert.Equal(192, EventDialogController.EventZoneKey(192));
        }

        /// <summary>
        /// Lower Delkfutt's Tower (184) event 38 (#614): the scene runs <c>34 184</c> in zone 184 itself. No stage zone opens,
        /// but the actors are remade, and retail draws no NPC plate (Zone184_CS36-39.mp4), so the world marks them remade
        /// until the event ends.
        /// </summary>
        [Fact]
        public void LowerDelkfuttEvent38_RemakesItsActorsInItsOwnZone()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(), new Gordian.Engine.Ui.StockUiMenuController(), () => "Cybin",
                requestEntity: index => ServeNpc(parser, 184, index));
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 184);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            parser.LocalPlayer.ServerId = PlayerId;
            parser.World.UpsertEntity(new Gordian.Core.World.PlayerEntity(PlayerId, 0x400) { Position = new System.Numerics.Vector3(450f, 0f, 130f), IsSpawned = true });
            parser.Progression.StartEvent(PlayerId, 0x400, 184, 38, 0);
            bool remade = false, stageZone = false;
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                remade |= parser.World.EventActorsRemade;
                stageZone |= parser.World.EventZoneId != 0;
            }
            Assert.False(controller.IsActive);
            Assert.True(remade);
            Assert.False(stageZone);
            Assert.False(parser.World.EventActorsRemade);
        }

        /// <summary>
        /// Name plates (#191): Port Jeuno 324 hides the name of every NPC it places (each runs <c>92 01</c> on itself)
        /// and of Joachim (the director's <c>92 01</c>), never the player's, as the maintainer's retail recording shows
        /// only the player's plate; the Southern San d'Oria intro, whose retail recording shows every plate, hides none.
        /// </summary>
        [Fact]
        public void PortJeunoAbysseaIntro_HidesEveryNameButThePlayers()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 246, 324);
            var hidden = run.Host.HidesName.Where(h => h.Hide).Select(h => h.Id).ToHashSet();
            Assert.Contains(0x010F6093u, hidden);
            Assert.DoesNotContain(PlayerId, hidden);
            Assert.All(run.Scene.Actors.Where(a => a.CarriesEvent && a.EntityServerId is not PlayerId and not 0x010F6090 and not 0x010F608E and not 0x010F608F and not 0x010F6093),
                a => Assert.Contains(a.EntityServerId, hidden));
            Assert.DoesNotContain(run.Host.HidesName, h => !h.Hide);

            Assert.Empty(RunScene(rm, 230, 503).Host.HidesName);
        }

        private int RequestOps(Run run, uint actor) =>
            new byte[] { 0x27, 0x28, 0x29, 0x2A }.Sum(o => run.Opcodes[actor].GetValueOrDefault(o));

        /// <summary>
        /// Bastok Mines (234), event 1: the player's block holds 8 bytes; the scene is NPC 0x010EA001's 1,837-byte part.
        /// Running only the player's part (before #85) ended the event at once.
        /// </summary>
        [Fact]
        public void BastokMinesIntro_RunsTheNpcScene()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 234, 1);
            Assert.True(run.Scene.Actors.Count > 20);
            // The director narrates (no speaker) and has Deidogg (0x010EA003) and Gumbah (0x010EA004) speak through requests.
            Assert.True(RequestOps(run, 0x010EA001) > 0);
            Assert.Contains(run.Host.Printed, p => p.Message == 10480 && p.Speaker == EventSpeaker.None);
            Assert.Contains(run.Host.Printed, p => p.Id == 0x010EA003);
            Assert.Contains(run.Host.Printed, p => p.Id == 0x010EA004);
            Assert.True(run.Scene.IsEnded); // by 0x21
            Assert.True(run.Ticks > 60); // the scene's waits take time
        }

        /// <summary>
        /// The intro map tutorial (#168): the Southern San d'Oria intro (230, event 503) opens the zone's map on its map 0
        /// (0xC8), marks the guide Ailevia at (-10.264, -0.363) (0x8B), says its line and closes the map (0x8A).
        /// </summary>
        [Fact]
        public void SouthernSandoriaIntro_ShowsTheGuideOnTheMap()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 230, 503);
            var calls = run.Host.MapCalls;
            int open = calls.IndexOf("open 230 0");
            Assert.True(open >= 0, string.Join(" | ", calls));
            Assert.Equal("mark 230 0 -10.264 -0.363 Ailevia", calls[open + 1]);
            Assert.Equal("close", calls[open + 2]);
        }

        /// <summary>
        /// A start waiting for missing NPCs asks the server (C2S 0x016) for the first one missing in block order only, again
        /// every 2 s while it is still missing, and for the next only once it came; it never gives up or starts without one,
        /// and holds the character meanwhile (#986: retail's InitEvent2 stops at the first missing entity; #1037: retail
        /// asked for a withheld NPC 156 times over 5.4 min and started only after it and the rest came). Synthetic script, no
        /// game data needed.
        /// </summary>
        [Fact]
        public void MissingNpcs_AreRequestedOneAtATimeInBlockOrder_EveryTwoSeconds_AndTheStartWaitsForAll()
        {
            // Blocks carrying event 155 in this order: the talker (in the zone, waits 30 frames), then 0x...04, 0x...02,
            // 0x...03, none in the zone.
            const uint Talker = 0x010E6001, Fourth = 0x010E6004, Second = 0x010E6002, Third = 0x010E6003;
            var (controller, parser, requested) = WaitingFourNpcEvent(Talker, Fourth, Second, Third);
            void Arrive(uint id) => parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(id, (ushort)(id & 0x3FF), Gordian.Core.World.EntityType.Npc));

            parser.Progression.StartEvent(Talker, 1, 0, 155, 0);
            controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.True(parser.LocalPlayer.IsMovementLocked); // held while the start waits
            Assert.Equal(new ushort[] { 4 }, requested); // the first missing in block order, not the lowest index

            // Asked again, and only it, while it is still the first missing: once per EntityRequestRepeatSeconds (2 s).
            Assert.Equal(2.0, EventDialogController.EntityRequestRepeatSeconds);
            for (int i = 0; i < 118; i++) controller.Tick(Frame);
            Assert.Equal(new ushort[] { 4 }, requested);
            for (int i = 0; i < 4; i++) controller.Tick(Frame);
            Assert.Equal(new ushort[] { 4, 4 }, requested);

            // It arrives: the next one missing is asked for on the next frame.
            Arrive(Fourth);
            controller.Tick(Frame);
            Assert.Equal(new ushort[] { 4, 4, 2 }, requested);

            // 2 never comes for 5 minutes: asked for every 2 s, never 3, and the event never starts.
            for (int i = 0; i < 5 * 60 * 60; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            Assert.True(parser.LocalPlayer.IsMovementLocked);
            Assert.All(requested.Skip(2), index => Assert.Equal(2, index));
            Assert.InRange(requested.Count(i => i == 2), 148, 152); // one every 120 frames

            // 2 comes: 3 is asked for on the next frame, and the event starts on the frame it comes.
            int before = requested.Count;
            Arrive(Second);
            controller.Tick(Frame);
            Assert.Equal(new ushort[] { 3 }, requested.Skip(before));
            Assert.False(controller.IsActive);
            Arrive(Third);
            controller.Tick(Frame);
            Assert.True(controller.IsActive);
            Assert.Equal(before + 1, requested.Count);
        }

        /// <summary>
        /// A missing NPC at a target index above 0x3FF is asked for by its full 12-bit index, as LandSandBoat numbers them
        /// (server id 0x01000000 | zone &lt;&lt; 12 | index), and the start runs once it comes.
        /// </summary>
        [Fact]
        public void MissingNpc_AtAnIndexAbove0x3FF_IsRequestedByItsFullIndex()
        {
            const uint Talker = 0x010E6001, High = 0x010E6412, Second = 0x010E6002, Third = 0x010E6003;
            var (controller, parser, requested) = WaitingFourNpcEvent(Talker, High, Second, Third);
            parser.Progression.StartEvent(Talker, 1, 0, 155, 0);
            controller.Tick(Frame);
            Assert.Equal(new ushort[] { 0x412 }, requested);

            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(High, 0x412, Gordian.Core.World.EntityType.Npc));
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(Second, 2, Gordian.Core.World.EntityType.Npc));
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(Third, 3, Gordian.Core.World.EntityType.Npc));
            controller.Tick(Frame);
            Assert.True(controller.IsActive);
        }

        /// <summary>
        /// A zone change or the server's cancel ends a start that waits for its NPCs and lets the character move again
        /// (#1037: with no limit on the wait, these are its only ends besides the NPCs coming).
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void WaitingStart_EndedByZoneChangeOrCancel_ReleasesTheCharacter(bool zoneChange)
        {
            const uint Talker = 0x010E6001, Fourth = 0x010E6004, Second = 0x010E6002, Third = 0x010E6003;
            var (controller, parser, requested) = WaitingFourNpcEvent(Talker, Fourth, Second, Third);
            parser.Progression.StartEvent(Talker, 1, 0, 155, 0);
            controller.Tick(Frame);
            Assert.True(parser.LocalPlayer.IsMovementLocked);

            if (zoneChange) parser.World.CurrentZoneId = 231;
            else parser.Progression.CancelEventByServer();
            controller.Tick(Frame);
            Assert.False(parser.LocalPlayer.IsMovementLocked);
            int asked = requested.Count;
            for (int i = 0; i < 300; i++) controller.Tick(Frame);
            Assert.Equal(asked, requested.Count); // no more requests
            Assert.False(controller.IsActive);
        }

        /// <summary>
        /// A running event that ends while the next start waits for its NPCs leaves the character held, and the next event
        /// active, until that start runs (#1037). Synthetic script: the talker carries events 155 and 156, an NPC not in the zone carries 156.
        /// </summary>
        [Fact]
        public void RunningEventEnds_WhileTheNextStartWaits_TheCharacterStaysHeld()
        {
            const uint Talker = 0x010E6001, Missing = 0x010E6004;
            var script = Gordian.Tests.Shared.EventDatBuilder.Build(
                (Talker, new ushort[] { 155, 156 }, new ushort[] { 0, 0 }, new uint[] { 30 }, new byte[] { 0x1C, 0x00, 0x80, 0x00 }),
                (Missing, new ushort[] { 156 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0x00 }));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden", requestEntity: _ => { });
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(Talker, 1, Gordian.Core.World.EntityType.Npc));

            parser.Progression.StartEvent(Talker, 1, 0, 155, 0);
            controller.Tick(Frame);
            Assert.True(controller.IsActive);
            parser.Progression.StartEvent(Talker, 1, 0, 156, 0);
            controller.Tick(Frame);
            for (int i = 0; i < 120 && controller.IsActive; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive); // 155 ended, 156 still waits
            Assert.True(parser.LocalPlayer.IsMovementLocked);
            Assert.Equal((ushort)156, parser.Progression.ActiveEvent?.EventPara); // 155's end left 156 to the server's cancel

            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(Missing, 4, Gordian.Core.World.EntityType.Npc));
            controller.Tick(Frame);
            Assert.True(controller.IsActive);
        }

        /// <summary>
        /// Answers a C2S 0x016 as the server does: the zone's NPC at that target index arrives, hidden as LandSandBoat
        /// sends cutscene NPCs (server id 0x01000000 | zone &lt;&lt; 12 | index).
        /// </summary>
        private static void ServeNpc(Gordian.Core.Network.PacketParser parser, ushort zone, ushort index) =>
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(0x01000000u | ((uint)zone << 12) | index, index,
                Gordian.Core.World.EntityType.Npc) { IsHidden = true });

        /// <summary>
        /// A controller attached to a session whose zone script has event 155 carried by <paramref name="talker"/> (in the
        /// zone) and three NPCs not in the zone, in the order given; the list collects the C2S 0x016 requests.
        /// </summary>
        private static (EventDialogController Controller, Gordian.Core.Network.PacketParser Parser, List<ushort> Requested) WaitingFourNpcEvent(
            uint talker, uint first, uint second, uint third)
        {
            var script = Gordian.Tests.Shared.EventDatBuilder.Build(
                (talker, new ushort[] { 155 }, new ushort[] { 0 }, new uint[] { 30 }, new byte[] { 0x1C, 0x00, 0x80, 0x00 }),
                (first, new ushort[] { 155 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0x00 }),
                (second, new ushort[] { 155 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0x00 }),
                (third, new ushort[] { 155 }, new ushort[] { 0 }, Array.Empty<uint>(), new byte[] { 0x00 }));
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(id => id == ZoneEventScript.GetFileId(0) ? script : null);
            var requested = new List<ushort>();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Akaden", requestEntity: requested.Add);
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(talker, (ushort)(talker & 0x3FF), Gordian.Core.World.EntityType.Npc));
            return (controller, parser, requested);
        }

        /// <summary>
        /// The Southern San d'Oria intro (230, event 503) as the maintainer's retail recording showed it (2026-09-30): it
        /// comes with the zone, its NPCs arrive seconds later (the start waits for every one whose block carries it, #1037,
        /// and each takes part with the place its script gave it), the narration shows on the screen in the event message
        /// mode (0x67) instead of the log and closes by itself after its 0x7F 0x34 time (9 s).
        /// </summary>
        [Fact]
        public void SouthernSandoriaIntro_FromLogin_WaitsForItsNpcs_AndShowsTheNarrationOnScreen()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            var chat = new Gordian.Engine.Ui.StockUiChat();
            const uint Ceraule = 0x010E6001, Knight = 0x010E6068, TempleKnight = 0x010E60D7;
            // The server answers each C2S 0x016 with the NPC, hidden as LandSandBoat sends cutscene NPCs, once it is up.
            bool serving = false;
            var requested = new List<ushort>();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, chat,
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Cybin", requestEntity: index =>
                {
                    requested.Add(index);
                    if (serving) ServeNpc(parser, 230, index);
                });
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 230);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(96, 2), 503);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(98, 2), 0x83);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);

            // Nothing for 5 s: the zone-in start keeps waiting.
            for (int i = 0; i < 300; i++) controller.Tick(Frame);
            Assert.False(controller.IsActive);
            // Ceraule arrives (hidden by the server, as LandSandBoat sends cutscene NPCs), then the server answers the rest.
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(Ceraule, 1, Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            // A cutscene-only knight of the 1:50 scene: placed at the start, out of sight until the script shows it.
            parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(TempleKnight, 0xD7, Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            serving = true;
            for (int i = 0; i < 6000 && !controller.IsActive; i++) controller.Tick(Frame);
            Assert.True(controller.IsActive);

            // The knight's block carries the event, so the start waited for it (#1037); it takes part in the event and
            // takes the place its script gave it.
            Assert.Contains((ushort)(Knight & 0xFFF), requested);
            Assert.True(parser.World.TryGetByServerId(Knight, out _));
            bool narrationShown = false, knightJoined = false, ceraulePosed = false;
            int narrationTicks = 0, logLinesInMode = 0, maxNarrationRun = 0, run = 0, narrationPages = 0, pagesBeforeKnight = -1;
            bool wasShowing = false;
            for (int i = 0; i < 200_000 && controller.IsActive; i++)
            {
                int before = chat.Log.Count(0);
                controller.Tick(Frame);
                parser.Progression.AcknowledgeEventUpdate();
                if (controller.IsCutsceneHud) logLinesInMode += chat.Log.Count(0) - before;
                var text = controller.EventText;
                if (text != null && !wasShowing) narrationPages++;
                wasShowing = text != null;
                parser.World.TryGetByServerId(TempleKnight, out var temple);
                if (temple!.IsDrawn && pagesBeforeKnight < 0) pagesBeforeKnight = narrationPages;
                if (text != null)
                {
                    narrationShown = true;
                    narrationTicks++;
                    run++;
                    maxNarrationRun = Math.Max(maxNarrationRun, run);
                    Assert.Equal((80, 340), (text.X, text.Y)); // the lines' own 0x02 position
                    Assert.DoesNotContain(text.Lines, l => l.Contains('<'));
                }
                else
                {
                    run = 0;
                    // Lines outside the narration (after 0x68) wait for Confirm, as in retail.
                    if (!controller.IsCutsceneHud) controller.Confirm();
                }
                parser.World.TryGetByServerId(Knight, out var knight);
                knightJoined |= knight!.IsInEvent && knight.EventPose != null && knight.IsDrawn;
                parser.World.TryGetByServerId(Ceraule, out var ceraule);
                ceraulePosed |= ceraule!.EventPose != null;
            }
            Assert.False(controller.IsActive);
            Assert.True(narrationShown);
            Assert.Equal(0, logLinesInMode);
            Assert.InRange(maxNarrationRun, 9 * 60 - 3, 9 * 60 + 3); // 0x7F 0x34 09
            Assert.True(knightJoined);
            Assert.True(pagesBeforeKnight >= 7, $"the 1:50 knight showed after {pagesBeforeKnight} narration pages"); // after all of them
            Assert.True(ceraulePosed);
            Assert.True(chat.Log.Count(0) > 5); // the talk after 0x68 goes to the log
        }

        /// <summary>Windurst Woods (241), event 367: the player's block has a bare end; NPC 0x010F100B's ~2 KB part is the scene.</summary>
        [Fact]
        public void WindurstWoodsIntro_RunsTheNpcScene()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 241, 367);
            // The director has Nanaa Mihgo (0x010F100F) and the Star Onion Brigade (0x010F100C, 0x010F100D) speak.
            Assert.True(RequestOps(run, 0x010F100B) > 0);
            Assert.Contains(run.Host.Printed, p => p.Id == 0x010F100F);
            Assert.Contains(run.Host.Printed, p => p.Id == 0x010F100C);
            Assert.Contains(run.Host.Printed, p => p.Id == 0x010F100D);
            Assert.True(run.Scene.IsEnded);
        }

        /// <summary>Bastok Markets (235), event 0: a 12-byte player part, the rest in NPC 0x010EB001's block.</summary>
        [Fact]
        public void BastokMarketsIntro_RunsTheNpcScene()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 235, 0);
            Assert.True(run.Opcodes[0x010EB001].Values.Sum() > 50);
        }

        /// <summary>Port Bastok (236), event 1: the scene is the player's block; it directs NPCs through companion requests.</summary>
        [Fact]
        public void PortBastokIntro_DirectsNpcsThroughRequests()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 236, 1);
            Assert.True(RequestOps(run, PlayerId) > 0);
            Assert.NotEmpty(run.Host.Printed);
        }

        /// <summary>
        /// Every new-character intro (#86; zone and event from LandSandBoat's New_Character_Cutscenes.lua) runs to its
        /// end on all its entities, with its lines printed. Writes the opcodes still stepped over, by use count.
        /// </summary>
        [Theory]
        [InlineData(236, 1)]   // Port Bastok
        [InlineData(234, 1)]   // Bastok Mines
        [InlineData(235, 0)]   // Bastok Markets (then event 7)
        [InlineData(235, 7)]
        [InlineData(231, 535)] // Northern San d'Oria
        [InlineData(230, 503)] // Southern San d'Oria
        [InlineData(232, 500)] // Port San d'Oria
        [InlineData(238, 531)] // Windurst Waters
        [InlineData(241, 367)] // Windurst Woods
        [InlineData(240, 305)] // Port Windurst
        public void NewCharacterIntro_RunsToItsEnd(int zoneId, int eventId)
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, zoneId, (ushort)eventId);
            Assert.True(run.Scene.IsFinished);
            Assert.NotEmpty(run.Host.Printed);
            var skipped = run.Host.Skipped.GroupBy(o => o).OrderByDescending(g => g.Count()).Select(g => $"{g.Key:X2}x{g.Count()}");
            _output.WriteLine($"skipped opcodes: {string.Join(" ", skipped)}");
        }

        /// <summary>
        /// Southern San d'Oria (230), event 663 (Femitte's goldsmithing task): Femitte calls "Rouva?" and her attendant
        /// Rouva (0x010E60C4) answers, each line from the speaker's own block, run by companion requests from the player's block, which directs the scene.
        /// Before #85 only Femitte's block ran, so Rouva stayed silent.
        /// </summary>
        [Fact]
        public void TwoNpcTalk_SecondNpcAnswersThroughARequest()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 230, 663);
            Assert.Equal(new uint[] { PlayerId, 0x010E60C3, 0x010E60C4 }, run.Scene.Actors.Select(a => a.EntityServerId).OrderBy(i => i).ToArray());
            Assert.True(RequestOps(run, PlayerId) > 0); // the player's block directs: it has both NPCs speak
            int call = run.Host.Printed.FindIndex(p => p.Message == 8886 && p.Id == 0x010E60C3); // "Rouva?"
            int answer = run.Host.Printed.FindIndex(p => p.Message == 8887 && p.Id == 0x010E60C4); // "Right away, my lady."
            Assert.True(call >= 0 && answer == call + 1);
            Assert.True(run.Scene.IsEnded);
        }

        /// <summary>
        /// Port Jeuno 324's music (#167, in-game round 2): the zone track 110, then its own track 51, faded to 0 over 120,
        /// then the zone track 110 again mid-scene (retail: when the player wakes and talks to Joachim), and once more at
        /// the end. The event layer must give the zone music back at that mid-scene write, not at the event end.
        /// </summary>
        /// <summary>
        /// Lufaise Meadows 117 (#167, in-game round 3): the scene mutes every sound category, master included (0x69 mask
        /// 0x1F), plays track 900 and unmutes only at its end. The master is the sound elements' master, not the music, so
        /// the music must stay audible.
        /// </summary>
        [Fact]
        public void LufaiseMeadows117_MutesEffectsForTheSceneAndPlaysItsMusic()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 24, 117);
            var sound = run.Host.Sound;
            _output.WriteLine(string.Join(", ", sound));
            int mute = sound.IndexOf("sound 31=0/0");
            int music = sound.IndexOf("slot 0=900");
            int unmute = sound.IndexOf("sound 31=1/0");
            Assert.True(mute >= 0 && music > mute && unmute > music, string.Join(", ", sound));
        }

        [Fact]
        public void PortJeuno324_SetsItsOwnMusicThenGivesTheZoneMusicBack()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var run = RunScene(rm, 246, 324);
            _output.WriteLine(string.Join(", ", run.Host.Sound));
            int own = run.Host.Sound.IndexOf("slot 0=51");
            int fade = run.Host.Sound.IndexOf("music 0/120");
            int back = run.Host.Sound.FindIndex(own + 1, s => s == "slot 0=110");
            Assert.True(own >= 0 && fade > own && back > fade, string.Join(", ", run.Host.Sound));
        }

        /// <summary>
        /// The session path of the Windurst Woods intro (#86): S2C 0x00A with event 367 and LandSandBoat's flags
        /// RESET_CAMERA | NO_PCS | NO_NPCS | OPENING_MODE. Entities outside the event are hidden, the scripts hide the
        /// four NPCs their blocks flag (0x22 01) and walk others (0x1F), and everything is given back when the event ends.
        /// </summary>
        [Fact]
        public void WindurstWoodsIntro_FromLogin_StagesActorsAndRestoresThem()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            const uint OtherPc = 0x00054321, Bystander = 0x010F1050, Hidden = 0x010F1081, Nanaa = 0x010F100F, Director = 0x010F100B;
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Cybin", requestEntity: index => ServeNpc(parser, 241, index));
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 241);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(96, 2), 367);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(98, 2),
                (ushort)(CutsceneFlags.ResetCamera | CutsceneFlags.NoPcs | CutsceneFlags.NoNpcs | CutsceneFlags.OpeningMode));
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            foreach (var (id, type) in new[] { (OtherPc, Gordian.Core.World.EntityType.Player), (Bystander, Gordian.Core.World.EntityType.Npc),
                (Hidden, Gordian.Core.World.EntityType.Npc), (Nanaa, Gordian.Core.World.EntityType.Npc), (Director, Gordian.Core.World.EntityType.Npc) })
            {
                parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(id, (ushort)(id & 0x3FF), type) { Position = new System.Numerics.Vector3(10, 0, 10) });
            }

            bool bystanderHidden = false, pcHidden = false, flaggedHidden = false, nanaaPosed = false, nanaaWalked = false, cutsceneHud = false, clockLocked = false;
            bool wallsShown = false, backHome = false;
            int loadTicks = 0, eventTicks = 0, wallsTicks = 0;
            parser.World.UpdateWeather(1);
            parser.World.DisplayedZoneId = 241; // a viewport draws the session's zone
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                // The viewport takes half a second to load a zone the event opens (0x34 / 0x35, #175).
                if (parser.World.DisplayedZoneId != parser.World.SceneZoneId && ++loadTicks >= 30)
                {
                    parser.World.DisplayedZoneId = parser.World.SceneZoneId;
                    loadTicks = 0;
                }
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                if (!controller.IsActive) continue;
                parser.World.TryGetByServerId(Bystander, out var bystander);
                parser.World.TryGetByServerId(OtherPc, out var pc);
                parser.World.TryGetByServerId(Hidden, out var hidden);
                parser.World.TryGetByServerId(Nanaa, out var nanaa);
                bystanderHidden |= bystander!.IsEventHidden;
                pcHidden |= pc!.IsEventHidden;
                flaggedHidden |= hidden!.IsEventHidden;
                nanaaPosed |= nanaa!.EventPose != null;
                nanaaWalked |= nanaa.EventPose is { Speed: > 0 };
                cutsceneHud |= controller.IsCutsceneHud;
                clockLocked |= parser.World.IsTimeOfDayLocked;
                eventTicks++;
                if (parser.World.EventZoneId == 239) wallsTicks++;
                wallsShown |= parser.World.EventZoneId == 239;
                backHome |= wallsShown && parser.World.EventZoneId == 0;
            }
            Assert.False(controller.IsActive);
            Assert.True(bystanderHidden);
            Assert.True(pcHidden);
            Assert.True(flaggedHidden);
            Assert.True(nanaaPosed);
            Assert.True(nanaaWalked);
            Assert.True(cutsceneHud); // 0x67
            Assert.True(clockLocked); // 0x77
            Assert.False(controller.IsCutsceneHud);
            Assert.False(parser.World.IsTimeOfDayLocked);
            Assert.Equal(1, parser.World.WeatherNumber); // the zone's weather is back
            Assert.True(wallsShown); // 0x34: Windurst Walls for the opening scene
            Assert.True(backHome); // 0x35: Windurst Woods again
            Assert.InRange(wallsTicks, 60 * 60, 100 * 60); // seven narration lines that close themselves (0x7F 0x34)
            Assert.Equal(0, parser.World.EventZoneId);
            foreach (var entity in parser.World.GetAllEntities())
            {
                Assert.False(entity.IsEventHidden);
                Assert.Null(entity.EventPose);
                Assert.Null(entity.EventLook);
            }
        }

        /// <summary>
        /// The cutscene-only NPCs of an intro: LandSandBoat keeps them at status Disappear, so their updates carry the
        /// HideFlag. They are drawn while they take part in the event and hidden again once it ends (the maintainer's
        /// in-game test of #85, 2026-09-30: they stayed visible after the Windurst Woods intro). An NPC outside the event
        /// stays hidden throughout.
        /// </summary>
        [Fact]
        public void WindurstWoodsIntro_CutsceneNpcsAreDrawnOnlyDuringTheEvent()
        {
            var rm = OpenGame();
            if (rm == null) return;
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            var controller = new EventDialogController(rm.LoadDatBytesByFileId);
            const uint Nanaa = 0x010F100F, Outsider = 0x010F1050;
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new Gordian.Engine.Ui.StockUiChat(),
                new Gordian.Engine.Ui.StockUiMenuController(), () => "Cybin", requestEntity: index => ServeNpc(parser, 241, index));
            byte[] login = new byte[144];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(login.AsSpan(0, 4), PlayerId);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(4, 2), 0x0400);
            foreach (int at in new[] { 44, 60, 94 }) System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(at, 2), 241);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(login.AsSpan(96, 2), 367);
            parser.Dispatcher.Dispatch(new Gordian.Core.Network.Packets.PacketHeader(0x00A, 1, (ushort)login.Length), login);
            foreach (uint id in new[] { Nanaa, Outsider })
            {
                parser.World.UpsertEntity(new Gordian.Core.World.WorldEntity(id, (ushort)(id & 0x3FF), Gordian.Core.World.EntityType.Npc) { IsHidden = true });
            }
            parser.World.TryGetByServerId(Nanaa, out var nanaa);
            parser.World.TryGetByServerId(Outsider, out var outsider);
            Assert.False(nanaa!.IsDrawn);

            bool drawnDuring = false, outsiderDrawn = false;
            for (int i = 0; i < 200_000 && (i < 600 || controller.IsActive); i++)
            {
                controller.Tick(Frame);
                controller.Confirm();
                parser.Progression.AcknowledgeEventUpdate();
                if (!controller.IsActive) continue;
                drawnDuring |= nanaa.IsDrawn;
                outsiderDrawn |= outsider!.IsDrawn;
            }
            Assert.False(controller.IsActive);
            Assert.True(drawnDuring);
            Assert.False(outsiderDrawn);
            Assert.False(nanaa.IsDrawn); // the server still hides her: gone once the event ends
            Assert.False(nanaa.IsInEvent);
        }
    }
}

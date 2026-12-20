// tests/Gordian.Engine.Tests/Events/EventVmTests.cs
using System;
using System.Collections.Generic;
using Gordian.Engine.Events;
using Gordian.Engine.Ui;
using Gordian.Core.Resources.Events;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Events
{
    /// <summary>A scripted host that records what the VM asked for.</summary>
    internal sealed class RecordingHost : IEventVmHost
    {
        public List<(int Message, EventSpeaker Speaker, uint Id)> Printed { get; } = new();
        public List<(int Message, int Default, uint Hidden)> Queries { get; } = new();
        public List<uint> Updates { get; } = new();
        public List<(uint Parameter, float X, float Y, float Z)> PositionUpdates { get; } = new();
        public List<bool> Locks { get; } = new();
        public List<byte> Skipped { get; } = new();
        public HashSet<int> PromptMessages { get; } = new();
        /// <summary>Every message waits for Confirm (retail lines ending in the prompt code).</summary>
        public bool PromptAll { get; set; }
        public Dictionary<int, int> EntityValues { get; } = new();
        public int QueryResult { get; set; }
        public bool ReceivePending { get; set; }
        public int GameTime { get; set; } = 1234;

        /// <summary>The party by event VM slot (1-17), and whether each member's Mog House is open (opcode 0xC2).</summary>
        public Dictionary<int, (uint Id, bool MogHouseOpen)> Party { get; } = new();

        public bool TryGetPartyMember(int party, int slot, out uint serverId, out ushort index)
        {
            index = 0;
            bool found = Party.TryGetValue(party * 6 + slot, out var member);
            serverId = found ? member.Id : 0;
            return found;
        }

        public bool IsPartyMemberMogHouseOpen(uint serverId)
        {
            foreach (var member in Party.Values)
            {
                if (member.Id == serverId) return member.MogHouseOpen;
            }
            return false;
        }

        public int Closed { get; private set; }

        /// <summary>The event's strings (S2C 0x033 / 0x05D) opcode 0xB4 sub 0x01 copies.</summary>
        public string[] EventStrings { get; set; } = Array.Empty<string>();
        public string? GetEventString(int index) => index >= 0 && index < EventStrings.Length ? EventStrings[index] : null;

        /// <summary>The digit counts the VM opened the number input window with (opcode 0x71).</summary>
        public List<int> NumberInputs { get; } = new();
        /// <summary>The number the window answers with (0 = cancelled).</summary>
        public int NumberAnswer { get; set; }
        public void OpenNumberInput(int maxDigits) => NumberInputs.Add(maxDigits);
        public bool NumberInputPending => false;
        public int NumberInputResult => NumberAnswer;

        /// <summary>The password window (opcode 0x71 subs 0x00-0x02): the lengths it opened with, the texts sent, and its two waits.</summary>
        public List<int> PasswordInputs { get; } = new();
        public int PasswordsSent { get; private set; }
        public Action? PasswordSent { get; set; }

        /// <summary>The scene's work zone, where a test puts the server's answer (S2C 0x05C).</summary>
        public EventWorkZone? WorkZone { get; set; }
        public bool PasswordInputPending { get; set; }
        public bool PasswordAnswerPending { get; set; }
        public void OpenPasswordInput(int maxLength) => PasswordInputs.Add(maxLength);
        public void SendPassword()
        {
            PasswordsSent++;
            PasswordSent?.Invoke();
        }

        /// <summary>How long a prompt message stays open in these tests (long enough that only Confirm closes it).</summary>
        public double PromptSeconds { get; set; } = 60;

        public double PrintMessage(int messageId, EventSpeaker speaker, uint speakerServerId, ushort speakerIndex)
        {
            Printed.Add((messageId, speaker, speakerServerId));
            return PromptAll || PromptMessages.Contains(messageId) ? PromptSeconds : 0;
        }

        /// <summary>Answers for the next queries in order (1-based option numbers), taken as each one opens.</summary>
        public Queue<int> QueryAnswers { get; } = new();
        public void OpenQuery(int messageId, int defaultIndex, uint hiddenMask)
        {
            Queries.Add((messageId, defaultIndex, hiddenMask));
            if (QueryAnswers.Count > 0) QueryResult = QueryAnswers.Dequeue();
        }
        public void CloseQuery()
        {
            Closed++;
            QueryResult = 0;
        }
        public void SendEventUpdate(uint endParameter)
        {
            Updates.Add(endParameter);
            ReceivePending = true;
        }
        public void SendEventUpdateXzy(uint endParameter, float x, float y, float z, float heading)
        {
            PositionUpdates.Add((endParameter, x, y, z));
            ReceivePending = true;
        }
        public void SetControlLock(bool locked) => Locks.Add(locked);
        public bool EntityExists(uint serverId) => serverId == 0x010E6001 || Entities.ContainsKey(serverId);
        public int GetEntityValue(uint serverId, int key) => EntityValues.TryGetValue(key, out int v) ? v : 0;
        public void OnSkippedOpcode(byte opcode, int pc) => Skipped.Add(opcode);

        /// <summary>The event map calls (#168), in order: "open zone map", "mark map index x z name", "close", "query", "entry option sub first second v1 v2 v3".</summary>
        public List<string> MapCalls { get; } = new();
        public void OpenEventMap(int mapId, int mapNumber) => MapCalls.Add($"open {mapId} {mapNumber}");
        public void SetEventMapMarker(int mapId, int index, float x, float z, string name) =>
            MapCalls.Add(FormattableString.Invariant($"mark {mapId} {index} {x:F3} {z:F3} {name}"));
        public void CloseEventMap() => MapCalls.Add("close");
        public void OpenQueryMap() => MapCalls.Add("query");
        public void SetQueryMapEntry(int option, EventQueryMapEntry entry) =>
            MapCalls.Add($"entry {option} sub {entry.Sub} {entry.First} {entry.Second} {entry.Value1} {entry.Value2} {entry.Value3}");

        /// <summary>Recipe requests of opcode 0x8C (#405): mode, skill, level, Param0-Param4.</summary>
        public List<(ushort Mode, ushort Skill, ushort Level, ushort P0, ushort P1, ushort P2, ushort P3, ushort P4)> Recipes { get; } = new();
        /// <summary>Answers a recipe request at once (writes the work zone as S2C 0x031 would); null leaves it pending.</summary>
        public Action<(ushort Mode, ushort Skill, ushort Level, ushort P0, ushort P1, ushort P2, ushort P3, ushort P4)>? AnswerRecipe { get; set; }
        public bool RecipePending { get; set; }
        public bool SendRecipeRequest(ushort mode, ushort skill, ushort level, ushort param0, ushort param1, ushort param2, ushort param3, ushort param4)
        {
            var request = (mode, skill, level, param0, param1, param2, param3, param4);
            Recipes.Add(request);
            RecipePending = mode != 5;
            if (AnswerRecipe != null)
            {
                AnswerRecipe(request);
                RecipePending = false;
            }
            return true;
        }

        /// <summary>Music and sound volume calls (#167): "slot s=m", "music v/t", "sound mask=v/t".</summary>
        public List<string> Sound { get; } = new();
        public bool MusicReady { get; set; } = true;
        public void SetMusicSlot(int slot, int musicNum) => Sound.Add($"slot {slot}={musicNum}");
        public void SetMusicVolume(int volume, int time) => Sound.Add($"music {volume}/{time}");
        public void SetSoundVolume(int mask, float volume, int time) => Sound.Add($"sound {mask}={volume:0.###}/{time}");
        public bool IsMusicReady => MusicReady;

        /// <summary>Where the entities stand before the event (server id → position, heading, speed).</summary>
        public Dictionary<uint, (System.Numerics.Vector3 Position, float Heading, float Speed)> Entities { get; } = new();
        public List<(uint Id, System.Numerics.Vector3 Position, float Heading, float Speed)> Poses { get; } = new();
        public Dictionary<uint, bool> Hidden { get; } = new();

        public bool TryGetEntityPose(uint serverId, out System.Numerics.Vector3 position, out float heading, out float speed)
        {
            bool known = Entities.TryGetValue(serverId, out var e);
            (position, heading, speed) = e;
            return known;
        }

        public void SetEntityPose(uint serverId, System.Numerics.Vector3 position, float heading, float speed) =>
            Poses.Add((serverId, position, heading, speed));

        public void SetEntityHidden(uint serverId, bool hidden) => Hidden[serverId] = hidden;

        /// <summary>How many frames each scene routine (by name) runs; routines not listed are missing (0 frames).</summary>
        public Dictionary<string, int> RoutineFrames { get; } = new();
        public List<(int Id, int FileId, string Routine, uint Caster, uint Target)> SceneTasks { get; } = new();
        public List<int> StoppedTasks { get; } = new();
        public List<bool> CameraHolds { get; } = new();

        /// <summary>When set, how many frames a scene routine (file id, name) runs, instead of <see cref="RoutineFrames"/>.</summary>
        public Func<int, string, int>? RoutineSource { get; set; }

        /// <summary>When set, how many frames an entity motion (source, resource, name) plays, instead of <see cref="MotionFrames"/>.</summary>
        public Func<EventMotionSource, int, string, int>? MotionSource { get; set; }

        /// <summary>How many frames each entity motion (by routine name) plays.</summary>
        public Dictionary<string, int> MotionFrames { get; } = new();
        public List<(uint Id, EventMotionSource Source, int Resource, string Routine)> Motions { get; } = new();
        public List<(uint Id, string Routine)> StoppedMotions { get; } = new();

        public int StartSceneTask(int taskId, int fileId, string routine, uint casterServerId, uint targetServerId)
        {
            SceneTasks.Add((taskId, fileId, routine, casterServerId, targetServerId));
            if (RoutineSource != null) return RoutineSource(fileId, routine);
            return RoutineFrames.TryGetValue(routine, out int frames) ? frames : 0;
        }

        public void StopSceneTask(int taskId) => StoppedTasks.Add(taskId);

        public List<(int Animation, uint Caster, uint Target)> MagicTasks { get; } = new();
        public void StartMagicTask(int animation, uint casterServerId, uint targetServerId) => MagicTasks.Add((animation, casterServerId, targetServerId));
        public List<(int Animation, uint Caster, uint Target)> ItemTasks { get; } = new();
        public void StartItemTask(int animation, uint casterServerId, uint targetServerId) => ItemTasks.Add((animation, casterServerId, targetServerId));
        public void SetEventCamera(bool held) => CameraHolds.Add(held);

        /// <summary>How many frames each zone routine (by name) runs for 0x2D; routines not listed are missing (0 frames).</summary>
        public Dictionary<string, int> ZoneRoutineFrames { get; } = new();
        public List<(string Routine, uint Caster, uint Target)> ZoneSchedulers { get; } = new();
        public List<(string Routine, uint Caster, uint Target)> StoppedZoneSchedulers { get; } = new();

        public int StartZoneScheduler(string routine, uint casterServerId, uint targetServerId)
        {
            ZoneSchedulers.Add((routine, casterServerId, targetServerId));
            return ZoneRoutineFrames.TryGetValue(routine, out int frames) ? frames : 0;
        }

        public void StopZoneScheduler(string routine, uint casterServerId, uint targetServerId) => StoppedZoneSchedulers.Add((routine, casterServerId, targetServerId));

        public int PlayEntityMotion(uint serverId, EventMotionSource source, int resource, string routine, uint targetServerId)
        {
            Motions.Add((serverId, source, resource, routine));
            if (MotionSource != null) return MotionSource(source, resource, routine);
            return MotionFrames.TryGetValue(routine, out int frames) ? frames : 0;
        }

        public void StopEntityMotion(uint serverId, string routine) => StoppedMotions.Add((serverId, routine));

        /// <summary>When true, a 0x5B / 0x66 resource is new to its entity the first time it is loaded (the opcode waits for it).</summary>
        public bool ReadsMotionResources { get; set; }
        private readonly HashSet<(uint, EventMotionSource, int)> _motionResources = new();

        public bool LoadEntityMotion(uint serverId, EventMotionSource source, int resource) =>
            ReadsMotionResources && _motionResources.Add((serverId, source, resource));

        public List<(uint Id, int Emote, int Variant)> Emotes { get; } = new();
        public int EmoteFrames { get; set; }

        public int PlayEntityEmote(uint serverId, int emote, int variant)
        {
            Emotes.Add((serverId, emote, variant));
            return EmoteFrames;
        }

        /// <summary>DATs by file id that <see cref="LoadDat"/> returns (0x72's forecast files); others read as missing.</summary>
        public Dictionary<int, byte[]> Dats { get; } = new();
        public List<int> LoadedDats { get; } = new();

        /// <summary>When set, reads DATs instead of <see cref="Dats"/> (the retail install in the real-data tests).</summary>
        public Func<int, byte[]?>? DatSource { get; set; }

        public byte[]? LoadDat(int fileId)
        {
            LoadedDats.Add(fileId);
            if (DatSource != null) return DatSource(fileId);
            return Dats.TryGetValue(fileId, out var bytes) ? bytes : null;
        }

        public List<int> OpenedZones { get; } = new();
        public bool IsEventZoneLoading { get; set; }
        public void OpenEventZone(int zoneId) => OpenedZones.Add(zoneId);

        public List<(uint Id, uint Target, int SpeechFrame)> Looks { get; } = new();
        public void SetEntityLook(uint serverId, uint targetServerId, int speechFrame) => Looks.Add((serverId, targetServerId, speechFrame));

        public List<(uint Id, int AxisX, int AxisY)> LookAxes { get; } = new();
        public void SetEntityLookAxis(uint serverId, int axisX, int axisY) => LookAxes.Add((serverId, axisX, axisY));

        public List<(uint Id, bool Keep)> KeepsHeight { get; } = new();
        public void SetEntityKeepsHeight(uint serverId, bool keep) => KeepsHeight.Add((serverId, keep));
        /// <summary>The 0xB6 look changes the VM asked for, in order (#704).</summary>
        public List<(uint Id, EventAppearanceChange Change)> Appearances { get; } = new();
        public void SetEntityAppearance(uint serverId, EventAppearanceChange change) => Appearances.Add((serverId, change));
        /// <summary>The 0xB6 sub 0x0F model sizes (hundredths) the VM asked for, in order.</summary>
        public List<(uint Id, int Percent)> ModelSizes { get; } = new();
        public void SetEntityModelSize(uint serverId, int percent) => ModelSizes.Add((serverId, percent));
        public List<(uint Id, bool Hide)> HidesName { get; } = new();
        public void SetEntityHidesName(uint serverId, bool hide) => HidesName.Add((serverId, hide));
        public List<(uint Id, EventRenderFlags Flag, bool Set)> RenderFlags { get; } = new();
        public void SetEntityRenderFlag(uint serverId, EventRenderFlags flag, bool set) => RenderFlags.Add((serverId, flag, set));
        public bool TryGetEntityRenderFlags(uint serverId, out EventRenderFlags flags)
        {
            flags = EventRenderFlags.None;
            foreach (var (id, flag, set) in RenderFlags)
                if (id == serverId) flags = set ? flags | flag : flags & ~flag;
            return true;
        }
        public List<(uint Id, byte Status)> EventStatuses { get; } = new();
        public void SetEntityEventStatus(uint serverId, byte status) => EventStatuses.Add((serverId, status));
        /// <summary>The 0x7E mounts the VM asked for, in order (null: back to the server's).</summary>
        public List<(uint Id, MountAppearance? Mount)> Mounts { get; } = new();
        public void SetEntityMount(uint serverId, MountAppearance? mount) => Mounts.Add((serverId, mount));
        public List<(uint Id, int Speed)> HeadTurnSpeeds { get; } = new();
        public void SetEntityHeadTurnSpeed(uint serverId, int speed) => HeadTurnSpeeds.Add((serverId, speed));
        public List<(uint Id, int Speed)> TurnSpeeds { get; } = new();
        public void SetEntityTurnSpeed(uint serverId, int speed) => TurnSpeeds.Add((serverId, speed));

        /// <summary>Each entity's colour alpha (0x80 = opaque); the entities that exist start opaque.</summary>
        public Dictionary<uint, int> Alphas { get; } = new();
        public List<(uint Id, int Alpha)> AlphaChanges { get; } = new();

        public bool TryGetEntityAlpha(uint serverId, out int alpha)
        {
            alpha = Alphas.TryGetValue(serverId, out int known) ? known : WorldEntity.OpaqueEventAlpha;
            return EntityExists(serverId) || Alphas.ContainsKey(serverId);
        }

        public void SetEntityAlpha(uint serverId, int alpha)
        {
            Alphas[serverId] = alpha;
            AlphaChanges.Add((serverId, alpha));
        }
    }

    public class EventVmTests
    {
        private static readonly TimeSpan Frame = TimeSpan.FromSeconds(1.0 / 60);

        private static EventVm Make(byte[] code, RecordingHost host, EventWorkZone? zone = null, uint[]? references = null)
        {
            var block = new EventBlock(0x010E6001, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 100 }, references ?? Array.Empty<uint>(), code);
            return new EventVm(block, 100, zone ?? new EventWorkZone(), host, 0x010E6001, 1);
        }

        private static byte[] Ref(int index) => new[] { (byte)(0x8000 | index), (byte)((0x8000 | index) >> 8) };

        [Fact]
        public void TalkEvent_PrintsMessagesAndWaitsForConfirm()
        {
            // 1D msg(ref0) ; 23 ; 1D msg(ref1) ; 23 ; 21
            var code = new byte[] { 0x1D, 0x00, 0x80, 0x23, 0x1D, 0x01, 0x80, 0x23, 0x21 };
            var host = new RecordingHost();
            host.PromptMessages.Add(500);
            var vm = Make(code, host, references: new uint[] { 500, 501 });

            vm.Tick(Frame);
            Assert.Single(host.Printed);
            Assert.Equal((500, EventSpeaker.Entity, 0x010E6001u), host.Printed[0]);
            Assert.True(vm.IsWaitingForConfirm);
            Assert.False(vm.IsFinished);

            vm.Tick(Frame); // still waiting
            Assert.Single(host.Printed);

            vm.Confirm();
            vm.Tick(Frame);
            Assert.Equal(2, host.Printed.Count);
            Assert.Equal(501, host.Printed[1].Message);
            Assert.False(vm.IsFinished); // a print yields a frame (#984)
            vm.Tick(Frame);
            Assert.True(vm.IsFinished); // message 501 has no prompt: 23 passes, 21 ends
            Assert.False(vm.IsCancelled);
            Assert.Equal(0u, vm.EndParameter);
        }

        [Fact]
        public void PromptMessage_ClosesOnItsOwnAfterItsTime()
        {
            var code = new byte[] { 0x1D, 0x00, 0x80, 0x23, 0x21 };
            var host = new RecordingHost { PromptSeconds = 1.0 };
            host.PromptMessages.Add(500);
            var vm = Make(code, host, references: new uint[] { 500 });
            vm.Tick(Frame);
            Assert.True(vm.IsWaitingForConfirm);
            vm.Tick(TimeSpan.FromSeconds(0.5));
            Assert.True(vm.IsWaitingForConfirm);
            Assert.False(vm.IsFinished);
            vm.Tick(TimeSpan.FromSeconds(0.6));
            Assert.False(vm.IsWaitingForConfirm); // the window closes on time
            Assert.False(vm.IsFinished);
            // 0x23 waits 4 ticks more after a message that closed by itself (#984)
            for (int i = 0; i < (int)EventScene.TimedMessageCloseTicks - 1; i++) vm.Tick(Frame);
            Assert.False(vm.IsFinished);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void ConfirmedMessage_ReleasesTheWaitOnTheNextTick_WithoutTheTimedHold()
        {
            var code = new byte[] { 0x1D, 0x00, 0x80, 0x23, 0x21 };
            var host = new RecordingHost();
            host.PromptMessages.Add(500);
            var vm = Make(code, host, references: new uint[] { 500 });
            vm.Tick(Frame);
            vm.Confirm();
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void Print_YieldsAFrame_BeforeTheNextOpcode()
        {
            // 48 msg(ref0) ; 48 msg(ref1) ; 21: no message waits, so only the print's yield parts them (#984)
            var code = new byte[] { 0x48, 0x00, 0x80, 0x48, 0x01, 0x80, 0x21 };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 500, 501 });
            vm.Tick(Frame);
            Assert.Single(host.Printed);
            vm.Tick(Frame);
            Assert.Equal(2, host.Printed.Count);
            Assert.False(vm.IsFinished);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void Query_StoresSelectionAndSendsUpdate()
        {
            // 24 msg(ref0) default(ref1) hidden(ref2) ; 25 ; 03 zone[1] = zone[0] ; 43 00 ; 43 01 ; 00
            var code = new byte[]
            {
                0x24, 0x00, 0x80, 0x01, 0x80, 0x02, 0x80,
                0x25,
                0x03, 0x01, 0x10, 0x00, 0x10,
                0x43, 0x00,
                0x43, 0x01,
                0x00,
            };
            var host = new RecordingHost();
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone, new uint[] { 26, 1, 0 });

            vm.Tick(Frame);
            Assert.Equal((26, 1, 0u), Assert.Single(host.Queries));
            Assert.False(vm.IsFinished);

            host.QueryResult = 3; // third option
            vm.Tick(Frame);
            Assert.Equal(1, host.Closed);
            Assert.Equal(2, zone.Selection);
            vm.Tick(Frame);
            Assert.Equal(2u, Assert.Single(host.Updates)); // zone[1] copied from zone[0]
            Assert.False(vm.IsFinished); // waiting for the server

            host.ReceivePending = false;
            vm.Tick(Frame);
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.Equal(2u, vm.EndParameter);
        }

        [Fact]
        public void Query_CancelEndsTheEventAsCancelled()
        {
            var code = new byte[] { 0x24, 0x00, 0x80, 0x01, 0x80, 0x02, 0x80, 0x25, 0x00 };
            var host = new RecordingHost();
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone, new uint[] { 26, 0, 0 });
            vm.Tick(Frame);
            host.QueryResult = 255;
            vm.Tick(Frame);
            Assert.True(vm.IsFinished);
            Assert.True(vm.IsCancelled);
            Assert.Equal(254, zone.Selection);
            Assert.Equal(EventVm.CancelledEndParameter, vm.EndParameter);
        }

        [Fact]
        public void If_JumpsPastTheElseBranch()
        {
            // 03 local0 = ref0(5) ; 02 local0 == ref1(5) kind 1 -> jump to 17 ; 48 msg ref2 ; 00 ; [16] 48 msg ref3 ; 00
            var code = new byte[]
            {
                0x03, 0x00, 0x00, 0x00, 0x80,
                0x02, 0x00, 0x00, 0x01, 0x80, 0x01, 0x11, 0x00,
                0x48, 0x02, 0x80,
                0x00,
                0x48, 0x03, 0x80,
                0x00,
            };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 5, 5, 700, 701 });
            vm.Tick(Frame);
            vm.Tick(Frame); // the print yields a frame (#984)
            Assert.Equal(701, Assert.Single(host.Printed).Message);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void JumpAndReturn_UseTheReturnStack()
        {
            // 1A -> 7 ; 48 ref0 ; 00 ; [7] 48 ref1 ; 1B
            var code = new byte[] { 0x1A, 0x07, 0x00, 0x48, 0x00, 0x80, 0x00, 0x48, 0x01, 0x80, 0x1B };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 10, 11 });
            for (int i = 0; i < 3; i++) vm.Tick(Frame); // each print yields a frame (#984)
            Assert.Equal(new[] { 11, 10 }, host.Printed.ConvertAll(p => p.Message));
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void BitWork_SetsAndReadsBitFields()
        {
            // 40 from(ref0=0) to(ref1=15) target(zone[1]) value(ref2=8) ; 40 from(ref3=16) to(ref4=31) zone[1] value(ref0=0)
            // 41 from 0 to 15 of zone[1] -> local 4 ; 00
            var code = new byte[]
            {
                0x40, 0x00, 0x80, 0x01, 0x80, 0x01, 0x10, 0x02, 0x80,
                0x40, 0x03, 0x80, 0x04, 0x80, 0x01, 0x10, 0x00, 0x80,
                0x41, 0x00, 0x80, 0x01, 0x80, 0x01, 0x10, 0x04, 0x00,
                0x03, 0x05, 0x00, 0x04, 0x00,
                0x00,
            };
            var host = new RecordingHost();
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone, new uint[] { 0, 15, 8, 16, 31 });
            vm.Tick(Frame);
            Assert.Equal(8, zone.EndParameter);
            Assert.True(vm.IsFinished);
        }

        /// <summary>The party for the 0xC2 tests: slot 1 open (character 6), slot 2 closed, slot 7 (the alliance) open.</summary>
        private static RecordingHost PartyHost()
        {
            var host = new RecordingHost();
            host.Party[1] = (0x06, true);
            host.Party[2] = (0x12, false);
            host.Party[7] = (0x20, true);
            return host;
        }

        /// <summary>0xC2 sub 1 (#509): a mask with bit n set for each party slot whose member's Mog House is open.</summary>
        [Fact]
        public void PartyMogHouses_Sub1_MasksTheOpenHouses()
        {
            // C2 01 zone[1] ; 00
            var host = PartyHost();
            var zone = new EventWorkZone();
            Make(new byte[] { 0xC2, 0x01, 0x01, 0x10, 0x00 }, host, zone).Tick(Frame);
            Assert.Equal((1 << 1) | (1 << 7), zone.EndParameter);
            Assert.Empty(host.Skipped);
        }

        /// <summary>
        /// 0xC2 sub 2 (#509): the chosen slot's character id when that house is open, else 0; the visit NPCs end the event with
        /// it for LandSandBoat.
        /// </summary>
        [Theory]
        [InlineData(1, 0x06)] // open
        [InlineData(2, 0)]    // closed
        [InlineData(3, 0)]    // empty slot
        [InlineData(7, 0x20)] // the alliance's
        public void PartyMogHouses_Sub2_NamesTheHost(int slot, int expected)
        {
            // C2 02 slot zone[1] ; 00
            var zone = new EventWorkZone();
            Make(new byte[] { 0xC2, 0x02, 0x00, 0x80, 0x01, 0x10, 0x00 }, PartyHost(), zone, new[] { (uint)slot }).Tick(Frame);
            Assert.Equal(expected, zone.EndParameter);
        }

        /// <summary>The session's host answers 0xC2 from the party state's <c>MoghouseFlg</c> (#509).</summary>
        [Fact]
        public void PartyMogHouses_TheDialogController_ReadsThePartysFlags()
        {
            var parser = new Gordian.Core.Network.PacketParser(new Gordian.Core.Config.SessionProfile(), (_, _) => System.Threading.Tasks.Task.CompletedTask);
            parser.Party.UpsertMember(new PartyMember { ServerId = 6, Name = "Caliper", IsMogHouseOpen = true });
            parser.Party.UpsertMember(new PartyMember { ServerId = 18, Name = "Metronome" });
            var controller = new EventDialogController();
            controller.Attach(parser.Progression, parser.ProgressionModule, parser.World, parser.LocalPlayer, new StockUiChat(),
                new StockUiMenuController(), () => "Divider", parser.Party);
            IEventVmHost host = controller;
            Assert.True(host.IsPartyMemberMogHouseOpen(6));
            Assert.False(host.IsPartyMemberMogHouseOpen(18));
            Assert.False(host.IsPartyMemberMogHouseOpen(99));
        }

        /// <summary>0xC2 with another sub is reported as skipped and steps 2 (XiEvents OpCodes/0x00C2).</summary>
        [Fact]
        public void PartyMogHouses_OtherSub_StepsTwo()
        {
            // C2 05 ; 05 zone[1] = 1 ; 00
            var host = PartyHost();
            var zone = new EventWorkZone();
            Make(new byte[] { 0xC2, 0x05, 0x05, 0x01, 0x10, 0x00 }, host, zone).Tick(Frame);
            Assert.Equal(1, zone.EndParameter);
            Assert.Equal((byte)0xC2, Assert.Single(host.Skipped));
        }

        [Fact]
        public void ServerParametersAndLocalsFlowThroughTheZone()
        {
            // 03 local0 = zone[3] ; 0B local0++ ; 03 zone[1] = local0 ; 00
            var code = new byte[] { 0x03, 0x00, 0x00, 0x03, 0x10, 0x0B, 0x00, 0x00, 0x03, 0x01, 0x10, 0x00, 0x00, 0x00 };
            var host = new RecordingHost();
            var zone = new EventWorkZone();
            zone.SetParameters(new[] { 1, 41 }); // num[0] -> zone[2], num[1] -> zone[3]
            var vm = Make(code, host, zone);
            vm.Tick(Frame);
            Assert.Equal(42, zone.EndParameter);
        }

        [Fact]
        public void Waits_CountFrames()
        {
            // 1C wait(ref0 = 30 frames) ; 48 ref1 ; 00
            var code = new byte[] { 0x1C, 0x00, 0x80, 0x48, 0x01, 0x80, 0x00 };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 30, 5 });
            vm.Tick(Frame); // the script's first tick counts no time (#989): 30 left
            vm.Tick(TimeSpan.FromSeconds(0.25));
            Assert.Empty(host.Printed);
            vm.Tick(TimeSpan.FromSeconds(0.3)); // the wait runs out and yields (as retail's 0x1C does)
            vm.Tick(Frame);
            Assert.Single(host.Printed);
            vm.Tick(Frame); // the print yields a frame (#984)
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void UnknownOpcodes_AreSteppedOverByLength_AndUnknownLengthsEndTheEvent()
        {
            // 1E look-at (5 bytes, skipped) ; 20 01 lock ; 4F ... (3 bytes, skipped) ; 48 ref0 ; E7 (unknown length) ; 48 ref1
            var code = new byte[]
            {
                0x1E, 0xF0, 0xFF, 0xFF, 0x7F,
                0x20, 0x01,
                0x4F, 0x01, 0x02,
                0x48, 0x00, 0x80,
                0xE7, 0x01, 0x11, 0x22,
                0x48, 0x01, 0x80,
            };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 9, 10 });
            vm.Tick(Frame);
            vm.Tick(Frame); // the print yields a frame (#984)
            Assert.Equal(new[] { true }, host.Locks);
            Assert.Equal(9, Assert.Single(host.Printed).Message);
            Assert.Contains((byte)0x4F, host.Skipped);
            Assert.Contains((byte)0xE7, host.Skipped);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void LookOpcode_UnknownSub_EndsTheRequestAtOnce()
        {
            // 79 07 ... ; 48 ref0 ; 00: an unknown 0x79 sub has no length; it used to spin on the step guard (#201).
            var code = new byte[] { 0x79, 0x07, 0xF8, 0xFF, 0xFF, 0x7F, 0x00, 0x00, 0x00, 0x00, 0x48, 0x00, 0x80, 0x00 };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 9 });
            vm.Tick(Frame);
            Assert.Equal((byte)0x79, Assert.Single(host.Skipped));
            Assert.Empty(host.Printed);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void EntityFacts_ComeFromTheHost()
        {
            // 03 local0 = 0x7F86 (player job) ; 44 exists(ref0) else -> end ; 03 zone[1] = local0 ; 00
            var code = new byte[]
            {
                0x03, 0x00, 0x00, 0x86, 0x7F,
                0x44, 0x00, 0x80, 0x0E, 0x00,
                0x03, 0x01, 0x10, 0x00, 0x00,
                0x00,
            };
            var host = new RecordingHost();
            host.EntityValues[6] = 7; // job 7 = PLD
            var zone = new EventWorkZone();
            var vm = Make(code, host, zone, new uint[] { 0x010E6001 });
            vm.Tick(Frame);
            Assert.Equal(7, zone.EndParameter);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void MissingEvent_IsFinishedAtOnce()
        {
            var block = new EventBlock(1, offsets: new ushort[] { 0 }, eventIds: new ushort[] { 5 }, Array.Empty<uint>(), new byte[] { 0x00 });
            var vm = new EventVm(block, 6, new EventWorkZone(), new RecordingHost(), 1, 1);
            Assert.True(vm.IsFinished);
        }

        [Fact]
        public void OpcodeTable_KnowsSubCaseLengths()
        {
            Assert.Equal(8, EventOpcodeTable.GetLength(new byte[] { 0x1F, 0x00 }, 0));
            Assert.Equal(2, EventOpcodeTable.GetLength(new byte[] { 0x1F, 0x01 }, 0));
            Assert.Equal(4, EventOpcodeTable.GetLength(new byte[] { 0x46, 0x02 }, 0));
            Assert.Equal(15, EventOpcodeTable.GetLength(new byte[] { 0x66 }, 0));
            Assert.Equal(0, EventOpcodeTable.GetLength(new byte[] { 0xE7 }, 0));
        }

        /// <summary>Lengths corrected by the retail corpus walk (#73): total bytes, opcode included.</summary>
        [Theory]
        [InlineData(new byte[] { 0x5F, 0x00 }, 2)]
        [InlineData(new byte[] { 0x5F, 0x02 }, 6)]
        [InlineData(new byte[] { 0x5F, 0x03 }, 16)]
        [InlineData(new byte[] { 0x5F, 0x05 }, 18)]
        [InlineData(new byte[] { 0x5F, 0x07 }, 14)]
        [InlineData(new byte[] { 0x7E, 0x01 }, 6)]
        [InlineData(new byte[] { 0x7E, 0x03 }, 16)]
        [InlineData(new byte[] { 0x7E, 0x06 }, 18)]
        [InlineData(new byte[] { 0x7E, 0x07 }, 8)]
        [InlineData(new byte[] { 0x7E, 0x09 }, 0)]
        [InlineData(new byte[] { 0xB4, 0x14 }, 12)]
        [InlineData(new byte[] { 0xB4, 0x15 }, 2)]
        [InlineData(new byte[] { 0xB6, 0x14 }, 6)]
        [InlineData(new byte[] { 0xC4 }, 12)]
        [InlineData(new byte[] { 0x75, 0x02 }, 2)]
        [InlineData(new byte[] { 0x60, 0x01 }, 4)]
        [InlineData(new byte[] { 0x60, 0x02 }, 6)]
        [InlineData(new byte[] { 0x60, 0x09 }, 2)]
        [InlineData(new byte[] { 0xBF, 0x20 }, 10)]
        [InlineData(new byte[] { 0x72, 0x00 }, 4)]
        [InlineData(new byte[] { 0x72, 0x01 }, 6)]
        [InlineData(new byte[] { 0xA6, 0x01 }, 2)]
        [InlineData(new byte[] { 0xA6, 0x02 }, 4)]
        [InlineData(new byte[] { 0x9D, 0x07 }, 6)]
        [InlineData(new byte[] { 0x9D, 0x0C }, 8)]
        [InlineData(new byte[] { 0x9D, 0x0D }, 10)]
        [InlineData(new byte[] { 0xD4, 0x00 }, 8)]
        [InlineData(new byte[] { 0x71, 0x54 }, 10)] // #201: XiEvents lengths the table lacked
        [InlineData(new byte[] { 0x71, 0x55 }, 4)]
        [InlineData(new byte[] { 0xB2, 0x00 }, 4)]
        [InlineData(new byte[] { 0xB2, 0x01 }, 2)]
        [InlineData(new byte[] { 0xC2, 0x02 }, 6)]
        [InlineData(new byte[] { 0xC2, 0x03 }, 2)]
        [InlineData(new byte[] { 0xC2, 0x80 }, 2)]
        [InlineData(new byte[] { 0xAB, 0x13 }, 2)]
        [InlineData(new byte[] { 0xAB, 0x1B }, 6)]
        public void OpcodeTable_CorpusCorrectedLengths(byte[] code, int length) =>
            Assert.Equal(length, EventOpcodeTable.GetLength(code, 0));

        [Fact]
        public void Event_RunsCodePastTheNextEventsOffset()
        {
            // Modelled on Northern San d'Oria actor 0x010E7017, event 4865: the event is a call into code past the
            // next event's offset, then an end. Event 100: 1A -> 8 ; 21 | event 101 at 4: 48 ref1 ; 00 | [8] 48 ref0 ; 1B
            var code = new byte[] { 0x1A, 0x08, 0x00, 0x21, 0x48, 0x01, 0x80, 0x00, 0x48, 0x00, 0x80, 0x1B };
            var block = new EventBlock(0x010E6001, offsets: new ushort[] { 0, 4 }, eventIds: new ushort[] { 100, 101 }, new uint[] { 17734, 99 }, code);
            var host = new RecordingHost();
            var vm = new EventVm(block, 100, new EventWorkZone(), host, 0x010E6001, 1);
            vm.Tick(Frame);
            vm.Tick(Frame); // the print yields a frame (#984)
            Assert.Equal(17734, Assert.Single(host.Printed).Message);
            Assert.True(vm.IsFinished);
            Assert.Equal(3, vm.ProgramCounter); // ended on its own 0x21
        }

        [Fact]
        public void FrameDelay_Opcode57_AddsTheTicksFrames()
        {
            // 58 (yields a frame: the script's first tick counts no time, #989) ; 57 local0 += frame delay ; 03 zone[1] = local0 ; 00
            var code = new byte[] { 0x58, 0x57, 0x00, 0x00, 0x03, 0x01, 0x10, 0x00, 0x00, 0x00 };
            var zone = new EventWorkZone();
            var vm = Make(code, new RecordingHost(), zone);
            vm.Tick(TimeSpan.FromSeconds(2.0 / 60));
            vm.Tick(TimeSpan.FromSeconds(2.0 / 60));
            Assert.Equal(2, zone.EndParameter);
        }

        [Fact]
        public void Sleep_Opcode6F_CountsTheTicksFramesEvenAfterOtherOpcodes()
        {
            // 58 (yields a frame: the script's first tick counts no time, #989) ; 03 local0 = ref0 ; 6F (16-frame sleep) ; 48 ref1 ; 00
            var code = new byte[] { 0x58, 0x03, 0x00, 0x00, 0x00, 0x80, 0x6F, 0x48, 0x01, 0x80, 0x00 };
            var host = new RecordingHost();
            var vm = Make(code, host, references: new uint[] { 1, 2 });
            var tenFrames = TimeSpan.FromSeconds(10.0 / 60);
            vm.Tick(Frame);
            vm.Tick(tenFrames); // sets the value, then the sleep takes this tick's 10 frames: 6 left
            Assert.Empty(host.Printed);
            vm.Tick(tenFrames); // runs out and yields
            Assert.Empty(host.Printed);
            vm.Tick(Frame);
            Assert.Single(host.Printed);
            vm.Tick(Frame); // the print yields a frame (#984)
            Assert.True(vm.IsFinished);
        }
    }
}

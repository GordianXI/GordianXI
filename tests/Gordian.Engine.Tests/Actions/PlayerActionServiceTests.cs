// tests/Gordian.Engine.Tests/Actions/PlayerActionServiceTests.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    public class PlayerActionServiceTests
    {
        private readonly SessionProfile _profile;
        private readonly WorldState _world;
        private readonly LocalPlayerState _localPlayer;
        private readonly CombatState _combatState;
        private readonly PartyState _partyState;
        private readonly CombatPacketModule _combatModule;
        private readonly ChatPacketModule _chatModule;
        private readonly PartyPacketModule _partyModule;
        private readonly EntityPacketModule _entityModule;
        private readonly LifecyclePacketModule _lifecycleModule;
        private readonly List<byte[]> _sentChunks = new List<byte[]>();

        /// <summary>When set, every send fails as on a lost connection.</summary>
        private bool _sendFails;
        private readonly PlayerActionService _actionService;

        public PlayerActionServiceTests()
        {
            _profile = new SessionProfile();
            _world = new WorldState();
            _localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            _combatState = new CombatState();
            _partyState = new PartyState();

            Task CaptureChunk(ReadOnlyMemory<byte> mem, bool urgent)
            {
                if (_sendFails) return Task.FromException(new InvalidOperationException("Disconnected."));
                _sentChunks.Add(mem.ToArray());
                return Task.CompletedTask;
            }

            _combatModule = new CombatPacketModule(_combatState, _localPlayer, CaptureChunk);
            _chatModule = new ChatPacketModule(CaptureChunk);
            _partyModule = new PartyPacketModule(_partyState, CaptureChunk);
            _entityModule = new EntityPacketModule(_world, _localPlayer, CaptureChunk);
            _lifecycleModule = new LifecyclePacketModule(_profile, CaptureChunk);

            _actionService = new PlayerActionService(
                _profile,
                _world,
                _localPlayer,
                _combatModule,
                _chatModule,
                _partyModule,
                _entityModule,
                _lifecycleModule,
                CaptureChunk);

            // Add local player entity to world
            _world.UpsertEntity(new WorldEntity(0x01020304, 10, EntityType.Player)
            {
                Name = "TestPlayer",
                Position = new Vector3(10.0f, 5.0f, 20.0f),
                Direction = 64
            });

            // Add target monster to world
            _world.UpsertEntity(new WorldEntity(0x02020202, 25, EntityType.Monster)
            {
                Name = "Forest_Hare",
                Position = new Vector3(15.0f, 5.0f, 22.0f),
                Hpp = 100
            });
        }

        /// <summary>#1064: retail prints nothing for a command it does not know, a target name nobody has, or a word a command doesn't take; nothing is sent.</summary>
        [Theory]
        [InlineData("/foo")]
        [InlineData("/target Nobodyxyz")]
        [InlineData("/kick")]
        [InlineData("/pcmd foo")]
        [InlineData("/track foo")]
        [InlineData("/acmd")]
        [InlineData("/acmd foo")]
        [InlineData("/acmd add")]
        [InlineData("/refa all")] // no Trust out (#1262)
        [InlineData("/dismount")] // not mounted (#1249)
        public async Task ExecuteCommand_RetailSilence_PrintsAndSendsNothing(string line)
        {
            var silent = await _actionService.ExecuteCommandAsync(line);
            Assert.Equal(string.Empty, silent.Message);
            Assert.Empty(_sentChunks);
        }

        /// <summary>#1064: retail refuses these with its command error and sends nothing.</summary>
        [Theory]
        [InlineData("/recast")]
        [InlineData("/recast Fooability")]
        [InlineData("/mount")]
        [InlineData("/item")]
        [InlineData("/tell")]
        [InlineData("/equipset x")]
        [InlineData("/refa foo")]
        [InlineData("/refa")] // no Trust out (#1262)
        [InlineData("/ra")] // nothing targeted (#1262)
        [InlineData("/ra <t>")]
        [InlineData("/mount Foo")] // no mount of that name (#1249)
        [InlineData("/logout foo")]
        public async Task ExecuteCommand_Malformed_IsTheCommandError(string line)
        {
            var refused = await _actionService.ExecuteCommandAsync(line);
            Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (refused.Kind, refused.Message));
            Assert.Empty(_sentChunks);
        }

        /// <summary>#1062: <c>/clock</c> prints retail's three lines through the action service, in the echo yellow (#1173).</summary>
        [Fact]
        public async Task ExecuteCommand_Clock_PrintsThreeLines()
        {
            var clock = await _actionService.ExecuteCommandAsync("/clock 1");
            Assert.Equal((PlayerActionResultKind.Notice, ChatCommandResultKind.Clock), (clock.Kind, clock.CommandKind));
            string[] lines = clock.Message.Split('\n');
            Assert.Equal(3, lines.Length);
            Assert.StartsWith("Vana'diel: ", lines[0]);
            Assert.EndsWith("%)", lines[1]);
            Assert.StartsWith("Earth: ", lines[2]);
            Assert.False(StockUiChat.IsSystemReply(clock.CommandKind));
        }

        /// <summary>#1064: <c>/help</c> calls for help, as retail's does, and prints nothing of its own (the server answers).</summary>
        [Fact]
        public async Task ExecuteCommand_Help_CallsForHelp()
        {
            var help = await _actionService.ExecuteCommandAsync("/help");
            Assert.True(help.Success);
            Assert.Equal(string.Empty, help.Message);
            byte[] packet = Assert.Single(_sentChunks);
            Assert.True(PacketHeader.TryParse(packet, out var header));
            Assert.Equal(0x01A, header.PacketId);
        }

        /// <summary>
        /// #1077: inviting, joining, declining, leaving and disbanding send their packet and print nothing; retail's only
        /// lines are the invitee's "X invites you to join a party." and the server's decline notice.
        /// </summary>
        [Theory]
        [InlineData("/pcmd add Gauge")]
        [InlineData("/join")]
        [InlineData("/decline")]
        [InlineData("/pcmd leave")]
        [InlineData("/pcmd breakup")]
        public async Task ExecuteCommand_PartyCommands_PrintNothing(string input)
        {
            _world.UpsertEntity(new WorldEntity(0x03030303, 30, EntityType.Player) { Name = "Gauge", Position = new Vector3(12, 5, 20) });

            var result = await _actionService.ExecuteCommandAsync(input);

            Assert.True(result.Success);
            Assert.Equal(string.Empty, result.Message);
            Assert.Single(_sentChunks);
        }

        [Fact]
        public async Task ExecuteCommand_Pos_ReturnsFormattedCoordinates()
        {
            var res = await _actionService.ExecuteCommandAsync("/pos");

            Assert.True(res.Success);
            Assert.Contains("Position", res.Message);
            // The server order (#496): internal (10, height 5, 20) reads X=10, Height=5, Y=20.
            Assert.Contains("X=10.00, Height=5.00, Y=20.00", res.Message);
        }

        [Fact]
        public async Task ExecuteCommand_Vitals_ReturnsCurrentHpMp()
        {
            var res = await _actionService.ExecuteCommandAsync("/vitals");

            Assert.True(res.Success);
            Assert.Contains("Vitals", res.Message);
            Assert.Contains("HP:", res.Message);
        }

        [Fact]
        public async Task ExecuteCommand_Nearby_ReturnsEntitiesWithinRadius()
        {
            var res = await _actionService.ExecuteCommandAsync("/nearby 50");

            Assert.True(res.Success);
            Assert.Contains("Forest_Hare", res.Message);
            Assert.Contains("Nearby Entities", res.Message);
        }

        [Fact]
        public async Task ExecuteCommand_Target_ByName_SelectsEntity()
        {
            var res = await _actionService.ExecuteCommandAsync("/target Forest_Hare");

            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message); // retail prints nothing (#1339)
            Assert.NotNull(_actionService.CurrentTarget);
            Assert.Equal("Forest_Hare", _actionService.CurrentTarget!.Name);
            Assert.Equal(0x02020202u, _actionService.CurrentTarget.ServerId);
        }

        /// <summary>#1339: retail's bare <c>/target</c> prints nothing and leaves the target as it is.</summary>
        [Fact]
        public async Task ExecuteCommand_Target_Bare_KeepsTheTargetAndPrintsNothing()
        {
            await _actionService.ExecuteCommandAsync("/target Forest_Hare");

            var res = await _actionService.ExecuteCommandAsync("/target");

            Assert.Equal(string.Empty, res.Message);
            Assert.Equal("Forest_Hare", _actionService.CurrentTarget?.Name);
        }

        [Fact]
        public async Task ExecuteCommand_Target_ByIndex_SelectsEntity()
        {
            var res = await _actionService.ExecuteCommandAsync("/target 25");

            Assert.True(res.Success);
            Assert.NotNull(_actionService.CurrentTarget);
            Assert.Equal("Forest_Hare", _actionService.CurrentTarget!.Name);
        }

        [Fact]
        public async Task ExecuteCommand_TargetInfo_ReturnsDetails()
        {
            _actionService.SetTargetByName("Forest_Hare");
            var res = await _actionService.ExecuteCommandAsync("/targetinfo");

            Assert.True(res.Success);
            Assert.Contains("Forest_Hare", res.Message);
            Assert.Contains("Dist:", res.Message);
        }

        [Fact]
        public async Task ExecuteCommand_Attack_WithTarget_Sends0x01APacket()
        {
            _actionService.SetTargetByName("Forest_Hare");
            var res = await _actionService.ExecuteCommandAsync("/attack");

            Assert.True(res.Success);
            Assert.NotEmpty(_sentChunks);
            // Verify packet length is 28 bytes (0x01A action request)
            Assert.Equal(28, _sentChunks[0].Length);
        }

        /// <summary>#437 round 1: retail offers no attack from a mount; LandSandBoat would knock the rider off for one.</summary>
        [Fact]
        public async Task ExecuteCommand_Attack_WhileMounted_IsRefused()
        {
            SendServerStatus(5); // on a chocobo
            Assert.True(_localPlayer.IsMounted);
            _actionService.SetTargetByName("Forest_Hare");
            var res = await _actionService.ExecuteCommandAsync("/attack");

            Assert.False(res.Success);
            Assert.Empty(_sentChunks);
        }

        [Fact]
        public async Task ExecuteCommand_Attack_WhileEngagedOnAnother_SendsChangeTarget_AndTheServersTargetMovesTheEngagement()
        {
            _world.UpsertEntity(new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Wild_Rabbit", Hpp = 100 });
            await _actionService.ExecuteCommandAsync("/attack Forest_Hare");
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(_sentChunks[^1]));
            SendServerStatus(1);

            var res = await _actionService.ExecuteCommandAsync("/attack Wild_Rabbit");

            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message);
            byte[] packet = _sentChunks[^1];
            Assert.Equal((ushort)CliActionId.ChangeTarget, ActionIdOf(packet));
            Assert.Equal(0x02020203u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
            Assert.Equal(26, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8, 2)));
            // #739: a switch the server refuses keeps the old target; its S2C 0x058 for the new one moves it.
            Assert.Equal(0x02020202u, _combatState.TargetServerId);
            _combatState.ApplyAssistTarget(0x02020203);
            Assert.True(_combatState.IsEngaged);
            Assert.Equal(0x02020203u, _combatState.TargetServerId);

            // Attacking the engaged target again is a plain Attack.
            await _actionService.ExecuteCommandAsync("/attack Wild_Rabbit");
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(_sentChunks[^1]));
        }

        /// <summary>
        /// #739: the client is engaged only once the server's S2C 0x037 status says so, and prints nothing of its own for the
        /// Attack (retail prints nothing either).
        /// </summary>
        [Fact]
        public async Task ExecuteCommand_Attack_EngagesWhenTheServerConfirms()
        {
            var res = await _actionService.ExecuteCommandAsync("/attack Forest_Hare");

            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message);
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(Assert.Single(_sentChunks)));
            Assert.False(_combatState.IsEngaged);
            Assert.Equal(0x02020202u, _actionService.CurrentTarget?.ServerId);

            // LandSandBoat's answer: S2C 0x058 naming the target, then the 0x037 status (2026-12-02). The 0x058 alone does not engage.
            _combatState.ApplyAssistTarget(0x02020202);
            Assert.False(_combatState.IsEngaged);
            SendServerStatus(1);

            Assert.True(_combatState.IsEngaged);
            Assert.Equal(0x02020202u, _combatState.TargetServerId);
            Assert.Equal((ushort)25, _combatState.TargetIndex);
        }

        /// <summary>
        /// #705: the command menu the server's engagement opens (the engaged list after Attack, #739) plays no sound; only
        /// Confirm on a target plays "Target Menu Open".
        /// </summary>
        [Fact]
        public async Task EngagedListOpenedByTheServer_PlaysNoSound()
        {
            _actionService.Menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            var cues = new List<StockUiSoundCue>();
            await _actionService.ExecuteCommandAsync("/attack Forest_Hare"); // targets the hare (se10)
            _actionService.Menus.SoundCue += cues.Add;
            _combatState.ApplyAssistTarget(0x02020202);
            SendServerStatus(1);

            Assert.True(_combatState.IsEngaged);
            Assert.True(_actionService.Menus.Top is { IsCommandMenu: true });
            Assert.Empty(cues);
        }

        /// <summary>
        /// #739: the server refuses the attack ("You cannot attack that target.", "already claimed") and its status stays idle;
        /// the client never engaged, so the next <c>/attack</c> is a fresh Attack, not a target switch the server ignores.
        /// </summary>
        [Fact]
        public async Task ExecuteCommand_Attack_RefusedByTheServer_LeavesTheClientNotEngaged_AndTheNextAttackIsFresh()
        {
            _world.UpsertEntity(new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Wild_Rabbit", Hpp = 100 });
            await _actionService.ExecuteCommandAsync("/attack Forest_Hare");
            _combatState.RecordBattleMessage(new CombatMessageRecord { CasterId = 0x01020304, TargetId = 0x02020202, MessageId = 12 });

            Assert.False(_combatState.IsEngaged);
            await _actionService.ExecuteCommandAsync("/attack Wild_Rabbit");
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(_sentChunks[^1]));

            // The status that answers the second attack engages its target, not the refused one.
            SendServerStatus(1);
            Assert.Equal(0x02020203u, _combatState.TargetServerId);
        }

        /// <summary>
        /// #739: retail refuses an attack on another player, itself, an NPC and its own Trust with "Cannot attack target." and
        /// sends no 0x01A (LandSandBoat, Ashita packet log, 2026-12-02); doors are refused the same way.
        /// </summary>
        [Theory]
        [InlineData(EntityType.Player)]
        [InlineData(EntityType.Npc)]
        [InlineData(EntityType.Trust)]
        [InlineData(EntityType.Door)]
        public async Task ExecuteCommand_Attack_OnAnythingButAMonster_IsRefusedWithoutAPacket(EntityType type)
        {
            _world.UpsertEntity(new WorldEntity(0x01A00700, 1792, type) { Name = "Somebody", Hpp = 100 });

            var res = await _actionService.ExecuteCommandAsync("/attack Somebody");

            Assert.False(res.Success);
            Assert.Equal(PlayerActionService.CannotAttackTarget, res.Message);
            Assert.Empty(_sentChunks);
            Assert.False(_combatState.IsEngaged);
        }

        /// <summary>#739 review, #906: another player's pet goes to the server, which refuses it.</summary>
        [Fact]
        public async Task ExecuteCommand_Attack_OnAPetEntityThatIsNotYours_SendsAttack()
        {
            _world.UpsertEntity(new WorldEntity(0x01A00700, 1792, EntityType.Pet) { Name = "Carbuncle", Hpp = 100, OwnerTargetIndex = 0x44 });

            var res = await _actionService.ExecuteCommandAsync("/attack Carbuncle");

            Assert.True(res.Success);
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(Assert.Single(_sentChunks)));
        }

        /// <summary>
        /// #739 review: the server's 0x058 moves a switch even within 5 s of an <c>/assist</c> it never answered, which would
        /// otherwise take that 0x058 for the assist's answer and only move the cursor.
        /// </summary>
        [Fact]
        public async Task ExecuteCommand_Attack_SwitchAfterAnUnansweredAssist_StillMovesTheEngagement()
        {
            _world.UpsertEntity(new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Wild_Rabbit", Hpp = 100 });
            await _actionService.ExecuteCommandAsync("/assist TestPlayer"); // before engaging: engaged, it isn't sent (#1648)
            await _actionService.ExecuteCommandAsync("/attack Forest_Hare");
            SendServerStatus(1);

            await _actionService.ExecuteCommandAsync("/attack Wild_Rabbit");
            Assert.Equal((ushort)CliActionId.ChangeTarget, ActionIdOf(_sentChunks[^1]));
            _combatState.ApplyAssistTarget(0x02020203);

            Assert.Equal(0x02020203u, _combatState.TargetServerId);
        }

        [Fact]
        public async Task ExecuteCommand_Attack_OnYourselfOrYourOwnPet_IsRefusedWithoutAPacket()
        {
            var self = await _actionService.ExecuteCommandAsync("/attack TestPlayer");
            Assert.Equal(PlayerActionService.CannotAttackTarget, self.Message);

            // Your own pet is a monster on the wire (S2C 0x068 says it is yours).
            _actionService.PetSnapshot = () => new LocalPet(0x02020202, 25, 10, 100, 100, 0, 0, "Forest_Hare");
            var pet = await _actionService.ExecuteCommandAsync("/attack Forest_Hare");
            Assert.Equal(PlayerActionService.CannotAttackTarget, pet.Message);

            Assert.Empty(_sentChunks);
        }

        /// <summary>A status turning engaged with no Attack of ours engages the target the server last named (S2C 0x058).</summary>
        [Fact]
        public void ServerStatusTurnsEngaged_WithoutOurAttack_EngagesTheServersTarget()
        {
            _combatState.ApplyAssistTarget(0x02020202);
            Assert.False(_combatState.IsEngaged);

            SendServerStatus(1);

            Assert.True(_combatState.IsEngaged);
            Assert.Equal(0x02020202u, _combatState.TargetServerId);
        }

        /// <summary>Targets an NPC (or door) <paramref name="distance"/> yalms from the player, along Y.</summary>
        private WorldEntity TargetNpcAt(float distance, EntityType type = EntityType.Npc)
        {
            var npc = new WorldEntity(0x01100050, 80, type) { Name = "Field_Manual", Position = new Vector3(10.0f, 5.0f, 20.0f + distance) };
            _world.UpsertEntity(npc);
            _actionService.SetTargetByServerId(npc.ServerId);
            return npc;
        }

        private void SetPlayerInvisible(bool invisible)
        {
            Assert.True(_world.TryGetByServerId(0x01020304, out var self));
            self!.IsInvisible = invisible;
        }

        /// <summary>The lines the talk refusals print, in the echo colour as retail's (#954, #955).</summary>
        private List<string> CaptureEchoes()
        {
            var lines = new List<string>();
            _actionService.Menus.EchoPosted += lines.Add;
            return lines;
        }

        /// <summary>At the talk range the 0x01A talk goes out and nothing is printed (#955: retail talks at 6.0).</summary>
        [Fact]
        public async Task TalkToTarget_AtTheRange_SendsTheTalk()
        {
            TargetNpcAt(PlayerActionService.TalkRangeYalms);
            var echoes = CaptureEchoes();

            var res = await _actionService.TalkToTargetAsync();

            Assert.True(res.Success);
            Assert.Equal((ushort)CliActionId.Talk, ActionIdOf(Assert.Single(_sentChunks)));
            Assert.Empty(echoes);
        }

        /// <summary>Past the talk range retail prints "Target out of range." and sends nothing (#955: refused at 6.125).</summary>
        [Fact]
        public async Task TalkToTarget_OutOfRange_PrintsTheRefusalAndSendsNothing()
        {
            var npc = TargetNpcAt(6.1f);
            var echoes = CaptureEchoes();

            var res = await _actionService.TalkToTargetAsync();

            Assert.False(res.Success);
            Assert.Equal(new[] { "Target out of range." }, echoes);
            Assert.Empty(_sentChunks);
            Assert.NotEqual(npc.ServerId, _actionService.LastTalkedToId);
        }

        /// <summary>
        /// An NPC out of the camera's view is refused as out of range, however near (#955); the view is the one the
        /// targeting keys use (<see cref="TargetCycling.ViewBasis"/>).
        /// </summary>
        [Fact]
        public async Task TalkToTarget_OutOfView_PrintsOutOfRange()
        {
            var player = new Vector3(10.0f, 5.0f, 20.0f);
            var camera = new Gordian.Engine.Graphics.ViewportCamera { AspectRatio = 16f / 9f };
            camera.Update(player, 0f, 0f, 0.5f, camera.AspectRatio);
            var echoes = CaptureEchoes();

            var npc = TargetNpcAt(0f);
            // 4.5 yalms behind the eye: well past the 1-yalm margin, still inside the 6-yalm range.
            npc.Position = Gordian.Engine.Tests.Input.TargetCyclingTests.InView(camera, player, -5f, 0f);
            var res = await _actionService.TalkToTargetAsync(camera);

            Assert.False(res.Success);
            Assert.Equal(new[] { "Target out of range." }, echoes);
            Assert.Empty(_sentChunks);

            npc.Position = Gordian.Engine.Tests.Input.TargetCyclingTests.InView(camera, player, 2f, 0f);
            Assert.True((await _actionService.TalkToTargetAsync(camera)).Success);
            Assert.Single(_sentChunks);
        }

        /// <summary>While invisible retail refuses to talk to an NPC with the client's own line and sends nothing (#954).</summary>
        [Fact]
        public async Task TalkToTarget_WhileInvisible_PrintsTheRefusalAndSendsNothing()
        {
            TargetNpcAt(2f);
            SetPlayerInvisible(true);
            var echoes = CaptureEchoes();

            var res = await _actionService.TalkToTargetAsync();

            Assert.False(res.Success);
            Assert.Equal(new[] { PlayerActionService.InvisibleRefusal }, echoes);
            Assert.Empty(_sentChunks);

            SetPlayerInvisible(false);
            Assert.True((await _actionService.TalkToTargetAsync()).Success);
            Assert.Single(_sentChunks);
        }

        /// <summary>A door is refused while invisible too (#954: retail, Sea Serpent Grotto's door <c>_4w0</c>).</summary>
        [Fact]
        public async Task TalkToTarget_DoorWhileInvisible_PrintsTheRefusal()
        {
            TargetNpcAt(2f, EntityType.Door);
            SetPlayerInvisible(true);
            var echoes = CaptureEchoes();

            Assert.False((await _actionService.TalkToTargetAsync()).Success);
            Assert.Equal(new[] { PlayerActionService.InvisibleRefusal }, echoes);
            Assert.Empty(_sentChunks);
        }

        /// <summary>Invisible and out of range, retail prints the invisible line (#954, #955: checked first).</summary>
        [Fact]
        public async Task TalkToTarget_InvisibleAndOutOfRange_PrintsTheInvisibleLine()
        {
            TargetNpcAt(7f);
            SetPlayerInvisible(true);
            var echoes = CaptureEchoes();

            await _actionService.TalkToTargetAsync();

            Assert.Equal(new[] { PlayerActionService.InvisibleRefusal }, echoes);
        }

        /// <summary>The refusal's text comes from the client's system message table when it is loaded (#954, #955).</summary>
        [Fact]
        public async Task TalkToTarget_Refusal_ReadsTheSystemMessageTable()
        {
            TargetNpcAt(2f);
            SetPlayerInvisible(true);
            var asked = new List<int>();
            _actionService.Menus.SystemMessageText = (id, _) => { asked.Add(id); return $"table {id}"; };
            var echoes = CaptureEchoes();

            await _actionService.TalkToTargetAsync();

            Assert.Equal(new[] { PlayerActionService.InvisibleRefusalMessage }, asked);
            Assert.Equal(new[] { $"table {PlayerActionService.InvisibleRefusalMessage}" }, echoes);
        }

        [Fact]
        public async Task ExecuteCommand_Refa_ReleasesOneOrAllOwnTrusts()
        {
            _world.UpsertEntity(new WorldEntity(0x01A00700, 1792, EntityType.Trust) { Name = "Shantotto" });
            _world.UpsertEntity(new WorldEntity(0x01A00701, 1793, EntityType.Trust) { Name = "Kupipi" });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x01020304, TargetIndex = 10, Name = "TestPlayer" });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x01A00700, TargetIndex = 1792, Name = "Shantotto" });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x01A00701, TargetIndex = 1793, Name = "Kupipi" });

            var res = await _actionService.ExecuteCommandAsync("/refa kupipi");
            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message); // only the server's lines print (#1262)
            byte[] one = Assert.Single(_sentChunks);
            Assert.Equal((ushort)CliActionId.Talk, ActionIdOf(one));
            Assert.Equal(0x01A00701u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(one.AsSpan(4, 4)));
            Assert.Equal(1u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(one.AsSpan(12, 4)));

            _sentChunks.Clear();
            res = await _actionService.ExecuteCommandAsync("/refa all");
            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message);
            Assert.Equal(2, _sentChunks.Count);
            Assert.Equal(0x01A00700u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(_sentChunks[0].AsSpan(4, 4)));
            Assert.Equal(0u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(_sentChunks[0].AsSpan(12, 4)));
            Assert.Equal(0x01A00701u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(_sentChunks[1].AsSpan(4, 4)));
            Assert.Equal(1u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(_sentChunks[1].AsSpan(12, 4)));

            _sentChunks.Clear();
            res = await _actionService.ExecuteCommandAsync("/refa Prishe");
            Assert.Equal(PlayerActionResultKind.CommandError, res.Kind); // retail: /refa foo (#1064)
            Assert.Empty(_sentChunks);
        }

        [Theory]
        [InlineData("/fish", CliActionId.Fish, 0u)]
        [InlineData("/sprint", CliActionId.Sprint, 0u)]
        [InlineData("/dig", CliActionId.ChocoboDig, 0u)]
        [InlineData("/blockaid on", CliActionId.Blockaid, 1u)]
        public async Task ExecuteCommand_SelfActions_TargetThePlayer(string input, CliActionId action, uint param)
        {
            var res = await _actionService.ExecuteCommandAsync(input);

            Assert.True(res.Success);
            byte[] packet = Assert.Single(_sentChunks);
            Assert.Equal((ushort)action, ActionIdOf(packet));
            Assert.Equal(0x01020304u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
            Assert.Equal(10, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8, 2)));
            Assert.Equal(param, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12, 4)));
        }

        private static ushort ActionIdOf(byte[] packet) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(10, 2));

        [Fact]
        public async Task ExecuteCommand_Attack_WithoutTarget_SendsAndPrintsNothing()
        {
            _actionService.ClearTarget();
            var res = await _actionService.ExecuteCommandAsync("/attack");

            // Retail prints nothing for /attack with nothing targeted (#1015).
            Assert.False(res.Success);
            Assert.Equal(string.Empty, res.Message);
            Assert.Empty(_sentChunks);
        }

        [Fact]
        public async Task ExecuteCommand_Disengage_SendsAttackOff()
        {
            var res = await _actionService.ExecuteCommandAsync("/attackoff");

            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message); // retail prints nothing (#1015)
            Assert.NotEmpty(_sentChunks);
            Assert.Equal(28, _sentChunks[0].Length);
        }

        /// <summary>
        /// #1306, retail on local LSB with a packet log (2026-12-14): a bare <c>/attack</c> toggles, so engaged it sends
        /// attack-off naming the player, as <c>/attack off</c> does; <c>/attack on</c> engaged sends attack again.
        /// </summary>
        [Theory]
        [InlineData("/attack", CliActionId.AttackOff)]
        [InlineData("/a", CliActionId.AttackOff)]
        [InlineData("/attack off", CliActionId.AttackOff)]
        [InlineData("/attack on", CliActionId.Attack)]
        public async Task ExecuteCommand_AttackSubcommands_WhileEngaged(string input, CliActionId action)
        {
            EngageHare();
            var res = await _actionService.ExecuteCommandAsync(input);

            Assert.True(res.Success);
            byte[] packet = Assert.Single(_sentChunks);
            Assert.Equal((ushort)action, ActionIdOf(packet));
            uint expectedId = action == CliActionId.AttackOff ? 0x01020304u : 0x02020202u;
            Assert.Equal(expectedId, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
        }

        [Fact]
        public async Task ExecuteCommand_BareAttack_NotEngaged_EngagesTheTarget()
        {
            _actionService.SetTargetByServerId(0x02020202);
            await _actionService.ExecuteCommandAsync("/attack");

            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(Assert.Single(_sentChunks)));
        }

        [Fact]
        public async Task ExecuteCommand_Cast_SendsMagicRequest()
        {
            _actionService.SetTargetByName("Forest_Hare");
            var res = await _actionService.ExecuteCommandAsync("/magic 1");

            Assert.True(res.Success);
            Assert.NotEmpty(_sentChunks);
            Assert.Equal(28, _sentChunks[0].Length);
        }

        [Fact]
        public async Task ExecuteCommand_MoveTo_AllowAll_UpdatesPositionAndSendsPacket()
        {
            var res = await _actionService.ExecuteCommandAsync("/moveto 55.5 12.3 88.0");

            Assert.True(res.Success);
            Assert.Contains("Locomotion updated", res.Message);
            Assert.NotEmpty(_sentChunks);
            // Pos packet (0x015) is 32 bytes
            Assert.Equal(32, _sentChunks[0].Length);
        }

        /// <summary>
        /// #723: the main target's index is what C2S 0x015 sends as facetarget, so the server sees the target, not the player.
        /// </summary>
        [Fact]
        public void SetTarget_RecordsTheTargetIndexForThePositionPacket_AndClearingResetsIt()
        {
            Assert.Equal(0, _localPlayer.MainTargetIndex);

            _actionService.SetTargetByName("Forest_Hare");
            Assert.Equal(25, _localPlayer.MainTargetIndex);

            _actionService.ClearTarget();
            Assert.Equal(0, _localPlayer.MainTargetIndex);
        }

        /// <summary>#1020: the player's own head turns toward its main target, as other clients turn it.</summary>
        [Fact]
        public void SetTarget_TurnsThePlayersOwnHeadTowardIt()
        {
            Assert.True(_world.TryGetByServerId(0x01020304, out var self));

            _actionService.SetTargetByName("Forest_Hare");
            Assert.Equal(25, self!.FaceTargetIndex);

            _actionService.ClearTarget();
            Assert.Equal(0, self.FaceTargetIndex);
        }

        [Fact]
        public void TargetDespawning_ResetsTheTargetIndexForThePositionPacket()
        {
            _actionService.SetTargetByName("Forest_Hare");
            _world.RemoveEntity(0x02020202);

            Assert.Equal(0, _localPlayer.MainTargetIndex);
        }

        [Fact]
        public async Task ExecuteCommand_MoveTo_SendsTheMainTargetAsFaceTarget()
        {
            _actionService.SetTargetByName("Forest_Hare");

            var res = await _actionService.ExecuteCommandAsync("/moveto 55.5 12.3 88.0");

            Assert.True(res.Success);
            byte[] pos = _sentChunks.Find(c => (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(c) & 0x1FF) == 0x015)!;
            Assert.Equal(0, pos[21]);
            Assert.Equal(25, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pos.AsSpan(22, 2)));
        }

        [Fact]
        public async Task ExecuteCommand_MoveTo_TakesTheServerOrderWithHeightSecond()
        {
            // #496: x, height, y, as !pos takes it and /pos prints it.
            await _actionService.ExecuteCommandAsync("/moveto 124.12 -5.69 -588.277");

            Assert.True(_world.TryGetByServerId(0x01020304, out var player));
            // Internal Y is height, internal Z is the display Y.
            Assert.Equal(new Vector3(124.12f, -5.69f, -588.277f), player!.Position);
        }

        [Fact]
        public async Task ExecuteCommand_MoveTo_WithoutHeightKeepsTheCurrentHeight()
        {
            await _actionService.ExecuteCommandAsync("/moveto 30 40");

            Assert.True(_world.TryGetByServerId(0x01020304, out var player));
            Assert.Equal(new Vector3(30f, 5f, 40f), player!.Position);
        }

        [Fact]
        public async Task ExecuteCommand_MoveTo_UnderscoreForHeightKeepsTheCurrentHeight()
        {
            await _actionService.ExecuteCommandAsync("/moveto 30 _ 40");

            Assert.True(_world.TryGetByServerId(0x01020304, out var player));
            Assert.Equal(new Vector3(30f, 5f, 40f), player!.Position);
        }

        [Fact]
        public async Task ExecuteCommand_MoveTo_MovementRestricted_BlocksSyntheticMovement()
        {
            _profile.Restrict(FeatureRestrictions.Movement);
            var res = await _actionService.ExecuteCommandAsync("/moveto 55.5 12.3 88.0");

            Assert.False(res.Success);
            Assert.Contains("blocked by server feature restrictions (Movement)", res.Message);
            Assert.Empty(_sentChunks);
        }

        [Fact]
        public async Task ExecuteCommand_ServerCommand_SendsSayPacket()
        {
            var res = await _actionService.ExecuteCommandAsync("!pos");

            Assert.True(res.Success);
            Assert.Contains("Sent server command", res.Message);
            Assert.NotEmpty(_sentChunks);
        }

        [Fact]
        public async Task ExecuteCommand_Jump_SendsJumpPacket()
        {
            var res = await _actionService.ExecuteCommandAsync("/jump");

            Assert.True(res.Success);
            Assert.NotEmpty(_sentChunks);
            // 0x11D Jump is 12 bytes
            Assert.Equal(12, _sentChunks[0].Length);
        }

        [Fact]
        public async Task MoveToAsync_FiresLocalPlayerMovedEventAndUpdatesWorldState()
        {
            Vector3? movedPos = null;
            byte? movedDir = null;
            _actionService.LocalPlayerMoved += (pos, dir) =>
            {
                movedPos = pos;
                movedDir = dir;
            };

            var targetPos = new Vector3(12.5f, 3.4f, 56.7f);
            var res = await _actionService.MoveToAsync(targetPos);

            Assert.True(res.Success);
            Assert.NotNull(movedPos);
            Assert.Equal(targetPos, movedPos.Value);
            Assert.True(_world.TryGetByServerId(_localPlayer.ServerId, out var localEnt));
            Assert.Equal(targetPos, localEnt!.Position);
        }

        [Fact]
        public async Task ExecuteCommand_TargetHexServerId_TargetsEntity()
        {
            var target = new WorldEntity(0x01020304, 88, EntityType.Monster)
            {
                Name = "Goblin_Smithy"
            };
            _world.UpsertEntity(target);

            var res = await _actionService.ExecuteCommandAsync("/target 0x01020304");

            Assert.True(res.Success);
            Assert.Equal(string.Empty, res.Message);
            Assert.NotNull(_actionService.CurrentTarget);
            Assert.Equal(0x01020304u, _actionService.CurrentTarget!.ServerId);
        }

        [Fact]
        public void NearbySummary_DisplaysUnknown_WhenNameIsMissing()
        {
            var nameless = new WorldEntity(0x5555, 12, EntityType.Player)
            {
                Name = "",
                Position = new Vector3(5, 0, 5),
                Hpp = 100
            };
            _world.UpsertEntity(nameless);

            string summary = _actionService.GetNearbySummary(50f);
            Assert.Contains("<Unknown>", summary);
            Assert.Contains("HP: 100%", summary);
        }

        [Fact]
        public async Task ExecuteCommand_Help_ListsCommands_FilteredByPolicy()
        {
            var resAllow = await _actionService.ExecuteCommandAsync("/commands");
            Assert.True(resAllow.Success);
            Assert.Contains("[Restrictions: None]", resAllow.Message);
            Assert.Contains("/pos", resAllow.Message);
            Assert.Contains("/moveto", resAllow.Message);

            _profile.Restrict(FeatureRestrictions.Movement);
            var resVanilla = await _actionService.ExecuteCommandAsync("/commands");
            Assert.True(resVanilla.Success);
            Assert.Contains("[Restrictions: Movement]", resVanilla.Message);
            Assert.Contains("/pos", resVanilla.Message);
            Assert.DoesNotContain("/moveto", resVanilla.Message);
        }

        [Fact]
        public async Task ExecuteCommand_Help_SpecificCommand_ReflectsPolicy()
        {
            var resAllow = await _actionService.ExecuteCommandAsync("/commands moveto");
            Assert.True(resAllow.Success);
            Assert.Contains("Usage: /moveto", resAllow.Message);

            _profile.Restrict(FeatureRestrictions.Movement);
            var resVanilla = await _actionService.ExecuteCommandAsync("/commands moveto");
            Assert.True(resVanilla.Success);
            Assert.Contains("blocked by server feature restrictions (Movement)", resVanilla.Message);
        }

        [Fact]
        public async Task ExecuteCommand_GmHelp_NonGm_ReturnsYouAreNotAGm()
        {
            _localPlayer.GmLevel = 0;
            var res = await _actionService.ExecuteCommandAsync("/gmhelp");

            Assert.False(res.Success); // Warn result
            Assert.Equal("You are not a GM.", res.Message);

            var resCmds = await _actionService.ExecuteCommandAsync("/gmcommands");
            Assert.Equal("You are not a GM.", resCmds.Message);

            var resHelpGm = await _actionService.ExecuteCommandAsync("/commands gm");
            Assert.Equal("You are not a GM.", resHelpGm.Message);
        }

        [Fact]
        public async Task ExecuteCommand_GmHelp_GmPlayer_ListsGmCommands()
        {
            _localPlayer.GmLevel = 1;
            var res = await _actionService.ExecuteCommandAsync("/gmhelp");

            Assert.True(res.Success);
            Assert.Contains("--- Game Master (GM) Commands", res.Message);
            Assert.Contains("!pos", res.Message);
            Assert.Contains("!goto", res.Message);
            Assert.Contains("!zone", res.Message);
            Assert.Contains("!god", res.Message);
        }

        [Theory]
        [InlineData("/moveto 55.5 12.3 88.0")]
        [InlineData("/moveto 55.5, 12.3, 88.0")]
        [InlineData("/moveto (55.5, 12.3, 88.0)")]
        [InlineData("/moveto Pos: (55.5, 12.3, 88.0)")]
        [InlineData("/moveto X=55.5, Height=12.3, Y=88.0")]
        public async Task ExecuteCommand_MoveTo_VariousCoordinateFormats_ParsesSuccessfully(string cmd)
        {
            var res = await _actionService.ExecuteCommandAsync(cmd);

            Assert.True(res.Success);
            Assert.Contains("X=55.50, Height=12.30, Y=88.00", res.Message);
        }
    

        [Theory]
        [InlineData("/lockstyle", LockstyleMode.Query)]
        [InlineData("/lockstyle on", LockstyleMode.Enable)]
        [InlineData("/lockstyle OFF", LockstyleMode.Disable)]
        [InlineData("/lockstyle maybe", LockstyleMode.Query)] // retail takes any other word as none (#1064)
        [InlineData("/lockstyleset", LockstyleMode.Enable)]
        public async Task ExecuteCommand_Lockstyle_Sends0x053WithRetailMode(string input, LockstyleMode mode)
        {
            _actionService.InventoryModule = new InventoryPacketModule(new InventoryState(), _localPlayer, (mem, _) =>
            {
                _sentChunks.Add(mem.ToArray());
                return Task.CompletedTask;
            });

            var result = await _actionService.ExecuteCommandAsync(input);

            Assert.True(result.Success);
            Assert.Equal(string.Empty, result.Message); // only the server's line prints (#1063)
            byte[] packet = Assert.Single(_sentChunks);
            Assert.True(PacketHeader.TryParse(packet, out var header));
            Assert.Equal(0x053, header.PacketId);
            Assert.Equal(0, packet[4]); // no items
            Assert.Equal((byte)mode, packet[5]);
        }

        [Theory]
        [InlineData(1, LockstyleMode.Enable, StyleLockStatus.On)]
        [InlineData(0, LockstyleMode.Disable, StyleLockStatus.Off)]
        public void ConfigStyleLock_ChangedByThePlayer_Sends0x053(int value, LockstyleMode mode, StyleLockStatus status)
        {
            var settings = new StockUiSettings();
            settings.SetValue(StockUiSettingKey.StyleLock, 1 - value); // the stored value before the change; sends before the module exists are dropped
            _actionService.UiSettings = settings;
            _actionService.InventoryModule = new InventoryPacketModule(new InventoryState(), _localPlayer, (mem, _) =>
            {
                _sentChunks.Add(mem.ToArray());
                return Task.CompletedTask;
            });

            settings.SetValue(StockUiSettingKey.StyleLock, value);

            byte[] packet = Assert.Single(_sentChunks);
            Assert.True(PacketHeader.TryParse(packet, out var header));
            Assert.Equal(0x053, header.PacketId);
            Assert.Equal((byte)mode, packet[5]);
            Assert.Equal(status, _actionService.StyleLock);
        }

        [Fact]
        public void ConfigStyleLock_LoadedFromTheSavedFile_SendsNothing()
        {
            _actionService.InventoryModule = new InventoryPacketModule(new InventoryState(), _localPlayer, (mem, _) =>
            {
                _sentChunks.Add(mem.ToArray());
                return Task.CompletedTask;
            });
            string path = Path.Combine(Path.GetTempPath(), $"gordian-style-lock-{Guid.NewGuid():N}.json");
            try
            {
                File.WriteAllText(path, "{\"Values\":{\"StyleLock\":1}}");
                _actionService.UiSettings = StockUiSettings.LoadOrDefault(path);
            }
            finally
            {
                File.Delete(path);
            }

            Assert.Empty(_sentChunks);
        }

        /// <summary><c>/lockstyleset 3</c> with no equipment sets loaded sends nothing (#1480).</summary>
        [Theory]
        [InlineData("/lockstyleset 3")]
        public async Task ExecuteCommand_Lockstyle_AnEmptySetSendsNothing(string input)
        {
            _actionService.InventoryModule = new InventoryPacketModule(new InventoryState(), _localPlayer, (mem, _) =>
            {
                _sentChunks.Add(mem.ToArray());
                return Task.CompletedTask;
            });

            var result = await _actionService.ExecuteCommandAsync(input);

            Assert.True(result.Success);
            Assert.Empty(_sentChunks);
        }

        [Fact]
        public async Task MarkKeyItemSeen_UsesLocalPlayerIndex()
        {
            var progression = new ProgressionState();
            var acquired = new uint[16];
            acquired[0] = 1u << 5;
            progression.UpdateKeyItems(0, acquired, new uint[16]);
            _actionService.ProgressionModule = new ProgressionPacketModule(progression, _localPlayer, (mem, _) =>
            {
                _sentChunks.Add(mem.ToArray());
                return Task.CompletedTask;
            });

            Assert.True(await _actionService.MarkKeyItemSeenAsync(5));

            byte[] packet = Assert.Single(_sentChunks);
            Assert.Equal(0x064, PacketHeader.TryParse(packet, out var header) ? header.PacketId : 0);
            Assert.Equal(10, BitConverter.ToUInt16(packet, 72)); // TestPlayer's target index
        }

        private void EngageHare()
        {
            _actionService.SetTargetByServerId(0x02020202);
            _combatState.Engage(0x02020202, 25);
        }

        private void SendServerStatus(byte status)
        {
            var payload = new byte[0x60];
            payload[44] = status;
            _localPlayer.UpdateFromCharStatus(new S2C_0x037_CharStatus(payload));
        }

        [Fact]
        public void EngagedTargetDies_EndsEngagementAndDropsTarget()
        {
            EngageHare();
            Assert.True(_world.TryGetByServerId(0x02020202, out var hare));

            hare!.Hpp = 0;
            hare.AnimationState = 3;
            _world.UpsertEntity(hare);

            Assert.False(_combatState.IsEngaged);
            Assert.Null(_actionService.CurrentTarget);
            Assert.Empty(_sentChunks); // the server already ended it: no disengage request
        }

        /// <summary>
        /// #710: the engaged worm burrows (TargetOff). Retail sends C2S 0x01A attack-off naming itself, sheathes and drops the
        /// target, so the next target is a fresh engage rather than a switch the server ignores.
        /// </summary>
        [Fact]
        public async Task EngagedTargetTurnsTargetOff_SendsAttackOffNamingSelf_EndsEngagementAndDropsTarget()
        {
            EngageHare();
            Assert.True(_world.TryGetByServerId(0x02020202, out var worm));

            worm!.IsTargetOff = true;
            _world.UpsertEntity(worm);

            Assert.False(_combatState.IsEngaged);
            Assert.Null(_actionService.CurrentTarget);
            Assert.False(_actionService.IsLockedOn);
            byte[] packet = Assert.Single(_sentChunks);
            Assert.Equal((ushort)CliActionId.AttackOff, ActionIdOf(packet));
            Assert.Equal(0x01020304u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
            Assert.Equal(10, System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8, 2)));

            // Further updates of the burrowed worm send nothing more; a new monster is engaged afresh.
            worm.IsHidden = true;
            _world.UpsertEntity(worm);
            Assert.Single(_sentChunks);
            _world.UpsertEntity(new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Wild_Rabbit", Hpp = 100 });
            await _actionService.ExecuteCommandAsync("/attack Wild_Rabbit");
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(_sentChunks[^1]));
        }

        /// <summary>
        /// #710: retail lets go of a merely selected target that turns untargetable or hidden with the same attack-off; the
        /// client does the same for SleepFlag and auto-target only, which take it out of targeting too (#334).
        /// </summary>
        [Theory]
        [InlineData("targetOff")]
        [InlineData("hidden")]
        [InlineData("sleeping")]
        [InlineData("autoTargetOnly")]
        public void SelectedTargetTurnsUntargetable_SendsAttackOffAndDropsTarget(string flag)
        {
            _actionService.SetTargetByServerId(0x02020202);
            Assert.True(_world.TryGetByServerId(0x02020202, out var worm));

            worm!.IsTargetOff = flag == "targetOff";
            worm.IsHidden = flag == "hidden";
            worm.IsSleeping = flag == "sleeping";
            worm.IsAutoTargetOnly = flag == "autoTargetOnly";
            _world.UpsertEntity(worm);

            Assert.Null(_actionService.CurrentTarget);
            Assert.Equal((ushort)CliActionId.AttackOff, ActionIdOf(Assert.Single(_sentChunks)));
        }

        /// <summary>
        /// #1287: an NPC only S2C 0x077 shows (LandSandBoat's Tales' Beginning, hidden by AutoPartyFlag) is talked to like
        /// any other, and is let go when the server's next list no longer names it.
        /// </summary>
        [Fact]
        public async Task NpcShownByTheServersList_IsTalkedTo_AndLetGoWhenHiddenAgain()
        {
            var book = new WorldEntity(17809554, 0x112, EntityType.Npc) { Name = "Tales' Beginning", Hpp = 100, IsAutoTargetOnly = true, Position = new Vector3(12.0f, 5.0f, 20.0f) };
            _world.UpsertEntity(book);
            _world.SetShownEntities([17809554u]);
            _actionService.SetTargetByServerId(17809554);

            await _actionService.TalkToTargetAsync();
            byte[] packet = Assert.Single(_sentChunks);
            Assert.Equal((ushort)CliActionId.Talk, ActionIdOf(packet));
            Assert.Equal(17809554u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));

            _world.SetShownEntities([]);
            Assert.Null(_actionService.CurrentTarget);
            Assert.Single(_sentChunks);
        }

        /// <summary>An engaged target taking part in the running event that turns TargetOff is kept, and nothing is sent.</summary>
        [Fact]
        public void EngagedTargetInTheRunningEventTurnsTargetOff_IsKept()
        {
            EngageHare();
            Assert.True(_world.TryGetByServerId(0x02020202, out var hare));

            hare!.IsInEvent = true;
            hare.IsTargetOff = true;
            _world.UpsertEntity(hare);

            Assert.True(_combatState.IsEngaged);
            Assert.NotNull(_actionService.CurrentTarget);
            Assert.Empty(_sentChunks);
        }

        /// <summary>
        /// Fighting one monster with another selected: the selected one turning untargetable drops only the selection; an
        /// attack-off would end the fight too.
        /// </summary>
        [Fact]
        public void SelectedTargetTurnsTargetOffWhileFightingAnother_DropsOnlyTheSelection()
        {
            var worm = new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Tunnel_Worm", Hpp = 100 };
            _world.UpsertEntity(worm);
            EngageHare();
            _actionService.SetTargetByServerId(0x02020203);

            worm.IsTargetOff = true;
            _world.UpsertEntity(worm);

            Assert.Null(_actionService.CurrentTarget);
            Assert.True(_combatState.IsEngaged);
            Assert.Equal(0x02020202u, _combatState.TargetServerId);
            Assert.Empty(_sentChunks);
        }

        /// <summary>The engaged monster burrowing ends the fight but keeps another selected target.</summary>
        [Fact]
        public void EngagedTargetTurnsTargetOffWithAnotherSelected_KeepsTheSelection()
        {
            var rabbit = new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Wild_Rabbit", Hpp = 100 };
            _world.UpsertEntity(rabbit);
            EngageHare();
            _actionService.SetTargetByServerId(0x02020203);
            Assert.True(_world.TryGetByServerId(0x02020202, out var worm));

            worm!.IsTargetOff = true;
            _world.UpsertEntity(worm);

            Assert.False(_combatState.IsEngaged);
            Assert.Same(rabbit, _actionService.CurrentTarget);
            Assert.Equal((ushort)CliActionId.AttackOff, ActionIdOf(Assert.Single(_sentChunks)));
        }

        /// <summary>A selected entity whose updates carry 0 % HP (an NPC) and that turns TargetOff is still let go.</summary>
        [Fact]
        public void SelectedNpcWithZeroHpTurnsTargetOff_IsDropped()
        {
            var npc = new WorldEntity(0x01064100, 256, EntityType.Npc) { Name = "Door", Hpp = 0 };
            _world.UpsertEntity(npc);
            _actionService.SetTargetByServerId(0x01064100);

            npc.IsTargetOff = true;
            _world.UpsertEntity(npc);

            Assert.Null(_actionService.CurrentTarget);
            Assert.Empty(_sentChunks);
        }

        /// <summary>
        /// #710 round 5: a selected Treasure Casket (an NPC) turning TargetOff is dropped without an attack-off; the client sent
        /// one, though it was neither engaged nor on a monster.
        /// </summary>
        [Fact]
        public void SelectedNpcTurnsTargetOff_IsDroppedWithoutAttackOff()
        {
            var casket = new WorldEntity(0x0107428D, 653, EntityType.Npc) { Name = "Treasure_Casket", Hpp = 100 };
            _world.UpsertEntity(casket);
            _actionService.SetTargetByServerId(0x0107428D);

            casket.IsTargetOff = true;
            _world.UpsertEntity(casket);

            Assert.Null(_actionService.CurrentTarget);
            Assert.Empty(_sentChunks);
        }

        /// <summary>
        /// The maintainer's retail check with a second character (2026-12-01): a selected player under a GM <c>!hide</c>
        /// (HideFlag) is dropped, and nothing is sent; under the Invisible spell (InvisFlag) the target stays.
        /// </summary>
        [Fact]
        public void SelectedPlayerUnderHide_IsDroppedWithoutAttackOff_UnderInvisible_IsKept()
        {
            var friend = new WorldEntity(0x01030303, 11, EntityType.Player) { Name = "Tarudrake", Hpp = 100 };
            _world.UpsertEntity(friend);
            _actionService.SetTargetByServerId(0x01030303);

            friend.IsInvisible = true;
            _world.UpsertEntity(friend);
            Assert.Same(friend, _actionService.CurrentTarget);

            friend.IsHidden = true;
            _world.UpsertEntity(friend);
            Assert.Null(_actionService.CurrentTarget);
            Assert.Empty(_sentChunks);
        }

        /// <summary>
        /// #710 round 5: fighting a monster with a spell's sub-target cursor moved onto a Tunnel Worm, the worm burrows. The
        /// cursor is cancelled and the target window goes back to the main target; the fight goes on and nothing is sent.
        /// </summary>
        [Fact]
        public void SubTargetOnAnotherMonsterThatBurrows_IsCancelled_BackToTheMainTarget()
        {
            var worm = new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Tunnel_Worm", Position = new Vector3(14.0f, 5.0f, 21.0f), Hpp = 100 };
            _world.UpsertEntity(worm);
            EngageHare();
            Assert.True(_actionService.BeginSubTarget("Thunder", ActionTargetFlags.Enemy, _ => Task.FromResult(PlayerActionResult.Ok("cast"))).Success);
            Assert.True(_actionService.MoveSubTarget(0x02020203));
            Assert.Same(worm, _actionService.DisplayedTarget);

            worm.IsTargetOff = true;
            _world.UpsertEntity(worm);

            Assert.Null(_actionService.SubTargeting);
            Assert.Equal(0x02020202u, _actionService.DisplayedTarget?.ServerId);
            Assert.True(_combatState.IsEngaged);
            Assert.Empty(_sentChunks);
        }

        /// <summary>
        /// The sub-target cursor on the selected monster itself: the monster burrowing cancels the cursor and lets go of the
        /// target, with the attack-off retail sends for a selected worm.
        /// </summary>
        [Fact]
        public void SubTargetOnTheSelectedMonsterThatBurrows_IsCancelled_AndTheTargetLetGo()
        {
            _actionService.SetTargetByServerId(0x02020202);
            Assert.True(_actionService.BeginSubTarget("Thunder", ActionTargetFlags.Enemy, _ => Task.FromResult(PlayerActionResult.Ok("cast"))).Success);
            Assert.True(_world.TryGetByServerId(0x02020202, out var worm));
            Assert.Same(worm, _actionService.SubTargeting?.Current);

            worm!.IsHidden = true;
            _world.UpsertEntity(worm);

            Assert.Null(_actionService.SubTargeting);
            Assert.Null(_actionService.CurrentTarget);
            Assert.Null(_actionService.DisplayedTarget);
            Assert.False(_actionService.IsLockedOn);
            Assert.Equal((ushort)CliActionId.AttackOff, ActionIdOf(Assert.Single(_sentChunks)));
        }

        /// <summary>Another entity turning untargetable, or the one under the cursor turning invisible, keeps the cursor.</summary>
        [Fact]
        public void SubTarget_KeptWhenAnotherEntityOrInvisibilityChanges()
        {
            var worm = new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Tunnel_Worm", Hpp = 100 };
            _world.UpsertEntity(worm);
            _actionService.SetTargetByServerId(0x02020202);
            Assert.True(_actionService.BeginSubTarget("Thunder", ActionTargetFlags.Enemy, _ => Task.FromResult(PlayerActionResult.Ok("cast"))).Success);

            worm.IsTargetOff = true;
            _world.UpsertEntity(worm);
            Assert.True(_world.TryGetByServerId(0x02020202, out var hare));
            hare!.IsInvisible = true;
            _world.UpsertEntity(hare);

            Assert.Same(hare, _actionService.SubTargeting?.Current);
            Assert.Empty(_sentChunks);
        }

        /// <summary>#710: the attack-off failing to send (a lost connection) still ends the engagement and drops the target.</summary>
        [Fact]
        public void EngagedTargetTurnsTargetOff_WhenTheSendFails_StillLetsGo()
        {
            EngageHare();
            Assert.True(_world.TryGetByServerId(0x02020202, out var worm));
            _sendFails = true;

            worm!.IsTargetOff = true;
            _world.UpsertEntity(worm);

            Assert.False(_combatState.IsEngaged);
            Assert.Null(_actionService.CurrentTarget);
            Assert.Empty(_sentChunks);
        }

        /// <summary>An unrelated monster turning untargetable sends nothing.</summary>
        [Fact]
        public void OtherMonsterTurnsTargetOff_SendsNothing()
        {
            _world.UpsertEntity(new WorldEntity(0x02020203, 26, EntityType.Monster) { Name = "Tunnel_Worm", Hpp = 100, IsTargetOff = true });
            Assert.Empty(_sentChunks);
        }

        [Fact]
        public void EngagedTargetDespawns_EndsEngagementAndDropsTarget()
        {
            EngageHare();

            _world.RemoveEntity(0x02020202);

            Assert.False(_combatState.IsEngaged);
            Assert.Null(_actionService.CurrentTarget);
        }

        [Fact]
        public void ServerEndsBattleStatus_EndsEngagementAndDropsTarget()
        {
            EngageHare();
            SendServerStatus(1);
            Assert.True(_combatState.IsEngaged);

            SendServerStatus(0);

            Assert.False(_combatState.IsEngaged);
            Assert.Null(_actionService.CurrentTarget);
        }

        /// <summary>
        /// #1306, retail on local LSB with a packet log (2026-12-14): after the player's own disengage the target stays, so
        /// <c>/attack on</c> attacks it again, and the engaged command menu closes.
        /// </summary>
        [Theory]
        [InlineData("/attack off")]
        [InlineData("/attack")]
        [InlineData("/attackoff")]
        public async Task OwnDisengage_KeepsTheTarget(string input)
        {
            EngageHare();
            SendServerStatus(1);
            _actionService.Menus.Library = Gordian.Engine.Tests.Ui.StockUiMenuControllerTests.SyntheticLibrary();
            Assert.True(_actionService.OpenTargetCommandMenu());
            Assert.True(_actionService.Menus.CommandMenuTarget?.Engaged);

            await _actionService.ExecuteCommandAsync(input);
            SendServerStatus(0);

            Assert.False(_combatState.IsEngaged);
            Assert.Equal(0x02020202u, _actionService.CurrentTarget?.ServerId);
            Assert.Null(_actionService.Menus.CommandMenuTarget); // the engaged command menu closes (PR #1334 review)
            await _actionService.ExecuteCommandAsync("/attack on");
            Assert.Equal((ushort)CliActionId.Attack, ActionIdOf(_sentChunks[^1]));
        }

        [Fact]
        public void StatusWithoutPriorBattle_DoesNotEndAFreshEngagement()
        {
            // An engagement already recorded locally while the server's status is idle: a stale idle status must not undo it.
            EngageHare();

            SendServerStatus(0);

            Assert.True(_combatState.IsEngaged);
            Assert.NotNull(_actionService.CurrentTarget);
        }

        [Fact]
        public void SelectedTargetDiesWhileNotEngaged_KeepsTarget_ButDespawnDropsIt()
        {
            _actionService.SetTargetByServerId(0x02020202);
            Assert.True(_world.TryGetByServerId(0x02020202, out var hare));

            hare!.Hpp = 0;
            _world.UpsertEntity(hare);
            Assert.NotNull(_actionService.CurrentTarget);

            _world.RemoveEntity(0x02020202);
            Assert.Null(_actionService.CurrentTarget);
        }

        /// <summary>
        /// #517: zoning clears the target (and so its window, cursor and tag). The world is emptied on every zone change, with
        /// no despawn per entity, so the target must go with it.
        /// </summary>
        [Fact]
        public void ZoneChangeClearsTheTarget()
        {
            var changes = new List<WorldEntity?>();
            _actionService.SetTargetByServerId(0x02020202);
            Assert.NotNull(_actionService.CurrentTarget);
            _actionService.TargetChanged += changes.Add;

            _world.Clear();

            Assert.Null(_actionService.CurrentTarget);
            Assert.False(_actionService.IsLockedOn);
            Assert.Equal(new WorldEntity?[] { null }, changes);
            _world.Clear();                         // nothing targeted: no further change
            Assert.Single(changes);
        }

        /// <summary>
        /// #327: a selected monster entering the death status (server status 3, as LandSandBoat's CDeathState sends it) is
        /// dropped as the target, as retail does; so is one the server turns TargetOff (#334).
        /// </summary>
        [Fact]
        public void SelectedMonsterDiesOrTurnsTargetOff_DropsTarget()
        {
            _actionService.SetTargetByServerId(0x02020202);
            Assert.True(_world.TryGetByServerId(0x02020202, out var hare));

            hare!.Hpp = 0;
            hare.AnimationState = WorldEntity.StatusDead;
            _world.UpsertEntity(hare);
            Assert.Null(_actionService.CurrentTarget);

            hare.Hpp = 100;
            hare.AnimationState = 0;
            _actionService.SetTargetByServerId(0x02020202);
            Assert.NotNull(_actionService.CurrentTarget);
            hare.IsTargetOff = true;
            _world.UpsertEntity(hare);
            Assert.Null(_actionService.CurrentTarget);
        }

        [Fact]
        public void AnchorCommand_TogglesAndReportsServerLock()
        {
            Assert.False(_actionService.Knockback.AnchorRequested);

            var on = _actionService.ApplyAnchorCommand("on");
            Assert.True(_actionService.Knockback.IsAnchored(_profile));
            Assert.Contains("on", on.Message);

            _actionService.ApplyAnchorCommand("");
            Assert.False(_actionService.Knockback.AnchorRequested);

            _profile.Restrict(FeatureRestrictions.KnockbackOverride);
            var locked = _actionService.ApplyAnchorCommand("on");
            Assert.False(_actionService.Knockback.IsAnchored(_profile));
            Assert.Contains("server", locked.Message);

            Assert.Contains("Usage", _actionService.ApplyAnchorCommand("sideways").Message);
        }
        [Fact]
        public void ActionFreezeCommand_ParsesLikeCollision_TogglesBySource_AndReportsServerLock()
        {
            const Gordian.Core.Animation.ActionFreezeSource None = Gordian.Core.Animation.ActionFreezeSource.None,
                Engage = Gordian.Core.Animation.ActionFreezeSource.Engage, All = Gordian.Core.Animation.ActionFreezeSource.All;
            Assert.Equal(None, _actionService.ActionFreeze.IgnoreRequested); // retail by default

            Assert.Contains("actions on, engage on", _actionService.ApplyActionFreezeCommand("").Message); // reports only
            Assert.Equal(None, _actionService.ActionFreeze.IgnoreRequested);

            Assert.Contains("engage off", _actionService.ApplyActionFreezeCommand("engage off").Message);
            Assert.Equal(Engage, _actionService.ActionFreeze.IgnoreRequested);
            _actionService.ApplyActionFreezeCommand("engage"); // toggles back on
            Assert.Equal(None, _actionService.ActionFreeze.IgnoreRequested);
            _actionService.ApplyActionFreezeCommand("engage");
            Assert.Equal(Engage, _actionService.ActionFreeze.IgnoreRequested);
            _actionService.ApplyActionFreezeCommand(""); // reporting changes nothing
            Assert.Equal(Engage, _actionService.ActionFreeze.IgnoreRequested);
            _actionService.ApplyActionFreezeCommand("off");
            Assert.Equal(All, _actionService.ActionFreeze.IgnoreRequested);
            _actionService.ApplyActionFreezeCommand("actions on");
            Assert.Equal(Engage, _actionService.ActionFreeze.IgnoreRequested);
            _actionService.ApplyActionFreezeCommand("all"); // one source off: toggling all keeps them all
            Assert.Equal(None, _actionService.ActionFreeze.IgnoreRequested);

            _profile.Restrict(FeatureRestrictions.ActionFreezeOverride);
            var locked = _actionService.ApplyActionFreezeCommand("off");
            Assert.Equal(None, _actionService.ActionFreeze.GetIgnored(_profile));
            Assert.Contains("actions on (server-enforced), engage on (server-enforced)", locked.Message);

            Assert.Contains("Usage", _actionService.ApplyActionFreezeCommand("sideways").Message);
        }

        [Fact]
        public void SetTargetByPartySlot_CountsTheOtherMembersInPartyOrder()
        {
            _world.UpsertEntity(new WorldEntity(0x0A, 0x0A, EntityType.Player) { Name = "Second", IsSpawned = true });
            _world.UpsertEntity(new WorldEntity(0x0B, 0x0B, EntityType.Player) { Name = "Third", IsSpawned = true });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x0B, Name = "Third", MemberNumber = 2 });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x01020304, Name = "TestPlayer", MemberNumber = 0 });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x0A, Name = "Second", MemberNumber = 1 });
            _partyState.UpsertMember(new PartyMember { ServerId = 0x0C, Name = "OtherParty", MemberNumber = 0, PartyNumber = 1 });

            Assert.True(_actionService.SetTargetByPartySlot(1));
            Assert.Equal(0x0Au, _actionService.CurrentTarget?.ServerId);
            Assert.True(_actionService.SetTargetByPartySlot(2));
            Assert.Equal(0x0Bu, _actionService.CurrentTarget?.ServerId);
            Assert.False(_actionService.SetTargetByPartySlot(3));
        }

        [Fact]
        public async Task ScreenshotGoesToTheViewportAndPrintsNothingInTheFrame()
        {
            ScreenshotRequest? taken = null;
            _actionService.ScreenshotHandler = request => { taken = request; return true; };

            var res = await _actionService.ExecuteCommandAsync("/screenshot hide noon");

            Assert.True(res.Success);
            Assert.Empty(res.Message);
            Assert.Equal(new ScreenshotRequest(true, "noon"), taken);
        }

        [Fact]
        public async Task ScreenshotWithNoViewportWarns()
        {
            var res = await _actionService.ExecuteCommandAsync("/screenshot");

            Assert.False(res.Success);
            Assert.Equal("A screenshot can't be taken right now.", res.Message);
        }
    }
}

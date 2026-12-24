// tests/Gordian.Engine.Tests/Actions/SpellAbilityUseTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Engine.Input;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Tables;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    /// <summary>/ma, /ja, /ws by name with targets, the sub-target cursor, and the Magic and Abilities windows (#240, #353).</summary>
    public class SpellAbilityUseTests
    {
        private const uint SelfId = 0x01020304, HareId = 0x02020202, FriendId = 0x01030303;
        private const ushort SelfIndex = 10, HareIndex = 25, FriendIndex = 11;

        private readonly WorldState _world = new();
        private readonly LocalPlayerState _localPlayer = new() { ServerId = SelfId };
        private readonly PartyState _party = new();
        private readonly CombatState _combat = new();
        private readonly List<byte[]> _sent = new();
        private readonly List<string> _notices = new();
        private readonly PlayerActionService _service;

        public SpellAbilityUseTests()
        {
            Task Capture(ReadOnlyMemory<byte> mem, bool urgent)
            {
                lock (_sent) _sent.Add(mem.ToArray());
                return Task.CompletedTask;
            }
            var profile = new SessionProfile();
            _service = new PlayerActionService(profile, _world, _localPlayer,
                new CombatPacketModule(_combat, _localPlayer, Capture), new ChatPacketModule(Capture),
                new PartyPacketModule(_party, Capture), new EntityPacketModule(_world, _localPlayer, Capture),
                new LifecyclePacketModule(profile, Capture), Capture)
            {
                Catalog = TestCatalog.Build(),
            };
            _service.Menus.NoticePosted += n => { lock (_notices) _notices.Add(n); };
            TestCatalog.TeachEverything(_localPlayer, JobId.RedMage, JobId.Bard);
            _world.UpsertEntity(new WorldEntity(SelfId, SelfIndex, EntityType.Player) { Name = "Gemini", Position = new Vector3(10, 5, 20) });
            _world.UpsertEntity(new WorldEntity(HareId, HareIndex, EntityType.Monster) { Name = "Forest_Hare", Position = new Vector3(15, 5, 22), Hpp = 100 });
            _world.UpsertEntity(new WorldEntity(FriendId, FriendIndex, EntityType.Player) { Name = "Tarudrake", Position = new Vector3(12, 5, 20) });
        }

        /// <summary>The last C2S 0x01A sent: (target id, target index, action, param).</summary>
        private (uint Target, ushort Index, CliActionId Action, uint Param) LastAction()
        {
            byte[] packet;
            lock (_sent) packet = _sent.Last(p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x01A);
            return (BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8)),
                (CliActionId)BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(10)), BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(12)));
        }

        private int SentCount
        {
            get
            {
                lock (_sent) return _sent.Count;
            }
        }

        private void Learn(params ushort[] spells)
        {
            var magic = new byte[128];
            foreach (ushort id in spells) magic[id >> 3] |= (byte)(1 << (id & 7));
            _localPlayer.UpdateFromMagicData(new S2C_0x0AA_MagicData(magic));
        }

        private void LearnCommands(ushort[] weaponSkills, ushort[] abilities, ushort[]? petAbilityBits = null)
        {
            var data = new byte[224];
            foreach (ushort id in weaponSkills) data[id >> 3] |= (byte)(1 << (id & 7));
            foreach (ushort id in abilities) data[64 + (id >> 3)] |= (byte)(1 << (id & 7));
            foreach (ushort bit in petAbilityBits ?? Array.Empty<ushort>()) data[128 + (bit >> 3)] |= (byte)(1 << (bit & 7));
            _localPlayer.UpdateFromCommandData(new S2C_0x0AC_CommandData(data));
        }

        /// <summary>#387: <c>&lt;recast=Provoke&gt;</c> writes the name in brackets and the time, "[Provoke] 0:00", as retail's /echo does (round 1 image-9).</summary>
        [Fact]
        public void RecastPlaceholder_WritesTheNameInBracketsAndTheTime()
        {
            Assert.Equal("[Provoke] 0:00", _service.ExpandChatTokens("<recast=Provoke>"));
            Assert.Equal("<recast=Nothing>", _service.ExpandChatTokens("<recast=Nothing>"));
        }

        [Fact]
        public async Task Trust_ByQuotedNameOnMe_CastsOnYourself()
        {
            var result = await _service.ExecuteCommandAsync("/ma \"Shantotto\" <me>");

            Assert.True(result.Success, result.Message);
            Assert.Equal((SelfId, SelfIndex, CliActionId.CastMagic, (uint)TestCatalog.Shantotto), LastAction());
        }

        /// <summary>
        /// #818: a cast, job ability or weapon skill that goes out prints nothing (retail shows only the server's lines), on
        /// yourself, a placeholder, a name or no target alike. It used to print "Casting Stone on ." with no name.
        /// </summary>
        [Fact]
        public async Task SentActions_PrintNoClientLine_WhateverTheTarget()
        {
            _service.SetTargetByName("Forest_Hare");
            _combat.Engage(HareId, HareIndex); // a weapon skill out of battle is refused (#627)
            foreach (string command in new[]
            {
                "/ma \"Cure\" <me>", "/ma Cure Tarudrake", "/ma \"Cure\" <t>", "/ma shantotto <me>",
                "/ja Berserk <me>", "/ja provoke <t>", "/ws \"Fast Blade\" <t>", "/ws Fast Blade Forest_Hare",
            })
            {
                int before = SentCount;
                var result = await _service.ExecuteCommandAsync(command);

                Assert.True(result.Success, $"{command}: {result.Message}");
                Assert.Equal(before + 1, SentCount);
                Assert.Equal(PlayerActionResultKind.Success, result.Kind);
                Assert.Equal(string.Empty, result.Message);
            }
        }

        /// <summary>
        /// #1177: <c>/check &lt;me&gt;</c> checks yourself, not the target; a placeholder that stands for nobody (no party
        /// member in slot 1, nothing claimed) checks the current target, as retail does (local LSB, 2026-12-13).
        /// </summary>
        [Theory]
        [InlineData("/check <me>", SelfId, SelfIndex)]
        [InlineData("/check <t>", HareId, HareIndex)]
        [InlineData("/check Tarudrake", FriendId, FriendIndex)]
        [InlineData("/check <p1>", HareId, HareIndex)]
        [InlineData("/check <bt>", HareId, HareIndex)]
        public async Task CheckPlaceholder_ChecksWhatItStandsFor(string command, uint id, ushort index)
        {
            _service.SetTargetByName("Forest_Hare");
            Assert.True((await _service.ExecuteCommandAsync(command)).Success);
            byte[] packet;
            lock (_sent) packet = _sent.Last(p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x0DD);
            Assert.Equal((id, index), (BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(8))));
        }

        /// <summary>
        /// #818: an action given an id and an index (a placeholder, the sub-target cursor, a menu) names the entity in the
        /// notices that keep one, rather than an empty name.
        /// </summary>
        [Fact]
        public async Task ActionsGivenAnIdAndIndex_NameTheTarget()
        {
            Assert.Equal(string.Empty, (await _service.ShootAsync(HareId, HareIndex)).Message); // retail prints only the server's lines (#1262)
            Assert.Equal((HareId, HareIndex), (LastAction().Target, LastAction().Index));
            Assert.Equal(string.Empty, (await _service.MonsterSkillAsync(5, HareId, HareIndex)).Message); // #1262
            Assert.Equal(string.Empty, (await _service.CancelBuffAsync(33)).Message); // the server's "wears off" answers it (#1262)
            Assert.Equal(string.Empty, (await _service.CheckAsync(HareId, HareIndex)).Message); // retail prints only the result (#1015)
            Assert.Equal(string.Empty, (await _service.AssistAsync(FriendId, FriendIndex)).Message); // retail prints nothing (#1063)
            Assert.Equal(string.Empty, (await _service.AssistAsync()).Message); // nothing targeted: nothing either
            Assert.Equal((FriendId, FriendIndex), (LastAction().Target, LastAction().Index));
        }

        /// <summary>
        /// #1064: retail refuses a typed action with no target with its command error, even one only you can take and with
        /// something targeted, and opens no cursor; a weapon skill out of battle gets its "only during battle" line instead.
        /// </summary>
        [Theory]
        [InlineData("/ma shantotto")]
        [InlineData("/ja Berserk")]
        [InlineData("/ma \"Cure\"")]
        [InlineData("/ja provoke")]
        [InlineData("/ma")]
        [InlineData("/ja")]
        [InlineData("/pet")]
        public async Task ActionsWithoutTarget_AreTheCommandError(string line)
        {
            _service.SetTargetByName("Forest_Hare");
            int before = SentCount;
            var refused = await _service.ExecuteCommandAsync(line);
            Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (refused.Kind, refused.Message));
            Assert.Null(_service.SubTargeting);
            Assert.Equal(before, SentCount);
        }

        /// <summary>#1064: a weapon skill with no target is "only during battle" out of battle, and the command error engaged.</summary>
        [Theory]
        [InlineData("/ws \"Fast Blade\"")]
        [InlineData("/ws")]
        [InlineData("/ws Nothing")]
        public async Task WeaponSkillWithoutTarget_IsOnlyDuringBattle_ThenTheCommandError(string line)
        {
            int before = SentCount;
            var outOfBattle = await _service.ExecuteCommandAsync(line);
            Assert.Equal((PlayerActionResultKind.Warning, PlayerActionService.OnlyDuringBattleText), (outOfBattle.Kind, outOfBattle.Message));
            _combat.Engage(HareId, HareIndex);
            Assert.Equal(PlayerActionResultKind.CommandError, (await _service.ExecuteCommandAsync(line)).Kind);
            Assert.Equal(before, SentCount);
        }

        [Fact]
        public async Task Targets_PlaceholdersNamesAndUnquotedMultiWordNames()
        {
            _service.SetTargetByName("Forest_Hare");
            _combat.Engage(HareId, HareIndex); // a weapon skill out of battle is refused (#627)
            Assert.True((await _service.ExecuteCommandAsync("/ws \"fast blade\" <t>")).Success);
            Assert.Equal((HareId, HareIndex, CliActionId.Weaponskill, (uint)TestCatalog.FastBlade), LastAction());

            Assert.True((await _service.ExecuteCommandAsync("/ws Fast Blade <t>")).Success);
            Assert.Equal((HareId, HareIndex, CliActionId.Weaponskill, (uint)TestCatalog.FastBlade), LastAction());

            // An unquoted name followed by a target name: the last word is the target.
            Assert.True((await _service.ExecuteCommandAsync("/ja provoke Forest_Hare")).Success);
            Assert.Equal((HareId, HareIndex, CliActionId.JobAbility, (uint)TestCatalog.Provoke), LastAction());

            Assert.True((await _service.ExecuteCommandAsync("/ma Cure Tarudrake")).Success);
            Assert.Equal((FriendId, FriendIndex, CliActionId.CastMagic, (uint)TestCatalog.Cure), LastAction());

            // Numbers still work.
            Assert.True((await _service.ExecuteCommandAsync("/ma 1 <me>")).Success);
            Assert.Equal((SelfId, SelfIndex, CliActionId.CastMagic, 1u), LastAction());
        }

        /// <summary>
        /// #1548: a placeholder that stands for nobody is retail's command error, with a monster targeted too, and sends nothing
        /// (retail on local LSB, 2026-12-22).
        /// </summary>
        [Theory]
        [InlineData("<bt>")]
        [InlineData("<lastst>")]
        [InlineData("<pet>")]
        [InlineData("<p1>")]
        [InlineData("<a10>")]
        [InlineData("<r>")]
        [InlineData("<scan>")]
        [InlineData("<ht>")]
        [InlineData("<ft>")]
        [InlineData("<foo>")]
        public async Task EmptyPlaceholders_AreTheCommandError(string placeholder)
        {
            _service.SetTargetByName("Forest_Hare");
            int before = SentCount;
            foreach (string command in new[] { "/ma \"Cure\" ", "/ja \"Provoke\" ", "/ra " })
            {
                var refused = await _service.ExecuteCommandAsync(command + placeholder);
                Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (refused.Kind, refused.Message));
            }
            Assert.Equal(before, SentCount);
        }

        private void Claim(uint monster, uint by)
        {
            Assert.True(_world.TryGetByServerId(monster, out var entity));
            entity!.ClaimServerId = by;
        }

        /// <summary>
        /// #1648: <c>/attack</c> and <c>/assist</c> act on whom their placeholder stands for, not on the player targeted
        /// (retail on local LSB with a packet log, 2026-12-24).
        /// </summary>
        [Theory]
        [InlineData("/attack <bt>", HareId, HareIndex, CliActionId.Attack)]
        [InlineData("/attack <BT>", HareId, HareIndex, CliActionId.Attack)]
        [InlineData("/assist <bt>", HareId, HareIndex, CliActionId.Assist)]
        [InlineData("/assist <me>", SelfId, SelfIndex, CliActionId.Assist)]
        [InlineData("/assist <t>", FriendId, FriendIndex, CliActionId.Assist)]
        public async Task AttackAndAssist_TakePlaceholders(string command, uint id, ushort index, CliActionId action)
        {
            _service.SetTargetByName("Tarudrake");
            Claim(HareId, SelfId);
            Assert.True((await _service.ExecuteCommandAsync(command)).Success);
            Assert.Equal((id, index, action, 0u), LastAction());
        }

        /// <summary>#1648: while engaged <c>/assist</c> sends and prints nothing (retail on local LSB with a packet log, 2026-12-24).</summary>
        [Theory]
        [InlineData("/assist <me>")]
        [InlineData("/assist <t>")]
        [InlineData("/assist Tarudrake")]
        public async Task Assist_WhileEngaged_SendsNothing(string command)
        {
            _service.SetTargetByName("Forest_Hare");
            _combat.Engage(HareId, HareIndex);
            int before = SentCount;
            Assert.Equal(string.Empty, (await _service.ExecuteCommandAsync(command)).Message);
            Assert.Equal(before, SentCount);
        }

        /// <summary>#1648: <c>/attack &lt;me&gt;</c> with a monster targeted is refused as an attack on yourself, and sends nothing.</summary>
        [Fact]
        public async Task AttackPlaceholder_ForSomeoneYouCannotAttack_IsRefused()
        {
            _service.SetTargetByName("Forest_Hare");
            int before = SentCount;
            var refused = await _service.ExecuteCommandAsync("/attack <me>");
            Assert.Equal((PlayerActionResultKind.Error, PlayerActionService.CannotAttackTarget), (refused.Kind, refused.Message));
            Assert.Equal(before, SentCount);
        }

        /// <summary>
        /// #1648: a placeholder that stands for nobody leaves <c>/attack</c> and <c>/assist</c> on the current target, and with
        /// nothing targeted they send and print nothing (retail on local LSB, 2026-12-24).
        /// </summary>
        [Theory]
        [InlineData("/attack <bt>", CliActionId.Attack)]
        [InlineData("/attack <p2>", CliActionId.Attack)]
        [InlineData("/attack <foo>", CliActionId.Attack)]
        [InlineData("/assist <bt>", CliActionId.Assist)]
        [InlineData("/assist <p2>", CliActionId.Assist)]
        public async Task AttackAndAssist_EmptyPlaceholder_TakesTheCurrentTarget(string command, CliActionId action)
        {
            int before = SentCount;
            Assert.Equal(string.Empty, (await _service.ExecuteCommandAsync(command)).Message);
            Assert.Equal(before, SentCount);

            _service.SetTargetByName("Forest_Hare");
            Assert.True((await _service.ExecuteCommandAsync(command)).Success);
            Assert.Equal((HareId, HareIndex, action, 0u), LastAction());
        }

        /// <summary>
        /// #1648: <c>/attack</c>, <c>/assist</c> and <c>/check</c> open the cursor for <c>&lt;st&gt;</c>: on the player you target,
        /// on yourself with a monster targeted; nothing goes out until Confirm (retail on local LSB, 2026-12-24).
        /// </summary>
        [Theory]
        [InlineData("/attack <st>", 0x01A)]
        [InlineData("/assist <st>", 0x01A)]
        [InlineData("/check <st>", 0x0DD)]
        public async Task AttackAssistAndCheck_OpenTheSubTargetCursor(string command, int packetId)
        {
            _service.SetTargetByName("Forest_Hare");
            await _service.ExecuteCommandAsync(command);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();

            _service.SetTargetByName("Tarudrake");
            int before = SentCount;
            Assert.Equal(string.Empty, (await _service.ExecuteCommandAsync(command)).Message);
            Assert.Equal(FriendId, _service.SubTargeting!.Current.ServerId);
            Assert.Equal(before, SentCount);
            Assert.True(_service.MoveSubTarget(HareId));
            await _service.ConfirmSubTargetAsync();
            byte[] packet;
            lock (_sent) packet = _sent[^1];
            Assert.Equal((packetId, HareId), (BinaryPrimitives.ReadUInt16LittleEndian(packet) & 0x1FF, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4))));
        }

        /// <summary>
        /// #1592: <c>&lt;bt&gt;</c> is a living monster you or a party member has claimed, engaged or not; an engaged monster
        /// nobody has claimed, or one a stranger has, is not it (retail on local LSB, 2026-12-22 and -23).
        /// </summary>
        [Fact]
        public void BattleTarget_IsTheMonsterYourPartyHasClaimed()
        {
            _combat.Engage(HareId, HareIndex);
            Assert.Null(_service.ResolveTargetToken("bt", out string? problem));
            Assert.NotNull(problem);
            Claim(HareId, SelfId);
            Assert.Equal(HareId, _service.ResolveTargetToken("bt", out _)?.ServerId);
            _combat.Disengage();
            Assert.Equal(HareId, _service.ResolveTargetToken("bt", out _)?.ServerId);

            Claim(HareId, FriendId);
            Assert.Null(_service.ResolveTargetToken("bt", out _));
            _party.UpsertMember(new PartyMember { ServerId = FriendId, TargetIndex = FriendIndex, Name = "Tarudrake" });
            Assert.Equal(HareId, _service.ResolveTargetToken("bt", out _)?.ServerId);

            Assert.True(_world.TryGetByServerId(HareId, out var hare));
            hare!.AnimationState = WorldEntity.StatusDead;
            Assert.Null(_service.ResolveTargetToken("bt", out _));
        }

        /// <summary>#1592: with several claimed, the lowest target index wins, whoever claimed it and whichever you are engaged on.</summary>
        [Fact]
        public void BattleTarget_WithSeveralClaimed_IsTheLowestIndex()
        {
            const uint CrabId = 0x02020203, WormId = 0x02020201;
            _party.UpsertMember(new PartyMember { ServerId = FriendId, TargetIndex = FriendIndex, Name = "Tarudrake" });
            _world.UpsertEntity(new WorldEntity(CrabId, HareIndex - 1, EntityType.Monster) { Name = "Crab", Position = new Vector3(40, 5, 20), Hpp = 100, ClaimServerId = FriendId });
            _world.UpsertEntity(new WorldEntity(WormId, HareIndex + 1, EntityType.Monster) { Name = "Worm", Position = new Vector3(10, 5, 21), Hpp = 100, ClaimServerId = SelfId });
            Claim(HareId, SelfId);
            _combat.Engage(HareId, HareIndex);
            Assert.Equal(CrabId, _service.ResolveTargetToken("bt", out _)?.ServerId);
            Claim(CrabId, 0);
            Assert.Equal(HareId, _service.ResolveTargetToken("bt", out _)?.ServerId);
        }

        /// <summary>
        /// #1592: a Trust carries its summoner as its claim on LandSandBoat, and retail takes it by index like a monster. A
        /// player's battle target is no claim.
        /// </summary>
        [Fact]
        public void BattleTarget_TakesATrustByIndex_AndNoPlayer()
        {
            const uint TrustId = 0x01FFFF03;
            Assert.True(_world.TryGetByServerId(FriendId, out var friend));
            friend!.ClaimServerId = SelfId;
            Assert.Null(_service.ResolveTargetToken("bt", out _));
            _world.UpsertEntity(new WorldEntity(TrustId, 0x702, EntityType.Trust) { Name = "Volker", Position = new Vector3(11, 5, 19), ClaimServerId = SelfId });
            Assert.Equal(TrustId, _service.ResolveTargetToken("bt", out _)?.ServerId);
            Claim(HareId, SelfId);
            Assert.Equal(HareId, _service.ResolveTargetToken("bt", out _)?.ServerId);
        }

        /// <summary>#1548: <c>/ra</c> shoots whom its placeholder stands for, opens the cursor for <c>&lt;stnpc&gt;</c>, and refuses an unknown name.</summary>
        [Fact]
        public async Task RangedAttack_TakesPlaceholders()
        {
            _service.SetTargetByName("Tarudrake");
            Claim(HareId, SelfId);
            Assert.True((await _service.ExecuteCommandAsync("/ra <bt>")).Success);
            Assert.Equal((HareId, HareIndex, CliActionId.Shoot, 0u), LastAction());

            int before = SentCount;
            Assert.Equal(PlayerActionResultKind.CommandError, (await _service.ExecuteCommandAsync("/ra Nobodyxyz")).Kind);
            await _service.ExecuteCommandAsync("/ra <stnpc>");
            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
            Assert.Equal(before, SentCount);
            await _service.ConfirmSubTargetAsync();
            Assert.Equal((HareId, HareIndex, CliActionId.Shoot, 0u), LastAction());

            // <stpt> opens on yourself, though a shot takes only monsters, and prints nothing.
            var opened = await _service.ExecuteCommandAsync("/ra <stpt>");
            Assert.Equal((true, string.Empty, SelfId), (opened.Success, opened.Message, _service.SubTargeting!.Current.ServerId));
        }

        /// <summary>#1548: a cursor with nobody to land on is retail's "You must specify a valid target.", and sends nothing.</summary>
        [Fact]
        public async Task SubTargetPlaceholder_WithNobodyAround_IsRetailsLine()
        {
            _world.RemoveEntity(HareId);
            int before = SentCount;
            var refused = await _service.ExecuteCommandAsync("/ra <stnpc>");
            Assert.Equal((PlayerActionResultKind.Warning, PlayerActionService.NoValidTargetText), (refused.Kind, refused.Message));
            Assert.Null(_service.SubTargeting);
            Assert.Equal(before, SentCount);
        }

        /// <summary>
        /// #1548: a spell or ability chosen in its window with nobody to land on says so in the Standard battle messages row, and
        /// Ranged Attack in the error pink; nothing is sent (retail on local LSB, 2026-12-22: Dia, Provoke, Ranged Attack).
        /// </summary>
        [Theory]
        [InlineData(StockUiActionType.Spell, PlayerActionService.NoValidSpellTargetText, false)]
        [InlineData(StockUiActionType.JobAbility, PlayerActionService.NoValidAbilityTargetText, false)]
        [InlineData(StockUiActionType.RangedAttack, PlayerActionService.NoValidTargetText, true)]
        public async Task MenuAction_WithNobodyAround_IsRetailsLine(StockUiActionType type, string line, bool pink)
        {
            _world.RemoveEntity(HareId);
            var system = new List<string>();
            var errors = new List<string>();
            _service.Menus.SystemPosted += system.Add;
            _service.Menus.ErrorPosted += errors.Add;
            int before = SentCount;
            var refused = await _service.Menus.ActionRequested!(new StockUiActionRequest(type, 1, "Action", ActionTargetFlags.Enemy, null));
            Assert.Equal((false, string.Empty), (refused.Success, refused.Message)); // printed already
            Assert.Equal([line], pink ? errors : system);
            Assert.Empty(pink ? system : errors);
            Assert.Null(_service.SubTargeting);
            Assert.Equal(before, SentCount);
        }

        /// <summary>
        /// #1226: the echo of a refused line keeps the target of a command that takes one, and fills in party slots and values;
        /// any other command's placeholders are all filled in. Pauses stay (retail on local LSB, 2026-12-22).
        /// </summary>
        [Theory]
        [InlineData("/ma \"Foox\" <me>", ChatCommandResultKind.CombatCast, "/ma \"Foox\" <me>")]
        [InlineData("/ja \"Foox\" <t>", ChatCommandResultKind.CombatJobAbility, "/ja \"Foox\" <t>")]
        [InlineData("/ws \"Foox\" <t>", ChatCommandResultKind.CombatWeaponskill, "/ws \"Foox\" <t>")]
        [InlineData("/item \"Foox\" <t>", ChatCommandResultKind.ItemUse, "/item \"Foox\" <t>")]
        [InlineData("/ma \"Foox\" <p0>", ChatCommandResultKind.CombatCast, "/ma \"Foox\" Gemini")]
        [InlineData("/ma \"Foox\" <tp>", ChatCommandResultKind.CombatCast, "/ma \"Foox\" 0")]
        [InlineData("/ma \"Foox\" <wait 1>", ChatCommandResultKind.CombatCast, "/ma \"Foox\" <wait 1>")]
        [InlineData("/recast <t>", ChatCommandResultKind.Recast, "/recast Forest_Hare")]
        [InlineData("/recast <me>", ChatCommandResultKind.Recast, "/recast Gemini")]
        [InlineData("/recast <wait 1>", ChatCommandResultKind.Recast, "/recast <wait 1>")]
        public void RefusedLineEcho_KeepsATargetedCommandsTarget(string line, ChatCommandResultKind command, string echo)
        {
            _service.SetTargetByName("Forest_Hare");
            Assert.Equal(echo, _service.ExpandRefusedLine(line, command));
        }

        [Fact]
        public async Task UnknownNamesAndTargets_SendNothing()
        {
            int before = SentCount;
            var unknown = await _service.ExecuteCommandAsync("/ma \"Cure XII\" <me>");
            Assert.Equal(PlayerActionResultKind.CommandError, unknown.Kind); // retail: /ma "Fooxyz" (#1064)

            // Out of battle a weapon skill is "only during battle" before its target is looked at (#627).
            var noTarget = await _service.ExecuteCommandAsync("/ws \"Fast Blade\" <t>");
            Assert.False(noTarget.Success);
            Assert.Equal(PlayerActionService.OnlyDuringBattleText, noTarget.Message);
            var nothingTargeted = await _service.ExecuteCommandAsync("/ma \"Cure\" <t>");
            Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (nothingTargeted.Kind, nothingTargeted.Message)); // #1548

            var notHere = await _service.ExecuteCommandAsync("/ma \"Cure\" Nobody");
            Assert.Equal(PlayerActionResultKind.CommandError, notHere.Kind); // retail: /ma "Cure" Nobodyxyz (#1064)
            Assert.Equal(before, SentCount);
        }

        /// <summary>
        /// #1015, #627: retail refuses a spell neither job casts at its level, a spell not learned and a job ability the
        /// character does not have with its command error, and sends nothing.
        /// </summary>
        [Fact]
        public async Task ActionsTheCharacterCannotUse_AreTheCommandError_AndSendNothing()
        {
            TestCatalog.TeachEverything(_localPlayer, JobId.WhiteMage, JobId.Bard); // Fire is BLM 13 / RDM 19
            Learn(TestCatalog.Cure, TestCatalog.Fire);
            // Pet abilities are job abilities 512 + their bit in 0x0AC's pet list: Healing Ruby (bit 0) is known, Poison Nails (bit 1) not.
            LearnCommands(new[] { TestCatalog.FastBlade }, new[] { TestCatalog.Berserk }, new ushort[] { 0 });
            _service.SetTargetByName("Forest_Hare");
            int before = SentCount;

            foreach (string line in new[] { "/ma Fire <t>", "/ma Shantotto <me>", "/ja Provoke <t>", "/pet \"Poison Nails\" <t>" })
            {
                var refused = await _service.ExecuteCommandAsync(line);
                Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (refused.Kind, refused.Message));
            }
            Assert.Equal(before, SentCount);

            Assert.True((await _service.ExecuteCommandAsync("/ma Cure <me>")).Success);
            Assert.True((await _service.ExecuteCommandAsync("/ja Berserk <me>")).Success);
            Assert.True((await _service.ExecuteCommandAsync("/pet \"Healing Ruby\" <me>")).Success);
            Assert.Equal(before + 3, SentCount);
        }

        /// <summary>
        /// #1286: <c>/song</c> and <c>/ninjutsu</c> cast only their own kind; retail refuses another spell with its command
        /// error and sends nothing (<c>/song "Cure"</c>, <c>/nin "Cure"</c> on a BRD/WHM, retail on local LSB, 2026-12-14).
        /// </summary>
        [Fact]
        public async Task SongAndNinjutsu_CastOnlyTheirOwnKind()
        {
            TestCatalog.TeachEverything(_localPlayer, JobId.Bard, JobId.WhiteMage);
            Learn(TestCatalog.Cure, TestCatalog.ValorMinuet);
            int before = SentCount;

            foreach (string line in new[] { "/song \"Cure\" <me>", "/so Cure <me>", "/nin \"Cure\" <me>", "/ninjutsu \"Valor Minuet\" <me>" })
            {
                var refused = await _service.ExecuteCommandAsync(line);
                Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (refused.Kind, refused.Message));
            }
            Assert.Equal(before, SentCount);

            Assert.True((await _service.ExecuteCommandAsync("/song \"Valor Minuet\" <me>")).Success);
            Assert.Equal((SelfId, SelfIndex, CliActionId.CastMagic, (uint)TestCatalog.ValorMinuet), LastAction());
            Assert.True((await _service.ExecuteCommandAsync("/ma \"Cure\" <me>")).Success);
            Assert.Equal(before + 2, SentCount);
        }

        /// <summary>
        /// A job point gift (the spell table's level above 99: Fire V is RDM 100) is left to the server from a main job at
        /// 99, since the client does not track job points; below 99 it is the command error. The Magic list leaves it white
        /// the same way (#1069), and a support job never reaches one.
        /// </summary>
        [Fact]
        public async Task JobPointGiftSpells_GoToTheServer_FromAMainJobAt99()
        {
            TestCatalog.TeachEverything(_localPlayer, JobId.RedMage, JobId.WhiteMage);
            _service.SetTargetByName("Forest_Hare");
            int before = SentCount;
            Assert.True((await _service.ExecuteCommandAsync("/ma \"Fire V\" <t>")).Success);
            Assert.Equal(before + 1, SentCount);
            var fireV = _service.Catalog!.Tables.Spells[TestCatalog.FireV]!;
            Assert.True(StockUiActionMenu.IsCastable(fireV, (int)JobId.RedMage, 99, (int)JobId.WhiteMage, 49));
            Assert.False(StockUiActionMenu.IsCastable(fireV, (int)JobId.WhiteMage, 99, (int)JobId.RedMage, 99));
            Assert.False(StockUiActionMenu.IsCastable(fireV, (int)JobId.RedMage, 98, (int)JobId.WhiteMage, 49));

            var job = new byte[92];
            job[4] = (byte)JobId.RedMage;
            job[68 + (int)JobId.RedMage] = 75;
            _localPlayer.UpdateFromJobInfo(new S2C_0x01B_JobInfo(job));
            Assert.Equal(PlayerActionResultKind.CommandError, (await _service.ExecuteCommandAsync("/ma \"Fire V\" <t>")).Kind);
            Assert.Equal(before + 1, SentCount);
        }

        /// <summary>#1015: /check with nothing targeted is retail's command error and sends nothing.</summary>
        [Fact]
        public async Task Check_WithNothingTargeted_IsTheCommandError()
        {
            int before = SentCount;
            var check = await _service.ExecuteCommandAsync("/check");
            Assert.Equal((PlayerActionResultKind.CommandError, PlayerActionResult.CommandErrorText), (check.Kind, check.Message));
            Assert.Equal(before, SentCount);
        }

        /// <summary>
        /// #1073 (retail on local LSB, 2026-12-11): a typed <c>&lt;st&gt;</c> cursor beeps se10 as it opens away from your
        /// target (not on it) and on each move, se9 on Confirm; a cursor opened from a list adds nothing to the list's own se2.
        /// </summary>
        [Fact]
        public async Task SubTargetCursor_PlaysRetailsSounds()
        {
            var cues = new List<StockUiSoundCue>();
            _service.Menus.SoundCue += cues.Add;
            await _service.ExecuteCommandAsync("/ma \"Cure\" <st>");
            Assert.Equal(new[] { StockUiSoundCue.TargetSwitch }, cues);
            Assert.True(_service.MoveSubTarget(FriendId));
            Assert.False(_service.MoveSubTarget(FriendId)); // already there: no sound
            Assert.True(_service.MoveSubTarget(SelfId));
            Assert.Equal(new[] { StockUiSoundCue.TargetSwitch, StockUiSoundCue.TargetSwitch, StockUiSoundCue.TargetSwitch }, cues);
            await _service.ConfirmSubTargetAsync();
            Assert.Equal(StockUiSoundCue.TargetSelect, cues[^1]);

            // Opened on the target you hold: no beep.
            _service.SetTargetByName("Tarudrake");
            cues.Clear();
            await _service.ExecuteCommandAsync("/ma \"Cure\" <st>");
            Assert.Equal(FriendId, _service.SubTargeting!.Current.ServerId);
            Assert.Empty(cues);
            _service.CancelSubTarget();
            _service.ClearTarget();

            var request = new StockUiActionRequest(StockUiActionType.Spell, TestCatalog.Cure, "Cure", ActionTargetFlags.Self | ActionTargetFlags.Party, null);
            Assert.True((await _service.Menus.ActionRequested!(request)).Success);
            Assert.NotNull(_service.SubTargeting);
            Assert.Empty(cues);
            _service.CancelSubTarget();
        }

        /// <summary>
        /// Confirm in the cursor with nothing targeted makes the pick your target, with se9; on the target you hold it plays se9;
        /// on another entity your target stays and Confirm plays se10 (#886, retail on local LSB 2026-12-12).
        /// </summary>
        [Fact]
        public async Task SubTargetConfirm_TakesThePickOnlyWithNoTargetHeld()
        {
            var cues = new List<StockUiSoundCue>();
            _service.Menus.SoundCue += cues.Add;
            await _service.ExecuteCommandAsync("/ma \"Cure\" <st>");
            Assert.True(_service.MoveSubTarget(FriendId));
            cues.Clear();
            await _service.ConfirmSubTargetAsync();
            Assert.Equal(FriendId, _service.CurrentTarget!.ServerId);
            Assert.Equal(new[] { StockUiSoundCue.TargetSelect }, cues);

            _service.SetTargetByName("Forest_Hare");
            await _service.ExecuteCommandAsync("/ma \"Cure\" <st>");
            Assert.True(_service.MoveSubTarget(FriendId));
            cues.Clear();
            await _service.ConfirmSubTargetAsync();
            Assert.Equal(HareId, _service.CurrentTarget!.ServerId);
            Assert.Equal(new[] { StockUiSoundCue.TargetSwitch }, cues);

            _service.SetTargetByName("Tarudrake");
            await _service.ExecuteCommandAsync("/ma \"Cure\" <st>");
            Assert.Equal(FriendId, _service.SubTargeting!.Current.ServerId);
            cues.Clear();
            await _service.ConfirmSubTargetAsync();
            Assert.Equal(FriendId, _service.CurrentTarget!.ServerId);
            Assert.Equal(new[] { StockUiSoundCue.TargetSelect }, cues);
        }

        /// <summary>
        /// An action aimed at you with nothing targeted makes whoever acted your target, with se9: yourself (#886), another
        /// player or a monster (#1466). Your own action on someone else, an action that only reaches you as a further target,
        /// and any action with a target held change nothing.
        /// </summary>
        [Theory]
        [InlineData(ActionCategory.BasicAttack)]
        [InlineData(ActionCategory.MagicStart)]
        [InlineData(ActionCategory.MagicFinish)]
        [InlineData(ActionCategory.AbilityFinish)]
        [InlineData(ActionCategory.ItemStart)]
        [InlineData(ActionCategory.MobSkillFinish)]
        public void ActionOnYou_TargetsWhoActed_OnlyWithNoTargetHeld(ActionCategory category)
        {
            var cues = new List<StockUiSoundCue>();
            _service.Menus.SoundCue += cues.Add;
            void Act(uint actor, params uint[] targets)
            {
                var record = new CombatActionRecord { ActorId = actor, Category = category };
                foreach (uint id in targets) record.Targets.Add(new CombatActionTargetRecord { TargetId = id });
                _combat.RecordAction(record);
            }

            Act(SelfId, FriendId);
            Act(SelfId, HareId);
            Act(FriendId, FriendId, SelfId);
            Act(FriendId);
            Act(0x0DEAD000, SelfId); // an actor not in the zone
            Assert.Null(_service.CurrentTarget);
            Assert.Empty(cues);

            foreach (uint actor in new[] { SelfId, FriendId, HareId })
            {
                _service.ClearTarget();
                cues.Clear();
                Act(actor, SelfId);
                Assert.Equal(actor, _service.CurrentTarget!.ServerId);
                Assert.Equal(new[] { StockUiSoundCue.TargetSelect }, cues);
            }

            cues.Clear();
            Act(FriendId, SelfId);
            Assert.Equal(HareId, _service.CurrentTarget!.ServerId);
            Assert.Empty(cues);
        }

        /// <summary>
        /// Which of the server's flags keep an attacker from becoming your target (retail on local LSB, 2026-12-21, #1466):
        /// HideFlag and SleepFlag do, TargetOff and InvisFlag do not. Despawned, dead and auto-target only are left out too.
        /// </summary>
        [Theory]
        [InlineData("targetOff", true)]
        [InlineData("invisible", true)]
        [InlineData("hidden", false)]
        [InlineData("sleeping", false)]
        [InlineData("autoTargetOnly", false)]
        [InlineData("despawned", false)]
        [InlineData("dead", false)]
        public void ActionOnYou_TargetsWhoActed_UnlessTheServerHidesIt(string state, bool targeted)
        {
            Assert.True(_world.TryGetByServerId(HareId, out var hare));
            hare!.IsTargetOff = state == "targetOff";
            hare.IsInvisible = state == "invisible";
            hare.IsHidden = state == "hidden";
            hare.IsSleeping = state == "sleeping";
            hare.IsAutoTargetOnly = state == "autoTargetOnly";
            hare.IsSpawned = state != "despawned";
            if (state == "dead") hare.AnimationState = WorldEntity.StatusDead;

            HareAttacks();
            Assert.Equal(targeted ? HareId : null, _service.CurrentTarget?.ServerId);
        }

        /// <summary>Your own InvisFlag (Invisible, a GM hiding) does not keep your own cast from targeting you (retail, #1466).</summary>
        [Fact]
        public void ActionOnYourself_WhileInvisible_TargetsYou()
        {
            Assert.True(_world.TryGetByServerId(SelfId, out var self));
            self!.IsInvisible = true;
            _combat.RecordAction(new CombatActionRecord
            {
                ActorId = SelfId, Category = ActionCategory.MagicStart, Targets = { new CombatActionTargetRecord { TargetId = SelfId } },
            });
            Assert.Equal(SelfId, _service.CurrentTarget?.ServerId);
        }

        /// <summary>
        /// A TargetOff attacker stays your target through updates that repeat the flag, and is let go when the flag comes on
        /// afresh (#710) or it is hidden.
        /// </summary>
        [Fact]
        public void TargetOffAttacker_StaysTargeted_UntilTheFlagComesOnAgain()
        {
            Assert.True(_world.TryGetByServerId(HareId, out var hare));
            hare!.IsTargetOff = true;
            HareAttacks();
            int sent = SentCount;
            _world.UpsertEntity(hare);
            Assert.Equal(HareId, _service.CurrentTarget?.ServerId);
            Assert.Equal(sent, SentCount);

            hare.IsTargetOff = false;
            _world.UpsertEntity(hare);
            hare.IsTargetOff = true;
            _world.UpsertEntity(hare);
            Assert.Null(_service.CurrentTarget);

            HareAttacks();
            hare.IsHidden = true;
            _world.UpsertEntity(hare);
            Assert.Null(_service.CurrentTarget);
        }

        private void HareAttacks() => _combat.RecordAction(new CombatActionRecord
        {
            ActorId = HareId, Category = ActionCategory.BasicAttack, Targets = { new CombatActionTargetRecord { TargetId = SelfId } },
        });

        /// <summary>A new target plays se10, the first one too; clearing it or keeping the same one plays nothing (#705).</summary>
        [Fact]
        public void SetTarget_PlaysTargetSwitchForANewTargetOnly()
        {
            var cues = new List<StockUiSoundCue>();
            _service.Menus.SoundCue += cues.Add;
            _service.SetTargetByName("Forest_Hare");
            _service.SetTargetByName("Forest_Hare");
            _service.SetTargetByName("Tarudrake");
            _service.ClearTarget();
            Assert.Equal(new[] { StockUiSoundCue.TargetSwitch, StockUiSoundCue.TargetSwitch }, cues);
        }

        [Fact]
        public async Task SubTargetCursor_StartsOnYourselfOverAMobMovesAndConfirms()
        {
            _service.SetTargetByName("Forest_Hare");
            var started = await _service.ExecuteCommandAsync("/ma \"Cure\" <st>");
            Assert.True(started.Success);
            Assert.NotNull(_service.SubTargeting);
            // Cure may land on monsters (undead), but with a mob targeted retail starts it on yourself (#562).
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            int before = SentCount;

            Assert.True(_service.MoveSubTarget(FriendId));
            Assert.Equal(HareId, _service.CurrentTarget!.ServerId); // your own target does not change
            var cast = await _service.ConfirmSubTargetAsync();
            Assert.True(cast.Success);
            Assert.Null(_service.SubTargeting);
            Assert.Equal((FriendId, FriendIndex, CliActionId.CastMagic, (uint)TestCatalog.Cure), LastAction());
            Assert.Equal(FriendId, _service.LastSubTarget!.ServerId);
            Assert.True(SentCount > before);

            // <lastst> reuses it; <stnpc> does not offer players, and starts Fire on the hare.
            Assert.True((await _service.ExecuteCommandAsync("/ma Cure <lastst>")).Success);
            Assert.Equal(FriendId, LastAction().Target);
            await _service.ExecuteCommandAsync("/ma Cure <stnpc>");
            Assert.False(_service.MoveSubTarget(FriendId));
            _service.CancelSubTarget();
            Assert.Null(_service.SubTargeting);
            _service.ClearTarget();
            await _service.ExecuteCommandAsync("/ma Fire <stnpc>");
            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
            Assert.False(_service.MoveSubTarget(SelfId));
        }

        [Fact]
        public void SubTargetCursor_StartRule()
        {
            var cure = (ActionTargetFlags)0x3F; // Cure's target bits: anyone, monsters included (TestCatalog)
            Assert.True(_world.TryGetByServerId(HareId, out var hare) && hare != null);
            Task<PlayerActionResult> Run(WorldEntity _) => Task.FromResult(PlayerActionResult.Ok("cast"));

            // A mob targeted, and the mob's own command menu (preferred): a self-capable action starts on yourself
            // (retail, local LSB 2026-11-15).
            _service.SetTargetByName("Forest_Hare");
            Assert.True(_service.BeginSubTarget("Cure", cure, Run).Success);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();
            Assert.True(_service.BeginSubTarget("Cure", cure, Run, preferred: hare).Success);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();

            // An action that cannot land on yourself still starts on the mob.
            Assert.True(_service.BeginSubTarget("Fire", ActionTargetFlags.Enemy, Run).Success);
            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();

            // Another player targeted: the cursor starts on them (the maintainer's retail check, 2026-11-15 test round).
            _service.SetTargetByName("Tarudrake");
            Assert.True(_service.BeginSubTarget("Cure", cure, Run).Success);
            Assert.Equal(FriendId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();
        }

        [Fact]
        public async Task Pianissimo_LetsAPartySongsCursorOntoPartyMembers_At20Yalms()
        {
            _party.UpsertMember(new PartyMember { ServerId = SelfId, TargetIndex = SelfIndex, Name = "Gemini", MemberNumber = 0 });
            _party.UpsertMember(new PartyMember { ServerId = FriendId, TargetIndex = FriendIndex, Name = "Tarudrake", MemberNumber = 1 });
            _service.SetTargetByName("Tarudrake");

            // Without Pianissimo a song lands only on yourself, and <st> starts on you with the area guide drawn. The typed
            // cursor still moves to anyone, as retail's does whatever the spell (#811).
            Assert.True((await _service.ExecuteCommandAsync("/ma \"Valor Minuet\" <me>")).Success);
            Assert.Equal((SelfId, SelfIndex, CliActionId.CastMagic, (uint)TestCatalog.ValorMinuet), LastAction());
            await _service.ExecuteCommandAsync("/ma \"Valor Minuet\" <st>");
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.NotNull(_service.AreaOfEffect);
            Assert.True(_service.MoveSubTarget(FriendId));
            _service.CancelSubTarget();

            // Pianissimo (status effect 409: low byte 0x99, high bits 1) on: the cursor starts on the targeted party
            // member, the area guide stays on (retail, 2026-11-15 round 3), and the colour uses the song's 20 yalms.
            _localPlayer.BuffIcons[0] = 0x99;
            _localPlayer.BuffStatusBits[0] = 0x01;
            await _service.ExecuteCommandAsync("/ma \"Valor Minuet\" <st>");
            Assert.Equal(FriendId, _service.SubTargeting!.Current.ServerId);
            Assert.Equal(FriendId, _service.AreaOfEffect!.Value.Center.ServerId);
            Assert.Equal(SubTargetRangeBand.InRange, _service.SubTargetBand);
            Assert.True(_world.TryGetByServerId(FriendId, out var friend) && friend != null);
            friend.Position = new Vector3(10, 5, 40.7f); // 20.7 yalms
            Assert.Equal(SubTargetRangeBand.JustOutOfRange, _service.SubTargetBand);
            friend.Position = new Vector3(10, 5, 45); // 25 yalms
            Assert.Equal(SubTargetRangeBand.OutOfRange, _service.SubTargetBand);
            Assert.True(_service.MoveSubTarget(SelfId));
            Assert.Equal(SubTargetRangeBand.InRange, _service.SubTargetBand);
            _service.CancelSubTarget();

            // A monster is still not a song's target, and spells that are not party songs keep their bits.
            Assert.False(_service.AcceptsTarget(Pianissimo.Targets(ActionTargetFlags.Self, TestCatalog.Build().GetSpell(TestCatalog.ValorMinuet), true),
                _world.TryGetByServerId(HareId, out var hare) ? hare! : throw new InvalidOperationException()));
            Assert.Equal(ActionTargetFlags.Self, Pianissimo.Targets(ActionTargetFlags.Self, TestCatalog.Build().GetSpell(TestCatalog.Shantotto), true));
            Assert.Equal(ActionTargetFlags.Self, Pianissimo.Targets(ActionTargetFlags.Self, TestCatalog.Build().GetSpell(TestCatalog.ValorMinuet), false));
        }

        [Fact]
        public void SubTargetStep_FollowsScreenOrderAndWraps()
        {
            var candidates = new List<TargetCycling.Candidate>
            {
                new(3, 0.5f, 4, false), new(1, -0.5f, 9, false), new(2, 0.0f, 0, true),
            };
            Assert.Equal(2u, SubTargetSelection.Step(candidates, 1, 1));
            Assert.Equal(3u, SubTargetSelection.Step(candidates, 2, 1));
            Assert.Equal(1u, SubTargetSelection.Step(candidates, 3, 1));  // wraps
            Assert.Equal(3u, SubTargetSelection.Step(candidates, 1, -1)); // wraps back
            Assert.Equal(1u, SubTargetSelection.Step(candidates, 99, 1)); // gone: the left-most
            Assert.Equal(0u, SubTargetSelection.Step(new List<TargetCycling.Candidate>(), 1, 1));
        }

        [Fact]
        public void SpellRows_MainMenuListsEveryLearnedSpellGreyedByJobLevelAndMp_CommandMenuOnlyCastable()
        {
            var catalog = TestCatalog.Build();
            long now = 1_000_000;
            var learned = new HashSet<ushort> { TestCatalog.Cure, TestCatalog.Fire, TestCatalog.Shantotto };
            StockUiActionState State(JobId main, int level, int mp, TimeSpan cureRecast = default) => new()
            {
                HasSpell = learned.Contains,
                MainJob = main,
                MainJobLevel = level,
                SubJob = JobId.None,
                CurrentMp = mp,
                SpellRecast = id => id == TestCatalog.Cure ? cureRecast : TimeSpan.Zero,
                Now = now,
            };

            // A White Mage 1 sees Cure (8 MP, its note-style small icon) under White Magic.
            var white = StockUiActionMenu.SpellRows(catalog, State(JobId.WhiteMage, 1, 20), 1, null);
            var cure = Assert.Single(white);
            Assert.Equal(("Cure", 8, 6), (cure.Name, cure.MpCost, cure.Icon));
            Assert.False(cure.IsGreyed);
            // Main menu: Fire is listed for the White Mage too, greyed (retail image-16: unusable spells greyed); command menu: not listed.
            Assert.Contains("current job and level", Assert.Single(StockUiActionMenu.SpellRows(catalog, State(JobId.WhiteMage, 1, 20), 2, null)).GreyedReason);
            Assert.Empty(StockUiActionMenu.SpellRows(catalog, State(JobId.WhiteMage, 1, 20), 2, null, usableOnly: true));
            // The command menu's Confirm: every castable spell but Trust.
            Assert.Equal(new[] { "Cure" }, StockUiActionMenu.SpellRows(catalog, State(JobId.WhiteMage, 1, 20), 0, null, usableOnly: true).Select(r => r.Name));

            // Too little MP, too low a level: greyed. A running recast is shown under "Next", not greyed.
            Assert.Contains("MP", StockUiActionMenu.SpellRows(catalog, State(JobId.WhiteMage, 1, 7), 1, null)[0].GreyedReason);
            Assert.Contains("level", StockUiActionMenu.SpellRows(catalog, State(JobId.RedMage, 2, 50), 1, null)[0].GreyedReason);
            var recast = StockUiActionMenu.SpellRows(catalog, State(JobId.WhiteMage, 1, 50, TimeSpan.FromSeconds(4.2)), 1, null)[0];
            Assert.False(recast.IsGreyed);
            Assert.True(recast.IsGreyedAt(now)); // spells in recast are greyed too (retail, round 2 check 2026-10-12)
            Assert.Equal("0:05", StockUiActionMenu.FormatRecast(recast.RecastLeft(now)));
            Assert.Equal("0:00", StockUiActionMenu.FormatRecast(TimeSpan.Zero));

            // Trust lists every learned trust whatever the job; from the command menu on yourself Fire is listed and not
            // greyed (the cursor then picks a valid target, retail note C5, 2026-10-12).
            Assert.Equal(new[] { "Shantotto" }, StockUiActionMenu.SpellRows(catalog, State(JobId.Warrior, 1, 0), 8, null).Select(r => r.Name));
            var self = new StockUiTargetContext(StockUiTargetKind.Self, SelfId, "Gemini");
            var blackOnSelf = StockUiActionMenu.SpellRows(catalog, State(JobId.BlackMage, 20, 50), 2, self, usableOnly: true);
            Assert.Null(Assert.Single(blackOnSelf).GreyedReason);
        }

        /// <summary>
        /// #836: every spell list is in spell id order, not the table's menu index. Retail on local LandSandBoat, 2026-12-06:
        /// White Magic runs Curaga V, Raise, Raise II (Cura, menu index 12, comes later), and a Red Mage / White Mage's
        /// command menu Magic list puts Refresh II (473) after the black magic, though its menu index is in the white block.
        /// </summary>
        [Fact]
        public void SpellRows_AreInSpellIdOrder_NotTheMenuIndex()
        {
            const int Rdm = (int)JobId.RedMage;
            const ushort Cure = 1, Raise = 12, Cura = 93, Fire = 144, RefreshII = 473;
            var names = new Dictionary<int, string> { [Cure] = "Cure", [Raise] = "Raise", [Cura] = "Cura", [Fire] = "Fire", [RefreshII] = "Refresh II" };
            var spells = new byte[SpellCommandTables.SpellRecordSize * 1024];
            TestCatalog.Spell(spells, Cure, kind: 1, flags: 0x3F, mp: 8, menu: 1, (Rdm, 3));
            TestCatalog.Spell(spells, Cura, kind: 1, flags: 0x01, mp: 30, menu: 12, (Rdm, 30));
            TestCatalog.Spell(spells, Raise, kind: 1, flags: 0x3F, mp: 150, menu: 16, (Rdm, 35));
            TestCatalog.Spell(spells, RefreshII, kind: 1, flags: 0x3F, mp: 60, menu: 150, (Rdm, 82));
            TestCatalog.Spell(spells, Fire, kind: 2, flags: 0x20, mp: 7, menu: 197, (Rdm, 24));
            var tables = SpellCommandTables.Parse(TestCatalog.Section("mgc_", DatSectionType.SpellList, spells))!;
            var catalog = new ActionCatalog(tables, id => names.GetValueOrDefault(id), _ => null);
            var state = new StockUiActionState { HasSpell = id => names.ContainsKey(id), MainJob = JobId.RedMage, MainJobLevel = 99, CurrentMp = 999 };

            Assert.Equal(new[] { "Cure", "Raise", "Cura", "Refresh II" }, StockUiActionMenu.SpellRows(catalog, state, 1, null).Select(r => r.Name));
            Assert.Equal(new[] { "Cure", "Raise", "Cura", "Fire", "Refresh II" },
                StockUiActionMenu.SpellRows(catalog, state, 0, null, usableOnly: true).Select(r => r.Name));
        }

        [Fact]
        public void AbilityRows_JobAbilitiesWeaponSkillsTraitsAndPetCommands()
        {
            var catalog = TestCatalog.Build();
            long now = 5_000_000;
            var state = new StockUiActionState
            {
                HasJobAbility = id => id is TestCatalog.Berserk or TestCatalog.Provoke or TestCatalog.CuringWaltz or 1 or TestCatalog.Fight,
                HasWeaponSkill = id => id == TestCatalog.FastBlade,
                HasTrait = id => id == TestCatalog.MagicDefBonus,
                HasPetAbility = id => id == 0, // Healing Ruby (command 1024)
                CurrentTp = 1500,
                AbilityRecast = recastId => recastId == 1 ? TimeSpan.FromSeconds(90) : TimeSpan.Zero,
                Now = now,
            };
            var abilities = StockUiActionMenu.JobAbilityRows(catalog, state, null);
            Assert.Equal(new[] { "Berserk", "Provoke", "Curing Waltz" }, abilities.Select(r => r.Name)); // the trait and Fight are elsewhere
            Assert.Equal("1:30", StockUiActionMenu.FormatRecast(abilities[0].RecastLeft(now)));
            Assert.Equal((361, 40), (abilities[0].Icon, abilities[0].SmallIcon)); // the command's picture (+0x04), small icon (+0x03)
            Assert.True(abilities[0].IsGreyedAt(now)); // in recast (retail note D2)
            Assert.False(abilities[0].IsGreyedAt(now + System.Diagnostics.Stopwatch.Frequency * 91));
            Assert.Null(abilities[2].GreyedReason); // 200 TP, 1500 held

            // Weapon skills are greyed out of combat even with TP (retail image-21), and under 1000 TP.
            var ws = StockUiActionMenu.WeaponSkillRows(catalog, state, null);
            Assert.Equal(StockUiActionMenu.BattleOnlyMessage, Assert.Single(ws).GreyedReason);
            Assert.Null(StockUiActionMenu.WeaponSkillRows(catalog, new StockUiActionState { HasWeaponSkill = _ => true, CurrentTp = 1000, Engaged = true }, null)[0].GreyedReason);
            Assert.Contains("TP", StockUiActionMenu.WeaponSkillRows(catalog, new StockUiActionState { HasWeaponSkill = _ => true, CurrentTp = 999, Engaged = true }, null)[0].GreyedReason);

            var traits = StockUiActionMenu.TraitRows(catalog, state);
            Assert.Equal((StockUiActionType.Trait, "Magic Def. Bonus", 46), (traits[0].Type, Assert.Single(traits).Name, traits[0].Icon));
            var pets = StockUiActionMenu.PetCommandRows(catalog, state, null);
            Assert.Equal(new[] { "Fight" }, pets.Select(r => r.Name)); // pet commands are the type-2 abilities (retail image-40)
            var ready = AbilityCharges.ReadyBase;
            Assert.Equal((3, 2, 0), (ready.Charges(TimeSpan.Zero), ready.Charges(TimeSpan.FromSeconds(12)), ready.Charges(TimeSpan.FromSeconds(90))));
            var pacts = StockUiActionMenu.PetAbilityRows(catalog, state, 10); // Blood Pact: Ward's list
            Assert.Equal(("Healing Ruby", (ushort)512), (Assert.Single(pacts).Name, pacts[0].Id)); // used as job ability 512 + bit
            Assert.Empty(StockUiActionMenu.PetAbilityRows(catalog, state, 6));
        }

        [Fact]
        public void AbilityRecasts_CountDownAndKeepTheTwoHourTimer()
        {
            long clock = 0;
            var combat = new CombatState { Clock = () => clock };
            var payload = new byte[256];
            // Slot 0: the two-hour (id 0) with 3600 s; slot 1: Berserk's recast id 1 with 30 s; the rest unused (id 0, 0 s).
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0), 3600);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8), 30);
            payload[8 + 3] = 1;
            combat.UpdateRecasts(new S2C_0x119_AbilRecast(payload));
            Assert.Equal(TimeSpan.FromSeconds(3600), combat.GetAbilityRecastRemaining(0));
            Assert.Equal(TimeSpan.FromSeconds(30), combat.GetAbilityRecastRemaining(1));
            clock += System.Diagnostics.Stopwatch.Frequency * 10;
            Assert.Equal(20, combat.GetAbilityRecastRemaining(1).TotalSeconds, 3);
            clock += System.Diagnostics.Stopwatch.Frequency * 60;
            Assert.Equal(TimeSpan.Zero, combat.GetAbilityRecastRemaining(1));

            combat.SetSpellRecast(TestCatalog.Cure, 5);
            Assert.Equal(5, combat.GetSpellRecastRemaining(TestCatalog.Cure).TotalSeconds, 3);
            clock += System.Diagnostics.Stopwatch.Frequency * 6;
            Assert.Equal(TimeSpan.Zero, combat.GetSpellRecastRemaining(TestCatalog.Cure));
        }

        private static UiMenuDefinition ListMenu(string name, int count, short x, short y, short width, short height, UiAnchor anchor, int rowWidth = 88, int firstY = 6)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= count; i++)
            {
                buttons.Add(new UiMenuButton
                {
                    ButtonId = (short)i, X = 16, Y = (short)(firstY + (i - 1) * 16), Width = (short)rowWidth, Height = 16,
                    NavUp = (sbyte)Math.Max(1, i - 1), NavDown = (sbyte)Math.Min(count, i + 1), NavLeft = (sbyte)i, NavRight = (sbyte)i,
                });
            }
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = x, Y = y, Width = width, Height = height, Anchor = anchor }, Buttons = buttons };
        }

        private void LoadMenus()
        {
            _service.Menus.Library = UiResourceLibrary.FromDefinitions(new[]
            {
                ListMenu(StockUiMenuEntries.MainMenu, 12, 384, 48, 112, 202, UiAnchor.TopRight),
                ListMenu(StockUiActionMenu.MagicCategoryMenu, 8, 384, 48, 112, 138, UiAnchor.TopRight),
                ListMenu(StockUiActionMenu.CommandMagicCategoryMenu, 7, 128, 176, 112, 120, UiAnchor.BottomLeft),
                ListMenu(StockUiActionMenu.AbilityMenu, 6, 384, 48, 112, 106, UiAnchor.TopRight),
                ListMenu(StockUiActionMenu.SpellListMenu, 12, 16, 96, 182, 200, UiAnchor.BottomLeft, 132, 4),
                ListMenu(StockUiActionMenu.AbilityListMenu, 12, 16, 96, 182, 200, UiAnchor.BottomLeft, 132, 4),
                ListMenu(StockUiActionMenu.MountListMenu, 12, 16, 96, 182, 200, UiAnchor.BottomLeft, 132, 4),
                ListMenu(StockUiActionMenu.OptionsMenu, 2, 384, 48, 112, 58, UiAnchor.TopRight, 88, 22),
                ListMenu(StockUiActionMenu.AbilityOptionsMenu, 1, 384, 48, 112, 36, UiAnchor.TopRight, 88, 22),
                ListMenu(StockUiCommandMenu.Template, 10, 16, 136, 112, 160, UiAnchor.BottomLeft),
            });
        }

        [Fact]
        public async Task MagicWindow_TrustOpensTheSubTargetCursorAndTheListComesBackAfterTheCast()
        {
            LoadMenus();
            Learn(TestCatalog.Cure, TestCatalog.Shantotto);
            var menus = _service.Menus;
            Assert.True(StockUiMenuEntries.TryGet(StockUiMenuEntries.MainMenu, 3, out var magic));
            Assert.Equal(StockUiActionMenu.MagicCategoryMenu, magic.Opens);
            Assert.True(menus.Open(StockUiActionMenu.MagicCategoryMenu));
            for (int i = 1; i < 8; i++) menus.Move(InputAction.MenuDown);
            Assert.Equal(8, menus.Top!.SelectedButtonId); // Trust
            menus.Activate();
            var list = menus.Top!;
            Assert.True(list.IsActionList);
            Assert.True(list.ShowsActionOptions);
            Assert.Equal("Shantotto", Assert.Single(list.ActionRows).Name);

            // Confirm: the sub-target cursor on yourself (a self-only spell still asks, retail video), the menus set aside.
            int before = SentCount;
            menus.Activate();
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.True(menus.Suspended);
            Assert.Equal(before, SentCount);
            Assert.True((await _service.ConfirmSubTargetAsync()).Success);
            Assert.Equal((SelfId, SelfIndex, CliActionId.CastMagic, (uint)TestCatalog.Shantotto), LastAction());
            Assert.False(menus.Suspended);
            Assert.Same(list, menus.Top); // the list is back where it was

            // + / Y: the Options window and back; Cancel on the cursor also brings the list back.
            Assert.True(menus.ToggleActionOptions());
            Assert.True(menus.Top!.IsActionOptions);
            Assert.True(menus.ToggleActionOptions());
            Assert.Same(list, menus.Top);
            menus.Activate();
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            _service.CancelSubTarget();
            Assert.False(menus.Suspended);
            Assert.Same(list, menus.Top);
        }

        [Fact]
        public void CommandMenuMagicLists_HaveTheOptionsWindow()
        {
            // #476: round 1 asked for it on Trust, round 2 on the others too, though image-14's magic list has none.
            LoadMenus();
            Learn(TestCatalog.Cure, TestCatalog.Shantotto);
            var menus = _service.Menus;
            var target = new StockUiTargetContext(StockUiTargetKind.Self, SelfId, "Me");
            Assert.True(menus.OpenCommandMenu(target));
            var command = menus.Top!;
            var trust = menus.OpenActionList(StockUiActionList.Spells, StockUiActionMenu.TrustKind, command)!;
            Assert.NotNull(trust.ActionTarget);
            Assert.True(trust.ShowsActionOptions);
            Assert.True(menus.ToggleActionOptions());
            Assert.True(menus.Top!.IsActionOptions);
            menus.CloseTop();
            menus.CloseTop();

            var magic = menus.OpenActionList(StockUiActionList.Spells, 0, command)!;
            Assert.True(magic.ShowsActionOptions);
            Assert.True(menus.ToggleActionOptions());
            Assert.True(menus.Top!.IsActionOptions);
        }

        [Theory]
        [InlineData(StockUiActionList.JobAbilities)]
        [InlineData(StockUiActionList.WeaponSkills)]
        public void AbilityLists_HaveTheOptionsWindowFromTheMainMenuAlone(StockUiActionList kind)
        {
            // #1426: retail shows abisortw over Job Abil. and Weapon Skl. from the main menu, never from the engaged command menu.
            LoadMenus();
            var menus = _service.Menus;
            var main = menus.OpenActionList(kind, 0, null)!;
            Assert.True(main.ShowsActionOptions);
            Assert.True(main.HidesActionCategories);
            Assert.True(menus.ToggleActionOptions());
            Assert.Equal(StockUiActionMenu.AbilityOptionsMenu, menus.Top!.Name);
            menus.CloseAll();

            Assert.True(menus.OpenCommandMenu(new StockUiTargetContext(StockUiTargetKind.Self, SelfId, "Me")));
            var list = menus.OpenActionList(kind, 0, menus.Top)!;
            Assert.NotNull(list.ActionTarget);
            Assert.False(list.ShowsActionOptions);
            Assert.False(menus.ToggleActionOptions());
            Assert.Same(list, menus.Top);
            Assert.False(list.IsManualSort);
        }

        [Fact]
        public async Task AbilitiesWindow_GreyedRowsPostWhyEmptyListsShowTheirTextAndAbilitiesAskForTheTarget()
        {
            LoadMenus();
            LearnCommands(new[] { TestCatalog.FastBlade }, new[] { TestCatalog.Berserk });
            var menus = _service.Menus;
            Assert.True(StockUiMenuEntries.TryGet(StockUiMenuEntries.MainMenu, 5, out var abilities));
            Assert.Equal(StockUiActionMenu.AbilityMenu, abilities.Opens);
            Assert.True(menus.Open(StockUiActionMenu.AbilityMenu));
            menus.Move(InputAction.MenuDown);
            menus.Move(InputAction.MenuDown); // Weapon Skl.
            menus.Activate();
            var list = menus.Top!;
            Assert.Equal(StockUiActionList.WeaponSkills, list.ActionList);
            var errors = new List<string>();
            menus.ErrorPosted += errors.Add;
            menus.Activate(); // not engaged: greyed, retail's error line (#1072)
            Assert.Equal(StockUiActionMenu.BattleOnlyMessage, Assert.Single(errors));
            Assert.True(menus.IsOpen);

            menus.CloseTop();
            for (int i = 0; i < 3; i++) menus.Move(InputAction.MenuDown); // Mount (button 6 in these test windows)
            menus.Activate();
            Assert.Equal((StockUiActionList.Mounts, "No mounts available."), (menus.Top!.ActionList, menus.Top.EmptyText));
            menus.CloseTop();

            for (int i = 0; i < 4; i++) menus.Move(InputAction.MenuUp); // Job Abil.
            menus.Activate();
            Assert.Equal("Berserk", Assert.Single(menus.Top!.ActionRows).Name);
            menus.Activate();
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            await _service.ConfirmSubTargetAsync();
            Assert.Equal((SelfId, SelfIndex, CliActionId.JobAbility, (uint)TestCatalog.Berserk), LastAction());
        }

        [Fact]
        public async Task CommandMenu_MagicConfirmListsCastableMagic_RightOpensTheCategories_CureStartsOnYourself()
        {
            LoadMenus();
            Learn(TestCatalog.Cure, TestCatalog.Fire, TestCatalog.Shantotto);
            var rows = StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.Monster, HareId, "Forest_Hare"));
            var magic = rows.Single(r => r.Label.Text == "Magic").Entry;
            Assert.Equal((StockUiActionMenu.CommandMagicCategoryMenu, StockUiMenuCommand.SpellList, 0), (magic.Opens, magic.Command, magic.Argument));
            Assert.Equal(StockUiActionMenu.CommandAbilityMenu, rows.Single(r => r.Label.Text == "Abilities").Entry.Opens);
            var trust = rows.Single(r => r.Label.Text == "Trust").Entry;
            Assert.Equal((StockUiMenuCommand.SpellList, StockUiActionMenu.TrustKind), (trust.Command, trust.Argument));
            Assert.True(StockUiMenuEntries.TryGet(StockUiActionMenu.CommandMagicCategoryMenu, 3, out var songs));
            Assert.Equal(5, songs.Argument); // Songs are spell kind 5
            Assert.False(StockUiMenuEntries.TryGet(StockUiActionMenu.CommandMagicCategoryMenu, 8, out _)); // no Trust there

            // A White Mage 1 with MP (S2C 0x01B job info, vitals). The command menu on the hare: Magic (row 2 after
            // Attack) lists what can be cast: Cure, not Fire (Black Magic) nor Shantotto (Trust).
            var job = new byte[92];
            job[4] = (byte)JobId.WhiteMage;
            job[68 + (int)JobId.WhiteMage] = 1;
            _localPlayer.UpdateFromJobInfo(new S2C_0x01B_JobInfo(job));
            _localPlayer.UpdateVitals(100, 50, 0);
            var menus = _service.Menus;
            _service.SetTargetByName("Forest_Hare");
            Assert.True(_service.OpenTargetCommandMenu());
            menus.Move(InputAction.MenuDown);
            menus.Activate();
            var list = menus.Top!;
            Assert.Equal((StockUiActionList.Spells, 0, true), (list.ActionList, list.ActionCategory, list.ShowsActionOptions));
            Assert.Equal(new[] { "Cure" }, list.ActionRows.Select(r => r.Name)); // no Fire (BLM), no Shantotto (Trust)
            menus.CloseTop();
            menus.Move(InputAction.MenuRight); // the categories
            Assert.Equal(StockUiActionMenu.CommandMagicCategoryMenu, menus.Top!.Name);
            menus.CloseTop();

            // Cure from the hare's list: the cursor starts on yourself, not the menu's mob (retail, local LSB 2026-11-15, #562).
            menus.Activate();
            menus.Activate();
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();
        }

        [Fact]
        public void ItemTargets_MapTheItemDatBitsToTheCursorFilter()
        {
            Assert.Equal(ActionTargetFlags.Self, ItemTargetFlags.ToActionTargets(0x01));
            Assert.Equal(ActionTargetFlags.Self | ActionTargetFlags.Party, ItemTargetFlags.ToActionTargets(0x03));
            Assert.Equal(ActionTargetFlags.Enemy, ItemTargetFlags.ToActionTargets(0x04));
            Assert.Equal(ActionTargetFlags.Party | ActionTargetFlags.Alliance | ActionTargetFlags.Outsider | ActionTargetFlags.Npc, ItemTargetFlags.ToActionTargets(0x08 | 0x10 | 0x40));
            Assert.Equal(ActionTargetFlags.None, ItemTargetFlags.ToActionTargets(0x20)); // dead players: no cursor bit
        }

        [Fact]
        public async Task ItemUse_ThroughTheSubTargetCursor_SendsCountZeroWithContainerAndSlot()
        {
            _service.InventoryModule = new InventoryPacketModule(new InventoryState(), _localPlayer, (mem, _) =>
            {
                lock (_sent) _sent.Add(mem.ToArray());
                return Task.CompletedTask;
            });
            // An Echo Drops-like item (self or party) in inventory slot 7: the cursor starts on yourself; the hare is refused.
            Assert.True(_service.BeginItemSubTarget(ContainerId.Inventory, 7, 4151, 0x03));
            var picking = _service.SubTargeting!;
            Assert.Equal((ActionKind.Item, (ushort)4151, ContainerId.Inventory, (byte)7), (picking.Kind, picking.Id, picking.ItemContainer, picking.ItemSlot));
            Assert.Equal(SelfId, picking.Current.ServerId);
            Assert.False(_service.MoveSubTarget(HareId));
            Assert.True((await _service.ConfirmSubTargetAsync()).Success);

            byte[] packet;
            lock (_sent) packet = _sent.Last(p => (BinaryPrimitives.ReadUInt16LittleEndian(p) & 0x1FF) == 0x037);
            Assert.Equal(SelfId, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8))); // count 0
            Assert.Equal(SelfIndex, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(12)));
            Assert.Equal(7, packet[14]);
            Assert.Equal((uint)ContainerId.Inventory, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(16)));

            // An enemy-only item (0x04) starts on the preferred target; one with nothing allowed nearby does not start.
            Assert.True(_service.BeginItemSubTarget(ContainerId.Inventory, 8, 4400, 0x04, _world.TryGetByServerId(HareId, out var hare) ? hare : null));
            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();
            var errors = new List<string>();
            _service.Menus.ErrorPosted += errors.Add;
            Assert.False(_service.BeginItemSubTarget(ContainerId.Inventory, 9, 4401, 0x40)); // NPCs only: none here
            Assert.Null(_service.SubTargeting);
            Assert.Equal([PlayerActionService.NoValidTargetText], errors); // #1548
        }

        [Fact]
        public async Task SubTargetCursor_UnlocksTheLockOnAndRestoresIt_OnFinishedRunsOnce()
        {
            // Locked on to the hare: the cursor lets go of the lock while the player picks and takes it back after (C3).
            _service.SetTargetByName("Forest_Hare");
            _service.SetLockOn(true);
            int finished = 0;
            Assert.True(_service.BeginItemSubTarget(ContainerId.Inventory, 3, 4112, 0x01, onFinished: () => finished++));
            Assert.False(_service.IsLockedOn);
            Assert.Equal(HareId, _service.CurrentTarget!.ServerId); // the target and the fight stay
            _service.CancelSubTarget();
            Assert.True(_service.IsLockedOn);
            Assert.Equal(1, finished);

            // Confirm: onFinished after the use is sent (no inventory module here: a warning, still finished once).
            Assert.True(_service.BeginItemSubTarget(ContainerId.Inventory, 3, 4112, 0x01, onFinished: () => finished++));
            await _service.ConfirmSubTargetAsync();
            Assert.Equal(2, finished);
            _service.CancelSubTarget(); // nothing running: no third call
            Assert.Equal(2, finished);
            Assert.False(_service.BeginItemSubTarget(ContainerId.Inventory, 3, 4112, 0x40, onFinished: () => finished++)); // nothing allowed
            Assert.Equal(2, finished);
        }

        [Fact]
        public void ItemFromTheItemsWindow_HelpBarReadsItemsAndSelectTargetToUseItemOn()
        {
            // Retail on local LSB (2026-12-11, #1090): "Items" / "Select target to use item on.", not the item's name and
            // "Select target of item.".
            var row = new StockUiItemRow(4112, "Potion", 1, ContainerId.Inventory, 3);
            Assert.True(_service.Menus.ItemSubTarget!(row, 0x01, StockUiItems.SelectTargetToUseItem));
            var picking = _service.SubTargeting!;
            Assert.Equal((StockUiItems.TitleItems, StockUiItems.SelectTargetToUseItem), (picking.HelpTitle, picking.Help));
            _service.CancelSubTarget();

            // A typed /item keeps the item's name and the kind's line.
            Assert.True(_service.BeginItemSubTarget(ContainerId.Inventory, 3, 4112, 0x01));
            Assert.Null(_service.SubTargeting!.HelpTitle);
            Assert.Null(_service.SubTargeting!.Help);
            _service.CancelSubTarget();
        }

        [Fact]
        public async Task PetCommand_BloodPactRageOpensItsListAndAbilitiesInRecastStayListed()
        {
            LoadMenus();
            var data = new byte[224];
            data[64 + (91 >> 3)] |= 1 << (91 & 7);   // Blood Pact: Rage (job ability bits)
            data[128 + (1 >> 3)] |= 1 << (1 & 7);    // Poison Nails (pet bit 1 = command 1025)
            _localPlayer.UpdateFromCommandData(new S2C_0x0AC_CommandData(data));
            var menus = _service.Menus;
            Assert.True(menus.Open(StockUiActionMenu.AbilityMenu));
            for (int i = 0; i < 4; i++) menus.Move(InputAction.MenuDown); // Pet Command (button 5 in these test windows)
            menus.Activate();
            var pet = menus.Top!;
            Assert.Equal(StockUiActionList.PetCommands, pet.ActionList);
            var rage = Assert.Single(pet.ActionRows);
            Assert.Equal((StockUiActionType.PetList, 6), (rage.Type, rage.OpensListType));
            menus.Activate();
            Assert.Equal((StockUiActionList.PetAbilities, 6), (menus.Top!.ActionList, menus.Top.ActionCategory));
            Assert.Equal("Poison Nails", Assert.Single(menus.Top.ActionRows).Name);
            menus.Activate(); // a pact: the cursor on enemies
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
            _service.CancelSubTarget();
        }

        /// <summary>
        /// #739: retail opens the engaged command menu after <c>/attack</c>; it opens when the server confirms the engagement
        /// (S2C 0x037 status engaged), not when the Attack is sent, and a refused attack opens nothing.
        /// </summary>
        [Fact]
        public async Task CommandMenu_OpensWhenTheServerConfirmsAnAttack()
        {
            LoadMenus();
            var menus = _service.Menus;

            await _service.ExecuteCommandAsync("/attack Forest_Hare");
            Assert.Empty(menus.OpenMenus);

            var status = new byte[0x60];
            status[44] = 1; // engaged
            _localPlayer.UpdateFromCharStatus(new S2C_0x037_CharStatus(status));

            Assert.True(_combat.IsEngaged);
            Assert.True(menus.Top!.IsCommandMenu);
        }

        /// <summary>
        /// #686: the service builds the Magic lists from the Blue Mage slots of S2C 0x044 and the status effects of S2C 0x037,
        /// and an open list follows a new 0x044 and the effects.
        /// </summary>
        [Fact]
        public void CommandMenuMagic_FollowsTheBlueMageSlotsAndUnbridledLearning()
        {
            const ushort VenomShell = 513, Sandspin = 524, Thunderbolt = 736;
            LoadMenus();
            _service.Catalog = Gordian.Engine.Tests.Ui.StockUiBlueMagicTests.Catalog();
            Learn(VenomShell, Sandspin, Thunderbolt);
            var job = new byte[92];
            job[4] = (byte)JobId.BlueMage;
            job[68 + (int)JobId.BlueMage] = 99;
            _localPlayer.UpdateFromJobInfo(new S2C_0x01B_JobInfo(job));
            _localPlayer.UpdateVitals(100, 500, 0);
            void SetSpells(params byte[] slots)
            {
                var payload = new byte[S2C_0x044_ExtendedJob.FullPayloadLength];
                payload[0] = (byte)JobId.BlueMage;
                slots.CopyTo(payload, 4);
                Assert.True(_localPlayer.ApplyExtendedJob(new S2C_0x044_ExtendedJob(payload)));
            }
            SetSpells(Sandspin - 512);

            var menus = _service.Menus;
            Assert.True(menus.OpenCommandMenu(new StockUiTargetContext(StockUiTargetKind.Monster, HareId, "Forest_Hare")));
            var magic = menus.OpenActionList(StockUiActionList.Spells, 0, menus.Top!)!;
            Assert.Equal(new[] { "Sandspin", "Thunderbolt" }, magic.ActionRows.Select(r => r.Name));
            Assert.Equal(StockUiActionMenu.UnbridledInactiveText, magic.ActionRows[1].GreyedReason); // greyed until Unbridled Learning (#852)

            // The server's answer to a set (a new S2C 0x044) reaches the open list.
            SetSpells(Sandspin - 512, VenomShell - 512);
            Assert.Equal(new[] { "Venom Shell", "Sandspin", "Thunderbolt" }, magic.ActionRows.Select(r => r.Name));

            // Unbridled Learning (485: low byte 0xE5 in slot 0, its high bits 1) makes Thunderbolt castable.
            var status = new byte[0x60];
            Array.Fill(status, (byte)0xFF, 0, 32);
            status[0] = 0xE5;
            status[72] = 1;
            _localPlayer.UpdateFromCharStatus(new S2C_0x037_CharStatus(status));
            Assert.Equal(new[] { "Venom Shell", "Sandspin", "Thunderbolt" }, magic.ActionRows.Select(r => r.Name));
            Assert.Null(magic.ActionRows[2].GreyedReason);
        }

        private const uint RabbitId = 0x02020203, GuardId = 0x01100101;
        private const ushort RabbitIndex = 26, GuardIndex = 257;

        /// <summary>
        /// Engaged on the hare (an Attack the server took) with a rabbit and a guard NPC about, the engaged command menu up on
        /// the hare, then Confirm on its first row, Switch Target. Returns once the sub-target cursor is up.
        /// </summary>
        private async Task OpenSwitchTargetAsync()
        {
            LoadMenus();
            _world.UpsertEntity(new WorldEntity(RabbitId, RabbitIndex, EntityType.Monster) { Name = "Wild_Rabbit", Position = new Vector3(14, 5, 18), Hpp = 100 });
            _world.UpsertEntity(new WorldEntity(GuardId, GuardIndex, EntityType.Npc) { Name = "Colmaie", Position = new Vector3(12, 5, 24) });
            await _service.ExecuteCommandAsync("/attack Forest_Hare");
            var status = new byte[0x60];
            status[44] = 1; // engaged
            _localPlayer.UpdateFromCharStatus(new S2C_0x037_CharStatus(status));
            var menus = _service.Menus;
            Assert.Equal("Switch Target", menus.Top!.CommandRows[0].Label.Text);
            Assert.Equal(1, menus.Top.SelectedButtonId);
            // Retail's help line for the row, "Select a target to auto-attack." (not attackmo 1's own 513).
            Assert.Equal(37, menus.Top.Menu.Buttons[0].HelpTextId);
            menus.Activate();
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// #770, retail on local LSB (2026-12-03): Switch Target opens the sub-target cursor on the monster being fought, over
        /// the command menu, which stays on screen without input; the cursor has no range colour.
        /// </summary>
        [Fact]
        public async Task SwitchTarget_OpensTheCursorOnTheEngagedMonster_OverTheMenu()
        {
            await OpenSwitchTargetAsync();
            var menus = _service.Menus;

            var picking = _service.SubTargeting!;
            Assert.Equal(("Switch Target", HareId, SubTargetMenus.Stay), (picking.Name, picking.Current.ServerId, picking.Menus));
            Assert.True(menus.Top!.IsCommandMenu);
            Assert.False(menus.Suspended);
            Assert.True(menus.InputHeld); // on screen, but the cursor has the keys and the mouse
            Assert.Null(SubTargetRange.RangeOf(picking, _service.Catalog)); // no range colour (not spell 0's 20 yalms)
        }

        /// <summary>#770, retail: the cursor steps between monsters only, never onto yourself, a player or an NPC.</summary>
        [Fact]
        public async Task SwitchTarget_TakesMonstersOnly()
        {
            await OpenSwitchTargetAsync();

            Assert.False(_service.MoveSubTarget(SelfId));
            Assert.False(_service.MoveSubTarget(GuardId));
            Assert.False(_service.MoveSubTarget(FriendId));
            Assert.True(_service.MoveSubTarget(RabbitId));
        }

        /// <summary>
        /// #770, retail: Confirm sends C2S 0x01A change-target on the picked monster, and the menu stays up, now about it, its
        /// cursor on Switch Target. The engagement stays until the server names the new target.
        /// </summary>
        [Fact]
        public async Task SwitchTarget_Confirm_SendsChangeTarget_AndKeepsTheMenuOnTheNewTarget()
        {
            await OpenSwitchTargetAsync();
            Assert.True(_service.MoveSubTarget(RabbitId));
            int before = SentCount;

            var result = await _service.ConfirmSubTargetAsync();

            Assert.True(result.Success, result.Message);
            Assert.False(_service.Menus.InputHeld);
            Assert.Equal(before + 1, SentCount);
            Assert.Equal((RabbitId, RabbitIndex, CliActionId.ChangeTarget), (LastAction().Target, LastAction().Index, LastAction().Action));
            Assert.Equal(RabbitId, _service.CurrentTarget!.ServerId);
            Assert.Equal(HareId, _combat.TargetServerId);
            var menu = Assert.Single(_service.Menus.OpenMenus);
            Assert.Equal((true, RabbitId, 1), (menu.IsCommandMenu, menu.Target!.Value.TargetServerId, menu.SelectedButtonId));
        }

        /// <summary>#886: Confirm on another monster plays the new target's se10 once, not a second one of its own.</summary>
        [Fact]
        public async Task SwitchTarget_Confirm_PlaysOneTargetSwitch()
        {
            await OpenSwitchTargetAsync();
            Assert.True(_service.MoveSubTarget(RabbitId));
            var cues = new List<StockUiSoundCue>();
            _service.Menus.SoundCue += cues.Add;

            await _service.ConfirmSubTargetAsync();

            Assert.Equal(new[] { StockUiSoundCue.TargetSwitch }, cues);
        }

        /// <summary>#770 (#739): the server's S2C 0x058 for the picked monster moves the engagement; the menu stays on it.</summary>
        [Fact]
        public async Task SwitchTarget_TheServersTargetMovesTheEngagement()
        {
            await OpenSwitchTargetAsync();
            Assert.True(_service.MoveSubTarget(RabbitId));
            await _service.ConfirmSubTargetAsync();

            _combat.ApplyAssistTarget(RabbitId);

            Assert.Equal(RabbitId, _combat.TargetServerId);
            Assert.Equal(RabbitId, Assert.Single(_service.Menus.OpenMenus).Target!.Value.TargetServerId);
        }

        /// <summary>#770, retail: Esc drops the cursor and leaves the menu as it was; nothing is sent.</summary>
        [Fact]
        public async Task SwitchTarget_Cancel_SendsNothing_AndKeepsTheMenu()
        {
            await OpenSwitchTargetAsync();
            int before = SentCount;

            _service.CancelSubTarget();

            Assert.Null(_service.SubTargeting);
            Assert.False(_service.Menus.InputHeld); // the menu takes its keys again
            Assert.Equal(before, SentCount);
            var menu = Assert.Single(_service.Menus.OpenMenus);
            Assert.Equal((true, HareId, 1), (menu.IsCommandMenu, menu.Target!.Value.TargetServerId, menu.SelectedButtonId));
            Assert.Equal(HareId, _service.CurrentTarget!.ServerId);
        }

        /// <summary>#770, retail: Confirm on the monster already fought still sends change-target on it (LandSandBoat answered no 0x058).</summary>
        [Fact]
        public async Task SwitchTarget_ConfirmOnTheEngagedMonster_SendsChangeTargetOnIt()
        {
            await OpenSwitchTargetAsync();

            await _service.ConfirmSubTargetAsync();

            Assert.Equal((HareId, HareIndex, CliActionId.ChangeTarget), (LastAction().Target, LastAction().Index, LastAction().Action));
            Assert.True(Assert.Single(_service.Menus.OpenMenus).IsCommandMenu);
        }

        /// <summary>
        /// #770, retail on local LSB (2026-12-03): the engaged monster dies while the cursor is up; the menu closes but the
        /// cursor stays, and Confirm then engages the pick afresh with an Attack.
        /// </summary>
        [Fact]
        public async Task SwitchTarget_TheEngagedMonsterDies_TheCursorStays_AndConfirmSendsAnAttack()
        {
            await OpenSwitchTargetAsync();
            Assert.True(_service.MoveSubTarget(RabbitId));
            int before = SentCount;

            _localPlayer.UpdateFromCharStatus(new S2C_0x037_CharStatus(new byte[0x60])); // status idle: the engagement ends

            Assert.False(_combat.IsEngaged);
            Assert.Empty(_service.Menus.OpenMenus);
            Assert.Equal(RabbitId, _service.SubTargeting!.Current.ServerId);
            Assert.Equal(before, SentCount);

            await _service.ConfirmSubTargetAsync();

            Assert.False(_service.Menus.InputHeld);
            Assert.Equal((RabbitId, RabbitIndex, CliActionId.Attack), (LastAction().Target, LastAction().Index, LastAction().Action));
        }

        /// <summary>
        /// #770 (the maintainer's retail check on local LSB, 2026-12-04): the engaged monster dies with the cursor on it; the
        /// cursor goes at once, nothing is sent, and the target is dropped.
        /// </summary>
        [Fact]
        public async Task SwitchTarget_TheMonsterUnderTheCursorDies_CancelsTheCursor()
        {
            await OpenSwitchTargetAsync();
            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
            int before = SentCount;
            Assert.True(_world.TryGetByServerId(HareId, out var hare));

            hare!.Hpp = 0;
            hare.AnimationState = 3; // dead
            _world.UpsertEntity(hare);

            Assert.Null(_service.SubTargeting);
            Assert.False(_service.Menus.InputHeld);
            Assert.Null(_service.CurrentTarget);
            Assert.Equal(before, SentCount);
        }

        /// <summary>#770: a monster that is not being fought dies with the cursor on it; the cursor goes at once too.</summary>
        [Fact]
        public async Task SwitchTarget_AnotherMonsterDiesUnderTheCursor_CancelsTheCursor()
        {
            await OpenSwitchTargetAsync();
            Assert.True(_service.MoveSubTarget(RabbitId));
            Assert.True(_world.TryGetByServerId(RabbitId, out var rabbit));

            rabbit!.Hpp = 0;
            rabbit.AnimationState = 3; // dead
            _world.UpsertEntity(rabbit);

            Assert.Null(_service.SubTargeting);
            Assert.True(_combat.IsEngaged);
            Assert.True(Assert.Single(_service.Menus.OpenMenus).IsCommandMenu);
        }

        /// <summary>
        /// #770: the server moves the fight to another monster while the cursor is up (an unasked-for S2C 0x058, #439); the
        /// engaged menu opens on the new target under the cursor, which stays (PROVISIONAL: LandSandBoat did not do this in the
        /// retail check).
        /// </summary>
        [Fact]
        public async Task SwitchTarget_TheServerMovesTheFight_TheMenuOpensOnTheNewTarget_UnderTheCursor()
        {
            await OpenSwitchTargetAsync();
            int before = SentCount;

            _combat.ApplyAssistTarget(RabbitId);

            Assert.NotNull(_service.SubTargeting);
            Assert.True(_service.Menus.InputHeld);
            Assert.Equal(before, SentCount);
            Assert.Equal(RabbitId, _combat.TargetServerId);
            var menu = Assert.Single(_service.Menus.OpenMenus);
            Assert.Equal((true, RabbitId), (menu.IsCommandMenu, menu.Target!.Value.TargetServerId));
        }

        /// <summary>
        /// #770: the engaged menu opened on yourself (one list for any target while engaged) starts the cursor on the monster
        /// being fought, not on you (PROVISIONAL, not captured).
        /// </summary>
        [Fact]
        public async Task SwitchTarget_FromTheEngagedMenuOnYourself_StartsOnTheEngagedMonster()
        {
            await OpenSwitchTargetAsync();
            _service.CancelSubTarget();
            _service.SetTargetByName("Gemini"); // closes the hare's menu
            Assert.True(_service.OpenTargetCommandMenu());
            Assert.Equal(StockUiTargetKind.Self, _service.Menus.CommandMenuTarget!.Value.Kind);

            _service.Menus.Activate();
            for (int i = 0; i < 100 && _service.SubTargeting == null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);

            Assert.Equal(HareId, _service.SubTargeting!.Current.ServerId);
        }

        /// <summary>
        /// #770, retail on local LSB (2026-12-03): the cursor passes over another player's pet (Carbuncle, named by that
        /// player's S2C 0x00D, which Core types a pet, #906), as it does over the player.
        /// </summary>
        [Fact]
        public async Task SwitchTarget_PassesOverAnotherPlayersPet()
        {
            await OpenSwitchTargetAsync();
            _world.UpsertEntity(new PlayerEntity(0x01040404, 12) { Name = "Ledger", Position = new Vector3(13, 5, 21) });
            Assert.True(_world.TryGetByServerId(RabbitId, out var rabbit));
            rabbit!.Type = EntityType.Pet;
            rabbit.OwnerTargetIndex = 12;

            Assert.False(_service.MoveSubTarget(RabbitId));
        }

        /// <summary>#770, retail on local LSB (2026-12-03): the cursor is violet up to 25 yalms and red beyond, never yellow.</summary>
        [Theory]
        [InlineData(24.95f, SubTargetRangeBand.InRange)]
        [InlineData(25.05f, SubTargetRangeBand.OutOfRange)]
        [InlineData(25.5f, SubTargetRangeBand.OutOfRange)]
        public async Task SwitchTarget_IsVioletTo25Yalms_ThenRed(float yalms, SubTargetRangeBand band)
        {
            await OpenSwitchTargetAsync();
            Assert.True(_world.TryGetByServerId(RabbitId, out var rabbit));
            rabbit!.Position = new Vector3(10 + yalms, 5, 20);
            Assert.True(_service.MoveSubTarget(RabbitId));

            Assert.Equal(band, _service.SubTargetBand);
        }

        /// <summary>#770: your own pet is a monster on the wire, but not one to switch to (<c>/attack</c> refuses it too).</summary>
        [Fact]
        public async Task SwitchTarget_PassesOverYourOwnPet()
        {
            _service.PetSnapshot = () => new LocalPet(RabbitId, RabbitIndex, 10, 100, 100, 0, 0, "Wild_Rabbit");
            await OpenSwitchTargetAsync();
            // Core types your own pet a pet from the pet sync (#906).
            Assert.True(_world.TryGetByServerId(RabbitId, out var rabbit));
            rabbit!.Type = EntityType.Pet;

            Assert.False(_service.MoveSubTarget(RabbitId));
        }

        /// <summary>
        /// #906, retail on local LandSandBoat (2026-12-07): Confirm on another player's pet opens the pet list (Magic,
        /// Abilities, Trust, Items), not a monster's Attack and Check.
        /// </summary>
        [Fact]
        public void CommandMenu_OnAnotherPlayersPet_IsThePetList()
        {
            LoadMenus();
            _world.UpsertEntity(new WorldEntity(0x01064847, 1863, EntityType.Pet) { Name = "Luopan", Position = new Vector3(11, 5, 20), Hpp = 100, OwnerTargetIndex = 12 });
            _service.SetTargetByName("Luopan");

            Assert.True(_service.OpenTargetCommandMenu());

            Assert.Equal(StockUiTargetKind.Pet, _service.Menus.CommandMenuTarget!.Value.Kind);
        }

        /// <summary>#739: an engagement the server starts without an Attack of ours (S2C 0x058, then 0x037) opens no menu.</summary>
        [Fact]
        public void CommandMenu_StaysClosedForAnEngagementTheServerStarts()
        {
            LoadMenus();
            _combat.ApplyAssistTarget(HareId);

            var status = new byte[0x60];
            status[44] = 1; // engaged
            _localPlayer.UpdateFromCharStatus(new S2C_0x037_CharStatus(status));

            Assert.True(_combat.IsEngaged);
            Assert.Empty(_service.Menus.OpenMenus);
        }

        [Fact]
        public void CommandMenu_TrustReleaseRow_CombatLock_AndTheMainMenuOverIt()
        {
            var trust = StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.Trust, 0x01FFFF01, "Shantotto", OwnTrust: true));
            Assert.Equal(new[] { "Magic", "Abilities", "Trust", "Items", "Release" }, trust.Select(r => r.Label.Text)); // retail image-25
            // Another player's Trust has no Release (#1067).
            Assert.Equal(new[] { "Magic", "Abilities", "Trust", "Items" },
                StockUiCommandMenu.Compose(new StockUiTargetContext(StockUiTargetKind.Trust, 0x01FFFF02, "Naji")).Select(r => r.Label.Text));
            Assert.Equal((668, StockUiMenuCommand.ReleaseTrust), (trust[^1].Label.Sprite, trust[^1].Entry.Command));
            Assert.Equal(ChatCommandResultKind.ReleaseTrust, ChatCommandRouter.Parse("/retr all").Kind);

            LoadMenus();
            var menus = _service.Menus;
            _service.SetTargetByName("Forest_Hare");
            Assert.True(_service.OpenTargetCommandMenu());
            // The main menu opens over the command menu, and Cancel goes back to it.
            Assert.True(menus.OpenMainMenu());
            Assert.Equal(2, menus.OpenMenus.Count);
            menus.CloseTop();
            Assert.True(menus.Top!.IsCommandMenu);
            // While engaged the command menu cannot be cancelled.
            _combat.Engage(HareId, HareIndex);
            var input = new InputState();
            var cancel = new InputProfile("t", "t");
            cancel.Bind(InputAction.Cancel, new InputChord(GordianKey.Escape));
            input.SetKeyDown(GordianKey.Escape);
            input.Update(cancel, TimeSpan.FromMilliseconds(16));
            menus.ProcessInput(input, TimeSpan.FromMilliseconds(16));
            Assert.True(menus.IsOpen);
            _combat.Disengage();
            input.SetKeyUp(GordianKey.Escape);
            input.Update(cancel, TimeSpan.FromMilliseconds(16));
            input.SetKeyDown(GordianKey.Escape);
            input.Update(cancel, TimeSpan.FromMilliseconds(16));
            menus.ProcessInput(input, TimeSpan.FromMilliseconds(16));
            Assert.False(menus.IsOpen);
        }

        /// <summary>
        /// #1067 (retail on local LSB, 2026-12-11): the command menu offers Release on a Trust you summoned and not on another
        /// player's, even one in your party; without a reported summoner, on a Trust in the party you lead.
        /// </summary>
        [Fact]
        public void CommandMenu_ReleaseOnlyOnYourOwnTrust()
        {
            LoadMenus();
            var menus = _service.Menus;
            _world.UpsertEntity(new WorldEntity(0x01FFFF01, 0x700, EntityType.Trust) { Name = "Volker", Position = new Vector3(11, 5, 20), OwnerTargetIndex = SelfIndex });
            _world.UpsertEntity(new WorldEntity(0x01FFFF02, 0x701, EntityType.Trust) { Name = "Naji", Position = new Vector3(11, 5, 21), OwnerTargetIndex = FriendIndex });
            _party.UpsertMember(new PartyMember { ServerId = SelfId, TargetIndex = SelfIndex, Name = "Gemini", MemberNumber = 0 });
            _party.UpsertMember(new PartyMember { ServerId = 0x01FFFF02, TargetIndex = 0x701, Name = "Naji", MemberNumber = 1 });

            _service.SetTargetByName("Volker");
            Assert.True(_service.OpenTargetCommandMenu());
            Assert.Equal("Release", menus.Top!.CommandRows[^1].Label.Text);
            menus.CloseAll();

            _service.SetTargetByName("Naji");
            Assert.True(_service.OpenTargetCommandMenu());
            Assert.DoesNotContain(menus.Top!.CommandRows, r => r.Entry.Command == StockUiMenuCommand.ReleaseTrust);
            menus.CloseAll();

            // A Trust whose summoner was not reported (0x00E before 0x067) is yours when it is in your party and you lead it,
            // as only the leader calls Trusts.
            _world.UpsertEntity(new WorldEntity(0x01FFFF03, 0x702, EntityType.Trust) { Name = "Kupipi", Position = new Vector3(11, 5, 19) });
            _party.UpsertMember(new PartyMember { ServerId = 0x01FFFF03, TargetIndex = 0x702, Name = "Kupipi", MemberNumber = 2 });
            _service.SetTargetByName("Kupipi");
            Assert.True(_service.OpenTargetCommandMenu());
            Assert.DoesNotContain(menus.Top!.CommandRows, r => r.Entry.Command == StockUiMenuCommand.ReleaseTrust);
            menus.CloseAll();
            _party.UpsertMember(new PartyMember { ServerId = SelfId, TargetIndex = SelfIndex, Name = "Gemini", MemberNumber = 0, IsLeader = true });
            Assert.True(_service.OpenTargetCommandMenu());
            Assert.Equal(StockUiMenuCommand.ReleaseTrust, menus.Top!.CommandRows[^1].Entry.Command);
        }

        [Fact]
        public async Task TargetTokens_FromTheMacroPage()
        {
            // <r>: the tell partner; <ht>: a monster someone called for help on; <ft>, <focust>: not supported, nothing sent.
            _service.Menus.TellTarget = () => "Tarudrake";
            Assert.True((await _service.ExecuteCommandAsync("/ma Cure <r>")).Success);
            Assert.Equal(FriendId, LastAction().Target);
            _world.TryGetByServerId(HareId, out var hare);
            hare!.NamePlate |= NamePlateFlags.CalledForHelp;
            Assert.Equal(HareId, _service.ResolveTargetToken("ht", out _)!.ServerId);
            Assert.Null(_service.ResolveTargetToken("ft", out string? problem));
            Assert.Contains("not supported", problem);
            Assert.Null(_service.ResolveTargetToken("pet", out problem));
            Assert.Equal("You have no pet.", problem);
            Assert.Null(_service.ResolveTargetToken("a10", out problem)); // no alliance
        }

        [Fact]
        public void KeypadMinus_OpensTheMainMenuInEveryPreset()
        {
            var chord = new InputChord(GordianKey.NumPadSubtract);
            Assert.Contains(chord, InputProfile.CreateCompact().GetChords(InputAction.OpenMenu));
            Assert.Contains(chord, InputProfile.CreateFullNumpad().GetChords(InputAction.OpenMenu));
            var old = new InputProfile("old", "saved before");
            old.EnsureKeypadMinusMenuBinding();
            Assert.Contains(chord, old.GetChords(InputAction.OpenMenu));
            var taken = new InputProfile("taken", "minus used elsewhere");
            taken.Bind(InputAction.ToggleWalkRun, chord);
            taken.EnsureKeypadMinusMenuBinding();
            Assert.DoesNotContain(chord, taken.GetChords(InputAction.OpenMenu));
        }

        [Fact]
        public async Task SubTargetCursor_IsTheEntryPointForOtherCallers()
        {
            WorldEntity? picked = null;
            var started = _service.BeginSubTarget("Echo Drops", ActionTargetFlags.Self | ActionTargetFlags.Party,
                entity => { picked = entity; return Task.FromResult(PlayerActionResult.Ok("used")); });
            Assert.True(started.Success);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.False(_service.MoveSubTarget(HareId)); // not allowed
            var result = await _service.ConfirmSubTargetAsync();
            Assert.Equal("used", result.Message);
            Assert.Equal(SelfId, picked!.ServerId);
        }

        [Fact]
        public async Task PartySubTarget_StepsThroughEveryMember_InOtherZonesToo()
        {
            // Round 2 (#489): Chg. Leader, Rmv. Member, Focus and Distribution reach yourself and a member in another zone.
            _party.UpsertMember(new PartyMember { ServerId = SelfId, TargetIndex = SelfIndex, Name = "Gemini", MemberNumber = 0 });
            _party.UpsertMember(new PartyMember { ServerId = 0x01050505, Name = "Gordian", MemberNumber = 1, ZoneId = 250 });
            WorldEntity? picked = null;
            _service.BeginSubTarget("Rmv. Member", ActionTargetFlags.Self | ActionTargetFlags.Party,
                entity => { picked = entity; return Task.FromResult(PlayerActionResult.Ok("")); }, menus: SubTargetMenus.StepAside, walksYou: true);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            uint next = _service.StepPartySubTarget(1);
            Assert.Equal(0x01050505u, next);
            Assert.True(_service.MoveSubTarget(next));
            Assert.Equal(SelfId, _service.StepPartySubTarget(1)); // wraps back to yourself
            await _service.ConfirmSubTargetAsync();
            Assert.Equal(("Gordian", 0x01050505u), (picked!.Name, picked.ServerId));
        }

        /// <summary>The retail Magic and Abilities windows (ROM/119/51). Skipped without the game install.</summary>
        [Fact]
        public void RetailMenus_MagicAndAbilityWindowsResolve()
        {
            string gameDirectory = RetailData.SkipIfMissing();
            var rm = new Gordian.Core.Resources.ResourceManager(gameDirectory);
            rm.InitializeFileTable();
            var library = UiResourceLibrary.Load(rm);
            if (library == null) return;
            foreach (string name in new[] { StockUiActionMenu.MagicCategoryMenu, StockUiActionMenu.CommandMagicCategoryMenu, StockUiActionMenu.AbilityMenu, StockUiActionMenu.CommandAbilityMenu })
            {
                Assert.True(library.TryGetMenu(name, out var menu), name);
                foreach (var button in menu.Buttons.Where(StockUiMenuController.IsSelectable))
                {
                    Assert.True(StockUiMenuEntries.TryGet(name, button.ButtonId, out _), $"{name} button {button.ButtonId}");
                }
            }
            Assert.Equal(8, library.TryGetMenu(StockUiActionMenu.MagicCategoryMenu, out var categories) ? categories.Buttons.Count(StockUiMenuController.IsSelectable) : 0);
            // The Options windows and the info window over the target window (112 x 42, bottom right at 384,208).
            Assert.True(library.TryGetMenu(StockUiActionMenu.OptionsMenu, out _));
            Assert.True(library.TryGetMenu(StockUiActionMenu.BlueOptionsMenu, out _));
            Assert.True(library.TryGetMenu(StockUiActionMenu.InfoMenu, out var info));
            Assert.Equal((384, 208, 112, 42, UiAnchor.BottomRight), (info.Frame.X, info.Frame.Y, info.Frame.Width, info.Frame.Height, info.Frame.Anchor));
            // The list icons (ROM/280/15): the songs' notes are images 32-39, Soul Voice's picture 75.
            Assert.True(library.TryGetGroup(StockUiActionMenu.IconGroup, out var icons));
            Assert.Equal(677, icons.Images.Count);
            var catalog = Gordian.Engine.Actions.ActionCatalog.Load(rm)!;
            Assert.True(catalog.TryFindSpell("Victory March", out var march));
            Assert.Equal((420, 36, 784), (march.Id, march.Icon, march.MenuIndex));
            Assert.True(catalog.TryFindJobAbility("Soul Voice", out _, out var soulVoice));
            Assert.Equal(75, StockUiActionMenu.CommandIcon(soulVoice));
            // Pictures 1000 and up are magico2w's (ROM/324/95, #361): Inner Strength 1065 is image 65 on texture sp2_02_m.
            Assert.True(library.TryGetGroup(StockUiActionMenu.SecondIconGroup, out var second));
            Assert.Equal(89, second.Images.Count);
            Assert.True(catalog.TryFindJobAbility("Inner Strength", out _, out var innerStrength));
            Assert.Equal(1065, StockUiActionMenu.CommandIcon(innerStrength));
            Assert.Same(second.Images[65], StockUiActionMenu.PictureImage(library, 1065));
            Assert.Contains("sp2_02_m", second.Images[65].Parts[0].TextureName);
            Assert.Same(icons.Images[75], StockUiActionMenu.PictureImage(library, 75));
            Assert.Null(StockUiActionMenu.PictureImage(library, 0xFFFF));
            // Job traits at command 1536 + id (LandSandBoat sql/traits.sql: Fencer 107), named in ROM/181/72.
            Assert.Equal("Magic Def. Bonus", catalog.JobAbilityName(StockUiActionMenu.TraitBase + 6 - 512));
            Assert.Equal("Fencer", catalog.JobAbilityName(StockUiActionMenu.TraitBase + 107 - 512));
            // Pet commands at command 1024 + the pet bit: Healing Ruby is LandSandBoat's ability 512.
            Assert.Equal("Healing Ruby", catalog.JobAbilityName(StockUiActionMenu.PetCommandBase - 512));
            // A blood pact's MP cost is +0x06 (retail image-46): Healing Ruby 6, Poison Nails 11, Shining Ruby 44.
            Assert.Equal((6, 11, 44), (catalog.Tables.GetCommand(1024)!.Charges, catalog.Tables.GetCommand(1025)!.Charges, catalog.Tables.GetCommand(1026)!.Charges));
            foreach (string name in new[] { StockUiActionMenu.SpellListMenu, StockUiActionMenu.AbilityListMenu })
            {
                Assert.True(library.TryGetMenu(name, out var list), name);
                Assert.Equal((16, 96, 182, 200, UiAnchor.BottomLeft), (list.Frame.X, list.Frame.Y, list.Frame.Width, list.Frame.Height, list.Frame.Anchor));
                Assert.Equal(StockUiActionMenu.VisibleRows, list.Buttons.Count);
                var first = list.FindButton(1)!;
                Assert.Equal((16, 4, 132, 16), (first.X, first.Y, first.Width, first.Height));
                Assert.Equal(1, first.NavUp); // the end rows link to themselves: the controller scrolls
            }
        }

        [Fact]
        public void Router_SplitsActionNamesAndTargets()
        {
            Assert.Equal(("Cure IV", "<t>"), ChatCommandRouter.SplitActionArguments("Cure IV <t>"));
            Assert.Equal(("Cure IV", "<t>"), ChatCommandRouter.SplitActionArguments("\"Cure IV\" <t>"));
            Assert.Equal(("Shantotto", "<me>"), ChatCommandRouter.SplitActionArguments("\"Shantotto\" <me>"));
            Assert.Equal(("Cure IV", string.Empty), ChatCommandRouter.SplitActionArguments("Cure IV"));
            Assert.Equal(("Cure IV", "<t>"), ChatCommandRouter.SplitActionArguments("'Cure IV' <t>")); // retail, #1493
            Assert.Equal(("1", "Goblin"), ChatCommandRouter.SplitActionArguments("1 Goblin"));
            var parsed = ChatCommandRouter.Parse("/ma Cure <stpc>");
            Assert.Equal((ChatCommandResultKind.CombatCast, "Cure", "<stpc>"), (parsed.Kind, parsed.Message, parsed.TargetName));
        }
    }
}

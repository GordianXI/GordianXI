// tests/Gordian.Engine.Tests/Ui/StockUiBattleFilterTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Xunit;
using Side = Gordian.Engine.Ui.BattleFilterSide;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The Chat Filters' battle rows, as read on the retail client (local LandSandBoat, 2026-12-15, #1195).</summary>
    public class StockUiBattleFilterTests
    {
        private const ushort Hits = 1, Misses = 15, Cures = 7, StartsCasting = 327;

        [Theory]
        [InlineData(Side.You, Side.You, ChatFilter1.DamageYouTake, 0)]
        [InlineData(Side.Party, Side.You, ChatFilter1.DamageYouTake, 0)]
        [InlineData(Side.Foe, Side.You, ChatFilter1.DamageYouTake, 0)]
        [InlineData(Side.Npc, Side.You, ChatFilter1.DamageYouTake, 0)]
        [InlineData(Side.You, Side.Foe, ChatFilter1.AttacksByYou, 0)]
        [InlineData(Side.You, Side.Party, ChatFilter1.AttacksByYou, 0)]
        [InlineData(Side.Party, Side.Party, ChatFilter1.AttacksByParty, 0)]
        [InlineData(Side.Party, Side.Foe, ChatFilter1.AttacksByParty, 0)]
        [InlineData(Side.Party, Side.Alliance, ChatFilter1.AttacksByParty, 0)]
        [InlineData(Side.Foe, Side.Party, ChatFilter1.DamageTakenByParty, 0)]
        [InlineData(Side.Alliance, Side.Party, ChatFilter1.DamageTakenByParty, 0)]
        [InlineData(Side.Other, Side.Party, ChatFilter1.DamageTakenByParty, 0)]
        [InlineData(Side.Alliance, Side.Foe, ChatFilter1.AttacksByAllies, 0)]
        [InlineData(Side.Foe, Side.Alliance, ChatFilter1.DamageTakenByAllies, 0)]
        [InlineData(Side.Foe, Side.Other, 0, ChatFilter2.AttacksByFoes)]
        [InlineData(Side.Foe, Side.Foe, 0, ChatFilter2.AttacksByFoes)]
        [InlineData(Side.Other, Side.Foe, 0, ChatFilter2.DamageTakenByFoes)]
        [InlineData(Side.Npc, Side.Foe, 0, ChatFilter2.DamageTakenByFoes)]
        [InlineData(Side.Other, Side.Npc, ChatFilter1.AttacksByOthers, 0)]
        [InlineData(Side.Npc, Side.Other, 0, ChatFilter2.DamageTakenByOthers)]
        [InlineData(Side.Npc, Side.Npc, ChatFilter1.AttacksByNpcs, 0)]
        public void AHit_IsHiddenByOneRow(Side actor, Side target, ChatFilter1 row1, ChatFilter2 row2)
        {
            Assert.Equal((row1, row2), StockUiBattleFilter.RowFor(BattleFilterKind.Damage, actor, target));
            Assert.True(StockUiBattleFilter.Hides(Hits, actor, target, (uint)row1, (uint)row2));
            Assert.False(StockUiBattleFilter.Hides(Hits, actor, target, ~(uint)row1, ~(uint)row2));
        }

        [Theory]
        [InlineData(Misses, Side.Foe, Side.You, ChatFilter1.AttacksYouEvade, 0)]
        [InlineData(Misses, Side.Npc, Side.Other, 0, ChatFilter2.AttacksEvadedByOthers)]
        [InlineData(Cures, Side.Party, Side.You, ChatFilter1.SpecialActionEffectsByYou, 0)]
        [InlineData(Cures, Side.Other, Side.Other, 0, ChatFilter2.SpecialActionEffectsByOthers)]
        [InlineData(StartsCasting, Side.Foe, Side.Party, ChatFilter1.SpecialActionsStartedByParty, 0)]
        [InlineData(StartsCasting, Side.Npc, Side.Npc, ChatFilter1.SpecialActionsStartedByNpcs, 0)]
        // The damage of a counter and of spikes falls on the actor.
        [InlineData(33, Side.You, Side.Npc, ChatFilter1.DamageYouTake, 0)]
        [InlineData(44, Side.Npc, Side.You, ChatFilter1.AttacksByYou, 0)]
        public void OtherKinds_TakeTheirOwnRow(ushort message, Side actor, Side target, ChatFilter1 row1, ChatFilter2 row2)
        {
            Assert.True(StockUiBattleFilter.Hides(message, actor, target, (uint)row1, (uint)row2));
            Assert.False(StockUiBattleFilter.Hides(message, actor, target, ~(uint)row1, ~(uint)row2));
        }

        [Theory]
        [InlineData(6)]
        [InlineData(16)]
        [InlineData(20)]
        [InlineData(38)]
        [InlineData(170)]
        public void NoRowHides_DefeatsInterruptionsKosSkillUpsAndChecks(ushort message) =>
            Assert.False(StockUiBattleFilter.Hides(message, Side.You, Side.Npc, uint.MaxValue, uint.MaxValue));

        [Fact]
        public void EveryRow_IsOneBit()
        {
            foreach (var kind in new[] { BattleFilterKind.Started, BattleFilterKind.Effect, BattleFilterKind.Damage, BattleFilterKind.Miss })
            foreach (var actor in System.Enum.GetValues<Side>())
            foreach (var target in System.Enum.GetValues<Side>())
            {
                var (f1, f2) = StockUiBattleFilter.RowFor(kind, actor, target);
                Assert.Equal(1, BitOperations.PopCount((uint)f1) + BitOperations.PopCount((uint)f2));
            }
        }

        private const uint Me = 2, Friend = 4, Ally = 5, Stranger = 6, Trust = 0x01000800, Claimed = 0x01000022, Unclaimed = 0x01000023;

        private static CharacterSession Session()
        {
            var session = new CharacterSession("FilterTester" + Guid.NewGuid().ToString("N")[..6], 79, "acct",
                new SessionNetworkManager("127.0.0.1", 54231) { CurrentState = SessionState.ActiveInWorld });
            session.LocalPlayer.ServerId = Me;
            session.World.UpsertEntity(new WorldEntity(Stranger, 12, EntityType.Player) { Name = "Stranger" });
            session.World.UpsertEntity(new WorldEntity(Claimed, 34, EntityType.Monster) { Name = "Claimed", ClaimServerId = Me });
            session.World.UpsertEntity(new WorldEntity(Unclaimed, 35, EntityType.Monster) { Name = "Unclaimed" });
            session.Party.UpsertMember(new PartyMember { ServerId = Me, Name = "Me", PartyNumber = 1 });
            session.Party.UpsertMember(new PartyMember { ServerId = Friend, Name = "Friend", PartyNumber = 1 });
            session.Party.UpsertMember(new PartyMember { ServerId = Trust, Name = "Kupipi", PartyNumber = 1 });
            session.Party.UpsertMember(new PartyMember { ServerId = Ally, Name = "Ally", PartyNumber = 2 });
            return session;
        }

        [Fact]
        public void Session_KnowsEverySide()
        {
            using var session = Session();
            Assert.Equal(new[] { Side.You, Side.Party, Side.Party, Side.Alliance, Side.Other, Side.Foe, Side.Npc, Side.Npc },
                new[] { Me, Friend, Trust, Ally, Stranger, Claimed, Unclaimed, 12345u }.Select(session.BattleSideOf));
        }

        private static List<string> CombatLines(CharacterSession session)
        {
            var lines = new List<ChatLogLine>();
            session.Chat.Log.CopyVisible(1, 50, lines);
            return lines.Where(l => l.Channel == ChatLogChannel.Combat).Select(l => l.Text).ToList();
        }

        [Fact]
        public void Session_DropsTheFilteredLines_ButStillRaisesTheAction()
        {
            using var session = Session();
            session.ActionService.UiSettings.ApplyServer(false, false, 0, (uint)ChatFilter1.AttacksByYou, 0);
            int actions = 0;
            session.Combat.ActionExecuted += _ => actions++;
            CombatActionRecord Hit(uint actor, uint target, bool spikes = false) => new()
            {
                ActorId = actor,
                Category = ActionCategory.BasicAttack,
                Targets = new()
                {
                    new CombatActionTargetRecord
                    {
                        TargetId = target,
                        Results = new()
                        {
                            new CombatActionResult { MessageId = Hits, Param = 5, HasReaction = spikes, ReactionMessageId = 44, ReactionParam = 3 },
                        },
                    },
                },
            };

            session.Combat.RecordAction(Hit(Me, Claimed));
            Assert.Equal(1, actions);
            Assert.Empty(CombatLines(session));

            // The spikes' damage is on you, another row, so only the hit goes.
            session.Combat.RecordAction(Hit(Me, Claimed, spikes: true));
            Assert.Single(CombatLines(session));

            session.Combat.RecordBattleMessage(new CombatMessageRecord { CasterId = Me, TargetId = Claimed, MessageId = Hits, Param = 5, Value = 5 });
            Assert.Single(CombatLines(session));
            session.Combat.RecordBattleMessage(new CombatMessageRecord { CasterId = Me, TargetId = Claimed, MessageId = 6 });
            Assert.Equal(2, CombatLines(session).Count);
        }
    }
}

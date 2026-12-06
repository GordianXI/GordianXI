// tests/Gordian.Engine.Tests/Network/CombatLogFormatterTests.cs
using System.Collections.Generic;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Tests.Actions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Network
{
    public sealed class CombatLogFormatterTests
    {
        private static string? MockEntityResolver(uint id) => id switch
        {
            1001 => "Cybin",
            2001 => "Wild Rabbit",
            3001 => "Goblin Fisher",
            _ => null
        };

        [Fact]
        public void FormatBattleMessage_MonsterCheck_PrintsLevelThenDefenseAndEvasion()
        {
            // LandSandBoat: 174 = even, -1/+1 high/low defense, -3/+3 high/low evasion; Param = level, Value = 64 + difficulty.
            var msg = new CombatMessageRecord { CasterId = 1001, TargetId = 2001, MessageId = 178, Param = 35, Value = 64 };
            Assert.Equal("The Wild Rabbit seems to be level 35 (TW).\nIt seems to have low evasion and defense.",
                CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver));

            msg = new CombatMessageRecord { CasterId = 1001, TargetId = 2001, MessageId = 174, Param = 40, Value = 68 };
            Assert.Equal("The Wild Rabbit seems to be level 40 (EM).", CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver));

            msg = new CombatMessageRecord { CasterId = 1001, TargetId = 2001, MessageId = 172, Param = 50, Value = 71 };
            Assert.Equal("The Wild Rabbit seems to be level 50 (IT).\nIt seems to have high evasion but low defense.",
                CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver));

            msg = new CombatMessageRecord { CasterId = 1001, TargetId = 2001, MessageId = 173, Param = 50, Value = 69 };
            Assert.Equal("The Wild Rabbit seems to be level 50 (T).\nIt seems to have high defense.",
                CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver));

            msg = new CombatMessageRecord { CasterId = 1001, TargetId = 2001, MessageId = 249 };
            Assert.Equal("The Wild Rabbit's strength is impossible to gauge!", CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver));
        }

        [Fact]
        public void FormatBattleMessage_DefeatsTarget_FormatsCorrectly()
        {
            var msg = new CombatMessageRecord
            {
                CasterId = 1001,
                TargetId = 2001,
                MessageId = 6,
                Param = 0,
                Value = 0
            };

            string text = CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver);
            Assert.Equal("Cybin defeats Wild Rabbit.", text);
        }

        [Fact]
        public void FormatBattleMessage_ExperiencePoints_FormatsCorrectly()
        {
            var msg = new CombatMessageRecord
            {
                CasterId = 1001,
                TargetId = 1001,
                MessageId = 8,
                Param = 120,
                Value = 0
            };

            string text = CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver);
            Assert.Equal("Cybin gains 120 experience points.", text);
        }

        [Fact]
        public void FormatBattleMessage_AttackHits_FormatsCorrectly()
        {
            var msg = new CombatMessageRecord
            {
                CasterId = 1001,
                TargetId = 2001,
                MessageId = 1,
                Param = 45,
                Value = 0
            };

            string text = CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver);
            Assert.Equal("Cybin hits Wild Rabbit for 45 points of damage.", text);
        }

        [Fact]
        public void FormatBattleMessage_CriticalHit_FormatsCorrectly()
        {
            var msg = new CombatMessageRecord
            {
                CasterId = 1001,
                TargetId = 2001,
                MessageId = 67,
                Param = 89,
                Value = 0
            };

            string text = CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver);
            Assert.Equal("Cybin scores a critical hit!\nWild Rabbit takes 89 points of damage.", text);
        }

        [Fact]
        public void FormatBattleMessage_MagicDamage_FormatsCorrectly()
        {
            var msg = new CombatMessageRecord
            {
                CasterId = 1001,
                TargetId = 3001,
                MessageId = 2,
                Param = 144, // Fire
                Value = 65
            };

            string text = CombatLogFormatter.FormatBattleMessage(msg, MockEntityResolver, catalog: TestCatalog.Build());
            Assert.Equal("Cybin casts Fire.\nGoblin Fisher takes 65 points of damage.", text);
        }

        [Fact]
        public void FormatAction_BasicAttack_Hit_FormatsCorrectly()
        {
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.BasicAttack,
                ActionId = 0,
                Targets = new List<CombatActionTargetRecord>
                {
                    new()
                    {
                        TargetId = 2001,
                        Results = new List<CombatActionResult>
                        {
                            new()
                            {
                                Resolution = ActionResolution.Hit,
                                Param = 32,
                                MessageId = 1
                            }
                        }
                    }
                }
            };

            var lines = CombatLogFormatter.FormatAction(action, MockEntityResolver);
            Assert.Single(lines);
            Assert.Equal("Cybin hits Wild Rabbit for 32 points of damage.", lines[0]);
        }

        [Fact]
        public void FormatAction_BasicAttack_WithProcAndReaction_FormatsAllLines()
        {
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.BasicAttack,
                ActionId = 0,
                Targets = new List<CombatActionTargetRecord>
                {
                    new()
                    {
                        TargetId = 3001,
                        Results = new List<CombatActionResult>
                        {
                            new()
                            {
                                Resolution = ActionResolution.Hit,
                                Param = 50,
                                MessageId = 1,
                                HasProc = true,
                                ProcKind = ActionProcAddEffect.FireDamage,
                                ProcParam = 10,
                                HasReaction = true,
                                ReactionKind = ActionReactKind.BlazeSpikes,
                                ReactionParam = 4
                            }
                        }
                    }
                }
            };

            var lines = CombatLogFormatter.FormatAction(action, MockEntityResolver);
            Assert.Equal(3, lines.Count);
            Assert.Equal("Cybin hits Goblin Fisher for 50 points of damage.", lines[0]);
            Assert.Equal("Additional effect: Goblin Fisher takes 10 points of FireDamage damage.", lines[1]);
            Assert.Equal("Goblin Fisher's BlazeSpikes deals 4 damage to Cybin.", lines[2]);
        }

        [Fact]
        public void FormatAction_MagicFinish_Cure_FormatsHeal()
        {
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.MagicFinish,
                ActionId = 1, // Cure
                Targets = new List<CombatActionTargetRecord>
                {
                    new()
                    {
                        TargetId = 1001,
                        Results = new List<CombatActionResult>
                        {
                            new()
                            {
                                Resolution = ActionResolution.Hit,
                                Param = 30,
                                MessageId = 7
                            }
                        }
                    }
                }
            };

            var lines = CombatLogFormatter.FormatAction(action, MockEntityResolver, catalog: TestCatalog.Build());
            Assert.Equal(new[] { "Cybin casts Cure.", "Cybin recovers 30 HP." }, lines);
        }

        [Fact]
        public void FormatActionLines_RaiseAccept_PrintsNothing()
        {
            // LandSandBoat's raise accept: spell 0 on the raised character, the Raise animation, message 0. Retail logs no
            // line for it; the fallback used to print "Cybin casts (NULL)." and "Cybin takes 0 points of damage." (#812).
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.MagicFinish,
                ActionId = 0,
                Targets = new List<CombatActionTargetRecord>
                {
                    new() { TargetId = 1001, Results = new List<CombatActionResult> { new() { Resolution = ActionResolution.Hit, Animation = 511 } } }
                }
            };

            Assert.Empty(CombatLogFormatter.FormatActionLines(action, MockEntityResolver, catalog: TestCatalog.Build()));
            Assert.Empty(CombatLogFormatter.FormatAction(action, MockEntityResolver, catalog: TestCatalog.Build()));
        }

        [Fact]
        public void FormatAction_SkillFinish_FastBlade_FormatsDamage()
        {
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.SkillFinish,
                ActionId = 32, // Fast Blade
                Targets = new List<CombatActionTargetRecord>
                {
                    new()
                    {
                        TargetId = 2001,
                        Results = new List<CombatActionResult>
                        {
                            new()
                            {
                                Resolution = ActionResolution.Hit,
                                Param = 78,
                                MessageId = 185
                            }
                        }
                    }
                }
            };

            var lines = CombatLogFormatter.FormatAction(action, MockEntityResolver, catalog: TestCatalog.Build());
            Assert.Equal(new[] { "Cybin uses Fast Blade.", "Wild Rabbit takes 78 points of damage." }, lines);
        }

        [Fact]
        public void FormatAction_SkillFinish_Miss_FormatsMiss()
        {
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.SkillFinish,
                ActionId = 32, // Fast Blade
                Targets = new List<CombatActionTargetRecord>
                {
                    new()
                    {
                        TargetId = 2001,
                        Results = new List<CombatActionResult>
                        {
                            new()
                            {
                                Resolution = ActionResolution.Miss,
                                Param = 0,
                                MessageId = 188
                            }
                        }
                    }
                }
            };

            var lines = CombatLogFormatter.FormatAction(action, MockEntityResolver, catalog: TestCatalog.Build());
            Assert.Single(lines);
            Assert.Equal("Cybin uses Fast Blade, but misses Wild Rabbit.", lines[0]);
        }

        /// <summary>
        /// Action names come from the client's tables through <see cref="Gordian.Engine.Actions.ActionCatalog"/> (#355): job
        /// abilities at command 512 + id (LandSandBoat's ability ids: Berserk 31, Provoke 35), weapon skills at their id,
        /// spells at theirs. The old hand-written list named ability 16 "Berserk" (16 is Mighty Strikes).
        /// </summary>
        [Fact]
        public void ActionNames_ComeFromTheActionCatalog()
        {
            var catalog = TestCatalog.Build();
            Assert.Equal("Berserk", CombatLogFormatter.ResolveAbilityName(TestCatalog.Berserk, catalog: catalog));
            Assert.Equal("Provoke", CombatLogFormatter.ResolveAbilityName(TestCatalog.Provoke, catalog: catalog));
            Assert.Equal("Curing Waltz", CombatLogFormatter.ResolveAbilityName(TestCatalog.CuringWaltz, catalog: catalog));
            Assert.Equal("Ability #16", CombatLogFormatter.ResolveAbilityName(16, catalog: catalog));
            Assert.Equal("Fast Blade", CombatLogFormatter.ResolveWeaponSkillName(TestCatalog.FastBlade, catalog: catalog));
            Assert.Equal("Fire", CombatLogFormatter.ResolveSpellName(TestCatalog.Fire, catalog: catalog));
            Assert.Equal("Shantotto", CombatLogFormatter.ResolveSpellName(TestCatalog.Shantotto, catalog: catalog));

            // A custom resolver wins; without a catalog (no install) the ids print as numbers.
            Assert.Equal("Custom", CombatLogFormatter.ResolveSpellName(TestCatalog.Fire, _ => "Custom", catalog));
            Assert.Equal("Spell #144", CombatLogFormatter.ResolveSpellName(144));
            Assert.Equal("Ability #31", CombatLogFormatter.ResolveAbilityName(31));
            Assert.Equal("Weapon Skill #32", CombatLogFormatter.ResolveWeaponSkillName(32));

            // An ability result in an S2C 0x028 action names the ability by its command row.
            var action = new CombatActionRecord
            {
                ActorId = 1001,
                Category = ActionCategory.AbilityFinish,
                ActionId = TestCatalog.Provoke,
                Targets = new List<CombatActionTargetRecord>
                {
                    new() { TargetId = 2001, Results = new List<CombatActionResult> { new() { Resolution = ActionResolution.Hit, MessageId = 0 } } },
                },
            };
            Assert.Equal("Cybin uses Provoke on Wild Rabbit.", CombatLogFormatter.FormatAction(action, MockEntityResolver, catalog: catalog)[0]);
        }
    }
}

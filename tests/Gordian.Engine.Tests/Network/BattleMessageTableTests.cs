// tests/Gordian.Engine.Tests/Network/BattleMessageTableTests.cs
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Tables;
using Gordian.Engine.Events;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Network
{
    /// <summary>
    /// S2C 0x029 lines worded from the basic-message table (file 7027, #335). The synthetic messages copy the code layout
    /// of the retail table's messages (written by hand from the decoded bytes, not the file).
    /// </summary>
    public class BattleMessageTableTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        private const uint Knot = 0x01000001, Rabbit = 0x01000002;

        private static string? Names(uint id) => id switch { Knot => "Knot", Rabbit => "Wild Rabbit", _ => null };

        private static bool IsMonster(uint id) => id == Rabbit;

        private static byte[] Bytes(params object[] parts)
        {
            var bytes = new List<byte>();
            foreach (var part in parts)
            {
                if (part is string text) bytes.AddRange(Encoding.ASCII.GetBytes(text));
                else bytes.AddRange((byte[])part);
            }
            return bytes.ToArray();
        }

        private static readonly byte[] Prompt = { 0x7F, 0x31, 0x00, 0x07 };
        private static byte[] Article(int entity) => new byte[] { 0x7F, 0x88, (byte)entity };
        private static byte[] Entity(int entity) => new byte[] { 0x01, 0x01, (byte)(0x10 + entity) };
        private static byte[] Verb(int entity) => new byte[] { 0x7F, 0x87, (byte)entity };
        private static byte[] Plural(int number) => new byte[] { 0x7F, 0x86, (byte)number };
        private static byte[] Number(int number) => new byte[] { 0x12, (byte)number };

        /// <summary>The layouts of messages 1, 7, 38, 44, 53 and 565.</summary>
        private static readonly Dictionary<int, byte[]> Table = new()
        {
            [1] = Bytes(Article(0), "[The /]", Entity(0), " ", Verb(0), "[hits/hit] ", Article(1), "[the /]", Entity(1), " for ",
                Number(1), " point", Plural(1), "[/s] of damage.", Prompt),
            [7] = Bytes(Article(0), "[The /]", Entity(0), " ", Verb(0), "[casts/cast] ", new byte[] { 0x10, 0x00 }, ".", new byte[] { 0x07 },
                Article(1), "[The /]", Entity(1), " ", Verb(1), "[recovers/recover] ", Number(1), " HP.", Prompt),
            [38] = Bytes(Article(1), "[The /]", Entity(1), Verb(1), "['s/'] ", new byte[] { 0x05, 0x00 }, " skill rises ",
                new byte[] { 0x7F, 0x9B, 0x01 }, " points.", Prompt),
            [44] = Bytes(Article(1), "[The /]", Entity(1), Verb(1), "['s/'] spikes deal ", Number(3), " point", Plural(3),
                "[/s] of damage to ", Article(0), "[the /]", Entity(0), ".", Prompt),
            [53] = Bytes(Article(1), "[The /]", Entity(1), Verb(1), "['s/'] ", new byte[] { 0x05, 0x00 }, " skill reaches level ",
                Number(1), ".", Prompt),
            [67] = Bytes(Article(0), "[The /]", Entity(0), " ", Verb(0), "[scores/score] a critical hit!", new byte[] { 0x07 },
                new byte[] { 0x7F, 0x84, 0x00 }, Article(1), "[The /]", Entity(1), " ", Verb(1), "[takes/take] ", Number(1), " point",
                Plural(1), "[/s] of damage.", Prompt),
            [85] = Bytes(Article(0), "[The /]", Entity(0), " ", Verb(0), "[casts/cast] ", new byte[] { 0x10, 0x00 }, ".", new byte[] { 0x07 },
                new byte[] { 0x7F, 0x84, 0x00 }, Article(1), "[The /]", Entity(1), " ", Verb(1), "[resists/resist] the spell.", Prompt),
            [70] = Bytes(new byte[] { 0x7F, 0x84, 0x00 }, Article(1), "[The /]", Entity(1), " parries ", Article(0), "[the /]", Entity(0), Verb(0),
                "['s/'] attack with ", new byte[] { 0x7F, 0x91 }, "[his/her] weapon.", Prompt),
            [163] = Bytes("Additional effect: ", Number(2), " point", Plural(2), "[/s] of damage.", Prompt),
            [174] = Bytes("from the table", Prompt),
            [565] = Bytes(Entity(1), " obtains ", new byte[] { 0x7F, 0xB4, 0x00 }, ".", Prompt),
        };

        private static Gordian.Core.Resources.Tables.EventMessage? Lookup(int id) =>
            Table.TryGetValue(id, out var raw) ? EventMessageDecoder.Decode(raw) : null;

        private static string Format(ushort message, uint caster, uint target, uint param, uint value) =>
            CombatLogFormatter.FormatBattleMessage(
                new CombatMessageRecord { MessageId = message, CasterId = caster, TargetId = target, Param = param, Value = value },
                Names, entityTakesArticle: IsMonster, battleMessages: Lookup, catalog: Gordian.Engine.Tests.Actions.TestCatalog.Build());

        [Fact]
        public void SkillUp_UsesTheTableWithTheSkillNameAndTenths()
        {
            Assert.Equal("Knot's bonecraft skill rises 0.1 points.", Format(38, Knot, Knot, 54, 1));
            Assert.Equal("Knot's sword skill rises 2.5 points.", Format(38, Knot, Knot, 3, 25));
            Assert.Equal("Knot's sword skill reaches level 12.", Format(53, Knot, Knot, 3, 12));
        }

        [Fact]
        public void Parry_PicksHisOrHerByTheParryingEntitysSex_AndHisWhenNotKnown()
        {
            // #556: retail's Windower logs: "Evisakar parries the Glassy Thinker's attack with her weapon.", and "with his weapon"
            // for fixed-model monsters ("The Vanguard Defender parries Tarudrake's attack with his weapon.").
            string Parry(uint caster, uint target, bool? female) => CombatLogFormatter.FormatBattleMessage(
                new CombatMessageRecord { MessageId = 70, CasterId = caster, TargetId = target },
                Names, entityTakesArticle: IsMonster, battleMessages: Lookup, catalog: Gordian.Engine.Tests.Actions.TestCatalog.Build(),
                entityIsFemale: id => id == target ? female : null);
            Assert.Equal("Knot parries the Wild Rabbit's attack with her weapon.", Parry(Rabbit, Knot, true));
            Assert.Equal("Knot parries the Wild Rabbit's attack with his weapon.", Parry(Rabbit, Knot, false));
            Assert.Equal("The Wild Rabbit parries Knot's attack with his weapon.", Parry(Knot, Rabbit, null));
            Assert.DoesNotContain("[", Format(70, Knot, Rabbit, 0, 0));
        }

        [Fact]
        public void Hit_PutsTheBeforeAMonsterAndPicksThePlural()
        {
            Assert.Equal("The Wild Rabbit hits Knot for 1 point of damage.", Format(1, Rabbit, Knot, 0, 1));
            Assert.Equal("Knot hits the Wild Rabbit for 12 points of damage.", Format(1, Knot, Rabbit, 0, 12));
        }

        [Fact]
        public void MultiLineMessage_NamesTheSpellAndJoinsLines()
        {
            Assert.Equal("Knot casts Cure.\nThe Wild Rabbit recovers 30 HP.", Format(7, Knot, Rabbit, 1, 30));
        }

        [Fact]
        public void Gil_PrintsTheAmountWithTheWord()
        {
            Assert.Equal("Knot obtains 300 gil.", Format(565, Knot, Knot, 300, 0));
        }

        [Fact]
        public void FallsBackToTheHandWrittenText()
        {
            // A number the packet does not carry (index 3), a message the table lacks, and the monster check.
            Assert.Equal("Knot's spikes deal 5 damage to Wild Rabbit.", Format(44, Rabbit, Knot, 5, 0));
            Assert.Equal("Knot defeats Wild Rabbit.", Format(6, Knot, Rabbit, 0, 0));
            Assert.Equal("The Wild Rabbit seems to be level 40 (EM).", Format(174, Knot, Rabbit, 40, 68));
        }

        private static CombatActionRecord Action(ActionCategory category, uint actionId, CombatActionResult result) => new()
        {
            ActorId = Knot,
            Category = category,
            ActionId = actionId,
            Targets = { new CombatActionTargetRecord { TargetId = Rabbit, Results = new() { result } } },
        };

        private static string[] ActionLines(CombatActionRecord record) =>
            CombatLogFormatter.FormatActionLines(record, Names, entityTakesArticle: IsMonster, battleMessages: Lookup,
                    catalog: Gordian.Engine.Tests.Actions.TestCatalog.Build())
                .Select(l => l.Text).ToArray();

        [Fact]
        public void ActionCriticalHit_IsTwoLinesFromTheTable()
        {
            var lines = CombatLogFormatter.FormatActionLines(
                Action(ActionCategory.BasicAttack, 0, new CombatActionResult { Resolution = ActionResolution.Hit, Param = 25, MessageId = 67 }),
                Names, entityTakesArticle: IsMonster, battleMessages: Lookup);

            Assert.Equal(new[] { "Knot scores a critical hit!", "The Wild Rabbit takes 25 points of damage." }, lines.Select(l => l.Text));
            Assert.All(lines, l => Assert.Equal(CombatLogLinePart.Primary, l.Part));
        }

        [Fact]
        public void ActionSpell_WithAddedEffectAndResist_UsesNumbersZeroToTwoAndTheModifier()
        {
            Assert.Equal(new[] { "Knot casts Fire.", "Resist! The Wild Rabbit resists the spell." },
                ActionLines(Action(ActionCategory.MagicFinish, 144,
                    new CombatActionResult { Resolution = ActionResolution.Hit, MessageId = 85, Modifier = (uint)ActionResultFlags.Resist })));

            Assert.Equal(new[] { "Knot scores a critical hit!", "The Wild Rabbit takes 9 points of damage.", "Additional effect: 4 points of damage." },
                ActionLines(Action(ActionCategory.BasicAttack, 0, new CombatActionResult
                {
                    Resolution = ActionResolution.Hit, Param = 9, MessageId = 67, HasProc = true, ProcParam = 4, ProcMessageId = 163,
                })));
        }

        [Fact]
        public void ActionReaction_ReadsNumberThree()
        {
            // Spikes (message 44 "{12 03} points"): the target's spikes hurt the attacker.
            Assert.Equal("The Wild Rabbit's spikes deal 6 points of damage to Knot.",
                ActionLines(Action(ActionCategory.BasicAttack, 0, new CombatActionResult
                {
                    Resolution = ActionResolution.Hit, Param = 9, MessageId = 1, HasReaction = true, ReactionParam = 6, ReactionMessageId = 44,
                })).Last());
        }

        [Fact]
        public void ActionWithAMessageTheTableLacks_KeepsTheHandWrittenText()
        {
            Assert.Equal(new[] { "Knot hits Wild Rabbit for 9 points of damage." },
                ActionLines(Action(ActionCategory.BasicAttack, 0, new CombatActionResult { Resolution = ActionResolution.Hit, Param = 9, MessageId = 15 })));
        }

        [Fact]
        public void TrustSummonFinish_WithMessageZero_PrintsNoLine()
        {
            // #815: a Trust's summon finishes with message 0 ("dummy" in the table); retail logs nothing for it, where the
            // hand-written text used to print "Knot casts Kupipi." and "Knot takes 0 points of damage.".
            Assert.Empty(ActionLines(Action(ActionCategory.MagicFinish, 898, new CombatActionResult { Resolution = ActionResolution.Hit, Animation = 939 })));
        }

        [Fact]
        public void ResultWithMessageZero_StillPrintsItsAddedEffectAndReaction()
        {
            Assert.Equal(new[] { "Additional effect: 12 points of damage." },
                ActionLines(Action(ActionCategory.BasicAttack, 0,
                    new CombatActionResult { Resolution = ActionResolution.Hit, HasProc = true, ProcParam = 12, ProcMessageId = 163 })));
            Assert.Equal(new[] { "The Wild Rabbit's spikes deal 6 points of damage to Knot." },
                ActionLines(Action(ActionCategory.BasicAttack, 0,
                    new CombatActionResult { Resolution = ActionResolution.Hit, HasReaction = true, ReactionParam = 6, ReactionMessageId = 44 })));
        }

        [Fact]
        public void Decoder_ReadsTheBasicMessageCodes()
        {
            var message = EventMessageDecoder.Decode(Table[38]);
            Assert.Contains(message.Segments, s => s.Kind == EventMessageSegmentKind.ActionName && s.Code == 0x05 && s.Argument == 0);
            Assert.Contains(message.Segments, s => s.Kind == EventMessageSegmentKind.Number && s.Code == 0x9B && s.Argument == 1);
            Assert.Contains(message.Segments, s => s.Kind == EventMessageSegmentKind.Selector && s.Code == 0x87);
            Assert.DoesNotContain(message.Segments, s => s.Kind == EventMessageSegmentKind.Name && s.Code != 0x11);

            // 0x7F 0xB7 takes an argument byte: the text after it stays text.
            var attribute = EventMessageDecoder.Decode(Bytes(new byte[] { 0x7F, 0xB7, 0x00 }, " attribute", Prompt));
            Assert.Equal("attribute", attribute.ToPlainText());
            // 0x7F 0x8F n: a job ability name.
            var ability = EventMessageDecoder.Decode(Bytes("uses ", new byte[] { 0x7F, 0x8F, 0x00 }, ".", Prompt));
            Assert.Contains(ability.Segments, s => s.Kind == EventMessageSegmentKind.ActionName && s.Code == 0x8F);
        }

        [Fact]
        public void MonsterSkill_IsNamedFromTheMonsterAbilityNames_WeaponSkillsFromTheCommandTable()
        {
            // #556: the 0x7F 0x16 name of a mob skill (id 256 and up) is entry id - 256 of file 7035, not command row id
            // ("Fafnir uses Diffusion." was command row 688).
            var catalog = Gordian.Engine.Tests.Actions.TestCatalog.Build();
            var withMonsters = new Gordian.Engine.Actions.ActionCatalog(catalog.Tables, catalog.SpellName, id => id == 688 ? "Diffusion" : catalog.WeaponSkillName(id))
            {
                MonsterAbilityNames = entry => entry == 696 ? "Spike Flail" : null,
            };
            Assert.Equal("Spike Flail", CombatLogFormatter.ResolveWeaponSkillName(952, catalog: withMonsters));
            Assert.Equal("Weapon Skill #944", CombatLogFormatter.ResolveWeaponSkillName(944, catalog: withMonsters));
        }

        /// <summary>The monster ability names (file 7035) against LandSandBoat's mob skill ids. Skipped without the game install.</summary>
        [Fact]
        public void RetailMonsterAbilityNames_MatchLandSandBoatsMobSkillIds()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var catalog = Gordian.Engine.Actions.ActionCatalog.Load(rm)!;
            Assert.Equal("Foot Kick", catalog.CombatSkillName(257));
            Assert.Equal("Heat Wave", catalog.CombatSkillName(512));
            Assert.Equal("Meteorite", catalog.CombatSkillName(910));
            Assert.Equal("Spike Flail", catalog.CombatSkillName(952));
        }

        /// <summary>
        /// An interrupted start (LSB's "spwh" / "spit" / "splg" with message 0) prints no line; it used to fall back to
        /// "Gemini acts on Gemini (MagicStart): 0 points." (GordianXI chat logs, 2026-11-28 to 12-02; #633 audit).
        /// </summary>
        [Theory]
        [InlineData(ActionCategory.MagicStart)]
        [InlineData(ActionCategory.ItemStart)]
        [InlineData(ActionCategory.RangedStart)]
        [InlineData(ActionCategory.SkillStart)]
        public void InterruptedStart_PrintsNothing(ActionCategory category)
        {
            Assert.Empty(ActionLines(Action(category, 0x6B627073, new CombatActionResult { MessageId = 0 })));
        }

        /// <summary>
        /// Basic message 711 (LandSandBoat TRUST_PARTY_MESSAGE, S2C 0x02D): "(" entity 0 ") " then 0x01 kind 0x88 naming
        /// number 0's row of the Trust message table (#815; the layout of the retail message, written by hand).
        /// </summary>
        [Fact]
        public void TrustPartyMessage_NamesTheTrustsLineByItsKind88Tag()
        {
            var raw = Bytes("(", Entity(0), ") ", new byte[] { 0x01, 0x05, EventMessageFormatter.TrustMessageKind, 0x82, 0x80, 0x80, 0x80 }, Prompt);
            var context = new SimpleMessageContext(new[] { 201, 0 },
                resolveName: (kind, id) => kind == EventMessageFormatter.TrustMessageKind && id == 201 ? "Trust line 201" : null)
            {
                Entities = new MessageEntity?[] { new MessageEntity("Kupipi"), new MessageEntity("Knot") },
            };

            Assert.Equal(new[] { "(Kupipi) Trust line 201" }, EventMessageFormatter.FormatLines(EventMessageDecoder.Decode(raw), context));
        }

        /// <summary>
        /// The retail tables: message 711 with LandSandBoat's numbers prints the Trust's line as the retail client did for
        /// Kupipi's summon (id 201) on local LandSandBoat, 2026-12-06: "(Kupipi) You can entrust e～verything to the
        /// meticulous Kupipi!" (the issue's other Trust, Monberaux, is row 12001). Skipped without the game install.
        /// </summary>
        [Fact]
        public void RetailTable_TrustPartyMessage_PrintsTheTrustsLine()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var message = new ClientMessageTables(rm.LoadDatBytesByFileId).BattleMessages!.GetMessage(711)!;

            string Line(string trust, int id) => Assert.Single(EventMessageFormatter.FormatLines(message,
                new SimpleMessageContext(new[] { id, 0 }, resolveName: (kind, row) => EventMessageNames.Resolve(rm, kind, row))
                {
                    Entities = new MessageEntity?[] { new MessageEntity(trust), new MessageEntity("Gemini") },
                }));

            Assert.Equal("(Kupipi) You can entrust e～verything to the meticulous Kupipi!", Line("Kupipi", 201));
            Assert.Equal("(Monberaux) I am Doctor Monberaux. My services are available for any affliction.", Line("Monberaux", 12001));
        }

        /// <summary>
        /// A monster TP move on LandSandBoat (#633): category 7 (SkillStart) with message 43 (MsgBasic ReadiesWeaponskill) and
        /// the skill id as the result's value, sent when the move has a prepare time (LSB <c>CMobSkillState</c>; Fafnir's
        /// Dragon Breath, mob skill 953, prepares 2 s), then category 11 with the move's id as the action id. Read from the
        /// retail table and monster ability names: "The Fafnir readies Dragon Breath." then "... uses Dragon Breath." and the
        /// damage line. Skipped without the game install.
        /// </summary>
        [Fact]
        public void RetailTable_MonsterTpMovePrintsReadiesThenUsesAndItsResult()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var table = new ClientMessageTables(rm.LoadDatBytesByFileId).BattleMessages!;
            var catalog = Gordian.Engine.Actions.ActionCatalog.Load(rm);
            const uint Fafnir = 0x01104801;
            string? Name(uint id) => id == Fafnir ? "Fafnir" : id == Knot ? "Gemini" : null;

            var readies = CombatLogFormatter.FormatActionLines(
                new CombatActionRecord
                {
                    ActorId = Fafnir, Category = ActionCategory.SkillStart, ActionId = 1702125923, // FourCC SkillUse
                    Targets = { new CombatActionTargetRecord { TargetId = Knot, Results = new() { new CombatActionResult { Param = 953, MessageId = 43 } } } },
                },
                Name, entityTakesArticle: id => id == Fafnir, battleMessages: table.GetMessage, catalog: catalog);
            Assert.Equal(new[] { "The Fafnir readies Dragon Breath." }, readies.Select(l => l.Text));
            Assert.Contains(readies[0].Runs!, r => r.Category == ChatLogRunCategory.Ability && readies[0].Text.Substring(r.Start, r.Length) == "Dragon Breath");

            var uses = CombatLogFormatter.FormatActionLines(
                new CombatActionRecord
                {
                    ActorId = Fafnir, Category = ActionCategory.MobSkillFinish, ActionId = 953,
                    Targets = { new CombatActionTargetRecord { TargetId = Knot, Results = new() { new CombatActionResult { Param = 312, MessageId = 185 } } } },
                },
                Name, entityTakesArticle: id => id == Fafnir, battleMessages: table.GetMessage, catalog: catalog);
            Assert.Equal(new[] { "The Fafnir uses Dragon Breath.", "Gemini takes 312 points of damage." }, uses.Select(l => l.Text));
        }

        /// <summary>
        /// The retail table (ROM/27/72): message 38 against the retail wording "Gemini's bonecraft skill rises 0.1 points."
        /// (capture 2026-10-07), and a monster's hit. Skipped without the game install.
        /// </summary>
        [Fact]
        public void RetailTable_WordsSkillUpsAndHitsLikeRetail()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            // File id 7027 resolves to ROM/27/72 (checked against the file table 2026-10-10).
            Assert.Equal(rm.LoadDatBytes(Path.Combine("ROM", "27", "72.DAT")), rm.LoadDatBytesByFileId(ClientMessageTables.BattleMessagesFileId));
            var tables = new ClientMessageTables(rm.LoadDatBytesByFileId);
            var table = tables.BattleMessages;
            Assert.NotNull(table);
            Assert.Equal(1024, table!.Count);

            string Retail(ushort message, uint caster, uint target, uint param, uint value) =>
                CombatLogFormatter.FormatBattleMessage(
                    new CombatMessageRecord { MessageId = message, CasterId = caster, TargetId = target, Param = param, Value = value },
                    id => id == Knot ? "Gemini" : Names(id), entityTakesArticle: IsMonster, battleMessages: table.GetMessage);

            Assert.Equal("Gemini's bonecraft skill rises 0.1 points.", Retail(38, Knot, Knot, 54, 1));
            Assert.Equal("Gemini's bonecraft skill reaches level 5.", Retail(53, Knot, Knot, 54, 5));
            Assert.Equal("The Wild Rabbit hits Gemini for 3 points of damage.", Retail(1, Rabbit, Knot, 0, 3));
            Assert.Equal("Gemini defeats the Wild Rabbit.", Retail(6, Knot, Rabbit, 0, 0));
            Assert.Equal("Gemini obtains 120 gil.", Retail(565, Knot, Knot, 120, 0));
            // A job ability still recasting: retail's "Time left: (0:03:25)" for 205 s (#1119).
            Assert.Equal("Time left: (0:03:25)", Retail(202, Knot, Knot, 205, 0));
            Assert.Equal("Time left until next use: (0:03:25)", Retail(200, Knot, Knot, 205, 0));

            // S2C 0x028 reads the same table: a critical hit is two lines, a monster's spell and its effect too.
            var crit = CombatLogFormatter.FormatActionLines(
                Action(ActionCategory.BasicAttack, 0, new CombatActionResult { Resolution = ActionResolution.Hit, Param = 25, MessageId = 67 }),
                id => id == Knot ? "Gemini" : Names(id), entityTakesArticle: IsMonster, battleMessages: table.GetMessage);
            Assert.Equal(new[] { "Gemini scores a critical hit!", "The Wild Rabbit takes 25 points of damage." }, crit.Select(l => l.Text));
            var spell = CombatLogFormatter.FormatActionLines(
                new CombatActionRecord
                {
                    ActorId = Rabbit, Category = ActionCategory.MagicFinish, ActionId = 144,
                    Targets = { new CombatActionTargetRecord { TargetId = Knot, Results = new() { new CombatActionResult { Param = 30, MessageId = 2 } } } },
                },
                id => id == Knot ? "Gemini" : Names(id), entityTakesArticle: IsMonster, battleMessages: table.GetMessage,
                catalog: Gordian.Engine.Actions.ActionCatalog.Load(rm));
            Assert.Equal(new[] { "The Wild Rabbit casts Fire.", "Gemini takes 30 points of damage." }, spell.Select(l => l.Text));
        }
    }
}

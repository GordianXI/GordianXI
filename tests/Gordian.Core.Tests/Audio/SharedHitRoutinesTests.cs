// tests/Gordian.Core.Tests/Audio/SharedHitRoutinesTests.cs
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Graphics;
using Xunit;
using static Gordian.Tests.Shared.SharedHitRoutineBuilder;

namespace Gordian.Core.Tests.Audio
{
    /// <summary>The shared <c>ROM/0/0</c> hit routines' conditionals and the sounds (#328) and effects (#699) they reach.</summary>
    public class SharedHitRoutinesTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        /// <summary>A player character's server id and a monster's (West Ronfaure's Tree Crab), as in the #699 captures.</summary>
        private const uint Player = 3, Monster = 0x01064001;

        private readonly ITestOutputHelper _output;

        public SharedHitRoutinesTests(ITestOutputHelper output) => _output = output;

        /// <summary>
        /// if (r28 == 1) { sound a } else { if (r2B &amp; 2) { generator b } }, as <c>dam0</c> / <c>crtl</c> are built; links followed.
        /// </summary>
        [Fact]
        public void Conditionals_PickTheBranch_ByTheResultFields()
        {
            var routines = new Dictionary<string, byte[]>
            {
                ["dada"] = Routine(Named(0x03, "pick")),
                ["pick"] = Routine(
                    NestIn(),
                    PushRegister(0x28), PushConstant(1), Operator(0x0C), Command(0x64, 0, 0, 0, 0),
                    NestIn(), Named(0x0A, "snda"), NestOut(),
                    Command(0x67, 0, 0, 0, 0),
                    NestIn(),
                    PushRegister(0x2B), PushConstant(2), Operator(0x11), Command(0x64, 0, 0, 0, 0),
                    NestIn(), Named(0x02, "genb"), NestOut(),
                    NestOut(),
                    NestOut())
            };
            var shared = SharedHitRoutines.FromPayloads(routines, n => n == "snda" ? 100 : 0, n => n == "genb" ? 200 : 0);

            Assert.Equal([100], shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Miss }, Monster));
            Assert.Equal([200], shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 3 }, Monster));
            Assert.Empty(shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 1 }, Monster));
        }

        /// <summary>
        /// Shared routines for the effect tests (#699): a critical hit (<c>info</c> 2) starts <c>crit</c> and the sound-only
        /// <c>csnd</c>; Blaze Spikes run <c>sb00</c> on the target with op 0x09, which starts <c>hitx</c>; every hit starts
        /// <c>none</c>, which spawns nothing. A ranged hit's <c>ldad</c> runs the same critical hit.
        /// </summary>
        private static SharedHitRoutines EffectRoutines() => SharedHitRoutines.FromPayloads(new Dictionary<string, byte[]>
        {
            ["dada"] = Routine(Named(0x03, "none"), Named(0x03, "pick"), Named(0x03, "dam0")),
            ["ldad"] = Routine(Named(0x03, "pick")),
            ["none"] = Routine(Command(0x20, 0, 0, 0, 0)),
            ["pick"] = Routine(NestIn(), IfEqual(0x2B, 2, Named(0x03, "crit"), Named(0x03, "csnd")), NestOut()),
            ["crit"] = Routine(Named(0x02, "g290")),
            ["csnd"] = Routine(Named(0x02, "g29s")),
            ["dam0"] = Routine(NestIn(), IfEqual(0x33, 1, Named(0x09, "sb00")), NestOut()),
            ["sb00"] = Routine(Named(0x02, "gs00"), Named(0x03, "hitx")),
            ["hitx"] = Routine(Named(0x02, "g030")),
        }, _ => 0, n => n == "g29s" ? 5031 : 0);

        public static TheoryData<ActionCategory, CombatActionResult, SharedHitEffect[]> EffectCases => new()
        {
            // A normal hit: none spawns nothing.
            { ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit }, [] },
            // A critical hit: crit, not the sound-only csnd.
            { ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 }, [new SharedHitEffect("crit", false)] },
            // Spikes: sb00 on the target, once (not its hitx again).
            { ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, HasReaction = true, ReactionKind = ActionReactKind.BlazeSpikes }, [new SharedHitEffect("sb00", true)] },
            // A ranged critical hit through ldad.
            { ActionCategory.RangedFinish, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 }, [new SharedHitEffect("crit", false)] },
            // A spell's result links no hit routine.
            { ActionCategory.MagicFinish, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 }, [] },
        };

        /// <summary>#699: a hit's shared effects are the routines that spawn particle generators and choose nothing.</summary>
        [Theory]
        [MemberData(nameof(EffectCases))]
        public void HitEffects_AreThePlainGeneratorRoutines_TheResultReaches(ActionCategory category, CombatActionResult result, SharedHitEffect[] expected) =>
            Assert.Equal(expected, EffectRoutines().HitEffects(category, result, Monster));

        /// <summary>
        /// Register 0x38 is set when the attacker is a player character (#699): a server id below 0x01000000; a monster, a
        /// Trust or pet (dynamic entities, 0x01...) and an unknown attacker (0) leave it clear. No result field reaches it.
        /// The pet and Trust ids are a retail capture's (AmigoSabotender and Volker, 2026-11-29): their critical hits drew
        /// <c>hi29</c>.
        /// </summary>
        [Theory]
        [InlineData(Player, 1)]
        [InlineData(0x00FFFFFFu, 1)]
        [InlineData(0x01000000u, 0)]
        [InlineData(Monster, 0)]
        [InlineData(0x01064806u, 0)]
        [InlineData(0x01064808u, 0)]
        [InlineData(0u, 0)]
        public void Register38_IsSet_ForAPlayerAttacker(uint attackerId, int expected)
        {
            Assert.Equal(expected, SharedHitRoutines.Register(0x38, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 }, attackerId));
            Assert.Equal(expected, SharedHitRoutines.Register(0x38, new CombatActionResult { Info = 31, Scale = 31, Modifier = uint.MaxValue }, attackerId));
        }

        /// <summary>
        /// <c>crtl</c> as retail builds it (#699): if (r2B &amp; 2) { if (r38) { hi14 } else { hi29 } }. A player's critical
        /// hit starts <c>hi14</c> and plays its <c>g14s</c> (5008), a monster's <c>hi29</c> and <c>g29s</c> (5031); asked of
        /// one instance in turn, so the cache keeps the two apart. A normal hit starts neither.
        /// </summary>
        [Fact]
        public void CriticalHit_StartsHi14ForAPlayer_AndHi29ForAMonster()
        {
            var shared = SharedHitRoutines.FromPayloads(new Dictionary<string, byte[]>
            {
                ["dada"] = Routine(Named(0x03, "crtl")),
                ["crtl"] = Routine(
                    NestIn(),
                    PushRegister(0x2B), PushConstant(2), Operator(0x11), Command(0x64, 0, 0, 0, 0),
                    NestIn(),
                    PushRegister(0x38), Command(0x64, 0, 0, 0, 0),
                    NestIn(), Named(0x03, "hi14"), NestOut(),
                    Command(0x67, 0, 0, 0, 0),
                    NestIn(), Named(0x03, "hi29"), NestOut(),
                    NestOut(),
                    NestOut()),
                ["hi14"] = Routine(Named(0x02, "g14s"), Named(0x02, "g140")),
                ["hi29"] = Routine(Named(0x02, "g29s"), Named(0x02, "g290")),
            }, _ => 0, n => n switch { "g14s" => 5008, "g29s" => 5031, _ => 0 });
            var critical = new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 };

            Assert.Equal([new SharedHitEffect("hi14", false)], shared.HitEffects(ActionCategory.BasicAttack, critical, Player));
            Assert.Equal([new SharedHitEffect("hi29", false)], shared.HitEffects(ActionCategory.BasicAttack, critical, Monster));
            Assert.Equal([new SharedHitEffect("hi14", false)], shared.HitEffects(ActionCategory.BasicAttack, critical, Player));
            Assert.Equal([5008], shared.HitSounds(ActionCategory.BasicAttack, critical, Player));
            Assert.Equal([5031], shared.HitSounds(ActionCategory.BasicAttack, critical, Monster));
            Assert.Empty(shared.HitEffects(ActionCategory.BasicAttack, critical with { Info = 0 }, Player));
        }

        /// <summary>
        /// The cache keeps each hit routine's answer apart: the same spikes result reaches <c>sb00</c> through a swing's
        /// <c>dada</c> and nothing through a ranged attack's <c>ldad</c>, asked of one instance in turn.
        /// </summary>
        [Fact]
        public void HitEffects_AreCachedPerHitRoutine()
        {
            var shared = EffectRoutines();
            var spikes = new CombatActionResult { Resolution = ActionResolution.Hit, HasReaction = true, ReactionKind = ActionReactKind.BlazeSpikes };
            Assert.Equal([new SharedHitEffect("sb00", true)], shared.HitEffects(ActionCategory.BasicAttack, spikes, Monster));
            Assert.Empty(shared.HitEffects(ActionCategory.RangedFinish, spikes, Monster));
            Assert.Equal([new SharedHitEffect("sb00", true)], shared.HitEffects(ActionCategory.BasicAttack, spikes, Monster));
        }

        /// <summary>
        /// A routine that runs something on the other actor (op 0x09) is not run whole by the effect player, so it is not an
        /// effect even when it spawns a generator; without the 0x09 it is.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ARoutineWithAnOtherActorLink_IsNotAnEffect(bool linksTheOtherActor)
        {
            var mixed = linksTheOtherActor
                ? Routine(Named(0x02, "g000"), Named(0x09, "damg"))
                : Routine(Named(0x02, "g000"));
            var shared = SharedHitRoutines.FromPayloads(new Dictionary<string, byte[]>
            {
                ["dada"] = Routine(Named(0x03, "mixd")),
                ["mixd"] = mixed,
            }, _ => 0, _ => 0);
            var effects = shared.HitEffects(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit }, Monster);
            Assert.Equal(linksTheOtherActor ? [] : [new SharedHitEffect("mixd", false)], effects);
        }

        /// <summary>A ranged critical hit sounds through <c>ldad</c> as a swing's does through <c>dada</c>.</summary>
        [Fact]
        public void RangedHit_SoundsThroughItsOwnHitRoutine() =>
            Assert.Equal([5031], EffectRoutines().HitSounds(ActionCategory.RangedFinish, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 }, Monster));

        /// <summary>
        /// The target's reaction routine by the hit routine's choice (retail <c>dam0</c> / <c>daml</c>, #699): a ranged hit
        /// picks <c>ldam</c>; a miss and a spell's result pick none.
        /// </summary>
        [Theory]
        [InlineData(ActionCategory.BasicAttack, ActionResolution.Hit, "damg")]
        [InlineData(ActionCategory.BasicAttack, ActionResolution.Guard, "gurd")]
        [InlineData(ActionCategory.BasicAttack, ActionResolution.Parry, "pary")]
        [InlineData(ActionCategory.BasicAttack, ActionResolution.Block, "gur1")]
        [InlineData(ActionCategory.BasicAttack, ActionResolution.Miss, null)]
        [InlineData(ActionCategory.None, ActionResolution.Hit, "damg")]
        [InlineData(ActionCategory.RangedFinish, ActionResolution.Hit, "ldam")]
        [InlineData(ActionCategory.RangedFinish, ActionResolution.Parry, "pary")]
        [InlineData(ActionCategory.RangedFinish, ActionResolution.Block, null)]
        [InlineData(ActionCategory.MagicFinish, ActionResolution.Hit, null)]
        public void ReactionRoutine_ByCategoryAndResolution(ActionCategory category, ActionResolution resolution, string? expected) =>
            Assert.Equal(expected, SharedHitRoutines.ReactionRoutine(category, resolution));

        /// <summary>
        /// On the retail file: a normal hit reaches no shared sound (<c>atpr</c>'s <c>wapr</c> has none), a critical hit its
        /// <c>crtl</c> sounds, an Enfire additional effect <c>hit3</c>'s, Blaze Spikes <c>sb00</c>'s (5045).
        /// </summary>
        [Fact]
        public void Retail_SoundsByResult()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var shared = SharedHitRoutines.Parse(rm.LoadDatBytes(Path.Combine("ROM", "0", "0.DAT"))!);
            Assert.True(shared.HasRoutine("dada"));

            var plain = shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit }, Monster);
            var critical = shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, Info = 2 }, Monster);
            var enfire = shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, HasProc = true, ProcKind = (ActionProcAddEffect)1 }, Monster);
            var spikes = shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Hit, HasReaction = true, ReactionKind = ActionReactKind.BlazeSpikes }, Monster);
            _output.WriteLine($"plain [{string.Join(",", plain)}] critical [{string.Join(",", critical)}] enfire [{string.Join(",", enfire)}] spikes [{string.Join(",", spikes)}]");

            Assert.Empty(plain);
            Assert.NotEmpty(critical);
            Assert.NotEmpty(enfire);
            Assert.Contains(5045, spikes);
            Assert.Empty(shared.HitSounds(ActionCategory.BasicAttack, new CombatActionResult { Resolution = ActionResolution.Miss }, Monster));
        }

        /// <summary>
        /// On the retail file (#699, read 2026-11-29): a normal hit starts no shared effect, a monster's critical hit
        /// <c>hi29</c> and a player's <c>hi14</c>, Enfire <c>hit3</c>, Blaze Spikes <c>sb00</c> on the target; a ranged
        /// critical hit picks the same way.
        /// </summary>
        [Fact]
        public void Retail_EffectsByResult()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            rm.InitializeFileTable();
            var shared = SharedHitRoutines.Parse(rm.LoadDatBytes(Path.Combine("ROM", "0", "0.DAT"))!);
            var hit = new CombatActionResult { Resolution = ActionResolution.Hit };

            Assert.Empty(shared.HitEffects(ActionCategory.BasicAttack, hit, Monster));
            Assert.Equal([new SharedHitEffect("hi29", false)], shared.HitEffects(ActionCategory.BasicAttack, hit with { Info = 2 }, Monster));
            Assert.Equal([new SharedHitEffect("hit3", false)], shared.HitEffects(ActionCategory.BasicAttack, hit with { HasProc = true, ProcKind = (ActionProcAddEffect)1 }, Monster));
            Assert.Equal([new SharedHitEffect("sb00", true)], shared.HitEffects(ActionCategory.BasicAttack, hit with { HasReaction = true, ReactionKind = ActionReactKind.BlazeSpikes }, Monster));
            Assert.Equal([new SharedHitEffect("hi29", false)], shared.HitEffects(ActionCategory.RangedFinish, hit with { Info = 2 }, Monster));
            Assert.Equal([new SharedHitEffect("hi14", false)], shared.HitEffects(ActionCategory.BasicAttack, hit with { Info = 2 }, Player));
            Assert.Equal([new SharedHitEffect("hi14", false)], shared.HitEffects(ActionCategory.RangedFinish, hit with { Info = 2 }, Player));
            Assert.Contains(5008, shared.HitSounds(ActionCategory.BasicAttack, hit with { Info = 2 }, Player));
            Assert.Contains(5031, shared.HitSounds(ActionCategory.BasicAttack, hit with { Info = 2 }, Monster));
        }
    }
}

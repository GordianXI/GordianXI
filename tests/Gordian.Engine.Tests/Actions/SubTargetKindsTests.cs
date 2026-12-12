// tests/Gordian.Engine.Tests/Actions/SubTargetKindsTests.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Containers;
using Gordian.Core.Resources.Tables;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Actions
{
    /// <summary>
    /// What the sub-target cursor offers (#811), against retail on local LandSandBoat (2026-12-06 and -07): the Magic
    /// menu's cursor follows the spell's target bits, a typed placeholder's cursor moves through its own set whatever the
    /// spell, and neither cursor's target keys come back to yourself.
    /// </summary>
    public class SubTargetKindsTests
    {
        private const ushort Cure = 1, Curaga = 7, Raise = 12, Protect = 43, Fire = 144;

        private const uint SelfId = 0x100, FriendId = 0x101, OwnTrustId = 0x102, AllyId = 0x103, StrangerId = 0x104,
            StrangerPetId = 0x105, StrangerTrustId = 0x106, OwnPetId = 0x107, FriendPetId = 0x108, HareId = 0x109, GuardId = 0x10A;

        private const ushort SelfIndex = 0x10, StrangerIndex = 0x13, OwnPetIndex = 0x721;

        private readonly WorldState _world = new();
        private readonly LocalPlayerState _localPlayer = new() { ServerId = SelfId };
        private readonly PartyState _party = new();
        private readonly PlayerActionService _service;

        public SubTargetKindsTests()
        {
            var profile = new SessionProfile();
            Task Capture(ReadOnlyMemory<byte> mem, bool urgent) => Task.CompletedTask;
            _service = new PlayerActionService(profile, _world, _localPlayer,
                new CombatPacketModule(new CombatState(), _localPlayer, Capture), new ChatPacketModule(Capture),
                new PartyPacketModule(_party, Capture), new EntityPacketModule(_world, _localPlayer, Capture),
                new LifecyclePacketModule(profile, Capture), Capture)
            {
                Catalog = Catalog(),
                PetSnapshot = () => new LocalPet(OwnPetId, OwnPetIndex, SelfIndex, 100, 100, 0, 0, "Azure"),
            };
            TestCatalog.TeachEverything(_localPlayer, JobId.WhiteMage, JobId.BlackMage);

            // The caster in a party with a player and her trust, an alliance member, and, outside both, a player with a
            // pet (the server sends it as a monster; Core types it a pet from his S2C 0x00D, #906) and a trust of his. The
            // caster's own wyvern, the party member's pet, a monster and a gate guard stand by.
            Player(SelfId, SelfIndex, "Bevel", 0, partyNumber: 0);
            Player(FriendId, 0x11, "Quadrant", 0x722, partyNumber: 0);
            Add(new WorldEntity(OwnTrustId, 0x700, EntityType.Trust) { Name = "Excenmille", OwnerTargetIndex = SelfIndex }, 3);
            _party.UpsertMember(new PartyMember { ServerId = OwnTrustId, TargetIndex = 0x700, Name = "Excenmille", MemberNumber = 2 });
            Player(AllyId, 0x12, "Tally", 0, partyNumber: 1);
            Player(StrangerId, StrangerIndex, "Vernier", 0x720, partyNumber: null);
            Add(new WorldEntity(StrangerPetId, 0x720, EntityType.Pet) { Name = "Azure", OwnerTargetIndex = StrangerIndex }, 6);
            Add(new WorldEntity(StrangerTrustId, 0x701, EntityType.Trust) { Name = "Volker", OwnerTargetIndex = StrangerIndex }, 7);
            Add(new WorldEntity(OwnPetId, OwnPetIndex, EntityType.Pet) { Name = "Wyvern", OwnerTargetIndex = SelfIndex }, 8);
            Add(new WorldEntity(FriendPetId, 0x722, EntityType.Pet) { Name = "BlackbeardRandy", OwnerTargetIndex = 0x11 }, 9);
            Add(new WorldEntity(HareId, 0x30, EntityType.Monster) { Name = "Forest Hare" }, 10);
            Add(new WorldEntity(GuardId, 0x31, EntityType.Npc) { Name = "Colmaie" }, 11);
        }

        private void Player(uint id, ushort index, string name, ushort petIndex, byte? partyNumber)
        {
            Add(new PlayerEntity(id, index) { Name = name, PetActorIndex = petIndex }, index - SelfIndex);
            if (partyNumber is { } number)
            {
                _party.UpsertMember(new PartyMember { ServerId = id, TargetIndex = index, Name = name, PartyNumber = number, MemberNumber = (byte)(index - SelfIndex) });
            }
        }

        /// <summary>Puts an entity in the world, in a line east of the caster (x = <paramref name="slot"/> yalms).</summary>
        private void Add(WorldEntity entity, int slot)
        {
            entity.Position = new Vector3(slot, 0, 0);
            entity.Hpp = 100;
            _world.UpsertEntity(entity);
        }

        private static ActionCatalog Catalog()
        {
            var spells = new byte[SpellCommandTables.SpellRecordSize * 1024];
            // The retail table's bits (2026-12-07).
            TestCatalog.Spell(spells, Cure, kind: 1, flags: 0x3F, mp: 8, menu: 1, (3, 1));
            TestCatalog.Spell(spells, Curaga, kind: 1, flags: 0x05, mp: 60, menu: 7, (3, 16));
            TestCatalog.Spell(spells, Raise, kind: 1, flags: 0x9D, mp: 150, menu: 12, (3, 25));
            TestCatalog.Spell(spells, Protect, kind: 1, flags: 0x1D, mp: 9, menu: 43, (3, 7));
            TestCatalog.Spell(spells, Fire, kind: 2, flags: 0x20, mp: 7, menu: 197, (3, 1));
            var names = new Dictionary<int, string> { [Cure] = "Cure", [Curaga] = "Curaga", [Raise] = "Raise", [Protect] = "Protect", [Fire] = "Fire" };
            var file = TestCatalog.Section("mgc_", DatSectionType.SpellList, spells)
                .Concat(TestCatalog.Section("comm", DatSectionType.AbilityList, new byte[SpellCommandTables.CommandRecordSize * 2816])).ToArray();
            return new ActionCatalog(SpellCommandTables.Parse(file)!, id => names.GetValueOrDefault(id), _ => null);
        }

        private WorldEntity Entity(uint id) => _world.TryGetByServerId(id, out var entity) && entity != null ? entity : throw new InvalidOperationException();

        private uint[] Offered(int tableFlags)
        {
            var flags = TableTargetFlags.From(tableFlags);
            return new[] { SelfId, FriendId, OwnTrustId, AllyId, StrangerId, StrangerPetId, StrangerTrustId, OwnPetId, FriendPetId, HareId, GuardId }
                .Where(id => _service.AcceptsTarget(flags, Entity(id))).ToArray();
        }

        /// <summary>
        /// The menu cursor per spell, as retail offered it: Cure everyone but NPCs; Protect every player, pet and trust;
        /// Raise the same without trusts; Curaga yourself, your party's players and your trust, never a pet.
        /// </summary>
        [Theory]
        [InlineData(0x3F, new[] { SelfId, FriendId, OwnTrustId, AllyId, StrangerId, StrangerPetId, StrangerTrustId, OwnPetId, FriendPetId, HareId })]
        [InlineData(0x1D, new[] { SelfId, FriendId, OwnTrustId, AllyId, StrangerId, StrangerPetId, StrangerTrustId, OwnPetId, FriendPetId })]
        [InlineData(0x9D, new[] { SelfId, FriendId, AllyId, StrangerId, StrangerPetId, OwnPetId, FriendPetId })]
        [InlineData(0x05, new[] { SelfId, FriendId, OwnTrustId })]
        [InlineData(0x03, new[] { SelfId, OwnPetId })] // a pet command (Reward, Sic, a Ready move): you and your own pet
        public void MenuCursor_FollowsTheSpellsBits_AsRetail(int tableFlags, uint[] offered)
        {
            Assert.Equal(offered, Offered(tableFlags));
        }

        /// <summary>A trust that names you as its summoner (S2C 0x067) is yours before the party list shows it.</summary>
        [Fact]
        public void OwnTrust_ByItsSummoner_CountsAsParty()
        {
            var trust = new WorldEntity(0x10B, 0x702, EntityType.Trust) { Name = "Kupipi", OwnerTargetIndex = SelfIndex };
            Add(trust, 12);
            Assert.True(_service.AcceptsTarget(ActionTargetFlags.Party, trust));
            Assert.False(_service.AcceptsTarget(ActionTargetFlags.Party, Entity(StrangerTrustId)));
        }

        [Fact]
        public void TableBits_KeepNoTrust_AndNoSpellOffersAnNpc()
        {
            Assert.Equal(ActionTargetFlags.Self | ActionTargetFlags.Party | ActionTargetFlags.Alliance | ActionTargetFlags.Outsider | ActionTargetFlags.NoTrust,
                TableTargetFlags.From(0x9D));
            Assert.Equal(0, (int)(TableTargetFlags.From(0xFFFF) & ActionTargetFlags.Npc));
        }

        /// <summary>Raise picked in the Magic list (its row carries the table's 0x9D) leaves out every trust.</summary>
        [Fact]
        public async Task RaiseFromTheMenu_PassesOverTrusts()
        {
            var request = new StockUiActionRequest(StockUiActionType.Spell, Raise, "Raise", TableTargetFlags.From(0x9D), null);
            Assert.True((await _service.Menus.ActionRequested!(request)).Success);
            Assert.True(_service.MoveSubTarget(StrangerId));
            Assert.False(_service.MoveSubTarget(OwnTrustId));
            Assert.False(_service.MoveSubTarget(StrangerTrustId));
            Assert.True(_service.MoveSubTarget(StrangerPetId));
        }

        /// <summary>Retail's <c>/ma "Curaga" &lt;st&gt;</c> offers everyone and everything targetable, NPCs and monsters too.</summary>
        [Fact]
        public async Task TypedSt_MovesPastTheSpellsBits()
        {
            Assert.True((await _service.ExecuteCommandAsync("/ma \"Curaga\" <st>")).Success);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.True(_service.MoveSubTarget(StrangerId));
            Assert.True(_service.MoveSubTarget(StrangerTrustId));
            Assert.True(_service.MoveSubTarget(StrangerPetId));
            Assert.True(_service.MoveSubTarget(HareId));
            Assert.True(_service.MoveSubTarget(GuardId));
            Assert.Equal(0u, _service.StepPartySubTarget(1)); // the keys move in screen order, not down the party's rows
        }

        /// <summary>Retail's <c>/ma "Curaga" &lt;stpc&gt;</c> offers players outside the party and every pet; no monster or NPC.</summary>
        [Fact]
        public async Task TypedStpc_OffersPlayersAndPets()
        {
            await _service.ExecuteCommandAsync("/ma \"Curaga\" <stpc>");
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.True(_service.MoveSubTarget(StrangerId));
            Assert.True(_service.MoveSubTarget(StrangerPetId));
            Assert.True(_service.MoveSubTarget(OwnPetId));
            Assert.True(_service.MoveSubTarget(StrangerTrustId)); // PROVISIONAL: trusts follow <stpc>
            Assert.False(_service.MoveSubTarget(HareId));
            Assert.False(_service.MoveSubTarget(GuardId));
        }

        /// <summary>Retail's <c>/ma "Cure" &lt;stnpc&gt;</c> starts off yourself and offers monsters and your pet, no player.</summary>
        [Fact]
        public async Task TypedStnpc_OffersMonstersNpcsAndPets_NotPlayers()
        {
            await _service.ExecuteCommandAsync("/ma \"Cure\" <stnpc>");
            Assert.Equal(StrangerPetId, _service.SubTargeting!.Current.ServerId); // the nearest one both Cure and <stnpc> take
            Assert.True(_service.MoveSubTarget(OwnPetId));
            Assert.True(_service.MoveSubTarget(HareId));
            Assert.True(_service.MoveSubTarget(GuardId));
            Assert.False(_service.MoveSubTarget(StrangerId));
            Assert.False(_service.MoveSubTarget(StrangerTrustId)); // PROVISIONAL: and stay out of <stnpc>
            Assert.False(_service.MoveSubTarget(SelfId));
        }

        /// <summary>
        /// Curaga in a party walks the party's rows, and never back to the caster, as retail's Tab never comes back to her
        /// (retail on local LSB, 2026-12-07, a party with a player and a trust).
        /// </summary>
        [Fact]
        public async Task PartyWalk_LeavesYouOut_ForAnAction()
        {
            await _service.ExecuteCommandAsync("/ma \"Curaga\" <stpt>");
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.Equal(FriendId, _service.StepPartySubTarget(1));
            Assert.True(_service.MoveSubTarget(FriendId));
            Assert.Equal(OwnTrustId, _service.StepPartySubTarget(1));
            Assert.True(_service.MoveSubTarget(OwnTrustId));
            Assert.Equal(FriendId, _service.StepPartySubTarget(1));  // wraps past you
            Assert.Equal(FriendId, _service.StepPartySubTarget(-1)); // and back up past you too
        }

        /// <summary><c>&lt;stpt&gt;</c> narrows the spell's bits to your party: a player outside it is refused, and Raise keeps leaving out trusts.</summary>
        [Fact]
        public async Task TypedStpt_TakesYourPartyOnly()
        {
            await _service.ExecuteCommandAsync("/ma \"Cure\" <stpt>");
            Assert.True(_service.MoveSubTarget(FriendId));
            Assert.True(_service.MoveSubTarget(OwnTrustId));
            Assert.False(_service.MoveSubTarget(StrangerId));
            Assert.False(_service.MoveSubTarget(HareId));
            _service.CancelSubTarget();

            await _service.ExecuteCommandAsync("/ma \"Raise\" <stpt>");
            Assert.True(_service.MoveSubTarget(FriendId));
            Assert.False(_service.MoveSubTarget(OwnTrustId));
        }

        /// <summary><c>&lt;stal&gt;</c> narrows Protect to your party and alliance: no player outside both, no pet.</summary>
        [Fact]
        public async Task TypedStal_TakesYourPartyAndAlliance()
        {
            await _service.ExecuteCommandAsync("/ma \"Protect\" <stal>");
            Assert.True(_service.MoveSubTarget(AllyId));
            Assert.True(_service.MoveSubTarget(FriendId));
            Assert.False(_service.MoveSubTarget(StrangerId));
            Assert.False(_service.MoveSubTarget(FriendPetId));
        }

        /// <summary>
        /// A placeholder that shares nothing with the spell's bits (Fire, enemies only, with <c>&lt;stpc&gt;</c>) still opens:
        /// it starts on the nearest entity the placeholder takes, yourself.
        /// </summary>
        [Fact]
        public async Task TypedPlaceholder_WithNoKindInCommon_StartsOnWhatThePlaceholderTakes()
        {
            Assert.True((await _service.ExecuteCommandAsync("/ma \"Fire\" <stpc>")).Success);
            Assert.Equal(SelfId, _service.SubTargeting!.Current.ServerId);
            Assert.True(_service.MoveSubTarget(StrangerId));
            Assert.False(_service.MoveSubTarget(HareId));
        }

        /// <summary>
        /// Retail's Tab leaves you for the next one to your right and never comes back to you (#811); the ring, left to
        /// right: A, you, B.
        /// </summary>
        [Fact]
        public void TargetKeys_LeaveYouToTheRight_AndNeverComeBack()
        {
            var ring = new List<TargetCycling.Candidate>
            {
                new(SelfId, 0.0f, 0, true), new(FriendId, -0.5f, 4, false), new(StrangerId, 0.5f, 9, false),
            };
            Assert.Equal(StrangerId, SubTargetSelection.Step(ring, SelfId, 1, SelfId));
            Assert.Equal(FriendId, SubTargetSelection.Step(ring, SelfId, -1, SelfId));
            Assert.Equal(FriendId, SubTargetSelection.Step(ring, StrangerId, 1, SelfId)); // wraps
            Assert.Equal(StrangerId, SubTargetSelection.Step(ring, FriendId, 1, SelfId)); // passes over you
            Assert.Equal(0u, SubTargetSelection.Step(new List<TargetCycling.Candidate> { new(SelfId, 0.0f, 0, true) }, SelfId, 1, SelfId));
            // The current one gone from the ring (a monster that died under the cursor): the ends, still passing over you.
            var withYouLeftmost = new List<TargetCycling.Candidate> { new(SelfId, -0.5f, 0, true), new(StrangerId, 0.5f, 9, false) };
            Assert.Equal(StrangerId, SubTargetSelection.Step(withYouLeftmost, HareId, 1, SelfId));
            Assert.Equal(StrangerId, SubTargetSelection.Step(withYouLeftmost, HareId, -1, SelfId));
        }

        /// <summary>F1 still puts the cursor back on you.</summary>
        [Fact]
        public void YourOwnKey_StillPicksYou()
        {
            Assert.True(_service.BeginSubTarget("Cure", TableTargetFlags.From(0x3F), _ => Task.FromResult(PlayerActionResult.Ok(""))).Success);
            Assert.True(_service.MoveSubTarget(StrangerId));
            Assert.True(_service.MoveSubTarget(SelfId));
        }
    }
}

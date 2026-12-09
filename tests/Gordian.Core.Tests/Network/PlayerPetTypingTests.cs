// tests/Gordian.Core.Tests/Network/PlayerPetTypingTests.cs
using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    /// <summary>
    /// A player's pet arrives as a monster (S2C 0x00E) and becomes a pet from its CharmFlag, its owner's S2C 0x00D pet index
    /// or your own pet sync (S2C 0x068), in either order (#906). Payloads are packet offset minus 4.
    /// </summary>
    public class PlayerPetTypingTests
    {
        private const uint LocalId = 0x01000001;
        private const ushort LocalIndex = 0x400;
        private const uint OwnerId = 0x00000019;
        private const ushort OwnerIndex = 0x401;
        private const uint PetId = 0x0106483A;
        private const ushort PetIndex = 0x73A;

        private sealed class Fixture
        {
            public WorldState World { get; } = new();
            public LocalPlayerState Local { get; } = new() { ServerId = LocalId };
            public EntityPacketModule Module { get; }
            private readonly PacketDispatcher _dispatcher = new();

            public Fixture()
            {
                Module = new EntityPacketModule(World, Local, (_, _) => Task.CompletedTask);
                Module.Register(_dispatcher);
                World.UpsertEntity(new PlayerEntity(LocalId, LocalIndex) { Name = "Me" });
            }

            public void Send(ushort id, byte[] payload) => Assert.True(_dispatcher.Dispatch(new PacketHeader(id, payload.Length + 4, 1), payload));

            public WorldEntity Entity(uint id)
            {
                Assert.True(World.TryGetByServerId(id, out var entity));
                return entity!;
            }
        }

        /// <summary>A monster-range 0x00E: General (and Position when spawning), status Update in Flags1, the CharmFlag when asked.</summary>
        private static byte[] Npc(uint id, ushort index, bool charm = false, EntitySubKind subKind = EntitySubKind.Standard,
            EntityUpdateFlags flags = EntityUpdateFlags.Position | EntityUpdateFlags.General, bool monsterFlag = true)
        {
            var p = new byte[0x44];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0, 4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4, 2), index);
            p[6] = (byte)flags;
            p[26] = 100; // HP
            if (monsterFlag) p[28] = 0x01; // Flags1 status Update: MonsterFlag
            if (charm) BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(32, 4), 1u << 27);
            p[44] = (byte)subKind;
            return p;
        }

        /// <summary>A General 0x00D of another player naming <paramref name="pet"/> (payload 56, 0 for none).</summary>
        private static byte[] Pc(uint id, ushort index, ushort pet, EntityUpdateFlags flags = EntityUpdateFlags.General)
        {
            var p = new byte[0x44];
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(0, 4), id);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4, 2), index);
            p[6] = (byte)flags;
            p[26] = 100;
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(56, 2), pet);
            return p;
        }

        private static byte[] Hex(string hex) => Convert.FromHexString(hex);

        /// <summary>
        /// Retail's packet log (Ashita on local LandSandBoat, West Ronfaure, 2026-12-07): Inclinometer's new luopan (0x00E,
        /// CharmFlag set) and, four seconds later, her 0x00D naming it. Retail showed it cyan as "Luopan" / "(Inclinometer)".
        /// </summary>
        [Fact]
        public void CapturedLuopan_IsAPet_ThenTakesItsOwnerFromTheOwnersUpdate()
        {
            var f = new Fixture();
            f.Send(0x00E, Hex("3A4806013A070F00000016C3000070C2000083430000000000286400008B00000050000800010000000000000000280B4C756F70616E0000000000000000000000000000"));

            var luopan = f.Entity(PetId);
            Assert.Equal(EntityType.Pet, luopan.Type);
            Assert.True(luopan.HasPlayerMaster);
            Assert.Equal(0, luopan.OwnerTargetIndex);

            f.Send(0x00D, Hex("19000000010404000000000000000000000000000000000000006400000200000000000000018000000000000000004000000000000000003A0700000000100300000000"));

            Assert.Equal(EntityType.Pet, luopan.Type);
            Assert.Equal(OwnerIndex, luopan.OwnerTargetIndex);
        }

        [Fact]
        public void OwnersUpdateFirst_ThePetSpawnsAsTheirs()
        {
            var f = new Fixture();
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));
            f.Send(0x00E, Npc(PetId, PetIndex));

            var pet = f.Entity(PetId);
            Assert.Equal(EntityType.Pet, pet.Type);
            Assert.Equal(OwnerIndex, pet.OwnerTargetIndex);
        }

        [Fact]
        public void PetFirst_TheOwnersUpdateMakesItTheirs()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex));
            Assert.Equal(EntityType.Monster, f.Entity(PetId).Type);

            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));

            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
            Assert.Equal(OwnerIndex, f.Entity(PetId).OwnerTargetIndex);
        }

        [Fact]
        public void CharmFlagAlone_IsAPetWithNoKnownOwner()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex, charm: true));

            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
            Assert.Equal(0, f.Entity(PetId).OwnerTargetIndex);

            // A position-only update carries no flag words: it is still a pet.
            f.Send(0x00E, Npc(PetId, PetIndex, flags: EntityUpdateFlags.Position));
            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
        }

        /// <summary>A charmed monster's flag clears when it is released: a General update without it makes it a monster again, a zone monster below index 1024 too.</summary>
        [Theory]
        [InlineData((ushort)0x73A)]
        [InlineData((ushort)0x050)]
        public void CharmFlagCleared_IsAMonsterAgain(ushort index)
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, index, charm: true));
            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);

            f.Send(0x00E, Npc(PetId, index));

            Assert.Equal(EntityType.Monster, f.Entity(PetId).Type);
        }

        /// <summary>
        /// A charmed zone monster (below index 1024) released by a General update that carries neither MonsterFlag nor
        /// CharmFlag (a status that clears the flags1 byte) stays a monster, as a known monster does, not an NPC.
        /// </summary>
        [Fact]
        public void ReleasedZoneMonster_WithoutMonsterFlag_StaysAMonster()
        {
            var f = new Fixture();
            const uint ZoneMobId = 0x01064050;
            f.Send(0x00E, Npc(ZoneMobId, 0x050, charm: true));
            Assert.Equal(EntityType.Pet, f.Entity(ZoneMobId).Type);

            f.Send(0x00E, Npc(ZoneMobId, 0x050, monsterFlag: false));

            Assert.Equal(EntityType.Monster, f.Entity(ZoneMobId).Type);
        }

        /// <summary>A zone change forgets who owned which index: the next zone's monster at an old pet index is a monster.</summary>
        [Fact]
        public void ZoneChange_ForgetsOtherPlayersPetIndices()
        {
            var f = new Fixture();
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));
            f.World.Clear();

            const uint NextId = 0x01065700;
            f.Send(0x00E, Npc(NextId, PetIndex));

            Assert.Equal(EntityType.Monster, f.Entity(NextId).Type);
            Assert.Equal(0, f.Entity(NextId).OwnerTargetIndex);
        }

        /// <summary>LandSandBoat writes the pet index in every 0x00D, so a position-only update names the pet too.</summary>
        [Fact]
        public void PositionOnlyOwnerUpdate_NamesThePet()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex));
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, 0));

            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex, EntityUpdateFlags.Position));

            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
            Assert.Equal(OwnerIndex, f.Entity(PetId).OwnerTargetIndex);
        }

        /// <summary>A player removed some other way than a 0x00D despawn (S2C 0x05B) releases their pet index the same way.</summary>
        [Fact]
        public void OwnerRemovedFromTheWorld_TheirPetIndexNamesNoOneAnyMore()
        {
            var f = new Fixture();
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));
            f.World.RemoveEntity(OwnerId);

            const uint NextId = 0x01064900;
            f.Send(0x00E, Npc(NextId, PetIndex));

            Assert.Equal(EntityType.Monster, f.Entity(NextId).Type);
        }

        /// <summary>Mamool Ja, Lamia and Troll monsters share the automaton's SubKind 6 and stay monsters.</summary>
        [Fact]
        public void SubKindSixMonster_StaysAMonster()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex, subKind: EntitySubKind.Automaton));

            Assert.Equal(EntityType.Monster, f.Entity(PetId).Type);
        }

        [Fact]
        public void OwnerNamesAnotherPet_TheOldOneTurnsBackIntoAMonster()
        {
            var f = new Fixture();
            const uint CharmedId = 0x01000050;
            const ushort CharmedIndex = 0x50;
            f.Send(0x00E, Npc(CharmedId, CharmedIndex));
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, CharmedIndex));
            Assert.Equal(EntityType.Pet, f.Entity(CharmedId).Type);

            f.Send(0x00D, Pc(OwnerId, OwnerIndex, 0));

            var released = f.Entity(CharmedId);
            Assert.Equal(EntityType.Monster, released.Type);
            Assert.Equal(0, released.OwnerTargetIndex);

            // A spawn of the same index later is no one's.
            f.Send(0x00E, Npc(CharmedId, CharmedIndex));
            Assert.Equal(EntityType.Monster, f.Entity(CharmedId).Type);
        }

        /// <summary>
        /// An owner who leaves view takes their claim on the index with them: a monster that later takes it is a monster, and
        /// the owner's pet still in view keeps its CharmFlag but no owner until the owner's next 0x00D.
        /// </summary>
        [Fact]
        public void OwnerDespawns_TheirPetIndexNamesNoOneAnyMore()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex, charm: true));
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));
            Assert.Equal(OwnerIndex, f.Entity(PetId).OwnerTargetIndex);

            f.Send(0x00D, Pc(OwnerId, OwnerIndex, 0, EntityUpdateFlags.Despawn));

            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
            Assert.Equal(0, f.Entity(PetId).OwnerTargetIndex);

            // The pet goes, and a monster takes its index.
            const uint NextId = 0x01064900;
            f.Send(0x00E, Npc(PetId, PetIndex, flags: EntityUpdateFlags.Despawn));
            f.Send(0x00E, Npc(NextId, PetIndex));
            Assert.Equal(EntityType.Monster, f.Entity(NextId).Type);

            // The owner comes back into view: their pet is theirs again.
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));
            Assert.Equal(EntityType.Pet, f.Entity(NextId).Type);
            Assert.Equal(OwnerIndex, f.Entity(NextId).OwnerTargetIndex);
        }

        /// <summary>
        /// Leave on a charmed monster: LandSandBoat sends it only a status update, which carries no CharmFlag, so the owner
        /// letting go must make it a monster on its own; a General update with the flag would make it a pet again.
        /// </summary>
        [Fact]
        public void OwnerLetsGo_ACharmFlaggedPetIsAMonsterAgain()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex, charm: true));
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));

            f.Send(0x00D, Pc(OwnerId, OwnerIndex, 0));

            Assert.Equal(EntityType.Monster, f.Entity(PetId).Type);
            Assert.Equal(0, f.Entity(PetId).OwnerTargetIndex);

            f.Send(0x00E, Npc(PetId, PetIndex, charm: true));
            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
        }

        /// <summary>
        /// Your pet sync outlives a zone change: the next zone's entity at the old pet's index is neither typed yours nor
        /// "released" when the new sync names your pet's new index.
        /// </summary>
        [Fact]
        public void OwnPetSync_FromTheLastZone_LeavesAnotherEntityAtThatIndexAlone()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex));
            f.Send(0x068, PetSync(PetIndex));
            f.World.Clear();
            f.World.UpsertEntity(new PlayerEntity(LocalId, LocalIndex) { Name = "Me" });

            // Another player's pet in the next zone sits at the old index.
            const uint TheirsId = 0x01065700;
            f.Send(0x00E, Npc(TheirsId, PetIndex, charm: true));
            f.Send(0x00D, Pc(OwnerId, OwnerIndex, PetIndex));
            Assert.Equal(OwnerIndex, f.Entity(TheirsId).OwnerTargetIndex);

            f.Send(0x068, PetSync(0x73B));

            var theirs = f.Entity(TheirsId);
            Assert.Equal(EntityType.Pet, theirs.Type);
            Assert.Equal(OwnerIndex, theirs.OwnerTargetIndex);
            Assert.True(theirs.HasPlayerMaster);
        }

        /// <summary>LandSandBoat <c>CPetSyncPacket</c> (mode 4): the owner in the common fields, the pet's index at packet 0x0C.</summary>
        private static byte[] PetSync(ushort petIndex)
        {
            var p = new byte[24];
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(0, 2), (ushort)(4 | (0x18 << 6)));
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(2, 2), LocalIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4, 4), LocalId);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(8, 2), petIndex);
            p[10] = 100;
            return p;
        }

        [Fact]
        public void OwnPetSync_MakesThePetYours_InEitherOrder()
        {
            var f = new Fixture();
            f.Send(0x00E, Npc(PetId, PetIndex));
            f.Send(0x068, PetSync(PetIndex));
            Assert.Equal(EntityType.Pet, f.Entity(PetId).Type);
            Assert.Equal(LocalIndex, f.Entity(PetId).OwnerTargetIndex);

            const uint NextId = 0x0106483B;
            const ushort NextIndex = 0x73B;
            f.Send(0x068, PetSync(NextIndex));
            f.Send(0x00E, Npc(NextId, NextIndex));

            Assert.Equal(EntityType.Pet, f.Entity(NextId).Type);
            Assert.Equal(LocalIndex, f.Entity(NextId).OwnerTargetIndex);
            // The pet you had before is no longer yours.
            Assert.Equal(EntityType.Monster, f.Entity(PetId).Type);
            Assert.Equal(0, f.Entity(PetId).OwnerTargetIndex);
        }
    }
}

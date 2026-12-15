// tests/Gordian.Engine.Tests/Ui/NamePlateStyleTests.cs
using System;
using System.Buffers.Binary;
using Gordian.Core.Network.Packets;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class NamePlateStyleTests
    {
        private static readonly uint[] None = Array.Empty<uint>();

        [Fact]
        public void CharPc_DecodesNamePlateFlags()
        {
            byte[] payload = new byte[0x70];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(28, 4), (1u << 11) | (1u << 12) | (1u << 17) | (1u << 31));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(32, 4), 1u << 28);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36, 4), (1u << 23) | (1u << 24));
            payload[0x2F] = 0x42; // Trial | JobMaster

            var flags = new S2C_0x00D_CharPc(payload).NamePlate;

            Assert.Equal(NamePlateFlags.SeekingParty | NamePlateFlags.Anonymous | NamePlateFlags.Linkshell | NamePlateFlags.Bazaar
                | NamePlateFlags.GmIconHidden | NamePlateFlags.NewPlayer | NamePlateFlags.Mentor | NamePlateFlags.Trial
                | NamePlateFlags.JobMaster, flags);
        }

        [Fact]
        public void CharNpc_DecodesNamePlateFlags()
        {
            byte[] payload = new byte[0x50];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(28, 4), 1u << 13);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36, 4), (1u << 24) | (1u << 29));

            Assert.Equal(NamePlateFlags.CalledForHelp | NamePlateFlags.InfoNpc | NamePlateFlags.NameHidden,
                new S2C_0x00E_CharNpc(payload).NamePlate);
        }

        /// <summary>0x00E flags1 bit 16 (PlayOnelineFlag) hides an NPC's HP gauge when targeted (XiPackets 0x000E).</summary>
        [Fact]
        public void CharNpc_DecodesHealthBarHidden()
        {
            byte[] payload = new byte[0x50];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(28, 4), 1u << 16);

            Assert.Equal(NamePlateFlags.HealthBarHidden, new S2C_0x00E_CharNpc(payload).NamePlate);
        }

        /// <summary>
        /// The target window's HP gauge follows the name plate (#259, Port Jeuno retail check 2026-10-04): Synthesis
        /// Focuser II (flags3 bit 29 from LandSandBoat name_vis 0x60), Treasure Coffer (model 968), Abyssea Campaign
        /// (962), the Door: NPCs and ??? (model 52) have none; Mewk Chorosap and Raging Lion keep it.
        /// </summary>
        [Fact]
        public void ShowsTargetHealthBar_OnlyForEntitiesWithANamePlate()
        {
            var mewk = new WorldEntity(1, 1, EntityType.Npc) { Name = "Mewk Chorosap" };
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(mewk, NamePlateFlags.None));
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(new WorldEntity(2, 2, EntityType.Monster) { Name = "Island Rarab" }, NamePlateFlags.None));
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(new PlayerEntity(3, 3) { Name = "Tarudrake" }, NamePlateFlags.NameHidden));

            var focuser = new WorldEntity(4, 4, EntityType.Npc) { Name = "Synthesis Focuser II" };
            focuser.Appearance.ModelId = 2335;
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(focuser, NamePlateFlags.None));
            Assert.False(NamePlateStyle.ShowsTargetHealthBar(focuser, NamePlateFlags.NameHidden));
            Assert.False(NamePlateStyle.ShowsTargetHealthBar(mewk, NamePlateFlags.HealthBarHidden));

            foreach (uint model in new uint[] { 968, 962, 52 })
            {
                var npc = new WorldEntity(5, 5, EntityType.Npc) { Name = "Treasure Coffer" };
                npc.Appearance.ModelId = model;
                Assert.False(NamePlateStyle.ShowsTargetHealthBar(npc, NamePlateFlags.None));
                Assert.False(NamePlateStyle.ShowsName(npc, NamePlateFlags.None));
            }

            // HELM points (#475): Logging Point 2423 and Mining Point 2424, as the maintainer's 2026-10-30 log sends them.
            foreach (uint model in new uint[] { 2423, 2424 })
            {
                var point = new WorldEntity(7, 7, EntityType.Npc) { Name = "Mining Point" };
                point.Appearance.ModelId = model;
                Assert.False(NamePlateStyle.ShowsName(point, NamePlateFlags.None));
                Assert.False(NamePlateStyle.ShowsTargetHealthBar(point, NamePlateFlags.None));
            }

            var door = new WorldEntity(6, 6, EntityType.Door) { Name = "Door: Chocobo Stables" };
            Assert.False(NamePlateStyle.ShowsTargetHealthBar(door, NamePlateFlags.None));
            Assert.False(NamePlateStyle.HasNamePlate(door, NamePlateFlags.None));

            // Passing states that hide a plate (an event hiding names) do not take the gauge away.
            mewk.HidesEventName = true;
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(mewk, NamePlateFlags.None));
        }

        [Fact]
        public void CharStatus_DecodesNamePlateFlagsAtItsOwnBitPositions()
        {
            byte[] payload = new byte[0x5C];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36, 4), (1u << 5) | (1u << 25) | (5u << 29));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(52, 4), (1u << 3) | (1u << 4));
            payload[0x54] = 0x80;

            var status = new S2C_0x037_CharStatus(payload);

            Assert.Equal(NamePlateFlags.Anonymous | NamePlateFlags.Linkshell | NamePlateFlags.NewPlayer | NamePlateFlags.Mentor
                | NamePlateFlags.JobMaster, status.NamePlate);
            Assert.Equal(5, status.GmLevel);
        }

        /// <summary>
        /// #557: the player's own plate takes its "?" and "M" from S2C 0x037 (LandSandBoat <c>char_status.cpp</c> writes
        /// NewCharacterFlag and MentorFlag there; the server sends no 0x00D for the player itself). Once the mark is turned
        /// off, the 0x037 LandSandBoat answers C2S 0x0DC with drops it from both the local state and the local entity.
        /// </summary>
        [Fact]
        public void LocalPlate_DropsTheNewPlayerMark_WithTheNext0x037()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            var dispatcher = new PacketDispatcher();
            new EntityPacketModule(world, local, (c, e) => System.Threading.Tasks.Task.CompletedTask).Register(dispatcher);
            world.UpsertEntity(new PlayerEntity(0x01000001, 0x400) { Name = "Gemini", IsSpawned = true });

            byte[] payload = new byte[0x5C];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(52, 4), (1u << 3) | (1u << 4));
            dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, (ushort)(payload.Length + 4), 1), payload);
            Assert.True(world.TryGetByServerId(0x01000001, out var self));
            var flags = local.NamePlate | self!.NamePlate;
            Assert.Equal(NamePlateFlags.NewPlayer | NamePlateFlags.Mentor, flags & (NamePlateFlags.NewPlayer | NamePlateFlags.Mentor));
            Assert.Equal(NamePlateIcon.Mentor, NamePlateStyle.Icon(flags, 0)); // retail shows the "M" over the "?" (#557)

            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(52, 4), 1u << 4);
            dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, (ushort)(payload.Length + 4), 2), payload);
            flags = local.NamePlate | self.NamePlate;
            Assert.Equal(0, (int)(flags & NamePlateFlags.NewPlayer));
            Assert.Equal(NamePlateIcon.Mentor, NamePlateStyle.Icon(flags, 0));
        }

        /// <summary>
        /// The player's own InvisFlag comes in 0x037 (Flags1 bit 15): retail draws the invisible self see-through with no name
        /// plate, and another character under Invisible not at all (capture-retail, local LandSandBoat, 2026-11-15).
        /// </summary>
        [Fact]
        public void LocalPlayer_InvisFlagFrom0x037_HidesThePlateButNotTheBody()
        {
            var world = new WorldState();
            var local = new LocalPlayerState { ServerId = 0x01000001 };
            var dispatcher = new PacketDispatcher();
            new EntityPacketModule(world, local, (c, e) => System.Threading.Tasks.Task.CompletedTask).Register(dispatcher);
            world.UpsertEntity(new PlayerEntity(0x01000001, 0x400) { Name = "Gemini", IsSpawned = true });

            byte[] payload = new byte[0x5C];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(40, 4), 1u << 15);
            dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, (ushort)(payload.Length + 4), 1), payload);
            Assert.True(world.TryGetByServerId(0x01000001, out var self));
            Assert.True(self!.IsInvisible);
            Assert.False(NamePlateStyle.ShowsName(self, self.NamePlate));
            Assert.True(self.IsDrawn);
            Assert.False(self.IsDrawnToOthers);

            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(40, 4), 0);
            dispatcher.Dispatch(new PacketHeader(S2C_0x037_CharStatus.PacketId, (ushort)(payload.Length + 4), 2), payload);
            Assert.False(self.IsInvisible);
            Assert.True(NamePlateStyle.ShowsName(self, self.NamePlate));
            Assert.True(self.IsDrawnToOthers);
        }

        [Fact]
        public void Color_FollowsTheCapturedConventions()
        {
            const uint local = 1;
            var self = new PlayerEntity(local, 1) { Name = "Tarudrake" };
            var trust = new WorldEntity(2, 0x700, EntityType.Trust) { Name = "Selh'teus" };
            var stranger = new PlayerEntity(3, 3) { Name = "Other" };
            var npc = new WorldEntity(4, 4, EntityType.Npc) { Name = "Moogle" };
            var party = new uint[] { local, 2 };

            // The local player stays white in a party; trusts in it are cyan.
            Assert.Equal(NamePlateColor.Player, NamePlateStyle.Color(self, NamePlateFlags.None, local, party, party));
            Assert.Equal(NamePlateColor.Party, NamePlateStyle.Color(trust, NamePlateFlags.None, local, party, party));
            Assert.Equal(NamePlateColor.Anonymous, NamePlateStyle.Color(self, NamePlateFlags.Anonymous, local, party, party));
            Assert.Equal(NamePlateColor.SeekingParty, NamePlateStyle.Color(stranger, NamePlateFlags.SeekingParty | NamePlateFlags.Anonymous, local, None, None));
            Assert.Equal(NamePlateColor.Player, NamePlateStyle.Color(stranger, NamePlateFlags.None, local, None, None));
            Assert.Equal(NamePlateColor.Npc, NamePlateStyle.Color(npc, NamePlateFlags.None, local, None, None));
        }

        /// <summary>
        /// #906: every player's pet is pale cyan, yours or another's, claimed or not (retail on local LandSandBoat, West
        /// Ronfaure, 2026-12-07: your own luopan and wyvern, another player's luopan, wyvern and Carbuncle).
        /// </summary>
        [Fact]
        public void Color_PlayersPetIsPaleCyan()
        {
            var pet = new WorldEntity(20, 0x720, EntityType.Pet) { Name = "Azure", ClaimServerId = 9 };

            Assert.Equal(NamePlateColor.Party, NamePlateStyle.Color(pet, NamePlateFlags.None, 1, None, None));
            pet.AnimationState = 3; // dead
            Assert.Equal(NamePlateColor.Dead, NamePlateStyle.Color(pet, NamePlateFlags.None, 1, None, None));
        }

        /// <summary>
        /// #1022: a KO'd player's name is grey, another player's and your own alike, in a party too (retail on local
        /// LandSandBoat, Bastok Mines, 2026-12-10); a living one leaving the zone (status 3 with HP) keeps its colour.
        /// </summary>
        [Theory]
        [InlineData(LocalPlayerState.StatusDead, 0, NamePlateColor.Dead)]
        [InlineData(LocalPlayerState.StatusDeadUnengaged, 0, NamePlateColor.Dead)]
        [InlineData(LocalPlayerState.StatusDead, 100, NamePlateColor.Player)]
        [InlineData(0, 0, NamePlateColor.Player)]
        public void Color_KnockedOutPlayerIsGrey(byte status, byte hpp, NamePlateColor expected)
        {
            const uint local = 1;
            var self = new PlayerEntity(local, 0x400) { Name = "Caliper", AnimationState = status, Hpp = hpp };
            var other = new PlayerEntity(2, 0x401) { Name = "Fathom", AnimationState = status, Hpp = hpp };
            var party = new uint[] { local, 2 };

            Assert.Equal(expected, NamePlateStyle.Color(self, NamePlateFlags.None, local, party, party));
            Assert.Equal(expected, NamePlateStyle.Color(other, NamePlateFlags.None, local, None, None));
            var partyColour = expected == NamePlateColor.Dead ? NamePlateColor.Dead : NamePlateColor.Party;
            Assert.Equal(partyColour, NamePlateStyle.Color(other, NamePlateFlags.None, local, party, party));
        }

        [Fact]
        public void Color_ClassifiesMonstersByClaim()
        {
            var mob = new WorldEntity(10, 10, EntityType.Monster) { Name = "Island Rarab" };
            var alliance = new uint[] { 1, 5 };

            Assert.Equal(NamePlateColor.UnclaimedMonster, NamePlateStyle.Color(mob, NamePlateFlags.None, 1, None, alliance));
            mob.ClaimServerId = 5;
            Assert.Equal(NamePlateColor.ClaimedByParty, NamePlateStyle.Color(mob, NamePlateFlags.None, 1, None, alliance));
            mob.ClaimServerId = 9;
            Assert.Equal(NamePlateColor.ClaimedByOther, NamePlateStyle.Color(mob, NamePlateFlags.None, 1, None, alliance));
            Assert.Equal(NamePlateColor.CalledForHelp, NamePlateStyle.Color(mob, NamePlateFlags.CalledForHelp, 1, None, alliance));
        }

        [Fact]
        public void Icon_LinkshellGivesWayToEveryOtherIcon()
        {
            Assert.Equal(NamePlateIcon.Linkshell, NamePlateStyle.Icon(NamePlateFlags.Linkshell, 0));
            Assert.Equal(NamePlateIcon.SeekingParty, NamePlateStyle.Icon(NamePlateFlags.Linkshell | NamePlateFlags.SeekingParty, 0));
            Assert.Equal(NamePlateIcon.NewPlayer, NamePlateStyle.Icon(NamePlateFlags.Linkshell | NamePlateFlags.NewPlayer, 0));
            Assert.Equal(NamePlateIcon.Info, NamePlateStyle.Icon(NamePlateFlags.InfoNpc, 0));
            Assert.Equal(NamePlateIcon.None, NamePlateStyle.Icon(NamePlateFlags.JobMaster, 0));
        }

        /// <summary>
        /// The orders checked against retail on local LandSandBoat: mentor "M" over the new adventurer "?" (#557), the "?"
        /// over the bazaar bag, and Seek Party over the bazaar bag (#1231).
        /// </summary>
        [Fact]
        public void Icon_MentorOverNewPlayerOverBazaar_AsRetail()
        {
            Assert.Equal(NamePlateIcon.Mentor, NamePlateStyle.Icon(NamePlateFlags.NewPlayer | NamePlateFlags.Mentor, 0));
            Assert.Equal(NamePlateIcon.NewPlayer, NamePlateStyle.Icon(NamePlateFlags.NewPlayer | NamePlateFlags.Bazaar, 0));
            Assert.Equal(NamePlateIcon.Bazaar, NamePlateStyle.Icon(NamePlateFlags.Bazaar, 0));
            Assert.Equal(NamePlateIcon.SeekingParty, NamePlateStyle.Icon(NamePlateFlags.SeekingParty | NamePlateFlags.Bazaar, 0));
        }

        [Fact]
        public void Icon_ShowsGmLevelsUnlessHidden()
        {
            Assert.Equal(NamePlateIcon.Gm, NamePlateStyle.Icon(NamePlateFlags.Linkshell, 5));
            Assert.Equal(NamePlateIcon.Linkshell, NamePlateStyle.Icon(NamePlateFlags.Linkshell | NamePlateFlags.GmIconHidden, 5));
            Assert.Equal(NamePlateIcon.PlayOnline, NamePlateStyle.Icon(NamePlateFlags.None, 3));
            Assert.Equal(NamePlateIcon.Trial, NamePlateStyle.Icon(NamePlateFlags.None, 1));
        }

        [Fact]
        public void ShowsName_HidesFlaggedAndUnnamedModels()
        {
            var npc = new WorldEntity(4, 4, EntityType.Npc) { Name = "Home Point #1" };
            npc.Appearance.ModelId = 52;
            Assert.False(NamePlateStyle.ShowsName(npc, NamePlateFlags.None));

            npc.Appearance.ModelId = 1000;
            Assert.True(NamePlateStyle.ShowsName(npc, NamePlateFlags.None));
            Assert.False(NamePlateStyle.ShowsName(npc, NamePlateFlags.NameHidden));

            npc.IsHidden = true;
            Assert.False(NamePlateStyle.ShowsName(npc, NamePlateFlags.None));

            // A server-hidden cutscene NPC that takes part in the event is drawn, so it has its name (Curilla, the guards).
            npc.IsInEvent = true;
            Assert.True(NamePlateStyle.ShowsName(npc, NamePlateFlags.None));
            npc.IsInEvent = false;

            var player = new PlayerEntity(1, 1) { Name = "Tarudrake" };
            Assert.True(NamePlateStyle.ShowsName(player, NamePlateFlags.NameHidden));
        }

        /// <summary>#710: a burrowing worm's flags3 bit 27 hides its name and nothing else.</summary>
        [Fact]
        public void MonsterNameHidden_HidesTheNameOnly()
        {
            var worm = new WorldEntity(0x01064012, 18, EntityType.Monster) { Name = "Tunnel Worm" };
            worm.Appearance.ModelId = 424;
            Assert.False(NamePlateStyle.ShowsName(worm, NamePlateFlags.MonsterNameHidden));
            Assert.True(NamePlateStyle.HasNamePlate(worm, NamePlateFlags.MonsterNameHidden));
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(worm, NamePlateFlags.MonsterNameHidden));
        }

        /// <summary>
        /// #825: retail draws no plate over a luopan (models 2850-2865), whatever its flags, and keeps the target window's
        /// HP gauge; a dummy wearing the older geomancy set's model 1916 kept its plate.
        /// </summary>
        [Theory]
        [InlineData(2850u, false)]
        [InlineData(2856u, false)]
        [InlineData(2865u, false)]
        [InlineData(2849u, true)]
        [InlineData(2866u, true)]
        [InlineData(1916u, true)]
        public void Luopan_HidesTheNameOnly(uint modelId, bool showsName)
        {
            var luopan = new WorldEntity(0x01073827, 1831, EntityType.Npc) { Name = "Luopan" };
            luopan.Appearance.ModelId = modelId;

            Assert.Equal(showsName, NamePlateStyle.ShowsName(luopan, NamePlateFlags.None));
            Assert.True(NamePlateStyle.HasNamePlate(luopan, NamePlateFlags.None));
            Assert.True(NamePlateStyle.ShowsTargetHealthBar(luopan, NamePlateFlags.None));
        }

        /// <summary>
        /// While a cutscene shows a stage zone (0x34) only characters keep their plates (#459): retail draws none over the
        /// NPCs of Pso'Xja's event 2 or Lower Delkfutt's Tower's event 36, and the player's own in the wide shots.
        /// </summary>
        [Fact]
        public void ShowsName_OnlyCharactersInAStageZone()
        {
            var hooded = new WorldEntity(0x010B8130, 0x130, EntityType.Npc) { Name = "???", IsHidden = true, IsInEvent = true };
            hooded.Appearance.ModelId = 83;
            Assert.True(NamePlateStyle.ShowsName(hooded, NamePlateFlags.None));
            Assert.False(NamePlateStyle.ShowsName(hooded, NamePlateFlags.None, inStageZone: true));
            var player = new PlayerEntity(1, 1) { Name = "Gemini" };
            Assert.True(NamePlateStyle.ShowsName(player, NamePlateFlags.None, inStageZone: true));
        }

        /// <summary>An event's 0x92 hides an NPC's or a player's plate until it clears the flag or ends (#191).</summary>
        [Fact]
        public void ShowsName_NotWhileAnEventHidesIt()
        {
            var joachim = new WorldEntity(4, 4, EntityType.Npc) { Name = "Joachim" };
            joachim.Appearance.ModelId = 1000;
            joachim.HidesEventName = true;
            Assert.False(NamePlateStyle.ShowsName(joachim, NamePlateFlags.None));
            joachim.HidesEventName = false;
            Assert.True(NamePlateStyle.ShowsName(joachim, NamePlateFlags.None));

            var player = new PlayerEntity(1, 1) { Name = "Gemini", HidesEventName = true };
            Assert.False(NamePlateStyle.ShowsName(player, NamePlateFlags.None));
        }
    }
}

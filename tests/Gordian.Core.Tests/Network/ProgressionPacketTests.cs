// tests/Gordian.Core.Tests/Network/ProgressionPacketTests.cs
using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.Network
{
    public class ProgressionPacketTests
    {
        [Fact]
        public void S2C_0x032_Event_DecodesCutsceneStart()
        {
            byte[] payload = new byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 0x12345678); // UniqueNo
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 0x00A1);     // ActIndex
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), 105);        // EventNum
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(8, 2), 1);          // EventPara
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(10, 2), 2);         // Mode

            var evt = new S2C_0x032_Event(payload);

            Assert.True(evt.IsValid);
            Assert.Equal(0x12345678u, evt.UniqueNo);
            Assert.Equal(0x00A1, evt.ActIndex);
            Assert.Equal(105, evt.EventNum);
            Assert.Equal(1, evt.EventPara);
            Assert.Equal(2, evt.Mode);
        }

        [Fact]
        public void S2C_0x033_EventStr_DecodesStringsAndData()
        {
            byte[] payload = new byte[120];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 0x9999);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 42);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), 500);

            // String 0: "Ayame"
            Encoding.ASCII.GetBytes("Ayame").CopyTo(payload.AsSpan(12));
            // Data 0: 0xCAFE
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12 + 64, 4), 0xCAFE);

            var evt = new S2C_0x033_EventStr(payload);

            Assert.True(evt.IsValid);
            Assert.Equal(500, evt.EventNum);
            Assert.Equal("Ayame", evt.GetStringParam(0));
            Assert.Equal(0xCAFEu, evt.GetDataParam(0));
        }

        [Fact]
        public void S2C_0x034_EventNum_DecodesNumericParams()
        {
            byte[] payload = new byte[48];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 0x5555);

            // 8 numeric params
            for (int i = 0; i < 8; i++)
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4 + (i * 4), 4), (i + 1) * 10);
            }

            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(36, 2), 15); // ActIndex
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(38, 2), 77); // EventNum

            var evt = new S2C_0x034_EventNum(payload);

            Assert.True(evt.IsValid);
            Assert.Equal(15, evt.ActIndex);
            Assert.Equal(77, evt.EventNum);
            Assert.Equal(10, evt.GetNumericParam(0));
            Assert.Equal(50, evt.GetNumericParam(4));
            Assert.Equal(80, evt.GetNumericParam(7));
        }

        [Fact]
        public void S2C_0x036_TalkNum_DecodesMessageIdAndType()
        {
            byte[] payload = new byte[10];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 0x1111);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 22);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), 7001); // MesNum
            payload[8] = 3; // Type

            var talk = new S2C_0x036_TalkNum(payload);

            Assert.True(talk.IsValid);
            Assert.Equal(7001, talk.MessageId);
            Assert.Equal(3, talk.Type);
        }

        [Fact]
        public void S2C_0x052_EventUcOff_DecodesMode()
        {
            byte[] payload = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), (uint)EventUcOffMode.CancelEvent);

            var ucoff = new S2C_0x052_EventUcOff(payload);

            Assert.True(ucoff.IsValid);
            Assert.Equal(EventUcOffMode.CancelEvent, ucoff.Mode);
        }

        [Fact]
        public void BuildPassword_MatchesRetailsPacket()
        {
            // The retail client at Castle Oztroja's last Brass Statue (local LSB, 2026-12-18, #1321); it leaves old buffer bytes
            // after the terminator, which are zeros here.
            byte[] packet = ProgressionPacketBuilder.BuildPassword(0x010971E1, 0x01E1, "Buxu", 0x0522);
            Assert.Equal(Convert.FromHexString("600E2205E1710901E1010000" + "42757875" + "000000000000000000000000"), packet);

            // All 16 characters go with no terminator; longer text is cut.
            Assert.Equal("Buxu 12345678901", System.Text.Encoding.ASCII.GetString(ProgressionPacketBuilder.BuildPassword(1, 2, "Buxu 1234567890123").AsSpan(12)));
        }

        [Fact]
        public void C2S_0x05B_EventEnd_BuildsValidWireFormat()
        {
            byte[] packet = ProgressionPacketBuilder.BuildEventEnd(
                uniqueNo: 0x12345678,
                endPara: 2,
                actIndex: 12,
                mode: 0,
                eventNum: 105,
                eventPara: 1,
                sequenceId: 44
            );

            Assert.Equal(20, packet.Length);
            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x05B, headerWord & 0x1FF);
            Assert.Equal(5, headerWord >> 9); // 5 dwords = 20 bytes
            Assert.Equal(44, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(2, 2)));
            Assert.Equal(0x12345678u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8, 4)));
        }

        [Fact]
        public void C2S_0x05C_EventEndXzy_BuildsValidWireFormatWithCoordinates()
        {
            var pos = new Vector3(10.5f, -2.25f, 100.0f);
            byte[] packet = ProgressionPacketBuilder.BuildEventEndXzy(
                position: pos,
                uniqueNo: 0x999,
                endPara: 0,
                eventNum: 200,
                eventPara: 3,
                actIndex: 1,
                mode: 1,
                dir: -64,
                sequenceId: 10
            );

            Assert.Equal(32, packet.Length);
            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x05C, headerWord & 0x1FF);
            Assert.Equal(8, headerWord >> 9); // 8 dwords = 32 bytes

            float x = BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(4, 4));
            float y = BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(8, 4));
            float z = BinaryPrimitives.ReadSingleLittleEndian(packet.AsSpan(12, 4));

            Assert.Equal(10.5f, x);
            Assert.Equal(-2.25f, y);
            Assert.Equal(100.0f, z);
            Assert.Equal((sbyte)-64, (sbyte)packet[31]);
        }

        [Fact]
        public void S2C_0x055_ScenarioItem_DecodesKeyItemsBitmask()
        {
            byte[] payload = new byte[132];
            // TableIndex at byte 128
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(128, 2), 0);
            // Acquired: bit 5 of dword 0 (key item 5)
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 1u << 5);
            // Seen: bit 5 of dword 0 (key item 5 seen)
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(64, 4), 1u << 5);

            var scenario = new S2C_0x055_ScenarioItem(payload);

            Assert.True(scenario.IsValid);
            Assert.Equal(0, scenario.TableIndex);
            Assert.Equal(32u, scenario.GetAcquiredFlag(0));
            Assert.Equal(32u, scenario.GetSeenFlag(0));
        }

        [Fact]
        public void C2S_0x064_ScenarioItem_BuildsReadConfirmation()
        {
            uint[] flags = new uint[16];
            flags[0] = 0x00000001;

            byte[] packet = ProgressionPacketBuilder.BuildScenarioItemRead(0x1234, 10, 0, flags, 99);

            Assert.Equal(76, packet.Length);
            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x064, headerWord & 0x1FF);
            Assert.Equal(19, headerWord >> 9); // 19 dwords = 76 bytes
            Assert.Equal(0x1234u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4, 4)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(8, 4)));
            Assert.Equal(10, BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(72, 2)));
        }

        [Fact]
        public void S2C_0x056_Mission_DecodesMainStoryExpansions()
        {
            byte[] payload = new byte[36];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 1);   // Nation (Bastok)
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), 15);  // NationMission
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8, 4), 22);  // RotZ
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12, 4), 30); // CoP
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(32, 2), 0xFFFF); // Main port

            var mission = new S2C_0x056_Mission(payload);

            Assert.True(mission.IsValid);
            Assert.True(mission.IsMainPort);
            Assert.Equal(1u, mission.Nation);
            Assert.Equal(15u, mission.NationMission);
            Assert.Equal(22u, mission.ExpansionRotZ);
            Assert.Equal(30u, mission.ExpansionCoP);
        }

        [Fact]
        public void S2C_0x02E_0x096_0x0FA_MogHouse_DecodesCorrectly()
        {
            // 0x02E OpenMogMenu
            var mogMenu = new S2C_0x02E_OpenMogMenu(ReadOnlySpan<byte>.Empty);
            Assert.True(mogMenu.IsValid);

            // 0x096 MyRoomEnter
            byte[] enterPayload = new byte[4] { 1, 0, 0, 0 };
            var enter = new S2C_0x096_MyRoomEnter(enterPayload);
            Assert.True(enter.IsValid);
            Assert.Equal(1, enter.Result);

            // 0x0FA MyRoomOperation, LSB layout: u16 item, u8 result, index at 6, category at 7
            byte[] opPayload = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(opPayload.AsSpan(0, 2), 1234); // ItemNo
            opPayload[2] = (byte)MyRoomOperationResult.Layout;
            opPayload[6] = 3; // Index
            opPayload[7] = 2; // Category

            var op = new S2C_0x0FA_MyRoomOperation(opPayload);
            Assert.True(op.IsValid);
            Assert.Equal(1234, op.MyroomItemNo);
            Assert.Equal(MyRoomOperationResult.Layout, op.Result);
            Assert.Equal(3, op.MyroomItemIndex);
            Assert.Equal(2, op.MyroomCategory);
        }

        [Fact]
        public void S2C_0x0FA_MyRoomOperation_DecodesXiPacketsLayout()
        {
            // XiPackets layout: u32 item, u32 result, index at 8, category at 9
            byte[] payload = new byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 1234);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), (uint)MyRoomOperationResult.PlantCheck);
            payload[8] = 5;
            payload[9] = 9; // Mog Safe 2

            var op = new S2C_0x0FA_MyRoomOperation(payload);
            Assert.True(op.IsValid);
            Assert.Equal(1234, op.MyroomItemNo);
            Assert.Equal(MyRoomOperationResult.PlantCheck, op.Result);
            Assert.Equal(5, op.MyroomItemIndex);
            Assert.Equal(9, op.MyroomCategory);
        }

        [Fact]
        public void C2S_0x100_MyRoomJob_BuildsJobChangePacket()
        {
            byte[] packet = ProgressionPacketBuilder.BuildMyRoomJob(mainJob: 1, subJob: 4, sequenceId: 7);

            Assert.Equal(8, packet.Length);
            ushort headerWord = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(0, 2));
            Assert.Equal(0x100, headerWord & 0x1FF);
            Assert.Equal(2, headerWord >> 9);
            Assert.Equal(1, packet[4]); // MainJob
            Assert.Equal(4, packet[5]); // SubJob
        }

        [Fact]
        public void S2C_0x08C_Merit_DecodesEntryCountAndEntries()
        {
            byte[] payload = new byte[4 + (4 * 3)];
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), 2); // merit_count: entries in this packet

            // Entry 0
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), 10); // Index
            payload[6] = 2; // Next
            payload[7] = 5; // Count (Level)

            var merit = new S2C_0x08C_Merit(payload);

            Assert.True(merit.IsValid);
            Assert.Equal(2, merit.MeritCount);
            Assert.Equal(2, merit.EntryCount);
            var entry = merit.GetMeritEntry(0);
            Assert.Equal(10, entry.Index);
            Assert.Equal(2, entry.Next);
            Assert.Equal(5, entry.Count);
            Assert.Equal(0, merit.GetMeritEntry(2).Index); // past merit_count
        }

        [Fact]
        public void S2C_0x08C_Merit_OddIndexRemovesTheMerit()
        {
            var state = new ProgressionState();

            byte[] fill = new byte[4 + (4 * 2)];
            BinaryPrimitives.WriteUInt16LittleEndian(fill.AsSpan(0, 2), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(fill.AsSpan(4, 2), 0x40); fill[6] = 1; fill[7] = 3;
            BinaryPrimitives.WriteUInt16LittleEndian(fill.AsSpan(8, 2), 0x42); fill[10] = 1; fill[11] = 1;
            state.UpdateMerits(new S2C_0x08C_Merit(fill));
            Assert.Equal(3, state.GetMeritLevel(0x40));
            Assert.Equal(1, state.GetMeritLevel(0x42));

            // Lowering merit 0x42 to 0 sends a single entry with index 0x42 + 1.
            byte[] lower = new byte[4 + (4 * 2)];
            BinaryPrimitives.WriteUInt16LittleEndian(lower.AsSpan(0, 2), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(lower.AsSpan(4, 2), 0x43); lower[6] = 1; lower[7] = 0;
            state.UpdateMerits(new S2C_0x08C_Merit(lower));

            Assert.Equal(3, state.GetMeritLevel(0x40));
            Assert.Equal(0, state.GetMeritLevel(0x42));
            Assert.Equal(0, state.GetMeritLevel(0x43));
            // Kept at 0 for the Merit Points list (#491), in id order.
            Assert.Equal(new (ushort, byte, byte)[] { (0x40, 1, 3), (0x42, 1, 0) }, state.GetMerits());
        }

        [Fact]
        public void S2C_0x111_RoeActiveLog_KeepsTheSlotOrder()
        {
            var state = new ProgressionState();
            byte[] payload = new byte[256];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 12u | (37u << 12));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), 1u);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(63 * 4, 4), 4000u | (2u << 12)); // LSB's time-limited record
            state.UpdateRoeActiveLog(new S2C_0x111_RoeActiveLog(payload));
            Assert.Equal(new (int, ushort, uint)[] { (0, 12, 37), (1, 1, 0), (63, 4000, 2) }, state.GetRoeSlots());
        }

        [Fact]
        public void S2C_0x08D_JobPoints_DecodesEntries()
        {
            byte[] payload = new byte[256];

            // Entry 0: Index=3, JobNo=5, Next=10, Level=7
            // word1: Index (5 bits) | (JobNo << 5) = 3 | (5 << 5) = 3 | 160 = 163
            // word2: Next (10 bits) | (Level << 10) = 10 | (7 << 10) = 10 | 7168 = 7178
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), (ushort)(3 | (5 << 5)));
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), (ushort)(10 | (7 << 10)));

            var jp = new S2C_0x08D_JobPoints(payload);

            Assert.True(jp.IsValid);
            var entry = jp.GetJobPoint(0);
            Assert.Equal(3, entry.Index);
            Assert.Equal(5, entry.JobNo);
            Assert.Equal(10, entry.Next);
            Assert.Equal(7, entry.Level);
        }

        [Fact]
        public void S2C_0x111_0x112_Roe_DecodesActiveAndCompletedLogs()
        {
            // 0x111 active log
            byte[] activePayload = new byte[256];
            // ObjectiveId: 25, Progress: 100
            uint raw = 25u | (100u << 12);
            BinaryPrimitives.WriteUInt32LittleEndian(activePayload.AsSpan(0, 4), raw);

            var active = new S2C_0x111_RoeActiveLog(activePayload);
            Assert.True(active.IsValid);
            var obj = active.GetActiveObjective(0);
            Assert.Equal(25, obj.ObjectiveId);
            Assert.Equal(100u, obj.Progress);

            // 0x112 completed log
            byte[] logPayload = new byte[132];
            logPayload[0] = 0x01; // First bit set = objective 0 complete
            BinaryPrimitives.WriteUInt16LittleEndian(logPayload.AsSpan(128, 2), 0); // Offset

            var logChunk = new S2C_0x112_RoeLog(logPayload);
            Assert.True(logChunk.IsValid);
            Assert.Equal(0, logChunk.Offset);
            Assert.Equal(0x01, logChunk.GetData()[0]);
        }

        [Fact]
        public void S2C_0x112_RoeLog_OffsetIsAChunkIndex()
        {
            var state = new ProgressionState();

            // Chunk 0 marks record 0 complete; chunk 2 marks record 2 * 128 * 8 = 2048 complete.
            byte[] chunk0 = new byte[132];
            chunk0[0] = 0x01;
            byte[] chunk2 = new byte[132];
            chunk2[0] = 0x01;
            BinaryPrimitives.WriteUInt16LittleEndian(chunk2.AsSpan(128, 2), 2);

            state.UpdateRoeLogChunk(new S2C_0x112_RoeLog(chunk0));
            state.UpdateRoeLogChunk(new S2C_0x112_RoeLog(chunk2));

            Assert.Equal(256, new S2C_0x112_RoeLog(chunk2).ByteOffset);
            Assert.True(state.IsRoeObjectiveCompleted(0));
            Assert.True(state.IsRoeObjectiveCompleted(2048));
            Assert.False(state.IsRoeObjectiveCompleted(2));
        }

        [Fact]
        public void S2C_0x05E_Conquest_DecodesLsbLayout()
        {
            // 176-byte payload: conquestdata_t (156) + besiegeddata_t (20), per LandSandBoat s2c/0x05e_conquest.h.
            byte[] payload = new byte[176];
            payload[0] = 3;
            payload[1] = 1;
            payload[22] = 2; payload[23] = 1; payload[24] = 0x40; payload[25] = 3; // region 0 (Ronfaure)
            payload[22 + 26 * 4 + 3] = 4;                                        // region 26 (Tavnazia) owner
            payload[130] = 40; payload[131] = 30; payload[132] = 20;
            payload[133] = 44; payload[134] = 33; payload[135] = 22;
            payload[136] = 6;
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(140, 4), 12345);
            payload[144] = 10;
            // Overview: Astral Candescence 1, Al Zahbi orders 2.
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(156, 4), 1u | (2u << 2));
            // Mamook: orders 3, forces 150, level 5, mirror destroyed, mirrors 2, prisoners 1.
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(160, 4),
                3u | (150u << 3) | (5u << 11) | (1u << 15) | (2u << 16) | (1u << 20));
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(172, 4), 9876);

            var conquest = new S2C_0x05E_Conquest(payload);

            Assert.True(conquest.IsValid);
            Assert.Equal(3, conquest.Balance);
            Assert.Equal(1, conquest.Alliance);
            Assert.Equal(new ConquestRegion(2, 1, 0x40, 3), conquest.GetRegion(0));
            Assert.Equal(4, conquest.GetRegion(26).Owner);
            Assert.Equal(default, conquest.GetRegion(27));
            Assert.Equal((40, 30, 20), (conquest.CurrentRegionSandoria, conquest.CurrentRegionBastok, conquest.CurrentRegionWindurst));
            Assert.Equal((44, 33, 22), (conquest.CurrentRegionSandoriaPct, conquest.CurrentRegionBastokPct, conquest.CurrentRegionWindurstPct));
            Assert.Equal(6, conquest.NextTally);
            Assert.Equal(12345u, conquest.ConquestPoints);
            Assert.Equal(10, conquest.CurrentRegionBeastmen);
            Assert.Equal(1, conquest.AstralCandescence);
            Assert.Equal(2, conquest.AlZahbiOrders);
            Assert.Equal(new BesiegedStronghold(3, 150, 5, true, 2, 1), conquest.Mamook);
            Assert.Equal(default, conquest.Halvung);
            Assert.Equal(9876u, conquest.ImperialStanding);

            Assert.False(new S2C_0x05E_Conquest(new byte[175]).IsValid);
        }

        /// <summary>#492: S2C 0x071's Campaign (mode 2, two halves of 13 zones) and Colonization (mode 3) figures.</summary>
        [Fact]
        public void S2C_0x071_Influence_FillsTheCampaignAndColonizationFigures()
        {
            byte[] campaign = new byte[200];
            campaign[0] = S2C_0x071_Influence.CampaignMode;
            campaign[5] = 13; // the second half
            BinaryPrimitives.WriteInt32LittleEndian(campaign.AsSpan(8), 5000);
            BinaryPrimitives.WriteUInt32LittleEndian(campaign.AsSpan(12), 3u | 4u << 5 | 5u << 10 | 14u << 15);
            BinaryPrimitives.WriteUInt32LittleEndian(campaign.AsSpan(16), 7u | 60u << 18 | 80u << 25); // San d'Oria
            BinaryPrimitives.WriteUInt32LittleEndian(campaign.AsSpan(44), 4u << 1 | 300u << 4 | 200u << 14 | 9u << 24); // zone 13
            campaign[48] = 10; campaign[51] = 90;
            BinaryPrimitives.WriteUInt32LittleEndian(campaign.AsSpan(52), 1000u | 500u << 10);
            var state = new ProgressionState();
            int updates = 0;
            state.InfluenceUpdated += () => updates++;
            Assert.Null(state.Campaign);
            state.UpdateInfluence(new S2C_0x071_Influence(campaign));
            var info = state.Campaign!;
            Assert.Equal(5000, info.AlliedNotes);
            Assert.Equal(new[] { 3, 4, 5, 14 }, info.ControlledZones);
            Assert.Equal(new CampaignNation(7, 60, 80), info.Nations[0]);
            Assert.Equal(new CampaignZone(4, 300, 200, 9, 10, 0, 0, 90, 1000, 500), info.Zones[13]);
            Assert.Equal(default, info.Zones[0]);

            byte[] colonization = new byte[56];
            colonization[0] = S2C_0x071_Influence.ColonizationMode;
            BinaryPrimitives.WriteUInt32LittleEndian(colonization.AsSpan(12), 1u | 2u << 4 | 3u << 8 | 4u << 12 | 5u << 16 | 6u << 20);
            BinaryPrimitives.WriteUInt32LittleEndian(colonization.AsSpan(20), 55u | 2u << 7 | 3u << 10); // Yahse Hunting Grounds
            BinaryPrimitives.WriteInt32LittleEndian(colonization.AsSpan(52), 4321);
            state.UpdateInfluence(new S2C_0x071_Influence(colonization));
            var colony = state.Colonization!;
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, colony.CoalitionRanks);
            Assert.Equal(new ColonizationZone(55, 2, 3), colony.Zones[0]);
            Assert.Equal(4321, colony.Bayld);
            Assert.Equal(2, updates);

            byte[] short3 = new byte[55];
            short3[0] = S2C_0x071_Influence.ColonizationMode;
            Assert.False(new S2C_0x071_Influence(short3).IsValid);
            Assert.False(new S2C_0x071_Influence(new byte[200]).IsValid); // mode 0
        }

        [Fact]
        public void S2C_0x05E_Conquest_KeepsTheCurrentRegionInfluence_AndMapsRegionsToRecords()
        {
            byte[] payload = new byte[176];
            payload[22 + 2 * 4 + 3] = 2; // Norvallen held by Bastok
            payload[130] = 40; payload[131] = 30; payload[132] = 20; payload[144] = 10;
            payload[133] = 44; payload[134] = 33; payload[135] = 22;
            var state = new ProgressionState();
            state.UpdateConquest(new S2C_0x05E_Conquest(payload));

            Assert.Equal(new ConquestInfluence(40, 30, 20, 10, 44, 33, 22), state.ConquestCurrentRegion);
            Assert.True(state.ConquestCurrentRegion.HasInfluence);
            Assert.False(default(ConquestInfluence).HasInfluence);
            // Client region 6 (Norvallen) is conquest record 2.
            Assert.Equal(2, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(6));
            Assert.Equal(2, state.GetRegionConquest(Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(6)).Owner);
            Assert.Equal(0, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(4));   // Ronfaure
            Assert.Equal(16, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(20)); // Tu'Lia
            Assert.Equal(17, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(22)); // Movalpolos
            Assert.Equal(18, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(24)); // Tavnazian Archipelago
            foreach (int none in new[] { 0, 3, 21, 23, 25, 28, 49, -1 }) Assert.Equal(-1, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(none));
            // East Ronfaure (101) is in Ronfaure; Southern San d'Oria (230) is a city, without conquest.
            Assert.Equal(0, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(Gordian.Core.Resources.Tables.ZoneRegions.RegionOf(101)));
            Assert.Equal(-1, Gordian.Core.Resources.Tables.ZoneRegions.ConquestRecordOf(Gordian.Core.Resources.Tables.ZoneRegions.RegionOf(230)));
        }

        [Fact]
        public void S2C_0x05E_0x115_0x073_0x110_DecodesCorrectly()
        {
            // 0x05E Conquest
            byte[] conqPayload = new byte[176];
            conqPayload[0] = 1; // Balance
            conqPayload[1] = 2; // Alliance
            BinaryPrimitives.WriteUInt32LittleEndian(conqPayload.AsSpan(140, 4), 50000); // CP

            var conq = new S2C_0x05E_Conquest(conqPayload);
            Assert.True(conq.IsValid);
            Assert.Equal(1, conq.Balance);
            Assert.Equal(50000u, conq.ConquestPoints);

            // 0x115 Fish
            byte[] fishPayload = new byte[20];
            BinaryPrimitives.WriteUInt16LittleEndian(fishPayload.AsSpan(0, 2), 1000); // Stamina
            BinaryPrimitives.WriteUInt16LittleEndian(fishPayload.AsSpan(12, 2), 30);   // Time

            var fish = new S2C_0x115_Fish(fishPayload);
            Assert.True(fish.IsValid);
            Assert.Equal(1000, fish.Stamina);
            Assert.Equal(30, fish.Time);

            // 0x073 Toteboard
            byte[] totePayload = new byte[68];
            BinaryPrimitives.WriteUInt32LittleEndian(totePayload.AsSpan(0, 4), 1); // SlotIndex
            BinaryPrimitives.WriteUInt16LittleEndian(totePayload.AsSpan(12, 2), 250); // Odds pair 0 = 25.0

            var tote = new S2C_0x073_ChocoboToteboard(totePayload);
            Assert.True(tote.IsValid);
            Assert.Equal(1u, tote.SlotIndex);
            Assert.Equal(250, tote.GetOdds(0));

            // 0x110 Unity
            byte[] unityPayload = new byte[10];
            BinaryPrimitives.WriteUInt32LittleEndian(unityPayload.AsSpan(0, 4), 12345); // Sparks
            BinaryPrimitives.WriteUInt16LittleEndian(unityPayload.AsSpan(4, 2), 50);    // Deeds

            var unity = new S2C_0x110_Unity(unityPayload);
            Assert.True(unity.IsValid);
            Assert.Equal(12345u, unity.Sparks);
            Assert.Equal(50, unity.Deeds);
        }

        [Fact]
        public void S2C_0x0E0_0x0E2_0x11D_PartyPackets_DecodeCorrectly()
        {
            // 0x0E0 GroupComlink
            byte[] comlinkPayload = new byte[4] { 1, 5, 2, 0 };
            var comlink = new S2C_0x0E0_GroupComlink(comlinkPayload);
            Assert.True(comlink.IsValid);
            Assert.Equal(1, comlink.LinkshellNum);
            Assert.Equal(5, comlink.ItemIndex);

            // 0x0E2 GroupList2
            byte[] list2Payload = new byte[44]; // sized to the name, not the full Name[16]
            BinaryPrimitives.WriteUInt32LittleEndian(list2Payload.AsSpan(0, 4), 999);
            BinaryPrimitives.WriteUInt32LittleEndian(list2Payload.AsSpan(4, 4), 800); // HP
            BinaryPrimitives.WriteUInt16LittleEndian(list2Payload.AsSpan(20, 2), 15);  // ActIndex
            Encoding.ASCII.GetBytes("Kupopo").CopyTo(list2Payload.AsSpan(36));

            var list2 = new S2C_0x0E2_GroupList2(list2Payload);
            Assert.True(list2.IsValid);
            Assert.Equal(999u, list2.UniqueNo);
            Assert.Equal(800u, list2.Hp);
            Assert.Equal("Kupopo", list2.GetName());

            // A 3-letter name: 36 fixed bytes + 4 name bytes (padded to 4).
            byte[] shortName = new byte[40];
            Encoding.ASCII.GetBytes("Ayu").CopyTo(shortName.AsSpan(36));
            var shortList2 = new S2C_0x0E2_GroupList2(shortName);
            Assert.True(shortList2.IsValid);
            Assert.Equal("Ayu", shortList2.GetName());

            // 0x11D PartyReq
            byte[] reqPayload = new byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(reqPayload.AsSpan(0, 4), 555);
            BinaryPrimitives.WriteUInt16LittleEndian(reqPayload.AsSpan(4, 2), 7);
            reqPayload[7] = 1; // Status: stopped asking
            System.Text.Encoding.ASCII.GetBytes("Seeker").CopyTo(reqPayload.AsSpan(8));
            BinaryPrimitives.WriteUInt16LittleEndian(reqPayload.AsSpan(24, 2), 3); // Race

            var partyReq = new S2C_0x11D_PartyReq(reqPayload);
            Assert.True(partyReq.IsValid);
            Assert.Equal(555u, partyReq.UniqueNo);
            Assert.Equal(7, partyReq.ActIndex);
            Assert.Equal(1, partyReq.Status);
            Assert.Equal("Seeker", partyReq.Name);
            Assert.Equal(3, partyReq.Race);
        }

        /// <summary>
        /// The client's end for an event ends it only while it is still the active one: a newer event the server started
        /// meanwhile stays active (#1037).
        /// </summary>
        [Fact]
        public void ProgressionState_EndOfAnOlderEvent_LeavesTheNewerOneActive()
        {
            var state = new ProgressionState();
            int ended = 0;
            state.EventEnded += () => ended++;
            state.StartEvent(0x010E6001, 1, 0, 155, 0);
            state.StartEvent(0x010E6001, 1, 0, 156, 0);

            state.EndEvent(0x010E6001, 155);
            Assert.Equal((ushort)156, state.ActiveEvent?.EventPara);
            Assert.Equal(0, ended);

            state.EndEvent(0x010E6001, 156);
            Assert.False(state.IsInEvent);
            Assert.Equal(1, ended);
        }

        /// <summary>
        /// The client's own end of the running event (C2S 0x05B / 0x05C) stops it running, so the position updates the
        /// retail send cycle holds back during an event go out again (#991, #1037).
        /// </summary>
        [Fact]
        public void ProgressionState_ClientEnd_StopsTheRunningEvent()
        {
            var state = new ProgressionState();
            state.StartEvent(0x010E6001, 1, 0, 155, 0);
            state.MarkEventRunning(state.ActiveEvent!);
            Assert.True(state.IsEventRunning);

            state.EndEvent(0x010E6001, 155);
            Assert.False(state.IsEventRunning);
            Assert.False(state.IsInEvent);
        }

        [Fact]
        public void ProgressionState_ManagesKeyItemsAndEvents()
        {
            var state = new ProgressionState();
            bool eventFired = false;
            state.EventStarted += info =>
            {
                eventFired = true;
                Assert.Equal(100, info.EventNum);
            };

            state.StartEvent(1, 2, 100, 0, 1);
            Assert.True(state.IsInEvent);
            Assert.True(eventFired);

            state.EndEvent();
            Assert.False(state.IsInEvent);

            // Key Items
            uint[] acq = new uint[16];
            uint[] seen = new uint[16];
            acq[0] = 1u << 3; // Key item 3
            seen[0] = 1u << 3;

            state.UpdateKeyItems(0, acq, seen);
            Assert.True(state.HasKeyItem(3));
            Assert.True(state.IsKeyItemSeen(3));
            Assert.False(state.HasKeyItem(4));
        }

        [Fact]
        public async Task ProgressionPacketModule_RegistersAndDispatchesPackets()
        {
            var state = new ProgressionState();
            var player = new LocalPlayerState();
            byte[]? sentChunk = null;

            var module = new ProgressionPacketModule(
                state,
                player,
                (data, immediate) =>
                {
                    sentChunk = data.ToArray();
                    return Task.CompletedTask;
                }
            );

            var dispatcher = new PacketDispatcher();
            module.Register(dispatcher);

            // Dispatch 0x032 Event
            byte[] eventPayload = new byte[16];
            BinaryPrimitives.WriteUInt16LittleEndian(eventPayload.AsSpan(6, 2), 222); // EventNum
            var header = new PacketHeader(0x032, 20, 1);

            bool handled = dispatcher.Dispatch(header, eventPayload);
            Assert.True(handled);
            Assert.True(state.IsInEvent);
            Assert.Equal(222, state.ActiveEvent!.EventNum);

            // Send EventEnd for the event the server started
            var started = state.ActiveEvent!;
            await module.SendEventEndAsync(started.UniqueNo, 0, started.ActIndex, 0, started.EventNum, started.EventPara);
            Assert.NotNull(sentChunk);
            Assert.False(state.IsInEvent);
        }

        [Fact]
        public void ProgressionPacketModule_DispatchesChocoboToteboard()
        {
            var state = new ProgressionState();
            var module = new ProgressionPacketModule(state, new LocalPlayerState(), (_, _) => Task.CompletedTask);
            var dispatcher = new PacketDispatcher();
            module.Register(dispatcher);

            bool updated = false;
            state.ToteboardUpdated += () => updated = true;

            byte[] payload = new byte[68];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), 3);                  // SlotIndex
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), (2u << 18) | 7);      // Ident: grade 2, race 7
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(12, 2), 250);                // Pair 0
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(12 + (27 * 2), 2), 1234);    // Pair 27

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x073, 72, 1), payload));
            Assert.True(updated);
            Assert.Equal(3u, state.ToteboardSlotIndex);
            Assert.Equal((2u << 18) | 7, state.ToteboardIdent);
            Assert.Equal(250, state.GetToteboardOdds(0));
            Assert.Equal(1234, state.GetToteboardOdds(27));
            Assert.Equal(0, state.GetToteboardOdds(28));

            module.Unregister(dispatcher);
            Assert.False(dispatcher.Dispatch(new PacketHeader(0x073, 72, 2), payload));
        }

        private static byte[] MiscPayload(ushort type, int dataLength)
        {
            byte[] payload = new byte[4 + dataLength];
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), type);
            BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), (ushort)dataLength);
            return payload;
        }

        private static (ProgressionState Progression, LocalPlayerState Player, PacketDispatcher Dispatcher) MiscSetup()
        {
            var progression = new ProgressionState();
            var player = new LocalPlayerState();
            var dispatcher = new PacketDispatcher();
            new ProgressionPacketModule(progression, player, (_, _) => Task.CompletedTask).Register(dispatcher);
            return (progression, player, dispatcher);
        }

        private static byte[] StatusIconsPayload()
        {
            byte[] p = MiscPayload(S2C_0x063_MiscData.TypeStatusIcons, 192);
            for (int i = 0; i < 32; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4 + i * 2, 2), 0xFF);
                BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 64 + i * 4, 4), 0x7FFFFFFF);
            }
            return p;
        }

        [Fact]
        public void S2C_0x063_MiscData_RejectsShortPayloads()
        {
            Assert.False(new S2C_0x063_MiscData(new byte[2]).IsValid);
            Assert.False(new S2C_0x063_MiscData(MiscPayload(S2C_0x063_MiscData.TypeStatusIcons, 100)).IsValid);
            Assert.True(new S2C_0x063_MiscData(MiscPayload(S2C_0x063_MiscData.TypeUnknown0A, 0)).IsValid);
        }

        /// <summary>
        /// #23: S2C 0x063 type 3 (Monstrosity data 1) gives the Profile's Gladiator rank (<c>(flags &gt;&gt; 2) &amp; 3</c>) and
        /// prestige (<c>prestige &amp; 0xFFFF</c>), as XiPackets world/server/0x0063 lays it out.
        /// </summary>
        [Fact]
        public void S2C_0x063_Monstrosity_GivesGladiatorRankAndPrestige()
        {
            var (progression, _, dispatcher) = MiscSetup();
            byte[] p = MiscPayload(S2C_0x063_MiscData.TypeMonstrosity1, 0xD4);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 4, 4), (2u << 2) | 1u); // flags: rank 2 (HCG), tier 1
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 12, 4), 0x0001_0123u); // prestige 0x123 (high word ignored)

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, (ushort)(p.Length + 4), 1), p));

            Assert.Equal(2, progression.GladiatorRank);
            Assert.Equal(0x123, progression.Prestige);
            Assert.False(new S2C_0x063_MiscData(MiscPayload(S2C_0x063_MiscData.TypeMonstrosity1, 8)).IsValid);
        }

        [Fact]
        public void S2C_0x063_Merits_UpdatesProgressionState()
        {
            var (progression, _, dispatcher) = MiscSetup();
            byte[] p = MiscPayload(S2C_0x063_MiscData.TypeMerits, 8);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4, 2), 4321); // limit points
            ushort word = (ushort)(53 | (12 << 7) | (1 << 13) | (1 << 15)); // merits, BLU bonus, flags
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(6, 2), word);
            p[8] = 30; // max merits

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, 12, 1), p));

            Assert.Equal(4321, progression.LimitPoints);
            Assert.Equal(53, progression.MeritPoints);
            Assert.Equal(12, progression.BluSpellPointBonus);
            Assert.Equal(30, progression.MaxMeritPoints);
            Assert.True(progression.CanUseMeritMode);
            Assert.False(progression.XpCappedOrMeritMode);
            Assert.True(progression.MeritModeEnabled);
        }

        [Fact]
        public void S2C_0x063_JobPoints_UpdatesPerJobTotals()
        {
            var (progression, _, dispatcher) = MiscSetup();
            byte[] p = MiscPayload(S2C_0x063_MiscData.TypeJobPoints, 148);
            p[4] = 1; // unlocked
            int job = 7;
            int at = 4 + 4 + job * 6;
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(at, 2), 1234);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(at + 2, 2), 12);
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(at + 4, 2), 345);

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, 152, 1), p));

            Assert.True(progression.JobPointsUnlocked);
            Assert.Equal(((ushort)1234, (ushort)12, (ushort)345), progression.GetJobPointTotals(job));
            Assert.Equal(default, progression.GetJobPointTotals(8));
        }

        [Fact]
        public void S2C_0x063_TeleportMasks_ExposeUnlockBits()
        {
            var (progression, _, dispatcher) = MiscSetup();
            byte[] p = MiscPayload(S2C_0x063_MiscData.TypeHomepoints, 64);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 4, 4), 1u << 5); // home point word 1: bit 37
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 16, 4), 1u); // survival guide word 0: bit 0
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 48, 4), 1u << 31); // telepoint: bit 31

            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, 68, 1), p));

            Assert.True(progression.HasHomePoint(37));
            Assert.False(progression.HasHomePoint(36));
            Assert.True(progression.HasSurvivalGuide(0));
            Assert.False(progression.HasWaypoint(0));
            Assert.True(progression.HasTelepoint(31));
            Assert.False(progression.HasTelepoint(32));
        }

        [Fact]
        public void S2C_0x063_Unity_FillsTheRightWeek()
        {
            var (progression, _, dispatcher) = MiscSetup();

            byte[] points = MiscPayload(S2C_0x063_MiscData.TypeUnity, 140);
            points[4] = 1; // current week
            points[5] = 2; // points
            BinaryPrimitives.WriteUInt16LittleEndian(points.AsSpan(4 + 8, 2), 0x0208);
            BinaryPrimitives.WriteUInt32LittleEndian(points.AsSpan(4 + 10 + 3 * 4, 4), 777);
            BinaryPrimitives.WriteUInt32LittleEndian(points.AsSpan(4 + 10 + 10 * 4, 4), 99);
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, 144, 1), points));

            byte[] personal = MiscPayload(S2C_0x063_MiscData.TypeUnity, 140);
            personal[4] = 0; // previous week
            personal[5] = 0x14;
            BinaryPrimitives.WriteUInt16LittleEndian(personal.AsSpan(4 + 8, 2), 2500);
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, 144, 2), personal));

            Assert.Equal(777u, progression.UnityWeeks[1].Points[3]);
            Assert.Equal(99u, progression.UnityWeeks[1].Points[10]);
            Assert.Equal(0u, progression.UnityWeeks[0].Points[3]);
            Assert.Equal((ushort)2500, progression.UnityWeeks[0].PersonalRankingPoints);
        }

        [Fact]
        public void S2C_0x063_StatusIcons_StoreIdsAndTimers()
        {
            var (_, player, dispatcher) = MiscSetup();
            byte[] p = StatusIconsPayload();
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4, 2), 40);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 64, 4), unchecked((uint)((1000L + 30) * 60))); // 30 s left at t=1000
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4 + 2, 2), 33); // untimed

            int updates = 0;
            player.BuffsUpdated += () => updates++;
            Assert.True(dispatcher.Dispatch(new PacketHeader(0x063, 196, 1), p));

            Assert.Equal(1, updates);
            Assert.Equal((ushort)40, player.StatusIconIds[0]);
            Assert.Equal((ushort)33, player.StatusIconIds[1]);
            Assert.Equal(30.0, player.GetStatusIconRemainingSeconds(0, 1000));
            Assert.Null(player.GetStatusIconRemainingSeconds(1, 1000)); // no timer
            Assert.Null(player.GetStatusIconRemainingSeconds(2, 1000)); // empty slot
        }

        [Fact]
        public void S2C_0x063_StatusIconRemaining_SurvivesTimestampOverflow()
        {
            var (_, player, dispatcher) = MiscSetup();
            byte[] p = StatusIconsPayload();
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(4, 2), 40);
            long now = 80_000_000; // now * 60 exceeds 2^32
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4 + 64, 4), unchecked((uint)((now + 12) * 60)));
            dispatcher.Dispatch(new PacketHeader(0x063, 196, 1), p);

            Assert.Equal(12.0, player.GetStatusIconRemainingSeconds(0, now));
        }
    }
}

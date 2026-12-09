// src/Gordian.Core/Network/Packets/PartyPacketModule.cs
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.World;

namespace Gordian.Core.Network.Packets
{
    /// <summary>
    /// Packet domain module managing Party &amp; Alliance networking, invites, member lists, and commands.
    /// Operates zero-allocation in the packet handling loop.
    /// </summary>
    public sealed class PartyPacketModule
    {
        private readonly PartyState _partyState;
        private readonly Func<ReadOnlyMemory<byte>, bool, Task> _sendChunkCallback;
        private readonly Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? _logPacketCallback;
        private ushort _sequenceNumber;

        public PartyState State => _partyState;
        public bool LogOutboundOnRoute { get; set; } = true;

        public PartyPacketModule(
            PartyState partyState,
            Func<ReadOnlyMemory<byte>, bool, Task> sendChunkCallback,
            Action<PacketDirection, ushort, ushort, ReadOnlySpan<byte>>? logPacketCallback = null)
        {
            _partyState = partyState ?? throw new ArgumentNullException(nameof(partyState));
            _sendChunkCallback = sendChunkCallback ?? throw new ArgumentNullException(nameof(sendChunkCallback));
            _logPacketCallback = logPacketCallback;
        }

        public void Register(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);

            dispatcher.Register(S2C_0x0DC_GroupSolicitReq.PacketId, HandleGroupSolicitReq);
            dispatcher.Register(S2C_0x0DE_GroupSolicitNo.PacketId, HandleGroupSolicitNo);
            dispatcher.Register(S2C_0x0C8_GroupTbl.PacketId, HandleGroupTbl);
            dispatcher.Register(S2C_0x0DD_GroupList.PacketId, HandleGroupList);
            dispatcher.Register(S2C_0x0E0_GroupComlink.PacketId, HandleGroupComlink);
            dispatcher.Register(S2C_0x0E2_GroupList2.PacketId, HandleGroupList2);
            dispatcher.Register(S2C_0x11D_PartyReq.PacketId, HandlePartyReq);
        }

        public void Unregister(IPacketDispatcher dispatcher)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);

            dispatcher.Unregister(S2C_0x0DC_GroupSolicitReq.PacketId);
            dispatcher.Unregister(S2C_0x0DE_GroupSolicitNo.PacketId);
            dispatcher.Unregister(S2C_0x0C8_GroupTbl.PacketId);
            dispatcher.Unregister(S2C_0x0DD_GroupList.PacketId);
            dispatcher.Unregister(S2C_0x0E0_GroupComlink.PacketId);
            dispatcher.Unregister(S2C_0x0E2_GroupList2.PacketId);
            dispatcher.Unregister(S2C_0x11D_PartyReq.PacketId);
        }

        private void HandleGroupSolicitReq(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var req = new S2C_0x0DC_GroupSolicitReq(payload);
            if (!req.IsValid) return;

            string inviterName = req.GetInviterName();
            var invite = new PartyInvite(
                InviterId: req.UniqueNo,
                InviterTargetIndex: req.ActIndex,
                InviterName: inviterName,
                Kind: req.Kind,
                Timestamp: DateTime.UtcNow
            );

            GordianLog.Info(LogCategories.Party, $"Received party invite from '{inviterName}' (ID: 0x{req.UniqueNo:X8}, TargIdx: {req.ActIndex}, Kind: {req.Kind})");
            _partyState.SetPendingInvite(invite);
        }

        private void HandleGroupSolicitNo(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var no = new S2C_0x0DE_GroupSolicitNo(payload);
            GordianLog.Info(LogCategories.Party, $"Party invite cleared/reset (Reason: {no.Reason})");
            _partyState.ClearPendingInvite();
        }

        private void HandleGroupTbl(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var tbl = new S2C_0x0C8_GroupTbl(payload);
            if (!tbl.IsValid) return;

            GordianLog.Debug(LogCategories.Party, $"Group table received with {tbl.EntryCount} members (Kind: {tbl.Kind})");
            if (tbl.EntryCount == 0)
            {
                _partyState.ClearParty();
                return;
            }

            // The table lists the whole party or alliance, grouped by party; slots count from 0 within each party.
            var listed = new List<uint>(tbl.EntryCount);
            Span<byte> nextSlot = stackalloc byte[4];
            for (int i = 0; i < tbl.EntryCount; i++)
            {
                uint id = tbl.GetEntryUniqueNo(i);
                if (id == 0) continue;
                listed.Add(id);

                byte partyNumber = tbl.GetEntryPartyNumber(i);
                _partyState.UpsertMember(new PartyMember
                {
                    ServerId = id,
                    TargetIndex = tbl.GetEntryActIndex(i),
                    IsLeader = tbl.IsEntryLeader(i),
                    IsAllianceLeader = tbl.IsEntryAllianceLeader(i),
                    IsQuartermaster = tbl.IsEntryQuartermaster(i),
                    IsAllianceQuartermaster = tbl.IsEntryAllianceQuartermaster(i),
                    ZoneId = tbl.GetEntryZoneNo(i),
                    PartyNumber = partyNumber,
                    MemberNumber = nextSlot[partyNumber]++
                }, includeVitals: false);
            }
            // LandSandBoat sends this table with every slot empty (UniqueNo 0) when the character is not in a party any more
            // (CParty::DisbandParty / RemoveMember: GROUP_TBL(nullptr)): that is Solo, not a party of one.
            if (listed.Count == 0) _partyState.ClearParty();
            else _partyState.RetainMembers(listed);
        }

        /// <summary>
        /// LandSandBoat follows the empty group table that ends a party with a member list for the character alone with
        /// every flag clear (<c>GROUP_LIST(PChar, 0, 0, zone)</c> in party.cpp, sent to whoever was left or left): a real
        /// party always lists its members in the table first, so such a packet with no roster is "not in a party", not a
        /// party of one (#397; a party of one has the leader flag set on its one member).
        /// </summary>
        private bool IsSoloNotice(uint attributes) => attributes == 0 && _partyState.Members.Count == 0;

        private void HandleGroupList(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var list = new S2C_0x0DD_GroupList(payload);
            if (!list.IsValid) return;

            if (IsSoloNotice(list.GAttr))
            {
                GordianLog.Debug(LogCategories.Party, "Group member update with no flags and no roster: not in a party.");
                return;
            }

            string name = list.GetName();
            var member = new PartyMember
            {
                ServerId = list.UniqueNo,
                TargetIndex = list.ActIndex,
                Name = name,
                Hp = list.Hp,
                Mp = list.Mp,
                Tp = list.Tp,
                Hpp = list.Hpp,
                Mpp = list.Mpp,
                ZoneId = list.ZoneNo,
                MainJob = list.MainJob,
                MainJobLevel = list.MainJobLevel,
                SubJob = list.SubJob,
                SubJobLevel = list.SubJobLevel,
                IsLeader = list.IsPartyLeader,
                IsAllianceLeader = list.IsAllianceLeader,
                IsQuartermaster = list.IsQuartermaster,
                IsAllianceQuartermaster = list.IsAllianceQuartermaster,
                IsLevelSynced = list.IsLevelSynced,
                MasterJobLevel = list.MasterJobLevel,
                MasterJobFlags = list.MasterJobFlags,
                IsMogHouseOpen = list.MoghouseFlg != 0,
                PartyNumber = list.PartyNumber,
                MemberNumber = list.MemberNumber
            };

            GordianLog.Debug(LogCategories.Party, $"Group member update: '{name}' (HP: {list.Hp}, MP: {list.Mp}, TP: {list.Tp}, Job: {list.MainJob}{list.MainJobLevel})");
            _partyState.UpsertMember(member);
        }

        /// <summary>
        /// Sends an outbound party or alliance invite (C2S 0x06E).
        /// </summary>
        public async Task SendInviteAsync(uint targetServerId, ushort targetIndex, PartyKind kind = PartyKind.Party)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupSolicitReq(targetServerId, targetIndex, kind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x06E, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            GordianLog.Info(LogCategories.Party, $"Sent party invite to ServerId: 0x{targetServerId:X8}, Index: {targetIndex}");
        }

        /// <summary>
        /// Responds to a pending party or alliance invite by accepting (C2S 0x074).
        /// </summary>
        public async Task AcceptInviteAsync()
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupSolicitRes(accept: true, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x074, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            _partyState.ClearPendingInvite();
            GordianLog.Info(LogCategories.Party, "Accepted party invitation.");
        }

        /// <summary>
        /// Responds to a pending party or alliance invite by declining (C2S 0x074).
        /// </summary>
        public async Task DeclineInviteAsync()
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupSolicitRes(accept: false, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x074, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            _partyState.ClearPendingInvite();
            GordianLog.Info(LogCategories.Party, "Declined party invitation.");
        }

        /// <summary>
        /// Leaves the current party or alliance (C2S 0x06F).
        /// </summary>
        public async Task LeavePartyAsync(PartyKind kind = PartyKind.Party)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupLeave(kind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x06F, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            _partyState.ClearParty();
            GordianLog.Info(LogCategories.Party, "Left party.");
        }

        /// <summary>
        /// Disbands the current party or alliance (C2S 0x070).
        /// </summary>
        public async Task DisbandPartyAsync(PartyKind kind = PartyKind.Party)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupBreakup(kind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x070, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            _partyState.ClearParty();
            GordianLog.Info(LogCategories.Party, "Disbanded party.");
        }

        /// <summary>
        /// Kicks / strikes a member from the party or alliance (C2S 0x071).
        /// </summary>
        public async Task KickMemberAsync(uint targetServerId, ushort targetIndex, string name, byte kind = 0)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupStrike(targetServerId, targetIndex, name, kind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x071, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            _partyState.RemoveMember(targetServerId);
            GordianLog.Info(LogCategories.Party, $"Kicked member '{name}' (ID: 0x{targetServerId:X8}) from party.");
        }

        /// <summary>
        /// Requests updated party member list (C2S 0x076).
        /// </summary>
        public async Task SendGroupListReqAsync(byte kind = 0)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupListReq(kind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x076, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            GordianLog.Debug(LogCategories.Party, $"Sent GroupListReq (Kind={kind})");
        }

        /// <summary>
        /// Changes group settings, e.g. set party leader or level sync (C2S 0x077).
        /// </summary>
        public async Task SendGroupChange2Async(string name, byte kind, byte changeKind)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildGroupChange2(name, kind, changeKind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x077, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            GordianLog.Info(LogCategories.Party, $"Sent GroupChange2: Name='{name}', Kind={kind}, ChangeKind={changeKind}");
        }

        /// <summary>
        /// Requests to join target player's party (/partyrequestcmd) (C2S 0x11C).
        /// </summary>
        public async Task SendPartyRequestAsync(uint targetServerId, ushort targetIndex, byte kind = 0)
        {
            ushort seq = ++_sequenceNumber;
            byte[] packet = PartyPacketBuilder.BuildPartyRequest(targetServerId, targetIndex, kind, seq);
            if (LogOutboundOnRoute)
            {
                _logPacketCallback?.Invoke(PacketDirection.Outbound, 0x11C, seq, packet);
            }
            await _sendChunkCallback(packet, true).ConfigureAwait(false);
            GordianLog.Info(LogCategories.Party, $"Sent PartyRequest: TargetServerId=0x{targetServerId:X8}, Kind={kind}");
        }

        private void HandleGroupComlink(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var comlink = new S2C_0x0E0_GroupComlink(payload);
            if (!comlink.IsValid) return;

            GordianLog.Debug(LogCategories.Party, $"Group Comlink update: LinkshellNum={comlink.LinkshellNum}, ItemIndex={comlink.ItemIndex}, Category={comlink.Category}");
            // LinkshellNum is the slot (1 or 2); ItemIndex/Category locate the equipped linkshell item, ItemIndex 0 when unequipped.
            _partyState.SetLinkshellItem(comlink.LinkshellNum, comlink.ItemIndex, (ContainerId)comlink.Category);
        }

        private void HandleGroupList2(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var list2 = new S2C_0x0E2_GroupList2(payload);
            if (!list2.IsValid) return;

            if (IsSoloNotice(list2.GAttr)) return;

            string name = list2.GetName();
            var member = new PartyMember
            {
                ServerId = list2.UniqueNo,
                TargetIndex = list2.ActIndex,
                Name = name,
                Hp = list2.Hp,
                Mp = list2.Mp,
                Tp = list2.Tp,
                Hpp = list2.Hpp,
                Mpp = list2.Mpp,
                ZoneId = list2.ZoneNo,
                MainJob = list2.MainJob,
                MainJobLevel = list2.MainJobLevel,
                SubJob = list2.SubJob,
                SubJobLevel = list2.SubJobLevel,
                IsLeader = list2.IsPartyLeader,
                IsAllianceLeader = list2.IsAllianceLeader,
                IsQuartermaster = list2.IsQuartermaster,
                IsAllianceQuartermaster = list2.IsAllianceQuartermaster,
                IsLevelSynced = list2.IsLevelSynced,
                MasterJobLevel = list2.MasterJobLevel,
                MasterJobFlags = list2.MasterJobFlags,
                IsMogHouseOpen = list2.MoghouseFlg != 0,
                PartyNumber = list2.PartyNumber,
                MemberNumber = list2.MemberNumber
            };

            GordianLog.Debug(LogCategories.Party, $"Group member (List2) update: '{name}' (Job: {list2.MainJob}{list2.MainJobLevel})");
            _partyState.UpsertMember(member);
        }

        private void HandlePartyReq(PacketHeader header, ReadOnlySpan<byte> payload)
        {
            var req = new S2C_0x11D_PartyReq(payload);
            if (!req.IsValid) return;

            GordianLog.Info(LogCategories.Party, $"Party join request from '{req.Name}' (ServerId=0x{req.UniqueNo:X8}, Status={req.Status})");
            _partyState.SetJoinRequest(new PartyJoinRequest(req.UniqueNo, req.ActIndex, req.Name, req.Race, DateTime.UtcNow), req.Status == 0);
        }
    }
}

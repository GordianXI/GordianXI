// src/Gordian.Engine/Ui/PartyWindowOrder.cs
using System.Collections.Generic;
using System.Linq;
using Gordian.Core.World;

namespace Gordian.Engine.Ui
{
    /// <summary>
    /// The order the party and alliance windows list members in, which F1-F6, the D-pad and the sub-target cursor follow
    /// too. Your own party starts with you, whoever leads or joined first, then the others in the server's slot order
    /// (<see cref="PartyMember.MemberNumber"/>); the alliance's other parties keep slot order (#1078: retail on local
    /// LandSandBoat, 2026-12-11, three formations of one party, each client listing its own character first).
    /// </summary>
    public static class PartyWindowOrder
    {
        /// <summary>The party number of your own party: the one you are listed in, 0 before any list names you.</summary>
        public static byte OwnPartyNumber(IReadOnlyList<PartyMember> members, uint localId) =>
            members.FirstOrDefault(m => m.ServerId == localId)?.PartyNumber ?? 0;

        /// <summary>Your own party as its window lists it: you, then the others in slot order.</summary>
        public static IEnumerable<PartyMember> OwnParty(IReadOnlyList<PartyMember> members, uint localId)
        {
            byte own = OwnPartyNumber(members, localId);
            return members.Where(m => m.PartyNumber == own).OrderBy(m => m.ServerId == localId ? 0 : 1).ThenBy(m => m.MemberNumber);
        }

        /// <summary>The alliance's other parties by party number (the upper alliance window, then the lower), each in slot order.</summary>
        public static IEnumerable<IReadOnlyList<PartyMember>> OtherParties(IReadOnlyList<PartyMember> members, uint localId)
        {
            byte own = OwnPartyNumber(members, localId);
            return members.Where(m => m.PartyNumber != own).GroupBy(m => m.PartyNumber).OrderBy(g => g.Key)
                .Select(g => (IReadOnlyList<PartyMember>)g.OrderBy(m => m.MemberNumber).ToList());
        }

        /// <summary>Every member down the windows: your own party, then the alliance's other parties.</summary>
        public static IEnumerable<PartyMember> All(IReadOnlyList<PartyMember> members, uint localId) =>
            OwnParty(members, localId).Concat(OtherParties(members, localId).SelectMany(p => p));
    }
}

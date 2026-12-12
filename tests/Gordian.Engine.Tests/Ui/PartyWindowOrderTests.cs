// tests/Gordian.Engine.Tests/Ui/PartyWindowOrderTests.cs
using System.Linq;
using Gordian.Core.World;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class PartyWindowOrderTests
    {
        /// <summary>Your own party lists you first whatever your slot, then the others in slot order (#1078).</summary>
        [Fact]
        public void OwnParty_ListsYouFirst_ThenTheOthersInSlotOrder()
        {
            var members = new[]
            {
                new PartyMember { ServerId = 20, MemberNumber = 2 },
                new PartyMember { ServerId = 10, MemberNumber = 0, IsLeader = true },
                new PartyMember { ServerId = 1, MemberNumber = 1 },
                new PartyMember { ServerId = 30, MemberNumber = 0, PartyNumber = 1 },
            };

            Assert.Equal(new uint[] { 1, 10, 20 }, PartyWindowOrder.OwnParty(members, 1).Select(m => m.ServerId));
        }

        /// <summary>The alliance's other parties keep slot order and follow your party, upper window first.</summary>
        [Fact]
        public void All_FollowsYourPartyWithTheOtherPartiesInSlotOrder()
        {
            var members = new[]
            {
                new PartyMember { ServerId = 41, MemberNumber = 1, PartyNumber = 2 },
                new PartyMember { ServerId = 31, MemberNumber = 1, PartyNumber = 1 },
                new PartyMember { ServerId = 2, MemberNumber = 0, PartyNumber = 0 },
                new PartyMember { ServerId = 1, MemberNumber = 1 },
                new PartyMember { ServerId = 30, MemberNumber = 0, PartyNumber = 1 },
                new PartyMember { ServerId = 40, MemberNumber = 0, PartyNumber = 2 },
            };

            Assert.Equal(new uint[] { 1, 2, 30, 31, 40, 41 }, PartyWindowOrder.All(members, 1).Select(m => m.ServerId));
            Assert.Equal(new uint[] { 30, 31 }, PartyWindowOrder.OtherParties(members, 1).First().Select(m => m.ServerId));
        }

        /// <summary>Before any list names you, your party is party 0, in slot order.</summary>
        [Fact]
        public void OwnParty_WithoutYou_KeepsSlotOrder()
        {
            var members = new[]
            {
                new PartyMember { ServerId = 20, MemberNumber = 1 },
                new PartyMember { ServerId = 10, MemberNumber = 0 },
            };

            Assert.Equal(new uint[] { 10, 20 }, PartyWindowOrder.OwnParty(members, 1).Select(m => m.ServerId));
        }
    }
}

using System;
using System.IO;
using System.Linq;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>The Mog House exit menu and its area list (#354, image-23 of round 1).</summary>
    public class MogHouseExitMenuTests
    {
        private static string GameDirectory => RetailData.GameDirectory ?? string.Empty;

        [Fact]
        public void NoExitUnlocked_IsTheYesNoPrompt()
        {
            Assert.False(MogHouseExitMenu.HasMenu(MogHouseExitBit.Default));
            Assert.Empty(MogHouseExitMenu.AreaOptions(MogHouseExitBit.Default, 230, _ => "x", true, out int cursor));
            Assert.Equal(0, cursor);
            Assert.True(MogHouseExitMenu.HasMenu(MogHouseExitBit.Adoulin));
        }

        [Fact]
        public void MainMenu_HasRetailsRows_ChangeFloorsGreyedWithoutASecondFloor()
        {
            var rows = MogHouseExitMenu.MainOptions(null, canChangeFloors: false);
            Assert.Equal(new[] { "Stay in your room.", "Area you entered from.", "Change floors.", "Select an area to exit to." }, rows.Select(o => o.Text));
            Assert.Equal(new[] { MogHouseExitMenu.Stay, MogHouseExitMenu.AreaEnteredFrom, MogHouseExitMenu.ChangeFloors, MogHouseExitMenu.SelectArea }, rows.Select(o => o.Number));
            Assert.Equal(new[] { false, false, true, false }, rows.Select(o => o.Greyed));
            Assert.False(MogHouseExitMenu.MainOptions(null, canChangeFloors: true)[2].Greyed);
            Assert.Equal("Which area do you want to exit to?", MogHouseExitMenu.Question(_ => null));
        }

        [Fact]
        public void Floors_FollowTheLoginPacket()
        {
            // LandSandBoat sends MyroomSubMapNumber 2 on the second floor; the client keeps (n >> 1) & 3.
            // On the first floor it sends 0, and S2C 0x067's MogExpansionFlag says whether the second is unlocked.
            Assert.False(MogHouseRooms.CanChangeFloors(0, mogExpansionUnlocked: false));
            Assert.True(MogHouseRooms.CanChangeFloors(0, mogExpansionUnlocked: true));
            Assert.True(MogHouseRooms.CanChangeFloors(2, mogExpansionUnlocked: false));
            Assert.Equal(MogHouseExitMode.Mog2F, MogHouseRooms.FloorChangeMode(0x124));
            Assert.Equal(MogHouseExitMode.Mog1F, MogHouseRooms.FloorChangeMode(0x268));
        }

        [Fact]
        public void AreaList_IsTheCitysAreasThenTheMogGarden_WithTheCursorOnTheAreaEnteredFrom()
        {
            string? Name(int zone) => zone switch { 256 => "Western Adoulin", 257 => "Eastern Adoulin", 280 => "Mog Garden", _ => null };
            var options = MogHouseExitMenu.AreaOptions(MogHouseExitBit.Adoulin, 257, Name, true, out int cursor);
            Assert.Equal(new[] { "Western Adoulin", "Eastern Adoulin", "Mog Garden" }, options.Select(o => o.Text));
            Assert.Equal(new[] { 1, 2, 127 }, options.Select(o => o.Number));
            Assert.Equal(1, cursor);

            var jeuno = MogHouseExitMenu.AreaOptions(MogHouseExitBit.Jeuno, 245, null, true, out cursor);
            Assert.Equal(new[] { "Zone 243", "Zone 244", "Zone 245", "Zone 246", "Zone 280" }, jeuno.Select(o => o.Text));
            Assert.Equal(2, cursor);

            // Retail hides the Mog Garden until it is open to the character.
            var hidden = MogHouseExitMenu.AreaOptions(MogHouseExitBit.Adoulin, 257, Name, false, out _);
            Assert.Equal(new[] { "Western Adoulin", "Eastern Adoulin" }, hidden.Select(o => o.Text));
        }

        [Fact]
        public void MogGarden_NeedsTheGardenOpen()
        {
            var progression = new ProgressionState();
            Assert.False(MogHouseRooms.OffersMogGarden(MogHouseExitBit.Adoulin, progression, nationRank: 2));
            Assert.True(MogHouseRooms.OffersMogGarden(MogHouseExitBit.Adoulin, progression, nationRank: 3));

            // The Pioneer's Badge (2157: key item table 4, bit 109) opens it without the rank.
            var acquired = new uint[16];
            acquired[109 / 32] = 1u << (109 % 32);
            progression.UpdateKeyItems(4, acquired, new uint[16]);
            Assert.True(MogHouseRooms.OffersMogGarden(MogHouseExitBit.Adoulin, progression, nationRank: 1));

            // Any city with its exit unlocked; none without (no area list then).
            Assert.True(MogHouseRooms.OffersMogGarden(MogHouseExitBit.Jeuno, progression, nationRank: 1));
            Assert.False(MogHouseRooms.OffersMogGarden(MogHouseExitBit.Default, progression, nationRank: 5));
        }

        [Fact]
        public void AreaAnswers_MapToExitModes_CancelToNothing()
        {
            Assert.Equal(MogHouseExitMode.Option1, MogHouseExitMenu.AreaModeOf(1, 4));
            Assert.Equal(MogHouseExitMode.Option4, MogHouseExitMenu.AreaModeOf(4, 4));
            Assert.Equal(MogHouseExitMode.MogGarden, MogHouseExitMenu.AreaModeOf(127, 2));
            Assert.Null(MogHouseExitMenu.AreaModeOf(255, 4));
            Assert.Null(MogHouseExitMenu.AreaModeOf(3, 2));
            Assert.Null(MogHouseExitMenu.AreaModeOf(0, 2));
        }

        [Fact]
        public void Texts_MatchTheMenuMessageTable()
        {
            RetailData.SkipIfMissing();
            var rm = new ResourceManager(GameDirectory);
            string? Text(int id) => rm.TryGetString(DMsgCategory.MenuMessages, id, out var t) ? t : null;
            Assert.Equal(MogHouseExitMenu.QuestionFallback, Text(MogHouseExitMenu.QuestionText));
            Assert.Equal(MogHouseExitMenu.MainOptions(null, false).Select(o => o.Text), MogHouseExitMenu.MainOptions(Text, false).Select(o => o.Text));
            Assert.True(rm.TryGetString(DMsgCategory.ZoneNames, MogHouseRooms.MogGardenZone, out var garden));
            Assert.Equal("Mog Garden", garden);
        }
    }
}

// tests/Gordian.Engine.Tests/Ui/ChatInputTargetTests.cs
using System.Buffers.Binary;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Gordian.Engine.Sessions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// #1267: the text beside the chat input line's tab, the linkshell's name or the Unity leader's, or "No Linkshell" /
    /// "No Unity" (retail on local LSB, 2026-12-14).
    /// </summary>
    public class ChatInputTargetTests
    {
        private static readonly StockUiLinkshellItem Pearlsack = new("Chatmodes", StockUiLinkshellKind.Pearlsack, 0, 5, 3, 2, 0x00F);

        private static StockUiMenuController Menus(int worn = 0, int leader = 0)
        {
            var social = new StockUiPartyActionsTests.FakeSocial();
            if (worn == 2) social.Linkshells.Add(Pearlsack);
            return new StockUiMenuController
            {
                Social = social,
                HasLinkshell = slot => slot == worn,
                UnityLeader = () => leader,
                MenuStringText = id => id == StockUiProgression.FirstUnityName + 4 ? "Maat" : null,
            };
        }

        [Fact]
        public void Linkshell_ShowsTheWornShellsNameAndItem()
        {
            var target = Assert.NotNull(Menus(worn: 2).ChatInputTarget(ChatInputMode.Linkshell2));
            Assert.Equal("Chatmodes", target.Text);
            Assert.Equal(StockUiMenuController.LinkshellNameTint, target.Tint);
            Assert.Equal(StockUiLinkshellKind.Pearlsack, target.Shell);
            Assert.Equal((ushort)0x00F, target.ShellColor);
        }

        [Theory]
        [InlineData(ChatInputMode.Linkshell, 2)]
        [InlineData(ChatInputMode.Linkshell2, 0)]
        public void Linkshell_WithNoneInThatSlot_SaysNoLinkshell(ChatInputMode mode, int worn)
        {
            var target = Assert.NotNull(Menus(worn).ChatInputTarget(mode));
            Assert.Equal(StockUiMenuController.NoLinkshellText, target.Text);
            Assert.Equal(StockUiMenuController.NoLinkshellTint, target.Tint);
            Assert.Null(target.Shell);
        }

        [Fact]
        public void Linkshell_WornButNotYetPlaced_ShowsNothing()
        {
            // A 0x0CC linkshell line says a shell is worn before S2C 0x0E0 says which item it is.
            Assert.Null(Menus(worn: 1).ChatInputTarget(ChatInputMode.Linkshell));
        }

        [Fact]
        public void Unity_ShowsTheLeaderInGrey_OrNoUnityInRed()
        {
            var maat = Assert.NotNull(Menus(leader: 5).ChatInputTarget(ChatInputMode.Unity));
            Assert.Equal("Maat", maat.Text);
            Assert.Equal(StockUiMenuController.NoLinkshellTint, maat.Tint);

            var none = Assert.NotNull(Menus().ChatInputTarget(ChatInputMode.Unity));
            Assert.Equal(StockUiMenuController.NoUnityText, none.Text);
            Assert.Equal(StockUiMenuController.NoUnityTint, none.Tint);
        }

        [Theory]
        [InlineData(ChatInputMode.Say)]
        [InlineData(ChatInputMode.Tell)]
        [InlineData(ChatInputMode.Party)]
        [InlineData(null)]
        public void OtherTabs_ShowNothing(ChatInputMode? tab) => Assert.Null(Menus(worn: 2, leader: 5).ChatInputTarget(tab));

        [Fact]
        public void Session_ReadsTheShellWornInASlotFromItsItem()
        {
            var session = new CharacterSession("Tester", 1, "acct", new SessionNetworkManager("127.0.0.1", 54231));
            var parser = session.NetworkManager.Parser;
            var ext = new byte[24];
            BinaryPrimitives.WriteUInt32LittleEndian(ext, 3);
            BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(6), 0xF00F);
            Assert.True(LinkshellNameCodec.TryEncode("Chatmodes", ext.AsSpan(9, 15)));
            parser.Inventory.SetItemAttributes(ContainerId.Inventory, 1, 514, 1, 0, ItemLockFlag.Linkshell, ext);
            parser.Party.SetLinkshellItem(2, 1, ContainerId.Inventory);

            var target = Assert.NotNull(session.ActionService.Menus.ChatInputTarget(ChatInputMode.Linkshell2));
            Assert.Equal("Chatmodes", target.Text);
            Assert.Equal(StockUiLinkshellKind.Pearlsack, target.Shell);
            Assert.Equal((ushort)0x00F, target.ShellColor);
            Assert.Equal(StockUiMenuController.NoLinkshellText, session.ActionService.Menus.ChatInputTarget(ChatInputMode.Linkshell)!.Value.Text);

            // A new colour for the same item is read again, not the last frame's.
            BinaryPrimitives.WriteUInt16LittleEndian(ext.AsSpan(6), 0xF0F0);
            parser.Inventory.SetItemAttributes(ContainerId.Inventory, 1, 514, 1, 0, ItemLockFlag.Linkshell, ext);
            Assert.Equal((ushort)0x0F0, session.ActionService.Menus.ChatInputTarget(ChatInputMode.Linkshell2)!.Value.ShellColor);
        }
    }
}

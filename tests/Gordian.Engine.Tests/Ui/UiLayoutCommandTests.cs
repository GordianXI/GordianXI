// tests/Gordian.Engine.Tests/Ui/UiLayoutCommandTests.cs
using System;
using System.Threading.Tasks;
using Gordian.Engine.Actions;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;
using Gordian.Engine.Ui;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    public class UiLayoutCommandTests
    {
        private static PlayerActionService CreateService()
        {
            var profile = new SessionProfile();
            var world = new WorldState();
            var localPlayer = new LocalPlayerState { ServerId = 0x01020304 };
            Task Send(ReadOnlyMemory<byte> chunk, bool urgent) => Task.CompletedTask;
            return new PlayerActionService(profile, world, localPlayer,
                new CombatPacketModule(new CombatState(), localPlayer, Send), new ChatPacketModule(Send),
                new PartyPacketModule(new PartyState(), Send), new EntityPacketModule(world, localPlayer, Send),
                new LifecyclePacketModule(profile, Send), Send);
        }

        [Theory]
        [InlineData("/uilayout party hide", "party hide")]
        [InlineData("/uil scale 2", "scale 2")]
        [InlineData("/uilayout", "")]
        public void Router_RecognizesUiLayout(string input, string args)
        {
            var result = ChatCommandRouter.Parse(input);
            Assert.Equal(ChatCommandResultKind.UiLayout, result.Kind);
            Assert.Equal(args, result.Message);
        }

        [Fact]
        public void Command_GridAndSnapOptions_DefaultOff()
        {
            var service = CreateService();
            var layout = service.UiLayout;
            Assert.False(layout.ShowGrid); // legacy parity: off until the player opts in (#211)
            Assert.False(layout.SnapToGrid);
            Assert.False(layout.SnapToEdges);

            Assert.True(service.ApplyUiLayoutCommand("grid on").Success);
            Assert.True(layout.ShowGrid);
            Assert.False(layout.SnapToGrid); // independent toggles
            Assert.True(service.ApplyUiLayoutCommand("grid 32").Success);
            Assert.Equal(32, layout.GridSize);
            Assert.True(service.ApplyUiLayoutCommand("grid 2").Success);
            Assert.Equal(StockUiLayout.MinGridSize, layout.GridSize);
            Assert.True(service.ApplyUiLayoutCommand("grid off").Success);
            Assert.False(layout.ShowGrid);

            Assert.True(service.ApplyUiLayoutCommand("snap on").Success);
            Assert.True(layout.SnapToGrid);
            Assert.True(service.ApplyUiLayoutCommand("snap edges on").Success);
            Assert.True(layout.SnapToEdges);
            Assert.Contains("snap to edges", service.ApplyUiLayoutCommand("").Message);
            Assert.True(service.ApplyUiLayoutCommand("snap edges off").Success);
            Assert.False(layout.SnapToEdges);
            Assert.True(service.ApplyUiLayoutCommand("snap off").Success);
            Assert.False(layout.SnapToGrid);

            Assert.Contains("grid", service.ApplyUiLayoutCommand("grid sideways").Message); // usage
            Assert.Contains("snap", service.ApplyUiLayoutCommand("snap edges").Message);
        }

        [Fact]
        public void Command_UnlocksAndLocksTheDragMode()
        {
            var service = CreateService();
            Assert.False(service.UiDrag.Unlocked); // legacy parity: locked until the player opts in

            var result = service.ApplyUiLayoutCommand("unlock");
            Assert.True(result.Success);
            Assert.Contains("drag", result.Message);
            Assert.True(service.UiLayout.Unlocked); // saved with the layout
            Assert.True(service.UiDrag.Unlocked);

            Assert.True(service.ApplyUiLayoutCommand("lock").Success);
            Assert.False(service.UiDrag.Unlocked);
            Assert.Contains("unlock", service.ApplyUiLayoutCommand("unlock extra").Message); // usage

            service.UiLayout.SetPosition(StockUiWindowIds.Party, 10, 10);
            Assert.True(service.ApplyUiLayoutCommand("reset positions").Success);
            Assert.Empty(service.UiLayout.Windows);
        }

        [Fact]
        public void Command_EditsTheSessionLayout()
        {
            var service = CreateService();
            var layout = service.UiLayout;

            Assert.Contains("retail placement", service.ApplyUiLayoutCommand("").Message);

            Assert.True(service.ApplyUiLayoutCommand("scale 1.5").Success);
            Assert.Equal(1.5f, layout.Scale);

            // Following the display's scale (#696): auto (on every platform) by default, off on request ("on" means auto); a
            // set scale wins.
            Assert.Equal(StockUiDisplayScaling.Auto, layout.DisplayScaling);
            Assert.True(service.ApplyUiLayoutCommand("display off").Success);
            Assert.Equal(StockUiDisplayScaling.Off, layout.DisplayScaling);
            var display = service.ApplyUiLayoutCommand("display on");
            Assert.True(display.Success);
            Assert.Equal(StockUiDisplayScaling.Auto, layout.DisplayScaling);
            Assert.Contains("/uilayout scale 1 to follow the display", display.Message);
            Assert.True(service.ApplyUiLayoutCommand("display off").Success);
            Assert.True(service.ApplyUiLayoutCommand("display auto").Success);
            Assert.Equal(StockUiDisplayScaling.Auto, layout.DisplayScaling);
            Assert.False(service.ApplyUiLayoutCommand("display sideways").Success);

            Assert.True(service.ApplyUiLayoutCommand("tp on").Success);
            Assert.True(layout.ShowPartyTp);

            // Opt-in merit category totals (#491): off by default, as retail.
            Assert.False(layout.ShowMeritCategoryTotals);
            Assert.True(service.ApplyUiLayoutCommand("merits on").Success);
            Assert.True(layout.ShowMeritCategoryTotals);
            Assert.True(service.Menus.ShowMeritCategoryTotals!());
            Assert.True(service.ApplyUiLayoutCommand("merits off").Success);
            Assert.False(layout.ShowMeritCategoryTotals);

            // Name plate size: a multiple of the default, clamped; "default" restores it.
            Assert.True(service.ApplyUiLayoutCommand("names 1.25").Success);
            Assert.Equal(1.25f, layout.NamePlateScale);
            Assert.True(service.ApplyUiLayoutCommand("names 10").Success);
            Assert.Equal(StockUiLayout.MaxNamePlateScale, layout.NamePlateScale);
            Assert.True(service.ApplyUiLayoutCommand("names default").Success);
            Assert.Equal(1.0f, layout.NamePlateScale);
            Assert.False(service.ApplyUiLayoutCommand("names big").Success);

            // Opt-in party member status icons: on (left by default), a side, off.
            Assert.True(service.ApplyUiLayoutCommand("buffs on").Success);
            Assert.True(layout.ShowPartyStatusIcons);
            Assert.Equal(PartyStatusIconSide.Left, layout.PartyStatusIconSide);
            Assert.True(service.ApplyUiLayoutCommand("buffs right").Success);
            Assert.Equal(PartyStatusIconSide.Right, layout.PartyStatusIconSide);
            Assert.True(service.ApplyUiLayoutCommand("buffs off").Success);
            Assert.False(layout.ShowPartyStatusIcons);
            Assert.Equal(PartyStatusIconSide.Right, layout.PartyStatusIconSide);

            // Party, target and both alliance windows move independently.
            Assert.True(service.ApplyUiLayoutCommand("alliance2 move 300 40 topright").Success);
            Assert.False(layout.HasPositionOverride(StockUiWindowIds.Alliance1));
            Assert.True(layout.HasPositionOverride(StockUiWindowIds.Alliance2));

            Assert.True(service.ApplyUiLayoutCommand("party move 100, 50 topleft").Success);
            var party = layout.Windows[StockUiWindowIds.Party];
            Assert.Equal((100f, 50f, UiAnchor.TopLeft), (party.X!.Value, party.Y!.Value, party.Anchor!.Value));

            Assert.True(service.ApplyUiLayoutCommand("log hide").Success);
            Assert.True(layout.Windows[StockUiWindowIds.Log].Hidden);
            Assert.True(service.ApplyUiLayoutCommand("log scale 0.75").Success);
            Assert.Equal(0.75f, layout.Windows[StockUiWindowIds.Log].Scale);

            string report = service.ApplyUiLayoutCommand("").Message;
            Assert.Contains("party: at (100, 50), anchored TopLeft", report);
            Assert.Contains("log: scale x0.75, hidden", report);

            Assert.True(service.ApplyUiLayoutCommand("party reset").Success);
            Assert.False(layout.Windows.ContainsKey(StockUiWindowIds.Party));
            Assert.True(service.ApplyUiLayoutCommand("reset").Success);
            Assert.Empty(layout.Windows);
            Assert.Equal(1.0f, layout.Scale);
            Assert.False(layout.ShowPartyTp);
        }

        [Theory]
        [InlineData("chat")]
        [InlineData("log")]
        public void ChatAndLog_HideAndShowTheWholeChatWindow(string window)
        {
            // Round 2 of the 2026-11-03 test: "/uilayout chat hide" hid only the input line, the log stayed up.
            var service = CreateService();
            var layout = service.UiLayout;
            var frame = new UiMenuFrame { Width = 100, Height = 50 };
            bool Hidden(string id) => layout.Resolve(id, frame, 1280, 720).Hidden;

            Assert.True(service.ApplyUiLayoutCommand($"{window} hide").Success);
            Assert.True(Hidden(StockUiWindowIds.Log)); // what StockUiHud.DrawLogWindows reads for both windows
            Assert.True(Hidden(StockUiWindowIds.ChatInput));

            Assert.True(service.ApplyUiLayoutCommand($"{window} show").Success);
            Assert.False(Hidden(StockUiWindowIds.Log));
            Assert.False(Hidden(StockUiWindowIds.ChatInput));

            // A reset brings the pair back too, and leaves the other one where it was placed.
            service.ApplyUiLayoutCommand("chat move 40 60");
            service.ApplyUiLayoutCommand("log move 20 30");
            service.ApplyUiLayoutCommand($"{window} hide");
            Assert.True(service.ApplyUiLayoutCommand($"{window} reset").Success);
            Assert.False(Hidden(StockUiWindowIds.Log));
            Assert.False(Hidden(StockUiWindowIds.ChatInput));
            string other = window == "log" ? StockUiWindowIds.ChatInput : StockUiWindowIds.Log;
            Assert.True(layout.HasPositionOverride(other));
        }

        [Fact]
        public void HidingAnotherWindow_LeavesTheChatWindowAlone()
        {
            var service = CreateService();
            Assert.True(service.ApplyUiLayoutCommand("party hide").Success);
            Assert.False(service.UiLayout.Windows.ContainsKey(StockUiWindowIds.Log));
            Assert.False(service.UiLayout.Windows.ContainsKey(StockUiWindowIds.ChatInput));
        }

        [Theory]
        [InlineData("sideways")]
        [InlineData("party")]
        [InlineData("party move 1")]
        [InlineData("party move 1 2 middle")]
        [InlineData("party scale big")]
        public void Command_RejectsBadInput(string args)
        {
            var result = CreateService().ApplyUiLayoutCommand(args);
            Assert.False(result.Success);
            Assert.StartsWith("Usage: /uilayout", result.Message);
        }
    }
}

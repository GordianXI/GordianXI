// tests/Gordian.Engine.Tests/Ui/StockUiResizeTests.cs
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gordian.Core.Config;
using Gordian.Core.Network;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Actions;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The layout side of drag-to-resize (#621, which also covers what #617's log text size was for): saved window sizes, the
    /// <c>/uilayout reset sizes</c> command, and the windows with a size but no place of their own.
    /// </summary>
    public class StockUiResizeTests
    {
        private static readonly UiMenuFrame Party = new() { X = 384, Y = 398, Width = 112, Height = 34, Anchor = UiAnchor.BottomRight };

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

        [Fact]
        public void ResizedWindows_AreSavedWithTheLayout_AndASaveWithTheRemovedLogTextSizeStillLoads()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_ui_layout_{Guid.NewGuid():N}.json");
            try
            {
                var layout = new StockUiLayout();
                layout.ResizeTo(StockUiWindowIds.Party, Party, 1.75f, null, null, 1920, 1080);
                layout.SaveToFile(path);

                var loaded = StockUiLayout.LoadOrDefault(path);
                Assert.Equal(1.75f, loaded.WindowScale(StockUiWindowIds.Party));
                Assert.DoesNotContain("LogTextSize", File.ReadAllText(path));

                // A layout saved by the round-1 build of #617 carries "LogTextSize": it is ignored, and the rest still loads.
                string saved = File.ReadAllText(path);
                int open = saved.IndexOf('{');
                File.WriteAllText(path, saved[..(open + 1)] + "\n  \"LogTextSize\": 2," + saved[(open + 1)..]);
                Assert.Equal(1.75f, StockUiLayout.LoadOrDefault(path).WindowScale(StockUiWindowIds.Party));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Command_ResetSizes_DropsEveryWindowScale_KeepingPositions()
        {
            var service = CreateService();
            var layout = service.UiLayout;
            layout.MoveTo(StockUiWindowIds.Party, Party, 100, 50, 1920, 1080);
            layout.SetWindowScale(StockUiWindowIds.Party, 2);
            layout.SetWindowScale(StockUiWindowIds.Log, 1.5f);

            Assert.True(service.ApplyUiLayoutCommand("reset sizes").Success);
            Assert.False(layout.Windows.ContainsKey(StockUiWindowIds.Log));
            Assert.Null(layout.Windows[StockUiWindowIds.Party].Scale);
            Assert.NotNull(layout.Windows[StockUiWindowIds.Party].X);
        }

        [Fact]
        public void ResizeTo_WritesScaleAndPositionInOneChange()
        {
            var layout = new StockUiLayout();
            int changes = 0;
            layout.Changed += () => changes++;
            layout.ResizeTo(StockUiWindowIds.Party, Party, 2, 300, 200, 1920, 1080);
            Assert.Equal(1, changes);
            var placed = layout.Resolve(StockUiWindowIds.Party, Party, 1920, 1080);
            Assert.Equal(2f, placed.Scale);
            Assert.Equal(300f, placed.X, 3);
            Assert.Equal(200f, placed.Y, 3);

            // The preview resolves at a transient scale without touching the layout.
            var preview = layout.ResolveWithWindowScale(StockUiWindowIds.Party, Party, 1, 1920, 1080);
            Assert.Equal(1f, preview.Scale);
            Assert.Equal(2f, layout.WindowScale(StockUiWindowIds.Party));
        }

        [Theory]
        [InlineData(StockUiWindowIds.HelpBar)]
        [InlineData(StockUiWindowIds.ItemInfo)]
        [InlineData(StockUiWindowIds.Prompt)]
        [InlineData(StockUiWindowIds.CheckComment)]
        [InlineData(StockUiWindowIds.EventText)]
        public void Command_TheWindowsWithoutAPlaceOfTheirOwn_TakeScaleAndResetOnly(string window)
        {
            // #621 round 2: each has its own size, used wherever it shows; its place is its menu's or the screen's.
            Assert.True(StockUiWindowIds.IsScaleOnly(window));
            var service = CreateService();
            Assert.True(service.ApplyUiLayoutCommand($"{window} scale 1.5").Success);
            Assert.Equal(1.5f, service.UiLayout.WindowScale(window));
            Assert.False(service.ApplyUiLayoutCommand($"{window} move 10 20").Success);
            Assert.False(service.ApplyUiLayoutCommand($"{window} hide").Success);
            Assert.False(service.UiLayout.HasPositionOverride(window));
            Assert.True(service.ApplyUiLayoutCommand($"{window} reset").Success);
            Assert.Equal(1f, service.UiLayout.WindowScale(window));
        }

        [Fact]
        public void Command_LogWindow2_IsPlacedAndSizedOnItsOwn()
        {
            var service = CreateService();
            Assert.False(StockUiWindowIds.IsScaleOnly(StockUiWindowIds.Log2));
            Assert.True(service.ApplyUiLayoutCommand("log2 move 16 100 topleft").Success);
            Assert.True(service.ApplyUiLayoutCommand("log2 scale 1.25").Success);
            Assert.True(service.UiLayout.HasPositionOverride(StockUiWindowIds.Log2));
            Assert.False(service.UiLayout.HasPositionOverride(StockUiWindowIds.Log));
            Assert.Equal(1.25f, service.UiLayout.WindowScale(StockUiWindowIds.Log2));
            Assert.Equal(1f, service.UiLayout.WindowScale(StockUiWindowIds.Log));
            // Hidden with the chat (the log's element, #29).
            Assert.Equal(StockUiElement.Chat, StockUiVisibilityState.ElementOf(StockUiWindowIds.Log2, inParty: false));
        }
}
}

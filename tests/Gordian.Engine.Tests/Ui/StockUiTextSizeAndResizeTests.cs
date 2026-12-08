// tests/Gordian.Engine.Tests/Ui/StockUiTextSizeAndResizeTests.cs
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
    /// The opt-in log text size (#617) and the layout side of drag-to-resize (#621): the layout's fields, the
    /// <c>/uilayout font log size</c> and <c>/uilayout reset sizes</c> commands, and the item description's paging at a larger size.
    /// </summary>
    public class StockUiTextSizeAndResizeTests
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
        public void LogTextSize_DefaultsToRetail_ClampsToWholeSizes_AndResetsWithTheLayout()
        {
            var layout = new StockUiLayout();
            Assert.Equal(1, layout.LogTextSize); // legacy parity: retail size until the player opts in
            int changes = 0;
            layout.Changed += () => changes++;

            layout.SetLogTextSize(2);
            Assert.Equal(2, layout.LogTextSize);
            layout.SetLogTextSize(9);
            Assert.Equal(StockUiLayout.MaxLogTextSize, layout.LogTextSize);
            layout.SetLogTextSize(0);
            Assert.Equal(StockUiLayout.MinLogTextSize, layout.LogTextSize);
            Assert.Equal(3, changes);

            layout.SetLogTextSize(3);
            layout.ResetAll();
            Assert.Equal(1, layout.LogTextSize);
        }

        [Fact]
        public void LogTextSize_AndResizedWindows_AreSavedWithTheLayout()
        {
            string path = Path.Combine(Path.GetTempPath(), $"gordian_ui_layout_{Guid.NewGuid():N}.json");
            try
            {
                var layout = new StockUiLayout();
                layout.SetLogTextSize(2);
                layout.ResizeTo(StockUiWindowIds.Party, Party, 1.75f, null, null, 1920, 1080);
                layout.SaveToFile(path);

                var loaded = StockUiLayout.LoadOrDefault(path);
                Assert.Equal(2, loaded.LogTextSize);
                Assert.Equal(1.75f, loaded.WindowScale(StockUiWindowIds.Party));

                // A hand-edited size outside the range is clamped on load.
                File.WriteAllText(path, File.ReadAllText(path).Replace("\"LogTextSize\": 2", "\"LogTextSize\": 7"));
                Assert.Equal(StockUiLayout.MaxLogTextSize, StockUiLayout.LoadOrDefault(path).LogTextSize);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Command_FontLogSize_SetsTheSize_DefaultRestoresRetail_AndBadSizesAreRefused()
        {
            var service = CreateService();
            var layout = service.UiLayout;

            Assert.True(service.ApplyUiLayoutCommand("font log size 2").Success);
            Assert.Equal(2, layout.LogTextSize);
            Assert.Contains("log text 2x", service.ApplyUiLayoutCommand(string.Empty).Message);
            Assert.True(service.ApplyUiLayoutCommand("font log size 3x").Success);
            Assert.Equal(3, layout.LogTextSize);
            Assert.True(service.ApplyUiLayoutCommand("font log size default").Success);
            Assert.Equal(1, layout.LogTextSize);

            foreach (var bad in new[] { "font log size 4", "font log size 1.5", "font log size 0", "font log size big" })
            {
                var result = service.ApplyUiLayoutCommand(bad);
                Assert.False(result.Success);
                Assert.Equal(1, layout.LogTextSize);
            }
            Assert.StartsWith("Usage: /uilayout", service.ApplyUiLayoutCommand("font log").Message);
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

        private static ItemRecord Helm(int descriptionLines) => new()
        {
            ItemId = 23761, Name = "Nyame Helm", LogName = "Nyame helm", ItemLevel = 119, Level = 99, JobsMask = 0x7FFFFE,
            EquipSlotsMask = 1 << (int)EquipSlotId.Head, RacesMask = 0x1FE,
            Description = string.Join("\n", Enumerable.Range(1, descriptionLines).Select(i => $"Line {i}")),
        };

        [Fact]
        public void DescriptionPages_AtRetailSize_KeepRetailsBudgets()
        {
            var pages = StockUiItemDescription.Pages(Helm(12), StockUiItemDescription.DefaultMeasure, textSize: 1);
            Assert.Equal(StockUiItemDescription.FirstPageBodyLines, pages[0].Lines.Count(l => l.StartsWith("Line ")));
            Assert.Equal(2, pages.Count);
        }

        [Theory]
        [InlineData(2)]
        [InlineData(3)]
        public void DescriptionPages_AtALargerTextSize_PageSooner_SoAPageFitsTheTallestWindow(int size)
        {
            var pages = StockUiItemDescription.Pages(Helm(12), StockUiItemDescription.DefaultMeasure, textSize: size);
            int pageLines = StockUiItemDescription.PageLines(size);
            Assert.Equal(StockUiItemDescription.MaxLines / size, pageLines);
            // Every page's lines, each taking `size` rows, fit the 12 rows of the tallest frame.
            Assert.All(pages, p => Assert.True(p.LineCount <= pageLines, $"{p.LineCount} lines at size {size}"));
            // Every description line is still shown, once, in order.
            var shown = pages.SelectMany(p => p.Lines.Where(l => l.StartsWith("Line "))).ToList();
            Assert.Equal(Enumerable.Range(1, 12).Select(i => $"Line {i}"), shown);
            Assert.True(pages.Count > 2);
            Assert.All(pages.Take(pages.Count - 1), p => Assert.True(p.HasMore));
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

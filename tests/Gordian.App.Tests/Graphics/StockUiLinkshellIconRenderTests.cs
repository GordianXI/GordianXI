// tests/Gordian.App.Tests/Graphics/StockUiLinkshellIconRenderTests.cs
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Gordian.App.Graphics;
using Gordian.Core.Network.Search;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// A linkshell's Link List (#490) rendered from the retail DATs on D3D11: each member's rank icon (shell, sack, pearl, in the
    /// shell's colour since round 6) and <c>link6</c>'s large icon draw over their slots (round 5, image-78: the list had no item lookup, so every cell showed
    /// only the empty slot frame). A seeking member shows the rank icon only (#803). GORDIAN_UI_DUMP writes the frame.
    /// </summary>
    public class StockUiLinkshellIconRenderTests
    {
        [Fact]
        public async Task LinkList_DrawsEachRanksIconInTheShellsColourAndTheHeaderIcon()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;

            // Grey (colour 0) leaves the icons as they are; the shell's magenta (0x0F3A) tints them (round 6).
            var plain = await RenderLinkList(screen, 0, null);
            var tinted = await RenderLinkList(screen, 0x0F3A, "gpu_linkshell_members.png");

            static int Distance((byte R, byte G, byte B) a, (byte R, byte G, byte B) b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
            var empty = tinted.Cell(3);
            for (int i = 0; i < 3; i++)
            {
                Assert.True(Distance(plain.Cell(i), plain.Cell(3)) > 30, $"rank {i + 1}: no icon over the slot ({plain.Cell(i)} vs empty {plain.Cell(3)})");
                Assert.True(Distance(tinted.Cell(i), empty) > 30, $"rank {i + 1}: no tinted icon over the slot ({tinted.Cell(i)} vs empty {empty})");
                Assert.True(Distance(tinted.Cell(i), plain.Cell(i)) > 20, $"rank {i + 1}: not tinted ({tinted.Cell(i)} vs untinted {plain.Cell(i)})");
            }
            Assert.True(Distance(plain.Cell(0), plain.Cell(1)) > 30 && Distance(plain.Cell(1), plain.Cell(2)) > 30 && Distance(plain.Cell(0), plain.Cell(2)) > 30,
                $"the shell, sack and pearl should differ: {plain.Cell(0)} {plain.Cell(1)} {plain.Cell(2)}");
            Assert.True(Distance(tinted.Large, tinted.BesideLarge) > 30, $"no large icon in link6 ({tinted.Large} vs {tinted.BesideLarge})");
        }

        [Fact]
        public async Task LinkList_SeekingMember_ShowsOnlyTheRankIcon()
        {
            // #803: retail's Link List draws a seeking member's rank icon and no Seek Party icon (the retail client on local
            // LSB, 2026-12-05); ours drew the Seek Party icon over the rank icon.
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;

            var plain = await RenderLinkList(screen, 0x0F3A, null);
            var seeking = await RenderLinkList(screen, 0x0F3A, "gpu_linkshell_members_seeking.png", seekingRank: 2);

            int changed = 0;
            for (int y = 0; y < 16; y++)
                for (int x = 0; x < 21; x++) // the rank icon (16 px at x 3) and the Seek Party icon's place (about 11 px at x 7)
                {
                    var (a, b) = (plain.At(1, x, y), seeking.At(1, x, y));
                    if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 30) changed++;
                }
            Assert.Equal(0, changed);
        }

        [Fact]
        public void LinkshellWindow_NoItems_DrawsRetailsTwoPinkLines()
        {
            // #1148: with no linkshell items retail opens link5 under link6 with "No linkshell items equipped." beside link6's
            // empty slot and "No linkshell items in inventory." in the list, both pink.
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = new StockUiMenuController { Library = screen.Library, Social = new NoLinkshells() };
            Assert.True(menus.Open(StockUiMenuEntries.MainMenu));
            for (int i = 0; i < 20 && menus.Top!.SelectedButtonId != 9; i++) menus.Move(Gordian.Engine.Input.InputAction.MenuDown);
            menus.Activate();
            var menu = menus.Top!;
            Assert.Equal(StockUiSearch.LinkshellItemMenu, menu.Name);

            var frame = menu.Menu.Frame;
            var placement = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            byte[] rgba = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, menu, placement, 0, logFont: screen.LogFont),
                "gpu_linkshell_empty.png");
            Assert.True(screen.Library.TryGetMenu(StockUiSearch.LinkshellHeader, out var header));
            var at = StockUiWindowPlacement.Beside(placement, frame, header.Frame);

            int Pink(float left, float top, int width, int height)
            {
                int n = 0;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        var (r, g, b) = screen.Pixel(rgba, (int)left + x, (int)top + y);
                        if (r > 180 && r > g + 50 && b > g + 10) n++;
                    }
                return n;
            }
            Assert.True(Pink(at.X + 66, at.Y + 20, 150, 16) > 30, "no pink line beside link6's slot");
            Assert.True(Pink(placement.X + 35, placement.Y + 25, 150, 16) > 30, "no pink line in link5");
        }

        /// <summary>A session holding no linkshell items; the rest of the social calls are not used here.</summary>
        private sealed class NoLinkshells : IStockUiSocial
        {
            public StockUiSocialState State => default;
            public ushort CurrentZone => 230;
            public byte MainLevel => 99;
            public string CharacterName => "Gordian";
            public bool HasVisitedZone(int zone) => true;
            public IReadOnlyList<StockUiLinkshellItem> LinkshellItems() => Array.Empty<StockUiLinkshellItem>();
            public IReadOnlyList<StockUiPerson> PartyMembers(bool includeSelf) => Array.Empty<StockUiPerson>();
            public IReadOnlyList<StockUiPerson> JoinRequests() => Array.Empty<StockUiPerson>();
            public Task<StockUiPeopleResult> MemberListAsync() => throw new NotSupportedException();
            public Task<StockUiPeopleResult> SearchAsync(SearchQuery query) => throw new NotSupportedException();
            public Task<StockUiPeopleResult> LinkshellMembersAsync(int slot) => throw new NotSupportedException();
            public Task<StockUiPeopleResult> LinkshellMembersByIdAsync(uint groupId) => throw new NotSupportedException();
            public Task<string?> LinkshellAsync(StockUiLinkshellItem item, StockUiSearchAction action, int slot = 0) => throw new NotSupportedException();
            public Task<string?> RunAsync(StockUiSocialCommand command, StockUiPerson person = default, int argument = 0) => throw new NotSupportedException();
            public Task<string?> SetSearchCommentAsync(string text, uint commentType) => throw new NotSupportedException();
            public string? PickPartyMember(string title, StockUiSocialCommand command, bool includeSelf) => throw new NotSupportedException();
            public Task<string?> SearchCommentAsync(StockUiPerson person) => throw new NotSupportedException();
        }

        /// <summary><paramref name="At"/> is the pixel at (x, y) of a row's top left; <c>Cell</c> the centre of its icon cell.</summary>
        private sealed record LinkListFrame(Func<int, int, int, (byte R, byte G, byte B)> At, (byte R, byte G, byte B) Large, (byte R, byte G, byte B) BesideLarge)
        {
            public (byte R, byte G, byte B) Cell(int row) => At(row, 11, 8);
        }

        /// <summary>
        /// Opens Gemini (shell), Claude (sack) and Gordian (pearl) in a Link List of a shell of <paramref name="color"/> and renders
        /// it; the member of <paramref name="seekingRank"/>, if any, is seeking a party.
        /// </summary>
        private static async Task<LinkListFrame> RenderLinkList(StockUiOffscreen screen, ushort color, string? dumpName, byte seekingRank = 0)
        {
            var menus = new StockUiMenuController
            {
                Library = screen.Library,
                ItemLookup = id => screen.Resources.TryGetItem(id, out var record) ? record : null,
            };
            Assert.True(menus.Open(StockUiMenuEntries.MainMenu));
            var shell = new StockUiLinkshellItem("GordianXI", StockUiLinkshellKind.Linkshell, 0, 5, 0x1, 1, color);
            var members = new StockUiPeopleResult(new[]
            {
                new StockUiPerson("Gemini", LinkshellRank: 1) { IsSeeking = seekingRank == 1 },
                new StockUiPerson("Claude", LinkshellRank: 2) { IsSeeking = seekingRank == 2 },
                new StockUiPerson("Gordian", LinkshellRank: 3) { IsSeeking = seekingRank == 3 },
            });
            await menus.OpenLinkshellMembersAsync(shell, Task.FromResult(members), menus.Top!);
            var menu = menus.Top!;
            Assert.Equal(StockUiPeoplePurpose.LinkshellMembers, menu.PeoplePurpose);
            Assert.NotNull(menu.ItemLookup);

            var frame = menu.Menu.Frame;
            var placement = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var firstRow = menu.Menu.FindButton(1)!;
            float pitch = StockUiMenuWindow.RowPitch(firstRow, menu.Menu.FindButton(2));
            byte[] rgba = screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, menu, placement, 0, logFont: screen.LogFont), dumpName);

            // link6's large icon (32 px at 10, 12) and its own empty frame left of it.
            Assert.True(screen.Library.TryGetMenu(StockUiSearch.LinkshellHeader, out var header));
            var at = StockUiWindowPlacement.Beside(placement, frame, header.Frame);
            // The icon is 16 px at x 3 of the row, so x 11, y 8 is its centre; row 3 is an empty slot.
            return new LinkListFrame(
                (row, x, y) => screen.Pixel(rgba, (int)(placement.X + firstRow.X + x), (int)(placement.Y + firstRow.Y + row * pitch + y)),
                screen.Pixel(rgba, (int)(at.X + 10 + 16), (int)(at.Y + 12 + 16)),
                screen.Pixel(rgba, (int)(at.X + 4), (int)(at.Y + 12 + 16)));
        }
    }
}

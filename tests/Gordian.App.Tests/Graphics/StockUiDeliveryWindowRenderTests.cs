// tests/Gordian.App.Tests/Graphics/StockUiDeliveryWindowRenderTests.cs
using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gordian.App.Graphics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.World;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Offscreen D3D11 renders of the Delivery Box (#1153) and the job list (#1284) on the retail menu DAT. GORDIAN_UI_DUMP
    /// writes the frames, for comparing with retail's at UI scale 1.
    /// </summary>
    public class StockUiDeliveryWindowRenderTests
    {
        private static StockUiMenuController Menus(StockUiOffscreen screen, InventoryState? inventory = null) => new()
        {
            Library = screen.Library,
            Inventory = inventory,
            ItemLookup = id => screen.Resources.TryGetItem(id, out var record) ? record : null,
            MenuMessageText = id => screen.Resources.TryGetString(DMsgCategory.MenuMessages, id, out var t) ? t : null,
            MenuHelpText = id => screen.Resources.TryGetString(DMsgCategory.MenuHelp, id, out var t) ? t : null,
            MenuTitleText = id => screen.Resources.TryGetString(DMsgCategory.MenuTitles, id, out var t) ? t : null,
            InMogHouse = () => true,
        };

        private static byte[] Draw(StockUiOffscreen screen, StockUiOpenMenu menu, string dump)
        {
            var frame = menu.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            return screen.Render(r => StockUiMenuWindow.Draw(r, screen.Library, screen.Font, menu, at, 0, logFont: screen.LogFont,
                screen: new StockUiScreen(screen.Width, screen.Height, null)), dump);
        }

        private static void Answer(DeliveryBoxState state, DeliveryCommand command, DeliveryBox box, int slot = -1, DeliveryItemStat stat = DeliveryItemStat.None,
            ushort item = 0, uint count = 0, string name = "")
        {
            var p = new byte[S2C_0x04B_PbxResult.FullPayloadLength];
            p[0] = (byte)command;
            p[1] = (byte)box;
            p[2] = (byte)(sbyte)slot;
            p[8] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(12), (uint)stat);
            Encoding.ASCII.GetBytes(name, p.AsSpan(16, 16));
            BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(44), item);
            BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(52), count);
            state.Apply(new S2C_0x04B_PbxResult(p));
        }

        private static (StockUiMenuController Menus, DeliveryBoxState State) Box(StockUiOffscreen screen)
        {
            var inventory = new InventoryState();
            inventory.SetContainerSizes(ContainerId.Inventory, 80, 80);
            inventory.SetItem(ContainerId.Inventory, 0, InventoryState.GilItemId, 99976422, ItemLockFlag.Normal);
            inventory.SetItem(ContainerId.Inventory, 1, 4096, 11, ItemLockFlag.Normal);
            inventory.SetItem(ContainerId.Inventory, 2, 4096, 7, ItemLockFlag.NoSelect);
            for (byte i = 3; i < 7; i++) inventory.SetItem(ContainerId.Inventory, i, 4112, 1, ItemLockFlag.Normal);
            var state = new DeliveryBoxState();
            var menus = Menus(screen, inventory);
            menus.DeliveryBoxCommands = new DeliveryBoxCommands(new SocialPacketModule(state, new BlacklistState(), new SocialState(), inventory, (_, _) => Task.CompletedTask))
            {
                Timeout = TimeSpan.FromMilliseconds(1),
            };
            return (menus, state);
        }

        private static int Difference((byte R, byte G, byte B) a, (byte R, byte G, byte B) b) =>
            Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

        private static (byte, byte, byte) At(StockUiOffscreen screen, byte[] pixels, int x, int y)
        {
            var p = screen.Pixel(pixels, x, y);
            return ((byte)p.R, (byte)p.G, (byte)p.B);
        }

        private static bool HasYellow(StockUiOffscreen screen, byte[] pixels, int x0, int x1, int y0, int y1)
        {
            for (int y = y0; y < y1; y++)
            {
                for (int x = x0; x < x1; x++)
                {
                    var p = screen.Pixel(pixels, x, y);
                    if (p.R > 170 && p.G > 150 && p.B < 110) return true;
                }
            }
            return false;
        }

        [Fact]
        public void Receive_DrawsTheItems_TheSender_AndTheButtons()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var (menus, state) = Box(screen);
            Answer(state, DeliveryCommand.PostOpen, DeliveryBox.Incoming);
            Answer(state, DeliveryCommand.Work, DeliveryBox.Incoming, 0, DeliveryItemStat.RecvDone, InventoryState.GilItemId, 20, "AH-Jeuno");
            Answer(state, DeliveryCommand.Work, DeliveryBox.Incoming, 2, DeliveryItemStat.RecvDone, 4096, 3, "Gemini");
            Answer(state, DeliveryCommand.Work, DeliveryBox.Incoming, 3, DeliveryItemStat.RecvDone, 4112, 1, "Gemini");
            var window = menus.DeliveryWindow!;
            var grid = Draw(screen, window, "gpu_delivery_receive.png");
            // Slot 1 holds the gil, slot 2 nothing; the sender's name under them, and "20" in the gil field.
            Assert.True(Difference(At(screen, grid, 16 + 7 + 16, 48 + 22 + 16), At(screen, grid, 16 + 41 + 16, 48 + 22 + 16)) > 60, "no item in slot 1");
            Assert.True(screen.HasLightPixel(grid, 16 + 135, 16 + 156, 48 + 15), "no gil in the field");
            Assert.True(HasYellow(screen, grid, 16 + 20, 16 + 90, 144 + 32, 144 + 48), "no sender");

            menus.Activate();
            Assert.Equal(StockUiDelivery.TakeButton, window.SelectedButtonId);
            var buttons = Draw(screen, window, "gpu_delivery_receive_buttons.png");
            // Take lit, Return dim.
            Assert.True(Difference(At(screen, grid, 16 + 60 + 6, 144 + 56 + 6), At(screen, buttons, 16 + 60 + 6, 144 + 56 + 6)) > 40, "Take is not lit");
            Assert.True(Difference(At(screen, grid, 16 + 132 + 6, 144 + 56 + 6), At(screen, buttons, 16 + 132 + 6, 144 + 56 + 6)) > 40, "Return is not greyed");
        }

        [Fact]
        public void Send_DrawsTheRecipient_AndDarkensWhatWasSent()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var (menus, state) = Box(screen);
            Answer(state, DeliveryCommand.DeliOpen, DeliveryBox.Outgoing);
            Answer(state, DeliveryCommand.Work, DeliveryBox.Outgoing, 0, DeliveryItemStat.Set, 4096, 3, "Gemini");
            Answer(state, DeliveryCommand.Work, DeliveryBox.Outgoing, 1, DeliveryItemStat.SendDone, 4096, 3, "Gemini");
            var window = menus.DeliveryWindow!;
            var name = Draw(screen, window, "gpu_delivery_send_name.png");
            var set = At(screen, name, 16 + 7 + 16, 48 + 22 + 16);
            var sent = At(screen, name, 16 + 41 + 16, 48 + 22 + 16);
            Assert.True(set.Item1 + set.Item2 + set.Item3 > 1.4 * (sent.Item1 + sent.Item2 + sent.Item3), $"the sent item is not darker: {set} / {sent}");

            window.Delivery!.Recipient = "Gemini";
            window.Delivery.RecipientConfirmed = true;
            window.SelectedButtonId = 1;
            var slots = Draw(screen, window, "gpu_delivery_send_slot.png");
            Assert.True(HasYellow(screen, slots, 16 + 20, 16 + 90, 144 + 32, 144 + 48), "no recipient");
            // The name's field is blue with the cursor on it, black without.
            Assert.True(At(screen, name, 16 + 150, 144 + 38).Item3 > 50 && At(screen, slots, 16 + 150, 144 + 38).Item3 < 35, "the field's colours are wrong");
        }

        [Fact]
        public void SupportJob_IsDrawnGreyed_UntilTheCharacterMayHaveOne()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = Menus(screen);
            uint unlocked = 0x7E;
            menus.Jobs = () => new StockUiJobs(1, 0, unlocked, new byte[24]);
            menus.JobChangeRequested = (_, _) => Task.CompletedTask;
            menus.OpenMoogleMenu();
            menus.Top!.SelectedButtonId = 3;
            menus.Activate();
            var menu = menus.Top!;
            Assert.Equal(StockUiJobChange.Menu, menu.Name);
            var frame = menu.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            var row = menu.Menu.FindButton(StockUiJobChange.SupportButton)!;

            // The label's brightest pixel: white when it can be chosen, dull while greyed, under the cursor too.
            int Brightest(int selected, string dump)
            {
                menu.SelectedButtonId = selected;
                var pixels = Draw(screen, menu, dump);
                int best = 0;
                for (int y = 0; y < row.Height; y++)
                    for (int x = 0; x < row.Width; x++)
                    {
                        var (r, g, b) = At(screen, pixels, (int)at.X + row.X + x, (int)at.Y + row.Y + y);
                        best = Math.Max(best, r + g + b);
                    }
                return best;
            }
            int greyed = Brightest(StockUiJobChange.MainButton, "gpu_job_change_no_support.png");
            int greyedUnderCursor = Brightest(StockUiJobChange.SupportButton, "gpu_job_change_no_support_cursor.png");
            unlocked |= 1;
            menus.OnJobsChanged();
            int normal = Brightest(StockUiJobChange.MainButton, "gpu_job_change.png");
            int normalUnderCursor = Brightest(StockUiJobChange.SupportButton, "gpu_job_change_cursor.png");
            Assert.True(greyed < normal - 100, $"greyed {greyed}, normal {normal}");
            Assert.True(greyedUnderCursor < normalUnderCursor - 100, $"greyed {greyedUnderCursor}, normal {normalUnderCursor} under the cursor");
        }

        [Fact]
        public void JobList_DrawsLevels_AndTheLockedLabel()
        {
            using var screen = StockUiOffscreen.TryCreate();
            if (screen == null) return;
            var menus = Menus(screen);
            var levels = Enumerable.Repeat((byte)99, 24).ToArray();
            levels[1] = 20;
            levels[4] = 3;
            menus.Jobs = () => new StockUiJobs(17, 13, 0x7FFFFF & ~(1u << 8) & ~(1u << 22), levels);
            menus.JobChangeRequested = (_, _) => Task.CompletedTask;
            menus.OpenMoogleMenu();
            foreach (int button in new[] { 3, StockUiJobChange.MainButton })
            {
                menus.Top!.SelectedButtonId = button;
                menus.Activate();
            }
            var list = menus.Top!;
            Assert.True(list.IsJobList);
            var pixels = Draw(screen, list, "gpu_job_list.png");
            var frame = list.Menu.Frame;
            var at = StockUiLayout.Place(frame.Anchor, frame.X, frame.Y, frame.Width, frame.Height, 1, screen.Width, screen.Height);
            Assert.True(HasYellow(screen, pixels, (int)at.X + 106, (int)at.X + 136, (int)at.Y + 134, (int)at.Y + 150), "the main job's level is not yellow");
        }
    }
}

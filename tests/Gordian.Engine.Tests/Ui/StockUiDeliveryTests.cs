// tests/Gordian.Engine.Tests/Ui/StockUiDeliveryTests.cs
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Models;
using Gordian.Core.Resources.Ui;
using Gordian.Core.World;
using Gordian.Engine.Input;
using Gordian.Engine.Ui;
using Xunit;

namespace Gordian.Engine.Tests.Ui
{
    /// <summary>
    /// The Delivery Box (#1153) against a stand-in server that answers C2S 0x04D as LandSandBoat does and keeps the items: an
    /// item is at any time in exactly one place, and the window shows only what the server says.
    /// </summary>
    public class StockUiDeliveryTests
    {
        private const ushort FireCrystal = 4096, Potion = 4112, Naegling = 20695, Parcel = 500;
        private const uint NoDelivery = StockUiDelivery.NoDeliveryFlag, Ex = StockUiItems.ExclusiveFlag;

        private static readonly Dictionary<ushort, ItemRecord> Records = new()
        {
            [FireCrystal] = new ItemRecord { ItemId = FireCrystal, Name = "Fire Crystal", StackSize = 12 },
            [Potion] = new ItemRecord { ItemId = Potion, Name = "Potion", StackSize = 1 },
            [Naegling] = new ItemRecord { ItemId = Naegling, Name = "Naegling", StackSize = 1, Flags = NoDelivery | Ex },
            [Parcel] = new ItemRecord { ItemId = Parcel, Name = "Own Parcel", StackSize = 1, Flags = NoDelivery | StockUiItems.AltFlag },
        };

        private static UiMenuButton Button(int id, int x, int y, int up, int down, int left, int right, int help = -1) => new()
        {
            ButtonId = (short)id, X = (short)x, Y = (short)y, Width = 32, Height = 32, NavUp = (sbyte)up, NavDown = (sbyte)down, NavLeft = (sbyte)left,
            NavRight = (sbyte)right, HelpTextId = help,
        };

        private static UiMenuDefinition Grid(string name, params UiMenuButton[] extra)
        {
            var buttons = new List<UiMenuButton>();
            for (int i = 1; i <= 8; i++)
            {
                int row = (i - 1) / 4, col = (i - 1) % 4;
                buttons.Add(Button(i, 7 + 34 * col, 22 + 34 * row, row == 0 ? (extra.Length > 1 ? 11 : 9) : i - 4, row == 0 ? i + 4 : i, col == 0 ? i : i - 1,
                    col == 3 ? (extra.Length > 1 ? 9 + row : i) : i + 1));
            }
            buttons.AddRange(extra);
            return new UiMenuDefinition { Name = name, Frame = new UiMenuFrame { X = 16, Y = 48, Width = 182, Height = 94 }, Buttons = buttons };
        }

        private static UiMenuDefinition Rows(string name, int x, int y, int width, int count, int pitch = 16) => new()
        {
            Name = name,
            Frame = new UiMenuFrame { X = (short)x, Y = (short)y, Width = (short)width, Height = (short)(8 + pitch * count) },
            Buttons = Enumerable.Range(1, count).Select(i => Button(i, 5, 5 + pitch * (i - 1), i == 1 ? 1 : i - 1, i == count ? i : i + 1, i, i)).ToList(),
        };

        private static UiResourceLibrary Library() => UiResourceLibrary.FromDefinitions(new[]
        {
            Rows(StockUiMogHouse.MoogleMenu, 16, 208, 112, 7), Rows(StockUiMogHouse.AwayMoogleMenu, 16, 272, 112, 3), Rows(StockUiDelivery.Menu, 16, 256, 112, 2),
            Grid(StockUiDelivery.SendWindow, Button(9, 143, 22, 11, 10, 4, 9), Button(10, 143, 56, 9, 10, 8, 10), Button(11, 76, 7, 11, 9, 11, 11)),
            Grid(StockUiDelivery.ReceiveWindow, Button(9, 76, 7, 9, 4, 9, 9)),
            new UiMenuDefinition
            {
                Name = StockUiDelivery.SendPanel, Frame = new UiMenuFrame { Width = 182, Height = 94 },
                Buttons = new[] { Button(1, 20, 26, 1, 2, 1, 1, 485), Button(2, 96, 56, 1, 2, 2, 3, 486), Button(3, 132, 56, 1, 3, 2, 3, 487) },
            },
            new UiMenuDefinition
            {
                Name = StockUiDelivery.ReceivePanel, Frame = new UiMenuFrame { X = 16, Y = 144, Width = 182, Height = 94 },
                Buttons = new[] { Button(1, 60, 56, 1, 1, 3, 2, 381), Button(2, 96, 56, 2, 2, 1, 3, 382), Button(3, 132, 56, 3, 3, 2, 1, 383) },
            },
            Rows(StockUiItems.ListMenu, 16, 48, 182, 10, 18), Rows(StockUiShop.QuantityMenu, 16, 240, 112, 5), Rows(StockUiAuction.PriceMenu, 130, 240, 366, 5),
            Rows(StockUiMenuEntries.MessageYesNoMenu, 130, 240, 252, 2),
        });

        /// <summary>An item in the server's hands.</summary>
        private sealed record Held(ushort Item, uint Count, string Name = "", bool Sent = false, int Word = 0);

        /// <summary>LandSandBoat's delivery box (<c>dboxutils.cpp</c>), with the inventory it works on.</summary>
        private sealed class Server
        {
            public readonly Held?[] Incoming = new Held?[8], Outgoing = new Held?[8];
            public readonly Queue<Held> Waiting = new();
            public readonly Dictionary<string, List<Held>> Delivered = new(StringComparer.Ordinal) { ["Claude"] = new(), ["Altgemini"] = new() };
            public readonly List<(DeliveryCommand Command, int Slot)> Log = new();
            public readonly InventoryState Inventory;
            public readonly DeliveryBoxState State = new();
            public readonly SocialPacketModule Module;
            public DeliveryBox Open = DeliveryBox.None;
            public int FreeInventorySlots = 10;
            public int DeliveredCount;
            public readonly HashSet<string> FullBoxes = new();
            public readonly HashSet<DeliveryCommand> Silent = new();
            public Func<DeliveryCommand, Task>? Before;

            public Server(InventoryState inventory)
            {
                Inventory = inventory;
                Module = new SocialPacketModule(State, new BlacklistState(), new SocialState(), inventory, async (packet, _) =>
                {
                    byte[] copy = packet.ToArray();
                    if (Before is { } wait) await wait((DeliveryCommand)copy[4]);
                    Handle(copy);
                });
            }

            private void Handle(byte[] p)
            {
                var command = (DeliveryCommand)p[4];
                int slot = (sbyte)p[6], index = (sbyte)p[7], count = BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(8, 4));
                string name = Encoding.ASCII.GetString(p, 16, 16).TrimEnd('\0');
                Log.Add((command, slot));
                if (Silent.Contains(command)) return;
                var box = Open == DeliveryBox.Incoming ? Incoming : Outgoing;
                switch (command)
                {
                    case DeliveryCommand.PostOpen: Open = DeliveryBox.Incoming; Short(command, 1); break;
                    case DeliveryCommand.DeliOpen: Open = DeliveryBox.Outgoing; Short(command, 1); break;
                    case DeliveryCommand.PostalClose: Open = DeliveryBox.None; Short(command, 1); break;
                    case DeliveryCommand.Work when Open != DeliveryBox.None:
                        Assert.Equal(-1, slot);
                        for (int i = 0; i < 8; i++) Full(command, i, box[i], 1);
                        break;
                    case DeliveryCommand.Check when Open != DeliveryBox.None:
                        Short(command, 2);
                        Short(command, 1, p2: Open == DeliveryBox.Incoming ? Math.Min(Waiting.Count, Incoming.Count(s => s == null)) : -1,
                            p3: Open == DeliveryBox.Outgoing ? DeliveredCount : -1);
                        break;
                    case DeliveryCommand.Recv:
                        Assert.Null(Incoming[slot]);
                        Incoming[slot] = Waiting.Dequeue();
                        Full(command, slot, null, 2, stat: DeliveryItemStat.RecvInc);
                        Full(command, slot, Incoming[slot], 1);
                        break;
                    case DeliveryCommand.Confirm:
                        int gone = Array.FindIndex(Outgoing, o => o is { Sent: true });
                        DeliveredCount--;
                        Full(command, gone, Outgoing[gone], 1, boxNo: -1);
                        Outgoing[gone] = null;
                        break;
                    case DeliveryCommand.Accept: Full(command, slot, box[slot], 1); break;
                    case DeliveryCommand.Get:
                    {
                        var held = box[slot]!;
                        if (held.Sent) { Full(command, slot, held, 0xBA); break; }
                        if (held.Item != InventoryState.GilItemId && FreeInventorySlots == 0) { Full(command, slot, held, 0xB9); break; }
                        box[slot] = null;
                        Give(held);
                        Full(command, slot, held, 1, stat: DeliveryItemStat.None);
                        break;
                    }
                    case DeliveryCommand.Clear:
                    {
                        var held = box[slot]!;
                        box[slot] = null;
                        Full(command, slot, held, 1, stat: DeliveryItemStat.None);
                        break;
                    }
                    case DeliveryCommand.Reject:
                    {
                        var held = box[slot]!;
                        box[slot] = null;
                        if (!Delivered.TryGetValue(held.Name, out var back)) Delivered[held.Name] = back = new();
                        back.Add(held);
                        Full(command, slot, held, 2);
                        Full(command, slot, held, 1, stat: DeliveryItemStat.None);
                        break;
                    }
                    case DeliveryCommand.Set:
                    {
                        Assert.True(Inventory.TryGetItem(ContainerId.Inventory, (byte)index, out var item));
                        Assert.True(item.Count >= count && count > 0);
                        Assert.Null(Outgoing[slot]);
                        Assert.True(Delivered.ContainsKey(name), "only a name the server knows may be used");
                        Outgoing[slot] = new Held(item.ItemId, (uint)count, name);
                        uint left = item.Count - (uint)count;
                        Inventory.SetItem(ContainerId.Inventory, (byte)index, left == 0 ? (ushort)0 : item.ItemId, left, ItemLockFlag.Normal);
                        Full(command, slot, Outgoing[slot], 1, stat: DeliveryItemStat.Set);
                        break;
                    }
                    case DeliveryCommand.Send:
                    {
                        var held = Outgoing[slot]!;
                        bool full = FullBoxes.Contains(held.Name);
                        if (!full)
                        {
                            Outgoing[slot] = held with { Sent = true };
                            Delivered[held.Name].Add(held);
                        }
                        Full(command, slot, Outgoing[slot], 2);
                        Full(command, slot, Outgoing[slot], full ? (byte)0xFE : (byte)1);
                        break;
                    }
                    case DeliveryCommand.Query:
                        bool known = Delivered.ContainsKey(name);
                        Short(command, 2);
                        Short(command, known ? (byte)1 : (byte)0xFB, p1: known && name == "Altgemini" ? 1 : 0);
                        break;
                }
            }

            private void Give(Held held)
            {
                if (held.Item == InventoryState.GilItemId)
                {
                    Inventory.TryGetItem(ContainerId.Inventory, 0, out var gil);
                    Inventory.SetItem(ContainerId.Inventory, 0, InventoryState.GilItemId, (gil?.Count ?? 0) + held.Count, ItemLockFlag.Normal);
                    return;
                }
                for (byte i = 1; i < 80; i++)
                {
                    if (Inventory.TryGetItem(ContainerId.Inventory, i, out var at) && at.ItemId != 0) continue;
                    Inventory.SetItem(ContainerId.Inventory, i, held.Item, held.Count, ItemLockFlag.Normal);
                    FreeInventorySlots--;
                    return;
                }
            }

            private void Short(DeliveryCommand command, byte result, int p1 = -1, int p2 = -1, int p3 = -1)
            {
                var payload = new byte[S2C_0x04B_PbxResult.ShortPayloadLength];
                Head(payload, command, (int)Open, -1, result, p1, p2, p3);
                State.Apply(new S2C_0x04B_PbxResult(payload));
            }

            private void Full(DeliveryCommand command, int slot, Held? held, byte result, DeliveryItemStat? stat = null, int? boxNo = null)
            {
                var payload = new byte[S2C_0x04B_PbxResult.FullPayloadLength];
                Head(payload, command, boxNo ?? (int)Open, slot, result, 1, -1, -1);
                var state = stat ?? (held == null ? DeliveryItemStat.None : Open == DeliveryBox.Incoming ? DeliveryItemStat.RecvDone
                    : held.Sent ? DeliveryItemStat.SendDone : DeliveryItemStat.CancelDone);
                BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), (uint)state);
                if (held != null)
                {
                    if (state != DeliveryItemStat.None) Encoding.ASCII.GetBytes(held.Name, payload.AsSpan(16, 16));
                    BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(40), held.Word);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(44), held.Item);
                    BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(52), held.Count);
                }
                State.Apply(new S2C_0x04B_PbxResult(payload));
            }

            private static void Head(byte[] payload, DeliveryCommand command, int box, int slot, byte result, int p1, int p2, int p3)
            {
                payload[0] = (byte)command;
                payload[1] = (byte)(sbyte)box;
                payload[2] = (byte)(sbyte)slot;
                payload[3] = 0xFF;
                payload[8] = result;
                payload[9] = (byte)(sbyte)p1;
                payload[10] = (byte)(sbyte)p2;
                payload[11] = (byte)(sbyte)p3;
            }

            /// <summary>Sends DeliOpen unasked, as <c>player:openSendBox()</c> does at a delivery NPC.</summary>
            public void OpenSendBox()
            {
                Open = DeliveryBox.Outgoing;
                Short(DeliveryCommand.DeliOpen, 1);
            }

            /// <summary>Every place an item can be, added up.</summary>
            public long Total(ushort item) =>
                Inventory.SnapshotItems(ContainerId.Inventory).Where(i => i.ItemId == item).Sum(i => (long)i.Count)
                + Incoming.Concat(Waiting).Where(h => h?.Item == item).Sum(h => (long)h!.Count)
                + Outgoing.Where(h => h is { Sent: false } && h.Item == item).Sum(h => (long)h!.Count)
                + Delivered.Values.SelectMany(d => d).Where(h => h.Item == item).Sum(h => (long)h.Count);
        }

        private sealed class Harness
        {
            public readonly InventoryState Inventory = new();
            public readonly Server Server;
            public readonly StockUiMenuController Menus;
            public readonly List<string> Lines = new(), Errors = new(), Notices = new();
            public bool InHouse = true;

            public Harness()
            {
                Inventory.SetItem(ContainerId.Inventory, 0, InventoryState.GilItemId, 1000, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 1, FireCrystal, 12, ItemLockFlag.Normal);
                Inventory.SetItem(ContainerId.Inventory, 2, Potion, 1, ItemLockFlag.Normal);
                Server = new Server(Inventory);
                Menus = new StockUiMenuController
                {
                    Library = Library(),
                    Inventory = Inventory,
                    ItemLookup = id => Records.TryGetValue(id, out var r) ? r : null,
                    InMogHouse = () => InHouse,
                };
                Menus.DeliveryLine = (message, n) => Lines.Add(StockUiDelivery.Fallback(message, n,
                    Records.TryGetValue((ushort)(message is StockUiDelivery.SaleOne or StockUiDelivery.SaleMany ? n[2] : n[1]), out var r) ? r.Name.ToLowerInvariant() : "gil"));
                Menus.ErrorPosted += Errors.Add;
                Menus.NoticePosted += Notices.Add;
                Menus.DeliveryBoxCommands = new DeliveryBoxCommands(Server.Module) { Timeout = TimeSpan.FromMilliseconds(200) };
            }

            public StockUiOpenMenu Window => Menus.DeliveryWindow!;
            public StockUiDeliveryView View => Window.Delivery!;

            public async Task Settle()
            {
                Task before;
                do
                {
                    before = Menus.DeliveryWork;
                    await before.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                } while (!ReferenceEquals(before, Menus.DeliveryWork));
            }

            public async Task Open(int which)
            {
                Assert.True(Menus.OpenMoogleMenu());
                await Press(2); // Delivery Box
                Assert.Equal(StockUiDelivery.Menu, Menus.Top!.Name);
                await Press(which);
            }

            public async Task Press(int button)
            {
                Menus.Top!.SelectedButtonId = button;
                Menus.Activate();
                await Settle();
            }

            public async Task Cancel()
            {
                Menus.CloseTop();
                await Settle();
            }

            public async Task Recipient(string name)
            {
                await Press(StockUiDelivery.NameButton);
                Assert.True(Menus.MacroField.IsOpen);
                while (Menus.MacroField.Text.Length > 0) Menus.MacroField.HandleKey(GordianKey.Backspace, InputModifiers.None);
                Menus.MacroField.InsertText(name);
                Menus.MacroField.Confirm();
                await Press(StockUiDelivery.NameOkButton);
            }

            /// <summary>Confirm on a slot, the item's row, and a count for a stack.</summary>
            public async Task Place(int slot, ushort item, uint count = 1)
            {
                await Press(slot + 1);
                var list = Menus.Top!;
                int row = list.ItemRows.ToList().FindIndex(r => r.ItemId == item);
                await Press(row + 1);
                if (Menus.Top!.IsQuantity)
                {
                    while (Menus.Top.Quantity < count) Menus.Move(InputAction.MenuUp);
                    Menus.Activate();
                    await Settle();
                }
            }

            /// <summary>Drop's or Return's question; its answer runs on another thread, so Yes waits for the step it starts (#1398).</summary>
            public async Task Answer(bool yes)
            {
                Assert.True(Menus.Top!.IsPrompt);
                Assert.Equal(2, Menus.Top.SelectedButtonId); // No
                var before = Menus.DeliveryWork;
                Menus.Top.SelectedButtonId = yes ? 1 : 2;
                Menus.Activate();
                var waited = Stopwatch.StartNew();
                while (yes && ReferenceEquals(before, Menus.DeliveryWork))
                {
                    Assert.True(waited.Elapsed < TimeSpan.FromSeconds(10), "Yes started no delivery step.");
                    await Task.Delay(5, TestContext.Current.CancellationToken);
                }
                await Settle();
            }
        }

        private static DeliveryCommand[] Commands(Server server) => server.Log.Select(l => l.Command).ToArray();

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Receive_OpensFromBothMoogles_AndBringsInWhatIsWaiting(bool inHouse)
        {
            var h = new Harness { InHouse = inHouse };
            h.Server.Incoming[0] = new Held(Potion, 1, "Claude");
            h.Server.Waiting.Enqueue(new Held(FireCrystal, 3, "Gemini"));
            h.Server.Waiting.Enqueue(new Held(InventoryState.GilItemId, 2, "Gemini"));
            await h.Open(StockUiDelivery.ReceiveButton);

            // Retail's order: open, every slot, the count, then one Recv a free slot.
            Assert.Equal(new[] { (DeliveryCommand.PostOpen, -1), (DeliveryCommand.Work, -1), (DeliveryCommand.Check, -1), (DeliveryCommand.Recv, 1), (DeliveryCommand.Recv, 2) }, h.Server.Log);
            Assert.Equal(new ushort[] { Potion, FireCrystal, InventoryState.GilItemId, 0 }, h.View.Slots.Take(4).Select(s => s?.ItemId ?? 0));
            Assert.Equal(2u, h.View.Gil);
            Assert.Equal(1, h.Window.SelectedButtonId);
            Assert.Equal(Potion, h.Window.DescribedItem);
            Assert.Equal((StockUiDelivery.ReceiveTitle, StockUiDelivery.ReceiveHelp), (h.Window.ItemHelpBar!.Value.Title, h.Window.ItemHelpBar.Value.HelpTextId));

            await h.Cancel();
            Assert.Null(h.Menus.DeliveryWindow);
            Assert.Equal(StockUiDelivery.Menu, h.Menus.Top!.Name); // back on Receive / Send
            Assert.Equal(DeliveryBox.None, h.Server.Open);
        }

        [Fact]
        public async Task Receive_Take_MovesTheItemToTheInventory()
        {
            var h = new Harness();
            h.Server.Waiting.Enqueue(new Held(FireCrystal, 3, "Claude"));
            long before = h.Server.Total(FireCrystal);
            await h.Open(StockUiDelivery.ReceiveButton);
            await h.Press(1);
            Assert.Equal(StockUiDelivery.TakeButton, h.Window.SelectedButtonId);
            Assert.Equal(381, h.Window.ItemHelpBar!.Value.HelpTextId);
            h.Server.Log.Clear();
            await h.Press(StockUiDelivery.TakeButton);

            Assert.Equal(new[] { DeliveryCommand.Accept, DeliveryCommand.Get }, Commands(h.Server));
            Assert.Null(h.View.Slots[0]);
            Assert.Equal(1, h.Window.SelectedButtonId);
            Assert.Equal(before, h.Server.Total(FireCrystal));
            Assert.Equal("You take the 3 fire crystal out of delivery slot 1.", Assert.Single(h.Lines));
        }

        [Fact]
        public async Task Receive_FullInventory_KeepsTheItemInTheBox()
        {
            var h = new Harness();
            h.Server.FreeInventorySlots = 0;
            h.Server.Incoming[0] = new Held(Potion, 1, "Claude");
            h.Server.Incoming[1] = new Held(InventoryState.GilItemId, 50, "Claude");
            await h.Open(StockUiDelivery.ReceiveButton);
            await h.Press(1);
            await h.Press(StockUiDelivery.TakeButton);

            Assert.Equal("Your inventory is full.", Assert.Single(h.Errors));
            Assert.Equal(Potion, h.View.Slots[0]!.ItemId);
            Assert.Equal(2, h.Server.Total(Potion));
            Assert.Empty(h.Lines);

            Assert.Equal((DeliveryCommand.Work, 1), (h.Server.Log[^1].Command, h.Window.SelectedButtonId)); // back on the slot, as retail

            // Gil needs no slot.
            await h.Press(2);
            await h.Press(StockUiDelivery.TakeButton);
            Assert.Null(h.View.Slots[1]);
            Assert.Equal("You take the 50 gil out of delivery slot 2.", Assert.Single(h.Lines));
        }

        [Fact]
        public async Task Receive_DropAndReturn_AskFirst_WithNoChosen()
        {
            var h = new Harness();
            h.Server.Incoming[0] = new Held(Potion, 1, "Claude");
            h.Server.Incoming[1] = new Held(FireCrystal, 3, "Claude");
            await h.Open(StockUiDelivery.ReceiveButton);
            await h.Press(1);
            h.Server.Log.Clear();
            await h.Press(StockUiDelivery.DropButton);
            Assert.Equal("Dispose of this item?", h.Menus.Top!.Message);
            Assert.Equal(new StockUiItemHelpBar(string.Empty, null, null, -1), h.Window.ItemHelpBar);
            await h.Answer(yes: false);
            Assert.Empty(h.Server.Log);
            Assert.NotNull(h.View.Slots[0]);

            await h.Press(StockUiDelivery.DropButton);
            await h.Answer(yes: true);
            Assert.Equal(new[] { DeliveryCommand.Accept, DeliveryCommand.Clear }, Commands(h.Server));
            Assert.Null(h.View.Slots[0]);

            await h.Press(2);
            await h.Press(StockUiDelivery.ReturnButton);
            Assert.Equal("Return this item to sender?", h.Menus.Top!.Message);
            await h.Answer(yes: true);
            Assert.Null(h.View.Slots[1]);
            Assert.Equal(FireCrystal, Assert.Single(h.Server.Delivered["Claude"]).Item);
            Assert.Equal(new[] { "You dispose of the potion in delivery slot 1.", "You return the 3 fire crystal in delivery slot 2 to their sender." }, h.Lines);
        }

        [Fact]
        public async Task Receive_AuctionGil_SaysWhatWasSold_AndCannotGoBack()
        {
            var h = new Harness();
            h.Server.Incoming[0] = new Held(Potion, 1, "Claude");
            h.Server.Incoming[1] = new Held(InventoryState.GilItemId, 100, "AH-Jeuno", Word: FireCrystal);
            h.Server.Incoming[2] = new Held(InventoryState.GilItemId, 900, "AH-Jeuno", Word: FireCrystal | (12 << 16));
            await h.Open(StockUiDelivery.ReceiveButton);
            Assert.Empty(h.Lines);
            h.Menus.Move(InputAction.MenuRight);
            h.Menus.Move(InputAction.MenuRight);
            Assert.Equal(new[]
            {
                "Slot 2: The money the buyer paid for the fire crystal you put on auction, 100 gil.",
                "Slot 3: The money the buyer paid for the 12 fire crystal you put on auction, 900 gil.",
            }, h.Lines);

            Assert.False(h.Window.IsGreyed(StockUiDelivery.ReturnButton)); // greyed only once the cursor is on the buttons
            await h.Press(3);
            Assert.True(h.Window.IsGreyed(StockUiDelivery.ReturnButton));
            await h.Press(StockUiDelivery.ReturnButton);
            Assert.False(h.Menus.Top!.IsPrompt);
            Assert.NotNull(h.View.Slots[2]);
        }

        [Fact]
        public async Task Receive_EmptySlot_DoesNothing()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.ReceiveButton);
            h.Server.Log.Clear();
            await h.Press(4);
            Assert.Equal(4, h.Window.SelectedButtonId);
            Assert.Empty(h.Server.Log);
        }

        [Fact]
        public async Task Send_SetsSendsAndReturnsToTheName()
        {
            var h = new Harness();
            long crystals = h.Server.Total(FireCrystal);
            await h.Open(StockUiDelivery.SendButton);
            Assert.Equal(new[] { DeliveryCommand.DeliOpen, DeliveryCommand.Work, DeliveryCommand.Check, DeliveryCommand.Work }, Commands(h.Server));
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);
            Assert.Equal(new StockUiItemHelpBar(StockUiDelivery.SendTitle, null, null, StockUiDelivery.SendHelp), h.Window.ItemHelpBar);

            await h.Recipient("claude"); // the packet upper-cases the first letter
            Assert.True(h.View.RecipientConfirmed);
            Assert.Equal(1, h.Window.SelectedButtonId);

            await h.Place(0, FireCrystal, 3);
            Assert.Equal((FireCrystal, 3u, DeliveryItemStat.Set), (h.View.Slots[0]!.ItemId, h.View.Slots[0]!.Quantity, h.View.Slots[0]!.Stat));
            Assert.Equal("Recipient (preparing)", StockUiDelivery.RecipientLabel(h.Window.DescribedDelivery).Fallback);
            Assert.Equal(9u, h.Window.CompanionRows.Single(r => r.ItemId == FireCrystal).Count);
            await h.Place(1, Potion);
            Assert.DoesNotContain(h.Window.CompanionRows, r => r.ItemId == Potion);

            h.Server.Log.Clear();
            await h.Press(StockUiDelivery.OkButton);
            Assert.Equal(new[] { (DeliveryCommand.Send, 0), (DeliveryCommand.Send, 1), (DeliveryCommand.Work, -1) }, h.Server.Log);
            Assert.All(h.View.Slots.Take(2), s => Assert.Equal(DeliveryItemStat.SendDone, s!.Stat));
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);
            Assert.False(h.View.RecipientConfirmed);
            Assert.Equal("claude", h.View.Recipient);
            Assert.Equal(crystals, h.Server.Total(FireCrystal));
            Assert.Equal(1, h.Server.Total(Potion));
        }

        [Fact]
        public async Task Send_Gil_GoesToTheFirstFreeSlot()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            await h.Place(0, Potion);
            await h.Press(StockUiDelivery.GilButton);
            Assert.Equal(StockUiAuctionPriceFor.DeliveryGil, h.Menus.Top!.PriceFor);
            Assert.Equal(2, h.View.GridSelection);
            Assert.Equal(StockUiAuction.PriceTitle, h.Window.ItemHelpBar!.Value.Title);
            h.Menus.MacroField.InsertText("250");
            h.Menus.MacroField.Commit();
            await h.Settle();

            Assert.Equal((InventoryState.GilItemId, 250u), (h.View.Slots[1]!.ItemId, h.View.Slots[1]!.Quantity));
            Assert.Equal(750u, h.Inventory.Gil);
            Assert.Equal(250u, h.View.Gil);
        }

        [Fact]
        public async Task Send_UnknownName_StaysOnTheName_AndNothingCanBeSet()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Nobody");
            Assert.False(h.View.RecipientConfirmed);
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);
            Assert.Equal(DeliveryCommand.Work, h.Server.Log[^1].Command);
            Assert.Empty(h.Errors); // retail prints nothing
            Assert.Empty(h.Notices);

            await h.Press(StockUiDelivery.NameButton);
            h.Menus.MacroField.Confirm();
            h.Server.Log.Clear();
            Assert.All(h.View.Slots, s => Assert.Null(s));
        }

        [Fact]
        public async Task Send_OkWithNothingSet_OnlyGoesBackToTheName()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            h.Server.Log.Clear();
            await h.Press(StockUiDelivery.OkButton);
            Assert.Equal(new[] { DeliveryCommand.Work }, Commands(h.Server));
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);
        }

        [Fact]
        public async Task Send_TheItemList_OpensWhereItWasLeft()
        {
            var h = new Harness();
            for (byte i = 3; i < 6; i++) h.Inventory.SetItem(ContainerId.Inventory, i, Potion, 1, ItemLockFlag.Normal);
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            await h.Press(1);
            await h.Press(4); // the fourth row
            await h.Press(2);
            Assert.True(h.Menus.Top!.IsItemList);
            Assert.Equal(4, h.Menus.Top.SelectedButtonId);
        }

        [Fact]
        public async Task Resting_OpensNothing()
        {
            var h = new Harness();
            h.Menus.Resting = () => true;
            await h.Open(StockUiDelivery.SendButton);
            Assert.Null(h.Menus.DeliveryWindow);
            Assert.Empty(h.Server.Log);
            Assert.Equal(StockUiDelivery.RestingText, Assert.Single(h.Errors));
        }

        [Fact]
        public async Task Send_EmptyName_AsksNothing()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            h.Server.Log.Clear();
            await h.Press(StockUiDelivery.NameOkButton);
            Assert.Empty(h.Server.Log);
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);
        }

        [Fact]
        public async Task Send_CancelKey_TakesUnsentItemsBack_ThenCloses()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            await h.Place(0, FireCrystal, 5);
            h.Server.Log.Clear();
            await h.Cancel();
            Assert.Equal(new[] { DeliveryCommand.Get, DeliveryCommand.Work }, Commands(h.Server));
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);
            Assert.Null(h.View.Slots[0]);
            Assert.Equal(12, h.Inventory.SnapshotItems(ContainerId.Inventory).Where(i => i.ItemId == FireCrystal).Sum(i => i.Count));

            await h.Cancel();
            Assert.Null(h.Menus.DeliveryWindow);
            Assert.Equal(DeliveryCommand.PostalClose, h.Server.Log[^1].Command);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Send_AnyClose_LeavesNothingUnsentInTheBox(bool closeAll)
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            await h.Place(0, FireCrystal, 5);
            await h.Place(1, Potion);
            if (closeAll)
            {
                h.Menus.CloseAll();
                await h.Settle();
            }
            else await h.Press(StockUiDelivery.CancelButton);
            Assert.Null(h.Menus.DeliveryWindow);
            Assert.All(h.Server.Outgoing, Assert.Null);
            Assert.Equal((12L, 1L), (h.Server.Total(FireCrystal), h.Server.Total(Potion)));
            Assert.Equal(DeliveryBox.None, h.Server.Open);
            Assert.Single(h.Server.Log, l => l.Command == DeliveryCommand.PostalClose);
        }

        [Fact]
        public async Task Send_CancelButton_WithAFullInventory_KeepsTheWindowAndTheItem()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            await h.Place(0, Potion);
            h.Server.FreeInventorySlots = 0;
            await h.Press(StockUiDelivery.CancelButton);
            Assert.NotNull(h.Menus.DeliveryWindow);
            Assert.Equal(Potion, h.View.Slots[0]!.ItemId);
            Assert.Equal("Your inventory is full.", Assert.Single(h.Errors));
        }

        [Fact]
        public async Task Send_RecipientsBoxFull_PrintsItAndKeepsTheItem()
        {
            var h = new Harness();
            h.Server.FullBoxes.Add("Claude");
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            await h.Place(0, Potion);
            await h.Press(StockUiDelivery.OkButton);
            Assert.Equal("Recipient's delivery box is full.", Assert.Single(h.Errors));
            Assert.Equal("Recipient (canceled)", StockUiDelivery.RecipientLabel(h.View.Slots[0]).Fallback);
            Assert.Equal(1, h.Server.Total(Potion));

            // It can still be taken back.
            await h.Recipient("Claude");
            await h.Press(1);
            Assert.Null(h.View.Slots[0]);
            Assert.Contains(h.Window.CompanionRows, r => r.ItemId == Potion);
        }

        [Fact]
        public async Task Send_ItemAlreadySent_IsRefusedAsRetail()
        {
            var h = new Harness();
            h.Server.Outgoing[0] = new Held(Potion, 1, "Claude", Sent: true);
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            Assert.Equal("Recipient (sent)", StockUiDelivery.RecipientLabel(h.Window.DescribedDelivery).Fallback);
            await h.Press(1);
            Assert.Equal("You can only hold one item of that type.", Assert.Single(h.Errors));
            Assert.NotNull(h.View.Slots[0]);
        }

        [Fact]
        public async Task Send_ClearsWhatWasDelivered_AsItOpens()
        {
            var h = new Harness();
            h.Server.Outgoing[0] = new Held(Potion, 1, "Claude", Sent: true);
            h.Server.Outgoing[1] = new Held(FireCrystal, 3, "Claude", Sent: true);
            h.Server.DeliveredCount = 1;
            await h.Open(StockUiDelivery.SendButton);
            Assert.Equal(new[] { DeliveryCommand.DeliOpen, DeliveryCommand.Work, DeliveryCommand.Check, DeliveryCommand.Confirm, DeliveryCommand.Work }, Commands(h.Server));
            Assert.Null(h.View.Slots[0]);
            Assert.Equal(FireCrystal, h.View.Slots[1]!.ItemId);
        }

        [Fact]
        public async Task Send_GreysWhatCannotBeDelivered()
        {
            var h = new Harness();
            h.Inventory.SetItem(ContainerId.Inventory, 3, Naegling, 1, ItemLockFlag.Normal);
            h.Inventory.SetItem(ContainerId.Inventory, 4, Parcel, 1, ItemLockFlag.Normal);
            h.Inventory.SetItem(ContainerId.Inventory, 5, FireCrystal, 7, ItemLockFlag.NoSelect);
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            bool Greyed(byte slot) => h.Window.CompanionRows.Single(r => r.Slot == slot).Greyed;
            Assert.Equal(new[] { false, false, true, true, true }, new byte[] { 1, 2, 3, 4, 5 }.Select(Greyed));

            h.Server.Log.Clear();
            await h.Place(0, Naegling);
            Assert.Empty(h.Server.Log);
            Assert.Equal("Naegling cannot be delivered.", Assert.Single(h.Notices));
            await h.Cancel(); // the list

            // An item that may go to the same account goes to another character on it.
            await h.Cancel();
            await h.Recipient("Altgemini");
            Assert.Equal(new[] { true, false }, new byte[] { 3, 4 }.Select(Greyed));
        }

        [Fact]
        public async Task Npc_OpensSend_WithNoMenuUnderIt()
        {
            var h = new Harness();
            h.Server.OpenSendBox();
            await h.Settle();
            Assert.Same(h.Window, Assert.Single(h.Menus.OpenMenus));
            Assert.True(h.View.IsSend);
            Assert.Equal(new[] { DeliveryCommand.Work, DeliveryCommand.Check, DeliveryCommand.Work }, Commands(h.Server));
            await h.Press(StockUiDelivery.ExitButton);
            Assert.Empty(h.Menus.OpenMenus);
            Assert.Equal(DeliveryBox.None, h.Server.Open);
        }

        [Fact]
        public async Task ASecondConfirm_WhileTheServerIsAnswering_IsDropped()
        {
            var h = new Harness();
            h.Server.Incoming[0] = new Held(Potion, 1, "Claude");
            await h.Open(StockUiDelivery.ReceiveButton);
            await h.Press(1);
            var gate = new TaskCompletionSource();
            h.Server.Before = command => command == DeliveryCommand.Get ? gate.Task : Task.CompletedTask;
            h.Server.Log.Clear();
            h.Menus.Activate();
            h.Menus.Activate();
            h.Menus.Activate();
            gate.SetResult();
            await h.Settle();
            Assert.Equal(new[] { DeliveryCommand.Accept, DeliveryCommand.Get }, Commands(h.Server));
        }

        [Fact]
        public async Task ASetTheServerNeverAnswers_LeavesTheItemWhereItWas()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            await h.Recipient("Claude");
            h.Server.Silent.Add(DeliveryCommand.Set);
            await h.Place(0, Potion);
            Assert.Null(h.View.Slots[0]);
            Assert.Contains(h.Window.CompanionRows, r => r.ItemId == Potion);
            Assert.Equal("Delivery orders are currently backlogged.", Assert.Single(h.Errors));
            Assert.Equal(DeliveryCommand.Work, h.Server.Log[^1].Command);

            // And the window still works.
            h.Server.Silent.Clear();
            await h.Place(0, Potion);
            Assert.Equal(Potion, h.View.Slots[0]!.ItemId);
        }

        /// <summary>The middle of a button of the window, drawn at its layout place at scale 1.</summary>
        private static (float X, float Y) Middle(Harness h, int button)
        {
            var b = h.Window.Menu.FindButton(button)!;
            return (h.Window.Menu.Frame.X + b.X + b.Width / 2f, h.Window.Menu.Frame.Y + b.Y + b.Height / 2f);
        }

        [Fact]
        public async Task ThePointer_OnItsWayToTheButtons_KeepsTheChosenSlot()
        {
            var h = new Harness();
            h.Server.Incoming[0] = new Held(Potion, 1, "Claude");
            h.Server.Incoming[5] = new Held(FireCrystal, 3, "Claude");
            await h.Open(StockUiDelivery.ReceiveButton);
            h.Menus.SetScreenPlacements(new[] { new StockUiMenuPlacement(h.Window, 16, 48, 1) });
            void Move(int button) { var (x, y) = Middle(h, button); h.Menus.OnMouseMove(x, y); }
            async Task Click(int button)
            {
                var (x, y) = Middle(h, button);
                h.Menus.OnMouseDown(MouseButton.Left, x, y);
                h.Menus.OnMouseUp(MouseButton.Left, x, y);
                await h.Settle();
            }

            Move(StockUiDelivery.DropButton); // nothing chosen yet: the buttons do not take the cursor
            Assert.Equal(1, h.Window.SelectedButtonId);
            await Click(1);
            Assert.Equal(StockUiDelivery.TakeButton, h.Window.SelectedButtonId);
            Move(6);
            Assert.Equal((StockUiDelivery.TakeButton, 1), (h.Window.SelectedButtonId, h.View.GridSelection));
            Move(StockUiDelivery.TakeButton);
            await Click(StockUiDelivery.TakeButton);
            Assert.Null(h.View.Slots[0]);
            Assert.NotNull(h.View.Slots[5]);

            // A click on another slot chooses that one.
            await Click(6);
            Assert.Equal((StockUiDelivery.TakeButton, 6), (h.Window.SelectedButtonId, h.View.GridSelection));
        }

        [Fact]
        public async Task ThePointer_CannotReachSendsSlots_BeforeTheRecipientIsKnown()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.SendButton);
            h.Menus.SetScreenPlacements(new[] { new StockUiMenuPlacement(h.Window, 16, 48, 1) });
            var (x, y) = Middle(h, 1);
            h.Menus.OnMouseMove(x, y);
            h.Menus.OnMouseDown(MouseButton.Left, x, y);
            await h.Settle();
            Assert.Same(h.Window, h.Menus.Top);
            Assert.Equal(StockUiDelivery.NameButton, h.Window.SelectedButtonId);

            // OK with the name still being typed takes what was typed.
            await h.Press(StockUiDelivery.NameButton);
            h.Menus.MacroField.InsertText("Claude");
            await h.Press(StockUiDelivery.NameOkButton);
            Assert.False(h.Menus.MacroField.IsOpen);
            Assert.True(h.View.RecipientConfirmed);
        }

        [Fact]
        public async Task AZoneChange_ClosesTheWindow_WithNoPacket()
        {
            var h = new Harness();
            await h.Open(StockUiDelivery.ReceiveButton);
            h.Server.Log.Clear();
            h.Menus.OnDeliveryZoneChanged();
            await h.Settle();
            Assert.Null(h.Menus.DeliveryWindow);
            Assert.Empty(h.Server.Log);
        }

        [Fact]
        public async Task NoAnswerToOpen_SaysSo_AndOpensNothing()
        {
            var h = new Harness();
            h.Server.Silent.Add(DeliveryCommand.PostOpen);
            await h.Open(StockUiDelivery.ReceiveButton);
            Assert.Null(h.Menus.DeliveryWindow);
            Assert.Single(h.Errors);
        }
    }
}

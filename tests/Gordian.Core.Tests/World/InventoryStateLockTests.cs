// tests/Gordian.Core.Tests/World/InventoryStateLockTests.cs
using System;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Network.Packets;
using Gordian.Core.World;
using Xunit;

namespace Gordian.Core.Tests.World
{
    /// <summary>
    /// The container items are read under the inventory lock (#824): the network thread writes them while the UI and render
    /// threads read them, and an unlocked <see cref="System.Collections.Generic.Dictionary{TKey,TValue}"/> read during a write
    /// can throw or return garbage.
    /// </summary>
    public class InventoryStateLockTests
    {
        [Fact]
        public void TryGetItem_ReadsTheSlotOfTheNamedContainer()
        {
            var state = new InventoryState();
            state.SetItem(ContainerId.Wardrobe, 4, 12345, 1, ItemLockFlag.Normal);

            Assert.True(state.TryGetItem(ContainerId.Wardrobe, 4, out var item));
            Assert.Equal((ushort)12345, item.ItemId);
            Assert.False(state.TryGetItem(ContainerId.Inventory, 4, out var none));
            Assert.Null(none);
            Assert.False(state.TryGetItem((ContainerId)200, 4, out _));
        }

        [Fact]
        public void ItemCount_CountsTheOccupiedSlots()
        {
            var state = new InventoryState();
            state.SetItem(ContainerId.Inventory, 0, InventoryState.GilItemId, 500, ItemLockFlag.Normal);
            state.SetItem(ContainerId.Inventory, 1, 4096, 12, ItemLockFlag.Normal);
            state.SetItem(ContainerId.Inventory, 2, 4112, 1, ItemLockFlag.Normal);
            state.RemoveItem(ContainerId.Inventory, 2);

            Assert.Equal(2, state.ItemCount(ContainerId.Inventory));
            Assert.Equal(0, state.ItemCount(ContainerId.MogSatchel));
            Assert.Equal(0, state.ItemCount((ContainerId)200));
        }

        /// <summary>
        /// A write thread filling, moving and clearing slots while a read thread reads them through every locked read: no read
        /// throws, and every item read is whole (its slot and container are the ones asked for). Both sides run on threads of
        /// their own and go on until enough was written and read, not for a fixed time: in a full test run the thread pool may
        /// not start the reader for longer than that (#1365).
        /// </summary>
        [Fact]
        public async Task LockedReads_SurviveAWriteThread()
        {
            const int wantedRounds = 200;
            const long wantedReads = 20_000;
            var state = new InventoryState();
            long rounds = 0;
            long reads = 0;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            stop.CancelAfter(TimeSpan.FromSeconds(60)); // only a stuck run gets here

            bool Running() => !stop.IsCancellationRequested &&
                              (Interlocked.Read(ref rounds) < wantedRounds || Interlocked.Read(ref reads) < wantedReads);

            // A failure on one side ends the other, so it is reported at once.
            Task OnOwnThread(Action body) => Task.Factory.StartNew(() =>
            {
                try { body(); }
                catch { stop.Cancel(); throw; }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var writer = OnOwnThread(() =>
            {
                while (Running())
                {
                    uint quantity = (uint)(Interlocked.Read(ref rounds) % 12 + 1);
                    for (byte slot = 1; slot <= 80; slot++)
                    {
                        state.SetItem(ContainerId.Inventory, slot, (ushort)(4096 + slot), quantity, ItemLockFlag.Normal);
                    }
                    state.MoveItem(ContainerId.Inventory, 1, ContainerId.MogSatchel, 1, 1);
                    state.ClearContainer(ContainerId.Inventory);
                    state.ClearContainer(ContainerId.MogSatchel);
                    Interlocked.Increment(ref rounds);
                }
            });

            var reader = OnOwnThread(() =>
            {
                while (Running())
                {
                    for (byte slot = 1; slot <= 80; slot++)
                    {
                        if (state.TryGetItem(ContainerId.Inventory, slot, out var item))
                        {
                            Assert.Equal(slot, item.Slot);
                            Assert.Equal(ContainerId.Inventory, item.Container);
                            Interlocked.Increment(ref reads);
                        }
                    }
                    Assert.InRange(state.ItemCount(ContainerId.Inventory), 0, 80);
                    foreach (var item in state.SnapshotItems(ContainerId.Inventory)) Assert.Equal(ContainerId.Inventory, item.Container);
                }
            });

            await Task.WhenAll(writer, reader);
            Assert.True(rounds >= wantedRounds && reads >= wantedReads,
                $"stopped after 60 s with {rounds} of {wantedRounds} write rounds and {reads} of {wantedReads} items read");
        }
    }
}

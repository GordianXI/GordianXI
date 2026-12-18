// tests/Gordian.App.Tests/Services/LaunchScheduleTests.cs
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Gordian.App.Services;
using Xunit;

namespace Gordian.App.Tests.Services
{
    /// <summary>Profiles of different accounts log in together, a short offset apart; one account's one after another (#1385).</summary>
    public class LaunchScheduleTests
    {
        private sealed record Launch(string Name, string? Account);

        [Fact]
        public void ByAccount_GroupsOneAccountsProfiles_InLaunchOrder()
        {
            var launches = new[]
            {
                new Launch("a1", "Alpha"), new Launch("b1", "Bravo"), new Launch("a2", " alpha "),
                new Launch("c1", "Charlie"), new Launch("b2", "BRAVO"),
            };

            var groups = LaunchSchedule.ByAccount(launches, l => l.Account);

            Assert.Equal(["a1 a2", "b1 b2", "c1"], groups.Select(g => string.Join(" ", g.Select(l => l.Name))));
        }

        [Fact]
        public void ByAccount_GivesALaunchWithNoAccountAGroupOfItsOwn()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("x", null), new Launch("y", " "), new Launch("z", "")], l => l.Account);

            Assert.Equal(3, groups.Count);
        }

        [Fact]
        public async Task RunAsync_StartsEachGroupAnOffsetAfterTheOneBefore_WithoutWaitingForIt()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("a", "A"), new Launch("b", "B"), new Launch("c", "C")], l => l.Account);
            var waits = new ConcurrentDictionary<TimeSpan, byte>();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new ConcurrentQueue<string>();

            var run = LaunchSchedule.RunAsync<Launch>(groups, TimeSpan.FromSeconds(2), async l =>
            {
                started.Enqueue(l.Name);
                await release.Task; // no launch finishes until all three have started
            }, wait =>
            {
                waits[wait] = 0;
                return Task.CompletedTask;
            });

            Assert.True(SpinWait.SpinUntil(() => started.Count == 3, TimeSpan.FromSeconds(10)), $"started: {string.Join(", ", started)}");
            release.SetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], waits.Keys.Order());
        }

        [Fact]
        public async Task RunAsync_RunsOneAccountsProfilesOneAfterAnother()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("a1", "A"), new Launch("a2", "A"), new Launch("a3", "A")], l => l.Account);
            int running = 0, most = 0;
            var order = new ConcurrentQueue<string>();

            await LaunchSchedule.RunAsync<Launch>(groups, TimeSpan.FromSeconds(2), async l =>
            {
                int now = Interlocked.Increment(ref running);
                InterlockedMax(ref most, now);
                order.Enqueue(l.Name);
                await Task.Delay(20, TestContext.Current.CancellationToken);
                Interlocked.Decrement(ref running);
            }, _ => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.Equal(1, most);
            Assert.Equal(["a1", "a2", "a3"], order);
        }

        [Fact]
        public async Task RunAsync_GoesOnAfterALaunchThrows()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("a1", "A"), new Launch("a2", "A"), new Launch("b", "B")], l => l.Account);
            var done = new ConcurrentQueue<string>();

            await LaunchSchedule.RunAsync<Launch>(groups, TimeSpan.Zero, l =>
            {
                if (l.Name == "a1") throw new InvalidOperationException("login refused");
                done.Enqueue(l.Name);
                return Task.CompletedTask;
            }, _ => Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.Equal(["a2", "b"], done.Order());
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen) { }
        }
    }
}

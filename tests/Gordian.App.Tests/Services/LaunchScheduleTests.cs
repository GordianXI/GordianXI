// tests/Gordian.App.Tests/Services/LaunchScheduleTests.cs
using System;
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
        public void RunAsync_StartsEachGroupAnOffsetAfterTheOneBefore_WithoutWaitingForIt()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("a", "A"), new Launch("b", "B"), new Launch("c", "C")], l => l.Account);
            var waits = new Dictionary<TimeSpan, TaskCompletionSource>();
            var logins = new Dictionary<string, TaskCompletionSource>(); // no login finishes until the test says so

            var run = Run(groups, TimeSpan.FromSeconds(2), l => Pending(logins, l.Name), wait => Pending(waits, wait));

            Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], waits.Keys.Order());
            Assert.Equal(["a"], logins.Keys);
            waits[TimeSpan.FromSeconds(2)].SetResult();
            Assert.Equal(["a", "b"], logins.Keys.Order());
            waits[TimeSpan.FromSeconds(4)].SetResult();
            Assert.Equal(["a", "b", "c"], logins.Keys.Order());

            logins["a"].SetResult();
            logins["b"].SetResult();
            Assert.False(run.IsCompleted, "c is still logging in");
            logins["c"].SetResult();
            Assert.True(run.IsCompletedSuccessfully, $"the run is {run.Status}");
        }

        [Fact]
        public void RunAsync_RunsOneAccountsProfilesOneAfterAnother()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("a1", "A"), new Launch("a2", "A"), new Launch("a3", "A")], l => l.Account);
            var logins = new Dictionary<string, TaskCompletionSource>();

            var run = Run(groups, TimeSpan.FromSeconds(2), l => Pending(logins, l.Name), _ => Task.CompletedTask);

            Assert.Equal(["a1"], logins.Keys);
            logins["a1"].SetResult();
            Assert.Equal(["a1", "a2"], logins.Keys.Order());
            logins["a2"].SetResult();
            Assert.Equal(["a1", "a2", "a3"], logins.Keys.Order());
            Assert.False(run.IsCompleted, "a3 is still logging in");
            logins["a3"].SetResult();
            Assert.True(run.IsCompletedSuccessfully, $"the run is {run.Status}");
        }

        [Fact]
        public void RunAsync_GoesOnAfterALaunchThrows()
        {
            var groups = LaunchSchedule.ByAccount([new Launch("a1", "A"), new Launch("a2", "A"), new Launch("b", "B")], l => l.Account);
            var done = new List<string>();

            var run = Run(groups, TimeSpan.Zero, l =>
            {
                if (l.Name == "a1") throw new InvalidOperationException("login refused");
                done.Add(l.Name);
                return Task.CompletedTask;
            }, _ => Task.CompletedTask);

            Assert.True(run.IsCompletedSuccessfully, $"the run is {run.Status}");
            Assert.Equal(["a2", "b"], done.Order());
        }

        /// <summary>
        /// Runs the schedule on the test's own thread: every step is done when the call that caused it returns. On the
        /// thread pool a start waited for a free thread, which the long render tests beside it can keep for over 10 s (#1449).
        /// </summary>
        private static Task Run(IReadOnlyList<IReadOnlyList<Launch>> groups, TimeSpan offset, Func<Launch, Task> launch, Func<TimeSpan, Task> delay)
        {
            // A completed wait or login goes on inline only with no synchronization context.
            SynchronizationContext.SetSynchronizationContext(null);
            return LaunchSchedule.RunAsync(groups, offset, launch, delay, new InlineScheduler());
        }

        /// <summary>A task under <paramref name="key"/> that the test completes.</summary>
        private static Task Pending<TKey>(Dictionary<TKey, TaskCompletionSource> pending, TKey key) where TKey : notnull
        {
            var source = new TaskCompletionSource();
            pending.Add(key, source);
            return source.Task;
        }

        private sealed class InlineScheduler : TaskScheduler
        {
            protected override void QueueTask(Task task) => TryExecuteTask(task);
            protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => TryExecuteTask(task);
            protected override IEnumerable<Task> GetScheduledTasks() => [];
        }
    }
}

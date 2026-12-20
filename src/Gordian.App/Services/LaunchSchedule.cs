// src/Gordian.App/Services/LaunchSchedule.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;

namespace Gordian.App.Services
{
    /// <summary>
    /// The order a batch of profile launches runs in (#1385). Profiles of different accounts log in at the same time,
    /// each account starting <see cref="DefaultOffset"/> after the one before, so the login servers don't get every
    /// login in the same moment. Profiles of one account log in one after another, in launch order: the server allows
    /// one session per account, and the launcher's check (an account that already has a character in game is skipped)
    /// only works once the first profile is in game. Before #1385 every profile of a batch waited for the one before.
    /// </summary>
    public static class LaunchSchedule
    {
        /// <summary>How long after one account's logins start the next account's start.</summary>
        public static readonly TimeSpan DefaultOffset = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// The launches grouped by account, each group in launch order and the groups in the order their first launch
        /// comes. Accounts match ignoring case and surrounding spaces, as the session registry's account check does. A
        /// launch with no account name gets a group of its own.
        /// </summary>
        public static List<List<T>> ByAccount<T>(IEnumerable<T> launches, Func<T, string?> account)
        {
            ArgumentNullException.ThrowIfNull(launches);
            ArgumentNullException.ThrowIfNull(account);
            var groups = new List<List<T>>();
            var byAccount = new Dictionary<string, List<T>>(StringComparer.OrdinalIgnoreCase);
            foreach (var launch in launches)
            {
                string key = account(launch)?.Trim() ?? string.Empty;
                if (key.Length == 0)
                {
                    groups.Add([launch]);
                    continue;
                }
                if (!byAccount.TryGetValue(key, out var group))
                {
                    group = [];
                    byAccount[key] = group;
                    groups.Add(group);
                }
                group.Add(launch);
            }
            return groups;
        }

        /// <summary>
        /// Runs every group at once, group <c>i</c> starting <c>i × offset</c> after the first, each group's launches
        /// one after another. A launch that throws is logged and the rest go on. Completes when every launch has.
        /// <paramref name="delay"/> waits and <paramref name="scheduler"/> starts the groups; tests replace
        /// <see cref="Task.Delay(TimeSpan)"/> and the thread pool with them.
        /// </summary>
        public static Task RunAsync<T>(IReadOnlyList<IReadOnlyList<T>> groups, TimeSpan offset, Func<T, Task> launch,
            Func<TimeSpan, Task>? delay = null, TaskScheduler? scheduler = null)
        {
            ArgumentNullException.ThrowIfNull(groups);
            ArgumentNullException.ThrowIfNull(launch);
            delay ??= Task.Delay;
            return Task.WhenAll(groups.Select((group, index) => Task.Factory.StartNew(async () =>
            {
                if (index > 0) await delay(offset * index).ConfigureAwait(false);
                foreach (var item in group)
                {
                    try
                    {
                        await launch(item).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        GordianLog.Error(LogCategories.Session, "A launch failed", ex);
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler ?? TaskScheduler.Default).Unwrap()));
        }
    }
}

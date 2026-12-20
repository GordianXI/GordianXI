// tests/Gordian.App.Tests/Graphics/BackgroundWork.cs
using Gordian.App.Graphics;
using Xunit;

namespace Gordian.App.Tests.Graphics
{
    /// <summary>
    /// Waits for work the code under test runs on the thread pool. The parallel tests can keep every pool thread busy, and on
    /// a loaded PC the pool adds a thread only after many seconds, so counting frames or sleeping a few seconds is not enough
    /// (#1446). Both waits block on a task: the pool then adds a thread for the blocked one, and the queued work starts.
    /// </summary>
    internal static class BackgroundWork
    {
        /// <summary>Only a hang takes this long.</summary>
        private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// Renders a frame, waits for the interiors and ship models it started reading, and renders the frame that shows them.
        /// With nothing to read it renders once.
        /// </summary>
        internal static void RenderThroughLoads(ZoneTerrainRenderer renderer, Action render)
        {
            render();
            if (renderer.PendingModelLoads is not { } loads) return;
            Block(loads, "the background model load");
            render();
        }

        /// <summary>Waits until <paramref name="condition"/> holds, for work with no task to wait for.</summary>
        internal static void WaitUntil(Func<bool> condition, string what)
        {
            if (condition()) return;
            using var stop = new CancellationTokenSource();
            // Polled on a thread of its own, not a pool thread.
            var poll = Task.Factory.StartNew(() =>
            {
                while (!condition() && !stop.IsCancellationRequested) Thread.Sleep(10);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try
            {
                Block(poll, what);
            }
            finally
            {
                stop.Cancel();
            }
        }

        private static void Block(Task task, string what) =>
            Assert.True(task.Wait(HangTimeout, TestContext.Current.CancellationToken), $"{what} did not finish in {HangTimeout.TotalMinutes:0} minutes");
    }
}

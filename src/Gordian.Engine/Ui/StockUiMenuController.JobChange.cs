// src/Gordian.Engine/Ui/StockUiMenuController.JobChange.cs
using System;
using System.Threading.Tasks;
using Gordian.Core.Diagnostics;
using Gordian.Core.Network.Packets;
using Gordian.Core.Resources.Ui;

namespace Gordian.Engine.Ui
{
    public sealed partial class StockUiOpenMenu
    {
        /// <summary>Which job a Change Jobs list sets (<see cref="StockUiJobChange.MainButton"/> or <see cref="StockUiJobChange.SupportButton"/>); 0 for other windows.</summary>
        public int JobListFor { get; init; }

        public bool IsJobList => JobListFor != 0;

        /// <summary>Whether this is Change Jobs' Main Job / Support Job window.</summary>
        public bool IsJobChangeMenu => Name.Equals(StockUiJobChange.Menu, StringComparison.OrdinalIgnoreCase);
    }

    public sealed partial class StockUiMenuController
    {
        /// <summary>The character's jobs (S2C 0x01B); null in a session without them.</summary>
        public Func<StockUiJobs>? Jobs { get; set; }

        /// <summary>Asks the server for a job (C2S 0x100): the new main job or the new support job, the other None.</summary>
        public Func<JobId, JobId, Task>? JobChangeRequested { get; set; }

        /// <summary>
        /// Change Jobs opened in the Mog House, whose moogle spins (#1481). Not raised for a travelling moogle, which stays as it
        /// is although its model has the same motion (retail on local LSB, Selbina, 2026-12-24).
        /// </summary>
        public event Action? HomeJobChangeOpened;

        /// <summary>The moogle's Change Jobs: its line, and Main Job / Support Job in the moogle menu's place.</summary>
        private void OpenJobChange(StockUiOpenMenu from)
        {
            lock (_sync)
            {
                if (Push(StockUiJobChange.Menu, from, Array.Empty<string>(), null, null) == null) return;
            }
            PostMoogleLine(StockUiJobChange.MoogleMessage, StockUiJobChange.MoogleFallback);
            if (InMogHouse?.Invoke() == true) HomeJobChangeOpened?.Invoke();
        }

        /// <summary>A line of the Mog House moogle from the client's system table (ROM/27/76), in the colour its row opens with.</summary>
        private void PostMoogleLine(int message, string fallback)
        {
            string line = StockUiJobChange.MooglePrefix + (SystemMessageText?.Invoke(message, string.Empty) is { Length: > 0 } text ? text : fallback);
            PostMoogleText(message, line);
        }

        /// <summary>
        /// A moogle's line in the colour its row of the client's system table opens with, but not on the second floor, where no moogle
        /// is: Storage, Change Jobs and Layout say nothing there (retail on local LSB, 2026-12-23, #1619).
        /// </summary>
        private void PostMoogleText(int message, string line)
        {
            if (MogHouse is { OnSecondFloor: true }) return;
            byte code = SystemMessageColourCode?.Invoke(message) ?? StockUiJobChange.MoogleColourCode;
            if (TableLinePosted != null) TableLinePosted(code, line);
            else NoticePosted?.Invoke(line);
        }

        /// <summary>Main Job or Support Job: the job list, where the two rows stood.</summary>
        private void OpenJobList(StockUiOpenMenu from, int which)
        {
            if (Jobs == null || JobChangeRequested == null)
            {
                NoticePosted?.Invoke("Change Jobs is not available in this session.");
                return;
            }
            var library = _library;
            if (library == null || !library.TryGetMenu(StockUiJobChange.ListMenu, out var template))
            {
                GordianLog.Warn(LogCategories.Ui, $"Stock menu '{StockUiJobChange.ListMenu}' is not available.");
                return;
            }
            var definition = Placed(template, template.Frame.X, StockUiJobChange.ListBottom - template.Frame.Height, UiAnchor.BottomLeft);
            var list = new StockUiOpenMenu(definition, from, Array.Empty<string>(), null) { JobListFor = which };
            list.SelectedButtonId = _lastSelection.TryGetValue(StockUiJobChange.ListMenu, out int last) && definition.FindButton(last) != null
                ? last : FirstSelectable(definition);
            lock (_sync)
            {
                RefreshJobList(list);
                PushOpen(list);
            }
            Changed?.Invoke();
        }

        /// <summary>Greys Support Job while the character has none. Call under the lock.</summary>
        private void RefreshJobChangeMenu(StockUiOpenMenu menu)
        {
            if (Jobs?.Invoke() is { } jobs) menu.SetGreyed(StockUiJobChange.GreyedRows(jobs));
        }

        private void RefreshJobList(StockUiOpenMenu list)
        {
            if (Jobs?.Invoke() is not { } jobs) return;
            list.SideTexts = StockUiJobChange.LevelTexts(list.Menu, jobs);
            list.SetGreyed(StockUiJobChange.LockedJobs(list.Menu, jobs));
        }

        /// <summary>The jobs or their levels changed (S2C 0x01B): an open job list, or Main Job / Support Job, shows them.</summary>
        public void OnJobsChanged()
        {
            bool changed = false;
            lock (_sync)
            {
                foreach (var menu in _open)
                {
                    if (menu.IsJobList) RefreshJobList(menu);
                    else if (menu.IsJobChangeMenu) RefreshJobChangeMenu(menu);
                    else continue;
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
        }

        /// <summary>Whether Confirm on a job does nothing (<see cref="StockUiJobs.CanChangeTo"/>).</summary>
        private bool RefusesJob(StockUiOpenMenu list) => Jobs?.Invoke() is not { } jobs || !jobs.CanChangeTo(list.SelectedButtonId);

        /// <summary>Confirm on a job; false when the top menu is not a job list.</summary>
        private bool TryActivateJobList(StockUiOpenMenu top, UiMenuButton button)
        {
            if (!top.IsJobList) return false;
            if (RefusesJob(top) || JobChangeRequested is not { } request) return true;
            var job = (JobId)button.ButtonId;
            bool main = top.JobListFor == StockUiJobChange.MainButton;
            CloseMenu(top);
            GordianLog.Info(LogCategories.Ui, $"Changing the {(main ? "main" : "support")} job to {job} (C2S 0x100).");
            _ = SendJobChangeAsync(() => main ? request(job, JobId.None) : request(JobId.None, job));
            return true;
        }

        private async Task SendJobChangeAsync(Func<Task> send)
        {
            try
            {
                await send().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                GordianLog.Warn(LogCategories.Ui, $"Job change packet failed: {ex.Message}");
                ErrorPosted?.Invoke($"Job change failed: {ex.Message}");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;

namespace RcloneMount
{
    // The Jobs page: every saved job as a card, grouped so the ones needing attention come first.
    // A card is kept per job and only moved, so a refresh never takes the focus away from it.
    public partial class MainForm
    {
        private Label? jobsSummary;
        private Button? jobsEmptyBtn;
        private ContextMenuStrip? jobMenu;

        private void BuildJobsTab(Panel page)
        {
            page.Padding = new Padding(12, 4, 0, 0);
            page.BackColor = Theme.SurfaceBase;
            static int Line(Font font) => TextRenderer.MeasureText("Ag", font).Height;

            var title = new Label { Text = "Jobs", AutoSize = true, Font = new Font(Font.FontFamily, 15f, FontStyle.Bold), ForeColor = Theme.TextPrimary };
            jobsSummary = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 8.75f), ForeColor = Theme.TextSecondary };
            jobsSummary.Top = Line(title.Font) + 2;

            var add = new GlyphButton { Text = "New job", Glyph = Glyphs.Add, Primary = true, AccessibleName = "New job" };
            add.Size = new Size(Math.Max(100, add.FitWidth), Line(add.Font) + 14);
            add.Click += (_, _) => OpenNewJobDialog();
            btnAddJob = add;

            var header = new Panel { Dock = DockStyle.Top, Height = jobsSummary.Top + Line(jobsSummary.Font) + 12, BackColor = Theme.SurfaceBase };
            header.Controls.AddRange(new Control[] { title, jobsSummary, add });
            header.Resize += (_, _) => add.Location = new Point(header.Width - SystemInformation.VerticalScrollBarWidth - add.Width, 4);

            jobsFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Theme.SurfaceBase,
                AccessibleRole = AccessibleRole.List,
                AccessibleName = "Jobs",
            };
            foreach (var group in Enum.GetValues<JobGroup>())
                jobsFlow.Controls.Add(new Label
                {
                    Tag = group,
                    Visible = false,
                    AutoSize = true,
                    Font = new Font(Font.FontFamily, 8.75f, FontStyle.Bold),
                    ForeColor = Theme.TextSecondary,
                    Margin = new Padding(0, 12, 0, 6),
                });

            // With no jobs at all, the list says what a job is and offers the first one.
            jobsEmpty = new Label
            {
                Text = "No jobs yet. A job is a saved transfer that you can run again or set to run on a schedule.",
                Visible = false,
                AutoSize = true,
                Font = new Font(Font.FontFamily, 9f),
                ForeColor = Theme.TextSecondary,
                Margin = new Padding(0, 24, 0, 10),
            };
            var first = new GlyphButton { Text = "New job", Glyph = Glyphs.Add, Primary = true, Visible = false, Margin = Padding.Empty };
            first.Size = new Size(Math.Max(100, first.FitWidth), Line(first.Font) + 14);
            first.Click += (_, _) => OpenNewJobDialog();
            jobsEmptyBtn = first;
            jobsFlow.Controls.Add(jobsEmpty);
            jobsFlow.Controls.Add(first);
            jobsFlow.Resize += (_, _) =>
            {
                jobsEmpty.MaximumSize = new Size(JobRowWidth(), 0); // wraps instead of clipping
                foreach (var row in jobsFlow.Controls.OfType<JobRow>()) row.Width = JobRowWidth();
            };

            page.Controls.Add(jobsFlow);
            page.Controls.Add(header); // docks last-added first: header, list
            (header.TabIndex, jobsFlow.TabIndex) = (0, 1);
            NativeTheme.ApplyDarkChromeIfDark(jobsFlow);

            RefreshJobsList();
            // "2 h ago" and "next in 3 h" are worked out when bound, so redo them each time the page opens.
            page.VisibleChanged += (_, _) => { if (page.Visible) ArrangeJobs(); };
        }

        // From Width, not ClientSize: the same whether or not the scrollbar shows yet.
        private int JobRowWidth() => jobsFlow!.Width - SystemInformation.VerticalScrollBarWidth;

        // Called when a saved job changes: the list, the side bar's count, and the account pages that name jobs.
        private void RefreshJobsList()
        {
            UpdateNavBadges();
            ArrangeJobs();
            RefreshAccounts(); // "used by N jobs" and the account's job lines
        }

        // Rebinds every card to its job and its run, adds and drops cards, then regroups them.
        private void ArrangeJobs()
        {
            if (jobsFlow is null || jobsSummary is null || jobsEmpty is null || jobsEmptyBtn is null) return;
            var runs = jobQueue?.Snapshot() ?? Array.Empty<JobRun>();
            var now = DateTimeOffset.Now;
            var rows = jobsFlow.Controls.OfType<JobRow>().ToList();
            jobsFlow.SuspendLayout();
            foreach (var job in jobs)
            {
                var row = rows.Find(r => r.Job.Id == job.Id);
                if (row is null) jobsFlow.Controls.Add(row = NewJobRow());
                else rows.Remove(row);
                var own = runs.Where(r => r.JobId == job.Id).ToList();
                var active = own.FirstOrDefault(r => r.State == JobRunState.Running) ?? own.FirstOrDefault(r => r.State == JobRunState.Queued);
                var failed = own.Where(r => r.State == JobRunState.Failed).OrderByDescending(r => r.FinishedUtc).FirstOrDefault();
                var reason = job.LastResultKind?.StartsWith("Failed", StringComparison.Ordinal) == true && failed?.LastError is { } why
                    ? TransferCard.SafeError(why, 120) : null;
                row.Bind(job, JobListModel.Describe(job, active, reason, now));
            }
            foreach (var gone in rows)
            {
                jobsFlow.Controls.Remove(gone);
                gone.Dispose();
            }

            var all = jobsFlow.Controls.OfType<JobRow>().ToList();
            var index = 0;
            foreach (var group in Enum.GetValues<JobGroup>())
            {
                var inGroup = all.Where(r => r.State.Group == group)
                    .OrderBy(r => r.Job.Name, StringComparer.OrdinalIgnoreCase).ToList();
                var header = jobsFlow.Controls.OfType<Label>().First(l => Equals(l.Tag, group));
                header.Text = $"{JobListModel.GroupName(group)}  {inGroup.Count}";
                header.Visible = inGroup.Count > 0;
                jobsFlow.Controls.SetChildIndex(header, index++);
                foreach (var row in inGroup)
                    jobsFlow.Controls.SetChildIndex(row, index++);
            }
            jobsSummary.Text = JobListModel.Summary(all.Select(r => r.State).ToList());
            jobsEmpty.Visible = jobsEmptyBtn.Visible = all.Count == 0;
            SetJobTabStop(null);
            jobsFlow.ResumeLayout();
        }

        private JobRow NewJobRow()
        {
            var row = new JobRow { TabStop = false, Margin = new Padding(0, 0, 0, 4), Width = JobRowWidth() };
            row.ActionRequested += async (_, action) => await RunJobActionAsync(row.Job, action);
            row.MenuRequested += (_, _) => ShowJobMenu(row);
            row.KeyDown += JobRow_KeyDown;
            row.Enter += (_, _) => SetJobTabStop(row);
            return row;
        }

        // Top down, as grouped.
        private List<JobRow> JobRows() => jobsFlow!.Controls.OfType<JobRow>()
            .OrderBy(r => (int)r.State.Group).ThenBy(r => r.Job.Name, StringComparer.OrdinalIgnoreCase).ToList();

        // The list is one Tab stop: the given row, else the one that has it, else the first one.
        private void SetJobTabStop(JobRow? stop)
        {
            var rows = JobRows();
            stop ??= rows.FirstOrDefault(r => r.TabStop) ?? rows.FirstOrDefault();
            foreach (var row in rows) row.TabStop = row == stop;
        }

        private void JobRow_KeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is not JobRow from || e.Modifiers != Keys.None) return;
            var rows = JobRows();
            var at = rows.IndexOf(from);
            int? to = e.KeyCode switch
            {
                Keys.Up => at - 1,
                Keys.Down => at + 1,
                Keys.Home => 0,
                Keys.End => rows.Count - 1,
                _ => null,
            };
            if (to is not { } index || rows.Count == 0) return;
            e.Handled = true;
            var row = rows[Math.Clamp(index, 0, rows.Count - 1)];
            row.Select();
            jobsFlow!.ScrollControlIntoView(row);
        }

        private async Task RunJobActionAsync(TransferJob job, JobAction action)
        {
            switch (action)
            {
                case JobAction.Run or JobAction.Edit: RunSavedJob(job); break;
                case JobAction.Stop:
                    var active = jobQueue?.Snapshot().FirstOrDefault(r => r.JobId == job.Id && r.IsActive);
                    if (active is not null) jobQueue!.Cancel(active.Id);
                    break;
                case JobAction.Remove: await DeleteSavedJobAsync(job); break;
            }
        }

        private void ShowJobMenu(JobRow row)
        {
            jobMenu?.Dispose(); // closed by now: only one menu is open at a time
            jobMenu = BuildJobMenu(row);
            jobMenu.Show(row.MoreButton, new Point(0, row.MoreButton.Height));
        }

        // The ⋯ menu. Pause only switches the schedule off; Run still works, and Edit changes or clears it.
        private ContextMenuStrip BuildJobMenu(JobRow row)
        {
            var job = row.Job;
            var menu = new ContextMenuStrip { Renderer = new ThemedMenuRenderer() };
            void Add(string text, string glyph, Action click, string? keys = null, bool critical = false)
            {
                var item = ThemedMenuRenderer.Item(text, glyph, critical);
                item.ShortcutKeyDisplayString = keys;
                item.Click += (_, _) => click();
                menu.Items.Add(item);
            }

            if (!string.IsNullOrWhiteSpace(job.Schedule))
                Add(job.SchedulePaused ? "Resume schedule" : "Pause schedule", job.SchedulePaused ? Glyphs.Play : Glyphs.Pause,
                    () => SetSchedulePaused(job, !job.SchedulePaused));
            Add("Duplicate", Glyphs.Duplicate, () => DuplicateJob(job));
            if (job.LastRunUtc is not null || LastRunOf(job) is not null)
                Add("Show last output", Glyphs.Log, () => ShowJobOutput(job));
            menu.Items.Add(new ToolStripSeparator());
            Add("Remove job…", Glyphs.Remove, async () => await RunJobActionAsync(job, JobAction.Remove), "Del", critical: true);
            return menu;
        }

        // Resuming does not run for the time spent paused: the next run is the next normal slot.
        private void SetSchedulePaused(TransferJob job, bool paused)
        {
            job.SchedulePaused = paused;
            if (!paused) Schedule.SkipMissed(job, DateTimeOffset.Now);
            _ = SaveSettingsAsync();
            RefreshJobsList();
        }

        private JobRun? LastRunOf(TransferJob job) => jobQueue?.Snapshot()
            .Where(r => r.JobId == job.Id && r.IsTerminal).OrderByDescending(r => r.FinishedUtc).FirstOrDefault();

        // rclone's output is kept while the app is open, in the run; after a restart only the result is known.
        private void ShowJobOutput(TransferJob job)
        {
            var text = LastRunOf(job) is { } run ? QueueRow.FailureDetails(run)
                : $"{job.LastResultKind}, {TransferCard.Ago(job.LastRunUtc ?? DateTime.UtcNow)}"
                  + $"{Environment.NewLine}{Environment.NewLine}rclone's output is kept only while RcloneMount is open.";
            using var box = new MountLogForm("Last output", string.IsNullOrWhiteSpace(job.Name) ? "(unnamed job)" : job.Name, text);
            box.ShowDialog(this);
        }

        // A copy that has not run and that does not fire for a slot it missed.
        private void DuplicateJob(TransferJob job)
        {
            var copy = JsonSerializer.Deserialize<TransferJob>(JsonSerializer.Serialize(job))!;
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = string.IsNullOrWhiteSpace(job.Name) ? "(unnamed job) copy" : job.Name + " copy";
            copy.LastRunUtc = null;
            copy.LastResultKind = null;
            copy.InFlight = false;
            copy.InFlightStartedUtc = null;
            copy.LastScheduledFireUtc = DateTime.UtcNow;
            UpsertJob(copy);
        }
    }
}

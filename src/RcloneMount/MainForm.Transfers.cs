using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount
{
    // The Transfers page (cards over a table of finished files) and the Jobs page.
    public partial class MainForm
    {
        // Saved-templates tab. Standalone since 2026-08-28 (v1.0.20) — used to
        // sit at the top of the Transfers tab but got cramped once QUEUE was added.
        // Templates change rarely, live transfers change constantly, so they earn
        // separate real estate.
        private void BuildJobsTab(Panel tabJobs)
        {
            tabJobs.Padding = new Padding(0);
            tabJobs.BackColor = Theme.SurfaceBase;

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Theme.SurfaceBase,
                Padding = new Padding(12),
            };
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));   // JOBS header + '+ New job'
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // jobs list (fills)

            // JOBS header + Add button.
            var jobsHeaderPanel = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceBase };
            jobsHeaderLabel = new Label
            {
                Text = "JOBS",
                Font = new Font(Font.FontFamily, 8.25f, FontStyle.Bold),
                ForeColor = Theme.TextTertiary,
                Dock = DockStyle.Left,
                Width = 60,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(2, 4, 0, 4),
            };
            btnAddJob = new Button
            {
                Text = "+ New job",
                Size = new Size(90, 26),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
                Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 8.5f),
            };
            btnAddJob.FlatAppearance.BorderColor = Theme.BorderEmphasis;
            btnAddJob.FlatAppearance.BorderSize = 1;
            btnAddJob.Size = new Size(Math.Max(90, TextRenderer.MeasureText(btnAddJob.Text, btnAddJob.Font).Width + 20),
                Math.Max(26, btnAddJob.Font.Height + 10));
            grid.RowStyles[0].Height = Math.Max(32, btnAddJob.Height + 6);
            btnAddJob.Click += (_, _) => OpenNewJobDialog();
            jobsHeaderPanel.Controls.Add(jobsHeaderLabel);
            jobsHeaderPanel.Controls.Add(btnAddJob);
            jobsHeaderPanel.Resize += (_, _) =>
            {
                btnAddJob.Location = new Point(jobsHeaderPanel.Width - btnAddJob.Width - 2, 2);
            };

            var jobsHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceBase, BorderStyle = BorderStyle.FixedSingle };
            jobsEmpty = new Label
            {
                Text = "No saved jobs yet. Choose Copy from here… in a drive's ⋯ menu and Save, or use \"+ New job\" above.",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.TextTertiary,
                Font = new Font(Font.FontFamily, 9.5f),
            };
            jobsFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Theme.SurfaceRaised,
                Padding = new Padding(0),
                Visible = false,
            };
            jobsFlow.Resize += (_, _) =>
            {
                var w = jobsFlow.ClientSize.Width;
                if (w <= 0) return;
                foreach (Control c in jobsFlow.Controls)
                    if (c is JobRow r) r.Width = w;
            };
            jobsHost.Controls.Add(jobsFlow);
            jobsHost.Controls.Add(jobsEmpty);

            grid.Controls.Add(jobsHeaderPanel, 0, 0);
            grid.Controls.Add(jobsHost,        0, 1);
            tabJobs.Controls.Add(grid);

            RefreshJobsList();
            // "last run 5m ago" is computed when a row is bound, so rebind each time the tab opens.
            tabJobs.VisibleChanged += (_, _) => { if (tabJobs.Visible) RefreshJobsList(); };
        }

        // The Transfers page: what failed first, then what is moving, then what finished as a table.
        private void BuildTransfersTab(Panel tabTransfers)
        {
            tabTransfers.Padding = new Padding(12, 4, 0, 0);
            tabTransfers.BackColor = Theme.SurfaceBase;
            static int Line(Font font) => TextRenderer.MeasureText("Ag", font).Height;

            var title = new Label { Text = "Transfers", AutoSize = true, Font = new Font(Font.FontFamily, 15f, FontStyle.Bold), ForeColor = Theme.TextPrimary };
            transferSummary = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 8.75f), ForeColor = Theme.TextSecondary };
            transferSummary.Top = Line(title.Font) + 2;

            var newTransfer = new GlyphButton { Text = "New transfer", Glyph = Glyphs.Add, Primary = true };
            var buttonHeight = Line(newTransfer.Font) + 14;
            newTransfer.Size = new Size(newTransfer.FitWidth, buttonHeight);
            newTransfer.Click += (_, _) => OpenNewTransfer();
            btnNewTransfer = newTransfer;
            btnNewTransfer.Enabled = false; // until RefreshActiveList knows there is an account

            var segments = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                AccessibleRole = AccessibleRole.Grouping,
                AccessibleName = "Show",
            };
            foreach (var filter in Enum.GetValues<TransferFilter>())
            {
                var segment = new SegmentButton(filter.ToString(), buttonHeight) { Checked = filter == transferFilter };
                segment.CheckedChanged += (_, _) =>
                {
                    if (!segment.Checked) return;
                    transferFilter = filter;
                    RefreshActiveList();
                    RefreshTransferHistoryList();
                };
                segments.Controls.Add(segment);
            }

            var header = new Panel { Dock = DockStyle.Top, Height = transferSummary.Top + Line(transferSummary.Font) + 12, BackColor = Theme.SurfaceBase };
            header.Controls.AddRange(new Control[] { title, transferSummary, segments, btnNewTransfer });
            header.Resize += (_, _) =>
            {
                btnNewTransfer.Location = new Point(header.Width - btnNewTransfer.Width, 4);
                segments.Location = new Point(btnNewTransfer.Left - 8 - segments.PreferredSize.Width, 4);
            };

            queueHost = new Panel { Dock = DockStyle.Top, BackColor = Theme.SurfaceBase };
            queueEmpty = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.TextSecondary,
                Font = new Font(Font.FontFamily, 9f),
            };
            queueFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Theme.SurfaceBase,
                Visible = false,
            };
            queueFlow.Resize += (_, _) =>
            {
                foreach (Control c in queueFlow.Controls)
                    if (c is TransferCard card) card.Width = CardWidth();
                FitTransferCards(); // narrower cards may change height
            };
            queueHost.Controls.Add(queueFlow);
            queueHost.Controls.Add(queueEmpty);

            historyHeader = new Label
            {
                Dock = DockStyle.Top,
                Font = new Font(Font.FontFamily, 8.75f, FontStyle.Bold),
                ForeColor = Theme.TextSecondary,
                TextAlign = ContentAlignment.BottomLeft,
            };
            historyHeader.Height = Line(historyHeader.Font) + 14;

            var columns = new Panel { Dock = DockStyle.Top, BackColor = Theme.SurfaceRaised, Font = new Font(Font.FontFamily, 8.25f, FontStyle.Bold) };
            columns.Height = Line(columns.Font) + 12;
            columns.Paint += (_, e) =>
            {
                var row = new Rectangle(0, 0, historyList!.Width - SystemInformation.VerticalScrollBarWidth, columns.Height);
                var cells = HistoryColumns(row, historyList.Font);
                var names = new[] { "Time", "File", "Drive or job", "Size", "Result" };
                for (var i = 0; i < cells.Length; i++)
                    TextRenderer.DrawText(e.Graphics, names[i], columns.Font, cells[i], Theme.TextSecondary, CellText);
                using var pen = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawLine(pen, 0, columns.Height - 1, columns.Width, columns.Height - 1);
            };

            var historyHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceBase };
            historyEmpty = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.TextSecondary,
                Font = new Font(Font.FontFamily, 9f),
            };
            historyList = new ListBox
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed,
                IntegralHeight = false,
                Visible = false,
                FormattingEnabled = true,
                AccessibleName = "Finished files",
            };
            historyList.ItemHeight = Line(historyList.Font) + 12;
            // Rows are owner-drawn; this text is what screen readers announce.
            historyList.Format += (_, e) =>
            {
                if (e.ListItem is TransferHistoryEntry t) e.Value = DescribeHistoryEntry(t);
            };
            historyList.DrawItem += HistoryList_DrawItem;
            historyList.Resize += (_, _) => { columns.Invalidate(); historyList.Invalidate(); };
            historyHost.Controls.Add(historyList);
            historyHost.Controls.Add(historyEmpty);

            historyBlock = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceBase };
            historyBlock.Controls.Add(historyHost);
            historyBlock.Controls.Add(columns);
            historyBlock.Controls.Add(historyHeader);

            transferBody = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceBase };
            transferBody.Controls.Add(historyBlock);
            transferBody.Controls.Add(queueHost); // docks last-added first: cards, then the table
            transferBody.Resize += (_, _) => FitTransferCards();

            tabTransfers.Controls.Add(transferBody);
            tabTransfers.Controls.Add(header);
            (queueHost.TabIndex, historyBlock.TabIndex) = (0, 1); // cards before the table
            (header.TabIndex, transferBody.TabIndex) = (0, 1);

            NativeTheme.ApplyDarkChromeIfDark(historyList);
            NativeTheme.ApplyDarkChromeIfDark(queueFlow);

            RefreshActiveList();
            RefreshTransferHistoryList();
            // "42 min ago" and "today" are worked out when drawn, so redo them each time the page opens.
            tabTransfers.VisibleChanged += (_, _) =>
            {
                if (!tabTransfers.Visible) return;
                RefreshActiveList();
                RefreshTransferHistoryList();
            };

            // Prime the in-memory tail from disk. Fire-and-forget so tab construction
            // isn't blocked on I/O; RefreshTransferHistoryList paints once loaded.
            _ = LoadTransferHistoryFromDiskAsync();

            // Every appender (mount stats poller + RcloneJobService for transfer/
            // scheduled runs) now fires this event; the tab prepends the rows so
            // History updates live regardless of who wrote them. Without this,
            // job-produced rows landed on disk but the UI didn't notice until the
            // next app restart.
            TransferHistoryService.EntriesAppended += OnHistoryEntriesAppended;
            Disposed += (_, _) => TransferHistoryService.EntriesAppended -= OnHistoryEntriesAppended;
        }

        private enum TransferFilter { All, Running, Failed, Finished }
        private TransferFilter transferFilter;
        private Label? transferSummary;
        private Button? btnNewTransfer;
        private Panel? transferBody;
        private Panel? queueHost;
        private Panel? historyBlock;

        // For the side bar: raised on the UI thread when a count changes.
        internal event Action? TransfersChanged;
        private (int Running, int Waiting, int Failed) transferCounts;

        // Failed job runs of today, plus each file a drive failed to move today. A failed job's own
        // history row is not counted again.
        internal int FailedTodayCount
        {
            get
            {
                static bool Today(DateTime utc) => utc.ToLocalTime().Date == DateTime.Today;
                var runs = jobQueue?.Snapshot().Count(r => r.State == JobRunState.Failed && r.FinishedUtc is { } t && Today(t)) ?? 0;
                return runs + transferHistory
                    .Where(h => h.Job.Length == 0 && h.Error.Length > 0 && Today(h.CompletedAtUtc))
                    .Select(h => (h.RemoteName, h.FileName)).Distinct().Count();
            }
        }

        private void ShowTransferSummary()
        {
            var runs = jobQueue?.Snapshot() ?? Array.Empty<JobRun>();
            var counts = (Running: runs.Count(r => r.State == JobRunState.Running),
                Waiting: runs.Count(r => r.State == JobRunState.Queued), Failed: FailedTodayCount);
            if (transferSummary is not null)
                transferSummary.Text = $"{counts.Running} running · {counts.Waiting} waiting · {counts.Failed} failed today";
            if (btnNewTransfer is not null) btnNewTransfer.Enabled = jobService is not null && remotes.Count > 0;
            if (counts == transferCounts) return;
            transferCounts = counts;
            TransfersChanged?.Invoke();
        }

        private void OpenNewTransfer()
        {
            if (jobService is null || remotes.Count == 0) return; // the button is off then
            NewTransferDialog(remotes[0].Name, "", TransferOperation.Copy, UpsertJob).Show(this);
        }

        // From Width, not ClientSize: the same whether or not the scrollbar shows yet.
        private int CardWidth() => Math.Max(300, queueFlow!.Width - SystemInformation.VerticalScrollBarWidth);

        // The cards take what they need and leave the table a few rows.
        private void FitTransferCards()
        {
            if (queueHost is null || queueFlow is null || queueEmpty is null || historyBlock is null || transferBody is null || historyList is null) return;
            var fill = transferFilter == TransferFilter.Running;
            historyBlock.Visible = !fill;
            queueHost.Dock = fill ? DockStyle.Fill : DockStyle.Top;
            if (fill) return;
            var cards = queueFlow.Controls.Cast<Control>().Sum(c => c.Height + c.Margin.Vertical);
            if (cards == 0) cards = 4 * TextRenderer.MeasureText("Ag", queueEmpty.Font).Height;
            // The two headings and two to five rows.
            var table = 2 * (historyHeader?.Height ?? 0) + Math.Clamp(historyList.Items.Count, 2, 5) * historyList.ItemHeight;
            queueHost.Height = Math.Min(cards, Math.Max(transferBody.Height / 3, transferBody.Height - table));
            queueHost.PerformLayout(); // set while the page is first laid out, the height does not reach the list
        }

        private void OnHistoryEntriesAppended(IReadOnlyList<TransferHistoryEntry> entries)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                // Newest first: prepend in reverse so the last entry written ends
                // up at index 0.
                for (var i = entries.Count - 1; i >= 0; i--)
                    transferHistory.Insert(0, entries[i]);
                if (transferHistory.Count > TransferHistoryDisplayCap)
                    transferHistory.RemoveRange(TransferHistoryDisplayCap, transferHistory.Count - TransferHistoryDisplayCap);
                RefreshTransferHistoryList();
            }));
        }

        // Brings the JOBS list in line with `jobs`. Rows are kept by job, so a finished run's refresh
        // never takes the focus away from one.
        private void RefreshJobsList()
        {
            UpdateNavBadges();
            if (jobsFlow is null || jobsEmpty is null) return;
            jobsFlow.SuspendLayout();
            var spare = jobsFlow.Controls.OfType<JobRow>().ToList();

            var any = jobs.Count > 0;
            jobsEmpty.Visible = !any;
            jobsFlow.Visible = any;

            var w = jobsFlow.ClientSize.Width;
            for (var i = 0; i < jobs.Count; i++)
            {
                var row = spare.Find(r => r.Job.Id == jobs[i].Id);
                if (row is null)
                {
                    var added = row = new JobRow { Margin = new Padding(0, 0, 0, 2) };
                    added.RunRequested    += (_, _) => RunSavedJob(added.Job);
                    added.EditRequested   += (_, _) => EditSavedJob(added.Job);
                    added.DeleteRequested += async (_, _) => await DeleteSavedJobAsync(added.Job);
                    jobsFlow.Controls.Add(added);
                }
                else spare.Remove(row);
                row.Width = w > 0 ? w : 400;
                row.Bind(jobs[i]);
                jobsFlow.Controls.SetChildIndex(row, i);
                row.TabIndex = i;
            }
            foreach (var gone in spare) gone.Dispose();
            jobsFlow.ResumeLayout();
            RefreshAccounts(); // "used by N jobs" and the account's job lines
        }

        private void OpenNewJobDialog()
        {
            if (jobService is null || remotes.Count == 0)
            {
                MessageBox.Show(this, "You need at least one account before you can create a job.", "New job", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Default source = first remote's root. User can pick another dest and
            // rename freely in the dialog.
            var seedSource = remotes[0].Name;
            NewTransferDialog(seedSource, "", TransferOperation.Copy, UpsertJob).Show(this);
        }

        private void RunSavedJob(TransferJob job)
        {
            if (jobService is null) return;
            // One dialog per job: an older one would credit its run to settings saved in a newer one.
            if (OpenDialogFor(job.Id) is { } open)
            {
                open.Activate();
                return;
            }
            NewTransferDialog(job.SourceRemote, job.SourcePath, ParseOp(job.Operation), UpsertJob, job).Show(this);
        }

        private TransferDialog? OpenDialogFor(string jobId) =>
            OwnedForms.OfType<TransferDialog>().FirstOrDefault(d => d.JobId == jobId);

        // The one place a TransferDialog is built, so every entry point passes the same state.
        private TransferDialog NewTransferDialog(string sourceRemote, string sourcePath, TransferOperation op,
            Action<TransferJob>? save = null, TransferJob? job = null) =>
            new(remotes, EnqueueJobRun, sourceRemote, sourcePath, op, save, job, remoteListRead);

        // Bridge from the dialog to the queue. Kept as a method (rather than
        // a lambda at the call site) so all three dialog entry points route
        // through one place — matters for future auditing / logging.
        private void EnqueueJobRun(JobSpec spec, string displayName, string jobId)
        {
            if (jobQueue is null) return;
            jobQueue.Enqueue(spec, displayName, jobId);
        }

        // Fired by JobQueueService whenever anything about the runs list
        // changes — a new enqueue, a state flip, a progress push, a removal.
        // Marshalled to the UI thread because the queue fires from whatever
        // background thread ran the completion.
        private void OnJobQueueChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    RefreshActiveList();
                    RefreshJobLines(); // "Running now" or "Waiting"
                    UpdatePowerGuard();
                }));
            }
            catch (InvalidOperationException) { /* handle disposed mid-invoke */ }
        }

        // One tray balloon per failed run (scheduled, queued from a dialog, or retried), via
        // Notify so the Notifications toggle applies. Runs are marked seen even when the toggle
        // is off, so switching it on later does not replay old failures.
        private readonly HashSet<string> failureNotified = new(StringComparer.Ordinal);
        // Takes the run from RunFinished, like SaveLastRun.
        private void NotifyFailure(Models.JobRun run)
        {
            if (run.State != Models.JobRunState.Failed || !failureNotified.Add(run.Id)) return;
            var why = TransferCard.SafeError(run.LastError ?? run.Outcome ?? "unknown error", 150);
            Notify("Transfer job failed", $"{run.DisplayName}: {why}", ToolTipIcon.Error, 8000);
        }

        private readonly HashSet<string> lastRunRecorded = new(StringComparer.Ordinal);
        // Takes the run from RunFinished: a Snapshot() read later may have trimmed it already.
        private void SaveLastRun(Models.JobRun run)
        {
            if (!RecordLastRuns(jobs, new[] { run }, lastRunRecorded)) return;
            _ = SaveSettingsAsync();
            RefreshJobsList();
        }

        // After a job ends: record it on its saved job, report a failure, and make any mount of the
        // remote it wrote to re-list that folder (vfs/refresh), so new files show up without waiting
        // for the long dir-cache to expire.
        // Runs on the UI thread because `mounts` is only touched there.
        private void OnJobRunFinished(JobRun run)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    SaveLastRun(run);
                    NotifyFailure(run);
                    _ = RefreshMountsAfterJobAsync(run);
                }));
            }
            catch (InvalidOperationException) { /* handle disposed mid-invoke */ }
        }

        private async Task RefreshMountsAfterJobAsync(JobRun run)
        {
            if (mountService is null) return;
            foreach (var (mount, dir) in VfsRefresher.Targets(run.Spec, mounts.ToArray()))
            {
                if (mountService.GetRcPort(mount) is not int port) continue;
                try { await VfsRefresher.RefreshAsync(port, dir); }
                catch (Exception ex) { activityLog.Warn($"Could not refresh mount {mount.DriveLetter} after job '{run.DisplayName}': {ex.Message}"); }
            }
        }

        // Rebuild the cards from the queue snapshot and the stats poller's list. Called from both the
        // queue's RunsChanged event and each stats tick. Reconciles in place, so a card keeps its
        // focus and its progress bar does not flash.
        private void RefreshActiveList()
        {
            ShowTransferSummary();
            if (queueFlow is null || queueEmpty is null) return;
            var snap = jobQueue?.Snapshot() ?? Array.Empty<JobRun>();
            var drives = lastTransfers ?? Array.Empty<TransferInfo>();
            var show = transferFilter;

            // Key is stable per logical card (JobRun.Id or drive+filename).
            var desired = new List<(string Key, object Item)>();
            void Section(string name, IReadOnlyList<(string, object)> cards)
            {
                if (cards.Count == 0) return;
                desired.Add(("section:" + name, $"{name}  {cards.Count}"));
                desired.AddRange(cards);
            }
            IEnumerable<(string, object)> Runs(params JobRunState[] states) =>
                snap.Where(r => states.Contains(r.State)).Select(r => ($"job:{r.Id}", (object)r));
            IReadOnlyList<(string, object)> Newest(params JobRunState[] states) =>
                Runs(states).OrderByDescending(c => ((JobRun)c.Item2).FinishedUtc).ToList();

            if (show is TransferFilter.All or TransferFilter.Failed)
                Section("Needs attention", Newest(JobRunState.Failed));
            if (show is TransferFilter.All or TransferFilter.Running)
                Section("Now", Runs(JobRunState.Running)
                    .Concat(drives.Select(t => ($"mnt:{t.DriveLetter}:{t.FileName}", (object)t)))
                    .Concat(Runs(JobRunState.Queued)).ToList());
            if (show is TransferFilter.All or TransferFilter.Finished)
                Section("Finished", Newest(JobRunState.Completed, JobRunState.Cancelled));

            queueEmpty.Text = jobService is null ? "Install or locate rclone in Settings to start a transfer."
                : remotes.Count == 0 ? "Add an account first. Then you can start a transfer."
                : show == TransferFilter.Failed ? "No failed jobs."
                : show == TransferFilter.Finished ? "No finished jobs."
                : "Nothing is moving now.";
            queueEmpty.Visible = desired.Count == 0;
            queueFlow.Visible = desired.Count > 0;

            var waitingFor = snap.FirstOrDefault(r => r.State == JobRunState.Running)?.DisplayName;
            queueFlow.SuspendLayout();
            try
            {
                var existing = new Dictionary<string, Control>(StringComparer.Ordinal);
                foreach (Control c in queueFlow.Controls)
                    if (c.Tag is string k) existing[k] = c;

                var width = CardWidth();
                for (var i = 0; i < desired.Count; i++)
                {
                    var (key, item) = desired[i];
                    if (!existing.Remove(key, out var control))
                    {
                        control = item switch
                        {
                            JobRun run => BuildQueueRow(run),
                            TransferInfo t => BuildMountRow(t),
                            _ => new Label
                            {
                                AutoSize = true,
                                Font = new Font(Font.FontFamily, 8.75f, FontStyle.Bold),
                                ForeColor = Theme.TextSecondary,
                                Margin = new Padding(0, 8, 0, 6),
                            },
                        };
                        control.Tag = key;
                        queueFlow.Controls.Add(control);
                    }
                    if (control is TransferCard)
                    {
                        control.Margin = new Padding(0, 0, 0, 2);
                        control.Width = width;
                    }
                    switch (item)
                    {
                        case JobRun run: ((QueueRow)control).Bind(run, waitingFor); break;
                        case TransferInfo t: ((MountActivityRow)control).Bind(t); break;
                        default: control.Text = (string)item; break;
                    }
                    if (queueFlow.Controls.GetChildIndex(control) != i)
                        queueFlow.Controls.SetChildIndex(control, i);
                    control.TabIndex = i; // Tab follows what is on screen, not the order cards appeared
                }

                foreach (var gone in existing.Values)
                {
                    queueFlow.Controls.Remove(gone);
                    gone.Dispose();
                }
            }
            finally
            {
                queueFlow.ResumeLayout();
            }
            FitTransferCards();
        }

        private QueueRow BuildQueueRow(JobRun r)
        {
            var row = new QueueRow();
            row.CancelRequested += (_, _) => jobQueue?.Cancel(r.Id);
            row.RetryRequested  += (_, _) => jobQueue?.Retry(r.Id);
            row.RemoveRequested += (_, _) => jobQueue?.Remove(r.Id);
            row.DetailsRequested += (_, _) =>
            {
                using var box = new MountLogForm("Transfer failed", r.DisplayName, QueueRow.FailureDetails(r));
                box.ShowDialog(this);
            };
            return row;
        }

        private MountActivityRow BuildMountRow(TransferInfo t)
        {
            var row = new MountActivityRow();
            row.UnmountRequested     += (_, _) => UnmountByDriveLetter(t.DriveLetter);
            row.CopyLocallyRequested += (_, _) => KeepCopyDialog(row.Transfer)?.Show(this);
            return row;
        }

        // Coarse "cancel" for mount VFS reads: unmount the whole drive letter
        // that owns this row. Confirms first — this kills every read/write on
        // that mount, not just the one the user clicked. Uses the graceful
        // UnmountAsync path (flushes VFS cache) rather than Stop-Process.
        private async void UnmountByDriveLetter(string driveLetter)
        {
            if (mountService is null || string.IsNullOrEmpty(driveLetter)) return;
            var mount = mounts.Find(m => string.Equals(m.DriveLetter, driveLetter, StringComparison.OrdinalIgnoreCase));
            if (mount is null) return;

            var res = MessageBox.Show(this,
                $"Disconnect {driveLetter}?\n\n"
                + $"This stops EVERY file read/write currently flowing through {driveLetter}, "
                + $"not just this one row. Apps with files open on {driveLetter} will see I/O errors.",
                "Disconnect drive", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (res != DialogResult.Yes) return;
            if (!await UploadsGuardAsync(new[] { mount }, "Disconnect", interactive: true)) return;
            KeepUnmounted(mount);

            try
            {
                await mountService.UnmountAsync(mount);
                activityLog.Info($"Drive {driveLetter} disconnected (from Transfers).");
            }
            catch (Exception ex)
            {
                activityLog.Error($"Disconnect {driveLetter} failed: {ex.Message}");
                MessageBox.Show(this, "Could not disconnect: " + ex.Message, "Disconnect drive", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // The transfer dialog set to copy one file a drive is reading into this PC's Downloads.
        private TransferDialog? KeepCopyDialog(TransferInfo t)
        {
            if (string.IsNullOrEmpty(t.FileName)) return null;
            // rclone names the file from the drive's root, which may be a folder of the account.
            var root = mounts.Find(m => string.Equals(m.DriveLetter, t.DriveLetter, StringComparison.OrdinalIgnoreCase))?.RemotePath?.Trim('/') ?? "";
            var dialog = NewTransferDialog(t.RemoteName, root.Length == 0 ? t.FileName : $"{root}/{t.FileName}", TransferOperation.Copy);
            dialog.CopyToThisPc(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
            return dialog;
        }

        private void EditSavedJob(TransferJob job) => RunSavedJob(job);

        // Set by tests: the real confirmation box is modal.
        private Func<string, DialogResult>? confirmJobDelete = null;

        private async System.Threading.Tasks.Task DeleteSavedJobAsync(TransferJob job)
        {
            var open = OpenDialogFor(job.Id);
            var message = $"Delete saved job '{(string.IsNullOrWhiteSpace(job.Name) ? "(unnamed)" : job.Name)}'?"
                + (open is null ? "" : "\nIts open window will close and unsaved changes there are lost.")
                + (jobQueue?.Snapshot().Any(r => r.JobId == job.Id && r.IsActive) == true
                    ? "\nIts queued or running transfer will be cancelled." : "");
            if ((confirmJobDelete?.Invoke(message) ?? ConfirmDialog.Show(this, "Delete job", message)) != DialogResult.Yes)
                return;
            open?.Close(); // left open, its Update button would add the job back
            jobs.RemoveAll(j => j.Id == job.Id);
            jobQueue?.CancelJob(job.Id); // asked again here: a run may have been queued while the box was up
            await SaveSettingsAsync();
            RefreshJobsList();
        }

        // Insert-or-replace by Id. Called by TransferDialog via saveCallback on an
        // explicit Save / Update click.
        private void UpsertJob(TransferJob incoming)
        {
            UpsertInto(jobs, incoming);
            _ = SaveSettingsAsync();
            RefreshJobsList();
        }

        // Copies each finished run's time and outcome onto its saved job, once per run. Covers manual,
        // retried and scheduled runs; InFlight stays with the scheduler (CompleteRun).
        internal static bool RecordLastRuns(List<TransferJob> jobs, IReadOnlyList<Models.JobRun> runs, HashSet<string> seen)
        {
            var changed = false;
            foreach (var run in runs)
            {
                // No StartedUtc: removed from the queue before it ran.
                if (!run.IsTerminal || run.StartedUtc is null || run.FinishedUtc is not { } done) continue;
                if (run.Outcome is not { } outcome || !seen.Add(run.Id)) continue;
                var job = jobs.Find(j => j.Id == run.JobId);
                if (job is null || job.LastRunUtc >= done) continue;
                job.LastRunUtc = done;
                job.LastResultKind = outcome;
                changed = true;
            }
            return changed;
        }

        internal static void UpsertInto(List<TransferJob> jobs, TransferJob incoming)
        {
            var idx = jobs.FindIndex(j => j.Id == incoming.Id);
            if (idx < 0) { jobs.Add(incoming); return; }
            // The dialog only knows the editable fields; keep the run history and the schedule
            // watermark, or editing a job would make it fire again today. A run still in progress
            // is recorded on the new object by CompleteRun.
            var old = jobs[idx];
            incoming.LastScheduledFireUtc = old.LastScheduledFireUtc;
            // A changed "every Nh" restarts its clock (AnchorIfNew, no run): counting from an old
            // daily stamp could start a sync or move within 30 s of saving.
            if (incoming.Schedule != old.Schedule && Schedule.TryParse(incoming.Schedule, out var s, out _) && s is { IsInterval: true })
                incoming.LastScheduledFireUtc = null;
            // A job stopped by a deleted remote restarts its schedule now: catching up on a missed
            // time could start a sync or move the moment it is saved.
            if (old.DeletedRemote() is not null && incoming.DeletedRemote() is null)
                incoming.LastScheduledFireUtc = DateTime.UtcNow;
            incoming.LastRunUtc = old.LastRunUtc;
            incoming.LastResultKind = old.LastResultKind;
            incoming.InFlight = old.InFlight;
            incoming.InFlightStartedUtc = old.InFlightStartedUtc;
            jobs[idx] = incoming;
        }

        private static TransferOperation ParseOp(string s) => s switch
        {
            "Sync" => TransferOperation.Sync,
            "Move" => TransferOperation.Move,
            "Check" => TransferOperation.Check,
            "CryptCheck" => TransferOperation.CryptCheck,
            "Bisync" => TransferOperation.Bisync,
            _ => TransferOperation.Copy,
        };

        private async Task LoadTransferHistoryFromDiskAsync()
        {
            var recent = await TransferHistoryService.ReadRecentAsync(TransferHistoryDisplayCap);
            if (IsDisposed) return;
            if (IsHandleCreated)
                BeginInvoke(new Action(() =>
                {
                    transferHistory.Clear();
                    transferHistory.AddRange(recent);
                    RefreshTransferHistoryList();
                }));
        }

        private void RefreshTransferHistoryList()
        {
            ShowTransferSummary(); // a drive's failed file counts too
            if (historyList is null || historyEmpty is null || historyHeader is null) return;
            var shown = transferHistory.Where(e => transferFilter switch
            {
                TransferFilter.Failed => e.Error.Length > 0,
                TransferFilter.Finished => true,
                _ => e.CompletedAtUtc.ToLocalTime().Date == DateTime.Today,
            }).ToArray();
            (historyHeader.Text, historyEmpty.Text) = transferFilter switch
            {
                TransferFilter.Failed => ("Failed files", "No failed files."),
                TransferFilter.Finished => ("History", "No finished files yet."),
                _ => ("Today", "Nothing finished today. Finished shows earlier files."),
            };
            historyEmpty.Visible = shown.Length == 0;
            historyList.Visible = shown.Length > 0;
            // Refilled whole, so put the chosen entry and the scroll position back.
            var selected = historyList.SelectedItem;
            var top = historyList.TopIndex;
            historyList.BeginUpdate();
            historyList.Items.Clear();
            historyList.Items.AddRange(shown);
            if (selected is not null) historyList.SelectedItem = selected;
            if (top < historyList.Items.Count) historyList.TopIndex = top;
            historyList.EndUpdate();
            FitTransferCards(); // the table's share follows its row count
        }

        private const TextFormatFlags CellText = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis
            | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

        // Time, File, Drive or job, Size, Result. File takes what the others leave.
        private static Rectangle[] HistoryColumns(Rectangle row, Font font)
        {
            int Fit(string widest) => TextRenderer.MeasureText(widest, font).Width + 12;
            int time = Fit("Dec 28 00:00"), size = Fit("999.9 MB"), result = Fit("✓ Downloaded · 59m 59s");
            var source = row.Width / 5;
            var file = Math.Max(80, row.Width - time - source - size - result - 10);
            var x = row.X + 10;
            return new[] { time, file, source, size, result }.Select(w =>
            {
                var cell = new Rectangle(x, row.Y, w - 8, row.Height);
                x += w;
                return cell;
            }).ToArray();
        }

        private static string HistorySource(TransferHistoryEntry t) =>
            t.Job.Length > 0 ? t.Job : $"{t.DriveLetter} {t.RemoteName}".Trim();

        private void HistoryList_DrawItem(object? sender, DrawItemEventArgs e)
        {
            if (sender is not ListBox list || e.Index < 0 || list.Items[e.Index] is not TransferHistoryEntry t) return;
            var selected = (e.State & DrawItemState.Selected) != 0;
            var failed = t.Error.Length > 0;
            var fg = selected ? Theme.TextOnAccent : Theme.TextPrimary;
            var sub = selected ? Theme.TextOnAccent : Theme.TextSecondary;
            var mark = selected ? Theme.TextOnAccent : failed ? Theme.Critical : Theme.Good;

            using (var b = new SolidBrush(selected ? Theme.AccentFill : Theme.SurfaceRaised))
                e.Graphics.FillRectangle(b, e.Bounds);
            using (var pen = new Pen(Theme.BorderSubtle))
                e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);

            var arrow = t.Direction switch { "up" => "↑", "down" => "↓", _ => "•" };
            var done = t.Direction switch { "up" => "Uploaded", "down" => "Downloaded", "del" => "Deleted", _ => "Done" };
            if (t.DurationMs is long ms && ms >= 1000) done += " · " + FormatDuration(ms / 1000.0);
            var texts = new (string Text, Color Colour)[]
            {
                (FormatHistoryTime(t.CompletedAtUtc), sub),
                ($"{arrow} {(t.FileName.Length == 0 ? "(unnamed)" : t.FileName)}", fg),
                (HistorySource(t), sub),
                (FormatBytes(t.SizeBytes), sub),
                (failed ? "✕ Failed: " + TransferCard.SafeError(t.Error) : "✓ " + done, mark),
            };
            var cells = HistoryColumns(e.Bounds, list.Font);
            for (var i = 0; i < cells.Length; i++)
                TextRenderer.DrawText(e.Graphics, texts[i].Text, list.Font, cells[i], texts[i].Colour, CellText);
            e.DrawFocusRectangle();
        }

        private static string DescribeHistoryEntry(TransferHistoryEntry t)
        {
            var name = string.IsNullOrEmpty(t.FileName) ? "(unnamed)" : t.FileName;
            var direction = t.Direction switch { "up" => "upload", "down" => "download", _ => "transfer" };
            var text = $"{name}, {direction}, {FormatBytes(t.SizeBytes)}, {FormatHistoryTime(t.CompletedAtUtc)}";
            if (HistorySource(t) is { Length: > 0 } source) text += ", " + source;
            return string.IsNullOrEmpty(t.Error) ? text : $"{text}, failed: {TransferCard.SafeError(t.Error)}";
        }

        private static string FormatHistoryTime(DateTime completedUtc)
        {
            var local = completedUtc.ToLocalTime();
            return local.ToString(local.Date == DateTime.Today ? "HH:mm" : "MMM d HH:mm");
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "?";
            string[] u = { "B", "KB", "MB", "GB", "TB" };
            var i = 0;
            double v = bytes;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v >= 100 ? $"{v:F0} {u[i]}" : $"{v:F1} {u[i]}";
        }

        private static string FormatDuration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "—";
            var s = (int)seconds;
            if (s < 60) return $"{s}s";
            if (s < 3600) return $"{s / 60}m {s % 60}s";
            return $"{s / 3600}h {(s % 3600) / 60}m";
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // Setup-only dialog now. The user picks op / paths / options, optionally
    // Saves the job template, and clicks Start — which enqueues the run onto
    // the JobQueueService and closes. The old modeless in-dialog progress /
    // dry-run report pane is gone; live state is watched on the Transfers tab
    // QUEUE panel instead.
    public sealed class TransferDialog : Form
    {
        private IReadOnlyList<RcloneRemote> remotes; // replaced only by RenameRemote
        // (spec, displayName, jobId). Nullable — a caller that hides Start
        // (e.g. an edit-only flow) can pass null.
        private readonly Action<JobSpec, string, string>? enqueueCallback;

        // Setup controls.
        private readonly ThemedDropDown cbSourceRemote;
        private readonly TextBox txtSourcePath;
        private readonly Button btnSourceBrowse;
        private readonly Button btnDestBrowse;
        private readonly TextBox txtName;

        // Sentinel used in the source/dest remote dropdowns to mean "no remote —
        // path is a plain local filesystem path". rclone treats a path without a
        // "name:" prefix as local, so we emit just the path in that case.
        private const int LocalRemoteIndex = 0;
        private readonly ThemedDropDown cbOp;
        private readonly ThemedDropDown cbDestRemote;
        private readonly TextBox txtDestPath;
        private readonly CheckBox chkDryRun;
        private readonly CheckBox chkServerSide;
        private readonly CheckBox chkOneWay;
        private readonly CheckBox chkSizeOnly;
        private readonly Label lblConflict;
        private readonly ThemedDropDown cbConflict;
        private readonly CheckBox chkCheckAccess;
        private readonly Label lblMaxDelete;
        private readonly TextBox txtMaxDelete;
        private readonly Button btnFilters;
        private readonly Label lblFiltersSummary;
        private readonly Label lblBwLabel;
        private readonly TextBox txtBwLimit;
        // The schedule picker (see InitSchedule): choices only, so nothing typed can be wrong.
        private readonly FlowLayoutPanel scheduleBox = new();
        private readonly ThemedDropDown cbRuns = new() { Width = 150, AccessibleName = "Runs" };
        private readonly NumericUpDown nudHours = new() { Minimum = 1, Maximum = 168, Value = 6, Width = 64, AccessibleName = "Hours between runs" };
        private readonly Label lblHours = new() { Text = "hours", AutoSize = true };
        private readonly Label lblAt = new() { Text = "at", AutoSize = true };
        private readonly ThemedDropDown cbHour = new() { Width = 56, AccessibleName = "Hour" };
        private readonly Label lblColon = new() { Text = ":", AutoSize = true };
        private readonly ThemedDropDown cbMinute = new() { Width = 56, AccessibleName = "Minute" };
        private readonly FlowLayoutPanel panelHours = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        private readonly FlowLayoutPanel panelTime = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        private readonly FlowLayoutPanel flowDays = new();
        private readonly CheckBox[] chkDays = new CheckBox[7]; // Monday first
        private readonly Label lblScheduleSummary = new() { AutoSize = true, UseMnemonic = false };
        private readonly Label lblScheduleNote = new() { AutoSize = true, UseMnemonic = false };
        private readonly TransferJob? scheduleJob; // the saved job, if any: its schedule text is kept until the picker is used
        private bool scheduleEdited;
        private readonly TextBox txtExtraFlags;
        private FilterRules filters = new();
        // Names this dialog was opened with; shown when one of them is not in the remote list.
        private string seedSourceName;
        private string seedDestName;
        private readonly bool remoteListRead; // false: a name not in `remotes` may still be configured
        private readonly Label lblMissingRemote;
        private readonly Button btnSave;
        private readonly Button btnStart;
        private readonly Button btnInitialise;
        private readonly Button btnCancel;

        // Optional persistence hook. When non-null, the Save button is enabled and
        // the caller (MainForm) writes the job into AppSettings.Jobs.
        private readonly Action<TransferJob>? saveCallback;
        // Optional identity carried over when the dialog was opened from an existing
        // saved job — used so Save updates the same record instead of creating a
        // duplicate, and so the enqueued run reports back with the right JobId.
        private string? editingJobId;
        internal string? JobId => editingJobId;
        internal IEnumerable<string> ExtraFlags => RcloneMountService.SplitFlags(txtExtraFlags.Text ?? "");
        // InputSnapshot() as of the last load or Save; a run is credited to the job only while it still matches.
        private object? savedInputs;

        public TransferDialog(
            IReadOnlyList<RcloneRemote> remotes,
            Action<JobSpec, string, string>? enqueueCallback,
            string sourceRemote,
            string sourcePath,
            TransferOperation preselectedOp = TransferOperation.Copy,
            Action<TransferJob>? saveCallback = null,
            TransferJob? existingJob = null,
            bool remoteListRead = true)
        {
            // A remote defined only by environment variables is not in the app's list, yet rclone has it.
            remotes = RcloneRemote.WithEnvironmentRemotes(remotes, existingJob?.SourceRemote ?? sourceRemote, existingJob?.DestRemote);
            this.remotes = remotes;
            this.remoteListRead = remoteListRead;
            this.enqueueCallback = enqueueCallback;
            this.saveCallback = saveCallback;
            this.editingJobId = existingJob?.Id;
            scheduleJob = existingJob;

            Icon = AppIcon.Get();
            Text = existingJob is null ? "Transfer" : $"Transfer — {existingJob.Name}";
            ClientSize = new Size(560, 501); // the height follows the content: LayoutBottom
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            if (existingJob is not null)
            {
                filters = new FilterRules
                {
                    PatternsText = existingJob.FilterPatterns,
                    MinSize = existingJob.FilterMinSize,
                    MaxSize = existingJob.FilterMaxSize,
                    MinAge = existingJob.FilterMinAge,
                    MaxAge = existingJob.FilterMaxAge,
                };
            }

            var lblName = new Label { Text = "Name:", Location = new Point(16, 22), AutoSize = true, Font = BoldFont() };
            txtName = new TextBox
            {
                Location = new Point(140, 19),
                Width = 400,
                Text = existingJob?.Name ?? "",
                PlaceholderText = "Optional — required if you want to Save this job",
            };

            var lblSource = new Label { Text = "Source:", Location = new Point(16, 55), AutoSize = true, Font = BoldFont() };
            cbSourceRemote = new ThemedDropDown { Location = new Point(140, 52), Width = 200 };
            cbSourceRemote.AddItem("(Local disk)");
            foreach (var r in remotes)
                cbSourceRemote.AddItem(RemoteItem(r));
            seedSourceName = existingJob?.SourceRemote ?? sourceRemote ?? "";
            cbSourceRemote.SelectedIndex = IndexOfRemote(seedSourceName);

            var lblSourcePath = new Label { Text = "Source path:", Location = new Point(16, 91), AutoSize = true };
            txtSourcePath = new TextBox
            {
                Location = new Point(140, 88),
                Width = 366,
                Text = existingJob?.SourcePath ?? sourcePath ?? "",
            };
            btnSourceBrowse = new Button { Text = "…", Location = new Point(510, 87), Size = new Size(30, 24), Visible = false };
            btnSourceBrowse.Click += (_, _) => PickLocalFolder(txtSourcePath);

            var lblOp = new Label { Text = "Operation:", Location = new Point(16, 127), AutoSize = true, Font = BoldFont() };
            cbOp = new ThemedDropDown { Location = new Point(140, 124), Width = 260 };
            cbOp.AddItems(new object[]
            {
                "Copy — non-destructive",
                "Sync — mirror source to dest",
                "Move — copy then delete source",
                "Check — verify source vs dest (read-only)",
                "Cryptcheck — verify crypt vs plain (read-only)",
                "Bisync — two-way sync (needs initialise)",
            });
            cbOp.SelectedIndex = existingJob?.Operation switch
            {
                "Sync" => 1,
                "Move" => 2,
                "Check" => 3,
                "CryptCheck" => 4,
                "Bisync" => 5,
                "Copy" => 0,
                _ => preselectedOp switch
                {
                    TransferOperation.Sync => 1,
                    TransferOperation.Move => 2,
                    TransferOperation.Check => 3,
                    TransferOperation.CryptCheck => 4,
                    TransferOperation.Bisync => 5,
                    _ => 0,
                },
            };

            var lblDest = new Label { Text = "Destination:", Location = new Point(16, 165), AutoSize = true, Font = BoldFont() };
            cbDestRemote = new ThemedDropDown { Location = new Point(140, 162), Width = 200 };
            cbDestRemote.AddItem("(Local disk)");
            foreach (var r in remotes)
                cbDestRemote.AddItem(RemoteItem(r));
            seedDestName = existingJob?.DestRemote ?? "";
            // A new job: the first account that is not the source, else this PC (index 0, so -1 + 1).
            cbDestRemote.SelectedIndex = existingJob is not null ? IndexOfRemote(seedDestName)
                : remotes.ToList().FindIndex(r => r.Name != seedSourceName) + 1;

            var lblDestPath = new Label { Text = "Dest path:", Location = new Point(16, 201), AutoSize = true };
            txtDestPath = new TextBox { Location = new Point(140, 198), Width = 366, Text = existingJob?.DestPath ?? "" };
            btnDestBrowse = new Button { Text = "…", Location = new Point(510, 197), Size = new Size(30, 24), Visible = false };
            btnDestBrowse.Click += (_, _) => PickLocalFolder(txtDestPath);

            chkDryRun = new CheckBox { Text = "Dry-run (log what would happen, don't touch files)", Location = new Point(140, 234), AutoSize = true, Checked = existingJob?.DryRun ?? true };
            chkServerSide = new CheckBox { Text = "Try server-side transfer across accounts (--server-side-across-configs)", Location = new Point(140, 259), AutoSize = true, Checked = existingJob?.ServerSideAcrossConfigs ?? false };
            chkOneWay   = new CheckBox { Text = "One-way (ignore files present only on destination)", Location = new Point(140, 234), AutoSize = true, Checked = existingJob?.OneWay ?? false, Visible = false };
            chkSizeOnly = new CheckBox { Text = "Size only (skip hashing — faster, less strict)", Location = new Point(140, 259), AutoSize = true, Checked = existingJob?.SizeOnly ?? false, Visible = false };

            lblConflict = new Label { Text = "Conflict resolve:", Location = new Point(140, 262), AutoSize = true, Visible = false };
            cbConflict = new ThemedDropDown { Location = new Point(250, 259), Width = 130, Visible = false };
            cbConflict.AddItems(new object[] { "none", "newer", "older", "larger", "smaller" });
            cbConflict.SelectedIndex = (existingJob?.ConflictResolve ?? "") switch
            {
                "newer" => 1, "older" => 2, "larger" => 3, "smaller" => 4, _ => 0,
            };
            chkCheckAccess = new CheckBox { Text = "Require RCLONE_TEST marker on both sides (--check-access)", Location = new Point(140, 234), AutoSize = true, Checked = existingJob?.CheckAccess ?? false, Visible = false };
            lblMaxDelete = new Label { Text = "Max delete %:", Location = new Point(395, 262), AutoSize = true, Visible = false };
            txtMaxDelete = new TextBox
            {
                Location = new Point(485, 259),
                Width = 55,
                Text = (existingJob?.MaxDeletePct ?? 0) > 0 ? existingJob!.MaxDeletePct.ToString() : "",
                PlaceholderText = "50",
                Visible = false,
            };

            lblFiltersSummary = new Label
            {
                UseMnemonic = false,
                Text = filters.Summarise(),
                Location = new Point(115, 291),
                Size = new Size(430, 18),
                AutoEllipsis = true,
                ForeColor = Theme.TextSecondary,
            };
            btnFilters = new Button { Text = "Filters…", Location = new Point(16, 286), Size = new Size(90, 26) };
            btnFilters.Click += (_, _) =>
            {
                using var dlg = new FilterEditorDialog(filters);
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    filters = dlg.Result;
                    lblFiltersSummary.Text = filters.Summarise();
                }
            };

            lblBwLabel = new Label { Text = "Bandwidth:", Location = new Point(16, 324), AutoSize = true };
            txtBwLimit = new TextBox
            {
                Location = new Point(95, 321),
                Width = 130,
                Text = existingJob?.BwLimit ?? "",
                PlaceholderText = "e.g. 10M",
            };
            var lblExtraFlags = new Label { Text = "Extra rclone flags:", Location = new Point(16, 360), AutoSize = true };
            txtExtraFlags = new TextBox
            {
                Location = new Point(140, 357),
                Width = 400,
                Text = existingJob?.ExtraFlags ?? "",
                PlaceholderText = "e.g. --fast-list --transfers 8",
            };

            // Two lines per missing side; the ellipsis tooltip covers longer names.
            lblMissingRemote = new Label { Size = new Size(524, 68), AutoEllipsis = true, UseMnemonic = false };

            btnSave = new Button
            {
                Text = existingJob is null ? "Save" : "Update",
                Location = new Point(16, 456),
                Size = new Size(90, 30),
                Visible = saveCallback is not null,
            };
            btnSave.Click += (_, _) => SaveJob();
            btnStart = new Button { Text = "Start", Location = new Point(360, 456), Size = new Size(90, 30) };
            btnStart.Click += (_, _) => StartAndClose(resync: false);
            btnInitialise = new Button
            {
                Text = "Initialise (resync)",
                Location = new Point(225, 456),
                Size = new Size(130, 30),
                Visible = false,
            };
            btnInitialise.Click += (_, _) => StartAndClose(resync: true);
            btnCancel = new Button { Text = "Close", Location = new Point(460, 456), Size = new Size(90, 30) };
            btnCancel.Click += (_, _) => Close();
            AcceptButton = btnStart;

            Controls.AddRange(new Control[]
            {
                lblName, txtName,
                lblSource, cbSourceRemote,
                lblSourcePath, txtSourcePath, btnSourceBrowse,
                lblOp, cbOp,
                lblDest, cbDestRemote,
                lblDestPath, txtDestPath, btnDestBrowse,
                chkDryRun, chkServerSide,
                chkOneWay, chkSizeOnly,
                chkCheckAccess, lblConflict, cbConflict, lblMaxDelete, txtMaxDelete,
                btnFilters, lblFiltersSummary,
                lblBwLabel, txtBwLimit,
                lblExtraFlags, txtExtraFlags,
                scheduleBox,
                lblMissingRemote,
                btnSave, btnInitialise, btnStart, btnCancel,
            });

            InitSchedule(existingJob);
            DialogTheme.Apply(this);
            RoundedButtons.Apply(this);

            cbOp.SelectedIndexChanged += (_, _) => SyncOptionVisibility();
            cbSourceRemote.SelectedIndexChanged += (_, _) => SyncOptionVisibility();
            cbDestRemote.SelectedIndexChanged += (_, _) => SyncOptionVisibility();
            SyncOptionVisibility();
            ShowSchedule(); // after Apply: it sets the hint colours

            if (existingJob is not null) savedInputs = InputSnapshot();
        }

        private static string RemoteItem(RcloneRemote r) => $"{r.Name} ({ProviderVisuals.FriendlyType(r.Type)})";

        // "Keep a copy on this PC": a real copy into a local folder, not the usual dry run to another account.
        internal void CopyToThisPc(string folder)
        {
            cbDestRemote.SelectedIndex = LocalRemoteIndex;
            txtDestPath.Text = folder;
            chkDryRun.Checked = false;
        }

        // The app renamed a remote while this window is open: the selections stay, their name changes.
        internal void RenameRemote(string oldName, string newName)
        {
            remotes = RcloneRemote.Renamed(remotes, oldName, newName);
            for (var i = 0; i < remotes.Count; i++)
                cbSourceRemote.Items[i + 1] = cbDestRemote.Items[i + 1] = RemoteItem(remotes[i]);
            cbSourceRemote.Invalidate();
            cbDestRemote.Invalidate();
        }

        // The app deleted a remote while this window is open: that side must be picked again.
        internal void ForgetRemote(string name)
        {
            var matched = InputSnapshot().Equals(savedInputs);
            var source = ResolveRemoteName(cbSourceRemote);
            var dest = ResolveRemoteName(cbDestRemote);
            if (source == name) source = seedSourceName = RcloneRemote.MarkDeleted(name);
            if (dest == name) dest = seedDestName = RcloneRemote.MarkDeleted(name);
            remotes = remotes.Where(r => r.Name != name).ToArray();
            foreach (var (drop, selected) in new[] { (cbSourceRemote, source), (cbDestRemote, dest) })
            {
                drop.ClearItems();
                drop.AddItem("(Local disk)");
                foreach (var r in remotes) drop.AddItem(RemoteItem(r));
                drop.SelectedIndex = selected is null ? -1 : IndexOfRemote(selected);
            }
            SyncOptionVisibility();
            if (matched) savedInputs = InputSnapshot(); // list positions moved, the choices did not
        }

        // -1 (nothing selected) for a name that is not in the list: never substitute another remote.
        private int IndexOfRemote(string name)
        {
            if (string.IsNullOrEmpty(name)) return LocalRemoteIndex;
            for (var i = 0; i < remotes.Count; i++)
                if (string.Equals(remotes[i].Name, name, StringComparison.Ordinal)) return i + 1;
            return -1;
        }

        // Says which remote is missing and blocks Start and Save until another one is picked.
        private void ShowMissingRemotes()
        {
            var source = MissingRemoteNote(cbSourceRemote, "Source", seedSourceName);
            var dest = MissingRemoteNote(cbDestRemote, "Destination", seedDestName);
            lblMissingRemote.ForeColor = Theme.Critical;
            lblMissingRemote.Text = (source + "\n" + dest).Trim();
            var picked = source.Length == 0 && dest.Length == 0;
            btnStart.Enabled = btnInitialise.Enabled = picked;
            btnSave.Enabled = picked && saveCallback is not null && ScheduleChosen;
            LayoutBottom();
        }

        private string MissingRemoteNote(ThemedDropDown cb, string side, string name)
        {
            var note = cb.SelectedIndex >= 0 ? ""
                : RcloneRemote.DeletedName(name) is { } deleted ? $"{side} account \"{deleted}\" is no longer in the rclone configuration. Pick another one."
                : remoteListRead ? $"{side} account \"{name}\" is not in your rclone config. Pick another one."
                : $"{side} account \"{name}\": the account list could not be read. Click Refresh in the main window, then close and reopen this window.";
            cb.AccessibleDescription = note;
            return note;
        }

        // Every input that changes what rclone does. Name, schedule and the resync button do not.
        private object InputSnapshot() => (
            (cbOp.SelectedIndex, cbSourceRemote.SelectedIndex, txtSourcePath.Text, cbDestRemote.SelectedIndex, txtDestPath.Text),
            (chkDryRun.Checked, chkServerSide.Checked, chkOneWay.Checked, chkSizeOnly.Checked),
            (cbConflict.SelectedIndex, chkCheckAccess.Checked, txtMaxDelete.Text, txtBwLimit.Text, txtExtraFlags.Text),
            (filters.PatternsText, filters.MinSize, filters.MaxSize, filters.MinAge, filters.MaxAge));

        private ScheduleKind RunsKind => (ScheduleKind)Math.Max(0, cbRuns.SelectedIndex);
        private int DayMask => chkDays.Select((c, i) => c.Checked ? 1 << (i + 1) % 7 : 0).Sum(); // Monday first -> DayOfWeek bits
        private bool ScheduleChosen => RunsKind != ScheduleKind.Days || DayMask != 0;

        // The text to save. The saved text stays exactly as it was until the picker is used, so a schedule
        // written by hand, or by an older version, is never rewritten by an unrelated edit.
        private string ScheduleText => !scheduleEdited ? (scheduleJob?.Schedule ?? "").Trim()
            : Schedule.Format(RunsKind, (int)nudHours.Value, new TimeSpan(cbHour.SelectedIndex, int.Parse(cbMinute.SelectedText), 0), DayMask);

        // Builds the picker: "Runs" choice, then only the controls that choice needs, then one plain sentence.
        private void InitSchedule(TransferJob? existing)
        {
            cbRuns.AddItems(new object[] { "Manual only", "Every N hours", "Every day", "Weekdays", "Chosen days" });
            for (var h = 0; h < 24; h++) cbHour.AddItem(h.ToString("00"));
            var days = new[] { 1, 2, 3, 4, 5, 6, 0 }; // Monday first
            for (var i = 0; i < 7; i++)
                chkDays[i] = new CheckBox
                {
                    Text = Schedule.DayName(days[i]), AutoSize = true, Margin = new Padding(0, 0, 10, 0), Checked = i < 5,
                    AccessibleName = ((DayOfWeek)days[i]).ToString(),
                };

            // The saved schedule, when this picker can show it; otherwise "Manual only" and the sentence says so.
            Schedule.TryParse(existing?.Schedule, out var s, out _);
            var minute = s is null ? 0 : s.Time.Minutes;
            for (var m = 0; m < 60; m += 5) cbMinute.AddItem(m.ToString("00"));
            if (minute % 5 != 0) // any minute of a saved job stays possible
            {
                var at = 0;
                while (int.Parse(cbMinute.Items[at].ToString()!) < minute) at++;
                cbMinute.Items.Insert(at, minute.ToString("00"));
            }
            cbHour.SelectedIndex = s is null || s.IsInterval ? 2 : s.Time.Hours;
            cbMinute.SelectedIndex = cbMinute.Items.IndexOf(minute.ToString("00"));
            if (s is { IsInterval: true }) nudHours.Value = s.Hours;
            if (s is { Kind: ScheduleKind.Days }) for (var i = 0; i < 7; i++) chkDays[i].Checked = (s.DayMask & (1 << days[i])) != 0;
            cbRuns.SelectedIndex = s is null ? 0 : (int)s.Kind;

            lblScheduleNote.Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 8f);
            lblScheduleNote.Text = "RcloneMount has to be open (it can sit in the tray) when a run is due.";
            lblScheduleSummary.MaximumSize = lblScheduleNote.MaximumSize = new Size(524, 0);

            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var runs = new Label { Text = "Runs:", Width = 124, Height = 23, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
            foreach (var label in new[] { lblHours, lblAt, lblColon })
            {
                label.Margin = new Padding(0, 5, 6, 0);
            }
            panelHours.Controls.AddRange(new Control[] { nudHours, lblHours });
            panelTime.Controls.AddRange(new Control[] { lblAt, cbHour, lblColon, cbMinute });
            row.Controls.AddRange(new Control[] { runs, cbRuns, panelHours, panelTime });
            foreach (var c in new Control[] { cbRuns, nudHours, cbHour, cbMinute }) c.Margin = new Padding(0, 0, 8, 0);
            cbRuns.Margin = new Padding(0, 0, 14, 0);
            flowDays.AutoSize = true;
            flowDays.MaximumSize = new Size(400, 0);
            flowDays.Margin = new Padding(124, 4, 0, 0);
            flowDays.Controls.AddRange(chkDays);

            scheduleBox.AutoSize = true;
            scheduleBox.FlowDirection = FlowDirection.TopDown;
            scheduleBox.WrapContents = false;
            scheduleBox.Location = new Point(16, 392);
            scheduleBox.MinimumSize = new Size(524, 110); // room for the day boxes, so choosing does not move the buttons
            lblScheduleSummary.Margin = new Padding(0, 8, 0, 2);
            scheduleBox.Controls.AddRange(new Control[] { row, flowDays, lblScheduleSummary, lblScheduleNote });

            // Wired last: filling in the saved values above must not count as the user's edit.
            cbRuns.SelectedIndexChanged += (_, _) => { scheduleEdited = true; ShowSchedule(); SyncOptionVisibility(); };
            cbHour.SelectedIndexChanged += (_, _) => { scheduleEdited = true; ShowSchedule(); };
            cbMinute.SelectedIndexChanged += (_, _) => { scheduleEdited = true; ShowSchedule(); };
            nudHours.ValueChanged += (_, _) => { scheduleEdited = true; ShowSchedule(); };
            foreach (var box in chkDays) box.CheckedChanged += (_, _) => { scheduleEdited = true; ShowSchedule(); SyncOptionVisibility(); };
        }

        // Shows the controls the choice needs and says in one sentence what it will do. Nothing here warns:
        // a choice that cannot be saved (no day ticked) is a grey hint and a disabled Save.
        private void ShowSchedule()
        {
            var kind = RunsKind;
            var timed = kind is ScheduleKind.Daily or ScheduleKind.Weekdays or ScheduleKind.Days;
            panelHours.Visible = kind == ScheduleKind.EveryHours;
            panelTime.Visible = timed;
            flowDays.Visible = kind == ScheduleKind.Days;
            lblScheduleNote.Visible = kind != ScheduleKind.Manual;
            lblScheduleNote.ForeColor = Theme.TextSecondary;

            string text;
            var hint = false;
            Schedule.TryParse(ScheduleText, out var s, out _);
            if (!ScheduleChosen) (text, hint) = ("Pick at least one day.", true);
            else if (s is null)
                text = ScheduleText.Length > 0 // a saved text the picker cannot show, kept until the picker is used
                    ? $"The saved schedule \"{ScheduleText}\" is not one this window knows, so the job runs only when you press Run. Choose a schedule here to replace it."
                    : "Manual only: runs when you press Run.";
            else
            {
                // The same rules as saving: a changed clock, or a slot that has passed, decides the next run.
                var probe = new TransferJob { Id = scheduleJob?.Id ?? "", Schedule = ScheduleText };
                MainForm.UpsertInto(scheduleJob is null ? new List<TransferJob>() : new List<TransferJob> { scheduleJob }, probe);
                var next = Schedule.NextRunOf(probe, DateTimeOffset.Now);
                text = $"Runs {(s.Kind == ScheduleKind.Days ? "on " : "")}{s.Phrase}."
                    + (next is { } n ? $" Next run: {n.ToLocalTime():ddd d MMM, HH:mm}." : "")
                    + (scheduleJob is { SchedulePaused: true } ? " The schedule is paused: resume it from the job's menu on the Jobs page." : "");
            }
            lblScheduleSummary.Text = text;
            lblScheduleSummary.ForeColor = hint ? Theme.TextSecondary : Theme.TextPrimary;
            cbRuns.AccessibleDescription = text;
            LayoutBottom();
        }

        // Everything under the picker follows its height, so a larger font or a longer note pushes it down
        // instead of overlapping, and the window grows to fit.
        private void LayoutBottom()
        {
            if (scheduleBox.Parent is null) return; // still building
            scheduleBox.PerformLayout();
            var y = scheduleBox.Bottom + 6;
            lblMissingRemote.Visible = lblMissingRemote.Text.Length > 0;
            lblMissingRemote.Location = new Point(16, y);
            if (lblMissingRemote.Visible) y += lblMissingRemote.Height + 6;
            foreach (var b in new[] { btnSave, btnInitialise, btnStart, btnCancel }) b.Top = y;
            ClientSize = new Size(ClientSize.Width, y + btnStart.Height + 16);
        }

        private static readonly HashSet<int> CheckOpIndexes = new() { 3, 4 };
        private const int BisyncOpIndex = 5;

        private void SyncOptionVisibility()
        {
            var isCheck = CheckOpIndexes.Contains(cbOp.SelectedIndex);
            var isBisync = cbOp.SelectedIndex == BisyncOpIndex;
            var isTransfer = !isCheck && !isBisync;
            var srcLocal = cbSourceRemote.SelectedIndex == LocalRemoteIndex;
            var dstLocal = cbDestRemote.SelectedIndex == LocalRemoteIndex;

            btnSourceBrowse.Visible = srcLocal;
            btnDestBrowse.Visible = dstLocal;

            chkDryRun.Visible = isTransfer || isBisync;
            chkServerSide.Visible = isTransfer && !srcLocal && !dstLocal;
            chkOneWay.Visible = isCheck;
            chkSizeOnly.Visible = isCheck;
            chkCheckAccess.Visible = isBisync;
            lblConflict.Visible = isBisync;
            cbConflict.Visible = isBisync;
            lblMaxDelete.Visible = isBisync;
            txtMaxDelete.Visible = isBisync;
            btnInitialise.Visible = isBisync;
            ShowMissingRemotes();
        }

        // Build the JobSpec from the current form state, hand it to the queue,
        // close. Validation errors keep the dialog open. Destructive-op warnings
        // still gate the Start so a stray click doesn't queue a Sync mirror.
        private void StartAndClose(bool resync)
        {
            if (enqueueCallback is null) return;

            var sourceRemote = ResolveRemoteName(cbSourceRemote);
            var destRemote = ResolveRemoteName(cbDestRemote);
            var sourcePath = txtSourcePath.Text ?? "";
            if (sourceRemote is null)
            {
                MessageBox.Show(this, "Pick a source account first.", "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (destRemote is null)
            {
                MessageBox.Show(this, "Pick a destination account first.", "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (sourceRemote.Length == 0 && string.IsNullOrWhiteSpace(sourcePath))
            {
                MessageBox.Show(this, "Enter a local source path.", "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (destRemote.Length == 0 && string.IsNullOrWhiteSpace(txtDestPath.Text))
            {
                MessageBox.Show(this, "Enter a local destination path.", "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var op = cbOp.SelectedIndex switch
            {
                1 => TransferOperation.Sync,
                2 => TransferOperation.Move,
                3 => TransferOperation.Check,
                4 => TransferOperation.CryptCheck,
                5 => TransferOperation.Bisync,
                _ => TransferOperation.Copy,
            };
            var isCheck = op is TransferOperation.Check or TransferOperation.CryptCheck;
            var isBisync = op is TransferOperation.Bisync;
            resync = resync && isBisync;

            var srcDisplay = FormatSpec(sourceRemote, sourcePath);
            var dstDisplay = FormatSpec(destRemote, txtDestPath.Text ?? "");
            if (!isCheck && !isBisync && !chkDryRun.Checked)
            {
                var warn = op switch
                {
                    TransferOperation.Sync => $"Sync will DELETE files at {dstDisplay} that don't exist at the source.\n\nContinue?",
                    TransferOperation.Move => $"Move will DELETE files from the source ({srcDisplay}) after copying.\n\nContinue?",
                    _ => null,
                };
                if (warn is not null)
                {
                    var ok = MessageBox.Show(this, warn, "Destructive operation", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (ok != DialogResult.Yes) return;
                }
            }
            if (isBisync && resync && !chkDryRun.Checked)
            {
                var msg = $"Initialise will run bisync with --resync between:\n\n" +
                          $"  {srcDisplay}\n  {dstDisplay}\n\n" +
                          "This may DELETE files on either side depending on rclone's resync policy. " +
                          "Normally only needed the first time you bisync a pair, or after a broken state.\n\n" +
                          "Continue?";
                var ok = MessageBox.Show(this, msg, "Initialise bisync pair", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (ok != DialogResult.Yes) return;
            }

            var (extraArgs, tempFilterFile) = filters.EmitArgs();
            extraArgs.AddRange(RcloneMountService.SplitFlags(txtExtraFlags.Text ?? ""));
            int.TryParse((txtMaxDelete.Text ?? "").Trim(), out var maxDeletePct);
            var conflict = cbConflict.SelectedIndex > 0 && cbConflict.SelectedIndex < 5
                ? new[] { "none", "newer", "older", "larger", "smaller" }[cbConflict.SelectedIndex]
                : "";
            var spec = new JobSpec
            {
                Operation = op,
                SourceRemote = sourceRemote,
                SourcePath = sourcePath,
                DestRemote = destRemote,
                DestPath = txtDestPath.Text ?? "",
                DryRun = !isCheck && chkDryRun.Checked,
                ServerSideAcrossConfigs = !isCheck && !isBisync && chkServerSide.Checked
                    && sourceRemote.Length > 0 && destRemote.Length > 0,
                OneWay = isCheck && chkOneWay.Checked,
                SizeOnly = isCheck && chkSizeOnly.Checked,
                ConflictResolve = isBisync ? conflict : "",
                CheckAccess = isBisync && chkCheckAccess.Checked,
                MaxDeletePct = isBisync ? maxDeletePct : 0,
                Resync = resync,
                BwLimit = txtBwLimit.Text ?? "",
                ExtraArgs = extraArgs,
                CleanupTempFile = tempFilterFile,
            };

            var displayName = (txtName.Text ?? "").Trim();
            if (displayName.Length == 0)
                displayName = op.ToString() + ": " + FormatSpec(sourceRemote, sourcePath) + " → " + FormatSpec(destRemote, txtDestPath.Text ?? "");

            enqueueCallback(spec, displayName, InputSnapshot().Equals(savedInputs) ? editingJobId ?? "" : "");
            Close();
        }

        private void SaveJob()
        {
            if (saveCallback is null || !btnSave.Enabled) return; // disabled: a remote or a day still has to be picked
            var name = (txtName.Text ?? "").Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "Give the job a name first.", "Save job", MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtName.Focus();
                return;
            }
            var saveSourceRemote = ResolveRemoteName(cbSourceRemote);
            var saveDestRemote = ResolveRemoteName(cbDestRemote);
            if (saveSourceRemote is null)
            {
                MessageBox.Show(this, "Pick a source account first.", "Save job", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (saveDestRemote is null)
            {
                MessageBox.Show(this, "Pick a destination account first.", "Save job", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var op = cbOp.SelectedIndex switch
            {
                1 => "Sync",
                2 => "Move",
                3 => "Check",
                4 => "CryptCheck",
                5 => "Bisync",
                _ => "Copy",
            };
            int.TryParse((txtMaxDelete.Text ?? "").Trim(), out var maxDeletePct);
            var conflict = cbConflict.SelectedIndex >= 0 && cbConflict.SelectedIndex < 5
                ? new[] { "none", "newer", "older", "larger", "smaller" }[cbConflict.SelectedIndex]
                : "";
            var job = new TransferJob
            {
                Id = editingJobId ?? Guid.NewGuid().ToString("N"),
                Name = name,
                Operation = op,
                SourceRemote = saveSourceRemote,
                SourcePath = txtSourcePath.Text ?? "",
                DestRemote = saveDestRemote,
                DestPath = txtDestPath.Text ?? "",
                DryRun = chkDryRun.Checked,
                ServerSideAcrossConfigs = chkServerSide.Checked,
                OneWay = chkOneWay.Checked,
                SizeOnly = chkSizeOnly.Checked,
                ConflictResolve = conflict,
                CheckAccess = chkCheckAccess.Checked,
                MaxDeletePct = maxDeletePct,
                BwLimit = (txtBwLimit.Text ?? "").Trim(),
                Schedule = ScheduleText,
                ExtraFlags = (txtExtraFlags.Text ?? "").Trim(),
                FilterPatterns = filters.PatternsText,
                FilterMinSize = filters.MinSize,
                FilterMaxSize = filters.MaxSize,
                FilterMinAge = filters.MinAge,
                FilterMaxAge = filters.MaxAge,
            };
            saveCallback(job);
            editingJobId = job.Id; // a second Save updates this job, and Start reports back to it
            savedInputs = InputSnapshot();
            btnSave.Text = "Saved";
            var reenable = new System.Windows.Forms.Timer { Interval = 1200 };
            reenable.Tick += (_, _) =>
            {
                reenable.Stop();
                reenable.Dispose();
                if (!IsDisposed) btnSave.Text = editingJobId is null ? "Save" : "Update";
            };
            reenable.Start();
        }

        private string? ResolveRemoteName(ThemedDropDown cb)
        {
            var i = cb.SelectedIndex;
            if (i < 0) return null;
            if (i == LocalRemoteIndex) return "";
            var remoteIndex = i - 1;
            if (remoteIndex >= remotes.Count) return null;
            return remotes[remoteIndex].Name;
        }

        private static string FormatSpec(string remoteName, string path)
        {
            var p = path ?? "";
            return remoteName.Length == 0 ? p : $"{remoteName}:{p.TrimStart('/')}";
        }

        private void PickLocalFolder(TextBox target)
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = "Pick a folder",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true,
                InitialDirectory = System.IO.Directory.Exists(target.Text) ? target.Text : "",
            };
            if (dlg.ShowDialog(this) == DialogResult.OK)
                target.Text = dlg.SelectedPath;
        }

        private Font BoldFont() => new(Font.FontFamily, Font.Size, FontStyle.Bold);
    }
}

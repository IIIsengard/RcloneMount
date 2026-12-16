using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // One card on the Transfers page: icon tile · title over route and status (and a progress bar) · buttons.
    // QueueRow is a job run, MountActivityRow a file moving through a drive.
    public abstract class TransferCard : UserControl
    {
        private const int Edge = 12;

        private readonly Label lblTile;
        protected readonly Label lblName;
        protected readonly Label lblState; // the operation, as a chip
        protected readonly Label lblRoute;
        protected readonly Label lblStatus;
        private readonly FlowLayoutPanel actions;
        private double? filled; // null: no bar
        private Rectangle bar;

        public string Title => lblName.Text;

        protected TransferCard()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.SurfaceRaised;

            var small = new Font(Font.FontFamily, 8.25f);
            lblTile = new Label { Font = Glyphs.Font(12f), TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };
            lblName = Line(new Font(Font.FontFamily, 9.5f, FontStyle.Bold), Theme.TextPrimary);
            lblState = Line(small, Theme.TextSecondary);
            lblState.BackColor = Theme.SurfaceSunken;
            lblState.TextAlign = ContentAlignment.MiddleCenter;
            lblRoute = Line(small, Theme.TextSecondary);
            lblStatus = Line(small, Theme.TextSecondary);
            actions = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Margin = new Padding(0),
                BackColor = Color.Transparent,
            };
            Controls.AddRange(new Control[] { lblTile, lblName, lblState, lblRoute, lblStatus, actions });
            Resize += (_, _) => LayoutCard();
        }

        private static Label Line(Font font, Color colour) =>
            new() { UseMnemonic = false, AutoSize = false, AutoEllipsis = true, Font = font, ForeColor = colour };

        protected Button AddButton(string text, Action click)
        {
            var b = new NavButton
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8, 1, 8, 1),
                Margin = new Padding(6, 0, 0, 0),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 8.5f),
                Cursor = Cursors.Hand,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
            };
            b.FlatAppearance.BorderColor = Theme.BorderEmphasis;
            b.FlatAppearance.MouseOverBackColor = Theme.SurfaceSunken;
            b.FlatAppearance.MouseDownBackColor = Theme.SurfaceSunken;
            b.Click += (_, _) => click();
            actions.Controls.Add(b);
            return b;
        }

        protected void SetTile(string glyph, Color tint, Color mark)
        {
            lblTile.Text = glyph;
            lblTile.BackColor = tint;
            lblTile.ForeColor = mark;
        }

        // A null total means no bar; zero is a transfer whose size is not known yet (an empty track).
        protected void SetProgress(long done, long? total)
        {
            filled = total is not { } all ? null : all > 0 ? Math.Clamp((double)done / all, 0, 1) : 0;
            Invalidate();
        }

        // Heights follow the font line heights, so nothing clips when text is scaled.
        protected void LayoutCard()
        {
            static int LineHeight(Control c) => TextRenderer.MeasureText("Ag", c.Font).Height;
            var title = LineHeight(lblName);
            var line = LineHeight(lblRoute) + 2;
            var tile = title + line;
            lblTile.SetBounds(Edge, Edge, tile, tile);

            actions.PerformLayout();
            var buttons = actions.PreferredSize;
            actions.Location = new Point(Width - buttons.Width - Edge, Edge);
            var x = lblTile.Right + Edge;
            var width = Math.Max(120, actions.Left - x - Edge);

            var y = Edge - 2;
            lblName.SetBounds(x, y, width, title);
            y += title + 2;
            var chip = lblState.Text.Length == 0 ? 0 : TextRenderer.MeasureText(lblState.Text, lblState.Font).Width + 8;
            lblState.SetBounds(x, y, chip, line);
            var after = chip == 0 ? 0 : chip + 8;
            lblRoute.SetBounds(x + after, y, width - after, line);
            y += line + 2;
            bar = filled is null ? Rectangle.Empty : new Rectangle(x, y + 2, width, 5);
            if (filled is not null) y += 11;
            var status = lblStatus.Text.Length == 0 ? 0 : line;
            lblStatus.SetBounds(x, y, width, status);
            y += status;
            y += LayoutExtra(x, y, Math.Max(120, Width - x - Edge));
            Height = Math.Max(y, Math.Max(lblTile.Bottom, actions.Top + buttons.Height)) + Edge - 2;
        }

        // Anything a card shows under its status line; returns the height it took.
        protected virtual int LayoutExtra(int x, int y, int width) => 0;

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Theme.BorderSubtle);
            e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            if (filled is not { } part) return;
            using var track = new SolidBrush(Theme.BorderEmphasis);
            e.Graphics.FillRectangle(track, bar);
            using var done = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(done, bar with { Width = (int)Math.Round(bar.Width * part) });
        }

        // rclone's own error text: secrets out, one line, and short enough to read.
        internal static string SafeError(string? text, int max = 200)
        {
            var line = DiagnosticBundle.RedactLogLine(string.Join(' ',
                (text ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)));
            return line.Length <= max ? line : line[..max] + "…";
        }

        // Says "Failed" once: rclone's "Failed to copy: …" takes the outcome's place and gets its exit code.
        internal static string Failure(string outcome, string? error, string separator)
        {
            if (string.IsNullOrEmpty(error)) return outcome;
            error = DriveListModel.WithoutLogPrefix(error);
            if (!error.StartsWith("Failed", StringComparison.Ordinal)) return outcome + separator + error;
            var code = outcome.StartsWith("Failed (", StringComparison.Ordinal) ? outcome["Failed".Length..] : "";
            var colon = error.IndexOf(": ", StringComparison.Ordinal);
            return colon < 0 ? error + code : error[..colon] + code + separator + error[(colon + 2)..];
        }

        internal static string Ago(DateTime utc, DateTime? nowUtc = null)
        {
            var ts = (nowUtc ?? DateTime.UtcNow) - utc;
            if (ts.TotalSeconds < 60) return "just now";
            if (ts.TotalMinutes < 60) return $"{(int)ts.TotalMinutes} min ago";
            return ts.TotalHours < 24 ? $"{(int)ts.TotalHours} h ago" : $"{(int)ts.TotalDays} d ago";
        }

        protected static string Moving(long done, long total, double bytesPerSecond) =>
            FormatBytes(done) + (total > 0 ? $" of {FormatBytes(total)}" : "") + $"  ·  {FormatBytes((long)Math.Max(0, bytesPerSecond))}/s";

        protected static string TimeLeft(double? eta)
        {
            if (eta is not { } s || !double.IsFinite(s) || s <= 0) return "";
            var left = s < 60 ? $"{(int)s} s" : s < 3600 ? $"{(int)(s / 60)} min" : $"{(int)(s / 3600)} h {(int)(s % 3600 / 60)} min";
            return $"  ·  about {left} left";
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
    }

    // A job run: waiting, running or ended. The title says the state in words; the tile colour repeats it.
    public sealed class QueueRow : TransferCard
    {
        public JobRun Run { get; private set; } = new();

        public event EventHandler? CancelRequested;
        public event EventHandler? RetryRequested;
        public event EventHandler? RemoveRequested;
        public event EventHandler? DetailsRequested;
        public event EventHandler? RunForRealRequested;
        public event EventHandler? ExpandedChanged;

        private const int ListRows = 8; // the list scrolls past this

        private readonly Button btnRunForReal;
        private readonly Button btnFiles;
        private readonly ListBox files;
        private bool? expanded; // null until clicked: open for a finished preview only
        private bool open;
        private string? waiting;

        private readonly Button btnCancel;
        private readonly Button btnRetry;
        private readonly Button btnDetails;
        private readonly Button btnRemove;

        public QueueRow()
        {
            btnRunForReal = AddButton("Run for real", () => RunForRealRequested?.Invoke(this, EventArgs.Empty));
            btnFiles   = AddButton("Files ▾", () =>
            {
                expanded = !open;
                Bind(Run, waiting);
                ExpandedChanged?.Invoke(this, EventArgs.Empty);
            });
            btnCancel  = AddButton("Cancel",  () => CancelRequested?.Invoke(this, EventArgs.Empty));
            btnRetry   = AddButton("Retry",   () => RetryRequested?.Invoke(this, EventArgs.Empty));
            btnDetails = AddButton("Details", () => DetailsRequested?.Invoke(this, EventArgs.Empty));
            btnRemove  = AddButton("Remove",  () => RemoveRequested?.Invoke(this, EventArgs.Empty));
            files = new ListBox
            {
                Font = lblRoute.Font, // the card's small font: no second handle per card
                BorderStyle = BorderStyle.None,
                BackColor = Theme.SurfaceSunken,
                ForeColor = Theme.TextPrimary,
                IntegralHeight = false,
                HorizontalScrollbar = true,
                Visible = false,
            };
            Controls.Add(files);
            NativeTheme.ApplyDarkChromeIfDark(files);
        }

        // waitingFor: the run a queued one starts after.
        public void Bind(JobRun run, string? waitingFor = null)
        {
            Run = run;
            waiting = waitingFor;
            var name = string.IsNullOrWhiteSpace(run.DisplayName) ? "(unnamed run)" : run.DisplayName;
            var when = run.FinishedUtc is { } done ? " " + Ago(done) : "";
            lblName.Text = name + " · " + run.State switch
            {
                JobRunState.Queued => "waiting",
                JobRunState.Running => (run.StartedUtc is { } started ? "started " + Ago(started) : "running")
                    + (run.Scheduled ? " by its schedule" : ""),
                JobRunState.Completed => (run.Spec.DryRun ? "previewed" : "finished") + when,
                JobRunState.Failed => "failed" + when,
                _ => "cancelled" + when,
            };
            switch (run.State)
            {
                case JobRunState.Failed: SetTile(Glyphs.Failed, Theme.CriticalTint, Theme.Critical); break;
                case JobRunState.Running: SetTile(Glyphs.Transfers, Theme.AccentTint, Theme.Accent); break;
                case JobRunState.Queued: SetTile(Glyphs.Jobs, Theme.IdleTint, Theme.Idle); break;
                default: SetTile(Glyphs.Transfers, Theme.IdleTint, Theme.Idle); break;
            }

            var s = run.Spec;
            lblState.Text = s.Operation.ToString();
            lblRoute.Text = $"{Place(s.SourceRemote, s.SourcePath)}  →  {Place(s.DestRemote, s.DestPath)}"
                + (s.DryRun ? "  · dry-run" : "");

            var p = run.State == JobRunState.Running ? run.Progress : null;
            SetProgress(p?.BytesTransferred ?? 0, p?.TotalBytes);
            lblStatus.Text = run.State switch
            {
                JobRunState.Queued => waitingFor is null ? "Waiting to start"
                    : $"Starts when {waitingFor} finishes. One job runs at a time.",
                JobRunState.Running when p is null => "Starting…",
                JobRunState.Running => Moving(p!.BytesTransferred, p.TotalBytes, p.SpeedBytesPerSecond)
                    + (p.TotalTransfers > 0 ? $"  ·  {p.TransfersDone:N0} of {p.TotalTransfers:N0} files" : "")
                    + TimeLeft(p.EtaSeconds)
                    + (p.Errors > 0 ? $"  ·  {p.Errors} errors" : ""),
                JobRunState.Completed when s.DryRun => PreviewSummary(run),
                JobRunState.Failed => SafeError(Failure(run.Outcome ?? "Failed", run.LastError, " — ")),
                _ => SafeError(string.Join(" — ", new[] { run.Outcome, run.LastError }.Where(t => !string.IsNullOrEmpty(t)))),
            };
            lblStatus.ForeColor = run.State == JobRunState.Failed ? Theme.Critical : Theme.TextSecondary;

            btnCancel.Text = run.State == JobRunState.Running ? "Stop" : "Cancel";
            var lines = FileLines(run);
            var listable = lines.Count > 0 || run.State == JobRunState.Running;
            open = listable && (expanded ?? (s.DryRun && run.State == JobRunState.Completed && lines.Count > 0));
            if (open) Fill(lines.Count > 0 ? lines : new List<string> { "Nothing to list yet." });
            files.Visible = open;
            files.AccessibleName = $"Files in {name}";
            btnFiles.Text = open ? "Files ▴" : "Files ▾";

            var buttons = new[]
            {
                (Button: btnRunForReal, Shown: run.CanRunForReal),
                (Button: btnFiles, Shown: listable),
                (Button: btnCancel, Shown: run.State is JobRunState.Queued or JobRunState.Running),
                (Button: btnRetry, Shown: run.State is JobRunState.Failed or JobRunState.Cancelled && !run.JobDeleted),
                (Button: btnDetails, Shown: run.State == JobRunState.Failed),
                (Button: btnRemove, Shown: run.IsTerminal),
            };
            // Shown before hidden: hiding the focused one first would strand focus on it or send it elsewhere.
            foreach (var (button, shown) in buttons.OrderByDescending(b => b.Shown))
                button.Visible = shown;
            foreach (var (b, _) in buttons)
                b.AccessibleName = $"{b.Text} {name}";
            btnFiles.AccessibleName = $"{(open ? "Hide" : "Show")} files of {name}";

            LayoutCard();
        }

        // Refilled only when something changed, so a list that is being read does not jump every second.
        private void Fill(List<string> lines)
        {
            if (lines.SequenceEqual(files.Items.Cast<string>())) return;
            var top = files.TopIndex;
            var selected = files.SelectedIndex;
            files.BeginUpdate();
            files.Items.Clear();
            files.Items.AddRange(lines.ToArray());
            if (selected < files.Items.Count) files.SelectedIndex = selected;
            if (top < files.Items.Count) files.TopIndex = top;
            files.EndUpdate();
        }

        protected override int LayoutExtra(int x, int y, int width)
        {
            if (!open) return 0;
            var height = Math.Min(files.Items.Count, ListRows) * files.ItemHeight + 4;
            if (files.Items.Cast<string>().Any(t => TextRenderer.MeasureText(t, files.Font).Width > width))
                height += SystemInformation.HorizontalScrollBarHeight;
            files.SetBounds(x, y + 4, width, height);
            return height + 4;
        }

        private static string PreviewSummary(JobRun run)
        {
            var n = run.Activity.PlannedTotal;
            var found = n == 0 ? "Preview lists no file changes." : $"Preview: {n:N0} {(n == 1 ? "change" : "changes")}"
                + (run.Activity.PlannedDeletes is var d && d > 0 ? $", {d:N0} to delete." : ".");
            return found + (run.RanForReal ? " The real run has been queued." : " Nothing has been changed yet.");
        }

        // What is moving now, then what just finished; for a dry-run, what it would do.
        private static List<string> FileLines(JobRun run)
        {
            var s = run.Spec;
            var up = s.SourceRemote.Length == 0 && s.DestRemote.Length > 0;
            var down = s.DestRemote.Length == 0 && s.SourceRemote.Length > 0;
            var arrow = up ? "↑" : down ? "↓" : "•";
            var copy = up ? "upload" : down ? "download" : "copy";
            var lines = new List<string>();
            if (s.DryRun)
            {
                var planned = run.Activity.Planned;
                lines.AddRange(planned.Select(a => a.Verb switch
                {
                    "copy" => $"{arrow} {a.Path}  ·  would {copy}",
                    "delete" => $"✕ {a.Path}  ·  would delete",
                    _ => $"• {a.Path}  ·  would {a.Verb}",
                }));
                var more = run.Activity.PlannedTotal - planned.Count;
                if (more > 0) lines.Add($"…and {more:N0} more");
                return lines;
            }
            if (run.State == JobRunState.Running && run.Progress is { } p)
            {
                lines.AddRange(p.Transferring.Select(t => $"{arrow} {t.Name}  ·  {t.Percent}%"));
                lines.AddRange(p.Checking.Select(n => $"… {n}  ·  checking"));
                if (p.Deletes > 0) lines.Add($"{p.Deletes:N0} {(p.Deletes == 1 ? "file" : "files")} deleted so far");
            }
            lines.AddRange(run.Activity.Recent.Select(a => a.Verb == "Deleted"
                ? $"✕ {a.Path}  ·  deleted"
                : $"✓ {a.Path}  ·  {(a.Verb == "Copied" ? (up ? "uploaded" : down ? "downloaded" : "copied") : a.Verb.ToLowerInvariant())}"));
            return lines;
        }

        // The whole error for the Details window, secrets removed.
        internal static string FailureDetails(JobRun run) => string.Join(Environment.NewLine,
            new[] { run.Outcome, run.LastError, run.ErrorDetail }
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .SelectMany(t => t!.Split('\n'))
                .Select(l => DiagnosticBundle.RedactLogLine(l.TrimEnd('\r'))));

        // Display only. An empty remote is a local path: show it alone, as typed.
        internal static string Place(string remote, string path) =>
            string.IsNullOrEmpty(remote) ? path ?? "" : $"{remote} / {(path ?? "").TrimStart('/')}";
    }
}

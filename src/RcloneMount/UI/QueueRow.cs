using System;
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
            Height = Math.Max(y + status, Math.Max(lblTile.Bottom, actions.Top + buttons.Height)) + Edge - 2;
        }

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

        private readonly Button btnCancel;
        private readonly Button btnRetry;
        private readonly Button btnDetails;
        private readonly Button btnRemove;

        public QueueRow()
        {
            btnCancel  = AddButton("Cancel",  () => CancelRequested?.Invoke(this, EventArgs.Empty));
            btnRetry   = AddButton("Retry",   () => RetryRequested?.Invoke(this, EventArgs.Empty));
            btnDetails = AddButton("Details", () => DetailsRequested?.Invoke(this, EventArgs.Empty));
            btnRemove  = AddButton("Remove",  () => RemoveRequested?.Invoke(this, EventArgs.Empty));
        }

        // waitingFor: the run a queued one starts after.
        public void Bind(JobRun run, string? waitingFor = null)
        {
            Run = run;
            var name = string.IsNullOrWhiteSpace(run.DisplayName) ? "(unnamed run)" : run.DisplayName;
            var when = run.FinishedUtc is { } done ? " " + Ago(done) : "";
            lblName.Text = name + " · " + run.State switch
            {
                JobRunState.Queued => "waiting",
                JobRunState.Running => (run.StartedUtc is { } started ? "started " + Ago(started) : "running")
                    + (run.Scheduled ? " by its schedule" : ""),
                JobRunState.Completed => "finished" + when,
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
                _ => SafeError(string.Join(" — ", new[] { run.Outcome, run.LastError }.Where(t => !string.IsNullOrEmpty(t)))),
            };
            lblStatus.ForeColor = run.State == JobRunState.Failed ? Theme.Critical : Theme.TextSecondary;

            btnCancel.Text = run.State == JobRunState.Running ? "Stop" : "Cancel";
            var buttons = new[]
            {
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

            LayoutCard();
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

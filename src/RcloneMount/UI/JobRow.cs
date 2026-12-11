using System;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // A single row on the JOBS strip of the Transfers tab. Not owner-drawn: the strip's
    // fixed height does not need pixel-perfect layout, so regular Labels + Buttons keep this small.
    public sealed class JobRow : UserControl
    {
        private const int RowHeight = 44; // at least: large text makes the row taller

        public TransferJob Job { get; private set; } = new();

        public event EventHandler? RunRequested;
        public event EventHandler? EditRequested;
        public event EventHandler? DeleteRequested;

        private readonly Label lblName;
        private readonly Label lblRoute;
        private readonly Label lblLast;
        private readonly Label lblFailed; // the icon beside a failed run
        private bool lastRunFailed;
        private readonly FlowLayoutPanel actions;
        private readonly Button btnRun;
        private readonly Button btnEdit;
        private readonly Button btnDelete;

        public JobRow()
        {
            DoubleBuffered = true;
            Height = RowHeight;
            BackColor = Theme.SurfaceRaised;

            lblName = new Label
            {
                UseMnemonic = false,
                Location = new Point(12, 6),
                AutoSize = false,
                AutoEllipsis = true, // ends before the last-run text
                Font = new Font(Font.FontFamily, Font.Size, FontStyle.Bold),
                ForeColor = Theme.TextPrimary,
                Text = "",
            };
            lblRoute = new Label
            {
                UseMnemonic = false,
                Location = new Point(12, 24),
                AutoSize = false,
                AutoEllipsis = true,
                Font = new Font(FontFamily.GenericMonospace, Font.Size - 0.5f),
                ForeColor = Theme.TextSecondary,
                Text = "",
            };
            lblLast = new Label
            {
                Location = new Point(260, 24),
                AutoSize = true,
                ForeColor = Theme.TextTertiary,
                Text = "",
            };

            lblFailed = new Label
            {
                Text = Glyphs.Failed,
                Font = Glyphs.Font(9f),
                AutoSize = true,
                ForeColor = Theme.Critical,
                AccessibleName = "Failed",
                Visible = false,
            };

            actions = new FlowLayoutPanel
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                WrapContents = false,
                Padding = new Padding(0),
                Margin = new Padding(0),
                BackColor = Color.Transparent,
            };
            btnRun    = MakeMiniButton("Run");
            btnEdit   = MakeMiniButton("Edit");
            btnDelete = MakeMiniButton("Delete");
            btnRun.Click    += (_, _) => RunRequested?.Invoke(this, EventArgs.Empty);
            btnEdit.Click   += (_, _) => EditRequested?.Invoke(this, EventArgs.Empty);
            btnDelete.Click += (_, _) => DeleteRequested?.Invoke(this, EventArgs.Empty);
            actions.Controls.Add(btnRun);
            actions.Controls.Add(btnEdit);
            actions.Controls.Add(btnDelete);

            Controls.Add(lblName);
            Controls.Add(lblRoute);
            Controls.Add(lblFailed);
            Controls.Add(lblLast);
            Controls.Add(actions);
            lblRoute.Top = Math.Max(lblRoute.Top, lblName.Top + lblName.PreferredHeight);
            Height = Math.Max(RowHeight, lblRoute.Top + lblRoute.PreferredHeight + 4);
            RoundedButtons.Apply(this);
            Resize += (_, _) => RepositionActions();
            RepositionActions();
        }

        public void Bind(TransferJob job)
        {
            Job = job;
            lblName.Text = string.IsNullOrWhiteSpace(job.Name) ? "(unnamed job)" : job.Name;
            lblRoute.Text =
                $"{job.Operation.ToLowerInvariant()}  {FormatSpec(job.SourceRemote, job.SourcePath)}  →  {FormatSpec(job.DestRemote, job.DestPath)}"
                + (job.DryRun ? "  · dry-run" : "");
            if (job.LastRunUtc is { } t)
            {
                lblLast.Text = $"last run {AgoLabel(DateTime.UtcNow - t)}"
                             + (string.IsNullOrEmpty(job.LastResultKind) ? "" : $" — {job.LastResultKind}");
            }
            else
            {
                lblLast.Text = "never run";
            }
            lblLast.Text += NextRunLabel(job);
            lastRunFailed = job.LastRunUtc is not null && job.DeletedRemote() is null
                && job.LastResultKind?.StartsWith("Failed", StringComparison.Ordinal) == true;
            lblFailed.Visible = lastRunFailed;
            lblLast.ForeColor = lastRunFailed ? Theme.Critical : Theme.TextTertiary;
            // A stopped job says why, in the route line: it is wide enough and always visible.
            lblRoute.ForeColor = Theme.TextSecondary;
            if (job.DeletedRemote() is { } deleted)
            {
                lblRoute.Text = $"Not running: account \"{deleted}\" is no longer in the rclone configuration. Edit to pick one.";
                lblRoute.ForeColor = Theme.Critical;
                lblLast.Text = "";
            }
            RepositionActions();
        }

        private static string NextRunLabel(TransferJob job)
        {
            if (string.IsNullOrWhiteSpace(job.Schedule)) return "";
            if (!Schedule.TryParse(job.Schedule, out _, out _)) return "  ·  invalid schedule";
            if (Schedule.NextRunOf(job, DateTimeOffset.Now) is not { } next) return "";
            var local = next.ToLocalTime();
            if (local <= DateTimeOffset.Now) return "  ·  next run due now";
            // Weekday + time, no "today"/"tomorrow": those go stale after midnight until a refresh.
            return $"  ·  next run {local.ToString(local - DateTimeOffset.Now < TimeSpan.FromDays(6) ? "ddd HH:mm" : "ddd d MMM HH:mm")}";
        }

        private void RepositionActions()
        {
            actions.PerformLayout();
            actions.Location = new Point(Width - actions.PreferredSize.Width - 10,
                                         (Height - actions.PreferredSize.Height) / 2);
            // Push the last-run label leftwards if actions grew wider than expected.
            lblLast.Location = new Point(Math.Max(260, actions.Left - lblLast.PreferredWidth - 16), 6);
            lblFailed.Location = new Point(lblLast.Left - lblFailed.PreferredWidth, 6);
            var nameEnd = lastRunFailed ? lblFailed.Left : lblLast.Text.Length > 0 ? lblLast.Left : actions.Left;
            lblName.Size = new Size(Math.Max(60, nameEnd - lblName.Left - 8), lblName.PreferredHeight);
            lblRoute.Size = new Size(Math.Max(60, actions.Left - lblRoute.Left - 8), lblRoute.PreferredHeight);
        }

        private static Button MakeMiniButton(string text)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = false,
                Margin = new Padding(0, 0, 6, 0),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 8.5f),
                Cursor = Cursors.Hand,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
            };
            b.Size = new Size(Math.Max(60, TextRenderer.MeasureText(text, b.Font).Width + 16), Math.Max(26, b.Font.Height + 10));
            b.FlatAppearance.BorderColor = Theme.BorderEmphasis;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = Theme.SurfaceSunken;
            b.FlatAppearance.MouseDownBackColor = Theme.SurfaceSunken;
            return b;
        }

        // Display only. An empty remote is a local path: show it alone, as typed.
        private static string FormatSpec(string remote, string path) =>
            string.IsNullOrEmpty(remote) ? path ?? "" : $"{remote}:{(path ?? "").TrimStart('/')}";

        private static string AgoLabel(TimeSpan ts)
        {
            if (ts.TotalSeconds < 60) return "just now";
            if (ts.TotalMinutes < 60) return $"{(int)ts.TotalMinutes}m ago";
            if (ts.TotalHours < 24)   return $"{(int)ts.TotalHours}h ago";
            return $"{(int)ts.TotalDays}d ago";
        }
    }
}

using System;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    public enum MountRowStatus { Mounted, Stopped, External, Detached }

    public sealed class TransferRequestedEventArgs : EventArgs
    {
        public Services.TransferOperation Operation { get; }
        public TransferRequestedEventArgs(Services.TransferOperation op) { Operation = op; }
    }

    // A row in the Mounts card: drive chip · title · meta · status pill · action buttons.
    // Mixed rendering: chip + pill are painted; buttons are real Buttons for hit-testing
    // and a11y.
    public class MountRow : UserControl
    {
        private const int RowHeight = 62; // grows when Windows scaling makes the text taller

        public Mount Mount { get; private set; } = new();
        public MountRowStatus Status { get; private set; } = MountRowStatus.Stopped;
        // Why this mount cannot be started; shown in place of the meta line.
        public string? Problem { get; private set; }

        // Live throughput (bytes/sec) set by the stats poller; drawn under the meta line
        // when > 0. Cleared automatically when the row is rebound to a non-mounted state.
        private double liveRate;
        // Mount uploads rclone has not finished (vfs/stats), drawn on the title row when > 0.
        private int uploadsPending;

        // Backend space (from rclone /operations/about). Zero-total means "not known" —
        // either the backend doesn't support about or we haven't polled yet.
        private long spaceTotalBytes;
        private long spaceUsedBytes;

        public event EventHandler? MountRequested;
        public event EventHandler? UnmountRequested;
        public event EventHandler? OpenRequested;
        public event EventHandler? EditRequested;
        public event EventHandler? RemoveRequested;
        public event EventHandler<TransferRequestedEventArgs>? TransferRequested;

        private readonly FlowLayoutPanel actions;
        private readonly Button btnPrimary;
        private readonly Button btnSecondary;
        private readonly Button btnEdit;
        private readonly Button btnRemove;

        public MountRow()
        {
            DoubleBuffered = true;
            // ResizeRedraw is what keeps the status pill from leaving ghost copies of itself
            // behind when the parent card widens — the pill's X position is derived from
            // Width, so a resize moves it and we need the whole row invalidated, not just the
            // exposed strip on the right edge.
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            using (var titleFont = TitleFont())
            using (var metaFont = MetaFont())
                Height = HeightFor(TextRenderer.MeasureText("Ag", titleFont).Height, TextRenderer.MeasureText("Ag", metaFont).Height);
            BackColor = Theme.SurfaceRaised;
            MouseEnter += (_, _) => { BackColor = Theme.SurfaceSunken; Invalidate(); };
            MouseLeave += (_, _) => { BackColor = Theme.SurfaceRaised; Invalidate(); };

            actions = new FlowLayoutPanel
            {
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                WrapContents = false,
                Padding = new Padding(0),
                Margin = new Padding(0),
                BackColor = Color.Transparent
            };

            btnPrimary   = MakeButton("Mount",   primary: false);
            btnSecondary = MakeButton("Open",    primary: false);
            btnEdit      = MakeButton("Edit",    primary: false);
            btnRemove    = MakeButton("Remove",  primary: false);

            btnPrimary.Click   += (_, _) => RaisePrimary();
            btnSecondary.Click += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
            btnEdit.Click      += (_, _) => EditRequested?.Invoke(this, EventArgs.Empty);
            btnRemove.Click    += (_, _) => RemoveRequested?.Invoke(this, EventArgs.Empty);

            actions.Controls.Add(btnPrimary);
            actions.Controls.Add(btnSecondary);
            actions.Controls.Add(btnEdit);
            actions.Controls.Add(btnRemove);

            Controls.Add(actions);
            RoundedButtons.Apply(this);
            Resize += (_, _) => RepositionActions();

            // Right-click anywhere on the row (not just the empty area) to open a
            // Transfer dialog with source pre-filled. Keeps the visible action buttons
            // uncluttered while adding the entry point for Slice 1 of the transfer
            // engine (Copy / Sync / Move).
            var menu = new ContextMenuStrip();
            var miCopy = new ToolStripMenuItem("Copy from here…");
            var miSync = new ToolStripMenuItem("Sync from here…");
            var miMove = new ToolStripMenuItem("Move from here…");
            var miCheck = new ToolStripMenuItem("Check against… (read-only)");
            var miBisync = new ToolStripMenuItem("Bisync with… (two-way)");
            miCopy.Click   += (_, _) => TransferRequested?.Invoke(this, new TransferRequestedEventArgs(Services.TransferOperation.Copy));
            miSync.Click   += (_, _) => TransferRequested?.Invoke(this, new TransferRequestedEventArgs(Services.TransferOperation.Sync));
            miMove.Click   += (_, _) => TransferRequested?.Invoke(this, new TransferRequestedEventArgs(Services.TransferOperation.Move));
            miCheck.Click  += (_, _) => TransferRequested?.Invoke(this, new TransferRequestedEventArgs(Services.TransferOperation.Check));
            miBisync.Click += (_, _) => TransferRequested?.Invoke(this, new TransferRequestedEventArgs(Services.TransferOperation.Bisync));
            menu.Items.Add(miCopy);
            menu.Items.Add(miSync);
            menu.Items.Add(miMove);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(miCheck);
            menu.Items.Add(miBisync);
            ContextMenuStrip = menu;
            RepositionActions();
        }

        private static Button MakeButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = false,
                Size = new Size(72, 28),
                Margin = new Padding(0, 0, 6, 0),
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 8.5f, FontStyle.Regular),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 1;
            ApplyButtonStyle(b, primary);
            return b;
        }

        private static void ApplyButtonStyle(Button b, bool primary)
        {
            if (primary)
            {
                b.BackColor = Theme.Accent;
                b.ForeColor = Theme.TextOnAccent;
                b.FlatAppearance.BorderColor = Theme.Accent;
                b.FlatAppearance.MouseOverBackColor = Theme.AccentHover;
                b.FlatAppearance.MouseDownBackColor = Theme.AccentHover;
            }
            else
            {
                b.BackColor = Theme.SurfaceRaised;
                b.ForeColor = Theme.TextPrimary;
                b.FlatAppearance.BorderColor = Theme.BorderEmphasis;
                b.FlatAppearance.MouseOverBackColor = Theme.SurfaceSunken;
                b.FlatAppearance.MouseDownBackColor = Theme.SurfaceSunken;
            }
        }

        public void Bind(Mount mount, MountRowStatus status, string? problem = null)
        {
            Mount = mount;
            Status = status;
            Problem = problem;

            var mounted = status == MountRowStatus.Mounted;
            var external = status == MountRowStatus.External;
            var detached = status == MountRowStatus.Detached;

            btnPrimary.Text = (mounted || external || detached) ? "Unmount" : "Mount";
            ApplyButtonStyle(btnPrimary, primary: false);

            btnSecondary.Visible = mounted || external;
            btnSecondary.Text = "Open";

            // A detached mount has no live throughput; clear so the strip disappears rather
            // than lying with a stale reading until the next rebind.
            if (!mounted) liveRate = 0;
            // A detached mount's rclone can still be uploading, so only a stopped row clears it.
            if (!mounted && !detached) UpdateUploadsPending(0);
            // Space info is only meaningful for a live mount — a stopped/detached row
            // shouldn't advertise a possibly-stale bar. It'll repopulate on next poll.
            if (!mounted) { spaceTotalBytes = 0; spaceUsedBytes = 0; }

            Describe();
            RepositionActions();
            Invalidate();
        }

        // Called by the stats poller each tick. Only repaints when the displayed digits
        // actually change to avoid burning cycles on sub-KB jitter.
        public void UpdateLiveRate(double bytesPerSecond)
        {
            var newLabel = FormatRateShort(bytesPerSecond);
            var oldLabel = FormatRateShort(liveRate);
            liveRate = bytesPerSecond;
            if (newLabel != oldLabel) Invalidate();
        }

        public void UpdateUploadsPending(int count)
        {
            if (count == uploadsPending) return;
            uploadsPending = count;
            Describe();
            Invalidate();
        }

        // The row's text is painted, so screen readers get it here.
        private void Describe()
        {
            var uploads = uploadsPending > 0 ? FormatUploadsPending(uploadsPending) : null;
            var why = Problem ?? (Pill().Label == "Failed" ? "Auto-mount failed." : null);
            AccessibleDescription = why is null ? uploads : uploads is null ? why : $"{why} {uploads}";
        }

        private static string FormatUploadsPending(int n) => n == 1 ? "1 upload pending" : $"{n} uploads pending";

        // Backend total/used bytes. Pass total=0 to hide the space strip (used when the
        // backend doesn't implement /operations/about). Same "only repaint when the
        // label changes" gate as the rate strip so a stable number doesn't churn paints.
        public void UpdateSpace(long totalBytes, long usedBytes)
        {
            var oldLabel = FormatSpaceLabel(spaceUsedBytes, spaceTotalBytes);
            var newLabel = FormatSpaceLabel(usedBytes, totalBytes);
            spaceTotalBytes = totalBytes;
            spaceUsedBytes = usedBytes;
            if (newLabel != oldLabel) Invalidate();
        }

        private void RaisePrimary()
        {
            if (Status == MountRowStatus.Mounted || Status == MountRowStatus.External)
                UnmountRequested?.Invoke(this, EventArgs.Empty);
            else
                MountRequested?.Invoke(this, EventArgs.Empty);
        }

        private void RepositionActions()
        {
            actions.PerformLayout();
            actions.Location = new Point(Width - actions.PreferredSize.Width - 12,
                                         (Height - actions.PreferredSize.Height) / 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var bg = new SolidBrush(BackColor))
                g.FillRectangle(bg, ClientRectangle);

            // Bottom hairline
            using (var pen = new Pen(Theme.BorderSubtle))
                g.DrawLine(pen, 16, Height - 1, Width - 16, Height - 1);

            var mounted = Status == MountRowStatus.Mounted || Status == MountRowStatus.External;
            var detached = Status == MountRowStatus.Detached;

            // Drive-letter chip
            var chip = new Rectangle(20, (Height - 34) / 2, 46, 34);
            // Detached reuses the warn palette so the chip catches the eye without
            // reading as "everything's fine" (accent) or "not running" (idle).
            var chipBg = detached ? Theme.WarnTint
                       : mounted ? Theme.AccentTint
                       : Theme.BorderEmphasis;
            var chipFg = detached ? Theme.Warn
                       : mounted ? Theme.Accent
                       : Theme.TextSecondary;
            using (var brush = new SolidBrush(chipBg))
            using (var path = Drawing.RoundedRect(chip, 6))
                g.FillPath(brush, path);

            var chipFont = new Font(FontFamily.GenericMonospace, 11.5f, FontStyle.Bold);
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var brush = new SolidBrush(chipFg))
                g.DrawString(Mount.DriveLetter, chipFont, brush, chip, fmt);
            chipFont.Dispose();

            // Title + meta. textRight is the "true" right edge for text — the actions
            // button strip and status pill start after it.
            var textX = chip.Right + 12;
            var actionsW = actions.Width + 12;
            // Widened from 92 → 118 so "Auto-mounted" fits without truncating.
            var pillW = 118;
            var textRight = Math.Max(textX + 60, Width - actionsW - pillW - 12);

            var title = string.IsNullOrEmpty(Mount.RemotePath) ? "(root)" : Mount.RemotePath;

            using var titleFont = TitleFont();
            using var metaFont = MetaFont();
            var titleLine = TextRenderer.MeasureText("Ag", titleFont).Height;
            var metaLine = TextRenderer.MeasureText("Ag", metaFont).Height;

            var rateText = Status == MountRowStatus.Mounted && liveRate >= 1024 ? "↕ " + FormatRateShort(liveRate) : "";
            var pendingText = uploadsPending > 0 && (mounted || detached) ? FormatUploadsPending(uploadsPending) : "";
            var spaceLabel = Status == MountRowStatus.Mounted && spaceTotalBytes > 0
                ? FormatSpaceLabel(spaceUsedBytes, spaceTotalBytes) : "";
            int WidthOf(string s) => s.Length == 0 ? 0 : TextRenderer.MeasureText(s, metaFont).Width;
            var layout = LayoutText(textX, textRight, titleLine, metaLine,
                WidthOf(pendingText), WidthOf(rateText), WidthOf(spaceLabel), wrapMeta: Problem is not null);

            if (!layout.Rate.IsEmpty)
                TextRenderer.DrawText(g, rateText, metaFont, layout.Rate, Theme.Accent,
                    TextFormatFlags.NoPrefix | TextFormatFlags.Right);
            // Warn colour: these files are not in the cloud yet.
            if (!layout.Pending.IsEmpty)
                TextRenderer.DrawText(g, pendingText, metaFont, layout.Pending, Theme.Warn,
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Right);

            TextRenderer.DrawText(g, title, titleFont, layout.Title, Theme.TextPrimary,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Left);

            // A problem must be readable to its last word, so it may wrap onto a second line.
            TextRenderer.DrawText(g, FormatMeta(), metaFont, layout.Meta,
                Problem is null ? Theme.TextTertiary : Theme.Warn,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Left
                    | (Problem is null ? 0 : TextFormatFlags.WordBreak));

            if (!layout.Space.IsEmpty)
            {
                TextRenderer.DrawText(g, spaceLabel, metaFont, layout.Space, Theme.TextSecondary,
                    TextFormatFlags.NoPrefix | TextFormatFlags.Right);

                var barRect = layout.Bar;
                using (var bg = new SolidBrush(Theme.SurfaceSunken))
                using (var path = Drawing.RoundedRect(barRect, 2))
                    g.FillPath(bg, path);
                var ratio = Math.Clamp((double)spaceUsedBytes / spaceTotalBytes, 0, 1);
                if (ratio > 0)
                {
                    // Palette: green < 85%, amber 85–95%, red 95%+.
                    var fillColor = ratio >= 0.95 ? Color.FromArgb(0xE0, 0x3B, 0x3B)
                                   : ratio >= 0.85 ? Theme.Warn
                                   : Theme.Good;
                    var fillW = Math.Max(3, (int)(barRect.Width * ratio));
                    using var fill = new SolidBrush(fillColor);
                    using var fp = Drawing.RoundedRect(new Rectangle(barRect.X, barRect.Y, fillW, barRect.Height), 2);
                    g.FillPath(fill, fp);
                }
            }

            // Status pill
            var pillRect = new Rectangle(Width - actionsW - pillW, (Height - 22) / 2, pillW - 8, 22);
            DrawPill(g, pillRect);
        }

        private Font TitleFont() => new(Font.FontFamily, 9.75f, FontStyle.Bold);
        private Font MetaFont() => new(Font.FontFamily, 8.25f);

        // Where the painted text goes; an empty rectangle is not drawn.
        internal readonly record struct TextLayout(
            Rectangle Title, Rectangle Pending, Rectangle Rate, Rectangle Meta, Rectangle Space, Rectangle Bar);

        // Two bands that share no pixels: title, uploads and rate on top; meta and free space below.
        // Line heights come from the fonts, so the bands follow the Windows scaling.
        internal static TextLayout LayoutText(int textX, int textRight, int titleLine, int metaLine,
            int pendingWidth, int rateWidth, int spaceWidth, bool wrapMeta)
        {
            var titleH = Math.Max(20, titleLine);
            var metaTop = 12 + titleH;
            var titleMin = 2 * titleH;
            var width = textRight - textX;
            var right = textRight;

            // The rate is the first to go when the top band is full.
            var rate = Rectangle.Empty;
            if (rateWidth > 0 && rateWidth + 8 + (pendingWidth > 0 ? pendingWidth + 8 : 0) <= width - titleMin)
            {
                rate = new Rectangle(right - rateWidth, 12, rateWidth, titleH - 2);
                right = rate.X - 8;
            }
            var pending = Rectangle.Empty;
            if (pendingWidth > 0)
            {
                var w = Math.Max(0, Math.Min(pendingWidth, right - textX - titleMin - 8));
                pending = new Rectangle(right - w, 12, w, titleH - 2);
                right = pending.X - 8;
            }
            var title = new Rectangle(textX, 10, right - textX, titleH);

            // Free space is dropped when it would leave the meta text less than three line heights.
            var space = Rectangle.Empty;
            var bar = Rectangle.Empty;
            if (spaceWidth > 0 && width - spaceWidth - 12 >= 3 * titleH)
            {
                space = new Rectangle(textRight - spaceWidth, metaTop, spaceWidth, metaLine);
                bar = new Rectangle(space.X, space.Bottom + 3, spaceWidth, 4);
            }
            var metaWidth = Math.Max(40, width - (space.IsEmpty ? 0 : spaceWidth + 12));
            var meta = wrapMeta
                ? new Rectangle(textX, metaTop - 2, metaWidth, 2 * metaLine)
                : new Rectangle(textX, metaTop, metaWidth, metaLine);

            return new TextLayout(title, pending, rate, meta, space, bar);
        }

        internal static int HeightFor(int titleLine, int metaLine) =>
            Math.Max(RowHeight, 12 + Math.Max(20, titleLine) + Math.Max(metaLine + 9, 2 * metaLine));

        // The status pill's text and colours.
        internal (string Label, Color Color, Color Tint) Pill() =>
            // Pill label folds in AutoMount for the two states where it's meaningful.
            // "Auto-mounted" = currently mounted AND set to auto-mount on startup.
            // "Auto"         = idle right now but will auto-mount when possible.
            // External/Detached ignore automount — they're error states.
            Status switch
            {
                MountRowStatus.Mounted  => (Mount.AutoMount ? "Auto-mounted" : "Mounted", Theme.Good, Theme.GoodTint),
                MountRowStatus.External => ("External", Theme.Warn, Theme.WarnTint),
                MountRowStatus.Detached => ("Detached", Theme.Warn, Theme.WarnTint),
                _ when Problem is not null => ("Blocked", Theme.Warn, Theme.WarnTint),
                _ when Mount.AutoMount && Mount.MountFailed => ("Failed", Theme.Critical, Theme.CriticalTint),
                _                       => (Mount.AutoMount ? "Auto"     : "Stopped",     Theme.Idle, Theme.IdleTint),
            };

        private void DrawPill(Graphics g, Rectangle rect)
        {
            var (label, color, tint) = Pill();

            using (var bg = new SolidBrush(tint))
            using (var path = Drawing.RoundedRect(rect, rect.Height / 2))
                g.FillPath(bg, path);

            var pip = new Rectangle(rect.X + 8, rect.Y + (rect.Height - 6) / 2, 6, 6);
            using (var brush = new SolidBrush(color))
                g.FillEllipse(brush, pip);

            var pillFont = new Font(Font.FontFamily, 8.25f, FontStyle.Bold);
            TextRenderer.DrawText(g, label, pillFont,
                new Rectangle(pip.Right + 4, rect.Y, rect.Right - pip.Right - 8, rect.Height),
                color, TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            pillFont.Dispose();
        }

        private string FormatMeta()
        {
            // Auto-mount is now expressed by the pill label, so the meta line just
            // carries the VFS cache mode (which the pill can't easily fit).
            if (Problem is not null) return Problem;
            var parts = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrEmpty(Mount.VfsCacheMode)) parts.Add($"VFS {Mount.VfsCacheMode}");
            return string.Join(" · ", parts);
        }

        private static string FormatSpaceLabel(long used, long total)
        {
            if (total <= 0) return "";
            return $"{FormatBytes(used)} / {FormatBytes(total)}";
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] u = { "B", "KB", "MB", "GB", "TB", "PB" };
            var i = 0;
            double v = bytes;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v >= 100 ? $"{v:F0} {u[i]}" : $"{v:F1} {u[i]}";
        }

        // Compact rate label for the row strip — one decimal, single unit. Deliberately
        // narrower than the poller's full FormatRate so it stays out of the title's way.
        private static string FormatRateShort(double bps)
        {
            if (bps < 1024) return "0";
            string[] u = { "KB/s", "MB/s", "GB/s" };
            var i = 0;
            var v = bps / 1024.0;
            while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
            return v >= 100 ? $"{v:F0} {u[i]}" : $"{v:F1} {u[i]}";
        }
    }
}

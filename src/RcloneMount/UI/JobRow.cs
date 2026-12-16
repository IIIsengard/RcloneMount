using System;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // One saved job on the Jobs page, a card like the Transfers page's:
    //   tile · name over chip and route · [primary] [Edit] [⋯]
    //   the schedule, then the last result, under the full width.
    // Painted, except the buttons. What it says comes from JobListModel.
    internal sealed class JobRow : UserControl
    {
        private const int Edge = 12;

        private readonly GlyphButton primaryButton = MakeButton();
        private readonly GlyphButton editButton = MakeButton();
        private readonly GlyphButton moreButton = MakeButton();

        public TransferJob Job { get; private set; } = new();
        public JobState State { get; private set; } = null!; // set by the constructor's Bind

        public event EventHandler<JobAction>? ActionRequested; // never More
        public event EventHandler? MenuRequested;

        public Button PrimaryButton => primaryButton;
        public Button EditButton => editButton;
        public Button MoreButton => moreButton;

        public JobRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.ListItem;
            BackColor = Theme.SurfaceRaised;
            Height = Metrics().Height;

            editButton.Text = "Edit";
            editButton.Glyph = Glyphs.Edit;
            moreButton.Text = "⋯";
            primaryButton.Click += (_, _) => { ReturnFocus(); Raise(State.Primary); };
            editButton.Click += (_, _) => { ReturnFocus(); Raise(JobAction.Edit); };
            moreButton.Click += (_, _) => { ReturnFocus(); Raise(JobAction.More); };
            Controls.AddRange(new Control[] { primaryButton, editButton, moreButton });
            Bind(Job, JobListModel.Describe(Job, null, null, DateTimeOffset.Now));
        }

        private static GlyphButton MakeButton()
        {
            var b = new GlyphButton { TabStop = false }; // the row's keys cover the buttons
            // A right press, or one dragged off the button, is no click but leaves the focus on it.
            b.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || !b.ClientRectangle.Contains(e.Location))
                    (b.Parent as JobRow)?.ReturnFocus();
            };
            return b;
        }

        public void Bind(TransferJob job, JobState state)
        {
            var same = State == state && Job.Name == job.Name && Job.Operation == job.Operation && Job.DryRun == job.DryRun
                && Job.HardDelete == job.HardDelete && Route(Job) == Route(job);
            Job = job;
            State = state;
            if (same) return;

            primaryButton.Text = state.PrimaryText;
            primaryButton.Glyph = state.Primary switch { JobAction.Stop => Glyphs.Close, JobAction.Edit => Glyphs.Edit, _ => Glyphs.Transfers };
            editButton.Visible = state.Primary != JobAction.Edit; // the primary button is Edit then
            var name = Title(job);
            primaryButton.AccessibleName = $"{state.PrimaryText.TrimEnd('…')} {name}";
            editButton.AccessibleName = $"Edit {name}";
            moreButton.AccessibleName = $"More actions for {name}";
            AccessibleName = JobListModel.Spoken(job, state);
            PerformLayout(); // the primary button's width follows its text
            Invalidate();
        }

        private static string Title(TransferJob job) => string.IsNullOrWhiteSpace(job.Name) ? "(unnamed job)" : job.Name;

        internal static string Route(TransferJob job) =>
            $"{QueueRow.Place(job.SourceRemote, job.SourcePath)}  →  {QueueRow.Place(job.DestRemote, job.DestPath)}"
            + (job.DryRun ? "  · dry-run" : "");

        private const string PermanentMark = "  · permanent delete";

        private void Raise(JobAction action)
        {
            if (action == JobAction.More) MenuRequested?.Invoke(this, EventArgs.Empty);
            else ActionRequested?.Invoke(this, action);
        }

        // A clicked button keeps the focus, and with it Enter and the arrows.
        private void ReturnFocus()
        {
            if (!ContainsFocus) return;
            ActiveControl = null;
            Focus();
        }

        // Up, Down, Home and End are the page's: without this they move focus on by themselves.
        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Enter or Keys.Delete or Keys.Apps or Keys.Up or Keys.Down or Keys.Home or Keys.End
            || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (JobListModel.ActionForKey(e.KeyData, State) is { } action)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                Raise(action);
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left) Raise(State.Primary);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Right) return;
            Focus();
            Raise(JobAction.More);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override AccessibleObject CreateAccessibilityInstance() => new ItemAccessibleObject(this);

        private sealed class ItemAccessibleObject : ControlAccessibleObject
        {
            private readonly JobRow row;
            public ItemAccessibleObject(JobRow row) : base(row) => this.row = row;

            public override AccessibleStates State =>
                base.State | AccessibleStates.Selectable | (row.ContainsFocus ? AccessibleStates.Selected : AccessibleStates.None);
            public override string DefaultAction => row.State.PrimaryText.TrimEnd('…');
            public override void DoDefaultAction() => row.Raise(row.State.Primary);
        }

        private static int LineHeight(Font font) => TextRenderer.MeasureText("Ag", font).Height;
        private Font TitleFont() => new(Font.FontFamily, 9.5f, FontStyle.Bold);
        private Font SmallFont() => new(Font.FontFamily, 8.25f);
        private Font ResultFont() => new(Font.FontFamily, 8.75f);
        private int ButtonHeight() => Math.Max(30, LineHeight(Font) + Edge);

        // Heights follow the font line heights, so nothing clips when text is scaled.
        private (int Head, int Title, int Small, int Result, int Height) Metrics()
        {
            using var title = TitleFont();
            using var small = SmallFont();
            using var result = ResultFont();
            int t = LineHeight(title), s = LineHeight(small), r = LineHeight(result);
            var head = Math.Max(t + 2 + s + 2, ButtonHeight());
            return (head, t, s, r, Edge - 2 + head + 2 + s + 2 + r + Edge - 2);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            var h = ButtonHeight();
            var top = Edge - 2 + (Metrics().Head - h) / 2;
            moreButton.SetBounds(Width - Edge - h, top, h, h);
            var right = moreButton.Left - 6;
            if (editButton.Visible)
            {
                var w = Math.Max(72, editButton.FitWidth);
                editButton.SetBounds(right - w, top, w, h);
                right = editButton.Left - 6;
            }
            var primary = Math.Max(96, primaryButton.FitWidth);
            primaryButton.SetBounds(right - primary, top, primary, h);
        }

        private (Color Tone, Color Tint, string Glyph) Tile() => State.Tone switch
        {
            JobTone.Critical => (Theme.Critical, Theme.CriticalTint, Glyphs.Failed),
            JobTone.Warn => (Theme.Warn, Theme.WarnTint, Glyphs.Warning),
            JobTone.Running => (Theme.Accent, Theme.AccentTint, Glyphs.Transfers),
            _ => (Theme.Idle, Theme.IdleTint, State.Group switch { JobGroup.Scheduled => Glyphs.Calendar, JobGroup.Paused => Glyphs.Pause, _ => Glyphs.Jobs }),
        };

        // Text of a result in its tone; Idle is plain secondary text.
        private static Color Ink(JobTone tone) => tone switch
        {
            JobTone.Critical => Theme.Critical,
            JobTone.Warn => Theme.Warn,
            JobTone.Good => Theme.Good,
            JobTone.Running => Theme.Accent,
            _ => Theme.TextSecondary,
        };

        private static string? ResultGlyph(JobTone tone) => tone switch
        {
            JobTone.Critical => Glyphs.Failed,
            JobTone.Warn => Glyphs.Warning,
            JobTone.Good => Glyphs.Connected,
            JobTone.Running => Glyphs.Transfers,
            _ => null,
        };

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, ClientRectangle);
            using (var edge = new Pen(Theme.BorderSubtle)) g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);

            var m = Metrics();
            using var titleFont = TitleFont();
            using var smallFont = SmallFont();
            using var resultFont = ResultFont();
            const TextFormatFlags oneLine = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;

            var (tone, tint, glyph) = Tile();
            var tile = new Rectangle(Edge, Edge - 2, m.Head, m.Head);
            using (var brush = new SolidBrush(tint))
            using (var path = Drawing.RoundedRect(tile, 7))
                g.FillPath(brush, path);
            using (var icons = Glyphs.Font(12f))
                TextRenderer.DrawText(g, glyph, icons, tile, tone, TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            var x = tile.Right + Edge;
            var top = Edge - 2 + (m.Head - m.Title - 2 - m.Small) / 2;
            var right = primaryButton.Left - Edge;
            TextRenderer.DrawText(g, Title(Job), titleFont, new Rectangle(x, top, Math.Max(0, right - x), m.Title), Theme.TextPrimary, oneLine);

            // The operation as a chip, then the route.
            var chipText = Job.Operation;
            const TextFormatFlags tight = oneLine | TextFormatFlags.NoPadding;
            var chipWidth = TextRenderer.MeasureText(chipText, smallFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 12;
            var line = top + m.Title + 2;
            var chip = new Rectangle(x, line, Math.Min(chipWidth, Math.Max(0, right - x)), m.Small);
            using (var fill = new SolidBrush(Theme.SurfaceSunken))
            using (var edge = new Pen(Theme.BorderSubtle))
            {
                g.FillRectangle(fill, chip);
                g.DrawRectangle(edge, chip.X, chip.Y, chip.Width - 1, chip.Height - 1);
            }
            TextRenderer.DrawText(g, chipText, smallFont, chip, Theme.TextSecondary,
                tight | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            var routeX = chip.Right + 8;
            var routeRoom = Math.Max(0, right - routeX);
            var route = Route(Job);
            // A long path is cut short, never the mark: it says deleted files cannot be got back.
            int Measure(string text, TextFormatFlags flags) => // without the ellipsis flag, which measures next to nothing
                TextRenderer.MeasureText(g, text, smallFont, Size.Empty, flags & ~TextFormatFlags.EndEllipsis).Width;
            var markWidth = JobListModel.PermanentDelete(Job) ? Math.Min(routeRoom, Measure(PermanentMark, tight)) : 0;
            var routeWidth = Math.Min(routeRoom - markWidth, Measure(route, oneLine));
            TextRenderer.DrawText(g, route, smallFont, new Rectangle(routeX, line, routeWidth, m.Small), Theme.TextSecondary, oneLine);
            if (markWidth > 0)
                TextRenderer.DrawText(g, PermanentMark, smallFont, new Rectangle(routeX + routeWidth, line, markWidth, m.Small),
                    Theme.TextSecondary, tight);

            // Under the buttons, so the reason of a failure has the whole width.
            var y = Edge - 2 + m.Head + 2;
            var full = Width - Edge - x;
            TextRenderer.DrawText(g, State.Schedule, smallFont, new Rectangle(x, y, full, m.Small), Theme.TextSecondary, oneLine);
            y += m.Small + 2;
            var mark = ResultGlyph(State.ResultTone);
            var ink = Ink(State.ResultTone);
            if (mark is not null)
                using (var icons = Glyphs.Font(8.75f))
                    TextRenderer.DrawText(g, mark, icons, new Rectangle(x, y, m.Result, m.Result), ink,
                        TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            var indent = mark is null ? 0 : m.Result + 4; // no icon: the text lines up with the lines above
            TextRenderer.DrawText(g, State.Result, resultFont, new Rectangle(x + indent, y, Math.Max(0, full - indent), m.Result),
                ink, oneLine);

            if (Focused && ShowFocusCues) Drawing.FocusRing(g, ClientRectangle);
        }
    }
}

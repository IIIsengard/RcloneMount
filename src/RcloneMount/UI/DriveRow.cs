using System;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // One drive on the Drives page: letter tile · title over status · free space · primary button · ⋯.
    // Painted, except the buttons. What it says comes from DriveListModel.
    internal sealed class DriveRow : UserControl
    {
        private const int Edge = 12;    // between the row's sides, text and buttons
        private const int TileSize = 40;

        private readonly NavButton primaryButton = MakeButton();
        private readonly NavButton moreButton = MakeButton();

        private MountRowStatus status = MountRowStatus.Stopped;
        private bool remoteLost;
        private RcloneRemote? remote;
        private double rate;
        private int uploads;
        // Zero total means "not known": no about support, or not polled yet.
        private long spaceTotal;
        private long spaceUsed;

        public Mount Mount { get; private set; } = new();
        public DriveState State { get; private set; } = null!; // set by the constructor's Bind

        public event EventHandler<DriveAction>? ActionRequested; // never More
        public event EventHandler? MenuRequested;

        // A space poll can land after the drive is gone; only a mounted one shows it.
        internal string SpaceText => status == MountRowStatus.Mounted && spaceTotal > 0
            ? $"{MountRow.FormatBytes(spaceTotal - spaceUsed)} free of {MountRow.FormatBytes(spaceTotal)}" : "";

        public Button PrimaryButton => primaryButton;
        public Button MoreButton => moreButton;

        public DriveRow()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.ListItem;
            BackColor = Theme.SurfaceRaised;
            using (var titleFont = TitleFont())
            using (var statusFont = StatusFont())
                Height = HeightFor(LineHeight(titleFont), LineHeight(statusFont));

            moreButton.Text = "⋯";
            primaryButton.Click += (_, _) => { ReturnFocus(); Raise(State.Primary); };
            moreButton.Click += (_, _) => { ReturnFocus(); Raise(DriveAction.More); };
            Controls.Add(primaryButton);
            Controls.Add(moreButton);
            Bind(Mount, status, remoteLost: false, remote: null);
        }

        private static NavButton MakeButton()
        {
            var b = new NavButton
            {
                TabStop = false, // the row's keys cover both buttons
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
                Cursor = Cursors.Hand,
            };
            b.FlatAppearance.BorderColor = Theme.BorderEmphasis;
            b.FlatAppearance.MouseOverBackColor = Theme.SurfaceSunken;
            b.FlatAppearance.MouseDownBackColor = Theme.SurfaceSunken;
            // A right press, or one dragged off the button, is no click but leaves the focus on it.
            b.MouseUp += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || !b.ClientRectangle.Contains(e.Location))
                    (b.Parent as DriveRow)?.ReturnFocus();
            };
            return b;
        }

        public void Bind(Mount mount, MountRowStatus status, bool remoteLost, RcloneRemote? remote)
        {
            Mount = mount;
            this.status = status;
            this.remoteLost = remoteLost;
            this.remote = remote;
            Describe();
            PerformLayout(); // the button's width follows its text
            Invalidate();
        }

        public void UpdateStats(double bytesPerSecond, int uploadsPending)
        {
            rate = bytesPerSecond;
            uploads = uploadsPending;
            var before = State;
            Describe();
            if (State != before) Invalidate();
        }

        public void UpdateSpace(long totalBytes, long usedBytes)
        {
            if (totalBytes == spaceTotal && usedBytes == spaceUsed) return;
            spaceTotal = totalBytes;
            spaceUsed = usedBytes;
            Invalidate();
        }

        private void Describe()
        {
            // Only a live mount has throughput and space. A detached one's rclone can still be uploading.
            if (status != MountRowStatus.Mounted) { rate = 0; spaceTotal = 0; spaceUsed = 0; }
            if (status is not (MountRowStatus.Mounted or MountRowStatus.Detached)) uploads = 0;

            State = DriveListModel.Describe(Mount, status, remoteLost, uploads, rate);
            primaryButton.Text = DriveListModel.ActionText(State.Primary);
            primaryButton.AccessibleName = $"{primaryButton.Text} {Mount.DriveLetter}";
            moreButton.AccessibleName = $"{DriveListModel.ActionText(DriveAction.More)} {Mount.DriveLetter}";
            // The row's text is painted, so screen readers get it here.
            var name = $"{Mount.DriveLetter} {DriveListModel.Title(Mount)}, {State.Word}";
            AccessibleName = State.Detail.Length == 0 ? name : $"{name}, {State.Detail}";
        }

        private void Raise(DriveAction action)
        {
            if (action == DriveAction.More) MenuRequested?.Invoke(this, EventArgs.Empty);
            else ActionRequested?.Invoke(this, action);
        }

        // A clicked button keeps the focus, and with it Enter, Space and the arrows.
        private void ReturnFocus()
        {
            if (!ContainsFocus) return;
            ActiveControl = null;
            Focus();
        }

        // Up, Down, Home and End are the page's: without this they move focus on by themselves.
        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Enter or Keys.Space or Keys.Delete or Keys.Apps or Keys.Up or Keys.Down or Keys.Home or Keys.End
            || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (DriveListModel.ActionForKey(e.KeyData, State) is { } action)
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
            Raise(DriveAction.More);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override AccessibleObject CreateAccessibilityInstance() => new ItemAccessibleObject(this);

        private sealed class ItemAccessibleObject : ControlAccessibleObject
        {
            private readonly DriveRow row;
            public ItemAccessibleObject(DriveRow row) : base(row) => this.row = row;

            public override AccessibleStates State =>
                base.State | AccessibleStates.Selectable | (row.ContainsFocus ? AccessibleStates.Selected : AccessibleStates.None);
            public override string DefaultAction => DriveListModel.ActionText(row.State.Primary);
            public override void DoDefaultAction() => row.Raise(row.State.Primary);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            var h = Math.Max(30, LineHeight(Font) + Edge);
            var w = Math.Max(104, TextRenderer.MeasureText(primaryButton.Text, primaryButton.Font).Width + 2 * Edge);
            var top = (Height - h) / 2;
            moreButton.SetBounds(Width - Edge - h, top, h, h);
            primaryButton.SetBounds(moreButton.Left - 6 - w, top, w, h);
        }

        private Font TitleFont() => new(Font.FontFamily, 9.75f, FontStyle.Bold);
        private Font StatusFont() => new(Font.FontFamily, 8.25f);
        private static int LineHeight(Font font) => TextRenderer.MeasureText("Ag", font).Height;

        internal static int HeightFor(int titleLine, int statusLine) => Math.Max(62, titleLine + 2 + statusLine + 2 * Edge);

        // Where the painted parts go; an empty rectangle is not drawn.
        internal readonly record struct TextLayout(
            Rectangle Tile, Rectangle Title, Rectangle Word, Rectangle Detail, Rectangle Space, Rectangle Bar);

        // textRight is where the buttons' margin starts; nothing painted passes it.
        internal static TextLayout LayoutText(int textRight, int height, int titleLine, int statusLine,
            int wordWidth, int spaceWidth)
        {
            var tile = new Rectangle(Edge, (height - TileSize) / 2, TileSize, TileSize);
            var textX = tile.Right + Edge;
            var top = (height - titleLine - 2 - statusLine) / 2;
            var statusTop = top + titleLine + 2;

            // Free space is dropped when it would leave the title less than twelve line heights.
            var space = Rectangle.Empty;
            var bar = Rectangle.Empty;
            var right = textRight;
            var column = Math.Max(140, spaceWidth);
            if (spaceWidth > 0 && textRight - textX - column - Edge >= 12 * titleLine)
            {
                var spaceTop = (height - statusLine - 9) / 2;
                space = new Rectangle(textRight - column, spaceTop, column, statusLine);
                bar = new Rectangle(space.X, space.Bottom + 4, column, 5);
                right = space.X - Edge;
            }

            var width = Math.Max(0, right - textX);
            var title = new Rectangle(textX, top, width, titleLine);
            var word = new Rectangle(textX, statusTop, Math.Min(wordWidth, width), statusLine);
            var detail = word.Width < width
                ? new Rectangle(word.Right, statusTop, width - word.Width, statusLine)
                : Rectangle.Empty;

            return new TextLayout(tile, title, word, detail, space, bar);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            using (var back = new SolidBrush(BackColor))
                g.FillRectangle(back, ClientRectangle);
            using (var line = new Pen(Theme.BorderSubtle))
                g.DrawLine(line, Edge, Height - 1, Width - Edge, Height - 1);

            var (tone, tint) = State.Tone switch
            {
                DriveTone.Good => (Theme.Good, Theme.AccentTint),
                DriveTone.Warn => (Theme.Warn, Theme.WarnTint),
                DriveTone.Critical => (Theme.Critical, Theme.CriticalTint),
                _ => (Theme.Idle, Theme.IdleTint),
            };
            // The mockup's connected tile is blue; green is kept for the status word.
            var tileText = State.Tone == DriveTone.Good ? Theme.Accent : tone;

            using var titleFont = TitleFont();
            using var statusFont = StatusFont();
            var spaceLabel = SpaceText;
            var layout = LayoutText(primaryButton.Left - Edge, Height, LineHeight(titleFont), LineHeight(statusFont),
                TextRenderer.MeasureText(State.Word, statusFont).Width,
                spaceLabel.Length == 0 ? 0 : TextRenderer.MeasureText(spaceLabel, statusFont).Width);

            using (var brush = new SolidBrush(tint))
            using (var path = Drawing.RoundedRect(layout.Tile, 8))
                g.FillPath(brush, path);
            using (var letterFont = new Font("Segoe UI Semibold", 13f))
                TextRenderer.DrawText(g, Mount.DriveLetter?.TrimEnd(':'), letterFont, layout.Tile, tileText,
                    TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (remote is not null)
                ProviderVisuals.DrawBadge(g, new Rectangle(layout.Tile.Right - 12, layout.Tile.Bottom - 12, 16, 16), remote);

            const TextFormatFlags oneLine = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, DriveListModel.Title(Mount), titleFont, layout.Title, Theme.TextPrimary, oneLine);
            TextRenderer.DrawText(g, State.Word, statusFont, layout.Word, tone, oneLine);
            if (!layout.Detail.IsEmpty && State.Detail.Length > 0)
                TextRenderer.DrawText(g, "· " + State.Detail, statusFont, layout.Detail, Theme.TextSecondary, oneLine);

            if (!layout.Space.IsEmpty)
            {
                TextRenderer.DrawText(g, spaceLabel, statusFont, layout.Space, Theme.TextSecondary, oneLine);
                using (var track = new SolidBrush(Theme.BorderEmphasis))
                using (var path = Drawing.RoundedRect(layout.Bar, 2))
                    g.FillPath(track, path);
                var used = Math.Clamp((double)spaceUsed / spaceTotal, 0, 1);
                if (used > 0)
                {
                    using var fill = new SolidBrush(used >= 0.95 ? Theme.Critical : used >= 0.85 ? Theme.Warn : Theme.Accent);
                    var filled = layout.Bar with { Width = Math.Max(4, (int)(layout.Bar.Width * used)) };
                    using var path = Drawing.RoundedRect(filled, 2);
                    g.FillPath(fill, path);
                }
            }

            if (Focused && ShowFocusCues) Drawing.FocusRing(g, ClientRectangle);
        }
    }
}

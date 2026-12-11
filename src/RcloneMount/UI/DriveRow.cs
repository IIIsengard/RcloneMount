using System;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // One drive: a row on the Drives page (letter tile · title over status · free space · primary button · ⋯),
    // or a tile on the Accounts page (letter and title · free space · buttons).
    // Painted, except the buttons. What it says comes from DriveListModel.
    internal sealed class DriveRow : UserControl
    {
        private const int Edge = 12;    // between the row's sides, text and buttons
        private const int TileSize = 40;
        private const int Gap = 10;     // between a tile's three parts

        private readonly Button primaryButton;
        private readonly Button moreButton;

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
            ? $"{FormatBytes(spaceTotal - spaceUsed)} free of {FormatBytes(spaceTotal)}" : "";

        // Compact size label: 1024-based, one decimal for GB and up (rclone's own convention).
        internal static string FormatBytes(long bytes)
        {
            if (bytes < 1024L) return $"{bytes} B";
            string[] units = { "KB", "MB", "GB", "TB", "PB" };
            double v = bytes;
            var i = -1;
            do { v /= 1024.0; i++; } while (v >= 1024.0 && i < units.Length - 1);
            return i >= 2 ? $"{v:0.0} {units[i]}" : $"{v:0} {units[i]}";
        }

        public Button PrimaryButton => primaryButton;
        public Button MoreButton => moreButton;

        public bool Tile { get; }

        public DriveRow() : this(tile: false) { }

        public DriveRow(bool tile)
        {
            Tile = tile;
            primaryButton = MakeButton(tile);
            moreButton = MakeButton(tile);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.ListItem;
            BackColor = Theme.SurfaceRaised;
            using (var titleFont = TitleFont())
            using (var statusFont = StatusFont())
                Height = tile
                    ? 2 * Edge + HeadHeight(LineHeight(titleFont), LineHeight(statusFont)) + Gap
                        + 2 * LineHeight(statusFont) + Gap + ButtonHeight()
                    : HeightFor(LineHeight(titleFont), LineHeight(statusFont));

            moreButton.Text = "⋯";
            primaryButton.Click += (_, _) => { ReturnFocus(); Raise(State.Primary); };
            moreButton.Click += (_, _) => { ReturnFocus(); Raise(DriveAction.More); };
            Controls.Add(primaryButton);
            Controls.Add(moreButton);
            Bind(Mount, status, remoteLost: false, remote: null);
        }

        private static Button MakeButton(bool tile)
        {
            var b = tile ? new GlyphButton() : (Button)new NavButton();
            b.TabStop = false; // the row's keys cover both buttons
            b.FlatStyle = FlatStyle.Flat;
            b.UseVisualStyleBackColor = false;
            b.BackColor = Theme.SurfaceRaised;
            b.ForeColor = Theme.TextPrimary;
            b.Cursor = Cursors.Hand;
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

        // A new tile starts with what the drive's other row already knows, not with an empty bar.
        public void TakeStats(DriveRow other)
        {
            (rate, uploads, spaceTotal, spaceUsed) = (other.rate, other.uploads, other.spaceTotal, other.spaceUsed);
            Describe();
            Invalidate();
        }

        private void Describe()
        {
            // Only a live mount has throughput and space. A detached one's rclone can still be uploading.
            if (status != MountRowStatus.Mounted) { rate = 0; spaceTotal = 0; spaceUsed = 0; }
            if (status is not (MountRowStatus.Mounted or MountRowStatus.Detached)) uploads = 0;

            State = DriveListModel.Describe(Mount, status, remoteLost, uploads, rate);
            primaryButton.Text = DriveListModel.ActionText(State.Primary);
            if (primaryButton is GlyphButton glyphed)
                glyphed.Glyph = State.Primary switch
                {
                    DriveAction.Open => Glyphs.Folder,
                    DriveAction.Connect => Glyphs.Power,
                    DriveAction.Edit => Glyphs.Edit,
                    _ => Glyphs.Refresh,
                };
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
            || (Tile && keyData is Keys.Left or Keys.Right) || base.IsInputKey(keyData);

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
            var h = ButtonHeight();
            if (Tile)
            {
                var y = Height - Edge - h;
                moreButton.SetBounds(Width - Edge - h, y, h, h);
                primaryButton.SetBounds(Edge, y, Math.Max(0, moreButton.Left - 6 - Edge), h);
                return;
            }
            var w = Math.Max(104, TextRenderer.MeasureText(primaryButton.Text, primaryButton.Font).Width + 2 * Edge);
            var top = (Height - h) / 2;
            moreButton.SetBounds(Width - Edge - h, top, h, h);
            primaryButton.SetBounds(moreButton.Left - 6 - w, top, w, h);
        }

        private int ButtonHeight() => Math.Max(Tile ? 28 : 30, LineHeight(Font) + Edge);
        private static int HeadHeight(int titleLine, int statusLine) => Math.Max(TileSize, titleLine + 2 + statusLine);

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

            if (Tile) { PaintTile(g); return; }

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
                DrawBar(g, layout.Bar);
            }

            if (Focused && ShowFocusCues) Drawing.FocusRing(g, ClientRectangle);
        }

        private void PaintTile(Graphics g)
        {
            g.Clear(Theme.SurfaceBase); // what shows outside the round corners
            using (var card = Drawing.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 8))
            {
                using var back = new SolidBrush(BackColor);
                g.FillPath(back, card);
                using var edge = new Pen(Theme.BorderSubtle);
                g.DrawPath(edge, card);
            }

            var (tone, tint, letter, glyph) = State.Tone switch
            {
                DriveTone.Good => (Theme.Good, Theme.AccentTint, Theme.Accent, Glyphs.Connected),
                DriveTone.Warn => (Theme.Warn, Theme.WarnTint, Theme.Warn, Glyphs.Warning),
                DriveTone.Critical => (Theme.Critical, Theme.CriticalTint, Theme.Critical, Glyphs.Failed),
                _ => (Theme.TextSecondary, Theme.SurfaceSunken, Theme.TextSecondary, Glyphs.Power),
            };
            using var titleFont = TitleFont();
            using var statusFont = StatusFont();
            using var wordFont = new Font(statusFont, State.Tone == DriveTone.Idle ? FontStyle.Regular : FontStyle.Bold);
            int titleLine = LineHeight(titleFont), statusLine = LineHeight(statusFont);
            var head = HeadHeight(titleLine, statusLine);

            const TextFormatFlags oneLine = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
            const TextFormatFlags centred = TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

            var square = new Rectangle(Edge, Edge + (head - TileSize) / 2, TileSize, TileSize);
            using (var brush = new SolidBrush(tint))
            using (var path = Drawing.RoundedRect(square, 7))
            {
                g.FillPath(brush, path);
                if (State.Tone == DriveTone.Idle)
                {
                    using var edge = new Pen(Theme.BorderSubtle);
                    g.DrawPath(edge, path);
                }
            }
            using (var letterFont = new Font("Segoe UI Semibold", 14f))
                TextRenderer.DrawText(g, Mount.DriveLetter?.TrimEnd(':'), letterFont, square, letter, centred);

            var x = square.Right + Gap;
            var top = Edge + (head - titleLine - 2 - statusLine) / 2;
            TextRenderer.DrawText(g, DriveListModel.TileTitle(Mount), titleFont,
                new Rectangle(x, top, Width - x - Edge, titleLine), Theme.TextPrimary, oneLine);

            var statusTop = top + titleLine + 2;
            var mark = new Rectangle(x, statusTop, statusLine, statusLine);
            using (var glyphFont = Glyphs.Font(8.25f))
                TextRenderer.DrawText(g, glyph, glyphFont, mark, tone, centred | TextFormatFlags.NoPadding);
            // No padding: a tile is narrow, and "2 uploads waiting" has to fit beside the word.
            const TextFormatFlags tight = oneLine | TextFormatFlags.NoPadding;
            var wordX = mark.Right + 4;
            var wordWidth = Math.Min(Width - wordX - Edge,
                TextRenderer.MeasureText(g, State.Word, wordFont, Size.Empty, TextFormatFlags.NoPadding).Width);
            TextRenderer.DrawText(g, State.Word, wordFont, new Rectangle(wordX, statusTop, wordWidth, statusLine), tone, tight);
            var detail = DriveListModel.TileDetail(State, Mount, uploads);
            var detailX = wordX + wordWidth + 4;
            var rest = Width - Edge / 2 - detailX;
            if (detail.Length > 0 && rest > statusLine)
                TextRenderer.DrawText(g, "· " + detail, statusFont, new Rectangle(detailX, statusTop, rest, statusLine),
                    Theme.TextSecondary, tight);

            var body = new Rectangle(Edge, Edge + head + Gap, Width - 2 * Edge, 2 * statusLine);
            if (SpaceText.Length > 0)
            {
                TextRenderer.DrawText(g, SpaceText, statusFont, body with { Height = statusLine }, Theme.TextSecondary, oneLine);
                DrawBar(g, new Rectangle(body.X, body.Y + statusLine + 5, body.Width, 6));
            }
            else
                TextRenderer.DrawText(g, DriveListModel.TileNote(State, Mount, uploads), statusFont, body, Theme.TextSecondary,
                    TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis
                    | TextFormatFlags.TextBoxControl);

            if (Focused && ShowFocusCues)
            {
                using var ring = new Pen(Theme.Accent, 2);
                using var path = Drawing.RoundedRect(new RectangleF(1, 1, Width - 3, Height - 3), 8);
                g.DrawPath(ring, path);
            }
        }

        private void DrawBar(Graphics g, Rectangle bar)
        {
            using (var track = new SolidBrush(Theme.BorderEmphasis))
            using (var path = Drawing.RoundedRect(bar, bar.Height / 2f))
                g.FillPath(track, path);
            var used = Math.Clamp((double)spaceUsed / spaceTotal, 0, 1);
            if (used <= 0) return;
            using var fill = new SolidBrush(used >= 0.95 ? Theme.Critical : used >= 0.85 ? Theme.Warn : Theme.Accent);
            using var filled = Drawing.RoundedRect(bar with { Width = Math.Max(bar.Height, (int)(bar.Width * used)) }, bar.Height / 2f);
            g.FillPath(fill, filled);
        }
    }
}

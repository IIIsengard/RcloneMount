using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // One account in the list of the Accounts page: badge · name · its drives' state in words.
    // Owner-painted so the accent bar + tint look consistent regardless of the system theme.
    public class RemoteRow : UserControl
    {
        private const int BadgeSize = 28;

        private bool selected;
        private bool hover;
        private AccountStatus status = new("", "", DriveTone.Idle, "");

        public RcloneRemote? Remote { get; private set; }

        public event EventHandler? Clicked;

        public bool IsSelected
        {
            get => selected;
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        public RemoteRow()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            using (var name = NameFont())
            using (var sub = SubFont())
                Height = Math.Max(52, LineHeight(name) + LineHeight(sub) + 18);
            Margin = new Padding(12, 0, 0, 2);
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.ListItem;
            BackColor = Theme.SurfaceBase;
            MouseEnter += (_, _) => { hover = true; Invalidate(); };
            MouseLeave += (_, _) => { hover = false; Invalidate(); };
            Click += (_, _) => Activate();
        }

        private Font NameFont() => new(Font.FontFamily, 9.75f, FontStyle.Bold);
        private Font SubFont() => new(Font.FontFamily, 8.75f);
        private static int LineHeight(Font font) => TextRenderer.MeasureText("Ag", font).Height;

        private void Activate() => Clicked?.Invoke(this, EventArgs.Empty);

        // Arrows, Home and End are the list's (see MainForm): without this they move focus on by themselves.
        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.Enter or Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyData is Keys.Enter or Keys.Space)
            {
                e.Handled = true;
                Activate();
            }
            base.OnKeyDown(e);
        }

        protected override void OnEnter(EventArgs e) { base.OnEnter(e); Invalidate(); }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override AccessibleObject CreateAccessibilityInstance() => new ItemAccessibleObject(this);

        private sealed class ItemAccessibleObject : ControlAccessibleObject
        {
            private readonly RemoteRow row;
            public ItemAccessibleObject(RemoteRow row) : base(row) => this.row = row;

            public override AccessibleStates State =>
                base.State | AccessibleStates.Selectable | (row.IsSelected ? AccessibleStates.Selected : AccessibleStates.None);
            public override string DefaultAction => "Select";
            public override void DoDefaultAction() => row.Activate();
        }

        internal void Bind(RcloneRemote remote, AccountStatus status)
        {
            Remote = remote;
            this.status = status;
            // The row is painted: screen readers get the name, the service and the state in words.
            var type = ProviderVisuals.FriendlyType(remote.Type);
            var words = status.Text.Replace(" ·", ",");
            AccessibleName = string.Join(", ", new[] { remote.Name, type, words }.Where(p => p.Length > 0));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            g.Clear(Theme.SurfaceBase);
            var bg = selected ? Theme.AccentTint
                   : hover    ? Theme.RailHoverBg
                              : Theme.SurfaceBase;
            using (var brush = new SolidBrush(bg))
            using (var path = Drawing.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 4))
                g.FillPath(brush, path);

            // Accent bar on left when selected
            if (selected)
            {
                using var accent = new SolidBrush(Theme.Accent);
                using var path = Drawing.RoundedRect(new RectangleF(2, (Height - 20) / 2f, 3, 20), 1.5f);
                g.FillPath(accent, path);
            }

            var badge = new Rectangle(10, (Height - BadgeSize) / 2, BadgeSize, BadgeSize);
            ProviderVisuals.DrawBadge(g, badge, Remote);

            using var nameFont = NameFont();
            using var subFont = SubFont();
            const TextFormatFlags oneLine = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis
                | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            var x = badge.Right + 10;
            var width = Math.Max(0, Width - x - 8);
            int nameLine = LineHeight(nameFont), subLine = LineHeight(subFont);
            var top = (Height - nameLine - 2 - subLine) / 2;
            TextRenderer.DrawText(g, Remote?.Name ?? "", nameFont, new Rectangle(x, top, width, nameLine),
                Theme.TextPrimary, oneLine);

            var tone = status.Tone switch
            {
                DriveTone.Good => Theme.Good,
                DriveTone.Warn => Theme.Warn,
                DriveTone.Critical => Theme.Critical,
                _ => Theme.TextSecondary,
            };
            var at = x;
            foreach (var (text, colour) in new[]
                { (status.Plain, Theme.TextSecondary), (status.Toned, tone), (status.Suffix, Theme.TextSecondary) })
            {
                if (text.Length == 0 || at >= x + width) continue;
                // Measured without EndEllipsis: with it and no room, every text comes out tiny.
                var part = TextRenderer.MeasureText(g, text, subFont, Size.Empty,
                    oneLine & ~TextFormatFlags.EndEllipsis).Width;
                TextRenderer.DrawText(g, text, subFont, new Rectangle(at, top + nameLine + 2, x + width - at, subLine),
                    colour, oneLine);
                at += part;
            }

            if (Focused && ShowFocusCues) Drawing.FocusRing(g, ClientRectangle);
        }
    }
}

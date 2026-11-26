using System;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.Models;

namespace RcloneMount.UI
{
    // A single row in the left rail of the Mounts page: badge + name + subtitle + status dot.
    // Owner-painted so the accent bar + tint look consistent regardless of the system theme.
    public class RemoteRow : UserControl
    {
        private bool selected;
        private bool hover;

        public RcloneRemote? Remote { get; private set; }
        public int MountsCount { get; private set; }
        public int RunningCount { get; private set; }
        private string? note; // shown instead of the provider type

        public event EventHandler? Clicked;

        public bool IsSelected
        {
            get => selected;
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        public RemoteRow()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Height = 50;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.ListItem;
            BackColor = Theme.SurfaceBase;
            MouseEnter += (_, _) => { hover = true; Invalidate(); };
            MouseLeave += (_, _) => { hover = false; Invalidate(); };
            Click += (_, _) => Activate();
        }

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

        public void Bind(RcloneRemote remote, int mountsCount, int runningCount, string? note = null)
        {
            this.note = note;
            Remote = remote;
            MountsCount = mountsCount;
            RunningCount = runningCount;
            // The row is painted, and its status is a coloured dot: screen readers get both in words.
            var running = mountsCount == 0 ? "" : $", {runningCount} of {mountsCount} running";
            AccessibleName = $"{remote.Name}, {FormatSubtitle().Replace(" ·", ",")}{running}";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Background — hover / selected tint
            var bg = selected ? Theme.RailActiveBg
                   : hover    ? Theme.RailHoverBg
                              : Theme.SurfaceBase;
            using (var brush = new SolidBrush(bg))
                g.FillRectangle(brush, ClientRectangle);

            // Accent bar on left when selected
            if (selected)
            {
                using var accent = new SolidBrush(Theme.Accent);
                g.FillRectangle(accent, new Rectangle(0, 8, 3, Height - 16));
            }

            const int padX = 10;
            const int badgeSize = 32;
            var badge = new Rectangle(padX + 2, (Height - badgeSize) / 2, badgeSize, badgeSize);
            ProviderVisuals.DrawBadge(g, badge, Remote);

            // Labels
            var textX = badge.Right + 10;
            var textRight = Width - 24; // reserve room for status dot
            var textW = textRight - textX;

            var nameFont = new Font(Font.FontFamily, 9.5f, FontStyle.Bold);
            var subFont  = new Font(Font.FontFamily, 8.25f);

            var name = Remote?.Name ?? "";
            var sub  = FormatSubtitle();

            TextRenderer.DrawText(g, name, nameFont,
                new Rectangle(textX, 8, textW, 18), Theme.TextPrimary,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextFormatFlags.Top);
            TextRenderer.DrawText(g, sub, subFont,
                new Rectangle(textX, 26, textW, 16), Theme.TextTertiary,
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextFormatFlags.Top);

            nameFont.Dispose();
            subFont.Dispose();

            // Status dot
            var dot = new Rectangle(Width - 22, (Height - 8) / 2, 8, 8);
            var dotColor = ResolveStatusColor(out var tintColor);
            using (var tint = new SolidBrush(tintColor))
                g.FillEllipse(tint, Rectangle.Inflate(dot, 3, 3));
            using (var solid = new SolidBrush(dotColor))
                g.FillEllipse(solid, dot);

            // Bottom hairline
            using var line = new Pen(Theme.BorderSubtle);
            g.DrawLine(line, textX, Height - 1, Width - 8, Height - 1);

            if (Focused && ShowFocusCues) Drawing.FocusRing(g, ClientRectangle);
        }

        private string FormatSubtitle()
        {
            var type = note ?? ProviderVisuals.FriendlyType(Remote?.Type);
            var count = MountsCount == 0 ? "no mounts" : MountsCount == 1 ? "1 mount" : $"{MountsCount} mounts";
            return type.Length == 0 ? count : $"{type} · {count}";
        }

        private Color ResolveStatusColor(out Color tint)
        {
            if (MountsCount == 0) { tint = Color.FromArgb(0, Theme.IdleTint); return Color.FromArgb(80, Theme.Idle); }
            if (RunningCount == MountsCount) { tint = Theme.GoodTint; return Theme.Good; }
            if (RunningCount == 0) { tint = Theme.IdleTint; return Theme.Idle; }
            tint = Theme.WarnTint; return Theme.Warn;
        }
    }
}

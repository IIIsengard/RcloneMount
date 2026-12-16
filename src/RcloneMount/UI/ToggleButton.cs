using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // Button with a typed on/off state that carries its own visual toggle. Replaces
    // the older Button+Tag<bool>+MakeToggleButton pattern so callers can just read
    // btn.Checked or write btn.Checked = true instead of casting Tag through helpers.
    // Also fires CheckedChanged (like a CheckBox) so subscribers don't need to poll.
    public sealed class ToggleButton : Button
    {
        private bool checkedState;

        public event EventHandler? CheckedChanged;

        public bool Checked
        {
            get => checkedState;
            set
            {
                if (checkedState == value) return;
                checkedState = value;
                ApplyVisual();
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        // Skips the CheckedChanged event — for initial state during Load, where we
        // don't want the persistence hook fighting the value we're restoring.
        public void SetCheckedSilent(bool value)
        {
            checkedState = value;
            ApplyVisual();
        }

        // When true (default), clicking flips Checked. Set false for radio-group members
        // where the click handler enforces group behaviour (self on, others off) and the
        // ToggleButton shouldn't independently toggle itself.
        public bool AutoToggle { get; set; } = true;

        // Drawn as a switch that says On or Off; screen readers get a check box.
        public bool Switch { get; init; }

        private string State => checkedState ? "On" : "Off";

        public ToggleButton()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            ApplyVisual();
            Click += (_, _) => { if (AutoToggle) Checked = !Checked; };
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (!Switch) return base.GetPreferredSize(proposedSize);
            var (track, gap) = (Font.Height * 2, Font.Height / 2);
            var state = Math.Max(Measure("On"), Measure("Off"));
            return new Size(gap + track + gap + Measure(Text) + gap + state + gap, Font.Height + 14);
        }

        private int Measure(string text) =>
            TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;

        // Colours are read from Theme here, so a live theme switch reaches a switch.
        protected override void OnPaint(PaintEventArgs e)
        {
            if (!Switch) { base.OnPaint(e); return; }
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.SurfaceRaised);
            var (size, gap) = (Font.Height, Font.Height / 2);
            var track = new Rectangle(gap, (Height - size) / 2, size * 2, size);
            var knob = new Rectangle(checkedState ? track.Right - size + 3 : track.X + 3, track.Y + 3, size - 6, size - 6);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Drawing.RoundedRect(track, size / 2f))
            using (var back = new SolidBrush(checkedState ? Theme.AccentFill : Theme.SurfaceRaised))
            using (var edge = new Pen(checkedState ? Theme.AccentFill : Theme.TextSecondary))
            {
                g.FillPath(back, path);
                g.DrawPath(edge, path);
            }
            using (var dot = new SolidBrush(checkedState ? Theme.TextOnAccent : Theme.TextSecondary))
                g.FillEllipse(dot, knob);

            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left
                | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            var stateWidth = Math.Max(Measure("On"), Measure("Off"));
            var x = track.Right + gap;
            var label = Math.Min(Measure(Text), Width - x - gap - stateWidth);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, label, Height),
                Enabled ? Theme.TextPrimary : Theme.TextSecondary, flags);
            TextRenderer.DrawText(g, State, Font, new Rectangle(x + label + gap, 0, stateWidth, Height),
                Theme.TextSecondary, flags);
            if (Focused) Drawing.FocusRing(g, ClientRectangle);
        }

        protected override AccessibleObject CreateAccessibilityInstance() =>
            Switch ? new Accessible(this) : base.CreateAccessibilityInstance();

        private sealed class Accessible : ButtonBaseAccessibleObject
        {
            private readonly ToggleButton toggle;
            public Accessible(ToggleButton toggle) : base(toggle) => this.toggle = toggle;
            public override AccessibleRole Role => AccessibleRole.CheckButton;
            public override AccessibleStates State =>
                toggle.checkedState ? base.State | AccessibleStates.Checked : base.State;
        }

        private void ApplyVisual()
        {
            if (checkedState)
            {
                BackColor = Theme.AccentTint;
                ForeColor = Theme.Accent;
                FlatAppearance.BorderColor = Theme.Accent;
            }
            else
            {
                BackColor = Theme.SurfaceRaised;
                ForeColor = Theme.TextPrimary;
                FlatAppearance.BorderColor = Theme.BorderEmphasis;
            }
            Invalidate();
            if (Switch && IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }
    }
}

using System.Drawing;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // One segment of a filter bar: a radio button, so arrows move between them and screen readers
    // hear which is chosen. Painted, so it reads the theme when it draws.
    internal sealed class SegmentButton : RadioButton
    {
        public SegmentButton(string text, int height)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Text = text;
            AutoSize = false;
            Appearance = Appearance.Button;
            Font = new Font(Font.FontFamily, 8.5f);
            Margin = Padding.Empty;
            Cursor = Cursors.Hand;
            Size = new Size(TextRenderer.MeasureText(text, Font).Width + 22, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var back = new SolidBrush(Checked ? Theme.AccentTint : Theme.SurfaceRaised))
                e.Graphics.FillRectangle(back, ClientRectangle);
            using (var line = new Pen(Theme.BorderEmphasis))
                e.Graphics.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Checked ? Theme.Accent : Theme.TextPrimary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (Focused && ShowFocusCues) Drawing.FocusRing(e.Graphics, ClientRectangle);
        }
    }
}

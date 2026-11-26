using System.Windows.Forms;

namespace RcloneMount.UI
{
    // A borderless button (top tabs, service list footer) whose keyboard focus can be seen:
    // the flat style's own focus mark is too faint without a border.
    internal sealed class NavButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Focused && ShowFocusCues) Drawing.FocusRing(e.Graphics, ClientRectangle);
        }
    }
}

using System;
using System.Drawing;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // Forces a TextBox to render with a dark background by intercepting WM_ERASEBKGND
    // and painting the client rect in Theme.SurfaceRaised before the OS Edit control
    // has a chance to blit its default (white) background. That erase also covers the
    // box's own border while a placeholder is showing, so the border is drawn after WM_PAINT.
    internal sealed class TextBoxDarkChrome : NativeWindow
    {
        private const int WM_PAINT = 0x000F;
        private const int WM_ERASEBKGND = 0x0014;
        private readonly TextBox tb;

        private TextBoxDarkChrome(TextBox tb)
        {
            this.tb = tb;
            if (tb.IsHandleCreated) AssignHandle(tb.Handle);
            else tb.HandleCreated += (_, _) => AssignHandle(tb.Handle);
            tb.HandleDestroyed += (_, _) => ReleaseHandle();
        }

        public static void Attach(TextBox tb)
        {
            if (tb.Tag as string == "dark-chrome") return;
            tb.Tag = "dark-chrome";
            var _ = new TextBoxDarkChrome(tb);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_ERASEBKGND)
            {
                try
                {
                    using var g = Graphics.FromHdc(m.WParam);
                    using var bg = new SolidBrush(Theme.SurfaceRaised);
                    g.FillRectangle(bg, tb.ClientRectangle);
                    m.Result = (IntPtr)1;
                    return;
                }
                catch { }
            }
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT)
            {
                using var g = Graphics.FromHwnd(m.HWnd);
                using var pen = new Pen(Theme.Idle);
                g.DrawRectangle(pen, 0, 0, tb.ClientSize.Width - 1, tb.ClientSize.Height - 1);
            }
        }
    }
}

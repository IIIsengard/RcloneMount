using System;
using System.Drawing;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // The warning on an account that still uses rclone's shared Google key. The steps that follow
    // the guide appear once the user asks how.
    internal sealed class KeyNotice : Panel
    {
        private const int Edge = 12, IconWidth = 26;

        private readonly Label lead = Line("Uses rclone's shared Google key, which stops working in 2026.");
        private readonly Label rest = Line("Your own key takes about 10 minutes to set up.");
        private readonly Label steps = Line("In the guide you get a Client ID and Client Secret. Then click Edit, paste both, "
            + "save, and choose Reconnect under ⋯. Publish the Google app (Audience > Publish App); apps left in Testing "
            + "lose sign-in after a week.");
        private bool stepsShown;

        public GlyphButton HowButton { get; } = new() { Text = "Show me how" };

        public KeyNotice()
        {
            BackColor = Theme.WarnTint;
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            lead.Font = new Font(lead.Font, FontStyle.Bold);
            steps.Visible = false;
            Controls.AddRange(new Control[] { lead, rest, steps, HowButton });
            HowButton.Click += (_, _) => ShowSteps(true);
        }

        private static Label Line(string text) => new()
        {
            Text = text,
            AutoSize = true,
            UseMnemonic = false,
            ForeColor = Theme.TextPrimary,
            BackColor = Color.Transparent,
        };

        public void ShowSteps(bool show)
        {
            if (stepsShown == show) return;
            steps.Visible = stepsShown = show;
            Fit(Width);
        }

        // Height follows the wrapped text, so nothing is clipped at any width or scaling.
        public void Fit(int width)
        {
            HowButton.Fit();
            var x = Edge + IconWidth;
            var room = Math.Max(100, width - x - HowButton.Width - 2 * Edge);
            foreach (var label in new[] { lead, rest, steps }) label.MaximumSize = new Size(room, 0);
            Size Of(Label l) => l.GetPreferredSize(new Size(room, 0));
            Size first = Of(lead), second = Of(rest);
            var oneLine = first.Width + second.Width <= room;
            var text = oneLine ? Math.Max(first.Height, second.Height) : first.Height + second.Height;
            if (stepsShown) text += 4 + Of(steps).Height;
            var height = Math.Max(text, HowButton.Height) + 16;
            var top = (height - text) / 2;
            lead.Location = new Point(x, top);
            rest.Location = oneLine ? new Point(x + first.Width, top) : new Point(x, top + first.Height);
            steps.Location = new Point(x, rest.Top + second.Height + 4);
            HowButton.Location = new Point(width - Edge - HowButton.Width, (height - HowButton.Height) / 2);
            Size = new Size(width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.SurfaceBase);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var back = new SolidBrush(BackColor))
            using (var path = Drawing.RoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 6))
                g.FillPath(back, path);
            using var icons = Glyphs.Font(10f);
            TextRenderer.DrawText(g, Glyphs.Key, icons, new Rectangle(Edge, 0, IconWidth, Height), Theme.Warn,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }
}

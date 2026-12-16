using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // A button with an icon before its text, painted so the icon can use the icon font.
    // Colours are the usual Button ones, so a live theme switch reaches it; Primary reads Theme.
    internal sealed class GlyphButton : Button
    {
        private const int Edge = 12, IconGap = 6;
        private const TextFormatFlags Measured = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        private string glyph = "";
        private bool hover;

        public string Glyph
        {
            get => glyph;
            set { glyph = value; Invalidate(); }
        }

        public bool Primary { get; set; }

        // Ring on any focus, not only after a key: for the Add drive panel, which has always shown it.
        public bool RingOnFocus { get; set; }

        public GlyphButton()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            BackColor = Theme.SurfaceRaised;
            ForeColor = Theme.TextPrimary;
            Cursor = Cursors.Hand;
            FlatAppearance.BorderColor = Theme.BorderEmphasis;
            FlatAppearance.MouseOverBackColor = Theme.SurfaceSunken;
            FlatAppearance.MouseDownBackColor = Theme.SurfaceSunken;
        }

        // What the icon, the text and the room around them need.
        public int FitWidth => (glyph.Length == 0 ? 0 : IconSize().Width + IconGap)
            + TextRenderer.MeasureText(Text, Font, Size.Empty, Measured).Width + 2 * Edge;

        // Sizes the button to its icon and text.
        public void Fit() => Size = new Size(FitWidth, Math.Max(28, TextRenderer.MeasureText("Ag", Font).Height + 12));

        private Size IconSize()
        {
            using var font = Glyphs.Font(Font.SizeInPoints);
            return TextRenderer.MeasureText(glyph, font, Size.Empty, Measured);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var filled = Primary && Enabled;
            var fill = filled ? (hover ? Theme.AccentFillHover : Theme.AccentFill)
                : hover && Enabled ? FlatAppearance.MouseOverBackColor : BackColor;
            var colour = !Enabled ? Theme.TextSecondary : filled ? Theme.TextOnAccent : ForeColor;

            g.Clear(Parent?.BackColor ?? BackColor); // what shows outside the round corners
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = Drawing.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 4))
            {
                using var back = new SolidBrush(fill);
                g.FillPath(back, path);
                if (FlatAppearance.BorderSize > 0 && !filled)
                {
                    using var pen = new Pen(Enabled ? FlatAppearance.BorderColor : Theme.BorderSubtle);
                    g.DrawPath(pen, path);
                }
            }

            var textWidth = TextRenderer.MeasureText(Text, Font, Size.Empty, Measured).Width;
            var icon = glyph.Length == 0 ? 0 : IconSize().Width + IconGap;
            var x = Math.Max(2, (Width - icon - textWidth) / 2);
            const TextFormatFlags centred = Measured | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            if (icon > 0)
            {
                using var font = Glyphs.Font(Font.SizeInPoints);
                TextRenderer.DrawText(g, glyph, font, new Rectangle(x, 0, icon, Height), colour, centred);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x + icon, 0, Math.Max(0, Width - x - icon), Height), colour,
                centred | TextFormatFlags.EndEllipsis);

            if (Focused && (ShowFocusCues || RingOnFocus))
            {
                // Inside a filled button an accent ring would not show: use the text colour there.
                using var ring = new Pen(filled ? Theme.TextOnAccent : Theme.Accent, 2);
                using var path = Drawing.RoundedRect(new RectangleF(2, 2, Width - 5, Height - 5), 3);
                g.DrawPath(ring, path);
            }
        }
    }

    // One full-width line on the Accounts page that can be pressed: icon · name · detail · state · chevron.
    internal sealed class AccountLine : Button
    {
        private const int Edge = 12, IconWidth = 20;
        private string glyph = "", title = "", detail = "", end = "";
        private bool critical, chevron;

        public AccountLine()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            BackColor = Theme.SurfaceRaised;
            Cursor = Cursors.Hand;
            Height = Math.Max(40, TextRenderer.MeasureText("Ag", Font).Height + 22);
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        public void Show(string glyph, string title, string detail, string end, bool critical = false, bool chevron = false)
        {
            if ((this.glyph, this.title, this.detail, this.end, this.critical, this.chevron) ==
                (glyph, title, detail, end, critical, chevron)) return; // job progress asks often
            (this.glyph, this.title, this.detail, this.end, this.critical, this.chevron) =
                (glyph, title, detail, end, critical, chevron);
            // Painted, so screen readers get it here. Text stays empty: "&" in a job's name is no mnemonic.
            AccessibleName = string.Join(", ", new[] { title, detail, end }.Where(p => p.Length > 0));
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Theme.SurfaceBase);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = Drawing.RoundedRect(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), 6))
            {
                using var back = new SolidBrush(BackColor);
                g.FillPath(back, path);
                using var pen = new Pen(Theme.BorderSubtle);
                g.DrawPath(pen, path);
            }

            const TextFormatFlags line = TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter
                | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
            using var bold = new Font(Font, FontStyle.Bold);
            // Not with the drawing flags: measured with EndEllipsis and no room, every text comes out tiny.
            const TextFormatFlags measure = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            using var icons = Glyphs.Font(9.75f);
            var right = Width - Edge;
            if (chevron)
            {
                right -= IconWidth;
                TextRenderer.DrawText(g, Glyphs.ChevronRight, icons, new Rectangle(right, 0, IconWidth, Height),
                    Theme.TextSecondary, line | TextFormatFlags.Right);
                right -= 4;
            }
            var endWidth = TextRenderer.MeasureText(g, end, Font, Size.Empty, measure).Width;
            right -= endWidth;
            TextRenderer.DrawText(g, end, Font, new Rectangle(right, 0, endWidth, Height),
                critical ? Theme.Critical : Theme.TextSecondary, line);
            right -= Edge;

            var x = Edge;
            TextRenderer.DrawText(g, glyph, icons, new Rectangle(x, 0, IconWidth, Height), Theme.TextSecondary, line);
            x += IconWidth + 6;
            // The name keeps at least half of the room, so a long detail cannot push it out.
            var room = Math.Max(0, right - x);
            var titleWidth = Math.Min(TextRenderer.MeasureText(g, title, bold, Size.Empty, measure).Width,
                Math.Max(room / 2, room - TextRenderer.MeasureText(g, detail, Font, Size.Empty, measure).Width - Edge));
            TextRenderer.DrawText(g, title, bold, new Rectangle(x, 0, titleWidth, Height), Theme.TextPrimary, line);
            x += titleWidth + Edge;
            if (right > x)
                TextRenderer.DrawText(g, detail, Font, new Rectangle(x, 0, right - x, Height), Theme.TextSecondary, line);

            if (Focused && ShowFocusCues)
            {
                using var ring = new Pen(Theme.Accent, 2);
                using var path = Drawing.RoundedRect(new RectangleF(1, 1, Width - 3, Height - 3), 6);
                g.DrawPath(ring, path);
            }
        }
    }
}

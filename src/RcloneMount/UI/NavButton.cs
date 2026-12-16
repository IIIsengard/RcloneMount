using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    internal enum NavTone { Plain, Warning, Critical }

    // A borderless button (side bar, drive and queue rows, service list footer) whose keyboard focus can be
    // seen: the flat style's own focus mark is too faint without a border. A side-bar item also paints an
    // icon left of its text, a count on the right and a bar on the page that is open.
    internal sealed class NavButton : Button
    {
        private const int Edge = 8; // room right of the count, and between it and the page name
        private static readonly Font IconFont = Glyphs.Font(10f);
        private static readonly Font BadgeFont = new(SystemFonts.MessageBoxFont!.FontFamily, 8f);

        private string glyph = "";
        private int count;
        private string word = "";
        private bool current;

        internal NavTone Tone { get; private set; }

        internal bool Current
        {
            set { current = value; Invalidate(); }
        }

        internal void SetGlyph(string value)
        {
            glyph = value;
            Padding = new Padding(10 + Measure(glyph, IconFont) + 6, 0, 0, 0);
        }

        // A count of 0 shows nothing. The accessible name says in words what the colour says.
        internal void SetBadge(int value, string unit, NavTone tone, string? accessibleName)
        {
            AccessibleName = accessibleName;
            if ((count, word, Tone) == (value, unit, tone)) return;
            (count, word, Tone) = (value, unit, tone);
            Invalidate();
        }

        // "1 failed", or just "1" where the word does not fit beside the page name (150 %).
        internal string BadgeShown
        {
            get
            {
                if (count == 0) return "";
                if (word.Length == 0) return count.ToString();
                using var bold = new Font(Font, FontStyle.Bold); // measured as the open page, so it never changes on selection
                var room = Width - Padding.Left - Measure(Text, bold) - Edge * 2;
                var full = $"{count} {word}";
                return Pill(full).Width <= room ? full : count.ToString();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (glyph.Length > 0) PaintItem(e.Graphics);
            if (Focused && ShowFocusCues) Drawing.FocusRing(e.Graphics, ClientRectangle);
        }

        private void PaintItem(Graphics g)
        {
            const TextFormatFlags Middle = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            if (current)
            {
                using var bar = new SolidBrush(Theme.Accent);
                g.FillRectangle(bar, 0, Height / 5, 3, Height - Height / 5 * 2);
            }
            TextRenderer.DrawText(g, glyph, IconFont, new Rectangle(10, 0, Padding.Left, Height),
                current ? Theme.Accent : Theme.TextSecondary, Middle);

            var shown = BadgeShown;
            if (shown.Length == 0) return;
            var size = Pill(shown);
            var pill = new Rectangle(Width - Edge - size.Width, (Height - size.Height) / 2, size.Width, size.Height);
            var (ink, fill) = Tone switch
            {
                NavTone.Warning => (Theme.Warn, Theme.WarnTint),
                NavTone.Critical => (Theme.Critical, Theme.CriticalTint),
                _ => (Theme.TextTertiary, Color.Empty),
            };
            if (!fill.IsEmpty)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var brush = new SolidBrush(fill);
                using var path = Drawing.RoundedRect(pill, pill.Height / 2f);
                g.FillPath(brush, path);
            }
            TextRenderer.DrawText(g, shown, BadgeFont, pill, ink, Middle | TextFormatFlags.HorizontalCenter);
        }

        private static Size Pill(string text)
        {
            var size = TextRenderer.MeasureText(text, BadgeFont, Size.Empty, TextFormatFlags.NoPadding);
            return new Size(size.Width + 12, size.Height + 2);
        }

        private static int Measure(string text, Font font) =>
            TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width;
    }
}

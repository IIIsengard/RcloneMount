using System.Drawing;
using System.Windows.Forms;

namespace RcloneMount.UI
{
    // What a themed menu item shows left of its text.
    internal sealed record MenuIcon(string Glyph, bool Critical = false);

    // The drive menu and the tray menu in the app's colours. Read at paint time, so a theme switch
    // reaches a menu that is already open.
    internal sealed class ThemedMenuRenderer : ToolStripRenderer
    {
        private const string CheckGlyph = "\uE73E";

        public static ToolStripMenuItem Item(string text, string glyph, bool critical = false) =>
            // The blank image makes WinForms ask for the icon to be painted, in its own DPI-scaled place.
            new(text) { Tag = new MenuIcon(glyph, critical), Image = new Bitmap(16, 16) };

        private static Color TextColour(ToolStripItem item) =>
            !item.Enabled ? Theme.TextSecondary
            : item.Tag is MenuIcon { Critical: true } ? Theme.Critical
            : Theme.TextPrimary;

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var back = new SolidBrush(Theme.SurfaceRaised);
            e.Graphics.FillRectangle(back, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Theme.BorderEmphasis);
            e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        // The selected item, by mouse or keyboard: a fill and an accent outline.
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            var area = new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height - 1);
            using var back = new SolidBrush(Theme.SurfaceSunken);
            using var pen = new Pen(Theme.Accent);
            e.Graphics.FillRectangle(back, area);
            e.Graphics.DrawRectangle(pen, area);
        }

        // Not base: it paints disabled text in the system grey, unreadable on a dark menu.
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            var isKeys = e.Item is ToolStripMenuItem item && e.Text != item.Text;
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle,
                isKeys ? Theme.TextSecondary : TextColour(e.Item), e.TextFormat);
        }

        protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
        {
            if (e.Item.Tag is not MenuIcon icon) { base.OnRenderItemImage(e); return; }
            DrawGlyph(e.Graphics, icon.Glyph, e.ImageRectangle,
                icon.Critical || !e.Item.Enabled ? TextColour(e.Item) : Theme.TextSecondary);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) =>
            DrawGlyph(e.Graphics, CheckGlyph, e.ImageRectangle, TextColour(e.Item));

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            if (e.Item is not null) e.ArrowColor = TextColour(e.Item);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(Theme.BorderEmphasis);
            var y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }

        private static void DrawGlyph(Graphics g, string glyph, Rectangle area, Color colour)
        {
            using var font = Glyphs.Font(9f);
            TextRenderer.DrawText(g, glyph, font, area, colour, TextFormatFlags.HorizontalCenter |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoClipping);
        }
    }
}

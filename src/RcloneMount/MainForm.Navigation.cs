using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using RcloneMount.UI;

namespace RcloneMount
{
    // Public: xUnit theories take it as a parameter.
    public enum AppPage { Drives, Transfers, Jobs, Accounts, Log, Settings, About }

    // The left column: brand on top, the main pages under it, Log, Settings and About at the bottom.
    // Every page is a plain panel; only the one ShowPage picks is visible.
    public partial class MainForm
    {
        private Dictionary<AppPage, (Panel Page, Button Item)> pages = null!;
        private AppPage currentPage;
        private int driveAttention;
        private Panel? speedFooter;

        private void BuildNavigation(Panel nav, Panel content)
        {
            pages = new();
            FlowLayoutPanel Column(DockStyle dock) => new()
            {
                Dock = dock,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(8, 0, 8, 8),
                BackColor = Theme.SurfaceSunken,
            };
            var main = Column(DockStyle.Top);
            var bottom = Column(DockStyle.Bottom);
            foreach (var page in Enum.GetValues<AppPage>())
            {
                var panel = new Panel
                {
                    Dock = DockStyle.Fill,
                    BackColor = Theme.SurfaceBase,
                    Visible = false,
                    AutoScroll = page is AppPage.Settings or AppPage.About,
                };
                var item = MakePillTab(page.ToString(), isActive: false);
                item.SetGlyph(page switch
                {
                    AppPage.Drives => Glyphs.Drive,
                    AppPage.Transfers => Glyphs.Transfers,
                    AppPage.Jobs => Glyphs.Jobs,
                    AppPage.Accounts => Glyphs.Account,
                    AppPage.Log => Glyphs.Log,
                    AppPage.Settings => Glyphs.Settings,
                    _ => Glyphs.About,
                });
                // A mouse click moves focus off the item; a keyboard user stays on it.
                item.Click += (_, e) =>
                {
                    ShowPage(page);
                    if (e is MouseEventArgs) content.Focus();
                };
                (page < AppPage.Log ? main : bottom).Controls.Add(item);
                content.Controls.Add(panel);
                pages[page] = (panel, item);
            }

            var brand = new Panel { Dock = DockStyle.Top, BackColor = Color.Transparent };
            var brandIcon = new Panel { Location = new Point(16, 14), Size = new Size(24, 24), BackColor = Color.Transparent };
            brandIcon.Paint += (_, e) =>
            {
                e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.DrawIcon(AppIcon.Get(24), new Rectangle(0, 0, 24, 24));
            };
            var brandName = new Label { Text = "RcloneMount", Location = new Point(48, 17), AutoSize = true, Font = new Font(Font.FontFamily, 10f, FontStyle.Bold), ForeColor = Theme.TextPrimary, BackColor = Color.Transparent };
            brand.Height = Math.Max(24, 3 + brandName.PreferredHeight) + 28;
            // At large text sizes the name needs the icon's room.
            if (brandName.Left + brandName.PreferredWidth > LayoutMetrics.NavWidth - 2)
            {
                brandIcon.Visible = false;
                brandName.Left = brandIcon.Left;
            }
            brand.Controls.Add(brandIcon);
            brand.Controls.Add(brandName);

            speedFooter = BuildSpeedFooter();
            TransfersChanged += UpdateNavBadges;

            // Docked last-added first: the border, the brand, the speeds, then the two columns. Tab order is the add order.
            nav.Controls.Add(main);
            nav.Controls.Add(bottom);
            nav.Controls.Add(speedFooter);
            nav.Controls.Add(brand);
            nav.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.BorderSubtle });
        }

        // Download and upload speed under a rule, at the foot of the column. Painted, so each number can be bold.
        private Panel BuildSpeedFooter()
        {
            var plain = new Font(Font.FontFamily, 8.25f);
            var bold = new Font(plain, FontStyle.Bold);
            var line = Math.Max(TextRenderer.MeasureText("Ag", plain).Height, TextRenderer.MeasureText("Ag", bold).Height);
            var footer = new Panel { Dock = DockStyle.Bottom, Height = line * 2 + 19, BackColor = Color.Transparent };
            footer.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawLine(pen, 8, 0, footer.Width - 9, 0);
                var y = 8;
                foreach (var (arrow, rate, word) in new[] { ("↓", aggregateDownBytesPerSecond, "down"), ("↑", aggregateUpBytesPerSecond, "up") })
                {
                    var x = 16;
                    foreach (var (text, font, color) in new[]
                    {
                        (arrow, plain, Theme.TextSecondary),
                        (Services.RcloneStatsPoller.FormatRate(rate), bold, Theme.TextPrimary),
                        (word, plain, Theme.TextTertiary),
                    })
                    {
                        TextRenderer.DrawText(e.Graphics, text, font, new Point(x, y), color, TextFormatFlags.NoPadding);
                        x += TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width + 6;
                    }
                    y += line + 2;
                }
            };
            footer.AccessibleName = SpeedText();
            return footer;
        }

        private string SpeedText() =>
            $"Download {Services.RcloneStatsPoller.FormatRate(aggregateDownBytesPerSecond)}, upload {Services.RcloneStatsPoller.FormatRate(aggregateUpBytesPerSecond)}";

        private void ShowSpeeds()
        {
            if (speedFooter is null || speedFooter.AccessibleName == SpeedText()) return;
            speedFooter.AccessibleName = SpeedText();
            speedFooter.Invalidate();
        }

        // Ctrl+1…6 open the pages from Drives to Settings, Ctrl+Tab and Ctrl+Shift+Tab step through all of them;
        // Ctrl+N and Ctrl+F act on the Drives page.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData is >= (Keys.Control | Keys.D1) and <= (Keys.Control | Keys.D6))
            {
                OpenFromKeyboard((AppPage)((keyData & Keys.KeyCode) - Keys.D1));
                return true;
            }
            if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab))
            {
                var step = keyData.HasFlag(Keys.Shift) ? pages.Count - 1 : 1;
                OpenFromKeyboard((AppPage)(((int)currentPage + step) % pages.Count));
                return true;
            }
            if (currentPage == AppPage.Drives)
            {
                if (keyData == (Keys.Control | Keys.N) && addDriveBtn.Enabled)
                {
                    BtnAddMount_Click(addDriveBtn, EventArgs.Empty);
                    return true;
                }
                if (keyData == (Keys.Control | Keys.F))
                {
                    driveFilter.Focus();
                    driveFilter.SelectAll();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OpenFromKeyboard(AppPage page)
        {
            ShowPage(page);
            pages[page].Item.Focus(); // not left on the page that went away, where Del would still act
        }

        // The Drives item counts the drives that need attention, so it shows from every page.
        private void ShowDriveAttention(int count)
        {
            driveAttention = count;
            UpdateNavBadges();
        }

        private void UpdateNavBadges()
        {
            if (pages is null) return; // the side bar was never built
            void Show(AppPage page, int count, string unit, NavTone tone, string says) =>
                ((NavButton)pages[page].Item).SetBadge(count, unit, tone, count == 0 ? null : $"{page}, {says}");
            void Total(AppPage page, int count, string noun) =>
                Show(page, count, "", NavTone.Plain, $"{count} {noun}{(count == 1 ? "" : "s")}");

            if (driveAttention > 0)
                Show(AppPage.Drives, driveAttention, "", NavTone.Warning,
                    $"{driveAttention} need{(driveAttention == 1 ? "s" : "")} attention");
            else Total(AppPage.Drives, mounts.Count, "drive");
            var failed = FailedTodayCount;
            Show(AppPage.Transfers, failed, "failed", NavTone.Critical, $"{failed} failed today");
            Total(AppPage.Jobs, jobs.Count, "job");
            Total(AppPage.Accounts, remotes.Count, "account");
        }

        private void ShowPage(AppPage page)
        {
            currentPage = page;
            foreach (var (each, (panel, item)) in pages)
            {
                panel.Visible = each == page;
                SetPillActive(item, each == page);
            }
            if (page == AppPage.Log) ScrollLogToEnd();
            else if (page == AppPage.Settings) RefreshBackupsList();
        }
    }
}

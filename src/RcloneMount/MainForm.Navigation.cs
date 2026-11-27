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
            brand.Controls.Add(brandIcon);
            brand.Controls.Add(brandName);

            // Docked last-added first: the border, the brand, then the two columns. Tab order is the add order.
            nav.Controls.Add(main);
            nav.Controls.Add(bottom);
            nav.Controls.Add(brand);
            nav.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.BorderSubtle });
        }

        // Ctrl+1…6 open the pages from Drives to Settings; Ctrl+N and Ctrl+F act on the Drives page.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData is >= (Keys.Control | Keys.D1) and <= (Keys.Control | Keys.D6))
            {
                var page = (AppPage)((keyData & Keys.KeyCode) - Keys.D1);
                ShowPage(page);
                pages[page].Item.Focus(); // not left on the page that went away, where Del would still act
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

        // The Drives item counts the drives that need attention, so it shows from every page.
        private void ShowDriveAttention(int count)
        {
            if (pages is null) return; // the side bar was never built
            var item = pages[AppPage.Drives].Item;
            item.Text = count == 0 ? "Drives" : $"Drives · {count}";
            item.AccessibleName = count == 0 ? null : $"Drives, {count} need attention";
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

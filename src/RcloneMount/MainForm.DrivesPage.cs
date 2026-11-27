using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount
{
    // The Drives page: every drive letter in one list, grouped so the ones needing attention come first.
    // A row is kept per mount and only moved, so a refresh never takes the focus away from it.
    public partial class MainForm
    {
        private FlowLayoutPanel driveList = null!;
        private TextBox driveFilter = null!;
        private Label driveSummary = null!;
        private Button addDriveBtn = null!;
        private Label driveNoMatch = null!;
        private ContextMenuStrip? driveMenu;

        private void BuildDrivesPage(Panel page)
        {
            page.Padding = new Padding(12, 4, 0, 0);
            static int Line(Font font) => TextRenderer.MeasureText("Ag", font).Height;

            var title = new Label { Text = "Drives", AutoSize = true, Font = new Font(Font.FontFamily, 15f, FontStyle.Bold), ForeColor = Theme.TextPrimary };
            driveSummary = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 8.75f), ForeColor = Theme.TextSecondary };
            driveSummary.Top = Line(title.Font) + 2;

            driveFilter = new TextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
                Font = new Font(Font.FontFamily, 9f),
                PlaceholderText = "Filter drives",
                AccessibleName = "Filter drives",
            };
            driveFilter.TextChanged += (_, _) => ArrangeDrives();
            var filterHost = new Panel { Size = new Size(220, driveFilter.PreferredHeight + 10), BackColor = Theme.SurfaceRaised, Padding = new Padding(8, 5, 8, 5) };
            filterHost.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawRectangle(pen, 0, 0, filterHost.Width - 1, filterHost.Height - 1);
            };
            filterHost.Controls.Add(driveFilter);

            addDriveBtn = MakeToolbarButton("+ Add drive", primary: false);
            addDriveBtn.ForeColor = Theme.Accent;
            addDriveBtn.FlatAppearance.BorderColor = Theme.Accent;
            addDriveBtn.Size = new Size(Math.Max(100, TextRenderer.MeasureText(addDriveBtn.Text, addDriveBtn.Font).Width + 24), filterHost.Height);
            addDriveBtn.Click += BtnAddMount_Click;

            var header = new Panel { Dock = DockStyle.Top, Height = driveSummary.Top + Line(driveSummary.Font) + 12, BackColor = Theme.SurfaceBase };
            header.Controls.AddRange(new Control[] { title, driveSummary, filterHost, addDriveBtn });
            header.Resize += (_, _) =>
            {
                addDriveBtn.Location = new Point(header.Width - addDriveBtn.Width, 4);
                filterHost.Location = new Point(addDriveBtn.Left - 8 - filterHost.Width, 4);
            };

            driveList = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Theme.SurfaceBase,
                AccessibleRole = AccessibleRole.List,
                AccessibleName = "Drives",
            };
            foreach (var group in Enum.GetValues<DriveGroup>())
                driveList.Controls.Add(new Label
                {
                    Tag = group,
                    Visible = false,
                    AutoSize = true,
                    Font = new Font(Font.FontFamily, 8.75f, FontStyle.Bold),
                    ForeColor = Theme.TextSecondary,
                    Margin = new Padding(0, 12, 0, 6),
                });
            driveNoMatch = new Label
            {
                Text = "No drives match",
                Visible = false,
                AutoSize = true,
                Font = new Font(Font.FontFamily, 9f),
                ForeColor = Theme.TextTertiary,
                Margin = new Padding(0, 24, 0, 0),
            };
            driveList.Controls.Add(driveNoMatch);
            driveList.Resize += (_, _) =>
            {
                foreach (var row in driveList.Controls.OfType<DriveRow>()) row.Width = DriveRowWidth();
            };

            page.Controls.Add(driveList);
            page.Controls.Add(header); // docks first, above the list
            (header.TabIndex, driveList.TabIndex) = (0, 1);
        }

        // From Width, not ClientSize: the same whether or not the scrollbar shows yet.
        private int DriveRowWidth() => driveList.Width - SystemInformation.VerticalScrollBarWidth;

        // Rebinds every row to its mount, adds and drops rows, then regroups them.
        private void RefreshDrives()
        {
            if (driveList is null) return; // the page was never built
            var rows = driveList.Controls.OfType<DriveRow>().ToDictionary(r => r.Mount.Id);
            driveList.SuspendLayout();
            foreach (var m in mounts)
            {
                if (!rows.Remove(m.Id, out var row)) driveList.Controls.Add(row = NewDriveRow());
                row.Bind(m, GetMountStatusEnum(m), MountRemoteLost(m), remotes.FirstOrDefault(r => r.Name == m.RemoteName));
            }
            foreach (var gone in rows.Values)
            {
                driveList.Controls.Remove(gone);
                gone.Dispose();
            }
            driveSummary.Text = DriveListModel.Summary(driveList.Controls.OfType<DriveRow>().Select(r => r.State).ToList());
            ArrangeDrives();
            driveList.ResumeLayout();
        }

        private DriveRow NewDriveRow()
        {
            var row = new DriveRow { TabStop = false, Margin = Padding.Empty, Width = DriveRowWidth() };
            row.ActionRequested += async (_, action) => await RunDriveActionAsync(row.Mount, action);
            row.MenuRequested += (_, _) => ShowDriveMenu(row);
            row.KeyDown += DriveRow_KeyDown;
            row.Enter += (_, _) => SetDriveTabStop(row);
            return row;
        }

        // Groups in their order, rows by drive letter inside each. What the filter leaves out is hidden.
        private void ArrangeDrives()
        {
            var rows = driveList.Controls.OfType<DriveRow>().ToList();
            var index = 0;
            foreach (var group in Enum.GetValues<DriveGroup>())
            {
                var inGroup = rows.Where(r => r.State.Group == group)
                    .OrderBy(r => r.Mount.DriveLetter, StringComparer.OrdinalIgnoreCase).ToList();
                var shown = inGroup.Count(DriveShown);
                var header = driveList.Controls.OfType<Label>().First(l => Equals(l.Tag, group));
                var name = group switch
                {
                    DriveGroup.NeedsAttention => "Needs attention",
                    DriveGroup.Connected => "Connected",
                    _ => "Not connected",
                };
                header.Text = $"{name}  {shown}";
                header.Visible = shown > 0;
                driveList.Controls.SetChildIndex(header, index++);
                foreach (var row in inGroup)
                {
                    row.Visible = DriveShown(row);
                    driveList.Controls.SetChildIndex(row, index++);
                }
            }
            driveNoMatch.Visible = rows.Count > 0 && !rows.Any(DriveShown);
            SetDriveTabStop(null);
        }

        // Not Visible: that is also false while the page is hidden.
        private bool DriveShown(DriveRow row) => DriveListModel.Matches(row.Mount, driveFilter.Text);

        // The rows the filter lets through, top down.
        private IEnumerable<DriveRow> DriveRows() => driveList.Controls.OfType<DriveRow>().Where(DriveShown);

        // The list is one Tab stop: the given row, else the one that has it, else the first one shown.
        private void SetDriveTabStop(DriveRow? stop)
        {
            var shown = DriveRows().ToList();
            stop ??= shown.FirstOrDefault(r => r.TabStop) ?? shown.FirstOrDefault();
            foreach (var row in driveList.Controls.OfType<DriveRow>()) row.TabStop = row == stop;
        }

        private void DriveRow_KeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is not DriveRow from || e.Modifiers != Keys.None) return;
            var shown = DriveRows().ToList();
            var at = shown.IndexOf(from);
            int? to = e.KeyCode switch
            {
                Keys.Up => at - 1,
                Keys.Down => at + 1,
                Keys.Home => 0,
                Keys.End => shown.Count - 1,
                _ => null,
            };
            if (to is not { } index || shown.Count == 0) return;
            e.Handled = true;
            var row = shown[Math.Clamp(index, 0, shown.Count - 1)];
            row.Select();
            driveList.ScrollControlIntoView(row);
        }

        // Mount Ids with an action running. Created on first use: test shells skip field initializers.
        private HashSet<string>? drivesBusy;

        // The existing actions, with their confirmations and the pending-uploads guard. One at a time per
        // drive: a double-click or a held Enter must not ask twice or stop a drive the first one restarted.
        private async Task RunDriveActionAsync(Mount m, DriveAction action)
        {
            if (action == DriveAction.Open) { OpenDrive(m); return; }
            if (!(drivesBusy ??= new(StringComparer.Ordinal)).Add(m.Id)) return;
            try
            {
                switch (action)
                {
                    case DriveAction.Connect or DriveAction.TryAgain: await MountAsync(m); break;
                    case DriveAction.Disconnect: await UnmountAsync(m); break;
                    case DriveAction.Edit: await EditMountAsync(m); break;
                    case DriveAction.Remove: await RemoveMountAsync(m); break;
                    case DriveAction.Reconnect:
                        await UnmountAsync(m);
                        // Still up when the user kept it at the uploads prompt, or the unmount failed.
                        if (mountService is { } service && !service.IsMounted(m)) await MountAsync(m);
                        break;
                }
            }
            finally { drivesBusy.Remove(m.Id); }
        }

        private void ShowDriveMenu(DriveRow row)
        {
            driveMenu?.Dispose(); // closed by now: only one menu is open at a time
            driveMenu = BuildDriveMenu(row);
            driveMenu.Show(row.MoreButton, new Point(0, row.MoreButton.Height));
        }

        // The ⋯ menu. What cannot be done for this drive now is left out.
        private ContextMenuStrip BuildDriveMenu(DriveRow row)
        {
            var m = row.Mount;
            var menu = new ContextMenuStrip();
            void Add(string text, Action click, string? keys = null)
            {
                var item = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys };
                item.Click += (_, _) => click();
                menu.Items.Add(item);
            }
            async void Run(DriveAction action) => await RunDriveActionAsync(m, action);

            if (row.State.Toggle is { } toggle) Add(DriveListModel.ActionText(toggle), () => Run(toggle), "Space");
            Add(DriveListModel.ActionText(DriveAction.Edit), () => Run(DriveAction.Edit));
            menu.Items.Add(new ToolStripSeparator());
            // As OpenTransferDialog needs, from a remote rclone can find.
            if (jobService is not null && configService is not null && remotes.Count > 0 && !MountRemoteLost(m))
            {
                foreach (var (text, op) in new[]
                {
                    ("Copy from here…", TransferOperation.Copy),
                    ("Sync from here…", TransferOperation.Sync),
                    ("Move from here…", TransferOperation.Move),
                    ("Check against… (read-only)", TransferOperation.Check),
                    ("Bisync with… (two-way)", TransferOperation.Bisync),
                })
                    Add(text, () => OpenTransferDialog(m, op));
                menu.Items.Add(new ToolStripSeparator());
            }
            Add("Show account", () =>
            {
                selectedRemoteName = m.RemoteName;
                RebuildRailSelection();
                RefreshDetail();
                ShowPage(AppPage.Accounts);
            });
            Add("Show log", () => ShowPage(AppPage.Log));
            menu.Items.Add(new ToolStripSeparator());
            Add(DriveListModel.ActionText(DriveAction.Remove), () => Run(DriveAction.Remove), "Del");
            return menu;
        }
    }
}

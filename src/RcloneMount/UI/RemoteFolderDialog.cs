using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // Picks a folder in an account, one level at a time.
    public class RemoteFolderDialog : Form
    {
        private const int MaxErrorLength = 200;

        private readonly Func<string, CancellationToken, Task<IReadOnlyList<string>>> list;
        private readonly string remoteName;
        private readonly Label lblPath;
        private readonly Label lblStatus;
        private readonly ListBox lstFolders;
        private readonly Button btnUp;
        private readonly Button btnUse;
        private string current = "";
        private CancellationTokenSource? loading;

        public string SelectedPath { get; private set; } = "";

        internal RemoteFolderDialog(string remoteName, string startPath,
            Func<string, CancellationToken, Task<IReadOnlyList<string>>> list)
        {
            this.remoteName = remoteName;
            this.list = list;
            current = startPath;
            Icon = AppIcon.Get();
            Text = "Choose a folder";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = LogicalToDeviceUnits(new Size(420, 420));
            var width = ClientSize.Width - 24;

            lblPath = new Label { UseMnemonic = false, AutoEllipsis = true, AutoSize = false, Width = width, Height = Font.Height + 4 };
            btnUp = Flat("Up one level");
            btnUp.Click += (_, _) => Open(ParentOf(current));
            lstFolders = new ListBox
            {
                Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "Folders",
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Font.Height + 6,
            };
            lstFolders.DrawItem += DrawFolder;
            lstFolders.DoubleClick += (_, _) => OpenSelected();
            lblStatus = new Label { UseMnemonic = false, AutoSize = true, MaximumSize = new Size(width, 0) };
            btnUse = Flat("Use this folder");
            btnUse.Click += (_, _) =>
            {
                SelectedPath = lstFolders.SelectedItem is string name ? Child(current, name) : current;
                DialogResult = DialogResult.OK;
                Close();
            };
            var btnCancel = Flat("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.Click += (_, _) => Close();

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, AutoSize = true };
            buttons.Controls.AddRange(new Control[] { btnCancel, btnUse });
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(8) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.AddRange(new Control[] { lblPath, btnUp, lstFolders, lblStatus, buttons });
            Controls.Add(layout);

            AcceptButton = btnUse;
            CancelButton = btnCancel;
            DialogTheme.Apply(this);
            ActiveControl = lstFolders;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Open(current);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            loading?.Cancel(); // stops rclone
            base.OnFormClosed(e);
        }

        // Enter opens the selected folder rather than choosing it; Backspace goes up.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (lstFolders.Focused && keyData == Keys.Enter && lstFolders.SelectedItem is not null) { OpenSelected(); return true; }
            if (lstFolders.Focused && keyData == Keys.Back && btnUp.Enabled) { Open(ParentOf(current)); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OpenSelected()
        {
            if (lstFolders.SelectedItem is string name) Open(Child(current, name));
        }

        private async void Open(string path)
        {
            loading?.Cancel();
            var cts = loading = new CancellationTokenSource();
            current = path;
            lblPath.Text = path.Length == 0 ? remoteName : $"{remoteName}: {path}";
            btnUp.Enabled = path.Length > 0;
            btnUse.Enabled = false;
            lstFolders.Items.Clear();
            Status("Loading folders…", Theme.TextSecondary);
            try
            {
                // Off the UI thread: starting a process can stall on an antivirus scan.
                var folders = await Task.Run(() => list(path, cts.Token));
                if (cts.IsCancellationRequested) return; // closed, or another folder was opened
                lstFolders.Items.AddRange(folders.Cast<object>().ToArray());
                btnUse.Enabled = true;
                Status(folders.Count == 0 ? "No folders here." : "", Theme.TextSecondary);
            }
            catch (Exception ex)
            {
                if (cts.IsCancellationRequested) return;
                Status("Couldn't list this folder. " + ErrorLine(ex.Message), Theme.Critical);
            }
        }

        private void Status(string text, Color colour)
        {
            lblStatus.ForeColor = colour;
            lblStatus.Text = text;
        }

        // rclone's error as one short line without secrets. Redacted first: cutting could halve a secret.
        private static string ErrorLine(string message)
        {
            var line = DiagnosticBundle.RedactLogLine(message).Split('\n')
                .Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
            line = Regex.Replace(line, @"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d(\.\d+)? \w+ *: *", "");
            return line.Length <= MaxErrorLength ? line : line[..(MaxErrorLength - 1)] + "…";
        }

        // "" is the account's root. A leading "/" (an absolute SFTP path) is kept.
        private static string Child(string path, string name) =>
            path.Length == 0 || path.EndsWith('/') ? path + name : path + "/" + name;

        private static string ParentOf(string path)
        {
            var trimmed = path.TrimEnd('/');
            var slash = trimmed.LastIndexOf('/');
            return slash < 0 ? "" : slash == 0 ? (trimmed.Length > 0 ? "/" : "") : trimmed[..slash];
        }

        private void DrawFolder(object? sender, DrawItemEventArgs e)
        {
            var selected = (e.State & DrawItemState.Selected) != 0;
            using (var back = new SolidBrush(selected ? Theme.AccentFill : Theme.SurfaceRaised))
                e.Graphics.FillRectangle(back, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, (string)lstFolders.Items[e.Index], lstFolders.Font, e.Bounds,
                    selected ? Theme.TextOnAccent : Theme.TextPrimary,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        }

        private static Button Flat(string text) => new()
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 2, 6, 2),
        };
    }
}

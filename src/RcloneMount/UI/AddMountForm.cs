using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // Add or edit a drive: a borderless panel down the right edge of the owner window.
    public class AddMountForm : Form
    {
        internal const string MaxSizeHint = "e.g. 10G, 500M, off. A bare number is KiB.";
        internal const string MinFreeHint = "e.g. 20G. A bare number is KiB.";

        // "Keep files on this PC": the label, the rclone cache mode behind it, and what it means.
        private static readonly (string Label, string Mode, string Help)[] Keeps =
        {
            ("No", "off", "Nothing is kept on this PC. Some apps cannot save files on such a drive."),
            ("Only changes", "writes", "Files you change stay on this PC until they are uploaded. Other files are read from the cloud each time."),
            ("Files you open", "full", "Files you open stay on this PC for a while, so apps work as they do on a local disk and uploads survive a dropped connection. Recommended."),
        };

        private readonly IReadOnlyList<RcloneRemote> remotes;
        private readonly IReadOnlyList<Mount> otherMounts;
        private readonly ThemedDropDown cbRemote;
        private readonly TextBox txtRemotePath;
        private readonly ThemedDropDown cbDriveLetter;
        private readonly TextBox txtExtraFlags;
        private readonly TextBox txtCacheDir;
        private readonly TextBox txtCacheMax;
        private readonly TextBox txtCacheMinFree;
        private readonly Label lblError;
        private readonly ToggleButton chkAutoMount;
        private readonly Button btnOk;
        private readonly Button btnCancel;
        private readonly Button btnBrowseFolder;
        private readonly Button btnAdvanced;
        private readonly Label lblAdvanced;
        private readonly Control advanced;
        private readonly Label lblTitle;
        private readonly Label lblKeep;
        private readonly Label lblFolder;
        private readonly Segment[] segments;
        private readonly int panelWidth;
        private readonly int contentWidth;
        private readonly bool editing;
        // Kept as stored until a segment is picked: rclone has a "minimal" mode no segment stands for.
        private string cacheMode;

        public Mount? Result { get; private set; }

        // Lists the folders under account:path. Set from the owner's rclone when the panel opens.
        internal Func<string, string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>>? ListFolders { get; set; }

        public AddMountForm(IReadOnlyList<RcloneRemote> remotes, Mount? existing = null, IEnumerable<Mount>? allMounts = null)
        {
            this.remotes = remotes;
            // Everything except the mount we're editing — those letters are the ones
            // we must NOT reoffer, or we'd let the user create two mounts fighting for
            // the same drive letter and racing on startup.
            this.otherMounts = (allMounts ?? Array.Empty<Mount>())
                .Where(m => existing is null || !ReferenceEquals(m, existing))
                .ToList();
            editing = existing is not null;
            cacheMode = existing?.VfsCacheMode ?? "full";
            Icon = AppIcon.Get();
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            MaximizeBox = false;
            MinimizeBox = false;

            panelWidth = LogicalToDeviceUnits(440);
            var pad = LogicalToDeviceUnits(24);
            contentWidth = panelWidth - pad * 2 - SystemInformation.VerticalScrollBarWidth;
            ClientSize = new Size(panelWidth, LogicalToDeviceUnits(640));
            var bold = new Font(Font, FontStyle.Bold);
            var heading = new Font(Font.FontFamily, Font.Size * 1.4f, FontStyle.Bold);
            Disposed += (_, _) => { bold.Dispose(); heading.Dispose(); };

            // Header
            lblTitle = new Label
            {
                UseMnemonic = false, AutoEllipsis = true, AutoSize = false, Font = heading,
                Height = heading.Height + 4, TextAlign = ContentAlignment.MiddleLeft,
            };
            var btnClose = new Button
            {
                Text = Glyphs.Close, Font = Glyphs.Font(9f), AccessibleName = "Close",
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, DialogResult = DialogResult.Cancel,
            };
            var lead = Help("It appears in File Explorer as a drive letter. Nothing is copied ahead of time.");

            cbRemote = DropDown("Account", contentWidth);
            foreach (var r in remotes)
                cbRemote.AddItem(r.Type.Length == 0 ? r.Name : $"{r.Name} ({ProviderVisuals.FriendlyType(r.Type)})");

            // Folder. The box has focus when the panel opens, where its placeholder does not draw,
            // so the line under it says what empty means.
            lblFolder = Help("");
            txtRemotePath = new TextBox { Text = existing?.RemotePath ?? "", AccessibleName = "Folder" };
            btnBrowseFolder = Flat("Browse…");
            btnBrowseFolder.AccessibleName = "Browse for a folder";
            btnBrowseFolder.Click += (_, _) => BrowseFolder();

            cbDriveLetter = DropDown("Drive letter", LogicalToDeviceUnits(120));
            foreach (var letter in AvailableDriveLetters())
                cbDriveLetter.AddItem(letter + ":");

            // Keep files on this PC
            segments = Keeps.Select(k => new Segment { Text = k.Label, AccessibleName = "Keep files on this PC: " + k.Label }).ToArray();
            var segmentRow = new TableLayoutPanel
            {
                ColumnCount = segments.Length, AutoSize = true, Margin = Padding.Empty,
                MinimumSize = new Size(contentWidth, 0), MaximumSize = new Size(contentWidth, 0),
            };
            // Equal widths, unless a label would wrap at this text size: then each takes what it needs.
            var needed = segments.Select(s => TextRenderer.MeasureText(s.Text, bold).Width + 12).ToArray();
            var equal = needed.Max() <= contentWidth / segments.Length;
            for (var i = 0; i < segments.Length; i++)
            {
                var mode = Keeps[i].Mode;
                segmentRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,
                    equal ? 100f / segments.Length : 100f * needed[i] / needed.Sum()));
                segments[i].Click += (_, _) => { cacheMode = mode; ShowCacheMode(); };
                segmentRow.Controls.Add(segments[i], i, 0);
            }
            lblKeep = Help("");

            chkAutoMount = new ToggleButton
            {
                Switch = true, Text = "Connect when Windows starts", AutoSize = true, Font = bold,
                MaximumSize = new Size(contentWidth, 0), Margin = new Padding(0, 10, 0, 0),
                Checked = existing?.AutoMount ?? true,
            };

            // Advanced: everything else rclone needs to be told.
            btnAdvanced = Flat("");
            btnAdvanced.Font = bold;
            btnAdvanced.Margin = new Padding(0, 6, 0, 0);
            btnAdvanced.Click += (_, _) => ShowAdvanced(!btnAdvanced.Text.StartsWith('▾'));
            lblAdvanced = Help("");

            // Empty = no flag, so rclone's own default applies (uncapped cache in its default folder).
            txtCacheDir = new TextBox { Text = existing?.CacheDir ?? "", AccessibleName = "Cache folder" };
            var btnBrowse = Flat("Browse…");
            btnBrowse.AccessibleName = "Browse for cache folder";
            btnBrowse.Click += (_, _) =>
            {
                using var dlg = new FolderBrowserDialog { Description = "Choose a folder for this drive's cache.", UseDescriptionForTitle = true };
                if (dlg.ShowDialog(this) == DialogResult.OK) txtCacheDir.Text = dlg.SelectedPath;
            };
            txtCacheMax = new TextBox { Text = existing?.VfsCacheMaxSize ?? "", Width = LogicalToDeviceUnits(100), Margin = Padding.Empty, AccessibleName = "Max cache size" };
            txtCacheMinFree = new TextBox { Text = existing?.VfsCacheMinFreeSpace ?? "", Width = LogicalToDeviceUnits(100), Margin = Padding.Empty, AccessibleName = "Keep disk free" };
            txtExtraFlags = new TextBox { Text = existing?.ExtraFlags ?? "", Width = contentWidth, Margin = Padding.Empty, AccessibleName = "Extra rclone flags" };
            advanced = Stack();
            advanced.AutoSize = true;
            advanced.Margin = Padding.Empty;
            advanced.Visible = false;
            advanced.Controls.AddRange(new Control[]
            {
                Caption("Cache folder", bold), Row(txtCacheDir, btnBrowse),
                Caption("Max cache size", bold), txtCacheMax, Help(MaxSizeHint),
                Caption("Keep disk free", bold), txtCacheMinFree, Help(MinFreeHint),
                Caption("Extra rclone flags", bold), txtExtraFlags,
            });

            var body = Stack();
            body.Dock = DockStyle.Fill;
            body.AutoScroll = true;
            body.Padding = new Padding(pad, pad * 2 / 3, 0, pad / 2);
            body.Controls.AddRange(new Control[]
            {
                Row(lblTitle, btnClose), lead,
                Caption("Account", bold), cbRemote,
                Caption("Folder", bold), Row(txtRemotePath, btnBrowseFolder),
                lblFolder,
                Caption("Drive letter", bold), cbDriveLetter,
                Help(cbDriveLetter.Items.Count > 0 || existing is not null
                    ? "Only free letters are listed."
                    : "No drive letter is free. Disconnect a drive first."),
                Caption("Keep files on this PC", bold), segmentRow, lblKeep,
                chkAutoMount, Help("You can still disconnect it any time."),
                btnAdvanced, lblAdvanced, advanced,
            });

            // Footer: stays in view while the fields scroll.
            lblError = new Label { UseMnemonic = false, AutoSize = true, MaximumSize = new Size(contentWidth, 0), Visible = false };
            var note = new Label { Text = "You can change all of this later.", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right };
            btnOk = Flat(existing is null ? "Add drive" : "Save");
            btnOk.Click += BtnOk_Click;
            btnCancel = Flat("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 3,
                Padding = new Padding(pad, pad / 2, pad, pad / 2),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(lblError, 0, 0);
            footer.SetColumnSpan(lblError, 3);
            footer.Controls.Add(note, 0, 1);
            footer.Controls.Add(btnOk, 1, 1);
            footer.Controls.Add(btnCancel, 2, 1);

            // Parts the footer from the fields that scroll behind it.
            footer.Paint += (_, e) =>
            {
                using var line = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawLine(line, 0, 0, footer.Width, 0);
            };

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Padding = new Padding(1, 0, 0, 0); // the line that parts the panel from the window

            Controls.Add(body);
            Controls.Add(footer);

            DialogTheme.Apply(this);
            // DialogTheme paints every label in the primary colour; recolour these after it ran.
            BackColor = Theme.SurfaceRaised;
            foreach (var secondary in Descendants(this).OfType<Label>().Where(l => l.Tag == SecondaryText).Append(note))
                secondary.ForeColor = Theme.TextSecondary;
            lblError.ForeColor = Theme.Critical;
            btnOk.BackColor = Theme.AccentFill;
            btnOk.ForeColor = Theme.TextOnAccent;
            btnOk.FlatAppearance.BorderColor = Theme.AccentFill;
            btnOk.FlatAppearance.MouseOverBackColor = btnOk.FlatAppearance.MouseDownBackColor = Theme.AccentFillHover;
            btnAdvanced.FlatAppearance.BorderSize = 0;
            foreach (var button in Descendants(this).OfType<Button>())
                MarkFocus(button);
            NativeTheme.ApplyDarkChromeIfDark(body);

            cbRemote.SelectedIndexChanged += (_, _) => ShowAccount();
            if (existing is not null)
            {
                var idx = -1;
                for (var i = 0; i < remotes.Count; i++)
                    if (remotes[i].Name == existing.RemoteName) { idx = i; break; }
                if (idx >= 0) cbRemote.SelectedIndex = idx;

                var driveIndex = cbDriveLetter.Items.IndexOf(existing.DriveLetter!);
                if (driveIndex < 0 && !string.IsNullOrEmpty(existing.DriveLetter))
                {
                    cbDriveLetter.AddItem(existing.DriveLetter);
                    cbDriveLetter.SelectedItem = existing.DriveLetter;
                }
                else if (driveIndex >= 0) cbDriveLetter.SelectedIndex = driveIndex;
            }
            else
            {
                if (cbRemote.Items.Count > 0) cbRemote.SelectedIndex = 0;
                if (cbDriveLetter.Items.Count > 0) cbDriveLetter.SelectedIndex = 0;
            }

            ShowAccount();
            ShowCacheMode();
            ShowAdvanced(false);
            ActiveControl = txtRemotePath;
        }

        public void PresetRemoteName(string remoteName)
        {
            for (var i = 0; i < remotes.Count; i++)
            {
                if (string.Equals(remotes[i].Name, remoteName, StringComparison.Ordinal))
                {
                    cbRemote.SelectedIndex = i;
                    return;
                }
            }
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (ListFolders is null && (Owner as MainForm)?.ConfigService is { } service)
                // Every account's backend: a crypt or alias account takes the flags of the one it wraps.
                ListFolders = (name, path, flags, ct) => service.ListFoldersAsync(name, path, flags, ct, remotes.Select(r => r.Type));
            btnBrowseFolder.Enabled = ListFolders is not null;

            if (Owner is { Visible: true, WindowState: not FormWindowState.Minimized } owner)
            {
                Bounds = DockBounds(owner.RectangleToScreen(owner.ClientRectangle), panelWidth,
                    Screen.FromControl(owner).WorkingArea);
            }
            else CenterToScreen();
        }

        // On the owner's right edge, pulled back from off the screen or under the taskbar.
        internal static Rectangle DockBounds(Rectangle owner, int panelWidth, Rectangle screen)
        {
            var width = Math.Min(panelWidth, owner.Width);
            var bounds = new Rectangle(owner.Right - width, owner.Top, width, owner.Height);
            if (!screen.IntersectsWith(owner)) return bounds; // nothing of the owner is in view to dock to
            bounds.Width = Math.Min(bounds.Width, screen.Width);
            bounds.Height = Math.Min(bounds.Height, screen.Height);
            bounds.X = Math.Clamp(bounds.X, screen.Left, screen.Right - bounds.Width);
            bounds.Y = Math.Clamp(bounds.Y, screen.Top, screen.Bottom - bounds.Height);
            return bounds;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Theme.BorderEmphasis);
            e.Graphics.DrawLine(pen, 0, 0, 0, Height);
        }

        // The drop-downs take Esc as their own key, so the form catches it before they do.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
            DialogResult = DialogResult.Cancel;
            Close();
            return true;
        }

        private RcloneRemote? SelectedRemote =>
            cbRemote.SelectedIndex >= 0 && cbRemote.SelectedIndex < remotes.Count ? remotes[cbRemote.SelectedIndex] : null;

        private void ShowAccount()
        {
            var remote = SelectedRemote;
            Text = lblTitle.Text = editing ? "Edit drive"
                : remote is null ? "Add a drive" : "Add a drive from " + remote.Name;
            var type = ProviderVisuals.FriendlyType(remote?.Type);
            txtRemotePath.PlaceholderText = "Whole " + (type.Length > 0 ? type : "account");
            lblFolder.Text = $"Leave empty for the whole {(type.Length > 0 ? type : "account")}, or pick a folder to show only that part.";
        }

        private void ShowCacheMode()
        {
            var picked = Array.FindIndex(Keeps, k => k.Mode == cacheMode);
            for (var i = 0; i < segments.Length; i++)
            {
                segments[i].Checked = i == picked;
                segments[i].TabStop = picked < 0 || i == picked;
                segments[i].Invalidate();
            }
            lblKeep.Text = picked >= 0 ? Keeps[picked].Help
                : $"This drive uses the cache mode \"{cacheMode}\". It stays unless you pick one of these.";
        }

        private void ShowAdvanced(bool open)
        {
            advanced.Visible = open;
            lblAdvanced.Visible = !open;
            btnAdvanced.Text = (open ? "▾" : "▸") + " Advanced";
            btnAdvanced.AccessibleName = open ? "Advanced, shown" : "Advanced, hidden";
            string Set(TextBox box) => box.Text.Trim();
            // The flags themselves are not repeated here: they can hold a password.
            lblAdvanced.Text = string.Join(" · ", new[]
            {
                Set(txtCacheDir).Length == 0 ? "Default cache folder" : "Own cache folder",
                Set(txtCacheMax).Length == 0 ? "no size limit" : "size limit " + Set(txtCacheMax),
                Set(txtCacheMinFree).Length == 0 ? null : "keeps " + Set(txtCacheMinFree) + " free",
                Set(txtExtraFlags).Length == 0 ? "no extra rclone flags" : "extra rclone flags",
            }.Where(part => part is not null));
            btnAdvanced.AccessibleDescription = lblAdvanced.Text;
        }

        private void BrowseFolder()
        {
            if (SelectedRemote is not { } remote) { Fail(cbRemote, "Select an account."); return; }
            var list = ListFolders!;
            var flags = RcloneMountService.SplitFlags(txtExtraFlags.Text);
            using var dlg = new RemoteFolderDialog(remote.Name, txtRemotePath.Text.Trim(),
                (path, ct) => list(remote.Name, path, flags, ct));
            if (dlg.ShowDialog(this) == DialogResult.OK) txtRemotePath.Text = dlg.SelectedPath;
            txtRemotePath.Focus();
        }

        // Says what is wrong and moves focus there; the screen-reader description goes with it.
        private void Fail(Control field, string error)
        {
            if (advanced.Contains(field)) ShowAdvanced(true);
            field.AccessibleDescription = error;
            lblError.Text = error;
            lblError.Visible = true;
            field.Focus();
        }

        private void BtnOk_Click(object? sender, EventArgs e)
        {
            foreach (var field in new Control[] { cbRemote, cbDriveLetter, txtCacheDir, txtCacheMax, txtCacheMinFree })
                field.AccessibleDescription = "";
            lblError.Visible = false;

            if (SelectedRemote is not { } remote) { Fail(cbRemote, "Select an account."); return; }
            if (cbDriveLetter.SelectedItem is null) { Fail(cbDriveLetter, "Select a drive letter."); return; }

            var chosenLetter = cbDriveLetter.SelectedItem!.ToString()!;
            var chosenChar = char.ToUpperInvariant(chosenLetter[0]);
            var clash = otherMounts.FirstOrDefault(m =>
                !string.IsNullOrWhiteSpace(m.DriveLetter)
                && char.ToUpperInvariant(m.DriveLetter[0]) == chosenChar);
            if (clash is not null)
            {
                Fail(cbDriveLetter,
                    $"Drive letter {chosenLetter} is already used by the drive " +
                    $"'{clash.RemoteName}{(string.IsNullOrEmpty(clash.RemotePath) ? "" : ":" + clash.RemotePath)}'. " +
                    "Pick a different letter.");
                return;
            }

            var checks = new (TextBox box, string? error)[]
            {
                (txtCacheDir, VfsCacheLimits.ValidateDir(txtCacheDir.Text)),
                (txtCacheMax, VfsCacheLimits.ValidateSize(txtCacheMax.Text)),
                (txtCacheMinFree, VfsCacheLimits.ValidateSize(txtCacheMinFree.Text)),
            };
            var bad = checks.FirstOrDefault(c => c.error is not null);
            if (bad.error is not null) { Fail(bad.box, bad.error); return; }

            Result = new Mount
            {
                RemoteName = remote.Name,
                RemotePath = txtRemotePath.Text.Trim(),
                DriveLetter = chosenLetter,
                VfsCacheMode = cacheMode,
                ExtraFlags = txtExtraFlags.Text.Trim(),
                CacheDir = txtCacheDir.Text.Trim(),
                VfsCacheMaxSize = txtCacheMax.Text.Trim(),
                VfsCacheMinFreeSpace = txtCacheMinFree.Text.Trim(),
                AutoMount = chkAutoMount.Checked
            };
            DialogResult = DialogResult.OK;
            Close();
        }

        private IEnumerable<char> AvailableDriveLetters()
        {
            var used = new HashSet<char>(
                DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])));
            // Also reserve letters already assigned to OTHER configured mounts even
            // when they aren't currently mounted — otherwise two rows can end up
            // fighting for the same letter on next auto-mount.
            foreach (var m in otherMounts)
            {
                if (string.IsNullOrWhiteSpace(m.DriveLetter)) continue;
                used.Add(char.ToUpperInvariant(m.DriveLetter[0]));
            }
            for (var c = 'D'; c <= 'Z'; c++)
                if (!used.Contains(c)) yield return c;
        }

        // ---- layout ----

        private static readonly object SecondaryText = new();

        private static IEnumerable<Control> Descendants(Control root) =>
            root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

        private static FlowLayoutPanel Stack() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false };

        private Label Caption(string text, Font font) => new()
        {
            Text = text, Font = font, AutoSize = true, UseMnemonic = false,
            MaximumSize = new Size(contentWidth, 0), Margin = new Padding(0, 9, 0, 3),
        };

        private Label Help(string text) => new()
        {
            Text = text, AutoSize = true, UseMnemonic = false, Tag = SecondaryText,
            MaximumSize = new Size(contentWidth, 0), Margin = new Padding(0, 3, 0, 0),
        };

        private ThemedDropDown DropDown(string name, int width)
        {
            var box = new ThemedDropDown { Width = width, AccessibleName = name, Margin = Padding.Empty };
            box.Height = box.Font.Height + 10;
            return box;
        }

        private static Button Flat(string text) => new()
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, UseMnemonic = false,
            Padding = new Padding(6, 2, 6, 2), Margin = new Padding(6, 0, 0, 0),
        };

        // A field that takes the width left over, with its button beside it.
        private TableLayoutPanel Row(Control main, Control side)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 2, AutoSize = true, Margin = Padding.Empty,
                MinimumSize = new Size(contentWidth, 0), MaximumSize = new Size(contentWidth, 0),
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            main.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            main.Margin = Padding.Empty;
            row.Controls.Add(main, 0, 0);
            row.Controls.Add(side, 1, 0);
            return row;
        }

        // Not by BackColor: a live theme switch can leave the primary button a fill that no longer matches.
        private void MarkFocus(Button button) => button.Paint += (_, e) =>
        {
            if (!button.Focused) return;
            using var pen = new Pen(button == btnOk ? Theme.TextOnAccent : Theme.Accent, 2);
            e.Graphics.DrawRectangle(pen, 2, 2, button.Width - 5, button.Height - 5);
        };

        // One choice of "Keep files on this PC": a radio button drawn as a segment. Painted from Theme,
        // so a live theme switch reaches it. AutoCheck is off: the form decides what is checked, and a
        // stored mode with no segment leaves all three unchecked.
        private sealed class Segment : RadioButton
        {
            public Segment()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                AutoCheck = false;
                AutoSize = true;
                Appearance = Appearance.Button;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
            }

            public override Size GetPreferredSize(Size proposedSize) =>
                new(TextRenderer.MeasureText(Text, Font).Width + 12, Font.Height + 14);

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Checked ? Theme.AccentTint : Theme.SurfaceRaised);
                using (var pen = new Pen(Checked ? Theme.Accent : Theme.BorderEmphasis))
                    g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using var font = new Font(Font, Checked ? FontStyle.Bold : FontStyle.Regular);
                TextRenderer.DrawText(g, Text, font, ClientRectangle, Checked ? Theme.Accent : Theme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                if (!Focused) return;
                using var focus = new Pen(Theme.Accent, 2);
                g.DrawRectangle(focus, 3, 3, Width - 7, Height - 7);
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        }
    }
}

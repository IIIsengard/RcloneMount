using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;

namespace RcloneMount
{
    // The Accounts page: the account list on the left; on the right the selected account's header, its
    // drives as tiles, the jobs that use it and its settings. Also carries the debounced RefreshMountList
    // coalescer so multiple state-change triggers collapse into one repaint.
    public partial class MainForm
    {
        private const int RailWidth = 264;
        private const int TileGap = 12, TileMinWidth = 240;

        private Button railAddBtn = null!;
        private Button railRefreshBtn = null!;
        private Button railConfigBtn = null!;
        private Button railTerminalBtn = null!;
        private Button addMountBtn = null!;
        private Button detailMoreBtn = null!;
        private bool accountConfigured; // an account of rclone's list, not a stand-in for a lost one
        private Label emptyStateLabel = null!;
        private Panel drivesHeading = null!;
        private Label driveCount = null!;
        private Label accountNoDrives = null!;
        private FlowLayoutPanel driveTiles = null!;
        private Panel jobsHeading = null!;
        private Label jobCount = null!;
        private FlowLayoutPanel jobLines = null!;
        private AccountLine settingsLine = null!;
        private Panel settingsBody = null!;
        private bool settingsExpanded;
        private ContextMenuStrip? accountMenu;

        private static int TextLine(Font font) => TextRenderer.MeasureText("Ag", font).Height;

        private void BuildMountsTab(Panel tabMounts)
        {
            tabMounts.Padding = new Padding(0);
            tabMounts.BackColor = Theme.SurfaceBase;

            // Toolbar removed — Add / Refresh / more all live in the account list.
            // Keep the button fields hidden so existing Enabled-tracking + click delegates still work.
            toolbarRefreshBtn   = new Button { Visible = false };
            toolbarAddRemoteBtn = new Button { Visible = false };
            toolbarAdvancedBtn  = new Button { Visible = false };
            toolbarAdvancedBtn.Click += BtnConfigureRemotes_Click;

            var rail = BuildAccountList();

            // Detail (right).
            detailScroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.SurfaceBase, AutoScroll = true, Padding = new Padding(24, 4, 12, 12) };
            BuildAccountHeader();

            clientIdWarning = new KeyNotice { Visible = false, Margin = new Padding(0, 6, 0, 0) };
            clientIdWarning.HowButton.Click += (_, _) => OpenUrl(ClientIdGuideUrl(GetSelectedRemote()?.Type));

            // Shown only when there is no remote and no mount; otherwise the first row is selected.
            emptyStateLabel = new Label
            {
                // Not docked: a docked child of the top-down flow takes its siblings' width, and all are hidden here.
                Height = 60,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.TextSecondary,
                Font = new Font(Font.FontFamily, 9.5f),
                Visible = false
            };

            drivesHeading = MakeHeading("Drives", out driveCount);
            accountNoDrives = new Label
            {
                Text = "No drives yet. Add drive gives this account a drive letter.",
                AutoSize = true,
                UseMnemonic = false, // measuring a mnemonic label asks for its handle, which creates the page's
                ForeColor = Theme.TextSecondary,
                Font = new Font(Font.FontFamily, 9f),
                Margin = new Padding(0, 0, 0, 4),
                Visible = false
            };
            driveTiles = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Margin = Padding.Empty,
                BackColor = Theme.SurfaceBase,
                AccessibleRole = AccessibleRole.List,
                AccessibleName = "Drives of this account",
            };
            jobsHeading = MakeHeading("Used by jobs", out jobCount);
            jobLines = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = Padding.Empty,
                BackColor = Theme.SurfaceBase,
            };

            // The account's rclone.conf values: shown only when asked for.
            settingsLine = new AccountLine { Margin = new Padding(0, 0, 0, 6), Visible = false };
            settingsLine.Click += (_, _) => { SetSettingsExpanded(!settingsExpanded); SyncDetailWidths(); };
            settingsBody = new Panel { BackColor = Theme.SurfaceRaised, Margin = Padding.Empty, Visible = false };
            settingsBody.Resize += (_, _) => settingsBody.Invalidate();
            settingsBody.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.BorderSubtle);
                e.Graphics.DrawRectangle(pen, 0, 0, settingsBody.Width - 1, settingsBody.Height - 1);
            };

            // AutoSize + Dock=Top lets the flow grow with its content and detailScroll show its own scrollbar.
            detailStack = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.SurfaceBase, // the painted children fill their corners with it
                Padding = new Padding(0)
            };
            detailStack.Controls.AddRange(new Control[]
            {
                detailHeader, clientIdWarning, emptyStateLabel, drivesHeading, accountNoDrives, driveTiles,
                jobsHeading, jobLines, settingsLine, settingsBody
            });

            detailScroll.Resize += (_, _) => SyncDetailWidths();
            detailScroll.SizeChanged += (_, _) => SyncDetailWidths();
            // Neither Resize nor SizeChanged fires on the initial layout pass, so the content
            // would stay at its default width until the user drags the window.
            detailScroll.HandleCreated += (_, _) => SyncDetailWidths();
            detailScroll.Controls.Add(detailStack);

            // Compose: list left, detail fill.
            tabMounts.Controls.Add(detailScroll);
            tabMounts.Controls.Add(rail);
            (rail.TabIndex, detailScroll.TabIndex) = (0, 1);
        }

        // A filter box with its magnifier and border.
        private static Panel SearchHost(TextBox box)
        {
            var host = new Panel { BackColor = Theme.SurfaceRaised, Padding = new Padding(28, 5, 8, 5) };
            host.Paint += (_, e) =>
            {
                using var pen = new Pen(Theme.BorderEmphasis);
                e.Graphics.DrawRectangle(pen, 0, 0, host.Width - 1, host.Height - 1);
                using var icons = Glyphs.Font(9f);
                TextRenderer.DrawText(e.Graphics, Glyphs.Search, icons, new Rectangle(8, 0, 20, host.Height),
                    Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            };
            host.Controls.Add(box);
            return host;
        }

        // "Accounts" and Add account · filter · the accounts · Refresh, rclone config and terminal.
        private Panel BuildAccountList()
        {
            var rail = new Panel { Dock = DockStyle.Left, Width = RailWidth, BackColor = Theme.SurfaceBase };
            rail.Controls.Add(new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.BorderSubtle });

            var titleFont = new Font(Font.FontFamily, 9.75f, FontStyle.Bold);
            var railTitle = new Label { Text = "Accounts", Font = titleFont, ForeColor = Theme.TextPrimary, AutoSize = true };
            var add = new GlyphButton
            {
                Text = "Add account",
                Glyph = Glyphs.Add,
                Font = titleFont,
                BackColor = Theme.SurfaceBase,
                ForeColor = Theme.Accent,
            };
            add.FlatAppearance.BorderSize = 0;
            add.Fit();
            add.Click += BtnAddRemote_Click;
            railAddBtn = add;
            // At large text sizes both do not fit on one line: the button goes under the title.
            var wraps = 14 + railTitle.PreferredWidth > RailWidth - add.Width - 9;
            var railHeader = new Panel { Dock = DockStyle.Top, Height = add.Height * (wraps ? 2 : 1) + 8, BackColor = Theme.SurfaceBase };
            railHeader.Controls.Add(railTitle);
            railHeader.Controls.Add(add);
            void PlaceHeader()
            {
                railTitle.Location = new Point(14, (add.Height - railTitle.PreferredHeight) / 2);
                add.Location = wraps ? new Point(6, add.Height) : new Point(railHeader.Width - add.Width - 8, 0);
            }
            railHeader.Resize += (_, _) => PlaceHeader();
            PlaceHeader();

            var search = new TextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.TextPrimary,
                Font = new Font(Font.FontFamily, 9f),
                PlaceholderText = "Filter accounts",
                AccessibleName = "Filter accounts"
            };
            var searchHost = SearchHost(search);
            searchHost.Dock = DockStyle.Fill;
            search.TextChanged += (_, _) => FilterRail(search.Text);
            var searchPanel = new Panel { Dock = DockStyle.Top, Height = search.PreferredHeight + 18, BackColor = Theme.SurfaceBase, Padding = new Padding(12, 0, 12, 8) };
            searchPanel.Controls.Add(searchHost);

            var footerFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true, // large text: onto a second line rather than cut
                Padding = new Padding(8, 6, 8, 6),
                BackColor = Theme.SurfaceBase // the buttons paint their corners in it
            };
            var footerFont = new Font(Font.FontFamily, 8.25f);
            Button Footer(string text, string glyph, string name)
            {
                var b = new GlyphButton { Text = text, Glyph = glyph, Font = footerFont, BackColor = Theme.SurfaceBase, Margin = new Padding(0, 0, 4, 0) };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Theme.RailHoverBg;
                b.FlatAppearance.MouseDownBackColor = Theme.RailHoverBg;
                b.Size = new Size(b.FitWidth - 12, Math.Max(28, TextLine(footerFont) + 12)); // narrower than a framed button
                iconToolTip.SetToolTip(b, name);
                b.AccessibleName = name;
                footerFlow.Controls.Add(b);
                return b;
            }
            railRefreshBtn = Footer("Refresh", Glyphs.Refresh, "Refresh account list");
            railConfigBtn = Footer("Config", Glyphs.Config, "Open rclone config (CLI)");
            railTerminalBtn = Footer("Terminal", Glyphs.Terminal, "rclone terminal (run any rclone command)");
            railRefreshBtn.Click += async (_, _) => await RefreshRemotesAsync();
            railConfigBtn.Click += BtnConfigureRemotes_Click;
            railTerminalBtn.Click += BtnRcloneTerminal_Click;
            var footerHeight = footerFlow.GetPreferredSize(new Size(RailWidth - 1, 0)).Height + 1; // and the line above
            var footer = new Panel { Dock = DockStyle.Bottom, Height = footerHeight, BackColor = Theme.SurfaceBase };
            footer.Controls.Add(footerFlow);
            footer.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Theme.BorderSubtle });

            railList = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                BackColor = Theme.SurfaceBase,
                Padding = new Padding(0),
                AccessibleRole = AccessibleRole.List,
                AccessibleName = "Accounts"
            };

            // Dock order (reverse-Z): Fill first, then Bottom, Top, Top.
            rail.Controls.Add(railList);
            rail.Controls.Add(footer);
            rail.Controls.Add(searchPanel);
            rail.Controls.Add(railHeader);
            // Tab goes down the list, then across: the add order above is for docking.
            (railHeader.TabIndex, searchPanel.TabIndex, railList.TabIndex, footer.TabIndex) = (0, 1, 2, 3);
            return rail;
        }

        // Badge · name over "<service> · N drives" · the account's buttons on the right.
        private void BuildAccountHeader()
        {
            var titleFont = new Font(Font.FontFamily, 15f, FontStyle.Bold);
            var subFont = new Font(Font.FontFamily, 9f);
            var height = Math.Max(52, TextLine(titleFont) + TextLine(subFont) + 8);
            detailHeader = new Panel { Height = height, BackColor = Theme.SurfaceBase, Margin = Padding.Empty };

            detailBadge = new Panel { Location = new Point(0, (height - 44) / 2), Size = new Size(44, 44), BackColor = Color.Transparent };
            detailBadge.Paint += (_, e) => ProviderVisuals.DrawBadge(e.Graphics, new Rectangle(0, 0, detailBadge.Width, detailBadge.Height), GetSelectedRailRemote());

            var top = (height - TextLine(titleFont) - TextLine(subFont)) / 2;
            detailTitleLabel = new Label
            {
                UseMnemonic = false,
                AutoSize = false,
                AutoEllipsis = true,
                Location = new Point(55, top),
                Height = TextLine(titleFont),
                Font = titleFont,
                ForeColor = Theme.TextPrimary
            };
            detailSubtitleLabel = new Label
            {
                UseMnemonic = false,
                AutoSize = false,
                AutoEllipsis = true,
                Location = new Point(56, top + TextLine(titleFont)),
                Height = TextLine(subFont),
                Font = subFont,
                ForeColor = Theme.TextSecondary
            };

            // The add order is the Tab order.
            GlyphButton Action(string text, EventHandler click)
            {
                var b = new GlyphButton { Text = text };
                b.Click += click;
                b.Fit();
                detailHeader.Controls.Add(b);
                return b;
            }
            var addDrive = Action("Add drive", (_, _) => AddMountForSelectedRemote());
            addDrive.Glyph = Glyphs.Add;
            addDrive.Primary = true;
            addDrive.Fit();
            addMountBtn = addDrive;
            detailTestRemoteBtn = Action("Test connection", BtnTestRemote_Click);
            detailEditRemoteBtn = Action("Edit", BtnEditRemote_Click);
            detailMoreBtn = Action("⋯", (_, _) =>
            {
                accountMenu?.Dispose(); // closed by now: only one menu is open at a time
                accountMenu = BuildAccountMenu();
                accountMenu.Show(detailMoreBtn!, new Point(0, detailMoreBtn!.Height));
            });
            detailMoreBtn.AccessibleName = "More for this account";
            detailMoreBtn.Width = detailMoreBtn.Height;

            detailHeader.Controls.Add(detailBadge);
            detailHeader.Controls.Add(detailTitleLabel);
            detailHeader.Controls.Add(detailSubtitleLabel);
            detailHeader.Resize += (_, _) => LayoutAccountHeader();
        }

        private void LayoutAccountHeader()
        {
            var x = detailHeader.Width;
            foreach (var b in new[] { detailMoreBtn, detailEditRemoteBtn, detailTestRemoteBtn, addMountBtn })
            {
                if (!accountConfigured && b != addMountBtn) continue;
                x -= b.Width;
                b.Location = new Point(x, (detailHeader.Height - b.Height) / 2);
                x -= 6;
            }
            detailTitleLabel.Width = detailSubtitleLabel.Width = Math.Max(0, x - detailTitleLabel.Left - 8);
        }

        private Panel MakeHeading(string text, out Label count)
        {
            var bold = new Font(Font.FontFamily, 9.75f, FontStyle.Bold);
            var title = new Label { Text = text, Font = bold, ForeColor = Theme.TextPrimary, AutoSize = true, UseMnemonic = false, Location = new Point(0, 0) };
            var right = new Label { AutoSize = true, UseMnemonic = false, Font = new Font(Font.FontFamily, 9f), ForeColor = Theme.TextSecondary };
            var heading = new Panel { Height = TextLine(bold), BackColor = Theme.SurfaceBase, Margin = new Padding(0, 14, 0, 8) };
            heading.Controls.Add(title);
            heading.Controls.Add(right);
            void Place() => right.Location = new Point(heading.Width - right.PreferredWidth, 0);
            heading.Resize += (_, _) => Place();
            right.TextChanged += (_, _) => Place();
            count = right;
            return heading;
        }

        // Everything on the right is as wide as the pane.
        private void SyncDetailWidths()
        {
            var w = detailScroll.ClientSize.Width - detailScroll.Padding.Horizontal;
            if (w <= 0) return;
            foreach (var c in new Control[] { detailHeader, emptyStateLabel, drivesHeading, jobsHeading, settingsLine, settingsBody })
                c.Width = w;
            clientIdWarning.Fit(w);
            accountNoDrives.MaximumSize = new Size(w, 0);
            foreach (Control line in jobLines.Controls) line.Width = w;
            ArrangeTiles(w);
            detailStack.Width = w;
        }

        // As many columns as fit, all the same width.
        private void ArrangeTiles(int width)
        {
            var columns = Math.Max(1, (width + TileGap) / (TileMinWidth + TileGap));
            var tileWidth = (width - TileGap * (columns - 1)) / columns;
            driveTiles.SuspendLayout();
            driveTiles.MaximumSize = new Size(width, 0);
            driveTiles.MinimumSize = new Size(width, 0);
            for (var i = 0; i < driveTiles.Controls.Count; i++)
            {
                driveTiles.Controls[i].Margin = new Padding(0, 0, i % columns == columns - 1 ? 0 : TileGap, TileGap);
                driveTiles.Controls[i].Width = tileWidth;
            }
            driveTiles.ResumeLayout();
        }

        private void UpdateActionButtons()
        {
            var hasRclone = configService is not null;
            var selectedRemote = GetSelectedRemote();
            toolbarAddRemoteBtn.Enabled = hasRclone;
            toolbarRefreshBtn.Enabled = hasRclone;
            toolbarAdvancedBtn.Enabled = hasRclone;
            foreach (var b in new[] { railAddBtn, railRefreshBtn, railConfigBtn, railTerminalBtn })
                b.Enabled = hasRclone;
            addMountBtn.Enabled = hasRclone && selectedRemote is not null;
            detailEditRemoteBtn.Enabled = hasRclone && selectedRemote is not null;
            detailMoreBtn.Enabled = hasRclone && selectedRemote is not null;
            UpdateStatusBar();
        }

        // The ⋯ menu of the header. Reconnect only for OAuth backends: while the OAuth type index hasn't
        // loaded yet (rclone slow, first launch) it stays out rather than erroring with "not an OAuth type".
        private ContextMenuStrip BuildAccountMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new ThemedMenuRenderer() };
            void Add(string text, string glyph, EventHandler click, bool critical = false)
            {
                var item = ThemedMenuRenderer.Item(text, glyph, critical);
                item.Click += click;
                menu.Items.Add(item);
            }
            if (IsOAuthType(GetSelectedRemote()?.Type)) Add("Reconnect", Glyphs.Refresh, BtnReconnectRemote_Click);
            Add("Duplicate…", Glyphs.Duplicate, BtnDuplicateRemote_Click);
            menu.Items.Add(new ToolStripSeparator());
            Add("Remove account…", Glyphs.Remove, BtnDeleteRemote_Click, critical: true);
            return menu;
        }

        // rclone's guide to making your own Google client_id.
        private static string ClientIdGuideUrl(string? type) => type == "google photos"
            ? "https://rclone.org/googlephotos/#making-your-own-client-id"
            : "https://rclone.org/drive/#making-your-own-client-id";

        // Called by RefreshRemotesAsync — rebuilds the account list.
        private void RebuildRail()
        {
            // Remotes may have been re-fetched with fresh parameter values (e.g. after
            // an Edit) — clear the settings cache so the next RefreshDetail rebuilds
            // them even for the same remote name.
            renderedSettingsRemoteName = null;
            var hadFocus = railList.ContainsFocus; // disposing the rows would drop it
            railList.SuspendLayout();
            DisposeChildren(railList);

            var entries = RailRemotes();
            foreach (var r in entries)
            {
                var row = new RemoteRow();
                // From Width, not ClientSize: the same result whether or not the scrollbar is showing yet.
                row.Width = railList.Width - SystemInformation.VerticalScrollBarWidth - row.Margin.Horizontal;
                BindRailRow(row, r);
                var captured = r.Name;
                row.Clicked += (_, _) => { selectedRemoteName = captured; RebuildRailSelection(); RefreshDetail(); };
                row.KeyDown += RailRow_KeyDown;
                railList.Controls.Add(row);
            }
            FilterRail(railQuery); // new rows start visible
            railList.ResumeLayout();

            if (selectedRemoteName is not null && !entries.Any(r => r.Name == selectedRemoteName))
                selectedRemoteName = null;
            if (selectedRemoteName is null && entries.Count > 0)
                selectedRemoteName = entries[0].Name;

            RebuildRailSelection();
            RefreshDetail();
            if (hadFocus) RailRows().FirstOrDefault(r => r.TabStop)?.Select();
            RefreshDrives(); // a new remote list changes which drives have lost theirs, and their badges
        }

        // The configured remotes, then a stand-in for each other name a mount uses, so every mount has a row.
        // Only configured ones can be edited, tested or given new mounts (GetSelectedRemote).
        private IReadOnlyList<RcloneRemote> RailRemotes() =>
            remotes.Concat(mounts.Select(m => m.RemoteName ?? "").Distinct()
                .Where(name => !remotes.Any(r => r.Name == name))
                .Select(name => RcloneRemote.FromEnvironment(name) ?? new RcloneRemote { Name = name }))
            .ToList();

        private string? RailNote(IEnumerable<Mount> forRemote) =>
            forRemote.Any(MountRemoteLost) ? "Not in rclone config" : null;

        private List<Mount> MountsOfAccount(string name) =>
            mounts.Where(m => string.Equals(m.RemoteName, name, StringComparison.Ordinal)).ToList();

        private List<TransferJob> JobsUsing(string name) => jobs.Where(j => AccountListModel.Uses(j, name)).ToList();

        private void BindRailRow(RemoteRow row, RcloneRemote remote)
        {
            var forRemote = MountsOfAccount(remote.Name);
            var states = forRemote
                .Select(m => DriveListModel.Describe(m, GetMountStatusEnum(m), MountRemoteLost(m), 0, 0)).ToList();
            row.Bind(remote, AccountListModel.Status(states, JobsUsing(remote.Name).Count, remote.Type,
                RailNote(forRemote) is not null));
        }

        private void RebuildRailSelection()
        {
            foreach (var row in railList.Controls.OfType<RemoteRow>())
                row.IsSelected = string.Equals(row.Remote?.Name, selectedRemoteName, StringComparison.Ordinal);
            UpdateRailTabStop();
        }

        // The rows the search box lets through. Not Visible: that is also false while the tab is hidden.
        private IEnumerable<RemoteRow> RailRows() =>
            railList.Controls.OfType<RemoteRow>().Where(MatchesRailQuery);

        // The list is one Tab stop: the selected row, or the first one when the search hides it.
        private void UpdateRailTabStop()
        {
            var shown = RailRows().ToList();
            var stop = shown.FirstOrDefault(r => r.IsSelected) ?? shown.FirstOrDefault();
            foreach (var row in railList.Controls.OfType<RemoteRow>()) row.TabStop = row == stop;
        }

        private void RailRow_KeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is not RemoteRow from || e.Modifiers != Keys.None) return;
            var shown = RailRows().ToList();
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
            selectedRemoteName = row.Remote!.Name;
            RebuildRailSelection();
            RefreshDetail();
            row.Select();
            railList.ScrollControlIntoView(row);
        }

        // The job list or a run changed: the "used by" words and job lines follow.
        private void RefreshAccounts()
        {
            if (railList is null) return; // the page was never built
            UpdateRailStatus();
            RefreshDetail();
        }

        // A run started, moved or ended: only the job lines say so. The queue reports every progress step,
        // so this must not repaint the whole page.
        private void RefreshJobLines()
        {
            if (railList is null || GetSelectedRailRemote() is not { } remote) return;
            RebuildJobLines(remote.Name, JobsUsing(remote.Name));
        }

        private string? shownAccountName;

        // Called whenever the selected account, the mount set or a job changes — repaints the right pane.
        private void RefreshDetail()
        {
            // Freeze layout on the detail area so everything below lands as a single paint.
            detailScroll.SuspendLayout();
            detailStack.SuspendLayout();
            try
            {
                var remote = GetSelectedRailRemote();
                // Another account starts at the top; a refresh of the same one keeps its place.
                if (remote?.Name != shownAccountName) detailScroll.AutoScrollPosition = Point.Empty;
                shownAccountName = remote?.Name;
                emptyStateLabel.Visible = remote is null;
                detailHeader.Visible = drivesHeading.Visible = remote is not null;
                if (remote is null) ShowNoAccount();
                else ShowAccount(remote);
            }
            finally
            {
                UpdateActionButtons();
                LayoutAccountHeader();
                SyncDetailWidths();
                detailStack.ResumeLayout(true);
                detailScroll.ResumeLayout(true);
            }
        }

        private void ShowNoAccount()
        {
            accountConfigured = false;
            foreach (var c in new Control[] { clientIdWarning, accountNoDrives, driveTiles, jobsHeading, jobLines, settingsLine, settingsBody })
                c.Visible = false;
            emptyStateLabel.Text =
                configService is null ? "Install or locate rclone on the Settings page to add an account."
                : remoteReadFailed ? "Could not read your rclone accounts. Use Refresh below the list."
                : remoteListRead ? "No accounts yet. Choose Add account to add your first one."
                : "Reading your rclone accounts…";
        }

        private void ShowAccount(RcloneRemote remote)
        {
            accountConfigured = GetSelectedRemote() is not null;
            detailTestRemoteBtn.Visible = detailEditRemoteBtn.Visible = detailMoreBtn.Visible = accountConfigured;

            var forRemote = MountsOfAccount(remote.Name);
            var users = JobsUsing(remote.Name);
            detailBadge.Invalidate();
            detailTitleLabel.Text = remote.Name;
            detailSubtitleLabel.Text = AccountListModel.Subtitle(
                RailNote(forRemote) ?? ProviderVisuals.FriendlyType(remote.Type), forRemote.Count, users.Count);

            // Only on a change of account: a mount-state tick must not re-collapse what was just opened.
            if (!string.Equals(renderedSettingsRemoteName, remote.Name, StringComparison.Ordinal))
            {
                clientIdWarning.ShowSteps(false);
                RebuildSettings(remote);
                renderedSettingsRemoteName = remote.Name;
            }
            clientIdWarning.Visible = accountConfigured && remote.UsesSharedGoogleClientId;

            RebuildDriveTiles(forRemote);
            RebuildJobLines(remote.Name, users);
        }

        // Tiles are kept by mount and only rebound, so a refresh never takes the focus away from one.
        private void RebuildDriveTiles(List<Mount> forRemote)
        {
            var tiles = driveTiles.Controls.OfType<DriveRow>().ToDictionary(t => t.Mount.Id);
            driveTiles.SuspendLayout();
            for (var i = 0; i < forRemote.Count; i++)
            {
                var m = forRemote[i];
                var added = !tiles.Remove(m.Id, out var tile);
                if (added) driveTiles.Controls.Add(tile = NewDriveTile());
                tile!.Bind(m, GetMountStatusEnum(m), MountRemoteLost(m), remotes.FirstOrDefault(r => r.Name == m.RemoteName));
                if (added && driveList?.Controls.OfType<DriveRow>().FirstOrDefault(r => r.Mount.Id == m.Id) is { } known)
                    tile.TakeStats(known);
                driveTiles.Controls.SetChildIndex(tile, i);
            }
            foreach (var gone in tiles.Values)
            {
                driveTiles.Controls.Remove(gone);
                gone.Dispose();
            }
            SetTileTabStop(null);
            driveTiles.ResumeLayout();

            var connected = driveTiles.Controls.OfType<DriveRow>().Count(t => t.State.Group == DriveGroup.Connected);
            driveCount.Text = forRemote.Count == 0 ? "" : $"{connected} of {forRemote.Count} connected";
            driveTiles.Visible = forRemote.Count > 0;
            accountNoDrives.Visible = forRemote.Count == 0;
        }

        private DriveRow NewDriveTile()
        {
            var tile = new DriveRow(tile: true) { TabStop = false };
            tile.ActionRequested += async (_, action) => await RunDriveActionAsync(tile.Mount, action);
            tile.MenuRequested += (_, _) => ShowDriveMenu(tile);
            tile.KeyDown += DriveTile_KeyDown;
            tile.Enter += (_, _) => SetTileTabStop(tile);
            return tile;
        }

        // The tiles are one Tab stop: the given one, else the one that has it, else the first.
        private void SetTileTabStop(DriveRow? stop)
        {
            var tiles = driveTiles.Controls.OfType<DriveRow>().ToList();
            stop ??= tiles.FirstOrDefault(t => t.TabStop) ?? tiles.FirstOrDefault();
            foreach (var tile in tiles) tile.TabStop = tile == stop;
        }

        private void DriveTile_KeyDown(object? sender, KeyEventArgs e)
        {
            if (sender is not DriveRow from || e.Modifiers != Keys.None) return;
            var tiles = driveTiles.Controls.OfType<DriveRow>().ToList();
            var at = tiles.IndexOf(from);
            int? to = e.KeyCode switch
            {
                Keys.Left or Keys.Up => at - 1,
                Keys.Right or Keys.Down => at + 1,
                Keys.Home => 0,
                Keys.End => tiles.Count - 1,
                _ => null,
            };
            if (to is not { } index) return;
            e.Handled = true;
            var tile = tiles[Math.Clamp(index, 0, tiles.Count - 1)];
            tile.Select();
            detailScroll.ScrollControlIntoView(tile);
        }

        // The jobs whose source or destination is the account. Lines are kept by job, as the tiles are.
        private void RebuildJobLines(string account, List<TransferJob> users)
        {
            var lines = jobLines.Controls.OfType<AccountLine>().ToDictionary(l => (string)l.Tag!);
            var runs = jobQueue?.Snapshot();
            jobLines.SuspendLayout();
            for (var i = 0; i < users.Count; i++)
            {
                var job = users[i];
                if (!lines.Remove(job.Id, out var line))
                {
                    line = new AccountLine { Tag = job.Id, Margin = new Padding(0, 0, 0, 6), Width = settingsLine.Width, AccessibleDescription = "Opens the job to edit" };
                    line.Click += (_, _) => EditJobOfLine(job.Id); // the job's own dialog, here: no trip to the Jobs page
                    jobLines.Controls.Add(line);
                }
                var active = runs?.Where(r => r.JobId == job.Id && r.IsActive)
                    .OrderByDescending(r => r.State == JobRunState.Running).FirstOrDefault()?.State;
                var (state, failed) = AccountListModel.JobState(job, active);
                line.Show(Glyphs.Calendar, string.IsNullOrWhiteSpace(job.Name) ? "(unnamed job)" : job.Name,
                    AccountListModel.JobSummary(job, account), state, failed);
                jobLines.Controls.SetChildIndex(line, i);
                line.TabIndex = i;
            }
            foreach (var gone in lines.Values)
            {
                jobLines.Controls.Remove(gone);
                gone.Dispose();
            }
            jobLines.ResumeLayout();
            jobCount.Text = users.Count.ToString();
            jobsHeading.Visible = jobLines.Visible = users.Count > 0;
        }

        private void EditJobOfLine(string jobId)
        {
            if (jobs.FirstOrDefault(j => j.Id == jobId) is { } job) RunSavedJob(job);
        }

        // Never shown, even when the settings are opened.
        private static bool IsSecret(string name)
        {
            var n = name.ToLowerInvariant();
            return n is "type" or "key" or "pass" or "cookie" or "cookies" or "key_pem" or "sas_url" or "service_account_credentials"
                    or "access_grant" or "connection_string" or "headers"
                || new[] { "password", "password2", "_pass", "passphrase", "secret", "token", "_key" }.Any(n.EndsWith);
        }

        // Disposing a control takes it out of its list, so the walk is over a copy.
        private static void DisposeChildren(Control parent)
        {
            foreach (var child in parent.Controls.Cast<Control>().ToArray()) child.Dispose();
        }

        private void RebuildSettings(RcloneRemote remote)
        {
            settingsBody.SuspendLayout();
            DisposeChildren(settingsBody);

            // Name, type and drives are in the header: this shows only the settings stored in rclone.conf.
            var pairs = remote.Parameters
                .Where(kv => !IsSecret(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value)).Take(8).ToList();
            settingsBody.Width = Math.Max(400, settingsBody.Width);
            var font = new Font(Font.FontFamily, 9f);
            var y = 8;
            foreach (var (k, v) in pairs)
            {
                settingsBody.Controls.Add(new Label
                {
                    UseMnemonic = false,
                    AutoEllipsis = true,
                    Text = k,
                    Location = new Point(12, y),
                    Size = new Size(150, TextLine(font)),
                    Font = font,
                    ForeColor = Theme.TextSecondary
                });
                settingsBody.Controls.Add(new Label
                {
                    UseMnemonic = false,
                    Text = v,
                    Location = new Point(170, y),
                    Size = new Size(settingsBody.Width - 182, TextLine(font)),
                    Font = font,
                    ForeColor = Theme.TextPrimary,
                    AutoEllipsis = true,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                });
                y += TextLine(font) + 8;
            }
            settingsBody.Height = y + 4;
            settingsBody.ResumeLayout();

            // An account that only holds a sign-in token has nothing to show: no line that opens nothing.
            settingsLine.Tag = remote.Parameters.TryGetValue("scope", out var scope) && scope.Length > 0
                ? $"Stored in rclone.conf · scope: {scope}" : "Stored in rclone.conf";
            settingsLine.Visible = pairs.Count > 0;
            SetSettingsExpanded(false);
        }

        private void SetSettingsExpanded(bool expanded)
        {
            settingsExpanded = expanded;
            settingsLine.Show(expanded ? Glyphs.ChevronDown : Glyphs.ChevronRight, "Account settings",
                (string)settingsLine.Tag!, expanded ? "Hide" : "Show");
            settingsBody.Visible = expanded;
        }

        // Refresh coalescer. Multiple RefreshMountList() calls in the same tick (auto-
        // mount loops, retry logic, poll ticks that all touch state) collapse to a single
        // do-the-work pass after a very short idle window. 50 ms is imperceptible but
        // eats a burst of 4-8 calls.
        private System.Windows.Forms.Timer? refreshDebounce;

        private void RefreshMountList()
        {
            if (refreshDebounce is null)
            {
                refreshDebounce = new System.Windows.Forms.Timer { Interval = 50 };
                refreshDebounce.Tick += (_, _) =>
                {
                    refreshDebounce!.Stop();
                    DoRefreshMountList();
                };
            }
            refreshDebounce.Stop();
            refreshDebounce.Start();
        }

        private void DoRefreshMountList()
        {
            // Legacy name — now updates the account list and repaints the detail pane.
            // An edited or removed mount can add or drop a stand-in account.
            if (railList.Controls.OfType<RemoteRow>().Select(r => r.Remote?.Name).SequenceEqual(RailRemotes().Select(r => r.Name)))
            {
                UpdateRailStatus();
                RefreshDetail();
                RefreshDrives();
            }
            else RebuildRail(); // refreshes the drives too
            UpdateStatusBar();
        }

        private void UpdateRailStatus()
        {
            foreach (var row in railList.Controls.OfType<RemoteRow>())
                if (row.Remote is not null) BindRailRow(row, row.Remote);
        }

        private string? railQuery;

        private void FilterRail(string? query)
        {
            railQuery = query;
            foreach (var row in railList.Controls.OfType<RemoteRow>()) row.Visible = MatchesRailQuery(row);
            UpdateRailTabStop();
        }

        private bool MatchesRailQuery(RemoteRow row)
        {
            var query = (railQuery ?? "").Trim();
            return row.Remote is { } remote
                && (query.Length == 0
                    || remote.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || remote.Type.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private RcloneRemote? GetSelectedRailRemote() =>
            RailRemotes().FirstOrDefault(r => string.Equals(r.Name, selectedRemoteName, StringComparison.Ordinal));
    }
}

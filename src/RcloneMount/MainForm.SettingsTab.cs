using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount
{
    // Construction of the Settings tab. Sectioned blocks under the page title:
    //   Prerequisites · RcloneMount · Startup & updates · Appearance · Backup & data
    //
    // Fields assigned here (chkAutoCheck, themeRadioAuto, backupsCombo, etc.) are
    // declared in MainForm.cs — this file just owns the construction pass.
    public partial class MainForm
    {
        private void BuildSettingsTab(Panel tabPrereq)
        {
            // Display scaling and Windows text size grow the text, not pixels: every metric below is
            // written for 100 % (a 16 px line) and grows with the line. Widths stay within the page.
            var scale = Math.Max(1f, Font.Height / 16f);
            int S(int px) => (int)Math.Round(px * scale);
            // Right of this a card is under the page's scroll bar.
            var inner = LayoutMetrics.CardFullWidth - SystemInformation.VerticalScrollBarWidth;

            // Small section headers group the cards into blocks.
            Label MakeSectionHeader(string text, int y) => new()
            {
                Text = text,
                UseMnemonic = false,
                Location = new Point(12, y),
                AutoSize = true,
                Font = new Font(Font.FontFamily, 8.5f, FontStyle.Bold),
                ForeColor = Theme.TextTertiary,
                BackColor = Color.Transparent
            };
            // The page title, as on the Drives, Transfers and Jobs pages; it scrolls with the cards.
            var title = new Label { Text = "Settings", AutoSize = true, Location = new Point(12, 4), Font = new Font(Font.FontFamily, 15f, FontStyle.Bold), ForeColor = Theme.TextPrimary };
            // Sections stack: each starts under the one before, at `y`. The App section sits between
            // Prerequisites and Startup & updates, next to the rclone/WinFsp version panels.
            var y = title.Top + Math.Max(TextRenderer.MeasureText("Ag", title.Font).Height, S(28)) + 12;
            Label Section(string text)
            {
                var header = MakeSectionHeader(text, y);
                y += S(28);
                return header;
            }

            var hdrPrereq = Section("Prerequisites");
            // The two cards sit side by side, unless the wider button row no longer fits half the page.
            var stacked = 15 + S(170) + 10 + S(140) + 15 > (inner - LayoutMetrics.CardGutter) / 2;
            var halfWidthNow = stacked ? inner - LayoutMetrics.CardGutter * 2 : LayoutMetrics.CardHalfWidth;
            Label Version(string text, int top) => new()
            {
                UseMnemonic = false, AutoEllipsis = true, Location = new Point(15, S(top)),
                Size = new Size(halfWidthNow - 30, S(22)), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Text = text, TextAlign = ContentAlignment.MiddleLeft,
            };
            Button At(string text, int x, int top, int width) =>
                new() { Text = text, Location = new Point(x, S(top)), Size = new Size(S(width), S(30)) };

            // rclone and WinFsp side by side. Two-row button layout because the buttons
            // don't fit on one line at the halved card width.
            var rcloneGroup = MakeSettingsCard("rclone", new Point(12, y), new Size(halfWidthNow, S(170)), AnchorStyles.Top | AnchorStyles.Left);
            lblRcloneInstalled = Version("Detecting rclone...", 30);
            lblRcloneLatest    = Version("Latest: (not checked)", 56);
            var second = 15 + S(170) + 10; // the second button column
            btnLocateRclone  = At("Locate rclone.exe...", 15, 90, 170);
            btnLocateRclone.Click += BtnLocateRclone_Click;
            btnCheckRclone   = At("Check for update", second, 90, 140);
            btnCheckRclone.Click += async (_, _) => await CheckRcloneUpdateAsync(showMessages: true);
            btnInstallRclone = At("Download && install", 15, 128, 170);
            btnInstallRclone.Enabled = false;
            btnInstallRclone.Click += async (_, _) => await InstallRcloneUpdateAsync();
            var btnRcloneWebsite = At("Open rclone.org", second, 128, 140);
            btnRcloneWebsite.Click += (_, _) => OpenUrl("https://rclone.org/downloads/");
            rcloneGroup.Controls.AddRange(new Control[] { lblRcloneInstalled, lblRcloneLatest, btnLocateRclone, btnCheckRclone, btnInstallRclone, btnRcloneWebsite });

            var winFspAt = stacked ? new Point(12, y + S(170) + LayoutMetrics.CardGutter)
                : new Point(LayoutMetrics.CardGutter * 2 + halfWidthNow, y);
            var winFspGroup = MakeSettingsCard("WinFsp", winFspAt, new Size(halfWidthNow, S(170)), AnchorStyles.Top | AnchorStyles.Left);
            lblWinFspInstalled = Version("Detecting WinFsp...", 30);
            lblWinFspLatest    = Version("Latest: (not checked)", 56);
            btnCheckWinFsp   = At("Check for update", 15, 90, 140);
            btnCheckWinFsp.Click += async (_, _) => await CheckWinFspUpdateAsync(showMessages: true);
            btnInstallWinFsp = At("Download && install", 15 + S(140) + 10, 90, 170);
            btnInstallWinFsp.Enabled = false;
            btnInstallWinFsp.Click += async (_, _) => await InstallWinFspUpdateAsync();
            var btnWinFspWebsite = At("Open winfsp.dev", 15, 128, 140);
            btnWinFspWebsite.Click += (_, _) => OpenUrl("https://winfsp.dev/rel/");
            winFspGroup.Controls.AddRange(new Control[] { lblWinFspInstalled, lblWinFspLatest, btnCheckWinFsp, btnInstallWinFsp, btnWinFspWebsite });
            y = winFspGroup.Bottom + S(20);

            // Two-column layout that stretches with the tab. Standard Anchor tricks
            // can't split a container in half — either the cards run into each other or
            // leave a growing gap in the middle. So we handle Resize explicitly.
            void LayoutPrereqCards()
            {
                var cardArea = tabPrereq.ClientSize.Width - LayoutMetrics.CardGutter * 2;
                if (cardArea <= 0) return;
                if (stacked) { rcloneGroup.Width = winFspGroup.Width = cardArea; return; }
                var halfWidth = (cardArea - LayoutMetrics.CardGutter) / 2;
                if (halfWidth < 260) halfWidth = 260;
                rcloneGroup.Width = halfWidth;
                winFspGroup.Location = new Point(LayoutMetrics.CardGutter + halfWidth + LayoutMetrics.CardGutter, winFspGroup.Location.Y);
                winFspGroup.Width = halfWidth;
            }
            tabPrereq.Resize += (_, _) => LayoutPrereqCards();
            tabPrereq.HandleCreated += (_, _) => LayoutPrereqCards();

            // App card — version + release-channel state. Compact single row.
            var hdrApp = Section("RcloneMount");
            var appCard = MakeSettingsCard("", new Point(12, y), new Size(LayoutMetrics.CardFullWidth, S(76)), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            var checkAt = 720 - 2 * (S(140) - 140); // moves left as the two buttons widen
            Label AppLine(string text, int top) => new()
            {
                Text = text, AutoEllipsis = true, Location = new Point(15, S(top)), Size = new Size(checkAt - 20, S(22)),
                TextAlign = ContentAlignment.MiddleLeft,
            };
            lblAppInstalled = AppLine($"Installed: RcloneMount v{AppVersion}", 14);
            lblAppLatest = AppLine("Latest: (not checked)", 40);
            lblAppLatest.ForeColor = Theme.TextSecondary;
            btnCheckAppUpdate = At("Check for update", checkAt, 24, 140);
            btnCheckAppUpdate.Click += async (_, _) => await CheckAppUpdateAsync(showMessages: true);
            btnInstallAppUpdate = At("Install update", checkAt + S(150), 24, 140);
            btnInstallAppUpdate.Enabled = false;
            btnInstallAppUpdate.Click += async (_, _) => await InstallAppUpdateAsync();
            appCard.Controls.AddRange(new Control[] { lblAppInstalled, lblAppLatest, btnCheckAppUpdate, btnInstallAppUpdate });
            y = appCard.Bottom + S(12);

            // Startup card — four switches on one row with short labels; tooltips
            // carry the full explanation.
            // Title left empty — the "Startup & updates" section header already names
            // this card, and repeating the label inside was visual noise.
            var hdrStartup = Section("Startup & updates");
            var startupCard = MakeSettingsCard("", new Point(12, y), new Size(LayoutMetrics.CardFullWidth, S(66)), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            ToggleButton MakeSwitch(string text) => new() { Switch = true, Text = text, AutoSize = true, Margin = new Padding(0, 0, 18, 0) };
            chkStartWithWindows = MakeSwitch("Start with Windows");
            chkAutoCheck        = MakeSwitch("Check for updates at startup");
            chkAutoInstall      = MakeSwitch("Auto-install updates");
            chkNotifications    = MakeSwitch("Notifications");
            chkAutoCheck.SetCheckedSilent(true);
            chkNotifications.SetCheckedSilent(true);
            iconToolTip.SetToolTip(chkAutoCheck,        "Check GitHub for rclone and WinFsp updates on each startup.");
            iconToolTip.SetToolTip(chkAutoInstall,      "When on, RcloneMount disconnects drives, installs updates, and reconnects on next startup.");
            iconToolTip.SetToolTip(chkStartWithWindows, "Launch RcloneMount hidden to the tray when Windows signs in.");
            iconToolTip.SetToolTip(chkNotifications,    "Show tray balloons when drives connect at startup, stop unexpectedly or recover. Serious app errors always surface.");
            chkAutoCheck.CheckedChanged += async (_, _) =>
            {
                if (suppressChangeEvents) return;
                checkForUpdatesOnStartup = chkAutoCheck.Checked;
                await SaveSettingsAsync();
            };
            chkAutoInstall.CheckedChanged += async (_, _) =>
            {
                if (suppressChangeEvents) return;
                autoInstallUpdates = chkAutoInstall.Checked;
                await SaveSettingsAsync();
            };
            chkStartWithWindows.CheckedChanged += ChkStartWithWindows_CheckedChanged;
            chkNotifications.CheckedChanged += async (_, _) =>
            {
                if (suppressChangeEvents) return;
                notificationsEnabled = chkNotifications.Checked;
                await SaveSettingsAsync();
            };
            // Font set so the switches measure with it before the card is on the page.
            var switchRow = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(8, S(16), 8, 0), Font = Font };
            switchRow.Controls.AddRange(new Control[] { chkStartWithWindows, chkAutoCheck, chkAutoInstall, chkNotifications });
            startupCard.Controls.Add(switchRow);
            // The switches wrap onto more lines when their labels are large.
            startupCard.Height = Math.Max(S(66), switchRow.GetPreferredSize(new Size(inner, 0)).Height + S(16));
            y = startupCard.Bottom + S(22);

            // Appearance card — three toggle buttons acting as a segmented control.
            // Title left empty — the "Appearance" section header names it.
            var hdrAppearance = Section("Appearance");
            var appearanceCard = MakeSettingsCard("", new Point(12, y), new Size(LayoutMetrics.CardFullWidth, S(66)), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            var lblTheme = new Label { Text = "Theme:", Location = new Point(15, S(20)), AutoSize = true };
            ToggleButton Choice(string text, int at) => new()
            {
                Text = text, Location = new Point(15 + S(70) + at * S(95), S(16)), Size = new Size(S(90), S(32)), AutoToggle = false,
            };
            themeRadioAuto  = Choice("System", 0);
            themeRadioLight = Choice("Light", 1);
            themeRadioDark  = Choice("Dark", 2);
            themeRadioAuto.SetCheckedSilent(true);
            appearanceCard.Controls.AddRange(new Control[] { lblTheme, themeRadioAuto, themeRadioLight, themeRadioDark });

            void PickTheme(ToggleButton chosen, string value)
            {
                if (suppressChangeEvents) return;
                // Segmented behaviour — activate self, deactivate the other two.
                themeRadioAuto.SetCheckedSilent(chosen == themeRadioAuto);
                themeRadioLight.SetCheckedSilent(chosen == themeRadioLight);
                themeRadioDark.SetCheckedSilent(chosen == themeRadioDark);
                themePreferenceOverride = value;
                var target = value.ToLowerInvariant() switch
                {
                    "light" => ThemeMode.Light,
                    "dark"  => ThemeMode.Dark,
                    _       => Theme.DetectFromSystem()
                };
                if (target != Theme.Mode)
                    LiveSwitchTheme(target);
                _ = SaveSettingsAsync();
            }
            themeRadioAuto.Click  += (_, _) => PickTheme(themeRadioAuto,  "Auto");
            themeRadioLight.Click += (_, _) => PickTheme(themeRadioLight, "Light");
            themeRadioDark.Click  += (_, _) => PickTheme(themeRadioDark,  "Dark");

            y = appearanceCard.Bottom + S(20);

            // Settings backup card.
            // All interior controls use fixed positions (Anchor default = Top+Left) so
            // the card can safely stretch with tabPrereq without dragging children with it.
            var hdrData = Section("Backup & data");
            var backupCard = MakeSettingsCard("App backup", new Point(12, y), new Size(LayoutMetrics.CardFullWidth, S(180)), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            // The buttons end at the card's right edge; the folder box and the list take what is left.
            var fieldX = 15 + S(110) + 5;
            var defaultX = inner - S(90);
            var changeX = defaultX - 5 - S(100);
            var openX = inner - S(50);
            var restoreX = openX - 5 - S(140);

            // Row 1 — configurable backup folder.
            var lblBackupFolder = new Label
            {
                Text = "Backups folder:",
                Location = new Point(15, S(34)),
                Size = new Size(S(110), S(24)),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.TextSecondary
            };
            var txtBackupFolder = new TextBox
            {
                Location = new Point(fieldX, S(32)),
                Size = new Size(changeX - 10 - fieldX, S(26)),
                ReadOnly = true,
                BackColor = Theme.SurfaceBase,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle
            };
            var btnChangeFolder = At("Change...", changeX, 30, 100);
            var btnResetFolder  = At("Default", defaultX, 30, 90);

            // Row 2 — pick one of the auto-saved snapshots.
            var lblRestoreFrom = new Label
            {
                Text = "Recent backups:",
                Location = new Point(15, S(74)),
                Size = new Size(S(110), S(24)),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.TextSecondary
            };
            var cboBackups = new ThemedDropDown
            {
                Location = new Point(fieldX, S(72)),
                Size = new Size(restoreX - 10 - fieldX, S(26))
            };
            var btnRestoreBackup = At("Restore selected", restoreX, 70, 140);
            btnRestoreBackup.Enabled = false;
            var btnOpenBackupFolder = At("Open", openX, 70, 50);

            // Row 3 — restore from an arbitrary file (first-run migration path), and a
            // manual "backup now" that snapshots regardless of whether anything changed.
            var btnRestoreFromFile = At("Restore from file...", fieldX, 110, 180);
            var btnBackupNow       = At("Backup now", fieldX + S(180) + 10, 110, 140);

            var lblBackupCount = new Label
            {
                Text = "",
                Location = new Point(15, S(148)),
                Size = new Size(inner - 15, S(20)),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.TextTertiary
            };

            cboBackups.SelectedIndexChanged += (_, _) => btnRestoreBackup.Enabled = cboBackups.SelectedIndex >= 0;
            btnOpenBackupFolder.Click += (_, _) =>
            {
                try
                {
                    if (!System.IO.Directory.Exists(SettingsService.BackupsFolder))
                        System.IO.Directory.CreateDirectory(SettingsService.BackupsFolder);
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SettingsService.BackupsFolder}\"") { UseShellExecute = true });
                }
                catch { }
            };
            btnChangeFolder.Click     += async (_, _) => await ChangeBackupsFolderAsync();
            btnResetFolder.Click      += async (_, _) => await ResetBackupsFolderAsync();
            btnRestoreBackup.Click    += (_, _) => RestoreSelectedBackup(cboBackups);
            btnRestoreFromFile.Click  += (_, _) => RestoreFromFileDialog();
            btnBackupNow.Click        += async (_, _) => await BackupNowAsync();

            backupCard.Controls.Add(lblBackupFolder);
            backupCard.Controls.Add(txtBackupFolder);
            backupCard.Controls.Add(btnChangeFolder);
            backupCard.Controls.Add(btnResetFolder);
            backupCard.Controls.Add(lblRestoreFrom);
            backupCard.Controls.Add(cboBackups);
            backupCard.Controls.Add(btnRestoreBackup);
            backupCard.Controls.Add(btnOpenBackupFolder);
            backupCard.Controls.Add(btnRestoreFromFile);
            backupCard.Controls.Add(btnBackupNow);
            backupCard.Controls.Add(lblBackupCount);
            backupsCombo = cboBackups;
            backupsCountLabel = lblBackupCount;
            backupsFolderTextbox = txtBackupFolder;

            // Transfer totals card — persisted lifetime counters, restart-proof.
            y = backupCard.Bottom + S(12);
            var totalsCard = MakeSettingsCard("Transfer totals", new Point(12, y), new Size(LayoutMetrics.CardFullWidth, S(110)), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            var totalsBig = new Label
            {
                Text = "↓ 0 B   ·   ↑ 0 B   ·   Total 0 B",
                Location = new Point(15, S(34)),
                Size = new Size(700, S(26)),
                Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.TextPrimary
            };
            var totalsSince = new Label
            {
                Text = "",
                Location = new Point(15, S(66)),
                Size = new Size(700, S(20)),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.TextTertiary
            };
            var btnResetTotals = At("Reset", inner - S(90), 34, 90);
            btnResetTotals.Click += async (_, _) => await ResetLifetimeTotalsAsync();
            totalsCard.Controls.Add(totalsBig);
            totalsCard.Controls.Add(totalsSince);
            totalsCard.Controls.Add(btnResetTotals);
            lifetimeTotalsLabel = totalsBig;
            lifetimeSinceLabel = totalsSince;

            tabPrereq.Controls.Add(title);
            tabPrereq.Controls.Add(hdrPrereq);
            tabPrereq.Controls.Add(rcloneGroup);
            tabPrereq.Controls.Add(winFspGroup);
            tabPrereq.Controls.Add(hdrApp);
            tabPrereq.Controls.Add(appCard);
            tabPrereq.Controls.Add(hdrStartup);
            tabPrereq.Controls.Add(startupCard);
            tabPrereq.Controls.Add(hdrAppearance);
            tabPrereq.Controls.Add(appearanceCard);
            tabPrereq.Controls.Add(hdrData);
            tabPrereq.Controls.Add(backupCard);
            tabPrereq.Controls.Add(totalsCard);
        }
    }
}

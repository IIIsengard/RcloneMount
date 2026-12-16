using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount
{
    // Tray-icon and show/hide-to-tray behaviour. The tray menu is rebuilt on every
    // Opening event so it reflects the current mount states without needing
    // subscription plumbing.
    public partial class MainForm
    {
        protected override void SetVisibleCore(bool value)
        {
            if (!allowVisible)
            {
                value = false;
                if (!IsHandleCreated) CreateHandle();
                // Startup-to-tray path: the form never becomes visible, so the Load
                // event won't fire on its own — kick the startup work off explicitly
                // once the message loop is pumping, otherwise auto-mounts don't
                // attempt to connect until the user opens the window.
                if (!loadStarted && !loadKickoffScheduled)
                {
                    loadKickoffScheduled = true;
                    BeginInvoke(new Action(() => MainForm_Load(this, EventArgs.Empty)));
                }
            }
            base.SetVisibleCore(value);
        }

        private void ShowFromTray()
        {
            allowVisible = true;
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            BringToFront();
        }

        private void HideToTray()
        {
            // Order matters. Setting ShowInTaskbar=false on a VISIBLE form makes WinForms
            // recreate the window handle, which flashes the window back on screen for a
            // frame before it goes away. Hide first — then updating the taskbar flag on
            // an already-invisible form is silent.
            Hide();
            ShowInTaskbar = false;
        }

        private void TrayMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            trayMenu.Items.Clear();
            if (trayMenu.Renderer is not ThemedMenuRenderer) trayMenu.Renderer = new ThemedMenuRenderer();
            trayMenu.Items.Add("Show window", null, (_, _) => ShowFromTray());
            trayMenu.Items.Add(new ToolStripSeparator());

            if (mounts.Count == 0)
            {
                var noMounts = new ToolStripMenuItem("(no drives yet)") { Enabled = false };
                trayMenu.Items.Add(noMounts);
            }
            else
            {
                foreach (var m in mounts)
                {
                    // The Drives page's words and actions, so the two never disagree.
                    var lost = MountRemoteLost(m);
                    var state = DriveListModel.Describe(m, GetMountStatusEnum(m), lost, 0, 0);
                    var label = $"{m.RemoteName} → {m.DriveLetter}  ({state.Word})";
                    var sub = new ToolStripMenuItem(label.Replace("&", "&&")); // a lone & is a mnemonic
                    // Still up on an account that is gone: the word says "Connected", so say what else is wrong.
                    if (lost && state.Primary != DriveAction.Edit)
                        sub.DropDownItems.Add(new ToolStripMenuItem("Edit this drive and pick an account") { Enabled = false });

                    var mount = m;
                    void Add(string text, Func<Task> run) => sub.DropDownItems.Add(text, null, async (_, _) => await run());
                    switch (state.Primary)
                    {
                        case DriveAction.Open:
                            sub.DropDownItems.Add("Open in Explorer", null, (_, _) => OpenDriveExternally(mount));
                            break;
                        case DriveAction.Reconnect:
                            Add(DriveListModel.ActionText(state.Primary), () => RunDriveActionAsync(mount, DriveAction.Reconnect));
                            break;
                        case DriveAction.Edit:
                            Add(DriveListModel.ActionText(state.Primary), () => { ShowFromTray(); return RunDriveActionAsync(mount, DriveAction.Edit); });
                            break;
                        default: // Connect, Try again
                            Add(DriveListModel.ActionText(state.Primary), () => MountFromTrayAsync(mount));
                            break;
                    }
                    if (state.Toggle == DriveAction.Disconnect) Add("Disconnect", () => UnmountFromTrayAsync(mount));
                    sub.DropDown.Renderer = trayMenu.Renderer; // a submenu does not take its parent's
                    trayMenu.Items.Add(sub);
                }
            }

            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(new ToolStripMenuItem("rclone terminal", null, BtnRcloneTerminal_Click) { Enabled = configService is not null });
            var silence = new ToolStripMenuItem("Silence notifications")
            {
                Checked = !notificationsEnabled,
                CheckOnClick = true
            };
            silence.Click += async (_, _) =>
            {
                notificationsEnabled = !silence.Checked;
                if (chkNotifications is not null)
                    chkNotifications.SetCheckedSilent(notificationsEnabled);
                await SaveSettingsAsync();
            };
            trayMenu.Items.Add(silence);
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Exit", null, (_, _) => { exitFromTray = true; Close(); });
        }

        // An amber dot on the tray icon while a drive needs attention; its tooltip says it in words.
        private void ShowTrayAttention(int count)
        {
            if (trayIcon is null || shutdownComplete) return; // a late refresh after the icon is disposed
            var size = SystemInformation.SmallIconSize.Width;
            trayIcon.Icon = count == 0 ? AppIcon.Get(size) : AppIcon.Attention(size);
            trayIcon.Text = count == 0 ? "RcloneMount"
                : $"RcloneMount - {count} {(count == 1 ? "drive needs" : "drives need")} attention";
        }

        private async Task MountFromTrayAsync(Mount m)
        {
            m.UnmountedByUser = false; // asked for: also when it cannot start now
            if (MountStartError(m) is { } why)
            {
                activityLog.Warn(why);
                Notify("Could not connect", why, ToolTipIcon.Error);
                return;
            }
            if (winFspInfo is null) return;
            CancelRetry(m.Id);
            try
            {
                if (!await StartMountAsync(m))
                {
                    Notify("Could not connect", $"No free drive letters are available for {m.RemoteName}.", ToolTipIcon.Error);
                    return;
                }
                var live = m.DriveLetter;
                if (await WaitForDriveReadyAsync(live, TimeSpan.FromSeconds(15)))
                {
                    ShellNotifier.DriveAdded(live);
                    NotifyMountUp(m);
                }
                RefreshMountList();
            }
            catch (Exception ex)
            {
                Notify("Could not connect", ex.Message, ToolTipIcon.Error);
            }
        }

        private async Task UnmountFromTrayAsync(Mount m)
        {
            if (mountService is null) return;
            if (!await UploadsGuardAsync(new[] { m }, "Disconnect", interactive: true)) return;
            KeepUnmounted(m);
            try
            {
                var (live, _) = await StopMountAsync(m);
                NotifyMountDown(m, live);
                RefreshMountList();
            }
            catch (Exception ex)
            {
                Notify("Could not disconnect", ex.Message, ToolTipIcon.Error);
            }
        }

        private void OpenDriveExternally(Mount m)
        {
            var root = m.DriveLetter.TrimEnd(':') + ":\\";
            if (!System.IO.Directory.Exists(root)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true }); } catch { }
        }
    }
}

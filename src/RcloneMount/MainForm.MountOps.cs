using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount
{
    // Mount lifecycle: mount / unmount / edit / remove, plus drive-ready polling,
    // status-enum computation, and the auto-remount retry loop with exponential
    // backoff. Everything that operates on a single Mount lives here.
    public partial class MainForm
    {
        private async void BtnAddMount_Click(object? sender, EventArgs e)
        {
            if (remotes.Count == 0)
            {
                MessageBox.Show("Add an account first.", "No accounts", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using var dlg = new AddMountForm(remotes, existing: null, allMounts: mounts);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Result is not null)
            {
                mounts.Add(dlg.Result);
                RefreshMountList();
                await SaveSettingsAsync();
                SetStatus($"Added drive {dlg.Result.RemoteName} → {dlg.Result.DriveLetter}.");
            }
        }

        private async Task EditMountAsync(Mount selected)
        {
            using var dlg = new AddMountForm(RemotesToEdit(selected), selected, allMounts: mounts);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Result is not null)
            {
                selected.RemoteName = dlg.Result.RemoteName;
                selected.RemotePath = dlg.Result.RemotePath;
                selected.DriveLetter = dlg.Result.DriveLetter;
                selected.VfsCacheMode = dlg.Result.VfsCacheMode;
                selected.ExtraFlags = dlg.Result.ExtraFlags;
                selected.CacheDir = dlg.Result.CacheDir;
                selected.VfsCacheMaxSize = dlg.Result.VfsCacheMaxSize;
                selected.VfsCacheMinFreeSpace = dlg.Result.VfsCacheMinFreeSpace;
                selected.AutoMount = dlg.Result.AutoMount;
                selected.MountFailed = false; // that was the old settings
                selected.FailureReason = null;

                if (!selected.AutoMount) CancelRetry(selected.Id);

                RefreshMountList();
                await SaveSettingsAsync();
                SetStatus("Drive updated.");
            }
        }

        // The edit dialog's choices. A usable remote the list does not show is offered too, so it stays selected;
        // a lost one is not, so the dialog selects nothing and the user has to pick.
        private IReadOnlyList<RcloneRemote> RemotesToEdit(Mount m) =>
            !MountRemoteExists(m) || remotes.Any(r => r.Name == m.RemoteName) ? remotes
            : remotes.Append(RcloneRemote.FromEnvironment(m.RemoteName) ?? new RcloneRemote { Name = m.RemoteName }).ToList();

        private async Task RemoveMountAsync(Mount selected)
        {
            if (ConfirmDialog.Show(this, "Remove drive",
                    $"Remove drive {selected.DriveLetter} ({selected.RemoteName})?\n\nYour files stay in the account.") != DialogResult.Yes)
                return;
            if (!await UploadsGuardAsync(new[] { selected }, "Remove", interactive: true, resumes: false)) return;

            CancelRetry(selected.Id);

            if (mountService is not null && mountService.IsMounted(selected))
                await mountService.UnmountAsync(selected);

            mounts.Remove(selected);
            RefreshMountList();
            await SaveSettingsAsync();
            SetStatus("Drive removed.");
        }

        private async Task MountAsync(Mount selected)
        {
            selected.UnmountedByUser = false; // asked for: also when it cannot start now

            if (MountStartError(selected) is { } why)
            {
                MessageBox.Show(why, "Cannot connect", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            CancelRetry(selected.Id);

            if (winFspInfo is null)
            {
                var choice = MessageBox.Show(
                    "WinFsp is not installed. Drives cannot connect without it.\n\nOpen the WinFsp download page now?",
                    "WinFsp required", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (choice == DialogResult.Yes)
                    OpenUrl("https://winfsp.dev/rel/");
                return;
            }

            try
            {
                var requested = selected.DriveLetter;
                if (!await StartMountAsync(selected))
                {
                    MessageBox.Show(
                        $"No free drive letters are available for {selected.RemoteName}. Free up a letter and try again.",
                        "No drive letter available", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    SetStatus("Not connected: no drive letter is free.");
                    return;
                }
                // Kept: if rclone exits while we wait, the mount goes back to its configured letter.
                var live = selected.DriveLetter;
                var wasFallback = !string.Equals(live, requested, StringComparison.OrdinalIgnoreCase);
                if (wasFallback) SetStatus($"{requested} taken; using {live} for {selected.RemoteName}.");

                SetStatus($"Connecting {live}...");
                RefreshMountList();

                var ready = await WaitForDriveReadyAsync(live, TimeSpan.FromSeconds(15), () => mountService?.IsMounted(selected) != true);
                RefreshMountList();
                if (ready)
                {
                    ShellNotifier.DriveAdded(live);
                    if (wasFallback)
                    {
                        SetStatus($"Connected {selected.RemoteName} at {live} (fallback from {requested}).");
                        Notify("Drive letter changed",
                            $"{requested} was in use — {selected.RemoteName} is now on {live}.",
                            ToolTipIcon.Warning, 4000);
                    }
                    else
                    {
                        SetStatus($"Connected {selected.RemoteName} at {live}.");
                    }
                    NotifyMountUp(selected);
                }
                else if (mountService?.IsMounted(selected) == true)
                {
                    SetStatus($"rclone launched, but {live} did not become ready within 15s. Check log for errors.");
                }
                // else rclone exited while we waited: MountExited reports it and marks the drive failed.
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not connect: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatusError("Could not connect.", ex);
            }
        }

        // A mount started by hand (button, tray, --mount): picks the drive letter, falling back to a
        // free one when the configured letter is taken, then starts rclone. False: no letter is free
        // and nothing was started. Call on the UI thread with mountService set.
        private async Task<bool> StartMountAsync(Mount m)
        {
            if (mountService!.IsMounted(m)) return true; // picking again would move a live mount's letter
            var requested = m.DriveLetter;
            if (!ResolveDriveLetterForMount(m, out var chosen, out var wasFallback)) return false;
            if (wasFallback)
                activityLog.Info($"Drive {requested} was taken — falling back to {chosen} for {m.RemoteName}.");
            await StartRcloneAsync(m);
            return true;
        }

        // Every mount path starts rclone here, so none starts a remote that is not there.
        // A refused or failed start puts the configured letter back.
        private async Task StartRcloneAsync(Mount m)
        {
            try
            {
                if (MountStartError(m) is { } why) throw new InvalidOperationException(why);
                await mountService!.MountAsync(m);
                m.MountFailed = false;
                m.FailureReason = null;
            }
            catch (Exception ex)
            {
                m.MountFailed = true;
                m.FailureReason = ex.Message;
                RestoreConfiguredDriveLetter(m);
                throw;
            }
        }

        // False at the timeout, or as soon as `gone` says rclone has exited: waiting on a dead mount holds up the caller.
        internal static async Task<bool> WaitForDriveReadyAsync(string driveLetter, TimeSpan timeout, Func<bool>? gone = null)
        {
            var root = driveLetter.TrimEnd(':') + ":\\";
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && gone?.Invoke() != true)
            {
                try
                {
                    if (System.IO.Directory.Exists(root))
                        return true;
                }
                catch { }
                await Task.Delay(250);
            }
            return false;
        }

        // Every unmount path calls this first so a mount upload is never cut off without a
        // word. Interactive: Wait / <action> anyway / Cancel, also when rclone does not answer.
        // Automatic: refuse while uploads are pending; an RC that does not answer does not block.
        // resumes: false for Remove / Rename / Delete, whose queued files never upload afterwards.
        private async Task<bool> UploadsGuardAsync(IEnumerable<Mount> targets, string action, bool interactive, bool resumes = true)
        {
            var list = targets.ToList();
            var pending = await CountPendingUploadsAsync(list);
            var step = UploadsGuard.Decide(pending, interactive);
            if (step != UploadsGuardStep.Ask) return step == UploadsGuardStep.Proceed;

            using var dlg = new PendingUploadsDialog(action, pending, resumes, () => CountPendingUploadsAsync(list));
            // Hidden in the tray or minimised: an owned dialog would hide with its owner (Windows hides
            // a minimised owner's windows), so show it unowned, centred and on top.
            var owner = Visible && WindowState != FormWindowState.Minimized ? this : null;
            if (owner is null) { dlg.StartPosition = FormStartPosition.CenterScreen; dlg.TopMost = true; }
            DialogResult result;
            uploadsDialog = dlg;
            try { result = dlg.ShowDialog(owner); }
            finally { uploadsDialog = null; }
            if (result == DialogResult.Yes)
                activityLog.Warn($"{action} went ahead with {pending?.ToString() ?? "an unknown number of"} drive upload(s) pending; " +
                    (resumes ? "rclone resumes them on the next connect." : "they stay only in rclone's local cache and will not be uploaded."));
            return result is DialogResult.OK or DialogResult.Yes;
        }

        // null when a running target's rclone did not answer: unknown, not 0.
        private async Task<int?> CountPendingUploadsAsync(IReadOnlyList<Mount> targets)
        {
            if (mountService is null) return 0;
            var ports = targets.Select(m => mountService.GetRcPort(m)).OfType<int>().ToList();
            return UploadsGuard.Sum(await Task.WhenAll(ports.Select(p => RcloneStatsPoller.FetchUploadsPendingAsync(p))));
        }

        // Unmounts and tells Explorer. Letter is the one the drive was on, taken first: by the time
        // rclone has gone, MountExited may already have put the configured letter back, and that one
        // is usually held by whatever caused the fallback. StillMounted: the drive is up, because rclone
        // survived the kill or another process holds the letter.
        private async Task<(string Letter, bool StillMounted)> StopMountAsync(Mount m)
        {
            var live = m.DriveLetter;
            var survived = await mountService!.UnmountAsync(m);
            ShellNotifier.DriveRemoved(live);
            // If this mount was on a session-fallback letter, revert to the user's
            // configured letter now the drive is gone so the row shows their intent.
            RestoreConfiguredDriveLetter(m);
            return (live, survived || RcloneMountService.IsDriveMountedExternally(live));
        }

        // True when the drive is still mounted afterwards (the user kept it, declined the kill, or the
        // unmount failed): a caller that wants a fresh mount must not start one.
        private async Task<bool> UnmountAsync(Mount selected, string action = "Disconnect")
        {
            if (mountService is null) return true;
            if (!await UploadsGuardAsync(new[] { selected }, action, interactive: true)) return true;

            KeepUnmounted(selected);

            try
            {
                SetStatus($"Disconnecting {selected.DriveLetter}...");
                var (live, stillMounted) = await StopMountAsync(selected);

                if (stillMounted)
                {
                    var choice = MessageBox.Show(
                        $"{live} is still connected by another rclone process (not started by this app).\n\nKill it now?",
                        "Connected elsewhere", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (choice == DialogResult.Yes)
                    {
                        var killed = await RcloneMountService.KillExternalRcloneMountAsync(live);
                        SetStatus(killed > 0
                            ? $"Killed {killed} external rclone process(es) on {live}."
                            : $"No matching external rclone process found for {live}.");
                        stillMounted = killed == 0;
                    }
                }
                else
                {
                    SetStatus($"Disconnected {live}.");
                    NotifyMountDown(selected, live);
                }
                RefreshMountList();
                return stillMounted;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not disconnect: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return true;
            }
        }

        private void OpenDrive(Mount selected)
        {
            if (string.IsNullOrEmpty(selected.DriveLetter)) return;

            var root = selected.DriveLetter.TrimEnd(':') + ":\\";
            if (!System.IO.Directory.Exists(root))
            {
                MessageBox.Show($"Drive {selected.DriveLetter} is not accessible yet. It may still be initializing.",
                    "Drive not ready", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open drive: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Builds the set of drive letters that are currently OFF-LIMITS for a new mount:
        // every letter Windows has already assigned (physical, network, SUBST, another
        // rclone…) plus every letter reserved by another configured mount (excluding
        // the one we're resolving for, so its own letter can still be picked). We look
        // at BOTH the currently-mutated DriveLetter and the shadow "configured" letter
        // so an in-flight fallback doesn't accidentally free up the original letter for
        // someone else to grab.
        private HashSet<char> BuildUsedDriveLetters(string? excludeMountId)
        {
            var used = new HashSet<char>();
            foreach (var d in System.IO.DriveInfo.GetDrives())
            {
                if (!string.IsNullOrEmpty(d.Name))
                    used.Add(char.ToUpperInvariant(d.Name[0]));
            }
            foreach (var other in mounts)
            {
                if (excludeMountId is not null && other.Id == excludeMountId) continue;
                if (!string.IsNullOrEmpty(other.DriveLetter))
                    used.Add(char.ToUpperInvariant(other.DriveLetter[0]));
                if (configuredDriveLetters.TryGetValue(other.Id, out var orig) && !string.IsNullOrEmpty(orig))
                    used.Add(char.ToUpperInvariant(orig[0]));
            }
            return used;
        }

        // Returns "X:" for a letter that's actually free right now, preferring the mount's
        // configured letter and scanning D→Z when it's taken. Returns null if every letter
        // in the searchable range is in use.
        private string? PickAvailableDriveLetter(Mount m)
        {
            var used = BuildUsedDriveLetters(excludeMountId: m.Id);
            if (!string.IsNullOrEmpty(m.DriveLetter))
            {
                var preferred = char.ToUpperInvariant(m.DriveLetter[0]);
                if (preferred >= 'A' && preferred <= 'Z' && !used.Contains(preferred))
                    return preferred + ":";
            }
            for (var c = 'D'; c <= 'Z'; c++)
                if (!used.Contains(c)) return c + ":";
            return null;
        }

        // Call BEFORE handing a mount to mountService.MountAsync. If the configured
        // letter is taken (by Windows or another rclone), quietly mutates mount.DriveLetter
        // to the next free letter and stashes the original in configuredDriveLetters so
        // it can be restored later. `fallbackLetter` receives the chosen letter (which
        // may equal the original when no fallback was needed) so callers can log/notify.
        // Returns false when we can't find any free letter — the caller should abort
        // the mount attempt with a clear error rather than passing "" to rclone.
        private bool ResolveDriveLetterForMount(Mount m, out string chosenLetter, out bool changed)
        {
            var picked = PickAvailableDriveLetter(m);
            if (picked is null)
            {
                chosenLetter = m.DriveLetter;
                changed = false;
                return false;
            }
            changed = !string.Equals(picked, m.DriveLetter, StringComparison.OrdinalIgnoreCase);
            if (changed)
            {
                // Preserve the FIRST original we ever saw — subsequent re-fallbacks in
                // the same session should still map back to the user's actual choice.
                if (!configuredDriveLetters.ContainsKey(m.Id))
                    configuredDriveLetters[m.Id] = m.DriveLetter;
                m.DriveLetter = picked;
            }
            chosenLetter = picked;
            return true;
        }

        // Called once a mount is truly gone (process exited or user unmounted) so the
        // row rebinds to the user's configured letter rather than the session fallback.
        private void RestoreConfiguredDriveLetter(Mount m)
        {
            if (configuredDriveLetters.Remove(m.Id, out var original) && !string.IsNullOrEmpty(original))
                m.DriveLetter = original;
        }

        private MountRowStatus GetMountStatusEnum(Mount m)
        {
            if (mountService is not null && mountService.IsMounted(m))
            {
                // Process still running, but the watchdog flagged the drive letter as
                // unreachable — surface as "Detached" so the user sees something is off
                // even though the child hasn't exited yet.
                return detachedMountIds.Contains(m.Id) ? MountRowStatus.Detached : MountRowStatus.Mounted;
            }
            if (RcloneMountService.IsDriveMountedExternally(m.DriveLetter)) return MountRowStatus.External;
            return MountRowStatus.Stopped;
        }

        private void ScheduleRetry(Mount mount)
        {
            var tries = mount.RetryAttempt;
            CancelRetry(mount.Id);
            if (MountRemoteLost(mount)) return; // its row says why; the user mounts it once the remote is right
            var cts = new CancellationTokenSource();
            retryCts[mount.Id] = cts;
            mount.RetryAttempt = tries + 1; // goes on counting: rclone that starts and exits again restarts the loop
            _ = RetryLoopAsync(mount, cts.Token);
        }

        private void CancelRetry(string mountId)
        {
            if (mounts.FirstOrDefault(m => m.Id == mountId) is { } mount) mount.RetryAttempt = 0;
            if (retryCts.Remove(mountId, out var cts))
            {
                try { cts.Cancel(); } catch { }
                cts.Dispose();
            }
        }

        // For every unmount the user asks for. The app's own (restore, exit, dropped drive) skip it.
        private void KeepUnmounted(Mount m)
        {
            m.UnmountedByUser = true;
            m.MountFailed = false;
            m.FailureReason = null;
            CancelRetry(m.Id);
        }

        private void CancelAllRetries()
        {
            foreach (var kv in retryCts)
            {
                try { kv.Value.Cancel(); kv.Value.Dispose(); } catch { }
            }
            retryCts.Clear();
        }

        // `attempt` counts from 1.
        internal static int RetryDelayMs(int attempt) => RetryDelaysMs[Math.Clamp(attempt - 1, 0, RetryDelaysMs.Length - 1)];

        private async Task RetryLoopAsync(Mount mount, CancellationToken ct)
        {
            var tried = false;
            while (!ct.IsCancellationRequested)
            {
                // The mount's count, not this loop's: an rclone that starts and exits again starts a new loop.
                var delayMs = RetryDelayMs(mount.RetryAttempt + (tried ? 1 : 0));
                try { await Task.Delay(delayMs, ct); }
                catch (OperationCanceledException) { return; }

                if (ct.IsCancellationRequested) return;
                if (MountRemoteLost(mount))
                {
                    CancelRetry(mount.Id);
                    if (IsHandleCreated) BeginInvoke(new Action(RefreshMountList));
                    return;
                }
                if (mountService is null || winFspInfo is null) continue;
                if (!MountRemoteExists(mount, askAgain: false)) continue; // no list to judge by: keeps waiting
                if (mountService.IsMounted(mount) || RcloneMountService.IsDriveMountedExternally(mount.DriveLetter))
                {
                    CancelRetry(mount.Id); // up: nothing left to count
                    return;
                }

                if (tried) mount.RetryAttempt++; // ScheduleRetry counted the first
                tried = true;
                try
                {
                    // Resolve on every attempt: what was taken last try may be free now,
                    // and vice-versa. Bail this attempt (not the loop) if nothing's free.
                    if (!ResolveDriveLetterForMount(mount, out _, out _))
                    {
                        mount.MountFailed = true;
                        mount.FailureReason = "no free drive letter";
                        if (IsHandleCreated) BeginInvoke(new Action(RefreshMountList));
                        continue;
                    }

                    if (IsHandleCreated) BeginInvoke(new Action(() =>
                        SetStatus($"Reconnecting {mount.RemoteName} → {mount.DriveLetter} (attempt {mount.RetryAttempt})...")));

                    await StartRcloneAsync(mount);
                    if (await WaitForDriveReadyAsync(mount.DriveLetter, TimeSpan.FromSeconds(15)))
                    {
                        ShellNotifier.DriveAdded(mount.DriveLetter);
                        CancelRetry(mount.Id);
                        if (IsHandleCreated) BeginInvoke(new Action(() =>
                        {
                            RefreshMountList();
                            Notify("Drive reconnected",
                                $"{mount.RemoteName} → {mount.DriveLetter} is back online.",
                                ToolTipIcon.Info);
                        }));
                        return;
                    }
                }
                catch
                {
                    // fall through to next backoff attempt
                    if (IsHandleCreated) BeginInvoke(new Action(RefreshMountList)); // the row now says it failed
                }
            }
        }

        // Shared balloon copy for a successful mount / unmount — used by both the window
        // buttons and the tray menu so tray-triggered operations get the same feedback
        // as clicks in the app. Muted by chkNotifications (via Notify).
        private void NotifyMountUp(Mount m) =>
            Notify("Drive connected", $"{m.RemoteName} is available at {m.DriveLetter}.", ToolTipIcon.Info);

        private void NotifyMountDown(Mount m, string letter) =>
            Notify("Drive disconnected", $"{letter} ({m.RemoteName}) is no longer connected.", ToolTipIcon.Info);

        // Slice 1 of the transfer engine — opens a modeless dialog with source
        // pre-filled from the mount. No persistence, no scheduling; the user picks
        // an op, dest remote/path, and hits Start. See [[project-transfer-engine]].
        private void OpenTransferDialog(Mount source, TransferOperation preselectedOp)
        {
            if (jobService is null || configService is null)
            {
                MessageBox.Show(this, "rclone isn't set up yet.", "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (remotes.Count == 0)
            {
                MessageBox.Show(this, "Add an account first.", "Transfer", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            NewTransferDialog(source.RemoteName, source.RemotePath ?? "", preselectedOp).Show(this);
        }

        private void AddMountForSelectedRemote()
        {
            var remote = GetSelectedRemote();
            if (remote is null) { BtnAddMount_Click(this, EventArgs.Empty); return; }
            using var dlg = new AddMountForm(remotes, existing: null, allMounts: mounts);
            dlg.PresetRemoteName(remote.Name);
            if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Result is not null)
            {
                mounts.Add(dlg.Result);
                _ = SaveSettingsAsync();
                RefreshMountList();
                SetStatus($"Added drive {dlg.Result.RemoteName} → {dlg.Result.DriveLetter}.");
            }
        }
    }
}

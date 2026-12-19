using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount
{
    // Remote lifecycle: Add / Edit / Delete / OAuth, plus the RefreshRemotesAsync
    // hook that reloads rclone.conf into the rail. Also carries the startup auto-mount
    // and the check for mounts and jobs whose remote is not there.
    public partial class MainForm
    {
        private async Task AutoMountOnStartupAsync()
        {
            if (mountService is null || winFspInfo is null) return;

            var attempted = 0;
            var ok = new List<string>();
            var failed = new List<string>();

            foreach (var m in mounts.Where(m => m.AutoMount).ToList())
            {
                if (m.UnmountedByUser) continue; // this also runs again after an rclone update
                if (!MountRemoteExists(m)) continue;
                if (mountService.IsMounted(m)) continue;
                // A hit here means the configured letter is already up under someone
                // else — leave it alone (row will show "External"); don't fall back.
                if (RcloneMountService.IsDriveMountedExternally(m.DriveLetter)) continue;

                var requestedLetter = m.DriveLetter;
                if (!ResolveDriveLetterForMount(m, out var chosen, out var wasFallback))
                {
                    failed.Add($"{m.RemoteName} → {requestedLetter} (no free drive letter)");
                    m.MountFailed = true;
                    m.FailureReason = "no free drive letter";
                    RefreshMountList();
                    continue;
                }

                attempted++;
                try
                {
                    if (wasFallback)
                    {
                        activityLog.Info($"Auto-mount: {requestedLetter} was taken — using {chosen} for {m.RemoteName}.");
                    }
                    SetStatus($"Connecting {m.RemoteName} at {m.DriveLetter}...");
                    await StartRcloneAsync(m);
                    RefreshMountList();
                    var ready = await WaitForDriveReadyAsync(m.DriveLetter, TimeSpan.FromSeconds(15));
                    if (ready)
                    {
                        ShellNotifier.DriveAdded(m.DriveLetter);
                        ok.Add($"{m.RemoteName} → {m.DriveLetter}");
                    }
                    else
                    {
                        failed.Add($"{m.RemoteName} → {m.DriveLetter} (slow to start)");
                    }
                    RefreshMountList();
                }
                catch (Exception ex)
                {
                    SetStatusError($"Could not connect {m.RemoteName} on {m.DriveLetter}.", ex);
                    failed.Add($"{m.RemoteName} → {m.DriveLetter}");
                    RefreshMountList();
                }
            }

            if (attempted == 0) return;

            if (failed.Count == 0)
            {
                Notify("Drives ready",
                    ok.Count == 1
                        ? $"{ok[0]} is ready."
                        : $"{ok.Count} drives ready: {string.Join(", ", ok)}",
                    ToolTipIcon.Info);
            }
            else
            {
                var lines = new List<string>();
                if (ok.Count > 0) lines.Add($"Ready: {string.Join(", ", ok)}");
                lines.Add($"Failed: {string.Join(", ", failed)}");
                Notify("Some drives did not connect",
                    string.Join(Environment.NewLine, lines),
                    ToolTipIcon.Warning, 5000);
            }
        }

        // Whether rclone can find the mount's remote: in the last list read, in environment variables, or in
        // the other file the mount's own --config names (the list says nothing about that one).
        private bool MountRemoteExists(Mount m, bool askAgain = true) =>
            !string.IsNullOrEmpty(m.RemoteName)
            && (!RcloneRemote.IsMissing(m.RemoteName, remotes) || UsesOtherConfig(MountFlags(m), askAgain));

        private static IEnumerable<string> MountFlags(Mount m) => RcloneMountService.SplitFlags(m.ExtraFlags ?? "");

        // What rows and the tray show. Never from an empty list: that points at the config file, not at the mount.
        private bool MountRemoteLost(Mount m) => remotes.Count > 0 && !MountRemoteExists(m, askAgain: false);

        // Why the mount cannot be started now; null when it can.
        private string? MountStartError(Mount m) =>
            mountService is null
                ? "rclone.exe was not found, so no drive can connect. Install rclone or locate it on the Settings tab."
            : MountRemoteExists(m) ? null
            : remotes.Count == 0
                ? $"Account \"{m.RemoteName}\" cannot be checked: the rclone account list is empty or could not be read. "
                    + "Check the rclone config file, then click Refresh."
                : $"Account \"{m.RemoteName}\" is not in rclone's configuration. Edit this drive and pick an account.";

        // Remote names of the mounts already reported as blocked, so each disappearance is told once.
        private HashSet<string>? reportedLostRemotes;

        // A mount whose remote is gone is kept as it is, and is blocked only while the list lacks the remote.
        private void ReportMountsWithLostRemotes()
        {
            if (remotes.Count == 0) return; // proves nothing, and must not make the next list report again
            var lost = mounts.Where(MountRemoteLost).ToList();
            foreach (var m in lost) CancelRetry(m.Id); // a sleeping remount would take whatever gets the name next
            var news = lost.Where(m => reportedLostRemotes?.Contains(m.RemoteName) != true)
                .Select(m => $"{m.DriveLetter} (\"{m.RemoteName}\")").ToList();
            reportedLostRemotes = lost.Select(m => m.RemoteName).ToHashSet(StringComparer.Ordinal);
            if (news.Count == 0) return;
            var message = $"Not in rclone's configuration, so these drives are blocked: {string.Join(", ", news)}. "
                + "Edit each drive and pick an account.";
            activityLog.Warn(message);
            Notify("Drives blocked", message, ToolTipIcon.Warning, 8000);
        }

        // Whether `remotes` holds the result of a successful last read.
        private bool remoteListRead;

        // Set once a refresh has failed, until a read succeeds. Neither flag: the first read is still pending.
        private bool remoteReadFailed;

        // `startedAfter`: how many reads had started when the failed refresh began. A good read numbered after
        // that is newer than this failure, which must not undo it.
        private void NoteRemoteReadFailed(int startedAfter)
        {
            if (remoteReadsTaken > startedAfter) return;
            remoteListRead = false;
            if (unlockingConfig) return; // another refresh is still asking for the password
            remoteReadFailed = true;
            RefreshDrives();
        }

        // False when the remotes could not be read, so callers don't take "unknown" for "none".
        private async Task<bool> RefreshRemotesAsync()
        {
            if (configService is null)
                return false;

            var startedAfter = remoteReadsStarted;
            try
            {
                SettingsService.ResolveRcloneConfigPath(); // a lookup that failed earlier is retried before mounts are judged
                var tried = RcloneConfigPassword.Current();
                try
                {
                    await ReadRemotesAsync();
                }
                catch (InvalidOperationException ex) when (RcloneConfigPassword.IsPasswordError(ex.Message))
                {
                    if (!await UnlockConfigAsync(tried))
                    {
                        NoteRemoteReadFailed(startedAfter);
                        return false;
                    }
                }
                // Encryption removed (or never on): the stored password must not outlive it. Only
                // a file read as plain counts; a locked or missing one keeps it for unattended jobs.
                var configPath = SettingsService.ResolveRcloneConfigPath(askAgain: false);
                if (!SettingsService.RcloneConfigPathUnknown && RcloneConfigPassword.ReadEncrypted(configPath) == false)
                    RcloneConfigPassword.Clear();
                RebuildRail();
                SetStatus($"Loaded {remotes.Count} account(s).");
                return true;
            }
            catch (Exception ex)
            {
                NoteRemoteReadFailed(startedAfter);
                SetStatus($"Failed to read accounts: {ex.Message}");
                return false;
            }
            finally
            {
                UpdateActionButtons();
            }
        }

        // Set while one refresh asks for the password, so overlapping refreshes (Refresh,
        // Locate rclone, startup) never stack a second dialog.
        private bool unlockingConfig;

        // Encrypted rclone.conf with no, a wrong or a stale password: forget it and ask once.
        // The typed password is stored only after rclone decrypted the config with it.
        private async Task<bool> UnlockConfigAsync(string? tried)
        {
            // Another refresh is asking, or stored a new password after this attempt started:
            // leave that password alone.
            if (unlockingConfig || configService is null || RcloneConfigPassword.Current() != tried)
                return false;
            unlockingConfig = true;
            try
            {
                RcloneConfigPassword.Clear();
                string typed;
                using (var dlg = new ConfigPasswordDialog())
                {
                    if (dlg.ShowDialog(Visible ? this : null) != DialogResult.OK)
                    {
                        SetStatus(ConfigLockedStatus);
                        return false;
                    }
                    typed = dlg.Password;
                }
                RcloneConfigPassword.Pending = typed;
                try
                {
                    await ReadRemotesAsync();
                }
                catch (InvalidOperationException ex) when (RcloneConfigPassword.IsPasswordError(ex.Message))
                {
                    SetStatus(ConfigLockedStatus);
                    return false;
                }
                RcloneConfigPassword.Save(typed);
                return true;
            }
            finally
            {
                RcloneConfigPassword.Pending = null;
                unlockingConfig = false;
            }
        }

        private const string ConfigLockedStatus = "rclone.conf is encrypted and still locked. Click Refresh to enter its password.";

        private void BtnConfigureRemotes_Click(object? sender, EventArgs e)
        {
            if (configService is null)
            {
                MessageBox.Show("Locate rclone.exe first.", "rclone missing", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            configService.LaunchTerminal("config");
            SetStatus("Interactive rclone config launched. Click Refresh after saving changes.");
        }

        private void BtnRcloneTerminal_Click(object? sender, EventArgs e)
        {
            if (configService is null) return;
            configService.LaunchTerminal();
            SetStatus("rclone terminal opened. Click Refresh after changing accounts there.");
        }

        private RcloneRemote? GetSelectedRemote()
        {
            if (selectedRemoteName is null) return null;
            return remotes.FirstOrDefault(r => string.Equals(r.Name, selectedRemoteName, StringComparison.Ordinal));
        }

        // Loads rclone's provider schema, caches the human-readable name catalog for the
        // badges, and rebuilds the OAuth-type index that drives the Reconnect button. Returns
        // null on failure (and, if showErrors is true, tells the user why).
        private async Task<IReadOnlyList<RcloneProvider>?> LoadProvidersAsync(bool showErrors)
        {
            if (configService is null) return null;
            try
            {
                var providers = await configService.ListProvidersAsync();
                ProviderVisuals.SetProviderCatalog(providers);
                RebuildOAuthProviderIndex(providers);
                return providers;
            }
            catch (Exception ex)
            {
                if (showErrors)
                {
                    MessageBox.Show($"Could not load provider list: {ex.Message}",
                        "Providers", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return null;
            }
        }

        private void RebuildOAuthProviderIndex(IReadOnlyList<RcloneProvider> providers)
        {
            oauthProviderTypes.Clear();
            foreach (var p in providers)
            {
                if (string.IsNullOrEmpty(p.Name) || p.Options is null) continue;
                if (p.Options.Any(o => string.Equals(o.Name, "token", StringComparison.OrdinalIgnoreCase)))
                    oauthProviderTypes.Add(p.Name);
            }
            UpdateActionButtons();
        }

        private bool IsOAuthType(string? type) =>
            !string.IsNullOrEmpty(type) && oauthProviderTypes.Contains(type);

        // Set while an add runs, from the click until its last wait, so a second click opens no second wizard.
        private bool addingAccount;

        private async void BtnAddRemote_Click(object? sender, EventArgs e)
        {
            if (addingAccount) return;
            addingAccount = true;
            try { await AddAccountAsync(); }
            catch (Exception ex) { HandleUnexpectedError("Add account", ex); }
            finally { addingAccount = false; }
        }

        // Set by tests: the real wizard is modal.
        private Func<ConnectWizardForm, DialogResult>? showWizard = null;

        // The connect wizard, then what it ended with. From the Folder step for an account the full form just made.
        private async Task AddAccountAsync(WizardStep startStep = WizardStep.Kind, string? existingAccount = null)
        {
            if (configService is null)
            {
                MessageBox.Show("Locate rclone.exe first.", "rclone missing", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var config = configService;
            var runner = jobService;
            WizardOutcome outcome;
            bool ftp;
            string? leftBehind;
            JobSpec? run;
            TransferJob? saved;
            Mount? mount;
            using (var wizard = new ConnectWizardForm(
                new RcloneConnectBackend(config, ChangeRemoteAsync),
                remotes.Select(r => r.Name),
                (name, path, ct) => config.ListFoldersAsync(name, path, Array.Empty<string>(), ct, remotes.Select(r => r.Type)),
                (spec, ct) => PreviewUploadAsync(runner, spec, ct),
                FreeDriveLetters(),
                startStep, existingAccount, rcloneInfo?.Version))
            {
                (showWizard ?? (w => w.ShowDialog(this)))(wizard);
                (outcome, ftp, leftBehind) = (wizard.Outcome, wizard.FtpChosen, wizard.CreatedAccount);
                (run, saved, mount) = (wizard.ResultJob, wizard.ResultSavedJob, wizard.ResultMount);
            }

            // Every close but Finished takes the account back. Said before any wait: when the app is exiting,
            // nothing after one may run.
            if (leftBehind is not null)
                SetStatusError($"Could not confirm that the account \"{leftBehind}\" was removed. If the Accounts page still shows it, remove it there.");
            await RefreshRemotesAsync(); // every outcome: an account was made, kept or taken back
            switch (outcome)
            {
                case WizardOutcome.UseFullForm:
                    await AddAccountWithFullFormAsync(ftp ? "ftp" : null);
                    break;
                case WizardOutcome.UseOtherProvider:
                    if (await AddAccountWithFullFormAsync() is { } made)
                        await AddAccountAsync(WizardStep.Folder, made);
                    break;
                case WizardOutcome.Finished when mount is not null:
                    mounts.Add(mount);
                    RefreshMountList();
                    await SaveSettingsAsync();
                    SetStatus($"Added drive {mount.RemoteName} → {mount.DriveLetter}.");
                    if (mountService is not null) await MountAsync(mount); // the button said "Connect drive"
                    break;
                case WizardOutcome.Finished when run is not null && saved is not null:
                    UpsertJob(saved);
                    jobQueue?.Enqueue(run, saved.Name, saved.Id);
                    break;
            }
        }

        // The wizard's dry run. Counts come only from a run that went to its end: a cancel throws, and so does
        // a failure, with rclone's reason. A stopped run can still exit 0 with only some of the files counted.
        internal static async Task<WizardPreviewResult> PreviewUploadAsync(RcloneJobService? runner, JobSpec spec, CancellationToken ct)
        {
            if (!spec.DryRun) throw new ArgumentException("A preview is a dry run.", nameof(spec));
            if (runner is null) throw new InvalidOperationException("Locate rclone.exe first.");
            var result = await runner.RunAsync(spec, new Progress<JobProgress>(), ct);
            ct.ThrowIfCancellationRequested();
            if (result.ExitCode != 0)
            {
                var lines = result.StderrTail.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => Regex.Replace(l, @"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d\s+", "")).ToArray(); // rclone's time stamp
                // Only a line that reads as an error: the last lines are often the stats ("Transferred: …").
                var why = lines.LastOrDefault(l => l.StartsWith("ERROR", StringComparison.Ordinal)
                    || l.StartsWith("CRITICAL", StringComparison.Ordinal) || l.StartsWith("Failed to", StringComparison.Ordinal));
                throw new InvalidOperationException(why ?? $"rclone stopped with exit code {result.ExitCode}.");
            }
            return WizardPreview.FromDryRun(result.DryRunActions);
        }

        // The letters a new drive can take ("X:"), by the add-drive form's rule: none Windows or another drive has.
        private IEnumerable<string> FreeDriveLetters()
        {
            var used = BuildUsedDriveLetters(excludeMountId: null);
            for (var c = 'D'; c <= 'Z'; c++)
                if (!used.Contains(c)) yield return c + ":";
        }

        // The provider picker and the account form. Returns the account it made and can use, or null. One still
        // waiting for its browser sign-in gives null: its folders cannot be listed yet.
        // `providerName`: open that provider's form without the picker.
        private async Task<string?> AddAccountWithFullFormAsync(string? providerName = null)
        {
            SetStatus("Loading providers...");
            var providers = await LoadProvidersAsync(showErrors: false);
            if (providers is null)
            {
                MessageBox.Show("Could not load provider list. Falling back to CLI.",
                    "Providers", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                configService?.LaunchTerminal("config");
                return null;
            }
            SetStatus($"Loaded {providers.Count} providers.");

            var provider = providers.FirstOrDefault(p => p.Name == providerName);
            Dictionary<string, string>? preset = null;
            if (provider is null)
            {
                using var picker = new ChooseProviderForm(providers);
                if (picker.ShowDialog(this) != DialogResult.OK || picker.Selected is null)
                    return null;
                (provider, preset) = (picker.Selected, picker.SelectedPresetParameters);
            }

            var takenNames = remotes.Select(r => r.Name);
            using var editor = new EditRemoteForm(provider, existing: preset, existingName: null, takenNames);
            if (editor.ShowDialog(this) != DialogResult.OK)
                return null;

            try
            {
                SetStatus($"Creating account {editor.RemoteName} ({provider.Name})...");
                var values = BundledGoogleKey.Apply(provider.Name, editor.ResultValues, BundledGoogleKey.Current);
                await CreateRemoteAsync(editor.RemoteName, provider.Name, values);
                await RefreshRemotesAsync();
                SetStatus($"Created account {editor.RemoteName}.");
                if (editor.RequiresOAuth && !await RunOAuthAsync(provider.Name, editor.RemoteName, values))
                    return null;
                return editor.RemoteName;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Create failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatusError("Create failed.", ex);
                return null;
            }
        }

        private async void BtnEditRemote_Click(object? sender, EventArgs e)
        {
            if (configService is null) return;
            var selected = GetSelectedRemote();
            if (selected is null) return;

            var providers = await LoadProvidersAsync(showErrors: true);
            if (providers is null) return;

            var provider = providers.FirstOrDefault(p => string.Equals(p.Name, selected.Type, StringComparison.Ordinal));
            if (provider is null)
            {
                MessageBox.Show($"Provider type '{selected.Type}' is not known to this rclone build.",
                    "Unknown provider", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var others = remotes.Where(r => !string.Equals(r.Name, selected.Name, StringComparison.Ordinal)).Select(r => r.Name);
            // Encrypted rclone.conf can't be renamed from here (RenameRemoteAsync refuses it too),
            // so the name is locked up front and no other edit is lost to that refusal.
            using var editor = new EditRemoteForm(provider, selected.Parameters, selected.Name, others,
                lockName: RcloneConfigPassword.IsEncrypted(SettingsService.ResolveRcloneConfigPath()),
                dependents: RcloneConfigService.DependentsOf(remotes, selected.Name));
            if (editor.ShowDialog(this) != DialogResult.OK)
                return;

            var oldName = selected.Name;
            var newName = editor.RemoteName;
            var renamed = !string.Equals(oldName, newName, StringComparison.Ordinal);

            List<Mount> mountsToRemount = new();
            if (renamed)
            {
                var affected = MountsOfAppRemote(mounts, oldName);
                var running = affected.Where(m => mountService is not null && mountService.IsMounted(m)).ToList();
                if (running.Count > 0)
                {
                    var drives = string.Join(", ", running.Select(m => m.DriveLetter));
                    var choice = MessageBox.Show(
                        $"{running.Count} drive(s) using '{oldName}' are connected ({drives}).\n\n" +
                        "They must be disconnected to rename. Disconnect them and connect them again after the rename?",
                        "Rename affects connected drives", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (choice == DialogResult.Cancel) return;
                    if (choice == DialogResult.No)
                    {
                        // User declined the cascade — abort rather than leaving a stale mount.
                        SetStatus("Rename cancelled.");
                        return;
                    }
                    // The remount uses the new name, so files queued under the old one never upload.
                    if (!await UploadsGuardAsync(running, "Rename", interactive: true, resumes: false))
                    {
                        SetStatus("Rename cancelled.");
                        return;
                    }
                    mountsToRemount = running;
                }
            }

            try
            {
                var pruneNote = await RenameAndUpdateRemoteAsync(oldName, newName, mountsToRemount,
                    editor.ResultValues, editor.KeysToPrune);

                SetStatus(renamed
                    ? RenameStatus(newName, mountsToRemount.Count,
                        mountsToRemount.Count(m => mountService?.IsMounted(m) == true))
                    : $"Updated account {newName}.");
                if (pruneNote is not null)
                    activityLog.Warn(pruneNote);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Update failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatusError("Update failed.", ex);
            }
        }

        internal static string RenameStatus(string newName, int unmounted, int back) =>
            unmounted == 0 ? $"Renamed to {newName} and updated."
            : back == unmounted ? $"Renamed to {newName}, {back} drive(s) reconnected."
            : $"Renamed to {newName}, {back} of {unmounted} drive(s) reconnected. See the activity log.";

        // Saves an edit, renaming first when the name changed, with the running mounts down around a
        // rename. Whatever fails, they come back up, under the name rclone.conf then holds.
        // Returns the note about settings that could not be removed.
        private async Task<string?> RenameAndUpdateRemoteAsync(string oldName, string newName, IReadOnlyList<Mount> mountsToRemount,
            IReadOnlyDictionary<string, string> values, IReadOnlySet<string> keysToPrune)
        {
            var service = configService!;
            try
            {
                if (!string.Equals(oldName, newName, StringComparison.Ordinal))
                {
                    foreach (var m in mountsToRemount)
                    {
                        SetStatus($"Disconnecting {m.DriveLetter} before rename...");
                        try { if (mountService is not null) await StopMountAsync(m); } catch { }
                    }

                    SetStatus($"Renaming {oldName} → {newName}...");
                    await ChangeRemoteAsync(async () =>
                    {
                        await service.RenameRemoteAsync(oldName, newName);
                        await ApplyRemoteRenameAsync(oldName, newName);
                    });
                }

                SetStatus($"Updating account {newName}...");
                string? pruneNote = null;
                await ChangeRemoteAsync(async () =>
                {
                    await service.UpdateRemoteAsync(newName, values, obscurePasswords: true);
                    if (keysToPrune.Count > 0)
                        pruneNote = await service.PruneRemoteAsync(newName, keysToPrune, rcloneInfo?.Version);
                });
                await RefreshRemotesAsync();
                return pruneNote;
            }
            finally
            {
                foreach (var m in mountsToRemount)
                {
                    if (mountService is null || m.UnmountedByUser) continue;
                    SetStatus($"Reconnecting {m.DriveLetter}...");
                    try
                    {
                        if (!await StartMountAsync(m))
                            activityLog.Error($"Remount of {m.DriveLetter} failed: no free drive letter.");
                        else if (await WaitForDriveReadyAsync(m.DriveLetter, TimeSpan.FromSeconds(15)))
                            ShellNotifier.DriveAdded(m.DriveLetter);
                    }
                    catch (Exception ex) { activityLog.Error($"Remount of {m.DriveLetter} failed: {ex.Message}"); }
                }
                RefreshMountList();
            }
        }

        // Moves everything that names a remote to its new name: mounts, saved jobs, queued runs and
        // open transfer windows. Whatever kept the old name would fail, or reach a later remote reusing it.
        private async Task ApplyRemoteRenameAsync(string oldName, string newName)
        {
            // Jobs, runs and windows whose --config names another file keep their names: nothing changed there.
            var changed = RepointJobs(oldName, newName, job => !UsesOtherConfig(FlagsOf(job))).Count > 0;
            foreach (var m in MountsOfAppRemote(mounts, oldName))
            {
                m.RemoteName = newName;
                changed = true;
            }
            // A window opened before the next refresh must already see the new name.
            remotes = RcloneRemote.Renamed(remotes, oldName, newName);
            jobQueue?.RenameRemote(oldName, newName, spec => !UsesOtherConfig(spec.ExtraArgs));
            foreach (var dialog in OwnedForms.OfType<TransferDialog>().Where(d => !UsesOtherConfig(d.ExtraFlags)))
                dialog.RenameRemote(oldName, newName);
            RefreshJobsList();
            if (changed)
                await SaveSettingsAsync();
        }

        // The mounts an in-app rename or delete of `name` concerns. One whose --config names another file
        // does not: nothing changes there.
        private static List<Mount> MountsOfAppRemote(IEnumerable<Mount> mounts, string name) =>
            mounts.Where(m => m.RemoteName == name && !UsesOtherConfig(MountFlags(m))).ToList();

        // Renames a remote in the saved jobs (those `which` accepts); returns the jobs that used it.
        private List<TransferJob> RepointJobs(string oldName, string newName, Func<TransferJob, bool>? which = null)
        {
            var users = jobs.Where(j => (j.SourceRemote == oldName || j.DestRemote == oldName) && which?.Invoke(j) != false).ToList();
            foreach (var job in users)
            {
                if (job.SourceRemote == oldName) job.SourceRemote = newName;
                if (job.DestRemote == oldName) job.DestRemote = newName;
            }
            return users;
        }

        // After a delete, nothing that named the remote may reach a later one of the same name: jobs,
        // queued runs and open windows keep a "deleted" mark until the user picks a remote again.
        private Task ApplyRemoteDeletedAsync(string name) => ApplyRemoteGoneAsync(name, spareOtherConfig: false);

        // spareOtherConfig: the name left the app's configuration by other hands, which says nothing about jobs,
        // runs and windows whose --config names another file. An in-app delete takes them all.
        private async Task ApplyRemoteGoneAsync(string name, bool spareOtherConfig)
        {
            bool Affects(IEnumerable<string> flags) => !(spareOtherConfig && UsesOtherConfig(flags));
            var mark = RcloneRemote.MarkDeleted(name);
            var users = RepointJobs(name, mark, job => Affects(FlagsOf(job)));
            foreach (var job in users)
            {
                job.InFlight = false; // never offered for resume; the schedule text stays
                job.InFlightStartedUtc = null;
            }
            // A running rclone has read the config already: a sync would go on deleting.
            jobQueue?.CancelRuns(TransfersUsing(name).Where(run => Affects(run.Spec.ExtraArgs)));
            jobQueue?.RenameRemote(name, mark, spec => Affects(spec.ExtraArgs));
            foreach (var dialog in OwnedForms.OfType<TransferDialog>().Where(d => Affects(d.ExtraFlags)))
                dialog.ForgetRemote(name);
            remotes = remotes.Where(r => r.Name != name).ToArray();
            RefreshJobsList();
            if (users.Count > 0)
                await SaveSettingsAsync();
        }

        // While the app itself changes a remote, a list read may not match the jobs yet.
        private int remoteWritesActive;
        // Reads are numbered as they start. Those up to `remoteReadsSettled` may no longer be taken.
        private int remoteReadsStarted, remoteReadsSettled;

        // The number of the newest read whose list was taken.
        private int remoteReadsTaken;

        private async Task ChangeRemoteAsync(Func<Task> change)
        {
            remoteWritesActive++;
            try { await change(); }
            finally
            {
                remoteWritesActive--;
                remoteReadsSettled = remoteReadsStarted;
            }
        }

        // Guarded like rename and delete: a list being read may not have the new remote yet.
        private Task CreateRemoteAsync(string name, string type, IReadOnlyDictionary<string, string> values) =>
            ChangeRemoteAsync(() => configService!.CreateRemoteAsync(name, type, values, obscurePasswords: true));

        // Every list the app takes in comes from here. One that ends after a later read was taken, or across an
        // in-app change or a switch of rclone, is read again. A list that passes replaces `remotes` and marks
        // jobs before anything else can run, so an older one can do neither.
        private async Task<IReadOnlyList<RcloneRemote>> ReadRemotesAsync(Action<IReadOnlyList<RcloneRemote>>? beforeTaking = null)
        {
            while (true)
            {
                var service = configService ?? throw new InvalidOperationException("rclone.exe was not found.");
                var deadline = DateTime.UtcNow + service.ListTimeout;
                while (remoteWritesActive > 0)
                {
                    if (DateTime.UtcNow > deadline)
                        throw new TimeoutException("An account change in the app has not finished.");
                    await Task.Delay(100);
                }
                var number = ++remoteReadsStarted;
                var read = await service.ListRemotesAsync();
                if (service != configService || remoteWritesActive > 0 || number <= remoteReadsSettled) continue;
                remoteReadsSettled = remoteReadsTaken = number;
                beforeTaking?.Invoke(read);
                remotes = read;
                remoteListRead = true;
                var wasFailed = remoteReadFailed;
                remoteReadFailed = false;
                if (wasFailed) RefreshDrives(); // the page may still say "Could not read", whatever the names are
                ReportMountsWithLostRemotes();
                await MarkMissingRemotesAsync(read);
                return read;
            }
        }

        // True when --config points rclone at a file other than the one the app reads, so the app's list says
        // nothing about it. --password-command alone opens that same file.
        internal static bool UsesOtherConfig(IEnumerable<string> flags, bool askAgain = true)
        {
            if (RcloneRemote.ConfigFlag(flags) is not { } file) return false;
            try
            {
                return !string.Equals(Path.GetFullPath(file), Path.GetFullPath(SettingsService.ResolveRcloneConfigPath(askAgain)),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return true; // no usable path, e.g. "--config="
            }
        }

        // Where permanent delete is concerned the app's list says nothing about a run with another --config, or
        // with any --config while rclone has not said where its own is. Asked on each keystroke in the
        // transfer window, so it never starts rclone: the unknown path is judged first, and ends it there.
        // A run asks for the path before it gets here (Refusal).
        internal static bool UsesUncheckableConfig(IReadOnlyCollection<string> flags) =>
            (RcloneRemote.ConfigFlag(flags) is not null && SettingsService.RcloneConfigPathUnknown)
                || UsesOtherConfig(flags, askAgain: false);

        private static IEnumerable<string> FlagsOf(TransferJob job) => RcloneMountService.SplitFlags(job.ExtraFlags ?? "");

        // For remotes renamed or deleted outside the app: jobs naming one that `read` no longer has are
        // marked as an in-app delete marks them. Jobs whose --config names another file never are.
        private async Task MarkMissingRemotesAsync(IReadOnlyList<RcloneRemote> read)
        {
            // No remotes at all is more likely a missing or wrong config file: runs are refused, jobs kept.
            if (read.Count == 0) return;
            var judged = jobs.Where(j => !UsesOtherConfig(FlagsOf(j))).ToList();
            var gone = judged.SelectMany(j => new[] { j.SourceRemote, j.DestRemote })
                .Where(name => RcloneRemote.IsMissing(name, read)).Distinct(StringComparer.Ordinal).ToList();
            if (gone.Count == 0) return;

            var stopped = judged.Select(j => (j.Name, Lost: gone.Where(g => g == j.SourceRemote || g == j.DestRemote).ToList()))
                .Where(j => j.Lost.Count > 0)
                .Select(j => $"{(string.IsNullOrWhiteSpace(j.Name) ? "(unnamed)" : j.Name)} ({string.Join(", ", j.Lost.Select(g => $"\"{g}\""))})");
            var message = $"No longer in rclone's configuration, so these saved jobs are stopped: {string.Join(", ", stopped)}. "
                + "Edit each job and pick an account.";
            // Every job is marked before the first await, so an overlapping check finds nothing to report.
            var marking = gone.Select(name => ApplyRemoteGoneAsync(name, spareOtherConfig: true)).ToList();
            activityLog.Warn(message);
            Notify("Saved jobs stopped", message, ToolTipIcon.Warning, 8000);
            await Task.WhenAll(marking);
        }

        // Why `read` does not allow this run: a remote it names, or one behind a wrapper it names, is not there.
        private static (string Reason, bool ViaWrapper)? Refusal(JobSpec spec, IReadOnlyList<RcloneRemote> read)
        {
            if (UsesOtherConfig(spec.ExtraArgs)) return null;
            var sides = new[] { spec.SourceRemote, spec.DestRemote };
            if (sides.FirstOrDefault(name => RcloneRemote.IsMissing(name, read)) is { } missing)
                return ($"Not run: account \"{missing}\" is not in rclone's configuration.", false);
            foreach (var side in sides)
                if (RcloneConfigService.MissingBehind(side, read, spec.ExtraArgs) is { } behind)
                    return ($"Not run: account \"{side}\" uses \"{behind}\", which is not in rclone's configuration.", true);
            return null;
        }

        // Sets the run's permanent delete flags from the list just read. Always replaces them: a retried run
        // still holds the last ones, and its remotes may have changed since.
        private void ApplyHardDelete(JobRun run, IReadOnlyList<RcloneRemote> read)
        {
            var spec = run.Spec;
            if (!spec.HardDelete)
            {
                run.Spec = spec with { HardDeleteArgs = Array.Empty<string>() };
                return;
            }
            var sides = HardDeletePolicy.Sides(spec.Operation, spec.SourceRemote, spec.DestRemote, read, spec.ExtraArgs,
                UsesUncheckableConfig(spec.ExtraArgs));
            // Only flags the user was warned about: the list may have changed since the question.
            var args = HardDeletePolicy.Args(sides).Where(a => spec.HardDeleteAsked?.Contains(a) != false).ToList();
            run.Spec = spec with { HardDeleteArgs = args };
            // Per service, not per side: one part of a union can get a flag while another cannot.
            // A flag covers its type on the whole run, and a part of unknown type may be of that type.
            var missed = sides.Where(s => s.Support is DeleteSupport.None or DeleteSupport.Unknown
                    || (s.Support == DeleteSupport.Option && !HardDeletePolicy.Args(new[] { s }).All(args.Contains)))
                .Select(s => (Name: $"{s.Remote} ({s.Type ?? "type could not be determined"})",
                    MayDelete: s.Type is null && args.Count > 0))
                .Distinct().ToList();
            if (missed.Count == 0) return;
            var fates = missed.GroupBy(m => m.MayDelete, m => m.Name).Select(g =>
                (Names: string.Join(", ", g), Fate: g.Key ? "may still be deleted for good" : "are deleted the normal way")).ToList();
            var files = fates.Count > 1 ? string.Join("; ", fates.Select(f => $"files on {f.Names} {f.Fate}"))
                : $"files on {(missed.Count == 1 ? "that service" : "those services")} {fates[0].Fate}";
            activityLog.Warn($"'{run.DisplayName}': permanent delete not applied to "
                + $"{string.Join(", ", missed.Select(m => m.Name))}; {files}.");
        }

        // Called by the queue just before rclone starts, so a change made since the last Refresh is caught.
        // Throwing fails the run. Nothing is asked: an encrypted config needs its stored password.
        private async Task CheckRunRemotesAsync(JobRun run)
        {
            if (Refusal(run.Spec, Array.Empty<RcloneRemote>()) is null) // nothing to look up
            {
                ApplyHardDelete(run, Array.Empty<RcloneRemote>());
                return;
            }

            (string Reason, bool ViaWrapper)? refusal = null;
            var namesChanged = false;
            IReadOnlyList<RcloneRemote> read;
            try
            {
                read = await ReadRemotesAsync(list =>
                {
                    refusal = Refusal(run.Spec, list); // before marking, which renames this run's remote and cancels it
                    namesChanged = !list.Select(r => r.Name).SequenceEqual(remotes.Select(r => r.Name));
                });
            }
            catch (Exception ex)
            {
                // Its own password command or --config may open what the app cannot: rclone decides.
                if (RcloneRemote.BringsConfigAccess(run.Spec.ExtraArgs))
                {
                    ApplyHardDelete(run, Array.Empty<RcloneRemote>());
                    return;
                }
                throw new InvalidOperationException("Not run: the accounts could not be checked. "
                    + (RcloneConfigPassword.IsPasswordError(ex.Message) ? RcloneConfigPassword.RefreshHint : ex.Message), ex);
            }
            if (namesChanged) RebuildRail();

            if (refusal is not { } no)
            {
                ApplyHardDelete(run, read);
                return;
            }
            var reason = read.Count == 0
                ? "Not run: rclone's configuration has no accounts. Check that rclone uses the right config file."
                : no.Reason;
            // Marking another job also cancels runs that wrap its remote, and a cancelled run shows no reason.
            if (no.ViaWrapper && run.Cts?.IsCancellationRequested == true)
                activityLog.Warn($"'{run.DisplayName}': {reason}");
            throw new InvalidOperationException(reason);
        }

        // Queued and running transfers that reach `name`, directly or through a wrapper remote.
        private IReadOnlyList<JobRun> TransfersUsing(string name) =>
            jobQueue?.ActiveRunsUsing(RcloneConfigService.WithDependents(remotes, name)) ?? Array.Empty<JobRun>();

        private const int NamedJobsCap = 10; // keeps the confirmation box on screen

        internal static string DeleteRemoteMessage(string name, IReadOnlyList<Mount> mounts, IReadOnlyList<TransferJob> jobs,
            int activeTransfers = 0)
        {
            var inUse = MountsOfAppRemote(mounts, name).Count > 0;
            var extra = inUse ? "\n\nWarning: drives use this account and will stop working." : "";
            var users = jobs.Where(j => j.SourceRemote == name || j.DestRemote == name)
                .Select(j => "  • " + (string.IsNullOrWhiteSpace(j.Name) ? "(unnamed)" : j.Name)).ToList();
            if (users.Count > 0)
            {
                extra += "\n\nThese saved jobs use it. They will not run until you edit each one and pick an account:\n"
                    + string.Join("\n", users.Take(NamedJobsCap));
                if (users.Count > NamedJobsCap) extra += $"\n  and {users.Count - NamedJobsCap} more";
            }
            if (activeTransfers > 0)
                extra += $"\n\n{activeTransfers} running or queued transfer(s) using it will be cancelled.";
            return $"Remove account '{name}' from rclone.conf?{extra}";
        }

        private async void BtnDeleteRemote_Click(object? sender, EventArgs e)
        {
            if (configService is null) return;
            var selected = GetSelectedRemote();
            if (selected is null) return;

            if (ConfirmDialog.Show(this, "Remove account",
                    DeleteRemoteMessage(selected.Name, mounts, jobs, TransfersUsing(selected.Name).Count),
                    confirmText: "Remove") != DialogResult.Yes)
                return;
            if (!await UploadsGuardAsync(MountsOfAppRemote(mounts, selected.Name), "Remove", interactive: true, resumes: false))
                return;

            try
            {
                await DeleteRemoteAndItsMountsAsync(selected.Name);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Delete failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async Task DeleteRemoteAndItsMountsAsync(string name)
        {
            var affected = new List<Mount>();
            try
            {
                await ChangeRemoteAsync(async () =>
                {
                    await configService!.DeleteRemoteAsync(name);
                    // Drop the mounts that pointed at this remote: the user deleted it on purpose. Inside the
                    // change, so no list read can report them as blocked.
                    affected = MountsOfAppRemote(mounts, name);
                    foreach (var m in affected)
                    {
                        CancelRetry(m.Id);
                        mounts.Remove(m);
                    }
                    if (affected.Count > 0) RefreshMountList(); // no removed row stays clickable during the unmounts
                    await ApplyRemoteDeletedAsync(name); // before any wait: the name may be created again at any time
                });
            }
            finally
            {
                // Also after a failed step: the mounts have left the list, so save that and take their drives down.
                if (affected.Count > 0) await SaveSettingsAsync();

                // Outside the change: a hung unmount must not hold up the list reads that job checks need.
                foreach (var m in affected)
                {
                    if (mountService is null || !mountService.IsMounted(m)) continue;
                    try { await mountService.UnmountAsync(m); }
                    catch (Exception ex) { activityLog.Error($"Unmount of {m.DriveLetter} after remote delete failed: {ex.Message}"); }
                }
            }

            await RefreshRemotesAsync();
            SetStatus(affected.Count > 0
                ? $"Removed account {name} and {affected.Count} drive(s)."
                : $"Removed account {name}.");
        }

        // Fields the OAuth flow issues, not consumes — stripped from the clone so the
        // new remote gets its own fresh token instead of inheriting the source's.
        private static readonly HashSet<string> OAuthTokenKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "token", "refresh_token", "expiry", "access_token", "token_type"
        };

        private async void BtnDuplicateRemote_Click(object? sender, EventArgs e)
        {
            if (configService is null) return;
            var selected = GetSelectedRemote();
            if (selected is null) return;

            var providers = await LoadProvidersAsync(showErrors: true);
            if (providers is null) return;

            var provider = providers.FirstOrDefault(p => string.Equals(p.Name, selected.Type, StringComparison.Ordinal));
            if (provider is null)
            {
                MessageBox.Show($"Provider type '{selected.Type}' is not known to this rclone build — can't duplicate.",
                    "Unknown provider", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // Clone parameters minus any OAuth-issued fields. Users typically duplicate
            // to try a variant (different scope/region/client_id) where the source token
            // would be wrong anyway, so we make them re-auth instead of silently reusing.
            var seed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in selected.Parameters)
            {
                if (OAuthTokenKeys.Contains(kv.Key)) continue;
                seed[kv.Key] = kv.Value;
            }

            // Pre-fill the new name with a "Copy" suffix that dodges any existing name
            // — user can rename freely; EditRemoteForm still enforces uniqueness itself.
            var taken = remotes.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
            var suggested = SuggestDuplicateName(selected.Name, taken);

            using var editor = new EditRemoteForm(provider, seed, existingName: null, taken);
            editor.Text = $"Duplicate — {selected.Name}";
            editor.PresetRemoteName(suggested);

            if (editor.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                SetStatus($"Creating account {editor.RemoteName} ({provider.Name})...");
                await CreateRemoteAsync(editor.RemoteName, provider.Name, editor.ResultValues);
                await RefreshRemotesAsync();
                SetStatus($"Duplicated {selected.Name} → {editor.RemoteName}.");
                if (editor.RequiresOAuth)
                    await RunOAuthAsync(provider.Name, editor.RemoteName, editor.ResultValues);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Duplicate failed: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatusError("Duplicate failed.", ex);
            }
        }

        private static string SuggestDuplicateName(string source, HashSet<string> taken)
        {
            var basePart = source + " copy";
            if (!taken.Contains(basePart)) return basePart;
            for (var i = 2; i < 1000; i++)
            {
                var candidate = $"{source} copy {i}";
                if (!taken.Contains(candidate)) return candidate;
            }
            return source + " copy " + Guid.NewGuid().ToString("N")[..6];
        }

        private async void BtnTestRemote_Click(object? sender, EventArgs e)
        {
            if (configService is null) return;
            var selected = GetSelectedRemote();
            if (selected is null) return;

            detailTestRemoteBtn.Enabled = false;
            var origText = detailTestRemoteBtn.Text;
            detailTestRemoteBtn.Text = "…";
            SetStatus($"Testing {selected.Name}...");
            try
            {
                var result = await configService.TestConnectionAsync(selected.Name, TimeSpan.FromSeconds(20));
                ShowTestResult(selected.Name, result);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Test failed to start: {ex.Message}", "Test connection", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                detailTestRemoteBtn.Text = origText;
                detailTestRemoteBtn.Enabled = true;
            }
        }

        private void ShowTestResult(string remoteName, RcloneConfigService.TestConnectionResult r)
        {
            var elapsed = r.Elapsed.TotalSeconds >= 1
                ? $"{r.Elapsed.TotalSeconds:0.0} s"
                : $"{r.Elapsed.TotalMilliseconds:0} ms";

            if (r.Success)
            {
                var line = $"Connected in {elapsed} (via rclone {r.Method}).";
                if (r.TotalBytes is long total && total > 0)
                {
                    var free = r.FreeBytes ?? 0;
                    var used = r.UsedBytes ?? Math.Max(0, total - free);
                    line += Environment.NewLine + Environment.NewLine +
                            $"Used {FormatBytes(used)} of {FormatBytes(total)}  ({FormatBytes(free)} free).";
                }
                else if (r.FreeBytes is long freeOnly && freeOnly > 0)
                {
                    line += Environment.NewLine + Environment.NewLine + $"Free: {FormatBytes(freeOnly)}.";
                }
                MessageBox.Show(this, line, $"Test connection — {remoteName}", MessageBoxButtons.OK, MessageBoxIcon.Information);
                SetStatus($"Test OK — {remoteName} responded in {elapsed}.");
            }
            else
            {
                var msg = r.ErrorMessage ?? "Unknown error.";
                MessageBox.Show(this,
                    $"Could not reach {remoteName} (via rclone {r.Method}, {elapsed}):{Environment.NewLine}{Environment.NewLine}{msg}",
                    $"Test connection — {remoteName}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                SetStatus($"Test failed for {remoteName} — {msg}");
            }
        }

        private async void BtnReconnectRemote_Click(object? sender, EventArgs e)
        {
            if (configService is null) return;
            var selected = GetSelectedRemote();
            if (selected is null) return;
            if (!IsOAuthType(selected.Type))
            {
                MessageBox.Show($"Provider '{selected.Type}' does not use OAuth — nothing to reconnect.",
                    "Reconnect", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var running = mounts.Any(m => string.Equals(m.RemoteName, selected.Name, StringComparison.Ordinal)
                                       && mountService is not null && mountService.IsMounted(m));

            // Pass the remote's stored params so OAuth-shaping options (drive_scope,
            // onedrive region, custom client_id/secret, …) survive into the new token.
            await RunOAuthAsync(selected.Type, selected.Name, selected.Parameters, promptFirst: false, hadRunningMount: running);
        }

        // promptFirst=true is the post-create flow (a "you just added an OAuth remote —
        // sign in now?" confirmation). Explicit Reconnect clicks skip that redundant
        // question. hadRunningMount seeds the success-message nudge to unmount + remount
        // so the new token is actually picked up.
        // True once the token is saved: the account is signed in.
        private async Task<bool> RunOAuthAsync(string providerType, string remoteName, IReadOnlyDictionary<string, string>? authConfig, bool promptFirst = true, bool hadRunningMount = false)
        {
            if (configService is null) return false;

            if (promptFirst)
            {
                var choice = MessageBox.Show(
                    $"'{remoteName}' uses OAuth. Open your browser to complete sign-in now?",
                    "OAuth required", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (choice != DialogResult.Yes)
                {
                    SetStatus($"Sign-in for {remoteName} skipped. Its drives will not connect until you sign in.");
                    return false;
                }
            }

            using var dlg = new OAuthProgressForm(configService, providerType, authConfig);
            var result = dlg.ShowDialog(this);

            if (result == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.Token))
            {
                try
                {
                    SetStatus($"Saving OAuth token for {remoteName}...");
                    var tokenValues = new Dictionary<string, string>(StringComparer.Ordinal) { ["token"] = dlg.Token };
                    await ChangeRemoteAsync(() => configService.UpdateRemoteAsync(remoteName, tokenValues, obscurePasswords: false));
                    await RefreshRemotesAsync();
                    SetStatus($"Authorized {remoteName}.");

                    if (hadRunningMount)
                    {
                        Notify("Reconnected",
                            $"{remoteName} re-authorized. Disconnect and connect any drive that uses it to pick up the new token.",
                            ToolTipIcon.Info, 6000);
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Saving OAuth token failed: {ex.Message}", "OAuth", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    SetStatus("OAuth token save failed.");
                }
            }
            else if (result == DialogResult.Abort)
            {
                MessageBox.Show($"OAuth failed: {dlg.ErrorMessage}\n\nYou can re-run authorization by clicking Reconnect again, or use the CLI fallback.",
                    "OAuth", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetStatusError($"OAuth failed for {remoteName} ({providerType}): {DiagnosticBundle.Reason(dlg.ErrorMessage)}");
            }
            else
            {
                SetStatus($"OAuth for {remoteName} cancelled.");
            }
            return false;
        }
    }
}

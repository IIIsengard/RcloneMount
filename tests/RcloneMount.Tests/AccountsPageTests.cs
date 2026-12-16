using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))] // paints with the process-wide theme
public class AccountsPageTests
{
    // A letter Windows already has reads as "connected elsewhere", so the drives use free ones, A–Z order.
    private static readonly string[] Letters = "KLMNOPQRSTUVWXYZ"
        .Where(c => !DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == c))
        .Take(3).Select(c => c + ":").ToArray();

    private static DriveState State(MountRowStatus status, bool failed = false, bool lost = false) =>
        DriveListModel.Describe(new Mount { MountFailed = failed }, status, lost, 0, 0);

    private static DriveState On => State(MountRowStatus.Mounted);
    private static DriveState Off => State(MountRowStatus.Stopped);
    private static DriveState Silent => State(MountRowStatus.Detached);
    private static DriveState Failed => State(MountRowStatus.Stopped, failed: true);

    [Fact]
    public void AccountStatus_SaysTheStateInWords()
    {
        static (string, DriveTone) Of(DriveState[] drives, int jobs = 0, string type = "drive", bool notInConfig = false)
        {
            var s = AccountListModel.Status(drives, jobs, type, notInConfig);
            return (s.Text, s.Tone);
        }

        Assert.Equal(("3 drives · 1 not responding", DriveTone.Warn), Of(new[] { On, Silent, Off }));
        Assert.Equal(("1 drive connected", DriveTone.Good), Of(new[] { On }));
        Assert.Equal(("2 drives connected", DriveTone.Good), Of(new[] { On, On }));
        Assert.Equal(("2 drives · 1 connected", DriveTone.Good), Of(new[] { On, Off }));
        Assert.Equal(("1 drive · couldn't connect", DriveTone.Critical), Of(new[] { Failed }));
        // The worst one wins.
        Assert.Equal(("3 drives · 1 couldn't connect", DriveTone.Critical), Of(new[] { Silent, Failed, On }));
        Assert.Equal(("1 drive · off", DriveTone.Idle), Of(new[] { Off }));
        Assert.Equal(("1 drive · off · encrypted", DriveTone.Idle), Of(new[] { Off }, type: "crypt"));
        Assert.Equal(("No drives", DriveTone.Idle), Of(Array.Empty<DriveState>()));
        Assert.Equal(("No drives · used by 1 job", DriveTone.Idle), Of(Array.Empty<DriveState>(), jobs: 1));
        Assert.Equal(("No drives · used by 2 jobs", DriveTone.Idle), Of(Array.Empty<DriveState>(), jobs: 2));
        Assert.Equal(("1 drive · not in rclone config", DriveTone.Warn), Of(new[] { Off }, notInConfig: true));
    }

    [Fact]
    public void Subtitle_NamesTheService_TheDrives_AndTheJobs()
    {
        Assert.Equal("Google Drive · 3 drives · 2 jobs use it", AccountListModel.Subtitle("Google Drive", 3, 2));
        Assert.Equal("Google Drive · 1 drive · 1 job uses it", AccountListModel.Subtitle("Google Drive", 1, 1));
        Assert.Equal("Google Drive · no drives", AccountListModel.Subtitle("Google Drive", 0, 0));
        Assert.Equal("1 drive", AccountListModel.Subtitle("", 1, 0));
    }

    [Fact]
    public void Job_SaysWhatItDoes_AndWhen()
    {
        static string Of(TransferJob job) => AccountListModel.JobSummary(job, "a");

        Assert.Equal("Sync, reads Photos · every day at 02:00",
            Of(new TransferJob { Operation = "Sync", SourceRemote = "a", SourcePath = "/Photos/", DestRemote = "b", Schedule = "daily 02:00" }));
        // The words of the Jobs page, not the saved text.
        Assert.Equal("Copy, writes the whole account · Mon, Fri at 21:30",
            Of(new TransferJob { Operation = "Copy", SourceRemote = "b", DestRemote = "a", Schedule = "mon,fri 21:30" }));
        Assert.Equal("Copy, writes the whole account · manual",
            Of(new TransferJob { Operation = "Copy", SourceRemote = "b", DestRemote = "a" }));
        Assert.Equal("Check, reads Music · manual · dry-run",
            Of(new TransferJob { Operation = "Check", SourceRemote = "b", DestRemote = "a", DestPath = "Music", DryRun = true }));
        Assert.Equal("Bisync, reads and writes Docs · invalid schedule",
            Of(new TransferJob { Operation = "Bisync", SourceRemote = "a", SourcePath = "Docs", DestRemote = "b", Schedule = "whenever" }));
        Assert.Equal("Copy, reads x, writes y · manual",
            Of(new TransferJob { Operation = "Copy", SourceRemote = "a", SourcePath = "x", DestRemote = "a", DestPath = "y" }));

        Assert.True(AccountListModel.Uses(new TransferJob { SourceRemote = "a,option=1" }, "a"));
        Assert.True(AccountListModel.Uses(new TransferJob { DestRemote = "a" }, "a"));
        Assert.False(AccountListModel.Uses(new TransferJob { SourceRemote = "A", DestRemote = "ab" }, "a"));
    }

    [Fact]
    public void Job_SaysItsState()
    {
        var job = new TransferJob();
        Assert.Equal(("Not run yet", false), AccountListModel.JobState(job, null));
        Assert.Equal(("Running now", false), AccountListModel.JobState(job, JobRunState.Running));
        Assert.Equal(("Waiting", false), AccountListModel.JobState(job, JobRunState.Queued));
        job.LastRunUtc = DateTime.UtcNow;
        job.LastResultKind = "Success";
        Assert.Equal(("Succeeded", false), AccountListModel.JobState(job, null));
        job.LastResultKind = "Failed (exit 3)";
        Assert.Equal(("Failed", true), AccountListModel.JobState(job, null));
        job.LastResultKind = "Cancelled";
        Assert.Equal(("Cancelled", false), AccountListModel.JobState(job, null));
    }

    [Fact]
    public void Tile_SaysThePathStateAndWhatNext()
    {
        var mount = new Mount { RemoteName = "r", DriveLetter = "G:", RemotePath = "/" };
        Assert.Equal("Whole drive", DriveListModel.TileTitle(mount));
        mount.RemotePath = "/Photos/2026";
        Assert.Equal("Photos/2026", DriveListModel.TileTitle(mount));

        (string Detail, string Note) Of(MountRowStatus status, int uploads = 0, bool lost = false)
        {
            var state = DriveListModel.Describe(mount, status, lost, uploads, 0);
            return (DriveListModel.TileDetail(state, mount, uploads), DriveListModel.TileNote(state, mount, uploads));
        }

        Assert.Equal(("2 uploads waiting", "Ready in File Explorer as G:."), Of(MountRowStatus.Mounted, uploads: 2));
        Assert.Equal(("manual", "Connect it when you need it."), Of(MountRowStatus.Stopped));
        Assert.Equal(("", "Reconnect it to use it again."), Of(MountRowStatus.Detached));

        mount.RetryAttempt = 2;
        Assert.Equal(("try 2", "Reconnecting by itself. 1 upload is safe on this PC and will finish when it is back."),
            Of(MountRowStatus.Detached, uploads: 1));
        mount.RetryAttempt = 0;

        mount.AutoMount = true;
        Assert.Equal(("starts with Windows", "It connects when Windows starts."), Of(MountRowStatus.Stopped));

        mount.MountFailed = true;
        mount.FailureReason = "token expired pass=hunter2";
        var failed = Of(MountRowStatus.Stopped);
        Assert.Equal("", failed.Detail);
        Assert.StartsWith("token expired", failed.Note);
        Assert.DoesNotContain("hunter2", failed.Note);

        mount.FailureReason = null;
        Assert.Equal("The Log page says why.", Of(MountRowStatus.Stopped).Note);
        Assert.Equal("Edit the drive and pick another account.", Of(MountRowStatus.Stopped, lost: true).Note);
    }

    [Fact]
    public void Account_ShowsATilePerDrive_AndHowManyAreConnected() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"), Drive(Letters[1], "work"), Drive(Letters[2], "other"));

        var tiles = Tiles(form);

        Assert.Equal(new[] { Letters[0], Letters[1] }, tiles.Select(t => t.Mount.DriveLetter));
        Assert.All(tiles, t => Assert.True(t.Tile));
        Assert.Equal(new[] { true, false }, tiles.Select(t => t.TabStop));
        Assert.Equal("0 of 2 connected", ((Label)Get(form, "driveCount")!).Text);
        Assert.Equal("Local disk · 2 drives", ((Label)Get(form, "detailSubtitleLabel")!).Text);
    });

    // A refresh keeps the tile, and with it the focus; the arrows move between tiles.
    [Fact]
    public void ARefresh_KeepsTheFocusedTile_AndArrowsMoveBetweenTiles() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"), Drive(Letters[1], "work"));
        using var window = Shown(form);
        var tiles = Tiles(form);
        tiles[0].Focus();
        Assert.True(tiles[0].Focused);

        Call(form, "DoRefreshMountList");

        Assert.Same(tiles[0], Tiles(form)[0]);
        Assert.True(tiles[0].Focused);

        Press(tiles[0], Keys.Right);
        Assert.True(tiles[1].Focused);
        Assert.True(tiles[1].TabStop && !tiles[0].TabStop);
        Press(tiles[1], Keys.Up);
        Assert.True(tiles[0].Focused);
    });

    [Fact]
    public void TileMenu_IsTheDriveMenu_WithoutShowAccount() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));

        using var menu = (ContextMenuStrip)typeof(MainForm)
            .GetMethod("BuildDriveMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(form, new object[] { Tiles(form)[0] })!;

        var texts = menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).ToArray();
        Assert.Contains("Edit drive…", texts);
        Assert.Contains("Remove drive…", texts);
        Assert.DoesNotContain("Show account", texts);
    });

    [Fact]
    public void JobLines_ListTheJobsOfTheAccount_AndKeepFocusOverARefresh() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));
        var heading = (Control)Get(form, "jobsHeading")!;
        using var window = Shown(form);
        Assert.False(heading.Visible);

        ((List<TransferJob>)Get(form, "jobs")!).AddRange(new[]
        {
            new TransferJob { Name = "Photos & more", Operation = "Sync", SourceRemote = "work", SourcePath = "Photos", DestRemote = "b2" },
            new TransferJob { Name = "elsewhere", SourceRemote = "b2", DestRemote = "other" },
        });
        Call(form, "RefreshAccounts");

        var line = Assert.Single(Lines(form));
        Assert.True(heading.Visible);
        Assert.Equal("Photos & more, Sync, reads Photos · manual, Not run yet", line.AccessibleName);
        Assert.True(line.TabStop);
        line.Focus();

        Call(form, "RefreshAccounts");

        Assert.Same(line, Assert.Single(Lines(form)));
        Assert.True(line.Focused);
    });

    // The job line edits the job where the user is; it does not send them to the Jobs page.
    [Fact]
    public void ClickingAJobLine_OpensThatJobsDialog_AndStaysOnTheAccountsPage() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));
        Set(form, "jobService", new RcloneJobService("unused.exe"));
        var job = new TransferJob { Name = "Photos", Operation = "Sync", SourceRemote = "work", DestRemote = "b2" };
        ((List<TransferJob>)Get(form, "jobs")!).Add(job);
        Call(form, "RefreshAccounts");
        var before = Get(form, "currentPage");
        var line = Assert.Single(Lines(form));
        try
        {
            typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(line, new object[] { EventArgs.Empty });

            var dialog = Assert.IsType<TransferDialog>(Assert.Single(form.OwnedForms));
            Assert.Equal(job.Id, dialog.JobId);
            Assert.Equal(before, Get(form, "currentPage"));
            Assert.Equal("Opens the job to edit", line.AccessibleDescription);
        }
        finally { foreach (var d in form.OwnedForms) d.Dispose(); }
    });

    [Fact]
    public void AccountSettings_StartCollapsed_AndShowNoSecrets() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));
        var remote = new RcloneRemote { Name = "work", Type = "drive" };
        foreach (var (k, v) in new[] { ("scope", "drive"), ("token", "T0"), ("key", "K0"), ("sas_url", "S0"), ("client_secret", "C0"), ("pass", "P0"),
                     ("cookies", "X1"), ("passphrase", "X2"), ("access_grant", "X3"), ("connection_string", "X4"), ("headers", "X5") })
            remote.Parameters[k] = v;
        Set(form, "remotes", new[] { remote, new RcloneRemote { Name = "plain", Type = "local" } });
        Set(form, "selectedRemoteName", "work");
        Call(form, "RebuildRail");
        using var window = Shown(form);
        var line = (AccountLine)Get(form, "settingsLine")!;
        var body = (Control)Get(form, "settingsBody")!;

        Assert.False(body.Visible);
        Assert.Equal("Account settings, Stored in rclone.conf · scope: drive, Show", line.AccessibleName);

        line.PerformClick();

        Assert.True(body.Visible);
        Assert.EndsWith("Hide", line.AccessibleName);
        var shown = string.Join(" ", body.Controls.OfType<Label>().Select(l => l.Text));
        Assert.Contains("drive", shown);
        foreach (var secret in new[] { "T0", "K0", "S0", "C0", "P0", "X1", "X2", "X3", "X4", "X5" }) Assert.DoesNotContain(secret, shown);

        Set(form, "selectedRemoteName", "plain");
        Call(form, "RefreshDetail");
        Set(form, "selectedRemoteName", "work");
        Call(form, "RefreshDetail");

        Assert.False(body.Visible);
    });

    [Fact]
    public void AccountMenu_OffersReconnectOnlyForSignInAccounts() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));
        string[] Items()
        {
            using var menu = (ContextMenuStrip)typeof(MainForm)
                .GetMethod("BuildAccountMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(form, null)!;
            Assert.IsType<ThemedMenuRenderer>(menu.Renderer);
            return menu.Items.OfType<ToolStripMenuItem>().Select(i => i.Text!).ToArray();
        }

        Assert.Equal(new[] { "Duplicate…", "Remove account…" }, Items());
        ((HashSet<string>)Get(form, "oauthProviderTypes")!).Add("local");
        Assert.Equal(new[] { "Reconnect", "Duplicate…", "Remove account…" }, Items());
    });

    // Nothing configured: one next step, and no button that can only fail.
    [Fact]
    public void WithoutRclone_NothingCanBeClickedThatWouldFail() => Sta(() =>
    {
        var form = Shell();
        using var tab = new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 578) };
        Call(form, "BuildMountsTab", tab);
        Call(form, "RebuildRail");
        Call(form, "UpdateActionButtons");

        var empty = (Label)Get(form, "emptyStateLabel")!;
        Assert.Equal("Install or locate rclone on the Settings page to add an account.", empty.Text);
        Assert.All(new[] { "railAddBtn", "railRefreshBtn", "railConfigBtn", "railTerminalBtn" },
            name => Assert.False(((Button)Get(form, name)!).Enabled, name));
    });

    // The header's "Add drive" must not offer a letter another drive has, connected or not.
    [Fact]
    public void AddDriveFromAnAccount_LeavesOutConfiguredLetters() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));
        string[]? offered = null;
        void Close(object? sender, EventArgs e)
        {
            foreach (var dialog in Application.OpenForms.OfType<AddMountForm>()
                         .Where(d => d.Visible && d.DialogResult == DialogResult.None).ToList())
            {
                var box = (ThemedDropDown)typeof(AddMountForm)
                    .GetField("cbDriveLetter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(dialog)!;
                offered = box.Items.Cast<object>().Select(i => i.ToString()!).ToArray();
                dialog.DialogResult = DialogResult.Cancel;
            }
        }
        Application.Idle += Close;
        try { Call(form, "AddMountForSelectedRemote"); }
        finally { Application.Idle -= Close; }

        Assert.NotNull(offered);
        Assert.Contains(Letters[1], offered);
        Assert.DoesNotContain(Letters[0], offered);
    });

    [Fact]
    public void AnotherAccount_StartsAtTheTop_ARefreshKeepsThePlace() => Sta(() =>
    {
        var form = Page(Enumerable.Range(0, 8).Select(i => Drive(Letters[0], i < 4 ? "work" : "other")).ToArray());
        using var window = Shown(form);
        window.Controls[0].Height = 160; // short enough to scroll
        var scroll = (Panel)Get(form, "detailScroll")!;
        scroll.AutoScrollPosition = new Point(0, 120);
        var at = scroll.AutoScrollPosition.Y;
        Assert.True(at < 0);

        Call(form, "RebuildRail"); // a new account list: still the same account
        Assert.Equal(at, scroll.AutoScrollPosition.Y);

        Set(form, "selectedRemoteName", "other");
        Call(form, "RefreshDetail");
        Assert.Equal(0, scroll.AutoScrollPosition.Y);
    });

    [Fact]
    public void JobLines_TabInTheOrderShown() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "work"));
        var jobs = (List<TransferJob>)Get(form, "jobs")!;
        jobs.Add(new TransferJob { Name = "first", SourceRemote = "work" });
        Call(form, "RefreshAccounts");
        jobs.Insert(0, new TransferJob { Name = "newer", SourceRemote = "work" });
        Call(form, "RefreshAccounts");

        Assert.Equal(new[] { 0, 1 }, Lines(form).Select(l => l.TabIndex));
        Assert.StartsWith("newer", Lines(form)[0].AccessibleName);
    });

    // Disposing a control takes it out of its list: a plain foreach would skip every other one.
    [Fact]
    public void RebuiltRowsAndSettings_AreAllDisposed() => Sta(() =>
    {
        var form = Page();
        var remote = new RcloneRemote { Name = "work", Type = "local" };
        foreach (var key in new[] { "a", "b", "c" }) remote.Parameters[key] = key;
        Set(form, "remotes", new[] { remote, new RcloneRemote { Name = "other", Type = "local" } });
        Call(form, "RebuildRail");
        var old = ((Control)Get(form, "railList")!).Controls.Cast<Control>()
            .Concat(((Control)Get(form, "settingsBody")!).Controls.Cast<Control>()).ToArray();
        Assert.Equal(8, old.Length);

        Call(form, "RebuildRail");

        Assert.All(old, c => Assert.True(c.IsDisposed));
    });

    [Fact]
    public void ARefreshedJobsList_KeepsTheFocus_OnTheSameJob() => Sta(() =>
    {
        var form = Shell();
        var jobs = (List<TransferJob>)Get(form, "jobs")!;
        jobs.AddRange(new[] { new TransferJob { Id = "a", Name = "a" }, new TransferJob { Id = "b", Name = "b" }, new TransferJob { Id = "c", Name = "c" } });
        var tab = new Panel { Size = new Size(900, 520) };
        Call(form, "BuildJobsTab", tab);
        using var window = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ClientSize = tab.Size };
        window.Controls.Add(tab);
        window.Show();
        Call(form, "RefreshJobsList");
        var flow = (Control)Get(form, "jobsFlow")!;
        JobRow[] Rows() => flow.Controls.OfType<JobRow>().ToArray();
        var focused = Rows().Single(r => r.Job.Id == "b");
        focused.Focus();
        Assert.True(focused.Focused);

        jobs[1] = new TransferJob { Id = "b", Name = "b renamed" }; // a saved edit puts a new object in
        jobs.Insert(0, new TransferJob { Id = "n", Name = "new" });
        Call(form, "RefreshJobsList");

        var rows = Rows().OrderBy(r => flow.Controls.GetChildIndex(r)).ToArray();
        Assert.Equal(new[] { "a", "b renamed", "c", "new" }, rows.Select(r => r.Job.Name)); // a Manual card each, by name
        Assert.Same(jobs[2], focused.Job);
        Assert.True(focused.Focused);
        Assert.Equal(new[] { false, true, false, false }, rows.Select(r => r.TabStop)); // one Tab stop, where the focus is

        jobs.Clear();
        Call(form, "RefreshJobsList");
        Assert.All(rows, r => Assert.True(r.IsDisposed));
    });

    private static Mount Drive(string letter, string remote) => new() { DriveLetter = letter, RemoteName = remote };

    // The Accounts page with the local accounts "work" and "other"; "work" is selected.
    private static MainForm Page(params Mount[] mounts)
    {
        var form = Shell();
        var tab = new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 578) };
        Call(form, "BuildMountsTab", tab);
        Set(form, "detachedMountIds", new HashSet<string>());
        Set(form, "activityLog", new ActivityLog());
        Set(form, "remotes", new[] { new RcloneRemote { Name = "work", Type = "local" }, new RcloneRemote { Name = "other", Type = "local" } });
        ((List<Mount>)Get(form, "mounts")!).AddRange(mounts);
        Call(form, "RebuildRail");
        return form;
    }

    private static Form Shown(MainForm form)
    {
        var page = ((Control)Get(form, "detailScroll")!).Parent!;
        var window = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ClientSize = page.Size };
        window.Controls.Add(page);
        window.Show();
        return window;
    }

    private static DriveRow[] Tiles(MainForm form) => ((Control)Get(form, "driveTiles")!).Controls.OfType<DriveRow>().ToArray();

    private static AccountLine[] Lines(MainForm form) => ((Control)Get(form, "jobLines")!).Controls.OfType<AccountLine>().ToArray();

    private static void Press(DriveRow row, Keys key) => typeof(DriveRow)
        .GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
        .Invoke(row, new object[] { new KeyEventArgs(key) });
}

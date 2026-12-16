using System.Collections;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))] // some actions save settings
public class DrivesPageTests
{
    // A letter Windows already has reads as "connected elsewhere", so the drives use free ones, A–Z order.
    private static readonly string[] Letters = "KLMNOPQRSTUVWXYZ"
        .Where(c => !DriveInfo.GetDrives().Any(d => char.ToUpperInvariant(d.Name[0]) == c))
        .Take(3).Select(c => c + ":").ToArray();

    [Fact]
    public void Drives_AreGrouped_ProblemsFirst() => Sta(() =>
    {
        var form = Page(Drive(Letters[2]), Drive(Letters[1], failed: true), Drive(Letters[0]));

        Assert.Equal(new[] { "Needs attention  1", Letters[1], "Not connected  2", Letters[0], Letters[2] }, Shown(form));
        Assert.Equal("0 of 3 connected · 1 needs attention", ((Label)Get(form, "driveSummary")!).Text);
    });

    [Fact]
    public void ARowThatChangesGroup_IsTheSameControl_AndKeepsFocus() => Sta(() =>
    {
        var moving = Drive(Letters[1]);
        var form = Page(Drive(Letters[0]), moving);
        using var window = Window(form);
        var row = Rows(form).Single(r => r.Mount == moving);
        row.Focus();
        Assert.True(row.Focused);

        moving.MountFailed = true;
        Call(form, "RefreshDrives");

        Assert.Equal(new[] { "Needs attention  1", Letters[1], "Not connected  1", Letters[0] }, Shown(form));
        Assert.Same(row, Rows(form)[0]);
        Assert.True(row.Focused);
    });

    [Fact]
    public void Filter_HidesRows_AndMovesTheTabStop() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "alpha"), Drive(Letters[1], "beta"));
        var rows = Rows(form);
        var filter = (TextBox)Get(form, "driveFilter")!;
        Assert.Equal(new[] { true, false }, rows.Select(r => r.TabStop));

        filter.Text = "BET";

        Assert.Equal(new[] { "Not connected  1", Letters[1] }, Shown(form));
        Assert.Equal(new[] { false, true }, rows.Select(r => r.TabStop));

        filter.Text = "nothing like it";

        Assert.Equal(new[] { "No drives match" }, Shown(form));

        filter.Text = "";

        Assert.Equal(new[] { "Not connected  2", Letters[0], Letters[1] }, Shown(form));
        Assert.Single(rows, r => r.TabStop);
    });

    [Fact]
    public void Arrows_MoveBetweenVisibleRows_SkippingHeaders() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "skip"), Drive(Letters[1], "pick"), Drive(Letters[2], "pick", failed: true));
        using var window = Window(form);
        var rows = Rows(form); // failed one first, under its own header
        rows[0].Focus();

        Press(rows[0], Keys.Down);
        Assert.True(rows[1].Focused);
        Assert.True(rows[1].TabStop && !rows[0].TabStop);
        Press(rows[1], Keys.End);
        Assert.True(rows[2].Focused);
        Press(rows[2], Keys.Home);
        Assert.True(rows[0].Focused);
        Press(rows[0], Keys.Up);
        Assert.True(rows[0].Focused);

        ((TextBox)Get(form, "driveFilter")!).Text = "pick";
        Press(rows[0], Keys.Down);
        Assert.True(rows[2].Focused); // past the one the filter hides
        Press(rows[2], Keys.Down);
        Assert.True(rows[2].Focused);
    });

    // Cancelling the pending-uploads prompt leaves the drive mounted: mounting again would start nothing useful.
    [Fact]
    public void Reconnect_WhenStillMounted_DoesNotMountAgain() => Sta(() =>
    {
        using var service = new RcloneMountService("no-rclone.exe");
        var (form, mount, logged) = Running(service);
        var process = Processes(service)[mount.Id];

        var promptButtons = new List<string>();
        var prompts = CancelPrompts(() => Call(form, "RunDriveActionAsync", mount, DriveAction.Reconnect),
            whilePrompted: () => promptButtons.AddRange(Application.OpenForms.OfType<PendingUploadsDialog>()
                .SelectMany(d => d.Controls.Cast<Control>().SelectMany(c => c.Controls.Cast<Control>().Append(c)))
                .OfType<Button>().Select(b => b.Text)));

        Assert.Equal(1, prompts);
        Assert.Contains("Reconnect anyway", promptButtons); // not "Disconnect anyway"
        Assert.True(service.IsMounted(mount));
        Assert.Same(process, Processes(service)[mount.Id]);
        Assert.DoesNotContain(logged, m => m.StartsWith("Connecting"));
    });

    // A double-click or a held Enter: a second Reconnect while the first waits at the prompt would ask
    // again, and could stop the drive the first one has just started.
    [Fact]
    public void ASecondAction_OnADriveThatIsBusy_IsIgnored() => Sta(() =>
    {
        using var service = new RcloneMountService("no-rclone.exe");
        var (form, mount, logged) = Running(service);
        var process = Processes(service)[mount.Id];
        Task? second = null;

        var prompts = CancelPrompts(() =>
        {
            Finish(Begin(form, "RunDriveActionAsync", mount, DriveAction.Reconnect));
            Finish(second);
        }, whilePrompted: () => second = Begin(form, "RunDriveActionAsync", mount, DriveAction.Reconnect));

        Assert.NotNull(second);
        Assert.Equal(1, prompts);
        Assert.Same(process, Processes(service)[mount.Id]);
        Assert.DoesNotContain(logged, m => m.StartsWith("Connecting"));
        Assert.Single(logged, m => m.Contains("busy")); // the dropped click says why

        // Free again once it has finished.
        Assert.Equal(1, CancelPrompts(() => Call(form, "RunDriveActionAsync", mount, DriveAction.Disconnect)));
    });

    // Connect holds the drive's guard until the wait ends: a dead rclone must end it at once, not after 15 s.
    [Fact]
    public async Task WaitForDriveReady_EndsAtOnce_WhenRcloneIsGone()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var ready = await MainForm.WaitForDriveReadyAsync(Letters[0], TimeSpan.FromSeconds(15), () => true);

        Assert.False(ready);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"waited {watch.Elapsed}");
    }

    // The answer a Reconnect relies on: only a mount that is really gone may be started again.
    [Fact]
    public async Task Unmount_SaysWhetherTheMountIsStillAlive()
    {
        using var service = new RcloneMountService("no-rclone.exe");
        var mount = Drive(Letters[0]);
        Assert.False(await service.UnmountAsync(mount)); // nothing running
        CliMountTests.PretendMounted(service, mount);

        Assert.False(await service.UnmountAsync(mount)); // killed
        Assert.False(service.IsMounted(mount));
    }

    [Fact]
    public void ADriveThatStopsResponding_MovesUnderNeedsAttention() => Sta(() =>
    {
        using var service = new RcloneMountService("no-rclone.exe");
        var (form, mount, _) = Running(service);
        Set(form, "unhealthyPollHits", new Dictionary<string, int>());
        Set(form, "recoverDeferred", Activator.CreateInstance(Field("recoverDeferred").FieldType)!);
        BuildPage(form);
        Assert.Equal(new[] { "Connected  1", mount.DriveLetter }, Shown(form));

        var unresponsive = new Dictionary<string, MountSample> { [mount.Id] = new() { MountId = mount.Id, Healthy = false } };
        var polls = (int)typeof(MainForm).GetField("DetachHitThreshold", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        for (var i = 0; i < polls; i++) Call(form, "RunDetachWatchdog", unresponsive);

        Assert.Equal(new[] { "Needs attention  1", mount.DriveLetter }, Shown(form));
        Assert.Equal("Reconnect now", Rows(form).Single().PrimaryButton.Text);
    });

    [Fact]
    public void EveryPage_HasANavItem_AndShowPageMarksOne() => Sta(() =>
    {
        var form = Shell();
        using var nav = new Panel();
        using var content = new Panel();
        Call(form, "BuildNavigation", nav, content);
        var items = new List<Button>();
        for (var c = nav.GetNextControl(null, true); c is not null; c = nav.GetNextControl(c, true))
            if (c is Button { TabStop: true } b) items.Add(b);

        Assert.Equal(Enum.GetNames<AppPage>(), items.Select(b => b.Text));
        foreach (var page in Enum.GetValues<AppPage>())
        {
            Call(form, "ShowPage", page);

            Assert.Equal(page.ToString(), items.Single(b => b.AccessibleDescription == "Current tab").Text);
            Assert.Single(content.Controls.Cast<Control>(), c => c.Visible);
        }
    });

    [Fact]
    public void Menu_LeavesOutWhatCannotBeDone() => Sta(() =>
    {
        var lost = new Mount { RemoteName = "gone", DriveLetter = Letters[0] };
        var off = new Mount { RemoteName = "r", DriveLetter = Letters[1] };
        var form = Page(lost, off);
        Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        Set(form, "jobService", new RcloneJobService("no-rclone.exe"));
        Set(form, "configService", new RcloneConfigService("no-rclone.exe"));
        Call(form, "RefreshDrives");
        string[] Menu(Mount m)
        {
            var method = typeof(MainForm).GetMethod("BuildDriveMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
            using var menu = (ContextMenuStrip)method.Invoke(form, new object[] { Rows(form).Single(r => r.Mount == m) })!;
            return menu.Items.Cast<ToolStripItem>().Select(i => i is ToolStripSeparator ? "-" : i.Text!).ToArray();
        }

        Assert.Equal(new[] { "Edit drive…", "-", "Show account", "Show log", "-", "Remove drive…" }, Menu(lost));
        Assert.Equal(new[]
        {
            "Connect", "Edit drive…", "-",
            "Copy from here…", "Sync from here…", "Move from here…", "Check against… (read-only)", "Bisync with… (two-way)", "-",
            "Show account", "Show log", "-", "Remove drive…",
        }, Menu(off));
    });

    // `read` is how the account list read went: "pending" (none finished yet), "ok" or "failed".
    [Theory]
    [InlineData(false, false, "pending", "Install or locate rclone to add a drive.", "Open Settings", false)]
    [InlineData(true, false, "ok", "Add your first account. Then choose a drive letter for it.", "Add your first account", false)]
    [InlineData(true, false, "failed", "Could not read your rclone accounts.", "Try again", false)]
    [InlineData(true, false, "pending", null, null, false)]
    [InlineData(true, true, "ok", "No drives yet.", "Add drive", true)]
    [InlineData(true, true, "failed", "No drives yet.", "Add drive", true)] // the last list read is still there
    public void EmptyState_OffersTheNextStep(bool rclone, bool account, string read, string? message, string? button, bool canAdd) => Sta(() =>
    {
        var form = Shell();
        if (rclone) Set(form, "configService", new RcloneConfigService("no-rclone.exe"));
        if (account) Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        Set(form, "remoteListRead", read == "ok");
        Set(form, "remoteReadFailed", read == "failed");

        BuildPage(form);

        Assert.Equal(message is null ? Array.Empty<string>() : new[] { message, button! }, Shown(form));
        Assert.Equal(canAdd, ((Button)Get(form, "addDriveBtn")!).Enabled);

        ((List<Mount>)Get(form, "mounts")!).Add(Drive(Letters[0]));
        Call(form, "RefreshDrives");

        Assert.Equal(new[] { "Not connected  1", Letters[0] }, Shown(form));
        Assert.Equal(canAdd, ((Button)Get(form, "addDriveBtn")!).Enabled);
    });

    [Fact]
    public void TryAgain_ReadsTheAccountsOnce_AndThePageFollows() => Sta(() =>
    {
        var form = Reading(FakeRclone("", "read tcp: failed"));
        Assert.Empty(Shown(form));

        Call(form, "RefreshRemotesAsync");

        Assert.Equal(new[] { "Could not read your rclone accounts.", "Try again" }, Shown(form));
        var rclone = FakeRclone(Dump(), "");
        Set(form, "configService", new RcloneConfigService(rclone));
        var button = (Button)Get(form, "driveEmptyBtn")!;

        button.PerformClick();
        Assert.False(button.Enabled);
        button.PerformClick(); // a double-click: no second read
        PumpUntil(() => button.Enabled);

        Assert.Single(File.ReadAllLines(Path.Combine(Path.GetDirectoryName(rclone)!, "calls.log")));
        Assert.Equal(new[] { "Add your first account. Then choose a drive letter for it.", "Add your first account" }, Shown(form));
    });

    // A check that reads the list (not a Try again) also ends a failure the page still shows.
    [Fact]
    public void ASuccessfulRead_ClearsAStaleFailure_EvenWithTheSameAccounts() => Sta(() =>
    {
        var form = Reading(FakeRclone(Dump(), ""));
        Set(form, "remoteReadFailed", true);
        Call(form, "RefreshDrives");
        Assert.Equal(new[] { "Could not read your rclone accounts.", "Try again" }, Shown(form));

        Call(form, "ReadRemotesAsync", (object?)null); // as a run check does: no rebuild of the rail

        Assert.Equal(new[] { "Add your first account. Then choose a drive letter for it.", "Add your first account" }, Shown(form));
    });

    // A read that started before the newest good one must not undo it when it fails late.
    [Theory]
    [InlineData(0, 1, false)] // started before the good read: ignored
    [InlineData(1, 1, true)]  // started after it
    public void ALateFailure_OfAnOlderRead_IsIgnored(int startedAfter, int takenSince, bool noted) => Sta(() =>
    {
        var form = Reading("no-rclone.exe");
        Set(form, "remoteListRead", true);
        Set(form, "remoteReadsTaken", takenSince);

        Call(form, "NoteRemoteReadFailed", startedAfter);

        Assert.Equal(noted, (bool)Get(form, "remoteReadFailed")!);
        Assert.Equal(!noted, (bool)Get(form, "remoteListRead")!);
    });

    // Nothing is claimed while the password is asked for; cancelling it leaves the list unread, not empty.
    [Fact]
    public void ALockedConfig_ShowsNothingWhileAsked_ThenTryAgain() => Sta(() =>
    {
        var form = Reading(FakeRclone("", "unable to decrypt configuration"));
        string[]? whileAsked = null;
        void Cancel(object? sender, EventArgs e)
        {
            foreach (var dialog in Application.OpenForms.OfType<ConfigPasswordDialog>()
                         .Where(d => d.Visible && d.DialogResult == DialogResult.None).ToList())
            {
                // A second refresh, as Refresh or a run check would start one, finds the first still asking.
                Finish(Begin(form, "RefreshRemotesAsync"));
                Call(form, "RefreshDrives");
                whileAsked = Shown(form);
                dialog.DialogResult = DialogResult.Cancel;
            }
        }
        Application.Idle += Cancel;
        try { Call(form, "RefreshRemotesAsync"); }
        finally { Application.Idle -= Cancel; }

        Assert.NotNull(whileAsked);
        Assert.Empty(whileAsked);
        Assert.Equal(new[] { "Could not read your rclone accounts.", "Try again" }, Shown(form));
    });

    // A Drives page that a real account read repaints.
    private static MainForm Reading(string rclone)
    {
        var form = Shell();
        Set(form, "activityLog", new ActivityLog());
        Call(form, "BuildMountsTab", new Panel());
        Set(form, "configService", new RcloneConfigService(rclone));
        BuildPage(form);
        return form;
    }

    [Fact]
    public void EmptyState_OpenSettings_ShowsTheSettingsPage() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);

        ((Button)Get(form, "driveEmptyBtn")!).PerformClick();

        AssertOnly(form, AppPage.Settings);
    });

    [Theory]
    [InlineData(Keys.D1, 0)]
    [InlineData(Keys.D2, 1)]
    [InlineData(Keys.D3, 2)]
    [InlineData(Keys.D4, 3)]
    [InlineData(Keys.D5, 4)]
    [InlineData(Keys.D6, 5)]
    public void Shortcuts_OpenPages(Keys digit, int at) => Sta(() =>
    {
        var page = new[] { AppPage.Drives, AppPage.Transfers, AppPage.Jobs, AppPage.Accounts, AppPage.Log, AppPage.Settings }[at];
        var form = Shell();
        using var window = Navigated(form);
        Call(form, "ShowPage", AppPage.About);

        Assert.True(Shortcut(form, Keys.Control | digit));

        AssertOnly(form, page);
        Assert.True(Entry(form, page).Item.Focused); // never left on a control of the page that went away
    });

    // Ctrl+N and Ctrl+F belong to the Drives page, and Ctrl+N to an enabled button.
    [Fact]
    public void Shortcuts_OnTheDrivesPage() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);
        var filter = (TextBox)Get(form, "driveFilter")!;
        filter.Text = "abc";

        Assert.False(Shortcut(form, Keys.Control | Keys.N)); // disabled: no rclone
        Assert.True(Shortcut(form, Keys.Control | Keys.F));
        Assert.True(filter.Focused);
        Assert.Equal("abc", filter.SelectedText);

        Set(form, "configService", new RcloneConfigService("no-rclone.exe"));
        Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        Call(form, "RefreshDrives");
        var dialogs = 0;
        void Close(object? sender, EventArgs e)
        {
            foreach (var dialog in Application.OpenForms.OfType<AddMountForm>()
                         .Where(d => d.Visible && d.DialogResult == DialogResult.None).ToList())
            {
                dialogs++;
                dialog.DialogResult = DialogResult.Cancel;
            }
        }
        Application.Idle += Close;
        try { Assert.True(Shortcut(form, Keys.Control | Keys.N)); }
        finally { Application.Idle -= Close; }
        Assert.Equal(1, dialogs);

        Call(form, "ShowPage", AppPage.Log);

        Assert.False(Shortcut(form, Keys.Control | Keys.N));
        Assert.False(Shortcut(form, Keys.Control | Keys.F));
    });

    [Fact]
    public void NavCount_FollowsAttention() => Sta(() =>
    {
        var form = Shell();
        var drive = Drive(Letters[0]);
        ((List<Mount>)Get(form, "mounts")!).AddRange(new[] { drive, Drive(Letters[1]) });
        using var window = Navigated(form);
        var item = Item(form, AppPage.Drives);
        Assert.Equal(("Drives", "2", NavTone.Plain, "Drives, 2 drives"), Said(item));

        drive.MountFailed = true;
        Call(form, "RefreshDrives");

        Assert.Equal(("Drives", "1", NavTone.Warning, "Drives, 1 needs attention"), Said(item));

        drive.MountFailed = false;
        Call(form, "RefreshDrives");

        Assert.Equal(("Drives", "2", NavTone.Plain, "Drives, 2 drives"), Said(item));
    });

    [Fact]
    public void NavCounts_ForTransfersJobsAndAccounts() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);
        var (transfers, jobs, accounts) = (Item(form, AppPage.Transfers), Item(form, AppPage.Jobs), Item(form, AppPage.Accounts));
        Assert.All(new[] { transfers, jobs, accounts }, i => Assert.Equal(("", (string?)null), (i.BadgeShown, i.AccessibleName)));

        Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        Call(form, "RefreshDrives"); // what a new account list ends with
        ((List<TransferJob>)Get(form, "jobs")!).AddRange(new[] { new TransferJob(), new TransferJob() });
        Call(form, "RefreshJobsList");
        ((List<TransferHistoryEntry>)Get(form, "transferHistory")!).Add(
            new TransferHistoryEntry { RemoteName = "r", FileName = "f", Error = "denied", CompletedAtUtc = DateTime.UtcNow });
        Call(form, "ShowTransferSummary");

        Assert.Equal(("Transfers", "1 failed", NavTone.Critical, "Transfers, 1 failed today"), Said(transfers));
        Assert.Equal(("Jobs", "2", NavTone.Plain, "Jobs, 2 jobs"), Said(jobs));
        Assert.Equal(("Accounts", "1", NavTone.Plain, "Accounts, 1 account"), Said(accounts));
    });

    // Where the word does not fit beside the page name (150 %), the number stays and the accessible name says the rest.
    [Fact]
    public void NavBadge_DropsItsWord_WhenItDoesNotFit() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);
        var item = Item(form, AppPage.Transfers);
        item.SetBadge(1, "failed", NavTone.Critical, "Transfers, 1 failed today");
        Assert.Equal("1 failed", item.BadgeShown);

        item.Width -= 40;

        Assert.Equal("1", item.BadgeShown);
    });

    [Fact]
    public void SideBar_ShowsTheSpeeds() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);
        using var status = new Label();
        Set(form, "lblStatus", status);
        var footer = (Control)Get(form, "speedFooter")!;
        Assert.Equal("Download 0 B/s, upload 0 B/s", footer.AccessibleName);

        Set(form, "aggregateDownBytesPerSecond", 11.3 * 1024 * 1024);
        Set(form, "aggregateUpBytesPerSecond", 2048.0);
        Call(form, "UpdateStatusBar");

        Assert.Equal("Download 11.3 MB/s, upload 2.0 KB/s", footer.AccessibleName);
    });

    [Fact]
    public void SideBar_FitsAtTheMinimumHeight() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);
        // MinimumSize is 560 tall, title bar and borders included.
        window.ClientSize = new Size(window.ClientSize.Width, 560 - SystemInformation.CaptionHeight - 16);
        var footer = (Control)Get(form, "speedFooter")!;
        var items = Enum.GetValues<AppPage>().Select(p => Item(form, p)).ToList();
        var main = items[(int)AppPage.Drives].Parent!;
        var bottom = items[(int)AppPage.Log].Parent!;

        Assert.True(main.Bottom <= bottom.Top, $"{main.Bounds} overlaps {bottom.Bounds}");
        Assert.True(bottom.Bottom <= footer.Top, $"{bottom.Bounds} overlaps {footer.Bounds}");
        Assert.True(footer.Bottom <= footer.Parent!.Height);
    });

    [Fact]
    public void CtrlTab_MovesThroughThePages_AndWraps() => Sta(() =>
    {
        var form = Shell();
        using var window = Navigated(form);

        Assert.True(Shortcut(form, Keys.Control | Keys.Tab));
        AssertOnly(form, AppPage.Transfers);
        Assert.True(Item(form, AppPage.Transfers).Focused);

        Assert.True(Shortcut(form, Keys.Control | Keys.Shift | Keys.Tab));
        Assert.True(Shortcut(form, Keys.Control | Keys.Shift | Keys.Tab));
        AssertOnly(form, AppPage.About);

        Assert.True(Shortcut(form, Keys.Control | Keys.Tab));
        AssertOnly(form, AppPage.Drives);
    });

    [Theory]
    [InlineData("drive", "https://rclone.org/drive/#making-your-own-client-id")]
    [InlineData("google photos", "https://rclone.org/googlephotos/#making-your-own-client-id")]
    public void GoogleNotice_ShowsOnlyForASharedKey(string type, string guide) => Sta(() =>
    {
        const string name = "R&D \U0001F600"; // an ampersand, and a character two chars long before the link
        var form = Page(Drive(Letters[0], name));
        var notice = (LinkLabel)Get(form, "driveKeyNotice")!;
        Assert.False(notice.Visible); // not a configured remote

        var remote = new RcloneRemote { Name = name, Type = type };
        Set(form, "remotes", new[] { remote });
        Call(form, "RefreshDrives");

        Assert.True(notice.Visible);
        Assert.False(notice.UseMnemonic);
        Assert.Equal($"{name} uses rclone's shared Google key, which stops working in 2026. Show me how · Later", notice.Text);
        var link = notice.Links.Cast<LinkLabel.Link>().First();
        var later = notice.Links.Cast<LinkLabel.Link>().Last();
        Assert.Equal("Later", new StringInfo(notice.Text).SubstringByTextElements(later.Start, later.Length));
        Assert.Equal("Show me how", new StringInfo(notice.Text).SubstringByTextElements(link.Start, link.Length));
        Assert.Equal(guide, notice.Tag);
        Assert.Equal((Theme.WarnTint, Theme.TextPrimary, Theme.AccentHover), (notice.BackColor, notice.ForeColor, notice.LinkColor));

        var wide = notice.Height;
        Assert.True(wide >= notice.Font.Height + notice.Padding.Vertical);
        notice.Parent!.Parent!.Width = 220; // the page: the notice sits in a gutter host
        Assert.True(notice.Height >= wide + notice.Font.Height, $"{wide} then {notice.Height}");

        // A shorter text than the old link's start: the link moves with it.
        var next = new RcloneRemote { Name = "a", Type = type };
        remote.Name = new string('n', 80);
        ((List<Mount>)Get(form, "mounts")!)[0].RemoteName = remote.Name;
        Call(form, "RefreshDrives");
        ((List<Mount>)Get(form, "mounts")!)[0].RemoteName = next.Name;
        Set(form, "remotes", new[] { next });
        Call(form, "RefreshDrives");

        link = notice.Links.Cast<LinkLabel.Link>().First();
        Assert.Equal("Show me how", notice.Text.Substring(link.Start, link.Length));

        next.Parameters["client_id"] = "mine";
        Call(form, "RefreshDrives");

        Assert.False(notice.Visible);
    });

    [Fact]
    public void Later_HidesTheNotice_ForAWeek() => Sta(() =>
    {
        var form = Page(Drive(Letters[0], "g"));
        Set(form, "activityLog", new ActivityLog());
        Set(form, "configuredDriveLetters", new Dictionary<string, string>());
        Set(form, "remotes", new[] { new RcloneRemote { Name = "g", Type = "drive" } });
        Call(form, "RefreshDrives");
        using var window = Window(form);
        var notice = (LinkLabel)Get(form, "driveKeyNotice")!;
        Assert.True(notice.Visible);
        var before = DateTime.UtcNow;

        typeof(LinkLabel).GetMethod("OnLinkClicked", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(notice, new object[] { new LinkLabelLinkClickedEventArgs(notice.Links.Cast<LinkLabel.Link>().Last()) });
        Finish(null);

        Assert.False(notice.Visible);
        var saved = SettingsService.LoadAsync().GetAwaiter().GetResult().GoogleKeyNoticeLaterUtc;
        Assert.InRange(saved!.Value, before, DateTime.UtcNow);
        Call(form, "RefreshDrives");
        Assert.False(notice.Visible);

        Set(form, "googleKeyNoticeLaterUtc", DateTime.UtcNow.AddDays(-6.9));
        Call(form, "RefreshDrives");
        Assert.False(notice.Visible);
        Set(form, "googleKeyNoticeLaterUtc", DateTime.UtcNow.AddDays(-7.1));
        Call(form, "RefreshDrives");
        Assert.True(notice.Visible);
    });

    // The row's reason comes from the failure itself, and a good start drops it.
    [Fact]
    public void AFailedStart_KeepsWhy_AndAGoodOneClearsIt() => Sta(() =>
    {
        using var service = new RcloneMountService("no-rclone.exe");
        var (form, mount, _) = Running(service);
        Processes(service).Remove(mount.Id); // so the next start really runs the missing rclone
        mount.RemoteName = "rr"; // a one-letter name is refused before rclone is run
        Set(form, "remotes", new[] { new RcloneRemote { Name = "rr", Type = "local" } });

        var failed = Begin(form, "StartRcloneAsync", mount);
        Assert.Throws<System.ComponentModel.Win32Exception>(() => Finish(failed));

        Assert.True(mount.MountFailed);
        Assert.False(string.IsNullOrEmpty(mount.FailureReason));

        CliMountTests.PretendMounted(service, mount); // the next start finds it up
        Call(form, "StartRcloneAsync", mount);

        Assert.False(mount.MountFailed);
        Assert.Null(mount.FailureReason);
    });

    [Fact]
    public void TryCount_SurvivesARestartedLoop_AndEndsWithIt() => Sta(() =>
    {
        var drive = Drive(Letters[0]);
        var form = Page(drive);
        Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        try
        {
            Call(form, "ScheduleRetry", drive);
            Assert.Equal(1, drive.RetryAttempt);
            Call(form, "ScheduleRetry", drive); // rclone started and exited again
            Assert.Equal(2, drive.RetryAttempt);

            Call(form, "KeepUnmounted", drive);
            Assert.Equal(0, drive.RetryAttempt);
        }
        finally { Call(form, "CancelRetry", drive.Id); }
    });

    [Fact]
    public void ADriveThatAnswersAgain_ForgetsItsTries() => Sta(() =>
    {
        using var service = new RcloneMountService("no-rclone.exe");
        var (form, mount, _) = Running(service);
        Set(form, "unhealthyPollHits", new Dictionary<string, int>());
        Set(form, "recoverDeferred", Activator.CreateInstance(Field("recoverDeferred").FieldType)!);
        mount.RetryAttempt = 4;

        Call(form, "RunDetachWatchdog", new Dictionary<string, MountSample> { [mount.Id] = new() { MountId = mount.Id, Healthy = true } });

        Assert.Equal(0, mount.RetryAttempt);
    });

    [Fact]
    public void Menu_HasIcons_AndOffersTheOutputWhenThereIsSome() => Sta(() =>
    {
        var drive = Drive(Letters[0], failed: true);
        var form = Page(drive);
        ContextMenuStrip Build() => (ContextMenuStrip)typeof(MainForm).GetMethod("BuildDriveMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { Rows(form).Single() })!;

        using (var menu = Build())
        {
            Assert.IsType<ThemedMenuRenderer>(menu.Renderer);
            var items = menu.Items.OfType<ToolStripMenuItem>().ToArray();
            Assert.All(items, i => Assert.IsType<MenuIcon>(i.Tag));
            Assert.All(items, i => Assert.NotNull(i.Image));
            Assert.Equal(new[] { "Remove drive…" }, items.Where(i => ((MenuIcon)i.Tag!).Critical).Select(i => i.Text));
            Assert.Contains(items, i => i.Text == "Show log");
        }

        drive.RcloneOutput = new[] { "ERROR : boom" };
        using var withOutput = Build();
        var texts = withOutput.Items.OfType<ToolStripMenuItem>().Select(i => i.Text).ToArray();
        Assert.Contains("Show rclone output", texts);
        Assert.DoesNotContain("Show log", texts);
    });

    // The page that goes away must not keep the focus: Del and Space would still act on its drive.
    [Theory]
    [InlineData("Show account", AppPage.Accounts)]
    [InlineData("Show log", AppPage.Log)]
    public void DriveMenu_ShowingAnotherPage_TakesTheFocusThere(string entry, AppPage page) => Sta(() =>
    {
        var form = Shell();
        ((List<Mount>)Get(form, "mounts")!).Add(Drive(Letters[0]));
        Set(form, "activityLog", new ActivityLog());
        using var window = Navigated(form);
        Call(form, "BuildMountsTab", Entry(form, AppPage.Accounts).Page);
        var row = Rows(form).Single();
        row.Focus();
        using var menu = (ContextMenuStrip)typeof(MainForm).GetMethod("BuildDriveMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { row })!;

        menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == entry).PerformClick();

        AssertOnly(form, page);
        Assert.True(Entry(form, page).Item.Focused);
    });

    [Fact]
    public void RcloneOutput_IsRedactedBeforeItIsShown()
    {
        var text = DriveListModel.OutputText(new[] { "pass=hunter2", "token {\"access_token\":\"hunter3\"}" });

        Assert.DoesNotContain("hunter", text);
        Assert.Equal(2, text.Split(Environment.NewLine).Length);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Menus_ArePaintedInTheTheme(ThemeMode mode) => Sta(() =>
    {
        var before = Theme.Mode;
        try
        {
            Theme.SetMode(mode);
            using var menu = new ContextMenuStrip { Renderer = new ThemedMenuRenderer() };
            menu.Items.Add(ThemedMenuRenderer.Item("Remove drive…", Glyphs.Remove, critical: true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Silence notifications") { Checked = true });
            menu.CreateControl();
            menu.Size = menu.PreferredSize;
            menu.PerformLayout();
            using var bitmap = new Bitmap(menu.Width, menu.Height);
            menu.DrawToBitmap(bitmap, new Rectangle(Point.Empty, menu.Size));

            var colours = new Dictionary<int, int>();
            for (var x = 0; x < bitmap.Width; x++)
                for (var y = 0; y < bitmap.Height; y++)
                {
                    var c = bitmap.GetPixel(x, y).ToArgb();
                    colours[c] = colours.GetValueOrDefault(c) + 1;
                }
            Assert.Equal(Theme.SurfaceRaised.ToArgb(), colours.MaxBy(c => c.Value).Key);
        }
        finally { Theme.SetMode(before); }
    });

    [Fact]
    public void TrayMenu_AndItsSubmenus_AreThemed() => Sta(() =>
    {
        var form = Shell();
        ((List<Mount>)Get(form, "mounts")!).Add(Drive(Letters[0]));
        using var menu = new ContextMenuStrip();
        Set(form, "trayMenu", menu);

        Call(form, "TrayMenu_Opening", null, new System.ComponentModel.CancelEventArgs());

        Assert.IsType<ThemedMenuRenderer>(menu.Renderer);
        var sub = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.HasDropDownItems);
        Assert.IsType<ThemedMenuRenderer>(sub.DropDown.Renderer);
    });

    // The tray says about a drive what the Drives page says, and offers what that page offers.
    [Fact]
    public void TrayMenu_UsesTheDrivesPageWords_AndActions() => Sta(() =>
    {
        var failed = Drive(Letters[0], "failed", failed: true);
        var retrying = Drive(Letters[1], "retrying");
        retrying.RetryAttempt = 2;
        var off = Drive(Letters[2], "off");
        var form = Shell();
        ((List<Mount>)Get(form, "mounts")!).AddRange(new[] { failed, retrying, off });
        using var menu = new ContextMenuStrip();
        Set(form, "trayMenu", menu);

        Call(form, "TrayMenu_Opening", null, new System.ComponentModel.CancelEventArgs());

        var entries = menu.Items.OfType<ToolStripMenuItem>().Where(i => i.HasDropDownItems)
            .Select(i => $"{i.Text} | {string.Join(", ", i.DropDownItems.Cast<ToolStripItem>().Select(s => s.Text))}");
        Assert.Equal(new[]
        {
            $"failed → {Letters[0]}  (Couldn't connect) | Try again",
            $"retrying → {Letters[1]}  (Not responding) | Try again",
            $"off → {Letters[2]}  (Off) | Connect",
        }, entries);
    });

    [Fact]
    public void TrayMenu_OfADriveThatStoppedResponding_OffersReconnect() => Sta(() =>
    {
        using var service = new RcloneMountService("rclone-not-started.exe");
        var (form, mount, _) = Running(service);
        ((HashSet<string>)Get(form, "detachedMountIds")!).Add(mount.Id);
        using var menu = new ContextMenuStrip();
        Set(form, "trayMenu", menu);

        Call(form, "TrayMenu_Opening", null, new System.ComponentModel.CancelEventArgs());

        var entry = menu.Items.OfType<ToolStripMenuItem>().Single(i => i.HasDropDownItems);
        Assert.EndsWith("(Not responding)", entry.Text);
        Assert.Equal(new[] { "Reconnect now", "Disconnect" }, entry.DropDownItems.Cast<ToolStripItem>().Select(s => s.Text));
    });

    [Fact]
    public void TrayIcon_HasADot_WhileADriveNeedsAttention() => Sta(() =>
    {
        var drive = Drive(Letters[0]);
        var form = Page(drive);
        using var tray = new NotifyIcon(); // never made visible
        Set(form, "trayIcon", tray);
        var size = SystemInformation.SmallIconSize.Width;

        drive.MountFailed = true;
        Call(form, "RefreshDrives");

        Assert.Same(AppIcon.Attention(size), tray.Icon);
        Assert.Equal("RcloneMount - 1 drive needs attention", tray.Text);
        using (var dotted = tray.Icon!.ToBitmap())
            Assert.Equal(Theme.TrayAttention.ToArgb(), dotted.GetPixel(size * 3 / 4, size * 3 / 4).ToArgb());

        drive.MountFailed = false;
        Call(form, "RefreshDrives");

        Assert.Same(AppIcon.Get(size), tray.Icon);
        Assert.Equal("RcloneMount", tray.Text);

        // On the way out the icon is already gone; a late refresh must leave it alone.
        tray.Dispose();
        Set(form, "shutdownComplete", true);
        drive.MountFailed = true;
        Call(form, "RefreshDrives");
    });

    // The side bar and the Drives page on a shown window off the screen.
    private static Form Navigated(MainForm form)
    {
        var nav = new Panel { Dock = DockStyle.Left, Width = LayoutMetrics.NavWidth };
        var content = new Panel { Location = new Point(LayoutMetrics.NavWidth, 0), Size = new Size(LayoutMetrics.TabHostWidth, 532) };
        Call(form, "BuildNavigation", nav, content);
        Call(form, "BuildDrivesPage", Entry(form, AppPage.Drives).Page);
        Call(form, "ShowPage", AppPage.Drives);
        var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
            ClientSize = new Size(LayoutMetrics.NavWidth + LayoutMetrics.TabHostWidth, 532),
        };
        window.Controls.Add(content);
        window.Controls.Add(nav);
        window.Show();
        Call(form, "RefreshDrives");
        return window;
    }

    private static (Panel Page, Button Item) Entry(MainForm form, AppPage page) =>
        ((Dictionary<AppPage, (Panel Page, Button Item)>)Get(form, "pages")!)[page];

    private static NavButton Item(MainForm form, AppPage page) => (NavButton)Entry(form, page).Item;

    private static (string, string, NavTone, string?) Said(NavButton item) =>
        (item.Text, item.BadgeShown, item.Tone, item.AccessibleName);

    private static void AssertOnly(MainForm form, AppPage page)
    {
        var shown = Entry(form, page).Page;
        Assert.Same(shown, Assert.Single(shown.Parent!.Controls.Cast<Control>(), c => c.Visible));
    }

    private static bool Shortcut(MainForm form, Keys keys) =>
        (bool)typeof(MainForm).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { new Message(), keys })!;

    private static Mount Drive(string letter, string remote = "r", bool failed = false) =>
        new() { RemoteName = remote, DriveLetter = letter, MountFailed = failed };

    private static MainForm Page(params Mount[] drives)
    {
        var form = Shell();
        ((List<Mount>)Get(form, "mounts")!).AddRange(drives);
        BuildPage(form);
        return form;
    }

    private static void BuildPage(MainForm form)
    {
        Call(form, "BuildDrivesPage", new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 532) });
        Call(form, "RefreshDrives");
    }

    // One running drive (a stand-in process whose rclone does not answer, so an unmount asks first), and
    // everything a mount needs: a wrong second mount then runs on and times out instead of stopping at a message box.
    private static (MainForm Form, Mount Mount, List<string> Logged) Running(RcloneMountService service)
    {
        var form = Shell();
        var mount = Drive(Letters[0]);
        ((List<Mount>)Get(form, "mounts")!).Add(mount);
        Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        var log = new ActivityLog();
        var logged = new List<string>();
        log.Appended += e => logged.Add(e.Message);
        Set(form, "activityLog", log);
        Call(form, "BuildMountsTab", new Panel());
        Set(form, "detachedMountIds", new HashSet<string>());
        Set(form, "configuredDriveLetters", new Dictionary<string, string>());
        Set(form, "winFspInfo", RuntimeHelpers.GetUninitializedObject(Field("winFspInfo").FieldType));
        CliMountTests.PretendMounted(service, mount);
        Set(form, "mountService", service);
        return (form, mount, logged);
    }

    private static IDictionary Processes(RcloneMountService service) => (IDictionary)typeof(RcloneMountService)
        .GetField("processes", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service)!;

    // Runs body and answers every pending-uploads prompt it raises with Cancel. Returns how many there were.
    private static int CancelPrompts(Action body, Action? whilePrompted = null)
    {
        var prompts = 0;
        void Cancel(object? sender, EventArgs e)
        {
            foreach (var prompt in Application.OpenForms.OfType<PendingUploadsDialog>()
                         .Where(p => p.Visible && p.DialogResult == DialogResult.None).ToList())
            {
                prompts++;
                var then = whilePrompted;
                whilePrompted = null;
                then?.Invoke();
                prompt.DialogResult = DialogResult.Cancel;
            }
        }
        Application.Idle += Cancel;
        try { body(); }
        finally { Application.Idle -= Cancel; }
        return prompts;
    }

    private static FieldInfo Field(string name) => typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;

    // The page on a shown window off the screen, so rows can take the focus.
    private static Form Window(MainForm form)
    {
        var page = ((Control)Get(form, "driveList")!).Parent!;
        var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
            ClientSize = page.Size,
        };
        page.Dock = DockStyle.Fill;
        window.Controls.Add(page);
        window.Show();
        return window;
    }

    private static FlowLayoutPanel List(MainForm form) => (FlowLayoutPanel)Get(form, "driveList")!;

    private static DriveRow[] Rows(MainForm form) => List(form).Controls.OfType<DriveRow>().Where(r => r.Visible).ToArray();

    // What the list shows, top down: header texts and the rows' drive letters.
    private static string[] Shown(MainForm form) => List(form).Controls.Cast<Control>().Where(c => c.Visible)
        .Select(c => c is DriveRow r ? r.Mount.DriveLetter : c.Text).ToArray();

    private static void Press(DriveRow row, Keys key) =>
        typeof(DriveRow).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(row, new object[] { new KeyEventArgs(key) });
}

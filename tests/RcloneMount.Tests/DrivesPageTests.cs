using System.Collections;
using System.Drawing;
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

        var prompts = CancelPrompts(() => Call(form, "RunDriveActionAsync", mount, DriveAction.Reconnect));

        Assert.Equal(1, prompts);
        Assert.True(service.IsMounted(mount));
        Assert.Same(process, Processes(service)[mount.Id]);
        Assert.DoesNotContain(logged, m => m.StartsWith("Mounting"));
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
        Assert.DoesNotContain(logged, m => m.StartsWith("Mounting"));

        // Free again once it has finished.
        Assert.Equal(1, CancelPrompts(() => Call(form, "RunDriveActionAsync", mount, DriveAction.Disconnect)));
    });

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

using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))] // some actions save settings
public class JobsPageTests
{
    private static TransferJob Job(string id, string name, string schedule = "", string? last = null, string remote = "r") => new()
    {
        Id = id, Name = name, Operation = "Copy", SourceRemote = remote, SourcePath = "s", DestRemote = "b", DestPath = "d",
        Schedule = schedule, LastResultKind = last, LastRunUtc = last is null ? null : DateTime.UtcNow.AddHours(-2),
    };

    private static JobQueueService Queue() => new(new RcloneJobService("unused.exe")) { MaxConcurrent = 0 };

    private static MainForm Page(params TransferJob[] jobs)
    {
        var form = Shell();
        ((List<TransferJob>)Get(form, "jobs")!).AddRange(jobs);
        Call(form, "BuildJobsTab", new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 532) });
        return form;
    }

    private static FlowLayoutPanel List(MainForm form) => (FlowLayoutPanel)Get(form, "jobsFlow")!;
    private static JobRow[] Rows(MainForm form) => List(form).Controls.OfType<JobRow>().ToArray();

    // What the list shows, top down: header texts and the cards' names.
    private static string[] Shown(MainForm form) => List(form).Controls.Cast<Control>().Where(c => c.Visible && c is JobRow or Label)
        .Select(c => c is JobRow r ? r.Job.Name : c.Text).ToArray();

    private static string Summary(MainForm form) => ((Label)Get(form, "jobsSummary")!).Text;

    private static Form Window(MainForm form)
    {
        var page = List(form).Parent!;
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

    [Fact]
    public void Jobs_AreGrouped_ProblemsFirst_AndCounted() => Sta(() =>
    {
        var form = Shell();
        var queue = Queue();
        Set(form, "jobQueue", queue);
        queue.Enqueue(new JobSpec(), "going", "run").State = JobRunState.Running;
        ((List<TransferJob>)Get(form, "jobs")!).AddRange(new[]
        {
            Job("m", "manual"), Job("s", "scheduled", "daily 02:00"), Job("run", "going"),
            Job("f", "failed", last: "Failed (exit 3)"), Job("g", "gone", remote: "<deleted> x"),
        });
        Call(form, "BuildJobsTab", new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 532) });

        Assert.Equal(new[]
        {
            "Needs attention  2", "failed", "gone", "Running now  1", "going", "Scheduled  1", "scheduled", "Manual  1", "manual",
        }, Shown(form));
        Assert.Equal("5 jobs · 1 running · 1 failed", Summary(form));
    });

    [Fact]
    public void AnEmptyPage_SaysWhatAJobIs_AndOffersTheFirstOne() => Sta(() =>
    {
        var form = Page();

        Assert.Equal("0 jobs · 0 running · 0 failed", Summary(form));
        var empty = Assert.Single(List(form).Controls.OfType<Label>(), l => l.Visible);
        Assert.StartsWith("No jobs yet.", empty.Text);
        var button = Assert.Single(List(form).Controls.OfType<GlyphButton>(), b => b.Visible);
        Assert.Equal("New job", button.Text);
    });

    [Fact]
    public void ACardThatChangesGroup_IsTheSameControl_AndKeepsFocus() => Sta(() =>
    {
        var job = Job("a", "backup");
        var form = Page(job, Job("b", "other"));
        using var window = Window(form);
        var row = Rows(form).Single(r => r.Job == job);
        row.Focus();
        Assert.True(row.Focused);

        job.LastRunUtc = DateTime.UtcNow;
        job.LastResultKind = "Failed (exit 1)";
        Call(form, "RefreshJobsList");

        Assert.Equal(new[] { "Needs attention  1", "backup", "Manual  1", "other" }, Shown(form));
        Assert.Same(row, Rows(form).Single(r => r.Job == job));
        Assert.True(row.Focused);
        Assert.Equal(new[] { true }, Rows(form).Where(r => r.TabStop).Select(r => r == row)); // one Tab stop
    });

    [Fact]
    public void ARunningJob_ShowsStop_AndStopCancelsItsRun() => Sta(() =>
    {
        var job = Job("a", "backup");
        var form = Page(job);
        var queue = Queue();
        Set(form, "jobQueue", queue);
        var run = queue.Enqueue(new JobSpec(), "backup", "a");
        var other = queue.Enqueue(new JobSpec(), "other", "b");
        Call(form, "ArrangeJobs");
        var row = Rows(form).Single();
        Assert.Equal("Cancel", row.PrimaryButton.Text); // waiting: the queue is paused here

        row.PrimaryButton.PerformClick();
        Finish(null);

        Assert.Equal(JobRunState.Cancelled, run.State);
        Assert.Equal(JobRunState.Queued, other.State);
    });

    [Fact]
    public void TheKeys_RunEditAndRemove_AndOpenTheMenu() => Sta(() =>
    {
        var job = Job("a", "backup", last: "Failed (exit 1)");
        using var row = new JobRow(); // on its own: the page's handlers would open the real dialogs
        row.Bind(job, JobListModel.Describe(job, null, null, DateTimeOffset.Now));
        var raised = new List<string>();
        row.ActionRequested += (_, a) => raised.Add(a.ToString());
        row.MenuRequested += (_, _) => raised.Add("Menu");

        foreach (var key in new[] { Keys.Enter, Keys.Delete, Keys.Apps, Keys.Shift | Keys.F10 })
            typeof(JobRow).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(row, new object[] { new KeyEventArgs(key) });

        Assert.Equal(new[] { "Run", "Remove", "Menu", "Menu" }, raised);
    });

    [Fact]
    public void ACard_SaysNameStateScheduleAndResult_ToScreenReaders() => Sta(() =>
    {
        var job = Job("a", "backup", "every 6h", "Failed (exit 1)");
        job.LastScheduledFireUtc = DateTime.UtcNow.AddHours(-1);
        var form = Page(job);
        var row = Rows(form).Single();

        Assert.StartsWith("backup, Failed, every 6 hours · next in 5 h, ", row.AccessibleName);
        Assert.Contains("Failed (exit 1), 2 h ago", row.AccessibleName);
        Assert.Equal("Run backup", row.PrimaryButton.AccessibleName);
        Assert.Equal("Edit backup", row.EditButton.AccessibleName);
        Assert.Equal("More actions for backup", row.MoreButton.AccessibleName);
    });

    [Fact]
    public void AJobWithAMissingAccount_HasEditAsItsOnlyActionButton() => Sta(() =>
    {
        var form = Page(Job("a", "backup", remote: "<deleted> x"));
        var row = Rows(form).Single();

        Assert.Equal("Edit…", row.PrimaryButton.Text);
        Assert.False(row.EditButton.Visible);
    });

    [Fact]
    public void Menu_HasIcons_OffersTheOutputOnlyAfterARun_AndRemoveIsCritical() => Sta(() =>
    {
        var job = Job("a", "backup");
        var form = Page(job);
        ContextMenuStrip Build() => (ContextMenuStrip)typeof(MainForm).GetMethod("BuildJobMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { Rows(form).Single() })!;

        using (var menu = Build())
        {
            Assert.IsType<ThemedMenuRenderer>(menu.Renderer);
            var items = menu.Items.OfType<ToolStripMenuItem>().ToArray();
            Assert.All(items, i => Assert.IsType<MenuIcon>(i.Tag));
            Assert.Equal(new[] { "Duplicate", "Remove job…" }, items.Select(i => i.Text)); // no schedule: nothing to pause
            Assert.Equal(new[] { "Remove job…" }, items.Where(i => ((MenuIcon)i.Tag!).Critical).Select(i => i.Text));
        }

        job.LastRunUtc = DateTime.UtcNow;
        job.LastResultKind = "Success";
        using var after = Build();
        Assert.Contains("Show last output", after.Items.OfType<ToolStripMenuItem>().Select(i => i.Text));
    });

    [Fact]
    public void Duplicate_MakesAFreshCopy_ThatDoesNotCatchUpAMissedSlot() => Sta(() =>
    {
        var job = Job("a", "backup", "daily 02:00", "Failed (exit 1)");
        job.InFlight = true;
        job.HardDelete = true; // chosen, and asked about, when the job was saved
        var form = Page(job);
        using var menu = (ContextMenuStrip)typeof(MainForm).GetMethod("BuildJobMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { Rows(form).Single() })!;

        menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Duplicate").PerformClick();
        Finish(null);

        var jobs = (List<TransferJob>)Get(form, "jobs")!;
        var copy = Assert.Single(jobs, j => j.Id != "a");
        Assert.Equal(("backup copy", "daily 02:00", "d", true), (copy.Name, copy.Schedule, copy.DestPath, copy.HardDelete));
        Assert.Equal((null, null, false), (copy.LastRunUtc, copy.LastResultKind, copy.InFlight));
        Assert.True(copy.LastScheduledFireUtc > DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal(2, Rows(form).Length);
        Assert.Equal("2 jobs · 0 running · 1 failed", Summary(form));
    });

    [Fact]
    public void Remove_StillAsks_AndTheListFollows() => Sta(() =>
    {
        var form = Page(Job("a", "backup"), Job("b", "other"));
        var asked = "";
        Set(form, "confirmJobDelete", new Func<string, DialogResult>(m => { asked = m; return DialogResult.Yes; }));
        using var menu = (ContextMenuStrip)typeof(MainForm).GetMethod("BuildJobMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { Rows(form).Single(r => r.Job.Id == "a") })!;

        menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "Remove job…").PerformClick();
        PumpUntil(() => Rows(form).Length == 1); // the click starts an async action: the list follows after the save
        Finish(null);

        Assert.Contains("backup", asked);
        Assert.Equal(new[] { "Manual  1", "other" }, Shown(form));
    });

    [Fact]
    public void PauseAndResume_MoveTheCard_SaveTheChoice_AndResumeDoesNotCatchUp() => Sta(() =>
    {
        var job = Job("a", "backup", "daily 00:00");
        job.LastScheduledFireUtc = DateTime.UtcNow.AddDays(-3); // its slot has passed: due now
        var form = Page(job, Job("b", "other"));
        ContextMenuStrip Build() => (ContextMenuStrip)typeof(MainForm).GetMethod("BuildJobMenu", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(form, new object[] { Rows(form).Single(r => r.Job.Id == "a") })!;
        static string[] Texts(ContextMenuStrip m) => m.Items.OfType<ToolStripMenuItem>().Select(i => i.Text!).ToArray();

        using (var menu = Build())
        {
            Assert.Equal(new[] { "Pause schedule", "Duplicate", "Remove job…" }, Texts(menu));
            menu.Items.OfType<ToolStripMenuItem>().First().PerformClick();
        }
        Finish(null);

        Assert.True(job.SchedulePaused);
        Assert.Equal(new[] { "Paused  1", "backup", "Manual  1", "other" }, Shown(form));
        Assert.Equal("2 jobs · 0 running · 0 failed · 1 paused", Summary(form));
        Assert.EndsWith("· Paused", Rows(form).Single(r => r.Job == job).State.Schedule);
        using (var menu = Build())
        {
            Assert.Equal("Resume schedule", Texts(menu)[0]);
            menu.Items.OfType<ToolStripMenuItem>().First().PerformClick();
        }
        Finish(null);

        Assert.False(job.SchedulePaused);
        Assert.Equal(new[] { "Scheduled  1", "backup", "Manual  1", "other" }, Shown(form));
        Assert.True(Schedule.NextRunOf(job, DateTimeOffset.Now) > DateTimeOffset.Now); // the missed slot is not run
        Assert.Equal("2 jobs · 0 running · 0 failed", Summary(form));
    });

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void TheScheduler_NeverFiresAPausedJob(bool paused, int runs) => Sta(() =>
    {
        var form = Shell();
        Set(form, "jobService", new RcloneJobService(Path.Combine(TestIsolation.Dir, "no-rclone.exe")));
        var queue = Queue();
        Set(form, "jobQueue", queue);
        Set(form, "scheduledInFlight", new HashSet<string>()); // field initializers did not run
        Set(form, "invalidScheduleWarned", new HashSet<string>());
        Set(form, "activityLog", new ActivityLog());
        var job = Job("a", "backup", "daily 00:00");
        job.LastScheduledFireUtc = DateTime.UtcNow.AddDays(-3); // due now
        job.SchedulePaused = paused;
        ((List<TransferJob>)Get(form, "jobs")!).Add(job);

        Call(form, "SchedulerTick");

        Assert.Equal(runs, queue.Snapshot().Count);
        if (paused) Assert.True(job.LastScheduledFireUtc < DateTime.UtcNow.AddDays(-2)); // no time was counted as missed
    });

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void ACard_IsPaintedInTheTheme_AndNothingClips(ThemeMode mode) => Sta(() =>
    {
        var before = Theme.Mode;
        try
        {
            Theme.SetMode(mode);
            var form = Page(Job("a", new string('n', 200), "daily 02:00", "Failed (exit 3)"));
            var row = Rows(form).Single();
            row.Width = 700;
            row.PerformLayout();
            using var bitmap = new Bitmap(row.Width, row.Height);
            row.DrawToBitmap(bitmap, new Rectangle(Point.Empty, row.Size));

            Assert.Equal(row.BackColor.ToArgb(), bitmap.GetPixel(row.Width / 2, row.Height - 3).ToArgb());
            Assert.All(new Control[] { row.PrimaryButton, row.EditButton, row.MoreButton },
                b => Assert.True(b.Bottom <= row.Height && b.Right <= row.Width && b.Left >= 0, b.Text));
            Assert.True(row.PrimaryButton.Right <= row.EditButton.Left && row.EditButton.Right <= row.MoreButton.Left);
        }
        finally { Theme.SetMode(before); }
    });
}

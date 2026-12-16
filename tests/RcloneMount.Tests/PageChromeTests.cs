using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// Layout shared by the pages: queue height, right edges, row buttons, the status strip and failure wording.
[Collection(nameof(SharedStatics))]
public class PageChromeTests
{
    // The page area of the 1288x640 window.
    private static readonly Size PageSize = new(LayoutMetrics.TabHostWidth, 578);

    private static (MainForm Form, Panel Tab, JobQueueService Queue) Shelled()
    {
        var form = Shell();
        var queue = new JobQueueService(new RcloneJobService("unused.exe")) { MaxConcurrent = 0 };
        Set(form, "jobQueue", queue);
        Set(form, "jobService", new RcloneJobService("unused.exe"));
        Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "mega" } });
        return (form, new Panel { Dock = DockStyle.Fill }, queue);
    }

    private static Form Show(Control page)
    {
        var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
            ClientSize = PageSize,
        };
        window.Controls.Add(page);
        window.Show();
        Application.DoEvents();
        return window;
    }

    private static JobRun Add(JobQueueService queue, string name, JobRunState state)
    {
        var run = queue.Enqueue(new JobSpec { SourceRemote = "r", SourcePath = "a", DestRemote = "r", DestPath = "b" }, name, "", false);
        run.State = state;
        if (state == JobRunState.Running)
        {
            run.StartedUtc = DateTime.UtcNow.AddMinutes(-4);
            run.Progress = new JobProgress { BytesTransferred = 1024, TotalBytes = 2048 };
        }
        if (run.IsTerminal) (run.FinishedUtc, run.Outcome, run.LastError) = (DateTime.UtcNow, "Failed (exit 1)", "Failed to copy: denied");
        return run;
    }

    [Fact]
    public void Transfers_ShowsEveryCardWhole_AndKeepsThreeHistoryRows() => Sta(() =>
    {
        var (form, tab, queue) = Shelled();
        Call(form, "BuildTransfersTab", tab);
        using var window = Show(tab);
        var history = (List<TransferHistoryEntry>)Get(form, "transferHistory")!;
        for (var i = 0; i < 8; i++) history.Add(new() { FileName = $"f{i}", CompletedAtUtc = DateTime.UtcNow });
        Call(form, "RefreshTransferHistoryList");
        var flow = (FlowLayoutPanel)Get(form, "queueFlow")!;
        var files = (ListBox)Get(form, "historyList")!;
        void Whole()
        {
            Application.DoEvents();
            // ClientSize, not VerticalScroll.Visible: that one can lag behind the bar on screen.
            Assert.True(flow.ClientSize.Width == flow.Width, $"the queue scrolls at {flow.Height} px");
            Assert.All(flow.Controls.Cast<Control>(), c => Assert.True(c.Top >= 0 && c.Bottom <= flow.ClientSize.Height, $"{c.Bounds} in {flow.Height}"));
        }
        void RowsKept() => Assert.True(files.Height >= 3 * files.ItemHeight, $"history has {files.Height} px, rows are {files.ItemHeight}");

        Add(queue, "broken", JobRunState.Failed);
        var running = Add(queue, "running", JobRunState.Running);
        Set(form, "lastTransfers", new[] { new TransferInfo { FileName = "up.bin", RemoteName = "r", DriveLetter = "G:", IsUpload = true, TotalBytes = 10 } });
        var waiting = Add(queue, "waiting", JobRunState.Queued);
        Call(form, "RefreshActiveList");
        Whole();
        RowsKept();

        var more = Enumerable.Range(0, 8).Select(i => Add(queue, $"more {i}", JobRunState.Queued)).ToList();
        Call(form, "RefreshActiveList");
        Application.DoEvents();
        Assert.True(flow.ClientSize.Width < flow.Width);
        RowsKept();
        Assert.All(flow.Controls.Cast<Control>(), c => Assert.True(c.Bottom <= flow.ClientSize.Height || c.Top >= flow.ClientSize.Height, $"{c.Text} {c.Bounds} cut at {flow.Height}"));

        foreach (var run in more) queue.Cancel(run.Id);
        foreach (var run in more) queue.Remove(run.Id);
        queue.Cancel(waiting.Id);
        queue.Remove(waiting.Id);
        Call(form, "RefreshActiveList");
        Whole();
        RowsKept();

        // The Files list of the running job opens and closes: the cards grow, the table keeps its rows.
        var before = ((Control)Get(form, "queueHost")!).Height;
        var card = flow.Controls.OfType<QueueRow>().Single(c => c.Run.Id == running.Id);
        var button = card.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Single(b => b.Text == "Files ▾");
        button.PerformClick();
        Application.DoEvents();
        Assert.True(((Control)Get(form, "queueHost")!).Height > before);
        RowsKept();
        button.PerformClick();
        Application.DoEvents();
        Assert.Equal(before, ((Control)Get(form, "queueHost")!).Height);
        Whole();
    });

    [Theory]
    [InlineData("BuildDrivesPage", "driveList")]
    [InlineData("BuildJobsTab", "jobsFlow")]
    [InlineData("BuildTransfersTab", "queueFlow")]
    public void HeaderAndCards_ShareOneRightEdge(string build, string list) => Sta(() =>
    {
        var (form, page, queue) = Shelled();
        ((List<Mount>)Get(form, "mounts")!).Add(new Mount { RemoteName = "r", DriveLetter = "R:" });
        ((List<TransferJob>)Get(form, "jobs")!).Add(new TransferJob { Id = "a", Name = "n", SourceRemote = "r", DestRemote = "r" });
        Call(form, build, page);
        using var window = Show(page);
        Add(queue, "broken", JobRunState.Failed);
        if (build == "BuildDrivesPage") Call(form, "RefreshDrives");
        if (build == "BuildTransfersTab") Call(form, "RefreshActiveList");
        Application.DoEvents();

        int Edge(Control c) => page.PointToClient(c.Parent!.PointToScreen(new Point(c.Right, 0))).X;
        var flow = (Control)Get(form, list)!;
        var card = flow.Controls.OfType<UserControl>().First();
        var header = page.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Top && p.Controls.Count > 1);
        var rightmost = header.Controls.Cast<Control>().MaxBy(c => c.Right)!;

        Assert.Equal(Edge(card), Edge(rightmost));
        if (build == "BuildDrivesPage")
        {
            var notice = (Control)Get(form, "driveKeyNotice")!;
            Assert.Equal(header.Bottom, flow.Top); // a hidden notice takes no room
            Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "drive" } });
            Call(form, "RefreshDrives");
            Application.DoEvents();
            Assert.True(notice.Visible);
            Assert.Equal(Edge(card), Edge(notice));
            Assert.Equal((header.Bottom, notice.Parent!.Bottom, notice.Height), (notice.Parent.Top, flow.Top, notice.Parent.Height));
        }
        if (build == "BuildTransfersTab") Assert.Equal(Edge(card), Edge((Control)Get(form, "historyHeader")!));
    });

    [Fact]
    public void JobCardButtons_AreQuiet_AndOnlyNewJobIsFilled() => Sta(() =>
    {
        var (form, page, queue) = Shelled();
        ((List<TransferJob>)Get(form, "jobs")!).AddRange(new[] { "a", "b" }.Select(id => new TransferJob { Id = id, Name = id, SourceRemote = "r", DestRemote = "r" }));
        queue.Enqueue(new JobSpec(), "a", "a").State = JobRunState.Running; // a Stop button
        Call(form, "BuildJobsTab", page);
        using var host = page;

        var rows = ((Control)Get(form, "jobsFlow")!).Controls.OfType<JobRow>().ToList();
        Assert.All(rows.SelectMany(r => r.Controls.OfType<GlyphButton>()), b => Assert.False(b.Primary, b.Text));
        Assert.True(((GlyphButton)Get(form, "btnAddJob")!).Primary);
    });

    [Fact]
    public void StatusStrip_HoldsQuit_AndLeavesTheDriveCountToTheDrivesPage() => Sta(() =>
    {
        var form = Shell();
        using var nav = new Panel();
        using var content = new Panel();
        Call(form, "BuildNavigation", nav, content);
        Call(form, "ShowPage", AppPage.Drives);
        Call(form, "BuildStatusStrip", 180);
        var status = (Label)Get(form, "lblStatus")!;

        var quit = Assert.Single(status.Controls.OfType<Button>());
        Assert.Equal("Quit", quit.Text);
        Assert.Equal(status.Width, quit.Right);
        Assert.Equal(status.BackColor, quit.BackColor);
        Assert.Equal(LayoutMetrics.TabHostWidth, status.Width);

        Call(form, "UpdateStatusBar");
        Assert.Equal("", status.Text);
        Call(form, "ShowPage", AppPage.Jobs);
        Assert.Equal("No drives yet", status.Text);
    });

    [Theory]
    [InlineData("Failed (exit 1)", "Failed to copy: denied", "Failed to copy (exit 1) — denied", "Failed to copy (exit 1), 2 h ago: denied")]
    [InlineData("Failed (exit 3)", "directory not found", "Failed (exit 3) — directory not found", "Failed (exit 3), 2 h ago: directory not found")]
    [InlineData("Failed (exit 1)", "2026/12/14 10:00:00 NOTICE: Failed to copy: denied", "Failed to copy (exit 1) — denied", "Failed to copy (exit 1), 2 h ago: denied")]
    [InlineData("Failed to start", "Failed to launch rclone job.", "Failed to launch rclone job.", "Failed to launch rclone job., 2 h ago")]
    public void AFailure_SaysFailedOnce(string outcome, string error, string card, string jobLine) => Sta(() =>
    {
        using var row = new QueueRow();
        row.Bind(new JobRun { DisplayName = "b", State = JobRunState.Failed, Outcome = outcome, LastError = error });
        Assert.Contains(row.Controls.OfType<Label>(), l => l.Text == card);

        var job = new TransferJob { Id = "a", Name = "b", LastResultKind = outcome, LastRunUtc = DateTime.UtcNow.AddHours(-2) };
        Assert.Equal(jobLine, JobListModel.Describe(job, null, error, DateTimeOffset.Now).Result);
    });

    [Theory]
    [InlineData("Failed to copy: denied", "f, upload, 1.0 KB, 00:00, Failed to copy: denied")]
    [InlineData("quota", "f, upload, 1.0 KB, 00:00, failed: quota")]
    public void AFailedFile_SaysFailedOnce_InHistory(string error, string spoken) => Sta(() =>
    {
        var at = DateTime.Today.ToUniversalTime();
        var entry = new TransferHistoryEntry { FileName = "f", Direction = "up", SizeBytes = 1024, Error = error, CompletedAtUtc = at };
        var text = (string)typeof(MainForm).GetMethod("DescribeHistoryEntry", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object[] { entry })!;
        Assert.Equal(spoken, text);
    });
}

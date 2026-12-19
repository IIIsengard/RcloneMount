using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))]
public class TransferActivityTests
{
    private const string Stamp = "2026/01/01 00:00:00 ";

    [Fact]
    public void InfoOpRe_ReadsAMultiThreadCopy()
    {
        var m = RcloneJobService.InfoOpRe.Match(Stamp + "INFO  : big.bin: Multi-thread Copied (new)");

        Assert.True(m.Success);
        Assert.Equal(("big.bin", "Copied"), (m.Groups["name"].Value, m.Groups["verb"].Value));
    }

    [Fact]
    public void ParseStats_ReadsTheFilesMovingAndChecking_AndTheDeletes()
    {
        var p = RcloneJobService.ParseStats(
            """{"bytes":5,"deletes":3,"transferring":[{"name":"a/b.jpg","percentage":62},{"name":"c.jpg"}],"checking":["d.txt"]}""");

        Assert.Equal(new[] { ("a/b.jpg", 62), ("c.jpg", 0) }, p.Transferring);
        Assert.Equal(new[] { "d.txt" }, p.Checking);
        Assert.Equal((3, "a/b.jpg", 3), (p.Deletes, p.CurrentFile, p.TransferringCount));
    }

    [Fact]
    public async Task RunAsync_CollectsWhatWasDoneAndWhatADryRunWouldDo()
    {
        var dir = Directory.CreateTempSubdirectory("rm-fake-").FullName;
        var exe = Path.Combine(dir, "rclone.cmd");
        File.WriteAllText(exe, "@echo off\r\n"
            + $"echo {Stamp}INFO  : one.txt: Copied (new)>&2\r\n"
            + $"echo {Stamp}INFO  : two.txt: Deleted>&2\r\n"
            + $"echo {Stamp}NOTICE: three.txt: Skipped delete as --dry-run is set>&2\r\n"
            + "exit /b 0\r\n");
        var activity = new RunActivity();

        await new RcloneJobService(exe).RunAsync(
            new JobSpec { SourcePath = @"C:\src", DestPath = @"C:\dst", DryRun = true },
            new Progress<JobProgress>(), CancellationToken.None, activity: activity);

        Assert.Equal(new[] { new FileAction("Deleted", "two.txt"), new FileAction("Copied", "one.txt") }, activity.Recent); // newest first
        Assert.Equal(new[] { new FileAction("delete", "three.txt") }, activity.Planned);
    }

    [Fact]
    public void RunActivity_IsBounded_ButCountsEveryPlannedAction()
    {
        var activity = new RunActivity();
        for (var i = 0; i < RunActivity.PlannedCap + 5; i++)
        {
            activity.Done("Copied", "f" + i);
            activity.Plan("copy", "f" + i);
        }

        Assert.Equal(RunActivity.RecentCap, activity.Recent.Count);
        Assert.Equal("f" + (RunActivity.PlannedCap + 4), activity.Recent[0].Path);
        Assert.Equal(RunActivity.PlannedCap, activity.Planned.Count);
        Assert.Equal(RunActivity.PlannedCap + 5, activity.PlannedTotal);
    }

    // Deletes are what a preview is checked for: listed first, and never pushed out by the copies.
    [Fact]
    public void RunActivity_ListsPlannedDeletesFirst_EvenPastTheCap()
    {
        var activity = new RunActivity();
        for (var i = 0; i < RunActivity.PlannedCap; i++) activity.Plan("copy", "f" + i);
        activity.Plan("delete", "gone");

        Assert.Equal(new FileAction("delete", "gone"), activity.Planned[0]);
        Assert.Equal((1, RunActivity.PlannedCap + 1), (activity.PlannedDeletes, activity.PlannedTotal));
    }

    // Retry and Run for real start the same spec again, so its filter list must still be there.
    [Fact]
    public async Task AFilterFile_OutlivesTheRun_AndTheSameFiltersReuseIt()
    {
        var rules = new FilterRules { PatternsText = "*.tmp\n# " + Guid.NewGuid() };
        var (args, file) = rules.EmitArgs();
        var dir = Directory.CreateTempSubdirectory("rm-fake-").FullName;
        var exe = Path.Combine(dir, "rclone.cmd");
        File.WriteAllText(exe, "@echo off\r\nexit /b 0\r\n");

        await new RcloneJobService(exe).RunAsync(new JobSpec { SourcePath = "a", DestPath = "b", ExtraArgs = args },
            new Progress<JobProgress>(), CancellationToken.None);

        Assert.True(File.Exists(file));
        Assert.Equal(file, rules.EmitArgs().TempFilterFile);
        Assert.Equal("- *.tmp", File.ReadLines(file!).First());
        File.Delete(file!);
    }

    private static JobQueueService IdleQueue() => new(new RcloneJobService("unused.exe")) { MaxConcurrent = 0 };

    private static JobRun Preview(JobQueueService queue, TransferOperation op = TransferOperation.Copy)
    {
        var run = queue.Enqueue(new JobSpec { Operation = op, SourcePath = @"C:\src", DestRemote = "r", DestPath = "b", DryRun = true }, "photos", "job1");
        run.State = JobRunState.Completed;
        run.FinishedUtc = DateTime.UtcNow;
        return run;
    }

    [Fact]
    public void RunForReal_QueuesTheSameJobWithoutDryRun_Once()
    {
        var queue = IdleQueue();
        var preview = Preview(queue);

        var asked = new[] { "--mega-hard-delete" };
        var real = queue.RunForReal(preview.Id, asked);

        Assert.NotNull(real);
        Assert.Equal(preview.Spec with { DryRun = false, HardDeleteAsked = asked }, real!.Spec);
        Assert.Equal(("photos", "job1"), (real.DisplayName, real.JobId));
        Assert.True(preview.RanForReal);
        Assert.Null(queue.RunForReal(preview.Id, Array.Empty<string>())); // a second click starts nothing
        Assert.Null(queue.RunForReal(real.Id, Array.Empty<string>()));    // not a preview
    }

    [Fact]
    public void RunForReal_RefusesAFailedPreview_AndADeletedJobs()
    {
        var queue = IdleQueue();
        var failed = Preview(queue);
        failed.State = JobRunState.Failed;
        var orphan = Preview(queue);
        queue.CancelJob("job1");

        Assert.Null(queue.RunForReal(failed.Id, Array.Empty<string>()));
        Assert.Null(queue.RunForReal(orphan.Id, Array.Empty<string>()));
    }

    private static IEnumerable<T> All<T>(Control root) where T : Control =>
        root.Controls.Cast<Control>().SelectMany(c => All<T>(c).Concat(c is T t ? new[] { t } : Array.Empty<T>()));

    // Controls inside a hidden parent report Visible false, so read the lists only off the open card.
    private static string[] Lines(QueueRow row) => All<ListBox>(row).Single().Items.Cast<string>().ToArray();

    private static Button? Named(QueueRow row, string text) => All<Button>(row).SingleOrDefault(b => b.Text == text);

    [Fact]
    public void RunningCard_OpensToShowWhatIsMovingAndWhatJustFinished() => Sta(() =>
    {
        var run = new JobRun
        {
            DisplayName = "photos", State = JobRunState.Running, StartedUtc = DateTime.UtcNow,
            Spec = new JobSpec { SourcePath = @"C:\p", DestRemote = "r" },
            Progress = new JobProgress { Transferring = new[] { ("new.jpg", 62) }, Checking = new[] { "c.jpg" }, Deletes = 12 },
        };
        run.Activity.Done("Deleted", "old.jpg");
        run.Activity.Done("Copied", "done.jpg");
        using var row = new QueueRow { Width = 700 };
        row.Bind(run);
        var closed = row.Height;
        var toggles = 0;
        row.ExpandedChanged += (_, _) => toggles++;

        Named(row, "Files ▾")!.PerformClick();
        using var host = new Form { ShowInTaskbar = false };
        host.Controls.Add(row);
        host.Show();
        Named(row, "Files ▴")!.PerformClick();
        Named(row, "Files ▾")!.PerformClick();

        Assert.Equal(new[] { "↑ new.jpg  ·  62%", "… c.jpg  ·  checking", "12 files deleted so far", "✓ done.jpg  ·  uploaded", "✕ old.jpg  ·  deleted" }, Lines(row));
        Assert.True(row.Height > closed);
        Assert.Equal(3, toggles);
    });

    [Fact]
    public void FinishedPreview_IsOpen_ListsWhatItWouldDo_AndOffersToRunIt() => Sta(() =>
    {
        var queue = IdleQueue();
        var run = Preview(queue, TransferOperation.Sync);
        run.Activity.Plan("copy", "a.jpg");
        run.Activity.Plan("delete", "b.jpg");
        using var row = new QueueRow { Width = 700 };
        var asked = 0;
        row.RunForRealRequested += (_, _) => asked++;
        using var host = new Form { ShowInTaskbar = false };
        host.Controls.Add(row);
        host.Show();

        row.Bind(run);

        Assert.Equal(new[] { "✕ b.jpg  ·  would delete", "↑ a.jpg  ·  would upload" }, Lines(row));
        Assert.Contains(All<Label>(row), l => l.Text == "Preview: 2 changes, 1 to delete. Nothing has been changed yet.");
        Assert.StartsWith("photos · previewed", row.Title);
        Named(row, "Run for real")!.PerformClick();
        Assert.Equal(1, asked);

        queue.RunForReal(run.Id, Array.Empty<string>());
        row.Bind(run);
        Assert.False(Named(row, "Run for real")!.Visible);
    });

    // Start closes the job dialog, so the run and its preview must come to the user.
    [Fact]
    public void Start_ShowsTheTransfersPage() => Sta(() =>
    {
        var form = Shell();
        var queue = IdleQueue();
        Set(form, "jobQueue", queue);
        var spec = Preview(queue, TransferOperation.Sync).Spec;
        using var nav = new Panel();
        using var content = new Panel();
        Call(form, "BuildNavigation", nav, content);
        Call(form, "ShowPage", AppPage.Jobs);

        Call(form, "EnqueueJobRun", spec, "photos", "");

        Assert.Equal(AppPage.Transfers, Get(form, "currentPage"));
    });

    [Fact]
    public void RunForReal_AsksBeforeASyncThatCanDelete() => Sta(() =>
    {
        var form = Shell();
        var queue = IdleQueue();
        Set(form, "jobQueue", queue);
        var preview = Preview(queue, TransferOperation.Sync);
        preview.FinishedUtc = DateTime.UtcNow.AddHours(-3);
        preview.Activity.Plan("delete", "b.jpg");
        var questions = new List<string>();
        var answer = DialogResult.No;
        Set(form, "confirmRunForReal", new Func<string, DialogResult>(m => { questions.Add(m); return answer; }));

        Call(form, "RunPreviewForReal", preview.Id);
        Assert.Single(queue.Snapshot());

        answer = DialogResult.Yes;
        Call(form, "RunPreviewForReal", preview.Id);
        Assert.Equal(2, queue.Snapshot().Count);
        Assert.All(questions, q => Assert.Contains("DELETE", q));
        // A preview goes stale: the question says how old it is and what it found.
        Assert.All(questions, q => Assert.Contains("The preview from 3 h ago listed 1 change, 1 to delete.", q));
    });

    // A bisync has no standing warning, but one whose preview found deletes still asks.
    [Fact]
    public void RunForReal_AsksWhenThePreviewFoundDeletes() => Sta(() =>
    {
        var form = Shell();
        var queue = IdleQueue();
        Set(form, "jobQueue", queue);
        var preview = Preview(queue, TransferOperation.Bisync);
        preview.Activity.Plan("delete", "b.jpg");
        Set(form, "confirmRunForReal", new Func<string, DialogResult>(_ => DialogResult.No));

        Call(form, "RunPreviewForReal", preview.Id);

        Assert.Single(queue.Snapshot());
    });
}

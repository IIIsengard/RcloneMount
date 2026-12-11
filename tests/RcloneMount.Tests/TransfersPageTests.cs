using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

[Collection(nameof(SharedStatics))]
public class TransfersPageTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static JobQueueService IdleQueue() => new(new RcloneJobService("unused.exe")) { MaxConcurrent = 0 };

    private static (MainForm Form, Panel Tab, JobQueueService Queue) Page(bool rclone = true)
    {
        var form = Shell();
        var queue = IdleQueue();
        if (rclone)
        {
            Set(form, "jobQueue", queue);
            Set(form, "jobService", new RcloneJobService("unused.exe"));
            Set(form, "remotes", new[] { new RcloneRemote { Name = "r", Type = "mega" } });
        }
        var tab = new Panel { Size = new Size(900, 520) };
        Call(form, "BuildTransfersTab", tab);
        return (form, tab, queue);
    }

    private static JobRun Add(JobQueueService queue, string name, JobRunState state, bool scheduled = false)
    {
        var run = queue.Enqueue(new JobSpec { SourceRemote = "r", SourcePath = "a", DestRemote = "r", DestPath = "b" },
            name, "", scheduled);
        run.State = state;
        if (state == JobRunState.Running) run.StartedUtc = DateTime.UtcNow.AddMinutes(-4);
        if (run.IsTerminal) run.FinishedUtc = DateTime.UtcNow;
        return run;
    }

    // Section headings and card titles, top down.
    private static string[] Cards(MainForm form) => ((FlowLayoutPanel)Get(form, "queueFlow")!).Controls.Cast<Control>()
        .Select(c => c is TransferCard card ? card.Title : c.Text).ToArray();

    private static void Filter(Panel tab, string name) =>
        All<RadioButton>(tab).Single(b => b.Text == name).Checked = true;

    private static IEnumerable<T> All<T>(Control root) where T : Control =>
        root.Controls.Cast<Control>().SelectMany(c => All<T>(c).Concat(c is T t ? new[] { t } : Array.Empty<T>()));

    private static string Summary(MainForm form) => ((Label)Get(form, "transferSummary")!).Text;

    [Fact]
    public void FailuresComeFirst_ThenNow_ThenFinished_AndTheCountsAreSaid() => Sta(() =>
    {
        var (form, tab, queue) = Page();
        using var _ = tab;
        var changes = 0;
        form.TransfersChanged += () => changes++;
        Add(queue, "done", JobRunState.Completed);
        Add(queue, "waiting", JobRunState.Queued);
        Add(queue, "running", JobRunState.Running);
        Add(queue, "broken", JobRunState.Failed);

        Call(form, "RefreshActiveList");
        Call(form, "RefreshActiveList");

        var cards = Cards(form);
        Assert.Equal("Needs attention  1", cards[0]);
        Assert.StartsWith("broken · failed", cards[1]);
        Assert.Equal("Now  2", cards[2]);
        Assert.StartsWith("running · started 4 min ago", cards[3]);
        Assert.StartsWith("waiting · waiting", cards[4]);
        Assert.Equal("Finished  1", cards[5]);
        Assert.Equal("1 running · 1 waiting · 1 failed today", Summary(form));
        Assert.Equal(1, form.FailedTodayCount);
        Assert.Equal(1, changes); // only when a count changes
    });

    [Fact]
    public void FailedToday_CountsEachDriveFileOnce_AndNotYesterdayOrJobSummaries() => Sta(() =>
    {
        var (form, tab, queue) = Page();
        using var _ = tab;
        var history = (List<TransferHistoryEntry>)Get(form, "transferHistory")!;
        var now = DateTime.Today.AddHours(12).ToUniversalTime();
        history.Add(new() { FileName = "x", RemoteName = "r", Error = "quota", CompletedAtUtc = now });
        history.Add(new() { FileName = "x", RemoteName = "r", Error = "quota", CompletedAtUtc = now });
        history.Add(new() { FileName = "old", Error = "quota", CompletedAtUtc = now.AddDays(-1) });
        history.Add(new() { FileName = "Job: n", Job = "n", Error = "Job exit 1", CompletedAtUtc = now });
        Add(queue, "broken", JobRunState.Failed);
        Add(queue, "broken yesterday", JobRunState.Failed).FinishedUtc = DateTime.UtcNow.AddDays(-2);

        Assert.Equal(2, form.FailedTodayCount);
    });

    [Fact]
    public void Filter_NarrowsCardsAndHistory() => Sta(() =>
    {
        var (form, tab, queue) = Page();
        using var _ = tab;
        var history = (List<TransferHistoryEntry>)Get(form, "transferHistory")!;
        var now = DateTime.Today.AddHours(12).ToUniversalTime();
        history.Add(new() { FileName = "today ok", CompletedAtUtc = now });
        history.Add(new() { FileName = "today bad", Error = "quota", CompletedAtUtc = now });
        history.Add(new() { FileName = "old", CompletedAtUtc = now.AddDays(-3) });
        Add(queue, "done", JobRunState.Completed);
        Add(queue, "running", JobRunState.Running);
        Add(queue, "broken", JobRunState.Failed);
        Call(form, "RefreshActiveList");
        Call(form, "RefreshTransferHistoryList");
        var list = (ListBox)Get(form, "historyList")!;
        string[] Files() => list.Items.Cast<TransferHistoryEntry>().Select(e => e.FileName).ToArray();

        Assert.Equal(new[] { "today ok", "today bad" }, Files());

        Filter(tab, "Running");
        Assert.Equal(2, Cards(form).Length);
        Assert.StartsWith("running", Cards(form)[1]);

        Filter(tab, "Failed");
        Assert.StartsWith("broken", Cards(form)[1]);
        Assert.Equal(2, Cards(form).Length);
        Assert.Equal(new[] { "today bad" }, Files());

        Filter(tab, "Finished");
        Assert.StartsWith("done", Cards(form)[1]);
        Assert.Equal(new[] { "today ok", "today bad", "old" }, Files()); // earlier days are not lost

        Filter(tab, "All");
        Assert.Equal(6, Cards(form).Length);
    });

    [Fact]
    public void HistoryRefresh_KeepsTheSelectedEntry() => Sta(() =>
    {
        var (form, tab, _) = Page();
        using var host = tab;
        var history = (List<TransferHistoryEntry>)Get(form, "transferHistory")!;
        var mine = new TransferHistoryEntry { FileName = "mine", CompletedAtUtc = DateTime.UtcNow };
        history.Add(mine);
        Call(form, "RefreshTransferHistoryList");
        var list = (ListBox)Get(form, "historyList")!;
        list.SelectedItem = mine;

        history.Insert(0, new() { FileName = "newer", CompletedAtUtc = DateTime.UtcNow });
        Call(form, "RefreshTransferHistoryList");

        Assert.Same(mine, list.SelectedItem);
    });

    [Theory]
    [InlineData(false, "rclone")]
    [InlineData(true, "account")]
    public void NothingToTransferWith_SaysTheNextStep_AndNewTransferIsOff(bool rclone, string word) => Sta(() =>
    {
        var (form, tab, _) = Page(rclone);
        using var host = tab;
        Set(form, "remotes", Array.Empty<RcloneRemote>());

        Call(form, "RefreshActiveList");

        Assert.False(All<Button>(tab).Single(b => b.Text == "New transfer").Enabled);
        Assert.Contains(word, ((Label)Get(form, "queueEmpty")!).Text);
    });

    [Fact]
    public void FailedCard_ShowsARedactedShortError_AndDetailsHasAllOfIt() => Sta(() =>
    {
        var run = new JobRun
        {
            DisplayName = "backup", State = JobRunState.Failed, FinishedUtc = DateTime.UtcNow.AddMinutes(-42),
            LastError = "denied password=hunter2 " + new string('x', 2000),
            ErrorDetail = "line one pass=hunter2\nlast line",
            Spec = new JobSpec { SourceRemote = "one", SourcePath = "/Documents", DestRemote = "s3", DestPath = "d" },
        };
        using var row = new QueueRow();
        row.Bind(run);

        Assert.Equal("backup · failed 42 min ago", row.Title);
        var shown = All<Label>(row).Select(l => l.Text).ToArray();
        Assert.Contains("one / Documents  →  s3 / d", shown);
        var error = shown.Single(t => t.Contains("denied"));
        Assert.DoesNotContain("hunter2", error);
        Assert.InRange(error.Length, 1, 201);
        Assert.Equal(Theme.Critical, All<Label>(row).Single(l => l.Text == error).ForeColor);

        var details = QueueRow.FailureDetails(run);
        Assert.DoesNotContain("hunter2", details);
        Assert.Contains("line one", details);
        Assert.Contains("last line", details);
        var raised = 0;
        row.DetailsRequested += (_, _) => raised++;
        All<Button>(row).Single(b => b.Text == "Details").PerformClick();
        Assert.Equal(1, raised);
    });

    [Fact]
    public void RunningCard_SaysScheduleAndFiles_AndQueuedSaysWhatItWaitsFor() => Sta(() =>
    {
        using var row = new QueueRow();
        row.Bind(new JobRun
        {
            DisplayName = "photos", State = JobRunState.Running, Scheduled = true,
            StartedUtc = DateTime.UtcNow.AddMinutes(-4),
            Progress = new JobProgress { BytesTransferred = 1024, TotalBytes = 2048, TransfersDone = 412, TotalTransfers = 1093, EtaSeconds = 240 },
        });

        Assert.Equal("photos · started 4 min ago by its schedule", row.Title);
        Assert.Contains(All<Label>(row), l => l.Text.Contains($"412 of {1093:N0} files"));
        Assert.Contains(All<Button>(row), b => b.Text == "Stop" && b.Visible);

        row.Bind(new JobRun { DisplayName = "check", State = JobRunState.Queued }, waitingFor: "photos");

        Assert.Equal("check · waiting", row.Title);
        Assert.Contains(All<Label>(row), l => l.Text == "Starts when photos finishes. One job runs at a time.");
        Assert.Contains(All<Button>(row), b => b.Text == "Cancel" && b.Visible);
    });

    [Fact]
    public void ScheduledRun_IsMarked() => Sta(() =>
    {
        var form = Shell();
        var queue = IdleQueue();
        Set(form, "jobQueue", queue);
        Set(form, "scheduledInFlight", new HashSet<string>());
        Set(form, "activityLog", new ActivityLog());
        var job = new TransferJob { Id = "a", Name = "n", SourceRemote = "r", DestRemote = "r" };

        Call(form, "FireScheduledAsync", job, null);

        var run = Assert.Single(queue.Snapshot());
        Assert.True(run.Scheduled);
        queue.Cancel(run.Id); // ends the waiter
    });

    [Fact]
    public void KeepACopy_OpensTheDialog_CopyingThatFileToThisPc() => Sta(() =>
    {
        var (form, tab, _) = Page();
        using var host = tab;
        ((List<Mount>)Get(form, "mounts")!).Add(new Mount { RemoteName = "r", RemotePath = "/Videos/", DriveLetter = "G:" });

        using var dialog = (TransferDialog)typeof(MainForm).GetMethod("KeepCopyDialog", Private)!
            .Invoke(form, new object[] { new TransferInfo { FileName = "trip/a.mp4", RemoteName = "r", DriveLetter = "G:" } })!;

        object Of(string field) => typeof(TransferDialog).GetField(field, Private)!.GetValue(dialog)!;
        Assert.Equal("Videos/trip/a.mp4", ((TextBox)Of("txtSourcePath")).Text);
        Assert.Equal(1, ((ThemedDropDown)Of("cbSourceRemote")).SelectedIndex);
        Assert.Equal(0, ((ThemedDropDown)Of("cbDestRemote")).SelectedIndex); // local disk
        Assert.Equal(0, ((ThemedDropDown)Of("cbOp")).SelectedIndex);         // copy
        Assert.False(((CheckBox)Of("chkDryRun")).Checked);
        Assert.NotEqual("", ((TextBox)Of("txtDestPath")).Text);
    });

    [Fact]
    public void DriveCard_OffersACopyForReads_NotForUploads() => Sta(() =>
    {
        using var row = new MountActivityRow();
        Button Copy() => All<Button>(row).Single(b => b.Text == "Keep a copy on this PC…");

        row.Bind(new TransferInfo { FileName = "d/a.mp4", RemoteName = "r", DriveLetter = "G:", IsUpload = false });
        Assert.Equal("G: is reading a.mp4", row.Title);
        Assert.True(Copy().Visible);

        row.Bind(new TransferInfo { FileName = "a.mp4", RemoteName = "r", DriveLetter = "G:", IsUpload = true });
        Assert.Equal("G: is uploading a.mp4", row.Title);
        Assert.False(Copy().Visible);

        row.Bind(new TransferInfo { FileName = "a.mp4", RemoteName = "r", DriveLetter = "G:" });
        Assert.Equal("G: is transferring a.mp4", row.Title);
        Assert.False(Copy().Visible);
    });

    // rclone tags no group for a mount: srcFs and dstFs, as core/stats gives them, say the direction.
    [Theory]
    [InlineData(@"{""srcFs"":""gd:""}", false)]                       // a read through the VFS
    [InlineData(@"{""dstFs"":""gd:docs""}", true)]                    // a streamed upload, cache off
    [InlineData(@"{""srcFs"":"":local{a1B2c}://?/C:/cache/vfs/gd"",""dstFs"":""gd:""}", true)]  // write-back
    [InlineData(@"{""srcFs"":""gd:"",""dstFs"":"":local{a1B2c}://?/C:/cache/vfs/gd""}", false)] // into the cache
    [InlineData(@"{""srcFs"":""gd:"",""dstFs"":""gd:""}", null)]
    [InlineData(@"{}", null)]                                          // an rclone too old to say
    [InlineData(@"{""group"":""global_stats""}", null)]
    public void MountTransfers_TakeTheirDirectionFromTheFileSystems(string json, bool? upload)
    {
        using var item = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(upload, RcloneStatsPoller.IsUpload(item.RootElement));
    }

    // Cancel goes away when a run ends. Focus must move to a button of that card that is still there.
    [Theory]
    [InlineData(JobRunState.Failed)]
    [InlineData(JobRunState.Cancelled)]
    [InlineData(JobRunState.Completed)]
    public void AFinishedRun_KeepsTheFocusOnItsOwnCard(JobRunState end) => Sta(() =>
    {
        using var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 100), ShowInTaskbar = false, Width = 900, Height = 600,
        };
        var spec = new JobSpec { SourceRemote = "r", DestRemote = "r" };
        var run = new JobRun { Spec = spec, State = JobRunState.Running };
        using var first = new QueueRow { Width = 800 };
        using var second = new QueueRow { Width = 800, Top = 200 };
        window.Controls.Add(first);
        window.Controls.Add(second);
        first.Bind(run);
        second.Bind(new JobRun { Spec = spec, State = JobRunState.Queued });
        window.Show();
        var stop = All<Button>(first).Single(b => b.Text == "Stop");
        stop.Focus();
        Assert.True(stop.Focused);

        run.State = end;
        run.FinishedUtc = DateTime.UtcNow;
        first.Bind(run);

        var focused = Assert.Single(All<Button>(first).Concat(All<Button>(second)), b => b.Focused);
        Assert.True(focused.Visible && All<Button>(first).Contains(focused), $"focus is on '{focused.Text}', visible {focused.Visible}");
    });

    [Fact]
    public void JobRow_MarksAFailedRunInRedWithAnIcon() => Sta(() =>
    {
        using var row = new JobRow();
        Label Mark() => All<Label>(row).Single(l => l.AccessibleName == "Failed");
        Label Last() => All<Label>(row).Single(l => l.Text.StartsWith("last run"));

        row.Bind(new TransferJob { LastRunUtc = DateTime.UtcNow, LastResultKind = "Failed (exit 3)" });
        Assert.True(Mark().Visible);
        Assert.Equal(Theme.Critical, Last().ForeColor);
        Assert.Equal(Theme.Critical, Mark().ForeColor);

        row.Bind(new TransferJob { LastRunUtc = DateTime.UtcNow, LastResultKind = "Success" });
        Assert.False(Mark().Visible);
        Assert.Equal(Theme.TextTertiary, Last().ForeColor);
    });

    // Cards that arrive while another page is open, as they do in the app: the list must fill its host,
    // not keep the sliver it had when it was empty.
    [Fact]
    public void CardsThatArriveWhileThePageIsHidden_FillTheirHost() => Sta(() =>
    {
        var (form, tab, queue) = Page();
        tab.Dock = DockStyle.Fill;
        tab.Size = new Size(200, 100); // a page never shown has the default size: docking skips hidden ones
        tab.Visible = false;
        using var window = new Form
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false,
            ClientSize = new Size(1096, 580),
        };
        window.Controls.Add(tab);
        window.Show();

        Add(queue, "broken", JobRunState.Failed);
        Add(queue, "running", JobRunState.Running);
        Call(form, "RefreshActiveList");
        tab.Visible = true;
        Application.DoEvents();

        var flow = (Control)Get(form, "queueFlow")!;
        Assert.Equal(((Control)Get(form, "queueHost")!).Height, flow.Height);
        Assert.True(flow.Height > 100, $"the card list is {flow.Height} px tall");
    });

    [Theory]
    [InlineData("""bad {"access_token":"hunter2","x":1}""")]
    [InlineData("""Get "https://bob:hunter2@host/dav": 401""")]
    public void Redaction_CoversJsonTokensAndPasswordsInUrls(string line) =>
        Assert.DoesNotContain("hunter2", DiagnosticBundle.RedactLogLine(line));
}

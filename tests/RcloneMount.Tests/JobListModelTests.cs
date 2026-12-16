using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.UI;

namespace RcloneMount.Tests;

public class JobListModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private static TransferJob Job(string schedule = "", string? last = null, DateTime? lastRun = null, string remote = "r") => new()
    {
        Name = "Photos", Operation = "Sync", SourceRemote = remote, SourcePath = "pics", DestRemote = "b", DestPath = "pics",
        Schedule = schedule, LastResultKind = last, LastRunUtc = lastRun ?? (last is null ? null : Now.UtcDateTime.AddHours(-2)),
    };

    private static JobState Describe(TransferJob job, JobRun? active = null, string? reason = null) =>
        JobListModel.Describe(job, active, reason, Now);

    [Fact]
    public void AFailedJob_NeedsAttention_AndSaysWhyInRed()
    {
        var s = Describe(Job("daily 02:00", "Failed (exit 3)"), reason: "directory not found");

        Assert.Equal(JobGroup.NeedsAttention, s.Group);
        Assert.Equal(("Failed", JobTone.Critical, JobTone.Critical), (s.Word, s.Tone, s.ResultTone));
        Assert.Equal("Failed (exit 3), 2 h ago: directory not found", s.Result);
        Assert.Equal(JobAction.Run, s.Primary);
    }

    [Fact]
    public void ASucceededJob_IsScheduledOrManual_WithAGoodResult()
    {
        var scheduled = Describe(Job("daily 02:00", "Success"));
        var manual = Describe(Job("", "Success (dry-run)"));

        Assert.Equal((JobGroup.Scheduled, "Succeeded 2 h ago", JobTone.Good), (scheduled.Group, scheduled.Result, scheduled.ResultTone));
        Assert.Equal((JobGroup.Manual, "manual", "Succeeded (dry-run) 2 h ago"), (manual.Group, manual.Schedule, manual.Result));
    }

    [Fact]
    public void ANeverRunJob_SaysSo_AndACancelledOneIsNotAFailure()
    {
        Assert.Equal(("Not run yet", JobTone.Idle), (Describe(Job()).Result, Describe(Job()).ResultTone));
        var cancelled = Describe(Job("", "Cancelled", Now.UtcDateTime.AddDays(-3)));
        Assert.Equal(("Cancelled 3 d ago", JobGroup.Manual), (cancelled.Result, cancelled.Group));
    }

    // An interval does not depend on the time zone.
    [Theory]
    [InlineData(-60, "every 6 hours · next in 5 h")]
    [InlineData(-330, "every 6 hours · next in 30 min")]
    [InlineData(-400, "every 6 hours · due now")]
    public void TheScheduleIsInWords_WithTheNextRun(int firedMinutesAgo, string text)
    {
        var job = Job("every 6h", "Success");
        job.LastScheduledFireUtc = Now.UtcDateTime.AddMinutes(firedMinutesAgo);

        Assert.Equal(text, Describe(job).Schedule);
    }

    [Fact]
    public void ARunningJob_IsInRunningNow_AndItsButtonStopsIt()
    {
        var run = new JobRun { State = JobRunState.Running, StartedUtc = Now.UtcDateTime.AddMinutes(-4), Scheduled = true };
        var s = Describe(Job("daily 02:00", "Failed (exit 3)"), run);

        Assert.Equal((JobGroup.Running, "Running now", JobTone.Running, JobAction.Stop, "Stop"), (s.Group, s.Word, s.Tone, s.Primary, s.PrimaryText));
        Assert.Equal("Started 4 min ago by its schedule", s.Result);

        var waiting = Describe(Job(), new JobRun { State = JobRunState.Queued });
        Assert.Equal((JobGroup.Running, "Waiting", "Cancel"), (waiting.Group, waiting.Word, waiting.PrimaryText));
    }

    [Fact]
    public void AJobWithAMissingAccount_NeedsAttention_AndItsButtonIsEdit()
    {
        var s = Describe(Job("daily 02:00", "Success", remote: "<deleted> gone"));

        Assert.Equal((JobGroup.NeedsAttention, "Account missing", JobTone.Warn, JobAction.Edit), (s.Group, s.Word, s.Tone, s.Primary));
        Assert.Equal("Not running: account \"gone\" is no longer in the rclone configuration. Edit to pick one.", s.Result);
        Assert.Equal("stopped", s.Schedule);
    }

    [Fact]
    public void AnInvalidSchedule_NeedsAttention_ButTheJobCanStillRun()
    {
        var s = Describe(Job("whenever"));

        Assert.Equal((JobGroup.NeedsAttention, "Schedule invalid", JobAction.Run), (s.Group, s.Word, s.Primary));
        Assert.Equal("invalid schedule: whenever", s.Schedule);
    }

    [Fact]
    public void TheSummary_CountsJobsRunningAndFailed()
    {
        var states = new[]
        {
            Describe(Job("", "Failed (exit 1)")), Describe(Job(), new JobRun { State = JobRunState.Running }), Describe(Job()),
        };

        Assert.Equal("3 jobs · 1 running · 1 failed", JobListModel.Summary(states));
        Assert.Equal("1 job · 0 running · 0 failed", JobListModel.Summary(states[2..]));
    }

    [Theory]
    [InlineData(Keys.Enter, JobAction.Run)]
    [InlineData(Keys.Delete, JobAction.Remove)]
    [InlineData(Keys.Apps, JobAction.More)]
    [InlineData(Keys.Shift | Keys.F10, JobAction.More)]
    public void Keys_MapToActions(Keys key, JobAction action) =>
        Assert.Equal(action, JobListModel.ActionForKey(key, Describe(Job())));

    [Fact]
    public void TheName_SaysNameStateScheduleAndResult()
    {
        var job = Job("", "Failed (exit 3)");

        Assert.Equal("Photos, Failed, manual, Failed (exit 3), 2 h ago", JobListModel.Spoken(job, Describe(job)));
    }

    [Fact]
    public void APausedJob_SitsInItsOwnGroup_AndShowsPausedInsteadOfANextRun()
    {
        var job = Job("daily 02:00", "Success");
        job.SchedulePaused = true;
        var s = Describe(job);

        Assert.Equal((JobGroup.Paused, "Paused", JobTone.Idle, JobAction.Run), (s.Group, s.Word, s.Tone, s.Primary));
        Assert.Equal("every day at 02:00 · Paused", s.Schedule);
        Assert.DoesNotContain("next", s.Schedule);
        Assert.Equal("Paused", JobListModel.GroupName(JobGroup.Paused));
    }

    // Problems and runs still come first; a flag left on a job with no schedule means nothing.
    [Fact]
    public void Paused_DoesNotHideAFailureOrARun_AndMeansNothingWithoutASchedule()
    {
        var failed = Job("daily 02:00", "Failed (exit 3)");
        failed.SchedulePaused = true;
        var manual = Job();
        manual.SchedulePaused = true;
        var running = Job("daily 02:00");
        running.SchedulePaused = true;

        Assert.Equal(JobGroup.NeedsAttention, Describe(failed).Group);
        Assert.Equal(JobGroup.Manual, Describe(manual).Group);
        Assert.Equal(JobGroup.Running, Describe(running, new JobRun { State = JobRunState.Running }).Group);
    }

    [Fact]
    public void TheSummary_CountsPausedJobsOnlyWhenThereAre()
    {
        var paused = Job("daily 02:00");
        paused.SchedulePaused = true;

        Assert.Equal("2 jobs · 0 running · 0 failed · 1 paused", JobListModel.Summary(new[] { Describe(paused), Describe(Job()) }));
    }

    [Theory]
    [InlineData("daily 02:00", "every day at 02:00")]
    [InlineData("weekdays 03:00", "weekdays at 03:00")]
    [InlineData("mon,wed 21:30", "Mon, Wed at 21:30")]
    [InlineData("every 1h", "every hour")]
    public void TheScheduleIsInPlainWords_NotTheSavedText(string text, string words) =>
        Assert.StartsWith(words, Describe(Job(text)).Schedule);
}

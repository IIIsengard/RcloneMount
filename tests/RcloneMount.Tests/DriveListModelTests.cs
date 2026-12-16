using System;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;

namespace RcloneMount.Tests;

public class DriveListModelTests
{
    private static Mount Drive(bool auto = false, bool failed = false, string remote = "gdrive",
        string path = "Photos", string letter = "X:") =>
        new() { RemoteName = remote, RemotePath = path, DriveLetter = letter, AutoMount = auto, MountFailed = failed };

    private static DriveState State(MountRowStatus status, bool lost = false, bool failed = false) =>
        DriveListModel.Describe(Drive(failed: failed), status, lost, 0, 0);

    [Theory]
    [InlineData(MountRowStatus.Detached, false, false, DriveGroup.NeedsAttention, "Not responding", "",
        DriveTone.Warn, DriveAction.Reconnect, DriveAction.Disconnect)]
    [InlineData(MountRowStatus.External, false, false, DriveGroup.Connected, "Connected elsewhere", "by another rclone program",
        DriveTone.Warn, DriveAction.Open, DriveAction.Disconnect)]
    [InlineData(MountRowStatus.Mounted, false, false, DriveGroup.Connected, "Connected", "",
        DriveTone.Good, DriveAction.Open, DriveAction.Disconnect)]
    [InlineData(MountRowStatus.Stopped, true, true, DriveGroup.NeedsAttention, "Account missing", "not in rclone configuration",
        DriveTone.Warn, DriveAction.Edit, null)]
    [InlineData(MountRowStatus.Stopped, false, true, DriveGroup.NeedsAttention, "Couldn't connect", "see Log",
        DriveTone.Critical, DriveAction.TryAgain, DriveAction.Connect)]
    [InlineData(MountRowStatus.Stopped, false, false, DriveGroup.NotConnected, "Off", "you connect it when you need it",
        DriveTone.Idle, DriveAction.Connect, DriveAction.Connect)]
    public void Describe_MatchesTheTable(MountRowStatus status, bool lost, bool failed, DriveGroup group, string word,
        string detail, DriveTone tone, DriveAction primary, DriveAction? toggle)
    {
        var s = State(status, lost, failed);

        Assert.Equal(group, s.Group);
        Assert.Equal(word, s.Word);
        Assert.Equal(detail, s.Detail);
        Assert.Equal(tone, s.Tone);
        Assert.Equal(primary, s.Primary);
        Assert.Equal(toggle, s.Toggle);
    }

    [Fact]
    public void DetachedBeatsFailedAndLost()
    {
        Assert.Equal("Not responding", State(MountRowStatus.Detached, lost: true, failed: true).Word);
    }

    [Fact]
    public void AutoMount_SaysStartsWithWindows_WhenOffOrConnected()
    {
        foreach (var status in new[] { MountRowStatus.Stopped, MountRowStatus.Mounted })
            Assert.Equal("starts with Windows",
                DriveListModel.Describe(Drive(auto: true), status, false, 0, 0).Detail);
    }

    [Fact]
    public void Uploads_AreCountedAndRated()
    {
        string Detail(MountRowStatus status, int pending, double rate) =>
            DriveListModel.Describe(Drive(auto: true), status, false, pending, rate).Detail;

        Assert.Equal("starts with Windows · 2 uploads waiting, " + RcloneStatsPoller.FormatRate(1048576),
            Detail(MountRowStatus.Mounted, 2, 1048576));
        Assert.Equal("starts with Windows · 2 uploads waiting", Detail(MountRowStatus.Mounted, 2, 1023));
        Assert.EndsWith(", " + RcloneStatsPoller.FormatRate(1024), Detail(MountRowStatus.Mounted, 2, 1024));
        Assert.Equal("1 upload waiting", Detail(MountRowStatus.Detached, 1, 1048576));
        Assert.DoesNotContain("upload", Detail(MountRowStatus.Stopped, 2, 1048576));
    }

    private static string FailedDetail(string? reason)
    {
        var drive = Drive(failed: true);
        drive.FailureReason = reason;
        return DriveListModel.Describe(drive, MountRowStatus.Stopped, false, 0, 0).Detail;
    }

    [Theory]
    [InlineData(null, "see Log")]
    [InlineData("  \r\n ", "see Log")]
    [InlineData("nas.local did not answer", "nas.local did not answer")]
    [InlineData("couldn't list:\r\n\t403 denied", "couldn't list: 403 denied")]
    public void Failed_ShowsTheReason_OnOneLine(string? reason, string shown) => Assert.Equal(shown, FailedDetail(reason));

    [Theory]
    [InlineData("login failed pass=hunter2")]
    [InlineData("bad flag --sftp-pass hunter2")]
    [InlineData("Authorization: Bearer hunter2")]
    [InlineData("token expired: {\"access_token\":\"hunter2\",\"expiry\":\"x\"}")]
    [InlineData("config {\"refresh_token\": \"a\\\"hunter2\"}")]
    public void Failed_NeverShowsASecret(string reason)
    {
        var shown = FailedDetail(reason);

        Assert.DoesNotContain("hunter2", shown);
        Assert.Contains("[REDACTED]", shown);
    }

    [Fact]
    public void Failed_CutsALongReason_To300()
    {
        var shown = FailedDetail(new string('x', 5000));

        Assert.Equal(new string('x', 299) + "…", shown);
        Assert.Equal(new string('x', 300), FailedDetail(new string('x', 300)));
        // Not through the middle of a two-char character.
        Assert.Equal(new string('x', 298) + "…", FailedDetail(new string('x', 298) + "\U0001F600" + "yy"));
    }

    // The row cuts at its own edge when it paints; the model must not cut a line that fits a wide row.
    [Fact]
    public void Failed_KeepsAReasonThatFitsAWideRow() =>
        Assert.Equal(new string('x', 150), FailedDetail(new string('x', 150)));

    [Fact]
    public void Retrying_SaysWhichTry()
    {
        var drive = Drive(auto: true);
        drive.RetryAttempt = 3;

        var detached = DriveListModel.Describe(drive, MountRowStatus.Detached, false, 1, 0);
        Assert.Equal(("Not responding", "reconnecting, try 3 · 1 upload waiting"), (detached.Word, detached.Detail));

        // Between tries rclone is not running.
        var waiting = DriveListModel.Describe(drive, MountRowStatus.Stopped, false, 0, 0);
        Assert.Equal((DriveGroup.NeedsAttention, "Not responding", "reconnecting, try 3", DriveTone.Warn),
            (waiting.Group, waiting.Word, waiting.Detail, waiting.Tone));
        Assert.Equal((DriveAction.TryAgain, (DriveAction?)DriveAction.Connect), (waiting.Primary, waiting.Toggle));

        Assert.Equal("Connected", DriveListModel.Describe(drive, MountRowStatus.Mounted, false, 0, 0).Word);
        Assert.Equal("Account missing", DriveListModel.Describe(drive, MountRowStatus.Stopped, true, 0, 0).Word);
        drive.MountFailed = true;
        Assert.Equal("Couldn't connect", DriveListModel.Describe(drive, MountRowStatus.Stopped, false, 0, 0).Word);
    }

    [Fact]
    public void OutputReason_PicksTheLineThatSaysWhy()
    {
        Assert.Null(DriveListModel.OutputReason(Array.Empty<string>()));
        Assert.Equal("Failed to create file system: no route", DriveListModel.OutputReason(new[]
        {
            "2026/12/11 10:00:00 CRITICAL: Failed to create file system: no route",
            "2026/12/11 10:00:01 NOTICE: bye",
            "",
        }));
        Assert.Equal("last words", DriveListModel.OutputReason(new[] { "first", "last words", " " }));
        // The password hint is appended after rclone's own words: it is the thing to do.
        Assert.Equal(RcloneConfigPassword.RefreshHint, DriveListModel.OutputReason(new[]
        {
            "ERROR : unable to decrypt configuration", RcloneConfigPassword.RefreshHint,
        }));
    }

    [Theory]
    [InlineData("Photos", "gdrive / Photos")]
    [InlineData("/Photos/2026", "gdrive / Photos/2026")]
    [InlineData("", "gdrive / whole drive")]
    [InlineData("/", "gdrive / whole drive")] // mounted as the root: leading slashes are trimmed from the argument
    public void Title_SaysWholeDrive_ForAnEmptyPath(string path, string title)
    {
        Assert.Equal(title, DriveListModel.Title(Drive(path: path)));
    }

    [Fact]
    public void ActionText_IsTheButtonAndMenuWords()
    {
        Assert.Equal(
            new[] { "Open", "Connect", "Disconnect", "Reconnect now", "Try again", "Edit drive…", "Remove drive…", "More" },
            Enum.GetValues<DriveAction>().Select(DriveListModel.ActionText));
    }

    [Fact]
    public void Summary_CountsConnectedAndAttention()
    {
        var on = State(MountRowStatus.Mounted);
        var bad = State(MountRowStatus.Detached);
        var off = State(MountRowStatus.Stopped);

        Assert.Equal("2 of 6 connected · 2 need attention", DriveListModel.Summary([on, on, bad, bad, off, off]));
        Assert.Equal("1 of 2 connected · 1 needs attention", DriveListModel.Summary([on, bad]));
        Assert.Equal("1 of 2 connected", DriveListModel.Summary([on, off]));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("x:", true)]
    [InlineData("GDRI", true)]
    [InlineData("photo ", true)]
    [InlineData("zzz", false)]
    public void Matches_Letter_Remote_AndPath(string? query, bool expected)
    {
        Assert.Equal(expected, DriveListModel.Matches(Drive(), query));
    }

    [Fact]
    public void Keys_MapToActions()
    {
        var on = State(MountRowStatus.Mounted);

        Assert.Equal(DriveAction.Open, DriveListModel.ActionForKey(Keys.Enter, on));
        Assert.Equal(DriveAction.Disconnect, DriveListModel.ActionForKey(Keys.Space, on));
        Assert.Equal(DriveAction.Remove, DriveListModel.ActionForKey(Keys.Delete, on));
        Assert.Equal(DriveAction.More, DriveListModel.ActionForKey(Keys.Apps, on));
        Assert.Equal(DriveAction.More, DriveListModel.ActionForKey(Keys.Shift | Keys.F10, on));
        Assert.Null(DriveListModel.ActionForKey(Keys.A, on));
        Assert.Null(DriveListModel.ActionForKey(Keys.Space, State(MountRowStatus.Stopped, lost: true)));
    }
}

using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;

namespace RcloneMount.Tests;

// Every way of mounting and the CLI commands. rclone.exe does not exist: nothing is ever mounted.
[Collection(nameof(SharedStatics))] // asserts on the stored-password path
public class CliMountTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string NoRclone = Path.Combine(TestIsolation.Dir, "no-rclone.exe");

    // The configured letter is taken (C:), so a CLI mount must fall back like the buttons do, do it
    // on the UI thread, and show the configured letter again when rclone then fails to start.
    [Fact]
    public void CliMount_PicksAFreeLetter_OnTheUiThread_AndGoesBackWhenItFails() => WithUiThread(
        new Mount { RemoteName = "r", DriveLetter = "C:" },
        (form, rig, pump) =>
        {
            var reply = pump(new CliRelay.Request(CliRelay.Command.Mount, "r"));

            Assert.Equal(5, reply.ExitCode); // the missing rclone.exe, reached after letter resolution
            var fallback = Assert.Single(rig.Logged, e => e.Message.StartsWith("Drive C: was taken"));
            Assert.Equal(Environment.CurrentManagedThreadId, fallback.Thread);
            AssertBackOnConfiguredLetter(rig, "C:");
        });

    [Theory]
    [InlineData(CliRelay.Command.List)]
    [InlineData(CliRelay.Command.Unmount)]
    public void CliListAndUnmount_ReadTheMountsOnTheUiThread(CliRelay.Command command) => WithUiThread(
        null, // a null entry makes whichever thread reads the mounts throw: that shows which one it was
        (form, rig, pump) =>
        {
            var threads = new List<int>();
            void Seen(object? _, FirstChanceExceptionEventArgs e)
            {
                // Only where the mounts are read: the event also sees every other thread's exceptions.
                if (e.Exception is NullReferenceException && e.Exception.StackTrace is { } stack
                    && (stack.Contains("RcloneMountService.IsMounted") || stack.Contains("FindMountByName")))
                    lock (threads) threads.Add(Environment.CurrentManagedThreadId);
            }
            AppDomain.CurrentDomain.FirstChanceException += Seen;
            try { Assert.ThrowsAny<Exception>(() => pump(new CliRelay.Request(command, "r"))); }
            finally { AppDomain.CurrentDomain.FirstChanceException -= Seen; }

            // First sighting is where it was thrown; later ones are the rethrow reaching the caller.
            Assert.Equal(Environment.CurrentManagedThreadId, threads.First());
        });

    [Fact]
    public async Task TrayMount_PicksAFreeLetter_AndGoesBackWhenItFails()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = "C:" });
        using var service = rig.Service;

        await Invoke<Task>(rig.Form, "MountFromTrayAsync", rig.Mount!);

        Assert.Single(rig.Logged, e => e.Message.StartsWith("Drive C: was taken"));
        AssertBackOnConfiguredLetter(rig, "C:");
    }

    [Fact]
    public async Task AutoMount_ThatFailsOnAFallbackLetter_GoesBack()
    {
        var letter = UnusedLetter();
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = letter, AutoMount = true });
        using var service = rig.Service;
        rig.Mounts.Add(new Mount { RemoteName = "r", DriveLetter = letter }); // takes the letter

        await Invoke<Task>(rig.Form, "AutoMountOnStartupAsync");

        Assert.Single(rig.Logged, e => e.Message.StartsWith($"Auto-mount: {letter} was taken"));
        AssertBackOnConfiguredLetter(rig, letter);
    }

    [Fact]
    public async Task Remount_ThatFailsOnAFallbackLetter_GoesBack()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        var letter = rig.Mount!.DriveLetter;
        rig.Mounts.Add(new Mount { RemoteName = "r", DriveLetter = letter });
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // first attempt is at 2 s

        await Invoke<Task>(rig.Form, "RetryLoopAsync", rig.Mount, stop.Token);

        AssertBackOnConfiguredLetter(rig, letter);
    }

    // C: stands for the configured letter something else holds, the reason for the fallback.
    [Fact]
    public async Task Unmount_OfAFallbackMount_ChecksTheLetterItWasOn()
    {
        var letter = UnusedLetter();
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = letter });
        using var service = rig.Service;
        rig.Configured[rig.Mount!.Id] = "C:";

        var result = await Invoke<Task<(string Letter, bool StillMounted)>>(rig.Form, "StopMountAsync", rig.Mount);

        Assert.Equal((letter, false), result);
        AssertBackOnConfiguredLetter(rig, "C:");
    }

    // A dropped drive waiting to be remounted would otherwise come back after the script unmounted it.
    [Fact]
    public async Task CliUnmount_CancelsAPendingRemount()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        var retry = new CancellationTokenSource();
        var token = retry.Token;
        ((Dictionary<string, CancellationTokenSource>)Field("retryCts").GetValue(rig.Form)!)[rig.Mount!.Id] = retry;

        var reply = await Invoke<Task<CliRelay.Response>>(rig.Form, "CliUnmountAsync", "r");

        Assert.Equal(0, reply.ExitCode);
        Assert.True(token.IsCancellationRequested);
    }

    [Theory]
    [InlineData("UnmountAsync")]
    [InlineData("UnmountFromTrayAsync")]
    [InlineData("CliUnmountAsync")]
    public async Task UserUnmount_StaysDownUntilTheNextManualMount(string unmount)
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter(), AutoMount = true });
        using var service = rig.Service;
        var retries = (Dictionary<string, CancellationTokenSource>)Field("retryCts").GetValue(rig.Form)!;

        await Invoke<Task>(rig.Form, unmount, unmount == "CliUnmountAsync" ? "r" : rig.Mount!);
        await rig.Form.KickAutoRemountsAsync("network up");
        await Invoke<Task>(rig.Form, "AutoMountOnStartupAsync"); // runs again after an rclone update

        Assert.Empty(retries);
        Assert.DoesNotContain(rig.Logged, e => e.Message.StartsWith("Connecting"));

        await Invoke<Task>(rig.Form, "MountFromTrayAsync", rig.Mount!); // fails: no rclone.exe
        await rig.Form.KickAutoRemountsAsync("network up");

        Assert.Single(retries);
        retries[rig.Mount!.Id].Cancel();
    }

    // The app's own unmounts (restore, exit, a dropped drive) are not the user's.
    [Fact]
    public async Task AutoRecover_RemountsADriveTheUserDidNotUnmount()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter(), AutoMount = true });
        using var service = rig.Service;
        var retries = (Dictionary<string, CancellationTokenSource>)Field("retryCts").GetValue(rig.Form)!;
        await service.UnmountAllAsync();

        await rig.Form.KickAutoRemountsAsync("restore did not finish");

        Assert.Single(retries);
        retries[rig.Mount!.Id].Cancel();
    }

    // "C:" stands for the configured letter; the revert must not wait for rclone's exit event.
    [Fact]
    public async Task CliUnmount_OfAFallbackMount_ShowsTheConfiguredLetterAtOnce()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        rig.Configured[rig.Mount!.Id] = "C:";
        PretendMounted(service, rig.Mount);

        var reply = await Invoke<Task<CliRelay.Response>>(rig.Form, "CliUnmountAsync", "r");

        Assert.Equal(0, reply.ExitCode);
        AssertBackOnConfiguredLetter(rig, "C:");
    }

    // rclone can die just as the user clicks Unmount; its exit event is handled after the click.
    [Fact]
    public void CrashExit_ArrivingAfterAUserUnmount_DoesNotBringTheDriveBack() => WithUiThread(
        new Mount { RemoteName = "r", DriveLetter = "C:", AutoMount = true, UnmountedByUser = true },
        (form, rig, pump) =>
        {
            Field("lblStatus").SetValue(form, new Label());

            Invoke<object>(form, "MountService_MountExited", rig.Service,
                new MountExitedEventArgs(rig.Mount!.Id, 1, Array.Empty<string>(), false));
            Application.DoEvents();

            Assert.Empty((Dictionary<string, CancellationTokenSource>)Field("retryCts").GetValue(form)!);
        });

    // A deleted remote's mounts leave the list first: one whose rclone dies while it waits has nothing to report.
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "Disconnected a removed drive.")]
    public void Exit_OfARemovedMount_NamesNoMountId(bool intentional, string status) => WithUiThread(
        new Mount { RemoteName = "r", DriveLetter = "C:" },
        (form, rig, pump) =>
        {
            var label = new Label();
            Field("lblStatus").SetValue(form, label);

            Invoke<object>(form, "MountService_MountExited", rig.Service,
                new MountExitedEventArgs("removed-id", 1, Array.Empty<string>(), intentional));
            Application.DoEvents();

            Assert.Equal("", label.Text);
            Assert.Equal(status, string.Join("|", rig.Logged.Select(e => e.Message)));
        });

    // rclone that starts and then dies is a failed auto-mount too; an unmount or a clean exit is not.
    [Theory]
    [InlineData(1, false, true)]
    [InlineData(0, false, false)]
    [InlineData(1, true, false)]
    public void UnexpectedExit_MarksTheMountFailed(int exitCode, bool intentional, bool failed)
    {
        var mount = new Mount { RemoteName = "r", DriveLetter = "C:", AutoMount = true };
        WithUiThread(mount, (form, rig, pump) =>
        {
            Field("lblStatus").SetValue(form, new Label());
            try
            {
                Invoke<object>(form, "MountService_MountExited", rig.Service,
                    new MountExitedEventArgs(mount.Id, exitCode, Array.Empty<string>(), intentional));
                Application.DoEvents();

                Assert.Equal(failed, mount.MountFailed);
            }
            finally { Invoke<object>(form, "CancelAllRetries"); }
        });
    }

    // A log that says only "code 1" cannot be diagnosed: rclone's own reason goes with it, secrets removed.
    [Fact]
    public void UnexpectedExit_LogsRclonesReason()
    {
        var mount = new Mount { RemoteName = "r", DriveLetter = "C:", AutoMount = true };
        WithUiThread(mount, (form, rig, pump) =>
        {
            Field("lblStatus").SetValue(form, new Label());
            try
            {
                Invoke<object>(form, "MountService_MountExited", rig.Service, new MountExitedEventArgs(mount.Id, 1,
                    new[] { "2026/12/18 15:47:00 CRITICAL: Failed to create file system: couldn't login" }, false));
                Application.DoEvents();

                Assert.Contains(rig.Logged, e => e.Message.EndsWith("couldn't login", StringComparison.Ordinal));
            }
            finally { Invoke<object>(form, "CancelAllRetries"); }
        });
    }

    // Each exit starts a new retry loop: the wait must go on growing, not fall back to 2 s every time.
    [Theory]
    [InlineData(1, 2000)]
    [InlineData(2, 5000)]
    [InlineData(5, 60000)]
    [InlineData(40, 60000)]
    public void RetryDelay_GrowsWithTheMountsOwnCount(int attempt, int delayMs) =>
        Assert.Equal(delayMs, MainForm.RetryDelayMs(attempt));

    // Asking for a mount means "I want it up", also when it cannot start right now.
    [Theory]
    [InlineData("MountAsync")]
    [InlineData("MountFromTrayAsync")]
    [InlineData("CliMountAsync")]
    public async Task ManualMount_ThatStopsEarly_NoLongerCountsAsUnmountedByTheUser(string mount)
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        rig.Mount!.UnmountedByUser = true;
        // Nothing to start it with: no rclone for the button (without WinFsp it opens a dialog), no WinFsp for the others.
        Field(mount == "MountAsync" ? "mountService" : "winFspInfo").SetValue(rig.Form, null);

        await CloseMessageBox(() => Invoke<Task>(rig.Form, mount,
            mount == "CliMountAsync" ? new object[] { "r", CancellationToken.None } : new object[] { rig.Mount }));

        Assert.False(rig.Mount.UnmountedByUser);
    }

    private static string NotInConfig(string name) =>
        $"Account \"{name}\" is not in rclone's configuration. Edit this drive and pick an account.";

    // A mount whose remote the list lacks is started by nothing, and keeps its name: a similar name does
    // not count. StartMountAsync is what the remount after a rename calls.
    [Fact]
    public async Task MissingRemote_IsStartedByNothing()
    {
        var rig = NewRig(new Mount { RemoteName = "R", DriveLetter = UnusedLetter(), AutoMount = true });
        using var service = rig.Service;
        var mount = rig.Mount!;
        var letter = mount.DriveLetter;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3)); // first attempt is at 2 s

        var starts = await CountStarts(async () =>
        {
            await Invoke<Task>(rig.Form, "AutoMountOnStartupAsync");
            await Invoke<Task>(rig.Form, "RetryLoopAsync", mount, stop.Token);
            await Invoke<Task>(rig.Form, "MountFromTrayAsync", mount);
            var reply = await Invoke<Task<CliRelay.Response>>(rig.Form, "CliMountAsync", "R", CancellationToken.None);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Invoke<Task>(rig.Form, "StartMountAsync", mount));

            Assert.Equal((2, NotInConfig("R")), (reply.ExitCode, reply.Message));
            Assert.Equal(NotInConfig("R"), error.Message);
        });

        Assert.Equal(0, starts);
        Assert.Equal(NotInConfig("R"), Assert.Single(rig.Logged).Message); // the tray's attempt, nothing else
        Assert.Equal(("R", letter), (mount.RemoteName, mount.DriveLetter));
        Assert.Same(mount, Assert.Single(rig.Mounts));
    }

    [Fact]
    public async Task EmptyRemoteList_StartsNothing_AndDoesNotBlameTheMount()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        Field("remotes").SetValue(rig.Form, Array.Empty<RcloneRemote>());

        var starts = await CountStarts(async () =>
        {
            var reply = await Invoke<Task<CliRelay.Response>>(rig.Form, "CliMountAsync", "r", CancellationToken.None);

            Assert.Equal(2, reply.ExitCode);
            Assert.Contains("empty or could not be read", reply.Message);
            Assert.DoesNotContain("pick a remote", reply.Message);
        });

        Assert.Equal(0, starts);
    }

    // Waiting on would mount whatever storage a later remote of that name points at.
    [Fact]
    public async Task Remount_OfAMountWhoseRemoteIsGone_Ends()
    {
        var rig = NewRig(new Mount { RemoteName = "gone", DriveLetter = UnusedLetter(), AutoMount = true });
        using var service = rig.Service;
        var retries = (Dictionary<string, CancellationTokenSource>)Field("retryCts").GetValue(rig.Form)!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        retries[rig.Mount!.Id] = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();

        await Invoke<Task>(rig.Form, "RetryLoopAsync", rig.Mount, stop.Token);

        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        Assert.Empty(retries);

        Invoke<object>(rig.Form, "ScheduleRetry", rig.Mount); // a drop that arrives while the remote is gone
        Assert.Empty(retries);
    }

    [Fact]
    public async Task Remount_KeepsWaiting_WhileThereIsNoList()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter(), AutoMount = true });
        using var service = rig.Service;
        Field("remotes").SetValue(rig.Form, Array.Empty<RcloneRemote>());
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        var starts = await CountStarts(() => Invoke<Task>(rig.Form, "RetryLoopAsync", rig.Mount!, stop.Token));

        Assert.Equal(0, starts);
        Assert.True(stop.IsCancellationRequested, "the remount gave up");
    }

    // The retry sleeps between attempts, so the list read that loses the remote must end it: the name
    // may be back, as another storage, before the next attempt.
    [Fact]
    public async Task ListWithoutTheRemote_EndsAWaitingRemount_EvenIfTheNameComesBack()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter(), AutoMount = true });
        using var service = rig.Service;
        var retries = (Dictionary<string, CancellationTokenSource>)Field("retryCts").GetValue(rig.Form)!;

        var starts = await CountStarts(async () =>
        {
            Invoke<object>(rig.Form, "ScheduleRetry", rig.Mount!);
            Assert.Single(retries);

            Field("remotes").SetValue(rig.Form, new[] { new RcloneRemote { Name = "other" } });
            Invoke<object>(rig.Form, "ReportMountsWithLostRemotes");
            Field("remotes").SetValue(rig.Form, new[] { new RcloneRemote { Name = "r" } });
            await Task.Delay(3000); // the first attempt was due after 2 s
        });

        Assert.Equal(0, starts);
        Assert.Empty(retries);
    }

    [Fact]
    public async Task ManualMount_WithoutRclone_SaysItWasNotFound()
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        Field("mountService").SetValue(rig.Form, null);

        var shown = await CloseMessageBox(() => Invoke<Task>(rig.Form, "MountAsync", rig.Mount!));
        await Invoke<Task>(rig.Form, "MountFromTrayAsync", rig.Mount!);

        Assert.Contains("rclone.exe was not found", shown);
        Assert.Contains("rclone.exe was not found", Assert.Single(rig.Logged).Message);
    }

    // Redraws ask where rclone.conf is for every mount that names its own --config. After a failure they
    // must not start rclone again, which can block the window for 10 s each time; an action still asks.
    [Fact]
    public async Task FailedConfigLookup_IsRepeatedByActions_NotByRedraws()
    {
        static (string Exe, Func<int> Calls) FailingRclone()
        {
            var dir = Directory.CreateTempSubdirectory("rm-noconf-").FullName;
            var exe = Path.Combine(dir, "rclone.cmd");
            File.WriteAllText(exe, "@echo off\r\necho x>>\"%~dp0calls.log\"\r\nexit /b 1\r\n");
            var log = Path.Combine(dir, "calls.log");
            return (exe, () => File.Exists(log) ? File.ReadAllLines(log).Length : 0);
        }
        var first = FailingRclone();
        var second = FailingRclone();
        var rig = NewRig(new Mount { RemoteName = "elsewhere", DriveLetter = UnusedLetter(), ExtraFlags = "--config other.conf" });
        using var service = rig.Service;
        using var menu = new ContextMenuStrip();
        Field("trayMenu").SetValue(rig.Form, menu);
        void Redraw() => Invoke<object>(rig.Form, "TrayMenu_Opening", null!, new System.ComponentModel.CancelEventArgs());
        var saved = SettingsService.RcloneConfigPathOverride;
        SettingsService.SetRcloneExePath(first.Exe);
        try
        {
            Redraw();
            Redraw();
            Assert.Equal(1, first.Calls());

            await Assert.ThrowsAnyAsync<Exception>(() => Invoke<Task>(rig.Form, "StartMountAsync", rig.Mount!));
            var afterStart = first.Calls();
            Assert.True(afterStart > 1, "the start did not ask again");
            Redraw();
            Assert.Equal(afterStart, first.Calls());

            SettingsService.SetRcloneExePath(second.Exe);
            Redraw();
            Redraw();
            Assert.Equal(1, second.Calls());
        }
        finally { SettingsService.SetRcloneExePath(null); }
    }

    // Closes the message box that `act` opens on this thread, and returns the text it showed ("" for none).
    private static async Task<string> CloseMessageBox(Func<Task> act)
    {
        var thread = GetCurrentThreadId();
        var shown = new System.Text.StringBuilder();
        using var done = new CancellationTokenSource();
        var closer = Task.Run(() =>
        {
            while (!done.IsCancellationRequested)
            {
                EnumThreadWindows(thread, (window, _) =>
                {
                    if (Read(GetClassName, window) != "#32770") return true;
                    var text = "";
                    EnumChildWindows(window, (child, _) => { text += Read(GetWindowText, child) + " "; return true; }, IntPtr.Zero);
                    if (text.Trim().Length == 0) return true; // still being built
                    shown.Append(text);
                    PostMessage(window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
                Thread.Sleep(50);
            }
        });
        try { await act(); }
        finally { done.Cancel(); }
        await closer;
        return shown.ToString();

        static string Read(Func<IntPtr, System.Text.StringBuilder, int, int> get, IntPtr window)
        {
            var buffer = new System.Text.StringBuilder(1024);
            get(window, buffer, buffer.Capacity);
            return buffer.ToString();
        }
    }

    private delegate bool WindowVisitor(IntPtr window, IntPtr data);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowVisitor visit, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowVisitor visit, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    // rclone takes these from somewhere the app's list does not show: environment variables, or the file
    // that the mount's own --config names.
    [Theory]
    [InlineData("MountFromTrayAsync", "")]
    [InlineData("CliMountAsync", "")]
    [InlineData("AutoMountOnStartupAsync", "")]
    [InlineData("RetryLoopAsync", "")]
    [InlineData("CliMountAsync", "--config other.conf")]
    public async Task RemoteOutsideTheList_IsStarted(string path, string flags)
    {
        const string variable = "RCLONE_CONFIG_MNT-ENV_TYPE";
        var rig = NewRig(new Mount { RemoteName = "Mnt-Env", DriveLetter = UnusedLetter(), AutoMount = true, ExtraFlags = flags });
        using var service = rig.Service;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var saved = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, flags.Length == 0 ? "local" : null);
        try
        {
            var starts = await CountStarts(() => path switch
            {
                "AutoMountOnStartupAsync" => Invoke<Task>(rig.Form, path),
                "RetryLoopAsync" => Invoke<Task>(rig.Form, path, rig.Mount!, stop.Token),
                "CliMountAsync" => Invoke<Task>(rig.Form, path, "Mnt-Env", CancellationToken.None),
                _ => Invoke<Task>(rig.Form, path, rig.Mount!),
            });

            Assert.True(starts > 0, "rclone was not started");
        }
        finally { Environment.SetEnvironmentVariable(variable, saved); }
    }

    // rclone.exe does not exist, so each attempt to start it throws: count those.
    private static async Task<int> CountStarts(Func<Task> act)
    {
        var starts = 0;
        void Seen(object? _, FirstChanceExceptionEventArgs e)
        {
            if (e.Exception is System.ComponentModel.Win32Exception && e.Exception.StackTrace?.Contains("Process.Start") == true)
                Interlocked.Increment(ref starts);
        }
        AppDomain.CurrentDomain.FirstChanceException += Seen;
        try { await act(); }
        finally { AppDomain.CurrentDomain.FirstChanceException -= Seen; }
        return starts;
    }

    // The UI thread takes no messages here: the request must still end, and not run once it does.
    [Fact]
    public void CliRequest_ToABusyUiThread_EndsOnCancel_AndNeverRunsLater() => WithUiThread(
        new Mount { RemoteName = "r", DriveLetter = "C:" },
        (form, rig, pump) =>
        {
            using var stop = new CancellationTokenSource(300);
            var call = Task.Run(() => Invoke<Task<CliRelay.Response>>(
                form, "HandleCliRequestAsync", new CliRelay.Request(CliRelay.Command.Mount, "r"), stop.Token));
            var ended = EndsWithoutPumping(call);
            Application.DoEvents(); // the UI thread is free again

            Assert.True(ended, "the CLI request ignored its cancellation");
            Assert.True(call.IsCanceled);
            Assert.Empty(rig.Logged);
        });

    // A rename that fails, or whose update then fails, still brings the unmounted drives back.
    [Theory]
    [InlineData("new", "new")] // renamed, then the update fails: there is no rclone.exe
    [InlineData("taken", "r")] // the rename itself is refused
    public async Task EditRemote_ThatFails_RemountsUnderTheNameInRcloneConf(string newName, string inConf)
    {
        var rig = NewRig(new Mount { RemoteName = "r", DriveLetter = UnusedLetter() });
        using var service = rig.Service;
        var mount = rig.Mount!;
        Field("jobs").SetValue(rig.Form, new List<TransferJob>());
        Field("configService").SetValue(rig.Form, new RcloneConfigService(NoRclone));
        var conf = SettingsService.ResolveRcloneConfigPath();
        Assert.StartsWith(TestIsolation.Dir, conf);
        Directory.CreateDirectory(Path.GetDirectoryName(conf)!);
        File.WriteAllText(conf, "[r]\r\ntype = local\r\n\r\n[taken]\r\ntype = local\r\n");
        try
        {
            await Assert.ThrowsAnyAsync<Exception>(() => Invoke<Task>(rig.Form, "RenameAndUpdateRemoteAsync",
                "r", newName, new List<Mount> { mount }, new Dictionary<string, string>(), new HashSet<string>()));

            Assert.Equal(inConf, mount.RemoteName);
            Assert.Single(rig.Logged, e => e.Message.StartsWith($"Remount of {mount.DriveLetter} failed"));
        }
        finally { File.Delete(conf); }
    }

    [Fact]
    public void CliRequest_TheUiThreadDoesNotTakeUp_IsAnsweredBusy_AndNeverRunsLater() => WithUiThread(
        null,
        (form, rig, pump) =>
        {
            var ran = false;
            Func<Task<CliRelay.Response>> command = () => { ran = true; return Task.FromResult(new CliRelay.Response(0, "")); };
            var call = Task.Run(() => Invoke<Task<CliRelay.Response>>(
                form, "OnUiThreadAsync", command, TimeSpan.FromMilliseconds(200), CancellationToken.None));
            var ended = EndsWithoutPumping(call);
            Application.DoEvents();

            Assert.True(ended, "the CLI request was not answered");
            var reply = call.GetAwaiter().GetResult();
            Assert.Equal(5, reply.ExitCode);
            Assert.Contains("busy (a dialog is open", reply.Message);
            Assert.False(ran);
        });

    // The wait is for the start only: a command that takes longer still gets its own reply.
    [Fact]
    public void CliRequest_ThatStarted_IsAnsweredHoweverLongItTakes() => WithUiThread(
        null,
        (form, rig, pump) =>
        {
            Func<Task<CliRelay.Response>> command = async () =>
            {
                await Task.Delay(2500);
                return new CliRelay.Response(0, "done");
            };
            var call = Task.Run(() => Invoke<Task<CliRelay.Response>>(
                form, "OnUiThreadAsync", command, TimeSpan.FromSeconds(1), CancellationToken.None));
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!call.IsCompleted && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }

            Assert.True(call.IsCompleted, "the CLI request was not answered");
            Assert.Equal("done", call.GetAwaiter().GetResult().Message);
        });

    private static bool EndsWithoutPumping(Task call)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!call.IsCompleted && DateTime.UtcNow < deadline) Thread.Sleep(10);
        return call.IsCompleted;
    }

    // A running mount needs a process: a cmd.exe waiting on its input stands in for rclone.
    internal static void PretendMounted(RcloneMountService service, Mount mount, int rcPort = 0)
    {
        var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c set /p x=")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        var type = typeof(RcloneMountService).GetNestedType("MountProcess", BindingFlags.NonPublic)!;
        var processes = (IDictionary)typeof(RcloneMountService).GetField("processes", Private)!.GetValue(service)!;
        processes[mount.Id] = Activator.CreateInstance(type, process, 1, rcPort); // port 0: no rclone to ask
        Assert.True(service.IsMounted(mount));
    }

    private sealed record Rig(MainForm Form, Mount? Mount, List<Mount> Mounts, RcloneMountService Service,
        Dictionary<string, string> Configured, List<(string Message, int Thread)> Logged);

    private static void AssertBackOnConfiguredLetter(Rig rig, string letter)
    {
        Assert.Equal(letter, rig.Mount!.DriveLetter);
        Assert.Empty(rig.Configured);
    }

    private static string UnusedLetter()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        return "ZYXWVUTSRQPONMLK".First(c => !used.Contains(c)) + ":";
    }

    // As in UiTextTests: never run MainForm's constructor. Set only what the mount paths read.
    private static Rig NewRig(Mount? mount)
    {
        Assert.StartsWith(TestIsolation.Dir, RcloneConfigPassword.FilePath);
        var form = (MainForm)RuntimeHelpers.GetUninitializedObject(typeof(MainForm));
        typeof(Form).GetConstructor(Type.EmptyTypes)!.Invoke(form, null);
        GC.SuppressFinalize(form);
        void Set(string name, object value) => Field(name).SetValue(form, value);

        var log = new ActivityLog();
        var logged = new List<(string Message, int Thread)>();
        log.Appended += e => logged.Add((e.Message, Environment.CurrentManagedThreadId));
        var mounts = new List<Mount> { mount! };
        var configured = new Dictionary<string, string>();
        var service = new RcloneMountService(NoRclone);
        Set("mounts", mounts);
        Set("remotes", new[] { new RcloneRemote { Name = "r", Type = "local" } });
        Set("configuredDriveLetters", configured);
        Set("retryCts", new Dictionary<string, CancellationTokenSource>());
        Set("detachedMountIds", new HashSet<string>());
        Set("activityLog", log);
        Set("mountService", service);
        Set("winFspInfo", RuntimeHelpers.GetUninitializedObject(Field("winFspInfo").FieldType));
        return new Rig(form, mount, mounts, service, configured, logged);
    }

    private static FieldInfo Field(string name) => typeof(MainForm).GetField(name, Private)!;

    private static T Invoke<T>(MainForm form, string name, params object[] args)
    {
        var method = typeof(MainForm).GetMethod(name, Private)!;
        // Optional parameters left out take their defaults.
        var all = args.Concat(Enumerable.Repeat<object>(Type.Missing, method.GetParameters().Length - args.Length)).ToArray();
        return (T)method.Invoke(form, all)!;
    }

    // Runs `test` on an STA thread that owns the form's (never shown) window handle. `pump` sends a
    // request from another thread, as the pipe server does, and pumps messages until it is answered.
    private static void WithUiThread(Mount? mount, Action<MainForm, Rig, Func<CliRelay.Request, CliRelay.Response>> test)
    {
        ExceptionDispatchInfo? failure = null;
        var ui = new Thread(() =>
        {
            try
            {
                var rig = NewRig(mount);
                using var service = rig.Service;
                using var form = rig.Form;
                _ = form.Handle;
                test(form, rig, request =>
                {
                    var call = Task.Run(() => Invoke<Task<CliRelay.Response>>(
                        form, "HandleCliRequestAsync", request, CancellationToken.None));
                    var deadline = DateTime.UtcNow.AddSeconds(10);
                    while (!call.IsCompleted && DateTime.UtcNow < deadline)
                    {
                        Application.DoEvents();
                        Thread.Sleep(10);
                    }
                    Assert.True(call.IsCompleted, "the CLI request was not answered");
                    return call.GetAwaiter().GetResult();
                });
            }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
        });
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        ui.Join();
        failure?.Throw();
    }
}

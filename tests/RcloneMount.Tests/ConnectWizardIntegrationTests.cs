using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// "Add account" opens the connect wizard, and the app does what the wizard ended with.
[Collection(nameof(SharedStatics))] // saves settings
public class ConnectWizardIntegrationTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private const string Providers = """{"providers":[{"Name":"drive","Description":"Google Drive","Prefix":"drive","Options":[]},{"Name":"ftp","Description":"FTP","Prefix":"ftp","Options":[]}]}""";

    // The app with a fake rclone: it logs every call, lists the providers, and dumps `dump` as the config.
    private sealed class App
    {
        public required MainForm Form { get; init; }
        public required string Dir { get; init; }
        public required List<ActivityEntry> Log { get; init; }
        public required JobQueueService Queue { get; init; }
        public List<ConnectWizardForm> Wizards { get; } = new();
        public string Calls => File.Exists(Path.Combine(Dir, "calls.log")) ? File.ReadAllText(Path.Combine(Dir, "calls.log")) : "";
        public List<TransferJob> Jobs => (List<TransferJob>)Get(Form, "jobs")!;
        public List<Mount> Mounts => (List<Mount>)Get(Form, "mounts")!;

        // Each wizard the app opens is answered here instead of being shown.
        public void Answer(params Action<ConnectWizardForm>[] answers) =>
            Set(Form, "showWizard", new Func<ConnectWizardForm, DialogResult>(w =>
            {
                Wizards.Add(w);
                answers[Wizards.Count - 1](w);
                return DialogResult.None;
            }));

        public void AddAccount() => Call(Form, "AddAccountAsync", WizardStep.Kind, null);
    }

    private static App NewApp(string dump = "{}")
    {
        var dir = Directory.CreateTempSubdirectory("rm-fake-wizard-").FullName;
        File.WriteAllText(Path.Combine(dir, "providers.json"), Providers);
        File.WriteAllText(Path.Combine(dir, "dump.json"), dump);
        var exe = Path.Combine(dir, "rclone.cmd");
        File.WriteAllText(exe, "@echo off\r\necho %*>>\"%~dp0calls.log\"\r\n"
            + "if \"%1\"==\"rc\" (type \"%~dp0providers.json\" & exit /b 0)\r\n"
            + "if \"%2\"==\"dump\" (type \"%~dp0dump.json\" & exit /b 0)\r\n"
            + "if \"%1\"==\"lsjson\" (echo [] & exit /b 0)\r\n"
            + "exit /b 0\r\n");

        var form = Shell();
        var log = new ActivityLog();
        var entries = new List<ActivityEntry>();
        log.Appended += entries.Add;
        Set(form, "activityLog", log);
        Set(form, "configuredDriveLetters", new Dictionary<string, string>(StringComparer.Ordinal));
        Set(form, "detachedMountIds", new HashSet<string>());
        Call(form, "BuildMountsTab", new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 532) });
        Call(form, "BuildJobsTab", new Panel { Size = new Size(LayoutMetrics.TabHostWidth, 532) });
        var queue = new JobQueueService(new RcloneJobService("unused.exe")) { MaxConcurrent = 0 }; // nothing runs
        Set(form, "jobQueue", queue);
        Set(form, "configService", new RcloneConfigService(exe));
        return new App { Form = form, Dir = dir, Log = entries, Queue = queue };
    }

    private static T Of<T>(ConnectWizardForm w, string field) => (T)typeof(ConnectWizardForm).GetField(field, Private)!.GetValue(w)!;

    // What the wizard ends with, set as its own Finish and close would set it.
    private static void End(ConnectWizardForm w, WizardOutcome outcome, JobSpec? job = null, TransferJob? saved = null, Mount? mount = null)
    {
        typeof(ConnectWizardForm).GetProperty(nameof(ConnectWizardForm.Outcome))!.SetValue(w, outcome);
        typeof(ConnectWizardForm).GetProperty(nameof(ConnectWizardForm.ResultJob))!.SetValue(w, job);
        typeof(ConnectWizardForm).GetProperty(nameof(ConnectWizardForm.ResultSavedJob))!.SetValue(w, saved);
        typeof(ConnectWizardForm).GetProperty(nameof(ConnectWizardForm.ResultMount))!.SetValue(w, mount);
    }

    // Answers the app's own modal windows (the provider picker, the account form) as they open.
    private static System.Windows.Forms.Timer AnswerDialogs(Func<Form, bool> answer, out List<Form> seen)
    {
        var opened = seen = new List<Form>();
        var poll = new System.Windows.Forms.Timer { Interval = 20 };
        poll.Tick += (_, _) =>
        {
            foreach (var dialog in Application.OpenForms.Cast<Form>().Where(d => d.Visible && d is ChooseProviderForm or EditRemoteForm).ToList())
            {
                if (opened.Contains(dialog)) continue;
                opened.Add(dialog);
                if (!answer(dialog)) dialog.Close();
            }
        };
        poll.Start();
        return poll;
    }

    // ---- opening ----

    [Fact]
    public void AddAccount_OpensTheWizard() => Sta(() =>
    {
        var app = NewApp();
        Set(app.Form, "remotes", new[] { new RcloneRemote { Name = "old", Type = "sftp" } });
        app.Mounts.Add(new Mount { RemoteName = "old", DriveLetter = "Q:" });
        Set(app.Form, "rcloneInfo", new RcloneInfo("rclone.exe", "rclone v1.74.2"));
        var writesDuringChange = -1;
        app.Answer(w =>
        {
            Assert.Equal("Add account", w.Text);
            Assert.Equal(WizardStep.Kind, Of<WizardStep>(w, "startStep"));
            Assert.Null(Of<string?>(w, "existingAccount"));
            Assert.Equal(new[] { "old" }, Of<string[]>(w, "takenNames"));
            Assert.True(Of<bool>(w, "pinIgnored")); // the app's rclone version reaches the wizard

            // Free letters as the add-drive form offers them: none Windows or another drive has.
            var letters = Of<string[]>(w, "freeDriveLetters");
            var windows = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0]) + ":").ToHashSet();
            Assert.NotEmpty(letters);
            Assert.All(letters, l => Assert.Matches("^[D-Z]:$", l));
            Assert.DoesNotContain("Q:", letters);
            Assert.Empty(letters.Intersect(windows));

            // The account is made through rclone, guarded like every other change of the app's accounts.
            var session = Of<ConnectSession>(w, "session");
            var backend = (IConnectBackend)typeof(ConnectSession).GetFields(Private).Single(f => f.FieldType == typeof(IConnectBackend)).GetValue(session)!;
            Assert.IsType<RcloneConnectBackend>(backend);
            var change = (Func<Func<Task>, Task>)typeof(RcloneConnectBackend).GetFields(Private)
                .Single(f => f.FieldType == typeof(Func<Func<Task>, Task>)).GetValue(backend)!;
            Finish(change(() =>
            {
                writesDuringChange = (int)Get(app.Form, "remoteWritesActive")!;
                return Task.CompletedTask;
            }));

            // The server's folders come from rclone, for the account and folder asked.
            var listFolders = Of<Func<string, string, CancellationToken, Task<IReadOnlyList<string>>>>(w, "listFolders");
            var listed = listFolders("old", "www", CancellationToken.None);
            Finish(listed);
            Assert.Empty(listed.Result);
        });

        app.AddAccount();

        Assert.Single(app.Wizards);
        Assert.Equal(1, writesDuringChange);
        Assert.Contains("lsjson old:www --dirs-only", app.Calls);
        Assert.DoesNotContain("config create", app.Calls);
    });

    // Turning the one-login pin off is an account change like the others: rclone's update, inside the guard.
    [Fact]
    public async Task TheBackendsUpdate_RunsConfigUpdate_InsideTheChangeGuard()
    {
        var dir = Directory.CreateTempSubdirectory("rm-fake-update-").FullName;
        try
        {
            var exe = Path.Combine(dir, "rclone.cmd");
            File.WriteAllText(exe, "@echo off\r\necho %*>>\"%~dp0calls.log\"\r\nexit /b 0\r\n");
            var guarded = 0;
            var backend = new RcloneConnectBackend(new RcloneConfigService(exe), async write => { guarded++; await write(); });

            await backend.UpdateAsync("srv", new Dictionary<string, string> { ["pin_host_key"] = "false" });

            Assert.Equal(1, guarded);
            Assert.Contains("config update srv pin_host_key=false --non-interactive", File.ReadAllText(Path.Combine(dir, "calls.log")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void AddAccount_Button_IsWiredToTheWizard() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w => End(w, WizardOutcome.Cancelled));

        typeof(MainForm).GetMethod("BtnAddRemote_Click", Private)!.Invoke(app.Form, new object?[] { null, EventArgs.Empty });
        PumpUntil(() => app.Log.Any(e => e.Message.StartsWith("Loaded "))); // the click's work, to its end
        Assert.Single(app.Wizards);
    });

    [Fact]
    public void RcloneMissing_StillShowsLocateMessage() => Sta(() =>
    {
        var app = NewApp();
        typeof(MainForm).GetField("configService", Private)!.SetValue(app.Form, null);
        app.Answer(w => End(w, WizardOutcome.Cancelled));

        var shown = CloseMessageBox(app.AddAccount);

        Assert.Contains("Locate rclone.exe first.", shown);
        Assert.Empty(app.Wizards);
    });

    // ---- leaving for the full form ----

    [Fact]
    public void FullFormOutcome_OpensTheProviderPickerFlow() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w => End(w, WizardOutcome.UseFullForm));
        using var answering = AnswerDialogs(_ => false, out var dialogs); // closed: nothing is made

        app.AddAccount();

        Assert.IsType<ChooseProviderForm>(Assert.Single(dialogs));
        Assert.Contains("rc --loopback config/providers", app.Calls);
        Assert.DoesNotContain("config create", app.Calls);
        Assert.Single(app.Wizards);
    });

    [Fact]
    public void FullFormOutcome_WithFtpChosen_OpensTheFtpForm() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w =>
        {
            Of<RadioButton>(w, "rdoFtp").Checked = true;
            End(w, WizardOutcome.UseFullForm);
        });
        using var answering = AnswerDialogs(_ => false, out var dialogs);

        app.AddAccount();

        Assert.IsType<EditRemoteForm>(Assert.Single(dialogs)); // no picker: FTP was chosen
        Assert.Contains("FTP", dialogs[0].Text, StringComparison.OrdinalIgnoreCase);
    });

    [Fact]
    public void UseOtherProvider_PicksProvider_CreatesAccount_ThenContinuesAtTheFolderStep() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w => End(w, WizardOutcome.UseOtherProvider), w => End(w, WizardOutcome.Cancelled));
        using var answering = AnswerDialogs(dialog =>
        {
            if (dialog is ChooseProviderForm picker)
            {
                var drive = new RcloneProvider { Name = "drive", Description = "Google Drive", Prefix = "drive" };
                typeof(ChooseProviderForm).GetProperty(nameof(ChooseProviderForm.Selected))!.SetValue(picker, drive);
                picker.DialogResult = DialogResult.OK;
                return true;
            }
            var editor = (EditRemoteForm)dialog;
            editor.PresetRemoteName("gdrive");
            ((Button)editor.AcceptButton!).PerformClick();
            return true;
        }, out var dialogs);

        app.AddAccount();

        Assert.Equal(2, dialogs.Count);
        Assert.Contains("config create gdrive drive", app.Calls);
        Assert.Equal(2, app.Wizards.Count);
        var next = app.Wizards[1];
        Assert.Equal(WizardStep.Folder, Of<WizardStep>(next, "startStep"));
        Assert.Equal("gdrive", Of<string?>(next, "existingAccount"));
        Assert.Equal("gdrive", next.State.Account);
        Assert.DoesNotContain("config delete", app.Calls); // a cancel there keeps the account it did not make
    });

    [Fact]
    public void UseOtherProvider_WhenTheBrowserSignInIsSkipped_DoesNotOpenTheWizardAgain() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w => End(w, WizardOutcome.UseOtherProvider));
        using var answering = AnswerDialogs(dialog =>
        {
            if (dialog is ChooseProviderForm picker)
            {
                var onedrive = new RcloneProvider
                {
                    Name = "onedrive", Description = "OneDrive", Prefix = "onedrive",
                    Options = { new RcloneProviderOption { Name = "token", Hide = 1 } }, // signed in through the browser
                };
                typeof(ChooseProviderForm).GetProperty(nameof(ChooseProviderForm.Selected))!.SetValue(picker, onedrive);
                picker.DialogResult = DialogResult.OK;
                return true;
            }
            var editor = (EditRemoteForm)dialog;
            editor.PresetRemoteName("od");
            ((Button)editor.AcceptButton!).PerformClick();
            return true;
        }, out _);

        var asked = CloseMessageBox(app.AddAccount); // "Open your browser…?": No

        Assert.Contains("uses OAuth", asked);
        Assert.Contains("config create od onedrive", app.Calls);
        Assert.Single(app.Wizards); // its folders could not be listed yet
        Assert.Contains(app.Log, e => e.Message.Contains("Sign-in for od skipped"));
    });

    [Fact]
    public void AddAccount_WhileOneIsStillRunning_OpensNoSecondWizard() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w => End(w, WizardOutcome.Cancelled), w => End(w, WizardOutcome.Cancelled));
        void Click() => typeof(MainForm).GetMethod("BtnAddRemote_Click", Private)!.Invoke(app.Form, new object?[] { null, EventArgs.Empty });
        bool Read() => app.Log.Any(e => e.Message.StartsWith("Loaded "));

        Click(); // the wizard closed; the account list is still being read
        Assert.False(Read());
        Click();
        PumpUntil(Read);
        Assert.Single(app.Wizards);

        app.Log.Clear();
        Click(); // done: the next click opens it again
        PumpUntil(Read);
        Assert.Equal(2, app.Wizards.Count);
    });

    // ---- finished ----

    [Fact]
    public void Finished_Copy_SavesAJobAndQueuesItNow() => Sta(() =>
    {
        var app = NewApp("""{"portal3":{"type":"sftp","host":"portal3.example.com"}}""");
        var spec = new JobSpec
        {
            Operation = TransferOperation.Copy, SourceRemote = "", SourcePath = @"C:\site", DestRemote = "portal3", DestPath = "public_html",
        };
        var saved = new TransferJob
        {
            Name = "Upload to portal3", Operation = "Copy", SourceRemote = "", SourcePath = @"C:\site", DestRemote = "portal3", DestPath = "public_html",
        };
        app.Answer(w => End(w, WizardOutcome.Finished, spec, saved));

        app.AddAccount();

        var job = Assert.Single(app.Jobs);
        Assert.Same(saved, job);
        Assert.False(job.DryRun);
        var run = Assert.Single(app.Queue.Snapshot());
        Assert.Equal((spec, "Upload to portal3", job.Id), (run.Spec, run.DisplayName, run.JobId));
        Assert.False(run.Spec.DryRun);
        Assert.Contains("portal3", ((IReadOnlyList<RcloneRemote>)Get(app.Form, "remotes")!).Select(r => r.Name)); // read before the run is checked
        Assert.Contains(SettingsService.LoadSync().Jobs, j => j.Id == job.Id);
        Assert.Empty(app.Mounts);
    });

    [Fact]
    public void Finished_Drive_AddsAMountAndSavesSettings() => Sta(() =>
    {
        var app = NewApp("""{"portal3":{"type":"sftp","host":"portal3.example.com"}}""");
        var mount = new Mount { RemoteName = "portal3", RemotePath = "public_html", DriveLetter = "X:", AutoMount = false };
        app.Answer(w => End(w, WizardOutcome.Finished, mount: mount));

        app.AddAccount();

        Assert.Same(mount, Assert.Single(app.Mounts));
        var stored = Assert.Single(SettingsService.LoadSync().Mounts, m => m.Id == mount.Id);
        Assert.Equal(("portal3", "public_html", "X:"), (stored.RemoteName, stored.RemotePath, stored.DriveLetter));
        Assert.Empty(app.Jobs);
        Assert.Empty(app.Queue.Snapshot());
    });

    [Fact]
    public void Cancelled_ChangesNoJobsMountsOrAccounts() => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w => End(w, WizardOutcome.Cancelled));

        app.AddAccount();

        Assert.Empty(app.Jobs);
        Assert.Empty(app.Mounts);
        Assert.Empty(app.Queue.Snapshot());
        Assert.DoesNotContain("config create", app.Calls);
        Assert.DoesNotContain("config delete", app.Calls);
        Assert.Contains("config dump", app.Calls); // the account list is read again after every outcome
        Assert.DoesNotContain(app.Log, e => e.Level == ActivityLevel.Error);
    });

    // Every close but Finished takes the account back, so each can leave one behind.
    [Theory]
    [InlineData(WizardOutcome.Cancelled)]
    [InlineData(WizardOutcome.UseFullForm)]
    [InlineData(WizardOutcome.UseOtherProvider)]
    public void AnAccountThatCouldNotBeRemoved_IsNamed(WizardOutcome outcome) => Sta(() =>
    {
        var app = NewApp();
        app.Answer(w =>
        {
            End(w, outcome);
            typeof(ConnectWizardForm).GetProperty(nameof(ConnectWizardForm.CreatedAccount))!.SetValue(w, "portal3");
        });
        using var answering = AnswerDialogs(_ => false, out _); // the full form, closed

        app.AddAccount();

        var error = Assert.Single(app.Log, e => e.Level == ActivityLevel.Error);
        Assert.Contains("\"portal3\"", error.Message);
    });

    // ---- the dry run behind the review step ----

    private static string FakeJobRclone(params string[] lines)
    {
        var dir = Directory.CreateTempSubdirectory("rm-fake-preview-").FullName;
        var exe = Path.Combine(dir, "rclone.cmd");
        File.WriteAllText(exe, "@echo off\r\necho %*>>\"%~dp0calls.log\"\r\n" + string.Join("\r\n", lines) + "\r\n");
        return exe;
    }

    private static string Notice(string name, string verb) => $"echo 2026/01/01 00:00:00 NOTICE: {name}: Skipped {verb} as --dry-run is set (size 1)>&2";

    private static readonly JobSpec DryRun = new()
    {
        Operation = TransferOperation.Sync, SourcePath = @"C:\site", DestRemote = "portal3", DestPath = "public_html", DryRun = true,
    };

    private static Task<WizardPreviewResult> Preview(string exe, JobSpec spec, CancellationToken ct) =>
        (Task<WizardPreviewResult>)typeof(MainForm).GetMethod("PreviewUploadAsync", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object?[] { new RcloneJobService(exe), spec, ct })!;

    [Fact]
    public async Task Preview_CountsEveryAction_DeletesIncluded()
    {
        var exe = FakeJobRclone(Notice("a.txt", "copy"), Notice("b.txt", "copy"), Notice("old/old.txt", "delete"),
            Notice("sub", "set directory modification time"), Notice("old", "remove directory"), "exit /b 0");

        var found = await Preview(exe, DryRun, CancellationToken.None);

        Assert.Equal(new WizardPreviewResult(4, 1, 1), found);
        var call = File.ReadAllText(Path.Combine(Path.GetDirectoryName(exe)!, "calls.log"));
        Assert.StartsWith(@"sync C:\site portal3:public_html", call);
        Assert.Contains("--dry-run", call);
    }

    // A dry run stopped part-way can still end with exit 0 and the files it got to: that is no count to offer a sync on.
    [Fact]
    public async Task Preview_Cancelled_Throws_NeverPartialCounts()
    {
        var exe = FakeJobRclone(Notice("a.txt", "copy"), "ping -n 3 127.0.0.1 >nul", Notice("old.txt", "delete"), "exit /b 0");
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Preview(exe, DryRun, stop.Token));
    }

    [Fact]
    public async Task Preview_ThatFailed_Throws_WithRclonesError_NotCounts()
    {
        var exe = FakeJobRclone(Notice("a.txt", "copy"), Notice("old.txt", "delete"),
            "echo 2026/01/01 00:00:00 ERROR : site: error reading source root directory: access denied>&2",
            "echo Transferred:   0 B / 0 B, -, 0 B/s, ETA ->&2",
            "exit /b 3");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Preview(exe, DryRun, CancellationToken.None));

        Assert.Equal("ERROR : site: error reading source root directory: access denied", error.Message);
    }

    [Fact]
    public async Task Preview_ThatFailed_WithoutAnErrorLine_SaysTheExitCode()
    {
        var exe = FakeJobRclone(Notice("a.txt", "copy"),
            "echo Transferred:   0 B / 0 B, -, 0 B/s, ETA ->&2",
            "echo Elapsed time:         0.1s>&2",
            "exit /b 3");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Preview(exe, DryRun, CancellationToken.None));

        Assert.Equal("rclone stopped with exit code 3.", error.Message); // a stats line is no reason
    }

    // rclone's own words: folder dates and empty folders are not uploads, and a folder removal is not hidden.
    [Fact]
    public async Task Preview_OfARealSync_CountsFiles_AndFolderRemovalsApart()
    {
        if (RealRclone.Exe is not { } exe) return;
        var root = Directory.CreateTempSubdirectory("rm-preview-").FullName;
        var src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(root, "dst")).FullName;
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        File.WriteAllText(Path.Combine(src, "sub", "b.txt"), "b");
        Directory.CreateDirectory(Path.Combine(dst, "old"));
        File.WriteAllText(Path.Combine(dst, "old", "old.txt"), "old");
        Directory.CreateDirectory(Path.Combine(dst, "empty"));
        File.WriteAllText(Path.Combine(root, "empty.conf"), "");
        var spec = DryRun with { SourcePath = src, DestRemote = "", DestPath = dst, ExtraArgs = new[] { "--config", Path.Combine(root, "empty.conf") } };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));

        // 2 uploads, 1 file and 2 folders deleted.
        Assert.Equal(new WizardPreviewResult(5, 1, 2), await Preview(exe, spec, timeout.Token));

        // The server already has the files; only an empty folder goes.
        Directory.Delete(Path.Combine(dst, "old"), true);
        Directory.CreateDirectory(Path.Combine(dst, "sub"));
        foreach (var file in new[] { "a.txt", Path.Combine("sub", "b.txt") })
        {
            File.Copy(Path.Combine(src, file), Path.Combine(dst, file));
            File.SetLastWriteTimeUtc(Path.Combine(dst, file), File.GetLastWriteTimeUtc(Path.Combine(src, file)).AddHours(-1)); // only the date differs
        }
        var found = await Preview(exe, spec, timeout.Token);
        Assert.Equal(new WizardPreviewResult(1, 0, 1), found);
        Assert.Equal("Delete 1 folder", WizardPreview.ButtonText(WizardGoal.KeepInSync, found.Total - found.Deletes - found.FolderDeletes, found.Deletes, "", found.FolderDeletes));
    }

    [Fact]
    public async Task Preview_NeverRunsARealUpload()
    {
        var exe = FakeJobRclone("exit /b 0");

        await Assert.ThrowsAsync<ArgumentException>(() => Preview(exe, DryRun with { DryRun = false }, CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "calls.log")));
    }

    // ---- message boxes ----

    // Runs `act` on this thread and closes each message box it opens (No to a question); returns their text ("" for none).
    private static string CloseMessageBox(Action act)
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
                    var yesNo = false;
                    EnumChildWindows(window, (child, _) =>
                    {
                        var part = Read(GetWindowText, child);
                        yesNo |= part == "&No";
                        text += part + " ";
                        return true;
                    }, IntPtr.Zero);
                    if (text.Trim().Length == 0) return true; // still being built
                    lock (shown) shown.Append(text);
                    // A Yes/No box has no close: it is answered No.
                    if (yesNo) PostMessage(window, 0x0111 /* WM_COMMAND */, (IntPtr)7 /* IDNO */, IntPtr.Zero);
                    else PostMessage(window, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
                Thread.Sleep(50);
            }
        });
        try { act(); }
        finally { done.Cancel(); }
        closer.Wait();
        lock (shown) return shown.ToString();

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
}

using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using RcloneMount.Models;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// A wrong flag here deletes files for good: anything that cannot be determined must give none.
public class HardDeleteTests
{
    private static readonly (string Type, string Flag)[] Options =
    {
        ("mega", "--mega-hard-delete"),
        ("onedrive", "--onedrive-hard-delete"),
        ("b2", "--b2-hard-delete"),
        ("jottacloud", "--jottacloud-hard-delete"),
        ("yandex", "--yandex-hard-delete"),
        ("drime", "--drime-hard-delete"),
        ("quatrix", "--quatrix-hard-delete"),
        ("sugarsync", "--sugarsync-hard-delete"),
        ("drive", "--drive-use-trash=false"),
        ("pikpak", "--pikpak-use-trash=false"),
    };

    private static readonly string[] NoFlags = Array.Empty<string>();

    private static RcloneRemote Remote(string name, string type, string? key = null, string value = "")
    {
        var remote = new RcloneRemote { Name = name, Type = type };
        if (key is not null) remote.Parameters[key] = value;
        return remote;
    }

    private static IReadOnlyList<DeleteSide> SyncTo(string dest, params RcloneRemote[] remotes) =>
        HardDeletePolicy.Sides(TransferOperation.Sync, "", dest, remotes, NoFlags, otherConfig: false);

    [Theory]
    [InlineData("mega", "--mega-hard-delete")]
    [InlineData("onedrive", "--onedrive-hard-delete")]
    [InlineData("b2", "--b2-hard-delete")]
    [InlineData("jottacloud", "--jottacloud-hard-delete")]
    [InlineData("yandex", "--yandex-hard-delete")]
    [InlineData("drime", "--drime-hard-delete")]
    [InlineData("quatrix", "--quatrix-hard-delete")]
    [InlineData("sugarsync", "--sugarsync-hard-delete")]
    [InlineData("drive", "--drive-use-trash=false")]
    [InlineData("pikpak", "--pikpak-use-trash=false")]
    public void Args_PerType(string type, string flag) =>
        Assert.Equal(new[] { flag }, HardDeletePolicy.Args(SyncTo("rem", Remote("rem", type))));

    [Fact]
    public void SftpAndLocal_AreAlreadyPermanent()
    {
        foreach (var sides in new[] { SyncTo("rem", Remote("rem", "sftp")), SyncTo("rem", Remote("rem", "local")), SyncTo("") })
        {
            Assert.Equal(DeleteSupport.AlreadyPermanent, Assert.Single(sides).Support);
            Assert.Empty(HardDeletePolicy.Args(sides));
        }
    }

    [Fact]
    public void Dropbox_HasNoOption()
    {
        var sides = SyncTo("rem", Remote("rem", "dropbox"));

        Assert.Equal(new DeleteSide(false, "rem", "dropbox", DeleteSupport.None), Assert.Single(sides));
        Assert.Empty(HardDeletePolicy.Args(sides));
    }

    [Theory]
    [InlineData(TransferOperation.Copy, "--drive-use-trash=false")]
    [InlineData(TransferOperation.Sync, "--drive-use-trash=false")]
    [InlineData(TransferOperation.Move, "--mega-hard-delete --drive-use-trash=false")]
    [InlineData(TransferOperation.Check, "")]
    [InlineData(TransferOperation.CryptCheck, "")]
    [InlineData(TransferOperation.Bisync, "")]
    public void Sides_FollowTheOperation(TransferOperation op, string flags)
    {
        var remotes = new[] { Remote("src", "mega"), Remote("dst", "drive") };

        var sides = HardDeletePolicy.Sides(op, "src", "dst", remotes, NoFlags, otherConfig: false);

        var expected = flags.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected, HardDeletePolicy.Args(sides));
        Assert.Equal(expected.Length, sides.Count);
        Assert.Equal(expected.Length > 0, HardDeletePolicy.Applies(op));
        Assert.Equal(op == TransferOperation.Move, sides.Any(s => s.IsSource && s.Remote == "src"));
    }

    // Remote names have two letters or more: rclone reads "m:" as drive M:.
    [Fact]
    public void Wrappers_UseTheTypeUnderneath()
    {
        var chain = SyncTo("cr", Remote("cr", "crypt", "remote", "al:secret"),
            Remote("al", "alias", "remote", "mg:sub"), Remote("mg", "mega"));
        Assert.Equal(new[] { "--mega-hard-delete" }, HardDeletePolicy.Args(chain));
        Assert.Equal(new DeleteSide(false, "cr", "mega", DeleteSupport.Option), Assert.Single(chain));

        var union = SyncTo("cr", Remote("cr", "crypt", "remote", "un:x"),
            Remote("un", "union", "upstreams", "mg: db:"), Remote("mg", "mega"), Remote("db", "dropbox"));
        Assert.Equal(new[] { "--mega-hard-delete" }, HardDeletePolicy.Args(union));
        Assert.Equal(new DeleteSide(false, "cr", "dropbox", DeleteSupport.None),
            Assert.Single(union, s => s.Support != DeleteSupport.Option));
    }

    [Theory]
    [InlineData("", "local")]
    [InlineData(":mega:", "mega")]
    [InlineData(":mega,user=x", "mega")]
    [InlineData("mg,opt=1", "mega")]
    [InlineData("to-disk", "local")] // alias of C:/x
    [InlineData("to-folder", "local")]
    [InlineData("to-fly", "b2")]
    [InlineData("inline", "mega")] // alias of "mg,opt=1:"
    [InlineData("comb", "mega")]
    [InlineData("twice", "mega")] // two ways to one remote is not a loop
    [InlineData("c", "local")] // rclone reads "c:" as drive C:, whatever the config holds
    public void LeafTypes_ReadsEverySpecForm(string spec, string type)
    {
        var remotes = new[]
        {
            Remote("mg", "mega"),
            Remote("c", "mega"),
            Remote("to-disk", "alias", "remote", "C:/x"),
            Remote("to-folder", "alias", "remote", "./a:b"),
            Remote("to-fly", "alias", "remote", ":b2:bucket"),
            Remote("inline", "alias", "remote", "mg,opt=1:"),
            Remote("comb", "combine", "upstreams", "a=mg: \"b=mg:with space\""),
            Remote("al", "alias", "remote", "mg:"),
            Remote("twice", "union", "upstreams", "al:a al:b mg:"),
        };

        Assert.Equal(new[] { type }, RcloneConfigService.LeafTypes(spec, remotes, NoFlags));
    }

    [Fact]
    public void LeafTypes_UsesTheEnvironment()
    {
        var variables = new[]
        {
            ("RCLONE_CONFIG_LEAF-ENV_TYPE", "pikpak"),
            ("RCLONE_CONFIG_LEAF-WRAP_REMOTE", "LEAF-ENV:"),
        };
        foreach (var (name, value) in variables) Environment.SetEnvironmentVariable(name, value);
        try
        {
            var remotes = new[] { Remote("LEAF-WRAP", "alias", "remote", "mg:"), Remote("mg", "mega") };

            Assert.Equal(new[] { "pikpak" }, RcloneConfigService.LeafTypes("LEAF-ENV", remotes, NoFlags));
            Assert.Equal(new[] { "pikpak" }, RcloneConfigService.LeafTypes("LEAF-WRAP", remotes, NoFlags));
        }
        finally
        {
            foreach (var (name, _) in variables) Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("<deleted> mg")]
    [InlineData("loop")]
    [InlineData("empty")]
    [InlineData("no-upstreams")]
    [InlineData("no-dir-target")]
    [InlineData("to-gone")]
    [InlineData("untyped")]
    [InlineData(":")]
    [InlineData(":alias,remote=mg:")] // overrides inside the name are not followed
    [InlineData("al,remote=db:")]
    [InlineData("mg,type=dropbox")]
    [InlineData("mg,description=\"x\"")]
    [InlineData("redirect")]
    // An inline setting beats the flag, so the box cannot decide how that part deletes.
    [InlineData("mg,hard_delete=false")]
    [InlineData("mg,hard_delete")]
    [InlineData("mg,hard-delete=false")]
    [InlineData(":mega,hard_delete=false")]
    [InlineData("mg,use_trash=true")]
    [InlineData("soft")]
    public void Undeterminable_IsUnknown(string dest)
    {
        var sides = SyncTo(dest,
            Remote("mg", "mega"),
            Remote("db", "dropbox"),
            Remote("al", "alias", "remote", "mg:"),
            Remote("loop", "alias", "remote", "back:"),
            Remote("back", "crypt", "remote", "loop:"),
            Remote("empty", "crypt"),
            Remote("no-upstreams", "union"),
            Remote("no-dir-target", "combine", "upstreams", "a="),
            Remote("to-gone", "alias", "remote", "gone:"),
            Remote("untyped", ""),
            Remote("redirect", "alias", "remote", "al,remote=db::"),
            Remote("soft", "alias", "remote", "mg,hard_delete=false:x"));

        Assert.Equal(new DeleteSide(false, dest, null, DeleteSupport.Unknown), Assert.Single(sides));
        Assert.Empty(HardDeletePolicy.Args(sides));
    }

    [Fact]
    public void Undeterminable_FlagThatReplacesAWrappedRemote_IsUnknown()
    {
        var remotes = new[] { Remote("cr", "crypt", "remote", "mg:"), Remote("mg", "mega") };
        foreach (var flags in new[] { new[] { "--crypt-remote=db:" }, new[] { "--crypt-remote", "db:" } })
        {
            var sides = HardDeletePolicy.Sides(TransferOperation.Sync, "", "cr", remotes, flags, otherConfig: false);

            Assert.Equal(DeleteSupport.Unknown, Assert.Single(sides).Support);
            Assert.Empty(HardDeletePolicy.Args(sides));
        }
    }

    [Fact]
    public void Undeterminable_NamedRemoteUnderAnotherConfig_IsUnknown()
    {
        var remotes = new[] { Remote("mg", "mega") };

        var sides = HardDeletePolicy.Sides(TransferOperation.Move, "mg", "", remotes, NoFlags, otherConfig: true);

        // Local disk is the same under any config.
        Assert.Equal(new[] { DeleteSupport.Unknown, DeleteSupport.AlreadyPermanent }, sides.Select(s => s.Support));
        Assert.Empty(HardDeletePolicy.Args(sides));
    }

    [Theory]
    [InlineData("{\"Jobs\":[{\"HardDelete\":true}]}", true)]
    [InlineData("{\"Jobs\":[{\"Name\":\"saved by an older version\"}]}", false)]
    public void SavedJob_KeepsHardDelete(string json, bool expected)
    {
        var loaded = JsonSerializer.Deserialize<AppSettings>(json)!;
        var again = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(loaded))!;

        Assert.Equal(expected, Assert.Single(again.Jobs).HardDelete);
    }

    [Theory]
    [InlineData(TransferOperation.Copy, true)]
    [InlineData(TransferOperation.Sync, true)]
    [InlineData(TransferOperation.Move, true)]
    [InlineData(TransferOperation.Check, false)]
    [InlineData(TransferOperation.CryptCheck, false)]
    [InlineData(TransferOperation.Bisync, false)]
    public void ScheduledSpec_CarriesHardDelete(TransferOperation op, bool expected)
    {
        var job = new TransferJob { Operation = op.ToString(), SourceRemote = "src", DestRemote = "dst", HardDelete = true };

        Assert.Equal(expected, MainForm.BuildSpecFromSaved(job).HardDelete);
        job.HardDelete = false;
        Assert.False(MainForm.BuildSpecFromSaved(job).HardDelete);
    }

    // rclone refuses an unknown flag, so its exit code shows whether the flag reached it.
    [Theory]
    [InlineData(TransferOperation.Copy, false)]
    [InlineData(TransferOperation.Sync, false)]
    [InlineData(TransferOperation.Move, false)]
    [InlineData(TransferOperation.Check, true)]
    [InlineData(TransferOperation.Bisync, true)]
    public async Task RunAsync_PassesHardDeleteArgsToTransfersOnly(TransferOperation op, bool succeeds)
    {
        if (RealRclone.Exe is not { } exe) return;
        var root = Directory.CreateTempSubdirectory("rm-hard-delete-run-").FullName;
        var src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(root, "dst")).FullName;
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        File.WriteAllText(Path.Combine(dst, "a.txt"), "a");
        var conf = Path.Combine(root, "rclone.conf");
        File.WriteAllText(conf, "");
        var extra = new List<string> { "--config", conf };
        if (op == TransferOperation.Bisync) extra.AddRange(new[] { "--workdir", Path.Combine(root, "work") });
        var spec = new JobSpec
        {
            Operation = op, SourcePath = src, DestPath = dst, ExtraArgs = extra,
            HardDeleteArgs = new[] { "--no-such-flag" },
            Resync = op == TransferOperation.Bisync, DryRun = op == TransferOperation.Bisync,
        };
        // Only a hang guard, well past what a loaded PC needs.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));

        var result = await new RcloneJobService(exe).RunAsync(spec, new Progress<JobProgress>(), timeout.Token);

        Assert.False(timeout.IsCancellationRequested, "rclone did not exit on its own");
        Assert.True(succeeds == (result.ExitCode == 0), $"exit {result.ExitCode}: {result.StderrTail}");
        if (!succeeds) Assert.Contains("unknown flag: --no-such-flag", result.StderrTail);
    }

    // The app puts the job's flags before the typed ones, so what the user typed wins.
    [Fact]
    public async Task RunAsync_ATypedFlagBeatsHardDeleteArgs()
    {
        if (RealRclone.Exe is not { } exe) return;
        var root = Directory.CreateTempSubdirectory("rm-hard-delete-typed-").FullName;
        var src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(root, "dst")).FullName;
        File.WriteAllText(Path.Combine(src, "a.txt"), "a");
        var conf = Path.Combine(root, "rclone.conf");
        File.WriteAllText(conf, "");
        var spec = new JobSpec
        {
            Operation = TransferOperation.Copy, SourcePath = src, DestPath = dst,
            HardDeleteArgs = new[] { "--dry-run" },
            ExtraArgs = new[] { "--config", conf, "--dry-run=false" },
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));

        var result = await new RcloneJobService(exe).RunAsync(spec, new Progress<JobProgress>(), timeout.Token);

        Assert.True(result.ExitCode == 0, result.StderrTail);
        Assert.True(File.Exists(Path.Combine(dst, "a.txt")), "the typed --dry-run=false did not win");
    }

    [Fact]
    public async Task RealRclone_AcceptsEveryFlag()
    {
        if (RealRclone.Exe is not { } exe) return;
        var root = Directory.CreateTempSubdirectory("rm-hard-delete-").FullName;
        var src = Directory.CreateDirectory(Path.Combine(root, "src")).FullName;
        var dst = Directory.CreateDirectory(Path.Combine(root, "dst")).FullName;
        var conf = Path.Combine(root, "rclone.conf");
        File.WriteAllText(conf, "");

        foreach (var (type, flag) in Options)
        {
            Assert.Equal(new[] { flag }, HardDeletePolicy.Args(SyncTo("rem", Remote("rem", type))));
            var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in new[] { "copy", src, dst, flag, "--config", conf }) psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var errors = await process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);

            Assert.True(process.ExitCode == 0, $"{flag}: {errors}");
        }
    }

    // The transfer window. Its drop-downs hold "(Local disk)" first, then these in order.
    private const int Local = 0, Mg = 1, Db = 2, Sf = 3;
    private const int SyncOp = 1, CheckOp = 3, CryptCheckOp = 4, BisyncOp = 5;

    private static RcloneRemote[] WindowRemotes() => new[] { Remote("mg", "mega"), Remote("db", "dropbox"), Remote("sf", "sftp") };

    private sealed class Window : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        public readonly List<(JobSpec Spec, string JobId)> Started = new();
        public readonly List<TransferJob> Saved = new();
        public readonly List<string> Asked = new();
        public DialogResult Answer = DialogResult.Yes;
        public Action? WhileAsking;
        public readonly TransferDialog Dialog;

        public Window(TransferJob? job = null, params RcloneRemote[] remotes)
        {
            Dialog = new TransferDialog(remotes.Length > 0 ? remotes : WindowRemotes(),
                (spec, _, id) => Started.Add((spec, id)), job?.SourceRemote ?? "", job?.SourcePath ?? @"C:\a",
                saveCallback: Saved.Add, existingJob: job);
            // Before anything can ask: a real message box would wait for ever.
            Field("confirm").SetValue(Dialog, new Func<string, DialogResult>(message =>
            {
                Asked.Add(message);
                WhileAsking?.Invoke();
                return Answer;
            }));
        }

        private static FieldInfo Field(string name) => typeof(TransferDialog).GetField(name, Private)
            ?? throw new MissingFieldException(nameof(TransferDialog), name);
        private T Of<T>(string field) => (T)Field(field).GetValue(Dialog)!;

        public CheckBox Box => Of<CheckBox>("chkHardDelete");
        public string Note => Of<Label>("lblHardDelete").Text;
        public bool DryRun { set => Of<CheckBox>("chkDryRun").Checked = value; }
        public string Extra { set => Of<TextBox>("txtExtraFlags").Text = value; }
        // The picker: "Every day" for any schedule, "Manual only" for none.
        public string Schedule { set => Of<ThemedDropDown>("cbRuns").SelectedIndex = value.Trim().Length == 0 ? 0 : 2; }
        public int Op { set => Of<ThemedDropDown>("cbOp").SelectedIndex = value; }
        public int Dest { set => Of<ThemedDropDown>("cbDestRemote").SelectedIndex = value; }
        public void Start(bool resync = false) => typeof(TransferDialog).GetMethod("StartAndClose", Private)!.Invoke(Dialog, new object[] { resync });
        public int Source { set => Of<ThemedDropDown>("cbSourceRemote").SelectedIndex = value; }
        // The real box's arguments, answered No without showing it. The first line throws before anything
        // can reach a real box.
        public List<(MessageBoxButtons Buttons, MessageBoxDefaultButton Default)> CaptureRealBox()
        {
            var shown = new List<(MessageBoxButtons, MessageBoxDefaultButton)>();
            Field("showBox").SetValue(Dialog, new Func<IWin32Window, string, string, MessageBoxButtons, MessageBoxIcon,
                MessageBoxDefaultButton, DialogResult>((_, _, _, buttons, _, defaultButton) =>
                {
                    shown.Add((buttons, defaultButton));
                    return DialogResult.No;
                }));
            Field("confirm").SetValue(Dialog, null);
            return shown;
        }
        public void Save() => typeof(TransferDialog).GetMethod("SaveJob", Private)!.Invoke(Dialog, null);
        public void Dispose() => Dialog.Dispose();
    }

    private static TransferJob WindowJob(string op = "Copy", string source = "", string dest = "mg", bool hard = true) => new()
    {
        Id = "a", Name = "nightly", Operation = op, SourceRemote = source, SourcePath = source.Length == 0 ? @"C:\a" : "s",
        DestRemote = dest, DestPath = "d", DryRun = false, HardDelete = hard,
    };

    [Fact]
    public void Window_NewJob_IsUntickedAndEnabledForMega() => Sta(() =>
    {
        using var window = new Window();

        Assert.Equal("Delete permanently (skip the recycle bin)", window.Box.Text);
        Assert.False(window.Box.Checked);
        Assert.True(window.Box.Enabled);
        Assert.Equal("Applies to Mega at the destination.", window.Note);
        Assert.Equal(window.Note, window.Box.AccessibleDescription);
    });

    [Fact]
    public void Window_SavedChoice_IsTicked() => Sta(() =>
    {
        using var window = new Window(WindowJob());

        Assert.True(window.Box.Checked);
        Assert.True(window.Box.Enabled);
    });

    [Theory]
    [InlineData(Db, "", "rclone has no permanent delete option for Dropbox; it deletes the way Dropbox normally does.")]
    [InlineData(Sf, "", "SSH/SFTP already deletes permanently.")]
    [InlineData(Local, "", "Local disk already deletes permanently.")]
    [InlineData(Mg, "--config other.conf", "The type of \"mg\" could not be determined.")]
    [InlineData(Mg, "--config=", "--config")]
    public void Window_WithNothingToApplyItTo_UnticksDisablesAndSaysWhy(int dest, string extra, string why) => Sta(() =>
    {
        using var window = new Window(WindowJob());

        window.Dest = dest;
        window.Extra = extra;

        Assert.False(window.Box.Enabled);
        Assert.False(window.Box.Checked);
        Assert.Contains(why, window.Note);
        Assert.DoesNotContain("may also", window.Note); // no flag goes into such a run
        Assert.Equal(window.Note, window.Box.AccessibleDescription);

        // Back on mega the choice is offered again, never made for the user.
        window.Dest = Mg;
        window.Extra = "";
        Assert.True(window.Box.Enabled);
        Assert.False(window.Box.Checked);
    });

    [Fact]
    public void Window_MoveFromMegaToDropbox_NamesBoth() => Sta(() =>
    {
        using var window = new Window(WindowJob("Move", "mg", "db"));

        Assert.True(window.Box.Enabled);
        Assert.True(window.Box.Checked);
        Assert.Equal("Applies to Mega at the source. rclone has no permanent delete option for Dropbox; it deletes the way Dropbox normally does.", window.Note);
    });

    // A part that cannot be determined may be the type the run's flag is for. Only a ticked box puts a
    // flag into the run.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Window_UnknownPartBesideAFlag_SaysItMayBeDeletedForGood_OnlyWhileTicked(bool ticked) => Sta(() =>
    {
        using var window = new Window(WindowJob(dest: "un", hard: ticked), Remote("un", "union", "upstreams", "mg: db: ut:"),
            Remote("mg", "mega"), Remote("db", "dropbox"), Remote("ut", ""));
        void Check(bool on)
        {
            Assert.True(window.Box.Enabled);
            Assert.StartsWith("Applies to Mega at the destination.", window.Note);
            Assert.Contains("rclone has no permanent delete option for Dropbox; it deletes the way Dropbox normally does.", window.Note);
            Assert.Contains(on ? "The type of \"un\" could not be determined: its files may also be deleted for good."
                : "The type of \"un\" could not be determined.", window.Note);
            Assert.Equal(on, window.Note.Contains("for good"));
            Assert.DoesNotContain("the normal way", window.Note);
            Assert.Equal(window.Note, window.Box.AccessibleDescription);
        }

        Check(ticked);
        window.Box.Checked = !ticked;
        Check(!ticked);
        window.Box.Checked = ticked;
        Check(ticked);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the scheduled save asks the same
    public void Window_AnUnknownDeletingSide_IsNamedInTheConfirmation(bool save) => Sta(() =>
    {
        using var window = new Window(WindowJob("Move", "ut", "mg"), Remote("ut", ""), Remote("mg", "mega"));
        window.Schedule = "daily 03:00";

        if (save) window.Save();
        else window.Start();

        Assert.Contains("Files deleted at mg:d cannot be recovered. Files at ut:s may also be deleted for good.",
            Assert.Single(window.Asked));
    });

    // Without the tick no flag goes into the run, so there is nothing to warn about.
    [Fact]
    public void Window_AnUnknownDeletingSide_WithoutTheTick_IsNotWarnedAbout() => Sta(() =>
    {
        using var window = new Window(WindowJob("Move", "ut", "mg", hard: false), Remote("ut", ""), Remote("mg", "mega"));

        window.Start();

        Assert.DoesNotContain("for good", Assert.Single(window.Asked));
    });

    // Enter must never confirm a delete.
    [Theory]
    [InlineData("Copy", true, false, false)]
    [InlineData("Sync", false, false, false)]
    [InlineData("Move", false, false, false)]
    [InlineData("Bisync", false, true, false)]
    [InlineData("Copy", true, false, true)]
    public void Window_EveryDeleteQuestion_DefaultsToNo(string op, bool hard, bool resync, bool save) => Sta(() =>
    {
        using var window = new Window(WindowJob(op, hard: hard));
        window.Schedule = "daily 03:00";
        var shown = window.CaptureRealBox();

        if (save) window.Save();
        else window.Start(resync);

        Assert.Equal((MessageBoxButtons.YesNo, MessageBoxDefaultButton.Button2), Assert.Single(shown));
        Assert.Empty(window.Started);
        Assert.Empty(window.Saved);
    });

    // A tick given for one remote must not pass to whatever is picked after it is deleted.
    [Theory]
    [InlineData("mg", "od")] // the other side still takes the option
    [InlineData("cr", "od")] // "cr" wraps the deleted remote, so its name stays selected
    public void Window_ForgettingARemoteTheJobUses_UnticksForGood(string source, string dest) => Sta(() =>
    {
        using var window = new Window(WindowJob("Move", source, dest), Remote("mg", "mega"), Remote("od", "onedrive"),
            Remote("cr", "crypt", "remote", "mg:x"));
        Assert.True(window.Box.Checked);

        window.Dialog.ForgetRemote("mg");

        Assert.True(window.Box.Enabled); // OneDrive still takes it
        Assert.False(window.Box.Checked);
        window.Source = 1; // "od", now first in the list
        Assert.False(window.Box.Checked);
        window.Start();
        Assert.False(Assert.Single(window.Started).Spec.HardDelete);
        Assert.Equal("", window.Started[0].JobId);
    });

    [Fact]
    public void Window_ServicesOnBothSides_AreNamedOnce() => Sta(() =>
    {
        using var window = new Window(WindowJob("Move", "un", "un"), Remote("un", "union", "upstreams", "mg: od:"),
            Remote("mg", "mega"), Remote("od", "drive"));

        Assert.Equal("Applies to Mega, Google Drive at the source and the destination.", window.Note);
    });

    // Typed flags come after the box's and win.
    [Theory]
    [InlineData("mega", "--mega-hard-delete=false", false)]
    [InlineData("mega", "--mega-hard-delete=0", false)]
    [InlineData("mega", "--mega-hard-delete=false --mega-hard-delete", true)] // the last one counts
    [InlineData("mega", "--mega-hard-delete=true", true)]
    [InlineData("drive", "--drive-use-trash", false)]
    [InlineData("drive", "--drive-use-trash=true", false)]
    [InlineData("drive", "--drive-use-trash=false", true)]
    public void Window_ATypedFlagThatTurnsItOff_IsNotClaimed(string type, string extra, bool applies) => Sta(() =>
    {
        using var window = new Window(WindowJob(dest: "rem"), Remote("rem", type));

        window.Extra = extra;

        Assert.Equal(applies, window.Box.Enabled);
        Assert.Equal(applies, window.Box.Checked);
        Assert.Equal(applies, window.Note.StartsWith("Applies to "));
        if (!applies) Assert.Contains("Extra rclone flags", window.Note);
    });

    [Fact]
    public void Window_MissingRemote_IsNotTakenForLocalDisk() => Sta(() =>
    {
        using var window = new Window(WindowJob(dest: "gone"));

        Assert.False(window.Box.Enabled);
        Assert.False(window.Box.Checked);
        Assert.Equal("Pick a destination account to see whether this applies.", window.Note);
    });

    // The saved job says permanent, the window cannot: its run is not the saved job's.
    [Fact]
    public void Window_SavedChoiceItCannotKeep_IsAnUnsavedChange() => Sta(() =>
    {
        using var window = new Window(WindowJob(dest: "db"));

        window.Start();

        Assert.False(Assert.Single(window.Started).Spec.HardDelete);
        Assert.Equal("", window.Started[0].JobId);
    });

    [Theory]
    [InlineData(CheckOp)]
    [InlineData(CryptCheckOp)]
    [InlineData(BisyncOp)]
    public void Window_OperationsThatTakeNoFlag_NeverCarryTheChoice(int op) => Sta(() =>
    {
        using var window = new Window(WindowJob("Sync"));
        window.Op = op;
        window.Box.Checked = true; // the box is hidden: nothing may come of a tick set on it

        window.Save();
        window.Start();

        Assert.False(window.Box.Checked);
        Assert.False(Assert.Single(window.Saved).HardDelete);
        Assert.False(Assert.Single(window.Started).Spec.HardDelete);
        Assert.Empty(window.Asked);
    });

    [Theory]
    [InlineData("Copy", DialogResult.Yes)]
    [InlineData("Copy", DialogResult.No)]
    [InlineData("Sync", DialogResult.Yes)]
    [InlineData("Sync", DialogResult.No)]
    [InlineData("Move", DialogResult.Yes)]
    [InlineData("Move", DialogResult.No)]
    public void Window_RealStart_AsksOnce(string op, DialogResult answer) => Sta(() =>
    {
        using var window = new Window(WindowJob(op, source: "db")) { Answer = answer };

        window.Start();

        var asked = Assert.Single(window.Asked);
        // Move deletes at the source too, but Dropbox has no permanent delete: only mega is named.
        Assert.Contains("Files deleted at mg:d cannot be recovered.", asked);
        Assert.EndsWith("Continue?", asked);
        if (op != "Copy") Assert.Contains($"{op} will DELETE files", asked);
        else Assert.DoesNotContain("DELETE", asked);
        if (answer == DialogResult.Yes)
        {
            var spec = Assert.Single(window.Started).Spec;
            Assert.True(spec.HardDelete);
            Assert.Equal(new[] { "--mega-hard-delete" }, spec.HardDeleteAsked); // what was asked binds the run
        }
        else Assert.Empty(window.Started);
    });

    // sftp deletes for good anyway, so it is named with the service the box is for.
    [Fact]
    public void Window_RealMove_NamesEveryPlaceThatDeletesForGood() => Sta(() =>
    {
        using var window = new Window(WindowJob("Move", "sf", "mg"));

        window.Start();

        Assert.Contains("Files deleted at sf:s and mg:d cannot be recovered.", Assert.Single(window.Asked));
    });

    [Fact]
    public void Window_RealCopyWithoutTheChoice_AsksNothing() => Sta(() =>
    {
        using var window = new Window(WindowJob(hard: false));

        window.Start();

        Assert.Empty(window.Asked);
        Assert.False(Assert.Single(window.Started).Spec.HardDelete);
    });

    [Theory]
    [InlineData("Copy")]
    [InlineData("Sync")]
    [InlineData("Move")]
    public void Window_DryRunStart_AsksNothing(string op) => Sta(() =>
    {
        using var window = new Window(WindowJob(op)) { Answer = DialogResult.No };
        window.DryRun = true;

        window.Start();

        Assert.Empty(window.Asked);
        Assert.True(Assert.Single(window.Started).Spec.HardDelete);
    });

    [Theory]
    [InlineData(DialogResult.Yes)]
    [InlineData(DialogResult.No)]
    public void Window_SaveWithASchedule_Asks(DialogResult answer) => Sta(() =>
    {
        using var window = new Window(WindowJob()) { Answer = answer };
        window.DryRun = true; // scheduled runs ask nothing, so saving asks whatever this run would be
        window.Schedule = "daily 03:00";

        window.Save();

        Assert.Contains("Files deleted at mg:d cannot be recovered.", Assert.Single(window.Asked));
        if (answer == DialogResult.Yes) Assert.True(Assert.Single(window.Saved).HardDelete);
        else Assert.Empty(window.Saved);
    });

    [Theory]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("daily 03:00", false)]
    public void Window_SaveWithoutScheduleOrChoice_AsksNothing(string schedule, bool hard) => Sta(() =>
    {
        using var window = new Window(WindowJob(hard: hard)) { Answer = DialogResult.No };
        window.Schedule = schedule;

        window.Save();

        Assert.Empty(window.Asked);
        Assert.Equal(hard, Assert.Single(window.Saved).HardDelete);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Window_TickingOrUnticking_IsAnUnsavedChange(bool saved) => Sta(() =>
    {
        using var window = new Window(WindowJob(hard: saved));
        window.DryRun = true;
        window.Save(); // the dry-run tick is saved, so only the box differs below

        window.Box.Checked = !saved;
        window.Start();

        Assert.Equal("", Assert.Single(window.Started).JobId);
    });

    [Fact]
    public void Window_RenamingARemoteUnderAWrapper_KeepsTheTick() => Sta(() =>
    {
        var remotes = new[] { Remote("cr", "crypt", "remote", "mg:secret"), Remote("mg", "mega") };
        using var window = new Window(WindowJob(dest: "cr"), remotes);

        window.Dialog.RenameRemote("mg", "mega2");
        window.Op = SyncOp;

        Assert.True(window.Box.Enabled);
        Assert.True(window.Box.Checked);
        Assert.Equal("mg:secret", remotes[0].Parameters["remote"]); // the main window's list is not the dialog's to edit
    });

    // The drop-downs are rebuilt one at a time; the half-rebuilt state must not drop the tick.
    [Fact]
    public void Window_ForgettingAnUnusedRemote_KeepsTheTick() => Sta(() =>
    {
        using var window = new Window(WindowJob("Copy", "db", "mg"),
            Remote("xx", "box"), Remote("mg", "mega"), Remote("db", "dropbox"));

        window.Dialog.ForgetRemote("xx");

        Assert.True(window.Box.Enabled);
        Assert.True(window.Box.Checked);
        window.Start();
        Assert.Equal("a", Assert.Single(window.Started).JobId);
    });

    // The positions move when a remote goes: an old snapshot would then match another choice.
    [Fact]
    public void Window_ForgettingARemoteWithEditsPending_NeverCreditsAShiftedChoice() => Sta(() =>
    {
        using var window = new Window(WindowJob(hard: false),
            Remote("xx", "box"), Remote("mg", "mega"), Remote("db", "dropbox"));
        window.DryRun = true;

        window.Dialog.ForgetRemote("xx");
        window.Dest = 2; // "db" now sits where "mg" was
        window.DryRun = false;
        window.Start();

        Assert.Equal("db", Assert.Single(window.Started).Spec.DestRemote);
        Assert.Equal("", window.Started[0].JobId);
    });

    // The app can delete a remote while the box is up: the answer was about the window as it was.
    [Theory]
    [InlineData(false, "mg")]
    [InlineData(true, "mg")]
    [InlineData(false, "cr")] // "cr" wraps "mg": it stays selected while the box under it goes
    [InlineData(true, "cr")]
    public void Window_RemoteDeletedWhileAsking_DoesNothing(bool save, string dest) => Sta(() =>
    {
        using var window = new Window(WindowJob(dest: dest), Remote("mg", "mega"), Remote("cr", "crypt", "remote", "mg:x"));
        window.Schedule = "daily 03:00";
        window.WhileAsking = () => window.Dialog.ForgetRemote("mg");

        if (save) window.Save();
        else window.Start();

        Assert.Single(window.Asked);
        Assert.Empty(window.Saved);
        Assert.Empty(window.Started);
    });

    [Fact]
    public void Window_ForgettingTheRemoteItAppliesTo_Unticks() => Sta(() =>
    {
        using var window = new Window(WindowJob());

        window.Dialog.ForgetRemote("mg");

        Assert.False(window.Box.Enabled);
        Assert.False(window.Box.Checked);
    });

    // "Run for real" on a dry run's card is a real start: it asks what Start would have asked.
    [Theory]
    [InlineData(TransferOperation.Copy, true, "mega", "Files deleted at mg:b cannot be recovered.")]
    [InlineData(TransferOperation.Sync, true, "mega", "Sync will DELETE files at mg:b that don't exist at the source.\n\nFiles deleted at mg:b cannot be recovered.")]
    [InlineData(TransferOperation.Copy, false, "mega", null)]
    [InlineData(TransferOperation.Copy, true, "dropbox", null)] // nothing takes the flag: the run deletes the normal way
    public void RunForReal_OfAPermanentDeleteRun_SaysFilesCannotBeRecovered(TransferOperation op, bool hard, string type,
        string? question) => Sta(() =>
    {
        var form = Shell();
        var queue = new JobQueueService(new RcloneJobService("unused.exe")) { MaxConcurrent = 0 };
        Set(form, "jobQueue", queue);
        Set(form, "remotes", new[] { Remote("mg", type) });
        var preview = queue.Enqueue(new JobSpec
        {
            Operation = op, SourcePath = @"C:\src", DestRemote = "mg", DestPath = "b", DryRun = true, HardDelete = hard,
        }, "photos", "job1");
        preview.State = JobRunState.Completed;
        preview.FinishedUtc = DateTime.UtcNow;
        var asked = new List<string>();
        Set(form, "confirmRunForReal", new Func<string, DialogResult>(m => { asked.Add(m); return DialogResult.No; }));

        Call(form, "RunPreviewForReal", preview.Id);

        if (question is null)
        {
            Assert.Empty(asked);
            Assert.Equal(2, queue.Snapshot().Count); // nothing to ask: the run went
            return;
        }
        Assert.Contains(question + "\n\nContinue?", Assert.Single(asked));
        Assert.Single(queue.Snapshot()); // No: nothing queued
    });

    // Enter must never confirm a delete, in the app's own question box either.
    [Theory]
    [InlineData(true, DialogResult.No)]
    [InlineData(false, DialogResult.Yes)]
    public void ConfirmDialog_EnterAnswersNo_ToADelete(bool destructive, DialogResult enter) => Sta(() =>
    {
        using var box = (Form)typeof(ConfirmDialog).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
            .Invoke(new object[] { "Run for real", "Continue?", "Run", "Cancel", destructive });

        Assert.Equal(enter, ((Button)box.AcceptButton!).DialogResult);
        Assert.Same(box.AcceptButton, box.ActiveControl); // a focused button would answer Enter itself
    });

    [Theory]
    [InlineData("Sync", true, true)]
    [InlineData("Move", true, true)]
    [InlineData("Sync", false, false)]
    [InlineData("Bisync", true, false)] // never applied to bisync
    [InlineData("Check", true, false)]
    public void JobRow_SaysPermanentDelete(string op, bool hard, bool shown)
    {
        var job = new TransferJob { Name = "nightly", Operation = op, SourcePath = @"C:\a", DestRemote = "mg", DestPath = "d", HardDelete = hard };

        Assert.Equal(shown, JobListModel.PermanentDelete(job));
        // The card is painted: a screen reader hears only this.
        Assert.Equal(shown, JobListModel.Spoken(job, JobListModel.Describe(job, null, null, DateTimeOffset.Now)).Contains(", permanent delete,"));
    }

    // A long path is cut short, never the mark.
    [Fact]
    public void JobRow_ALongPath_NeverHidesPermanentDelete() => Sta(() =>
    {
        Bitmap Card(bool hard)
        {
            var job = new TransferJob { Name = "nightly", Operation = "Sync", SourcePath = @"C:\a", DestRemote = "mg",
                DestPath = new string('n', 200), HardDelete = hard };
            using var row = new JobRow { Width = 700 };
            row.Bind(job, JobListModel.Describe(job, null, null, DateTimeOffset.Now));
            row.PerformLayout();
            var bitmap = new Bitmap(row.Width, row.Height);
            row.DrawToBitmap(bitmap, new Rectangle(Point.Empty, row.Size));
            return bitmap;
        }
        using var with = Card(true);
        using var without = Card(false);

        var differs = Enumerable.Range(0, with.Width).Any(x => Enumerable.Range(0, with.Height)
            .Any(y => with.GetPixel(x, y) != without.GetPixel(x, y)));
        Assert.True(differs);
    });
}

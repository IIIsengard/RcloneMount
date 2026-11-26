using System.Diagnostics;
using System.Text.Json;
using RcloneMount.Models;
using RcloneMount.Services;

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
            Remote("redirect", "alias", "remote", "al,remote=db::"));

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
}

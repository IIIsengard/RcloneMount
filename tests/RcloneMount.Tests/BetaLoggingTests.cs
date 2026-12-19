using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RcloneMount.Services;
using Xunit;

namespace RcloneMount.Tests;

public class BetaLoggingTests
{
    [Fact]
    public async Task AFailedFolderListing_IsLogged_AndStillThrows()
    {
        var logged = new List<string>();
        var service = new RcloneConfigService("no-rclone.exe") { Warn = logged.Add };

        await Assert.ThrowsAnyAsync<Exception>(() => service.ListFoldersAsync("max", "", Array.Empty<string>(), default));

        Assert.StartsWith("Listing folders of max failed: ", Assert.Single(logged));
    }

    [Fact]
    public void AReason_IsTheProblemLine_WithoutItsSecrets()
    {
        var reason = DiagnosticBundle.Reason("2026/12/18 15:47:00 NOTICE: starting\n2026/12/18 15:47:01 CRITICAL: couldn't login pass=hunter2\n");

        Assert.Contains("couldn't login", reason);
        Assert.DoesNotContain("hunter2", reason);
        Assert.DoesNotContain("2026/12/18", reason);
    }

    [Theory]
    [InlineData("1.76.1", "2.0.2", "rclone 1.76.1 · WinFsp 2.0.2")]
    [InlineData(null, null, "rclone not found · WinFsp not found")]
    public void TheStartupLine_NamesTheBuildAndItsTools(string? rclone, string? winFsp, string tools) =>
        Assert.Equal($"RcloneMount 1.2.0+abc · Windows 11 · {tools}", MainForm.StartupLine("1.2.0+abc", "Windows 11", rclone, winFsp));
}

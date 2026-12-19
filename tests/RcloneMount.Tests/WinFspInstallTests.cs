using RcloneMount.Services;
using Xunit;

namespace RcloneMount.Tests;

public class WinFspInstallTests
{
    // Without /norestart, /passive restarts Windows by itself when the driver needs it.
    [Fact]
    public void TheInstaller_NeverRestartsByItself_AndKeepsALog() =>
        Assert.Equal(new[] { "/i", @"C:\t\w.msi", "/passive", "/norestart", "/l*v", @"C:\t\w.log" },
            PrerequisiteInstaller.WinFspMsiArgs(@"C:\t\w.msi", @"C:\t\w.log"));

    [Theory]
    [InlineData(0, MsiOutcome.Installed)]
    [InlineData(3010, MsiOutcome.RestartNeeded)]
    [InlineData(1641, MsiOutcome.RestartNeeded)]
    [InlineData(1602, MsiOutcome.Cancelled)]
    [InlineData(1618, MsiOutcome.Busy)]
    [InlineData(1603, MsiOutcome.Failed)]
    public void ExitCodes_AreRead(int exit, MsiOutcome outcome) => Assert.Equal(outcome, PrerequisiteInstaller.Classify(exit));
}

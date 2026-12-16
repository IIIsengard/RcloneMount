using Xunit;

namespace RcloneMount.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData(null, "?")]
    [InlineData("", "?")]
    [InlineData("1.1.0", "1.1.0")]
    [InlineData("1.1.0+b6b013da0a6ba4b07d9d315d3fafd6a1632705e6", "1.1.0 (b6b013d)")]
    // A local test build: the stamp is the part that tells two builds apart.
    [InlineData("1.1.0-local.202612111530+07f8f4c9", "1.1.0-local.202612111530 (07f8f4c)")]
    [InlineData("1.2.0-rc.1", "1.2.0-rc.1")]
    public void FormatVersion_ShowsTheBuildStampAndShortCommit(string? informational, string expected) =>
        Assert.Equal(expected, MainForm.FormatVersion(informational));

    [Fact]
    public void AppVersion_OfTheRunningBuild_IsNotTheBareAssemblyNumber()
    {
        // The test assembly is built from the same project settings: it carries a commit after the version.
        var shown = MainForm.FormatVersion(typeof(MainForm).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion);
        Assert.DoesNotContain("+", shown);
        Assert.NotEqual("?", shown);
    }
}

using RcloneMount.Services;

namespace RcloneMount.Tests;

public class SecretLeakTests
{
    [Fact]
    public void DescribeFailure_NamesVerbButNotValues()
    {
        var msg = RcloneConfigService.DescribeFailure(
            new[] { "config", "create", "x", "sftp", "pass=hunter2", "--obscure" }, "boom");

        Assert.DoesNotContain("hunter2", msg);
        Assert.Contains("config create", msg);
        Assert.Contains("boom", msg);
    }

    [Fact]
    public void DescribeFailure_ShortArgs()
    {
        Assert.Equal("rclone about failed: e", RcloneConfigService.DescribeFailure(new[] { "about" }, "e"));
    }

    [Fact]
    public void RedactLogLine_HidesKeyValueSecrets_KeepsTheRest()
    {
        var line = "Create failed. — rclone config create x sftp host=h pass=hunter2 token={\"access_token\":\"abc\"} --sftp-key-file=C:\\k failed: x";

        var red = DiagnosticBundle.RedactLogLine(line);

        Assert.Contains("host=h", red);
        Assert.DoesNotContain("hunter2", red);
        Assert.DoesNotContain("abc", red);
        Assert.DoesNotContain(@"C:\k", red);
    }

    // Signed URLs (Azure SAS, S3) carry their secret in the query.
    [Fact]
    public void RedactLogLine_HidesUrlSignatures_KeepsTheRest()
    {
        var red = DiagnosticBundle.RedactLogLine(
            "GET https://a.net/c?sv=2020&sig=ab%2Fc%3D&se=2030 https://s3/x?X-Amz-Signature=deadbeef&x=1 Signature=zz9 " +
            "design=blue a signature: none");

        foreach (var secret in new[] { "ab%2F", "deadbeef", "zz9" }) Assert.DoesNotContain(secret, red);
        foreach (var kept in new[] { "sv=2020", "&se=2030", "&x=1", "design=blue", "signature: none" }) Assert.Contains(kept, red);
        Assert.DoesNotContain("abc9", DiagnosticBundle.RedactSensitiveFlags("--azureblob-sas-url https://a.net/c?sig=abc9"));
    }
}

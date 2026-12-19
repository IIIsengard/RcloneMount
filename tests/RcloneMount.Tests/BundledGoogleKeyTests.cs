using System.Collections.Generic;
using RcloneMount.Services;
using Xunit;

namespace RcloneMount.Tests;

public class BundledGoogleKeyTests
{
    private static readonly BundledGoogleKey Key = BundledGoogleKey.Parse(
        """{"installed":{"client_id":"app-id","client_secret":"app-secret"}}""")!;

    private static Dictionary<string, string> Values(params (string, string)[] pairs)
    {
        var values = new Dictionary<string, string>();
        foreach (var (k, v) in pairs) values[k] = v;
        return values;
    }

    [Fact]
    public void ADriveAccountWithoutItsOwnKey_GetsTheApps()
    {
        var result = BundledGoogleKey.Apply("drive", Values(("client_id", " "), ("scope", "drive")), Key);

        Assert.Equal("app-id", result["client_id"]);
        Assert.Equal("app-secret", result["client_secret"]);
        Assert.Equal("drive", result["scope"]);
    }

    [Theory]
    [InlineData("drive", "client_id", "mine")]
    [InlineData("drive", "service_account_file", @"C:\sa.json")]
    [InlineData("onedrive", "scope", "drive")]
    public void OwnKeys_ServiceAccounts_AndOtherProviders_AreLeftAlone(string type, string field, string value)
    {
        var values = Values((field, value));

        Assert.Same(values, BundledGoogleKey.Apply(type, values, Key));
    }

    [Fact]
    public void ABuildWithoutAKey_ChangesNothing()
    {
        var values = Values();

        Assert.Same(values, BundledGoogleKey.Apply("drive", values, null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"installed":{"client_id":"app-id"}}""")]
    public void ABrokenKeyFile_CountsAsNoKey(string json) => Assert.Null(BundledGoogleKey.Parse(json));
}

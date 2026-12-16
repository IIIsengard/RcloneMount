using RcloneMount.Services;

namespace RcloneMount.Tests;

public class SftpAccountTests
{
    [Fact]
    public void Values_WithKey_HasKeyFileAndPin()
    {
        var v = SftpAccount.Values("example.com", 2222, "bob", @"C:\keys\id_ed25519", "secret", null);
        Assert.Equal(new Dictionary<string, string>
        {
            ["host"] = "example.com",
            ["port"] = "2222",
            ["user"] = "bob",
            ["pin_host_key"] = "true",
            ["key_file"] = @"C:\keys\id_ed25519",
            ["key_file_pass"] = "secret",
        }, v);
    }

    [Fact]
    public void Values_WithKeyAndNoPassphrase_OmitsKeyFilePass()
    {
        var v = SftpAccount.Values("h", 22, "u", "k", "", null);
        Assert.True(v.ContainsKey("key_file"));
        Assert.False(v.ContainsKey("key_file_pass"));
    }

    [Fact]
    public void Values_WithPassword_HasPassAndNoKey()
    {
        var v = SftpAccount.Values("h", 22, "u", null, null, "pw");
        Assert.Equal(new Dictionary<string, string>
        {
            ["host"] = "h", ["port"] = "22", ["user"] = "u", ["pin_host_key"] = "true", ["pass"] = "pw",
        }, v);
    }

    [Fact]
    public void Values_WithKeyAndPassword_IgnoresPassword()
    {
        var v = SftpAccount.Values("h", 22, "u", "k", null, "pw");
        Assert.False(v.ContainsKey("pass"));
        Assert.Equal("k", v["key_file"]);
    }

    [Fact]
    public void Values_PassphraseWithoutKey_IsIgnored()
    {
        var v = SftpAccount.Values("h", 22, "u", "", "phrase", null);
        Assert.False(v.ContainsKey("key_file_pass"));
        Assert.False(v.ContainsKey("key_file"));
    }

    [Fact]
    public void Values_PathWithSpacesAndUnicode_IsVerbatim()
    {
        const string path = @"C:\Users\Zoë Ng\.ssh\id ed25519";
        Assert.Equal(path, SftpAccount.Values("h", 22, "u", path, null, null)["key_file"]);
    }

    [Theory]
    [InlineData("ssh: handshake failed: ssh: unable to authenticate, attempted methods [none publickey]", SftpFailure.KeyRefused)]
    [InlineData("SSH: No Supported Methods Remain", SftpFailure.KeyRefused)]
    [InlineData("dial tcp 1.2.3.4:22: i/o timeout", SftpFailure.Unreachable)]
    [InlineData("dial tcp: connection refused", SftpFailure.Unreachable)]
    [InlineData("dial tcp: lookup nope: no such host", SftpFailure.Unreachable)]
    [InlineData("network is unreachable", SftpFailure.Unreachable)]
    [InlineData("No connection could be made because the target machine actively refused it", SftpFailure.Unreachable)]
    // Windows and rclone's own words for a server that does not answer.
    [InlineData("dial tcp 10.0.0.9:22: connectex: A connection attempt failed because the connected party did not properly respond after a period of time", SftpFailure.Unreachable)]
    [InlineData("Timed out after 30s", SftpFailure.Unreachable)]
    [InlineData("dial tcp 10.0.0.9:22: connect: no route to host", SftpFailure.Unreachable)]
    [InlineData("read tcp 10.0.0.2:5000->10.0.0.9:22: wsarecv: An existing connection was forcibly closed by the remote host. connection reset by peer", SftpFailure.Unreachable)]
    [InlineData("dial tcp: connectex: A socket operation was attempted to an unreachable host.", SftpFailure.Unreachable)]
    [InlineData("knownhosts: key mismatch", SftpFailure.HostKeyChanged)]
    [InlineData("ssh: handshake failed: knownhosts: key mismatch", SftpFailure.HostKeyChanged)]
    [InlineData("the host key has changed", SftpFailure.HostKeyChanged)]
    [InlineData("host key mismatch", SftpFailure.HostKeyChanged)]
    [InlineData("the host key does not match the pinned key", SftpFailure.HostKeyChanged)]
    // knownhosts alone is not a changed identity: a key never seen, or a missing file.
    [InlineData("knownhosts: key is unknown", SftpFailure.Other)]
    [InlineData("couldn't read knownhosts file: open C:\\x\\known_hosts: no such file", SftpFailure.Other)]
    [InlineData("boom", SftpFailure.Other)]
    [InlineData("host key accepted", SftpFailure.Other)]
    [InlineData("", SftpFailure.Other)]
    [InlineData(null, SftpFailure.Other)]
    public void Classify_MapsMessageToFailure(string? error, SftpFailure expected) =>
        Assert.Equal(expected, SftpAccount.Classify(error));

    [Theory]
    [InlineData("", "22")]
    [InlineData("   ", "22")]
    public void EndpointError_BlankHost_AsksForAddress(string host, string port) =>
        Assert.Equal("Enter the server's address.", SftpAccount.EndpointError(host, port));

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("2.5")]
    public void EndpointError_BadPort_SaysRange(string port) =>
        Assert.Equal("Port must be a number from 1 to 65535.", SftpAccount.EndpointError("example.com", port));

    [Theory]
    [InlineData("22")]
    [InlineData(" 22 ")]
    [InlineData("1")]
    [InlineData("65535")]
    public void EndpointError_Valid_IsNull(string port) =>
        Assert.Null(SftpAccount.EndpointError(" example.com ", port));

    // rclone before 1.75 stores pin_host_key but ignores it. An unknown version is not warned about.
    [Theory]
    [InlineData("rclone v1.74.2", true)]
    [InlineData("rclone v1.60.0-beta.6789", true)]
    [InlineData("rclone v1.75.0", false)]
    [InlineData("v1.76.1", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("garbage", false)]
    public void IgnoresHostKeyPin_OnlyForAKnownRcloneBefore175(string? version, bool expected) =>
        Assert.Equal(expected, SftpAccount.IgnoresHostKeyPin(version));
}

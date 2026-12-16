using System.Diagnostics;
using System.Text;
using RcloneMount.Services;

namespace RcloneMount.Tests;

// Key files are judged by their first line, never by extension.
public class SshKeyInspectorTests
{
    private const string PublicMsg = "This is the public half. Pick the file without .pub at the end.";
    private const string PuttyMsg = "rclone cannot read PuTTY keys. In PuTTYgen use Conversions > Export OpenSSH key.";
    private const string NotKeyMsg = "This does not look like an SSH private key.";

    private static string Temp(string name = "id") =>
        Path.Combine(Path.GetTempPath(), "rcm-key-" + Guid.NewGuid().ToString("N") + "-" + name);

    private static SshKeyCheck InspectBytes(byte[] content, string name = "id")
    {
        var p = Temp(name);
        try { File.WriteAllBytes(p, content); return SshKeyInspector.Inspect(p); }
        finally { File.Delete(p); }
    }

    private static SshKeyCheck InspectText(string content, string name = "id") =>
        InspectBytes(Encoding.UTF8.GetBytes(content), name);

    private static string OpenSsh(string cipher)
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("openssh-key-v1\0"));
        var c = Encoding.ASCII.GetBytes(cipher);
        ms.Write([0, 0, 0, (byte)c.Length]);
        ms.Write(c);
        ms.Write(new byte[40]);
        var b64 = Convert.ToBase64String(ms.ToArray());
        return "-----BEGIN OPENSSH PRIVATE KEY-----\n" + b64 + "\n-----END OPENSSH PRIVATE KEY-----\n";
    }

    [Fact]
    public void Inspect_OpenSshUnencrypted_IsPrivateNotEncrypted()
    {
        var r = InspectText(OpenSsh("none"));
        Assert.Equal(SshKeyKind.Private, r.Kind);
        Assert.False(r.Encrypted);
        Assert.Equal("", r.Message);
    }

    [Fact]
    public void Inspect_OpenSshWithCipher_IsEncrypted()
    {
        var r = InspectText(OpenSsh("aes256-ctr"));
        Assert.Equal(SshKeyKind.Private, r.Kind);
        Assert.True(r.Encrypted);
        Assert.Equal("", r.Message);
    }

    [Fact]
    public void Inspect_LegacyPem_IsPrivate()
    {
        var plain = InspectText("-----BEGIN RSA PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----\n");
        Assert.Equal(SshKeyKind.Private, plain.Kind);
        Assert.False(plain.Encrypted);

        var enc = InspectText("-----BEGIN RSA PRIVATE KEY-----\nProc-Type: 4,ENCRYPTED\nDEK-Info: AES-128-CBC,AB\n\nMIIE\n-----END RSA PRIVATE KEY-----\n");
        Assert.Equal(SshKeyKind.Private, enc.Kind);
        Assert.True(enc.Encrypted);
    }

    [Fact]
    public void Inspect_Pkcs8_PlainAndEncrypted()
    {
        var plain = InspectText("-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----\n");
        Assert.Equal(SshKeyKind.Private, plain.Kind);
        Assert.False(plain.Encrypted);

        var enc = InspectText("-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIE\n-----END ENCRYPTED PRIVATE KEY-----\n");
        Assert.Equal(SshKeyKind.Private, enc.Kind);
        Assert.True(enc.Encrypted);
    }

    [Theory]
    [InlineData("ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIK me@pc")]
    [InlineData("ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABgQ me@pc")]
    [InlineData("ecdsa-sha2-nistp256 AAAAE2VjZHNhLXNoYTItbmlzdHAyNTY me@pc")]
    public void Inspect_PublicKeyLine_ReturnsPublicHalfMessage(string line)
    {
        var r = InspectText(line + "\n");
        Assert.Equal(SshKeyKind.PublicKey, r.Kind);
        Assert.Equal(PublicMsg, r.Message);
    }

    [Fact]
    public void Inspect_PuttyFile_ReturnsConvertMessage()
    {
        var r = InspectText("PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: none\n");
        Assert.Equal(SshKeyKind.PuttyKey, r.Kind);
        Assert.Equal(PuttyMsg, r.Message);
    }

    [Fact]
    public void Inspect_ByContentNotExtension()
    {
        Assert.Equal(SshKeyKind.Private, InspectText(OpenSsh("none"), "id.pub").Kind);
        Assert.Equal(SshKeyKind.PublicKey, InspectText("ssh-ed25519 AAAA me@pc\n", "id").Kind);
    }

    [Fact]
    public void Inspect_EmptyBinaryAndMissing()
    {
        var empty = InspectBytes([]);
        Assert.Equal(SshKeyKind.NotAKey, empty.Kind);
        Assert.Equal(NotKeyMsg, empty.Message);

        var junk = new byte[4096];
        new Random(7).NextBytes(junk);
        Assert.Equal(SshKeyKind.NotAKey, InspectBytes(junk).Kind);

        Assert.Equal(SshKeyKind.Unreadable, SshKeyInspector.Inspect(Temp("missing")).Kind);
        Assert.Equal(SshKeyKind.Unreadable, SshKeyInspector.Inspect(Path.GetTempPath()).Kind);
        Assert.Equal(SshKeyKind.Unreadable, SshKeyInspector.Inspect("").Kind);
    }

    [Fact]
    public void Inspect_SkipsBomAndBlankLeadingLines()
    {
        var body = Encoding.UTF8.GetBytes("\r\n\n  \r\n" + OpenSsh("none"));
        var r = InspectBytes([0xEF, 0xBB, 0xBF, .. body]);
        Assert.Equal(SshKeyKind.Private, r.Kind);
        var pub = InspectBytes([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("ssh-rsa AAAA x\n")]);
        Assert.Equal(SshKeyKind.PublicKey, pub.Kind);
    }

    // Blank lines fill the 16 KB window; a key after them is invisible only if the read is capped.
    [Fact]
    public void Inspect_ReadsOnlyFirst16KB()
    {
        var r = InspectText(new string('\n', 17000) + OpenSsh("none"));
        Assert.Equal(SshKeyKind.NotAKey, r.Kind);
    }

    [Theory]
    [InlineData(0xFF, 0xFF, 0xFF, 0xFF)]
    [InlineData(0x80, 0x00, 0x00, 0x00)]
    public void Inspect_OpenSshWithCorruptCipherLength_IsNotAKey_AndDoesNotThrow(byte b0, byte b1, byte b2, byte b3)
    {
        var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("openssh-key-v1\0"));
        ms.Write([b0, b1, b2, b3]);
        ms.Write(new byte[40]);
        var r = InspectText("-----BEGIN OPENSSH PRIVATE KEY-----\n" + Convert.ToBase64String(ms.ToArray()) + "\n-----END OPENSSH PRIVATE KEY-----\n");
        Assert.Equal(SshKeyKind.NotAKey, r.Kind);
    }

    [Fact]
    public void PublicKeyFor_ReadsSiblingPubFile()
    {
        var p = Temp();
        try
        {
            File.WriteAllText(p, OpenSsh("none"));
            File.WriteAllText(p + ".pub", "  ssh-ed25519 AAAA me@pc  \nsecond\n");
            Assert.Equal("ssh-ed25519 AAAA me@pc", SshKeyInspector.PublicKeyFor(p));
        }
        finally { File.Delete(p); File.Delete(p + ".pub"); }
    }

    [Fact]
    public void PublicKeyFor_NoSiblingAndNoDerivation_ReturnsNull()
    {
        var p = Temp();
        try
        {
            File.WriteAllText(p, "not a key\n");
            Assert.Null(SshKeyInspector.PublicKeyFor(p));
            Assert.Null(SshKeyInspector.PublicKeyFor(Temp("missing")));
        }
        finally { File.Delete(p); }
    }

    [Fact]
    public void PublicKeyFor_DerivesWithSshKeygen_WhenAvailable()
    {
        var p = Temp();
        try
        {
            using var gen = Process.Start(new ProcessStartInfo("ssh-keygen")
            {
                ArgumentList = { "-q", "-t", "ed25519", "-N", "", "-f", p },
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            });
            gen!.WaitForExit(10000);
            if (gen.ExitCode != 0) return;
            File.Delete(p + ".pub");
            Assert.StartsWith("ssh-ed25519 ", SshKeyInspector.PublicKeyFor(p));
        }
        catch (System.ComponentModel.Win32Exception) { /* no ssh-keygen here: nothing to test */ }
        finally { File.Delete(p); File.Delete(p + ".pub"); }
    }
}

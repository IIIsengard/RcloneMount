using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using RcloneMount.Services;
using RcloneMount.UI;
using static RcloneMount.Tests.UiTextTests;

namespace RcloneMount.Tests;

// The connect wizard's window: what kind of server, then a sign-in that is tested before Next works.
[Collection(nameof(SharedStatics))]
public class ConnectWizardFormTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string PublicMsg = "This is the public half. Pick the file without .pub at the end.";
    private const string PuttyMsg = "rclone cannot read PuTTY keys. In PuTTYgen use Conversions > Export OpenSSH key.";
    private const string FtpNote = "FTP often fails behind firewalls and sends passwords unencrypted. If the server offers SSH, use SFTP instead.";
    private const string KeyRefused = "The server refused this key. Add the public key below to ~/.ssh/authorized_keys on the server, then test again.";
    private const string EncryptedPem = "-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIE\n-----END ENCRYPTED PRIVATE KEY-----\n";
    private const string HostKeyChanged = "The server's identity changed during the test. Someone may be intercepting the connection. "
        + "Check the address and port with the server's owner. This server is not tested again in this window.";
    private const string PublicLine = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIExampleExampleExampleExampleExampleExample me@pc";

    private sealed class FakeBackend : IConnectBackend
    {
        public List<string> Calls { get; } = new();
        public string? Error { get; set; } // null: the login works
        public bool CreateThrows { get; set; }
        public TaskCompletionSource? TestGate { get; set; } // holds the test until it is set or cancelled
        public string? LastType { get; private set; }
        public IReadOnlyDictionary<string, string>? LastValues { get; private set; }

        public TaskCompletionSource? CreateGate { get; set; }

        public async Task CreateAsync(string name, string type, IReadOnlyDictionary<string, string> values)
        {
            Calls.Add("create:" + name);
            (LastType, LastValues) = (type, values);
            if (CreateGate != null) await CreateGate.Task;
            if (CreateThrows) throw new InvalidOperationException("config is locked");
        }

        public TaskCompletionSource? DeleteGate { get; set; }

        // Kept apart from Calls: the session tests check the order.
        public List<(string Name, IReadOnlyDictionary<string, string> Values)> Updates { get; } = new();
        public bool UpdateThrows { get; set; }

        public Task UpdateAsync(string name, IReadOnlyDictionary<string, string> values)
        {
            Updates.Add((name, values));
            return UpdateThrows ? Task.FromException(new InvalidOperationException("config is locked")) : Task.CompletedTask;
        }

        public Task DeleteAsync(string name)
        {
            Calls.Add("delete:" + name);
            return DeleteGate?.Task ?? Task.CompletedTask;
        }

        public async Task<RcloneConfigService.TestConnectionResult> TestAsync(string name, CancellationToken ct)
        {
            Calls.Add("test:" + name);
            if (TestGate != null) await TestGate.Task.WaitAsync(ct);
            return new(Error is null, TimeSpan.FromMilliseconds(42), "about", null, null, null, Error);
        }
    }

    private sealed class KeyDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "rcm-wizard-" + Guid.NewGuid().ToString("N"));
        public KeyDir() => Directory.CreateDirectory(Root);

        public string Write(string name, string text)
        {
            var path = Path.Combine(Root, name);
            File.WriteAllText(path, text);
            return path;
        }

        // An OpenSSH key body that the inspector reads as not encrypted; ssh-keygen cannot derive a public key from it.
        public string PlainKey(string name = "id_ed25519")
        {
            var ms = new MemoryStream();
            ms.Write(Encoding.ASCII.GetBytes("openssh-key-v1\0"));
            ms.Write([0, 0, 0, 4]);
            ms.Write(Encoding.ASCII.GetBytes("none"));
            ms.Write(new byte[40]);
            return Write(name, "-----BEGIN OPENSSH PRIVATE KEY-----\n" + Convert.ToBase64String(ms.ToArray()) + "\n-----END OPENSSH PRIVATE KEY-----\n");
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch (IOException) { }
        }
    }

    // The server's folders and the dry run, as the app hands them to the window.
    private sealed class Server
    {
        public List<(string Account, string Path)> Listed { get; } = new();
        public List<JobSpec> Previewed { get; } = new();
        public List<CancellationToken> Tokens { get; } = new();
        public string[] Folders { get; set; } = { "public_html", "logs" };
        public WizardPreviewResult Result { get; set; } = new(0, 0);
        public Exception? PreviewError { get; set; }
        public TaskCompletionSource? PreviewGate { get; set; } // holds the dry run until it is set or cancelled

        public Task<IReadOnlyList<string>> List(string account, string path, CancellationToken ct)
        {
            Listed.Add((account, path));
            return Task.FromResult<IReadOnlyList<string>>(path.Length == 0 ? Folders : Array.Empty<string>());
        }

        // Dry runs that do not stop when cancelled: each answers only when the test says so.
        public Queue<TaskCompletionSource<WizardPreviewResult>> Deaf { get; } = new();

        public async Task<WizardPreviewResult> Preview(JobSpec spec, CancellationToken ct)
        {
            Previewed.Add(spec);
            Tokens.Add(ct);
            if (Deaf.TryDequeue(out var held)) return await held.Task;
            if (PreviewGate != null) await PreviewGate.Task.WaitAsync(ct);
            if (PreviewError != null) throw PreviewError;
            return Result;
        }
    }

    private static ConnectWizardForm Open(FakeBackend backend, string[]? taken = null, WizardStep start = WizardStep.Kind,
        string? existing = null, float scale = 1f, Server? server = null, string[]? letters = null, string? rclone = null)
    {
        server ??= new Server();
        var f = new ConnectWizardForm(backend, taken ?? Array.Empty<string>(), server.List, server.Preview,
            letters ?? new[] { "X:" }, start, existing, rclone);
        if (scale != 1f) f.Font = new Font(f.Font.FontFamily, f.Font.Size * scale);
        f.StartPosition = FormStartPosition.Manual; // Visible is only true on a shown window
        f.Location = new Point(-4000, -4000);
        f.Show();
        Settle();
        return f;
    }

    // DoEvents leaves the base context behind: the next call must resume on this thread.
    private static void Settle()
    {
        var context = SynchronizationContext.Current;
        Application.DoEvents();
        SynchronizationContext.SetSynchronizationContext(context);
    }

    private static T Of<T>(ConnectWizardForm f, string field) => (T)typeof(ConnectWizardForm).GetField(field, Private)!.GetValue(f)!;
    private static TextBox Box(ConnectWizardForm f, string field) => Of<TextBox>(f, field);
    private static Button Btn(ConnectWizardForm f, string field) => Of<Button>(f, field);
    private static string Result(ConnectWizardForm f) => Of<Label>(f, "lblResult").Text;

    private static void Click(ConnectWizardForm f, string button)
    {
        Btn(f, button).PerformClick();
        Settle();
    }

    private static void Wait(ConnectWizardForm f, string task) => Finish(Of<Task?>(f, task));

    private static void ToSignIn(ConnectWizardForm f) => Click(f, "btnNext");

    private static void FillPassword(ConnectWizardForm f, string host = "portal3.example.com", string user = "bob")
    {
        Box(f, "txtHost").Text = host;
        Box(f, "txtUser").Text = user;
        Of<RadioButton>(f, "rdoPassword").Checked = true;
        Box(f, "txtPassword").Text = "pw";
        Settle();
    }

    private static void FillKey(ConnectWizardForm f, string keyFile, string passphrase = "")
    {
        Box(f, "txtHost").Text = "portal3.example.com";
        Box(f, "txtUser").Text = "bob";
        Of<RadioButton>(f, "rdoKey").Checked = true;
        Box(f, "txtKeyFile").Text = keyFile;
        Box(f, "txtPassphrase").Text = passphrase;
        Settle();
    }

    private static void TestSignIn(ConnectWizardForm f)
    {
        Click(f, "btnTest");
        Wait(f, "signIn");
        Settle();
    }

    private static void PressEscape(Form f) => PressKey(f, Keys.Escape);

    private static void PressKey(Form f, Keys key)
    {
        typeof(Form).GetMethod("ProcessDialogKey", Private)!.Invoke(f, new object[] { key });
        Settle();
    }

    // ---- step 1: what kind of server ----

    [Fact]
    public void Opens_OnKindStep_WithNextEnabled_AndBackDisabled() => Sta(() =>
    {
        using var f = Open(new FakeBackend());

        Assert.Equal("Step 1 of 5", Of<Label>(f, "lblStep").Text);
        Assert.Equal("What are you connecting to?", Of<Label>(f, "lblTitle").Text);
        Assert.True(Of<RadioButton>(f, "rdoSftp").Checked); // recommended
        Assert.True(Btn(f, "btnNext").Enabled);
        Assert.False(Btn(f, "btnBack").Enabled);
        Assert.False(Of<Label>(f, "lblFtpNote").Visible);
        Assert.Same(f.AcceptButton, Btn(f, "btnNext"));
        Assert.Same(f.CancelButton, Btn(f, "btnCancel"));
        Assert.All(new[] { "btnBack", "btnNext", "btnCancel", "btnTest", "btnBrowseKey", "btnCopyKey" }, b => Assert.IsType<GlyphButton>(Btn(f, b)));
        Assert.Equal(Theme.SurfaceRaised, f.BackColor);
    });

    [Fact]
    public void ChoosingCloud_ClosesWithUseOtherProvider() => Sta(() =>
    {
        var b = new FakeBackend();
        var f = Open(b);
        Of<RadioButton>(f, "rdoCloud").Checked = true;
        Click(f, "btnNext");
        Wait(f, "closing");

        Assert.Equal(WizardOutcome.UseOtherProvider, f.Outcome);
        Assert.Equal(DialogResult.OK, f.DialogResult);
        Assert.True(f.IsDisposed);
        Assert.Empty(b.Calls);
    });

    [Fact]
    public void UseTheFullForm_ClosesWithUseFullForm() => Sta(() =>
    {
        // From the first step: nothing was made, nothing is deleted.
        var b = new FakeBackend();
        var first = Open(b);
        ClickLink(first);
        Assert.Equal(WizardOutcome.UseFullForm, first.Outcome);
        Assert.True(first.IsDisposed);
        Assert.Empty(b.Calls);

        // After a test made the account: it is taken back first.
        var b2 = new FakeBackend();
        var f = Open(b2);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Assert.True(Of<LinkLabel>(f, "lnkFullForm").Visible); // on every step
        ClickLink(f);
        Assert.Equal(WizardOutcome.UseFullForm, f.Outcome);
        Assert.Equal("delete:portal3", b2.Calls[^1]);
        Assert.Null(f.CreatedAccount);
    });

    private static void ClickLink(ConnectWizardForm f)
    {
        var link = Of<LinkLabel>(f, "lnkFullForm");
        typeof(LinkLabel).GetMethod("OnLinkClicked", Private)!.Invoke(link, new object[] { new LinkLabelLinkClickedEventArgs(link.Links[0]) });
        Wait(f, "closing");
    }

    [Fact]
    public void FTP_ShowsTheSftpFirstNote_AndCanStillContinue() => Sta(() =>
    {
        var f = Open(new FakeBackend());
        var note = Of<Label>(f, "lblFtpNote");
        Of<RadioButton>(f, "rdoFtp").Checked = true;
        Settle();

        Assert.True(note.Visible);
        Assert.StartsWith(FtpNote, note.Text);
        Assert.True(Btn(f, "btnNext").Enabled);
        Of<RadioButton>(f, "rdoSftp").Checked = true;
        Assert.False(note.Visible);
        Of<RadioButton>(f, "rdoFtp").Checked = true;

        Click(f, "btnNext"); // FTP is set up in the full form
        Wait(f, "closing");
        Assert.Equal(WizardOutcome.UseFullForm, f.Outcome);
        Assert.True(f.FtpChosen); // so the full form can start on FTP

        var ftpLink = Open(new FakeBackend());
        Of<RadioButton>(ftpLink, "rdoFtp").Checked = true;
        ClickLink(ftpLink); // the link with FTP chosen means the same
        Assert.True(ftpLink.FtpChosen);

        var sftpLink = Open(new FakeBackend());
        ClickLink(sftpLink);
        Assert.Equal(WizardOutcome.UseFullForm, sftpLink.Outcome);
        Assert.False(sftpLink.FtpChosen);

        var cancelled = Open(new FakeBackend());
        Of<RadioButton>(cancelled, "rdoFtp").Checked = true;
        Click(cancelled, "btnCancel");
        Wait(cancelled, "closing");
        Assert.False(cancelled.FtpChosen);
    });

    // ---- step 2: sign in ----

    [Fact]
    public void SignIn_NextStaysOffUntilLoginTested() => Sta(() =>
    {
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        Assert.Equal("Step 2 of 5", Of<Label>(f, "lblStep").Text);
        Assert.True(Btn(f, "btnBack").Enabled);

        FillPassword(f, host: "  portal3.example.com ", user: " bob ");
        Assert.Equal("portal3", Box(f, "txtName").Text); // suggested from the host
        Assert.False(Btn(f, "btnNext").Enabled);

        TestSignIn(f);
        Assert.Equal("Connected in 42 ms", Result(f));
        Assert.True(f.State.LoginTested);
        Assert.True(Btn(f, "btnNext").Enabled);
        Assert.Equal(new[] { "create:portal3", "test:portal3" }, b.Calls);
        Assert.Equal("sftp", b.LastType);
        Assert.Equal("portal3.example.com", b.LastValues!["host"]); // trimmed
        Assert.Equal("bob", b.LastValues["user"]);
        Assert.Equal("22", b.LastValues["port"]);
        Assert.Equal("pw", b.LastValues["pass"]);
        Assert.Equal("true", b.LastValues["pin_host_key"]);
        var (updated, values) = Assert.Single(b.Updates); // the pin is for this first login only
        Assert.Equal("portal3", updated);
        Assert.Equal("false", Assert.Single(values).Value);
        Assert.Equal("portal3", f.CreatedAccount);

        Box(f, "txtHost").Text = "portal4.example.com";
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.False(f.State.LoginTested);
        Assert.Equal("", Result(f)); // "Connected" no longer applies
    });

    [Fact]
    public void TheSuggestedName_FollowsTheHost_UntilTheUserTypesOne_AndAvoidsTakenNames() => Sta(() =>
    {
        using var f = Open(new FakeBackend(), taken: new[] { "Portal3", "portal3 2" });
        ToSignIn(f);
        var name = Box(f, "txtName");

        Box(f, "txtHost").Text = "portal3.example.com";
        Assert.Equal("portal3 3", name.Text);
        Box(f, "txtHost").Text = "10.0.0.9";
        Assert.Equal("10.0.0.9", name.Text);
        name.Text = "work";
        Box(f, "txtHost").Text = "other.example.com";
        Assert.Equal("work", name.Text);
        name.Text = ""; // cleared: it follows the host again
        Box(f, "txtHost").Text = "web.example.com";
        Assert.Equal("web", name.Text);
    });

    // A single letter reads as a drive on Windows, and a name has at most 64 characters.
    [Theory]
    [InlineData("q.example.com", "", "server")]
    [InlineData("q.example.com", "server|SERVER 2", "server 3")]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901234567890", "", "server")]
    [InlineData("   ", "", "")]
    [InlineData("::1", "", "1")] // "--1" would reach rclone as a flag
    [InlineData("-web.example.com", "", "web")]
    public void TheSuggestedName_IsNeverOneTheRulesRefuse(string host, string taken, string expected) => Sta(() =>
    {
        var takenNames = taken.Split('|', StringSplitOptions.RemoveEmptyEntries);
        using var f = Open(new FakeBackend(), taken: takenNames);
        ToSignIn(f);
        Box(f, "txtHost").Text = host;

        Assert.Equal(expected, Box(f, "txtName").Text);
        if (expected.Length > 0) Assert.Null(new ConnectWizardState { Account = expected }.NameError(takenNames));
    });

    [Fact]
    public void Enter_TestsTheLogin_UntilItIsTested_ThenGoesNext() => Sta(() =>
    {
        var b = new FakeBackend();
        using var f = Open(b);
        Assert.Same(Btn(f, "btnNext"), f.AcceptButton);
        ToSignIn(f);
        FillPassword(f);

        Assert.Same(Btn(f, "btnTest"), f.AcceptButton);
        Assert.True(Of<GlyphButton>(f, "btnTest").Primary);
        Assert.False(Of<GlyphButton>(f, "btnNext").Primary);
        PressKey(f, Keys.Enter);
        Wait(f, "signIn");
        Assert.Equal(new[] { "create:portal3", "test:portal3" }, b.Calls);

        Assert.Same(Btn(f, "btnNext"), f.AcceptButton);
        Assert.True(Of<GlyphButton>(f, "btnNext").Primary);
        Assert.False(Of<GlyphButton>(f, "btnTest").Primary);
        Box(f, "txtUser").Text = "alice";
        Assert.Same(Btn(f, "btnTest"), f.AcceptButton); // changed: test again
    });

    [Fact]
    public void Next_AfterATestedLogin_GoesToStep3_AndBackReturns() => Sta(() =>
    {
        using var f = Open(new FakeBackend());
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Click(f, "btnNext");
        Assert.Equal("Step 3 of 5", Of<Label>(f, "lblStep").Text);
        Click(f, "btnBack");
        Assert.Equal("Step 2 of 5", Of<Label>(f, "lblStep").Text);
        Assert.True(Btn(f, "btnNext").Enabled); // the login still holds
    });

    [Theory]
    [InlineData("txtHost")]
    [InlineData("txtPort")]
    [InlineData("txtUser")]
    [InlineData("txtKeyFile")]
    [InlineData("txtPassphrase")]
    [InlineData("txtPassword")]
    [InlineData("txtName")]
    [InlineData("rdoKey")]
    [InlineData("rdoPassword")]
    public void EverySignInField_TakesBackTheTestedLogin(string field) => Sta(() =>
    {
        using var keys = new KeyDir();
        using var f = Open(new FakeBackend());
        ToSignIn(f);
        if (field is "rdoPassword" or "txtKeyFile" or "txtPassphrase")
            FillKey(f, keys.Write("id", EncryptedPem), "phrase");
        else
            FillPassword(f);
        TestSignIn(f);
        Assert.True(Btn(f, "btnNext").Enabled, field);

        switch (Of<Control>(f, field))
        {
            case RadioButton r: r.Checked = true; break;
            case TextBox t: t.Text += field == "txtPort" ? "2" : "x"; break;
        }
        Settle();

        Assert.False(f.State.LoginTested, field);
        Assert.False(Btn(f, "btnNext").Enabled, field);
    });

    [Theory]
    [InlineData("id_ed25519.pub", PublicLine, PublicMsg)]
    [InlineData("id.ppk", "PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: none\n", PuttyMsg)]
    public void PickingAPubFile_ShowsThePublicHalfMessage_AndKeepsNextOff(string file, string content, string message) => Sta(() =>
    {
        using var keys = new KeyDir();
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        FillKey(f, keys.Write(file, content));

        var label = Of<Label>(f, "lblKeyMessage");
        Assert.Equal(message, label.Text);
        Assert.True(label.Visible);
        Click(f, "btnTest");
        Assert.Empty(b.Calls); // nothing is made for a key rclone cannot use
        Assert.Equal(message, Result(f));
        Assert.False(Btn(f, "btnNext").Enabled);

        Box(f, "txtKeyFile").Text = keys.PlainKey();
        Assert.Equal("", label.Text);
        Assert.False(label.Visible);
    });

    [Fact]
    public void AnEncryptedKey_ShowsThePassphraseBox_AndAsksForIt() => Sta(() =>
    {
        using var keys = new KeyDir();
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        var passphrase = Box(f, "txtPassphrase");

        FillKey(f, keys.PlainKey());
        Assert.False(passphrase.Visible);

        FillKey(f, keys.Write("id_rsa", EncryptedPem));
        Assert.True(passphrase.Visible);
        Click(f, "btnTest");
        Assert.Empty(b.Calls);
        Assert.Equal("Enter the key's passphrase.", Result(f));

        passphrase.Text = "phrase";
        TestSignIn(f);
        Assert.Equal("phrase", b.LastValues!["key_file_pass"]);
        Assert.Equal(Path.Combine(keys.Root, "id_rsa"), b.LastValues["key_file"]);
        Assert.False(b.LastValues.ContainsKey("pass"));
    });

    [Fact]
    public void AKeyPathCopiedWithQuotes_IsUsedWithoutThem() => Sta(() =>
    {
        using var keys = new KeyDir();
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        var key = keys.PlainKey();
        FillKey(f, "\"" + key + "\" ");
        TestSignIn(f);
        Assert.Equal(key, b.LastValues!["key_file"]);
    });

    [Fact]
    public void KeyRefused_ShowsPublicKeyWithCopy() => Sta(() =>
    {
        using var keys = new KeyDir();
        var key = keys.PlainKey();
        keys.Write("id_ed25519.pub", PublicLine + "\n\n");
        var b = new FakeBackend { Error = "ssh: handshake failed: ssh: unable to authenticate, attempted methods [none publickey]" };
        using var f = Open(b);
        ToSignIn(f);
        FillKey(f, key);
        TestSignIn(f);

        Assert.Equal(KeyRefused, Result(f));
        Assert.Equal(PublicLine, Box(f, "txtPublicKey").Text);
        Assert.True(Box(f, "txtPublicKey").Visible);
        Assert.True(Box(f, "txtPublicKey").ReadOnly);
        Assert.True(Btn(f, "btnCopyKey").Visible);
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.Equal("portal3", f.CreatedAccount); // kept, so a retry can replace it

        // A passphrase typed after the refusal keeps the instructions in sight.
        Box(f, "txtPassphrase").Text = "x";
        Assert.Equal(KeyRefused, Result(f));
        Assert.True(Box(f, "txtPublicKey").Visible);

        // Another key file, or a password: the box and its instructions were for the old key.
        Box(f, "txtKeyFile").Text = keys.PlainKey("other");
        Assert.False(Box(f, "txtPublicKey").Visible);
        Assert.Equal("", Result(f));
        TestSignIn(f);
        Of<RadioButton>(f, "rdoPassword").Checked = true;
        Assert.False(Box(f, "txtPublicKey").Visible);
        Assert.Equal("", Result(f));
    });

    [Fact]
    public void KeyRefused_WithoutAPublicKey_SaysWhereToAddIt_WithoutABox() => Sta(() =>
    {
        using var keys = new KeyDir();
        using var f = Open(new FakeBackend { Error = "ssh: unable to authenticate" });
        ToSignIn(f);
        FillKey(f, keys.PlainKey());
        TestSignIn(f);

        Assert.StartsWith("The server refused this key.", Result(f));
        Assert.Contains("~/.ssh/authorized_keys", Result(f));
        Assert.DoesNotContain("below", Result(f));
        Assert.False(Box(f, "txtPublicKey").Visible);
        Assert.False(Btn(f, "btnCopyKey").Visible);
    });

    [Fact]
    public void Unreachable_SaysTheServerCannotBeReached() => Sta(() =>
    {
        using var f = Open(new FakeBackend { Error = "dial tcp 10.0.0.9:2222: i/o timeout" });
        ToSignIn(f);
        FillPassword(f, host: " 10.0.0.9 ");
        Box(f, "txtPort").Text = " 2222";
        TestSignIn(f);

        Assert.Equal("Cannot reach 10.0.0.9 on port 2222. Check the address, the port and your connection.", Result(f));
        Assert.Equal(Theme.Critical, Of<Label>(f, "lblResult").ForeColor);
        Assert.False(Btn(f, "btnNext").Enabled);
    });

    [Theory]
    [InlineData("ssh: handshake failed: knownhosts: key mismatch", HostKeyChanged)]
    [InlineData("ssh: unable to authenticate", "The server refused this user name or password. Check them, then test again.")]
    [InlineData("\nboom\nsecond line", "Sign-in failed: boom")]
    public void OtherFailures_SayWhatToDo(string error, string expected) => Sta(() =>
    {
        using var f = Open(new FakeBackend { Error = error });
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);

        Assert.Equal(expected, Result(f));
        Assert.False(Box(f, "txtPublicKey").Visible);
    });

    // A new test would make the account again and trust whatever key the server offers then.
    [Fact]
    public void AnIdentityChange_RefusesAnotherTest_UntilTheHostOrPortChanges() => Sta(() =>
    {
        var b = new FakeBackend { Error = "ssh: handshake failed: knownhosts: key mismatch" };
        using var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Assert.Equal(HostKeyChanged, Result(f));
        var calls = b.Calls.Count;
        b.Error = null;

        // The same server, however it is written, and whatever else changes.
        foreach (var (host, port) in new[] { ("portal3.example.com", "22"), ("PORTAL3.example.com ", "022") })
        {
            Box(f, "txtHost").Text = host;
            Box(f, "txtPort").Text = port;
            Box(f, "txtUser").Text += "x";
            Box(f, "txtName").Text = "portal3";
            Click(f, "btnTest");
            Assert.Equal(calls, b.Calls.Count); // nothing made, nothing tested
            Assert.Equal(HostKeyChanged, Result(f));
            Assert.Equal(Theme.Critical, Of<Label>(f, "lblResult").ForeColor);
            Assert.False(Btn(f, "btnNext").Enabled);
        }

        Box(f, "txtPort").Text = "2222";
        TestSignIn(f);
        Assert.Equal("Connected in 42 ms", Result(f));
    });

    // rclone before 1.75 ignores pin_host_key: said plainly, never a block.
    [Theory]
    [InlineData("rclone v1.74.2", true)]
    [InlineData("rclone v1.75.0", false)]
    [InlineData(null, false)]
    public void AnOldRclone_SaysTheServersIdentityIsNotRemembered(string? version, bool warned) => Sta(() =>
    {
        using var f = Open(new FakeBackend(), rclone: version);
        ToSignIn(f);
        FillPassword(f);

        var note = Of<Label>(f, "lblOldRclone");
        Assert.Equal(warned, note.Visible);
        Assert.Equal("This rclone is older than 1.75, so it does not remember the server's identity. "
            + "A different server at this address would not be noticed. To fix this, update rclone on the Settings page.", note.Text);
        TestSignIn(f);
        Assert.True(Btn(f, "btnNext").Enabled);
    });

    [Fact]
    public void ALongError_IsCutTo150Characters() => Sta(() =>
    {
        using var f = Open(new FakeBackend { Error = new string('e', 400) });
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);

        Assert.Equal("Sign-in failed: " + new string('e', 150) + "…", Result(f));
    });

    [Fact]
    public void MissingFields_AreNamed_AndNothingIsMade() => Sta(() =>
    {
        var b = new FakeBackend();
        using var f = Open(b, taken: new[] { "portal3" });
        ToSignIn(f);

        Click(f, "btnTest");
        Assert.Equal("Enter the server's address.", Result(f));
        Box(f, "txtHost").Text = "portal3.example.com";
        Box(f, "txtPort").Text = "0";
        Click(f, "btnTest");
        Assert.Equal("Port must be a number from 1 to 65535.", Result(f));
        Box(f, "txtPort").Text = "22";
        Click(f, "btnTest");
        Assert.Equal("Enter the user name.", Result(f));
        Box(f, "txtUser").Text = "bob";
        Click(f, "btnTest");
        Assert.Equal("Choose your SSH key file.", Result(f));
        Of<RadioButton>(f, "rdoPassword").Checked = true;
        Click(f, "btnTest");
        Assert.Equal("Enter the password.", Result(f));
        Box(f, "txtPassword").Text = "pw";
        Box(f, "txtName").Text = "PORTAL3";
        Click(f, "btnTest");
        Assert.Equal("An account named 'PORTAL3' already exists.", Result(f));
        Assert.Empty(b.Calls);
    });

    [Fact]
    public void ARetryThatCannotRemakeTheAccount_SaysTheOldOneIsGone() => Sta(() =>
    {
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        b.CreateThrows = true;
        Box(f, "txtPassword").Text = "pw2";
        TestSignIn(f);

        Assert.Equal(new[] { "create:portal3", "test:portal3", "delete:portal3", "create:portal3" }, b.Calls);
        Assert.Null(f.CreatedAccount);
        Assert.Equal("The account from the last test was removed, and making it again failed: config is locked", Result(f));
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.True(Btn(f, "btnTest").Enabled);
    });

    // Test again without an edit: only the new result counts.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARetestThatFails_TakesBackTheTestedLogin(bool remakeFails) => Sta(() =>
    {
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Assert.True(Btn(f, "btnNext").Enabled);

        if (remakeFails) b.CreateThrows = true; // the old account is removed, and none is made
        else b.Error = "boom";
        TestSignIn(f);

        Assert.False(f.State.LoginTested);
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.Same(Btn(f, "btnTest"), f.AcceptButton);
    });

    [Fact]
    public void WhenThePinCannotBeTurnedOff_TheLoginIsNotTested() => Sta(() =>
    {
        var b = new FakeBackend { UpdateThrows = true };
        using var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);

        Assert.False(f.State.LoginTested);
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.Equal("Sign-in failed: config is locked", Result(f));
        Assert.Equal("portal3", f.CreatedAccount); // still made: Cancel takes it back
    });

    // A screen reader hears a result without moving to it.
    [Fact]
    public void Results_AreAnnounced() => Sta(() =>
    {
        using var f = Open(new FakeBackend());
        Assert.All(new[] { "lblResult", "lblPreview", "lblDeleteNotice" },
            l => Assert.Equal(System.Windows.Forms.Automation.AutomationLiveSetting.Polite, Of<Label>(f, l).LiveSetting));

        ToSignIn(f);
        Click(f, "btnTest");
        Click(f, "btnTest"); // the same words again are read out again
        Assert.Equal("Enter the server's address.", Result(f));
    });

    [Fact]
    public void PasswordBoxes_AreMasked() => Sta(() =>
    {
        using var f = Open(new FakeBackend());
        Assert.True(Box(f, "txtPassphrase").UseSystemPasswordChar);
        Assert.True(Box(f, "txtPassword").UseSystemPasswordChar);
    });

    [Fact]
    public void TheLabels_UseNoRcloneSettingNames() => Sta(() =>
    {
        using var f = Open(new FakeBackend());
        ToSignIn(f);
        var texts = Descendants(f).Select(c => c.Text).Where(t => t.Length > 0).ToArray();

        foreach (var label in new[] { "Server address", "Port", "User name", "Sign in with", "SSH key file", "Password", "Key passphrase", "Name this account", "Test sign-in" })
            Assert.Contains(label, texts);
        Assert.DoesNotContain(texts, t => t.Contains("key_file") || t.Contains("pin_host_key") || t.Contains("known_hosts") || t.Contains("pass="));
    });

    private static IEnumerable<Control> Descendants(Control root) =>
        root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    // ---- leaving ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancel_RollsBackTheCreatedAccount(bool escape) => Sta(() =>
    {
        var b = new FakeBackend();
        var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);

        if (escape) PressEscape(f); else Click(f, "btnCancel");
        Wait(f, "closing");

        Assert.Equal(new[] { "create:portal3", "test:portal3", "delete:portal3" }, b.Calls);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
        Assert.Equal(DialogResult.Cancel, f.DialogResult);
        Assert.Null(f.CreatedAccount);
        Assert.True(f.IsDisposed);
    });

    [Fact]
    public void ClosingTheWindow_RollsBackToo() => Sta(() =>
    {
        var b = new FakeBackend();
        var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        b.DeleteGate = new();

        f.Close();
        Settle();
        Assert.Equal("delete:portal3", b.Calls[^1]);
        Assert.False(f.IsDisposed); // waits for the account to go
        Assert.All(new[] { "btnBack", "btnNext", "btnCancel", "btnTest" }, n => Assert.False(Btn(f, n).Enabled, n));
        b.DeleteGate.SetResult();
        Wait(f, "closing");

        Assert.Equal("delete:portal3", b.Calls[^1]);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
        Assert.True(f.IsDisposed);
    });

    [Fact]
    public void CancelWhileTheTestRuns_StopsIt_ThenRemovesTheAccountOnce() => Sta(() =>
    {
        var b = new FakeBackend { TestGate = new() };
        var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        Click(f, "btnTest");

        Assert.False(Btn(f, "btnTest").Enabled); // no second test while one runs
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.False(Btn(f, "btnBack").Enabled);
        Btn(f, "btnTest").PerformClick();
        Click(f, "btnCancel");
        Assert.False(Btn(f, "btnCancel").Enabled); // while the account is taken back
        Wait(f, "closing");

        Assert.Equal(new[] { "create:portal3", "test:portal3", "delete:portal3" }, b.Calls);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
        Assert.True(f.IsDisposed);
    });

    [Fact]
    public void AnAccountThatAlreadyExisted_IsNeverDeleted() => Sta(() =>
    {
        var b = new FakeBackend();
        var f = Open(b, start: WizardStep.Folder, existing: "mine");

        Assert.Equal("Step 3 of 5", Of<Label>(f, "lblStep").Text);
        Assert.False(Btn(f, "btnBack").Enabled); // its sign-in was not made here
        Assert.Equal("mine", f.State.Account);
        Click(f, "btnCancel");
        Wait(f, "closing");

        Assert.Empty(b.Calls);
        Assert.Null(f.CreatedAccount);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
    });

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    // As the app opens it: modal. One click on X, one Esc or one Cancel closes it, with or without an account to take back.
    [Theory]
    [InlineData("x", false)]
    [InlineData("escape", false)]
    [InlineData("cancel", false)]
    [InlineData("x", true)]
    [InlineData("escape", true)]
    public void UnderShowDialog_OneCloseIsEnough(string how, bool tested) => Sta(() =>
    {
        const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;
        var b = new FakeBackend();
        using var f = new ConnectWizardForm(b, Array.Empty<string>(),
            (_, _, _) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()),
            (_, _) => Task.FromResult(new WizardPreviewResult(0, 0)), new[] { "X:" })
        { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000) };
        var attempts = 0;
        var stuck = false;
        using var once = new System.Windows.Forms.Timer { Interval = 50 };
        once.Tick += (_, _) =>
        {
            once.Stop();
            attempts++;
            if (how == "x") SendMessage(f.Handle, WM_SYSCOMMAND, SC_CLOSE, IntPtr.Zero);
            else if (how == "escape") typeof(Form).GetMethod("ProcessDialogKey", Private)!.Invoke(f, new object[] { Keys.Escape });
            else Btn(f, "btnCancel").PerformClick();
        };
        using var watchdog = new System.Windows.Forms.Timer { Interval = 3000 };
        watchdog.Tick += (_, _) => { watchdog.Stop(); stuck = true; f.Dispose(); };
        f.Shown += (_, _) =>
        {
            if (tested)
            {
                Btn(f, "btnNext").PerformClick();
                FillPassword(f);
                Btn(f, "btnTest").PerformClick(); // the fake answers at once
            }
            once.Start();
            watchdog.Start();
        };

        var result = f.ShowDialog();

        Assert.False(stuck, "still open after one close");
        Assert.Equal(1, attempts);
        Assert.Equal(DialogResult.Cancel, result);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
        Assert.Equal(tested ? new[] { "create:portal3", "test:portal3", "delete:portal3" } : Array.Empty<string>(), b.Calls);
    });

    // Windows shutting down or the app exiting is never held up; the caller learns what may be left behind.
    [Theory]
    [InlineData(CloseReason.ApplicationExitCall)]
    [InlineData(CloseReason.WindowsShutDown)]
    [InlineData(CloseReason.TaskManagerClosing)]
    public void AppExitOrShutdown_IsNotRefused_AndNamesTheAccountStillThere(CloseReason reason) => Sta(() =>
    {
        var b = new FakeBackend();
        using var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        b.DeleteGate = new(); // the delete does not finish before the app is gone

        var e = new FormClosingEventArgs(reason, false);
        typeof(ConnectWizardForm).GetMethod("OnFormClosing", Private)!.Invoke(f, new object[] { e });

        Assert.False(e.Cancel);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
        Assert.Equal("portal3", f.CreatedAccount);
        Assert.Equal("delete:portal3", b.Calls[^1]); // started at once: the process may end before the next message
        Settle();
        b.DeleteGate.SetResult();
        Wait(f, "closing");
        Assert.Null(f.CreatedAccount); // the delete got through after all
    });

    [Fact]
    public void AppExitWhileTheAccountIsBeingMade_NamesIt() => Sta(() =>
    {
        var b = new FakeBackend { CreateGate = new() };
        using var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        Click(f, "btnTest"); // rclone is still writing the account

        var e = new FormClosingEventArgs(CloseReason.ApplicationExitCall, false);
        typeof(ConnectWizardForm).GetMethod("OnFormClosing", Private)!.Invoke(f, new object[] { e });

        Assert.False(e.Cancel);
        Assert.Equal("portal3", f.CreatedAccount);
        b.CreateGate.SetResult();
        Wait(f, "closing");
        Assert.Equal("delete:portal3", b.Calls[^1]); // the rollback waited for it, then took it back
        Assert.Null(f.CreatedAccount);
    });

    [Fact]
    public void WhileClosing_ThePageIsOff_NotOnlyTheButtons() => Sta(() =>
    {
        var b = new FakeBackend();
        var f = Open(b);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Click(f, "btnBack");
        b.DeleteGate = new();

        Btn(f, "btnCancel").PerformClick();
        Settle();
        Assert.False(Of<RadioButton>(f, "rdoCloud").Enabled); // no choice can be changed while the account goes
        Assert.False(Of<LinkLabel>(f, "lnkFullForm").Enabled);
        b.DeleteGate.SetResult();
        Wait(f, "closing");
        Assert.True(f.IsDisposed);
    });

    // ---- steps 3 to 5: server folder, what should happen, check and finish ----

    private const string HomeRefused = "Pick a folder on the server. Syncing into the home folder can delete other files there.";

    private static Label Lbl(ConnectWizardForm f, string field) => Of<Label>(f, field);
    private static string Step(ConnectWizardForm f) => Lbl(f, "lblStep").Text;

    // Opens the server's folder list as the user would, and picks a folder in it (null: the folder shown, home).
    private static void PickServerFolder(ConnectWizardForm f, string? folder)
    {
        var picked = false;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        using var poll = new System.Windows.Forms.Timer { Interval = 20 };
        poll.Tick += (_, _) =>
        {
            var dialog = Application.OpenForms.OfType<RemoteFolderDialog>().FirstOrDefault();
            if (DateTime.UtcNow > deadline) { poll.Stop(); dialog?.Close(); return; }
            if (dialog is null) return;
            var use = (Button)typeof(RemoteFolderDialog).GetField("btnUse", Private)!.GetValue(dialog)!;
            if (!use.Enabled) return; // still listing
            poll.Stop();
            if (folder is not null) ((ListBox)typeof(RemoteFolderDialog).GetField("lstFolders", Private)!.GetValue(dialog)!).SelectedItem = folder;
            picked = true;
            use.PerformClick();
        };
        poll.Start();
        Click(f, "btnBrowseServer"); // modal: back when the dialog closes
        Assert.True(picked, "the server's folders were not listed");
    }

    // From the folder step of an account that already exists.
    private static ConnectWizardForm AtGoal(Server server, string? folder = "public_html", string[]? letters = null, FakeBackend? backend = null, float scale = 1f)
    {
        var f = Open(backend ?? new FakeBackend(), start: WizardStep.Folder, existing: "mine", server: server, letters: letters, scale: scale);
        PickServerFolder(f, folder);
        Click(f, "btnNext");
        Assert.Equal("Step 4 of 5", Step(f));
        return f;
    }

    private static void ToReview(ConnectWizardForm f, string goal, string? local = null)
    {
        Of<RadioButton>(f, goal).Checked = true;
        if (local is not null) Box(f, "txtLocalFolder").Text = local;
        Settle();
        Click(f, "btnNext");
        Assert.Equal("Step 5 of 5", Step(f));
    }

    private static void WaitPreview(ConnectWizardForm f)
    {
        Wait(f, "previewRun");
        Settle();
    }

    [Fact]
    public void ForAnAccountAlreadyMade_UseTheFullForm_IsNotOffered() => Sta(() =>
    {
        using var fresh = Open(new FakeBackend());
        Assert.True(Of<LinkLabel>(fresh, "lnkFullForm").Visible);

        using var f = Open(new FakeBackend(), start: WizardStep.Folder, existing: "mine");
        Assert.False(Of<LinkLabel>(f, "lnkFullForm").Visible); // it would start a second account
    });

    [Fact]
    public void FolderStep_NextStaysOffUntilAFolderIsPicked() => Sta(() =>
    {
        var server = new Server();
        using var f = Open(new FakeBackend(), start: WizardStep.Folder, existing: "mine", server: server);
        var box = Box(f, "txtServerFolder");

        Assert.Equal("Pick the server folder", Lbl(f, "lblTitle").Text);
        Assert.Contains("Choose the folder on the server this will use.", Descendants(f).Select(c => c.Text));
        Assert.True(box.ReadOnly);
        Assert.Equal("", box.Text);
        Assert.IsType<GlyphButton>(Btn(f, "btnBrowseServer"));
        Assert.False(Btn(f, "btnNext").Enabled);

        PickServerFolder(f, "public_html");
        Assert.Equal(("mine", ""), server.Listed[0]); // the account's folders, from its home folder
        Assert.Equal("public_html", f.State.ServerFolder);
        Assert.Equal("public_html", box.Text);
        Assert.True(Btn(f, "btnNext").Enabled);

        PickServerFolder(f, null); // the folder shown: home
        Assert.Equal("", f.State.ServerFolder);
        Assert.Equal("Home folder", box.Text);
        Assert.True(Btn(f, "btnNext").Enabled); // fine for a drive or a copy
    });

    [Fact]
    public void GoalStep_DriveNeedsALetter_CopyAndSyncNeedAnExistingLocalFolder() => Sta(() =>
    {
        using var local = new KeyDir();
        using var full = AtGoal(new Server(), letters: Array.Empty<string>());
        Assert.True(Of<RadioButton>(full, "rdoDrive").Checked); // nothing is copied: the safe first choice
        Assert.False(Btn(full, "btnNext").Enabled);
        Assert.True(Lbl(full, "lblGoalError").Visible);
        Assert.Equal("No drive letter is free. Disconnect a drive first.", Lbl(full, "lblGoalError").Text);

        using var f = AtGoal(new Server(), letters: new[] { "X:", "Y:" });
        var texts = Descendants(f).Select(c => c.Text).ToArray();
        foreach (var text in new[] { "Open as a drive", "Copy a folder to the server once", "Keep a folder on the server in sync with this PC" })
            Assert.Contains(text, texts);
        var letters = Of<ThemedDropDown>(f, "cbDriveLetter");
        var folder = Box(f, "txtLocalFolder");
        var error = Lbl(f, "lblGoalError");
        Assert.True(letters.Visible);
        Assert.False(folder.Visible);
        Assert.Equal(new object[] { "X:", "Y:" }, letters.Items);
        Assert.Equal("X:", f.State.DriveLetter);
        Assert.True(Btn(f, "btnNext").Enabled);
        letters.SelectedIndex = 1;
        Assert.Equal("Y:", f.State.DriveLetter);

        foreach (var (choice, goal) in new[] { ("rdoCopy", WizardGoal.CopyOnce), ("rdoSync", WizardGoal.KeepInSync) })
        {
            Of<RadioButton>(f, choice).Checked = true;
            Settle();
            Assert.Equal(goal, f.State.Goal);
            Assert.False(letters.Visible);
            Assert.True(folder.Visible);
            Assert.True(Btn(f, "btnBrowseLocal").Visible);
            folder.Text = "";
            Assert.False(Btn(f, "btnNext").Enabled);
            Assert.False(error.Visible); // nothing typed yet: nothing to complain about
            folder.Text = Path.Combine(local.Root, "gone");
            Assert.True(Btn(f, "btnNext").Enabled); // the disk is not asked on each key: a dead network path would stall
            Assert.False(error.Visible);
            Click(f, "btnNext");
            Assert.Equal("Step 4 of 5", Step(f));
            Assert.True(error.Visible);
            Assert.Equal("This folder does not exist on this PC.", error.Text);
            Assert.Equal(Theme.Critical, error.ForeColor);
            folder.Text = "."; // read against whatever folder the app runs in
            Assert.False(Btn(f, "btnNext").Enabled);
            Assert.Equal("Enter the folder's full path, or use Browse.", error.Text);
            folder.Text = "\"" + local.Root + "\" "; // Explorer's "Copy as path"
            Assert.Equal(local.Root, f.State.LocalFolder);
            Assert.True(Btn(f, "btnNext").Enabled);
            Assert.False(error.Visible);
        }
    });

    [Fact]
    public void GoalStep_KeepInSync_WithServerHomeFolder_ShowsFolderError_AndNextOff() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server(), folder: null); // home
        var error = Lbl(f, "lblGoalError");

        Of<RadioButton>(f, "rdoSync").Checked = true;
        Box(f, "txtLocalFolder").Text = local.Root;
        Settle();
        Assert.True(error.Visible);
        Assert.Equal(HomeRefused, error.Text);
        Assert.Equal(Theme.Critical, error.ForeColor);
        Assert.False(Btn(f, "btnNext").Enabled);

        Of<RadioButton>(f, "rdoCopy").Checked = true; // a copy deletes nothing
        Assert.False(error.Visible);
        Assert.True(Btn(f, "btnNext").Enabled);

        Of<RadioButton>(f, "rdoSync").Checked = true;
        Click(f, "btnBack");
        PickServerFolder(f, "public_html");
        Click(f, "btnNext");
        Assert.True(Of<RadioButton>(f, "rdoSync").Checked);
        Assert.False(error.Visible);
        Assert.True(Btn(f, "btnNext").Enabled);
    });

    [Theory]
    [InlineData("rdoCopy", 7, 0, "Upload 7 files")]
    [InlineData("rdoSync", 7, 2, "Upload 5 files, delete 2")]
    [InlineData("rdoSync", 1, 0, "Upload 1 file")]
    [InlineData("rdoSync", 2, 2, "Delete 2 files")]
    public void Review_Copy_RunsPreviewAndNamesTheButton(string goal, int total, int deletes, string button) => Sta(() =>
    {
        using var local = new KeyDir();
        var server = new Server { Result = new(total, deletes) };
        using var f = AtGoal(server);
        ToReview(f, goal, local.Root);
        WaitPreview(f);

        var spec = Assert.Single(server.Previewed);
        Assert.True(spec.DryRun);
        Assert.Equal(goal == "rdoSync" ? TransferOperation.Sync : TransferOperation.Copy, spec.Operation);
        Assert.Equal("", spec.SourceRemote); // this PC
        Assert.Equal(local.Root, spec.SourcePath);
        Assert.Equal("mine", spec.DestRemote);
        Assert.Equal("public_html", spec.DestPath);
        Assert.Equal(button, Btn(f, "btnNext").Text);
        Assert.True(Btn(f, "btnNext").Enabled);
        Assert.True(Btn(f, "btnBack").Enabled);
        Assert.Equal("Upload to mine", Box(f, "txtJobName").Text);
        Assert.True(Box(f, "txtJobName").Visible);
        Assert.Contains(local.Root, Lbl(f, "lblSummary").Text);
        Assert.Contains("public_html", Lbl(f, "lblSummary").Text);

        var notice = Lbl(f, "lblDeleteNotice");
        var warning = Lbl(f, "lblSyncWarning");
        Assert.Equal(deletes > 0, notice.Visible);
        Assert.Equal(deletes > 0, warning.Visible);
        if (deletes > 0)
        {
            Assert.Equal("2 files on the server will be deleted", notice.Text);
            Assert.Equal(Theme.Critical, notice.ForeColor);
            Assert.Equal("Sync will DELETE files at mine:public_html that don't exist at the source.", warning.Text);
        }
    });

    // Back, then Next with the same counts: the notice is set anew, so a screen reader reads it out again.
    [Fact]
    public void Review_AgainWithTheSameDeletes_SetsTheNoticeAnew() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server { Result = new(7, 2) });
        ToReview(f, "rdoSync", local.Root);
        WaitPreview(f);
        var notice = Lbl(f, "lblDeleteNotice");
        Assert.Equal("2 files on the server will be deleted", notice.Text);
        var texts = new List<string>();
        notice.TextChanged += (_, _) => texts.Add(notice.Text);

        Click(f, "btnBack");
        Click(f, "btnNext");
        WaitPreview(f);

        Assert.Equal(new[] { "", "2 files on the server will be deleted" }, texts);
        Assert.True(notice.Visible);
    });

    [Fact]
    public void Review_NothingToDo_SaysSaveJob() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server { Result = new(0, 0) });
        ToReview(f, "rdoSync", local.Root);
        WaitPreview(f);

        Assert.Equal("Save job", Btn(f, "btnNext").Text);
        Assert.True(Btn(f, "btnNext").Enabled);
        Assert.False(Lbl(f, "lblDeleteNotice").Visible);
        Assert.Equal("Nothing to upload: the server already has these files.", Lbl(f, "lblPreview").Text);
    });

    [Fact]
    public void Review_OnlyAnEmptyFolderGoes_SaysSo_AndTakesAClick() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server { Result = new(1, 0, 1) });
        ToReview(f, "rdoSync", local.Root);
        WaitPreview(f);

        Assert.Equal("Delete 1 folder", Btn(f, "btnNext").Text);
        Assert.True(Lbl(f, "lblDeleteNotice").Visible);
        Assert.Equal("1 folder on the server will be deleted", Lbl(f, "lblDeleteNotice").Text);
        Assert.True(Lbl(f, "lblSyncWarning").Visible);
        Assert.Equal("Sync will DELETE folders at mine:public_html that don't exist at the source.", Lbl(f, "lblSyncWarning").Text);
        Assert.False(Lbl(f, "lblPreview").Visible); // not "nothing to upload"
        Assert.Null(f.AcceptButton); // a delete: Enter does not finish it
    });

    [Fact]
    public void Review_PreviewFails_ShowsTheError_AndOffersNoFinish() => Sta(() =>
    {
        using var local = new KeyDir();
        var server = new Server { PreviewError = new InvalidOperationException("\ndirectory not found\nsecond line") };
        using var f = AtGoal(server);
        ToReview(f, "rdoCopy", local.Root);
        WaitPreview(f);

        var status = Lbl(f, "lblPreview");
        Assert.Equal("Could not check what will change: directory not found\nPress Back, then Next, to try again.", status.Text);
        Assert.Equal(Theme.Critical, status.ForeColor);
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.Equal("Next", Btn(f, "btnNext").Text);
        Assert.True(Btn(f, "btnBack").Enabled);

        server.PreviewError = new InvalidOperationException(new string('e', 400));
        Click(f, "btnBack");
        Assert.Equal("Step 4 of 5", Step(f));
        Click(f, "btnNext");
        WaitPreview(f);
        Assert.StartsWith("Could not check what will change: " + new string('e', 150) + "…\n", status.Text);

        server.PreviewError = null;
        Click(f, "btnBack");
        Click(f, "btnNext");
        WaitPreview(f);
        Assert.True(Btn(f, "btnNext").Enabled); // the second try works
        Assert.Equal(3, server.Previewed.Count);
    });

    [Fact]
    public void Review_Drive_FinishSetsResultMountWithRemotePathAndLetter() => Sta(() =>
    {
        var server = new Server();
        var b = new FakeBackend();
        var f = AtGoal(server, letters: new[] { "X:", "Y:" }, backend: b);
        Of<ThemedDropDown>(f, "cbDriveLetter").SelectedIndex = 1;
        ToReview(f, "rdoDrive");

        Assert.Empty(server.Previewed); // nothing is copied, so nothing to preview
        Assert.Equal("Connect drive Y:", Btn(f, "btnNext").Text);
        Assert.True(Btn(f, "btnNext").Enabled);
        Assert.False(Box(f, "txtJobName").Visible);
        Assert.Contains("Y:", Lbl(f, "lblSummary").Text);
        Assert.Contains("public_html", Lbl(f, "lblSummary").Text);

        Click(f, "btnNext");
        Wait(f, "closing");
        Assert.Equal(WizardOutcome.Finished, f.Outcome);
        Assert.Equal(DialogResult.OK, f.DialogResult);
        Assert.True(f.IsDisposed);
        var mount = f.ResultMount!;
        Assert.Equal("mine", mount.RemoteName);
        Assert.Equal("public_html", mount.RemotePath);
        Assert.Equal("Y:", mount.DriveLetter);
        Assert.False(mount.AutoMount);
        Assert.Equal(new RcloneMount.Models.Mount().VfsCacheMode, mount.VfsCacheMode);
        Assert.Null(f.ResultJob);
        Assert.Null(f.ResultSavedJob);
        Assert.Empty(b.Calls); // an account that existed is never touched
    });

    [Fact]
    public void Finish_SetsOutcomeFinished_AndKeepsTheAccount() => Sta(() =>
    {
        using var local = new KeyDir();
        var b = new FakeBackend();
        var server = new Server { Result = new(3, 0) };
        var f = Open(b, server: server);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Click(f, "btnNext");
        PickServerFolder(f, "public_html");
        Assert.Equal(("portal3", ""), server.Listed[0]);
        Click(f, "btnNext");
        ToReview(f, "rdoCopy", local.Root);
        WaitPreview(f);
        Assert.Equal("Upload to portal3", Box(f, "txtJobName").Text);
        Box(f, "txtJobName").Text = "  Site upload ";

        Click(f, "btnNext");
        Wait(f, "closing");
        Assert.Equal(new[] { "create:portal3", "test:portal3" }, b.Calls); // no delete
        Assert.Equal(WizardOutcome.Finished, f.Outcome);
        Assert.Equal(DialogResult.OK, f.DialogResult);
        Assert.Null(f.CreatedAccount); // kept: nothing is left to take back
        Assert.True(f.IsDisposed);
        Assert.Equal("Site upload", f.ResultSavedJob!.Name);
        Assert.Equal("portal3", f.ResultJob!.DestRemote);
    });

    [Fact]
    public void TheJobName_IsSuggestedFromTheAccount_AndFitsIn60Characters() => Sta(() =>
    {
        using var local = new KeyDir();
        var name = new string('a', 64);
        using var f = Open(new FakeBackend(), start: WizardStep.Folder, existing: name);
        PickServerFolder(f, null);
        Click(f, "btnNext");
        ToReview(f, "rdoCopy", local.Root);
        WaitPreview(f);

        var job = Box(f, "txtJobName");
        Assert.Equal(("Upload to " + name)[..60], job.Text);
        job.Text = "";
        Click(f, "btnNext");
        Wait(f, "closing");
        Assert.Equal(("Upload to " + name)[..60], f.ResultSavedJob!.Name); // a cleared name is not saved blank
    });

    [Fact]
    public void BackAfterReview_CancelsPendingPreview() => Sta(() =>
    {
        using var local = new KeyDir();
        var server = new Server { PreviewGate = new(), Result = new(4, 1) };
        using var f = AtGoal(server);
        ToReview(f, "rdoCopy", local.Root);

        Assert.Equal("Checking what will change…", Lbl(f, "lblPreview").Text);
        Assert.False(Btn(f, "btnNext").Enabled);
        Assert.True(Btn(f, "btnBack").Enabled); // Back stops the check
        Assert.True(Btn(f, "btnCancel").Enabled);
        Click(f, "btnBack");
        Assert.True(server.Tokens[0].IsCancellationRequested);
        WaitPreview(f);
        Assert.Equal("Step 4 of 5", Step(f));
        Assert.Equal("Next", Btn(f, "btnNext").Text);
        Assert.True(Btn(f, "btnNext").Enabled);

        server.PreviewGate = null;
        Of<RadioButton>(f, "rdoSync").Checked = true; // changed: checked again
        Settle();
        Click(f, "btnNext");
        WaitPreview(f);
        Assert.Equal(2, server.Previewed.Count);
        Assert.Equal(TransferOperation.Sync, server.Previewed[1].Operation);
        Assert.Equal("Upload 3 files, delete 1", Btn(f, "btnNext").Text);
    });

    [Fact]
    public void BackFromReview_KeepsTheChosenGoal_WhereverTheFocusWas() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server());
        ToReview(f, "rdoSync", local.Root);
        WaitPreview(f);
        Box(f, "txtJobName").Focus();
        Settle();

        Click(f, "btnBack"); // the focused page hides and hands the focus on
        Assert.True(Of<RadioButton>(f, "rdoSync").Checked);
        Assert.Equal(WizardGoal.KeepInSync, f.State.Goal);
    });

    [Theory]
    [InlineData("rdoCopy", TransferOperation.Copy, "Copy")]
    [InlineData("rdoSync", TransferOperation.Sync, "Sync")]
    public void ResultJob_UsesLocalSourceAndServerDestination_NotDryRun(string goal, TransferOperation op, string saved) => Sta(() =>
    {
        using var local = new KeyDir();
        var f = AtGoal(new Server { Result = new(2, 0) });
        ToReview(f, goal, local.Root);
        WaitPreview(f);
        Click(f, "btnNext");
        Wait(f, "closing");

        var job = f.ResultJob!;
        Assert.Equal(op, job.Operation);
        Assert.False(job.DryRun);
        Assert.Equal("", job.SourceRemote);
        Assert.Equal(local.Root, job.SourcePath);
        Assert.Equal("mine", job.DestRemote);
        Assert.Equal("public_html", job.DestPath);

        var savedJob = f.ResultSavedJob!;
        Assert.Equal("Upload to mine", savedJob.Name);
        Assert.Equal(saved, savedJob.Operation);
        Assert.Equal("", savedJob.SourceRemote);
        Assert.Equal(local.Root, savedJob.SourcePath);
        Assert.Equal("mine", savedJob.DestRemote);
        Assert.Equal("public_html", savedJob.DestPath);
        Assert.False(savedJob.DryRun);
        Assert.Equal("", savedJob.Schedule);
        Assert.Equal("", savedJob.ExtraFlags);
        Assert.Null(f.ResultMount);
    });

    [Fact]
    public void CancelWhileThePreviewRuns_StopsIt_ThenRemovesTheAccountOnce() => Sta(() =>
    {
        using var local = new KeyDir();
        var b = new FakeBackend();
        var server = new Server { PreviewGate = new() };
        var f = Open(b, server: server);
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Click(f, "btnNext");
        PickServerFolder(f, "public_html");
        Click(f, "btnNext");
        ToReview(f, "rdoCopy", local.Root);

        Click(f, "btnCancel");
        Wait(f, "closing");
        Assert.True(server.Tokens[0].IsCancellationRequested);
        Wait(f, "previewRun"); // ends without an error reaching the user
        Assert.Equal(new[] { "create:portal3", "test:portal3", "delete:portal3" }, b.Calls);
        Assert.Equal(WizardOutcome.Cancelled, f.Outcome);
        Assert.Null(f.ResultJob);
        Assert.Null(f.ResultSavedJob);
        Assert.True(f.IsDisposed);
    });

    [Fact]
    public void AStalePreview_ThatIgnoresTheCancel_AndAnswersLast_ChangesNothing() => Sta(() =>
    {
        using var local = new KeyDir();
        var (old, current) = (new TaskCompletionSource<WizardPreviewResult>(), new TaskCompletionSource<WizardPreviewResult>());
        var server = new Server();
        server.Deaf.Enqueue(old);
        server.Deaf.Enqueue(current);
        using var f = AtGoal(server);
        ToReview(f, "rdoSync", local.Root);
        var oldRun = Of<Task?>(f, "previewRun");
        Click(f, "btnBack");
        ToReview(f, "rdoCopy");

        current.SetResult(new(2, 0));
        WaitPreview(f);
        Assert.Equal("Upload 2 files", Btn(f, "btnNext").Text);

        old.SetResult(new(9, 3));
        Finish(oldRun);
        Settle();
        Assert.Equal("Upload 2 files", Btn(f, "btnNext").Text);
        Assert.False(Lbl(f, "lblDeleteNotice").Visible);
        Assert.False(Lbl(f, "lblSyncWarning").Visible);

        Click(f, "btnNext");
        Wait(f, "closing");
        Assert.Equal(TransferOperation.Copy, f.ResultJob!.Operation);
    });

    [Fact]
    public void AStalePreview_ThatAnswersFirst_LeavesTheNewerOneRunning_AndStoppable() => Sta(() =>
    {
        using var local = new KeyDir();
        var (old, current) = (new TaskCompletionSource<WizardPreviewResult>(), new TaskCompletionSource<WizardPreviewResult>());
        var server = new Server();
        server.Deaf.Enqueue(old);
        server.Deaf.Enqueue(current);
        using var f = AtGoal(server);
        ToReview(f, "rdoSync", local.Root);
        var oldRun = Of<Task?>(f, "previewRun");
        Click(f, "btnBack");
        ToReview(f, "rdoCopy");

        old.SetResult(new(9, 3));
        Finish(oldRun);
        Settle();
        Assert.Equal("Checking what will change…", Lbl(f, "lblPreview").Text);
        Assert.Equal("Next", Btn(f, "btnNext").Text);
        Assert.False(Btn(f, "btnNext").Enabled);

        Click(f, "btnBack");
        Assert.True(server.Tokens[1].IsCancellationRequested);
        current.SetResult(new(2, 0));
        WaitPreview(f);
    });

    [Fact]
    public void Review_WithDeletes_EnterDoesNotFinish_OnlyTheButtonDoes() => Sta(() =>
    {
        using var local = new KeyDir();
        var server = new Server { Result = new(7, 2) };
        using var f = AtGoal(server);
        ToReview(f, "rdoSync", local.Root);
        WaitPreview(f);

        Assert.Null(f.AcceptButton);
        Box(f, "txtJobName").Focus();
        Settle();
        PressKey(f, Keys.Enter);
        Assert.Null(Of<Task?>(f, "closing"));
        Assert.Equal("Step 5 of 5", Step(f));

        Click(f, "btnBack");
        Assert.Same(f.AcceptButton, Btn(f, "btnNext"));
        server.Result = new(3, 0); // nothing deleted: Enter finishes as on every other step
        ToReview(f, "rdoSync");
        WaitPreview(f);
        Assert.Same(f.AcceptButton, Btn(f, "btnNext"));

        Click(f, "btnBack");
        server.Result = new(7, 2);
        ToReview(f, "rdoSync");
        WaitPreview(f);
        Click(f, "btnNext");
        Wait(f, "closing");
        Assert.Equal(WizardOutcome.Finished, f.Outcome);
    });

    [Theory]
    [InlineData("txtHost", "other.example.com")]
    [InlineData("txtPort", "2222")]
    [InlineData("txtUser", "alice")]
    [InlineData("txtName", "another")]
    public void AFolderPickedOnOneServer_IsForgottenWhenTheSignInPointsElsewhere(string field, string value) => Sta(() =>
    {
        using var f = Open(new FakeBackend());
        ToSignIn(f);
        FillPassword(f);
        TestSignIn(f);
        Click(f, "btnNext");
        PickServerFolder(f, "public_html");
        Click(f, "btnBack");

        Box(f, "txtPassword").Text = "other"; // the same place: the folder stays
        Assert.Equal("public_html", f.State.ServerFolder);
        Assert.Equal("public_html", Box(f, "txtServerFolder").Text);

        Box(f, field).Text = value;
        Assert.Null(f.State.ServerFolder);
        Assert.Equal("", Box(f, "txtServerFolder").Text);
    });

    private static void AnswerFolderDialog(ConnectWizardForm f, Func<FolderBrowserDialog, IWin32Window, DialogResult> answer) =>
        typeof(ConnectWizardForm).GetField("showFolderDialog", Private)!.SetValue(f, answer);

    [Fact]
    public void BrowseLocal_ChecksThatThePickedFolderExists() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server());
        Of<RadioButton>(f, "rdoCopy").Checked = true;
        AnswerFolderDialog(f, (dialog, _) =>
        {
            dialog.SelectedPath = Path.Combine(local.Root, "gone"); // removed while the dialog was open
            return DialogResult.OK;
        });
        Click(f, "btnBrowseLocal");

        Assert.Equal("This folder does not exist on this PC.", Lbl(f, "lblGoalError").Text);
        Assert.True(Lbl(f, "lblGoalError").Visible);
    });

    [Fact]
    public void TheMissingFolderMessage_GoesOnceItIsNoLongerTrue() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server());
        var error = Lbl(f, "lblGoalError");
        var later = Path.Combine(local.Root, "made later");
        Of<RadioButton>(f, "rdoCopy").Checked = true;
        Box(f, "txtLocalFolder").Text = later;
        Settle();
        Click(f, "btnNext");
        Assert.True(error.Visible);

        // Made, then Next and Back: the message went with the step.
        Directory.CreateDirectory(later);
        Click(f, "btnNext");
        Assert.Equal("Step 5 of 5", Step(f));
        WaitPreview(f);
        Click(f, "btnBack");
        Assert.Equal("Step 4 of 5", Step(f));
        Assert.False(error.Visible);

        // Made, then picked with Browse as the same path already typed.
        var again = Path.Combine(local.Root, "made later too");
        Box(f, "txtLocalFolder").Text = again;
        Settle();
        Click(f, "btnNext");
        Assert.True(error.Visible);
        Directory.CreateDirectory(again);
        AnswerFolderDialog(f, (dialog, _) =>
        {
            dialog.SelectedPath = again;
            return DialogResult.OK;
        });
        Click(f, "btnBrowseLocal");
        Assert.False(error.Visible);
        Assert.True(Btn(f, "btnNext").Enabled);
    });

    [Fact]
    public void BrowseLocal_AnsweredAfterTheWizardStartedClosing_ChangesNothing() => Sta(() =>
    {
        using var local = new KeyDir();
        using var f = AtGoal(new Server());
        Of<RadioButton>(f, "rdoCopy").Checked = true;
        AnswerFolderDialog(f, (dialog, _) =>
        {
            Btn(f, "btnCancel").PerformClick();
            dialog.SelectedPath = local.Root;
            return DialogResult.OK;
        });
        Btn(f, "btnBrowseLocal").PerformClick();

        Assert.Equal("", Box(f, "txtLocalFolder").Text);
        Wait(f, "closing");
    });

    // ---- layout ----

    private static IEnumerable<Control> Leaves(Control root) =>
        root.Controls.Cast<Control>().Where(c => c.Visible).SelectMany(c => c.Controls.Cast<Control>().Any(k => k.Visible) ? Leaves(c) : new[] { c });

    // For looking at: set WIZARD_RENDER_OUT to a folder.
    private static void Snap(Form d, string file)
    {
        if (Environment.GetEnvironmentVariable("WIZARD_RENDER_OUT") is not { Length: > 0 } dir) return;
        using var bitmap = new Bitmap(d.Width, d.Height);
        d.DrawToBitmap(bitmap, new Rectangle(Point.Empty, d.Size));
        bitmap.Save(Path.Combine(dir, file));
    }

    private static void AssertFits(ConnectWizardForm d, string state)
    {
        Settle();
        Assert.True(d.Height <= Screen.FromControl(d).WorkingArea.Height, $"{state}: {d.Height} high");
        var scrolls = Of<Panel>(d, "body").VerticalScroll.Visible;
        var leaves = Leaves(d).ToArray();
        foreach (var c in leaves)
        {
            var r = DialogGeometry.Abs(c, d);
            var name = $"{c.GetType().Name} '{(c.Text.Length > 0 ? c.Text : c.AccessibleName)}' in {state}";
            Assert.True(r.Right <= d.ClientSize.Width && r.Left >= 0, name + $" right {r.Right} of {d.ClientSize.Width}");
            if (!scrolls) Assert.True(r.Bottom <= d.ClientSize.Height && r.Top >= 0, name + $" bottom {r.Bottom} of {d.ClientSize.Height}");
            if (c is ButtonBase { AutoSize: true } box) Assert.True(r.Width >= box.PreferredSize.Width, name + " is narrower than its text");
            if (c is Label { AutoSize: true } label) Assert.True(r.Height >= label.PreferredHeight, name + " is cut off");
        }
        for (var a = 0; a < leaves.Length; a++)
            for (var b = a + 1; b < leaves.Length; b++)
                Assert.False(DialogGeometry.Abs(leaves[a], d).IntersectsWith(DialogGeometry.Abs(leaves[b], d)),
                    $"{leaves[a].GetType().Name} '{leaves[a].Text}' overlaps {leaves[b].GetType().Name} '{leaves[b].Text}' in {state}");
        Snap(d, $"Wizard-{Theme.Mode}-{state}.png");
    }

    [Theory]
    [InlineData(ThemeMode.Light, 1f)]
    [InlineData(ThemeMode.Dark, 1f)]
    [InlineData(ThemeMode.Light, 1.5f)]
    [InlineData(ThemeMode.Light, 2f)]
    public void Dialog_FitsAt150PercentScale_NothingOverlaps(ThemeMode mode, float scale) => Sta(() =>
    {
        var before = Theme.Mode;
        try
        {
            Theme.SetMode(mode);
            Fits(scale);
        }
        finally { Theme.SetMode(before); }
    });

    private static void Fits(float scale)
    {
        using var keys = new KeyDir();
        var key = keys.Write("id_ed25519", EncryptedPem);
        keys.Write("id_ed25519.pub", PublicLine);
        using var f = Open(new FakeBackend { Error = "ssh: unable to authenticate" }, scale: scale);

        AssertFits(f, $"kind-{scale}");
        Of<RadioButton>(f, "rdoFtp").Checked = true;
        AssertFits(f, $"ftp-{scale}");
        Of<RadioButton>(f, "rdoSftp").Checked = true;
        ToSignIn(f);
        AssertFits(f, $"signin-{scale}");
        FillKey(f, key, "phrase");
        TestSignIn(f);
        Assert.True(Box(f, "txtPublicKey").Visible);
        Assert.True(Of<Label>(f, "lblKeyMessage").Text.Length == 0);
        AssertFits(f, $"refused-{scale}");
        Box(f, "txtKeyFile").Text = keys.Write("id.pub", PublicLine);
        AssertFits(f, $"pubfile-{scale}");
        Of<RadioButton>(f, "rdoPassword").Checked = true;
        AssertFits(f, $"password-{scale}");

        var server = new Server { Result = new(7, 0) };
        using var later = AtGoal(server, folder: "public_html", letters: new[] { "X:", "Y:" }, scale: scale);
        Click(later, "btnBack");
        AssertFits(later, $"folder-{scale}");
        Click(later, "btnNext");
        AssertFits(later, $"goal-drive-{scale}");
        Of<RadioButton>(later, "rdoCopy").Checked = true;
        Box(later, "txtLocalFolder").Text = Path.Combine(keys.Root, "gone");
        Click(later, "btnNext"); // the folder is looked for now, and the error shows
        Assert.True(Of<Label>(later, "lblGoalError").Visible);
        AssertFits(later, $"goal-missing-{scale}");
        ToReview(later, "rdoCopy", keys.Root);
        WaitPreview(later);
        AssertFits(later, $"review-copy-{scale}");
        Click(later, "btnBack");
        server.Result = new(7, 2);
        ToReview(later, "rdoSync");
        WaitPreview(later);
        Assert.True(Of<Label>(later, "lblSyncWarning").Visible);
        AssertFits(later, $"review-sync-{scale}");
        Click(later, "btnBack");
        server.PreviewError = new InvalidOperationException("couldn't list directory: " + new string('x', 300));
        Click(later, "btnNext");
        WaitPreview(later);
        AssertFits(later, $"review-failed-{scale}");
        Click(later, "btnBack");
        ToReview(later, "rdoDrive");
        AssertFits(later, $"review-drive-{scale}");

        using var home = AtGoal(new Server(), folder: null, scale: scale);
        Of<RadioButton>(home, "rdoSync").Checked = true;
        Box(home, "txtLocalFolder").Text = keys.Root;
        AssertFits(home, $"goal-sync-home-{scale}");
    }
}

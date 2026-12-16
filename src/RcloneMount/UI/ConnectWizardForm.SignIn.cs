using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Forms.Automation;
using RcloneMount.Services;

namespace RcloneMount.UI
{
    // Steps 1 and 2: what kind of server, then a sign-in that is tested before Next works.
    public sealed partial class ConnectWizardForm
    {
        private const string FtpNote = "FTP often fails behind firewalls and sends passwords unencrypted. If the server offers SSH, use SFTP instead.";
        private const string HostKeyChanged = "The server's identity changed during the test. Someone may be intercepting the connection. "
            + "Check the address and port with the server's owner. This server is not tested again in this window.";

        // Step 1: what kind of server.
        private readonly RadioButton rdoSftp = new() { Text = "A server over SSH (SFTP)", AutoSize = true, Checked = true };
        private readonly RadioButton rdoFtp = new() { Text = "A server over FTP", AutoSize = true };
        private readonly RadioButton rdoCloud = new() { Text = "Cloud storage (Google Drive, Mega, and so on)", AutoSize = true };
        private readonly Label lblFtpNote = new() { AutoSize = true, UseMnemonic = false, Visible = false, Text = FtpNote + " Next opens the full form, where FTP is set up." };
        private readonly List<Label> hints = new(); // grey, wrapping lines under the choices

        // Step 2: sign in.
        private readonly Label lblOldRclone = new()
        {
            AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 4, 0, 8),
            Text = "This rclone is older than 1.75, so it does not remember the server's identity. "
                + "A different server at this address would not be noticed. To fix this, update rclone on the Settings page.",
        };
        private readonly TableLayoutPanel signInGrid = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        private readonly TextBox txtHost = Field("Server address");
        private readonly TextBox txtPort = new() { AccessibleName = "Port", Text = "22", Anchor = AnchorStyles.Left, Margin = CellMargin };
        private readonly TextBox txtUser = Field("User name");
        private readonly RadioButton rdoKey = new() { Text = "SSH key file", AutoSize = true, Checked = true, Margin = new Padding(0, 0, 16, 0) };
        private readonly RadioButton rdoPassword = new() { Text = "Password", AutoSize = true, Margin = Padding.Empty };
        private readonly Label lblKeyFileCaption = Caption("SSH key file");
        private readonly TextBox txtKeyFile = Field("SSH key file");
        private readonly GlyphButton btnBrowseKey = new() { Text = "Browse…", AccessibleName = "Browse for the SSH key file", Anchor = AnchorStyles.Left, Margin = new Padding(6, 0, 0, 0) };
        private readonly TableLayoutPanel keyRow = Row();
        private readonly Label lblKeyMessage = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 0, 4), Visible = false };
        private readonly Label lblPassphraseCaption = Caption("Key passphrase");
        private readonly TextBox txtPassphrase = Field("Key passphrase", secret: true);
        private readonly Label lblPasswordCaption = Caption("Password");
        private readonly TextBox txtPassword = Field("Password", secret: true);
        private readonly TextBox txtName = Field("Name this account");
        private readonly GlyphButton btnTest = new() { Text = "Test sign-in", Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 4) };
        private readonly Label lblResult = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 4, 0, 4), LiveSetting = AutomationLiveSetting.Polite };
        private readonly TableLayoutPanel keyBox = Row();
        private readonly TextBox txtPublicKey = new()
        {
            Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Public key", Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty,
        };
        private readonly GlyphButton btnCopyKey = new() { Text = "Copy", AccessibleName = "Copy the public key", Anchor = AnchorStyles.Top | AnchorStyles.Left, Margin = new Padding(6, 0, 0, 0) };
        private SshKeyCheck? keyCheck;
        private bool nameTyped, suggesting;

        // A running login test.
        private Task? signIn;
        private CancellationTokenSource? testCts;
        private bool testing;
        // "host:port" of servers whose identity changed: a new test would make the account again and trust any key.
        private readonly HashSet<string> distrusted = new(StringComparer.OrdinalIgnoreCase);

        // ---- step 1: what kind of server ----

        private Control BuildKindStep()
        {
            var page = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1 };
            page.Controls.Add(rdoSftp);
            page.Controls.Add(Hint("Recommended. Most web hosts and Linux servers offer it. You sign in with an SSH key or a password."));
            page.Controls.Add(rdoFtp);
            page.Controls.Add(Hint("For a server that offers nothing else."));
            page.Controls.Add(lblFtpNote);
            page.Controls.Add(rdoCloud);
            page.Controls.Add(Hint("Next lists the services. Most sign in through your browser."));
            foreach (var choice in new[] { rdoSftp, rdoFtp, rdoCloud })
            {
                choice.Margin = new Padding(0, 8, 0, 0);
                choice.CheckedChanged += (_, _) => lblFtpNote.Visible = rdoFtp.Checked;
            }
            return page;
        }

        private Label Hint(string text)
        {
            var hint = new Label { Text = text, AutoSize = true, UseMnemonic = false };
            hints.Add(hint);
            return hint;
        }

        // ---- step 2: sign in ----

        private Control BuildSignInStep()
        {
            signInGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            signInGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var auth = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Anchor = AnchorStyles.Left, Margin = CellMargin };
            auth.Controls.AddRange(new Control[] { rdoKey, rdoPassword });
            keyRow.Controls.Add(txtKeyFile, 0, 0);
            keyRow.Controls.Add(btnBrowseKey, 1, 0);
            txtKeyFile.Margin = Padding.Empty;
            keyBox.Controls.Add(txtPublicKey, 0, 0);
            keyBox.Controls.Add(btnCopyKey, 1, 0);
            keyBox.Margin = new Padding(0, 0, 0, 4);
            keyBox.Visible = false;
            btnTest.AutoSize = btnBrowseKey.AutoSize = btnCopyKey.AutoSize = true;

            lblOldRclone.Visible = pinIgnored; // said, never a block
            AddRow(null, lblOldRclone);
            AddRow(Caption("Server address"), txtHost);
            AddRow(Caption("Port"), txtPort);
            AddRow(Caption("User name"), txtUser);
            AddRow(Caption("Sign in with"), auth);
            AddRow(lblKeyFileCaption, keyRow);
            AddRow(null, lblKeyMessage);
            AddRow(lblPassphraseCaption, txtPassphrase);
            AddRow(lblPasswordCaption, txtPassword);
            AddRow(Caption("Name this account"), txtName);
            AddRow(null, btnTest);
            AddRow(null, lblResult);
            AddRow(null, keyBox);

            foreach (var box in new[] { txtHost, txtPort, txtUser, txtKeyFile, txtPassphrase, txtPassword, txtName })
                box.TextChanged += (_, _) => SignInChanged(box);
            rdoKey.CheckedChanged += (_, _) => SignInChanged(rdoKey);
            rdoPassword.CheckedChanged += (_, _) => SignInChanged(rdoPassword);
            btnBrowseKey.Click += (_, _) => BrowseKey();
            btnTest.Click += (_, _) => StartTest();
            btnCopyKey.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(txtPublicKey.Text);
                    btnCopyKey.Text = "Copied";
                }
                catch (ExternalException) { } // the clipboard is held by another app: the key can still be selected
            };
            return signInGrid;
        }

        private void AddRow(Control? caption, Control field) => AddRow(signInGrid, caption, field);

        private void SignInChanged(Control source)
        {
            if (source == txtName && !suggesting) nameTyped = txtName.Text.Length > 0; // cleared: suggest again
            if (source == txtHost && !nameTyped)
            {
                suggesting = true;
                txtName.Text = SuggestName(txtHost.Text);
                suggesting = false;
            }
            if (source == txtKeyFile || source == rdoKey || source == rdoPassword)
            {
                keyBox.Visible = false; // the result and public key shown were for the key just changed
                ShowResult("", Theme.TextSecondary);
            }
            if (source == txtKeyFile)
                keyCheck = KeyPath().Length == 0 ? null : SshKeyInspector.Inspect(KeyPath());

            // A folder picked on one server is not a folder on another one, or for another user. A password changes neither.
            if (State.Host != txtHost.Text || State.PortText != txtPort.Text || State.User != txtUser.Text || State.Account != txtName.Text)
            {
                State.ServerFolder = null;
                txtServerFolder.Text = "";
            }
            State.Account = txtName.Text;
            State.Host = txtHost.Text;
            State.PortText = txtPort.Text;
            State.User = txtUser.Text;
            State.UseKey = rdoKey.Checked;
            State.KeyFile = KeyPath();
            State.Passphrase = txtPassphrase.Text;
            State.Password = txtPassword.Text;
            if (State.LoginTested) ShowResult("", Theme.TextSecondary); // "Connected" no longer applies
            State.Invalidate();

            lblKeyMessage.Text = keyCheck?.Message ?? "";
            ShowSignInRows();
            UpdateButtons();
        }

        // Explorer's "Copy as path" adds quotes.
        private string KeyPath() => txtKeyFile.Text.Trim().Trim('"');

        private void ShowSignInRows()
        {
            var key = rdoKey.Checked;
            lblKeyFileCaption.Visible = keyRow.Visible = key;
            lblKeyMessage.Visible = key && lblKeyMessage.Text.Length > 0;
            lblPassphraseCaption.Visible = txtPassphrase.Visible = key && keyCheck is { Kind: SshKeyKind.Private, Encrypted: true };
            lblPasswordCaption.Visible = txtPassword.Visible = !key;
        }

        // The host's first label ("portal3" for portal3.example.com), or the whole address for an IP. Never a name
        // NameError refuses: a taken label gets a number ("portal3 2"); one the rules refuse (a single letter, too long)
        // becomes "server", "server 2" and so on.
        private string SuggestName(string host)
        {
            host = host.Trim();
            if (host.Length == 0) return "";
            var label = IPAddress.TryParse(host, out _) ? host.Replace(':', '-') : host.Split('.')[0];
            label = new string(label.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.').ToArray()).TrimStart('-'); // "::1" is not "--1"
            bool Usable(string name) => new ConnectWizardState { Account = name }.NameError(takenNames) is null;
            var numberable = takenNames.Contains(label, StringComparer.OrdinalIgnoreCase) && label.Length <= 60; // "label 99" still fits
            var stem = Usable(label) || numberable ? label : "server";
            for (var n = 1; ; n++)
            {
                var name = n == 1 ? stem : $"{stem} {n}";
                if (Usable(name)) return name; // ends: only finitely many names are taken
            }
        }

        private void BrowseKey()
        {
            var ssh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
            using var dlg = new OpenFileDialog
            {
                Title = "Choose your SSH private key",
                Filter = "All files (*.*)|*.*",
                CheckFileExists = true,
                InitialDirectory = Directory.Exists(ssh) ? ssh : "",
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            txtKeyFile.Text = dlg.FileName;
            txtKeyFile.SelectionStart = txtKeyFile.TextLength; // the file's name, not its folder, stays in sight
            txtKeyFile.ScrollToCaret();
        }

        // What stops a test, in the order the fields are read; null when the test can run.
        private string? SignInProblem()
        {
            if (SftpAccount.EndpointError(State.Host, State.PortText) is { } endpoint) return endpoint;
            if (string.IsNullOrWhiteSpace(State.User)) return "Enter the user name.";
            if (State.UseKey)
            {
                if (State.KeyFile.Length == 0) return "Choose your SSH key file.";
                var check = SshKeyInspector.Inspect(State.KeyFile); // read again: the file may have changed
                if (check.Kind != SshKeyKind.Private) return check.Message;
                if (check.Encrypted && State.Passphrase.Length == 0) return "Enter the key's passphrase.";
            }
            else if (State.Password.Length == 0) return "Enter the password.";
            return State.NameError(takenNames);
        }

        private void StartTest()
        {
            if (testing || closingStarted) return;
            if (SignInProblem() is { } problem)
            {
                ShowResult(problem, Theme.Critical);
                return;
            }
            if (distrusted.Contains(Endpoint(State.Host.Trim(), State.PortText.Trim())))
            {
                ShowResult(HostKeyChanged, Theme.Critical);
                return;
            }
            signIn = TestAsync();
        }

        // One spelling per server: "022" is port 22. Only for an endpoint that SignInProblem passed.
        private static string Endpoint(string host, string port) =>
            host + ":" + int.Parse(port, NumberStyles.Integer, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);

        private async Task TestAsync()
        {
            var (name, host, port) = (State.Account.Trim(), State.Host.Trim(), State.PortText.Trim());
            var values = SftpAccount.Values(host, int.Parse(port, NumberStyles.Integer, CultureInfo.InvariantCulture), State.User.Trim(),
                State.UseKey ? State.KeyFile : null, State.UseKey ? State.Passphrase : null, State.UseKey ? null : State.Password);
            var hadAccount = session.CreatedName is not null;
            using var cts = testCts = new CancellationTokenSource();
            testing = true;
            State.LoginTested = false; // a retest without an edit counts only if it passes too
            keyBox.Visible = false;
            ShowResult("Testing sign-in…", Theme.TextSecondary);
            UpdateButtons();
            try
            {
                var result = await session.SignInAsync(name, "sftp", values, cts.Token);
                CreatedAccount = session.CreatedName;
                if (closingStarted) return;
                if (result.Success)
                {
                    State.LoginTested = true;
                    ShowResult($"Connected in {(long)result.Elapsed.TotalMilliseconds} ms", Theme.Good);
                }
                else await ShowFailureAsync(result.ErrorMessage, host, port);
            }
            catch (OperationCanceledException)
            {
                CreatedAccount = session.CreatedName; // only a close cancels the test
            }
            catch (Exception ex)
            {
                CreatedAccount = session.CreatedName;
                if (closingStarted) return;
                var why = TransferCard.SafeError(FirstLine(ex.Message), 150);
                ShowResult(hadAccount && session.CreatedName is null
                    ? $"The account from the last test was removed, and making it again failed: {why}"
                    : $"Sign-in failed: {why}", Theme.Critical);
            }
            finally
            {
                testCts = null;
                testing = false;
                if (!closingStarted) UpdateButtons();
            }
        }

        private async Task ShowFailureAsync(string? error, string host, string port)
        {
            switch (SftpAccount.Classify(error))
            {
                case SftpFailure.KeyRefused when State.UseKey:
                    var keyFile = State.KeyFile;
                    var publicKey = await Task.Run(() => SshKeyInspector.PublicKeyFor(keyFile)); // may ask ssh-keygen
                    if (closingStarted) return;
                    ShowResult(publicKey is null
                        ? "The server refused this key. Add its public half to ~/.ssh/authorized_keys on the server, then test again."
                        : "The server refused this key. Add the public key below to ~/.ssh/authorized_keys on the server, then test again.", Theme.Critical);
                    if (publicKey is null) return;
                    txtPublicKey.Text = publicKey;
                    btnCopyKey.Text = "Copy";
                    keyBox.Visible = true;
                    return;
                case SftpFailure.KeyRefused:
                    ShowResult("The server refused this user name or password. Check them, then test again.", Theme.Critical);
                    return;
                case SftpFailure.Unreachable:
                    ShowResult($"Cannot reach {host} on port {port}. Check the address, the port and your connection.", Theme.Critical);
                    return;
                case SftpFailure.HostKeyChanged:
                    distrusted.Add(Endpoint(host, port));
                    ShowResult(HostKeyChanged, Theme.Critical);
                    return;
                default:
                    ShowResult("Sign-in failed: " + TransferCard.SafeError(FirstLine(error), 150), Theme.Critical);
                    return;
            }
        }

        private static string FirstLine(string? text) =>
            (text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "unknown error";

        private void ShowResult(string text, Color colour)
        {
            lblResult.ForeColor = colour;
            // The same words again (Test pressed twice) change no text, so nothing would be read out.
            if (text.Length > 0 && lblResult.Text == text) lblResult.AccessibilityObject.RaiseLiveRegionChanged();
            lblResult.Text = text;
        }
    }
}
